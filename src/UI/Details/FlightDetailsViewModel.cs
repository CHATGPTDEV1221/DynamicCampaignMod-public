using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.BottomBar;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Details
{
    // A status line: a label and its value. Kept by key (RowSync).
    public sealed class FlightLine : Observable
    {
        internal string Key;
        private string _label, _value, _tip;
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Value { get => _value; internal set => Set(ref _value, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }

        internal void Take(FlightDetails.Line line)
        {
            Label = line.Label;
            Value = line.Value;
            Tip = line.Tip;
        }
    }

    // A weapon left: its name and "16 / 16"; spent ones greyed.
    public sealed class FlightWeaponRow : Observable
    {
        internal string Key;
        private string _name, _count;
        private double _opacity = 1;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Count { get => _count; internal set => Set(ref _count, value); }
        public double Opacity { get => _opacity; private set => Set(ref _opacity, value); }

        internal void Take(FlightDetails.WeaponLeft weapon)
        {
            Name = weapon.Name;
            Count = weapon.Count;
            Opacity = weapon.Spent ? 0.5 : 1;
        }
    }

    // A row of Land at, as AIR OPS's rebase list; greyed, the reason in the way's place; the chosen one the orange tint and edge. Kept by key, its command made once.
    public sealed class LandAtRow : Observable
    {
        internal string Key;
        private string _name, _nm, _way, _arrives, _there, _tip, _room = "";
        private bool _warned, _thereShort, _reaches = true, _selected, _roomShort;
        // A field's "room 12" or "full" before its stocks, amber when the flight won't fit; none for a carrier (her room is in There).
        public string Room
        {
            get => _room;
            internal set
            {
                if (Set(ref _room, value ?? ""))
                    OnChanged(nameof(RoomVisibility));
            }
        }
        public bool RoomShort { get => _roomShort; internal set => Set(ref _roomShort, value); }
        public Visibility RoomVisibility => _room.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Nm { get => _nm; internal set => Set(ref _nm, value); }
        public string Way { get => _way; internal set => Set(ref _way, value); }
        public string Arrives { get => _arrives; internal set => Set(ref _arrives, value); }
        public string There { get => _there; internal set => Set(ref _there, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public bool Warned { get => _warned; internal set => Set(ref _warned, value); }
        public bool ThereShort { get => _thereShort; internal set => Set(ref _thereShort, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public bool Reaches
        {
            get => _reaches;
            internal set
            {
                if (Set(ref _reaches, value))
                    OnChanged(nameof(Opacity));
            }
        }
        public double Opacity => _reaches ? 1 : 0.5;
        public ICommand Command { get; internal set; }

        internal void Take(FlightDetails.LandChoice choice, bool selected)
        {
            Name = choice.Name;
            Nm = $"{choice.Nm:N0}";
            Way = choice.Way;
            Arrives = choice.Arrives;
            There = choice.There;
            Room = choice.RoomText;
            RoomShort = choice.RoomShort;
            Tip = choice.Tip;
            Warned = choice.Warned;
            ThereShort = choice.ThereShort;
            Reaches = choice.Reaches;
            Selected = selected;
        }
    }

    // The panel of one of our flights in the air, in the task force panel's window and key: its picture, callsign,
    // count and type, one line; MISSION, RTB, Land at..., Show, Follow; its status lines and weapons left; the full-width fuel bar with its bingo tick and words. Land at... swaps the
    // status and weapons for its list, the fuel staying on top. In Career one outside his command opens read-only. What it shows comes from Core/Sim/FlightDetails, tested; the orders
    // from the map's menu rules (IBarOrders: not during a contact's screen, a split or a fast-forward).
    // Refresh runs on the window service's tick, paused or not: everything is rebuilt only when SignatureOf moves (the game minute, the flight's fuel to a mile, its orders): nothing
    // made on an idle tick.
    public sealed class FlightDetailsViewModel : ViewModel, IDetailsPanel
    {
        private const string NoOrdersNow = "No orders now: a contact's screen, a split or a fast-forward is under way.";
        // Land at's rows scroll in an area of their own, the footer always in view: at most this tall, the rest of the panel (header, buttons, fuel, column heads, footer) about ListChrome.
        internal const double MostListHeight = 420, LeastListHeight = 100, ListChrome = 290;

        // (What the docked window shows: DetailsDoor.)
        Mover IDetailsPanel.Unit => Flight;
        bool IDetailsPanel.Gone => Gone;

        private readonly CampaignSim _sim;
        private readonly FlightDetails _details;
        private readonly IBarOrders _orders;
        private readonly Func<double> _maxHeight;
        private readonly Func<Flight, bool> _following;
        private readonly Func<CampaignLink> _hostLink;
        private MissionIntent _rtbReview;

        private int _signature;
        private bool _stale = true;
        // How many times the panel was made anew (a test's count of what an idle tick did).
        internal int Rebuilds;

        internal Flight Flight { get; }

        internal FlightDetailsViewModel(CampaignSim sim, Flight flight, IFleetPictures pictures, IBarOrders orders, Func<double> maxHeight,
                                        Action<Flight> mission, Action<Flight> show, Func<Flight, bool> following, Action<Flight> follow,
                                        Func<CampaignLink> hostLink = null)
        {
            _sim = sim;
            _hostLink = hostLink;
            _details = new FlightDetails(sim);
            _orders = orders;
            _maxHeight = maxHeight;
            _following = following;
            Flight = flight;
            Name = flight.Name;
            Icon = pictures.Profile(flight.UnitIni);
            MissionCommand = Command("Flight panel: MISSION", () =>
            {
                if (!Gone && _orders.OrdersAllowed)
                    mission(Flight);
                Again();
            });
            RtbCommand = ReturnCommand(null);
            LandAtCommand = Command("Flight panel: Land at", ToggleList);
            ShowCommand = Command("Flight panel: Show", () =>
            {
                if (!Gone)
                    show(Flight);
            });
            FollowCommand = Command("Flight panel: Follow", () =>
            {
                if (!Gone)
                    follow(_following(Flight) ? null : Flight);
                Refresh();
            });
            BackCommand = Command("Flight panel: Land at, back", () =>
            {
                CloseList();
                Again();
            });
            LandCommand = Command("Flight panel: LAND AT", Land);
        }

        internal bool Gone => !_sim.State.Flights.Contains(Flight);

        // --- The header ------------------------------------------------------------------------------------------------------------------

        public string Name { get; }
        public ImageSource Icon { get; }
        private string _count, _header, _outside;
        public string Count { get => _count; private set => Set(ref _count, value); }
        public string Header { get => _header; private set => Set(ref _header, value); }
        // The amber line: outside his command in Career.
        public string Outside
        {
            get => _outside;
            private set
            {
                if (Set(ref _outside, value))
                    OnChanged(nameof(OutsideVisibility));
            }
        }
        public Visibility OutsideVisibility => _outside != null ? Visibility.Visible : Visibility.Collapsed;

        // --- The buttons -----------------------------------------------------------------------------------------------------------------

        public ICommand MissionCommand { get; }
        private ICommand _rtbCommand;
        public ICommand RtbCommand { get => _rtbCommand; private set => Set(ref _rtbCommand, value); }
        public ICommand LandAtCommand { get; }
        public ICommand ShowCommand { get; }
        public ICommand FollowCommand { get; }
        private Visibility _missionVisibility = Visibility.Collapsed, _rtbVisibility = Visibility.Collapsed, _landAtVisibility = Visibility.Collapsed;
        private bool _missionEnabled, _rtbEnabled, _landAtEnabled;
        private string _missionTip, _rtbTip, _landAtTip, _followText = "Follow";
        public Visibility MissionVisibility { get => _missionVisibility; private set => Set(ref _missionVisibility, value); }
        public Visibility RtbVisibility { get => _rtbVisibility; private set => Set(ref _rtbVisibility, value); }
        public Visibility LandAtVisibility { get => _landAtVisibility; private set => Set(ref _landAtVisibility, value); }
        public bool MissionEnabled { get => _missionEnabled; private set => Set(ref _missionEnabled, value); }
        public bool RtbEnabled { get => _rtbEnabled; private set => Set(ref _rtbEnabled, value); }
        public bool LandAtEnabled { get => _landAtEnabled; private set => Set(ref _landAtEnabled, value); }
        public string MissionTip { get => _missionTip; private set => Set(ref _missionTip, value); }
        public string RtbTip { get => _rtbTip; private set => Set(ref _rtbTip, value); }
        public string LandAtTip { get => _landAtTip; private set => Set(ref _landAtTip, value); }
        // "Follow" or "Stop following".
        public string FollowText { get => _followText; private set => Set(ref _followText, value); }

        // --- The body --------------------------------------------------------------------------------------------------------------------

        private Visibility _goneVisibility = Visibility.Collapsed, _bodyVisibility = Visibility.Visible;
        public Visibility GoneVisibility { get => _goneVisibility; private set => Set(ref _goneVisibility, value); }
        public Visibility BodyVisibility { get => _bodyVisibility; private set => Set(ref _bodyVisibility, value); }
        public Visibility StatusVisibility => _bodyVisibility == Visibility.Visible && !_listOpen ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ListVisibility => _bodyVisibility == Visibility.Visible && _listOpen ? Visibility.Visible : Visibility.Collapsed;
        private double _contentMaxHeight = 900;
        public double ContentMaxHeight
        {
            get => _contentMaxHeight;
            private set
            {
                if (Set(ref _contentMaxHeight, value))
                    OnChanged(nameof(ListMaxHeight));
            }
        }
        public double ListMaxHeight => Math.Max(LeastListHeight, Math.Min(MostListHeight, _contentMaxHeight - ListChrome));

        public ObservableCollection<FlightLine> Lines { get; } = new ObservableCollection<FlightLine>();
        public ObservableCollection<FlightWeaponRow> Weapons { get; } = new ObservableCollection<FlightWeaponRow>();
        private string _weaponsNote = "", _weaponsLine;
        public string WeaponsNote { get => _weaponsNote; private set => Set(ref _weaponsNote, value); }
        public string WeaponsLine
        {
            get => _weaponsLine;
            private set
            {
                if (Set(ref _weaponsLine, value))
                    OnChanged(nameof(WeaponsLineVisibility));
            }
        }
        public Visibility WeaponsLineVisibility => _weaponsLine != null ? Visibility.Visible : Visibility.Collapsed;

        // --- The fuel --------------------------------------------------------------------------------------------------------------------

        private string _fuelLeft = "", _bingoLead = "", _nowLead = "", _plainLead = "", _fuelRest = "", _fuelUnder = "", _fuelTip;
        private GridLength _fuelFill = new GridLength(0, GridUnitType.Star), _fuelEmpty = new GridLength(1, GridUnitType.Star), _tickBefore = new GridLength(0, GridUnitType.Star), _tickAfter = new GridLength(1, GridUnitType.Star);
        private Visibility _tickVisibility = Visibility.Collapsed, _fuelUnderVisibility = Visibility.Collapsed;
        public string FuelLeft { get => _fuelLeft; private set => Set(ref _fuelLeft, value); }
        // (One of the three leads, each in its own colour: orange, red for Bingo now, white for the states with no figure.)
        public string BingoLead { get => _bingoLead; private set => Set(ref _bingoLead, value); }
        public string NowLead { get => _nowLead; private set => Set(ref _nowLead, value); }
        public string PlainLead { get => _plainLead; private set => Set(ref _plainLead, value); }
        public string FuelRest { get => _fuelRest; private set => Set(ref _fuelRest, value); }
        public string FuelUnder { get => _fuelUnder; private set => Set(ref _fuelUnder, value); }
        public string FuelTip { get => _fuelTip; private set => Set(ref _fuelTip, value); }
        public GridLength FuelFill { get => _fuelFill; private set => Set(ref _fuelFill, value); }
        public GridLength FuelEmpty { get => _fuelEmpty; private set => Set(ref _fuelEmpty, value); }
        public GridLength TickBefore { get => _tickBefore; private set => Set(ref _tickBefore, value); }
        public GridLength TickAfter { get => _tickAfter; private set => Set(ref _tickAfter, value); }
        public Visibility TickVisibility { get => _tickVisibility; private set => Set(ref _tickVisibility, value); }
        public Visibility FuelUnderVisibility { get => _fuelUnderVisibility; private set => Set(ref _fuelUnderVisibility, value); }

        private void ShowFuel(FlightDetails.FuelReading fuel)
        {
            FuelLeft = fuel.Left;
            BingoLead = fuel.State == FlightDetails.FuelState.Bingo ? fuel.Lead : "";
            NowLead = fuel.State == FlightDetails.FuelState.BingoNow ? fuel.Lead : "";
            PlainLead = fuel.State != FlightDetails.FuelState.Bingo && fuel.State != FlightDetails.FuelState.BingoNow ? fuel.Lead : "";
            // (With the list open only the figure: the fuel decides what is in reach, the words have made way.)
            FuelRest = _listOpen ? "" : fuel.Rest;
            FuelUnder = fuel.Under;
            FuelUnderVisibility = !_listOpen && fuel.Under.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            FuelTip = fuel.Tip.Length > 0 ? fuel.Tip : null;
            FuelFill = Star(fuel.Share);
            FuelEmpty = Star(1 - fuel.Share);
            TickVisibility = fuel.Tick >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (fuel.Tick >= 0)
            {
                TickBefore = Star(fuel.Tick);
                TickAfter = Star(1 - fuel.Tick);
            }
        }

        private static GridLength Star(double share) => new GridLength((float)Math.Max(0, Math.Min(1, share)), GridUnitType.Star);

        // --- Land at ---------------------------------------------------------------------------------------------------------------------

        private bool _listOpen;
        private string _landTo;
        private MissionIntent _landing;
        public bool LandAtLit => _listOpen;
        public ICommand BackCommand { get; }
        public ICommand LandCommand { get; }
        public ObservableCollection<LandAtRow> LandRows { get; } = new ObservableCollection<LandAtRow>();
        private string _listHead = "", _footer = "", _landTip, _message = "";
        private bool _footerWarns, _landEnabled;
        public string ListHead { get => _listHead; private set => Set(ref _listHead, value); }
        public string Footer { get => _footer; private set => Set(ref _footer, value); }
        public bool FooterWarns { get => _footerWarns; private set => Set(ref _footerWarns, value); }
        public bool LandEnabled { get => _landEnabled; private set => Set(ref _landEnabled, value); }
        public string LandTip { get => _landTip; private set => Set(ref _landTip, value); }
        // An order refused as it was given.
        public string Message
        {
            get => _message;
            private set
            {
                if (Set(ref _message, value))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // (The field picked won't take it: said, LAND AT stays lit.)
        private string _roomWarning = "";
        public string RoomWarning
        {
            get => _roomWarning;
            private set
            {
                if (Set(ref _roomWarning, value ?? ""))
                    OnChanged(nameof(RoomWarningVisibility));
            }
        }
        public Visibility RoomWarningVisibility => _roomWarning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        private void SetList(bool open)
        {
            _listOpen = open;
            OnChanged(nameof(LandAtLit));
            OnChanged(nameof(StatusVisibility));
            OnChanged(nameof(ListVisibility));
        }

        private void ToggleList()
        {
            if (_listOpen)
                CloseList();
            else if (!Gone && _orders.OrdersAllowed)
            {
                _details.ForgetSlowFacts();
                SetList(true);
            }
            Again();
        }

        private void CloseList()
        {
            SetList(false);
            _landTo = null;
            _landing = null;
            Message = "";
            FooterWarns = false;
            RoomWarning = "";
            RowSync.Sync(LandRows, Array.Empty<FlightDetails.LandChoice>(), r => r.Key, c => c.Key, null, null);
        }

        private void Pick(string key)
        {
            _landTo = key;
            _landing = _sim.GuestView || SharedRecovery.OwnsCampaign(_sim)
                ? new MissionIntent(_sim, Flight, _hostLink?.Invoke()) : null;
            Message = "";
            Again();
        }

        private LandAtRow NewRow(FlightDetails.LandChoice choice)
        {
            string key = choice.Key;
            var row = new LandAtRow { Key = key, Command = Command("Land at: picked", () => Pick(key)) };
            row.Take(choice, key == _landTo);
            return row;
        }

        private void FillList(string count)
        {
            ListHead = $"Land at · {count}";
            List<FlightDetails.LandChoice> choices = _details.Choices(Flight);
            FlightDetails.LandChoice picked = null;
            bool any = false;
            foreach (FlightDetails.LandChoice choice in choices)
            {
                any |= choice.Reaches;
                if (choice.Key == _landTo)
                    picked = choice;
            }
            // (Gone out of reach while chosen: its row greyed, nothing chosen any more.)
            if (picked != null && !picked.Reaches)
                picked = null;
            _landTo = picked?.Key;
            if (picked == null) _landing = null;
            RowSync.Sync(LandRows, choices, r => r.Key, c => c.Key, NewRow, (row, c) => row.Take(c, c.Key == _landTo));
            Footer = picked != null ? _details.Footer(Flight, picked) : any ? "" : Flight.Returning ? "Nothing in reach: it is on its way home." : "Nothing in reach: only RTB is left.";
            FooterWarns = picked?.Carrier != null;
            RoomWarning = picked?.Over;
            LandEnabled = picked != null;
            LandTip = picked != null ? _details.LandTip(Flight, picked) : "Pick a field or a carrier in reach.";
        }

        private void Land()
        {
            if (_landTo == null || Gone || !_orders.OrdersAllowed || !Career.MayOrder(_sim.State, Flight))
                return;
            if (_landing != null && !_landing.Current(_sim, Flight, _hostLink?.Invoke()))
            {
                _landTo = null;
                _landing = null;
                Again();
                Message = "Flight orders changed. Review the flight and pick a landing destination again.";
                return;
            }
            // ((Tutorial lessons 7 to 10) Land at opened by a lesson ("order:landat", by none).)
            string refused = Lessons.Refused(_sim.State, Tutorial.LessonGates.LandAt, "Land at") ??
                (_sim.GuestView ? _sim.Forward("land", Flight.Id, type: _landTo) : _details.Land(Flight, _landTo));
            if (refused != null)
            {
                Message = refused;
                Again();
                return;
            }
            CloseList();
            Again();
        }

        // --- Each tick -------------------------------------------------------------------------------------------------------------------

        private void Again()
        {
            _stale = true;
            Refresh();
        }

        public override void Refresh()
        {
            ContentMaxHeight = _maxHeight();
            if (Gone)
            {
                GoneVisibility = Visibility.Visible;
                if (BodyVisibility != Visibility.Collapsed)
                {
                    BodyVisibility = Visibility.Collapsed;
                    OnChanged(nameof(StatusVisibility));
                    OnChanged(nameof(ListVisibility));
                }
                return;
            }
            FollowText = _following(Flight) ? "Stop following" : "Follow";
            int signature = SignatureOf();
            if (!_stale && signature == _signature)
                return;
            _stale = false;
            _signature = signature;
            Rebuilds++;
            Rebuild();
        }

        // Whether it is in the player's command, and the groups its figures hang on: the carrier it goes home to, the group it covers. (Career.Commands and the hull's search walk
        // the groups: asked again only with his post, the game minute or its orders, not on an idle tick.)
        private bool _commands;
        private int _commandsAsked;
        private TaskForce _homeGroup, _coveredGroup;

        private bool Commands(int minute)
        {
            Flight flight = Flight;
            int asked = Signature.Mix(Signature.Mix(minute, _sim.State.Command?.PlayerNodeId ?? 0), flight.CarrierHullId);
            asked = Signature.Mix(Signature.Mix(Signature.Mix(asked, flight.Returning), flight.LandingBaseId), flight.Route.Count);
            // ((Tutorial lessons) And the lesson's number: orders to it open with its squadron's lesson, Career.MayOrder.)
            asked = Signature.Mix(Signature.Mix(asked, flight.Mission?.TargetId ?? 0), Map.LessonMarks.Signature(_sim.State));
            if (_stale || asked != _commandsAsked)
            {
                _commandsAsked = asked;
                _commands = Career.MayOrder(_sim.State, flight);
                _homeGroup = _sim.Air.DestinationOf(flight)?.Group;
                _coveredGroup = flight.Mission?.Kind == MissionKind.Cover ? _sim.State.Mover(flight.Mission.TargetId) as TaskForce : null;
            }
            return _commands;
        }

        // What a group's sailing puts into the figures: where it is, its whole course, its pace (re-routed while paused: the way home and the rows move with it).
        private static int CourseOf(int hash, TaskForce group)
        {
            if (group == null)
                return hash;
            return Signature.Mix(Signature.Mix(Signature.Mix(hash, group.Position), group.Route), Movement.MapKnots(group), 1);
        }

        // An integer over every input of what is shown, nothing allocated.
        private int SignatureOf()
        {
            CampaignState state = _sim.State;
            Flight flight = Flight;
            int minute = Signature.Minute(state.Now);
            int hash = Signature.Mix(Signature.Mix(minute, _orders.OrdersAllowed), Commands(minute));
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.UnitIni), flight.LoadoutName), flight.Airframes.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.Returning), flight.ReturnReason), flight.LandingBaseId);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.HoldsOverCarrier), flight.CarrierHullId), flight.FuelNm, 1);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.MaxFuelNm, 1), flight.SpeedKnots, 1), flight.Unarmed);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.BingoTankerId), flight.MeetingTankerId), flight.SquadronId);
            hash = Signature.Mix(Signature.Mix(hash, state, flight.Mission), state.ReliefStations.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.Airlift != null), flight.Rebase?.ToId), flight.Rebase?.AtStopId);
            hash = Signature.Mix(Signature.Mix(hash, flight.Rebase?.ToHullId ?? 0), flight.Hops?.AtStopId);
            hash = Signature.Mix(Signature.Mix(hash, flight.Position), flight.AircraftAtTakeOff);
            hash = Signature.Mix(hash, flight.Route);
            hash = CourseOf(CourseOf(hash, _homeGroup), _coveredGroup);
            // (The list's carriers: each of our groups at sea.)
            if (_listOpen)
                foreach (TaskForce group in state.TaskForces)
                    if (group.SideId == flight.SideId && group.AtSea)
                        hash = CourseOf(hash, group);
            foreach (KeyValuePair<string, int> weapon in flight.Weapons)
                hash = Signature.Mix(Signature.Mix(hash, weapon.Key), weapon.Value);
            // (Going home or unarmed: whether a tanker of ours may still be sent to it, the MISSION button.)
            if (flight.Returning || flight.Unarmed)
                foreach (Flight other in state.Flights)
                    hash = Signature.Mix(Signature.Mix(hash, other.Id), other.Returning);
            return hash;
        }

        private void Rebuild()
        {
            FlightDetails.Reading read = _details.Read(Flight, _commands);
            Count = read.Count;
            Header = read.Header;
            Outside = read.Outside;
            Buttons();
            RowSync.Sync(Lines, read.Lines, r => r.Key, l => l.Key, l =>
            {
                var row = new FlightLine { Key = l.Key };
                row.Take(l);
                return row;
            }, (row, l) => row.Take(l));
            RowSync.Sync(Weapons, read.Weapons, r => r.Key, w => w.Key, w =>
            {
                var row = new FlightWeaponRow { Key = w.Key };
                row.Take(w);
                return row;
            }, (row, w) => row.Take(w));
            WeaponsNote = read.WeaponsNote;
            WeaponsLine = read.WeaponsLine;
            ShowFuel(read.Fuel);
            if (_listOpen)
                FillList(read.Count);
        }

        private ICommand ReturnCommand(MissionIntent reviewed) => Command("Flight panel: RTB", () =>
        {
            if (!Gone && _orders.OrdersAllowed && Career.MayOrder(_sim.State, Flight) && !Flight.Returning)
            {
                if ((_sim.GuestView || SharedRecovery.OwnsCampaign(_sim)) &&
                    (reviewed != _rtbReview || reviewed?.Current(_sim, Flight, _hostLink?.Invoke()) != true))
                    Message = "Flight orders changed. Review the flight before requesting RTB.";
                else if (_sim.GuestView) Message = _sim.Forward("rtb", Flight.Id) ?? "";
                else if (Lessons.Refused(_sim.State, Tutorial.LessonGates.Rtb, "RTB") is string locked)
                    Message = locked;
                else
                {
                    if (reviewed != null) Message = "";
                    _sim.Orders.ReturnToBase(Flight);
                }
            }
            Again();
        });

        private void Buttons()
        {
            bool allowed = _orders.OrdersAllowed, inCommand = _commands;
            bool takes = _orders.CanTakeMission(Flight), refuelled = !takes && _orders.CanBeRefuelled(Flight);
            MissionVisibility = inCommand ? Visibility.Visible : Visibility.Collapsed;
            MissionEnabled = takes || refuelled;
            MissionTip = takes ? "MISSION: its missions, refuelling and end the mission (a panel; press again to close it)"
                : refuelled ? "MISSION: refuel from a tanker (it turns to meet the tanker, then goes home)"
                : !allowed ? NoOrdersNow : _sim.Missions.FlightRefused(Flight) ?? "It takes no mission now.";
            RtbVisibility = inCommand && !Flight.Returning ? Visibility.Visible : Visibility.Collapsed;
            RtbEnabled = allowed;
            if (RtbVisibility == Visibility.Visible && allowed && (_sim.GuestView || SharedRecovery.OwnsCampaign(_sim)))
            {
                var host = _hostLink?.Invoke();
                if (_rtbReview?.Current(_sim, Flight, host) != true)
                {
                    _rtbReview = new MissionIntent(_sim, Flight, host);
                    RtbCommand = ReturnCommand(_rtbReview);
                }
            }
            else _rtbReview = null;
            RtbTip = !allowed ? NoOrdersNow : Flight.CarrierHullId != 0 ? "RTB: return to the carrier and land aboard; weapons not fired go back into her magazine"
                : "RTB: return to base (its home airfield, or the nearest it can reach); weapons not fired go back into the stocks";
            bool canLand = inCommand && _details.LandAtRefused(Flight) == null;
            LandAtVisibility = canLand ? Visibility.Visible : Visibility.Collapsed;
            LandAtEnabled = allowed;
            LandAtTip = allowed ? "Land at: send it now to a field of ours or a carrier, direct, on the fuel it has, its reserve kept" : NoOrdersNow;
            if (_listOpen && (!canLand || !allowed))
                CloseList();
        }
    }
}
