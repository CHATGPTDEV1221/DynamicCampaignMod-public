using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework H4: the map draws the front line and division counters only, no grid)
    // The land war on the campaign map, under the bases and units, above the sea lanes (attached after them, before the bases):
    // - THE LINE (GlobeFront: the game's own line renderer on the globe, never Noesis paths): every boundary between the two sides' land, pockets and landings
    //   included (Core/Sim/Fronts/FrontLines, from the baked raster), our tint on our side and the enemy's on his, teeth where a side
    //   attacks across it that hour; exact for both sides. Made again only when a cell changes hands (LandFronts.OwnerVersion:
    //   at most every LineSeconds of real time, so a fast-forward redraws it a couple of times a second), its teeth with the hour's
    //   attacks. (H4 had the land never tinted by its holder; H TEST 1, K3 tints it: TintLayer, below.)
    // - THE UNITS: (Land unit plates: the ground units' look at every zoom level, the Hearts of Iron IV feel and look for the
    //   divisions) PLATES (Kit/LandPlate: the one drawing for
    //   every level, at 1:1 screen pixels, never scaled), in place of H4's division counters, I1c's corps counters and I-14's army counters
    //   with their push and leader lines. The rule: (1) divisions as soon as there is room: single
    //   divisions from about one zoom step in from the theatre view, merged into a corps plate, then an army plate, only where two would
    //   overlap, the whole globe armies or one plate per front, a merge at a standing zoom at most once a day; (2) two bars; (5)
    //   plates step aside from base icons and key-city dots only, names drawn over them. The tree (stacks, corps
    //   parts, armies, a side's front: Core/Sim/Fronts/PlateClusters, from FrontCorps.Groups and Armies) made again on a land-war hour or a unit
    //   change in the tick (Refresh); the cut and the layout only at a settled zoom step (GlobeLines.FadePpd), after a pan has settled more
    //   than ReplacePx from the last layout, or after a new tree (Replate); each plate ONE MapPanel child placed through Latitude and Longitude,
    //   in one panel per front and side, a panel out of view collapsed on a pan (GlobeFraming.OutOfView, as NameLayer) and faded towards the
    //   limb by its centre's z (Cull: the only work of ours on a pan frame, a test a panel). Hovered: a stack's division tooltip (FrontReadout
    //   .CounterTip), a corps', army's or front's corps tooltip (FrontCorps.TipView laid out by TipElement); clicked (ours): a stack's or
    //   corps' card (CorpsClicked), an army or front plate zoomed one step in on it.
    // - THE KEY CITIES (a faded dot, the name shown only when zoomed in; capitals named from the opening
    //   zoom): every key city of the land map but those a base marker names, a faded dot in its holder's pale tint (the base names'
    //   tints: subtle), its name in the base labels' small spaced capitals: a capital's as the base names, the others' only from a zoom
    //   step in (FrontCounters.CityNameOpacity); the dots gone (collapsed) far out.
    // - Hovering THE LINE (within HoverPx): its front's name, both sides' supply and posture (the enemy's as the fog lets us judge), who
    //   attacks there, the last 24 h (FrontReadout.LineTip), in a box as the sea lanes' tooltip, looked at again while the cursor rests.
    // Each part hidden from the test menu (MapPerf.HideFrontLine; the plates with HideCounters or HideCorps; HideCities) to measure it in the
    // "Map perf" lines. Under the deployment scene, hidden. A campaign without the land war (an older save): nothing attached.
    // (H TEST 1, the land war) K2: the country borders drawn thin under the line
    // (GlobeFront.SetBorders; MapPerf.HideBorders). K3: the land tinted by its holder (TintLayer, one texture under the fog; Options' "Land
    // tinted by side", MapPerf.HideLandTint), painted again with the line. K5: the line in Civ 6's look (GlobeFront), in the plates' APP-6
    // light blue and light red, as the tint (one system). K6: the key cities' names and dots by tier (FrontCounters.CityNameOpacity,
    // CityDotOpacity): capitals' from where the base names are whole, the others' a zoom step later, each dot just ahead of its name.
    // (Rework I1c) THE CORPS OUTLINES: a corps (ours, the enemy's identified ones) outlined by a dashed hull in its side's colour
    // (GlobeFront) with a name tab (ours here). ((Land unit plates, part 2; only when selected or
    // hovered) Only the selected corps' and the one under the mouse (after a short rest: Outlines, HoverOutline), at any zoom, each built
    // once per tree and zoom half-step; the old ladder's outlines at mid zoom are gone.)
    // ((Part 2) THE STATES on our plates (FrontCorps.PlateStates and Shown) and THE SLIDE AND FADE of a new layout (Slides, Ghosts; a
    // quick slide and fade), Noesis animations started once per change.)
    internal sealed class FrontLayer
    {
        private const double MetresPerDegree = 111319.49079327358;
        private const double HoverPx = 8;
        private const float HoverRefreshSeconds = 0.25f, LineSeconds = 0.5f;
        // (The corps tabs' small APP-6 frames: ours a rectangle, the enemy's a diamond.)
        private const string OurFrame = "M 0.5 0.5 L 23.5 0.5 L 23.5 14.5 L 0.5 14.5 Z";
        private const string EnemyFrame = "M 11 0.5 L 21.5 11 L 11 21.5 L 0.5 11 Z";
        private static Geometry _ourFrame, _enemyFrame;

        // --- (Land unit plates) The switches: each a guess only the game can settle, a numbered open point
        // (said in the log line "Front plates: ...") ---------------------------------
        // (1) Plates step aside from base icons and key-city dots (one with no offset clear of them overlaps,
        // never merges up: PlateClusters); false: no blocks.
        internal const bool PlateBlocks = true;
        // (2) A base icon or key-city dot kept clear only while it is drawn at the zoom (BaseMarkerFade, CityDotOpacity); false: always, so a
        // zoom in never moves plates because an icon appeared (but far out, where the icons are gone, plates step round invisible ones).
        internal const bool BlocksWhenShown = true;
        // (2b) ((Stuttgart, Luxembourg, Rotterdam, Brussels and more were written across a plate) Plates step
        // aside from the key cities' NAMES too, while a name is drawn at the zoom; false: only from their dots, a name drawn over a plate.
        internal const bool NameBlocks = true;
        // (3) A pan collapses the panels out of view (as NameLayer); false: every panel stays shown, the game arranging all plates on a pan.
        internal const bool CullOnPan = true;
        // (4) A front's panel faded towards the limb by its centre's z (whole above LimbFull, LimbHalf down to LimbGone, collapsed below);
        // false: whole everywhere (the game parks plates behind the horizon itself).
        internal const bool LimbFade = true;
        // (5) Laid out again once a pan has settled ReplacePx from the last layout (the squeeze towards the limb changes); false: only on a zoom
        // step or a new hour.
        internal const bool RelayoutAfterPan = true;
        // (7) The plates under the base markers and their names (BaseLayer: a base's icon and name are one element), stepping aside from the
        // icons; true: the plates moved over the bases' layer at the first frame (over the icons, but then over the bases' and key cities' names
        // too, against the rule of names over units).
        internal const bool PlatesOverBases = false;
        // (8) Our army or front plate clicked: the map zoomed one step in, centred on it; false: its tooltip only.
        internal const bool ArmyClickZooms = true;
        // ((Part 2) (15) A quick slide and fade: a new layout's plates slide and fade over SlideSeconds (Slides),
        // never more than MostSlides at once; false: placed at once.)
        internal const bool PlateSlide = true;
        private const double SlideSeconds = 0.2;
        // ((Part 2) The ghosts' pool kept at the most that can play at once: never made and dropped again at every layout.)
        private const int MostSlides = 160, SpareGhosts = 80;
        private const double ReplacePx = 96, LimbFull = PlateClusters.MinSqueeze, LimbGone = 0.17, LimbHalf = 0.5;
        private const float PanSettleSeconds = 0.2f;
        // (Kept collapsed at most this many unused plates a panel: a MapPanel walks all its children on every pan frame, collapsed ones too.)
        private const int SparePlates = 2;
        // (A plate's reach from its point for the cull, px: half its width, its mark and a name under it.)
        private const double PlateReachPx = 70;

        private readonly CampaignSim _sim;
        private Grid _root, _platesRoot;
        private TintLayer _tint;
        private RailLayer _rail;
        private MapPanel _dots, _capitalDots, _names, _capitalNames, _brackets, _ticks, _hoverPanel;
        private Border _hover;
        private TextBlock _hoverHead, _hoverBody;
        private CampaignView _view;
        private MouseEventHandler _onMove;

        private FrontLines _lines;
        private int _ownerVersion = -1;
        private DateTime _attackHour;
        private int _attackCounterRevision = -1, _attackRevision;
        private (int Readout, int Rail, int Supply, int Lanes) _lineFacts;
        private float _nextLine;
        private Point? _hoverAt;
        private float _hoverRefresh;
        private int _hoverFailures;
        private (long Pair, long Minute) _tipKey = (-1, -1);
        private (string Head, string Body) _tip;

        private sealed class City
        {
            public string Name, Holder, Tier;
            public Ellipse Dot;
            public TextBlock Label;
            public GeoPoint At;
        }

        private readonly List<City> _cities = new List<City>();

        private sealed class BracketView
        {
            public Border Tab;
            public Path TabFrame;
            public TextBlock TabText;
            public CorpsBracket Bracket;
            // (Its side's look given at its first fill, again only when its side changes.)
            public bool Ours, Filled;
        }

        // ((Land unit plates) A front and side's panel: its plates (the first Used shown, at most SparePlates more kept collapsed), its centre
        // (its front node's anchor) and reach (radians) for the cull, whether a pan put it out of view, its limb opacity, shown.)
        private sealed class PlatePanel
        {
            public MapPanel Panel;
            public readonly List<LandPlate> Plates = new List<LandPlate>();
            public int Used;
            public double Lat, Lon, Radius;
            public bool Shown;
            public float Opacity = 1;
        }

        private readonly List<BracketView> _bracketPool = new List<BracketView>();
        private readonly List<Rectangle> _tickPool = new List<Rectangle>();
        private List<CounterUnit> _units = new List<CounterUnit>();
        // ((Rework I1c) The units' corps groups (FrontCorps.Groups), made when the plates or the brackets are next wanted after the units change.)
        private List<CorpsCounter> _groups;
        // (The corps tooltips made, by counter key, until the units change.)
        private readonly Dictionary<string, UIElement> _tips = new Dictionary<string, UIElement>();
        // (The stacks' text tooltips made, by node key, until the units change.)
        private readonly Dictionary<string, string> _stackTips = new Dictionary<string, string>(StringComparer.Ordinal);
        private (DateTime Hour, int Owners, int Divisions, bool Fog, int Clock, long Recce) _unitsKey;
        private bool _unitsKeyed;
        // (What the plates' tree and the brackets were last made from: the land war's hour, the line, the
        // divisions, the fog, the clock's hour and the units' signature (FrontCounters.Signature).)
        private (DateTime Hour, int Owners, int Divisions, bool Fog, int Clock, long Shown) _corpsKey;
        private Dictionary<long, byte> _attacks;
        private int _zoomLevel = int.MinValue;
        private double _ppd = double.NaN, _dotFade = -1, _capitalDotFade = -1, _nameFade = -1, _capitalFade = -1;
        private bool _rebracket;
        // ((Land unit plates, part 2) The outlines: the corps the mouse is on (wanted, since when, pending its rest) and the one outlined; each
        // corps' outline cached for the tree and zoom half-step it was built at.)
        // ((The mouse hover must not lag) 0.12 s, not 0.35: a sweep still draws nothing, a
        // rest shows it at once; the plates' tooltips open after TipDelayMs (Noesis' own default is longer).)
        private const float HoverOutlineSeconds = 0.12f;
        private const int TipDelayMs = 150;
        private CorpsCounter _outlineWanted, _outlineHovered;
        private float _outlineSince;
        private bool _outlinePending;
        private int _outlineStep = int.MinValue;
        private readonly Dictionary<string, CorpsBracket> _outlineCache = new Dictionary<string, CorpsBracket>(StringComparer.Ordinal);
        // ((Rework I1c) The corps the card shows (its id and front) and its cells ticked; the tick cells' signature.)
        private (string Corps, string Front) _selected;
        private IReadOnlyList<int> _tickCells;

        // ((Land unit plates) The tree (PlateClusters.Build), each unit's corps part, the cut's memory, the panels by front and side; the layout
        // wanted (a new tree at the same view, or a new view: a zoom step, a pan settled); the view it was last laid out at; the centre and
        // matrix last seen (the pan's settle) and last culled; the bases' boxes kept clear.)
        private enum Want { None, Hour, View }

        private List<PlateNode> _tree;
        private Dictionary<CounterUnit, CorpsCounter> _corpsOf = new Dictionary<CounterUnit, CorpsCounter>();
        private readonly PlateClusters _clusters = new PlateClusters();
        private readonly Dictionary<(string Front, bool Ours), PlatePanel> _panels = new Dictionary<(string, bool), PlatePanel>();
        private Want _replate;
        private double _laidPpd = double.NaN, _laidLat = double.NaN, _laidLon;
        private double _seenLat = double.NaN, _seenLon, _cullLat = double.NaN, _cullLon;
        private Matrix _seenMatrix, _cullMatrix;
        private float _panSince;
        private bool _platesHidden, _platesMoved, _panPending;
        // ((Part 2)A new tree since the last layout: whatever that layout is run as (an hour folded into a zoom
        // step or a settled pan is a View), the enemy's plates are placed still (Slides). And since when a layout has been waiting: one held
        // by a view that never stands still (the map following a group) is laid out after LayoutHeldMostSeconds all the same.)
        private bool _treeChanged, _laidMoving;
        private float _wantSince;
        private const float LayoutHeldMostSeconds = 2f;
        private readonly List<(double Lat, double Lon, double W, double H, bool Naval)> _baseBoxes = new List<(double, double, double, double, bool)>();
        private int _plateLogs, _cullLogs, _treeLogs, _fillFailures, _slideLogs;
        // ((Part 2) What the last layout drew (key: place and look), for the next one's slides; the ghosts' panel, pool, number used and end.)
        private Dictionary<string, (double Lat, double Lon, PlateLook Look)> _drawnBefore = new Dictionary<string, (double, double, PlateLook)>(StringComparer.Ordinal);
        private MapPanel _ghosts;
        private readonly List<LandPlate> _ghostPool = new List<LandPlate>();
        private int _ghostsUsed;
        private float _ghostsUntil;

        private static readonly SolidColorBrush Black = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
        private static readonly SolidColorBrush White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        // (APP-6's fills: friendly "crystal blue", hostile "salmon". ((Rework Q1.5) One definition with the corps card and the Fronts
        // window: Kit/CorpsLook.))
        private static readonly SolidColorBrush FriendlyFill = CorpsLook.FriendlyFill, HostileFill = CorpsLook.HostileFill;
        private static readonly SolidColorBrush Halo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30));
        // (The base names' tints, 0.25.1 TEST G6: pale blue ours, pale red the enemy's; a neutral grey for a city on no side's cell.)
        private static readonly SolidColorBrush OurTint = new SolidColorBrush(Color.FromArgb(255, 0xD6, 0xE4, 0xF1)), EnemyTint = new SolidColorBrush(Color.FromArgb(255, 0xF1, 0xD9, 0xD6)),
            NoTint = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0xCC, 0xD0));
        // ((H TEST 1, K5) The line's tints: the plates' APP-6 fills, as the land's tint (LandTint): one system, light blue ours, light red
        // the enemy's, the line's dark core giving it its edge.)
        private static readonly (byte, byte, byte, byte) OurLine = (LandTint.Ours.R, LandTint.Ours.G, LandTint.Ours.B, 255),
            EnemyLine = (LandTint.Theirs.R, LandTint.Theirs.G, LandTint.Theirs.B, 255);

        // ((Rework I1c) The tabs' box; the names' inks.)
        private static readonly SolidColorBrush CountBack = Solid(0x15, 0x17, 0x1A), OurInk = Solid(0xEE, 0xF7, 0xFB), EnemyInk = Solid(0xFF, 0xB3, 0xAD);
        private static readonly SolidColorBrush OurHull = new SolidColorBrush(Color.FromArgb(18, 0x80, 0xE0, 0xFF)), EnemyHull = new SolidColorBrush(Color.FromArgb(15, 0xFF, 0x80, 0x80)),
            OurEdge = new SolidColorBrush(Color.FromArgb(215, 0x80, 0xE0, 0xFF)), EnemyEdge = new SolidColorBrush(Color.FromArgb(205, 0xFF, 0x80, 0x80));

        private static SolidColorBrush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        public FrontLayer(CampaignSim sim)
        {
            _sim = sim;
        }

        public bool Hidden { get; set; }

        // ((Rework I1c) One of our corps clicked (CampaignUI opens its card); the divisions the fog shows now (the card's "facing").)
        internal Action<CorpsCounter> CorpsClicked;
        // ((Front AI FA7) An enemy land-plan arrow clicked: its report's id.)
        internal Action<int> ReportClicked;
        private LandPlanLayer _plans;
        // ((Front AI FA7) Show on map: the arrow of a report lit.)
        internal void PickPlan(string key) => _plans?.Pick(key);
        internal IReadOnlyList<CounterUnit> Seen => _units;

        private bool On => _sim.Fronts?.On == true;

        private MapBase Map => _ticks?.ParentMap;

        public void Attach()
        {
            if (!On)
            {
                Plugin.Log.LogInfo("Land fronts on the map: this campaign has no land war (an older save, or no land map); nothing drawn.");
                return;
            }
            _ourFrame ??= Geometry.Parse(OurFrame);
            _enemyFrame ??= Geometry.Parse(EnemyFrame);
            _dots = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _capitalDots = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _names = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _capitalNames = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            // ((Rework I1c) The brackets' tabs (hovered and clicked), the ticks of the card's cells.)
            _brackets = MapBinding.Bind(new MapPanel { Visibility = Visibility.Collapsed });
            _ticks = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            // ((Land unit plates) The plates' panels, one per front and side, made as their fronts are first drawn.)
            _platesRoot = new Grid();
            // ((Part 2) The merged-away plates' ghosts, under the plates, collapsed while none fades.)
            _ghosts = MapBinding.Bind(new MapPanel { IsHitTestVisible = false, Visibility = Visibility.Collapsed });
            _platesRoot.Children.Add(_ghosts);
            // ((Part 2)Timed with the plates' panels in MapPerf's "land plates' arrange".)
            MapPerf.PlatePanels.Add(_ghosts);
            // ((With the mouse over a unit the map would not zoom) The game zooms from a Thumb
            // that is a sibling UNDER the map's foreground layer (the map screen's XAML: MapBase > Thumb with the MapDragger behaviour, then the
            // GizmoLayer holding ForegroundElements), so a wheel over a hit-testable plate or tab bubbles up past it and dies. Here the same zoom
            // as the game's MapDragger.MapZoom, once for the plates' root and the tabs' panel.)
            _platesRoot.MouseWheel += OnWheel;
            _brackets.MouseWheel += OnWheel;
            _root = new Grid();
            // ((Rework I2) The rail over the line, under everything else of the land war's.)
            _rail = new RailLayer(_sim);
            _rail.Attach();
            if (_rail.Root != null)
                _root.Children.Add(_rail.Root);
            _root.Children.Add(_ticks);
            _root.Children.Add(_dots);
            _root.Children.Add(_capitalDots);
            // ((Front AI FA7) The fronts' plans: the arrows under the plates, their grades and words over them.)
            _plans = new LandPlanLayer(_sim) { ReportClicked = id => ReportClicked?.Invoke(id) };
            _root.Children.Add(_plans.Lines);
            _root.Children.Add(_platesRoot);
            // ((Land unit plates) The corps tabs over the plates, so they stay clickable until the next part replaces them.)
            _root.Children.Add(_brackets);
            // ((Globe map, package 4; label overlap: an order fix only) The key cities' names over the plates, not
            // under them (their dots stay under); the plans' chips, which take clicks, still on top.)
            _root.Children.Add(_names);
            _root.Children.Add(_capitalNames);
            _root.Children.Add(_plans.Chips);
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            // (Under the units and bases: before the campaign map's own layer; attached after the lanes, before the bases.)
            // ((Land unit plates) Still under the base markers: a plate steps aside from a base's icon (PlateBlocks) instead of
            // lying under it, and the bases' names (one element with their icons, BaseLayer) stay over the plates:
            // names over units.)
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);
            // ((H TEST 1, K3) The tint: under the fog, first of all.)
            _tint = new TintLayer(_sim);
            _tint.Attach();
            MakeCities();
            MakeBaseBoxes();

            _hoverHead = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8)) };
            _hoverBody = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0xCE, 0xD4)) };
            var stack = new StackPanel();
            stack.Children.Add(_hoverHead);
            stack.Children.Add(_hoverBody);
            _hover = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(225, 0x10, 0x14, 0x18)), BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x50, 0x58, 0x60)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(7, 4, 7, 5), Child = stack,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, 16, 0, 0),
                IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            };
            _hoverPanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _hoverPanel.Children.Add(_hover);
            map.ForegroundElements.Add(_hoverPanel);
            _plans.Attach();
            _view = CampaignView.Instance;
            // (Every mouse move over the view: timed (Timed), so the next run shows what it costs.)
            _onMove = (sender, args) =>
            {
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                Hover(args);
                Timed("a mouse move over the map (the front line's tooltip)", start);
            };
            _view.PreviewMouseMove += _onMove;
            _ownerVersion = -1;
            _unitsKey = default;
            _unitsKeyed = false;
            _attacks = null;
            (_tree, _replate, _laidPpd, _laidLat, _seenLat, _cullLat) = (null, Want.View, double.NaN, double.NaN, double.NaN, double.NaN);
            Plugin.Log.LogInfo($"Front plates: switches blocks {(PlateBlocks ? (BlocksWhenShown ? "base icons and key-city dots while drawn" : "base icons and key-city dots ALWAYS") : "OFF")}{(PlateBlocks && NameBlocks ? " and key-city names" : "")}, "
                               + $"cull on a pan {(CullOnPan ? "on" : "OFF")}, limb fade {(LimbFade ? $"whole from z {LimbFull:0.00}, half to z {LimbGone:0.00}" : "OFF")}, "
                               + $"laid out again after a pan {(RelayoutAfterPan ? $"of {ReplacePx:0} px" : "OFF")}, {(PlatesOverBases ? "OVER the bases" : "under the bases")}, "
                               + $"army click {(ArmyClickZooms ? "zooms in" : "OFF")}, symbols {(LandPlate.SymbolPreScaled ? "pre-scaled" : "STRETCHED")}, slide and fade {(PlateSlide ? $"{SlideSeconds:0.##} s, at most {MostSlides}" : "OFF")}, outlines on selection or a {HoverOutlineSeconds:0.##} s hover; {_baseBoxes.Count} base icons and {_cities.Count} key-city dots to keep clear.");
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
                if (_platesMoved && _platesRoot != null)
                    map?.ForegroundElements.Remove(_platesRoot);
            }
            _platesMoved = false;
            _tint?.Detach();
            _tint = null;
            _rail?.Detach();
            _rail = null;
            _plans?.Detach();
            _plans = null;
            _root = null;
            _hoverPanel = null;
            foreach (PlatePanel panel in _panels.Values)
                MapPerf.PlatePanels.Remove(panel.Panel);
            _panels.Clear();
            _platesRoot = null;
            if (_ghosts != null)
                MapPerf.PlatePanels.Remove(_ghosts);
            _ghosts = null;
            _ghostPool.Clear();
            _ghostsUsed = 0;
            _drawnBefore = new Dictionary<string, (double, double, PlateLook)>(StringComparer.Ordinal);
            _outlineCache.Clear();
            (_outlineWanted, _outlineHovered, _outlinePending) = (null, null, false);
            _brackets = _ticks = _dots = _capitalDots = _names = _capitalNames = null;
            _cities.Clear();
            _baseBoxes.Clear();
            _bracketPool.Clear();
            _tickPool.Clear();
            _groups = null;
            _tree = null;
            _corpsOf = new Dictionary<CounterUnit, CorpsCounter>();
            _tips.Clear();
            _stackTips.Clear();
            _tickCells = null;
            _lines = null;
            _hoverAt = null;
        }

        // --- The tick (a few times a second) -------------------------------------------------------------------------------------------

        public void Refresh()
        {
            if (_root == null)
                return;
            _root.Visibility = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_platesMoved)
                Show(_platesRoot, !Hidden && !_platesHidden);
            _rail?.Refresh(Map, Hidden);
            _plans?.Refresh(Map, Hidden);
            // ((Globe map, package 3, second part) The line, its borders, glow and corps outlines are GlobeFront's: hidden with the
            // layer or by the test menu's own front line switch. ((Package 3)The corps outlines go with the layer only, not with
            // the front line's test switch.)
            GlobeFront.Hide(Hidden, MapPerf.HideFrontLine);
            if (Hidden)
            {
                HideHover();
                _tint?.Refresh(false, null, false, release: false);
                // ((Part 2)The places drawn forgotten and the ghosts gone: the first layout after the scene never slides from
                // places drawn before it.)
                if (_drawnBefore.Count > 0)
                    _drawnBefore.Clear();
                if (_ghostsUsed > 0)
                    HideGhosts();
                // ((Part 2)Hidden (the deployment scene): no hover outline left over or pending for when it comes back.)
                if (_outlineHovered != null || _outlinePending)
                {
                    (_outlineWanted, _outlineHovered, _outlinePending) = (null, null, false);
                    _rebracket = true;
                }
                return;
            }
            ShowFades();
            LandFronts fronts = _sim.Fronts;
            float now = UnityEngine.Time.realtimeSinceStartup;
            bool owners = fronts.OwnerVersion != _ownerVersion && now >= _nextLine;
            if (owners)
            {
                _ownerVersion = fronts.OwnerVersion;
                _nextLine = now + LineSeconds;
                long built = MapPerf.Start();
                _lines = FrontLines.Build(fronts.Map, fronts.Owner, fronts.ContactCells());
                MapPerf.Add("tick front line built", built);
                TintCities();
                _tipKey = (-1, -1);
            }
            // ((H TEST 1, K2, K3) The borders under the line; the tint, painted again with the line.)
            GlobeFront.SetBorders(LandBorders.Of(fronts.Map), !MapPerf.HideBorders);
            long tinted = MapPerf.Start();
            _tint.Refresh(Game.Session.ModOptions.Current.ShowLandTint && !MapPerf.HideLandTint, _lines, owners);
            MapPerf.Add("tick land tint", tinted);
            // A shared order or casualty can change attacks within the same land hour.
            int counterRevision = _sim.GuestCounters == null ? -1 : _sim.GuestCounterRevision;
            int attackRevision = _sim.GuestFronts != null ? _sim.GuestAttackRevision : _sim.Corps.RefreshAttacks();
            var facts = (_sim.GuestFrontRevision, fronts.Rail?.CutVersion ?? 0, fronts.SupplyRevision, _sim.Lanes.Revision);
            if (_lineFacts != facts)
            {
                _tipKey = (-1, -1);
                _lineFacts = facts;
                _tips.Clear();
                _stackTips.Clear();
            }
            // Keep this decision for both caches. A repair can replace every
            // counter even when the rebuilt marker signature is identical.
            bool refreshPlates = counterRevision != _attackCounterRevision || attackRevision != _attackRevision;
            if (owners || _sim.State.Fronts.SteppedThrough != _attackHour || refreshPlates)
            {
                _attackHour = _sim.State.Fronts.SteppedThrough;
                Dictionary<long, byte> attacks = _sim.GuestFronts?.Attacks ?? FrontLines.Attacks(fronts, _sim.State.Fronts);
                // (Baked again only with a new line or other attacks: every land hour before, the same picture.)
                if (owners || !SameAttacks(attacks, _attacks))
                {
                    _attacks = attacks;
                    _tipKey = (-1, -1);
                    string player = _sim.State.PlayerSideId;
                    // ((Package 3)Timed in the "Map perf" lines: the line's shapes and its glow's mesh, at most every 0.5 s.)
                    long globePerf = MapPerf.Start();
                    GlobeFront.Set(_lines, attacks, fronts.Sides.Select(s => s == player ? OurLine : EnemyLine).ToArray());
                    MapPerf.Add("tick globe front", globePerf);
                }
            }
            // (The units' divisions and fog: again when the hour, the line, the divisions or the fog change; or the
            // recce does, as the fog shade (FogLayer) takes it, so a flight that clears land shows its plates at once, paused too.)
            List<(GeoPoint At, double Nm)> recce = _sim.State.Definition.fogOfWar ? _sim.Detection.RecceOf(_sim.State.PlayerSideId) : new List<(GeoPoint, double)>();
            // (The recce as a number, to the same tenth of a degree and whole nm: a formatted string at every tick before.)
            long signature = _sim.GuestCounters == null ? recce.Count : _sim.GuestCounterRevision;
            unchecked
            {
                foreach (var (p, nm) in recce)
                    signature = ((signature * 31 + (long)Math.Round(p.Lat * 10, MidpointRounding.AwayFromZero)) * 31
                                 + (long)Math.Round(p.Lon * 10, MidpointRounding.AwayFromZero)) * 31 + (int)nm;
            }
            var key = (_sim.State.Fronts.SteppedThrough, _ownerVersion, _sim.State.Fronts.Divisions.Count, _sim.State.Definition.fogOfWar, _sim.State.Now.Hour, signature);
            if (refreshPlates || !_unitsKeyed || key != _unitsKey)
            {
                bool first = !_unitsKeyed;
                (_unitsKey, _unitsKeyed) = (key, true);
                _units = _sim.GuestCounters ?? FrontCounters.Visible(_sim.State, fronts, _sim.State.PlayerSideId, recce);
                long shown = FrontCounters.Signature(_units);
                // (The plates' tree and the brackets (FrontCorps.Groups, Armies, Brackets, TipView) read the
                // units (the signature), the line (which front a cell is on), the land war's hour (attachments, pockets, figures, names found:
                // FrontCorps.Step) and the clock (CUT OFF n h): made again only when one of those moved, never on a recce-only re-key. (Own
                // state, the map is a view: the map names nothing, the land war's hour does.)
                var corpsKey = (_sim.State.Fronts.SteppedThrough, _ownerVersion, _sim.State.Fronts.Divisions.Count, _sim.State.Definition.fogOfWar,
                                _sim.State.Now.Hour, shown);
                if (refreshPlates || first || corpsKey != _corpsKey)
                {
                    _corpsKey = corpsKey;
                    _groups = null;
                    _tips.Clear();
                    _stackTips.Clear();
                    _rebracket = true;
                    // ((Land unit plates) The tree, here in the tick, once an hour or a unit change; laid out at the next frame.)
                    BuildTree();
                }
                _attackCounterRevision = counterRevision;
                _attackRevision = attackRevision;
            }
        }

        private static bool SameAttacks(Dictionary<long, byte> a, Dictionary<long, byte> b)
        {
            if (a == null || b == null || a.Count != b.Count)
                return false;
            foreach (var entry in a)
                if (!b.TryGetValue(entry.Key, out byte v) || v != entry.Value)
                    return false;
            return true;
        }

        // ((Rework I1c) The card open on one of our corps (null: none): its plates ringed, its cells of front ticked; made again only when its
        // cells change: the card's list itself compared, made anew only when its figures are worked out again.)
        internal void Select(string corps, string front, IReadOnlyList<int> cells)
        {
            if (_ticks == null)
                return;
            if (_selected != (corps, front))
            {
                _selected = (corps, front);
                // ((Part 2) The selected corps' outline and tab.)
                _rebracket = true;
                foreach (PlatePanel panel in _panels.Values)
                    for (int i = 0; i < panel.Used; i++)
                        panel.Plates[i].Selected = Selected(panel.Plates[i].Tag as PlateNode);
            }
            if (corps == null)
                cells = null;
            if (ReferenceEquals(cells, _tickCells))
                return;
            _tickCells = cells;
            int n = cells?.Count ?? 0;
            while (_tickPool.Count < n)
            {
                var tick = new Rectangle
                {
                    Width = 3, Height = 10, Fill = White, Stroke = Halo, StrokeThickness = 0.6f,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                _tickPool.Add(tick);
                _ticks.Children.Add(tick);
            }
            for (int i = 0; i < _tickPool.Count; i++)
            {
                bool shown = i < n;
                _tickPool[i].Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                if (shown)
                    MapPanel.SetLocation(_tickPool[i], GameGeo.Location(_sim.Fronts.Map.Cells[cells[i]].Centre));
            }
        }

        // --- Every frame: the settled zoom, the pan's cull and settle ----------------------------------------------------------------------

        public void Frame()
        {
            MapBase map = Map;
            if (_root == null || map == null || Hidden)
                return;
            _rail?.Fade(map);
            Matrix view = map.ViewTransform.MapToViewMatrix;
            // ((Land unit plates: settled zoom only for the land layer) Everything of the land layer follows the
            // settled zoom step (GlobeLines.FadePpd: the zoom once it has stood still, in quarter steps), never the zoom mid-animation: no fade,
            // relayout or jump during a zoom, all of it once just after the zoom ends. Before, the counters re-laid at each half-step the zoom
            // animation crossed and only the corps outlines waited.)
            // (The view's Scale, heading-free, as FadePpd's own settled zoom: with GlobeLines.ZoomFades off it is used as
            // it is, and M11 would carry the heading's cosine.)
            double settled = GlobeLines.FadePpd(map, map.ViewTransform.Scale * MetresPerDegree);
            GlobeFront.Zoom(settled);
            // ((Land unit plates, part 2; only when selected or hovered) The outlines whole whenever drawn: only the
            // selected and the hovered corps have one (Outlines), never the old ladder's at a zoom band.)
            GlobeFront.BracketFade(MapPerf.HideBrackets ? 0 : 1);
            Want wantedBefore = _replate;
            if (settled != _ppd)
            {
                _ppd = settled;
                Fades(settled);
                int level = FrontCounters.ZoomLevel(settled);
                if (level != _zoomLevel)
                {
                    _zoomLevel = level;
                    _rebracket = true;
                }
                _replate = Want.View;
                // (The plate size by the settled zoom; on a change the tree's boxes measured again (cheap), once.)
                bool small = settled < SmallPlatesBelowPpd;
                // ((1.0.1 package 5, item 11) The size the divisions at sea ride in too: ConvoyLayer's plates.)
                SmallPlatesNow = small;
                if (small != _small)
                {
                    _small = small;
                    if (_tree != null)
                        PlateClusters.Remeasure(_tree, node => BoxOf(node, FrontCorps.PlateName(node)));
                }
            }
            // ((Land unit plates) PlatesOverBases: the plates' panels moved over the bases' layer, attached after ours (once, at the first frame).)
            if (PlatesOverBases && !_platesMoved)
            {
                _platesMoved = true;
                MapViewModel vm = Singleton<CampaignViewModel>.Instance.Map.Map;
                _root.Children.Remove(_platesRoot);
                CampaignMapViewModel campaignMap = vm.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
                vm.ForegroundElements.Insert(campaignMap != null ? vm.ForegroundElements.IndexOf(campaignMap) : vm.ForegroundElements.Count, _platesRoot);
            }
            bool platesHidden = MapPerf.HideCounters || MapPerf.HideCorps;
            if (platesHidden != _platesHidden)
            {
                _platesHidden = platesHidden;
                _platesRoot.Visibility = platesHidden ? Visibility.Collapsed : Visibility.Visible;
                if (!platesHidden)
                    _replate = Want.View;
                // ((Part 2)Hidden: the places drawn forgotten, so the first layout shown again never slides from old places.)
                else
                    _drawnBefore.Clear();
            }
            // ((Land unit plates) A pan: the panels culled as the view moves (a test a panel, only when the centre or the matrix changed); once
            // it has stood still PanSettleSeconds ReplacePx or more from the last layout, laid out again for the new squeeze towards the limb.)
            MapControl.Location centre = map.MapProjection.Center;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (centre.Latitude != _seenLat || centre.Longitude != _seenLon || view != _seenMatrix)
            {
                (_seenLat, _seenLon, _seenMatrix, _panSince, _panPending) = (centre.Latitude, centre.Longitude, view, now, true);
                if (!platesHidden)
                    Cull(map, false);
            }
            // (Looked at once a pan, when it has settled: nothing while the map stands still.)
            else if (_panPending && now - _panSince >= PanSettleSeconds)
            {
                _panPending = false;
                if (RelayoutAfterPan && !double.IsNaN(_laidLat)
                    && GlobeFraming.Distance(_laidLat, _laidLon, centre.Latitude, centre.Longitude) * map.ViewTransform.Scale * GlobeFraming.EarthRadiusM > ReplacePx)
                    _replate = Want.View;
            }
            // ((Part 2) The merged-away ghosts collapsed once their fade is done: a compare while any shows.)
            if (_ghostsUsed > 0 && now >= _ghostsUntil)
                HideGhosts();
            // (The slide self-check, once while armed: a compare otherwise.)
            if (_checkPlate != null && now - _checkSince >= SlideCheckAt)
                SlideCheck(now);
            // (A new tree's layout waits while a pan or a zoom is still under way: laid out once the view has settled,
            // not on the moving view's centre or a zoom half way to its step. (The view's Scale, heading-free as the settled zoom
            // is: M11 carries the heading's cosine and would hold the layout back for good on a turned map.))
            // ((Part 2)Every layout waits while the pan timer runs (a zoom's settle too): laid out once the view stands still.)
            // ((Part 2)But not for ever: while the map follows a group the view never stands still, and the plates would show
            // the land war of when the follow began. A layout held LayoutHeldMostSeconds is run on the moving view, without slides (Slides).)
            // ((Part 2) A view change newly wanted this frame (a zoom's settle, the plates shown again, a settled pan)
            // waits from now, not from an hour that was pending before it: its slide is not dropped by the ceiling. And a layout the ceiling
            // ran on a moving view (a zoom half way to its step) is made again, as a view change, once the view stands still.)
            bool moving = _panPending || Math.Abs(map.ViewTransform.Scale * MetresPerDegree / settled - 1) > 0.1;
            if (_replate == Want.None || _replate == Want.View && wantedBefore != Want.View)
                _wantSince = now;
            bool overdue = now - _wantSince >= LayoutHeldMostSeconds;
            if (_replate != Want.None && _tree != null && !platesHidden && (overdue || !_panPending && !(_replate == Want.Hour && moving)))
            {
                long perf = MapPerf.Start();
                Replate(map, _replate);
                _laidMoving = moving;
                MapPerf.Add("front plates laid out", perf);
            }
            else if (_laidMoving && !moving && _replate == Want.None)
            {
                _laidMoving = false;
                _replate = Want.View;
            }
            // ((Land unit plates, part 2) The hovered corps' outline after the mouse has rested HoverOutlineSeconds on a plate: sweeping the
            // mouse over the map draws nothing. A compare while one is pending, nothing else.)
            if (_outlinePending && now - _outlineSince >= HoverOutlineSeconds)
            {
                _outlinePending = false;
                if (!ReferenceEquals(_outlineWanted, _outlineHovered))
                {
                    _outlineHovered = _outlineWanted;
                    _rebracket = true;
                }
            }
            if (_rebracket && !MapPerf.HideBrackets)
            {
                _rebracket = false;
                long perf = MapPerf.Start();
                FillBrackets(Outlines());
                Timed("the corps outlines drawn (a hull built on its first show a tree)", perf);
            }
            if (_hoverAt != null && UnityEngine.Time.realtimeSinceStartup >= _hoverRefresh)
                ShowHover(map);
        }

        // ((Land unit plates, part 2; only when selected or hovered) The outlines drawn: the selected corps' (its parts
        // on the card's front) and the hovered one's, each built once per tree and zoom half-step (FrontCorps.Brackets of one corps, cached);
        // ours and the enemy's identified ones only (Brackets' own rule).)
        private List<CorpsBracket> Outlines()
        {
            var brackets = new List<CorpsBracket>();
            var wanted = new List<CorpsCounter>();
            if (_selected.Corps != null)
                foreach (CorpsCounter g in Groups())
                    if (g.Ours && g.FrontId == _selected.Front && g.Corps.Any(k => k.id == _selected.Corps))
                        wanted.Add(g);
            if (_outlineHovered != null && !wanted.Contains(_outlineHovered))
                wanted.Add(_outlineHovered);
            double step = FrontCounters.PpdOf(_zoomLevel);
            if (_outlineStep != _zoomLevel)
            {
                _outlineStep = _zoomLevel;
                _outlineCache.Clear();
            }
            foreach (CorpsCounter c in wanted)
            {
                if (c.Key == null)
                    continue;
                if (!_outlineCache.TryGetValue(c.Key, out CorpsBracket b))
                    _outlineCache[c.Key] = b = _sim.Corps.Brackets(new List<CorpsCounter> { c }, step).FirstOrDefault();
                if (b != null)
                    brackets.Add(b);
            }
            return brackets;
        }

        // (A plate or a tab entered (its corps part, or null: an army's, a front's, none), or left (null): the outline follows once the mouse has
        // rested.)
        private void HoverOutline(CorpsCounter corps)
        {
            if (ReferenceEquals(corps, _outlineWanted) && (_outlinePending || ReferenceEquals(corps, _outlineHovered)))
                return;
            (_outlineWanted, _outlineSince, _outlinePending) = (corps, UnityEngine.Time.realtimeSinceStartup, true);
        }

        // The fades in their steps (FrontCounters): set only when a step changes.
        private void Fades(double ppd)
        {
            double dots = FrontCounters.CityDotOpacity(ppd);
            double capitalDots = FrontCounters.CityDotOpacity(ppd, KeyCityDefinition.Capital);
            double names = FrontCounters.CityNameOpacity(ppd), capitals = FrontCounters.CityNameOpacity(ppd, KeyCityDefinition.Capital);
            if (capitalDots != _capitalDotFade)
            {
                _capitalDotFade = capitalDots;
                _capitalDots.Opacity = (float)capitalDots;
            }
            if (dots != _dotFade)
            {
                _dotFade = dots;
                _dots.Opacity = (float)dots;
            }
            if (names != _nameFade)
            {
                _nameFade = names;
                _names.Opacity = (float)names;
            }
            if (capitals != _capitalFade)
            {
                _capitalFade = capitals;
                _capitalNames.Opacity = (float)capitals;
            }
            ShowFades();
        }

        // (Each part collapsed while faded to nothing, the city dots too: out of the layout, nothing to arrange.)
        private void ShowFades()
        {
            Show(_brackets, !MapPerf.HideBrackets);
            Show(_dots, !MapPerf.HideCities && _dotFade > 0);
            Show(_capitalDots, !MapPerf.HideCities && _capitalDotFade > 0);
            Show(_names, !MapPerf.HideCities && _nameFade > 0);
            Show(_capitalNames, !MapPerf.HideCities && _capitalFade > 0);
        }

        private static void Show(UIElement element, bool shown)
        {
            Visibility wanted = shown ? Visibility.Visible : Visibility.Collapsed;
            if (element != null && element.Visibility != wanted)
                element.Visibility = wanted;
        }

        // --- (Land unit plates) The tree, the cut, the panels ----------------------------------------------------------------------------

        // (Refresh, an hour or a unit change) The plates' tree from the units as the fog shows them (FrontCorps.PlateTree: corps parts from
        // Groups, armies from Armies, a side's front their Combine), a named army or front plate's box wider and taller, its name under it.
        private void BuildTree()
        {
            long perf = MapPerf.Start();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _tree = _sim.Corps.PlateTree(_units, Groups(), _sim.State.PlayerSideId, BoxOf, out _corpsOf);
            if (_replate == Want.None)
                _replate = Want.Hour;
            _treeChanged = true;
            // ((Part 2) The outlines built again for the new tree; the hovered corps followed by its key.)
            _outlineCache.Clear();
            if (_outlineHovered != null)
                _outlineHovered = Groups().FirstOrDefault(g => g.Key == _outlineHovered.Key);
            if (_outlineWanted != null)
                _outlineWanted = Groups().FirstOrDefault(g => g.Key == _outlineWanted.Key);
            MapPerf.Add("tick front plates' tree", perf);
            if (_treeLogs++ < 3)
                Plugin.Log.LogInfo($"Front plates: tree of {_tree.Sum(r => r.Leaves.Count)} divisions in {_tree.Sum(r => Count(r, PlateNode.Stack))} stacks, {_tree.Sum(r => Count(r, PlateNode.Corps))} corps parts, "
                                   + $"{_tree.Sum(r => Count(r, PlateNode.Army))} armies, {_tree.Count} sides' fronts, made in {clock.Elapsed.TotalMilliseconds:0.0} ms.");
        }

        // ((Divisions and brigades show earlier, smaller if need be so they do not
        // overlap) A node's layout box at the plate size in use (PlateSizes: COMPACT, or SMALL under SmallPlatesBelowPpd at the settled zoom):
        // ours with the count box only for two formations or more or cut off (a lone division or brigade is narrower), the enemy's diamond and
        // band; a name's line apart (drawn only where clear).)
        private (double W, double H) BoxOf(PlateNode node, string name)
        {
            bool cut = node.Ours && node.Leaves.Count > 0 && node.Leaves.All(l => l.Tag is CounterUnit u && _sim.State.Fronts.Corps.CutOffSince.ContainsKey(u.Division.Id));
            PlateSizes.Apply(node, node.Ours, _small, node.Leaves.Count >= 2, cut, name);
            return (node.WidthPx, node.HeightPx);
        }

        // (Under this many px a degree at the settled zoom the plates are SMALL, from it COMPACT; the size changes only
        // with a settled zoom step, and the tree's boxes are measured again for it (PlateClusters.Remeasure), never mid-zoom. Open point 17.)
        internal const double SmallPlatesBelowPpd = 50;
        private bool _small;

        // ((1.0.1 package 5, item 11) The plate size at the last settled zoom, for the divisions at sea (UI/Map/ConvoyLayer); until the fronts'
        // layer has seen a settled zoom, false (COMPACT), as its own plates.)
        internal static bool SmallPlatesNow { get; private set; }

        private static int Count(PlateNode n, int level) => (n.Level == level ? 1 : 0) + n.Children.Sum(c => Count(c, level));

        private static string NameOf(PlateNode node) => FrontCorps.PlateName(node);

        // (Frame) The cut and the layout for the view now (PlateClusters.Cut): `want` Hour, a new tree at the zoom step and about the centre of
        // the last layout (the hour's hysteresis and once-a-day limit hold); View, the plain cut. Then each plate into its front and side's
        // panel, placed by Latitude and Longitude, the panels' unused plates trimmed, the cull and limb fade at once.
        private void Replate(MapBase map, Want want)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _replate = Want.None;
            MapControl.Location centre = map.MapProjection.Center;
            double pxPerRadian = map.ViewTransform.Scale * GlobeFraming.EarthRadiusM;
            if (!(pxPerRadian > 0))
                return;
            bool sameStep = want == Want.Hour && _laidPpd == _ppd && !double.IsNaN(_laidLat)
                            && GlobeFraming.Distance(_laidLat, _laidLon, centre.Latitude, centre.Longitude) * pxPerRadian <= ReplacePx;
            List<PlacedPlate> placed = _clusters.Cut(_tree, centre.Latitude, centre.Longitude, pxPerRadian, Blocks(_ppd), _sim.State.Now, sameStep);
            (_laidPpd, _laidLat, _laidLon) = (_ppd, centre.Latitude, centre.Longitude);
            foreach (PlatePanel panel in _panels.Values)
                (panel.Used, panel.Radius) = (0, 0);
            // ((Part 2) Where each plate comes from (the slide and fade, Slides), and what was drawn before for the ghosts of merged plates.)
            var view = new GlobeFraming.Centre(centre.Latitude, centre.Longitude);
            Dictionary<PlacedPlate, (double Lat, double Lon, bool FadeIn)> from = Slides(placed, view, pxPerRadian, map, want, out List<(PlateLook Look, double Lat, double Lon, double ToLat, double ToLon)> ghosts);
            // (The ghosts of an earlier layout still fading are gone before a new tree's plates are placed.)
            if (_treeChanged && ghosts == null && _ghostsUsed > 0)
                HideGhosts();
            var drawn = new Dictionary<string, (double Lat, double Lon, PlateLook Look)>(StringComparer.Ordinal);
            int notDrawn = 0, slid = 0, faded = 0;
            // (A plate counts as used only once filled and placed; whatever throws, the unused ones are collapsed and the
            // panels culled (finally): never an old plate left beside a new one, a division in two plates.)
            try
            {
                foreach (PlacedPlate p in placed)
                {
                    PlateNode node = p.Node;
                    PlatePanel panel = PanelOf(node.FrontId ?? "", node.Ours);
                    if (panel.Used == 0)
                        (panel.Lat, panel.Lon) = (node.Root.Lat, node.Root.Lon);
                    LandPlate plate;
                    if (panel.Used < panel.Plates.Count)
                        plate = panel.Plates[panel.Used];
                    else
                    {
                        plate = MakePlate();
                        panel.Plates.Add(plate);
                        panel.Panel.Children.Add(plate.Root);
                    }
                    // (One bad node skips its own plate (logged a few times), never the plates after it.)
                    try
                    {
                        PlateLook look = Fill(plate, node, p.NameShown);
                        plate.Root.SetValue(MapPanel.LatitudeProperty, p.Lat);
                        plate.Root.SetValue(MapPanel.LongitudeProperty, GeoPoint.Lon180(p.Lon));
                        drawn[node.Key] = (p.Lat, p.Lon, look);
                        // ((Part 2) Slid from where it was (or its parent was, split out of it) to its place, faded in when new; else still.)
                        if (from != null && from.TryGetValue(p, out var start))
                        {
                            Px(view, pxPerRadian, start.Lat, start.Lon, out double ox, out double oy);
                            Px(view, pxPerRadian, p.Lat, p.Lon, out double nx, out double ny);
                            // (A slide that throws or does not play leaves the plate still and whole (it fails
                            // visible), said once.)
                            if (TrySlide(plate, ox - nx, oy - ny, 0, 0, start.FadeIn ? 0 : 1, 1, hold: false))
                            {
                                if (start.FadeIn)
                                    faded++;
                                else
                                    slid++;
                                ArmSlideCheck(plate);
                            }
                        }
                        else
                            plate.Still();
                    }
                    catch (Exception e)
                    {
                        notDrawn++;
                        if (_fillFailures++ < 3)
                            // ((Part 2)Never an enemy node's key in the log: a blind part's hash could be traced back.)
                            Plugin.Log.LogWarning($"Front plate {(node.Ours ? node.Key : $"(enemy plate, level {node.Level})")} not drawn: {e.GetBaseException().Message}");
                        continue;
                    }
                    panel.Used++;
                    panel.Radius = Math.Max(panel.Radius, GlobeFraming.Distance(panel.Lat, panel.Lon, p.Lat, p.Lon));
                }
            }
            finally
            {
                foreach (PlatePanel panel in _panels.Values)
                {
                    panel.Radius += PlateReachPx / pxPerRadian;
                    // (Unused plates: at most SparePlates kept, collapsed; the rest out of the panel.)
                    // ((Part 2)A plate going away under the resting cursor takes its hover outline with it.)
                    for (int i = panel.Used; i < panel.Plates.Count; i++)
                        if (panel.Plates[i].Root.IsMouseOver)
                            HoverOutline(null);
                    while (panel.Plates.Count > panel.Used + SparePlates)
                    {
                        LandPlate gone = panel.Plates[panel.Plates.Count - 1];
                        panel.Plates.RemoveAt(panel.Plates.Count - 1);
                        panel.Panel.Children.Remove(gone.Root);
                    }
                    for (int i = panel.Used; i < panel.Plates.Count; i++)
                    {
                        if (panel.Plates[i].Root.Visibility != Visibility.Collapsed)
                            panel.Plates[i].Root.Visibility = Visibility.Collapsed;
                        panel.Plates[i].Tag = null;
                    }
                }
                Cull(map, true);
                // (The new tree counts as laid only once its places are kept: cleared here, after them.)
                (_drawnBefore, _treeChanged) = (drawn, false);
            }
            if (ghosts != null)
                Ghosts(ghosts, view, pxPerRadian);
            if ((slid > 0 || faded > 0 || ghosts?.Count > 0) && _slideLogs++ < 5)
                Plugin.Log.LogInfo($"Front plates: {slid} slid, {faded} faded in, {ghosts?.Count ?? 0} merged away (faded out), in {SlideSeconds:0.##} s by Noesis.");
            double ms = clock.Elapsed.TotalMilliseconds;
            if (_plateLogs < 6 || ms > 8 && _plateLogs < 30)
            {
                _plateLogs++;
                int Of(int level) => placed.Count(p => p.Node.Level == level);
                Plugin.Log.LogInfo($"Front plates ({(sameStep ? "the hour" : want == Want.Hour ? "the hour, new view" : "a zoom step or a pan")}): {placed.Count} at "
                                   + $"{pxPerRadian * Math.PI / 180:0.0} px a degree (settled step {_ppd:0.0}) in {_panels.Values.Count(p => p.Used > 0)} panels: {Of(PlateNode.Front)} fronts, "
                                   + $"{Of(PlateNode.Army)} armies, {Of(PlateNode.Corps)} corps, {Of(PlateNode.Stack)} stacks; {placed.Count(p => p.Overlaps)} overlapping, "
                                   + $"{placed.Count(p => !p.Laid)} behind the horizon, {_clusters.Collapses} merged up by the layout; changes at a standing zoom {_clusters.Changes}, "
                                   + $"held to once a day {_clusters.Held}; {_panels.Values.Count(p => p.Shown)} panels shown; {notDrawn} not drawn; in {ms:0.0} ms; the globe's heading "
                                   + $"{Math.Atan2(map.ViewTransform.MapToViewMatrix.M12, map.ViewTransform.MapToViewMatrix.M11) * 180 / Math.PI:0.#}° (laid out as if 0: open point 10).");
            }
        }

        // ((Land unit plates, part 2; a quick slide and fade, about 0.2 s) Where each plate of a new layout comes from:
        // one drawn before at another place slides from there; one split out of a plate drawn before slides out of its parent's old place and
        // fades in; one merged from plates drawn before fades in at its place while those (ghosts: Ghosts) slide into it and fade out; a new one
        // fades in. None while a pan is under way, none for a plate out of the view, none at all past MostSlides (all placed at once). Null:
        // nothing to animate. Laid out once per change; the animations are Noesis', nothing of ours ticks.
        // ((Part 2)On an hour (`want` Hour) the enemy's plates never slide, fade or leave ghosts: a slide from one
        // hour's place to the next would show his movement and which plate is the same formation (the fog); placed still. On a zoom step both
        // places were on screen already. A move shorter than SlideLeastPx is no slide; one longer than SlideMostPx, or from a place behind the
        // horizon, fades in in place instead.)
        private const double SlideLeastPx = 2, SlideMostPx = 3 * PlateClusters.PitchX;

        private Dictionary<PlacedPlate, (double Lat, double Lon, bool FadeIn)> Slides(List<PlacedPlate> placed, GlobeFraming.Centre view, double scale, MapBase map, Want want,
                                                                                     out List<(PlateLook Look, double Lat, double Lon, double ToLat, double ToLon)> ghosts)
        {
            ghosts = null;
            Dictionary<string, (double Lat, double Lon, PlateLook Look)> before = _drawnBefore;
            if (!PlateSlide || before.Count == 0 || _panPending)
                return null;
            // ((Part 2)An hour's change is one whatever its layout is run as: a new tree since the last layout counts as the hour.)
            bool hour = want == Want.Hour || _treeChanged;
            double w = map.RenderSize.Width, h = map.RenderSize.Height;
            bool InView(double lat, double lon) => Px(view, scale, lat, lon, out double x, out double y) && Math.Abs(x) <= w / 2 + PlateReachPx && Math.Abs(y) <= h / 2 + PlateReachPx;
            var from = new Dictionary<PlacedPlate, (double, double, bool)>();
            var gone = new List<(PlateLook, double, double, double, double)>();
            var now = new HashSet<string>(placed.Select(p => p.Node.Key), StringComparer.Ordinal);
            foreach (PlacedPlate p in placed)
            {
                if (!p.Laid || !InView(p.Lat, p.Lon) || hour && !p.Node.Ours)
                    continue;
                string key = p.Node.Key;
                Px(view, scale, p.Lat, p.Lon, out double nx, out double ny);
                if (before.TryGetValue(key, out var was))
                {
                    if (!Px(view, scale, was.Lat, was.Lon, out double ox, out double oy))
                        from[p] = (p.Lat, p.Lon, true);
                    else
                    {
                        double moved = Math.Sqrt((ox - nx) * (ox - nx) + (oy - ny) * (oy - ny));
                        if (moved > SlideMostPx)
                            from[p] = (p.Lat, p.Lon, true);
                        else if (moved >= SlideLeastPx)
                            from[p] = (was.Lat, was.Lon, false);
                    }
                    continue;
                }
                PlateNode up = p.Node.Parent;
                while (up != null && !before.ContainsKey(up.Key))
                    up = up.Parent;
                if (up != null)
                {
                    var parent = before[up.Key];
                    from[p] = Px(view, scale, parent.Lat, parent.Lon, out _, out _) ? (parent.Lat, parent.Lon, true) : (p.Lat, p.Lon, true);
                    continue;
                }
                string prefix = key + "|";
                foreach (var entry in before)
                    if (entry.Key.StartsWith(prefix, StringComparison.Ordinal) && !now.Contains(entry.Key) && InView(entry.Value.Lat, entry.Value.Lon))
                        gone.Add((entry.Value.Look, entry.Value.Lat, entry.Value.Lon, p.Lat, p.Lon));
                from[p] = (p.Lat, p.Lon, true);
            }
            // ((One busy relayout cancelled every slide: a zoom-out merge with 50 to 60 plates in view and
            // their merged-away children passed the cap, and nothing animated) The live plates alone are capped; the ghosts
            // are trimmed to the pool's size, never the whole change dropped for them.)
            if (from.Count > MostSlides)
            {
                if (_slideLogs++ < 5)
                    Plugin.Log.LogInfo($"Front plates: {from.Count} plates would slide or fade (over {MostSlides}): placed at once.");
                return null;
            }
            if (gone.Count > SpareGhosts)
                gone.RemoveRange(SpareGhosts, gone.Count - SpareGhosts);
            ghosts = gone;
            return from;
        }

        // ((The first build animated nothing) A plate's slide begun (LandPlate.Slide: an explicit storyboard); one that
        // throws or does not play right after its Begin leaves the plate still and whole, said once in the log.)
        private bool TrySlide(LandPlate plate, double fromX, double fromY, double toX, double toY, double fromOpacity, double toOpacity, bool hold)
        {
            string why;
            try
            {
                if (plate.Slide(fromX, fromY, toX, toY, fromOpacity, toOpacity, SlideSeconds, hold))
                    return true;
                why = "its storyboard does not play after Begin";
            }
            catch (Exception e)
            {
                why = e.GetBaseException().Message;
            }
            try
            {
                plate.Still();
            }
            catch (Exception)
            {
                // (Nothing more to undo: the base values were never changed.)
            }
            if (!_slideFailLogged)
            {
                _slideFailLogged = true;
                Plugin.Log.LogWarning($"Front plates: a slide not started ({why}); such plates are placed still and whole.");
            }
            return false;
        }

        private bool _slideFailLogged;

        // ((The self-check) For the first SlideChecks layouts that animate, one animated plate looked at once while
        // its 0.2 s runs (Frame: one compare while armed, then disarmed), its opacity, shift and storyboard logged: the log proves the values
        // move, or says they are read back as the base values.)
        private const int SlideChecks = 3;
        private const float SlideCheckAt = 0.08f;
        private LandPlate _checkPlate;
        private float _checkSince;
        private int _checksDone;

        private void ArmSlideCheck(LandPlate plate)
        {
            if (_checkPlate != null || _checksDone >= SlideChecks)
                return;
            (_checkPlate, _checkSince) = (plate, UnityEngine.Time.realtimeSinceStartup);
        }

        private void SlideCheck(float now)
        {
            LandPlate plate = _checkPlate;
            _checkPlate = null;
            _checksDone++;
            try
            {
                var (opacity, x, y, playing) = plate.Probe();
                Plugin.Log.LogInfo($"Front plates: slide check: opacity {opacity:0.00}, shift ({x:0.0}, {y:0.0}) at {1000 * (now - _checkSince):0} ms of {1000 * SlideSeconds:0}, "
                                   + $"storyboard playing {playing} (values as Noesis reads them back; 1.00 and (0, 0) mid-slide mean the base values are read, not the animated ones).");
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"Front plates: slide check failed ({e.GetBaseException().Message}).");
            }
        }

        // A place's screen pixels from the view's centre (x right, y down) at `scale` px a radian; false behind the horizon.
        private static bool Px(in GlobeFraming.Centre c, double scale, double lat, double lon, out double x, out double y)
        {
            bool near = GlobeFraming.Project(c, lat, lon, out x, out y);
            (x, y) = (x * scale, -y * scale);
            return near;
        }

        // ((Part 2) The plates merged away: each a ghost (a plate of the ghosts' own panel, never hit) at its old place showing its old look,
        // sliding into the plate it merged into and fading out; all collapsed together once done (Frame: a compare until then).)
        private void Ghosts(List<(PlateLook Look, double Lat, double Lon, double ToLat, double ToLon)> ghosts, GlobeFraming.Centre view, double scale)
        {
            if (_ghosts == null)
                return;
            HideGhosts();
            foreach (var (look, lat, lon, toLat, toLon) in ghosts)
            {
                LandPlate ghost;
                if (_ghostsUsed < _ghostPool.Count)
                    ghost = _ghostPool[_ghostsUsed];
                else
                {
                    ghost = new LandPlate();
                    ghost.Root.IsHitTestVisible = false;
                    _ghostPool.Add(ghost);
                    _ghosts.Children.Add(ghost.Root);
                }
                _ghostsUsed++;
                PlateLook shown = look;
                shown.Selected = false;
                ghost.Show(shown);
                ghost.Root.Visibility = Visibility.Visible;
                ghost.Root.SetValue(MapPanel.LatitudeProperty, lat);
                ghost.Root.SetValue(MapPanel.LongitudeProperty, GeoPoint.Lon180(lon));
                Px(view, scale, lat, lon, out double ox, out double oy);
                Px(view, scale, toLat, toLon, out double nx, out double ny);
                // (A ghost whose fade does not play is simply not shown.)
                if (!TrySlide(ghost, 0, 0, nx - ox, ny - oy, 1, 0, hold: true))
                    ghost.Root.Visibility = Visibility.Collapsed;
            }
            if (_ghostsUsed > 0)
            {
                _ghosts.Visibility = Visibility.Visible;
                _ghostsUntil = UnityEngine.Time.realtimeSinceStartup + (float)SlideSeconds + 0.05f;
            }
        }

        // The ghosts collapsed, their panel too (nothing of theirs arranged on a pan), the pool kept small.
        private void HideGhosts()
        {
            for (int i = 0; i < _ghostsUsed; i++)
            {
                _ghostPool[i].Still();
                _ghostPool[i].Root.Visibility = Visibility.Collapsed;
            }
            _ghostsUsed = 0;
            while (_ghostPool.Count > SpareGhosts)
            {
                _ghosts.Children.Remove(_ghostPool[_ghostPool.Count - 1].Root);
                _ghostPool.RemoveAt(_ghostPool.Count - 1);
            }
            if (_ghosts.Visibility != Visibility.Collapsed)
                _ghosts.Visibility = Visibility.Collapsed;
        }

        // A front and side's panel, made (and timed in MapPerf's "land plates' arrange") the first time it is wanted.
        private PlatePanel PanelOf(string front, bool ours)
        {
            if (!_panels.TryGetValue((front, ours), out PlatePanel panel))
            {
                panel = new PlatePanel { Panel = MapBinding.Bind(new MapPanel { Visibility = Visibility.Collapsed }) };
                _panels[(front, ours)] = panel;
                // (A fixed order where the sides meet: every enemy panel under every one of ours (the enemy's put
                // first, ours after), so at a contact line our plates are drawn over his, in every campaign and view. ((Part 2)
                // The ghosts' panel first of all, under every live plate: the enemy's inserted after it.)
                if (ours)
                    _platesRoot.Children.Add(panel.Panel);
                else
                    _platesRoot.Children.Insert(_ghosts != null ? 1 : 0, panel.Panel);
                MapPerf.PlatePanels.Add(panel.Panel);
            }
            return panel;
        }

        // The base icons and key-city dots to keep clear at `ppd` (PlateBlocks; with BlocksWhenShown only those drawn at it): place and box, px.
        private List<(double Lat, double Lon, double W, double H)> Blocks(double ppd)
        {
            var blocks = new List<(double, double, double, double)>();
            if (!PlateBlocks)
                return blocks;
            foreach (var (lat, lon, w, h, naval) in _baseBoxes)
                if (!BlocksWhenShown || BaseMarkerFade.Opacity(ppd, naval) > 0)
                    blocks.Add((lat, lon, w, h));
            if (!MapPerf.HideCities)
                foreach (City city in _cities)
                    if (!BlocksWhenShown || FrontCounters.CityDotOpacity(ppd, city.Tier) > 0)
                        blocks.Add((city.At.Lat, city.At.Lon, city.Dot.Width + 2, city.Dot.Height + 2));
            // (And each key city's name while it is drawn: its box right of the dot (MakeCities: the label's left edge
            // half the dot and 3 px east of the place), as measured by the game once shown, else by its letters. The box's middle as a place:
            // east of the city by its pixels at this zoom (a degree of longitude ppd x cos latitude wide, north up as the layout takes it).)
            if (NameBlocks && !MapPerf.HideCities && ppd > 0)
                foreach (City city in _cities)
                    if (!BlocksWhenShown || FrontCounters.CityNameOpacity(ppd, city.Tier) > 0)
                    {
                        double width = city.Label.ActualWidth > 0 ? city.Label.ActualWidth : city.Name.Length * 0.72 * city.Label.FontSize;
                        double height = city.Label.ActualHeight > 0 ? city.Label.ActualHeight : city.Label.FontSize + 3;
                        double east = (city.Dot.Width / 2 + 3 + width / 2) / (ppd * Math.Max(0.05, Math.Cos(city.At.Lat * Math.PI / 180)));
                        blocks.Add((city.At.Lat, GeoPoint.Lon180(city.At.Lon + east), width + 2, height));
                    }
            return blocks;
        }

        // (Attach) Each base marker's icon box, as BaseLayer draws it (Build: a square of the base's kind, a port with its airfield two side by
        // side), a pixel round it.
        private void MakeBaseBoxes()
        {
            _baseBoxes.Clear();
            CampaignDefinition definition = _sim.State.Definition;
            foreach (BaseDefinition b in MapLabelSet.BaseMarkers(definition))
            {
                double size = b.kind == BaseKind.Port ? MapLabelSet.BaseMinor : MapLabelSet.BaseFull;
                int icons = b.kind != BaseKind.AirBase && definition.ColocatedAirfield(b) != null ? 2 : 1;
                _baseBoxes.Add((b.lat, b.lon, size * icons - (icons - 1) * 3 + 2, size + 2, b.kind == BaseKind.NavalBase));
            }
        }

        // ((Land unit plates) Each panel out of view or not at the map's centre and matrix now (only when one changed, or `force`): out of view
        // (GlobeFraming.OutOfView with its centre and reach) or past the limb (its centre's z under LimbGone) collapsed, half faded between
        // LimbGone and LimbFull. The work of ours on a pan frame: a test a front and side, as NameLayer's per name.)
        private void Cull(MapBase map, bool force)
        {
            MapControl.Location centre = map.MapProjection.Center;
            Matrix m = map.ViewTransform.MapToViewMatrix;
            if (!force && centre.Latitude == _cullLat && centre.Longitude == _cullLon && m == _cullMatrix)
                return;
            (_cullLat, _cullLon, _cullMatrix) = (centre.Latitude, centre.Longitude, m);
            double w = map.RenderSize.Width, h = map.RenderSize.Height;
            // (The black map of a globe that could not be made, or no size yet: every used panel shown, nothing of the sphere's.)
            bool sphere = map.MapProjection is MapControl.OrthographicProjection && w > 0 && h > 0;
            var c = new GlobeFraming.Centre(centre.Latitude, centre.Longitude);
            int changed = 0;
            foreach (PlatePanel panel in _panels.Values)
            {
                bool show = panel.Used > 0;
                float opacity = 1;
                if (show && sphere)
                {
                    if (CullOnPan && GlobeFraming.OutOfView(c, panel.Lat, panel.Lon, panel.Radius, m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY, w, h))
                        show = false;
                    else if (LimbFade)
                    {
                        double z = Math.Cos(GlobeFraming.Distance(c.Lat, c.Lon, panel.Lat, panel.Lon));
                        opacity = z >= LimbFull ? 1 : z >= LimbGone ? (float)LimbHalf : 0;
                        show = opacity > 0;
                    }
                }
                if (show && opacity != panel.Opacity)
                    panel.Panel.Opacity = panel.Opacity = opacity;
                if (show != panel.Shown)
                {
                    panel.Shown = show;
                    panel.Panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    changed++;
                }
            }
            if (changed > 0 && !force && _cullLogs++ < 5)
                Plugin.Log.LogInfo($"Front plates: a pan left {_panels.Values.Count(p => p.Shown)} of {_panels.Values.Count(p => p.Used > 0)} panels shown "
                                   + $"({_panels.Values.Where(p => p.Shown).Sum(p => p.Used)} plates arranged on a pan frame).");
        }

        // A plate made for a pool: its tooltip as the mouse enters, its click (ours).
        private LandPlate MakePlate()
        {
            var plate = new LandPlate();
            LandPlate self = plate;
            // ((Part 2) Hovered: its corps' outline once the mouse rests (a stack's or corps plate's own corps part; an army's or front's none).)
            ToolTipService.SetInitialShowDelay(plate.Root, TipDelayMs);
            plate.Root.MouseEnter += (sender, args) =>
            {
                // (Timed: the tooltip's making (a corps' on its first hover a tree) and the outline's request.)
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                PlateTip(self);
                HoverOutline(OutlineCorps(self.Tag as PlateNode));
                Timed("a plate's hover (its tooltip made, its outline asked)", start);
            };
            bool pressed = false, inTool = false;
            Point at = default;
            // (A press that leaves the plate is forgotten: a release over it later is no click.)
            plate.Root.MouseLeave += (sender, args) =>
            {
                pressed = false;
                HoverOutline(null);
            };
            plate.Root.MouseLeftButtonDown += (sender, args) =>
            {
                pressed = true;
                inTool = DrawingTools.InUse;
                at = Map != null ? args.GetPosition(Map) : default;
            };
            plate.Root.MouseLeftButtonUp += (sender, args) =>
            {
                // (As the convoys' dots: a map tool in use, on the press or now, takes the click. A drag that
                // pans the map, started on a plate, is no click: an army plate would zoom in.)
                bool tool = DrawingTools.InUse || pressed && inTool;
                bool was = pressed && !Dragged(at, args);
                pressed = false;
                if (!tool && was)
                    PlateClicked(self.Tag as PlateNode);
            };
            return plate;
        }

        // ((The mouse hover must not lag) A hover's cost logged for the first TimedLogs and whenever over
        // TimedSlowMs (at most TimedSlowLogs of those), and summed in MapPerf.)
        private const double TimedSlowMs = 2;
        private const int TimedLogs = 3, TimedSlowLogs = 10;
        private int _timedLogs, _timedSlowLogs;

        private void Timed(string what, long start)
        {
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            MapPerf.Add(what, start);
            bool slow = ms > TimedSlowMs;
            if (_timedLogs < TimedLogs || slow && _timedSlowLogs < TimedSlowLogs)
            {
                if (_timedLogs++ >= TimedLogs)
                    _timedSlowLogs++;
                Plugin.Log.LogInfo($"Front plates: {what} took {ms:0.00} ms{(slow ? " (slow)" : "")}.");
            }
        }

        // (The game's MapDragger.MapZoom on our map: the wheel's delta (times -3 with a Shift held, as the game),
        // a 255th of a zoom level a unit, about the cursor; handled, so nothing under it zooms twice.)
        private void OnWheel(object sender, MouseWheelEventArgs args)
        {
            MapBase map = Map;
            if (map == null || args.Handled)
                return;
            try
            {
                float delta = args.Delta;
                if (UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift))
                    delta *= -3f;
                map.ZoomMap(args.GetPosition(map), map.ZoomLevel + delta / 255f);
                args.Handled = true;
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Front plates: the wheel's zoom failed ({e.GetBaseException().Message}).");
            }
        }

        // ((Land unit plates) The cursor moved more than ClickSlopPx on the map's view since the press: a drag, not a click.)
        private const double ClickSlopPx = 4;

        private bool Dragged(Point pressedAt, MouseButtonEventArgs args)
        {
            if (Map == null)
                return false;
            Point now = args.GetPosition(Map);
            double dx = now.X - pressedAt.X, dy = now.Y - pressedAt.Y;
            return dx * dx + dy * dy > ClickSlopPx * ClickSlopPx;
        }

        // A plate shown as its node: its look (Look), ringed when it holds the corps whose card is open; a short tooltip until the mouse enters
        // (so the line's tooltip gives way over it: OverMap), the full one now if the mouse is on it.
        private PlateLook Fill(LandPlate plate, PlateNode node, bool nameShown)
        {
            bool fresh = !ReferenceEquals(plate.Tag, node) && !(plate.Tag is PlateNode was && was.Key == node.Key);
            plate.Tag = node;
            if (plate.Root.Visibility != Visibility.Visible)
                plate.Root.Visibility = Visibility.Visible;
            PlateLook look = Look(node, nameShown);
            plate.Show(look);
            if (plate.Root.IsMouseOver)
            {
                PlateTip(plate);
                // ((Part 2)Refilled under the resting cursor: the hover outline follows its new corps.)
                HoverOutline(OutlineCorps(node));
            }
            else if (fresh)
                plate.Root.ToolTip = node.Ours ? "Our divisions" : "Enemy forces";
            return look;
        }

        // (A plate's corps for the hover outline: a stack's or corps plate's own corps part; an army's or front's none.)
        private CorpsCounter OutlineCorps(PlateNode node) =>
            node != null && node.Level <= PlateNode.Corps ? node.Tag as CorpsCounter ?? CorpsOfStack(node) : null;

        // What a node's plate shows (Kit/PlateLook). A stack: XX (X if all brigades; the enemy's fogged X, XX or XX+ by its seen size, as
        // FrontCounters.MarkOf's bands), its formations (the enemy's a size band, FrontCorps.Band), our bars and cut off from its divisions
        // (FrontCorps.PlateFigures: the card's figures). A corps, army or front: its corps counter's mark, count, figures and cut off (every
        // member, today's rule), an army's or front's name.
        private PlateLook Look(PlateNode node, bool nameShown)
        {
            // (The size in use; our count box only for two formations or more (or cut off: LandPlate).)
            var look = new PlateLook
            {
                Ours = node.Ours, Selected = Selected(node), Strength = -1, Organisation = -1, CutOffHours = -1, Small = _small, ShowCount = node.Leaves.Count >= 2,
            };
            if (node.Tag is CounterStack stack)
            {
                bool exact = node.Ours || stack.Units.All(u => u.Known == CounterKnowledge.Exact);
                double size = stack.Units.Sum(u => LandBattle.Size(u.Division));
                look.Type = stack.Type;
                look.Mark = exact ? (stack.Units.All(u => u.Division.Brigade) ? "X" : "XX") : size < 0.75 ? "X" : size <= 1.5 ? "XX" : "XX+";
                look.Count = exact ? stack.Units.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : FrontCorps.Band(size);
                look.Spotted = !node.Ours && stack.Units.All(u => u.Known == CounterKnowledge.Spotted);
                if (node.Ours)
                    (look.Strength, look.Organisation, look.CutOffHours) = _sim.Corps.PlateFigures(stack.Units);
            }
            else if (node.Tag is CorpsCounter c)
            {
                look.Type = c.Type;
                look.Mark = c.Mark;
                look.Count = c.Count;
                look.Spotted = c.Spotted;
                if (node.Ours)
                    (look.Strength, look.Organisation) = (c.Strength, c.Organisation);
                // ((Part 2) Cut off (every division) on the enemy's corps, army and front plates too, as the old map's corps counters showed
                // it; never on his stacks (his division counters never did).)
                look.CutOffHours = c.CutOffHours;
                // (The name only where the layout found its line clear (never cut by a neighbour or over a base's
                // name); else the plate goes without it, the tooltip has it.)
                look.Name = nameShown ? NameOf(node) : null;
            }
            // ((Land unit plates, part 2) Our plates' states from their divisions (FrontCorps.PlateStates, the rule in Shown); the
            // enemy's none: the old map showed him no posture, movement or supply.)
            if (node.Ours)
            {
                IReadOnlyList<CounterUnit> units = node.Tag is CounterStack s ? s.Units : node.Tag is CorpsCounter k ? k.Units : null;
                if (units != null)
                {
                    var shown = FrontCorps.Shown(_sim.Corps.PlateStates(units, attacksPrepared: true));
                    (look.Moving, look.Attack, look.Withdrawing, look.Reserve, look.UnderAttack, look.LowSupply) =
                        (shown.Moving, shown.Attack, shown.Withdrawing, shown.Reserve, shown.UnderAttack, shown.LowSupply);
                }
            }
            return look;
        }

        // (Its card open: ringed in the game's orange.) Ours, on the card's front, holding the card's corps.
        private bool Selected(PlateNode node)
        {
            if (node == null || !node.Ours || _selected.Corps == null || node.FrontId != _selected.Front)
                return false;
            CorpsCounter c = node.Tag as CorpsCounter ?? CorpsOfStack(node);
            return c != null && c.Corps.Any(k => k.id == _selected.Corps);
        }

        private CorpsCounter CorpsOfStack(PlateNode node) =>
            node?.Tag is CounterStack stack && stack.Units.Count > 0 && _corpsOf.TryGetValue(stack.Units[0], out CorpsCounter c) ? c : null;

        private void PlateTip(LandPlate plate)
        {
            if (!(plate.Tag is PlateNode node))
                return;
            if (node.Tag is CounterStack stack)
            {
                try
                {
                    // (Made once per stack and tree (cleared with the corps tooltips), not at every hover.)
                    if (!_stackTips.TryGetValue(node.Key, out string text))
                    {
                        var (head, body) = FrontReadout.CounterTip(_sim, stack);
                        _stackTips[node.Key] = text = head + "\n" + body;
                    }
                    if (!ReferenceEquals(plate.Root.ToolTip, text))
                        plate.Root.ToolTip = text;
                }
                catch (Exception e)
                {
                    if (_hoverFailures++ < 3)
                        Plugin.Log.LogWarning($"Front plate tooltip: {e.Message}");
                }
            }
            else if (node.Tag is CorpsCounter c)
                CorpsTip(plate.Root, c, "|plate");
        }

        // ((Land unit plates) Ours: a stack's or corps' card (its corps part's, as today's counters); an army or a side's
        // front zoomed one step in, centred on it, so its corps split out (the corps card has no army form). The enemy's: its tooltip only.
        private void PlateClicked(PlateNode node)
        {
            if (node == null || !node.Ours)
                return;
            if (node.Level == PlateNode.Stack)
                Clicked(CorpsOfStack(node));
            else if (node.Level == PlateNode.Corps)
                Clicked(node.Tag as CorpsCounter);
            else if (ArmyClickZooms)
                try
                {
                    MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
                    map.Center = GameGeo.Position(new GeoPoint(node.Lat, node.Lon));
                    map.Zoom = (Map?.ZoomLevel ?? map.Zoom) + 1;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Front plate {node.Key}: {e}");
                }
        }

        // --- (Rework I1c) The corps groups, tooltips and brackets ------------------------------------------------------------------------

        // A type's APP-6 symbol, in the frame's 22 x 13 inside (parsed once; (Rework I1c) the corps card's too; (Rework Q1.5) the Fronts
        // window's: one definition, Kit/CorpsLook).
        internal static Geometry SymbolOf(string type) => CorpsLook.SymbolOf(type);

        private List<CorpsCounter> Groups()
        {
            if (_groups == null)
            {
                long perf = MapPerf.Start();
                _groups = _sim.Corps.Groups(_units, _sim.State.PlayerSideId);
                MapPerf.Add("front corps grouped", perf);
            }
            return _groups;
        }

        private void CorpsTip(FrameworkElement element, CorpsCounter c, string place = null)
        {
            if (c == null)
                return;
            try
            {
                // (Made once per counter while its divisions and the hour stay (cleared with the units: Refresh).)
                // (One element per place: a tooltip shown by one element only, the plate's and its bracket tab's apart.)
                string key = c.Key + (place ?? (element is Border ? "|tab" : ""));
                if (!_tips.TryGetValue(key, out UIElement tip))
                    _tips[key] = tip = TipElement(_sim.Corps.TipView(c, _units, _sim.State.PlayerSideId));
                if (!ReferenceEquals(element.ToolTip, tip))
                    element.ToolTip = tip;
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Corps counter tooltip: {e.Message}");
            }
        }

        // (The corps tooltip, inside the game's tooltip: the name
        // and its echelon tag, the summary, a meter row for each figure (label, bar in its colour, value, the 24 h change green or red), the rows
        // (each division and its posture as the card's chip; an army's corps), the notes. Made as the mouse enters, never per frame.
        private static readonly SolidColorBrush TipDim = Solid(0x9E, 0xA3, 0xA8), TipRule = Solid(0x3A, 0x3E, 0x43), TipTrack = Solid(0x17, 0x19, 0x1B),
            TipUp = Solid(0x86, 0xCF, 0x6C), TipDown = Solid(0xFF, 0x6B, 0x5C);

        private static UIElement TipElement(CorpsTipView tip)
        {
            var panel = new StackPanel { MaxWidth = 360 };
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = tip.Head, FontSize = 14, Foreground = White, TextTrimming = TextTrimming.CharacterEllipsis });
            var tag = new TextBlock { Text = tip.Tag, FontSize = 9.5f, FontWeight = FontWeight.Bold, CharacterSpacing = 80, Foreground = TipDim, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(tag, 1);
            head.Children.Add(tag);
            panel.Children.Add(head);
            panel.Children.Add(new TextBlock { Text = tip.Summary, FontSize = 11.5f, Foreground = TipDim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 7) });
            foreach (var (label, value, change) in tip.Meters)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                foreach (float width in new[] { 86f, 120f, 44f, 44f })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
                double share = Math.Max(0, Math.Min(100, value));
                var bar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center };
                bar.Children.Add(new Border { Background = TipTrack });
                bar.Children.Add(new Border { Background = UI.Corps.CorpsCardViewModel.Figure(share), Width = (float)(120 * share / 100), HorizontalAlignment = HorizontalAlignment.Left });
                var cells = new UIElement[]
                {
                    new TextBlock { Text = label, FontSize = 11, Foreground = TipDim },
                    bar,
                    new TextBlock { Text = $"{value:0} %", FontSize = 11.5f, Foreground = White, TextAlignment = TextAlignment.Right },
                    new TextBlock
                    {
                        Text = change == null ? "" : change.Value == 0 ? "0" : $"{(change.Value > 0 ? "+" : "")}{change.Value}", FontSize = 11, TextAlignment = TextAlignment.Right,
                        Foreground = change > 0 ? TipUp : change < 0 ? TipDown : TipDim,
                    },
                };
                for (int i = 0; i < cells.Length; i++)
                {
                    Grid.SetColumn(cells[i], i);
                    row.Children.Add(cells[i]);
                }
                panel.Children.Add(row);
            }
            if (tip.Rows.Count > 0)
                panel.Children.Add(new Border { Height = 1, Background = TipRule, Margin = new Thickness(0, 3, 0, 5) });
            foreach (var (name, posture, note) in tip.Rows)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = name + note, FontSize = 11.5f, Foreground = White, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                if (posture != null)
                {
                    var (word, back, ink) = UI.Corps.CorpsCardViewModel.Chip(posture.Value);
                    var chip = new Border
                    {
                        Background = back, Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(8, 0, 0, 0),
                        Child = new TextBlock { Text = word, FontSize = 9, FontWeight = FontWeight.Bold, Foreground = ink },
                    };
                    Grid.SetColumn(chip, 1);
                    row.Children.Add(chip);
                }
                panel.Children.Add(row);
            }
            if (tip.Notes.Count > 0)
                panel.Children.Add(new Border { Height = 1, Background = TipRule, Margin = new Thickness(0, 4, 0, 5) });
            foreach (string note in tip.Notes)
                panel.Children.Add(new TextBlock { Text = note, FontSize = 11, Foreground = TipDim, TextWrapping = TextWrapping.Wrap });
            return panel;
        }

        // (Ours: its card, the largest corps of a merged counter's; the enemy's: its tooltip says what we know.)
        private void Clicked(CorpsCounter c)
        {
            if (c == null || !c.Ours || c.Corps.Count == 0)
                return;
            try
            {
                CorpsClicked?.Invoke(c);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Corps counter {c.Name}: {e}");
            }
        }

        private void FillBrackets(List<CorpsBracket> brackets)
        {
            while (_bracketPool.Count < brackets.Count)
            {
                BracketView made = MakeBracket();
                _bracketPool.Add(made);
                _brackets.Children.Add(made.Tab);
            }
            // ((Globe map, package 3, second part; the corps outlines redrawn on the globe) The outline is the
            // game's line, following the curve (GlobeFront.SetBrackets); the name tab is ours and opens the corps card.)
            for (int i = 0; i < _bracketPool.Count; i++)
            {
                BracketView view = _bracketPool[i];
                bool shown = i < brackets.Count;
                Visibility wanted = shown ? Visibility.Visible : Visibility.Collapsed;
                if (view.Tab.Visibility != wanted)
                    view.Tab.Visibility = wanted;
                view.Bracket = shown ? brackets[i] : null;
                if (shown)
                    FillBracket(view, brackets[i]);
            }
            GlobeFront.SetBrackets(brackets, OurEdge.Color, EnemyEdge.Color, OurHull.Color, EnemyHull.Color);
        }

        // (A corps' tab: a dark box with a small frame and the name, over the hull's top, hovered for the corps' tooltip, clicked
        // for ours' card.)
        private BracketView MakeBracket()
        {
            var v = new BracketView
            {
                TabFrame = new Path { StrokeThickness = 1, Stroke = Black, Stretch = Stretch.Fill, Width = 14, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) },
                TabText = new TextBlock { FontSize = 9.5f, FontWeight = FontWeight.Medium, CharacterSpacing = 40, VerticalAlignment = VerticalAlignment.Center },
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(v.TabFrame);
            row.Children.Add(v.TabText);
            v.Tab = new Border
            {
                Background = CountBack, BorderThickness = new Thickness(1), Padding = new Thickness(4, 2, 6, 2), Child = row,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 3),
            };
            ToolTipService.SetInitialShowDelay(v.Tab, TipDelayMs);
            BracketView self = v;
            // ((Part 2) The mouse moving from a plate onto its tab keeps the outline.)
            v.Tab.MouseEnter += (sender, args) =>
            {
                CorpsTip(self.Tab, self.Bracket?.Group);
                HoverOutline(self.Bracket?.Group);
            };
            // ((Land unit plates) A drag started on a tab is no click.)
            Point at = default;
            bool pressed = false;
            v.Tab.MouseLeave += (sender, args) =>
            {
                pressed = false;
                HoverOutline(null);
            };
            v.Tab.MouseLeftButtonDown += (sender, args) =>
            {
                pressed = true;
                at = Map != null ? args.GetPosition(Map) : default;
            };
            v.Tab.MouseLeftButtonUp += (sender, args) =>
            {
                bool was = pressed && !Dragged(at, args);
                pressed = false;
                if (!DrawingTools.InUse && was)
                    Clicked(self.Bracket?.Group);
            };
            return v;
        }

        private void FillBracket(BracketView v, CorpsBracket b)
        {
            if (v.Ours != b.Ours || !v.Filled)
            {
                (v.Ours, v.Filled) = (b.Ours, true);
                v.Tab.BorderBrush = b.Ours ? OurEdge : EnemyEdge;
                v.TabFrame.Data = b.Ours ? _ourFrame : _enemyFrame;
                v.TabFrame.Fill = b.Ours ? FriendlyFill : HostileFill;
                v.TabText.Foreground = b.Ours ? OurInk : EnemyInk;
            }
            MapPanel.SetLocation(v.Tab, GameGeo.Location(b.Tab));
            v.TabText.Text = b.Label;
            v.Tab.ToolTip = b.Label;
        }

        // --- The key cities ------------------------------------------------------------------------------------------------------------

        private void MakeCities()
        {
            foreach (var (name, tier, at, holder) in FrontReadout.KeyCities(_sim))
            {
                bool capital = tier == KeyCityDefinition.Capital;
                float size = MapLabelSet.TownDot(tier);
                var city = new City
                {
                    Name = name, At = at, Holder = holder, Tier = tier,
                    Dot = new Ellipse { Width = size, Height = size, Stroke = Halo, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    // (The base labels' look, 0.25.1 TEST G6: small spaced capitals over a dark halo, a size smaller.)
                    // ((Rework M1f-3)At the Options' map label size: MapLabels.)
                    Label = MapLabels.Sized(new TextBlock
                    {
                        Text = name.ToUpperInvariant(), FontWeight = FontWeight.Medium, CharacterSpacing = 50,
                        Stroke = Halo, StrokeThickness = 3, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = new TranslateTransform { X = size / 2 + 3 },
                    }, capital ? 11 : 10),
                };
                MapPanel.SetLocation(city.Dot, GameGeo.Location(at));
                MapPanel.SetLocation(city.Label, GameGeo.Location(at));
                (capital ? _capitalDots : _dots).Children.Add(city.Dot);
                (capital ? _capitalNames : _names).Children.Add(city.Label);
                _cities.Add(city);
            }
            TintCities();
        }

        private void TintCities()
        {
            LandFronts fronts = _sim.Fronts;
            foreach (City city in _cities)
            {
                LandCell cell = fronts.Map.CellAt(city.At.Lat, city.At.Lon) ?? fronts.Map.NearestCell(city.At.Lat, city.At.Lon, 10);
                string holder = cell != null ? fronts.OwnerOf(cell) : null;
                if (holder == city.Holder && city.Dot.Fill != null)
                    continue;
                city.Holder = holder;
                SolidColorBrush tint = holder == null ? NoTint : _sim.State.IsPlayerSide(holder) ? OurTint : EnemyTint;
                city.Dot.Fill = tint;
                city.Label.Foreground = tint;
            }
        }

        // --- The line's tooltip --------------------------------------------------------------------------------------------------------

        private void HideHover()
        {
            _hoverAt = null;
            if (_hover != null)
                _hover.Visibility = Visibility.Collapsed;
        }

        private void Hover(MouseEventArgs args)
        {
            if (_sim.GuestView && _sim.GuestFronts == null) return;
            try
            {
                MapBase map = Map;
                // ((Front AI FA7) A land plan's tip up (its handler runs first): this one gives way.)
                // ((Package 3)Not while a mouse button is held (a drag pans the map: no sphere sums on its frames).)
                if (GlobeLines.ButtonHeld(args) || _root == null || Hidden || MapPerf.HideFrontLine || map == null || _lines == null || !OverMap(args.Source as DependencyObject, map, out bool tipped) || tipped || _plans?.TipShown == true)
                {
                    HideHover();
                    return;
                }
                _hoverAt = args.GetPosition(map);
                ShowHover(map);
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Front line tooltip: {e.Message}");
            }
        }

        private void ShowHover(MapBase map)
        {
            _hoverRefresh = UnityEngine.Time.realtimeSinceStartup + HoverRefreshSeconds;
            if (_hoverAt == null || _lines == null)
                return;
            Point view = _hoverAt.Value;
            GeoPoint p;
            int pair;
            // ((Globe map, package 3, second part) On the globe measured on the sphere: the point under the cursor and HoverPx
            // in nm there (GlobeLines.HoverAt), the nearest leg by great-circle distance (GlobeHit); off the disc, no tip.)
            if (!GlobeLines.HoverAt(map, view, HoverPx, out p, out double nm))
            {
                _hover.Visibility = Visibility.Collapsed;
                return;
            }
            pair = NearestNm(p, nm);
            if (pair < 0)
            {
                _hover.Visibility = Visibility.Collapsed;
                return;
            }
            var (a, b) = _lines.Pairs[pair];
            long minute = _sim.State.Now.Ticks / TimeSpan.TicksPerMinute;
            long pairKey = FrontLines.PairKey(a, b);
            if (_tipKey != (pairKey, minute))
            {
                _tipKey = (pairKey, minute);
                _tip = FrontReadout.LineTip(_sim, a, b);
            }
            (_hoverHead.Text, _hoverBody.Text) = _tip;
            bool left = view.X > map.RenderSize.Width - 360, up = view.Y > map.RenderSize.Height - 200;
            _hover.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _hover.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _hover.Margin = new Thickness(left ? 0 : 18, up ? 0 : 16, left ? 14 : 0, up ? 12 : 0);
            _hover.Visibility = Visibility.Visible;
            MapPanel.SetLocation(_hover, GameGeo.Location(p));
        }

        // ((Globe map, package 3, second part) The pair of the line's leg nearest p on the sphere within `toleranceNm`; -1 if none. Each chain's
        // box looked at first.)
        private int NearestNm(GeoPoint p, double toleranceNm)
        {
            double best = toleranceNm, reachLat = toleranceNm / 60, reachLon = toleranceNm / 60 / Math.Max(0.05, Math.Cos(p.Lat * Math.PI / 180));
            int found = -1;
            // ((Package 3)The cursor's unit vector once a hover; a leg whose ends both lie beyond the reach on one side passed over
            // before any sphere sum.)
            var cursor = GlobeHit.Unit(p.Lat, p.Lon);
            foreach (FrontLines.Chain chain in _lines.Chains)
            {
                double mid = (chain.MinLon + chain.MaxLon) / 2, half = (chain.MaxLon - chain.MinLon) / 2;
                if (p.Lat < chain.MinLat - reachLat || p.Lat > chain.MaxLat + reachLat || Math.Abs(GeoPoint.Lon180(p.Lon - mid)) > half + reachLon)
                    continue;
                int n = chain.Lat.Length;
                for (int s = 0; s < chain.Segments; s++)
                {
                    int t = (s + 1) % n;
                    double la = chain.Lat[s] - p.Lat, lb = chain.Lat[t] - p.Lat;
                    if (la > reachLat && lb > reachLat || la < -reachLat && lb < -reachLat)
                        continue;
                    double oa = GeoPoint.Lon180(chain.Lon[s] - p.Lon), ob = GeoPoint.Lon180(chain.Lon[t] - p.Lon);
                    if (oa > reachLon && ob > reachLon || oa < -reachLon && ob < -reachLon)
                        continue;
                    double d = GlobeHit.LegNm(cursor, new GeoPoint(chain.Lat[s], chain.Lon[s]), new GeoPoint(chain.Lat[t], chain.Lon[t]));
                    if (d < best)
                        (best, found) = (d, chain.Pair[s]);
                }
            }
            return found;
        }

        // As LaneLayer's: the cursor on the map itself, not on a window over it; `tipped`, on something with a tooltip of its own.
        private static bool OverMap(DependencyObject source, MapBase map, out bool tipped)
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
