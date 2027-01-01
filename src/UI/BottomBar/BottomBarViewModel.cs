using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.BottomBar
{
    // ((Rework Q4.1) What the bar asks of the map's orders menu and its area tool (BarOrders, from the game; a test gives its own).)
    internal interface IBarOrders
    {
        // Orders may be given at all now (not while the deployment scene is up): asked every tick, nothing made.
        bool OrdersAllowed { get; }
        bool CanTakeMission(Mover mover);
        bool CanBeRefuelled(Flight flight);
        string RulesText(Rules rules);
        // The task force or flight an area is being placed for, what the click will do, and an integer that moves when that does.
        Mover PickMover { get; }
        string PickHint { get; }
        int PickVersion { get; }
    }

    // A figure of the bar: its cap label ("FUEL") over its value ("62 %"). (0.25, audit F12) Kept while the bar shows the same fields, its value
    // updated in place. ((0.25, audit F41) A long one is cut short on the bar, BottomBar.xaml's MaxWidth; the bar's tooltip, FieldsTip, has it whole.)
    // ((Rework Q4.1) At most five on the bar, a 1 px rule between them; every field in the (i).)
    public sealed class BarField : Observable
    {
        private string _value;
        private Brush _valueBrush;
        private Visibility _rule = Visibility.Visible;
        // (A base's income, for the sum over a port and its airfield.)
        internal int Income;
        public string Label { get; internal set; }
        public string Caps => Label == "Ammunition" ? "AMMO" : Label.ToUpperInvariant();
        public string Value { get => _value; set => Set(ref _value, value); }
        // ((Rework O3) Its value's colour: the bar's own, but a contact's "Seen" in its age step's (UI/Kit/AgeBrushes, as the
        // Intelligence panel's Seen column).)
        public Brush ValueBrush
        {
            get => _valueBrush;
            set
            {
                if (Set(ref _valueBrush, value))
                    OnChanged(nameof(Tinted));
            }
        }
        public bool Tinted => _valueBrush != null;
        public Visibility RuleVisibility { get => _rule; internal set => Set(ref _rule, value); }

        // ((1.0.3, C4: a progress bar under it) A supply harbour's unloading under the
        // Mission field: a 4 px sand bar ProgressBarWidth wide, the share done (Missions.HarbourProgress); -1: none. The card draws that field
        // up to 380 px wide, the others 240, in both its variants: so while the group is on the harbour order, sailing there too (Wide).
        private double _progress = -1;
        private bool _wide;
        public bool Wide
        {
            get => _wide;
            internal set
            {
                if (Set(ref _wide, value))
                    OnChanged(nameof(ValueMaxWidth));
            }
        }
        public const double ProgressBarWidth = 200;
        public double Progress
        {
            get => _progress;
            internal set
            {
                if (!Set(ref _progress, value))
                    return;
                OnChanged(nameof(ProgressWidth));
                OnChanged(nameof(ProgressVisibility));
                OnChanged(nameof(ValueMaxWidth));
            }
        }
        public double ProgressWidth => ProgressBarWidth * Math.Max(0, Math.Min(1, _progress));
        public Visibility ProgressVisibility => _progress >= 0 ? Visibility.Visible : Visibility.Collapsed;
        public double ValueMaxWidth => _wide || _progress >= 0 ? 380 : 240;
    }

    // The bottom bar for the selected base, task force or flight, as the in-battle bottom bar shows the selected unit: ((Rework Q4.1, d1) its
    // leader's profile, flag, name and one line (ships · mission · place), at most five fields, every field in the (i)); on the right the game's
    // icon buttons, each labelled: MISSION, DETAILS, PORT, AIR OPS, the unit's actions; and, whatever is selected, WEATHER and the formation
    // manager. (0.23) Or missiles in flight clicked on the map (UI/Map/SalvoLayer): what we know of them.
    // ((Rework Q4.1) Refresh is called 4 times a second, paused or not: everything shown is rebuilt only when SignatureOf moves, an integer over
    // every input as rounded on the bar, the game minute for the time parts: nothing made on an idle tick.)
    public sealed class BottomBarViewModel : ViewModel
    {
        // The most fields on the bar.
        internal const int MostFields = 5;

        // The bar's fields by kind, the most useful first: those a selection has, up to MostFields; the rest in the (i).
        private static readonly string[] AtSea = { "Speed", "Fuel", "Ammunition", "To", "Weather ahead", "Course", "Rules", "EMCON" };
        private static readonly string[] Landing = { "Mission", "Speed", "Fuel", "Ammunition", "To", "Weather ahead", "Course" };
        private static readonly string[] ConvoyFields = { "Speed", "Fuel", "Cargo", "To", "Weather ahead", "Course" };
        private static readonly string[] InTheAir = { "Fuel", "Load", "Speed", "Course", "Loadout", "From" };
        private static readonly string[] AtABase = { "In port", "Aircraft", "Ready", "Airborne", "Income", "Arming", "Maintenance", "To invade" };

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly IBarOrders _orders;
        private readonly Func<CampaignLink> _hostLink;
        private MissionIntent _rtbReview;
        private readonly Func<BaseDefinition, bool> _isPanelOpen;
        private readonly Action<BaseDefinition, bool> _setPanelOpen;
        private readonly Func<bool> _isForcesOpen;
        private readonly Action<bool> _setForcesOpen;
        private readonly Func<Mover, bool> _isDetailsOpen;
        private readonly Action<Mover, bool> _setDetailsOpen;
        // (0.24) A carrier group's AIR OPS (CampaignUI.ShowDeckOps).
        private readonly Func<TaskForce, bool> _isDeckOpen;
        private readonly Action<TaskForce, bool> _setDeckOpen;
        // (0.25: the mission context menu as its own draggable panel, like AIR OPS) The MISSION toggle:
        // whether the MISSION panel is open (it shows the selection), and opening it for a unit or closing it (CampaignUI).
        private readonly Func<bool> _isMissionOpen;
        private readonly Action<Mover, bool> _setMissionOpen;
        // (Rework C2: the weather panel opened and closed from the bottom bar, as the Formation Manager) The WEATHER toggle.
        private readonly Func<bool> _isWeatherOpen;
        private readonly Action<bool> _setWeatherOpen;

        private BaseDefinition _base;
        // ((Rework Q4.1) Set with the selection: the selected air base, or the airfield next to the selected port.)
        private BaseDefinition _airfield;
        private Mover _mover;
        private Salvo _salvo;
        // ((Rework Q4.1) Set with each rebuild: the selected group of ours at sea if it has a fleet carrier.)
        private TaskForce _carriers;

        // The signature of what is shown; `_stale`: another selection.
        private int _signature;
        private bool _stale = true;
        // How many times the bar was made anew (a test's count of what an idle tick did).
        internal int Rebuilds;

        internal BottomBarViewModel(CampaignSim sim, IFleetPictures pictures, IBarOrders orders, Func<BaseDefinition, bool> isPanelOpen, Action<BaseDefinition, bool> setPanelOpen,
            Func<bool> isForcesOpen, Action<bool> setForcesOpen, Func<Mover, bool> isDetailsOpen, Action<Mover, bool> setDetailsOpen,
            Func<TaskForce, bool> isDeckOpen, Action<TaskForce, bool> setDeckOpen, Func<bool> isWeatherOpen, Action<bool> setWeatherOpen,
            Func<bool> isMissionOpen, Action<Mover, bool> setMissionOpen, Func<CampaignLink> hostLink = null)
        {
            _sim = sim;
            _hostLink = hostLink;
            _pictures = pictures;
            _orders = orders;
            _isWeatherOpen = isWeatherOpen;
            _setWeatherOpen = setWeatherOpen;
            _isMissionOpen = isMissionOpen;
            _setMissionOpen = setMissionOpen;
            _isDeckOpen = isDeckOpen;
            _setDeckOpen = setDeckOpen;
            _isPanelOpen = isPanelOpen;
            _setPanelOpen = setPanelOpen;
            _isForcesOpen = isForcesOpen;
            _setForcesOpen = setForcesOpen;
            _isDetailsOpen = isDetailsOpen;
            _setDetailsOpen = setDetailsOpen;
        }

        // Bound to the formation manager toggle; follows the window (it can also be closed with its X).
        private bool _forcesOpen;
        public bool ForcesOpen
        {
            get => _forcesOpen;
            set
            {
                _setForcesOpen(value);
                Set(ref _forcesOpen, _isForcesOpen());
            }
        }

        // Bound to the WEATHER toggle; follows the window (closed with its X too).
        private bool _weatherOpen;
        public bool WeatherOpen
        {
            get => _weatherOpen;
            set
            {
                _setWeatherOpen(value);
                Set(ref _weatherOpen, _isWeatherOpen());
            }
        }

        private ImageSource _flag, _profile;
        private string _name, _line, _hint, _flagNation, _profileIni;
        private Visibility _visibility = Visibility.Collapsed, _airOps = Visibility.Collapsed, _port = Visibility.Collapsed, _details = Visibility.Collapsed;
        public ImageSource Flag { get => _flag; private set => Set(ref _flag, value); }
        // ((Rework Q4.1) The selected unit's leader, the game's picture: none for a base, missiles, a contact under the fog.)
        public ImageSource Profile
        {
            get => _profile;
            private set
            {
                if (Set(ref _profile, value))
                    OnChanged(nameof(ProfileVisibility));
            }
        }
        public Visibility ProfileVisibility => _profile != null ? Visibility.Visible : Visibility.Collapsed;
        public string Name { get => _name; private set => Set(ref _name, value); }
        // ((Rework Q4.1) The one line under the name: "3 ships · patrol · Tsushima".)
        public string Line
        {
            get => _line;
            private set
            {
                if (Set(ref _line, value))
                    OnChanged(nameof(LineVisibility));
            }
        }
        public Visibility LineVisibility => string.IsNullOrEmpty(_line) ? Visibility.Collapsed : Visibility.Visible;
        // ((Rework Q4.1) While an area is placed for the selection, what the click will do: in the fields' place, as it needs the room.)
        public string Hint
        {
            get => _hint;
            private set
            {
                if (Set(ref _hint, value))
                {
                    OnChanged(nameof(HintVisibility));
                    OnChanged(nameof(FieldsVisibility));
                }
            }
        }
        public Visibility HintVisibility => _hint != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FieldsVisibility => _hint != null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility Visibility { get => _visibility; private set => Set(ref _visibility, value); }
        public Visibility AirOpsVisibility { get => _airOps; private set => Set(ref _airOps, value); }
        public Visibility PortVisibility { get => _port; private set => Set(ref _port, value); }
        public Visibility DetailsVisibility { get => _details; private set => Set(ref _details, value); }

        // Bound to the DETAILS toggle of one of our task forces or flights; follows its panel.
        private bool _detailsOpen;
        public bool DetailsOpen
        {
            get => _detailsOpen;
            set
            {
                // (A flight's panel too.)
                if (_mover is TaskForce || _mover is Flight)
                    _setDetailsOpen(_mover, value);
                Set(ref _detailsOpen, _isDetailsOpen(_mover));
            }
        }

        // (0.25, audit F12) Kept, brought up to date in place: a field's value as it changes, the buttons only when they do.
        public ObservableCollection<BarField> Fields { get; } = new ObservableCollection<BarField>();
        public ObservableCollection<RowCommand> Actions { get; } = new ObservableCollection<RowCommand>();
        private string _fieldsTip;
        public string FieldsTip { get => _fieldsTip; private set => Set(ref _fieldsTip, value); }

        // Bound to the air ops / port toggle button; follows the window (it can also be closed with its X).
        private bool _panelOpen;
        public bool PanelOpen
        {
            get => _panelOpen;
            set
            {
                if (_base != null)
                    _setPanelOpen(_base, value);
                Set(ref _panelOpen, _base != null && _isPanelOpen(_base));
            }
        }

        // Bound to the AIR OPS toggle: the selected air base's flight deck, or that of the airfield next to the
        // selected port (shown with it, CampaignDefinition.ColocatedAirfield); (0.24) or the selected group's carrier's.
        private bool _airOpsOpen;
        public bool AirOpsOpen
        {
            get => _airOpsOpen;
            set
            {
                if (_airfield != null)
                    _setPanelOpen(_airfield, value);
                else if (_carriers != null)
                    _setDeckOpen(_carriers, value);
                // Told even when unchanged, as MISSION's: AIR OPS refused (a field in enemy hands, outside the
                // command, not yet opened by the lessons: CampaignUI.ShowAirOps says why) puts the pressed toggle back.
                _airOpsOpen = AirOpsIsOpen();
                OnChanged(nameof(AirOpsOpen));
            }
        }

        private bool AirOpsIsOpen() => _airfield != null ? _isPanelOpen(_airfield) : _carriers != null && _isDeckOpen(_carriers);

        // The AIR OPS button's tip.
        private string _airOpsTip;
        public string AirOpsTip { get => _airOpsTip; private set => Set(ref _airOpsTip, value); }

        // (0.25: the mission context menu as its own draggable panel, like AIR OPS) Bound to the MISSION
        // toggle, as AIR OPS's: pressed, the MISSION panel opens for the selected task force or flight; pressed again, it closes. Lit while
        // the panel is open (it follows the selection; it can also be closed with its X). (Before 0.25 a button that opened a menu.)
        private bool _missionOpen;
        public bool MissionOpen
        {
            get => _missionOpen;
            set
            {
                if (_base == null)
                    _setMissionOpen(_mover, value && _missionTip != null);
                // (Told even when unchanged: a panel that failed to open, logged by CampaignUI, puts the pressed toggle back.)
                _missionOpen = _isMissionOpen();
                OnChanged(nameof(MissionOpen));
            }
        }

        private Visibility _mission = Visibility.Collapsed;
        public Visibility MissionVisibility { get => _mission; private set => Set(ref _mission, value); }

        // The MISSION toggle's tip, by what the selection is given there; null: no MISSION (not ours, a convoy, in port, going home with
        // no tanker to meet it, an airlift).
        private string _missionTip;
        public string MissionTip { get => _missionTip; private set => Set(ref _missionTip, value); }

        private string MissionTipOf()
        {
            Mover mover = _base == null ? _mover : null;
            if (mover is TaskForce taskForce)
                return _orders.CanTakeMission(taskForce)
                    ? "MISSION: patrol, hunt, escort, end the mission, split the group, rules of engagement (a panel; press again to close it)" : null;
            if (!(mover is Flight flight))
                return null;
            // ((Rework G10) Out or coming home, its panel is the front's.)
            if (_sim.Supports.Of(flight) != null)
                return "MISSION: on front support: Recall takes the squadron off the front (a panel; press again to close it)";
            if (_orders.CanTakeMission(flight))
                return (Tankers.IsTanker(_sim.State.Definition, flight.UnitIni) ? "MISSION: refuel a flight, tanker station, end the mission"
                           // (0.25: CAP for a type with an air-to-air loadout; base strikes from a deck allowed.)
                           : flight.CarrierHullId != 0
                               ? "MISSION: " + (CarrierAir.MayCap(_sim.Catalog, flight.UnitIni) ? "combat air patrol, " : "") + "cover a group, search an area (kept relieved if ticked), strike a base, refuel from a tanker, end the mission"
                           : "MISSION: combat air patrol, cover a group, search an area (kept relieved if ticked), strike a base, refuel from a tanker, end the mission")
                       + " (a panel; press again to close it)";
            // (0.22 R5) Going home at bingo, it takes no mission, but one of our tankers may still be sent to it.
            return _orders.CanBeRefuelled(flight) ? "MISSION: refuel from a tanker (it turns to meet the tanker, then goes home)" : null;
        }

        // What is selected on the map: a base, a unit, or nothing.
        internal void Select(BaseDefinition selectedBase, Mover selectedMover)
        {
            _base = selectedBase;
            _airfield = _base == null ? null : _base.kind == BaseKind.AirBase ? _base : _sim.State.Definition.ColocatedAirfield(_base);
            _mover = selectedBase == null ? selectedMover : null;
            _salvo = null;
            Reselected();
            Refresh();
        }

        // (0.23) Missiles in flight clicked on the map: shown until something else is picked or they arrive.
        internal void Select(Salvo salvo)
        {
            _base = null;
            _airfield = null;
            _mover = null;
            _salvo = salvo;
            Reselected();
            Refresh();
        }

        // (0.25, audit F12) Another selection: its own fields and buttons (a kept button's command would act on the one before).
        private void Reselected()
        {
            _rtbReview = null;
            Fields.Clear();
            Actions.Clear();
            _stale = true;
        }

        public override void Refresh()
        {
            Set(ref _forcesOpen, _isForcesOpen(), nameof(ForcesOpen));
            Set(ref _weatherOpen, _isWeatherOpen(), nameof(WeatherOpen));
            int signature = SignatureOf();
            if (_stale || signature != _signature)
            {
                _stale = false;
                _signature = signature;
                Rebuilds++;
                Rebuild();
            }
            Set(ref _panelOpen, _base != null && _isPanelOpen(_base), nameof(PanelOpen));
            Set(ref _airOpsOpen, AirOpsIsOpen(), nameof(AirOpsOpen));
            Set(ref _missionOpen, _isMissionOpen(), nameof(MissionOpen));
            Set(ref _detailsOpen, _isDetailsOpen(_mover), nameof(DetailsOpen));
        }

        // --- The signature: every input of what Rebuild shows, nothing allocated -------------------------------------------------------

        private int SignatureOf()
        {
            CampaignState state = _sim.State;
            int minute = Signature.Minute(state.Now);
            if (_base != null)
                return Signature.Mix(BaseSignature(_base), minute);
            if (Core.Intel.ContactMarkers.OnMap(state, _mover))
            {
                int hash = Signature.Mix(Signature.Mix(Signature.Mix(2, _mover.Id), _mover.Name), minute);
                if (!state.IsPlayerSide(_mover.SideId))
                    return ContactSignature(hash, _mover);
                hash = Signature.Mix(Signature.Mix(hash, _orders.OrdersAllowed), Commands(minute));
                hash = Signature.Mix(Signature.Mix(hash, ReferenceEquals(_orders.PickMover, _mover)), _orders.PickVersion);
                return _mover is TaskForce taskForce ? TaskForceSignature(hash, taskForce) : FlightSignature(hash, (Flight)_mover);
            }
            if (_salvo != null && state.Salvos.Contains(_salvo) && Core.Intel.SalvoView.Known(state, _salvo))
            {
                Core.State.Contact seen = _salvo.Sighting;
                return Signature.Mix(Signature.Mix(Signature.Mix(Signature.Mix(3, _salvo.Count), minute), seen?.Identified ?? false), seen == null ? 0 : Signature.Minute(seen.LastSeen));
            }
            return 0;
        }

        // Whether the selection is in the player's command. (In Career, Career.Commands walks the groups with LINQ: asked again only with the
        // selection, his post or the game minute, not on an idle tick.)
        private bool _commands;
        private int _commandsAsked;

        private bool Commands(int minute)
        {
            // ((Tutorial lessons) And the lesson's number: a unit a lesson opens takes orders from then on, Career.MayOrder.)
            int asked = Signature.Mix(Signature.Mix(Signature.Mix(Signature.Mix(5, minute), _mover.Id), _sim.State.Command?.PlayerNodeId ?? 0), Map.LessonMarks.Signature(_sim.State));
            if (_stale || asked != _commandsAsked)
            {
                _commandsAsked = asked;
                _commands = Career.MayOrder(_sim.State, _mover);
            }
            return _commands;
        }

        private int BaseSignature(BaseDefinition b)
        {
            CampaignState state = _sim.State;
            int hash = Signature.Mix(Signature.Mix(1, b.id), state.OwnerOf(b.id));
            hash = Airframes(Airframes(hash, b), _airfield);
            foreach (TaskForce group in state.TaskForces)
                if (group.PortId == b.id && group.Convoy == null)
                    hash = Signature.Mix(Signature.Mix(hash, group.Id), group.Ships.Count);
            return hash;
        }

        private int Airframes(int hash, BaseDefinition b)
        {
            if (b == null)
                return hash;
            foreach (Squadron squadron in _sim.State.Squadrons)
                if (squadron.BaseId == b.id)
                    foreach (Airframe airframe in squadron.Airframes)
                        hash = Signature.Mix(hash, (int)airframe.Status);
            return hash;
        }

        private int ContactSignature(int hash, Mover mover)
        {
            CampaignState state = _sim.State;
            hash = Signature.Mix(hash, mover is TaskForce t ? t.Ships.Count : mover is Flight f ? f.Airframes.Count : 0);
            if (!state.Definition.fogOfWar || !state.IntelOf(state.PlayerSideId).Contacts.TryGetValue(mover.Id, out Core.State.Contact contact))
                return hash;
            return Signature.Mix(Signature.Mix(Signature.Mix(Signature.Mix(hash, contact.Identified), contact.Count), (int)contact.Kind), Signature.Minute(contact.LastSeen));
        }

        private int TaskForceSignature(int hash, TaskForce group)
        {
            CampaignState state = _sim.State;
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, group.Ships.Count), group.AtSea), group.PortId);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, (int)group.Rules), (int)group.Emcon), (int)state.EmconDefault);
            foreach (Hull ship in group.Ships)
            {
                hash = Signature.Mix(Signature.Mix(hash, ship.Id), ship.Fuel, 1000);
                int rounds = 0;
                foreach (KeyValuePair<string, int> ammo in ship.Ammo)
                    rounds += ammo.Value;
                hash = Signature.Mix(hash, rounds);
            }
            // (What a landing ship carries, Invasions.Battalions.)
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, state.Consolidating.Count), state.Fronts.EmptyShips.Count), state.WornLifts.Count);
            hash = Signature.Mix(Signature.Mix(hash, state, group.Mission), state.ReliefStations.Count);
            hash = Signature.Mix(Signature.Mix(hash, group.Convoy?.ToBaseId), (int)Math.Round(Movement.SpeedOf(group)));
            hash = Signature.Mix(Signature.Mix(hash, Movement.HeldByWeather(group)), group.DestinationPortId);
            return Route(hash, group);
        }

        private int FlightSignature(int hash, Flight flight)
        {
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.UnitIni), flight.LoadoutName), flight.Airframes.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.Returning), flight.ReturnReason), flight.LandingBaseId);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.HoldsOverCarrier), flight.CarrierHullId), flight.FuelNm, 1);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.MaxFuelNm, 1), flight.TankerFuelT, 1), flight.SpeedKnots, 1);
            hash = Signature.Mix(Signature.Mix(hash, _sim.State, flight.Mission), _sim.State.ReliefStations.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.Airlift != null), flight.Rebase?.ToId), flight.Rebase?.AtStopId);
            // (Going home: whether a tanker of ours may still be sent to it, the MISSION toggle.)
            if (flight.Returning)
                foreach (Flight other in _sim.State.Flights)
                    hash = Signature.Mix(Signature.Mix(hash, other.Id), other.Returning);
            return Route(hash, flight);
        }

        private static int Route(int hash, Mover mover)
        {
            hash = Signature.Mix(hash, mover.Route);
            if (mover.Route.Count == 0)
                return hash;
            return Signature.Mix(hash, (int)Math.Round(Bearing(mover.Position, mover.Route[0].Point)));
        }

        // --- What is shown --------------------------------------------------------------------------------------------------------------

        private void Rebuild()
        {
            CampaignState state = _sim.State;
            var fields = new List<BarField>();
            var actions = new List<RowCommand>();
            string[] order = null;
            string nation, name, line = null, profile = null;
            _carriers = _base == null && _mover is TaskForce group && state.IsPlayerSide(group.SideId) && group.AtSea && _sim.Deck.Carriers(group).Count > 0 ? group : null;

            if (_base != null)
            {
                string owner = state.OwnerOf(_base.id);
                bool ours = state.IsPlayerSide(owner);
                // (0.25, audit F69) The holder's flag, as the map's marker and the base screen show it.
                nation = state.NationOf(owner, _base.nation);
                name = _base.name;
                fields.Add(Field(null, Kind(_base.kind) + (_airfield != null && _airfield != _base ? $" and {_airfield.name}" : "")));
                if (ours)
                {
                    BaseFields(_base, fields);
                    if (_airfield != null && _airfield != _base)
                        BaseFields(_airfield, fields);
                }
                else
                {
                    fields.Add(Field(null, "Enemy"));
                    // (0.20: what taking it from the sea needs. An air base falls with its port. Its defences: the Intelligence panel.)
                    if (_sim.Invasions.Invadable(_base, state.PlayerSideId))
                        fields.Add(Field("To invade", _sim.Invasions.RequiredText(state.PlayerSideId, _base)));
                }
                order = AtABase;
                AirOpsVisibility = ours && _airfield != null ? Visibility.Visible : Visibility.Collapsed;
                PortVisibility = ours && _base.kind != BaseKind.AirBase ? Visibility.Visible : Visibility.Collapsed;
                DetailsVisibility = Visibility.Collapsed;
            }
            // (0.25, audit F01, F59) A group at sea or in the air; an enemy group under the fog of war while we hold a contact on it,
            // wherever it is now (gone from the sea unbeknown to us, it is still shown as last seen: Core/Intel/ContactMarkers.OnMap),
            // by its contact's name.
            else if (Core.Intel.ContactMarkers.OnMap(state, _mover))
            {
                bool ours = state.IsPlayerSide(_mover.SideId);
                nation = _mover.Nation;
                name = Core.Intel.ContactMarkers.NameOf(state, _mover);
                if (ours && _mover is TaskForce taskForce)
                {
                    line = TaskForceFields(taskForce, fields);
                    profile = taskForce.Ships.Count > 0 ? taskForce.Ships[0].UnitIni : null;
                    order = taskForce.Convoy != null ? ConvoyFields
                        : taskForce.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach or MissionKind.SupplyHarbour ? Landing : AtSea;
                }
                else if (ours && _mover is Flight flight)
                {
                    line = FlightFields(flight, fields, actions);
                    profile = flight.UnitIni;
                    order = InTheAir;
                }
                else
                {
                    ContactFields(_mover, fields, ref nation, ref name);
                    // (With the fog off the bar shows what it knows; under it, a contact shows no class.)
                    if (!state.Definition.fogOfWar)
                        profile = _mover is TaskForce seen && seen.Ships.Count > 0 ? seen.Ships[0].UnitIni : (_mover as Flight)?.UnitIni;
                }
                AirOpsVisibility = _carriers != null ? Visibility.Visible : Visibility.Collapsed;
                PortVisibility = Visibility.Collapsed;
                // (A flight of ours has its panel too.)
                DetailsVisibility = ours ? Visibility.Visible : Visibility.Collapsed;
            }
            // (0.23) As the map shows them (Core/Intel/SalvoView: the enemy's under the fog as a contact on a flight).
            else if (_salvo != null && state.Salvos.Contains(_salvo) && Core.Intel.SalvoView.Of(state, _sim.Catalog, _salvo) is Core.Intel.SalvoView salvo)
            {
                nation = salvo.Nation;
                name = salvo.Title;
                foreach (var (label, value) in salvo.Fields)
                    fields.Add(Field(label, value));
                AirOpsVisibility = PortVisibility = DetailsVisibility = Visibility.Collapsed;
            }
            else
            {
                _salvo = null;
                Visibility = Visibility.Collapsed;
                MissionTip = null;
                return;
            }

            Visibility = Visibility.Visible;
            Name = name;
            Line = line ?? string.Join(" · ", fields.Where(f => f.Label.Length == 0).Select(f => f.Value));
            if (nation != _flagNation || _flag == null)
            {
                _flagNation = nation;
                Flag = _pictures.Flag(nation);
            }
            if (profile != _profileIni)
            {
                _profileIni = profile;
                Profile = profile == null ? null : _pictures.Profile(profile);
            }
            Hint = _base == null && _mover != null && ReferenceEquals(_orders.PickMover, _mover) ? _orders.PickHint : null;

            // (0.25, audit F12) The lists brought up to date in place, so buttons aren't recreated under the mouse: each field kept by
            // its label (its value updated), each button by what it says and does (label, tooltip, greyed).
            List<BarField> bar = Chosen(fields, order);
            for (int i = 0; i < bar.Count; i++)
                bar[i].RuleVisibility = i == 0 ? Visibility.Collapsed : Visibility.Visible;
            Core.Sim.RowSync.Sync(Fields, bar, f => f.Label, f => f.Label, f => f, (row, f) =>
            {
                row.Value = f.Value;
                row.Progress = f.Progress;
                row.Wide = f.Wide;
                row.ValueBrush = f.ValueBrush;
                row.RuleVisibility = f.RuleVisibility;
            });
            Core.Sim.RowSync.Sync(Actions, actions, ActionKey, ActionKey, a => a, null);
            // (0.25, audit F41) Every field whole, one a line: the (i)'s tooltip, for one cut short ("…") or not on the bar.
            FieldsTip = string.Join("\n", fields.Select(f => f.Label.Length == 0 ? f.Value : f.Label + " " + f.Value));
            AirOpsTip = _carriers != null ? "AIR OPS: arm and launch the carrier's fixed-wing aircraft (her helicopters stay aboard)" : "AIR OPS: arm and launch flights from this airfield";
            MissionTip = MissionTipOf();
            MissionVisibility = _missionTip != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // The bar's fields: those of `order` the selection has, in that order (no order: missiles, a contact: its labelled ones), at most
        // MostFields. A port with its airfield has two incomes: the sum on the bar, each in the (i).
        private static List<BarField> Chosen(List<BarField> fields, string[] order)
        {
            var bar = new List<BarField>();
            foreach (BarField field in order == null ? fields.Where(f => f.Label.Length > 0) : order.SelectMany(label => fields.Where(f => f.Label == label).Take(1)))
                if (bar.Count < MostFields)
                    bar.Add(field);
            int place = bar.FindIndex(f => f.Label == "Income");
            if (place >= 0)
                bar[place] = IncomeField(fields.Sum(f => f.Income));
            return bar;
        }

        private static BarField IncomeField(int income) => new BarField { Label = "Income", Value = $"+{income} pts/day", Income = income };

        private void BaseFields(BaseDefinition b, List<BarField> fields)
        {
            CampaignState state = _sim.State;
            if (b.kind == BaseKind.AirBase)
            {
                // (Ours only, 0.22: an enemy squadron or group left at a base taken was counted as ours, an enemy base's too.)
                List<Airframe> all = state.Squadrons.Where(s => s.BaseId == b.id && s.AirliftOf == null && state.IsPlayerSide(s.SideId)).SelectMany(s => s.Airframes).ToList();
                fields.Add(Field("Aircraft", $"{all.Count(a => a.Status != AirframeStatus.Airborne)}"));
                fields.Add(Field("Ready", $"{all.Count(a => a.Status == AirframeStatus.Ready)}"));
                int arming = all.Count(a => a.Status == AirframeStatus.Arming || a.Status == AirframeStatus.Armed);
                if (arming > 0)
                    fields.Add(Field("Arming", $"{arming}"));
                int maintenance = all.Count(a => a.Status == AirframeStatus.Maintenance);
                if (maintenance > 0)
                    fields.Add(Field("Maintenance", $"{maintenance}"));
                fields.Add(Field("Airborne", $"{all.Count(a => a.Status == AirframeStatus.Airborne)}"));
            }
            else
            {
                List<TaskForce> inPort = state.TaskForces.Where(t => t.PortId == b.id && t.Convoy == null && state.IsPlayerSide(t.SideId)).ToList();
                fields.Add(Field("In port", inPort.Count == 0 ? "none" : $"{inPort.Count} task force(s), {inPort.Sum(t => t.Ships.Count)} ships"));
                if (b.shipyard)
                    fields.Add(Field(null, "Shipyard"));
            }
            // (No garrison nor troops ashore since 0.20: the battalions are always aboard their landing ships.)
            fields.Add(IncomeField(b.income));
        }

        // Its fields, every one for the (i); returns its one line: "3 ships · patrol · Tsushima".
        private string TaskForceFields(TaskForce taskForce, List<BarField> fields)
        {
            fields.Add(Field("Ships", $"{taskForce.Ships.Count}"));
            // (0.25, audit F41) What it is about first, its figures after.
            // The battalions its landing ships carry (0.20: part of the ship; a right-click on an enemy port invades it).
            int battalions = _sim.Invasions.Battalions(taskForce);
            // ((1.0.1 package 7, item 1, Battalions aboard) Ours with landing ships: a Battalions field even with none
            // aboard, "0 of 7 · back in 18 h" (Invasions.BattalionsReadout); the enemy's as before.)
            Invasions.LiftReadout lift = _sim.State.IsPlayerSide(taskForce.SideId) ? _sim.Invasions.BattalionsReadout(taskForce) : null;
            if (lift != null)
                fields.Add(Field("Battalions", lift.Bar));
            else if (battalions > 0)
                fields.Add(Field(null, $"{battalions} battalion{(battalions == 1 ? "" : "s")}"));
            // Its standing orders (MISSION panel): the mission, and rules other than the default; while an area is placed, what
            // the click will do.
            if (ReferenceEquals(_orders.PickMover, taskForce))
                fields.Add(Field(null, _orders.PickHint));
            // (An invasion: its hold clock once within reach, Missions.Describe.)
            // (Held back by the base's defences ashore, or the clock stopped by enemy warships near: Describe.)
            string mission = taskForce.Mission != null ? MissionNames.Of(_sim, taskForce) : null;
            // ((1.0.3, C4) A supply harbour: "setting up a supply harbour near Incheon, done 21:40Z (5 h 20 min)"
            // with its unloading's bar under it.)
            if (taskForce.Mission != null)
            {
                BarField field = Field("Mission", taskForce.Mission.Kind is MissionKind.Invade or MissionKind.LandBeach or MissionKind.SupplyHarbour
                    ? _sim.Missions.Describe(taskForce)
                    : mission);
                field.Progress = _sim.Missions.HarbourProgress(taskForce) ?? -1;
                field.Wide = taskForce.Mission.Kind == MissionKind.SupplyHarbour;
                fields.Add(field);
            }
            if (taskForce.Rules != Rules.EngageAll)
                fields.Add(Field("Rules", _orders.RulesText(taskForce.Rules)));
            // ((Rework O2) Its EMCON when Off (its own setting or the side's default; Full, the usual, unsaid as the rules'
            // default is): the MISSION panel shows and sets it.)
            if (_sim.State.IsPlayerSide(taskForce.SideId) && Core.Intel.Emcon.Of(_sim.State, taskForce) == EmconMode.Off)
                fields.Add(Field("EMCON", "Off" + (taskForce.Emcon == EmconSetting.Default ? " (default)" : "")));
            bool nuclear = taskForce.Ships.All(s => _sim.Catalog.Ship(s.UnitIni).Nuclear);
            fields.Add(Field("Fuel", nuclear ? "nuclear" : $"{Logistics.FuelLevel(taskForce):P0}" + (Logistics.OutOfFuel(taskForce) ? " (out)" : "")));
            fields.Add(Field("Ammunition", Kit.Supplies.AmmoText(_sim, taskForce.Ships)));
            if (taskForce.Convoy != null)
                fields.Add(Field("Cargo", CargoText(taskForce.Convoy)));
            // ((Rework C3) "18 kn (heavy seas)" while the weather caps it: Movement.SpeedText.)
            fields.Add(Field("Speed", taskForce.Route.Count > 0 ? Movement.SpeedText(taskForce) : "0 kn"));
            if (taskForce.Route.Count > 0)
            {
                fields.Add(Field("Course", $"{Bearing(taskForce.Position, taskForce.Route[0].Point):000}°"));
                double[] hours = Movement.HoursToRoutePoints(taskForce, _sim.State.Now);
                string destination = taskForce.DestinationPortId != null ? _sim.State.Base(taskForce.DestinationPortId).name : "last waypoint";
                fields.Add(Field("To", $"{destination} {TimeText.At(_sim.State.Now.AddHours(hours[hours.Length - 1]), _sim.State.Now)}"));
                // ((Rework C3: the order panel shows the weather along the route) "Typhoon Kit +18 h to +26 h · worst sea state 9 at
                // +20 h", from the model's forecast along its course: WeatherEffects.RouteOf.)
                if (_sim.Weather.RouteOf(taskForce).Line() is string weather)
                    fields.Add(Field("Weather ahead", weather));
            }
            else
            {
                fields.Add(Field(null, "Holding"));
            }
            var line = new List<string> { taskForce.Ships.Count == 1 ? "1 ship" : $"{taskForce.Ships.Count} ships" };
            if (battalions > 0)
                line.Add(battalions == 1 ? "1 battalion" : $"{battalions} battalions");
            // ((Item 1) Its landing ships with none aboard: "empty".)
            else if (lift != null)
                line.Add("empty");
            if (taskForce.Convoy != null)
                line.Add($"convoy to {_sim.State.Base(taskForce.Convoy.ToBaseId)?.name}");
            else if (mission != null)
                line.Add(LowerFirst(mission));
            else
                line.Add(taskForce.Route.Count > 0 ? "en route" : "holding");
            line.Add(PlaceOf(taskForce.Position));
            return string.Join(" · ", line);
        }

        private static string CargoText(Convoy convoy) =>
            $"{Kit.Supplies.Tonnes(convoy.Cargo.ShipFuelT + convoy.Cargo.JetFuelT)}, {convoy.Cargo.Ammo.Sum(a => a.Value):N0} rounds";

        // An enemy group: what we know of it. Under the fog of war: identified or not, when last seen and how far it may
        // have gone since; unidentified, no name and no flag.
        private void ContactFields(Mover mover, List<BarField> fields, ref string nation, ref string name)
        {
            CampaignState state = _sim.State;
            int count = mover is TaskForce t ? t.Ships.Count : mover is Flight f ? f.Airframes.Count : 0;
            if (!state.Definition.fogOfWar)
            {
                fields.Add(Field(null, "Enemy"));
                fields.Add(Field(mover is Flight ? "Aircraft" : "Ships", $"{count}"));
                return;
            }
            SideIntel intel = state.IntelOf(state.PlayerSideId);
            if (!intel.Contacts.TryGetValue(mover.Id, out Core.State.Contact contact))
                return;
            if (!contact.Identified)
            {
                nation = null;
                name = contact.Kind == ContactKind.Air ? "Unknown aircraft" : contact.Kind == ContactKind.Submarine ? "Submarine contact" : "Unknown surface contact";
            }
            fields.Add(Field(null, contact.Identified ? "Identified" : "Not identified"));
            fields.Add(Field(contact.Kind == ContactKind.Air ? "Aircraft" : "Ships", $"{contact.Count}"));
            // ((Rework O3) Its age as the map's badge and the Intelligence panel's Seen column, in its step's colour: "in sight",
            // "1 h 40 ago", "6 h ago · UNCONFIRMED" (Core/Intel/ContactAge), where it said "now" or the time it was seen.)
            bool now = Core.Intel.ContactAge.InSight(contact, state.Now);
            BarField seen = Field("Seen", Core.Intel.ContactAge.SeenText(contact, state.Now));
            seen.ValueBrush = AgeBrushes.For(Core.Intel.ContactAge.StepOf(contact, state.Now));
            fields.Add(seen);
            if (!now)
                fields.Add(Field("Could be within", $"{contact.UncertaintyNm(state.Now):0} nm"));
        }

        // Its fields, every one for the (i); returns its one line: "2 × F-15C · combat air patrol · East China Sea".
        private string FlightFields(Flight flight, List<BarField> fields, List<RowCommand> actions)
        {
            AircraftSpec spec = _sim.Catalog.Aircraft(flight.UnitIni);
            fields.Add(Field("Aircraft", $"{flight.Airframes.Count} × {spec.DisplayName}"));
            fields.Add(Field("Loadout", flight.LoadoutName));
            // (0.25, audit F41) What it is doing first, its figures after.
            // (0.25, audit F48) A carrier flight launched with no orders: holding off her, following her (Sim/AirOperations.HoldOverCarrier).
            string doing = flight.Returning
                ? $"Returning to {_sim.Air.DestinationOf(flight)?.Name ?? "base"} ({flight.ReturnReason})"
                : flight.Rebase != null ? $"Rebasing {_sim.Rebases.Line(flight)}, unarmed"
                : flight.HoldsOverCarrier && flight.Mission == null ? $"Holding off {_sim.Air.HomeOf(flight)?.Name ?? "her carrier"}, following her, for orders"
                // ((Rework G10))
                : flight.Mission is GroupMission { Kind: MissionKind.FrontSupport, HoldSince: not null } ? "Over the front"
                : flight.Route.Count > 0 ? "En route" : "On station";
            fields.Add(Field(null, doing));
            // Its mission (MISSION panel, 0.19.1); while an area is placed, what the click will do.
            if (ReferenceEquals(_orders.PickMover, flight))
                fields.Add(Field(null, _orders.PickHint));
            string mission = flight.Mission != null ? MissionNames.Of(_sim, flight) : null;
            if (mission != null)
                fields.Add(Field("Mission", mission));
            fields.Add(Field("Fuel", $"{100 * flight.FuelNm / flight.MaxFuelNm:0} % · {flight.FuelNm:N0} nm"));
            // (0.22 R5) A tanker's load for others (Sim/Tankers).
            bool tanker = Tankers.IsTanker(_sim.State.Definition, flight.UnitIni);
            if (tanker)
                fields.Add(Field("Load", Tankers.Describe(flight.TankerFuelT, Tankers.Capacity(_sim.State.Definition, flight.UnitIni))));
            // (0.24: carrier flights on the map) A carrier's flight is from her, and lands aboard her only.
            if (flight.CarrierHullId != 0 && _sim.Deck.HullOf(flight.CarrierHullId, out _) is Hull carrier)
                fields.Add(Field("From", carrier.Name));
            // ((Rework G10) A sortie on a front says which field it is flying from.)
            else if (flight.FrontSupportId != 0 && _sim.State.Base(_sim.State.Squadron(flight.SquadronId)?.BaseId) is BaseDefinition field)
                fields.Add(Field("From", field.name));
            fields.Add(Field("Speed", flight.Route.Count > 0 ? $"{flight.SpeedKnots:0} kn" : $"{spec.LoiterKnots:0} kn"));
            if (flight.Route.Count > 0)
                fields.Add(Field("Course", $"{Bearing(flight.Position, flight.Route[0].Point):000}°"));
            var line = new List<string> { $"{flight.Airframes.Count} × {spec.DisplayName}", LowerFirst(mission != null && !flight.Returning ? (flight.Mission?.Kind == MissionKind.FrontSupport ? mission.Replace(", ", " · ") : mission) : doing), PlaceOf(flight.Position) };
            // ((Rework M1a: orders only inside the command) In Career, RTB only for a flight of the player's command; else whose it is.)
            if (Career.OutsideText(_sim.State, flight) is string outside)
            {
                fields.Add(Field(null, outside));
                line.Add(outside);
            }
            else if (!flight.Returning)
            {
                if (_sim.GuestView || SharedRecovery.OwnsCampaign(_sim))
                {
                    var host = _hostLink?.Invoke();
                    if (_rtbReview?.Current(_sim, flight, host) != true)
                    {
                        // RowSync keeps an unchanged caption. A new mission needs its own RTB command.
                        if (Actions.Count == 1 && Actions[0].Label == "RTB") Actions.RemoveAt(0);
                        _rtbReview = new MissionIntent(_sim, flight, host);
                    }
                }
                var reviewed = _rtbReview;
                actions.Add(new RowCommand("RTB", Command("Return to base", () =>
                {
                    if (reviewed != null && (reviewed != _rtbReview || _mover != flight || flight.Returning ||
                        !_orders.OrdersAllowed || !reviewed.Current(_sim, flight, _hostLink?.Invoke())))
                    {
                        _stale = true;
                        Refresh();
                        Game.Session.GameAlerts.Raise("Flight orders changed. Review the flight before requesting RTB.");
                        return;
                    }
                    // ((Tutorial lessons 7 to 10) RTB opened by a lesson ("order:rtb", by none): else the lesson's line, as any refused click.)
                    if (Career.MayOrder(_sim.State, flight) && Lessons.Refused(_sim.State, Tutorial.LessonGates.Rtb, "RTB") is string locked)
                        Game.Session.GameAlerts.Raise(locked);
                    else if (_sim.GuestView)
                    {
                        if (_sim.Forward("rtb", flight.Id) is string error) Game.Session.GameAlerts.Raise(error);
                    }
                    else if (Career.MayOrder(_sim.State, flight))
                        _sim.Orders.ReturnToBase(flight);
                    Refresh();
                }),
                    flight.CarrierHullId != 0 ? "RTB: return to the carrier and land aboard; weapons not fired go back into her magazine"
                        : "RTB: return to base (its home airfield, or the nearest it can reach); weapons not fired go back into the stocks"));
            }
            return string.Join(" · ", line);
        }

        // Where it is, in the campaign's words: its sea sector ("East China Sea"), else as the battles' messages say it ("40 nm from Sasebo").
        private string PlaceOf(GeoPoint at)
        {
            CampaignState state = _sim.State;
            string sector = state.Sectors?.SectorAt(at);
            return sector != null && state.Definition.sectors.FirstOrDefault(s => s.id == sector)?.name is string name ? name : CampaignLogs.Place(state, at);
        }

        // "Patrol", "Escort TF Lancer 1": "patrol", "escort TF Lancer 1".
        internal static string LowerFirst(string text) =>
            string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);

        private static BarField Field(string label, string value) => new BarField { Label = label ?? "", Value = value };

        // A button as kept: the same while it says and does the same (its command acts on the selection, the same until Select).
        private static string ActionKey(RowCommand action) => $"{action.Label}|{action.ToolTip}|{action.Enabled}";

        private static string Kind(BaseKind kind) => kind switch
        {
            BaseKind.NavalBase => "Naval base",
            BaseKind.AirBase => "Airfield",
            _ => "Port",
        };

        private static double Bearing(GeoPoint from, GeoPoint to)
        {
            double lat1 = from.Lat * Math.PI / 180, lat2 = to.Lat * Math.PI / 180, dLon = (to.Lon - from.Lon) * Math.PI / 180;
            double y = Math.Sin(dLon) * Math.Cos(lat2);
            double x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);
            return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        }
    }
}
