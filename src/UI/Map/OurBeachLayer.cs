using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // ((1.0.1 package 7, item 8; its own layer) Our beachheads on the campaign map
    // (Core/Sim/OurBeachheads.Marks): a marker in the shape of the enemy's beachhead marker (EnemyBeachLayer) in the friendly blue (the square
    // #277DCD, black edge, the white landing glyph), "BEACHHEAD" in the base names' spaced capitals over a dark halo, and its status box (blue,
    // amber when its lane is strained or cut); once established, a dashed line over the beach from the port feeding it, in that port's lane's
    // colour as the lanes are drawn (blue secure, amber contested, orange interdicted; orange and crossed when it delivers nothing). Hovering the
    // marker or the line shows the tooltip; a click opens Fronts on its row. Baked as EnemyBeachLayer is: made again only when what the marks show
    // changed (OurBeachheads.Sign: a beachhead's port, state or rounded value), moved with the map by the map's own panels, nothing per frame;
    // the unloading countdown's text alone told again on a new clock minute.
    // ((1.0.3, C4, variant B) Our supply harbours on the same layer, the same marker with the same landing glyph,
    // labelled "SUPPLY HARBOUR" (OurBeachMark.Label, Core/Sim/OurBeachheads.HarbourMarkOf); box, line, colours and tooltip as a beachhead's.)
    internal sealed class OurBeachLayer
    {
        // (The layer's colours.)
        private static readonly SolidColorBrush Square = new SolidColorBrush(Color.FromArgb(255, 0x27, 0x7D, 0xCD));
        private static readonly SolidColorBrush Black = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
        private static readonly SolidColorBrush White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        private static readonly SolidColorBrush Name = new SolidColorBrush(Color.FromArgb(255, 0xDC, 0xE9, 0xFB));
        private static readonly SolidColorBrush Halo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30));
        private static readonly SolidColorBrush BoxBlue = new SolidColorBrush(Color.FromArgb(235, 0x2E, 0x6E, 0x9E));
        private static readonly SolidColorBrush BoxAmber = new SolidColorBrush(Color.FromArgb(235, 0x8A, 0x5A, 0x00));
        private static readonly SolidColorBrush LineBlue = new SolidColorBrush(Color.FromArgb(255, 0x7F, 0xB8, 0xFF));
        private static readonly SolidColorBrush LineAmber = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xC0, 0x50));
        private static readonly SolidColorBrush LineOrange = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x80, 0x30));
        // (The landing glyph on the 21-unit square, as the enemy's.)
        private const string HullData = "M 4,14 L 17,14 L 14.5,17.5 L 6.5,17.5 Z", ArrowData = "M 10.5,3.5 L 10.5,11.5 M 7,7 L 10.5,3.5 L 14,7";
        private const string CrossData = "M 0,0 L 8,8 M 8,0 L 0,8";
        // (Its line's state, not its exact quality, is sampled this often: the layer rebuilt only when what it shows changed.)
        private const int SampleMinutes = 10;

        private sealed class Drawn
        {
            public OurBeachMark Mark;
            public TextBlock BoxText;
        }

        private readonly CampaignSim _sim;
        private readonly Action<string> _open;
        private readonly ViewSignature _structure = new ViewSignature(), _sample = new ViewSignature(), _shown = new ViewSignature(), _minute = new ViewSignature();
        private readonly List<Drawn> _drawn = new List<Drawn>();
        private Grid _root;
        private Canvas _shapes;
        private MapPanel _panel;

        // `open`: a marker clicked, its Fronts row's key (CampaignUI: the Fronts window opened on it).
        public OurBeachLayer(CampaignSim sim, Action<string> open)
        {
            _sim = sim;
            _open = open;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid();
            // (Hit-testable for the lines' tooltips only: the canvas itself has no background.)
            _shapes = new Canvas();
            _panel = MapBinding.Bind(new MapPanel());
            _root.Children.Add(_shapes);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
            _structure.Reset();
            _sample.Reset();
            _shown.Reset();
            _minute.Reset();
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _drawn.Clear();
        }

        // (CampaignUI's throttled tick) Made again only when what the marks show changed; the countdowns on a new clock minute.
        public void Refresh()
        {
            if (_root == null)
                return;
            MapBase map = _panel.ParentMap;
            if (map == null)
                return;
            Core.State.CampaignState state = _sim.State;
            LandFronts fronts = _sim.Fronts;
            bool on = !Hidden && fronts?.On == true;
            ViewSignature s = _structure.Begin().Add(on).Add(_sim.GuestBeachRevision);
            if (on)
            {
                s.Add(fronts.OwnerVersion);
                List<Core.State.Beachhead> heads = state.Fronts.Beachheads;
                s.Add(heads.Count);
                // ((1.0.3, C4) A supply harbour's too: its LandedAt moves as its group begins unloading (shown from then), and as it is set up.)
                for (int i = 0; i < heads.Count; i++)
                    s.Add(heads[i].CellId?.GetHashCode() ?? 0).Add(heads[i].SideId?.GetHashCode() ?? 0).Add(heads[i].Established).Add(heads[i].Harbour)
                        .Add(heads[i].Harbour ? heads[i].LandedAt.Ticks / TimeSpan.TicksPerMinute : 0L);
            }
            // (What the inputs above do not hold (its port's lane, the unloading time) is sampled every SampleMinutes: the marks worked out again
            // then, and the layer rebuilt only when what they show changed, never on the clock alone.)
            bool inputs = s.Changed();
            bool sample = _sample.Begin().Add(state.Now.Ticks / (TimeSpan.TicksPerMinute * SampleMinutes)).Changed();
            if (inputs || (on && sample))
            {
                List<OurBeachMark> marks = on ? _sim.GuestBeaches ?? OurBeachheads.Marks(_sim, state.PlayerSideId) : new List<OurBeachMark>();
                ViewSignature shown = _shown.Begin();
                OurBeachheads.Sign(shown, marks);
                if (shown.Changed())
                {
                    Build(marks, map);
                    _minute.Begin().Add(state.Now.Ticks / TimeSpan.TicksPerMinute).Changed();
                    return;
                }
            }
            if (_drawn.Count == 0 || !_minute.Begin().Add(state.Now.Ticks / TimeSpan.TicksPerMinute).Changed())
                return;
            // (Only an unloading one's box counts down.)
            foreach (Drawn d in _drawn)
                if (d.Mark.State == OurBeachState.Unloading && d.Mark.Unloads is DateTime until)
                    d.BoxText.Text = $"Unloading until {TimeText.Countdown(state.Now, Math.Max(0, (until - state.Now).TotalHours))}";
        }

        private void Build(List<OurBeachMark> marks, MapBase map)
        {
            _panel.Children.Clear();
            _shapes.Children.Clear();
            _drawn.Clear();
            foreach (OurBeachMark mark in marks)
            {
                string tip = $"{mark.Name}{System.Environment.NewLine}{mark.Tip.Replace("\n", System.Environment.NewLine)}";
                // The line over the beach from the port feeding it.
                if (mark.From is GeoPoint from)
                {
                    bool cut = mark.State == OurBeachState.Cut;
                    SolidColorBrush ink = cut || mark.Lane == LaneCondition.Interdicted ? LineOrange : mark.Lane == LaneCondition.Contested ? LineAmber : LineBlue;
                    var line = MapBinding.Bind(new MapPolyline { Stroke = ink, StrokeThickness = 2, StrokeDashArray = cut ? "1,1.5" : "2.5,2", ToolTip = tip });
                    line.ParentMap = map;
                    line.Locations = new[] { GameGeo.PositionAlong(mark.At, from), GameGeo.PositionAlong(mark.At, mark.At) };
                    _shapes.Children.Add(line);
                    // (Cut: crossed at its middle.)
                    if (cut)
                    {
                        var cross = new Path { Data = Geometry.Parse(CrossData), Stroke = LineOrange, StrokeThickness = 1.6f, Width = 8, Height = 8, IsHitTestVisible = false,
                                               RenderTransform = new TranslateTransform { X = -4, Y = -4 } };
                        MapPanel.SetLocation(cross, GameGeo.Location(GeoPoint.Midpoint(from, mark.At)));
                        _panel.Children.Add(cross);
                    }
                }
                _panel.Children.Add(Marker(mark, tip, out TextBlock boxText));
                _drawn.Add(new Drawn { Mark = mark, BoxText = boxText });
            }
        }

        // The marker: the square with its glyph, the name, the status box under it; the square's centre on the beachhead.
        private FrameworkElement Marker(OurBeachMark mark, string tip, out TextBlock boxText)
        {
            var glyph = new Grid { Width = 21, Height = 21 };
            glyph.Children.Add(new Border { Background = Square, BorderBrush = Black, BorderThickness = new Thickness(1) });
            glyph.Children.Add(new Path { Data = Geometry.Parse(HullData), Fill = White, Width = 21, Height = 21 });
            glyph.Children.Add(new Path { Data = Geometry.Parse(ArrowData), Stroke = White, StrokeThickness = 1.8f, Width = 21, Height = 21 });
            var label = MapLabels.Sized(new TextBlock
            {
                Text = mark.Label, FontWeight = FontWeight.Medium, CharacterSpacing = (int)MapLabelSet.BaseNameSpacing, Foreground = Name, Stroke = Halo, StrokeThickness = 3,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0),
            }, (float)MapLabelSet.BaseMinorNameSize);
            boxText = new TextBlock { Text = mark.Box, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = White, Margin = new Thickness(4, 0, 4, 1) };
            var box = new Border
            {
                Child = boxText, Background = mark.State == OurBeachState.Strained || mark.State == OurBeachState.Cut ? BoxAmber : BoxBlue,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0),
            };
            var root = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform { Y = -10.5f },
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ToolTip = tip,
            };
            root.Children.Add(glyph);
            root.Children.Add(label);
            root.Children.Add(box);
            MapPanel.SetLocation(root, GameGeo.Location(mark.At));
            string key = mark.Key;
            root.MouseLeftButtonDown += (sender, args) =>
            {
                if (DrawingTools.InUse)
                    return;
                try
                {
                    _open?.Invoke(key);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Our beachhead {key}: {e}");
                }
                args.Handled = true;
            };
            return root;
        }
    }
}
