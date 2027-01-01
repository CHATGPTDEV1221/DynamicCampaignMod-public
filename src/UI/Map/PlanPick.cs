using System;
using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using MapControl;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework G5) Placing a planned operation's hold
    // area (a barrier's, a submarine hunt's) on the campaign map, as MissionPick places a mission's: an interaction state pushed onto the map's
    // state manager, so the map's clicks are its own while it lasts. The Admiralty window is put away first (CampaignUI: PlaceOnMap), a banner
    // under the top bar says what is placed (the operation and phase; Esc, Cancel), the staff's point ghosted where it stands, and the area at
    // the type's own radius (placed, not sized) follows the mouse with its radius beside it, a faint line back to the staff's point.
    // A left click on the map places it at the next frame (Frame: the game hands the mouse-down on to what lies under it, which must still see
    // the state, as MissionPick's); the planner sets it (Admiralty.SetArea: moved to the nearest sea) and the window comes back. A right click,
    // the banner's Cancel or Esc (Game/Patches/PauseMenuPatch ends the state, no pause menu) calls it off and brings the window back with the
    // area where it was; anything else that ends the map tools (another tool, a screen opening, the screen taken down) ends it quietly.
    // Nothing is done per frame while nothing is placed: Frame is called only while Active, the drawing moves with the mouse's own events.
    internal static class PlanPick
    {
        private static readonly SolidColorBrush SandLine = new SolidColorBrush(Color.FromArgb(255, 0xD5, 0xA8, 0x76));
        private static readonly SolidColorBrush SandFill = new SolidColorBrush(Color.FromArgb(48, 0xC8, 0xB0, 0x7A));
        private static readonly SolidColorBrush SandFaint = new SolidColorBrush(Color.FromArgb(128, 0xD5, 0xA8, 0x76));
        private static readonly SolidColorBrush SandDim = new SolidColorBrush(Color.FromArgb(90, 0xD5, 0xA8, 0x76));
        private static readonly SolidColorBrush Plate = new SolidColorBrush(Color.FromArgb(235, 0x1E, 0x1F, 0x22));
        private static readonly SolidColorBrush Ink = new SolidColorBrush(Color.FromArgb(255, 0xD7, 0xD7, 0xD7));
        private static readonly SolidColorBrush Grey = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));
        // The banner's place under the top bar (at 100 %).
        private const double BannerTop = 66;

        private static PlaceState _state;
        private static PlanPlacing _request;
        private static Action _back;
        private static bool _escapeSeen;
        private static Grid _root;
        private static Canvas _lines;
        private static MapPanel _panel;
        private static MapEllipse _circle, _ghost;
        private static MapPolyline _link;
        private static Ellipse _dot;
        private static Border _radius, _staffLabel;
        private static FrameworkElement _banner;

        public static bool Active => _state != null;

        // The area placed for `request`; `back` brings the Admiralty window back when it is placed or called off. Null, or why not.
        public static string Begin(PlanPlacing request, Action back)
        {
            if (request?.Place == null)
                return "Nothing to place.";
            InteractionStateManager manager = Singleton<CampaignViewModel>.InstanceExists() ? Singleton<CampaignViewModel>.Instance.StateManager : null;
            if (manager == null)
                return "The map can't take an area now.";
            End(false);
            // (Any other tool or area pick in use ends first.)
            DrawingTools.Leave(manager);
            _request = request;
            _back = back;
            _state = new PlaceState(manager);
            manager.PushState(_state);
            try
            {
                Draw();
                Lay();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Placing an area: {e}");
            }
            return null;
        }

        // Called off (the banner's Cancel): the window back, the area where it was.
        public static void Cancel() => End(true);

        // While Active, every frame: a click placed becomes the area (outside the click); a right click calls it off; the state gone (Esc: the
        // pause menu's patch ended it this frame or the last; else another tool or screen) ends it.
        public static void Frame()
        {
            PlaceState state = _state;
            if (state == null)
                return;
            bool escape = !Game.Session.SharedCampaign.PanelKeys && UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape);
            bool current = Singleton<CampaignViewModel>.InstanceExists() && ReferenceEquals(Singleton<CampaignViewModel>.Instance.StateManager?.CurrentState.Value, state);
            if (!current)
            {
                End(escape || _escapeSeen);
                return;
            }
            // (Esc while it is still the map's state: the pause menu's patch ends it, seen at the next frame.)
            _escapeSeen = escape;
            if (state.CalledOff)
            {
                End(true);
                return;
            }
            if (state.Placed is GeoPoint at)
            {
                PlanPlacing request = _request;
                Action back = _back;
                _back = null;
                End(false);
                try
                {
                    request.Place(at);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Placing an area: {e}");
                }
                back?.Invoke();
            }
        }

        private static void End(bool back)
        {
            PlaceState state = _state;
            Action again = _back;
            _state = null;
            _request = null;
            _back = null;
            _escapeSeen = false;
            if (_root != null)
            {
                if (Singleton<CampaignViewModel>.InstanceExists())
                    Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
                _root = null;
                _lines = null;
                _panel = null;
                _circle = _ghost = null;
                _link = null;
                _dot = null;
                _radius = _staffLabel = null;
            }
            if (_banner != null)
            {
                (_banner.Parent as Panel)?.Children.Remove(_banner);
                UiScale.Forget("planbanner");
                _banner = null;
            }
            if (state != null && Singleton<CampaignViewModel>.InstanceExists() && ReferenceEquals(state.Manager.CurrentState.Value, state))
                state.Manager.PopState<PlaceState>(normal: false);
            if (back && state != null)
                again?.Invoke();
        }

        // The map's part: the staff's point ghosted (its label), the area being placed and its centre, its radius, the line back.
        private static void Draw()
        {
            GeoPoint staff = _request.Staff;
            double nm = Math.Max(1, _request.RadiusNm);
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            _ghost = Ring(staff, nm, SandFaint, null, 1.5f, "4,3");
            _ghost.Visibility = Visibility.Visible;
            _staffLabel = Label("the staff's point", SandLine, 12);
            _staffLabel.HorizontalAlignment = HorizontalAlignment.Left;
            _staffLabel.VerticalAlignment = VerticalAlignment.Center;
            _staffLabel.Margin = new Thickness(6, 0, 0, 0);
            MapPanel.SetLocation(_staffLabel, GameGeo.Location(GeoPoint.Offset(staff, 90, nm)));
            _panel.Children.Add(_staffLabel);
            _circle = Ring(staff, nm, SandLine, SandFill, 2f, null);
            _dot = new Ellipse { Width = 6, Height = 6, Fill = SandLine, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            _panel.Children.Add(_dot);
            _radius = Label($"{nm:0} nm radius", Ink, 13);
            _radius.HorizontalAlignment = HorizontalAlignment.Left;
            _radius.VerticalAlignment = VerticalAlignment.Bottom;
            _radius.Margin = new Thickness(8, 0, 0, 6);
            _radius.BorderBrush = SandLine;
            _radius.BorderThickness = new Thickness(1);
            _radius.Visibility = Visibility.Collapsed;
            _panel.Children.Add(_radius);
            _link = new MapPolyline { Stroke = SandDim, StrokeThickness = 1.5f, StrokeDashArray = "5,5", IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_link);
            _lines.Children.Add(_link);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        private static MapEllipse Ring(GeoPoint at, double nm, Brush stroke, Brush fill, float thickness, string dash)
        {
            var ring = new MapEllipse
            {
                Stroke = stroke,
                Fill = fill,
                StrokeThickness = thickness,
                StrokeDashArray = dash,
                IsHitTestVisible = false,
                Center = GameGeo.Position(at),
                SemiMajorAxis = (float)(nm / 60),
                SemiMinorAxis = GlobeMap.EastAxis(nm, at.Lat),
                Visibility = Visibility.Collapsed,
            };
            MapBinding.Bind(ring);
            _panel.Children.Add(ring);
            return ring;
        }

        private static Border Label(string text, Brush ink, float size) => new Border
        {
            Background = Plate,
            Padding = new Thickness(6, 1, 6, 2),
            IsHitTestVisible = false,
            Child = MapLabels.Sized(new TextBlock { Text = text, Foreground = ink }, size),
        };

        // The mouse moved over the map: the area, its centre, its radius and the line back follow it.
        private static void Follow(GeoPoint at, MapBase map)
        {
            if (_circle == null)
                return;
            if (map != null)
            {
                if (_circle.ParentMap == null)
                    _circle.ParentMap = map;
                if (_ghost.ParentMap == null)
                    _ghost.ParentMap = map;
                if (_link.ParentMap == null)
                    _link.ParentMap = map;
            }
            double nm = Math.Max(1, _request?.RadiusNm ?? 1);
            _circle.Center = GameGeo.Position(at);
            _circle.SemiMajorAxis = (float)(nm / 60);
            _circle.SemiMinorAxis = GlobeMap.EastAxis(nm, at.Lat);
            _circle.Visibility = Visibility.Visible;
            MapPanel.SetLocation(_dot, GameGeo.Location(at));
            _dot.Visibility = Visibility.Visible;
            MapPanel.SetLocation(_radius, GameGeo.Location(GeoPoint.Offset(at, 55, nm)));
            _radius.Visibility = Visibility.Visible;
            GeoPoint staff = _request?.Staff ?? at;
            // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
            _link.Locations = new[] { GameGeo.PositionAlong(staff, staff), GameGeo.PositionAlong(staff, at) };
            _link.Visibility = GeoPoint.DistanceNm(staff, at) > nm ? Visibility.Visible : Visibility.Collapsed;
        }

        // The banner under the top bar, at the mod's scale, over the map (its Cancel the only thing it takes clicks for).
        private static void Lay()
        {
            if (!(CampaignView.Instance?.Content is Grid root))
                return;
            var model = new PlanBanner(_request.Heading, $"Place {_request.What}:", " click the sea");
            _banner = XamlLoader.Load("PlanPickBanner.xaml");
            _banner.DataContext = model;
            GameTheme.Fallbacks(_banner, "Placing");
            UiScale.Apply("planbanner", _banner);
            _banner.Margin = new Thickness(0, (float)(BannerTop * UiScale.Factor), 0, 0);
            Grid.SetRowSpan(_banner, Math.Max(1, root.RowDefinitions.Count));
            Grid.SetColumnSpan(_banner, Math.Max(1, root.ColumnDefinitions.Count));
            root.Children.Add(_banner);
        }

        private sealed class PlaceState : InteractionState
        {
            public readonly InteractionStateManager Manager;
            // Where the area was placed (set at the next frame); right-clicked.
            public GeoPoint? Placed;
            public bool CalledOff;

            public PlaceState(InteractionStateManager manager)
            {
                Manager = manager;
                CursorName = "drawcircle";
            }

            public override HitTestResultBehavior MouseAction(object v, RoutedEventArgs args, GeoPosition mousePosition, MapBase map, ref bool handled)
            {
                if (Game.Session.SharedCampaign.PanelHit)
                {
                    handled = true;
                    return HitTestResultBehavior.Stop;
                }
                // The wheel zooms the map as ever.
                if (args is MouseWheelEventArgs)
                    return base.MouseAction(v, args, mousePosition, map, ref handled);
                if (Placed != null || CalledOff)
                {
                    handled = true;
                    return HitTestResultBehavior.Stop;
                }
                GeoPoint at = GameGeo.FromGame(mousePosition._latitude, mousePosition._longitude);
                Follow(at, map);
                if (args is MouseButtonEventArgs button)
                {
                    if (button.RightButton == MouseButtonState.Pressed)
                        CalledOff = true;
                    else if (button.LeftButton == MouseButtonState.Pressed)
                        Placed = at;
                    handled = true;
                }
                return HitTestResultBehavior.Stop;
            }
        }
    }

    // ((Frame 2) The placing banner's words: what is placed (the operation and phase), how, and its Cancel.)
    public sealed class PlanBanner : ViewModel
    {
        internal PlanBanner(string heading, string what, string how)
        {
            Heading = heading;
            What = what;
            How = how;
            CancelCommand = Command("Placing cancel", PlanPick.Cancel);
        }

        public string Heading { get; }
        public string What { get; }
        public string How { get; }
        public ICommand CancelCommand { get; }

        public override void Refresh()
        {
        }
    }
}
