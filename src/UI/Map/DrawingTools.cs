using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using MapControl;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using UniRx;

namespace DynamicCampaignMod.UI.Map
{
    // The tactical map's drawing tools on the campaign map: the game's own drawing layer (MapDrawingLayer, drawn by its
    // templates, as the battle map, the mission editor and the task force campaign's map do) and its tools, entered as
    // the game does it, by pushing their interaction state onto the campaign map's state manager
    // (CampaignViewModel.StateManager, which the map follows): ruler (Shift for a chain), range ring, marker, area
    // (polygon), text, eraser; and Clear. The buttons are on the strategy bar's strip, the active tool lit (clicked again
    // it ends). The drawings last the campaign session, battles included (the layer is kept while the campaign map is
    // taken down for a battle; a drawing whose anchor went with it is dropped). Another screen (the deployment scene,
    // the base screen) ends the tool in use (EndTool).
    public sealed class DrawingTools : ViewModel
    {
        // ((Rework M1g-3)The flyout's tool in use: the mod's orange behind a dark glyph; the others the game's icon grey.)
        private static readonly Brush Lit = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        private static readonly Brush Dark = new SolidColorBrush(GameTheme.HeaderGrey);
        private static readonly Brush Unlit = new SolidColorBrush(GameTheme.IconGrey);
        private static readonly Brush None = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        // ((Rework M1g-3) The seven tools folded into one button on the strip, showing the tool in use; each tool's glyph (the
        // flyout's own, as StrategyBar.xaml draws them), its name and how it is used.
        private static readonly Dictionary<Type, (string Name, string Glyph, string Hint)> Tools = new Dictionary<Type, (string, string, string)>
        {
            [typeof(RulerInteractionState)] = ("Ruler", "M 0 0 L -6.364 -6.364 M -6.364 -6.364 L 16.2635 -28.9914 M 16.2635 -28.9914 L 22.6274 -22.6274 M 22.6274 -22.6274 L 0 0 M -3.5355 -9.1924 L 0 -5.6569 M -0.7071 -12.0208 L 1.4142 -9.8995 M 2.1213 -14.8492 L 5.6569 -11.3137 M 4.9497 -17.6777 L 7.0711 -15.5563 M 7.7782 -20.5061 L 11.3137 -16.9706 M 10.6066 -23.3345 L 12.7279 -21.2132 M 13.435 -26.163 L 16.9706 -22.6274",
                "click its start, then its end; Shift goes on; right-click cancels"),
            [typeof(RingInteractionState)] = ("Range ring", "M 0 7 L 9 2 M 3 3 L 8 8 M 9 2 L 11 0 M 9 2 L 4 11 M 10 1 A 1 1 0 0 0 8 3 A 1 1 0 0 0 10 1",
                "click its centre, then its edge; right-click cancels"),
            [typeof(MarkerInteractionState)] = ("Marker", "M 0 15 L 4 19 M 0 19 L 4 15 M 5 14 L 6 10 M 5 14 L 9 13 M 9 13 L 6 10 L 16 0 L 19 3 Z",
                "click to place it; Shift places more"),
            [typeof(PolygonInteractionState)] = ("Area", "M 0 -5 A 1 1 0 0 0 0 -7 A 1 1 0 0 0 0 -5 M 7 0 A 1 1 0 0 0 9 0 A 1 1 0 0 0 7 0 M 4 9 A 1 1 0 0 0 6 9 A 1 1 0 0 0 4 9 M -4 9 A 1 1 0 0 0 -6 9 A 1 1 0 0 0 -4 9 M -9 0 A 1 1 0 0 0 -7 0 M -7 0 A 1 1 0 0 0 -9 0 M -8 0 L 0 -6 L 8 0 L 5 9 L -5 9 M -8 0 L -5 9",
                "click its corners, the first or last again to finish"),
            [typeof(TextInteractionState)] = ("Text", "M 2,3 L 18,3 M 10,3 L 10,19 M 7,19 L 13,19", "click to place it, type, Enter"),
            [typeof(EraseInteractionState)] = ("Eraser", "M 0 10 L 2 12 M 2 12 L 6 12 M 6 12 L 8 10 M 0 10 L 4 6 M 4 6 L 8 10 L 14 4 L 10 0 Z",
                "click a drawing to remove it; Shift removes more"),
        };
        private static readonly Dictionary<Type, Geometry> Glyphs = new Dictionary<Type, Geometry>();

