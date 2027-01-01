using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G8, G8a and G8b) The SEAL insertion's campaign side on the real East Asia 1985 under the new rules, off Korsakov (a coast made
// for the test: land north of the base, 60 m of water south of it): who gets it and when, one open and a week apart, the ring and the staff's target, the battle opened within 12 nm
// and only played or broken off, the tiers its result brings and their pay, each target's effect, the team's 3 days of eyes ashore (and nothing at sea), Career, the planner, the
// tutorial's entry, the save at each stage, the survey kept off the step, and a campaign with no order left as it was.
internal static class SealOrderTests
{
    private const string Blue = "blue", Red = "red", Boat = "usn_ssn_los_angeles";
    private static NavGrid _nav;

    private static BaseDefinition Korsakov(CampaignSim sim) => sim.State.Base("korsakov");

    // The world: no war plan unless asked, the staff otherwise quiet, red's AI asleep; our side a lone Los Angeles 200 nm south of Korsakov (and a frigate group in Yokosuka unless
    // `alone`); a sea bed with Korsakov's coast and nothing else (every other coast reads as land: no ring).
    private static CampaignSim World(bool warPlan = true, bool alone = false, bool fog = false, string unit = Boat, Action<CampaignDefinition> edit = null, bool baked = false)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.warPlan = warPlan
            ? new List<WarPlanEntry> { new WarPlanEntry { side = Blue, name = "Sakhalin", target = "korsakov", hours = 0, days = 30, points = 100, renown = 50, penalty = 10 } }
            : new List<WarPlanEntry>();
        definition.fogOfWar = fog;
        edit?.Invoke(definition);
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
        CampaignState state = sim.State;
        state.NextAdmiraltyOrder = state.NextOperation = state.Now.AddDays(60);
        state.NextRescue = state.Now.AddDays(60);
        // (The war plan's own capture order is not these tests' business.)
        foreach (WarPlanEntry entry in definition.warPlan)
            state.WarPlanDealtWith.Add(entry.Key);
        GeoPoint k = state.Position(Korsakov(sim));
        sim.Battles.Seabed = new SeabedFiles(p => Seabed.Made(k, (lat, lon) => lat >= k.Lat ? (short)10 : (short)-60, _ => 0));
        // (The made-up coast, not the campaign's baked spots, unless asked.)
        sim.Admiralty.UseBakedSpots = baked;
        state.TaskForces.RemoveAll(t => t.SideId == Blue);
        var group = new TaskForce { Id = state.NextId(), Name = "SUBRON 7", SideId = Blue, Nation = "US", Position = GeoPoint.Offset(k, 180, 200), SpeedKnots = 20 };
        group.Ships.Add(new Hull { Id = 7701, Name = "Omaha SSN-692", UnitIni = unit });
        state.TaskForces.Add(group);
        if (!alone)
        {
            BaseDefinition yokosuka = state.Base("yokosuka");
            var frigates = new TaskForce { Id = state.NextId(), Name = "DESRON 15", SideId = Blue, Nation = "US", PortId = yokosuka.id, Position = state.Position(yokosuka), SpeedKnots = 20 };
            frigates.Ships.Add(new Hull { Id = 7801, Name = "Knox FF-1052", UnitIni = "usn_ff_knox" });
            state.TaskForces.Add(frigates);
        }
        return sim;
    }

    private static TaskForce Sub(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "SUBRON 7");

    private static AdmiraltyOrder Offered(CampaignSim sim)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferSealInsertion(Blue);
        Assert.True(order != null, "the order is offered");
        return order;
    }

    private static AdmiraltyOrder Underway(CampaignSim sim)
    {
        AdmiraltyOrder order = Offered(sim);
        Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "(accepted)");
        return order;
    }

    // The boat `nm` off the ring (to seaward) and its contact opened.
    private static Engagement Contact(CampaignSim sim, AdmiraltyOrder order, double nm = 8)
    {
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, nm);
        Sub(sim).Route.Clear();
        Engagement engagement = sim.Admiralty.SealContact();
        Assert.True(engagement != null, "its contact opens");
        sim.State.PendingEngagement = engagement;
        return engagement;
    }

    // Its battle fought and applied: the team gone or not, the boat found or not, the boat sunk or not; ((1.0.1) the raft lost on its way
    // in or not; still on its way in or not).
    private static BattlePlan Fight(CampaignSim sim, Engagement engagement, bool teamAway, bool blown = false, bool sunk = false, bool teamLost = false, bool raftUnderway = false)
    {
        var deployment = new Deployment();
        deployment.TaskForces.Add(Sub(sim));
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(engagement.Insertion.Boats.Count == 1, $"(her tag in the job: {engagement.Insertion.Boats.Count})");
        engagement.Insertion.TeamAway = teamAway;
        engagement.Insertion.Blown = blown;
        engagement.Insertion.TeamLost = teamLost;
        engagement.Insertion.RaftUnderway = raftUnderway;
        var destroyed = new HashSet<string>(sunk ? engagement.Insertion.Boats : Enumerable.Empty<string>());
        sim.Battles.Apply(plan, destroyed, 0.5);
        sim.State.PendingEngagement = null;
        return plan;
    }

    private static void Pass(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Admiralty.Update(hours);
    }

    // --- Who and when ------------------------------------------------------------------------------------------------------------------------------

    public static void ItIsOfferedForAWarPlanObjective()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Kind == OrderKind.SealInsertion && order.Title == "Put a SEAL team ashore off Korsakov" && order.BaseId == "korsakov", order.Title);
        Assert.True(order.StrikeChip == "War plan objective: Sakhalin" && order.StrikeWhy.Contains("Korsakov"), $"{order.StrikeChip} / {order.StrikeWhy}");
        Assert.True(order.AreaNm == 12 && order.DurationHours == 120 && order.Area.Equals(order.SealRing), "12 nm round the ring, 5 days");
        Assert.True(order.RewardPoints == 100 && order.RewardRenown == 80 && order.PenaltyRenown == 15, $"a land strike's pay: {order.RewardPoints}/{order.RewardRenown}/{order.PenaltyRenown}");
        Assert.True(sim.Admiralty.Standing.Contains(order) && AdmiraltyList.KindTag(order.Kind) == "INSERTION" && Admiralty.CategoryOf(order.Kind) == OrderCategory.Offensive, "an order in the room, its tag and colour");
        double off = GeoPoint.DistanceNm(order.SealRing, order.SealBeach);
        Assert.True(off >= SealInsertions.LeastOffLandNm && off <= SealInsertions.MostOffLandNm + 0.5, $"about 5 nm off the beach ({off:0.0})");
        Assert.True(order.SealWayOut.Lat < order.SealRing.Lat, "the way out to seaward");
    }

    public static void WithNothingToTieItToNoOfferIsMade()
    {
        CampaignSim sim = World(warPlan: false);
        AdmiraltyOrder order = sim.Admiralty.OfferSealInsertion(Blue);
        // (A front the land war fights by Korsakov would tie it too: then only that tie.)
        Assert.True(order == null || order.StrikeChip.StartsWith("Serves the"), $"no tie, no offer ({order?.StrikeChip})");
    }

    public static void APostOfBoatsAloneGetsItUntied()
    {
        CampaignSim sim = World(warPlan: false, alone: true);
        // (One coast surveyed a look, the nearest first: Korsakov's turn comes.)
        AdmiraltyOrder order = null;
        for (int i = 0; i < 20 && order == null; i++)
        {
            sim.State.Seal.NextLook = default;
            order = sim.Admiralty.OfferSealInsertion(Blue);
        }
        Assert.True(order != null && order.BaseId == "korsakov", $"offered ({order?.BaseId}, {sim.Admiralty.SealSurveys} coasts surveyed)");
        Assert.True(order.StrikeChip == "Your boats alone" || order.StrikeChip.StartsWith("Serves the"), order.StrikeChip);
    }

    public static void NoRingNoBoatNoMissileBoatNoOrder()
    {
        Assert.True(World(unit: "usn_ff_knox").Admiralty.OfferSealInsertion(Blue) == null, "a surface ship can't");
        Assert.True(World(unit: "usn_ssbn_lafayette").Admiralty.OfferSealInsertion(Blue) == null, "a missile boat isn't sent");
        CampaignSim far = World();
        Sub(far).Position = new GeoPoint(-30, 150);
        Assert.True(far.Admiralty.OfferSealInsertion(Blue) == null, "out of reach");
        CampaignSim land = World();
        GeoPoint k = land.State.Position(Korsakov(land));
        land.Battles.Seabed = new SeabedFiles(p => Seabed.Made(k, (lat, lon) => 10, _ => 0));
        Assert.True(land.Admiralty.OfferSealInsertion(Blue) == null && land.State.Seal.Spots["korsakov"].None, "no water off it: no ring, kept as none");
        CampaignSim air = World();
        air.State.TaskForces.First(t => t.Name == "DESRON 15").Ships[0].UnitIni = Boat;
        Sub(air).Ships.Add(new Hull { Id = 7702, Name = "Knox FF-1053", UnitIni = "usn_ff_knox" });
        Assert.True(air.Admiralty.OfferSealInsertion(Blue) == null || air.Admiralty.SealsOpen.Single().SealGroupId == 0, "(a mixed group is no boat group)");
    }

    public static void OneOpenAndSevenDaysAfter()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.State.Seal.NextLook = default;
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null, "one open at a time");
        Assert.True(sim.Admiralty.Decline(order) == null && order.Status == OrderStatus.Declined, "(declined)");
        Assert.True(sim.State.Seal.NextOffer == sim.State.Now.AddDays(7), "none for 7 days after it ends, declined too");
        sim.State.Now = sim.State.Now.AddDays(6.9);
        sim.State.Seal.NextLook = default;
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null, "not before the week is out");
        sim.State.Now = sim.State.Now.AddDays(0.2);
        sim.State.Seal.NextLook = default;
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) != null, "then again");
    }

    public static void TheStaffLooksHourlyAndRestsAfterNothing()
    {
        CampaignSim sim = World(unit: "usn_ff_knox");
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null && sim.State.Seal.NextLook == sim.State.Now.AddHours(Admiralty.SiteNothingHours), "nothing found: 6 h");
        CampaignSim watch = World();
        watch.State.NextIntelWatch = watch.State.Now;
        watch.Admiralty.Update(0.1);
        Assert.True(watch.Admiralty.SealsOpen.Count() == 1, "offered from the Admiralty's own watch");
    }

    public static void TheStaffNamesOneTargetThere()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        Assert.True(Admiralty.SealKinds.Contains(order.StrikeTarget) && order.SiteName != null && order.SiteName.StartsWith("Korsakov"), $"{order.StrikeTarget}: {order.SiteName}");
        Assert.True(!order.IsSite && order.SiteDid != null && order.SiteEffect != null, "named with its effect, and no land strike");
        Assert.True(order.SealSiteAt.Lat != 0 && GeoPoint.DistanceNm(order.SealSiteAt, sim.State.Position(Korsakov(sim))) <= LandSites.BesideMostNm + 1, "beside the base");
        Assert.True(OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines).Any(l => l.Contains($"Target: {order.SiteName}")), "the order's paper names it");
    }

    // --- The start ---------------------------------------------------------------------------------------------------------------------------------

    public static void ABoatWithin12NmOpensItsContactWithHerAlone()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 13);
        Assert.True(sim.Admiralty.SealContact() == null, "not at 13 nm");
        // (Another group of ours close by stays out of it.)
        TaskForce frigates = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        frigates.PortId = null;
        frigates.Position = GeoPoint.Offset(order.SealRing, 180, 40);
        Engagement engagement = Contact(sim, order, 11);
        Assert.True(engagement.Insertion.OrderId == order.Id && engagement.Point.Equals(order.SealRing) && engagement.Contacts.Single() == Sub(sim), "her contact, the ring its centre");
        Assert.True(engagement.EnemySideId == Red && engagement.Announcement.StartsWith("SEAL insertion: Omaha SSN-692"), engagement.Announcement);
        List<Mover> ours = sim.Battles.InReach(engagement, Blue);
        Assert.True(ours.Count == 1 && ours[0] == Sub(sim), $"our side is her group alone ({ours.Count})");
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Started, "started");
    }

    // ((Only boats the player orders himself) In Theatre Commander (Career: InCareerACommandersBoatPassingByDoesNotStartIt) a group one of his commanders runs (Automatic) starts nothing passing within 12 nm, and
    // the paper's reach and the planner's list never name it.)
    public static void ACommandersBoatPassingByDoesNotStartIt()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        CommandNode node = tree.NodeOf(Sub(sim).Id);
        Assert.True(node != null, "(her node in the command tree)");
        tree.Set(node, Automation.Automatic);
        Assert.True(tree.Automatic(Sub(sim).Id), "(her commander runs her)");
        Assert.True(sim.Admiralty.SealReach(order).Count == 0 && sim.Admiralty.SealWithinReach(order) == "No submarine of ours can reach it in time.", "the paper names no boat he can't order");
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 6);
        Sub(sim).Route.Clear();
        Assert.True(sim.Admiralty.SealContact() == null, "a commander's boat 6 nm off the ring opens nothing");
        Assert.True(sim.Admiralty.SealLine(order).EndsWith("no boat near yet"), sim.Admiralty.SealLine(order));
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.UnderWay && order.Status == OrderStatus.Active, "the order runs on, open");
        // (The planner, the order out of the way: no coast listed for a commander's boat alone.)
        order.Status = OrderStatus.Cancelled;
        sim.Admiralty.SpotOf(Korsakov(sim), true);
        Assert.True(!sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion).Any(), "the planner lists no coast for a commander's boat alone");
    }

    public static void HisOwnBoatStillStartsIt()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        // (Her commander's at first, but his own order (Move) took her off him: CommandTree.Detach.)
        tree.Set(tree.NodeOf(Sub(sim).Id), Automation.Automatic);
        Assert.True(tree.Detach(sim.State, Sub(sim).Id) && !tree.Automatic(Sub(sim).Id), "(his order makes her his)");
        Assert.True(sim.Admiralty.SealReach(order).Count == 1, "in the paper's reach");
        Engagement engagement = Contact(sim, order, 6);
        Assert.True(engagement.Insertion.OrderId == order.Id && engagement.Contacts.Single() == Sub(sim), "his boat opens it");
    }

    public static void TheContactStepOpensItAsAnImportantBattle()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 6);
        Sub(sim).Route.Clear();
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.State.PendingEngagement?.Insertion?.OrderId == order.Id, "the step opens it");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("SEAL insertion:") && m.Stop == FastForwardStop.ImportantBattle), "told, an important battle");
    }

    public static void AMixedGroupIsToldOnce()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Sub(sim).Ships.Add(new Hull { Id = 7702, Name = "Knox FF-1053", UnitIni = "usn_ff_knox" });
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 5);
        Assert.True(sim.Admiralty.SealContact() == null && sim.Admiralty.SealContact() == null, "no contact with surface ships in company");
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("can't go in off Korsakov with surface ships")) == 1, "told once");
    }

    public static void ItIsNeverAutoResolvedNorLeftToACommander()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Engagement engagement = Contact(sim, order);
        Assert.True(!CommandBattles.Commanders(sim.State, engagement) && !CommandBattles.LeaveToCommanders(sim, engagement), "not its commanders'");
        Assert.True(CommandBattles.Settle(sim, engagement) == null && sim.State.PendingEngagement == engagement && order.Status == OrderStatus.Active, "Settle refuses it");
        sim.State.PendingEngagement = null;
        FastForward run = FastForward.Start(sim, new FastForwardStops { ImportantBattle = false, AnyContact = false, Admiralty = false }, FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, $"(started: {refused})");
        sim.State.PendingEngagement = engagement;
        run.Run(0, null, 1000);
        Assert.True(run.Record.Stop == FastForwardStop.ImportantBattle && sim.State.PendingEngagement == engagement && order.Status == OrderStatus.Active,
            $"the fast-forward stops on it whatever its stops say ({run.Record.Stop})");
    }

    public static void BreakingOffKeepsTheOrderAndNeedsTheBoatOutAndBack()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Engagement engagement = Contact(sim, order);
        Assert.True(sim.Admiralty.SealBreakOff(engagement) == null && sim.State.PendingEngagement == null, "broken off, no battle");
        Assert.True(order.Status == OrderStatus.Active && order.SealStoodOff && sim.State.Messages.Last().Text.Contains("is broken off"), "the order open, she stands off");
        Assert.True(sim.Admiralty.SealContact() == null, "no new contact while she is still within 12 nm");
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 20);
        Assert.True(sim.Admiralty.SealContact() == null && !order.SealStoodOff, "out beyond 12 nm: ready again");
        Assert.True(Contact(sim, order).Insertion.OrderId == order.Id, "back in: a new contact");
    }

    // --- The tiers -----------------------------------------------------------------------------------------------------------------------------------

    public static void TheTeamAwayAndTheBoatOutPays()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        int points = sim.State.PointsOf(Blue), renown = sim.State.RenownOf(Blue);
        Fight(sim, Contact(sim, order), teamAway: true);
        Assert.True(order.Status == OrderStatus.Completed && !order.SealPart && order.Progress == 1, $"carried out ({order.Status})");
        Assert.True(sim.State.PointsOf(Blue) == points + 100 && sim.State.RenownOf(Blue) == renown + 80, "paid");
        Assert.True(sim.State.Seal.ReconOrderId == order.Id && sim.State.Seal.ReconUntil == sim.State.Now.AddDays(3) && sim.Admiralty.InsertionReconUntil(order.Id) == sim.State.Now.AddDays(3), "3 days of eyes ashore");
        Assert.True(order.StrikeResult == order.SiteDid && sim.State.Seal.NextOffer == sim.State.Now.AddDays(7), "the target hit; the next a week on");
        OrderOutcome paper = sim.State.Outcomes.Last(o => o.OrderId == order.Id);
        Assert.True(!paper.Part && paper.Why.Contains("Omaha SSN-692 put the SEAL team ashore off Korsakov and got out"), paper.Why);
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Done && sim.Admiralty.InsertionTeamAway(order.Id), "done, the team away");
    }

    public static void SunkAfterTheTeamWentPaysNothingButStands()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        int points = sim.State.PointsOf(Blue), renown = sim.State.RenownOf(Blue);
        Fight(sim, Contact(sim, order), teamAway: true, sunk: true);
        Assert.True(order.Status == OrderStatus.Completed && order.SealPart && sim.State.PointsOf(Blue) == points && sim.State.RenownOf(Blue) == renown, "in part: no pay");
        Assert.True(sim.State.Seal.ReconOrderId == order.Id && order.StrikeResult != null, "the recon and the target stand");
        OrderOutcome paper = sim.State.Outcomes.Last(o => o.OrderId == order.Id);
        Briefing b = OutcomePaper.Of(sim.State, paper);
        Assert.True(paper.Part && OutcomePaper.Heading(paper) == "ORDER PARTLY CARRIED OUT" && b.Sections.SelectMany(s => s.Lines).Contains("No pay: the boat was lost."), "its paper says so");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("was lost") && m.Text.EndsWith("No pay.")), "and its message");
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Part, "part");
    }

    public static void FoundBeforeTheTeamWentFails()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        int renown = sim.State.RenownOf(Blue);
        Fight(sim, Contact(sim, order), teamAway: false, blown: true);
        Assert.True(order.Status == OrderStatus.Failed && sim.State.RenownOf(Blue) == Math.Max(0, renown - 15), "failed on the spot, -15 renown");
        Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("was blown"), "its paper");
        Assert.True(sim.State.Seal.ReconOrderId == 0 && sim.State.Seal.NextOffer == sim.State.Now.AddDays(7), "no recon; the week's gap");
    }

    // ((1.0.1, a player: the raft capsized, the team lost, the op still a success) The team away but its raft lost before the beach: failed,
    // no pay, no eyes ashore, no target hit.
    public static void TheRaftLostBeforeTheBeachFails()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        int points = sim.State.PointsOf(Blue);
        Fight(sim, Contact(sim, order), teamAway: true, teamLost: true);
        Assert.True(order.Status == OrderStatus.Failed && sim.State.PointsOf(Blue) == points, $"failed, unpaid ({order.Status})");
        Assert.True(sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("raft was lost off Korsakov before it reached the beach"), "its paper");
        Assert.True(sim.State.Seal.ReconOrderId == 0 && order.StrikeResult == null, "no recon, no target hit");

        // (The battle left with the raft still on its way in: no landing, failed the same.)
        CampaignSim left = World();
        AdmiraltyOrder leftOrder = Underway(left);
        points = left.State.PointsOf(Blue);
        Fight(left, Contact(left, leftOrder), teamAway: true, raftUnderway: true);
        Assert.True(leftOrder.Status == OrderStatus.Failed && left.State.PointsOf(Blue) == points, $"left with the raft on its way: failed, unpaid ({leftOrder.Status})");
        Assert.True(left.State.Outcomes.Last(o => o.OrderId == leftOrder.Id).Why.Contains("raft still on its way in: the team never landed")
                    && left.State.Seal.ReconOrderId == 0 && leftOrder.StrikeResult == null, "its paper; no recon, no target hit");

        // (The boat sunk after the team left, the raft still on its way in: failed, its paper says why.)
        CampaignSim sunk = World();
        AdmiraltyOrder sunkOrder = Underway(sunk);
        points = sunk.State.PointsOf(Blue);
        Fight(sunk, Contact(sunk, sunkOrder), teamAway: true, sunk: true, raftUnderway: true);
        string why = sunk.State.Outcomes.Last(o => o.OrderId == sunkOrder.Id).Why;
        Assert.True(sunkOrder.Status == OrderStatus.Failed && sunk.State.PointsOf(Blue) == points && !sunkOrder.SealPart, $"failed, unpaid, not a part success ({sunkOrder.Status})");
        Assert.True(why.Contains("was lost off Korsakov, which ended the battle") && why.Contains("raft still on its way in: the team never landed"), why);
    }

    // ((1.0.1, a player: the boat dragged inside the ring on the Deploy tab) In the insertion's battle the boat starts where she is, wherever
    // the deployment put her; her first course stays the player's.
    public static void TheBoatStartsWhereSheIsInHerInsertion()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Engagement engagement = Contact(sim, order);
        GeoPoint at = Sub(sim).Position;
        Assert.True(Battles.DeployLocked(engagement) && !Battles.DeployLocked(new Engagement()), "locked in an insertion only");
        var deployment = new Deployment();
        deployment.TaskForces.Add(Sub(sim));
        deployment.Placements[Sub(sim).Id] = new Placement { Position = engagement.Insertion.Ring, Waypoint = engagement.Insertion.WayOut };
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit boat = plan.Units.First(u => engagement.Insertion.Boats.Contains(u.Tag));
        Assert.True(GeoPoint.DistanceNm(boat.Position, at) < 0.05, $"where she is, not in the ring ({GeoPoint.DistanceNm(boat.Position, engagement.Insertion.Ring):0.0} nm from it)");
        Assert.True(boat.Waypoint is GeoPoint first && GeoPoint.DistanceNm(first, engagement.Insertion.WayOut) < 0.05, "her first course his");
    }

    public static void SunkBeforeTheTeamWentFails()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Fight(sim, Contact(sim, order), teamAway: false, sunk: true);
        Assert.True(order.Status == OrderStatus.Failed && sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.Contains("was lost off Korsakov before the team could go"), "failed");
    }

    public static void LeftBeforeTheTeamWentStaysOpen()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Fight(sim, Contact(sim, order), teamAway: false);
        Assert.True(order.Status == OrderStatus.Active && order.SealStoodOff && sim.State.Messages.Last().Text.Contains("did not go"), "no failure: open, she stands off");
        Assert.True(sim.Admiralty.SealContact() == null, "no new contact until she has been out and back");
    }

    public static void TimeRunsOutFails()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Underway(sim);
        Pass(sim, 121);
        Assert.True(order.Status == OrderStatus.Failed && sim.State.Outcomes.Last(o => o.OrderId == order.Id).Why.EndsWith("with the team not ashore."), "failed at its deadline");
        // (Its battle waiting holds the deadline.)
        CampaignSim waiting = World();
        AdmiraltyOrder held = Underway(waiting);
        Contact(waiting, held);
        Pass(waiting, 121);
        Assert.True(held.Status == OrderStatus.Active, "not while its battle waits for the player");
    }

    // --- What the team does -----------------------------------------------------------------------------------------------------------------------------

    public static void EachTargetDoesWhatItsLandSiteDoes()
    {
        CampaignSim sim = World(alone: true);
        CampaignState state = sim.State;
        BaseDefinition k = Korsakov(sim);
        foreach (LandTargetKind kind in Admiralty.SealKinds)
        {
            var (order, refused) = sim.Admiralty.RaiseInsertion(Sub(sim).Id, "korsakov", offer: false);
            Assert.True(order != null, $"{kind}: raised ({refused})");
            var (type, effect, did) = LandSites.Words(kind, place: k.name);
            order.StrikeTarget = kind;
            order.SiteName = $"Korsakov {type}";
            order.SiteDid = did;
            order.SiteHolder = Red;
            order.SiteBaseId = k.id;
            BaseStock stock = state.StockOf(k.id);
            stock.ShipFuelT = 1000;
            stock.Add("Bomb", 100 - stock.AmmoOf("Bomb"));
            Fight(sim, Contact(sim, order), teamAway: true);
            Assert.True(order.Status == OrderStatus.Completed && order.StrikeResult == did, $"{kind}: carried out");
            switch (kind)
            {
                case LandTargetKind.EarlyWarningRadar:
                    var outs = new HashSet<string>();
                    Assert.True(LandSites.RadarsOut(state, Red, outs) && outs.Contains(k.id), "radar: Korsakov's air sight down");
                    break;
                case LandTargetKind.CoastalMissileSite:
                    Assert.True(LandSites.BatteriesSilent(state, k), "coastal missile site: its batteries silent");
                    break;
                case LandTargetKind.DryDock:
                    Assert.True(LandSites.RepairsStoppedUntil(state, k.id) == state.Now.AddDays(4), "dry dock: repairs stopped 4 days");
                    break;
                case LandTargetKind.SubmarineRadio:
                    Assert.True(LandSites.SubmarinesDeaf(state, Red), "submarine radio: red's boats deaf");
                    break;
                case LandTargetKind.FuelFarm:
                    Assert.True(Math.Abs(stock.ShipFuelT - 700) < 1e-6, $"fuel farm: 30 % burnt ({stock.ShipFuelT})");
                    break;
                case LandTargetKind.AmmunitionStore:
                    Assert.True(stock.AmmoOf("Bomb") == 70, $"ammunition store: 30 % gone ({stock.AmmoOf("Bomb")})");
                    break;
            }
            Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 100);
        }
        // (The running ones end as land sites' do: 48 h for the radar, the batteries and the radio, 4 days for the dock.)
        state.Now = state.Now.AddHours(49);
        LandSites.Tidy(state);
        Assert.True(!LandSites.BatteriesSilent(state, k) && !LandSites.SubmarinesDeaf(state, Red) && LandSites.RepairsStoppedUntil(state, k.id) != null, "48 h over; the dock still stopped");
        state.Now = state.Now.AddDays(3);
        LandSites.Tidy(state);
        Assert.True(LandSites.RepairsStoppedUntil(state, k.id) == null, "the dock open again after 4 days");
    }

    public static void TheTeamSeesPortsAndLandNotShipsAtSea()
    {
        CampaignSim sim = World(fog: true);
        CampaignState state = sim.State;
        AdmiraltyOrder order = Underway(sim);
        Fight(sim, Contact(sim, order), teamAway: true);
        Sub(sim).Position = new GeoPoint(30, 140);
        // (An enemy group at sea inside the circle, one in port at Korsakov.)
        GeoPoint k = state.Position(Korsakov(sim));
        var atSea = new TaskForce { Id = state.NextId(), Name = "Kresta Group", SideId = Red, Nation = "Soviet", Position = GeoPoint.Offset(k, 200, 40) };
        atSea.Ships.Add(new Hull { Id = 7901, Name = "Admiral Zozulya", UnitIni = "wp_cg_kresta1" });
        state.TaskForces.Add(atSea);
        sim.Detection.Update();
        sim.Invasions.LookAtBases(Blue);
        SideIntel intel = state.IntelOf(Blue);
        Assert.True(intel.Bases.TryGetValue("korsakov", out BaseSighting seen) && seen.ForcesAt == state.Now && seen.LandBy == "the SEAL team ashore", "Korsakov looked at by the team");
        BaseDefinition farther = state.Definition.bases.First(b => state.OwnerOf(b.id) == Red && GeoPoint.DistanceNm(state.Position(b), k) > 150);
        Assert.True(!intel.Bases.ContainsKey(LandSites.PlaceKey(state, farther)), $"{farther.name}, beyond 100 nm, not");
        Assert.True(sim.Detection.RecceOf(Blue).Any(r => r.At.Equals(order.SealRing) && r.Nm == 100), "the land within 100 nm cleared (the recce)");
        Assert.True(!intel.Contacts.ContainsKey(atSea.Id), "the ship at sea stays in the fog");
    }

    public static void TheWatchEndsAfterThreeDaysAsLastSeen()
    {
        CampaignSim sim = World(fog: true);
        CampaignState state = sim.State;
        AdmiraltyOrder order = Underway(sim);
        Fight(sim, Contact(sim, order), teamAway: true);
        Sub(sim).Position = new GeoPoint(30, 140);
        sim.Invasions.LookAtBases(Blue);
        DateTime looked = state.Now;
        Pass(sim, 73);
        sim.Invasions.LookAtBases(Blue);
        Assert.True(!Admiralty.SealReconOn(state, Blue) && !sim.Detection.RecceOf(Blue).Any(r => r.Nm == 100), "over after 3 days");
        BaseSighting seen = state.IntelOf(Blue).Bases["korsakov"];
        Assert.True(seen.ForcesAt <= looked.AddDays(3) && seen.ForcesBy == "the SEAL team ashore", "Korsakov as last seen by the team");
        Assert.True(state.Messages.Count(m => m.Text.Contains("has gone quiet")) == 1, "its end told once");
    }

    // --- Career --------------------------------------------------------------------------------------------------------------------------------------

    private static CampaignSim Career(CommandLevel? level = null)
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        state.Player = PlayerCommander.Make(state.Definition, CampaignMode.Career, "US", "James Harlan", "submarine");
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        CommandNode node = level == null ? state.Command.NodeOf(Sub(sim).Id) : state.Command.Nodes.First(n => n.Level == level);
        string refused = DynamicCampaignMod.Core.Sim.Career.SetPlayerNode(state, node, tell: false);
        Assert.True(refused == null, refused);
        return sim;
    }

    public static void ACaptainsIsUnderWayAndThePartTierPaysNoPoints()
    {
        CampaignSim sim = Career();
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Active, "a captain's is under way on receipt");
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Fight(sim, Contact(sim, order), teamAway: true, sunk: true);
        Assert.True(order.SealPart && sim.State.Service.Events.Sum(e => e.Points) == before, "in part: no promotion points, no penalty");
    }

    // (The rule has no Career exception: only boats you order yourself.) At a Career fleet post a boat inside it that one of his commanders
    // runs (her node set Automatic) starts nothing passing within 12 nm, and the paper's reach never names her; the twin of ACommandersBoatPassingByDoesNotStartIt.
    public static void InCareerACommandersBoatPassingByDoesNotStartIt()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        state.Player = PlayerCommander.Make(state.Definition, CampaignMode.Career, "US", "James Harlan", "submarine");
        state.Mode = CampaignMode.Career;
        CommandTree tree = state.Command;
        tree.Sync(state);
        CommandNode fleet = tree.FleetOf(tree.NodeOf(Sub(sim).Id));
        Assert.True(fleet != null, "(her fleet in the command tree)");
        string refused = DynamicCampaignMod.Core.Sim.Career.SetPlayerNode(state, fleet, tell: false);
        Assert.True(refused == null, refused);
        AdmiraltyOrder order = Offered(sim);
        if (order.Status != OrderStatus.Active)
            Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "(accepted)");
        Assert.True(!tree.Automatic(Sub(sim).Id) && sim.Admiralty.SealReach(order).Count == 1, "(inside his post she is his own at first)");
        tree.Set(tree.NodeOf(Sub(sim).Id), Automation.Automatic);
        Assert.True(tree.Automatic(Sub(sim).Id), "(her commander runs her)");
        Assert.True(sim.Admiralty.SealReach(order).Count == 0, "the paper names no boat he can't order");
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 6);
        Sub(sim).Route.Clear();
        Assert.True(sim.Admiralty.SealContact() == null, "a commander's boat 6 nm off the ring opens nothing");
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.UnderWay && order.Status == OrderStatus.Active, "the order runs on, open");
    }

    public static void AnAirBasePostNeverGetsOne()
    {
        CampaignSim sim = Career(CommandLevel.Base);
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null, "never to an air base's post");
    }

    // --- The planner and the hand-down ------------------------------------------------------------------------------------------------------------------

    public static void MultiplayerSurveyedCoastsAreReviewedWithoutSharingHiddenTargetsOrTerrain()
    {
        const OperationTemplate type = OperationTemplate.SealInsertion;
        foreach (bool changed in new[] { true, false })
        {
            var sim = World(fog: true);
            var guest = World(fog: true);
            GuestProjection.UseDirectCommand(sim);
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            long now = 0;
            var seat = guest.RemoteSeat = new MapClient(() => now);
            var link = new CampaignLink(sim, () => now);
            var stream = new MapUpdates();
            var projection = new GuestProjection();
            void Sync()
            {
                now += 100;
                var map = stream.Publish(link.Capture("Map", true, 0), now);
                Assert.True(seat.Apply(MultiplayerLagTests.Transfer(map, true, out _)), "coast map");
                projection.Apply(guest, seat.Frame);
                Assert.True(seat.Displayed(seat.Frame), "coast presentation");
            }
            var spot = sim.Admiralty.SpotOf(Korsakov(sim), true);
            int surveys = sim.Admiralty.SealSurveys;
            link.Refresh(stream, seat.RequestRefresh().SyncId);
            Sync();
            Assert.True(guest.Admiralty.SharedCoasts == null, "no terrain or target search during routine publication");
            seat.PlanningCoasts();
            var proof = seat.DisplayAcknowledgement();
            Assert.True(proof.PlanCoasts && link.Handle(proof, "Map").Error == null, "host receives planner interest with display proof");
            Sync();
            var target = guest.Admiralty.PlanTargets(type).Single();
            var draft = guest.Admiralty.Draft(type, target);
            var shown = draft.Phases.Single();
            var actual = sim.Admiralty.Draft(type, sim.Admiralty.PlanTargets(type).Single()).Phases.Single();
            Assert.True(actual.SiteName != null && shown.SiteName == actual.SiteName && shown.SiteEffect == actual.SiteEffect &&
                shown.SealRing.Equals(actual.SealRing) && shown.SealTeam == actual.SealTeam &&
                shown.SealSiteAt.Equals(default(GeoPoint)) && shown.SealWayOut.Equals(default(GeoPoint)) &&
                guest.State.Seal.Spots.Count == 0 && guest.Admiralty.SealSurveys == 0 && sim.Admiralty.SealSurveys == surveys,
                "same public target and effects, no private search or new survey");
            var request = seat.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = "plan", Key = target.Key, Count = (int)type,
                Expected = SharedPlanning.InsertionTerms(draft), Hours = new[] { shown.DurationHours }, Areas = new[] { shown.Area } });
            if (changed) spot.Ring = GeoPoint.Offset(spot.Ring, 90, 1);
            var reply = link.Handle(MultiplayerLagTests.Transfer(new MapMessage { Request = request }, false, out _).Request, "Map");
            if (changed)
                Assert.True(reply.Conflict && reply.Refresh && !sim.Admiralty.SealsOpen.Any(),
                    "a new ring requires review before the operation can start");
            else
                Assert.True(reply.Error == null && sim.Admiralty.SealsOpen.Single().SiteName == shown.SiteName,
                    "the host issues exactly the reviewed mission");
            now += 4100;
            var cleared = MapAdmiralty.Decode(guest, link.Capture("Map", true, 0).Admiralty);
            Assert.True(cleared.Coasts == null, "unrenewed planner interest expires");
        }
    }

    public static void MultiplayerTheReconnaissanceWatchKeepsItsExactExpiryAndLocation()
    {
        var host = World(fog: true);
        var guest = World(fog: true);
        var s = host.State;
        s.Seal.ReconAt = s.Position(Korsakov(host));
        s.Seal.ReconTeam = "Team";
        s.Seal.ReconOrderId = s.NextId();
        s.Seal.ReconUntil = s.Now.AddDays(Admiralty.SealReconDays);
        s.Seal.NextOffer = s.Now.AddDays(Admiralty.SealGapDays);
        var pair = new MultiplayerJointOrdersTests.Pair(host, guest);
        Assert.True(guest.Admiralty.SealWatch().Value.Equals(host.Admiralty.SealWatch().Value) &&
            guest.State.Seal.NextOffer == s.Seal.NextOffer && guest.Admiralty.SealPlanRefused() != null &&
            guest.State.Seal.ReconBaseId == null, "only the public team and land watch");
        s.Seal.ReconAt = GeoPoint.Offset(s.Seal.ReconAt, 60, 18);
        pair.Sync();
        Assert.True(Admiralty.SealRecce(guest.State, Blue).Single().At.Equals(s.Seal.ReconAt) &&
            !Admiralty.SealRecce(guest.State, Red).Any(), "same-order change follows the exposed ring");
        s.Now = s.Seal.ReconUntil;
        pair.Sync();
        Assert.True(guest.Admiralty.SealWatch() == null && !Admiralty.SealRecce(guest.State, Blue).Any() &&
            guest.State.Seal.ReconOrderId == 0 && guest.State.Seal.ReconTeam == null, "end at the boundary, even after the order is gone");
    }

    public static void ItCanBePlannedAndNotHanded()
    {
        CampaignSim sim = World();
        Assert.True(sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion).Count == 0, "no coast surveyed yet: nothing listed (the planner never surveys)");
        sim.Admiralty.SpotOf(Korsakov(sim), true);
        PlanTarget target = sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion).Single();
        Assert.True(target.BaseId == "korsakov" && target.Key == "seal:korsakov", target.Key);
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.SealInsertion, target);
        Assert.True(draft != null && draft.Phases.Single().Kind == OrderKind.SealInsertion && draft.Phases[0].SiteName != null, "one phase, the staff's target there");
        PlanResult issued = sim.Admiralty.Issue(draft);
        Assert.True(issued.Done && sim.Admiralty.SealsOpen.Count() == 1, issued.Text);
        Assert.True(!sim.Admiralty.CanHandDown(issued.Operation), "never handed to a commander");
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null, "it is the side's one open");
    }

    // A planned insertion carried out in part pays nothing either: not its phase, not its operation's bonus, no war will, and its paper says "partly".
    private static (CampaignSim Sim, AdmiraltyOperation Operation, AdmiraltyOrder Phase) Planned(CampaignSim sim)
    {
        sim.Admiralty.SpotOf(Korsakov(sim), true);
        PlanResult issued = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.SealInsertion, sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion).Single()));
        Assert.True(issued.Done, issued.Text);
        AdmiraltyOrder phase = sim.Admiralty.SealsOpen.Single();
        Assert.True(phase.OperationId == issued.Operation.Id && phase.Status == OrderStatus.Active, "(its one phase under way)");
        return (sim, issued.Operation, phase);
    }

    public static void APlannedOneInPartPaysNothing()
    {
        var (sim, operation, phase) = Planned(World());
        CampaignState state = sim.State;
        Assert.True(operation.BonusPoints > 0, "(a bonus to lose)");
        int points = state.PointsOf(Blue), renown = state.RenownOf(Blue);
        int changes = state.WarWill.Changes.Count;
        Fight(sim, Contact(sim, phase), teamAway: true, sunk: true);
        Assert.True(phase.SealPart && operation.Status == OrderStatus.Completed, $"carried out in part ({operation.Status})");
        Assert.True(state.PointsOf(Blue) == points && state.RenownOf(Blue) == renown, $"no points, no renown ({state.PointsOf(Blue) - points}, {state.RenownOf(Blue) - renown})");
        Assert.True(!state.WarWill.Changes.Skip(changes).Any(c => c.SideId == Blue && c.Kind == WarWillCause.Operation), "no war will for the operation (the boat's loss is the battle's)");
        OrderOutcome paper = state.Outcomes.Last(o => o.OperationId == operation.Id);
        Briefing b = OutcomePaper.Of(state, paper);
        Assert.True(paper.Part && OutcomePaper.Heading(paper) == "ORDER PARTLY CARRIED OUT" && !b.Subject.Contains("ACCOMPLISHED")
                    && b.Sections.SelectMany(s => s.Lines).Contains("No pay: the boat was lost."), "its paper says so");
    }

    // Called off, a planned insertion's phase never reaches End: the week's gap is still set.
    public static void APlannedOneCalledOffStillWaitsAWeek()
    {
        var (sim, operation, phase) = Planned(World());
        PlanResult off = sim.Admiralty.CallOff(operation);
        Assert.True(off.Done && phase.Status == OrderStatus.Cancelled, off.Text);
        Assert.True(sim.State.Seal.NextOffer == sim.State.Now.AddDays(7), $"none for 7 days after, called off too ({sim.State.Seal.NextOffer})");
        sim.State.Seal.NextLook = default;
        Assert.True(sim.Admiralty.OfferSealInsertion(Blue) == null, "no new one at once");
    }

    public static void APlannedOneInPartGivesNoPromotionPoints()
    {
        var (sim, operation, phase) = Planned(Career(CommandLevel.Fleet));
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Fight(sim, Contact(sim, phase), teamAway: true, sunk: true);
        Assert.True(phase.SealPart && operation.Status == OrderStatus.Completed && sim.State.Service.Events.Sum(e => e.Points) == before,
            $"in part: no promotion points ({sim.State.Service.Events.Sum(e => e.Points) - before})");
    }

    // --- The tutorial's entry -------------------------------------------------------------------------------------------------------------------------

    public static void TheTutorialRaisesExactlyOne()
    {
        CampaignSim sim = World(alone: true);
        CampaignState state = sim.State;
        state.OffersHeld = true;
        Assert.True(sim.Admiralty.RaiseInsertion(Sub(sim).Id, "vladivostok_no_such").Refused != null, "not an enemy base");
        var (order, refused) = sim.Admiralty.RaiseInsertion(Sub(sim).Id, "korsakov", offer: false);
        Assert.True(order != null && order.SealGroupId == Sub(sim).Id && sim.Admiralty.InsertionStage(order.Id) == SealStage.UnderWay, refused);
        Assert.True(sim.Admiralty.RaiseInsertion(Sub(sim).Id, "korsakov").Refused != null, "one at a time");
        int orders = state.AdmiraltyOrders.Count;
        for (int i = 0; i < 288; i++)
        {
            state.NextIntelWatch = state.Now;
            state.NextAdmiraltyOrder = state.NextOperation = state.Now;
            Pass(sim, 1.0 / 6);
            if (order.Status != OrderStatus.Active)
                break;
        }
        Assert.True(state.AdmiraltyOrders.Count == orders && !state.Operations.Any(o => o.Status == OrderStatus.Offered), "no other offer while held");
        Engagement engagement = Contact(sim, order);
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Started, "started");
        Fight(sim, engagement, teamAway: true);
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Done && sim.Admiralty.InsertionReconUntil(order.Id) != null, "done, watching");
    }

    // The hold stops the offers only: in Career the watch still marks who took part (and sends lent ships back).
    public static void TheHoldKeepsTheWatchsBookkeeping()
    {
        CampaignSim sim = Career();
        CampaignState state = sim.State;
        state.OffersHeld = true;
        var (order, refused) = sim.Admiralty.RaiseInsertion(Sub(sim).Id, "korsakov", offer: false);
        Assert.True(order != null, refused);
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 20);
        Sub(sim).Route.Clear();
        state.NextIntelWatch = state.Now;
        sim.Admiralty.Update(1.0 / 6);
        Assert.True(order.TookPart, "her part in it marked while the offers are held");
    }

    // --- The save ------------------------------------------------------------------------------------------------------------------------------------

    private static CampaignState Reloaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = DateTime.UtcNow };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(refused == null, refused);
        return loaded;
    }

    public static void ItSurvivesASaveAtEveryStage()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        CampaignState offered = Reloaded(sim);
        AdmiraltyOrder back = offered.AdmiraltyOrders.First(o => o.Id == order.Id);
        Assert.True(back.Kind == OrderKind.SealInsertion && back.SealRing.Equals(order.SealRing) && back.SiteName == order.SiteName && back.StrikeTarget == order.StrikeTarget && back.SealTeam == "SEAL team",
            "offered: its ring, its target, its team");
        Assert.True(offered.Seal.Spots["korsakov"].Ring.Equals(order.SealRing), "the survey kept");
        sim.Admiralty.Accept(order);
        Engagement engagement = Contact(sim, order);
        CampaignState waiting = Reloaded(sim);
        Assert.True(waiting.PendingEngagement?.Insertion?.OrderId == order.Id && waiting.PendingEngagement.Contacts.Single().Id == Sub(sim).Id, "its battle waiting");
        sim.Admiralty.SealBreakOff(engagement);
        Assert.True(Reloaded(sim).AdmiraltyOrders.First(o => o.Id == order.Id).SealStoodOff, "stood off");
        Sub(sim).Position = GeoPoint.Offset(order.SealRing, 180, 30);
        sim.Admiralty.SealContact();
        Fight(sim, Contact(sim, order), teamAway: true);
        CampaignState done = Reloaded(sim);
        Assert.True(done.Seal.ReconOrderId == order.Id && done.Seal.ReconUntil == sim.State.Seal.ReconUntil && done.Seal.NextOffer == sim.State.Seal.NextOffer && done.Seal.ReconTeam == "SEAL team",
            "the watch and the gap");
    }

    // --- Performance and a campaign without one ---------------------------------------------------------------------------------------------------------

    public static void TheSurveyStaysOffTheStep()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        int surveys = sim.Admiralty.SealSurveys;
        Assert.True(surveys >= 1 && surveys <= Admiralty.SealSurveysALook, $"one coast surveyed at that look ({surveys})");
        sim.Admiralty.Accept(order);
        for (int i = 0; i < 30; i++)
        {
            sim.Admiralty.SealContact();
            sim.Invasions.LookAtBases(Blue);
            sim.Admiralty.SealLine(order);
            sim.Admiralty.PlanTargets(OperationTemplate.SealInsertion);
        }
        Assert.True(sim.Admiralty.SealSurveys == surveys, "the contact step, the bases' look, the map's line and the planner never survey");
        sim.Admiralty.Decline(order);
        CampaignSim many = World(alone: true);
        for (int i = 0; i < 6; i++)
        {
            many.State.Seal.NextLook = default;
            many.Admiralty.OfferSealInsertion(Blue);
            if (many.Admiralty.SealsOpen.Any())
                break;
        }
        Assert.True(many.Admiralty.SealSurveys <= 6 * Admiralty.SealSurveysALook, $"at most one coast a look ({many.Admiralty.SealSurveys})");
    }

    // ((Open point 4 (a)) The spots baked once by tools/SealBake: read, never surveyed; every campaign has its file, a ring off nearly every port, the tutorial's Novorossiysk among them.
    public static void TheBakedSpotsAreReadAndNeverSurveyed()
    {
        CampaignSim sim = World(baked: true);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(sim.Admiralty.SealSurveys == 0 && sim.State.Seal.Spots.Count == 0, "read from the bake: no survey, nothing in the save");
        double off = GeoPoint.DistanceNm(order.SealRing, order.SealBeach);
        Assert.True(off >= SealInsertions.LeastOffLandNm - 0.5 && off <= SealInsertions.MostOffLandNm + 0.5 && GeoPoint.DistanceNm(order.SealRing, sim.State.Position(Korsakov(sim))) <= SealInsertions.MostFromBaseNm + 1,
            $"Korsakov's real ring ({off:0.0} nm off the beach)");
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition c = CampaignDefinition.Load(TestPaths.Campaign(id));
            Dictionary<string, SealSpot> spots = Admiralty.ReadBakedSpots(c.FilePath);
            List<BaseDefinition> places = c.bases.Select(b => c.ColocatedPort(b) ?? b).Distinct().ToList();
            Assert.True(places.All(p => spots.ContainsKey(p.id)), $"{id}: every place baked ({spots.Count} of {places.Count})");
            Assert.True(places.Where(p => p.kind != BaseKind.AirBase).Count(p => !spots[p.id].None) >= places.Count(p => p.kind != BaseKind.AirBase) * 0.8, $"{id}: a ring off nearly every port");
        }
        Assert.True(!Admiralty.ReadBakedSpots(TestPaths.Campaign("black_sea_1985_tutorial"))["novorossiysk"].None, "the tutorial's lesson has its ring off Novorossiysk");
    }

    public static void NothingChangesWhereNoneIsEverRaised()
    {
        CampaignSim sim = World(unit: "usn_ff_knox", fog: true);
        CampaignState state = sim.State;
        int recce = sim.Detection.RecceOf(Blue).Count;
        for (int i = 0; i < 24; i++)
        {
            state.NextIntelWatch = state.Now;
            Pass(sim, 1);
        }
        Assert.True(state.Seal.Spots.Count == 0 && state.Seal.NextOffer == default && state.Seal.ReconOrderId == 0 && sim.Admiralty.SealSurveys == 0, "no survey, no gap, no watch");
        Assert.True(!state.AdmiraltyOrders.Any(o => o.Kind == OrderKind.SealInsertion) && sim.Detection.RecceOf(Blue).Count == recce, "no order, the recce as it was");
    }
}
