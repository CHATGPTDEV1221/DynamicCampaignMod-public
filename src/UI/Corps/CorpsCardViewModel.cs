using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using Noesis;

namespace DynamicCampaignMod.UI.Corps
{
    // (Rework I1c) A division of the corps card: its APP-6 frame and symbol, its name and line (echelon, type, "attached"), its
    // posture as a chip in the card's colours, its strength and organisation as bars, its supply. Kept by its division's id (RowSync).
    public sealed class CorpsDivisionRow : Observable
    {
        internal const float BarWidth = 46;
        internal string Key;
        private string _name, _detail, _posture, _strength, _organisation, _supply;
        private Geometry _symbol;
        private Brush _postureBack, _postureInk, _strengthFill, _organisationFill, _supplyInk;
        private float _strengthWidth, _organisationWidth;

        public string Name { get => _name; private set => Set(ref _name, value); }
        public string Detail { get => _detail; private set => Set(ref _detail, value); }
        public Geometry Symbol { get => _symbol; private set => Set(ref _symbol, value); }
        public string Posture { get => _posture; private set => Set(ref _posture, value); }
        public Brush PostureBack { get => _postureBack; private set => Set(ref _postureBack, value); }
        public Brush PostureInk { get => _postureInk; private set => Set(ref _postureInk, value); }
        public string StrengthText { get => _strength; private set => Set(ref _strength, value); }
        public float StrengthWidth { get => _strengthWidth; private set => Set(ref _strengthWidth, value); }
        public Brush StrengthFill { get => _strengthFill; private set => Set(ref _strengthFill, value); }
        public string OrganisationText { get => _organisation; private set => Set(ref _organisation, value); }
        public float OrganisationWidth { get => _organisationWidth; private set => Set(ref _organisationWidth, value); }
        public Brush OrganisationFill { get => _organisationFill; private set => Set(ref _organisationFill, value); }
        public string SupplyText { get => _supply; private set => Set(ref _supply, value); }
        public Brush SupplyInk { get => _supplyInk; private set => Set(ref _supplyInk, value); }

        internal void Fill(CorpsCardRow row)
        {
            Name = row.Name;
            Detail = row.Detail;
            Symbol = FrontLayer.SymbolOf(row.Type);
            (Posture, PostureBack, PostureInk) = CorpsCardViewModel.Chip(row.Posture);
            StrengthText = $"{row.Strength:0}";
            StrengthWidth = (float)(BarWidth * Math.Max(0, Math.Min(100, row.Strength)) / 100);
            StrengthFill = CorpsCardViewModel.Figure(row.Strength);
            OrganisationText = $"{row.Organisation:0}";
            OrganisationWidth = (float)(BarWidth * Math.Max(0, Math.Min(100, row.Organisation)) / 100);
            OrganisationFill = CorpsCardViewModel.Figure(row.Organisation);
            SupplyText = $"{row.Supply:0}";
            SupplyInk = CorpsCardViewModel.Figure(row.Supply);
        }
    }

    // (Rework I1c: clicking a corps counter opens a corps card) Our
    // corps on a front, in the DETAILS panel's frame and style (docked bottom-right, the game's window): its counter, name and line (echelon,
    // command, nation, front), four figures (divisions and how many on the line, cells of front, strength and supply with their 24 h change),
    // the lead (what it holds, what it faces), the last 72 h of strength and organisation, its divisions (type, posture, strength, organisation,
    // supply), the front's last 24 h, Show. Its cells of front ticked on the map while it is open (Cells: UI/Map/FrontLayer.Selected). What it
    // shows is Core/Sim/Fronts/FrontCorps.Card's (tested); made again only when the land war's hour or its divisions change.
    public sealed class CorpsCardViewModel : ViewModel
    {
        private const float TrendWidth = 480, TrendHeight = 56;
        // (Green, amber, red; the chips' grounds and inks; the counters' APP-6 fill.)
        // ((Rework Q1.5) Shared with the map and the Fronts window: Kit/CorpsLook.)
        private static readonly Brush Good = CorpsLook.Good, Poor = CorpsLook.Poor, Dim = Solid(0x9E, 0xA3, 0xA8);
        private static readonly Brush FriendlyFill = CorpsLook.FriendlyFill, CutFill = CorpsLook.CutFill;