        // The session's drawings, kept across battles (Forget: the campaign closed).
        private static MapDrawingLayer _kept;
        private MapDrawingLayer _layer;
        private int _guestRevision;
        private long _lastRepair;
        private bool _edited;
        private System.Runtime.CompilerServices.ConditionalWeakTable<IDrawing, object> _failed;
        private float _nextShare;
        private IDisposable _watch;
        private Type _tool;

        public DrawingTools()
        {
            RulerCommand = Tool("Ruler", typeof(RulerInteractionState), (manager, layer) => new RulerInteractionState(manager, layer));
            RingCommand = Tool("Range ring", typeof(RingInteractionState), (manager, layer) => new RingInteractionState(manager, layer));
            MarkerCommand = Tool("Marker", typeof(MarkerInteractionState), (manager, layer) => new MarkerInteractionState(manager, layer));
            AreaCommand = Tool("Area", typeof(PolygonInteractionState), (manager, layer) => new PolygonInteractionState(manager, layer));
            TextCommand = Tool("Text", typeof(TextInteractionState), (manager, layer) => new TextInteractionState(manager, layer));
            EraseCommand = Tool("Eraser", typeof(EraseInteractionState), (manager, layer) => new EraseInteractionState(manager, layer));
            ClearCommand = Command("Clear drawings", () =>
            {
                EndTool();
                // ((The range ring)The layer's own Clear, not its collection's: a collection cleared tells no item removed
                // (a Reset), and the rings, lines and areas now drawn by the game's line renderer would stay on the globe.)
                _layer?.Clear();
                _edited = true;
                Game.Session.CampaignSession.Sim?.RemoteSeat?.Chart.BeginEdit();
                GlobeIdle.Wake(GlobeIdle.Sources);
                FlyoutOpen = false;
            });
        }

        public ICommand RulerCommand { get; }
        public ICommand RingCommand { get; }
        public ICommand MarkerCommand { get; }
        public ICommand AreaCommand { get; }
        public ICommand TextCommand { get; }
        public ICommand EraseCommand { get; }
        public ICommand ClearCommand { get; }

        // ((Rework O6: the INTEL toggles as a second row in the drawing-tools flyout) The INTEL row's six switches (IntelLayers).
        public List<IntelToggle> IntelToggles { get; internal set; } = new List<IntelToggle>();
        // The LAYERS row above it: the map layers and Weather (IntelLayers.MakeLayers).
        public List<IntelToggle> LayerToggles { get; internal set; } = new List<IntelToggle>();

        // The tool in use, lit: its glyph dark on the mod's orange (Back), the others grey.
        public Brush RulerBrush => Brush(typeof(RulerInteractionState));
        public Brush RingBrush => Brush(typeof(RingInteractionState));
        public Brush MarkerBrush => Brush(typeof(MarkerInteractionState));
        public Brush AreaBrush => Brush(typeof(PolygonInteractionState));
        public Brush TextBrush => Brush(typeof(TextInteractionState));
        public Brush EraseBrush => Brush(typeof(EraseInteractionState));
        public Brush RulerBack => Back(typeof(RulerInteractionState));
        public Brush RingBack => Back(typeof(RingInteractionState));
        public Brush MarkerBack => Back(typeof(MarkerInteractionState));
        public Brush AreaBack => Back(typeof(PolygonInteractionState));
        public Brush TextBack => Back(typeof(TextInteractionState));
        public Brush EraseBack => Back(typeof(EraseInteractionState));
        private Brush Brush(Type tool) => _tool == tool ? Dark : Unlit;
        private Brush Back(Type tool) => _tool == tool ? Lit : None;

