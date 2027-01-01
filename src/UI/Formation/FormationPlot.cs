using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Formation
{
    // The formation editor's plot (drawn in code on the view's "Plot" canvas, on a change only: nothing per frame): three range rings with their
    // ranges, the leader in the middle with its course up, each ship a symbol with its name (without its prefix; the rows have it whole). Pressing
    // an escort and dragging it moves its station (to 0.1 nm); releasing sets it.
    // ((Rework Q4.2) Symbols, the shared brushes, and labels that step aside: each takes the first free
    // place round its symbol (LabelPlaces), never over another label, a symbol or a ring's range, never off the plot.)
    internal sealed class FormationPlot
    {
        private const double Size = 400, Margin = 18;
        // A symbol, a triangle pointing up, its station at the point (Half, Above) of its 16 x 12 box.
        private const double Half = 8, Above = 8, SymbolHeight = 12;
        private const int Rings = 3;
        private static readonly Geometry Triangle = Geometry.Parse("M 0,12 L 8,0 L 16,12 Z");

        private sealed class Escort
        {
            public Hull Ship;
            public Path Symbol;
            public TextBlock Label;
            // Where its label is from its station.
            public double LabelX, LabelY;
        }

        private readonly Canvas _canvas;
        private readonly FormationViewModel _model;
        private readonly List<Escort> _escorts = new List<Escort>();
        private int _dragging = -1;
        private Point _pressed;
        private string _drawnFormation;
        private Core.Multiplayer.FormationEdit _edit;

        private readonly Func<(bool Covered, int Generation)> _overlay;
        private int _panel;

        public FormationPlot(Canvas canvas, FormationViewModel model, Func<(bool Covered, int Generation)> overlay = null)
        {
            _overlay = overlay;
            _canvas = canvas;
            _model = model;
            _canvas.Width = _canvas.Height = (float)Size;
            _canvas.Background = Brushes.Transparent;
            _model.Redraw += Draw;
            _canvas.MouseLeftButtonDown += OnDown;
            _canvas.MouseMove += OnMove;
            _canvas.MouseLeftButtonUp += OnUp;
            _canvas.LostMouseCapture += (sender, args) =>
            {
                bool cancelled = _dragging >= 0;
                _dragging = -1;
                _edit = null;
                if (cancelled) Draw();
            };
            Draw();
        }

        private static double Center => Size / 2;
        private static double Radius => Size / 2 - Margin;
        private double PixelsPerNm => Radius / _model.Scale;

        private Brush Shared(string key) => _canvas.TryFindResource(key) as Brush;

        private Point ToPoint(Station station)
        {
            double x = station.Right * PixelsPerNm, y = -station.Ahead * PixelsPerNm;
            double r = Math.Sqrt(x * x + y * y);
            // Stations beyond the scale on its edge.
            if (r > Radius)
            {
                x *= Radius / r;
                y *= Radius / r;
            }
            return new Point((float)(Center + x), (float)(Center + y));
        }

        private Station ToStation(Point p) => new Station
        {
            Right = Math.Round((p.X - Center) / PixelsPerNm, 1),
            Ahead = Math.Round(-(p.Y - Center) / PixelsPerNm, 1),
        };

        private void Draw()
        {
            // (0.25, audit F44) Drawn again mid-drag (the group's ships changed under it: FormationViewModel.Update), the drag is off:
            // its dot is gone, and its index may be another ship's now.
            if (_dragging >= 0)
            {
                _dragging = -1;
                _canvas.ReleaseMouseCapture();
            }
            _canvas.Children.Clear();
            _escorts.Clear();
            Brush ring = Shared("Brush.BarTrack"), ink = Shared("Brush.HeadInk"), leader = Shared("Brush.Chosen"), ours = Shared("Brush.Ours");

            var taken = new List<LabelBox>();
            for (int i = 1; i <= Rings; i++)
            {
                double r = Radius * i / Rings;
                Add(new Ellipse { Width = (float)(2 * r), Height = (float)(2 * r), Stroke = ring, StrokeThickness = 1 }, Center - r, Center - r);
                // (Its range inside the ring, right-aligned to it: outside, the last one ran off the plot.)
                double left = Center + r - RangeWidth - 4;
                Add(new TextBlock { Text = $"{_model.Scale * i / Rings:0.#} nm", FontSize = 11, Foreground = ink, Width = (float)RangeWidth, TextAlignment = TextAlignment.Right, IsHitTestVisible = false },
                    left, Center - LabelHeight);
                taken.Add(new LabelBox(left, Center - LabelHeight, RangeWidth, LabelHeight));
            }
            // The leader's course: up.
            Add(new Rectangle { Width = 1.5f, Height = (float)(Center - Margin), Fill = leader, IsHitTestVisible = false }, Center - 0.75, Margin);
            var course = new TextBlock { Text = "course", FontSize = 11, Foreground = leader, IsHitTestVisible = false };
            Add(course, Center + 6, Margin - 6);
            taken.Add(new LabelBox(Center + 6, Margin - 6, WidthOf(course), LabelHeight));

            TaskForce taskForce = _model.TaskForce;
            _drawnFormation = _model.DrawnFormation();
            var points = new Point[taskForce.Ships.Count];
            var widths = new double[points.Length];
            var labels = new TextBlock[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                Hull ship = taskForce.Ships[i];
                Point p = points[i] = ToPoint(Formations.StationOf(taskForce, i));
                Path symbol = Symbol(i == 0 ? leader : ours);
                Add(symbol, p.X - Half, p.Y - Above);
                labels[i] = new TextBlock { Text = LabelOf(ship.Name), FontSize = 12, IsHitTestVisible = false };
                Add(labels[i], 0, 0);
                widths[i] = WidthOf(labels[i]);
                if (i > 0)
                    _escorts.Add(new Escort { Ship = ship, Symbol = symbol, Label = labels[i] });
            }
            LabelBox[] places = LabelPlaces(points, widths, taken, Size);
            for (int i = 0; i < points.Length; i++)
            {
                Canvas.SetLeft(labels[i], (float)places[i].Left);
                Canvas.SetTop(labels[i], (float)places[i].Top);
                if (i > 0)
                {
                    _escorts[i - 1].LabelX = places[i].Left - points[i].X;
                    _escorts[i - 1].LabelY = places[i].Top - points[i].Y;
                }
            }
        }

        private static Path Symbol(Brush fill) => new Path { Data = Triangle, Fill = fill, Width = (float)(2 * Half), Height = (float)SymbolHeight, IsHitTestVisible = false };

        // ((Rework Q4.2) "USS Iowa": "Iowa"; "Kirov" as it is.)
        internal static string LabelOf(string name)
        {
            name = (name ?? "").Trim();
            int space = name.IndexOf(' ');
            if (space < 2 || space > 5)
                return name;
            for (int i = 0; i < space; i++)
                if (!char.IsUpper(name[i]))
                    return name;
            return name.Substring(space + 1);
        }

        // --- The labels ------------------------------------------------------------------------------------------------------------

        internal readonly struct LabelBox
        {
            public readonly double Left, Top, Width, Height;

            public LabelBox(double left, double top, double width, double height)
            {
                Left = left;
                Top = top;
                Width = width;
                Height = height;
            }

            public bool Overlaps(LabelBox other) =>
                Left < other.Left + other.Width && other.Left < Left + Width && Top < other.Top + other.Height && other.Top < Top + Height;
        }

        internal const double LabelHeight = 15;
        private const double RangeWidth = 44, Step = 14;

        // A text on the plot as wide as it is; round Roboto while nothing is laid out yet.
        private static double WidthOf(TextBlock text)
        {
            text.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            return text.DesiredSize.Width > 0 ? text.DesiredSize.Width : 2 + 6.6 * text.Text.Length;
        }

        // The eight places round a symbol: right and left first.
        private static readonly (int X, int Y)[] Places = { (1, 0), (-1, 0), (0, -1), (0, 1), (1, -1), (1, 1), (-1, -1), (-1, 1) };

        // Each label's place, the leader's first: the first of the places round its symbol, nearest first, free of every symbol, of what is
        // `taken` and of the labels placed before it, and on the plot; none free (a screen packed at this scale), the one over the fewest things.
        internal static LabelBox[] LabelPlaces(IReadOnlyList<Point> points, IReadOnlyList<double> widths, List<LabelBox> taken, double size)
        {
            var obstacles = new List<LabelBox>(taken);
            foreach (Point p in points)
                obstacles.Add(new LabelBox(p.X - Half, p.Y - Above, 2 * Half, SymbolHeight));
            var result = new LabelBox[points.Count];
            for (int i = 0; i < result.Length; i++)
            {
                LabelBox best = default;
                int fewest = int.MaxValue;
                for (int far = 0; far < 5 && fewest > 0; far++)
                    foreach ((int x, int y) in Places)
                    {
                        LabelBox box = Round(points[i], widths[i], x, y, far);
                        if (box.Left < 1 || box.Top < 1 || box.Left + box.Width > size - 1 || box.Top + box.Height > size - 1)
                            continue;
                        int over = 0;
                        foreach (LabelBox other in obstacles)
                            if (box.Overlaps(other))
                                over++;
                        if (over < fewest)
                        {
                            fewest = over;
                            best = box;
                            if (over == 0)
                                break;
                        }
                    }
                result[i] = best;
                obstacles.Add(best);
            }
            return result;
        }

        private static LabelBox Round(Point p, double width, int x, int y, int far)
        {
            double away = far * Step;
            double left = x > 0 ? p.X + Half + 4 + away : x < 0 ? p.X - Half - 4 - away - width : p.X - width / 2;
            double top = y > 0 ? p.Y + SymbolHeight - Above + 2 + away : y < 0 ? p.Y - Above - 2 - away - LabelHeight : p.Y - LabelHeight / 2 - 2;
            return new LabelBox(left, top, width, LabelHeight);
        }

        // --- Dragging ------------------------------------------------------------------------------------------------------------------

        private void Add(UIElement element, double left, double top)
        {
            Canvas.SetLeft(element, (float)left);
            Canvas.SetTop(element, (float)top);
            _canvas.Children.Add(element);
        }

        private void OnDown(object sender, MouseButtonEventArgs args)
        {
            var overlay = _overlay?.Invoke() ?? default;
            if (overlay.Covered) { args.Handled = true; return; }
            _panel = overlay.Generation;
            Point p = args.GetPosition(_canvas);
            double best = 12;
            _dragging = -1;
            for (int i = 0; i < _escorts.Count; i++)
            {
                float x = Canvas.GetLeft(_escorts[i].Symbol) + (float)Half, y = Canvas.GetTop(_escorts[i].Symbol) + (float)Above;
                double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                if (d < best)
                {
                    best = d;
                    _dragging = i;
                }
            }
            if (_dragging >= 0 && _canvas.CaptureMouse())
            {
                _pressed = p;
                _edit = _model.BeginDrag(_escorts[_dragging].Ship, _drawnFormation);
                _escorts[_dragging].Symbol.Fill = Shared("Brush.Foreground.Highlight") ?? Shared("Brush.Chosen");
                args.Handled = true;
            }
            else
            {
                _dragging = -1;
            }
        }

        private void OnMove(object sender, MouseEventArgs args)
        {
            if (_dragging < 0)
                return;
            Point p = ToPoint(ToStation(args.GetPosition(_canvas)));
            Escort escort = _escorts[_dragging];
            Canvas.SetLeft(escort.Symbol, p.X - (float)Half);
            Canvas.SetTop(escort.Symbol, p.Y - (float)Above);
            Canvas.SetLeft(escort.Label, p.X + (float)escort.LabelX);
            Canvas.SetTop(escort.Label, p.Y + (float)escort.LabelY);
            args.Handled = true;
        }

        private void OnUp(object sender, MouseButtonEventArgs args)
        {
            if (_dragging < 0)
                return;
            var edit = _edit;
            Hull ship = _escorts[_dragging].Ship;
            Point released = args.GetPosition(_canvas);
            _dragging = -1;
            _canvas.ReleaseMouseCapture();
            args.Handled = true;
            // A click on a clipped symbol must not move its ship to the rim.
            double dx = released.X - _pressed.X, dy = released.Y - _pressed.Y;
            var overlay = _overlay?.Invoke() ?? default;
            if (overlay.Covered || overlay.Generation != _panel || dx * dx + dy * dy < 9)
            {
                Draw();
                return;
            }
            Station station = ToStation(released);
            // Beyond the scale's edge: as far as the scale goes, on that bearing.
            double range = Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead);
            if (range > _model.Scale)
                station = new Station { Right = Math.Round(station.Right * _model.Scale / range, 1), Ahead = Math.Round(station.Ahead * _model.Scale / range, 1) };
            _model.SetStation(ship, station, edit);
        }
    }
}
