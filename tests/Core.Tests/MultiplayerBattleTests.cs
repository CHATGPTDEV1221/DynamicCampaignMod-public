using System;
using System.Linq;
using System.IO;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerBattleTests
{
    public static void OpposedMissionPreservesTagsAndOmitsPrivateBriefing()
    {
        var sim = TestWorld.NewSim();
        sim.Advance(sim.State.Now.AddHours(1));
        var ours = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        var theirs = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.Orders.Sortie(ours);
        var e = new Engagement { Id = 336, Point = new GeoPoint(27.5, 125.0),
            PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        theirs.Position = GeoPoint.Offset(e.Point, 300, 60);
        var deploy = new Deployment();
        deploy.TaskForces.Add(ours);
        var plan = sim.Battles.Plan(e, deploy);
        plan.Briefing = ContactBriefing.Of(sim, e, deploy);
        plan.Briefings.Add("Secret orders for blue");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-multiplayer-" + Guid.NewGuid().ToString("N"));
        try
        {
            string[] Write(BattleMode mode) => File.ReadAllLines(MissionWriter.Write(plan, "Battle", folder,
                new MissionWriterTests.Stores(), shared: mode));
            var opposed = Write(BattleMode.Opposed);
            Assert.True(opposed.Contains("PlayerTaskforce=Taskforce1") && opposed.Contains("EnemyTaskforce=Taskforce2"),
                "guest perspective cannot change host sides");
            Assert.True(!opposed.Any(line => line.Contains("Secret orders") ||
                line.StartsWith("MissionBriefingLeftPane=") || line.StartsWith("Action_UnitWaypoints=")), "no private orders or forced course");
            var tags = opposed.Where(line => line.StartsWith("CampaignTag=")).ToList();
            Assert.True(tags.Count > 1 && tags.Distinct().Count() == tags.Count, "tagged once");
            var solo = Write(BattleMode.Solo);
            Assert.True(solo.Any(line => line.Contains("Secret orders")) &&
                tags.SequenceEqual(solo.Where(line => line.StartsWith("CampaignTag="))), "solo briefing restored and same readback tags");
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    public static void CooperativeRosterKeepsFriendlyLandSeaAndAirOnThePlayerSide()
    {
        var (sim, plan, _, _) = AirfieldsInBattleTests.World();
        GuestProjection.UseDirectCommand(sim);
        sim.Battles.PlaceFields(plan);
        foreach (var pair in new[] { (BattleUnitKind.Ship, "usn_ff_knox_84"),
            (BattleUnitKind.Submarine, "usn_ssn_los_angeles"), (BattleUnitKind.Land, "us_sam_hawk") })
        {
            plan.Units.Add(new BattleUnit { Tag = "friendly" + pair.Item1, SideId = plan.Engagement.PlayerSideId,
                UnitIni = pair.Item2, Kind = pair.Item1, Position = plan.Engagement.Point,
                GroupId = 8800 + (int)pair.Item1, GroupName = "Friendly " + pair.Item1 });
        }
        var friendly = plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId).ToList();
        foreach (var u in friendly) u.Allied = true;
        var result = BattleSides.Settle(sim, plan, true, () => true);
        Assert.True(!result.Allied && !friendly.Any(u => u.Allied), "no friendly battle AI");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-roster-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var u in friendly) u.Allied = true;
            var path = MissionWriter.Write(plan, "Shared control", folder, commanded: friendly.Select(u => u.GroupId).ToList(),
                shared: BattleMode.Cooperative);
            var ini = AirfieldsInBattleTests.Ini(path);
            Assert.True(friendly.Any(u => u.Kind == BattleUnitKind.Aircraft) && friendly.Any(u => u.Kind == BattleUnitKind.Field),
                "aircraft and fields included");
            foreach (var unit in friendly)
            {
                var row = ini.Single(s => s.Value.TryGetValue("CampaignTag", out var tag) && tag == unit.Tag);
                Assert.True(row.Key.StartsWith("Taskforce1") && !unit.Allied, "player controls " + unit.Kind);
                if (unit.Kind == BattleUnitKind.Field)
                    Assert.True(row.Value.ContainsKey("FlightDeckAIDisabled"), "only players launch friendly aircraft");
            }
            Assert.True(!ini.Keys.Any(k => k.StartsWith("Taskforce3")) && ini.Keys.Any(k => k.StartsWith("Taskforce2")),
                "no allied AI faction, enemy still present");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    public static void HostAndGuestSeatsAreExclusiveInOpposedPlay()
    {
        var battle = new BattleHandoff();
        var e = new Engagement { Id = 7, PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(battle.Begin(e, BattleMode.Cooperative, false) == 0, "a checkpoint must exist");
        int first = battle.Begin(e, BattleMode.Cooperative, true);
        Assert.True(first > 0 && battle.CanCommand(false, "blue") && battle.CanCommand(true, "blue")
            && !battle.CanCommand(true, "red"), "shared side");
        Assert.True(battle.Abort(first), "leave");
        int next = battle.Begin(e, BattleMode.Opposed, true);
        Assert.True(next > first && battle.CanCommand(false, "blue") && battle.CanCommand(true, "red") &&
            !battle.CanCommand(false, "red") && !battle.CanCommand(true, "blue") &&
            !battle.CanCommand(true, "neutral"), "one human on each side");
        Assert.True(!battle.Complete(first, e, () => { }) && !battle.Complete(next, new Engagement { Id = 7 }, () => { }),
            "no stale settlement");
        bool failed = false;
        try { battle.Complete(next, e, () => throw new InvalidOperationException()); }
        catch (InvalidOperationException) { failed = true; }
        Assert.True(failed && !battle.Complete(next, e, () => { }), "partial failures cannot be applied twice");
    }

    public static void PlayedLossAppliesOnceAndSurvivesReload()
    {
        var sim = TestWorld.NewSim(c => c.fogOfWar = false);
        var state = sim.State;
        var ours = state.TaskForces.First(g => g.Name == "DESRON 15");
        var theirs = state.TaskForces.First(g => g.Name == "Frunze Group");
        foreach (var g in new[] { ours, theirs })
        {
            if (!g.AtSea) sim.Orders.Sortie(g);
            g.Route.Clear();
        }
        ours.Position = new GeoPoint(25, 135);
        theirs.Position = GeoPoint.Offset(ours.Position, 90, 60);
        state.TaskForces.RemoveAll(t => t.AtSea && t != ours && t != theirs);
        state.Flights.Clear();
        var e = new Engagement { Id = state.NextId(), Point = GeoPoint.Midpoint(ours.Position, theirs.Position),
            At = state.Now, PlayerSideId = "blue", EnemySideId = "red" };
        e.Contacts.Add(ours);
        e.Contacts.Add(theirs);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        var plan = sim.Battles.Plan(e, deployment);
        var lost = plan.Units.First(u => u.TaskForce == ours);
        var enemy = plan.Units.First(u => u.TaskForce == theirs);
        var exits = plan.Units.Where(u => u != lost && u != enemy).ToDictionary(u => u.Tag, u => u.Position);
        var input = new BattleExit.Readback { Hours = 2, Alive = exits, Ended = exits, Destroyed = new[] { lost.Tag, enemy.Tag } };
        int count = ours.Ships.Count;
        var guard = new BattleHandoff();
        int attempt = guard.Begin(e, BattleMode.Cooperative, true);
        void Apply() => BattleExit.Leave(sim, plan, input);
        Assert.True(guard.Complete(attempt, e, Apply) && !guard.Complete(attempt, e, Apply), "exactly one debrief");
        string save = CampaignSave.Write(state, new CampaignSave.Header
            { CampaignId = state.Definition.Id, Name = "Co-op", CampaignTime = state.Now, PlayerSideId = state.PlayerSideId });
        var loaded = CampaignSave.Read(save, state.Definition, out _, out string error);
        Assert.True(loaded != null && loaded.TaskForces.Single(g => g.Id == ours.Id).Ships.Count == count - 1 &&
            loaded.Reports.Count(r => r.EngagementId == e.Id) == 1, error ?? "one loss and report after reload");
    }
}