        // ((Rework M1g-3)The strip's one Drawing tools button: its flyout open or shut; lit while a tool is in use; showing that tool's
        // glyph (the ruler's when none); its tooltip and the flyout's line saying which, and how it is used.)
        private bool _flyoutOpen;
        // (BeforeFlyoutOpens, CampaignUI's, runs just before the flyout turns open, so its offset is in place before
        // the Popup opens (as the game sets its inspector's before opening it); the Popup's Opened corrects it once if need be.)
        public bool FlyoutOpen
        {
            get => _flyoutOpen;
            set
            {
                // ((Tutorial lessons, the lock in the UI) Not while the lessons keep the tools shut ("panel.tools"): their line as the game's alert,
                // the button let go.)
                if (value && !_flyoutOpen && Refused?.Invoke() is string locked)
                {
                    Game.Session.GameAlerts.Raise(locked);
                    OnChanged(nameof(FlyoutOpen));
                    return;
                }
                if (value && !_flyoutOpen)
                    BeforeFlyoutOpens?.Invoke();
                Set(ref _flyoutOpen, value);
            }
        }
        public Action BeforeFlyoutOpens;
        // ((Tutorial lessons) Why the flyout may not open now, or null (CampaignUI: Lessons.Refused for "panel.tools").)
        public Func<string> Refused;
        // ((Packages 3 to 5: the layer panel drops down from the tool button, not up) The flyout's
        // VerticalOffset in the strip's units: 0, its top level with its button's, unless it would run past the bottom bar (CampaignUI works it
        // out as the flyout opens: Core/Sim/TopBarView.FlyoutOffset).
        private float _flyoutOffset;
        public float FlyoutOffset { get => _flyoutOffset; set => Set(ref _flyoutOffset, value); }
        public bool InUseNow => _tool != null && Tools.ContainsKey(_tool);
        // Moving an existing label uses a separate game state with no toolbar button.
        private bool EditingChart => InUseNow || _tool == typeof(EditTextInteractionState);
        public Geometry ActiveGlyph => GlyphOf(InUseNow ? _tool : typeof(RulerInteractionState));
        public string ActiveHint => InUseNow ? $"{Tools[_tool].Name} · {Tools[_tool].Hint}" : "Pick a tool; right-click or Esc ends it";
        public string ButtonTipLine => "drawing tools, map layers and weather, intel overlays" + (InUseNow ? $" · in use: {Tools[_tool].Name}" : "");

        private static Geometry GlyphOf(Type tool)
        {
            if (!Glyphs.TryGetValue(tool, out Geometry glyph))
                Glyphs[tool] = glyph = Geometry.Parse(Tools[tool].Glyph);
            return glyph;
        }

        // A drawing tool is in use (the map's clicks are its).
        public static bool InUse =>
            Singleton<CampaignViewModel>.InstanceExists() && Singleton<CampaignViewModel>.Instance.StateManager?.CurrentState.Value is IInteractionState state
            && !(state is CampaignViewModel.CampaignDefaultInteractionState);

        // A tool: its state pushed onto the map's state manager, one tool at a time (the map's own state under it); the
        // tool in use clicked again ends it.
        private ICommand Tool(string name, Type type, Func<InteractionStateManager, MapDrawingLayer, IInteractionState> state) => Command(name, () =>
        {
            InteractionStateManager manager = Singleton<CampaignViewModel>.Instance.StateManager;
            if (manager == null || _layer == null)
                return;
            bool again = _tool == type;
            Leave(manager);
            if (!again)
                manager.PushState(state(manager, _layer));
            // ((Rework M1g-3) The flyout shut once a tool is picked: the map's next click is the tool's.)
            FlyoutOpen = false;
        });

        // Back to the map's own state (a half-drawn drawing is dropped, an area kept: Leave).
        // ((M1g-3a) The flyout shut too: another screen (the deployment scene, the base screen, merge, split) took over.)
        public void EndTool()
        {
            FlyoutOpen = false;
            if (Singleton<CampaignViewModel>.InstanceExists() && InUse)
                Leave(Singleton<CampaignViewModel>.Instance.StateManager);
        }

