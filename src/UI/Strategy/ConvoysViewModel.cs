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
    // The Logistics window ((rework N6) the sea lanes; (rework Q1.3:
    // the window's width to wider columns of the same layouts) a list on the left, the selected one on the right,
    // each column its own scroll), in five tabs:
    // - Sea lanes: our lanes as a sortable table (quality, name, strain): the lane and its weakest segment's sea, what it brings a day; its
    //   quality (a number and a bar in the lane's colour), strain, what threatens it, its escort level as one segmented switch (None free,
    //   Light, Strong points a day; ((1.0.3, B13) a level picked is only previewed, in the orange outline,
    //   the one in force still lit; "Set · n" beside the switch sets it and pays the day's difference, refused without the points:
    //   LaneAttrition.SetEscortLevel) and Show (the map centred on its weakest segment, the window put away). One line under it: what the
    //   escorts cost (the rule in its (i)); ((1.0.3, B13) under that, in sand, what each lane's Set will do.)
    //   The selected lane: a small chart of its route (each segment one path in its quality's colour, a red ring where its causes lower it),
    //   its segments with their quality, why it is held back (what limits it, its weakest segment's causes: no advice of ours) and what it feeds;
    // - Bases: every base of ours (sortable; by default as the lanes supply them, SupplyOrder.Fixed: a priority changed moves nothing): its
    //   kind's glyph, name, stocked level in five pips, fuel and weapons, priority. The selected one: Open, Show, four figure boxes (fuel,
    //   weapons, forces in port, supply a day), its stocks by class (amber when short), and what it asks for: its two sliders (weapons, fuel:
    //   0-100 % of its own full stock, LaneFlow.SetLimits), its priority (weights 3/2/1), the depot its lane comes from (Change: Supply.SetSource),
    //   the lock line (BaseOrders);
    // - Depots: the merchant fleet (tonnes, % of the need, its regrowth, the side's strain; Buy tonnage +5 % for 60 points: LaneFlow.BuyTonnage),
    //   our depots (output, damage and repair, the lanes they feed);
    // - Airlifts (0.20): our depots' airlift fleets (Sim/Airlift; their transport's profile, a flight more bought), and the bases an airlift
    //   could fly to now, sent free on the player's order (Airlift.Request), warned of a danger on the way;
    // - Fleet needs: the ships of ours short of fuel or weapons as the Fleet panel's rows (worst first), and what the whole fleet needs.
    // The header: one line (our depots, named convoys), and LANES, MERCHANT FLEET, ESCORTS and AIRLIFT from the state.
    // ((Rework Q1.3, the Q rules' perf; the Q1.2 lessons) Refresh runs four times a second, paused or not: each part is rebuilt only
    // when a signature of plain integers of all it shows changes (rounded as shown); the flow's figures (strain, ask, inflow) read again only on
    // a new clock minute or after a change of ours; no LINQ, no string made on a tick that changes nothing (tests/UI.Tests).)
    public sealed class ConvoysViewModel : ViewModel, IStripPanel
    {
        // ((Rework Q1.0) The Logistics window's header (Kit/PanelHeader.cs) with its tabs; its context line and KPIs set in Refresh.)
        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Logistics", StripGlyphs.Crate, "", Tabs));

        private readonly CampaignSim _sim;
        private readonly string _sideId;
        private readonly IFleetPictures _pictures;
        private readonly Action<BaseDefinition> _open, _showBase;
        private readonly Action<GeoPoint> _center;

        internal ConvoysViewModel(CampaignSim sim, IFleetPictures pictures, Action<BaseDefinition> open, Action<BaseDefinition> showBase, Action<GeoPoint> center)
        {
            _sim = sim;
            _sideId = sim.State.PlayerSideId;
            _pictures = pictures;
            _open = open;
            _showBase = showBase;
            _center = center;
            // ((Rework M1a) In Career, a side-wide purchase: a fleet's or the theatre's post only, Sim/Career.SideWide.)
            // ((Tutorial lessons 11 to 14) Shut while the lessons run: Tutorial.LessonGates.Tonnage.)
            BuyCommand = Command("Buy tonnage", () => Say(_sim.GuestView ? RequestChange(new Core.Multiplayer.Decision { Kind = "tonnage" }) : Lessons.Refused(_sim.State, Tutorial.LessonGates.Tonnage) ?? Career.SideWideRefused(_sim.State) ?? _sim.Flow.BuyTonnage(_sideId), $"Merchant tonnage chartered: the fleet is now {_sim.Flow.PoolShareOf(_sideId):P0} of what the lanes need."));
            // The tab chosen is filled at once (only the visible one is refreshed each tick).
            Tabs.Chosen = Refresh;
            QualitySortCommand = LaneSortCommand(LaneSort.Quality);
            NameSortCommand = LaneSortCommand(LaneSort.Name);
            StrainSortCommand = LaneSortCommand(LaneSort.Strain);
            BaseSortCommand = BasesSortCommand(BaseSort.Base);
            StockedSortCommand = BasesSortCommand(BaseSort.Stocked);
            FuelSortCommand = BasesSortCommand(BaseSort.Fuel);
            WeaponsSortCommand = BasesSortCommand(BaseSort.Weapons);
            PrioritySortCommand = BasesSortCommand(BaseSort.Priority);
            Base.Priorities = PrioritiesFor(null, default);
            Base.WeaponsDownCommand = LimitCommand(weapons: true, -1);
            Base.WeaponsUpCommand = LimitCommand(weapons: true, 1);
            Base.FuelDownCommand = LimitCommand(weapons: false, -1);
            Base.FuelUpCommand = LimitCommand(weapons: false, 1);
            Base.SourceCommand = Command("Supply source", () => { _openSource = _openSource == Base.BaseId ? null : Base.BaseId; Changed(); });
            Base.OpenCommand = Command("Open base", () => { if (_sim.State.Base(Base.BaseId) is BaseDefinition b) _open(b); });
            Base.ShowCommand = Command("Show base", () => { if (_sim.State.Base(Base.BaseId) is BaseDefinition b) _showBase(b); });
            Depot.OpenCommand = Command("Open depot", () => { if (_sim.State.Base(Depot.BaseId) is BaseDefinition b) _open(b); });
            Depot.ShowCommand = Command("Show depot", () => { if (_sim.State.Base(Depot.BaseId) is BaseDefinition b) _showBase(b); });
        }

        // Tabs ((rework N6) the lanes first; (F12) no At sea tab any more).
        public TabStrip Tabs { get; } = new TabStrip(("Sea lanes", "Our sea lanes: quality, the weakest segment, strain, escort level and what threatens it"),
                                                     ("Bases", "Each base's fuel and weapons; the selected one's stocks, how much of its full stock to hold (weapons, fuel), priority and depot"),
                                                     ("Depots", "The merchant fleet (buy tonnage), and our depots: what they make, damage, the lanes they feed"),
                                                     ("Airlifts", "Our depots' transports, and the bases an airlift can fly to: munitions and aviation fuel, sent on your order"),
                                                     ("Fleet needs", "The ships of ours short of fuel or weapons, and what the fleet needs to be full again"));
        public PanelTab LanesTab => Tabs[0];
        public PanelTab SupplyTab => Tabs[1];
        public PanelTab DepotsTab => Tabs[2];
        public PanelTab AirliftsTab => Tabs[3];
        public PanelTab NeedsTab => Tabs[4];

        // The last order's refusal or result, one line over the tab (empty: none).
        private string _message = "";
        public string Message
        {
            get => _message;
            private set
            {
                if (Set(ref _message, value ?? ""))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The tooltips, from the rules' constants (Core/Sim/Lanes/LogisticsReadout).
        public string SideStrainTip => LogisticsReadout.SideStrainTip;
        public string QualityTip => LogisticsReadout.QualityTip + $". Under {Lanes.InterdictedBelow:0} % a lane costs war will each day";
        public string LaneStrainTip => LogisticsReadout.LaneStrainTip;
        public string EscortsTip => LogisticsReadout.EscortsTip;
        public string LanesHelp => LogisticsReadout.LanesHelp;
        // ((1.0.3, B13) A level picked is set and paid by its Set.)
        public string EscortRule => LogisticsReadout.EscortsTip + ". A raise pays today's difference when you set it; a cut gives nothing back";
        public string AirliftRule =>
            "An airlift flies only on your order, free: munitions and aviation fuel to any base of ours with an airfield, lone airfields too, by the nearest ready "
            + $"transports in reach, unescorted. A flight more is {Airlift.FlightSize} transports for {Airlift.NewAirliftCost} points; transports lost are not replaced";

        // ===================================================================================================================================
        // The tick
        // ===================================================================================================================================

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            bool newMinute = minute != _minute;
            if (_sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
            {
                var supply = (_sim.Flow.Revision, _sim.Lanes.Version, _sim.Flow.TonnageOf(_sideId));
                if (_supply != supply)
                {
                    _supply = supply;
                    _forced = true;
                    _basesSignature = long.MinValue;
                    _capacities.Clear();
                    Base.Signature = long.MinValue;
                }
            }
            _minute = minute;
            Shared(newMinute);
            HeaderLine();
            RefreshLanes();
            RefreshAirliftKpi();
            RefreshNeedsCount();
            if (SupplyTab.Chosen)
                RefreshBases(newMinute);
            if (DepotsTab.Chosen)
                RefreshDepots();
            if (AirliftsTab.Chosen)
                RefreshAirlifts();
            if (NeedsTab.Chosen)
                RefreshNeeds();
            ShowKpis();
            _forced = false;
        }

        // --- The KPIs ((Q1.3) per tab as views 9 and 10): LANES, MERCHANT FLEET, ESCORTS, AIRLIFT; on the Bases tab BASES and FUEL
        // ASHORE (the boxes the state can fill honestly: no weapons tonnage, no "days at this rate"). Kept as made, shown when they or the tab
        // change.
        private readonly (string Key, string Value, string Sub, bool Warn, string Tip)[] _kpis = new (string, string, string, bool, string)[4];
        private readonly (string Key, string Value, string Sub, bool Warn, string Tip)[] _baseKpis = new (string, string, string, bool, string)[2];
        private int _kpiVersion, _shownKpiVersion = -1;
        private bool _shownBasesKpis;

        private void Kpi(int i, string key, string value, string sub, bool warn, string tip)
        {
            _kpis[i] = (key, value, sub, warn, tip);
            _kpiVersion++;
        }

        private void ShowKpis()
        {
            bool bases = SupplyTab.Chosen && _baseKpis[0].Key != null;
            if (_kpiVersion == _shownKpiVersion && bases == _shownBasesKpis)
                return;
            _shownKpiVersion = _kpiVersion;
            _shownBasesKpis = bases;
            for (int i = 0; i < _kpis.Length; i++)
            {
                var k = bases ? (i < _baseKpis.Length ? _baseKpis[i] : default) : _kpis[i];
                if (k.Key == null)
                    Header[i].Clear();
                else
                    Header[i].Fill(k.Key, k.Value, k.Sub, k.Warn, k.Tip);
            }
        }

        // (How many times a part's texts were made: a tick that changes nothing makes none, tests/UI.Tests.)
        internal int Builds;

        private long _minute = long.MinValue;
        private (int Flow, int Routes, double Pool) _supply;
        private bool _forced = true;
        // (Cheap signatures read each tick, shared by the parts: the bases we hold; the flow's figures (each new minute, or after a change of
        // ours); the bases' stocks; the depots' damage.)
        private long _owners, _flow = long.MinValue, _stocks, _strikes;

        private void Shared(bool newMinute)
        {
            CampaignState state = _sim.State;
            long owners = 17, stocks = 17;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                if (state.OwnerOf(b.id) != _sideId)
                    continue;
                owners = FleetList.Mix(owners, b.id.GetHashCode());
                BaseStock stock = state.StockOf(b.id);
                stocks = FleetList.Mix(FleetList.Mix(stocks, (long)Math.Round(stock.ShipFuelT)), (long)Math.Round(stock.JetFuelT));
                foreach (KeyValuePair<string, int> ammo in stock.Ammo)
                    stocks = FleetList.Mix(FleetList.Mix(stocks, ammo.Key.GetHashCode()), ammo.Value);
            }
            _owners = owners;
            _stocks = stocks;
            // ((Q1.3) The depots' damage: none, nothing to walk; else read again each new minute, after an order of ours, or as soon as
            // a strike is recorded with the clock held (a depot damaged anew: the dictionary's count; one struck again: its strikes, read from
            // the records kept at the last walk, a plain list). A SortedDictionary's walk allocates its enumerator's stack.)
            long hits = 17;
            foreach (DepotDamage record in _damageRecords)
                hits = FleetList.Mix(FleetList.Mix(hits, record.Until.Count), record.LastHit.Ticks);
            if (state.SeaLanes.DepotDamage.Count == 0)
            {
                _strikes = 17;
                _damageRecords.Clear();
            }
            else if (newMinute || _forced || _strikes == 17 || state.SeaLanes.DepotDamage.Count != _damageRecords.Count || hits != _damageHits)
            {
                long strikes = 19;
                _damageRecords.Clear();
                hits = 17;
                foreach (KeyValuePair<string, DepotDamage> damage in state.SeaLanes.DepotDamage)
                {
                    _damageRecords.Add(damage.Value);
                    hits = FleetList.Mix(FleetList.Mix(hits, damage.Value.Until.Count), damage.Value.LastHit.Ticks);
                    strikes = FleetList.Mix(strikes, damage.Key.GetHashCode());
                    foreach (DateTime until in damage.Value.Until)
                        if (until > state.Now)
                            strikes = FleetList.Mix(strikes, until.Ticks / TimeSpan.TicksPerMinute);
                }
                _strikes = strikes;
                _damageHits = hits;
            }
            // Our lane segments' qualities as shown (whole percent): the lanes' rows, a base's "limited by its weakest segment", a depot's lanes.
            long qualities = FleetList.Mix(FleetList.Mix(17, _sim.Lanes.Version), _sim.Lanes.Revision);
            foreach (LaneSegmentState segment in state.SeaLanes.Segments)
                if (segment.SideId == _sideId)
                    qualities = FleetList.Mix(qualities, (long)Math.Round(segment.Quality));
            _qualities = qualities;
            if (newMinute || _forced || _flow == long.MinValue)
            {
                SideFlow flow = _sim.Flow.FlowOf(_sideId);
                long f = FleetList.Mix(17, Whole(flow.Strain * 100));
                foreach (LaneFlowRow row in flow.Rows)
                {
                    f = FleetList.Mix(FleetList.Mix(f, row.Lane.Key.GetHashCode()), Whole(row.Strain * 100));
                    f = FleetList.Mix(FleetList.Mix(f, Tonnes(row.AskT)), Tonnes(row.CapacityT));
                    f = FleetList.Mix(FleetList.Mix(f, Tonnes(LogisticsReadout.InflowOf(row))), Whole(row.OutputCut * 100));
                    f = FleetList.Mix(FleetList.Mix(f, (int)row.Priority), Whole(row.Quality));
                }
                // (What the pool line and Buy tonnage read: the need, the tonnage.)
                f = FleetList.Mix(FleetList.Mix(f, Tonnes(_sim.Flow.NeedOf(_sideId))), Tonnes(_sim.Flow.TonnageOf(_sideId)));
                _flow = f;
                _sideStrain = flow.Strain;
            }
        }

        private long _qualities, _damageHits;
        private readonly List<DepotDamage> _damageRecords = new List<DepotDamage>();

        // ((Q1.3) A tonnage as Lanes.AboutTonnes shows it: to the hundred from 100 t, to the tonne below.)
        private static long Tonnes(double t) => double.IsNaN(t) || double.IsInfinity(t) ? Whole(t) : t >= 100 ? (long)Math.Round(t / 100) * 100 : (long)Math.Round(t);

        private double _sideStrain;

        // A figure as an integer for a signature (infinity and NaN their own).
        private static long Whole(double value) => double.IsNaN(value) ? -3 : double.IsPositiveInfinity(value) ? -2 : double.IsNegativeInfinity(value) ? -4 : (long)Math.Round(value);

        private static long Hash(string text) => text == null ? 0 : text.GetHashCode();

        // --- The header ------------------------------------------------------------------------------------------------------------------

        private long _contextSignature = long.MinValue;

        // "Sea lanes, stocks, depots, airlifts · supply from Yokosuka, Guam, Pearl Harbor · 2 named convoys at sea"; the depots, the named convoys
        // at sea and those waiting in port for a depot (0.25, audit F53: no tab lists them).
        private void HeaderLine()
        {
            CampaignState state = _sim.State;
            int atSea = 0, waiting = 0;
            foreach (TaskForce group in state.TaskForces)
                if (group.SideId == _sideId && group.Convoy != null)
                {
                    if (group.AtSea)
                        atSea++;
                    else if (group.Convoy.Waiting)
                        waiting++;
                }
            long signature = FleetList.Mix(FleetList.Mix(_owners, atSea), waiting);
            if (signature == _contextSignature)
                return;
            _contextSignature = signature;
            Builds++;
            var depots = new List<string>();
            foreach (BaseDefinition b in state.Definition.bases)
                if (state.IsDepot(b) && state.OwnerOf(b.id) == _sideId)
                    depots.Add(b.name);
            Header.Context = (depots.Count == 0 ? "No depot left: nothing can be supplied" : "Sea lanes, stocks, depots, airlifts · supply from " + string.Join(", ", depots))
                             + (atSea == 0 ? "" : $" · {atSea} named convoy{(atSea == 1 ? "" : "s")} at sea")
                             + (waiting == 0 ? "" : $" · {waiting} waiting in port for a depot");
            int bases = 0;
            foreach (BaseDefinition b in state.Definition.bases)
                if (state.OwnerOf(b.id) == _sideId)
                    bases++;
            SupplyTab.Count = bases.ToString();
            DepotsTab.Count = depots.Count.ToString();
        }

        // ===================================================================================================================================
        // Sea lanes
        // ===================================================================================================================================

        public ObservableCollection<SeaLaneRow> SeaLanes { get; } = new ObservableCollection<SeaLaneRow>();
        public LaneDetail Lane { get; } = new LaneDetail();
        private string _escortCost = "", _lanesEmpty = "", _pendingEscorts = "";
        // "Escorts: 18 points a day on 3 lanes · you have 140 points" (the rule in its (i): EscortRule).
        public string EscortCost { get => _escortCost; private set => Set(ref _escortCost, value); }
        // ((1.0.3, B13) What each lane's Set will do, a line a lane picked: "Pearl Harbor – Wake Island: None → Light, 2 points
        // a day · Set pays 2 now for today"; "" none picked.)
        public string PendingEscorts
        {
            get => _pendingEscorts;
            private set
            {
                if (Set(ref _pendingEscorts, value ?? ""))
                    OnChanged(nameof(PendingEscortsVisibility));
            }
        }
        public Visibility PendingEscortsVisibility => _pendingEscorts.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.3, B13) A lane's level picked and not yet set, by lane key: no point is paid until its Set.)
        private readonly Dictionary<string, EscortLevel> _picked = new Dictionary<string, EscortLevel>();
        private readonly Dictionary<string, EscortLevel> _reviewedEscort = new();
        public string LanesEmpty
        {
            get => _lanesEmpty;
            private set
            {
                if (Set(ref _lanesEmpty, value ?? ""))
                    OnChanged(nameof(LanesEmptyVisibility));
            }
        }
        public Visibility LanesEmptyVisibility => _lanesEmpty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public ICommand QualitySortCommand { get; }
        public ICommand NameSortCommand { get; }
        public ICommand StrainSortCommand { get; }
        public string QualityTag => LaneTag(LaneSort.Quality);
        public string NameTag => LaneTag(LaneSort.Name);
        public string StrainTag => LaneTag(LaneSort.Strain);
        private LaneSort _laneSort = LaneSort.Quality;
        private bool _laneAscending = true;
        private string _selectedLane;
        private long _lanesSignature = long.MinValue;
        private List<LogisticsReadout.LaneLine> _lines = new List<LogisticsReadout.LaneLine>();
        private readonly List<LogisticsReadout.LaneLine> _sortedLines = new List<LogisticsReadout.LaneLine>();

        private string LaneTag(LaneSort sort) => _laneSort != sort ? "" : _laneAscending ? "up" : "down";

        private ICommand LaneSortCommand(LaneSort sort) => Command("Sort the lanes", () =>
        {
            _laneAscending = _laneSort != sort || !_laneAscending;
            _laneSort = sort;
            OnChanged(nameof(QualityTag));
            OnChanged(nameof(NameTag));
            OnChanged(nameof(StrainTag));
            _lanesSignature = long.MinValue;
            Refresh();
        });

        // The lanes' rows, the header's LANES and ESCORTS, the tab's count and the selected lane: made again only when what they show changes
        // (the network, a segment's quality or causes as shown, the escorts, the points, the tonnage, the flow, the depots' damage, the order).
        private void RefreshLanes()
        {
            CampaignState state = _sim.State;
            long signature = FleetList.Mix(FleetList.Mix(17, _qualities), _flow);
            foreach (KeyValuePair<string, LaneEscort> escort in state.SeaLanes.Escorts)
                if (escort.Value.SideId == _sideId)
                    signature = FleetList.Mix(FleetList.Mix(signature, escort.Key.GetHashCode()), (int)escort.Value.Level + 1);
            signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, state.PointsOf(_sideId)), _strikes), _owners);
            signature = FleetList.Mix(FleetList.Mix(signature, (int)_laneSort), _laneAscending ? 1 : 0);
            if (signature == _lanesSignature)
                return;
            _lanesSignature = signature;
            Builds++;
            _lines = LogisticsReadout.LanesOf(_sim, _sideId);
            _sortedLines.Clear();
            _sortedLines.AddRange(_lines);
            LaneSort sort = _laneSort;
            bool ascending = _laneAscending;
            _sortedLines.Sort((a, b) => LogisticsList.CompareLanes(sort, ascending, a.Quality, a.AskT < 1 ? 0 : a.Strain, a.Name, a.Key, b.Quality, b.AskT < 1 ? 0 : b.Strain, b.Name, b.Key));
            // ((1.0.3, B13) A pick on a lane no longer listed, or now the level in force (set elsewhere), forgotten.)
            if (_picked.Count > 0)
                foreach (string key in new List<string>(_picked.Keys))
                    if (!(_lines.Find(l => l.Key == key) is LogisticsReadout.LaneLine picked) || picked.Level == _picked[key])
                    {
                        _picked.Remove(key);
                        _reviewedEscort.Remove(key);
                    }
            RowSync.Sync(SeaLanes, _sortedLines, r => r.Key, l => l.Key, LaneRow, FillLane);
            var pending = new List<string>();
            foreach (LogisticsReadout.LaneLine line in _sortedLines)
                if (_picked.TryGetValue(line.Key, out EscortLevel level))
                {
                    int extra = LogisticsReadout.RaiseCost(state, line.Lane, level);
                    pending.Add($"{line.Lane.Name}: {line.Level} → {level}, {(level == EscortLevel.None ? "free" : $"{LaneAttrition.CostOf(level)} points a day")} · "
                                + (extra > 0 ? $"Set pays {extra} now for today" : "nothing is paid back for today"));
                }
            PendingEscorts = string.Join("\n", pending);
            int good = 0, strained = 0, cut = 0, escorted = 0;
            foreach (LogisticsReadout.LaneLine line in _lines)
            {
                if (line.Condition == LaneCondition.Secure)
                    good++;
                else if (line.Condition == LaneCondition.Contested)
                    strained++;
                else
                    cut++;
                if (line.Level != EscortLevel.None)
                    escorted++;
            }
            LanesTab.Count = _lines.Count.ToString();
            Kpi(0, "Lanes", _lines.Count.ToString(), LogisticsList.LanesSub(good, strained, cut), strained + cut > 0, QualityTip);
            int cost = _sim.Attrition.DailyCostOf(_sideId), points = state.PointsOf(_sideId);
            // ((Rework G9) Only those the player pays for: a sector commander's outside his post in Career are free.)
            escorted = _sim.Attrition.PaidLanesOf(_sideId);
            Kpi(2, "Escorts", cost == 0 ? "none" : $"−{cost} a day", $"{escorted} lane{(escorted == 1 ? "" : "s")} escorted", false, EscortRule);
            EscortCost = (cost == 0 ? "No escorts bought" : $"Escorts cost {cost} point{(cost == 1 ? "" : "s")} a day on {escorted} lane{(escorted == 1 ? "" : "s")}")
                         + $" · you have {points:N0} points";
            LanesEmpty = _lines.Count == 0 ? "No sea lane of ours: no depot reaches a base of ours by sea." : "";
            // The merchant fleet's box: its tonnage, the side's strain.
            double tonnage = _sim.Flow.TonnageOf(_sideId);
            Kpi(1, "Merchant fleet", Lanes.AboutTonnes(tonnage), $"strain {LogisticsReadout.StrainText(_sideStrain)}",
                           LaneFlow.StrainLevelOf(_sideStrain) == StrainLevel.Red, LogisticsReadout.PoolLine(_sim, _sideId) + " " + SideStrainTip);
            if (_selectedLane == null || !HasLane(_selectedLane))
                _selectedLane = _sortedLines.Count > 0 ? _sortedLines[0].Key : null;
            foreach (SeaLaneRow row in SeaLanes)
                row.Selected = row.Key == _selectedLane;
            FillLaneDetail();
        }

        private bool HasLane(string key)
        {
            foreach (LogisticsReadout.LaneLine line in _lines)
                if (line.Key == key)
                    return true;
            return false;
        }

        // A lane's row: its commands once (its escort choices, Show, select), its texts (FillLane).
        private SeaLaneRow LaneRow(LogisticsReadout.LaneLine line)
        {
            string key = line.Key;
            var row = new SeaLaneRow
            {
                Key = key,
                Escorts = new List<SwitchChoice>
                {
                    new SwitchChoice("None", EscortCommand(key, EscortLevel.None)),
                    new SwitchChoice("Light", EscortCommand(key, EscortLevel.Light)),
                    new SwitchChoice("Strong", EscortCommand(key, EscortLevel.Strong)),
                },
                SetCommand = SetEscortCommand(key),
                ShowCommand = Command("Show lane", () =>
                {
                    // (Its weakest segment now, the row's figures may be an hour old.)
                    SupplyLane lane = _sim.Lanes.Network.Lane(key);
                    LaneSegment weakest = lane != null ? _sim.Lanes.QualityOf(lane).Weakest : null;
                    if (weakest != null)
                        _center(weakest.Mid);
                }),
                SelectCommand = Command("Select lane", () => SelectLane(key)),
            };
            FillLane(row, line);
            return row;
        }

        private void FillLane(SeaLaneRow row, LogisticsReadout.LaneLine line)
        {
            row.Line = line;
            row.Name = $"{line.From} – {line.To}{(line.Lane.TopUp ? " (across the ocean)" : "")}";
            string where = line.Weakest == null ? "no segment" : SeaOf(line.Weakest.Mid) ?? line.WeakestPlace;
            row.Sub = $"{where} · " + (line.AskT < 1 ? "asks nothing now" : $"{Lanes.AboutTonnes(line.InflowT)} a day");
            row.Quality = $"{line.Quality:0}";
            row.QualityBrush = Supplies.ConditionBrush(line.Condition);
            row.QualityWidth = SeaLaneRow.BarWidth * Math.Max(0, Math.Min(100, line.Quality)) / 100;
            row.Strain = line.AskT < 1 ? "—" : LogisticsReadout.StrainText(line.Strain);
            row.StrainBrush = line.AskT < 1 ? Supplies.StrainBrush(StrainLevel.Green) : Supplies.StrainBrush(line.StrainLevel);
            LaneSegmentState record = line.Weakest != null ? _sim.Lanes.StateOf(line.Weakest) : null;
            row.Threats = LogisticsList.Threats(record != null ? Lanes.FogSafe(record, _sideId) : null);
            row.Cut = line.Condition == LaneCondition.Interdicted;
            row.ThreatsTip = line.Causes.Count == 0 ? "Nothing lowers its weakest segment now" : string.Join("\n", line.Causes);
            bool picked = _picked.TryGetValue(line.Key, out EscortLevel pick);
            for (int i = 0; i < row.Escorts.Count; i++)
            {
                var level = (EscortLevel)i;
                row.Escorts[i].On = level == line.Level;
                // ((1.0.3, B13) The level picked, previewed in the orange outline; the one in force still lit.)
                row.Escorts[i].Preview = picked && level == pick;
                row.Escorts[i].Tip = EscortTip(line.Lane, level, line.Level);
            }
            // ((1.0.3, B13) "Set · n" while a level other than the one in force is picked; greyed with the refusal in its tip without the points.)
            row.SetVisibility = picked ? Visibility.Visible : Visibility.Collapsed;
            if (picked)
            {
                int extra = LogisticsReadout.RaiseCost(_sim.State, line.Lane, pick);
                string refused = LogisticsReadout.EscortRefusal(_sim.State, line.Lane, pick);
                row.SetText = extra > 0 ? $"Set · {extra}" : "Set";
                row.SetEnabled = refused == null;
                row.SetTip = refused;
            }
        }

        private void SelectLane(string key)
        {
            _selectedLane = key;
            foreach (SeaLaneRow row in SeaLanes)
                row.Selected = row.Key == key;
            FillLaneDetail();
        }

        // The selected lane's chart (made again only when the lane, the network or its segments' colours and threats change), its segments,
        // why it is held back and what it feeds.
        private void FillLaneDetail()
        {
            LogisticsReadout.LaneLine line = null;
            foreach (LogisticsReadout.LaneLine l in _lines)
                if (l.Key == _selectedLane)
                    line = l;
            Lane.Shown = line != null;
            if (line == null)
                return;
            CampaignState state = _sim.State;
            Lane.Name = $"{line.From} – {line.To}";
            SupplyLane lane = line.Lane;
            var segments = new List<LaneSegmentLine>(lane.Segments.Count);
            long chart = FleetList.Mix(FleetList.Mix(17, _sim.Lanes.Version), line.Key.GetHashCode());
            foreach (LaneSegment segment in lane.Segments)
            {
                LaneSegmentState record = _sim.Lanes.StateOf(segment);
                double quality = record?.Quality ?? 100;
                LaneCondition condition = Lanes.ConditionOf(quality);
                bool threat = ThreatOn(record);
                chart = FleetList.Mix(FleetList.Mix(chart, (int)condition), threat ? 1 : 0);
                segments.Add(new LaneSegmentLine { Place = SeaOf(segment.Mid) ?? CampaignLogs.Place(state, segment.Mid), Quality = $"{quality:0}", QualityBrush = Supplies.ConditionBrush(condition) });
            }
            RowSync.Sync(Lane.Segments, segments, s => s.Place + "|" + s.Quality, s => s.Place + "|" + s.Quality, s => s, null);
            if (chart != _chartSignature)
            {
                _chartSignature = chart;
                DrawChart(line);
            }
            var why = new List<string>();
            if (LogisticsReadout.LimitOf(_sim, line.Row) is string limit)
                why.Add($"Limited by {limit}.");
            why.AddRange(line.Causes);
            Lane.Why = why.Count == 0 ? "Nothing holds it back now." : string.Join("\n", why);
            Lane.Feeds = $"{line.To}{(line.Lane.TopUp ? " (its depot topped up)" : "")} · "
                         + (line.AskT < 1 ? "asks nothing now" : $"{Lanes.AboutTonnes(line.InflowT)} a day of {Lanes.AboutTonnes(line.AskT)} asked")
                         + (line.OutputCut > 0 ? $" · {line.From} depot struck, −{line.OutputCut * 100:0} %" : "");
        }

        private long _chartSignature = long.MinValue;

        // Whether a segment's causes, as we may see them, lower it (a threat ring on the chart).
        private bool ThreatOn(LaneSegmentState record)
        {
            if (record == null)
                return false;
            foreach (LaneCause cause in Lanes.FogSafe(record, _sideId))
                if (LogisticsList.IsThreat(cause))
                    return true;
            return false;
        }

        private static readonly Brush ThreatFill = new SolidColorBrush(Color.FromArgb(0x30, 0xD3, 0x5B, 0x55));
        private static readonly Brush ThreatStroke = new SolidColorBrush(Color.FromArgb(0xC0, 0xD3, 0x5B, 0x55));

        // The chart: the lane's segments fitted into the box, each one path in its quality's colour (the map lanes' track look), a red ring on
        // each segment its causes lower, its two ends named.
        private void DrawChart(LogisticsReadout.LaneLine line)
        {
            Lane.Chart.Clear();
            Lane.Labels.Clear();
            SupplyLane lane = line.Lane;
            var points = new List<IReadOnlyList<GeoPoint>>(lane.Segments.Count + 1);
            foreach (LaneSegment segment in lane.Segments)
                points.Add(segment.Points);
            if (lane.Route != null && lane.Route.Count > 0)
                points.Add(lane.Route);
            LogisticsList.ChartFrame frame = LogisticsList.Frame(points, LaneDetail.ChartWidth, LaneDetail.ChartHeight, 28);
            if (!frame.Valid)
                return;
            foreach (LaneSegment segment in lane.Segments)
            {
                LaneSegmentState record = _sim.Lanes.StateOf(segment);
                string data = LogisticsList.TrackData(segment.Points, frame, 12, 3.5);
                if (data.Length > 0)
                    Lane.Chart.Add(new ChartPart { Data = Geometry.Parse(data), Stroke = Supplies.ConditionBrush(Lanes.ConditionOf(record?.Quality ?? 100)), Thickness = 2 });
                if (ThreatOn(record))
                {
                    var (x, y) = frame.Map(segment.Mid);
                    Lane.Chart.Add(new ChartPart { Data = Geometry.Parse(LogisticsList.CircleData(x, y, 16)), Stroke = ThreatStroke, Fill = ThreatFill, Thickness = 1 });
                }
            }
            if (lane.Route != null && lane.Route.Count > 0)
            {
                Label(line.From, frame.Map(lane.Route[0]));
                Label(line.To, frame.Map(lane.Route[lane.Route.Count - 1]));
            }
        }

        // A base's name beside its end of the chart, kept inside the box.
        private void Label(string text, (double X, double Y) at)
        {
            double x = Math.Max(2, Math.Min(LaneDetail.ChartWidth - 110, at.X + 6)), y = Math.Max(2, Math.Min(LaneDetail.ChartHeight - 16, at.Y - 16));
            Lane.Labels.Add(new ChartLabel { Text = text, Margin = new Thickness((float)x, (float)y, 0, 0) });
        }

        // "Light: 2 points a day (cuts the threat on the lane by 30 % and what an attack sinks). Pays 2 points now." or why it can't.
        private string EscortTip(SupplyLane lane, EscortLevel level, EscortLevel now)
        {
            string what = level == EscortLevel.None ? "None: free, no protection"
                : $"{level}: {LaneAttrition.CostOf(level)} points a day, cuts the threat on the lane by {LaneAttrition.Cut(level) * 100:0} % and what an attack sinks";
            if (level == now)
                return what + ". Chosen now.";
            string refused = LogisticsReadout.EscortRefusal(_sim.State, lane, level);
            int extra = LogisticsReadout.RaiseCost(_sim.State, lane, level);
            // ((1.0.3, B13: "Set pays 2 points now for today") Paid by the lane's Set, not by the pick.)
            return what + ". " + (refused ?? (extra > 0 ? $"Set pays {extra} point{(extra == 1 ? "" : "s")} now for today." : "Nothing is paid back for today."));
        }

        // Why the player may not change this lane's escorts at all now: the lessons, or in Career a lane into a base outside his command; null.
        private string EscortShut(SupplyLane lane) =>
            // ((Rework M1a: lanes belong to the sector of the base they supply) In Career, only a lane into a base of the
            // player's command: Sim/Career.CommandsBase.)
            // ((Tutorial lessons 11 to 14) Shut while the lessons run: the lessons' line (Tutorial.LessonGates.Escort).)
            Lessons.Refused(_sim.State, Tutorial.LessonGates.Escort) ?? (lane != null ? Career.OutsideBaseText(_sim.State, lane.ToId) : null);

        // ((1.0.3, B13: picking a level only previews it, a Set button applies and pays it) A pick: nothing
        // paid, the level previewed with its Set; the level in force picked again drops the preview. Shut (the lessons, Career): the line why.
        private ICommand EscortCommand(string laneKey, EscortLevel level) => Command("Lane escort", () =>
        {
            SupplyLane lane = _sim.Lanes.Network.Lane(laneKey);
            if (EscortShut(lane) is string shut)
            {
                Say(shut);
                return;
            }
            if (lane == null || level == _sim.Attrition.GetEscortLevel(laneKey))
            {
                _picked.Remove(laneKey);
                _reviewedEscort.Remove(laneKey);
            }
            else
            {
                _picked[laneKey] = level;
                if (_sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
                    _reviewedEscort[laneKey] = _sim.Attrition.GetEscortLevel(laneKey);
            }
            _lanesSignature = long.MinValue;
            Refresh();
        });

        // ((1.0.3, B13) The window closed: its picks forgotten, so it opens again on the levels in force (StrategyViewModel.SetPanel).)
        internal void Closed()
        {
            if (_picked.Count == 0)
                return;
            _picked.Clear();
            _reviewedEscort.Clear();
            _lanesSignature = long.MinValue;
        }

        // ((1.0.3, B13) The lane's Set: its picked level set and paid (LaneAttrition.SetEscortLevel: the day's difference for a raise, nothing back
        // for a cut), the message line in today's words.)
        private ICommand SetEscortCommand(string laneKey) => Command("Set lane escort", () =>
        {
            if (!_picked.TryGetValue(laneKey, out EscortLevel level))
                return;
            SupplyLane lane = _sim.Lanes.Network.Lane(laneKey);
            if (_reviewedEscort.TryGetValue(laneKey, out var basis) &&
                (lane == null || _sim.Attrition.GetEscortLevel(laneKey) != basis))
            {
                _picked.Remove(laneKey);
                _reviewedEscort.Remove(laneKey);
                Say(Core.Multiplayer.DecisionGuard.Conflict);
                return;
            }
            if (_sim.GuestView)
            {
                string reply = _sim.Decide(new Core.Multiplayer.Decision { Kind = "escort-level", Key = laneKey, Count = (int)level },
                    error =>
                    {
                        if (error == null && _picked.TryGetValue(laneKey, out var current) && current == level)
                        {
                            _picked.Remove(laneKey);
                            _reviewedEscort.Remove(laneKey);
                        }
                        Say(error, "Escort level updated.");
                    });
                Say(reply, "Waiting for host.");
                return;
            }
            string refused = EscortShut(lane) ?? _sim.Attrition.SetEscortLevel(laneKey, level);
            // ((Rework F3-2) Set by the player: his, never changed by its region's commander until handed back.)
            if (refused == null)
            {
                _sim.State.Command?.PlayerSetsEscort(laneKey);
                _picked.Remove(laneKey);
                _reviewedEscort.Remove(laneKey);
            }
            Say(refused, lane == null ? null : level == EscortLevel.None ? $"Escorts on the {lane.Name} lane stood down." : $"{level} escorts on the {lane.Name} lane.");
        });

        // The sea a point is in: its sector's name (the baked sector map, State.Sectors), or null (no map, or a sector without a name).
        private readonly Dictionary<string, string> _sectorNames = new Dictionary<string, string>();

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

        // ===================================================================================================================================
        // Bases
        // ===================================================================================================================================

        public ObservableCollection<StockBaseRow> Bases { get; } = new ObservableCollection<StockBaseRow>();
        public BaseDetail Base { get; } = new BaseDetail();
        public ICommand BaseSortCommand { get; }
        public ICommand StockedSortCommand { get; }
        public ICommand FuelSortCommand { get; }
        public ICommand WeaponsSortCommand { get; }
        public ICommand PrioritySortCommand { get; }
        public string BaseTag => BasesTag(BaseSort.Base);
        public string StockedTag => BasesTag(BaseSort.Stocked);
        public string FuelTag => BasesTag(BaseSort.Fuel);
        public string WeaponsTag => BasesTag(BaseSort.Weapons);
        public string PriorityTag => BasesTag(BaseSort.Priority);
        private BaseSort _baseSort = BaseSort.Base;
        private bool _baseAscending = true;
        private string _selectedBase, _openSource;
        private long _basesSignature = long.MinValue;
        private long _basesHour = long.MinValue;
        // What each base may hold (Supply.CapacityOf: a depot's sums every base's targets), worked out once an hour or when the list is made.
        private readonly Dictionary<string, BaseStock> _capacities = new Dictionary<string, BaseStock>();
        private readonly List<BaseDefinition> _shownBases = new List<BaseDefinition>();

        private string BasesTag(BaseSort sort) => _baseSort != sort ? "" : _baseAscending ? "up" : "down";

        private ICommand BasesSortCommand(BaseSort sort) => Command("Sort the bases", () =>
        {
            _baseAscending = _baseSort != sort || !_baseAscending;
            _baseSort = sort;
            foreach (string name in new[] { nameof(BaseTag), nameof(StockedTag), nameof(FuelTag), nameof(WeaponsTag), nameof(PriorityTag) })
                OnChanged(name);
            _basesSignature = long.MinValue;
            Refresh();
        });

        private BaseStock Capacity(BaseDefinition b) => _capacities.TryGetValue(b.id, out BaseStock capacity) ? capacity : _capacities[b.id] = _sim.Supply.CapacityOf(b);

        // An airfield that draws from its port's stocks (its lane and limits are its port's). ((Audit M03) Only while its side holds that port:
        // else it has a lane of its own, Supply.Destinations.)
        private bool Drawing(BaseDefinition b) => b.kind == BaseKind.AirBase && b.port != null && _sim.State.OwnerOf(b.port) == _sim.State.OwnerOf(b.id);

        // The list: made again when the bases we hold, their stocks, priorities, the order or the campaign hour (what they may hold) change.
        private void RefreshBases(bool newMinute)
        {
            CampaignState state = _sim.State;
            long hour = state.Now.Ticks / TimeSpan.TicksPerHour;
            long signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(_owners, _stocks), hour), FleetList.Mix((int)_baseSort, _baseAscending ? 1 : 0));
            foreach (KeyValuePair<string, SupplyPriority> priority in state.SupplyPriorities)
                signature = FleetList.Mix(FleetList.Mix(signature, priority.Key.GetHashCode()), (int)priority.Value + 1);
            if (signature != _basesSignature)
            {
                _basesSignature = signature;
                Builds++;
                if (hour != _basesHour)
                {
                    _basesHour = hour;
                    _capacities.Clear();
                }
                List<BaseDefinition> bases = state.Definition.bases.Where(b => state.OwnerOf(b.id) == _sideId).ToList();
                int Order(BaseDefinition b) => state.IsDepot(b) ? 2 : Drawing(b) ? 1 : 0;
                List<BaseDefinition> shownBases = SupplyOrder.Fixed(bases, Order);
                var rows = new List<StockBaseRow>(shownBases.Count);
                for (int i = 0; i < shownBases.Count; i++)
                {
                    BaseDefinition b = shownBases[i];
                    StockBaseRow row = BaseRowOf(b.id) ?? NewBaseRow(b);
                    row.Order = i;
                    FillBase(row, b);
                    rows.Add(row);
                }
                BaseSort sort = _baseSort;
                bool ascending = _baseAscending;
                rows.Sort((a, b) => LogisticsList.CompareBases(sort, ascending, a.Order, a.Stocked, a.Fuel.Percent, a.Weapons.Percent, a.PriorityValue,
                                                               b.Order, b.Stocked, b.Fuel.Percent, b.Weapons.Percent, b.PriorityValue));
                RowSync.Sync(Bases, rows, r => r.BaseId, r => r.BaseId, r => r, null);
                _shownBases.Clear();
                _shownBases.AddRange(shownBases);
                // The tab's KPIs: our bases and those low on weapons (under FleetList.ShortPercent: their bar's amber), the fuel ashore.
                int low = 0;
                double ship = 0, jet = 0;
                foreach (StockBaseRow row in rows)
                    if (row.Weapons.Short)
                        low++;
                foreach (BaseDefinition b in shownBases)
                {
                    BaseStock stock = state.StockOf(b.id);
                    ship += stock.ShipFuelT;
                    jet += stock.JetFuelT;
                }
                _baseKpis[0] = ("Bases", rows.Count.ToString(), $"{low} low on weapons", low > 0,
                                $"Our bases; low on weapons: under {FleetList.ShortPercent} % of what each should hold");
                _baseKpis[1] = ("Fuel ashore", Lanes.AboutTonnes(ship + jet), $"ship {Lanes.AboutTonnes(ship)} · aviation {Lanes.AboutTonnes(jet)}", false,
                                "The ship and aviation fuel in all our bases' stocks, the depots' included");
                _kpiVersion++;
                if (_selectedBase == null || BaseRowOf(_selectedBase) == null)
                    _selectedBase = Bases.Count > 0 ? Bases[0].BaseId : null;
                foreach (StockBaseRow row in Bases)
                    row.Selected = row.BaseId == _selectedBase;
                Base.Signature = long.MinValue;
            }
            FillBaseDetail(newMinute);
        }

        private StockBaseRow BaseRowOf(string id)
        {
            foreach (StockBaseRow row in Bases)
                if (row.BaseId == id)
                    return row;
            return null;
        }

        private StockBaseRow NewBaseRow(BaseDefinition b)
        {
            string id = b.id;
            return new StockBaseRow
            {
                BaseId = id,
                Name = b.name,
                Kind = KindOf(b),
                Icon = b.kind == BaseKind.AirBase ? BaseGlyphs.Plane : BaseGlyphs.Anchor,
                SelectCommand = Command("Select base", () => SelectBase(id)),
            };
        }

        // "port · air", "naval base · depot", "airfield".
        private string KindOf(BaseDefinition b) =>
            (b.kind == BaseKind.NavalBase ? "naval base" : b.kind == BaseKind.AirBase ? "airfield" : "port") + (b.kind != BaseKind.AirBase && _sim.State.Definition.ColocatedAirfield(b) != null ? " · air" : "")
            + (_sim.State.IsDepot(b) ? " · depot" : "") + (b.shipyard ? " · shipyard" : "");

        private void FillBase(StockBaseRow row, BaseDefinition b)
        {
            CampaignState state = _sim.State;
            BaseStock stock = state.StockOf(b.id), capacity = Capacity(b);
            int level = Supplies.Level(stock, capacity);
            row.Stocked = level;
            row.FillPips(level);
            row.StockedTip = $"{level} % stocked, against what it may hold";
            row.Fuel.Fill(LogisticsList.Percent(LogisticsList.FuelShare(stock, capacity)));
            row.Weapons.Fill(LogisticsList.Percent(LogisticsList.WeaponsShare(stock, capacity)));
            bool supplied = !state.IsDepot(b) && !Drawing(b);
            row.PriorityValue = supplied ? state.PriorityOf(b.id) : (SupplyPriority?)null;
            row.Priority = supplied ? state.PriorityOf(b.id).ToString() : state.IsDepot(b) ? "depot" : "its port's";
            // ((1.0.1 package 7, item 2) When its next delivery comes.)
            row.Next = LogisticsReadout.NextCell(_sim, b, state.IsDepot(b), Drawing(b));
        }

        // ((Rework Q2.1) The BASE window's Open in Logistics: this window at a base on the Bases tab (an airfield listed with its port: the port),
        // or ("Logistics · Airlifts") the Airlifts tab.
        internal void ShowBase(BaseDefinition b, bool airlifts)
        {
            if (airlifts)
            {
                Tabs.Choose(AirliftsTab);
                return;
            }
            Tabs.Choose(SupplyTab);
            Refresh();
            string id = b == null ? null : BaseRowOf(b.id) != null ? b.id : b.port != null && BaseRowOf(b.port) != null ? b.port : null;
            if (id != null)
                SelectBase(id);
        }

        private void SelectBase(string id)
        {
            _selectedBase = id;
            if (_openSource != id)
                _openSource = null;
            foreach (StockBaseRow row in Bases)
                row.Selected = row.BaseId == id;
            Base.Signature = long.MinValue;
            FillBaseDetail(true);
        }

        private long _detailCheap = long.MinValue, _detailMinute = long.MinValue;

        // The selected base: its texts made again when what they show changes (the list's signature, its sources and limits, the source list
        // open, its lock; each new minute its forces in port, its first delivery's hours and the flow).
        private void FillBaseDetail(bool newMinute)
        {
            CampaignState state = _sim.State;
            // ((Q1.3) Its own minute: a new minute seen while another tab was shown must still be read here.)
            newMinute = newMinute || _detailMinute != _minute;
            _detailMinute = _minute;
            long cheap = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(_basesSignature, Hash(_openSource)), _flow), Hash(_selectedBase)), _strikes);
            cheap = FleetList.Mix(cheap, _qualities);
            foreach (KeyValuePair<string, string> source in state.SupplySources)
                cheap = FleetList.Mix(FleetList.Mix(cheap, source.Key.GetHashCode()), Hash(source.Value));
            foreach (KeyValuePair<string, SupplyLimits> limit in state.SeaLanes.Limits)
                cheap = FleetList.Mix(FleetList.Mix(FleetList.Mix(cheap, limit.Key.GetHashCode()), Whole(limit.Value.Weapons * 100)), Whole(limit.Value.Fuel * 100));
            if (cheap == _detailCheap && !newMinute && !_forced && Base.Signature != long.MinValue)
                return;
            _detailCheap = cheap;
            // (Looked up only past the cheap check: CampaignDefinition.Base is a list search.)
            BaseDefinition b = _selectedBase != null ? state.Base(_selectedBase) : null;
            Base.Shown = b != null;
            if (b == null)
                return;
            // (Each minute: its forces in port, its first delivery's hours, its lock.)
            int ships = 0, groups = 0, aircraft = 0, ready = 0;
            foreach (TaskForce group in state.TaskForces)
                if (group.PortId == b.id && group.Convoy == null && group.SideId == _sideId && !group.AtSea)
                {
                    groups++;
                    ships += group.Ships.Count;
                }
            foreach (Squadron squadron in state.Squadrons)
                if (squadron.BaseId == b.id && squadron.AirliftOf == null && squadron.SideId == _sideId)
                    foreach (Airframe airframe in squadron.Airframes)
                    {
                        aircraft++;
                        if (airframe.Status == AirframeStatus.Ready)
                            ready++;
                    }
            long first = _sim.Flow.FirstDeliveryOf(b) is (DateTime at, BaseDefinition from) ? FleetList.Mix((long)Math.Ceiling((at - state.Now).TotalHours), from.id.GetHashCode()) : 0;
            string lockNote = BaseOrders.LockNote(state, b.id);
            long whole = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(cheap, ships), groups), aircraft), ready), first);
            whole = FleetList.Mix(whole, Hash(lockNote));
            if (whole == Base.Signature)
                return;
            Base.Signature = whole;
            Builds++;
            FillBaseTexts(b, ships, groups, aircraft, ready, lockNote);
        }

        private void FillBaseTexts(BaseDefinition b, int ships, int groups, int aircraft, int ready, string lockNote)
        {
            CampaignState state = _sim.State;
            string id = b.id;
            BaseStock stock = state.StockOf(id), capacity = Capacity(b);
            bool depot = state.IsDepot(b), supplied = !depot && !Drawing(b);
            LaneFlowRow lane = supplied ? _sim.Flow.RowOf(b) : null;
            Base.BaseId = id;
            Base.Name = b.name;
            Base.Icon = b.kind == BaseKind.AirBase ? BaseGlyphs.Plane : BaseGlyphs.Anchor;
            string kind = b.kind == BaseKind.NavalBase ? "Naval base" : b.kind == BaseKind.AirBase ? "Airfield" : "Port";
            Base.Line = kind + (b.kind != BaseKind.AirBase && state.Definition.ColocatedAirfield(b) != null ? " and airfield" : "") + (depot ? " · depot" : "")
                        + (b.income > 0 ? $" · +{b.income} points a day" : "")
                        + (lane != null ? $" · fed by {lane.From.name} – {lane.To.name}" : Drawing(b) ? $" · draws from {state.Base(b.port)?.name}" : "");
            // Fuel: the share, what it holds against what it may.
            int fuel = LogisticsList.Percent(LogisticsList.FuelShare(stock, capacity)), weapons = LogisticsList.Percent(LogisticsList.WeaponsShare(stock, capacity));
            var fuels = new List<string>(2);
            if (capacity.ShipFuelT > 0 || stock.ShipFuelT > 0)
                fuels.Add($"ship {Supplies.Tonnes(stock.ShipFuelT)} of {Supplies.Tonnes(capacity.ShipFuelT)}");
            if (capacity.JetFuelT > 0 || stock.JetFuelT > 0)
                fuels.Add($"aviation {Supplies.Tonnes(stock.JetFuelT)} of {Supplies.Tonnes(capacity.JetFuelT)}");
            Base.FuelBox.Value = fuel < 0 ? "—" : $"{fuel} %";
            Base.FuelBox.Sub = fuels.Count == 0 ? "holds no fuel" : string.Join(" · ", fuels);
            Base.FuelBox.Warn = LogisticsList.IsShort(fuel);
            Base.FuelBox.Tip = Base.FuelBox.Sub;
            int rounds = 0, wanted = 0;
            foreach (KeyValuePair<string, int> ammo in stock.Ammo)
                rounds += Math.Max(0, ammo.Value);
            foreach (KeyValuePair<string, int> ammo in capacity.Ammo)
                wanted += Math.Max(0, ammo.Value);
            Base.WeaponsBox.Value = weapons < 0 ? "—" : $"{weapons} %";
            Base.WeaponsBox.Sub = wanted == 0 && rounds == 0 ? "holds no weapons" : $"{rounds:N0} of {wanted:N0} rounds";
            Base.WeaponsBox.Warn = LogisticsList.IsShort(weapons);
            Base.WeaponsBox.Tip = "The mean share of each weapon class it should hold, against what it may hold";
            Base.ForcesBox.Value = groups == 0 ? (aircraft == 0 ? "none" : $"{aircraft} aircraft") : $"{groups} TF{(groups == 1 ? "" : "s")}";
            Base.ForcesBox.Sub = (ships > 0 ? $"{ships} ship{(ships == 1 ? "" : "s")}" : "no ships")
                                 + (aircraft > 0 ? $" · {aircraft} aircraft, {ready} ready" : "");
            Base.ForcesBox.Tip = "Our task forces in port here, and the aircraft of our squadrons at its airfield";
            if (depot)
            {
                Base.SupplyBox.Value = Lanes.AboutTonnes(_sim.Flow.OutputOf(b));
                Base.SupplyBox.Sub = "made a day (a depot)";
                Base.SupplyBox.Warn = DepotStrikes.CutOf(state, id) > 0;
            }
            else if (Drawing(b))
            {
                Base.SupplyBox.Value = "its port's";
                Base.SupplyBox.Sub = $"draws from {state.Base(b.port)?.name}";
                Base.SupplyBox.Warn = false;
            }
            else if (lane == null)
            {
                Base.SupplyBox.Value = "—";
                Base.SupplyBox.Sub = "no sea lane reaches it";
                Base.SupplyBox.Warn = true;
            }
            else
            {
                // ((Audit L46) Asking nothing because its depot has nothing to spare is not "full": said, and warned (LogisticsReadout.Starved).)
                bool starved = LogisticsReadout.Starved(lane);
                Base.SupplyBox.Value = lane.AskT >= 1 ? Lanes.AboutTonnes(LogisticsReadout.InflowOf(lane)) : starved ? "0 t" : "full";
                Base.SupplyBox.Sub = lane.AskT >= 1 ? $"of {Lanes.AboutTonnes(lane.AskT)} asked" : starved ? "nothing to spare" : "asks nothing now";
                Base.SupplyBox.Warn = starved || lane.AskT >= 1 && LaneFlow.StrainLevelOf(lane.Strain) == StrainLevel.Red;
            }
            Base.SupplyBox.Tip = LogisticsReadout.InflowLine(_sim, b) ?? SupplyText(b);
            // Its stocks by class (the list made again only when its figures change).
            long stocks = 17;
            foreach (SupplyClass c in SupplyClasses.All)
                stocks = FleetList.Mix(FleetList.Mix(stocks, HeldOf(stock, c)), capacity.AmmoOf(SupplyClasses.Key(c)));
            if (stocks != Base.StocksSignature)
            {
                Base.StocksSignature = stocks;
                var lines = new List<StockLine>();
                foreach (SupplyClass c in SupplyClasses.All)
                {
                    int has = HeldOf(stock, c), want = capacity.AmmoOf(SupplyClasses.Key(c));
                    if (has <= 0 && want <= 0)
                        continue;
                    lines.Add(new StockLine { Name = SupplyClasses.Name(c), Count = $"{has:N0}", Short = LogisticsList.StockShort(has, want) });
                }
                Base.Stocks = lines;
            }
            // What it asks for.
            Base.Limited = supplied && lane != null;
            SupplyLimits limits = _sim.Flow.LimitsOf(id);
            Base.WeaponsShare = limits.Weapons;
            Base.FuelShare = limits.Fuel;
            Base.HasPriority = supplied;
            SupplyPriority priority = state.PriorityOf(id);
            if (state.Command?.HumanOnly == true && (_priorityBase != id || priority != _priorityShown))
            {
                _priorityBase = id;
                _priorityShown = priority;
                Base.Priorities = PrioritiesFor(id, priority);
            }
            for (int i = 0; i < Base.Priorities.Count; i++)
                Base.Priorities[i].On = supplied && (int)priority == PriorityIndex(i);
            Base.Strain = lane != null && lane.AskT >= 1 ? $"Lane strain {LogisticsReadout.StrainText(lane.Strain)}" : null;
            Base.StrainBrush = lane != null ? Supplies.StrainBrush(LaneFlow.StrainLevelOf(lane.Strain)) : null;
            Base.Limit = lane != null && LogisticsReadout.LimitOf(_sim, lane) is string limit ? $"Limited by {limit}" : null;
            Base.Source = supplied ? SourceText(b) : null;
            // Change only where it can really draw from another depot; else no button, and its list not left open.
            bool choose = supplied && CanChooseSource(b);
            if (!choose && _openSource == id)
                _openSource = null;
            Base.CanChangeSource = choose;
            Base.Sources = choose && _openSource == id ? SourceChoices(b) : new List<ConvoyChoice>();
            Base.LockNote = supplied ? lockNote : null;
            Base.Supply = supplied ? LogisticsReadout.FirstDelivery(_sim, b) : SupplyText(b);
            // ((1.0.1 package 7, item 2) Its lane's deliveries: next, the last three, held back, sunk.)
            Base.Deliveries = supplied ? LogisticsReadout.Deliveries(_sim, b) : null;
        }

        // (The switch's order Low, Medium, High against the enum's values.)
        private static int PriorityIndex(int i) => (int)(i == 0 ? SupplyPriority.Low : i == 1 ? SupplyPriority.Medium : SupplyPriority.High);

        // Rounds of a class a stock holds: under the class's key, and weapons under their own key (an older save's) counted in their class.
        private int HeldOf(BaseStock stock, SupplyClass c)
        {
            int held = 0;
            foreach (KeyValuePair<string, int> entry in stock.Ammo)
            {
                if (entry.Value <= 0)
                    continue;
                if (SupplyClasses.IsClassKey(entry.Key) ? entry.Key == SupplyClasses.Key(c) : SupplyClasses.OfKey(SupplyClasses.KeyFor(_sim.Catalog, entry.Key) ?? "") == c)
                    held += entry.Value;
            }
            return held;
        }

        // How a base is supplied when no lane of its own reaches it: a depot, an airfield drawing from its port.
        private string SupplyText(BaseDefinition b)
        {
            if (_sim.State.IsDepot(b))
                return "Depot: makes fuel and weapons, and supplies the bases over its sea lanes.";
            if (Drawing(b))
                return $"Draws from {_sim.State.Base(b.port).name}'s stocks (its lane and limits are its port's).";
            return "No supply lane reaches it.";
        }

        // A slider moved a step (LogisticsReadout.LimitStep), the other kept (LaneFlow.SetLimits: ours only, as its holder).
        private ICommand LimitCommand(bool weapons, int steps) => Command("Supply limit", () =>
        {
            BaseDefinition b = _sim.State.Base(Base.BaseId);
            if (b == null)
                return;
            if (_sim.GuestView)
            {
                Message = _sim.Decide(new Core.Multiplayer.Decision { Kind = "supply-limit", Place = b.id, On = weapons, Count = steps }) ?? "";
                return;
            }
            SupplyLimits now = _sim.Flow.LimitsOf(b.id);
            double w = weapons ? LogisticsReadout.Step(now.Weapons, steps) : now.Weapons, f = weapons ? now.Fuel : LogisticsReadout.Step(now.Fuel, steps);
            // ((Rework F2b) Set by the player: his, kept on Automatic until handed back (Core/Sim/BaseOrders).)
            // ((Rework M1a) In Career, only a base of the player's command.)
            Message = (_sim.State.OwnerOf(b.id) != _sideId ? "Not our base." : Career.OutsideBaseText(_sim.State, b.id) ?? BaseOrders.PlayerSetsLimits(_sim.State, _sim.Flow, b.id, w, f)) ?? "";
            Changed();
        });

        // "Supplied from Pearl Harbor (your choice)", or its usual or nearest depot.
        private string SourceText(BaseDefinition b)
        {
            BaseDefinition source = _sim.Supply.SourceOf(b);
            if (source == null)
                return "No depot to supply it.";
            bool chosen = _sim.State.SupplySources.TryGetValue(b.id, out string id) && id == source.id;
            string far = $" · {GeoPoint.DistanceNm(_sim.State.Position(source), _sim.State.Position(b)):N0} nm";
            // ((Rework F3b-2) Under the depot chain, what it truly draws from: a port its fleet base, a fleet base its fleet's depot.)
            if (SupplyChain.TrySource(_sim.State, b, false, out _))
            {
                FleetDefinition fleet = SupplyChain.FleetOf(_sim.State, _sideId, b);
                if (!SupplyChain.IsHub(_sim.State, b))
                    return $"{source.name}, the {fleet?.name}'s base{far}";
                return $"{source.name} ({(chosen ? "your choice" : source.id == fleet?.depot ? $"the {fleet.name}'s depot" : "the nearest depot still ours")}){far}";
            }
            return $"{source.name} ({(chosen ? "your choice" : b.supplyFrom == source.id ? "its usual depot" : "the nearest depot")}){far}";
        }

        // (The supply row) Whether its Change would offer anything: a base that chooses its depot
        // (SupplyChain.ChoosesDepot: a fleet base, or a base outside the chain) with a depot of ours other than the one it draws from now, or a
        // choice already made (the way back to its usual or its fleet's depot). A port under a fleet base, or a fleet base whose side has one
        // depot, has none. (Read only where the row's texts are made: FillBaseTexts.) In Career a base outside the player's command keeps
        // its button where a choice exists; the click is refused with its line, as before (Career.OutsideBaseText).
        private bool CanChooseSource(BaseDefinition b)
        {
            if (!SupplyChain.ChoosesDepot(_sim.State, b))
                return false;
            if (_sim.State.SupplySources.ContainsKey(b.id))
                return true;
            BaseDefinition now = _sim.Supply.SourceOf(b);
            return _sim.Supply.DepotsOf(_sideId).Any(d => d != now);
        }

        // The depots of ours to supply a base from (its lane runs from there from then on: the network drawn again), and back to its usual one.
        // ((Rework F3b-2) None for a port or airfield under the chain: it draws from its fleet base, always; a fleet base's are depots.)
        private List<ConvoyChoice> SourceChoices(BaseDefinition b)
        {
            if (!SupplyChain.ChoosesDepot(_sim.State, b))
                return new List<ConvoyChoice>();
            GeoPoint at = _sim.State.Position(b);
            var order = new Core.Multiplayer.Decision { Kind = "supply-source", Place = b.id };
            string reviewed = _sim.State.Command?.HumanOnly == true ? Core.Multiplayer.DecisionGuard.Expected(_sim, order) : null;
            void SelectDepot(BaseDefinition depot)
            {
                _openSource = null;
                if (reviewed != null && (Base.BaseId != b.id || !SupplyChain.ChoosesDepot(_sim.State, b) ||
                    reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim, order)))
                {
                    Say(Core.Multiplayer.DecisionGuard.Conflict);
                    return;
                }
                var choice = new Core.Multiplayer.Decision { Kind = "supply-source", Place = b.id, Text = depot?.id };
                string refusal = _sim.GuestView ? RequestChange(choice) : Career.OutsideBaseText(_sim.State, b.id) ?? _sim.Supply.SetSource(b, depot);
                Say(refusal, $"{b.name} is supplied from {depot?.name ?? "its usual depot"}.{FirstDeliveryNote(b)}");
            }
            var choices = _sim.Supply.DepotsOf(_sideId).OrderBy(d => GeoPoint.DistanceNm(_sim.State.Position(d), at)).Select(d => new ConvoyChoice
            {
                Name = d.name,
                Note = $"{GeoPoint.DistanceNm(_sim.State.Position(d), at):N0} nm",
                // ((F17) The 48 h to its first delivery from there said at once: the message is made after SetSource.)
                // ((Rework M1a) In Career, only a base of the player's command.)
                Command = Command("Supply source", () => SelectDepot(d)),
            }).ToList();
            if (_sim.State.SupplySources.ContainsKey(b.id))
                choices.Add(new ConvoyChoice
                {
                    Name = SupplyChain.IsHub(_sim.State, b) ? "Its fleet's depot" : "Its usual depot",
                    // (0.25, audit F70: a captured base's "supplyFrom" is its old holder's depot, Yokosuka for red's Tsoying) The depot
                    // it would come from, as Supply.DefaultSourceOf picks it: its "supplyFrom" only while that serves its holder.
                    Note = Supply.DefaultSourceOf(_sim.State, b)?.name ?? "none left",
                    Command = Command("Supply source", () => SelectDepot(null)),
                });
            return choices;
        }

        // " First delivery from Norfolk in about 48 h (its depot was changed)." after a change of depot, else "".
        private string FirstDeliveryNote(BaseDefinition b) => LogisticsReadout.FirstDelivery(_sim, b) is string first ? " " + first : "";

        private string _priorityBase;
        private SupplyPriority _priorityShown;
        private List<SwitchChoice> PrioritiesFor(string id, SupplyPriority shown) => new List<SwitchChoice>
        {
            new SwitchChoice("Low", PriorityCommand(SupplyPriority.Low, id, shown)),
            new SwitchChoice("Medium", PriorityCommand(SupplyPriority.Medium, id, shown)),
            new SwitchChoice("High", PriorityCommand(SupplyPriority.High, id, shown)),
        };

        private ICommand PriorityCommand(SupplyPriority priority, string reviewedBase, SupplyPriority shown) => Command("Supply priority", () =>
        {
            string baseId = Base.BaseId;
            if (baseId == null)
                return;
            if (_sim.State.Command?.HumanOnly == true &&
                (baseId != reviewedBase || !_sim.State.IsPlayerSide(_sim.State.OwnerOf(baseId)) || _sim.State.PriorityOf(baseId) != shown))
            {
                Say(Core.Multiplayer.DecisionGuard.Conflict);
                return;
            }
            // ((Rework N2) The lanes' shares weigh it: worked out again, the game paused or not.) ((Rework F2b) His, kept on Automatic.)
            // ((Rework M1a) In Career, only a base of the player's command.)
            if (_sim.GuestView)
                Message = _sim.Decide(new Core.Multiplayer.Decision { Kind = "supply-priority", Place = baseId, Count = (int)priority },
                    error => { if (error != null && Base.BaseId == baseId) Say(error); }) ?? "";
            else if (Career.OutsideBaseText(_sim.State, baseId) is string outside)
                Message = outside;
            else
                BaseOrders.PlayerSetsPriority(_sim.State, _sim.Flow, baseId, priority);
            Changed();
        });

        // (The bases in the order the lanes supply them: SupplyOrder.Fixed, for the tests that read it.)
        internal IReadOnlyList<BaseDefinition> ShownBases => _shownBases;

        // ===================================================================================================================================
        // Depots
        // ===================================================================================================================================

        public ObservableCollection<DepotRow> Depots { get; } = new ObservableCollection<DepotRow>();
        public DepotDetail Depot { get; } = new DepotDetail();
        private string _pool = "", _poolFigure = "", _poolStrain = "", _buyText = "", _buyTip = "";
        private Brush _poolStrainBrush;
        private bool _canBuy;
        public string Pool { get => _pool; private set => Set(ref _pool, value); }
        public string PoolFigure { get => _poolFigure; private set => Set(ref _poolFigure, value); }
        public string PoolStrain { get => _poolStrain; private set => Set(ref _poolStrain, value); }
        public Brush PoolStrainBrush { get => _poolStrainBrush; private set => Set(ref _poolStrainBrush, value); }
        public string BuyText { get => _buyText; private set => Set(ref _buyText, value); }
        public string BuyTip { get => _buyTip; private set => Set(ref _buyTip, value); }
        public bool CanBuy { get => _canBuy; private set => Set(ref _canBuy, value); }
        public ICommand BuyCommand { get; private set; }
        private string _selectedDepot;
        private long _depotsSignature = long.MinValue;

        private void RefreshDepots()
        {
            CampaignState state = _sim.State;
            long signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(_owners, _flow), _strikes), state.PointsOf(_sideId)), state.Now.Date.Ticks);
            signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, Hash(_selectedDepot)), Hash(Career.SideWideRefused(state))), _qualities);
            if (signature == _depotsSignature)
                return;
            _depotsSignature = signature;
            Builds++;
            // The merchant fleet: its tonnage, share of the need and regrowth, the side's strain, Buy tonnage (greyed with why).
            PoolFigure = Lanes.AboutTonnes(_sim.Flow.TonnageOf(_sideId));
            Pool = LogisticsReadout.PoolLine(_sim, _sideId);
            PoolStrain = $"Strain {LogisticsReadout.StrainText(_sideStrain)}";
            PoolStrainBrush = Supplies.StrainBrush(LaneFlow.StrainLevelOf(_sideStrain));
            string refused = _sim.Flow.BuyRefusal(_sideId);
            double need = _sim.Flow.NeedOf(_sideId);
            CanBuy = refused == null;
            BuyText = $"Buy tonnage +{LaneFlow.BuyShare * 100:0} % · {LaneFlow.BuyCost} pts";
            BuyTip = refused ?? $"Charter {Lanes.AboutTonnes(LaneFlow.BuyShare * need)} of merchant shipping for {LaneFlow.BuyCost} points, at once, for good (any number of times). "
                + $"You have {state.PointsOf(_sideId):N0} points.";
            // Each depot, its lanes from the flow.
            SideFlow flow = _sim.Flow.FlowOf(_sideId);
            var depots = new List<BaseDefinition>();
            foreach (BaseDefinition b in state.Definition.bases)
                if (state.IsDepot(b) && state.OwnerOf(b.id) == _sideId)
                    depots.Add(b);
            RowSync.Sync(Depots, depots, r => r.BaseId, d => d.id, d =>
            {
                string id = d.id;
                var row = new DepotRow { BaseId = id, Name = d.name, SelectCommand = Command("Select depot", () => { _selectedDepot = id; _depotsSignature = long.MinValue; RefreshDepots(); }) };
                FillDepot(row, d, flow);
                return row;
            }, (row, d) => FillDepot(row, d, flow));
            if (_selectedDepot == null || !depots.Exists(d => d.id == _selectedDepot))
                _selectedDepot = depots.Count > 0 ? depots[0].id : null;
            foreach (DepotRow row in Depots)
                row.Selected = row.BaseId == _selectedDepot;
            BaseDefinition selected = _selectedDepot != null ? state.Base(_selectedDepot) : null;
            Depot.Shown = selected != null;
            if (selected == null)
                return;
            List<LaneFlowRow> lanes = flow.Rows.Where(r => r.From.id == selected.id).OrderBy(r => r.Quality).ThenBy(r => r.To.name).ToList();
            Depot.BaseId = selected.id;
            Depot.Name = selected.name;
            Depot.Output = $"Makes {Lanes.AboutTonnes(_sim.Flow.OutputOf(selected))} a day";
            (Depot.Damage, Depot.DamageBrush) = DamageOf(selected);
            Depot.Feeds = lanes.Count == 0 ? "Feeds no lane" : $"Feeds {lanes.Count} lane{(lanes.Count == 1 ? "" : "s")}, asked {Lanes.AboutTonnes(lanes.Sum(r => r.AskT))} a day";
            Depot.Lanes = lanes.Select(r => new DepotLaneLine
            {
                To = r.To.name + (r.Lane.TopUp ? " (across the ocean)" : ""),
                Quality = $"{r.Quality:0}",
                QualityBrush = Supplies.ConditionBrush(Lanes.ConditionOf(r.Quality)),
                Strain = r.AskT < 1 ? "—" : LogisticsReadout.StrainText(r.Strain),
                StrainBrush = r.AskT < 1 ? Supplies.StrainBrush(StrainLevel.Green) : Supplies.StrainBrush(LaneFlow.StrainLevelOf(r.Strain)),
            }).ToList();
        }

        private void FillDepot(DepotRow row, BaseDefinition depot, SideFlow flow)
        {
            int lanes = 0;
            foreach (LaneFlowRow r in flow.Rows)
                if (r.From.id == depot.id)
                    lanes++;
            row.Output = $"{Lanes.AboutTonnes(_sim.Flow.OutputOf(depot))} a day";
            (row.Damage, row.DamageBrush) = DamageOf(depot);
            row.Feeds = $"{lanes} lane{(lanes == 1 ? "" : "s")}";
        }

        // "Undamaged", or "Struck: −50 % (2 strikes), repaired 5 Jun 02:00Z" in red.
        private (string, Brush) DamageOf(BaseDefinition depot)
        {
            CampaignState state = _sim.State;
            double cut = DepotStrikes.CutOf(state, depot.id);
            int strikes = DepotStrikes.StrikesOn(state, depot.id);
            if (cut > 0 && DepotStrikes.RepairedAt(state, depot.id) is DateTime until)
                return ($"Struck: −{cut * 100:0} % ({strikes} strike{(strikes == 1 ? "" : "s")}), repaired {TimeText.At(until, state.Now)}", Supplies.StrainBrush(StrainLevel.Red));
            return ("Undamaged", Supplies.StrainBrush(StrainLevel.Green));
        }

        // ===================================================================================================================================
        // Airlifts
        // ===================================================================================================================================

        public ObservableCollection<AirliftFleetRow> Airlifts { get; } = new ObservableCollection<AirliftFleetRow>();
        public ObservableCollection<AirliftDestinationRow> AirliftDestinations { get; } = new ObservableCollection<AirliftDestinationRow>();
        private string _airliftsEmpty = "", _destinationsEmpty = "";
        public string AirliftsEmpty
        {
            get => _airliftsEmpty;
            private set
            {
                if (Set(ref _airliftsEmpty, value ?? ""))
                    OnChanged(nameof(AirliftsEmptyVisibility));
            }
        }
        public Visibility AirliftsEmptyVisibility => _airliftsEmpty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string DestinationsEmpty
        {
            get => _destinationsEmpty;
            private set
            {
                if (Set(ref _destinationsEmpty, value ?? ""))
                    OnChanged(nameof(DestinationsEmptyVisibility));
            }
        }
        public Visibility DestinationsEmptyVisibility => _destinationsEmpty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        private long _airliftKpi = long.MinValue, _airliftsSignature = long.MinValue;
        private readonly List<string> _airliftTo = new List<string>();
        private readonly HashSet<int> _airliftSquadrons = new HashSet<int>();

        // The header's AIRLIFT and the tab's count: the airlifts in the air and loading, where they fly; with none, the transports ready.
        private void RefreshAirliftKpi()
        {
            CampaignState state = _sim.State;
            long signature = 17;
            int flights = 0, ready = 0, transports = 0;
            _airliftSquadrons.Clear();
            foreach (Squadron squadron in state.Squadrons)
                if (squadron.AirliftOf != null && squadron.SideId == _sideId)
                {
                    _airliftSquadrons.Add(squadron.Id);
                    foreach (Airframe airframe in squadron.Airframes)
                    {
                        transports++;
                        if (airframe.Status == AirframeStatus.Ready)
                            ready++;
                    }
                }
            foreach (Flight flight in state.Flights)
                if (flight.SideId == _sideId && flight.Airlift != null)
                {
                    flights++;
                    signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, flight.Id), Hash(flight.Airlift.ToBaseId)), flight.Returning ? 1 : 0);
                }
            foreach (PendingFlight pending in state.PendingFlights)
                if (pending.Airlift != null && _airliftSquadrons.Contains(pending.SquadronId))
                {
                    flights++;
                    signature = FleetList.Mix(FleetList.Mix(signature, pending.Id), Hash(pending.Airlift.ToBaseId));
                }
            signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, flights), ready), transports);
            if (signature == _airliftKpi)
                return;
            _airliftKpi = signature;
            Builds++;
            _airliftTo.Clear();
            foreach (Flight flight in state.Flights)
                if (flight.SideId == _sideId && flight.Airlift != null && !flight.Returning && state.Base(flight.Airlift.ToBaseId) is BaseDefinition to && !_airliftTo.Contains(to.name))
                    _airliftTo.Add(to.name);
            foreach (PendingFlight pending in state.PendingFlights)
                if (pending.Airlift != null && _airliftSquadrons.Contains(pending.SquadronId) && state.Base(pending.Airlift.ToBaseId) is BaseDefinition to && !_airliftTo.Contains(to.name))
                    _airliftTo.Add(to.name);
            Kpi(3, "Airlift", flights == 0 ? "none" : $"{flights} flight{(flights == 1 ? "" : "s")}",
                           flights > 0 && _airliftTo.Count > 0 ? "to " + string.Join(", ", _airliftTo) : $"{ready} of {transports} transport{(transports == 1 ? "" : "s")} ready",
                           false, AirliftRule);
            AirliftsTab.Count = flights == 0 ? "" : $"{flights} flight{(flights == 1 ? "" : "s")}";
        }

        // Our depots that keep (or could keep: an airfield of ours, a flight bought again) an airlift fleet.
        private List<BaseDefinition> AirliftDepots() =>
            _sim.Supply.DepotsOf(_sideId)
                .Where(d => _sim.Airlift.FleetOf(d) != null || _sim.Airlift.FieldOfDepot(d) is BaseDefinition f && _sim.State.OwnerOf(f.id) == _sideId)
                .ToList();

        // The fleets and the destinations: made again when the fleets' transports or their state change, a flight is bought or flies, the
        // points, the bases' stocks (what they lack), the bases we hold, or the campaign hour (the dangers on the way).
        private void RefreshAirlifts()
        {
            CampaignState state = _sim.State;
            long signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(_airliftKpi, _stocks), _owners), state.PointsOf(_sideId)), state.Now.Ticks / TimeSpan.TicksPerHour);
            foreach (Squadron squadron in state.Squadrons)
                if (squadron.AirliftOf != null && squadron.SideId == _sideId)
                {
                    signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, squadron.Id), Hash(squadron.BaseId)), Hash(squadron.AirliftOf));
                    foreach (Airframe airframe in squadron.Airframes)
                        signature = FleetList.Mix(FleetList.Mix(signature, airframe.Id), (int)airframe.Status);
                }
            foreach (KeyValuePair<string, DateTime> due in state.AirliftsDue)
                signature = FleetList.Mix(FleetList.Mix(signature, due.Key.GetHashCode()), due.Value.Ticks / TimeSpan.TicksPerHour);
            foreach (KeyValuePair<string, int> bought in state.AirliftsBought)
                signature = FleetList.Mix(FleetList.Mix(signature, bought.Key.GetHashCode()), bought.Value);
            signature = FleetList.Mix(signature, Hash(Career.SideWideRefused(state)));
            if (signature == _airliftsSignature)
                return;
            _airliftsSignature = signature;
            Builds++;
            List<BaseDefinition> depots = AirliftDepots();
            RowSync.Sync(Airlifts, depots, r => r.DepotId, d => d.id, AirliftRow, FillAirlift);
            AirliftsEmpty = depots.Count == 0 ? "No depot of ours keeps transports." : "";
            var destinations = _sim.Airlift.Destinations(_sideId).OrderBy(d => d.From == null).ThenBy(d => d.Base.name).ToList();
            RowSync.Sync(AirliftDestinations, destinations, r => r.BaseId, d => d.Base.id, d =>
            {
                BaseDefinition to = d.Base;
                var row = new AirliftDestinationRow
                {
                    BaseId = to.id,
                    SendCommand = Command("Send airlift", () => Send(to)),
                    OpenCommand = Command("Open base", () => _open(to)),
                };
                FillDestination(row, d);
                return row;
            }, FillDestination);
            DestinationsEmpty = destinations.Count == 0 ? "No base of ours lacks anything an airlift can bring." : "";
        }

        private AirliftFleetRow AirliftRow(BaseDefinition depot)
        {
            var row = new AirliftFleetRow
            {
                DepotId = depot.id,
                Name = depot.name,
                Placeholder = "AIR",
                // ((Rework M1a) In Career, a fleet's or the theatre's post only.) ((Tutorial lessons 11 to 14) Shut while the lessons run.)
                BuyFlightCommand = Command("Buy an airlift flight", () => Say(_sim.GuestView ? RequestChange(new Core.Multiplayer.Decision { Kind = "transport", Place = depot.id }) : Lessons.Refused(_sim.State, Tutorial.LessonGates.Airlift) ?? Career.SideWideRefused(_sim.State) ?? _sim.Airlift.BuyAt(_sideId, depot), $"A flight of {Airlift.FlightSize} transports more at {depot.name}.")),
            };
            FillAirlift(row, depot);
            return row;
        }

        // A depot's airlift: its transports (ready, loading, in the air, in maintenance; those lost aren't replaced), the airfield it is kept
        // at, its picture (its first transport's type: looked up only when that changes), a flight more bought.
        private void FillAirlift(AirliftFleetRow row, BaseDefinition depot)
        {
            CampaignState state = _sim.State;
            Squadron fleet = _sim.Airlift.FleetOf(depot);
            BaseDefinition field = fleet != null ? state.Base(fleet.BaseId) : _sim.Airlift.FieldOfDepot(depot);
            string ini = fleet != null && fleet.Airframes.Count > 0 ? fleet.Airframes[0].UnitIni : null;
            if (ini != row.UnitIni)
            {
                row.UnitIni = ini;
                row.Profile = ini != null ? _pictures.Profile(ini) : null;
                row.Flag = fleet != null ? _pictures.Flag(fleet.Nation) : null;
                // ((Rework Q1.4) Told to the view by FleetPictureRow's own setters.)
                row.ReferenceCommand = ini == null || !_pictures.HasReference(ini) ? null : Command("Unit reference", () => _pictures.OpenReference(ini));
            }
            row.Field = field != null ? $"kept at {field.name}" : "no airfield to keep transports at";
            int have = fleet?.Airframes.Count ?? 0;
            if (have == 0)
            {
                row.Transports = "No transports left";
                row.Status = "buy a flight";
            }
            else
            {
                var types = new List<string>();
                var counts = new List<int>();
                int ready = 0, loading = 0, airborne = 0, maintenance = 0;
                foreach (Airframe airframe in fleet.Airframes)
                {
                    int at = types.IndexOf(airframe.UnitIni);
                    if (at < 0)
                    {
                        types.Add(airframe.UnitIni);
                        counts.Add(1);
                    }
                    else
                        counts[at]++;
                    switch (airframe.Status)
                    {
                        case AirframeStatus.Ready: ready++; break;
                        case AirframeStatus.Arming:
                        case AirframeStatus.Armed: loading++; break;
                        case AirframeStatus.Airborne: airborne++; break;
                        case AirframeStatus.Maintenance: maintenance++; break;
                    }
                }
                var parts = new List<string>(types.Count);
                for (int i = 0; i < types.Count; i++)
                    parts.Add($"{counts[i]} × {_sim.Catalog.Aircraft(types[i])?.DisplayName ?? types[i]}");
                row.Transports = string.Join(", ", parts);
                var status = new List<string> { $"{ready} ready" };
                if (loading > 0)
                    status.Add($"{loading} loading");
                if (airborne > 0)
                    status.Add($"{airborne} in the air");
                if (maintenance > 0)
                    status.Add($"{maintenance} in maintenance");
                row.Status = string.Join(" · ", status);
            }
            int points = state.PointsOf(_sideId);
            row.BuyText = $"Buy a flight · {Airlift.NewAirliftCost} pts";
            string refused = Career.SideWideRefused(state);
            row.CanBuy = refused == null && points >= Airlift.NewAirliftCost;
            row.BuyFlightTip = refused ?? (points >= Airlift.NewAirliftCost
                ? $"A flight of {Airlift.FlightSize} transports more at this depot, for good, ready at once (transports lost are not replaced)"
                : $"Not enough points: {Airlift.NewAirliftCost} needed (you have {points:N0})");
        }

        private void FillDestination(AirliftDestinationRow row, (BaseDefinition Base, BaseDefinition Field, Squadron From, string Lack, string Danger, List<BaseDefinition> Stops) d)
        {
            CampaignState state = _sim.State;
            BaseDefinition to = d.Base;
            BaseDefinition home = d.From != null ? state.Base(d.From.BaseId) : null;
            // ((Airlifts supply the port attached to the airbase as well) An airfield listed by
            // itself whose port it supplies too: "NAS Sigonella (and Valletta)".)
            BaseDefinition port = d.Field != null && d.Field.id == to.id ? _sim.Airlift.PortOf(to, d.Field) : null;
            row.Name = to.name + (d.Field != null && d.Field.id != to.id ? $" (by {d.Field.name})" : port != null ? $" (and {port.name})" : "");
            row.Lack = string.IsNullOrEmpty(d.Lack) ? "" : $"lacks {d.Lack}";
            // ((Airlifts hop between bases as rebasing does) By stops: the way's miles and "via Bermuda, Lajes Field", as
            // AIR OPS' REBASE list shows a way (Rebases.Choices, its short names).)
            double nm = 0;
            if (home != null)
            {
                GeoPoint at = state.Position(home);
                foreach (BaseDefinition next in (d.Stops ?? new List<BaseDefinition>()).Append(d.Field ?? to))
                {
                    nm += GeoPoint.DistanceNm(at, state.Position(next));
                    at = state.Position(next);
                }
            }
            string via = d.Stops != null && d.Stops.Count > 0 ? " · via " + string.Join(", ", d.Stops.Select(s => Rebases.Short(s.name))) : "";
            row.From = home == null ? "out of reach of our airlifts"
                : $"{d.From.Name}, from {home.name} · {nm:N0} nm{via}";
            row.Danger = d.Danger != null ? $"danger: the way passes {d.Danger}" : null;
            row.CanSend = home != null;
            row.SendTip = home != null ? "Free: the nearest ready transports in reach fly in what it lacks (munitions, aviation fuel), unescorted, and fly home"
                // (Nor by stops, Airlift.WayTo.)
                : "No ready transports of ours can reach it (and fly home, or refuel there), even by stops at fields of ours with jet fuel for them: buy a flight at a depot nearer to it, or wait for those in the air or in maintenance";
        }

        // An airlift sent to `to`: the refusal, or that it is loading (and the danger on the way).
        private void Send(BaseDefinition to)
        {
            // ((Rework M1a) In Career, only to a base of the player's command.)
            string warning = null;
            // ((Tutorial lessons 11 to 14) Shut while the lessons run: Tutorial.LessonGates.Airlift.)
            string refused = _sim.GuestView ? RequestChange(new Core.Multiplayer.Decision { Kind = "airlift", Place = to.id }) : Lessons.Refused(_sim.State, Tutorial.LessonGates.Airlift) ?? Career.OutsideBaseText(_sim.State, to.id) ?? _sim.Airlift.Request(_sideId, to, out warning);
            Say(refused, $"An airlift is loading for {to.name}." + (warning != null ? $" {warning}" : ""));
        }

        // ===================================================================================================================================
        // Fleet needs
        // ===================================================================================================================================

        public ObservableCollection<NeedShipRow> NeedShips { get; } = new ObservableCollection<NeedShipRow>();
        public FigureBox FuelNeeded { get; } = new FigureBox { Key = "SHIP FUEL" };
        public FigureBox RoundsNeeded { get; } = new FigureBox { Key = "ROUNDS" };
        private List<StockLine> _missing = new List<StockLine>();
        public List<StockLine> Missing { get => _missing; private set => Set(ref _missing, value); }
        public const int MostNeedRows = 40;
        private string _needsMore = "";
        public string NeedsMore
        {
            get => _needsMore;
            private set
            {
                if (Set(ref _needsMore, value ?? ""))
                    OnChanged(nameof(NeedsMoreVisibility));
            }
        }
        public Visibility NeedsMoreVisibility => _needsMore.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        private string _needsEmpty = "";
        public string NeedsEmpty
        {
            get => _needsEmpty;
            private set
            {
                if (Set(ref _needsEmpty, value ?? ""))
                    OnChanged(nameof(NeedsEmptyVisibility));
            }
        }
        public Visibility NeedsEmptyVisibility => _needsEmpty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        private long _needsKey = long.MinValue, _needsSignature = long.MinValue;
        private int _shortShips = -1;
        private readonly List<Hull> _needing = new List<Hull>();
        private readonly Dictionary<int, TaskForce> _groupOf = new Dictionary<int, TaskForce>();
        private readonly Dictionary<int, int> _fuelOf = new Dictionary<int, int>(), _ammoPercentOf = new Dictionary<int, int>();

        // Each tick (the tab's count): every ship of ours, her fuel and ammunition as shown (the ammunition worked out again only when her
        // magazine changed), the groups' places. Those short counted on the tab.
        private void RefreshNeedsCount()
        {
            CampaignState state = _sim.State;
            long signature = 17;
            int shortShips = 0;
            double fuelNeeded = 0;
            foreach (TaskForce group in state.TaskForces)
            {
                if (group.SideId != _sideId || group.Convoy != null)
                    continue;
                signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, group.Id), group.AtSea ? 1 : 2), Hash(group.PortId)), Hash(group.Name));
                foreach (Hull ship in group.Ships)
                {
                    ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                    int fuel = spec.Nuclear ? 100 : FleetList.Percent(ship.Fuel), ammo = spec.Unarmed ? 100 : FleetList.Percent(AmmoOf(ship));
                    signature = FleetList.Mix(FleetList.Mix(FleetList.Mix(signature, ship.Id), fuel), ammo);
                    // (Her magazine's counts: the rounds the fleet lacks; her fuel in tonnes: the fleet's total as shown.)
                    foreach (KeyValuePair<string, int> load in ship.Ammo)
                        signature = FleetList.Mix(signature, load.Value);
                    if (!spec.Nuclear)
                        fuelNeeded += (1 - ship.Fuel) * spec.FuelT;
                    if (FleetList.IsShort(fuel, spec.Nuclear, ammo, spec.Unarmed))
                        shortShips++;
                }
            }
            _needsKey = FleetList.Mix(signature, Tonnes(fuelNeeded));
            if (shortShips != _shortShips)
            {
                _shortShips = shortShips;
                NeedsTab.Count = shortShips == 0 ? "" : $"{shortShips} short";
            }
        }

        // A ship's ammunition level (Logistics.AmmoLevel, a LINQ walk of her full load), worked out again only when what she has aboard changed.
        private readonly Dictionary<int, (long Signature, double Level)> _ammo = new Dictionary<int, (long, double)>();

        private double AmmoOf(Hull ship)
        {
            long signature = 17;
            foreach (KeyValuePair<string, int> load in ship.Ammo)
                signature = FleetList.Mix(signature, load.Value);
            if (_ammo.TryGetValue(ship.Id, out var known) && known.Signature == signature)
                return known.Level;
            double level = _sim.Logistics.AmmoLevel(ship);
            _ammo[ship.Id] = (signature, level);
            return level;
        }

        // The rows (the ships that need anything, the worst first) and the fleet's totals: made again only when a ship's figures as shown, the
        // groups or their places change.
        private void RefreshNeeds()
        {
            if (_needsKey == _needsSignature)
                return;
            _needsSignature = _needsKey;
            Builds++;
            CampaignState state = _sim.State;
            _needing.Clear();
            _groupOf.Clear();
            _fuelOf.Clear();
            _ammoPercentOf.Clear();
            double fuelNeeded = 0;
            var missing = new Dictionary<string, int>();
            foreach (TaskForce group in state.TaskForces)
            {
                if (group.SideId != _sideId || group.Convoy != null)
                    continue;
                foreach (Hull ship in group.Ships)
                {
                    ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
                    int fuel = spec.Nuclear ? 100 : FleetList.Percent(ship.Fuel), ammo = spec.Unarmed ? 100 : FleetList.Percent(AmmoOf(ship));
                    if (!spec.Nuclear)
                        fuelNeeded += (1 - ship.Fuel) * spec.FuelT;
                    foreach (var entry in Logistics.FullLoad(spec, ship))
                    {
                        int lacking = entry.Value - Logistics.Aboard(ship, entry.Key);
                        if (lacking > 0)
                            missing[entry.Key] = (missing.TryGetValue(entry.Key, out int n) ? n : 0) + lacking;
                    }
                    // ((Q1.3) Only the ships short of fuel or ammunition (FleetList.IsShort: the title's and the tab count's).)
                    if (!FleetList.IsShort(fuel, spec.Nuclear, ammo, spec.Unarmed))
                        continue;
                    _needing.Add(ship);
                    _groupOf[ship.Id] = group;
                    _fuelOf[ship.Id] = fuel;
                    _ammoPercentOf[ship.Id] = ammo;
                }
            }
            _needing.Sort((a, b) =>
            {
                int worstA = Math.Min(_fuelOf[a.Id], _ammoPercentOf[a.Id]), worstB = Math.Min(_fuelOf[b.Id], _ammoPercentOf[b.Id]);
                return worstA != worstB ? worstA.CompareTo(worstB) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is int byName && byName != 0 ? byName : a.Id.CompareTo(b.Id);
            });
            // (The worst MostNeedRows built; the rest one line.)
            int more = Math.Max(0, _needing.Count - MostNeedRows);
            if (more > 0)
                _needing.RemoveRange(MostNeedRows, more);
            RowSync.Sync(NeedShips, _needing, r => r.Ship.Id, s => s.Id, NeedRow, (row, ship) => FillNeed(row, ship));
            NeedsMore = more == 0 ? "" : $"{more} more ship{(more == 1 ? "" : "s")} short";
            NeedsEmpty = _needing.Count == 0 ? $"No ship of ours is under {FleetList.ShortPercent} % of fuel or ammunition." : "";
            FuelNeeded.Value = fuelNeeded < 1 ? "none" : Lanes.AboutTonnes(fuelNeeded);
            FuelNeeded.Sub = fuelNeeded < 1 ? "every ship's bunkers are full" : "to fill the bunkers";
            int rounds = 0;
            foreach (int n in missing.Values)
                rounds += n;
            RoundsNeeded.Value = rounds == 0 ? "none" : $"{rounds:N0}";
            RoundsNeeded.Sub = rounds == 0 ? "every ship is fully armed" : "to rearm the fleet";
            var lines = new List<StockLine>();
            foreach (StockRow row in Supplies.Rows(missing, _sim.Catalog))
                lines.Add(new StockLine { Name = row.Name, Count = row.Count, Short = true });
            Missing = lines;
        }

        private NeedShipRow NeedRow(Hull ship)
        {
            var (abbreviation, _, className) = _pictures.TypeOf(ship.UnitIni);
            ShipSpec spec = _sim.Catalog.Ship(ship.UnitIni);
            var row = new NeedShipRow
            {
                Ship = ship,
                Name = ship.Name,
                Type = string.IsNullOrEmpty(abbreviation) ? className : $"{abbreviation} · {className}",
                Profile = _pictures.Profile(ship.UnitIni),
                Placeholder = string.IsNullOrEmpty(abbreviation) ? spec.TypeAbbr : abbreviation,
                Flag = _pictures.Flag(ship.Nation),
                Nuclear = spec.Nuclear,
                Unarmed = spec.Unarmed,
            };
            string ini = ship.UnitIni;
            row.ReferenceCommand = string.IsNullOrEmpty(ini) || !_pictures.HasReference(ini) ? null : Command("Unit reference", () => _pictures.OpenReference(ini));
            FillNeed(row, ship);
            return row;
        }

        private void FillNeed(NeedShipRow row, Hull ship)
        {
            row.Ship = ship;
            TaskForce group = _groupOf.TryGetValue(ship.Id, out TaskForce g) ? g : null;
            row.Group = group;
            string port = group != null && !group.AtSea && group.PortId != null ? _sim.State.Base(group.PortId)?.name : null;
            row.Where = group == null ? "" : $"{group.Name} · {(group.AtSea ? "at sea" : port != null ? $"in port, {port}" : "in port")}";
            row.Fuel.Fill(ship.Fuel, row.Nuclear ? "nuclear" : null);
            if (row.Unarmed)
                row.Ammo.Fill(0, "unarmed");
            else
                row.Ammo.Fill(AmmoOf(ship));
        }

        // ===================================================================================================================================
        // Orders
        // ===================================================================================================================================

        // A refusal, or `done`, as the panel's message.
        private string RequestChange(Core.Multiplayer.Decision decision)
        {
            return _sim.Decide(decision, failed => Say(failed, "Order accepted.")) ?? "Waiting for host.";
        }

        private void Say(string refused, string done = null)
        {
            Message = refused ?? done ?? "";
            Changed();
        }

        // After an order of ours: every part read again at once (the flow too).
        private void Changed()
        {
            _forced = true;
            _flow = long.MinValue;
            _lanesSignature = _basesSignature = _depotsSignature = _airliftsSignature = _airliftKpi = _contextSignature = _needsSignature = long.MinValue;
            _chartSignature = long.MinValue;
            Base.Signature = long.MinValue;
            Refresh();
        }
    }
}
