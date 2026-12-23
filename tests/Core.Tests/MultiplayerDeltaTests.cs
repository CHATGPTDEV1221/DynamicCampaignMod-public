using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerDeltaTests
{
    public static void ReceiveBudgetAndMessageRolesKeepCommandsSeparate()
    {
        Assert.True(CampaignTiming.CanDrain(0, 10, 4) && !CampaignTiming.CanDrain(1, 4, 4) &&
            !CampaignTiming.CanDrain(16, 1, 4), "one guaranteed step and bounded backlog");
        var m = new MapMessage { Request = new MapRequest() };
        Assert.True(m.Allowed(true) && !m.Allowed(false), "guest requests only");
        m.Reply = new MapReply();
        Assert.True(!m.Allowed(true) && !m.Allowed(false), "mixed roles");
        m.Request = null;
        Assert.True(!m.Allowed(true) && m.Allowed(false), "host replies only");
        long now = 0;
        var client = new MapClient(() => now);
        client.RequestRefresh();
        now = 12001;
        Assert.True(client.RecoveryTimedOut && client.Frozen, "heartbeats are not a first frame");
    }

    public static void CadenceIsIndependentOfUptimeAndForcedBursts()
    {
        foreach (int fps in new[] { 30, 60, 144 })
        foreach (int interval in new[] { 100, 200, 250, 2000 })
        {
            long due = 0;
            int total = 0;
            for (int i = 0; i < fps * 60; ++i)
            {
                long now = 43200000L + i * 1000L / fps;
                if (now < due) continue;
                due = CampaignTiming.Advance(now, due, interval);
                total++;
            }
            Assert.True(total == 60000 / interval, "no drift after twelve hours");
        }
        Assert.True(CampaignTiming.Advance(20000, 50, 250) == 20250, "no catch-up");
        var schedule = new CampaignTiming.Publications();
        int frames = 0;
        for (long i = 0; i < 4000; i++)
        {
            schedule.Force();
            if (schedule.Due(i, 100)) frames++;
        }
        Assert.True(frames == 4000 / CampaignTiming.MinPublishMs, "forced publication limit");
        long ms = 0;
        var sim = TestWorld.NewSim();
        var host = new CampaignLink(sim, () => ms);
        var seat = new MapClient(() => ms);
        seat.Receive(host.Capture("Map", true, 0), true);
        var request = seat.Request("decision");
        request.Type = GuestProjection.Pack(new Decision { Kind = "invalid" });
        for (int i = 0; i < 64; i++) { ms += 16; host.Capture("Map", true, 0); }
        Assert.True(!host.Handle(request, "Map").Refresh, "recent timestamp still available");
        ms = 4100;
        Assert.True(host.Handle(seat.Request("decision") ?? new MapRequest { Number = 2, Session = host.Session,
            PhaseId = request.PhaseId, Observed = 1, Action = "decision" }, "Map").Refresh, "expired picture requests recovery");
    }

    public static void ShipyardChecksOnlyTheChosenFacility()
    {
        var s = TestWorld.NewSim().State;
        var choice = new Decision { Kind = "yard", Place = "one" };
        var initial = DecisionGuard.Expected(s, choice);
        var build = new BuildOrder { Id = s.NextId(), SideId = s.PlayerSideId, YardId = "two" };
        s.BuildOrders.Add(build);
        Assert.True(DecisionGuard.Expected(s, choice) == initial, "unrelated purchase");
        build.YardId = "one";
        Assert.True(DecisionGuard.Expected(s, choice) != initial, "contested facility");
    }

    public static void InvalidLastPanelLeavesTheLastGoodPictureIntact()
    {
        var sim = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        var projection = new GuestProjection();
        var link = new CampaignLink(sim);
        var good = link.Capture("Map", true, 0);
        projection.Apply(display, good);
        var bad = link.Capture("Map", true, 0);
        bad.Points++;
        bad.Panels[6] = "invalid";
        bool failed = false;
        try { projection.Apply(display, bad); }
        catch (System.IO.InvalidDataException) { failed = true; }
        Assert.True(failed && display.State.PointsOf(good.Side) == good.Points, "no partial application");
        projection.Apply(display, link.Capture("Map", true, 0));
    }

    public static void SnapshotHistoryDoesNotOwnTheBattle()
    {
        var sim = TestWorld.NewSim();
        var host = new CampaignLink(sim);
        var publisher = new MapUpdates();
        publisher.Publish(host.Capture("Map", true, 0));
        sim.State.PendingEngagement = new Engagement { Id = 39 };
        var battle = host.Capture("Battle", true, 0, 2);
        publisher.Publish(battle);
        publisher.Reset(1);
        sim.State.PendingEngagement = null;
        var current = host.Capture("Battle", true, 0, 0);
        Assert.True(current.Encounter == 39 && current.Attempt == 2, "mid-battle refresh keeps attempt");
        publisher.Publish(current);
        publisher.Reset(2);
        var after = publisher.Publish(host.Capture("Hold", true, 0)).Frame;
        var party = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), false);
        party.Bind(after.BattlePhase, after.Encounter, after.Attempt);
        party.Advance(after.PhaseId, false, true, null, false, false, false);
        Assert.True(after.BattlePhase == battle.PhaseId && after.Encounter == 39 && after.Attempt == 2 &&
            party.ReturnedPhase(party.Listener(battle.PhaseId)) == battle.PhaseId, "missed the whole encounter");
        host.Returned(battle.PhaseId - 1);
        Assert.True(host.Capture("Hold", true, 0).Attempt == 2, "late acknowledgement ignored");
        host.Returned(battle.PhaseId);
        Assert.True(host.Capture("Ready", true, 0).BattlePhase == 0, "matching acknowledgement clears identity");
    }

    public static void RecoverySurvivesLoadingAndCompletesOnce()
    {
        long now = 0;
        var link = new CampaignLink(TestWorld.NewSim(), () => now);
        var guest = new MapClient(() => now);
        var pub = new MapUpdates();
        MapMessage Send() => pub.Publish(link.Capture("Map", true, 0), now);
        var first = guest.RequestRefresh();
        pub.Reset(first.SyncId);
        now = 4100;
        Assert.True(!guest.Apply(Send()) && guest.Frozen, "delayed initial picture must be refreshed");
        var second = guest.RequestRefresh();
        pub.Reset(second.SyncId);
        Assert.True(guest.Apply(Send()), "fresh round trip");
        guest.Displayed(guest.Frame);
        int callbacks = 0;
        var buy = guest.Request("decision");
        buy.Exclusive = "yard";
        buy.Completed = _ => callbacks++;
        var pending = guest.Pending;
        pending.Track(buy, now);
        now += 8100;
        Assert.True(pending.Tick(guest.Frame, now, guest.VerifiedSync, _ => { }), "uncertain purchase");
        var sync = guest.RequestRefresh();
        pub.Reset(sync.SyncId);
        Assert.True(guest.Apply(Send()), "matching snapshot");
        for (int i = 0; i < 60; i++) Assert.True(guest.Apply(Send()), "later picture");
        pending.Tick(guest.Frame, now, guest.PresentedSync, _ => { });
        Assert.True(pending.Blocked("yard"), "no completion before presentation");
        guest.Displayed(guest.Frame);
        pending.Tick(guest.Frame, now, guest.PresentedSync, _ => { });
        pending.Receive(new MapReply { Number = buy.Number, Session = buy.Session });
        guest.Disconnect();
        Assert.True(!pending.Blocked("yard") && callbacks == 1, "single completion even with a late receipt");
    }

    public static void MotionAndFuelReuseOnlyTheirExactParent()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var link = new CampaignLink(host);
        var pub = new MapUpdates();
        var client = new MapClient();
        var display = TestWorld.NewSim(c => c.fogOfWar = true);
        GuestProjection.UseDirectCommand(display);
        var projection = new GuestProjection();
        MapMessage Next() => MultiplayerLagTests.Transfer(pub.Publish(link.Capture("Map", false, 1)), true, out _);
        Assert.True(client.Apply(Next()), "initial");
        projection.Apply(display, client.Frame);
        var old = client.Frame;
        string digest = MapUpdates.Digest(old);
        group.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(group.Position, 45, 0.02);
        var motion = Next();
        Assert.True(motion.Frame.Find(group.Id).Patch == DetailPatch.Reuse && client.Apply(motion), "motion only");
        group.Ships[0].Fuel = 0.123456789012345;
        var fuel = Next();
        var unit = fuel.Frame.Find(group.Id);
        Assert.True(unit.Patch == DetailPatch.Fuel && unit.Detail == null, "typed fuel patch");
        int id = unit.Hulls[0].Id;
        unit.Hulls[0].Id++;
        Assert.True(MapUpdates.Rebuild(fuel, client.Frame) == null, "wrong hull");
        unit.Hulls[0].Id = id;
        Assert.True(client.Apply(fuel) && digest == MapUpdates.Digest(old), "parent unmodified");
        projection.Apply(display, client.Frame);
        Assert.True(((TaskForce)display.State.Mover(group.Id)).Ships[0].Fuel == group.Ships[0].Fuel, "exact fuel");
        group.Ships.Reverse();
        if (group.Ships.Count == 1) group.Ships[0].Name += " II";
        var replacement = Next();
        Assert.True(replacement.Frame.Find(group.Id).Patch == DetailPatch.Full && client.Apply(replacement), "full after roster change");
        host.State.TaskForces.Remove(group);
        Assert.True(client.Apply(Next()) && client.Frame.Find(group.Id) == null, "removed unit");
        host.State.TaskForces.Add(group);
        Assert.True(client.Apply(Next()) && client.Frame.Find(group.Id) != null, "new unit");
    }
}
