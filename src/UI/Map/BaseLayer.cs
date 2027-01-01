using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // The bases on the campaign map, drawn by us in the look of the game's base markers (a square in the holder's
    // colours, black edge, its icon; the name beside it: 0.25.1 TEST G6, small spaced capitals in the holder's tint over a dark halo,
    // a port's airfield on a second line), one marker a base with what kind it is:
    // - naval base (major port): the game's anchor, full size; port (minor): the anchor, smaller;
    // - airfield: the game's plane; a port with its airfield next to it (CampaignDefinition.ColocatedPort): one wide
    //   marker, anchor and plane;
    // - a shipyard (a nation's yard, or "shipyard" in campaign.json) carries a crane badge top right, a depot a crate
    //   badge bottom right.
    // The game's own markers (its CampaignCity items) are taken off the map (MapCities emptied); the cities themselves
    // stay for the selection and the bottom bar: a click selects the base's city, a double-click opens the base (the
    // player's; 0.22.1: on the plane of a port drawn with its airfield, that airfield's AIR OPS). Hover brackets it, as the
    // game's, and tells what the base is. Under the units (inserted before the campaign map's own layer), above the fog. If the game's markers can't be taken off, they stay and ours aren't
    // drawn (not every base twice). An airfield's name goes on its left when a port's marker is close by, so the two don't overlap.
    // A right-click on an enemy port's marker, a task force of ours selected: the naval assault on it (0.20, OrdersMenu).
    internal sealed class BaseLayer
    {
        private const float Full = (float)MapLabelSet.BaseFull, Minor = (float)MapLabelSet.BaseMinor, Badge = 12;
        // The game's icons (its PortIcon and AirbaseIcon geometries, on a 20-unit square) and our badges' glyphs.
        // ((Rework Q1.3) Shared with the panels' base rows: Kit/PanelHeader.cs, BaseGlyphs.)
        private const string Anchor = UI.Kit.BaseGlyphs.AnchorData;
        private const string Plane = UI.Kit.BaseGlyphs.PlaneData;
        private const string Crane = "M 2 9 L 2 1.5 L 8.5 1.5 M 2 4 L 4.5 1.5 M 7 1.5 L 7 5 M 5.5 5 L 8.5 5";
        private const string Crate = "M 1.5 1.5 L 8.5 1.5 L 8.5 8.5 L 1.5 8.5 Z M 1.5 1.5 L 8.5 8.5 M 8.5 1.5 L 1.5 8.5";
        private const string Brackets = "M 0 0 L 6 0 M 12 0 L 18 0 L 18 6 M 18 12 L 18 18 L 12 18 M 6 18 L 0 18 L 0 12 M 0 6 L 0 0";

        private sealed class Marker
        {
            public BaseDefinition Base, Airfield;
            public FrameworkElement Root;
            public Border Frame;
            public List<Path> Icons = new List<Path>();
            public Path Brackets;
            // ((0.25.1 TEST G6) The name: the panel (LabelFade fades it), its port's or base's line and its airfield's, null when none.)
            public FrameworkElement Label;
            public TextBlock Name, Field;
            public string Owner;
            // (0.22.1) The holders of the base and of its airfield, as last drawn: the tooltip tells what the airfield's part does.
            public string Holders;
            // The game's city for it (selection, bottom bar), looked up once.
            public CampaignCity City;
            public bool Hovered;
            // (0.25) The depot's crate badge, for a base campaign.json makes a depot (null for any other): shown while it is
            // one, held by its side (CampaignState.IsDepot), set again whenever its holder changes (Refresh).
            public FrameworkElement Depot;
            // ((1.0.1 package 7: a wrong shipyard icon showed in Blue 1985) The crane badge, for a base that is a yard of any side: shown only while
            // it is a yard of the player's side held by it (OurYard), as the Guide's legend says ("A yard of your side"); set again whenever its holder changes.
            // ((1.0.3, d23-yardicon: where ships join) Made for every port and naval base (a fleet's base may move to any of the
            // player's), shown where his new ships join now (OurYard: Shipyards.ShipJoins), set again when that changes.)
            public FrameworkElement Yard;
            // (0.22: a countdown drawn on the base)Under the marker while a landing group holds off it.
            public Border Countdown;
            public TextBlock CountdownText;
        }

        private readonly CampaignSim _sim;
        private readonly Action<BaseDefinition> _open, _openAir;
        private readonly List<Marker> _markers = new List<Marker>();
        private MapPanel _layer;
        private ObservableCollection<CampaignCity> _gameCities;
        // ((1.0.3) Where the player's new ships join (Shipyards.ShipJoins), and the holders' and fleet picks' versions it was worked out at:
        // again only when one moves, never per tick.)
        private HashSet<string> _joins;
        private (int Owners, int FleetBases) _joinsAt = (-1, -1);

        private static readonly SolidColorBrush Black = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
        private static readonly SolidColorBrush White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        private static readonly SolidColorBrush AlliedBack = new SolidColorBrush(Color.FromArgb(255, 0xDE, 0xE7, 0xF0));
        private static readonly SolidColorBrush BadgeBack = new SolidColorBrush(Color.FromArgb(255, 0x20, 0x24, 0x2A));
        private static readonly Brush AlliedIcon = AlliedGradient();
        private SolidColorBrush _hostile, _brackets, _hoverBrackets;

        // `open`: a base double-clicked (ours: its base screen; the enemy's: the test menu's inspector when on, else nothing; the
        // action decides, CampaignUI.OpenBase); `openAir`: the plane of a port drawn with its airfield
        // double-clicked (that airfield's AIR OPS).
        public BaseLayer(CampaignSim sim, Action<BaseDefinition> open, Action<BaseDefinition> openAir)
        {
            _sim = sim;
            _open = open;
            _openAir = openAir;
        }

        public void Attach()
        {
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 200, 40, 40);
            _hostile = new SolidColorBrush(hostile);
            _brackets = new SolidColorBrush(GameMapColors.SelectionBrackets.A > 0 ? GameMapColors.SelectionBrackets : Color.FromArgb(255, 255, 255, 255));
            _hoverBrackets = new SolidColorBrush(GameMapColors.SelectionBracketsHover.A > 0 ? GameMapColors.SelectionBracketsHover : Color.FromArgb(255, 128, 128, 128));
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            // Where the game's markers can't be taken off, they stay (ours on top would show every base twice).
            if (!HideGameMarkers(campaignMap))
                return;
            _layer = MapBinding.Bind(new MapPanel());
            CampaignDefinition definition = _sim.State.Definition;
            foreach (BaseDefinition b in MapLabelSet.BaseMarkers(definition))
            {
                var marker = new Marker { Base = b, Airfield = definition.ColocatedAirfield(b) };
                Build(marker);
                _markers.Add(marker);
                _layer.Children.Add(marker.Root);
                _layer.Children.Add(marker.Countdown);
            }
            // Under the units: before the campaign map's own layer.
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _layer);
            Refresh();
        }

        // ((Globe map, package 4) The markers' panel, for the datums to go under it (DatumLayer.Under); null if not made.)
        public UIElement Panel => _layer;

        // ((0.25.1 TEST G5) The bases' names, for the zoom to fade: UI/Map/LabelFade (taken out of the layout when gone). (G6) Each the panel
        // holding its one or two lines (the airfield's under a port's), so both fade together.
        public IEnumerable<UIElement> Labels => _markers.Select(m => (UIElement)m.Label);
        // (Far out, the holds' countdowns fade too; only made clear, whether they show being ShowCountdown's.)
        public IEnumerable<UIElement> Badges => _markers.Select(m => (UIElement)m.Countdown);

        private double _minorOpacity = 1, _navalOpacity = 1;

        // ((Ports and airbases disappear with the zoom, small ones first) On a zoom (LabelFade.Frame): the markers
        // faded by kind (Core/Data/BaseMarkerFade), a naval base's last; one gone is out of the layout and takes no clicks. Set only when a
        // step changes.
        public void FadeMarkers(double ppd)
        {
            double minor = BaseMarkerFade.Opacity(ppd, naval: false), naval = BaseMarkerFade.Opacity(ppd, naval: true);
            if (minor == _minorOpacity && naval == _navalOpacity)
                return;
            (_minorOpacity, _navalOpacity) = (minor, naval);
            foreach (Marker marker in _markers)
            {
                float opacity = (float)(marker.Base.kind == BaseKind.NavalBase ? naval : minor);
                if (marker.Root.Opacity != opacity)
                    marker.Root.Opacity = opacity;
                Visibility shown = opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (marker.Root.Visibility != shown)
                    marker.Root.Visibility = shown;
            }
        }

        public void Detach()
        {
            if (_layer != null && Singleton<CampaignViewModel>.InstanceExists())
            {
                MapViewModel map = Singleton<CampaignViewModel>.Instance.Map?.Map;
                map?.ForegroundElements.Remove(_layer);
                if (_gameCities != null && map?.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault() is CampaignMapViewModel campaignMap)
                    SetMapCities(campaignMap, _gameCities);
            }
            _layer = null;
            _markers.Clear();
        }

        // Each tick: holders (captures), the selection, and the countdowns of the holds off bases (0.22).
        public void Refresh()
        {
            if (_layer == null)
                return;
            object selected = Singleton<CampaignViewModel>.Instance.SelectedGroup;
            var holds = _sim.Invasions.MapCountdowns();
            // ((1.0.3) The join points moved: every marker's badge and tooltip drawn again, below.)
            bool joinsMoved = JoinsChanged();
            foreach (Marker marker in _markers)
            {
                if (joinsMoved)
                    marker.Holders = null;
                ShowCountdown(marker, holds);
                string owner = _sim.State.OwnerOf(marker.Base.id);
                string holders = owner + "|" + (marker.Airfield != null ? _sim.State.OwnerOf(marker.Airfield.id) : "") + "|" + _sim.State.DefendersVersion + "|" + _sim.State.LandUnitsLost.Count + "|" + _sim.GuestLossRevision + "|" + LandSites.AirSightOut(_sim.State, marker.Base);
                if (holders != marker.Holders)
                {
                    marker.Holders = holders;
                    marker.Owner = owner;
                    bool ours = _sim.State.IsPlayerSide(owner);
                    marker.Frame.Background = ours ? AlliedBack : _hostile;
                    foreach (Path icon in marker.Icons)
                        icon.Fill = ours ? AlliedIcon : White;
                    // ((0.25.1 TEST G6) The name in its holder's tint, the airfield's line in its own holder's.)
                    marker.Name.Foreground = ours ? OurName : EnemyName;
                    if (marker.Field != null)
                        marker.Field.Foreground = _sim.State.IsPlayerSide(_sim.State.OwnerOf(marker.Airfield.id)) ? OurField : EnemyField;
                    marker.Root.ToolTip = Describe(marker);
                    if (marker.Depot != null)
                        marker.Depot.Visibility = _sim.State.IsDepot(marker.Base) ? Visibility.Visible : Visibility.Collapsed;
                    if (marker.Yard != null)
                        marker.Yard.Visibility = OurYard(marker.Base) ? Visibility.Visible : Visibility.Collapsed;
                }
                ShowBrackets(marker, selected);
            }
        }

        // (0.22: a countdown drawn on the base)A landing group holding off the base: under its marker, "Falls 13:00Z (3 h 12 min)"
        // (ours, in the alert's red) or "Ours 13:00Z (3 h 12 min)" (the enemy's), the soonest when several; none, hidden.
        private void ShowCountdown(Marker marker, List<Invasions.Countdown> holds)
        {
            Invasions.Countdown hold = null;
            foreach (var entry in holds)
                if (entry.Since.HasValue && (entry.Base == marker.Base.id || entry.Base == marker.Airfield?.id) &&
                    (hold == null || entry.Since < hold.Since)) hold = entry;
            if (hold == null)
            {
                marker.Countdown.Visibility = Visibility.Collapsed;
                return;
            }
            double left = Invasions.HoursToGo(hold.Since.Value, _sim.State.Now);
            bool ours = _sim.State.IsPlayerSide(_sim.State.OwnerOf(hold.Base));
            // (The clock stops while the defender's warships are within 20 nm of the landing.)
            bool stopped = hold.Paused;
            // ("Falls 13:00Z (3 h 12 min)", as the alert gives the time; stopped, the time left.)
            marker.CountdownText.Text = (ours ? "Falls " : "Ours ") + (stopped ? $"{TimeText.Span(left)} after it runs again (stopped)" : TimeText.Countdown(_sim.State.Now, left));
            marker.Countdown.Background = ours ? CountdownOurs : CountdownTheirs;
            marker.Countdown.Visibility = Visibility.Visible;
        }

        private static readonly SolidColorBrush CountdownOurs = new SolidColorBrush(Color.FromArgb(230, 0xC0, 0x30, 0x30));
        private static readonly SolidColorBrush CountdownTheirs = new SolidColorBrush(Color.FromArgb(230, 0x2E, 0x6E, 0x9E));

        // As the game's markers: brackets in the selection colour when selected, in the hover colour under the mouse. ((Tutorial lessons:
        // orange brackets mark a base the same way) A base the lesson names (Point): its brackets in the mod's
        // orange, 2 px, whenever it is not selected.
        private void ShowBrackets(Marker marker, object selected)
        {
            bool isSelected = marker.City != null && selected == marker.City;
            bool pointed = _pointed != null && (_pointed.Contains(marker.Base.id) || marker.Airfield != null && _pointed.Contains(marker.Airfield.id));
            Visibility shown = isSelected || pointed || marker.Hovered ? Visibility.Visible : Visibility.Collapsed;
            if (marker.Brackets.Visibility != shown)
                marker.Brackets.Visibility = shown;
            Brush stroke = isSelected ? _brackets : pointed ? LessonBrackets : _hoverBrackets;
            if (marker.Brackets.Stroke != stroke)
                marker.Brackets.Stroke = stroke;
            float thickness = pointed && !isSelected ? 2 : 1;
            if (marker.Brackets.StrokeThickness != thickness)
                marker.Brackets.StrokeThickness = thickness;
        }

        // ((Tutorial lessons) The bases the lesson brackets (UI/Map/LessonLayer, when the lesson changes; null: none), shown at once.)
        private ISet<string> _pointed;
        private static readonly SolidColorBrush LessonBrackets = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));

        public void Point(ISet<string> bases)
        {
            _pointed = bases;
            Refresh();
        }

        // The game draws its CampaignCity items from CampaignMapViewModel.MapCities (a view of CampaignMain.Cities, its
        // setter protected): an empty list there takes them off the map, the cities themselves untouched. False when
        // they couldn't be taken off.
        private bool HideGameMarkers(CampaignMapViewModel campaignMap)
        {
            if (campaignMap == null)
            {
                Plugin.Log.LogWarning("Base markers: no campaign map layer; the game's markers stay.");
                return false;
            }
            ObservableCollection<CampaignCity> cities = campaignMap.MapCities;
            if (!SetMapCities(campaignMap, new ObservableCollection<CampaignCity>()))
                return false;
            _gameCities = cities;
            return true;
        }

        private static bool SetMapCities(CampaignMapViewModel campaignMap, ObservableCollection<CampaignCity> cities)
        {
            try
            {
                System.Reflection.MethodInfo setter = typeof(CampaignMapViewModel).GetProperty(nameof(CampaignMapViewModel.MapCities))?.GetSetMethod(true);
                System.Reflection.MethodInfo notify = typeof(CampaignMapViewModel).GetMethod("OnPropertyChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                    null, new[] { typeof(string) }, null);
                if (setter == null || notify == null)
                {
                    Plugin.Log.LogWarning("Base markers: the game's MapCities can't be set; its markers stay.");
                    return false;
                }
                setter.Invoke(campaignMap, new object[] { cities });
                // (Its setter doesn't notify: the game raises the change itself after setting it, LinkContents.)
                notify.Invoke(campaignMap, new object[] { nameof(CampaignMapViewModel.MapCities) });
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Base markers: can't swap the game's ({e.Message}); its markers stay.");
                return false;
            }
        }

        private static CampaignCity CityOf(BaseDefinition b) => Singleton<CampaignMain>.Instance.Cities.FirstOrDefault(c => c.Name == b.name);

        private void Build(Marker marker)
        {
            BaseDefinition b = marker.Base;
            bool minor = b.kind == BaseKind.Port;
            float size = minor ? Minor : Full;
            var icons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (string geometry in b.kind == BaseKind.AirBase ? new[] { Plane } : marker.Airfield != null ? new[] { Anchor, Plane } : new[] { Anchor })
            {
                var icon = new Path { Data = Geometry.Parse(geometry), Stretch = Stretch.Uniform, Width = size - 5, Height = size - 5, Margin = new Thickness(1, 0, 1, 0) };
                marker.Icons.Add(icon);
                // (0.22.1, a player: "Ominato - Misawa AB has same icon") The plane of a port drawn with its airfield acts for
                // the airfield: double-clicked, its AIR OPS when the airfield is ours (the rest of the marker opens the port's base
                // screen; a double-click it can't act on goes on to the marker, as before). A single click goes on to the marker
                // (selection). The plane's box takes the click (a near-clear background, as the marker's own), not only its shape.
                if (geometry != Plane || marker.Airfield == null)
                {
                    icons.Children.Add(icon);
                }
                else
                {
                    BaseDefinition airfield = marker.Airfield;
                    var hit = new Border { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Child = icon };
                    icons.Children.Add(hit);
                    // The airfield lost while the port is still ours: the double-click still goes to AIR OPS, which
                    // says in one line that the field is in enemy hands. A marker wholly the enemy's: on to the marker, as before.
                    BaseDefinition port = marker.Base;
                    hit.MouseLeftButtonDown += (sender, args) =>
                    {
                        if (args.ClickCount < 2 || DrawingTools.InUse
                            || !_sim.State.IsPlayerSide(_sim.State.OwnerOf(airfield.id)) && !_sim.State.IsPlayerSide(_sim.State.OwnerOf(port.id)))
                            return;
                        try
                        {
                            _openAir(airfield);
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.LogError($"Air base {airfield.name}: {e}");
                        }
                        args.Handled = true;
                    };
                }
            }
            float width = size * marker.Icons.Count - (marker.Icons.Count - 1) * 3;
            marker.Frame = new Border { Width = width, Height = size, BorderBrush = Black, BorderThickness = new Thickness(1), Child = icons };
            var symbol = new Grid { Width = width + 6, Height = size + 6 };
            symbol.Children.Add(marker.Frame);
            marker.Frame.HorizontalAlignment = HorizontalAlignment.Center;
            marker.Frame.VerticalAlignment = VerticalAlignment.Center;
            marker.Brackets = new Path { Data = Geometry.Parse(Brackets), Stretch = Stretch.Fill, Stroke = _brackets, StrokeThickness = 1, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            symbol.Children.Add(marker.Brackets);
            // ((1.0.3, "1. Where ships join") Every port and naval base: a fleet's base may become any of them.)
            if (b.kind != BaseKind.AirBase)
            {
                marker.Yard = BadgeOf(Crane, HorizontalAlignment.Right, VerticalAlignment.Top, "Shipyard");
                marker.Yard.Visibility = OurYard(b) ? Visibility.Visible : Visibility.Collapsed;
                symbol.Children.Add(marker.Yard);
            }
            // (0.25: added here only if a depot when the map was built, it stayed or stayed off when the depot changed hands.)
            if (b.depot)
            {
                marker.Depot = BadgeOf(Crate, HorizontalAlignment.Right, VerticalAlignment.Bottom, "Depot");
                symbol.Children.Add(marker.Depot);
            }

            // An airfield near a port's marker puts its name on the left.
            bool left = MapLabelSet.BaseNameLeft(_sim.State.Definition, b);
            // ((0.25.1 TEST G6)The name in small spaced capitals in its holder's tint over a dark halo; a
            // port drawn with its airfield on two lines, the port's on top, the airfield's below, smaller and muted (each in its own
            // holder's tint: Refresh). The game's font (inherited: Roboto). Its opacity and visibility are LabelFade's alone.)
            // (A naval base's name 12 px, a minor port's and a lone airfield's 11.)
            marker.Name = LabelLine(b.name, b.kind == BaseKind.NavalBase ? NameSize : MinorNameSize, (int)MapLabelSet.BaseNameSpacing, left);
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) };
            label.Children.Add(marker.Name);
            if (marker.Airfield != null)
            {
                marker.Field = LabelLine(marker.Airfield.name, FieldSize, (int)MapLabelSet.BaseFieldSpacing, left);
                label.Children.Add(marker.Field);
            }
            marker.Label = label;
            // What the map's clicks see under the pointer (the game's broker passes on the DataContext of what it hits): a
            // right-click on an enemy port with one of our task forces selected opens the naval assault on it (0.20:
            // Game/Patches/RightClickOrdersPatch). (A port with its airfield: the port.)
            StackPanel root = MapLabelLook.BaseRow(symbol, label, left);
            root.DataContext = b;
            // The symbol's centre on the base: the panel's edge at the point, moved back by half the symbol.
            root.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            root.VerticalAlignment = VerticalAlignment.Center;
            root.RenderTransform = new TranslateTransform { X = (left ? 1 : -1) * (width + 6) / 2 };
            MapPanel.SetLocation(root, GameGeo.Location(new GeoPoint(b.lat, b.lon)));
            marker.City = CityOf(b);
            // The hold's countdown under the symbol (0.22), hidden until a landing group holds off it.
            marker.CountdownText = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = White, Margin = new Thickness(4, 0, 4, 1) };
            marker.Countdown = new Border
            {
                Child = marker.CountdownText,
                BorderBrush = Black,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform { Y = size / 2 + 5 },
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            MapPanel.SetLocation(marker.Countdown, GameGeo.Location(new GeoPoint(b.lat, b.lon)));
            root.MouseEnter += (sender, args) => Hover(marker, true);
            root.MouseLeave += (sender, args) => Hover(marker, false);
            root.MouseLeftButtonDown += (sender, args) =>
            {
                // A map tool in use (a drawing tool, a mission area being placed): the click is the tool's, not a selection.
                if (DrawingTools.InUse)
                    return;
                try
                {
                    if (marker.City != null)
                        Singleton<CampaignViewModel>.Instance.SelectedGroup = marker.City;
                    // (Any base's: `open` decides, see the constructor.)
                    if (args.ClickCount >= 2)
                        _open(b);
                    Refresh();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Base {b.name}: {e}");
                }
                args.Handled = true;
            };
            marker.Root = root;
        }

        private void Hover(Marker marker, bool over)
        {
            marker.Hovered = over;
            if (Singleton<CampaignViewModel>.InstanceExists())
                ShowBrackets(marker, Singleton<CampaignViewModel>.Instance.SelectedGroup);
        }

        // ((0.25.1 TEST G6)The names' look: the side's tint, pale red (#F1D9D6) for the enemy, pale blue for ours, the
        // airfield's line muted; a dark halo round the letters; the name 12 px medium, the airfield's 10 px; letter-spaced capitals.)
        private const float NameSize = (float)MapLabelSet.BaseNameSize, MinorNameSize = (float)MapLabelSet.BaseMinorNameSize, FieldSize = (float)MapLabelSet.BaseFieldSize, HaloPx = 3;
        private static readonly SolidColorBrush EnemyName = new SolidColorBrush(Color.FromArgb(255, 0xF1, 0xD9, 0xD6)), EnemyField = new SolidColorBrush(Color.FromArgb(255, 0xC9, 0xB8, 0xB5)),
            OurName = new SolidColorBrush(Color.FromArgb(255, 0xD6, 0xE4, 0xF1)), OurField = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xC0, 0xD0)),
            Halo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30));

        // A line of a base's name (its tint set by Refresh); `right`: lined up on the right, beside a symbol on its right.
        // ((Rework M1f-3) At the Options' map label size: MapLabels.)
        private static TextBlock LabelLine(string text, float size, int spacing, bool right) => MapLabels.Sized(new TextBlock
        {
            Text = text.ToUpperInvariant(), FontWeight = FontWeight.Medium, CharacterSpacing = spacing,
            Foreground = White, Stroke = Halo, StrokeThickness = HaloPx,
            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left,
        }, size);

        private static FrameworkElement BadgeOf(string glyph, HorizontalAlignment horizontal, VerticalAlignment vertical, string what) => new Border
        {
            Width = Badge,
            Height = Badge,
            Background = BadgeBack,
            BorderBrush = Black,
            BorderThickness = new Thickness(0.5f),
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical,
            IsHitTestVisible = false,
            Child = new Path { Data = Geometry.Parse(glyph), Stretch = Stretch.Uniform, Stroke = White, StrokeThickness = 1, Margin = new Thickness(1) },
        };

        // ((1.0.1 package 7) A yard of the player's side, held by it: a base its nations build at (campaign.json "yards", "yardChoices",
        // "aircraftYards"), or one marked "shipyard" of its own; the enemy's yards (Cam Ranh, Shanghai, Vladivostok for blue in Island by Island) no.)
        // ((1.0.3, d23-yardicon: where ships join) Now where the player's new ships really join: each of his fleets'
        // base under the depot chain (Darwin for the Australian Fleet), else his nations' yards (Shipyards.ShipJoins); "yardChoices" and
        // "aircraftYards" are no longer read for delivery (rework A).)
        private bool OurYard(BaseDefinition b) => b != null && _joins != null && _joins.Contains(b.id) && _sim.State.IsPlayerSide(_sim.State.OwnerOf(b.id));

        // Whether the join points have moved since last worked out (a base changed hands, a fleet's base picked), worked out again if so.
        private bool JoinsChanged()
        {
            var at = (_sim.State.OwnersVersion, _sim.State.FleetBasesVersion);
            if (_joins != null && at == _joinsAt)
                return false;
            _joinsAt = at;
            _joins = _sim.State.PlayerSideId == null ? new HashSet<string>() : _sim.Shipyards.ShipJoins(_sim.State.PlayerSideId);
            return true;
        }

        // "Yokosuka: naval base, depot, shipyard, with NAF Atsugi (airfield) · ours", and for a port drawn with an airfield of
        // ours, a second line on what the airfield's part does.
        private string Describe(Marker marker)
        {
            BaseDefinition b = marker.Base;
            var what = new List<string> { b.kind == BaseKind.NavalBase ? "naval base" : b.kind == BaseKind.Port ? "port" : "airfield" };
            if (_sim.State.IsDepot(b))
                what.Add("depot");
            if (OurYard(b))
                what.Add("your new ships join here");
            bool ours = _sim.State.IsPlayerSide(marker.Owner);
            string holder = ours ? "ours" : "enemy";
            string text = $"{b.name}: {string.Join(", ", what)}" + (marker.Airfield != null ? $", with {marker.Airfield.name} (airfield)" : "") + $" · {holder}";
            // (0.22.1) What the airfield's part of the marker does: a flight right-clicked onto it lands there
            // (Game/Patches/RightClickOrdersPatch), the plane double-clicked opens its AIR OPS. (An airfield alone needs no
            // telling: a flight right-clicked on it always landed there.)
            BaseDefinition field = marker.Airfield;
            if (field != null && _sim.State.IsPlayerSide(_sim.State.OwnerOf(field.id)))
                text += System.Environment.NewLine
                        + $"Right-click it with a flight selected: the flight lands at {field.name}. Double-click the plane: {field.name}'s AIR OPS.";
            // ((Rework D3) Its weight in the war, new rules: "Key base: -15 war will if lost (+7 back if its own side retakes it)"; its airfield's too.)
            if (WarWillView.BaseLine(_sim.State, b) is string weight)
                text += System.Environment.NewLine + weight + (field != null ? $"; {field.name}: {WarWillView.BaseLine(_sim.State, field)}" : "");
            // (Ours only: what stands at an enemy base is what we have seen of it, the Intelligence panel's.)
            if (ours)
                text += System.Environment.NewLine + _sim.Invasions.DefencesLine(b);
            return text;
        }

        // The game's fill for an allied base's icon: blue, darkening to the bottom.
        private static Brush AlliedGradient()
        {
            var gradient = new LinearGradientBrush { StartPoint = new Point(0.5f, 0), EndPoint = new Point(0.5f, 1) };
            gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x35, 0x69, 0x91), Offset = 0.496f });
            gradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 0x27, 0x29, 0x2A), Offset = 1 });
            return gradient;
        }
    }
}