        private readonly CampaignSim _sim;
        private readonly Func<IReadOnlyList<CounterUnit>> _seen;
        private readonly Action<GeoPoint> _center;
        private (DateTime Hour, int Divisions, long Clock, int Positions, int Details) _key;
        private GeoPoint _at;

        internal CorpsCardViewModel(CampaignSim sim, string corpsId, string frontId, Func<IReadOnlyList<CounterUnit>> seen, Action<GeoPoint> center)
        {
            _sim = sim;
            CorpsId = corpsId;
            FrontId = frontId;
            _seen = seen;
            _center = center;
            Title = sim.Corps.Definition(corpsId)?.name ?? "Corps";
            ShowCommand = Command("Show the corps on the map", () => _center?.Invoke(_at));
        }

        internal string CorpsId { get; }
        internal string FrontId { get; }
        // Its line cells (indices), for the map's ticks; empty when it is gone from the front.
        internal IReadOnlyList<int> Cells { get; private set; } = new List<int>();

        public string Title { get; }
        public ObservableCollection<CorpsDivisionRow> Rows { get; } = new ObservableCollection<CorpsDivisionRow>();
        public ICommand ShowCommand { get; }

        private string _name, _line, _lead, _count, _mark, _divisions, _onLine, _front, _strength, _strengthChange, _supply, _supplyChange, _trendNote, _recent, _cutOff;
        private Geometry _symbol, _strengthTrend, _organisationTrend;
        private Brush _frameFill, _strengthInk, _supplyInk;
        private Visibility _body = Visibility.Visible, _gone = Visibility.Collapsed, _trend = Visibility.Collapsed, _cutOffVisibility = Visibility.Collapsed;

        public string Name { get => _name; private set => Set(ref _name, value); }
        public string Line { get => _line; private set => Set(ref _line, value); }
        public string Lead { get => _lead; private set => Set(ref _lead, value); }
        public string Count { get => _count; private set => Set(ref _count, value); }
        public string Mark { get => _mark; private set => Set(ref _mark, value); }
        public Geometry Symbol { get => _symbol; private set => Set(ref _symbol, value); }
        public Brush FrameFill { get => _frameFill; private set => Set(ref _frameFill, value); }
        public string DivisionsValue { get => _divisions; private set => Set(ref _divisions, value); }
        public string OnLineText { get => _onLine; private set => Set(ref _onLine, value); }
        public string FrontValue { get => _front; private set => Set(ref _front, value); }
        public string StrengthValue { get => _strength; private set => Set(ref _strength, value); }
        public string StrengthChange { get => _strengthChange; private set => Set(ref _strengthChange, value); }
        public Brush StrengthChangeInk { get => _strengthInk; private set => Set(ref _strengthInk, value); }
        public string SupplyValue { get => _supply; private set => Set(ref _supply, value); }
        public string SupplyChange { get => _supplyChange; private set => Set(ref _supplyChange, value); }
        public Brush SupplyChangeInk { get => _supplyInk; private set => Set(ref _supplyInk, value); }
        public Geometry StrengthTrend { get => _strengthTrend; private set => Set(ref _strengthTrend, value); }
        public Geometry OrganisationTrend { get => _organisationTrend; private set => Set(ref _organisationTrend, value); }
        public Visibility TrendVisibility { get => _trend; private set => Set(ref _trend, value); }
        public string TrendNote { get => _trendNote; private set => Set(ref _trendNote, value); }
        public string Recent { get => _recent; private set => Set(ref _recent, value); }
        public string CutOffText { get => _cutOff; private set => Set(ref _cutOff, value); }
        public Visibility CutOffVisibility { get => _cutOffVisibility; private set => Set(ref _cutOffVisibility, value); }
        public Visibility BodyVisibility { get => _body; private set => Set(ref _body, value); }
        public Visibility GoneVisibility { get => _gone; private set => Set(ref _gone, value); }

        private static Brush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        internal static (string, Brush, Brush) Chip(CorpsPosture posture) => CorpsLook.Chip(posture);

