using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Units;
using DynamicCampaignMod.UI.Formation;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Details
{
    // One ship of the task force panel: picture, name, class and type, fuel and ammunition (updated in place),
    // and its weapons on demand ("RIM-66E  30 / 34").
    // ((Rework F6b: ships as compact cards that expand for their weapons) A compact card (picture, name, role or station, class and
    // type, crew, fuel and ammunition bars, damage); its arrow (drawn) opens the weapons table, its air group, its load and Ref. Kept by its
    // hull (RowSync).)
    public sealed class ShipDetail : Observable
    {
        internal const double BarWidth = 90;
        private static readonly Geometry Closed = Geometry.Parse("M 0,0 L 6,4 L 0,8 Z"), Open = Geometry.Parse("M 0,0 L 8,0 L 4,6 Z");

        internal Hull Ship;
        public string Name { get; internal set; }
        public string Type { get; internal set; }
        private string _role;
        public string Role
        {
            get => _role;
            internal set
            {
                if (!Set(ref _role, value))
                    return;
                OnChanged(nameof(RoleBeside));
                OnChanged(nameof(RoleAfterType));
            }
        }
        // The aircraft it takes into battle (a carrier's air wing as it is now, 0.22, with its magazine; a helicopter), or null;
        // (0.22) a replenishment ship's load, or null.
        private string _airGroup, _cargo;
        public string AirGroup { get => _airGroup; internal set { if (Set(ref _airGroup, value)) OnChanged(nameof(AirGroupVisibility)); } }
        public Visibility AirGroupVisibility => AirGroup != null ? Visibility.Visible : Visibility.Collapsed;
        public string Cargo { get => _cargo; internal set { if (Set(ref _cargo, value)) OnChanged(nameof(CargoVisibility)); } }
        public Visibility CargoVisibility => Cargo != null ? Visibility.Visible : Visibility.Collapsed;
        // (0.25, Battle AI overhaul, package I) Its crew: "Crew: Seasoned (5 battles) · Veteran at 8 battles" (Sim/CrewSkills); our own
        // ships only (an enemy's experience isn't known).
        private string _crew;
        public string Crew { get => _crew; internal set { if (Set(ref _crew, value)) OnChanged(nameof(CrewVisibility)); } }
        public Visibility CrewVisibility => Crew != null ? Visibility.Visible : Visibility.Collapsed;
        // ((View 5) Its loadout by the game's name, ours and only with a named one; null: none shown. RefitNote, in amber after it: " · in refit to Land Attack, 1 d 2 h left".)
        private string _loadout, _refitNote = "";
        public string Loadout { get => _loadout; internal set { if (Set(ref _loadout, value)) OnChanged(nameof(LoadoutVisibility)); } }
        public string RefitNote { get => _refitNote; internal set => Set(ref _refitNote, value ?? ""); }
        public Visibility LoadoutVisibility => Loadout != null ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G6) A ship lent for an order or operation: its TEMPORARY tag and until when (Admiralty.LoanLine).)
        public string Temporary { get; internal set; }
        public Visibility TemporaryVisibility => Temporary != null ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.1 package 7, item 5, Make flagship) The ship the group's commander sails in: FLAGSHIP after her name, her
        // place in the formation moved to the type line; on the others of the group his flag flies in (Career), Make flagship.)
        private bool _flagship, _canMakeFlagship;
        public bool Flagship
        {
            get => _flagship;
            internal set
            {
                if (!Set(ref _flagship, value))
                    return;
                OnChanged(nameof(FlagshipVisibility));
                OnChanged(nameof(RoleBeside));
                OnChanged(nameof(RoleAfterType));
            }
        }
        public Visibility FlagshipVisibility => _flagship ? Visibility.Visible : Visibility.Collapsed;
        public string RoleBeside => _flagship ? "" : Role;
        public string RoleAfterType => _flagship && !string.IsNullOrEmpty(Role) ? $" · {Role}" : "";
        public bool CanMakeFlagship
        {
            get => _canMakeFlagship;
            internal set
            {
                if (!Set(ref _canMakeFlagship, value))
                    return;
                OnChanged(nameof(MakeFlagshipVisibility));
                OnChanged(nameof(FootVisibility));
            }
        }
        public Visibility MakeFlagshipVisibility => _canMakeFlagship ? Visibility.Visible : Visibility.Collapsed;
        public ICommand MakeFlagshipCommand { get; internal set; }
        // (The card's foot: its damage and Make flagship, one line.)
        public Visibility FootVisibility => _canMakeFlagship || !string.IsNullOrEmpty(_damage) ? Visibility.Visible : Visibility.Collapsed;
        public string Placeholder { get; internal set; }
        public ImageSource Profile { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework F6b) Its card's arrow: open or close it.)
        public ICommand WeaponsCommand { get; internal set; }
        // (0.24.1) The game's unit reference on its class, as the Shipyard's; hidden when the game has no entry for it.
        public ICommand ReferenceCommand { get; internal set; }
        public Visibility ReferenceVisibility { get; internal set; }
        // Merchants have no weapons to list.
        public Visibility WeaponsButtonVisibility { get; internal set; }

        private string _fuel, _ammo;
        private double _fuelLevel, _ammoLevel;
        public string Fuel { get => _fuel; private set => Set(ref _fuel, value); }
        public string Ammo { get => _ammo; private set => Set(ref _ammo, value); }
        public double FuelWidth => DetailsView.Bar(_fuelLevel, BarWidth);
        public double AmmoWidth => DetailsView.Bar(_ammoLevel, BarWidth);
        public double BarTotal => BarWidth;

        private bool _expanded;
        private List<StockRow> _weapons = new List<StockRow>();
        public List<StockRow> Weapons { get => _weapons; private set => Set(ref _weapons, value); }
        // (The open card: its weapons (armed ships), air group, load and Ref.)
        public Visibility ExpandedVisibility => _expanded ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WeaponsVisibility => _expanded && WeaponsButtonVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        public string WeaponsToggle => _expanded ? "Hide" : "Weapons";
        public Geometry ExpandGlyph => _expanded ? Open : Closed;
        public string ExpandTip => _expanded ? "Close its card" : WeaponsButtonVisibility == Visibility.Visible ? "Open its card: its weapons against the full load, its aircraft, Ref" : "Open its card: its load, Ref";

        internal void Toggle()
        {
            _expanded = !_expanded;
            OnChanged(nameof(WeaponsVisibility));
            OnChanged(nameof(ExpandedVisibility));
            OnChanged(nameof(WeaponsToggle));
            OnChanged(nameof(ExpandGlyph));
            OnChanged(nameof(ExpandTip));
        }

        // "Damaged 35 % · 12 kn slower" while it carries battle damage (repaired in port), else nothing.
        private string _damage;
        public string Damage
        {
            get => _damage;
            private set
            {
                if (!Set(ref _damage, value))
                    return;
                OnChanged(nameof(DamageVisibility));
                OnChanged(nameof(FootVisibility));
            }
        }
        public Visibility DamageVisibility => string.IsNullOrEmpty(_damage) ? Visibility.Collapsed : Visibility.Visible;

        internal void Update(string fuel, double fuelLevel, string ammo, double ammoLevel, List<StockRow> weapons, string damage = null)
        {
            Fuel = fuel;
            Ammo = ammo;
            Damage = damage;
            if (Math.Abs(_fuelLevel - fuelLevel) > 1e-4)
            {
                _fuelLevel = fuelLevel;
                OnChanged(nameof(FuelWidth));
            }
            if (Math.Abs(_ammoLevel - ammoLevel) > 1e-4)
            {
                _ammoLevel = ammoLevel;
                OnChanged(nameof(AmmoWidth));
            }
            if (!weapons.Select(w => w.Name + w.Count).SequenceEqual(_weapons.Select(w => w.Name + w.Count)))
                Weapons = weapons;
        }
    }

    // ((Rework F6b) One of the panel's sections down the left (Overview, Ships · N, Air wing, Supply and damage, Commander): the one shown
    // outlined in the game's orange, as the MISSION panel's kinds. Kept by key (RowSync).)
    public sealed class DetailSection : Observable
    {
        internal string Key;
        private string _title;
        private bool _selected;
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand Command { get; internal set; }
    }

    // ((Rework F6b) A label and its value ("Where", "In the Tsushima sector, 7th Fleet North"); a line of the Overview, Air wing, Supply and
    // Commander sections. Kept by key (RowSync), its texts set in place.)
    public sealed class DetailLine : Observable
    {
        internal string Key;
        private string _label, _value, _tip, _lead = "";
        private bool _strong;
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Value { get => _value; internal set => Set(ref _value, value); }
        // ((Rework G6) What comes before the value in the game's orange: "Until 14:30Z" on the Overview's air cover line.)
        public string Lead { get => _lead; internal set => Set(ref _lead, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        // (A heading line: a carrier's name, bold.)
        public bool Strong { get => _strong; internal set => Set(ref _strong, value); }

        internal static void Take(DetailLine row, DetailLine now)
        {
            row.Label = now.Label;
            row.Value = now.Value;
            row.Lead = now.Lead;
            row.Tip = now.Tip;
            row.Strong = now.Strong;
        }
    }

    // The task force panel (select a task force and press DETAILS, or double-click it; Details in the Fleet
    // panel and on the base screen): where it is and what it is doing, fuel, ammunition and supply, then each
    // ship with its picture, fuel and ammunition, and every weapon aboard against its full load. Formation opens
    // the formation editor; Show centres the map on it (or opens its port's base screen).
    // (Rework F6b: the DETAILS panel reworked in the MISSION panel's style,
    // the commanders and Career mode are meant to make the simulation alive) On top its commander's header (the shared
    // CommanderHeader.xaml: portrait, name, rank, grade, traits, Relieve, Direct control), then the unit header (picture, name
    // renamable, ship count, its one line, its control light, MISSION, AIR OPS, Escort stations, Show, Follow), then its sections on the left
    // (Core/Sim/DetailsView) and the one chosen on the right: Overview (where, sector and fleet, mission, speed and weather, fuel and
    // weapons bars, supplied from, air wing, known threats near it; the rules of engagement only in MISSION: M1f), Ships (compact cards that open for their weapons),
    // Air wing (carriers: each type ready, arming, airborne and full, the magazine, AIR OPS; a type of ours with open slots
    // "· 4 open: fly them aboard from a field", Replace lost aircraft gone for the player), Supply and damage (days at
    // sea, the ports that can take it with their distance, its replenishment ships, damage and repairs) and Commander (their career; the
    // steering stays in the MISSION panel). Rows kept in place (RowSync).
    public sealed class TaskForceDetailsViewModel : ViewModel, IDetailsPanel
    {
        // (What the docked window shows: DetailsDoor.)
        Mover IDetailsPanel.Unit => TaskForce;
        bool IDetailsPanel.Gone => Gone;

        private readonly CampaignSim _sim;
        private readonly Action<TaskForce> _formation, _show;

        internal TaskForceDetailsViewModel(CampaignSim sim, TaskForce taskForce, Action<TaskForce> formation, Action<TaskForce> show,
                                           Func<TaskForce, bool> following, Action<TaskForce> follow, Action<TaskForce> airOps)
        {
            _sim = sim;
            TaskForce = taskForce;
            _name = _applied = taskForce.Name;
            _formation = formation;
            _show = show;
            _following = following;
            FormationCommand = Command("Formation", () => _formation(TaskForce));
            ShowCommand = Command("Show", () => _show(TaskForce));
            // (0.25: its own draggable panel, like AIR OPS) The MISSION panel for this group, or closed if it shows it.
            MissionCommand = Command("Mission", () =>
            {
                // ((Tutorial lessons) A group the lessons have not opened: their line, the panel not opened.)
                if (Lessons.RefusedUnit(_sim.State, TaskForce) is string locked)
                    Game.Session.GameAlerts.Raise(locked);
                else
                    Map.OrdersMenu.MissionPanelRequested?.Invoke(TaskForce);
            });
            AirOpsCommand = Command("Air ops", () => airOps(TaskForce));
            // ((1.0.1 rq-speed) The three telegraph steps under the Speed line, their knots set at each refresh (FillSpeedSteps).)
            foreach (SpeedStep step in SpeedStepOrder)
                SpeedSteps.Add(new SwitchChoice(step.ToString(), Command($"Speed {step}", () =>
                {
                    if (Core.Multiplayer.MapOrders.SetShownSpeed(_sim, TaskForce, _shownSpeed, step) is string refused)
                        Game.Session.GameAlerts.Raise(refused);
                    Refresh();
                }), SpeedStepTip(step)));
            FollowCommand = Command("Follow", () =>
            {
                follow(_following(TaskForce) ? null : TaskForce);
                Refresh();
            });
            ReleaseCommand = Command("Details release to commander", () =>
            {
                if (Node is CommandNode node)
                    Guard(() =>
                    {
                        _sim.State.Command.ReturnToAutomatic(node);
                        _sim.State.Command.Sync(_sim.State);
                    });
                Refresh();
            });
            // ((Rework F6b) Its commander's card, as in the MISSION panel.)
            Card = new UI.Command.CommanderCardViewModel(sim, () => Node, Refresh);
            AirCover = new AirCoverAsk(sim, taskForce);
            GroupHelp = new GroupHelpAsk(sim, taskForce, file => UnitImages.Portrait(file));
        }

        // ((Rework G6) Ask for air cover, from Captain up.)
        public AirCoverAsk AirCover { get; }
        // ((Rework G9-6) Ask for a group, from any post with a superior.)
        public GroupHelpAsk GroupHelp { get; }

        private readonly Func<TaskForce, bool> _following;
        public ICommand FollowCommand { get; }
        private string _followText;
        // "Follow" (the map keeps centred on it) or "Stop following"; at sea only.
        public string FollowText { get => _followText; private set => Set(ref _followText, value); }
        // (0.25, audit F01) Ours only, as the escort stations (FormationVisibility): the panel is the player's groups' (CampaignUI
        // opens no other), these guard it all the same.
        public Visibility FollowVisibility => TaskForce.AtSea && _sim.State.IsPlayerSide(TaskForce.SideId) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FormationVisibility => InCommand && (TaskForce.Convoy == null ||
            !_sim.GuestView && !Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim) ||
            Core.Multiplayer.MapOrders.ConvoyFormation(_sim, TaskForce)) ? Visibility.Visible : Visibility.Collapsed;

        // ((Rework M1a) Its orders (escort stations, air ops, rules, its name, its commander's switch) only for one of the player's
        // command: Sim/Career.Commands (in Theatre Commander, one of ours).)
        private bool InCommand => Career.Commands(_sim.State, TaskForce);
        // "Show" at sea (centre and select), "Open port" in port (its base screen), as the Fleet panel (0.22).
        public string ShowText => TaskForce.AtSea ? "Show" : "Open port";
        public string ShowTip => TaskForce.AtSea ? "Centre the map on it and select it" : "Open the base screen of its port";

        internal TaskForce TaskForce { get; }

        public ICommand FormationCommand { get; }
        public ICommand ShowCommand { get; }
        // The MISSION panel (UI/Mission; the mission menu until 0.25), for a warship task force of ours at sea.
        public ICommand MissionCommand { get; }
        // ((Tutorial lessons: nothing is hidden) Shown too for a group of his the lessons have not opened: the click
        // refused with their line (MissionCommand).
        public Visibility MissionVisibility => Map.OrdersMenu.CanTakeMission(_sim, TaskForce) || Tutorial.LessonGates.Locked(_sim.State, TaskForce) && Map.OrdersMenu.TakesMissions(_sim, TaskForce)
            ? Visibility.Visible : Visibility.Collapsed;
        // (0.24: carrier flights on the map) A group of ours with a fleet carrier: her AIR OPS (in port too: it says her aircraft launch at sea).
        public ICommand AirOpsCommand { get; }
        public Visibility AirOpsVisibility => InCommand && _sim.Deck.Carriers(TaskForce).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<ShipDetail> Ships { get; } = new ObservableCollection<ShipDetail>();

        private string _name, _status, _supplies, _mission;
        // (0.24.1) Renamed as it is typed, as on the base screen; an empty name is kept in the box but not applied. What was last
        // applied is _applied, so the refresh puts back only a name changed elsewhere, not the one being typed.
        private string _applied;
        public string Name
        {
            get => _name;
            set
            {
                // ((Tutorial lessons) A group the lessons have not opened keeps its name: the line why, the box told its name again.)
                if (_sim.GuestView)
                {
                    if (!Gone && CanRename && Set(ref _name, value))
                        _sim.QueueRename(TaskForce, value, error =>
                        {
                            if (Gone || _name != value) return;
                            _applied = TaskForce.Name;
                            if (error != null || _name?.Trim() != _applied) Set(ref _name, _applied, nameof(Name));
                        }, _applied);
                    return;
                }
                if (!Gone && Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim) && _applied != TaskForce.Name)
                {
                    _applied = TaskForce.Name;
                    Set(ref _name, _applied, nameof(Name));
                    Game.Session.GameAlerts.Raise("This group was renamed. Review the new name and try again.");
                    return;
                }
                if (!Gone && Lessons.RefusedUnit(_sim.State, TaskForce) is string locked)
                {
                    Game.Session.GameAlerts.Raise(locked);
                    OnChanged(nameof(Name));
                    return;
                }
                if (Set(ref _name, value) && !Gone && _sim.Orders.Rename(TaskForce, value) == null)
                    _applied = TaskForce.Name;
            }
        }
        // Ours can be renamed (a box); the others' names are only shown.
        // ((Tutorial lessons, the lock in the UI) Only one the lessons opened: Career.MayOrder. Its Formation and Air ops buttons stay shown, a
        // click refused with the lessons' line by their openers, CampaignUI.ShowFormation and ShowDeckOps.)
        // ((Tutorial lessons: nothing is hidden) While the lessons run its name shows as for any group of his, a locked one's box refusing
        // a new name (Name); otherwise Career's own test, as before: LessonGates.ShowsAsHis.)
        public bool CanRename => _sim.GuestView
            ? Core.Multiplayer.DecisionGuard.RenameGroup(_sim.State, TaskForce.Id) == TaskForce
            : Career.MayOrder(_sim.State, TaskForce);
        private int _lessonSignature;
        private bool ShowsAsHis => _sim.GuestView ? CanRename : Tutorial.LessonGates.ShowsAsHis(_sim.State, TaskForce);
        public Visibility NameBoxVisibility => ShowsAsHis ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NameTextVisibility => ShowsAsHis ? Visibility.Collapsed : Visibility.Visible;
        public string Status { get => _status; private set => Set(ref _status, value); }
        public string Supplies { get => _supplies; private set => Set(ref _supplies, value); }
        // "Mission: patrolling round 39.5°N 134.5°E" (none: "No mission")
        public string Mission { get => _mission; private set => Set(ref _mission, value); }

        // --- (Rework F6b) The unit header: its picture (the leader's), its ship count, its one line, its control light. ---
        private ImageSource _icon;
        private string _shipCount, _headerLine, _automationText;
        // ((1.0.1 package 7, item 1) Its battalions as last read (null: not ours, or no landing ships).)
        private Invasions.LiftReadout _lift;
        // ((1.0.1 package 7, item 5) The sand line over the ship cards once he has shifted his flag: "Capt. Harlan shifted his flag to USS
        // Callaghan. If his flagship is sunk, he goes down with her." Null: none.)
        private string _flagNote;
        public string FlagNote
        {
            get => _flagNote;
            private set
            {
                if (Set(ref _flagNote, value))
                    OnChanged(nameof(FlagNoteVisibility));
            }
        }
        public Visibility FlagNoteVisibility => string.IsNullOrEmpty(_flagNote) ? Visibility.Collapsed : Visibility.Visible;
        private Visibility _automationVisibility = Visibility.Collapsed, _goneVisibility = Visibility.Collapsed, _bodyVisibility = Visibility.Visible;
        public ImageSource Icon { get => _icon; private set => Set(ref _icon, value); }
        public string ShipCount { get => _shipCount; private set => Set(ref _shipCount, value); }
        public string HeaderLine { get => _headerLine; private set => Set(ref _headerLine, value); }
        // "● Direct control" or "● Commander: <title>" (a status light, as the MISSION panel's header; not a choice).
        public string AutomationText { get => _automationText; private set => Set(ref _automationText, value); }
        public Visibility AutomationVisibility { get => _automationVisibility; private set => Set(ref _automationVisibility, value); }
        private Brush _automationFill, _automationStroke;
        public Brush AutomationFill { get => _automationFill; private set => Set(ref _automationFill, value); }
        public Brush AutomationStroke { get => _automationStroke; private set => Set(ref _automationStroke, value); }
        // (Sunk, or merged into another: said, the rest hidden.)
        public Visibility GoneVisibility { get => _goneVisibility; private set => Set(ref _goneVisibility, value); }
        public Visibility BodyVisibility { get => _bodyVisibility; private set => Set(ref _bodyVisibility, value); }

        // --- (Rework F6b) The sections. ---
        public ObservableCollection<DetailSection> Sections { get; } = new ObservableCollection<DetailSection>();
        // (The section shown kept and switched by Core/Sim/DetailsView.SectionPicker, tested.)
        private readonly DetailsView.SectionPicker _picker = new DetailsView.SectionPicker();
        private List<(string Key, string Title)> _sections = new List<(string, string)>();
        public Visibility OverviewVisibility => Shown(DetailsView.Overview);
        public Visibility ShipsVisibility => Shown(DetailsView.Ships);
        public Visibility AirVisibility => Shown(DetailsView.Air);
        public Visibility SupplyVisibility => Shown(DetailsView.Supply);
        public Visibility CommanderSectionVisibility => Shown(DetailsView.Commander);
        private Visibility Shown(string key) => _picker.IsShown(key) ? Visibility.Visible : Visibility.Collapsed;

        private void Choose(string key)
        {
            _picker.Choose(key, _sections);
            ShowSection();
        }

        private void ShowSection()
        {
            foreach (DetailSection s in Sections)
                s.Selected = _picker.IsShown(s.Key);
            OnChanged(nameof(OverviewVisibility));
            OnChanged(nameof(ShipsVisibility));
            OnChanged(nameof(AirVisibility));
            OnChanged(nameof(SupplyVisibility));
            OnChanged(nameof(CommanderSectionVisibility));
        }

        // Overview: its lines, its fuel and weapons bars.
        public ObservableCollection<DetailLine> OverviewLines { get; } = new ObservableCollection<DetailLine>();
        // ((1.0.1 rq-speed) Under the Speed line: the telegraph switch (Half, Standard, Full with the group's knots for
        // each, its slowest ship's) and its note; the Overview's lines after Speed below them. For a group the player runs only
        // (Logistics.PlayerSetsSpeed), at sea and in port (the speed for its next sortie).)
        // ((1.0.1: no flank speed on the campaign map) No Flank chip.)
        public ObservableCollection<DetailLine> OverviewLinesBelow { get; } = new ObservableCollection<DetailLine>();
        public ObservableCollection<SwitchChoice> SpeedSteps { get; } = new ObservableCollection<SwitchChoice>();
        private static readonly SpeedStep[] SpeedStepOrder = { SpeedStep.Half, SpeedStep.Standard, SpeedStep.Full };
        private SpeedStep? _shownSpeed;
        private string _speedStepsNote;
        private Visibility _speedStepsVisibility = Visibility.Collapsed;
        public string SpeedStepsNote { get => _speedStepsNote; private set => Set(ref _speedStepsNote, value); }
        public Visibility SpeedStepsVisibility { get => _speedStepsVisibility; private set => Set(ref _speedStepsVisibility, value); }

        private static string SpeedStepTip(SpeedStep step) => step switch
        {
            SpeedStep.Half => "Ahead Half: slower, fuel a mile as at Standard",
            SpeedStep.Full => $"Ahead Full: faster, {Logistics.FullBurn:0.#}× the fuel a mile",
            _ => "Ahead Standard: its usual speed",
        };

        private void FillSpeedSteps(bool shown)
        {
            _shownSpeed = shown ? TaskForce.Telegraph : (SpeedStep?)null;
            SpeedStepsVisibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (!shown)
                return;
            for (int i = 0; i < SpeedStepOrder.Length; i++)
            {
                SpeedStep step = SpeedStepOrder[i];
                SpeedSteps[i].Name = $"{step} {Logistics.StepKnots(TaskForce, _sim.Catalog, step):0}";
                SpeedSteps[i].On = TaskForce.Telegraph == step;
            }
            Hull pacer = Logistics.Pacer(TaskForce, _sim.Catalog, TaskForce.Telegraph).Ship;
            SpeedStepsNote = (TaskForce.Ships.Count > 1 && pacer != null ? $"{pacer.Name} sets the pace · " : "") + "Full burns fuel faster";
        }
        private string _fuelText, _weaponsText;
        private double _fuelBar, _weaponsBar;
        public const double SummaryBarWidth = 200;
        public string FuelText { get => _fuelText; private set => Set(ref _fuelText, value); }
        public string WeaponsText { get => _weaponsText; private set => Set(ref _weaponsText, value); }
        // ((Rework M1e) The unit awards it received (Sim/Awards.UnitAwardsOf): "Navy Unit Commendation (12 May 1985); ...", their citations in the tooltip.)
        private string _unitAwards, _unitAwardsTip;
        public string UnitAwards { get => _unitAwards; private set { if (Set(ref _unitAwards, value)) OnChanged(nameof(UnitAwardsVisibility)); } }
        public string UnitAwardsTip { get => _unitAwardsTip; private set => Set(ref _unitAwardsTip, value); }
        public Visibility UnitAwardsVisibility => string.IsNullOrEmpty(UnitAwards) ? Visibility.Collapsed : Visibility.Visible;
        public double FuelBar { get => _fuelBar; private set => Set(ref _fuelBar, value); }
        public double WeaponsBar { get => _weaponsBar; private set => Set(ref _weaponsBar, value); }
        public double SummaryBarTotal => SummaryBarWidth;

        // Air wing, Supply and damage, Commander.
        public ObservableCollection<DetailLine> AirLines { get; } = new ObservableCollection<DetailLine>();
        public ObservableCollection<DetailLine> SupplyLines { get; } = new ObservableCollection<DetailLine>();
        public ObservableCollection<DetailLine> CareerLines { get; } = new ObservableCollection<DetailLine>();
        private string _careerNote;
        public string CareerNote { get => _careerNote; private set => Set(ref _careerNote, value); }

        // ((Rework F6: the panel was too tall) The content scrolls inside the window, as the MISSION panel's; the ship cards in an
        // area of their own (the wheel handed to the panel at its ends, WheelHandOff).)
        private double _contentMaxHeight = 900;
        public double ContentMaxHeight { get => _contentMaxHeight; private set => Set(ref _contentMaxHeight, value); }
        public const double ShipsMaxHeightUnits = 420;
        public double ShipsMaxHeight => ShipsMaxHeightUnits;

        // --- (Rework F6b: the commander as the panel's header at the top) The commander header (CommanderHeader.xaml). ---
        public UI.Command.CommanderCardViewModel Card { get; }
        public ICommand ReleaseCommand { get; }
        private Visibility _commanderVisibility = Visibility.Collapsed, _releaseVisibility = Visibility.Collapsed;
        private bool _directControl;
        private string _directTip;
        public Visibility CommanderVisibility { get => _commanderVisibility; private set => Set(ref _commanderVisibility, value); }
        public Visibility ReleaseVisibility { get => _releaseVisibility; private set => Set(ref _releaseVisibility, value); }
        public string DirectTip { get => _directTip; private set => Set(ref _directTip, value); }

        // The tick: on, the player commands it (Manual); off, its commander runs it (Automatic). As the MISSION panel's.
        public bool DirectControl
        {
            get => _directControl;
            set
            {
                if (_sim.State.Command?.HumanOnly == true || !Set(ref _directControl, value) || !(Node is CommandNode node))
                    return;
                Guard(() =>
                {
                    CommandTree tree = _sim.State.Command;
                    if (value)
                        tree.Set(node, Automation.Manual);
                    else if (node.Detached)
                        tree.ReturnToAutomatic(node);
                    else
                        tree.Set(node, Automation.Automatic);
                    tree.Sync(_sim.State);
                    // ((1.0.1 rq-speed) Handed to its commander: back at Standard at once.)
                    _sim.Logistics.KeepSpeedSteps();
                });
                Refresh();
            }
        }

        // ((Rework M1a) In Career, none for the player's post itself: he is its commander.)
        // ((Tutorial lessons) Its commander's switch and card too: Career.MayOrder.)
        private CommandNode Node => Gone || !Career.MayOrder(_sim.State, TaskForce) || _sim.State.Command?.NodeOf(TaskForce.Id) is not CommandNode node || node.Id == _sim.State.Command.PlayerNodeId ? null : node;

        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Task force panel, commander of {TaskForce?.Name}: {e}");
            }
        }

        // Gone (sunk, or merged into another in port).
        internal bool Gone => !_sim.State.TaskForces.Contains(TaskForce);

        public override void Refresh()
        {
            ContentMaxHeight = WindowService.ContentMaxHeight();
            if (Gone)
            {
                GoneVisibility = Visibility.Visible;
                BodyVisibility = Visibility.Collapsed;
                CommanderVisibility = Visibility.Collapsed;
                AutomationVisibility = Visibility.Collapsed;
                return;
            }
            CampaignState state = _sim.State;
            bool ours = state.IsPlayerSide(TaskForce.SideId);
            if (TaskForce.Name != _applied && !(_sim.GuestView && _sim.EditingName(TaskForce.Id)))
            {
                _applied = TaskForce.Name;
                Set(ref _name, TaskForce.Name, nameof(Name));
            }
            // ((Tutorial lessons) A lesson opened her (or Free play): the name box told again, as the bottom bar mixes in
            // LessonMarks.Signature; one integer read at the tick.)
            int lesson = Map.LessonMarks.Signature(state);
            if (lesson != _lessonSignature)
            {
                _lessonSignature = lesson;
                OnChanged(nameof(CanRename));
                OnChanged(nameof(NameBoxVisibility));
                OnChanged(nameof(NameTextVisibility));
            }
            FollowText = _following(TaskForce) ? "Stop following" : "Follow";
            OnChanged(nameof(FollowVisibility));
            OnChanged(nameof(ShowText));
            OnChanged(nameof(ShowTip));
            OnChanged(nameof(MissionVisibility));
            OnChanged(nameof(AirOpsVisibility));
            AirCover.Refresh();
            GroupHelp.Refresh();
            // (0.22 R4) Held at the egress while it sails out of port: when it is under way (Movement.LeavingText).
            string leaving = Movement.LeavingText(TaskForce, state.Now);
            string weatherAhead = null;
            if (!TaskForce.AtSea)
                Status = $"In port, {state.Base(TaskForce.PortId).name} · {TaskForce.SpeedKnots:0} kn";
            else if (TaskForce.Route.Count == 0)
                Status = leaving != null ? $"{leaving} · {Where(TaskForce.Position)}" : $"At sea, holding · {Where(TaskForce.Position)}";
            else
            {
                double[] hours = Movement.HoursToRoutePoints(TaskForce, state.Now);
                string to = TaskForce.DestinationPortId != null ? state.Base(TaskForce.DestinationPortId).name : "waypoint";
                string eta = $"to {to} {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}";
                // ((Rework C3) Its speed as the weather caps it, "18 kn (heavy seas)", and the weather along its course.)
                Status = leaving != null ? $"{leaving}, {Movement.SpeedText(TaskForce)} {eta}"
                    : $"At sea, {Movement.SpeedText(TaskForce)}, course {GeoPoint.BearingDeg(TaskForce.Position, TaskForce.Route[0].Point):000}° {eta}";
                if (ours && _sim.Weather.RouteOf(TaskForce).Line() is string weather)
                    weatherAhead = weather;
            }
            // ((Rework C3) Its order to sail waiting for the sea to go down: TaskForce.SailWhenCalm.)
            if (!TaskForce.AtSea && TaskForce.SailWhenCalm)
                Status += " · waiting for the sea to go down to sail";
            // The battalions its landing ships carry (0.20: what a naval assault needs, Invasions.Required).
            int battalions = TaskForce.Convoy == null ? _sim.Invasions.Battalions(TaskForce) : 0;
            if (battalions > 0)
                Status += $" · {battalions} battalion{(battalions == 1 ? "" : "s")}";
            // ((1.0.1 package 7, item 1, Battalions aboard) Ours with landing ships: the Overview's Battalions line, and the
            // countdown in the header line (Invasions.BattalionsReadout).)
            _lift = ours ? _sim.Invasions.BattalionsReadout(TaskForce) : null;
            bool nuclear = TaskForce.Ships.All(s => _sim.Catalog.Ship(s.UnitIni).Nuclear);
            bool unarmed = TaskForce.Ships.All(s => _sim.Catalog.Ship(s.UnitIni).Unarmed);
            // ((1.0.3, B7) The port holding none of something it lacks: it waits for stock, its hours would not run down (Logistics.SupplyState).)
            Supplies = $"Fuel {(nuclear ? "nuclear" : $"{Logistics.FuelLevel(TaskForce):P0} (lowest ship)")} · ammunition {Kit.Supplies.AmmoText(_sim, TaskForce.Ships)}"
                       + (TaskForce.AtSea ? "" : $" · {_sim.Logistics.SupplyState(TaskForce)}");
            double repair = _sim.Logistics.HoursToRepair(TaskForce);
            string repairs = repair <= 0 ? null : repair < 48 ? $"repairs, about {Math.Ceiling(repair):0} h" : $"repairs, about {repair / 24:0.#} days";
            if (repairs != null)
                Supplies += " · " + repairs;
            string mission = _sim.Missions.Describe(TaskForce);
            Mission = TaskForce.Convoy != null ? $"Convoy to {state.Base(TaskForce.Convoy.ToBaseId).name}"
                : mission != null ? $"Mission: {mission}" : "No mission";

            // The ships, kept by hull (RowSync: a card under the mouse is never made again).
            var ships = TaskForce.Ships.Select((s, i) => (Ship: s, Index: i)).ToList();
            RowSync.Sync(Ships, ships, r => r.Ship.Id, x => x.Ship.Id, x => Detail(x.Ship, x.Index),
                (row, x) =>
                {
                    row.Ship = x.Ship;
                    row.Role = x.Index == 0 ? "Leader" : FormationViewModel.Describe(Formations.StationOf(TaskForce, x.Index));
                });
            // ((1.0.1 package 7, item 5, Make flagship) Our group's commander's flagship tagged: his own in Career when his
            // flag flies in this group (Make flagship on the others: Promotions.MakeFlagship), else its commander's (the largest ship, kept on
            // its command node: Commanders.Flagship). The enemy's none.)
            bool hisFlag = ours && Career.On(state) && _sim.FlagshipId != 0 && _sim.FlagshipId == TaskForce.Id;
            int flagship = hisFlag ? state.CareerProgress.FlagshipHullId : ours ? state.Command?.NodeOf(TaskForce.Id)?.FlagshipHullId ?? 0 : 0;
            foreach (ShipDetail row in Ships)
            {
                row.Flagship = flagship != 0 && row.Ship.Id == flagship;
                row.CanMakeFlagship = hisFlag && !row.Flagship;
            }
            if (_flagNote != null && !hisFlag)
                FlagNote = null;
            double weaponsLevel = 0;
            int armed = 0;
            foreach (ShipDetail detail in Ships)
            {
                Hull ship = detail.Ship;
                ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                double ammo = _sim.Logistics.AmmoLevel(ship);
                if (!spec.Unarmed)
                {
                    weaponsLevel += ammo;
                    armed++;
                }
                var weapons = new List<StockRow>();
                foreach (var category in Logistics.FullLoad(spec, ship).GroupBy(a => _sim.Catalog.AmmoCategory(a.Key)).OrderBy(g => g.Key))
                {
                    weapons.Add(new StockRow { Name = Kit.Supplies.Heading(category.Key), IsHeader = true });
                    foreach (var weapon in category.OrderBy(w => _sim.Catalog.AmmoName(w.Key)))
                        weapons.Add(new StockRow { Name = _sim.Catalog.AmmoName(weapon.Key), Count = $"{Logistics.Aboard(ship, weapon.Key):N0} / {weapon.Value:N0}" });
                }
                double speed = _sim.Catalog.ShipSpeedKnots(ship.UnitIni);
                string damage = ship.Damage < 0.005 ? null
                    : $"Damaged {ship.Damage:P0} · {speed * (1 - Logistics.DamagedSpeed(ship.Damage)):0} kn slower" + (TaskForce.AtSea ? " · repaired in port" : "");
                detail.Update(spec.Nuclear ? "nuclear" : $"{ship.Fuel:P0}", spec.Nuclear ? 1 : ship.Fuel, spec.Unarmed ? "unarmed" : $"{ammo:P0}", spec.Unarmed ? 0 : ammo, weapons, damage);
                detail.AirGroup = AirGroupText(ship);
                detail.Cargo = CargoText(ship);
                detail.Crew = ours ? CrewSkills.Describe(Flags.InBattle(_sim.State, _sim.Catalog, TaskForce, ship), ship) : null;
                // ((Custom weapons) Her named fit, "· custom weapons" when she carries a fit of her own; a round swap in refit "in refit, 1 h left".)
                detail.Loadout = ours && (spec.Loadouts.Count > 0 || ship.Loadout != null || ship.Fit != null)
                    ? Refits.CurrentName(spec, ship) + (ship.Fit != null ? " · custom weapons" : "") : null;
                detail.RefitNote = ours && ship.RefitTo != null ? Refits.CardNote(ship, TaskForce.AtSea, ship.Loadout ?? spec.DefaultLoadout) : "";
            }
            double? fuelShare = nuclear ? null : Logistics.FuelLevel(TaskForce);
            double? weaponsShare = armed == 0 ? null : weaponsLevel / armed;

            // The unit header.
            Icon = TaskForce.Ships.Count > 0 ? UnitImages.Profile(TaskForce.Ships[0].UnitIni) : null;
            ShipCount = $" · {TaskForce.Ships.Count} ship{(TaskForce.Ships.Count == 1 ? "" : "s")}";
            // ((Rework M1a: read-only, a short line saying it's outside your command) In Career, one of ours outside the player's
            // command: the line instead, its order buttons hidden (InCommand).)
            // ((Tutorial lessons) One the lessons only lock keeps its status: their line comes when he clicks something,
            // LessonGates.HeaderRefusal.)
            // ((1.0.1 package 7, item 1) The battalions' countdown after where it is: "In port, Apra Harbor · 16 kn · battalions back in 18 h · ...".)
            string header = _lift?.Countdown != null ? $"{Status} · {_lift.Countdown}" : Status;
            HeaderLine = Tutorial.LessonGates.HeaderRefusal(state, TaskForce) ?? DetailsView.HeaderLine(header, Mission, fuelShare, weaponsShare);
            FuelText = fuelShare == null ? "Fuel: nuclear" : $"Fuel {DetailsView.Percent(fuelShare.Value)} (lowest ship)";
            FuelBar = DetailsView.Bar(fuelShare ?? 1, SummaryBarWidth);
            WeaponsText = weaponsShare == null ? "Weapons: none carried" : $"Weapons {DetailsView.Percent(weaponsShare.Value)} (average)";
            List<Award> unitAwards = Awards.UnitAwardsOf(state, TaskForce.Id);
            UnitAwards = unitAwards.Count == 0 ? null : string.Join("; ", unitAwards.Select(a => $"{a.Name} ({Awards.Date(a.At)})"));
            UnitAwardsTip = unitAwards.Count == 0 ? null : string.Join("\n\n", unitAwards.Select(a => a.Deed));
            WeaponsBar = DetailsView.Bar(weaponsShare ?? 0, SummaryBarWidth);

            // The sections (Air wing for a group with a carrier, Commander for ours).
            List<Hull> carriers = _sim.Deck.Carriers(TaskForce);
            var sections = DetailsView.Sections(TaskForce.Ships.Count, carriers.Count > 0, ours && Node != null);
            RowSync.Sync(Sections, sections, r => r.Key, s => s.Key, s => new DetailSection
            {
                Key = s.Key, Title = s.Title, Command = Command($"Details section {s.Key}", () => Choose(s.Key)),
            }, (row, s) => row.Title = s.Title);
            _sections = sections;
            if (_picker.Keep(sections) || !Sections.Any(s => s.Selected))
                ShowSection();

            FillOverview(state, ours, carriers, weatherAhead);
            // ((Decks and fields) The player's carriers refill only from fields: no Replace lost aircraft here any more (0.22's
            // button, at a depot); her open slots said in the Air wing section, FillAir.)
            FillAir(carriers, ours);
            FillSupply(state, fuelShare, weaponsShare, repairs);
            FillCommander(state);
        }

        // Overview: where (sector and fleet), mission, speed, weather, supplied from, air wing, known threats.
        private void FillOverview(CampaignState state, bool ours, List<Hull> carriers, string weatherAhead)
        {
            var lines = new List<DetailLine>();
            void Add(string key, string label, string value, string tip = null)
            {
                if (!string.IsNullOrEmpty(value))
                    lines.Add(new DetailLine { Key = key, Label = label, Value = value, Tip = tip });
            }
            Add("where", "Where", Status);
            string sectorId = TaskForce.AtSea ? state.Sectors?.SectorAt(TaskForce.Position) : state.Base(TaskForce.PortId) is BaseDefinition port ? state.Sectors?.SectorAt(state.Position(port)) : null;
            SectorDefinition sector = sectorId == null ? null : state.Definition.sectors?.FirstOrDefault(s => s.id == sectorId);
            FleetDefinition fleet = sector == null ? null : state.Definition.Fleet(sector.FleetOf(TaskForce.SideId));
            if (sector != null)
                Add("sector", "Sector", fleet != null ? $"{sector.name} · {fleet.name}" : sector.name, "The sector it is in now, and the fleet whose sector it is");
            if (Node is CommandNode node && state.Command.Superior(node) is CommandNode boss && boss.Level != CommandLevel.Theatre)
                Add("under", "Under", boss.Commander, "The command it is given to (MISSION panel, Group: Assign to sector)");
            Add("mission", "Mission", Mission);
            // ((1.0.1 package 7, item 1, Battalions aboard) Every group of ours with landing ships, even with none aboard.)
            Add("battalions", "Battalions", _lift?.Details, "Its landing ships' battalions: aboard, out of their lift, and when those ashore or worn come back. They embark again only in a port of ours");
            // ((1.0.1 rq-speed) In port too for a group he runs: the speed of its next sortie, the switch under it.)
            bool sets = Logistics.PlayerSetsSpeed(state, TaskForce) && Career.MayOrder(state, TaskForce);
            if (TaskForce.AtSea)
                Add("speed", "Speed", Movement.SpeedText(TaskForce), "Its speed now: the slowest ship's at its telegraph step, held down by heavy seas and by damage");
            else if (sets)
                Add("speed", "Speed", $"{TaskForce.SpeedKnots:0} kn when it sails", "The speed of its next sortie: the slowest ship's at its telegraph step");
            FillSpeedSteps(sets);
            if (ours)
            {
                WeatherSample here = _sim.Weather.At(TaskForce.AtSea ? TaskForce.Position : state.Position(state.Base(TaskForce.PortId)));
                string effects = WeatherZones.Effects(here);
                Add("weather", "Weather", $"{WeatherReadout.Sky(here)} · {WeatherReadout.Wind(here)}" + (effects != null ? $" · {effects}" : "")
                                          + (weatherAhead != null ? $"\nAhead: {weatherAhead}" : ""));
            }
            // Supplied from: its fleet's base (the supply chain), and the nearest port of ours.
            BaseDefinition hub = fleet == null ? null : SupplyChain.HubOf(state, TaskForce.SideId, fleet);
            BaseDefinition nearest = _sim.Missions.PortsOf(TaskForce).FirstOrDefault();
            string from = string.Join(" · ", new[]
            {
                hub != null ? $"fleet base {hub.name}" : null,
                nearest != null && nearest != hub ? $"nearest port {nearest.name}, {GeoPoint.DistanceNm(state.Position(nearest), TaskForce.Position):0} nm" : null,
            }.Where(p => p != null));
            // ("of ours": only the player's groups open DETAILS (CampaignUI.ShowDetails), so the ports listed are always the player's.)
            Add("from", "Supplied from", from.Length > 0 ? char.ToUpperInvariant(from[0]) + from.Substring(1) : "No port of ours", "Where it takes fuel and weapons: its fleet's base and the ports it can put into");
            if (carriers.Count > 0)
                Add("wing", "Air wing", string.Join("; ", carriers.Select(c => AirGroupText(c)).Where(t => t != null)));
            if (AirCover.Until.Length > 0)
                lines.Add(new DetailLine { Key = "cover", Label = "Air cover", Lead = AirCover.Until, Value = AirCover.OnStation, Tip = "Fighters asked for from your superior: they fly from the bases that can reach this group" });
            if (GroupHelp.Until.Length > 0)
                lines.Add(new DetailLine { Key = "helper", Label = "Group with you", Lead = GroupHelp.Until, Value = GroupHelp.With, Tip = "The group your superior sent to follow you" });
            if (ours && TaskForce.AtSea)
                Add("threats", "Known threats", $"{MissionPreview.DescribeThreats(MissionPreview.ThreatsNear(MissionPreview.ThreatPicture(state, _sim.Catalog, TaskForce.SideId), TaskForce.Position, now: state.Now))} within {MissionPreview.ThreatNm:0} nm",
                    "What your side knows of near it (contacts as last seen: the fog of war)");
            // ((1.0.1 rq-speed) The lines after Speed under the switch.)
            int split = lines.FindIndex(l => l.Key == "speed") + 1;
            if (split == 0)
                split = lines.Count;
            RowSync.Sync(OverviewLines, lines.Take(split).ToList(), r => r.Key, l => l.Key, l => l, DetailLine.Take);
            RowSync.Sync(OverviewLinesBelow, lines.Skip(split).ToList(), r => r.Key, l => l.Key, l => l, DetailLine.Take);
        }

        // Air wing: each carrier's types (ready, arming, airborne, full, lost) and magazine. (A type of ours with open slots:
        // DetailsView.OpenLine, "F/A-18A 12 · 8 aboard · 4 open: fly them aboard from a field".)
        private void FillAir(List<Hull> carriers, bool ours)
        {
            var lines = new List<DetailLine>();
            foreach (Hull carrier in carriers)
            {
                ShipSpec spec = _sim.Catalog.Ship(carrier.UnitIni);
                lines.Add(new DetailLine
                {
                    Key = $"c{carrier.Id}", Label = carrier.Name, Strong = true,
                    Value = CarrierWings.Capacity(spec, carrier) != null ? $"magazine {CarrierWings.MagazineLevel(spec, carrier):P0}" : "",
                    Tip = "Her magazine: the weapons her aircraft arm from, refilled in port",
                });
                foreach (CarrierAir.DeckType t in _sim.Deck.Wing(carrier))
                    lines.Add(new DetailLine
                    {
                        Key = $"c{carrier.Id}:{t.Type}", Label = "",
                        // (Its counts kept, the open part appended.)
                        Value = DetailsView.WingLine(_sim.Catalog.Aircraft(t.Type).DisplayName, t.Flies ? t.Launchable : t.Aboard, t.Arming, t.Flying, t.Full, ours ? 0 : t.Lost)
                                + (ours && t.Lost > 0 ? " · " + DetailsView.OpenPart(t.Lost) : "") + (t.Flies ? "" : " (stay aboard)"),
                        Tip = ours && t.Lost > 0 ? "Open slots: aircraft of this type lost or sent away. Rebase or fly them aboard from a field of ours, or from another carrier."
                            : t.Flies ? "Ready: aboard and free to launch (not cooling down after a flight); arming: being readied for a launch; airborne: flying from her now"
                            : "Her helicopters stay aboard: they fly in a played battle",
                    });
            }
            RowSync.Sync(AirLines, lines, r => r.Key, l => l.Key, l => l, DetailLine.Take);
        }

        // Supply and damage: fuel with its days at sea, weapons, the ports that can take it, the replenishment ships, damage and repairs.
        private void FillSupply(CampaignState state, double? fuelShare, double? weaponsShare, string repairs)
        {
            var lines = new List<DetailLine>();
            // (Under way at its speed now; in port or holding at its own cruise, its slowest ship's Ahead Standard: DetailsView.CruiseKnots.)
            bool underWay = TaskForce.AtSea && TaskForce.Route.Count > 0 && Movement.SpeedOf(TaskForce) >= 1;
            double cruise = DetailsView.CruiseKnots(TaskForce.Ships.Select(s => _sim.Catalog.ShipSpeedKnots(s.UnitIni) * Logistics.DamagedSpeed(s.Damage)));
            double knots = underWay ? Movement.SpeedOf(TaskForce) : Math.Max(1, cruise);
            double? days = DetailsView.DaysAtSea(TaskForce.Ships.Select(s =>
            {
                ShipSpec spec = _sim.Catalog.Ship(s.UnitIni);
                // ((1.0.1 rq-speed) Under way at Full, fewer miles to the tank: Logistics.BurnFactor.)
                return (s.Fuel, spec.EnduranceNm / (underWay ? Logistics.BurnFactor(TaskForce) : 1), spec.Nuclear);
            }), knots);
            lines.Add(new DetailLine
            {
                Key = "fuel", Label = "Fuel",
                Value = fuelShare == null ? "nuclear" : $"{DetailsView.Percent(fuelShare.Value)} (lowest ship) · {DetailsView.DaysText(days, knots, cruise: !underWay)}",
                Tip = "The lowest ship's fuel, and how long it lasts: at the group's speed under way, else at its cruise (its slowest ship's Ahead Standard)",
            });
            lines.Add(new DetailLine { Key = "weapons", Label = "Weapons", Value = weaponsShare == null ? "none carried" : $"{DetailsView.Percent(weaponsShare.Value)} (average) · ammunition {Kit.Supplies.AmmoText(_sim, TaskForce.Ships)}" });
            if (!TaskForce.AtSea)
            {
                // ((1.0.3, B7) Waiting for stock the port has none of, not a frozen count of hours: Logistics.SupplyState.)
                string supply = _sim.Logistics.SupplyState(TaskForce);
                lines.Add(new DetailLine { Key = "port", Label = "In port", Value = supply == "ready" ? "full: ready" : supply });
            }
            BaseDefinition resupply = TaskForce.AtSea ? _sim.Missions.ResupplyPort(TaskForce) : null;
            int n = 0;
            foreach (BaseDefinition port in _sim.Missions.PortsOf(TaskForce).Take(3))
                lines.Add(new DetailLine
                {
                    Key = $"p{port.id}", Label = n++ == 0 ? "Ports" : "",
                    Value = $"{port.name}, {GeoPoint.DistanceNm(state.Position(port), TaskForce.Position):0} nm" + (port == resupply ? " (Return to port goes here)" : ""),
                    Tip = "Our ports nearest first; Return to port (MISSION, Move) picks the one that makes good what it lacks",
                });
            n = 0;
            foreach (Hull ship in TaskForce.Ships)
                if (CargoText(ship) is string load)
                    lines.Add(new DetailLine
                    {
                        Key = $"r{ship.Id}", Label = n++ == 0 ? "Replenishment" : "", Value = $"{ship.Name}: {load}",
                        Tip = "Replenish from…: right-click another group of ours at sea and pick Replenish; it loads in a port of ours",
                    });
            n = 0;
            foreach (Hull ship in TaskForce.Ships.Where(s => s.Damage >= 0.005))
                lines.Add(new DetailLine
                {
                    Key = $"d{ship.Id}", Label = n++ == 0 ? "Damage" : "", Value = $"{ship.Name}: {ship.Damage:P0}",
                    Tip = "Battle damage: slower, and weaker in its next battle, until repaired in port (faster at a naval base)",
                });
            if (n == 0)
                lines.Add(new DetailLine { Key = "nodamage", Label = "Damage", Value = "none" });
            if (repairs != null)
                lines.Add(new DetailLine { Key = "repairs", Label = "Repairs", Value = repairs });
            RowSync.Sync(SupplyLines, lines, r => r.Key, l => l.Key, l => l, DetailLine.Take);
        }

        // The commander header and the Commander section (their career; the steering is the MISSION panel's).
        private void FillCommander(CampaignState state)
        {
            CommandNode node = Node;
            CommandTree tree = state.Command;
            CommanderVisibility = node != null ? Visibility.Visible : Visibility.Collapsed;
            AutomationVisibility = node != null && !tree.HumanOnly ? Visibility.Visible : Visibility.Collapsed;
            Card.Refresh();
            if (node == null)
            {
                // (Emptied through RowSync too, never Clear().)
                RowSync.Sync(CareerLines, new List<DetailLine>(), r => r.Key, l => l.Key, l => l, DetailLine.Take);
                return;
            }
            bool automatic = tree.Automatic(node);
            Set(ref _directControl, !automatic, nameof(DirectControl));
            string who = Commanders.Who(state, node);
            // (The light drawn (an 8 px disc, AutomationFill/AutomationStroke as the organigram's), not a "●" glyph.)
            AutomationText = automatic ? $"Commander: {who}" : "Direct control";
            (AutomationFill, AutomationStroke) = Lights.Of(automatic);
            DirectTip = automatic
                ? "Its commander runs it, inside its mission (or on a free hand round where it was released). Tick to command it yourself."
                : "You command it. Untick to release it to its commander. A direct order (a mission, a course on the map) always gives you direct control.";
            ReleaseVisibility = node.Detached && !automatic ? Visibility.Visible : Visibility.Collapsed;
            CommanderPerson person = Commanders.PersonOf(state, node);
            var lines = CommanderView.Career(state, person).Select((c, i) => new DetailLine
            {
                Key = $"{i}:{c.Post}:{c.Dates}", Label = c.Dates, Value = c.Post + (string.IsNullOrEmpty(c.Ended) ? "" : $" · {c.Ended}"), Strong = c.Now,
            }).ToList();
            RowSync.Sync(CareerLines, lines, r => r.Key, l => l.Key, l => l, DetailLine.Take);
            CareerNote = person == null ? "No commander: pick one in the header above." :
                state.Command.HumanOnly ? CommanderView.Record(person) + ". Both commanders share direct control." : $"{CommanderView.Record(person)}. Their steering (stance, priorities, limits, Call me for) is in the MISSION panel.";
        }


        // ((1.0.1 package 7, item 5) He shifts his flag to `ship`: the tag moves at once (Refresh), and the sand line says so and why it matters.)
        private void MakeFlagship(Hull ship)
        {
            if (Promotions.MakeFlagship(_sim.State, ship) is string refused)
            {
                Game.Session.GameAlerts.Raise(refused);
                return;
            }
            FlagNote = Promotions.FlagShiftedLine(_sim.State, ship);
            Refresh();
        }

        // (0.22) A replenishment ship's load: "Load: 12,400 of 24,000 t of fuel, ..." (Sim/Replenishment), or null.
        private string CargoText(Hull ship)
        {
            ReplenishmentDefinition full = Replenishment.Capacity(_sim.State.Definition, ship.UnitIni);
            // (0.22 R4: a warning when the supply ships won't take from the port) Why it isn't loading here, while it waits.
            string waiting = full == null ? null : Replenishment.Waiting(_sim.State, TaskForce, ship);
            return full == null ? null : $"Load: {Replenishment.Describe(ship.Cargo, full)}" + (waiting != null ? $" · can't load here: {waiting}" : "");
        }

        private ShipDetail Detail(Hull ship, int index)
        {
            var (abbreviation, type, className) = UnitCatalog.TypeOf(ship.UnitIni);
            var detail = new ShipDetail
            {
                Ship = ship,
                Name = ship.Name,
                Type = string.IsNullOrEmpty(type) ? className : $"{className} · {type}",
                Role = index == 0 ? "Leader" : FormationViewModel.Describe(Formations.StationOf(TaskForce, index)),
                Placeholder = string.IsNullOrEmpty(abbreviation) ? "?" : abbreviation,
                Profile = UnitImages.Profile(ship.UnitIni),
                WeaponsButtonVisibility = _sim.Catalog.Ship(ship.UnitIni).Unarmed ? Visibility.Collapsed : Visibility.Visible,
                AirGroup = AirGroupText(ship),
                Cargo = CargoText(ship),
                Temporary = _sim.Admiralty.LoanLine(ship),
            };
            detail.WeaponsCommand = Command("Weapons", detail.Toggle);
            detail.MakeFlagshipCommand = Command("Make flagship", () =>
            {
                if (_sim.State.TaskForces.Contains(TaskForce) && Ships.Contains(detail) && TaskForce.Ships.Contains(detail.Ship))
                    MakeFlagship(detail.Ship);
            });
            detail.ReferenceVisibility = UnitReference.Available(ship.UnitIni) ? Visibility.Visible : Visibility.Collapsed;
            detail.ReferenceCommand = Command("Unit reference", () =>
            {
                if (!Ships.Contains(detail) || !TaskForce.Ships.Contains(detail.Ship)) return;
                if (!UnitReference.Open(detail.Ship.UnitIni))
                    Game.Session.GameAlerts.Raise("The game's unit reference has no entry for it.");
            });
            return detail;
        }

        // "Air group in battle: 21 F-14A, 20 A-7E, 11 A-6E, 4 E-2C" (its hull's own if it has one), or null; (0.22) a carrier's as
        // it is now, "18/21 F-14A, ..." when short, and its magazine ("magazine 64 %").
        private string AirGroupText(Hull ship)
        {
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            List<(string Aircraft, int Count)> group = spec.AirGroupOf(ship.Variant, ship.Name);
            if (group.Count == 0)
                return null;
            if (!CarrierWings.Tracked(spec, ship))
                return "Air group in battle: " + string.Join(", ", group.OrderByDescending(g => g.Count).Select(g => $"{g.Count} {_sim.Catalog.Aircraft(g.Aircraft).DisplayName}"));
            List<(string Aircraft, int Count)> aboard = CarrierWings.Aboard(spec, ship);
            string Count((string Aircraft, int Count) full)
            {
                int now = aboard.First(a => a.Aircraft == full.Aircraft).Count;
                return $"{(now < full.Count ? $"{now}/{full.Count}" : $"{full.Count}")} {_sim.Catalog.Aircraft(full.Aircraft).DisplayName}";
            }
            // (0.24: the aircraft only aloft from her are no loss: CarrierWings.Lost.)
            int missing = CarrierWings.Lost(_sim.State, spec, ship), aloft = CarrierWings.AloftOf(_sim.State, ship);
            return "Air wing: " + string.Join(", ", group.OrderByDescending(g => g.Count).Select(Count))
                   + (aloft > 0 ? $" ({aloft} aloft)" : "")
                   + (missing > 0 ? $" ({missing} short)" : "")
                   + (CarrierWings.Capacity(spec, ship) != null ? $" · magazine {CarrierWings.MagazineLevel(spec, ship):P0}" : "");
        }

        private string Where(GeoPoint position) => _sim.Battles.Where(position);
    }
}
