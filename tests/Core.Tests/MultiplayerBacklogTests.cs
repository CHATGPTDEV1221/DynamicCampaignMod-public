using System.Collections.Generic;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerBacklogTests
{
    public static void SlowGuestCanFinishJoiningAndIssueAnOrder()
    {
        Run(200, 5, 1000, false);
    }

    public static void SlowGuestCatchesUpWhileRunningAndAfterASecondDisplayHold()
    {
        Run(250, 8, 1500, true);
        Run(500, 10, 2500, true);
    }

    private static void Run(int pollMs, int verifyMs, int loadMs, bool resume)
    {
        long now = 0;
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var display = TestWorld.NewSim(c => c.fogOfWar = true);
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        display.GuestView = true;
        var seat = display.RemoteSeat = new MapClient(() => now);
        var host = new CampaignLink(sim, () => now);
        var updates = new MapUpdates();
        var schedule = new CampaignTiming.Publications();
        var projection = new GuestProjection();
        var queue = new Queue<MapMessage>();
        host.WaitForDisplay();
        host.Refresh(updates, seat.RequestRefresh().SyncId);
        int presented = 0, proofs = 0, confirmed = 0;
        long lastPoll = 0, joined = -1, ordered = -1;
        bool sent = false;
        for (now = 0; now <= (resume ? 16000 : 8000); now += 50)
        {
            if (resume && now == 8000)
            {
                var refresh = seat.RequestRefresh(true);
                host.ResumePair(updates, refresh.SyncId);
                schedule.Force();
                Assert.True(seat.Request("speed", unitId: group.Id) == null, "a refresh locks the old display");
            }
            bool paused = !resume || host.Joining;
            if (schedule.Due(now, host.PublicationIntervalMs(now, false, paused)))
            {
                var next = updates.Publish(host.Capture("Map", paused, paused ? 0 : 100), now);
                var packet = MultiplayerLagTests.Transfer(next, true, out _);
                packet.Arrived = now;
                queue.Enqueue(packet);
            }
            // The map takes one second to load. At five guest frames per second
            // a single verification can consume the entire normal drain budget.
            if (now < loadMs || now % pollMs != 0) continue;
            long age = queue.Count > 0 ? now - queue.Peek().Arrived : 0;
            Assert.True(age < MapClient.StaleMilliseconds && !host.DisplayStalled, "no perpetual catch-up or repeated stall");
            int budget = CampaignTiming.DrainBudget(4, lastPoll == 0 ? 0 : now - lastPoll, age);
            lastPoll = now;
            for (int i = 0; queue.Count > 0 && CampaignTiming.CanDrain(i, i * verifyMs, budget); i++)
            {
                var previous = seat.Frame;
                var msg = queue.Dequeue();
                if (msg.Reply != null) { seat.Pending.Receive(msg.Reply); continue; }
                if (!seat.Apply(msg)) { Assert.True(seat.Waiting, "only old frames during refresh"); continue; }
                if (previous == null || previous.PhaseId != seat.Frame.PhaseId) break;
            }
            seat.Backlogged = queue.Count > 0;
            if (seat.Waiting) continue;
            projection.Apply(display, seat.Frame);
            Assert.True(projection.AppliedRevision == seat.Frame.Revision && seat.PanelsReady(seat.Frame, true) &&
                seat.Displayed(seat.Frame), "the guest sees the map");
            presented++;
            var ack = seat.DisplayAcknowledgement();
            var order = seat.Request("speed", unitId: group.Id);
            if (seat.Backlogged) Assert.True(ack == null && order == null && !seat.Synchronized &&
                seat.DisplayStatus.Contains("queued"), "no authority or success notice while behind");
            if (seat.Frame.Joining) Assert.True(!seat.Synchronized && order == null, "wait for the host's release");
            if (ack != null)
            {
                proofs++;
                bool joining = host.Joining;
                var reply = host.Handle(ack, "Map");
                Assert.True(reply.Error == null, "host accepts the displayed map");
                if (joining)
                {
                    if (joined < 0) joined = now;
                    if (resume) queue.Enqueue(new MapMessage { Reply = reply, Arrived = now });
                    schedule.Force();
                }
            }
            if (!sent && order != null)
            {
                order.Count = (int)SpeedStep.Half;
                order.Completed = error => { Assert.True(error == null, "receipt"); confirmed++; };
                Assert.True(seat.Pending.Track(order, now), "track guest order");
                var reply = host.Handle(order, "Map");
                Assert.True(reply.Error == null, "guest order accepted");
                queue.Enqueue(new MapMessage { Reply = reply, Arrived = now });
                ordered = now;
                sent = true;
                schedule.Force();
            }
            Assert.True(!seat.Pending.Tick(seat.Frame, now, seat.PresentedSync, _ => { }), "no lost receipt");
        }
        Assert.True(!host.Joining && sent && confirmed == 1 && group.Telegraph == SpeedStep.Half &&
            seat.Synchronized && seat.DisplayStatus == null && ordered <= loadMs + 3 * pollMs &&
            MapUpdates.Digest(seat.Frame) == MapUpdates.Digest(updates.Latest),
            $"poll={pollMs} presentations={presented} proofs={proofs} queued={queue.Count} joining={host.Joining} sent={sent}");
        System.Console.WriteLine($"poll={pollMs} presented={presented} proofs={proofs} queued={queue.Count} joined={joined} ordered={ordered}");
    }

    public static void HealthyCadenceAndStaleDisplayProtectionRemainIndependentOfCatchUp()
    {
        Assert.True(CampaignTiming.DrainBudget(4, 16, 600) == 4 && CampaignTiming.DrainBudget(4, 300, 5) == 4 &&
            CampaignTiming.DrainBudget(4, 200, 200) == 40 && CampaignTiming.DrainBudget(4, 10000, 10000) == 64 &&
            !CampaignTiming.CanDrain(16, 0, 64), "only older queues on slow guests get bounded extra time");
        long now = 0;
        var host = new CampaignLink(TestWorld.NewSim(), () => now);
        var seat = new MapClient(() => now);
        var updates = new MapUpdates();
        host.WaitForDisplay();
        host.Refresh(updates, seat.RequestRefresh().SyncId);
        Assert.True(host.PublicationIntervalMs(now, false, true) == 1000 &&
            host.PublicationIntervalMs(now, true, true) == 2000, "join leaves room to drain without changing battle cadence");
        Assert.True(seat.Apply(updates.Publish(host.Capture("Map", true, 0), now)), "joined snapshot");
        Assert.True(!seat.Displayed(seat.Frame, false) && !seat.Synchronized && seat.DisplayAcknowledgement() == null,
            "a failed panel tick cannot unlock the map");
        seat.Displayed(seat.Frame);
        var proof = seat.DisplayAcknowledgement();
        Assert.True(host.Handle(proof, "Map").Error == null && !host.Joining && !seat.Synchronized,
            "the guest still awaits host confirmation");
        now = 1000;
        Assert.True(host.PublicationIntervalMs(now, false, true) == 200 &&
            host.PublicationIntervalMs(now, false, false) == 100, "normal rates");
        now = 2000;
        Assert.True(host.PublicationIntervalMs(now, false, false) == 500, "ease pressure after missing display progress");
        now = CampaignLink.DisplayTimeout;
        Assert.True(host.DisplayStalled && seat.CheckLag() && seat.DisplayAcknowledgement() == null,
            "the display deadline and stale-map rejection still apply");
    }
}
