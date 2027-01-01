using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N4: the AI reacts) The AI's lane watch (AI/CommanderLanes: covers under
// 50 % let go at 70 % with the threat gone, hunters under 30 %, escorts raised when a lane stays cut, within a share of its income, one
// lane a trunk, reroutes), its barriers on the enemy's trunks and its submarines' wish from his lanes; the player's Cover lane order
// (Missions.CoverLane, Lanes.OnStation); the Admiralty's Cover lane and interdictions in tonnes on the lanes (AdmiraltyLanes), the convoy
// run as a named convoy; the save of what is new.
internal static class LaneWatchTests
{
    private static NavGrid _nav;

    // East Asia 1985 (blue the player, red the AI) with the tests' plain catalogue, the fog off, no aircraft and no group at sea, the lanes
    // weighed once (every red lane secure or contested by blue's airfields only) and the attrition's clock set; red plans only when asked.
    // ((Rework P2/P3) `gameMaster` false: the commander's own rules, no game master. With no group at sea red's opening is
    // settled and it takes over at the first plan, where only a whole ASW group or a hunter goes after a boat (Commander.SubHunter): the plain
    // catalogue's groups match no such template.)
    // ((1.0.1, game master takeover, package 1) The tests of the old commander's lane covers and submarine barriers (CoverSegment, PatrolLanes),
    // which the game master's own round never gives, ask for `gameMaster` false: the old round, as a side the game master does not own.)
    private static CampaignSim Fixture(bool fog = false, bool gameMaster = true)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = fog;
        definition.ai.gameMaster = gameMaster;
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _nav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Now = sim.State.Now.Date.AddDays(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        SideAiState red = sim.AI.Memory("red");
        red.NextPlan = DateTime.MaxValue;
        red.NextReact = DateTime.MaxValue;
        red.Tasks.Clear();
        sim.State.Points["red"] = 1000;
        return sim;
    }

    // Red plans now (one round, its tasks run once).
    private static void Plan(CampaignSim sim)
    {
        SideAiState red = sim.AI.Memory("red");
        red.NextPlan = sim.State.Now;
        sim.AI.Update();
        red.NextPlan = DateTime.MaxValue;
    }

    private static void Set(CampaignSim sim, LaneSegment segment, double quality) => sim.Lanes.StateOf(segment).Quality = quality;

