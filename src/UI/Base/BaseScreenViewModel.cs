using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Base
{
    // ((Rework Q2.1, view b1) A ship in port as the Fleet panel's rows: the tick box, the profile 96 x 38 (or its type's letters), the flag,
    // the name, the game's damage pill; class · type, or (a replenishment ship that can't load here) why, in amber; fuel and ammunition with
    // their bars (FleetGauge: amber under 30 %). Kept while she is in port in her group, her figures read again in place.)
    public sealed class BaseShipRow : FleetPictureRow
    {
        private readonly Action _selectionChanged;
        private string _damage = "", _damageLevel = "", _damageTip, _note = "";
        private bool _selected;

        internal BaseShipRow(Action selectionChanged) => _selectionChanged = selectionChanged;

        internal Hull Ship;
        internal TaskForce TaskForce;
        internal bool Nuclear, Unarmed, Replenisher;
        internal DamageLevel Level = (DamageLevel)(-1);
        internal int DamagePercent = -1;

        public string Type { get; internal set; }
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
        // (0.22 R4: a warning if the supply ships won't take from the port) Why she can't load here, on her own row; "" none.
        public string Note
        {
            get => _note;
            internal set
            {
                if (!Set(ref _note, value ?? ""))
                    return;
                OnChanged(nameof(NoteVisibility));
                OnChanged(nameof(TypeVisibility));
            }
        }
        public Visibility NoteVisibility => _note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TypeVisibility => _note.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        public FleetGauge Fuel { get; } = new FleetGauge("fuel");
        public FleetGauge Ammo { get; } = new FleetGauge("ammo");

        public bool Selected
        {
            get => _selected;
            set
            {
                if (Set(ref _selected, value))
                    _selectionChanged?.Invoke();
            }
        }

        // Ticked or not without telling (a whole group ticked at once tells once).
        internal void Tick(bool on) => Set(ref _selected, on, nameof(Selected));
    }

    // ((Rework Q2.1, view b1) One task force in port as a card: its name in a box (plain text for another commander's group in Career), its
    // tick box (all its ships), its one line (ships · supplying h · battalions), Details and Sortie (Cancel sortie while it waits for the sea);
    // a carrier group's wing line ((decks and fields) with each type's open slots, "fly them aboard from a field": Replace lost
    // aircraft gone, the player's carriers refill only from fields);
    // its ships in two columns. Kept while its ships are the same, its texts set again in place.)
    public sealed class TaskForceGroup : Observable
    {
        private readonly CampaignSim _sim;
        private readonly Action _renamed;
        private readonly Action _ticked;
        internal readonly TaskForce TaskForce;

        internal TaskForceGroup(CampaignSim sim, TaskForce taskForce, Action renamed, Action ticked)
        {
            _sim = sim;
            _renamed = renamed;
            _ticked = ticked;
            TaskForce = taskForce;
            _displayedName = _name = taskForce.Name;
        }

        // Renamed as it is typed; an empty name is kept in the box but not applied.
        private string _name, _displayedName;
        public string Name
        {
            get => _name;
            set
            {
                // ((Rework M1a) In Career, a group outside the player's command isn't renamed: its name only shown, CanRename.)
                if (!CanRename)
                    return;
                if (!SharedRenameAllowed) return;
                if (Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim) && _displayedName != TaskForce.Name)
                {
                    _displayedName = TaskForce.Name;
                    Set(ref _name, TaskForce.Name, nameof(Name));
                    Game.Session.GameAlerts.Raise("This group was renamed. Review the new name and try again.");
                    return;
                }
                if (!Set(ref _name, value)) return;
                if (_sim.GuestView)
                {
                    _sim.QueueRename(TaskForce, value, error =>
                    {
                        if (_name != value || !_sim.State.TaskForces.Contains(TaskForce)) return;
                        _displayedName = TaskForce.Name;
                        Set(ref _name, TaskForce.Name, nameof(Name));
                        if (error == null) _renamed();
                    }, _displayedName);
                }
                else if (_sim.Orders.Rename(TaskForce, value) == null)
                {
                    _displayedName = TaskForce.Name;
                    _renamed();
                }
            }
        }

        // (Its name as the state has it now, renamed elsewhere: shown without renaming it again; an empty box being typed in is left alone.)
        // (The box compared trimmed, as Orders.Rename stores the name: "Alpha " in the box is the state's "Alpha", and
        // pushing that back took the space just typed and put the caret at the start of the box, on the next minute of a running clock.)
        internal void NameFromState()
        {
            if (_sim.GuestView && _sim.EditingName(TaskForce.Id)) return;
            bool changed = _displayedName != TaskForce.Name;
            _displayedName = TaskForce.Name;
            if (changed || !string.IsNullOrWhiteSpace(_name) && !string.Equals(_name.Trim(), TaskForce.Name, StringComparison.Ordinal))
                Set(ref _name, TaskForce.Name, nameof(Name));
        }

        // ((Rework M1a)Its name a box for a group of the player's command (Sim/Career.Commands), plain text for another commander's.)
        // ((Tutorial lessons) And one the lessons opened: Career.MayOrder.)
        public bool CanRename => Career.MayOrder(_sim.State, TaskForce);
        private bool SharedRenameAllowed => !_sim.GuestView ||
            Core.Multiplayer.DecisionGuard.RenameGroup(_sim.State, TaskForce.Id) == TaskForce;
        public Visibility NameBoxVisibility => CanRename && SharedRenameAllowed ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NameTextVisibility => CanRename && SharedRenameAllowed ? Visibility.Collapsed : Visibility.Visible;

        // ((Rework Q2.1: "ticking the task force's name selects all its ships", replacing Select all) Ticked when all its ships are.)
        private bool _allSelected;
        public bool AllSelected
        {
            get => _allSelected;
            set
            {
                if (!Set(ref _allSelected, value))
                    return;
                foreach (BaseShipRow ship in Ships)
                    ship.Tick(value);
                _ticked();
            }
        }

        internal void AllFromShips()
        {
            bool all = Ships.Count > 0;
            foreach (BaseShipRow ship in Ships)
                all &= ship.Selected;
            Set(ref _allSelected, all, nameof(AllSelected));
        }

        // ((Q2.1) Its ships in one column or two, by the window's width (BaseScreenViewModel.ViewWidth).)
        private int _shipColumns = 1;
        public int ShipColumns { get => _shipColumns; internal set => Set(ref _shipColumns, value); }

        private string _line = "", _refitLine = "";
        private bool _waitingToSail;
        internal bool WaitingToSail
        {
            get => _waitingToSail;
            set { if (Set(ref _waitingToSail, value)) OnChanged(nameof(SortieText)); }
        }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        // ((View 5) After its line, amber: a ship of it in refit; "" none.)
        public string RefitLine { get => _refitLine; internal set { if (Set(ref _refitLine, value ?? "")) OnChanged(nameof(RefitLineVisibility)); } }
        public Visibility RefitLineVisibility => _refitLine.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<BaseShipRow> Ships { get; } = new ObservableCollection<BaseShipRow>();
        public ICommand SortieCommand { get; internal set; }
        // ((Rework C3) "Cancel sortie" while its order to sail waits for the sea to go down, TaskForce.SailWhenCalm.)
        public string SortieText => WaitingToSail ? "Cancel sortie" : "Sortie";
        public ICommand DetailsCommand { get; internal set; }
        // Its carriers' air wings: the line for every carrier group (its wing and magazine; 0.22), then each type with
        // open slots on a line of its own ((decks and fields) the button "Replace lost aircraft" gone).
        private string _wingText = "";
        private Visibility _wingVisibility = Visibility.Collapsed;
        public string WingText { get => _wingText; internal set => Set(ref _wingText, value); }
        public Visibility WingVisibility { get => _wingVisibility; internal set => Set(ref _wingVisibility, value); }
    }

    // ((Rework Q2.1, view b2) A squadron based here as a row: the profile 130 wide, its flag, its aircraft's type, "14 aircraft · its name", a
    // readiness bar (ready, arming, airborne, maintenance) with the counts, AIR OPS. One row each as the state has them (one per type is Q2.2's).)
    public sealed class SquadronRow : FleetPictureRow
    {
        public const double BarWidth = 300;

        internal int SquadronId;
        private string _line = "", _readiness = "";
        private double _ready, _arming, _airborne, _maintenance;
        public string TypeName { get; internal set; }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        public string Readiness { get => _readiness; internal set => Set(ref _readiness, value); }
        public double ReadyWidth { get => _ready; private set => Set(ref _ready, value); }
        public double ArmingWidth { get => _arming; private set => Set(ref _arming, value); }
        public double AirborneWidth { get => _airborne; private set => Set(ref _airborne, value); }
        public double MaintenanceWidth { get => _maintenance; private set => Set(ref _maintenance, value); }
        public ICommand AirOpsCommand { get; internal set; }
        // ((Rework Q2.2's squadron rule) Its nations' flags, the most-flown first (Core/Sim/Flags.NationsOf), and the nations they show.)
        private List<ImageSource> _flags = new List<ImageSource>();
        public List<ImageSource> Flags { get => _flags; internal set => Set(ref _flags, value); }
        internal List<string> FlagNations;
        // (The shared TableRow's selection: a squadron's row is never picked.)
        public bool Selected => false;

        internal void Bars(int ready, int arming, int airborne, int maintenance)
        {
            double total = Math.Max(1, ready + arming + airborne + maintenance);
            ReadyWidth = BarWidth * ready / total;
            ArmingWidth = BarWidth * arming / total;
            AirborneWidth = BarWidth * airborne / total;
            MaintenanceWidth = BarWidth * maintenance / total;
        }
    }

    // ((Rework Q2.1, view b2) The airlift transports kept here: their profile, "C-141B Starlifter · 4", "3 ready · they fly only as airlifts,
    // on your order", and the way to the Logistics window's Airlifts tab.)
    public sealed class TransportRow : FleetPictureRow
    {
        private string _title = "", _line = "";
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        // (The shared TableRow's selection: never picked.)
        public bool Selected => false;
    }

    // ((Rework Q2.1, view b3) A line of the Base tab's COMING IN: what (LANE, CONVOY, AIRLIFT), which, its detail; the whole line in its tip.)
    public sealed class ComingRow : Observable
    {
        private string _what = "", _detail = "", _tip;
        public string Key { get; internal set; }
        public string What { get => _what; internal set => Set(ref _what, value ?? ""); }
        public string Detail { get => _detail; internal set => Set(ref _detail, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
    }

    // ((Rework Q2.1, views b3 and b4) A figure box (INCOME, ROLE, SHIP FUEL, AVIATION FUEL): its key in caps, the value 17 bold, a sub line, a
    // bar against what it may hold when it has one; its tip.)
    public sealed class StockBox : Observable
    {
        public const double BarWidth = 240;

        private string _value = "", _sub = "", _tip;
        private double _width;
        private bool _short;
        private Visibility _barVisibility = Visibility.Collapsed;
        public string Key { get; internal set; }
        public string Value { get => _value; internal set => Set(ref _value, value ?? ""); }
        public string Sub { get => _sub; internal set => Set(ref _sub, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public double Width { get => _width; private set => Set(ref _width, value); }
        public bool Short { get => _short; private set => Set(ref _short, value); }
        public Visibility BarVisibility { get => _barVisibility; private set => Set(ref _barVisibility, value); }

        // Its bar at `share` of what it may hold (-1: no bar), amber when short (FleetList.ShortPercent).
        internal void Bar(double share)
        {
            BarVisibility = share < 0 ? Visibility.Collapsed : Visibility.Visible;
            Width = share < 0 ? 0 : BarWidth * Math.Min(1, share);
            Short = share >= 0 && FleetList.Percent(share) < FleetList.ShortPercent;
        }
    }

    // ((Rework Q2.1, view b4) A weapon class of the Stocks tab's table: its name, the types the state names in it, the rounds (amber when short
    // by the Logistics rule), its bar of what the base may hold of it (none when it holds none of it by right).)
    // ((Audit L18) Kept while its class is listed, its figures filled again in place: RefreshStocks.)
    public sealed class WeaponRow : Observable
    {
        public const double BarWidth = 200;

        private string _types, _rounds, _capacity, _tip;
        private bool _short;
        private double _width;
        private Visibility _barVisibility;
        public string Name { get; internal set; }
        public string Types { get => _types; internal set => Set(ref _types, value); }
        public string Rounds { get => _rounds; internal set => Set(ref _rounds, value); }
        public bool Short { get => _short; internal set => Set(ref _short, value); }
        public double Width { get => _width; internal set => Set(ref _width, value); }
        public string Capacity { get => _capacity; internal set => Set(ref _capacity, value); }
        public Visibility BarVisibility { get => _barVisibility; internal set => Set(ref _barVisibility, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        // (The shared TableRow's selection: a row of the table is never picked.)
        public bool Selected => false;
    }

    // ((Rework Q2.1) The BASE window: a full window like the strip windows
    // (a StripWindowViewModel under the "strip" key, CampaignUI.OpenBase: one full window at a time), the shared header (the port's ship or the
    // field's plane, the base's name, one line "Naval base · side · +n points a day", KPIs IN PORT / AIRCRAFT / SUPPLY / WEAPONS; the runway and
    // depot chips beside the tabs), the tabs Fleet (ports only) / Air / Base / Stocks / Command with their counts, the base commander in a
    // column on the right of every tab (BaseCommandPanel).
    // - Fleet (b1): each task force in port a card (TaskForceGroup) with its ships as the Fleet panel's rows in two columns; the bar pinned at
    //   the foot: "n ships selected", New task force from selected (sand), "or move to" the task forces in port, Move; the last answer.
    // - Air (b2): the squadrons as rows (SquadronRow), AIR OPS in each and in the heading; the airlift transports kept here.
    // - Base (b3): INCOME and ROLE (its sentence one line, the rest in an (i)); Supply: the bar, "n % of what it may hold", COMING IN (lane,
    //   convoy, airlift), Airlift here and its answer; the berth and refuel rule in the Supply (i).
    // - Stocks (b4): SHIP FUEL and AVIATION FUEL against what it may hold; the weapons by class as a sortable table; Open in Logistics.
    // - Command (b5): BaseCommandPanel.
    // Cut (the red boxes): the tabs' own colours, the 196 x 116 tiles with their 30 px letters, Select all, the Move combo's "New task force"
    // entry, the "Tick ships to..." sentence, the income shown twice, the role sentences, the berth paragraph, "(also in the Logistics panel,
    // Airlifts tab)", "Commander of X", the long Control line, the Reserve's sentence and footnote, "First".
    // Refreshed 4 times a second, paused or not: each part rebuilt only when an integer signature of all its inputs changes (ViewSignature),
    // its time parts on a new clock minute; the walks are plain loops over the state (no LINQ, strings or closures on an idle tick: Builds).
    public sealed class BaseScreenViewModel : ViewModel, IStripPanel
    {
        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly Action<TaskForce> _sortied;
        private int _sortieRequest;
        internal void LeavePortScreen()
        {
            _sortieRequest++;
            _airliftRequest++;
            _messageVersion++;
        }
        // (AIR OPS for a squadron's aircraft type (its unit file): the window put away first, that type preselected.)
        private readonly Action<string> _openAirOps;
        private readonly Action<TaskForce> _details;
        // (Open in Logistics: the Logistics window at this base on its Bases tab, or (true) its Airlifts tab.)
        private readonly Action<BaseDefinition, bool> _openLogistics;
        private readonly string _airfieldId, _colocatedId, _depotId;

        // How many parts were rebuilt (the tests: none on an idle tick) and the last.
        internal int Builds { get; private set; }
        internal string LastBuilt { get; private set; }

        private void Built(string part)
        {
            Builds++;
            LastBuilt = part;
        }

        internal BaseScreenViewModel(CampaignSim sim, BaseDefinition b, IFleetPictures pictures, IAdmiraltyPictures commanders, Action<TaskForce> sortied, Action<string> openAirOps,
            Action<TaskForce> details, Action<BaseDefinition, bool> openLogistics, Func<bool> ordersAllowed = null)
        {
            _sim = sim;
            _pictures = pictures;
            Base = b;
            _sortied = sortied;
            _openAirOps = openAirOps;
            _details = details;
            _openLogistics = openLogistics;
            CampaignState state = sim.State;
            IsPort = b.kind != BaseKind.AirBase;
            _airfieldId = state.Definition.ColocatedAirfield(b)?.id;
            _colocatedId = _airfieldId ?? state.Definition.ColocatedPort(b)?.id;
            _depotId = DepotStrikes.DepotOfPlace(state, b)?.id;

            const string FleetTip = "The ships in port, by task force: form, move, rename and sortie",
                AirTip = "The squadrons based here, AIR OPS, the airlift transports kept here",
                BaseTip = "Its income and role, its supply: the bar, what is coming in, Airlift here",
                StocksTip = "Fuel and weapons held here, against what it may hold",
                DefencesTip = "What stands here and what you can buy for it: SAM sites, radars, batteries, guns",
                RefitsTip = "Ships in port here given other weapons, round by round or by named fit",
                CommandTip = "Its commander's steering: stance, priorities, Call me for, the reserve, the supply settings";
            // (Refits a tab of every port's, left out of the row except at a fleet base: RefitsTab.Hidden, as the Refresh finds it.)
            Tabs = IsPort
                ? new TabStrip(("Fleet", FleetTip), ("Air", AirTip), ("Base", BaseTip), ("Stocks", StocksTip), ("Defences", DefencesTip), ("Refits", RefitsTip), ("Command", CommandTip))
                : new TabStrip(("Air", AirTip), ("Base", BaseTip), ("Stocks", StocksTip), ("Defences", DefencesTip), ("Command", CommandTip));
            int first = IsPort ? 1 : 0;
            // (An airfield has no Fleet tab: a tab of its own never shown, so the view's bindings stay whole.)
            FleetTab = IsPort ? Tabs[0] : new PanelTab { Name = "Fleet" };
            AirTab = Tabs[first];
            BaseTab = Tabs[first + 1];
            StocksTab = Tabs[first + 2];
            DefencesTab = Tabs[first + 3];
            // (An airfield has no Refits tab either: one never shown, as the Fleet tab's above.)
            RefitsTab = IsPort ? Tabs[first + 4] : new PanelTab { Name = "Refits" };
            CommandTab = Tabs[IsPort ? first + 5 : first + 4];
            Tabs.Chosen = () =>
            {
                Message = "";
                if (CommandTab.On)
                    CommandPanel.Changed();
                Refresh();
            };
            Header = new PanelHeader(b.name, IsPort ? StripGlyphs.Ship : BaseGlyphs.Plane,
                BaseScreenList.Context(b.kind, state.Definition.Side(state.OwnerOf(b.id))?.name, b.income), Tabs);
            CommandPanel = new BaseCommandPanel(sim, b, commanders);
            Defences = new BaseDefencesPanel(sim, b, pictures, ordersAllowed ?? (() => true));
            Refits = new BaseRefitsPanel(sim, b, pictures, ordersAllowed ?? (() => true));
            ShowRefitsTab();

            FormCommand = Command("New task force", Form);
            MoveCommand = Command("Move ships", Move);
            DecommissionCommand = Command("Decommission ships", Decommission);
            TransportsCommand = Command("Logistics airlifts", () => _openLogistics?.Invoke(Base, true));
            LogisticsCommand = Command("Open in Logistics", () => _openLogistics?.Invoke(Base, false));
            CommandPanel.LogisticsCommand = LogisticsCommand;
            AirliftCommand = Command("Airlift here", () =>
            {
                // ((Rework M1a) In Career, only to a base of the player's command.)
                string warning = null;
                if (sim.GuestView)
                {
                    var choice = new Core.Multiplayer.Decision { Kind = "airlift", Place = b.id };
                    if (sim.RemoteSeat?.Pending.Blocked(choice.ResourceKey()) == true) return;
                    int request = ++_airliftRequest;
                    AirliftMessage = "Waiting for host.";
                    var error = sim.Decide(choice, result =>
                    {
                        if (request != _airliftRequest) return;
                        _coming.Reset();
                        Refresh();
                        AirliftMessage = result ?? (_airliftKey.StartsWith("p", StringComparison.Ordinal)
                            ? "Transports loading." : "Airlift confirmed.");
                        _airliftMessageFor = _airliftKey;
                    });
                    if (error != null) AirliftMessage = error;
                }
                else
                {
                    string refused = Career.OutsideBaseText(sim.State, b.id) ?? sim.Airlift.Request(sim.State.PlayerSideId, b, out warning);
                    AirliftMessage = refused ?? "Transports loading" + (warning != null ? $". {warning}" : ".");
                }
                _airliftMessageFor = null;
                _coming.Reset();
                Refresh();
                // (Said until the airlift under way here changes: see BuildComing.)
                _airliftMessageFor = _airliftKey;
            });
            ClassSortCommand = Command("Sort weapons", () => SortBy(WeaponSort.Class));
            RoundsSortCommand = Command("Sort weapons", () => SortBy(WeaponSort.Rounds));
            CapacitySortCommand = Command("Sort weapons", () => SortBy(WeaponSort.Capacity));
            Economy.Add(Income);
            Economy.Add(Role);
            FuelBoxes.Add(ShipFuel);
            FuelBoxes.Add(JetFuel);
        }

        internal BaseDefinition Base { get; }
        internal bool IsPort { get; }

        public PanelHeader Header { get; }
        public TabStrip Tabs { get; }
        public PanelTab FleetTab { get; }
        public PanelTab AirTab { get; }
        public PanelTab BaseTab { get; }
        public PanelTab StocksTab { get; }
        // (What stands at the base and what can be bought for it: BaseDefencesPanel.)
        public PanelTab DefencesTab { get; }
        public BaseDefencesPanel Defences { get; }
        // (Ships refitted to another loadout, at a fleet base: BaseRefitsPanel.)
        public PanelTab RefitsTab { get; }
        public BaseRefitsPanel Refits { get; }
        public PanelTab CommandTab { get; }
        public BaseCommandPanel CommandPanel { get; }

        // ((Rework F2b: with a link to change the reserve) Opened from a base commander's notice: at the Command tab.)
        internal void ShowCommandTab()
        {
            Tabs.Choose(CommandTab);
            CommandPanel.Changed();
        }

        // (The last answer to an order of the Fleet tab: formed, moved, sortied, refused; "" none.)
        private string _message = "";
        private int _messageVersion, _shipDraft;
        public string Message
        {
            get => _message;
            private set
            {
                _messageVersion++;
                if (Set(ref _message, value ?? ""))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- The chips beside the tabs ----

        // (0.22, N18) "RUNWAY OUT until 5 Jun 02:00Z" while a strike has put its place's runway out; (Rework N5) "DEPOT OUTPUT
        // −50 % until 5 Jun 02:00Z" while strikes cut the output of the depot here; "" none (each a red chip).
        private string _runway = "", _depotCut = "";
        public string Runway
        {
            get => _runway;
            private set
            {
                if (Set(ref _runway, value ?? ""))
                    OnChanged(nameof(RunwayVisibility));
            }
        }
        public Visibility RunwayVisibility => _runway.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string RunwayTip => $"An air strike put the runway out of action: aircraft here take {BaseStrikes.RunwayFactor:0} times as long to arm and to turn round until then.";
        public string DepotCut
        {
            get => _depotCut;
            private set
            {
                if (Set(ref _depotCut, value ?? ""))
                    OnChanged(nameof(DepotCutVisibility));
            }
        }
        public Visibility DepotCutVisibility => _depotCut.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        public string DepotCutTip => $"Air strikes damaged the depot's port and handling: each cuts what it sends down every lane it feeds by {DepotStrikes.CutPerStrike * 100:0} % "
                                     + $"for {DepotStrikes.CutHours / 24:0} days, {DepotStrikes.CutMost * 100:0} % at most. Its lanes carry that much less until it is repaired.";

        // ---- Fleet (b1) ----

        public ICommand FormCommand { get; }
        public ICommand MoveCommand { get; }
        // ((1.0.1 rq-sell, decommission only) On the ticked ships' bar: "Decommission · +60" (the
        // points their decommissioning gives back, Shipyards.DecommissionPoints), "Sure?" after a first press (the save window's Delete and
        // Overwrite), done on the second; any other tick or order disarms it. Shown while ships are ticked.)
        public ICommand DecommissionCommand { get; }
        private const string SureWord = "Sure?";
        private bool _decommissionArmed;
        private int _decommissionPoints, _ticked;
        public string DecommissionText => _decommissionArmed ? SureWord : $"Decommission · +{_decommissionPoints:N0}";
        public Visibility DecommissionVisibility => _ticked > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.1 rq-sell) Beside the ticked count as drawn where the bar has the room (the window DecommissionInlineFrom wide or more); in a narrower
        // window the row can't hold the count, it and the move part together (the count was cut to nothing at 1100), so it goes on a line of its
        // own under them, at the left.)
        public const double DecommissionInlineFrom = 1300;
        private bool _decommissionInline = true;
        public int DecommissionRow => _decommissionInline ? 0 : 1;
        public int DecommissionColumn => _decommissionInline ? 1 : 0;
        public int DecommissionSpan => _decommissionInline ? 1 : 6;
        public Thickness DecommissionMargin => _decommissionInline ? new Thickness(8, 0, 6, 0) : new Thickness(0, 6, 0, 0);
        public string DecommissionTip =>$"Take the ticked ships out of service for good: {Shipyards.DecommissionShare * 100:0} % of their worth as they are back in points (the empty price plus the weapons aboard, at most the class's Shipyard price). Press twice.";

        private string _reviewedRemoval;

        private void DecommissionChanged(bool armed)
        {
            if (!armed) _reviewedRemoval = null;
            _decommissionArmed = armed;
            OnChanged(nameof(DecommissionText));
            OnChanged(nameof(DecommissionVisibility));
        }

        private void Decommission()
        {
            List<BaseShipRow> ships = Selected();
            if (!CurrentSelection(ships)) { DecommissionChanged(false); return; }
            if (ships.Count == 0)
            {
                Message = "Tick the ships to decommission first.";
                return;
            }
            var pairs = new List<(TaskForce, Hull)>(ships.Count);
            string refused = null;
            foreach (BaseShipRow row in ships)
            {
                pairs.Add((row.TaskForce, row.Ship));
                refused ??= _sim.Shipyards.DecommissionRefused(row.TaskForce, row.Ship);
            }
            if (refused != null)
            {
                DecommissionChanged(false);
                Message = refused;
                return;
            }
            var quote = _sim.Shipyards.QuoteDecommission(pairs);
            string terms = Core.Multiplayer.DecisionGuard.Stamp(quote);
            _decommissionPoints = quote.Sum(item => item.Points);
            if (!_decommissionArmed || _reviewedRemoval != terms)
            {
                string review = _decommissionArmed ? "The terms changed. Review the new quote. " : "";
                _reviewedRemoval = terms;
                // ((1.0.1) Her aircraft aboard are sent ashore: where they go, said before the second press.)
                // ((Package 3) A field's room counting the ships ahead in the batch, as the second press places them.)
                string ashore = _sim.Shipyards.AshoreLine(quote.SelectMany(item => _sim.Shipyards.Destinations(item)));
                string aircraft = ashore == null ? "" : " " + (ships.Count == 1 ? ashore : ashore.Replace("Her aircraft", "Their aircraft"));
                Message = ships.Count == 1
                    ? $"Decommission {ships[0].Ship.Name} for {_decommissionPoints:N0} points: press again (she is gone for good).{aircraft}"
                    : $"Decommission {ships.Count} ships for {_decommissionPoints:N0} points: press again (they are gone for good).{aircraft}";
                var disband = new HashSet<int>();
                var names = new List<string>();
                for (int i = 0; i < quote.Count; i++)
                    if (quote[i].Dissolves && disband.Add(quote[i].Group))
                        names.Add(ships[i].TaskForce.Name);
                string warning = names.Count == 0 ? "" : " This will disband " + string.Join(", ", names) + ".";
                Message = review + Message + warning;
                DecommissionChanged(true);
                return;
            }
            int points = _decommissionPoints;
            if (_sim.GuestView)
            {
                Message = SubmitShips("decommission", ships, expected: _reviewedRemoval);
                DecommissionChanged(false);
                return;
            }
            string error = _sim.Shipyards.Decommission(pairs);
            Message = error ?? (ships.Count == 1 ? $"{ships[0].Ship.Name} decommissioned: {points:N0} points back." : $"{ships.Count} ships decommissioned: {points:N0} points back.");
            DecommissionChanged(false);
            if (error == null)
                Untick(ships);
            Refresh();
        }
        public ObservableCollection<TaskForceGroup> TaskForces { get; } = new ObservableCollection<TaskForceGroup>();
        private Visibility _noShips = Visibility.Collapsed;
        public Visibility NoShipsVisibility { get => _noShips; private set => Set(ref _noShips, value); }
        private string _selection = BaseScreenList.Selection(0);
        public string Selection { get => _selection; private set => Set(ref _selection, value); }
        // Where Move sends the ticked ships: a task force in port (the main action, New task force from selected, makes a new one).
        public ObservableCollection<string> MoveTargets { get; } = new ObservableCollection<string>();
        private int _moveTarget;
        private readonly List<int> _moveIds = new List<int>();
        public int MoveTarget { get => _moveTarget; set => Set(ref _moveTarget, value); }

        // ---- Air (b2) ----

        // (AIR OPS on each squadron's row only, for its type: SquadronRow.AirOpsCommand.)
        public ICommand TransportsCommand { get; }
        public ObservableCollection<SquadronRow> Squadrons { get; } = new ObservableCollection<SquadronRow>();
        public ObservableCollection<TransportRow> Transports { get; } = new ObservableCollection<TransportRow>();
        private string _airLine = "";
        private Visibility _noAircraft = Visibility.Collapsed, _transportsVisibility = Visibility.Collapsed;
        public string AirLine { get => _airLine; private set => Set(ref _airLine, value); }
        public Visibility NoAircraftVisibility { get => _noAircraft; private set => Set(ref _noAircraft, value); }
        public Visibility TransportsVisibility { get => _transportsVisibility; private set => Set(ref _transportsVisibility, value); }

        // ---- The window's width: the ships in one column or two ----

        // ((Q2.1) Two columns of ships only from this width of the window (in the content's units): below it one, so a ship's name
        // and class show whole at the narrowest window and at 150 % UI scale.)
        public const double TwoColumnsFrom = 1500;
        private double _viewWidth;
        private int _shipColumns = 1;
        public int ShipColumns { get => _shipColumns; private set => Set(ref _shipColumns, value); }

        // The window's width now (CampaignUI each tick, from the window's model; the tests their sizes): the cards told when the count changes.
        internal double ViewWidth
        {
            get => _viewWidth;
            set
            {
                _viewWidth = value;
                Defences.Stacked = value < BaseDefencesPanel.StackBelow;
                Refits.Stacked = value < BaseRefitsPanel.StackBelow;
                // ((1.0.1 rq-sell) Decommission in the bar's row from DecommissionInlineFrom; narrower, on a line of its own under it.)
                bool inline = value >= DecommissionInlineFrom;
                if (inline != _decommissionInline)
                {
                    _decommissionInline = inline;
                    OnChanged(nameof(DecommissionRow));
                    OnChanged(nameof(DecommissionColumn));
                    OnChanged(nameof(DecommissionSpan));
                    OnChanged(nameof(DecommissionMargin));
                }
                int columns = value >= TwoColumnsFrom ? 2 : 1;
                if (columns == _shipColumns)
                    return;
                ShipColumns = columns;
                foreach (TaskForceGroup group in TaskForces)
                    group.ShipColumns = columns;
            }
        }

        // ---- Base (b3) ----

        public StockBox Income { get; } = new StockBox { Key = "INCOME" };
        public StockBox Role { get; } = new StockBox { Key = "ROLE" };
        public List<StockBox> Economy { get; } = new List<StockBox>();
        private string _roleLine = "", _roleTip, _stocked = "", _airliftMessage = "";
        private double _stockedShare;
        private Brush _stockedBrush;
        private Visibility _airliftVisibility = Visibility.Collapsed;
        public string RoleLine { get => _roleLine; private set => Set(ref _roleLine, value); }
        public string RoleTip { get => _roleTip; private set => Set(ref _roleTip, value); }
        public Visibility RoleTipVisibility => string.IsNullOrEmpty(_roleTip) ? Visibility.Collapsed : Visibility.Visible;
        // ("Defences: 3 SAM sites (Nike Hercules, Hawk), 1 radar, 3 coastal guns, 3 ground units. Air sight 250 nm.")
        private string _defencesLine = "";
        public string DefencesLine { get => _defencesLine; private set => Set(ref _defencesLine, value); }
        public string Stocked { get => _stocked; private set => Set(ref _stocked, value); }
        // (Its bar's fill: the share 0-1, the bar as wide as its column lets it be.)
        public double StockedShare { get => _stockedShare; private set => Set(ref _stockedShare, value); }
        public Brush StockedBrush { get => _stockedBrush; private set => Set(ref _stockedBrush, value); }
        // (The berth and refuel rule, cut from the tab: the Supply (i).)
        public string SupplyRule => $"Ships in port berth in {Logistics.BerthHours:0} h, then refuel ({Logistics.RefuelHours:0} h from empty) and rearm ({Logistics.HeavyRoundsPerHour} missiles or "
                                    + "torpedoes an hour per ship) from these stocks; a task force's line on the Fleet tab says when it will be ready. Aircraft arm from them too. "
                                    + "The bar: the mean share of each weapon and fuel it holds, against what it may hold.";
        public ObservableCollection<ComingRow> Coming { get; } = new ObservableCollection<ComingRow>();
        public ICommand AirliftCommand { get; }
        public string AirliftMessage { get => _airliftMessage; private set => Set(ref _airliftMessage, value ?? ""); }
        public Visibility AirliftVisibility { get => _airliftVisibility; private set => Set(ref _airliftVisibility, value); }
        public string AirliftTip => "Free: transports fly in the munitions and aviation fuel this base lacks, from the nearest depot in reach with ready transports, unescorted (a danger on the way is told)";

        // ---- Stocks (b4) ----

        public StockBox ShipFuel { get; } = new StockBox { Key = "SHIP FUEL" };
        public StockBox JetFuel { get; } = new StockBox { Key = "AVIATION FUEL" };
        public List<StockBox> FuelBoxes { get; } = new List<StockBox>();
        public ObservableCollection<WeaponRow> Weapons { get; } = new ObservableCollection<WeaponRow>();
        private Visibility _noWeapons = Visibility.Collapsed, _typesVisibility = Visibility.Collapsed;
        public Visibility NoWeaponsVisibility { get => _noWeapons; private set => Set(ref _noWeapons, value); }
        // (The TYPES column only when the state names a weapon in some class: stocks kept by class name none.)
        public Visibility TypesVisibility { get => _typesVisibility; private set => Set(ref _typesVisibility, value); }
        public ICommand LogisticsCommand { get; }
        public ICommand ClassSortCommand { get; }
        public ICommand RoundsSortCommand { get; }
        public ICommand CapacitySortCommand { get; }
        private WeaponSort _sort = WeaponSort.Class;
        private bool _ascending = true;
        public string ClassTag => Tag(WeaponSort.Class);
        public string RoundsTag => Tag(WeaponSort.Rounds);
        public string CapacityTag => Tag(WeaponSort.Capacity);
        private string Tag(WeaponSort sort) => _sort == sort ? (_ascending ? "up" : "down") : null;

        private void SortBy(WeaponSort sort)
        {
            _ascending = _sort != sort || !_ascending;
            _sort = sort;
            OnChanged(nameof(ClassTag));
            OnChanged(nameof(RoundsTag));
            OnChanged(nameof(CapacityTag));
            _stocks.Reset();
            Refresh();
        }

        // ================================================================ Refresh ================================================================

        private readonly ViewSignature _chips = new ViewSignature(), _fleet = new ViewSignature(), _figures = new ViewSignature(), _air = new ViewSignature(),
            _airCounts = new ViewSignature(), _stockGate = new ViewSignature(), _stocks = new ViewSignature(), _coming = new ViewSignature(), _counts = new ViewSignature(),
            _role = new ViewSignature(), _pointsBox = new ViewSignature();
        private BaseStock _capacity;
        private readonly List<TaskForce> _inPort = new List<TaskForce>();
        private readonly List<Squadron> _squadrons = new List<Squadron>(), _fleets = new List<Squadron>();

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            RefreshChips(state);
            RefreshFleet(state, minute);
            RefreshAir(state);
            RefreshPointsBox(state);
            RefreshStocks(state, minute);
            RefreshComing(state, minute);
            // ((Q2.1) The role and "feeds n bases" as the lanes are now: again when they change, or the base's depot does.) ((1.0.3) And
            // when a base changes hands or a fleet's base is picked: the Shipyard role is where new ships join (Shipyards.ShipJoins), asked only then.)
            if (_role.Begin().Add(_sim.Lanes.Version).Add(state.IsDepot(Base)).Add(state.OwnersVersion).Add(state.FleetBasesVersion).Changed())
                BuildRole();
            if (_counts.Begin().Add(_inPort.Count).Add(_squadrons.Count).Changed())
            {
                Built("tab counts");
                if (IsPort)
                    FleetTab.Count = _inPort.Count == 0 ? "" : BaseScreenList.Plural(_inPort.Count, "group", "groups");
                AirTab.Count = _squadrons.Count == 0 ? "" : BaseScreenList.Plural(_squadrons.Count, "squadron", "squadrons");
            }
            if (Defences.Update())
            {
                Built("defences");
                DefencesTab.Count = Defences.TabCount;
                DefencesLine = _sim.Invasions.DefencesLine(Base);
            }
            if (ShowRefitsTab())
                Built("refits");
            if (CommandPanel.Refresh(CommandTab.On))
                Built(CommandPanel.LastBuilt);
        }

        // (The Refits tab: at a port its panel kept up (only its count with another tab on), the tab in the row at a fleet base, the count beside it; on it when it
        // stops being offered, back to the Fleet tab. Whether it was built again.)
        private bool ShowRefitsTab()
        {
            if (!IsPort)
                return false;
            bool built = Refits.Update(RefitsTab.On);
            RefitsTab.Count = Refits.TabCount;
            RefitsTab.Hidden = !Refits.Available;
            if (RefitsTab.Hidden && RefitsTab.On)
                Tabs.Choose(FleetTab);
            return built;
        }

        // (On the Defences tab POINTS takes WEAPONS' place among the four boxes: "—" where nothing can be bought; on
        // the Refits tab too. Off them, WEAPONS again.)
        private void RefreshPointsBox(CampaignState state)
        {
            bool open = (RefitsTab.On ? Refits.ClosedVisibility : Defences.ClosedVisibility) != Visibility.Visible;
            if (!_pointsBox.Begin().Add(DefencesTab.On).Add(RefitsTab.On).Add(open).Add(state.PointsOf(state.PlayerSideId)).Changed())
                return;
            if (DefencesTab.On || RefitsTab.On)
                Header[IsPort ? 3 : 2].Fill("Points", open ? $"{state.PointsOf(state.PlayerSideId):N0}" : "—", "to spend", tip: RefitsTab.On ? "Your points: what refits here are paid with" : "Your points: what the defences here are bought with");
            else
                _stocks.Reset();
        }

        // The runway's and the depot's chips: their ends read in plain loops; the texts made again only when an end or the day changes.
        private void RefreshChips(CampaignState state)
        {
            long runway = 0;
            foreach (string id in new FieldIds(Base.id, _colocatedId))
                if (id != null && state.RunwayDamagedUntil.TryGetValue(id, out DateTime end) && end > state.Now && end.Ticks > runway)
                    runway = end.Ticks;
            long repaired = 0;
            int strikes = 0;
            if (_depotId != null && state.SeaLanes.DepotDamage.TryGetValue(_depotId, out DepotDamage damage))
                foreach (DateTime until in damage.Until)
                    if (until > state.Now)
                    {
                        strikes++;
                        if (until.Ticks > repaired)
                            repaired = until.Ticks;
                    }
            if (!_chips.Begin().Add(runway).Add(repaired).Add(strikes).Add(state.Now.Date.Ticks).Changed())
                return;
            Built("chips");
            Runway = runway > 0 ? BaseStrikes.RunwayChip(state, Base) : "";
            DepotCut = repaired > 0 ? DepotStrikes.Chip(state, Base) : "";
        }

        // (The base and the place beside it, without an array made a tick.)
        private struct FieldIds
        {
            private readonly string _a, _b;
            private int _at;

            public FieldIds(string a, string b)
            {
                _a = a;
                _b = b;
                _at = -1;
            }

            public FieldIds GetEnumerator() => this;
            public string Current => _at == 0 ? _a : _b;
            public bool MoveNext() => ++_at < 2;
        }

        // ---- Fleet ----

        private bool InPortHere(TaskForce t) => t.PortId == Base.id && t.Convoy == null && _sim.State.IsPlayerSide(t.SideId);

        private void RefreshFleet(CampaignState state, long minute)
        {
            if (!IsPort)
                return;
            // Which groups are in port and their ships (their ids): the cards made again only when that changes.
            ViewSignature fleet = _fleet.Begin();
            int portIndex = 0;
            bool differentGroup = false;
            foreach (TaskForce t in state.TaskForces)
            {
                if (!InPortHere(t))
                    continue;
                if (portIndex >= _inPort.Count || _inPort[portIndex] != t) differentGroup = true;
                portIndex++;
                fleet.Add(t.Id).Add(t.Ships.Count);
                foreach (Hull ship in t.Ships)
                    fleet.Add(ship.Id);
            }
            if (fleet.Changed() || differentGroup || portIndex != _inPort.Count)
                BuildCards(state);
            else
            {
                // The guest can receive new hull objects for unchanged IDs.
                // Keep the card, name editor and ticks, and refresh its figures.
                bool replaced = false;
                for (int g = 0; g < TaskForces.Count; g++)
                {
                    var group = TaskForces[g];
                    for (int i = 0; i < group.Ships.Count; i++)
                    {
                        var row = group.Ships[i];
                        var hull = group.TaskForce.Ships[i];
                        if (row.Ship == hull) continue;
                        row.Ship = hull;
                        replaced = true;
                    }
                }
                if (replaced)
                {
                    _figures.Reset();
                    SelectionChanged();
                }
            }
            // Their figures: each ship's fuel, ammunition, damage and cargo, each wing, the stock they supply from, the points in hand (the
            // wing's tip), the groups' names and sortie orders, the clock's minute (berthing, loading).
            ViewSignature figures = _figures.Begin().Add(minute).Add(state.PointsOf(state.PlayerSideId)).Add(StockHash(state.StockOf(Base.id)));
            foreach (TaskForce t in _inPort)
            {
                figures.Add(Text(t.Name)).Add(t.SailWhenCalm).Add(t.InPortSince.Ticks);
                foreach (Hull ship in t.Ships)
                {
                    figures.Add(ship.Fuel, 1000).Add(ship.Damage, 1000).Add(Values(ship.Ammo)).Add(Text(ship.RefitTo)).Add(ship.RefitHoursLeft, 1);
                    if (ship.Cargo != null)
                        figures.Add(ship.Cargo.ShipFuelT, 1).Add(Values(ship.Cargo.Ammo));
                    if (ship.Wing != null)
                        figures.Add(Values(ship.Wing.Aircraft)).Add(ship.Wing.Points, 10).Add(Values(ship.Wing.Stores));
                }
            }
            if (figures.Changed())
                FillFigures();
        }

        private void BuildCards(CampaignState state)
        {
            Built("task forces");
            var selected = new HashSet<int>();
            foreach (TaskForceGroup group in TaskForces)
                foreach (BaseShipRow row in group.Ships)
                    if (row.Selected)
                        selected.Add(row.Ship.Id);
            _inPort.Clear();
            foreach (TaskForce t in state.TaskForces)
                if (InPortHere(t))
                    _inPort.Add(t);
            if (state.Command?.HumanOnly == true && selected.Count > 0)
            {
                var reviewed = TaskForces.Where(g => g.Ships.Any(r => r.Selected));
                if (reviewed.Any(g => !_inPort.Any(t => t.Id == g.TaskForce.Id &&
                    t.Ships.Select(h => h.Id).SequenceEqual(g.Ships.Select(r => r.Ship.Id)))))
                {
                    // A batch is one decision. Never apply the surviving subset or
                    // silently take a selected hull from its new group.
                    selected.Clear();
                    foreach (var group in TaskForces)
                    {
                        foreach (var row in group.Ships) row.Tick(false);
                        group.AllFromShips();
                    }
                    Message = Core.Multiplayer.DecisionGuard.Conflict;
                }
            }
            // (A card kept while its group's ships are the same ones, in order: a group arriving or leaving leaves the others' cards, their name
            // boxes and ticks, as they are; one whose ships changed made again, its ticks carried over by hull.)
            var kept = new Dictionary<TaskForce, TaskForceGroup>();
            foreach (TaskForceGroup group in TaskForces)
                if (SameShips(group))
                    kept[group.TaskForce] = group;
            var cards = new List<TaskForceGroup>(_inPort.Count);
            foreach (TaskForce t in _inPort)
            {
                if (kept.TryGetValue(t, out TaskForceGroup group))
                {
                    cards.Add(group);
                    continue;
                }
                group = Card(t);
                foreach (BaseShipRow row in group.Ships)
                    row.Tick(selected.Contains(row.Ship.Id));
                group.AllFromShips();
                cards.Add(group);
            }
            bool same = cards.Count == TaskForces.Count;
            for (int i = 0; same && i < cards.Count; i++)
                same = cards[i] == TaskForces[i];
            if (!same)
            {
                TaskForces.Clear();
                foreach (TaskForceGroup group in cards)
                    TaskForces.Add(group);
            }
            NoShipsVisibility = _inPort.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateMoveTargets();
            SelectionChanged();
            _figures.Reset();
        }

        private static bool SameShips(TaskForceGroup group)
        {
            List<Hull> ships = group.TaskForce.Ships;
            if (ships.Count != group.Ships.Count)
                return false;
            for (int i = 0; i < ships.Count; i++)
                if (group.Ships[i].Ship != ships[i])
                    return false;
            return true;
        }

        private TaskForceGroup Card(TaskForce taskForce)
        {
            var group = new TaskForceGroup(_sim, taskForce, UpdateMoveTargets, EditSelection) { ShipColumns = ShipColumns };
            foreach (Hull ship in taskForce.Ships)
                group.Ships.Add(ShipRow(taskForce, ship));
            group.DetailsCommand = Command("Task force panel", () => _details(taskForce));
            group.WaitingToSail = taskForce.SailWhenCalm;
            group.SortieCommand = Command("Sortie", () =>
            {
                if ((_sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim)) &&
                    !CurrentCard(group))
                {
                    Refresh();
                    Message = Core.Multiplayer.DecisionGuard.Conflict;
                    return;
                }
                if (_sim.GuestView)
                {
                    if (_sim.RemoteSeat?.Pending.Blocked("sortie/" + taskForce.Id) == true) return;
                    int request = _sortieRequest + 1, feedback = _messageVersion + 1;
                    bool cancel = taskForce.SailWhenCalm;
                    string refused = _sim.Forward(cancel ? "cancel-sortie" : "sortie", taskForce.Id, completed: error =>
                    {
                        if (_sortieRequest != request || _messageVersion != feedback) return;
                        if (error != null) { Message = error; return; }
                        var current = _sim.State.TaskForces.FirstOrDefault(t => t.Id == taskForce.Id && _sim.State.IsPlayerSide(t.SideId));
                        if (current == null) { Message = "Group no longer available."; return; }
                        if (current.AtSea)
                        {
                            Message = "";
                            if (!cancel) _sortied(current);
                        }
                        else Message = current.SailWhenCalm ? "Waiting for calmer seas before sailing." :
                            cancel ? "Sortie cancelled." : "Group still in port. Review its current orders.";
                    });
                    if (refused == null) _sortieRequest = request;
                    Message = refused ?? "Sent to host.";
                    return;
                }
                // ((Rework M1a: orders only inside the command) In Career, only a group of the player's command sorties.)
                // ((Tutorial lessons, the lock in the UI) While the lessons run, its Sortie opens with "sortie:<id>" (lesson 3) before its orders
                // do: the narrower key, Career.OutsideText's lesson clause.)
                if (Career.OutsideText(_sim.State, taskForce, Tutorial.LessonGates.Sortie(taskForce.Id)) is string outside)
                {
                    Message = outside;
                    return;
                }
                // ((Rework C3) Its patrol craft held in by the sea: the order waits, said so, Orders.SortieWhenCalm; while it waits the button
                // cancels it.)
                if (taskForce.SailWhenCalm)
                {
                    Message = _sim.Orders.CancelSailWhenCalm(taskForce);
                    group.WaitingToSail = taskForce.SailWhenCalm;
                    return;
                }
                string error = _sim.Orders.SortieWhenCalm(taskForce);
                group.WaitingToSail = taskForce.SailWhenCalm;
                // ((Rework F1) Under a commander it stays his (no detach); a reserve on a free hand works from where it sails now, not
                // sent back into port: CommandTree.Sortied; one held in by the sea too, its area round its port once it sails.)
                if (error == null || taskForce.SailWhenCalm)
                    _sim.State.Command?.Sortied(_sim.State, taskForce.Id);
                if (error != null)
                    Message = error;
                else
                    _sortied(taskForce);
            });
            return group;
        }

        private BaseShipRow ShipRow(TaskForce taskForce, Hull ship)
        {
            var (abbreviation, _, className) = _pictures.TypeOf(ship.UnitIni);
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            var row = new BaseShipRow(EditSelection)
            {
                Ship = ship,
                TaskForce = taskForce,
                Name = ship.Name,
                Type = string.IsNullOrEmpty(abbreviation) ? className : $"{abbreviation} · {className}",
                Profile = _pictures.Profile(ship.UnitIni),
                Placeholder = string.IsNullOrEmpty(abbreviation) ? spec.TypeAbbr : abbreviation,
                Nuclear = spec.Nuclear,
                Unarmed = spec.Unarmed,
                Replenisher = Replenishment.Carrier(_sim.State.Definition, ship.UnitIni),
            };
            row.Flag = _pictures.Flag(Flags.InBattle(_sim.State, _sim.Catalog, taskForce, ship));
            string ini = ship.UnitIni;
            row.ReferenceCommand = string.IsNullOrEmpty(ini) || !_pictures.HasReference(ini) ? null : Command("Unit reference", () => _pictures.OpenReference(ini));
            return row;
        }

        // The groups' lines, wings and ships' figures (on a change of the figures' signature only), and the IN PORT box.
        private void FillFigures()
        {
            Built("fleet figures");
            int ships = 0, supplying = 0;
            foreach (TaskForceGroup group in TaskForces)
            {
                TaskForce t = group.TaskForce;
                group.NameFromState();
                group.ShipColumns = ShipColumns;
                double hours = _sim.Logistics.HoursToSupply(t);
                ships += t.Ships.Count;
                if (hours > 0)
                    supplying++;
                // ((1.0.1 package 7, item 1) Ours with landing ships: "0 of 7 battalions, back in 18 h".)
                group.Line = BaseScreenList.GroupLine(t.Ships.Count, hours, _sim.Invasions.Battalions(t),
                                                      _sim.State.IsPlayerSide(t.SideId) ? _sim.Invasions.BattalionsReadout(t)?.Card : null,
                                                      hours > 0 ? _sim.Logistics.SupplyState(t) : null);
                group.RefitLine = Core.Sim.Refits.GroupNote(t);
                group.WaitingToSail = t.SailWhenCalm;
                UpdateWing(group);
                foreach (BaseShipRow row in group.Ships)
                    Fill(row);
            }
            // ((Q2.1) A group renamed elsewhere: the Move combo follows.)
            UpdateMoveTargets();
            var (value, sub) = BaseScreenList.InPort(_inPort.Count, ships, supplying);
            Header[0].Fill("In port", value, sub, tip: "Our task forces in port here, their ships, those still refuelling or rearming");
        }

        private void Fill(BaseShipRow row)
        {
            Hull ship = row.Ship;
            row.Fuel.Fill(ship.Fuel, row.Nuclear ? "nuclear" : null);
            if (row.Unarmed)
                row.Ammo.Fill(0, "unarmed");
            else
                row.Ammo.Fill(_sim.Logistics.AmmoLevel(ship));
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
            // (0.22 R4) A replenishment ship that can't load here: why, on her row.
            string why = row.Replenisher ? Replenishment.Waiting(_sim.State, row.TaskForce, ship) : null;
            // ((View 5) A ship in refit: to what, and how long.)
            // ((Custom weapons) A round swap on her own named fit reads as new weapons.)
            row.Note = ship.RefitTo != null ? Core.Sim.Refits.ShipNote(ship, ship.Loadout ?? _sim.Catalog.Ship(ship.UnitIni).DefaultLoadout) : why != null ? $"can't load: {why}" : "";
        }

        // A group's carriers' air wings (0.22, N32: always shown for a carrier, with its magazine): "Wing 18/21 · magazine
        // 40 %" (each carrier's name first when it has more than one), then (decks and fields: the player's carriers refill only
        // from fields) each type with open slots on a line of its own, "F/A-18A 12 · 8 aboard · 4 open: fly them aboard from a field"
        // (DetailsView.OpenLine; open: CarrierWings.LostOf). Before, "· 3 to replace" and Replace lost aircraft, paid at a depot.
        private void UpdateWing(TaskForceGroup group)
        {
            var wings = new List<string>();
            var names = new List<string>();
            var open = new List<string>();
            foreach (Hull ship in group.TaskForce.Ships)
            {
                ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                if (!(CarrierWings.Summary(spec, ship) is string wing))
                    continue;
                wings.Add(wing);
                names.Add(ship.Name);
                List<(string Aircraft, int Count)> aboard = CarrierWings.Aboard(spec, ship);
                foreach (var (type, full) in CarrierWings.Full(spec, ship))
                {
                    int lost = CarrierWings.LostOf(_sim.State, spec, ship, type), on = 0;
                    if (lost <= 0)
                        continue;
                    foreach (var a in aboard)
                        if (a.Aircraft == type)
                            on += a.Count;
                    open.Add(DetailsView.OpenLine(_sim.Catalog.DisplayName(type), full, on, lost));
                }
            }
            group.WingVisibility = wings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (wings.Count == 0)
                return;
            string line;
            if (wings.Count == 1)
                line = "W" + wings[0].Substring(1);
            else
            {
                var parts = new List<string>(wings.Count);
                for (int i = 0; i < wings.Count; i++)
                    parts.Add($"{names[i]}: {wings[i]}");
                line = string.Join("; ", parts);
            }
            group.WingText = open.Count > 0 ? line + "\n" + string.Join("\n", open) : line;
        }

        private List<BaseShipRow> Selected()
        {
            var ships = new List<BaseShipRow>();
            foreach (TaskForceGroup group in TaskForces)
                foreach (BaseShipRow row in group.Ships)
                    if (row.Selected)
                        ships.Add(row);
            return ships;
        }

        // A ship ticked or a group's name ticked: the count, each group's own tick.
        private void EditSelection()
        {
            _shipDraft++;
            SelectionChanged();
        }

        private void SelectionChanged()
        {
            int count = 0, points = 0;
            foreach (TaskForceGroup group in TaskForces)
            {
                foreach (BaseShipRow row in group.Ships)
                    if (row.Selected)
                    {
                        count++;
                        // ((1.0.1 rq-sell) What decommissioning them gives back, counted as they are ticked.)
                        points += _sim.Shipyards.DecommissionPoints(row.Ship, row.TaskForce.SideId);
                    }
                group.AllFromShips();
            }
            Selection = BaseScreenList.Selection(count);
            _ticked = count;
            _decommissionPoints = points;
            DecommissionChanged(false);
        }

        private void UpdateMoveTargets()
        {
            bool shared = _sim.State.Command?.HumanOnly == true;
            bool same = MoveTargets.Count == TaskForces.Count && (!shared || _moveIds.Count == TaskForces.Count);
            for (int i = 0; same && i < TaskForces.Count; i++)
                same = MoveTargets[i] == TaskForces[i].TaskForce.Name &&
                    (!shared || _moveIds[i] == TaskForces[i].TaskForce.Id);
            if (same)
                return;
            int keep = MoveTarget;
            if (shared && _moveIds.Count > 0)
            {
                int id = keep >= 0 && keep < _moveIds.Count ? _moveIds[keep] : -1;
                keep = TaskForces.ToList().FindIndex(g => g.TaskForce.Id == id);
                if (keep < 0 && id >= 0) Message = "The destination left port. Choose another task force.";
            }
            _moveIds.Clear();
            if (shared) _moveIds.AddRange(TaskForces.Select(g => g.TaskForce.Id));
            MoveTargets.Clear();
            foreach (TaskForceGroup group in TaskForces)
                MoveTargets.Add(group.TaskForce.Name);
            MoveTarget = keep >= 0 && keep < MoveTargets.Count ? keep : shared ? -1 : 0;
            OnChanged(nameof(MoveTarget));
        }

        // The ticked ships' places in their groups now (their order may have changed since the row was made).
        private static List<(TaskForce, int)> Places(List<BaseShipRow> ships)
        {
            var places = new List<(TaskForce, int)>(ships.Count);
            foreach (BaseShipRow row in ships)
            {
                int index = row.TaskForce.Ships.IndexOf(row.Ship);
                if (index >= 0)
                    places.Add((row.TaskForce, index));
            }
            return places;
        }

        private string SubmitShips(string kind, List<BaseShipRow> ships, int target = 0, string expected = null)
        {
            if (ships.Any(r => !_sim.State.TaskForces.Contains(r.TaskForce) || !InPortHere(r.TaskForce) ||
                !r.TaskForce.Ships.Contains(r.Ship)))
                return "The fleet changed. Check your selection before sending this order.";
            int feedback = _messageVersion + 1, draft = _shipDraft;
            var selection = ships.Select(row => (Group: row.TaskForce.Id, Hull: row.Ship.Id)).ToArray();
            string refused = _sim.Decide(new Core.Multiplayer.Decision { Kind = kind, Place = Base.id, Target = target, Expected = expected,
                Items = ships.ConvertAll(r => r.Ship.Id).ToArray() }, error =>
            {
                if (feedback != _messageVersion) return;
                if (error == null)
                {
                    Message = kind switch
                    {
                        "form" => "Task force formed.",
                        "transfer" => "Ships transferred.",
                        _ => "Decommissioning confirmed."
                    };
                    return;
                }
                // Restore the whole batch or none. A refused request must
                // never check a ship in another group or rearm removal.
                if (draft == _shipDraft && _ticked == 0 && error != Core.Multiplayer.PendingCommands.Unconfirmed)
                {
                    var rows = TaskForces.SelectMany(t => t.Ships).ToDictionary(r => (r.TaskForce.Id, r.Ship.Id));
                    if (selection.All(key => rows.TryGetValue(key, out var row) &&
                        _sim.State.TaskForces.Contains(row.TaskForce) && InPortHere(row.TaskForce) && row.TaskForce.Ships.Contains(row.Ship)))
                    {
                        foreach (var key in selection) rows[key].Tick(true);
                        SelectionChanged();
                    }
                }
                Message = error;
            });
            if (refused != null) return refused;
            // The next roster can already contain this order before its confirmation arrives.
            // Retire only the submitted batch now so later selections belong to a new draft.
            Untick(ships);
            return "Fleet change sent to the host.";
        }

        private bool CurrentCard(TaskForceGroup card) => card != null && InPortHere(card.TaskForce) &&
            _sim.State.TaskForces.Contains(card.TaskForce) && card.WaitingToSail == card.TaskForce.SailWhenCalm && SameShips(card);

        private bool CurrentSelection(List<BaseShipRow> ships, TaskForceGroup target = null)
        {
            if (!_sim.GuestView && !Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim)) return true;
            if ((target == null || CurrentCard(target)) &&
                ships.Select(r => r.TaskForce).Distinct().All(t => CurrentCard(TaskForces.FirstOrDefault(c => c.TaskForce == t))))
                return true;
            Refresh();
            Message = Core.Multiplayer.DecisionGuard.Conflict;
            return false;
        }

        private void Form()
        {
            List<BaseShipRow> ships = Selected();
            if (!CurrentSelection(ships)) return;
            if (ships.Count == 0)
            {
                Message = "Tick the ships for the new task force first.";
                return;
            }
            // ((Tutorial lessons, the lock in the UI) A new group is an order at the base ("base.orders:<id>"): the lessons' line until opened.)
            if (Lessons.RefusedBase(_sim.State, Base.id) is string shut)
            {
                Message = shut;
                return;
            }
            // ((Rework M1a)In Career, only ships of the player's command, and not from a Captain's own task force (the new group would
            // leave his command: Sim/Career.MaySplit); the new group stays under his command (Career.Adopt).)
            foreach (BaseShipRow row in ships)
                if (!Career.MaySplit(_sim.State, row.TaskForce))
                {
                    // ((Rework M1b) Why, Career.SplitRefused: outside his command, a Captain's own, a task group of three.)
                    Message = Career.SplitRefused(_sim.State, row.TaskForce);
                    return;
                }
                // ((Tutorial lessons, the lock in the UI) Nor from a group the lessons have not opened: their line.)
                else if (Lessons.RefusedUnit(_sim.State, row.TaskForce) is string locked)
                {
                    Message = locked;
                    return;
                }
            TaskForce from = ships[0].TaskForce;
            if (_sim.GuestView) { Message = SubmitShips("form", ships); return; }
            TaskForce formed = _sim.Orders.FormTaskForce(Places(ships), null);
            Career.Adopt(_sim.State, formed, from);
            Message = formed == null ? "Ships can only change task force in the same port." : $"{formed.Name} formed with {formed.Ships.Count} ships.";
            if (formed != null)
                Untick(ships);
            Refresh();
        }

        private void Move()
        {
            List<BaseShipRow> ships = Selected();
            if (ships.Count == 0)
            {
                Message = "Tick the ships to move first.";
                return;
            }
            if (MoveTarget < 0 || MoveTarget >= TaskForces.Count)
            {
                Message = "Pick the task force to move them to.";
                return;
            }
            if (!CurrentSelection(ships, TaskForces[MoveTarget])) return;
            TaskForce to = TaskForces[MoveTarget].TaskForce;
            if (_sim.GuestView) { Message = SubmitShips("transfer", ships, to.Id); return; }
            // ((Rework M1a) In Career, only between groups of the player's command: Sim/Career.MayExchange.)
            TaskForce outside = Career.MayExchange(_sim.State, to, to) ? null : to;
            foreach (BaseShipRow row in ships)
                if (outside == null && !Career.MayExchange(_sim.State, row.TaskForce, to))
                    outside = row.TaskForce;
            // ((Tutorial lessons, the lock in the UI) Nor between groups the lessons have not opened: their line (Lessons.RefusedUnit).)
            // ((Tutorial fixes: the base window's "moving ships" stays refused) Moving ships between groups is an order at
            // the base as a new group is ("base.orders:<id>", Form), opened by no lesson: it was open between two groups the lessons had both
            // opened in one port (Alpha and Charlie at Istanbul from lesson 10).
            string locked = Lessons.RefusedBase(_sim.State, Base.id) ?? Lessons.RefusedUnit(_sim.State, to);
            foreach (BaseShipRow row in ships)
                locked ??= Lessons.RefusedUnit(_sim.State, row.TaskForce);
            string error = locked ?? (outside != null ? Career.OutsideText(_sim.State, outside) ?? Career.OutsideText(_sim.State, to)
                : _sim.Orders.MoveShips(Places(ships), to));
            Message = error ?? $"{BaseScreenList.Plural(ships.Count, "ship", "ships")} moved to {to.Name}.";
            if (error == null)
                Untick(ships);
            Refresh();
        }

        // (The order given: its ships' ticks taken off.)
        private void Untick(List<BaseShipRow> ships)
        {
            foreach (BaseShipRow row in ships)
                row.Tick(false);
            SelectionChanged();
        }

        // ---- Air ----

        // Our squadrons here or at the airfield beside it (shown with it); the airlift fleets kept here apart.
        private bool Here(Squadron s) => (s.BaseId == Base.id || _airfieldId != null && s.BaseId == _airfieldId) && s.Airframes.Count > 0 && _sim.State.IsPlayerSide(s.SideId);

        private void RefreshAir(CampaignState state)
        {
            ViewSignature air = _air.Begin(), counts = _airCounts.Begin();
            foreach (Squadron s in state.Squadrons)
            {
                if (!Here(s))
                    continue;
                air.Add(s.Id).Add(s.AirliftOf != null).Add(Text(s.Name)).Add(Text(s.Airframes[0].UnitIni));
                counts.Add(s.Id);
                foreach (Airframe airframe in s.Airframes)
                    counts.Add((int)airframe.Status);
            }
            if (air.Changed())
                BuildSquadrons(state);
            if (counts.Changed())
                FillSquadrons();
        }

        private void BuildSquadrons(CampaignState state)
        {
            Built("squadrons");
            _squadrons.Clear();
            _fleets.Clear();
            foreach (Squadron s in state.Squadrons)
                if (Here(s))
                    (s.AirliftOf == null ? _squadrons : _fleets).Add(s);
            Squadrons.Clear();
            foreach (Squadron s in _squadrons)
            {
                string ini = s.Airframes[0].UnitIni;
                var (abbreviation, _, _) = _pictures.TypeOf(ini);
                var row = new SquadronRow
                {
                    SquadronId = s.Id,
                    Name = s.Name,
                    TypeName = _sim.Catalog.DisplayName(ini),
                    Profile = _pictures.Profile(ini),
                    Placeholder = string.IsNullOrEmpty(abbreviation) ? "?" : abbreviation,
                    AirOpsCommand = Command("Air operations", () => _openAirOps(ini)),
                };
                row.Flag = _pictures.Flag(Flags.OfSquadron(state, s));
                row.ReferenceCommand = _pictures.HasReference(ini) ? Command("Unit reference", () => _pictures.OpenReference(ini)) : null;
                Squadrons.Add(row);
            }
            Transports.Clear();
            foreach (Squadron s in _fleets)
            {
                string ini = s.Airframes[0].UnitIni;
                var (abbreviation, _, _) = _pictures.TypeOf(ini);
                var row = new TransportRow { Name = s.Name, Profile = _pictures.Profile(ini), Placeholder = string.IsNullOrEmpty(abbreviation) ? "?" : abbreviation };
                row.Flag = _pictures.Flag(Flags.OfSquadron(state, s));
                Transports.Add(row);
            }
            NoAircraftVisibility = _squadrons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TransportsVisibility = _fleets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _airCounts.Reset();
        }

        private static bool SameNations(List<string> a, List<string> b)
        {
            if (a == null || a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }

        private void FillSquadrons()
        {
            Built("squadron counts");
            int total = 0, ready = 0, airborne = 0;
            for (int i = 0; i < _squadrons.Count && i < Squadrons.Count; i++)
            {
                Squadron s = _squadrons[i];
                var (r, arming, up, maintenance) = BaseScreenList.Counts(s);
                total += s.Airframes.Count;
                ready += r;
                airborne += up;
                SquadronRow row = Squadrons[i];
                row.Line = $"{BaseScreenList.Plural(s.Airframes.Count, "aircraft", "aircraft")} · {s.Name}";
                row.Readiness = BaseScreenList.Readiness(r, arming, up, maintenance);
                row.Bars(r, arming, up, maintenance);
                // (Rework Q2.2's squadron rule: a squadron of several nations) Its flags, the most-flown first, made again only when they change.
                List<string> nations = DynamicCampaignMod.Core.Sim.Flags.NationsOf(_sim.State, s);
                if (!SameNations(row.FlagNations, nations))
                {
                    row.FlagNations = nations;
                    var flags = new List<ImageSource>(nations.Count);
                    foreach (string nation in nations)
                        if (_pictures.Flag(nation) is ImageSource flag)
                            flags.Add(flag);
                    row.Flags = flags;
                }
            }
            for (int i = 0; i < _fleets.Count && i < Transports.Count; i++)
            {
                Squadron s = _fleets[i];
                var (r, _, _, _) = BaseScreenList.Counts(s);
                Transports[i].Title = $"{_sim.Catalog.DisplayName(s.Airframes[0].UnitIni)} · {s.Airframes.Count}";
                Transports[i].Line = $"{r} ready · they fly only as airlifts, on your order";
            }
            AirLine = total == 0 ? "" : $"{BaseScreenList.Plural(total, "aircraft", "aircraft")} · {ready} ready · {airborne} airborne";
            var (value, sub) = BaseScreenList.Aircraft(total, ready, airborne);
            Header[IsPort ? 1 : 0].Fill("Aircraft", value, sub, tip: "Our aircraft based here (the airlift transports aside): ready, and in the air");
        }

        // ---- Stocks and supply ----

        private static WeaponRow FillWeapon(WeaponRow row, BaseScreenList.WeaponLine line)
        {
            row.Types = line.Types.Length > 0 ? line.Types : "—";
            row.Rounds = $"{line.Has:N0}";
            row.Short = line.Short;
            row.Width = line.Wanted > 0 ? WeaponRow.BarWidth * line.Share : 0;
            row.BarVisibility = line.Wanted > 0 ? Visibility.Visible : Visibility.Collapsed;
            row.Capacity = line.Wanted > 0 ? $"{FleetList.Percent(line.Share)} %" : "—";
            row.Tip = line.Wanted > 0 ? $"{line.Has:N0} of the {line.Wanted:N0} rounds it may hold" : "It holds none of this class by right";
            return row;
        }

        private void RefreshStocks(CampaignState state, long minute)
        {
            BaseStock stock = state.StockOf(Base.id);
            long hash = StockHash(stock);
            // (What it may hold read again a minute, or as its stock changes.)
            if (_stockGate.Begin().Add(hash).Add(minute).Add(state.FleetBasesVersion).Add(state.OwnersVersion).Changed() || _capacity == null)
                _capacity = _sim.Supply.CapacityOf(Base);
            if (!_stocks.Begin().Add(hash).Add(StockHash(_capacity)).Changed())
                return;
            Built("stocks");
            BaseStock capacity = _capacity;
            ShipFuel.Value = Supplies.Tonnes(stock.ShipFuelT);
            ShipFuel.Sub = capacity.ShipFuelT > 0 ? $"of {capacity.ShipFuelT:N0}" : "it holds none by right";
            ShipFuel.Bar(capacity.ShipFuelT > 0 ? stock.ShipFuelT / capacity.ShipFuelT : -1);
            JetFuel.Value = Supplies.Tonnes(stock.JetFuelT);
            JetFuel.Sub = capacity.JetFuelT > 0 ? $"of {capacity.JetFuelT:N0}" : "it holds none by right";
            JetFuel.Bar(capacity.JetFuelT > 0 ? stock.JetFuelT / capacity.JetFuelT : -1);
            List<BaseScreenList.WeaponLine> lines = BaseScreenList.Weapons(stock, capacity, _sim.Catalog);
            lines.Sort((a, b) => BaseScreenList.Compare(_sort, _ascending, a, b));
            bool types = false;
            BaseScreenList.WeaponLine shortest = null;
            foreach (BaseScreenList.WeaponLine line in lines)
            {
                types |= line.Types.Length > 0;
                if (line.Short && (shortest == null || line.Share < shortest.Share))
                    shortest = line;
            }
            // ((Audit L18) Kept by class and filled again in place (RowSync), not cleared and made anew at each change of the stock: a tooltip
            // open on a row stays.)
            RowSync.Sync(Weapons, lines, r => r.Name, l => l.Name, l => FillWeapon(new WeaponRow { Name = l.Name }, l), (row, l) => FillWeapon(row, l));
            TypesVisibility = types ? Visibility.Visible : Visibility.Collapsed;
            NoWeaponsVisibility = Weapons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            int level = Supplies.Level(stock, capacity);
            Stocked = $"{level} %";
            StockedShare = Math.Max(0, Math.Min(100, level)) / 100.0;
            StockedBrush = Supplies.LevelBrush(level);
            int at = IsPort ? 2 : 1;
            Header[at].Fill("Supply", $"{level} %", "of what it may hold", level < 40, "The mean share of each weapon and fuel it holds, against what it may hold");
            int weapons = LogisticsList.Percent(LogisticsList.WeaponsShare(stock, capacity));
            if (!DefencesTab.On && !RefitsTab.On)
                Header[at + 1].Fill("Weapons", weapons < 0 ? "—" : $"{weapons} %", shortest != null ? $"{shortest.Name} short" : weapons < 0 ? "holds none by right" : "of what it may hold",
                    LogisticsList.IsShort(weapons) || shortest != null, "Its weapons against what it may hold: the mean share of each class (a class under 30 % is short)");
        }

        // A stock's figures as an integer (fuel to the tonne, each weapon's key and count): no string made.
        internal static long StockHash(BaseStock stock)
        {
            if (stock == null)
                return 0;
            long hash = FleetList.Mix(FleetList.Mix(17, (long)Math.Round(stock.ShipFuelT)), (long)Math.Round(stock.JetFuelT));
            foreach (KeyValuePair<string, int> entry in stock.Ammo)
                if (entry.Value > 0)
                    hash ^= FleetList.Mix(Text(entry.Key), entry.Value);
            return hash;
        }

        // A dictionary's counts as an integer (the order doesn't matter).
        internal static int Values(Dictionary<string, int> counts)
        {
            int hash = 0;
            foreach (KeyValuePair<string, int> entry in counts)
                hash ^= unchecked(Text(entry.Key) * 397 + entry.Value * 7919);
            return hash;
        }

        // A text as an integer (a plain loop, the same every run).
        internal static int Text(string text)
        {
            if (text == null)
                return 0;
            int n = 23;
            foreach (char c in text)
                n = unchecked(n * 31 + c);
            return n;
        }

        // ---- Base: the role, COMING IN, Airlift here ----

        private void BuildRole()
        {
            CampaignState state = _sim.State;
            Income.Value = Base.income > 0 ? $"+{Base.income} / day" : "none";
            Income.Sub = Base.income > 0 ? "points, added to your income" : "it earns no points";
            bool depot = state.IsDepot(Base);
            // (A yard of the holder's nations only: one taken from the enemy builds nothing for us, Shipyards.YardsOf.) ((1.0.3, d23-yardicon; the
            // author: "1. Where ships join") Ours: where our new ships really join, as the map's crane badge (Shipyards.ShipJoins: a fleet's base).)
            bool yard = state.IsPlayerSide(state.OwnerOf(Base.id)) ? _sim.Shipyards.ShipJoins(state.OwnerOf(Base.id)).Contains(Base.id)
                : Base.shipyard && Base.side == state.OwnerOf(Base.id);
            Role.Value = depot && yard ? "Depot · Shipyard" : depot ? "Depot" : yard ? "Shipyard" : BaseScreenList.KindName(Base.kind);
            int fed = 0;
            if (depot)
                foreach (SupplyLane lane in _sim.Lanes.Network.LanesOf(state.OwnerOf(Base.id)))
                    if (lane.FromId == Base.id)
                        fed++;
            Role.Sub = depot ? $"feeds {BaseScreenList.Plural(fed, "base", "bases")} by lane" : yard ? "new ships delivered here" : "supplied over its lane";
            // (0.22: whether depots and shipyards are the same thing, where a new ship appears) One line, the rest in the (i).
            RoleLine = depot ? "A depot: it makes fuel and weapons and sends them out over its sea lanes."
                : yard ? "A shipyard: the new ships you buy for its fleet join here."
                : "Supplied over its sea lane from a depot.";
            var tips = new List<string>();
            if (depot)
                tips.Add($"Depot: makes fuel and weapons, and supplies the bases over its sea lanes. Each air strike on it cuts what it sends by {DepotStrikes.CutPerStrike * 100:0} % "
                         + $"({DepotStrikes.CutMost * 100:0} % at most) until repaired.");
            if (yard)
                tips.Add("Shipyard (crane badge): the new ships you buy in the Shipyard panel for the fleet based here join here, new aircraft at the airfield by it; "
                         + "Join at picks the fleet.");
            RoleTip = tips.Count > 0 ? string.Join(" ", tips) : null;
            OnChanged(nameof(RoleTipVisibility));
        }

        // The airlift under way here (its flight or arming flight's id, "" if none) and the one the last answer to Airlift here was given with:
        // once it changes, the answer is cleared.
        private int _airliftRequest;
        private string _airliftKey = "", _airliftMessageFor;

        private readonly ComingRow _lane = new ComingRow { Key = "LANE" }, _convoy = new ComingRow { Key = "CONVOY" }, _airlift = new ComingRow { Key = "AIRLIFT" };

        // COMING IN: read again on a new minute, when the lanes or their limits change, or when a group or flight comes or goes (the convoys and
        // airlifts are among them).
        private void RefreshComing(CampaignState state, long minute)
        {
            string owner = state.OwnerOf(Base.id);
            ViewSignature coming = _coming.Begin().Add(minute).Add(_sim.Flow.Revision)
                .Add(state.FleetBasesVersion).Add(state.OwnersVersion).Add(_sim.Lanes.Version).Add(_sim.Lanes.Revision).Add(state.TaskForces.Count).Add(state.Flights.Count)
                .Add(state.PendingFlights.Count).Add((int)state.PriorityOf(Base.id));
            if (state.SeaLanes.Limits.TryGetValue(Base.id, out SupplyLimits limits) && limits.SideId == owner)
                coming.Add(limits.Weapons, 100).Add(limits.Fuel, 100);
            if (coming.Changed())
                BuildComing(state, owner);
        }

        private void BuildComing(CampaignState state, string owner)
        {
            Built("coming in");
            if (Coming.Count == 0)
            {
                Coming.Add(_lane);
                Coming.Add(_convoy);
                Coming.Add(_airlift);
            }
            // The lane: its depot and its inflow a day, what limits it in the tip (LogisticsReadout.InflowLine).
            if (state.IsDepot(Base))
            {
                _lane.What = "its own output";
                _lane.Detail = "a depot: it supplies the bases over its sea lanes";
                _lane.Tip = null;
            }
            else if (_sim.Flow.RowOf(Base) is LaneFlowRow row)
            {
                _lane.What = $"from {row.From.name}";
                // ((Audit L46) Asking nothing because its depot has nothing to spare is not "nothing needed".)
                _lane.Detail = LogisticsReadout.Starved(row) ? $"{row.From.name} has nothing to spare" : row.AskT < 1 ? "nothing more needed now" : $"about {Lanes.AboutTonnes(LogisticsReadout.InflowOf(row))} a day · quality {row.Quality:0}";
                _lane.Tip = LogisticsReadout.InflowLine(_sim, Base);
            }
            else
            {
                _lane.What = "none";
                _lane.Detail = "no supply lane reaches it";
                _lane.Tip = null;
            }
            // A named convoy on its way here.
            TaskForce convoy = null;
            foreach (TaskForce t in state.TaskForces)
                if (t.Convoy != null && t.SideId == owner && t.AtSea && t.Convoy.Phase == ConvoyPhase.Outbound && (t.Convoy.ToBaseId == Base.id || t.Convoy.ToBaseId == Base.port))
                {
                    convoy = t;
                    break;
                }
            if (convoy != null)
            {
                double[] hours = Movement.HoursToRoutePoints(convoy, state.Now);
                _convoy.What = convoy.Name.Split(':')[0];
                _convoy.Detail = hours.Length > 0 ? $"arrives {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}" : "arriving";
            }
            else
            {
                _convoy.What = "none on the way";
                _convoy.Detail = "";
            }
            // An airlift of ours for this base or the place it serves (its port, or its airfield).
            bool ours = state.IsPlayerSide(owner);
            bool can = ours && _sim.Airlift.HasTransports(owner) && _sim.Airlift.FieldOf(Base, owner) != null;
            Flight flight = null;
            PendingFlight loading = null;
            if (ours)
            {
                foreach (Flight f in state.Flights)
                    if (f.SideId == owner && !f.Returning && ForHere(f.Airlift))
                    {
                        flight = f;
                        break;
                    }
                if (flight == null)
                    foreach (PendingFlight p in state.PendingFlights)
                        if (ForHere(p.Airlift) && state.Squadron(p.SquadronId)?.SideId == owner)
                        {
                            loading = p;
                            break;
                        }
            }
            if (flight != null)
            {
                double[] hours = Movement.HoursToRoutePoints(flight, state.Now);
                _airlift.What = $"to {state.Base(flight.Airlift.ToBaseId)?.name}";
                _airlift.Detail = hours.Length > 0 ? $"arrives {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}" : "arriving";
            }
            else if (loading != null)
            {
                _airlift.What = $"loading at {state.Base(state.Squadron(loading.SquadronId).BaseId)?.name}";
                _airlift.Detail = $"takes off {TimeText.At(loading.ReadyAt, state.Now)}";
            }
            else
            {
                _airlift.What = "none on the way";
                _airlift.Detail = "";
            }
            _airliftKey = flight != null ? $"f{flight.Id}" : loading != null ? $"p{loading.Id}" : "";
            if (_airliftMessageFor != null && _airliftMessageFor != _airliftKey)
            {
                AirliftMessage = "";
                _airliftMessageFor = null;
            }
            AirliftVisibility = can ? Visibility.Visible : Visibility.Collapsed;
        }

        private bool ForHere(AirliftLoad load) => load != null && (load.ToBaseId == Base.id || load.ToBaseId == Base.port || _airfieldId != null && load.ToBaseId == _airfieldId);
    }
}
