using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Taking bases from the sea (0.20, kept simple): a naval assault (Assault, Hold). A task force carrying
    // enough battalions (a landing ship's battalions are its lift, ground.lift: "they are always part of the ship"; red's
    // landing ships 2 each) within InvadeNm of an enemy port for InvadeHours takes it (Capture): the AI's, with AiBattalions for
    // either (until package P). (Since rework I4, and on every save since G3b, the player's landings carry any battalions and fight
    // ashore instead, no hold: Invasions.Ashore.cs; 5 for a port and 15 for a depot before.) Not air bases (an airfield
    // next to its port falls with it). The campaign has no troops ashore for now ("ground.units" empty: removed in 0.20, to
    // come back); so the landing battle and the garrisons below (Land, Decide, Embark, Reinforce) are kept but unused by it.
    // Since 0.22 (bases were passive; garrison size is based on the amount of supplies; coastal units stand in the
    // battle):
    // - a base's land units (DefendersOf): 0 to MostBatteries anti-ship batteries of its nation's list (campaign.json
    //   "ground.garrisons": coastal missiles, else guns), one for each quarter of its stock level (Logistics.Level of its
    //   place's stocks against their targets: a full base 4, one at half 2, under a quarter none); in every battle within
    //   BattleDefencesNm of it, and in its approach's (below), with its fixed garrison of SAM sites and troops (GarrisonOf:
    //   "garrisonSize" by its kind, "airDefence" and "troops" by nation); auto-resolve fights them too. Those destroyed are a battle's losses
    //   only (destroyed batteries in combat do not deplete stocks): the count stays its stock level's;
    // - a landing group making for a base (an Invade mission, an AI InvasionTask) within ApproachNm of it makes it fight
    //   (the contact with the base is made 50 nm away from the landing force; Approaches, Assault): with the player on
    //   either side, a contact, an alert: the base's batteries, its ships in port (sortied, in the contact) and its ready
    //   aircraft (Battles.DefenceSorties) against the landing group (Landing.Approach); once an approach, again after it has
    //   drawn off beyond RearmNm. The battle takes nothing (after the battle, the landing force still needs to
    //   approach within 20 nm to take the port on the campaign map): what is left of the landing sails on and holds as
    //   ever (Hold); its InvadeHours clock starting is a pausing alert for the base's holder (HoldStarted), and the map draws
    //   its countdown on the base (Holds, UI/Map/BaseLayer).
    // Since 0.22:
    // - (a 48 h cooldown for destroyed land units) a base's land units destroyed in a battle stay destroyed
    //   LandLossHours at that place (CampaignState.LandUnitsLost, by base and type): the battles there meanwhile field the
    //   survivors (DefendersOf); then they are back;
    // - (all land units must be destroyed to start the base capture; a new battle at 20 nm; the AI too) the
    //   InvadeHours clock starts only once none of the target's land units stand (LandUnitsLeft: its place's and those of the
    //   airfields its port supplies); a landing within InvadeNm while some do makes another contact against them, at the beach
    //   (Landing.Beach; with the defending ships and aircraft in reach, as the approach's), at most every BeachContactHours;
    // - the clock pauses while defending warships at sea (not submarines, merchants, landing or replenishment
    //   ships) are within InvadeNm of the landing (Hold); the groups that sortied for its defence stay at sea off their port
    //   while the landing is about (CampaignState.Defending: until it is sunk, turned away or beyond RearmNm, or the base
    //   taken), then go back in;
    // - (a landing aborts if the AI loses landing ships below what the invasion needs, for all AI
    //   invasions) every AI landing, the opening ones too, needs its battalions (AssaultRefused
    //   `together`: with those of its side's other landings making for the same base, the openings converging on Sasebo);
    // - the battalions that took a base for the player stay ashore consolidating ConsolidateDays: their
    //   landing ships' lift doesn't count meanwhile (CampaignState.Consolidating, Battalions);
    // - gun batteries reach GunRangeNm, coastal missiles MissileRangeNm, SAM sites by their class
    //   (LandReachNm): auto-resolve, the battle's exit and the strikes on bases go by them.
    // Before 0.20:
    // - landing forces (campaign.json "ground.units"): battalions with a strength, ashore at a base or embarked in
    //   assault ships. Each assault ship class carries some ("ground.lift": a Tarawa 3, an Austin 2, an LST 1). They
    //   embark and disembark in port (Embark, Disembark); a ship sunk takes its troops with it;
    // - garrisons: every base has one (its strength by kind, "ground.garrisonStrength"; reinforced GarrisonPerDay while
    //   held), standing in battles as the land units of its nation ("ground.garrisons": coastal missiles, SAMs, guns,
    //   armour), one per point of strength. Battles within DefencesNm of a base have its coastal defences (anti-ship
    //   and anti-air units); a landing has the whole garrison. Land units destroyed cost the garrison a point each;
    // - a landing (Land): a task force with troops aboard within AssaultNm of an enemy base. It is a battle (the
    //   defences ashore and whatever is within reach at sea), played or auto-resolved; then the troops still afloat fight
    //   what is left of the garrison and the battalions ashore there: attacker strength, raised by naval gunfire support
    //   (the surviving warships' anti-surface ratings, SupportPerAsuw a point, at most SupportCap), against the
    //   defence. Odds from the ratio: evens at EvenRatio, certain from CertainRatio, hopeless below HopelessRatio; both
    //   sides lose strength (LossShare of the other's);
    // - a capture: the base (and the airfield next to it) changes hands with CaptureStockShare of its stocks ((rework N2)
    //   5 %, 50 % before: a fresh capture has no coastal batteries); the troops that landed hold it; the loser's ships in port put to sea for their nearest base, its squadrons fly to their
    //   nearest airfield, its convoys bound there turn away (disband), its battalions there are taken.
    // ((Rework I4) The battle ashore at a port, the player's landings: Invasions.Ashore.cs.)
    internal sealed partial class Invasions
    {
        // (0.22: the ground troops join at 50 nm as well) The places whose land units defend a landing's target with it
        // (DefencesNm of it), and those standing in any other battle (BattleDefencesNm of it).
        public const double AssaultNm = 20, DefencesNm = 50, BattleDefencesNm = 25, CaptureReachNm = 1500;
        public const double InvadeNm = 20, InvadeHours = 4;
        // (PortBattalions: since rework G3b no longer a port's need, only the battalions that make a division ashore.)
        public const int PortBattalions = 5, AiBattalions = 6;
        public const double GarrisonPerDay = 0.5, MinStrength = 0.5, CaptureStockShare = 0.05;
        public const double CapturedGarrisonShare = 0.5;
        // ((0.26, own ratings; re-anchored) SupportPerAsuw 0.02 a point of the game's ASuW, so many of the mod's: 0.02 /
        // UnitRatings.AnchorAsuw (223/284), 0.0255; the same support from the same escorts over the fleet.)
        public const double SupportPerAsuw = 0.02 / UnitRatings.AnchorAsuw, SupportCap = 0.5, LossShare = 0.4, EvenRatio = 1.2, CertainRatio = 3, HopelessRatio = 0.4;
        // A new garrison's strength, as the landing force digs in.
        public const double NewGarrison = 1;
        // (0.22: garrison size is based on the amount of supplies) A base's coastal batteries: at most MostBatteries, one
        // for each BatteryShare of its stock level.
        public const int MostBatteries = 4;
        public const double BatteryShare = 1.0 / MostBatteries;
        // (0.22: the contact with the base is made 50 nm away from the landing force) A landing group within ApproachNm of
        // the base it makes for meets its defence, once until it draws off beyond RearmNm.
        public const double ApproachNm = 50, RearmNm = 60;
        // A ship this damaged is under repair in port: its group doesn't sortie for the base's defence.
        public const double UnderRepair = 0.01;
        // (0.22; see the class comment) Land units destroyed stay so LandLossHours (48 h); a contact at
        // the beach at most every BeachContactHours a landing; an approach found with nothing to fight it taken as known
        // UndefendedMinutes (worked out again every step before); the player's battalions that took a base ashore
        // ConsolidateDays.
        public const double LandLossHours = 48, BeachContactHours = 2, UndefendedMinutes = 30, ConsolidateDays = 3;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Orders _orders;
        private readonly Battles _battles;

        public Invasions(CampaignState state, IUnitCatalog catalog, Orders orders, Battles battles)
        {
            _state = state;
            _catalog = catalog;
            _orders = orders;
            _battles = battles;
            battles.Fought += OnFought;
        }

        // A base taken: the base and the side that took it.
        public event Action<BaseDefinition, string> Captured;

        private GroundDefinition Ground => _state.Definition.ground;

        // --- Garrisons -----------------------------------------------------------------------------------

        public static double FullGarrison(CampaignDefinition definition, BaseDefinition b) =>
            definition.ground.garrisonStrength.TryGetValue(b.kind.ToString(), out double s) ? s : 3;

        // At the start every base has its full garrison.
        public static void SetUp(CampaignState state)
        {
            // A base taken in the war's first days (campaign.json "captured", 0.19): half a garrison, made up as usual.
            foreach (BaseDefinition b in state.Definition.bases)
                state.Garrisons[b.id] = FullGarrison(state.Definition, b) * (b.captured ? CapturedGarrisonShare : 1);
            state.GarrisonsReinforcedThrough = state.Now.Date;
        }

        // The strength defending a base: its garrison and the battalions of its holder ashore there (or at the airfield or
        // port next to it).
        public double DefenceOf(BaseDefinition b)
        {
            string owner = _state.OwnerOf(b.id);
            var place = Place(b).Select(x => x.id).ToList();
            return _state.GarrisonOf(b.id) + _state.GroundUnits.Where(g => !g.Embarked && g.SideId == owner && place.Contains(g.BaseId)).Sum(g => g.Strength);
        }

        // A base and the port or airfield next to it (one place for landing and capture).
        public List<BaseDefinition> Place(BaseDefinition b) => PlaceOf(_state.Definition, b);

        private static List<BaseDefinition> PlaceOf(CampaignDefinition definition, BaseDefinition b)
        {
            var place = new List<BaseDefinition> { b };
            BaseDefinition other = definition.ColocatedAirfield(b) ?? definition.ColocatedPort(b);
            if (other != null)
                place.Add(other);
            return place;
        }

        // The land units standing for a base's defences in a battle (0.22: coastal units stand in the battle): its coastal
        // batteries (Batteries), the first of its nation's list (campaign.json "ground.garrisons": anti-ship launchers, guns,
        // SAMs, in the order they stand), round again when the list is shorter; else the first of its side's nations with one.
        // (Before 0.22: one per point of garrison strength, which the campaign had at 0.)
        // (0.22: ground troops and anti-air missile defences populate the battle) Then its SAM
        // sites and its ground troops (campaign.json "airDefence", "troops", by nation), as many as "garrisonSize" gives its
        // place's kind (GarrisonOf), whatever its stocks.
        // (0.22: a cooldown for destroyed land units) Less those of its place destroyed within
        // LandLossHours (CampaignState.LandUnitsLost): the survivors.
        // (Since the defenders are stored: its place's stored units, batteries first, then its troops, which alone stay derived, less those down
        // LandLossHours. Those destroyed of the store are gone until bought again.)
        public List<string> DefendersOf(BaseDefinition b)
        {
            var (batteries, sams, others, troops) = Standing(b);
            return batteries.Concat(sams).Concat(others).Concat(troops).ToList();
        }

        // A base's batteries alone (its anti-ship missiles and coastal guns, as they stand).
        public List<string> BatteriesOf(BaseDefinition b) => Standing(b).Batteries;

        // Its troops standing now, those down LandLossHours left out.
        public List<string> TroopsAt(BaseDefinition b) => Standing(b).Troops;

        // A base's land units standing now, by kind: its stored batteries, SAM sites and the rest (anti-aircraft guns, radars), and its troops less those of its place
        // destroyed within LandLossHours (by type).
        private (List<string> Batteries, List<string> Sams, List<string> Others, List<string> Troops) Standing(BaseDefinition b)
        {
            var batteries = new List<string>();
            var sams = new List<string>();
            var others = new List<string>();
            if (b == null || _state.OwnerOf(b.id) == null)
                return (batteries, sams, others, new List<string>());
            IReadOnlyList<BaseDefender> stored = StoredAt(b);
            for (int i = 0; i < stored.Count; i++)
                (stored[i].IsBattery ? batteries : stored[i].Kind == DefenderKind.Sam ? sams : others).Add(stored[i].UnitIni);
            return (batteries, sams, others, Survivors(First(Ground.troops, b, GarrisonOf(b).Troops), LostAt(b)));
        }

        // The land units of a base's place destroyed within LandLossHours, by type.
        private Dictionary<string, int> LostAt(BaseDefinition b)
        {
            var lost = new Dictionary<string, int>();
            if (_state.LandUnitsLost.Count == 0)
                return lost;
            var place = new HashSet<string>(Place(b).Select(x => x.id));
            foreach (LandUnitLoss loss in _state.LandUnitsLost.Where(l => l.Until > _state.Now && place.Contains(l.BaseId)))
                lost[loss.UnitIni] = (lost.TryGetValue(loss.UnitIni, out int n) ? n : 0) + 1;
            return lost;
        }

        // `units` but as many of each type as `lost` has (taken off it as they are left out).
        private static List<string> Survivors(List<string> units, Dictionary<string, int> lost)
        {
            if (lost.Count == 0)
                return units;
            var left = new List<string>();
            foreach (string unit in units)
            {
                if (lost.TryGetValue(unit, out int n) && n > 0)
                    lost[unit] = n - 1;
                else
                    left.Add(unit);
            }
            return left;
        }

        // (0.22: all land units must be destroyed to start the base capture) The land units
        // still standing for a base's capture: its place's and those of the airfields its port supplies (they fall with it,
        // Capture), held by its holder.
        public int LandUnitsLeft(BaseDefinition b)
        {
            if (b == null || _state.OwnerOf(b.id) == null)
                return 0;
            var counted = new HashSet<string>();
            int left = 0;
            foreach (BaseDefinition x in CapturePlace(b))
                if (counted.Add((_state.Definition.ColocatedPort(x) ?? x).id))
                    left += DefendersOf(x).Count;
            return left;
        }

        // A base taken and what falls with it: its place (it and the airfield or port next to it) and, for a port, every airfield
        // it supplies held by the same side (0.21: Ching Chuan Kang with Tsoying, Kuantan and Tengah with Singapore).
        public List<BaseDefinition> CapturePlace(BaseDefinition target)
        {
            List<BaseDefinition> place = Place(target);
            string holder = _state.OwnerOf(target.id);
            if (target.kind != BaseKind.AirBase)
                place.AddRange(_state.Definition.bases.Where(a => a.kind == BaseKind.AirBase && a.port == target.id && !place.Contains(a) && _state.OwnerOf(a.id) == holder));
            return place;
        }

        // The most land units a base can put ashore (its place's limit, or (for a campaign.json whose garrison is larger) MostBatteries and its kind's or its
        // depot's garrison): what Battles.LandSpots must find room for (tests, tools/NavCheck).
        public static int MostDefenders(CampaignDefinition definition, BaseDefinition b)
        {
            BaseDefinition main = definition.ColocatedPort(b) ?? b;
            Dictionary<string, GarrisonSize> sizes = definition.ground.garrisonSize;
            bool any = definition.ground.airDefence.Count + definition.ground.troops.Count > 0;
            int airDefence = 0, troops = 0;
            if (main.depot && sizes.TryGetValue($"Depot:{main.side}", out GarrisonSize size) || main.depot && sizes.TryGetValue("Depot", out size) || sizes.TryGetValue(main.kind.ToString(), out size))
                (airDefence, troops) = (size.airDefence, size.troops);
            // ((Troops aren't counted against the limit) They still want a spot each.)
            return Math.Max(LimitsOf(main.kind, main.depot).Places + (any ? troops : 0), (definition.ground.garrisons.Count > 0 ? MostBatteries : 0) + (any ? airDefence + troops : 0));
        }

        // "2 anti-ship batteries, 2 SAM sites and 3 ground units" (what DefendersOf puts ashore). (Coastal guns as such, and its radars and
        // anti-aircraft guns when it has any.)
        public string DescribeDefence(BaseDefinition b)
        {
            if (b == null || _state.OwnerOf(b.id) == null)
                return "nothing ashore";
            var (batteries, sams, others, troops) = Standing(b);
            int guns = batteries.Count(LandGun), ssm = batteries.Count - guns, radars = others.Count(LandRadar), aa = others.Count - radars;
            string Of(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
            var parts = new List<string>();
            if (ssm > 0 || guns == 0)
                parts.Add(Of(ssm, "anti-ship battery", "anti-ship batteries"));
            if (guns > 0)
                parts.Add(Of(guns, "coastal gun", "coastal guns"));
            parts.Add(Of(sams.Count, "SAM site", "SAM sites"));
            if (radars > 0)
                parts.Add(Of(radars, "radar", "radars"));
            if (aa > 0)
                parts.Add(Of(aa, "anti-aircraft gun", "anti-aircraft guns"));
            return $"{string.Join(", ", parts)} and {Of(troops.Count, "ground unit", "ground units")}";
        }

        // (0.22) "2 anti-ship batteries (HY-2), 2 SAM sites (SA-2) and 3 ground units": DescribeDefence with
        // the types of its batteries and SAM sites (the game's names), those of a kind with none left out. (The map's (i): "3 SAM sites (Nike
        // Hercules, Hawk), 1 radar, 3 coastal guns, 3 ground units"; `radarNames` the contact line's: "1 radar (P-18)".)
        public string DescribeDefenceTypes(BaseDefinition b, bool radarNames = true)
        {
            var (batteries, sams, others, troops) = Standing(b);
            return DescribeUnits(batteries.Concat(sams).Concat(others), troops.Count, radarNames);
        }

        // The stored units of a place, `troops` ground units after them, as DescribeDefenceTypes has them.
        public string DescribeUnits(IEnumerable<string> units, int troops, bool radarNames = true, bool commas = false)
        {
            var missiles = new List<string>();
            var guns = new List<string>();
            var sams = new List<string>();
            var radars = new List<string>();
            var aa = new List<string>();
            foreach (string unit in units)
                (LandRadar(unit) ? radars : SamSite(unit) ? sams : LandGun(unit) ? guns : LandRating(unit).Asuw > 0 ? missiles : aa).Add(unit);
            string Of(List<string> list, string one, string many, bool named) =>
                list.Count == 0 ? null : $"{list.Count} {(list.Count == 1 ? one : many)}{(named ? $" ({string.Join(", ", list.Select(u => DefenceName(u).Replace(" battery", "")).Distinct())})" : "")}";
            List<string> parts = new[] { Of(missiles, "anti-ship battery", "anti-ship batteries", true), Of(sams, "SAM site", "SAM sites", true), Of(radars, "radar", "radars", radarNames),
                                         Of(guns, "coastal gun", "coastal guns", false), Of(aa, "anti-aircraft gun", "anti-aircraft guns", false),
                                         troops > 0 ? $"{troops} {(troops == 1 ? "ground unit" : "ground units")}" : null }.Where(p => p != null).ToList();
            return parts.Count == 0 ? "nothing ashore" : parts.Count == 1 ? parts[0] : commas ? string.Join(", ", parts) : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts.Last()}";
        }

        // --- What a side knows of the enemy's bases (0.22) ----------------------------------------------------------

        // (Forces at a base go on the intel screen when friendly forces come within 200 nm: land units at 200 nm, the rest
        // closer.) A look at an enemy base's land units from this near (any group or flight of ours); at its ships in port and
        // its aircraft on the ground only from ReconNm, by a flight of ours (a recon pass over it).
        public const double LookNm = 200, ReconNm = 50;

        // Only public counts on a fog-off map. Enemy squadrons, docked
        // task forces and the identities of their units stay on the host.
        internal sealed class PublicForces
        {
            public string Holder;
            public int Ships, Aircraft, Batteries, Sams, Radars, Ground;
            internal BaseSighting At(DateTime time) => new BaseSighting
            {
                At = time, ForcesAt = time, Holder = Holder, ShipsInPort = Ships, Aircraft = Aircraft,
                Batteries = Batteries, SamSites = Sams, Radars = Radars, GroundUnits = Ground
            };
        }

        internal Dictionary<string, PublicForces> DisplayedBases;

        // A base's place as it is now, both parts (its land units, its forces).
        public BaseSighting Survey(BaseDefinition b)
        {
            var seen = new BaseSighting { Holder = _state.OwnerOf(b.id) };
            SeeLand(b, seen);
            SeeForces(b, seen);
            return seen;
        }

        // Its land units standing now (DefendersOf, by kind).
        private void SeeLand(BaseDefinition b, BaseSighting seen)
        {
            var (batteries, sams, others, troops) = Standing(b);
            seen.At = _state.Now;
            seen.Batteries = batteries.Count;
            seen.SamSites = sams.Count;
            seen.GroundUnits = troops.Count;
            seen.LandBy = null;
            SeeStored(seen, batteries, sams, others);
        }

        // (What the look saw of its stored units, type by type, for the contact line (Battles.DefencesAshore): an enemy field's are named only so.)
        private static void SeeStored(BaseSighting seen, List<string> batteries, List<string> sams, List<string> others)
        {
            seen.Radars = others.Count(LandRadar);
            seen.StoredSeen.Clear();
            seen.StoredSeen.AddRange(batteries);
            seen.StoredSeen.AddRange(sams);
            seen.StoredSeen.AddRange(others);
        }

        // Its holder's ships in port and aircraft on the ground now (not airlift fleets).
        private void SeeForces(BaseDefinition b, BaseSighting seen)
        {
            string holder = _state.OwnerOf(b.id);
            var place = new HashSet<string>(Place(b).Select(x => x.id));
            seen.ForcesAt = _state.Now;
            seen.ForcesBy = null;
            seen.ShipsInPort = _state.TaskForces.Where(t => !t.AtSea && t.SideId == holder && t.PortId != null && place.Contains(t.PortId)).Sum(t => t.Ships.Count);
            seen.Aircraft = _state.Squadrons.Where(s => s.SideId == holder && s.AirliftOf == null && place.Contains(s.BaseId))
                .Sum(s => s.Airframes.Count(a => a.Status != AirframeStatus.Airborne));
        }

        // The key of a base's place in SideIntel.Bases: its port's id (an airfield beside a port shares it).
        public string PlaceKey(BaseDefinition b) => (_state.Definition.ColocatedPort(b) ?? b).id;

        // The side's sighting of an enemy base to write into: the one kept, or a new one (none kept, or of an older holder).
        private BaseSighting Sighting(SideIntel intel, BaseDefinition b)
        {
            string holder = _state.OwnerOf(b.id);
            if (!intel.Bases.TryGetValue(PlaceKey(b), out BaseSighting seen) || seen.Holder != holder)
                intel.Bases[PlaceKey(b)] = seen = new BaseSighting { Holder = holder };
            return seen;
        }

        // (Under the fog of war, each detection sweep: CampaignSim) Every enemy base within LookNm of one of the side's task
        // forces at sea or flights in the air has its land units looked at again, and within ReconNm of one of its flights its
        // ships in port and aircraft too (SideIntel.Bases: as they are now); a look kept at a base that has changed hands since
        // is dropped. Every side's (0.22 R4: the AI's too, AI/RouteDanger; the player's for the Intelligence panel).
        public void LookAtBases(string sideId)
        {
            if (sideId == null)
                return;
            SideIntel intel = _state.IntelOf(sideId);
            foreach (string stale in intel.Bases.Where(s => _state.Base(s.Key) is BaseDefinition b ? _state.OwnerOf(b.id) != s.Value.Holder : true).Select(s => s.Key).ToList())
                intel.Bases.Remove(stale);
            // ((Sim/Rebases) A flight that took off to rebase is no eyes, as in Detection.Sensors.)
            List<Mover> eyes = _state.Movers.Where(m => m.SideId == sideId && !(m is Flight { Unarmed: true })).ToList();
            if (eyes.Count == 0)
            {
                SealLook(sideId, intel);
                return;
            }
            var looked = new HashSet<string>();
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                string holder = _state.OwnerOf(b.id);
                if (holder == null || holder == sideId || looked.Contains(PlaceKey(b)))
                    continue;
                GeoPoint at = _state.Position(b);
                if (!eyes.Any(e => GeoPoint.DistanceNm(e.Position, at) <= LookNm))
                    continue;
                looked.Add(PlaceKey(b));
                BaseSighting seen = Sighting(intel, b);
                SeeLand(b, seen);
                if (eyes.Any(e => e is Flight && GeoPoint.DistanceNm(e.Position, at) <= ReconNm))
                    SeeForces(b, seen);
            }
            // ((Rework G8) The team's look last, the same sweep: under its circle the Intelligence window's cards name "the SEAL team ashore", not
            // "our forces close by" for the boat still within LookNm of the base.)
            SealLook(sideId, intel);
        }

        // ((Rework G8, G8a: a circle of 100 nm round the spot, only what a team ashore could watch) While a SEAL team ashore watches (Admiralty.SealReconOn): every
        // enemy base within Admiralty.SealReconNm of its spot looked at each sweep as a camera satellite looks (its land units, its ships in port, its aircraft on the ground),
        // said to be the team's (BaseSighting.LandBy, ForcesBy). Afterwards the sightings stay as last seen, as every look's. Ships at sea are no base's: the ordinary fog.
        private void SealLook(string sideId, SideIntel intel)
        {
            if (!Admiralty.SealReconOn(_state, sideId))
                return;
            SealState seal = _state.Seal;
            string by = $"the {seal.ReconTeam ?? "team"} ashore";
            var looked = new HashSet<string>(StringComparer.Ordinal);
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                string holder = _state.OwnerOf(b.id);
                if (holder == null || holder == sideId || GeoPoint.DistanceNm(_state.Position(b), seal.ReconAt) > Admiralty.SealReconNm || !looked.Add(PlaceKey(b)))
                    continue;
                BaseSighting seen = Sighting(intel, b);
                SeeLand(b, seen);
                SeeForces(b, seen);
                seen.LandBy = seen.ForcesBy = by;
            }
        }

        // (Rework O4: a satellite sees the contents of the enemy ports and airfields it overflies) A satellite pass of `sideId`'s over enemy base
        // `b` (Intel/SatelliteWatch.Reveal): its place looked at now, "as last seen" from here, by what the satellite can tell:
        // - a camera (KH-11; not under heavy cloud, the caller's test): everything, as a flight's look: its land units, its ships in port and
        //   its aircraft on the ground (the only satellite that counts aircraft on airfields);
        // - a radar (RORSAT): its ships in port only (BaseSighting.ShipsAt; the aircraft and land units as they were last seen);
        // - an ELINT (EORSAT): its radar sites only, the anti-ship batteries and SAM sites (BaseSighting.SitesAt; the ground units, which don't
        //   radiate, as they were last seen).
        public void SatelliteLook(string sideId, BaseDefinition b, Intel.SatelliteKind kind)
        {
            if (sideId == null || b == null || _state.OwnerOf(b.id) == null || _state.OwnerOf(b.id) == sideId)
                return;
            BaseSighting seen = Sighting(_state.IntelOf(sideId), b);
            switch (kind)
            {
                case Intel.SatelliteKind.Camera:
                    SeeLand(b, seen);
                    SeeForces(b, seen);
                    break;
                case Intel.SatelliteKind.Radar:
                    string holder = _state.OwnerOf(b.id);
                    var place = new HashSet<string>(Place(b).Select(x => x.id));
                    seen.ShipsInPort = _state.TaskForces.Where(t => !t.AtSea && t.SideId == holder && t.PortId != null && place.Contains(t.PortId)).Sum(t => t.Ships.Count);
                    seen.ShipsAt = _state.Now;
                    break;
                default:
                    var (batteries, sams, others, _) = Standing(b);
                    seen.Batteries = batteries.Count;
                    seen.SamSites = sams.Count;
                    SeeStored(seen, batteries, sams, others);
                    seen.SitesAt = _state.Now;
                    break;
            }
        }

        // (R2) The land units of the enemy's bases a battle's screens list (Battles.DefendingBases, as
        // DefencesAshore tells them on the DEPLOY tab and in the briefing): seen, so the Intelligence panel agrees. Under the fog;
        // for the engagement's player's side.
        public void NoteDefences(Engagement engagement)
        {
            if (engagement?.PlayerSideId == null || !_state.Definition.fogOfWar)
                return;
            SideIntel intel = _state.IntelOf(engagement.PlayerSideId);
            foreach (BaseDefinition b in _battles.DefendingBases(engagement).Where(b => _state.OwnerOf(b.id) != engagement.PlayerSideId && DefendersOf(b).Count > 0))
                SeeLand(b, Sighting(intel, b));
        }

        // ((Rework P2: a played battle that shows a field's parked aircraft counts as a look (it writes
        // ForcesAt from now on)) The enemy field `b`, placed in a played battle of `sideId`'s with its holder's aircraft parked on it
        // (Battles.PlaceFields): its ships in port and aircraft on the ground looked at now, as a flight's look over it. Under the fog only.
        public void SeenInBattle(string sideId, BaseDefinition b)
        {
            if (sideId == null || b == null || !_state.Definition.fogOfWar || _state.OwnerOf(b.id) == null || _state.OwnerOf(b.id) == sideId)
                return;
            SeeForces(b, Sighting(_state.IntelOf(sideId), b));
        }

        // What the side knows of an enemy base: as it was last seen (null: never looked at, or since changed hands; its ships
        // and aircraft unknown, ForcesAt null, until a flight's look); without the fog of war, as it is.
        // ((Rework P1) As it is for the enemy's commanders too (Intel/Knowledge.Truth: its landings and base strikes weigh the true defences);
        // the player's side, his screens and commanders, as last seen.)
        public BaseSighting Known(string sideId, BaseDefinition b)
        {
            if (b == null)
                return null;
            if (DisplayedBases != null && !_state.Definition.fogOfWar && _state.IsPlayerSide(sideId) &&
                !_state.IsPlayerSide(_state.OwnerOf(b.id)))
                return DisplayedBases.TryGetValue(b.id, out var forces) && forces.Holder == _state.OwnerOf(b.id)
                    ? forces.At(_state.Now) : null;
            if (Knowledge.Truth(_state, sideId))
                return Survey(b);
            return _state.IntelOf(sideId).Bases.TryGetValue(PlaceKey(b), out BaseSighting seen) && seen.Holder == _state.OwnerOf(b.id) ? seen : null;
        }

        // The fixed garrison of a base's place (its port's, for an airfield next to one): SAM sites and ground troops by its
        // kind; a depot working for its side (CampaignState.IsDepot) "Depot:<side>" when campaign.json gives one (stronger
        // defences for a side's depot ports: East Asia's "Depot:red"), else "Depot", else its kind's.
        public (int AirDefence, int Troops) GarrisonOf(BaseDefinition b) => GarrisonOf(_state, b);

        internal static (int AirDefence, int Troops) GarrisonOf(CampaignState state, BaseDefinition b)
        {
            BaseDefinition main = state.Definition.ColocatedPort(b) ?? b;
            bool depot = state.IsDepot(main);
            Dictionary<string, GarrisonSize> sizes = state.Definition.ground.garrisonSize;
            if (depot && sizes.TryGetValue($"Depot:{state.OwnerOf(main.id)}", out GarrisonSize size)
                || depot && sizes.TryGetValue("Depot", out size)
                || sizes.TryGetValue(main.kind.ToString(), out size))
                return (Math.Max(0, size.airDefence), Math.Max(0, size.troops));
            return (0, 0);
        }

        // The first `n` units of the defender's nation's list (round again when shorter); none without a list.
        private List<string> First(Dictionary<string, List<string>> lists, BaseDefinition b, int n) => First(_state, lists, b, n);

        internal static List<string> First(CampaignState state, Dictionary<string, List<string>> lists, BaseDefinition b, int n)
        {
            string nation = NationWith(state, b, lists);
            if (n <= 0 || nation == null)
                return new List<string>();
            List<string> units = lists[nation].SelectMany(spec => { var (unit, count) = ForceDefinition.ParseUnit(spec); return Enumerable.Repeat(unit, count); }).ToList();
            return units.Count == 0 ? new List<string>() : Enumerable.Range(0, n).Select(i => units[i % units.Count]).ToList();
        }

        // A base's coastal batteries (0.22: garrison size is based on the amount of supplies): one for each
        // BatteryShare of its place's stock level (the base and the airfield or port next to it, their stocks against what
        // they should hold: Logistics.Level), MostBatteries at most; none for a base nobody holds.
        // (Only what a place is seeded with now: from then on its batteries are stored, and don't follow the stocks.)
        public int Batteries(BaseDefinition b) => Batteries(_state, b);

        internal static int Batteries(CampaignState state, BaseDefinition b)
        {
            if (b == null || state.OwnerOf(b.id) == null)
                return 0;
            var stock = new BaseStock();
            var target = new BaseStock();
            foreach (BaseDefinition x in PlaceOf(state.Definition, b))
            {
                stock.Add(state.StockOf(x.id));
                target.Add(state.TargetOf(x.id));
            }
            return Math.Min(MostBatteries, (int)Math.Floor(Logistics.Level(stock, target) / BatteryShare + 1e-9));
        }

        // The nation whose land units defend a base: its own while its side holds it (else, taken, its holder's first),
        // the first of the side's nations with a garrison list otherwise.
        public string DefenderNation(BaseDefinition b) =>
            NationWith(_state, b, Ground.garrisons) ?? NationWith(_state, b, Ground.airDefence) ?? NationWith(_state, b, Ground.troops);

        // The nation of a base's defender with a list in `lists`: its own while its side holds it, else the side's first with one.
        private static string NationWith<T>(CampaignState state, BaseDefinition b, Dictionary<string, List<T>> lists)
        {
            List<string> nations = state.Definition.Side(state.OwnerOf(b.id))?.nations ?? new List<string>();
            IEnumerable<string> candidates = (nations.Contains(b.nation) ? new[] { b.nation } : new string[0]).Concat(nations);
            return candidates.FirstOrDefault(n => lists.TryGetValue(n, out List<T> list) && list.Count > 0);
        }

        // What a land unit fights with, by its kind (the game rates land units in no file): SAMs anti-air 4, anti-aircraft
        // guns 2, coastal missiles anti-surface 6, artillery 3; armour, infantry carriers and others nothing at ships or
        // aircraft (0.22: 1 anti-surface before, when garrisons stood for the defence; troops now only populate the battle).
        // (A radar or fire-control unit nothing (LandRadar): the words below would have made usa_mim-23_fcr a firing SAM site.)
        public static (int Aaw, int Asuw) LandRating(string unitIni)
        {
            string u = (unitIni ?? "").ToLowerInvariant();
            bool Has(params string[] words) => words.Any(u.Contains);
            if (LandRadar(u))
                return (0, 0);
            if (Has("_asc_", "hy-", "silkworm", "redut", "rubezh", "_ssm"))
                return (0, 6);
            if (Has("sam", "sa-", "mim-", "rapier", "nike", "type81", "skyguard"))
                return (4, 0);
            if (Has("aaa", "zsu", "vulcan", "_zu-", "ks-19", "s-60", "bofors", "spaag", "gdf", "61k"))
                return (2, 0);
            if (LandGun(u))
                return (0, 3);
            return (0, 0);
        }

        // (0.22: auto-resolve made howitzers 50 nm anti-ship missiles, and every SAM 20 nm)
        // How far a land unit reaches: at aircraft (0 for none), a SAM site by its class (SamRangeNm), anti-aircraft guns AaaRangeNm;
        // at ships, gun batteries (artillery: an M110's or M109's shells, unguided, LandGun) GunRangeNm, coastal missiles
        // MissileRangeNm. Auto-resolve's weapons for them (WeaponExchange), the battle's exit (BattleExit: they count only within
        // it) and the SAM fire over a base struck (BaseStrikes) go by it.
        public const double GunRangeNm = 14, MissileRangeNm = 50, AaaRangeNm = 2, DefaultSamNm = 20;

        public static (double AawNm, double AsuwNm) LandReachNm(string unitIni)
        {
            var (aaw, asuw) = LandRating(unitIni);
            string u = (unitIni ?? "").ToLowerInvariant();
            return (aaw <= 0 ? 0 : SamSite(u) ? SamRangeNm(u) : AaaRangeNm, asuw <= 0 ? 0 : LandGun(u) ? GunRangeNm : MissileRangeNm);
        }

        // (0.26, auto-resolve step 3: a Redut's SS-N-3B reaches 248 nm, not MissileRangeNm's 50) A land unit of a battle's reach: a coastal
        // missile battery's at ships its missiles' aboard (BattleUnit.LandMissileNm, set by Battles.AddDefences), none once it has none
        // (LandDry: empty as it came, or all fired in the battle, BattleExit.Dry), else by its kind as above (a battery a test made).
        public static (double AawNm, double AsuwNm) LandReachNm(BattleUnit unit)
        {
            var (aawNm, asuwNm) = LandReachNm(unit.UnitIni);
            return (unit.SamsSilent ? 0 : aawNm, unit.LandDry ? 0 : unit.LandMissileNm > 0 ? unit.LandMissileNm : asuwNm);
        }

        // A SAM site (not anti-aircraft guns): LandRating's anti-air 4.
        public static bool SamSite(string unitIni) => LandRating(unitIni).Aaw >= 4;

        // (A radar or a SAM's fire-control or tracking vehicle: it fires nothing (the game's LandUnitSubType Radar and the SA-4, SA-5, SA-6, SA-10
        // and SA-11 guidance units, which their names don't all say).)
        public static bool LandRadar(string unitIni)
        {
            string u = (unitIni ?? "").ToLowerInvariant();
            for (int i = 0; i < RadarWords.Length; i++)
                if (u.Contains(RadarWords[i]))
                    return true;
            return false;
        }

        private static readonly string[] RadarWords = { "_radar", "radar_", "_fcr", "straightflush", "pathand", "longtruck", "squarepair", "flaplid", "cross_slot", "son-9", "_ewr" };

        // A gun battery: artillery firing at ships (not a missile). (Atlantic 1972: Norway's coastal guns, the game's ERSTA.)
        public static bool LandGun(string unitIni)
        {
            string u = (unitIni ?? "").ToLowerInvariant();
            return new[] { "coastal_artillery", "_spa_", "mlrs", "bm-21", "130mm", "ersta" }.Any(u.Contains);
        }

        // A SAM site's reach by its class (Nike Hercules 70, SA-2 and HQ-2 25, SA-3 15, SA-8 6, Rapier 4, Type 81 5;
        // I-Hawk 20, SA-6 13, SA-4 27, SA-5 80, Roland 3); another DefaultSamNm. (SA-10 40, SA-11 19, SA-13 3, SA-7 3: they read 20.)
        public static double SamRangeNm(string unitIni)
        {
            string u = (unitIni ?? "").ToLowerInvariant();
            (string Word, double Nm)[] classes =
            {
                ("nike", 70), ("sa-10", 40), ("sa-11", 19), ("sa-13", 3), ("sa-5", 80), ("sa-4", 27), ("sa-2", 25), ("hq-2", 25), ("hq2", 25), ("sa-3", 15), ("sa-6", 13), ("sa-7", 3), ("sa-8", 6),
                ("rapier", 4), ("type81", 5), ("type_81", 5), ("roland", 3), ("skyguard", 3), ("hawk", 20), ("mim-23", 20),
            };
            foreach (var (word, nm) in classes)
                if (u.Contains(word))
                    return nm;
            return DefaultSamNm;
        }

        // Garrisons of held bases grow back GarrisonPerDay, to their full strength.
        private void Reinforce()
        {
            while (_state.Now.Date > _state.GarrisonsReinforcedThrough)
            {
                _state.GarrisonsReinforcedThrough = _state.GarrisonsReinforcedThrough.AddDays(1);
                foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) != null))
                    _state.Garrisons[b.id] = Math.Min(FullGarrison(_state.Definition, b), _state.GarrisonOf(b.id) + GarrisonPerDay);
            }
        }

        // A new battalion of a template, ashore at a base: `name`, else the template's with a number.
        public static GroundUnit Raise(CampaignState state, GroundUnitTemplate template, string sideId, string baseId, string name = null)
        {
            if (name == null)
            {
                int n = state.GroundUnits.Count(g => g.TemplateId == template.id && g.SideId == sideId) + 1;
                name = $"{template.name} {n}";
            }
            return new GroundUnit
            {
                Id = state.NextId(),
                Name = name,
                SideId = sideId,
                Nation = template.nation,
                TemplateId = template.id,
                Strength = template.strength,
                MaxStrength = template.strength,
                BaseId = baseId,
            };
        }

        // --- Lift, embarking --------------------------------------------------------------------------------

        public int LiftOf(Hull hull) => Ground.lift.TryGetValue(hull.UnitIni, out int n) ? n : 0;

        public int LiftOf(TaskForce taskForce) => taskForce.Ships.Sum(LiftOf);

        public List<GroundUnit> Aboard(TaskForce taskForce) =>
            _state.GroundUnits.Where(g => g.Embarked && taskForce.Ships.Any(s => s.Id == g.ShipId)).ToList();

        public int FreeLift(TaskForce taskForce) => LiftOf(taskForce) - Aboard(taskForce).Count;

        // Battalions of a side ashore at a base (or the airfield or port next to it).
        public List<GroundUnit> Ashore(BaseDefinition b, string sideId)
        {
            var place = Place(b).Select(x => x.id).ToList();
            return _state.GroundUnits.Where(g => !g.Embarked && g.SideId == sideId && place.Contains(g.BaseId)).ToList();
        }

        // The task force carrying a battalion, or null ashore.
        public TaskForce Carrier(GroundUnit unit) => unit.Embarked ? _state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == unit.ShipId)) : null;

        // A battalion ashore goes aboard a task force in its port with room (a ship with free lift); null when done.
        public string Embark(GroundUnit unit, TaskForce taskForce)
        {
            if (unit.Embarked)
                return $"{unit.Name} is already aboard.";
            BaseDefinition at = _state.Base(unit.BaseId);
            if (taskForce.AtSea || taskForce.SideId != unit.SideId || at == null || !Place(at).Any(b => b.id == taskForce.PortId))
                return $"{unit.Name} can only embark in a task force in its port.";
            Hull ship = taskForce.Ships.FirstOrDefault(s => LiftOf(s) > _state.GroundUnits.Count(g => g.ShipId == s.Id));
            if (ship == null)
                return $"{taskForce.Name} has no room: assault ships carry the landing forces.";
            unit.ShipId = ship.Id;
            unit.BaseId = null;
            return null;
        }

        // A battalion aboard goes ashore in the friendly port its task force is in; null when done.
        public string Disembark(GroundUnit unit)
        {
            TaskForce carrier = Carrier(unit);
            if (carrier == null || carrier.AtSea || _state.OwnerOf(carrier.PortId) != unit.SideId)
                return $"{unit.Name} can only go ashore in a friendly port.";
            unit.ShipId = 0;
            unit.BaseId = carrier.PortId;
            return null;
        }

        // --- Landing -------------------------------------------------------------------------------------

        // The enemy bases a task force can land at now: at sea with troops aboard, within AssaultNm.
        public List<BaseDefinition> Targets(TaskForce taskForce)
        {
            if (!taskForce.AtSea || Aboard(taskForce).Count == 0)
                return new List<BaseDefinition>();
            return _state.Definition.bases
                .Where(b => _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != taskForce.SideId
                            && GeoPoint.DistanceNm(taskForce.Position, _state.Position(b)) <= AssaultNm)
                .OrderBy(b => GeoPoint.DistanceNm(taskForce.Position, _state.Position(b)))
                .ToList();
        }

        // Order the landing: the assault is a battle (a contact that waits for the player, attacker or defender).
        public string Land(TaskForce taskForce, BaseDefinition target)
        {
            if (!Targets(taskForce).Contains(target))
                return $"{taskForce.Name} can't land at {target.name}: it must be within {AssaultNm:0} nm with troops aboard.";
            if (_state.PendingEngagement != null)
                return "Another contact is waiting.";
            string defender = _state.OwnerOf(target.id);
            string player = _state.PlayerSideId;
            if (taskForce.SideId != player && defender != player)
                return "Only landings involving the player are fought.";
            var engagement = new Engagement
            {
                Id = _state.NextId(),
                Point = taskForce.Position,
                At = _state.Now,
                PlayerSideId = player,
                EnemySideId = taskForce.SideId == player ? defender : taskForce.SideId,
                Landing = new Landing { BaseId = target.id, TaskForceId = taskForce.Id, AttackerSideId = taskForce.SideId },
                EnemyAttacks = taskForce.SideId != player,
            };
            engagement.Ranges = _battles.RangesAt(engagement.Point);
            engagement.Contacts.Add(taskForce);
            // (Not our convoys: the player chooses whether they join, Battles.InReach.)
            foreach (Mover defenderAtSea in _state.Movers.Where(m => m.SideId == defender && GeoPoint.DistanceNm(m.Position, engagement.Point) <= engagement.Ranges.ContactNm
                                                                    && !(m is Flight { Unarmed: true }) && !(defender == player && Battles.IsConvoy(m))))
                engagement.Contacts.Add(defenderAtSea);
            // ((1.0.4 contact rings, S4: "landings should use the new system too, unit + base") Who is pulled in: the ringed areas round the
            // landing group and the base, Battles.RingLanding.)
            _battles.RingLanding(engagement, taskForce, _state.Position(target));
            _battles.Link(engagement);
            _state.PendingEngagement = engagement;
            _state.Tell(player, taskForce.SideId == player
                ? $"{taskForce.Name} goes in at {target.name}: the assault begins."
                : $"Enemy landing at {target.name}: {taskForce.Name} is going in.", MessageKind.Landing, MessageLevel.Alert, _state.Position(target), taskForce.SideId == player ? taskForce.Id : 0);
            return null;
        }

        // A landing called off before the battle: nothing happens. (0.22) Our approach's contact called off: the landing is
        // broken off, its group stopping where it is (its Invade mission over: the base is not taken).
        // (0.22: the groups the approach sortied made a second contact at once) The
        // forces in it part quietly, as an avoided contact's (Battles.Part).
        public void CallOff(Engagement engagement)
        {
            if (engagement?.Landing == null || _state.PendingEngagement != engagement)
                return;
            _battles.Part(engagement);
            _state.PendingEngagement = null;
            // ((Rework I5: it threw on a beach's, which has no base) A battle for a beach called off: the landing group
            // stops where it is, its LandBeach mission over.)
            if (engagement.Landing.BeachCellId != null)
            {
                string place = At(BeachName(Fronts?.Map?.Cell(engagement.Landing.BeachCellId)));
                TaskForce lander = _state.TaskForces.FirstOrDefault(t => t.Id == engagement.Landing.TaskForceId);
                if (lander?.Mission?.Kind == MissionKind.LandBeach)
                {
                    lander.Mission = null;
                    lander.Route.Clear();
                }
                _state.Tell(_state.PlayerSideId, lander != null ? $"The landing on the beach {place} is broken off: {lander.Name} stops where it is." : $"The landing on the beach {place} is called off.",
                            MessageKind.Landing, MessageLevel.Notice, lander?.Position ?? engagement.Point, lander?.Id ?? 0);
                return;
            }
            BaseDefinition b = _state.Base(engagement.Landing.BaseId);
            if (engagement.Landing.Approach && _state.TaskForces.FirstOrDefault(t => t.Id == engagement.Landing.TaskForceId) is TaskForce ours
                && ours.Mission?.Kind == MissionKind.Invade && ours.Mission.BaseId == b.id)
            {
                ours.Mission = null;
                ours.Route.Clear();
                AfterApproach(null, engagement.Landing);
                _state.Tell(_state.PlayerSideId, $"The landing at {b.name} is broken off: {ours.Name} stops where it is.", MessageKind.Landing, MessageLevel.Notice, ours.Position, ours.Id);
                return;
            }
            _state.Tell(_state.PlayerSideId, $"The landing at {b.name} is called off.", MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
        }

        // The player commits nothing against an enemy landing: the garrison meets it alone, settled at once
        // (AutoResolve) and applied as a battle. (0.22) Against an approach: the base's own defence, its land units,
        // the ships that sortied from its port and its field's ready aircraft (Battles.DefenceSorties), none of our forces at sea.
        public void LeaveToGarrison(Engagement engagement)
        {
            if (engagement?.Landing == null || _state.PendingEngagement != engagement)
                return;
            var deployment = new Deployment();
            if (engagement.Landing.Approach)
            {
                deployment.TaskForces.AddRange(engagement.Landing.Sortied.Select(id => _state.TaskForces.FirstOrDefault(t => t.Id == id))
                    .Where(t => t != null && t.AtSea && t.SideId == engagement.PlayerSideId));
                deployment.Sorties.AddRange(_battles.DefenceSorties(engagement, engagement.PlayerSideId));
            }
            BattlePlan plan;
            AutoResolve.Outcome outcome;
            try
            {
                // (0.25: the same for carriers) Auto-resolved at once: a carrier's armed flights stand down with the arming
                // ones, in one line, and fight with her wing.
                plan = _battles.Plan(engagement, deployment, autoResolved: true);
                outcome = AutoResolve.Resolve(plan, _catalog, unchecked(engagement.Id * 7919 + 11));
            }
            catch
            {
                // Shared recovery blocks play and restores the verified save. Do not dismiss
                // the contact or send its defenders away after an interrupted resolution.
                if (_state.Command?.HumanOnly == true) throw;
                // (0.22: failed before the battle was applied, the contact stayed and its forces met
                // again at once) The contact over all the same, its forces parting quietly, the groups that sortied back in.
                if (_state.PendingEngagement == engagement)
                {
                    _battles.Part(engagement);
                    _state.PendingEngagement = null;
                }
                SendBack(engagement.Landing);
                throw;
            }
            _battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage, airWingLost: outcome.AirWingLost, wingUsed: outcome.WingUsed, log: outcome.Log);
        }

        // --- A landing making for a base: the base fights (0.22) --------------------------------------------------------

        // Only the visible countdown and the base cross for an incoming
        // landing. A friendly landing also identifies its own mission.
        internal sealed class Countdown
        {
            public string Base;
            public int Group;
            public DateTime? Since, Ashore;
            public bool Paused;
        }

        internal List<Countdown> DisplayedHolds;
        internal List<Countdown> MapCountdowns()
        {
            if (DisplayedHolds != null) return DisplayedHolds;
            var shown = new List<Countdown>();
            foreach (var (group, place, since) in Holds())
            {
                bool ours = _state.IsPlayerSide(group.SideId);
                if (!ours && !_state.IsPlayerSide(_state.OwnerOf(place.id))) continue;
                if (!ours)
                {
                    var prior = shown.Find(c => c.Group == 0 && c.Base == place.id);
                    if (prior != null)
                    {
                        if (prior.Since <= since) continue;
                        shown.Remove(prior);
                    }
                }
                shown.Add(new Countdown { Base = place.id, Group = ours ? group.Id : 0, Since = since,
                    Paused = StateOf(group, place, since) == HoldState.Paused });
            }
            if (_state.AshoreWaits.Count != 0)
                foreach (var group in _state.TaskForces)
                    if (group.AtSea && _state.IsPlayerSide(group.SideId) && group.Mission?.Kind == MissionKind.Invade &&
                        group.Mission.HoldSince == null && _state.Base(group.Mission.BaseId) is BaseDefinition target &&
                        GoesAshoreAt(group, target) is DateTime when)
                        shown.Add(new Countdown { Base = target.id, Group = group.Id, Ashore = when });
            return shown;
        }

        // Every hold under way: the player's groups on an Invade mission and the AI's InvasionTasks within reach of their
        // base, with when their InvadeHours began (the base falls at Since + InvadeHours). The map draws them on the bases.
        public List<(TaskForce TaskForce, BaseDefinition Base, DateTime Since)> Holds()
        {
            var holds = new List<(TaskForce, BaseDefinition, DateTime)>();
            foreach (TaskForce t in _state.TaskForces.Where(t => t.AtSea && t.Mission?.Kind == MissionKind.Invade && t.Mission.HoldSince != null))
                holds.Add((t, _state.Base(t.Mission.BaseId), t.Mission.HoldSince.Value));
            foreach (AI.SideAiState ai in _state.AiSides.Values)
                foreach (AI.InvasionTask task in ai.Tasks.OfType<AI.InvasionTask>().Where(x => x.HoldSince != null && !x.Landed && !x.Homeward))
                    if (_state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce t && t.AtSea)
                        holds.Add((t, _state.Base(task.BaseId), task.HoldSince.Value));
            return holds.Where(h => h.Item2 != null && _state.OwnerOf(h.Item2.id) != null && _state.OwnerOf(h.Item2.id) != h.Item1.SideId).ToList();
        }

        // Every landing making for a base: the player's groups at sea on an Invade mission and the AI's landing groups at sea on
        // an InvasionTask (not landed, not on their way home), with the enemy base they make for.
        public List<(TaskForce TaskForce, BaseDefinition Base)> Landings()
        {
            var landings = new List<(TaskForce, BaseDefinition)>();
            foreach (TaskForce t in _state.TaskForces.Where(t => t.AtSea && t.Mission?.Kind == MissionKind.Invade))
                landings.Add((t, _state.Base(t.Mission.BaseId)));
            foreach (AI.SideAiState ai in _state.AiSides.Values)
                foreach (AI.InvasionTask task in ai.Tasks.OfType<AI.InvasionTask>().Where(x => !x.Landed && !x.Homeward))
                    if (_state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId) is TaskForce t && t.AtSea)
                        landings.Add((t, _state.Base(task.BaseId)));
            return landings.Where(l => l.Item2 != null && _state.OwnerOf(l.Item2.id) != null && _state.OwnerOf(l.Item2.id) != l.Item1.SideId).ToList();
        }

        private static string ApproachKey(TaskForce taskForce, BaseDefinition b) => ApproachKey(taskForce.Id, b.id);

        // (Audit H06) The same key by ids (Battles.KnowsLanding reads AssaultsMet and HoldsSeen with it).
        internal static string ApproachKey(int taskForceId, string baseId) => $"{taskForceId}>{baseId}";

        // The InvadeHours clock started (a pausing alert when the 4 h clock starts; kept with the approach's contact):
        // the base's holder told as an alert (the player's pauses the game), the landing's side as a notice. Under the fog, the
        // holder isn't told whose group it is.
        private void HoldStarted(TaskForce landing, BaseDefinition b, DateTime since)
        {
            string holder = _state.OwnerOf(b.id);
            DateTime falls = since.AddHours(InvadeHours);
            if (holder != null)
                _state.Tell(holder, $"An enemy landing group is holding off {b.name}: {b.name} falls at {TimeText.At(falls, _state.Now)} ({InvadeHours:0} h) unless it is driven off. "
                                    + $"The clock stops while our warships are within {InvadeNm:0} nm of it.",
                            MessageKind.Landing, MessageLevel.Alert, _state.Position(b));
            _state.Tell(landing.SideId, $"{landing.Name} holds off {b.name}: it is ours at {TimeText.At(falls, _state.Now)} ({InvadeHours:0} h) unless its defence drives us off "
                                        + $"(the clock stops while enemy warships are within {InvadeNm:0} nm of us).",
                        MessageKind.Landing, MessageLevel.Notice, landing.Position, landing.Id);
        }

        // Each step, once the groups have moved, before contacts are looked for (CampaignSim): a landing group within ApproachNm
        // of the base it makes for meets its defence (Assault), once an approach (CampaignState.AssaultsMet, by group and base):
        // armed again once it is beyond RearmNm, or its landing over. (0.22: a new battle at 20 nm)
        // Within InvadeNm of it with the base's land units standing (LandUnitsLeft), after its approach's: a contact at the beach,
        // at most every BeachContactHours (CampaignState.BeachContacts). The groups that sortied for a base's defence go back in
        // once its landing is gone (Release).
        public void Approaches()
        {
            // ((Rework I5) The player's landings on a beach first: the battle for the beach, Invasions.Beach.cs.)
            BeachApproaches();
            if (_state.PendingEngagement != null)
                return;
            List<(TaskForce TaskForce, BaseDefinition Base)> landings = Landings();
            Prune(landings);
            // (Not for a landing whose hold has begun: units its base's stocks bring back meanwhile don't undo it.)
            var holding = new HashSet<string>(Holds().Select(h => ApproachKey(h.TaskForce, h.Base)));
            foreach (var (landing, b) in landings)
            {
                if (_state.PendingEngagement != null)
                    return;
                // ((Rework P6, D3) A game master's feint never meets its decoy's defence: no approach, no battle ashore, no hold.)
                if (AI.EnemyLandings.TaskOf(_state, landing) is AI.InvasionTask { Feint: true })
                    continue;
                double nm = GeoPoint.DistanceNm(landing.Position, _state.Position(b));
                // ((Rework I4: reaching the port is a battle like any contact) The player's landing
                // within InvadeNm, with the battalions the port needs: the battle ashore (Invasions.Ashore.cs), at most every
                // BeachContactHours; none of its defenders left standing, it takes the port at once. No beach contact, no hold.
                // Only once its approach's contact is met (AssaultsMet) or found undefended: else that contact first, as the comment
                // always said; and not for a hold already under way, an older save's, which finishes under the old rule.)
                string key = ApproachKey(landing, b);
                // ((AshoreWaits) Its wait since the approach's contact over: both sides told, once. (Only the
                // player waits: WaitsAshore.)
                if (_state.AshoreWaits.Count > 0 && WaitsAshore(landing) && _state.AshoreWaits.TryGetValue(key, out AshoreWait wait) && !wait.Over && _state.Now >= wait.At)
                {
                    wait.Over = true;
                    AshoreWaitOver(landing, b, nm);
                }
                // ((Rework P6, B1) By the landing group: the player's, or a game master's keyed landing.)
                bool ashore = AshoreRules(landing) && nm <= InvadeNm && !holding.Contains(key);
                if (ashore && !_state.AssaultsMet.Contains(key) && !_state.ApproachesUndefended.ContainsKey(key))
                    Assault(landing, b);
                else if (ashore)
                {
                    // ((The two battles stay separate, with a 4 h wait in between as in the old system) Not
                    // before InvadeHours after its approach's contact (GoesAshoreAt): the group holds off the port on its mission meanwhile.
                    // The player's side's alone (WaitsAshore: only the player waits): a game master's keyed landing goes ashore at
                    // once, also with a wait kept in a save from before.)
                    if (AssaultRefused(landing, b) == null && (!WaitsAshore(landing) || GoesAshoreAt(key) == null))
                    {
                        if (AssaultDefenders(b).Count == 0)
                            TakeUnopposed(landing, b);
                        else
                            Assault(landing, b, beach: true, ashore: true);
                    }
                }
                else if (nm <= InvadeNm && _state.AssaultsMet.Contains(ApproachKey(landing, b)) && !holding.Contains(ApproachKey(landing, b)) && LandUnitsLeft(b) > 0)
                    Assault(landing, b, beach: true);
                else if (nm <= ApproachNm)
                    Assault(landing, b);
            }
        }

        // ((The two battles stay separate, with a 4 h wait in between as in the old system) A landing of the
        // player's side that fights the battle ashore goes ashore InvadeHours after its approach's contact at the earliest, by the campaign's
        // clock (which a battle doesn't move): after that contact was made (fought, auto-resolved, left) or the approach found undefended (the
        // first time). CampaignState.AshoreWaits, by the approach's key; a landing with no entry (a save from before this) goes ashore as
        // before. The existing BeachContactHours between two battles ashore stay. A landing on a beach (Invasions.Beach.cs) has no approach's
        // contact and no wait; the AI's landings under the old rules keep their hold. (Only the player waits.) A game
        // master's keyed landing, on the same path (AshoreRules), has no wait: ashore at once after its approach, as before, and its defender
        // is told of none.

        // Whether a landing waits InvadeHours between its approach's contact and the battle ashore: the player's side's (in Career also one
        // under an AI commander of his side); never the enemy's.
        public bool WaitsAshore(TaskForce landing) => landing != null && AshoreRules(landing.SideId);

        // When a landing's battalions go ashore at the earliest; null: no wait, or it is over.
        private DateTime? GoesAshoreAt(string key) =>
            _state.AshoreWaits.Count > 0 && _state.AshoreWaits.TryGetValue(key, out AshoreWait wait) && !wait.Over && wait.At > _state.Now ? wait.At : (DateTime?)null;

        // The same for the texts (the MISSION panel's status line); null with none.
        public DateTime? GoesAshoreAt(TaskForce landing, BaseDefinition b) =>
            _state.AshoreWaits.Count == 0 || !WaitsAshore(landing) || b == null ? null : GoesAshoreAt(ApproachKey(landing, b));

        // The wait begins (once an approach: one already running or over is kept); when it ends.
        private DateTime AshoreWaitBegins(string key)
        {
            if (!_state.AshoreWaits.TryGetValue(key, out AshoreWait wait))
                _state.AshoreWaits[key] = wait = new AshoreWait { At = _state.Now.AddHours(InvadeHours) };
            return wait.At;
        }

        // The wait is over: the landing's side told, and the port's holder (never whose group it is, as a hold's alert).
        private void AshoreWaitOver(TaskForce landing, BaseDefinition b, double nm)
        {
            string holder = _state.OwnerOf(b.id);
            bool there = nm <= InvadeNm;
            MessageLevel level = _state.IsPlayerSide(landing.SideId) && Career.On(_state) && !Career.Commands(_state, landing) ? MessageLevel.Routine : MessageLevel.Notice;
            _state.Tell(landing.SideId, $"{landing.Name}: the {InvadeHours:0} h since the approach are up. Its battalions go ashore at {b.name}"
                                        + (there ? " now." : $" once within {InvadeNm:0} nm of it."),
                        MessageKind.Landing, level, landing.Position, landing.Id);
            if (holder != null && holder != landing.SideId)
                _state.Tell(holder, $"The enemy landing group off {b.name}: the {InvadeHours:0} h since its approach are up. Its battalions go ashore"
                                    + (there ? " now." : $" once within {InvadeNm:0} nm of {b.name}."),
                            MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
        }

        // What the landings' memory no longer needs: approaches drawn off beyond RearmNm, or over; beach contacts and undefended
        // approaches past their time; holds no longer under way. And the defenders whose landing is gone (Release).
        private void Prune(List<(TaskForce TaskForce, BaseDefinition Base)> landings)
        {
            if (_state.AssaultsMet.Count > 0 || _state.AshoreWaits.Count > 0)
            {
                var near = new HashSet<string>(landings.Where(l => GeoPoint.DistanceNm(l.TaskForce.Position, _state.Position(l.Base)) <= RearmNm)
                                                       .Select(l => ApproachKey(l.TaskForce, l.Base)));
                _state.AssaultsMet.RemoveWhere(key => !near.Contains(key));
                if (_state.AshoreWaits.Count > 0)
                    foreach (string gone in _state.AshoreWaits.Keys.Where(k => !near.Contains(k)).ToList())
                        _state.AshoreWaits.Remove(gone);
            }
            foreach (string old in _state.BeachContacts.Where(c => (_state.Now - c.Value).TotalHours >= BeachContactHours).Select(c => c.Key).ToList())
                _state.BeachContacts.Remove(old);
            foreach (string old in _state.ApproachesUndefended.Where(c => c.Value <= _state.Now).Select(c => c.Key).ToList())
                _state.ApproachesUndefended.Remove(old);
            if (_state.HoldsSeen.Count > 0 || _state.HoldsPaused.Count > 0)
            {
                var live = new HashSet<string>(landings.Select(l => ApproachKey(l.TaskForce, l.Base)));
                foreach (string gone in _state.HoldsSeen.Keys.Where(k => !live.Contains(k)).ToList())
                    _state.HoldsSeen.Remove(gone);
                _state.HoldsPaused.RemoveWhere(k => !live.Contains(k));
            }
            Release(landings);
        }

        // (0.22) The groups that sortied for a base's defence and stay at sea off its port
        // (CampaignState.Defending, Stand): back in once their landing is gone (sunk, landed, turned away, beyond RearmNm of the
        // base) or the base is no longer their side's; told.
        private void Release(List<(TaskForce TaskForce, BaseDefinition Base)> landings)
        {
            foreach (var entry in _state.Defending.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == entry.Key);
                BaseDefinition b = _state.Base(entry.Value.BaseId);
                if (group == null || !group.AtSea || b == null)
                {
                    _state.Defending.Remove(entry.Key);
                    continue;
                }
                bool about = landings.Any(l => l.TaskForce.Id == entry.Value.LandingId && l.Base == b && GeoPoint.DistanceNm(l.TaskForce.Position, _state.Position(b)) <= RearmNm);
                if (about && _state.OwnerOf(b.id) == group.SideId)
                    continue;
                _state.Defending.Remove(entry.Key);
                if (BackIn(group, b))
                    _state.Tell(group.SideId, $"{group.Name}: the landing off {b.name} is gone; back into port.", MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
            }
        }

        // Whether a group defends its base, at sea off its port while a landing is about (the AI's leave it there: Commander.Home).
        public bool Defends(int groupId) => _state.Defending.ContainsKey(groupId);

        // An approach's contact (an enemy landing group near a base is an automatic contact: the base's
        // ready squadrons and the ships in its port join (sortied); made with the base 50 nm away from the
        // landing force), once an approach, as soon as no other contact waits; only with the player on either side (the AI's
        // battles are the player's). The landing group against the base's defence, halfway between them: its land units
        // (Battles.AddDefences), its groups in port there put to sea and in the contact (Landing.Sortied), its ready aircraft
        // there (Battles.DefenceSorties), and its groups at sea within contact range. None of that (our landing on a base with
        // nothing to fight with; the player defending with nothing in reach): no contact, and the approach taken as undefended
        // for UndefendedMinutes. An alert: the contact waits for the player as any other (the clock stops). It takes
        // nothing: the landing must still hold off the base (Hold). `beach` (0.22: a new battle at 20
        // nm): the contact at the beach, the landing within InvadeNm with the base's land units standing (Landing.Beach), at most
        // every BeachContactHours.
        // ((Rework I4) `ashore`: the player's battle ashore at the port (a beach contact's rules for the battle, its own outcome:
        // Invasions.Ashore.cs), its defenders AssaultDefenders.)
        private void Assault(TaskForce landing, BaseDefinition b, bool beach = false, bool ashore = false)
        {
            string key = ApproachKey(landing, b);
            if (_state.PendingEngagement != null)
                return;
            if (beach ? _state.BeachContacts.TryGetValue(key, out DateTime last) && (_state.Now - last).TotalHours < BeachContactHours : _state.AssaultsMet.Contains(key))
                return;
            if (!beach && _state.ApproachesUndefended.TryGetValue(key, out DateTime until) && until > _state.Now)
                return;
            string defender = _state.OwnerOf(b.id), player = _state.PlayerSideId;
            // (Not the player's on either side: the AI's battles are the player's. The approach is marked met only once its contact
            // is made: defenders that come later in the approach still make it.)
            if (defender == null || landing.SideId != player && defender != player)
                return;
            var place = new HashSet<string>(Place(b).Select(x => x.id));
            // (Ready groups: not one with a ship under repair.)
            List<TaskForce> inPort = _state.TaskForces.Where(t => t.SideId == defender && !t.AtSea && t.Convoy == null && t.Ships.Count > 0 && place.Contains(t.PortId)
                                                                  && t.Ships.All(s => s.Damage < UnderRepair)).ToList();
            var engagement = new Engagement
            {
                Point = GeoPoint.Midpoint(landing.Position, _state.Position(b)),
                At = _state.Now,
                PlayerSideId = player,
                EnemySideId = landing.SideId == player ? defender : landing.SideId,
                Landing = new Landing { BaseId = b.id, TaskForceId = landing.Id, AttackerSideId = landing.SideId, Approach = true, Beach = beach, Ashore = ashore },
                EnemyAttacks = landing.SideId != player,
            };
            engagement.Ranges = _battles.RangesAt(engagement.Point);
            // (Its land units with those of the airfields its port supplies, LandUnitsLeft (R1): else a landing
            // stalled 48 h at Tsoying for Ching Chuan Kang's.)
            bool defended = beach || LandUnitsLeft(b) > 0 || inPort.Count > 0 || _battles.DefenceSorties(engagement, defender).Count > 0
                            || _battles.InReach(engagement, defender).Any(m => !(m is TaskForce t && t.Convoy != null))
                            || defender == player && (_battles.AirfieldsInReach(engagement, player).Count > 0 || _battles.ArmedInReach(engagement, player).Count > 0);
            if (!defended)
            {
                _state.ApproachesUndefended[key] = _state.Now.AddMinutes(UndefendedMinutes);
                // ((AshoreWaits) Found undefended, the first time: its battalions go ashore InvadeHours on; both sides told.
                // The player's side's alone: WaitsAshore.)
                if (WaitsAshore(landing) && !_state.AshoreWaits.ContainsKey(key))
                {
                    string at = TimeText.At(AshoreWaitBegins(key), _state.Now);
                    _state.Tell(landing.SideId, $"{landing.Name} finds nothing in its way off {b.name}: its battalions go ashore at {at} ({InvadeHours:0} h), once within {InvadeNm:0} nm of it.",
                                MessageKind.Landing, landing.SideId == player && Career.On(_state) && !Career.Commands(_state, landing) ? MessageLevel.Routine : MessageLevel.Notice,
                                landing.Position, landing.Id);
                    if (defender != landing.SideId)
                        _state.Tell(defender, $"An enemy landing group makes for {b.name}, with nothing of ours in its way: its battalions go ashore at {at} ({InvadeHours:0} h) at the earliest.",
                                    MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
                }
                return;
            }
            engagement.Contacts.Add(landing);
            foreach (TaskForce group in inPort)
            {
                // (A ship in refit goes out with it and fights with its old loadout; the work waits: Sim/Refits.)
                if (_orders.Sortie(group, forBattle: true) != null)
                    continue;
                engagement.Landing.Sortied.Add(group.Id);
                engagement.Contacts.Add(group);
            }
            // (Not our convoys: the player chooses whether they join, Battles.InReach.)
            foreach (Mover atSea in _state.Movers.Where(m => m.SideId == defender && !engagement.Contacts.Contains(m) && GeoPoint.DistanceNm(m.Position, engagement.Point) <= engagement.Ranges.ContactNm
                                                         && !(m is Flight { Unarmed: true }) && !(m is TaskForce t && t.Convoy != null && defender == player)))
                engagement.Contacts.Add(atSea);
            engagement.Id = _state.NextId();
            // ((Rework P6, B7) A keyed enemy landing's first contact with the player kept: the fast-forward stops at it.)
            AI.EnemyLandings.Contact(_state, engagement);
            // ((1.0.4 contact rings, S4) Opened as before (its defence found with today's reach above); who is pulled in, ringed round the landing
            // group and the base: Battles.RingLanding.)
            _battles.RingLanding(engagement, landing, _state.Position(b));
            _battles.Link(engagement);
            if (beach)
                _state.BeachContacts[key] = _state.Now;
            else
            {
                _state.AssaultsMet.Add(key);
                // ((AshoreWaits) The approach's contact made: the battle ashore InvadeHours on at the earliest, however
                // this one ends (fought, auto-resolved, left); told with its outcome (AfterApproach). One made after the approach was found
                // undefended counts anew. The player's side's alone: WaitsAshore.)
                if (WaitsAshore(landing))
                    _state.AshoreWaits[key] = new AshoreWait { At = _state.Now.AddHours(InvadeHours) };
            }
            _state.PendingEngagement = engagement;
            double nm = GeoPoint.DistanceNm(landing.Position, _state.Position(b));
            string defence = DescribeDefence(b)
                             + (engagement.Landing.Sortied.Count > 0 ? $", {engagement.Landing.Sortied.Count} group{(engagement.Landing.Sortied.Count == 1 ? "" : "s")} sortied from the port" : "");
            // ((Rework G9) An AI commander's landing of our side outside his post in Career is no call to him: routine, no pause.)
            MessageLevel level = landing.SideId == player && Career.On(_state) && !CommandBattles.PlayersBattle(_state, engagement) ? MessageLevel.Routine : MessageLevel.Alert;
            // ((Rework P6, B4) An enemy landing's battle ashore: the defender reads the existing enemy line at the beach (`beach` is set with
            // `ashore`), never the attacker's "is ours once".)
            if (ashore && landing.SideId == player)
                _state.Tell(player, AshoreText(landing, b, nm), MessageKind.Contact, level, engagement.Point, landing.Id);
            else if (beach)
                _state.Tell(player, landing.SideId == player
                    ? $"{landing.Name}, {nm:0} nm off {b.name}: its defences ashore still stand ({defence}). The battle for the beach: the landing can't begin while they do."
                    : $"The enemy landing group {nm:0} nm off {b.name} goes for our defences ashore ({defence}). The battle for the beach: {b.name} can't fall while they stand.",
                    MessageKind.Contact, level, engagement.Point, landing.SideId == player ? landing.Id : 0);
            else
                _state.Tell(player, landing.SideId == player
                    ? $"{landing.Name}, {nm:0} nm off {b.name}, meets its defence ({defence}): the battle for it."
                    : $"An enemy landing group {nm:0} nm off {b.name}: our defence stands to ({defence}). The battle for it.",
                    MessageKind.Contact, level, engagement.Point, landing.SideId == player ? landing.Id : 0);
        }

        // The defender's groups that sortied for an approach's contact, still at sea and idle, back into the port while their
        // side holds it: after the battle with the landing gone, called off, left unread or failed part way (Battles.Abandon,
        // Battles.Apply: else they were left at sea). Once: the list is emptied.
        public void SendBack(Landing approach)
        {
            BaseDefinition b = approach == null ? null : _state.Base(approach.BaseId);
            if (b == null)
                return;
            foreach (int id in approach.Sortied)
                if (_state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce group)
                {
                    _state.Defending.Remove(group.Id);
                    BackIn(group, b);
                }
            approach.Sortied.Clear();
        }

        // A defender's group at sea and idle back into its base's port, while its side holds it; whether it was.
        private bool BackIn(TaskForce group, BaseDefinition b) =>
            group.AtSea && group.Mission == null && group.Route.Count == 0 && _state.OwnerOf(b.id) == group.SideId && b.kind != BaseKind.AirBase
            && _orders.SetCourse(group, _state.Position(b), append: false) == null;

        // (0.22) After a battle with the landing still coming: the defender's groups that
        // sortied for it, still at sea, stay off the port (CampaignState.Defending) until it is gone (Release).
        private void Stand(Landing approach)
        {
            BaseDefinition b = _state.Base(approach.BaseId);
            // ((1.0.1, game master takeover, package 3: after a game master's landing the
            // port groups don't stand off, they go back in) A side the game master owns (AI.Rhythm.OwnsSide): its groups go back in (BackIn), none
            // stands off the port. The approach's join itself is unchanged (joining is on hold).)
            foreach (int id in approach.Sortied)
                if (_state.TaskForces.FirstOrDefault(t => t.Id == id) is TaskForce group && group.AtSea && _state.OwnerOf(b.id) == group.SideId)
                {
                    if (AI.Rhythm.OwnsSide(_state, group.SideId))
                    {
                        _state.Defending.Remove(group.Id);
                        BackIn(group, b);
                    }
                    else
                        _state.Defending[group.Id] = new BaseDefence { BaseId = b.id, LandingId = approach.TaskForceId };
                }
            approach.Sortied.Clear();
        }

        // Whether a landing group can still take its base: still making for it (Landings), with the battalions it needs (an AI
        // landing's with its side's others on the same base: AssaultRefused `together`).
        private bool StillComing(TaskForce landing, BaseDefinition b)
        {
            if (landing == null || !Landings().Any(l => l.TaskForce == landing && l.Base == b))
                return false;
            return AssaultRefused(landing, b, together: !_state.IsPlayerSide(landing.SideId)) == null;
        }

        // After an approach's contact (`plan` null: called off): the report says how the landing stands (after the
        // battle, the landing force still needs to approach within 20 nm to take the port on the campaign map, and
        // its land units must all be destroyed first); the defender's groups that sortied for it and are still at sea
        // stay off the port while the landing still comes (Stand), else go back in while their side holds it.
        private void AfterApproach(BattlePlan plan, Landing approach)
        {
            BaseDefinition b = _state.Base(approach.BaseId);
            TaskForce landing = _state.TaskForces.FirstOrDefault(t => t.Id == approach.TaskForceId);
            bool coming = plan != null && StillComing(landing, b);
            if (coming)
                Stand(approach);
            else
                SendBack(approach);
            if (plan == null)
                return;
            bool ours = _state.IsPlayerSide(approach.AttackerSideId);
            // ((Rework P6, B4) A game master's keyed landing: no hold; what still stands against it is the port's defenders ashore (its garrison
            // among them), said in the existing line for defences still standing.)
            bool keyed = !ours && landing != null && AshoreRules(landing);
            int left = coming ? keyed ? AssaultDefenders(b).Count : LandUnitsLeft(b) : 0;
            // ((Tutorial lessons 7 to 10) Ours called off by a retreat with its troops still aboard: Invade can be given again, so the line
            // no longer says it can't take the port; one sunk or emptied keeps the old line.)
            int aboard = ours && !coming && landing != null && landing.Ships.Count > 0 ? Battalions(landing) : 0;
            // ((AshoreWaits) A landing that fights ashore, still coming: when its battalions go ashore at the earliest,
            // said with how it stands (the wait's beginning told here, once). The player's side's alone (WaitsAshore): the enemy's keyed
            // landing announces none.)
            string wait = coming && ours && WaitsAshore(landing) && !approach.Beach
                ? $" They go ashore at {TimeText.At(AshoreWaitBegins(ApproachKey(landing, b)), _state.Now)} at the earliest, {InvadeHours:0} h after this battle."
                : "";
            string result = !coming
                ? ours ? aboard > 0 ? $"Our landing on {b.name} is called off: {landing.Name} still has {aboard} battalion{(aboard == 1 ? "" : "s")} aboard. Right-click {b.name} with her selected and give Invade again to go back in."
                       : $"Our landing on {b.name} is beaten off: the group can no longer take it."
                       : $"The enemy landing on {b.name} is beaten off."
                : left > 0 || keyed
                    // ((Rework G3b) Ours fight ashore within InvadeNm, every save: no hold.)
                    ? ours ? $"{landing.Name} still makes for {b.name}: within {InvadeNm:0} nm its battalions fight ashore against its defenders ({left} of its land units still stand); it is ours once every one is destroyed.{wait}"
                           : $"The enemy landing group still makes for {b.name}; {left} of our land units there still stand, and it can't take the base while they do.{wait}"
                    : ours ? $"{landing.Name} still makes for {b.name}: its land units are down; within {InvadeNm:0} nm its battalions go ashore, fighting any defender still there, and it is ours once none stands.{wait}"
                           : $"The enemy landing group still makes for {b.name}: our defences ashore are down, and it takes the base if it holds within {InvadeNm:0} nm for {InvadeHours:0} h.";
            BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            if (report != null)
                report.Landing = result;
            SideMessage told = _state.Tell(_state.PlayerSideId, result, MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
            // ((Rework E2) Our landing beaten off: the fast-forward's "our landing beaten" stop, always.)
            if (ours && !coming)
                told.Stops(FastForwardStop.LandingBeaten);
        }

        // After a battle (0.22: destroyed batteries in combat do not deplete stocks; batteries lost are the battle's
        // losses only; their garrisons lost a point each before): the land units destroyed stay so LandLossHours (a
        // cooldown for destroyed land units); a landing is decided; an approach's contact told how the
        // landing stands, and the ships that sortied for it kept off the port or sent back in (AfterApproach).
        private void OnFought(BattlePlan plan, ICollection<string> destroyed)
        {
            // (A stored defender destroyed is gone for good (LoseDefenders, by its id: a strike's too, which comes here as well); only troops come back.)
            foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId != null && u.DefenderId == 0 && destroyed.Contains(u.Tag)))
                _state.LandUnitsLost.Add(new LandUnitLoss { BaseId = unit.BaseId, UnitIni = unit.UnitIni, Until = _state.Now.AddHours(LandLossHours) });
            destroyed = LoseDefenders(plan, destroyed);
            LostAtSea();
            // ((Rework I4) The battle ashore: its own outcome, Invasions.Ashore.cs.)
            if (plan.Engagement.Landing is Landing { Ashore: true } ashore)
                AshoreFought(plan, ashore, destroyed);
            else if (plan.Engagement.Landing is Landing { Approach: true } approach)
            {
                if (approach.Beach)
                    BeachFought(plan, approach, destroyed);
                AfterApproach(plan, approach);
            }
            else if (plan.Engagement.Landing != null)
                Decide(plan);
        }

        // (R1: an AI landing could stay at the beach for good, and the player get its alert every 2 h) An AI
        // landing's battles at the beach that destroy none of its target's land units, in a row (InvasionTask.FruitlessBeaches:
        // FruitlessBeachesMost of them, and it gives the beach up: 0.22 R4, it regroups in a port of its front, InvasionTask.Regroup);
        // one that destroys some starts the count again.
        public const int FruitlessBeachesMost = 3;
        // (0.22 R4) A beach given up is its side's next landing's target for BeachRespiteDays only if it has no other (Commander.Invade;
        // the landing regroups in a port of its front, InvasionTask.Regroup, and may try again).
        public const double BeachRespiteDays = 3;
        public const double BeachMostHours = 24;

        private void BeachFought(BattlePlan plan, Landing beach, ICollection<string> destroyed)
        {
            if (!_state.AiSides.TryGetValue(beach.AttackerSideId ?? "", out AI.SideAiState ai) || !(ai.TaskOf(beach.TaskForceId) is AI.InvasionTask task))
                return;
            BaseDefinition b = _state.Base(beach.BaseId);
            var ids = new HashSet<string>(b == null ? new List<string>() : CapturePlace(b).Select(x => x.id));
            bool hit = plan.Units.Any(u => u.Kind == BattleUnitKind.Land && u.BaseId != null && ids.Contains(u.BaseId) && destroyed.Contains(u.Tag));
            task.FruitlessBeaches = hit ? 0 : task.FruitlessBeaches + 1;
        }

        // Whether an AI landing at the beach should give it up (InvasionTask): FruitlessBeachesMost battles there in a row that
        // destroyed nothing ashore, BeachMostHours there without its hold beginning, or nothing left in the group (its ships'
        // weapons, its carriers' aircraft) that can hit a target ashore. Why, or null.
        public string BeachGivenUp(AI.InvasionTask task, TaskForce landing)
        {
            if (task.FruitlessBeaches >= FruitlessBeachesMost)
                return $"{task.FruitlessBeaches} battles at the beach that destroyed nothing ashore";
            if (task.BeachSince is DateTime since && (_state.Now - since).TotalHours >= BeachMostHours)
                return $"{BeachMostHours:0} h at the beach, its defences ashore still standing";
            if (task.BeachSince != null && !CanHitAshore(landing))
                return "nothing left that can hit its defences ashore";
            return null;
        }

        // A group with something to hit a target ashore: a weapon aboard made for it (WeaponSpec.Land: guns, land-attack
        // missiles), or a carrier's aircraft with a strike loadout aboard.
        public bool CanHitAshore(TaskForce group)
        {
            foreach (Hull ship in group.Ships)
            {
                if (ship.Ammo.Any(a => a.Value > 0 && _catalog.Weapon(a.Key)?.Land == true))
                    return true;
                ShipSpec spec = _catalog.Ship(ship.UnitIni);
                if (CarrierWings.Tracked(spec, ship)
                    && CarrierWings.Aboard(spec, ship).Any(g => g.Count > 0 && _catalog.Aircraft(g.Aircraft).Loadouts.Any(l => l.Weapons.Any(w => w.Value > 0 && _catalog.Weapon(w.Key)?.Land == true))))
                    return true;
            }
            return false;
        }

        // The landing force still afloat against the defence left.
        private void Decide(BattlePlan plan)
        {
            Landing landing = plan.Engagement.Landing;
            BaseDefinition target = _state.Base(landing.BaseId);
            TaskForce taskForce = _state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId);
            List<GroundUnit> assault = taskForce != null ? Aboard(taskForce) : new List<GroundUnit>();
            string defender = _state.OwnerOf(target.id);
            string attacker = landing.AttackerSideId;
            double attack = assault.Sum(g => g.Strength);
            double defence = DefenceOf(target);
            double support = Math.Min(SupportCap, SupportPerAsuw * plan.Units
                .Where(u => u.SideId == attacker && u.Kind == BattleUnitKind.Ship && taskForce != null && _state.TaskForces.Any(t => t.Ships.Contains(u.Hull)))
                .Sum(u => AutoResolve.RatingOf(_catalog, u).Asuw));
            double ratio = attack * (1 + support) / Math.Max(MinStrength, defence);
            double chance = attack <= 0 || ratio <= HopelessRatio ? 0 : ratio >= CertainRatio ? 1 : Math.Max(0.05, Math.Min(0.95, 0.5 + (ratio - EvenRatio) / 1.6));
            bool taken = defender != attacker && new Random(unchecked(plan.Engagement.Id * 31 + 7)).NextDouble() < chance;

            Weaken(assault, defence * LossShare * (taken ? 1 : 1.5));
            string result;
            if (taken)
            {
                Capture(target, attacker, assault.Where(g => _state.GroundUnits.Contains(g)).ToList(), landing: taskForce);
                result = $"{target.name} taken";
            }
            else
            {
                _state.Garrisons[target.id] = Math.Max(0, _state.GarrisonOf(target.id) - attack * LossShare);
                Weaken(Ashore(target, defender), attack * LossShare * 0.5);
                result = attack <= 0 ? $"No troops left to land at {target.name}" : $"The landing at {target.name} was thrown back";
            }
            BattleReport report = _state.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id);
            if (report != null)
                report.Landing = $"{result} (landing force {attack:0.#}{(support > 0 ? $" +{support:P0} gunfire support" : "")} against a defence of {defence:0.#}).";
            // ((Rework E2) The attacker's landing thrown back: the fast-forward's "our landing beaten" stop, always; taken, Capture marks it.)
            foreach (SideDefinition side in _state.Definition.sides)
            {
                SideMessage told = _state.Tell(side.id, $"{result}.", MessageKind.Landing, MessageLevel.Notice, _state.Position(target));
                if (!taken && side.id == attacker)
                    told.Stops(FastForwardStop.LandingBeaten);
            }
        }

        // Losses spread over battalions by strength; those below MinStrength are gone.
        private void Weaken(List<GroundUnit> units, double loss)
        {
            double total = units.Sum(g => g.Strength);
            if (total <= 0 || loss <= 0)
                return;
            foreach (GroundUnit unit in units)
            {
                unit.Strength -= loss * unit.Strength / total;
                if (unit.Strength < MinStrength)
                {
                    _state.GroundUnits.Remove(unit);
                    _state.Tell(unit.SideId, $"{unit.Name} has been destroyed.", MessageKind.Landing);
                }
            }
        }

        // Troops aboard ships sunk are lost with them.
        private void LostAtSea()
        {
            if (!_state.GroundUnits.Any(g => g.Embarked))
                return;
            var afloat = new HashSet<int>(_state.TaskForces.SelectMany(t => t.Ships).Select(s => s.Id));
            foreach (GroundUnit unit in _state.GroundUnits.Where(g => g.Embarked && !afloat.Contains(g.ShipId)).ToList())
            {
                _state.GroundUnits.Remove(unit);
                _state.Tell(unit.SideId, $"{unit.Name} went down with its ship.", MessageKind.Landing);
            }
        }

        public void Update()
        {
            Reinforce();
            LostAtSea();
            PutToSea();
            // ((Rework H3) Landing ships emptied on a front embark again in port; (rework I4) and worn ones are made up to strength.)
            Reembark();
            RefillWorn();
            // (0.22) Land units back after LandLossHours (not those of a base a hold is under way off: R1,
            // KeepDown), battalions done consolidating.
            if (_state.LandUnitsLost.Count > 0)
            {
                foreach (var (landing, b, _) in Holds())
                    if (InReach(landing, b))
                        KeepDown(b);
                _state.LandUnitsLost.RemoveAll(l => l.Until <= _state.Now);
            }
            if (_state.Consolidating.Count > 0)
                _state.Consolidating.RemoveAll(c => c.Until <= _state.Now);
            ReloadBatteries();
        }

        // --- Coastal batteries' missiles (0.26, auto-resolve step 3) -----------------------------------------------------
        // (A battery was full again in every battle, with six generic missiles; coastal missiles are used
        // up across battles and reload in 1 day from the base's stocks, so a base without them can't reload) A coastal battery
        // fights with its file's missiles (WeaponExchange.BatteryMissiles). What the survivors of a battle fired stays fired
        // (SpendBatteries: CampaignState.BatteryReloads, by base, battery type and missile), and the next battle's batteries of that type
        // at that base come in short of it (BatterySpent, BattleUnit.LandSpent). BatteryReloadHours after their last firing they reload
        // (ReloadBatteries), from their place's stocks in the missile's supply class (anti-ship missiles, SupplyClasses: the class ships
        // rearm from and convoys bring), the base first, then the airfield or port next to it; what isn't there they take as it comes in
        // (the holder told once: "can't reload"). Stocks are drawn in the step after the ships in port took their hour's rounds
        // (CampaignSim: Logistics, then Invasions). One destroyed isn't kept: its magazine went with it, and it stands again full once back
        // (LandLossHours; destroyed batteries don't deplete stocks, the 0.22 rule). A base taken: its batteries are the captor's,
        // full (Capture). A played battle's mission loads them short too (BattleUnit.LandAboard, BatteryAboard: Game/Battle/MissionWriter
        // writes their weapon systems' sections as a ship's, which the game's SceneCreator reads for land units alike), and what they fire
        // there is read back like a ship's (BattleSession.Fired, every tagged unit) and charged the same way.
        public const double BatteryReloadHours = 24;

        // After a battle (Battles.ApplyLosses): what each of its surviving coastal batteries fired of its file's missiles, kept on its base
        // (by its place: Place) for its holder, due to reload BatteryReloadHours from now; at most what its batteries of that type in the
        // battle carry, survivors only. A battery destroyed takes off the entry what it came in short of (its LandSpent):
        // it comes back full, so its shortfall must not pass to a surviving battery of its type (BatterySpent) nor stay with it.
        public void SpendBatteries(BattlePlan plan, ICollection<string> destroyed, IReadOnlyDictionary<string, Dictionary<string, int>> fired)
        {
            foreach (BattleUnit lost in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId != null && u.LandSpent != null && destroyed.Contains(u.Tag)))
            {
                if (_state.Base(lost.BaseId) is not BaseDefinition b)
                    continue;
                foreach (var shortfall in lost.LandSpent.Where(s => s.Value > 0))
                    if (ReloadOf(b, lost.SideId, lost.UnitIni, shortfall.Key) is BatteryReload entry)
                    {
                        entry.Spent = Math.Max(0, entry.Spent - shortfall.Value);
                        if (entry.Spent == 0)
                            _state.BatteryReloads.Remove(entry);
                    }
            }
            foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId != null && !destroyed.Contains(u.Tag)))
            {
                if (!fired.TryGetValue(unit.Tag, out Dictionary<string, int> rounds) || _state.Base(unit.BaseId) is not BaseDefinition b)
                    continue;
                Dictionary<string, int> missiles = WeaponExchange.BatteryMissiles(_catalog, unit.UnitIni);
                foreach (var shot in rounds.Where(r => r.Value > 0 && missiles.ContainsKey(r.Key)))
                {
                    BatteryReload entry = ReloadOf(b, unit.SideId, unit.UnitIni, shot.Key);
                    if (entry == null)
                        _state.BatteryReloads.Add(entry = new BatteryReload { BaseId = b.id, SideId = unit.SideId, UnitIni = unit.UnitIni, Ammo = shot.Key });
                    int carried = plan.Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == unit.BaseId && u.UnitIni == unit.UnitIni && !destroyed.Contains(u.Tag))
                                  * missiles[shot.Key];
                    entry.Spent = Math.Min(Math.Max(carried, entry.Spent), entry.Spent + shot.Value);
                    entry.Due = _state.Now.AddHours(BatteryReloadHours);
                    entry.Told = false;
                }
            }
        }

        // What each of a base's land units (`units`, as DefendersOf lists them) comes into a battle short of, by missile (null: full): the
        // missiles its place's batteries of that type haven't reloaded (BatteryReloads, its holder's), the first of that type emptied first.
        public List<Dictionary<string, int>> BatterySpent(BaseDefinition b, IReadOnlyList<string> units)
        {
            var spent = units.Select(_ => (Dictionary<string, int>)null).ToList();
            if (_state.BatteryReloads.Count == 0 || b == null)
                return spent;
            var place = new HashSet<string>(Place(b).Select(x => x.id));
            string holder = _state.OwnerOf(b.id);
            foreach (BatteryReload entry in _state.BatteryReloads.Where(e => place.Contains(e.BaseId) && e.SideId == holder && e.Spent > 0))
            {
                int left = entry.Spent;
                for (int i = 0; i < units.Count && left > 0; i++)
                {
                    if (units[i] != entry.UnitIni)
                        continue;
                    int take = Math.Min(left, WeaponExchange.BatteryMissiles(_catalog, units[i]).TryGetValue(entry.Ammo, out int full) ? full : 0);
                    if (take <= 0)
                        continue;
                    spent[i] ??= new Dictionary<string, int>();
                    spent[i][entry.Ammo] = (spent[i].TryGetValue(entry.Ammo, out int had) ? had : 0) + take;
                    left -= take;
                }
            }
            return spent;
        }

        // What a coastal missile battery of `unitIni` short of `spent` (null: none) has aboard of each of its file's missiles (its file's
        // count less them, none below 0): what a played battle's mission loads it with (BattleUnit.LandAboard); null for any other land unit
        // (a gun battery, a SAM site, troops: their file's load, full).
        public Dictionary<string, int> BatteryAboard(string unitIni, IReadOnlyDictionary<string, int> spent)
        {
            if (LandGun(unitIni) || LandRating(unitIni).Asuw <= 0)
                return null;
            Dictionary<string, int> full = WeaponExchange.BatteryMissiles(_catalog, unitIni);
            return full.Count == 0 ? null
                : full.ToDictionary(m => m.Key, m => Math.Max(0, m.Value - (spent != null && spent.TryGetValue(m.Key, out int n) ? n : 0)));
        }

        // ((Rework G7: silenced, not removed) A coastal battery, gun or missile, of a base whose coastal missile site was struck: it stands
        // (it can be destroyed, it counts for a capture: LandUnitsLeft, AssaultDefenders) with nothing it can fire; what a battle's mission loads it with, every round of its file at 0.)
        public Dictionary<string, int> SilentAboard(string unitIni)
        {
            try
            {
                return _catalog.Ship(unitIni)?.Ammo.Keys.ToDictionary(k => k, k => 0);
            }
            catch (Exception)
            {
                // (A file the catalogue can't read, as BatteryMissiles.)
                return null;
            }
        }

        // (Step 3: an empty Redut held a played battle open out to 248 nm) A coastal missile battery's reach at ships by
        // the missiles it has aboard (`aboard`, BatteryAboard: the longest of those with a round left), 0 with none left or for any other land
        // unit: BattleUnit.LandMissileNm.
        public double BatteryReachNm(string unitIni, IReadOnlyDictionary<string, int> aboard) =>
            aboard == null ? 0 : aboard.Where(m => m.Value > 0).Select(m => _catalog.Weapon(m.Key)?.RangeNm ?? 0).DefaultIfEmpty(0).Max();

        // The entry of a base's place for a battery type and missile, its holder's; null with none.
        private BatteryReload ReloadOf(BaseDefinition b, string sideId, string unitIni, string ammo)
        {
            var place = new HashSet<string>(Place(b).Select(x => x.id));
            return _state.BatteryReloads.FirstOrDefault(e => place.Contains(e.BaseId) && e.SideId == sideId && e.UnitIni == unitIni && e.Ammo == ammo);
        }

        // The batteries due to reload: each takes what its place's stocks hold of the missile's class, the base first; done, it is dropped
        // (its holder told, a routine message); short, it waits for stock (told once). One of a base its holder no longer holds is dropped.
        private void ReloadBatteries()
        {
            if (_state.BatteryReloads.Count == 0)
                return;
            foreach (BatteryReload entry in _state.BatteryReloads.ToList())
            {
                BaseDefinition b = _state.Base(entry.BaseId);
                if (b == null || _state.OwnerOf(b.id) != entry.SideId || entry.Spent <= 0)
                {
                    _state.BatteryReloads.Remove(entry);
                    continue;
                }
                if (entry.Due > _state.Now)
                    continue;
                string supply = SupplyClasses.KeyFor(_catalog, entry.Ammo);
                int wanted = entry.Spent;
                if (supply == null)
                    entry.Spent = 0;
                foreach (BaseDefinition x in Place(b).Where(x => _state.OwnerOf(x.id) == entry.SideId))
                {
                    if (entry.Spent <= 0)
                        break;
                    BaseStock stock = _state.StockOf(x.id);
                    int take = Math.Min(entry.Spent, stock.AmmoOf(supply));
                    stock.Add(supply, -take);
                    entry.Spent -= take;
                }
                string name = _catalog.AmmoName(entry.Ammo), batteries = _catalog.DisplayName(entry.UnitIni);
                if (entry.Spent <= 0)
                {
                    _state.BatteryReloads.Remove(entry);
                    if (_state.IsPlayerSide(entry.SideId))
                        _state.Tell(entry.SideId, $"{b.name}'s coastal batteries ({batteries}) reloaded: {wanted} {name}.", MessageKind.Supply, MessageLevel.Routine, _state.Position(b));
                }
                else if (!entry.Told)
                {
                    entry.Told = true;
                    if (_state.IsPlayerSide(entry.SideId))
                        _state.Tell(entry.SideId, $"{b.name}'s coastal batteries ({batteries}) can't reload {entry.Spent} {name}: no {SupplyClasses.Lower(SupplyClasses.OfKey(supply))} "
                                                  + "in stock there. They reload as supply brings them in.", MessageKind.Supply, MessageLevel.Notice, _state.Position(b));
                }
            }
        }

        // Groups in a port their side doesn't hold put to sea for one of its own (0.22: a group that entered a port taken
        // meanwhile, in an older save, sat there unseen, never supplied, and no screen could sail it). Convoys are seen to
        // by Supply.
        private void PutToSea()
        {
            foreach (TaskForce stranded in _state.TaskForces.Where(t => !t.AtSea && t.Convoy == null && _state.OwnerOf(t.PortId) != null
                                                                        && _state.OwnerOf(t.PortId) != t.SideId).ToList())
                Escape(stranded, _state.Base(stranded.PortId));
        }

        // A group of the loser's in the port taken: out to sea for its side's nearest naval base it can reach (0.22: only the
        // nearest was tried, and a group that couldn't reach it was lost though another lay open), or lost (no way out, or no
        // base left). The player is told as a notice, a group lost as an alert (0.22: a whole task force went as Routine).
        private void Escape(TaskForce fleeing, BaseDefinition place)
        {
            string loser = fleeing.SideId;
            // ((Rework C3) Whatever the sea: Orders.Sortie's `force`.)
            BaseDefinition refuge = _orders.Sortie(fleeing, force: true) != null ? null
                : NavalBasesByDistance(loser, _state.Position(place)).FirstOrDefault(b => _orders.SetCourse(fleeing, _state.Position(b), append: false) == null);
            if (refuge == null)
            {
                // (0.25, Batch 10) Each of its ships in the loss log.
                foreach (Hull ship in fleeing.Ships)
                    CampaignLogs.ShipLost(_state, _catalog, fleeing, ship, $"Trapped when {place.name} fell", place.name);
                _state.TaskForces.Remove(fleeing);
                _state.Tell(loser, $"{fleeing.Name} was lost at {place.name}: no way out to a base of ours.", MessageKind.Fleet, MessageLevel.Alert, _state.Position(place));
            }
            else
            {
                _state.Tell(loser, $"{fleeing.Name} escapes {place.name} for {refuge.name}.", MessageKind.Fleet, MessageLevel.Notice, fleeing.Position, fleeing.Id);
            }
        }

        // A group at sea bound for a port its side has lost (0.22, captured while it sailed there): a course for its
        // side's nearest port it can reach instead (each of ours tried, nearest first), else it stops where it is; told.
        public void Reroute(TaskForce taskForce, BaseDefinition lost)
        {
            taskForce.DestinationPortId = null;
            BaseDefinition port = _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == taskForce.SideId)
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), taskForce.Position))
                .FirstOrDefault(b => _orders.SetCourse(taskForce, _state.Position(b), append: false) == null);
            if (port != null)
            {
                _state.Tell(taskForce.SideId, $"{taskForce.Name}: {lost.name} is in enemy hands; sailing for {port.name} instead.", MessageKind.Fleet,
                            MessageLevel.Notice, taskForce.Position, taskForce.Id);
                return;
            }
            taskForce.Route.Clear();
            _state.Tell(taskForce.SideId, $"{taskForce.Name}: {lost.name} is in enemy hands, and no port of ours can be reached; holding.", MessageKind.Fleet,
                        MessageLevel.Notice, taskForce.Position, taskForce.Id);
        }

        // --- Naval assault (0.20) --------------------------------------------------------------------------

        // A task force's battalions: its landing ships' lift; (0.22) not those of the player's landing
        // ships whose battalions are ashore consolidating a base they took (CampaignState.Consolidating).
        // ((Rework H3) Nor those of landing ships whose battalions went ashore as a front's division, until they embark again in a friendly
        // port: Empty, Reembark.)
        // ((Rework I4) And a worn landing ship's only those left after a battle ashore, until it is made up again in port: WornLift.)
        public int Battalions(TaskForce taskForce) =>
            _state.Consolidating.Count == 0 && _state.Fronts.EmptyShips.Count == 0 && _state.WornLifts.Count == 0 ? LiftOf(taskForce) : taskForce.Ships.Sum(BattalionsOf);

        // A landing ship's battalions aboard now (Battalions).
        public int BattalionsOf(Hull ship) => Consolidates(ship) || Empty(ship) ? 0 : Worn(ship) is WornLift worn ? Math.Min(LiftOf(ship), worn.Strengths.Count) : LiftOf(ship);

        // ((1.0.1 package 7, item 1, "Battalions aboard") What a group with landing ships shows of its battalions, even with
        // none aboard: "n of lift", then what comes next. No new rule: the clocks are Reembark's and RefillWorn's (the first step in a port of
        // ours starts them, so the first reading can be up to a step high) and Consolidation.Until.
        internal sealed class LiftReadout
        {
            public int Aboard, Lift;
            // The selection bar's Battalions field: "7 of 7 aboard", "0 of 7 · back only in port", "0 of 7 · back in 18 h", "5 of 7 · made up in
            // 30 h", "4 of 7 · 3 ashore at Naha until 4 Jun".
            public string Bar;
            // DETAILS' Battalions line: "0 of 7 aboard · back in 18 h here (a naval base: 24 h in port; 48 h in a lesser port of ours)".
            public string Details;
            // The header's countdown, "battalions back in 18 h"; null with no clock running.
            public string Countdown;
            // The base's Fleet tab card: "0 of 7 battalions, back in 18 h", "7 battalions".
            public string Card;
        }

        // Null for a group without landing ships (or a convoy).
        public LiftReadout BattalionsReadout(TaskForce group)
        {
            int lift = group == null || group.Convoy != null ? 0 : LiftOf(group);
            if (lift <= 0)
                return null;
            int aboard = Battalions(group);
            var readout = new LiftReadout { Aboard = aboard, Lift = lift };
            if (aboard >= lift)
            {
                readout.Bar = readout.Details = $"{aboard} of {lift} aboard";
                readout.Card = aboard == 1 ? "1 battalion" : $"{aboard} battalions";
                return readout;
            }
            bool home = !group.AtSea && group.PortId != null && _state.OwnerOf(group.PortId) == group.SideId;
            BaseDefinition port = home ? _state.Base(group.PortId) : null;
            double Left(DateTime since) => Math.Max(1, Math.Ceiling(ReembarkHoursAt(port) - (since == default ? 0 : (_state.Now - since).TotalHours)));
            var clauses = new List<string>();
            string countdown = null, why = null;
            // Ashore consolidating a port they took.
            foreach (IGrouping<string, Consolidation> held in _state.Consolidating.Where(c => c.Until > _state.Now && group.Ships.Any(s => s.Id == c.ShipId)).GroupBy(c => c.BaseId))
            {
                int n = held.Sum(c => LiftOf(group.Ships.First(s => s.Id == c.ShipId)));
                clauses.Add($"{n} ashore at {_state.Base(held.Key)?.name ?? "the port they took"} until {TimeText.Day(held.Max(c => c.Until))}");
            }
            // Gone ashore as a front's division: back after their hours in a port of ours.
            List<EmptyLift> empty = _state.Fronts.EmptyShips.Where(e => group.Ships.Any(s => s.Id == e.ShipId)).ToList();
            if (empty.Count > 0)
            {
                if (home)
                {
                    double hours = empty.Max(e => Left(e.InPortSince));
                    clauses.Add($"back in {hours:0} h");
                    countdown = $"battalions back in {hours:0} h";
                }
                else
                    clauses.Add("back only in port");
            }
            // Worn after a fight ashore: made up after their hours in a port of ours.
            List<WornLift> worn = _state.WornLifts.Where(w => group.Ships.Any(s => s.Id == w.ShipId) && empty.All(e => e.ShipId != w.ShipId)).ToList();
            if (worn.Count > 0)
            {
                if (home)
                {
                    double hours = worn.Max(w => Left(w.InPortSince));
                    clauses.Add($"made up in {hours:0} h");
                    countdown ??= $"battalions made up in {hours:0} h";
                }
                else
                    clauses.Add("made up only in port");
            }
            // ((1.0.3, B2: landing ships days in port still had no troops) Consolidating only: said plainly
            // that the time in port doesn't bring them, the date does, wherever she is (Consolidates, ConsolidateDays from the capture).
            if (empty.Count == 0 && worn.Count == 0 && clauses.Count > 0)
                why = $" (consolidating the port they took, {ConsolidateDays:0} days: aboard again then, wherever she is; time in port doesn't bring them sooner)";
            if (empty.Count > 0 || worn.Count > 0)
                why = port == null ? $" ({ReembarkHours:0} h at a naval base or depot of ours, {ReembarkPortHours:0} h in another port of ours)"
                    : ReembarkHoursAt(port) <= ReembarkHours ? $" here ({(port.kind == BaseKind.NavalBase ? "a naval base" : "a depot")}: {ReembarkHours:0} h in port; {ReembarkPortHours:0} h in a lesser port of ours)"
                    : $" here (a lesser port: {ReembarkPortHours:0} h in port; {ReembarkHours:0} h at a naval base or depot of ours)";
            string next = string.Join(" · ", clauses);
            readout.Bar = clauses.Count == 0 ? $"{aboard} of {lift}" : $"{aboard} of {lift} · {next}";
            readout.Details = $"{aboard} of {lift} aboard" + (clauses.Count == 0 ? "" : $" · {next}{why}");
            readout.Countdown = countdown;
            readout.Card = $"{aboard} of {lift} battalions" + (clauses.Count == 0 ? "" : $", {string.Join(", ", clauses)}");
            return readout;
        }

        private bool Consolidates(Hull ship) => _state.Consolidating.Any(c => c.ShipId == ship.Id && c.Until > _state.Now);

        // --- Landing ships emptied on a front (rework H3) ----------------------------------------------------
        // (Rework H3: landing ships replenish their battalions in any friendly port) Until now a landing ship's
        // battalions were its lift for good ("they are always part of the ship", 0.20): only the player's, ashore consolidating a base they
        // took, were out of it for ConsolidateDays. A landing whose battalions go ashore as a front's division (Sim/Fronts/FrontOutcomes: a
        // capture inside a front, a landing in a landing zone) leaves its ships empty (EmptyLift); they embark again at any port or naval
        // base their side holds, once they have lain there ReembarkHours at a depot or a naval base, ReembarkPortHours
        // at any other port; at sea, or in a port not theirs, the time starts again. The AI's landing groups go home once they have landed,
        // as before (AI/InvasionTask), and its landings count only the battalions aboard (AI/Commander.FrontLift, Landing).
        public const double ReembarkHours = 24, ReembarkPortHours = 48;

        // The hours a landing ship lies in `port` to embark its battalions again.
        public double ReembarkHoursAt(BaseDefinition port) => port != null && (_state.IsDepot(port) || port.kind == BaseKind.NavalBase) ? ReembarkHours : ReembarkPortHours;

        // (Rework H3) A group holding off or making for `b` to take it: its Invade mission, an AI InvasionTask on it, or
        // its hold there (HoldsSeen): the groups whose battalions land when it is taken (Sim/Fronts/FrontOutcomes.Land).
        public bool Taking(TaskForce group, BaseDefinition b) =>
            group != null && b != null && (_state.HoldsSeen.ContainsKey(ApproachKey(group, b))
                                           || group.Mission?.Kind == MissionKind.Invade && group.Mission.BaseId == b.id
                                           || _state.AiSides.TryGetValue(group.SideId, out AI.SideAiState ai) && ai.TaskOf(group.Id) is AI.InvasionTask task && task.BaseId == b.id);

        public bool Empty(Hull ship) => _state.Fronts.EmptyShips.Count > 0 && _state.Fronts.EmptyShips.Any(e => e.ShipId == ship.Id);

        // A landing ship's battalions gone ashore now (its lift none until it embarks again).
        public void SetEmpty(Hull ship)
        {
            if (LiftOf(ship) <= 0 || Empty(ship))
                return;
            _state.Fronts.EmptyShips.Add(new EmptyLift { ShipId = ship.Id, Since = _state.Now });
            // ((Rework I4) Its worn battalions gone ashore with the rest: it embarks whole ones again.)
            _state.WornLifts.RemoveAll(w => w.ShipId == ship.Id);
        }

        // Each step: an empty landing ship in a friendly port since ReembarkHours has its battalions again (its side told, the player's
        // group by name); one sunk is forgotten.
        private void Reembark()
        {
            if (_state.Fronts.EmptyShips.Count == 0)
                return;
            var full = new Dictionary<TaskForce, int>();
            foreach (EmptyLift empty in _state.Fronts.EmptyShips.ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == empty.ShipId));
                if (group == null)
                {
                    _state.Fronts.EmptyShips.Remove(empty);
                    continue;
                }
                bool home = !group.AtSea && group.PortId != null && _state.OwnerOf(group.PortId) == group.SideId;
                if (!home)
                {
                    empty.InPortSince = default;
                    continue;
                }
                if (empty.InPortSince == default)
                    empty.InPortSince = _state.Now;
                if ((_state.Now - empty.InPortSince).TotalHours < ReembarkHoursAt(_state.Base(group.PortId)))
                    continue;
                _state.Fronts.EmptyShips.Remove(empty);
                full[group] = (full.TryGetValue(group, out int n) ? n : 0) + LiftOf(group.Ships.First(s => s.Id == empty.ShipId));
            }
            foreach (var g in full)
                _state.Tell(g.Key.SideId, $"{g.Key.Name} has embarked {g.Value} battalion{(g.Value == 1 ? "" : "s")} at {_state.Base(g.Key.PortId)?.name}.",
                            MessageKind.Landing, MessageLevel.Routine, g.Key.Position, g.Key.Id);
        }

        // (0.22: a landing aborts if the AI loses landing ships below what the
        // invasion needs, for all AI invasions) A landing's battalions with those of its side's other
        // landings making for the same base (Landings): they land together (the openings, a Soviet and a Chinese group, both on
        // Sasebo).
        public int LandingBattalions(TaskForce landing, BaseDefinition b) =>
            Battalions(landing) + Landings().Where(l => l.TaskForce != landing && l.TaskForce.SideId == landing.SideId && l.Base == b).Sum(l => Battalions(l.TaskForce));

        // Battalions needed to take a base: the AI AiBattalions for any. ((Rework G3b: no battalion requirement for
        // ports) The player's battalions fight the base's garrison ashore and that battle decides, so the player needs one, any; 5 for a
        // port and 15 for a depot before, then on the classic rules until those went too.)
        public int Required(string sideId, BaseDefinition b) => AshoreRules(sideId) ? 1 : AiBattalions;

        // ((Rework P6, B1) By the landing group: any battalions for the player's and a game master's keyed landing (its size is set
        // when it is made, EnemyLandings; a short one still goes in), AiBattalions for any other.)
        public int Required(TaskForce group, BaseDefinition b) => AshoreRules(group) ? 1 : AiBattalions;

        // What taking `b` needs, in words: "any battalions" for the player, the AI's number for the AI.
        public string RequiredText(string sideId, BaseDefinition b) => AshoreRules(sideId) ? "any battalions" : $"{Required(sideId, b)} battalions";

        // A base of the side's the enemy took (one "captured" at the start was the other side's before): retaken first (0.19).
        public static bool WasOurs(BaseDefinition b, string sideId) => b.captured ? b.side != sideId : b.side == sideId;

        // An enemy port or naval base a side could take from the sea, or an airfield with no port of its own (an island's:
        // Wake, Midway, Kwajalein; 0.21, so that every base can change hands: Sim/Victory). An airfield supplied by a port
        // falls with it (Capture).
        public bool Invadable(BaseDefinition b, string sideId) =>
            Landable(b) && _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != sideId;

        // ((Rework G3) Whoever holds it: a place a landing can go.)
        public static bool Landable(BaseDefinition b) => b != null && (b.kind != BaseKind.AirBase || b.port == null);

        // Why a task force can't take `b` (null: it can); `together` (the AI's landings, the opening ones too: 0.22;
        // "whatever it carries" before for the openings): its battalions with those of its side's other landings on `b`
        // (LandingBattalions).
        public string AssaultRefused(TaskForce taskForce, BaseDefinition b, bool together = false)
        {
            if (taskForce.Convoy != null)
                return $"{taskForce.Name} is a convoy.";
            if (!Invadable(b, taskForce.SideId))
                return $"{b?.name ?? "That"} is not an enemy port or island airfield.";
            int have = together ? LandingBattalions(taskForce, b) : Battalions(taskForce), need = Required(taskForce, b);
            if (have >= need)
                return null;
            // (Its battalions ashore at a base it took: said so, and until when.)
            Consolidation ashore = _state.Consolidating.Where(c => c.Until > _state.Now && taskForce.Ships.Any(s => s.Id == c.ShipId)).OrderByDescending(c => c.Until).FirstOrDefault();
            if (ashore != null && LiftOf(taskForce) >= need)
                return $"{taskForce.Name}'s battalions are ashore consolidating {_state.Base(ashore.BaseId)?.name ?? "the base they took"} until {TimeText.At(ashore.Until, _state.Now)}: it can't invade again before.";
            // ((Rework H3) Its battalions landed on a front: they embark again in a friendly port.)
            if (taskForce.Ships.Any(Empty) && LiftOf(taskForce) >= need)
                return $"{taskForce.Name}'s landing ships landed their battalions: they embark again in any port of ours ({ReembarkHours:0} h at a depot or naval base, {ReembarkPortHours:0} h at another).";
            return AshoreRules(taskForce) ? $"{taskForce.Name} carries no battalions."
                : $"{taskForce.Name} carries {have} battalion{(have == 1 ? "" : "s")}; {b.name} needs {need}.";
        }

        // Whether a landing is within InvadeNm of the base it makes for, at sea (where it holds, whether its clock runs or not).
        public bool InReach(TaskForce taskForce, BaseDefinition b) =>
            taskForce.AtSea && b != null && GeoPoint.DistanceNm(taskForce.Position, _state.Position(b)) <= InvadeNm;

        // How a landing's hold stands (for the texts): not there yet; there, held back by the base's land units still standing
        // (Beach); its clock paused by defending warships near it; running.
        public enum HoldState
        {
            Sailing,
            Beach,
            Paused,
            Running,
            // ((Rework I4) There, the battle ashore deciding it: the player's landing.)
            Ashore,
        }

        public HoldState StateOf(TaskForce taskForce, BaseDefinition b, DateTime? since) =>
            since != null ? _state.HoldsPaused.Contains(ApproachKey(taskForce, b)) ? HoldState.Paused : HoldState.Running
            : InReach(taskForce, b) && AshoreRules(taskForce) ? HoldState.Ashore
            : InReach(taskForce, b) && LandUnitsLeft(b) > 0 ? HoldState.Beach : HoldState.Sailing;

        // The hours a hold has to go (0 when there).
        public static double HoursToGo(DateTime since, DateTime now) => Math.Max(0, InvadeHours - (now - since).TotalHours);

        // A task force set on taking `b`, each step: within InvadeNm of it (`since`: since when; null outside), it takes it
        // once there InvadeHours; true when it has (Capture). (0.22) As the clock starts the base's holder is alerted
        // (HoldStarted). The base's defence met it on its way in (Approaches), not here. (0.22: all
        // land units must be destroyed to start the base capture) The clock starts only once none of the base's land
        // units stand (LandUnitsLeft; their contact at the beach: Approaches); it stands still while defending
        // warships are within InvadeNm of the landing (DefendersNear: `since` moves on by the time they were there,
        // CampaignState.HoldsSeen), both sides told as it stops and runs again.
        // (R1: the 48 h cooldown ran out under a hold, the units came back and undid the beach's work) Once
        // its clock has started, units coming back don't reset it: the place's losses are kept from expiring while it holds
        // there (KeepDown), and a battery its stocks bring back meanwhile doesn't count against it.
        public bool Hold(TaskForce taskForce, BaseDefinition b, ref DateTime? since)
        {
            string key = ApproachKey(taskForce, b);
            if (since != null && InReach(taskForce, b))
                KeepDown(b);
            if (!InReach(taskForce, b) || since == null && LandUnitsLeft(b) > 0)
            {
                since = null;
                _state.HoldsSeen.Remove(key);
                _state.HoldsPaused.Remove(key);
                return false;
            }
            DateTime seen = _state.HoldsSeen.TryGetValue(key, out DateTime t) && t <= _state.Now ? t : _state.Now;
            _state.HoldsSeen[key] = _state.Now;
            if (since == null)
            {
                since = _state.Now;
                HoldStarted(taskForce, b, since.Value);
            }
            if (DefendersNear(taskForce, b) is TaskForce near)
            {
                since = since.Value + (_state.Now - seen);
                if (_state.HoldsPaused.Add(key))
                {
                    string holder = _state.OwnerOf(b.id);
                    if (holder != null)
                        _state.Tell(holder, $"The enemy landing's hold off {b.name} is stopped: {near.Name} is within {InvadeNm:0} nm of it.", MessageKind.Landing, MessageLevel.Notice, _state.Position(b));
                    _state.Tell(taskForce.SideId, $"{taskForce.Name}'s hold off {b.name} is stopped: enemy warships within {InvadeNm:0} nm.", MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
                }
                return false;
            }
            if (_state.HoldsPaused.Remove(key))
            {
                DateTime falls = since.Value.AddHours(InvadeHours);
                string holder = _state.OwnerOf(b.id);
                if (holder != null)
                    _state.Tell(holder, $"The enemy landing holds off {b.name} again: it falls at {TimeText.At(falls, _state.Now)} unless it is driven off.", MessageKind.Landing, MessageLevel.Alert, _state.Position(b));
                _state.Tell(taskForce.SideId, $"{taskForce.Name} holds off {b.name} again: ours at {TimeText.At(falls, _state.Now)}.", MessageKind.Landing, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            }
            if ((_state.Now - since.Value).TotalHours < InvadeHours)
                return false;
            Capture(b, taskForce.SideId, new List<GroundUnit>(), landing: taskForce);
            return true;
        }

        // A warship group of the base's holder at sea within InvadeNm of the landing (not submarines, merchants, landing or
        // replenishment ships: one of those it has will do); null when none. (R1: one Knox avoiding the
        // landing, again and again, kept the clock stopped for good) Not one parted from the landing for now (a disengagement
        // between them: it avoided it, or they fought and parted): it isn't contesting the hold.
        private TaskForce DefendersNear(TaskForce landing, BaseDefinition b)
        {
            string holder = _state.OwnerOf(b.id);
            bool Warship(Hull s) => !_catalog.IsSubmarine(s.UnitIni) && !_catalog.Ship(s.UnitIni).Merchant && LiftOf(s) == 0 && !Replenishment.Carrier(_state.Definition, s.UnitIni);
            bool Parted(TaskForce t) => _state.Disengaged.Any(d => d.Until > _state.Now && d.Holds(t, landing));
            return _state.TaskForces.FirstOrDefault(t => t.AtSea && t.SideId == holder && t.Convoy == null && t.Ships.Any(Warship)
                                                         && GeoPoint.DistanceNm(t.Position, landing.Position) <= InvadeNm && !Parted(t));
        }

        // The land units of a base's capture place destroyed lately kept so at least BeachContactHours on (a hold under way there).
        private void KeepDown(BaseDefinition b)
        {
            if (_state.LandUnitsLost.Count == 0)
                return;
            var ids = new HashSet<string>(CapturePlace(b).Select(x => x.id));
            DateTime least = _state.Now.AddHours(BeachContactHours);
            foreach (LandUnitLoss loss in _state.LandUnitsLost.Where(l => ids.Contains(l.BaseId) && l.Until < least))
                loss.Until = least;
        }

        // --- Capture -------------------------------------------------------------------------------------

        // (Rework H3: bases change hands as the line passes) A base taken by a land front (`front`: Sim/Fronts/
        // FrontOutcomes, once its cell is taken and its 24 h warning is over) goes the same way as one taken from the sea, every invariant
        // kept (stocks, the lanes rebuilt, the AI's memory, the Admiralty, the war will: Captured and WarWill.PlaceTaken), but for:
        // - its place: the bases of its cell held by its holder (`front.Place`), not the airfields its port supplies elsewhere (bases
        //   outside any front are unaffected);
        // - (ships still in a port when its base falls are lost) the loser's groups in port are lost, each ship in the loss log and
        //   the war will as any trapped in a port that fell (CampaignLogs.ShipLost), the loser told by name, the taker vaguely; its convoys
        //   are SupplyFleet.OnCaptured's as ever (they put to sea);
        // - (aircraft at its airfield fly to the nearest own airfield in their range if they can, else they are lost) a squadron
        //   flies to its side's nearest airfield within its shortest-ranged type's ferry range (AircraftSpec.CruiseRangeNm), else is lost;
        // - no landing ships consolidate it, and the AI's respite after a capture (LastCaptured, by front) is a landing's, not counted.
        internal sealed class FrontFall
        {
            public List<BaseDefinition> Place;
            public string FrontName;
            // ((1.0.1 portfield) An older save's split place mended as it loads (FrontOutcomes.MendSplitPlaces), not news:
            // no war will moves for the handover, nothing of the capture is told (the mend says one plain line), and its squadrons fly to their
            // side's nearest airfield however far; (only squadrons whose side has no other airfield at all are lost, and
            // they count as lost (the loss log, CampaignLogs.SquadronLost), as the mend's line says.)
            public bool Mend;
        }

        // ((Rework M1e) `landing`: the task force whose landing took it from the sea (TakenFromTheSea), null otherwise.)
        public void Capture(BaseDefinition target, string sideId, List<GroundUnit> landed, FrontFall front = null, TaskForce landing = null)
        {
            bool mend = front?.Mend == true;
            // ((1.0.1 portfield) A mend tells nothing of it: FrontFall.Mend.)
            SideMessage Say(string side, string text, MessageKind kind, MessageLevel level, GeoPoint? where = null, int moverId = 0) =>
                mend ? new SideMessage { SideId = side, Text = text, Kind = kind, Level = level, At = _state.Now, Where = where, MoverId = moverId }
                     : _state.Tell(side, text, kind, level, where, moverId);
            string loser = _state.OwnerOf(target.id);
            // (With it, every airfield its port supplies, colocated or not: 0.21, Ching Chuan Kang with Tsoying, Kuantan and
            // Tengah with Singapore; Sim/Victory needs every base to be takeable.)
            List<BaseDefinition> place = front?.Place ?? CapturePlace(target);
            // ((Rework H3: Sasebo took Tsuiki, which fell back 24 h later) From the sea, not the airfields its port
            // supplies that stand on an open front's ground the captor doesn't hold (HeldAgainst): the line decides those.)
            if (front == null && HeldAgainst != null)
            {
                List<BaseDefinition> next = Place(target);
                place.RemoveAll(b => !next.Contains(b) && HeldAgainst(b, sideId));
            }
            var ids = new HashSet<string>(place.Select(b => b.id));
            // (0.22 R4b, the losing experiment: Sasebo, taken by red's opening landings and retaken by the player, was no lost port
            // of red's) An AI side remembers the bases it took: lost again, it retakes them as its own (AI/Commander.Lost).
            // (R4b: every base of the place, its airfields with it; its memory made if it has none yet.)
            if (!_state.IsPlayerSide(sideId) && loser != null && loser != sideId)
            {
                if (!_state.AiSides.TryGetValue(sideId, out AI.SideAiState taker))
                    _state.AiSides[sideId] = taker = new AI.SideAiState { SideId = sideId };
                taker.Conquered.UnionWith(ids);
            }
            // (0.22) Its land units lost are the loser's: the new holder's garrison is its own.
            _state.LandUnitsLost.RemoveAll(l => ids.Contains(l.BaseId));
            // ((0.26, auto-resolve step 3) And its batteries' missiles to reload: the captor's batteries stand full.)
            _state.BatteryReloads.RemoveAll(l => ids.Contains(l.BaseId));
            // (Its stored defenders and those on the way are destroyed; the taker has only its automatic troops until it buys.)
            LoseStores(place, ids, loser, target);
            // (Refits in its ports end, their points gone; the ships leave below, or are lost with it taken by a front.)
            Refits.BaseFell(_state, ids, sails: front == null);
            // ((Rework D1) Each base of the place in the war will, its holder before: lost by it, retaken by its own side; Sim/WarWill.)
            List<(BaseDefinition, string)> held = place.Select(b => (b, _state.OwnerOf(b.id))).ToList();
            foreach (BaseDefinition b in place)
            {
                _state.SetOwner(b.id, sideId);
                // ((Rework P6, A2) When it changed hands: a counter-landing waits 3 days, EnemyLandings.Timing.)
                _state.CapturedAt[b.id] = _state.Now;
                BaseStock stock = _state.StockOf(b.id);
                foreach (string ammo in stock.Ammo.Keys.ToList())
                    stock.Ammo[ammo] = (int)Math.Floor(stock.Ammo[ammo] * CaptureStockShare);
                stock.ShipFuelT *= CaptureStockShare;
                stock.JetFuelT *= CaptureStockShare;
                _state.Garrisons[b.id] = NewGarrison;
            }
            // ((1.0.1 portfield) A mend moves no war will.)
            if (!mend)
                WarWill.PlaceTaken(_state, held, sideId);
            foreach (GroundUnit unit in landed)
            {
                unit.ShipId = 0;
                unit.BaseId = target.id;
            }
            foreach (GroundUnit taken in _state.GroundUnits.Where(g => g.SideId == loser && !g.Embarked && ids.Contains(g.BaseId)).ToList())
            {
                _state.GroundUnits.Remove(taken);
                Say(loser, $"{taken.Name} was taken at {target.name}.", MessageKind.Landing, MessageLevel.Routine, _state.Position(target));
            }
            // The loser's ships put to sea for their nearest naval base (its convoys: Supply.OnCaptured).
            // ((Rework H3) Taken by a front: lost in port, the warning gone unheeded.)
            if (front != null)
                LostInPort(target, loser, sideId, ids);
            else
                foreach (TaskForce fleeing in _state.TaskForces.Where(t => t.SideId == loser && !t.AtSea && t.Convoy == null && ids.Contains(t.PortId)).ToList())
                    Escape(fleeing, target);
            // Its groups at sea sailing for the port turn for another of theirs (0.22: they entered the enemy's port).
            foreach (TaskForce bound in _state.TaskForces.Where(t => t.SideId == loser && t.AtSea && t.Convoy == null && t.DestinationPortId != null
                                                                     && ids.Contains(t.DestinationPortId)).ToList())
                Reroute(bound, _state.Base(bound.DestinationPortId));
            // Its squadrons fly to the nearest airfield still held.
            foreach (Squadron squadron in _state.Squadrons.Where(s => s.SideId == loser && ids.Contains(s.BaseId)).ToList())
            {
                // ((Rework H3) Taken by a front: only a field within its shortest-ranged type's ferry range, FerryRangeNm.)
                // ((1.0.1 portfield) A mend: however far; lost (and counted as lost) only with no other airfield of its side left.)
                double reach = front != null && !mend ? FerryRangeNm(squadron) : double.MaxValue;
                List<BaseDefinition> refuges = _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == loser && !ids.Contains(b.id)
                                                                               && GeoPoint.DistanceNm(_state.Position(b), _state.Position(target)) <= reach)
                    .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), _state.Position(target))).ToList();
                // (The player's take the nearest with room for all of it within its ferry range first (FieldLimits), else the nearest as before.)
                double ferry = FerryRangeNm(squadron);
                BaseDefinition field = FieldLimits.RoomFirst(_state, _catalog, loser, squadron.Airframes.Count,
                                           refuges.Where(b => GeoPoint.DistanceNm(_state.Position(b), _state.Position(target)) <= ferry))
                                       ?? refuges.FirstOrDefault();
                // ((Audit L23) Taken by a front, no field in its ferry range, but flights of it aloft: they still reach a field of ours (never
                // lost to fuel on the map, AirOperations.UpdateFlight), so the squadron withdraws to the nearest one however far, with them
                // alone; its aircraft on the ground, and those arming, are lost with the field. They were all lost, aloft or not.)
                List<Flight> aloft = field == null && front != null ? _state.Flights.Where(f => f.SquadronId == squadron.Id).ToList() : null;
                if (aloft != null && aloft.Count > 0
                    && _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == loser && !ids.Contains(b.id))
                        .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), _state.Position(target))).FirstOrDefault() is BaseDefinition farther)
                {
                    foreach (PendingFlight arming in _state.PendingFlights.Where(p => p.SquadronId == squadron.Id).ToList())
                        _state.PendingFlights.Remove(arming);
                    var up = new HashSet<Airframe>(aloft.SelectMany(f => f.Airframes));
                    var grounded = new Squadron { Id = squadron.Id, Name = squadron.Name, SideId = squadron.SideId, BaseId = squadron.BaseId, Nation = squadron.Nation };
                    grounded.Airframes.AddRange(squadron.Airframes.Where(a => !up.Contains(a)));
                    if (grounded.Airframes.Count > 0)
                    {
                        foreach (var type in grounded.Airframes.GroupBy(a => a.UnitIni))
                            Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(type.Key), type.Count(), squadron.BaseId);
                        CampaignLogs.SquadronLost(_state, _catalog, grounded, $"{target.name} fell, no airfield in range", target.name, whole: false);
                        squadron.Airframes.RemoveAll(a => !up.Contains(a));
                        Say(loser, $"{squadron.Name} lost {grounded.Airframes.Count} aircraft on the ground at {target.name}.", MessageKind.Air, MessageLevel.Alert, _state.Position(target));
                    }
                    field = farther;
                }
                if (field == null)
                {
                    // (0.22: its flights in the air or arming went first; a flight whose squadron was gone stopped the
                    // simulation every frame. With no airfield left to the side they have nowhere to land.)
                    foreach (PendingFlight arming in _state.PendingFlights.Where(p => p.SquadronId == squadron.Id).ToList())
                        _state.PendingFlights.Remove(arming);
                    foreach (Flight flight in _state.Flights.Where(f => f.SquadronId == squadron.Id).ToList())
                    {
                        _state.Flights.Remove(flight);
                        Say(loser, $"{flight.Name} has no airfield {(front != null ? "in range" : "left")} to land on and was lost.", MessageKind.Air, MessageLevel.Alert, flight.Position);
                    }
                    foreach (var type in squadron.Airframes.GroupBy(a => a.UnitIni))
                        Logistics.DropAircraftStores(_state, _catalog, _catalog.Aircraft(type.Key), type.Count(), squadron.BaseId);
                    // (0.25, Batch 10) Its aircraft in the loss log (those of its flights aloft among them), its record marked lost.
                    CampaignLogs.SquadronLost(_state, _catalog, squadron, $"{target.name} fell, no airfield {(front != null ? "in range" : "left")}", target.name);
                    _state.Squadrons.Remove(squadron);
                    Say(loser, $"{squadron.Name} was lost at {target.name}.", MessageKind.Air, MessageLevel.Alert, _state.Position(target));
                    continue;
                }
                foreach (var type in squadron.Airframes.GroupBy(a => a.UnitIni))
                    Logistics.MoveAircraftStores(_state, _catalog, _catalog.Aircraft(type.Key), type.Count(), squadron.BaseId, field.id);
                FieldLimits.Arriving(_state, _catalog, loser, field, squadron.Airframes.Count);
                squadron.BaseId = field.id;
                Say(loser, $"{squadron.Name} withdraws to {field.name}.", MessageKind.Air, MessageLevel.Notice, _state.Position(field));
                // ((Rework Q2.2, the squadron rule; 1.0.1 every side's) They join the field's squadrons of their types, which keep their names.)
                SquadronRule.Merge(_state, _catalog, field.id, new[] { squadron });
            }
            if (front == null)
            {
                _state.LastCaptured[sideId] = _state.Now;
                // (And by front, 0.22: the AI's respite is by front, Commander.Respite: the home front of each landing group of its
                // that took it, holding off it, an opening landing's the base's, campaign.json "invasions"; none, the base's.)
                bool Opening(TaskForce t) => _state.AiSides.TryGetValue(t.SideId, out AI.SideAiState ai) && ai.TaskOf(t.Id) is AI.InvasionTask { Opening: true };
                List<bool> fronts = _state.TaskForces.Where(t => t.SideId == sideId && t.AtSea && t.Convoy == null && LiftOf(t) > 0
                                                                 && GeoPoint.DistanceNm(t.Position, _state.Position(target)) <= InvadeNm)
                    .Select(t => Opening(t) ? AI.AiFronts.North(target) : AI.AiFronts.HomeNorth(_state, t)).Distinct().ToList();
                foreach (bool north in fronts.DefaultIfEmpty(AI.AiFronts.North(target)))
                    _state.LastCapturedOnFront[AI.AiFronts.FrontKey(sideId, north)] = _state.Now;
            }
            // ((Rework E2) Our landing ashore, the base ours, and the base lost to its loser: the fast-forward's stops, always.)
            // ((Rework G9) Taken by another commander's landing in Career: told, no stop.)
            bool byOthers = front == null && Career.On(_state) && _state.IsPlayerSide(sideId)
                            && !_state.TaskForces.Any(t => t.SideId == sideId && t.AtSea && t.Convoy == null && LiftOf(t) > 0 && GeoPoint.DistanceNm(t.Position, _state.Position(target)) <= InvadeNm && Career.Commands(_state, t));
            SideMessage ours = Say(sideId, front != null ? $"{target.name} is ours: our troops took it on the {front.FrontName} front." : $"{target.name} is ours.",
                        MessageKind.Landing, byOthers ? MessageLevel.Routine : MessageLevel.Notice, _state.Position(target));
            if (!byOthers)
                ours.Stops(FastForwardStop.LandingAshore);
            // (0.22: the player had no respite between captures) The player's battalions that
            // took it, its landing ships within InvadeNm, stay ashore consolidating ConsolidateDays before they can sail again to
            // invade (Battalions).
            // ((Rework H3) Not for a base taken by a front, nor one inside a front: there its battalions go ashore as a division and the
            // ships come away empty, OnAFront.)
            if (_state.IsPlayerSide(sideId) && front == null && OnAFront?.Invoke(target) != true)
            {
                DateTime until = _state.Now.AddDays(ConsolidateDays);
                var took = _state.TaskForces.Where(t => t.SideId == sideId && t.AtSea && t.Convoy == null && LiftOf(t) > 0
                                                        && GeoPoint.DistanceNm(t.Position, _state.Position(target)) <= InvadeNm).ToList();
                foreach (Hull ship in took.SelectMany(t => t.Ships).Where(s => LiftOf(s) > 0))
                {
                    _state.Consolidating.RemoveAll(c => c.ShipId == ship.Id);
                    _state.Consolidating.Add(new Consolidation { ShipId = ship.Id, BaseId = target.id, Until = until });
                }
                foreach (TaskForce group in took)
                    Say(sideId, $"{group.Name}'s battalions are ashore consolidating {target.name}: it can't invade again until {TimeText.At(until, _state.Now)} ({ConsolidateDays:0} days).",
                        MessageKind.Landing, MessageLevel.Notice, group.Position, group.Id);
            }
            Say(loser, front != null ? $"{target.name} has fallen to the enemy's advance on the {front.FrontName} front." : $"{target.name} has fallen to the enemy.",
                        MessageKind.Landing, MessageLevel.Alert, _state.Position(target)).Stops(FastForwardStop.BaseLost);
            // Its last depot gone: said as an alert (0.22: only the Shipyard and Logistics panels said it).
            if (target.depot && target.side == loser && loser != null && !_state.Definition.bases.Any(b => _state.IsDepot(b) && _state.OwnerOf(b.id) == loser))
                Say(loser, "No depot left: no ships can be requisitioned, no sea lane carries supply, and no fuel or weapons are made. Retake one.",
                    MessageKind.Supply, MessageLevel.Alert, _state.Position(target));
            // ((Rework M1e: front captures skipped) A base taken from the sea, by a landing (the player's awards); never a front's.)
            if (front == null)
                TakenFromTheSea?.Invoke(target, sideId, landing);
            Captured?.Invoke(target, sideId);
        }

        // ((Rework M1e) A base taken by a landing from the sea, the landing's task force (null when unknown); not raised for a land front's capture.)
        public event Action<BaseDefinition, string, TaskForce> TakenFromTheSea;

        // (Rework H3) A base inside one of the campaign's land fronts (set by Sim/Fronts/FrontOutcomes): its capture lands its battalions there.
        public Func<BaseDefinition, bool> OnAFront;
        // (Rework H3 fix round) A base on an open front's cell held by another side than `sideId` (set by FrontOutcomes).
        public Func<BaseDefinition, string, bool> HeldAgainst;

        // (Rework H3) A squadron's ferry range: its shortest-ranged type's cruise range (nm).
        private double FerryRangeNm(Squadron squadron) =>
            squadron.Airframes.Select(a => a.UnitIni).Distinct().Select(ini => _catalog.Aircraft(ini)?.CruiseRangeNm ?? 0).DefaultIfEmpty(0).Min();

        // (Rework H3) The loser's groups in the port of a place a front took (`ids`): lost, each ship in the loss log and the war will (as any
        // trapped in a port that fell); the loser told by name, the taker of how many (its own troops saw them).
        private void LostInPort(BaseDefinition target, string loser, string taker, HashSet<string> ids)
        {
            var lost = new List<string>();
            foreach (TaskForce caught in _state.TaskForces.Where(t => t.SideId == loser && !t.AtSea && t.Convoy == null && ids.Contains(t.PortId)).ToList())
            {
                foreach (Hull ship in caught.Ships)
                {
                    CampaignLogs.ShipLost(_state, _catalog, caught, ship, $"Caught in port when {target.name} fell", target.name);
                    lost.Add(string.IsNullOrEmpty(ship.Name) ? _catalog.DisplayName(ship.UnitIni) : Hull.ShortName(ship.Name));
                }
                _state.TaskForces.Remove(caught);
            }
            if (lost.Count == 0)
                return;
            _state.Tell(loser, $"Lost in port as {target.name} fell: {Story.Join(lost)}.", MessageKind.Fleet, MessageLevel.Alert, _state.Position(target));
            _state.Tell(taker, $"{lost.Count} enemy ship{(lost.Count == 1 ? " was" : "s were")} caught in port at {target.name}.", MessageKind.Fleet, MessageLevel.Notice, _state.Position(target));
            ShipsLostInPort?.Invoke(target, loser, lost.Count);
        }

        // (Rework H3) Ships lost in a port a front took: the base, their side, how many (FrontOutcomes' front events).
        public event Action<BaseDefinition, string, int> ShipsLostInPort;

        private IEnumerable<BaseDefinition> NavalBasesByDistance(string sideId, GeoPoint from) =>
            _state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && _state.OwnerOf(b.id) == sideId)
                .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), from));

        // --- Admiralty ------------------------------------------------------------------------------------

        // A capture order when one of our groups carries the battalions an enemy port needs (0.20: Required), within
        // CaptureReachNm of one of our naval bases; our own lost ports first, then the nearest. (0.25, audit F52) `free`: the bases the
        // Admiralty may order taken (not one ordered already, just refused, or the war plan's: Admiralty.Amphibious); the best of
        // those, so a base it leaves alone doesn't stop the offer (null: any).
        // ((1.0.5, C2) The bases CaptureOffer weighs for a side that pass `free`, whatever the battalions its groups carry: invadable, within
        // CaptureReachNm of a naval base of its own. (AdmiraltyHeld.NoLandingGroup.))
        public List<BaseDefinition> CaptureBases(SideView view, Func<BaseDefinition, bool> free)
        {
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            if (ours.Count == 0)
                return new List<BaseDefinition>();
            return _state.Definition.bases.Where(b => Invadable(b, view.SideId) && free(b) && ours.Min(p => GeoPoint.DistanceNm(p, _state.Position(b))) <= CaptureReachNm).ToList();
        }

        public AdmiraltyOrder CaptureOffer(SideView view, Func<BaseDefinition, bool> free = null)
        {
            // (0.20: battalions are the landing ships' lift; the most any one of our groups carries.)
            int battalions = _state.TaskForces.Where(t => t.SideId == view.SideId && t.Convoy == null).Select(Battalions).DefaultIfEmpty(0).Max();
            if (battalions <= 0)
                return null;
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            var best = _state.Definition.bases
                .Where(b => Invadable(b, view.SideId) && battalions >= Required(view.SideId, b) && (free == null || free(b)))
                .Select(b => (Base: b, Nm: ours.Count == 0 ? double.MaxValue : ours.Min(p => GeoPoint.DistanceNm(p, _state.Position(b)))))
                .Where(x => x.Nm <= CaptureReachNm)
                // A base of ours the enemy took first (0.19: the counter-offensive; one "captured" at the start was ours
                // before), then the nearest.
                .OrderBy(x => WasOurs(x.Base, view.SideId) ? 0 : 1).ThenBy(x => x.Nm)
                .FirstOrDefault();
            if (best.Base == null)
                return null;
            return new AdmiraltyOrder
            {
                Kind = OrderKind.CapturePort,
                Title = $"Take {best.Base.name}",
                // ((Rework I4) The battle ashore takes it.)
                Briefing = $"{best.Base.name} can be taken from the sea: a group carrying battalions (its landing ships' lift; the more, the better its odds ashore) within {InvadeNm:0} nm of it "
                      + $"(select it and right-click the port: Invade) within 10 days. Its battalions fight ashore against its defenders ({DescribeAshore(best.Base)}): "
                      + "it is ours once every one of them is destroyed.",
                DurationHours = 240,
                BaseId = best.Base.id,
                Area = _state.Position(best.Base),
                Required = 1,
                RewardPoints = 150,
                RewardRenown = 100,
                PenaltyRenown = 30,
            };
        }
    }
}
