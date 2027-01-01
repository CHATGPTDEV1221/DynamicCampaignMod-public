using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N2) What flows over the supply lanes (LaneNetwork,
    // Lanes), both sides by the same rules, classic rules too: pull by need, capped by the lane.
    // - Lacks. Each lane's destination (a base: Supply.Destinations) lacks what it should hold, with its airfields (Supply.Holdings, what is
    //   on its way by convoy or airlift counted), against its two limits: WEAPONS and FUEL, each 0-100 % of its own full stock (its target;
    //   LimitsOf, its holder's, 100 % by default). A topsUp lane's (a depot topped up across the ocean: Norfolk to Faslane and Naples)
    //   lack = the receiving depot's own (up to its target) and what its own lanes lack that its spare can't give them, shared between the
    //   topsUp lanes into it by what each topping depot can spare (rework N3): Europe's unmet needs passed on across the Atlantic.
    // - What a depot can give is its spare (what it holds beyond its own target), shared between its lanes item by item in proportion to
    //   lack x priority weight (3/2/1: High/Medium/Low), none past a lane's lack (Fill): a lane's `Avail`. (The depots that top up others
    //   share theirs after the depots they top up have shared theirs.)
    // - The ask, a day = the lack spread over AskDays (3) days, as far as the depot can give it: min(lack / 3, avail), item by item.
    // - Tonnage. A lane's round trip = 2 x its length at the convoys' map speed (Supply.ConvoyKnots x MapScale.ShipFactor = 72 kn): a
    //   tonne a day over it needs RoundTripDays tonnes of shipping. The side's pool (LaneState.Tonnage) is shared over its lanes by
    //   their tonnage demand (ask x round trip): all of it in proportion when it covers every demand; else by Fill, demand x weight
    //   3/2/1, no lane past its demand. A lane's capacity (t a day) = its share / its round trip, so a long lane needs more tonnage for
    //   the same tonne delivered.
    // - Deliveries. Each lane delivers at once every IntervalMinHours-IntervalMaxHours (5-7 h, seeded by the game and the lane: never
    //   on the clock, never all together): it carries what it can of its avail (the lack, as far as the depot gives it), at most its
    //   capacity over the hours since its last delivery, each item in proportion (so weapons and fuel share a short lane by their tonnes);
    //   with capacity to spare the base tops up toward full, a third of its lack's worth of capacity a day at least. What arrives = that x
    //   the lane's quality (its weakest segment, Lanes.QualityOf); what quality holds back stays at the depot (it is never loaded). The
    //   airfields with a port draw from it each hour as before (Supply.SupplyAirfields).
    // - (Rework F3b, the depot chain: SupplyChain) A feeder's "depot" is its fleet base: what the fleet base holds beyond its own
    //   target is shared between its feeders as a depot's spare is; its trunk asks for its own lack, its feeders' unmet lacks and the fill of
    //   its storage (2x its full stock), whichever is more (PassOnTrunks), shared first, deepest first. The need counts a feeder's round trip
    //   and its trunk's.
    // - (Rework N5) A depot struck from the air (DepotStrikes: 25 % a strike for 2 days, 75 % at most): each of its lanes' capacity and each
    //   delivery cut by as much (LaneFlowRow.OutputCut); its production and its airfields' draw are unchanged.
    // - Strain = tonnes a day asked / capacity, per lane (and its base), per side (all asks over all capacities): green under 80 %, amber
    //   to 100 %, red past it (StrainLevelOf; N6 shows it).
    // - The pool, tonnage only (no ship numbers). Its need (100 %, NeedOf) = the tonnage that carries a day's depot production
    //   to every destination over each lane's round trip: production split over the lanes by their destinations' full stocks (tonnes); and
    //   over the topsUp trunks, what a topped-up depot's bases consume beyond its own output (WorkNeed's formula).
    //   One merchant is MerchantShare (2 %) of its side's need (MerchantTonnageOf: a named convoy's, a battle's lane traffic, N3); (rework
    //   N3, amended) an abstract attack fully successful sinks AttackShareOf its lane's escort level (None 0.125 %, Light
    //   0.0625 %, Strong 0.025 %, a quarter of the earlier shares since 1.0.3; the escorts' 30/60 % cut is on the lanes' quality only, once: Lanes). At the start, the
    //   player's side holds campaign.json's "merchantPool" share of the need (Pacific 1985 60 %, Red Tide 95 %, Atlantic 1972 65 %), the
    //   AI's side all of it (DefaultPoolShare). It regrows GrowthShare (1 %) of the need a day up to the need; sinkings take tonnage off
    //   (SinkTonnage: N3); BuyShare (5 %) of the need is bought for BuyCost (60) points at once, any number of times (BuyTonnage; the AI
    //   never bought convoys, its were formed again free: the pool's regrowth is that for both sides now).
    // - An older save (LaneState.FlowStarted false): its routine convoys, at sea and in port, are dissolved as it loads (Start): their
    //   cargo back to their depot (Supply.Dissolve), their frigates gone with them, and the pool set to the side's start share of the
    //   need times the share of its convoy fleet still afloat (its merchants afloat over its depots' full fleets).
    internal sealed class LaneFlow
    {
        public const double IntervalMinHours = 5, IntervalMaxHours = 7, GrowthShare = 0.01, BuyShare = 0.05, DefaultPoolShare = 1;
        public const int BuyCost = 60;
        // The most hours one delivery carries for (a lane delivers every 5-7 h; a step can't be longer, but a lane's record can be old).
        public const double MaxCarryHours = 12;
        // Strain thresholds.
        public const double StrainAmber = 0.8, StrainRed = 1.0;
        // (N2) A day's ask: the lack spread over AskDays days. One merchant: MerchantShare of its side's need.
        public const double AskDays = 3, MerchantShare = 0.02;
        // (Rework N3: attacks affect tonnage, with no ships in the abstract convoys, apart from real battles) What a fully
        // successful abstract attack sinks, a share of its side's need (LaneAttrition): tonnage, no ships; apart from MerchantShare, which
        // stays the unit of the real ships (named convoys, lane traffic in battles). (Amended: by the lane's escort level, set
        // for each, not a cut of one share: None 0.5 %, Light 0.25 %, Strong 0.1 %.) (d23-laneinterdict: the kill rate of tonnage
        // reduced to a quarter of those, None 0.125 %, Light 0.0625 %, Strong 0.025 %.)
        public const double AttackShareNone = 0.00125, AttackShareLight = 0.000625, AttackShareStrong = 0.00025;

        public static double AttackShareOf(EscortLevel level) =>
            level == EscortLevel.Strong ? AttackShareStrong : level == EscortLevel.Light ? AttackShareLight : AttackShareNone;

        // The convoys' speed on the map (kn): their own, Supply.ConvoyKnots, 6x as every ship on the map.
        public static double MapKnots => Supply.ConvoyKnots * MapScale.ShipFactor;

        public static double WeightOf(SupplyPriority priority) => priority == SupplyPriority.High ? 3 : priority == SupplyPriority.Low ? 1 : 2;

        public static StrainLevel StrainLevelOf(double strain) =>
            strain < StrainAmber ? StrainLevel.Green : strain <= StrainRed ? StrainLevel.Amber : StrainLevel.Red;

        // A lane's round trip (days): there and back at MapKnots.
        public static double RoundTripDays(SupplyLane lane) => 2 * lane.LengthNm / MapKnots / 24;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Supply _supply;
        private readonly Lanes _lanes;
        private readonly Dictionary<string, double> _tonsPerRound = new Dictionary<string, double>();
        private readonly Dictionary<string, SideFlow> _flows = new Dictionary<string, SideFlow>();
        private DateTime _flowsAt = DateTime.MinValue;
        private int _syncedVersion = -1;

        // A delivery made: the lane, what arrived, the tonnes carried (before the quality's cut). For the tests and the panels.
        public event Action<SupplyLane, BaseStock, double> Delivered;

        // `retired`: the convoys an older save's routine supply dissolved (their ids), for the orders about them (Admiralty.ConvoysRetired).
        public LaneFlow(CampaignState state, IUnitCatalog catalog, Supply supply, Lanes lanes, Action<ICollection<int>> retired = null)
        {
            _state = state;
            _catalog = catalog;
            _supply = supply;
            _lanes = lanes;
            bool inStep = Data.FlowStarted && Data.DeliveriesInStep;
            if (!Data.FlowStarted)
                Start(retired);
            else
                Rescale();
            Data.TonnageAtFactor = MapScale.ShipFactor;
            Data.DeliveriesInStep = true;
            // (A loaded game's lanes are in step already; a lane drawn just before the save takes its record from the next step, as in the game
            // kept: its first delivery is drawn from that step's clock, and the load is a step earlier. A new game's, an older save's: at once.)
            if (!inStep)
                Sync();
            else if (Data.Deliveries.Count == _lanes.Network.Lanes.Count && _lanes.Network.Lanes.All(l => Data.Deliveries.ContainsKey(l.Key)))
                _syncedVersion = _lanes.Version;
        }

        // ((F5: an old save's merchant tonnage doubled once on load) A pool set at another map factor (an older
        // save's, 6x: TonnageAtFactor 0) scaled to this one's round trips, once: x2 from 6x to 3x, as a new game's pool is the need (which
        // doubled with the round trips) times its share.)
        private void Rescale()
        {
            double was = Data.TonnageAtFactor > 0 ? Data.TonnageAtFactor : OldShipFactor;
            if (Math.Abs(was - MapScale.ShipFactor) < 1e-9)
                return;
            foreach (string side in Data.Tonnage.Keys.ToList())
                Data.Tonnage[side] *= was / MapScale.ShipFactor;
        }

        // The map factor a save without TonnageAtFactor was made at (rework A to F5).
        public const double OldShipFactor = 6;

        private LaneState Data => _state.SeaLanes;

        // --- The start ---------------------------------------------------------------------------------------

        // A seed from a name (Weather.SeedOf), its bits mixed: names a character apart ("/0", "/1") gave neighbouring seeds, whose first
        // draws System.Random makes nearly alike.
        internal static int Seed(string name)
        {
            unchecked
            {
                uint x = (uint)Weather.SeedOf(name);
                x ^= x >> 16;
                x *= 0x7feb352d;
                x ^= x >> 15;
                x *= 0x846ca68b;
                x ^= x >> 16;
                return (int)(x & 0x7fffffff);
            }
        }

        private string GameSeed => GameSeedOf(_state);

        // The game's seed as the lanes' draws take it (this game's GroupSeed, else the campaign's): LaneFlow, LaneAttrition, LaneTraffic.
        internal static string GameSeedOf(CampaignState state) =>
            state.GroupSeed != 0 ? state.GroupSeed.ToString(System.Globalization.CultureInfo.InvariantCulture) : state.Definition.Seed;

        // The share of the need a side starts with: the player's, campaign.json's (its side's "merchantPool"), else DefaultPoolShare; the
        // AI's, DefaultPoolShare (N2: the AI starts at 100 % in every campaign).
        public double StartShareOf(string sideId) =>
            _state.IsPlayerSide(sideId) && _state.Definition.Side(sideId)?.merchantPool is double share && share > 0 ? share : DefaultPoolShare;

        // One merchant's tonnage in a side's pool (MerchantShare of its need): what a named convoy's merchants take from it, what a merchant
        // sunk on the lanes takes off it (N3).
        public double MerchantTonnageOf(string sideId) => MerchantShare * NeedOf(sideId);

        // Merchants of a side sunk (a battle's lane traffic, N3): MerchantTonnageOf each off its pool. Returns the tonnage taken.
        public double SinkMerchants(string sideId, int merchants) => merchants <= 0 ? 0 : SinkTonnage(sideId, merchants * MerchantTonnageOf(sideId));

        // A new campaign, or an older save: each side's pool set (see the class), an older save's routine convoys dissolved.
        private void Start(Action<ICollection<int>> retired)
        {
            // (Not one in a contact waiting for the player: it sails on, and stands down at home, Supply.Dock.)
            var pending = new HashSet<int>(_state.PendingEngagement?.Contacts.Select(m => m.Id) ?? Enumerable.Empty<int>());
            List<TaskForce> all = _state.TaskForces.Where(t => t.Convoy != null).OrderBy(t => t.Id).ToList();
            List<TaskForce> convoys = all.Where(t => !pending.Contains(t.Id)).ToList();
            foreach (SideDefinition side in _state.Definition.sides)
            {
                double ratio = 1;
                if (_state.ConvoyFleets)
                {
                    // (Those in the contact counted too: they took no tonnage from a pool, PoolT 0, so their standing
                    // down at home later gives none back; their merchants are in the pool from now.)
                    int full = _supply.DepotsOf(side.id).Sum(_supply.ConvoysWanted) * Supply.MerchantsPerConvoy;
                    int afloat = all.Where(c => c.SideId == side.id).Sum(c => c.Convoy.Merchants(c).Count());
                    ratio = full > 0 ? Math.Min(1, (double)afloat / full) : 1;
                }
                Data.Tonnage[side.id] = NeedOf(side.id) * StartShareOf(side.id) * ratio;
            }
            var ids = new List<int>();
            var told = new Dictionary<string, (int Convoys, int AtSea, int Frigates)>();
            foreach (TaskForce convoy in convoys)
            {
                bool atSea = convoy.AtSea, frigate = convoy.Ships.Any(s => s.Id == convoy.Convoy.EscortId);
                ids.Add(convoy.Id);
                _supply.Dissolve(convoy);
                told.TryGetValue(convoy.SideId, out var t);
                told[convoy.SideId] = (t.Convoys + 1, t.AtSea + (atSea ? 1 : 0), t.Frigates + (frigate ? 1 : 0));
            }
            // (Also with none dissolved: an older save's orders on the shipping to a base, Admiralty.ConvoysRetired.)
            retired?.Invoke(ids);
            foreach (var entry in told)
                _state.Tell(entry.Key, $"Routine convoys are retired: supplies now travel the sea lanes, carried by the merchant fleet ({PoolShareOf(entry.Key):P0} of what the lanes need). "
                                       + $"{entry.Value.Convoys} convoy{(entry.Value.Convoys == 1 ? "" : "s")} stood down"
                                       + (entry.Value.AtSea > 0 ? $", {entry.Value.AtSea} of them at sea, their cargo back at their depots" : "")
                                       + (entry.Value.Frigates > 0 ? $"; their {entry.Value.Frigates} escort frigate{(entry.Value.Frigates == 1 ? " was" : "s were")} stood down with them" : "") + ".",
                    MessageKind.Supply, MessageLevel.Notice);
            _state.ConvoysDue.Clear();
            _state.ConvoysBought.Clear();
            _state.ConvoyFleets = false;
            Data.FlowStarted = true;
            // ((1.0.4) A campaign begun now has nothing to repair: Sim/SupplyRepair.)
            Data.SupplyRepaired = true;
            Data.PoolGrownThrough = _state.Now.Date;
        }

        // ((1.0.4, Sim/SupplyRepair: back to 100 %) A side's pool set to its need, when under it. Whether it rose.
        public bool Refill(string sideId)
        {
            double need = NeedOf(sideId);
            if (need <= 0 || Data.TonnageOf(sideId) >= need - 1e-6)
                return false;
            Data.Tonnage[sideId] = need;
            _flows.Clear();
            return true;
        }

        // --- Each step ---------------------------------------------------------------------------------------

        public void Update()
        {
            while (_state.Now.Date > Data.PoolGrownThrough)
            {
                Data.PoolGrownThrough = Data.PoolGrownThrough.AddDays(1);
                foreach (SideDefinition side in _state.Definition.sides)
                {
                    double need = NeedOf(side.id), have = Data.TonnageOf(side.id);
                    if (have < need)
                        Data.Tonnage[side.id] = Math.Min(need, have + GrowthShare * need);
                }
            }
            // ((Rework N5) The depots' damage that counts for nothing any more forgotten.)
            DepotStrikes.Tidy(_state);
            Sync();
            List<KeyValuePair<string, LaneDelivery>> due = Data.Deliveries.Where(d => d.Value.Next <= _state.Now)
                .OrderBy(d => d.Value.Next).ThenBy(d => d.Key, StringComparer.Ordinal).ToList();
            foreach (var entry in due)
            {
                SupplyLane lane = _lanes.Network.Lane(entry.Key);
                if (lane == null)
                {
                    Data.Deliveries.Remove(entry.Key);
                    continue;
                }
                Deliver(lane, entry.Value);
            }
            // (Worked out afresh when next asked: the rest of the step changes stocks and holders after this.)
            _flows.Clear();
        }

        // Each lane of the network has its deliveries' record, none other (a new lane's first delivery within a normal interval).
        private bool _displayOnly, _preview;

        internal void Preview(bool reading)
        {
            if (reading && _syncedVersion != _lanes.Version) _flows.Clear();
            _preview = reading;
        }
        internal int Revision { get; private set; }

        internal void Displayed()
        {
            _displayOnly = true;
            Invalidate();
        }

        private void Sync()
        {
            // A guest receives only friendly deliveries. Reading the panel
            // must never invent missing routes or draw a new delivery time.
            if (_displayOnly || _preview) return;
            if (_syncedVersion == _lanes.Version && Data.Deliveries.Count == _lanes.Network.Lanes.Count)
                return;
            _syncedVersion = _lanes.Version;
            var keys = new HashSet<string>(_lanes.Network.Lanes.Select(l => l.Key));
            foreach (string gone in Data.Deliveries.Keys.Where(k => !keys.Contains(k)).ToList())
                Data.Deliveries.Remove(gone);
            foreach (SupplyLane lane in _lanes.Network.Lanes.Where(l => !Data.Deliveries.ContainsKey(l.Key)))
            {
                var rng = new Random(Seed(GameSeed + "/lane/" + lane.Key + "/start/" + _state.Now.Ticks));
                DateTime next = _state.Now.AddMinutes(Math.Round(rng.NextDouble() * IntervalMaxHours * 60));
                Data.Deliveries[lane.Key] = new LaneDelivery { Next = next, Last = next.AddHours(-Interval(lane.Key, 0)) };
            }
            Hold();
            _flows.Clear();
        }

        // --- A base's depot changed (F17) ---------------------------------------------------------------------

        // (The base's next delivery from the new depot comes 48 h after the change, and is shown) The hours from a change of a
        // base's depot (the player's, Supply.SetSource; the AI's reroute, AI/CommanderLanes) to its first delivery from the new one.
        public const double FirstDeliveryHours = 48;

        // A base's depot changed now: the lanes drawn again at once (the map's lane with them: Lanes.Version), and its lane from the new depot
        // first delivers FirstDeliveryHours on (Hold). `redraw` false (the AI's, inside its round): the lanes are drawn again at the next
        // hour (Lanes.Update), the 48 h counted from now all the same.
        public void SourceChanged(BaseDefinition b, bool redraw = true)
        {
            if (b == null)
                return;
            Data.SourceChanged[b.id] = _state.Now;
            if (Supply.SourceOf(_state, b) is BaseDefinition to)
                Data.SourceChangedTo[b.id] = to.id;
            else
                Data.SourceChangedTo.Remove(b.id);
            if (redraw && LaneNetwork.SignatureOf(_state) != _lanes.Network.Signature)
                _lanes.Rebuild();
            _syncedVersion = -1;
            Sync();
            Revision++;
        }

        // Each base whose depot changed within FirstDeliveryHours: its lane's next delivery no sooner than the change + 48 h, while it has
        // made none since (a delivery's record of the old lane is gone with its key; the new lane's is new). Those older are forgotten.
        private void Hold()
        {
            if (Data.SourceChanged.Count == 0)
                return;
            foreach (var change in Data.SourceChanged.ToList())
            {
                DateTime due = change.Value.AddHours(FirstDeliveryHours);
                if (_state.Now >= due || _state.Base(change.Key) == null)
                {
                    Data.SourceChanged.Remove(change.Key);
                    Data.SourceChangedTo.Remove(change.Key);
                    continue;
                }
                SupplyLane lane = LaneInto(change.Key);
                if (lane != null && Data.Deliveries.TryGetValue(lane.Key, out LaneDelivery record) && Waiting(record, change.Value) && record.Next < due)
                {
                    record.Next = due;
                    record.Last = due.AddHours(-Interval(lane.Key, record.Count));
                }
            }
        }

        // A lane's record that has delivered nothing since `changed` (none at all: a new lane's).
        private static bool Waiting(LaneDelivery record, DateTime changed) => record.Count == 0 || record.Last < changed;

        // The lane (not a top-up) into a base from the depot it is supplied from now (Supply.SourceOf); null with none, or while the network
        // still has the lane from its old depot (the AI's change, drawn again at the next hour).
        private SupplyLane LaneInto(string baseId)
        {
            BaseDefinition b = _state.Base(baseId), depot = b == null ? null : Supply.SourceOf(_state, b);
            return depot == null ? null : _lanes.Network.Lane(depot.id + ">" + baseId) is SupplyLane lane && !lane.TopUp ? lane : null;
        }

        // When a base's first delivery from its new depot is due (its depot changed within FirstDeliveryHours, none delivered since), and
        // from which depot; null otherwise (the Logistics panel's Bases row, the base screen's inflow line: LogisticsReadout.FirstDelivery).
        public (DateTime At, BaseDefinition From)? FirstDeliveryOf(BaseDefinition b)
        {
            if (b == null || !Data.SourceChanged.TryGetValue(b.id, out DateTime changed) || _state.Now >= changed.AddHours(FirstDeliveryHours))
                return null;
            Sync();
            SupplyLane lane = LaneInto(b.id);
            if (lane == null || !Data.Deliveries.TryGetValue(lane.Key, out LaneDelivery record) || !Waiting(record, changed) || _state.Base(lane.FromId) is not BaseDefinition from)
                return null;
            return (record.Next, from);
        }

        // (F17) The depot a base was changed to, when it no longer supplies it in the 48 h (taken, or no longer a depot of
        // its side): the lane runs from the next one (Supply.SourceOf), its first delivery still held to the change + 48 h; null otherwise.
        public BaseDefinition LostDepotOf(BaseDefinition b)
        {
            if (b == null || !Data.SourceChangedTo.TryGetValue(b.id, out string id) || !Data.SourceChanged.ContainsKey(b.id))
                return null;
            return Supply.SourceOf(_state, b)?.id == id ? null : _state.Base(id);
        }

        // The hours between a lane's delivery `count` and the next: IntervalMinHours-IntervalMaxHours, to the minute, seeded by the game,
        // the lane and the count.
        private double Interval(string key, int count)
        {
            var rng = new Random(Seed(GameSeed + "/lane/" + key + "/" + count));
            return Math.Round((IntervalMinHours + (IntervalMaxHours - IntervalMinHours) * rng.NextDouble()) * 60) / 60;
        }

        // ((1.0.1 package 7, item 2, the "Deliveries and raids" design) A delivery kept in its lane's record (LaneDelivery.Recent, the
        // last RecentKept): when, the tonnes loaded and those that arrived (loaded x quality), the quality (not the causes: LaneDeliveryRecord).
        private void Remember(SupplyLane lane, LaneDelivery record, double loadedT, double quality)
        {
            record.Recent.Add(new LaneDeliveryRecord
            {
                At = _state.Now, LoadedT = Math.Round(loadedT, 1), ArrivedT = Math.Round(loadedT * quality / 100, 1), Quality = Math.Round(quality, 1),
            });
            while (record.Recent.Count > LaneDelivery.RecentKept)
                record.Recent.RemoveAt(0);
        }

        // ((Item 2) A base's lane and its deliveries' record (the lane from the depot it is supplied from now); null with none.)
        public (SupplyLane Lane, LaneDelivery Record)? DeliveriesInto(BaseDefinition b)
        {
            if (b == null)
                return null;
            Sync();
            SupplyLane lane = LaneInto(b.id);
            return lane != null && Data.Deliveries.TryGetValue(lane.Key, out LaneDelivery record) ? (lane, record) : ((SupplyLane, LaneDelivery)?)null;
        }

        // A lane's delivery now (see the class), and its next one set.
        private void Deliver(SupplyLane lane, LaneDelivery record)
        {
            LaneFlowRow row = FlowOf(lane.SideId).Rows.FirstOrDefault(r => r.Lane.Key == lane.Key);
            double hours = Math.Max(0, Math.Min(MaxCarryHours, (_state.Now - record.Last).TotalHours));
            record.Last = _state.Now;
            record.Count++;
            record.Next = _state.Now.AddHours(Interval(lane.Key, record.Count));
            if (row == null || row.AvailT <= 0 || row.CapacityT <= 0)
                return;
            // (What it can of the lack the depot gives (its avail), not only a day's ask: with capacity to spare the base tops up toward
            // full; a short lane brings its capacity's worth.)
            // ((Rework N5) Its depot struck: (1 - cut) of it, its capacity cut already, Work.)
            double carriedT = Math.Min(row.AvailT * (1 - row.OutputCut), row.CapacityT * hours / 24);
            double share = carriedT / row.AvailT * row.Quality / 100;
            Remember(lane, record, carriedT, row.Quality);
            BaseStock depot = _state.StockOf(row.From.id), to = _state.StockOf(row.To.id);
            var arrived = new BaseStock { BaseId = row.To.id };
            // (Rounds a whole number each, up or down by chance for the fraction, seeded: what a short lane brings of a rare weapon comes in
            // time, rather than never.)
            var rng = new Random(Seed(GameSeed + "/cargo/" + lane.Key + "/" + record.Count));
            foreach (var entry in row.Avail.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                double exact = entry.Value * share;
                int n = Math.Min(depot.AmmoOf(entry.Key), (int)Math.Floor(exact) + (rng.NextDouble() < exact - Math.Floor(exact) ? 1 : 0));
                if (n <= 0)
                    continue;
                depot.Add(entry.Key, -n);
                to.Add(entry.Key, n);
                arrived.Add(entry.Key, n);
            }
            double ship = Math.Min(depot.ShipFuelT, row.AvailShipFuelT * share), jet = Math.Min(depot.JetFuelT, row.AvailJetFuelT * share);
            depot.ShipFuelT -= ship;
            to.ShipFuelT += ship;
            depot.JetFuelT -= jet;
            to.JetFuelT += jet;
            arrived.ShipFuelT = ship;
            arrived.JetFuelT = jet;
            _flows.Clear();
            Delivered?.Invoke(lane, arrived, carriedT);
        }

        // --- The flow --------------------------------------------------------------------------------------

        // A side's flow now (asks, shares of the pool, capacities, strain), worked out once a step (again after a delivery, a change of its
        // tonnage, or Invalidate: a priority or a stock changed outside a step).
        public SideFlow FlowOf(string sideId)
        {
            if (_flowsAt != _state.Now)
            {
                _flows.Clear();
                _flowsAt = _state.Now;
            }
            Sync();
            if (!_flows.TryGetValue(sideId, out SideFlow flow) || flow.TonnageT != Data.TonnageOf(sideId))
                _flows[sideId] = flow = Work(sideId);
            return flow;
        }

        // What the flow was worked out from changed outside a step (a base's priority set, a stock changed): worked out again when next asked.
        // ((Audit H03) And a capture, whose lanes are drawn again only at the next step: the need too, as the network's new Version cleared it.)
        public void Invalidate()
        {
            Revision++;
            _flows.Clear();
            _need.Clear();
        }

        private SideFlow Work(string sideId)
        {
            var flow = new SideFlow { SideId = sideId, TonnageT = Data.TonnageOf(sideId) };
            foreach (SupplyLane lane in _lanes.Network.LanesOf(sideId))
            {
                BaseDefinition from = _state.Base(lane.FromId), to = _state.Base(lane.ToId);
                // ((Rework F3b) A feeder runs from a fleet base, a depot or not.)
                if (from == null || to == null || !(_state.IsDepot(from) || lane.Feeder) || _state.OwnerOf(from.id) != sideId || _state.OwnerOf(to.id) != sideId)
                    continue;
                var row = new LaneFlowRow
                {
                    Lane = lane, From = from, To = to, Priority = _state.PriorityOf(to.id),
                    RoundTripDays = RoundTripDays(lane), Quality = _lanes.QualityOf(lane).Quality,
                };
                Lack(row);
                flow.Rows.Add(row);
            }
            // What each depot can give, shared between its lanes item by item: first the depots that top up none (Faslane, Naples), whose
            // unmet lacks the topsUp lanes into them then carry on (PassOn), then the others (Norfolk).
            // ((Rework N3) One level of top-ups only, as campaign.json has them: a depot that tops up another and is itself topped
            // up (a chain A > B > C) would share in the second pass, after PassOn read its own lanes' avail, unset then, so A would carry on
            // all of B's lanes' lack. A chain would need the depots shared by depth, the deepest first, PassOn into each level after it.)
            // ((Rework F3b) The depot chain one level deeper, shared deepest first: the fleet bases that aren't depots share their
            // spare between their feeders first, then each trunk into one carries on its fleet base's storage and its feeders' unmet lacks
            // (PassOnTrunks), then the depots share as before (their trunks among their lanes), then the top-ups.)
            var groups = flow.Rows.GroupBy(r => r.From.id).OrderBy(g => g.Any(r => r.Lane.TopUp) ? 1 : 0).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            foreach (var group in groups.Where(g => !_state.IsDepot(g.First().From)))
                Share(group.Key, group.ToList());
            PassOnTrunks(flow.Rows);
            foreach (var group in groups.Where(g => _state.IsDepot(g.First().From) && !g.Any(r => r.Lane.TopUp)))
                Share(group.Key, group.ToList());
            PassOn(flow.Rows);
            foreach (var group in groups.Where(g => g.Any(r => r.Lane.TopUp)))
                Share(group.Key, group.ToList());
            // The pool shared by tonnage demand: in proportion when it covers them all, else by weight, none past its demand.
            // ((Rework F3b) Short of tonnage, every lane's lack first (by weight, none past its demand), the fleet bases' storage
            // (DemandStoreT) only from what is left: a hub filling its 2x never takes shipping from a port's real need.)
            double demand = flow.Rows.Sum(r => r.DemandT);
            double[] weightsOf = flow.Rows.Select(r => WeightOf(r.Priority)).ToArray();
            double[] lackDemand = flow.Rows.Select(r => Math.Max(0, r.DemandT - r.DemandStoreT)).ToArray();
            double[] shares;
            if (demand <= 0)
                shares = new double[flow.Rows.Count];
            else if (flow.TonnageT >= demand)
                shares = flow.Rows.Select(r => r.DemandT * flow.TonnageT / demand).ToArray();
            else
            {
                double[] forLack = flow.TonnageT >= lackDemand.Sum() ? lackDemand : Fill(flow.TonnageT, lackDemand, weightsOf);
                double[] forStore = Fill(flow.TonnageT - forLack.Sum(), flow.Rows.Select(r => r.DemandStoreT).ToArray(), weightsOf);
                shares = forLack.Select((s, i) => s + forStore[i]).ToArray();
            }
            for (int i = 0; i < flow.Rows.Count; i++)
            {
                LaneFlowRow row = flow.Rows[i];
                row.ShareT = shares[i];
                row.CapacityT = row.RoundTripDays > 0 ? row.ShareT / row.RoundTripDays : row.AskT;
                // ((Rework N5, section 8a: "its daily output to every lane it feeds drops by 25 % for 2 days per strike") Its depot struck: its
                // capacity cut by the depot's cut (DepotStrikes), so its strain rises and each delivery carries (1 - cut) of what it would.)
                row.OutputCut = DepotStrikes.CutOf(_state, row.From.id);
                row.CapacityT *= 1 - row.OutputCut;
                row.Strain = Strain(row.AskT, row.CapacityT);
                row.LackT = LackTonnes(row);
            }
            flow.AskT = flow.Rows.Sum(r => r.AskT);
            flow.CapacityT = flow.Rows.Sum(r => r.CapacityT);
            flow.Strain = Strain(flow.AskT, flow.CapacityT);
            return flow;
        }

        private static double Strain(double askT, double capacityT) => askT <= 0 ? 0 : capacityT > 0 ? askT / capacityT : double.PositiveInfinity;

        // ((Audit L46) What a lane's destination lacks (t), before what its depot can give. (Not a trunk's storage (StoreLack):
        // a hub whose own stock is full is not starved because its depot can't fill its store for the feeders; their own rows say so.)
        private double LackTonnes(LaneFlowRow row)
        {
            double tonnes = row.LackShipFuelT + row.LackJetFuelT;
            foreach (KeyValuePair<string, double> entry in row.Lack)
                tonnes += entry.Value * TonsPerRound(entry.Key);
            return tonnes;
        }

        // A depot's spare shared between its lanes, item by item, by lack x weight (none past a lane's lack): each lane's avail; its ask a day,
        // min(lack / AskDays, avail); its tonnes, and its tonnage demand (ask x round trip).
        private void Share(string depotId, List<LaneFlowRow> rows)
        {
            double[] weights = rows.Select(r => WeightOf(r.Priority)).ToArray();
            BaseStock stock = _state.StockOf(depotId), own = _state.TargetOf(depotId);
            // ((Rework F3b) Then a trunk's storage (StoreLack, PassOnTrunks) from what is left: never before any lane's lack. Its ask a day a third
            // of both.)
            // ((Rework F3b) A fleet base that is no depot doesn't keep its own full stock first and give only what is beyond it: its
            // whole stock is shared, its own full stock one claim more beside its feeders' lacks (by its priority's weight), so a hub that
            // starts at a port's stock passes on its share at once rather than hoarding for days. A depot gives what is beyond its target.)
            bool hub = !_state.IsDepot(_state.Base(depotId));
            double hubWeight = WeightOf(_state.PriorityOf(depotId));
            double[] Twice(double have, double ownT, double[] lacks, double[] stores, out double[] first)
            {
                if (hub)
                {
                    double[] all = Fill(Math.Max(0, have), lacks.Append(ownT).ToArray(), weights.Append(hubWeight).ToArray());
                    first = all.Take(lacks.Length).ToArray();
                }
                else
                    first = Fill(Math.Max(0, have - ownT), lacks, weights);
                double left = hub ? Math.Max(0, have - ownT - first.Sum()) : Math.Max(0, have - ownT) - first.Sum();
                double[] second = Fill(left, stores, weights);
                double[] got = first;
                return got.Select((g, i) => g + second[i]).ToArray();
            }
            foreach (string key in rows.SelectMany(r => r.Lack.Keys.Concat(r.StoreLack.Keys)).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList())
            {
                double[] lacks = rows.Select(r => r.Lack.TryGetValue(key, out double n) ? n : 0).ToArray();
                double[] stores = rows.Select(r => r.StoreLack.TryGetValue(key, out double n) ? n : 0).ToArray();
                double[] given = Twice(stock.AmmoOf(key), own.AmmoOf(key), lacks, stores, out double[] first);
                for (int i = 0; i < rows.Count; i++)
                {
                    if (given[i] <= 0)
                        continue;
                    rows[i].Avail[key] = given[i];
                    // ((Rework F3b) The lack's ask and the storage's apart: the pool serves the first before the second, Work.)
                    double forLack = Math.Min(lacks[i] / AskDays, first[i]), forStore = Math.Min(stores[i] / AskDays, given[i] - first[i]);
                    rows[i].Ask[key] = forLack + forStore;
                    rows[i].AskStoreT += forStore * TonsPerRound(key);
                }
            }
            double[] shipFuel = Twice(stock.ShipFuelT, own.ShipFuelT, rows.Select(r => r.LackShipFuelT).ToArray(), rows.Select(r => r.StoreShipFuelT).ToArray(), out double[] shipFirst);
            double[] jetFuel = Twice(stock.JetFuelT, own.JetFuelT, rows.Select(r => r.LackJetFuelT).ToArray(), rows.Select(r => r.StoreJetFuelT).ToArray(), out double[] jetFirst);
            for (int i = 0; i < rows.Count; i++)
            {
                LaneFlowRow row = rows[i];
                row.AvailShipFuelT = shipFuel[i];
                row.AvailJetFuelT = jetFuel[i];
                double shipStore = Math.Min(row.StoreShipFuelT / AskDays, shipFuel[i] - shipFirst[i]), jetStore = Math.Min(row.StoreJetFuelT / AskDays, jetFuel[i] - jetFirst[i]);
                row.AskShipFuelT = Math.Min(row.LackShipFuelT / AskDays, shipFirst[i]) + shipStore;
                row.AskJetFuelT = Math.Min(row.LackJetFuelT / AskDays, jetFirst[i]) + jetStore;
                row.AskStoreT += shipStore + jetStore;
                row.AvailT = row.AvailShipFuelT + row.AvailJetFuelT + row.Avail.Sum(e => e.Value * TonsPerRound(e.Key));
                row.AskT = row.AskShipFuelT + row.AskJetFuelT + row.Ask.Sum(e => e.Value * TonsPerRound(e.Key));
                row.DemandT = row.AskT * row.RoundTripDays;
                row.DemandStoreT = row.AskStoreT * row.RoundTripDays;
            }
        }

        // (N2) Each topsUp lane carries on what its receiving depot's own lanes lack that its spare can't give them, on top
        // of the depot's own lack; a depot topped up by several shares that between them. ((Rework N3) By what each can give:
        // item by item in proportion to each topping depot's spare of it (what it holds beyond its own target), evenly where none has any;
        // a 1/n share each asked one that couldn't give it while the other could.)
        private void PassOn(List<LaneFlowRow> rows)
        {
            foreach (var into in rows.Where(r => r.Lane.TopUp).GroupBy(r => r.To.id))
            {
                List<LaneFlowRow> topUps = into.ToList();
                // (The depot's own lack: each topsUp lane worked it out whole, Lack; the first's taken, the same on each.)
                var total = new Dictionary<string, double>(topUps[0].Lack);
                double ship = topUps[0].LackShipFuelT, jet = topUps[0].LackJetFuelT;
                foreach (LaneFlowRow own in rows.Where(r => r.From.id == into.Key && !r.Lane.TopUp))
                {
                    foreach (var entry in own.Lack)
                    {
                        double left = entry.Value - (own.Avail.TryGetValue(entry.Key, out double a) ? a : 0);
                        if (left > 0)
                            total[entry.Key] = (total.TryGetValue(entry.Key, out double u) ? u : 0) + left;
                    }
                    ship += Math.Max(0, own.LackShipFuelT - own.AvailShipFuelT);
                    jet += Math.Max(0, own.LackJetFuelT - own.AvailJetFuelT);
                }
                foreach (LaneFlowRow topUp in topUps)
                    topUp.Lack.Clear();
                foreach (var entry in total.OrderBy(e => e.Key, StringComparer.Ordinal))
                {
                    double[] parts = BySpare(entry.Value, topUps.Select(t => (double)Math.Max(0, _state.StockOf(t.From.id).AmmoOf(entry.Key) - _state.TargetOf(t.From.id).AmmoOf(entry.Key))).ToArray());
                    for (int i = 0; i < topUps.Count; i++)
                        if (parts[i] > 0)
                            topUps[i].Lack[entry.Key] = parts[i];
                }
                double[] shipParts = BySpare(ship, topUps.Select(t => Math.Max(0, _state.StockOf(t.From.id).ShipFuelT - _state.TargetOf(t.From.id).ShipFuelT)).ToArray());
                double[] jetParts = BySpare(jet, topUps.Select(t => Math.Max(0, _state.StockOf(t.From.id).JetFuelT - _state.TargetOf(t.From.id).JetFuelT)).ToArray());
                for (int i = 0; i < topUps.Count; i++)
                {
                    topUps[i].LackShipFuelT = shipParts[i];
                    topUps[i].LackJetFuelT = jetParts[i];
                }
            }
        }

        // ((Rework F3b: the fleet base pulls the fleet's whole need from its depot; a fleet base holds 2x a port's full stock) Each
        // trunk's lack, item by item: its fleet base's own lack and what its feeders lack that the fleet base's spare can't give them (their
        // lack less their avail, Share having shared the fleet base's spare first); and apart (StoreLack), what more fills the fleet base to its
        // storage (SupplyChain.HubShare x its own full stock, Lack) beyond that: storage, filled only from what the depot has left once every
        // lane's lack is served (Share's second pass; the enemy's front bases were half as well supplied with the storage asked alongside
        // them). So a fleet base fills up to 2x when its depot has spare, its feeders drawing on the spare beyond its own target.
        private void PassOnTrunks(List<LaneFlowRow> rows)
        {
            foreach (LaneFlowRow trunk in rows.Where(r => r.Lane.Trunk))
            {
                var unmet = new Dictionary<string, double>();
                double ship = 0, jet = 0;
                foreach (LaneFlowRow feeder in rows.Where(r => r.Lane.Feeder && r.From.id == trunk.To.id))
                {
                    foreach (var entry in feeder.Lack)
                    {
                        double left = entry.Value - (feeder.Avail.TryGetValue(entry.Key, out double a) ? a : 0);
                        if (left > 0)
                            unmet[entry.Key] = (unmet.TryGetValue(entry.Key, out double u) ? u : 0) + left;
                    }
                    ship += Math.Max(0, feeder.LackShipFuelT - feeder.AvailShipFuelT);
                    jet += Math.Max(0, feeder.LackJetFuelT - feeder.AvailJetFuelT);
                }
                foreach (string key in trunk.Lack.Keys.Concat(trunk.StoreLack.Keys).Concat(unmet.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList())
                {
                    double own = trunk.Lack.TryGetValue(key, out double o) ? o : 0, store = trunk.StoreLack.TryGetValue(key, out double s) ? s : 0;
                    double need = own + (unmet.TryGetValue(key, out double n) ? n : 0), extra = Math.Max(0, store - need);
                    if (need >= 1)
                        trunk.Lack[key] = need;
                    else
                        trunk.Lack.Remove(key);
                    if (extra >= 1)
                        trunk.StoreLack[key] = extra;
                    else
                        trunk.StoreLack.Remove(key);
                }
                trunk.LackShipFuelT += ship;
                trunk.LackJetFuelT += jet;
                trunk.StoreShipFuelT = Math.Max(0, trunk.StoreShipFuelT - trunk.LackShipFuelT);
                trunk.StoreJetFuelT = Math.Max(0, trunk.StoreJetFuelT - trunk.LackJetFuelT);
            }
        }

        // `total` shared in proportion to `spare` (evenly when none has any).
        public static double[] BySpare(double total, double[] spare)
        {
            double sum = spare.Sum();
            return spare.Select(s => sum > 0 ? total * s / sum : total / spare.Length).ToArray();
        }

        // What a lane's destination lacks, with its airfields and what is on its way, against its limits (a topped-up depot: its target).
        private void Lack(LaneFlowRow row)
        {
            var (target, have) = _supply.Holdings(row.To);
            SupplyLimits limits = row.Lane.TopUp ? new SupplyLimits() : LimitsOf(row.To.id);
            // (Whole rounds: what a limit asks of a weapon rounded to the nearest round.)
            foreach (var entry in target.Ammo)
            {
                double lack = Math.Round(entry.Value * limits.Weapons) - have.AmmoOf(entry.Key);
                if (lack >= 1)
                    row.Lack[entry.Key] = lack;
            }
            row.LackShipFuelT = Math.Max(0, target.ShipFuelT * limits.Fuel - have.ShipFuelT);
            row.LackJetFuelT = Math.Max(0, target.JetFuelT * limits.Fuel - have.JetFuelT);
            // ((Rework F3b) A trunk's fleet base, its storage too: SupplyChain.HubShare x its own full stock (its own target once more
            // on top of what it and its airfields should hold), against the same limits (PassOnTrunks).)
            if (!row.Lane.Trunk)
                return;
            BaseStock own = _state.TargetOf(row.To.id);
            double more = SupplyChain.HubShare - 1;
            foreach (var entry in target.Ammo.Concat(own.Ammo).Select(e => e.Key).Distinct())
            {
                double lack = Math.Round((target.AmmoOf(entry) + more * own.AmmoOf(entry)) * limits.Weapons) - have.AmmoOf(entry);
                if (lack >= 1)
                    row.StoreLack[entry] = lack;
            }
            row.StoreShipFuelT = Math.Max(0, (target.ShipFuelT + more * own.ShipFuelT) * limits.Fuel - have.ShipFuelT);
            row.StoreJetFuelT = Math.Max(0, (target.JetFuelT + more * own.JetFuelT) * limits.Fuel - have.JetFuelT);
        }

        private double TonsPerRound(string key)
        {
            if (!_tonsPerRound.TryGetValue(key, out double tons))
                _tonsPerRound[key] = tons = SupplyClasses.TonsPerRound(SupplyClasses.OfKey(SupplyClasses.KeyFor(_catalog, key) ?? ""));
            return tons;
        }

        // `total` shared over `demand` in proportion to demand x weight, none past its demand (what one gets beyond it goes to the others):
        // each served the share min(1, l x weight) of its demand, l found so that the shares add up to the total (all of every demand when the
        // total covers them).
        public static double[] Fill(double total, double[] demand, double[] weight)
        {
            var given = new double[demand.Length];
            var open = Enumerable.Range(0, demand.Length).Where(i => demand[i] > 0 && weight[i] > 0).ToList();
            double left = Math.Max(0, total);
            while (open.Count > 0 && left > 0)
            {
                double sum = open.Sum(i => demand[i] * weight[i]);
                double l = left / sum;
                List<int> full = open.Where(i => l * weight[i] >= 1).ToList();
                if (full.Count == 0)
                {
                    foreach (int i in open)
                        given[i] = l * weight[i] * demand[i];
                    break;
                }
                foreach (int i in full)
                {
                    given[i] = demand[i];
                    left -= demand[i];
                    open.Remove(i);
                }
            }
            return given;
        }

        // --- The pool --------------------------------------------------------------------------------------

        // A day's production of the side's depots held (t): DepotShare of what its bases should hold, each depot its share.
        public double ProductionT(string sideId)
        {
            BaseStock all = _supply.SideTarget(sideId);
            double tons = all.ShipFuelT + all.JetFuelT + all.Ammo.Where(e => e.Value > 0).Sum(e => e.Value * TonsPerRound(e.Key));
            return tons * Supply.DepotShare * _supply.DepotsOf(sideId).Sum(d => Supply.ProductionShare(_state, d));
        }

        // One depot's day's production (t), while its side holds it.
        public double OutputOf(BaseDefinition depot)
        {
            string sideId = _state.OwnerOf(depot.id);
            if (sideId == null || !_state.IsDepot(depot))
                return 0;
            BaseStock all = _supply.SideTarget(sideId);
            double tons = all.ShipFuelT + all.JetFuelT + all.Ammo.Where(e => e.Value > 0).Sum(e => e.Value * TonsPerRound(e.Key));
            return tons * Supply.DepotShare * Supply.ProductionShare(_state, depot);
        }

        // The tonnage a side's lanes need (100 % of the pool): a day's production over its lanes, each its destination's share (its full
        // stock with its airfields', tonnes), over each lane's round trip.
        // (Worked out once a step, a side at a time: the panels and the pool's growth ask often.)
        public double NeedOf(string sideId)
        {
            if (_needAt != _state.Now || _needVersion != _lanes.Version)
            {
                _need.Clear();
                _needAt = _state.Now;
                _needVersion = _lanes.Version;
            }
            if (!_need.TryGetValue(sideId ?? "", out double need))
                _need[sideId ?? ""] = need = WorkNeed(sideId);
            return need;
        }

        private readonly Dictionary<string, double> _need = new Dictionary<string, double>();
        private DateTime _needAt = DateTime.MinValue;
        private int _needVersion = -1;

        // The need, P a day's production of the side, w a destination's full stock (t, with its airfields), over the base lanes l (not topsUp):
        //   need = P x Σ_l (w_l x RT_l) / Σ_l w_l                                                 (each base's share carried from its depot)
        //        + Σ_D Σ_{trunks t into D} (max(0, P x W_D / Σ_l w_l - Output_D) / n_D) x RT_t   (the crossing counted)
        // where, for a depot D topped up across the ocean (topsUp), W_D = Σ w of the bases D supplies (its own lanes), Output_D its own day's
        // production, n_D the topsUp lanes into it: what D's bases consume beyond what D makes comes over its trunks, shared evenly, each over
        // its own round trip. ((Rework N3) PassOn shares the asks by the topping depots' spare; the need, a measure of the tonnage the side
        // must have, isn't made to follow their stocks hour by hour.) (A side with no topsUp: the first term alone. The Pacific
        // campaigns' blue has one trunk too, Pearl Harbor to Yokosuka.)
        private double WorkNeed(string sideId)
        {
            var lanes = _lanes.Network.LanesOf(sideId).Where(l => _state.OwnerOf(l.ToId) == sideId && _state.Base(l.FromId) is BaseDefinition d && (_state.IsDepot(d) || l.Feeder)
                                                                  && _state.OwnerOf(d.id) == sideId).ToList();
            double weights = 0, weighted = 0;
            var byDepot = new Dictionary<string, double>();
            // ((Rework F3b) A feeder from a fleet base that is no depot: its base's share comes over the trunk into that fleet base too
            // (its round trip counted for it as well), and counts for the trunk's depot.)
            var trunkInto = lanes.Where(l => l.Trunk).GroupBy(l => l.ToId).ToDictionary(g => g.Key, g => g.First());
            foreach (SupplyLane lane in lanes.Where(l => !l.TopUp))
            {
                BaseStock target = _supply.TargetWithAirfields(_state.Base(lane.ToId));
                double w = target.ShipFuelT + target.JetFuelT + target.Ammo.Where(e => e.Value > 0).Sum(e => e.Value * TonsPerRound(e.Key));
                weights += w;
                weighted += w * RoundTripDays(lane);
                string depot = lane.FromId;
                if (lane.Feeder && trunkInto.TryGetValue(lane.FromId, out SupplyLane trunk))
                {
                    weighted += w * RoundTripDays(trunk);
                    depot = trunk.FromId;
                }
                byDepot[depot] = (byDepot.TryGetValue(depot, out double sum) ? sum : 0) + w;
            }
            if (weights <= 0)
                return 0;
            double production = ProductionT(sideId);
            double need = production * weighted / weights;
            foreach (var into in lanes.Where(l => l.TopUp).GroupBy(l => l.ToId))
            {
                double crossing = Math.Max(0, production * (byDepot.TryGetValue(into.Key, out double w) ? w : 0) / weights - OutputOf(_state.Base(into.Key)));
                int trunks = into.Count();
                foreach (SupplyLane trunk in into)
                    need += crossing / trunks * RoundTripDays(trunk);
            }
            return need;
        }

        // A side's tonnage as a share of its need (1: 100 %; no need, no lanes: 1).
        public double PoolShareOf(string sideId)
        {
            double need = NeedOf(sideId);
            return need > 0 ? Data.TonnageOf(sideId) / need : 1;
        }

        public double TonnageOf(string sideId) => Data.TonnageOf(sideId);

        // Shipping sunk (N3's abstract attacks, in tonnes; a battle's merchants, SinkMerchants): its tonnage off the side's pool. Returns what was taken (the pool never goes below 0).
        public double SinkTonnage(string sideId, double tonnes)
        {
            double taken = Data.TakeTonnage(sideId, tonnes);
            _flows.Clear();
            return taken;
        }

        // ((1.0.1, game master takeover, package 6: free, by rule) A side the game master owns tops its merchant fleet
        // up as BuyTonnage would, BuyShare of the need, free and untold (AI.Commander's tonnage rule decides when). Whether any was added.
        public bool TopUp(string sideId)
        {
            double need = NeedOf(sideId);
            if (need <= 0)
                return false;
            Data.AddTonnage(sideId, BuyShare * need);
            _flows.Clear();
            return true;
        }

        // ((1.0.4: the allied campaign buys tonnage back often, +5 % every 6 h
        // to 100 %, free) Tonnage chartered for the player's side by its theatre commander in Career (AI/AlliedWar.CharterTonnage decides
        // when): BuyShare of the need, free and never past the need. Whether any was added.
        public bool Charter(string sideId)
        {
            double need = NeedOf(sideId);
            double room = need - Data.TonnageOf(sideId);
            if (need <= 0 || room <= 1e-6)
                return false;
            Data.AddTonnage(sideId, Math.Min(BuyShare * need, room));
            _flows.Clear();
            return true;
        }

        // Tonnage bought: BuyShare of the need for BuyCost points, at once. Null, or why not. Either side may buy (the AI has no
        // reason to yet: N4).
        public string BuyTonnage(string sideId)
        {
            string refused = BuyRefusal(sideId);
            if (refused != null)
                return refused;
            double need = NeedOf(sideId);
            _state.Points[sideId] = _state.PointsOf(sideId) - BuyCost;
            Data.AddTonnage(sideId, BuyShare * need);
            _flows.Clear();
            _state.Tell(sideId, $"Merchant tonnage chartered for {BuyCost} points: {BuyShare * need:N0} t more, the merchant fleet now {PoolShareOf(sideId):P0} of what the lanes need.",
                MessageKind.Supply, MessageLevel.Routine);
            return null;
        }

        // (Rework N6) Why a side can't buy tonnage now (no lane to carry for, short of points: what it has told), or null. The Logistics
        // panel's Buy button greys with it.
        public string BuyRefusal(string sideId)
        {
            if (NeedOf(sideId) <= 0)
                return "No lanes of ours to carry for.";
            int have = _state.PointsOf(sideId);
            return have < BuyCost ? $"Not enough points: {BuyCost} needed (you have {have:N0})." : null;
        }

        // --- Limits ------------------------------------------------------------------------------------------

        // A base's limits (weapons, fuel: shares of its full stock), 100 % each unless set.
        // (Only its holder's: limits the other side set while it held the base count for nothing; a capture clears them,
        // Supply.OnCaptured.)
        public SupplyLimits LimitsOf(string baseId) =>
            baseId != null && Data.Limits.TryGetValue(baseId, out SupplyLimits limits) && limits.SideId == _state.OwnerOf(baseId) ? limits : new SupplyLimits();

        // A base's limits set, for its holder (each clamped to 0-1; both at 100 %: none kept). Null, or why not.
        public string SetLimits(string baseId, double weapons, double fuel)
        {
            if (_state.Base(baseId) == null || _state.OwnerOf(baseId) == null)
                return "No such base.";
            weapons = Math.Max(0, Math.Min(1, weapons));
            fuel = Math.Max(0, Math.Min(1, fuel));
            if (weapons >= 1 && fuel >= 1)
                Data.Limits.Remove(baseId);
            else
                Data.Limits[baseId] = new SupplyLimits { SideId = _state.OwnerOf(baseId), Weapons = weapons, Fuel = fuel };
            Revision++;
            _flows.Clear();
            return null;
        }

        // --- Readouts ----------------------------------------------------------------------------------------

        // The lane that supplies a base (its own; an airfield with a port: its port's), its row in the flow; null if none.
        public LaneFlowRow RowOf(BaseDefinition b)
        {
            string sideId = _state.OwnerOf(b.id);
            if (sideId == null)
                return null;
            string to = b.kind == BaseKind.AirBase && b.port != null && _state.OwnerOf(b.port) == sideId ? b.port : b.id;
            return FlowOf(sideId).Rows.FirstOrDefault(r => r.To.id == to);
        }

        public LaneFlowRow RowOf(string laneKey) =>
            _lanes.Network.Lane(laneKey) is SupplyLane lane ? FlowOf(lane.SideId).Rows.FirstOrDefault(r => r.Lane.Key == laneKey) : null;

        // Strain per base (its lane's: 0 with none), per lane, per side.
        public double StrainOfBase(BaseDefinition b) => RowOf(b)?.Strain ?? 0;

        public double StrainOfLane(string laneKey) => RowOf(laneKey)?.Strain ?? 0;

        public double StrainOfSide(string sideId) => FlowOf(sideId).Strain;
    }

    internal enum StrainLevel
    {
        Green,
        Amber,
        Red,
    }

    // A side's flow (LaneFlow.FlowOf): its lanes' rows, its pool, its asks and capacities (t a day) and its strain.
    internal sealed class SideFlow
    {
        public string SideId;
        public readonly List<LaneFlowRow> Rows = new List<LaneFlowRow>();
        public double TonnageT, AskT, CapacityT, Strain;
    }

    // One lane's flow: what its destination lacks (rounds by weapon key, fuel in t; a topsUp lane's with what it passes on), what its depot
    // can give of it (Avail, AvailT in t: what a delivery carries from), its ask a day (min(lack / AskDays, avail); AskT in t a day), the
    // tonnage it needs for that (DemandT = AskT x round trip), its share of the pool, its capacity (t a day), strain and quality (0-100).
    internal sealed class LaneFlowRow
    {
        public SupplyLane Lane;
        public BaseDefinition From, To;
        public SupplyPriority Priority;
        public readonly Dictionary<string, double> Lack = new Dictionary<string, double>();
        public double LackShipFuelT, LackJetFuelT;
        // ((Rework F3b) A trunk's: what fills its fleet base to its storage, SupplyChain.HubShare x its full stock (LaneFlow.PassOnTrunks).)
        public readonly Dictionary<string, double> StoreLack = new Dictionary<string, double>();
        public double StoreShipFuelT, StoreJetFuelT;
        public readonly Dictionary<string, double> Avail = new Dictionary<string, double>();
        public double AvailShipFuelT, AvailJetFuelT, AvailT;
        public readonly Dictionary<string, double> Ask = new Dictionary<string, double>();
        public double AskShipFuelT, AskJetFuelT;
        public double AskT, DemandT, ShareT, CapacityT, Strain, Quality, RoundTripDays;
        // ((Audit L46) What its destination lacks (t), whatever its depot can give, a trunk's storage aside: AskT is capped by that, so a
        // lane whose depot has nothing to spare asks nothing though its base starves.)
        public double LackT;
        // ((Rework F3b) The part of AskT and DemandT for a trunk's storage (StoreLack): served by the pool after every lane's lack.)
        public double AskStoreT, DemandStoreT;
        // (Rework N5) Its depot's output cut by strikes (0-0.75: DepotStrikes), on its capacity and its deliveries.
        public double OutputCut;
    }
}
