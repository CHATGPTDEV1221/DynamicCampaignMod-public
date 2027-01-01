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
    // ((Rework Q1.2) The game's pictures and unit names the Fleet panel shows, from the game (FleetPictures: UnitCatalog, UnitImages); a test
    // gives its own, so the real view model runs over a real campaign outside the game (tests/UI.Tests).)
    internal interface IFleetPictures
    {
        // The unit file's Type= and class: ("CG", "Guided Missile Cruiser", "Ticonderoga"); ("", "", ini) when the game has no such unit.
        (string Abbreviation, string Type, string Class) TypeOf(string unitIni);
        // Its profile picture (ui/profiles/<ini>.png, looked up once a class), or null.
        ImageSource Profile(string unitIni);
        // A nation's flag, or null.
        ImageSource Flag(string nation);
        // ((Q1.2, the Q rules: "the unit reference button wherever a class is named") Whether the game's unit reference has the
        // unit, and opening it there (told when it can't).
        bool HasReference(string unitIni);
        void OpenReference(string unitIni);
    }

    // ((Rework Q1.2) A unit row's picture: the game's profile 96 x 38, else the Shipyard's placeholder (its type's letters, faded); its flag.)
    // ((Rework Q1.4) Told when set again: a kept row's unit may get its picture later, an older save's honours record its unit file.)
    public abstract class FleetPictureRow : Observable
    {
        private ImageSource _profile, _flag;
        private string _placeholder;
        private ICommand _reference;
        public ImageSource Profile
        {
            get => _profile;
            internal set
            {
                if (!Set(ref _profile, value))
                    return;
                OnChanged(nameof(ProfileVisibility));
                OnChanged(nameof(PlaceholderVisibility));
            }
        }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public string Placeholder { get => _placeholder; internal set => Set(ref _placeholder, value); }
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource Flag
        {
            get => _flag;
            internal set
            {
                if (Set(ref _flag, value))
                    OnChanged(nameof(FlagVisibility));
            }
        }
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Name { get; internal set; }
        // The game's unit reference for its class (the "Ref" button after the class), hidden when the reference has no entry for it.
        public ICommand ReferenceCommand
        {
            get => _reference;
            internal set
            {
                if (Set(ref _reference, value))
                    OnChanged(nameof(ReferenceVisibility));
            }
        }
        public Visibility ReferenceVisibility => ReferenceCommand != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q1.2, view 8) A figure with its 60 x 4 bar: "fuel 72 %", amber under 30 % (FleetList.ShortPercent); "nuclear", "unarmed" without
    // a bar. Its text made again only when its whole percent changes.)
    public sealed class FleetGauge : Observable
    {
        // The bar's width at 100 %.
        public const double BarWidth = 60;

        private readonly string _what;
        private string _text = "";
        private double _width;
        private bool _short, _bar;
        private int _percent = -1;

        internal FleetGauge(string what) => _what = what;

        public string Text { get => _text; private set => Set(ref _text, value); }
        public double Width { get => _width; private set => Set(ref _width, value); }
        public bool Short { get => _short; private set => Set(ref _short, value); }
        public Visibility BarVisibility => _bar ? Visibility.Visible : Visibility.Collapsed;
        internal int Percent => _percent;

        // A share 0-1 (its percent as FleetList.Percent), or none (`instead`: "nuclear", "unarmed"; no bar).
        internal void Fill(double level, string instead = null)
        {
            int percent = instead != null ? -2 : FleetList.Percent(level);
            if (percent == _percent)
                return;
            _percent = percent;
            bool bar = instead == null;
            Text = bar ? $"{_what} {percent} %" : instead;
            Width = bar ? BarWidth * percent / 100.0 : 0;
            Short = bar && percent < FleetList.ShortPercent;
            if (bar != _bar)
            {
                _bar = bar;
                OnChanged(nameof(BarVisibility));
            }
        }
    }

    // One ship of a task force's card, as the game's task force builder rows: the profile, the flag, the name and a damage pill in the game's
    // Damage colours; class · type and the crew's skill in the game's crew-skill colour; the wing or air group line; fuel and ammunition with
    // their bars. Kept while she is in the group, her figures read again in place.
    public sealed class FleetShipRow : FleetPictureRow
    {
        public string Type { get; internal set; }
        private string _damage = "", _damageLevel = "", _damageTip, _crew, _crewKey, _crewTip, _wing;
        // The pill's word ("Light", "Moderate", "Heavy") and the game's brush key's last part (the XAML's triggers: Brush.Damage.<DamageLevel>).
        public string Damage
        {
            get => _damage;
            internal set
            {
                if (Set(ref _damage, value ?? ""))
                    OnChanged(nameof(DamageVisibility));
            }
        }
        public string DamageLevel { get => _damageLevel; internal set => Set(ref _damageLevel, value ?? ""); }
        public string DamageTip { get => _damageTip; internal set => Set(ref _damageTip, value); }
        public Visibility DamageVisibility => _damage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // The crew's skill as the panels write it ("Veteran"), the game's key for its brush ("Veterans": Brush.CrewSkill.<CrewKey>), the
        // DETAILS screen's line in its tooltip (CrewSkills.Describe).
        public string Crew
        {
            get => _crew;
            internal set
            {
                if (Set(ref _crew, value))
                    OnChanged(nameof(CrewVisibility));
            }
        }
        public string CrewKey { get => _crewKey; internal set => Set(ref _crewKey, value); }
        public string CrewTip { get => _crewTip; internal set => Set(ref _crewTip, value); }
        public Visibility CrewVisibility => string.IsNullOrEmpty(_crew) ? Visibility.Collapsed : Visibility.Visible;
        // (0.22, N32) A carrier's "Wing 18/21 · magazine 40 %" (Sim/CarrierWings.Summary); ((Rework Q1.2) a helicopter ship's
        // air group as its class carries it into battle, "Air group: 1 SH-2F"), or empty.
        public string Wing
        {
            get => _wing;
            internal set
            {
                if (Set(ref _wing, value))
                    OnChanged(nameof(WingVisibility));
            }
        }
        public Visibility WingVisibility => string.IsNullOrEmpty(_wing) ? Visibility.Collapsed : Visibility.Visible;
        public FleetGauge Fuel { get; } = new FleetGauge("fuel");
        public FleetGauge Ammo { get; } = new FleetGauge("ammo");

        // (The ship it shows, her nation's crew baseline; what was last read: her ammunition's and her wing's cheap signatures, her battles.)
        internal Hull Ship;
        internal string Nation;
        internal bool Nuclear, Unarmed, Tracked;
        internal long WingSignature = long.MinValue;
        internal int Battles = -1;
        internal DynamicCampaignMod.Core.Sim.DamageLevel Level = (DynamicCampaignMod.Core.Sim.DamageLevel)(-1);
        internal int DamagePercent = -1;
        internal bool IsShort => FleetList.IsShort(Fuel.Percent, Nuclear, Ammo.Percent, Unarmed);
    }

    // One task force's card: its name (the player's own group "· you"), where it is · its speed · its mission on one line, Details and Show,
    // its ships. Kept while it is listed, its figures read again in place.
    public sealed class FleetGroupRow : Observable
    {
        private string _name, _line, _lineTip;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        // "East China Sea · to Sasebo 14:20Z · 16 kn · Patrol"; "Naha · in port, supplying, about 6 h more" (its tooltip the whole line).
        public string Line { get => _line; internal set => Set(ref _line, value); }
        public string LineTip { get => _lineTip; internal set => Set(ref _lineTip, value); }
        public ObservableCollection<FleetShipRow> Ships { get; } = new ObservableCollection<FleetShipRow>();
        public ICommand ShowCommand { get; internal set; }
        // "Show" (centre and select) at sea, "Open port" in port (its base screen: 0.22, one word for one thing).
        private string _showText, _showTip;
        public string ShowText { get => _showText; internal set => Set(ref _showText, value); }
        public string ShowTip { get => _showTip; internal set => Set(ref _showTip, value); }
        public ICommand DetailsCommand { get; internal set; }
        internal TaskForce Group;
        internal int Key;
        // (What its line was last made from: the cheap integers, the clock's minute, the whole.)
        internal long CheapSignature = long.MinValue, LineSignature = long.MinValue, Minute = long.MinValue;
    }

    // A squadron of an airfield's card: its aircraft's profile, its flag, its name, how many of what, what they are doing (in place: 0.22).
    public sealed class FleetSquadronRow : FleetPictureRow
    {
        private string _type, _status;
        public string Type { get => _type; internal set => Set(ref _type, value); }
        public string Status { get => _status; internal set => Set(ref _status, value); }
        internal Squadron Squadron;
        internal long Signature, CountsSignature = long.MinValue;
        // ((1.0.1 package 7, item 3) On Your command, a detachment of his under its squadron, landed at another
        // field: AWAY, one line "2 × F-1 · 2 ready · at Misawa AB, outside your command", Fly home (Rebases.FlyHome) and Show.
        public bool Away { get; internal set; }
        public Visibility AwayVisibility => Away ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HomeVisibility => Away ? Visibility.Collapsed : Visibility.Visible;
        private string _awayLine;
        public string AwayLine { get => _awayLine; internal set => Set(ref _awayLine, value); }
        internal string HomeTerms;
        public ICommand FlyHomeCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
    }

    // An airfield of the Aircraft tab: its squadrons; AIR OPS opens its flight deck, Show centres the map on it. (Its figures in place, its
    // squadrons synced when they or their aircraft change.)
    public sealed class FleetAirBaseRow : Observable
    {
        public string Name { get; internal set; }
        private string _summary;
        public string Summary { get => _summary; internal set => Set(ref _summary, value); }
        public ObservableCollection<FleetSquadronRow> Squadrons { get; } = new ObservableCollection<FleetSquadronRow>();
        public ICommand AirOpsCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        internal string BaseId;
        internal long CountsSignature = long.MinValue;
    }

    // A flight in the air: its aircraft's profile, its flag, its callsign, its aircraft and loadout, its mission and what it is doing, its fuel;
    // Show selects it on the map. Kept while the flight is up, its figures updated in place (its Show button isn't replaced under the mouse).
    public sealed class FleetFlightRow : FleetPictureRow
    {
        internal int FlightId;
        internal Flight Flight;
        // (0.25, audit F42) In place too: a flight loses aircraft in the air (a base's SAMs, an auto-resolved battle).
        private string _aircraft;
        public string Aircraft { get => _aircraft; internal set => Set(ref _aircraft, value); }
        public ICommand ShowCommand { get; internal set; }
        // Where it is from: " · from Kadena AB" (its squadron's field, or its carrier), set once.
        internal string From;

        private string _status;
        public string Status { get => _status; internal set => Set(ref _status, value); }
        public FleetGauge Fuel { get; } = new FleetGauge("fuel");
        // (What its lines were last made from.)
        internal int AircraftCount = -1;
        internal long CheapSignature = long.MinValue, StatusSignature = long.MinValue, Minute = long.MinValue;
    }

    // The Fleet panel (docked beside the strip: the one panel used beside the map), in two tabs:
    // - Ships: every task force of ours as a card (the player's own group first, then by name; the filter All / At sea / In port / Short of fuel
    //   or ammo), its ships as the game's task force builder rows; Show selects a task force at sea on the map or opens the base screen of its
    //   port, Details its DETAILS screen;
    // - Aircraft: the flights in the air (Show selects one), then every airfield of ours with aircraft, its squadrons and what their aircraft
    //   are doing (ready, arming, in maintenance, airborne); AIR OPS opens its flight deck.
    // ((Rework Q1.2, the Q rules' perf) Each tick: a signature of plain integers says whether the cards changed (the groups, their ships, where
    // they are, the filter, the order); only then the cards are synced in place (RowSync); else only their figures are read again, each text
    // made anew only when what it shows changed. No LINQ in a tick.)
    public sealed class FleetViewModel : ViewModel, IStripPanel
    {
        // ((Rework Q1.0) The docked panel's header (Kit/PanelHeader.cs, Panels/FleetPanel.xaml) with the Ships and Aircraft tabs; its context
        // line the fleet's size, FleetList.Context.)
        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Fleet", StripGlyphs.Ship, "", Tabs));

        private readonly CampaignSim _sim;
        private readonly string _sideId;
        private readonly IFleetPictures _pictures;
        private readonly Action<TaskForce> _show, _details;
        private readonly Action<Mover> _showFlight;
        private readonly Action<BaseDefinition> _showBase, _airOps;

        internal FleetViewModel(CampaignSim sim, IFleetPictures pictures, Action<TaskForce> show, Action<TaskForce> details, Action<Mover> showFlight,
                                Action<BaseDefinition> showBase, Action<BaseDefinition> airOps)
        {
            _sim = sim;
            _sideId = sim.State.PlayerSideId;
            _pictures = pictures;
            _show = show;
            _details = details;
            _showFlight = showFlight;
            _showBase = showBase;
            _airOps = airOps;
            // ((1.0.1 package 7, item 3) In Career a first tab, Your command, the one it opens on; hidden in
            // Theatre Commander, where it opens on Ships.)
            Tabs = new TabStrip(("Your command", "Everything that takes your orders: your task forces and their ships, your squadrons with their detachments wherever they landed, your flights in the air"),
                                ("Ships", "Task forces and their ships; the count: every ship of ours in them"),
                                ("Aircraft", "Flights in the air, and squadrons by airfield; the count: the aircraft of our airfields' squadrons, those airborne from them included (carriers' wings are on the Ships tab)"));
            _ledger = Career.On(sim.State);
            if (!_ledger)
            {
                LedgerTab.Hidden = true;
                Tabs.Choose(ShipsTab);
            }
            // The tab chosen is filled at once (only the visible one is refreshed each tick).
            // ((1.0.1 package 7, item 3) And Fly home's last answer cleared.)
            Tabs.Chosen = () =>
            {
                LedgerMessage = "";
                Refresh();
            };
            Filters = new List<SwitchChoice>
            {
                Choice("All", FleetFilter.All, "Every task force"),
                Choice("At sea", FleetFilter.AtSea, "The task forces at sea"),
                Choice("In port", FleetFilter.InPort, "The task forces in port"),
                Choice("Short of fuel or ammo", FleetFilter.Short, $"The task forces with a ship under {FleetList.ShortPercent} % of fuel or ammunition"),
            };
            SortCommand = Command("Sort the fleet", () =>
            {
                _ascending = !_ascending;
                OnChanged(nameof(SortTag));
                Refresh();
            });
        }

        public TabStrip Tabs { get; }
        public PanelTab LedgerTab => Tabs[0];
        public PanelTab ShipsTab => Tabs[1];
        public PanelTab AircraftTab => Tabs[2];

        // --- Your command (1.0.1 package 7, item 3) --------------------------------------------------------------------------------------

        // (Career only.) His task forces (the Ships tab's cards), his squadrons by airfield with each detachment of theirs under its squadron
        // wherever it landed (AWAY, Fly home), his flights in the air (the Aircraft tab's rows); the header line his post and the totals.
        private readonly bool _ledger;
        public ObservableCollection<FleetGroupRow> LedgerGroups { get; } = new ObservableCollection<FleetGroupRow>();
        public ObservableCollection<FleetAirBaseRow> LedgerFields { get; } = new ObservableCollection<FleetAirBaseRow>();
        public ObservableCollection<FleetFlightRow> LedgerFlights { get; } = new ObservableCollection<FleetFlightRow>();
        private string _ledgerGroupsHead = "", _ledgerSquadronsHead = "", _ledgerAircraft = "", _ledgerFlightsHead = "", _ledgerContext = "", _fleetContext = "";
        public string LedgerGroupsHead { get => _ledgerGroupsHead; private set => Set(ref _ledgerGroupsHead, value); }
        public string LedgerSquadronsHead { get => _ledgerSquadronsHead; private set => Set(ref _ledgerSquadronsHead, value); }
        public string LedgerAircraft { get => _ledgerAircraft; private set => Set(ref _ledgerAircraft, value); }
        public string LedgerFlightsHead { get => _ledgerFlightsHead; private set => Set(ref _ledgerFlightsHead, value); }
        public Visibility LedgerGroupsVisibility => LedgerGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LedgerFieldsVisibility => LedgerFields.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LedgerFlightsVisibility => LedgerFlights.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // (Fly home refused: why, under the squadrons.)
        private string _ledgerMessage = "";
        public string LedgerMessage { get => _ledgerMessage; private set { if (Set(ref _ledgerMessage, value ?? "")) OnChanged(nameof(LedgerMessageVisibility)); } }
        public Visibility LedgerMessageVisibility => _ledgerMessage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // --- Ships ---------------------------------------------------------------------------------------------------------------------

        // The filter's segmented switch (Kit/StripStyles.xaml's SegmentItem) and the sort by name (SortHead: Tag "up" or "down").
        public List<SwitchChoice> Filters { get; }
        public ICommand SortCommand { get; }
        public string SortTag => _ascending ? "up" : "down";
        private FleetFilter _filter = FleetFilter.All;
        private bool _ascending = true;

        public ObservableCollection<FleetGroupRow> Groups { get; } = new ObservableCollection<FleetGroupRow>();
        private string _empty = "";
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

        private SwitchChoice Choice(string name, FleetFilter filter, string tip)
        {
            SwitchChoice choice = null;
            choice = new SwitchChoice(name, Command($"Fleet filter {name}", () =>
            {
                _filter = filter;
                foreach (SwitchChoice other in Filters)
                    other.On = ReferenceEquals(other, choice);
                Refresh();
            }), tip, on: filter == FleetFilter.All);
            return choice;
        }

        // --- Aircraft ------------------------------------------------------------------------------------------------------------------

        // "34 aircraft in 6 squadrons at 4 airfields: 20 ready, 2 armed, 4 arming, 2 in maintenance; 6 airborne in 3 flights"
        private string _airSummary;
        public string AirSummary { get => _airSummary; private set => Set(ref _airSummary, value); }
        public ObservableCollection<FleetFlightRow> Flights { get; } = new ObservableCollection<FleetFlightRow>();
        public ObservableCollection<FleetAirBaseRow> AirBases { get; } = new ObservableCollection<FleetAirBaseRow>();
        public Visibility FlightsVisibility => Flights.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility AirBasesVisibility => AirBases.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // --- The tick ------------------------------------------------------------------------------------------------------------------

        // (What the last tick saw: the cards' signature, the counts in the header and on the tabs.)
        private long _shipsSignature = long.MinValue, _flightsSignature = long.MinValue, _fieldsSignature = long.MinValue;
        private int _groupCount = -1, _shipCount = -1, _aircraftCount = -1;
        private long _shortRevision;
        private int _airRevision;
        // (Reused lists: filled only when the signature changed.)
        private readonly List<TaskForce> _listed = new List<TaskForce>();
        private readonly List<Flight> _flights = new List<Flight>();
        private readonly List<string> _fields = new List<string>();
        private readonly Dictionary<string, List<Squadron>> _squadronsAt = new Dictionary<string, List<Squadron>>();
        // (A sector's name by its id, looked up once.)
        private readonly Dictionary<string, string> _sectorNames = new Dictionary<string, string>();
        private Comparison<TaskForce> _order;
        private int _orderOwn;
        private bool _orderAscending;

        // The tab shown: figures change continuously at sea and in the air. The header's line and the tabs' counts every tick (cheap sums).
        public override void Refresh()
        {
            Counts();
            if (_ledger && LedgerTab.Chosen)
                RefreshLedger();
            else if (ShipsTab.Chosen)
                RefreshShips();
            else
                RefreshAircraft();
            // ((Item 3) The header's line: on Your command his post and its totals, else the fleet's.)
            Header.Context = _ledger && LedgerTab.Chosen ? _ledgerContext : _fleetContext;
        }

        // The header's "15 task forces · 61 ships" and the tabs' counts, their texts made only when the figures change.
        private void Counts()
        {
            int groups = 0, ships = 0, aircraft = 0;
            foreach (TaskForce taskForce in _sim.State.TaskForces)
                if (Ours(taskForce))
                {
                    groups++;
                    ships += taskForce.Ships.Count;
                }
            foreach (Squadron squadron in _sim.State.Squadrons)
                if (OursAtAField(squadron))
                    aircraft += squadron.Airframes.Count;
            if (groups != _groupCount || ships != _shipCount)
            {
                _groupCount = groups;
                _shipCount = ships;
                _fleetContext = FleetList.Context(groups, ships);
                ShipsTab.Count = ships.ToString();
            }
            if (aircraft != _aircraftCount)
            {
                _aircraftCount = aircraft;
                AircraftTab.Count = aircraft.ToString();
            }
        }

        private bool Ours(TaskForce taskForce) => taskForce.SideId == _sideId && taskForce.Convoy == null;

        // ((Q1.2) A squadron of ours with aircraft at a field the campaign knows: the Aircraft tab's count and its cards alike.)
        private bool OursAtAField(Squadron squadron) => squadron.SideId == _sideId && squadron.AirliftOf == null && squadron.Airframes.Count > 0 && KnownBase(squadron.BaseId);

        // (A base id the campaign defines, looked up once an id: CampaignDefinition.Base is a list search.)
        private readonly Dictionary<string, bool> _knownBases = new Dictionary<string, bool>();

        private bool KnownBase(string id)
        {
            if (id == null)
                return false;
            if (!_knownBases.TryGetValue(id, out bool known))
                _knownBases[id] = known = _sim.State.Base(id) != null;
            return known;
        }

        private void RefreshShips()
        {
            CampaignState state = _sim.State;
            int own = _sim.FlagshipId;
            if (_sim.GuestView && _filter == FleetFilter.Short && _sim.RemoteSeat?.Frame?.Revision is long revision &&
                revision != _shortRevision)
            {
                _short.Clear();
                _shortRevision = revision;
            }
            // The cards' signature: the groups listed under the filter, in port or at sea, their names and ships, the order.
            long signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(17, (int)_filter), _ascending ? 1 : 0), own);
            foreach (TaskForce taskForce in state.TaskForces)
            {
                if (!Ours(taskForce) || !FleetList.Shows(_filter, taskForce.AtSea, _filter == FleetFilter.Short && ShortOf(taskForce)))
                    continue;
                signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, taskForce.Id), taskForce.AtSea ? 1 : 2), taskForce.Name?.GetHashCode() ?? 0);
                foreach (Hull ship in taskForce.Ships)
                    signature = FleetList.Mix(signature, ship.Id);
                signature = FleetList.Mix(signature, -1);
            }
            if (signature != _shipsSignature)
            {
                _shipsSignature = signature;
                _listed.Clear();
                foreach (TaskForce taskForce in state.TaskForces)
                    if (Ours(taskForce) && FleetList.Shows(_filter, taskForce.AtSea, _filter == FleetFilter.Short && ShortOf(taskForce)))
                        _listed.Add(taskForce);
                if (_order == null || _orderOwn != own || _orderAscending != _ascending)
                {
                    int ownId = own;
                    bool ascending = _ascending;
                    _order = (a, b) => FleetList.Compare(a, b, ownId, ascending);
                    _orderOwn = own;
                    _orderAscending = ascending;
                }
                _listed.Sort(_order);
                RowSync.Sync(Groups, _listed, g => g.Key, t => t.Id, Row, (row, taskForce) => Sync(row, taskForce));
                Empty = _listed.Count == 0 ? FleetList.EmptyText(_filter, _groupCount) : "";
            }
            else
            {
                foreach (FleetGroupRow row in Groups)
                    Fill(row);
            }
        }

        // ((Q1.2) Whether one of its ships is short, for the Short filter: worked out once a group as the clock moves (fuel and
        // ammunition change only in the campaign's steps) or its ships change, read twice a tick from here.)
        private readonly Dictionary<int, (DateTime At, int Ships, bool Short)> _short = new Dictionary<int, (DateTime, int, bool)>();

        private bool ShortOf(TaskForce taskForce)
        {
            DateTime now = _sim.State.Now;
            if (_short.TryGetValue(taskForce.Id, out var known) && known.At == now && known.Ships == taskForce.Ships.Count)
                return known.Short;
            bool isShort = AnyShort(taskForce);
            _short[taskForce.Id] = (now, taskForce.Ships.Count, isShort);
            return isShort;
        }

        // Whether one of its ships is short of fuel or ammunition (its ships' figures read as their rows read them).
        private bool AnyShort(TaskForce taskForce)
        {
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                int fuel = FleetList.Percent(ship.Fuel), ammo = spec.Unarmed ? 100 : FleetList.Percent(AmmoOf(ship));
                if (FleetList.IsShort(fuel, spec.Nuclear, ammo, spec.Unarmed))
                    return true;
            }
            return false;
        }

        // A ship's ammunition level (Logistics.AmmoLevel, a LINQ walk of her full load), worked out again only when what she has aboard changed
        // (a cheap signature of her magazine's counts), by her hull's id.
        private readonly Dictionary<int, (long Signature, double Level)> _ammo = new Dictionary<int, (long, double)>();

        private double AmmoOf(Hull ship)
        {
            long signature = 17;
            foreach (KeyValuePair<string, int> load in ship.Ammo)
                signature = FleetList.Mix(FleetList.Mix(signature, Hash(load.Key)), load.Value);
            if (_ammo.TryGetValue(ship.Id, out var known) && known.Signature == signature)
                return known.Level;
            double level = _sim.Logistics.AmmoLevel(ship);
            _ammo[ship.Id] = (signature, level);
            return level;
        }

        // A task force's card made: its commands once, its ships and figures (Sync).
        private FleetGroupRow Row(TaskForce taskForce)
        {
            var row = new FleetGroupRow
            {
                Key = taskForce.Id,
                Group = taskForce,
                ShowCommand = Command("Show task force", () => _show(taskForce)),
                DetailsCommand = Command("Task force panel", () => _details(taskForce)),
            };
            Sync(row, taskForce);
            return row;
        }

        // Its name, its ships synced (kept by their hull's id), its figures.
        private void Sync(FleetGroupRow row, TaskForce taskForce)
        {
            row.Group = taskForce;
            row.Name = _sim.FlagshipId != 0 && taskForce.Id == _sim.FlagshipId ? $"{taskForce.Name} · you" : taskForce.Name;
            row.ShowText = taskForce.AtSea ? "Show" : "Open port";
            row.ShowTip = taskForce.AtSea ? "Centre the map on it and select it" : $"Open the base screen of {(taskForce.PortId != null ? _sim.State.Base(taskForce.PortId)?.name : "its port")}";
            RowSync.Sync(row.Ships, taskForce.Ships, s => s.Ship.Id, s => s.Id, ShipRow, (ship, hull) => { ship.Ship = hull; Fill(ship); });
            Fill(row);
        }

        // Its figures that run on: where it is and goes, its speed and mission, each ship's.
        private void Fill(FleetGroupRow row)
        {
            TaskForce taskForce = row.Group;
            CampaignState state = _sim.State;
            // ((Q1.2) The line made again only when what it shows changes: first a signature of plain integers read each tick (in
            // port or at sea, its port and destination, its route's length and end, its speed and the weather's hold on it, out of fuel, its
            // mission, a relief, leaving port, its sector); the dearer parts (the ETA, the hours of supply) worked out again only when that
            // changes or the clock's minute moves; the text only when the whole signature does.)
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            long cheap = FleetList.Mix(FleetList.Mix(17, taskForce.AtSea ? 1 : 2), Hash(taskForce.PortId));
            cheap = FleetList.Mix(FleetList.Mix(cheap, Hash(taskForce.DestinationPortId)), RouteHash(taskForce));
            cheap = FleetList.Mix(FleetList.Mix(cheap, (long)Math.Round(Movement.SpeedOf(taskForce), MidpointRounding.AwayFromZero)), Movement.HeldByWeather(taskForce) ? 1 : 0);
            cheap = FleetList.Mix(cheap, OutOfFuel(taskForce) ? 1 : 0);
            cheap = FleetList.Mix(cheap, MissionHash(taskForce.Mission));
            bool leaving = taskForce.AtSea && taskForce.LeavingPort(state.Now);
            cheap = FleetList.Mix(FleetList.Mix(cheap, leaving ? taskForce.LeavingPortUntil.Ticks / TimeSpan.TicksPerMinute : 0),
                                  taskForce.AtSea ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(state.Sectors?.SectorAt(taskForce.Position) ?? "") : 0);
            if (cheap != row.CheapSignature || minute != row.Minute)
            {
                row.CheapSignature = cheap;
                row.Minute = minute;
                // (The ETA's minute at sea, the whole hours of supply in port.)
                long dear = !taskForce.AtSea ? (long)Math.Ceiling(_sim.Logistics.HoursToSupply(taskForce))
                    : taskForce.Route.Count > 0 ? Eta(taskForce).Ticks / TimeSpan.TicksPerMinute : 0;
                long whole = FleetList.Mix(FleetList.Mix(cheap, dear), minute / (24 * 60));
                if (whole != row.LineSignature)
                {
                    row.LineSignature = whole;
                    row.Line = Line(taskForce, dear);
                    row.LineTip = row.Line;
                    LineBuilds++;
                }
            }
            // The IDs and order were checked above. A shared picture can
            // replace the hull while keeping both the group and its roster.
            for (int i = 0; i < row.Ships.Count; ++i)
            {
                var ship = row.Ships[i];
                if (_sim.GuestView && !ReferenceEquals(ship.Ship, taskForce.Ships[i]))
                {
                    ship.Ship = taskForce.Ships[i];
                    _ammo.Remove(ship.Ship.Id);
                }
                Fill(ship);
            }
        }

        // (How many times a task force's line or a flight's status was made: a tick that changes nothing makes none, tests/UI.Tests.)
        internal int LineBuilds;

        private static long Hash(string text) => text == null ? 0 : text.GetHashCode();

        // ((Q1.2) Every point of its route, rounded (a middle waypoint dragged while paused changes its ETA): a plain loop.)
        private static long RouteHash(Mover mover)
        {
            long hash = FleetList.Mix(17, mover.Route.Count);
            foreach (RoutePoint point in mover.Route)
                hash = FleetList.Mix(FleetList.Mix(FleetList.Mix(hash, (long)Math.Round(point.Point.Lat * 1000)),
                    (long)Math.Round(point.Point.Lon * 1000)), point.Stop ? 1 : 0);
            return hash;
        }

        // Its mission as MissionNames words it: the kind, its target (and the target's name and whether it is at sea: State.Mover finds
        // only those at sea), base, lane and relief.
        private long MissionHash(GroupMission mission)
        {
            if (mission == null)
                return 0;
            CampaignState state = _sim.State;
            long hash = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(17, (int)mission.Kind + 1), mission.TargetId), Hash(mission.BaseId)), Hash(mission.SegmentId));
            // (Package I's beach landings and rail strikes name a cell and a rail node.)
            hash = FleetList.Mix(FleetList.Mix(hash, Hash(mission.CellId)), Hash(mission.RailNodeId));
            // ((Rework G7) A land site's strike names its order (as Kit/Signature.Mix).)
            hash = FleetList.Mix(hash, mission.SiteOrderId);
            if (mission.TargetId != 0)
                hash = FleetList.Mix(hash, state.Mover(mission.TargetId) is Mover target ? Hash(target.Name) : -1);
            return FleetList.Mix(hash, mission.StationId != 0 ? mission.StationId * 1000L + state.ReliefStations.Count : 0);
        }

        // Out of fuel: a ship of its dry (Logistics.OutOfFuel, in a plain loop).
        private static bool OutOfFuel(TaskForce taskForce)
        {
            foreach (Hull ship in taskForce.Ships)
                if (ship.Fuel <= 0)
                    return true;
            return false;
        }

        // When it reaches its route's last point (at its speed now).
        private DateTime Eta(TaskForce taskForce)
        {
            double[] hours = Movement.HoursToRoutePoints(taskForce, _sim.State.Now);
            return _sim.State.Now.AddHours(hours[hours.Length - 1]);
        }

        // "Naha · in port, supplying, about 6 h more" (`supplyHours` whole); "East China Sea · to Sasebo 14:20Z · 16 kn · Patrol".
        private string Line(TaskForce taskForce, long supplyHours)
        {
            CampaignState state = _sim.State;
            if (!taskForce.AtSea)
            {
                string supply = supplyHours <= 0 ? "ready" : $"supplying, about {supplyHours} h more";
                string port = state.Base(taskForce.PortId)?.name;
                return port != null ? $"{port} · in port, {supply}" : $"In port, {supply}";
            }
            // (0.22 R4) Held at the egress while it sails out of port (Movement.LeavingText).
            string leaving = Movement.LeavingText(taskForce, state.Now), going;
            if (taskForce.Route.Count == 0)
                going = leaving ?? "holding";
            else
            {
                string to = taskForce.DestinationPortId != null ? state.Base(taskForce.DestinationPortId)?.name ?? "port" : "waypoint";
                string eta = $"to {to} {TimeText.At(Eta(taskForce), state.Now)}";
                going = leaving != null ? $"{leaving}, {eta}" : eta;
            }
            // ((Rework C3) "18 kn (heavy seas)" while the weather caps it.)
            string speed = OutOfFuel(taskForce)
                ? (Movement.HeldByWeather(taskForce) ? $"{Movement.SpeedOf(taskForce):0} kn (out of fuel, heavy seas)" : $"{Movement.SpeedOf(taskForce):0} kn (out of fuel)")
                : Movement.SpeedText(taskForce);
            string mission = MissionNames.Of(_sim, taskForce);
            string sea = SeaOf(taskForce.Position);
            return (sea != null ? $"{sea} · " : "") + $"{going} · {speed}" + (string.IsNullOrEmpty(mission) ? "" : $" · {mission}");
        }

        // The sea it is in: its sector's name (the baked sector map, State.Sectors), or null (no map, or a sector without a name).
        private string SeaOf(GeoPoint position)
        {
            string id = _sim.State.Sectors?.SectorAt(position);
            if (id == null)
                return null;
            if (!_sectorNames.TryGetValue(id, out string name))
            {
                name = null;
                foreach (SectorDefinition sector in _sim.State.Definition.sectors)
                    if (sector.id == id)
                        name = string.IsNullOrEmpty(sector.name) ? null : sector.name;
                _sectorNames[id] = name;
            }
            return name;
        }

        // A ship's row: what doesn't change (her name, class and type, picture, flag, nation; her air group if her wing isn't kept), her
        // figures (Fill).
        private FleetShipRow ShipRow(Hull ship)
        {
            var (abbreviation, _, className) = _pictures.TypeOf(ship.UnitIni);
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            TaskForce group = GroupOf(ship);
            var row = new FleetShipRow
            {
                Ship = ship,
                Name = ship.Name,
                Type = string.IsNullOrEmpty(abbreviation) ? className : $"{abbreviation} · {className}",
                Profile = _pictures.Profile(ship.UnitIni),
                Placeholder = string.IsNullOrEmpty(abbreviation) ? spec.TypeAbbr : abbreviation,
                Nation = group != null ? Flags.InBattle(_sim.State, _sim.Catalog, group, ship) : ship.Nation,
                Nuclear = spec.Nuclear,
                Unarmed = spec.Unarmed,
                Tracked = CarrierWings.Tracked(spec, ship),
            };
            row.Flag = _pictures.Flag(row.Nation);
            row.ReferenceCommand = Reference(ship.UnitIni);
            if (!row.Tracked)
                row.Wing = AirGroupLine(spec, ship);
            Fill(row);
            return row;
        }

        // The unit reference's command for a class, or null when the reference has no entry (once a row).
        private ICommand Reference(string unitIni) =>
            string.IsNullOrEmpty(unitIni) || !_pictures.HasReference(unitIni) ? null : Command("Unit reference", () => _pictures.OpenReference(unitIni));

        // The group a ship sails in (once, for her flag).
        private TaskForce GroupOf(Hull ship)
        {
            foreach (TaskForce taskForce in _sim.State.TaskForces)
                foreach (Hull hull in taskForce.Ships)
                    if (ReferenceEquals(hull, ship))
                        return taskForce;
            return null;
        }

        // "Air group: 1 SH-2F, 2 Ka-27" for a ship whose aircraft aren't kept (a helicopter ship: what her class takes into battle), or null.
        private string AirGroupLine(ShipSpec spec, Hull ship)
        {
            List<(string Aircraft, int Count)> group = spec.AirGroupOf(ship.Variant, ship.Name);
            if (group.Count == 0)
                return null;
            var parts = new List<string>(group.Count);
            foreach (var (aircraft, count) in group)
                if (count > 0)
                    parts.Add($"{count} {_sim.Catalog.Aircraft(aircraft).DisplayName}");
            return parts.Count == 0 ? null : "Air group: " + string.Join(", ", parts);
        }

        // "wing 18/21 ..." as a line of its own: "Wing 18/21 ...".
        private static string Capitalised(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // Her figures: fuel and ammunition (the ammunition worked out again only when what she has aboard changed), damage, crew, wing.
        private void Fill(FleetShipRow row)
        {
            Hull ship = row.Ship;
            row.Fuel.Fill(ship.Fuel, row.Nuclear ? "nuclear" : null);
            if (row.Unarmed)
                row.Ammo.Fill(0, "unarmed");
            else
                row.Ammo.Fill(AmmoOf(ship));
            DamageLevel level = FleetList.Damage(ship.Damage);
            int damage = FleetList.Percent(ship.Damage);
            if (level != row.Level || damage != row.DamagePercent)
            {
                row.Level = level;
                row.DamagePercent = damage;
                row.Damage = FleetList.DamageText(level);
                row.DamageLevel = FleetList.DamageText(level);
                row.DamageTip = level == Core.Sim.DamageLevel.None ? null : $"Damaged {damage} %";
            }
            // (Her crew as the DETAILS screen has it: CrewSkills by her flag's navy and her battles; none shown without a flag.)
            if (ship.Battles != row.Battles && row.Nation != null)
            {
                row.Battles = ship.Battles;
                CrewSkill skill = CrewSkills.Of(row.Nation, ship);
                row.CrewKey = CrewSkills.Key(skill);
                row.Crew = CrewSkills.Text(skill);
                row.CrewTip = CrewSkills.Describe(row.Nation, ship);
            }
            if (row.Tracked)
            {
                long wing = 17;
                if (ship.Wing != null)
                {
                    foreach (KeyValuePair<string, int> aboard in ship.Wing.Aircraft)
                        wing = FleetList.Mix(wing, aboard.Value);
                    wing = FleetList.Mix(wing, (long)(ship.Wing.Points * 10));
                    foreach (KeyValuePair<string, int> store in ship.Wing.Stores)
                        wing = FleetList.Mix(wing, store.Value);
                }
                if (wing != row.WingSignature)
                {
                    row.WingSignature = wing;
                    row.Wing = Capitalised(CarrierWings.Summary(_sim.Catalog.Ship(ship.UnitIni), ship)) ?? "";
                }
            }
        }

        // --- Your command (1.0.1 package 7, item 3) --------------------------------------------------------------------------------------

        private long _ledgerGroupsSignature = long.MinValue, _ledgerFieldsSignature = long.MinValue, _ledgerFlightsSignature = long.MinValue, _ledgerContextSignature = long.MinValue;
        private int _ledgerPost = int.MinValue;
        private readonly List<TaskForce> _ledgerListed = new List<TaskForce>();
        private readonly List<Flight> _ledgerFlightList = new List<Flight>();
        private readonly List<string> _ledgerFieldIds = new List<string>();
        private readonly Dictionary<string, List<(Squadron Squadron, bool Away)>> _ledgerAt = new Dictionary<string, List<(Squadron, bool)>>();

        // His task forces, squadrons and flights (Career.Commands, CommandsSquadron), each list made again only when its signature changes, the
        // figures read in place; a detachment of his squadron's (Squadron.ParentId) under it, AWAY when it is at another field.
        private void RefreshLedger()
        {
            CampaignState state = _sim.State;
            int own = _sim.FlagshipId;
            // (His post changed: every list made again (an AWAY line's "outside your command" with it), Fly home's last
            // answer cleared.)
            int postNow = state.Command?.PlayerNodeId ?? -1;
            if (postNow != _ledgerPost)
            {
                _ledgerPost = postNow;
                _ledgerGroupsSignature = _ledgerFieldsSignature = _ledgerFlightsSignature = long.MinValue;
                LedgerMessage = "";
            }
            // Task forces.
            long groups = FleetList.Mix(17, own);
            int groupCount = 0, shipCount = 0;
            foreach (TaskForce taskForce in state.TaskForces)
            {
                if (!Ours(taskForce) || !Career.Commands(state, taskForce))
                    continue;
                groupCount++;
                shipCount += taskForce.Ships.Count;
                groups = FleetList.Mix(FleetList.Mix(FleetList.Mix(groups, taskForce.Id), taskForce.AtSea ? 1 : 2), taskForce.Name?.GetHashCode() ?? 0);
                foreach (Hull ship in taskForce.Ships)
                    groups = FleetList.Mix(groups, ship.Id);
            }
            if (groups != _ledgerGroupsSignature)
            {
                _ledgerGroupsSignature = groups;
                _ledgerListed.Clear();
                foreach (TaskForce taskForce in state.TaskForces)
                    if (Ours(taskForce) && Career.Commands(state, taskForce))
                        _ledgerListed.Add(taskForce);
                _ledgerListed.Sort((a, b) => FleetList.Compare(a, b, own, true));
                RowSync.Sync(LedgerGroups, _ledgerListed, g => g.Key, t => t.Id, Row, (row, taskForce) => Sync(row, taskForce));
                LedgerGroupsHead = $"Task forces · {groupCount}";
                OnChanged(nameof(LedgerGroupsVisibility));
            }
            else
                foreach (FleetGroupRow row in LedgerGroups)
                    Fill(row);

            // Squadrons: his by their field, and the detachments of his squadrons wherever they landed.
            long fields = 17;
            int squadronCount = 0, aircraft = 0, away = 0;
            foreach (Squadron squadron in state.Squadrons)
            {
                if (!LedgerSquadron(state, squadron, out string field, out bool isAway))
                    continue;
                fields = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(fields, squadron.Id), squadron.BaseId?.GetHashCode() ?? 0), field.GetHashCode()), squadron.Name?.GetHashCode() ?? 0);
                foreach (Airframe airframe in squadron.Airframes)
                    fields = FleetList.Mix(fields, airframe.Id);
                aircraft += squadron.Airframes.Count;
                if (isAway)
                    away += squadron.Airframes.Count;
                else if (squadron.ParentId == 0)
                    squadronCount++;
            }
            if (fields != _ledgerFieldsSignature)
            {
                // (Its squadrons and detachments changed: Fly home's last answer is about rows no longer there.)
                if (_ledgerFieldsSignature != long.MinValue)
                    LedgerMessage = "";
                _ledgerFieldsSignature = fields;
                foreach (var list in _ledgerAt.Values)
                    list.Clear();
                _ledgerFieldIds.Clear();
                foreach (Squadron squadron in state.Squadrons)
                    if (LedgerSquadron(state, squadron, out string field, out bool isAway))
                    {
                        if (!_ledgerAt.TryGetValue(field, out var at))
                            _ledgerAt[field] = at = new List<(Squadron, bool)>();
                        if (at.Count == 0)
                            _ledgerFieldIds.Add(field);
                        at.Add((squadron, isAway));
                    }
                _ledgerFieldIds.Sort((a, b) => string.Compare(state.Base(a).name, state.Base(b).name, StringComparison.OrdinalIgnoreCase) is int byName && byName != 0 ? byName : string.CompareOrdinal(a, b));
                // (A detachment right after its squadron; the squadrons by name.)
                foreach (string field in _ledgerFieldIds)
                    _ledgerAt[field].Sort((a, b) => string.CompareOrdinal(a.Squadron.Name, b.Squadron.Name) is int byName && byName != 0 ? byName : a.Squadron.Id.CompareTo(b.Squadron.Id));
                RowSync.Sync(LedgerFields, _ledgerFieldIds, b => b.BaseId, b => b, LedgerFieldRow, (row, field) => SyncLedgerSquadrons(row));
                LedgerSquadronsHead = $"Squadrons · {squadronCount}";
                LedgerAircraft = aircraft == 0 ? "" : $"{aircraft} aircraft" + (away > 0 ? $", {away} of them away" : "");
                OnChanged(nameof(LedgerFieldsVisibility));
            }
            foreach (FleetAirBaseRow row in LedgerFields)
            {
                Array.Clear(_field, 0, _field.Length);
                foreach (FleetSquadronRow squadron in row.Squadrons)
                {
                    Array.Clear(_own, 0, _own.Length);
                    Tally(squadron.Squadron.Airframes, _own);
                    long counts = FleetList.Mix(FleetList.Mix(Signature(_own), Hash(squadron.Squadron.BaseId)), _ledgerPost);
                    if (counts != squadron.CountsSignature)
                    {
                        squadron.CountsSignature = counts;
                        squadron.Status = Counts(_own, airborne: true);
                        if (squadron.Away)
                            squadron.AwayLine = AwayLine(squadron.Squadron, _own);
                    }
                    if (squadron.Away && _sim.State.Command?.HumanOnly == true)
                        squadron.HomeTerms = Core.Multiplayer.DecisionGuard.HomeTerms(_sim.State, squadron.Squadron);
                    if (!squadron.Away)
                        for (int i = 0; i < _own.Length; i++)
                            _field[i] += _own[i];
                }
                long fieldCounts = Signature(_field);
                if (fieldCounts != row.CountsSignature)
                {
                    row.CountsSignature = fieldCounts;
                    row.Summary = $"{Sum(_field)} aircraft: " + Counts(_field, airborne: true);
                }
            }

            // His flights in the air.
            long flights = 17;
            foreach (Flight flight in state.Flights)
                if (flight.SideId == _sideId && Career.Commands(state, flight))
                    flights = FleetList.Mix(FleetList.Mix(flights, flight.Id), flight.Name?.GetHashCode() ?? 0);
            if (flights != _ledgerFlightsSignature)
            {
                _ledgerFlightsSignature = flights;
                _ledgerFlightList.Clear();
                foreach (Flight flight in state.Flights)
                    if (flight.SideId == _sideId && Career.Commands(state, flight))
                        _ledgerFlightList.Add(flight);
                _ledgerFlightList.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name) is int byName && byName != 0 ? byName : a.Id.CompareTo(b.Id));
                RowSync.Sync(LedgerFlights, _ledgerFlightList, f => f.FlightId, f => f.Id, FlightRow, (row, flight) => row.Flight = flight);
                LedgerFlightsHead = $"In the air · {_ledgerFlightList.Count}";
                OnChanged(nameof(LedgerFlightsVisibility));
            }
            foreach (FleetFlightRow row in LedgerFlights)
                UpdateFlight(row, row.Flight);

            // The header's line: "Your command, Commodore · Tsushima sector: 2 task forces, 5 ships · 10 aircraft".
            CommandNode post = state.Command?.PlayerNode;
            long context = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(17, groupCount), shipCount), aircraft), post?.Id ?? -1);
            context = FleetList.Mix(context, state.CareerProgress?.Rank ?? -1);
            if (context != _ledgerContextSignature)
            {
                _ledgerContextSignature = context;
                string where = post != null ? Career.PostName(state, post) : "no post yet";
                _ledgerContext = $"Your command, {PlayerCommander.RankName(state)} · {where}: {FleetList.Context(groupCount, shipCount).Replace(" · ", ", ")}"
                                 + (aircraft > 0 ? $" · {aircraft} aircraft" : "");
            }
        }

        // Whether a squadron of ours is on Your command, and the field whose card it goes on: one of his squadrons at his field (CommandsSquadron),
        // there; a detachment of one of his squadrons (Squadron.ParentId) at another field, under its squadron's field (`away`).
        private bool LedgerSquadron(CampaignState state, Squadron squadron, out string field, out bool away)
        {
            field = null;
            away = false;
            if (squadron.SideId != _sideId || squadron.AirliftOf != null || squadron.Airframes.Count == 0 || !KnownBase(squadron.BaseId))
                return false;
            if (squadron.ParentId != 0 && state.Squadron(squadron.ParentId) is Squadron parent && parent.BaseId != squadron.BaseId && KnownBase(parent.BaseId)
                && Career.CommandsSquadron(state, parent))
            {
                field = parent.BaseId;
                away = true;
                return true;
            }
            // ((1.0.3, A6: Fly home only) Aircraft off his carrier's deck kept apart at a field outside his
            // post (Squadron.LeftHullId): on that field's card, AWAY, Fly home to her.)
            if (squadron.LeftHullId != 0 && Career.Away(state, squadron))
            {
                field = squadron.BaseId;
                away = true;
                return true;
            }
            if (!Career.CommandsSquadron(state, squadron))
                return false;
            field = squadron.BaseId;
            return true;
        }

        private FleetAirBaseRow LedgerFieldRow(string baseId)
        {
            BaseDefinition airfield = _sim.State.Base(baseId);
            var row = new FleetAirBaseRow
            {
                BaseId = baseId,
                Name = airfield.name,
                AirOpsCommand = Command("Air operations", () => _airOps(airfield)),
                ShowCommand = Command("Show airfield", () => _showBase(airfield)),
            };
            SyncLedgerSquadrons(row);
            return row;
        }

        // A field's squadrons on Your command, kept by id: an away detachment's row with its AWAY line, Fly home and Show.
        private void SyncLedgerSquadrons(FleetAirBaseRow row)
        {
            RowSync.Sync(row.Squadrons, _ledgerAt[row.BaseId], s => s.Squadron.Id, s => s.Squadron.Id, s => LedgerSquadronRow(s.Squadron, s.Away), (squadron, s) =>
            {
                squadron.Squadron = s.Squadron;
                FillSquadron(squadron);
            });
        }

        private FleetSquadronRow LedgerSquadronRow(Squadron squadron, bool away)
        {
            FleetSquadronRow row = SquadronRow(squadron);
            row.Away = away;
            if (away)
            {
                row.FlyHomeCommand = Command("Fly home", () =>
                {
                    var current = _sim.State.Squadron(squadron.Id);
                    if (_sim.State.Command?.HumanOnly == true && (current == null || row.HomeTerms == null ||
                        row.HomeTerms != Core.Multiplayer.DecisionGuard.HomeTerms(_sim.State, current)))
                        LedgerMessage = Core.Multiplayer.DecisionGuard.Conflict;
                    else LedgerMessage = (_sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision { Kind = "fly-home", Id = squadron.Id })
                        : _sim.Rebases.FlyHome(current)) ?? "";
                    Refresh();
                });
                row.ShowCommand = Command("Show detachment", () => { if (_sim.State.Base(squadron.BaseId) is BaseDefinition at) _showBase(at); });
            }
            return row;
        }

        // "2 × F-1 · 2 ready · at Misawa AB, outside your command" (`counts`: its aircraft by what they are doing, Tally).
        private string AwayLine(Squadron squadron, int[] counts)
        {
            CampaignState state = _sim.State;
            var types = new List<string>();
            var numbers = new List<int>();
            foreach (Airframe airframe in squadron.Airframes)
            {
                int at = types.IndexOf(airframe.UnitIni);
                if (at < 0)
                {
                    types.Add(airframe.UnitIni);
                    numbers.Add(1);
                }
                else
                    numbers[at]++;
            }
            var parts = new List<string>(types.Count);
            for (int i = 0; i < types.Count; i++)
                parts.Add($"{numbers[i]} × {_sim.Catalog.Aircraft(types[i]).DisplayName}");
            string doing = Counts(counts, airborne: true);
            string where = state.Base(squadron.BaseId)?.name ?? "another field";
            return $"{string.Join(", ", parts)}{(doing.Length > 0 ? $" · {doing}" : "")} · at {where}{(Career.CommandsSquadron(state, squadron) ? "" : ", outside your command")}";
        }

        // --- Aircraft ------------------------------------------------------------------------------------------------------------------

        private void RefreshAircraft()
        {
            CampaignState state = _sim.State;
            // Flights: the rows kept while the same flights are up, their aircraft, status and fuel read again in place ((0.25, audit F42) the
            // aircraft too: a flight loses aircraft in the air and keeps its id).
            long flights = 17;
            int airborne = 0, flightCount = 0;
            foreach (Flight flight in state.Flights)
                if (flight.SideId == _sideId)
                {
                    flights = FleetList.Mix(FleetList.Mix(flights, flight.Id), flight.Name?.GetHashCode() ?? 0);
                    airborne += flight.Airframes.Count;
                    flightCount++;
                }
            if (flights != _flightsSignature)
            {
                _flightsSignature = flights;
                _flights.Clear();
                foreach (Flight flight in state.Flights)
                    if (flight.SideId == _sideId)
                        _flights.Add(flight);
                _flights.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name) is int byName && byName != 0 ? byName : a.Id.CompareTo(b.Id));
                if (RowSync.Sync(Flights, _flights, f => f.FlightId, f => f.Id, FlightRow, (row, flight) => row.Flight = flight))
                    OnChanged(nameof(FlightsVisibility));
            }
            foreach (FleetFlightRow row in Flights)
                UpdateFlight(row, row.Flight);

            // Airfields: synced when the fields, their squadrons or the squadrons' aircraft change; what the aircraft are doing in place.
            long fields = 17;
            int aircraft = 0, squadronCount = 0;
            foreach (Squadron squadron in state.Squadrons)
                if (OursAtAField(squadron))
                {
                    fields = FleetList.Mix(FleetList.Mix(FleetList.Mix(fields, squadron.Id), squadron.BaseId?.GetHashCode() ?? 0), squadron.Name?.GetHashCode() ?? 0);
                    foreach (Airframe airframe in squadron.Airframes)
                        fields = FleetList.Mix(fields, airframe.Id);
                    aircraft += squadron.Airframes.Count;
                    squadronCount++;
                }
            if (fields != _fieldsSignature || _airRevision != _sim.GuestStationRevision)
            {
                _airRevision = _sim.GuestStationRevision;
                _fieldsSignature = fields;
                foreach (List<Squadron> list in _squadronsAt.Values)
                    list.Clear();
                _fields.Clear();
                foreach (Squadron squadron in state.Squadrons)
                    if (OursAtAField(squadron))
                    {
                        if (!_squadronsAt.TryGetValue(squadron.BaseId, out List<Squadron> at))
                            _squadronsAt[squadron.BaseId] = at = new List<Squadron>();
                        if (at.Count == 0)
                            _fields.Add(squadron.BaseId);
                        at.Add(squadron);
                    }
                _fields.Sort((a, b) => string.Compare(state.Base(a).name, state.Base(b).name, StringComparison.OrdinalIgnoreCase) is int byName && byName != 0 ? byName : string.CompareOrdinal(a, b));
                foreach (string field in _fields)
                    _squadronsAt[field].Sort((a, b) => string.CompareOrdinal(a.Name, b.Name) is int byName && byName != 0 ? byName : a.Id.CompareTo(b.Id));
                if (RowSync.Sync(AirBases, _fields, b => b.BaseId, b => b, AirBaseRow, (row, field) => SyncSquadrons(row)))
                    OnChanged(nameof(AirBasesVisibility));
            }
            // (What the aircraft are doing, tallied into reused arrays; each text made again only when its counts change.)
            Array.Clear(_tally, 0, _tally.Length);
            foreach (FleetAirBaseRow row in AirBases)
            {
                Array.Clear(_field, 0, _field.Length);
                foreach (FleetSquadronRow squadron in row.Squadrons)
                {
                    Array.Clear(_own, 0, _own.Length);
                    Tally(squadron.Squadron.Airframes, _own);
                    long counts = Signature(_own);
                    if (counts != squadron.CountsSignature)
                    {
                        squadron.CountsSignature = counts;
                        squadron.Status = Counts(_own, airborne: true);
                    }
                    for (int i = 0; i < _own.Length; i++)
                        _field[i] += _own[i];
                }
                long fieldCounts = Signature(_field);
                if (fieldCounts != row.CountsSignature)
                {
                    row.CountsSignature = fieldCounts;
                    row.Summary = $"{Sum(_field)} aircraft: " + Counts(_field, airborne: true);
                }
                for (int i = 0; i < _field.Length; i++)
                    _tally[i] += _field[i];
            }
            // (0.25, audit F42) Core/Sim/FleetSummary: the airborne from our flights themselves.
            long summary = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(Signature(_tally), aircraft), squadronCount), AirBases.Count), airborne), flightCount);
            if (summary != _summarySignature)
            {
                _summarySignature = summary;
                AirSummary = FleetSummary.Air(aircraft, squadronCount, AirBases.Count, Counts(_tally, airborne: false), airborne, flightCount);
            }
        }

        private readonly int[] _tally = new int[5], _field = new int[5], _own = new int[5];
        private long _summarySignature = long.MinValue;

        private static long Signature(int[] counts)
        {
            long signature = 17;
            foreach (int n in counts)
                signature = FleetList.Mix(signature, n);
            return signature;
        }

        private FleetFlightRow FlightRow(Flight flight)
        {
            CampaignState state = _sim.State;
            string home = null;
            foreach (Squadron squadron in state.Squadrons)
                if (squadron.Id == flight.SquadronId)
                    home = squadron.BaseId;
            // (0.24: a carrier's flight is from her.)
            string carrier = flight.CarrierHullId != 0 ? _sim.Deck.HullOf(flight.CarrierHullId, out _)?.Name : null;
            var row = new FleetFlightRow
            {
                FlightId = flight.Id,
                Flight = flight,
                Name = flight.Name,
                Profile = _pictures.Profile(flight.UnitIni),
                Placeholder = "AIR",
                Flag = _pictures.Flag(flight.Nation),
                ReferenceCommand = Reference(flight.UnitIni),
                From = home != null && state.Base(home) != null ? $" · from {state.Base(home).name}" : carrier != null ? $" · from {carrier}" : "",
                ShowCommand = Command("Show flight", () => _showFlight(flight)),
            };
            UpdateFlight(row, flight);
            return row;
        }

        // "4 × A-6E · StrikeHeavy · from Kadena AB" ((0.25, audit F42) as many as are still up); "Combat air patrol · Returning to Kadena AB
        // (bingo fuel), 14:20Z", "En route to Ching Chuan Kang AB, 13:05Z", "On station" ((0.22 R5) a tanker's load for others after it:
        // Sim/Tankers); its fuel.
        private void UpdateFlight(FleetFlightRow row, Flight flight)
        {
            CampaignState state = _sim.State;
            // ((Q1.2) Its aircraft line only when how many are up changes; its status on a signature of plain integers (returning
            // and why, its route's length and end, its mission, a relief, a tanker's fuel to give in whole tons), the ETA and where it lands
            // worked out again only when that changes or the clock's minute moves.)
            if (flight.Airframes.Count != row.AircraftCount)
            {
                row.AircraftCount = flight.Airframes.Count;
                row.Aircraft = $"{flight.Airframes.Count} × {_sim.Catalog.Aircraft(flight.UnitIni).DisplayName} · {flight.LoadoutName}{row.From}";
            }
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            long cheap = FleetList.Mix(FleetList.Mix(FleetList.Mix(17, flight.Returning ? 1 : 2), Hash(flight.ReturnReason)), RouteHash(flight));
            cheap = FleetList.Mix(FleetList.Mix(cheap, MissionHash(flight.Mission)), (long)Math.Round(flight.SpeedKnots, MidpointRounding.AwayFromZero));
            // (A tanker's load as Tankers.Describe shows it: whole tons, "empty" below EmptyT.)
            cheap = FleetList.Mix(FleetList.Mix(cheap, flight.TankerFuelT < Tankers.EmptyT ? -1 : (long)Math.Round(flight.TankerFuelT, MidpointRounding.AwayFromZero)), Hash(flight.LandingBaseId));
            if (cheap != row.CheapSignature || minute != row.Minute)
            {
                row.CheapSignature = cheap;
                row.Minute = minute;
                string arrival = "", to = null;
                if (flight.Route.Count > 0)
                {
                    double[] hours = Movement.HoursToRoutePoints(flight, state.Now);
                    arrival = $", {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}";
                    // (0.24: a Home, a field or a carrier's deck.)
                    Home destination = _sim.Air.DestinationOf(flight);
                    to = destination != null && destination.DistanceNm(flight.Route[flight.Route.Count - 1].Point) <= AirOperations.LandingNm ? destination.Name : null;
                }
                string home = flight.Returning ? _sim.Air.DestinationOf(flight)?.Name ?? "base" : null;
                long whole = FleetList.Mix(FleetList.Mix(FleetList.Mix(cheap, Hash(arrival)), Hash(to)), Hash(home));
                if (whole != row.StatusSignature)
                {
                    row.StatusSignature = whole;
                    string doing = flight.Returning
                        ? $"Returning to {home}" + (string.IsNullOrEmpty(flight.ReturnReason) ? "" : $" ({flight.ReturnReason})") + arrival
                        : flight.Route.Count > 0 ? (to != null ? $"En route to {to}{arrival}" : $"En route, last waypoint{arrival}") : "On station";
                    string named = MissionNames.Of(_sim, flight);
                    // ((0.22 R5) A tanker's load for others after it: Sim/Tankers.)
                    row.Status = (string.IsNullOrEmpty(named) ? "" : $"{named} · ") + doing
                                 + (Tankers.IsTanker(state.Definition, flight.UnitIni) ? $" · {Tankers.Describe(flight.TankerFuelT, Tankers.Capacity(state.Definition, flight.UnitIni))}" : "");
                    LineBuilds++;
                }
            }
            row.Fuel.Fill(flight.FuelNm / Math.Max(1, flight.MaxFuelNm));
        }

        private FleetAirBaseRow AirBaseRow(string baseId)
        {
            BaseDefinition airfield = _sim.State.Base(baseId);
            var row = new FleetAirBaseRow
            {
                BaseId = baseId,
                Name = airfield.name,
                AirOpsCommand = Command("Air operations", () => _airOps(airfield)),
                ShowCommand = Command("Show airfield", () => _showBase(airfield)),
            };
            SyncSquadrons(row);
            return row;
        }

        // An airfield's squadrons, kept by id; a squadron's type line made again when its aircraft change.
        private void SyncSquadrons(FleetAirBaseRow row)
        {
            RowSync.Sync(row.Squadrons, _squadronsAt[row.BaseId], s => s.Squadron.Id, s => s.Id, SquadronRow, (squadron, s) =>
            {
                squadron.Squadron = s;
                squadron.Name = s.Name;
                FillSquadron(squadron);
            });
        }

        private FleetSquadronRow SquadronRow(Squadron squadron)
        {
            string ini = squadron.Airframes.Count > 0 ? squadron.Airframes[0].UnitIni : null;
            var row = new FleetSquadronRow
            {
                Squadron = squadron,
                Name = squadron.Name,
                Profile = _pictures.Profile(ini),
                Placeholder = "AIR",
                Flag = _pictures.Flag(squadron.Nation),
                ReferenceCommand = Reference(ini),
                Signature = long.MinValue,
            };
            FillSquadron(row);
            return row;
        }

        // "12 × F-14A, 2 × E-2C" (by type, as listed), made again only when its aircraft change.
        private void FillSquadron(FleetSquadronRow row)
        {
            long signature = 17;
            foreach (Airframe airframe in row.Squadron.Airframes)
                signature = FleetList.Mix(FleetList.Mix(signature, airframe.Id), Hash(airframe.UnitIni));
            if (signature == row.Signature)
                return;
            row.Signature = signature;
            var types = new List<string>();
            var counts = new List<int>();
            foreach (Airframe airframe in row.Squadron.Airframes)
            {
                int at = types.IndexOf(airframe.UnitIni);
                if (at < 0)
                {
                    types.Add(airframe.UnitIni);
                    counts.Add(1);
                }
                else
                    counts[at]++;
            }
            var parts = new List<string>(types.Count);
            for (int i = 0; i < types.Count; i++)
                parts.Add($"{counts[i]} × {_sim.Catalog.Aircraft(types[i]).DisplayName}");
            row.Type = string.Join(", ", parts);
        }

        // The aircraft by what they are doing: ready, armed, arming, in maintenance, airborne (into `into`, by AirframeStatus).
        private static void Tally(List<Airframe> airframes, int[] into)
        {
            foreach (Airframe airframe in airframes)
                switch (airframe.Status)
                {
                    case AirframeStatus.Ready: into[0]++; break;
                    case AirframeStatus.Armed: into[1]++; break;
                    case AirframeStatus.Arming: into[2]++; break;
                    case AirframeStatus.Maintenance: into[3]++; break;
                    case AirframeStatus.Airborne: into[4]++; break;
                }
        }

        private static int Sum(int[] counts)
        {
            int sum = 0;
            foreach (int n in counts)
                sum += n;
            return sum;
        }

        // "4 ready, 2 armed, 2 arming, 1 in maintenance, 3 airborne" (only what there is; armed: waiting to launch).
        private static string Counts(int[] counts, bool airborne)
        {
            var parts = new List<string>(5);
            void Add(int n, string what)
            {
                if (n > 0)
                    parts.Add($"{n} {what}");
            }
            Add(counts[0], "ready");
            Add(counts[1], "armed");
            Add(counts[2], "arming");
            Add(counts[3], "in maintenance");
            if (airborne)
                Add(counts[4], "airborne");
            return string.Join(", ", parts);
        }
    }
}
