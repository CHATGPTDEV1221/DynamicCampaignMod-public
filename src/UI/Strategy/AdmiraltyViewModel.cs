using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    // ((Rework Q1.8) The ADMIRALTY window's pictures and alerts from the game (UI/Strategy/AdmiraltyPictures: a commander's portrait, the game's
    // rank insignia, the order's chart painted from its mask, the game's alert line), a seam so the view model runs in the UI tests.)
    internal interface IAdmiraltyPictures
    {
        // A portrait file of mod/portraits (CommanderView.PortraitOf), or null.
        ImageSource Portrait(string file);
        // The player's own picture (a post he holds has no commander of its own), or null.
        ImageSource PlayerPortrait(CampaignState state);
        // The game's rank insignia (CareerRecord.InsigniaPath), or null (the drawn board then).
        ImageSource Insignia(string path);
        // (A nation's flag (the game's), or null.)
        ImageSource Flag(string nation);
        // (A ship's profile picture (the game's), or null.)
        ImageSource Profile(string unitIni);
        // The chart's pixels (AdmiraltyList.ChartMask: sea, land, coast, beyond) painted, or null.
        ImageSource Chart(byte[] mask, int width, int height);
        // The game's alert line (a refusal: "That offer is no longer open.").
        void Alert(string message);
    }

    // An Admiralty order or operation in the briefing window (UI/Report/Briefing.xaml): its kind (operation, defensive or offensive order),
    // title, what it is about, an operation's phases, progress, deadline or offer's end, reward; Show on the map, Accept and Decline while
    // offered; or, ended, its outcome. (Rework Q1.8: the ADMIRALTY window has its own cards, OrderCard; this stays the briefing paper's.)
    public sealed class AdmiraltyRow : Observable
    {
        internal AdmiraltyOrder Order;
        internal AdmiraltyOperation Operation;
        internal string Key;
        public string Kind { get; internal set; }
        public Brush Accent { get; internal set; }
        public string Title { get; internal set; }
        private string _briefing, _phases, _progress, _deadline, _reward;
        public string Briefing { get => _briefing; internal set => Set(ref _briefing, value); }
        public string Phases
        {
            get => _phases;
            internal set
            {
                if (Set(ref _phases, value))
                    OnChanged(nameof(PhasesVisibility));
            }
        }
        public string Progress { get => _progress; internal set => Set(ref _progress, value); }
        public string Deadline { get => _deadline; internal set => Set(ref _deadline, value); }
        public string Reward { get => _reward; internal set => Set(ref _reward, value); }
        public string Outcome { get; internal set; }
        public Brush OutcomeBrush { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public ICommand BriefingCommand { get; internal set; }
        public ICommand AcceptCommand { get; internal set; }
        public ICommand DeclineCommand { get; internal set; }
        public Visibility ShowVisibility => ShowCommand != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BriefingVisibility => BriefingCommand != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility AnswerVisibility => AcceptCommand != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PhasesVisibility => string.IsNullOrEmpty(Phases) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ((Rework Q1.8, view 2) An order or operation in the Orders tab: an offer's card (kind tag and colour stripe, offered time, title, the
    // situation line, its chips, the reward in sand; selected: the orange edge), a row under way (tag, title, deadline, phase line, its bar), or
    // a recent outcome (DONE / FAILED tag, title, day). Kept by its order's key while in the same state (RowSync); a click selects it (its
    // briefing card and chart beside).
    public sealed partial class OrderCard : Observable
    {
        internal string Key;
        internal AdmiraltyOrder Order;
        internal AdmiraltyOperation Operation;
        private string _tag = "", _offered = "", _title = "", _situation = "", _reward = "", _deadline = "", _phase = "", _when = "", _tip;
        private Brush _accent, _deadlineBrush, _barBrush;
        private bool _selected;
        private List<string> _chips = new List<string>();
        private GridLength _doneWidth = new GridLength(0.0001f, GridUnitType.Star), _leftWidth = new GridLength(1, GridUnitType.Star);
        private Visibility _barVisibility = Visibility.Collapsed;
        public string Tag { get => _tag; internal set => Set(ref _tag, value); }
        public Brush Accent { get => _accent; internal set => Set(ref _accent, value); }
        public string Offered { get => _offered; internal set => Set(ref _offered, value); }
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Situation { get => _situation; internal set => Set(ref _situation, value); }
        public List<string> Chips
        {
            get => _chips;
            internal set
            {
                if (Set(ref _chips, value))
                    OnChanged(nameof(ChipsVisibility));
            }
        }
        public Visibility ChipsVisibility => _chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Reward { get => _reward; internal set => Set(ref _reward, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        // (Under way.)
        public string Deadline { get => _deadline; internal set => Set(ref _deadline, value); }
        public Brush DeadlineBrush { get => _deadlineBrush; internal set => Set(ref _deadlineBrush, value); }
        public string Phase { get => _phase; internal set => Set(ref _phase, value); }
        public Brush BarBrush { get => _barBrush; internal set => Set(ref _barBrush, value); }
        public GridLength DoneWidth { get => _doneWidth; private set => Set(ref _doneWidth, value); }
        public GridLength LeftWidth { get => _leftWidth; private set => Set(ref _leftWidth, value); }
        public Visibility BarVisibility { get => _barVisibility; private set => Set(ref _barVisibility, value); }
        // (Recent: Tag the outcome in Accent, When its day.)
        public string When { get => _when; internal set => Set(ref _when, value); }

        // Its bar's share (AdmiraltyList.Fraction; below 0: no bar).
        internal void Bar(double share)
        {
            BarVisibility = share < 0 ? Visibility.Collapsed : Visibility.Visible;
            share = Math.Max(0, Math.Min(1, share));
            DoneWidth = new GridLength((float)Math.Max(0.0001, share), GridUnitType.Star);
            LeftWidth = new GridLength((float)Math.Max(0.0001, 1 - share), GridUnitType.Star);
        }
    }

    // ((Rework Q1.8) A label and its value, in the briefing card's grid (DEADLINE, REWARD, OFFER OPEN UNTIL, IF DECLINED, IF FAILED).)
    public sealed partial class FactLine : Observable
    {
        private string _label, _value;
        private Brush _brush;
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Value { get => _value; internal set => Set(ref _value, value); }
        public Brush Brush { get => _brush; internal set => Set(ref _brush, value); }
    }

    // ((Rework Q1.8) A base on the order's chart: where, its name, ours or theirs.)
    public sealed class ChartPin : Observable
    {
        public double Left { get; internal set; }
        public double Top { get; internal set; }
        // (Told when it changes: a port's name takes its own airfield's pin, BuildChart.)
        private string _name;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public Brush Brush { get; internal set; }
        public Thickness NameMargin { get; internal set; } = new Thickness(4, 0, 0, 0);
    }

    // ((Rework Q1.8, view 2) The selected order's briefing card beside the offers (no Briefing button: always in view) and its area on a
    // chart (as the briefing's map shows it: its area, the threat reported, the bases near it), built on selection change only.
    public sealed partial class OrderBrief : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _answerVisibility = Visibility.Collapsed, _showVisibility = Visibility.Collapsed, _phasesVisibility = Visibility.Collapsed,
            _chartVisibility = Visibility.Collapsed, _areaVisibility = Visibility.Collapsed, _threatVisibility = Visibility.Collapsed, _noChartVisibility = Visibility.Collapsed;
        private string _title = "", _kind = "", _text = "", _noChart = "";
        private ImageSource _chart;
        private double _areaLeft, _areaTop, _areaSize, _threatLeft, _threatTop, _threatSize;
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Kind { get => _kind; internal set => Set(ref _kind, value); }
        public string Text { get => _text; internal set => Set(ref _text, value); }
        public ObservableCollection<FactLine> Phases { get; } = new ObservableCollection<FactLine>();
        public Visibility PhasesVisibility { get => _phasesVisibility; internal set => Set(ref _phasesVisibility, value); }
        public ObservableCollection<FactLine> Facts { get; } = new ObservableCollection<FactLine>();
        public Visibility AnswerVisibility { get => _answerVisibility; internal set => Set(ref _answerVisibility, value); }
        public Visibility ShowVisibility { get => _showVisibility; internal set => Set(ref _showVisibility, value); }
        public ICommand ShowCommand { get; internal set; }
        private ICommand _acceptCommand, _declineCommand;
        public ICommand AcceptCommand { get => _acceptCommand; internal set => Set(ref _acceptCommand, value); }
        public ICommand DeclineCommand { get => _declineCommand; internal set => Set(ref _declineCommand, value); }
        // The chart.
        public double ChartWidth => AdmiraltyList.ChartWidth;
        public double ChartHeight => AdmiraltyList.ChartHeight;
        public ImageSource Chart { get => _chart; internal set => Set(ref _chart, value); }
        public Visibility ChartVisibility { get => _chartVisibility; internal set => Set(ref _chartVisibility, value); }
        public string NoChart { get => _noChart; internal set => Set(ref _noChart, value); }
        public Visibility NoChartVisibility { get => _noChartVisibility; internal set => Set(ref _noChartVisibility, value); }
        public double AreaLeft { get => _areaLeft; internal set => Set(ref _areaLeft, value); }
        public double AreaTop { get => _areaTop; internal set => Set(ref _areaTop, value); }
        public double AreaSize { get => _areaSize; internal set => Set(ref _areaSize, value); }
        public Visibility AreaVisibility { get => _areaVisibility; internal set => Set(ref _areaVisibility, value); }
        public double ThreatLeft { get => _threatLeft; internal set => Set(ref _threatLeft, value); }
        public double ThreatTop { get => _threatTop; internal set => Set(ref _threatTop, value); }
        public double ThreatSize { get => _threatSize; internal set => Set(ref _threatSize, value); }
        public Visibility ThreatVisibility { get => _threatVisibility; internal set => Set(ref _threatVisibility, value); }
        public ObservableCollection<ChartPin> Pins { get; } = new ObservableCollection<ChartPin>();
    }

    // (Rework Q1.8: the window's width to wider columns) The ADMIRALTY window: the header
    // (one context line and the KPIs of the tab shown), the Orders, Command and Commanders tabs with their counts.
    // - Orders (view 2, here): left the offers as the Career setup's orders cards, the orders under way with their bars, the recent outcomes;
    //   right the selected one's area on a chart and its briefing card with Show, Decline and ACCEPT. Cut: the "Admiralty orders" title, the
    //   Briefing button (the briefing is always beside the selected card), the 396-wide cards.
    // - Command (view 3): AdmiraltyOrganigram.cs. Commanders (view 4): AdmiraltyCommanders.cs. ((1.0.5, C3) Situation: AdmiraltySituation.cs.)
    // Refreshed 4 times a second, paused or not: each part rebuilt only when an integer signature of everything it shows changes (ViewSignature),
    // the time-dependent texts on a new clock minute; the walks are plain loops (no LINQ, strings or closures on an idle tick: Builds counts).
    public sealed partial class AdmiraltyViewModel : ViewModel, IStripPanel
    {
        private const int PastShown = 10;

        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Admiralty", StripGlyphs.Orders, "", Tabs));

        private static readonly Brush OperationBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        private static readonly Brush DefensiveBrush = new SolidColorBrush(Color.FromArgb(255, 0x6F, 0xA8, 0xDC));
        private static readonly Brush OffensiveBrush = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x70, 0x50));
        // (StripStyles' shared brushes, for the view model's own: Brush.Good, Brush.GoodBar, Brush.Strained, Brush.Warn, Brush.HeadInk, Brush.Ours,
        // Brush.Theirs; the game's sand Brush.Foreground.Emphasis.)
        internal static readonly Brush Good = new SolidColorBrush(Color.FromArgb(255, 0x8F, 0xD1, 0x8F));
        internal static readonly Brush GoodBar = new SolidColorBrush(Color.FromArgb(255, 0x63, 0xB9, 0x70));
        internal static readonly Brush Strained = new SolidColorBrush(Color.FromArgb(255, 0xD8, 0xA0, 0x3A));
        internal static readonly Brush Warn = new SolidColorBrush(Color.FromArgb(255, 0xC0, 0x4A, 0x3C));
        internal static readonly Brush WarnText = new SolidColorBrush(Color.FromArgb(255, 0xE2, 0x60, 0x60));
        internal static readonly Brush HeadInk = new SolidColorBrush(Color.FromArgb(255, 0x7C, 0x81, 0x89));
        internal static readonly Brush Ours = new SolidColorBrush(Color.FromArgb(255, 0x27, 0x7D, 0xCD));
        internal static readonly Brush Theirs = new SolidColorBrush(Color.FromArgb(255, 0xD3, 0x5B, 0x55));
        internal static readonly Brush Chosen = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        internal static readonly Brush Normal = new SolidColorBrush(Color.FromArgb(255, 0xB8, 0xBE, 0xC4));
        internal static readonly Brush White = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xF2, 0xF4));

        // (The game's alert line, for the briefing window's rows: AdmiraltyPictures.Game sets it.)
        internal static Action<string> GameAlert;

        private readonly CampaignSim _sim;
        private readonly IAdmiraltyPictures _pictures;
        private readonly Action<TaskForce> _showTaskForce;
        private readonly Action<GeoPoint> _center;

        // How many parts were rebuilt (the tests: none on an idle tick) and the last.
        internal int Builds { get; private set; }
        internal string LastBuilt { get; private set; }

        private void Built(string part)
        {
            Builds++;
            LastBuilt = part;
        }

        internal AdmiraltyViewModel(CampaignSim sim, IAdmiraltyPictures pictures, Action<TaskForce> showTaskForce, Action<GeoPoint> center)
        {
            _sim = sim;
            _pictures = pictures;
            _showTaskForce = showTaskForce;
            _center = center;
            Tabs = new TabStrip(("Orders", "The Admiralty's orders and operations, and the offers waiting for your answer"),
                ("Command", "Your fleets, sectors, task forces and bases: under your direct control or run by their commanders, and how"),
                ("Commanders", "Your commanders: the posts to fill, the roster, each one's record and career"),
                // ((1.0.5, C3) His name for it.)
                ("Situation", "What the commands you do not run yourself are doing, and why: each fleet and sector on Automatic, its operation and its last 3 days. Read only."));
            Tabs.Chosen = () =>
            {
                ResetSignatures();
                Refresh();
            };
            // ((Tutorial lessons 7 to 10) Lesson 7 opens this window to read its order: the Command and Commanders tabs (who runs what,
            // the appointments) stay shut while the lessons have not opened them ("admiralty.command", by none).)
            Tabs.Refuses = tab => tab != OrdersTab && LessonRefuses(Tutorial.LessonGates.AdmiraltyCommand);
            Brief.ShowCommand = Command("Admiralty order show", ShowSelected);
            Brief.AcceptCommand = Command("Admiralty accept", () => Answer(true));
            Brief.DeclineCommand = Command("Admiralty decline", () => Answer(false));
            MakeOrganigram();
            MakeCommanders();
            MakeSituation();
        }

        public TabStrip Tabs { get; }

        // ((Tutorial lessons 7 to 10) A part of this window the lessons have not opened (`key`: "admiralty.command" for the Command and Commanders
        // tabs, "admiralty.plan" for planning, handing, more time and calling off): their line raised as the game's alert (the LESSON strip), and
        // true. ACCEPT and DECLINE, Show and reading are never asked. With no lessons running, false.
        internal bool LessonRefuses(string key)
        {
            if (!(Lessons.Refused(_sim.State, key) is string locked))
                return false;
            if (_pictures != null)
                _pictures.Alert(locked);
            else
                GameAlert?.Invoke(locked);
            return true;
        }

        public PanelTab OrdersTab => Tabs[0];
        public PanelTab CommandTab => Tabs[1];
        public PanelTab CommandersTab => Tabs[2];

        private void ResetSignatures()
        {
            _offersSignature.Reset();
            _underWaySignature.Reset();
            _pastSignature.Reset();
            _briefSignature.Reset();
            _ordersHeaderSignature.Reset();
            _pickerSignature.Reset();
            ResetCommand();
            ResetCommanders();
            _situationSignature.Reset();
        }

        // ---- Refresh: the walks into integers, then the tab shown ----

        private int _guestRevision;

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            if (_sim.GuestView && _guestRevision != _sim.GuestOrdersRevision)
            {
                _guestRevision = _sim.GuestOrdersRevision;
                ResetSignatures();
            }
            _minute = (int)(state.Now.Ticks / TimeSpan.TicksPerMinute);
            WalkOrders(state);
            WalkCommand(state);
            WalkStaff(state);
            WalkSituation(state);
            RefreshTabCounts();
            if (OrdersTab.Chosen)
                RefreshOrders(state);
            else if (CommandTab.Chosen)
                RefreshCommand(state);
            else if (CommandersTab.Chosen)
                RefreshCommanders(state);
            else
                RefreshSituation(state);
        }

        private int _minute;
        private readonly ViewSignature _tabsSignature = new ViewSignature();

        private void RefreshTabCounts()
        {
            if (!_tabsSignature.Begin().Add(_offers).Add(_delegated).Add(_units).Add(_vacant).Add(_situationOps).Changed())
                return;
            Built("tab counts");
            OrdersTab.Count = _offers == 0 ? "" : $"{_offers} {(_offers == 1 ? "offer" : "offers")}";
            CommandTab.Count = _units == 0 ? "" : $"{_delegated} of {_units} delegated";
            CommandersTab.Count = _vacant == 0 ? "" : $"{_vacant} {(_vacant == 1 ? "post" : "posts")} to fill";
            // ((1.0.5, C3) The other commands' operations under way.)
            SituationTab.Count = _situationOps <= 0 ? "" : $"{_situationOps} {(_situationOps == 1 ? "operation" : "operations")}";
        }

        // ---- Orders (view 2) ----

        public ObservableCollection<OrderCard> Offers { get; } = new ObservableCollection<OrderCard>();
        public ObservableCollection<OrderCard> UnderWay { get; } = new ObservableCollection<OrderCard>();
        public ObservableCollection<OrderCard> Past { get; } = new ObservableCollection<OrderCard>();
        public OrderBrief Brief { get; } = new OrderBrief();
        private string _noOffers = "";
        private Visibility _noOffersVisibility = Visibility.Collapsed, _underWayVisibility = Visibility.Collapsed, _pastVisibility = Visibility.Collapsed;
        public string NoOffers { get => _noOffers; private set => Set(ref _noOffers, value); }
        public Visibility NoOffersVisibility { get => _noOffersVisibility; private set => Set(ref _noOffersVisibility, value); }
        public Visibility UnderWayVisibility { get => _underWayVisibility; private set => Set(ref _underWayVisibility, value); }
        public Visibility PastVisibility { get => _pastVisibility; private set => Set(ref _pastVisibility, value); }
        // ((Rework G) Career's terms in promotion points.)
        public string OffersRule => _sim.GuestView ? "Either player can answer Admiralty offers. The first decision applies to both."
            : "Each offer stays open until its time runs out (a reminder comes 2 hours before). "
                                    + (Career.On(_sim.State) ? "Accept: promotion points if carried out, as many lost if not. Turning one down costs promotion points."
                                        : "Accept: points and renown if done in time, renown lost if not. Decline at no cost.")
                                    + " Of the operations offered together you take one: the others are withdrawn. A counter to an enemy landing stands apart. "
                                    + "Operations run in phases, one after the other: a phase failed fails the operation. "
                                    + "Other orders come from what the Admiralty learns of the enemy, rough and sometimes wrong.";

        // (The walk's integers: every order and operation of ours by id, state and progress as shown; the counts the header and tabs show.)
        private int _ordersHash, _progressHash, _offers, _active, _handed, _behind, _done, _failed, _earned, _oldestHours, _nextHours = -1;
        private readonly ViewSignature _offersSignature = new ViewSignature(), _underWaySignature = new ViewSignature(), _pastSignature = new ViewSignature(),
            _briefSignature = new ViewSignature(), _ordersHeaderSignature = new ViewSignature(), _chartSignature = new ViewSignature();
        // (The card selected, by its key; its order's or operation's id, for the signatures.)
        private string _selectedKey;
        private int _selectedOrder, _selectedOperation;

        private void WalkOrders(CampaignState state)
        {
            DateTime now = state.Now;
            int hash = 17, progress = 17, offers = 0, active = 0, handed = 0, behind = 0, done = 0, failed = 0, earned = 0;
            DateTime oldest = DateTime.MaxValue, next = DateTime.MaxValue;
            List<AdmiraltyOrder> orders = state.AdmiraltyOrders;
            for (int i = 0; i < orders.Count; i++)
            {
                AdmiraltyOrder o = orders[i];
                if (!state.IsPlayerSide(o.SideId))
                    continue;
                hash = unchecked((hash * 31 + o.Id) * 11 + (int)o.Status);
                if (SharedControl && o.OperationId != 0)
                    hash = unchecked((hash * 31 + o.Deadline.GetHashCode()) * 3 + (o.MoreTimeGiven ? 1 : 0));
                // ((Q1.8) Its progress apart: a status step and a progress drop never cancel out.)
                progress = unchecked(progress * 1009 + o.Id * 7 + (int)Math.Floor(o.Progress * 10));
                if (o.Status == OrderStatus.Completed)
                    earned += o.RewardRenown;
                if (o.OperationId != 0)
                {
                    if (o.Status == OrderStatus.Active)
                    {
                        if (AdmiraltyList.Behind(o, now))
                            behind++;
                        if (o.Deadline < next)
                            next = o.Deadline;
                    }
                    continue;
                }
                switch (o.Status)
                {
                    case OrderStatus.Offered:
                        offers++;
                        if (o.Offered < oldest)
                            oldest = o.Offered;
                        break;
                    case OrderStatus.Active:
                        active++;
                        if (AdmiraltyList.Behind(o, now))
                            behind++;
                        if (o.Deadline < next)
                            next = o.Deadline;
                        break;
                    case OrderStatus.Completed:
                        done++;
                        break;
                    case OrderStatus.Failed:
                        failed++;
                        break;
                }
            }
            List<AdmiraltyOperation> operations = state.Operations;
            for (int i = 0; i < operations.Count; i++)
            {
                AdmiraltyOperation o = operations[i];
                if (!state.IsPlayerSide(o.SideId))
                    continue;
                // ((Rework G9-5) Who carries it out is part of what the rows show.)
                hash = unchecked((hash * 31 + o.Id) * 11 + (int)o.Status + 7 + o.HandedTo * 13);
                switch (o.Status)
                {
                    case OrderStatus.Offered:
                        offers++;
                        if (o.Offered < oldest)
                            oldest = o.Offered;
                        break;
                    case OrderStatus.Active:
                        active++;
                        if (o.HandedTo != 0)
                            handed++;
                        break;
                    case OrderStatus.Completed:
                        done++;
                        earned += o.BonusRenown;
                        break;
                    case OrderStatus.Failed:
                        failed++;
                        break;
                }
            }
            // ((Audit L08) Those dropped long after they ended (Core/Sim/Admiralty.Prune) still count.)
            AdmiraltyPruned pruned = state.AdmiraltyPruned;
            done += pruned.Done;
            failed += pruned.Failed;
            earned += pruned.Renown;
            _ordersHash = hash;
            _progressHash = progress;
            _offers = offers;
            _active = active;
            _handed = handed;
            _behind = behind;
            _done = done;
            _failed = failed;
            _earned = earned;
            _oldestHours = offers == 0 ? -1 : (int)Math.Floor(Math.Max(0, (now - oldest).TotalHours));
            _nextHours = next == DateTime.MaxValue ? -1 : (int)Math.Floor(Math.Max(0, (next - now).TotalHours));
        }

        private void RefreshOrders(CampaignState state)
        {
            int day = (int)(state.Now.Ticks / TimeSpan.TicksPerDay);
            // ((Rework G11) A rescue on offer counts its crews' hours down on its card: hourly, in the 3 days after one is offered.)
            bool offers = _offersSignature.Begin().Add(_ordersHash).Add(day).Add(state.NextOperation.Ticks).Add(state.Now < state.NextRescue ? (int)(state.Now.Ticks / TimeSpan.TicksPerHour) : 0).Changed();
            if (offers)
                BuildOffers(state);
            bool underWay = _underWaySignature.Begin().Add(_ordersHash).Add(_progressHash).Add(_minute).Changed();
            if (underWay)
                BuildUnderWay(state);
            // (The selection kept on its order once both lists are as they are now: an offer accepted moves to the orders under way.)
            if (offers || underWay)
                EnsureSelection();
            if (_pastSignature.Begin().Add(_ordersHash).Add(day).Changed())
                BuildPast(state);
            if (_briefSignature.Begin().Add(_ordersHash).Add(_progressHash).Add(_minute).Add(_selectedOrder).Add(_selectedOperation).Changed())
                BuildBrief(state);
            if (_ordersHeaderSignature.Begin().Add(_ordersHash).Add(_offers).Add(_active).Add(_handed).Add(_behind).Add(_done).Add(_failed).Add(_earned).Add(_oldestHours).Add(_nextHours)
                    .Add(Career.On(state)).Changed())
                BuildOrdersHeader(state);
            // ((Rework G5) The planner's PLAN button and card: AdmiraltyPlanner.cs.)
            RefreshPlanner(state);
            // ((Rework G9-5) The Hand to commander picker: AdmiraltyHanded.cs.)
            RefreshPicker(state);
        }

        private void BuildOrdersHeader(CampaignState state)
        {
            Built("orders header");
            string command = state.Definition.Side(state.PlayerSideId)?.command;
            // ((Rework G4) In Career his orders come from his superior: Career.SuperiorName.)
            string from = (Career.On(state) ? Career.SuperiorName(state) : null) ?? (string.IsNullOrWhiteSpace(command) ? "the Admiralty" : command);
            Header.Context = $"Orders from {from} · {_offers} {(_offers == 1 ? "offer" : "offers")} waiting, {_active} under way";
            Header[0].Fill("Offers", $"{_offers}", _offers == 0 ? "none waiting" : _oldestHours == 0 ? "the oldest under an hour" : $"oldest {_oldestHours} h ago",
                tip: "Offers waiting for your answer");
            Header[1].Fill("Under way", $"{_active}", _behind > 0 ? $"{_behind} behind time" : _active == 0 ? "none" : _handed > 0 ? $"{_handed} handed down" : _nextHours >= 0 ? $"next due in {AdmiraltyList.Left(_nextHours)}" : "",
                _behind > 0, _behind > 0 ? "An order held by hours that can no longer be done in time: more hours left to hold than to its deadline" : "Orders and operations accepted");
            int ended = _done + _failed;
            Header[2].Fill("Done", ended == 0 ? "0" : $"{_done} of {ended}", ended == 0 ? "none ended yet" : "this war", tip: "Orders and operations done, of those done or failed");
            // ((Rework G4) In Career orders pay promotion points, not renown: what they brought and cost, his service log's order lines.)
            if (Career.On(state))
            {
                int points = state.Service?.Events.Where(e => e.Kind == "order").Sum(e => e.Points) ?? 0;
                Header[3].Fill("Promotion", points > 0 ? $"+{points}" : $"{points}", "points from orders", tip: "The promotion points your orders and operations have brought and cost: done, failed, refused (each listed in your Service Record)");
            }
            else
                Header[3].Fill("Renown", $"+{_earned}", "earned from orders", tip: "The renown your orders and operations done have brought (their rewards and bonuses). What failures cost is not counted here: a penalty never takes renown below 0, so the state does not keep it exactly.");
            Header[4].Clear();
        }

        // The offers: operations first (oldest first), then the orders on their own. The first selected when none is.
        private void BuildOffers(CampaignState state)
        {
            Built("offers");
            var shown = new List<(AdmiraltyOrder Order, AdmiraltyOperation Operation)>();
            foreach (AdmiraltyOperation o in state.Operations)
                if (state.IsPlayerSide(o.SideId) && o.Status == OrderStatus.Offered)
                    shown.Add((null, o));
            foreach (AdmiraltyOrder o in state.AdmiraltyOrders)
                if (state.IsPlayerSide(o.SideId) && o.OperationId == 0 && o.Status == OrderStatus.Offered)
                    shown.Add((o, null));
            RowSync.Sync(Offers, shown, r => r.Key, x => KeyOf(_sim, x.Order, x.Operation), x => MakeCard(x.Order, x.Operation, x, FillOffer), FillOffer);
            NoOffersVisibility = Offers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework G4) In Career: a Captain's orders come under way, never offered; a higher post's when the situation calls for them.)
            NoOffers = Career.On(state)
                ? Career.PlayerNode(state) is CommandNode post && !Admiralty.MayRefuse(post) ? "No offers: as a Captain your superior's orders come under way, to acknowledge."
                    : "No offers now: your superior's orders come as the situation calls for them."
                : $"No offers now. The next operation not before {TimeText.At(state.NextOperation, state.Now)}; other orders when the Admiralty learns of an enemy move.";
        }

        private OrderCard MakeCard(AdmiraltyOrder order, AdmiraltyOperation operation, (AdmiraltyOrder, AdmiraltyOperation) x, Action<OrderCard, (AdmiraltyOrder, AdmiraltyOperation)> fill)
        {
            var card = new OrderCard { Key = KeyOf(_sim, order, operation), Order = order, Operation = operation };
            card.SelectCommand = Command("Admiralty select order", () => Select(card.Key, card.Order, card.Operation));
            // (Filled as it is made: RowSync fills only the rows it keeps.)
            fill(card, x);
            return card;
        }

        private void FillOffer(OrderCard card, (AdmiraltyOrder Order, AdmiraltyOperation Operation) x)
        {
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            if (x.Operation is AdmiraltyOperation op)
            {
                List<AdmiraltyOrder> phases = admiralty.PhasesOf(op).ToList();
                card.Tag = AdmiraltyList.OperationTag;
                card.Accent = OperationBrush;
                card.Title = $"Operation {op.Name}";
                card.Offered = $"offered {TimeText.At(op.Offered, state.Now)}";
                // ((Rework G10) On the board front support is the staff's warning, its reason under WHY IT IS OFFERED.)
                // ((1.0.5, B6) A lost base of his side's: "Retake <base>" for its kind.)
                card.Situation = $"{AdmiraltyList.PhaseCount(phases.Count)} · {admiralty.RetakeName(op) ?? OrderBriefing.TemplateName(op.Template)}{(op.Warning != null || op.Template == OperationTemplate.FrontSupport ? " · staff warning" : "")}";
                card.Chips = phases.Select(p => op.Template == OperationTemplate.FrontSupport && phases.Count > 1 && p.IsAirSupport ? "Air support on the front" : Capital(p.Title.Substring(p.Title.IndexOf(':') + 1).Trim())).Take(3).ToList();
                card.Reward = Career.On(state) ? $"+{Admiralty.OperationPoints} promotion points"
                    : $"+{phases.Sum(p => p.RewardRenown) + op.BonusRenown} renown · +{phases.Sum(p => p.RewardPoints) + op.BonusPoints} pts";
                card.Tip = Capital(op.Summary);
            }
            else
            {
                AdmiraltyOrder o = x.Order;
                card.Tag = AdmiraltyList.KindTag(o.Kind);
                card.Accent = Admiralty.CategoryOf(o.Kind) == OrderCategory.Defensive ? DefensiveBrush : OffensiveBrush;
                card.Title = o.Title;
                card.Offered = $"offered {TimeText.At(o.Offered, state.Now)}";
                card.Situation = AdmiraltyList.HasArea(o) ? $"{Capital(_sim.Battles.Where(o.Area))} · up to {AdmiraltyList.Takes(o.DurationHours)}" : $"Up to {AdmiraltyList.Takes(o.DurationHours)}";
                var chips = new List<string>();
                if (o.IntelSource != null)
                    chips.Add($"Source: {o.IntelSource}");
                if (o.ThreatNm > 0)
                    chips.Add($"Threat within {o.ThreatNm:0} nm");
                if (o.TargetShips > 0 && Admiralty.CategoryOf(o.Kind) == OrderCategory.Offensive)
                    chips.Add($"{o.TargetShips} ships");
                card.Chips = chips;
                card.Reward = Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points" : $"+{o.RewardRenown} renown · +{o.RewardPoints} pts";
                card.Tip = o.Briefing;
                // ((Rework G7) A strike's place and reason: AdmiraltyStrikes.cs.)
                if (o.Kind == OrderKind.LandStrike || o.IsAirSupport)
                    FillStrikeOffer(card, o);
                // ((Rework G11) A rescue's: its clock and its crews: AdmiraltyRescues.cs.)
                else if (o.Kind == OrderKind.Rescue)
                    FillRescueOffer(card, o);
                else if (o.Kind == OrderKind.CableTap)
                    FillTapOffer(card, o);
                // ((Rework G8) An insertion's: AdmiraltySeals.cs.)
                else if (o.Kind == OrderKind.SealInsertion)
                    FillSealOffer(card, o);
            }
            card.Selected = card.Key == _selectedKey;
        }

        // The orders under way: operations (their phase under way), then the orders on their own, the soonest due first.
        private void BuildUnderWay(CampaignState state)
        {
            Built("under way");
            var shown = new List<(AdmiraltyOrder Order, AdmiraltyOperation Operation)>();
            foreach (AdmiraltyOperation o in state.Operations)
                if (state.IsPlayerSide(o.SideId) && o.Status == OrderStatus.Active)
                    shown.Add((null, o));
            foreach (AdmiraltyOrder o in state.AdmiraltyOrders.Where(o => state.IsPlayerSide(o.SideId) && o.OperationId == 0 && o.Status == OrderStatus.Active).OrderBy(o => o.Deadline))
                shown.Add((o, null));
            RowSync.Sync(UnderWay, shown, r => r.Key, x => KeyOf(_sim, x.Order, x.Operation), x => MakeCard(x.Order, x.Operation, x, FillUnderWay), FillUnderWay);
            UnderWayVisibility = UnderWay.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FillUnderWay(OrderCard card, (AdmiraltyOrder Order, AdmiraltyOperation Operation) x)
        {
            CampaignState state = _sim.State;
            Admiralty admiralty = _sim.Admiralty;
            AdmiraltyOrder focus = Focus(x.Order, x.Operation);
            if (x.Operation is AdmiraltyOperation op)
            {
                card.Tag = focus != null ? AdmiraltyList.KindTag(focus.Kind) : AdmiraltyList.OperationTag;
                card.Title = $"Operation {op.Name}";
                card.Phase = focus == null ? "" : op.Phases.Count == 1 ? HandedPhaseLine(op, focus) : $"Phase {focus.Phase} of {op.Phases.Count} · {(admiralty.HandedHolder(op) == null ? PhaseProgress(op, focus) : HandedPhaseLine(op, focus))}";
                card.Accent = OperationBrush;
            }
            else
            {
                card.Tag = AdmiraltyList.KindTag(x.Order.Kind);
                card.Title = x.Order.Title;
                card.Phase = admiralty.ProgressOf(x.Order);
                card.Accent = Admiralty.CategoryOf(x.Order.Kind) == OrderCategory.Defensive ? DefensiveBrush : OffensiveBrush;
            }
            card.Tip = card.Phase;
            if (focus != null && focus.Status == OrderStatus.Active)
            {
                bool tight = AdmiraltyList.Tight(focus, state.Now), behind = AdmiraltyList.Behind(focus, state.Now);
                double left = AdmiraltyList.HoursLeft(focus, state.Now);
                card.Deadline = behind ? $"behind time · due in {AdmiraltyList.Left(left)}" : tight ? $"deadline in {AdmiraltyList.Left(left)}" : $"deadline {TimeText.At(focus.Deadline, state.Now)}";
                card.DeadlineBrush = behind ? WarnText : tight ? Strained : HeadInk;
                card.BarBrush = behind ? Strained : GoodBar;
                card.Bar(AdmiraltyList.Fraction(focus));
            }
            else
            {
                card.Deadline = "";
                card.DeadlineBrush = HeadInk;
                card.BarBrush = GoodBar;
                card.Bar(-1);
            }
            card.Selected = card.Key == _selectedKey;
            // ((Rework G5) An operation of his own: PLANNED beside its kind.)
            card.PlannedVisibility = x.Operation?.Planned == true ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework G9-5) In a commander's hands: HANDED DOWN beside its kind.)
            card.HandedVisibility = x.Operation != null && x.Operation.HandedTo != 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // The last ones ended (operations and orders on their own), latest first.
        private void BuildPast(CampaignState state)
        {
            Built("recent");
            var open = _sim.Admiralty.OpenOperations;
            var past = state.Operations.Where(o => state.IsPlayerSide(o.SideId) && !open.Contains(o)).Select(o => (At: o.Offered, Order: (AdmiraltyOrder)null, Operation: o))
                .Concat(state.AdmiraltyOrders.Where(o => state.IsPlayerSide(o.SideId) && o.OperationId == 0 && o.Status != OrderStatus.Offered && o.Status != OrderStatus.Active)
                    .Select(o => (At: o.Offered, Order: o, Operation: (AdmiraltyOperation)null)))
                .OrderByDescending(x => x.At).Take(PastShown).Select(x => (x.Order, x.Operation)).ToList();
            RowSync.Sync(Past, past, r => r.Key, x => KeyOf(_sim, x.Order, x.Operation), x => MakeCard(x.Order, x.Operation, x, FillPast), FillPast);
            PastVisibility = Past.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FillPast(OrderCard card, (AdmiraltyOrder Order, AdmiraltyOperation Operation) x)
        {
            OrderStatus status = x.Operation?.Status ?? x.Order.Status;
            // ((Rework G11) Crews not reached: lost, not an offer lapsed.)
            // ((Rework G8) An insertion carried out in part: PART, in the strained amber.)
            bool part = SealPart(x.Order, x.Operation);
            card.Tag = part ? "PART" : x.Order?.Kind == OrderKind.Rescue && status == OrderStatus.Lapsed ? "LOST" : OutcomeOf(status).ToUpperInvariant();
            card.Accent = part ? Strained : status == OrderStatus.Completed ? Good : status == OrderStatus.Failed ? WarnText : HeadInk;
            card.Title = x.Operation != null ? $"Operation {x.Operation.Name}" : x.Order.Title;
            card.When = TimeText.Day(x.Operation?.Offered ?? x.Order.Offered);
            card.Tip = null;
        }

        // A card chosen: its briefing and chart beside (a second click keeps it: the briefing is always shown for one).
        private void Select(string key, AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            if (AwaitingPlan)
            {
                _pictures?.Alert("Waiting for the host to confirm the submitted plan.");
                return;
            }
            _selectedKey = key;
            _selectedOrder = order?.Id ?? 0;
            _selectedOperation = operation?.Id ?? 0;
            // ((Rework G5) The planner put away for the card's briefing.)
            PlannerSelected(operation);
            // ((Rework G9-5) The picker goes with the card it was opened on.)
            if (_picking && operation?.Id != _pickingOperation)
                ClosePicker();
            foreach (OrderCard c in Offers)
                c.Selected = c.Key == key;
            foreach (OrderCard c in UnderWay)
                c.Selected = c.Key == key;
            Refresh();
        }

        // The selected card still shown, else the first offer, else the first under way, else none.
        private void EnsureSelection()
        {
            OrderCard selected = null;
            foreach (OrderCard c in Offers)
                if (c.Key == _selectedKey)
                    selected = c;
            foreach (OrderCard c in UnderWay)
                if (c.Key == _selectedKey)
                    selected = c;
            // (The same order moved on, a new key: an offer accepted is under way now.)
            if (selected == null && (_selectedOrder != 0 || _selectedOperation != 0))
                selected = Offers.Concat(UnderWay).FirstOrDefault(c => _selectedOperation != 0 ? c.Operation?.Id == _selectedOperation : c.Order?.Id == _selectedOrder);
            selected ??= Offers.FirstOrDefault() ?? UnderWay.FirstOrDefault();
            _selectedKey = selected?.Key;
            _selectedOrder = selected?.Order?.Id ?? 0;
            _selectedOperation = selected?.Operation?.Id ?? 0;
            foreach (OrderCard c in Offers)
                c.Selected = c == selected;
            foreach (OrderCard c in UnderWay)
                c.Selected = c == selected;
        }

        private AdmiraltyOrder SelectedOrder => _selectedOrder == 0 ? null : _sim.State.AdmiraltyOrders.FirstOrDefault(o => o.Id == _selectedOrder);
        private AdmiraltyOperation SelectedOperation => _selectedOperation == 0 ? null : _sim.State.Operations.FirstOrDefault(o => o.Id == _selectedOperation);

        // An operation's phase under way (else its first), or the order itself. ((Rework G10) Front support on offer is about its front: its last phase's.)
        private AdmiraltyOrder Focus(AdmiraltyOrder order, AdmiraltyOperation operation) =>
            operation == null ? order : _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active)
                ?? (operation.Template == OperationTemplate.FrontSupport ? _sim.Admiralty.PhasesOf(operation).LastOrDefault() : _sim.Admiralty.PhasesOf(operation).FirstOrDefault());

        // A Front support operation of more than its air support.
        private static bool FrontPhases(AdmiraltyOperation operation) => operation?.Template == OperationTemplate.FrontSupport && operation.Phases.Count > 1;

        // A phase's standing inside a line of its operation: ((Rework G10) a front's reads on from the words before it, "no strike of 200 yet".)
        private string PhaseProgress(AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            string text = _sim.Admiralty.ProgressOf(phase);
            return operation?.Template == OperationTemplate.FrontSupport && text.Length > 0 ? char.ToLowerInvariant(text[0]) + text.Substring(1) : text;
        }

        // The briefing card of the card selected; its chart made again only when its order (or the phase it shows) is another.
        private void BuildBrief(CampaignState state)
        {
            Built("briefing");
            AdmiraltyOrder order = SelectedOrder;
            AdmiraltyOperation operation = SelectedOperation;
            if (order == null && operation == null)
            {
                Brief.Visibility = Visibility.Collapsed;
                return;
            }
            Admiralty admiralty = _sim.Admiralty;
            AdmiraltyOrder focus = Focus(order, operation);
            OrderStatus status = operation?.Status ?? order.Status;
            bool offered = status == OrderStatus.Offered;
            if (SharedControl)
            {
                int offer = order?.Id ?? 0, plan = operation?.Id ?? 0;
                void Respond(bool accept)
                {
                    if (!offered || offer != _selectedOrder || plan != _selectedOperation ||
                        (SelectedOperation?.Status ?? SelectedOrder?.Status) != OrderStatus.Offered)
                    {
                        _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                        return;
                    }
                    Answer(accept);
                }
                Brief.AcceptCommand = Command("Admiralty accept", () => Respond(true));
                Brief.DeclineCommand = Command("Admiralty decline", () => Respond(false));
            }
            string command = state.Definition.Side(state.PlayerSideId)?.command;
            string from = string.IsNullOrWhiteSpace(command) ? "the Admiralty" : command;
            Brief.Visibility = Visibility.Visible;
            Brief.Title = operation != null ? $"Operation {operation.Name}" : order.Title;
            // ((Rework G9-5) Handed down: who carries it out, and only what the card shows below.)
            CommandNode carrying = admiralty.HandedHolder(operation);
            bool handed = carrying != null && status == OrderStatus.Active;
            Brief.Kind = operation != null ? $"{AdmiraltyList.OperationTag} · {OrderBriefing.TemplateName(operation.Template)} · from {from}" + (handed ? $" · carried out by {carrying.Commander}" : "")
                : $"{AdmiraltyList.KindTag(order.Kind)} · from {from}" + (order.IntelSource != null ? $" · source: {order.IntelSource}" : "");
            Brief.Text = operation != null ? Capital(operation.Summary) : order.Briefing ?? "";
            var phases = new List<FactLine>();
            if (operation != null)
                foreach (AdmiraltyOrder p in admiralty.PhasesOf(operation))
                    phases.Add(new FactLine
                    {
                        Label = $"{p.Phase}",
                        Value = $"{Capital(p.Title.Substring(p.Title.IndexOf(':') + 1).Trim())} · "
                                + (p.Status == OrderStatus.Active ? $"{(handed ? admiralty.HandedProgress(p) : PhaseProgress(operation, p))}, due {TimeText.At(p.Deadline, state.Now)}"
                                    // ((Rework G10) Front support on offer says only how long each phase may take.)
                                    : p.Status == OrderStatus.Pending || p.Status == OrderStatus.Offered ? $"{(operation.Template == OperationTemplate.FrontSupport && operation.Status == OrderStatus.Offered ? "" : "to come, ")}up to {AdmiraltyList.Takes(p.DurationHours)}" : admiralty.StrikePhaseFailed(p) ?? OutcomeOf(p.Status).ToLowerInvariant()),
                        Brush = p.Status == OrderStatus.Active ? White : p.Status == OrderStatus.Completed ? Good : p.Status == OrderStatus.Failed ? WarnText : Normal,
                    });
            Sync(Brief.Phases, phases);
            // ((Rework G5) "+12 h given" after a phase given more time.)
            MarkGiven(operation);
            Brief.PhasesVisibility = phases.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var facts = new List<FactLine>();
            Brush sand = null;
            if (offered)
            {
                double hours = operation != null ? admiralty.PhasesOf(operation).Sum(p => p.DurationHours) : order.DurationHours;
                facts.Add(Fact("Deadline", operation != null ? $"{AdmiraltyList.PhaseCount(operation.Phases.Count)}, up to {AdmiraltyList.Takes(hours)} in all" : $"up to {AdmiraltyList.Takes(hours)} once accepted", null));
                if (operation?.Warning != null)
                    facts.Add(Fact("Staff warning", operation.Warning, WarnText));
            }
            else if (focus != null && focus.Status == OrderStatus.Active)
            {
                bool tight = AdmiraltyList.Tight(focus, state.Now);
                // ((Rework G10) Which phase it is the deadline of.)
                facts.Add(Fact("Deadline", $"{TimeText.At(focus.Deadline, state.Now)} · {(FrontPhases(operation) ? $"phase {focus.Phase} of {operation.Phases.Count}" : AdmiraltyList.Left(AdmiraltyList.HoursLeft(focus, state.Now)))}", tight ? Strained : null));
            }
            else
                facts.Add(Fact("Deadline", OutcomeOf(status), null));
            int points = operation != null ? admiralty.PhasesOf(operation).Sum(p => p.RewardPoints) + operation.BonusPoints : order.RewardPoints;
            int renown = operation != null ? admiralty.PhasesOf(operation).Sum(p => p.RewardRenown) + operation.BonusRenown : order.RewardRenown;
            // ((Rework G) In Career every order's terms in promotion points, no renown; no IF DECLINED at a post that cannot refuse.)
            bool career = Career.On(state);
            int promotion = operation != null ? Admiralty.OperationPoints : Admiralty.OrderPoints;
            facts.Add(Fact("Reward", career ? $"+{promotion} promotion points" : $"+{renown} renown · +{points} points", sand));
            facts.Add(Fact("If failed", (career ? $"−{promotion} promotion points" : $"−{(operation?.PenaltyRenown ?? order.PenaltyRenown)} renown") + (handed ? WarWillLost(state, operation) : ""), null));
            if (offered)
            {
                facts.Add(Fact("Offer open until", TimeText.At(operation?.OfferLapses ?? order.OfferLapses, state.Now), null));
                if (!career)
                    facts.Add(Fact("If declined", "no cost", null));
                else if (Career.PlayerNode(state) is CommandNode post && Admiralty.MayRefuse(post))
                    facts.Add(Fact("If declined", RefusalCost(operation), null));
                // ((Rework G10))
                if (operation?.Template == OperationTemplate.FrontSupport && WarWill.On(state))
                    facts.Add(Fact("Stakes", $"War will: +{WarWill.Rules(state).operation:0} if done, −{WarWill.Rules(state).operation:0} if failed", null));
            }
            else if (focus != null && focus.Status == OrderStatus.Active && !handed)
            {
                facts.Add(Fact("Accepted", TimeText.At(operation?.Issued ?? order.Issued, state.Now), null));
                facts.Add(Fact("Progress", FrontPhases(operation) ? $"Phase {focus.Phase} of {operation.Phases.Count} · {PhaseProgress(operation, focus)}" : admiralty.ProgressOf(focus), AdmiraltyList.Behind(focus, state.Now) ? WarnText : null));
            }
            // ((Rework G7) A strike's own lines: AdmiraltyStrikes.cs.)
            StrikeFacts(state, facts, order, operation);
            FillStrikeBrief(state, order, operation, offered);
            // ((Rework G11) A rescue's facts instead: AdmiraltyRescues.cs.)
            RescueFacts(state, facts, order ?? PlannedTapPhase(operation), offered);
            Sync(Brief.Facts, facts);
            Brief.AnswerVisibility = offered ? Visibility.Visible : Visibility.Collapsed;
            Brief.ShowVisibility = ShowTarget(focus) != null ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework G5) More time, Call off, Change.)
            FillChanges(state, operation, offered);
            // ((Rework G9-5) Hand to commander, Take back, who carries it out: AdmiraltyHanded.cs.)
            FillHanded(state, operation, carrying);
            // (Its chart: on another order, or another phase of it shown, only.)
            if (_chartSignature.Begin().Add(order?.Id ?? 0).Add(operation?.Id ?? 0).Add(focus?.Id ?? 0).Changed())
                BuildChart(state, focus);
        }

        private static FactLine Fact(string label, string value, Brush brush) => new FactLine { Label = label.ToUpperInvariant(), Value = value, Brush = brush ?? White };

        // What turning it down costs in Career: an order's, a counter-landing's, a board of operations' only once none of it is taken.
        private static string RefusalCost(AdmiraltyOperation operation) =>
            operation == null ? $"−{Admiralty.OrderRefusedPoints} promotion points"
            : operation.Template == OperationTemplate.CounterLanding ? $"−{Admiralty.OperationRefusedPoints} promotion points"
            : $"−{Admiralty.OperationRefusedPoints} promotion points if none of the operations offered is taken";

        // ((Q1.8) The briefing's lines kept in place, only their texts set again (each minute: a deadline's hours).)
        private static void Sync(ObservableCollection<FactLine> list, List<FactLine> now)
        {
            while (list.Count > now.Count)
                list.RemoveAt(list.Count - 1);
            for (int i = 0; i < now.Count; i++)
            {
                if (i == list.Count)
                {
                    list.Add(now[i]);
                    continue;
                }
                list[i].Label = now[i].Label;
                list[i].Value = now[i].Value;
                list[i].Brush = now[i].Brush;
            }
        }

        private static void Replace<T>(ObservableCollection<T> list, List<T> now)
        {
            list.Clear();
            foreach (T item in now)
                list.Add(item);
        }

        // The order's area on the chart: the heightmap's sea and land round it (the game's own picture painted), the area (sand), the threat
        // reported (red), the bases near it (ours blue, theirs red; their names).
        private void BuildChart(CampaignState state, AdmiraltyOrder focus)
        {
            Built("chart");
            Brief.Pins.Clear();
            Brief.FrontLine = null;
            if (focus == null || !AdmiraltyList.HasArea(focus) || _sim.Nav?.Heights == null)
            {
                Brief.Chart = null;
                Brief.ChartVisibility = Visibility.Collapsed;
                Brief.NoChartVisibility = Visibility.Visible;
                Brief.NoChart = focus?.Kind == OrderKind.CoverConvoy ? "No area of its own: it goes with the convoy." : "No area of its own on the chart.";
                return;
            }
            GeoBounds bounds = state.Definition.bounds;
            StartMap.Frame frame = AdmiraltyList.ChartFrame(focus.Area, Math.Max(focus.AreaNm, focus.AreaEastNm), focus.ThreatArea, focus.ThreatNm, bounds);
            Heightmap heights = _sim.Nav.Heights;
            byte[] mask = AdmiraltyList.ChartMask(frame, heights.At, bounds);
            // (The game's one chart texture painted again: told as new.)
            Brief.Chart = null;
            Brief.Chart = _pictures?.Chart(mask, AdmiraltyList.ChartWidth, AdmiraltyList.ChartHeight);
            Brief.ChartVisibility = Visibility.Visible;
            Brief.NoChartVisibility = Visibility.Collapsed;
            // ((Rework G10) A rail junction's and a reserve's are about the line; a SAM site's about its base.)
            if ((focus.IsRailSite || focus.IsAirSupport || focus.IsFrontTarget && focus.StrikeTarget == LandTargetKind.Reserves) && _sim.Fronts?.On == true && AdmiraltyList.FrontLineOnChart(_sim.Fronts, frame) is string line)
                Brief.FrontLine = Geometry.Parse(line);
            double perNm = AdmiraltyList.PerNm(frame);
            (double ax, double ay) = AdmiraltyList.Place(frame, focus.Area.Lat, focus.Area.Lon);
            Brief.AreaSize = Math.Max(18, 2 * Math.Max(10, focus.AreaNm) * perNm);
            Brief.AreaLeft = ax - Brief.AreaSize / 2;
            Brief.AreaTop = ay - Brief.AreaSize / 2;
            // ((Rework G10) A front's chart is the line, no circle.)
            Brief.AreaVisibility = focus.IsAirSupport ? Visibility.Collapsed : Visibility.Visible;
            if (focus.ThreatNm > 0)
            {
                (double tx, double ty) = AdmiraltyList.Place(frame, focus.ThreatArea.Lat, focus.ThreatArea.Lon);
                Brief.ThreatSize = Math.Max(18, 2 * focus.ThreatNm * perNm);
                Brief.ThreatLeft = tx - Brief.ThreatSize / 2;
                Brief.ThreatTop = ty - Brief.ThreatSize / 2;
                Brief.ThreatVisibility = Visibility.Visible;
            }
            else
                Brief.ThreatVisibility = Visibility.Collapsed;
            int pins = 0;
            // (("Port Moresby" and "Jackson AB" were written over each other) A base whose pin and name would
            // lie on one already placed is left out, the nearer to the order kept; a port takes its own airfield's place (the place is known
            // by its port). The names' lengths at the chart's 11 px type: PinNameWidth.
            var placed = new List<(double X, double Y, double Width, bool Field, ChartPin Pin)>();
            foreach (BaseDefinition b in state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), focus.Area)))
            {
                (double x, double y) = AdmiraltyList.Place(frame, b.lat, b.lon);
                if (x < 8 || x > AdmiraltyList.ChartWidth - 60 || y < 8 || y > AdmiraltyList.ChartHeight - 14)
                    continue;
                string holder = state.OwnerOf(b.id);
                // ((Rework G7) A strike's chart names a place once: ChartPinName.)
                if (!(ChartPinName(state, focus, SelectedOperation, b) is string name))
                    continue;
                double width = PinNameWidth(name);
                int over = placed.FindIndex(p => Math.Abs(p.Y - y) < PinLineHeight && x < p.X + p.Width && p.X < x + width);
                bool field = b.kind == BaseKind.AirBase;
                if (over >= 0)
                {
                    // (Its own airfield already there: the port's name in its place, unless that longer name would lie on a third.)
                    double portWidth = PinNameWidth(name);
                    bool free = !placed.Where((p, i) => i != over).Any(p => Math.Abs(p.Y - placed[over].Y) < PinLineHeight && placed[over].X < p.X + p.Width && p.X < placed[over].X + portWidth);
                    if (placed[over].Field && !field && free)
                    {
                        placed[over].Pin.Name = name;
                        placed[over] = (placed[over].X, placed[over].Y, PinNameWidth(name), false, placed[over].Pin);
                    }
                    continue;
                }
                var pin = new ChartPin { Left = x - 4, Top = y - 4, Name = name, Brush = holder == state.PlayerSideId ? Ours : Theirs };
                Brief.Pins.Add(pin);
                placed.Add((x, y, width, field, pin));
                if (++pins >= 8)
                    break;
            }
            // ((Rework G7) A land site, its name clear of its ring.)
            if (focus.IsSite || focus.IsAirSupport)
            {
                (double sx, double sy) = AdmiraltyList.Place(frame, focus.Area.Lat, focus.Area.Lon);
                Brief.Pins.Add(new ChartPin { Left = sx - 4, Top = sy - 4, Name = _sim.Admiralty.StrikeOpeningAt(focus), Brush = Theirs, NameMargin = new Thickness(20, 0, 0, 0) });
            }
        }

        // (A pin's dot and name on the chart, in the chart's units: the dot and its gap (12), the name at
        // 11 px type (about 6.2 a letter, a little generous so two names never touch); a line of names is PinLineHeight high.
        internal const double PinLineHeight = 14;
        internal static double PinNameWidth(string name) => 12 + 6.2 * (name?.Length ?? 0) + 6;

        // What Show goes to: a group of ours (selected), else the order's place (the map centred).
        private Action ShowTarget(AdmiraltyOrder focus)
        {
            if (focus == null)
                return null;
            CampaignState state = _sim.State;
            if (focus.TargetId != 0 && state.TaskForces.FirstOrDefault(t => t.Id == focus.TargetId) is TaskForce target && state.IsPlayerSide(target.SideId) && _showTaskForce != null)
                return () => _showTaskForce(target);
            if (_center != null && (focus.AreaNm > 0 || focus.BaseId != null || AdmiraltyList.HasArea(focus)))
            {
                GeoPoint at = focus.Area;
                return () => _center(at);
            }
            return null;
        }

        private void ShowSelected() => ShowTarget(Focus(SelectedOrder, SelectedOperation))?.Invoke();

        // Accept or Decline the selected offer (refused: lapsed meanwhile, said).
        private void Answer(bool accept)
        {
            AdmiraltyOrder order = SelectedOrder;
            AdmiraltyOperation operation = SelectedOperation;
            if (order == null && operation == null)
                return;
            if (_sim.GuestView)
            {
                // Capture the offer being answered. A delayed reply must never
                // clear a different selection or advance to the next offer.
                string error = Core.Multiplayer.Decision.Answer(_sim, order, operation, accept, failure =>
                {
                    if (failure != null) _pictures?.Alert(failure);
                    ResetSignatures();
                    Refresh();
                });
                if (error != null) _pictures?.Alert(error);
                return;
            }
            string refused = Core.Multiplayer.Decision.Answer(_sim, order, operation, accept);
            if (refused != null)
                _pictures?.Alert(refused);
            // (Declined: the next offer selected; accepted: it stays selected, under way.)
            if (!accept && refused == null)
            {
                _selectedKey = null;
                _selectedOrder = 0;
                _selectedOperation = 0;
            }
            ResetSignatures();
            Refresh();
        }

        // What a card is kept by: its order or operation, its state, an operation's phase under way, and whether the group of ours it is about is
        // still there (its Show selects that group, else centres the map).
        internal static string KeyOf(CampaignSim sim, AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            AdmiraltyOrder phase = operation != null ? sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active) : null;
            AdmiraltyOrder focus = operation != null ? phase ?? sim.Admiralty.PhasesOf(operation).FirstOrDefault() : order;
            bool ours = focus != null && focus.TargetId != 0 && sim.State.TaskForces.FirstOrDefault(t => t.Id == focus.TargetId) is TaskForce target
                        && sim.State.IsPlayerSide(target.SideId);
            return (operation != null ? $"op{operation.Id}:{operation.Status}:{phase?.Id}" : $"o{order.Id}:{order.Status}") + (ours ? ":ours" : "");
        }

        // An order or operation as the briefing window shows it: Show when there is something to show (its target group or place), Accept and
        // Decline while offered. `answered` runs after either.
        internal static AdmiraltyRow Row(CampaignSim sim, AdmiraltyOrder order, AdmiraltyOperation operation, Action<TaskForce> showTaskForce,
                                         Action<GeoPoint> center, Action<AdmiraltyOrder, AdmiraltyOperation> brief, Action answered = null)
        {
            CampaignState state = sim.State;
            Admiralty admiralty = sim.Admiralty;
            OrderStatus status = operation?.Status ?? order.Status;
            bool offered = status == OrderStatus.Offered;
            AdmiraltyOrder focus = operation != null
                ? admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active) ?? admiralty.PhasesOf(operation).First()
                : order;
            ICommand show = null;
            if (showTaskForce != null && focus.TargetId != 0 && state.TaskForces.FirstOrDefault(t => t.Id == focus.TargetId) is TaskForce target && state.IsPlayerSide(target.SideId))
                show = new SeaPower.DelegateCommand(_ => showTaskForce(target));
            else if (center != null && (focus.AreaNm > 0 || focus.BaseId != null || focus.Area.Lat != 0 || focus.Area.Lon != 0))
                show = new SeaPower.DelegateCommand(_ => center(focus.Area));
            void Completed(string error)
            {
                if (error != null) GameAlert?.Invoke(Core.Multiplayer.Decision.PaperNotice(error));
            }
            ICommand Answer(Func<string> answer) => new SeaPower.DelegateCommand(_ =>
            {
                try
                {
                    string refused = answer();
                    if (refused != null)
                        GameAlert?.Invoke(refused);
                    // The shared briefing closes when its exact offer is resolved
                    // on the host. A local submission is still pending.
                    if (!sim.GuestView && refused == null) answered?.Invoke();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Admiralty answer: {e}");
                    GameAlert?.Invoke("The Admiralty's answer went wrong (see the log).");
                }
            });
            DateTime lapses = operation?.OfferLapses ?? order.OfferLapses;
            var row = new AdmiraltyRow
            {
                Order = order,
                Operation = operation,
                Key = KeyOf(sim, order, operation),
                Kind = operation != null ? "OPERATION" : Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive ? "DEFENSIVE" : "OFFENSIVE",
                Accent = operation != null ? OperationBrush : Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive ? DefensiveBrush : OffensiveBrush,
                Title = operation != null ? $"Operation {operation.Name}" : order.Title,
                Briefing = operation != null ? Capital(operation.Summary) : order.Briefing,
                Outcome = OutcomeOf(status),
                OutcomeBrush = status == OrderStatus.Completed ? Good : status == OrderStatus.Failed ? WarnText : HeadInk,
                ShowCommand = show,
                BriefingCommand = brief != null ? new SeaPower.DelegateCommand(_ => brief(order, operation)) : null,
                AcceptCommand = offered ? Answer(() => Core.Multiplayer.Decision.Answer(sim, order, operation, true, Completed)) : null,
                DeclineCommand = offered ? Answer(() => Core.Multiplayer.Decision.Answer(sim, order, operation, false, Completed)) : null,
            };
            if (operation != null)
            {
                row.Phases = string.Join("\n", admiralty.PhasesOf(operation).Select(p =>
                    $"{p.Phase}. {Capital(p.Title.Substring(p.Title.IndexOf(':') + 1).Trim())}: "
                    + (p.Status == OrderStatus.Active ? $"{admiralty.ProgressOf(p)}, due {TimeText.At(p.Deadline, state.Now)}"
                        : p.Status == OrderStatus.Pending || p.Status == OrderStatus.Offered ? "to come" : OutcomeOf(p.Status).ToLowerInvariant())));
                row.Progress = !offered ? "" : operation.Phases.Count == 1 ? "1 phase, once accepted" : $"{operation.Phases.Count} phases, one after the other once accepted";
                row.Deadline = offered ? $"Offer open until {TimeText.At(lapses, state.Now)}" : status == OrderStatus.Active ? "Under way" : TimeText.Day(operation.Offered);
                row.Reward = Career.On(state) ? $"+{Admiralty.OperationPoints} promotion points; failing costs {Admiralty.OperationPoints}"
                    : $"+{admiralty.PhasesOf(operation).Sum(p => p.RewardPoints) + operation.BonusPoints} points, "
                      + $"+{admiralty.PhasesOf(operation).Sum(p => p.RewardRenown) + operation.BonusRenown} renown in all; failing costs {operation.PenaltyRenown} renown";
                return row;
            }
            TimeSpan left = order.Deadline - state.Now;
            double days = order.DurationHours / 24;
            row.Progress = offered ? order.Kind == OrderKind.Rescue ? "The crews' clock is already running" : $"Takes up to {(days >= 2 ? $"{days:0} days" : $"{order.DurationHours:0} h")} once accepted" : admiralty.ProgressOf(order);
            row.Deadline = offered ? $"Offer open until {TimeText.At(lapses, state.Now)}"
                : order.Status == OrderStatus.Active ? $"Due {TimeText.At(order.Deadline, state.Now)} ({(left.TotalHours >= 48 ? $"{left.TotalDays:0} days" : $"{Math.Max(0, left.TotalHours):0} h")} left)"
                : TimeText.Day(order.Offered);
            row.Reward = order.Kind == OrderKind.Rescue ? (Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points; no penalty if they are not reached"
                    : $"+{order.RewardPoints} points, +{order.RewardRenown} renown; no penalty if they are not reached")
                : Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points; failing costs {Admiralty.OrderPoints}"
                : $"+{order.RewardPoints} points, +{order.RewardRenown} renown; failing costs {order.PenaltyRenown} renown";
            return row;
        }

        private static string OutcomeOf(OrderStatus status) => status switch
        {
            OrderStatus.Completed => "Done",
            OrderStatus.Failed => "Failed",
            OrderStatus.Declined => "Declined",
            OrderStatus.Lapsed => "Lapsed",
            OrderStatus.Cancelled => "Withdrawn",
            OrderStatus.Active => "Under way",
            OrderStatus.Pending => "To come",
            _ => "Offered",
        };

        internal static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
