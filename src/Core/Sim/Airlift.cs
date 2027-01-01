using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Airlift (0.17: transport flights, C-141B for Blue, Aeroflot Il-62/Il-18 for Red, carrying munitions and
    // troops; they can be intercepted, and the AI uses them too; 0.20: they act like convoys, are
    // only sent when the player orders one, and can resupply lone airfields that aren't ports):
    // - each depot keeps an airlift fleet at its airfield for whichever side holds it, as it keeps its convoys: campaign.json
    //   "airlifts" flights (one by default) of FlightSize transports of its nation's type (convoys "airlifts": the C-141B,
    //   Il-62, Il-18; IsTransport), a squadron of its own (Squadron.AirliftOf, FormFleets), flown only as airlifts and not
    //   shown among the player's squadrons;
    // - the player's fly only when it orders one (Request: the Logistics panel's Airlifts tab, the base screen's Airlift
    //   here), free, to any base of theirs with an airfield, lone airfields too, dangers or not (warned); the enemy AI's
    //   (only if the campaign asks for them, enemyAirlifts: none in Pacific 1985 since 0.22.1) every PlanHours by need (Plan): to its High-priority base most in need within reach, keeping clear of danger
    //   (avoid what can be avoided, escort when the base is critical: no airlift along a way within ThreatNm of an enemy
    //   airfield or enemy aircraft seen lately, nor to a base whose last airlift didn't get through, for SpareHours,
    //   unless the base is critical, a known enemy within CriticalNm, and its fighters can cover the field: Cover);
    // - the load (0.20: no garrisons for now, so no troops: the campaign's are zero): troops for the garrison short of full (TroopsPerT garrison per tonne of payload, from the side's pool:
    //   a daily pool, PoolPerDay up to PoolMax), then the munitions and aviation fuel it lacks (the field's, 0.20: a lone
    //   airfield has no other way to get fuel), the worst short first, as much as the transports take (PayloadT by type),
    //   from what the fleet's depot and its airfield hold beyond their own target; only a load worth the flight
    //   (MinLoadShare of one aircraft's payload), in as many aircraft as it needs; (airlifts also
    //   bring supplies to the port attached to the airbase: what the field and its port lack together, a lift to either
    //   (PortOf, Served), shared out on arrival by what each lacks of each class: Share);
    // - a base is served through its airfield (the base itself, or the airfield whose port it is); in reach means the
    //   round trip within the transports' range, or the way there if the field can refuel them; (airlifts base hop
    //   like rebasing, since in Atlantic 1972 they can't reach Europe in one leg: else
    //   by stops, as a rebase flies (Sim/Rebases' ways: the fewest stops, each leg within a leg of the type, each stop a field of
    //   ours with jet fuel for a full load of the transports, an hour refuelling there), the last leg by the rule above, and home
    //   by stops again: WayTo, Rebases.HopOut, Hop, HopHome; the warning over every leg);
    // - the transports fly as a flight (they can be met and shot down: what arrives is scaled by those left), unload over
    //   the field (no time on the ground is modelled; munitions to the base, fuel to the field), take on only the fuel they
    //   need to get home, and fly home (AirOperations: Unload, then ReturnToBase). A field lost on the way sends them home:
    //   the load goes back into stock where they land; the troops back into the pool;
    // - transports lost are never made good for the player (a lost airlift is bought again,
    //   no automatic regen: a flight more for NewAirliftCost points, BuyAt); an AI depot short of transports gets one
    //   every RefitDays, and four after ReformDays when it has none left (as its convoys re-form). A depot lost:
    //   its transports go to the nearest depot of its side (Rehome), or are lost if none is left.
    internal sealed class Airlift
    {
        public const double PlanHours = 6, TroopsPerT = 0.025, MinLoadShare = 0.5, DefaultPayloadT = 15;
        public const double PoolPerDay = 1, PoolMax = 3, ThreatNm = 150, ThreatSeenHours = 2, CriticalNm = 300, SpareHours = 48;
        public const int MaxAirframes = 4, FlightSize = 4, NewAirliftCost = 80;
        public const double RefitDays = 1, ReformDays = 2;

        // Payload by type (t): what a C-141B, an Il-62 and an Il-18 lift on a long leg.
        private static readonly Dictionary<string, double> Payloads = new Dictionary<string, double>
        {
            ["usaf_c-141b"] = 30,
            ["civ_il-62"] = 23,
            ["civ_il-18"] = 13,
        };

        public static double PayloadT(string unitIni) => Payloads.TryGetValue(unitIni, out double t) ? t : DefaultPayloadT;

        public static bool IsTransport(CampaignDefinition definition, string unitIni) =>
            Payloads.ContainsKey(unitIni) || TransportTypes.GetValue(definition, d => new HashSet<string>(
                d.forces.Where(f => f.airlift).SelectMany(f => f.units).Select(u => ForceDefinition.ParseUnit(u).Unit)
                    .Concat(d.convoys?.airlifts?.Values ?? Enumerable.Empty<string>()))).Contains(unitIni);

        // The types of a campaign's forces flagged "airlift" and of its airlift fleets, by campaign.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CampaignDefinition, HashSet<string>> TransportTypes =
            new System.Runtime.CompilerServices.ConditionalWeakTable<CampaignDefinition, HashSet<string>>();

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Supply _supply;
        private readonly Func<string, SideView> _view;

        // Fighters over a field an airlift flies to by a dangerous way (the enemy AI: CampaignAI.CoverAirlift); false if none
        // can reach it.
        public Func<string, GeoPoint, bool> Cover;

        // (The ways by stops, a rebase's (CampaignSim sets it; none: straight lifts only).)
        public Rebases Rebases;

        public Airlift(CampaignState state, IUnitCatalog catalog, AirOperations air, Supply supply, Func<string, SideView> view)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _supply = supply;
            _view = view;
            air.Unload = Unload;
            air.LandedWithLoad = LandedWithLoad;
            air.CancelledLoad = GiveBack;
            FormFleets();
        }

        // --- The fleets ---------------------------------------------------------------------------------------

        // The airfield a depot's fleet is kept at: its own (the airfield whose port it is, the nearest), null if none.
        public BaseDefinition FieldOfDepot(BaseDefinition depot) =>
            _state.Definition.ColocatedAirfield(depot)
            ?? _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.port == depot.id).OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), _state.Position(depot))).FirstOrDefault();

        public static int FlightsAt(BaseDefinition depot) => depot.airlifts > 0 ? depot.airlifts : 1;

        // The transports an AI depot keeps (made good: Refit): its flights and those bought there (only the player buys;
        // a depot is one only for the side whose it was at the start: CampaignState.AirliftsBought).
        public int Wanted(BaseDefinition depot) => Math.Max(0, FlightSize * (FlightsAt(depot) + (_state.AirliftsBought.TryGetValue(depot.id, out int bought) ? bought : 0)));

        // A side's airlift fleets.
        public IEnumerable<Squadron> FleetsOf(string sideId) => _state.Squadrons.Where(s => s.AirliftOf != null && s.SideId == sideId);

        // A depot's fleet: its squadron at the depot's airfield first (transports of its that landed elsewhere are a
        // squadron of their own until Rehome brings them back).
        public Squadron FleetOf(BaseDefinition depot)
        {
            string field = FieldOfDepot(depot)?.id;
            return _state.Squadrons.Where(s => s.AirliftOf == depot.id && s.SideId == _state.OwnerOf(depot.id)).OrderBy(s => s.BaseId == field ? 0 : 1).FirstOrDefault();
        }

        // A fleet's transports wherever they are.
        private int TransportsOf(BaseDefinition depot, string sideId) =>
            _state.Squadrons.Where(s => s.AirliftOf == depot.id && s.SideId == sideId).Sum(s => s.Airframes.Count);

        // A nation's transport type: its own, else that of the first of its side's nations that has one, else the C-141B.
        private string TransportFor(string sideId, string nation)
        {
            Dictionary<string, string> types = _state.Definition.convoys?.airlifts ?? new Dictionary<string, string>();
            foreach (string n in new[] { nation }.Concat(_state.Definition.Side(sideId)?.nations ?? new List<string>()))
                if (n != null && types.TryGetValue(n, out string unit) && !string.IsNullOrEmpty(unit))
                    return unit;
            return Payloads.Keys.First();
        }

        // Each depot's fleet, once (a new campaign, or an older save: CampaignState.AirliftFleets), with its stores at the
        // field (as the campaign's aircraft at the start); an older save's transport squadrons (campaign.json "airlift"
        // forces: the C-141Bs at Atsugi, Aeroflot at Knevichi) folded in (FoldOld).
        public void FormFleets()
        {
            if (_state.AirliftFleets)
                return;
            _state.AirliftFleets = true;
            FoldOld();
            foreach (BaseDefinition depot in _state.Definition.bases.Where(_state.IsDepot))
                if (EnemyAirlifts || _state.IsPlayerSide(_state.OwnerOf(depot.id)))
                    FormFleet(depot, _state.OwnerOf(depot.id), Wanted(depot), stock: true);
        }

        // (0.22.1: the red Il airlift confused players, so it is off for now) Unless the
        // campaign says so (CampaignDefinition.enemyAirlifts), the enemy AI flies no airlifts: no fleets at its depots in a new
        // campaign, none planned nor made good (Update). An older save's enemy fleets stay parked at their fields; one already in
        // the air finishes its airlift.
        private bool EnemyAirlifts => _state.Definition.enemyAirlifts;

        // Squadrons of transports only that are no fleet's (an older save's): gone, their stores off their field's target,
        // once none of theirs is in the air or arming (one flying at the load folds in once it is home: Update).
        private void FoldOld()
        {
            foreach (Squadron old in _state.Squadrons.Where(s => s.AirliftOf == null && s.Airframes.Count > 0 && s.Airframes.All(a => IsTransport(_state.Definition, a.UnitIni))).ToList())
            {
                if (Flying(old))
                    continue;
                if (_state.OwnerOf(old.BaseId) == old.SideId)
                    foreach (var type in old.Airframes.GroupBy(a => a.UnitIni))
                        Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(type.Key), type.Count(), old.BaseId);
                _state.Squadrons.Remove(old);
            }
        }

        private bool Flying(Squadron squadron) =>
            _state.Flights.Any(f => f.SquadronId == squadron.Id) || _state.PendingFlights.Any(p => p.SquadronId == squadron.Id);

        // A depot's fleet with `count` transports more (a new squadron if it has none at the field), their stores on the
        // field's target, and on its stock too when `stock` (formed at the start, or bought; not when lost ones are made
        // good: each loss would leave their stores spare). Null if the depot has no airfield of the side's.
        private Squadron FormFleet(BaseDefinition depot, string sideId, int count, bool stock)
        {
            BaseDefinition field = FieldOfDepot(depot);
            if (field == null || _state.OwnerOf(field.id) != sideId)
                return null;
            Squadron fleet = FleetOf(depot);
            if (fleet == null || fleet.BaseId != field.id)
            {
                fleet = new Squadron { Id = _state.NextId(), Name = $"{depot.name} Airlift", SideId = sideId, BaseId = field.id, AirliftOf = depot.id };
                _state.Squadrons.Add(fleet);
            }
            string unit = TransportFor(sideId, _state.NationOf(sideId, depot.nation));
            for (int i = 0; i < count; i++)
                fleet.Airframes.Add(new Airframe { Id = _state.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
            AircraftSpec aircraft = _catalog.Aircraft(unit);
            Logistics.AddAircraftStores(Logistics.TargetFor(_state, field.id), _catalog, aircraft, count);
            if (stock)
                Logistics.AddAircraftStores(_state.StockOf(field.id), _catalog, aircraft, count);
            return fleet;
        }

        // A flight more at a depot of ours, bought now (ready at once), one of its fleet for good. Null, or why not.
        internal Action ChangedStores;

        public string BuyAt(string sideId, BaseDefinition depot)
        {
            if (!_state.IsDepot(depot) || _state.OwnerOf(depot.id) != sideId)
                return $"{depot.name} is not a depot of ours.";
            if (FieldOfDepot(depot) is not BaseDefinition field || _state.OwnerOf(field.id) != sideId)
                return $"{depot.name} has no airfield of ours for transports.";
            if (_state.PointsOf(sideId) < NewAirliftCost)
                return $"Not enough points: {NewAirliftCost} needed.";
            _state.Points[sideId] = _state.PointsOf(sideId) - NewAirliftCost;
            _state.AirliftsBought[depot.id] = (_state.AirliftsBought.TryGetValue(depot.id, out int bought) ? bought : 0) + 1;
            FieldLimits.Arriving(_state, _catalog, sideId, field, FlightSize);
            FormFleet(depot, sideId, FlightSize, stock: true);
            ChangedStores?.Invoke();
            _state.Tell(sideId, $"An airlift flight of {FlightSize} transports joins {depot.name}'s airlift at {field.name}, bought for {NewAirliftCost} points.",
                MessageKind.Supply, MessageLevel.Notice, _state.Position(field));
            return null;
        }

        // The AI's depots short of transports (counting those in the air) get one every RefitDays at their field, and
        // four after ReformDays when they have none left. Never the player's (it buys a flight: BuyAt).
        private void Refit()
        {
            foreach (BaseDefinition depot in _state.Definition.bases.Where(_state.IsDepot))
            {
                string sideId = _state.OwnerOf(depot.id);
                int have = TransportsOf(depot, sideId), wanted = Wanted(depot);
                if (have >= wanted || _state.IsPlayerSide(sideId))
                {
                    _state.AirliftsDue.Remove(depot.id);
                    continue;
                }
                double days = have == 0 ? ReformDays : RefitDays;
                if (!_state.AirliftsDue.TryGetValue(depot.id, out DateTime due))
                {
                    _state.AirliftsDue[depot.id] = _state.Now.AddDays(days);
                    continue;
                }
                if (_state.Now < due)
                    continue;
                _state.AirliftsDue[depot.id] = _state.Now.AddDays(days);
                if (FormFleet(depot, sideId, have == 0 ? Math.Min(FlightSize, wanted) : 1, stock: false) is Squadron made && TransportsOf(depot, sideId) >= wanted)
                    _state.Tell(sideId, $"{made.Name} is back to full strength.", MessageKind.Supply, MessageLevel.Routine, _state.Position(_state.Base(made.BaseId)));
            }
        }

        // Once none of its transports is flying, a fleet's squadron away from its depot's airfield goes back to it (its
        // transports landed elsewhere: their field lost on the way home), into its fleet there; one whose depot is no
        // longer its side's (taken, or no depot any more) goes to the nearest depot of its side with an airfield of its,
        // into its fleet if it has one; none: lost. Their stores' target (left at the depot's field when they land
        // elsewhere: AirOperations.Land) moves with them to another depot.
        private void Rehome()
        {
            foreach (Squadron fleet in _state.Squadrons.Where(s => s.AirliftOf != null).ToList())
            {
                BaseDefinition depot = _state.Base(fleet.AirliftOf);
                BaseDefinition field = depot != null ? FieldOfDepot(depot) : null;
                bool held = depot != null && _state.IsDepot(depot) && _state.OwnerOf(depot.id) == fleet.SideId && field != null && _state.OwnerOf(field.id) == fleet.SideId;
                if (held && fleet.BaseId == field.id || Flying(fleet))
                    continue;
                GeoPoint at = _state.Position(_state.Base(fleet.BaseId));
                BaseDefinition home = held ? depot : _state.Definition.bases
                    .Where(d => _state.IsDepot(d) && _state.OwnerOf(d.id) == fleet.SideId && d.id != fleet.AirliftOf && FieldOfDepot(d) is BaseDefinition f && _state.OwnerOf(f.id) == fleet.SideId)
                    .OrderBy(d => GeoPoint.DistanceNm(_state.Position(d), at)).FirstOrDefault();
                // (Their stores' target: at the depot's field while it is held (left there by Land); else where they are, moved
                // with them when their field fell: Invasions.)
                string from = field != null && _state.OwnerOf(field.id) == fleet.SideId ? field.id : fleet.BaseId;
                bool ours = _state.OwnerOf(from) == fleet.SideId;
                if (home == null)
                {
                    if (ours)
                        foreach (var type in fleet.Airframes.GroupBy(a => a.UnitIni))
                            Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(type.Key), type.Count(), from);
                    _state.Squadrons.Remove(fleet);
                    if (fleet.Airframes.Count > 0)
                        _state.Tell(fleet.SideId, $"{fleet.Name}: no depot of ours left to keep it; its transports are lost.", MessageKind.Supply, MessageLevel.Notice, at);
                    continue;
                }
                string to = FieldOfDepot(home).id;
                foreach (var type in fleet.Airframes.GroupBy(a => a.UnitIni).Where(_ => from != to))
                {
                    AircraftSpec aircraft = _catalog.Aircraft(type.Key);
                    if (ours)
                        Logistics.MoveAircraftStores(_state, _catalog, aircraft, type.Count(), from, to);
                    else
                        Logistics.AddAircraftStores(Logistics.TargetFor(_state, to), _catalog, aircraft, type.Count());
                }
                if (fleet.BaseId != to)
                    FieldLimits.Arriving(_state, _catalog, fleet.SideId, _state.Base(to), fleet.Airframes.Count);
                Squadron there = _state.Squadrons.FirstOrDefault(s => s != fleet && s.AirliftOf == home.id && s.SideId == fleet.SideId && s.BaseId == to);
                if (there != null)
                {
                    there.Airframes.AddRange(fleet.Airframes);
                    _state.Squadrons.Remove(fleet);
                    _state.Tell(fleet.SideId, home == depot ? $"{there.Name}: {fleet.Airframes.Count} transports back at {_state.Base(to).name}." : $"{fleet.Name}: {fleet.Airframes.Count} transports join {there.Name} at {_state.Base(to).name}.", MessageKind.Supply, MessageLevel.Routine, _state.Position(_state.Base(to)));
                    continue;
                }
                fleet.AirliftOf = home.id;
                fleet.BaseId = to;
                fleet.Name = $"{home.name} Airlift";
                _state.Tell(fleet.SideId, $"{fleet.Name}: its transports now kept at {_state.Base(to).name}.", MessageKind.Supply, MessageLevel.Routine, _state.Position(_state.Base(to)));
            }
        }

        public void Update()
        {
            Track();
            // A field lost on the way: home, the load still aboard.
            foreach (Flight flight in _state.Flights.Where(f => f.Airlift != null && !f.Returning && _state.OwnerOf(f.Airlift.FieldId) != f.SideId).ToList())
            {
                string why = $"{_state.Base(flight.Airlift.FieldId).name} lost";
                // (On its way by stops: home by stops from where it is, Rebases.HomeByStops.)
                if (flight.Hops != null && Rebases != null)
                    Rebases.HomeByStops(flight, why, flight.Hops.AtStopId);
                else
                    _air.ReturnToBase(flight, why);
            }
            FoldOld();
            Rehome();
            if (EnemyAirlifts)
                Refit();
            if (_state.AirliftPlannedAt != default && (_state.Now - _state.AirliftPlannedAt).TotalHours < PlanHours)
                return;
            _state.AirliftPlannedAt = _state.Now;
            Pool();
            if (EnemyAirlifts)
                foreach (SideDefinition side in _state.Definition.sides.Where(s => !_state.IsPlayerSide(s.id)))
                    Plan(side.id);
        }

        // The troop pools grow PoolPerDay, up to PoolMax (full at the start).
        private void Pool()
        {
            double days = _state.AirliftPooledAt == default ? 0 : Math.Max(0, (_state.Now - _state.AirliftPooledAt).TotalDays);
            _state.AirliftPooledAt = _state.Now;
            foreach (SideDefinition side in _state.Definition.sides)
                _state.AirliftTroops[side.id] = Math.Min(PoolMax, TroopsPool(side.id) + days * PoolPerDay);
        }

        // (Full at the start.)
        public double TroopsPool(string sideId) => _state.AirliftTroops.TryGetValue(sideId, out double t) ? t : PoolMax;

        // The transport flights with their load in the air: one gone with it (shot down, out of fuel, or landed without
        // delivering) spares its base for SpareHours (as does one delivering with losses: Unload).
        private void Track()
        {
            foreach (Flight flight in _state.Flights.Where(f => f.Airlift != null && !_state.AirliftAirborne.ContainsKey(f.Id)))
                _state.AirliftAirborne[flight.Id] = $"{flight.SideId}:{flight.Airlift.ToBaseId}";
            foreach (var entry in _state.AirliftAirborne.ToList())
            {
                Flight flight = _state.Flights.FirstOrDefault(f => f.Id == entry.Key);
                if (flight?.Airlift != null)
                    continue;
                _state.AirliftAirborne.Remove(entry.Key);
                if (flight == null)
                    _state.AirliftSpared[entry.Value] = _state.Now.AddHours(SpareHours);
            }
        }

        private bool Spared(string sideId, BaseDefinition b) =>
            _state.AirliftSpared.TryGetValue($"{sideId}:{b.id}", out DateTime until) && _state.Now < until;

        // --- Planning -------------------------------------------------------------------------------------

        // A fleet's ready transports of one type.
        private sealed class Lift
        {
            public Squadron Squadron;
            public string UnitIni;
            public int Ready;
            // (Its ways by stops to every field, worked out once a planning or listing at the first lift beyond one
            // leg (Rebases.HopsFrom: these Lifts are made anew by each).)
            public Func<BaseDefinition, List<BaseDefinition>> Ways;
        }

        // The side's fleets at home with ready transports (a fleet flies as many airlifts at a time as its ready transports
        // make: a flight bought at a depot is one more).
        private IEnumerable<Lift> Lifts(string sideId) =>
            FleetsOf(sideId).Where(s => _state.OwnerOf(s.BaseId) == sideId)
                .SelectMany(s => s.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni)
                    .Select(g => new Lift { Squadron = s, UnitIni = g.Key, Ready = g.Count() }));

        // The side has transports (any, ready or not).
        public bool HasTransports(string sideId) => FleetsOf(sideId).Any(s => s.Airframes.Count > 0);

        // An airlift of that fleet on the ground arming or in the air with its load.
        public bool Busy(Squadron fleet) =>
            _state.Flights.Any(f => f.SquadronId == fleet.Id && f.Airlift != null) || _state.PendingFlights.Any(p => p.SquadronId == fleet.Id && p.Airlift != null);

        // The enemy AI's airlifts, by need.
        private void Plan(string sideId)
        {
            SideView view = null;
            foreach (Lift lift in Lifts(sideId).ToList())
            {
                view ??= _view(sideId);
                GeoPoint home = _state.Position(_state.Base(lift.Squadron.BaseId));
                var wanted = _state.Definition.bases
                    .Where(b => _state.OwnerOf(b.id) == sideId && _state.PriorityOf(b.id) == SupplyPriority.High && !Inbound(b) && !Home(lift, b))
                    .Select(b => (Base: b, Field: FieldOf(b, sideId), Troops: TroopsWanted(b)))
                    // (None through a field an airlift is already on its way to: one lift serves the field and its port.)
                    .Where(w => w.Field != null && !InboundField(w.Field) &&(w.Troops > 0 && TroopsPool(sideId) > 0 || Short(w.Base, w.Field)) && CanReach(lift, w.Field))
                    .OrderByDescending(w => w.Troops / Math.Max(1, Invasions.FullGarrison(_state.Definition, w.Base)))
                    .ThenBy(w => GeoPoint.DistanceNm(home, _state.Position(w.Field)))
                    .ToList();
                foreach (var w in wanted)
                {
                    // Danger: it flies on only to a critical base (a spared one only while its garrison is below half), and
                    // only with fighters over the field.
                    // (Over every leg of its way by stops.)
                    List<BaseDefinition> stops = WayTo(lift, w.Field);
                    bool spared = Spared(sideId, w.Base), covered = spared || Danger(view, Legs(lift, w.Field, stops)) != null;
                    if (covered && !(Critical(view, w.Base) && (!spared || _state.GarrisonOf(w.Base.id) < 0.5 * Invasions.FullGarrison(_state.Definition, w.Base))))
                        continue;
                    if (Send(lift, w.Base, w.Field, stops, manual: false, always: false, out PendingFlight pending) != null)
                        continue;
                    if (covered && Cover?.Invoke(sideId, _state.Position(w.Field)) != true)
                    {
                        // (No fighters can cover it: not this one; its load back where it was.)
                        _air.Cancel(pending);
                        continue;
                    }
                    pending.Airlift.Covered = covered;
                    Announce(pending);
                    break;
                }
            }
        }

        // An airlift to `to` (the player's order: any base of theirs with an airfield, whatever it lacks): from the nearest
        // fleet in reach with ready transports. Null when it is on its way (a warning if the way is dangerous, `warning`),
        // else why not.
        public string Request(string sideId, BaseDefinition to, out string warning)
        {
            warning = null;
            if (_state.OwnerOf(to.id) != sideId)
                return $"{to.name} isn't ours.";
            BaseDefinition field = FieldOf(to, sideId);
            if (field == null)
                return $"{to.name} has no airfield to fly to.";
            if (Inbound(to))
                return $"An airlift is already on its way to {to.name}.";
            if ((TroopsWanted(to) <= 0 || TroopsPool(sideId) <= 0) && Lacks(to, field, always: true).IsEmpty)
                return $"{to.name} lacks nothing an airlift can bring (weapons or aviation fuel).";
            if (!HasTransports(sideId))
                return "We have no airlift transports.";
            List<Lift> ready = Lifts(sideId).ToList();
            if (ready.Count == 0)
                return "No airlift ready (in the air, arming, or refitting).";
            List<Lift> lifts = ready.Where(l => !Home(l, to)).ToList();
            if (lifts.Count == 0)
                return $"Our ready airlift is based at {to.name}: nothing to fly.";
            GeoPoint at = _state.Position(field);
            Lift lift = lifts.Where(l => CanReach(l, field)).OrderBy(l => GeoPoint.DistanceNm(_state.Position(_state.Base(l.Squadron.BaseId)), at)).FirstOrDefault();
            if (lift == null)
                return $"{to.name} is out of reach of our ready airlifts.";
            List<BaseDefinition> stops = WayTo(lift, field);
            string refused = Send(lift, to, field, stops, manual: true, always: true, out PendingFlight pending);
            if (refused != null)
                return refused;
            // (Over every leg of its way by stops.)
            string threat = Danger(_view(sideId), Legs(lift, field, stops));
            if (threat != null)
                warning = $"Unescorted, the transports pass {threat}.";
            Announce(pending, _state.Command?.HumanOnly == true ? warning : null);
            return null;
        }

        // Where an airlift could be sent now: the player's bases with an airfield that lack a load worth flying (MinLoadShare
        // of a transport's: troops from the pool, and what the fleet that would fly has spare of the munitions and fuel
        // they lack), with what they lack, the fleet (the nearest in reach with ready transports; null: none, and the load
        // counted as all they lack) and a danger on the way, if any (for the Airlifts tab). The depots and the airfields
        // that serve them left out (an airfield serving a port is served with it, unless another is nearer the port).
        // (And the stops of its way (empty: straight there; null with no fleet), the danger over every leg.)
        public List<(BaseDefinition Base, BaseDefinition Field, Squadron From, string Lack, string Danger, List<BaseDefinition> Stops)> Destinations(string sideId)
        {
            var list = new List<(BaseDefinition, BaseDefinition, Squadron, string, string, List<BaseDefinition>)>();
            List<Lift> lifts = Lifts(sideId).ToList();
            SideView view = null;
            foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == sideId && !_state.IsDepot(b)))
            {
                if (b.kind == BaseKind.AirBase && b.port != null && _state.OwnerOf(b.port) == sideId && FieldOf(_state.Base(b.port), sideId) == b)
                    continue;
                BaseDefinition field = FieldOf(b, sideId);
                if (field == null || Inbound(b))
                    continue;
                double troops = Math.Min(TroopsWanted(b), TroopsPool(sideId));
                BaseStock lack = Lacks(b, field, always: true);
                if (troops <= 0.01 && lack.IsEmpty)
                    continue;
                Lift lift = lifts.Where(l => !Home(l, b) && CanReach(l, field)).OrderBy(l => GeoPoint.DistanceNm(_state.Position(_state.Base(l.Squadron.BaseId)), _state.Position(field))).FirstOrDefault();
                double payloadT = lift != null ? PayloadT(lift.UnitIni) : DefaultPayloadT, cargoT = _supply.TonsOf(lack);
                if (lift != null)
                {
                    // (As Send: the room the troops leave.)
                    int count = Math.Min(lift.Ready, MaxAirframes);
                    int troopAircraft = troops > 0.01 ? Math.Min(count, (int)Math.Ceiling(troops / (payloadT * TroopsPerT) - 0.01)) : 0;
                    var probe = new AirliftLoad { ToBaseId = b.id, FieldId = field.id };
                    Fill(lift.Squadron, lack, (count - troopAircraft) * payloadT, probe);
                    cargoT = _supply.TonsOf(probe.Cargo);
                }
                if (troops / TroopsPerT + cargoT < MinLoadShare * payloadT)
                    continue;
                string danger = null;
                List<BaseDefinition> stops = null;
                if (lift != null)
                {
                    view ??= _view(sideId);
                    stops = WayTo(lift, field);
                    danger = Danger(view, Legs(lift, field, stops));
                }
                var parts = new List<string>();
                if (troops > 0.01)
                    parts.Add($"{troops:0.#} garrison");
                var munitions = new BaseStock();
                foreach (var entry in lack.Ammo)
                    munitions.Add(entry.Key, entry.Value);
                double munitionsT = _supply.TonsOf(munitions);
                if (munitionsT >= 0.5)
                    parts.Add($"{munitionsT:0} t of munitions");
                if (lack.JetFuelT >= 0.5)
                    parts.Add($"{lack.JetFuelT:0} t of aviation fuel");
                list.Add((b, field, lift?.Squadron, string.Join(", ", parts), danger, stops));
            }
            return list;
        }

        // An airlift on its way to the base (arming or in the air).
        public bool Inbound(BaseDefinition b) =>
            _state.Flights.Any(f => f.Airlift?.ToBaseId == b.id) || _state.PendingFlights.Any(p => p.Airlift?.ToBaseId == b.id);

        // The transports' own base (or the place it serves): nothing to fly there.
        private bool Home(Lift lift, BaseDefinition b) =>
            b.id == lift.Squadron.BaseId || _state.Base(lift.Squadron.BaseId).port == b.id;

        // The airfield a base is served through: the base itself if it is one, else the side's airfield whose port it
        // is (the nearest); null if none.
        public BaseDefinition FieldOf(BaseDefinition b, string sideId)
        {
            if (b.kind == BaseKind.AirBase)
                return b;
            return _state.Definition.bases.Where(a => a.kind == BaseKind.AirBase && a.port == b.id && _state.OwnerOf(a.id) == sideId)
                .OrderBy(a => GeoPoint.DistanceNm(_state.Position(a), _state.Position(b))).FirstOrDefault();
        }

        // In reach: the round trip within range (and reserve), or the way there if the field has the fuel to refuel them.
        // (Or by stops: WayTo.)
        private bool CanReach(Lift lift, BaseDefinition field) => WayTo(lift, field) != null;

        private static readonly List<BaseDefinition> Straight = new List<BaseDefinition>();

        // How it reaches the field: straight there (no stops) when the leg from its field does (LegOk); (airlifts base hop like rebasing,
        // since in Atlantic 1972 they can't reach Europe in one leg: else by stops, as a
        // rebase flies (Rebases.HopsFrom: each leg within a leg of the type's fuel load, each stop a field of ours open, with jet fuel for a full
        // load of the transports; by a last stop from which the round trip fits when there is one, Rebases.LiftWay), its last
        // leg by the same rule as a straight lift's, home by stops again: its stops. Null: out of reach.
        private List<BaseDefinition> WayTo(Lift lift, BaseDefinition field)
        {
            if (LegOk(lift, _state.Position(_state.Base(lift.Squadron.BaseId)), field))
                return Straight;
            if (Rebases == null)
                return null;
            lift.Ways ??= Rebases.HopsFrom(lift.Squadron.SideId, lift.Squadron.BaseId, lift.UnitIni, Math.Min(lift.Ready, MaxAirframes));
            List<BaseDefinition> stops = lift.Ways(field);
            if (stops == null || stops.Count == 0)
                return null;
            return LegOk(lift, _state.Position(stops[stops.Count - 1]), field) ? stops : null;
        }

        // A leg from `from` to the field, there and back: within range (and reserve), or there if the field has the fuel to refuel them.
        private bool LegOk(Lift lift, GeoPoint from, BaseDefinition field)
        {
            AircraftSpec aircraft = _catalog.Aircraft(lift.UnitIni);
            LoadoutSpec loadout = aircraft.Loadouts.First();
            double range = aircraft.RangeNm(loadout), reserve = AirOperations.ReserveFraction * range;
            double nm = GeoPoint.DistanceNm(from, _state.Position(field));
            if (2 * nm + reserve <= range)
                return true;
            // (Fuel for the way home: what the way there burnt, less what is left over the reserve.)
            double refuelT = Math.Min(lift.Ready, MaxAirframes) * loadout.FuelKg / 1000 * (2 * nm + reserve - range) / range;
            return nm + reserve <= range && _state.StockOf(field.id).JetFuelT >= refuelT;
        }

        // Its way's legs, from its field through the stops to the field it serves (the warning's: Danger).
        private List<(GeoPoint From, GeoPoint To)> Legs(Lift lift, BaseDefinition field, List<BaseDefinition> stops)
        {
            var legs = new List<(GeoPoint From, GeoPoint To)>();
            GeoPoint at = _state.Position(_state.Base(lift.Squadron.BaseId));
            foreach (BaseDefinition next in (stops ?? Straight).Append(field))
            {
                legs.Add((at, _state.Position(next)));
                at = _state.Position(next);
            }
            return legs;
        }

        // (Sim/Rebases: its list's warning, the same rule over a rebase's legs.)
        public SideView View(string sideId) => _view(sideId);

        public string Danger(SideView view, IEnumerable<(GeoPoint From, GeoPoint To)> legs) =>
            legs.Select(leg => Threatened(view, leg.From, leg.To)).FirstOrDefault(danger => danger != null);

        // Where the way from `from` to `to` passes within ThreatNm of danger the side knows of: an enemy airfield, or
        // enemy aircraft seen within ThreatSeenHours; null if nowhere (else what, for the player's warning).
        private string Threatened(SideView view, GeoPoint from, GeoPoint to)
        {
            double nm = GeoPoint.DistanceNm(from, to), bearing = GeoPoint.BearingDeg(from, to);
            var way = new List<GeoPoint>();
            for (double d = 0; d < nm; d += ThreatNm / 3)
                way.Add(GeoPoint.Offset(from, bearing, d));
            way.Add(to);
            bool Near(GeoPoint p) => way.Any(w => GeoPoint.DistanceNm(w, p) <= ThreatNm);
            BaseDefinition field = _state.Definition.bases.FirstOrDefault(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) != null
                                                                              && _state.OwnerOf(b.id) != view.SideId && Near(_state.Position(b)));
            if (field != null)
                return $"near {field.name} (an enemy airfield)";
            KnownEnemy air = view.Enemies.FirstOrDefault(e => e.Kind == ContactKind.Air && (_state.Now - e.Seen).TotalHours <= ThreatSeenHours && Near(e.Position));
            return air != null ? "near enemy aircraft seen lately" : null;
        }

        // A base with a known enemy within CriticalNm.
        private bool Critical(SideView view, BaseDefinition b) =>
            view.Enemies.Any(e => GeoPoint.DistanceNm(e.Position, _state.Position(b)) <= CriticalNm);

        // Garrison the base lacks.
        private double TroopsWanted(BaseDefinition b) =>
            Math.Max(0, Invasions.FullGarrison(_state.Definition, b) - _state.GarrisonOf(b.id));

        // The field short of aviation fuel: under half its target. (The aviation fuel already on its way to it counted,
        // InboundJet; a port's counted at its field.)
        private bool FuelShort(BaseDefinition field) => _state.StockOf(field.id).JetFuelT + InboundJet(field) < 0.5 * _state.TargetOf(field.id).JetFuelT;

        // ((So the AI never flies two lifts for one shortage) An airlift on its way to (or arming for) the field, whichever base
        // of its it serves (AirliftLoad.FieldId: the field or its port, PortOf), and the aviation fuel those carry.
        private bool InboundField(BaseDefinition field) =>
            _state.Flights.Any(f => f.Airlift?.FieldId == field.id) || _state.PendingFlights.Any(p => p.Airlift?.FieldId == field.id);

        private double InboundJet(BaseDefinition field) =>
            _state.Flights.Where(f => f.Airlift?.FieldId == field.id).Sum(f => f.Airlift.Cargo.JetFuelT)
            + _state.PendingFlights.Where(p => p.Airlift?.FieldId == field.id).Sum(p => p.Airlift.Cargo.JetFuelT);

        // ((Airlifts also bring supplies to the port attached to the airbase) The port a lift
        // through `field` supplies besides the field: the base itself when it is a port (`field` its airfield), else the field's own port;
        // either held by the field's side. Null: a lone airfield (or its port not ours).
        public BaseDefinition PortOf(BaseDefinition to, BaseDefinition field)
        {
            BaseDefinition port = to.kind != BaseKind.AirBase ? to : field.port != null ? _state.Base(field.port) : null;
            return port != null && port != field && _state.OwnerOf(port.id) == _state.OwnerOf(field.id) ? port : null;
        }

        // The base whose needs a lift through `field` serves (Supply.Holdings: a port with its airfields, counting what is on its way): the
        // port (PortOf), else the lone airfield. (Before 1.0.3, a lift to an airfield with a port served the airfield alone.)
        private BaseDefinition Served(BaseDefinition to, BaseDefinition field) => PortOf(to, field) ?? to;

        // Short of a weapon (Supply.WeaponShort) or of aviation fuel, the field or its port (the AI's reason to fly).
        private bool Short(BaseDefinition to, BaseDefinition field) =>
            _supply.WeaponShort(Served(to, field)) || FuelShort(field) || PortOf(to, field) is BaseDefinition port && FuelShort(port);

        // What a base lacks that an airlift brings: its munitions (when one is short; `always`: whatever it lacks) and its
        // field's aviation fuel (0.20: a lone airfield's only way to get it).
        // ((Airlifts also bring supplies to the port attached to the airbase) The field's and its
        // port's together (Served: the port and its airfields' munitions; the field's aviation fuel and the port's own), shared out on
        // arrival by what each lacks (Unload).)
        private BaseStock Lacks(BaseDefinition b, BaseDefinition field, bool always)
        {
            var lack = new BaseStock();
            BaseDefinition port = PortOf(b, field), served = port ?? b;
            if (always || _supply.WeaponShort(served))
            {
                BaseStock shortfall = _supply.Shortfall(served, always: true);
                foreach (var entry in shortfall.Ammo.Where(e => e.Value > 0))
                    lack.Add(entry.Key, entry.Value);
            }
            // (Less the aviation fuel already on its way there, InboundJet.)
            if (always || FuelShort(field) || port != null && FuelShort(port))
                lack.JetFuelT = Math.Max(0, JetLack(field) + (port != null ? JetLack(port) : 0) - InboundJet(field));
            return lack;
        }

        private double JetLack(BaseDefinition b) => Math.Max(0, _state.TargetOf(b.id).JetFuelT - _state.StockOf(b.id).JetFuelT);

        // Troops first (the aircraft they need, from the side's pool), then munitions and aviation fuel, the worst short
        // first, as much as the other aircraft take, from the fleet's depot and its airfield beyond their own target; as
        // many aircraft as the load needs, only for a load worth it. Taken from the stocks and the pool once the aircraft
        // are arming (`pending`; told by Announce). Null when they are, else why not.
        // (`stops`: its way's, WayTo; noted on the load, AirliftLoad.Stops.)
        private string Send(Lift lift, BaseDefinition to, BaseDefinition field, List<BaseDefinition> stops, bool manual, bool always, out PendingFlight pending)
        {
            pending = null;
            Squadron squadron = lift.Squadron;
            string sideId = squadron.SideId;
            // (0.24.1, B1) No airlift takes off from a field whose runway is out; nothing is drawn for it.
            if (BaseStrikes.RunwayOutText(_state, squadron.BaseId) is string runwayOut)
                return $"{_state.Base(squadron.BaseId).name}: {runwayOut}.";
            double payloadT = PayloadT(lift.UnitIni), troopsEach = payloadT * TroopsPerT;
            int count = Math.Min(lift.Ready, MaxAirframes);
            double troops = Math.Min(TroopsWanted(to), TroopsPool(sideId));
            int troopAircraft = troops > 0.01 ? Math.Min(count, (int)Math.Ceiling(troops / troopsEach - 0.01)) : 0;
            var load = new AirliftLoad { ToBaseId = to.id, FieldId = field.id, Troops = Math.Min(troops, troopAircraft * troopsEach), Manual = manual };
            double roomT = (count - troopAircraft) * payloadT;
            if (roomT > 0)
                Fill(squadron, Lacks(to, field, always), roomT, load);
            double cargoT = _supply.TonsOf(load.Cargo);
            if (cargoT + load.Troops / TroopsPerT < MinLoadShare * payloadT)
                return manual ? $"Too little to fly to {to.name}: less than half a transport's load (troops it lacks from the pool: {troops:0.#}; its missing weapons and fuel spare at {_state.Base(squadron.BaseId).name} and its depot: {cargoT:0} t)."
                    : "Nothing worth flying.";
            load.Airframes = Math.Max(1, Math.Min(count, troopAircraft + (int)Math.Ceiling(cargoT / payloadT - 0.01)));
            LoadoutSpec loadout = _catalog.Aircraft(lift.UnitIni).Loadouts.First();
            pending = _air.Prepare(squadron, lift.UnitIni, loadout.Name, load.Airframes, Callsigns.Transport(_state, sideId), launchWhenReady: true, out string refused);
            if (pending == null)
                return refused;
            foreach (var from in load.From)
            {
                BaseStock stock = _state.StockOf(from.Key);
                foreach (var entry in from.Value.Ammo)
                    stock.Add(entry.Key, -entry.Value);
                stock.JetFuelT -= from.Value.JetFuelT;
            }
            _state.AirliftTroops[sideId] = TroopsPool(sideId) - load.Troops;
            load.Stops.AddRange((stops ?? Straight).Select(s => s.id));
            pending.Airlift = load;
            return null;
        }

        private void Announce(PendingFlight pending, string warning = null)
        {
            AirliftLoad load = pending.Airlift;
            Squadron squadron = _state.Squadron(pending.SquadronId);
            if (squadron == null)
                return;
            BaseDefinition to = _state.Base(load.ToBaseId);
            // (By stops: "... to RAF Mildenhall via Bermuda, Lajes Field", as a rebase's way is told, Rebases.WayText.)
            _state.Tell(squadron.SideId, $"Airlift: {pending.Callsign} ({load.Airframes} {_catalog.DisplayName(pending.UnitIni)}) takes {Describe(load)} from {_state.Base(squadron.BaseId).name} to {to.name}"
                                         + (load.Stops.Count > 0 ? " via " + string.Join(", ", load.Stops.Select(s => _state.Base(s).name)) : "")
                                         + (load.Covered ? ", fighters over its field." : ".") + (warning == null ? "" : " " + warning),
                MessageKind.Supply, load.Manual ? MessageLevel.Notice : MessageLevel.Routine, _state.Position(to));
        }

        // Munitions and aviation fuel into the load, the worst short first (the largest share of the target missing), each as
        // much as the room left and the spare at the fleet's field and its depot allow (noted by where it comes from: taken
        // once the aircraft are arming).
        private void Fill(Squadron squadron, BaseStock lack, double roomT, AirliftLoad load)
        {
            // (The field's and its port's: Served, PortOf.)
            BaseDefinition fieldBase = _state.Base(load.FieldId), port = PortOf(_state.Base(load.ToBaseId), fieldBase);
            BaseStock target = _supply.TargetWithAirfields(port ?? _state.Base(load.ToBaseId));
            double fuelTarget = _state.TargetOf(load.FieldId).JetFuelT + (port != null ? _state.TargetOf(port.id).JetFuelT : 0);
            var spare = Sources(squadron).ToDictionary(id => id, id =>
            {
                BaseStock stock = _state.StockOf(id), own = _state.TargetOf(id);
                var s = new BaseStock { JetFuelT = Math.Max(0, stock.JetFuelT - own.JetFuelT) };
                foreach (var entry in stock.Ammo)
                    s.Add(entry.Key, Math.Max(0, entry.Value - own.AmmoOf(entry.Key)));
                return s;
            });
            // (Aviation fuel as one more class, "" here, by the share of its target the field lacks.)
            var wants = lack.Ammo.Where(e => e.Value > 0).Select(e => (Key: e.Key, Share: (double)e.Value / Math.Max(1, target.AmmoOf(e.Key))))
                .Concat(lack.JetFuelT > 0 ? new List<(string Key, double Share)> { ("", lack.JetFuelT / Math.Max(1, fuelTarget)) } : new List<(string Key, double Share)>())
                .OrderByDescending(w => w.Share);
            foreach (var (key, _) in wants)
            {
                if (roomT <= 1e-9)
                    break;
                if (key == "")
                {
                    double want = lack.JetFuelT;
                    foreach (var source in spare)
                    {
                        double t = Math.Min(want, Math.Min(source.Value.JetFuelT, roomT));
                        if (t <= 0)
                            continue;
                        load.Cargo.JetFuelT += t;
                        From(load, source.Key).JetFuelT += t;
                        source.Value.JetFuelT -= t;
                        want -= t;
                        roomT -= t;
                    }
                    continue;
                }
                var one = new BaseStock();
                one.Add(key, 1);
                double eachT = _supply.TonsOf(one);
                int wanted = lack.AmmoOf(key);
                foreach (var source in spare)
                {
                    int n = Math.Min(wanted, Math.Min(source.Value.AmmoOf(key), (int)Math.Floor((roomT + 1e-9) / Math.Max(1e-9, eachT))));
                    if (n <= 0)
                        continue;
                    load.Cargo.Add(key, n);
                    From(load, source.Key).Add(key, n);
                    source.Value.Add(key, -n);
                    wanted -= n;
                    roomT -= n * eachT;
                }
            }
        }

        private static BaseStock From(AirliftLoad load, string baseId) =>
            load.From.TryGetValue(baseId, out BaseStock from) ? from : load.From[baseId] = new BaseStock();

        // The fleet's field and its depot (the port it serves).
        private IEnumerable<string> Sources(Squadron squadron)
        {
            yield return squadron.BaseId;
            string port = _state.Base(squadron.BaseId).port;
            if (port != null && _state.OwnerOf(port) == squadron.SideId)
                yield return port;
        }

        // A cancelled airlift (the flight deck): its munitions and fuel back where they were taken, its troops into the pool.
        private void GiveBack(PendingFlight pending)
        {
            foreach (var from in pending.Airlift.From)
                _state.StockOf(from.Key).Add(from.Value);
            // (Its squadron gone, 0.22: lost with its side's last airfield, the troops with it.)
            if (_state.Squadron(pending.SquadronId)?.SideId is string sideId)
                _state.AirliftTroops[sideId] = Math.Min(PoolMax, TroopsPool(sideId) + pending.Airlift.Troops);
        }

        private string Describe(AirliftLoad load)
        {
            var parts = new List<string>();
            double tons = _supply.TonsOf(load.Cargo) - load.Cargo.JetFuelT;
            if (tons >= 0.5)
                parts.Add($"{tons:0} t of munitions");
            if (load.Cargo.JetFuelT >= 0.5)
                parts.Add($"{load.Cargo.JetFuelT:0} t of aviation fuel");
            if (load.Troops > 0.01)
                parts.Add($"{load.Troops:0.#} garrison");
            return parts.Count == 0 ? "nothing" : string.Join(" and ", parts);
        }

        // --- Arrival --------------------------------------------------------------------------------------

        // A transport flight over the field it serves (AirOperations): the load delivered, scaled by the transports still
        // flying (the munitions into the base's stock, the aviation fuel into its field's, the troops into its garrison, up
        // to full, what is over back into the pool); the transports take on the fuel they need to get home (and the
        // reserve), as far as the field has it. (The munitions and fuel shared between the field and
        // its port by what each lacks: Share.)
        private void Unload(Flight flight)
        {
            AirliftLoad load = flight.Airlift;
            BaseDefinition to = _state.Base(load.ToBaseId);
            double share = load.Airframes == 0 ? 0 : Math.Min(1, (double)flight.Airframes.Count / load.Airframes);
            if (share < 1)
                _state.AirliftSpared[$"{flight.SideId}:{to.id}"] = _state.Now.AddHours(SpareHours);
            var delivered = new AirliftLoad { Troops = load.Troops * share };
            delivered.Cargo.Add(load.Cargo, share);
            string lost = "";
            BaseDefinition fieldBase = _state.Base(load.FieldId);
            BaseStock field = _state.StockOf(load.FieldId);
            // ((Airlifts also bring supplies to the port attached to the airbase) Shared between the
            // field and its port (PortOf; none when the port fell): Share.)
            BaseDefinition port = PortOf(to, fieldBase);
            var (atField, atPort) = Share(delivered.Cargo, fieldBase, port, toField: port == null || to == fieldBase);
            field.Add(atField);
            if (port != null)
                _state.StockOf(port.id).Add(atPort);
            var where = new List<string>();
            if (!atField.IsEmpty)
                where.Add(fieldBase.name);
            if (port != null && !atPort.IsEmpty)
                where.Add(port.name);
            if (_state.OwnerOf(to.id) == flight.SideId)
            {
                double full = Invasions.FullGarrison(_state.Definition, to), garrison = _state.GarrisonOf(to.id);
                double landed = Math.Max(0, Math.Min(delivered.Troops, full - garrison));
                _state.Garrisons[to.id] = garrison + landed;
                _state.AirliftTroops[flight.SideId] = Math.Min(PoolMax, TroopsPool(flight.SideId) + delivered.Troops - landed);
            }
            else
            {
                // (The base fell, its airfield still ours: the munitions stay at the field, the troops go back.)
                _state.AirliftTroops[flight.SideId] = Math.Min(PoolMax, TroopsPool(flight.SideId) + delivered.Troops);
                lost = $" ({to.name} has fallen: the munitions stay at {_state.Base(load.FieldId).name}, the troops fly back)";
            }
            AircraftSpec aircraft = _catalog.Aircraft(flight.UnitIni);
            LoadoutSpec loadout = aircraft.Loadout(flight.LoadoutName);
            Home home = _air.HomeOf(flight);
            // (Come by stops: the fuel for its first leg home, back to its last stop; Rebases.HopHome plans the way home
            // from here on it.)
            double wayNm = flight.Hops != null && load.Stops.Count > 0 ? GeoPoint.DistanceNm(flight.Position, _state.Position(_state.Base(load.Stops[load.Stops.Count - 1])))
                : home != null ? home.DistanceNm(flight.Position) : 0;
            double needNm = wayNm + AirOperations.ReserveNm(flight) - flight.FuelNm;
            if (needNm > 0 && flight.MaxFuelNm > 0)
            {
                double wantT = flight.Airframes.Count * loadout.FuelKg / 1000 * Math.Min(1, needNm / flight.MaxFuelNm);
                double tookT = Math.Min(wantT, Math.Max(0, field.JetFuelT));
                field.JetFuelT -= tookT;
                flight.FuelNm += needNm * (wantT > 0 ? tookT / wantT : 0);
            }
            // (Both named when both got some: "... to Andersen AFB and Apra Harbor".)
            string names = where.Count == 0 || lost != "" ? to.name : string.Join(" and ", where);
            _state.Tell(flight.SideId, $"Airlift: {flight.Name} delivered {Describe(delivered)} to {names}{(share < 1 ? $" ({share:P0} of its load: transports lost)" : "")}{lost}.",
                MessageKind.Supply, MessageLevel.Routine, _state.Position(to)).Stops(FastForwardStop.DeliveryArrived);
        }

        // ((Airlifts also bring supplies to the port attached to the airbase) A delivered cargo shared
        // between the field and its port: each class of munitions, and the aviation fuel, in proportion to what each lacks of it now (its own
        // target less its own stock), so a load short of both leaves neither starved for the other; what is over both lacks goes where the lift
        // was for (`toField`: the field, else the port; the fuel always to the field, where the transports refuel). No port: all to the field.
        private (BaseStock Field, BaseStock Port) Share(BaseStock cargo, BaseDefinition field, BaseDefinition port, bool toField)
        {
            var atField = new BaseStock();
            var atPort = new BaseStock();
            if (port == null)
            {
                atField.Add(cargo);
                return (atField, atPort);
            }
            BaseStock fieldHas = _state.StockOf(field.id), fieldWants = _state.TargetOf(field.id), portHas = _state.StockOf(port.id), portWants = _state.TargetOf(port.id);
            foreach (var entry in cargo.Ammo.Where(e => e.Value > 0))
            {
                int n = entry.Value;
                int fieldLack = Math.Max(0, fieldWants.AmmoOf(entry.Key) - fieldHas.AmmoOf(entry.Key)), portLack = Math.Max(0, portWants.AmmoOf(entry.Key) - portHas.AmmoOf(entry.Key));
                int f = fieldLack + portLack == 0 ? (toField ? n : 0)
                    : n >= fieldLack + portLack ? fieldLack + (toField ? n - fieldLack - portLack : 0)
                    : (int)Math.Round((double)n * fieldLack / (fieldLack + portLack));
                if (f > 0)
                    atField.Add(entry.Key, f);
                if (n - f > 0)
                    atPort.Add(entry.Key, n - f);
            }
            double fuel = cargo.JetFuelT, fuelField = JetLack(field), fuelPort = JetLack(port);
            double p = fuelField + fuelPort <= 0 ? 0 : fuel >= fuelField + fuelPort ? fuelPort : fuel * fuelPort / (fuelField + fuelPort);
            atPort.JetFuelT = p;
            atField.JetFuelT = fuel - p;
            return (atField, atPort);
        }

        // A transport flight landing with its load undelivered (its field lost, or turned back): the munitions and fuel into
        // the stock where it lands (AirOperations.Land), the troops back into the pool.
        private void LandedWithLoad(Flight flight, double share)
        {
            _state.AirliftTroops[flight.SideId] = Math.Min(PoolMax, TroopsPool(flight.SideId) + flight.Airlift.Troops * share);
        }
    }
}
