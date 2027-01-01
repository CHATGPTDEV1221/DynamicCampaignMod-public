using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G11, Ivy Bells) The cable tap: where it exists, how it is offered and how rarely, a submarine (not a
// missile boat) in the ring for 24 hours, what it tells for 7 days, what it pays and that nothing is lost by missing it, Career, the planner, and the save.
internal static class CableTapTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Load(string id) =>
        Definitions.TryGetValue(id, out CampaignDefinition d) ? d : Definitions[id] = CampaignDefinition.Load(TestPaths.Campaign(id));

    private static CampaignDefinition Pacific => Load("east_asia_1985");

    private static readonly GeoPoint Cable = new GeoPoint(30.0, 132.0);
    private const string Boat = "usn_ssn_los_angeles";

    // The test world with a cable at open sea, the staff quiet; one lone submarine of the player's side (`boats`) 300 nm from it unless asked otherwise.
    private static CampaignSim World(bool career = false, CommandLevel? postLevel = null, bool fog = false, bool parentPost = false, bool cable = true, string unit = Boat, bool fleetPost = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = fog;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            c.cableTap = cable ? new CableTapDefinition { name = "Okhotsk", sea = "Sea of Okhotsk", lat = Cable.Lat, lon = Cable.Lon, story = "The enemy talks over a cable." } : null;
        });
        sim.State.NewRules = true;
        sim.State.WarWill.Starts["blue"] = sim.State.WarWill.Starts["red"] = WarWill.Max;
        sim.State.WarWill.Will["blue"] = sim.State.WarWill.Will["red"] = 100;
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t.Name != "DESRON 15");
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, career ? CampaignMode.Career : CampaignMode.TheatreCommander, "US", "James Harlan", "surface");
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        TaskForce group = Group(sim);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.Ships.Clear();
        group.Ships.Add(new Hull { Id = 7701, Name = "Omaha SSN-692", UnitIni = unit });
        group.Position = GeoPoint.Offset(Cable, 180, 300);
        group.Route.Clear();
        group.SpeedKnots = 20;
        // (Nothing else of ours can reach it: the reach tests are on this boat alone.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t != group);
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            CommandNode own = sim.State.Command.NodeOf(group.Id);
            CommandNode node = parentPost ? sim.State.Command.Node(own.ParentId) : postLevel == null ? own : sim.State.Command.Nodes.First(n => n.Level == postLevel);
            while (fleetPost && node.Level != CommandLevel.Fleet)
                node = sim.State.Command.Node(node.ParentId);
            string refused = Career.SetPlayerNode(sim.State, node, tell: false);
            Assert.True(refused == null, refused);
        }
        return sim;
    }

    private static TaskForce Group(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "DESRON 15");

    private static AdmiraltyOrder Offered(CampaignSim sim)
    {
        sim.State.Now = sim.State.Definition.start.AddHours(Admiralty.CableFirstHours + 1);
        AdmiraltyOrder order = sim.Admiralty.OfferCableTap("blue");
        Assert.True(order != null, "the order is offered");
        return order;
    }

    private static void Pass(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Admiralty.Update(hours);
    }

    private static void IntoTheRing(CampaignSim sim, AdmiraltyOrder order)
    {
        Group(sim).Position = GeoPoint.Offset(order.Area, 90, 5);
        Group(sim).Route.Clear();
    }

    private static void Hold(CampaignSim sim, AdmiraltyOrder order)
    {
        IntoTheRing(sim, order);
        Pass(sim, 12);
        Pass(sim, 12);
    }

    // --- Where and how often ----------------------------------------------------------------------------------------------------

    public static void EveryCampaignButTheBlackSeaHasACableAtSea()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition c = Load(id);
            Assert.True(c.cableTap != null && c.cableTap.story?.Length > 20, $"{id}: its cable and its story");
            var nav = new NavGrid(Heightmap.Load(c.bounds, TestPaths.Heightmap).Carve(c.straits), c.bounds);
            Assert.True(nav.IsNavigable(new GeoPoint(c.cableTap.lat, c.cableTap.lon)), $"{id}: the cable is at sea");
        }
        Assert.True(Load("black_sea_1985_tutorial").cableTap == null, "not the Black Sea");
    }

    public static void ItIsOfferedWhenABoatCanReachItAndNotBefore()
    {
        CampaignSim sim = World();
        sim.State.Now = sim.State.Definition.start.AddHours(10);
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null, "not in the first day or so");
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Kind == OrderKind.CableTap && order.Status == OrderStatus.Offered && order.Title == "Tap the Okhotsk cable", order.Title);
        Assert.True(order.AreaNm == 30 && order.Required == 24 && order.DurationHours == 120, "30 nm, 24 h, within 5 days");
        Assert.True(order.RewardPoints == 0 && order.RewardRenown == 0 && order.PenaltyRenown == 0, "pays and costs nothing");
        Assert.True(sim.Admiralty.TapsOpen.Single() == order && !sim.Admiralty.Standing.Contains(order), "it stands apart from the orders' room");
        Assert.True(AdmiraltyList.KindTag(order.Kind) == "CABLE TAP" && Admiralty.CategoryOf(order.Kind) == OrderCategory.Offensive, "its tag and colour");
    }

    public static void NoCableNoBoatNoOrder()
    {
        CampaignSim none = World(cable: false);
        none.State.Now = none.State.Definition.start.AddDays(3);
        Assert.True(none.Admiralty.OfferCableTap("blue") == null, "no cable in this campaign");
        CampaignSim surface = World(unit: "usn_ff_knox");
        surface.State.Now = surface.State.Definition.start.AddDays(3);
        Assert.True(surface.Admiralty.OfferCableTap("blue") == null, "a surface ship can't");
        CampaignSim missile = World(unit: "usn_ssbn_lafayette");
        missile.State.Now = missile.State.Definition.start.AddDays(3);
        Assert.True(missile.Admiralty.OfferCableTap("blue") == null, "a missile boat isn't sent");
        CampaignSim far = World();
        Group(far).Position = GeoPoint.Offset(Cable, 180, 9000);
        far.State.Now = far.State.Definition.start.AddDays(3);
        Assert.True(far.Admiralty.OfferCableTap("blue") == null, "out of reach");
    }

    public static void ThreeAWarTenDaysApart()
    {
        CampaignSim sim = World();
        AdmiraltyOrder first = Offered(sim);
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null, "one at a time");
        sim.Admiralty.Decline(first);
        Assert.True(sim.State.CableTap.Used == 0, "a declined offer isn't one of the three");
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null, "ten days after an offer");
        foreach (int n in Enumerable.Range(1, 3))
        {
            sim.State.Now = sim.State.CableTap.NextOffer.AddHours(1);
            AdmiraltyOrder order = sim.Admiralty.OfferCableTap("blue");
            Assert.True(order != null, $"tap {n}");
            sim.Admiralty.Accept(order);
            Assert.True(sim.State.CableTap.Used == n, $"used {sim.State.CableTap.Used}");
            Hold(sim, order);
            Assert.True(order.Status == OrderStatus.Completed, $"tap {n} done: {order.Status}");
            Group(sim).Position = GeoPoint.Offset(Cable, 180, 300);
        }
        sim.State.Now = sim.State.CableTap.NextOffer.AddHours(1);
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null, "three a war");
    }

    // --- Carrying it out --------------------------------------------------------------------------------------------------------

    public static void ABoatInTheRingForADayLaysIt()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
        double will = sim.State.WarWill.Will["blue"];
        Assert.True(sim.Admiralty.TapLine(order).Contains("no boat in the ring"), sim.Admiralty.TapLine(order));
        Pass(sim, 1);
        Assert.True(order.Progress == 0, "outside the ring nothing counts");
        IntoTheRing(sim, order);
        Pass(sim, 10);
        Assert.True(order.Progress == 10 && sim.Admiralty.TapLine(order).Contains("DESRON 15 in the ring: 10 of 24 h"), sim.Admiralty.TapLine(order));
        Group(sim).Position = GeoPoint.Offset(order.Area, 90, 60);
        Pass(sim, 2);
        Assert.True(order.Progress == 10, "leaving stops the count");
        IntoTheRing(sim, order);
        DateTime now = sim.State.Now.AddHours(14);
        Pass(sim, 14);
        Assert.True(order.Status == OrderStatus.Completed, $"24 hours in all: {order.Status}");
        Assert.True(sim.State.CableTap.LiveUntil == now.AddDays(7), $"live 7 days: {sim.State.CableTap.LiveUntil:u}");
        Assert.True(sim.State.PointsOf("blue") == points && sim.State.RenownOf("blue") == renown && sim.State.WarWill.Will["blue"] == will, "pays in what it tells only");
        OrderOutcome paper = sim.State.Outcomes.Last();
        Assert.True(paper.Status == OrderStatus.Completed && paper.Why.Contains("Omaha SSN-692 held the ring") && paper.Why.Contains("is live until"), paper.Why);
        string text = string.Join(" | ", OutcomePaper.Of(sim.State, paper).Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("No points or renown") && !text.Contains("+0"), text);
    }

    public static void LosingTheBoatEndsItButBeingSeenDoesnt()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        IntoTheRing(sim, order);
        Pass(sim, 5);
        Assert.True(order.TapHullId == 7701 && order.Status == OrderStatus.Active, "the boat that began it");
        sim.State.IntelOf("red").Contacts[Group(sim).Id] = new Contact { MoverId = Group(sim).Id, Kind = ContactKind.Submarine, Position = order.Area, LastSeen = sim.State.Now };
        Pass(sim, 1);
        Assert.True(order.Status == OrderStatus.Active, "seen: goes on");
        int papers = sim.State.Outcomes.Count;
        Group(sim).Ships.Clear();
        Pass(sim, 1);
        Assert.True(order.Status == OrderStatus.Lapsed && sim.State.Outcomes.Count == papers, $"her loss ends it, no paper: {order.Status}");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("was not laid")), "one line");
    }

    public static void NotDoneCostsNothing()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        int renown = sim.State.RenownOf("blue"), papers = sim.State.Outcomes.Count;
        Pass(sim, 121);
        Assert.True(order.Status == OrderStatus.Lapsed && sim.State.RenownOf("blue") == renown && sim.State.Outcomes.Count == papers, $"{order.Status}");
    }

    public static void TheNavalMessageSaysWhat()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        string text = string.Join(" | ", OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("The enemy talks over a cable") && text.Contains("within 30 nm") && text.Contains("24 hours within 5 days") && text.Contains("Within reach: DESRON 15")
                    && text.Contains("missile boat") && text.Contains("Not done: no penalty") && text.Contains("No points or renown") && !text.Contains("Failed"), text);
    }

    // --- What it tells --------------------------------------------------------------------------------------------------------

    private static CampaignSim LiveWorld()
    {
        CampaignSim sim = World(fog: true);
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        sim.State.CableTap.LiveUntil = sim.State.Now.AddDays(7);
        sim.State.CableTap.NextReport = sim.State.Now.AddDays(30);
        return sim;
    }

    private static void IntelHour(CampaignSim sim)
    {
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.GradedReports.Update();
    }

    private static IEnumerable<IntelReport> Reports(CampaignSim sim) => sim.State.IntelReports.Of("blue").Reports;

    // ((Rework P7, package C) Rewritten to the new rule: the old AI's chase, red here never taken over (the tutorial's hold, before the
    // takeover). A game master's: TheTapNeverTellsOfAGameMastersChase.)
    public static void AnEnemyGroupSentAfterOursIsToldOnceWithNoPosition()
    {
        CampaignSim sim = LiveWorld();
        SideAiState ai = sim.State.AiSides["red"];
        Assert.True(!Rhythm.RunsFor(sim.State, "red"), "(red's old AI: not taken over)");
        ai.Tasks.Add(new InterceptTask { Id = 90001, TargetId = Group(sim).Id });
        IntelHour(sim);
        IntelReport report = Reports(sim).Single(r => r.Text.Contains("sent after"));
        Assert.True(report.Grade == "A1" && report.Text == "Cable tap: an enemy group has been sent after DESRON 15." && report.Area == null, $"{report.Grade}: {report.Text}");
        IntelHour(sim);
        Assert.True(Reports(sim).Count(r => r.Text.Contains("sent after")) == 1, "told once");
    }

    // ((Rework P7, package C) With the tap live, red run by the game master (taken over) and its chase at DESRON 15:
    // no "sent after" line, now or later; the tap's daily top-grade report still comes. The game master off (campaign.json's "gameMaster": false,
    // the tutorial's hold) though taken over: the line as before.)
    public static void TheTapNeverTellsOfAGameMastersChase()
    {
        foreach (bool gameMaster in new[] { true, false })
        {
            CampaignSim sim = LiveWorld();
            if (!gameMaster)
                sim.State.Definition.ai.gameMaster = false;
            SideAiState ai = sim.State.AiSides["red"];
            ai.TakenOver = true;
            ai.TakeoverAt = sim.State.Now;
            Assert.True(Rhythm.RunsFor(sim.State, "red") == gameMaster, $"(red run by the game master: {gameMaster})");
            ai.Tasks.Add(new InterceptTask { Id = 90004, MoverId = 0, TargetId = Group(sim).Id });
            sim.State.CableTap.NextReport = sim.State.Now;
            IntelHour(sim);
            IntelHour(sim);
            int told = Reports(sim).Count(r => r.Text.Contains("sent after"));
            Assert.True(told == (gameMaster ? 0 : 1), $"game master {gameMaster}: told {told} time(s)");
            Assert.True(Reports(sim).Any(r => r.Source == IntelReports.TapSource && !r.Text.Contains("sent after") && r.Grade == "A1"), $"game master {gameMaster}: the daily top-grade report still comes");
        }
    }

    // ((Rework P7) The order's brief (and the paper when it is laid) promises word of groups
    // sent after his only while that word can come: red on the old AI (before the takeover, or the game master off).)
    public static void TheTapPromisesNoWordOfChasesAfterTheTakeover()
    {
        CampaignSim before = LiveWorld();
        Assert.True(!Rhythm.RunsFor(before.State, "red") && Admiralty.TapTellsFor(before.State, "blue").Contains("an enemy group has been sent after"),
                    $"before the takeover: promised ({Admiralty.TapTellsFor(before.State, "blue")})");
        foreach (bool gameMaster in new[] { true, false })
        {
            CampaignSim sim = LiveWorld();
            if (!gameMaster)
                sim.State.Definition.ai.gameMaster = false;
            SideAiState ai = sim.State.AiSides["red"];
            ai.TakenOver = true;
            ai.TakeoverAt = sim.State.Now;
            string tells = Admiralty.TapTellsFor(sim.State, "blue");
            Assert.True(tells.Contains("sent after") == !gameMaster && tells.StartsWith("Every enemy landing") && tells.Contains("One top-grade report a day."),
                        $"taken over, game master {gameMaster}: {tells}");
            Assert.True(Admiralty.TapTellsChases(sim.State, "blue") == !gameMaster, $"game master {gameMaster}: the chase word");
        }
    }

    public static void NothingOfThatWithNoTapLive()
    {
        CampaignSim sim = LiveWorld();
        sim.State.CableTap.LiveUntil = default;
        sim.State.AiSides["red"].Tasks.Add(new InterceptTask { Id = 90002, TargetId = Group(sim).Id });
        IntelHour(sim);
        Assert.True(!Reports(sim).Any(r => r.Text.Contains("sent after") || r.Source == IntelReports.TapSource), "no tap, no tap reports");
    }

    public static void OneTopGradeReportADayNoSignsAtMostTwice()
    {
        CampaignSim sim = LiveWorld();
        sim.State.CableTap.NextReport = sim.State.Now;
        foreach (int hour in Enumerable.Range(0, 24 * 7))
            IntelHour(sim);
        List<IntelReport> tap = Reports(sim).Where(r => r.Source == IntelReports.TapSource).ToList();
        Assert.True(tap.Count <= 7 && tap.Count >= 1 && tap.All(r => r.Grade == "A1"), $"at most one a day, top grade: {tap.Count}");
        Assert.True(tap.Count(r => r.Text.Contains("no signs")) <= IntelReports.TapNoSignsMost, $"no signs: {tap.Count(r => r.Text.Contains("no signs"))}");
    }

    // --- Career -----------------------------------------------------------------------------------------------------------------

    // ((Two orders came at once, 4,000 nm apart, for one task force) A Captain's post has room for one order, the tap in it:
    // not offered over a standing order; offered into an empty room, under way on receipt.
    public static void ACaptainsTapTakesHisOneRoom()
    {
        CampaignSim sim = World(career: true);
        var standing = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Barrier, Status = OrderStatus.Active, Title = "Barrier", Deadline = sim.State.Now.AddDays(9), Area = Cable, AreaNm = 30, Required = 400 };
        sim.State.AdmiraltyOrders.Add(standing);
        sim.State.Now = sim.State.Definition.start.AddHours(Admiralty.CableFirstHours + 1);
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null && sim.State.CableTap.NextOffer <= sim.State.Now, "an order standing: no tap, and its gap not begun");
        sim.State.AdmiraltyOrders.Remove(standing);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Active, $"his room empty: under way on receipt ({order.Status})");
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Hold(sim, order);
        Assert.True(order.Status == OrderStatus.Completed && sim.State.Service.Events.Sum(e => e.Points) == before + Admiralty.OrderPoints, "+10 promotion points");
        Assert.True(!sim.Admiralty.TapMission(order).Contains("on top of"), "no word of another order");
    }

    public static void APostThatMayRefuseDeclinesAtNoCost()
    {
        CampaignSim sim = World(career: true, parentPost: true);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Offered, $"an offer: {order.Status}");
        string text = string.Join(" | ", OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines));
        Assert.True(!text.Contains("counts as refused"), text);
        int before = sim.State.Service.Events.Sum(e => e.Points);
        sim.Admiralty.Decline(order);
        Assert.True(sim.State.Service.Events.Sum(e => e.Points) == before, "at no cost");
    }

    public static void AnAirBasePostNeverGetsOne()
    {
        CampaignSim sim = World(career: true, postLevel: CommandLevel.Base);
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        Assert.True(sim.Admiralty.OfferCableTap("blue") == null, "no boat");
    }

    // --- The planner ------------------------------------------------------------------------------------------------------------

    public static void MultiplayerPlannerKeepsTheTapCountAndCooldownWithoutPrivateIntelligence()
    {
        var host = World(fog: true);
        var s = host.State;
        s.Now = s.Definition.start.AddDays(3);
        s.CableTap.Used = 1;
        s.CableTap.NextOffer = s.Now.AddDays(2);
        s.CableTap.NoSigns = 4;
        s.CableTap.NextReport = s.Now.AddHours(9);
        var pair = new MultiplayerJointOrdersTests.Pair(host, World(fog: true));
        var guest = pair.Guest;
        bool CanPlan(CampaignSim sim) => sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Count == 1;
        Assert.True(!CanPlan(host) && !CanPlan(guest) && guest.State.CableTap.Used == 1 &&
            guest.State.CableTap.NextOffer == s.CableTap.NextOffer && guest.State.CableTap.NoSigns == 0 &&
            guest.State.CableTap.NextReport == default, "the operational cooldown is shared without the report schedule");
        s.Now = s.CableTap.NextOffer;
        pair.Sync();
        Assert.True(CanPlan(host) && CanPlan(guest), "both planners reopen at the exact deadline");
        s.CableTap.Used = Admiralty.CableTapsAWar;
        pair.Sync();
        Assert.True(!CanPlan(host) && !CanPlan(guest), "campaign limit on both seats");
    }

    public static void ItCanBePlannedAndLeavesWarWillAlone()
    {
        CampaignSim sim = World();
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        Assert.True(Admiralty.PlanTypes.Contains(OperationTemplate.CableTap), "a planner type");
        PlanTarget target = sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Single();
        Assert.True(target.Name == "Okhotsk cable", target.Name);
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.CableTap, target);
        Assert.True(draft != null && draft.Phases.Single().Kind == OrderKind.CableTap && draft.InReach == 1 && draft.Needed == 1 && draft.Warning == null, $"{draft?.InReach}/{draft?.Needed}: {draft?.Warning}");
        Assert.True(draft.Operation.BonusPoints == 0 && draft.Operation.BonusRenown == 0 && draft.Operation.PenaltyRenown == 0, "nothing but the intelligence");
        double will = sim.State.WarWill.Will["blue"];
        PlanResult issued = sim.Admiralty.Issue(draft);
        Assert.True(issued.Done, $"issued: {issued.Text}");
        AdmiraltyOperation operation = sim.Admiralty.OpenOperations.Single();
        Assert.True(sim.State.CableTap.Used == 1, "one of the three");
        Assert.True(sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Count == 0, "one at a time");
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).Single();
        Hold(sim, phase);
        Assert.True(operation.Status == OrderStatus.Completed && sim.State.WarWill.Will["blue"] == will, $"{operation.Status}, war will unchanged");
        Assert.True(sim.State.Now < sim.State.CableTap.LiveUntil, "live");
    }

    private static (CampaignSim Sim, AdmiraltyOperation Operation, AdmiraltyOrder Phase) Planned(bool career = false)
    {
        CampaignSim sim = World(career: career, fleetPost: career, postLevel: career ? CommandLevel.TaskForce : (CommandLevel?)null);
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.CableTap, sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Single());
        PlanResult issued = sim.Admiralty.Issue(draft);
        Assert.True(issued.Done, $"issued: {issued.Text}");
        return (sim, issued.Operation, sim.Admiralty.PhasesOf(issued.Operation).Single());
    }

    public static void APlannedTapNotDoneIsLostQuietly()
    {
        var (sim, operation, phase) = Planned();
        int papers = sim.State.Outcomes.Count, renown = sim.State.RenownOf("blue");
        double will = sim.State.WarWill.Will["blue"];
        Pass(sim, 121);
        Assert.True(phase.Status == OrderStatus.Lapsed && operation.Status == OrderStatus.Lapsed, $"{phase.Status}, {operation.Status}");
        Assert.True(sim.State.Outcomes.Count == papers && sim.State.RenownOf("blue") == renown && sim.State.WarWill.Will["blue"] == will, "no paper, no cost");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("was not laid")), "one line");
    }

    public static void APlannedTapCalledOffCostsNothing()
    {
        var (sim, operation, _) = Planned();
        int papers = sim.State.Outcomes.Count, renown = sim.State.RenownOf("blue");
        double will = sim.State.WarWill.Will["blue"];
        Assert.True(sim.Admiralty.CallOff(operation).Done, "called off");
        Assert.True(operation.Status == OrderStatus.Lapsed && sim.State.Outcomes.Count == papers && sim.State.RenownOf("blue") == renown && sim.State.WarWill.Will["blue"] == will, $"{operation.Status}: no cost");
        Assert.True(sim.State.CableTap.Used == 1, "still one of the three");
    }

    public static void APlannedTapHasNoMoreTime()
    {
        var (sim, operation, _) = Planned();
        Assert.True(sim.Admiralty.MoreTimeRefused(operation) != null, "no more time");
    }

    public static void AnOpenDraftCannotMakeASecondTap()
    {
        CampaignSim sim = World();
        sim.State.Now = sim.State.Definition.start.AddDays(3);
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.CableTap, sim.Admiralty.PlanTargets(OperationTemplate.CableTap).Single());
        Assert.True(sim.Admiralty.OfferCableTap("blue") != null, "the staff's offer arrives meanwhile");
        PlanResult issued = sim.Admiralty.Issue(draft);
        Assert.True(!issued.Done && issued.Text == Admiralty.TapNotNow, issued.Text ?? "");
    }

    public static void ACareerFleetPlansItForTheOrdersTen()
    {
        var (sim, operation, phase) = Planned(career: true);
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Hold(sim, phase);
        Assert.True(operation.Status == OrderStatus.Completed && sim.State.Service.Events.Sum(e => e.Points) == before + Admiralty.OrderPoints, "+10, not an operation's 25");
    }

    // Through the Admiralty's own watch, as the game runs it.
    public static void TheStaffOffersItFromTheWatch()
    {
        CampaignSim sim = World();
        sim.State.Now = sim.State.Definition.start.AddHours(Admiralty.CableFirstHours + 1);
        sim.State.NextIntelWatch = sim.State.Now;
        sim.Admiralty.Update(0.1);
        Assert.True(sim.Admiralty.TapsOpen.Count() == 1, "offered on the watch");
    }

    public static void AStageUnheardBeforeTheTapIsToldOnceIt()
    {
        CampaignSim sim = LiveWorld();
        DateTime at = sim.State.Now;
        // (A landing gathering: its stage weighed and missed before the tap went live.)
        sim.State.AiSides["red"].EscortWait["vladivostok"] = at;
        sim.State.IntelReports.Of("blue").LandingsWeighed[$"gather/vladivostok/{at:yyyyMMddHH}"] = at;
        IntelHour(sim);
        IntelReport report = Reports(sim).Single(r => r.LandingStage == 1);
        Assert.True(report.Grade == "A1" && report.Source == IntelReports.TapSource && !report.Wrong, $"{report.Grade} {report.Source}");
        IntelHour(sim);
        Assert.True(Reports(sim).Count(r => r.LandingStage == 1) == 1, "told once");
    }

    public static void AHuntGivenUpIsNotTold()
    {
        CampaignSim sim = LiveWorld();
        sim.State.AiSides["red"].Tasks.Add(new InterceptTask { Id = 90003, TargetId = Group(sim).Id, Homeward = true });
        IntelHour(sim);
        Assert.True(!Reports(sim).Any(r => r.Text.Contains("sent after")), "going home: not told");
    }

    // --- The save -----------------------------------------------------------------------------------------------------------------

    public static void ItSurvivesASave()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        IntoTheRing(sim, order);
        Pass(sim, 1);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = DateTime.UtcNow };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(refused == null, refused);
        AdmiraltyOrder back = loaded.AdmiraltyOrders.First(o => o.Id == order.Id);
        Assert.True(back.Kind == OrderKind.CableTap && back.TapHullId == 7701 && back.Progress == 1, "its boat and its hours");
        Assert.True(loaded.CableTap.Used == 1 && loaded.CableTap.NextOffer == sim.State.CableTap.NextOffer, "the war's count and gap");
    }
}
