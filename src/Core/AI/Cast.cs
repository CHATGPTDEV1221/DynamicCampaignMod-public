using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P2: it is able to spawn and despawn units based on
    // what the player is doing at sea or in port, a game master like a father playing with their child; the player shouldn't feel cheated
    // or that it is being unfair, no weirdness like a carrier spawning behind, no disappearing units if the player has spotted them) The game
    // master's cast: HOW enemy units come and go. WHEN and HOW MUCH is the rhythm's (P3, AI/Rhythm): it calls Decide and RemoveQuietly; only the
    // aircraft coming back at their fields (AircraftBack) are decided here ((rework P6, A2) the landing ships once kept at four a front are
    // gone: the game master's landings are made whole in port by EnemyLandings.MakeForce through Place).
    // - Who and when (Active): every side the player does not command, unless campaign.json says "ai": { "gameMaster": false } or
    //   ((rework P8, H) "hold": the tutorial, until its hold is lifted: AI/Hold), from the takeover: ((1.0.1 package 5: take over at once)
    //   at its first plan round (day 0); the earlier wait "once the
    //   opening landings are settled" went: about 40 % of the player's losses fell in days 0-3, before it. The opening landings (InvasionTask
    //   { Opening }) still sail and land as tasks, their groups never taken off (RemoveRefusal: "an opening landing of its") until each is
    //   landed, homeward or gone; an older save not yet taken over takes over at its next plan round. The side's strength then is kept
    //   (SideAiState.TakeoverStrength: Commander's measure, convoys left out) for F7's readout only ((no starting total, anywhere)
    //   no rule reads it; (1.0.1 package 5, item 19) its warships afloat now follow the player's side's: Rhythm.Cap).
    // - Run, seated in CampaignAI.Update before the commander's plan, on the plan clock only, with its own saved done-through time (CastThrough):
    //   the player's looked-at history sampled (Sample), the arrivals due placed (PlaceDue), the landing ships and the aircraft brought back, the
    //   short carriers' wings refilled in a supplied depot. The plan of the same round gives what arrived its task: no second tasking path.
    // - An arrival (Arrival) is decided ahead and saved: what (a template of the side drawn by weight, its classes drawn per slot), where (a port
    //   of the region or the nearest, at sea off one of its bases, on one of its lanes, on the approach from its base to an objective; a
    //   submarine also on the player's lanes far from his bases and, in open ocean, the region's own middle) and when. What kind, by
    //   where: a region that holds none of its naval bases and lies more than OpenOceanNm from all of them is open ocean, where only submarine
    //   templates arrive (unless it comes on the approach to an objective). Coastal templates only where the region holds one of its bases.
    // - The sea test (SeaRefusal), all on true positions: (water is checked when spawning groups) on open water of the
    //   campaign's nav grid (NavGrid.IsOpenWater at its kind's depth), in the same sea as its goal and as the base it sailed from (a lake or a
    //   bay with no way out never passes); ((rework P8, W1) where it could sail for the weather now: WeatherRefusal); ((always 300 nm) ArriveClearNm from every mover of the player's side, peaks too; outside
    //   every sensor of his that gives a firm contact on that kind (radar, sight, sonar: Detection.WatchOf, calm weather at both ends; never ESM)
    //   with one sweep of his fastest mover's motion as margin; under no satellite pass of his in progress or of the last LookedHours
    //   whose swath covers it; inside no circle or swept segment he looked at in the last LookedHours, its reach scaled by the arrival's own size
    //   (SideIntel.Looked); not within ClearNm of the line from a group of his at sea to its nearest port or naval base. The port and field test
    //   (PortRefusal): not looked at in LookedHours (the base's sighting's ForcesAt, ShipsAt) and nothing of his within Invasions.LookNm now; a
    //   port arrival also no mover of his within ArriveClearNm and no satellite pass of his over it now.
    // - The places are tried in order (the saved one first, then the sea candidates, its ports of the region, its ports elsewhere, nearest
    //   first); none passing, it waits for the next plan; after LastResortHours it takes the last resort (it must never be unable to
    //   arrive): the supplied port of its side farthest from everything of the player's that passes, whatever was looked at before, as long as
    //   nothing of his could see ships in it at that minute ((if the player has air patrol covering everything then the AI could otherwise never
    //   spawn) a ship or submarine within Invasions.LookNm, a flight within Invasions.ReconNm, a satellite pass over it); none, the next plan.
    //   It never lapses.
    // - A starved base (Starved: a port's lanes' strain red when they were not at the takeover, or its ship fuel under a quarter of its target;
    //   an airfield's jet fuel under a quarter of its target) gets
    //   nothing: no arrival in it or sailed from it, no aircraft back, no wing refilled.
    // - Made as a delivery makes its ships (Shipyards' DeliverShip: named, filled, the year's loadout, a full wing; its base's stock target raised,
    //   no stock brought; no message to anyone), with TemplateId and the group's name as GroupTemplates.Name gives it; at sea as if it had
    //   sailed from its base (SailedFrom, SailedAt by the distance, the fuel of the distance used, a course on toward its goal; (C6)
    //   a base he has not looked at since, else the one farthest from him, sailed before his looks: Story). No class limit; a name is free
    //   unless a hull of the side afloat bears it, names never given first (Shipyards.NameHull: names return only when the class has none left;
    //   (P7, package F) only a name whose bearer was taken off the map, never one he sank; then the navy's extra names, then numbers).
    // - RemoveQuietly: a group leaves only when the player's side holds nothing on it, it is clear of his units and sensors, idle and not busy;
    //   else the reason is returned. It never pays, logs or tells anything. Who leaves and when is the rhythm's (Rhythm.Leave).
    // - ((1.0.1 package 6) Its aircraft the same way: AI/CastAir.)
    internal sealed partial class Cast
    {
        public const double ClearNm = 150, LookedHours = 12, SampleMinutes = 30, SampleSlackMinutes = 5, LastResortHours = 6, OpenOceanNm = 600;
        // ((Always 300 nm) How far every arrival keeps from each mover of his, at sea and in a port, peaks too (the first
        // build's ClearNm, 150, stays the corridor's and a removal's).
        public const double ArriveClearNm = 300;
        // ((K3: 24 hours) A group in a port he looked at does not leave quietly until this long after his last look at
        // that port (its forces: ForcesAt, ShipsAt; his looked-at history over it, kept per port as its last time, SideIntel.PortLooked; a
        // port-activity report of his on it). An arrival's own tests keep LookedHours.
        public const double PortKeepHours = 24;
        // Where at sea off its base a group arrives (within Commander.CoastalNm: a coastal template may come there too), the step along an
        // approach to an objective, how far from his bases one of his lanes is "far" (the submarine waters), and how long a placed arrival
        // is kept in the list (for the rhythm's counts).
        public const double OffBaseNm = 100, ApproachStepNm = 60, FarFromHisBasesNm = 300, PlacedKeepHours = 48;
        // A quarter of a field's starting aircraft a day at most, Back hours after its last loss (the rhythm passes its table's).
        public const double AircraftBackShare = 0.25, DefaultBackHours = 24;
        // How many candidate places are looked at for one arrival at most (performance first).
        public const int MostCandidates = 64;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Detection _detection;

        // ((1.0.4 contact rings) The sweep, for the timed attack's boat arm: Rhythm.MeetNm.)
        internal Detection Detection => _detection;
        private readonly AiContext _context;

        public Cast(CampaignState state, IUnitCatalog catalog, Detection detection, AiContext context)
        {
            _state = state;
            _catalog = catalog;
            _detection = detection;
            _context = context;
            Home = new HomeWaters(state, catalog);
        }

        // ((Rework P) Each navy's home waters (AI/HomeWaters), cached until a base changes hands.)
        public HomeWaters Home { get; }

        // (The tests' check that nothing of it runs between plans: Run's bodies run so far.)
        public int Runs { get; private set; }

        // ((Rework P2/P3, builder 4: the plan's "five days of East Asia checking at every plan that nothing was placed inside the test and nothing
        // held was removed") Watches for the long run's test only, null in the game: Placing is told of each arrival as it is made, before
        // anything of it exists (its place and how: "port", "sea", "last resort", "forced"), Leaving of each group RemoveQuietly lets go, before
        // it goes. Neither changes anything.)
        internal Action<Arrival, Spot, string> Placing { get; set; }
        internal Action<TaskForce> Leaving { get; set; }

        private NavGrid Nav => _context?.Orders?.Nav;

        // --- Who and when ---------------------------------------------------------------------------------------------------------

        // A side the game master may run for: not the player's, and its campaign's "gameMaster" not false.
        // ((Rework P8, package H) In a campaign whose data holds the enemy ("hold": the tutorial), only once the hold is lifted (AI/Hold.Lifted):
        // Held and None (an older tutorial save) both mean no game master, so an older save plays on as before.)
        public static bool GameMasterSide(CampaignState state, string sideId) =>
            state != null && sideId != null && !state.IsPlayerSide(sideId) && state.Definition.ai?.gameMaster != false
            && (!Hold.InData(state) || Hold.Lifted(state))
            && state.Definition.sides.Any(s => s.id == sideId);

        // Whether the game master runs for `sideId` now: a game master side whose takeover is reached (TakeOver, at its plan rounds).
        public bool Active(string sideId) => GameMasterSide(_state, sideId) && _state.AiSides.TryGetValue(sideId, out SideAiState ai) && ai.TakenOver;

        // Its opening landings settled: none of the side's InvasionTask { Opening } still on its way in (each landed, homeward
        // or gone); at once where it has none.
        public static bool OpeningSettled(SideAiState ai)
        {
            foreach (AiTask task in ai.Tasks)
                if (task is InvasionTask { Opening: true, Landed: false, Homeward: false })
                    return false;
            return true;
        }

        // The takeover reached at this plan round: kept, with the side's strength then. ((1.0.1 package 5: take over at once) At
        // its first plan round, its opening landings under way or not (OpeningSettled no longer waited for: they sail and land as tasks, kept
        // from every removal by RemoveRefusal); an older save not yet taken over at its next one.)
        private void TakeOver(string sideId, SideAiState ai)
        {
            if (ai.TakenOver || !TakeOverAtOnce && !OpeningSettled(ai))
                return;
            ai.TakenOver = true;
            ai.TakeoverAt = _state.Now;
            ai.TakeoverStrength = SideStrength(sideId);
            // ((An older save's AI build orders would deliver one last batch) The game master builds nothing: the side's build
            // orders still on the books (a save from before P2) are dropped, nothing paid back.)
            _state.BuildOrders.RemoveAll(o => o.SideId == sideId);
        }

        // ((1.0.1 package 5) The switch for the tests' "fails with the rule off" only: on in the game.)
        internal static bool TakeOverAtOnce = true;

        // The side's strength now: Commander's measure (each ship's three ratings, a carrier's wing in hers) over its groups, convoys left out.
        public double SideStrength(string sideId)
        {
            double sum = 0;
            foreach (TaskForce t in _state.TaskForces)
                if (t.SideId == sideId && t.Convoy == null)
                    sum += Commander.StrengthOf(_catalog, t);
            return sum;
        }

        // What `classes` would weigh as a group (the auto-resolve's bars, as the rhythm measures: UnitRatings.Class, a ship as built).
        public double StrengthOf(IEnumerable<string> classes)
        {
            double sum = 0;
            foreach (string unit in classes)
                sum += UnitRatings.Sum(UnitRatings.Class(_catalog, unit));
            return sum;
        }

        // --- The round --------------------------------------------------------------------------------------------------------------

        // (Performance: on the plan clock only, nothing per step; a re-run of a step adds nothing twice) The game master's round for
        // `sideId`, before its commander's plan (CampaignAI.Update). Once a plan round: a step run again for the same minute does nothing.
        // `backHours`: how long a field waits after its last loss before aircraft come back (the rhythm's difficulty table; DefaultBackHours).
        public void Run(string sideId, SideAiState ai, double backHours = DefaultBackHours)
        {
            if (ai == null || !GameMasterSide(_state, sideId) || ai.CastThrough != default && ai.CastThrough >= _state.Now)
                return;
            ai.CastThrough = _state.Now;
            Runs++;
            _corridorsAt = DateTime.MinValue;
            Sample();
            Keep(sideId, ai);
            TakeOver(sideId, ai);
            if (!ai.TakenOver)
                return;
            KeepLanesRed(sideId, ai);
            // ((Rework P6, A2) No landing ships kept per front any more (LandingShips, "until P6"): each of the
            // game master's landings is made whole in its starting port when it is due (EnemyLandings.MakeForce). One still due from an older
            // save is placed as before.)
            PlaceDue(sideId, ai);
            AircraftBack(sideId, ai, backHours);
            RefillWings(sideId);
            ai.Arrivals.RemoveAll(a => a.GroupId != 0 && (_state.Now - a.PlacedAt).TotalHours > PlacedKeepHours);
            // (An everyday or peak arrival never placed (every allowed port starved or watched: LastResort null)
            // is dropped a Back period after its due time, so that the rhythm's measure no longer counts it as committed for its region for
            // ever. The home stock and landing ships wait as before (their own rules re-decide nothing while one is due). ((1.0.1, game master
            // takeover, package 2) A lane raider's too: counted while due like them.)
            ai.Arrivals.RemoveAll(a => a.GroupId == 0 && a.Purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Peak or ArrivalPurpose.Lane && (_state.Now - a.Due).TotalHours > backHours);
        }

        // --- The looked-at history (every 30 minutes, each of his movers' and bases' position and reach, kept 12 h) ------------

        // The player's side's sensors sampled: each one's circle (SideIntel.Looked); one still where it was and seeing as far only has its Until
        // moved on. Once each SampleMinutes (less a few minutes' slack: the plan rounds fall on the step's minute), whichever enemy side's round
        // comes first; the old circles dropped. ((The looked-at history holds what he swept) A sensor that moved since the
        // last sample keeps where it was then (LookedAt.Was): what it swept is the segment between, not two circles 250 nm apart; and how far
        // it sees anything at all (LookedAt.MaxNm), the cap on its reach scaled up for a bigger arrival (LookedAtSea).
        public void Sample()
        {
            string player = _state.PlayerSideId;
            if (player == null || _detection == null)
                return;
            SideIntel intel = _state.IntelOf(player);
            DateTime now = _state.Now;
            FillPortLooked(intel);
            if (intel.LookedThrough != default && (now - intel.LookedThrough).TotalMinutes < SampleMinutes - SampleSlackMinutes)
                return;
            var last = new Dictionary<string, LookedAt>();
            foreach (LookedAt seen in intel.Looked)
                if (seen.Until >= intel.LookedThrough)
                    last[seen.Key] = seen;
            var current = new HashSet<string>();
            foreach (var (key, at, surfaceNm, subNm, maxNm) in _detection.LooksOf(player))
            {
                current.Add(key);
                bool before = last.TryGetValue(key, out LookedAt was);
                if (before && GeoPoint.DistanceNm(was.At, at) < 1 && Math.Abs(was.SurfaceNm - surfaceNm) < 1 && Math.Abs(was.SubNm - subNm) < 1)
                {
                    was.Until = now;
                    continue;
                }
                var (homeBase, carrier) = FlightHome(key);
                intel.Looked.Add(new LookedAt
                {
                    Key = key, At = at, SurfaceNm = surfaceNm, SubNm = subNm, MaxNm = maxNm, From = now, Until = now,
                    Was = before ? (GeoPoint.DistanceNm(was.At, at) >= 1 ? was.At : (GeoPoint?)null) : TookOffFrom(key, at),
                    HomeBaseId = homeBase, CarrierHullId = carrier,
                });
            }
            // ((A flight's last leg is stored) A flight in the last sample and gone now (landed, or lost): the
            // leg from its last place to its carrier or field stored as swept, at the reach it had; that entry keeps no home, so it is added once.)
            foreach (LookedAt gone in last.Values)
            {
                if (current.Contains(gone.Key) || gone.HomeBaseId == null && gone.CarrierHullId == 0 || MoverOf(gone.Key) != null)
                    continue;
                GeoPoint? home = gone.CarrierHullId != 0 ? _state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == gone.CarrierHullId))?.Position
                    : _state.Base(gone.HomeBaseId) is BaseDefinition field ? _state.Position(field) : (GeoPoint?)null;
                if (home is GeoPoint p && GeoPoint.DistanceNm(p, gone.At) >= 1)
                    intel.Looked.Add(new LookedAt { Key = gone.Key, At = p, Was = gone.At, SurfaceNm = gone.SurfaceNm, SubNm = gone.SubNm, MaxNm = gone.MaxNm, From = now, Until = now });
            }
            intel.LookedThrough = now;
            intel.Looked.RemoveAll(l => (now - l.Until).TotalHours > LookedHours);
            // ((K3) His look over each port of the other sides (a circle or swept segment of this sample whose surface reach takes the
            // port in: Over), kept as its last time per port (the history itself holds LookedHours only), PortKeepHours; the older dropped.)
            List<LookedAt> fresh = intel.Looked.Where(l => l.Until == now && l.SurfaceNm > 0).ToList();
            if (fresh.Count > 0)
                MarkPortsLooked(intel, fresh);
            foreach (string old in intel.PortLooked.Where(p => (now - p.Value).TotalHours > PortKeepHours).Select(p => p.Key).ToList())
                intel.PortLooked.Remove(old);
        }

        // (An older save (from before K3) has no SideIntel.PortLooked: at this session's first sample, when
        // it is empty, it is filled from the looked-at history still held (each look over a port at its Until), so that the 24 h rule holds from
        // the first hour after loading. (Also at the first removal test, PortKept, which comes before the first sample in the real loop.) Once a session: an empty dictionary at a later sample only means he looked at none.)
        private bool _portLookedFilled;

        private void FillPortLooked(SideIntel intel)
        {
            if (_portLookedFilled)
                return;
            _portLookedFilled = true;
            if (intel.PortLooked.Count == 0)
                MarkPortsLooked(intel, intel.Looked.Where(l => l.SurfaceNm > 0).ToList());
        }

        // Each port of a side the game master runs (GameMasterSide: only its removals read it, RemoveRefusal) that one of `looks`
        // takes in (Over): its last time (the look's Until) in SideIntel.PortLooked, keyed by its co-located port.
        private void MarkPortsLooked(SideIntel intel, List<LookedAt> looks)
        {
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (b.kind == BaseKind.AirBase || !(_state.OwnerOf(b.id) is string owner) || !GameMasterSide(_state, owner))
                    continue;
                GeoPoint where = _state.Position(b);
                string key = (_state.Definition.ColocatedPort(b) ?? b).id;
                foreach (LookedAt l in looks)
                    if (Over(l, where) && (!intel.PortLooked.TryGetValue(key, out DateTime was) || was < l.Until))
                        intel.PortLooked[key] = l.Until;
            }
        }

        // ((K3) Whether he looked at port `b`'s forces within PortKeepHours: its sighting's ForcesAt or ShipsAt (a flight's look, a
        // played battle's, a camera or radar satellite's), or his looked-at history over it (SideIntel.PortLooked). Null: no; else why.
        // ((1.0.1, game master takeover, package 3) Also the mend's port test: Commander.Mend through Rhythm.PortLookedLately.)
        internal string PortKept(BaseDefinition b)
        {
            string player = _state.PlayerSideId;
            if (b == null || player == null)
                return null;
            SideIntel intel = _state.IntelOf(player);
            // (The rhythm's removals (Rhythm.Run, Leave) run before the cast's sample in CampaignAI.Update, so an
            // older save's PortLooked is filled here too, before the first removal is judged; once a Cast, cheap.)
            FillPortLooked(intel);
            string key = (_state.Definition.ColocatedPort(b) ?? b).id;
            DateTime since = _state.Now.AddHours(-PortKeepHours);
            if (intel.Bases.TryGetValue(key, out BaseSighting seen) && (seen.ForcesAt is DateTime forces && forces > since || seen.ShipsAt is DateTime ships && ships > since)
                || intel.PortLooked.TryGetValue(key, out DateTime looked) && looked > since)
                return $"its port looked at in the last {PortKeepHours:0} h";
            return null;
        }

        // ((A flight's first leg is stored as swept) A flight of his seen for the first time: where it took
        // off, its carrier's place now (CarrierHullId) or its squadron's field, so its first sample holds the leg from there (null: none known,
        // or no farther than a mile, or farther than it can have flown).
        private GeoPoint? TookOffFrom(string key, GeoPoint at)
        {
            if (!(MoverOf(key) is Flight flight))
                return null;
            GeoPoint? from = null;
            if (flight.CarrierHullId != 0)
                from = _state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == flight.CarrierHullId))?.Position;
            else if (_state.Squadron(flight.SquadronId) is Squadron squadron && _state.Base(squadron.BaseId) is BaseDefinition field)
                from = _state.Position(field);
            if (!(from is GeoPoint p))
                return null;
            double nm = GeoPoint.DistanceNm(p, at);
            return nm >= 1 && (flight.MaxFuelNm <= 0 || nm <= flight.MaxFuelNm) ? p : (GeoPoint?)null;
        }

        // The mover a looked-at key names ("m" and its id), if it is still on the map; null for a base's key or one gone.
        private Mover MoverOf(string key) =>
            key != null && key.StartsWith("m", StringComparison.Ordinal)
            && int.TryParse(key.Substring(1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int id)
                ? _state.Mover(id) : null;

        // (A flight's field or carrier, kept on its looked-at entry for its last leg (Sample): its carrier's hull, else its
        // squadron's base; (null, 0) for anything not a flight.)
        private (string BaseId, int CarrierHullId) FlightHome(string key)
        {
            if (!(MoverOf(key) is Flight flight))
                return (null, 0);
            if (flight.CarrierHullId != 0)
                return (null, flight.CarrierHullId);
            return (_state.Squadron(flight.SquadronId)?.BaseId, 0);
        }

        // --- The tests ----------------------------------------------------------------------------------------------------------------

        // A starved base (a starved base gets nothing): its lanes' strain red (CampaignState.LanesRed), or its ship fuel under
        // CarrierWings.StarvedFuelShare of its target (none set: supplied); an airfield by its jet fuel alone (below).
        // ((A base the player has cut off or emptied) The lanes' half only for a base whose lanes were not red
        // already at its side's takeover (SideAiState.LanesRedAtTakeover): in East Asia red's lanes read red from the first day, which the player
        // did nothing to cause. The fuel half always.)
        // ((1.0.1: Sokol starved from day 0) An airfield is cut off by its own jet fuel alone, under that share of its target: never by
        // its supply port's lane (LaneFlow.RowOf reads an airfield's port's row, whose strain is the port's ship fuel: Korsakov's, short from the
        // start, starved Sokol), nor by ship fuel. A port or naval base by its lanes and its ship fuel, as before. One rule for every airfield.)
        public static bool Starved(CampaignState state, BaseDefinition b)
        {
            if (b == null)
                return true;
            if (b.kind == BaseKind.AirBase)
                return state.Targets.TryGetValue(b.id, out BaseStock field) && field.JetFuelT > 0
                       && state.StockOf(b.id).JetFuelT < CarrierWings.StarvedFuelShare * field.JetFuelT;
            if (state.LanesRed?.Invoke(b.id) == true && !RedAtTakeover(state, b))
                return true;
            return state.Targets.TryGetValue(b.id, out BaseStock target) && target.ShipFuelT > 0
                   && state.StockOf(b.id).ShipFuelT < CarrierWings.StarvedFuelShare * target.ShipFuelT;
        }

        private static bool RedAtTakeover(CampaignState state, BaseDefinition b) =>
            state.OwnerOf(b.id) is string owner && state.AiSides.TryGetValue(owner, out SideAiState ai) && ai.LanesRedAtTakeover != null
            && ai.LanesRedAtTakeover.Contains(b.id);

        // The side's bases whose lanes read red now: kept at the takeover (and at the first round of a save from before this was kept).
        private void KeepLanesRed(string sideId, SideAiState ai)
        {
            if (!ai.TakenOver || ai.LanesRedAtTakeover != null)
                return;
            ai.LanesRedAtTakeover = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == sideId && _state.LanesRed?.Invoke(b.id) == true)
                .Select(b => b.id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        }

        // The player's sensors now and the margin on them, made once a minute of the game (a round asks them of many places;
        // the rhythm's Decide and each side's Run share the minute's, not made anew per Run.
        private Detection.Watch _watch;
        private double _margin;
        private DateTime _watchAt = DateTime.MinValue;

        private Detection.Watch WatchNow()
        {
            if (_watch == null || _watchAt != _state.Now)
            {
                _watch = _state.PlayerSideId == null || _detection == null ? null : _detection.WatchOf(_state.PlayerSideId);
                _margin = Margin();
                _watchAt = _state.Now;
            }
            return _watch;
        }

        // One sweep of his fastest mover's motion (CampaignSim.DetectEveryMinutes at its map speed): the margin on his sensors' reach.
        public double MarginNm()
        {
            WatchNow();
            return _margin;
        }

        private double Margin()
        {
            double fastest = 0;
            foreach (Mover m in His())
                fastest = Math.Max(fastest, m.SpeedKnots * Movement.MapFactor(m));
            return fastest * CampaignSim.DetectEveryMinutes / 60;
        }

        // His movers: his groups at sea and all his flights, a rebasing (unarmed) one too on purpose (the stricter reading: it sees nothing,
        // Detection.Sensors, but the 300 nm rule and the margin keep clear of it as well; PortRefusal's look range leaves it out).
        private IEnumerable<Mover> His()
        {
            string player = _state.PlayerSideId;
            foreach (TaskForce t in _state.TaskForces)
                if (t.AtSea && t.SideId == player)
                    yield return t;
            foreach (Flight f in _state.Flights)
                if (f.SideId == player)
                    yield return f;
        }

        // Why a group of `classes` can't arrive at sea at `at` now (null: it can), sailing from `from` (a base of its side) for `goal` (null: its
        // base's waters).
        public string SeaRefusal(GeoPoint at, IList<string> classes, BaseDefinition from = null, GeoPoint? goal = null)
        {
            ContactKind kind = KindOf(classes);
            // ((C12: water is checked when spawning groups) Water first, whoever is near.)
            if (WaterRefusal(at, kind == ContactKind.Submarine, from, goal) is string water)
                return water;
            // ((Rework P8, package W1: nothing is placed where it could not sail) The weather there now: AI/StormRules.Place.)
            if (WeatherRefusal(at, classes, kind) is string weather)
            {
                WeatherRefused++;
                return weather;
            }
            string player = _state.PlayerSideId;
            if (player == null)
                return Ahead();
            foreach (Mover m in His())
                if (GeoPoint.DistanceNm(m.Position, at) < ArriveClearNm)
                    return $"within {ArriveClearNm:0} nm of {m.Name}";
            TargetSignature looks = Detection.SignatureOf(_catalog, classes);
            if (WatchNow() is Detection.Watch watch && watch.Sees(at, kind, looks, MarginNm()))
                return "inside his sensors";
            if (kind != ContactKind.Submarine && UnderSatellite(at))
                return "under a satellite's swath";
            if (LookedAtSea(at, kind, looks))
                return $"looked at in the last {LookedHours:0} h";
            if (Corridor(at) is TaskForce between)
                return $"between {between.Name} and its base";
            // ((Rework P8, W1) Last, for a place that passes all else: the weather coming over it, as its commander would read it.)
            return Ahead();

            string Ahead()
            {
                string ahead = WeatherAheadRefusal(at, classes, kind);
                if (ahead != null)
                    WeatherRefused++;
                return ahead;
            }
        }

        // ((Rework P8, package L) The long run's count: sea places refused for the weather (now or coming over them), each place asked once.)
        internal int WeatherRefused { get; private set; }

        // ((C12) Why a group can't be at sea at `at` as far as the water goes (null: it can): on open water of the campaign's nav grid at
        // its kind's depth (NavGrid.IsOpenWater: no land in or beside the cell; a submarine's keel under it), in one sea basin with its base's way
        // out (`from`, Orders.Egress) and with its `goal`: a point ashore, in a lake or in a bay with no way out never passes. Without a nav grid (a
        // test's frozen world) nothing to check.
        public string WaterRefusal(GeoPoint at, bool submarine, BaseDefinition from = null, GeoPoint? goal = null)
        {
            NavGrid nav = Nav;
            if (nav == null)
                return null;
            if (!nav.IsOpenWater(at, submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM))
                return "not in open water";
            if (from != null && !nav.SameSea(at, EgressOf(from)))
                return $"not in {from.name}'s sea";
            if (goal is GeoPoint g && !nav.SameSea(at, g))
                return "not in its goal's sea";
            return null;
        }

        // ((Rework P8, package W1) Why a group of `classes` could not be put at sea at `at` for the weather there now (null: it could; none without
        // the weather's rules, a test's frozen world): nothing inside a typhoon's core, no carrier (a Kiev with her jets too) where her deck is
        // closed, no patrol craft at sea state 7 or more (as WeatherEffects.SortieRefused keeps them in port); submarines never (submerged).
        // Ports are not refused. Never part of the unseen test: the sensors' reach reads calm weather whatever falls (W2's last sentence).)
        public string WeatherRefusal(GeoPoint at, IList<string> classes, ContactKind kind)
        {
            if (!StormRules.Enabled || !(_context?.Air?.Weather is WeatherEffects weather) || classes == null || classes.Count == 0)
                return null;
            WeatherKinds(classes, out bool carrier, out bool patrol);
            return StormRules.Place(weather.At(at), kind == ContactKind.Submarine, carrier, patrol);
        }

        // ((Rework P8, package W1: the cast never places what the commander would send home 30 minutes later) Why a surface
        // group of `classes` may not be put at sea at `at` for the weather coming over it (null: it may): a typhoon there within
        // StormRules.TurnHomeHours, for a carrier her deck closing there within StormRules.DeckTurnHours (StormRules.PlaceAhead, the place's
        // half of what Commander.StormsAhead turns a group home for). Asked last in SeaRefusal, so only a place that passes all else pays its
        // samples. Submarines never.
        public string WeatherAheadRefusal(GeoPoint at, IList<string> classes, ContactKind kind)
        {
            if (kind == ContactKind.Submarine || !StormRules.Enabled || !(_context?.Air?.Weather is WeatherEffects weather) || weather.Sample == null || classes == null || classes.Count == 0)
                return null;
            WeatherKinds(classes, out bool carrier, out _);
            return StormRules.PlaceAhead(weather.Sample, at, _state.Now, carrier);
        }

        private void WeatherKinds(IList<string> classes, out bool carrier, out bool patrol)
        {
            carrier = false;
            patrol = false;
            foreach (string unit in classes)
            {
                if (_catalog.IsSubmarine(unit))
                    continue;
                if (Commander.RoleOf(_state, _catalog, unit) == Commander.ShipRole.PatrolCraft)
                    patrol = true;
                else if (_catalog.Ship(unit) is ShipSpec spec && CarrierAir.IsCarrier(_catalog, spec, new Hull { UnitIni = unit }))
                    carrier = true;
            }
        }

        // A base's way out to sea (Orders.Egress, else the base itself), found once for the map: bases never move (no search a candidate).
        private readonly Dictionary<string, GeoPoint> _egress = new Dictionary<string, GeoPoint>();

        private GeoPoint EgressOf(BaseDefinition b)
        {
            if (!_egress.TryGetValue(b.id, out GeoPoint way))
            {
                NavGrid nav = Nav;
                way = nav != null ? Orders.Egress(nav, _state.Position(b)) ?? _state.Position(b) : _state.Position(b);
                _egress[b.id] = way;
            }
            return way;
        }

        // Why a group can't arrive in (or leave from) port `b` now, or aircraft come back at field `b` (`aircraft`): its place's forces looked at
        // in the last LookedHours (for ships the newer of ForcesAt and a radar satellite's ShipsAt), or something of his within look range now.
        // `lookedIgnored`: the last resort's (whatever was looked at before). ((If the player has air
        // patrol covering everything, the AI must still be able to spawn) The last resort's look range is what could really see
        // ships in that port at that minute: a ship or submarine of his within Invasions.LookNm, a flight within Invasions.ReconNm (a recon pass
        // over it: Invasions' own look at ships in port); a satellite pass, LastResort's own test. Never a rebasing flight: it sees nothing.)
        public string PortRefusal(BaseDefinition b, bool aircraft = false, bool lookedIgnored = false)
        {
            string player = _state.PlayerSideId;
            if (b == null || player == null)
                return null;
            if (!lookedIgnored && _state.IntelOf(player).Bases.TryGetValue((_state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen))
            {
                DateTime? at = seen.ForcesAt;
                if (!aircraft && seen.ShipsAt is DateTime ships && (at == null || ships > at.Value))
                    at = ships;
                if (at is DateTime looked && (_state.Now - looked).TotalHours < LookedHours)
                    return $"looked at in the last {LookedHours:0} h";
            }
            GeoPoint where = _state.Position(b);
            foreach (Mover m in His())
                if (!(m is Flight { Unarmed: true }) && GeoPoint.DistanceNm(m.Position, where) <= (lookedIgnored && m is Flight ? Invasions.ReconNm : Invasions.LookNm))
                    return $"{m.Name} within look range";
            return null;
        }

        // A sea point under a pass of his satellites in progress (or about to start before the next plan) or gone over in the last LookedHours.
        private List<SatellitePass> _passes;
        private DateTime _passesDay = DateTime.MinValue;

        private bool UnderSatellite(GeoPoint at) =>
            SatelliteCovers(at, _state.Now.AddHours(-LookedHours), _state.Now.AddHours(CampaignAI.PlanEveryHours));

        // ((A pass's look is written at its end, so a group put under it mid-pass shows in his report minutes
        // later) A pass of his over `at` at this minute: the last resort's port, a removal at sea.
        private bool SatelliteOverNow(GeoPoint at) => SatelliteCovers(at, _state.Now, _state.Now);

        private bool SatelliteCovers(GeoPoint at, DateTime since, DateTime until)
        {
            GeoBounds bounds = _state.Definition.bounds;
            SideDefinition player = _state.Definition.Side(_state.PlayerSideId);
            if (bounds == null || player == null || !_state.Definition.fogOfWar)
                return false;
            if (_passes == null || _passesDay != _state.Now.Date)
            {
                _passes = new List<SatellitePass>();
                _passesDay = _state.Now.Date;
                foreach (Satellite sat in SatelliteOrbits.SetOf(_state, player))
                    SatelliteOrbits.PassesInto(sat, bounds, _passesDay.AddDays(-1), _passesDay.AddDays(2), _passes, true);
            }
            var p = new GeoPoint(at.Lat, SatelliteOrbits.Continuous(bounds, at.Lon));
            foreach (SatellitePass pass in _passes)
                if (pass.End >= since && pass.Start <= until && pass.Covers(p))
                    return true;
            return false;
        }

        // Whether a circle or segment he swept in the last LookedHours reached `at` for a group of `kind` that looks like `looks`.
        // (A surface group's reach scaled by its own size against the reference destroyer the circle was sampled for: radar
        // reach goes as the cross-section to the 1/4 (SensorSuite's equation), never scaled down (a radar at its cap sees the small one as far),
        // up to the farthest the sensor sees anything (LookedAt.MaxNm); a capital group is held farther off. A moving sensor's sweep is the
        // segment from where it was at the sample before (LookedAt.Was).)
        public bool LookedAtSea(GeoPoint at, ContactKind kind, in TargetSignature looks)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return false;
            double scale = kind == ContactKind.Submarine ? 1 : Math.Max(1, looks.Rcs4 / TargetSignature.ReferenceShip.Rcs4);
            DateTime since = _state.Now.AddHours(-LookedHours);
            foreach (LookedAt seen in _state.IntelOf(player).Looked)
            {
                if (seen.Until < since)
                    continue;
                double reach = kind == ContactKind.Submarine ? seen.SubNm : seen.SurfaceNm;
                if (reach <= 0)
                    continue;
                if (scale > 1)
                    reach = seen.MaxNm > 0 ? Math.Max(reach, Math.Min(reach * scale, seen.MaxNm)) : reach * scale;
                double nm = seen.Was is GeoPoint was ? SegmentNm(at, was, seen.At) : GeoPoint.DistanceNm(seen.At, at);
                if (nm <= reach)
                    return true;
            }
            return false;
        }

        // (Not within 150 nm of the line from a group of his at sea to its nearest friendly port or naval base.) The first of his groups
        // at sea that has `at` within ClearNm of that line, or null.
        // ((Corridor does not recompute each player group's nearest base per candidate) Each of his groups at sea and its
        // nearest port, found once a minute of the game (and anew at each Run, as the sensors are), then asked of every candidate.
        private readonly List<(TaskForce Group, GeoPoint Home)> _corridors = new List<(TaskForce, GeoPoint)>();
        private DateTime _corridorsAt = DateTime.MinValue;

        // ((Rework P4, B1) Internal: the rhythm's wait points ahead of him keep the same corridor rule, Rhythm.WaitPoints.)
        internal TaskForce Corridor(GeoPoint at)
        {
            if (_corridorsAt != _state.Now)
            {
                _corridors.Clear();
                _corridorsAt = _state.Now;
                string player = _state.PlayerSideId;
                foreach (TaskForce t in _state.TaskForces)
                {
                    if (!t.AtSea || t.SideId != player)
                        continue;
                    BaseDefinition home = null;
                    double best = double.MaxValue;
                    foreach (BaseDefinition b in _state.Definition.bases)
                    {
                        if (b.kind == BaseKind.AirBase || _state.OwnerOf(b.id) != player)
                            continue;
                        double nm = GeoPoint.DistanceNm(t.Position, _state.Position(b));
                        if (nm < best)
                            (best, home) = (nm, b);
                    }
                    if (home != null)
                        _corridors.Add((t, _state.Position(home)));
                }
            }
            foreach (var (group, home) in _corridors)
                if (SegmentNm(at, group.Position, home) < ClearNm)
                    return group;
            return null;
        }

        // The distance (nm) from `p` to the segment a-b, measured flat round `p` (as SatellitePass.DistanceNm).
        public static double SegmentNm(GeoPoint p, GeoPoint a, GeoPoint b)
        {
            double k = 60 * Math.Cos(p.Lat * Math.PI / 180);
            double ax = (a.Lon - p.Lon) * k, ay = (a.Lat - p.Lat) * 60, bx = (b.Lon - p.Lon) * k, by = (b.Lat - p.Lat) * 60;
            double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
            double t = len <= 0 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / len));
            double x = ax + t * dx, y = ay + t * dy;
            return Math.Sqrt(x * x + y * y);
        }

        // A group of these classes as sensors see it: a submarine contact when all are submarines, else a surface one (Detection.KindOf).
        public ContactKind KindOf(IEnumerable<string> classes) =>
            classes.Any() && classes.All(u => _catalog.IsSubmarine(u)) ? ContactKind.Submarine : ContactKind.Surface;

        // --- Where, by what it is for ------------------------------------------------------------------------------

        // The sea region under a place (the sectors of the Command tab; null without them: the whole map is one).
        public string RegionAt(GeoPoint at) => _state.Sectors?.SectorAt(at);

        // A region's middle (its label point: its sea pixel farthest from land and the other regions), or null.
        public GeoPoint? MiddleOf(string region) =>
            region != null && _state.Sectors is SectorMap map && map.Index(region) is int i && i >= 0 && i < map.Labels.Length ? map.Labels[i] : (GeoPoint?)null;

        private bool InRegion(GeoPoint at, string region) => region == null || RegionAt(at) == region;

        // The side's own waters: a region that holds one of its naval bases or lies within OpenOceanNm of one (its middle measured);
        // any other is open ocean. Without regions: wherever it has a naval base.
        public bool OwnWaters(string sideId, string region)
        {
            GeoPoint? middle = MiddleOf(region);
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (b.kind != BaseKind.NavalBase || _state.OwnerOf(b.id) != sideId)
                    continue;
                GeoPoint at = _state.Position(b);
                if (region == null || RegionAt(at) == region || middle is GeoPoint m && GeoPoint.DistanceNm(at, m) <= OpenOceanNm)
                    return true;
            }
            return false;
        }

        // ((Rework P4, B1: "it sails from the nearest supplied port of its side in that sea (Cast.Story)") The supplied port of `sideId` nearest
        // `at` whose way out lies in the same sea (a port across land sails nothing there); null: none. Story dates its sailing as for any
        // arrival born at sea.)
        // (For `arrival`: its navy's own port first, one within its home range of `at` (the US and Soviet navies: any), else as before.)
        internal BaseDefinition NearestPortTo(string sideId, GeoPoint at, Arrival arrival = null)
        {
            NavGrid nav = Nav;
            List<BaseDefinition> ports = PortsOf(sideId).Where(b => !Starved(_state, b) && (nav == null || nav.SameSea(EgressOf(b), at)))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
            return (arrival == null ? null : ports.FirstOrDefault(b => OwnPort(arrival, b) && GeoPoint.DistanceNm(_state.Position(b), at) <= HomeWaters.RangeNm))
                   ?? ports.FirstOrDefault();
        }

        // The side's ports and naval bases (held, not airfields).
        private IEnumerable<BaseDefinition> PortsOf(string sideId) =>
            _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == sideId);

        // One place an arrival may be put: a port (PortId) or a point at sea (At) and the base it sailed from (FromId).
        public struct Spot
        {
            public string PortId, FromId;
            public GeoPoint? At;
        }

        // Where `arrival` may arrive, in the order they are tried: its saved place, then the sea candidates (on the approach to
        // its goal, nearest the goal first; off its bases in the region; on its lanes there; a submarine's on his lanes far from his bases and, in
        // open ocean, the region's middle), then its ports of the region, then its ports elsewhere, nearest first. A starved base is no place and
        // sails nothing; a coastal template only within Commander.CoastalNm of the base it sails from. At most MostCandidates.
        public List<Spot> Candidates(Arrival arrival)
        {
            var places = new List<Spot>();
            if (arrival.PortId != null || arrival.At != null)
                places.Add(new Spot { PortId = arrival.PortId, At = arrival.At, FromId = arrival.FromId });
            places.AddRange(Others(arrival));
            return places;
        }

        // ((The candidates of an arrival are built once per arrival per round, not in Decide's PickPlace and again in Place)
        // Candidates, the arrival's other places (all but its saved one) kept for the minute of the game they were found in: the rhythm's Decide
        // and the cast's PlaceDue in the same round share them (the approach's path search included). Its saved place in front, as Candidates.
        private readonly Dictionary<Arrival, List<Spot>> _places = new Dictionary<Arrival, List<Spot>>();
        private DateTime _placesAt = DateTime.MinValue;

        private List<Spot> Places(Arrival arrival)
        {
            if (_placesAt != _state.Now)
            {
                _places.Clear();
                _placesAt = _state.Now;
            }
            if (!_places.TryGetValue(arrival, out List<Spot> others))
                _places[arrival] = others = Others(arrival);
            var places = new List<Spot>(others.Count + 1);
            if (arrival.PortId != null || arrival.At != null)
                places.Add(new Spot { PortId = arrival.PortId, At = arrival.At, FromId = arrival.FromId });
            places.AddRange(others);
            return places;
        }

        // (The tests' count of the other places built: once per arrival per round.)
        internal int PlacesBuilt { get; private set; }

        private List<Spot> Others(Arrival arrival)
        {
            PlacesBuilt++;
            var places = new List<Spot>();
            string side = arrival.SideId;
            GroupTemplateDefinition template = GroupTemplates.ById(_state, arrival.TemplateId);
            bool sub = KindOf(arrival.Classes) == ContactKind.Submarine;
            bool coastal = template != null && (template.coastal || template.kind == "patrol");
            List<BaseDefinition> ports = PortsOf(side).Where(b => !Starved(_state, b) && OnItsFront(arrival, b)).ToList();
            NavGrid nav = Nav;
            int depth = sub ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
            if (!arrival.InPort)
            {
                // ((C12) A point is a place only on open water, in its base's sea and its goal's (WaterRefusal): moved onto open water
                // within 30 nm by sea when it is not, else left out.)
                void Sea(GeoPoint p, BaseDefinition from)
                {
                    if (from == null || places.Count >= MostCandidates)
                        return;
                    if (nav != null && !nav.IsOpenWater(p, depth))
                    {
                        if (!(nav.OpenWaterNear(p, 30, depth) is GeoPoint open))
                            return;
                        p = open;
                    }
                    if (coastal && GeoPoint.DistanceNm(p, _state.Position(from)) > Commander.CoastalNm)
                        return;
                    if (!AtHome(arrival, p))
                        return;
                    if (WaterRefusal(p, sub, from, arrival.Goal) != null)
                        return;
                    places.Add(new Spot { At = p, FromId = from.id });
                }
                // (The nearest of its ports in that point's sea: (C12) a port across land sails nothing there.)
                BaseDefinition Nearest(GeoPoint p) => ports.Where(b => nav == null || nav.SameSea(EgressOf(b), p))
                    .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), p)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
                if (arrival.Goal is GeoPoint goal && nav != null)
                {
                    BaseDefinition from = ports.Where(b => nav.SameSea(EgressOf(b), goal))
                        .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), goal)).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
                    if (from != null && nav.FindPath(EgressOf(from), goal) is List<GeoPoint> path && path.Count >= 2)
                        // ((A surface group arrives in open ocean only by sailing from its own waters) An
                        // arrival for a region keeps to it on the approach too (an approach to a landing's goal, Approach, the whole path).
                        foreach (GeoPoint p in LaneNetwork.Samples(path, ApproachStepNm).OrderBy(p => GeoPoint.DistanceNm(p, goal)))
                            if (arrival.Purpose == ArrivalPurpose.Approach || InRegion(p, arrival.Region))
                                Sea(p, from);
                }
                foreach (BaseDefinition b in ports.Where(b => InRegion(_state.Position(b), arrival.Region)))
                    for (int bearing = 0; bearing < 360; bearing += 45)
                    {
                        GeoPoint p = GeoPoint.Offset(_state.Position(b), bearing, OffBaseNm);
                        if (InRegion(p, arrival.Region))
                            Sea(p, b);
                    }
                if (_context?.Lanes?.Network is LaneNetwork network)
                {
                    foreach (LaneSegment segment in network.SegmentsOf(side))
                        if (InRegion(segment.Mid, arrival.Region))
                            Sea(segment.Mid, Nearest(segment.Mid));
                    if (sub && _state.PlayerSideId is string player)
                        foreach (LaneSegment segment in network.SegmentsOf(player))
                            if (InRegion(segment.Mid, arrival.Region)
                                && !_state.Definition.bases.Any(b => _state.OwnerOf(b.id) == player && GeoPoint.DistanceNm(_state.Position(b), segment.Mid) < FarFromHisBasesNm))
                                Sea(segment.Mid, Nearest(segment.Mid));
                }
                if (sub && !OwnWaters(side, arrival.Region) && MiddleOf(arrival.Region) is GeoPoint middle)
                    Sea(middle, Nearest(middle));
            }
            GeoPoint? near = arrival.Goal ?? MiddleOf(arrival.Region) ?? (places.Count > 0 ? places[0].At : null);
            // (Its navy's own ports first (US and Soviet: any), then the others in its home waters.)
            IEnumerable<BaseDefinition> ByNear(IEnumerable<BaseDefinition> those) =>
                (near is GeoPoint n ? those.OrderBy(b => OwnPort(arrival, b) ? 0 : 1).ThenBy(b => GeoPoint.DistanceNm(_state.Position(b), n))
                                    : those.OrderBy(b => OwnPort(arrival, b) ? 0 : 1)).ThenBy(b => b.id, StringComparer.Ordinal);
            foreach (BaseDefinition b in ByNear(ports.Where(b => InRegion(_state.Position(b), arrival.Region) && AtHome(arrival, _state.Position(b))))
                         .Concat(ByNear(ports.Where(b => !InRegion(_state.Position(b), arrival.Region) && AtHome(arrival, _state.Position(b))))))
            {
                if (places.Count >= MostCandidates)
                    break;
                places.Add(new Spot { PortId = b.id });
            }
            return places;
        }

        // (Whether `arrival`'s navy may appear at `p` (HomeWaters; an older save's arrival, the last resort's and a lone landing ship:
        // anywhere).
        internal bool AtHome(Arrival arrival, GeoPoint p) =>
            !HomeWatersOn || arrival.AnyWaters || arrival.Nation == null || Home.Allows(arrival.SideId, arrival.Nation, p);

        // (Whether `b` is a port of `arrival`'s own navy (the US and Soviet navies and an older save's arrival: every port).
        private bool OwnPort(Arrival arrival, BaseDefinition b) => !HomeWatersOn || Home.Own(arrival.SideId, arrival.Nation, b);

        // ((A landing ship decided for one front must not arrive on the other) A landing ship's port is one of its front's
        // (AiFronts.North, which counts it by its home): any port for every other arrival. (A home stock's: its own port only, the last
        // resort's too (Rhythm.HomeStock).)
        // ((Rework P4, B6) A reinforcement's: a port within Rhythm.ReinforceNm of its target's place (its Goal), in that place's sea.)
        private bool OnItsFront(Arrival arrival, BaseDefinition b) =>
            arrival.Purpose == ArrivalPurpose.Home ? b.id == arrival.PortId
            : arrival.Purpose == ArrivalPurpose.Reinforce ? arrival.Goal is GeoPoint goal && GeoPoint.DistanceNm(_state.Position(b), goal) <= Rhythm.ReinforceNm
                                                            && (Nav == null || Nav.SameSea(EgressOf(b), goal))
            : arrival.Purpose != ArrivalPurpose.LandingShips || AiFronts.North(b) == arrival.North;

        // ((Rework P2/P3, builder 4: F7's "add an enemy group ... off the base at sea") The sea points OffBaseNm off `b` on the eight bearings
        // Candidates tries, each moved onto open water within 30 nm (a submarine's depth for `submarine`); those with none left out, ((C12:
        // the F7 rows included) and those not in the base's own sea (WaterRefusal: a lake, a bay with no way out, the far side of an
        // isthmus), so the "untested" row too places only on water with a way out.
        public List<GeoPoint> OffBasePoints(BaseDefinition b, bool submarine)
        {
            var points = new List<GeoPoint>();
            NavGrid nav = Nav;
            int depth = submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;
            for (int bearing = 0; bearing < 360; bearing += 45)
            {
                GeoPoint p = GeoPoint.Offset(_state.Position(b), bearing, OffBaseNm);
                if (nav != null && !nav.IsOpenWater(p, depth))
                {
                    if (!(nav.OpenWaterNear(p, 30, depth) is GeoPoint open))
                        continue;
                    p = open;
                }
                if (WaterRefusal(p, submarine, b) == null)
                    points.Add(p);
            }
            return points;
        }

        // ((Rework P8, package R1: NATO's big new groups for Europe always sail from Norfolk or Halifax across the Atlantic,
        // never made in front of the player, never placed in Europe instead) A crossing template (CrossingTemplate: a capital or surface
        // action template of a navy of the campaign's "crossFrom" ports) is never placed in a "crossTo" region but as a crossing (purpose
        // Crossing; F7's Test rows as they please). Every other campaign has no "crossTo": nothing changes there.
        internal bool CrossingBarred(Arrival arrival, GeoPoint at) =>
            // (The campaign's "crossTo" looked at first: the other campaigns pay for no sector lookup.)
            CrossingsOn && _state.Definition.ai?.crossTo?.Count > 0 && arrival.Purpose != ArrivalPurpose.Crossing && arrival.Purpose != ArrivalPurpose.Test
            && CrossTo(_state, RegionAt(at)) && CrossingTemplate(_state, GroupTemplates.ById(_state, arrival.TemplateId));

        // ((R1) The tests' switch for the rule-off demonstration: on in the game.)
        internal static bool CrossingsOn = true;

        // (R1) A region of the campaign's "crossTo".
        public static bool CrossTo(CampaignState state, string region) =>
            region != null && state.Definition.ai?.crossTo is List<string> to && to.Count > 0 && to.Contains(region);

        // (R1) The navies that cross: those of the "crossFrom" ports (Red Storm Rising: the US and Canada).
        public static IEnumerable<string> CrossingNavies(CampaignState state) =>
            (state.Definition.ai?.crossFrom ?? new List<string>()).Select(id => state.Base(id)?.nation).Where(n => n != null).Distinct();

        // (R1) A big new group's template of a crossing navy: of kind capital or surfaceAction (in Red Storm Rising us_cv and us_sag; no Canadian
        // template is either).
        public static bool CrossingTemplate(CampaignState state, GroupTemplateDefinition t) =>
            t != null && (t.kind == "capital" || t.kind == "surfaceAction") && state.Definition.ai?.crossTo?.Count > 0
            && (t.nations ?? new List<string>()).Any(n => CrossingNavies(state).Contains(n));

        // Why `arrival` can't be put at `place` now (null: it can).
        public string Refusal(Arrival arrival, Spot place)
        {
            // ((R1) A crossing template in a crossing region: it crosses instead.)
            GeoPoint? spot = place.PortId != null ? (_state.Base(place.PortId) is BaseDefinition berth ? _state.Position(berth) : (GeoPoint?)null) : place.At;
            if (spot is GeoPoint barredAt && CrossingBarred(arrival, barredAt))
                return "it crosses from America";
            if (place.PortId != null)
            {
                BaseDefinition port = _state.Base(place.PortId);
                if (port == null || _state.OwnerOf(port.id) != arrival.SideId)
                    return "not its port";
                if (LeftToday(arrival, port))
                    return $"a group of its left {port.name} within {LeftPortHours:0} h";
                if (Starved(_state, port))
                    return $"{port.name} starved";
                // ((Rework P4, common: "No P4 rule ... reinforces in a region in its quiet") A reinforcement waits out the quiet of its port's
                // region, within its hours (Rhythm.Reinforce drops it after).)
                if (arrival.Purpose == ArrivalPurpose.Reinforce && _state.AiSides.TryGetValue(arrival.SideId, out SideAiState quiet) && quiet != null
                    && Rhythm.Quiet(_state, quiet, Rhythm.RegionKey(_state, _state.Position(port))))
                    return "in Back's quiet";
                // (Nor under a pass of his satellites in progress, as the last resort's port and a removal at sea:
                // the pass's ShipsAt would show a group that was not there when it began.)
                if (PortRefusal(port) is string refused)
                    return refused;
                // ((C11: a port arrival is not placed in a port within 300 nm of a mover of his) The last resort keeps its own rule.)
                GeoPoint where = _state.Position(port);
                foreach (Mover m in His())
                    if (GeoPoint.DistanceNm(m.Position, where) < ArriveClearNm)
                        return $"{m.Name} within {ArriveClearNm:0} nm";
                return SatelliteOverNow(where) ? "under a satellite pass of his now" : null;
            }
            if (!(place.At is GeoPoint at))
                return "no place";
            BaseDefinition from = _state.Base(place.FromId);
            if (from == null || _state.OwnerOf(from.id) != arrival.SideId)
                return "sailed from no base of its side";
            if (Starved(_state, from))
                return $"{from.name} starved";
            return SeaRefusal(at, arrival.Classes, from, arrival.Goal);
        }

        // ((Rework P8, package R) Why a group of `sideId` the game master makes outside the rhythm's arrivals (a crossing, a troop convoy) can't be
        // made in port `port` now: the port test every port arrival passes (Refusal's: its side's, not starved, nothing of his looking at it, no
        // mover of his within ArriveClearNm, no satellite pass of his over it), without the rhythm's own day and quiet rules. Null: it can.
        public string MakeInPortRefusal(string sideId, BaseDefinition port)
        {
            if (port == null || _state.OwnerOf(port.id) != sideId)
                return "not its port";
            if (Starved(_state, port))
                return $"{port.name} starved";
            if (PortRefusal(port) is string refused)
                return refused;
            GeoPoint where = _state.Position(port);
            foreach (Mover m in His())
                if (GeoPoint.DistanceNm(m.Position, where) < ArriveClearNm)
                    return $"{m.Name} within {ArriveClearNm:0} nm";
            return SatelliteOverNow(where) ? "under a satellite pass of his now" : null;
        }

        // --- Deciding an arrival ------------------------------------------------------------------------------------------------------

        // (An arrival is decided ahead and saved.) One arrival of `sideId` for `region` (null: anywhere), for `purpose`: a template of the
        // side drawn by weight (of `kind` when given; in open ocean a submarine one, unless the purpose is an approach to `goal`; one `allow` lets
        // through; coastal ones only where the region holds one of its bases), its classes drawn per slot (a size in its range, each slot to its
        // least, then any slot with room), none whose strength is over `maxStrength` (shrunk to its least, else another template), its place picked
        // from the candidates (the first passing the test now, else the first), due at `due` (now). Seeded from the game's seed, the side, the
        // purpose, the region, the minute and its number. Null when no template fits (nothing is saved then). `portId`: its port given ahead (a
        // home stock's, Rhythm.HomeStock), the one its places are built for.
        // ((R2: an arrival is drawn to FIT THE GAP) `fit`: the strength it should come nearest (the rhythm's gap): of
        // every template allowed and every size of it (Fit), the one nearest `fit` without passing `maxStrength`; the templates' weights choose only
        // among those that fit about equally well (within a quarter of `fit` of the nearest), those at least `fitLeast` first. ((P4)
        // builder A's `minStrength` floor went: the counter's kind comes under the band's floor, Rhythm.Draw's second arrival making up the rest.)
        public Arrival Decide(string sideId, string region, ArrivalPurpose purpose, string kind = null, GeoPoint? goal = null, bool inPort = false,
                              DateTime? due = null, Func<GroupTemplateDefinition, bool> allow = null, double maxStrength = double.MaxValue, double? fit = null,
                              double fitLeast = 0, string portId = null, bool lastResort = true, bool his = false)
        {
            if (!GameMasterSide(_state, sideId))
                return null;
            // ((1.0.1 package 5, item 19: the enemy's fleet adapts to the size of the player's) An everyday,
            // home, peak, distraction, crossing or reinforcement arrival never takes its warships afloat past the cap (Rhythm.Room: the
            // difficulty's 1.2 / 1.5 / 1.8 times his side's): none left, nothing decided; else a draw that would pass it gives way to the next
            // template (Made).
            int? room = Rhythm.Capped(purpose) ? Rhythm.Room(_state, sideId) : null;
            if (room is int left && left <= 0)
            {
                CapRefused++;
                return null;
            }
            // ((1.0.1 package 6: subs held to their own share, at most a quarter of its warships) Its warships and
            // submarines afloat and decided, for the submarine share (Rhythm.SubmarinesFit), wherever the cap holds.)
            (int Warships, int Submarines)? fleet = room != null ? Rhythm.Fleet(_state, _catalog, sideId) : null;
            SideAiState ai = MemoryOf(sideId);
            // ((P9: his command gets its own numbering) `his`: drawn at his own command in Career (a group of his
            // command its target, his port, his operation): its seed numbered by his command's own count (SideAiState.HisArrivalsMade), never
            // the side-wide one, so arrivals drawn at the allies in between (the brake, the battle elsewhere, deliveries sailing) never shift
            // which group comes at him. Outside Career no group is his command's (`his` false): the side-wide numbering exactly as before.)
            bool own = his && HisOwnNumbering;
            // ((1.0.1, game master takeover, package 2, M2) A lane raider numbered by its own count (SideAiState.LaneArrivalsMade, its
            // id below 0): it never shifts the side-wide numbering, so which group any other arrival draws is as without it.)
            bool lane = purpose == ArrivalPurpose.Lane;
            string number = lane ? "l" + ai.LaneArrivalsMade.ToString(CultureInfo.InvariantCulture)
                : own ? "h" + ai.HisArrivalsMade.ToString(CultureInfo.InvariantCulture) : ai.ArrivalsMade.ToString(CultureInfo.InvariantCulture);
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{sideId}:cast:{purpose}:{region}:{_state.Now:yyyyMMddHHmm}:{number}"));
            // (The kind-by-where rule is for arrivals at sea: one in port (the reserve's) may be any template.)
            // ((Rebalance trial) A peak's capital group (Rhythm.PeakCapital) may come in open ocean too.)
            bool open = !OwnWaters(sideId, region) && purpose != ArrivalPurpose.Approach && !inPort
                        && !(Rhythm.PeakCapitalOn && purpose == ArrivalPurpose.Peak && kind == "capital");
            bool ownCoast = region == null ? PortsOf(sideId).Any() : PortsOf(sideId).Any(b => RegionAt(_state.Position(b)) == region);
            // ((R1) Drawn for no region (a distraction's capital group, an operation's reinforcement): the crossing rule looks at
            // the region of its goal instead. Only in a campaign with "crossTo".)
            string barRegion = region ?? (goal is GeoPoint aimedAt && _state.Definition.ai?.crossTo?.Count > 0 ? RegionAt(aimedAt) : null);
            List<GroupTemplateDefinition> all = GroupTemplates.Of(_state, sideId)
                .Where(t => (kind == null || t.kind == kind) && (!open || t.kind == "submarine") && (!(t.coastal || t.kind == "patrol") || ownCoast)
                            && (allow == null || allow(t)) && Buildable(t)
                            // ((Rework P8, package R1) Never a crossing template drawn for a crossing region: it crosses, Rhythm.Crossings.)
                            && !(CrossingsOn && purpose != ArrivalPurpose.Crossing && purpose != ArrivalPurpose.Test && CrossTo(_state, barRegion) && CrossingTemplate(_state, t)))
                .ToList();
            // ((Within 1,000 nm) Only templates of a navy at home at the point the group is drawn for (HomeWaters: its goal, else
            // the port given, else the region's middle; the US and Soviet navies anywhere), and at the place it appears (Others keeps only those,
            // a template with none left gives way to the next). None at all: the last resort, any template as before (AnyWaters, counted).
            GeoPoint? point = DrawPoint(region, goal, portId);
            List<GroupTemplateDefinition> templates = HomeWatersOn ? all.Where(t => Home.NationFor(sideId, t, point) != null).ToList() : all;
            bool placeless = false;
            Arrival Made(GroupTemplateDefinition template, List<string> classes, List<int> slots, bool anyWaters)
            {
                // ((1.0.1 package 6) Past the submarine share: a submarine template gives way to the next; a surface template's submarine
                // slot comes empty (its other ships as drawn).)
                if (fleet is (int warships, int submarines))
                {
                    int addW = classes.Count(u => Rhythm.WarshipClass(_state, u)), addS = classes.Count(u => Rhythm.SubmarineClass(_state, _catalog, u));
                    if (addS > 0 && !Rhythm.SubmarinesFit(warships + addW, submarines + addS))
                    {
                        if (template.kind == "submarine" || classes.All(u => Rhythm.SubmarineClass(_state, _catalog, u)))
                        {
                            SubmarineShareRefused++;
                            return null;
                        }
                        bool paired = slots.Count == classes.Count;
                        for (int i = classes.Count - 1; i >= 0; i--)
                            if (Rhythm.SubmarineClass(_state, _catalog, classes[i]))
                            {
                                classes.RemoveAt(i);
                                if (paired)
                                    slots.RemoveAt(i);
                            }
                        SubmarineSlotsEmptied++;
                    }
                }
                // ((1.0.1 package 5, item 19) Past the cap: the next template.)
                if (room is int space && classes.Count(u => Rhythm.WarshipClass(_state, u)) > space)
                {
                    CapRefused++;
                    return null;
                }
                var arrival = new Arrival
                {
                    SideId = sideId, TemplateId = template.id, Region = region, Purpose = purpose, Goal = goal, InPort = inPort,
                    Decided = _state.Now, Due = due ?? _state.Now,
                    // ((The home stock's port given before its places are built, so the round's cache holds that port.)
                    PortId = portId,
                    Nation = anyWaters || !HomeWatersOn ? NationOfTemplate(sideId, template) : Home.NationFor(sideId, template, point),
                    AnyWaters = anyWaters,
                };
                arrival.Classes.AddRange(classes);
                // (A navy held to its home waters with no place there for it: the next template.)
                if (!anyWaters && HomeWatersOn && !HomeWaters.Superpower(arrival.Nation) && Places(arrival).Count == 0)
                {
                    placeless = true;
                    return null;
                }
                arrival.Id = lane ? -++ai.LaneArrivalsMade : ++ai.ArrivalsMade;
                if (own && !lane)
                    arrival.His = ++ai.HisArrivalsMade;
                PickPlace(arrival);
                arrival.Navies.AddRange(Enumerable.Repeat(arrival.Nation, classes.Count));
                Mix(arrival, template, slots, point, maxStrength, fit, fitLeast);
                ai.Arrivals.Add(arrival);
                return arrival;
            }
            Arrival Drawn(List<GroupTemplateDefinition> those, bool anyWaters)
            {
                while (those.Count > 0)
                {
                    GroupTemplateDefinition template;
                    List<string> classes;
                    var slots = new List<int>();
                    if (fit is double gap)
                    {
                        (template, classes, slots) = Fit(those, rng, maxStrength, gap, fitLeast,
                                                         kindFirst: KindFirstOn && (purpose == ArrivalPurpose.Everyday || purpose == ArrivalPurpose.Peak));
                        if (template == null)
                            return null;
                    }
                    else
                    {
                        template = GroupTemplates.Pick(rng, those, Weight);
                        classes = Draw(template, rng, maxStrength, slots);
                        if (classes == null)
                        {
                            those.Remove(template);
                            continue;
                        }
                    }
                    if (Made(template, classes, slots, anyWaters) is Arrival made)
                        return made;
                    those.Remove(template);
                }
                return null;
            }
            bool none = templates.Count == 0;
            // ((Rebalance trial) Where an ally's navy is at home at the point, the superpower's templates at SuperpowerDraw.)
            _favoured = HomeWatersOn && templates.Any(t => !HomeWaters.Superpower(Home.NationFor(sideId, t, point)))
                ? new HashSet<GroupTemplateDefinition>(templates.Where(t => HomeWaters.Superpower(Home.NationFor(sideId, t, point)))) : null;
            string traced = FitTrace == null || purpose != ArrivalPurpose.Everyday ? null
                : $"DECIDE asked kind={kind ?? "any"} open ocean={open} filter={(allow != null)}: side has [{Kinds(GroupTemplates.Of(_state, sideId))}] after the rules [{Kinds(all)}] at home there [{Kinds(templates)}]";
            Arrival drawn = Drawn(templates, anyWaters: false);
            if (traced != null)
            {
                traced += drawn == null ? " -> none" : " -> " + (GroupTemplates.Of(_state, sideId).FirstOrDefault(t => t.id == drawn.TemplateId)?.kind ?? "?");
                FitTrace[traced] = (FitTrace.TryGetValue(traced, out int seen) ? seen : 0) + 1;
            }
            _favoured = null;
            // (The last resort: no template of a navy at home there at all, or none of them with a place there. `lastResort` false: a caller
            // with a wider ask of its own to try next (another kind, any kind: Rhythm.Draw, SubmarinePeak, HomeStock), null instead, so that a
            // navy at home there comes of the nearest kind before one from far away.)
            if (drawn == null && lastResort && HomeWatersOn && all.Count > 0 && (none || placeless))
                drawn = Drawn(all, anyWaters: true);
            return drawn;
        }

        // ((1.0.1 package 5, item 19) How many draws the cap refused (the tests' and the long run's readout).)
        internal int CapRefused { get; private set; }

        // ((1.0.1 package 6) Submarine templates the submarine share refused, and surface draws whose submarine slot it emptied.)
        internal int SubmarineShareRefused { get; private set; }
        internal int SubmarineSlotsEmptied { get; private set; }

        // (The rule's switch, for the tests' "fails with the rule off" only: on in the game.)
        internal bool HomeWatersOn { get; set; } = true;

        // ((P9) His command's own numbering's switch, for the tests' "fails with the rule off" only: on in the game.)
        internal static bool HisOwnNumbering = true;

        // ((P9) The number an arrival's later draws are keyed by (its mix, its due spacing, its search box): "h" and its number in
        // his command's own count when drawn at him (Arrival.His), else its side-wide id as before (an older save's arrivals and every arrival
        // outside Career).
        internal static string DrawNo(Arrival arrival) =>
            arrival.His > 0 ? "h" + arrival.His.ToString(CultureInfo.InvariantCulture) : arrival.Id.ToString(CultureInfo.InvariantCulture);

        // (The point a group is drawn for: its goal (his group, an objective), else the port given (a home stock's, a reinforcement's),
        // else the region's middle; null: anywhere.)
        private GeoPoint? DrawPoint(string region, GeoPoint? goal, string portId) =>
            goal ?? (_state.Base(portId) is BaseDefinition port ? _state.Position(port) : MiddleOf(region));

        // A template's navy when no home waters hold it (the last resort, an older build): the first it lists, else the side's first.
        private string NationOfTemplate(string sideId, GroupTemplateDefinition template) =>
            template.nations != null && template.nations.Count > 0 ? template.nations[0] : _state.NationOf(sideId, null);

        // ((About 1 in 3) The share of the groups it places that take one or two ships of a second navy.
        public const double MixedShare = 1.0 / 3;

        // ((About 1 in 3; submarine groups are never mixed; the lead or capital ship of a group is never the second
        // navy's) On its own seeded roll (the game, the side, the arrival's number), about MixedShare of the groups take one or two ships of a
        // second navy: one at home where the group is drawn for (else where it appears), or the side's US or Soviet navy. Only escorts (a slot
        // after the core, or a core-only template's ships after the first), never a submarine or capital ship, never a group of one or a
        // submarine group, never more than half the group (the flag the larger part's; at exactly half, as 1 of 2 or 2 of 4, the lead's navy's:
        // Flags.OfTaskForce breaks a tie by the first ship). Each swapped ship takes a class
        // of the same role from that navy's templates, the same kind first, then the nearest kind (its slot of that role, else its escorts); a
        // navy with no such class is no second navy; none, the group stays one navy's. Over `maxStrength` with the swap: one navy's.
        private void Mix(Arrival arrival, GroupTemplateDefinition template, List<int> slots, GeoPoint? point, double maxStrength, double? fit, double fitLeast)
        {
            if (!MixingOn || template == null || template.kind == "submarine" || arrival.Classes.Count < 2 || slots == null || slots.Count != arrival.Classes.Count
                || KindOf(arrival.Classes) == ContactKind.Submarine)
                return;
            var rng = new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(_state)}:{arrival.SideId}:mix:{DrawNo(arrival)}"));
            if (rng.NextDouble() >= MixedShare)
                return;
            MixTally.Rolled++;
            bool coreOnly = template.slots.Count == 1;
            int lead = slots.IndexOf(0);
            var swappable = Enumerable.Range(0, arrival.Classes.Count)
                .Where(i => i != lead && (coreOnly || slots[i] > 0) && !_catalog.IsSubmarine(arrival.Classes[i]) && !CapitalClass(arrival.Classes[i])).ToList();
            int most = Math.Min(swappable.Count, arrival.Classes.Count / 2);
            if (most <= 0)
            {
                MixTally.NoEscort++;
                return;
            }
            // (The second navy at home both where the group is drawn for and where it appears (its place or port,
            // picked before this): a US group drawn for off Japan but sailing from a port far from any Japanese harbour takes no Japanese ship.)
            GeoPoint? placed = arrival.At ?? (_state.Base(arrival.PortId) is BaseDefinition port ? _state.Position(port) : (GeoPoint?)null);
            GeoPoint? where = point ?? placed;
            string superpower = Home.SuperpowerOf(arrival.SideId);
            var seconds = new List<(string Nation, Dictionary<int, List<(string Unit, double Weight)>> Fills)>();
            foreach (string n in _state.Definition.Side(arrival.SideId)?.nations ?? new List<string>())
            {
                if (n == arrival.Nation || !(n == superpower || Home.Allows(arrival.SideId, n, where) && (!MixAtPlaceToo || placed == null || Home.Allows(arrival.SideId, n, placed))))
                    continue;
                var fills = new Dictionary<int, List<(string Unit, double Weight)>>();
                foreach (int i in swappable)
                    if (FillFor(arrival.SideId, n, template, coreOnly ? "escort" : template.slots[slots[i]].role) is List<(string Unit, double Weight)> able)
                        fills[i] = able;
                if (fills.Count > 0)
                    seconds.Add((n, fills));
            }
            if (seconds.Count == 0)
            {
                MixTally.NoSecondNavy++;
                return;
            }
            var second = seconds[rng.Next(seconds.Count)];
            int count = Math.Min(Math.Min(most, second.Fills.Count), 1 + rng.Next(2));
            var swapped = new List<string>(arrival.Classes);
            var picked = second.Fills.Keys.OrderBy(i => i).OrderBy(_ => rng.Next()).Take(count).ToList();
            // (No rebalancing: a ship of about her strength takes her place, by weight among those within a quarter of it, else the nearest;
            // a swap that takes the group over its cap, under the floor it met, or off the gap it was fitted to (by more than Fit's own
            // quarter of it) is not made.)
            foreach (int i in picked)
            {
                double was = StrengthOf(new[] { arrival.Classes[i] });
                List<(string Unit, double Weight)> able = second.Fills[i];
                var near = able.Where(c => Math.Abs(StrengthOf(new[] { c.Unit }) - was) <= was / 4 + 1e-9).ToList();
                swapped[i] = near.Count > 0 ? GroupTemplates.Pick(rng, near, c => c.Weight).Unit
                                            : able.OrderBy(c => Math.Abs(StrengthOf(new[] { c.Unit }) - was)).ThenBy(c => c.Unit, StringComparer.Ordinal).First().Unit;
            }
            double before = StrengthOf(arrival.Classes), after = StrengthOf(swapped);
            if (after > maxStrength + 1e-9 || before >= fitLeast - 1e-9 && after < fitLeast - 1e-9
                || fit is double gap && Math.Abs(after - gap) > Math.Abs(before - gap) + gap / 4 + 1e-9)
            {
                MixTally.Dropped++;
                return;
            }
            arrival.Classes.Clear();
            arrival.Classes.AddRange(swapped);
            foreach (int i in picked)
                arrival.Navies[i] = second.Nation;
        }

        // (The mixing's switch, for the tests' "fails with the rule off" only: on in the game.)
        internal bool MixingOn { get; set; } = true;

        // (Why rolled mixes came to nothing, for the long run's readout only (not saved): the roll passed (Rolled), no
        // escort to swap (NoEscort), no second navy at home there with a class of that role (NoSecondNavy), the swap refused for the draw's cap,
        // floor or fitted gap (Dropped).)
        internal (int Rolled, int NoEscort, int NoSecondNavy, int Dropped) MixTally;

        // (The second navy's check where the group appears as well: off for the tests' "fails with the rule off" only.)
        internal bool MixAtPlaceToo { get; set; } = true;

        // The kinds in order of nearness (a swapped escort's class is looked for in the same kind's templates first).
        private static int KindIndex(string kind) => Array.IndexOf(GroupTemplateDefinition.Kinds, kind);

        // A class of `nation`'s templates of `sideId` filling `role` in a group of `template`'s kind: of its templates (never submarine ones;
        // patrol or coastal ones only for a patrol group), the same kind first, then the nearest; in each a slot of that role, else (an escort's
        // role) its escort slots (any slot after the core, or a core-only template's core); never a submarine or capital class. Null: none.
        private List<(string Unit, double Weight)> FillFor(string sideId, string nation, GroupTemplateDefinition template, string role)
        {
            bool patrol = template.coastal || template.kind == "patrol";
            List<GroupTemplateDefinition> sources = GroupTemplates.Of(_state, sideId)
                .Where(t => t.nations != null && t.nations.Contains(nation) && t.kind != "submarine" && (patrol || !(t.coastal || t.kind == "patrol")) && Buildable(t))
                .OrderBy(t => Math.Abs(KindIndex(t.kind) - KindIndex(template.kind))).ThenBy(t => t.id, StringComparer.Ordinal).ToList();
            bool boats = role == "boats";
            foreach (bool exact in new[] { true, false })
                foreach (GroupTemplateDefinition t in sources)
                    for (int s = 0; s < t.slots.Count; s++)
                    {
                        GroupSlotDefinition slot = t.slots[s];
                        bool fits = exact ? slot.role == role
                                    : slot.role != "sub" && (boats ? slot.role == "boats" || t.slots.Count == 1 && t.kind == "patrol"
                                                                    : slot.role != "boats" && (s > 0 || t.slots.Count == 1 && t.kind != "patrol"));
                        if (!fits || exact && s == 0)
                            continue;
                        List<(string Unit, double Weight)> able = Classes(slot).Where(c => !_catalog.IsSubmarine(c.Unit) && !CapitalClass(c.Unit)).ToList();
                        if (able.Count > 0)
                            return able;
                    }
            return null;
        }

        // A carrier or capital ship (as the rhythm's capital template reads it), never a submarine.
        private bool CapitalClass(string unit) =>
            _catalog.Ship(unit) is ShipSpec spec && !_catalog.IsSubmarine(unit)
            && (spec.HasRole("Carrier") || spec.HasRole("CVS") || spec.DisplacementT >= Commander.CapitalTonnes);

        // ((R2) The template and classes nearest `gap` in strength without passing `maxStrength`: each template's every
        // size drawn once (DrawSized, its own seeded draw of classes, cut down to the cap if over); the nearest found, those within a quarter of
        // `gap` of it kept, and one of them picked by its template's weight (a template's sizes share its weight, so a template with many sizes
        // is not favoured). (null, null): none under the cap. FitDraws mixes of classes are drawn at each size (a size's one draw may be heavy).
        public const int FitDraws = 4;
        // ((Rebalance trial, a 240-war rerun: the everyday arrivals were 77 % submarines before and after the draw
        // weights changed, as the nearest size decided and the weights only chose among near equals) `kindFirst`
        // (an everyday or a peak arrival): the KIND first, by its templates' weights (each kind with a draw under the cap, the sum of its
        // templates' Weight), then within that kind the nearest size as before. Still never past `maxStrength`.)
        internal static bool KindFirstOn = true;

        // (Statistics runs only) The kinds each kind-first draw was offered and had under the cap, counted.
        internal static Dictionary<string, int> FitTrace;

        private static string Kinds(IEnumerable<GroupTemplateDefinition> templates) =>
            string.Join(" ", templates.Select(t => t.kind ?? "").Distinct().OrderBy(k => k, StringComparer.Ordinal));

        // Fit samples many sizes and seeds against the same catalogue. Keep only
        // pure derived values for this call. Draw order, weights and sums stay exact.
        private sealed class FitValues
        {
            private readonly Cast _cast;
            private readonly Dictionary<GroupSlotDefinition, (List<(string Unit, double Weight)> Classes, double Weight)> _slots = new();
            private readonly Dictionary<string, double> _strengths = new(StringComparer.Ordinal);
            internal FitValues(Cast cast) => _cast = cast;

            internal (List<(string Unit, double Weight)> Classes, double Weight) For(GroupSlotDefinition slot)
            {
                if (!_slots.TryGetValue(slot, out var value))
                {
                    var classes = _cast.Classes(slot);
                    _slots.Add(slot, value = (classes, classes.Sum(c => c.Weight)));
                }
                return value;
            }

            internal double Strength(IEnumerable<string> classes)
            {
                double sum = 0;
                foreach (string unit in classes)
                {
                    if (!_strengths.TryGetValue(unit, out double strength))
                        _strengths.Add(unit, strength = UnitRatings.Sum(UnitRatings.Class(_cast._catalog, unit)));
                    sum += strength;
                }
                return sum;
            }
        }

        private (GroupTemplateDefinition Template, List<string> Classes, List<int> Slots) Fit(List<GroupTemplateDefinition> templates, Random rng, double maxStrength, double gap, double least,
                                                                                               bool kindFirst = false)
        {
            var found = new List<(GroupTemplateDefinition Template, List<string> Classes, double Strength, double Off, List<int> Slots)>();
            int seed = rng.Next();
            var values = new FitValues(this);
            foreach (GroupTemplateDefinition template in templates)
                for (int size = template.Least; size <= Math.Max(template.Least, template.Most); size++)
                for (int draw = 0; draw < FitDraws; draw++)
                {
                    var sized = new Random(GroupTemplates.Seed($"{seed}:{template.id}:{size}:{draw}"));
                    var slots = new List<int>();
                    if (DrawSized(template, sized, size, maxStrength, slots, values) is List<string> classes
                        && !found.Any(f => f.Template == template && f.Classes.SequenceEqual(classes)))
                    {
                        double strength = values.Strength(classes);
                        found.Add((template, classes, strength, Math.Abs(strength - gap), slots));
                    }
                }
            if (found.Count == 0)
                return (null, null, null);
            if (kindFirst)
            {
                List<string> kinds = found.Select(f => f.Template.kind ?? "").Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
                if (FitTrace != null)
                {
                    string offered = "templates [" + string.Join(" ", templates.Select(t => t.kind ?? "").Distinct().OrderBy(k => k, StringComparer.Ordinal)) + "] under the cap [" + string.Join(" ", kinds) + "]";
                    FitTrace[offered] = (FitTrace.TryGetValue(offered, out int n) ? n : 0) + 1;
                }
                if (kinds.Count > 1)
                {
                    string kind = GroupTemplates.Pick(rng, kinds, k => found.Where(f => (f.Template.kind ?? "") == k).Select(f => f.Template).Distinct().Sum(Weight));
                    found = found.Where(f => (f.Template.kind ?? "") == kind).ToList();
                }
            }
            double nearest = found.Min(f => f.Off);
            var near = found.Where(f => f.Off <= nearest + gap / 4 + 1e-9).ToList();
            // (Those of them at least `least` (the rhythm's band's floor for its target) first: the weights never take it out of the band when one
            // of about the same fit lies in it.)
            if (near.Any(f => f.Strength >= least - 1e-9))
                near = near.Where(f => f.Strength >= least - 1e-9).ToList();
            var pick = GroupTemplates.Pick(rng, near, f => Weight(f.Template) / near.Count(n => n.Template == f.Template));
            return (pick.Template, pick.Classes, pick.Slots);
        }

        // ((1.0.2: subs appear half as often in the game master's spawns) An arrival's template drawn by its weight, a
        // submarine template's at SubmarineDraw of it. Where only submarine templates may come (open ocean) it changes nothing.
        // ((Rebalance trial) SubmarineDraw 0.5 -> 0.25; a surface action
        // template at SurfaceActionDraw (2) of its weight; a superpower's template drawn for an ally's home waters (a navy held to its home
        // waters may come there too: Decide's _favoured) at SuperpowerDraw (2): the US off Japan.)
        public const double SubmarineDraw = 0.25, SurfaceActionDraw = 2, SuperpowerDraw = 2;
        internal static double DrawWeight(GroupTemplateDefinition template) =>
            Math.Max(0.0001, template.weight) * (template.kind == "submarine" ? SubmarineDraw : template.kind == "surfaceAction" ? SurfaceActionDraw : 1);

        // The superpower's templates of the draw under way, where an ally's navy is at home too (null: none favoured).
        private HashSet<GroupTemplateDefinition> _favoured;
        private double Weight(GroupTemplateDefinition template) => DrawWeight(template) * (_favoured?.Contains(template) == true ? SuperpowerDraw : 1);

        // A template whose every slot's least can be filled from classes the catalogue has.
        private bool Buildable(GroupTemplateDefinition template) =>
            template.slots.Count > 0 && template.slots.All(s => s.Least <= 0 || s.classes.Keys.Any(u => _catalog.Ship(u) != null));

        // `template`'s classes drawn: the size in its range, every slot to its least, then a slot with room (weighted by its classes' weights) up
        // to the size, each ship's class weighted in its slot (the core first). Over `maxStrength`: cut down to the slots' leasts (the core kept),
        // else null.
        private List<string> Draw(GroupTemplateDefinition template, Random rng, double maxStrength, List<int> slots = null) =>
            DrawSized(template, rng, Math.Max(template.Least, Math.Min(template.Most, rng.Next(template.Least, template.Most + 1))), maxStrength, slots);

        // The same at a given size. (`slots`, when given, filled with each drawn ship's slot (the mixing's: escorts only).)
        private List<string> DrawSized(GroupTemplateDefinition template, Random rng, int size, double maxStrength, List<int> slots = null, FitValues values = null)
        {
            List<string> drawnClasses = DrawSized(template, rng, size, maxStrength, out List<int> drawnSlots, values);
            if (drawnClasses != null && slots != null)
            {
                slots.Clear();
                slots.AddRange(drawnSlots);
            }
            return drawnClasses;
        }

        private List<string> DrawSized(GroupTemplateDefinition template, Random rng, int size, double maxStrength, out List<int> slots, FitValues values)
        {
            slots = null;
            List<(string Unit, double Weight)> Available(int i) => values == null
                ? Classes(template.slots[i]) : values.For(template.slots[i]).Classes;
            double WeightOf(int i) => values == null
                ? Available(i).Sum(c => c.Weight) : values.For(template.slots[i]).Weight;
            double Strength(IEnumerable<string> names) => values == null ? StrengthOf(names) : values.Strength(names);
            var counts = template.slots.Select(s => Math.Max(0, s.Least)).ToArray();
            while (counts.Sum() < size)
            {
                List<int> room = Enumerable.Range(0, template.slots.Count).Where(i => counts[i] < template.slots[i].Most && Available(i).Count > 0).ToList();
                if (room.Count == 0)
                    break;
                counts[GroupTemplates.Pick(rng, room, WeightOf)]++;
            }
            var drawn = new List<(int Slot, string Unit)>();
            for (int s = 0; s < template.slots.Count; s++)
            {
                List<(string Unit, double Weight)> able = Available(s);
                for (int n = 0; n < counts[s] && able.Count > 0; n++)
                    drawn.Add((s, GroupTemplates.Pick(rng, able, c => c.Weight).Unit));
            }
            List<string> classes = drawn.Select(d => d.Unit).ToList();
            if (classes.Count == 0)
                return null;
            slots = drawn.Select(d => d.Slot).ToList();
            if (Strength(classes) <= maxStrength)
                return classes;
            // (Over the top: the extra ships off, the last drawn first, down to each slot's least.)
            for (int i = drawn.Count - 1; i >= 0 && Strength(drawn.Select(d => d.Unit)) > maxStrength; i--)
                if (drawn.Count(d => d.Slot == drawn[i].Slot) > Math.Max(i == 0 ? 1 : 0, template.slots[drawn[i].Slot].Least))
                    drawn.RemoveAt(i);
            classes = drawn.Select(d => d.Unit).ToList();
            slots = drawn.Select(d => d.Slot).ToList();
            return classes.Count > 0 && Strength(classes) <= maxStrength ? classes : null;
        }

        // A slot's classes the catalogue has, with their weights.
        private List<(string Unit, double Weight)> Classes(GroupSlotDefinition slot) =>
            slot.classes.Where(c => c.Value > 0 && _catalog.Ship(c.Key) != null).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, c.Value)).ToList();

        // Its place: the first candidate passing the test now, else the first (placement tries again when it is due).
        // ((K4's up to three arrivals were placed on the same sea point or in the same port at the same minute) An
        // everyday arrival never takes a place another arrival of its side decided this round (any purpose: everyday, home stock, peak; second
        // pass) has taken (Taken, within SameSpotNm); with every place taken, the first free one, else the first. Only the everyday arrival
        // looks: a peak or home-stock arrival keeps its place as before. At the due time (Place) the saved place is tried first, then the
        // others with no such check (a known limit).
        private void PickPlace(Arrival arrival)
        {
            List<Spot> places = Places(arrival);
            List<Arrival> round = arrival.Purpose != ArrivalPurpose.Everyday ? null
                : MemoryOf(arrival.SideId).Arrivals.Where(a => a != arrival && a.GroupId == 0 && a.Decided == _state.Now).ToList();
            bool Free(Spot p) => round == null || !round.Any(a => Taken(a, p));
            Spot pick = places.FirstOrDefault(p => Free(p) && Refusal(arrival, p) == null);
            if (pick.PortId == null && pick.At == null)
                pick = places.FirstOrDefault(Free);
            if (pick.PortId == null && pick.At == null && places.Count > 0)
                pick = places[0];
            arrival.PortId = pick.PortId;
            arrival.At = pick.At;
            arrival.FromId = pick.FromId;
        }

        // How near two sea points count as one place for arrivals decided in one round (PickPlace; a mile let two
        // points a few miles apart still look stacked).
        public const double SameSpotNm = 5;

        // Whether `a`'s saved place is `p`: the same port, or a sea point within SameSpotNm of it.
        private static bool Taken(Arrival a, Spot p) =>
            p.PortId != null ? a.PortId == p.PortId : p.At is GeoPoint at && a.PortId == null && a.At is GeoPoint other && GeoPoint.DistanceNm(at, other) < SameSpotNm;

        private SideAiState MemoryOf(string sideId)
        {
            if (!_state.AiSides.TryGetValue(sideId, out SideAiState ai))
                _state.AiSides[sideId] = ai = new SideAiState { SideId = sideId };
            return ai;
        }

        // --- Placing ------------------------------------------------------------------------------------------------------------------

        // The side's arrivals due placed (Run): each at the first of its places that passes the test; none, it waits; LastResortHours after it was
        // due, the last resort.
        private void PlaceDue(string sideId, SideAiState ai)
        {
            // ((Rework P8, package R1) Not a crossing's: made at its own ports only, by the rhythm (Rhythm.Crossings). ((Package 2) Nor a troop
            // convoy's escort: made with its convoy or not at all, TroopConvoys.)
            foreach (Arrival arrival in ai.Arrivals.Where(a => a.GroupId == 0 && a.Due <= _state.Now && a.Purpose != ArrivalPurpose.Crossing && a.Purpose != ArrivalPurpose.Escort)
                         .OrderBy(a => a.Due).ThenBy(a => a.Id).ToList())
                Place(arrival);
        }

        // `arrival` placed now if it can be (its group, else null: it waits). `force` (F7's test row): at its saved place, or its first candidate,
        // whatever the test says.
        public TaskForce Place(Arrival arrival, bool force = false)
        {
            if (arrival == null || arrival.GroupId != 0)
                return null;
            List<Spot> places = Places(arrival);
            bool sub = KindOf(arrival.Classes) == ContactKind.Submarine;
            foreach (Spot place in places)
                if (force ? place.PortId != null || place.At is GeoPoint sea && WaterRefusal(sea, sub, _state.Base(place.FromId), arrival.Goal) == null
                          : Refusal(arrival, place) == null)
                    // ((C12) Forced (F7's "untested" row) past every test but the water's.)
                    return Make(arrival, place, force ? "forced" : place.PortId != null ? "port" : "sea");
            // (The last resort too takes a port no group of its side left today first; with none such, any (it must always find
            // a place in the end).)
            // ((Rework P4, B6) A reinforcement takes no last resort: its own ports near the target, or none.)
            // (Its navy's home waters first; none passing, any as before (placement never fails for it).)
            // ((Rework P8, package R1) Never a crossing template's in a crossing region: it crosses, CrossingBarred.)
            if ((_state.Now - arrival.Due).TotalHours >= LastResortHours && arrival.Purpose != ArrivalPurpose.Reinforce && arrival.Purpose != ArrivalPurpose.Crossing
                && (LastResort(arrival.SideId, arrival.Classes, b => OnItsFront(arrival, b) && !LeftToday(arrival, b) && AtHome(arrival, _state.Position(b)) && !CrossingBarred(arrival, _state.Position(b)))
                    ?? LastResort(arrival.SideId, arrival.Classes, b => OnItsFront(arrival, b) && AtHome(arrival, _state.Position(b)) && !CrossingBarred(arrival, _state.Position(b)))
                    ?? LastResort(arrival.SideId, arrival.Classes, b => OnItsFront(arrival, b) && !LeftToday(arrival, b) && !CrossingBarred(arrival, _state.Position(b)))
                    ?? LastResort(arrival.SideId, arrival.Classes, b => OnItsFront(arrival, b) && !CrossingBarred(arrival, _state.Position(b)))) is BaseDefinition rear)
                return Make(arrival, new Spot { PortId = rear.id }, "last resort");
            return null;
        }

        // ((Rework P8, package R1) A crossing's group made in port at `port` (its caller has asked MakeInPortRefusal), as any arrival is made.)
        internal TaskForce PlaceInPort(Arrival arrival, BaseDefinition port) =>
            arrival == null || arrival.GroupId != 0 || port == null ? null : Make(arrival, new Spot { PortId = port.id }, "port");

        // ((R5b: no group leaves and comes back for the same region on the same day, by place) Whether an everyday or
        // peak arrival would come into port `b` within a day of a group of its side leaving the map from it (RhythmState.LeftPort; (S3)
        // a rolling LeftPortHours, not the calendar date: a group gone at 23:30 lets none in at 00:30). The home stock is not held by it:
        // Rhythm.HomeStock already waits out the day a group left its region (RemovedFor), and a base's kept groups never leave.
        private bool LeftToday(Arrival arrival, BaseDefinition b) =>
            arrival.Purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Peak && b != null
            && _state.AiSides.TryGetValue(arrival.SideId, out SideAiState ai) && ai != null && ai.Rhythm.LeftPort.TryGetValue(b.id, out DateTime left)
            && (_state.Now - left).TotalHours < LeftPortHours;

        // (S3) How long a port a group left the map from takes no everyday or peak arrival (LeftToday).
        public const double LeftPortHours = 24;

        // (It must never be unable to arrive.) The supplied port of the side farthest from everything of the player's (his movers and
        // his bases), whatever was looked at before, unless something of his is within look range of it now or a satellite pass of his is over
        // it at this minute; (then the next farthest that passes; none: null, the next plan). (Supplied ports
        // only, never a starved one (a base the player has cut off or emptied gets no new units until it is supplied again): with
        // none supplied, null, and the arrival waits until one is.) `allow`: the ports it may use (a landing ship's front, a home stock's port).
        public BaseDefinition LastResort(string sideId, IList<string> classes = null, Func<BaseDefinition, bool> allow = null)
        {
            List<BaseDefinition> ports = PortsOf(sideId).Where(b => (allow == null || allow(b)) && !Starved(_state, b)).ToList();
            string player = _state.PlayerSideId;
            var his = His().Select(m => m.Position).Concat(_state.Definition.bases.Where(b => _state.OwnerOf(b.id) == player).Select(b => _state.Position(b))).ToList();
            return ports.OrderByDescending(b => his.Count == 0 ? 0 : his.Min(p => GeoPoint.DistanceNm(p, _state.Position(b))))
                .ThenBy(b => b.id, StringComparer.Ordinal)
                .FirstOrDefault(b => PortRefusal(b, lookedIgnored: true) == null && !SatelliteOverNow(_state.Position(b)));
        }

        // The arrival's group made at `place` (as a delivery makes its ships, no message): its hulls named, filled, the year's
        // loadout, a full wing, marked the cast's (Hull.CastAdded), their base's stock target raised, no stock brought; the group as
        // GroupTemplates.Name names it, its template kept. In port, berthed now; at sea, as if it had sailed from its base (SailedFrom, SailedAt
        // by the distance at its map speed, that distance's fuel used, a course on toward its goal).
        private TaskForce Make(Arrival arrival, Spot place, string how)
        {
            BaseDefinition home = _state.Base(place.PortId ?? place.FromId);
            if (home == null)
                return null;
            // ((C6) Born at sea: the base its story sails it from, and when (Story).)
            DateTime sailedAt = default;
            double sailedNm = 0;
            if (place.PortId == null && place.At is GeoPoint born)
            {
                (home, sailedAt, sailedNm) = Story(arrival, home, born);
                place.FromId = home.id;
            }
            Placing?.Invoke(arrival, place, how);
            var group = new TaskForce { Id = _state.NextId(), SideId = arrival.SideId, TemplateId = arrival.TemplateId };
            if (place.PortId != null)
            {
                group.PortId = home.id;
                group.Position = _state.Position(home);
                group.InPortSince = _state.Now;
            }
            else
            {
                group.Position = place.At.Value;
                group.SailedFrom = home.id;
            }
            _state.TaskForces.Add(group);
            for (int i = 0; i < arrival.Classes.Count; i++)
            {
                string unit = arrival.Classes[i];
                ShipSpec spec = _catalog.Ship(unit);
                if (spec == null)
                    continue;
                var hull = new Hull { Id = _state.NextShipId(), UnitIni = unit, HomeId = home.id, CastAdded = true };
                // (Each ship under the navy it was drawn as (a stand-in hull its group's, a mixed ship her own), before she is named
                // (the name list is her flag's). An older save's arrival: her class's, as before.)
                if (arrival.Navies.Count == arrival.Classes.Count && !string.IsNullOrEmpty(arrival.Navies[i]))
                    hull.Nation = arrival.Navies[i];
                Shipyards.NameHull(_state, _catalog, hull, arrival.SideId);
                Shipyards.HullLoadout(_catalog, hull, _state.Now.Year);
                Logistics.Fill(hull, spec);
                group.Ships.Add(hull);
                Logistics.AddShipStores(Logistics.TargetFor(_state, home.id), _catalog, spec, home.kind == BaseKind.NavalBase, hull.Loadout, hull);
            }
            if (group.Ships.Count == 0)
            {
                _state.TaskForces.Remove(group);
                return null;
            }
            GroupTemplateDefinition template = GroupTemplates.ById(_state, arrival.TemplateId);
            if (template != null)
            {
                List<Hull> ordered = GroupTemplates.Ordered(_state, _catalog, template, group.Ships);
                group.Ships.Clear();
                group.Ships.AddRange(ordered);
                group.TemplateSize = group.Ships.Count;
                group.Name = GroupTemplates.Name(_state, _catalog, template, arrival.SideId, group.Ships[0], group);
            }
            else
                group.Name = group.Ships[0].Name;
            group.SpeedKnots = Logistics.SpeedOf(group, _catalog);
            group.Nation = Flags.OfTaskForce(_state, _catalog, group, _state.NationOf(arrival.SideId, home.nation));
            if (place.At is GeoPoint at)
                Sailed(group, at, arrival.Goal, sailedAt, sailedNm);
            arrival.GroupId = group.Id;
            // ((The arrival's strength is not counted twice in the round it is placed) A group the rhythm counted as due in its
            // region is counted there from now on: the commander's gate lets it go at its target without counting it again. ((Package 2) A lane
            // raider's too.)
            if (arrival.Purpose is ArrivalPurpose.Everyday or ArrivalPurpose.Peak or ArrivalPurpose.Lane)
                MemoryOf(arrival.SideId).Rhythm.CommittedIn[group.Id] = arrival.Region ?? "";
            arrival.PlacedAt = _state.Now;
            arrival.PlacedHow = how;
            arrival.PortId = place.PortId;
            arrival.At = place.At;
            arrival.FromId = place.FromId;
            // ((Rework P: aboard on arrival) A big group's commander from the first minute, from the reserve first (known faces).)
            EnemyCommanders.Aboard(_state, _catalog, group);
            return group;
        }

        // A group born at sea at `at`: sailed at `sailedAt` (Story), `nm` of fuel used for the way, a course on to `goal`.
        private void Sailed(TaskForce group, GeoPoint at, GeoPoint? goal, DateTime sailedAt, double nm)
        {
            group.SailedAt = sailedAt;
            foreach (Hull hull in group.Ships)
                if (_catalog.Ship(hull.UnitIni) is ShipSpec spec && !spec.Nuclear && spec.EnduranceNm > 0)
                    hull.Fuel = Math.Max(0, hull.Fuel - nm / spec.EnduranceNm);
            if (goal is GeoPoint g && _context?.Orders != null)
                _context.Orders.SetCourse(group, g, append: false, enterPort: false);
        }

        // ((C6: the story of a group born at sea; T must not fall inside a window when his recon flight had
        // Vladivostok under its eye and saw no sailing) The base a group born at `at` sailed from (IntelReports tells "sailed from X at T"), when
        // and how far it came: the base its place was picked for (`first`) or, if he has looked at that one since it would have sailed, another
        // supplied port of its side in that sea (and, for a coastal template, within Commander.CoastalNm), nearest first, that he has not looked at
        // since (ForcesAt, ShipsAt, his looked-at circles and swept segments over it: WatchedSince); none such: of those the one farthest from
        // everything of his (as LastResort measures) that he has not looked at since the floor (LookedHours back), else the
        // farthest dated before every look of his at it we hold (LooksAt), a sample's minutes earlier, not pushed past the floor. The way
        // is the sea route from its way out at the group's map speed (a straight line without a route). The track itself is not tested: an
        // arrival must always find a place.
        private (BaseDefinition From, DateTime At, double Nm) Story(Arrival arrival, BaseDefinition first, GeoPoint at)
        {
            NavGrid nav = Nav;
            double knots = 0;
            foreach (string unit in arrival.Classes)
                if (_catalog.Ship(unit) != null)
                    knots = knots == 0 ? _catalog.ShipSpeedKnots(unit) : Math.Min(knots, _catalog.ShipSpeedKnots(unit));
            knots = Math.Max(1, knots * MapScale.ShipFactor);
            (DateTime At, double Nm) Way(BaseDefinition b)
            {
                GeoPoint start = EgressOf(b);
                double nm = nav?.FindPath(start, at) is List<GeoPoint> path && path.Count >= 2 ? NavGrid.LengthNm(path) : GeoPoint.DistanceNm(start, at);
                return (_state.Now.AddHours(-nm / knots), nm);
            }
            var (sailed, way) = Way(first);
            // (Its navy's own port first (the US and Soviet navies: any): its place's base when that is one, else the nearest own port
            // in that sea within its home range he has not looked at since; then as before. Never a reason for it not to be placed.)
            bool Own(BaseDefinition b) => OwnPort(arrival, b);
            if (Own(first) && !WatchedSince(first, sailed))
                return (first, sailed, way);
            GroupTemplateDefinition template = GroupTemplates.ById(_state, arrival.TemplateId);
            bool coastal = template != null && (template.coastal || template.kind == "patrol");
            List<BaseDefinition> others = PortsOf(arrival.SideId)
                .Where(b => b != first && !Starved(_state, b) && (nav == null || nav.SameSea(EgressOf(b), at))
                            && (!coastal || GeoPoint.DistanceNm(_state.Position(b), at) <= Commander.CoastalNm))
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
            if (!Own(first))
            {
                foreach (BaseDefinition b in others.Where(b => Own(b) && GeoPoint.DistanceNm(_state.Position(b), at) <= HomeWaters.RangeNm))
                {
                    var (when, nm) = Way(b);
                    if (!WatchedSince(b, when))
                        return (b, when, nm);
                }
                if (!WatchedSince(first, sailed))
                    return (first, sailed, way);
            }
            foreach (BaseDefinition b in others)
            {
                var (when, nm) = Way(b);
                if (!WatchedSince(b, when))
                    return (b, when, nm);
            }
            string player = _state.PlayerSideId;
            var his = His().Select(m => m.Position).Concat(_state.Definition.bases.Where(b => _state.OwnerOf(b.id) == player).Select(b => _state.Position(b))).ToList();
            List<BaseDefinition> rears = others.Prepend(first)
                .OrderBy(b => Own(b) ? 0 : 1)
                .ThenByDescending(b => his.Count == 0 ? 0 : his.Min(p => GeoPoint.DistanceNm(p, _state.Position(b)))).ThenBy(b => b.id, StringComparer.Ordinal).ToList();
            // (Never dated more than LookedHours back (an old ForcesAt would date it days back, before the war even):
            // the farthest of them he has not looked at since that floor, at its way's time; none, the farthest. (Not the takeover as the
            // floor: at a takeover this minute it would date the sailing now, 100 nm off its port.)))
            DateTime floor = _state.Now.AddHours(-LookedHours);
            BaseDefinition rear = rears.FirstOrDefault(b => !WatchedSince(b, floor));
            bool watched = rear == null;
            rear ??= rears[0];
            var (rearAt, rearNm) = rear == first ? (sailed, way) : Way(rear);
            // (Watched even since the floor: dated before his looks there, as before, but not pushed back past the floor by them; its way's own
            // time, by distance, stands.)
            if (watched && LooksAt(rear) is DateTime earliest && earliest.AddMinutes(-SampleMinutes) < rearAt)
                rearAt = earliest.AddMinutes(-SampleMinutes) < floor ? (floor < rearAt ? floor : rearAt) : earliest.AddMinutes(-SampleMinutes);
            return (rear, rearAt, rearNm);
        }

        // Whether he has looked at port `b` since `since`: its sighting's ForcesAt or ShipsAt, or a circle or swept segment of his looked-at
        // history whose surface reach took the port in (ships leave port on the surface) and lasted until then or later.
        private bool WatchedSince(BaseDefinition b, DateTime since)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return false;
            SideIntel intel = _state.IntelOf(player);
            if (intel.Bases.TryGetValue((_state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen)
                && (seen.ForcesAt is DateTime forces && forces >= since || seen.ShipsAt is DateTime ships && ships >= since))
                return true;
            GeoPoint where = _state.Position(b);
            foreach (LookedAt look in intel.Looked)
                if (look.Until >= since && Over(look, where))
                    return true;
            return false;
        }

        // The earliest look of his at port `b` we hold (its sighting's ForcesAt and ShipsAt, the start of each circle over it); null: none.
        private DateTime? LooksAt(BaseDefinition b)
        {
            string player = _state.PlayerSideId;
            if (player == null)
                return null;
            SideIntel intel = _state.IntelOf(player);
            DateTime? earliest = null;
            void Seen(DateTime? t)
            {
                if (t is DateTime at && (earliest == null || at < earliest.Value))
                    earliest = at;
            }
            if (intel.Bases.TryGetValue((_state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen))
            {
                Seen(seen.ForcesAt);
                Seen(seen.ShipsAt);
            }
            GeoPoint where = _state.Position(b);
            foreach (LookedAt look in intel.Looked)
                if (Over(look, where))
                    Seen(look.From);
            return earliest;
        }

        private static bool Over(LookedAt look, GeoPoint where) =>
            look.SurfaceNm > 0 && (look.Was is GeoPoint was ? SegmentNm(where, was, look.At) : GeoPoint.DistanceNm(look.At, where)) <= look.SurfaceNm;

        // --- Landing ships, aircraft, carrier wings -------------------------------------------------------

        // ((Rework P6, A2) The landing ships once kept at four a front ("the wishes' job, until P6") are gone: the game master's landings are
        // made whole in port, EnemyLandings.MakeForce. An older save's LandingShips arrival still due is placed as any.)

        // (Of `classes`, those of a navy at home at `at` (HomeWaters; the US and Soviet navies anywhere); none such, all of them.)
        internal List<string> LandingClassesAt(string sideId, List<string> classes, GeoPoint at)
        {
            List<string> here = HomeWatersOn ? classes.Where(u => Home.Allows(sideId, Home.NationOfClass(sideId, u), at)).ToList() : classes;
            return here.Count > 0 ? here : classes;
        }

        // ((C1: aircraft that only moved are not lost) A squadron's aircraft counted together with its detachments':
        // a flight that lands at another field of its side goes into its squadron's detachment there (AirOperations.Land, DetachmentAt: ParentId
        // the root squadron) and folds back when it comes home, so a diversion is no loss and no field is refilled above its start. Found once a
        // round: each root's detachments' aircraft summed (_detached).
        private readonly Dictionary<int, int> _detached = new Dictionary<int, int>();

        private void CountDetachments(string sideId)
        {
            _detached.Clear();
            foreach (Squadron s in _state.Squadrons)
                if (s.SideId == sideId && s.ParentId != 0 && s.DetachedFromHullId == 0)
                    _detached[s.ParentId] = (_detached.TryGetValue(s.ParentId, out int n) ? n : 0) + Own(s);
        }

        // ((1.0.1, the squadron rule for every side) Only the side's own aircraft are counted for its records, never the game master's arrivals
        // (Airframe.CastAdded), whichever squadron of their type they joined: those are never given back, as the ships it brings.)
        private static int Own(Squadron s) => s.Airframes.Count(a => !a.CastAdded);

        private int Aircraft(Squadron s) => Own(s) + (_detached.TryGetValue(s.Id, out int n) ? n : 0);

        // Each squadron's strength and type as first found, and its field's last loss (a squadron with fewer aircraft than at the last round, its
        // detachments' counted in).
        private void Keep(string sideId, SideAiState ai)
        {
            CountDetachments(sideId);
            foreach (Squadron s in _state.Squadrons)
            {
                // ((1.0.1 package 6, M3) Not the game master's own squadrons (Squadron.CastAdded): no record, so never
                // refilled (AircraftBack) nor taken for a type it started with (Rhythm.AirTypes), as the ships it brings are never refilled.)
                // ((1.0.1, the squadron rule for every side) By each aircraft (Airframe.CastAdded, Own), never the squadron: its arrivals join the
                // side's squadron of their type where there is one; a squadron of its arrivals alone has none of its own, so no record.)
                if (s.SideId != sideId || s.AirliftOf != null || s.ParentId != 0 || s.DetachedFromHullId != 0)
                    continue;
                int count = Aircraft(s);
                if (!ai.Squadrons.TryGetValue(s.Id, out SquadronRecord record))
                {
                    string type = s.Airframes.Where(a => !a.CastAdded).GroupBy(a => a.UnitIni).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();
                    if (type == null)
                        continue;
                    ai.Squadrons[s.Id] = new SquadronRecord { Start = count, Type = type, Seen = count };
                    continue;
                }
                if (count < record.Seen && s.BaseId != null)
                    ai.FieldLostAt[s.BaseId] = _state.Now;
                record.Seen = count;
            }
        }

        // (A squadron under its strength of the start, on a field its side holds, not starved, not looked at in 12 h, gets
        // aircraft back: a quarter of the field's starting aircraft a day at most, starting Back hours after its last loss.) Ready airframes of
        // its type, the field's stock target raised for them, no stock brought, nothing told. Never new squadrons, never any taken away here
        // ((1.0.1 package 6) those are the air arrivals and the air trim: AI/RhythmAirCap, AI/CastAir).
        // ((C1) A squadron's count is its own and its detachments' (Aircraft): its start is never passed when they fold back.)
        // ((1.0.1 package 6: managed the same way, and removed and spawned like ships) Within its air cap only: no more
        // given back than the side's AirRoom (Rhythm.AirRoom: the cap less its land aircraft; null, no cap, as before), every other rule as it was.)
        public void AircraftBack(string sideId, SideAiState ai, double backHours = DefaultBackHours)
        {
            CountDetachments(sideId);
            int? room = Rhythm.AirRoom(_state, sideId);
            if (room <= 0)
                return;
            foreach (Squadron s in _state.Squadrons.Where(q => q.SideId == sideId).ToList())
            {
                if (room <= 0)
                    return;
                if (!ai.Squadrons.TryGetValue(s.Id, out SquadronRecord record) || Aircraft(s) >= record.Start || !(_state.Base(s.BaseId) is BaseDefinition field)
                    || _state.OwnerOf(field.id) != sideId || Starved(_state, field) || PortRefusal(field, aircraft: true) != null)
                    continue;
                if (ai.FieldLostAt.TryGetValue(field.id, out DateTime lost) && (_state.Now - lost).TotalHours < backHours)
                    continue;
                int start = _state.Squadrons.Where(q => q.SideId == sideId && q.BaseId == field.id && ai.Squadrons.ContainsKey(q.Id)).Sum(q => ai.Squadrons[q.Id].Start);
                int cap = Math.Max(1, (int)Math.Ceiling(AircraftBackShare * start));
                if (!ai.FieldBack.TryGetValue(field.id, out FieldBackDay day) || day.Day != _state.Now.Date)
                    ai.FieldBack[field.id] = day = new FieldBackDay { Day = _state.Now.Date };
                int give = Math.Min(record.Start - Aircraft(s), cap - day.Given);
                if (room is int left)
                    give = Math.Min(give, left);
                if (give <= 0 || _catalog.Aircraft(record.Type) is not AircraftSpec spec)
                    continue;
                // (Only a field's own squadron has a record (Keep): every one given back counts against the room.)
                room -= give;
                for (int i = 0; i < give; i++)
                    s.Airframes.Add(new Airframe { Id = _state.NextId(), UnitIni = record.Type, Status = AirframeStatus.Ready, TankerFuelT = Tankers.Capacity(_state.Definition, record.Type)?.fuelT ?? 0 });
                Logistics.AddAircraftStores(Logistics.TargetFor(_state, field.id), _catalog, spec, give);
                day.Given += give;
                record.Seen = Aircraft(s);
            }
        }

        // (An enemy carrier short of aircraft goes home as today and is refilled in a supplied port (what CanPayForWing asked of points).)
        // Its carriers' lost aircraft made good in port at a depot of its side that is supplied (CarrierWings.RefillsAt, where AiTask sends a short
        // carrier: the seam left by "the economy goes"). Nothing paid, nothing told.
        public void RefillWings(string sideId)
        {
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != sideId || group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) || !CarrierWings.RefillsAt(_state, port, sideId))
                    continue;
                // ((A wing short at one look and full at the next) Not while the port is looked at or his reach is
                // over it: the aircraft's test, as AircraftBack's (PortRefusal); a later plan then.)
                if (PortRefusal(port, aircraft: true) != null)
                    continue;
                foreach (Hull hull in group.Ships)
                {
                    ShipSpec spec = _catalog.Ship(hull.UnitIni);
                    if (spec == null || !CarrierWings.Tracked(spec, hull) || hull.Wing == null)
                        continue;
                    foreach (var (type, _) in CarrierWings.Full(spec, hull))
                    {
                        int lost = CarrierWings.LostOf(_state, spec, hull, type);
                        if (lost <= 0)
                            continue;
                        CarrierWings.GiveBack(spec, hull, type, lost);
                    }
                    CarrierWings.Tidy(spec, hull);
                }
            }
        }

        // --- Removing ---------------------------------------------------------------------------------

        // Why `group` may not leave now (null: it may):
        // - the game master doesn't run for its side; a contact or a merge waits for the player (nothing leaves under a pending battle);
        // - the player's side holds something on it: a contact (aged ones count), a datum, a reveal, a spotter's hold; an Admiralty offer, order
        //   or operation's phase names it (its group, one of its hulls, its landing); an intel report naming it was made in the last 12 h (Intel/IntelReports.Names);
        // - at sea: within ClearNm of a mover of his, inside his sensors now, or (a surface group) under a pass of his satellites now; in port:
        //   the port test (PortRefusal), or a pass of his satellites over the port now;
        // - not idle: a task other than a station, a patrol, a way home (ReturnTask, a chase or landing homeward is still busy below);
        // - busy: a convoy; flights of its own up or arming (or ashore off its deck); troops aboard; a landing of its (InvasionTask, a landing
        //   mission); a salvo of its own in flight; an attack's arm not yet sent (Rhythm.AttackArm).
        public string RemoveRefusal(TaskForce group)
        {
            if (group == null || !_state.TaskForces.Contains(group))
                return "no such group";
            if (!Active(group.SideId))
                return "the game master doesn't run for its side";
            if (_state.PendingEngagement != null || _state.PendingMerge != null)
                return "a contact waits for the player";
            if (group.Convoy != null)
                return "a convoy";
            string player = _state.PlayerSideId;
            var hulls = new HashSet<int>(group.Ships.Select(s => s.Id));
            if (player != null)
            {
                SideIntel intel = _state.IntelOf(player);
                if (intel.Contacts.ContainsKey(group.Id))
                    return "he holds a contact on it";
                if (intel.Datums.ContainsKey(group.Id))
                    return "he holds a datum on it";
                if (intel.Reveals.Any(r => r.MoverId == group.Id))
                    return "its fire revealed it";
                if (intel.Spotted.ContainsKey(group.Id))
                    return "a spotter of his holds it";
                if (Named(group, hulls) is string named)
                    return named;
                if (IntelReports.Names(_state, player, group.Id))
                    return "an intelligence report names it";
            }
            if (group.AtSea)
            {
                foreach (Mover m in His())
                    if (GeoPoint.DistanceNm(m.Position, group.Position) < ClearNm)
                        return $"within {ClearNm:0} nm of {m.Name}";
                List<string> classes = group.Ships.Select(s => s.UnitIni).ToList();
                if (WatchNow() is Detection.Watch watch && watch.Sees(group.Position, KindOf(classes), Detection.SignatureOf(_catalog, classes), MarginNm()))
                    return "inside his sensors";
                // (A satellite pass of his over it at this minute (its look is written at the pass's end).)
                if (KindOf(classes) != ContactKind.Submarine && SatelliteOverNow(group.Position))
                    return "under a satellite's swath";
            }
            // ((K3: a scouted port keeps its forces 24 hours) Its port's forces looked at within PortKeepHours (PortKept), then the
            // port test's look range now.)
            else if (PortKept(_state.Base(group.PortId)) is string kept)
                return kept;
            else if (PortRefusal(_state.Base(group.PortId)) is string port)
                return port;
            // ((C4: a removal checks a satellite pass in progress over the port, as an arrival in port does) The pass's count is
            // written at its end: a group gone in the middle of it would be missing from it.)
            else if (_state.Base(group.PortId) is BaseDefinition berth && SatelliteOverNow(_state.Position(berth)))
                return "under a satellite pass of his now";
            // (A port-activity report of his on its port within LookedHours counts as a look, as a report naming the
            // group does (IntelReports.Names): his next report must not show the port's count fallen with no "sailed from". (K3: within
            // PortKeepHours.))
            else if (player != null && IntelReports.OnBase(_state, player, group.PortId, PortKeepHours))
                return "an intelligence report on its port";
            SideAiState ai = _state.AiSides.TryGetValue(group.SideId, out SideAiState memory) ? memory : null;
            AiTask task = ai?.TaskOf(group.Id);
            // ((1.0.1 package 5, "1. Take over at once") An opening landing under way and its cover, from the takeover at day 0 until it is
            // landed, homeward or gone: never trimmed, never left (Rhythm.Trim, Leave).)
            if (task is InvasionTask { Opening: true, Landed: false, Homeward: false }
                || task is CoverLandingTask cover && ai.Tasks.Any(t => t is InvasionTask { Opening: true, Landed: false, Homeward: false } o && o.MoverId == cover.LandingId))
                return "an opening landing of its";
            if (task is InvasionTask || group.Mission?.Kind is MissionKind.LandBeach or MissionKind.Invade)
                return "a landing of its";
            // ((Rework P8, package R1) A crossing, while it sails or waits, until the first peak after it arrived is over (Crossings).)
            if (ai != null && Rhythm.Crossing(ai, group.Id))
                return "a crossing";
            // ((A group that is part of a combined attack stays with it until the attack ends; P5) An arrival placed
            // as an arm of a timed attack still under way and not yet sent at him: Rhythm's cuts and leaves never take it.)
            if (Rhythm.AttackArm(ai, group.Id))
                return "an attack's arm";
            if (!(task == null || task is StationTask || task is PatrolTask || task is ReturnTask || task is InterceptTask { Homeward: true }))
                return $"busy: {task.Describe(_state)}";
            if (_state.Flights.Any(f => hulls.Contains(f.CarrierHullId) || hulls.Contains(f.DetachedFromHullId))
                || _state.PendingFlights.Any(p => hulls.Contains(p.CarrierHullId))
                || _state.Squadrons.Any(q => q.DetachedFromHullId != 0 && hulls.Contains(q.DetachedFromHullId)))
                return "flights of its own up or arming";
            if (_state.GroundUnits.Any(u => hulls.Contains(u.ShipId)))
                return "troops aboard";
            if (_state.Salvos.Any(s => s.GroupId == group.Id))
                return "a salvo of its own in flight";
            return null;
        }

        // An Admiralty offer, order under way or operation's phase (the player's, or one an allied commander holds) naming the group: its id, one
        // of its hulls, its landing.
        private string Named(TaskForce group, HashSet<int> hulls)
        {
            bool Names(AdmiraltyOrder o) =>
                o.Status is OrderStatus.Offered or OrderStatus.Active or OrderStatus.Pending
                && (o.TargetId == group.Id || o.LandingGroupId == group.Id || o.TargetHulls.Any(hulls.Contains));
            if (_state.AdmiraltyOrders.Any(Names))
                return "an Admiralty order names it";
            if (_state.Command?.Held.Any(h => h.Phases.Any(Names)) == true)
                return "an allied operation names it";
            return null;
        }

        // (It never costs or pays anything: no loss logged, no war will ("landing destroyed" included), no Admiralty outcome, no award,
        // no message to anyone. Its task is dropped, its commander goes to the reserve as today.) `group` taken off the map if RemoveRefusal lets
        // it: its AI task dropped, the stores the cast raised its base's target by taken back (Hull.CastAdded), the group gone (its commander to
        // the reserve at EnemyCommanders' next sync; its hulls' names free again for its side, Shipyards.NameHull). Null when gone, else why not.
        public string RemoveQuietly(TaskForce group)
        {
            if (RemoveRefusal(group) is string refused)
                return refused;
            Take(group);
            return null;
        }

        // ((1.0.4, Sim/SupplyRepair: all of them) A group taken off the map as a save from before 1.0.4 loads, whatever the player
        // holds on it (he is told it was withdrawn; what his side holds on it goes with it: contact, datum, reveals, spotter's hold): as
        // RemoveQuietly costs and pays nothing. Not one a contact or a merge waiting for the player holds, one an Admiralty offer, order or
        // operation names, one with a salvo of its own in flight, nor a surprise submarine (it lives in its contact). Whether it went.
        public bool Withdraw(TaskForce group)
        {
            if (group == null || !_state.TaskForces.Contains(group) || group.HiddenSub || group.Convoy != null)
                return false;
            if (_state.PendingEngagement is Engagement pending && (pending.Contacts.Any(m => m.Id == group.Id) || pending.Linked.Contains(group.Id)))
                return false;
            if (_state.Salvos.Any(s => s.GroupId == group.Id))
                return false;
            if (Named(group, new HashSet<int>(group.Ships.Select(s => s.Id))) != null)
                return false;
            if (_state.PlayerSideId is string player)
            {
                SideIntel intel = _state.IntelOf(player);
                intel.Contacts.Remove(group.Id);
                intel.Datums.Remove(group.Id);
                intel.Reveals.RemoveAll(r => r.MoverId == group.Id);
                intel.Spotted.Remove(group.Id);
            }
            Take(group);
            return true;
        }

        private void Take(TaskForce group)
        {
            Leaving?.Invoke(group);
            if (_state.AiSides.TryGetValue(group.SideId, out SideAiState ai))
                ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            foreach (Hull hull in group.Ships.Where(h => h.CastAdded && h.HomeId != null))
                if (_catalog.Ship(hull.UnitIni) is ShipSpec spec && _state.Base(hull.HomeId) is BaseDefinition home)
                {
                    var stores = new BaseStock();
                    Logistics.AddShipStores(stores, _catalog, spec, home.kind == BaseKind.NavalBase, hull.Loadout, hull);
                    Logistics.TargetFor(_state, home.id).Add(stores, -1);
                }
            // ((Rework P7, package F: a name of a ship only taken off the map may return) Each hull's name kept as removed.)
            foreach (Hull hull in group.Ships)
                HullNames.Removed(_state, group.SideId, hull);
            _state.TaskForces.Remove(group);
        }

        // (The first build's MayLeave, called by nothing, went: who leaves and in what order (the cast's own first) is
        // Rhythm.Leave's.)
    }

    // What an arrival is for (the rhythm's reasons; the cast's own: LandingShips; F7's: Test). (Saved by name: a value taken out never
    // shifts the others.)
    internal enum ArrivalPurpose
    {
        Everyday,
        Peak,
        Reserve,
        // ((Nothing produces it yet) A P6 seam: where, by what it is for: on the approach from its base to an
        // objective, the one way a surface group arrives in open ocean; the enemy's own landings are P6's ("The enemy's war").
        // Candidates and Decide already treat it so (the whole approach path, no open-ocean rule). (The first build's Lane, never produced,
        // went: an arrival on one of its lanes is a place, Candidates' lane midpoints, not a purpose.))
        Approach,
        LandingShips,
        Test,
        // ((Rework P6, package D) A game master's distraction's group: an offensive's raider or boat, a demonstration's capital group (Arrival.Box
        // names its box, given once placed: Commander.Distractions). Never counted in a region's share or a peak's (Rhythm.Measure reads only
        // Everyday and Peak): "distractions come on top of the usual enemy strength".)
        Distraction,
        // ((Keep home ports stocked) One small group for an empty naval base, in that port only (Rhythm.HomeStock). Reserve above is
        // the first build's reserve, gone since: kept for an older save's arrivals still due.)
        Home,
        // ((Rework P4, B6: reinforced + the peak) A group gathering in port at his accepted operation's target (Rhythm.Reinforce):
        // in port only, within Rhythm.ReinforceNm of its Goal (the target's place), the nearest first, no last resort, none in Back's quiet;
        // apart from the share (not committed).)
        Reinforce,
        // ((Rework P6, B9) A game master's landing force made whole in its starting port (EnemyLandings.MakeForce): its landing ships and
        // escorts in one group, in port only, at the port the landing chose; apart from the share (not committed).)
        Landing,
        // ((Rework P8, package R1) A crossing's group: made in port at the campaign's first "crossFrom" port that passes the port test, never
        // elsewhere (Rhythm.Crossings; the cast's PlaceDue leaves it alone); apart from the share (not committed).)
        Crossing,
        // ((1.0.1, game master takeover, package 2: one a week per area) A lane raider of a side the game master owns
        // (Commander.LaneRaids): a submarine group, in its own waters perhaps a light group of four ships or fewer, never capital, for a trunk of
        // his (Arrival.Box "laneraid:<trunk>", given once placed by the doorstep's loop, Commander.Doorstep, uncounted there as a doorstep box);
        // placed by the cast's sea test; inside the ship cap; counted in its region while due, as an everyday arrival is (Rhythm.Measure).
        Lane,
        // ((Package 2) A troop convoy's escort group, made in the convoy's port with it (TroopConvoys.Sail: the smallest surface template
        // listing "escort", never capital), in port only, sailing with its convoy (EscortTask); apart from the share (not committed), inside the
        // ship cap. The cast's PlaceDue leaves it alone: it is made at once or not at all.)
        Escort,
    }

    // (Rework P2: an arrival is decided ahead and saved (SideAiState.Arrivals: side, the hulls' classes, the template, the place, the due
    // time, the region it is for): a reload replays it) One group the game master has decided to bring: its number, side, template (null: a lone
    // landing ship), classes, the region it is for (null: anywhere), why, the objective it approaches (Goal), whether it arrives in port only, the
    // landing ships' front (North), when decided and when due; its place as picked (a port, or a point at sea and the base it sailed from); once
    // placed, its group's id, when and how ("port", "sea", "last resort", "forced"). (The first build's ByCast, always
    // true and read by nothing, went; an older save's value is ignored at its load.)
    internal sealed class Arrival
    {
        public int Id;
        // ((P9) Its number in his command's own count when drawn at him in Career (Cast.Decide's `his`), its later draws keyed by it
        // (Cast.DrawNo); 0: drawn by the side-wide numbering (outside Career, at an ally, and in an older save).
        public int His;
        public string SideId, TemplateId, Region;
        public readonly List<string> Classes = new List<string>();
        public ArrivalPurpose Purpose;
        public GeoPoint? Goal;
        public bool InPort;
        // ((Rework P6, A2) The front of an older save's LandingShips arrival still due (none are decided any more): read, never set.)
#pragma warning disable CS0649
        public bool North;
#pragma warning restore CS0649
        public DateTime Decided, Due;
        public string PortId, FromId;
        public GeoPoint? At;
        // ((Rework P3) The group of his it was drawn against (Rhythm: his strongest in its region; 0: none), and whether the commander has sent it
        // at him since it was placed (Commander.SendArrivals).)
        public int TargetId;
        public bool Sent;
        public int GroupId;
        public DateTime PlacedAt;
        public string PlacedHow;
        // ((Rework P4, B1: also plans in port; the counter share) An everyday or peak arrival that waits ahead on his
        // route: the route point it is placed at (its At too, tried first) and waits at (Commander.SendArrivals: the waiting chase). Null: none,
        // and in an older save.
        public GeoPoint? WaitAt;
        // ((Rework P4, B8: both) A doorstep peak's arrival: the box it is for, as a LaneTask's Lane ("subblockade:<his port>", the
        // harbour's; "laneraid:<his trunk>", the raider's), given it once placed (Commander.Doorstep). Null: none, and in an older save.
        public string Box;
        // ((Rework P4, C2) An arrival drawn as an arm of a timed attack (RhythmState.Attacks): its chase is the attack's once placed (Commander.
        // SendArrivals). 0: none, and in an older save.
        public int AttackId;
        // ((Rework P) The navy the group was drawn as (HomeWaters: at home where it was drawn for and where it appears), each ship's
        // navy in the order of Classes (the mixed ships their own; Cast.Make sets Hull.Nation from it), and whether it was the last resort's
        // draw (no template at home there: any, as before, counted by the long run). Null, empty and false in an older save: its ships
        // then fly their classes' flags, as before.
        public string Nation;
        public readonly List<string> Navies = new List<string>();
        public bool AnyWaters;
    }

    // (Rework P2) A squadron of an enemy side as the game master first found it (SideAiState.Squadrons): its aircraft then (Start), its main type,
    // and its count at the last round (Seen: fewer now is a loss at its field, SideAiState.FieldLostAt).
    internal sealed class SquadronRecord
    {
        public int Start, Seen;
        public string Type;
    }

    // (Rework P2) The aircraft given back at a field on one day (SideAiState.FieldBack): at most Cast.AircraftBackShare of its starting ones.
    internal sealed class FieldBackDay
    {
        public DateTime Day;
        public int Given;
    }
}
