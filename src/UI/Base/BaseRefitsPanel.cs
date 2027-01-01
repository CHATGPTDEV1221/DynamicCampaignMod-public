using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Base
{
    // (A ship of the Refits tab's list: its picture, flag, name, class · loadout, the short state on the right; picked by a click.)
    // ((Custom weapons)In port the state is her weapons' worth, "standard · 86 pts" or "custom · 107 pts"; in refit what the work is and the time left, amber.)
    public sealed class RefitShipRow : FleetPictureRow
    {
        private bool _selected;
        internal int ShipId;
        public string Sub { get; internal set; } = "";
        public string State { get; internal set; } = "";
        public bool Warn { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
    }

    // A group of the list: its head, the small note at its right ("weapons aboard"), and rows.
    public sealed class RefitShipGroup
    {
        public string Title { get; internal set; } = "";
        public string Note { get; internal set; } = "";
        public List<RefitShipRow> Rows { get; } = new List<RefitShipRow>();
    }

    // (The base screen's Refits tab, at a fleet base. (Custom weapons, CS-rules R6)
    // The custom refit: on the left the ships in port that can be refitted now (every one with weapons to change, standard or her own) and those in refit; on
    // the right the chosen ship's Fit row (her class's named fits, a locked one greyed with its rank), "Aboard now", the shared weapons editor (Kit/StoresEditor) with the Port holds
    // column, and pinned at the foot the card of the change: what goes in and out, the points, the time, Revert and REFIT, or Core's reason why not. A ship in refit: the work in hand
    // (CANCEL, then ABANDON). Below a fleet post, or at another fleet's base: her weapons read-only. Thin: every number and sentence of a refit is Core's (Sim/Refits.cs, Sim/Fits.cs).
    // ((Performance) Rebuilt only when an integer signature of what it shows changes (a tick with nothing new walks the port's groups in plain loops; with the tab away only the ships
    // in refit are counted); the editor's edits survive a rebuild (it is loaded again only when the chosen ship or what she carries changes); the card follows an edit, a fit
    // picked or a rebuild, nothing per frame.)
    public sealed class BaseRefitsPanel : ViewModel
    {
        // ((Custom weapons)Below this width of the window the list stands above the editor: the editor with Port holds wants about 760 beside a 400 list.)
        public const double StackBelow = 1600;
        // The list's widest (470) and the right column's least beside it.
        public const float ListMost = 470, RightLeast = 760;
        private readonly CampaignSim _sim;
        private readonly BaseDefinition _base;
        private readonly IFleetPictures _pictures;
        private readonly System.Func<bool> _ordersAllowed;
        private readonly ViewSignature _signature = new ViewSignature(), _hubGate = new ViewSignature();
        private bool _hub;
        private int _counted = -1, _selectedId;
        // The chosen ship as built, the named fit picked in the Fit row, and what the editor was loaded from (her id, loadout and fit), 0: nothing loaded.
        private TaskForce _group;
        private Hull _ship;
        private ShipSpec _spec;
        private string _picked;
        private long _editorKey;
        // The port's needs of the editor's fit by supply class, for the Port holds column, kept for the fit it was asked of (the editor makes a new fit on each change).
        private ShipFit _needFit;
        private string _needLoadout;
        private Dictionary<string, int> _need = new Dictionary<string, int>();

        internal BaseRefitsPanel(CampaignSim sim, BaseDefinition b, IFleetPictures pictures, System.Func<bool> ordersAllowed)
        {
            _sim = sim;
            _base = b;
            _pictures = pictures;
            _ordersAllowed = ordersAllowed;
            ShipsTitle = $"Ships at {b.name}";
            CancelCommand = Command("Cancel a refit", CancelChosen);
            RefitCommand = Command("Order the refit", Order);
            RevertCommand = Command("Revert to what she has", Revert);
            // ((Custom weapons)The editor shared with the Shipyard, its Port holds column on.)
            Editor = new StoresEditor(sim.Catalog) { HasReference = pictures.HasReference, OpenReference = pictures.OpenReference, PortHolds = PortHold };
            Editor.Changed += () => { FillCard(); RememberEdit(); };
        }

        public string ShipsTitle { get; }
        public ObservableCollection<RefitShipGroup> Groups { get; } = new ObservableCollection<RefitShipGroup>();
        public ICommand CancelCommand { get; }
        public ICommand RefitCommand { get; }
        public ICommand RevertCommand { get; }
        public StoresEditor Editor { get; }

        // ---- What the right side shows: one of these modes for the chosen ship ----
        private enum Mode { None, Port, Work, ReadOnly }
        private Mode _mode;
        private bool _pools, _changes, _canRefit;
        private string _reviewed;
        private int _editVersion;
        private readonly Dictionary<int, (int Version, string Unit, string Picked, ShipFit Fit)> _drafts = new();

        private bool Pending(int id) => _sim.GuestView && _sim.RemoteSeat?.Pending.Blocked(DecisionGuard.RefitKey(id)) == true;

        private void RememberEdit()
        {
            if (!_sim.GuestView || _ship == null) return;
            _editVersion++;
            if (_changes)
                _drafts[_ship.Id] = (_editVersion, _ship.UnitIni, _picked, _pools ? Editor.Stored?.Copy() : null);
            else _drafts.Remove(_ship.Id);
        }

        private Decision Request(bool cancel) => new Decision
        {
            Kind = cancel ? "cancel-refit" : "refit", Place = _base.id, Id = _group.Id, Target = _ship.Id,
            Text = cancel ? null : _picked, Fit = !cancel && _pools ? Editor.Stored?.Copy() : null
        };

        private bool StillReviewed(Decision decision)
        {
            if (_reviewed != null && _reviewed == DecisionGuard.Expected(_sim, decision)) return true;
            _signature.Reset();
            Update(true);
            Message = "The refit changed. Review the current terms.";
            return false;
        }

        private void Submit(bool cancel)
        {
            if (_ship == null || Pending(_ship.Id)) return;
            var decision = Request(cancel);
            if (!StillReviewed(decision)) return;
            decision.Expected = _reviewed;
            int version = _drafts.TryGetValue(decision.Target, out var submitted) ? submitted.Version : 0;
            string error = _sim.Decide(decision, result =>
            {
                bool same = version == (_drafts.TryGetValue(decision.Target, out var current) ? current.Version : 0);
                if (same && result == null && !cancel) _drafts.Remove(decision.Target);
                if (_selectedId != decision.Target) return;
                Message = same ? result ?? (cancel ? "Refit cancelled." : "Refit confirmed.")
                    : "The previous request finished. Review your newer changes.";
                _signature.Reset();
                Update(true);
            });
            Message = error ?? "Waiting for the host to confirm the refit.";
            _signature.Reset();
            Update(true);
        }

        private string _shipsNote = "", _others = "", _chosenTitle = "", _chosenNote = "", _closed = "", _closedSub = "", _message = "", _to = "", _paid = "", _due = "", _cancelText = "",
            _cancelNote = "", _keeps = "", _keepsEnd = "", _stopped = "", _aboard = "", _quiet = "", _cardPoints = "", _cardTime = "", _refitText = "REFIT", _refitWhy = "", _outside = "";
        private double _share;
        private bool _canCancel;
        public string ShipsNote { get => _shipsNote; private set => Set(ref _shipsNote, value); }
        public string Others { get => _others; private set { if (Set(ref _others, value ?? "")) OnChanged(nameof(OthersVisibility)); } }
        public Visibility OthersVisibility => _others.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string ChosenTitle { get => _chosenTitle; private set => Set(ref _chosenTitle, value); }
        public string ChosenNote { get => _chosenNote; private set => Set(ref _chosenNote, value); }
        public Visibility ChosenVisibility => _mode != Mode.None ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoneVisibility => _mode == Mode.None ? Visibility.Visible : Visibility.Collapsed;

        // Read-only (view 4): why, and the second sentence; "": open.
        public string Closed { get => _closed; private set { if (Set(ref _closed, value ?? "")) OnChanged(nameof(ClosedVisibility)); } }
        public string ClosedSub { get => _closedSub; private set { if (Set(ref _closedSub, value ?? "")) OnChanged(nameof(ClosedSubVisibility)); } }
        public Visibility ClosedVisibility => _closed.Length > 0 && _mode != Mode.None ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ClosedSubVisibility => _closed.Length > 0 && _closedSub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // (The chosen ship's group outside the Career post: whose it is, once, over the editor (REFIT greyed "Outside your command"); "": none.)
        public string Outside { get => _outside; private set { if (Set(ref _outside, value ?? "")) OnChanged(nameof(OutsideVisibility)); } }
        public Visibility OutsideVisibility => _outside.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- A ship in port (views 3 and 4) ----
        public Visibility InPortVisibility => _mode == Mode.Port ? Visibility.Visible : Visibility.Collapsed;
        // The Fit row: her class's named fits as segments (shown with two or more), the one loaded on.
        public ObservableCollection<FitChoice> FitChoices { get; } = new ObservableCollection<FitChoice>();
        public Visibility FitVisibility => _mode == Mode.Port && FitChoices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        // "Aboard now: Harpoon 6 · Standard SM-1MR 34 · Mk 46 Mod 5 16": her full load in her pools, short names.
        public string Aboard { get => _aboard; private set => Set(ref _aboard, value); }
        // The editor (a class with pools), or the line of a class refitted by named fits only.
        public Visibility EditorVisibility => _mode == Mode.Port && _pools ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoPoolsVisibility => _mode == Mode.Port && !_pools ? Visibility.Visible : Visibility.Collapsed;
        public string NoPoolsText => "Her class's weapons change by named fit only: pick one above.";
        // The card of the change, pinned at the foot; with nothing changed a quiet line instead.
        public Visibility CardVisibility => _mode == Mode.Port && _changes ? Visibility.Visible : Visibility.Collapsed;
        public Visibility QuietVisibility => _mode == Mode.Port && !_changes ? Visibility.Visible : Visibility.Collapsed;
        public string Quiet { get => _quiet; private set => Set(ref _quiet, value); }
        public ObservableCollection<StoresWeaponRun> ChangeRuns { get; } = new ObservableCollection<StoresWeaponRun>();
        public ObservableCollection<string> CardLines { get; } = new ObservableCollection<string>();
        public string CardPoints { get => _cardPoints; private set => Set(ref _cardPoints, value); }
        public string CardTime { get => _cardTime; private set => Set(ref _cardTime, value); }
        public string RefitText { get => _refitText; private set => Set(ref _refitText, value); }
        public bool CanRefit => _canRefit;
        // Its tooltip: what pressing it does, or (greyed) why not.
        public string RefitTip => _canRefit ? "Order it: paid now, she can't sail until it is done" : _refitWhy.Length > 0 ? _refitWhy : "Nothing to order";
        // Core's reason REFIT is greyed, in the warning colour under it; "": none.
        public string RefitWhy { get => _refitWhy; private set { if (Set(ref _refitWhy, value ?? "")) OnChanged(nameof(RefitWhyVisibility)); } }
        public Visibility RefitWhyVisibility => _refitWhy.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- Read-only (view 4): her weapons as a plain line, no editor, no REFIT ----
        public Visibility ReadOnlyVisibility => _mode == Mode.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<StoresWeaponRun> ReadOnlyRuns { get; } = new ObservableCollection<StoresWeaponRun>();

        // ---- The work in hand on the chosen ship ----
        public Visibility WorkVisibility => _mode == Mode.Work ? Visibility.Visible : Visibility.Collapsed;
        public string To { get => _to; private set => Set(ref _to, value); }
        public ObservableCollection<StoresWeaponRun> ToRuns { get; } = new ObservableCollection<StoresWeaponRun>();
        public string Paid { get => _paid; private set => Set(ref _paid, value); }
        public string Due { get => _due; private set => Set(ref _due, value); }
        public double Share { get => _share; private set => Set(ref _share, value); }
        public string CancelText { get => _cancelText; private set => Set(ref _cancelText, value); }
        public string CancelNote { get => _cancelNote; private set => Set(ref _cancelNote, value); }
        public Visibility CancelVisibility => _canCancel ? Visibility.Visible : Visibility.Collapsed;
        public string Keeps { get => _keeps; private set => Set(ref _keeps, value); }
        public ObservableCollection<StoresWeaponRun> KeepsWeapons { get; } = new ObservableCollection<StoresWeaponRun>();
        public string KeepsEnd { get => _keepsEnd; private set => Set(ref _keepsEnd, value); }
        public string Stopped { get => _stopped; private set { if (Set(ref _stopped, value ?? "")) OnChanged(nameof(StoppedVisibility)); } }
        public Visibility StoppedVisibility => _stopped.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string StoppedRest => "The time left stands still, as repairs do.";

        // The last answer to a REFIT or a CANCEL, "" none.
        public string Message { get => _message; private set { if (Set(ref _message, value ?? "")) OnChanged(nameof(MessageVisibility)); } }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ((Custom weapons)Side by side: the list (its own scroll, at most 470) and the right column (its own scroll, the card pinned under it, at least 760); in a
        // narrow window one scroll holds the list, the head and the editor, the card pinned under it.)
        private bool _stacked;
        internal bool Stacked
        {
            get => _stacked;
            set
            {
                if (_stacked == value)
                    return;
                _stacked = value;
                foreach (string name in new[] { nameof(SideVisibility), nameof(StackedVisibility), nameof(ListColumn), nameof(ListMaxWidth), nameof(GapColumn), nameof(RightMinWidth),
                             nameof(RightColumn), nameof(RightSpan), nameof(RightRule), nameof(RightPadding) })
                    OnChanged(name);
            }
        }
        public Visibility SideVisibility => _stacked ? Visibility.Collapsed : Visibility.Visible;
        public Visibility StackedVisibility => _stacked ? Visibility.Visible : Visibility.Collapsed;
        public GridLength ListColumn => _stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        public float ListMaxWidth => _stacked ? 0 : ListMost;
        public GridLength GapColumn => new GridLength(_stacked ? 0 : 24);
        public float RightMinWidth => _stacked ? 0 : RightLeast;
        public int RightColumn => _stacked ? 0 : 2;
        public int RightSpan => _stacked ? 3 : 1;
        public Thickness RightRule => _stacked ? new Thickness(0) : new Thickness(1, 0, 0, 0);
        public Thickness RightPadding => _stacked ? new Thickness(0) : new Thickness(22, 0, 0, 0);

        // The tab's count: "1 in refit"; the tab shows at a fleet base, and at a port with work still in hand after it stopped being one (its Cancel stays in reach).
        internal string TabCount { get; private set; } = "";
        internal bool Available { get; private set; }
        internal int Builds { get; private set; }

        private bool InPortHere(TaskForce t) => t.PortId == _base.id && t.Convoy == null && _sim.State.IsPlayerSide(t.SideId);

        public override void Refresh() => Update(true);

        // Whether it was built again. `shown` false (another tab on): the count and whether the tab shows, nothing more.
        internal bool Update(bool shown)
        {
            CampaignState state = _sim.State;
            long hour = state.Now.Ticks / System.TimeSpan.TicksPerHour;
            bool ours = state.IsPlayerSide(state.OwnerOf(_base.id));
            // (Asked again on the hour, or as the lanes or the holder change: it reads the sectors, too much for four times a second.)
            if (_hubGate.Begin().Add(_sim.Lanes.Version).Add(state.FleetBasesVersion).Add(state.OwnersVersion).Add(hour).Add(ours).Changed())
                _hub = ours && SupplyChain.IsHub(state, _base);
            int inRefit = 0;
            long struck = shown && LandSites.RepairsStoppedUntil(state, _base.id) is System.DateTime until ? until.Ticks : 0;
            ViewSignature signature = shown ? _signature.Begin().Add(state.PointsOf(state.PlayerSideId)).Add(ours).Add(_hub).Add(_ordersAllowed()).Add(_sim.Shipyards.RankOf(state.PlayerSideId))
                .Add(Career.On(state) ? state.Command?.PlayerNodeId ?? 0 : 0).Add(BaseScreenViewModel.StockHash(state.StockOf(_base.id))).Add(struck)
                // ((Tutorial fixes) The lesson now (0: none run): REFIT lights up as the lessons end (FillCard).
                .Add(Map.LessonMarks.Signature(state)) : null;
            foreach (TaskForce t in state.TaskForces)
            {
                if (!InPortHere(t))
                    continue;
                // ((Custom weapons)A group berthing is out of the list until its 2 h are up: whether it still is, not the minutes.)
                signature?.Add(t.Id).Add(t.SailWhenCalm).Add(t.InPortSince.Ticks).Add(Career.MayOrder(state, t)).Add((state.Now - t.InPortSince).TotalHours < Logistics.BerthHours);
                foreach (Hull ship in t.Ships)
                {
                    if (ship.RefitTo != null)
                        inRefit++;
                    // (Whether the button's refund still holds: the panel otherwise reads again only on the hour.)
                    if (signature != null)
                        signature.Add(ship.Id).Add(ship.Damage, 1000).Add(BaseScreenViewModel.Text(ship.Loadout)).Add(FitHash(ship.Fit)).Add(BaseScreenViewModel.Text(ship.RefitTo)).Add(FitHash(ship.RefitFit))
                            .Add(ship.RefitGeneration).Add(ship.RefitPaid).Add(ship.RefitHoursLeft, 1).Add(BaseScreenViewModel.Values(ship.Ammo)).Add(ship.LoanedFor).Add(ship.RefitTo != null && _sim.Refits.Refundable(ship));
                }
            }
            if (inRefit != _counted)
            {
                _counted = inRefit;
                TabCount = inRefit > 0 ? $"{inRefit} in refit" : "";
            }
            Available = _hub || inRefit > 0;
            if (signature == null)
                return false;
            // (The editor's refusal put away once its seconds are up.)
            Editor.Expire();
            // (By the clock only for what reads by it, so an idle tab keeps its rows (a rebuild loses hover and clicks at speed): the time left and a struck dock's on the hour.)
            signature.Add(inRefit > 0 || struck != 0 ? hour : 0L);
            if (!signature.Changed())
                return false;
            Build(state);
            return true;
        }

        // A fit as an integer (the order of its pools and weapons doesn't matter); 0 for none.
        private static int FitHash(ShipFit fit)
        {
            if (fit == null)
                return 0;
            int hash = 1;
            foreach (KeyValuePair<string, Dictionary<string, int>> pool in fit.Pools)
                hash ^= unchecked(BaseScreenViewModel.Text(pool.Key) * 31 + BaseScreenViewModel.Values(pool.Value));
            return hash;
        }

        private RefitShipRow Row(TaskForce t, Hull ship, string stateText, bool warn)
        {
            var (abbreviation, _, className) = _pictures.TypeOf(ship.UnitIni);
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            int id = ship.Id;
            return new RefitShipRow
            {
                ShipId = id, Name = ship.Name, Sub = $"{className} · {Refits.CurrentName(spec, ship)}", State = stateText, Warn = warn, Profile = _pictures.Profile(ship.UnitIni),
                Placeholder = string.IsNullOrEmpty(abbreviation) ? spec.TypeAbbr : abbreviation,
                Flag = _pictures.Flag(Flags.InBattle(_sim.State, _sim.Catalog, t, ship)),
                SelectCommand = Command("Pick a ship to refit", () => Select(id)),
            };
        }

        private static string Current(ShipSpec spec, Hull ship) => ship.Loadout ?? spec.DefaultLoadout;

        // ((Custom weapons)A ship in port: her weapons' worth, "standard · 86 pts" or "custom · 107 pts"; a class without pools has no round prices: its named fit only.)
        private static string WorthState(ShipSpec spec, Hull ship) =>
            !Fits.HasPools(spec, Current(spec, ship)) ? "named fits only" : $"{(ship.Fit != null ? "custom" : "standard")} · {Fits.Value(spec, Current(spec, ship), ship.Fit):N0} pts";

        // A ship in refit: "8 rounds to swap" (or "to Late" for a change of launchers, or of a class refitted by named fits), and the time left.
        private string WorkState(TaskForce t, Hull ship, ShipSpec spec)
        {
            RefitOffer target = _sim.Refits.Quote(t, ship, ship.RefitTo, ship.RefitFit);
            string what = target == null || target.OtherLaunchers || !Fits.HasAnyPools(spec) || ship.RefitTo != Current(spec, ship)
                ? $"to {Refits.LoadoutName(ship.RefitTo)}" : $"{target.In + target.Off} round{(target.In + target.Off == 1 ? "" : "s")} to swap";
            return $"{what}\n{Refits.Left(ship.RefitHoursLeft)} left";
        }

        // ((Custom weapons)The line under the list: the ships here not listed, and why in general, only the reasons that apply (Refits.ShipRefused's: damaged,
        // berthed under 2 h; and those with no refit at all).)
        internal static string OthersText(int damaged, int berthing, int none, int lent)
        {
            int waiting = damaged + berthing;
            var sentences = new List<string>();
            if (waiting > 0)
            {
                var why = new List<string>();
                if (damaged > 0)
                    why.Add("damaged");
                if (berthing > 0)
                    why.Add($"berthed under {Logistics.BerthHours:0} hours");
                sentences.Add($"{waiting} other ship{(waiting == 1 ? " here is" : "s here are")} {string.Join(", or ", why)}: listed once {(waiting == 1 ? "it" : "they")} can be refitted.");
            }
            int never = none + lent;
            if (never > 0)
            {
                var why = new List<string>();
                if (none > 0)
                    why.Add(never == 1 ? "has no weapons to change" : "have no weapons to change");
                if (lent > 0)
                    why.Add(never == 1 ? "is lent for an order" : "are lent for an order");
                sentences.Add($"{never} {(waiting > 0 ? "more" : "other")} ship{(never == 1 ? "" : "s")} here {string.Join(", or ", why)}.");
            }
            return string.Join(" ", sentences);
        }

        private void Select(int id)
        {
            _selectedId = id;
            Message = Pending(id) ? "Waiting for the host to confirm the refit." : "";
            _signature.Reset();
            Update(true);
        }

        private void Build(CampaignState state)
        {
            Builds++;
            // (Edits never vanish unsaid: the ship with changes pending, told below when they are dropped.)
            Hull pending = _mode == Mode.Port && _changes ? _ship : null;
            long keptKey = _editorKey;
            Refits refits = _sim.Refits;
            var (closed, sub) = refits.Closed(_base);
            Closed = closed;
            ClosedSub = sub;
            ShipsNote = _hub ? "a fleet base" : "no longer a fleet base";
            var port = new RefitShipGroup { Title = "In port", Note = "weapons aboard" };
            var work = new RefitShipGroup { Title = "In refit" };
            var byId = new Dictionary<int, (TaskForce Group, Hull Ship)>();
            int damaged = 0, berthing = 0, none = 0, lent = 0;
            foreach (TaskForce t in state.TaskForces)
            {
                if (!InPortHere(t))
                    continue;
                bool groupBerthing = (state.Now - t.InPortSince).TotalHours < Logistics.BerthHours;
                foreach (Hull ship in t.Ships)
                {
                    ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                    if (ship.RefitTo != null)
                        work.Rows.Add(Row(t, ship, WorkState(t, ship, spec), true));
                    else if (!refits.Refittable(t, ship))
                    {
                        if (ship.LoanedFor != 0)
                            lent++;
                        else
                            none++;
                        continue;
                    }
                    else if (ship.Damage > 0)
                    {
                        damaged++;
                        continue;
                    }
                    else if (groupBerthing)
                    {
                        berthing++;
                        continue;
                    }
                    else
                        port.Rows.Add(Row(t, ship, WorthState(spec, ship), false));
                    byId[ship.Id] = (t, ship);
                }
            }
            if (!byId.ContainsKey(_selectedId))
                _selectedId = port.Rows.Count > 0 ? port.Rows[0].ShipId : work.Rows.Count > 0 ? work.Rows[0].ShipId : 0;
            Groups.Clear();
            foreach (RefitShipGroup group in new[] { port, work })
            {
                foreach (RefitShipRow row in group.Rows)
                    row.Selected = row.ShipId == _selectedId;
                if (group.Rows.Count > 0)
                    Groups.Add(group);
            }
            Others = OthersText(damaged, berthing, none, lent);

            bool has = byId.TryGetValue(_selectedId, out var chosen);
            Mode mode = !has ? Mode.None : chosen.Ship.RefitTo != null ? Mode.Work : _closed.Length > 0 ? Mode.ReadOnly : Mode.Port;
            _group = has ? chosen.Group : null;
            _ship = has ? chosen.Ship : null;
            _spec = has ? _sim.Catalog.Ship(chosen.Ship.UnitIni) : null;
            Outside = has && _closed.Length == 0 ? Career.OutsideText(state, chosen.Group) : "";
            ToRuns.Clear();
            KeepsWeapons.Clear();
            ReadOnlyRuns.Clear();
            if (mode != Mode.Port)
            {
                _editorKey = 0;
                if (Editor.Loaded)
                    Editor.Clear();
                FitChoices.Clear();
                _changes = false;
            }
            if (has)
            {
                var (_, _, className) = _pictures.TypeOf(chosen.Ship.UnitIni);
                ChosenTitle = $"{chosen.Ship.Name} · {className}";
            }
            if (mode == Mode.Work)
            {
                ChosenNote = "in refit";
                FillWork(state, chosen.Group, chosen.Ship, _spec);
            }
            else if (mode == Mode.ReadOnly)
            {
                bool pools = Fits.HasPools(_spec, Current(_spec, chosen.Ship));
                ChosenNote = $"{Refits.CurrentName(_spec, chosen.Ship)} · {(pools && chosen.Ship.Fit != null ? "custom weapons" : "standard weapons")}";
                foreach (StoresWeaponRun run in WeaponRuns(_spec, chosen.Ship))
                    ReadOnlyRuns.Add(run);
            }
            else if (mode == Mode.Port)
            {
                ChosenNote = (Career.On(state) ? _sim.Shipyards.Rank(state.PlayerSideId).name : $"Shipyard tier {_sim.Shipyards.RankOf(state.PlayerSideId) + 1} of {_sim.Shipyards.RanksOf(state.PlayerSideId).Count}")
                             + $" · {state.PointsOf(state.PlayerSideId):N0} points";
                string current = Current(_spec, chosen.Ship);
                long key = FleetList.Mix(FleetList.Mix(chosen.Ship.Id, BaseScreenViewModel.Text(current)), FitHash(chosen.Ship.Fit));
                if (key == 0)
                    key = 1;
                if (key != _editorKey)
                {
                    _editorKey = key;
                    _picked = current;
                    if (_sim.GuestView && _drafts.TryGetValue(_ship.Id, out var draft) && draft.Unit == _ship.UnitIni)
                    {
                        _picked = draft.Picked;
                        LoadEditor();
                        if (_pools) Editor.Load(_spec, _picked, draft.Fit, _ship.Fit ?? Fits.Standard(_spec, current));
                    }
                    else LoadEditor();
                }
                else
                    // (A rebuild keeps the edits; the port's figures in Port holds follow the stock.)
                    Editor.Refill();
                FillFitRow();
                Aboard = AboardText(_spec, chosen.Ship);
            }
            bool reloaded = mode == Mode.Port && _editorKey != keptKey;
            SetMode(mode);
            if (mode == Mode.Port)
                FillCard();
            // (Another ship picked, hers out of the list (damaged, sailed), or what she carries changed: "USS Wadsworth's changes were dropped.")
            if (!_sim.GuestView && pending != null && (mode != Mode.Port || _ship != pending || reloaded))
                Message = $"{pending.Name}'s changes were dropped.";
        }

        private void SetMode(Mode mode)
        {
            _mode = mode;
            _pools = _spec != null && _picked != null && Fits.HasPools(_spec, _picked);
            foreach (string name in new[] { nameof(ChosenVisibility), nameof(NoneVisibility), nameof(ClosedVisibility), nameof(InPortVisibility), nameof(FitVisibility), nameof(EditorVisibility),
                         nameof(NoPoolsVisibility), nameof(CardVisibility), nameof(QuietVisibility), nameof(ReadOnlyVisibility), nameof(WorkVisibility) })
                OnChanged(name);
        }

        // ---- A ship in port: the Fit row, Aboard now, the editor ----

        // (Custom weapons) The editor on the picked named fit: her own weapons on her own fit, a named fit's standard ones on another (a shortcut, priced and timed
        // as the change it is); the amber discs and Revert against what she has now.
        private void LoadEditor()
        {
            string current = Current(_spec, _ship);
            _pools = Fits.HasPools(_spec, _picked);
            if (!_pools)
            {
                if (Editor.Loaded)
                    Editor.Clear();
                return;
            }
            Editor.Load(_spec, _picked, _picked == current ? _ship.Fit : null, _ship.Fit ?? Fits.Standard(_spec, current));
        }

        // (Custom weapons; as the Shipyard's Fit row) Her class's named fits; the one loaded on; one her rank doesn't allow greyed, "at Admiral", its rank in its
        // tooltip, its click doing nothing. Hers is always open.
        private void FillFitRow()
        {
            FitChoices.Clear();
            List<ShipLoadout> loadouts = Refits.LoadoutsOf(_spec);
            if (loadouts.Count < 2)
                return;
            Shipyards yards = _sim.Shipyards;
            CatalogueEntry entry = _sim.Refits.EntryOf(_group.SideId, _ship.UnitIni);
            string current = Current(_spec, _ship);
            foreach (ShipLoadout l in loadouts)
            {
                string name = l.Name;
                bool open = name == current || entry == null || yards.LoadoutUnlocked(entry, name);
                string lockText = open ? "" : $"at {(Career.On(_sim.State) ? yards.LoadoutUnlockedAt(entry, name).name : yards.GateOf(yards.LoadoutUnlockedAt(entry, name)))}";
                FitChoices.Add(new FitChoice
                {
                    Name = Refits.TitleOf(l),
                    Lock = lockText,
                    Unlocked = open,
                    On = name == _picked,
                    Tip = !open ? $"Unlocks {lockText}" : name == current ? "Her fit now" : "Load this fit's standard weapons",
                    Command = Command("Choose the fit", () =>
                    {
                        if (open)
                            Pick(name);
                    }),
                });
            }
        }

        private void Pick(string loadout)
        {
            if (_mode != Mode.Port || loadout == _picked)
                return;
            _picked = loadout;
            Message = "";
            LoadEditor();
            FillFitRow();
            SetMode(_mode);
            FillCard();
            RememberEdit();
        }

        // The card's Revert: back to what she has now, her own fit on her own named fit.
        private void Revert()
        {
            if (_mode != Mode.Port)
                return;
            _picked = Current(_spec, _ship);
            Message = "";
            LoadEditor();
            FillFitRow();
            SetMode(_mode);
            FillCard();
            RememberEdit();
        }

        // ((Custom weapons)"Harpoon" for "RGM-84A Harpoon", "Standard SM-1MR" for "RIM-66B Standard SM-1MR": the designation dropped where the name has more.)
        internal static string ShortName(string name)
        {
            int space = name?.IndexOf(' ') ?? -1;
            if (space <= 0)
                return name ?? "";
            string first = name.Substring(0, space);
            return first.IndexOf('-') >= 0 && first.Any(char.IsDigit) ? name.Substring(space + 1) : name;
        }

        // A weapon counted in a refit (CS-rules R6: guns, CIWS, chaff and decoys keep their standard load, free).
        private bool Counted(string key)
        {
            AmmoCategory category = _sim.Catalog.AmmoCategory(key);
            return category != AmmoCategory.Gun && category != AmmoCategory.Countermeasure;
        }

        // Her full load in her pools, in their order (a class without pools: her counted weapons).
        private List<(string Key, int Rounds)> HerWeapons(ShipSpec spec, Hull ship)
        {
            var list = new List<(string, int)>();
            string current = Current(spec, ship);
            if (Fits.HasPools(spec, current))
            {
                Dictionary<string, int> rounds = Fits.PoolRounds(spec, current, ship.Fit);
                var seen = new HashSet<string>();
                foreach (StorePool pool in spec.PoolsFor(current))
                    foreach (KeyValuePair<string, int> e in Fits.Contents(pool, ship.Fit))
                        if (e.Value > 0 && seen.Add(e.Key))
                            list.Add((e.Key, rounds[e.Key]));
                return list;
            }
            foreach (KeyValuePair<string, int> e in Logistics.FullLoad(spec, ship).OrderBy(e => _sim.Catalog.AmmoName(e.Key), System.StringComparer.Ordinal))
                if (e.Value > 0 && Counted(e.Key))
                    list.Add((e.Key, e.Value));
            return list;
        }

        // (What is aboard (Hull.Ammo), in her pools' order: "Harpoon 6" full, "Harpoon 2 of 6" short of her fit; a counted weapon aboard that her fit no longer
        // carries (an older save's) after them.)
        private string AboardText(ShipSpec spec, Hull ship)
        {
            var parts = new List<string>();
            foreach (var (key, rounds) in HerWeapons(spec, ship))
            {
                int aboard = Logistics.Aboard(ship, key);
                parts.Add(aboard >= rounds ? $"{ShortName(_sim.Catalog.AmmoName(key))} {aboard}" : $"{ShortName(_sim.Catalog.AmmoName(key))} {aboard} of {rounds}");
            }
            Dictionary<string, int> full = Logistics.FullLoad(spec, ship);
            foreach (KeyValuePair<string, int> e in ship.Ammo.OrderBy(e => e.Key, System.StringComparer.Ordinal))
                if (e.Value > 0 && Counted(e.Key) && !full.ContainsKey(e.Key))
                    parts.Add($"{ShortName(_sim.Catalog.AmmoName(e.Key))} {e.Value}");
            return parts.Count == 0 ? "Aboard now: no missiles, rockets or torpedoes" : "Aboard now: " + string.Join(" · ", parts);
        }

        // (View 4, read-only) Her weapons as a plain line, "RGM-84A Harpoon × 6 · …".
        private List<StoresWeaponRun> WeaponRuns(ShipSpec spec, Hull ship)
        {
            List<(string Key, int Rounds)> weapons = HerWeapons(spec, ship);
            var runs = weapons.Select(w => new StoresWeaponRun { Text = $"{_sim.Catalog.AmmoName(w.Key)} × {w.Rounds}" }).ToList();
            if (runs.Count == 0)
                runs.Add(new StoresWeaponRun { Text = "no missiles, rockets or torpedoes" });
            runs[runs.Count - 1].Last = true;
            return runs;
        }

        // ((Custom weapons)Port holds: the port's stock of the row's supply class, as the Stocks tab counts it, "42 anti-ship"; good when it covers the rounds of that
        // class the change adds, short in the warning colour when it doesn't, plain otherwise (Refits.Quote's Need, by class).)
        private (string Text, StoresHold State) PortHold(string weapon)
        {
            string key = SupplyClasses.KeyFor(_sim.Catalog, weapon);
            if (key == null)
                return ("—", StoresHold.Plain);
            int have = _sim.State.StockOf(_base.id).AmmoOf(key);
            string text = $"{have:N0} {ClassWord(key)}";
            Dictionary<string, int> need = NeedByClass();
            if (!need.TryGetValue(key, out int n) || n <= 0)
                return (text, StoresHold.Plain);
            return (text, have >= n ? StoresHold.Good : StoresHold.Short);
        }

        // "anti-ship", "anti-air", "land-attack", "torpedoes", "anti-submarine": the short words for a supply class.
        private static string ClassWord(string key) => SupplyClasses.OfKey(key) switch
        {
            SupplyClass.SurfaceToAir => "anti-air",
            SupplyClass.AntiSubmarine => "anti-submarine",
            SupplyClass.LandAttack => "land-attack",
            SupplyClass.AntiShip => "anti-ship",
            SupplyClass c => SupplyClasses.Lower(c),
        };

        private Dictionary<string, int> NeedByClass()
        {
            if (_ship == null || !Editor.Loaded)
                return _need;
            if (ReferenceEquals(_needFit, Editor.Fit) && _needLoadout == Editor.Loadout)
                return _need;
            _needFit = Editor.Fit;
            _needLoadout = Editor.Loadout;
            RefitOffer offer = _sim.Refits.Quote(_group, _ship, Editor.Loadout, Editor.Stored);
            _need = offer == null ? new Dictionary<string, int>() : SupplyClasses.ByClass(_sim.Catalog, offer.Need);
            return _need;
        }

        // ---- The card ----

        // The refit as edited: the picked named fit and the editor's fit (a class without pools: that fit's standard weapons).
        private RefitOffer Quoted() => _ship == null ? null : _sim.Refits.Quote(_group, _ship, _picked, _pools ? Editor.Stored : null);

        // ((Custom weapons)The card, from Core's quote: "Change: weapon +n · weapon −n", the points, the port, the berth, its points and time, REFIT or Core's
        // reason; with nothing changed the quiet line instead.)
        private void FillCard()
        {
            if (_mode != Mode.Port)
                return;
            ChangeRuns.Clear();
            CardLines.Clear();
            RefitOffer offer = Quoted();
            bool changes = offer != null && offer.Changes;
            Quiet = _pools ? "Change her weapons to see what a refit costs." : "Pick another fit to see what a refit costs.";
            bool can = false;
            if (changes)
            {
                Refits refits = _sim.Refits;
                RefitPreview preview = refits.Preview(_base, _group, _ship, offer);
                List<RefitWeapon> shown = preview.Changes.Where(c => c.Delta != 0).ToList();
                for (int i = 0; i < shown.Count; i++)
                    ChangeRuns.Add(new StoresWeaponRun { Text = shown[i].Name, Delta = shown[i].Delta > 0 ? $"+{shown[i].Delta}" : $"−{-shown[i].Delta}", Plus = shown[i].Delta > 0, Last = i == shown.Count - 1 });
                foreach (string line in CardText(offer, preview))
                    CardLines.Add(line);
                CardPoints = offer.Points > 0 ? $"{offer.Points:N0} pts" : offer.Points < 0 ? $"{-offer.Points:N0} pts back when done" : "no points";
                CardTime = offer.OtherLaunchers || !Fits.HasAnyPools(_spec) ? $"half the build time: {DaysText(offer.Days)}"
                    : $"{offer.In + offer.Off} round{(offer.In + offer.Off == 1 ? "" : "s")} · {Refits.Left(offer.Hours)}";
                RefitText = offer.Points > 0 ? $"REFIT · {offer.Points:N0} pts" : "REFIT";
                string refused = refits.Refused(_base, _group, _ship, offer);
                if (refused == null && !_ordersAllowed())
                    refused = "Not now";
                // ((Tutorial fixes: weather could not be opened but ships could be refitted) REFIT stood lit
                // with its price through every lesson and only its press was refused (Order). Greyed now as the Defences tab's rows are, with
                // their line under it: "Opens when the lessons end." The ships, the fits and the weapons stay to look at.
                refused ??= Lessons.OpensIn(_sim.State, Tutorial.LessonGates.Refit);
                RefitWhy = refused;
                can = refused == null;
            }
            else
                RefitWhy = "";
            if (_changes != changes)
            {
                _changes = changes;
                OnChanged(nameof(CardVisibility));
                OnChanged(nameof(QuietVisibility));
            }
            if (_sim.GuestView || SharedRecovery.OwnsCampaign(_sim))
            {
                _reviewed = changes ? DecisionGuard.RefitTerms(_sim.Refits, _group, _ship, Request(false), offer) : null;
                if (Pending(_ship.Id))
                {
                    can = false;
                    RefitWhy = "Waiting for the host.";
                }
            }
            _canRefit = can;
            OnChanged(nameof(CanRefit));
            OnChanged(nameof(RefitTip));
        }

        private static string DaysText(double days) => days == 1 ? "1 day" : $"{days.ToString("0.#", CultureInfo.InvariantCulture)} days";

        private static string PointsWord(int points) => $"{points:N0} point{(points == 1 ? "" : "s")}";

        // "Harpoon × 6 at 3.8", ", x2 beyond her standard load" (or "4 of them x2 …" where only some are).
        private string PriceText(RefitPrice p)
        {
            string text = $"{ShortName(_sim.Catalog.AmmoName(p.Key))} × {p.Rounds} at {p.Price.ToString("0.0", CultureInfo.InvariantCulture)}";
            if (p.Beyond <= 0 || p.Premium <= 1)
                return text;
            string times = $"x{p.Premium.ToString("0.#", CultureInfo.InvariantCulture)} beyond her standard load";
            return p.Beyond >= p.Rounds ? $"{text}, {times}" : $"{text}, {p.Beyond} of them {times}";
        }

        private string Listed(IEnumerable<RefitWeapon> weapons) => string.Join(", ", weapons.Select(w => $"{ShortName(w.Name)} × {System.Math.Abs(w.Delta)}"));

        // The card's plain lines: what the points are made of, what the port holds and gets back, that she can't sail.
        private List<string> CardText(RefitOffer offer, RefitPreview preview)
        {
            var lines = new List<string>();
            string current = Current(_spec, _ship);
            List<RefitWeapon> added = preview.Changes.Where(c => c.Delta > 0 && Counted(c.Key)).ToList(), off = preview.Changes.Where(c => c.Delta < 0 && Counted(c.Key)).ToList();
            if (!Fits.HasAnyPools(_spec))
                lines.Add($"A class refitted by named fits: {(int)System.Math.Round(Shipyards.UpgradeShare * 100)} % of her price, {Refits.PointsText(offer.Points)}.");
            else if (offer.OtherLaunchers)
            {
                // (A change of launchers only.)
                CatalogueEntry entry = _sim.Refits.EntryOf(_group.SideId, _ship.UnitIni);
                int worth = _sim.Shipyards.WorthOf(entry, _picked, offer.Fit), now = _sim.Shipyards.WorthOf(entry, current, _ship.Fit);
                lines.Add($"{Refits.LoadoutName(_picked)} with these weapons is worth {worth:N0} points, her {Refits.LoadoutName(current)} as she is {now:N0}.");
            }
            else
            {
                // (Core's figures unchanged: what goes in, what comes off (Refits.Quote's PointsIn, PointsOff), each weapon at its price in the loadout, its premium
                // said where some of its rounds are beyond her standard load.)
                var parts = new List<string>();
                List<RefitPrice> ins = offer.Prices.Where(p => p.Rounds > 0).ToList(), outs = offer.Prices.Where(p => p.Rounds < 0).ToList();
                if (ins.Count > 0)
                    parts.Add($"{string.Join(", ", ins.Select(PriceText))} = {PointsWord(offer.PointsIn)}.");
                if (outs.Count > 0)
                    parts.Add($"{string.Join(", ", outs.Select(p => $"{ShortName(_sim.Catalog.AmmoName(p.Key))} × {-p.Rounds}"))} taken off = {(offer.PointsOff == 0 ? "nothing" : PointsWord(offer.PointsOff))} back.");
                if (parts.Count > 0)
                    lines.Add(string.Join(" ", parts));
            }
            // (Another named fit's own difference (PointsHull), named when it isn't 0: "The Late fit's hull is worth 36 more.")
            if (Fits.HasAnyPools(_spec) && _picked != current && offer.PointsHull != 0)
                lines.Add($"The {Refits.LoadoutName(_picked)} fit's hull is worth {System.Math.Abs(offer.PointsHull):N0} {(offer.PointsHull > 0 ? "more" : "less")}.");
            // What the port holds of the rounds to add (when it holds them all: else Core's reason sits under REFIT), what goes back to its stock, what loads by the usual rearm.
            var port = new List<string>();
            List<RefitWeapon> held = added.Where(w => offer.Need.ContainsKey(w.Key)).ToList(), rearm = added.Where(w => !offer.Need.ContainsKey(w.Key)).ToList();
            if (held.Count > 0 && _sim.Refits.PortShort(_base, offer) == null)
                port.Add($"{_base.name} holds the {Listed(held)}.");
            // (Only what is still aboard goes back: no count of rounds she may have fired.)
            if (off.Count > 0)
                port.Add("What comes off goes back to its stock.");
            if (rearm.Count > 0)
                port.Add($"{Listed(rearm)} load by the usual rearm.");
            if (port.Count > 0)
                lines.Add(string.Join(" ", port));
            lines.Add($"{_ship.Name} can't sail during the work. Her group waits, or split her off on the Fleet tab.");
            return lines;
        }

        // REFIT: the picked named fit and the editor's fit to Refits.Order, paid (or paid for) as the card says.
        private void Order()
        {
            if (!_ordersAllowed() || _mode != Mode.Port || _ship == null)
                return;
            if (SharedRecovery.OwnsCampaign(_sim) && (!_canRefit || !StillReviewed(Request(false)))) return;
            RefitOffer offer = Quoted();
            if (offer == null)
                return;
            Hull ship = _ship;
            string current = Current(_spec, ship);
            // ((Tutorial lessons, the lock in the UI: purchases stay refused in lessons 1-6) A refit: the lessons' line until opened.)
            if (_sim.GuestView) { if (_canRefit) Submit(false); return; }
            string refused = Lessons.Refused(_sim.State, Tutorial.LessonGates.Refit) ?? _sim.Refits.Order(_base, _group, ship, _picked, _pools ? Editor.Stored : null);
            string what = offer.OtherLaunchers || !Fits.HasAnyPools(_spec) ? Refits.Left(offer.Hours) : $"{offer.In + offer.Off} rounds, {Refits.Left(offer.Hours)}";
            Message = refused ?? (_picked != current ? $"{ship.Name} to {offer.Name} at {_base.name}: {what}, {Refits.PointsText(offer.Points)}."
                : $"{ship.Name}'s refit at {_base.name}: {what}, {Refits.PointsText(offer.Points)}.");
            // (Ordered: her changes are the work now, not dropped.)
            if (refused == null)
                _changes = false;
            _signature.Reset();
            Update(true);
        }

        // ---- A ship in refit ----

        private void FillWork(CampaignState state, TaskForce group, Hull ship, ShipSpec spec)
        {
            Refits refits = _sim.Refits;
            string current = Current(spec, ship);
            RefitOffer target = refits.Quote(group, ship, ship.RefitTo, ship.RefitFit);
            // ((Custom weapons)What she is changing to: new weapons on her own named fit, or another named fit; the changes on a line under it.)
            To = ship.RefitTo == current && target != null && !target.OtherLaunchers && Fits.HasAnyPools(spec)
                ? $"New weapons · {target.In + target.Off} round{(target.In + target.Off == 1 ? "" : "s")} to swap"
                : $"To {Refits.LoadoutName(ship.RefitTo)}{(ship.RefitFit != null ? " · custom weapons" : "")}";
            if (target != null)
            {
                List<RefitWeapon> changes = refits.Preview(_base, group, ship, target).Changes.Where(c => c.Delta != 0).ToList();
                for (int i = 0; i < changes.Count; i++)
                    ToRuns.Add(new StoresWeaponRun { Text = changes[i].Name, Delta = changes[i].Delta > 0 ? $"+{changes[i].Delta}" : $"−{-changes[i].Delta}", Plus = changes[i].Delta > 0, Last = i == changes.Count - 1 });
            }
            System.DateTime due = refits.DueOf(group, ship);
            Due = $"done {due.ToString("ddd", CultureInfo.InvariantCulture)} {TimeText.At(due)} · {Refits.Left(ship.RefitHoursLeft)} left";
            // (Custom weapons, CS-rules R6: a refit's hours are its own now, kept at the order; an older save's by half the build time as before.)
            CatalogueEntry entry = refits.EntryOf(group.SideId, ship.UnitIni);
            double total = ship.RefitHoursTotal > 0 ? ship.RefitHoursTotal : entry == null ? ship.RefitHoursLeft : refits.DaysOf(entry) * 24;
            Share = total <= 0 ? 1 : System.Math.Max(0, System.Math.Min(1, 1 - ship.RefitHoursLeft / total));
            bool can = _closed.Length == 0 && _ordersAllowed() && Career.MayOrder(state, group) && ship.RefitPort == _base.id;
            if (_sim.GuestView || SharedRecovery.OwnsCampaign(_sim))
            {
                _reviewed = DecisionGuard.RefitTerms(refits, group, ship, Request(true));
                can &= !Pending(ship.Id);
            }
            if (_canCancel != can)
            {
                _canCancel = can;
                OnChanged(nameof(CancelVisibility));
            }
            bool refund = refits.Refundable(ship);
            // (Custom weapons, CS-rules R6: a refit she paid for is refunded in its first 24 h, then lost; one that would pay her pays only when done, so stopping it
            // costs nothing either way.)
            int paid = ship.RefitPaid;
            Paid = paid > 0 ? $"{paid:N0} points paid at the order." : paid < 0 ? $"{-paid:N0} points come to you when the work is done." : "No points either way.";
            CancelText = paid > 0 ? (refund ? $"CANCEL · {paid} points back" : "ABANDON · points lost") : "CANCEL · nothing to lose";
            // (Nothing said of a button that isn't there: a post below the fleet's, a group outside the post.)
            CancelNote = !can ? ""
                : paid < 0 ? $"Nothing is lost: the {-paid} points come only when the work is done. {ship.Name} keeps her old weapons and can sail."
                : paid == 0 ? $"Nothing is lost. {ship.Name} keeps her old weapons and can sail."
                : refund ? $"Full refund for {Refits.Left(refits.RefundHoursLeft(ship))} more. After that the button reads ABANDON and the points are gone."
                : $"The points are gone. {ship.Name} keeps her old weapons and can sail.";
            Keeps = $"Until the work is done {ship.Name} keeps her old weapons:";
            List<RefitWeapon> keeps = refits.Keeps(ship);
            for (int i = 0; i < keeps.Count; i++)
                KeepsWeapons.Add(new StoresWeaponRun { Text = $"{keeps[i].Name} × {keeps[i].Count}", Last = i == keeps.Count - 1 });
            KeepsEnd = $"In a battle at {_base.name} she fights with those.";
            Stopped = refits.StoppedLine(group);
        }

        // The chosen ship's Cancel, or Abandon.
        private void CancelChosen()
        {
            if (!_ordersAllowed())
                return;
            if (_sim.GuestView) { if (_mode == Mode.Work && _canCancel) Submit(true); return; }
            if (SharedRecovery.OwnsCampaign(_sim) &&
                (_mode != Mode.Work || !_canCancel || _ship == null || !StillReviewed(Request(true)))) return;
            foreach (TaskForce t in _sim.State.TaskForces)
            {
                if (!InPortHere(t))
                    continue;
                foreach (Hull ship in t.Ships)
                {
                    if (ship.Id != _selectedId || ship.RefitTo == null)
                        continue;
                    bool refund = _sim.Refits.Refundable(ship);
                    int paid = ship.RefitPaid;
                    string name = ship.Name;
                    string refused = _sim.Refits.Cancel(_base, t, ship);
                    Message = refused ?? (paid < 0 ? $"{name}'s refit is cancelled: the {-paid} points it would have paid are not paid."
                        : paid == 0 ? $"{name}'s refit is cancelled: nothing paid, nothing lost."
                        : refund ? $"{name}'s refit is cancelled: {paid} points back." : $"{name}'s refit is abandoned: the points are gone.");
                    _signature.Reset();
                    Update(true);
                    return;
                }
            }
        }
    }
}
