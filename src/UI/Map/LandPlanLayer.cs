using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Intel;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Front AI FA7, style B, the staff arrow) The fronts' plans on the map (the INTEL row's "Land plans"): what Core/Intel/LandPlans says,
    // drawn only. One curved stroke, a tick at the line of departure, a double chevron at its head; a doubtful grade's shaft dashed fine, a single lighter chevron and no tick. The enemy's in the
    // hostile red, carrying the report's grade and age, fading in whole hours; ours in the player's blue with a word on them. Arrows under the counters (Lines), the grades and ages over them (Chips):
    // FrontLayer puts both in its own root, so they go and come with the land war.
    // (Performance first) Nothing per frame: Refresh compares four numbers (the switch, the hour, the land war's last step, the reports' counter) and returns; a redraw reuses each arm's four lines
    // and hands one to the globe again only when its ends or look changed; a fade alone gives it two new brushes. Under the mouse, a tip (as OtherCommandsLayer's: a few sums over the shafts, the arrows
    // themselves take no clicks, so the units under them keep theirs); an enemy arrow clicked opens its report.
    internal sealed class LandPlanLayer
    {
        // (How near the shaft the mouse must be, in pixels; a press and a release this far apart are still a click; a unit this near the click takes it; the mouse moved this far ends Show on map's glow.)
        private const double HoverPx = 13, ClickPx = 4, UnitPx = 14, PickPx = 24;
        private const double MetresPerDegree = 111319.49079327358;
        // (Both arms stop this short of the place they close on, so their heads don't sit on each other.)
        private const double PincerGapShare = 0.06, PincerGapMostNm = 4;

        private static readonly Color Foe = Color.FromArgb(255, 0xFF, 0x5A, 0x4E), Own = Color.FromArgb(255, 0x80, 0xE0, 0xFF), Halo = Color.FromArgb(255, 0x10, 0x13, 0x16);
        private static readonly Brush HotBrush = new SolidColorBrush(Color.FromArgb(77, 255, 255, 255)),
            TipBack = new SolidColorBrush(Color.FromArgb(255, 0x24, 0x26, 0x29)), TipEdge = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)),
            Ink = new SolidColorBrush(Color.FromArgb(255, 0xD7, 0xD7, 0xD7)), Faint = new SolidColorBrush(Color.FromArgb(255, 0x7C, 0x81, 0x89)), Grey = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1)),
            Rule = new SolidColorBrush(Color.FromArgb(255, 0x3F, 0x41, 0x47)), OurTitle = new SolidColorBrush(Color.FromArgb(255, 0xBF, 0xE6, 0xFF)), LowWords = new SolidColorBrush(Color.FromArgb(255, 0x9A, 0x9F, 0xA6)),
            Unconfirmed = new SolidColorBrush(Color.FromArgb(255, 0xB8, 0x56, 0x4E)), UnconfirmedEdge = new SolidColorBrush(Color.FromArgb(140, 0xB8, 0x56, 0x4E)),
            LabelHalo = new SolidColorBrush(Color.FromArgb(255, 0x14, 0x17, 0x1A));
        private static readonly Brush[] AgeBrushes =
        {
            new SolidColorBrush(Color.FromArgb(255, 0x63, 0xB9, 0x70)), new SolidColorBrush(Color.FromArgb(255, 0xD8, 0xA0, 0x3A)), new SolidColorBrush(Color.FromArgb(255, 0xB8, 0x56, 0x4E)),
        };

        // One stroke of an arrow: its colour over its dark edge.
        private sealed class Stroke
        {
            public BakedLine Edge, Ink;
            private bool _shown;

            public void Show(bool shown)
            {
                if (shown == _shown)
                    return;
                _shown = shown;
                Edge.Visibility = Ink.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            }

            public void Widths(float ink, float edge)
            {
                Ink.StrokeThickness = ink;
                Edge.StrokeThickness = edge;
            }

            public void Brushes(Brush ink, Brush edge)
            {
                Ink.Stroke = ink;
                Edge.Stroke = edge;
            }

            public void Points(GeoPoint along, List<GeoPoint> points)
            {
                var line = new List<GeoPosition>(points.Count);
                foreach (GeoPoint p in points)
                    line.Add(GameGeo.PositionAlong(along, p));
                Ink.Locations = line;
                Edge.Locations = line;
            }
        }

        // An arm's lines, kept, and what they last drew (the head and tick for a zoom's half-step, in design pixels).
        private sealed class ArmSlot
        {
            public Stroke Shaft, First, Second, Tick;
            public GeoPoint From, To;
            public double Bend;
            public bool Doubtful, Baked, Visible;
            public int Level = int.MinValue;
            public Color Colour;
            public byte Alpha;

            public IEnumerable<Stroke> All => new[] { Shaft, First, Second, Tick };
        }

        // A grade and age's box, or our word, kept.
        private sealed class ChipView
        {
            public StackPanel Root;
            public Border Box;
            public TextBlock Grade, Age, Word;
        }

        private readonly CampaignSim _sim;
        private readonly List<ArmSlot> _slots = new List<ArmSlot>();
        private readonly List<ChipView> _chips = new List<ChipView>();
        private readonly BakedLine[] _hot = new BakedLine[2];
        private readonly List<Mover> _movers = new List<Mover>();
        private List<LandPlanArrow> _arrows = new List<LandPlanArrow>();
        private MapBase _map;
        private MapPanel _hoverPanel;
        private Border _hover;
        private FrameworkElement _view;
        private MouseEventHandler _onMove;
        private MouseButtonEventHandler _onDown, _onUp;
        private LandPlanArrow _tipFor, _hotFor, _pressed;
        private Point _pressedAt;
        private bool _pressedInTool, _shown;
        private long _hour = -1, _stepped = -1;
        private int _revision = -1, _hoverFailures, _level = int.MinValue;
        // (Show on map's arrow, by its mark's key, lit until the hour turns or the mouse goes off; where the mouse was when it was first seen after that.)
        private string _pick;
        private Point? _pickAt;

        // An enemy arrow clicked: its report (FrontLayer, CampaignUI.OpenIntelReport).
        public Action<int> ReportClicked;

        public Canvas Lines { get; private set; }
        public MapPanel Chips { get; private set; }

        // (FrontLayer: its own line tip gives way to this one.)
        public bool TipShown => _tipFor != null;

        // (MapPerf and the tests' eye: the redraws so far and the arms baked so far.)
        public int Redraws { get; private set; }
        public int Baked { get; private set; }

        public LandPlanLayer(CampaignSim sim)
        {
            _sim = sim;
            Lines = new Canvas { IsHitTestVisible = false };
            Chips = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
        }

        // (After FrontLayer's own hover panel: this tip over its.)
        public void Attach()
        {
            _hover = new Border
            {
                Background = TipBack, BorderBrush = TipEdge, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 9), Width = 372,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(24, 14, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            };
            _hoverPanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _hoverPanel.Children.Add(_hover);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_hoverPanel);
            _view = CampaignView.Instance;
            _onMove = (sender, args) => Hover(args);
            _onDown = (sender, args) => Press(args);
            _onUp = (sender, args) => Release(args);
            _view.PreviewMouseMove += _onMove;
            _view.PreviewMouseLeftButtonDown += _onDown;
            _view.PreviewMouseLeftButtonUp += _onUp;
        }

        public void Detach()
        {
            if (_view != null)
            {
                _view.PreviewMouseMove -= _onMove;
                _view.PreviewMouseLeftButtonDown -= _onDown;
                _view.PreviewMouseLeftButtonUp -= _onUp;
            }
            _view = null;
            if (_hoverPanel != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_hoverPanel);
            _hoverPanel = null;
            _hover = null;
            _map = null;
            Lines = null;
            Chips = null;
            _slots.Clear();
            _chips.Clear();
            _arrows = new List<LandPlanArrow>();
            _tipFor = _hotFor = _pressed = null;
            _hot[0] = _hot[1] = null;
        }

        // A few times a second (FrontLayer.Refresh). See the class comment.
        public void Refresh(MapBase map, bool hidden)
        {
            if (Lines == null || map == null)
                return;
            _map = map;
            // ((Globe map, package 3)Its arrows drawn by the game's renderer (GlobeLines' "plans" group); its tips and clicks off the
            // disc none (ArrowAt).)
            bool shown = !hidden && ModOptions.Current.ShowLandPlans;
            CampaignState state = _sim.State;
            long hour = state.Now.Ticks / TimeSpan.TicksPerHour, stepped = state.Fronts.SteppedThrough.Ticks;
            int revision = state.IntelReports?.Revision ?? 0;
            // ((Globe map, package 3, second part) The heads' zoom half-step on the globe at the settled zoom (GlobeLines.FadePpd): made again
            // once after a zoom, never during one.)
            int level = FrontCounters.ZoomLevel(Math.Max(0.5, GlobeLines.FadePpd(map, Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree)));
            if (shown != _shown || hour != _hour || stepped != _stepped || revision != _revision ||
                _sharedVersion != _sim.GuestPlanRevision)
            {
                if (shown != _shown)
                {
                    Lines.Visibility = Chips.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                    GlobeLines.Restyle(GlobeLines.Plans);
                    if (!shown)
                        HideTip();
                }
                if (hour != _hour)
                    _pick = null;
                _sharedVersion = _sim.GuestPlanRevision;
                (_shown, _hour, _stepped, _revision) = (shown, hour, stepped, revision);
                _level = level;
                if (shown)
                    Redraw(map, state);
            }
            else if (shown && level != _level)
            {
                // ((A zoom's half-step) Only the heads and ticks made again, for their pixels.)
                _level = level;
                DrawArms(map);
            }
        }

        private int _sharedVersion;

        private void Redraw(MapBase map, CampaignState state)
        {
            Redraws++;
            _arrows = LandPlans.Display(_sim, true);
            HideTip();
            int c = 0;
            int n = DrawArms(map);
            foreach (LandPlanArrow arrow in _arrows)
                ShowChip(c++, arrow);
            for (int i = n; i < _slots.Count; i++)
                if (_slots[i].Visible)
                {
                    _slots[i].Visible = _slots[i].Baked = false;
                    foreach (Stroke stroke in _slots[i].All)
                        stroke.Show(false);
                }
            for (int i = c; i < _chips.Count; i++)
                _chips[i].Root.Visibility = Visibility.Collapsed;
            LightPick();
        }

        // Every arrow's arms at this zoom; how many.
        private int DrawArms(MapBase map)
        {
            int n = 0;
            foreach (LandPlanArrow arrow in _arrows)
                foreach (LandPlanArrow.Arm arm in arrow.Arms)
                    Draw(map, n++, arrow, arm);
            return n;
        }

        // (Show on map, the pin) The arrow of a report lit, once it is drawn; Land plans off, CampaignUI has turned it on and the next refresh draws it.
        public void Pick(string key)
        {
            _pick = key;
            _pickAt = null;
            LightPick();
        }

        private void LightPick()
        {
            if (_pick != null && _shown)
                Glow(_arrows.Find(a => a.Key == _pick));
        }

        // The n-th arm's lines for an arm: the shaft baked again only when its ends or look changed, the head and tick also at a new zoom step; a fade only changes its brushes.
        private void Draw(MapBase map, int n, LandPlanArrow arrow, LandPlanArrow.Arm arm)
        {
            ArmSlot slot = SlotAt(map, n);
            if (!slot.Visible)
            {
                slot.Visible = true;
                slot.Shaft.Show(true);
                slot.First.Show(true);
            }
            slot.Second.Show(!arrow.Doubtful);
            slot.Tick.Show(!arrow.Doubtful);
            Color colour = arrow.Ours ? Own : Foe;
            byte alpha = (byte)Math.Round(255 * Math.Max(0, Math.Min(1, arrow.Opacity)));
            if (alpha != slot.Alpha || !slot.Baked || colour.R != slot.Colour.R)
            {
                slot.Alpha = alpha;
                slot.Colour = colour;
                // (New brushes, not a colour changed under the line's pen: set as a stroke, the line draws itself again.)
                var ink = new SolidColorBrush(Color.FromArgb(alpha, colour.R, colour.G, colour.B));
                var edge = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 0.62), Halo.R, Halo.G, Halo.B));
                foreach (Stroke stroke in slot.All)
                    stroke.Brushes(ink, edge);
            }
            bool sameShaft = slot.Baked && slot.Doubtful == arrow.Doubtful && slot.Bend == arm.Bend && Same(slot.From, arm.From) && Same(slot.To, arm.To);
            if (sameShaft && slot.Level == _level)
                return;
            GeoPoint from = arm.From, to = arrow.Kind == LandPlanKind.Pincer ? ShortOf(arm.From, arm.To) : arm.To;
            List<GeoPoint> shaft = LandPlans.Shaft(from, to, arm.Bend);
            if (!sameShaft)
            {
                (slot.Baked, slot.Doubtful, slot.Bend, slot.From, slot.To) = (true, arrow.Doubtful, arm.Bend, arm.From, arm.To);
                Baked++;
                // (Doubtful: a dashed fine shaft, its dashes laid in the edge's too; dash lengths are in stroke widths.)
                slot.Shaft.Widths(arrow.Doubtful ? 2f : 3f, arrow.Doubtful ? 5.2f : 6.2f);
                slot.Shaft.Ink.StrokeDashArray = arrow.Doubtful ? "1.25,3.25" : null;
                slot.Shaft.Edge.StrokeDashArray = arrow.Doubtful ? "0.48,1.25" : null;
                slot.Shaft.Ink.StrokeDashRoundCaps = slot.Shaft.Edge.StrokeDashRoundCaps = arrow.Doubtful;
                slot.First.Widths(arrow.Doubtful ? 1.8f : 3.2f, arrow.Doubtful ? 5.2f : 6.4f);
                slot.Shaft.Points(from, shaft);
            }
            slot.Level = _level;
            LandPlans.HeadShape head = LandPlans.Head(shaft, arrow.Doubtful, FrontCounters.PpdOf(_level));
            slot.First.Points(from, head.First);
            if (head.Second != null)
                slot.Second.Points(from, head.Second);
            if (head.Tick != null)
                slot.Tick.Points(from, head.Tick);
        }

        private static bool Same(GeoPoint a, GeoPoint b) => Math.Abs(a.Lat - b.Lat) < 1e-5 && Math.Abs(a.Lon - b.Lon) < 1e-5;

        private static GeoPoint ShortOf(GeoPoint from, GeoPoint to)
        {
            double length = GeoPoint.DistanceNm(from, to);
            return GeoPoint.Offset(from, GeoPoint.BearingDeg(from, to), length - Math.Min(PincerGapMostNm, length * PincerGapShare));
        }

        // The n-th slot, its lines made the first time.
        private ArmSlot SlotAt(MapBase map, int n)
        {
            if (n < _slots.Count)
                return _slots[n];
            if (_hot[0] == null)
                for (int i = 0; i < _hot.Length; i++)
                {
                    // ((Globe map, package 3)On the globe the game's own lines, GlobeLines' "plans" group: the glow on its layer's byte,
                    // the arms' dark edges one over it, their colours one more.)
                    _hot[i] = MapBinding.Bind(new BakedLine { Stroke = HotBrush, StrokeThickness = 16f, IsHitTestVisible = false, Visibility = Visibility.Collapsed, GlobeGroup = GlobeLines.Plans });
                    _hot[i].ParentMap = map;
                    Lines.Children.Add(_hot[i]);
                }
            // (All the dark edges under all the colours of an arm, in that order, stroke by stroke.)
            BakedLine Line(byte globeLayer)
            {
                BakedLine line = MapBinding.Bind(new BakedLine { IsHitTestVisible = false, Visibility = Visibility.Collapsed, GlobeGroup = GlobeLines.Plans, GlobeLayerOffset = globeLayer });
                line.ParentMap = map;
                Lines.Children.Add(line);
                return line;
            }
            Stroke Make(float ink = 3f, float edge = 6.2f)
            {
                var stroke = new Stroke { Edge = Line(1), Ink = Line(2) };
                stroke.Widths(ink, edge);
                return stroke;
            }
            var slot = new ArmSlot { Shaft = Make(), First = Make(3.2f, 6.4f), Second = Make(2.2f, 5f), Tick = Make(2.4f, 5.4f) };
            _slots.Add(slot);
            return slot;
        }

        // The n-th chip for an arrow: the enemy's grade and age, our word.
        private void ShowChip(int n, LandPlanArrow arrow)
        {
            ChipView chip = ChipAt(n);
            chip.Root.Visibility = Visibility.Visible;
            MapPanel.SetLocation(chip.Root, GameGeo.Location(arrow.LabelAt));
            // (Clear of the arms: a pincer's centred under its neck; an arrow going east or west under its shaft; else beside it.)
            chip.Root.HorizontalAlignment = arrow.ChipBelow ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            chip.Root.VerticalAlignment = arrow.ChipBelow ? VerticalAlignment.Top : VerticalAlignment.Center;
            chip.Root.Margin = arrow.ChipBelow ? new Thickness(0, 14, 0, 0) : new Thickness(12, 0, 0, 0);
            chip.Box.Visibility = chip.Age.Visibility = arrow.Ours ? Visibility.Collapsed : Visibility.Visible;
            chip.Word.Visibility = arrow.Ours ? Visibility.Visible : Visibility.Collapsed;
            chip.Root.Opacity = arrow.Ours ? 1 : (float)Math.Max(0.72, arrow.Opacity);
            if (arrow.Ours)
            {
                chip.Word.Text = arrow.Label;
                return;
            }
            chip.Grade.Text = arrow.Grade;
            chip.Box.Background = IntelInk.GradeFill[arrow.GradeBand];
            chip.Box.BorderBrush = IntelInk.GradeEdge[arrow.GradeBand];
            chip.Grade.Foreground = IntelInk.GradeInk[arrow.GradeBand];
            chip.Age.Text = arrow.AgeText;
            chip.Age.Foreground = AgeBrushes[(int)arrow.Step];
        }

        private ChipView ChipAt(int n)
        {
            if (n < _chips.Count)
                return _chips[n];
            var chip = new ChipView
            {
                Root = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), IsHitTestVisible = false },
                Box = new Border { Width = 30, Height = 18, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center },
            };
            chip.Grade = MapLabels.Sized(new TextBlock { FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, 12);
            chip.Box.Child = chip.Grade;
            chip.Age = MapLabels.Sized(new TextBlock { Margin = new Thickness(5, 0, 0, 0), Stroke = LabelHalo, StrokeThickness = 3.2f, VerticalAlignment = VerticalAlignment.Center }, 12.5f);
            chip.Word = MapLabels.Sized(new TextBlock { FontWeight = FontWeight.Bold, CharacterSpacing = 160, Foreground = OurTitle, Stroke = LabelHalo, StrokeThickness = 3.2f, VerticalAlignment = VerticalAlignment.Center }, 10.5f);
            chip.Root.Children.Add(chip.Box);
            chip.Root.Children.Add(chip.Age);
            chip.Root.Children.Add(chip.Word);
            Chips.Children.Add(chip.Root);
            _chips.Add(chip);
            return chip;
        }

        // --- The mouse ------------------------------------------------------------------------------------------------------------------------

        private void HideTip()
        {
            _tipFor = null;
            if (_hover != null)
                _hover.Visibility = Visibility.Collapsed;
            Glow(null);
        }

        // The arrow's glow as the mouse is on it (the hot line): its two lines, set as it comes on one.
        private void Glow(LandPlanArrow arrow)
        {
            if (ReferenceEquals(arrow, _hotFor) || _hot[0] == null)
                return;
            _hotFor = arrow;
            for (int i = 0; i < _hot.Length; i++)
            {
                if (arrow != null && i < arrow.Arms.Count)
                {
                    var points = new List<GeoPosition>();
                    foreach (GeoPoint p in arrow.Arms[i].Shaft)
                        points.Add(GameGeo.PositionAlong(arrow.Arms[i].From, p));
                    _hot[i].Locations = points;
                    _hot[i].Visibility = Visibility.Visible;
                }
                else
                    _hot[i].Visibility = Visibility.Collapsed;
            }
        }

        // The arrow under a point of the map's view.
        // ((Globe map, package 3) Off the globe's disc none: the map's ViewToLocation gives the globe's centre there. ((Second part)
        // The point and the nm a pixel there from GlobeLines.HoverAt (the projection's own scale at the cursor).))
        private LandPlanArrow ArrowAt(MapBase map, Point at, double px, out GeoPoint where, out double pxNm) =>
            GlobeLines.HoverAt(map, at, 1, out where, out pxNm) ? LandPlans.Under(_arrows, where, px * pxNm) : null;

        private void Hover(MouseEventArgs args)
        {
            try
            {
                MapBase map = _map;
                // (Show on map's glow stays for the mouse's first small movements: the window it was asked from has only just gone.)
                if (_pick != null && map != null)
                {
                    Point now = args.GetPosition(map);
                    _pickAt ??= now;
                    if (Math.Abs(now.X - _pickAt.Value.X) <= PickPx && Math.Abs(now.Y - _pickAt.Value.Y) <= PickPx)
                        return;
                    _pick = null;
                }
                if (_arrows.Count == 0 || !_shown || map == null || !LaneLayer.OverMap(args.Source as DependencyObject, map, out bool tipped) || tipped)
                {
                    HideTip();
                    return;
                }
                Point at = args.GetPosition(map);
                LandPlanArrow arrow = ArrowAt(map, at, HoverPx, out _, out _);
                if (arrow == null)
                {
                    HideTip();
                    return;
                }
                bool left = at.X > map.ActualWidth - 410, up = at.Y > map.ActualHeight - 260;
                _hover.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                _hover.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                _hover.Margin = new Thickness(left ? 0 : 24, up ? 0 : 14, left ? 24 : 0, up ? 12 : 0);
                MapPanel.SetLocation(_hover, map.ViewToLocation(at));
                if (!ReferenceEquals(arrow, _tipFor))
                {
                    _tipFor = arrow;
                    _hover.Child = Tip(arrow);
                    Glow(arrow);
                }
                _hover.Visibility = Visibility.Visible;
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Land plans' tip: {e.Message}");
            }
        }

        private void Press(MouseButtonEventArgs args)
        {
            try
            {
                _pressed = null;
                MapBase map = _map;
                if (_arrows.Count == 0 || !_shown || map == null || args.ClickCount > 1 || !LaneLayer.OverMap(args.Source as DependencyObject, map, out bool tipped) || tipped)
                    return;
                _pressedAt = args.GetPosition(map);
                _pressedInTool = DrawingTools.InUse;
                LandPlanArrow arrow = ArrowAt(map, _pressedAt, HoverPx, out GeoPoint where, out double pxNm);
                if (arrow != null && !arrow.Ours && !UnitNear(where, UnitPx * pxNm))
                    _pressed = arrow;
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Land plans' click: {e.Message}");
            }
        }

        // ((As the convoys' dots: a map tool in use takes the click; a drag of the map is no click.)
        private void Release(MouseButtonEventArgs args)
        {
            try
            {
                LandPlanArrow arrow = _pressed;
                _pressed = null;
                if (arrow == null || _pressedInTool || DrawingTools.InUse || _map == null)
                    return;
                Point at = args.GetPosition(_map);
                if (Math.Abs(at.X - _pressedAt.X) <= ClickPx && Math.Abs(at.Y - _pressedAt.Y) <= ClickPx)
                    ReportClicked?.Invoke(arrow.ReportId);
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Land plans' click: {e.Message}");
            }
        }

        // Whether something the player can see sits by the click (the arrow lies under the map's units: the click is theirs): his own groups and the bases, the enemy's only as his contacts have them (a hidden
        // group must not change what a click does).
        private bool UnitNear(GeoPoint p, double nm)
        {
            CampaignState state = _sim.State;
            bool fog = state.Definition.fogOfWar;
            string player = state.PlayerSideId;
            state.MoversInto(_movers);
            foreach (Mover mover in _movers)
                if ((!fog || mover.SideId == player) && GeoPoint.DistanceNm(p, mover.Position) <= nm)
                {
                    _movers.Clear();
                    return true;
                }
            _movers.Clear();
            foreach (TaskForce group in state.TaskForces)
                if ((!fog || group.SideId == player) && GeoPoint.DistanceNm(p, group.Position) <= nm)
                    return true;
            if (fog)
                foreach (Core.State.Contact contact in state.IntelOf(player).Contacts.Values)
                    if (GeoPoint.DistanceNm(p, contact.Position) <= nm)
                        return true;
            foreach (Core.Data.BaseDefinition b in state.Definition.bases)
                if (GeoPoint.DistanceNm(p, state.Position(b)) <= nm)
                    return true;
            return false;
        }

        // The tip: title (and UNCONFIRMED), age; its lines; the report's words; the foot.
        private static UIElement Tip(LandPlanArrow arrow)
        {
            var stack = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new TextBlock { Text = arrow.Title, FontSize = 13, FontWeight = FontWeight.Bold, Foreground = arrow.Ours ? OurTitle : Ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            if (arrow.Unconfirmed)
            {
                var chip = new Border { BorderBrush = UnconfirmedEdge, BorderThickness = new Thickness(1), Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "UNCONFIRMED", FontSize = 10, FontWeight = FontWeight.Bold, Foreground = Unconfirmed } };
                Grid.SetColumn(chip, 1);
                head.Children.Add(chip);
            }
            if (arrow.AgeText != null)
            {
                var age = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                age.Children.Add(new Border { Width = 8, Height = 8, Background = AgeBrushes[(int)arrow.Step], Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                age.Children.Add(new TextBlock { Text = arrow.AgeText, FontSize = 12, Foreground = AgeBrushes[(int)arrow.Step] });
                Grid.SetColumn(age, 2);
                head.Children.Add(age);
            }
            stack.Children.Add(head);
            var facts = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (key, value) in arrow.Facts)
                Fact(facts, key, value, !arrow.Ours && key == "Source" ? arrow : null);
            stack.Children.Add(facts);
            if (arrow.Words != null)
            {
                stack.Children.Add(new Border { Height = 1, Background = Rule, Margin = new Thickness(0, 7, 0, 6) });
                stack.Children.Add(new TextBlock { Text = arrow.Words, FontSize = 12.5f, Foreground = arrow.Doubtful ? LowWords : Ink, FontStyle = arrow.Doubtful ? FontStyle.Italic : FontStyle.Normal, TextWrapping = TextWrapping.Wrap });
            }
            stack.Children.Add(new TextBlock { Text = arrow.Foot, FontSize = 11, Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            return stack;
        }

        // (`graded`: the Source line's grade chip before its words.)
        private static void Fact(Grid facts, string key, string value, LandPlanArrow graded)
        {
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = key, FontSize = 12, Foreground = Faint, Margin = new Thickness(0, 0, 8, 3) };
            UIElement shown = new TextBlock { Text = value, FontSize = 12, Foreground = Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) };
            if (graded != null)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 3) };
                line.Children.Add(new Border
                {
                    Background = IntelInk.GradeFill[graded.GradeBand], BorderBrush = IntelInk.GradeEdge[graded.GradeBand], BorderThickness = new Thickness(1), Height = 18, MinWidth = 26, Margin = new Thickness(0, 0, 6, 0),
                    Child = new TextBlock { Text = graded.Grade, FontSize = 11.5f, FontWeight = FontWeight.Bold, Foreground = IntelInk.GradeInk[graded.GradeBand], HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
                line.Children.Add(new TextBlock { Text = value, FontSize = 12, Foreground = Ink, VerticalAlignment = VerticalAlignment.Center });
                shown = line;
            }
            Grid.SetRow(name, row);
            Grid.SetRow(shown, row);
            Grid.SetColumn(shown, 1);
            facts.Children.Add(name);
            facts.Children.Add(shown);
        }
    }
}
