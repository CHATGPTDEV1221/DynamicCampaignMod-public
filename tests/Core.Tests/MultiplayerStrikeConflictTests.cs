using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerStrikeConflictTests
{
    private static Decision Attack(TaskForce group) => new Decision
    {
        Kind = "mission", Key = "seastrike", Id = group.Id, Text = "vladivostok", Count = 2
    };

    public static void BothCommandersMustReviewTheMagazineAfterASalvo()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var (host, group) = MultiplayerSyncTests.AtSea();
            group.Ships[0].Ammo["tlam"] = 4;
            var pair = new Pair(host);
            var copy = (TaskForce)pair.Guest.State.Mover(group.Id);
            string shown = DecisionGuard.StrikeTerms(pair.Guest, copy);
            var draft = new MissionIntent(pair.Guest, copy, strikeTerms: shown);
            var course = new MissionIntent(pair.Guest, copy);
            var delayed = pair.Decide(Attack(copy));

            Assert.True(host.Missions.StrikeBase(group, host.State.Base("vladivostok"), 2) == null, "host fired first");
            if (delivered) pair.Sync();
            Assert.True(draft.Current(pair.Guest, copy) != delivered && course.Current(pair.Guest, copy),
                "the visible launch invalidates only the strike preview");
            pair.Refuse(new[] { delayed }, DecisionGuard.Conflict, conflict: true);
            if (!delivered) pair.Sync();
            Assert.True(group.Ships[0].Ammo["tlam"] == 2 && copy.Ships[0].Ammo["tlam"] == 2 &&
                host.State.Salvos.Count(s => s.GroupId == group.Id) == 1, "the other two rounds remain aboard");

            var oldRow = Attack(copy);
            oldRow.Expected = shown;
            pair.Refuse(new[] { pair.Decide(oldRow) }, DecisionGuard.Conflict, conflict: true);
            var local = new MissionIntent(host, group, pair.Link, strikeTerms: DecisionGuard.StrikeTerms(host, group));
            Assert.True(local.Current(host, group, pair.Link), "host reviewed the two remaining rounds");
            var fresh = pair.Decide(Attack(copy));
            Assert.True(pair.Deliver(fresh).Error == null && !local.Current(host, group, pair.Link),
                "the guest launch invalidates the host preview before publication");
            pair.Accept(fresh);
            Assert.True(host.State.Salvos.Count(s => s.GroupId == group.Id) == 2 &&
                copy.Ships[0].Ammo["tlam"] == 0, "a replay of the receipt spends no further rounds");
        }
    }

    public static void MissileReviewChecksTheFiringShipsButIgnoresUnrelatedAmmunition()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        group.Ships[0].Ammo["tlam"] = 4;
        var pair = new Pair(host);
        var omitted = pair.Seat.Request("decision", unitId: group.Id);
        omitted.Type = GuestProjection.Pack(Attack(group));
        pair.Refuse(new[] { omitted }, DecisionGuard.Conflict, conflict: true);
        var moved = pair.Decide(Attack(group));
        group.Ships[0].Ammo["tlam"] -= 2;
        group.Ships[1].Ammo["tlam"] = 2;
        pair.Refuse(new[] { moved }, DecisionGuard.Conflict, conflict: true);
        pair.Sync();

        var fresh = pair.Decide(Attack(group));
        group.Ships[0].Ammo["sam"] = 1;
        group.Position = GeoPoint.Offset(group.Position, 90, 1);
        pair.Accept(fresh);
        Assert.True(group.Ships[0].Ammo["tlam"] == 1 && group.Ships[1].Ammo["tlam"] == 1 &&
            group.Ships[0].Ammo["sam"] == 1, "motion and defensive fire do not block the reviewed strike");
    }

    public static void RailAndSiteStrikesAlsoRequireTheReviewedMissiles()
    {
        CampaignSim World() => LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true).Sim;
        var host = World();
        var site = host.Admiralty.SitesFor("blue", LandTargetKind.AmmunitionStore).First();
        var order = host.Admiralty.OfferSite("blue", site, "Strike", "Site");
        if (order.Status == OrderStatus.Offered)
            Assert.True(host.Admiralty.Accept(order) == null, "active land site");
        var groups = host.State.TaskForces.Where(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0)
            .Take(2).ToArray();
        foreach (var group in groups)
        {
            group.PortId = group.DestinationPortId = null;
            group.Route.Clear();
            group.Ships[0].Ammo["tlam"] = 4;
        }
        groups[0].Position = new GeoPoint(37.6, 124);
        groups[1].Position = GeoPoint.Offset(order.Area, 180, 100);
        var pair = new Pair(host, World());
        MapRequest Rail() => pair.Decide(new Decision
            { Kind = "mission", Key = "seastrikerail", Text = "pyongyang", Id = groups[0].Id, Count = 2 });
        MapRequest Site() => pair.Decide(new Decision
            { Kind = "mission", Key = "seastrike-site", Target = order.Id, Id = groups[1].Id, Count = 2 });
        var held = new[] { Rail(), Site() };
        Assert.True(host.Missions.StrikeRail(groups[0], "pyongyang", 2) == null &&
            host.Missions.StrikeSite(groups[1], order.Id, 2) == null, "first salvos fired");
        pair.Refuse(held, DecisionGuard.Conflict, conflict: true);
        pair.Sync();
        pair.Accept(Rail());
        pair.Accept(Site());
        Assert.True(host.State.Salvos.Count(s => s.RailNodeId == "pyongyang") == 2 &&
            host.State.Salvos.Count(s => s.SiteOrderId == order.Id) == 2, "both refreshed selections can fire");
    }

    public static void RailTargetsReopenOnBothMapsAfterRepairAndClosure()
    {
        CampaignSim World() => GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        var host = World();
        var pair = new Pair(host, World());
        var rail = host.Fronts.Rail;
        var shown = pair.Guest.Fronts.Rail;
        int node = shown.IndexOf("pyongyang"), version = shown.CutVersion;
        var repaired = rail.Cut("pyongyang").Value;
        var opens = repaired.AddHours(LandRail.ClosedAfterRepairHours);
        pair.Sync();
        Assert.True(shown.CutVersion > version && shown.RepairedAt(node) == repaired &&
            shown.ClosedUntil(node) == opens && shown.Describe(node) == rail.Describe(node), "cut while paused");
        version = shown.CutVersion;
        rail.Cut("daejeon");
        rail.Uncut("daejeon");
        pair.Sync();
        host.State.Now = repaired.AddMinutes(-1);
        pair.Sync();
        Assert.True(shown.CutVersion == version && shown.IsCut(node), "only a visible change updates the guest cache");

        // Capture before the hourly prune. A repaired junction is still closed to strikes.
        host.State.Now = repaired;
        pair.Sync();
        Assert.True(!shown.IsCut(node) && shown.Closed(node) && shown.CutVersion > version &&
            !pair.Guest.State.Fronts.RailCuts.ContainsKey("pyongyang"), "repaired without opening the target");
        host.State.Now = opens;
        pair.Sync();
        Assert.True(!shown.Closed(node) && !pair.Guest.State.Fronts.RailClosed.ContainsKey("pyongyang"),
            "the target reopens at the exact expiry");
        rail.Cut("daejeon");
        pair.Sync();
        Assert.True(shown.IsCut(shown.IndexOf("daejeon")), "friendly supply cut");
        rail.Uncut("daejeon");
        pair.Sync();
        Assert.True(!shown.IsCut(shown.IndexOf("daejeon")) && !shown.Closed(shown.IndexOf("daejeon")),
            "cleared while paused");
    }

    public static void InvalidRailStatusCannotAlterTheGuestMap()
    {
        var host = GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        var pair = new Pair(host, GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true));
        var briefing = new MapBriefing();
        string before = briefing.Capture(host)[5];
        host.State.Fronts.RailCuts["unknown"] = host.State.Now.AddHours(1);
        Assert.True(briefing.Capture(host)[5] == before, "unmapped nodes do not travel");
        host.Fronts.Rail.Cut("pyongyang");
        int version = pair.Guest.Fronts.Rail.CutVersion;
        foreach (string id in new[] { "unknown", "pyongyang" })
        {
            var frame = pair.Link.Capture("Map", true, 0);
            var land = MapBriefing.Read<JObject>(frame.Panels[5]);
            land["RailCuts"][id] = host.State.Now.AddHours(id == "unknown" ? 1 : 200);
            frame.Panels[5] = MapBriefing.Compress(GuestProjection.Pack(land));
            bool rejected = false;
            try { new GuestProjection().Apply(pair.Guest, frame); }
            catch (InvalidDataException) { rejected = true; }
            Assert.True(rejected && pair.Guest.Fronts.Rail.CutVersion == version &&
                pair.Guest.State.Fronts.RailCuts.Count == 0 && pair.Guest.State.Fronts.RailClosed.Count == 0,
                "bad target or deadline refused before applying any rail status");
        }
    }
}
