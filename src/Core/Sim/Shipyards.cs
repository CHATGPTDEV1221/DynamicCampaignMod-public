using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Progression and production, as Victory at Sea:
    // - ranks (campaign.json "ranks"): the player is promoted as its renown passes each rank's; its rank's index is the
    //   highest catalogue tier it can order (0 from the start). ((Rework P2: the AI no longer builds ships or aircraft; it
    //   spawns and despawns units instead) The AI orders nothing: its tiers (campaign.json "ai" startTier and daysPerTier), its
    //   daily orders, its savings, its cap, its free floor and its delivery rules are gone; every rule below is the player's side's;)
    // - orders (campaign.json "catalogue"): any unlocked class of the side, paid when ordered. The player's ships are
    //   built at its nations' yards only (0.19.1: only 3 shipyards for the player: campaign.json "yards", Pearl
    //   Harbor for US ships, Yokosuka for Japanese, Sydney for Australian; delivered where picked: below); every one paid for
    //   starts at once (0.19.1: both build as long as they have points), waiting only for a yard if it has none;
    //   aircraft come in their days likewise.
    //   A side with no depot left can't order;
    // - costs default to the unit's value (Scoring: campaign.json "values", the game's own point values since 0.23.1; else its
    //   UnitCostValue ÷ 20, aircraft by role, per aircraft);
    //   build times (rework A: ship builds 1-5 days in half-day steps, the order unchanged): worked out first on the
    //   scale of 0.23.1 to 0.25 (the scale campaign.json "days" are still given on), then mapped onto 1 to 6 days (BuildDays). On
    //   that scale: for ships ShipDays + a day per ShipPointsPerDay points, spread so that the player's shortest takes
    //   ScaleMinDays and its longest ScaleSpreadDays (0.19: 20 to 50 days; 0.23.1: ship construction clamped
    //   between 5 and 20 days, carriers longest: 5 to 15, the carriers' own days 16 to 20; the rest in proportion: ShipSpan),
    //   the AI's side's on the same spread (within it), a catalogue entry's own days as given (a carrier's 14 to ScaleMaxDays);
    //   for landing forces BuildTimeShare of GroundDays (8). Each whole day of it then maps linearly, ScaleMinDays..ScaleMaxDays
    //   to MinShipDays..MaxShipDays (1 to 6), to the nearest DayStep (half a day): a Knox 1.5 days, a Spruance 2, a Ticonderoga
    //   3.5, a Forrestal 4.5, a Nimitz or an Orel 6; a landing force 2. Aircraft: AircraftShare (0.3) of the old BuildTimeShare of
    //   AircraftDays + a day per AircraftPointsPerDay, to the nearest half day, MinAircraftDays (half a day) to MaxAircraftDays
    //   (3): an F-4E a day, an F-14 2.5, an E-2C 3 (AircraftBuildDays);
    // - delivery (rework A, delivery ports; DeliveryYard): the player's ships at ANY naval base or port its side holds, any
    //   allied nation's (a Knox to Yokosuka), its aircraft at any airfield it holds, picked when ordering (ChoiceYards; the nation's
    //   yard, or the field by it, the default: YardFor), never one on the front line (FrontLine: within YardThreatNm, 300 nm, of a
    //   base the enemy holds or of a known enemy ship or submarine group); one that became front-line or was lost before delivery
    //   sends it to the side's nearest safe port or field, told where and why (DeliversAt), else today's rule (told too);
    //   ((Rework F3b-2) Under the depot chain the player picks a FLEET instead (ChoiceFleets): its ships join at the fleet's
    //   base, its aircraft at an airfield of the fleet's (SupplyChain.JoinOf), as they stand on delivery (BuildOrder.FleetId);)
    //   every landing force as before (TodaysYard: its nation's yard, the safest of several turn by turn, 0.20). A
    //   ship joins as a new task force in port, full (a landing ship with its troops aboard), and what the port should hold grows
    //   by what it needs (Logistics.AddShipStores); aircraft join a squadron of their type at the field (or a new squadron),
    //   with their stores: the field's target and its stock both grow by them (Logistics.AddAircraftStores), so they can fly at once;
    // - aircraft are ordered by the flight, as many as the player chooses (AircraftCounts);
    // - historical class limits (rework A4, historical class caps; Sim/ClassLimits): a ship class's catalogue "limit" (the hulls
    //   of the class in service in the campaign's year; a "pool"'s total for variants the game splits) caps the side's ships of it,
    //   afloat (its entry's flag, no named stand-in, no convoy's escort) and on order: at it Order refuses ("All 3
    //   Ticonderoga-class in service"); a sunk ship frees its slot; an older save over it keeps its ships and its orders already on the
    //   books are built;
    // - names (rework A4, the mod's own name lists; Sim/HullNames, NameHull): a new ship takes its class's next name in its list for
    //   the campaign's year (hull_names.json: the game's names first, then real hulls the game lacks), else the game's named hulls,
    //   never one afloat or given before on the side (one sunk is not given again); then the class's name and a number. ((Rework P2,
    //   C5) For the game master's sides, a name never given first, a returned one (gone with a group that left: Cast)
    //   only when the class has none left, before the class's name and a number; the player's names unchanged.)
    // - ship loadouts (the game's AvailableLoadouts: Early, Default, Late, AntiShip, LandAttack, ...): a ship is ordered
    //   in one of its class's loadouts and keeps it. Those in service by the campaign's year come with the class;
    //   a later one (LoadoutDate after that year) a rank higher for each year ahead; a special-purpose one (AntiShip,
    //   LandAttack, an undated Late) a rank higher. One unlocked above the class costs UpgradeShare more. ((Custom weapons, CS-rules R3, R5) A class
    //   with pools: its empty price plus its fit's value instead (ShipCostOf), no UpgradeShare; the order keeps the fit and she is delivered with it.)
    internal sealed class Shipyards
    {
        public const double UpgradeShare = 0.1;
        // A yard with a known enemy ship within YardThreatNm builds only when no other is safe (0.20).
        public const double YardThreatNm = 300;
        public const double ShipDays = 10, ShipPointsPerDay = 5, AircraftDays = 3, AircraftPointsPerDay = 20, GroundDays = 12;
        // Aircraft's and landing forces' build times cut to two thirds of the cost formula's (0.17); ships' are
        // spread from ScaleMinDays to ScaleSpreadDays instead (0.19: ShipSpan; ScaleMaxDays the longest the catalogue gives, a
        // carrier). That is the old scale (0.23.1 to 0.25, and campaign.json "days"): rework A maps it onto MinShipDays to
        // MaxShipDays in DayStep steps (BuildDays), and aircraft's to AircraftShare of it, MinAircraftDays to MaxAircraftDays.
        public const double BuildTimeShare = 2.0 / 3;
        public const double ScaleMinDays = 5, ScaleMaxDays = 20, ScaleSpreadDays = 15;
        // (6 days at most for carriers, the rest sorted below them: 1 to 5 before.)
        public const double MinShipDays = 1, MaxShipDays = 6, DayStep = 0.5;
        public const double AircraftShare = 0.3, MinAircraftDays = 0.5, MaxAircraftDays = 3;
        // A landing force (battalion) unless the catalogue says otherwise.
        public const int GroundCost = 100;
        // Aircraft are ordered by the flight: AircraftPerOrder unless the player chooses another of AircraftCounts.
        public const int AircraftPerOrder = 4;
        public static readonly int[] AircraftCounts = { 1, 2, 4, 6, 8, 12 };

        // A known enemy (not aircraft) within YardThreatNm of a point, for a side (CampaignSim: its view).
        public Func<string, Geo.GeoPoint, bool> Threatened;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        public Shipyards(CampaignState state, IUnitCatalog catalog)
        {
            _state = state;
            _catalog = catalog;
        }

        // --- Ranks ---------------------------------------------------------------------------------------

        public List<RankDefinition> RanksOf(string sideId) => RanksOf(_state, sideId);

        // ((Rework M1a) Also without a Shipyards: Sim/Career's shipyard rule.)
        public static List<RankDefinition> RanksOf(CampaignState state, string sideId) => RanksOf(state.Definition, sideId);

        // ((Custom weapons, Career fit choice) Also without a campaign under way: the Career builder's fits, CareerStarts.FitLock.)
        public static List<RankDefinition> RanksOf(CampaignDefinition definition, string sideId) =>
            sideId != null && definition.ranks.TryGetValue(sideId, out List<RankDefinition> ranks) && ranks.Count > 0
                ? ranks
                : new List<RankDefinition> { new RankDefinition { name = "Commander", renown = 0 } };

        // The index of the side's rank: the last whose renown it has. A rank once reached is kept (renown lost on a
        // failed Admiralty order doesn't demote).
        public int RankOf(string sideId) => RankOf(_state, sideId);

        // ((Rework M1b: medals drive promotion in Career) In Career the player's side's rank is his career's (Sim/Promotions: by award
        // points, down by a relief), never renown's: it gives his post's level, his title and, from Vice Admiral, his shipyard's tiers (TierOf).
        // ((Rework P2) No AI buys for any side any more: the M1a/M1b "side AI's buying below Vice Admiral" went with the enemy's economy.)
        public static int RankOf(CampaignState state, string sideId)
        {
            List<RankDefinition> ranks = RanksOf(state, sideId);
            if (Career.On(state) && state.IsPlayerSide(sideId))
                return Math.Max(0, Math.Min(ranks.Count - 1, state.CareerProgress?.Rank ?? 0));
            return RenownRank(state, sideId);
        }

        // ((Rework M1b) The rank renown gives (today's rule: the last whose renown the side has, a rank once reached kept). In Career it is only
        // recorded for the player's side (the news of a new tier is not told there); ((Rework P2) no side's AI buys with it any more.)
        public static int RenownRank(CampaignState state, string sideId)
        {
            List<RankDefinition> ranks = RanksOf(state, sideId);
            int renown = state.RenownOf(sideId), rank = 0;
            for (int i = 0; i < ranks.Count; i++)
                if (renown >= ranks[i].renown)
                    rank = i;
            return Math.Min(ranks.Count - 1, Math.Max(rank, state.Ranks.TryGetValue(sideId, out int reached) ? reached : 0));
        }

        public RankDefinition Rank(string sideId) => RanksOf(sideId)[RankOf(sideId)];

        // The next rank and the renown it needs, or null at the top.
        public RankDefinition NextRank(string sideId)
        {
            List<RankDefinition> ranks = RanksOf(sideId);
            int rank = RankOf(sideId);
            return rank + 1 < ranks.Count ? ranks[rank + 1] : null;
        }

        // --- Catalogue -----------------------------------------------------------------------------------

        public IEnumerable<CatalogueEntry> CatalogueOf(string sideId) => _state.Definition.catalogue.Where(e => e.side == sideId);

        // The highest catalogue tier a side may order: its rank. ((Rework M1b) The player at his shipyard: in Career his career rank's.)
        // ((Rework P2) The AI's by days of war (campaign.json "ai" startTier, daysPerTier) is gone with its orders: any side by its rank.)
        public int TierOf(string sideId) => RankOf(sideId);

        public bool Unlocked(CatalogueEntry entry) => entry.tier <= TierOf(entry.side);

        // The rank that unlocks an entry.
        public RankDefinition UnlockedAt(CatalogueEntry entry)
        {
            List<RankDefinition> ranks = RanksOf(entry.side);
            return ranks[Math.Min(entry.tier, ranks.Count - 1)];
        }

        // (What opens a tier, as the player is told: in Career the rank's name ("the rank of Vice Admiral");
        // in Theatre Commander the renown ("1,200 renown"), no rank name, since his title is Admiral whatever the tier.)
        public string GateOf(RankDefinition rank) => Career.On(_state) ? $"the rank of {rank.name}" : $"{rank.renown:N0} renown";

        // "needs the rank of Rear Admiral" (Career), "opens at 1,200 renown" (Theatre Commander).
        public string GateText(RankDefinition rank) => Career.On(_state) ? $"needs the rank of {rank.name}" : $"opens at {rank.renown:N0} renown";

        // Points for one ship or one aircraft. ((Decks and fields) A carrier of the player's (her class Tracked: a wing kept)
        // CarrierDiscount less; her build time as before. The AI's, as before.)
        // ((1.0.3, B6: empty carriers 50 % off, the old 10 % wing discount gone) She is sold empty, her wing bought
        // with her aircraft by aircraft (WingCostOf: Forrestal 1,250 → 625, Enterprise and Kitty Hawk 1,400 → 700, America 750, Nimitz 800).)
        public int CostOf(CatalogueEntry entry)
        {
            int cost = CostOf(_catalog, entry);
            return PlayersCarrier(entry) ? (int)Math.Round(cost * (1 - CarrierDiscount)) : cost;
        }

        public const double CarrierDiscount = 0.5;
        private static readonly Hull ClassHull = new Hull();

        // ((1.0.3, B6) Whether the Shipyard sells this class with an air wing to choose: a carrier of the player's with a fixed-wing type.)
        public bool SellsWing(CatalogueEntry entry) => entry != null && PlayersCarrier(entry);

        // ((1.0.3, B6: LHAs are sold whole) A class that lifts battalions (campaign.json
        // ground.lift: the Tarawa, the Ivan Rogov) is an assault ship, never a carrier sold empty: full price, her aircraft and troops aboard.
        private bool Lifts(string unit) => _state.Definition.ground?.lift != null && _state.Definition.ground.lift.TryGetValue(unit, out int lift) && lift > 0;

        // (A type of a wing the unit data may not have (a modded or misnamed one): null, never a throw.)
        private AircraftSpec AircraftOf(string type)
        {
            try
            {
                return type == null ? null : _catalog.Aircraft(type);
            }
            catch (KeyNotFoundException)
            {
                return null;
            }
        }

        private string AircraftName(string type) => _catalog.DisplayName(type) ?? type;

        // ((1.0.3, B6: a granted carrier 30 % off, as before) What a carrier his superior grants him
        // costs in Career (Sim/AdmiraltyRequests): as before B6, GrantedCarrierDiscount off her listed price, as she arrives with 30 % of her
        // fixed-wing aircraft and all her helicopters (CarrierWings.JoinShort); any other class, as the Shipyard prices it.
        public const double GrantedCarrierDiscount = 0.1;

        public int GrantCostOf(CatalogueEntry entry, int aircraft = 0)
        {
            if (!SellsWing(entry))
                return OrderCostOf(entry, null, aircraft);
            int listed = CostOf(_catalog, entry);
            return ShipCost(_catalog, entry, null, null, (int)Math.Round(listed * (1 - GrantedCarrierDiscount)), LoadoutTier) + TroopsCostOf(entry);
        }

        // ((1.0.3, B6: the aircraft DCM gives her class in that campaign) One type of the wing a carrier of this class
        // would get: the hull she would be (NameHull, a preview: the name is not taken), her air group as the campaign has it (CarrierWings.Full:
        // the game's wing with the campaign's airWings), each type's squadrons as her wing's lines have them ("11 + 10").
        public sealed class WingType
        {
            public string Type;
            public int Full;
            public bool Helicopter;
            public List<int> Squadrons = new List<int>();
        }

        public List<WingType> WingFor(CatalogueEntry entry)
        {
            var types = new List<WingType>();
            if (!SellsWing(entry))
                return types;
            ShipSpec spec = _catalog.Ship(entry.unit);
            var next = new Hull { UnitIni = entry.unit };
            NameHull(_state, _catalog, next, entry.side, preview: true);
            Dictionary<string, string> lines = spec.WingLinesOf(next.Variant, next.Name);
            foreach (var (type, count) in CarrierWings.Full(spec, next))
            {
                if (count <= 0 || types.Any(t => t.Type == type))
                    continue;
                var wingType = new WingType { Type = type, Full = count, Helicopter = AircraftOf(type)?.Helicopter == true };
                if (lines != null && lines.TryGetValue(type, out string line))
                    foreach (string squadron in line.Split('|'))
                        if (AirWings.Count(squadron) is int n && n > 0)
                            wingType.Squadrons.Add(n);
                types.Add(wingType);
            }
            return types;
        }

        // ((1.0.3, B6: full price per aircraft) One aircraft of a carrier's wing bought with her: its Shipyard price (the
        // side's catalogue entry, CostOf), else, a type the side's Shipyard list does not sell, its value as CarrierWings.PriceOf values it
        // (`entry` null then).
        public int WingPriceOf(string sideId, string type, out CatalogueEntry entry)
        {
            entry = _state.Definition.catalogue.FirstOrDefault(e => e.side == sideId && e.aircraft && e.unit == type);
            // (A type the unit data lacks: 1 point, never a throw.)
            return entry != null ? CostOf(entry) : AircraftOf(type) is AircraftSpec spec ? Math.Max(1, (int)Math.Round(Scoring.AircraftValue(spec))) : 1;
        }

        // ((1.0.3, B6) What `wing` (aircraft by type) adds to a carrier's order: each fixed-wing type of her wing at WingPriceOf, at most her
        // count of it; her helicopters are always aboard and free (the 1.0.1 rule). 0 for a class sold without a wing.)
        public int WingCostOf(CatalogueEntry entry, IReadOnlyDictionary<string, int> wing)
        {
            if (wing == null || wing.Count == 0 || !SellsWing(entry))
                return 0;
            int cost = 0;
            foreach (WingType type in WingFor(entry))
                if (!type.Helicopter && wing.TryGetValue(type.Type, out int n) && n > 0)
                    cost += Math.Min(n, type.Full) * WingPriceOf(entry.side, type.Type, out _);
            return cost;
        }

        // ((1.0.3, B6) Why `wing` can't be bought with this carrier (a type not of her wing, more than her wing holds, a type the side's rank has
        // not unlocked: the Shipyard's lock text), or null.
        public string WingRefusal(CatalogueEntry entry, IReadOnlyDictionary<string, int> wing)
        {
            if (wing == null || wing.Count == 0)
                return null;
            List<WingType> types = WingFor(entry);
            foreach (var (type, n) in wing)
            {
                if (n <= 0)
                    continue;
                WingType of = types.FirstOrDefault(t => t.Type == type);
                if (of == null)
                    return $"{AircraftName(type)} is not of her air wing.";
                // (Her helicopters: never bought, always aboard.)
                if (of.Helicopter)
                    return $"Her {AircraftName(type)} come aboard with her, free: they are not bought.";
                if (n > of.Full)
                    return $"Her air wing holds {of.Full} {AircraftName(type)}.";
                WingPriceOf(entry.side, type, out CatalogueEntry listed);
                if (listed != null && !Unlocked(listed))
                    return $"{NameOf(listed)} {GateText(UnlockedAt(listed))}.";
            }
            return null;
        }

        // (Only a wing with a fixed-wing type: those are the aircraft she joins short of (JoinShort keeps every
        // helicopter, and an aircraft not in the catalogue counts as fixed-wing there too). A Moskva, Role=CVS with 12 Ka-25 in her unit file,
        // joins whole at full price.)
        // ((1.0.3, B6: LHAs are sold whole) Nor an assault ship that lifts battalions: Lifts.)
        private bool PlayersCarrier(CatalogueEntry entry) =>
            !entry.aircraft && !entry.ground && _state.IsPlayerSide(entry.side) && !Lifts(entry.unit) && _catalog.Ship(entry.unit) is ShipSpec spec && CarrierWings.Tracked(spec, ClassHull)
            && CarrierWings.Full(spec, ClassHull).Any(g => g.Count > 0 && AircraftOf(g.Aircraft)?.Helicopter != true);

        // ((Rework M1c) The same without a Shipyards: Sim/CareerStarts prices a start's ships and squadrons as the shipyard does.)
        // ((Custom weapons, prices as the game's, P1) A ship: the game's price of the fit she sails in by default,
        // her class's value (the game's "Default" price) plus the game's difference for that fit (ShipSpec.CostOver); an entry's own `cost` is its
        // default fit's. What sinking her is worth stays her value (Scoring.ShipValue). Aircraft and ground forces as before.)
        public static int CostOf(IUnitCatalog catalog, CatalogueEntry entry) =>
            entry.cost > 0 ? entry.cost
                : entry.ground ? GroundCost
                : entry.aircraft ? (int)Math.Round(Scoring.AircraftValue(catalog.Aircraft(entry.unit)))
                : catalog.Ship(entry.unit) is ShipSpec spec ? (int)Math.Round(Scoring.ShipValue(spec) + spec.CostOver(null)) : 0;

        // --- Decommissioning (1.0.1 rq-sell) ---------------------------------------------------------------
        // ((1.0.1 rq-sell: decommission only, refunding 35 % of the catalogue cost) A ship of the player's in port taken out of service
        // from the base's Fleet tab: gone for good, DecommissionShare of her worth as she is (ValueAsSheIs; at most her class's catalogue price, the
        // Shipyard's CostOf; a class not in the catalogue: the game's price of it) to her side's points, damaged or not. In Career a ship of his command (Career.Commands), as any order
        // at the base; not a ship lent to him, his flagship, the last ship of a Captain's own task force, one in refit, one whose aircraft are up,
        // nor a convoy's.)
        public const double DecommissionShare = 0.35;

        public int DecommissionPoints(Hull ship, string sideId)
        {
            CatalogueEntry entry = _state.Definition.catalogue?.FirstOrDefault(e => !e.aircraft && !e.ground && e.unit == ship.UnitIni && e.side == sideId)
                                   ?? new CatalogueEntry { unit = ship.UnitIni, side = sideId };
            return (int)Math.Round(DecommissionShare * ValueAsSheIs(entry, ship));
        }

        // ((1.0.1, package 3: an EMPTY hull bought for its empty price and decommissioned paid 35 % of the standard price, so buying
        // empty and decommissioning printed points) Her worth as she is now: her loadout's empty price (EmptyCostOf, floor Fits.EmptyLeast) plus the
        // rounds aboard at the class's prices (Fits.WeaponValue: beyond her standard total at its premium), never more than her class's standard
        // price (CostOf), which a ship with her standard fit full still gets exactly; a class without pools, that price.)
        private int ValueAsSheIs(CatalogueEntry entry, Hull ship)
        {
            int standard = CostOf(entry);
            ShipSpec spec = _catalog.Ship(ship.UnitIni);
            if (!Fits.HasPools(spec, ship.Loadout))
                return standard;
            IReadOnlyDictionary<string, int> aboard = ship.Ammo.Count > 0 ? ship.Ammo : (IReadOnlyDictionary<string, int>)Logistics.FullLoad(spec, ship);
            double rounds = 0;
            foreach (KeyValuePair<string, int> e in aboard)
                rounds += Fits.WeaponValue(spec, ship.Loadout, e.Key, e.Value);
            return Math.Min(standard, EmptyCostOf(entry, ship.Loadout) + Fits.Points(rounds));
        }

        // Why `ship` of `group` can't be decommissioned now (null: she can).
        public string DecommissionRefused(TaskForce group, Hull ship)
        {
            if (group == null || ship == null || !group.Ships.Contains(ship) || group.AtSea)
                return "Only a ship in port can be decommissioned.";
            if (!Career.Commands(_state, group))
                return Career.OutsideText(_state, group) ?? "Not one of ours.";
            if ((Lessons.RefusedBase(_state, group.PortId) ?? Lessons.RefusedUnit(_state, group)) is string locked)
                return locked;
            if (group.Convoy != null)
                return $"{ship.Name} sails in a convoy: she isn't yours to decommission.";
            if (ship.LoanedFor != 0)
                return $"{ship.Name} is lent to you for an order: she goes back when it is over.";
            if (ship.RefitTo != null)
                return $"{ship.Name} is in refit: cancel or finish it first.";
            if (_state.Flights.Any(f => f.CarrierHullId == ship.Id))
                return $"{ship.Name} has aircraft in the air: land them first.";
            // ((1.0.1, her aircraft going ashore) Nor one arming on her deck: they would be neither aboard nor ashore.)
            if (_state.PendingFlights.Any(p => p.CarrierHullId == ship.Id))
                return $"{ship.Name} has aircraft arming on deck: stand them down first.";
            if (Career.On(_state) && _state.CareerProgress?.FlagshipHullId == ship.Id)
                return $"{ship.Name} is your flagship.";
            if (group.Ships.Count == 1 && Career.PlayerNode(_state) is CommandNode post && post.Level == CommandLevel.TaskForce && post.MoverId == group.Id)
                return $"{ship.Name} is the last ship of your command.";
            return null;
        }

        // Freeze only values, never live hulls or airfields. The same ordered
        // batch drives the confirmation text, the host check and settlement.
        internal sealed class Removal
        {
            public readonly int Group, Hull, Points;
            public readonly bool Dissolves, WaitingToSail;
            public readonly string Port;
            public readonly IReadOnlyList<(string Type, int Count, string Field, int Capacity, int Based, int Planned)> Aircraft;

            internal Removal(TaskForce group, Hull hull, int points, bool dissolves,
                List<(string Type, int Count, string Field, int Capacity, int Based, int Planned)> aircraft)
            {
                Group = group.Id;
                Dissolves = dissolves;
                WaitingToSail = group.SailWhenCalm;
                Hull = hull.Id;
                Port = group.PortId;
                Points = points;
                Aircraft = aircraft.AsReadOnly();
            }
        }

        internal IReadOnlyList<Removal> QuoteDecommission(IReadOnlyList<(TaskForce Group, Hull Ship)> ships)
        {
            var planned = new Dictionary<string, int>();
            // Only a change to the group's survival changes the consequence
            // reviewed by the player. Unselected escorts may otherwise move.
            var selected = new Dictionary<int, int>();
            foreach (var (group, _) in ships)
                selected[group.Id] = selected.TryGetValue(group.Id, out int previousCount) ? previousCount + 1 : 1;
            var terms = new List<Removal>(ships.Count);
            Dictionary<string, int> based = null;
            foreach (var (group, ship) in ships)
            {
                var aircraft = new List<(string, int, string, int, int, int)>();
                foreach (var (type, count, field) in AircraftAshore(group, ship, planned))
                    aircraft.Add((type, count, field?.id, field == null ? 0 : FieldLimits.Of(field, _catalog),
                        field == null ? 0 : FieldLimits.Count(based ??= FieldLimits.Based(_state, group.SideId), field.id),
                        field == null ? 0 : planned[field.id]));
                terms.Add(new Removal(group, ship, DecommissionPoints(ship, group.SideId),
                    selected[group.Id] == group.Ships.Count, aircraft));
            }
            return terms.AsReadOnly();
        }

        internal IEnumerable<(string Type, int Count, BaseDefinition Field)> Destinations(Removal terms) =>
            terms.Aircraft.Select(a => (a.Type, a.Count, a.Field == null ? null : _state.Base(a.Field)));

        // Each ship decommissioned, her points to her side (all or none: the first refusal said). A group left empty is gone.
        public string Decommission(IReadOnlyList<(TaskForce Group, Hull Ship)> ships)
        {
            if (ships == null || ships.Count == 0)
                return "Tick the ships to decommission first.";
            foreach (var (group, ship) in ships)
                if (DecommissionRefused(group, ship) is string refused)
                    return refused;
            // (A Captain's own group emptied by several at once: its last ship is kept by the refusal above only one at a time.)
            if (Career.PlayerNode(_state) is CommandNode own && own.Level == CommandLevel.TaskForce
                && _state.TaskForces.FirstOrDefault(t => t.Id == own.MoverId) is TaskForce his && his.Ships.All(s => ships.Any(x => x.Ship == s)))
                return "The last ship of your command stays in service.";
            var quote = QuoteDecommission(ships);
            for (int i = 0; i < ships.Count; i++)
            {
                var (group, ship) = ships[i];
                int points = quote[i].Points;
                _state.Points[group.SideId] = _state.PointsOf(group.SideId) + points;
                // ((1.0.1: her aircraft are sent ashore) Her aircraft aboard first, before she goes.)
                string ashore = AshoreLine(SendAshore(group, ship, quote[i]));
                group.Ships.Remove(ship);
                group.Stations.Remove(ship.Id);
                _state.Tell(group.SideId, $"{ship.Name} decommissioned at {_state.Base(group.PortId)?.name}: {points:N0} points back." + (ashore != null ? $" {ashore}" : ""),
                            MessageKind.Fleet, MessageLevel.Routine, _state.Position(_state.Base(group.PortId)), group.Id);
                // ((Package 3, S4) As Orders.Transfer: an emptied group's orders, missions and holds on it ended (no group took its
                // ships: Admiralty.Decommissioned, Missions.Decommissioned, its disengagements and a merge naming it dropped); a group left, its speed
                // and its flag (Flags.OfTaskForce) again.)
                if (group.Ships.Count == 0)
                {
                    _state.TaskForces.Remove(group);
                    Admiralty.Decommissioned(_state, group);
                    Missions.Decommissioned(_state, group, FlightHome);
                    _state.Disengaged.RemoveAll(d => d.A == group.Id || d.B == group.Id);
                    foreach (Disengagement held in _state.Disengaged.Where(d => d.WithdrawingId == group.Id))
                        held.WithdrawingId = 0;
                    if (_state.PendingMerge is PendingMerge merge && (merge.FromId == group.Id || merge.IntoId == group.Id))
                        _state.PendingMerge = null;
                }
                else
                {
                    group.SpeedKnots = Logistics.SpeedOf(group, _catalog);
                    group.Nation = Flags.OfTaskForce(_state, _catalog, group, group.Nation);
                }
            }
            _state.Command?.Sync(_state);
            return null;
        }

        // ((1.0.1: her aircraft are sent ashore) Where a decommissioned ship's aircraft aboard (her wing's counts, CarrierWings.Aboard)
        // go, by type: the port's own airfield (BattleFields.FieldOf: the field that shares the port) while it is her side's; a port without one,
        // the nearest field of her side within the type's ferry reach (its longest-ranged loadout in service, Rebases.LegShare of its range, as a
        // rebase's leg); none: lost (Field null). The refund stays the hull's alone.
        // ((1.0.1, package 3) A field's room counts her other types going there too, and, given `planned` (by field: those of the
        // ships ahead of her in one batch, added to as she is placed), the batch's: the first press's line for several ships says what the second
        // press does, which sends them ship by ship, each ship's aircraft based before the next is placed.)
        public List<(string Type, int Count, BaseDefinition Field)> AircraftAshore(TaskForce group, Hull ship, Dictionary<string, int> planned = null)
        {
            var ashore = new List<(string Type, int Count, BaseDefinition Field)>();
            if (group == null || ship == null || !(_catalog.Ship(ship.UnitIni) is ShipSpec spec) || !CarrierWings.Tracked(spec, ship))
                return ashore;
            planned ??= new Dictionary<string, int>();
            BaseDefinition port = _state.Base(group.PortId);
            BaseDefinition own = port == null ? null : BattleFields.FieldOf(_state.Definition, port.id);
            if (own != null && _state.OwnerOf(own.id) != group.SideId)
                own = null;
            foreach (var (type, count) in CarrierWings.Aboard(spec, ship).Where(g => g.Count > 0))
            {
                BaseDefinition field = own;
                if (field == null && port != null && _catalog.Aircraft(type) is AircraftSpec aircraft
                    && aircraft.LoadoutsIn(_state.Now.Year).OrderByDescending(l => l.RangeFactor).FirstOrDefault() is LoadoutSpec longest)
                {
                    double reach = aircraft.RangeNm(longest) * Rebases.LegShare;
                    Geo.GeoPoint from = _state.Position(port);
                    // ((Package 3, S3) The nearest with room for them (FieldLimits.RoomFirst), the next if it is full; all full, the nearest.)
                    List<BaseDefinition> inReach = _state.Definition.bases
                        .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == group.SideId)
                        .Select(b => (Field: b, Nm: Geo.GeoPoint.DistanceNm(from, _state.Position(b))))
                        .Where(x => x.Nm <= reach).OrderBy(x => x.Nm).Select(x => x.Field).ToList();
                    field = inReach.Count == 0 ? null : FieldLimits.RoomFirst(_state, _catalog, group.SideId, count, inReach, planned);
                }
                if (field != null)
                    planned[field.id] = (planned.TryGetValue(field.id, out int already) ? already : 0) + count;
                ashore.Add((type, count, field));
            }
            return ashore;
        }

        // "Her aircraft go ashore: 24 to Atsugi AB, 2 lost (no field of ours in reach)."; null with none aboard.
        public string AshoreLine(IEnumerable<(string Type, int Count, BaseDefinition Field)> ashore)
        {
            var parts = ashore?.Where(a => a.Count > 0).GroupBy(a => a.Field).Select(g => (g.Key, Count: g.Sum(a => a.Count))).ToList();
            if (parts == null || parts.Count == 0)
                return null;
            return "Her aircraft go ashore: " + string.Join(", ", parts.OrderBy(p => p.Key == null).Select(p => p.Key != null ? $"{p.Count} to {p.Key.name}" : $"{p.Count} lost (no field of ours in reach)")) + ".";
        }

        // Each type's aircraft to its field (AircraftAshore): the field's squadron of the type (SquadronRule.TypeAt), else a new one ("F-14A Tomcat
        // Squadron, Atsugi"), ready, the field's stores target raised for them (as a carrier's detachment ashore); her wing's detachments already ashore
        // become the field's own squadrons. In Career they are his while the field is inside his post (a squadron goes by its base), else its
        // commander's. What it did, for the line.
        private List<(string Type, int Count, BaseDefinition Field)> SendAshore(TaskForce group, Hull ship, Removal terms)
        {
            var ashore = Destinations(terms).ToList();
            foreach (var (type, count, field) in ashore.Where(a => a.Field != null))
            {
                FieldLimits.Arriving(_state, _catalog, group.SideId, field, count);
                // ((Package 3, S3) Each under her flag, kept where its squadron flies another (SquadronRule.KeepFlag, as AddAircraft).)
                string flag = !string.IsNullOrEmpty(group.Nation) ? _state.NationOf(group.SideId, group.Nation) : Flags.OfAircraft(_state, group.SideId, type, field.nation);
                Squadron squadron = SquadronRule.TypeAt(_state, field.id, group.SideId, type);
                if (squadron == null)
                {
                    squadron = new Squadron { Id = _state.NextId(), Name = SquadronRule.NewName(_state, _catalog, type, field), SideId = group.SideId, BaseId = field.id,
                                              Nation = flag != null && flag != field.nation ? flag : null };
                    _state.Squadrons.Add(squadron);
                }
                // (Those landed aboard and still being seen to (her deck's recoveries) arrive in maintenance until then; a tanker loaded, as any made.)
                var servicing = new Queue<DateTime>(ship.Recovering.Where(r => r.Type == type && r.Until > _state.Now)
                    .SelectMany(r => Enumerable.Repeat(r.Until, Math.Max(0, r.Count))).Take(count));
                for (int i = 0; i < count; i++)
                {
                    var airframe = new Airframe { Id = _state.NextId(), UnitIni = type, Status = AirframeStatus.Ready,
                                                  TankerFuelT = Tankers.Capacity(_state.Definition, type)?.fuelT ?? 0 };
                    if (servicing.Count > 0)
                    {
                        airframe.Status = AirframeStatus.Maintenance;
                        airframe.Until = servicing.Dequeue();
                    }
                    squadron.Airframes.Add(airframe);
                    SquadronRule.KeepFlag(_state, squadron, airframe, flag);
                }
                if (_catalog.Aircraft(type) is AircraftSpec spec)
                    Logistics.AddAircraftStores(Logistics.TargetFor(_state, field.id), _catalog, spec, count);
            }
            foreach (Squadron detached in _state.Squadrons.Where(s => s.DetachedFromHullId == ship.Id))
                detached.DetachedFromHullId = 0;
            return ashore;
        }

        // (A ship's value as before P1's ruling (its entry's cost, else Scoring.ShipValue): build times stay on it, not on her fit's price.)
        private static int ValueOf(IUnitCatalog catalog, CatalogueEntry entry) =>
            entry.cost > 0 || entry.aircraft || entry.ground ? CostOf(catalog, entry) : (int)Math.Round(Scoring.ShipValue(catalog.Ship(entry.unit)));

        // Points for an order: one ship (in `loadout` with `fit`; a landing ship with its troops), or a flight of `aircraft` aircraft
        // (AircraftPerOrder when 0).
        public int OrderCostOf(CatalogueEntry entry, string loadout = null, int aircraft = 0, ShipFit fit = null) =>
            entry.aircraft ? CostOf(entry) * (aircraft > 0 ? aircraft : AircraftPerOrder) + TroopsCostOf(entry)
            : entry.ground ? CostOf(entry) + TroopsCostOf(entry)
            : ShipCostOf(entry, loadout, fit) + TroopsCostOf(entry);

        // ((Custom weapons, CS-rules R3) "The cost of ships should be the empty cost the same way the base game does it") ((Custom weapons, prices as
        // the game's, P1, P7) A ship class's empty price in a named loadout: that loadout's price (CostOf for the default one; plus the game's
        // difference between the two for another, ShipSpec.CostOverDefault) less the value of its standard fit, never under Fits.EmptyLeast (1 point: the game has no
        // floor; this only keeps an empty order from paying the player). The price here is the entry's (its own `cost`, the player's carrier 10 % less),
        // the round prices the class's, so only an entry whose standard weapons are worth its price or more costs more than its price with them;
        // stripping her refunds only what her weapons cost. R2's old cap on the multiplier and its quarter floor are gone.) A loadout without pools: its price.
        public int EmptyCostOf(CatalogueEntry entry, string loadout = null) => EmptyCost(_catalog.Ship(entry.unit), loadout, CostOf(entry));

        // ((CS-rules R8) The same without a Shipyards, by the static CostOf (the default loadout): Sim/CareerStarts.)
        public static int EmptyCostOf(IUnitCatalog catalog, CatalogueEntry entry) => EmptyCost(catalog.Ship(entry.unit), null, CostOf(catalog, entry));

        // (P1) A loadout's price: the entry's price (her default fit's), plus the game's difference between this fit and that one.
        private static int LoadoutPrice(ShipSpec spec, string loadout, int cost) => spec == null ? cost : cost + spec.CostOverDefault(loadout);

        private static int EmptyCost(ShipSpec spec, string loadout, int cost)
        {
            int price = LoadoutPrice(spec, loadout, cost);
            return !Fits.HasPools(spec, loadout) ? price : Math.Max(Fits.EmptyLeast, price - Fits.StandardValue(spec, loadout));
        }

        // ((CS-rules R3; prices as the game's, P1, P7) One ship's price in `loadout` (null: the default) with `fit` (null: that loadout's standard one):
        // the loadout's empty price plus the fit's value, which for its standard fit is the loadout's price (today's for the default one). UpgradeShare
        // goes for a loadout with pools; a loadout without pools costs what it did: its price, UpgradeShare more for one above its entry's tier.)
        public int ShipCostOf(CatalogueEntry entry, string loadout = null, ShipFit fit = null) => ShipCost(_catalog, entry, loadout, fit, CostOf(entry), LoadoutTier);

        // ((CS-rules R8) The same by the static CostOf, no rank rule (a Career start's first task force ignores tiers): Sim/CareerStarts.)
        public static int ShipCostOf(IUnitCatalog catalog, CatalogueEntry entry, ShipFit fit) => ShipCost(catalog, entry, null, fit, CostOf(catalog, entry), null);

        private static int ShipCost(IUnitCatalog catalog, CatalogueEntry entry, string loadout, ShipFit fit, int cost, Func<CatalogueEntry, string, int> tier)
        {
            ShipSpec spec = catalog.Ship(entry.unit);
            if (Fits.HasPools(spec, loadout) || spec != null && spec.LoadoutCost.Count > 0)
                return ShipCostIn(spec, loadout, fit, cost);
            return cost + (loadout != null && tier != null && tier(entry, loadout) > entry.tier ? (int)Math.Round(cost * UpgradeShare) : 0);
        }

        // ((Custom weapons, Career fit choice) One ship's price in `loadout` with `fit` from her entry's price `cost` (CostOf: her
        // default fit's), no rank rule: a loadout with pools its empty price plus the fit's value; ((P1) a fit without pools the game
        // prices (a loadout cost listed for it or her default one): the game's price of it); else `cost`. ShipCost's rule, and a Career start's pick in a
        // fit other than her fit of the year (CareerStarts.ShipPriceOf).)
        public static int ShipCostIn(ShipSpec spec, string loadout, ShipFit fit, int cost) =>
            Fits.HasPools(spec, loadout) ? EmptyCost(spec, loadout, cost) + Fits.Value(spec, loadout, fit)
            : spec != null && spec.LoadoutCost.Count > 0 ? LoadoutPrice(spec, loadout, cost) : cost;

        // ((Custom weapons, Career fit choice) Her empty price in `loadout` from her entry's price `cost`, as EmptyCostOf: CareerStarts.EmptyPriceOf.)
        public static int EmptyCostIn(ShipSpec spec, string loadout, int cost) => EmptyCost(spec, loadout, cost);

        // ((Custom weapons, prices as the game's, P7) What a ship of ours is worth in `loadout` with `fit` (null: its standard one), for a refit
        // (Refits.Quote): the loadout's empty price plus her fit's value; a loadout without pools its price (no rank rule: there and back nets nothing).)
        public int WorthOf(CatalogueEntry entry, string loadout, ShipFit fit)
        {
            ShipSpec spec = _catalog.Ship(entry.unit);
            int cost = CostOf(entry);
            return Fits.HasPools(spec, loadout) ? EmptyCost(spec, loadout, cost) + Fits.Value(spec, loadout, fit) : LoadoutPrice(spec, loadout, cost);
        }

        // --- Landing ships and their troops --------------------------------------------------------------------

        // A landing ship comes with its troops (landing forces and assault ships are ordered as one): as many battalions
        // as it lifts (campaign.json ground.lift) of its nation's landing force (else its side's first). None for
        // other ships.
        public (GroundUnitTemplate Template, int Count) TroopsOf(string sideId, string nation, string unit)
        {
            if (!_state.Definition.ground.lift.TryGetValue(unit ?? "", out int lift) || lift <= 0)
                return (null, 0);
            GroundUnitTemplate template = _state.Definition.ground.units.FirstOrDefault(u => u.side == sideId && u.nation == nation)
                                          ?? _state.Definition.ground.units.FirstOrDefault(u => u.side == sideId);
            return template == null ? (null, 0) : (template, lift);
        }

        public (GroundUnitTemplate Template, int Count) TroopsOf(CatalogueEntry entry) =>
            entry.aircraft || entry.ground ? (null, 0) : TroopsOf(entry.side, entry.nation, entry.unit);

        // What a battalion costs: its catalogue entry's price if it has one, else GroundCost.
        public int BattalionCost(GroundUnitTemplate template) =>
            _state.Definition.catalogue.FirstOrDefault(e => e.ground && e.unit == template.id) is CatalogueEntry e && e.cost > 0 ? e.cost : GroundCost;

        private int TroopsCostOf(CatalogueEntry entry)
        {
            var (template, count) = TroopsOf(entry);
            return template == null ? 0 : count * BattalionCost(template);
        }

        // --- Loadouts ------------------------------------------------------------------------------------

        // A ship class's loadouts (none: it has only its default one).
        public List<ShipLoadout> LoadoutsOf(CatalogueEntry entry) =>
            entry.aircraft || entry.ground ? new List<ShipLoadout>() : _catalog.Ship(entry.unit).Loadouts;

        // The tier (rank) a loadout of the class needs (see the class comment).
        public int LoadoutTier(CatalogueEntry entry, string loadout) =>
            LoadoutTierOf(_catalog.Ship(entry.unit), loadout, _state.Definition.start.Year, entry.tier, RanksOf(entry.side).Count);

        // ((Custom weapons, Career fit choice: the Shipyard's rule) The rule itself, pure, shared with the Career builder
        // (CareerStarts.FitLock): her class's tier `classTier`; a loadout other than her fit of the year dated after `year` a tier a year later (one at
        // least), an undated one not named Default nor Early one tier more; never past the side's last rank (`ranks` of them).
        public static int LoadoutTierOf(ShipSpec spec, string loadout, int year, int classTier, int ranks)
        {
            ShipLoadout l = spec?.Loadouts.FirstOrDefault(x => x.Name == loadout);
            int tier = classTier;
            if (l != null && l.Name != spec.DefaultLoadout)
            {
                if (l.Year > year)
                    tier += Math.Max(1, l.Year - year);
                else if (l.Year == 0 && l.Name != "Default" && l.Name != "Early")
                    tier += 1;
            }
            return Math.Min(tier, ranks - 1);
        }

        public bool LoadoutUnlocked(CatalogueEntry entry, string loadout) => LoadoutTier(entry, loadout) <= TierOf(entry.side);

        public RankDefinition LoadoutUnlockedAt(CatalogueEntry entry, string loadout) => RanksOf(entry.side)[LoadoutTier(entry, loadout)];

        // The newest loadout the side may order (by year, then by tier), else the class's default.
        public string BestLoadout(CatalogueEntry entry)
        {
            ShipLoadout best = LoadoutsOf(entry).Where(l => LoadoutUnlocked(entry, l.Name))
                .OrderByDescending(l => LoadoutTier(entry, l.Name)).ThenByDescending(l => l.Year).FirstOrDefault();
            return best?.Name;
        }

        // An entry's build time (rework A): its time on the old scale (ScaleDaysOf), a ship's or a landing force's mapped onto
        // 1 to 6 days (BuildDays), aircraft's cut to AircraftShare (AircraftBuildDays); in half days.
        public double DaysOf(CatalogueEntry entry) => entry.aircraft ? AircraftBuildDays(ScaleDaysOf(entry)) : BuildDays(ScaleDaysOf(entry));

        // (Rework A: half-day steps, the order unchanged) A ship's (or a landing force's) days on the old scale,
        // ScaleMinDays..ScaleMaxDays (5 to 20), mapped linearly onto MinShipDays..MaxShipDays (1 to 6), to the nearest DayStep: 5 -> 1,
        // 6-7 -> 1.5, 8 -> 2, 9-10 -> 2.5, 11 -> 3, 12-13 -> 3.5, 14 -> 4, 15-16 -> 4.5, 17 -> 5, 18-19 -> 5.5, 20 -> 6 (a landing force's 8: 2);
        // outside the scale held to its ends. It also re-times an older save's orders (CampaignSave, format 2 -> 3).
        public static double BuildDays(double scaleDays) =>
            Step(MinShipDays + (Math.Max(ScaleMinDays, Math.Min(ScaleMaxDays, scaleDays)) - ScaleMinDays) * (MaxShipDays - MinShipDays) / (ScaleMaxDays - ScaleMinDays));

        // (Rework A: aircraft x0.3, at least 0.5 day, half-day steps) A flight's days on the old scale cut to AircraftShare, to the
        // nearest DayStep, MinAircraftDays to MaxAircraftDays: an F-4E 1 day, an F/A-18 1.5, a P-3C 2, an F-14 2.5, an E-2C 3.
        public static double AircraftBuildDays(double scaleDays) =>
            Math.Max(MinAircraftDays, Math.Min(MaxAircraftDays, Step(AircraftShare * scaleDays)));

        private static double Step(double days) => Math.Round(days / DayStep, MidpointRounding.AwayFromZero) * DayStep;

        // Its time on the old scale (0.23.1 to 0.25), in whole days: the catalogue's own days if it gives them (campaign.json "days"
        // are on this scale), else the time from the cost: a ship's on ShipSpan, aircraft and landing forces cut to BuildTimeShare (at
        // least a day).
        public double ScaleDaysOf(CatalogueEntry entry) =>
            entry.days > 0 ? entry.days
                : Math.Max(1, Math.Round(entry.ground ? BuildTimeShare * GroundDays
                    : entry.aircraft ? BuildTimeShare * (AircraftDays + CostOf(entry) / AircraftPointsPerDay) : ShipDaysOf(entry)));

        // (By its build cost when the catalogue gives one, the carriers' doubled prices aside.)
        // ((Decks and fields) The full price, a player's carrier's discount aside: her build time unchanged.)
        private double RawShipDays(CatalogueEntry entry) => ShipDays + (entry.buildCost > 0 ? entry.buildCost : ValueOf(_catalog, entry)) / ShipPointsPerDay;

        // A ship's build time on the spread from ScaleMinDays (the shortest the player can order, of those the catalogue gives
        // no days) to ScaleSpreadDays (its longest), in proportion between; a class outside the player's range (the AI's) held
        // within it; all the same length (or the player with none to go by): ScaleSpreadDays. (0.23.1, carriers longest:
        // with the game's prices an Alaska or a Ticonderoga outran a Kitty Hawk; the carriers have their own days in the
        // catalogue, 16 to ScaleMaxDays, and every other ship stays under them.) On the old scale: DaysOf maps it (BuildDays).
        private double ShipDaysOf(CatalogueEntry entry)
        {
            (double shortest, double longest) = ShipSpan;
            return longest <= shortest ? ScaleSpreadDays
                : ScaleMinDays + (ScaleSpreadDays - ScaleMinDays) * Math.Max(0, Math.Min(1, (RawShipDays(entry) - shortest) / (longest - shortest)));
        }

        private (double Shortest, double Longest)? _shipSpan;
        private (double Shortest, double Longest) ShipSpan => _shipSpan ??= CatalogueOf(_state.PlayerSideId)
            .Where(e => !e.aircraft && !e.ground && e.days <= 0).Select(RawShipDays).ToList() is var raw && raw.Count > 0
            ? (raw.Min(), raw.Max()) : (0, 0);

        // The side's depots, which build and receive what it orders.
        public IEnumerable<BaseDefinition> DepotsOf(string sideId) =>
            _state.Definition.bases.Where(b => _state.IsDepot(b) && _state.OwnerOf(b.id) == sideId);

        // Where a nation's new ships join the fleet: the first of its yards the side still holds (campaign.json "yards": Pearl
        // Harbor for the US, Yokosuka for Japan, Sydney for Australia; Vladivostok then Cam Ranh for the Soviet Union,
        // Shanghai then Cam Ranh for China), else the side's first depot still held; null with none. (Rework A: the player's
        // default join, and where a ship is built; where it joins is DeliveryYard's: the player's pick, the AI's front port by
        // share, until rework P2 took the AI's yards; the turn by turn between a nation's yards, 0.20, is left only in TodaysYard, the fallback.)
        public BaseDefinition YardFor(string sideId, string nation)
        {
            if (YardsOf(sideId, nation).FirstOrDefault() is BaseDefinition yard)
                return yard;
            return DepotsOf(sideId).FirstOrDefault(d => d.nation == nation) ?? DepotsOf(sideId).FirstOrDefault();
        }

        // A nation's yards its side holds (campaign.json yards, in order).
        public List<BaseDefinition> YardsOf(string sideId, string nation) =>
            _state.Definition.YardsOf(nation).Select(_state.Definition.Base).Where(b => b != null && _state.OwnerOf(b.id) == sideId).ToList();

        // Where an order ready now joins (rework A, delivery ports):
        // - the player's ships and aircraft (not its landing forces): at the port or airfield picked when ordering (BuildOrder.YardId,
        //   the nation's yard or its field by default), while its side holds it and it is not on the front line; else at the nearest
        //   safe one of its side (DeliversAt), told where and why (a Production notice); with none safe, today's rule (TodaysYard);
        // - landing forces, and (rework P2: the AI orders nothing, its delivery rules are gone) any other side's order: today's rule.
        private BaseDefinition DeliveryYard(BuildOrder order)
        {
            // ((Rework G6) Asked for: the nearest friendly port as it arrives, his fleet's main base, his field: Admiralty.RequestPort.
            // None left: the ordinary rule.)
            if (order.Requested && RequestPort?.Invoke(order.Aircraft) is BaseDefinition asked)
                return asked;
            if (_state.IsPlayerSide(order.SideId) && !order.Ground)
            {
                BaseDefinition at = DeliversAt(order, out BaseDefinition target, out bool fallback);
                if (fallback)
                    at = TodaysYard(order, target);
                if (at == null || target == null || (at.id == target.id && !fallback))
                    return at;
                string why = _state.OwnerOf(target.id) != order.SideId ? "it is lost to the enemy" : $"it is on the front line (an enemy base or a known enemy group within {YardThreatNm:0} nm)";
                string joins = order.Aircraft ? "They join" : "It joins";
                // ((Rework A) The fallback told too: no safe port or field left, today's rule.)
                _state.Tell(order.SideId, at.id == target.id
                        ? $"{Describe(order)} joins at {target.name} although {why}: no safe {(order.Aircraft ? "airfield" : "port")} is left."
                        : fallback
                            ? $"{Describe(order)} could not join at {target.name}: {why}. No safe {(order.Aircraft ? "airfield" : "port")} is left: {joins.ToLowerInvariant()} at {at.name}."
                            : $"{Describe(order)} could not join at {target.name}: {why}. {joins} at {at.name}, the nearest safe {(order.Aircraft ? "airfield" : "port")}, instead.",
                    MessageKind.Production, MessageLevel.Notice, _state.Position(at));
                return at;
            }
            return TodaysYard(order, null);
        }

        // Today's rule (0.20 to 0.25), the fallback of the rules above: for a player's order with no safe port left, the one it was
        // for while its side holds it (threatened or not, as 0.24.3's picked yard); else of its nation's yards, those with no known
        // enemy ship near (Threatened; all if none is safe), turn by turn (CampaignState.YardTurns); aircraft and landing forces where
        // they always did (YardFor). ((Rework P2) The AI's own rules here, its landing ships on the front with fewer and its aircraft on
        // a starved front, went with its orders.)
        private BaseDefinition TodaysYard(BuildOrder order, BaseDefinition target)
        {
            if (target != null && _state.OwnerOf(target.id) == order.SideId)
                return target;
            List<BaseDefinition> yards = order.Aircraft || order.Ground ? new List<BaseDefinition>() : YardsOf(order.SideId, order.Nation);
            if (yards.Count < 2)
                return YardFor(order.SideId, order.Nation, order.Aircraft);
            List<BaseDefinition> safe = yards.Where(y => Threatened?.Invoke(order.SideId, _state.Position(y)) != true).ToList();
            if (safe.Count == 0)
                safe = yards;
            string key = $"{order.SideId}:{order.Nation}";
            int turn = _state.YardTurns.TryGetValue(key, out int n) ? n : 0;
            _state.YardTurns[key] = turn + 1;
            return safe[turn % safe.Count];
        }

        // Where new aircraft join: the airfield next to the yard, else one that draws from it, else the nearest airfield
        // of the same nation the side holds, else its nearest.
        public BaseDefinition AirfieldFor(BaseDefinition yard, string sideId)
        {
            if (yard == null)
                return null;
            var held = _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == sideId).ToList();
            BaseDefinition colocated = _state.Definition.ColocatedAirfield(yard);
            if (colocated != null && held.Contains(colocated))
                return colocated;
            Geo.GeoPoint at = _state.Position(yard);
            return held.FirstOrDefault(a => a.port == yard.id)
                   ?? held.Where(a => a.nation == yard.nation).OrderBy(a => Geo.GeoPoint.DistanceNm(_state.Position(a), at)).FirstOrDefault()
                   ?? held.OrderBy(a => Geo.GeoPoint.DistanceNm(_state.Position(a), at)).FirstOrDefault();
        }

        // A nation's yard (ships, landing forces), or the airfield by it (aircraft): today's join, and the player's default.
        public BaseDefinition YardFor(string sideId, string nation, bool aircraft)
        {
            BaseDefinition yard = YardFor(sideId, nation);
            return aircraft ? AirfieldFor(yard, sideId) : yard;
        }

        // The default join of an entry: its nation's yard (ships, landing forces), or the airfield by it (aircraft). (Rework A: the
        // player may pick any safe port or field instead, ChoiceYards; this stays the default selection.)
        public BaseDefinition YardFor(CatalogueEntry entry) => YardFor(entry.side, entry.nation, entry.aircraft);

        // Where an order joins as things stand now (the Shipyard panel's "· for ..." and the yard StartQueued waits for): the player's
        // ships and aircraft where they would be delivered now (DeliversAt: the port picked, else the nearest safe one, rework A); the
        // AI's, and landing forces, at their nation's yard or the field by it (the AI's actual port is worked out on delivery,
        // DeliveryYard).
        public BaseDefinition YardFor(BuildOrder order) =>
            _state.IsPlayerSide(order.SideId) && !order.Ground ? DeliversAt(order, out _, out _) : YardFor(order.SideId, order.Nation, order.Aircraft);

        // --- Delivery ports (rework A) -----------------------------------------------------------------------
        // (Rework A: player ships are delivered at ANY naval base or port held by the player's side (any allied nation's: e.g. a Knox
        // to Yokosuka), picked when ordering; the nation's yard stays the default selection; not front-line; aircraft likewise at ANY
        // own airfield. It replaces 0.24.3's campaign.json "yardChoices" and 0.25's "aircraftYards" lists, kept in the data but no
        // longer read for delivery.)

        // On the front line, for a side: within YardThreatNm (300 nm) of a base an enemy side holds (any kind, airfields too; one
        // held by no side is no enemy's), or of a known enemy ship or submarine group (Threatened: the side's view, aircraft and
        // identified convoys aside, as 0.20's threatened yard). (Rework A.)
        public bool FrontLine(string sideId, BaseDefinition b) =>
            NearEnemyBase(sideId, _state.Position(b), YardThreatNm) || Threatened?.Invoke(sideId, _state.Position(b)) == true;

        private bool NearEnemyBase(string sideId, Geo.GeoPoint at, double nm) =>
            _state.Definition.bases.Any(e => _state.OwnerOf(e.id) is string owner && owner != sideId && Geo.GeoPoint.DistanceNm(_state.Position(e), at) <= nm);

        // The side's ports (naval bases and ports: kind not AirBase) or airfields (AirBase: colocated fields included, each a base of
        // its own) it holds, whoever's nation they were. ((Rework F3b-2: no front-line rule for deliveries any more) Front
        // line or not: FrontLine is no longer asked for a delivery.)
        public List<BaseDefinition> SafePorts(string sideId, bool airfields) =>
            _state.Definition.bases.Where(b => (b.kind == BaseKind.AirBase) == airfields && _state.OwnerOf(b.id) == sideId).ToList();

        // What the player picks among when ordering (the Shipyard panel's "Join at"): a ship's or aircraft's safe ports or airfields
        // (SafePorts), the default first (YardFor(entry), if safe), then by distance from it, then by name; front-line ones are not
        // offered. None for a landing force (it is raised at its nation's yard), nor for the AI (it never picks: DeliveryYard).
        // ((Rework F3b-2: requisitions arrive at the fleet the player picks, replacing A3's port choice) Under the depot chain the
        // choices are the player's fleets instead (ChoiceFleets): each its fleet base for ships, its airfield for aircraft (SupplyChain.JoinOf),
        // the fleet of the default first, then campaign.json's order; ChoiceYards then lists their join points.)
        public List<(FleetDefinition Fleet, BaseDefinition At)> ChoiceFleets(CatalogueEntry entry)
        {
            var fleets = new List<(FleetDefinition, BaseDefinition)>();
            BaseDefinition home = YardFor(entry);
            if (entry.ground || !_state.IsPlayerSide(entry.side) || home == null || !SupplyChain.On(_state, entry.side))
                return fleets;
            FleetDefinition first = SupplyChain.FleetOf(_state, entry.side, home);
            foreach (FleetDefinition fleet in _state.Definition.FleetsOf(entry.side).OrderBy(f => f == first ? 0 : 1))
                if (SupplyChain.JoinOf(_state, entry.side, fleet, entry.aircraft) is BaseDefinition at)
                    fleets.Add((fleet, at));
            return fleets;
        }

        // ((1.0.3, d23-yardicon: where ships join) Where the side's new ships join now, the map's crane badges
        // (UI/Map/BaseLayer): under the depot chain each of its fleets' base (SupplyChain.JoinOf: the fleet's own pick, else campaign.json's
        // base while held, else its largest port), the ports the Shipyard panel's Join at offers (ChoiceFleets; Darwin for East Asia's
        // Australian Fleet); without the chain each of its nations' default (YardFor: its first yard held, else a depot). None with no yard or
        // depot left (it orders nothing then). Aircraft join at the airfield by each of these (JoinOf, aircraft; AirfieldFor), drawn with that
        // port's marker when beside it: no badge of their own. (Not campaign.json's "yardChoices" nor "aircraftYards": unread since rework A.)
        public HashSet<string> ShipJoins(string sideId)
        {
            var joins = new HashSet<string>(StringComparer.Ordinal);
            List<string> nations = _state.Definition.Side(sideId)?.nations ?? new List<string>();
            var homes = nations.Select(n => YardFor(sideId, n)).Where(b => b != null).ToList();
            if (homes.Count == 0)
                return joins;
            if (SupplyChain.On(_state, sideId))
            {
                foreach (FleetDefinition fleet in _state.Definition.FleetsOf(sideId))
                    if (SupplyChain.JoinOf(_state, sideId, fleet, false) is BaseDefinition at)
                        joins.Add(at.id);
                if (joins.Count > 0)
                    return joins;
            }
            foreach (BaseDefinition home in homes)
                joins.Add(home.id);
            return joins;
        }

        // (Rework F3b-2) The fleet an order picked by `yardId` (one of ChoiceYards) is for: the first fleet joining there; null without the chain.
        public FleetDefinition FleetOfChoice(CatalogueEntry entry, string yardId) =>
            ChoiceFleets(entry).FirstOrDefault(c => c.At.id == yardId).Fleet;

        public List<BaseDefinition> ChoiceYards(CatalogueEntry entry)
        {
            // (A side with no depot left orders nothing, as before: its default, YardFor, is null.)
            BaseDefinition home = YardFor(entry);
            if (entry.ground || !_state.IsPlayerSide(entry.side) || home == null)
                return new List<BaseDefinition>();
            // ((Rework F3b-2) The fleets' join points, under the chain.)
            List<(FleetDefinition Fleet, BaseDefinition At)> fleets = ChoiceFleets(entry);
            if (fleets.Count > 0)
                return fleets.Select(f => f.At).GroupBy(b => b.id).Select(g => g.First()).ToList();
            Geo.GeoPoint from = _state.Position(home);
            return SafePorts(entry.side, entry.aircraft)
                .OrderBy(b => b.id == home.id ? 0 : 1).ThenBy(b => Geo.GeoPoint.DistanceNm(from, _state.Position(b))).ThenBy(b => b.name, StringComparer.Ordinal).ToList();
        }

        // Where an entry ordered now for `yardId` would join: that port or field if it is one of its choices (ChoiceYards), else the
        // first of them (the default, or the nearest safe one to it), else (none safe, the AI, a landing force) YardFor(entry).
        public BaseDefinition JoinsAt(CatalogueEntry entry, string yardId)
        {
            List<BaseDefinition> choices = ChoiceYards(entry);
            return choices.FirstOrDefault(y => y.id == yardId) ?? choices.FirstOrDefault() ?? YardFor(entry);
        }

        // Where a player's ship or aircraft would be delivered now (rework A): `target` is what it was ordered for (its YardId;
        // an older save's aircraft order carries a yard, 0.25: the field by it; none, an older save's ship: its nation's yard or the
        // field by it); there while its side holds it and it is not on the front line; else (the ship goes to the NEAREST SAFE
        // port of the side) the safe port or field nearest it; with none, `fallback`: today's rule (TodaysYard; shown as the target
        // if still held, else its nation's).
        public BaseDefinition DeliversAt(BuildOrder order, out BaseDefinition target, out bool fallback)
        {
            BaseDefinition home = YardFor(order.SideId, order.Nation, order.Aircraft);
            target = order.YardId != null ? _state.Base(order.YardId) : null;
            fallback = false;
            // (No depot left to the side: it waits, as before, StartQueued, Update.)
            if (home == null)
                return null;
            // ((Rework F3b-2) An order for a fleet: its base or airfield as they stand now (a fleet base lost hands over, SupplyChain),
            // front line or not; a fleet with none left: the rule below, from its YardId.)
            if (order.FleetId != null && _state.Definition.Fleet(order.FleetId) is FleetDefinition fleet
                && SupplyChain.JoinOf(_state, order.SideId, fleet, order.Aircraft) is BaseDefinition fleetJoin)
            {
                target = fleetJoin;
                return fleetJoin;
            }
            // (An older save's aircraft order for a yard, 0.25: the field by it, as then; a yard of ours with no field left, the default.)
            if (target != null && order.Aircraft && target.kind != BaseKind.AirBase)
                target = AirfieldFor(target, order.SideId) ?? (_state.OwnerOf(target.id) == order.SideId ? null : target);
            if (target != null && !order.Aircraft && target.kind == BaseKind.AirBase)
                target = null;
            target ??= home;
            // ((Rework F3b-2) Held is enough: no front-line rule; lost, the nearest port or field held.)
            if (_state.OwnerOf(target.id) == order.SideId)
                return target;
            Geo.GeoPoint from = _state.Position(target);
            BaseDefinition nearest = SafePorts(order.SideId, order.Aircraft)
                .OrderBy(b => Geo.GeoPoint.DistanceNm(from, _state.Position(b))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
            if (nearest != null)
                return nearest;
            fallback = true;
            return _state.OwnerOf(target.id) == order.SideId ? target : home;
        }

        // A known enemy (not aircraft, not an identified convoy) within so many nm of a point, for a side (CampaignSim: its view): the
        // player's side's yards (Threatened) and AdmiraltyRequests. ((Rework P2) The AI's new ships' clearance, AiShipPort, went with its
        // orders: the game master places its units by its own test.)
        public Func<string, Geo.GeoPoint, double, bool> KnownEnemyWithin;

        // (0.24.3: requisitioning aircraft at a field with several squadrons of that type, the player chooses which gets them)
        // The squadrons the aircraft of an entry could join: those at the field they arrive at (0.25: for the yard picked, JoinsAt)
        // that hold the type, none under another nation's own flag (a safeguard, as DeliverAircraft: a squadron with a campaign.json
        // force "nation", Red Tide's Taiwanese F-5Es, or one DeliverAircraft formed for another nation at the field, is never offered).
        public List<Squadron> SquadronsFor(CatalogueEntry entry, string yardId = null)
        {
            BaseDefinition field = entry.aircraft ? JoinsAt(entry, yardId) : null;
            if (field == null)
                return new List<Squadron>();
            // ((Rework Q2.2, the squadron rule; 1.0.1 every side's) The one squadron their delivery joins (SquadronRule.TypeAt, as
            // DeliverAircraft), so there is never a choice to offer.)
            if (SquadronRule.Applies(_state, entry.side))
                return SquadronRule.TypeAt(_state, field.id, entry.side, entry.unit) is Squadron joins ? new List<Squadron> { joins } : new List<Squadron>();
            return _state.Squadrons.Where(s => s.BaseId == field.id && s.SideId == entry.side && s.AirliftOf == null && s.Airframes.Any(a => a.UnitIni == entry.unit)
                                              && (string.IsNullOrEmpty(s.Nation) || s.Nation == entry.nation)).ToList();
        }

        // --- Orders --------------------------------------------------------------------------------------

        // Order a ship (in `loadout`, null: its class's default) or a flight of `aircraft` aircraft (AircraftPerOrder when
        // 0); null when done, or why not.
        // `yardId`: the port a player's ship, or the airfield its aircraft, is ordered for (ChoiceYards, rework A; another is
        // ignored), `squadronId`: the squadron aircraft join (SquadronsFor, at that field; another is ignored); ((Rework F3b-2) `fleetId`: the
        // player's fleet it is for under the depot chain (ChoiceFleets; its join point the yard), carried by the order: BuildOrder.FleetId.)
        // ((Rework P2/P3) Only the player's side orders: the enemy's sides no longer buy (the game master's cast brings what they
        // get), so an AI side's entry here has no caller left; it is not refused, the path kept as it was.)
        // ((Custom weapons, CS-rules R5) `fit`: the ship's weapons in `loadout`'s pools (null: its standard ones), refused with Fits.Invalid's sentence; kept
        // by the order (as none when equal to the standard one) and delivered with her, full.)
        // ((1.0.3, B6) `wing`: a carrier of the player's (SellsWing) is ordered with the fixed-wing aircraft of her wing he
        // picked (none: she comes empty, her helicopters aboard), paid with her in one payment (WingCostOf), refused whole with WingRefusal's line
        // or without the points for both (nothing bought in part); the order keeps it (BuildOrder.Wing) and Cancel gives both back.
        public string Order(CatalogueEntry entry, string loadout = null, int aircraft = 0, string yardId = null, int squadronId = 0, string fleetId = null, ShipFit fit = null,
                            IReadOnlyDictionary<string, int> wing = null)
        {
            // ((Rework M1a; G6) In Career below the theatre post the player orders nothing: he asks (Admiralty.Ask).)
            if (_state.IsPlayerSide(entry.side) && Career.ShipyardRefused(_state) is string refused)
                return refused;
            if (!Unlocked(entry))
                return $"{NameOf(entry)} {GateText(UnlockedAt(entry))}.";
            // (Rework A4: the historical limit, the player's and the AI's: Sim/ClassLimits.)
            if (!entry.aircraft && !entry.ground && ClassLimits.Full(_state, _catalog, entry))
                return ClassLimits.FullText(_state.Definition, _catalog, entry) + ".";
            if (loadout != null && !LoadoutsOf(entry).Any(l => l.Name == loadout))
                loadout = null;
            if (loadout != null && !LoadoutUnlocked(entry, loadout))
                return $"The {loadout} loadout {GateText(LoadoutUnlockedAt(entry, loadout))}.";
            // ((The AI ordering a Tu-142M once looked it up as a ship class) Only a ship class has a
            // default loadout to drop; an aircraft's or a ground unit's entry is never looked up as one.)
            if (!entry.aircraft && !entry.ground && loadout == _catalog.Ship(entry.unit).DefaultLoadout)
                loadout = null;
            if (entry.aircraft || entry.ground)
                fit = null;
            else if (Fits.Invalid(_catalog.Ship(entry.unit), loadout, fit, _catalog) is string badFit)
                return badFit + ".";
            else
                fit = Fits.Normalise(_catalog.Ship(entry.unit), loadout, fit);
            // (Rework A: a port or field not among its choices, ChoiceYards, is ignored: the default. The player's order carries
            // where it joins, picked or the default, so a default yard turned front-line before delivery is rerouted as a picked one is,
            // DeliversAt; the AI's and a landing force's carry none, as before.)
            // ((Rework F3b-2) The fleet picked (`fleetId`, one of ChoiceFleets), its join point the yard; else the fleet of the yard picked.)
            List<(FleetDefinition Fleet, BaseDefinition At)> fleets = ChoiceFleets(entry);
            (FleetDefinition Fleet, BaseDefinition At) pickedFleet = fleets.FirstOrDefault(f => f.Fleet.id == fleetId);
            if (pickedFleet.Fleet != null)
                yardId = pickedFleet.At.id;
            BaseDefinition joins = JoinsAt(entry, yardId);
            if (joins == null)
                return entry.aircraft ? "No depot airfield left to deliver aircraft to." : "No depot left to requisition ships.";
            yardId = ChoiceYards(entry).Any(y => y.id == joins.id) ? joins.id : null;
            string orderFleet = pickedFleet.Fleet?.id ?? fleets.FirstOrDefault(f => f.At.id == joins.id).Fleet?.id;
            bool sellsWing = SellsWing(entry);
            if (sellsWing && WingRefusal(entry, wing) is string badWing)
                return badWing;
            int count = entry.aircraft ? (aircraft > 0 ? aircraft : AircraftPerOrder) : 1, cost = OrderCostOf(entry, loadout, count, fit) + (sellsWing ? WingCostOf(entry, wing) : 0);
            if (_state.PointsOf(entry.side) < cost)
                return $"Not enough points: {cost} needed, {_state.PointsOf(entry.side)} in hand.";
            Dictionary<string, int> ordered = null;
            if (sellsWing)
            {
                ordered = new Dictionary<string, int>();
                if (wing != null)
                    foreach (var (type, n) in wing)
                        if (n > 0)
                            ordered[type] = n;
            }
            _state.Points[entry.side] = _state.PointsOf(entry.side) - cost;
            _state.BuildOrders.Add(new BuildOrder
            {
                Id = _state.NextId(),
                SideId = entry.side,
                UnitIni = entry.unit,
                Aircraft = entry.aircraft,
                Ground = entry.ground,
                Loadout = entry.aircraft || entry.ground ? null : loadout,
                Fit = fit,
                Wing = ordered,
                Nation = entry.nation,
                YardId = yardId,
                FleetId = orderFleet,
                SquadronId = SquadronsFor(entry, yardId).Any(s => s.Id == squadronId) ? squadronId : 0,
                Count = count,
                Cost = cost,
                // ((Rework P2) The AI's half time, AiBuildShare, went with its orders.)
                Days = DaysOf(entry),
                Ordered = _state.Now,
                Started = entry.aircraft || entry.ground ? _state.Now : (DateTime?)null,
            });
            StartQueued();
            return null;
        }

        // ((Tutorial lessons 11 to 14: the player must always be able to order) The cheapest class the Shipyard's Ships tab offers
        // `sideId` that ORDER would take now (no aircraft, no ground force, no landing ship: the Amphibious tab's; unlocked, under its limit, a port to
        // join at) and the points ORDER asks for it with nothing picked (its best loadout, as the window chooses it, standard weapons: Order's own
        // price). Null and 0: none.
        public (CatalogueEntry Entry, int Cost) CheapestShip(string sideId)
        {
            CatalogueEntry best = null;
            int least = 0;
            foreach (CatalogueEntry entry in CatalogueOf(sideId))
            {
                int lift = 0;
                _state.Definition.ground?.lift?.TryGetValue(entry.unit, out lift);
                if (entry.aircraft || entry.ground || lift > 0 || !(_catalog.Ship(entry.unit) is ShipSpec spec)
                    || !Unlocked(entry) || ClassLimits.Full(_state, _catalog, entry) || JoinsAt(entry, null) == null)
                    continue;
                string loadout = BestLoadout(entry);
                if (loadout == spec.DefaultLoadout)
                    loadout = null;
                int cost = OrderCostOf(entry, loadout, 1);
                if (best == null || cost < least)
                    (best, least) = (entry, cost);
            }
            return (best, least);
        }

        // (Not a defence on order: those are the base screen's.)
        public IEnumerable<BuildOrder> OrdersOf(string sideId) => _state.BuildOrders.Where(o => o.SideId == sideId && !o.Defence).OrderBy(o => o.Ordered);

        public bool IsReady(BuildOrder order) => order.Due <= _state.Now;

        // An order is cancelled for its whole price while the yard hasn't started on it or within CancelHours of ordering
        // (0.22: a mis-click on a 400-point cruiser was permanent, so an order not yet started can be cancelled
        // with a refund; every order starts at once when it can, so a day's grace stands for "not yet started"). The player's
        // only: the AI never cancels.
        public const double CancelHours = 24;

        // ((Rework G6) Nor one his superior granted: Admiralty.Ask.)
        public bool Cancellable(BuildOrder order) =>
            _state.BuildOrders.Contains(order) && _state.IsPlayerSide(order.SideId) && !IsReady(order) && !order.Requested
            && (order.Started == null || (_state.Now - order.Ordered).TotalHours < CancelHours);

        // Cancels it and gives its points back; null when done, or why not.
        public string Cancel(BuildOrder order)
        {
            if (!Cancellable(order))
                return $"{Describe(order)} can no longer be cancelled: the yard is at work on it.";
            _state.BuildOrders.Remove(order);
            _state.Points[order.SideId] = _state.PointsOf(order.SideId) + order.Cost;
            _state.Tell(order.SideId, $"Order cancelled: {Describe(order)}, {order.Cost:N0} points back.", MessageKind.Production, MessageLevel.Routine);
            return null;
        }

        // Ships start building at once, as many as each side pays for (0.19.1: as long as it has points), at the
        // yard each is built at (YardFor: its nation's, else a depot of its side's); one with no yard left waits for one.
        private void StartQueued()
        {
            foreach (BuildOrder order in _state.BuildOrders.Where(o => !o.Aircraft && !o.Ground && !o.Defence && o.Started == null).ToList())
                if (YardFor(order) != null)
                    order.Started = _state.Now;
        }

        public void Update()
        {
            Promote();
            StartQueued();
            foreach (BuildOrder done in _state.BuildOrders.Where(IsReady).ToList())
            {
                // (A defence bought for a place: into its store, Invasions.DefenceArrived.)
                if (done.Defence)
                {
                    _state.BuildOrders.Remove(done);
                    DefenceArrived?.Invoke(done);
                    continue;
                }
                // Ready: it joins where DeliveryYard says (rework A: the player's pick or the nearest safe port).
                BaseDefinition yard = DeliveryYard(done);
                if (yard != null)
                    Deliver(done, yard.id);
            }
            // ((Rework P2: the AI no longer builds ships or aircraft) No daily orders nor free floor for the sides the player does
            // not command: the game master adds and removes their units. (Rework G6: in Career the player's side's AI buys
            // nothing either: the points are his, to ask with or, at the theatre, to buy with.))
        }

        // "Knox-class", "4 × F-15C", "Marine Battalion".
        public string Describe(BuildOrder order) =>
            order.Ground ? NameOf(order.UnitIni, ground: true)
            : order.Count > 1 ? $"{order.Count} × {_catalog.DisplayName(order.UnitIni)}"
            : _catalog.DisplayName(order.UnitIni) + (order.Loadout != null ? $" ({order.Loadout})" : "");

        // A catalogue unit's name: a ship or aircraft type's, or a landing force's.
        public string NameOf(string unit, bool ground) =>
            ground ? _state.Definition.GroundTemplate(unit)?.name ?? unit : _catalog.DisplayName(unit);

        public string NameOf(CatalogueEntry entry) => NameOf(entry.unit, entry.ground);

        // A ready order joins the fleet at one of its depots (or the depot's airfield); null when done, or why not.
        public string Deliver(BuildOrder order, string baseId)
        {
            if (!_state.BuildOrders.Contains(order) || !IsReady(order))
                return $"{Describe(order)} is not ready yet.";
            // (Rework A: delivery ports) A ship at any port its side holds, aircraft at any airfield it holds (which one is
            // DeliveryYard's choice: the player's pick or the nearest safe, the AI's front port, today's rule); a landing force at its
            // nation's yard only (YardFor), as before.
            BaseDefinition at = _state.Base(baseId);
            BaseDefinition yard = at == null || _state.OwnerOf(at.id) != order.SideId ? null
                : order.Ground ? (YardFor(order)?.id == baseId ? at : null)
                : (at.kind == BaseKind.AirBase) == order.Aircraft ? at : null;
            if (yard == null)
                return $"{Describe(order)} can't join at {_state.Base(baseId)?.name ?? baseId}.";
            _state.BuildOrders.Remove(order);
            order.BaseId = yard.id;
            if (order.Ground)
                DeliverGround(order, yard);
            else if (order.Aircraft)
                DeliverAircraft(order, yard);
            else
                DeliverShip(order, yard);
            return null;
        }

        // Announce each promotion once, with what it unlocks.
        private void Promote()
        {
            foreach (SideDefinition side in _state.Definition.sides.Where(s => _state.IsPlayerSide(s.id)))
            {
                // ((Rework M1b) In Career: renown's rank still recorded (RenownRank; (Rework P2) no AI buys with its tiers
                // any more), never announced: his promotions come as papers with posts on offer, Sim/Promotions.)
                bool career = Career.On(_state);
                int rank = career ? RenownRank(_state, side.id) : RankOf(side.id);
                _state.Ranks.TryGetValue(side.id, out int announced);
                if (rank <= announced)
                    continue;
                _state.Ranks[side.id] = rank;
                if (career)
                    continue;
                List<string> unlocked = CatalogueOf(side.id).Where(e => e.tier > announced && e.tier <= rank).Select(e => NameOf(e)).ToList();
                List<string> loadouts = CatalogueOf(side.id).Where(e => e.tier <= rank)
                    .SelectMany(e => LoadoutsOf(e).Where(l => LoadoutTier(e, l.Name) > Math.Max(announced, e.tier) && LoadoutTier(e, l.Name) <= rank)
                        .Select(l => $"{NameOf(e)} {l.Name}")).ToList();
                // (Economy news, 0.22: with the rank in the Economy panel; not a shipyard delivery, which now pauses with the fleet
                // news.)
                // (Theatre Commander's news speaks of renown, no rank name: Career's are never told here.)
                _state.Tell(side.id, $"{RanksOf(side.id)[rank].renown:N0} renown: a new Shipyard tier is open."
                                      + (unlocked.Count > 0 ? $" Can now be ordered: {string.Join(", ", unlocked)}." : "")
                                      + (loadouts.Count > 0 ? $" New loadouts: {string.Join(", ", loadouts)}." : ""), MessageKind.Economy);
            }
        }

        // (Set by CampaignSim: a defence on order arrives (Invasions.DefenceArrived).)
        public Action<BuildOrder> DefenceArrived;
        // ((Rework G6) Set by CampaignSim: where a request arrives, and what it does on arriving (Admiralty).)
        public Func<bool, BaseDefinition> RequestPort;
        public Action<TaskForce> RequestDelivered;
        // ((1.0.1, package 3) Set by CampaignSim: a flight sent home, its mission on a decommissioned group over (AirOperations.ReturnToBase).)
        public Action<Flight, string> FlightHome;

        // ((Rework G6) A ship lent for an order or operation (`loanedFor`: its id), new, at `port`, free; her group, or null.
        public TaskForce Lend(string unit, string nation, BaseDefinition port, int loanedFor)
        {
            var hull = new Hull { Id = _state.NextShipId(), UnitIni = unit, HomeId = port.id, LoanedFor = loanedFor };
            if (nation != null && _catalog.Ship(unit)?.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home && home != nation)
                hull.Nation = nation;
            string side = _state.PlayerSideId;
            NameHull(_state, _catalog, hull, side);
            ShipSpec spec = _catalog.Ship(unit);
            Logistics.Fill(hull, spec);
            var group = new TaskForce { Id = _state.NextId(), Name = hull.Name, SideId = side, Nation = _state.NationOf(side, nation ?? port.nation), PortId = port.id, Position = _state.Position(port), InPortSince = _state.Now };
            group.Ships.Add(hull);
            group.SpeedKnots = Logistics.SpeedOf(group, _catalog);
            _state.TaskForces.Add(group);
            return group;
        }

        // ((Rework P9, B4) An allied fleet's lost ship made good (AI/AlliedWar): Lend's hull without a loan (new, named,
        // full, based at `port`); in a new group of her own, or joined to `join` (one group per kind a delivery). No message, no stop, no points:
        // never DeliverShip. Her stores are not added to the port's targets: like for like, the lost ship's share was never taken off them (else
        // a port that loses and regains ships would ask its lanes for ever more). A landing ship comes empty (Invasions.SetEmpty's EmptyLift: her
        // battalions none until she has lain ReembarkHours in a port of her side, the rework H3 rule). Her group.
        internal static bool ReplaceEmpty = true;

        public TaskForce Replace(string unit, string nation, BaseDefinition port, string sideId, TaskForce join = null)
        {
            var hull = new Hull { Id = _state.NextShipId(), UnitIni = unit, HomeId = port.id };
            if (nation != null && _catalog.Ship(unit)?.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home && home != nation)
                hull.Nation = nation;
            NameHull(_state, _catalog, hull, sideId);
            ShipSpec spec = _catalog.Ship(unit);
            Logistics.Fill(hull, spec);
            TaskForce group = join;
            if (group == null)
            {
                group = new TaskForce { Id = _state.NextId(), Name = hull.Name, SideId = sideId, Nation = _state.NationOf(sideId, nation ?? port.nation), PortId = port.id, Position = _state.Position(port), InPortSince = _state.Now };
                _state.TaskForces.Add(group);
            }
            group.Ships.Add(hull);
            group.SpeedKnots = Logistics.SpeedOf(group, _catalog);
            if (ReplaceEmpty && _state.Definition.ground?.lift != null && _state.Definition.ground.lift.TryGetValue(unit, out int lift) && lift > 0)
                _state.Fronts.EmptyShips.Add(new EmptyLift { ShipId = hull.Id, Since = _state.Now });
            return group;
        }

        // ((Rework P9, C1) An allied fleet's lost aircraft made good at `field` (AI/AlliedWar): DeliverAircraft's squadron, quiet (no message, no
        // stop, no points). They come with their stores into the field's stock, but its targets stay as they were, as Replace's: like for like,
        // the lost aircraft's share was never taken off them. The caller keeps within the field's room. The airframes made.
        internal static bool ReplaceAircraftKeepsTargets = true;

        public List<Airframe> ReplaceAircraft(string unit, string nation, int count, BaseDefinition field, string sideId)
        {
            if (count <= 0)
                return new List<Airframe>();
            var order = new BuildOrder { SideId = sideId, UnitIni = unit, Nation = nation, Count = count, Aircraft = true, BaseId = field.id };
            Squadron squadron = AddAircraft(order, field, target: !ReplaceAircraftKeepsTargets);
            return squadron.Airframes.Skip(squadron.Airframes.Count - count).ToList();
        }

        private void DeliverShip(BuildOrder order, BaseDefinition yard)
        {
            // ((Custom weapons, CS-rules R5) With the fit ordered, full: the yard supplies the rounds (Logistics.Fill), no port stock drawn; the base's
            // targets follow her own full load (AddShipStores, by the hull).)
            var hull = new Hull { Id = _state.NextShipId(), UnitIni = order.UnitIni, Loadout = order.Loadout, Fit = order.Fit?.Copy(), HomeId = yard.id };
            // (Atlantic 1972) Ordered for a nation other than its class Default's (the DDR's Osas): flying that flag (Hull.Nation).
            if (order.Nation != null && _catalog.Ship(order.UnitIni)?.Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home
                && home != order.Nation)
                hull.Nation = order.Nation;
            NameHull(_state, _catalog, hull, order.SideId);
            ShipSpec spec = _catalog.Ship(order.UnitIni);
            Logistics.Fill(hull, spec);
            // ((Decks and fields) A carrier of the player's joins with all her helicopters and 30 % of her fixed-wing aircraft: CarrierWings.JoinShort.)
            // ((1.0.3, B6: LHAs are sold whole) Not an assault ship that lifts battalions: hers
            // whole, as her price is.)
            bool shortWing = _state.IsPlayerSide(order.SideId) && CarrierWings.Tracked(spec, hull) && !Lifts(order.UnitIni);
            // ((1.0.3, B6: the air wing is set at purchase, not at delivery) Ordered with her wing (BuildOrder.Wing): exactly that
            // aboard, her helicopters whole (CarrierWings.JoinWith); an order of an older save (no Wing): 30 % as it was paid for (JoinShort).
            bool withWing = shortWing && order.Wing != null;
            string wingLine = null;
            if (withWing)
            {
                List<(string Type, int Count)> left = CarrierWings.JoinWith(_catalog, spec, hull, order.Wing);
                int back = left.Sum(l => l.Count * WingPriceOf(order.SideId, l.Type, out _));
                if (back > 0)
                    _state.Points[order.SideId] = _state.PointsOf(order.SideId) + back;
                wingLine = (back > 0 ? $" Her wing has no room for {string.Join(", ", left.Select(l => $"{l.Count} {AircraftName(l.Type)}"))}: {back:N0} points back." : "");
            }
            else if (shortWing)
                CarrierWings.JoinShort(_catalog, spec, hull);
            var taskForce = new TaskForce
            {
                Id = _state.NextId(),
                Name = hull.Name,
                SideId = order.SideId,
                Nation = _state.NationOf(order.SideId, order.Nation ?? yard.nation),
                PortId = yard.id,
                Position = _state.Position(yard),
                InPortSince = _state.Now,
            };
            taskForce.Ships.Add(hull);
            taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
            _state.TaskForces.Add(taskForce);
            Logistics.AddShipStores(Logistics.TargetFor(_state, yard.id), _catalog,
                spec, yard.kind == BaseKind.NavalBase, hull.Loadout, hull);
            // ((Rework G6) Asked for: under his post, his to order.)
            if (order.Requested)
                RequestDelivered?.Invoke(taskForce);
            // A landing ship joins with its troops aboard.
            var (template, troops) = TroopsOf(order.SideId, order.Nation, order.UnitIni);
            for (int i = 0; i < troops; i++)
            {
                GroundUnit unit = Invasions.Raise(_state, template, order.SideId, yard.id);
                unit.ShipId = hull.Id;
                unit.BaseId = null;
                _state.GroundUnits.Add(unit);
            }
            // (Her troops named whatever her wing: never dropped from the line.)
            string aboardTroops = troops > 0 ? $"{troops} {template.name}{(troops == 1 ? "" : "s")} aboard" : null;
            _state.Tell(order.SideId, withWing ? $"{hull.Name} commissioned at {yard.name} {WingDelivered(spec, hull, aboardTroops)}{wingLine}"
                                      : $"{hull.Name} commissioned at {yard.name}" + (aboardTroops != null ? $", with {aboardTroops}." : ".")
                                      + (shortWing ? $" Her helicopters join whole, her fixed-wing aircraft at {CarrierWings.NewShare:P0}: fly the rest aboard from a field." : ""), MessageKind.Production, MessageLevel.Notice, _state.Position(yard), taskForce.Id).Stops(FastForwardStop.DeliveryArrived);
        }

        // ((1.0.3, B6, the message) "with the wing ordered: 21 F-4J Phantom II, 10 A-7E Corsair II, 4 E-2C Hawkeye and her 10 SH-3H
        // Sea King (45 of 83). Fly the rest aboard from a field." (the last sentence only while slots are open). (None
        // ordered: "empty: her 10 SH-3H Sea King (10 of 83)", or "empty (0 of 24)" with no helicopters either; troops after the wing, ", with 2
        // Marine Battalions aboard".)
        private string WingDelivered(ShipSpec spec, Hull hull, string troops)
        {
            var parts = new List<string>();
            int aboard = 0, whole = 0, bought = 0;
            foreach (var (type, count) in CarrierWings.Aboard(spec, hull))
            {
                int full = CarrierWings.Full(spec, hull).Where(g => g.Aircraft == type).Sum(g => g.Count);
                whole += full;
                aboard += count;
                if (count > 0 && AircraftOf(type)?.Helicopter != true)
                {
                    parts.Add($"{count} {AircraftName(type)}");
                    bought += count;
                }
            }
            foreach (var (type, count) in CarrierWings.Aboard(spec, hull))
                if (count > 0 && AircraftOf(type)?.Helicopter == true)
                    parts.Add($"her {count} {AircraftName(type)}");
            string List(List<string> items) => items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + " and " + items[items.Count - 1];
            string wing = bought > 0 ? $"with the wing ordered: {List(parts)}" : parts.Count > 0 ? $"empty: {List(parts)}" : "empty";
            return $"{wing} ({aboard} of {whole})" + (troops != null ? $", with {troops}" : "") + "." + (aboard < whole ? " Fly the rest aboard from a field." : "");
        }

        private void DeliverAircraft(BuildOrder order, BaseDefinition field)
        {
            FieldLimits.Arriving(_state, _catalog, order.SideId, field, order.Count);
            Squadron squadron = AddAircraft(order, field);
            _state.Tell(order.SideId, $"{order.Count} {_catalog.DisplayName(order.UnitIni)} delivered to {squadron.Name} at {field.name}.", MessageKind.Production, MessageLevel.Notice, _state.Position(field)).Stops(FastForwardStop.DeliveryArrived);
        }

        // ((Rework P9, C1) DeliverAircraft's making, apart from its message: the order's aircraft in their squadron at the field, with their stores
        // (`target` false: the stock only, ReplaceAircraft's).)
        private Squadron AddAircraft(BuildOrder order, BaseDefinition field, bool target = true)
        {
            // ((Rework Q2.2, the squadron rule; 1.0.1 every side's) They join their type's squadron at the field, whatever its flag, each
            // aircraft keeping its own (Airframe.Nation); with none of the type there, an empty squadron of the order's nation, else a new
            // one, as before. The Shipyard's squadron choice is offered only where a field has two of a type, which the rule leaves none.)
            bool pooled = SquadronRule.Applies(_state, order.SideId);
            Squadron squadron = pooled ? SquadronRule.TypeAt(_state, field.id, order.SideId, order.UnitIni) : null;
            // (The squadron the player picked, if it is still at the field: 0.24.3; the AI's sides.)
            squadron ??= !pooled && (order.SquadronId != 0 ? _state.Squadron(order.SquadronId) : null) is Squadron picked && picked.BaseId == field.id && picked.SideId == order.SideId ? picked : null;
            // ((0.25) Not into a squadron under another nation's flag: Red Tide's allies' are never reinforced.)
            bool Ours(Squadron s) => s.BaseId == field.id && s.SideId == order.SideId && (string.IsNullOrEmpty(s.Nation) || s.Nation == order.Nation);
            // ((0.25, carrier air item 4) An empty squadron only of the order's nation: its own flag, else its field's.
            // Aircraft now choose their yard, so Chinese aircraft picked for Cam Ranh would have filled the emptied Soviet "Cam Ranh Air
            // Group"; they form a squadron of their own instead.)
            bool SameNation(Squadron s) => string.IsNullOrEmpty(order.Nation) || (string.IsNullOrEmpty(s.Nation) ? field.nation : s.Nation) == order.Nation;
            // ((1.0.3, A6) Never into a Career player's detachment kept apart at a field outside his post: SquadronRule.Pooled(state, s).)
            squadron ??= _state.Squadrons.FirstOrDefault(s => !pooled && Ours(s) && s.Airframes.Any(a => a.UnitIni == order.UnitIni))
                                ??_state.Squadrons.FirstOrDefault(s => Ours(s) && s.Airframes.Count == 0 && SameNation(s) && (!pooled || SquadronRule.Pooled(_state, s)));
            if (squadron == null)
            {
                // (Under its own nation's flag at another nation's field, so it keeps it and is reused only by its nation's: 0.25.)
                squadron = new Squadron { Id = _state.NextId(), Name = $"{_catalog.DisplayName(order.UnitIni)} Squadron, {field.name}", SideId = order.SideId, BaseId = field.id,
                                          Nation = !string.IsNullOrEmpty(order.Nation) && order.Nation != field.nation ? order.Nation : null };
                _state.Squadrons.Add(squadron);
            }
            // (0.22 R5: a tanker delivered loaded, Sim/Tankers, as it comes with its stores.)
            // ((Rework Q2.2) Each under the flag it is ordered for, kept where its squadron flies another.)
            string flag = !string.IsNullOrEmpty(order.Nation) ? _state.NationOf(order.SideId, order.Nation) : Flags.OfAircraft(_state, order.SideId, order.UnitIni, field.nation);
            for (int i = 0; i < order.Count; i++)
            {
                var airframe = new Airframe { Id = _state.NextId(), UnitIni = order.UnitIni, Status = AirframeStatus.Ready,
                    TankerFuelT = Tankers.Capacity(_state.Definition, order.UnitIni)?.fuelT ?? 0 };
                squadron.Airframes.Add(airframe);
                if (pooled)
                    SquadronRule.KeepFlag(_state, squadron, airframe, flag);
            }
            // They come with their stores, as a ship comes full: the field's target and its stock grow alike.
            AircraftSpec aircraft = _catalog.Aircraft(order.UnitIni);
            if (target)
                Logistics.AddAircraftStores(Logistics.TargetFor(_state, field.id), _catalog, aircraft, order.Count);
            Logistics.AddAircraftStores(_state.StockOf(field.id), _catalog, aircraft, order.Count);
            return squadron;
        }

        private void DeliverGround(BuildOrder order, BaseDefinition yard)
        {
            GroundUnitTemplate template = _state.Definition.GroundTemplate(order.UnitIni);
            if (template == null)
                return;
            GroundUnit unit = Invasions.Raise(_state, template, order.SideId, yard.id);
            _state.GroundUnits.Add(unit);
            _state.Tell(order.SideId, $"{unit.Name} raised at {yard.name}.", MessageKind.Production, MessageLevel.Notice, _state.Position(yard)).Stops(FastForwardStop.DeliveryArrived);
        }

        // A free hull of the class (a named ship of the game's variants the side doesn't have afloat, nor one of that name:
        // a ship renamed in campaign.json sails on no variant of its own), else the class name and a number.
        // (Rework A4, the mod's own name lists; Sim/HullNames) With a list for the class and the hull's flag (hull_names.json), its
        // next name instead: the game's variant of that name if it has one free (any year's), else the class's Default under it
        // (Renamed); none afloat on the side nor given before there (sunk: CampaignState.HullNamesGiven), the game's hulls likewise;
        // then the class's name and a number. `preview` (the shipyard panel's air group of the next one): not remembered as given.
        // ((Rework P2: names may return; a new ship may carry the name of one the player sank, so the fleet is unlimited in names too)
        // For a side the player does not command (the game master's arrivals, AI/Cast) a name is free unless a hull of the side afloat bears it:
        // the names given before are not looked at, so no class runs out. The player's side as before.)
        // ((C5: a "Bditelny" identified while the battle report that sank her is still open) For such a side the names never given
        // come first (HullNames.WasGiven), a returned name only when the class has none left.)
        // ((Rework P7, package F: a name of a ship the player SANK never returns; new hulls take plausible extra names, then numbered
        // names; a name of a ship only taken off the map may return) For such a side, in order: (a) a real name of the class never given; (b) a
        // real name given before whose bearer was only taken off the map (HullNames.MayReturn); (c) an extra name of her navy and kind
        // (hull_names.json "extras") never given on the side; (d) an extra whose bearer was only taken off the map; then a number never given. A
        // name he sank (HullNamesSunk), or given and gone otherwise (an older save's), never returns; extras are checked against every hull of the
        // side afloat, as they are shared by the classes of a kind. A returned name leaves HullNamesRemoved (not on a preview). The player's side
        // as before.)
        public static void NameHull(CampaignState state, IUnitCatalog catalog, Hull hull, string sideId, bool preview = false)
        {
            var afloat = state.TaskForces.Where(t => t.SideId == sideId).SelectMany(t => t.Ships).Where(s => s.UnitIni == hull.UnitIni).ToList();
            bool returning = !state.IsPlayerSide(sideId);
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            List<string> extras = returning ? HullNames.ExtrasFor(state, catalog, sideId, hull) : null;
            if (!Named(fresh: true) && !(returning && Named(fresh: false)) && !Extra(fresh: true) && !Extra(fresh: false))
                Numbered();
            if (!preview)
            {
                HullNames.Given(state, sideId, hull);
                if (returning && hull.Name != null)
                    state.HullNamesRemoved.Remove(HullNames.SunkKey(sideId, hull.Name));
            }

            // (c, d) An extra name of her navy and kind free: none afloat on the side bears it (any class) and, `fresh`, never given on the side,
            // else one whose bearer was only taken off the map.
            bool Extra(bool fresh)
            {
                if (extras == null)
                    return false;
                var side = state.TaskForces.Where(t => t.SideId == sideId).SelectMany(t => t.Ships).ToList();
                foreach (string name in extras.Select(n => n.Trim()))
                    if (side.All(s => !HullNames.Same(s.Name, name)) && (fresh ? !HullNames.WasGivenOnSide(state, sideId, name) : HullNames.MayReturn(state, sideId, name)))
                    {
                        hull.Variant = null;
                        hull.Name = name;
                        hull.Renamed = true;
                        return true;
                    }
                return false;
            }

            // A name of its list (or of the game's hulls) free: none afloat on the side bears it and, `fresh`, never given there before, else
            // ((P7, F) for a side he doesn't command) one given before whose bearer was only taken off the map, never one he sank.
            bool Named(bool fresh)
            {
                bool Free(string name) => FreeName(state, sideId, hull.UnitIni, afloat, returning, fresh, name);
                if (HullNames.ListFor(state, catalog, sideId, hull) is List<string> ours)
                {
                    foreach (string name in ours.Where(Free))
                    {
                        string variant = HullNames.VariantOf(spec, name);
                        bool own = variant != null && afloat.All(s => s.Variant != variant);
                        hull.Variant = own ? variant : null;
                        hull.Name = name.Trim();
                        hull.Renamed = !own;
                        return true;
                    }
                }
                else
                {
                    // ((1.0.5 fix, a game not in English) A save made in a Russian or Chinese game before the fix remembers the names it gave
                    // and the names sunk as the game wrote them there; the hull's name is the English one now: not free either while its old
                    // name is one given or sunk (ShipSpec.LocalHullNames; none in an English game).)
                    bool OldFree((string Variant, string Name, string Short) h) => !fresh || !spec.LocalHullNames.TryGetValue(h.Variant, out string local) || Free(local);
                    var free = spec.Hulls.FirstOrDefault(h => afloat.All(s => s.Variant != h.Variant) && Free(h.Name) && OldFree(h));
                    if (free.Variant != null)
                    {
                        hull.Variant = free.Variant;
                        hull.Name = free.Name;
                        return true;
                    }
                }
                return false;
            }

            // ((Never-cheated: "Kresta-class 2" could come back while the battle report that sank the earlier one was still on the player's
            // screen) A number never given first for every side, the game master's too, as its list names (C5); numbers never run out, so no
            // returned one is needed.)
            void Numbered()
            {
                string type = catalog.DisplayName(hull.UnitIni);
                int n = 1;
                while (afloat.Any(s => s.Name == (n == 1 ? type : $"{type} {n}")) || HullNames.WasGiven(state, sideId, hull.UnitIni, n == 1 ? type : $"{type} {n}"))
                    n++;
                hull.Name = n == 1 ? type : $"{type} {n}";
            }
        }

        // A name of the class free for a new hull of the side: none of the side's ships of the class afloat bears it and, `fresh`, never given there
        // before (and for a side he doesn't command, never one he sank), else one whose bearer was only taken off the map (NameHull).
        private static bool FreeName(CampaignState state, string sideId, string unit, List<Hull> afloat, bool returning, bool fresh, string name) =>
            afloat.All(s => !HullNames.Same(s.Name, name))
            && (fresh ? !HullNames.WasGiven(state, sideId, unit, name) && !(returning && HullNames.WasSunk(state, sideId, name))
                      : HullNames.MayReturn(state, sideId, name));

        // ((The pick is honoured) A Career start's hull picked in the builder (CareerStarts.PickedShip.Hull): she
        // takes `wanted` when it is a name the class can be given (its campaign list's, else one of the game's hulls in service: CareerStarts.HullChoices)
        // and free as NameHull takes a name never given (none afloat on the side bears it, never given there, the game's hull not afloat): her name and,
        // as NameHull gives a list's name, the variant of that name (hull number, emblem, air group, own loadout) unless one afloat sails it; remembered as
        // given. False, the hull untouched, otherwise: the start then names her with NameHull.
        public static bool NameHullAs(CampaignState state, IUnitCatalog catalog, Hull hull, string sideId, string wanted)
        {
            string name = wanted?.Trim();
            if (string.IsNullOrEmpty(name))
                return false;
            var afloat = state.TaskForces.Where(t => t.SideId == sideId).SelectMany(t => t.Ships).Where(s => s.UnitIni == hull.UnitIni).ToList();
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            if (spec == null || !FreeName(state, sideId, hull.UnitIni, afloat, !state.IsPlayerSide(sideId), fresh: true, name))
                return false;
            bool Equal(string a) => string.Equals(a?.Trim(), name, StringComparison.OrdinalIgnoreCase);
            if (HullNames.ListFor(state, catalog, sideId, hull) is List<string> ours)
            {
                string listed = ours.FirstOrDefault(Equal);
                if (listed == null)
                    return false;
                string variant = HullNames.VariantOf(spec, listed);
                bool own = variant != null && afloat.All(s => s.Variant != variant);
                hull.Variant = own ? variant : null;
                hull.Name = listed.Trim();
                hull.Renamed = !own;
            }
            else
            {
                var game = spec.Hulls.FirstOrDefault(h => h.Variant != null && Equal(h.Name));
                if (game.Variant == null || afloat.Any(s => s.Variant == game.Variant))
                    return false;
                hull.Variant = game.Variant;
                hull.Name = game.Name;
            }
            HullNames.Given(state, sideId, hull);
            return true;
        }

        // A hull of the campaign's opening forces named after a variant with a loadout of its own (ShipSpec.VariantLoadouts)
        // sails it, if it has none given and the loadout is in service by `year` (StateFactory; a ship ordered keeps the
        // loadout chosen, Default included) (0.20: date-based
        // loadouts; the game's own choice for that ship, which since 0.8.3 it makes only when the mission names none).
        // ((Custom weapons, prices as the game's, P1) `paid`: a hull bought at her class's default fit's price (a Career
        // start's pick) sails her own variant loadout only when the game prices it the same (ShipSpec.CostOver equal), else the default fit she paid for.
        // Hulls given (the opening forces, the game master's arrivals, a test battle) as before. A ship from the Shipyard or a request never comes here:
        // she keeps the loadout ordered, the default one when none, always named in the mission.)
        // ((Custom weapons, Career fit choice: named hulls keep the earlier rule) `paidIn`: the fit a Career pick was bought in
        // (null: her fit of the year), the price her own must match.)
        public static void HullLoadout(IUnitCatalog catalog, Hull hull, int year, bool paid = false, string paidIn = null)
        {
            ShipSpec spec = catalog.Ship(hull.UnitIni);
            if (hull.Loadout == null && hull.Variant != null && spec.VariantLoadouts.TryGetValue(hull.Variant, out string own)
                && spec.Loadouts.FirstOrDefault(l => l.Name == own) is ShipLoadout loadout && loadout.Year <= year
                && (!paid || spec.CostOver(own) == spec.CostOver(paidIn)))
                hull.Loadout = own;
        }

        // ((Rework P2: the AI no longer builds ships or aircraft) The AI's daily orders (OrderForAi), its room under its cap on the
        // player's fleet (AiRoom: ShipsOf, AircraftOf, Warships, Escorts) and its free floor of escorts (Floor) are gone.)
    }
}
