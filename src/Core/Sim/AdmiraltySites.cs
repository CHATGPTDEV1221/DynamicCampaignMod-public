using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G7) Where a land site would stand, and what it would act on: found when one is offered (Admiralty.SitesFor), then copied onto its order and forgotten.)
    internal sealed class LandSitePlace
    {
        public LandTargetKind Kind;
        public string Name, Type, By, Effect, Did, Holder, BaseId, FrontId, CorpsId, DepotId;
        // ((Rework G10) A rail junction's node.)
        public string RailId;
        public GeoPoint At;
    }

    // ((Rework G7, stage B) The staff's side of the land sites (Sim/LandSites):
    // - placed always on land the enemy holds, at a key city or beside a base (a small offset inland: Beside, inside the reach of the place's own SAMs). So that a site is never
    //   easier than any base (no free wins): a site no SAM's reach covers, as nearly every key city would be, is defended by the SAMs of its holder's nearest place
    //   that has any (BaseStrikes.SamSitesOver), so no site stands undefended while its holder has a SAM;
    // - offered for one of three things (SiteTie): a war plan objective within LandingStrikeNm, a landing of his within it, or a land front being fought (the site serves a land front
    //   being fought and aircraft or missiles reach it; being fought: both sides' divisions in its theatre, FoughtFronts, not merely two cells touching), and only when his command
    //   can deliver it (Fits); at most one open; the orders' usual room;
    // - never one that would do nothing (no batteries, no fuel, no depot, no submarines, a radar with a neighbour, an effect of that kind running there), which is only a hint: no
    //   sentence ever states a base's contents under the fog;
    // - the kind and the place chosen from the campaign's seeded state as the other offers are, the least used kind first (one kind doesn't repeat).
    // The planner keeps listing real bases only (PlanTargets); AI strikes on these sites wait for package P.
    internal sealed partial class Admiralty
    {
        // Set by CampaignSim: the land war's corps (null in a test's Admiralty made alone: no headquarters).
        public FrontCorps Corps;

        // (A watch is ten minutes, and weighing what reaches a site isn't free: the search runs at most this often; (performance: the map
        // must never chug) after one that found nothing, the normal case for a post whose own command reaches nothing, only every SiteNothingHours.)
        public const double SiteLookHours = 1, SiteNothingHours = 6;

        private LandFronts LandWar => Strikes?.Fronts?.On == true ? Strikes.Fronts : null;

        private string HolderAt(GeoPoint at)
        {
            LandFronts war = LandWar;
            return war?.OwnerOf(war.Map.CellAt(at.Lat, at.Lon));
        }

        // The fronts being fought now (LandBattle.FoughtFronts); none with no land war.
        internal HashSet<string> SharedFought;
        internal HashSet<string> FoughtFronts() => SharedFought ?? LandWar?.Battle.FoughtFronts() ?? new HashSet<string>(StringComparer.Ordinal);

        // --- What a search reads ----------------------------------------------------------------------------------------------------

        // A key city on land the enemy holds, with its holder, its cell and its front.
        private sealed class SiteCity
        {
            public KeyCityDefinition City;
            public string Holder, Front;
            public LandCell Cell;
            public GeoPoint At;
        }

        // A base of the enemy's, with its holder, its place's key and its front (ShortestSam: the shortest reach of the place's own SAM sites, 0 for none, -1 not looked at yet).
        private sealed class SiteBase
        {
            public BaseDefinition Base;
            public string Holder, Key, Front;
            public LandCell Cell;
            public GeoPoint At;
            public bool Depot;
            public double ShortestSam = -1;
        }

        // ((Performance) What a search for sites reads, worked out once however many kinds it asks about: before, each kind and each corps
        // walked the cities (a nearest-cell scan each) and the bases again, and that is what cost 38 ms on Hold the Gap.)
        private sealed class SiteSearch
        {
            public string SideId;
            public HashSet<string> Fought;
            public readonly List<SiteCity> Cities = new List<SiteCity>();
            public readonly List<SiteBase> Bases = new List<SiteBase>();
            public readonly List<SiteBase> Depots = new List<SiteBase>();
            // The sides with a submarine group at sea.
            public readonly HashSet<string> Boats = new HashSet<string>(StringComparer.Ordinal);
        }

        private SiteSearch NewSearch(string sideId)
        {
            LandFronts war = LandWar;
            var search = new SiteSearch { SideId = sideId, Fought = FoughtFronts() };
            foreach (KeyCityDefinition city in _state.Definition.AllKeyCities())
            {
                LandCell cell = war.Map.NearestCell(city.lat, city.lon, 10);
                if (war.OwnerOf(cell) is string owner && owner != sideId)
                    search.Cities.Add(new SiteCity { City = city, Holder = owner, Cell = cell, At = new GeoPoint(city.lat, city.lon), Front = war.FrontOf(cell) });
            }
            // (A place's port before the field beside it: FindSites takes the first of a place.)
            foreach (BaseDefinition b in _state.Definition.bases.Where(x => _state.OwnerOf(x.id) is string owner && owner != sideId).OrderBy(x => _state.Definition.ColocatedPort(x) != null ? 1 : 0).ThenBy(x => x.id, StringComparer.Ordinal))
            {
                GeoPoint at = _state.Position(b);
                LandCell cell = war.Map.NearestCell(at.Lat, at.Lon, 15);
                var place = new SiteBase { Base = b, Holder = _state.OwnerOf(b.id), Key = LandSites.PlaceKey(_state, b), At = at, Depot = _state.IsDepot(b), Cell = cell, Front = war.FrontOf(cell) };
                search.Bases.Add(place);
                if (place.Depot)
                    search.Depots.Add(place);
            }
            foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId != sideId && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && !search.Boats.Contains(t.SideId)))
                if (t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni)))
                    search.Boats.Add(t.SideId);
            return search;
        }

        // --- Where it stands ---------------------------------------------------------------------------------------------------------

        // The shortest reach of the place's own SAM sites, 0 with none: looked at once a search, and only for a place a site could stand at.
        private double ShortestSam(SiteBase place)
        {
            if (place.ShortestSam < 0)
                place.ShortestSam = Landings == null ? 0 : Landings.DefendersOf(place.Base).Where(Invasions.SamSite).Select(u => Invasions.LandReachNm(u).AawNm).DefaultIfEmpty(0).Min();
            return place.ShortestSam;
        }

        // A point beside a base, on land its holder holds: a seeded bearing and distance, inland where the land allows, no further out than the shortest reach of the place's own SAM
        // sites; the base's own cell if nothing round it is land. Null: not on the enemy's land. ((Rework G10) `behind`: a front target's, and behind the line, BehindTheLine.)
        private GeoPoint? Beside(SiteBase place, int seed, bool behind = false)
        {
            double sam = ShortestSam(place), most = Math.Max(LandSites.BesideLeastNm, sam <= 0 ? LandSites.BesideMostNm : Math.Min(LandSites.BesideMostNm, sam * 0.8));
            var rng = new Random(seed);
            double nm = LandSites.BesideLeastNm + rng.NextDouble() * (most - LandSites.BesideLeastNm);
            int first = rng.Next(8);
            bool Stands(GeoPoint at) => HolderAt(at) == place.Holder && (!behind || BehindTheLine(LandWar.Map.CellAt(at.Lat, at.Lon)));
            // (Inland first: twice as far along the same bearing on the enemy's land too.)
            foreach (bool inland in new[] { true, false })
                for (int i = 0; i < 8; i++)
                {
                    double bearing = (first + i) % 8 * 45;
                    if (Stands(GeoPoint.Offset(place.At, bearing, nm)) && (!inland || HolderAt(GeoPoint.Offset(place.At, bearing, 2 * nm)) == place.Holder))
                        return GeoPoint.Offset(place.At, bearing, nm);
                }
            return Stands(place.At) ? place.At : (GeoPoint?)null;
        }

        // A key city's point, on its cell (cities stand on the shore too).
        private GeoPoint AtCity(SiteCity city) => HolderAt(city.At) == city.Holder ? city.At : city.Cell.Centre;

        private void AddSite(List<LandSitePlace> into, LandTargetKind kind, GeoPoint? at, string name, string by, string holder, string baseId = null, string frontId = null, string corpsId = null, string depotId = null,
                             string place = null, string front = null, string depot = null, string corps = null, string type = null, string railId = null)
        {
            // (One of a name: "Shanghai Engine Works" at the city and beside its port would be asked about as one.)
            if (at == null || into.Any(s => s.Name == name))
                return;
            var (typeWord, effect, did) = LandSites.Words(kind, place, front, depot, corps, type);
            into.Add(new LandSitePlace
            {
                Kind = kind, Name = name, Type = typeWord, By = by, Effect = effect, Did = did, Holder = holder, BaseId = baseId, FrontId = frontId, CorpsId = corpsId, DepotId = depotId, RailId = railId, At = at.Value,
            });
        }

        // The sites of `kind` that would do something, where they could stand now. `near`: a test on a place and its front, asked before the work of placing it (the offers: what is
        // tied to something); null: all of them.
        public List<LandSitePlace> SitesFor(string sideId, LandTargetKind kind, Func<GeoPoint, string, bool> near = null) =>
            LandWar == null ? new List<LandSitePlace>() : FindSites(NewSearch(sideId), kind, near ?? ((at, front) => true));

        private List<LandSitePlace> FindSites(SiteSearch search, LandTargetKind kind, Func<GeoPoint, string, bool> near)
        {
            var found = new List<LandSitePlace>();
            LandFronts war = LandWar;
            switch (kind)
            {
                case LandTargetKind.CorpsHeadquarters:
                    Headquarters(search, found, near);
                    return found;
                // ((Rework G10) AdmiraltyFrontTargets.)
                case LandTargetKind.RailJunction:
                    RailJunctions(search, found, near);
                    return found;
                case LandTargetKind.Reserves:
                    ReservesOn(search, found, near);
                    return found;
                case LandTargetKind.TrainingFacility:
                    // ("At a key city behind a front being fought": fought there, the city not on the line.)
                    foreach (SiteCity c in search.Cities.Where(c => c.Front != null && search.Fought.Contains(c.Front) && !war.Contact[c.Cell.Index]))
                        if (!LandSites.RunningThere(_state, kind, c.Holder, frontId: c.Front) && near(c.At, c.Front))
                            AddSite(found, kind, AtCity(c), $"{c.City.name} Training Centre", $"at {c.City.name}", c.Holder, frontId: c.Front, front: war.FrontName(c.Front));
                    return found;
                case LandTargetKind.Ministry:
                    string top = search.Cities.Any(c => c.City.Tier == KeyCityDefinition.Capital) ? KeyCityDefinition.Capital : KeyCityDefinition.Major;
                    foreach (SiteCity c in search.Cities.Where(c => c.City.Tier == top && near(c.At, c.Front)))
                    {
                        var (name, type) = LandSites.MinistryName(c.City.name);
                        AddSite(found, kind, AtCity(c), name, $"at {c.City.name}", c.Holder, frontId: c.Front, type: type);
                    }
                    return found;
                case LandTargetKind.Factory:
                    foreach (SiteCity c in search.Cities.Where(c => near(c.At, c.Front)))
                        AddSite(found, kind, AtCity(c), LandSites.FactoryName(c.City.name), $"at {c.City.name}", c.Holder, frontId: c.Front);
                    break;
                case LandTargetKind.OilRefinery:
                    foreach (SiteCity c in search.Cities)
                        if (NearestDepot(search, c.Holder, c.At) is SiteBase depot && !LandSites.RunningThere(_state, kind, c.Holder, depot.Base.id) && near(c.At, c.Front))
                            AddSite(found, kind, AtCity(c), $"{c.City.name} Oil Refinery", $"at {c.City.name}", c.Holder, frontId: c.Front, depotId: depot.Base.id, depot: depot.Base.name);
                    break;
            }
            // (A port and the field beside it are one place: one site of a kind there.)
            var places = new HashSet<string>(StringComparer.Ordinal);
            foreach (SiteBase place in search.Bases)
            {
                if (!WouldDoSomething(kind, place, search) || !near(place.At, place.Front) || !places.Add(place.Key))
                    continue;
                SiteAt(found, kind, place, search);
            }
            return found;
        }

        // ((Rework G8: split out of FindSites, no change in what it does) The site of `kind` beside this place, named and placed as the offers have it: FindSites', and the
        // target a SEAL insertion's staff names (AdmiraltySeal.SealTarget). With no land war (a SEAL insertion's only) it stands at the base itself.
        private void SiteAt(List<LandSitePlace> found, LandTargetKind kind, SiteBase place, SiteSearch search)
        {
            BaseDefinition b = place.Base;
            string stem = LandSites.Stem(b.name), holder = place.Holder, front = place.Front;
            GeoPoint? beside = LandWar == null ? place.At : kind == LandTargetKind.SamSite ? BesideBehind(place, Seed($"{kind}:{b.id}")) : Beside(place, Seed($"{kind}:{b.id}"));
            switch (kind)
            {
                // ((Rework G10))
                case LandTargetKind.SamSite:
                    AddSite(found, kind, beside, $"{stem} SAM Site", $"beside {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.EarlyWarningRadar:
                    AddSite(found, kind, beside, $"{stem} Radar Station", $"beside {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.Factory:
                    AddSite(found, kind, beside, LandSites.FactoryName(stem), $"beside {b.name}", holder, b.id, front);
                    break;
                case LandTargetKind.CoastalMissileSite:
                    AddSite(found, kind, beside, $"{stem} Coastal Missile Site", $"beside {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.FuelFarm:
                    AddSite(found, kind, beside, $"{stem} Fuel Farm", $"beside {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.DryDock:
                    AddSite(found, kind, beside, $"{stem} Dry Dock", $"at {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.AmmunitionStore:
                    AddSite(found, kind, beside, $"{stem} Ammunition Store", $"beside {b.name}", holder, b.id, front, place: b.name);
                    break;
                case LandTargetKind.OilRefinery:
                    BaseDefinition depot = NearestDepot(search, holder, place.At).Base;
                    AddSite(found, kind, beside, $"{stem} Oil Refinery", $"beside {b.name}", holder, b.id, front, depotId: depot.id, depot: depot.name);
                    break;
                case LandTargetKind.SubmarineRadio:
                    AddSite(found, kind, beside, $"{stem} Submarine Radio Station", $"beside {b.name}", holder, b.id, front);
                    break;
            }
        }

        // ("Never offer one that would do nothing.") Read of the state, never told.
        private bool WouldDoSomething(LandTargetKind kind, SiteBase place, SiteSearch search)
        {
            BaseDefinition b = place.Base;
            switch (kind)
            {
                case LandTargetKind.EarlyWarningRadar:
                    return !LandSites.RunningThere(_state, kind, place.Holder, place.Key) && !HasNeighbour(place, search);
                case LandTargetKind.CoastalMissileSite:
                    return Landings != null && !LandSites.RunningThere(_state, kind, place.Holder, place.Key) && Landings.BatteriesOf(b).Count > 0;
                case LandTargetKind.FuelFarm:
                    return LandSites.HasFuel(_state, b);
                case LandTargetKind.AmmunitionStore:
                    return LandSites.HasBombsOrMissiles(_state, _catalog, b);
                case LandTargetKind.DryDock:
                    return b.kind != BaseKind.AirBase && !LandSites.RunningThere(_state, kind, place.Holder, place.Key);
                case LandTargetKind.OilRefinery:
                    return NearestDepot(search, place.Holder, place.At) is SiteBase depot && !LandSites.RunningThere(_state, kind, place.Holder, depot.Base.id);
                case LandTargetKind.SubmarineRadio:
                    return b.kind != BaseKind.AirBase && search.Boats.Contains(place.Holder) && !LandSites.RunningThere(_state, kind, place.Holder);
                // ((Rework G10) Only where his side has seen or heard SAMs: what it last knew decides, not what stands there now.)
                case LandTargetKind.SamSite:
                    return Landings != null && !LandSites.RunningThere(_state, kind, place.Holder, place.Key) && SamsKnown(search.SideId, b);
                default:
                    return true;
            }
        }

        // ("Beside a base with NO other enemy site covering it, or it would do nothing. A port and the field beside it are one place.") Another of the holder's places in its air sight.
        private static bool HasNeighbour(SiteBase place, SiteSearch search) =>
            search.Bases.Any(x => x.Holder == place.Holder && x.Key != place.Key && GeoPoint.DistanceNm(x.At, place.At) <= SensorProfile.Base.AirNm);

        // The depot of the holder's nearest a point.
        private static SiteBase NearestDepot(SiteSearch search, string holder, GeoPoint at)
        {
            SiteBase best = null;
            double bestNm = double.MaxValue;
            foreach (SiteBase depot in search.Depots)
            {
                if (depot.Holder != holder)
                    continue;
                double nm = GeoPoint.DistanceNm(depot.At, at);
                if (nm < bestNm || nm == bestNm && best != null && string.CompareOrdinal(depot.Base.id, best.Base.id) < 0)
                {
                    best = depot;
                    bestNm = nm;
                }
            }
            return best;
        }

        // Each enemy corps (not a support command: naval infantry, special forces) with divisions on a front being fought, at the key city or base nearest them.
        private void Headquarters(SiteSearch search, List<LandSitePlace> found, Func<GeoPoint, string, bool> near)
        {
            LandFronts war = LandWar;
            if (Corps == null)
                return;
            var byCorps = new Dictionary<string, List<LandCell>>(StringComparer.Ordinal);
            foreach (DivisionState d in _state.Fronts.Divisions.Where(d => d.SideId != search.SideId))
                if (Corps.CorpsIdOf(d) is string id && war.Map.Cell(d.CellId) is LandCell cell)
                {
                    if (!byCorps.TryGetValue(id, out List<LandCell> cells))
                        byCorps[id] = cells = new List<LandCell>();
                    cells.Add(cell);
                }
            foreach (var entry in byCorps.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                if (!(Corps.Definition(entry.Key) is CorpsDefinition corps) || corps.support || corps.side == search.SideId)
                    continue;
                string front = entry.Value.Where(c => search.Fought.Contains(war.FrontOf(c))).GroupBy(war.FrontOf).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault();
                if (front == null || LandSites.RunningThere(_state, LandTargetKind.CorpsHeadquarters, corps.side, corpsId: corps.id))
                    continue;
                var at = new GeoPoint(entry.Value.Average(c => c.Centre.Lat), entry.Value.Average(c => c.Centre.Lon));
                if (!near(at, front))
                    continue;
                var (full, shortName) = LandSites.CorpsWords(corps);
                string holder = corps.side, name = $"{full} HQ";
                SiteBase b = search.Bases.Where(x => x.Holder == holder).OrderBy(x => GeoPoint.DistanceNm(x.At, at)).ThenBy(x => x.Base.id, StringComparer.Ordinal).FirstOrDefault();
                SiteCity city = search.Cities.Where(c => c.Holder == holder).OrderBy(c => GeoPoint.DistanceNm(c.At, at)).ThenBy(c => c.City.name, StringComparer.Ordinal).FirstOrDefault();
                if (city != null && (b == null || GeoPoint.DistanceNm(city.At, at) <= GeoPoint.DistanceNm(b.At, at)))
                    AddSite(found, LandTargetKind.CorpsHeadquarters, AtCity(city), name, $"at {city.City.name}", holder, frontId: front, corpsId: corps.id, corps: shortName);
                else if (b != null)
                    AddSite(found, LandTargetKind.CorpsHeadquarters, Beside(b, Seed($"hq:{corps.id}")), name, $"beside {b.Base.name}", holder, b.Base.id, front, corps.id, corps: shortName);
            }
        }

        // --- Offers -------------------------------------------------------------------------------------------------------------------

        // Why it is offered: a war plan objective, a landing of his, or the front it serves; null: none of them.
        private (int Rank, string Chip, string Why)? SiteTie(LandSitePlace site, List<(BaseDefinition Objective, string Name, string Which)> objectives, List<(GeoPoint At, string Where, string Operation)> landings, HashSet<string> fought)
        {
            foreach (var (objective, name, which) in objectives)
                if (GeoPoint.DistanceNm(_state.Position(objective), site.At) <= LandingStrikeNm)
                    return (0, $"War plan objective: {name}", $"{name} is {which}, and this site stands {site.By}.");
            foreach (var (at, where, operation) in landings)
            {
                double nm = GeoPoint.DistanceNm(at, site.At);
                if (nm > LandingStrikeNm)
                    continue;
                string named = operation != null ? $" (Operation {operation})" : "";
                // (Never "0 nm from your landing".)
                return nm < 1
                    ? (1, $"At your landing {where}", $"It stands at your landing {where}{named}.")
                    : (1, $"{nm:0} nm from your landing {where}", $"It is {nm:0} nm from your landing {where}{named}, within the {LandingStrikeNm:0} nm the staff looks at.");
            }
            if (site.FrontId != null && fought.Contains(site.FrontId))
            {
                string front = LandSites.FrontPhrase(LandWar.FrontName(site.FrontId));
                return (2, $"Serves the {front}", $"It serves the {front}, which is being fought, and your aircraft or missiles reach it.");
            }
            return null;
        }

        // The order for a site: its words, its ring, its pay (a lane raid's, as a base's) and its time.
        private AdmiraltyOrder LandSiteOrder(LandSitePlace site, string chip, string why)
        {
            var order = new AdmiraltyOrder
            {
                Kind = OrderKind.LandStrike,
                StrikeTarget = site.Kind,
                Title = LandSites.TitleOf(site.Kind, site.Name, site.By),
                DurationHours = LandStrikeDays * 24,
                Area = site.At,
                AreaNm = LandSites.AreaNm,
                Required = (int)DepotStrikes.MinWeight,
                RewardPoints = 50,
                RewardRenown = 40,
                PenaltyRenown = 15,
                StrikeChip = chip,
                StrikeWhy = why,
                SiteName = site.Name, SiteType = site.Type, SiteBy = site.By, SiteEffect = site.Effect, SiteDid = site.Did, SiteHolder = site.Holder,
                SiteBaseId = site.BaseId, SiteFrontId = site.FrontId, SiteCorpsId = site.CorpsId, SiteDepotId = site.DepotId, SiteRailId = site.RailId,
            };
            order.Briefing = LandSites.FrontBriefing(site.Kind, site.Name, $"{LandStrikeDays:0} days", StrikeEnough(site.Kind, _state.PlayerSideId), site.By, site.BaseId != null ? "base" : "city");
            return order;
        }

        // The order for `site` offered to the side, tied to what `chip` and `why` say.
        public AdmiraltyOrder OfferSite(string sideId, LandSitePlace site, string chip, string why) => OfferOrder(LandSiteOrder(site, chip, why), sideId);

        // ((The task: "order them so that base strikes, lane raids and sites all get their turn") One offer a turn: the kind after the last offered goes first.
        // ((Rework G10: front targets get their own turn beside base strikes, land sites and lane raids) And the front targets. They and the land sites look at the map at
        // one pace (NextSiteLook, hourly, later after a look that found nothing) and read one search: whichever looks first doesn't shut the other out of that look.)
        private void OfferStrikesInTurn(string sideId)
        {
            var offers = new Action<string>[] { OfferLandStrike, OfferLandSite, OfferLaneRaid, OfferFrontTarget };
            DateTime look = _state.NextSiteLook, next = look;
            _searchTurn = true;
            try
            {
                for (int i = 0; i < offers.Length; i++)
                {
                    int kind = (_state.StrikeOfferTurn + i) % offers.Length;
                    DateTime was = _state.NextAdmiraltyOrder;
                    _state.NextSiteLook = look;
                    offers[kind](sideId);
                    if (_state.NextSiteLook > next)
                        next = _state.NextSiteLook;
                    if (_state.NextAdmiraltyOrder != was)
                    {
                        _state.StrikeOfferTurn = (kind + 1) % offers.Length;
                        return;
                    }
                }
            }
            finally
            {
                _state.NextSiteLook = next;
                _searchTurn = false;
                _turnSearch = null;
            }
        }

        // ((Rework G10) One turn's search, shared by the land sites and the front targets; asked outside a turn, a search of its own.)
        private bool _searchTurn;
        private SiteSearch _turnSearch;

        private SiteSearch SearchFor(string sideId) => _searchTurn ? _turnSearch ??= NewSearch(sideId) : NewSearch(sideId);

        // ((Rework G10) The room a land target needs: the look due, none open, the orders' usual room.)
        private bool SiteOfferDue(string sideId) =>
            LandWar != null && _state.Now >= _state.NextAdmiraltyOrder && _state.Now >= _state.NextSiteLook
            && !Ours.Any(o => (o.IsSite || o.IsAirSupport) && Open(o.Status))
            && Standing.Count(o => o.SideId == sideId && !Urgent(o) && o.WarPlan == 0) < MaxIntelOrders
            && CareerRoom(Standing.Where(o => o.SideId == sideId));

        // A land site tied to something and deliverable, at most one open, with the orders' usual room; the search at most once an hour, and once in SiteNothingHours after one that found nothing.
        internal void OfferLandSite(string sideId)
        {
            if (!SiteOfferDue(sideId))
                return;
            _state.NextSiteLook = _state.Now.AddHours(SiteLookHours);
            List<(BaseDefinition Objective, string Name, string Which)> objectives = PlanObjectives(sideId).ToList();
            List<(GeoPoint At, string Where, string Operation)> landings = LandingsUnderWay(sideId).ToList();
            SiteSearch search = SearchFor(sideId);
            bool Near(GeoPoint at, string front) => front != null && search.Fought.Contains(front)
                                                    || objectives.Any(o => GeoPoint.DistanceNm(_state.Position(o.Objective), at) <= LandingStrikeNm + LandSites.BesideMostNm)
                                                    || landings.Any(l => GeoPoint.DistanceNm(l.At, at) <= LandingStrikeNm + LandSites.BesideMostNm);
            List<AdmiraltyOrder> past = Ours.Where(o => o.IsSite).ToList();
            // ((Not asked; the builder's) A site asked about lately, however it ended, isn't offered again for a day: an order just carried out would come straight back to be paid again.)
            var lately = new HashSet<string>(past.Where(o => !Open(o.Status) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours).Select(o => o.SiteName), StringComparer.Ordinal);
            // (What reaches a place is weighed once a search: by where the site stands, the several kinds beside one base being a few nm apart.)
            var reach = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (LandTargetKind kind in LandSites.Kinds.OrderBy(k => past.Count(o => o.StrikeTarget == k)).ThenBy(k => Seed($"site:{past.Count}:{k}")))
            {
                var tied = FindSites(search, kind, Near).Select(s => (Site: s, Tie: SiteTie(s, objectives, landings, search.Fought))).Where(x => x.Tie != null && !lately.Contains(x.Site.Name))
                    .OrderBy(x => x.Tie.Value.Rank).ThenBy(x => Seed($"site:{past.Count}:{x.Site.Name}")).ToList();
                foreach (var (site, tie) in tied)
                {
                    if (!reach.TryGetValue(site.By, out bool can))
                        reach[site.By] = can = StrikeReachOf(sideId, site.At).Any;
                    if (!can)
                        continue;
                    AdmiraltyOrder order = LandSiteOrder(site, tie.Value.Chip, tie.Value.Why);
                    order.SideId = sideId;
                    if (!Fits(order))
                        continue;
                    OfferOrder(order, sideId);
                    _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                    return;
                }
            }
            _state.NextSiteLook = _state.Now.AddHours(SiteNothingHours);
        }

        // --- Under way --------------------------------------------------------------------------------------------------------------

        // A strike down on a land site, told before its report is written: it counts as a base's does (his command's, let go within the order's time, the last landed noted for the
        // progress line); of 200 or more, the site's effect is applied, once, and the order is done at once. A lighter one does nothing to the site.
        private void OnSiteLanded(StrikeLanded strike)
        {
            AdmiraltyOrder order = strike.Site;
            if (order.Status != OrderStatus.Active || !HisStrike(order.SideId, strike) || !WithinOrder(order, strike.LaunchedAt))
                return;
            strike.SiteCounted = true;
            order.StrikeLanded = true;
            order.StrikeWeight = strike.Weight;
            order.Progress = strike.Weight;
            if (!DepotStrikes.Counts(strike.Weight))
                return;
            strike.SiteFinished = true;
            order.StrikeResult = LandSites.Apply(_state, _catalog, order, LandWar, Corps, Strikes?.Struck);
            Complete(order, DoneWhy(order));
        }

        // A rail order stands through its junction's closure only when it keeps at least this long to
        // strike it once it opens again.
        public const double RailOpenLeastHours = 24;

        // Why a site's order has nothing left to strike ("ground taken by his side, or the base it stands beside lost, or the corps destroyed: withdrawn, no penalty"); null: it stands.
        private string SiteGoneWhy(AdmiraltyOrder order)
        {
            string holder = HolderAt(order.Area);
            if (holder == null || holder != order.SiteHolder)
                return $"The ground {order.SiteName} stands on is no longer the enemy's: there is nothing left to strike.";
            if (order.SiteBaseId != null && _state.OwnerOf(order.SiteBaseId) != order.SiteHolder)
                return $"{_state.Base(order.SiteBaseId)?.name} is no longer the enemy's: {order.SiteName} went with it.";
            if (order.SiteDepotId != null && _state.OwnerOf(order.SiteDepotId) != order.SiteHolder)
                return $"{_state.Base(order.SiteDepotId)?.name} is no longer the enemy's: {order.SiteName} has no depot left to hurt.";
            // ((Closed after a hit) Its junction cut by a strike that was not this order's (its
            // own completes it as it lands, OnRailLanded): closed to every strike, and with less than RailOpenLeastHours of the order left
            // once it opens again (a standard order always; one planned at double time may still have days), withdrawn, no penalty, rather
            // than left to fail at its deadline.)
            if (order.IsRailSite && Strikes?.RailClosedUntil(order.SiteRailId) is DateTime opens
                && opens.AddHours(RailOpenLeastHours) > (order.Status == OrderStatus.Active ? order.Deadline : _state.Now.AddHours(order.DurationHours)))
                return $"The rail at {order.SiteName} was cut by another strike: no target again until {TimeText.At(opens, _state.Now)}.";
            // ((Rework G10) A front target is about a front being fought: won or quiet, there is nothing left for it to do.)
            if (order.SiteFrontOver)
                return $"The {LandSites.FrontPhrase(LandWar?.FrontName(order.SiteFrontId))} is no longer being fought: there is nothing left to strike there.";
            // (Air support is no site: Gone reads SiteFrontOver itself.)
            return order.SiteCorpsGone ? $"The corps {order.SiteName} commands no longer stands: there is nothing left to strike." : null;
        }

        // At the watch's pace: running effects over forgotten, and a headquarters' corps looked at (the divisions are hundreds long; the step's Gone reads the flag).
        // ((Rework G10) And a front target's front.)
        private void TidySites()
        {
            LandSites.Tidy(_state);
            foreach (AdmiraltyOrder order in Ours.Where(o => o.IsSite && o.SiteCorpsId != null && Open(o.Status)))
                order.SiteCorpsGone = !LandSites.CorpsStands(_state, Corps, order.SiteCorpsId, order.SiteHolder);
            // ((Rework G10) A Front support operation's phases too, on offer or to come: its offer goes with its front, Gone.)
            List<AdmiraltyOrder> frontTargets = Ours.Where(o => o.IsFrontTarget && o.SiteFrontId != null && (Open(o.Status) || o.Status == OrderStatus.Pending)).ToList();
            if (frontTargets.Count == 0)
                return;
            HashSet<string> fought = FoughtFronts();
            foreach (AdmiraltyOrder order in frontTargets)
                order.SiteFrontOver = !fought.Contains(order.SiteFrontId) || _state.Fronts.Front(order.SiteFrontId)?.WonBy != null;
        }
    }
}
