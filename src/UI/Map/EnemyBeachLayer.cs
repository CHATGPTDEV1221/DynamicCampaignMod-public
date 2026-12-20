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
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;
using MapPolygon = MapControl.MapPolygon;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework P7, package U) The enemy's beachheads on the campaign map, as his side has seen them
    // (Core/Sim/EnemyBeachheads.Marks: under the fog only where the land map shows him the cell): a marker in the enemy base marker's style (the
    // hostile red square, black edge, a white landing glyph), its name ("ENEMY LANDING" / "ENEMY BEACHHEAD") in the base names' spaced capitals
    // and pale red over a dark halo, and its status box in the hold box's style (BaseLayer's countdown: bold white on the alert red, amber when
    // it starves): "Battle for the beach", "Unloading until 06:00Z (4 h 40 min)", "Pushes for <port>" with a dashed line to the port, "Holds the
    // beach", "No supply: starving"; the cell it holds tinted the hostile light red with its edge; the game's tooltip (its name, then what is
    // known of it). A click opens Fronts on its row. Baked: made only when the marks change (their signature), moved with the map by the map's
    // own panels (geographic locations), nothing per frame; the unloading countdown's text alone told again on a new clock minute.
    internal sealed class EnemyBeachLayer
    {
        // (The #C82828 square, #FF8080 cell and line; the box the hold's alert red, the amber of a starving pocket.)
        private static readonly SolidColorBrush Square = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0x28, 0x28));
        private static readonly SolidColorBrush Black = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
        private static readonly SolidColorBrush White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        private static readonly SolidColorBrush Name = new SolidColorBrush(Color.FromArgb(255, 0xF1, 0xD9, 0xD6));
        private static readonly SolidColorBrush Halo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30));
        private static readonly SolidColorBrush BoxRed = new SolidColorBrush(Color.FromArgb(230, 0xC0, 0x30, 0x30));
        private static readonly SolidColorBrush BoxAmber = new SolidColorBrush(Color.FromArgb(235, 0x8A, 0x5A, 0x00));
        private static readonly SolidColorBrush Light = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x80, 0x80));
        private static readonly SolidColorBrush Tint = new SolidColorBrush(Color.FromArgb(97, 0xFF, 0x80, 0x80));
        // (The landing glyph on the 21-unit square: a hull and an arrow up the beach.)
        private const string HullData = "M 4,14 L 17,14 L 14.5,17.5 L 6.5,17.5 Z", ArrowData = "M 10.5,3.5 L 10.5,11.5 M 7,7 L 10.5,3.5 L 14,7";
        private const int RecceMinutes = 10;

        private sealed class Drawn
        {
            public EnemyBeachMark Mark;
            public FrameworkElement Root;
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
        public EnemyBeachLayer(CampaignSim sim, Action<string> open)
        {
            _sim = sim;
            _open = open;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid();
            _shapes = new Canvas { IsHitTestVisible = false };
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

        // (CampaignUI's throttled tick) Made again only when what the marks read changed; the countdowns on a new clock minute.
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
                s.Add(state.Definition.fogOfWar).Add(fronts.OwnerVersion).Add(state.PendingEngagement?.Id ?? 0);
                List<Core.State.Beachhead> heads = state.Fronts.Beachheads;
                s.Add(heads.Count);
                for (int i = 0; i < heads.Count; i++)
                    s.Add(heads[i].CellId?.GetHashCode() ?? 0).Add(heads[i].SideId?.GetHashCode() ?? 0).Add(heads[i].Established).Add(heads[i].HoldOnly).Add(heads[i].Aim?.GetHashCode() ?? 0);
            }
            // (What the inputs above do not hold (his recce moving, a line over the beach cut, the landing ships' unloading
            // time) is sampled every RecceMinutes: the marks are worked out again then, and the layer rebuilt only when what they show changed
            // (EnemyBeachheads.Sign), never on the clock alone.)
            bool inputs = s.Changed();
            bool sample = _sample.Begin().Add(state.Now.Ticks / (TimeSpan.TicksPerMinute * RecceMinutes)).Changed();
            if (inputs || (on && sample))
            {
                List<EnemyBeachMark> marks = on ? _sim.GuestEnemyBeaches ?? EnemyBeachheads.Marks(_sim, state.PlayerSideId, _sim.Detection.RecceOf(state.PlayerSideId)) : new List<EnemyBeachMark>();
                ViewSignature shown = _shown.Begin();
                EnemyBeachheads.Sign(shown, marks);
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
                if (d.Mark.State == EnemyBeachState.Unloading && state.Fronts.Beachheads.FirstOrDefault(h => h.CellId == d.Mark.CellId && h.SideId == SideOf(d.Mark)) is Core.State.Beachhead head)
                {
                    double hours = Math.Max(0, (EnemyBeachheads.UnloadedAt(state, head) - state.Now).TotalHours);
                    d.BoxText.Text = $"Unloading until {TimeText.Countdown(state.Now, hours)}";
                }
        }

        private string SideOf(EnemyBeachMark mark) =>
            _sim.State.Fronts.Beachheads.FirstOrDefault(h => h.CellId == mark.CellId && !_sim.State.IsPlayerSide(h.SideId))?.SideId;

        private void Build(List<EnemyBeachMark> marks, MapBase map)
        {
            _panel.Children.Clear();
            _shapes.Children.Clear();
            _drawn.Clear();
            foreach (EnemyBeachMark mark in marks)
            {
                // The cell it holds, tinted (none for the battle for the beach: the cell is still ours).
                if (mark.State != EnemyBeachState.Battle && _sim.Fronts.Map.Cell(mark.CellId) is LandCell cell)
                {
                    var tint = MapBinding.Bind(new MapPolygon { Fill = Tint, Stroke = Light, StrokeThickness = 2, IsHitTestVisible = false });
                    tint.ParentMap = map;
                    // ((Globe map, package 3) Arrays, not Lists: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
                    tint.Locations = HexOf(cell).Select(p => GameGeo.PositionAlong(cell.Centre, p)).ToArray();
                    _shapes.Children.Add(tint);
                }
                // The port it pushes for: a dashed line to it.
                if (mark.AimAt is GeoPoint aim)
                {
                    var line = MapBinding.Bind(new MapPolyline { Stroke = Light, StrokeThickness = 2, StrokeDashArray = "2.5,2", IsHitTestVisible = false });
                    line.ParentMap = map;
                    line.Locations = new[] { GameGeo.PositionAlong(mark.At, mark.At), GameGeo.PositionAlong(mark.At, aim) };
                    _shapes.Children.Add(line);
                }
                Drawn drawn = Marker(mark);
                _panel.Children.Add(drawn.Root);
                _drawn.Add(drawn);
            }
        }

        // The marker: the square with its glyph, the name, the status box under it; centred on the beachhead, the square on the point.
        private Drawn Marker(EnemyBeachMark mark)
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
            var boxText = new TextBlock { Text = mark.Box, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = White, Margin = new Thickness(4, 0, 4, 1) };
            var box = new Border
            {
                Child = boxText, Background = mark.Amber ? BoxAmber : BoxRed, BorderBrush = Black, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0),
            };
            var root = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
                // (The square's centre on the point.)
                RenderTransform = new TranslateTransform { Y = -10.5f },
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ToolTip = $"{mark.Name}{System.Environment.NewLine}{mark.Tip}",
            };
            root.Children.Add(glyph);
            root.Children.Add(label);
            root.Children.Add(box);
            MapPanel.SetLocation(root, GameGeo.Location(mark.At));
            string key = mark.Key;
            root.MouseLeftButtonDown += (sender, args) =>
            {
                if (DrawingTools.InUse || mark.State == EnemyBeachState.Battle)
                    return;
                try
                {
                    _open?.Invoke(key);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Enemy beachhead {key}: {e}");
                }
                args.Handled = true;
            };
            return new Drawn { Mark = mark, Root = root, BoxText = boxText };
        }

        // A cell's hex (pointy-top, LandGrid.CellKm between centres) round its centre, on the land map's projection.
        private IEnumerable<GeoPoint> HexOf(LandCell cell)
        {
            LandGrid grid = _sim.Fronts.Map.Grid;
            var (x, y) = grid.ToXY(cell.Centre.Lat, cell.Centre.Lon);
            double size = LandGrid.CellKm / Math.Sqrt(3);
            for (int k = 0; k < 6; k++)
            {
                double a = Math.PI / 180 * (60 * k + 30);
                GeoPoint p = grid.ToGeo(x + size * Math.Cos(a), y + size * Math.Sin(a));
                yield return new GeoPoint(p.Lat, _sim.State.Definition.bounds.Continuous(p.Lon));
            }
        }
    }
}
