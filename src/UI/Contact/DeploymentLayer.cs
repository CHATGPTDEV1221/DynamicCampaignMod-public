using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapLocation = MapControl.Location;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Contact
{
    // The deployment scene's map, as the task force mode's mission preview: for each of our groups within
    // reach its deployment zone (filled), the group itself (dragged, kept inside its zone, ships on water)
    // and its first waypoint (a square, with the course line); for each enemy group only the area it is
    // somewhere in, and an arrow along its course when that is known (0.17, as the briefing gives it); each of
    // our task force's ships as a dot on its station in formation (the formation turned to the first course)
    // or, dispersed, as a unit (icon and name) where the player drags it. Unticked groups are hidden. Drags are
    // handled here: mouse capture on the element, map position from MapBase.ViewToGeoPosition. A click selects
    // the group.
    internal sealed class DeploymentLayer
    {
        private sealed class Item
        {
            public DeployGroup Group;
            public FrameworkElement Marker, Waypoint;
            public MapEllipse Zone;
            public MapPolyline Course;
            // The task force's escorts: a dot on its station in formation; dispersed, its unit icon and name,
            // dragged one by one.
            public readonly List<(DeployShip Ship, FrameworkElement Dot, FrameworkElement Icon)> Ships = new List<(DeployShip, FrameworkElement, FrameworkElement)>();
        }

        private readonly DeploymentViewModel _scene;
        private readonly List<Item> _items = new List<Item>();
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;

        public DeploymentLayer(DeploymentViewModel scene) => _scene = scene;

        public void Attach()
        {
            // Lines in a Canvas, as the game's route lines; zones, squares and groups in a MapPanel.
            _root = new Grid();
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel());
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);

            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            foreach (DeployGroup group in _scene.Groups)
                _items.Add(Ours(group, friendly));
            foreach (DeployGroup group in _scene.Enemies)
                _items.Add(Enemy(group, hostile));
            _rowsVersion = _scene.RowsVersion;
            // Groups above zones and squares.
            foreach (Item item in _items)
                _panel.Children.Add(item.Marker);

            _scene.GroupsChanged += Refresh;
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
            Refresh();
        }

        public void Detach()
        {
            _scene.CancelDrag();
            _scene.GroupsChanged -= Refresh;
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _items.Clear();
        }

        private MapEllipse Zone(Color color)
        {
            var zone = new MapEllipse
            {
                Stroke = new SolidColorBrush(Color.FromArgb(170, color.R, color.G, color.B)),
                Fill = new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)),
                StrokeThickness = 1,
                IsHitTestVisible = false,
            };
            MapBinding.Bind(zone);
            _panel.Children.Add(zone);
            return zone;
        }

        private Item Ours(DeployGroup group, Color friendly)
        {
            var item = new Item { Group = group, Marker = Marker(group), Zone = Zone(friendly) };

            Brush waypointBrush = SeapowerUI.CampaignView.Instance?.TryFindResource("Map_WaypointSelected") as Brush
                                  ?? new SolidColorBrush(Color.FromArgb(255, 225, 40, 40));
            // A bigger transparent border round the square, to grab it easily.
            item.Waypoint = new Border
            {
                Width = 16,
                Height = 16,
                Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border { Width = 10, Height = 10, Background = waypointBrush, BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)), BorderThickness = new Thickness(1) },
                ToolTip = "First course: drag",
            };
            _panel.Children.Add(item.Waypoint);

            item.Course = new MapPolyline { Stroke = new SolidColorBrush(Color.FromArgb(220, 235, 235, 235)), StrokeThickness = 1.5f, IsHitTestVisible = false };
            MapBinding.Bind(item.Course);
            _lines.Children.Add(item.Course);

            Draggable(item.Marker, group, wanted =>
            {
                _scene.MoveGroup(group, wanted);
                Place(item);
            });
            // Every ship, the leader too: the formation editor can make another one the leader (hidden in Refresh).
            foreach (DeployShip ship in group.Ships)
            {
                var dot = new Ellipse
                {
                    Width = 8,
                    Height = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = new SolidColorBrush(Color.FromArgb(255, friendly.R, friendly.G, friendly.B)),
                    Stroke = new SolidColorBrush(Color.FromArgb(255, 235, 235, 235)),
                    StrokeThickness = 1,
                    Opacity = 0.7f,
                    IsHitTestVisible = false,
                };
                FrameworkElement icon = Marker(ship);
                _panel.Children.Add(dot);
                _panel.Children.Add(icon);
                item.Ships.Add((ship, dot, icon));
                Draggable(icon, group, wanted =>
                {
                    // (Its own group dispersed, not the battle.)
                    if (!group.Dispersed)
                        return;
                    _scene.MoveShip(group, ship, wanted);
                    Place(item);
                });
            }
            Draggable(item.Waypoint, group, wanted =>
            {
                _scene.MoveWaypoint(group, wanted);
                Place(item);
            });
            return item;
        }

        // An enemy group: the area it is somewhere in (enemy colour), its icon in the middle, and, its course known, an
        // arrow from there along it, as far as it sails in an hour (ArrowMinNm to ArrowMaxNm), as the briefing gives it.
        private Item Enemy(DeployGroup group, Color hostile)
        {
            var item = new Item { Group = group, Marker = Marker(group), Zone = Zone(hostile) };
            Draggable(item.Marker, group, null);
            if (group.CourseDeg is double course)
            {
                double nm = Math.Max(ArrowMinNm, Math.Min(ArrowMaxNm, group.SpeedKnots));
                GeoPoint tip = GeoPoint.Offset(group.Position, course, nm);
                item.Course = new MapPolyline
                {
                    Stroke = new SolidColorBrush(Color.FromArgb(230, hostile.R, hostile.G, hostile.B)),
                    StrokeThickness = 2f,
                    IsHitTestVisible = false,
                    // The shaft, then the head's two barbs. ((Globe map, package 3) An array, not a List: the game copies and projects a List
                    // again every frame, MapPath.MutatesInPlace.)
                    Locations = new[]
                    {
                        GameGeo.PositionAlong(group.Position, group.Position),
                        GameGeo.PositionAlong(group.Position, tip),
                        GameGeo.PositionAlong(group.Position, GeoPoint.Offset(tip, course + 150, nm * 0.25)),
                        GameGeo.PositionAlong(group.Position, tip),
                        GameGeo.PositionAlong(group.Position, GeoPoint.Offset(tip, course - 150, nm * 0.25)),
                    },
                };
                MapBinding.Bind(item.Course);
                _lines.Children.Add(item.Course);
            }
            return item;
        }

        private const double ArrowMinNm = 12, ArrowMaxNm = 40;

        // A group's icon with its name, or a dispersed ship's (DeployGroup or DeployShip).
        private static FrameworkElement Marker(object unit)
        {
            FrameworkElement marker = XamlLoader.Load("DeployMarker.xaml");
            marker.DataContext = unit;
            // The plain ring stays only if the game's unit icon style wasn't found.
            marker.Loaded += (sender, args) =>
            {
                if (marker.FindName("UnitIcon") is ContentControl icon && icon.Style != null && marker.FindName("Fallback") is UIElement fallback)
                    fallback.Visibility = Visibility.Collapsed;
            };
            return marker;
        }

        // ((1.0.4 contact rings) The rows as last drawn (DeploymentViewModel.RowsVersion): a tick on the Can join list can change who of his comes,
        // and bring one of ours with no row before (a ticked flight's carrier); the groups gone are taken off the map, the new ones put on it.)
        private int _rowsVersion;

        private void SyncRows()
        {
            _rowsVersion = _scene.RowsVersion;
            var wanted = new HashSet<DeployGroup>(_scene.Groups.Concat(_scene.Enemies));
            foreach (Item item in _items.Where(i => !wanted.Contains(i.Group)).ToList())
            {
                _panel.Children.Remove(item.Marker);
                _panel.Children.Remove(item.Zone);
                if (item.Waypoint != null)
                    _panel.Children.Remove(item.Waypoint);
                if (item.Course != null)
                    _lines.Children.Remove(item.Course);
                foreach (var (_, dot, icon) in item.Ships)
                {
                    _panel.Children.Remove(dot);
                    _panel.Children.Remove(icon);
                }
                _items.Remove(item);
            }
            var drawn = new HashSet<DeployGroup>(_items.Select(i => i.Group));
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            foreach (DeployGroup group in wanted.Where(g => !drawn.Contains(g)).ToList())
            {
                Item item = group.IsEnemy ? Enemy(group, hostile) : Ours(group, friendly);
                // (Its area under every group, as the first ones'.)
                _panel.Children.Remove(item.Zone);
                _panel.Children.Insert(0, item.Zone);
                _panel.Children.Add(item.Marker);
                _items.Add(item);
            }
        }

        public void Refresh()
        {
            if (_panel != null && _scene.RowsVersion != _rowsVersion)
                SyncRows();
            // Formations fitted into their zones (the course or the formation may have changed).
            _scene.Refit();
            MapBase map = _panel?.ParentMap;
            foreach (Item item in _items)
            {
                bool shown = item.Group.IsEnemy || item.Group.Deploy;
                Visibility visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                item.Marker.Visibility = visibility;
                if (item.Zone.ParentMap == null && map != null)
                    item.Zone.ParentMap = map;
                item.Zone.Visibility = visibility;
                // In formation the escorts sit on their stations as dots; dispersed each is a unit to drag. The
                // leader is the group's own marker.
                foreach (var (ship, dot, icon) in item.Ships)
                {
                    bool escort = shown && !DeploymentViewModel.IsLeader(item.Group, ship);
                    dot.Visibility = escort && !item.Group.Dispersed ? Visibility.Visible : Visibility.Collapsed;
                    icon.Visibility = escort && item.Group.Dispersed ? Visibility.Visible : Visibility.Collapsed;
                }
                if (item.Course != null)
                {
                    if (item.Course.ParentMap == null && map != null)
                        item.Course.ParentMap = map;
                    item.Course.Visibility = visibility;
                }
                if (item.Waypoint != null)
                    item.Waypoint.Visibility = visibility;
                Place(item);
            }
        }

        private void Place(Item item)
        {
            DeployGroup group = item.Group;
            MapPanel.SetLocation(item.Marker, Location(group.Position));
            if (item.Ships.Count > 0)
            {
                Dictionary<DeployShip, GeoPoint> positions = _scene.ShipPositions(group);
                foreach (var (ship, dot, icon) in item.Ships)
                {
                    MapLocation at = Location(positions.TryGetValue(ship, out GeoPoint p) ? p : group.Position);
                    MapPanel.SetLocation(dot, at);
                    MapPanel.SetLocation(icon, at);
                }
            }
            // Our zone round the group's campaign position; an enemy's area round its centre.
            GeoPoint origin = group.IsEnemy ? group.Position : group.Mover.Position;
            item.Zone.Center = GameGeo.Position(origin);
            item.Zone.SemiMajorAxis = (float)(group.ZoneNm / 60);
            item.Zone.SemiMinorAxis = GlobeMap.EastAxis(group.ZoneNm, origin.Lat);
            if (item.Waypoint == null)
                return;
            MapPanel.SetLocation(item.Waypoint, Location(group.Waypoint));
            // (The waypoint counted on from the group's longitude, as route lines are: 0.22, across the date line the line ran
            // round the world.)
            // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
            item.Course.Locations = new[]
            {
                GameGeo.PositionAlong(group.Position, group.Position),
                GameGeo.PositionAlong(group.Position, group.Waypoint),
            };
        }

        private static MapLocation Location(GeoPoint point) => GameGeo.Location(point);

        // Press: `pressed`; then, if `moved` is given, follow the mouse until release.
        private void Draggable(FrameworkElement element, DeployGroup group, Action<GeoPoint> moved)
        {
            bool dragging = false;
            int panel = 0;
            element.MouseLeftButtonDown += (sender, args) =>
            {
                if (Game.Session.SharedCampaign.PanelHit) { args.Handled = true; return; }
                _scene.Select(group);
                if (moved != null && group.CanEdit && element.CaptureMouse())
                {
                    panel = Game.Session.SharedCampaign.PanelGeneration;
                    dragging = true;
                    _scene.BeginDrag(group);
                }
                args.Handled = true;
            };
            element.MouseMove += (sender, args) =>
            {
                MapBase map = _panel?.ParentMap;
                if (!dragging || map == null)
                    return;
                Point at = args.GetPosition(map);
                // ((Globe map, step 1: a total conversion, no more old map) Beside the globe the game gives the view's
                // centre: the drag stays where it last was. Always a point on the flat map.)
                if (!map.TryViewToGeoPosition(at, out _))
                {
                    args.Handled = true;
                    return;
                }
                GeoPosition position = map.ViewToGeoPosition(at);
                moved(GameGeo.FromGame(position._latitude, position._longitude));
                args.Handled = true;
            };
            element.MouseLeftButtonUp += (sender, args) =>
            {
                if (!dragging)
                    return;
                dragging = false;
                element.ReleaseMouseCapture();
                if (panel != Game.Session.SharedCampaign.PanelGeneration || Game.Session.SharedCampaign.PanelHit)
                    _scene.CancelDrag();
                else _scene.FinishDrag();
                args.Handled = true;
            };
            element.LostMouseCapture += (sender, args) =>
            {
                if (dragging) _scene.CancelDrag();
                dragging = false;
            };
        }
    }
}
