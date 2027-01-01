using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.7) A class of the catalogue as a row, the Career setup's Force step's look (its rows, the game's task force builder's):
    // flag, the game's profile 96 x 38 (its type's letters, faded, when the game has none), the class name and its type (a locked class dimmed,
    // the rank that unlocks it after its type), its price, build time and in service / limit; selected the orange tint and edge (TableRow).
    // ((Audit L17) Kept while its class is listed, its figures filled again in place: ProcurementViewModel.BuildCatalogue.)
    public sealed class ShipyardRow : Observable
    {
        internal CatalogueEntry Entry;
        // ((Rework G6) The class a Career player asks for (a stand-in has no Entry: Hold the Gap's navies); null in the theatre's list.)
        internal RequestClass Asked;
        private bool _selected, _serviceFull;
        private string _name, _type, _lock, _cost, _empty = "", _days, _service, _tip;
        private GridLength _emptyWidth = new GridLength(0);
        private float _opacity = 1f;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Type { get => _type; internal set => Set(ref _type, value); }
        // " · Rear Admiral": the rank that unlocks it, after its type; "" when unlocked.
        public string Lock { get => _lock; internal set => Set(ref _lock, value); }
        // ((Custom weapons) Today's price, with her standard weapons: the STANDARD column (COST on the other tabs).)
        public string Cost { get => _cost; internal set => Set(ref _cost, value); }
        // ((Custom weapons, CS-rules R3) The hull alone (Shipyards.EmptyCostOf), in sand; "" for a class without pools, and on the
        // Aircraft and Amphibious tabs, whose EMPTY column has no width (EmptyWidth).)
        public string Empty { get => _empty; internal set => Set(ref _empty, value); }
        public GridLength EmptyWidth
        {
            get => _emptyWidth;
            internal set
            {
                if (Set(ref _emptyWidth, value))
                    OnChanged(nameof(TwoPrices));
            }
        }
        // (Two prices: STANDARD plain beside EMPTY in sand; else COST alone in sand, as before.)
        public bool TwoPrices => _emptyWidth.Value > 0;
        public string Days { get => _days; internal set => Set(ref _days, value); }
        // (Rework A4: "in service n / limit") "4 / 6", the pool's for a pooled class; "" for a class without a limit.
        public string Service { get => _service; internal set => Set(ref _service, value); }
        public bool ServiceFull { get => _serviceFull; internal set => Set(ref _serviceFull, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public ImageSource Profile { get; internal set; }
        public ImageSource Flag { get; internal set; }
        public string Placeholder { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FlagVisibility => Flag != null ? Visibility.Visible : Visibility.Collapsed;
        public float Opacity { get => _opacity; internal set => Set(ref _opacity, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
    }

    // A type of the catalogue (Cruisers, Fighters...): its title and "3 classes, 2 unlocked"; it opens and closes.
    // ((Audit L17) Kept while its type is listed, its rows synced in place; opening or closing it only shows or hides them.)
    public sealed class ShipyardGroup : Observable
    {
        internal string Key;
        internal int Classes, Unlocked;
        // ((1.0.1 package 5, item 17: every unit shows, even one the player cannot buy yet) What opens the first class of
        // a type with none open ("Rear Admiral opens the first", "Asked for from Admiral)"); null when one is open.)
        internal string Opens;
        private string _summary = "";
        private bool _expanded;
        public string Title { get; internal set; }
        public string Summary { get => _summary; internal set => Set(ref _summary, value ?? ""); }
        public bool Expanded
        {
            get => _expanded;
            internal set
            {
                if (Set(ref _expanded, value))
                    OnChanged(nameof(RowsVisibility));
            }
        }
        public Visibility RowsVisibility => Expanded ? Visibility.Visible : Visibility.Collapsed;
        public ObservableCollection<ShipyardRow> Rows { get; } = new ObservableCollection<ShipyardRow>();
        public ICommand ToggleCommand { get; internal set; }
    }

    // A label and value line of the unit details ("WEAPONS", "8 Harpoon, ..."); Warn in the lock's amber (locked, at its limit).
    public sealed class DetailLine
    {
        public string Label { get; internal set; }
        public string Value { get; internal set; }
        public bool Warn { get; internal set; }
    }

    // ((Custom weapons) A line of the ship's price: "Hull, empty", "Weapons" ("Weapons · standard 86" when custom), "Troops", and
    // "Total" in bold sand over a rule.)
    public sealed class PriceLine
    {
        public string Label { get; internal set; } = "";
        public string Value { get; internal set; } = "";
        public bool Total { get; internal set; }
    }

    // ((1.0.3, B6; the table starting "A: at 0 (you add)") A type of the selected carrier's air wing, bought with
    // her: its name, under it its squadrons ("2 squadrons: 11 + 10"), "not in the Shipyard list: its value" or the rank lock; HER WING ("of 21");
    // − n + (from 0 to her count); EACH (its price per aircraft, Shipyards.WingPriceOf) and COST (n × each in sand, "—" at 0). A helicopter
    // row: its count and "always aboard, free", no buttons. Kept while the class is shown, its figures set in place on − and +.
    public sealed class WingRow : Observable
    {
        internal string Type;
        internal int Price;
        private int _count;
        private string _cost = "—";
        private bool _canMinus, _canPlus;
        public string Name { get; internal set; }
        public string Sub { get; internal set; } = "";
        public Visibility SubVisibility => string.IsNullOrEmpty(Sub) ? Visibility.Collapsed : Visibility.Visible;
        public string Full { get; internal set; }
        public string Each { get; internal set; } = "";
        public bool Helicopter { get; internal set; }
        public bool Locked { get; internal set; }
        public float Opacity => Locked ? 0.45f : 1f;
        public Visibility BuyVisibility => Helicopter ? Visibility.Collapsed : Visibility.Visible;
        public Visibility FreeVisibility => Helicopter ? Visibility.Visible : Visibility.Collapsed;
        public string Tip { get; internal set; }
        public int Count { get => _count; internal set { if (Set(ref _count, value)) OnChanged(nameof(CountText)); } }
        public string CountText => $"{_count}";
        public string Cost { get => _cost; internal set { if (Set(ref _cost, value)) OnChanged(nameof(CostSet)); } }
        public bool CostSet => _cost != "—";
        public bool CanMinus { get => _canMinus; internal set => Set(ref _canMinus, value); }
        public bool CanPlus { get => _canPlus; internal set => Set(ref _canPlus, value); }
        // (What − and + say, greyed too: why not.)
        private string _minusTip = "", _plusTip = "";
        public string MinusTip { get => _minusTip; internal set => Set(ref _minusTip, value); }
        public string PlusTip { get => _plusTip; internal set => Set(ref _plusTip, value); }
        public ICommand MinusCommand { get; internal set; }
        public ICommand PlusCommand { get; internal set; }
    }

    // A loadout of the selected ship class: its name and year, what it carries, whether it is unlocked (else the rank it needs), chosen or not
    // (the Career setup's loadout rows: the orange edge when chosen). ((Custom weapons) Kept for the Amphibious tab and a Career player asking:
    // the Ships tab has the Fit row instead, FitChoices.)
    public sealed class LoadoutRow
    {
        public string Name { get; internal set; }
        public string Weapons { get; internal set; }
        public string Lock { get; internal set; }
        public bool Chosen { get; internal set; }
        public bool Unlocked { get; internal set; }
        public float Opacity => Unlocked ? 1f : 0.5f;
        public Visibility LockVisibility => string.IsNullOrEmpty(Lock) ? Visibility.Collapsed : Visibility.Visible;
        public ICommand ChooseCommand { get; internal set; }
        // ((Rework G6) What the row says on hover: a class asked for comes as it is.)
        public string Tip { get; internal set; } = "Order in this loadout";
    }

    // A ship or flight on order: its profile, what and for where, when it arrives (or that it waits for a shipyard), its progress, and Cancel
    // within a day of ordering. (0.25, audit F38) Kept while its order is on, its figures and Cancel updated in place.
    public sealed class BuildRow : Observable
    {
        internal int OrderId;
        private string _name, _status;
        private double _done = -1;
        private GridLength _doneWidth = new GridLength(0.0001f, GridUnitType.Star), _leftWidth = new GridLength(1, GridUnitType.Star);
        private Visibility _cancelVisibility = Visibility.Collapsed;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Status { get => _status; internal set => Set(ref _status, value); }
        public ImageSource Profile { get; internal set; }
        public string Placeholder { get; internal set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaceholderVisibility => Profile == null ? Visibility.Visible : Visibility.Collapsed;
        // The bar's done and left parts as star widths (its width the column's).
        public GridLength DoneWidth { get => _doneWidth; private set => Set(ref _doneWidth, value); }
        public GridLength LeftWidth { get => _leftWidth; private set => Set(ref _leftWidth, value); }
        internal double Done
        {
            get => _done;
            set
            {
                if (Math.Abs(value - _done) < 0.001)
                    return;
                _done = value;
                DoneWidth = new GridLength((float)Math.Max(0.0001, value), GridUnitType.Star);
                LeftWidth = new GridLength((float)Math.Max(0.0001, 1 - value), GridUnitType.Star);
            }
        }
        // Cancel, its points back (0.22: Shipyards.Cancel, within a day of ordering).
        public ICommand CancelCommand { get; internal set; }
        public Visibility CancelVisibility { get => _cancelVisibility; internal set => Set(ref _cancelVisibility, value); }
    }

    // A row of the Join at drop-down: the port (or fleet) it joins at; chosen, its Command runs (the pick).
    public sealed class CountRow : Observable
    {
        private string _label;
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public ICommand Command { get; internal set; }
    }

    // The Shipyard window (the Orders panel until 0.22; Victory at Sea's shipyard). ((Rework Q1.7:
    // the window's width to wider columns) The header: "New ships and aircraft · paid when ordered, they join where JOIN AT says" and its KPIs:
    // AFTER THIS ORDER (the points left once the selected order is paid, "of" the points in hand; red when short), ON ORDER (the requisitions,
    // the next to arrive), CLASSES (the tab's classes unlocked, of all). Tabs Ships / Aircraft / Amphibious with their counts. Left: a nation
    // switch and Unlocked only, the classes by type (a group opens and closes) as the Career setup's Force step's rows, sortable by class, cost,
    // build time and in service. Right, in the game's builder's look: the selected class's profile, flag, name and price, its type line, its
    // label/value lines (only what the data has), How many (aircraft), Join at, Squadron, the ship's loadouts, the game's Unit reference and
    // ORDER · n pts in sand; the message; then the requisitions (profile, what, arrival, progress, Cancel).
    // The cuts: the header's 26 px points and the rank (the top bar has them), the tabs' hint and the empty requisitions'
    // prose (an (i) each), the hand-made tabs, the 172 x 118 class cards (48 px pictures, names trimmed at 136).
    // Refresh runs four times a second, paused or not: the orders, the ships, the bases walked with plain loops into integers, each part
    // rebuilt only when the integer signature of what it shows changes (Core/Sim/ViewSignature); the arrivals on a new clock minute.
    public sealed partial class ProcurementViewModel : ViewModel, IStripPanel
    {
        private enum Tab
        {
            Ships,
            Aircraft,
            Ground,
        }

        internal enum SortBy
        {
            Class,
            Cost,
            Build,
            Service,
            Empty,
        }

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly string _sideId;
        private Tab _tab = Tab.Ships;
        private CatalogueEntry _selected;
        // The side's catalogue (its order the selection's index), each tab's classes and each class's type, read once: the catalogue never changes.
        private readonly List<CatalogueEntry> _side;
        private readonly List<CatalogueEntry>[] _tabs = new List<CatalogueEntry>[3];
        private readonly Dictionary<CatalogueEntry, string> _types = new Dictionary<CatalogueEntry, string>();
        // The nation switch's nations (null: All), the one chosen.
        private readonly List<string> _nations = new List<string>();
        private int _nation;
        private bool _unlockedOnly;
        private SortBy _sort = SortBy.Class;
        private bool _ascending = true;
        // The loadout chosen for each ship class (by unit), when not its best unlocked one.
        private readonly Dictionary<string, string> _loadouts = new Dictionary<string, string>();
        // (A pick of any kind: a loadout, a count, a port, a squadron; the detail part's input.)
        private int _picks;
        private readonly Dictionary<string, bool> _expanded = new Dictionary<string, bool>();
        // ((1.0.3, B6) The aircraft of the selected carrier's wing picked to buy with her, by type (each from 0: "A: at 0 (you add)"), kept for
        // her class while the window lives (by unit), emptied once ordered; her own price and what the wing adds, for the price lines and ORDER.)
        private readonly Dictionary<string, Dictionary<string, int>> _wings = new Dictionary<string, Dictionary<string, int>>();
        private readonly Dictionary<string, int> _wingEdits = new();
        private int _carrierCost, _listedCost;

        // (The walk's results.)
        private int _points, _tier, _minute, _hour, _ordersHash, _open, _shipsHash, _basesHash, _nextMinutes;
        private BuildOrder _next;
        // (What the detail worked out: the order's price, whether it can be ordered; the hourly world: the yards, the selected class's choices.)
        private int _cost, _choicesHash, _depotsHash;
        private bool _unlocked, _full, _joins;
        private List<BaseDefinition> _depots = new List<BaseDefinition>();
        private readonly ViewSignature _worldSignature = new ViewSignature(), _catalogueSignature = new ViewSignature(), _detailSignature = new ViewSignature(),
            _orderSignature = new ViewSignature(), _headerSignature = new ViewSignature(), _buildingSignature = new ViewSignature();
        // (How many parts were rebuilt: the tests' idle-tick check; the class shown in detail.)
        internal int Builds { get; private set; }
        internal CatalogueEntry Selected => _selected;
        internal string LastBuilt { get; private set; }
        private void Built(string part)
        {
            Builds++;
            LastBuilt = part;
        }

        internal ProcurementViewModel(CampaignSim sim, IFleetPictures pictures, IAdmiraltyPictures portraits = null)
        {
            _sim = sim;
            _pictures = pictures;
            _portraits = portraits;
            _sideId = sim.State.PlayerSideId;
            // ((Rework Q1.0, the Q rules: one look for every tab row) The hand-made tabs a TabStrip in the window's header.)
            Tabs.Chosen = () => Show((Tab)Math.Max(0, Tabs.Items.FindIndex(t => t.On)));
            OrderCommand = Command("Order", OrderSelected);
            // ((Rework Q1.0, no two full windows stacked) The game's unit reference is its own small window, a child over the Shipyard's: the
            // Shipyard window stays open under it, on purpose.)
            ReferenceCommand = Command("Unit reference", () =>
            {
                if (_selected != null)
                    _pictures.OpenReference(_selected.unit);
            });
            _side = sim.Shipyards.CatalogueOf(_sideId).ToList();
            for (int t = 0; t < _tabs.Length; t++)
                _tabs[t] = _side.Where(e => InTab(e, (Tab)t)).ToList();
            foreach (CatalogueEntry e in _side.Where(e => !e.ground))
                _types[e] = CategoryOf(e);
            for (int t = 0; t < _tabs.Length; t++)
                Tabs[t].Count = $"{_tabs[t].Count}";
            // The nation switch: All and each of the side's nations with a class to order (none with one nation alone).
            List<string> nations = (sim.State.Definition.Side(_sideId)?.nations ?? new List<string>()).Where(n => _side.Any(e => !e.ground && e.nation == n)).ToList();
            foreach (string n in _side.Where(e => !e.ground).Select(e => e.nation).Distinct())
                if (!nations.Contains(n))
                    nations.Add(n);
            _nations.Add(null);
            _nations.AddRange(nations);
            Nations = _nations.Select((n, i) => new SwitchChoice(n == null ? "All" : CareerRecord.NationName(n), NationCommand(i), NationTip(n), on: i == 0)).ToList();
            ClassSortCommand = Command("Sort by class", () => SortOn(SortBy.Class));
            CostSortCommand = Command("Sort by cost", () => SortOn(SortBy.Cost));
            BuildSortCommand = Command("Sort by build time", () => SortOn(SortBy.Build));
            ServiceSortCommand = Command("Sort by in service", () => SortOn(SortBy.Service));
            EmptySortCommand = Command("Sort by empty price", () => SortOn(SortBy.Empty));
            // ((Custom weapons) The weapons editor, shared with the Refits tab and the Career builder (Kit/StoresEditor); its refusals
            // in its own status place under its title, outside the scroll.)
            Editor = new StoresEditor(sim.Catalog) { HasReference = pictures.HasReference, OpenReference = pictures.OpenReference };
            Editor.Changed += EditorChanged;
            CustomiseCommand = Command("Customise weapons", Customise);
            BackCommand = Command("Back to classes", BackToClasses);
            StandardWeaponsCommand = Command("Standard weapons", StandardWeapons);
            EmptyWeaponsCommand = Command("Empty", () => Editor.EmptyShip());
        }

        private bool InTab(CatalogueEntry e, Tab tab) =>
            !e.ground && (tab == Tab.Aircraft ? e.aircraft : !e.aircraft && (tab == Tab.Ground) == (_sim.Invasions.LiftOf(new Hull { UnitIni = e.unit }) > 0));

        // ---- The header, the tabs ----

        public TabStrip Tabs { get; } = new TabStrip(("Ships", null), ("Aircraft", null),
            ("Amphibious", "Assault ships: their battalions are part of the ship"));
        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Shipyard", StripGlyphs.Factory,
            "New ships and aircraft · paid when ordered, they join where JOIN AT says", Tabs));

        // (The cut tab hints, in the (i) beside the nation switch.)
        public string TabHint => _asks ? HintWhileAsking : _tab == Tab.Aircraft ? "Choose how many aircraft and where they join (Join at): the airfield by the base of the fleet you pick. They join a squadron of their type there, else form a new one. Their loadout is chosen when arming."
            : _tab == Tab.Ground ? "Assault ships: each carries battalions (its lift), part of the ship. "
                + "A group carrying any can go for an enemy port or depot: its battalions fight the garrison ashore, the more the better. Select it, right-click the port, Invade."
            : "Ships are built at their nation's shipyard, all you pay for at once, and join where Join at says: the base of the fleet you pick (the crane badge on the map). "
              + "A ship's price is her hull and her weapons. Choose a fit (newer ones unlock with rank). Order her as she is, or set her weapons round by round.";

        // ---- The catalogue ----

        public List<SwitchChoice> Nations { get; }
        public Visibility NationsVisibility => Nations.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
        // "Unlocked only": the locked classes hidden.
        public bool UnlockedOnly
        {
            get => _unlockedOnly;
            set
            {
                if (_unlockedOnly == value)
                    return;
                _unlockedOnly = value;
                OnChanged(nameof(UnlockedOnly));
                Refresh();
            }
        }

        public ICommand ClassSortCommand { get; }
        public ICommand CostSortCommand { get; }
        public ICommand BuildSortCommand { get; }
        public ICommand ServiceSortCommand { get; }
        public string ClassTag => SortTag(SortBy.Class);
        public string CostTag => SortTag(SortBy.Cost);
        public string BuildTag => SortTag(SortBy.Build);
        public string ServiceTag => SortTag(SortBy.Service);
        private string SortTag(SortBy sort) => _sort != sort ? "" : _ascending ? "up" : "down";
        // ((Custom weapons) The Ships tab's two prices, EMPTY (sortable) and STANDARD (the old COST head); the other tabs and a Career
        // player asking keep COST alone, the EMPTY column at no width.)
        public ICommand EmptySortCommand { get; }
        public string EmptyTag => SortTag(SortBy.Empty);
        private bool TwoPrices => !_asks && _tab == Tab.Ships;
        public string CostHead => TwoPrices ? "STANDARD" : "COST";
        public GridLength EmptyWidth => new GridLength(TwoPrices ? 64 : 0);
        public Visibility EmptyHeadVisibility => TwoPrices ? Visibility.Visible : Visibility.Collapsed;

        public ObservableCollection<ShipyardGroup> Groups { get; } = new ObservableCollection<ShipyardGroup>();
        public string NoClass { get; private set; } = "";
        public Visibility NoClassVisibility => NoClass.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        private void ChooseNation(int index)
        {
            if (_nationsLocked)
                return;
            HideRequestAnswer();
            _nation = index;
            for (int i = 0; i < Nations.Count; i++)
                Nations[i].On = i == index;
            Refresh();
        }

        private void SortOn(SortBy sort)
        {
            _ascending = _sort == sort ? !_ascending : true;
            _sort = sort;
            foreach (string name in new[] { nameof(ClassTag), nameof(CostTag), nameof(BuildTag), nameof(ServiceTag), nameof(EmptyTag) })
                OnChanged(name);
            Refresh();
        }

        // ((Custom weapons) The heads that follow the tab and the mode.)
        private void PriceHeadsChanged()
        {
            foreach (string name in new[] { nameof(CostHead), nameof(EmptyWidth), nameof(EmptyHeadVisibility) })
                OnChanged(name);
        }

        private void Show(Tab tab)
        {
            _tab = tab;
            _selected = null;
            _askUnit = null;
            HideRequestAnswer();
            OnChanged(nameof(TabHint));
            PriceHeadsChanged();
            Refresh();
            TabChosen?.Invoke();
        }

        // ((0.25.1 TEST G4) A tab chosen: its catalogue back to its top (StrategyViewModel.Switched, CampaignUI's ShipyardScroll).)
        internal event Action TabChosen;

        // ---- The unit details ----

        private string _detailName = "", _detailType = "", _detailCost = "", _detailPlaceholder = "", _orderText = "", _message = "", _orderTip;
        private ImageSource _detailProfile, _detailFlag;
        private bool _canOrder;
        private Visibility _detailVisibility = Visibility.Collapsed, _referenceVisibility = Visibility.Collapsed, _loadoutsVisibility = Visibility.Collapsed,
            _countsVisibility = Visibility.Collapsed, _yardChoicesVisibility = Visibility.Collapsed, _squadronChoicesVisibility = Visibility.Collapsed;
        public string DetailName { get => _detailName; private set => Set(ref _detailName, value); }
        public string DetailType { get => _detailType; private set => Set(ref _detailType, value); }
        public string DetailCost { get => _detailCost; private set => Set(ref _detailCost, value); }
        public string DetailPlaceholder { get => _detailPlaceholder; private set => Set(ref _detailPlaceholder, value); }
        public ImageSource DetailProfile
        {
            get => _detailProfile;
            private set
            {
                if (!Set(ref _detailProfile, value))
                    return;
                OnChanged(nameof(DetailProfileVisibility));
                OnChanged(nameof(DetailPlaceholderVisibility));
            }
        }
        public Visibility DetailProfileVisibility => _detailProfile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailPlaceholderVisibility => _detailProfile == null ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource DetailFlag
        {
            get => _detailFlag;
            private set
            {
                if (Set(ref _detailFlag, value))
                    OnChanged(nameof(DetailFlagVisibility));
            }
        }
        public Visibility DetailFlagVisibility => _detailFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public string OrderText { get => _orderText; private set => Set(ref _orderText, value); }
        public string OrderTip { get => _orderTip; private set => Set(ref _orderTip, value); }
        public bool CanOrder { get => _canOrder; private set => Set(ref _canOrder, value); }
        private int _feedback;
        public string Message
        {
            get => _message;
            private set
            {
                _feedback++;
                if (Set(ref _message, value ?? ""))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailVisibility { get => _detailVisibility; private set => Set(ref _detailVisibility, value); }
        public Visibility ReferenceVisibility { get => _referenceVisibility; private set => Set(ref _referenceVisibility, value); }
        public Visibility LoadoutsVisibility { get => _loadoutsVisibility; private set => Set(ref _loadoutsVisibility, value); }
        public ObservableCollection<DetailLine> DetailLines { get; } = new ObservableCollection<DetailLine>();
        public ObservableCollection<LoadoutRow> Loadouts { get; } = new ObservableCollection<LoadoutRow>();
        public ICommand OrderCommand { get; }
        public ICommand ReferenceCommand { get; }

        // ---- Custom weapons (CS-rules R3-R5) ----
        // The Ships tab's detail: the Fit row (the class's named loadouts as a segmented choice, today's rank locks and tooltips kept) where it has
        // more than one; for a loadout with pools the card "Standard weapons" / "Custom weapons" with its points, its one line of weapon × rounds
        // (+n / −n against standard when custom) and CUSTOMISE WEAPONS; the lines Hull, empty / Weapons (/ Troops) / Total; ORDER · total.
        // CUSTOMISE WEAPONS turns the class list into the weapons editor (Editor, Kit/StoresEditor) for that class and fit, "Back to classes" over it;
        // the pane stays and follows every change, its card then offering Standard weapons and Empty for the whole ship. Another fit picked while
        // customising starts from its standard weapons; Back keeps the custom weapons for the order; another class (or tab) drops them. ORDER
        // without customising buys the standard weapons exactly as before (no fit passed). A Career player asking and the Amphibious tab keep the
        // loadout rows as before (Loadouts).
        private bool _customising;
        private CatalogueEntry _customEntry;
        private string _customLoadout;
        // (The custom weapons kept for the order: as stored, null when they are the standard ones.)
        private ShipFit _custom;
        private int _fitStamp;
        private string _editorTitle = "", _cardTitle = "", _cardPoints = "";
        private bool _cardCustom;
        private Visibility _fitVisibility = Visibility.Collapsed, _cardVisibility = Visibility.Collapsed, _standardVisibility = Visibility.Collapsed;

        public StoresEditor Editor { get; }
        public ICommand CustomiseCommand { get; }
        public ICommand BackCommand { get; }
        public ICommand StandardWeaponsCommand { get; }
        public ICommand EmptyWeaponsCommand { get; }
        // The left column: the class list, or the editor.
        public Visibility CatalogueVisibility => _customising ? Visibility.Collapsed : Visibility.Visible;
        public Visibility EditorVisibility => _customising ? Visibility.Visible : Visibility.Collapsed;
        // "Weapons · Oliver Hazard Perry · Default fit"
        public string EditorTitle { get => _editorTitle; private set => Set(ref _editorTitle, value); }
        public ObservableCollection<FitChoice> FitChoices { get; } = new ObservableCollection<FitChoice>();
        public Visibility FitVisibility { get => _fitVisibility; private set => Set(ref _fitVisibility, value); }
        public string FitTip => "A named fit loads its launchers and standard rounds; newer ones unlock with rank. CUSTOMISE WEAPONS then sets them round by round.";
        public Visibility CardVisibility { get => _cardVisibility; private set => Set(ref _cardVisibility, value); }
        public string CardTitle { get => _cardTitle; private set => Set(ref _cardTitle, value); }
        public bool CardCustom { get => _cardCustom; private set => Set(ref _cardCustom, value); }
        public string CardPoints { get => _cardPoints; private set => Set(ref _cardPoints, value); }
        public ObservableCollection<StoresWeaponRun> Runs { get; } = new ObservableCollection<StoresWeaponRun>();
        public ObservableCollection<PriceLine> PriceLines { get; } = new ObservableCollection<PriceLine>();
        // ((1.0.3, B6) The price lines shown: the weapons card's, or a carrier's (Carrier, empty / Air wing / Total).)
        private Visibility _priceLinesVisibility = Visibility.Collapsed, _wingVisibility = Visibility.Collapsed;
        public Visibility PriceLinesVisibility { get => _priceLinesVisibility; private set => Set(ref _priceLinesVisibility, value); }
        // ((1.0.3, B6) A carrier's Air wing table: her wing's types, bought with her.)
        public ObservableCollection<WingRow> WingRows { get; } = new ObservableCollection<WingRow>();
        public Visibility WingVisibility { get => _wingVisibility; private set => Set(ref _wingVisibility, value); }
        public string WingTip => "Each aircraft at its Shipyard price; a type the Shipyard does not sell at its value. Helicopters always come aboard, free. "
                                 + "Carrier and wing are paid in one order, and cancelled together within a day.";
        // CUSTOMISE WEAPONS with the editor closed (and Standard weapons beside it while custom weapons are kept); Standard weapons and Empty with it open.
        public Visibility CustomiseVisibility => _customising ? Visibility.Collapsed : Visibility.Visible;
        public Visibility EditingVisibility => _customising ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StandardVisibility { get => _standardVisibility; private set => Set(ref _standardVisibility, value); }
        // (The tests: the fit an order would carry.)
        internal ShipFit CustomFit => _custom;
        internal bool Customising => _customising;

        // (Rework A: any safe port or airfield; the rule, the cut "Depots" paragraph, in the Join at's (i).)
        private string _joinRule = "", _noDepot = "";
        public string JoinRule { get => _joinRule; private set => Set(ref _joinRule, value); }
        // (What Join at's (i) says: aircraft add the fields' limit.)
        private string _joinTip = "";
        public string JoinTip { get => _joinTip; private set => Set(ref _joinTip, value); }
        public string NoDepot
        {
            get => _noDepot;
            private set
            {
                if (Set(ref _noDepot, value ?? ""))
                    OnChanged(nameof(NoDepotVisibility));
            }
        }
        public Visibility NoDepotVisibility => _noDepot.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // How many aircraft the player orders at once (AircraftPerOrder until chosen): a segmented switch.
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();

        private int CountOf(CatalogueEntry entry) =>
            !entry.aircraft ? 1 : _counts.TryGetValue(entry.unit, out int n) ? n : Shipyards.AircraftPerOrder;

        public ObservableCollection<SwitchChoice> Counts { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility CountsVisibility { get => _countsVisibility; private set => Set(ref _countsVisibility, value); }

        // (0.24.3: the player picks the yard, and which squadron gets the aircraft) The yard a class
        // joins at and the squadron aircraft join at a field with several of that type; picked per class, shown only with two or more to pick
        // from. (Rework A: the Join-at picker handles many ports) A drop-down (the Options panel's ComboBox) whose rows say
        // "(default)" or how far from the default; the pick is per class still. ((Rework F3b-2) Under the depot chain a row per fleet.)
        private readonly Dictionary<string, string> _yardPicks = new Dictionary<string, string>();
        private readonly Dictionary<string, int> _squadronPicks = new Dictionary<string, int>();

        public ObservableCollection<CountRow> YardChoices { get; } = new ObservableCollection<CountRow>();

        // The drop-down's row: the port it joins at (set by the detail); one chosen runs its Command (the pick). A null the drop-down sends while
        // its rows are replaced is ignored.
        private CountRow _selectedYardChoice;
        // The drop-down's rows' class, ports and labels, and their port ids in order (kept while unchanged).
        private string _yardChoicesKey;
        private List<string> _yardChoiceIds = new List<string>();
        public CountRow SelectedYardChoice
        {
            get => _selectedYardChoice;
            set
            {
                if (value == null || value == _selectedYardChoice)
                    return;
                _selectedYardChoice = value;
                value.Command?.Execute(null);
            }
        }
        public ObservableCollection<SwitchChoice> SquadronChoices { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility YardChoicesVisibility { get => _yardChoicesVisibility; private set => Set(ref _yardChoicesVisibility, value); }
        public Visibility SquadronChoicesVisibility { get => _squadronChoicesVisibility; private set => Set(ref _squadronChoicesVisibility, value); }

        // ---- The requisitions ----

        public ObservableCollection<BuildRow> Building { get; } = new ObservableCollection<BuildRow>();
        private Visibility _nothingVisibility = Visibility.Visible;
        public Visibility NothingVisibility { get => _nothingVisibility; private set => Set(ref _nothingVisibility, value); }
        // (The cut empty-requisitions prose and the cancel rule, in the (i).)
        public string RequisitionRule => _asks ? RequestRule : "Ships and aircraft are paid when ordered, and join the fleet by themselves where Join at says when they arrive. "
                                         + $"An order cancelled within {Shipyards.CancelHours:0} hours of ordering gives every point back.";

        // ---- Refresh ----

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            Walk(state);
            // ((Rework G6) In Career below the theatre post he asks: ProcurementRequests.cs.)
            if (RefreshAsking(state))
                return;
            RefreshCatalogue(state);
            RefreshWorld(state);
            RefreshDetail(state);
            RefreshOrder(state);
            RefreshHeader(state);
            // ((Custom weapons) A refusal of the editor's shown a few seconds in its status place under the editor's
            // title, then put away (nothing read while none shows).)
            if (Editor.Status.Length > 0)
                Editor.Expire();
            // (Ready orders join where picked by themselves, Shipyards.Update; each row names where it would join now.) (0.25, audit F38) Kept
            // while building, synced in place when the orders change and on a new clock minute (its arrival, its progress, its Cancel).
            if (_buildingSignature.Begin().Add(_ordersHash).Add(_minute).Add(state.FleetBasesVersion).Add(state.OwnersVersion).Changed())
            {
                Built("requisitions");
                var open = new List<BuildOrder>(_open);
                foreach (BuildOrder o in state.BuildOrders)
                    if (o.SideId == _sideId && !o.Defence && !_sim.Shipyards.IsReady(o))
                        open.Add(o);
                open.Sort((a, b) => a.Ordered.CompareTo(b.Ordered));
                RowSync.Sync(Building, open, r => r.OrderId, o => o.Id, BuildRowOf, FillBuild);
                NothingVisibility = Building.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // The orders, the side's ships (what counts for the limits), the bases' holders and the clock, into integers: plain loops, nothing made.
        private void Walk(CampaignState state)
        {
            Shipyards yards = _sim.Shipyards;
            _points = state.PointsOf(_sideId);
            _tier = yards.TierOf(_sideId);
            DateTime now = state.Now;
            _minute = (int)(now.Ticks / TimeSpan.TicksPerMinute);
            _hour = _minute / 60;
            int orders = 17, open = 0;
            BuildOrder next = null;
            DateTime nextDue = DateTime.MaxValue;
            List<BuildOrder> all = state.BuildOrders;
            for (int i = 0; i < all.Count; i++)
            {
                BuildOrder o = all[i];
                // (Not a defence on order: the base screen's.)
                if (o.SideId != _sideId || o.Defence)
                    continue;
                bool ready = yards.IsReady(o);
                orders = unchecked(((orders * 31 + o.Id) * 2 + (o.Started.HasValue ? 1 : 0)) * 2 + (ready ? 1 : 0));
                if (ready)
                    continue;
                open++;
                if (o.Due is DateTime due && due < nextDue)
                {
                    nextDue = due;
                    next = o;
                }
            }
            _ordersHash = orders;
            _open = open;
            _next = next;
            _nextMinutes = next == null ? -1 : ShipyardList.MinutesTo(now, nextDue);
            int ships = 17;
            List<TaskForce> groups = state.TaskForces;
            for (int i = 0; i < groups.Count; i++)
            {
                TaskForce group = groups[i];
                if (group.SideId != _sideId || group.Convoy != null)
                    continue;
                for (int j = 0; j < group.Ships.Count; j++)
                    ships = unchecked(ships * 31 + group.Ships[j].Id);
            }
            _shipsHash = ships;
            int bases = 17;
            List<BaseDefinition> definitions = state.Definition.bases;
            for (int i = 0; i < definitions.Count; i++)
            {
                string holder = state.OwnerOf(definitions[i].id);
                bases = unchecked(bases * 3 + (holder == _sideId ? 1 : holder == null ? 0 : 2));
            }
            _basesHash = bases;
        }

        // The world the Join at and the requisitions read (the depots, the nations' yards, the selected class's ports, fleets and squadrons): on the
        // campaign hour (a port that comes under threat, as before), a base changing hands, an order, a ship, a pick. Its lists made only then.
        private void RefreshWorld(CampaignState state)
        {
            if (_worldSignature.Begin().Add(_hour).Add(_basesHash).Add(state.FleetBasesVersion).Add(_ordersHash).Add(_shipsHash).Add(_picks).Add(IndexOf(_selected)).Add(_tier).Changed())
                BuildWorld(state);
        }

        // (Each part's guard apart from its build: a build's lambdas capture its locals, whose closure is made on entering the method, on an
        // idle tick too.)
        private void BuildWorld(CampaignState state)
        {
            Shipyards yards = _sim.Shipyards;
            _depots = yards.DepotsOf(_sideId).ToList();
            int depots = 17;
            foreach (BaseDefinition d in _depots)
                depots = unchecked(depots * 31 + d.id.GetHashCode());
            var nationYards = (state.Definition.Side(_sideId)?.nations ?? new List<string>()).Select(n => (Nation: n, Yard: yards.YardFor(_sideId, n))).Where(y => y.Yard != null).ToList();
            foreach (var y in nationYards)
                depots = unchecked(depots * 31 + y.Yard.id.GetHashCode());
            _depotsHash = depots;
            JoinRule = $"New ships join at their nation's shipyard by default ({string.Join(", ", nationYards.Select(y => $"{CareerRecord.NationName(y.Nation)} {y.Yard.name}"))}), aircraft at the airfield by it; "
                       + $"Join at picks any other port or airfield of yours away from the front (none within {Shipyards.YardThreatNm:0} nm of an enemy base or known enemy ships). "
                       + "One that comes under threat sends them to the nearest safe one.";
            NoDepot = _depots.Count == 0 ? "No depot left: nothing can be requisitioned." : "";
            int choices = 17;
            if (_selected != null)
            {
                foreach (BaseDefinition y in yards.ChoiceYards(_selected))
                    choices = unchecked(choices * 31 + y.id.GetHashCode());
                foreach (var f in yards.ChoiceFleets(_selected))
                    choices = unchecked((choices * 31 + f.Fleet.id.GetHashCode()) * 31 + f.At.id.GetHashCode());
                foreach (Squadron s in yards.SquadronsFor(_selected, PickedYard(_selected)))
                    choices = unchecked(choices * 31 + s.Id);
            }
            _choicesHash = choices;
        }

        private int IndexOf(CatalogueEntry entry) => entry == null ? -1 : _side.IndexOf(entry);

        // ---- The catalogue ----

        private void RefreshCatalogue(CampaignState state)
        {
            if (_catalogueSignature.Begin().Add((int)_tab).Add(_nation).Add(_unlockedOnly).Add((int)_sort).Add(_ascending).Add(_tier).Add(_shipsHash).Add(_ordersHash).Changed())
                BuildCatalogue(state);
        }

        // ((Audit L17) A type as listed now, for its group kept by key (RowSync).)
        private sealed class CatalogueType
        {
            public string Key, Title;
            public int Classes, Unlocked;
            public bool Expanded;
            public List<CatalogueEntry> Rows;
            public string Opens;
        }

        private void BuildCatalogue(CampaignState state)
        {
            Built("catalogue");
            Shipyards yards = _sim.Shipyards;
            var limits = new ClassLimits.Tally(state, _sim.Catalog, _sideId);
            string nation = _nations[_nation];
            List<CatalogueEntry> shown = _tabs[(int)_tab].Where(e => nation == null || e.nation == nation).ToList();
            var groups = new List<CatalogueType>();
            foreach (IGrouping<string, CatalogueEntry> type in shown.GroupBy(e => _types[e]).OrderBy(g => UnitCategories.OrderOf(g.Key)))
            {
                string key = $"{_tab}|{type.Key}";
                int unlocked = type.Count(yards.Unlocked);
                bool expanded = _expanded.TryGetValue(key, out bool chosen) ? chosen : unlocked > 0;
                List<CatalogueEntry> rows = type.Where(e => !_unlockedOnly || yards.Unlocked(e)).ToList();
                if (rows.Count == 0)
                    continue;
                // Unlocked first, then by the head sorted on (ties by name).
                rows.Sort((a, b) =>
                {
                    int open = yards.Unlocked(b).CompareTo(yards.Unlocked(a));
                    if (open != 0)
                        return open;
                    int by = _sort switch
                    {
                        SortBy.Cost => CostOf(a).CompareTo(CostOf(b)),
                        SortBy.Empty => EmptyOf(a).CompareTo(EmptyOf(b)),
                        SortBy.Build => yards.DaysOf(a).CompareTo(yards.DaysOf(b)),
                        SortBy.Service => (a.Limit != null ? limits.InServiceOf(a) : -1).CompareTo(b.Limit != null ? limits.InServiceOf(b) : -1),
                        _ => 0,
                    };
                    if (!_ascending)
                        by = -by;
                    if (by == 0)
                        by = string.Compare(yards.NameOf(a), yards.NameOf(b), StringComparison.OrdinalIgnoreCase) * (_sort == SortBy.Class && !_ascending ? -1 : 1);
                    return by;
                });
                // ((Item 17) A type with nothing unlocked says what opens its first class, the rank as its rows'' lock says it.)
                string opens = null;
                if (unlocked == 0)
                {
                    CatalogueEntry first = type.OrderBy(e => e.tier).ThenBy(e => e.unit, StringComparer.Ordinal).First();
                    opens = $"{(Core.Sim.Career.On(state) ? yards.UnlockedAt(first).name : yards.GateOf(yards.UnlockedAt(first)))} opens the first";
                }
                groups.Add(new CatalogueType { Key = key, Title = type.Key, Classes = type.Count(), Unlocked = unlocked, Expanded = expanded, Rows = rows, Opens = opens });
            }
            // ((Audit L17) The groups and their rows kept by key and filled again in place (RowSync): a rebuild with the clock running no longer
            // replaces the row under the mouse, nor the whole catalogue's containers.)
            RowSync.Sync(Groups, groups, g => g.Key, t => t.Key, t => MakeGroup(t, limits), (g, t) => FillGroup(g, t, limits));
            NoClass = groups.Count > 0 ? "" : _unlockedOnly ? "No class unlocked here yet." : "No class to order here.";
            // The selection kept while shown; else the cheapest unlocked class of the first type that has one.
            List<CatalogueEntry> visible = groups.SelectMany(g => g.Rows).ToList();
            if (_selected == null || !visible.Contains(_selected))
                _selected = groups.Select(g => g.Rows.Where(yards.Unlocked).OrderBy(CostOf).FirstOrDefault()).FirstOrDefault(e => e != null)
                            ?? visible.FirstOrDefault();
            MarkSelected();
            foreach (string name in new[] { nameof(NoClass), nameof(NoClassVisibility) })
                OnChanged(name);
        }

        private ShipyardGroup MakeGroup(CatalogueType line, ClassLimits.Tally limits)
        {
            var group = new ShipyardGroup { Key = line.Key, Title = line.Title };
            // (Opened or closed in place: its rows only shown or hidden, nothing made again.)
            group.ToggleCommand = Command("Open or close", () =>
            {
                _expanded[group.Key] = !group.Expanded;
                group.Expanded = !group.Expanded;
                MarkSelected();
            });
            FillGroup(group, line, limits);
            return group;
        }

        private void FillGroup(ShipyardGroup group, CatalogueType line, ClassLimits.Tally limits)
        {
            group.Classes = line.Classes;
            group.Unlocked = line.Unlocked;
            group.Opens = line.Opens;
            group.Expanded = line.Expanded;
            RowSync.Sync(group.Rows, line.Rows, r => r.Entry, e => e, e => Row(e, limits), (row, e) => FillRow(row, limits));
        }

        // A class's price as its COST column sorts it: a ship's with its loadout, an aircraft's each.
        private int CostOf(CatalogueEntry entry) => entry.aircraft ? _sim.Shipyards.CostOf(entry) : _sim.Shipyards.OrderCostOf(entry);

        // ((Custom weapons, CS-rules R3) Whether a class is sold empty on this tab: a ship of the Ships tab whose default loadout has pools.)
        private bool SoldEmpty(CatalogueEntry entry) =>
            TwoPrices && !entry.aircraft && !entry.ground && Fits.HasPools(_sim.Catalog.Ship(entry.unit), _sim.Catalog.Ship(entry.unit).DefaultLoadout);

        // The EMPTY column's price (Shipyards.EmptyCostOf); a class not sold empty sorts by its whole price.
        private int EmptyOf(CatalogueEntry entry) => SoldEmpty(entry) ? _sim.Shipyards.EmptyCostOf(entry) : CostOf(entry);

        // A class's row, made once while it is listed (its pictures and command), its figures by FillRow.
        private ShipyardRow Row(CatalogueEntry entry, ClassLimits.Tally limits)
        {
            CatalogueEntry picked = entry;
            var row = new ShipyardRow
            {
                Entry = entry,
                Profile = entry.ground ? null : _pictures.Profile(entry.unit),
                Flag = _pictures.Flag(entry.nation),
                // ((1.0.5 fix, a game not in English) The code SHOWN is the game's own, in the player's language (TypeOf); ShipSpec.TypeAbbr
                // is the English one, for the rules (the category below). Here and in this window's other placeholders.)
                Placeholder = entry.ground ? "BN" : entry.aircraft ? "AIR" : _pictures.TypeOf(entry.unit).Abbreviation,
                SelectCommand = Command("Select class", () => Select(picked)),
            };
            FillRow(row, limits);
            return row;
        }

        private void FillRow(ShipyardRow row, ClassLimits.Tally limits)
        {
            CatalogueEntry entry = row.Entry;
            Shipyards yards = _sim.Shipyards;
            bool unlocked = yards.Unlocked(entry);
            var (abbreviation, type, className) = entry.ground ? ("", "", "") : _pictures.TypeOf(entry.unit);
            string kind = !string.IsNullOrEmpty(abbreviation) ? abbreviation : !string.IsNullOrEmpty(type) ? type : _types[entry];
            string service = entry.Limit is int limit ? $"{limits.InServiceOf(entry)} / {limit}" : "";
            row.Name = yards.NameOf(entry);
            row.Type = kind;
            // ((Review ECONOMY-4) Locked: the rank in Career, the renown in Theatre Commander, Shipyards.GateOf.)
            row.Lock = unlocked ? "" : $" · {(Core.Sim.Career.On(_sim.State) ? yards.UnlockedAt(entry).name : yards.GateOf(yards.UnlockedAt(entry)))}";
            row.Cost = entry.aircraft ? $"{yards.CostOf(entry):N0} each" : $"{yards.OrderCostOf(entry):N0}";
            // ((Custom weapons) The hull alone beside it, Ships tab only.)
            row.Empty = SoldEmpty(entry) ? $"{yards.EmptyCostOf(entry):N0}" : "";
            row.EmptyWidth = EmptyWidth;
            row.Days = ShipyardList.Days(yards.DaysOf(entry));
            row.Service = service;
            row.ServiceFull = limits.Full(entry);
            row.Tip = !unlocked ? $"Unlocked at {yards.GateOf(yards.UnlockedAt(entry))}"
                : service.Length > 0 ? $"In service and on order, of the class's strength in {_sim.State.Definition.start.Year}" : null;
            row.Opacity = unlocked ? 1f : 0.5f;
        }

        private void Select(CatalogueEntry entry)
        {
            if (_selected == entry)
                return;
            _selected = entry;
            MarkSelected();
            Refresh();
        }

        // The selected row lit in place, a closed type holding it says so.
        private void MarkSelected()
        {
            foreach (ShipyardGroup group in Groups)
            {
                bool holds = false;
                foreach (ShipyardRow row in group.Rows)
                {
                    row.Selected = _asks ? row.Asked?.Unit == _askUnit : row.Entry == _selected;
                    holds |= row.Selected;
                }
                // ((Item 17) None open: "none open to you · Rear Admiral opens the first".)
                group.Summary = $"{group.Classes} class{(group.Classes == 1 ? "" : "es")}, "
                                + (group.Unlocked == 0 && group.Opens != null ? $"none {(_asks ? "open to you" : "unlocked")} · {group.Opens}" : $"{group.Unlocked} {(_asks ? "open to you" : "unlocked")}")
                                + (!group.Expanded && holds ? $" · selected: {(_asks ? _asked?.Name : _sim.Shipyards.NameOf(_selected))}" : "");
            }
        }

        // Its type: a ship's by its hull code (a replenishment ship's Replenishment: 0.22 N8), an aircraft's by its roles.
        private string CategoryOf(CatalogueEntry entry) =>
            // (0.22 R5: a tanker, whose game role is Airliner, under Support.)
            entry.aircraft ? (Tankers.IsTanker(_sim.State.Definition, entry.unit) ? "Support" : UnitCategories.OfAircraft(_sim.Catalog.Aircraft(entry.unit).Roles))
                : UnitCategories.OfShip(entry.unit, _sim.Catalog.Ship(entry.unit).TypeAbbr, Replenishment.Carrier(_sim.State.Definition, entry.unit));

        // ---- The unit details ----

        // The yard picked for a class that still stands (held), else null (its nation's: the order carries none).
        // ((Rework F3b-2: two fleets sharing an airfield were one row) Under the depot chain the pick is a fleet, kept as "fleet:<id>"
        // (PickedFleet), the yard its join point.)
        private const string FleetPick = "fleet:";

        private string PickedYard(CatalogueEntry entry)
        {
            if (PickedFleet(entry) is string fleetId)
                return _sim.Shipyards.ChoiceFleets(entry).First(f => f.Fleet.id == fleetId).At.id;
            return _yardPicks.TryGetValue(entry.unit, out string id) && _sim.Shipyards.ChoiceYards(entry).Any(y => y.id == id) ? id : null;
        }

        // The fleet picked for a class (one of its ChoiceFleets), else null: the first, the default's.
        private string PickedFleet(CatalogueEntry entry) =>
            _yardPicks.TryGetValue(entry.unit, out string id) && id.StartsWith(FleetPick, StringComparison.Ordinal)
            && _sim.Shipyards.ChoiceFleets(entry).Any(f => FleetPick + f.Fleet.id == id) ? id.Substring(FleetPick.Length) : null;

        private int PickedSquadron(CatalogueEntry entry) =>
            _squadronPicks.TryGetValue(entry.unit, out int id) && _sim.Shipyards.SquadronsFor(entry, PickedYard(entry)).Any(s => s.Id == id) ? id : 0;

        // The loadout the selected ship class would be ordered in: the player's choice if still unlocked, else its best unlocked one (null: the
        // class's default).
        private string ChosenLoadout(CatalogueEntry entry)
        {
            Shipyards yards = _sim.Shipyards;
            if (_loadouts.TryGetValue(entry.unit, out string chosen) && yards.LoadoutsOf(entry).Any(l => l.Name == chosen) && yards.LoadoutUnlocked(entry, chosen))
                return chosen;
            return yards.BestLoadout(entry);
        }

        private void Picked()
        {
            _picks++;
            Refresh();
        }

        private string _reviewedYard;

        private Core.Multiplayer.Decision OrderTarget(CatalogueEntry entry)
        {
            Shipyards yards = _sim.Shipyards;
            var first = yards.ChoiceFleets(entry).FirstOrDefault();
            return new Core.Multiplayer.Decision
            {
                Kind = "yard", Type = entry.unit, Id = PickedSquadron(entry),
                Place = PickedYard(entry) ?? first.At?.id ?? yards.JoinsAt(entry, null)?.id,
                Key = PickedFleet(entry) ?? first.Fleet?.id
            };
        }

        private string YardTerms(Core.Multiplayer.Decision target) => Core.Multiplayer.DecisionGuard.Stamp(new
        {
            target.Place, target.Key, target.Id, target.Type,
            Orders = Core.Multiplayer.DecisionGuard.Expected(_sim, target)
        });

        // The pane made again when what it shows changes: the class, the rank (a loadout may unlock with it), a pick, the ports and squadrons to
        // pick from, the ships and orders (the limits, the next hull's air group).
        private void RefreshDetail(CampaignState state)
        {
            if (_detailSignature.Begin().Add(state.FleetBasesVersion).Add(state.OwnersVersion).Add(IndexOf(_selected)).Add(_tier).Add(_picks).Add(_choicesHash).Add(_depotsHash).Add(_shipsHash).Add(_ordersHash).Add(_fitStamp).Add((int)_tab).Changed())
            {
                BuildDetail(state);
                _reviewedYard = !_asks && _selected != null && (_sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
                    ? YardTerms(OrderTarget(_selected)) : null;
            }
        }

        private void BuildDetail(CampaignState state)
        {
            Built("detail");
            CatalogueEntry entry = _selected;
            DetailVisibility = entry != null ? Visibility.Visible : Visibility.Collapsed;
            DetailLines.Clear();
            Loadouts.Clear();
            LoadoutsVisibility = Visibility.Collapsed;
            ClearCustomLines();
            if (entry == null)
            {
                // ((Custom weapons) No class: no custom weapons kept.)
                if (_customEntry != null)
                    DropCustom();
                _cost = 0;
                _unlocked = _full = _joins = false;
                Counts.Clear();
                YardChoices.Clear();
                _yardChoicesKey = null;
                _yardChoiceIds.Clear();
                _selectedYardChoice = null;
                SquadronChoices.Clear();
                CountsVisibility = YardChoicesVisibility = SquadronChoicesVisibility = ReferenceVisibility = Visibility.Collapsed;
                return;
            }
            Shipyards yards = _sim.Shipyards;
            var limits = new ClassLimits.Tally(state, _sim.Catalog, _sideId);
            bool unlocked = yards.Unlocked(entry);
            string loadout = entry.aircraft || entry.ground ? null : ChosenLoadout(entry);
            int count = CountOf(entry);
            // ((Custom weapons, CS-rules R3, R5) The custom weapons kept are this class's in this fit: another class, another fit (picked, or a rank
            // lost) or a fit without pools drops them; another fit picked while customising starts the editor from its standard weapons.)
            ShipSpec spec = entry.aircraft || entry.ground ? null : _sim.Catalog.Ship(entry.unit);
            bool custom = TwoPrices && spec != null && Fits.HasPools(spec, loadout);
            if (_customEntry != null && (_customEntry != entry || _customLoadout != loadout || !custom))
            {
                bool again = _customising && _customEntry == entry && custom;
                DropCustom();
                if (again)
                    StartEditing(entry, loadout);
            }
            ShipFit fit = custom && _customEntry == entry ? _custom : null;
            int cost = yards.OrderCostOf(entry, loadout, count, fit);
            List<BaseDefinition> choiceYards = yards.ChoiceYards(entry);
            string pickedYard = PickedYard(entry);
            // (Where it joins: the port or field picked, else the default; rework A.)
            BaseDefinition joins = yards.JoinsAt(entry, pickedYard);
            // ((1.0.3, B6) A carrier of the player's: her own price (CostOf, empty: 50 % off), her wing's on top; ORDER pays both.)
            bool sellsWing = !_asks && yards.SellsWing(entry);
            _carrierCost = cost;
            _listedCost = Shipyards.CostOf(_sim.Catalog, entry);
            _cost = cost;
            _unlocked = unlocked;
            _full = !entry.aircraft && !entry.ground && limits.Full(entry);
            _joins = joins != null;
            DetailName = entry.aircraft ? $"{count} × {yards.NameOf(entry)}" : yards.NameOf(entry);
            // ((Custom weapons) "86 pts empty": the hull alone, her weapons' points apart.)
            DetailCost = custom ? $"{yards.EmptyCostOf(entry, loadout):N0} pts empty" : $"{cost:N0} pts";
            DetailType = TypeLine(entry);
            DetailProfile = entry.ground ? null : _pictures.Profile(entry.unit);
            DetailPlaceholder = entry.ground ? "BN" : entry.aircraft ? "AIR" : _pictures.TypeOf(entry.unit).Abbreviation;
            DetailFlag = _pictures.Flag(entry.nation);
            ReferenceVisibility = !entry.ground && _pictures.HasReference(entry.unit) ? Visibility.Visible : Visibility.Collapsed;

            void Line(string label, string value, bool warn = false) => DetailLines.Add(new DetailLine { Label = label, Value = value, Warn = warn });
            if (!unlocked)
                Line("LOCKED", $"unlocked at {yards.GateOf(yards.UnlockedAt(entry))}", warn: true);
            // ((Rework F3b-2) Under the depot chain: the fleet it joins, and where.)
            FleetDefinition joinsFleet = joins == null ? null : state.Definition.Fleet(PickedFleet(entry)) ?? yards.FleetOfChoice(entry, joins.id);
            Line("BUILD", $"{TimeText.Days(yards.DaysOf(entry))} to arrive"
                          + (joins == null ? "" : joinsFleet != null ? $" · joins the {joinsFleet.name} at {joins.name}" : $" · joins at {joins.name}"));
            // (Rework A4: "in service n / limit"; at it the reason no more can be ordered.)
            if (entry.Limit is int limit)
            {
                int ordered = limits.OrderedOf(entry);
                Line("IN SERVICE", limits.Full(entry) ? ClassLimits.FullText(state.Definition, _sim.Catalog, entry) + (ordered > 0 ? $", {ordered} on order" : "")
                        : $"{limits.InServiceOf(entry)} of {limit} allowed" + (ordered > 0 ? $", {ordered} on order" : "")
                          + ClassLimits.PoolClause(state.Definition, entry),
                    warn: limits.Full(entry));
            }
            var (troopTemplate, troops) = yards.TroopsOf(entry);
            if (troops > 0)
                Line("TROOPS", $"{troops} × {troopTemplate.name} (strength {troopTemplate.strength:0} each), aboard when commissioned; {troops * yards.BattalionCost(troopTemplate)} of the points");
            if (entry.ground)
            {
                GroundUnitTemplate template = state.Definition.GroundTemplate(entry.unit);
                Line("STRENGTH", $"{template?.strength ?? 0:0}");
                Line("LIFT", state.Definition.Text("procurementLift", "a place in an assault ship (each class carries so many battalions)"));
            }
            else if (entry.aircraft)
                AircraftLines(entry.unit, Line);
            else
            {
                ShipLines(entry, unlocked, loadout, Line);
                if (custom)
                    CustomLines(entry, spec, loadout, fit, cost);
                // ((1.0.3, B6) A carrier: her Air wing table, then Carrier, empty · 50 % off n / Air wing · n aircraft / Total
                // (with custom weapons her Hull, empty and Weapons lines stand for the first).)
                if (sellsWing)
                {
                    _priceBase.Clear();
                    if (custom)
                        _priceBase.AddRange(PriceLines.Where(l => !l.Total));
                    else
                    {
                        // (Her troops, if any, a line of their own: the empty carrier's line her hull alone.)
                        int troopsCost = cost - yards.ShipCostOf(entry, loadout, fit);
                        _priceBase.Add(new PriceLine { Label = $"Carrier, empty · {Shipyards.CarrierDiscount * 100:0} % off {_listedCost:N0}", Value = $"{cost - troopsCost:N0}" });
                        if (troopsCost > 0)
                            _priceBase.Add(new PriceLine { Label = "Troops", Value = $"{troopsCost:N0}" });
                    }
                    BuildWing(entry, unlocked);
                    FillWingTotals();
                }
            }

            // How many (aircraft): a segmented switch of the counts the shipyard takes.
            Counts.Clear();
            if (entry.aircraft)
                foreach (int n in Shipyards.AircraftCounts)
                {
                    int chosen = n;
                    Counts.Add(new SwitchChoice($"{n}", Command("Aircraft count", () =>
                    {
                        _counts[entry.unit] = chosen;
                        Picked();
                    }), $"Order {n} at once", on: n == count));
                }
            CountsVisibility = entry.aircraft ? Visibility.Visible : Visibility.Collapsed;
            RefreshJoinAt(entry, joins, choiceYards);
            List<Squadron> squadrons = yards.SquadronsFor(entry, pickedYard);
            int pickedSquadron = PickedSquadron(entry);
            int joinsSquadron = pickedSquadron != 0 ? pickedSquadron : squadrons.FirstOrDefault()?.Id ?? 0;
            SquadronChoices.Clear();
            // ((Rework Q2.2, the squadron rule) Never for the player's side: one squadron a type at a field, its delivery joins it.)
            if (squadrons.Count >= 2 && !SquadronRule.Applies(_sim.State, entry.side))
                foreach (Squadron s in squadrons)
                {
                    int id = s.Id;
                    SquadronChoices.Add(new SwitchChoice(s.Name, Command("Pick the squadron", () =>
                    {
                        _squadronPicks[entry.unit] = id;
                        Picked();
                    }), "The squadron these aircraft join", on: s.Id == joinsSquadron));
                }
            SquadronChoicesVisibility = SquadronChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // The type line under the name: the game's type and hull code, the tonnage and speed for a ship (the game's data: no crew, it has none),
        // the cruise for an aircraft, the strength for a landing force.
        private string TypeLine(CatalogueEntry entry)
        {
            if (entry.ground)
                return $"Landing force · strength {_sim.State.Definition.GroundTemplate(entry.unit)?.strength ?? 0:0}";
            var (abbreviation, type, className) = _pictures.TypeOf(entry.unit);
            string kind = (string.IsNullOrEmpty(type) ? _types[entry] : type) + (string.IsNullOrEmpty(abbreviation) ? "" : $" ({abbreviation})");
            if (entry.aircraft)
            {
                AircraftSpec aircraft = _sim.Catalog.Aircraft(entry.unit);
                return $"{kind} · {aircraft.CruiseKnots:0} kn cruise";
            }
            ShipSpec spec = _sim.Catalog.Ship(entry.unit);
            int lift = _sim.Invasions.LiftOf(new Hull { UnitIni = entry.unit });
            return $"{kind} · {spec.DisplacementT:N0} t · {_sim.Catalog.ShipSpeedKnots(entry.unit):0} kn" + (lift > 0 ? $" · lift {lift} battalion{(lift == 1 ? "" : "s")}" : "");
        }

        private void AircraftLines(string unit, Action<string, string, bool> line)
        {
            AircraftSpec aircraft = _sim.Catalog.Aircraft(unit);
            line("CRUISE", $"{aircraft.CruiseKnots:0} kn, {aircraft.CruiseRangeNm:N0} nm", false);
            if (aircraft.Roles.Count > 0)
                line("ROLE", string.Join(", ", aircraft.Roles), false);
            line("LOADOUTS", string.Join(", ", aircraft.Loadouts.Select(l => l.Name)), false);
            // (0.22 R5) A tanker's says what it carries for others and how it is used (Sim/Tankers).
            if (Tankers.Capacity(_sim.State.Definition, unit) is TankerDefinition tanker)
            {
                line("CARRIES", $"{tanker.fuelT:N0} t of fuel for other aircraft, on top of its own (loads at its airfield, from its jet fuel)", false);
                line("HOW TO USE", "launch it, select it, right-click another of your flights in the air: Refuel (or MISSION: Tanker station)", false);
            }
        }

        private void ShipLines(CatalogueEntry entry, bool unlocked, string loadout, Action<string, string, bool> line)
        {
            Shipyards yards = _sim.Shipyards;
            ShipSpec spec = _sim.Catalog.Ship(entry.unit);
            // ((Custom weapons) On the Ships tab the Fit row replaces the loadout rows: the chosen fit's weapons a line of their own
            // where it has no pools (the card lists them where it has).)
            bool fitRow = TwoPrices;
            if (fitRow ? !Fits.HasPools(spec, loadout) : spec.Loadouts.Count == 0)
                line("WEAPONS", Weapons(spec.AmmoFor(loadout)), false);
            line("ENDURANCE", spec.Nuclear ? "nuclear: unlimited" : $"{spec.EnduranceNm:N0} nm on {spec.FuelT:N0} t of fuel", false);
            // (0.26, own ratings) The mod's own, its loadout in service now, with its air group (UnitRatings.Class); a ship whose aircraft rate it
            // higher shows its hull alone too.
            var (aaw, asuw, asw) = UnitRatings.Class(_sim.Catalog, entry.unit);
            var hull = Ratings.Ship(_sim.Catalog, spec, spec.DefaultLoadout);
            line("RATINGS", $"anti-air {aaw}, anti-surface {asuw}, anti-submarine {asw} (of 9)"
                            + (hull != (aaw, asuw, asw) ? $"; hull alone {hull.Aaw}, {hull.Asuw}, {hull.Asw}" : ""), false);
            // A carrier (or any ship with aircraft) comes with its air group: that of the hull it would be (the next free one: Shipyards.NameHull).
            var next = new Hull { UnitIni = entry.unit };
            // ((Rework A4) A preview: the name is not taken.)
            Shipyards.NameHull(_sim.State, _sim.Catalog, next, _sideId, preview: true);
            List<(string Aircraft, int Count)> group = spec.AirGroupOf(next.Variant);
            if (group.Count > 0)
                line("AIR GROUP", string.Join(", ", group.OrderByDescending(g => g.Count).Select(g => $"{g.Count} {_sim.Catalog.Aircraft(g.Aircraft).DisplayName}")), false);
            // (0.22, N8: what a replenishment ship carries and how it is used.)
            ReplenishmentDefinition cargo = Replenishment.Capacity(_sim.State.Definition, entry.unit);
            if (cargo != null)
            {
                var carries = new List<string>();
                if (cargo.fuelT > 0)
                    carries.Add($"{cargo.fuelT:N0} t of fuel");
                if (cargo.ammoT > 0)
                    carries.Add($"{cargo.ammoT:N0} t of weapons");
                line("CARRIES", $"{string.Join(", ", carries)} (loads in a port of ours)", false);
                line("HOW TO USE", "select its group, right-click another of your groups at sea: Replenish (or select the other group, right-click its group: Replenish from)", false);
            }
            foreach (ShipLoadout l in spec.Loadouts)
            {
                // ((Rework G6) A class asked for comes as she is in service: that loadout alone, chosen.)
                if (_asks)
                {
                    if (l.Name == spec.DefaultLoadout)
                        Loadouts.Add(new LoadoutRow
                        {
                            Name = l.Name + (l.Year > 0 ? $" ({l.Year})" : "") + " · in service", Weapons = Weapons(l.Ammo), Lock = "", Unlocked = true, Chosen = true,
                            ChooseCommand = Command("Choose loadout", () => { }), Tip = "She comes in this loadout",
                        });
                    continue;
                }
                bool open = unlocked && yards.LoadoutUnlocked(entry, l.Name);
                string name = l.Name;
                if (fitRow)
                {
                    FitChoices.Add(FitChoiceOf(entry, spec, l, open, (loadout ?? spec.DefaultLoadout) == l.Name));
                    continue;
                }
                // (Custom weapons: screen in item 3. CS-rules R3: a loadout's price over the default one's is its standard weapons' value for a class with
                // pools (more or less), UpgradeShare for one without.)
                int extra = yards.OrderCostOf(entry, l.Name) - yards.OrderCostOf(entry);
                Loadouts.Add(new LoadoutRow
                {
                    Name = l.Name + (l.Year > 0 ? $" ({l.Year})" : "") + (l.Name == spec.DefaultLoadout ? " · in service" : "")
                           + (extra > 0 ? $" · +{extra} pts" : extra < 0 ? $" · −{-extra} pts" : ""),
                    Weapons = Weapons(l.Ammo),
                    Lock = yards.LoadoutUnlocked(entry, l.Name) ? "" : $"at {(Core.Sim.Career.On(_sim.State) ? yards.LoadoutUnlockedAt(entry, l.Name).name : yards.GateOf(yards.LoadoutUnlockedAt(entry, l.Name)))}",
                    Unlocked = open,
                    Chosen = (loadout ?? spec.DefaultLoadout) == l.Name,
                    ChooseCommand = Command("Choose loadout", () =>
                    {
                        if (!open)
                            return;
                        _loadouts[entry.unit] = name;
                        Picked();
                    }),
                });
            }
            LoadoutsVisibility = Loadouts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FitVisibility = FitChoices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- Custom weapons (CS-rules R3-R5) ----

        // A named fit as a segment of the Fit row: "Late (1983)"; locked, greyed with "at Admiral" (Theatre Commander: the renown), its click doing
        // nothing; its tooltip what it costs against the default fit with their standard weapons (the loadout rows' "+n pts" before).
        private FitChoice FitChoiceOf(CatalogueEntry entry, ShipSpec spec, ShipLoadout l, bool open, bool chosen)
        {
            Shipyards yards = _sim.Shipyards;
            string name = l.Name;
            int extra = yards.OrderCostOf(entry, l.Name) - yards.OrderCostOf(entry);
            string lockText = yards.LoadoutUnlocked(entry, l.Name) ? ""
                : $"at {(Core.Sim.Career.On(_sim.State) ? yards.LoadoutUnlockedAt(entry, l.Name).name : yards.GateOf(yards.LoadoutUnlockedAt(entry, l.Name)))}";
            string tip = !open ? (lockText.Length > 0 ? $"Unlocks {lockText}" : "Locked with its class")
                : (l.Name == spec.DefaultLoadout ? "The fit in service" : "Order in this fit")
                  + (extra > 0 ? $": {extra} pts more than the fit in service, with their standard weapons" : extra < 0 ? $": {-extra} pts less than the fit in service, with their standard weapons" : "");
            return new FitChoice
            {
                // (The game's names split as the Refits tab writes them: "Anti Ship", "Late (1986)".)
                Name = Refits.TitleOf(l),
                Lock = lockText,
                Unlocked = open,
                On = chosen,
                Tip = tip,
                Command = Command("Choose the fit", () =>
                {
                    if (!open)
                        return;
                    _loadouts[entry.unit] = name;
                    Picked();
                }),
            };
        }

        private void ClearCustomLines()
        {
            FitChoices.Clear();
            Runs.Clear();
            PriceLines.Clear();
            WingRows.Clear();
            FitVisibility = CardVisibility = StandardVisibility = PriceLinesVisibility = WingVisibility = Visibility.Collapsed;
        }

        // ---- (1.0.3, B6) A carrier's Air wing ----

        // The price lines before the wing's: Carrier, empty · 50 % off n (or her Hull, empty and Weapons lines with custom weapons).
        private readonly List<PriceLine> _priceBase = new List<PriceLine>();

        // The rows of her wing (Shipyards.WingFor): each fixed-wing type with − and + from the count picked (0 at first), its price per aircraft,
        // its squadrons or why it is priced at its value, a type the side's rank has not unlocked greyed with the Shipyard's lock text; then her
        // helicopters, always aboard and free.
        private void BuildWing(CatalogueEntry entry, bool unlocked)
        {
            Shipyards yards = _sim.Shipyards;
            if (!_wings.TryGetValue(entry.unit, out Dictionary<string, int> picks))
                _wings[entry.unit] = picks = new Dictionary<string, int>();
            WingRows.Clear();
            List<Shipyards.WingType> types = yards.WingFor(entry);
            foreach (Shipyards.WingType type in types.Where(t => !t.Helicopter).Concat(types.Where(t => t.Helicopter)))
            {
                string name = _sim.Catalog.DisplayName(type.Type);
                string squadrons = type.Squadrons.Count > 1 ? $"{type.Squadrons.Count} squadrons: {string.Join(" + ", type.Squadrons)}" : "";
                if (type.Helicopter)
                {
                    WingRows.Add(new WingRow { Type = type.Type, Name = name, Full = $"{type.Full}", Helicopter = true, Sub = squadrons, Tip = "Always aboard, free: her helicopters" });
                    continue;
                }
                int price = yards.WingPriceOf(entry.side, type.Type, out CatalogueEntry listed);
                bool locked = listed != null && !yards.Unlocked(listed);
                string sub = listed == null ? "not in the Shipyard list: its value" : locked ? yards.GateText(yards.UnlockedAt(listed)) : squadrons;
                var row = new WingRow
                {
                    Type = type.Type, Price = price, Name = name, Full = $"of {type.Full}", Each = $"{price:N0}", Locked = locked, Sub = sub,
                    Tip = locked ? $"{name} {yards.GateText(yards.UnlockedAt(listed))}" : $"{price:N0} points each, aboard when she is commissioned",
                };
                int full = type.Full;
                row.MinusCommand = Command("Wing aircraft fewer", () => StepWing(entry, row, full, -1));
                row.PlusCommand = Command("Wing aircraft more", () => StepWing(entry, row, full, 1));
                if (picks.TryGetValue(type.Type, out int n))
                    picks[type.Type] = n = locked ? 0 : Math.Max(0, Math.Min(full, n));
                FillWingRow(row, n, full, unlocked);
                WingRows.Add(row);
            }
            WingVisibility = WingRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void FillWingRow(WingRow row, int n, int full, bool unlocked)
        {
            row.Count = n;
            row.Cost = n > 0 ? $"{n * row.Price:N0}" : "—";
            row.CanMinus = n > 0;
            row.CanPlus = unlocked && !row.Locked && n < full;
            row.MinusTip = n > 0 ? "One fewer" : "None ordered";
            row.PlusTip = row.CanPlus ? "One more" : row.Locked ? row.Tip : !unlocked ? "The carrier is not unlocked yet" : $"Her wing holds {full}";
        }

        // − or +: the count picked, the row, the price lines and ORDER in place (the table is not made again: the button pressed stays).
        private void StepWing(CatalogueEntry entry, WingRow row, int full, int by)
        {
            if (_selected != entry || !_wings.TryGetValue(entry.unit, out Dictionary<string, int> picks) || row.Locked)
                return;
            int n = Math.Max(0, Math.Min(full, (picks.TryGetValue(row.Type, out int was) ? was : 0) + by));
            if (_sim.GuestView && n != was)
            {
                _wingEdits.TryGetValue(entry.unit, out int edit);
                _wingEdits[entry.unit] = edit + 1;
            }
            picks[row.Type] = n;
            FillWingRow(row, n, full, _unlocked);
            FillWingTotals();
            Refresh();
        }

        // Her price lines (Carrier, empty / Air wing · n aircraft (+ her 10 SH-3H) / Total) and the order's price: her own and her wing's.
        private void FillWingTotals()
        {
            int aircraft = 0, wing = 0;
            var helicopters = new List<string>();
            foreach (WingRow row in WingRows)
            {
                if (row.Helicopter)
                {
                    // (("Sea King HAS.5" was cut to "Sea") The type's whole name.)
                    helicopters.Add($"{row.Full} {row.Name}");
                    continue;
                }
                aircraft += row.Count;
                wing += row.Count * row.Price;
            }
            _cost = _carrierCost + wing;
            PriceLines.Clear();
            foreach (PriceLine line in _priceBase)
                PriceLines.Add(line);
            PriceLines.Add(new PriceLine { Label = $"Air wing · {aircraft} aircraft" + (helicopters.Count > 0 ? $" (+ her {string.Join(", ", helicopters)})" : ""), Value = $"{wing:N0}" });
            PriceLines.Add(new PriceLine { Label = "Total", Value = $"{_cost:N0}", Total = true });
            PriceLinesVisibility = Visibility.Visible;
        }

        // The wing picked for the selected carrier (null: a class sold without one).
        private Dictionary<string, int> WingPicked(CatalogueEntry entry) =>
            entry != null && !_asks && _sim.Shipyards.SellsWing(entry) ? _wings.TryGetValue(entry.unit, out Dictionary<string, int> picks) ? picks : new Dictionary<string, int>() : null;

        // The card (standard or custom weapons, their points, the line, its buttons) and the price lines (Hull, empty / Weapons / Troops / Total),
        // every number Core's: Fits.Value, Shipyards.ShipCostOf and OrderCostOf.
        private void CustomLines(CatalogueEntry entry, ShipSpec spec, string loadout, ShipFit fit, int cost)
        {
            int value = Fits.Value(spec, loadout, fit), standard = Fits.StandardValue(spec, loadout);
            bool custom = fit != null;
            CardVisibility = PriceLinesVisibility = Visibility.Visible;
            CardCustom = custom;
            CardTitle = custom ? "Custom weapons" : "Standard weapons";
            CardPoints = $"{value:N0} pts";
            foreach (StoresWeaponRun run in StoresEditor.Runs(_sim.Catalog, spec, loadout, fit))
                Runs.Add(run);
            StandardVisibility = !_customising && custom ? Visibility.Visible : Visibility.Collapsed;
            int ship = _sim.Shipyards.ShipCostOf(entry, loadout, fit);
            PriceLines.Add(new PriceLine { Label = "Hull, empty", Value = $"{_sim.Shipyards.EmptyCostOf(entry, loadout):N0}" });
            PriceLines.Add(new PriceLine { Label = custom ? $"Weapons · standard {standard:N0}" : "Weapons", Value = $"{value:N0}" });
            if (cost != ship)
                PriceLines.Add(new PriceLine { Label = "Troops", Value = $"{cost - ship:N0}" });
            PriceLines.Add(new PriceLine { Label = "Total", Value = $"{cost:N0}", Total = true });
        }

        // CUSTOMISE WEAPONS: the class list turned into the editor for the selected class in its fit, from the custom weapons kept for it if any.
        private void Customise()
        {
            CatalogueEntry entry = _selected;
            if (entry == null || !TwoPrices || entry.aircraft || entry.ground)
                return;
            string loadout = ChosenLoadout(entry);
            if (!Fits.HasPools(_sim.Catalog.Ship(entry.unit), loadout))
                return;
            StartEditing(entry, loadout);
            _fitStamp++;
            Refresh();
            TabChosen?.Invoke();
        }

        private void StartEditing(CatalogueEntry entry, string loadout)
        {
            ShipSpec spec = _sim.Catalog.Ship(entry.unit);
            ShipFit kept = _customEntry == entry && _customLoadout == loadout ? _custom : null;
            _customEntry = entry;
            _customLoadout = loadout;
            _custom = kept;
            Editor.Load(spec, loadout, kept, null);
            EditorTitle = $"Weapons · {_sim.Shipyards.NameOf(entry)} · {Refits.LoadoutName(loadout ?? spec.DefaultLoadout)} fit";
            if (!_customising)
            {
                _customising = true;
                EditingChanged();
            }
        }

        // ((Custom weapons, requisitions) What a ship on order carries, before her arrival: "standard weapons · " or
        // "custom weapons · " (BuildOrder.Fit), for a class with pools in her fit; "" for aircraft, landing forces and ships without pools.)
        private string WeaponsOf(BuildOrder order) =>
            order.Aircraft || order.Ground || !Fits.HasPools(_sim.Catalog.Ship(order.UnitIni), order.Loadout) ? ""
            : order.Fit != null ? "custom weapons · " : "standard weapons · ";

        // (The window closed: out of the editor, as Back does, the custom weapons kept.)
        internal void Closed()
        {
            if (!_customising)
                return;
            _customising = false;
            Editor.Clear();
            EditingChanged();
            _fitStamp++;
        }

        // Back to classes: the custom weapons kept for the order.
        private void BackToClasses()
        {
            if (!_customising)
                return;
            _customising = false;
            Editor.Clear();
            EditingChanged();
            _fitStamp++;
            Refresh();
            TabChosen?.Invoke();
        }

        // Standard weapons: the editor's whole ship back to them; with the editor closed, the custom weapons kept dropped.
        private void StandardWeapons()
        {
            if (_customising)
            {
                Editor.Standard();
                return;
            }
            if (_custom == null)
                return;
            _custom = null;
            _fitStamp++;
            Refresh();
        }

        // A change in the editor: the pane, its prices and ORDER follow.
        private void EditorChanged()
        {
            _custom = Editor.Stored;
            _fitStamp++;
            Refresh();
        }

        private void DropCustom()
        {
            _custom = null;
            _customEntry = null;
            _customLoadout = null;
            if (_customising)
            {
                _customising = false;
                Editor.Clear();
                EditingChanged();
            }
            _fitStamp++;
        }

        private void EditingChanged()
        {
            foreach (string name in new[] { nameof(CatalogueVisibility), nameof(EditorVisibility), nameof(CustomiseVisibility), nameof(EditingVisibility) })
                OnChanged(name);
        }

        // (Rework A: a drop-down row per safe port or field, "Yokosuka (default)", "Sasebo · 420 nm" from the default; the default is the nation's
        // yard or its field; that one on the front line (not offered), the first row, the nearest safe one to it, reads "Kure (nearest to
        // Yokosuka)".) ((Rework F3b-2) Under the depot chain a row per fleet's join point, "7th Fleet North · Yokosuka", the default's
        // fleet first; keyed "fleet:<id>": two fleets sharing an airfield are two rows.)
        private void RefreshJoinAt(CatalogueEntry entry, BaseDefinition joins, List<BaseDefinition> choiceYards)
        {
            Shipyards yards = _sim.Shipyards;
            BaseDefinition home = yards.YardFor(entry);
            List<(FleetDefinition Fleet, BaseDefinition At)> fleetChoices = yards.ChoiceFleets(entry);
            // ((Field limits) Aircraft: each field's room at the end of its row, whatever the number ordered; nothing greyed.)
            JoinTip = entry.aircraft ? $"{JoinRule} {FieldLimits.JoinRuleLine}" : JoinRule;
            Dictionary<string, int> based = entry.aircraft ? FieldLimits.Based(_sim.State, _sideId) : null;
            string RoomOf(BaseDefinition y)
            {
                if (based == null)
                    return "";
                BaseDefinition field = BattleFields.FieldOf(_sim.State.Definition, y.id) ?? y;
                return " · " + FieldLimits.JoinText(FieldLimits.Of(field, _sim.Catalog) - FieldLimits.Count(based, field.id));
            }
            string LabelOf(BaseDefinition y, int i) =>
                (y.id == home?.id ? $"{y.name} (default)"
                : home == null ? y.name
                : i == 0 ? $"{y.name} (nearest to {home.name})"
                : $"{y.name} · {Core.Geo.GeoPoint.DistanceNm(_sim.State.Position(home), _sim.State.Position(y)):N0} nm") + RoomOf(y);
            List<(string Id, string Label)> rows = fleetChoices.Count > 0
                ? (fleetChoices.Count < 2 ? new List<(string, string)>()
                    : fleetChoices.Select((f, i) => (FleetPick + f.Fleet.id, $"{f.Fleet.name} · {f.At.name}" + (i == 0 ? " (default)" : "") + RoomOf(f.At))).ToList())
                : choiceYards.Count < 2 ? new List<(string, string)>() : choiceYards.Select((y, i) => (y.id, LabelOf(y, i))).ToList();
            // ((Rework A) The rows kept while they are the same ports for the same class: picking one refreshes the pane from inside the
            // drop-down's selection, which must not have its list cleared under it; only the selection follows, and their labels in place (a field's room moves).)
            string key = entry.unit + "|" + string.Join(",", rows.Select(r => r.Id));
            if (key == _yardChoicesKey)
            {
                for (int i = 0; i < rows.Count; i++)
                    YardChoices[i].Label = rows[i].Label;
            }
            else
            {
                _yardChoicesKey = key;
                _yardChoiceIds = rows.Select(r => r.Id).ToList();
                YardChoices.Clear();
                foreach (var r in rows)
                {
                    string id = r.Id;
                    YardChoices.Add(new CountRow
                    {
                        Label = r.Label,
                        Command = Command("Pick the port", () =>
                        {
                            // (Another field's squadrons for aircraft: the one picked at the last is dropped, 0.25; where it joins read when picked,
                            // the rows outliving a refresh.)
                            string at = id.StartsWith(FleetPick, StringComparison.Ordinal)
                                ? _sim.Shipyards.ChoiceFleets(entry).FirstOrDefault(f => FleetPick + f.Fleet.id == id).At?.id : id;
                            if (at != _sim.Shipyards.JoinsAt(entry, PickedYard(entry))?.id)
                                _squadronPicks.Remove(entry.unit);
                            _yardPicks[entry.unit] = id;
                            Picked();
                        }),
                    });
                }
            }
            int joinIndex = joins == null ? -1
                : fleetChoices.Count > 0 ? _yardChoiceIds.IndexOf(FleetPick + (PickedFleet(entry) ?? fleetChoices[0].Fleet.id))
                : _yardChoiceIds.IndexOf(joins.id);
            _selectedYardChoice = joinIndex >= 0 ? YardChoices[joinIndex] : null;
            OnChanged(nameof(SelectedYardChoice));
            YardChoicesVisibility = YardChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ORDER · n pts in sand, greyed with its reason (the points: 0.25, audit F38, read again with them, the pane kept); and the header's
        // AFTER THIS ORDER, the points left once it is paid.
        private void RefreshOrder(CampaignState state)
        {
            // ((Q1.7; rework G6) In Career below the theatre post he asks, he doesn't buy: ORDER greyed, the reason its tooltip.)
            bool refused = Career.Asks(state);
            if (!_orderSignature.Begin().Add(_points).Add(_cost).Add(_unlocked).Add(_full).Add(_joins).Add(IndexOf(_selected)).Add(refused).Changed())
                return;
            Built("order");
            CatalogueEntry entry = _selected;
            if (entry == null)
            {
                CanOrder = false;
                OrderText = "ORDER";
                OrderTip = "Select a class to order";
                Header[0].Fill("After this order", ShipyardList.Points(_points), "nothing selected", tip: "The points in hand: select a class to see what is left once it is paid");
                return;
            }
            // (Rework A4: at the limit, the order button disabled with a clear reason.)
            CanOrder = !refused && _unlocked && !_full && _points >= _cost && _joins;
            // (Short, "ALL 23 IN SERVICE": the detail's IN SERVICE line gives the reason in full.)
            OrderText = !_unlocked ? "LOCKED" : _full ? $"ALL {entry.Limit} IN SERVICE"
                : !_joins ? "NO YARD LEFT"
                : _points < _cost ? $"NOT ENOUGH POINTS ({_cost:N0} needed)"
                : $"ORDER · {_cost:N0} pts";
            OrderTip = refused ? Career.ShipyardRefused(state) : "Paid now; it arrives and joins the fleet where JOIN AT says. Cancel it in Requisitions within a day for the points back";
            int after = _points - _cost;
            Header[0].Fill("After this order", ShipyardList.Points(after), $"of {_points:N0}", warn: after < 0,
                           tip: after < 0 ? $"{_cost:N0} points needed, {_points:N0} in hand" : $"{_points:N0} points in hand, less {_cost:N0} for {DetailName}");
        }

        // ON ORDER (the requisitions, the next to arrive: on a new clock minute when it shows minutes) and CLASSES (the tab's unlocked of all).
        private void RefreshHeader(CampaignState state)
        {
            if (!_headerSignature.Begin().Add(_open).Add(_next?.Id ?? 0).Add(ShipyardList.InKey(_nextMinutes)).Add(_tier).Add((int)_tab).Changed())
                return;
            Built("header");
            Shipyards yards = _sim.Shipyards;
            string next = _next != null ? $"next: {yards.Describe(_next)} {ShipyardList.In(_nextMinutes)}" : _open > 0 ? "waiting for a shipyard" : "none";
            Header[1].Fill("On order", $"{_open}", next, tip: _next != null ? $"{yards.Describe(_next)} arrives {TimeText.At(_next.Due.Value, state.Now)}" : "Ships and aircraft ordered and not yet arrived");
            List<CatalogueEntry> classes = _tabs[(int)_tab];
            int unlocked = 0;
            foreach (CatalogueEntry e in classes)
                if (yards.Unlocked(e))
                    unlocked++;
            Header[2].Fill("Classes", $"{unlocked} of {classes.Count}", "unlocked",
                           tip: $"{Tabs[(int)_tab].Name}: the classes your rank unlocks, of all the shipyard builds; newer ones unlock with rank");
        }

        // ---- The requisitions' rows ----

        private BuildRow BuildRowOf(BuildOrder order)
        {
            Shipyards yards = _sim.Shipyards;
            var row = new BuildRow
            {
                OrderId = order.Id,
                Profile = order.Ground ? null : _pictures.Profile(order.UnitIni),
                Placeholder = order.Ground ? "BN" : order.Aircraft ? "AIR" : _pictures.TypeOf(order.UnitIni).Abbreviation,
                CancelCommand = Command("Cancel order", () =>
                {
                    if (_sim.GuestView)
                    {
                        var request = new Core.Multiplayer.Decision { Kind = "cancel-build", Id = order.Id };
                        if (_sim.RemoteSeat?.Pending.Blocked(request.ResourceKey()) == true) return;
                        Message = "Cancellation requested.";
                        int feedback = _feedback;
                        string error = _sim.Decide(request, result =>
                        {
                            if (feedback == _feedback) Message = result ?? "Order cancelled. Points refunded.";
                        });
                        if (error != null) Message = error;
                        return;
                    }
                    Message = yards.Cancel(order) ?? $"Cancelled: {yards.Describe(order)}, {order.Cost:N0} points back.";
                    Refresh();
                }),
            };
            FillBuild(row, order);
            return row;
        }

        // Its yard, status, progress and Cancel (within a day of ordering), as they run on.
        private void FillBuild(BuildRow row, BuildOrder order)
        {
            Shipyards yards = _sim.Shipyards;
            DateTime now = _sim.State.Now;
            row.Name = yards.Describe(order) + (yards.YardFor(order) is BaseDefinition yard ? $" · for {yard.name}" : "");
            // ((1.0.3, B6) A carrier ordered with aircraft of her wing: "with 35 aircraft of her wing · arrives in ...".)
            int wing = order.Wing?.Values.Sum() ?? 0;
            row.Status = WeaponsOf(order) + (wing > 0 ? $"with {wing} aircraft of her wing · " : "") + (order.Due is DateTime due ? $"arrives {ShipyardList.In(ShipyardList.MinutesTo(now, due))} · {TimeText.At(due, now)}" : "waiting for a shipyard");
            row.Done = order.Started is DateTime started && order.Days > 0 ? Math.Max(0, Math.Min(1, (now - started).TotalDays / order.Days)) : 0;
            row.CancelVisibility = yards.Cancellable(order) ? Visibility.Visible : Visibility.Collapsed;
        }

        // "8 Harpoon, 40 SM-1MR, 16 ASROC; guns" (missiles, torpedoes, anti-submarine weapons; guns in a word).
        private string Weapons(Dictionary<string, int> ammo)
        {
            var heavy = ammo.Where(a => a.Value > 0)
                .Where(a => _sim.Catalog.AmmoCategory(a.Key) is AmmoCategory c && c != AmmoCategory.Gun && c != AmmoCategory.Countermeasure && c != AmmoCategory.Sonobuoy)
                .OrderByDescending(a => a.Value).Select(a => $"{a.Value} {_sim.Catalog.AmmoName(a.Key)}").ToList();
            bool guns = ammo.Any(a => a.Value > 0 && _sim.Catalog.AmmoCategory(a.Key) == AmmoCategory.Gun);
            string text = string.Join(", ", heavy);
            if (guns)
                text += text.Length > 0 ? "; guns" : "guns only";
            return text.Length > 0 ? text : "unarmed";
        }

        private void OrderSelected()
        {
            if (_asks)
            {
                AskSelected();
                return;
            }
            CatalogueEntry entry = _selected;
            if (entry == null)
                return;
            Shipyards yards = _sim.Shipyards;
            string loadout = entry.aircraft || entry.ground ? null : ChosenLoadout(entry);
            // ((Custom weapons, CS-rules R5) The custom weapons kept for this class in this fit, else none: her standard weapons, exactly as before.)
            ShipFit fit = _customEntry == entry && _customLoadout == loadout ? _custom : null;
            // ((1.0.3, B6) A carrier with the aircraft of her wing picked: one order, one payment.)
            Dictionary<string, int> wing = WingPicked(entry);
            int count = CountOf(entry), cost = yards.OrderCostOf(entry, loadout, count, fit) + yards.WingCostOf(entry, wing);
            // (Ordered at once: 0.22, no spending confirmation since the player can cancel; a wrong one is
            // cancelled in Requisitions within a day.) ((Rework F3b-2) Under the depot chain the pick is a fleet: the one joining at the row picked.)
            // ((Tutorial lessons, the lock in the UI: the yard's ORDER and any purchase stay refused in lessons 1-6) The lessons' line
            // until a lesson opens "yard.order". ((Lessons 11 to 14) By the class's tab: lesson 13 opens the Ships tab's, the Aircraft and Amphibious
            // tabs are there to look at.)
            if (_sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
            {
                var target = OrderTarget(entry);
                if (_reviewedYard != YardTerms(target) || cost != _cost)
                {
                    _detailSignature.Reset();
                    Refresh();
                    Message = Core.Multiplayer.DecisionGuard.Conflict;
                    return;
                }
                if (_sim.GuestView)
                {
                    target.Index = yards.CatalogueOf(_sim.State.PlayerSideId).ToList().IndexOf(entry);
                    target.Text = loadout;
                    target.Count = count;
                    target.Price = cost;
                    target.Fit = fit;
                    target.Wing = wing == null ? null : new Dictionary<string, int>(wing);
                    _wingEdits.TryGetValue(entry.unit, out int submitted);
                    int feedback = _feedback + 1;
                    Message = _sim.Decide(target, error =>
                    {
                        _wingEdits.TryGetValue(entry.unit, out int latest);
                        if (error == null && wing != null && latest == submitted)
                        {
                            wing.Clear();
                            if (_selected == entry) { _detailSignature.Reset(); Refresh(); }
                        }
                        if (feedback == _feedback && _selected == entry) Message = error ?? "Production order accepted.";
                    }) ?? "Order sent to the host.";
                    return;
                }
            }
            string refused = Lessons.Refused(_sim.State, Tutorial.LessonGates.YardOrderOf(entry.aircraft, !entry.aircraft && InTab(entry, Tab.Ground))) ?? yards.Order(entry, loadout, count, PickedYard(entry), PickedSquadron(entry),
                PickedFleet(entry) ?? yards.ChoiceFleets(entry).FirstOrDefault().Fleet?.id, fit, wing);
            bool other = loadout != null && loadout != _sim.Catalog.Ship(entry.unit).DefaultLoadout;
            string what = other && fit != null ? $" ({loadout}, custom weapons)" : other ? $" ({loadout})" : fit != null ? " (custom weapons)" : "";
            // ((1.0.3, B6) "Ordered: Forrestal-class with 35 aircraft of her wing (21 F-4J Phantom II, 10 A-7E Corsair II, 4 E-2C
            // Hawkeye), for 3,396 points (...)".)
            int bought = wing?.Values.Sum() ?? 0;
            if (bought > 0)
                what += $" with {bought} aircraft of her wing ({string.Join(", ", WingRows.Where(r => !r.Helicopter && r.Count > 0).Select(r => $"{r.Count} {r.Name}"))})";
            Message = refused ?? $"Ordered: {DetailName}{what}, for {cost:N0} points (Cancel in Requisitions gives them back within a day).";
            if (refused == null && wing != null)
                wing.Clear();
            Refresh();
        }
    }
}