    // A segment of a side's that is its lane's alone (no trunk), on a lane every other segment of which is secure, with a group of the side
    // in port within `nm` that a lane watch could send (two ships or more, an ASW ship among them when `asw`); and its lane.
    // `farNm`: its middle at least that far from the side's bases (beyond the hunts near its bases, Commander.HuntNm).
    private static (LaneSegment Segment, SupplyLane Lane) Lone(CampaignSim sim, string side = "red", double nm = 600, bool asw = false, double farNm = 0)
    {
        List<GeoPoint> bases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == side).Select(b => sim.State.Position(b)).ToList();
        foreach (SupplyLane lane in sim.Lanes.Network.LanesOf(side).OrderBy(l => l.Key, StringComparer.Ordinal))
            foreach (LaneSegment segment in lane.Segments.Where(s => !s.Shared && s.LengthNm >= 40))
            {
                if (lane.Segments.Any(s => s != segment && sim.Lanes.StateOf(s).Quality < Lanes.SecureAt) || bases.Min(p => GeoPoint.DistanceNm(p, segment.Mid)) < farNm)
                    continue;
                if (sim.State.TaskForces.Any(t => t.SideId == side && !t.AtSea && t.Convoy == null && t.Ships.Count >= 2 && sim.Lanes.Warship(t)
                                                  && (!asw || t.Ships.Any(s => sim.Catalog.Ship(s.UnitIni).HasRole("ASW")))
                                                  && GeoPoint.DistanceNm(t.Position, segment.Mid) <= nm))
                    return (segment, lane);
            }
        throw new Exception($"no lone {side} segment with a group near");
    }

    private static TaskForce Group(CampaignSim sim, GeoPoint at, string side, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Test group {sim.State.TaskForces.Count}", SideId = side, Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 };
            Logistics.Fill(hull, sim.Catalog.Ship(unit));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    // --- The AI's lane watch -------------------------------------------------------------------------------

    // Under 50 % a red warship group covers the segment (a CoverLaneTask, its Cover lane mission on it); between 50 and 70 % it stays; at
    // 70 % with no threat known there it is let go; that segment isn't covered again under 50 % within the respite, but is once cut.
    public static void AiCoversAWeakSegmentWithHysteresis()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, lane) = Lone(sim);
        Set(sim, segment, 60);
        Plan(sim);
        Assert.True(!red.Tasks.OfType<CoverLaneTask>().Any(), "60 %: no cover");
        Set(sim, segment, 40);
        Plan(sim);
        CoverLaneTask cover = red.Tasks.OfType<CoverLaneTask>().SingleOrDefault(c => c.SegmentId == segment.Id);
        Assert.True(cover != null, $"40 %: a cover on {segment.Id} ({string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)))})");
        TaskForce group = sim.State.TaskForces.First(t => t.Id == cover.MoverId);
        Assert.True(group.AtSea && group.Mission?.Kind == MissionKind.CoverLane && group.Mission.SegmentId == segment.Id && sim.Lanes.Warship(group),
                    $"{group.Name} out on a Cover lane order ({group.Mission?.Kind})");
        Set(sim, segment, 65);
        Plan(sim);
        Assert.True(red.Tasks.Contains(cover) && !cover.Released, "65 %: still covered (let go only at 70 %)");
        Set(sim, segment, 75);
        Plan(sim);
        Assert.True(!red.Tasks.Contains(cover) && group.Mission?.Kind != MissionKind.CoverLane && red.CoverReleased.ContainsKey(segment.Id),
                    $"75 %, no threat: let go ({red.TaskOf(group.Id)?.Describe(sim.State)})");
        Set(sim, segment, 45);
        Plan(sim);
        Assert.True(!red.Tasks.OfType<CoverLaneTask>().Any(c => c.SegmentId == segment.Id), "45 % within the respite: not covered again");
        Set(sim, segment, 25);
        Plan(sim);
        Assert.True(red.Tasks.OfType<CoverLaneTask>().Any(c => c.SegmentId == segment.Id), "25 %: cut, covered again");
        Console.WriteLine($"    {group.Name} covered {Missions.LaneName(segment)}");
    }

    // A threat known there keeps the cover on at 70 % and more; at most MaxLaneCovers at once.
    public static void AiCoverStaysWhileTheThreatIsKnownAndIsCapped()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, _) = Lone(sim);
        Set(sim, segment, 40);
        Plan(sim);
        CoverLaneTask cover = red.Tasks.OfType<CoverLaneTask>().Single();
        Group(sim, segment.Mid, "blue", "usn_ssn_test");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(sim.Lanes.StateOf(segment).Causes.Any(c => c.Kind == LaneCauseKind.Submarine), "the submarine weighed");
        Set(sim, segment, 90);
        Plan(sim);
        Assert.True(red.Tasks.Contains(cover) && !cover.Released, "90 % with a submarine known there: still covered");

        CampaignSim many = Fixture(gameMaster: false);
        List<LaneSegment> weak = many.Lanes.Network.SegmentsOf("red").Where(s => !s.Shared).Take(8).ToList();
        foreach (LaneSegment s in weak)
            Set(many, s, 40);
        Plan(many);
        int covers = many.AI.Memory("red").Tasks.OfType<CoverLaneTask>().Count();
        Assert.True(covers > 0 && covers <= Commander.MaxLaneCovers, $"{covers} covers for {weak.Count} weak segments (at most {Commander.MaxLaneCovers})");
    }

    // Under 30 % the threats it knows there are hunted: a blue submarine seen in the corridor, by an ASW group (the player's boats: ships only).
    public static void AiHuntsAKnownRaiderUnder30()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, _) = Lone(sim, asw: true, farNm: Commander.HuntNm + 10);
        TaskForce boat = Group(sim, segment.Mid, "blue", "usn_ssn_test");
        Set(sim, segment, 20);
        Plan(sim);
        InterceptTask hunt = red.Tasks.OfType<InterceptTask>().SingleOrDefault(i => i.Why == Commander.LaneHuntWhy);
        Assert.True(hunt != null && hunt.TargetId == boat.Id, $"20 %: the boat hunted ({string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)))})");
        TaskForce hunter = sim.State.TaskForces.First(t => t.Id == hunt.MoverId);
        Assert.True(hunter.Ships.Any(s => sim.Catalog.Ship(s.UnitIni).HasRole("ASW")), "by an ASW group");
        Assert.True(red.Tasks.Count(t => t is InterceptTask { Why: Commander.LaneHuntWhy }) <= Commander.MaxLaneHunters, "within the cap");
    }

    // Cut for CutHours (rerouting not possible here: its respite), the lane's escorts go up a step at the same cost as the player's, one a
    // day; with too few points, none; secure StandDownHours, a step down. On a trunk only one of its lanes pays.
    // ((1.0.1, game master takeover, package 6, row 47) These are the paid rules of a side the game master does not own (`gameMaster` false); on
    // one it owns: Light after CutHours, nothing paid, never Strong, None after StandDownHours secure (the end of the test).)
    public static void AiRaisesEscortsWhenALaneStaysCut()
    {
        AiRaisesEscortsPaid();
        CampaignSim owned = Fixture();
        var (segment, lane) = Lone(owned);
        int paid = 0;
        owned.Attrition.Paid += (side, points) => paid += side == "red" ? points : 0;
        Set(owned, segment, 20);
        Plan(owned);
        owned.AI.Memory("red").LaneWatch[lane.Key].Rerouted = owned.State.Now;
        owned.State.Now = owned.State.Now.AddHours(Commander.CutHours + 1);
        Plan(owned);
        Assert.True(owned.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Light && paid == 0, $"owned: Light after {Commander.CutHours} h, free ({owned.Attrition.GetEscortLevel(lane.Key)}, {paid} paid)");
        owned.State.Now = owned.State.Now.AddHours(Commander.EscortEveryHours + 1);
        Plan(owned);
        Assert.True(owned.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Light, $"owned: never Strong ({owned.Attrition.GetEscortLevel(lane.Key)})");
        Set(owned, segment, 100);
        Plan(owned);
        owned.State.Now = owned.State.Now.AddHours(Commander.StandDownHours + 1);
        Plan(owned);
        Assert.True(owned.Attrition.GetEscortLevel(lane.Key) == EscortLevel.None, $"owned: secure {Commander.StandDownHours} h, stood down ({owned.Attrition.GetEscortLevel(lane.Key)})");
    }

    private static void AiRaisesEscortsPaid()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, lane) = Lone(sim);
        int paid = 0;
        sim.Attrition.Paid += (side, points) => paid += side == "red" ? points : 0;
        Set(sim, segment, 20);
        Plan(sim);
        red.LaneWatch[lane.Key].Rerouted = sim.State.Now;
        Assert.True(sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.None, "not yet: cut since now");
        sim.State.Now = sim.State.Now.AddHours(Commander.CutHours + 1);
        Plan(sim);
        Assert.True(sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Light && paid == LaneAttrition.LightCost, $"Light after {Commander.CutHours} h ({sim.Attrition.GetEscortLevel(lane.Key)}, {paid} paid)");
        sim.State.Now = sim.State.Now.AddHours(2);
        Plan(sim);
        Assert.True(sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Light, "one change a day");
        sim.State.Now = sim.State.Now.AddHours(Commander.EscortEveryHours);
        Plan(sim);
        Assert.True(sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Strong, "Strong a day later");
        Assert.True(sim.Attrition.DailyCostOf("red") <= sim.AI.Commander.EscortBudget("red"), $"within its budget ({sim.Attrition.DailyCostOf("red")} of {sim.AI.Commander.EscortBudget("red")})");
        Set(sim, segment, 100);
        Plan(sim);
        sim.State.Now = sim.State.Now.AddHours(Commander.StandDownHours + 1);
        Plan(sim);
        Assert.True(sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.Light, $"secure {Commander.StandDownHours} h: a step down ({sim.Attrition.GetEscortLevel(lane.Key)})");

        CampaignSim poor = Fixture(gameMaster: false);
        var (cut, poorLane) = Lone(poor);
        poor.State.Points["red"] = 1;
        Set(poor, cut, 20);
        Plan(poor);
        poor.AI.Memory("red").LaneWatch[poorLane.Key].Rerouted = poor.State.Now;
        poor.State.Now = poor.State.Now.AddHours(Commander.CutHours + 1);
        Plan(poor);
        Assert.True(poor.Attrition.GetEscortLevel(poorLane.Key) == EscortLevel.None, "with 1 point: none");

        CampaignSim trunk = Fixture(gameMaster: false);
        LaneSegment shared = trunk.Lanes.Network.SegmentsOf("red").Where(s => s.Shared).OrderByDescending(s => s.Lanes.Count).ThenBy(s => s.Id, StringComparer.Ordinal).First();
        Set(trunk, shared, 20);
        Plan(trunk);
        foreach (SupplyLane l in shared.Lanes)
            trunk.AI.Memory("red").LaneWatch[l.Key].Rerouted = trunk.State.Now;
        trunk.State.Now = trunk.State.Now.AddHours(Commander.CutHours + 1);
        Plan(trunk);
        int raised = shared.Lanes.Count(l => trunk.Attrition.GetEscortLevel(l.Key) != EscortLevel.None);
        Assert.True(raised == 1 && LaneAttrition.LevelOf(trunk.State, shared) == EscortLevel.Light, $"a trunk of {shared.Lanes.Count} lanes: one pays ({raised})");
    }

    // Cut for CutHours with another depot of its side able to supply the base by a clearer way: the base is supplied from it (its source,
    // as the player's choice), and the lanes are drawn from it at the next hour.
    public static void AiReroutesACutLane()
    {
        CampaignSim sim = Fixture();
        SideAiState red = sim.AI.Memory("red");
        List<BaseDefinition> depots = sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "red").ToList();
        foreach (SupplyLane lane in sim.Lanes.Network.LanesOf("red").Where(l => !l.TopUp).OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            LaneSegment first = lane.Segments.FirstOrDefault(s => !s.Shared);
            BaseDefinition to = sim.State.Base(lane.ToId);
            if (first == null || !depots.Any(d => d.id != lane.FromId && d.id != to.id
                                                && sim.Nav.FindPath(sim.State.Position(d), sim.State.Position(to)) is List<GeoPoint> route
                                                && NavGrid.LengthNm(route) <= Commander.RerouteLengthShare * Math.Max(lane.LengthNm, Commander.MinLaneNm)))
                continue;
            Set(sim, first, 10);
            red.LaneWatch[lane.Key] = new LaneWatchRecord { CutSince = sim.State.Now.AddHours(-Commander.CutHours - 1) };
            Plan(sim);
            if (!sim.State.SupplySources.TryGetValue(to.id, out string from))
            {
                Set(sim, first, 100);
                red.LaneWatch.Clear();
                continue;
            }
            Assert.True(from != lane.FromId && sim.State.IsDepot(sim.State.Base(from)) && Supply.SourceOf(sim.State, to).id == from,
                        $"{to.name} supplied from {from} (was {lane.FromId})");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains($"{to.name} is supplied from")), "told");
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Lanes.Update();
            Assert.True(sim.Lanes.Network.Lane(from + ">" + to.id) != null && sim.Lanes.Network.Lane(lane.Key) == null, "the lanes drawn from it");
            // (Not again within the respite.)
            Assert.True(red.LaneWatch[from + ">" + to.id].Rerouted != default, "its respite");
            Console.WriteLine($"    {lane.Name} cut: {to.name} supplied from {sim.State.Base(from).name}");
            return;
        }
        throw new Exception("no red lane could be rerouted");
    }

    // A base taken drops its old holder's choice of source (the AI's or the player's).
    public static void ACaptureDropsTheChosenSource()
    {
        CampaignSim sim = Fixture();
        SupplyLane lane = sim.Lanes.Network.LanesOf("red").First(l => !l.TopUp);
        sim.State.SupplySources[lane.ToId] = lane.FromId;
        sim.Supply.OnCaptured(sim.State.Base(lane.ToId), "blue");
        Assert.True(!sim.State.SupplySources.ContainsKey(lane.ToId), "dropped");
    }

    // --- On the enemy's lanes -------------------------------------------------------------------------------

    // Its submarines' barriers on the enemy's lane segments (EnemyTrunks): a new boat at Vladivostok takes a blue segment, its barrier
    // across it, clear of blue's bases.
    public static void AiBarriersAreOnEnemyTrunks()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        // (No standing patrols: their boats were at sea, gone with the fixture's groups at sea, and the new boats would refill them first.)
        sim.State.Definition.patrols.Clear();
        foreach (int i in Enumerable.Range(0, 4))
        {
            TaskForce boat = Group(sim, sim.State.Position(sim.State.Base("vladivostok")), "red", "wp_ssn_test");
            boat.PortId = "vladivostok";
            boat.Name = $"Test boat {i}";
        }
        Plan(sim);
        List<LaneTask> barriers = red.Tasks.OfType<LaneTask>().Where(l => l.Kind == null).ToList();
        Assert.True(barriers.Count > 0, $"on a lane ({string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)))})");
        List<GeoPoint> blue = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue").Select(b => sim.State.Position(b)).ToList();
        foreach (LaneTask barrier in barriers)
        {
            LaneSegment segment = sim.Lanes.Network.Segment(barrier.Lane);
            Assert.True(segment != null && segment.SideId == "blue" && segment.DistanceNm(barrier.Center) <= 1, $"{barrier.Lane}: a blue segment, its barrier on it");
            Assert.True(blue.Min(p => GeoPoint.DistanceNm(p, barrier.Center)) >= Commander.LaneClearNm, "clear of blue's bases");
            Console.WriteLine($"    {sim.State.TaskForces.First(t => t.Id == barrier.MoverId).Name} on {barrier.Lane} ({segment.Lanes.Count} lane{(segment.Lanes.Count == 1 ? "" : "s")})");
        }
    }

    // Its own shipping sunk on its lanes lately weighs on its ways (RouteDanger), LossThreat each.
    public static void RouteDangerCountsLaneLosses()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Lone(sim);
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Catalog = sim.Catalog, Enemies = side => sim.AI.View(side).Enemies };
        var way = new List<GeoPoint> { segment.Points[0], segment.Points[segment.Points.Count - 1] };
        double before = RouteDanger.Threat(context, "red", way);
        sim.Lanes.RecordSinking("red", segment.Mid, sim.State.Now, merchants: 0, tonnes: 1000, attack: 0.5);
        sim.Lanes.RecordSinking("red", segment.Mid, sim.State.Now, merchants: 2, tonnes: 3000);
        double after = RouteDanger.Threat(context, "red", way);
        Assert.True(Math.Abs(after - before - RouteDanger.LossThreat * 1.5) < 1e-9, $"an attack by its success, a battle's merchants as one ({before:0.##} -> {after:0.##})");
        sim.State.Now = sim.State.Now.AddHours(RouteDanger.LossHours + 1);
        Assert.True(Math.Abs(RouteDanger.Threat(context, "red", way) - before) < 1e-9, "forgotten after LossHours");
    }

    // --- The player's Cover lane order -----------------------------------------------------------------------

    // A warship group ordered to cover one of our segments sails there and on station the segment counts it: a submarine's threat cancelled
    // (up to 50), the quality drifting up 4 points an hour; a new course ends it and the cover with it. Submarines, an enemy segment: refused.
    public static void PlayerCoverLaneOrder()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Lone(sim, "blue", nm: 5000);
        Group(sim, segment.Mid, "red", "wp_ssn_test");
        TaskForce group = Group(sim, GeoPoint.Offset(segment.Mid, 0, 20), "blue", "usn_ff_knox", "usn_dd_test");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        LaneSegmentState record = sim.Lanes.StateOf(segment);
        Assert.True(record.Causes.Any(c => c.Kind == LaneCauseKind.Submarine) && !record.Causes.Any(c => c.Kind == LaneCauseKind.Cover), "the submarine, no cover yet");
        Assert.True(sim.Missions.CoverLane(group, segment.Id) == null && group.Mission?.Kind == MissionKind.CoverLane && group.Mission.SegmentId == segment.Id && group.Route.Count > 0,
                    "under way, along the segment");
        Assert.True(sim.Missions.Describe(group).StartsWith("covering the "), sim.Missions.Describe(group));
        Assert.True(sim.Lanes.OnStation(group) && sim.Lanes.CoveredBy(segment.Id) == group, "on station: in the corridor");
        record.Quality = 50;
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        LaneCause cover = record.Causes.SingleOrDefault(c => c.Kind == LaneCauseKind.Cover);
        double threat = -record.Causes.Where(c => c.Points < 0).Sum(c => c.Points);
        Assert.True(cover != null && Math.Abs(cover.Points - Math.Min(Lanes.CoverCancels, threat)) < 1e-9 && cover.Text.Contains(group.Name)
                    && Math.Abs(record.Target - Math.Min(100, 100 - threat + Lanes.GroupProtection + cover.Points)) < 1e-9,
                    $"the cover: {cover?.Text} {cover?.Points}, target {record.Target}");
        Assert.True(Math.Abs(record.Quality - (50 + Lanes.DriftPerHour)) < 1e-9, $"felt slowly: {record.Quality}");
        sim.Missions.Course(group, GeoPoint.Offset(segment.Mid, 90, 400), append: false);
        Assert.True(group.Mission == null && sim.Lanes.CoveredBy(segment.Id) == null, "a new course ends it");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        Assert.True(!record.Causes.Any(c => c.Kind == LaneCauseKind.Cover), "no cover any more");

        TaskForce boat = Group(sim, segment.Mid, "blue", "usn_ssn_test");
        Assert.True(sim.Missions.CoverLane(boat, segment.Id) != null, "a submarine: refused");
        LaneSegment theirs = sim.Lanes.Network.SegmentsOf("red").First();
        Assert.True(sim.Missions.CoverLane(group, theirs.Id) != null, "an enemy segment: refused");
        Assert.True(Lanes.PatrolAircraft(sim.Catalog, "usn_p-3c") && !Lanes.PatrolAircraft(sim.Catalog, "usn_f-14a") && !Lanes.PatrolAircraft(sim.Catalog, "usn_sh-60b"),
                    "patrol aircraft: the P-3, not a fighter nor a helicopter");
    }

    // The group's order follows its water when the network is drawn again with other ids (the lanes' records carried by water).
    public static void CoverFollowsItsWaterOnARebuild()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Lone(sim, "blue", nm: 5000);
        TaskForce group = Group(sim, segment.Mid, "blue", "usn_ff_knox", "usn_dd_test");
        sim.Missions.CoverLane(group, segment.Id);
        sim.Lanes.Rebuild();
        Assert.True(sim.Lanes.Network.Segment(group.Mission.SegmentId) != null && GeoPoint.DistanceNm(sim.Lanes.Network.Segment(group.Mission.SegmentId).Mid, segment.Mid) <= Lanes.CarryNm,
                    "on the same water");
    }

    // (Audit L47) An order on a segment that is kept as it is stays on it when a new segment laid within CarryNm of it takes its quality
    // (the new one carries the kept record's water, it doesn't take its orders). The new segment made by dropping a neighbour's record, the
    // kept one's record moved halfway toward it so it is the nearest record to the new segment's middle (and still within CarryNm of its own).
    public static void AnOrderOnAKeptSegmentStaysPut()
    {
        CampaignSim sim = Fixture();
        List<LaneSegment> segments = sim.Lanes.Network.SegmentsOf("blue").ToList();
        List<LaneSegment> order = sim.Lanes.Network.Segments.ToList();
        foreach (LaneSegment kept in segments)
            foreach (LaneSegment laid in segments.Where(s => s != kept && order.IndexOf(s) < order.IndexOf(kept)))
            {
                double nm = GeoPoint.DistanceNm(kept.Mid, laid.Mid);
                if (nm > 1.9 * Lanes.CarryNm || nm < 1)
                    continue;
                GeoPoint halfway = GeoPoint.Offset(kept.Mid, GeoPoint.BearingDeg(kept.Mid, laid.Mid), nm / 2);
                LaneSegmentState nearest = sim.State.SeaLanes.Segments.Where(r => r.SideId == "blue" && r.Id != laid.Id && r.Id != kept.Id)
                    .OrderBy(r => GeoPoint.DistanceNm(r.Mid, laid.Mid)).FirstOrDefault();
                if (nearest != null && GeoPoint.DistanceNm(nearest.Mid, laid.Mid) <= GeoPoint.DistanceNm(halfway, laid.Mid) + 0.5)
                    continue;
                TaskForce group = Group(sim, kept.Mid, "blue", "usn_ff_knox", "usn_dd_test");
                Assert.True(sim.Missions.CoverLane(group, kept.Id) == null, "the cover ordered");
                sim.Lanes.StateOf(kept).Mid = halfway;
                sim.State.SeaLanes.Segments.RemoveAll(r => r.Id == laid.Id);
                sim.Lanes.Rebuild();
                Assert.True(sim.State.SeaLanes.Segments.Any(r => r.Id == laid.Id), $"{laid.Id} laid anew");
                Assert.True(group.Mission?.SegmentId == kept.Id, $"the order stays on {kept.Id}, kept ({group.Mission?.SegmentId})");
                return;
            }
        throw new Exception("no pair of blue segments to test with");
    }

    // --- The Admiralty --------------------------------------------------------------------------------------

    // What the AI and the Admiralty read is the saved threat, not the causes a load weighs again: a cover task stays on it, an offer names it.
    public static void AiCoverReadsTheKnownThreat()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, _) = Lone(sim);
        Set(sim, segment, 40);
        Plan(sim);
        CoverLaneTask cover = red.Tasks.OfType<CoverLaneTask>().Single();
        LaneSegmentState record = sim.Lanes.StateOf(segment);
        record.Causes.Clear();
        record.SubmarineKnown = true;
        Set(sim, segment, 90);
        Plan(sim);
        Assert.True(red.Tasks.Contains(cover) && !red.CoverReleased.ContainsKey(segment.Id), "kept on by the saved threat, whatever the causes say");
    }

    public static void AdmiraltyReadsTheKnownThreat()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        var (segment, _) = Lone(sim, "blue", nm: 5000);
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        LaneSegmentState record = sim.Lanes.StateOf(segment);
        record.Quality = 40;
        record.Causes.Clear();
        record.SubmarineKnown = true;
        foreach (LaneSegment other in sim.Lanes.Network.SegmentsOf("blue").Where(s => s != segment && sim.Lanes.StateOf(s).Quality < Admiralty.CoverBelow))
            sim.Lanes.StateOf(other).Quality = 80;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.CoverLane);
        Assert.True(order != null && order.SegmentId == segment.Id, "offered on the saved threat");
        Assert.True(order.Briefing.Contains("submarine"), order.Briefing);
    }

    // One of our segments under 50 % with a submarine known on it: the Admiralty offers Cover lane; accepted, the hours a group of ours
    // covers it count, done after HoldHours.
    public static void AdmiraltyOffersCoverLane()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        var (segment, _) = Lone(sim, "blue", nm: 5000);
        Group(sim, segment.Mid, "red", "wp_ssn_test");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        sim.Lanes.StateOf(segment).Quality = 40;
        foreach (LaneSegment other in sim.Lanes.Network.SegmentsOf("blue").Where(s => s != segment && sim.Lanes.StateOf(s).Quality < Admiralty.CoverBelow))
            sim.Lanes.StateOf(other).Quality = 80;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.CoverLane);
        // (12 h on station within 3 days, 40 points, 30 renown, -10.)
        Assert.True(order != null && order.SegmentId == segment.Id && order.Required == 12 && order.Briefing.Contains("submarine") && order.DurationHours == 72
                    && order.RewardPoints == 40 * Admiralty.RewardMultiplier && order.PenaltyRenown == 10,
                    $"a Cover lane offer ({string.Join(", ", sim.Admiralty.Standing.Select(o => o.Title))})");
        Assert.True(Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive, "defensive");
        sim.Admiralty.Accept(order);
        TaskForce group = Group(sim, segment.Mid, "blue", "usn_ff_knox", "usn_dd_test");
        sim.Missions.CoverLane(group, segment.Id);
        for (int h = 0; h < Admiralty.CoverLaneHours + 1 && order.Status == OrderStatus.Active; h++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            group.Position = segment.Mid;
            sim.Admiralty.Update(1);
        }
        Assert.True(order.Status == OrderStatus.Completed, $"{Admiralty.CoverLaneHours} h covered: done ({order.Status}, {sim.Admiralty.ProgressOf(order)})");
    }

    // A raid on the enemy's lanes into one of his ports, offered on its own while a group of ours can reach one of those lanes:
    // on the lanes, 1 % of his need in tonnes (0.25 % since 1.0.3: Admiralty.LaneRaidShare); with no group of ours, none.
    public static void AdmiraltyOffersALaneRaid()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        AdmiraltyOrder raid = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.Interdict);
        int asked = Math.Max(100, (int)(Math.Round(Admiralty.LaneRaidShare * sim.Flow.NeedOf("red") / 100) * 100));
        Assert.True(raid != null && raid.OnLanes && raid.TargetId == 0 && raid.Title == $"Raid the lanes into {sim.State.Base(raid.BaseId).name}" && raid.Required == asked
                    && sim.Lanes.Network.Lanes.Any(l => l.SideId == "red" && l.ToId == raid.BaseId) && Admiralty.CategoryOf(raid.Kind) == OrderCategory.Offensive,
                    $"a raid on his lanes ({string.Join(", ", sim.Admiralty.Standing.Select(o => $"{o.Title} {o.Required}"))}; {asked} asked)");
        Assert.True(sim.State.NextAdmiraltyOrder > sim.State.Now, "the intelligence orders' spacing");
        Console.WriteLine($"    {raid.Title}: {raid.Briefing}");

        CampaignSim none = Fixture();
        none.Admiralty.IntelChanceScale = 0;
        none.State.TaskForces.RemoveAll(t => t.SideId == "blue");
        none.State.NextAdmiraltyOrder = none.State.Now;
        none.State.NextIntelWatch = none.State.Now;
        none.State.NextOperation = DateTime.MaxValue;
        none.Admiralty.Update(0);
        Assert.True(!none.Admiralty.Standing.Any(o => o.Kind == OrderKind.Interdict), "no group of ours to send: none");
    }

    // --- The raid's wait (1.0: wait 48 h after a raid ends, and a decline holds back all raids) ---

    // The watch now, the intelligence orders' spacing open, as AdmiraltyOffersALaneRaid has it; every other offer it made taken back and the
    // watch run again (the strike turn moves on after an offer), so that only the raid's own rules are seen. The raid on its own offered now,
    // or null.
    private static AdmiraltyOrder RaidWatch(CampaignSim sim)
    {
        for (int i = 0; i < 4; i++)
        {
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            sim.State.NextIntelWatch = sim.State.Now;
            sim.State.NextOperation = DateTime.MaxValue;
            sim.Admiralty.Update(0);
            AdmiraltyOrder raid = sim.State.AdmiraltyOrders.FirstOrDefault(o => Admiralty.LaneRaidAlone(o) && o.Status == OrderStatus.Offered && o.Offered == sim.State.Now);
            if (raid != null)
                return raid;
            sim.State.AdmiraltyOrders.RemoveAll(o => o.Status == OrderStatus.Offered && !Admiralty.LaneRaidAlone(o));
        }
        return null;
    }

    // None while one is open (its offer's 48 h long past); none in the 48 h after it ends (done here); 48 h after, a raid again, the same
    // port's: a port's raid never comes back within 48 h of its end.
    public static void ALaneRaidWaitsAfterTheLastEnds()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        AdmiraltyOrder first = RaidWatch(sim);
        Assert.True(first != null && sim.State.LaneRaidNext.TryGetValue("blue", out DateTime wait) && wait == sim.State.Now.AddHours(Admiralty.LaneRaidWaitHours),
                    $"a raid offered, the wait set at the offer ({first?.Title})");
        Assert.True(sim.Admiralty.Accept(first) == null, "accepted");
        sim.State.Now = sim.State.Now.AddHours(Admiralty.LaneRaidWaitHours + 12);
        Assert.True(RaidWatch(sim) == null && first.Status == OrderStatus.Active, $"none other while one is open ({first.Status})");
        first.Progress = first.Required;
        Assert.True(RaidWatch(sim) == null && first.Status == OrderStatus.Completed, $"done ({first.Status}), and no other at that watch");
        DateTime ended = sim.State.Now;
        Assert.True(sim.State.LaneRaidNext["blue"] == ended.AddHours(Admiralty.LaneRaidWaitHours), "the wait counted from its end");
        sim.State.Now = ended.AddHours(Admiralty.LaneRaidWaitHours - 1);
        Assert.True(RaidWatch(sim) == null, "none 47 h after it ended");
        sim.State.Now = ended.AddHours(Admiralty.LaneRaidWaitHours);
        AdmiraltyOrder again = RaidWatch(sim);
        Assert.True(again != null && again.BaseId == first.BaseId, $"48 h after: a raid again, the same port's ({again?.Title}; {first.Title})");
    }

    // In Theatre Commander a declined raid holds back every raid for 48 h, not only its port's for the 24 h of a refusal (before, the next
    // port's came at the next 12 h slot); one left to lapse starts the wait from its lapse.
    public static void ADeclinedLaneRaidHoldsBackEveryRaid()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        AdmiraltyOrder first = RaidWatch(sim);
        Assert.True(first != null && sim.Admiralty.Decline(first) == null && first.Status == OrderStatus.Declined, "a raid offered and declined");
        DateTime declined = sim.State.Now;
        Assert.True(sim.State.LaneRaidNext["blue"] == declined.AddHours(Admiralty.LaneRaidWaitHours), "a decline is an end: the wait from it");
        sim.State.Now = declined.AddHours(Admiralty.DeclinedMemoryHours + 1);
        Assert.True(RaidWatch(sim) == null, "no raid on any port 25 h after, its port's refusal forgotten");
        sim.State.Now = declined.AddHours(Admiralty.LaneRaidWaitHours);
        AdmiraltyOrder next = RaidWatch(sim);
        Assert.True(next != null, "48 h after: raids again");
        sim.State.Now = next.OfferLapses;
        Assert.True(RaidWatch(sim) == null && next.Status == OrderStatus.Lapsed && sim.State.LaneRaidNext["blue"] == sim.State.Now.AddHours(Admiralty.LaneRaidWaitHours),
                    $"left unanswered, it lapses: the wait from the lapse ({next.Status})");
    }

    // The wait is saved and read back; an older save has none, and a raid comes as before.
    public static void TheLaneRaidWaitSavesAndAnOlderSaveHasNone()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        AdmiraltyOrder first = RaidWatch(sim);
        Assert.True(first != null && sim.Admiralty.Accept(first) == null, "a raid offered and accepted");
        first.Progress = first.Required;
        Assert.True(RaidWatch(sim) == null && first.Status == OrderStatus.Completed, $"done ({first.Status})");
        DateTime wait = sim.State.LaneRaidNext["blue"];
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Raid wait", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.LaneRaidNext.TryGetValue("blue", out DateTime back) && back == wait, $"saved ({refused})");
        CampaignState older = CampaignSave.Read(saved.Replace("\"LaneRaidNext\"", "\"LaneRaidNextGone\""), sim.State.Definition, out _, out string olderRefused);
        Assert.True(older != null && older.LaneRaidNext != null && older.LaneRaidNext.Count == 0, $"an older save: no wait ({olderRefused})");
        var resumed = new CampaignSim(older, sim.Nav, sim.Catalog);
        resumed.Admiralty.IntelChanceScale = 0;
        Assert.True(RaidWatch(resumed) != null, "an older save: a raid at once, as before");
    }

    // --- The fix round ----------------------------------------------------

    // Its side's strain red for StrainRedHours: merchant tonnage bought (+5 % of its need for 60 points), once a day at most,
    // within its lane budget and its points. ((1.0.1, game master takeover, package 6, row 48) These are the paid rules of a side the game master does
    // not own; on one it owns the same timing tops it up free (LaneFlow.TopUp): the end of the test.)
    public static void AiBuysTonnageWhenStrainStaysRed()
    {
        AiBuysTonnagePaid();
        CampaignSim owned = Fixture();
        SideAiState red = owned.AI.Memory("red");
        owned.State.Points["red"] = 0;
        owned.State.SeaLanes.Tonnage["red"] = 0.02 * owned.Flow.NeedOf("red");
        owned.Flow.Invalidate();
        Plan(owned);
        double before = owned.Flow.TonnageOf("red");
        owned.State.Now = owned.State.Now.AddHours(Commander.StrainRedHours + 1);
        owned.Flow.Invalidate();
        Plan(owned);
        Assert.True(red.TonnageBought.Count == 1 && Math.Abs(owned.Flow.TonnageOf("red") - before - LaneFlow.BuyShare * owned.Flow.NeedOf("red")) < 1e-6 && owned.State.PointsOf("red") == 0,
                    $"owned: topped up free with no points: {before:0} -> {owned.Flow.TonnageOf("red"):0} t, {owned.State.PointsOf("red")} points");
    }

    private static void AiBuysTonnagePaid()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        sim.State.SeaLanes.Tonnage["red"] = 0.02 * sim.Flow.NeedOf("red");
        sim.Flow.Invalidate();
        Assert.True(sim.Flow.StrainOfSide("red") > LaneFlow.StrainRed, $"red strain {sim.Flow.StrainOfSide("red"):P0}");
        Plan(sim);
        Assert.True(red.TonnageBought.Count == 0 && red.StrainRedSince == sim.State.Now, "red since now: not yet");
        double before = sim.Flow.TonnageOf("red");
        int points = sim.State.PointsOf("red");
        sim.State.Now = sim.State.Now.AddHours(Commander.StrainRedHours + 1);
        sim.Flow.Invalidate();
        Plan(sim);
        Assert.True(red.TonnageBought.Count == 1 && Math.Abs(sim.Flow.TonnageOf("red") - before - LaneFlow.BuyShare * sim.Flow.NeedOf("red")) < 1e-6
                    && sim.State.PointsOf("red") == points - LaneFlow.BuyCost, $"bought: {before:0} -> {sim.Flow.TonnageOf("red"):0} t, {points} -> {sim.State.PointsOf("red")} points");
        sim.State.Now = sim.State.Now.AddHours(2);
        sim.Flow.Invalidate();
        Plan(sim);
        Assert.True(red.TonnageBought.Count == 1, "once a day at most");

        CampaignSim poor = Fixture(gameMaster: false);
        poor.State.Points["red"] = LaneFlow.BuyCost - 1;
        poor.State.SeaLanes.Tonnage["red"] = 0.02 * poor.Flow.NeedOf("red");
        poor.Flow.Invalidate();
        Plan(poor);
        poor.State.Now = poor.State.Now.AddHours(Commander.StrainRedHours + 1);
        poor.Flow.Invalidate();
        Plan(poor);
        Assert.True(poor.AI.Memory("red").TonnageBought.Count == 0, "too few points: none");
    }

    // (Covers may be pulled for defence) A cover group near an enemy surface group threatening its bases intercepts it.
    public static void DefenceTakesACoverGroup()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, _) = Lone(sim);
        Set(sim, segment, 40);
        Plan(sim);
        CoverLaneTask cover = red.Tasks.OfType<CoverLaneTask>().Single();
        TaskForce group = sim.State.TaskForces.First(t => t.Id == cover.MoverId);
        // (Put where its port's threat is: within Commander.ThreatNm of a red base, a lone blue frigate next to it.)
        BaseDefinition home = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.NavalBase)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), group.Position)).First();
        GeoPoint near = sim.Nav.AtSea(GeoPoint.Offset(sim.State.Position(home), GeoPoint.BearingDeg(sim.State.Position(home), group.Position), 60));
        group.Position = near;
        group.Route.Clear();
        // (No other group of red's to send: the cover is the only one.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t != group);
        red.Tasks.RemoveAll(t => t != cover);
        TaskForce frigate = Group(sim, sim.Nav.AtSea(GeoPoint.Offset(near, 90, 5)), "blue", "usn_ff_knox");
        Plan(sim);
        Assert.True(red.TaskOf(group.Id) is InterceptTask chase && chase.TargetId == frigate.Id && group.Mission?.Kind != MissionKind.CoverLane,
                    $"pulled off its lane to intercept ({red.TaskOf(group.Id)?.Describe(sim.State)})");
    }

    // A group sent to search for a raider on a cut lane isn't taken off for a cover, in that round or the next.
    // ((Rework P1) A search is only for a contact too old to chase, which only a blind enemy holds (F7's override, CampaignState.EnemyBlind);
    // knowing where the raider is, its plan sends an ASW group to chase it, held off covers all the same.)
    // ((Rework P3, quiet boats: hints, then a real hunt) A boat is chased on its true position only once its units hold it fresh: a contact
    // of theirs 3 h old is searched for in a box, knowing or blind alike; held off covers all the same.)
    public static void AHuntBoxIsNotTakenForACover()
    {
        foreach (bool blind in new[] { false, true })
            HuntBoxHeld(blind);
    }

    private static void HuntBoxHeld(bool blind)
    {
        CampaignSim sim = Fixture(fog: true, gameMaster: false);
        sim.State.EnemyBlind = blind;
        SideAiState red = sim.AI.Memory("red");
        var (segment, _) = Lone(sim, asw: true, farNm: Commander.HuntNm + 10);
        TaskForce boat = Group(sim, segment.Mid, "blue", "usn_ssn_test");
        // (Seen three hours ago: known on the lane, too old to chase (a submarine's contact is fresh for CampaignAI.LocateHours / 3 at 3x, 2 h): a search.)
        sim.State.IntelOf("red").Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = segment.Mid, LastSeen = sim.State.Now.AddHours(-3), Count = 1 };
        Set(sim, segment, 20);
        Plan(sim);
        LaneTask box = red.Tasks.OfType<LaneTask>().SingleOrDefault(l => l.Kind == LaneTask.Hunt && l.Lane == LaneTask.Hunt + ":lane" + boat.Id);
        string knowing = blind ? "blind" : "it knows";
        Assert.True(box != null && !red.Tasks.OfType<InterceptTask>().Any(i => i.TargetId == boat.Id),
                    $"{knowing}: a search, no chase ({string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)))})");
        Plan(sim);
        Assert.True(red.TaskOf(box.MoverId) == box, $"{knowing}: still searching ({red.TaskOf(box.MoverId)?.Describe(sim.State)})");
    }

    // Under the fog, a submarine of the player's it hasn't seen on its lane brings no cover nor hunt.
    // ((Rework P1: the causes shown on the enemy's lanes stay what its units detected) Its lane still shows nothing of the boat and is
    // not covered (the lanes layer prints no knowledge of its); its plan knows the boat all the same and hunts it. Blind (F7's override,
    // CampaignState.EnemyBlind), nothing at all, as before.)
    // ((Rework P3, quiet boats: hints, then a real hunt) Knowing too, a boat its units have not detected is never chased on its true
    // position and no "sighting" is made of it; at most a chance lead (surveillance, an agent, a radio intercept) has it searched for in a box.)
    public static void AnUnseenSubmarineBringsNothing()
    {
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim sim = Fixture(fog: true);
            sim.State.EnemyBlind = blind;
            SideAiState red = sim.AI.Memory("red");
            var (segment, _) = Lone(sim);
            TaskForce boat = Group(sim, segment.Mid, "blue", "usn_ssn_test");
            sim.State.IntelOf("red").Contacts.Clear();
            for (int h = 0; h < 30; h++)
            {
                sim.State.Now = sim.State.Now.AddHours(1);
                sim.Lanes.Update();
            }
            Assert.True(!sim.Lanes.StateOf(segment).Causes.Any(c => c.Kind == LaneCauseKind.Submarine) && sim.Lanes.StateOf(segment).Quality >= CoverBelowForTest,
                        $"{(blind ? "blind" : "it knows")}: its lane as its units see it ({sim.Lanes.StateOf(segment).Quality:0} %)");
            Plan(sim);
            string tasks = string.Join(", ", red.Tasks.Select(t => t.Describe(sim.State)));
            Assert.True(!red.Tasks.Any(t => t is CoverLaneTask), $"{(blind ? "blind" : "it knows")}: no cover ({tasks})");
            bool chased = red.Tasks.Any(t => t is InterceptTask i && i.TargetId == boat.Id);
            bool searched = red.Tasks.Any(t => t is LaneTask { Kind: LaneTask.Hunt } || t.Describe(sim.State)?.Contains("searching for a submarine") == true);
            SubLead lead = red.SubLeads.FirstOrDefault(l => l.MoverId == boat.Id);
            Assert.True(!chased && lead?.Source != "a sighting", $"{(blind ? "blind" : "it knows")}: no chase, no sighting ({lead?.Source}; {tasks})");
            Assert.True(!searched || lead != null, $"{(blind ? "blind" : "it knows")}: a search only from a chance lead ({lead?.Source}; {tasks})");
        }
    }

    private const double CoverBelowForTest = Commander.CoverBelow;

    // A Cover lane order whose segment's id comes back over other water on a redraw ends (it isn't carried there).
    public static void ACoverOnWaterGoneEnds()
    {
        CampaignSim sim = Fixture();
        var (segment, _) = Lone(sim, "blue", nm: 5000);
        TaskForce group = Group(sim, segment.Mid, "blue", "usn_ff_knox", "usn_dd_test");
        sim.Missions.CoverLane(group, segment.Id);
        // ((Audit M14) An attack of an attack hour still waiting on it: its segment id follows as the orders' do.)
        var due = new LaneAttackDue { GroupId = group.Id, SegmentId = segment.Id, At = sim.State.Now, OwnerId = "blue" };
        sim.State.SeaLanes.AttacksDue.Add(due);
        // (Its record's water elsewhere, as if the network had been drawn over other water since.)
        sim.Lanes.StateOf(segment).Mid = GeoPoint.Offset(segment.Mid, 0, 400);
        sim.Lanes.Rebuild();
        Assert.True(group.Mission.SegmentId == Lanes.GoneId(segment.Id) && sim.Lanes.CoveredBy(segment.Id) == null, $"not carried ({group.Mission.SegmentId})");
        Assert.True(due.SegmentId == Lanes.GoneId(segment.Id), $"the waiting attack's segment gone too ({due.SegmentId})");
        sim.State.SeaLanes.AttacksDue.Clear();
        sim.Missions.Update();
        Assert.True(group.Mission == null, "its order over");
    }

    // A base's chosen source counts only for the side that chose it; as a save loads, those that count for
    // no one are dropped (an older save's choices, recorded with no side, were the player's).
    public static void ChosenSourcesCountForTheirSideOnly()
    {
        CampaignSim sim = Fixture();
        // ((Rework F3b) Lanes into bases whose depot is chosen: fleet bases (a port's choice is dropped, it draws from its fleet base).)
        SupplyLane blueLane = sim.Lanes.Network.LanesOf("blue").First(l => !l.TopUp && SupplyChain.ChoosesDepot(sim.State, sim.State.Base(l.ToId)));
        SupplyLane redLane = sim.Lanes.Network.LanesOf("red").First(l => !l.TopUp && SupplyChain.ChoosesDepot(sim.State, sim.State.Base(l.ToId)));
        sim.State.SupplySources[blueLane.ToId] = blueLane.FromId;
        sim.State.SupplySources[redLane.ToId] = redLane.FromId;
        Supply.TidySources(sim.State);
        Assert.True(sim.State.SupplySources.ContainsKey(blueLane.ToId) && !sim.State.SupplySources.ContainsKey(redLane.ToId),
                    "no side recorded: the player's; a red base's dropped");
        sim.State.SupplySources[redLane.ToId] = redLane.FromId;
        sim.State.SupplySourceSides[redLane.ToId] = "red";
        sim.State.SupplySourceSides[blueLane.ToId] = "red";
        Supply.TidySources(sim.State);
        Assert.True(sim.State.SupplySources.ContainsKey(redLane.ToId) && !sim.State.SupplySources.ContainsKey(blueLane.ToId), "red's own kept, red's on a blue base dropped");
        Assert.True(sim.Supply.SetSource(sim.State.Base(blueLane.ToId), sim.State.Base(blueLane.FromId)) == null && sim.State.SupplySourceSides[blueLane.ToId] == "blue",
                    "the player's choice recorded as his");
    }

    // An interdiction on the lanes counts tonnes: our submarine's abstract attacks on a lane into the port, and its traffic sunk in battle;
    // not the enemy's attacks on ours, nor shipping bound elsewhere.
    public static void InterdictionCountsTonnesOnTheLanes()
    {
        CampaignSim sim = Fixture();
        SupplyLane lane = sim.Lanes.Network.LanesOf("red").Where(l => !l.TopUp).OrderBy(l => l.Key, StringComparer.Ordinal).First(l => l.Segments.Any(s => !s.Shared));
        LaneSegment segment = lane.Segments.First(s => !s.Shared);
        var order = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Interdict, OnLanes = true, BaseId = lane.ToId, Title = "raid shipping", Status = OrderStatus.Active,
            Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(5), DurationHours = 120, Required = 1_000_000,
        };
        sim.State.AdmiraltyOrders.Add(order);
        sim.Attrition.Resolver = (plan, seed) =>
        {
            var outcome = new AutoResolve.Outcome();
            foreach (BattleUnit unit in plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId))
                outcome.Destroyed.Add(unit.Tag);
            return outcome;
        };
        var attacks = new List<LaneAttack>();
        sim.Attrition.Attacked += attacks.Add;
        Group(sim, segment.Mid, "blue", "usn_ssn_test");
        for (int h = 0; h < 6; h++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Lanes.Update();
            sim.Attrition.Update();
        }
        double sunk = attacks.Where(a => a.Attacker.SideId == "blue" && a.Segment.Lanes.Any(l => l.ToId == lane.ToId)).Sum(a => a.Tonnes);
        Assert.True(sunk > 0 && Math.Abs(order.Progress - sunk) < 1e-6, $"the attack's tonnes ({order.Progress:0} of {sunk:0})");
        sim.Admiralty.OnLaneTrafficSunk(lane.Key, "red", 500, null);
        sim.Admiralty.OnLaneTrafficSunk("x>somewhere_else", "red", 700, null);
        sim.Admiralty.OnLaneTrafficSunk("y>" + lane.ToId, "blue", 900, null);
        // ((1.0.3) At a quarter of its tonnes: Admiralty.RaidBattleShare.)
        Assert.True(Math.Abs(order.Progress - sunk - 500 * Admiralty.RaidBattleShare) < 1e-6 && Admiralty.RaidBattleShare == 0.25,
                    $"its traffic sunk in battle, a quarter of it, not elsewhere's nor ours ({order.Progress:0})");
        Assert.True(sim.Admiralty.ProgressOf(order).Contains("sunk on the lanes into"), sim.Admiralty.ProgressOf(order));
        order.Required = (int)order.Progress;
        sim.Admiralty.Update(0);
        Assert.True(order.Status == OrderStatus.Completed, $"done ({order.Status})");
    }

    // The convoy run is offered again: a named convoy planned for a base of ours behind a weak lane, sailing when accepted (from the depot,
    // its cargo out of the depot's stock), its phases aimed at it.
    private static (CampaignSim Sim, SupplyLane Lane, AdmiraltyOperation Offer) ConvoyRunOffer()
    {
        CampaignSim sim = Fixture();
        SupplyLane lane = sim.Lanes.Network.LanesOf("blue").Where(l => !l.TopUp && l.LengthNm / LaneFlow.MapKnots >= Admiralty.ConvoyRunHours && !sim.State.IsDepot(sim.State.Base(l.ToId)))
            .OrderByDescending(l => l.LengthNm).First();
        foreach (LaneSegment s in sim.Lanes.Network.SegmentsOf("blue"))
            sim.Lanes.StateOf(s).Quality = 100;
        // ((Rework F3b) A stretch of its own: the chain's lanes share their first ones near the fleet base or depot.)
        sim.Lanes.StateOf(lane.Segments.FirstOrDefault(s => !s.Shared) ?? lane.Segments[0]).Quality = 40;
        // (The base short of fuel, its depot with fuel to spare.)
        sim.State.StockOf(lane.ToId).ShipFuelT = 0;
        sim.State.StockOf(lane.FromId).ShipFuelT = sim.State.TargetOf(lane.FromId).ShipFuelT + 50_000;
        // ((Rework G2) Only what our ships can reach in time is offered: the fleet on the route, this being the longest lane.)
        List<GeoPoint> way = sim.Nav.FindPath(sim.State.Position(sim.State.Base(lane.FromId)), sim.State.Position(sim.State.Base(lane.ToId)));
        double left = NavGrid.LengthNm(way) * 0.4;
        int leg = 1;
        for (; leg < way.Count - 1 && left > GeoPoint.DistanceNm(way[leg - 1], way[leg]); leg++)
            left -= GeoPoint.DistanceNm(way[leg - 1], way[leg]);
        GeoPoint route = GeoPoint.Offset(way[leg - 1], GeoPoint.BearingDeg(way[leg - 1], way[leg]), left);
        foreach (TaskForce group in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null))
        {
            group.PortId = null;
            group.Position = route;
        }
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.ConvoyRun);
        Assert.True(operation != null && operation.Template == OperationTemplate.ConvoyRun, "a convoy run offered");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Assert.True(phases.Select(p => p.Kind).SequenceEqual(new[] { OrderKind.ClearRoute, OrderKind.CoverConvoy, OrderKind.DefendBase }) && phases.All(p => p.TargetId == 0)
                    && phases[1].BaseId == lane.ToId, $"{string.Join(", ", phases.Select(p => $"{p.Kind} {p.TargetId} {p.BaseId}"))}");
        return (sim, lane, operation);
    }

    public static void MultiplayerAStaffConvoyWithoutCargoCannotReportSuccess()
    {
        var (sim, lane, operation) = ConvoyRunOffer();
        DynamicCampaignMod.Core.Multiplayer.GuestProjection.UseDirectCommand(sim);
        sim.State.StockOf(lane.FromId).Clear();
        int count = sim.State.TaskForces.Count;
        string error = DynamicCampaignMod.Core.Multiplayer.Decision.Answer(sim, null, operation, true);
        Assert.True(error == DynamicCampaignMod.Core.Multiplayer.Decision.NoCargo &&
            operation.Status == OrderStatus.Cancelled && count == sim.State.TaskForces.Count, "no sailing and no positive receipt");
    }

    public static void ConvoyRunIsOfferedAsANamedConvoy()
    {
        var (sim, lane, operation) = ConvoyRunOffer();
        var phases = sim.Admiralty.PhasesOf(operation).ToList();
        double depotFuel = sim.State.StockOf(lane.FromId).ShipFuelT;
        int convoys = sim.State.TaskForces.Count(t => t.Convoy != null);
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active, $"accepted ({operation.Status})");
        TaskForce convoy = sim.State.TaskForces.SingleOrDefault(t => t.Convoy != null && t.Convoy.ToBaseId == lane.ToId && t.AtSea);
        Assert.True(convoy != null && sim.State.TaskForces.Count(t => t.Convoy != null) == convoys + 1, "a named convoy sailed");
        Assert.True(phases[0].TargetId == convoy.Id && phases[1].TargetId == convoy.Id && phases[0].Status == OrderStatus.Active && phases[1].Title.Contains(convoy.Name.Split(':')[0]),
                    $"its phases aimed at it: {phases[1].Title}");
        Assert.True(sim.State.StockOf(lane.FromId).ShipFuelT < depotFuel && convoy.Convoy.Cargo.ShipFuelT > 0, "its cargo out of the depot");
        Console.WriteLine($"    {operation.Name}: {operation.Summary} ({convoy.Name})");
    }

    // --- The save -------------------------------------------------------------------------------------------

    // What N4 adds is saved and read back: a cover task, the lane watch's records, a group's Cover lane order, an order's segment and its
    // being on the lanes (fields with defaults: no format change).
    public static void LaneWatchSavesAndLoads()
    {
        CampaignSim sim = Fixture(gameMaster: false);
        SideAiState red = sim.AI.Memory("red");
        var (segment, lane) = Lone(sim);
        Set(sim, segment, 20);
        Plan(sim);
        CoverLaneTask cover = red.Tasks.OfType<CoverLaneTask>().Single();
        var (ours, _) = Lone(sim, "blue", nm: 5000);
        TaskForce group = Group(sim, ours.Mid, "blue", "usn_ff_knox", "usn_dd_test");
        sim.Missions.CoverLane(group, ours.Id);
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.CoverLane, SegmentId = ours.Id, Status = OrderStatus.Active, Title = "Cover" });
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Interdict, OnLanes = true, BaseId = lane.ToId, Status = OrderStatus.Active, Title = "Raid" });
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Lane watch", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        SideAiState back = loaded.AiSides["red"];
        Assert.True(back.Tasks.OfType<CoverLaneTask>().SingleOrDefault() is CoverLaneTask task && task.SegmentId == cover.SegmentId && task.Covering == cover.Covering && task.MoverId == cover.MoverId,
                    "the cover task");
        Assert.True(back.LaneWatch.TryGetValue(lane.Key, out LaneWatchRecord record) && record.CutSince == red.LaneWatch[lane.Key].CutSince, "the lane watch");
        Assert.True(loaded.TaskForces.First(t => t.Id == group.Id).Mission is GroupMission m && m.Kind == MissionKind.CoverLane && m.SegmentId == ours.Id, "the Cover lane order");
        Assert.True(loaded.AdmiraltyOrders.Any(o => o.Kind == OrderKind.CoverLane && o.SegmentId == ours.Id) && loaded.AdmiraltyOrders.Any(o => o.Kind == OrderKind.Interdict && o.OnLanes),
                    "the orders");
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(resumed.Lanes.CoveredBy(ours.Id)?.Id == group.Id, "covered again after the load");
        Assert.True(CampaignSave.FormatVersion == 6, "no format change (6 since rework P1)");
    }
}
