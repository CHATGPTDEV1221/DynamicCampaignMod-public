using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework G5) PLAN OPERATION at the right of the Offers
    // heading: shown where the board is (Theatre Commander; in Career a fleet's or the theatre's post), orange while the planner is open, greyed
    // with its reason while a planned operation is under way.
    public sealed class PlanSwitch : Observable
    {
        private Visibility _visibility = Visibility.Collapsed;
        private bool _enabled = true, _on;
        private string _tip = "";
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public bool Enabled { get => _enabled; internal set => Set(ref _enabled, value); }
        public bool On { get => _on; internal set => Set(ref _on, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value ?? ""); }
        public ICommand Command { get; internal set; }
    }

    // One of the planner's type tiles: the board's four, then the planner's own (Admiralty.PlanTypes); greyed with its reason when it has no
    // target now; the chosen one orange.
    public sealed class PlanTypeTile : Observable
    {
        internal OperationTemplate Template;
        private string _count = "", _tip = "";
        private bool _enabled = true, _on;
        public string Name { get; internal set; }
        public string Count { get => _count; internal set => Set(ref _count, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value ?? ""); }
        public bool Enabled { get => _enabled; internal set => Set(ref _enabled, value); }
        public bool On { get => _on; internal set => Set(ref _on, value); }
        public ICommand Command { get; internal set; }
    }

    // A later special operation's dimmed tile ("coming"), or the line after them.
    public sealed class ComingTile
    {
        public string Name { get; internal set; }
        public Visibility TileVisibility { get; internal set; }
        public Visibility NoteVisibility { get; internal set; }
    }

    // A target in the planner's list: its name (the staff's pick marked on a change), its distance from his groups, his ships that can be there
    // in time and the staff's mark (amber: a warning; red: too few); a point he places has Place on map instead.
    public sealed partial class PlanTargetRow : Observable
    {
        internal PlanTarget Target;
        internal PlanDraft Draft;
        internal GeoPoint[] OriginalAreas;
        internal string ConvoyLeg, InsertionTerms;
        internal IEnumerable<int> EditedAreas => Enumerable.Range(0, Draft.Phases.Count)
            .Where(i => Draft.Placeable(i) && !Draft.Phases[i].Area.Equals(OriginalAreas[i]));
        internal bool StaffPick;
        private string _inTime = "", _markTip = "", _tip = "", _distance = "";
        private Brush _inTimeBrush;
        private Visibility _inTimeVisibility = Visibility.Visible, _warnVisibility = Visibility.Collapsed, _shortVisibility = Visibility.Collapsed, _placeVisibility = Visibility.Collapsed;
        private bool _selected;
        public string Name { get; internal set; }
        public string Note { get; internal set; } = "";
        public string Distance { get => _distance; internal set => Set(ref _distance, value ?? ""); }
        public string InTime { get => _inTime; internal set => Set(ref _inTime, value ?? ""); }
        public Brush InTimeBrush { get => _inTimeBrush; internal set => Set(ref _inTimeBrush, value); }
        public Visibility InTimeVisibility { get => _inTimeVisibility; internal set => Set(ref _inTimeVisibility, value); }
        public Visibility WarnVisibility { get => _warnVisibility; internal set => Set(ref _warnVisibility, value); }
        public Visibility ShortVisibility { get => _shortVisibility; internal set => Set(ref _shortVisibility, value); }
        public string MarkTip { get => _markTip; internal set => Set(ref _markTip, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value ?? ""); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
        public Visibility PlaceVisibility { get => _placeVisibility; internal set => Set(ref _placeVisibility, value); }
        public ICommand PlaceCommand { get; internal set; }
    }

    // A phase of the draft: its number, title and what it asks; its time's stepper (half to double its standard, the same pay: bounded, the
    // button greyed at a bound) and its range; Place on map for a hold area he places.
    public sealed partial class PlanPhaseRow : Observable
    {
        private string _number = "", _title = "", _note = "", _value = "", _range = "", _lessTip = "", _moreTip = "";
        private bool _canLess, _canMore;
        private Brush _valueBrush, _valueBorder;
        private Visibility _stepVisibility = Visibility.Visible, _placeVisibility = Visibility.Collapsed;
        // ((Rework G10) A time that can't be set: the value stands where a stepper's does, with no buttons.)
        private Visibility _stepButtonsVisibility = Visibility.Visible;
        private string _valueTip = "";
        public Visibility StepButtonsVisibility { get => _stepButtonsVisibility; internal set => Set(ref _stepButtonsVisibility, value); }
        public string ValueTip { get => _valueTip; internal set => Set(ref _valueTip, value ?? ""); }
        public string Number { get => _number; internal set => Set(ref _number, value); }
        public string Title { get => _title; internal set => Set(ref _title, value ?? ""); }
        public string Note { get => _note; internal set => Set(ref _note, value ?? ""); }
        public string Value { get => _value; internal set => Set(ref _value, value ?? ""); }
        public Brush ValueBrush { get => _valueBrush; internal set => Set(ref _valueBrush, value); }
        public Brush ValueBorder { get => _valueBorder; internal set => Set(ref _valueBorder, value); }
        public string Range { get => _range; internal set => Set(ref _range, value ?? ""); }
        public bool CanLess { get => _canLess; internal set => Set(ref _canLess, value); }
        public bool CanMore { get => _canMore; internal set => Set(ref _canMore, value); }
        public string LessTip { get => _lessTip; internal set => Set(ref _lessTip, value ?? ""); }
        public string MoreTip { get => _moreTip; internal set => Set(ref _moreTip, value ?? ""); }
        public Visibility StepVisibility { get => _stepVisibility; internal set => Set(ref _stepVisibility, value); }
        public Visibility PlaceVisibility { get => _placeVisibility; internal set => Set(ref _placeVisibility, value); }
        public ICommand LessCommand { get; internal set; }
        public ICommand MoreCommand { get; internal set; }
        public ICommand PlaceCommand { get; internal set; }
    }

    // A phase's area on the draft's chart, numbered (a fleet action's: the enemy believed there, red and dashed).
    public sealed class PlanArea : Observable
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        public double Size { get; internal set; }
        public string Number { get; internal set; }
        public double BadgeLeft { get; internal set; }
        public double BadgeTop { get; internal set; }
        public Visibility HoldVisibility { get; internal set; }
        public Visibility ThreatVisibility { get; internal set; }
    }

    // The planning card in the right column (frame 1; frame 4b's Change, the type fixed): the type tiles and the coming ones, the target list,
    // the draft's chart (all its phases' areas, numbered) and its briefing (phases with their times, the facts, the staff's estimate); under
    // the column's scroll the rule and Cancel and ISSUE (PROPOSE TO <superior> in Career; ACCEPT on a change).
    public sealed partial class PlanCard : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _typesVisibility = Visibility.Visible, _fixedVisibility = Visibility.Collapsed, _changeNoteVisibility = Visibility.Collapsed,
            _draftVisibility = Visibility.Collapsed, _noTargetsVisibility = Visibility.Collapsed, _chartVisibility = Visibility.Collapsed, _noChartVisibility = Visibility.Collapsed,
            _warningVisibility = Visibility.Collapsed;
        private string _heading = "Plan an operation", _changeNote = "", _fixedName = "", _fixedCount = "", _targetHead = "", _noTargets = "", _name = "", _kind = "", _summary = "",
            _deadline = "", _reward = "", _ifFailed = "", _stakes = "", _estimate = "", _warning = "", _foot = "", _issueText = "ISSUE", _issueTip = "", _noChart = "";
        private Brush _estimateBrush;
        private bool _issueEnabled, _canCancel = true;
        public bool CanCancel
        {
            get => _canCancel;
            internal set { if (Set(ref _canCancel, value)) OnChanged(nameof(CancelTip)); }
        }
        public string CancelTip => CanCancel ? "Discard this unsent plan" : "Waiting for the host. A submitted plan cannot be withdrawn here.";
        private GridLength _typesWidth = new GridLength(52, GridUnitType.Star), _gapWidth = new GridLength(16);
        private ImageSource _chart;
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Heading { get => _heading; internal set => Set(ref _heading, value ?? ""); }
        public string Rule => "Pick a type and a target; set each phase's time, half to double its standard, at the same pay; place the hold areas on the map. "
                              + "A planned operation runs apart from the board's offers, one at a time, at most one a day; most types then wait 1 to 3 days before they can be planned again.";
        public string ChangeNote { get => _changeNote; internal set => Set(ref _changeNote, value ?? ""); }
        public Visibility ChangeNoteVisibility { get => _changeNoteVisibility; internal set => Set(ref _changeNoteVisibility, value); }
        // The types (none on a change: the type fixed, FixedName).
        public ObservableCollection<PlanTypeTile> Types { get; } = new ObservableCollection<PlanTypeTile>();
        public List<ComingTile> Coming { get; internal set; } = new List<ComingTile>();
        public Visibility TypesVisibility { get => _typesVisibility; internal set => Set(ref _typesVisibility, value); }
        public GridLength TypesWidth { get => _typesWidth; internal set => Set(ref _typesWidth, value); }
        public GridLength GapWidth { get => _gapWidth; internal set => Set(ref _gapWidth, value); }
        public Visibility FixedVisibility { get => _fixedVisibility; internal set => Set(ref _fixedVisibility, value); }
        public string FixedName { get => _fixedName; internal set => Set(ref _fixedName, value ?? ""); }
        public string FixedCount { get => _fixedCount; internal set => Set(ref _fixedCount, value ?? ""); }
        // The targets.
        public string TargetHead { get => _targetHead; internal set => Set(ref _targetHead, value ?? ""); }
        public ObservableCollection<PlanTargetRow> Targets { get; } = new ObservableCollection<PlanTargetRow>();
        public string NoTargets { get => _noTargets; internal set => Set(ref _noTargets, value ?? ""); }
        public Visibility NoTargetsVisibility { get => _noTargetsVisibility; internal set => Set(ref _noTargetsVisibility, value); }
        // The draft: its chart.
        public double ChartWidth => AdmiraltyList.ChartWidth;
        public double ChartHeight => AdmiraltyList.ChartHeight;
        public ImageSource Chart { get => _chart; internal set => Set(ref _chart, value); }
        public Visibility ChartVisibility { get => _chartVisibility; internal set => Set(ref _chartVisibility, value); }
        public string NoChart { get => _noChart; internal set => Set(ref _noChart, value ?? ""); }
        public Visibility NoChartVisibility { get => _noChartVisibility; internal set => Set(ref _noChartVisibility, value); }
        public ObservableCollection<PlanArea> Areas { get; } = new ObservableCollection<PlanArea>();
        public ObservableCollection<ChartPin> Pins { get; } = new ObservableCollection<ChartPin>();
        // The draft: its briefing.
        public Visibility DraftVisibility { get => _draftVisibility; internal set => Set(ref _draftVisibility, value); }
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Kind { get => _kind; internal set => Set(ref _kind, value ?? ""); }
        public string Summary { get => _summary; internal set => Set(ref _summary, value ?? ""); }
        public ObservableCollection<PlanPhaseRow> Phases { get; } = new ObservableCollection<PlanPhaseRow>();
        public string Deadline { get => _deadline; internal set => Set(ref _deadline, value ?? ""); }
        public string Reward { get => _reward; internal set => Set(ref _reward, value ?? ""); }
        public string IfFailed { get => _ifFailed; internal set => Set(ref _ifFailed, value ?? ""); }
        public string Stakes { get => _stakes; internal set => Set(ref _stakes, value ?? ""); }
        public string Estimate { get => _estimate; internal set => Set(ref _estimate, value ?? ""); }
        public Brush EstimateBrush { get => _estimateBrush; internal set => Set(ref _estimateBrush, value); }
        public string Warning { get => _warning; internal set => Set(ref _warning, value ?? ""); }
        public Visibility WarningVisibility { get => _warningVisibility; internal set => Set(ref _warningVisibility, value); }
        // Under the scroll.
        public string Foot { get => _foot; internal set => Set(ref _foot, value ?? ""); }
        public string IssueText { get => _issueText; internal set => Set(ref _issueText, value ?? ""); }
        public string IssueTip { get => _issueTip; internal set => Set(ref _issueTip, value ?? ""); }
        public bool IssueEnabled { get => _issueEnabled; internal set => Set(ref _issueEnabled, value); }
        public ICommand IssueCommand { get; internal set; }
        public ICommand CancelCommand { get; internal set; }
    }

    // ((The superior's answer shows in the card and stays as a message.) The superior's answer, at once (frame 3): who answers
    // (his portrait, name, post and the trait his voice comes from; a staff with no one person, its nation's flag), approved or not, and his
    // words as a naval message.
    public sealed class PlanAnswer : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _pictureVisibility = Visibility.Visible, _flagVisibility = Visibility.Collapsed, _traitVisibility = Visibility.Collapsed;
        private string _head = "", _verdict = "", _when = "", _name = "", _post = "", _trait = "", _priority = "", _from = "", _to = "", _subject = "";
        private Brush _verdictBrush, _traitBrush;
        private ImageSource _flag;
        private List<string> _lines = new List<string>();
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Head { get => _head; internal set => Set(ref _head, value ?? ""); }
        public string Verdict { get => _verdict; internal set => Set(ref _verdict, value ?? ""); }
        public Brush VerdictBrush { get => _verdictBrush; internal set => Set(ref _verdictBrush, value); }
        public string When { get => _when; internal set => Set(ref _when, value ?? ""); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public Visibility PictureVisibility { get => _pictureVisibility; internal set => Set(ref _pictureVisibility, value); }
        public ImageSource Flag { get => _flag; internal set => Set(ref _flag, value); }
        public Visibility FlagVisibility { get => _flagVisibility; internal set => Set(ref _flagVisibility, value); }
        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Post { get => _post; internal set => Set(ref _post, value ?? ""); }
        public string Trait { get => _trait; internal set => Set(ref _trait, value ?? ""); }
        public Brush TraitBrush { get => _traitBrush; internal set => Set(ref _traitBrush, value); }
        public Visibility TraitVisibility { get => _traitVisibility; internal set => Set(ref _traitVisibility, value); }
        public string Priority { get => _priority; internal set => Set(ref _priority, value ?? ""); }
        public string From { get => _from; internal set => Set(ref _from, value ?? ""); }
        public string To { get => _to; internal set => Set(ref _to, value ?? ""); }
        public string Subject { get => _subject; internal set => Set(ref _subject, value ?? ""); }
        public List<string> Lines { get => _lines; internal set => Set(ref _lines, value ?? new List<string>()); }
    }

    // ((Frame 2) What the planner hands the map to place: the banner's lines, the area's radius (the type's own: placed, not sized), the staff's
    // point (ghosted), and what a click on the sea does (Admiralty.SetArea: false when it can't be placed there). CampaignUI puts the window
    // away, Map/PlanPick places it and brings the window back.)
    internal sealed class PlanPlacing
    {
        public string Heading, What;
        public double RadiusNm;
        public GeoPoint Staff;
        public Func<GeoPoint, bool> Place;
    }

    // ((Frame 3(b)) Under way: PLANNED beside the phase's kind, for an operation of his own.)
    public sealed partial class OrderCard
    {
        private Visibility _plannedVisibility = Visibility.Collapsed;
        public Visibility PlannedVisibility { get => _plannedVisibility; internal set => Set(ref _plannedVisibility, value); }
    }

    // ((Frame 4a(b)) A phase given more time: "+12 h given" after it, in sand.)
    public sealed partial class FactLine
    {
        private string _extra = "";
        public string Extra { get => _extra; internal set => Set(ref _extra, value ?? ""); }
    }

    // ((Frames 4a and 4b) The briefing card's changes: More time and Call off beside Show on an operation under way (Ask for more time, Ask to
    // call off in Career), each with its cost; Change between Decline and ACCEPT on a staff offer.)
    public sealed partial class OrderBrief
    {
        private Visibility _changesVisibility = Visibility.Collapsed, _changeVisibility = Visibility.Collapsed;
        private string _moreTimeText = "More time", _moreTimeTip = "", _callOffText = "Call off", _callOffTip = "";
        private bool _moreTimeEnabled = true;
        private ICommand _moreTimeCommand, _callOffCommand, _changeCommand;
        public Visibility ChangesVisibility { get => _changesVisibility; internal set => Set(ref _changesVisibility, value); }
        public string MoreTimeText { get => _moreTimeText; internal set => Set(ref _moreTimeText, value ?? ""); }
        public string MoreTimeTip { get => _moreTimeTip; internal set => Set(ref _moreTimeTip, value ?? ""); }
        public bool MoreTimeEnabled { get => _moreTimeEnabled; internal set => Set(ref _moreTimeEnabled, value); }
        public ICommand MoreTimeCommand { get => _moreTimeCommand; internal set => Set(ref _moreTimeCommand, value); }
        public string CallOffText { get => _callOffText; internal set => Set(ref _callOffText, value ?? ""); }
        public string CallOffTip { get => _callOffTip; internal set => Set(ref _callOffTip, value ?? ""); }
        public ICommand CallOffCommand { get => _callOffCommand; internal set => Set(ref _callOffCommand, value); }
        public Visibility ChangeVisibility { get => _changeVisibility; internal set => Set(ref _changeVisibility, value); }
        public ICommand ChangeCommand { get => _changeCommand; internal set => Set(ref _changeCommand, value); }
        public string ChangeTip => "Open the offer as a draft: another target, the phase times; accept it changed";
        // ((Rework G4) Decline's and ACCEPT's terms: Theatre Commander's renown, Career's promotion points: FillChanges.)
        private string _declineTip = "Turn it down, at no cost", _acceptTip = "Take it on: points and renown if done in time, renown lost if not";
        public string DeclineTip { get => _declineTip; internal set => Set(ref _declineTip, value ?? ""); }
        public string AcceptTip { get => _acceptTip; internal set => Set(ref _acceptTip, value ?? ""); }
    }

    // (Rework G5) The ADMIRALTY window's operation planner, its answer card and the changes to operations:
    // AdmiraltyViewModel's Orders tab, hooked in by RefreshOrders (RefreshPlanner), BuildBrief (MarkGiven, FillChanges),
    // FillUnderWay (PLANNED) and Select (PlannerSelected). The engine is Sim/AdmiraltyPlans. Built on clicks only: the type's targets and
    // their drafts when a type is chosen, a draft again when a target is, its times and areas as set; the 0.25 s refresh compares integers
    // (the orders' walk, the mode, his post) and makes nothing while they stand.
    public sealed partial class AdmiraltyViewModel
    {
        private static readonly Brush Ink = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));
        private static readonly Brush Sand = new SolidColorBrush(Color.FromArgb(255, 0xD5, 0xA8, 0x76));
        private static readonly Brush Lines = new SolidColorBrush(Color.FromArgb(255, 0x3F, 0x41, 0x47));
        // (The later special operations, G8, G10, G11: dimmed until each update adds its type to Admiralty.PlanTypes. (Rework G7) Land strike has. (CSAR) A rescue has none: it exists only once crews are down.)
        // ((Rework G10, G11) Front support and Ivy Bells have. ((Rework G8) So has the SEAL insertion: none is left, and the row is not drawn.)
        private static readonly string[] ComingTypes = { };

        private PlanSwitch _planSwitch;
        private PlanCard _planner;
        private PlanAnswer _answer;
        private Visibility _briefShownVisibility = Visibility.Visible;
        private readonly ViewSignature _planSignature = new ViewSignature();
        private bool _planning, _planChartLost, _planPainting, _briefWatched, _draftMoved;
        // (A change of the staff's offer, else a plan of his own; the type chosen, the target's row and its draft.)
        private AdmiraltyOperation _changing;
        private OperationTemplate _planType;
        private PlanTargetRow _planRow;
        private PlanDraft _draft, _submittedPlan, _phaseDraft;
        private bool AwaitingPlan => _submittedPlan != null && _submittedPlan == _draft;
        private readonly Dictionary<OperationTemplate, List<PlanTarget>> _planTargets = new Dictionary<OperationTemplate, List<PlanTarget>>();
        // (The operation the answer card is about: kept while it is the one selected.)
        private int _answerOperation;
        // (The types waiting on their own wait as the tiles were last filled: Admiralty.PlanTypesWaiting's bits.)
        private int _tilesWaiting;

        public PlanSwitch PlanSwitch => _planSwitch ??= new PlanSwitch { Command = Command("Admiralty plan operation", TogglePlanner) };
        public PlanCard Planner => _planner ??= MakePlanner();
        public PlanAnswer SuperiorAnswer => _answer ??= new PlanAnswer();
        // (The selected order's briefing, put aside while the planner has the column.)
        public Visibility BriefShownVisibility { get => _briefShownVisibility; private set => Set(ref _briefShownVisibility, value); }
        // ((Frame 2) Place on map: CampaignUI's (the window put away, Map/PlanPick, the window back); null, or why not.)
        internal Func<PlanPlacing, string> PlaceOnMap { get; set; }
        internal bool Planning => _planning;
        internal PlanDraft PlanningDraft => _draft;

        private PlanCard MakePlanner()
        {
            var card = new PlanCard();
            HookStrikeFirst(card);
            card.IssueCommand = Command("Admiralty plan issue", IssuePlan);
            card.CancelCommand = Command("Admiralty plan cancel", () =>
            {
                if (AwaitingPlan) return;
                ClosePlanner();
                HideAnswer();
                Refresh();
            });
            // ((Rework G11, Ivy Bells) A campaign with no cable has no tile for one.)
            foreach (OperationTemplate type in Admiralty.PlanTypes.Where(p => p != OperationTemplate.CableTap || _sim.State.Definition.cableTap != null))
            {
                OperationTemplate t = type;
                card.Types.Add(new PlanTypeTile { Template = t, Name = TypeName(t), Command = Command("Admiralty plan type", () => ChooseTypeClick(t)) });
            }
            var coming = ComingTypes.Select(n => new ComingTile { Name = n, TileVisibility = Visibility.Visible, NoteVisibility = Visibility.Collapsed }).ToList();
            if (coming.Count > 0)
                coming.Add(new ComingTile { Name = ComingTypes.Length == 1 ? "comes with a later update" : "come with a later update", TileVisibility = Visibility.Collapsed, NoteVisibility = Visibility.Visible });
            card.Coming = coming;
            card.ComingVisibility = coming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return card;
        }

        // ---- The refresh (RefreshOrders): the PLAN button by post and the one-at-a-time and one-a-day rules; nothing while its inputs stand ----

        // Guest projection replaces operations even when an offer did not change.
        // Resolve by the original identity before the panel refresh and again on click.
        private bool CurrentStaffOffer(CampaignState state)
        {
            if (_changing == null || !SharedControl) return true;
            foreach (var live in state.Operations)
            {
                if (live.Id != _changing.Id || !state.IsPlayerSide(live.SideId)) continue;
                if (live.Status != OrderStatus.Offered || live.Template != _changing.Template) break;
                _changing = live;
                return true;
            }
            ClosePlanner();
            _pictures?.Alert("This staff offer is no longer open. Check the Admiralty board.");
            return false;
        }

        private void RefreshPlanner(CampaignState state)
        {
            // The projected offer can close in this very tick because this
            // player accepted it. Let the matching receipt resolve it first.
            if (_planning && _changing == null && _sim.GuestView) _sim.RemoteSeat?.PlanningCoasts();
            if (AwaitingPlan) return;
            CurrentStaffOffer(state);
            bool lost = _planChartLost;
            // (The day's limit running out changes nothing else, and greys or frees the button all the same.)
            // (The types' own waits too: one ending frees its tile.)
            int waiting = _sim.Admiralty.PlanTypesWaiting();
            if (!_planSignature.Begin().Add(_ordersHash).Add(Career.On(state)).Add(state.Command?.PlayerNodeId ?? 0).Add(state.Now < state.NextPlanned)
                .Add(state.CableTap.Used).Add(state.CableTap.NextOffer.Ticks).Add(state.Now < state.CableTap.NextOffer)
                .Add(state.Seal.NextOffer.Ticks).Add(state.Now < state.Seal.NextOffer)
                .Add(_sim.GuestView && _planning ? _sim.GuestOrdersRevision : 0).Add(waiting).Changed() && !lost)
                return;
            Built("planner");
            _planChartLost = false;
            FillPlanSwitch(state);
            if (!_planning)
                return;
            if (waiting != _tilesWaiting && _changing == null)
            {
                foreach (PlanTypeTile tile in Planner.Types)
                {
                    int bit = 1 << Array.IndexOf(Admiralty.PlanTypes, tile.Template);
                    if (((waiting ^ _tilesWaiting) & bit) == 0)
                        continue;
                    // (Its wait over: its targets weighed now, as on a click.)
                    if ((waiting & bit) == 0)
                        _planTargets[tile.Template] = _sim.Admiralty.PlanTargets(tile.Template);
                    FillTile(tile, _planTargets.TryGetValue(tile.Template, out List<PlanTarget> targets) ? targets : new List<PlanTarget>());
                }
            }
            if (_changing == null && SharedControl)
                foreach (var tile in Planner.Types)
                    if (tile.Template is OperationTemplate.SealInsertion or OperationTemplate.CableTap)
                    {
                        var available = _sim.Admiralty.PlanTargets(tile.Template);
                        _planTargets[tile.Template] = available;
                        FillTile(tile, available);
                    }
            _tilesWaiting = waiting;
            // (A plan of his own and the board no longer his: the planner put away.)
            if (_changing == null && PlanSwitch.Visibility != Visibility.Visible || _changing != null && _sim.Admiralty.ChangeRefused(_changing) != null)
            {
                ClosePlanner();
                return;
            }
            if (_draft != null)
                Planner.Name = $"Operation {_sim.Admiralty.NextName(state.PlayerSideId)}";
            if (lost)
                PaintPlanChart(state);
        }

        private void FillPlanSwitch(CampaignState state)
        {
            CommandNode post = Career.PlayerNode(state);
            bool may = !Career.On(state) || post != null && Admiralty.OrdersLevel(post) is CommandLevel.Fleet or CommandLevel.Theatre;
            string refused = may ? _sim.Admiralty.PlanRefused(state.PlayerSideId) : null;
            PlanSwitch.Visibility = may ? Visibility.Visible : Visibility.Collapsed;
            PlanSwitch.Enabled = refused == null;
            PlanSwitch.Tip = refused ?? "Plan an operation of your own: it runs apart from the board's offers, one at a time, at most one a day";
            PlanSwitch.On = _planning && _changing == null;
        }

        // ---- Opening and closing ----

        private void TogglePlanner()
        {
            if (AwaitingPlan) return;
            if (_planning && _changing == null)
            {
                ClosePlanner();
                Refresh();
                return;
            }
            OpenPlanner(null);
        }

        // The planner opened: a plan of his own (every type's targets weighed once: a type with none greyed), or `change`, the staff's offer
        // changed (its type fixed, its own target first: the staff's pick).
        private void OpenPlanner(AdmiraltyOperation change)
        {
            if (AwaitingPlan) return;
            // ((Tutorial lessons 7 to 10) Planning shut while the lessons have not opened it ("admiralty.plan", by none).)
            if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))
                return;
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            string refused = change == null ? admiralty.PlanRefused(state.PlayerSideId) : admiralty.ChangeRefused(change);
            // (An offer that can't be redrawn on its own target: refused, never another target preselected in its place.)
            PlanDraft own = null;
            if (refused == null && change != null && (own = admiralty.ChangeDraft(change)) == null)
                refused = Admiralty.NotRedrawn;
            if (refused != null)
            {
                _pictures?.Alert(refused);
                return;
            }
            WatchBrief();
            HideAnswer();
            if (_planning)
                ClosePlanner();
            _planning = true;
            if (change == null && _sim.GuestView) _sim.RemoteSeat?.PlanningCoasts();
            _changing = change;
            _planTargets.Clear();
            _strikeFirst = true;
            PlanCard card = Planner;
            card.Heading = change == null ? "Plan an operation" : "Change the staff's offer";
            card.ChangeNote = change == null ? "" : $"Operation {change.Name} · another target, other phase times; the pay stays the same";
            card.ChangeNoteVisibility = change == null ? Visibility.Collapsed : Visibility.Visible;
            card.TypesVisibility = change == null ? Visibility.Visible : Visibility.Collapsed;
            card.FixedVisibility = change == null ? Visibility.Collapsed : Visibility.Visible;
            card.TypesWidth = change == null ? new GridLength(52, GridUnitType.Star) : new GridLength(0);
            card.GapWidth = change == null ? new GridLength(16) : new GridLength(0);
            if (change == null)
            {
                OperationTemplate first = Admiralty.PlanTypes[0];
                bool found = false;
                foreach (PlanTypeTile tile in card.Types)
                {
                    List<PlanTarget> targets = admiralty.PlanTargets(tile.Template);
                    _planTargets[tile.Template] = targets;
                    FillTile(tile, targets);
                    if (tile.Enabled && !found)
                    {
                        first = tile.Template;
                        found = true;
                    }
                }
                _tilesWaiting = admiralty.PlanTypesWaiting();
                ChooseType(first);
            }
            else
            {
                _planType = change.Template;
                List<PlanTarget> targets = admiralty.PlanTargets(change.Template).Where(t => t.Key != own.Target.Key).ToList();
                targets.Insert(0, own.Target);
                _planTargets[_planType] = targets;
                card.FixedName = TypeName(_planType);
                card.FixedCount = AdmiraltyList.PhaseCount(own.Phases.Count);
                BuildTargets(own);
            }
            card.Visibility = Visibility.Visible;
            BriefShownVisibility = Visibility.Collapsed;
            // (A plan of his own is about no card: none edged while it has the column; a change, its offer's.)
            if (change == null)
                foreach (OrderCard c in Offers.Concat(UnderWay))
                    c.Selected = false;
            FillPlanSwitch(state);
            Built("planner opened");
        }

        // The planner put away (Cancel, issued, another card selected, the board no longer his): the selected order's briefing again, its chart
        // painted again (the planner's took the window's one chart texture).
        private void ClosePlanner()
        {
            if (!_planning)
                return;
            _planning = false;
            if (_sim.GuestView) _sim.RemoteSeat?.EndPlanning();
            _submittedPlan = null;
            Planner.CanCancel = true;
            _changing = null;
            _draft = null;
            _planRow = null;
            Planner.Visibility = Visibility.Collapsed;
            Planner.Targets.Clear();
            Planner.Areas.Clear();
            Planner.Pins.Clear();
            Planner.Forces.Clear();
            Planner.ChartTargets.Clear();
            Planner.Chart = null;
            BriefShownVisibility = Visibility.Visible;
            PlanSwitch.On = false;
            foreach (OrderCard c in Offers.Concat(UnderWay))
                c.Selected = c.Key == _selectedKey;
            _chartSignature.Reset();
            _briefSignature.Reset();
        }

        // (Select's hook) Another card chosen: the planner put away; the answer card kept only over the operation it is about.
        private void PlannerSelected(AdmiraltyOperation operation)
        {
            ClosePlanner();
            if (operation == null || operation.Id != _answerOperation)
                HideAnswer();
        }

        // The brief's chart painted while the planner is open (another order selected under it): the planner's painted again at the next tick.
        private void WatchBrief()
        {
            if (_briefWatched)
                return;
            _briefWatched = true;
            Brief.PropertyChanged += BriefChanged;
        }

        private void BriefChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_planning && !_planPainting && e.PropertyName == nameof(OrderBrief.Chart))
                _planChartLost = true;
        }

        // ---- The type and the target ----

        private void ChooseTypeClick(OperationTemplate type)
        {
            if (!_planning || _changing != null || AwaitingPlan)
                return;
            HideAnswer();
            // (Its targets weighed again on the click: the sea moved on since the planner opened.)
            List<PlanTarget> targets = _sim.Admiralty.PlanTargets(type);
            _planTargets[type] = targets;
            PlanTypeTile tile = Planner.Types.FirstOrDefault(t => t.Template == type);
            if (tile != null)
            {
                FillTile(tile, targets);
                if (!tile.Enabled)
                    return;
            }
            ChooseType(type);
        }

        // A type tile's state: greyed with its reason while its own wait runs (Admiralty.PlanTypeRefused: the time it
        // can be planned again), or while it has no target; else its phases and rule.
        private void FillTile(PlanTypeTile tile, List<PlanTarget> targets)
        {
            string waiting = _sim.Admiralty.PlanTypeRefused(tile.Template);
            tile.Enabled = waiting == null && targets.Count > 0;
            tile.Count = waiting != null ? $"after {TimeText.At(_sim.Admiralty.PlanTypeNext(tile.Template), _sim.State.Now)}" : tile.Enabled ? CountOf(tile.Template) : OffOf(tile.Template);
            tile.Tip = waiting ?? (tile.Enabled ? $"{tile.Name}: {TypeRule(tile.Template)}" : OffWhy(tile.Template));
            // ((Rework G8) "not now" while one is open or the week after the last runs.)
            if (!tile.Enabled && waiting == null && tile.Template == OperationTemplate.SealInsertion)
                FillSealTileOff(tile);
            if (_sim.GuestView && tile.Template == OperationTemplate.SealInsertion &&
                _sim.Admiralty.SharedCoasts == null && _sim.Admiralty.SealPlanRefused() == null)
            {
                tile.Count = "checking";
                tile.Tip = "Waiting for the host to confirm surveyed landing sites.";
            }
        }

        private void ChooseType(OperationTemplate type)
        {
            _planType = type;
            foreach (PlanTypeTile tile in Planner.Types)
                tile.On = tile.Template == type;
            BuildTargets(null);
        }

        // The type's targets with their drafts (the staff's estimate on each: his ships in time, the mark), nearest first; the first that can be
        // planned chosen. `own`: a change's own target and draft, first.
        private void BuildTargets(PlanDraft own)
        {
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            PlanCard card = Planner;
            card.TargetHead = $"TARGET · {TargetHint(_planType)}";
            var rows = new List<PlanTargetRow>();
            foreach (PlanTarget target in _planTargets.TryGetValue(_planType, out List<PlanTarget> list) ? list : new List<PlanTarget>())
            {
                bool staff = own != null && target == own.Target;
                PlanDraft draft = staff ? own : admiralty.Draft(_planType, target);
                if (draft != null)
                    rows.Add(MakeTargetRow(state, target, draft, staff));
            }
            Replace(card.Targets, rows);
            card.NoTargets = rows.Count == 0 ? "None can be planned now." : "";
            card.NoTargetsVisibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SelectTarget(rows.FirstOrDefault(), fresh: false);
        }

        private PlanTargetRow MakeTargetRow(CampaignState state, PlanTarget target, PlanDraft draft, bool staff)
        {
            // ((Rework G7) A land strike's row says what the target is.)
            // ((Rework G10) A front's, that it is being fought.)
            // ((Rework G8) An insertion's, the base's kind.)
            var row = new PlanTargetRow { Target = target, Draft = draft, StaffPick = staff, Name = target.Name, Note = staff ? "  the staff's pick" : target.FrontId != null ? "  being fought" : target.Reach != null ? $"  {Admiralty.StrikeKindWord(target.StrikeKind).ToLowerInvariant()}"
                : draft.Template == OperationTemplate.SealInsertion ? SealRowNote(target) : "" };
            if (SharedControl && draft.Template == OperationTemplate.ConvoyRun)
                row.ConvoyLeg = Core.Multiplayer.DecisionGuard.RunLeg(state, target);
            if (SharedControl && draft.Template == OperationTemplate.SealInsertion)
                row.InsertionTerms = Core.Multiplayer.SharedPlanning.InsertionTerms(draft);
            row.SelectCommand = Command("Admiralty plan target", () => ChooseTarget(row));
            row.OriginalAreas = draft.Phases.Select(p => p.Area).ToArray();
            double nm = target.Nm > 0 || !staff ? target.Nm : NearestOfOurs(state, target.At);
            row.Distance = nm > 0 ? $"{nm.ToString("N0", CultureInfo.InvariantCulture)} nm" : "";
            if (Point(target))
            {
                row.PlaceVisibility = Visibility.Visible;
                row.PlaceCommand = Command("Admiralty plan place target", () =>
                {
                    if (_planRow != row)
                        ChooseTarget(row);
                    if (_planRow == row && Planner.Targets.Contains(row)) PlacePhase(0);
                });
            }
            FillTargetRow(row);
            return row;
        }

        private static bool Point(PlanTarget target) => target.Key != null && target.Key.StartsWith("point:", StringComparison.Ordinal);

        // The miles from his nearest group (his command's in Career) to a place: a changed offer's own target, which PlanTargets didn't measure.
        private double NearestOfOurs(CampaignState state, GeoPoint at)
        {
            double nearest = 0;
            foreach (TaskForce t in state.TaskForces)
                if (state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t))
                {
                    double nm = GeoPoint.DistanceNm(t.Position, at);
                    if (nearest == 0 || nm < nearest)
                        nearest = nm;
                }
            return nearest;
        }

        private static void FillTargetRow(PlanTargetRow row)
        {
            PlanDraft d = row.Draft;
            // ((Rework G7) A land strike's reach is in aircraft and missiles.)
            if (d.Template == OperationTemplate.LandStrike || d.Template == OperationTemplate.FrontSupport)
            {
                FillStrikeRow(row, d);
                return;
            }
            bool point = Point(row.Target), shortOf = d.InReach < d.Needed;
            string boats = d.Template == OperationTemplate.CableTap ? "submarine" : "ship";
            // ((Rework G8) An insertion's: "1 submarine" under IN TIME.)
            row.InTime = d.Template == OperationTemplate.SealInsertion ? SealInTime(d.InReach) : $"{d.InReach} {boats}{(d.InReach == 1 ? "" : "s")} in time";
            row.InTimeBrush = shortOf ? WarnText : Ink;
            row.InTimeVisibility = point ? Visibility.Collapsed : Visibility.Visible;
            row.ShortVisibility = !point && shortOf ? Visibility.Visible : Visibility.Collapsed;
            row.WarnVisibility = !point && !shortOf && d.Warning != null ? Visibility.Visible : Visibility.Collapsed;
            row.MarkTip = shortOf ? $"{d.InReach} of the {d.Needed} needed can be there in time." : d.Warning ?? "";
            row.Tip = Capital(d.Operation.Summary);
        }

        // A target clicked: its draft written again (the times back to the type's), the answer of the last one put away.
        private void ChooseTarget(PlanTargetRow row)
        {
            if (!_planning || AwaitingPlan || row == null || !Planner.Targets.Contains(row))
                return;
            HideAnswer();
            SelectTarget(row, fresh: true);
        }

        private void SelectTarget(PlanTargetRow row, bool fresh)
        {
            _planRow = row;
            foreach (PlanTargetRow r in Planner.Targets)
                r.Selected = r == row;
            // ((Rework G7) A landing's first target too: drawn with its strike first when the tick says so.)
            // Placeable guest drafts retain their own point and original baseline.
            // Rebuilding from Target.At would treat an edited point as the default.
            if (row != null && (fresh || WantsFirst(row.Target)) &&
                !(_sim.GuestView && Enumerable.Range(0, row.Draft.Phases.Count).Any(row.Draft.Placeable)))
            {
                PlanDraft again = row.StaffPick && _changing != null ? _sim.Admiralty.ChangeDraft(_changing) : _sim.Admiralty.Draft(_planType, row.Target, WantsFirst(row.Target));
                if (again != null)
                {
                    row.Draft = again;
                    row.OriginalAreas = again.Phases.Select(p => p.Area).ToArray();
                    row.Target = again.Target;
                    FillTargetRow(row);
                }
            }
            _draft = row?.Draft;
            _draftMoved = false;
            FillDraft();
            PaintPlanChart(_sim.State);
        }

        // ---- The draft ----

        private void FillDraft()
        {
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            PlanCard card = Planner;
            PlanDraft d = _draft;
            bool career = Career.On(state);
            string superior = career ? Career.SuperiorName(state) ?? "your superior" : null;
            string to = career ? SuperiorPost(state) : null;
            card.DraftVisibility = d != null ? Visibility.Visible : Visibility.Collapsed;
            card.IssueEnabled = d != null && !AwaitingPlan;
            card.CanCancel = !AwaitingPlan;
            card.IssueText = AwaitingPlan ? "WAITING FOR HOST" : career ? $"PROPOSE TO {to.ToUpperInvariant()}" : _changing != null ? "ACCEPT" : "ISSUE";
            card.IssueTip = career
                ? _changing != null ? $"Ask {superior} to change the offer so; the answer comes at once" : $"Send it to {superior}; the answer comes at once"
                : _changing != null ? "Accept the offer as changed" : "Issue it: under way at once; it pays as any operation";
            card.Foot = _changing != null
                ? career ? $"{to} answers at once. Changed, the offer stays on the board until the same hour, at the same pay." : "Accepted as changed, it pays the same. The board's other offers are withdrawn, as ever."
                // ((Rework G10) What the answer depends on.)
                : career ? $"{to} answers at once: yes when enough of your {(d?.Template == OperationTemplate.FrontSupport ? "aircraft" : "ships")} can be there in time. A planned operation runs apart from the board's offers, one at a time, at most one a day."
                : "A planned operation runs apart from the board's offers, one at a time, at most one a day. Issued, it starts at once.";
            if (d == null)
            {
                card.Phases.Clear();
                return;
            }
            if (!AwaitingPlan) card.Name = $"Operation {admiralty.NextName(state.PlayerSideId)}";
            card.Kind = $"{AdmiraltyList.OperationTag} · {OrderBriefing.TemplateName(d.Template)} · "
                        // ((Rework G10))
                        + (_changing != null ? $"the staff's offer {_changing.Name}, changed by you" : career ? (d.Template == OperationTemplate.FrontSupport ? "your plan, not yet proposed" : $"your plan, to propose to {to}") : "your plan, not yet issued");
            card.Summary = d.Template == OperationTemplate.LandStrike ? Admiralty.StrikePlanGoal(d.Target.StrikeKind, d.Target.Name) : Capital(d.Operation.Summary);
            if (_changing != null)
                card.FixedCount = AdmiraltyList.PhaseCount(d.Phases.Count);
            FillPlanHeads(d);
            // ((Rework G8) THE STAFF'S TARGET THERE.)
            FillSealDraft(card, d);
            FillStrikeFirst();
            FillPhases();
            FillFacts(state);
        }

        // The phases with their times: the stepper bounded by the engine's (HoursBounds), a step of 12 h (3 h under two days).
        private void FillPhases()
        {
            PlanCard card = Planner;
            PlanDraft d = _draft;
            Admiralty admiralty = _sim.Admiralty;
            // A queued row command cannot be rebound to another target just
            // because the new plan has a step at the same index.
            if (SharedControl && _phaseDraft != d)
            {
                card.Phases.Clear();
                _phaseDraft = d;
            }
            while (card.Phases.Count > d.Phases.Count)
                card.Phases.RemoveAt(card.Phases.Count - 1);
            while (card.Phases.Count < d.Phases.Count)
            {
                int i = card.Phases.Count;
                card.Phases.Add(new PlanPhaseRow
                {
                    LessCommand = Command("Admiralty plan less time", () => { if (!SharedControl || d == _draft) Step(i, -1); }),
                    MoreCommand = Command("Admiralty plan more time", () => { if (!SharedControl || d == _draft) Step(i, 1); }),
                    PlaceCommand = Command("Admiralty plan place", () => { if (!SharedControl || d == _draft) PlacePhase(i); }),
                });
            }
            for (int i = 0; i < d.Phases.Count; i++)
            {
                AdmiraltyOrder phase = d.Phases[i];
                PlanPhaseRow row = card.Phases[i];
                row.Number = $"{i + 1}";
                // ((Rework G7) A strike's row says "Strike Chinhae", what it is being in the note beside it; its rule and its reach; the line under an optional one.)
                // ((Rework G10) A Front support phase says what it is about: its target is picked as it begins, so there is none to name here.)
                row.Title = phase.Kind == OrderKind.LandStrike && !phase.PickedAsItBegins ? $"Strike {_sim.State.Base(phase.BaseId)?.name}" : Capital(phase.Title);
                string note = phase.IsAirSupport ? $"a squadron of yours from AIR OPS · {phase.Required} days at the front"
                    : phase.PickedAsItBegins ? $"{Admiralty.StrikeRule(phase.StrikeTarget)} · target picked as this phase begins"
                    : phase.Kind == OrderKind.LandStrike ? $"{Admiralty.StrikeRule(phase.StrikeTarget)} · in reach: {d.Strike?.Counted}" : PhaseNote(phase);
                row.Note = note != null ? $" · {note}" : "";
                row.Under = phase.Optional ? "If this phase fails or runs out of time the landing goes on; only this phase's reward is lost." : "";
                row.UnderVisibility = phase.Optional ? Visibility.Visible : Visibility.Collapsed;
                row.PlaceVisibility = !AwaitingPlan && d.Placeable(i) ? Visibility.Visible : Visibility.Collapsed;
                // ((Rework G10) Air support's time stands, fixed like the order.)
                if (phase.IsAirSupport)
                {
                    row.StepVisibility = Visibility.Visible;
                    row.StepButtonsVisibility = Visibility.Hidden;
                    row.Value = Span(phase.DurationHours);
                    row.ValueBrush = White;
                    row.ValueBorder = Lines;
                    row.ValueTip = $"An air support order runs {Days(phase.DurationHours)} days and needs {phase.Required} days of aircraft at the front inside them";
                    row.CanLess = row.CanMore = false;
                    row.Range = "fixed, like the order";
                    continue;
                }
                row.StepButtonsVisibility = Visibility.Visible;
                row.ValueTip = "This phase's time: half to double its standard, at the same pay";
                if (!d.Timeable(i))
                {
                    row.StepVisibility = Visibility.Collapsed;
                    row.Range = "set by the convoy's arrival";
                    continue;
                }
                (double least, double most) = admiralty.HoursBounds(d, i);
                double value = phase.DurationHours, standard = d.Standard[i];
                bool changed = _changing != null && Math.Abs(value - standard) > 0.01;
                row.StepVisibility = Visibility.Visible;
                row.Value = Span(value);
                row.ValueBrush = changed ? Sand : White;
                row.ValueBorder = changed ? Sand : Lines;
                row.CanLess = !AwaitingPlan && value > least + 0.01;
                row.CanMore = !AwaitingPlan && value < most - 0.01;
                row.LessTip = row.CanLess ? "Less time (at least half the standard)" : $"At its least: {Span(least)}";
                row.MoreTip = row.CanMore ? "More time (at most double the standard)" : $"At its most: {Span(most)}";
                row.Range = changed ? $"the staff's: {Span(standard)}" : $"{RangeText(least, most)} · same pay";
            }
        }

        // What a phase asks, short: a hold's ships, miles and hours; a raid's tonnes.
        private static string PhaseNote(AdmiraltyOrder phase)
        {
            if (phase.Kind == OrderKind.CableTap)
                return $"{phase.Required} h in a {phase.AreaNm:0} nm ring";
            // ((Rework G8))
            if (phase.Kind == OrderKind.SealInsertion)
                return "played by you, a submarine alone";
            if (AdmiraltyList.CountsHours(phase) && phase.AreaNm > 0 && phase.Required > 0)
                return $"{Admiralty.HoldWarships} {(phase.Kind == OrderKind.ClearRoute ? "ASW ships" : "warships")} within {phase.AreaNm:0} nm, {phase.Required} h in all";
            if (phase.Kind == OrderKind.Interdict && phase.OnLanes && phase.Required > 0)
                return $"about {Lanes.AboutTonnes(phase.Required)} on its lanes";
            return null;
        }

        private void FillFacts(CampaignState state)
        {
            PlanCard card = Planner;
            PlanDraft d = _draft;
            bool career = Career.On(state);
            double hours = 0;
            int renown = d.Operation.BonusRenown, points = d.Operation.BonusPoints;
            foreach (AdmiraltyOrder phase in d.Phases)
            {
                hours += phase.DurationHours;
                renown += phase.RewardRenown;
                points += phase.RewardPoints;
            }
            card.Deadline = $"{AdmiraltyList.PhaseCount(d.Phases.Count)}, up to {Span(hours)} in all";
            card.Reward = career ? $"+{Admiralty.OperationPoints} promotion points" : $"+{renown * Admiralty.RewardMultiplier} renown · +{points * Admiralty.RewardMultiplier} points";
            card.IfFailed = (career ? $"−{Admiralty.OperationPoints} promotion points" : $"−{d.Operation.PenaltyRenown} renown") + ". Calling it off costs the same.";
            double will = WarWill.Rules(state).operation;
            card.Stakes = WarWill.On(state) ? $"War will: +{will:0} if done, −{will:0} if failed or called off" : "No war will at stake";
            bool shortOf = d.InReach < d.Needed;
            AdmiraltyOrder first = d.Phases.FirstOrDefault();
            string need = d.Needed <= 1 ? "one group is enough" : $"of the {d.Needed} {(first?.Kind == OrderKind.ClearRoute ? "anti-submarine ships" : "warships")} needed";
            card.Estimate = $"{d.InReach} of your ships can be there in time, {need}.";
            card.EstimateBrush = shortOf ? WarnText : White;
            // (The engine's warning begins with the shortfall when short: said once, by the estimate above.)
            string warning = d.Warning ?? "";
            if (shortOf && (warning.StartsWith("Too few", StringComparison.Ordinal) || warning.StartsWith("Nothing of ours", StringComparison.Ordinal)))
            {
                int cut = warning.IndexOf("). ", StringComparison.Ordinal);
                warning = cut >= 0 ? warning.Substring(cut + 3) : "";
            }
            card.Warning = warning.Trim();
            // ((Rework G11, Ivy Bells) Nothing but what the tap tells, and three a war.)
            if (d.Template == OperationTemplate.CableTap)
            {
                card.Reward = career ? $"+{Admiralty.OrderPoints} promotion points · {Admiralty.TapReward.ToLowerInvariant()}" : Admiralty.TapReward;
                card.IfFailed = "Nothing. Calling it off costs nothing.";
                card.Stakes = $"{Ordinal(state.CableTap.Used + 1)} of {Admiralty.CableTapsAWar} this war, {Admiralty.CableGapDays:0} days apart";
                card.Estimate = $"{d.InReach} of your submarines can be there in time; one is enough.";
            }
            // ((Rework G8) The eyes ashore, one at a time, the boats in reach by name.)
            if (d.Template == OperationTemplate.SealInsertion)
                FillSealPlanFacts(state, card, d, points, renown);
            card.WarningVisibility = card.Warning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillPlanStrikeFacts(state, d, card.Estimate);
        }

        // A phase's time a step longer or shorter (12 h, 3 h under two days), within its bounds: the same pay.
        private void Step(int phase, int sign)
        {
            PlanDraft d = _draft;
            if (!_planning || AwaitingPlan || d == null || !d.Timeable(phase))
                return;
            double step = d.Standard[phase] >= 48 ? 12 : 3;
            _sim.Admiralty.SetHours(d, phase, d.Phases[phase].DurationHours + sign * step);
            if (_planRow != null)
                FillTargetRow(_planRow);
            FillPhases();
            FillFacts(_sim.State);
        }

        // ((Frame 2) Place on map: the window put away and the area placed on the map at the type's radius (CampaignUI, Map/PlanPick); a click on
        // the sea sets it (SetArea), the window back with the draft as placed.)
        private void PlacePhase(int phase)
        {
            PlanDraft d = _draft;
            if (!_planning || AwaitingPlan || d == null || !d.Placeable(phase))
                return;
            if (PlaceOnMap == null)
            {
                _pictures?.Alert("The map can't take an area now.");
                return;
            }
            AdmiraltyOrder order = d.Phases[phase];
            var request = new PlanPlacing
            {
                Heading = $"PLACING · OPERATION {_sim.Admiralty.NextName(_sim.State.PlayerSideId)}, PHASE {phase + 1}",
                What = order.Kind == OrderKind.Barrier ? "the barrier" : "the submarine hunt's area",
                RadiusNm = order.AreaNm,
                Staff = order.Area,
                Place = at => PlacedAt(d, phase, at),
            };
            if (PlaceOnMap(request) is string refused)
                _pictures?.Alert(refused);
        }

        private bool PlacedAt(PlanDraft draft, int phase, GeoPoint at)
        {
            if (!_planning || AwaitingPlan || draft != _draft)
                return false;
            if (!_sim.Admiralty.SetArea(draft, phase, at))
            {
                _pictures?.Alert("No sea there to hold: place it on the sea.");
                return false;
            }
            _draftMoved = true;
            if (_planRow != null)
                FillTargetRow(_planRow);
            FillDraft();
            PaintPlanChart(_sim.State);
            return true;
        }

        // The draft's chart: framed round all its phases' areas (their middle, the farthest edge as ChartFrame's reach), each area numbered,
        // the bases near it; painted on clicks only.
        private void PaintPlanChart(CampaignState state)
        {
            PlanCard card = Planner;
            card.Areas.Clear();
            card.Pins.Clear();
            card.Forces.Clear();
            card.ChartTargets.Clear();
            card.FrontLine = null;
            PlanDraft d = _draft;
            var areas = new List<(AdmiraltyOrder Phase, int Number)>();
            if (d != null)
                for (int i = 0; i < d.Phases.Count; i++)
                    if (AdmiraltyList.HasArea(d.Phases[i]))
                        areas.Add((d.Phases[i], i + 1));
            if (areas.Count == 0 || _sim.Nav?.Heights == null)
            {
                _planPainting = true;
                card.Chart = null;
                _planPainting = false;
                card.ChartVisibility = Visibility.Collapsed;
                card.NoChartVisibility = d != null ? Visibility.Visible : Visibility.Collapsed;
                card.NoChart = "No area of its own on the chart: it goes with the convoy.";
                return;
            }
            double latMin = areas.Min(a => a.Phase.Area.Lat), latMax = areas.Max(a => a.Phase.Area.Lat);
            double lonMin = areas.Min(a => a.Phase.Area.Lon), lonMax = areas.Max(a => a.Phase.Area.Lon);
            var middle = new GeoPoint((latMin + latMax) / 2, (lonMin + lonMax) / 2);
            var far = areas.OrderByDescending(a => GeoPoint.DistanceNm(middle, a.Phase.Area) + a.Phase.AreaNm).First();
            GeoBounds bounds = state.Definition.bounds;
            // ((Rework G7) A land strike's targets are on the chart: framed round them and what can reach them.)
            // ((Rework G10) So are the fronts, with the line itself and no numbered rings.)
            bool frontPlan = d.Template == OperationTemplate.FrontSupport, strikePlan = d.Template == OperationTemplate.LandStrike || frontPlan;
            // ((Rework G8) An insertion's bases are clicked on the chart as a land strike's are, its numbered ring off the one chosen.)
            bool sealPlan = d.Template == OperationTemplate.SealInsertion;
            StartMap.Frame frame = strikePlan || sealPlan ? StrikeChartFrame(bounds) : AdmiraltyList.ChartFrame(middle, 60, far.Phase.Area, Math.Max(1, far.Phase.AreaNm), bounds);
            card.FrontLine = frontPlan && _sim.Fronts?.On == true && AdmiraltyList.FrontLineOnChart(_sim.Fronts, frame) is string line ? Geometry.Parse(line) : null;
            if (frontPlan)
                areas.Clear();
            byte[] mask = AdmiraltyList.ChartMask(frame, _sim.Nav.Heights.At, bounds);
            _planPainting = true;
            card.Chart = null;
            card.Chart = _pictures?.Chart(mask, AdmiraltyList.ChartWidth, AdmiraltyList.ChartHeight);
            _planPainting = false;
            card.ChartVisibility = Visibility.Visible;
            card.NoChartVisibility = Visibility.Collapsed;
            double perNm = AdmiraltyList.PerNm(frame);
            // ((Rework G7) The areas of the strike and the blockade: the landing is in the blockade's ring, with no badge of its own.)
            bool blockaded = areas.Any(a => a.Phase.Kind == OrderKind.Blockade);
            // ((Rework G7) What every name on the chart keeps clear of, whichever of the two charts it is: the numbered badges first, they are not to be read through.)
            var taken = new List<ChartBox>();
            foreach (var (phase, number) in areas)
            {
                if (phase.Kind == OrderKind.CapturePort && blockaded)
                    continue;
                (double x, double y) = AdmiraltyList.Place(frame, phase.Area.Lat, phase.Area.Lon);
                double size = Math.Max(18, 2 * Math.Max(10, phase.Optional ? StrikeFirstChartNm : phase.AreaNm) * perNm);
                bool threat = phase.Kind == OrderKind.FleetAction;
                double badgeLeft = x + size / 2 * 0.72 - 8.5, badgeTop = y - size / 2 * 0.72 - 8.5;
                card.Areas.Add(new PlanArea
                {
                    Left = x - size / 2, Top = y - size / 2, Size = size, Number = $"{number}",
                    BadgeLeft = badgeLeft, BadgeTop = badgeTop,
                    HoldVisibility = threat ? Visibility.Collapsed : Visibility.Visible, ThreatVisibility = threat ? Visibility.Visible : Visibility.Collapsed,
                });
                taken.Add(new ChartBox(badgeLeft, badgeTop, BadgeSize, BadgeSize));
            }
            List<(PlanTargetRow Row, double Left, double Top)> strikePins = strikePlan || sealPlan ? ClaimStrikePins(frame, taken) : null;
            var pinned = new HashSet<string>();
            if (strikePins == null)
                PaintPlanPins(state, frame, middle, d.Template == OperationTemplate.Amphibious, taken, pinned);
            PaintStrikeForces(frame, d, taken, pinned);
            if (strikePins != null)
                PaintStrikeTargets(strikePins, taken);
        }

        // ((Rework G7) The bases near the draft; a landing's port and the field beside it are one pin, "White Beach, Kadena AB". Before who can strike, as ClaimStrikePins on the
        // other chart: their names lie in the room (taken) the forces' names are placed in, and pinned says which fields already have a name there.)
        private void PaintPlanPins(CampaignState state, StartMap.Frame frame, GeoPoint middle, bool onePlace, List<ChartBox> taken, HashSet<string> pinned)
        {
            PlanCard card = Planner;
            int pins = 0;
            foreach (BaseDefinition b in state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), middle)))
            {
                (double x, double y) = AdmiraltyList.Place(frame, b.lat, b.lon);
                if (x < 8 || x > AdmiraltyList.ChartWidth - 60 || y < 8 || y > AdmiraltyList.ChartHeight - 14)
                    continue;
                if (onePlace && state.Definition.ColocatedPort(b) != null)
                    continue;
                BaseDefinition beside = onePlace ? state.Definition.ColocatedAirfield(b) : null;
                string pinName = beside != null ? $"{b.name}, {beside.name}" : b.name;
                card.Pins.Add(new ChartPin { Left = x - 4, Top = y - 4, Name = pinName, Brush = state.OwnerOf(b.id) == state.PlayerSideId ? Ours : Theirs });
                // (The dot, the gap of the template's name margin, the words.)
                taken.Add(new ChartBox(x - 4, y - 4, 12 + pinName.Length * PinCharWidth));
                pinned.Add(b.name);
                if (beside != null)
                    pinned.Add(beside.name);
                if (++pins >= 8)
                    break;
            }
        }

        // ---- ISSUE, PROPOSE, ACCEPT ----

        // Theatre Commander: issued, under way at once (a changed offer accepted as changed). Career: proposed to whoever signs his orders, his
        // answer at once in the card (and as a message); approved, under way (a changed offer on the board, changed); refused, the draft stays.
        private void IssuePlan()
        {
            PlanDraft d = _draft;
            if (!_planning || AwaitingPlan || d == null || !CurrentStaffOffer(_sim.State))
                return;
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            bool career = Career.On(state);
            bool convoy = SharedControl && d.Template == OperationTemplate.ConvoyRun;
            bool reviewedUnchanged = false;
            if (convoy && (_planRow?.ConvoyLeg == null ||
                _planRow.ConvoyLeg != Core.Multiplayer.DecisionGuard.RunLeg(state, d.Target)))
            {
                _pictures?.Alert("The convoy changed. Reopen the planner and review its route.");
                return;
            }
            Core.Multiplayer.Decision Choice() =>
                new Core.Multiplayer.Decision
                {
                    Kind = "plan", Count = (int)d.Template, Key = d.Target?.Key, Id = _changing?.Id ?? 0,
                    Index = _planRow?.StaffPick == true ? 1 : 0, On = d.Target != null && WantsFirst(d.Target),
                    Expected = _planRow.ConvoyLeg ?? _planRow.InsertionTerms, EditedAreas = _planRow.EditedAreas.ToArray(),
                    Hours = d.Phases.Select(p => p.DurationHours).ToArray(), Areas = d.Phases.Select(p => p.Area).ToArray()
                };

            if (_sim.GuestView)
            {
                var choice = Choice();
                _submittedPlan = d;
                void Finish(string error)
                {
                    if (_submittedPlan != d)
                    {
                        if (error != null) _pictures?.Alert(error);
                        return;
                    }
                    _submittedPlan = null;
                    Planner.CanCancel = true;
                    if (error == null) ClosePlanner();
                    else if (CurrentStaffOffer(_sim.State))
                    {
                        if (_planning && _draft == d) FillDraft();
                        _pictures?.Alert(error);
                    }
                    ResetSignatures();
                }
                string failure = _sim.Decide(choice, Finish);
                if (failure != null) Finish(failure);
                else if (AwaitingPlan) FillDraft();
                return;
            }
            if (SharedControl)
            {
                var refused = Core.Multiplayer.CampaignDecisions.ReviewPlan(_sim, Choice(), _changing, null,
                    out var current, out reviewedUnchanged);
                if (refused != null) { _pictures?.Alert(refused); return; }
                d = current;
            }
            PlanResult result;
            string subject;
            if (_changing == null)
            {
                string name = admiralty.NextName(state.PlayerSideId);
                result = admiralty.Issue(d);
                subject = $"YOUR PLAN FOR OPERATION {(result.Operation?.Name ?? name).ToUpperInvariant()}";
            }
            else
            {
                AdmiraltyOperation offer = _changing;
                subject = $"YOUR CHANGE TO OPERATION {offer.Name.ToUpperInvariant()}";
                bool unchanged = SharedControl ? reviewedUnchanged : _planRow != null && _planRow.StaffPick && d.Phases.Select((p, i) => Math.Abs(p.DurationHours - d.Standard[i]) < 0.01).All(same => same)
                                 && !_draftMoved;
                if (unchanged)
                {
                    // (Nothing changed: the offer as it is.)
                    string refused = career ? null : Core.Multiplayer.Decision.Answer(_sim, null, offer, true);
                    result = new PlanResult { Done = refused == null, Text = refused ?? (career ? "Nothing is changed: ACCEPT takes the offer as it is." : null), Operation = offer };
                    if (career)
                        _pictures?.Alert(result.Text);
                }
                else
                {
                    result = admiralty.ChangeOffer(offer, d);
                    if (result.Done && !career && result.Operation != null &&
                        Core.Multiplayer.Decision.Answer(_sim, null, result.Operation, true) is string refused)
                    {
                        if (SharedControl) { result.Done = false; result.Text = refused; }
                        else _pictures?.Alert(refused);
                    }
                }
            }
            if (result.Reply != null)
            {
                ClosePlannerIf(result.Done);
                ShowAnswer(result, subject, result.Operation);
            }
            else
            {
                if (!result.Done && !string.IsNullOrEmpty(result.Text))
                    _pictures?.Alert(result.Text);
                // (A plan registered that could not start: the draft is spent, and a second ISSUE would register the same objects again.)
                ClosePlannerIf(result.Done || _changing == null && result.Operation != null ||
                    SharedControl && _changing != null && _changing.Status != OrderStatus.Offered);
            }
            if (result.Done && result.Operation != null)
            {
                _selectedKey = null;
                _selectedOrder = 0;
                _selectedOperation = result.Operation.Id;
            }
            ResetSignatures();
            Refresh();
        }

        private void ClosePlannerIf(bool done)
        {
            if (done)
                ClosePlanner();
        }

        // ---- The changes on the briefing card (BuildBrief's hooks) ----

        // More time and Call off on an operation of his under way (asked in Career), each with its cost; Change on a staff offer.
        private void FillChanges(CampaignState state, AdmiraltyOperation operation, bool offered)
        {
            OrderBrief b = Brief;
            Admiralty admiralty = _sim.Admiralty;
            bool career = Career.On(state);
            bool under = operation != null && operation.Status == OrderStatus.Active && state.IsPlayerSide(operation.SideId);
            b.ChangesVisibility = under ? Visibility.Visible : Visibility.Collapsed;
            if (under)
            {
                if (SharedControl)
                {
                    int id = operation.Id;
                    var terms = new Core.Multiplayer.Decision { Kind = "more-time", Id = id };
                    string reviewed = Core.Multiplayer.DecisionGuard.Expected(state, terms);
                    void Apply(Action action)
                    {
                        if (SelectedOperation?.Id != id || SelectedOperation.Status != OrderStatus.Active ||
                            reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim.State, terms))
                        {
                            _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                            return;
                        }
                        action();
                    }
                    b.MoreTimeCommand = Command("Admiralty more time", () => Apply(AskMoreTime));
                    b.CallOffCommand = Command("Admiralty call off", () => Apply(AskCallOff));
                }
                else
                {
                    b.MoreTimeCommand ??= Command("Admiralty more time", AskMoreTime);
                    b.CallOffCommand ??= Command("Admiralty call off", AskCallOff);
                }
                string superior = career ? Career.SuperiorName(state) ?? "your superior" : null;
                string refused = admiralty.MoreTimeRefused(operation);
                AdmiraltyOrder phase = admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active);
                double more = phase == null ? 0 : Math.Round(phase.DurationHours * Admiralty.MoreTimeShare);
                b.MoreTimeEnabled = refused == null;
                b.MoreTimeText = career ? "Ask for more time" : "More time";
                b.MoreTimeTip = refused == null
                    ? career ? $"Ask {superior} for {more:0} h more for the phase under way, half its time again; he answers at once. Once a phase, at the same pay."
                    : $"{more:0} h more for the phase under way, half its time again: once a phase, at the same pay."
                    : phase?.MoreTimeGiven == true ? $"Given once for this phase: {more:0} h more, half its time again, at the same pay." : refused;
                double will = WarWill.Rules(state).operation;
                b.CallOffText = career ? "Ask to call off" : "Call off";
                b.CallOffTip = operation.Template == OperationTemplate.CableTap ? career ? $"Ask {superior} to call it off; he answers at once. It costs nothing, but it still counts as one of the three." : "Call it off now. It costs nothing, but it still counts as one of the three."
                    : career
                    ? $"Ask {superior} to call it off; he answers at once. Called off, it costs as failing: −{Admiralty.OperationPoints} promotion points."
                    : $"Call it off now. It costs as failing: −{operation.PenaltyRenown} renown{(WarWill.On(state) ? $" and war will −{will:0}" : "")}; what its phases earned is kept.";
            }
            bool change = offered && operation != null && admiralty.ChangeRefused(operation) == null;
            if (change)
                b.ChangeCommand = Command("Admiralty change offer", () =>
                {
                    if (SharedControl && (SelectedOperation?.Id != operation?.Id || SelectedOperation?.Status != OrderStatus.Offered))
                    {
                        _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                        return;
                    }
                    OpenPlanner(SelectedOperation);
                });
            b.ChangeVisibility = change ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework G4) Decline's and ACCEPT's terms in Career: promotion points (an order's 2, a counter's 5, a board's 5 once none
            // of it is taken), no renown.)
            int points = operation != null ? Admiralty.OperationPoints : Admiralty.OrderPoints;
            b.DeclineTip = !career ? "Turn it down, at no cost" : $"Turn it down: {RefusalCost(operation)}";
            b.AcceptTip = career ? $"Take it on: +{points} promotion points if carried out, −{points} if not" : "Take it on: points and renown if done in time, renown lost if not";
            // ((Rework G11, CSAR, Ivy Bells) These two cost nothing either way.)
            if (operation == null && SelectedOrder is AdmiraltyOrder picked && Admiralty.StandsApart(picked))
            {
                b.DeclineTip = "Turn it down, at no cost";
                b.AcceptTip = career ? $"Take it on: +{points} promotion points if carried out, nothing lost if not" : "Take it on: nothing is lost if it is not done";
            }
        }

        // A phase given more time: "+12 h given" after its line.
        private void MarkGiven(AdmiraltyOperation operation)
        {
            int i = 0;
            if (operation != null)
                foreach (AdmiraltyOrder phase in _sim.Admiralty.PhasesOf(operation))
                {
                    if (i >= Brief.Phases.Count)
                        break;
                    Brief.Phases[i++].Extra = phase.MoreTimeGiven ? $"   +{Math.Round(phase.DurationHours * Admiralty.MoreTimeShare):0} h given" : "";
                }
            for (; i < Brief.Phases.Count; i++)
                Brief.Phases[i].Extra = "";
        }

        private void AskMoreTime()
        {
            AdmiraltyOperation operation = SelectedOperation;
            if (operation == null)
                return;
            // ((Tutorial fixes: planning, handing down, more time, call off (admiralty.plan) opened by no lesson) Asked
            // here too, as the window's own note says it is. No operation exists while the lessons run today (their own orders are single
            // orders), so this only keeps a later lesson from opening it by accident.
            if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))
                return;
            if (_sim.GuestView)
            {
                string failure = _sim.Decide(new Core.Multiplayer.Decision { Kind = "more-time", Id = operation.Id }, StaffNotice("Extend operation"));
                if (failure != null) _pictures?.Alert(failure);
                return;
            }
            PlanResult result = _sim.Admiralty.MoreTime(operation);
            if (result.Reply != null)
                ShowAnswer(result, $"OPERATION {operation.Name.ToUpperInvariant()}: MORE TIME", operation);
            else if (!result.Done)
                _pictures?.Alert(result.Text);
            ResetSignatures();
            Refresh();
        }

        private void AskCallOff()
        {
            AdmiraltyOperation operation = SelectedOperation;
            if (operation == null)
                return;
            // ((Tutorial fixes) As More time: shut while the lessons run ("admiralty.plan").)
            if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))
                return;
            if (_sim.GuestView)
            {
                string failure = _sim.Decide(new Core.Multiplayer.Decision { Kind = "call-off", Id = operation.Id }, StaffNotice("Call off operation"));
                if (failure != null) _pictures?.Alert(failure);
                return;
            }
            PlanResult result = _sim.Admiralty.CallOff(operation);
            if (result.Reply != null)
                ShowAnswer(result, $"OPERATION {operation.Name.ToUpperInvariant()}: CALLING IT OFF", operation);
            else if (!result.Done)
                _pictures?.Alert(result.Text);
            ResetSignatures();
            Refresh();
        }

        // ---- The superior's answer ----

        // His answer in the card: the person above his post (his portrait, name, post and the trait of his voice), else a staff (the fleet's
        // headquarters, the national command: its nation's flag); approved or not; his words as a naval message, a sentence a numbered line.
        private void ShowAnswer(PlanResult result, string subject, AdmiraltyOperation about)
        {
            CampaignState state = _sim.State;
            PlanAnswer a = SuperiorAnswer;
            CommandNode node = Career.SuperiorNode(state);
            CommanderPerson person = Commanders.PersonOf(state, node);
            string post = SuperiorPost(state);
            a.Head = $"{post.ToUpperInvariant()}'S ANSWER";
            a.Verdict = result.Approved ? "APPROVED" : "NOT APPROVED";
            a.VerdictBrush = result.Approved ? Good : WarnText;
            a.When = $"at once, {TimeText.Clock(state.Now)}";
            if (person != null)
            {
                a.Picture.Show(state, person, _pictures);
                a.PictureVisibility = Visibility.Visible;
                a.FlagVisibility = Visibility.Collapsed;
                a.Name = Commanders.Title(state, person);
                a.Post = node.Commander;
                string trait = Admiralty.TemperTrait(person);
                a.Trait = trait == null ? "" : CommanderView.Line(Commanders.Book(state), trait).Name;
                a.TraitBrush = trait == "cautious" || trait == "hesitant" ? DefensiveBrush : trait == "caustic" ? Strained : OffensiveBrush;
                a.TraitVisibility = trait == null ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                string nation = state.Definition.Side(state.PlayerSideId)?.nations.FirstOrDefault();
                a.Flag = nation == null ? null : _pictures?.Flag(nation);
                a.FlagVisibility = a.Flag != null ? Visibility.Visible : Visibility.Collapsed;
                a.Picture.Show(state, null, _pictures);
                a.PictureVisibility = a.Flag != null ? Visibility.Collapsed : Visibility.Visible;
                a.Name = Career.SuperiorName(state) ?? post;
                a.Post = Career.PlayerNode(state)?.Level == CommandLevel.Theatre ? "The national command" : "The fleet's headquarters";
                a.Trait = "";
                a.TraitVisibility = Visibility.Collapsed;
            }
            (string From, string To)? heading = Career.OrderHeading(state);
            a.Priority = $"P {state.Now.ToString("ddHHmm", CultureInfo.InvariantCulture)}Z {state.Now.ToString("MMM yy", CultureInfo.InvariantCulture).ToUpperInvariant()}";
            a.From = (heading?.From ?? post).ToUpperInvariant();
            a.To = (heading?.To ?? "").ToUpperInvariant();
            a.Subject = subject;
            a.Lines = Sentences(result.Reply);
            a.Visibility = Visibility.Visible;
            _answerOperation = result.Approved ? about?.Id ?? 0 : 0;
        }

        private void HideAnswer()
        {
            if (_answer == null)
                return;
            _answer.Visibility = Visibility.Collapsed;
            _answerOperation = 0;
        }

        // Who signs his orders, by his post: the post above's name (a person's command), else the staff's (CINCPACFLT).
        internal static string SuperiorPost(CampaignState state) => Career.SuperiorNode(state)?.Commander ?? Career.SuperiorName(state) ?? "Headquarters";

        // A reply's sentences, each a numbered line in capitals (a naval message's paragraphs).
        internal static List<string> Sentences(string text)
        {
            var lines = new List<string>();
            if (string.IsNullOrWhiteSpace(text))
                return lines;
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool end = (c == '.' || c == '!' || c == '?') && (i + 1 == text.Length || text[i + 1] == ' ' && i + 2 < text.Length && char.IsUpper(text[i + 2]));
                if (!end)
                    continue;
                string sentence = text.Substring(start, i + 1 - start).Trim();
                if (sentence.Length > 0)
                    lines.Add(sentence);
                start = i + 1;
            }
            if (start < text.Length && text.Substring(start).Trim().Length > 0)
                lines.Add(text.Substring(start).Trim());
            return lines.Select((l, i) => $"{i + 1}. {l.ToUpperInvariant()}").ToList();
        }

        // ---- Words ----

        private static string TypeName(OperationTemplate type) => type switch
        {
            OperationTemplate.SeaControl => "Sea control",
            OperationTemplate.Amphibious => "Amphibious · port or beach",
            OperationTemplate.ConvoyRun => "Convoy run",
            OperationTemplate.FleetAction => "Fleet action",
            OperationTemplate.Blockade => "Blockade a port",
            OperationTemplate.Barrier => "Close a strait / barrier",
            OperationTemplate.LaneRaid => "Raid an enemy port's lanes",
            OperationTemplate.AswArea => "Hunt submarines in an area",
            OperationTemplate.CableTap => "Ivy Bells · tap a cable",
            OperationTemplate.SealInsertion => "SEAL insertion · a team ashore",
            _ => Capital(OrderBriefing.TemplateName(type)),
        };

        // (A tile's phases: the type's own; a sea control's raid phase only where there are lanes into the port.)
        private static string CountOf(OperationTemplate type) => type switch
        {
            OperationTemplate.SeaControl or OperationTemplate.ConvoyRun => "3 phases",
            OperationTemplate.Amphibious or OperationTemplate.FrontSupport => "2 phases",
            _ => "1 phase",
        };

        private static string TypeRule(OperationTemplate type) => type switch
        {
            OperationTemplate.SeaControl => "a barrier, the enemy's shipping raided, then his port blockaded.",
            OperationTemplate.Amphibious => "a port blockaded and taken, or a beach prepared and landed on.",
            OperationTemplate.ConvoyRun => "a convoy's route cleared, the convoy escorted in, then its port defended.",
            OperationTemplate.FleetAction => "an enemy force brought to battle, its capital ships sunk.",
            OperationTemplate.Blockade => "warships held off an enemy port.",
            OperationTemplate.Barrier => "warships held across a strait or at a point you place.",
            OperationTemplate.LaneRaid => "the shipping on the enemy's lanes into a port sunk.",
            OperationTemplate.AswArea => "anti-submarine ships held in an area you place.",
            OperationTemplate.LandStrike => "an enemy airfield, depot or port struck from the air or with land-attack missiles.",
            OperationTemplate.FrontSupport => "the rail that feeds a front being fought cut, then a squadron of yours flying air support over it.",
            OperationTemplate.CableTap => "a submarine holds a ring over the enemy's cable; the tap then runs for 7 days.",
            OperationTemplate.SealInsertion => "a submarine puts a team ashore off an enemy base, played as a battle; 3 days of eyes ashore and one target knocked out.",
            _ => "",
        };

        private static string OffOf(OperationTemplate type) => type switch
        {
            OperationTemplate.Amphibious => "no landing group",
            OperationTemplate.ConvoyRun => "no convoy",
            OperationTemplate.FleetAction => "no force known",
            OperationTemplate.LaneRaid => "no lanes",
            OperationTemplate.LandStrike => "no target left",
            OperationTemplate.FrontSupport => "no front fought",
            OperationTemplate.CableTap => "not now",
            // ((Rework G8) "not now" while its own rule holds: FillSealTileOff.)
            OperationTemplate.SealInsertion => "no coast in reach",
            _ => "no port in reach",
        };

        private static string OffWhy(OperationTemplate type) => type switch
        {
            OperationTemplate.Amphibious => "No landing group of yours can reach an enemy port or a beach in time.",
            OperationTemplate.ConvoyRun => "No convoy of ours at sea with the time to run, and no run the merchant fleet can make now.",
            OperationTemplate.FleetAction => "No enemy force of 3 ships or more is known at sea.",
            OperationTemplate.LaneRaid => "No enemy port fed by sea lanes is free to raid.",
            OperationTemplate.LandStrike => "No enemy airfield, depot or port is left that isn't another strike order's.",
            OperationTemplate.FrontSupport => "No land front is being fought that isn't another air support order's already.",
            OperationTemplate.CableTap => "Three taps a war, ten days apart, one at a time: none can be begun now.",
            OperationTemplate.SealInsertion => SealNoCoast,
            _ => "No enemy port is within reach of your naval bases.",
        };

        private static string TargetHint(OperationTemplate type) => type switch
        {
            OperationTemplate.SeaControl or OperationTemplate.Blockade => "enemy ports, nearest your ships first",
            OperationTemplate.LaneRaid => "enemy ports fed by sea lanes, nearest first",
            OperationTemplate.Amphibious => "enemy ports a landing group can take, and beaches",
            OperationTemplate.ConvoyRun => "our convoys at sea, or a new run",
            OperationTemplate.FleetAction => "enemy forces known, 3 ships or more",
            OperationTemplate.Barrier => "a point you place on the map",
            OperationTemplate.AswArea => "an area you place on the map",
            OperationTemplate.LandStrike => "airfields, ports and depots, nearest first, or click one on the chart",
            OperationTemplate.FrontSupport => "fronts being fought, nearest first, or click one on the chart",
            OperationTemplate.CableTap => "the cable, one point a campaign",
            OperationTemplate.SealInsertion => "enemy bases with a spot off their coast, nearest your boats first, or click one on the chart",
            _ => "",
        };

        private static string Ordinal(int n) => n switch { 1 => "First", 2 => "Second", 3 => "Third", _ => $"{n}th" };

        // A time as the stepper shows it: "18 h" under two days, else "4 days", "2.5 days".
        internal static string Span(double hours)
        {
            if (hours < 48)
                return $"{hours.ToString("0", CultureInfo.InvariantCulture)} h";
            double days = hours / 24;
            return Math.Abs(days - Math.Round(days)) < 0.01 ? $"{Math.Round(days).ToString("0", CultureInfo.InvariantCulture)} days" : $"{days.ToString("0.#", CultureInfo.InvariantCulture)} days";
        }

        private static string Days(double hours)
        {
            double days = hours / 24;
            return Math.Abs(days - Math.Round(days)) < 0.01 ? Math.Round(days).ToString("0", CultureInfo.InvariantCulture) : days.ToString("0.#", CultureInfo.InvariantCulture);
        }

        // "12–48 h", "2–8 days", "36 h–6 days".
        private static string RangeText(double least, double most) =>
            most < 48 ? $"{least.ToString("0", CultureInfo.InvariantCulture)}–{most.ToString("0", CultureInfo.InvariantCulture)} h"
            : least >= 48 ? $"{Days(least)}–{Days(most)} days" : $"{Span(least)}–{Span(most)}";
    }
}
