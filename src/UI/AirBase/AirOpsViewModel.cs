using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.AirBase
{
    // ((Rework Q2.2) A type of the field or the wing (the type list: one squadron a type, Sim/SquadronRule): its profile, name, counts, a tanker's
    // load; greyed when it fights in battles only (a carrier's helicopters); selected = the orange tint and edge.)
    public sealed class AirTypeRow : FleetPictureRow
    {
        private string _line, _second = "", _tanker = "";
        private bool _selected;
        internal string Key;
        public string TypeName { get; internal set; }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        public string Second { get => _second; internal set { if (Set(ref _second, value ?? "")) OnChanged(nameof(SecondVisibility)); } }
        public Visibility SecondVisibility => _second.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Tanker { get => _tanker; internal set { if (Set(ref _tanker, value ?? "")) OnChanged(nameof(TankerVisibility)); } }
        public Visibility TankerVisibility => _tanker.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public double Opacity { get; internal set; } = 1;
        public string Tip { get; internal set; }
        public bool Flies { get; internal set; } = true;
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // A loadout card: its name, range and cruise, weapons and preparation, how many the stocks or the magazine arm (amber when short).
    public sealed class LoadoutCard : Observable
    {
        private string _arms;
        private bool _short, _selected;
        private double _opacity = 1;
        internal string Key;
        // ((Rework G10) Dim while the squadron is on a front.)
        public double Opacity { get => _opacity; internal set => Set(ref _opacity, value); }
        public string Name { get; internal set; }
        public string Range { get; internal set; }
        public string Weapons { get; internal set; }
        public string Tip { get; internal set; }
        public string Arms { get => _arms; internal set => Set(ref _arms, value); }
        public bool Short { get => _short; internal set => Set(ref _short, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // An alert line (a field's): "4 × F-15C", its loadout, armed and arming, keep −/+, send −/+ with the Auto intercept switch, Delete.
    public sealed class AlertRow : FleetPictureRow
    {
        private string _aircraft, _state, _keep, _send;
        private Visibility _auto = Visibility.Collapsed, _sendShown = Visibility.Collapsed;
        internal int Id;
        public string Aircraft { get => _aircraft; internal set => Set(ref _aircraft, value); }
        public string Loadout { get; internal set; }
        public string State { get => _state; internal set => Set(ref _state, value); }
        public string Keep { get => _keep; internal set => Set(ref _keep, value); }
        public string Send { get => _send; internal set => Set(ref _send, value); }
        public Visibility AutoVisibility { get => _auto; internal set => Set(ref _auto, value); }
        public Visibility SendVisibility { get => _sendShown; internal set => Set(ref _sendShown, value); }
        public List<SwitchChoice> Auto { get; } = new List<SwitchChoice>(2);
        public ICommand KeepDownCommand { get; internal set; }
        public ICommand KeepUpCommand { get; internal set; }
        public ICommand SendDownCommand { get; internal set; }
        public ICommand SendUpCommand { get; internal set; }
        public ICommand DeleteCommand { get; internal set; }
    }

    // A relieved patrol: "1 × E-2C", its loadout, the patrol and the relief's state, Stop.
    public sealed class ReliefRow : FleetPictureRow
    {
        private string _info;
        internal int Id;
        public string Aircraft { get; internal set; }
        public string Loadout { get; internal set; }
        public string Info { get => _info; internal set => Set(ref _info, value); }
        public ICommand StopCommand { get; internal set; }
    }

    // A line of the flight line: its profile, a tag (ARMING, ARMED, MAINTENANCE, COOLING, AIRBORNE), the aircraft, its line; Launch, Cancel, Show.
    public sealed class FlightRow : FleetPictureRow
    {
        private string _info, _tag, _launchTip, _aircraft;
        private bool _launchEnabled = true, _cancelEnabled = true;
        public bool CancelEnabled { get => _cancelEnabled; internal set => Set(ref _cancelEnabled, value); }
        private Visibility _launch = Visibility.Collapsed, _cancel = Visibility.Collapsed, _show = Visibility.Collapsed;
        internal string Key;
        internal int PendingId, FlightId;
        public string Tag { get => _tag; internal set => Set(ref _tag, value); }
        public string Aircraft { get => _aircraft; internal set => Set(ref _aircraft, value); }
        public string Info { get => _info; internal set => Set(ref _info, value); }
        public ICommand LaunchCommand { get; internal set; }
        public ICommand CancelCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public Visibility LaunchVisibility { get => _launch; internal set => Set(ref _launch, value); }
        public bool LaunchEnabled { get => _launchEnabled; internal set => Set(ref _launchEnabled, value); }
        public string LaunchTip { get => _launchTip; internal set => Set(ref _launchTip, value); }
        public Visibility CancelVisibility { get => _cancel; internal set => Set(ref _cancel, value); }
        public Visibility ShowVisibility { get => _show; internal set => Set(ref _show, value); }
        // ((1.0.1 relief, players: "no button to cancel arming") The same button on an arming row of a relief, a front support or a field's alert
        // line: what stops it there (Stop, Recall, Delete the line), as that row's own button does.)
        private string _cancelLabel = AirOpsList.CancelLabel, _cancelTip = AirOpsList.CancelTip;
        public string CancelLabel { get => _cancelLabel; internal set => Set(ref _cancelLabel, value); }
        public string CancelTip { get => _cancelTip; internal set => Set(ref _cancelTip, value); }
        // ((1.0.4) In front of Launch and Cancel on a flight still on the ground that may be given an order there
        // (Missions.GroundRefused): its MISSION panel, its mission flown once it is armed.)
        private Visibility _mission = Visibility.Collapsed;
        public ICommand MissionCommand { get; internal set; }
        public Visibility MissionVisibility { get => _mission; internal set => Set(ref _mission, value); }
        public string MissionTip => AirOpsList.MissionTip;
    }

    // (Sim/Rebases) A field in the rebase list: its name, the miles, the way, when they land, its stocks; the chosen
    // one the orange tint and edge; greyed, the reason in the way's place, when no way reaches it.
    public sealed class RebaseRow : Observable
    {
        private string _arrives = "";
        private bool _selected, _roomShort;
        internal string Key;
        internal double Hours;
        public string Field { get; internal set; }
        public string Nm { get; internal set; }
        public string Way { get; internal set; }
        // A field's "room 12" or "full" before its stocks, amber when the number picked won't fit; none for a carrier (her room is in Stocks).
        public string Room { get; internal set; } = "";
        public bool RoomShort { get => _roomShort; internal set => Set(ref _roomShort, value); }
        public Visibility RoomVisibility => Room.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Stocks { get; internal set; }
        public string Tip { get; internal set; }
        public bool Warned { get; internal set; }
        public bool StocksShort { get; internal set; }
        public bool Reaches { get; internal set; } = true;
        public double Opacity => Reaches ? 1 : 0.5;
        public string Arrives { get => _arrives; internal set => Set(ref _arrives, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // ((Rework G10) A front in the list that takes the loadouts' place: its name, the miles, the order on it, how many of the eight are on it, what this
    // squadron would give; the chosen one the orange tint and edge; greyed, the reason in the order's place.)
    public sealed class FrontRow : Observable
    {
        private bool _selected;
        internal string FrontId;
        internal int OrderId;
        internal double Minutes;
        public string Front { get; internal set; }
        public string Nm { get; internal set; }
        public string Order { get; internal set; }
        public string OnIt { get; internal set; }
        public string Gives { get; internal set; }
        public string Tip { get; internal set; }
        public bool Warned { get; internal set; }
        public bool Can { get; internal set; }
        public double Opacity => Can ? 1 : 0.45;
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // (A squadron on a front: "4 × F-1", its loadout, how it stands, Show (a flight out), Recall.)
    public sealed class FrontLineRow : FleetPictureRow
    {
        private string _info;
        private Visibility _show = Visibility.Collapsed;
        internal int Id;
        public string Aircraft { get; internal set; }
        public string Loadout { get; internal set; }
        public string Info { get => _info; internal set => Set(ref _info, value); }
        public Visibility ShowVisibility { get => _show; internal set => Set(ref _show, value); }
        public ICommand ShowCommand { get; internal set; }
        public ICommand RecallCommand { get; internal set; }
    }

    // A flag in the header (a field's nations).
    public sealed class FlagPicture
    {
        public ImageSource Flag { get; internal set; }
        public string Tip { get; internal set; }
    }

    // ((Rework Q2.2) The shared AIR OPS window for a field and for a carrier
    // (AirOps.xaml), one view model with the field's and the carrier's parts shown or hidden, in place of AirBaseViewModel and CarrierAirViewModel:
    // - header: a field's flags (the nations based there) or the carrier's profile, the name, one line, the KPIs (a field: BASED, READY,
    //   RUNWAY; a carrier: DECK, ABOARD, MAGAZINE: Core/Sim/AirOpsList); the carrier switch when her group has two;
    // - left: the types (one squadron each) as profile rows, the chosen one tinted; a carrier's helicopters greyed, "battles only";
    // - right: "Loadout · <type>" with the Unit reference, the loadout cards (those needing a store her magazine lacks last), How many (−/+,
    //   "of n ready", max), the callsign, READY / LAUNCH (sand) / ALERT (fields), one (i) for the rules; the runway-out or deck-closed block;
    // - bottom: a field's alert lines and relieved patrols, a carrier's relieved patrols, then the flight line (Launch, Cancel, Show).
    // Behaviour as before: Air.Prepare / Launch / Cancel (LaunchRefused: the runway), the alert lines (Sim/AlertLines), the reliefs (Stop),
    // CarrierAir.Prepare / Launch / Cancel. Refresh runs 4 times a second: an integer signature of everything it shows (the clock aside) and the
    // clock's minute are compared, and nothing is made while neither changed (no rows, no commands, no strings: an idle tick allocates nothing);
    // the minute alone redoes the timed parts (KPIs, the flight line, the reliefs' lines, the block); rows are kept by key, their commands made
    // once.
    public sealed class AirOpsViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly BaseDefinition _field, _beside;
        private readonly Action<Mover> _show;
        private int _hullId;
        private string _type, _loadout, _callsign;
        private int _count;

        // A field's.
        internal AirOpsViewModel(CampaignSim sim, IFleetPictures pictures, BaseDefinition field, string unitIni = null, Action<Mover> show = null) : this(sim, pictures, show)
        {
            _field = field;
            _beside = sim.State.Definition.ColocatedAirfield(field) ?? sim.State.Definition.ColocatedPort(field);
            _type = unitIni;
            AlertCommand = Command("Alert line", AddAlert);
            AlertVisibility = Visibility.Visible;
            TypesHead = "TYPES ON BASE · ONE SQUADRON EACH";
        }

        // A carrier group's (`hull`: the carrier to show first, else her first).
        internal AirOpsViewModel(CampaignSim sim, IFleetPictures pictures, TaskForce group, Hull hull = null, string unitIni = null, Action<Mover> show = null) : this(sim, pictures, show)
        {
            Group = group;
            _hullId = (hull ?? sim.Deck.Carriers(group).FirstOrDefault())?.Id ?? 0;
            _type = unitIni;
            AlertVisibility = Visibility.Collapsed;
            TypesHead = "WING · ONE SQUADRON PER TYPE";
        }

        private AirOpsViewModel(CampaignSim sim, IFleetPictures pictures, Action<Mover> show)
        {
            _sim = sim;
            _pictures = pictures;
            _show = show;
            for (int i = 0; i < 3; i++)
                Kpis.Add(new Kpi());
            ReadyCommand = Command("Ready", () => Prepare(launch: false));
            LaunchCommand = Command("Launch", () => Prepare(launch: true));
            LessCommand = Command("How many: fewer", () => SetCount(_count - 1));
            MoreCommand = Command("How many: more", () => SetCount(_count + 1));
            MostCommand = Command("How many: max", () => SetCount(int.MaxValue));
            ReferenceCommand = Command("Unit reference", () => { if (_type != null) _pictures.OpenReference(_type); });
            // ((Decks and fields) REBASE at a field and aboard a carrier.)
            RebaseCommand = Command("Rebase", OpenRebase);
            RebaseBackCommand = Command("Rebase: back", CloseRebase);
            RebaseGoCommand = Command("Rebase: send", SendRebase);
            // ((Rework G10) FRONT SUPPORT, the fronts' list and its ASSIGN.)
            FrontCommand = Command("Front support", OpenFronts);
            FrontBackCommand = Command("Front support: back", CloseFronts);
            FrontGoCommand = Command("Front support: assign", SendFront);
        }

        internal TaskForce Group { get; }
        internal BaseDefinition Field => _field;
        public bool IsCarrier => Group != null;
        private CampaignState State => _sim.State;

        // --- What the view binds -----------------------------------------------------------------------

        private string _title = "", _name = "", _context = "", _loadoutHead = "", _countText = "", _ofReady = "", _message = "", _blocked = "", _launchTip, _flightNote = "", _noTypes = "",
            _alertsCount = "", _reliefsCount = "", _actionsTip = "";
        private ImageSource _profile;
        private bool _launchEnabled = true;
        private double _viewHeight = AirOpsList.Height;
        private Visibility _flagsVisibility = Visibility.Collapsed, _profileVisibility = Visibility.Collapsed, _carriersVisibility = Visibility.Collapsed,
            _referenceVisibility = Visibility.Collapsed, _alertsVisibility = Visibility.Collapsed, _reliefsVisibility = Visibility.Collapsed, _noFlights = Visibility.Visible,
            _pickVisibility = Visibility.Collapsed;

        // The window's title: "Kadena · AIR OPS", "USS Midway · air ops" (it follows a carrier switch: CampaignUI's Tick).
        public string Title { get => _title; private set => Set(ref _title, value); }
        public double ViewWidth => AirOpsList.Width;
        // (At most the screen's room under the top bar at the interface scale: CampaignUI sets it, WindowService.ContentMaxHeight.)
        public double ViewHeight { get => _viewHeight; set { if (Set(ref _viewHeight, Math.Max(400, Math.Min(AirOpsList.Height, value)))) OnChanged(nameof(LinesMaxHeight)); } }
        // ((1.0.1 frontSupport, 2c) The lines' list at the window's foot: 260 at most as before; on a short screen (150 % UI scale) less, so
        // the loadout list keeps its room above the buttons and red lines fixed under it: ViewHeight less 470, 120 at least (760: 260, as before;
        // 1080 at 150 %, 600: 130).)
        public double LinesMaxHeight => Math.Min(260, Math.Max(120, _viewHeight - 470));
        public string Name { get => _name; private set => Set(ref _name, value); }
        public string Context { get => _context; private set => Set(ref _context, value); }
        public ObservableCollection<FlagPicture> Flags { get; } = new ObservableCollection<FlagPicture>();
        public Visibility FlagsVisibility { get => _flagsVisibility; private set => Set(ref _flagsVisibility, value); }
        public ImageSource Profile { get => _profile; private set => Set(ref _profile, value); }
        public Visibility ProfileVisibility { get => _profileVisibility; private set => Set(ref _profileVisibility, value); }
        public List<Kpi> Kpis { get; } = new List<Kpi>(3);
        public ObservableCollection<SwitchChoice> Carriers { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility CarriersVisibility { get => _carriersVisibility; private set => Set(ref _carriersVisibility, value); }

        public string TypesHead { get; }
        public ObservableCollection<AirTypeRow> Types { get; } = new ObservableCollection<AirTypeRow>();
        public string NoTypes { get => _noTypes; private set { if (Set(ref _noTypes, value ?? "")) OnChanged(nameof(NoTypesVisibility)); } }
        public Visibility NoTypesVisibility => _noTypes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public string LoadoutHead { get => _loadoutHead; private set => Set(ref _loadoutHead, value); }
        public ICommand ReferenceCommand { get; }
        public Visibility ReferenceVisibility { get => _referenceVisibility; private set => Set(ref _referenceVisibility, value); }
        public ObservableCollection<LoadoutCard> Loadouts { get; } = new ObservableCollection<LoadoutCard>();
        // (The stepper, the callsign and the buttons: shown with a type to launch.)
        public Visibility PickVisibility { get => _pickVisibility; private set => Set(ref _pickVisibility, value); }
        public string CountText { get => _countText; private set => Set(ref _countText, value); }
        public string OfReady { get => _ofReady; private set => Set(ref _ofReady, value); }
        public ICommand LessCommand { get; }
        public ICommand MoreCommand { get; }
        public ICommand MostCommand { get; }
        public ObservableCollection<string> Callsigns { get; } = new ObservableCollection<string>();
        public string SelectedCallsign { get => _callsign; set => Set(ref _callsign, value); }
        public ICommand ReadyCommand { get; }
        public ICommand LaunchCommand { get; }
        public ICommand AlertCommand { get; }
        public Visibility AlertVisibility { get; }
        // (Sim/Rebases) REBASE (fields; (decks and fields) and carriers) and the list of fields and carriers that takes the
        // loadouts' place. The list's REBASE greyed, with its tip, when more are picked than the carrier chosen has room for.
        private string _rebaseTip = "", _rebaseHead = "", _rebaseNote = "", _rebaseWay = "", _rebaseTo, _rebaseGoTip;
        private bool _rebaseEnabled, _rebasing, _rebaseFull;
        public ICommand RebaseCommand { get; }
        public ICommand RebaseBackCommand { get; }
        public ICommand RebaseGoCommand { get; }
        public bool RebaseEnabled { get => _rebaseEnabled; private set => Set(ref _rebaseEnabled, value); }
        public string RebaseTip { get => _rebaseTip; private set => Set(ref _rebaseTip, value); }
        private string _rebaseSource;
        public string RebaseSource
        {
            get => _rebaseSource;
            private set { if (Set(ref _rebaseSource, value)) OnChanged(nameof(RebaseSourceVisibility)); }
        }
        public Visibility RebaseSourceVisibility => string.IsNullOrEmpty(RebaseSource) ? Visibility.Collapsed : Visibility.Visible;
        public string RebaseHead { get => _rebaseHead; private set => Set(ref _rebaseHead, value); }
        public string RebaseNote { get => _rebaseNote; private set => Set(ref _rebaseNote, value); }
        public string RebaseWay { get => _rebaseWay; private set { if (Set(ref _rebaseWay, value ?? "")) OnChanged(nameof(RebaseGoEnabled)); } }
        public bool RebaseGoEnabled => _rebaseTo != null && !_rebaseFull && !Waiting;
        public string RebaseGoTip => _rebaseGoTip;
        public ObservableCollection<RebaseRow> RebaseRows { get; } = new ObservableCollection<RebaseRow>();
        public Visibility RebaseListVisibility => _rebasing ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LoadoutColumnVisibility => _rebasing || _fronting ? Visibility.Collapsed : Visibility.Visible;

        // ((Rework G10) FRONT SUPPORT, the list of fronts that takes the loadouts' place as REBASE's does, the squadron blocked once on a front, the section under
        // Alert lines and Relieved patrols.)
        private string _frontTip = "", _frontHead = "", _frontNote = "", _frontFoot = "", _frontHint = "", _frontGoTip, _frontTo, _frontBlocked = "", _frontsCount = "";
        private bool _frontEnabled, _fronting, _frontPlural;
        private double _frontRadius;
        private Visibility _frontsVisibility = Visibility.Collapsed;
        public ICommand FrontCommand { get; }
        public ICommand FrontBackCommand { get; }
        public ICommand FrontGoCommand { get; }
        public bool FrontEnabled { get => _frontEnabled; private set => Set(ref _frontEnabled, value); }
        public string FrontTip { get => _frontTip; private set => Set(ref _frontTip, value); }
        public string FrontHead { get => _frontHead; private set => Set(ref _frontHead, value); }
        public string FrontNote { get => _frontNote; private set => Set(ref _frontNote, value); }
        public string FrontFoot { get => _frontFoot; private set => Set(ref _frontFoot, value); }
        public string FrontHint { get => _frontHint; private set => Set(ref _frontHint, value); }
        public string FrontGoTip { get => _frontGoTip; private set => Set(ref _frontGoTip, value); }
        public bool FrontGoEnabled => _frontTo != null && !Waiting;
        public ObservableCollection<FrontRow> FrontRows { get; } = new ObservableCollection<FrontRow>();
        public Visibility FrontListVisibility => _fronting ? Visibility.Visible : Visibility.Collapsed;
        // The red block in the buttons' place, the squadron on a front.
        public string FrontBlocked { get => _frontBlocked; private set { if (Set(ref _frontBlocked, value ?? "")) OnChanged(nameof(FrontBlockedVisibility)); } }
        public Visibility FrontBlockedVisibility => _frontBlocked.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.1 frontSupport) Under the buttons, some of the type free: "4 stay for the Korea front and launch by themselves; Recall below frees them.")
        public string FrontHeld { get => _frontHeld; private set { if (Set(ref _frontHeld, value ?? "")) OnChanged(nameof(FrontHeldVisibility)); } }
        public Visibility FrontHeldVisibility => _frontHeld.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        private string _frontHeld = "";
        public ObservableCollection<FrontLineRow> FrontLines { get; } = new ObservableCollection<FrontLineRow>();
        public Visibility FrontsVisibility { get => _frontsVisibility; private set => Set(ref _frontsVisibility, value); }
        public string FrontsCount { get => _frontsCount; private set => Set(ref _frontsCount, value); }
        public bool LaunchEnabled { get => _launchEnabled && !Waiting; private set => Set(ref _launchEnabled, value); }
        public bool ReadyEnabled => !Waiting && (!Shared || Group == null || Group.AtSea);
        public string LaunchTip { get => _launchTip; private set => Set(ref _launchTip, value); }
        public string ActionsTip { get => _actionsTip; private set => Set(ref _actionsTip, value); }
        // The runway out, her deck closed or her in port: a red block over the buttons; empty when none.
        public string Blocked { get => _blocked; private set { if (Set(ref _blocked, value ?? "")) OnChanged(nameof(BlockedVisibility)); } }
        public Visibility BlockedVisibility => _blocked.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        private int _feedback;
        public string Message
        {
            get => _message;
            private set
            {
                ++_feedback;
                if (Set(ref _message, value ?? "")) OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        public ObservableCollection<AlertRow> Alerts { get; } = new ObservableCollection<AlertRow>();
        public Visibility AlertsVisibility { get => _alertsVisibility; private set => Set(ref _alertsVisibility, value); }
        public string AlertsCount { get => _alertsCount; private set => Set(ref _alertsCount, value); }
        public ObservableCollection<ReliefRow> Reliefs { get; } = new ObservableCollection<ReliefRow>();
        public Visibility ReliefsVisibility { get => _reliefsVisibility; private set => Set(ref _reliefsVisibility, value); }
        public string ReliefsCount { get => _reliefsCount; private set => Set(ref _reliefsCount, value); }
        public ObservableCollection<FlightRow> FlightLine { get; } = new ObservableCollection<FlightRow>();
        public string FlightNote { get => _flightNote; private set => Set(ref _flightNote, value); }
        public Visibility NoFlightsVisibility { get => _noFlights; private set => Set(ref _noFlights, value); }

        // (For the tests: how many times a part was made again, and which last.)
        internal int Builds;
        internal string LastBuilt;
        internal string SelectedType => _type;
        internal string SelectedLoadout => _loadout;
        internal int Count => _count;

        // --- Gone, the carrier, the squadrons here ----------------------------------------------------------

        // A carrier's window gone (the group sunk or merged away, not ours, no carrier left in it); checked each tick, nothing made.
        internal bool Gone
        {
            get
            {
                if (Group == null)
                    return false;
                if (!State.TaskForces.Contains(Group) || !State.IsPlayerSide(Group.SideId))
                    return true;
                return Hull() == null;
            }
        }

        // The carrier shown: the one picked, else her group's first carrier (no list made while she is there).
        private Hull Hull()
        {
            List<Hull> ships = Group.Ships;
            for (int i = 0; i < ships.Count; i++)
                if (ships[i].Id == _hullId)
                    return ships[i];
            for (int i = 0; i < ships.Count; i++)
                if (CarrierAir.IsCarrier(_sim.Catalog, _sim.Catalog.Ship(ships[i].UnitIni), ships[i]))
                    return ships[i];
            return null;
        }

        // A field's squadrons (not the airlift fleets kept here: they fly only as airlifts, Sim/Airlift; a carrier's wing ashore included).
        private bool Here(Squadron s) => s.BaseId == _field.id && s.AirliftOf == null && State.IsPlayerSide(s.SideId);

        private List<Squadron> HereSquadrons() => State.Squadrons.Where(Here).ToList();

        // --- Refresh -------------------------------------------------------------------------------------

        private int _signature, _minute = int.MinValue, _fuel, _fuelAcc;
        private bool _built;

        public override void Refresh()
        {
            if (Group != null && Gone)
                return;
            int signature = Signature(), minute = Minute(State.Now), fuel = _fuelAcc;
            if (_built && signature == _signature && minute == _minute && fuel == _fuel)
                return;
            bool all = !_built || signature != _signature;
            _signature = signature;
            _minute = minute;
            // ((Q2.2) A flight's fuel, by its whole percent, is the flight line's alone: it redoes the timed parts, not the types,
            // loadouts and callsigns.)
            _fuel = fuel;
            _built = true;
            if (all)
                Build();
            else
                BuildTimes();
        }

        private static int Minute(DateTime at) => (int)(at.Ticks / TimeSpan.TicksPerMinute);
        private static int Mix(int h, int x) => unchecked(h * 397 ^ x) * 31 + 7;
        private static int Hash(string s) => s == null ? 0 : s.GetHashCode();

        private int Signature()
        {
            CampaignState state = State;
            // ((Tutorial lessons) The lesson's number: the loadouts a lesson lists, and all of them after Free play (Tutorial.LessonGates.Lists).)
            int h = Mix(17, Map.LessonMarks.Signature(state));
            if (_sim.GuestView && _sim.RemoteSeat?.Frame?.Air?.Callsigns is List<string> names)
                foreach (string name in names) h = Mix(h, Hash(name));
            _fuelAcc = 17;
            // (The callsigns taken anywhere, for the free ones offered: Callsigns.Available.)
            for (int i = 0; i < state.Flights.Count; i++)
                h = Mix(h, Hash(state.Flights[i].Name));
            for (int i = 0; i < state.PendingFlights.Count; i++)
                h = Mix(h, Hash(state.PendingFlights[i].Callsign));
            h = Mix(h, Hash(_type));
            // ((Rework G10) The squadrons on a front: a line's coming and going, what it waits for.)
            for (int i = 0; i < state.FrontSupports.Count; i++)
            {
                FrontSupport support = state.FrontSupports[i];
                h = Mix(Mix(Mix(Mix(h, support.Id), support.PendingId), support.FlightId), Minute(support.NextLaunch));
                h = Mix(h, Hash(support.Trouble));
                if (Shared)
                {
                    var order = _sim.Supports.OrderOf(support);
                    _fuelAcc = Mix(_fuelAcc, _sim.Supports.Counting(support) ? 1 : 0);
                    _fuelAcc = Mix(_fuelAcc, order?.Progress.GetHashCode() ?? 0);
                    _fuelAcc = Mix(_fuelAcc, order?.Id ?? 0);
                }
            }
            if (_field != null)
            {
                List<Squadron> squadrons = state.Squadrons;
                for (int i = 0; i < squadrons.Count; i++)
                {
                    Squadron s = squadrons[i];
                    if (!Here(s))
                        continue;
                    h = Mix(h, s.Id);
                    h = Mix(h, Hash(s.Name));
                    h = Mix(h, Hash(s.Nation));
                    for (int j = 0; j < s.Airframes.Count; j++)
                    {
                        Airframe a = s.Airframes[j];
                        h = Mix(h, a.Id);
                        h = Mix(h, (int)a.Status);
                        h = Mix(h, Hash(a.UnitIni));
                        h = Mix(h, Minute(a.Until));
                        h = Mix(h, (int)a.TankerFuelT);
                        h = Mix(h, Hash(a.Nation));
                        h = Mix(h, Hash(a.TankerWaitTold));
                    }
                    for (int j = 0; j < state.PendingFlights.Count; j++)
                        if (state.PendingFlights[j].SquadronId == s.Id)
                            h = Pending(h, state.PendingFlights[j]);
                    for (int j = 0; j < state.Flights.Count; j++)
                        if (state.Flights[j].SquadronId == s.Id)
                            h = Flying(h, state.Flights[j]);
                }
                // ((Sim/Rebases) A flight of another field's on a stop-over here.)
                for (int i = 0; i < state.Flights.Count; i++)
                    if (state.Flights[i].Rebase?.AtStopId == _field.id)
                        h = Flying(h, state.Flights[i]);
                for (int i = 0; i < state.AlertLines.Count; i++)
                {
                    AlertLine l = state.AlertLines[i];
                    if (l.BaseId != _field.id)
                        continue;
                    h = Mix(h, l.Id);
                    h = Mix(h, l.Count);
                    h = Mix(h, l.AutoIntercept ? 3 : 5);
                    h = Mix(h, l.SendPerRaid);
                    h = Mix(h, Hash(l.LoadoutName));
                }
                for (int i = 0; i < state.ReliefStations.Count; i++)
                    if (state.ReliefStations[i].BaseId == _field.id)
                        h = Relief(h, state.ReliefStations[i]);
                if (state.RunwayDamagedUntil.TryGetValue(_field.id, out DateTime until))
                    h = Mix(h, Minute(until));
                if (_beside != null && state.RunwayDamagedUntil.TryGetValue(_beside.id, out DateTime besideUntil))
                    h = Mix(h, Minute(besideUntil));
                BaseStock stock = state.StockOf(_field.id);
                h = Mix(h, (int)stock.JetFuelT);
                foreach (KeyValuePair<string, int> ammo in stock.Ammo)
                    h = Mix(Mix(h, Hash(ammo.Key)), ammo.Value);
                return h;
            }
            List<Hull> ships = Group.Ships;
            h = Mix(h, ships.Count);
            for (int i = 0; i < ships.Count; i++)
                h = Mix(h, ships[i].Id);
            h = Mix(h, Group.AtSea ? 3 : 5);
            h = Mix(h, Hash(Group.PortId));
            Hull hull = Hull();
            if (hull == null)
                return h;
            h = Mix(h, hull.Id);
            if (hull.Wing != null)
            {
                foreach (KeyValuePair<string, int> type in hull.Wing.Aircraft)
                    h = Mix(Mix(h, Hash(type.Key)), type.Value);
                h = Mix(h, (int)(hull.Wing.Points * 10));
                foreach (KeyValuePair<string, int> store in hull.Wing.Stores)
                    h = Mix(Mix(h, Hash(store.Key)), store.Value);
            }
            for (int i = 0; i < hull.Launches.Count; i++)
                h = Mix(Mix(h, Minute(hull.Launches[i].At)), hull.Launches[i].Count);
            for (int i = 0; i < hull.Recovering.Count; i++)
                h = Mix(Mix(Mix(h, Hash(hull.Recovering[i].Type)), hull.Recovering[i].Count), Minute(hull.Recovering[i].Until));
            for (int j = 0; j < state.PendingFlights.Count; j++)
                if (state.PendingFlights[j].CarrierHullId == hull.Id)
                    h = Pending(h, state.PendingFlights[j]);
            // ((Decks and fields) With those that left her deck on a rebase.)
            for (int j = 0; j < state.Flights.Count; j++)
                if (state.Flights[j].CarrierHullId == hull.Id || state.Flights[j].DetachedFromHullId == hull.Id || state.Flights[j].LeftHullId == hull.Id)
                    h = Flying(h, state.Flights[j]);
            for (int j = 0; j < state.Squadrons.Count; j++)
                if (state.Squadrons[j].DetachedFromHullId == hull.Id)
                    h = Mix(h, state.Squadrons[j].Airframes.Count);
            for (int i = 0; i < state.ReliefStations.Count; i++)
                if (state.ReliefStations[i].CarrierHullId == hull.Id)
                    h = Relief(h, state.ReliefStations[i]);
            return h;
        }

        private int Pending(int h, PendingFlight p)
        {
            h = Mix(h, p.Id);
            if (_sim.GuestView)
                h = Mix(h, _sim.RemoteSeat?.Frame?.Air?.Versions?.TryGetValue(p.Id, out var ticket) == true ? ticket.Revision : 0);
            h = Mix(h, p.Airframes.Count);
            h = Mix(h, Minute(p.ReadyAt));
            h = Mix(h, p.LaunchWhenReady ? 3 : 5);
            h = Mix(h, p.AlertLineId);
            h = Mix(h, p.StationId);
            h = Mix(h, Hash(p.Callsign));
            // ((1.0.4) Its order given on the ground, by identity (a new one is a new object): its row's line and Launch.)
            h = Mix(h, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p.Order));
            return Mix(h, Hash(p.UnitIni));
        }

        private int Flying(int h, Flight f)
        {
            h = Mix(h, f.Id);
            h = Mix(h, f.Airframes.Count);
            // (Its fuel and a tanker's load as shown, whole: the flight line's own signature.)
            _fuelAcc = Mix(Mix(_fuelAcc, (int)Math.Round(100 * f.FuelNm / Math.Max(1, f.MaxFuelNm), MidpointRounding.AwayFromZero)),
                           (int)Math.Round(f.TankerFuelT, MidpointRounding.AwayFromZero));
            if (Shared && f.FrontSupportId != 0) _fuelAcc = Mix(_fuelAcc, f.Mission?.HoldSince != null ? 1 : 0);
            h = Mix(h, f.Returning ? 3 : 5);
            h = Mix(h, Hash(f.Name));
            h = Mix(h, Hash(f.Rebase?.AtStopId));
            h = Mix(h, f.Rebase != null ? Hash(f.Rebase.ToId) : 0);
            h = Mix(h, f.Rebase?.ToHullId ?? 0);
            return Mix(h, f.Route.Count);
        }

        private static int Relief(int h, ReliefStation r)
        {
            h = Mix(h, r.Id);
            h = Mix(h, r.FlightId);
            h = Mix(h, r.ReliefPendingId);
            h = Mix(h, r.ReliefFlightId);
            h = Mix(h, r.Waiting ? 3 : 5);
            return Mix(h, r.Count);
        }

        // --- Building --------------------------------------------------------------------------------------

        // What the window shows of the state now (the timed parts too).
        private void Build()
        {
            Builds++;
            LastBuilt = "all";
            Hull hull = Group != null ? Hull() : null;
            if (hull != null)
                _hullId = hull.Id;
            if (Shared) DispatchButtons();
            BuildHeader(hull);
            BuildTypes(hull);
            BuildPick(hull);
            BuildLoadouts(hull);
            List<string> callsigns = _sim.GuestView ? _sim.RemoteSeat?.Frame?.Air?.Callsigns ?? new List<string>()
                : Core.Sim.Callsigns.Available(State, Group?.SideId ?? State.OwnerOf(_field.id), 8);
            if (!Callsigns.SequenceEqual(callsigns))
            {
                Callsigns.Clear();
                foreach (string c in callsigns)
                    Callsigns.Add(c);
            }
            if (_callsign == null || !Callsigns.Contains(_callsign))
                SelectedCallsign = Callsigns.FirstOrDefault();
            BuildAlerts();
            BuildTimed(hull);
        }

        // The timed parts alone (the clock's minute moved): the KPIs, the block, the reliefs' lines, the flight line.
        private void BuildTimes()
        {
            Builds++;
            LastBuilt = "times";
            BuildTimed(Group != null ? Hull() : null);
            TimeRebase();
            TimeFronts();
        }

        // --- Front support (Sim/FrontSupports)------------------------------------------------------------

        // The squadron or the carrier's aircraft of the type shown, while on a front.
        private FrontSupport OnFront(Hull hull) =>
            _type == null ? null : hull != null ? _sim.Supports.Holding(hull, _type) : _sim.Supports.Holding(SquadronOf(), _type);

        // The chosen loadout's range from here.
        private (LoadoutSpec Loadout, double Range) ChosenRange(Hull hull)
        {
            LoadoutSpec loadout = _type == null || _loadout == null ? null : hull != null
                ? CarrierAir.Loadouts(_sim.Catalog, _type, _sim.Catalog.Ship(hull.UnitIni)).FirstOrDefault(l => l.Name == _loadout) : _sim.Catalog.Aircraft(_type).Loadouts.FirstOrDefault(l => l.Name == _loadout);
            return (loadout, loadout == null ? 0 : hull != null ? _sim.Deck.DeckRangeNm(hull, _type, loadout) : _sim.Catalog.Aircraft(_type).RangeNm(loadout));
        }

        // The button: live with a usable loadout chosen, none of the type on a front already, one or more ready.
        private void FillFrontButton(Hull hull)
        {
            string refused = _type == null || _loadout == null ? "Nothing ready to assign."
                : !_sim.Supports.HasLandWar ? FrontSupports.NoLandWar
                : hull != null ? _sim.Supports.Refused(hull, Group, _type, _loadout) : _sim.Supports.Refused(SquadronOf(), _type, _loadout);
            int ready = ReadyOf(hull);
            FrontEnabled = refused == null && ready > 0;
            FrontTip = refused ?? (ready == 0 ? (hull != null ? "None can launch." : "Ready aircraft only.") : "Put this squadron on a front under an air support order: once, and it flies by itself.");
            if (_fronting && !FrontEnabled)
                CloseFronts(automatic: true);
        }

        private void OpenFronts()
        {
            Hull hull = Group != null ? Hull() : null;
            var (loadout, range) = ChosenRange(hull);
            if (!FrontEnabled || loadout == null || _count < 1)
            {
                Message = FrontEnabled ? "Nothing ready to assign." : FrontTip;
                return;
            }
            if (hull == null && SquadronOf() is Squadron squadron && LessonRefused(squadron.Id, Tutorial.LessonGates.FrontSupport) is string locked)
            {
                Message = locked;
                return;
            }
            GeoPoint from = hull != null ? Group.Position : State.Position(_field);
            string side = Group?.SideId ?? SquadronOf()?.SideId ?? State.PlayerSideId;
            AircraftSpec spec = _sim.Catalog.Aircraft(_type);
            List<FrontChoice> choices = _sim.Supports.Choices(side, from, range, spec.CruiseKnots, _count);
            FrontRows.Clear();
            foreach (FrontChoice c in choices)
            {
                string id = c.FrontId;
                FrontRows.Add(new FrontRow
                {
                    FrontId = id, Minutes = c.TransitMinutes, Front = c.Name, Nm = $"{c.Nm:N0}", Order = c.Order, OnIt = c.OnIt, Gives = c.Gives, Tip = c.Tip, Warned = c.Warned, Can = c.Can,
                    OrderId = Shared && c.Can ? _sim.Supports.OrderOn(side, id)?.Id ?? 0 : 0,
                    Command = Command("Front support: front picked", () => PickFront(id)),
                });
            }
            FrontHead = $"FRONT SUPPORT {_count} × {spec.DisplayName.ToUpperInvariant()} · {DynamicCampaignMod.Core.Sim.Callsigns.Stem(_callsign ?? "Flight").ToUpperInvariant()} · {_loadout.ToUpperInvariant()}";
            _frontRadius = AirOpsList.Radius(range);
            Message = "";
            _fronting = true;
            if (Shared) ReviewFlight();
            _frontTo = null;
            OnChanged(nameof(FrontListVisibility));
            OnChanged(nameof(LoadoutColumnVisibility));
            PickFront(FrontRows.FirstOrDefault(r => r.Can)?.FrontId);
        }

        private void PickFront(string id)
        {
            FrontRow chosen = id == null ? null : FrontRows.FirstOrDefault(r => r.FrontId == id && r.Can);
            _frontTo = chosen?.FrontId;
            _flightDraft++;
            foreach (FrontRow row in FrontRows)
                row.Selected = ReferenceEquals(row, chosen);
            FrontGoTip = chosen != null ? "Put it on the front: once, and it flies by itself" : "Out of reach";
            OnChanged(nameof(FrontGoEnabled));
            TimeFronts();
        }

        // The list's times, as the clock moves.
        private void TimeFronts()
        {
            if (!_fronting)
                return;
            Hull hull = Group != null ? Hull() : null;
            var (loadout, _) = ChosenRange(hull);
            FrontRow chosen = FrontRows.FirstOrDefault(r => r.FrontId == _frontTo);
            string off = FrontSupports.Clock(_sim.Supports.FirstLaunch(loadout, _field?.id));
            FrontNote = chosen != null ? $"radius ≈ {_frontRadius:N0} nm · launches {off}" : $"radius ≈ {_frontRadius:N0} nm";
            FrontFoot = chosen != null ? $"Launches by itself each day at {off}, over the front about {Math.Round(chosen.Minutes / 5) * 5:0} min later."
                : "Nothing to assign: no fought front under an order is within this loadout's radius.";
            FrontHint = chosen != null ? "Assigned once: it needs no mission. It flies until the order ends or you recall it." : "Rebase it nearer the front, or put a squadron in reach on it.";
        }

        private void CloseFronts() => CloseFronts(automatic: false);

        private void CloseFronts(bool automatic)
        {
            _flightDraft++;
            _fronting = false;
            _frontTo = null;
            if (!automatic || !_sim.GuestView) Message = "";
            FrontRows.Clear();
            OnChanged(nameof(FrontGoEnabled));
            OnChanged(nameof(FrontListVisibility));
            OnChanged(nameof(LoadoutColumnVisibility));
        }

        private bool Shared => _sim.GuestView || SharedRecovery.OwnsCampaign(_sim);
        private int _flightDraft;
        private string _sourceKey, _draftSource, _draftCallsign, _draftLoadout;
        private int _draftCount;
        private bool Waiting => _sim.GuestView && _sim.RemoteSeat?.Pending.Blocked(
            _rebasing || _fronting ? _draftSource : _sourceKey) == true;

        private void ReviewFlight()
        {
            _flightDraft++;
            _draftSource = _sourceKey;
            _draftCount = _count;
            _draftCallsign = _callsign;
            _draftLoadout = _loadout;
        }

        private void DispatchButtons()
        {
            OnChanged(nameof(ReadyEnabled));
            OnChanged(nameof(LaunchEnabled));
            OnChanged(nameof(RebaseGoEnabled));
            OnChanged(nameof(FrontGoEnabled));
        }

        private void SendChange(Decision choice, string confirmed)
        {
            if (choice.Kind is "recall-support" or "stop-relief" &&
                _sim.RemoteSeat?.Pending.Blocked(choice.Kind + "/" + choice.Id) == true) return;
            Message = "Waiting for host.";
            int feedback = _feedback;
            string refused = _sim.Decide(choice, error =>
            {
                if (feedback == _feedback) Message = error ?? confirmed;
            });
            if (refused != null) Message = refused;
        }

        private void SendFlight(bool launch, int squadron, int deck)
        {
            Message = "Waiting for host.";
            int feedback = _feedback;
            string error = _sim.Forward(launch ? "air-launch" : "air-prepare", type: _type, load: _loadout,
                count: _count, squadron: squadron, deck: deck, callsign: _callsign, completed: result =>
                {
                    DispatchButtons();
                    if (_feedback == feedback) Message = result ?? "Flight order confirmed.";
                });
            DispatchButtons();
            if (error != null) Message = error;
        }

        private void Dispatch(bool rebase)
        {
            string target = rebase ? _rebaseTo : _frontTo;
            if (target == null || Waiting) return;
            Hull deck = Group == null ? null : Hull();
            Squadron squadron = Group == null ? SquadronOf(rebase) : null;
            var choice = new Decision
            {
                Kind = rebase ? "rebase" : "support", Id = squadron?.Id ?? 0, Target = deck?.Id ?? 0,
                Type = _type, Text = _loadout, Count = _count, Callsign = _callsign, Key = target
            };
            bool changed = _draftSource != AirCommand.SourceKey(choice.Id, choice.Target, _type) ||
                _draftCallsign != _callsign || _draftCount != _count || !rebase && _draftLoadout != _loadout;
            if (rebase)
            {
                if (!_rebaseChoices.TryGetValue(target, out var destination)) return;
                choice.Expected = DecisionGuard.RebaseTerms(State, choice, destination.Room);
                changed |= choice.Expected != DecisionGuard.Expected(_sim, choice);
            }
            else
            {
                var row = FrontRows.FirstOrDefault(r => r.FrontId == target && r.Can);
                changed |= row == null || row.OrderId == 0 ||
                    row.OrderId != _sim.Supports.OrderOn(State.PlayerSideId, target)?.Id;
            }
            if (changed)
            {
                if (rebase) CloseRebase(); else CloseFronts();
                Again();
                Message = "Flight or destination changed. Review the current options.";
                return;
            }

            int draft = _flightDraft;
            if (_sim.GuestView) Message = "Waiting for the host to confirm the flight.";
            int feedback = _feedback;
            void Complete(string error)
            {
                DispatchButtons();
                // The authoritative redraw may close an exhausted source or
                // select a different squadron before this receipt is released.
                // Never close a new draft or replace later feedback.
                if (_feedback != feedback) return;
                if (error == null && draft == _flightDraft)
                {
                    if (rebase) CloseRebase(); else CloseFronts();
                }
                Again();
                Message = error ?? (rebase ? "Rebase confirmed." : "Front support confirmed.");
            }
            if (!_sim.GuestView)
            {
                Complete(CampaignDecisions.Flight(_sim, choice));
                return;
            }
            string refused = _sim.Decide(choice, Complete);
            DispatchButtons();
            if (refused != null) Message = refused;
        }

        private void SendFront()
        {
            if (Shared) { Dispatch(false); return; }
            if (_frontTo == null)
                return;
            Hull hull = Group != null ? Hull() : null;
            string refused = hull != null ? _sim.Supports.Assign(hull, Group, _type, _loadout, _count, _callsign ?? "Flight", _frontTo)
                : _sim.Supports.Assign(SquadronOf(), _type, _loadout, _count, _callsign ?? "Flight", _frontTo);
            if (refused != null)
            {
                FrontFoot = refused;
                return;
            }
            CloseFronts();
            Again();
        }

        // The Front support section (under Alert lines and Relieved patrols), and the blocked line.
        private void BuildFrontLines(Hull hull)
        {
            List<FrontSupport> here = hull != null ? _sim.Supports.Aboard(hull.Id) : _sim.Supports.AtField(_field.id);
            Sync(FrontLines, _frontLineRows, here.Select(s => $"s{s.Id}").ToList(), key =>
            {
                int id = int.Parse(key.Substring(1));
                return new FrontLineRow
                {
                    Id = id,
                    Placeholder = "AIR",
                    RecallCommand = Command("Front support: recall", () =>
                    {
                        if (_sim.GuestView) { SendChange(new Decision { Kind = "recall-support", Id = id }, "Front support recalled."); return; }
                        if (_sim.Supports.ById(id) is FrontSupport support)
                            _sim.Supports.Recall(support);
                        Again();
                    }),
                    ShowCommand = Command("Front support: show", () =>
                    {
                        if (_sim.Supports.ById(id) is FrontSupport support && State.Flights.FirstOrDefault(f => f.Id == support.FlightId) is Flight flight)
                            _show?.Invoke(flight);
                    }),
                };
            });
            foreach (FrontSupport s in here)
            {
                FrontLineRow row = _frontLineRows[$"s{s.Id}"];
                Flight flying = State.Flights.FirstOrDefault(f => f.Id == s.FlightId);
                row.Aircraft = AirOpsList.Count(_sim.Catalog, flying?.Airframes.Count ?? s.Count, s.UnitIni);
                row.Loadout = s.LoadoutName;
                row.Profile ??= _pictures.Profile(s.UnitIni);
                row.Info = _sim.Supports.Line(s);
                row.ShowVisibility = flying != null && _show != null ? Visibility.Visible : Visibility.Collapsed;
            }
            FrontsVisibility = here.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FrontsCount = _sim.Supports.HeadOf(here);
        }

        // --- Rebase (Sim/Rebases) ---------------------------------------------------------------------------

        private Dictionary<string, Rebases.Choice> _rebaseChoices = new Dictionary<string, Rebases.Choice>();

        // REBASE: the fields ours, worked out once as it is pressed (a click's work, the clock only moves their times); the loadouts make way.
        // ((Decks and fields) Aboard a carrier too, from her deck; and our carriers at sea in the list: "steer for her", her room
        // for the type in There, greyed "not her type", "no room" (in There) or "beyond one leg" (in Way).)
        private void OpenRebase()
        {
            Hull hull = Group != null ? Hull() : null;
            Squadron squadron = hull == null ? SquadronOf(rebase: Shared) : null;
            if (Shared && squadron != null && _sim.Supports.Free(squadron, _type) < _count)
            {
                Message = $"Only {_sim.Supports.Free(squadron, _type)} aircraft in {squadron.Name} can rebase. Reduce the count.";
                return;
            }
            if (_type == null || _count < 1 || hull == null && squadron == null)
            {
                Message = "Nothing ready to assign.";
                return;
            }
            string refused = hull != null ? _sim.Rebases.Refused(hull, _type) : LessonRefused(squadron.Id, Tutorial.LessonGates.Rebase) ?? _sim.Rebases.Refused(squadron) ?? BaseStrikes.RunwayOutText(State, squadron.BaseId);
            if (refused != null)
            {
                Message = refused;
                return;
            }
            List<Rebases.Choice> choices = hull != null ? _sim.Rebases.Choices(hull, _type, _count) : _sim.Rebases.Choices(squadron, _type, _count);
            if (choices.Count == 0)
            {
                Message = "No other field of ours.";
                return;
            }
            _rebaseChoices = choices.ToDictionary(c => c.Key);
            RebaseRows.Clear();
            string type = _sim.Catalog.DisplayName(_type);
            foreach (Rebases.Choice c in choices)
            {
                string id = c.Key;
                bool deck = c.Carrier != null, there = deck && (c.NoWay == Rebases.NotHerType || c.NoWay == Rebases.NoRoom);
                string way = deck ? (c.NoWay == Rebases.BeyondOneLeg ? c.NoWay : c.Way) : c.NoWay ?? c.Way;
                RebaseRows.Add(new RebaseRow
                {
                    Key = id, Hours = c.Hours, Field = c.Name, Nm = $"{c.Nm:N0}", Reaches = c.NoWay == null,
                    Way = c.NoWay == null && c.Danger != null ? $"{way} · enemy air seen near" : way, Warned = c.NoWay == null && c.Danger != null,
                    Room = deck ? "" : FieldLimits.RoomText(c.Room), RoomShort = !deck && _count > c.Room,
                    Stocks = deck ? (there ? c.NoWay : $"room {c.Room} {type}") : c.Stocks, StocksShort = deck ? there : c.Stocks != Rebases.Good,
                    Tip = (deck && c.NoWay != null ? $"{c.Name}: {c.NoWay}." : c.NoWay) ?? (c.Danger != null ? $"The way passes {c.Danger}." : null),
                    Command = Command("Rebase: field picked", () => PickRebase(id)),
                });
            }
            RebaseHead = $"REBASE {_count} × {_sim.Catalog.DisplayName(_type).ToUpperInvariant()} · {(_callsign ?? "FLIGHT").ToUpperInvariant()} · UNARMED";
            Message = "";
            _rebasing = true;
            RebaseSource = Shared && squadron != null ? "From " + squadron.Name : null;
            // Capture what the heading actually shows. A later row selection
            // cannot approve a different hidden count, callsign or source.
            if (Shared)
            {
                ReviewFlight();
                if (squadron != null)
                {
                    _draftSource = AirCommand.SourceKey(squadron.Id, 0, _type);
                }
            }
            OnChanged(nameof(RebaseListVisibility));
            OnChanged(nameof(LoadoutColumnVisibility));
            TimeRebase();
        }

        private void PickRebase(string id)
        {
            if (!_rebasing || !_rebaseChoices.ContainsKey(id)) return;
            _rebaseTo = id;
            _flightDraft++;
            foreach (RebaseRow row in RebaseRows)
                row.Selected = row.Key == id;
            Rebases.Choice c = _rebaseChoices[id];
            string from = _field?.name ?? (Group != null ? Hull()?.Name : null) ?? "";
            // ((Decks and fields) To a carrier: "NAF Atsugi → USS Nimitz, steering for her as she moves"; more than her room greys
            // REBASE, "USS Nimitz has room for 4 F/A-18A".)
            RebaseWay = c.Carrier != null ? $"{from} → {c.Name}, steering for her as she moves"
                : string.Join(" → ", new[] { from }.Concat(c.Stops.Select(s => State.Base(s).name)).Append(c.Name));
            RoomForCount();
        }

        // REBASE greyed when more are picked than the carrier chosen has room for; again as the count changes (SetCount).
        private void RoomForCount()
        {
            Rebases.Choice c = _rebaseTo != null && _rebaseChoices.TryGetValue(_rebaseTo, out Rebases.Choice picked) ? picked : null;
            _rebaseFull = c?.Carrier != null && _count > c.Room;
            _rebaseGoTip = _rebaseFull ? _sim.Rebases.RoomText(c.Carrier, c.Room, _type) : null;
            OnChanged(nameof(RebaseGoEnabled));
            OnChanged(nameof(RebaseGoTip));
            // (A field is never refused: its room amber, one line said for the field picked.)
            foreach (RebaseRow row in RebaseRows)
                if (_rebaseChoices.TryGetValue(row.Key, out Rebases.Choice choice) && choice.Carrier == null)
                    row.RoomShort = _count > choice.Room;
            RebaseRoomWarn = c != null && c.Carrier == null && _count > c.Room ? FieldLimits.WouldBeOver(c.Name, c.Limit - c.Room + _count, c.Limit) : "";
        }

        private string _rebaseRoomWarn = "";
        public string RebaseRoomWarn
        {
            get => _rebaseRoomWarn;
            private set
            {
                if (Set(ref _rebaseRoomWarn, value))
                    OnChanged(nameof(RebaseRoomWarnVisibility));
            }
        }
        public Visibility RebaseRoomWarnVisibility => _rebaseRoomWarn.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        private void CloseRebase() => CloseRebase(automatic: false);

        private void CloseRebase(bool automatic)
        {
            _flightDraft++;
            _rebasing = false;
            _rebaseTo = null;
            _rebaseFull = false;
            _rebaseGoTip = null;
            RebaseRoomWarn = "";
            RebaseWay = "";
            if (!automatic || !_sim.GuestView) Message = "";
            RebaseRows.Clear();
            OnChanged(nameof(RebaseGoEnabled));
            OnChanged(nameof(RebaseGoTip));
            OnChanged(nameof(RebaseListVisibility));
            OnChanged(nameof(LoadoutColumnVisibility));
        }

        private void SendRebase()
        {
            if (Shared) { Dispatch(true); return; }
            if (_rebaseTo == null)
                return;
            Hull hull = Group != null ? Hull() : null;
            PendingFlight pending = hull != null
                ? _sim.Rebases.Send(hull, _type, _count, _callsign ?? "Flight", _rebaseTo, out string refused)
                : _sim.Rebases.Send(SquadronOf(), _type, _count, _callsign ?? "Flight", _rebaseTo, out refused);
            if (pending == null)
            {
                Message = refused;
                return;
            }
            CloseRebase();
            Again();
        }

        // The list's times, as the clock moves.
        private void TimeRebase()
        {
            if (!_rebasing)
                return;
            DateTime now = State.Now;
            foreach (RebaseRow row in RebaseRows)
                row.Arrives = row.Reaches ? Core.Sim.TimeText.At(now.AddHours(row.Hours), now) : "";
            // ((Decks and fields) Off a deck: her loadouts, her range off her, no runway to slow it.)
            Hull hull = Group != null ? Hull() : null;
            int minutes = _sim.Rebases.LoadoutOf(_type, hull)?.ReadyUpMinutes ?? 0;
            double factor = hull != null ? 1 : BaseStrikes.TurnaroundFactor(State, _field.id);
            RebaseNote = $"{_sim.Rebases.LegNm(_type, hull):N0} nm a leg · off {Core.Sim.TimeText.At(now.AddMinutes(minutes * factor), now)}";
        }

        private void BuildTimed(Hull hull)
        {
            BuildKpis(hull);
            BuildReliefs(hull);
            BuildFrontLines(hull);
            BuildFlightLine(hull);
        }

        private void BuildHeader(Hull hull)
        {
            if (hull != null)
            {
                Title = $"{hull.Name} · air ops";
                Name = hull.Name;
                string where = Group.AtSea ? "at sea" : $"in port at {State.Base(Group.PortId)?.name ?? "port"}";
                Context = $"Carrier · {_sim.Catalog.DisplayName(hull.UnitIni)} · {where}";
                Profile = _pictures.Profile(hull.UnitIni);
                ProfileVisibility = Visibility.Visible;
                FlagsVisibility = Visibility.Collapsed;
                // The carrier switch: her group's carriers.
                List<Hull> carriers = _sim.Deck.Carriers(Group);
                if (!_carrierIds.SequenceEqual(carriers.Select(c => c.Id)))
                {
                    _carrierIds.Clear();
                    Carriers.Clear();
                    foreach (Hull c in carriers)
                    {
                        int id = c.Id;
                        _carrierIds.Add(id);
                        Carriers.Add(new SwitchChoice(c.Name, Command("Carrier picked", () => PickCarrier(id)), $"Her air ops: {c.Name}"));
                    }
                }
                for (int i = 0; i < Carriers.Count; i++)
                    Carriers[i].On = carriers[i].Id == hull.Id;
                CarriersVisibility = Carriers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            Title = $"{_field.name} · AIR OPS";
            Name = _field.name;
            List<Squadron> squadrons = HereSquadrons();
            List<string> nations = squadrons.SelectMany(s => s.Airframes.Select(a => SquadronRule.NationOf(State, s, a))).GroupBy(n => n)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).Where(n => n != null).ToList();
            Context = "Airfield · " + (nations.Count > 0 ? string.Join(" · ", nations.Select(CareerRecord.NationName)) : State.Definition.Side(State.OwnerOf(_field.id))?.name ?? "");
            // (At most four flags: compared with the first four, so more nations don't make them again each time.)
            List<string> shownNations = nations.Take(4).Select(CareerRecord.NationName).ToList();
            if (!Flags.Select(f => f.Tip).SequenceEqual(shownNations))
            {
                Flags.Clear();
                foreach (string n in nations.Take(4))
                    Flags.Add(new FlagPicture { Flag = _pictures.Flag(n), Tip = CareerRecord.NationName(n) });
            }
            FlagsVisibility = Flags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProfileVisibility = Visibility.Collapsed;
        }

        private void BuildKpis(Hull hull)
        {
            DateTime now = State.Now;
            if (hull != null)
            {
                CarrierAir deck = _sim.Deck;
                ShipSpec spec = _sim.Catalog.Ship(hull.UnitIni);
                var (deckValue, deckSub) = AirOpsList.Deck(deck.CycleUsed(hull), CarrierAir.CycleOf(hull), deck.NextPlace(hull), now);
                string refused = DeckRefused(hull);
                Kpis[0].Fill("Deck", deckValue, deckSub, warn: refused != null, tip: refused ?? $"Her deck launches at most {CarrierAir.CycleOf(hull)} aircraft an hour; those arming hold their places.");
                List<CarrierAir.DeckType> wing = deck.Wing(hull);
                var (aboard, aboardSub) = AirOpsList.Aboard(wing.Sum(w => w.Aboard), wing.Sum(w => w.Full), wing.Sum(w => w.Lost));
                Kpis[1].Fill("Aboard", aboard, aboardSub);
                bool counted = CarrierWings.Capacity(spec, hull) != null;
                var (magazine, magazineSub) = AirOpsList.Magazine(counted ? CarrierWings.MagazineLevel(spec, hull) : (double?)null);
                Kpis[2].Fill("Magazine", magazine, magazineSub, tip: counted ? "Her magazine's ammunition points and accountable rounds, of a full load." : "This carrier's magazine is not counted.");
                Blocked = refused ?? "";
                LaunchEnabled = !Shared || refused == null;
                LaunchTip = Shared && refused != null ? refused : "Take off as soon as they are armed.";
                return;
            }
            List<Squadron> squadrons = HereSquadrons();
            int ready = 0, airborne = 0;
            foreach (Squadron s in squadrons)
                foreach (Airframe a in s.Airframes)
                {
                    if (a.Status == AirframeStatus.Airborne)
                        airborne++;
                    if (a.Status == AirframeStatus.Ready)
                        ready++;
                }
            // (BASED: all that belongs to the field against its limit, amber past it.)
            int limit = FieldLimits.Of(_field, _sim.Catalog), based = FieldLimits.Count(FieldLimits.Based(State, State.OwnerOf(_field.id)), _field.id);
            var (value, sub) = AirOpsList.Based(based, limit);
            Kpis[0].Fill("Based", value, sub, tip: AirOpsList.BasedTip(based, limit), caution: based > limit);
            var (readyValue, readySub) = AirOpsList.Ready(ready, airborne);
            Kpis[1].Fill("Ready", readyValue, readySub);
            DateTime? outUntil = BaseStrikes.RunwayOutUntil(State, _field);
            var (runway, runwaySub) = AirOpsList.Runway(outUntil, now);
            Kpis[2].Fill("Runway", runway, runwaySub, warn: outUntil != null);
            string runwayOut = BaseStrikes.RunwayOutText(State, _field.id);
            Blocked = runwayOut != null
                ? $"{runwayOut}: nothing takes off from here; arming and turning round take {BaseStrikes.RunwayFactor:0} times as long. Flights may still land."
                : "";
            string closure = Shared ? AirCommand.LaunchRefusal(_sim, null, _field.id) : runwayOut;
            if (runwayOut == null && closure != null) Blocked = closure;
            LaunchEnabled = closure == null;
            LaunchTip = closure ?? "Take off now, or as soon as they are armed.";
        }

        // Why her deck can't launch now (in port, closed by the weather), or null.
        private string DeckRefused(Hull hull) => _sim.Deck.LaunchRefused(hull) ?? (_sim.Weather.DeckClosedText(hull.Id) is string closed ? closed + "." : null);

        private void BuildTypes(Hull hull)
        {
            var rows = new List<(string Key, string Line, string Second, string Tanker, bool Flies, string Tip)>();
            if (hull != null)
            {
                foreach (CarrierAir.DeckType w in _sim.Deck.Wing(hull).OrderByDescending(w => w.Flies).ThenByDescending(w => w.Full))
                {
                    var (line, second) = AirOpsList.DeckLines(w);
                    rows.Add((w.Type, line, second, "", w.Flies, w.Flies ? null : _sim.Catalog.Aircraft(w.Type)?.Helicopter == true
                        ? "A helicopter: it stays aboard and fights in battles only." : "Fights in battles only: it stays aboard."));
                }
            }
            else
            {
                List<Squadron> squadrons = HereSquadrons();
                foreach (var type in squadrons.SelectMany(s => s.Airframes.Select(a => (Squadron: s, Airframe: a))).GroupBy(x => x.Airframe.UnitIni)
                             .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
                {
                    int Of(AirframeStatus status) => type.Count(x => x.Airframe.Status == status);
                    string line = AirOpsList.FieldLine(type.Count(), Of(AirframeStatus.Ready), Of(AirframeStatus.Arming) + Of(AirframeStatus.Armed), Of(AirframeStatus.Airborne), Of(AirframeStatus.Maintenance));
                    string tanker = "";
                    if (Tankers.Capacity(State.Definition, type.Key) is TankerDefinition full)
                    {
                        var ground = type.Where(x => x.Airframe.Status != AirframeStatus.Airborne).ToList();
                        string waiting = ground.Select(x => Core.Sim.Tankers.Waiting(State, x.Squadron, x.Airframe)).FirstOrDefault(w => w != null);
                        tanker = AirOpsList.TankerLine(ground.Select(x => x.Airframe.TankerFuelT).ToList(), full, waiting);
                    }
                    rows.Add((type.Key, line, "", tanker, true, null));
                }
            }
            Sync(Types, _typeRows, rows.Select(r => r.Key).ToList(), key => new AirTypeRow
            {
                Key = key,
                TypeName = _sim.Catalog.DisplayName(key),
                Name = _sim.Catalog.DisplayName(key),
                Profile = _pictures.Profile(key),
                Placeholder = "AIR",
                Command = Command("Type picked", () => PickType(key)),
            });
            foreach (var r in rows)
            {
                AirTypeRow row = _typeRows[r.Key];
                row.Line = r.Line;
                // ((Rework G10) "on front support: Korea"; aboard, the line after her counts.)
                // ((1.0.1 frontSupport) "4 on front support: Korea · 8 free": only those it flies are held.)
                Squadron holder = hull == null ? HereSquadrons().FirstOrDefault(s => _sim.Supports.Holding(s, r.Key) != null) : null;
                FrontSupport support = hull != null ? _sim.Supports.Holding(hull, r.Key) : _sim.Supports.Holding(holder, r.Key);
                string onFront = support == null ? null : _sim.Supports.OnFrontLine(support, hull != null ? _sim.Supports.Free(hull, r.Key) : _sim.Supports.Free(holder, r.Key));
                row.Second = support != null && hull == null ? onFront : r.Second;
                row.Tanker = support != null && hull != null ? onFront : r.Tanker;
                row.Flies = r.Flies;
                row.Opacity = r.Flies ? 1 : 0.45;
                row.Tip = r.Tip;
            }
            if (_type == null || !_typeRows.TryGetValue(_type, out AirTypeRow chosen) || !chosen.Flies)
                _type = Types.FirstOrDefault(t => t.Flies)?.Key;
            foreach (AirTypeRow row in Types)
                row.Selected = row.Key == _type;
            NoTypes = Types.Count == 0 ? (hull != null ? "No aircraft aboard." : "No aircraft at this field.")
                : _type == null ? "No fixed-wing aircraft in her wing: her helicopters fight in battles only." : "";
        }

        private readonly List<int> _carrierIds = new List<int>();
        private readonly Dictionary<string, AirTypeRow> _typeRows = new Dictionary<string, AirTypeRow>();
        private readonly Dictionary<string, LoadoutCard> _cards = new Dictionary<string, LoadoutCard>();
        private readonly Dictionary<string, AlertRow> _alertRows = new Dictionary<string, AlertRow>();
        private readonly Dictionary<string, ReliefRow> _reliefRows = new Dictionary<string, ReliefRow>();
        private readonly Dictionary<int, int> _shownFlights = new();
        private readonly Dictionary<int, (PendingFlight Flight, string Terms)> _shownJobs = new();
        private readonly Dictionary<int, string> _shownAlerts = new();

        private bool CurrentFlight(int id)
        {
            if (!Shared) return true;
            if (_sim.GuestView && _shownFlights.TryGetValue(id, out int revision))
            {
                if (_sim.RemoteSeat?.Frame?.Air?.Versions?.TryGetValue(id, out var version) == true &&
                    version.Revision == revision) return true;
            }
            else if (_shownJobs.TryGetValue(id, out var shown))
            {
                var current = State.PendingFlights.FirstOrDefault(p => p.Id == id);
                if (current != null && (_sim.GuestView || current == shown.Flight) &&
                    shown.Terms == FlightOrders.Terms(State, current)) return true;
            }
            Again();
            Message = "Flight changed. Review its current orders.";
            return false;
        }

        private readonly Dictionary<string, FlightRow> _flightRows = new Dictionary<string, FlightRow>();
        private readonly Dictionary<string, FrontLineRow> _frontLineRows = new Dictionary<string, FrontLineRow>();

        // A list kept in step with `keys`: rows kept by key (made once, with their commands), the list made again only when the keys change.
        private static void Sync<T>(ObservableCollection<T> list, Dictionary<string, T> rows, List<string> keys, Func<string, T> make)
        {
            foreach (string key in keys)
                if (!rows.ContainsKey(key))
                    rows[key] = make(key);
            foreach (string gone in rows.Keys.Where(k => !keys.Contains(k)).ToList())
                rows.Remove(gone);
            bool same = list.Count == keys.Count;
            for (int i = 0; same && i < keys.Count; i++)
                same = ReferenceEquals(list[i], rows[keys[i]]);
            if (same)
                return;
            list.Clear();
            foreach (string key in keys)
                list.Add(rows[key]);
        }

        private void BuildLoadouts(Hull hull)
        {
            if (_type == null)
            {
                Loadouts.Clear();
                _cards.Clear();
                LoadoutHead = "LOADOUT";
                ReferenceVisibility = Visibility.Collapsed;
                return;
            }
            AircraftSpec spec = _sim.Catalog.Aircraft(_type);
            LoadoutHead = $"LOADOUT · {_sim.Catalog.DisplayName(_type)}";
            ReferenceVisibility = _pictures.HasReference(_type) ? Visibility.Visible : Visibility.Collapsed;
            var cards = new List<(LoadoutSpec Loadout, string Range, string Arms, bool Short, string Tip)>();
            if (hull != null)
            {
                ShipSpec ship = _sim.Catalog.Ship(hull.UnitIni);
                bool counted = CarrierWings.Capacity(ship, hull) != null;
                foreach (LoadoutSpec l in CarrierAir.Loadouts(_sim.Catalog, _type, ship).OrderBy(l => CarrierAir.StoresMissing(_sim.Catalog, ship, hull, l).Count > 0))
                {
                    // ((Tutorial lessons) The loadout list offers only what the lesson allows when it names one: Tutorial.LessonGates.Lists.)
                    // ((1.0.1 loadouts) Only those in service by the campaign's date, as the battle's deck panel lists them: LoadoutSpec.InService.)
                    if (!Tutorial.LessonGates.Lists(State, _type, l.Name) || !l.InService(State.Now.Year))
                        continue;
                    List<string> missing = CarrierAir.StoresMissing(_sim.Catalog, ship, hull, l);
                    int armable = 0;
                    if (counted)
                        while (armable < AirOpsList.MostCountedDeck && CarrierWings.CanArmAircraft(_sim.Catalog, ship, hull, l, armable + 1, out _))
                            armable++;
                    double range = _sim.Deck.DeckRangeNm(hull, _type, l);
                    cards.Add((l, AirOpsList.RangeLine(spec, range, deck: true), AirOpsList.ArmsLine(armable, true, counted, missing),
                               missing.Count > 0 || counted && armable < Math.Max(1, _count), AirOpsList.CardTip(spec, l, range, true, null)));
                }
            }
            else
            {
                TankerDefinition tanker = Tankers.Capacity(State.Definition, _type);
                foreach (LoadoutSpec l in spec.Loadouts)
                {
                    if (!Tutorial.LessonGates.Lists(State, _type, l.Name) || !l.InService(State.Now.Year))
                        continue;
                    int armable = _sim.Logistics.CanArm(_field.id, l, AirOpsList.MostCounted);
                    double range = spec.RangeNm(l);
                    cards.Add((l, AirOpsList.RangeLine(spec, range, deck: false), AirOpsList.ArmsLine(armable, false, true, null), armable < Math.Max(1, _count),
                               AirOpsList.CardTip(spec, l, range, false, tanker)));
                }
            }
            string type = _type;
            Sync(Loadouts, _cards, cards.Select(c => type + "|" + c.Loadout.Name).ToList(), key => new LoadoutCard
            {
                Key = key,
                Name = key.Substring(type.Length + 1),
                Command = Command("Loadout picked", () => PickLoadout(key.Substring(type.Length + 1))),
            });
            foreach (var c in cards)
            {
                LoadoutCard card = _cards[type + "|" + c.Loadout.Name];
                card.Range = c.Range;
                card.Weapons = AirOpsList.WeaponsLine(_sim.Catalog, c.Loadout);
                card.Tip = c.Tip;
                card.Arms = c.Arms;
                card.Short = c.Short;
            }
            if (_loadout == null || !cards.Any(c => c.Loadout.Name == _loadout))
                _loadout = cards.FirstOrDefault().Loadout?.Name;
            foreach (LoadoutCard card in Loadouts)
                card.Selected = card.Name == _loadout;
            // ((Rework G10) On a front: its loadouts dim, the game's blocked line in place of the buttons, none of them chosen.)
            // ((1.0.1 frontSupport) Only with none free past the aircraft it flies; with some free, the panel as any,
            // "How many" counting them, and a line under the buttons: "4 stay for the Korea front ...".)
            FrontSupport onFront = OnFront(hull);
            bool blocked = onFront != null && ReadyOf(hull) == 0;
            foreach (LoadoutCard card in Loadouts)
            {
                card.Opacity = blocked ? 0.45 : 1;
                if (blocked)
                    card.Selected = false;
            }
            FrontBlocked = blocked ? _sim.Supports.BlockedText(onFront) : "";
            FrontHeld = onFront != null && !blocked ? _sim.Supports.HeldText(onFront) : "";
            FillFrontButton(hull);
        }

        // How many can go: a field's ready aircraft of the type in its squadron (the one with the most ready), a carrier's launchable.
        // ((1.0.1 frontSupport) Less those a land front holds for its next sortie: FrontSupports.Free.)
        private int ReadyOf(Hull hull) =>
            _type == null ? 0 : hull != null ? _sim.Supports.Free(hull, _type) : _sim.Supports.Free(SquadronOf(), _type);

        private Squadron SquadronOf(bool rebase = false) =>
            HereSquadrons().Where(s => s.Airframes.Any(a => a.UnitIni == _type))
                .OrderBy(s => rebase && s.DetachedFromHullId != 0)
                .ThenByDescending(s => _sim.Supports.Free(s, _type)).ThenBy(s => s.DetachedFromHullId != 0).FirstOrDefault();

        private void BuildPick(Hull hull)
        {
            int ready = ReadyOf(hull);
            if (Shared)
            {
                string source = AirCommand.SourceKey(hull == null ? SquadronOf()?.Id ?? 0 : 0, hull?.Id ?? 0, _type);
                if (_sourceKey != source) { _sourceKey = source; DispatchButtons(); }
            }
            if (ready == 0)
                _count = 0;
            else if (_count < 1 || _count > ready)
            {
                int most = Math.Min(ready, ready >= 4 ? 4 : 2);
                int places = hull == null ? 0 : _sim.Deck.CycleLeft(hull);
                _count = places > 0 ? Math.Min(most, places) : most;
            }
            CountText = $"{_count}";
            // ((1.0.1 frontSupport) "of 8 free" past those on a front, the pick shown while any are.)
            bool onFront = OnFront(hull) != null;
            OfReady = onFront ? $"of {ready} free" : hull != null ? $"of {ready} launchable" : $"of {ready} ready";
            if (Shared && hull == null && _type != null && HereSquadrons().Count(s => s.Airframes.Any(a => a.UnitIni == _type)) > 1)
                OfReady += " · " + SquadronOf()?.Name;
            PickVisibility = _type != null && (!onFront || ready > 0) ? Visibility.Visible : Visibility.Collapsed;
            // ((Decks and fields) Aboard: greyed when none can launch, in port, or for her helicopters.)
            string deckRefused = hull != null && _type != null ? _sim.Rebases.Refused(hull, _type) :
                Shared && Group == null ? _sim.Rebases.Refused(SquadronOf(rebase: true)) : null;
            RebaseEnabled = ready > 0 && deckRefused == null;
            RebaseTip = deckRefused ?? (ready == 0 ? (hull != null ? "None can launch." : "Ready aircraft only.")
                : hull != null ? "Fly them unarmed to a field of ours or to another carrier with room."
                : "Fly them unarmed to another field of ours, stopping for fuel on the way, or to a carrier of ours with room.");
            if (_rebasing && !RebaseEnabled)
                CloseRebase(automatic: true);
            ActionsTip = hull != null
                ? $"READY: arm them on her deck and hold them armed. LAUNCH: take off as soon as they are armed. Her deck launches at most {CarrierAir.CycleOf(hull)} aircraft an hour, those arming holding their places; weapons come from her magazine.\nREBASE: fly them unarmed to a field of ours or to another carrier with room.\n{FrontHelp}"
                : $"READY: arm them and hold them armed. LAUNCH: take off now, or as soon as they are armed. REBASE: fly them unarmed to another field of ours, stopping for fuel on the way; they join its squadron of their type (or a carrier's wing, with room). ALERT: keep this many armed in this loadout at all times (a line below); with an air-to-air loadout it can launch at raids itself.\n{FrontHelp}";
        }

        // (The help line of each of the other lines.)
        private const string FrontHelp = "FRONT SUPPORT: put this squadron on a front under an air support order. It launches by itself each day, flies there, bombs, comes home and re-arms until the order ends or you recall it. RTB on one flight brings that flight home and leaves the squadron on the front.";

        private string _shownAlertOrder;

        private void BuildAlerts()
        {
            if (_field == null)
            {
                AlertsVisibility = Visibility.Collapsed;
                return;
            }
            List<AlertLine> lines = State.AlertLines.Where(l => l.BaseId == _field.id).ToList();
            Sync(Alerts, _alertRows, lines.Select(l => $"a{l.Id}").ToList(), key =>
            {
                int id = int.Parse(key.Substring(1));
                var row = new AlertRow { Id = id };
                row.KeepDownCommand = Command("Alert line: keep fewer", () => OnLine(id, "less", l => _sim.Alerts.SetCount(l, l.Count - 1)));
                row.KeepUpCommand = Command("Alert line: keep more", () => OnLine(id, "more", l => _sim.Alerts.SetCount(l, l.Count + 1)));
                row.SendDownCommand = Command("Alert line: send fewer", () => OnLine(id, "send-less", l => { if (Shared) AirCommand.StepRaid(l, -1); else l.SendPerRaid = Math.Max(1, l.SendPerRaid - 1); }));
                row.SendUpCommand = Command("Alert line: send more", () => OnLine(id, "send-more", l => { if (Shared) AirCommand.StepRaid(l, 1); else l.SendPerRaid = Math.Min(l.Count, l.SendPerRaid + 1); }));
                row.DeleteCommand = Command("Alert line: delete", () => OnLine(id, "remove", l => _sim.Alerts.Remove(l)));
                row.Auto.Add(new SwitchChoice("Auto intercept on", Command("Auto intercept on", () => OnLine(id, "on", l => l.AutoIntercept = true)),
                    "Launch the armed aircraft of this line at an enemy raid seen flying at this field or a base of ours within 150 nm of it, or closing on one of our task forces or convoys within 150 nm and within their reach."));
                row.Auto.Add(new SwitchChoice("off", Command("Auto intercept off", () => OnLine(id, "off", l => l.AutoIntercept = false)), "Launched only by you."));
                return row;
            });
            _shownAlerts.Clear();
            if (Shared) _shownAlertOrder = DecisionGuard.Expected(State, new Decision { Kind = "alert", Place = _field.id, Type = _type });
            foreach (AlertLine l in lines)
            {
                if (Shared) _shownAlerts[l.Id] = DecisionGuard.AlertTerms(l);
                AlertRow row = _alertRows[$"a{l.Id}"];
                bool aa = _sim.Alerts.AirToAir(l);
                row.Aircraft = AirOpsList.Count(_sim.Catalog, l.Count, l.UnitIni);
                row.Loadout = l.LoadoutName;
                row.Profile ??= _pictures.Profile(l.UnitIni);
                row.Placeholder = "AIR";
                row.State = AirOpsList.AlertLine(_sim.Alerts.Armed(l), _sim.Alerts.Held(l));
                row.Keep = $"{l.Count}";
                row.Send = $"{(Shared ? AirCommand.RaidSize(l) : l.SendPerRaid)}";
                row.AutoVisibility = aa ? Visibility.Visible : Visibility.Collapsed;
                row.SendVisibility = aa && l.AutoIntercept ? Visibility.Visible : Visibility.Collapsed;
                row.Auto[0].On = l.AutoIntercept;
                row.Auto[1].On = !l.AutoIntercept;
            }
            AlertsVisibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AlertsCount = AirOpsList.Counted(lines.Count, "line", "lines");
        }

        private void OnLine(int id, string action, Action<AlertLine> act)
        {
            AlertLine line = State.AlertLines.FirstOrDefault(l => l.Id == id);
            if (Shared && (line == null || !_shownAlerts.TryGetValue(id, out var terms) ||
                terms != DecisionGuard.AlertTerms(line)))
            {
                Again();
                Message = DecisionGuard.Conflict;
                return;
            }
            if (_sim.GuestView)
            {
                SendChange(new Decision { Kind = "alert-line", Id = id, Text = action }, "Alert line updated.");
                return;
            }
            if (line == null)
                return;
            act(line);
            Again();
        }

        private readonly Dictionary<int, string> _shownReliefs = new();

        private bool ReliefCurrent(int id)
        {
            if (!Shared) return true;
            var station = State.ReliefStations.FirstOrDefault(s => s.Id == id);
            if (station != null && _shownReliefs.TryGetValue(id, out var terms) &&
                terms == DecisionGuard.ReliefTerms(station)) return true;
            Again();
            Message = DecisionGuard.Conflict;
            return false;
        }

        private void BuildReliefs(Hull hull)
        {
            List<ReliefStation> stations = State.ReliefStations.Where(s => hull != null ? s.CarrierHullId == hull.Id : s.BaseId == _field.id).ToList();
            _shownReliefs.Clear();
            Sync(Reliefs, _reliefRows, stations.Select(s => $"r{s.Id}").ToList(), key =>
            {
                int id = int.Parse(key.Substring(1));
                return new ReliefRow
                {
                    Id = id,
                    StopCommand = Command("Stop relief", () =>
                    {
                        if (!ReliefCurrent(id)) return;
                        if (_sim.GuestView) { SendChange(new Decision { Kind = "stop-relief", Id = id }, "Relief stopped."); return; }
                        if (State.ReliefStations.FirstOrDefault(s => s.Id == id) is ReliefStation station)
                            _sim.Reliefs.Stop(station);
                        Again();
                    }),
                };
            });
            foreach (ReliefStation s in stations)
            {
                if (Shared) _shownReliefs[s.Id] = DecisionGuard.ReliefTerms(s);
                ReliefRow row = _reliefRows[$"r{s.Id}"];
                row.Aircraft = AirOpsList.Count(_sim.Catalog, s.Count, s.UnitIni);
                row.Loadout = s.LoadoutName;
                row.Profile ??= _pictures.Profile(s.UnitIni);
                row.Placeholder = "AIR";
                row.Info = _sim.Reliefs.Describe(s);
            }
            ReliefsVisibility = stations.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ReliefsCount = AirOpsList.Counted(stations.Count, "station", "stations");
        }

        private void BuildFlightLine(Hull hull)
        {
            _shownFlights.Clear();
            _shownJobs.Clear();
            DateTime now = State.Now;
            var lines = new List<(string Key, string Tag, string Unit, string Aircraft, string Info, PendingFlight Pending, Flight Flight)>();
            List<PendingFlight> pendings;
            List<Flight> flights;
            if (hull != null)
            {
                pendings = _sim.Deck.Arming(hull);
                flights = _sim.Deck.FlightsAloft(hull);
                // ((Decks and fields) With those that left her deck for a field or another deck (Flight.LeftHullId: REBASING on a
                // rebase), until they land.)
                foreach (Flight f in State.Flights)
                    if (f.LeftHullId == hull.Id)
                        flights.Add(f);
            }
            else
            {
                List<Squadron> squadrons = HereSquadrons();
                var ids = new HashSet<int>(squadrons.Select(s => s.Id));
                pendings = State.PendingFlights.Where(p => ids.Contains(p.SquadronId)).OrderBy(p => p.ReadyAt).ToList();
                // ((Sim/Rebases) With those of other fields on a stop-over here.)
                flights = State.Flights.Where(f => ids.Contains(f.SquadronId) || f.Rebase?.AtStopId == _field.id).ToList();
            }
            // ((1.0.4) One given its mission on the ground names it: "... · Strike Shanghai-Dachang AB when armed, ready in 31 min" (MissionNames.Of on
            // its stand-in, whose mission is the order).)
            foreach (PendingFlight p in pendings)
                lines.Add(($"p{p.Id}", p.Rebase != null ? AirOpsList.Preparing : p.ReadyAt <= now ? AirOpsList.Armed : AirOpsList.Arming, p.UnitIni, AirOpsList.Count(_sim.Catalog, p.Airframes.Count, p.UnitIni),
                           p.Rebase != null ? AirOpsList.RebaseLine(p.Callsign, _sim.Rebases.ToName(p.Rebase), p.ReadyAt, now, _sim.Air.LaunchRefused(p))
                               : AirOpsList.PendingLine(p, now, hull == null || Shared ? _sim.Air.LaunchRefused(p) : null, p.Order != null ? MissionNames.Of(_sim, _sim.Missions.StandIn(p)) : null), p, null));
            if (hull != null)
            {
                foreach (var cooling in hull.Recovering.Where(r => r.Until > now).GroupBy(r => r.Type).OrderBy(g => g.Key, StringComparer.Ordinal))
                    lines.Add(($"c{cooling.Key}", AirOpsList.Cooling, cooling.Key, AirOpsList.Count(_sim.Catalog, cooling.Sum(r => r.Count), cooling.Key),
                               "back aboard · launchable " + AirOpsList.BackLine(cooling.Min(r => r.Until), cooling.Max(r => r.Until), now).Replace("ready ", ""), null, null));
            }
            else
            {
                foreach (Squadron s in HereSquadrons())
                    foreach (var group in s.Airframes.Where(a => a.Status == AirframeStatus.Maintenance).GroupBy(a => a.UnitIni).OrderBy(g => g.Key, StringComparer.Ordinal))
                        lines.Add(($"m{s.Id}:{group.Key}", AirOpsList.Maintenance, group.Key, AirOpsList.Count(_sim.Catalog, group.Count(), group.Key),
                                   AirOpsList.BackLine(group.Min(a => a.Until), group.Max(a => a.Until), now), null, null));
            }
            foreach (Flight f in flights)
            {
                string mission = f.Returning ? "returning" : MissionNames.Of(_sim, f) ?? (f.Route.Count > 0 ? "en route" : "on station");
                string tanker = Tankers.IsTanker(State.Definition, f.UnitIni) ? Tankers.Describe(f.TankerFuelT, Tankers.Capacity(State.Definition, f.UnitIni)) : null;
                bool stopped = f.Rebase?.AtStopId != null;
                lines.Add(($"f{f.Id}", stopped ? AirOpsList.StopOver : f.Rebase != null ? AirOpsList.Rebasing : AirOpsList.Airborne, f.UnitIni, $"{f.Name} · {AirOpsList.Count(_sim.Catalog, f.Airframes.Count, f.UnitIni)}",
                           stopped ? _sim.Rebases.Line(f) : AirOpsList.AirborneLine(f.Rebase != null ? _sim.Rebases.Line(f) : mission, f, tanker), null, f));
            }
            Sync(FlightLine, _flightRows, lines.Select(l => l.Key).ToList(), key =>
            {
                var row = new FlightRow { Key = key, Placeholder = "AIR" };
                if (key[0] == 'p')
                {
                    int id = int.Parse(key.Substring(1));
                    row.PendingId = id;
                    row.LaunchCommand = Command("Launch", () => LaunchPending(id));
                    row.CancelCommand = Command("Cancel", () => CancelPending(id));
                    row.MissionCommand = Command("Mission", () => OrderPending(id));
                }
                else if (key[0] == 'f')
                {
                    int id = int.Parse(key.Substring(1));
                    row.FlightId = id;
                    row.ShowCommand = Command("Show", () =>
                    {
                        if (State.Flights.FirstOrDefault(f => f.Id == id) is Flight flight)
                            _show?.Invoke(flight);
                    });
                }
                return row;
            });
            foreach (var l in lines)
            {
                FlightRow row = _flightRows[l.Key];
                row.Tag = l.Tag;
                row.Aircraft = l.Aircraft;
                row.Info = l.Info;
                row.Profile ??= _pictures.Profile(l.Unit);
                if (l.Pending is PendingFlight p)
                {
                    if (_sim.GuestView && _sim.RemoteSeat?.Frame?.Air?.Versions?.TryGetValue(p.Id, out var version) == true)
                        _shownFlights[p.Id] = version.Revision;
                    if (SharedRecovery.OwnsCampaign(_sim) || _sim.GuestView &&
                        AirOpsList.StopOf(p, hull != null) != AirOpsList.PendingStop.Cancel)
                        _shownJobs[p.Id] = (p, FlightOrders.Terms(State, p));
                    // (A relief is launched by its station; an alert line's aircraft stood down by deleting the line: no Cancel for either. ((Rework G10) Nor for a sortie on a front: Recall on its line stands it down, told.))
                    // ((1.0.1 relief) The button shown on those too, as what stops them: Stop, Recall, Delete (AirOpsList.StopOf, CancelPending).)
                    bool sending = _sim.GuestView && _sim.RemoteSeat?.Pending.Blocked("pending-flight/" + p.Id) == true;
                    string refused = sending ? "Waiting for the host." : hull == null || Shared ? _sim.Air.LaunchRefused(p) : null;
                    row.CancelEnabled = !sending;
                    // ((1.0.4) One with an order goes by itself: no Launch.)
                    bool canOrder = !_sim.GuestView || _sim.RemoteSeat?.Frame?.Air?.Pending.ContainsKey(p.Id) == true;
                    row.LaunchVisibility = canOrder && p.Rebase == null && !p.LaunchWhenReady && p.StationId == 0 && p.Order == null ? Visibility.Visible : Visibility.Collapsed;
                    row.MissionVisibility = canOrder && p.Rebase == null && _sim.Missions.GroundRefused(p) == null ? Visibility.Visible : Visibility.Collapsed;
                    row.LaunchEnabled = refused == null;
                    row.LaunchTip = refused ?? "Take off now, or as soon as they are armed.";
                    (row.CancelLabel, row.CancelTip) = AirOpsList.StopButton(AirOpsList.StopOf(p, hull != null));
                    if (sending) row.CancelTip = "Waiting for the host to confirm the flight order.";
                    row.CancelVisibility = canOrder || AirOpsList.StopOf(p, hull != null) != AirOpsList.PendingStop.Cancel
                        ? Visibility.Visible : Visibility.Collapsed;
                }
                row.ShowVisibility = l.Flight != null && _show != null ? Visibility.Visible : Visibility.Collapsed;
            }
            NoFlightsVisibility = lines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            FlightNote = hull != null ? $"Deck cycle: {_sim.Deck.CycleUsed(hull)} of {CarrierAir.CycleOf(hull)} used"
                : $"{flights.Count} airborne · {pendings.Count} arming";
        }

        // --- Choices and orders --------------------------------------------------------------------------

        // Everything shown again now (a choice or an order changed it).
        private void Again()
        {
            _built = false;
            Refresh();
        }

        // (Preselected: the base window's row for a type: ignored when it isn't here.)
        private void PickType(string key)
        {
            if (!_typeRows.TryGetValue(key, out AirTypeRow row) || !row.Flies || key == _type)
                return;
            if (_rebasing)
                CloseRebase();
            if (_fronting)
                CloseFronts();
            _type = key;
            _loadout = null;
            _count = 0;
            Message = "";
            Again();
        }

        private void PickLoadout(string name)
        {
            Hull hull = Group != null ? Hull() : null;
            // A partial reservation leaves the unassigned aircraft available.
            if (OnFront(hull) != null && ReadyOf(hull) == 0)
                return;
            _loadout = name;
            foreach (LoadoutCard card in Loadouts)
                card.Selected = card.Name == name;
            FillFrontButton(hull);
        }

        private void PickCarrier(int id)
        {
            if (id == _hullId)
                return;
            if (_rebasing)
                CloseRebase();
            if (_fronting)
                CloseFronts();
            _hullId = id;
            _type = null;
            _loadout = null;
            _count = 0;
            Message = "";
            Again();
        }

        private void SetCount(int n)
        {
            Hull hull = Group != null ? Hull() : null;
            int ready = ReadyOf(hull);
            if (ready == 0)
                return;
            int most = hull != null && _sim.Deck.CycleLeft(hull) > 0 ? Math.Min(ready, _sim.Deck.CycleLeft(hull)) : ready;
            _count = Math.Max(1, Math.Min(n == int.MaxValue ? most : ready, n));
            CountText = $"{_count}";
            if (Shared && (_rebasing || _fronting)) _flightDraft++;
            if (_rebasing)
                RoomForCount();
            Again();
        }

        private void Prepare(bool launch)
        {
            Hull hull = Group != null ? Hull() : null;
            if (Shared)
            {
                if (Group != null && !Group.AtSea) { Message = "This carrier is in port. Sail before preparing aircraft."; return; }
                var source = Group == null ? SquadronOf() : null;
                string error = _sourceKey != AirCommand.SourceKey(source?.Id ?? 0, hull?.Id ?? 0, _type)
                    ? DecisionGuard.Conflict : AirCommand.CheckDispatch(_sim, source, hull, _type, _count, _callsign);
                if (launch && error == null) error = AirCommand.LaunchRefusal(_sim, hull, source?.BaseId);
                if (error != null) { Again(); Message = error; return; }
            }
            if (_type == null || _loadout == null || _count < 1)
            {
                Message = hull != null && _sim.Deck.LaunchRefused(hull) is string why ? why : "Nothing ready to assign.";
                return;
            }
            if (hull != null)
            {
                if (_sim.GuestView)
                {
                    SendFlight(launch, 0, hull.Id);
                    return;
                }
                PendingFlight armed = _sim.Deck.Prepare(hull, _type, _loadout, _count, _callsign ?? "Flight", launchWhenReady: false, out string refusedDeck);
                if (armed == null)
                {
                    Message = refusedDeck;
                    return;
                }
                if (launch)
                    _sim.Deck.Launch(armed);
                Message = "";
                Again();
                return;
            }
            Squadron squadron = SquadronOf();
            if (squadron == null)
            {
                Message = "Nothing ready to assign.";
                return;
            }
            if (LessonRefused(squadron.Id, launch ? null : Tutorial.LessonGates.Ready) is string locked)
            {
                Message = locked;
                return;
            }
            // (0.24.1, B1) Nothing armed for a launch that can't happen while the runway is out.
            if (launch && BaseStrikes.RunwayOutText(State, squadron.BaseId) is string runwayOut)
            {
                Message = runwayOut;
                return;
            }
            if (_sim.GuestView)
            {
                SendFlight(launch, squadron.Id, 0);
                return;
            }
            PendingFlight pending = _sim.Air.Prepare(squadron, _type, _loadout, _count, _callsign ?? "Flight", launchWhenReady: false, out string refused);
            if (pending == null)
            {
                Message = refused;
                return;
            }
            Message = launch ? _sim.Air.Launch(pending) ?? "" : "";
            Again();
        }

        // (0.24) ALERT: a line keeping the chosen number of the chosen type armed in the chosen loadout (Sim/AlertLines).
        private void AddAlert()
        {
            if (_field == null) return;
            if (Shared)
            {
                var order = new Decision { Kind = "alert", Place = _field.id, Type = _type, Text = _loadout, Count = _count };
                if (DecisionGuard.Expected(State, order) != _shownAlertOrder)
                {
                    Again();
                    Message = DecisionGuard.Conflict;
                    return;
                }
                if (_sim.GuestView)
                {
                    SendChange(order, "Alert line added.");
                    return;
                }
            }
            if (_type == null || _loadout == null || _count < 1)
            {
                Message = "Nothing ready to assign.";
                return;
            }
            if (SquadronOf() is Squadron squadron && LessonRefused(squadron.Id, Tutorial.LessonGates.Alert) is string locked)
            {
                Message = locked;
                return;
            }
            _sim.Alerts.Add(_field.id, _type, _loadout, _count, out string refused);
            Message = refused ?? "";
            Again();
        }

        // ((Tutorial lessons, the lock in the UI: AIR OPS launches only for the field and type the lessons have opened) A field's
        // squadron: its "launch:<id>" opened (lesson 5: VP-11 at Sinop), else the lessons' line for the window's message. Asked by LAUNCH and a
        // flight line's own Launch; ((lessons 7 to 10) READY, ALERT, REBASE and FRONT SUPPORT each by its own key (`key`, the
        // LessonGates maker), so lesson 9's LAUNCH for VMFA-314 opens none of them; lesson 5 opens READY with LAUNCH). Null: open, or a carrier's
        // deck (her AIR OPS opens with her group's orders, CampaignUI.ShowDeckOps).
        private string LessonRefused(int squadronId, Func<int, string> key = null) =>
            Group != null ? null : Lessons.Refused(State, (key ?? Tutorial.LessonGates.Launch)(squadronId));

        private void SendPending(string action, int id)
        {
            Message = "Waiting for host.";
            int feedback = _feedback;
            var job = State.PendingFlights.FirstOrDefault(p => p.Id == id);
            string confirmed = action == "air-cancel" ? "Preparation cancelled." : "Launch order confirmed.";
            string error = _sim.Forward(action, index: id, completed: result =>
            {
                Again();
                if (_feedback == feedback) Message = result ?? $"{job?.Callsign} · {confirmed}";
            });
            if (error != null) Message = error;
            else Again();
        }

        private void LaunchPending(int id)
        {
            if (!CurrentFlight(id)) return;
            if (!(State.PendingFlights.FirstOrDefault(p => p.Id == id) is PendingFlight pending))
                return;
            if (Shared && _sim.Air.LaunchRefused(pending) is string blocked)
            {
                Message = blocked;
                return;
            }
            if (_sim.GuestView) { SendPending("air-release", id); return; }
            if (LessonRefused(pending.SquadronId) is string locked)
            {
                Message = locked;
                return;
            }
            if (Group != null)
                _sim.Deck.Launch(pending);
            else if (_sim.Air.Launch(pending) == null)
                pending.AlertLineId = 0;
            Again();
        }

        // ((1.0.4: the usual MISSION panel opens for that flight) Set by CampaignUI: the MISSION panel opened on a
        // flight still on the ground (its stand-in, Missions.StandIn). Null in a test: nothing opens.)
        internal Action<Mover> OpenMission;

        private void OrderPending(int id)
        {
            if (!CurrentFlight(id)) return;
            if (!(State.PendingFlights.FirstOrDefault(p => p.Id == id) is PendingFlight pending))
                return;
            if (_sim.Missions.GroundRefused(pending) is string refused)
            {
                Message = refused;
                return;
            }
            OpenMission?.Invoke(_sim.Missions.StandIn(pending));
        }

        private void CancelPending(int id)
        {
            if (!(State.PendingFlights.FirstOrDefault(p => p.Id == id) is PendingFlight pending))
                return;
            if (!CurrentFlight(id)) return;
            var stop = AirOpsList.StopOf(pending, Group != null);
            if (stop == AirOpsList.PendingStop.StopRelief && !ReliefCurrent(pending.StationId)) return;
            if (Shared && stop == AirOpsList.PendingStop.DeleteLine)
            {
                OnLine(pending.AlertLineId, "remove", line => _sim.Alerts.Remove(line));
                return;
            }
            if (_sim.GuestView && stop != AirOpsList.PendingStop.Cancel)
            {
                bool recall = stop == AirOpsList.PendingStop.Recall;
                SendChange(new Decision { Kind = recall ? "recall-support" : "stop-relief",
                    Id = recall ? pending.FrontSupportId : pending.StationId }, recall ? "Front support recalled." : "Relief stopped.");
                return;
            }
            if (_sim.GuestView) { SendPending("air-cancel", id); return; }
            // ((1.0.1 relief) What stops a relief's, a front support's or a field's alert line's arming for good, as its own row's button.
            // (Its station, support or line not found (a stale id): a plain Cancel, never a button doing nothing.)
            bool stopped = false;
            switch (AirOpsList.StopOf(pending, Group != null))
            {
                case AirOpsList.PendingStop.StopRelief:
                    if (State.ReliefStations.FirstOrDefault(s => s.Id == pending.StationId) is ReliefStation station)
                    {
                        _sim.Reliefs.Stop(station);
                        stopped = true;
                    }
                    break;
                case AirOpsList.PendingStop.Recall:
                    if (_sim.Supports.ById(pending.FrontSupportId) is FrontSupport support)
                    {
                        _sim.Supports.Recall(support);
                        stopped = true;
                    }
                    break;
                case AirOpsList.PendingStop.DeleteLine:
                    if (State.AlertLines.FirstOrDefault(l => l.Id == pending.AlertLineId) is AlertLine line)
                    {
                        _sim.Alerts.Remove(line);
                        stopped = true;
                    }
                    break;
            }
            if (!stopped)
            {
                if (Group != null)
                    _sim.Deck.Cancel(pending);
                else
                    _sim.Air.Cancel(pending);
            }
            Again();
        }
    }
}
