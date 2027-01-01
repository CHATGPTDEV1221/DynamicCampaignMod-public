using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Viewer
{
    // (0.26, battle viewer) The tactical plot on the view's "Plot" canvas (as the formation editor's), north up, the battle's flat map in nm
    // (BandFrame's X, Y), framed by BattleViewer.Extent while AUTO is on (eased), else where the player put it (dragged with the left button
    // on empty sea, zoomed with the wheel round the cursor).
    // (Its elements are made once and kept, only their places, sizes, colours and visibility changed each frame (brushes
    // cached by colour).)
    // ((0.26, battle viewer redesign: plan 10c: the auto zoom on units did not work, the look was too basic)
    // - (1) framed on the whole engagement: the band's ring round our force (dashed, its range written on it), every group in it, into the
    //   formation only at 12 nm and below or on a selection (BattleViewer.Extent);
    // - (2) a symbol a group (BattleViewer.Marks: the game's own symbols through ViewerIcon.xaml, our task force one "Kitty Hawk group, 5 ships,
    //   1 lost", a flight one "F-14A ×5"; its units smaller when expanded, selected or at close range); an unidentified one its kind's symbol
    //   with a "?", lost faded with an "x"; labels on a dark plate, never overlapping (BattleViewer.Spread, hidden when no room); clicking a
    //   group selects its row (framed into its formation), a unit selects it;
    // - (3) unseen launchers: a shaded sector at the band's range on their compass point, labelled ("unknown launcher, east, 70-90 nm"), their
    //   salvos' tracks drawn from its middle (BattleViewer.Sectors, Track.FromX/FromY), nothing of where the shooter is;
    // - rings: a group's or ship's air search radar (while it radiates) and longest SAM, faint, the selection's brighter (an enemy's only once
    //   identified); tracks: each salvo as it flies, then its fate (a cross for rounds stopped, a ring on the target for hits); a north mark
    //   and a scale bar.)
    internal sealed class ViewerPlot
    {
        private static readonly Color Ours = Color.FromArgb(255, 0x6F, 0xA8, 0xF0), Theirs = Color.FromArgb(255, 0xF0, 0x90, 0x50), Bright = Color.FromArgb(255, 0xF0, 0xD0, 0x60),
            LabelText = Color.FromArgb(235, 0xE6, 0xEA, 0xEE), White = Color.FromArgb(255, 255, 255, 255), Band = Color.FromArgb(255, 0xF0, 0xA0, 0x30),
            Unknown = Color.FromArgb(255, 0xF0, 0x90, 0x50), Plate = Color.FromArgb(200, 0x0C, 0x12, 0x18);

        private sealed class MarkParts
        {
            public FrameworkElement Icon;
            public Border Plate;
            public TextBlock Label, Mark;
            public Rectangle Brackets;
            public Ellipse Radar, Sam;
            public bool Seen;
        }

        private sealed class TrackParts
        {
            public Line Line, CrossA, CrossB;
            public Ellipse Head, Flash;
        }

        private sealed class SectorParts
        {
            public Path Shape;
            public Border Plate;
            public TextBlock Label;
            public string Data;
        }

        private readonly Canvas _canvas;
        private readonly BattleViewerViewModel _model;
        private readonly IBattlePlot _viewer;
        private readonly GuestBattleViewer _guest;
        private readonly Func<FrameworkElement> _makeIcon;
        private bool Automatic
        {
            get => _guest?.AutoOn ?? _model.AutoZoom;
            set { if (_guest != null) _guest.AutoZoom = value; else _model.AutoZoom = value; }
        }
        // (The background grid: its lines, the spacing shown and the one fading out, and how far the fade has gone.)
        // (64 lines a direction (an ultrawide plot needs some 44); its own brushes, GridLevels of alpha up to GridAlpha,
        // so the cross-fade is smooth (the shared cache's 16 levels of full alpha gave it three steps).)
        private const int GridLines = 64, GridLevels = 24;
        private static readonly Color GridColour = Color.FromArgb(255, 0x9A, 0xB4, 0xCC);
        private const double GridAlpha = 0.14;
        private readonly Canvas _grid = new Canvas();
        private readonly Line[,] _gridLines = new Line[2, 2 * GridLines];
        private readonly SolidColorBrush[] _gridBrushes = Enumerable.Range(0, GridLevels + 1)
            .Select(i => new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * GridAlpha * i / GridLevels), GridColour.R, GridColour.G, GridColour.B))).ToArray();
        private double _gridStep, _oldStep, _gridFade = 1, _oldFrom;
        private readonly Canvas _band = new Canvas(), _sectors = new Canvas(), _rings = new Canvas(), _tracks = new Canvas(), _units = new Canvas(), _labels = new Canvas(), _scale = new Canvas();
        private readonly Dictionary<string, MarkParts> _parts = new Dictionary<string, MarkParts>(StringComparer.Ordinal);
        private readonly Dictionary<int, TrackParts> _trackParts = new Dictionary<int, TrackParts>();
        private readonly Dictionary<int, SectorParts> _sectorParts = new Dictionary<int, SectorParts>();
        private readonly Dictionary<uint, SolidColorBrush> _brushes = new Dictionary<uint, SolidColorBrush>();
        private readonly Ellipse _ring = new Ellipse { StrokeThickness = 1.5f, IsHitTestVisible = false };
        private readonly TextBlock _ringText = new TextBlock { FontSize = 11, FontWeight = FontWeight.Bold, IsHitTestVisible = false };
        private readonly Line _barLine = new Line { StrokeThickness = 2, IsHitTestVisible = false }, _barLeft = new Line { StrokeThickness = 1, IsHitTestVisible = false },
            _barRight = new Line { StrokeThickness = 1, IsHitTestVisible = false }, _north = new Line { StrokeThickness = 2, IsHitTestVisible = false };
        private readonly TextBlock _barText = new TextBlock { FontSize = 11, IsHitTestVisible = false }, _northText = new TextBlock { Text = "N", FontSize = 12, FontWeight = FontWeight.Bold, IsHitTestVisible = false };
        private int _trackFrame = -1;
        private double _cx, _cy, _span = 200;
        private bool _placed, _dragging, _dragged;
        private Point _dragFrom;
        private double _dragCx, _dragCy;
        private readonly SolidColorBrush _ourBrush, _theirBrush;
        private readonly MapVisualPosture _ourPosture, _theirPosture;
        // ((Allocations) The plot's per-tick lists, kept and cleared; a group of ships' rings by row.)
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<(double X, double Y, double W, double H, int Priority)> _labelBoxes = new List<(double X, double Y, double W, double H, int Priority)>();
        private readonly List<MarkParts> _labelled = new List<MarkParts>();
        private readonly Dictionary<string, (double Radar, double Sam, bool Led)> _rowRings = new Dictionary<string, (double Radar, double Sam, bool Led)>(StringComparer.Ordinal);
        // (Where each mark was drawn this frame, for a click.)
        private readonly List<(BattleViewer.Mark Mark, Point At)> _drawn = new List<(BattleViewer.Mark, Point)>();

        public ViewerPlot(Canvas canvas, BattleViewerViewModel model)
            : this(canvas, model, null, null) { }

        internal ViewerPlot(Canvas canvas, GuestBattleViewer guest, Func<FrameworkElement> makeIcon)
            : this(canvas, null, guest, makeIcon) { }

        private ViewerPlot(Canvas canvas, BattleViewerViewModel model, GuestBattleViewer guest, Func<FrameworkElement> makeIcon)
        {
            _canvas = canvas;
            _model = model;
            _guest = guest;
            _viewer = (IBattlePlot)model?.Viewer ?? guest;
            _makeIcon = makeIcon;
            if (makeIcon != null)
                (_ourPosture, _ourBrush, _theirPosture, _theirBrush) = (MapVisualPosture.Allied, new SolidColorBrush(Ours), MapVisualPosture.Enemy, new SolidColorBrush(Theirs));
            else try
            {
                var (ourPosture, ourBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Blue);
                var (theirPosture, theirBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Red);
                (_ourPosture, _ourBrush, _theirPosture, _theirBrush) = (ourPosture, ourBrush, theirPosture, theirBrush);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle viewer: the sides' symbol colours not read ({e.Message}).");
                (_ourPosture, _ourBrush, _theirPosture, _theirBrush) = (MapVisualPosture.Allied, new SolidColorBrush(Ours), MapVisualPosture.Enemy, new SolidColorBrush(Theirs));
            }
            // (The grid's lines, made once: two sets (the spacing now and the
            // one fading out), GridLines a direction each.)
            for (int set = 0; set < 2; set++)
                for (int i = 0; i < 2 * GridLines; i++)
                {
                    var line = new Line { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
                    _gridLines[set, i] = line;
                    _grid.Children.Add(line);
                }
            foreach (Canvas layer in new[] { _grid, _band, _sectors, _rings, _tracks, _units, _labels, _scale })
            {
                layer.IsHitTestVisible = false;
                _canvas.Children.Add(layer);
            }
            _ring.Stroke = Brush(Alpha(Band, 0.55));
            _ring.StrokeDashArray = "6,4";
            _ringText.Foreground = Brush(Alpha(Band, 0.9));
            _band.Children.Add(_ring);
            _band.Children.Add(_ringText);
            SolidColorBrush bar = Brush(Color.FromArgb(200, 0xE0, 0xE4, 0xE8));
            _barLine.Stroke = _barLeft.Stroke = _barRight.Stroke = _north.Stroke = bar;
            _barText.Foreground = _northText.Foreground = bar;
            foreach (UIElement e in new UIElement[] { _barLine, _barLeft, _barRight, _barText, _north, _northText })
                _scale.Children.Add(e);
            _canvas.MouseLeftButtonDown += OnDown;
            _canvas.MouseMove += OnMove;
            _canvas.MouseLeftButtonUp += OnUp;
            _canvas.MouseWheel += OnWheel;
            _canvas.LostMouseCapture += (sender, args) => _dragging = false;
        }

        // A brush of a colour, made once.
        private SolidColorBrush Brush(Color c)
        {
            uint key = (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
            if (!_brushes.TryGetValue(key, out SolidColorBrush brush))
                _brushes[key] = brush = new SolidColorBrush(c);
            return brush;
        }

        // A colour at an opacity, rounded to 16 steps (so the brush cache stays small while tracks fade).
        private static Color Alpha(Color c, double a) => Color.FromArgb((byte)(17 * Math.Max(0, Math.Min(15, Math.Round(15 * a)))), c.R, c.G, c.B);

        private double W => Math.Max(50, _canvas.ActualWidth);
        private double H => Math.Max(50, _canvas.ActualHeight);
        private double K => Math.Min(W, H) / Math.Max(0.5, _span);
        // (The scale the marks are worked out at, coarse so that the eased zoom keeps BattleViewer's cache.) ((0.26, battle viewer;
        // the schema, its patterns sized in pixels) In steps of 2 % of itself (it was to 0.1 px a nm: at a wide view, 0.5 px a
        // nm, that was 20 % off and the patterns' pixels with it).
        private double Scale => Math.Pow(1.02, Math.Round(Math.Log(Math.Max(1e-3, K)) / Math.Log(1.02)));

        private Point ToScreen(double x, double y) => new Point((float)(W / 2 + (x - _cx) * K), (float)(H / 2 - (y - _cy) * K));

        private static void At(UIElement element, double left, double top)
        {
            Canvas.SetLeft(element, (float)left);
            Canvas.SetTop(element, (float)top);
        }

        // Every frame: the view eased toward the engagement (AUTO), then every kept element put where it is now.
        public void Draw(double seconds)
        {
            if (_canvas.ActualWidth <= 0)
                return;
            if (Automatic)
            {
                var (x, y, span) = _viewer.Extent(Scale);
                double f = _placed ? Math.Min(1, seconds * 1.5) : 1;
                _cx += (x - _cx) * f;
                _cy += (y - _cy) * f;
                _span += (span - _span) * f;
                _placed = true;
            }
            HashSet<int> selected = _viewer.Selected();
            Grid(seconds);
            BandRing();
            List<BattleViewer.Sector> sectors = _viewer.Sectors();
            Sectors(sectors);
            Marks(selected);
            Tracks(selected);
            ScaleBar();
        }

        // ((A background grid in the battle, against optical illusions) Faint square lines at
        // the scale bar's round distance (BattleViewer.GridStep: a cell the bar), fixed to the sea so they pan and zoom with it; a new spacing
        // fades in over half a second as the one before fades out (no popping). The lines are kept, only placed and coloured each frame.)
        private void Grid(double seconds)
        {
            // (With hysteresis (BattleViewer.GridStepFrom); a change mid-fade fades the old spacing out from where it was.)
            double step = BattleViewer.GridStepFrom(_gridStep, _span);
            if (_gridStep <= 0)
                _gridStep = step;
            else if (Math.Abs(step - _gridStep) > 1e-9)
            {
                _oldFrom = _gridFade;
                _oldStep = _gridStep;
                _gridStep = step;
                _gridFade = 0;
            }
            _gridFade = Math.Min(1, _gridFade + Math.Max(0, seconds) * 2);
            GridSet(0, _gridStep, _gridFade);
            GridSet(1, _oldStep, _gridFade < 1 ? _oldFrom * (1 - _gridFade) : 0);
        }

        // A set of lines at `share` of the grid's full alpha.
        private void GridSet(int set, double step, double share)
        {
            int used = 0;
            int level = (int)Math.Round(GridLevels * Math.Max(0, Math.Min(1, share)));
            if (step > 0 && level > 0 && step * K >= 6)
            {
                SolidColorBrush brush = _gridBrushes[level];
                double left = _cx - W / 2 / K, right = _cx + W / 2 / K, bottom = _cy - H / 2 / K, top = _cy + H / 2 / K;
                for (double x = Math.Ceiling(left / step) * step; x <= right && used < GridLines; x += step)
                {
                    float sx = (float)(W / 2 + (x - _cx) * K);
                    Place(_gridLines[set, used++], sx, 0, sx, (float)H, brush);
                }
                int vertical = used;
                for (double y = Math.Ceiling(bottom / step) * step; y <= top && used < vertical + GridLines; y += step)
                {
                    float sy = (float)(H / 2 - (y - _cy) * K);
                    Place(_gridLines[set, used++], 0, sy, (float)W, sy, brush);
                }
            }
            for (int i = used; i < 2 * GridLines; i++)
                if (_gridLines[set, i].Visibility != Visibility.Collapsed)
                    _gridLines[set, i].Visibility = Visibility.Collapsed;
        }

        private static void Place(Line line, float x1, float y1, float x2, float y2, SolidColorBrush brush)
        {
            (line.X1, line.Y1, line.X2, line.Y2) = (x1, y1, x2, y2);
            line.Stroke = brush;
            if (line.Visibility != Visibility.Visible)
                line.Visibility = Visibility.Visible;
        }

        // ((10c, 1) The band's ring round our force, its range written at its top.)
        private void BandRing()
        {
            var (cx, cy) = _viewer.RingCentre();
            double nm = _viewer.RingNm(), r = nm * K;
            bool on = nm > 0 && r > 8 && r < 8 * Math.Max(W, H) && !_viewer.Done;
            _ring.Visibility = _ringText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (!on)
                return;
            Point c = ToScreen(cx, cy);
            _ring.Width = _ring.Height = (float)(2 * r);
            At(_ring, c.X - r, c.Y - r);
            string text = $"{Math.Round(_viewer.BandNm):0} nm";
            if (_ringText.Text != text)
                _ringText.Text = text;
            At(_ringText, c.X + 4, c.Y - r - 16);
        }

        // ((10c, 3) Each unseen launcher's sector: a shaded wedge of the band's span on its compass point, its words outside it.)
        private void Sectors(List<BattleViewer.Sector> sectors)
        {
            var (cx, cy) = _viewer.RingCentre();
            Point c = ToScreen(cx, cy);
            var shown = new HashSet<int>();
            foreach (BattleViewer.Sector s in sectors)
            {
                shown.Add(s.Compass);
                if (!_sectorParts.TryGetValue(s.Compass, out SectorParts parts))
                {
                    parts = new SectorParts
                    {
                        Shape = new Path { Fill = Brush(Alpha(Unknown, 0.2)), Stroke = Brush(Alpha(Unknown, 0.65)), StrokeThickness = 1, IsHitTestVisible = false },
                        Label = new TextBlock { FontSize = 11, Foreground = Brush(Alpha(Unknown, 1)), IsHitTestVisible = false },
                    };
                    parts.Plate = new Border { Background = Brush(Plate), Padding = new Thickness(4, 1, 4, 1), Child = parts.Label, IsHitTestVisible = false };
                    _sectors.Children.Add(parts.Shape);
                    _sectors.Children.Add(parts.Plate);
                    _sectorParts[s.Compass] = parts;
                }
                double mid = s.Compass * BattleViewer.SectorDegrees, half = BattleViewer.SectorDegrees / 2;
                var data = new StringBuilder();
                const int Steps = 8;
                Point P(double nm, double deg)
                {
                    double rad = deg * Math.PI / 180;
                    return new Point((float)(c.X + nm * K * Math.Sin(rad)), (float)(c.Y - nm * K * Math.Cos(rad)));
                }
                string F(Point p) => string.Format(CultureInfo.InvariantCulture, "{0:0},{1:0}", p.X, p.Y);
                data.Append("M ").Append(F(P(s.Lo, mid - half)));
                for (int i = 0; i <= Steps; i++)
                    data.Append(" L ").Append(F(P(s.Hi, mid - half + 2 * half * i / Steps)));
                for (int i = Steps; i >= 0; i--)
                    data.Append(" L ").Append(F(P(s.Lo, mid - half + 2 * half * i / Steps)));
                data.Append(" Z");
                string path = data.ToString();
                if (path != parts.Data)
                {
                    parts.Data = path;
                    parts.Shape.Data = Geometry.Parse(path);
                }
                parts.Shape.Visibility = parts.Plate.Visibility = Visibility.Visible;
                if (parts.Label.Text != s.Label)
                    parts.Label.Text = s.Label;
                Point outer = P(s.Hi + 4 / Math.Max(1e-6, K), mid);
                double w = s.Label.Length * 6.0 + 8;
                At(parts.Plate, Math.Max(2, Math.Min(W - w - 2, outer.X - w / 2)), Math.Max(2, Math.Min(H - 20, outer.Y - (Math.Cos(mid * Math.PI / 180) >= 0 ? 18 : 0))));
            }
            foreach (var (compass, parts) in _sectorParts)
                if (!shown.Contains(compass))
                    parts.Shape.Visibility = parts.Plate.Visibility = Visibility.Collapsed;
        }

        private void Marks(HashSet<int> selected)
        {
            // (At the plot's scale, worked out once a tick.) ((0.26, battle viewer: the schema) A
            // group's ships and a flight's aircraft spread in screen pixels round the group's place (BattleViewer.Marks).)
            List<BattleViewer.Mark> marks = _viewer.Marks(Scale);
            _drawn.Clear();
            HashSet<string> seen = _seen;
            List<(double X, double Y, double W, double H, int Priority)> labels = _labelBoxes;
            List<MarkParts> labelled = _labelled;
            seen.Clear();
            labels.Clear();
            labelled.Clear();
            // ((Per-mark scans) A group of ships' rings, once a tick: by row, its ships' longest radar and SAM
            // in the fight, and whether it has a leader's symbol.)
            _rowRings.Clear();
            foreach (BattleViewer.Mark m in marks)
            {
                if (m.Kind == BattleUnitKind.Aircraft)
                    continue;
                string row = m.Row ?? "";
                _rowRings.TryGetValue(row, out var r);
                var ranges = _viewer.Ranges(m.LogId);
                r = (Math.Max(r.Radar, ranges.Radar), Math.Max(r.Sam, ranges.Sam), r.Led);
                _rowRings[row] = (r.Radar, r.Sam, r.Led || m.Leads);
            }
            foreach (BattleViewer.Mark m in marks)
            {
                MarkParts parts = PartsOf(m);
                seen.Add(m.Key);
                Point p = ToScreen(m.X, m.Y);
                _drawn.Add((m, p));
                bool mine = Holds(m.Units, selected);
                bool sel = mine || m.Group && _viewer.SelectedRow == m.Row;
                // ((0.26, auto-resolve 10d E) An aircraft's symbol half a unit's: BattleViewer.AirScale.)
                double half = m.Group ? 11.25 : m.Kind == BattleUnitKind.Aircraft ? 11.25 * BattleViewer.AirScale + 1 : 8.5;
                parts.Icon.Visibility = Visibility.Visible;
                parts.Icon.Opacity = m.Lost ? 0.3f : m.Faded ? 0.6f : 1f;
                At(parts.Icon, p.X - 11.25, p.Y - 11.25);
                string mark = m.Lost ? "x" : m.Known ? "" : "?";
                parts.Mark.Visibility = mark.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (parts.Mark.Text != mark)
                    parts.Mark.Text = mark;
                At(parts.Mark, p.X + half - 4, p.Y - half - 8);
                parts.Brackets.Visibility = sel ? Visibility.Visible : Visibility.Collapsed;
                if (sel)
                {
                    parts.Brackets.Width = parts.Brackets.Height = (float)(2 * half + 6);
                    At(parts.Brackets, p.X - half - 3, p.Y - half - 3);
                }
                // (Rings: ours faint, the selection's brighter; an enemy's only selected and identified. A group's its longest.)
                // ((0.26, battle viewer: ships always spread) A group's rings once, round its leader (its ships'
                // longest); another of its ships its own only when it is the unit selected.)
                double radar = 0, sam = 0;
                bool ship = m.Kind != BattleUnitKind.Aircraft;
                _rowRings.TryGetValue(m.Row ?? "", out var group);
                bool follower = ship && !m.Leads && group.Led && !(selected.Count == 1 && mine);
                if (ship && m.Leads)
                    (radar, sam) = (group.Radar, group.Sam);
                else if (ship)
                    (radar, sam) = _viewer.Ranges(m.LogId);
                bool rings = !follower && ship && !m.Lost && (m.Ours || sel && m.Known);
                double alpha = sel ? 0.47 : 0.13;
                Ring(parts.Radar, rings, p, radar, Alpha(Color.FromArgb(255, 0x80, 0xC0, 0xFF), alpha));
                Ring(parts.Sam, rings, p, sam, Alpha(Color.FromArgb(255, 0xFF, 0x90, 0x60), alpha));
                parts.Plate.Visibility = Visibility.Collapsed;
                if (m.Label.Length == 0)
                    continue;
                if (parts.Label.Text != m.Label)
                    parts.Label.Text = m.Label;
                parts.Label.Foreground = Brush(sel ? Bright : m.Ours ? LabelText : Alpha(Theirs, 1));
                // ((Ships always spread) A group's name on its leader's symbol, bold, before the ships' own names.)
                bool named = m.Group || m.Leads;
                parts.Label.FontWeight = named ? FontWeight.Bold : FontWeight.Normal;
                double width = m.Label.Length * (named ? 6.6 : 6.0) + 8;
                labels.Add((p.X + half + 4, p.Y - 8, width, 16, (sel ? 100 : 0) + (named ? 40 : 10) + (m.Ours ? 5 : 8) + (m.Kind == BattleUnitKind.Aircraft ? 0 : 3)));
                labelled.Add(parts);
            }
            // ((10c, 2: "names never stack") The labels spread so that none overlaps; one with no room left hidden.)
            List<(double Dx, double Dy, bool Shown)> spread = BattleViewer.Spread(labels);
            for (int i = 0; i < labelled.Count; i++)
            {
                MarkParts parts = labelled[i];
                if (!spread[i].Shown)
                    continue;
                parts.Plate.Visibility = Visibility.Visible;
                At(parts.Plate, labels[i].X + spread[i].Dx, labels[i].Y + spread[i].Dy);
            }
            foreach (var (key, parts) in _parts)
                if (!seen.Contains(key))
                    parts.Icon.Visibility = parts.Plate.Visibility = parts.Mark.Visibility = parts.Brackets.Visibility = parts.Radar.Visibility = parts.Sam.Visibility = Visibility.Collapsed;
        }

        // Whether any of a mark's units is selected (a loop: no delegate a mark a tick).
        private static bool Holds(List<int> units, HashSet<int> selected)
        {
            foreach (int id in units)
                if (selected.Contains(id))
                    return true;
            return false;
        }

        private void Ring(Ellipse ring, bool on, Point c, double nm, Color color)
        {
            double r = nm * K;
            if (!on || nm <= 0 || r < 4 || r > 6 * Math.Max(W, H))
            {
                ring.Visibility = Visibility.Collapsed;
                return;
            }
            ring.Visibility = Visibility.Visible;
            ring.Width = ring.Height = (float)(2 * r);
            ring.Stroke = Brush(color);
            At(ring, c.X - r, c.Y - r);
        }

        // A mark's parts (made once, kept on their layers): the game's symbol through ViewerIcon.xaml (its own name scope: the style reads its
        // data through the element named UnitIcon), a plain ring only if the style isn't found, a unit's smaller than a group's; its mark,
        // label on a plate, brackets and rings.
        private MarkParts PartsOf(BattleViewer.Mark m)
        {
            var type = m.Kind == BattleUnitKind.Aircraft ? (m.Known && m.Helicopter ? MapVisualType.Helicopter : MapVisualType.Air)
                : m.Kind == BattleUnitKind.Submarine ? MapVisualType.Submarine
                : m.Kind == BattleUnitKind.Land ? (m.Known && m.Sam ? MapVisualType.SAM : MapVisualType.Installation) : MapVisualType.Surface;
            var posture = m.Ours ? _ourPosture : _theirPosture;
            if (_parts.TryGetValue(m.Key, out MarkParts made) && made.Icon.DataContext is PlotIcon old &&
                old.VisualType == type && old.VisualPosture == posture) return made;
            var data = new PlotIcon
            {
                VisualType = type, VisualPosture = posture,
                UnitColorBrush = m.Ours ? _ourBrush : _theirBrush,
            };
            if (made != null)
            {
                made.Icon.DataContext = data;
                return made;
            }
            FrameworkElement icon = _makeIcon?.Invoke() ?? XamlLoader.Load("ViewerIcon.xaml");
            icon.DataContext = data;
            icon.Visibility = Visibility.Collapsed;
            if (!m.Group)
            {
                // ((0.26, auto-resolve 10d E: aircraft closer together and smaller) An aircraft's half
                // a unit's.)
                float scale = (float)(m.Kind == BattleUnitKind.Aircraft ? BattleViewer.AirScale : BattleViewer.UnitScale);
                icon.RenderTransformOrigin = new Point(0.5f, 0.5f);
                icon.RenderTransform = new ScaleTransform(scale, scale);
            }
            icon.Loaded += (sender, args) =>
            {
                if (icon.FindName("UnitIcon") is ContentControl unitIcon && unitIcon.Style != null && icon.FindName("Fallback") is UIElement fallback)
                    fallback.Visibility = Visibility.Collapsed;
            };
            var label = new TextBlock { FontSize = 11, Foreground = Brush(LabelText), IsHitTestVisible = false };
            var parts = new MarkParts
            {
                Icon = icon,
                Label = label,
                Plate = new Border { Background = Brush(Plate), Padding = new Thickness(4, 1, 4, 1), Child = label, IsHitTestVisible = false, Visibility = Visibility.Collapsed },
                Mark = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brush(White), IsHitTestVisible = false, Visibility = Visibility.Collapsed },
                Brackets = new Rectangle { Width = 28, Height = 28, Stroke = Brush(Bright), StrokeThickness = 1.5f, IsHitTestVisible = false, Visibility = Visibility.Collapsed },
                Radar = new Ellipse { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed },
                Sam = new Ellipse { StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed },
            };
            _rings.Children.Add(parts.Radar);
            _rings.Children.Add(parts.Sam);
            _units.Children.Add(icon);
            _units.Children.Add(parts.Mark);
            _units.Children.Add(parts.Brackets);
            _labels.Children.Add(parts.Plate);
            _parts[m.Key] = parts;
            return parts;
        }

        private void Tracks(HashSet<int> selected)
        {
            // (A new band: last band's tracks gone, this band's made as they come.)
            if (_trackFrame != _viewer.Index)
            {
                _trackFrame = _viewer.Index;
                _tracks.Children.Clear();
                _trackParts.Clear();
            }
            // ((0.26, battle viewer: the schema) From and to the symbols as drawn (BattleViewer.Spot), so the hit's ring
            // is on its target's symbol.)
            double scale = Scale;
            // A slow guest can miss the last faded sample of a salvo.
            if (_guest != null)
                foreach (var old in _trackParts.Values)
                    old.Line.Visibility = old.Head.Visibility = old.CrossA.Visibility = old.CrossB.Visibility = old.Flash.Visibility = Visibility.Collapsed;
            foreach (BattleViewer.Track t in _viewer.Tracks())
            {
                var to = _viewer.Spot(t.To, scale);
                (double X, double Y)? from = t.Unseen ? (t.Compass >= 0 ? (t.FromX, t.FromY) : ((double, double)?)null) : _viewer.Spot(t.From, scale);
                bool live = t.Progress >= 0 && t.Progress <= 2.5 && to != null && from != null;
                if (!live && !_trackParts.ContainsKey(t.Salvo))
                    continue;
                TrackParts parts = TrackOf(t.Salvo);
                if (!live)
                {
                    parts.Line.Visibility = parts.Head.Visibility = parts.CrossA.Visibility = parts.CrossB.Visibility = parts.Flash.Visibility = Visibility.Collapsed;
                    continue;
                }
                Point b = ToScreen(to.Value.X, to.Value.Y), a = ToScreen(from.Value.X, from.Value.Y);
                bool lit = selected.Count == 0 || selected.Contains(t.From) && !t.Unseen || selected.Contains(t.To);
                double fade = t.Progress <= 1 ? 1 : Math.Max(0, 1 - (t.Progress - 1) / 1.5);
                double alpha = fade * (lit ? 1 : 0.35);
                Color c = selected.Count > 0 && lit ? Bright : t.Ours ? Ours : Theirs;
                double p = Math.Min(1, t.Progress);
                Point head = new Point((float)(a.X + (b.X - a.X) * p), (float)(a.Y + (b.Y - a.Y) * p));
                parts.Line.Visibility = Visibility.Visible;
                (parts.Line.X1, parts.Line.Y1, parts.Line.X2, parts.Line.Y2) = (a.X, a.Y, head.X, head.Y);
                parts.Line.Stroke = Brush(Alpha(c, alpha * 0.85));
                parts.Line.StrokeThickness = t.Phase == LogPhase.Gun ? 1 : 1.5f;
                bool flying = t.Progress < 1;
                parts.Head.Visibility = flying ? Visibility.Visible : Visibility.Collapsed;
                if (flying)
                {
                    parts.Head.Fill = Brush(Alpha(c, alpha));
                    At(parts.Head, head.X - 2.5, head.Y - 2.5);
                }
                // (Arrived: a cross on the track for the rounds stopped, a ring on the target for the hits.)
                bool cross = !flying && t.Stopped > 0;
                parts.CrossA.Visibility = parts.CrossB.Visibility = cross ? Visibility.Visible : Visibility.Collapsed;
                if (cross)
                {
                    Point x = new Point(a.X + (b.X - a.X) * 0.85f, a.Y + (b.Y - a.Y) * 0.85f);
                    SolidColorBrush white = Brush(Alpha(White, alpha));
                    (parts.CrossA.X1, parts.CrossA.Y1, parts.CrossA.X2, parts.CrossA.Y2) = (x.X - 4, x.Y - 4, x.X + 4, x.Y + 4);
                    (parts.CrossB.X1, parts.CrossB.Y1, parts.CrossB.X2, parts.CrossB.Y2) = (x.X - 4, x.Y + 4, x.X + 4, x.Y - 4);
                    parts.CrossA.Stroke = parts.CrossB.Stroke = white;
                }
                bool flash = !flying && t.Hits > 0;
                parts.Flash.Visibility = flash ? Visibility.Visible : Visibility.Collapsed;
                if (flash)
                {
                    double r = 6 + 8 * Math.Min(1, t.Progress - 1);
                    parts.Flash.Width = parts.Flash.Height = (float)(2 * r);
                    parts.Flash.Stroke = Brush(Alpha(Color.FromArgb(255, 0xFF, 0xE0, 0x60), alpha));
                    At(parts.Flash, b.X - r, b.Y - r);
                }
            }
        }

        private TrackParts TrackOf(int salvo)
        {
            if (_trackParts.TryGetValue(salvo, out TrackParts made))
                return made;
            var parts = new TrackParts
            {
                Line = new Line { IsHitTestVisible = false },
                CrossA = new Line { StrokeThickness = 1.5f, IsHitTestVisible = false },
                CrossB = new Line { StrokeThickness = 1.5f, IsHitTestVisible = false },
                Head = new Ellipse { Width = 5, Height = 5, IsHitTestVisible = false },
                Flash = new Ellipse { StrokeThickness = 2, IsHitTestVisible = false },
            };
            foreach (UIElement e in new UIElement[] { parts.Line, parts.Head, parts.CrossA, parts.CrossB, parts.Flash })
                _tracks.Children.Add(e);
            _trackParts[salvo] = parts;
            return parts;
        }

        // A bar of a round distance, bottom left (the grid's spacing: a cell the bar); a north mark, top left.
        private void ScaleBar()
        {
            double nm = _gridStep > 0 ? _gridStep : BattleViewer.GridStep(_span);
            float length = (float)(nm * K), x = 14, y = (float)H - 16;
            (_barLine.X1, _barLine.Y1, _barLine.X2, _barLine.Y2) = (x, y, x + length, y);
            (_barLeft.X1, _barLeft.Y1, _barLeft.X2, _barLeft.Y2) = (x, y - 4, x, y + 4);
            (_barRight.X1, _barRight.Y1, _barRight.X2, _barRight.Y2) = (x + length, y - 4, x + length, y + 4);
            string text = $"{nm:0.#} nm";
            if (_barText.Text != text)
                _barText.Text = text;
            At(_barText, x + length + 6, y - 8);
            (_north.X1, _north.Y1, _north.X2, _north.Y2) = (18f, 34f, 18f, 18f);
            At(_northText, 13, 2);
        }

        // --- The player's hand ------------------------------------------------------------------------------------------------------

        // The mark under the point (within 14 px), or none.
        private BattleViewer.Mark MarkAt(Point p)
        {
            BattleViewer.Mark best = null;
            double bestD = 14;
            foreach (var (mark, at) in _drawn)
            {
                double d = Math.Sqrt((at.X - p.X) * (at.X - p.X) + (at.Y - p.Y) * (at.Y - p.Y));
                if (d < bestD || Math.Abs(d - bestD) < 1e-6 && best != null && mark.Group && !best.Group)
                {
                    bestD = d;
                    best = mark;
                }
            }
            return best;
        }

        private void OnDown(object sender, MouseButtonEventArgs args)
        {
            Point p = args.GetPosition(_canvas);
            _dragging = _canvas.CaptureMouse();
            _dragged = false;
            _dragFrom = p;
            _dragCx = _cx;
            _dragCy = _cy;
            args.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs args)
        {
            if (!_dragging)
                return;
            Point p = args.GetPosition(_canvas);
            if (!_dragged && Math.Abs(p.X - _dragFrom.X) + Math.Abs(p.Y - _dragFrom.Y) < 4)
                return;
            _dragged = true;
            Automatic = false;
            _cx = _dragCx - (p.X - _dragFrom.X) / K;
            _cy = _dragCy + (p.Y - _dragFrom.Y) / K;
            args.Handled = true;
        }

        private void OnUp(object sender, MouseButtonEventArgs args)
        {
            if (!_dragging)
                return;
            _dragging = false;
            _canvas.ReleaseMouseCapture();
            args.Handled = true;
            if (_dragged)
                return;
            // (A click, not a drag: a group's symbol selects its row (framed into its formation), a unit's the unit; empty sea clears.)
            BattleViewer.Mark mark = MarkAt(args.GetPosition(_canvas));
            if (mark == null)
                _viewer.ClearSelection();
            // ((Ships always spread) A group's leader selects its row first, the ship itself on a second click.)
            else if (mark.Group || mark.Leads && _viewer.SelectedRow != mark.Row)
                _viewer.SelectRow(mark.Row);
            else
                _viewer.Select(mark.LogId);
            if (_guest != null) _guest.Refresh(); else _model.Refresh();
        }

        private void OnWheel(object sender, MouseWheelEventArgs args)
        {
            Point p = args.GetPosition(_canvas);
            double x = _cx + (p.X - W / 2) / K, y = _cy - (p.Y - H / 2) / K;
            double factor = args.Delta > 0 ? 1 / 1.25 : 1.25;
            _span = Math.Max(BattleViewer.MinViewNm / 2, Math.Min(BattleViewer.MaxViewNm * 2, _span * factor));
            // (The point under the cursor stays under it.)
            _cx = x - (p.X - W / 2) / K;
            _cy = y + (p.Y - H / 2) / K;
            Automatic = false;
            args.Handled = true;
        }
    }

    // What the game's UnitIcons style reads: a unit's kind of symbol, its side's posture and, since game 0.9, its palette (as DeployGroup gives them).
    public sealed class PlotIcon
    {
        public MapVisualType VisualType { get; internal set; }
        public MapVisualPosture VisualPosture { get; internal set; }
        // (Game 0.9) What the game's UnitIcons style now colours a symbol by (Kit/IconPalette); UnitColorBrush is still the name's ink.
        public MapUnitPalette UnitPalette => IconPalette.Of(VisualPosture);
        public Brush UnitColorBrush { get; internal set; }
        public Visibility SelectionVisibility => Visibility.Collapsed;
    }
}