        // Back to the map's own state from a tool: an area (polygon) with three corners or more is closed, as a click on its
        // first or last corner closes it, and kept (0.18.2: the area vanished; the game keeps one only on the tool's
        // normal exit, PolygonInteractionState.OnExit, which ClearStates skips); any other drawing half done is dropped.
        public static void Leave(InteractionStateManager manager)
        {
            if (manager.CurrentState.Value is PolygonInteractionState area && area.Polygon != null && area.Polygon.Points.Count >= 3)
                manager.PopState<PolygonInteractionState>();
            manager.ClearStates();
        }

        // The campaign closed: its drawings go (the campaign's state keeps those saved: Restore).
        public static void Forget()
        {
            _kept = null;
            Register();
        }

        // ((The range ring showed no circle: the drawing tools put onto the overlay)
        // Since game 0.9 a ring, a ruler's line and an area's outline and fill are drawn by the game's GPU line renderer, and only for a
        // drawing layer registered with a map's sources (MapDrawingLayer.AddMap; the game does it for its battle map alone). On the globe
        // their Noesis shapes draw nothing (the templates' NoesisOnly shapes, MapPath.OnRender with a line camera), so only the markers and
        // the labels showed. The kept layer is registered with the globe's own sources while a globe is up: OnGlobe from GlobeMap.Make with
        // the overlay's set, OffGlobe from GlobeMap.Detached and Fail (the layer outlives each globe: a dead set left in it would keep the
        // drawings' contexts and give them a stale palette). Either may come first, the layer (Attach) or the globe: Register joins them
        // when both are there. The drawings then render when they change (their own MarkDirty), never per frame.
        private static MapSourceSet _globe, _registered;
        private static MapDrawingLayer _registeredLayer;

        internal static void OnGlobe(MapSourceSet sources)
        {
            _globe = sources;
            Register();
        }

        internal static void OffGlobe() => OnGlobe(null);

        // The kept layer on the globe's sources, or off them. Never throws (GlobeMap's making and teardown call it).
        private static void Register()
        {
            MapSourceSet wanted = _kept == null ? null : _globe;
            if (ReferenceEquals(wanted, _registered) && (wanted == null || ReferenceEquals(_kept, _registeredLayer)))
                return;
            try
            {
                if (_registered != null)
                    _registeredLayer?.RemoveMap(_registered);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Map drawings: not taken off the last globe's lines ({e.Message}).");
            }
            (_registered, _registeredLayer) = (null, null);
            if (wanted == null)
                return;
            try
            {
                _kept.AddMap(wanted);
                (_registered, _registeredLayer) = (wanted, _kept);
                // (MapSourceSet.Add has no wake of its own: Game/Patches/GlobeIdlePatch.)
                GlobeIdle.Wake(GlobeIdle.Sources);
                Plugin.Log.LogInfo($"Map drawings: the drawing layer handed to the globe's line renderer ({_kept.Graphics.Count} drawings): rings, rulers' lines and areas are drawn by the game.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Map drawings: not handed to the globe's line renderer ({e.Message}); rings, rulers' lines and areas' outlines stay undrawn.");
            }
        }

        // On the campaign map, above the bases and fog, below the units (before the campaign map's own layer); the lit
        // tool follows the map's state. The first time in a campaign, its drawings as saved (0.19.1).
        public void Attach()
        {
            var sim = Game.Session.CampaignSession.Sim;
            _edited = false;
            if (sim?.GuestView == true && sim.RemoteSeat != null)
            {
                var chart = sim.RemoteSeat.Chart;
                _layer = _kept = Restore(chart.Draft == null ? sim.State.Drawings : GuestProjection.Unpack<List<MapDrawing>>(chart.Draft));
                if (chart.Draft == null)
                    chart.Displayed(GuestProjection.Pack(sim.State.Drawings), GuestProjection.Pack(CurrentDrawings()));
                _guestRevision = sim.GuestDrawingRevision;
                _lastRepair = sim.RemoteSeat.PresentedSync;
            }
            else _layer = _kept ??= Restore(sim?.State.Drawings);
            // ((The range ring)On the globe's line renderer, should the globe be up before the layer.)
            Register();
            var map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : map.ForegroundElements.Count;
            map.ForegroundElements.Insert(Math.Max(0, index), _layer);
            _watch = Singleton<CampaignViewModel>.Instance.StateManager?.CurrentState.Subscribe(state =>
            {
                _tool = state == null || state is CampaignViewModel.CampaignDefaultInteractionState ? null : state.GetType();
                if (EditingChart)
                {
                    _edited = true;
                    sim?.RemoteSeat?.Chart.BeginEdit();
                }
                foreach (string brush in new[] { nameof(RulerBrush), nameof(RingBrush), nameof(MarkerBrush), nameof(AreaBrush), nameof(TextBrush), nameof(EraseBrush),
                             nameof(RulerBack), nameof(RingBack), nameof(MarkerBack), nameof(AreaBack), nameof(TextBack), nameof(EraseBack),
                             nameof(InUseNow), nameof(ActiveGlyph), nameof(ActiveHint), nameof(ButtonTipLine) })
                    OnChanged(brush);
            });
        }