        // A figure's colour (green from 70 %, amber from 45 %, else red).
        internal static Brush Figure(double value) => CorpsLook.Figure(value);

        private static (string Text, Brush Ink) Change(int? change) =>
            change == null ? ("", Dim) : change.Value == 0 ? ("0 / 24 h", Dim) : ($"{(change.Value > 0 ? "+" : "")}{change.Value} / 24 h", change.Value > 0 ? Good : Poor);

        // (A few times a second while open: worked out again only when the hour, the divisions or the clock's ten minutes change.)
        public override void Refresh()
        {
            var state = _sim.State;
            var key = (state.Fronts.SteppedThrough, state.Fronts.Divisions.Count, state.Now.Ticks / (TimeSpan.TicksPerMinute * 10),
                _sim.GuestView ? _sim.GuestCounterRevision : _sim.Corps.RefreshAttacks(),
                _sim.GuestView ? _sim.GuestFrontRevision : _sim.Fronts.SupplyRevision);
            if (key == _key)
                return;
            CorpsCardView card = _sim.Corps.Card(CorpsId, FrontId, state.PlayerSideId, _sim.GuestCounters ?? _seen?.Invoke());
            _key = key;
            if (card == null)
            {
                BodyVisibility = Visibility.Collapsed;
                GoneVisibility = Visibility.Visible;
                Cells = new List<int>();
                return;
            }
            BodyVisibility = Visibility.Visible;
            GoneVisibility = Visibility.Collapsed;
            _at = card.At;
            Cells = card.Cells;
            Name = card.Name;
            Line = card.Line;
            Lead = card.Lead;
            Mark = card.Mark;
            Count = card.Divisions.ToString(CultureInfo.InvariantCulture);
            Symbol = FrontLayer.SymbolOf(card.Type);
            FrameFill = card.CutOff ? CutFill : FriendlyFill;
            CutOffText = card.CutOff ? $"CUT OFF {card.CutOffHours} h" : "";
            CutOffVisibility = card.CutOff ? Visibility.Visible : Visibility.Collapsed;
            DivisionsValue = $"{card.Divisions}";
            OnLineText = $"{card.OnLine} on line";
            FrontValue = $"{card.FrontCells}";
            StrengthValue = $"{card.Strength:0} %";
            (StrengthChange, StrengthChangeInk) = Change(card.Strength24);
            SupplyValue = $"{card.Supply:0} %";
            (SupplyChange, SupplyChangeInk) = Change(card.Supply24);
            int hours = card.StrengthTrend.Count;
            TrendVisibility = hours >= 2 ? Visibility.Visible : Visibility.Collapsed;
            TrendNote = hours >= 2 ? $"the last {hours} h" : "no history yet: its hours are kept from its next on an open front";
            if (hours >= 2)
            {
                double least = Math.Max(0, Math.Min(card.StrengthTrend.Min(), card.OrganisationTrend.Min()) - 5);
                StrengthTrend = Trend(card.StrengthTrend, least);
                OrganisationTrend = Trend(card.OrganisationTrend, least);
            }
            Recent = string.Join("\n", card.Recent);
            RowSync.Sync(Rows, card.Rows, r => r.Key, d => d.DivisionId, d =>
            {
                var row = new CorpsDivisionRow { Key = d.DivisionId };
                row.Fill(d);
                return row;
            }, (row, d) => row.Fill(d));
        }

        // A line of hourly values in the trend's box: left the oldest, `least` at the bottom, 100 % at the top.
        private static Geometry Trend(List<int> values, double least)
        {
            var path = new StringBuilder("M ");
            double span = Math.Max(1, 100 - least);
            for (int i = 0; i < values.Count; i++)
            {
                double x = TrendWidth * i / (values.Count - 1), y = TrendHeight * (1 - (Math.Min(100, values[i]) - least) / span);
                path.Append(i == 0 ? "" : " L ").Append(x.ToString("0.#", CultureInfo.InvariantCulture)).Append(' ').Append(y.ToString("0.#", CultureInfo.InvariantCulture));
            }
            return Geometry.Parse(path.ToString());
        }
    }
}
