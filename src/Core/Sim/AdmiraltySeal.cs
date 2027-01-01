using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Sim
{
    // Where one SEAL insertion order stands, for the Black Sea tutorial's lesson (Admiralty.InsertionStage): offered, under way, its battle started (the contact waiting for
    // the player), carried out (the team went and the boat got out), in part (the team went, the boat was lost), failed, withdrawn, declined, lapsed; None: no such order.
    internal enum SealStage
    {
        None,
        Offered,
        UnderWay,
        Started,
        Done,
        Part,
        Failed,
        Withdrawn,
        Declined,
        Lapsed,
    }

    // (Rework G8; the battle itself: Sim/SealInsertions, Game/Battle/BattleSession.Seal) The SEAL insertion's campaign side:
    // - who and when: any post with a submarine that can get there, diesel or nuclear, not a missile boat (TapBoat), never an air base's; offered as land strikes are (SealTie: a war plan
    //   objective or a landing of his within 300 nm, a front being fought), a post of submarines alone untied; one open at a time, none for SealGapDays after one ends (End); the
    //   orders' usual room; at most every SiteLookHours, SiteNothingHours after a look that found nothing;
    // - where: the ring about 5 nm off the beach (SealInsertions.RingNear), surveyed once a coast and kept (SpotOf: baked beside campaign.json by tools/SealBake, else worked
    //   out lazily into the save, SealSurveysALook at a look: a sea bed window is ~130 ms to read, never in a step, a click or a pan);
    // - what: the one target the staff names there (SealTarget: the G7 land sites' early-warning radar, coastal missile site, dry dock, submarine radio, fuel farm, ammunition store,
    //   the least used first), applied as a land site struck (LandSites.Apply) when the team goes; and 3 days of eyes ashore within 100 nm (SealRecce, Invasions.SealLook);
    // - how it starts: a group of submarines alone of his within SealStartNm of the ring opens its battle (SealContact, in CampaignSim's contact step), which is played or broken
    //   off, never auto-resolved (the fast-forward stops on it; CommandBattles refuses it; the contact screen offers Break off);
    // - how it ends (SealResult, from the battle's Insertion flags): the team away and the boat out, carried out and paid; the team away and the boat lost, carried out in part,
    //   no pay, the recon and the sabotage standing; found before the team went, or sunk before, failed; left before the team went, nothing lost, the order open to its deadline.
    internal sealed partial class Admiralty
    {
        public const double SealStartNm = 12, SealReconNm = 100, SealReconDays = 3, SealGapDays = 7, SealDays = LandStrikeDays;
        // ((As a land strike order) Before RewardMultiplier: +100 points, +80 renown; failed −15 renown; in Career ±10 promotion points.)
        public const int SealPoints = 50, SealRenown = 40, SealPenaltyRenown = 15;

        // ((Open point 1 (a)) A base where none of the six targets would do anything is not offered (the staff always names one target); false: offered as recon only.)
        public static bool SealNeedsATarget = true;

        // ((Open point 3 (a)) The part tier in Career brings no promotion points (they are Career's pay) and costs none; true: the order's +10 all the same.)
        public static bool SealPartPaysCareer = false;

        // ((Open point 4 (a)) The spots baked beside each campaign.json by tools/SealBake ({ "placeId": [ringLat, ringLon, beachLat, beachLon], "otherId": [] for a coast with none });
        // a place the file lacks (a base added since, or no file): worked out once into the save, at most this many at one of the staff's looks (UseBakedSpots).
        public const string SealSpotsFile = "seal_spots.json";
        public const int SealSurveysALook = 1;

        public const string SealHow = "Send a submarine alone with a course (right-click the map: Sail here) to within 12 nm of the spot. The battle begins there and you play it: hold her in the ring for 5 minutes while the team goes, then make for the way out.",
            SealHowNote = "If the enemy finds her before the team goes, the order fails. Leaving the battle before the team goes costs nothing: the order stays open until its deadline.",
            SealRule = "A submarine alone, not a missile boat. The run in is played, never auto-resolved.",
            SealTells = "For 3 days the team watches everything ashore within 100 nm: ports and airfields, the ships and aircraft in them, the land and its divisions. Ships at sea it cannot see. What they saw stays as last seen.",
            SealNotNow = "One insertion open at a time, none for 7 days after the last.";

        // The six targets a team can knock out (the G7 land sites that act on the base itself).
        public static readonly LandTargetKind[] SealKinds =
        {
            LandTargetKind.EarlyWarningRadar, LandTargetKind.CoastalMissileSite, LandTargetKind.DryDock, LandTargetKind.SubmarineRadio, LandTargetKind.FuelFarm, LandTargetKind.AmmunitionStore,
        };

        // Insertions offered or under way (a planned one is a phase: Open too).
        public IEnumerable<AdmiraltyOrder> SealsOpen => Ours.Where(o => o.Kind == OrderKind.SealInsertion && Open(o.Status));

        // Whether one can be offered or planned now: none open, and SealGapDays since the last ended.
        private bool SealAvailable => _state.Now >= _state.Seal.NextOffer && !SealsOpen.Any();

        // A boat that can go in: a submarine, not a missile boat (the cable tap's rule).
        internal static bool SealBoat(IUnitCatalog catalog, Hull ship) => TapBoat(catalog, ship);

        private bool SealBoat(Hull ship) => TapBoat(_catalog, ship);

        // A group that can go in: submarines alone, his side's (his command's in Career), not a convoy; only the named one when the order names one.
        // ((Rework G8) Only boats the player orders himself: never a group one of his commanders runs (Automatic: an Automatic region's, a sector's doing a
        // handed operation): one of those passing within 12 nm starts nothing, and the paper's reach and the planner's estimate never name it. His own Move takes a group off
        // its commander (CommandTree.Detach), so the boat he sends counts. Career too, with no exception: Counts keeps it to his command, and inside his post
        // CommandTree.Effective is Manual unless a commander's node under him is set Automatic.)
        private bool SealGroup(TaskForce t, string sideId, int named) =>
            Counts(sideId, t) && t.Convoy == null && t.Ships.Count > 0 && t.Ships.All(SealBoat) && (named == 0 || t.Id == named) && HisOwnOrders(t);

        private bool HisOwnOrders(TaskForce t) => _state.Command == null || !_state.Command.Automatic(t.Id);

        // The team's word for the side ("SEAL team", "Spetsnaz team"), by its first nation (the battle reads the boat's own: SealInsertions.Fill).
        private string SealTeamOf(string sideId) => SealInsertions.TeamOf(_state.Definition.Side(sideId)?.nations?.FirstOrDefault()).Team;

        private static string Cap(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // --- Reach ------------------------------------------------------------------------------------------------------------------------------

        // The groups of his that can get there in time, the nearest first (within SealStartNm: there already).
        public List<RescueForce> SealReach(AdmiraltyOrder order)
        {
            double hours = order.Deadline != default ? (order.Deadline - _state.Now).TotalHours : order.DurationHours;
            var forces = new List<RescueForce>();
            foreach (TaskForce group in _state.TaskForces.Where(t => SealGroup(t, order.SideId, order.SealGroupId)))
            {
                double nm = GeoPoint.DistanceNm(group.Position, order.Area);
                if (nm <= SealStartNm && group.AtSea)
                    forces.Add(new RescueForce { Group = group, Nm = nm, InRing = true });
                else if (hours > 0 && Arrives(group, order.Area, hours))
                    forces.Add(new RescueForce { Group = group, Nm = nm, Hours = nm * RouteFactor / (group.SpeedKnots * Movement.MapFactor(group)) });
            }
            return forces.OrderBy(f => f.Nm).ThenBy(f => f.Group.Id).ToList();
        }

        public string SealWithinReach(AdmiraltyOrder order)
        {
            List<RescueForce> forces = SealReach(order);
            return forces.Count == 0 ? "No submarine of ours can reach it in time."
                : "Within reach: " + string.Join("; ", forces.Take(4).Select(f => f.InRing ? $"{f.Group.Name}, there now" : $"{f.Group.Name}, {Math.Max(1, Math.Ceiling(f.Hours)):0} hours")) + ".";
        }

        // Under the order's title (whole hours, the nearest boat's miles by tens beyond 50: a line that changes rarely).
        public string SealLine(AdmiraltyOrder order)
        {
            string left = $"{AdmiraltyList.Left(((order.Status == OrderStatus.Active ? order.Deadline : order.OfferLapses) - _state.Now).TotalHours)} left";
            if (order.SealStoodOff)
                return $"{left} · the team has not gone";
            TaskForce near = _state.TaskForces.Where(t => SealGroup(t, order.SideId, order.SealGroupId) && t.AtSea && GeoPoint.DistanceNm(t.Position, order.Area) <= SealReconNm)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, order.Area)).ThenBy(t => t.Id).FirstOrDefault();
            if (near == null)
                return $"{left} · no boat near yet";
            double nm = GeoPoint.DistanceNm(near.Position, order.Area);
            return $"{near.Name} {(nm > 50 ? Math.Round(nm / 10) * 10 : Math.Round(nm)).ToString("0", CultureInfo.InvariantCulture)} nm off · {left}";
        }

        public string SealMission(AdmiraltyOrder order) =>
            $"Land a {order.SealTeam} near {_state.Base(order.BaseId)?.name} within {order.DurationHours / 24:0} days: a submarine of ours holds the ring off the beach for {SealInsertions.HoldMinutes} minutes while they go, then gets out.";

        public string SealTargetLine(AdmiraltyOrder order) => order.SiteName == null ? "No target: the team goes in to watch." : $"Target: {order.SiteName}. {order.SiteEffect}";

        // (The briefing's TARGET and the planner's THE STAFF'S TARGET THERE: "Korsakov Fuel Farm (fuel farm). A hit burns ..."; null: none named.)
        internal static string SealTargetWords(AdmiraltyOrder order) => order?.SiteName == null ? null : $"{order.SiteName} ({order.SiteType}). {order.SiteEffect}";

        // --- Where: the ring off a coast ---------------------------------------------------------------------------------------------------------

        private Dictionary<string, SealSpot> _bakedSpots;

        // ((Open point 4 (a)) Whether the baked spots are read (tools/SealBake wrote them for the five campaigns); false: every coast surveyed into the save, as with no file (the
        // tests' made-up coasts).
        public bool UseBakedSpots = true;

        // The baked spots, read once; an unreadable or missing file is no spots (the save's survey stands in).
        private Dictionary<string, SealSpot> BakedSpots => !UseBakedSpots ? Empty : (_bakedSpots ??= ReadBakedSpots(_state.Definition.FilePath));

        private static readonly Dictionary<string, SealSpot> Empty = new Dictionary<string, SealSpot>();

        internal static Dictionary<string, SealSpot> ReadBakedSpots(string campaignPath)
        {
            var spots = new Dictionary<string, SealSpot>(StringComparer.Ordinal);
            try
            {
                string path = campaignPath == null ? null : Path.Combine(Path.GetDirectoryName(campaignPath) ?? "", SealSpotsFile);
                if (path == null || !File.Exists(path))
                    return spots;
                foreach (KeyValuePair<string, double[]> entry in JsonConvert.DeserializeObject<Dictionary<string, double[]>>(File.ReadAllText(path)) ?? new Dictionary<string, double[]>())
                    spots[entry.Key] = entry.Value == null || entry.Value.Length < 4 ? new SealSpot { None = true }
                        : new SealSpot { Ring = new GeoPoint(entry.Value[0], entry.Value[1]), Beach = new GeoPoint(entry.Value[2], entry.Value[3]) };
            }
            catch (Exception)
            {
                spots.Clear();
            }
            return spots;
        }

        // The rings worked out by this Admiralty (the tests' and the perf harness's count: never in a step).
        public int SealSurveys { get; private set; }

        // The ring off a place (its port when it has one): baked, else surveyed already; null when it isn't yet. `survey`: work it out now (one RingNear, perhaps a sea bed
        // file read); a sea bed that can't be read keeps nothing, so that it is tried again later.
        internal SealSpot SpotOf(BaseDefinition b, bool survey)
        {
            string key = LandSites.PlaceKey(_state, b);
            if (BakedSpots.TryGetValue(key, out SealSpot baked))
                return baked;
            if (_state.Seal.Spots.TryGetValue(key, out SealSpot known))
                return known;
            if (!survey)
                return null;
            GeoPoint at = _state.Position(_state.Base(key) ?? b);
            if (!(_battles?.Seabed?.Around(at) is Seabed bed))
                return null;
            SealSurveys++;
            SealInsertions.Spot spot = SealInsertions.RingNear(bed, at);
            SealSpot made = spot == null ? new SealSpot { None = true } : new SealSpot { Ring = spot.Ring, Beach = spot.Beach };
            _state.Seal.Spots[key] = made;
            return made;
        }

        // The way out from a ring, worked out as the order is written (cheap; straight to seaward with no sea bed).
        private GeoPoint WayOutOf(SealSpot spot) => _battles?.Seabed?.Around(spot.Ring) is Seabed bed
            ? SealInsertions.SeawardOf(bed, spot.Ring, spot.Beach)
            : GeoPoint.Offset(spot.Ring, GeoPoint.BearingDeg(spot.Beach, spot.Ring), SealInsertions.WayOutSeawardNm);

        // --- What: the staff's target --------------------------------------------------------------------------------------------------------------

        // What a target search reads: the land sites' own, or with no land war a small one of the bases alone (no cities, no fronts).
        private SiteSearch SealSearch(string sideId)
        {
            if (LandWar != null)
                return NewSearch(sideId);
            var search = new SiteSearch { SideId = sideId, Fought = new HashSet<string>(StringComparer.Ordinal) };
            foreach (BaseDefinition b in _state.Definition.bases.Where(x => _state.OwnerOf(x.id) is string owner && owner != sideId).OrderBy(x => _state.Definition.ColocatedPort(x) != null ? 1 : 0).ThenBy(x => x.id, StringComparer.Ordinal))
            {
                var place = new SiteBase { Base = b, Holder = _state.OwnerOf(b.id), Key = LandSites.PlaceKey(_state, b), At = _state.Position(b), Depot = _state.IsDepot(b) };
                search.Bases.Add(place);
                if (place.Depot)
                    search.Depots.Add(place);
            }
            foreach (TaskForce t in _state.TaskForces.Where(t => t.SideId != sideId && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && !search.Boats.Contains(t.SideId)))
                if (t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni)))
                    search.Boats.Add(t.SideId);
            return search;
        }

        // The one target the staff names at this place: of the six, one that would do something there, the least used by past insertions first, then the seed; named and placed as a
        // land site is (SiteAt). Null: none would do anything there.
        internal LandSitePlace SealTarget(string sideId, BaseDefinition b) => SealTarget(sideId, b, SealSearch(sideId));

        private LandSitePlace SealTarget(string sideId, BaseDefinition b, SiteSearch search)
        {
            string key = LandSites.PlaceKey(_state, b);
            SiteBase place = search.Bases.FirstOrDefault(x => x.Key == key);
            if (place == null)
                return null;
            List<AdmiraltyOrder> past = Ours.Where(o => o.Kind == OrderKind.SealInsertion && o.SiteName != null).ToList();
            foreach (LandTargetKind kind in SealKinds.OrderBy(k => past.Count(o => o.StrikeTarget == k)).ThenBy(k => Seed($"sealsite:{past.Count}:{k}:{key}")))
            {
                if (!WouldDoSomething(kind, place, search))
                    continue;
                var found = new List<LandSitePlace>();
                SiteAt(found, kind, place, search);
                if (found.Count > 0)
                    return found[0];
            }
            return null;
        }

        // --- The offer ------------------------------------------------------------------------------------------------------------------------------

        // Why the staff asks for it here: a war plan objective within LandingStrikeNm (the base itself, or near it), a landing of his within it, the front its land looks over being
        // fought; null: none of them (SiteTie's ranks, measured to the base).
        private (int Rank, string Chip, string Why)? SealTie(BaseDefinition b, List<(BaseDefinition Objective, string Name, string Which)> objectives,
                                                           List<(GeoPoint At, string Where, string Operation)> landings, HashSet<string> fought)
        {
            GeoPoint at = _state.Position(b);
            string key = LandSites.PlaceKey(_state, b);
            foreach (var (objective, name, which) in objectives)
            {
                if (LandSites.PlaceKey(_state, objective) == key)
                    return (0, $"War plan objective: {name}", $"{b.name} is {which}.");
                double nm = GeoPoint.DistanceNm(_state.Position(objective), at);
                if (nm <= LandingStrikeNm)
                    return (0, $"War plan objective: {name}", $"{name} is {which}, and {b.name} lies within {nm:0} nm of it.");
            }
            foreach (var (landing, where, operation) in landings)
            {
                double nm = GeoPoint.DistanceNm(landing, at);
                if (nm > LandingStrikeNm)
                    continue;
                string named = operation != null ? $" (Operation {operation})" : "";
                return nm < 1
                    ? (1, $"At your landing {where}", $"{b.name} is at your landing {where}{named}.")
                    : (1, $"{nm:0} nm from your landing {where}", $"{b.name} is {nm:0} nm from your landing {where}{named}, within the {LandingStrikeNm:0} nm the staff looks at.");
            }
            if (LandWar is LandFronts war && war.Map.NearestCell(at.Lat, at.Lon, 15) is LandCell cell && war.FrontOf(cell) is string front && fought.Contains(front))
            {
                string phrase = LandSites.FrontPhrase(war.FrontName(front));
                return (2, $"Serves the {phrase}", $"It looks over the {phrase}, which is being fought.");
            }
            return null;
        }

        // A post of submarines alone (in Career his command's groups; in Theatre Commander his side's).
        private bool BoatsAlone(string sideId)
        {
            List<TaskForce> groups = (InCareer ? Mine(sideId) : _state.TaskForces.Where(t => t.SideId == sideId && t.Convoy == null && t.Ships.Count > 0)).ToList();
            return groups.Count > 0 && groups.All(t => t.Ships.All(SealBoat));
        }

        // The order: its words, its ring, its target and its pay.
        private AdmiraltyOrder SealOrder(string sideId, BaseDefinition b, SealSpot spot, LandSitePlace target, string chip, string why, bool preview = false)
        {
            string team = SealTeamOf(sideId);
            var order = new AdmiraltyOrder
            {
                Kind = OrderKind.SealInsertion,
                SideId = sideId,
                Title = $"Put a {team} ashore off {b.name}",
                BaseId = b.id,
                Area = spot.Ring,
                AreaNm = SealStartNm,
                DurationHours = SealDays * 24,
                Required = 1,
                RewardPoints = SealPoints,
                RewardRenown = SealRenown,
                PenaltyRenown = SealPenaltyRenown,
                StrikeChip = chip,
                StrikeWhy = why,
                SealTeam = team,
                SealRing = spot.Ring,
                SealBeach = spot.Beach,
                SealWayOut = preview ? default : WayOutOf(spot),
            };
            if (target != null)
            {
                order.StrikeTarget = target.Kind;
                order.SiteName = target.Name;
                order.SiteType = target.Type;
                order.SiteBy = target.By;
                order.SiteEffect = target.Effect;
                order.SiteDid = target.Did;
                order.SiteHolder = target.Holder;
                order.SiteBaseId = target.BaseId;
                order.SiteFrontId = target.FrontId;
                order.SealSiteAt = target.At;
            }
            order.Briefing = $"A submarine of ours is to put a {team} ashore off {b.name}: hold the ring about 5 nm off the beach for {SealInsertions.HoldMinutes} minutes while they go, then get out."
                             + (target != null ? $" Their target: {target.Name}." : " They go in to watch.");
            return order;
        }

        // (The watch) The staff's offer: none open and the gap over, the orders' usual room, never to an air base's post; a place tied to something (or any coast for a post of boats
        // alone) that a boat of his reaches in time, not refused lately nor another order's, with a ring off it and a target the team would hurt there.
        internal AdmiraltyOrder OfferSealInsertion(string sideId)
        {
            if (!SealAvailable || _state.Now < _state.Seal.NextLook)
                return null;
            if (InCareer && (!(CareerPost is CommandNode post) || post.Level == CommandLevel.Base))
                return null;
            if (Standing.Count(o => o.SideId == sideId && !Urgent(o) && o.WarPlan == 0) >= MaxIntelOrders || !CareerRoom(Standing.Where(o => o.SideId == sideId)))
                return null;
            _state.Seal.NextLook = _state.Now.AddHours(SiteLookHours);
            List<TaskForce> boats = _state.TaskForces.Where(t => SealGroup(t, sideId, 0)).ToList();
            if (boats.Count == 0)
            {
                _state.Seal.NextLook = _state.Now.AddHours(SiteNothingHours);
                return null;
            }
            List<(BaseDefinition Objective, string Name, string Which)> objectives = PlanObjectives(sideId).ToList();
            List<(GeoPoint At, string Where, string Operation)> landings = LandingsUnderWay(sideId).ToList();
            HashSet<string> fought = FoughtFronts();
            bool alone = BoatsAlone(sideId);
            int past = Ours.Count(o => o.Kind == OrderKind.SealInsertion);
            var places = new HashSet<string>(StringComparer.Ordinal);
            var candidates = new List<(BaseDefinition Base, (int Rank, string Chip, string Why) Tie, double Nm)>();
            foreach (BaseDefinition b in _state.Definition.bases.Where(x => _state.OwnerOf(x.id) is string owner && owner != sideId).OrderBy(x => _state.Definition.ColocatedPort(x) != null ? 1 : 0).ThenBy(x => x.id, StringComparer.Ordinal))
            {
                if (!places.Add(LandSites.PlaceKey(_state, b)) || RecentlyRefused(OrderKind.SealInsertion, 0, b.id) || Ordered(0, b.id) || SpotOf(b, false)?.None == true)
                    continue;
                GeoPoint at = _state.Position(b);
                if (!boats.Any(t => GeoPoint.DistanceNm(t.Position, at) <= SealStartNm + SealInsertions.MostFromBaseNm || Arrives(t, at, SealDays * 24)))
                    continue;
                var tie = SealTie(b, objectives, landings, fought) ?? (alone ? (3, "Your boats alone", "Your command is submarines alone: the staff looks at any coast your boats can reach.") : ((int, string, string)?)null);
                if (tie == null)
                    continue;
                candidates.Add((b, tie.Value, boats.Min(t => GeoPoint.DistanceNm(t.Position, at))));
            }
            int surveys = SealSurveysALook;
            bool unsurveyed = false;
            foreach (var (b, tie, _) in candidates.OrderBy(c => c.Tie.Rank).ThenBy(c => c.Nm).ThenBy(c => Seed($"seal:{past}:{c.Base.id}")))
            {
                int before = SealSurveys;
                SealSpot spot = SpotOf(b, surveys > 0);
                surveys -= SealSurveys - before;
                if (spot == null)
                {
                    unsurveyed = true;
                    continue;
                }
                if (spot.None)
                    continue;
                LandSitePlace target = SealTarget(sideId, b);
                if (target == null && SealNeedsATarget)
                    continue;
                AdmiraltyOrder order = SealOrder(sideId, b, spot, target, tie.Chip, tie.Why);
                if (!Fits(order))
                    continue;
                return OfferOrder(order, sideId);
            }
            // (Coasts still to survey: looked at again in an hour; else, as the land sites, in SiteNothingHours.)
            if (!unsurveyed)
                _state.Seal.NextLook = _state.Now.AddHours(SiteNothingHours);
            return null;
        }

        // ((The Black Sea tutorial's lesson, on another branch, and F7) One insertion for this group off this base, now: no tie, no gap, no offer pace; one open at a time still.
        // `taskForceId` 0: the nearest group of submarines alone of his (any of his boat groups may then go in). `offer`: offered with its paper (a Captain's under way at once, as
        // any); false: under way at once with no paper. Null order and why not: not an enemy base, no ring off it, no such group, one already open, nothing there to hit.
        public (AdmiraltyOrder Order, string Refused) RaiseInsertion(int taskForceId, string baseId, bool offer = true)
        {
            string side = _state.PlayerSideId;
            BaseDefinition b = _state.Base(baseId);
            if (b == null || _state.OwnerOf(b.id) == null || _state.IsPlayerSide(_state.OwnerOf(b.id)))
                return (null, "Not an enemy base.");
            BaseDefinition port = _state.Base(LandSites.PlaceKey(_state, b)) ?? b;
            if (SealsOpen.Any())
                return (null, "A SEAL insertion is open already: one at a time.");
            TaskForce group = taskForceId != 0
                ? _state.TaskForces.FirstOrDefault(t => t.Id == taskForceId && SealGroup(t, side, 0))
                : _state.TaskForces.Where(t => SealGroup(t, side, 0)).OrderBy(t => GeoPoint.DistanceNm(t.Position, _state.Position(port))).ThenBy(t => t.Id).FirstOrDefault();
            if (group == null)
                return (null, taskForceId != 0 ? "That is not a group of submarines alone (no missile boat) of ours." : "No group of submarines alone (no missile boat) of ours.");
            SealSpot spot = SpotOf(port, true);
            if (spot == null)
                return (null, $"The sea bed off {port.name} can't be read.");
            if (spot.None)
                return (null, $"No ring off {port.name}: no water deep enough 4 to 6 nm off its coast.");
            LandSitePlace target = SealTarget(side, port);
            if (target == null && SealNeedsATarget)
                return (null, $"Nothing at {port.name} for the team to hit.");
            AdmiraltyOrder order = SealOrder(side, port, spot, target, null, $"{Cap(StaffOf(_state.Definition.Side(side)))} wants eyes ashore at {port.name}.");
            order.SealGroupId = taskForceId != 0 ? group.Id : 0;
            if (offer)
                return (OfferOrder(order, side), null);
            order.Id = _state.NextId();
            order.Status = OrderStatus.Offered;
            order.Offered = _state.Now;
            order.OfferLapses = _state.Now.AddHours(OfferHours);
            order.RewardPoints *= RewardMultiplier;
            order.RewardRenown *= RewardMultiplier;
            _state.AdmiraltyOrders.Add(order);
            Activate(order);
            _state.Tell(side, $"Orders: {order.Title}, due {TimeText.At(order.Deadline, _state.Now)} (Admiralty panel).", MessageKind.Admiralty, MessageLevel.Notice, order.Area);
            return (order, null);
        }

        // Where an insertion order stands (the lesson's reading of it).
        public SealStage InsertionStage(int orderId) => StageOf(_state, orderId);

        // ((Tutorial lessons 7 to 10) The same from the saved state alone, for Sim/Lessons' done tests.)
        internal static SealStage StageOf(CampaignState state, int orderId)
        {
            AdmiraltyOrder order = orderId == 0 ? null : state.AdmiraltyOrders.FirstOrDefault(o => o.Id == orderId && o.Kind == OrderKind.SealInsertion);
            if (order == null)
                return SealStage.None;
            switch (order.Status)
            {
                case OrderStatus.Offered:
                    return SealStage.Offered;
                case OrderStatus.Active:
                case OrderStatus.Pending:
                    return state.PendingEngagement?.Insertion?.OrderId == order.Id ? SealStage.Started : SealStage.UnderWay;
                case OrderStatus.Completed:
                    return order.SealPart ? SealStage.Part : SealStage.Done;
                case OrderStatus.Failed:
                    return SealStage.Failed;
                case OrderStatus.Declined:
                    return SealStage.Declined;
                case OrderStatus.Lapsed:
                    return SealStage.Lapsed;
                default:
                    return SealStage.Withdrawn;
            }
        }

        // Whether its team went ashore (carried out, in full or in part).
        public bool InsertionTeamAway(int orderId) => InsertionStage(orderId) is SealStage.Done or SealStage.Part;

        // Until when its team ashore watches; null: it never went (or another insertion's watch has followed).
        public DateTime? InsertionReconUntil(int orderId) => _state.Seal.ReconOrderId == orderId && orderId != 0 ? _state.Seal.ReconUntil : (DateTime?)null;

        // --- The start: its battle ------------------------------------------------------------------------------------------------------------------

        // Its battle waits for the player now (the contact screen, or across a save).
        private bool SealWaiting(AdmiraltyOrder order) => _state.PendingEngagement?.Insertion?.OrderId == order.Id;

        // (CampaignSim's contact step, before Battles.Detect) A group of submarines alone of his within SealStartNm of an insertion's ring opens its battle, the ring its centre and that
        // group alone our side in it; told as an alert, an important battle. One stood off waits until no boat of his is within SealStartNm; a group with surface ships in company is
        // told once that it can't go in. Null: none.
        internal Engagement SealContact()
        {
            if (_state.PendingEngagement != null)
                return null;
            foreach (AdmiraltyOrder order in Ours.Where(o => o.Kind == OrderKind.SealInsertion && o.Status == OrderStatus.Active).ToList())
            {
                // (His commanders' groups are no part of it, not even for the mixed group's line.)
                List<TaskForce> near = _state.TaskForces.Where(t => Counts(order.SideId, t) && HisOwnOrders(t) && t.AtSea && t.Convoy == null && t.Ships.Any(SealBoat) && GeoPoint.DistanceNm(t.Position, order.SealRing) <= SealStartNm)
                    .OrderBy(t => GeoPoint.DistanceNm(t.Position, order.SealRing)).ThenBy(t => t.Id).ToList();
                if (order.SealStoodOff)
                {
                    if (near.Count == 0)
                        order.SealStoodOff = false;
                    continue;
                }
                BaseDefinition b = _state.Base(order.BaseId);
                string enemy = b == null ? null : _state.OwnerOf(b.id);
                if (enemy == null || _state.IsPlayerSide(enemy))
                    continue;
                TaskForce boat = near.FirstOrDefault(t => SealGroup(t, order.SideId, order.SealGroupId));
                if (boat == null)
                {
                    if (!order.SealMixedTold && near.FirstOrDefault(t => !t.Ships.All(SealBoat)) is TaskForce mixed)
                    {
                        order.SealMixedTold = true;
                        _state.Tell(order.SideId, $"{mixed.Name} can't go in off {b.name} with surface ships in company: detach the submarine to go in alone.", MessageKind.Admiralty, MessageLevel.Notice, mixed.Position, mixed.Id);
                    }
                    continue;
                }
                var engagement = new Engagement
                {
                    Id = _state.NextId(),
                    Point = order.SealRing,
                    At = _state.Now,
                    PlayerSideId = _state.PlayerSideId,
                    EnemySideId = enemy,
                    Ranges = _battles.RangesAt(order.SealRing),
                    Insertion = new Insertion
                    {
                        OrderId = order.Id, TaskForceId = boat.Id, BaseId = b.id, Ring = order.SealRing, Beach = order.SealBeach, WayOut = order.SealWayOut, Team = order.SealTeam,
                    },
                };
                engagement.Contacts.Add(boat);
                _battles.Link(engagement);
                string who = boat.Ships.FirstOrDefault(SealBoat)?.Name ?? boat.Name;
                // (Named by the boat's team, as the contact screen's strip: "SEAL insertion", "Spetsnaz insertion".)
                engagement.Announcement = $"{Cap(SealInsertions.InsertionName(SealInsertions.TeamWord(_state, engagement.Insertion)))}: {who} is {Math.Max(1, Math.Round(GeoPoint.DistanceNm(boat.Position, order.SealRing))):0} nm off the spot near {b.name}. The run in waits for you.";
                return engagement;
            }
            return null;
        }

        // (The contact screen's Break off) No battle: the boat stays where she is, the order stays open; no new contact until she has been out beyond SealStartNm and back.
        public string SealBreakOff(Engagement engagement)
        {
            if (engagement?.Insertion == null || _state.PendingEngagement != engagement)
                return "That contact is no longer waiting.";
            _battles.Part(engagement);
            _state.PendingEngagement = null;
            AdmiraltyOrder order = Ours.FirstOrDefault(o => o.Id == engagement.Insertion.OrderId);
            TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == engagement.Insertion.TaskForceId);
            if (order != null)
                order.SealStoodOff = true;
            string place = _state.Base(engagement.Insertion.BaseId)?.name ?? "the coast";
            _state.Tell(_state.PlayerSideId, $"The run in off {place} is broken off: {group?.Name ?? "the boat"} stands off.{(order != null && order.Status == OrderStatus.Active ? $" The order stays open until {TimeText.At(order.Deadline)}." : "")}",
                        MessageKind.Admiralty, MessageLevel.Notice, group?.Position ?? engagement.Point, group?.Id ?? 0);
            return null;
        }

        // --- The end: its battle's result ------------------------------------------------------------------------------------------------------------

        // (OnBattle, first) The insertion's battle as the game left it (Insertion.TeamAway, Blown: BattleSession.Seal): the team away first (a detection after it changes nothing).
        private void SealResult(BattlePlan plan, ICollection<string> destroyed, Insertion job)
        {
            AdmiraltyOrder order = Ours.FirstOrDefault(o => o.Id == job.OrderId && o.Kind == OrderKind.SealInsertion && o.Status == OrderStatus.Active);
            if (order == null)
                return;
            string place = _state.Base(order.BaseId)?.name ?? "the coast";
            List<BattleUnit> boats = plan.Units.Where(u => job.Boats.Contains(u.Tag)).ToList();
            bool afloat = boats.Count == 0 ? _state.TaskForces.Any(t => t.Id == job.TaskForceId) : boats.Any(u => !destroyed.Contains(u.Tag));
            order.SealBy = (boats.FirstOrDefault(u => !destroyed.Contains(u.Tag)) ?? boats.FirstOrDefault())?.Hull?.Name
                           ?? _state.TaskForces.FirstOrDefault(t => t.Id == job.TaskForceId)?.Name ?? "Our boat";
            // ((1.0.1) The team's raft lost on its way in (BattleSession.Seal): failed, as a boat lost before they went.)
            if (job.TeamAway && job.TeamLost)
                End(order, OrderStatus.Failed, why: $"The {order.SealTeam}'s raft was lost off {place} before it reached the beach.");
            // ((1.0.1 seal) The battle left with the raft still on its way in: the team never landed, failed as a raft lost; (the SEAL
            // order fails) the boat sunk after the team left, which ends the battle, too: its paper says so.)
            else if (job.TeamAway && job.RaftUnderway)
                End(order, OrderStatus.Failed, why: afloat
                    ? $"The battle off {place} ended with the {order.SealTeam}'s raft still on its way in: the team never landed."
                    : $"{order.SealBy} was lost off {place}, which ended the battle with the {order.SealTeam}'s raft still on its way in: the team never landed.");
            else if (job.TeamAway)
            {
                order.Progress = 1;
                order.SealPart = !afloat;
                if (order.SealPart)
                {
                    order.RewardPoints = order.RewardRenown = 0;
                    // (A planned one: its operation's bonus neither; EndOperation leaves war will and Career points alone for it: SealPartOf.)
                    if (_state.Operations.FirstOrDefault(o => o.Id == order.OperationId) is AdmiraltyOperation operation)
                        operation.BonusPoints = operation.BonusRenown = 0;
                }
                if (order.SiteName != null)
                    order.StrikeResult = LandSites.Apply(_state, _catalog, order, LandWar, Corps, Strikes?.Struck);
                SealReconStarts(order);
                End(order, OrderStatus.Completed, why: SealDoneWhy(order));
            }
            else if (job.Blown)
                End(order, OrderStatus.Failed, why: $"The run in off {place} was blown: the enemy found {order.SealBy} before the team could go.");
            else if (!afloat)
                End(order, OrderStatus.Failed, why: $"{order.SealBy} was lost off {place} before the team could go.");
            else
            {
                order.SealStoodOff = true;
                _state.Tell(order.SideId, $"The {order.SealTeam} did not go: the order off {place} stays open until {TimeText.At(order.Deadline)}.", MessageKind.Admiralty, MessageLevel.Notice, order.Area);
            }
        }

        // Whether `operation` is a planned insertion carried out in part (the team away, the boat lost): no pay, no war will, no Career points.
        private bool SealPartOf(AdmiraltyOperation operation) =>
            operation.Template == OperationTemplate.SealInsertion && PhasesOf(operation).Any(p => p.Kind == OrderKind.SealInsertion && p.SealPart && p.Status == OrderStatus.Completed);

        // Its paper's RESULT: who put them ashore, whether she got out, until when they watch, what the target came to.
        private string SealDoneWhy(AdmiraltyOrder order)
        {
            string place = _state.Base(order.BaseId)?.name ?? "the coast", until = TimeText.At(_state.Seal.ReconOrderId == order.Id ? _state.Seal.ReconUntil : _state.Now.AddDays(SealReconDays));
            string did = order.StrikeResult != null ? $" {Cap(order.StrikeResult)}." : "";
            return order.SealPart
                ? $"The {order.SealTeam} went ashore off {place}, but {order.SealBy} was lost getting out. The team watches for {SealReconDays:0} days, until {until}.{did}"
                : $"{order.SealBy ?? "Our boat"} put the {order.SealTeam} ashore off {place} and got out. For {SealReconDays:0} days they watch everything ashore within {SealReconNm:0} nm, until {until}.{did}";
        }

        // Its message as it ends carried out (End).
        private string SealDoneLine(AdmiraltyOrder order, bool career, string earned)
        {
            string place = _state.Base(order.BaseId)?.name ?? "the coast";
            string did = order.StrikeResult != null ? $" {Cap(order.StrikeResult)}." : "";
            if (order.SealPart)
                return $"{Cap(order.SealTeam)} ashore off {place}, but {order.SealBy} was lost. They watch for {SealReconDays:0} days.{did} No pay.";
            return career ? $"{Cap(order.SealTeam)} ashore off {place}, and {order.SealBy} got out.{did}{earned}"
                : $"{Cap(order.SealTeam)} ashore off {place}, and {order.SealBy} got out. +{order.RewardPoints} points, +{order.RewardRenown} renown.{did}";
        }

        // --- The team ashore --------------------------------------------------------------------------------------------------------------------------

        private void SealReconStarts(AdmiraltyOrder order)
        {
            SealState seal = _state.Seal;
            seal.ReconAt = order.SealRing;
            seal.ReconUntil = _state.Now.AddDays(SealReconDays);
            seal.ReconTeam = order.SealTeam;
            seal.ReconBaseId = order.BaseId;
            seal.ReconOrderId = order.Id;
            seal.ReconEndTold = false;
        }

        // Whether `sideId`'s team ashore is watching now (the player's side's only).
        internal static bool SealReconOn(CampaignState state, string sideId) =>
            state.Seal != null && state.Seal.ReconOrderId != 0 && state.Now < state.Seal.ReconUntil && state.IsPlayerSide(sideId);

        // ((Rework G8) The watch on the map: its circle's centre (the spot), the plate's two lines on its north point ("SEAL team ashore" / "watching
        // until 20 Oct 02:10Z"), the order that put the team ashore and the watch's end; null while no team of the player's side watches.)
        internal (GeoPoint At, string Title, string Line, int OrderId, DateTime Until)? SealWatch()
        {
            SealState seal = _state.Seal;
            if (!SealReconOn(_state, _state.PlayerSideId))
                return null;
            return (seal.ReconAt, $"{Cap(seal.ReconTeam ?? "team")} ashore", $"watching until {TimeText.At(seal.ReconUntil)}", seal.ReconOrderId, seal.ReconUntil);
        }

        // (Detection.RecceOf) The team's watch as a reconnaissance circle: the land under it clear of fog and its divisions known (FrontFog, FogCover, FrontCounters, FrontCorps).
        // Not a sensor: the ships at sea under it stay in the ordinary fog (Detection.Sensors never reads this).
        internal static IEnumerable<(GeoPoint At, double Nm)> SealRecce(CampaignState state, string sideId)
        {
            if (SealReconOn(state, sideId))
                yield return (state.Seal.ReconAt, SealReconNm);
        }

        // (The watch) The team's watch over: told once; what it saw stands as last seen (Invasions' sightings are kept until a base changes hands).
        private void SealReconOver()
        {
            SealState seal = _state.Seal;
            if (seal.ReconOrderId == 0 || seal.ReconEndTold || _state.Now < seal.ReconUntil)
                return;
            seal.ReconEndTold = true;
            _state.Tell(_state.PlayerSideId, $"The {seal.ReconTeam} off {_state.Base(seal.ReconBaseId)?.name ?? "the coast"} has gone quiet: what they saw stands as last seen.", MessageKind.Admiralty, MessageLevel.Routine, seal.ReconAt);
        }

        // --- The planner --------------------------------------------------------------------------------------------------------------------------------

        // The enemy places with a ring surveyed off them (never surveyed here) that a boat of his reaches in time, none another order's.
        internal List<Multiplayer.SharedPlanning.Coast> SharedCoasts;

        // Surveyed and currently reachable choices only. Build the search
        // context once for this list, without calculating a tactical route.
        internal List<Multiplayer.SharedPlanning.Coast> InsertionChoices()
        {
            var result = new List<Multiplayer.SharedPlanning.Coast>();
            if (!SealAvailable) return result;
            SiteSearch search = null;
            string side = _state.PlayerSideId;
            foreach (var t in PlanTargets(OperationTemplate.SealInsertion))
            {
                var site = SealTarget(side, _state.Base(t.BaseId), search ??= SealSearch(side));
                if (site == null && SealNeedsATarget) continue;
                result.Add(new Multiplayer.SharedPlanning.Coast { Base = t.BaseId, Ring = t.At,
                    Name = site?.Name, Type = site?.Type, Effect = site?.Effect, Kind = site?.Kind ?? default });
            }
            return result;
        }

        private IEnumerable<PlanTarget> SealPlanTargets(string side)
        {
            if (!SealAvailable)
                yield break;
            if (SharedFleet != null)
            {
                if (SharedCoasts != null)
                    foreach (var item in SharedCoasts)
                        if (_state.Base(item.Base) is BaseDefinition place && _state.OwnerOf(item.Base) is string owner &&
                            owner != side && !Ordered(0, item.Base))
                            yield return new PlanTarget { Key = "seal:" + place.id, Name = place.name,
                                At = item.Ring, BaseId = place.id };
                yield break;
            }
            var places = new HashSet<string>(StringComparer.Ordinal);
            foreach (BaseDefinition b in _state.Definition.bases.Where(x => _state.OwnerOf(x.id) is string owner && owner != side).OrderBy(x => _state.Definition.ColocatedPort(x) != null ? 1 : 0).ThenBy(x => x.id, StringComparer.Ordinal))
            {
                if (!places.Add(LandSites.PlaceKey(_state, b)) || Ordered(0, b.id) || !(SpotOf(b, false) is SealSpot spot) || spot.None)
                    continue;
                var scratch = new AdmiraltyOrder { Kind = OrderKind.SealInsertion, SideId = side, Area = spot.Ring, AreaNm = SealStartNm, DurationHours = SealDays * 24 };
                if (SealReach(scratch).Count > 0)
                    yield return new PlanTarget { Key = $"seal:{b.id}", Name = b.name, At = spot.Ring, BaseId = b.id };
            }
        }

        // The planned one: one phase, the staff's target there; the one-phase bonus as a land strike's (it pays). Null: no ring known off it, or nothing there to hit.
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? PlannedSeal(BaseDefinition port)
        {
            if (port == null) return null;
            string side = _state.PlayerSideId;
            if (SharedFleet != null)
            {
                var shown = SharedCoasts?.FirstOrDefault(c => c.Base == port.id);
                if (shown == null) return null;
                var site = shown.Name == null ? null : new LandSitePlace
                    { Name = shown.Name, Type = shown.Type, Effect = shown.Effect, Kind = shown.Kind };
                var preview = SealOrder(side, port, new SealSpot { Ring = shown.Ring }, site, null, null, preview: true);
                return OnePhase(Lower(preview.Title), Lowered(preview));
            }
            if (!(SpotOf(port, false) is SealSpot spot) || spot.None) return null;
            LandSitePlace target = SealTarget(side, port);
            if (target == null && SealNeedsATarget)
                return null;
            AdmiraltyOrder order = SealOrder(side, port, spot, target, null, null);
            return OnePhase(Lower(order.Title), Lowered(order));
        }

        // Why a planned one can't be issued now for its own rule (null: it can).
        // (Also the planner tile's "not now" tooltip.)
        internal string SealPlanRefused() => SealAvailable ? null : $"{SealNotNow} The next not before {TimeText.At(_state.Seal.NextOffer > _state.Now ? _state.Seal.NextOffer : _state.Now, _state.Now)}.";
    }
}