        public void Detach()
        {
            if (_edited && _layer != null && Game.Session.CampaignSession.Sim?.GuestView == true)
                Game.Session.CampaignSession.Sim.RemoteSeat?.Chart.Edit(GuestProjection.Pack(CurrentDrawings()));
            _watch?.Dispose();
            _watch = null;
            FlyoutOpen = false;
            if (Singleton<CampaignViewModel>.InstanceExists())
            {
                Singleton<CampaignViewModel>.Instance.StateManager?.ClearStates();
                if (_layer != null)
                    Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_layer);
            }
            _layer = null;
        }

        // Every frame, as the game's maps update theirs (a ruler's length and bearing, a ring's radius). A drawing that
        // can't be (its anchor gone with the map before a battle) is dropped.
        public void Frame()
        {
            var sim = Game.Session.CampaignSession.Sim;
            if (_layer != null && sim?.GuestView == true && sim.RemoteSeat != null && !EditingChart &&
                (_edited || _guestRevision != sim.GuestDrawingRevision || _lastRepair != sim.RemoteSeat.PresentedSync ||
                    sim.RemoteSeat.Chart.UseHost || UnityEngine.Time.unscaledTime >= _nextShare))
            {
                _nextShare = UnityEngine.Time.unscaledTime + 1;
                var chart = sim.RemoteSeat.Chart;
                var host = GuestProjection.Pack(sim.State.Drawings);
                bool changed = _guestRevision != sim.GuestDrawingRevision;
                bool repair = _lastRepair != sim.RemoteSeat.PresentedSync;
                _lastRepair = sim.RemoteSeat.PresentedSync;
                _guestRevision = sim.GuestDrawingRevision;
                // Only a local tool or Clear can propose changes to the shared chart.
                bool replace = chart.Update(sim, _edited ? CurrentDrawings() : null, host, changed || repair);
                _edited = false;
                if (replace)
                {
                    if (ReplaceLayer(sim.State.Drawings))
                        chart.Displayed(host, GuestProjection.Pack(CurrentDrawings()));
                    else _guestRevision = -1;
                }
            }
            // ((M1g-3a) The flyout open with no tool in use: Esc or a right-click shuts it, as they end a tool.)
            if (_flyoutOpen && !InUseNow && (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape) || UnityEngine.Input.GetMouseButtonDown(1)))
                FlyoutOpen = false;
            if (_layer == null)
                return;
            // (Game 0.9) Each drawing's marks and labels coloured for the map's palette, as the game's own maps do at every frame: DrawingShades.
            SeaPower.LiveMap.MapPalette palette = DrawingShades.PaletteOf(_layer);
            foreach (IDrawing drawing in _layer.Graphics.ToList())
            {
                if (_failed != null && _failed.TryGetValue(drawing, out _)) continue;
                try
                {
                    // ((F16) An area (polygon) is updated only when a corner moved: the game's Update clears and refills its
                    // points, and its shape is made again each time, every frame.)
                    if (drawing is PolygonDrawing polygon && !Moved(polygon))
                    {
                        DrawingShades.Shade(drawing, palette);
                        continue;
                    }
                    // (Game 0.9) A ring's radius and a ruler's distance, heading and middle the campaign's own, not the game's battle
                    // geometry's (the last mission's projection): DrawingReadings. A ring is updated there in the game's stead.
                    if (!(drawing is RingDrawing ring && DrawingReadings.Ring(ring)))
                        drawing.Update();
                    if (drawing is RulerDrawing ruler)
                        DrawingReadings.Ruler(ruler);
                    DrawingShades.Shade(drawing, palette);
                }
                catch (Exception e)
                {
                    // A local renderer fault must never delete a shared marker or
                    // change the anchor indices in the next edit or host snapshot.
                    if (sim?.GuestView == true || SharedRecovery.OwnsCampaign(sim))
                    {
                        _failed ??= new System.Runtime.CompilerServices.ConditionalWeakTable<IDrawing, object>();
                        _failed.Add(drawing, new object());
                        Plugin.Log.LogWarning($"Shared drawing update skipped ({drawing.GetType().Name}): {e.GetType().Name}");
                        continue;
                    }
                    Plugin.Log.LogWarning($"Drawing dropped ({drawing.GetType().Name}): {e.Message}");
                    _layer.Graphics.Remove(drawing);
                }
            }
        }

        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PolygonDrawing, List<GeoPosition>> _corners =
            new System.Runtime.CompilerServices.ConditionalWeakTable<PolygonDrawing, List<GeoPosition>>();

        // Whether a corner of the area moved (or one was added or taken off) since it was last updated.
        private bool Moved(PolygonDrawing polygon)
        {
            List<GeoPosition> last = _corners.GetValue(polygon, _ => new List<GeoPosition>());
            bool moved = last.Count != polygon.Points.Count;
            for (int i = 0; !moved && i < last.Count; i++)
            {
                GeoPosition now = polygon.Points[i].SnapPosition;
                moved = now._latitude != last[i]._latitude || now._longitude != last[i]._longitude;
            }
            if (!moved)
                return false;
            last.Clear();
            foreach (ISnapPoint point in polygon.Points)
                last.Add(point.SnapPosition);
            return true;
        }

        public override void Refresh()
        {
        }

        // --- Kept with the campaign (0.19.1: map drawings are saved) -----------------------------------------

        // The drawings into the campaign's state, to be saved with it (Game/Session/Saves): each drawing in the layer's
        // order (drawn over those before it), the points it hangs on by their index; a point it hangs on that isn't a
        // drawing of the layer (none should be: the campaign map has no units to snap to) as a marker of its own, at the
        // end. The layer not up yet this session: the state keeps what it was loaded with.
        internal static void Snapshot(CampaignState state)
        {
            if (_kept == null)
                return;
            var drawings = CurrentDrawings();
            state.Drawings.Clear();
            state.Drawings.AddRange(drawings);
        }

        private bool ReplaceLayer(List<MapDrawing> drawings)
        {
            var elements = Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements;
            int index = elements.IndexOf(_layer);
            if (index < 0) return false;
            var updated = Restore(drawings);
            if (updated.Graphics.Count() != drawings.Count) return false;
            elements.Remove(_layer);
            _layer = _kept = updated;
            Register();
            elements.Insert(index, _layer);
            return true;
        }

        internal string AcceptDrawings(CampaignState state, Decision request)
        {
            if (_layer == null || EditingChart) return "The host is editing the chart.";
            Snapshot(state);
            if (request.Key != MapLayers.Hash(GuestProjection.Pack(state.Drawings)) || !ReplaceLayer(request.Drawings))
                return "The chart changed. Check the host's latest markings.";
            Snapshot(state);
            return null;
        }

        private static List<MapDrawing> CurrentDrawings()
        {
            var drawings = new List<MapDrawing>();
            var index = new Dictionary<object, int>();
            List<IDrawing> graphics = _kept.Graphics.ToList();
            for (int i = 0; i < graphics.Count; i++)
                index[graphics[i]] = i;
            var extra = new List<MapDrawing>();
            int Ref(ISnapPoint point)
            {
                if (point == null)
                    return -1;
                if (index.TryGetValue(point, out int i))
                    return i;
                index[point] = graphics.Count + extra.Count;
                extra.Add(new MapDrawing { Kind = "Marker", Color = nameof(DrawingColorPreset.Default), Lat = point.SnapPosition._latitude, Lon = point.SnapPosition._longitude });
                return index[point];
            }
            foreach (IDrawing graphic in graphics)
            {
                var d = new MapDrawing { Color = graphic.ColorPreset.ToString() };
                switch (graphic)
                {
                    // (A polygon's corner, game 0.8.3: a marker of its own kind, with its own small template.)
                    case PolygonMarkerDrawing corner:
                        d.Kind = "PolygonMarker";
                        (d.Lat, d.Lon) = (corner.Location._latitude, corner.Location._longitude);
                        break;
                    case MarkerDrawing marker:
                        d.Kind = "Marker";
                        (d.Lat, d.Lon) = (marker.Location._latitude, marker.Location._longitude);
                        break;
                    case RelativeMarkerDrawing relative:
                        d.Kind = "RelativeMarker";
                        d.RelTo = Ref(relative._relativeTo);
                        (d.OffLat, d.OffLon) = (relative._offset._latitude, relative._offset._longitude);
                        (d.Lat, d.Lon) = (relative.SnapPosition._latitude, relative.SnapPosition._longitude);
                        break;
                    case RulerDrawing ruler:
                        d.Kind = "Ruler";
                        (d.A, d.B) = (Ref(ruler.Start), Ref(ruler.End));
                        (d.ShowHeading, d.Splittable, d.DistanceLocation) = (ruler.ShowHeading, ruler.Splittable, ruler.DistanceLocation.ToString());
                        break;
                    case RingDrawing ring:
                        d.Kind = "Ring";
                        (d.A, d.B) = (Ref(ring.Center), Ref(ring.Extremis));
                        break;
                    case PolygonDrawing polygon:
                        d.Kind = "Polygon";
                        d.Points.AddRange(polygon.Points.Select(Ref));
                        break;
                    case TextDrawing text:
                        d.Kind = "Text";
                        d.RelTo = Ref(text.Anchor);
                        (d.Lat, d.Lon) = (text.Location._latitude, text.Location._longitude);
                        d.Text = text.Text;
                        (d.FontSize, d.GeoFontSizeMeters, d.Locked) = (text.FontSize, text.GeoFontSizeMeters, text.Locked);
                        (d.HorizontalAnchor, d.VerticalAnchor) = (text.HorizontalAnchor.ToString(), text.VerticalAnchor.ToString());
                        (d.SizeMode, d.Font) = (text.SizeMode.ToString(), text.FontPreset.ToString());
                        break;
                    default:
                        // (A kind of drawing the game may add one day: not kept, its place kept for the indices.)
                        d.Kind = "Unknown";
                        break;
                }
                drawings.Add(d);
            }
            drawings.AddRange(extra);
            return drawings;
        }

        // A layer with the saved drawings drawn again, each point shared as it was (a drawing made once, before those that
        // hang on it); one that can't be (a point it hangs on missing) is left out, said in the log.
        private static MapDrawingLayer Restore(List<MapDrawing> saved)
        {
            var layer = new MapDrawingLayer();
            if (saved == null || saved.Count == 0)
                return layer;
            var made = new Dictionary<int, IDrawing>();
            var making = new HashSet<int>();
            T Parse<T>(string name, T fallback) where T : struct => Enum.TryParse(name, out T value) ? value : fallback;
            // (0.22.1) Built field by field (GameGeo.Unwrapped): the GeoPosition(lat, lon) constructor wraps the longitude, which would
            // move a drawing the player made across the date line (or a relative marker's offset) by a turn.
            // (0.24.1, B5) Where a drawing is: in the campaign's longitudes (GeoBounds.Continuous), as DrawingClicksPatch gives the tools
            // the clicks. A save made before had a point east of 180° as -170, and a line to it ran the long way round the world.
            GeoPosition AtPlace(double lat, double lon) => GameGeo.Unwrapped(lat, GameGeo.FromGame(lat, lon).Lon);
            // A relative marker's offset from its anchor, folded into -180..180 (the same cause: a click across the line was
            // 345° from its anchor).
            GeoPosition Offset(double lat, double lon) => GameGeo.Unwrapped(lat, lon - 360 * Math.Round(lon / 360));
            IDrawing Make(int i)
            {
                if (i < 0 || i >= saved.Count)
                    return null;
                if (made.TryGetValue(i, out IDrawing done))
                    return done;
                if (!making.Add(i))
                    return null;
                MapDrawing d = saved[i];
                DrawingColorPreset color = Parse(d.Color, DrawingColorPreset.Default);
                ISnapPoint Point(int j) => Make(j) as ISnapPoint;
                IDrawing drawing = null;
                switch (d.Kind)
                {
                    case "Marker":
                        drawing = new MarkerDrawing { Location = AtPlace(d.Lat, d.Lon), ColorPreset = color };
                        break;
                    case "PolygonMarker":
                        drawing = new PolygonMarkerDrawing { Location = AtPlace(d.Lat, d.Lon), ColorPreset = color };
                        break;
                    case "RelativeMarker":
                        if (Point(d.RelTo) is ISnapPoint to)
                            drawing = new RelativeMarkerDrawing(to, Offset(d.OffLat, d.OffLon)) { ColorPreset = color };
                        break;
                    case "Ruler":
                        if (Point(d.A) is ISnapPoint start && Point(d.B) is ISnapPoint end)
                        {
                            var ruler = new RulerDrawing { ShowHeading = d.ShowHeading, DistanceLocation = Parse(d.DistanceLocation, DistanceLocation.MIDDLE), ColorPreset = color };
                            ruler.Splittable = d.Splittable;
                            ruler.Start = start;
                            ruler.End = end;
                            drawing = ruler;
                        }
                        break;
                    case "Ring":
                        if (Point(d.A) is ISnapPoint center && Point(d.B) is ISnapPoint edge)
                        {
                            // (Its centre first: setting the edge reads it.)
                            var ring = new RingDrawing { ColorPreset = color };
                            ring.Center = center;
                            ring.Extremis = edge;
                            drawing = ring;
                        }
                        break;
                    case "Polygon":
                        List<ISnapPoint> corners = d.Points.Select(Point).ToList();
                        if (corners.Count >= 3 && corners.All(c => c != null))
                        {
                            var polygon = new PolygonDrawing { ColorPreset = color };
                            polygon.Points.AddRange(corners);
                            polygon.Update();
                            drawing = polygon;
                        }
                        break;
                    case "Text":
                        var text = new TextDrawing(d.Text ?? "")
                        {
                            ColorPreset = color,
                            FontSize = d.FontSize,
                            GeoFontSizeMeters = d.GeoFontSizeMeters,
                            Locked = d.Locked,
                            HorizontalAnchor = Parse(d.HorizontalAnchor, HorizontalAlignment.Center),
                            VerticalAnchor = Parse(d.VerticalAnchor, VerticalAlignment.Center),
                            SizeMode = Parse(d.SizeMode, TextSizeMode.Absolute),
                            FontPreset = Parse(d.Font, DrawingFontPreset.SansSerif),
                        };
                        // (Its anchor first, then where it is: its offset from the anchor follows.)
                        if (Point(d.RelTo) is ISnapPoint anchor)
                            text.Anchor = anchor;
                        text.Location = AtPlace(d.Lat, d.Lon);
                        drawing = text;
                        break;
                }
                making.Remove(i);
                if (drawing == null)
                    Plugin.Log.LogWarning($"Saved drawing {i} ({d.Kind}) can't be drawn again: left out.");
                else
                    made[i] = drawing;
                return drawing;
            }
            for (int i = 0; i < saved.Count; i++)
                Make(i);
            // In the saved order (drawn over those before); markers added only as points (past the drawings) too.
            foreach (var drawing in made.OrderBy(m => m.Key))
                layer.Graphics.Add(drawing.Value);
            Plugin.Log.LogInfo($"Map drawings: {made.Count} of {saved.Count} drawn again.");
            return layer;
        }
    }
}
