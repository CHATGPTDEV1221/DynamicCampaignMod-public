using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework N1) The supply lanes on the campaign map, both sides', always (no toggle;
    // map layer filters later), with exact percentages for both. Under the units and bases, above the fog and the weather (inserted
    // before the campaign map's own layer, attached after the weather overlay). Each segment (Core/Sim/LaneNetwork):
    // - (F14) a faint corridor band, Lanes.CorridorNm either side, for the segment under the mouse only (its true shape on the map);
    // - (F10) its line in faded dashes with no casing: ours blue when secure, amber when contested, orange when interdicted,
    //   the enemy's always red; the state in the dashes' spacing as well (close, wider, sparse: Spacing); (F11) along the network's rounded
    //   curves, over water;
    // - a × at each merchant sunk on the lanes in the last Lanes.SinkingDays.
    // ((Globe map, package 3) The lines drawn by the game's own line renderer (GlobeLanes).)
    // ((0.25.1 TEST G3: like railway tracks) Each LANE drawn as its own line (Core/Sim/Lanes/LaneTracks):
    // where lanes share water, side by side, GlobeLanes.GapNm apart, in an order that holds along the stretch, peeling off on a
    // curve where they part; each piece through a segment in that segment's colour and dots. The hover finds the track nearest the cursor
    // by its centreline (within HoverPx and its offset), the tooltip its segment's as before.)
    // Cheap: the lines are made when the network is drawn anew (Lanes.Version); a quality that crosses a state's edge only changes its
    // segment's brushes (Lanes.Revision); the crosses are made again when the sinkings change (Lanes.SinkingsRevision).
    // Hovering a line (within HoverPx of it on the screen) shows the lanes through the segment, its quality and state, and its causes with
    // their points; looked at again every HoverRefreshSeconds while the cursor rests (the map pans, the clock runs). Not over anything with
    // a tooltip of its own (a base marker, a convoy's dot, a unit); past the weather readout when that is shown.
    // (The fog) An enemy segment's causes only as far as the player knows them (Lanes.FogSafe: the airfields near it, the merchants he sank),
    // never the enemy's contacts of his groups nor where the enemy's own groups are; its percentage and state are shown.
    // Hidden while the deployment scene is up.
    // (Rework N6) The airlifts in the air too (Core/Sim/Lanes/LogisticsReadout: AirliftShown, AirliftEnds, AirliftTip): a
    // dashed line from the field it flew from to the field it serves (ours blue, the enemy's red, over a dark casing), a ring on the flight
    // where it is shown, and a tooltip with its transports, the way, its arrival and (ours only) its cargo. Ours always; the enemy's only
    // while our side sees the flight and has identified it (or with the fog off), its type and count as its contact saw them, nothing of
    // its cargo. Each refresh only its ends, whether shown and its ring's place are looked at (its line made again only when its ends
    // change: it turns back); its tooltip is made when hovered, kept for the campaign minute. Hovering a ring or its line comes before a
    // lane's.
    internal sealed class LaneLayer
    {
        private const double HoverPx = 8;
        private const float HoverRefreshSeconds = 0.2f;
        private static readonly Color Secure = Color.FromArgb(255, 143, 209, 143), Contested = Color.FromArgb(255, 232, 160, 96),
            Interdicted = Color.FromArgb(255, 240, 127, 127), Sunk = Color.FromArgb(255, 0xE0, 0x40, 0x40), Casing = Color.FromArgb(150, 0x10, 0x14, 0x18);
        // ((F10) Faded dots, no casing: ours in their state's colour, secure blue (the
        // airlifts' blue), contested amber, interdicted orange; the enemy's always faded red; both sides' state in the dots' spacing too
        // (Dots). (F14) The corridor band, only under the mouse, in the side's colour, fainter.)
        // ((The tracks darkened and faded a little) Each was made a quarter darker and a quarter more see-through then
        // (blue 5F8ABF a131, amber AE903C a139, orange BF6024 a146, red BF5454 a120), when the lines were about 7 px thick on screen.)
        // ((The sea lanes were hard to see, the red ones practically invisible) The
        // colours and alphas from before that day again, for both sides: blue 7FB8FF a175, amber E8C050 a185, orange FF8030 a195, red FF7070
        // a160. The lanes have been thin dashes since the globe map (GlobeLanes: widths and dashes unchanged), and the fade on top of that left
        // an enemy trunk about a quarter of a solid line's ink in the darkest colour on the map; now about a third, twice as light.)
        // ((1.0.4: the convoy lanes more visible on the map, by full colour
        // only) The same colours at full strength (a255, from a175 / a185 / a195 / a160); widths and dashes unchanged (GlobeLanes), so
        // the feeders and the enemy's lines still carry less ink than our trunks (GlobeLines.ThinAlpha).)
        private static readonly Color OurLane = Color.FromArgb(255, 0x7F, 0xB8, 0xFF), OurContested = Color.FromArgb(255, 0xE8, 0xC0, 0x50),
            OurInterdicted = Color.FromArgb(255, 0xFF, 0x80, 0x30), EnemyLane = Color.FromArgb(255, 0xFF, 0x70, 0x70),
            OurBand = Color.FromArgb(34, 0x7F, 0xB8, 0xFF), EnemyBand = Color.FromArgb(30, 0xFF, 0x70, 0x70),
            OurBandEdge = Color.FromArgb(90, 0x7F, 0xB8, 0xFF), EnemyBandEdge = Color.FromArgb(80, 0xFF, 0x70, 0x70);

        // ((0.25.1 TEST G3: like railway tracks) A lane's track through one of its segments (Core/Sim/Lanes/LaneTracks), for
        // the hover: its centreline (the line all the segment's lanes share there, peeling off on a curve where it leaves them), its largest
        // offset in tracks, its box.
        private sealed class Drawn
        {
            public LaneSegment Segment;
            public List<GeoPoint> Centre;
            public double Units, MinLat, MaxLat, MidLon, HalfLon;
        }

        // ((0.25.1 TEST G3) A lane's lines: one per stretch of its runs whose segments are in the same state (fewer lines), each
        // its colour and dots, moved across by its offsets when baked for the zoom; its way at each point, for the whole track once (its
        // pieces turn alike where they meet). Made again when a stretch's state changes (Refresh).
        private sealed class DrawnLane
        {
            public SupplyLane Lane;
            public bool Ours;
            public double[] TanLon, TanLat;
            public LaneCondition[] Conditions;
            // ((Globe map, package 3, second part) Its stretches for the game's line renderer (GlobeLanes); each track's offset
            // capped by the water on its side (Core/Sim/Lanes/LaneTracks.Room), so a bundle collapses onto its centreline in a narrow channel
            // or where it crosses land.)
            public readonly List<GlobeLanes.Stroke> Strokes = new List<GlobeLanes.Stroke>();
        }

        // (F14: the corridor band only for the lane under the mouse) One band, laid on the hovered segment (Band, its whole
        // line), none else.
        private BakedLine _band;
        private LaneSegment _banded;
        private readonly Dictionary<LaneSegment, List<GeoPosition>> _segmentLines = new Dictionary<LaneSegment, List<GeoPosition>>();
        private readonly List<DrawnLane> _lanes = new List<DrawnLane>();

        private readonly CampaignSim _sim;
        private readonly Func<(bool Shown, bool Left, bool Up, double Height)> _readout;
        private Grid _root;
        private Canvas _bands;
        private MapPanel _marks, _hoverPanel;
        private Border _hover;
        private TextBlock _hoverHead, _hoverBody;
        private CampaignView _view;
        private MouseEventHandler _onMove;
        private int _version = -1, _revision = -1, _sinkings = -1;
        private readonly Lanes.SinkingWindow _sinkingWindow = new();
        private int _hoverFailures;
        private Point? _hoverAt;
        private float _hoverRefresh;
        private readonly List<Drawn> _drawn = new List<Drawn>();

        // (Rework N6) An airlift drawn: its path's line and casing, its ring, what its tooltip says, and the ends its line was made for.
        private sealed class DrawnAirlift
        {
            public Flight Flight;
            public bool Ours;
            public BakedLine Casing, Line;
            public Ellipse Ring;
            public GeoPoint From, To, At;
            public List<GeoPoint> Points;
            public (string Head, string Body)? Tip;
            public long TipMinute;
        }

        private readonly HashSet<int> _airliftSeen = new HashSet<int>();
        private readonly List<int> _airliftGone = new List<int>();

        private static readonly Color OurAirlift = Color.FromArgb(255, 0x7F, 0xB8, 0xFF), EnemyAirlift = Color.FromArgb(255, 0xFF, 0x70, 0x70);
        private const double AirliftStepNm = 100, RingPx = 12;
        private Canvas _airliftLines;
        private MapPanel _airliftRings;
        private readonly Dictionary<int, DrawnAirlift> _airlifts = new Dictionary<int, DrawnAirlift>();
        private static readonly Dictionary<uint, SolidColorBrush> BrushCache = new Dictionary<uint, SolidColorBrush>();

        // `readout`: where the weather's cursor readout is (WeatherMapLayer.Readout).
        public LaneLayer(CampaignSim sim, Func<(bool Shown, bool Left, bool Up, double Height)> readout)
        {
            _sim = sim;
            _readout = readout;
        }

        public bool Hidden { get; set; }

        private MapBase Map => _marks?.ParentMap;

        public void Attach()
        {
            _bands = new Canvas { IsHitTestVisible = false };
            _marks = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _airliftLines = new Canvas { IsHitTestVisible = false };
            _airliftRings = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root = new Grid { IsHitTestVisible = false };
            _root.Children.Add(_bands);
            _root.Children.Add(_marks);
            _root.Children.Add(_airliftLines);
            _root.Children.Add(_airliftRings);
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            // Under the units (before the campaign map's own layer), above the fog and the weather, attached before it.
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);

            _hoverHead = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8)) };
            _hoverBody = new TextBlock { FontSize = 12, Foreground = Brush(Color.FromArgb(255, 0xC8, 0xCE, 0xD4)) };
            var stack = new StackPanel();
            stack.Children.Add(_hoverHead);
            stack.Children.Add(_hoverBody);
            _hover = new Border
            {
                Background = Brush(Color.FromArgb(225, 0x10, 0x14, 0x18)), BorderBrush = Brush(Color.FromArgb(255, 0x50, 0x58, 0x60)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(7, 4, 7, 5), Child = stack,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, 16, 0, 0),
                IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            };
            _hoverPanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _hoverPanel.Children.Add(_hover);
            map.ForegroundElements.Add(_hoverPanel);

            _view = CampaignView.Instance;
            _onMove = (sender, args) => Hover(args);
            _view.PreviewMouseMove += _onMove;
            _version = _revision = _sinkings = -1;
        }

        public void Detach()
        {
            if (_view != null && _onMove != null)
                _view.PreviewMouseMove -= _onMove;
            _view = null;
            if (Singleton<CampaignViewModel>.InstanceExists())
            {
                MapViewModel map = Singleton<CampaignViewModel>.Instance.Map?.Map;
                if (_root != null)
                    map?.ForegroundElements.Remove(_root);
                if (_hoverPanel != null)
                    map?.ForegroundElements.Remove(_hoverPanel);
            }
            _root = null;
            _hoverPanel = null;
            _hoverAt = null;
            _drawn.Clear();
            _lanes.Clear();
            _segmentLines.Clear();
            _band = null;
            _banded = null;
            _airlifts.Clear();
            _version = _revision = _sinkings = -1;
        }

        // A few times a second: the lines made again for a new network, recoloured where a state changed, the crosses for new sinkings.
        public void Refresh()
        {
            if (_root == null)
                return;
            // ((Globe map, package 3) Set only when it changes, and then the airlifts' and band's globe group told (plan point 40).)
            Visibility shown = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                GlobeLines.Restyle(GlobeLines.LanesAir);
            }
            // ((Globe map, package 3, second part) The lanes on the globe hidden and shown with the layer: their slots emptied, kept.)
            GlobeLines.Lanes.Hidden = Hidden;
            if (Hidden)
            {
                _hoverAt = null;
                _hover.Visibility = Visibility.Collapsed;
                Band(null);
                return;
            }
            MapBase map = Map;
            Lanes lanes = _sim.Lanes;
            if (map == null || lanes?.Network == null)
                return;
            if (lanes.Version != _version)
            {
                _version = lanes.Version;
                _revision = lanes.Revision;
                MakeLines(map);
            }
            else if (lanes.Revision != _revision)
            {
                _revision = lanes.Revision;
                // ((0.25.1 TEST G3) A lane's lines made again only where one of its segments' states changed.)
                bool changed = false;
                foreach (DrawnLane drawn in _lanes)
                    if (!Conditions(drawn.Lane.Track).SequenceEqual(drawn.Conditions))
                    {
                        MakeLaneLines(drawn);
                        changed = true;
                    }
                if (changed)
                    GlobeLanes.Set(_lanes.SelectMany(l => l.Strokes), lanes.Revision);
            }
            if (lanes.SinkingsRevision != _sinkings || _sinkingWindow.Changed(_sim.State.Now))
            {
                _sinkings = lanes.SinkingsRevision;
                MakeCrosses();
            }
            RefreshAirlifts(map);
        }

        // --- Airlifts (rework N6) ---------------------------------------------------------------------------------

        // The airlifts drawn brought up to date: none looked for when no flight carries one and none is drawn (most of the time).
        private void RefreshAirlifts(MapBase map)
        {
            bool any = _airlifts.Count > 0 || _sim.GuestAirlifts?.Count > 0;
            if (!any)
                foreach (Flight flight in _sim.State.Flights)
                    if (flight.Airlift != null)
                    {
                        any = true;
                        break;
                    }
            if (!any)
                return;
            // (Only the ends, the shown flag and the ring's place each refresh: no text made, no list made but the
            // ids of those gone; the tooltip is made when hovered, AirliftTip.)
            CampaignState state = _sim.State;
            _airliftSeen.Clear();
            foreach (Flight flight in state.Flights)
            {
                if (!LogisticsReadout.AirliftShown(state, flight) || !LogisticsReadout.AirliftEnds(state, flight, out BaseDefinition fromBase, out BaseDefinition toBase))
                    continue;
                Draw(flight.Id, flight, state.IsPlayerSide(flight.SideId), state.Position(fromBase), state.Position(toBase),
                    Core.Intel.ContactMarkers.ShownAt(state, flight), Core.Intel.ContactMarkers.Visibility(state, flight));
            }
            if (_sim.GuestAirlifts?.Count > 0)
            {
                var intel = state.IntelOf(state.PlayerSideId);
                foreach (var entry in _sim.GuestAirlifts)
                {
                    if (!intel.Contacts.TryGetValue(entry.Key, out var seen)) continue;
                    var lane = entry.Value;
                    var drawn = Draw(entry.Key, null, false, state.Position(state.Base(lane.From)), state.Position(state.Base(lane.To)),
                        seen.Position, state.Definition.fogOfWar ? Core.Intel.ContactAge.Opacity(Core.Intel.ContactAge.StepOf(seen, state.Now)) : 1);
                    drawn.Tip = (lane.Head, lane.Body);
                    drawn.TipMinute = state.Now.Ticks / TimeSpan.TicksPerMinute;
                }
            }

            DrawnAirlift Draw(int id, Flight flight, bool ours, GeoPoint from, GeoPoint to, GeoPoint at, double opacity)
            {
                _airliftSeen.Add(id);
                if (!_airlifts.TryGetValue(id, out DrawnAirlift drawn))
                {
                    Color colour = ours ? OurAirlift : EnemyAirlift;
                    // ((Globe map, package 3, second part) On the globe the game's own lines (GlobeLines' "lanes-air" group, the casing a byte under).)
                    drawn = new DrawnAirlift
                    {
                        Flight = flight, Ours = ours,
                        Casing = MapBinding.Bind(new BakedLine { Stroke = Brush(Casing), StrokeThickness = 3.5f, IsHitTestVisible = false, GlobeGroup = GlobeLines.LanesAir }),
                        Line = MapBinding.Bind(new BakedLine { Stroke = Brush(colour), StrokeThickness = 1.5f, StrokeDashArray = "6,4", IsHitTestVisible = false, GlobeGroup = GlobeLines.LanesAir, GlobeLayerOffset = 1 }),
                        Ring = new Ellipse
                        {
                            Width = (float)RingPx, Height = (float)RingPx, Stroke = Brush(colour), StrokeThickness = 2, IsHitTestVisible = false,
                            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    drawn.Casing.ParentMap = map;
                    drawn.Line.ParentMap = map;
                    _airliftLines.Children.Add(drawn.Casing);
                    _airliftLines.Children.Add(drawn.Line);
                    _airliftRings.Children.Add(drawn.Ring);
                    _airlifts[id] = drawn;
                }
                drawn.Flight = flight;
                if (drawn.Points == null || !Same(drawn.From, from) || !Same(drawn.To, to))
                {
                    drawn.Tip = null;
                    (drawn.From, drawn.To) = (from, to);
                    drawn.Points = GreatCircle(from, to);
                    List<GeoPosition> along = Along(drawn.Points);
                    drawn.Casing.Locations = along;
                    drawn.Line.Locations = along;
                }
                drawn.At = at;
                drawn.Ring.Opacity = (float)Math.Max(0.2, opacity);
                MapPanel.SetLocation(drawn.Ring, GameGeo.Location(drawn.At));
                return drawn;
            }
            if (_airliftSeen.Count == _airlifts.Count)
                return;
            _airliftGone.Clear();
            foreach (int id in _airlifts.Keys)
                if (!_airliftSeen.Contains(id))
                    _airliftGone.Add(id);
            foreach (int gone in _airliftGone)
            {
                DrawnAirlift old = _airlifts[gone];
                old.Casing.GlobeGroup = old.Line.GlobeGroup = null;
                _airliftLines.Children.Remove(old.Casing);
                _airliftLines.Children.Remove(old.Line);
                _airliftRings.Children.Remove(old.Ring);
                _airlifts.Remove(gone);
            }
        }

        // An airlift's tooltip, made for the one hovered and kept for the campaign minute (its arrival time runs on).
        private (string Head, string Body) AirliftTipOf(DrawnAirlift drawn)
        {
            long minute = _sim.State.Now.Ticks / TimeSpan.TicksPerMinute;
            if (drawn.Flight == null) return drawn.Tip ?? ("Airlift", "");
            if (drawn.Tip == null || drawn.TipMinute != minute)
            {
                drawn.Tip = LogisticsReadout.AirliftTip(_sim.State, _sim.Catalog, drawn.Flight);
                drawn.TipMinute = minute;
            }
            return drawn.Tip.Value;
        }

        private static bool Same(GeoPoint a, GeoPoint b) => Math.Abs(a.Lat - b.Lat) < 1e-6 && Math.Abs(a.Lon - b.Lon) < 1e-6;

        // The great circle from `a` to `b`, a point every AirliftStepNm (the transports fly it).
        private static List<GeoPoint> GreatCircle(GeoPoint a, GeoPoint b)
        {
            double nm = GeoPoint.DistanceNm(a, b);
            int steps = Math.Max(1, (int)Math.Ceiling(nm / AirliftStepNm));
            var points = new List<GeoPoint>(steps + 1) { a };
            for (int i = 1; i < steps; i++)
                points.Add(GeoPoint.Offset(points[i - 1], GeoPoint.BearingDeg(points[i - 1], b), nm / steps));
            points.Add(b);
            return points;
        }

        // ((Globe map, package 3, second part) The hover measures on the sphere (Core/Geo/GlobeHit) in nm: the cursor's
        // point and HoverPx in nm there (GlobeLines.HoverAt).)
        private double _hoverNm;

        // The airlift whose ring is within RingPx of the cursor, else whose line passes within HoverPx of it (in nm at the cursor); null if none.
        private DrawnAirlift AirliftUnder(GeoPoint p)
        {
            DrawnAirlift best = null;
            double bestNm = _hoverNm * RingPx / HoverPx;
            foreach (DrawnAirlift drawn in _airlifts.Values)
            {
                double nm = GeoPoint.DistanceNm(p, drawn.At);
                if (nm <= bestNm)
                    (best, bestNm) = (drawn, nm);
            }
            if (best != null)
                return best;
            bestNm = _hoverNm;
            foreach (DrawnAirlift drawn in _airlifts.Values)
            {
                double nm = GlobeHit.LineNm(p, drawn.Points);
                if (nm <= bestNm)
                    (best, bestNm) = (drawn, nm);
            }
            return best;
        }

        // The track nearest the cursor within the tolerance and its own offset (GapNm a track: the tracks lie that far apart on
        // the ground there), its box looked at first.
        private Drawn UnderNm(GeoPoint p)
        {
            Drawn best = null;
            double bestNm = double.MaxValue;
            double cos = Math.Max(0.05, Math.Cos(p.Lat * Math.PI / 180));
            foreach (Drawn drawn in _drawn)
            {
                double reach = _hoverNm + (GlobeLanes.Offsets ? drawn.Units * GlobeLanes.GapNm : 0);
                if (p.Lat < drawn.MinLat - reach / 60 || p.Lat > drawn.MaxLat + reach / 60
                    || Math.Abs(GeoPoint.Lon180(p.Lon - drawn.MidLon)) > drawn.HalfLon + reach / 60 / cos)
                    continue;
                double nm = GlobeHit.LineNm(p, drawn.Centre);
                if (nm <= reach && nm < bestNm)
                    (best, bestNm) = (drawn, nm);
            }
            return best;
        }

        // Every frame: the tooltip looked at again while the cursor rests.
        public void Frame()
        {
            MapBase map = Map;
            if (_root == null || Hidden || map == null)
                return;
            if (_hoverAt != null && UnityEngine.Time.realtimeSinceStartup >= _hoverRefresh)
            {
                try
                {
                    ShowHover(map);
                }
                catch (Exception e)
                {
                    if (_hoverFailures++ < 3)
                        Plugin.Log.LogWarning($"Sea lanes tooltip: {e.Message}");
                }
            }
        }

        // ((F10, F11, F14) Made once per network (Lanes.Version; its curves made once with it, Core/Sim/LaneNetwork.Rounded), no
        // casing, and the one band, laid where the mouse is. (0.25.1 TEST G3) Each lane its own dotted lines, side by side with the others
        // where they share water (DrawnLane): the tracks and their offsets made with the network (Core/Sim/Lanes/LaneTracks), put on the
        // ground once (GlobeLanes), never per frame; and for the hover, its track through each segment (Drawn).)
        private void MakeLines(MapBase map)
        {
            GlobeLines.LetGo(_bands);
            _bands.Children.Clear();
            _drawn.Clear();
            _lanes.Clear();
            _segmentLines.Clear();
            _banded = null;
            // ((Globe map, package 3, second part) The band a filled polygon of the game's (GlobeLines' "lanes-air" group).)
            _band = MapBinding.Bind(new BakedLine { Area = true, StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed, GlobeGroup = GlobeLines.LanesAir });
            _band.ParentMap = map;
            _bands.Children.Add(_band);
            string player = _sim.State.PlayerSideId;
            foreach (SupplyLane lane in _sim.Lanes.Network.Lanes)
            {
                LaneTrack track = lane.Track;
                if (track == null || track.Points.Count < 2)
                    continue;
                int n = track.Points.Count;
                var drawnLane = new DrawnLane { Lane = lane, Ours = lane.SideId == player, TanLon = new double[n], TanLat = new double[n] };
                // (Its way at each point: from the point before to the point after, on the map's degrees.)
                for (int i = 0; i < n; i++)
                {
                    GeoPoint a = track.Points[Math.Max(0, i - 1)], b = track.Points[Math.Min(n - 1, i + 1)];
                    (drawnLane.TanLon[i], drawnLane.TanLat[i]) = (GeoPoint.Lon180(b.Lon - a.Lon), b.Lat - a.Lat);
                }
                MakeLaneLines(drawnLane);
                _lanes.Add(drawnLane);
                foreach (LaneRun run in track.Runs)
                {
                    var (start, end) = Span(run.Start, run.End, n);
                    if (end <= start)
                        continue;
                    var drawn = new Drawn { Segment = run.Segment, Centre = track.Points.GetRange(start, end - start + 1) };
                    for (int i = start; i <= end; i++)
                        drawn.Units = Math.Max(drawn.Units, Math.Abs(track.Offsets[i]));
                    Box(drawn);
                    _drawn.Add(drawn);
                }
            }
            // ((Globe map, package 3, second part) The strokes to the game's renderer.)
            GlobeLanes.Set(_lanes.SelectMany(l => l.Strokes), _sim.Lanes.Revision);
        }

        // A run's points, and the first of the next (the pieces of a track meet); a run of one point, with the point before it.
        private static (int Start, int End) Span(int start, int end, int n)
        {
            end = Math.Min(n - 1, end + 1);
            if (end == start)
                start = Math.Max(0, start - 1);
            return (start, end);
        }

        // Each of a track's runs' state.
        private LaneCondition[] Conditions(LaneTrack track) =>
            track.Runs.Select(r => Lanes.ConditionOf(_sim.Lanes.StateOf(r.Segment)?.Quality ?? 100)).ToArray();

        // ((0.25.1 TEST G3) A lane's lines (made again): one per stretch of its runs in the same state, its colour and dots.)
        private void MakeLaneLines(DrawnLane drawn)
        {
            drawn.Strokes.Clear();
            LaneTrack track = drawn.Lane.Track;
            drawn.Conditions = Conditions(track);
            int n = track.Points.Count;
            for (int k = 0; k < track.Runs.Count;)
            {
                int last = k;
                while (last + 1 < track.Runs.Count && drawn.Conditions[last + 1] == drawn.Conditions[k])
                    last++;
                var (start, end) = Span(track.Runs[k].Start, track.Runs[last].End, n);
                if (end > start)
                {
                    int count = end - start + 1;
                    List<GeoPosition> along = Along(track.Points.GetRange(start, count));
                    Color colour = LineColourOf(drawn.Ours, drawn.Conditions[k]);
                    // ((Globe map, package 3, second part) The stretch for the globe's renderer (GlobeLanes). ((Rework F3b: trunks
                    // thick, feeders thin, same state colours) Its width by its place in the depot chain, its dashes' gaps by its state:
                    // ((Thinner) the globe's own look, GlobeLanes.WidthPx and GapPx.))
                    drawn.Strokes.Add(new GlobeLanes.Stroke
                    {
                        Lat = along.Select(p => p._latitude).ToArray(), Lon = along.Select(p => p._longitude).ToArray(),
                        Units = Slice(track.Offsets, start, count), TanLon = Slice(drawn.TanLon, start, count), TanLat = Slice(drawn.TanLat, start, count),
                        RoomLeft = track.RoomLeft == null ? null : Slice(track.RoomLeft, start, count),
                        RoomRight = track.RoomRight == null ? null : Slice(track.RoomRight, start, count),
                        R = colour.R, G = colour.G, B = colour.B, A = colour.A, Ours = drawn.Ours, Role = drawn.Lane.Role, Condition = drawn.Conditions[k],
                    });
                }
                k = last + 1;
            }
        }

        private static double[] Slice(double[] values, int start, int count)
        {
            var slice = new double[count];
            Array.Copy(values, start, slice, 0, count);
            return slice;
        }

        // A track's box: its latitudes, and its longitudes as a middle and half a span (theatre longitudes, round the date line too).
        private static void Box(Drawn drawn)
        {
            GeoPoint first = drawn.Centre[0];
            double minLat = first.Lat, maxLat = first.Lat, minLon = 0, maxLon = 0;
            foreach (GeoPoint p in drawn.Centre)
            {
                double lon = GeoPoint.Lon180(p.Lon - first.Lon);
                (minLat, maxLat, minLon, maxLon) = (Math.Min(minLat, p.Lat), Math.Max(maxLat, p.Lat), Math.Min(minLon, lon), Math.Max(maxLon, lon));
            }
            (drawn.MinLat, drawn.MaxLat, drawn.MidLon, drawn.HalfLon) = (minLat, maxLat, first.Lon + (minLon + maxLon) / 2, (maxLon - minLon) / 2);
        }

        private static Color LineColourOf(bool ours, LaneCondition condition) =>
            !ours ? EnemyLane : condition == LaneCondition.Secure ? OurLane : condition == LaneCondition.Contested ? OurContested : OurInterdicted;

        // (F14) The corridor band laid on a segment's whole line (null: none shown; 0.25.1 TEST G3: the segment's, not the
        // hovered track's stretch), its width for the zoom, its side's colour.
        private void Band(LaneSegment segment)
        {
            if (_band == null || ReferenceEquals(segment, _banded))
                return;
            _banded = segment;
            if (segment == null || segment.Points.Count < 2)
            {
                _band.Visibility = Visibility.Collapsed;
                return;
            }
            // ((The band changed with the zoom level) The corridor's real shape on the map, not a stroke sized in pixels.
            // The stroke was capped at 400 px, so it stopped growing when zoomed in, was scaled twice during a zoom, and had one width for a bent
            // segment. This shape scales with the map and shows what LaneAttrition counts. Its edge is drawn too.)
            if (!_segmentLines.TryGetValue(segment, out List<GeoPosition> line))
                _segmentLines[segment] = line = Along(Lanes.CorridorOutline(segment.Points));
            bool ours = segment.SideId == _sim.State.PlayerSideId;
            _band.Locations = line;
            _band.Fill = Brush(ours ? OurBand : EnemyBand);
            _band.Stroke = Brush(ours ? OurBandEdge : EnemyBandEdge);
            _band.Visibility = Visibility.Visible;
        }

        private void MakeCrosses()
        {
            _marks.Children.Clear();
            _sinkingWindow.Reset(_sim.State.Now);
            foreach (LaneSinking sinking in _sim.Lanes.RecentSinkings())
            {
                _sinkingWindow.Include(sinking.When);
                var cross = new TextBlock
                {
                    Text = "×", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = Brush(Sunk),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                };
                MapPanel.SetLocation(cross, GameGeo.Location(sinking.At));
                _marks.Children.Add(cross);
            }
        }

        private static Color ColourOf(LaneCondition condition) =>
            condition == LaneCondition.Secure ? Secure : condition == LaneCondition.Contested ? Contested : Interdicted;

        // A line given from its first point on (theatre longitudes, continuous), so it never jumps a turn at the date line (as the weather's).
        private static List<GeoPosition> Along(IReadOnlyList<GeoPoint> points)
        {
            double lon0 = GeoPoint.Lon180(points[0].Lon), shift = lon0 - points[0].Lon;
            var list = new List<GeoPosition>(points.Count);
            foreach (GeoPoint p in points)
                list.Add(GameGeo.Unwrapped(p.Lat, p.Lon + shift));
            return list;
        }

        private static SolidColorBrush Brush(Color c)
        {
            uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            if (!BrushCache.TryGetValue(key, out SolidColorBrush brush))
                BrushCache[key] = brush = new SolidColorBrush(c);
            return brush;
        }

        // --- The tooltip ----------------------------------------------------------------------------------------

        private void Hover(MouseEventArgs args)
        {
            try
            {
                MapBase map = Map;
                // ((Globe map, package 3) Not while a mouse button is held (a drag pans the map: no sums on its frames).)
                if (GlobeLines.ButtonHeld(args) || _root == null || Hidden || map == null || _hover == null || !OverMap(args.Source as DependencyObject, map, out bool tipped) || tipped)
                {
                    _hoverAt = null;
                    if (_hover != null)
                        _hover.Visibility = Visibility.Collapsed;
                    Band(null);
                    return;
                }
                _hoverAt = args.GetPosition(map);
                ShowHover(map);
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Sea lanes tooltip: {e.Message}");
            }
        }

        private void ShowHover(MapBase map)
        {
            _hoverRefresh = UnityEngine.Time.realtimeSinceStartup + HoverRefreshSeconds;
            Point view = _hoverAt.Value;
            // ((Globe map, package 3, second part) The point under the cursor on the sphere and HoverPx in nm there; off the disc, no tip.)
            if (!GlobeLines.HoverAt(map, view, HoverPx, out GeoPoint p, out _hoverNm))
            {
                _hover.Visibility = Visibility.Collapsed;
                Band(null);
                return;
            }
            // ((Rework N6) An airlift's ring or path first, then a lane.)
            DrawnAirlift airlift = AirliftUnder(p);
            Drawn hovered = airlift == null ? UnderNm(p) : null;
            LaneSegment segment = hovered?.Segment;
            LaneSegmentState record = segment == null ? null : _sim.Lanes.StateOf(segment);
            // ((F14) The corridor band on the hovered segment only.)
            Band(record != null ? segment : null);
            if (airlift != null)
            {
                (_hoverHead.Text, _hoverBody.Text) = AirliftTipOf(airlift);
                _hoverHead.Foreground = Brush(airlift.Ours ? OurAirlift : EnemyAirlift);
            }
            else if (record == null)
            {
                _hover.Visibility = Visibility.Collapsed;
                return;
            }
            else
            {
                (_hoverHead.Text, _hoverBody.Text) = Describe(segment, record);
                _hoverHead.Foreground = Brush(ColourOf(Lanes.ConditionOf(record.Quality)));
            }
            // Right and below the cursor (flipped near the map's edges); with the weather readout shown, on its side and past it.
            var readout = _readout?.Invoke() ?? (false, false, false, 0);
            bool left = readout.Shown ? readout.Left : view.X > map.RenderSize.Width - 360;
            bool up = readout.Shown ? readout.Up : view.Y > map.RenderSize.Height - 200;
            float past = readout.Shown ? (float)readout.Height + 4 : 0;
            // ((Rework N2) Stacked under the readout, the box's own height counted too: with no room for both below the cursor
            // it goes above the cursor instead, clear of the readout, rather than off the map's bottom edge.)
            // (Measured once visible: a collapsed element measures 0. Its height after its last layout, if larger, counts
            // too; a fallback of 120 px when neither is known.)
            if (readout.Shown && !readout.Up)
            {
                _hover.Visibility = Visibility.Visible;
                _hover.Measure(new Noesis.Size(float.PositiveInfinity, float.PositiveInfinity));
                float own = Math.Max(_hover.DesiredSize.Height, (float)_hover.ActualHeight);
                if (own <= 0)
                    own = 120;
                if (view.Y + 16 + past + own > map.RenderSize.Height)
                {
                    up = true;
                    past = 0;
                }
            }
            _hover.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _hover.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _hover.Margin = new Thickness(left ? 0 : 18, up ? 0 : 16 + past, left ? 14 : 0, up ? 12 + past : 0);
            _hover.Visibility = Visibility.Visible;
            MapPanel.SetLocation(_hover, GameGeo.Location(p));
        }

        // "Our sea lane: Yokosuka–Sasebo, Yokosuka–Kure" (the head), "64 % · contested, heading for 70 %" and its causes, the points first:
        // "−30  Submarine contact". Ours with the quality it heads for; the enemy's with only what we know of its causes (Lanes.FogSafe).
        private (string Head, string Body) Describe(LaneSegment segment, LaneSegmentState record)
        {
            bool ours = segment.SideId == _sim.State.PlayerSideId;
            List<string> names = segment.Lanes.Select(l => l.Name).ToList();
            string lanes = names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more";
            string head = $"{(ours ? "Our sea lane" : "Enemy sea lane")}: {lanes}";
            var body = new List<string> { $"{record.Quality:0} % · {Lanes.ConditionOf(record.Quality).ToString().ToLowerInvariant()}{(ours && Math.Abs(record.Target - record.Quality) >= 0.5 ? $", heading for {record.Target:0} %" : "")}" };
            // ((Rework N6) In the words the Logistics panel's Sea lanes tab uses too: Core/Sim/Lanes/LogisticsReadout.CauseLines. (Rework N5) A
            // depot of its lanes struck: "Yokosuka depot struck: its output −50 % until 5 Jun 02:00Z", the flow, not the quality. Both sides':
            // only the player's strikes hit the enemy's depots, and each was reported.)
            // (The stretch an Admiralty order of the player's names, said where he looks for it (worked out on hover only).)
            if (ours && _sim.Admiralty.CoverOrderOn(segment.SideId, segment.Id) is AdmiraltyOrder order)
                body.Add($"The Admiralty's order \"{order.Title}\" asks for this stretch: Cover a lane on it");
            List<string> causes = LogisticsReadout.CauseLines(_sim.State, segment, record, _sim.State.PlayerSideId);
            body.AddRange(causes);
            if (ours && causes.Count == 0)
                body.Add("Nothing known against it");
            if (!ours)
                body.Add("What the enemy knows there is not known to us");
            // (How close a unit has to be)
            body.Add($"Forces within {Lanes.CorridorNm:0} nm of the line count: the shaded band");
            return (head, string.Join("\n", body));
        }

        // The cursor on the map itself (or something on it), not on a window or a bar over it; `tipped`: on something with a tooltip of its
        // own (a base marker, a convoy's dot, a unit), whose tooltip it leaves alone.
        internal static bool OverMap(DependencyObject source, MapBase map, out bool tipped)
        {
            tipped = false;
            for (DependencyObject at = source; at != null; at = VisualTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, map))
                    return true;
                if (at is Window)
                    return false;
                if (at is FrameworkElement element && element.ToolTip != null)
                    tipped = true;
            }
            return false;
        }
    }
}
