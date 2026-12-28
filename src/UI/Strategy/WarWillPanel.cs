using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.4) Something placed along the War will chart's width (Core/Sim/VictoryList: 0-1 of it): two star columns before and after
    // it, so it follows the window's width with nothing rebuilt; its height in the box as a margin. A day label, a big event's dot and words.)
    public sealed class ChartSpot
    {
        public GridLength Before { get; internal set; }
        public GridLength After { get; internal set; }
        public double DotTop { get; internal set; }
        public Thickness LabelMargin { get; internal set; }
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public Brush Brush { get; internal set; }
        // Its words right of the dot, or (near the chart's right end) left of it.
        public Visibility RightVisibility { get; internal set; }
        public Visibility LeftVisibility { get; internal set; }
    }

    // A value label down the chart's side (the scale's levels).
    public sealed class ChartTick
    {
        public string Text { get; internal set; }
        public Thickness Margin { get; internal set; }
    }

    // (Rework D3) A line of "What moved it" (Core/Sim/VictoryList.Changes): when (the day of the war and the time), whose (in the side's
    // colour; "Both" for a weariness day of both), how much, why (the enemy's as our side knows it). Kept by its change (RowSync).
    public sealed class WarWillRow
    {
        internal int Key;
        public string When { get; internal set; }
        public string WhenTip { get; internal set; }
        public string Side { get; internal set; }
        public Brush SideBrush { get; internal set; }
        public string Amount { get; internal set; }
        public string Cause { get; internal set; }
    }

    // ((Rework Q1.4) A base on a weight's card: its flag, name and holder in a word ("held", "lost day 7", "taken by us", "held by them") in
    // the colour of what it means for us; clicked, Show: the map centred on it, the window put away.)
    public sealed class WarWillBase
    {
        public string Name { get; internal set; }
        public ImageSource Flag { get; internal set; }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Status { get; internal set; }
        public Brush StatusBrush { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
    }

    // (Rework D3) One weight's card: "Key bases", "−15 each", its bases.
    public sealed class WarWillBaseGroup
    {
        public string Title { get; internal set; }
        public string Each { get; internal set; }
        public string Tip { get; internal set; }
        public List<WarWillBase> Bases { get; internal set; }
    }

    // (Rework D3) The Victory window's War will tab, new rules only (the classic Objectives tab otherwise).
    // ((Rework Q1.4) As drawn:
    // - the chart hour by hour at the window's full width: one Path a side (ours #277dcd, theirs #d35b55) and the talks' dashed level with its
    //   label, stretched to the window (each path's box its two corners: VictoryList.LineData), the scale's levels down its side, the days
    //   under it, each side's value now at its end, and the big events marked (VictoryList.Marks: a change of 5 or more either way, war
    //   weariness not, the newest 8); the legend and the (i) with the rule; rebuilt only when an hour passes or a change is logged;
    // - "What moved it": every change newest first, a page at a time (Newer, Older), in its column's one scroll;
    // - the bases by weight: key, major and minor cards with each base's flag and holder (no scroll of their own), and the Talks card with
    //   Offer terms (greyed until our terms can be offered: WarEnding.AskTerms puts their paper up).
    // The cuts: the two meters (the top bar has them), ChartNote and RowsNote (the (i) instead), the fixed 1080 chart, the change list's and
    // the base lists' own scrolls.)
    public sealed class WarWillPanel : Observable
    {
        // The chart's box in the paths' units: its width stretched to the window's (Stretch="Fill"), its height as drawn. ((Q1.6: a
        // layout test at the window's real narrowest, 1100 x 560) 200, not 240: at 240 the two columns under it were 95 px tall.)
        public const double PlotWidth = 1000, PlotHeight = 200;
        // ((Q1.4) The height the scale, the end values and the events have: the plot and the day row under it (VictoryWindow.xaml's
        // two rows, 200 and 22), so a label at the bottom level is never cut; an end value's label height (15 px bold).)
        public const double ChartRoom = PlotHeight + 22, EndLabelHeight = 20;

        private static readonly Brush Ours = new SolidColorBrush(Color.FromArgb(255, 0x27, 0x7D, 0xCD));
        private static readonly Brush Theirs = new SolidColorBrush(Color.FromArgb(255, 0xD3, 0x5B, 0x55));
        private static readonly Brush Both = new SolidColorBrush(Color.FromArgb(255, 0xD7, 0xD7, 0xD7));
        private static readonly Brush Held = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));
        private static readonly Brush Good = new SolidColorBrush(Color.FromArgb(255, 0x63, 0xB9, 0x70));

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly Action<GeoPoint> _center;
        private readonly string _player, _enemy;
        private readonly ViewSignature _chartSignature = new ViewSignature(), _rowsSignature = new ViewSignature(), _basesSignature = new ViewSignature(),
            _talksSignature = new ViewSignature();
        private List<VictoryList.Change> _lines = new List<VictoryList.Change>();
        private int _page, _linesVersion = -1, _owners;
        private int _shownOffers;
        // ((Audit L16) The scale the ticks were made for.)
        private double _ticksScale = double.NaN;
        // (How many parts were rebuilt: the tests' idle-tick check.)
        internal int Builds;

        internal WarWillPanel(CampaignSim sim, IFleetPictures pictures, Action<GeoPoint> center)
        {
            _sim = sim;
            _pictures = pictures;
            _center = center;
            _player = sim.State.PlayerSideId;
            _enemy = WarEnding.EnemyOf(sim.State, _player);
            OurNames = sim.State.Definition.Side(_player)?.name ?? "";
            TheirNames = sim.State.Definition.Side(_enemy)?.name ?? "";
            OfferTermsCommand = new SeaPower.DelegateCommand(_ =>
            {
                try
                {
                    // ((Tutorial fixes)Not while the lessons run (the button is grey then, FillTalks; this for a click that gets by).)
                    if (Lessons.Refused(_sim.State, Tutorial.LessonGates.Terms) is string locked)
                        Plugin.Log.LogInfo($"Offer terms: {locked}");
                    else if ((SharedTerms(_sim) ? RequestTerms(_sim, _shownOffers) : WarEnding.AskTerms(_sim.State)) is string refused)
                        Plugin.Log.LogInfo($"Offer terms: {refused}");
                    _talksSignature.Reset();
                    Refresh(-1);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Offer terms: {e}");
                }
            });
            NewerCommand = new SeaPower.DelegateCommand(_ => Turn(-1));
            OlderCommand = new SeaPower.DelegateCommand(_ => Turn(1));
        }

        // ---- The chart ----
        public string OurNames { get; }
        public string TheirNames { get; }
        public Brush OurBrush => Ours;
        public Brush TheirBrush => Theirs;
        public Geometry OurLine { get; private set; }
        public Geometry TheirLine { get; private set; }
        public Geometry TalksLine { get; private set; }
        public string TalksLabel { get; private set; }
        public Thickness TalksLabelMargin { get; private set; }
        public List<ChartTick> Ticks { get; private set; } = new List<ChartTick>();
        public List<ChartSpot> Days { get; private set; } = new List<ChartSpot>();
        public List<ChartSpot> Marks { get; private set; } = new List<ChartSpot>();
        public string OurEnd { get; private set; }
        public Thickness OurEndMargin { get; private set; }
        public string TheirEnd { get; private set; }
        public Thickness TheirEndMargin { get; private set; }
        public string ChartTip { get; private set; }

        // ---- What moved it ----
        public ObservableCollection<WarWillRow> Rows { get; } = new ObservableCollection<WarWillRow>();
        private string _changesNote = "", _pageText = "", _empty = "";
        private bool _canNewer, _canOlder;
        public string ChangesNote { get => _changesNote; private set => Set(ref _changesNote, value); }
        public string PageText { get => _pageText; private set => Set(ref _pageText, value); }
        public string Empty
        {
            get => _empty;
            private set
            {
                if (Set(ref _empty, value ?? ""))
                    OnChanged(nameof(EmptyVisibility));
            }
        }
        public Visibility EmptyVisibility => _empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public bool CanNewer { get => _canNewer; private set => Set(ref _canNewer, value); }
        public bool CanOlder { get => _canOlder; private set => Set(ref _canOlder, value); }
        public ICommand NewerCommand { get; }
        public ICommand OlderCommand { get; }
        public string RowsTip => $"Every change of both sides' war will, newest first, a page of {VictoryList.ChangesPage}. War weariness is one line a day, both sides on one line "
                                 + $"when they come together. The enemy's causes are as our side knows them: \"{WarWillChange.UnknownCause}\" where it doesn't.";

        // ---- The bases by weight, the talks ----
        public List<WarWillBaseGroup> BaseGroups { get; private set; } = new List<WarWillBaseGroup>();
        public string BasesNote => "a loss costs the holder";
        private string _talks = "", _offerTip = "";
        private bool _canOffer;
        private Visibility _offerVisibility = Visibility.Visible;
        public string Talks { get => _talks; private set => Set(ref _talks, value); }
        public bool CanOfferTerms { get => _canOffer; private set => Set(ref _canOffer, value); }
        public string OfferTermsTip { get => _offerTip; private set => Set(ref _offerTip, value); }
        public Visibility OfferTermsVisibility { get => _offerVisibility; private set => Set(ref _offerVisibility, value); }
        public ICommand OfferTermsCommand { get; }

        internal static bool SharedTerms(CampaignSim sim) => sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim);

        internal static bool CanPropose(CampaignSim sim) => WarEnding.TermsAvailable(sim.State) &&
            (sim.State.WarWill.Offer == null || !SharedTerms(sim) && sim.State.WarWill.Offer.Kind != PeaceKind.OurTerms);

        // Both buttons must respect a paper that opened, or was already answered,
        // since the last time this commander saw the offer button.
        internal static string RequestTerms(CampaignSim sim, int shownOffers)
        {
            if (sim.State.WarWill.OffersMade != shownOffers || sim.State.WarWill.Offer != null)
                return Core.Multiplayer.DecisionGuard.Conflict;
            return sim.GuestView ? sim.Decide(new Core.Multiplayer.Decision { Kind = "terms" }) : WarEnding.AskTerms(sim.State);
        }

        private void Turn(int by)
        {
            try
            {
                _page = Math.Max(0, Math.Min(VictoryList.LastPage(_lines.Count, VictoryList.ChangesPage), _page + by));
                Refresh(-1);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"War will changes page: {e}");
            }
        }

        // The tab chosen: back to the newest page.
        internal void Reset() => _page = 0;

        // Each tick while the tab shows (`owners`: VictoryPanelViewModel's count of the bases' changes of hands; -1: as before).
        internal void Refresh(int owners)
        {
            CampaignState state = _sim.State;
            if (!WarWillView.Shown(state))
                return;
            if (owners >= 0)
                _owners = owners;
            WarWillState will = state.WarWill;
            int changes = will.Changes.Count + will.Dropped;
            int hours = Math.Max(0, (int)Math.Floor((state.Now - state.Definition.start).TotalHours));
            double ours = WarWill.Of(state, _player), theirs = WarWill.Of(state, _enemy);
            // ((Q1.4) And each side's value as its end label shows it: weariness moves it between the changes logged.)
            if (_chartSignature.Begin().Add(hours).Add(changes).Add(will.Dropped).Add(WarWill.OldScale(state)).Add(ours, 1).Add(theirs, 1).Changed())
                Chart(state);
            if (_rowsSignature.Begin().Add(changes).Add(will.Dropped).Add(_page).Changed())
                FillRows(state, changes);
            if (_basesSignature.Begin().Add(_owners).Add(changes).Changed())
                FillBases(state);
            // The talks: their text from both values as shown (whole numbers), the result, the offer, and where the talks stand (whether they
            // are open, who leads by the terms' lead: WarEnding.Standing's own tests, with its margins, read here without walking the sides),
            // so a value crossing a shown number or a threshold by a hair rebuilds it.
            WarWillDefinition rules = WarWill.Rules(state);
            bool open = Math.Min(ours, theirs) <= WarWill.TalksAt(state) + 1e-9, weLead = ours - theirs >= rules.termsLead - 1e-9, theyLead = theirs - ours >= rules.termsLead - 1e-9;
            // ((Tutorial fixes)And whether the lessons keep Offer terms shut: it lights up as they end.)
            if (_talksSignature.Begin().Add(ours, 1).Add(theirs, 1).Add(open).Add(weLead).Add(theyLead).Add(state.Decided).Add(will.Offer?.Id ?? 0)
                    .Add(will.OffersMade).Add(will.Offer != null ? (int)will.Offer.Kind : -1).Add(Lessons.Allows(state, Tutorial.LessonGates.Terms)).Changed())
                FillTalks(state, WarEnding.Standing(state));
        }


        private void Chart(CampaignState state)
        {
            Builds++;
            double scale = WarWill.Scale(state);
            List<double> ours = WarWillView.Hourly(state, _player), theirs = WarWillView.Hourly(state, _enemy);
            int hours = Math.Max(1, ours.Count - 1);
            OurLine = Geometry.Parse(VictoryList.LineData(ours, PlotWidth, PlotHeight, scale));
            TheirLine = Geometry.Parse(VictoryList.LineData(theirs, PlotWidth, PlotHeight, scale));
            double talksAt = WarWill.TalksAt(state);
            TalksLine = Geometry.Parse(VictoryList.LevelData(talksAt, PlotWidth, PlotHeight, scale));
            TalksLabel = $"talks open at {talksAt:0}";
            TalksLabelMargin = new Thickness(6, (float)(VictoryList.Y(talksAt, PlotHeight, scale) - 16), 0, 0);
            // ((Audit L16) The scale's ticks made again only when the scale changes, not each game hour.)
            if (scale != _ticksScale)
            {
                _ticksScale = scale;
                var ticks = new List<ChartTick>();
                for (int i = 0; i <= 4; i++)
                {
                    double value = scale * i / 4;
                    // (Centred on its level, inside the plot and the day row under it: ChartRoom.)
                    ticks.Add(new ChartTick { Text = $"{value:0}", Margin = new Thickness(0, (float)Math.Max(0, VictoryList.Y(value, PlotHeight, scale) - 7), 6, 0) });
                }
                Ticks = ticks;
                OnChanged(nameof(Ticks));
            }
            var days = new List<ChartSpot>();
            foreach (var (x, text) in VictoryList.DayLabels(state, hours))
                days.Add(new ChartSpot { Before = Star(x), After = Star(1 - x), Text = text });
            Days = days;
            var marks = new List<ChartSpot>();
            foreach (VictoryList.Mark mark in VictoryList.Marks(state, hours, PlotHeight, scale))
            {
                bool left = mark.X > 0.8;
                float top = (float)(mark.Y < 26 ? mark.Y + 6 : mark.Y - 22);
                marks.Add(new ChartSpot
                {
                    Before = Star(mark.X), After = Star(1 - mark.X), DotTop = mark.Y - 4.5,
                    LabelMargin = left ? new Thickness(0, top, 8, 0) : new Thickness(6, top, 0, 0), Text = mark.Label,
                    Tip = $"{mark.Label}: {WarWill.Signed(Math.Round(mark.Amount, 1))} to {(mark.Ours ? "ours" : "theirs")}",
                    Brush = mark.Ours ? Ours : Theirs, RightVisibility = left ? Visibility.Collapsed : Visibility.Visible, LeftVisibility = left ? Visibility.Visible : Visibility.Collapsed,
                });
            }
            Marks = marks;
            // Each side's value now at its line's end, kept 16 apart.
            double ourY = VictoryList.Y(ours[ours.Count - 1], PlotHeight, scale), theirY = VictoryList.Y(theirs[theirs.Count - 1], PlotHeight, scale);
            if (Math.Abs(ourY - theirY) < 16)
            {
                double mid = (ourY + theirY) / 2, apart = ourY <= theirY ? -8 : 8;
                ourY = mid + apart;
                theirY = mid - apart;
            }
            OurEnd = WarWill.Shown(ours[ours.Count - 1]);
            TheirEnd = WarWill.Shown(theirs[theirs.Count - 1]);
            // ((Q1.4) Never past the box: the end labels' column spans the plot and the day row, EndLabelHeight high each.)
            OurEndMargin = new Thickness(6, (float)Math.Max(0, Math.Min(ChartRoom - EndLabelHeight, ourY - 10)), 0, 0);
            TheirEndMargin = new Thickness(6, (float)Math.Max(0, Math.Min(ChartRoom - EndLabelHeight, theirY - 10)), 0, 0);
            ChartTip = $"Each side's war will at the end of every hour since the start (0 to {scale:0}): ours blue, theirs red. The dashed line: the talks open when a side "
                       + $"falls to {talksAt:0}. Marked: every change of {VictoryList.EventAt:0} or more either way (war weariness not), the newest {VictoryList.MostMarks}, "
                       + "with what it was as our side knows it.";
            foreach (string name in new[] { nameof(OurLine), nameof(TheirLine), nameof(TalksLine), nameof(TalksLabel), nameof(TalksLabelMargin), nameof(Days),
                         nameof(Marks), nameof(OurEnd), nameof(OurEndMargin), nameof(TheirEnd), nameof(TheirEndMargin), nameof(ChartTip) })
                OnChanged(name);
        }

        private static GridLength Star(double share) => new GridLength((float)Math.Max(0.0001, share), GridUnitType.Star);

        private void FillRows(CampaignState state, int changes)
        {
            Builds++;
            if (changes != _linesVersion)
            {
                _lines = VictoryList.Changes(state);
                _linesVersion = changes;
            }
            int total = _lines.Count;
            _page = Math.Min(_page, VictoryList.LastPage(total, VictoryList.ChangesPage));
            var page = new List<VictoryList.Change>();
            for (int i = _page * VictoryList.ChangesPage; i < total && page.Count < VictoryList.ChangesPage; i++)
                page.Add(_lines[i]);
            RowSync.Sync(Rows, page, r => r.Key, c => c.Key, c => new WarWillRow
            {
                Key = c.Key, When = VictoryList.When(state, c.When), WhenTip = TimeText.Dated(c.When), Side = c.Side == 0 ? "Ours" : c.Side == 1 ? "Theirs" : "Both",
                SideBrush = c.Side == 0 ? Ours : c.Side == 1 ? Theirs : Both, Amount = c.Amount, Cause = c.Cause,
            }, null);
            ChangesNote = total == 0 ? "" : $"newest first · {total} in all";
            PageText = total <= VictoryList.ChangesPage ? "" : VictoryList.PageText(_page, VictoryList.ChangesPage, total);
            CanNewer = _page > 0;
            CanOlder = (_page + 1) * VictoryList.ChangesPage < total;
            Empty = total == 0 ? "No change yet: battles, bases, operations and war weariness move it." : "";
        }

        private void FillBases(CampaignState state)
        {
            Builds++;
            WarWillDefinition rules = WarWill.Rules(state);
            var groups = new List<WarWillBaseGroup>();
            foreach (BaseWeight weight in new[] { BaseWeight.Key, BaseWeight.Major, BaseWeight.Minor })
            {
                var bases = new List<WarWillBase>();
                foreach (BaseDefinition b in WarWillView.OfWeight(state, weight))
                {
                    var (status, tone) = VictoryList.BaseStatus(state, b);
                    BaseDefinition shown = b;
                    bases.Add(new WarWillBase
                    {
                        Name = b.name, Flag = _pictures.Flag(b.nation), Status = status, StatusBrush = tone == 1 ? Theirs : tone == 2 ? Good : Held,
                        Tip = $"{b.name}: {status} ({state.Definition.Side(state.OwnerOf(b.id))?.name ?? "no side"}). {WarWillView.BaseLine(state, b)}. Click: Show on the map.",
                        ShowCommand = new SeaPower.DelegateCommand(_ => _center(state.Position(shown))),
                    });
                }
                string word = WarWillView.WeightName(weight);
                groups.Add(new WarWillBaseGroup
                {
                    Title = $"{word} bases", Each = $"{WarWill.Signed(-rules.Lost(weight))} each",
                    Tip = $"A {word.ToLowerInvariant()} base lost costs its holder {rules.Lost(weight):0}; its own side retaking it gets {rules.Retaken(weight):0} back.",
                    Bases = bases,
                });
            }
            BaseGroups = groups;
            OnChanged(nameof(BaseGroups));
        }

        private void FillTalks(CampaignState state, PeaceKind? standing)
        {
            Builds++;
            WarWillDefinition rules = WarWill.Rules(state);
            // (Not yet: where theirs stands; the estimate is the TALKS box's. Else the talks, the offer or the war's end.)
            Talks = !state.Decided && state.WarWill.Offer == null && standing == null
                ? $"Not yet: theirs is at {WarWill.Shown(WarWill.Of(state, _enemy))}, talks open at {WarWill.TalksAt(state):0}."
                : WarWillView.Talks(state);
            bool open = standing == PeaceKind.OurTerms;
            // ((Tutorial fixes: an order no lesson opens, "war.terms") Greyed while the lessons run, with their line as its tip.)
            string lesson = Lessons.OpensIn(state, Tutorial.LessonGates.Terms);
            _shownOffers = state.WarWill.OffersMade;
            CanOfferTerms = CanPropose(_sim) && lesson == null;
            OfferTermsTip = CanOfferTerms ? "Offer the enemy our terms: their paper comes up to confirm. Accepted, the war ends in a marginal victory; the campaign goes on as a sandbox."
                : lesson != null ? lesson
                : open && state.WarWill.Offer?.Kind == PeaceKind.OurTerms ? "Our terms' paper is up, waiting for your answer."
                : open ? "A peace offer is waiting for your answer."
                : $"Greyed until the talks open (a side at {WarWill.TalksAt(state):0} or below) with us ahead by {rules.termsLead:0} or more.";
            OfferTermsVisibility = state.Decided ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
