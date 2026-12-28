using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Viewer
{
    // The host runs the exchange and owns its clock. The guest renders the same
    // public rows, plot marks and events using the campaign's BattleViewer.xaml.
    public sealed class GuestBattleViewer : ViewModel
    {
        private sealed class Picture
        {
            public string Title, Why, Context, Legend, Ours, Enemy, Tone, FriendlyNation, EnemyNation;
            public bool Hold, Fight, Breaking;
            public List<Figure> Figures;
            public List<Column> Columns;
            public List<Row> Rows;
            public List<News> Events, Salvos;
            public List<Symbol> Marks;
            public double X, Y, Span;
        }
        private sealed class Figure { public string Key, Value, Sub, Tip; public bool Warn; }
        private sealed class Column { public string Title, Note, Tip; public bool Fought; }
        private sealed class Cell { public string Text, State, Tip; }
        private sealed class Segment { public double Width, Fill; public string State, Tip; }
        private sealed class News { public string Heading, Title, Tone; public List<string> Details; public bool Flying; }
        private sealed class Symbol { public double X, Y; public bool Ours; public string Label; }
        private sealed class Row
        {
            public int FriendlyId;
            public BattleViewer.Card Card;
            public string Leader, Radar, HoldText, BreakText, BreakTip, HoldTip;
            public bool Ours, RadarOn, BreakEnabled, Holding;
            public List<Segment> Parts;
            public List<Cell> Cells;
            public List<Row> Members;
        }

        internal static string Capture(BattleViewerViewModel vm)
        {
            var v = vm.Viewer;
            Row Copy(RowItem r) => new Row
            {
                Card = v.CardFor(r.DisplayId),
                Leader = r.Leader, Ours = r.Ours, FriendlyId = r.Ours ? r.DisplayId : 0,
                Radar = r.RadarsVisibility == Visibility.Visible ? r.RadarsText : null, RadarOn = r.RadarsOn,
                BreakText = r.BreakOffVisibility == Visibility.Visible ? r.BreakOffText : null, BreakTip = r.BreakOffTip,
                BreakEnabled = r.BreakOffEnabled, Holding = r.HoldOn, HoldTip = r.HoldTip,
                HoldText = r.HoldVisibility == Visibility.Visible ? r.HoldText : null,
                Cells = r.Cells.Select(c => new Cell { Text = c.Text, State = c.State, Tip = c.Tip }).ToList(),
                Parts = r.Segments.Select(s => new Segment { Width = s.Width, Fill = s.FillWidth, Tip = s.Tip, State = s.State }).ToList(),
                Members = r.Members.Select(Copy).ToList()
            };
            var extent = v.Extent();
            var picture = new Picture
            {
                Title = vm.BannerTitle, Why = vm.BannerWhy, Context = vm.Context, Legend = vm.Legend, Tone = vm.Tone,
                FriendlyNation = vm.FriendlyNation, EnemyNation = vm.EnemyNation,
                Ours = vm.OurName, Enemy = vm.EnemyName, Hold = v.Holding, Fight = vm.FightToEnd, Breaking = v.Orders.BreakOffAll,
                X = extent.X, Y = extent.Y, Span = extent.Span,
                Figures = vm.Header.Kpis.Select(k => new Figure { Key = k.Key, Value = k.Value, Sub = k.Sub, Tip = k.Tip, Warn = k.Warn }).ToList(),
                Columns = vm.Columns.Select(c => new Column { Title = c.Title, Note = c.Note, Fought = c.Fought, Tip = c.Tip }).ToList(),
                Rows = vm.SharedRows().Select(Copy).ToList(),
                Marks = v.Marks().Select(m => new Symbol { X = m.X, Y = m.Y, Ours = m.Ours, Label = m.Label }).ToList(),
                Events = BattleViewerViewModel.Items(v.Feed(ignoreSelection: true), v.Columns()).Select(e =>
                    new News { Heading = e.Heading, Title = e.Title, Tone = e.Tone, Details = e.Details, Flying = e.Flying }).ToList(),
                Salvos = v.LogLines(ignoreSelection: true).Select(l => new News { Title = l.Text, Tone = l.Heading ? "Heading" : l.Ours ? "Ours" : "" }).ToList()
            };
            foreach (var t in v.Tracks())
            {
                var to = v.Spot(t.To);
                var from = t.Unseen ? (t.Compass >= 0 ? (t.FromX, t.FromY) : ((double,double)?)null) : v.Spot(t.From);
                if (from == null || to == null || t.Progress < 0 || t.Progress > 1) continue;
                picture.Marks.Add(new Symbol { Ours = t.Ours, Label = "·",
                    X = from.Value.Item1 + (to.Value.X - from.Value.Item1) * t.Progress,
                    Y = from.Value.Item2 + (to.Value.Y - from.Value.Item2) * t.Progress });
            }
            return MapBriefing.Compress(GuestProjection.Pack(picture));
        }

        internal static string Give(BattleViewerViewModel vm, Decision d)
        {
            if (vm.Viewer.Over) return CampaignDecisions.Changed;
            if (d.Kind == "viewer-fight")
            {
                if (!vm.BreakOffAllEnabled || vm.FightToEnd == d.On) return CampaignDecisions.Changed;
                vm.FightToEnd = d.On;
                return null;
            }
            if (d.Kind == "viewer-withdraw")
            {
                if (!vm.BreakOffAllEnabled || d.On != vm.FightToEnd) return CampaignDecisions.Changed;
                vm.BreakOffAllCommand.Execute(null);
                return null;
            }
            var row = vm.SharedRows().FirstOrDefault(r => r.Ours && r.DisplayId == d.Target && r.Leader == d.Text);
            if (row == null) return CampaignDecisions.Changed;
            var command = d.Kind switch
            {
                "viewer-radar" when row.RadarsVisibility == Visibility.Visible && row.RadarsOn != d.On => row.RadarsCommand,
                "viewer-hold" when row.HoldVisibility == Visibility.Visible && row.HoldOn != d.On => row.HoldCommand,
                "viewer-break" when row.BreakOffEnabled => row.BreakOffCommand,
                _ => null
            };
            if (command == null) return CampaignDecisions.Changed;
            command.Execute(null);
            return null;
        }

        private Picture _picture;
        private readonly CampaignSim _sim;
        private int _id;
        internal int Encounter => _id;
        private bool _showLog;
        private string _selected;
        private readonly HashSet<string> _expanded = new HashSet<string>();
        private Canvas _plot;
        private double _zoom = 1, _panX, _panY;
        private Point? _drag;
        private readonly List<TextBlock> _marks = new List<TextBlock>();
        private readonly IFleetPictures _pictures;
        private BattleViewer.Card _card;
        internal GuestBattleViewer(CampaignSim sim, IFleetPictures pictures)
        {
            _sim = sim;
            _pictures = pictures;
            AutoZoomCommand = Command("Fit battle", () =>
            {
                _zoom = 1;
                _panX = _panY = 0;
                OnChanged(nameof(AutoOn));
                Draw();
            });
            ReferenceCommand = Command("Unit reference", () =>
            {
                if (ReferenceVisibility == Visibility.Visible) _pictures.OpenReference(_card.UnitIni);
            });
            Tabs = new TabStrip(("Battle", "The host controls playback")).Items;
            BreakOffAllCommand = Command("Break off", () => Send("viewer-withdraw", on: _picture.Fight));
            ClearCommand = Command("Clear selection", () => Select(null));
            FeedSwitch = new List<SwitchChoice>
            {
                new SwitchChoice("Events", Command("Events", () => Switch(false)), on:true),
                new SwitchChoice("Salvos", Command("Salvos", () => Switch(true)))
            };
        }
        internal void Attach(Canvas plot)
        {
            _plot = plot;
            if (plot == null) return;
            plot.MouseWheel += (_, e) =>
            {
                _zoom = Math.Max(0.5, Math.Min(12, _zoom * (e.Delta > 0 ? 1.25 : 0.8)));
                OnChanged(nameof(AutoOn));
                Draw();
                e.Handled = true;
            };
            plot.MouseLeftButtonDown += (_, e) =>
            {
                if (plot.CaptureMouse()) _drag = e.GetPosition(plot);
            };
            plot.MouseMove += (_, e) =>
            {
                if (!(_drag is Point point)) return;
                var at = e.GetPosition(plot);
                _panX += at.X - point.X;
                _panY += at.Y - point.Y;
                _drag = at;
                OnChanged(nameof(AutoOn));
                Draw();
            };
            plot.MouseLeftButtonUp += (_, e) => { _drag = null; plot.ReleaseMouseCapture(); };
            plot.LostMouseCapture += (_, e) => _drag = null;
            Draw();
        }
        private void Send(string kind, int target = 0, string leader = null, bool on = false)
        {
            var error = _sim.Decide(new Decision { Kind = kind, Id = _id, Target = target, Text = leader, On = on });
            if (error != null) _sim.RemoteSeat?.Pending.Feedback.Refused("Battle order · " + error);
        }
        private void Select(string leader) { _selected = leader; BindRows(); }
        private void Switch(bool log)
        {
            _showLog = log;
            FeedSwitch[0].On = !log;
            FeedSwitch[1].On = log;
            foreach (var key in new[] { nameof(FeedTitle), nameof(LogVisibility), nameof(FeedVisibility), nameof(FeedEmptyVisibility) }) OnChanged(key);
        }

        internal void Apply(int id, string data)
        {
            _id = id;
            var p = _picture = MapBriefing.Read<Picture>(data);
            if (OurFlag == null && p.FriendlyNation != null) OurFlag = _pictures.Flag(p.FriendlyNation);
            if (EnemyFlag == null && p.EnemyNation != null) EnemyFlag = _pictures.Flag(p.EnemyNation);
            for (int i = 0; i < p.Figures.Count && i < Header.Kpis.Count; i++)
            {
                var k = p.Figures[i];
                Header[i].Fill(k.Key, k.Value, k.Sub, k.Warn, k.Tip);
            }
            Columns = p.Columns.Select(c => new ColumnItem { Title = c.Title, Note = c.Note, Tip = c.Tip, Fought = c.Fought }).ToList();
            FeedItems = p.Events.Select(e => new FeedItem { Heading = e.Heading, Title = e.Title, Tone = e.Tone,
                Flying = e.Flying, Details = e.Details }).ToList();
            LogLines = p.Salvos.Select(l => new LogLineItem { Text = l.Title, Kind = l.Tone, Margin = new Thickness(2) }).ToList();
            BindRows();
            Draw();
            foreach (var key in new[] { nameof(Columns), nameof(FeedItems), nameof(LogLines), nameof(FeedEmptyVisibility),
                nameof(Context), nameof(BannerTitle), nameof(BannerWhy), nameof(HoldVisibility), nameof(WhyVisibility),
                nameof(FightToEnd), nameof(BreakOffAllText), nameof(BreakOffAllEnabled), nameof(Tone) }) OnChanged(key);
        }

        private void BindRows()
        {
            int encounter = _id;
            void Order(string command, Row row, bool on = false)
            {
                if (encounter == _id) Send(command, row.FriendlyId, row.Leader, on);
            }
            RowItem Make(Row r, int index)
            {
                var select = Command("Select", () => Select(r.Leader));
                return new RowItem
                {
                    Leader = r.Leader, Ours = r.Ours, Selected = _selected == r.Leader, SelectCommand = select,
                    NameMargin = new Thickness(index < 0 ? 18 : 4, 0, 4, 0), OrdersVisibility = Visibility.Visible,
                    Cells = r.Cells.Select(c => new CellItem { Text = c.Text, State = c.State, Tip = c.Tip, SelectCommand = select }).ToList(),
                    Segments = r.Parts.Select(s => new SegmentItem { Width = s.Width, FillWidth = s.Fill, State = s.State,
                        Tip = s.Tip, Gap = new Thickness(0,0,2,0) }).ToList(),
                    ExpandText = _expanded.Contains(r.Leader) ? "−" : "+",
                    ExpandVisibility = r.Members.Count == 0 ? Visibility.Hidden : Visibility.Visible,
                    ToggleCommand = Command("Expand", () => { if (!_expanded.Add(r.Leader)) _expanded.Remove(r.Leader); BindRows(); }),
                    Members = _expanded.Contains(r.Leader) ? r.Members.Select(m => Make(m, -1)).ToList() : new List<RowItem>(),
                    RadarsText = r.Radar, RadarsVisibility = r.Radar == null ? Visibility.Hidden : Visibility.Visible,
                    RadarsOn = r.RadarOn, RadarsCommand = Command("Radars", () => Order("viewer-radar", r, !r.RadarOn)),
                    HoldText = r.HoldText, HoldOn = r.Holding, HoldTip = r.HoldTip,
                    HoldVisibility = r.HoldText == null ? Visibility.Hidden : Visibility.Visible,
                    HoldCommand = Command("Hold", () => Order("viewer-hold", r, !r.Holding)),
                    BreakOffText = r.BreakText, BreakOffEnabled = r.BreakEnabled, BreakOffTip = r.BreakTip,
                    BreakOffVisibility = r.BreakText == null ? Visibility.Hidden : Visibility.Visible,
                    BreakOffCommand = Command("Break off", () => Order("viewer-break", r))
                };
            }
            Rows = _picture.Rows.Select((r, i) => Make(r, i)).ToList();
            OnChanged(nameof(Rows));
            _card = _selected == null ? null : _picture.Rows.Concat(_picture.Rows.SelectMany(r => r.Members))
                .FirstOrDefault(r => r.Leader == _selected)?.Card;
            foreach (var name in new[] { nameof(CardVisibility), nameof(CardTitle), nameof(CardTone), nameof(CardState),
                nameof(CardKind), nameof(CardTag), nameof(CardFired), nameof(CardHitBy), nameof(CardLeft), nameof(CardProfile),
                nameof(CardFlag), nameof(CardUnknownVisibility), nameof(CardTagVisibility), nameof(CardLeftVisibility),
                nameof(CardFlagVisibility), nameof(CardProfileVisibility), nameof(ReferenceVisibility) }) OnChanged(name);
        }

        private void Draw()
        {
            if (_plot == null || _plot.ActualWidth < 1 || _plot.ActualHeight < 1) return;
            var p = _picture;
            float scale = (float)(_zoom * Math.Min(_plot.ActualWidth, _plot.ActualHeight) / Math.Max(1, p.Span));
            int i = 0;
            foreach (var mark in p.Marks)
            {
                if (i == _marks.Count)
                {
                    var label = new TextBlock { FontSize = 12, IsHitTestVisible = false };
                    _marks.Add(label);
                    _plot.Children.Add(label);
                }
                var text = _marks[i++];
                text.Text = mark.Label == "·" ? "×" : (mark.Ours ? "▲ " : "◆ ") + mark.Label;
                text.Foreground = mark.Ours ? Friendly : Hostile;
                Canvas.SetLeft(text, (float)(_plot.ActualWidth / 2 + _panX + scale * (mark.X - p.X)));
                Canvas.SetTop(text, (float)(_plot.ActualHeight / 2 + _panY - scale * (mark.Y - p.Y)));
            }
            while (_marks.Count > i) { _plot.Children.Remove(_marks[i]); _marks.RemoveAt(i); }
        }
        private static readonly Brush Friendly = new SolidColorBrush(Color.FromArgb(255,140,216,255));
        private static readonly Brush Hostile = new SolidColorBrush(Color.FromArgb(255,251,137,106));
        public override void Refresh() => Draw();
        public PanelHeader Header { get; } = new PanelHeader("",null);
        public List<PanelTab> Tabs { get; }
        public string OurName => _picture.Ours;
        public string EnemyName => _picture.Enemy;
        public ImageSource OurFlag { get; private set; }
        public ImageSource EnemyFlag { get; private set; }
        public Visibility OurFlagVisibility => OurFlag == null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility EnemyFlagVisibility => EnemyFlag == null ? Visibility.Collapsed : Visibility.Visible;
        public string Legend => _picture.Legend;
        public string BannerTitle => _picture.Title;
        public string BannerWhy => _picture.Why;
        public string Context => _picture.Context;
        public string Tone => _picture.Tone;
        public Visibility HoldVisibility => _picture.Hold ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WhyVisibility => _picture.Hold ? Visibility.Collapsed : Visibility.Visible;
        public bool FightToEnd { get => _picture.Fight; set { if (value != _picture.Fight) Send("viewer-fight", on:value); } }
        public bool BreakOffAllEnabled => !_picture.Breaking;
        public string BreakOffAllText => _picture.Breaking ? "Breaking off" : "Break off all";
        public ICommand BreakOffAllCommand { get; }
        public ICommand ClearCommand { get; }
        public List<ColumnItem> Columns { get; private set; }
        public List<RowItem> Rows { get; private set; }
        public List<FeedItem> FeedItems { get; private set; }
        public List<LogLineItem> LogLines { get; private set; }
        public List<SwitchChoice> FeedSwitch { get; }
        public string FeedTitle => _showLog ? "Salvos" : "Events";
        public Visibility FeedVisibility => _showLog ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LogVisibility => _showLog ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FeedEmptyVisibility => !_showLog && FeedItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string FeedEmpty => "Nothing has happened yet.";
        public Visibility BattleVisibility => Visibility.Visible;
        public Visibility OrdersVisibility => Visibility.Visible;
        public Visibility BarVisibility => Visibility.Visible;
        public Visibility ReportVisibility => Visibility.Collapsed;
        public Visibility OverVisibility => Visibility.Collapsed;
        public Visibility PlaybackVisibility => Visibility.Collapsed;
        public Visibility ReplayVisibility => Visibility.Collapsed;
        public Visibility SkipVisibility => Visibility.Collapsed;
        public ICommand SkipCommand => null; // The host owns the playback clock.
        public List<SwitchChoice> Playback { get; } = new List<SwitchChoice>();
        public bool AutoOn => _zoom == 1 && _panX == 0 && _panY == 0;
        public ICommand AutoZoomCommand { get; }
        public ICommand SeeReportCommand => null;
        public ICommand ReplayCommand => null;
        public ICommand ReplayNextCommand => null;
        public ICommand ReplayBackCommand => null;
        public string ReplayText => "";
        public string OverResult => "";
        public string OverReason => "";
        public Visibility CardVisibility => _card != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardUnknownVisibility => _card?.Identified == false ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardTagVisibility => CardTag.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardLeftVisibility => CardLeft.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardFlagVisibility => CardFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardProfileVisibility => CardProfile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ReferenceVisibility => _card?.Identified == true && _card.UnitIni != null &&
            _pictures.HasReference(_card.UnitIni) ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ReferenceCommand { get; }
        public ImageSource CardProfile => _card?.Identified == true && _card.UnitIni != null ? _pictures.Profile(_card.UnitIni) : null;
        public ImageSource CardFlag => _card?.Identified == true && _card.Nation != null ? _pictures.Flag(_card.Nation) : null;
        public string CardTitle => _card?.Title ?? "";
        public string CardTone => _card == null ? "" : BattleViewerViewModel.StateName(_card.Condition);
        public string CardState => _card == null ? "" : string.IsNullOrEmpty(_card.Damage) ? _card.State : $"{_card.State} · {_card.Damage}";
        public string CardKind => _card?.Kind ?? "";
        public string CardTag => _card == null || _card.Condition is BattleViewer.CellState.NotYet or BattleViewer.CellState.Untouched ? "" : CardTone;
        public string CardFired => _card?.Fired ?? "";
        public string CardHitBy => _card?.HitBy ?? "";
        public string CardLeft => _card?.Left ?? "";
    }
}
