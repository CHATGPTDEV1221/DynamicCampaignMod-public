using System.Collections.Generic;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSlowSeatTests
{
    public static void HeldScreensRecoverWhenVerificationConsumesTheWholeGuestTickBudget()
    {
        foreach (string phase in new[] { "Hold", "Ready" })
        {
            long now = 0;
            var sim = TestWorld.NewSim();
            var guest = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var host = new CampaignLink(sim, () => now);
            var seat = guest.RemoteSeat = new MapClient(() => now);
            var stream = new MapUpdates();
            var projection = new GuestProjection();
            var schedule = new CampaignTiming.Publications();
            var queue = new Queue<MapMessage>();
            host.WaitForDisplay();
            host.Refresh(stream, seat.RequestRefresh().SyncId);
            Assert.True(seat.Apply(stream.Publish(host.Capture("Map", true, 0), now)), "initial map");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
            host.Handle(seat.DisplayAcknowledgement(), "Map");
            var prompt = new MapPrompts { Encounter = 7, Contact = "contact", Deployment = "position" };
            if (phase == "Hold") sim.ReadPrompts = () => prompt;
            bool blocked = false, recovered = false;
            long last = 0;
            for (now = 200; now <= 10000; now += 50)
            {
                host.TrackMapTime(false);
                if (schedule.Due(now, host.PublicationIntervalMs(now, false, true)))
                {
                    var msg = MultiplayerLagTests.Transfer(stream.Publish(host.Capture(phase, true, 0), now), true, out _);
                    msg.Arrived = now;
                    queue.Enqueue(msg);
                }
                // A one-second stall, then five polls per second at 40 ms per message.
                if (now < 1000 || now % 200 != 0) continue;
                long age = queue.Count > 0 ? now - queue.Peek().Arrived : 0;
                int budget = CampaignTiming.DrainBudget(4, last == 0 ? 0 : now - last, age);
                last = now;
                for (int i = 0; queue.Count > 0 && CampaignTiming.CanDrain(i, i * 40, budget); i++)
                {
                    int previous = seat.Frame.PhaseId;
                    Assert.True(seat.Apply(queue.Dequeue()), "ordered delta");
                    if (seat.Frame.PhaseId != previous) break;
                }
                seat.Backlogged = queue.Count > 0;
                projection.Apply(guest, seat.Frame);
                Assert.True(seat.Displayed(seat.Frame, seat.PanelsReady(seat.Frame, true)), "real presentation");
                var key = phase == "Hold" ? prompt.ReadyKey(seat.Frame, seat.PresentedSync) : null;
                var ack = seat.DisplayAcknowledgement(key);
                if (seat.Backlogged)
                {
                    blocked = true;
                    Assert.True(!seat.InputReady && !seat.CanResume && ack?.DisplayedDeployment == null,
                        "a queued picture cannot authorize play");
                }
                if (ack != null) Assert.True(host.Handle(ack, phase).Error == null, "display receipt");
                if (seat.Synchronized && !recovered)
                {
                    Assert.True(now < 6000, "recover before a prolonged hold");
                    if (phase == "Ready")
                    {
                        int releases = 0;
                        Assert.True(seat.CanResume, "Ready enabled");
                        var ready = seat.ResumeRequest();
                        host.Handle(ready, phase, ready: () => releases++);
                        host.Handle(ready, phase, ready: () => releases++);
                        Assert.True(releases == 1, "one deliberate resume");
                    }
                    else Assert.True(host.DeploymentPresented(key) && seat.Request("decision") != null,
                        "current deployment visible and actionable");
                    recovered = true;
                }
            }
            Assert.True(blocked && recovered && seat.Synchronized && queue.Count == 0 &&
                host.PublicationIntervalMs(now, false, true) == 200, "returned to normal cadence");
        }
    }

    public static void BacklogRevokesOnlyTheLastDeploymentAndJoiningCannotShowReady()
    {
        long now = 0;
        var sim = TestWorld.NewSim();
        var prompt = new MapPrompts { Encounter = 5, Contact = "contact", Deployment = "layout" };
        sim.ReadPrompts = () => prompt;
        var host = new CampaignLink(sim, () => now);
        var seat = new MapClient(() => now);
        var stream = new MapUpdates();
        host.Refresh(stream, seat.RequestRefresh().SyncId);
        void Present(string phase)
        {
            now += 200;
            Assert.True(seat.Apply(stream.Publish(host.Capture(phase, true, 0), now)) &&
                seat.Displayed(seat.Frame), "current display");
        }
        Present("Hold");
        var key = prompt.ReadyKey(seat.Frame, seat.PresentedSync);
        var initial = seat.DisplayAcknowledgement(key);
        host.Handle(initial, "Hold");
        Assert.True(host.DeploymentPresented(key), "original deployment proof");
        Present("Hold");
        seat.Backlogged = true;
        var withdrawal = seat.DisplayAcknowledgement();
        Assert.True(withdrawal?.Observed == initial.Observed && withdrawal.DisplayedDeployment == null &&
            host.Handle(withdrawal, "Hold").Error == null && !host.DeploymentPresented(key) &&
            seat.DisplayAcknowledgement(key) == null, "withdraw once without advancing or authorizing");
        seat.Backlogged = false;
        host.Handle(seat.DisplayAcknowledgement(key), "Hold");
        host.Handle(withdrawal, "Hold");
        Assert.True(host.DeploymentPresented(key), "duplicate old withdrawal cannot undo a newer proof");
        host.WaitForDisplay();
        Present("Ready");
        Assert.True(!seat.CanResume && seat.Request("ready") == null, "joining is not ready");
    }

    public static void ReadyUsesTheShownPhaseEvenIfAnotherMapArrivesBeforeTheClick()
    {
        long now = 0;
        var host = new CampaignLink(TestWorld.NewSim(), () => now);
        var seat = new MapClient(() => now);
        var stream = new MapUpdates();
        host.Refresh(stream, seat.RequestRefresh().SyncId);
        void Receive(string phase) =>
            Assert.True(seat.Apply(stream.Publish(host.Capture(phase, true, 0), now)), "ordered picture");
        Receive("Ready");
        Assert.True(seat.ResumeRequest() == null && seat.Displayed(seat.Frame), "must see the return screen");
        now = 200;
        Receive("Ready");
        var ready = seat.ResumeRequest();
        Assert.True(ready != null && ready.Observed == seat.PresentedRevision && ready.Observed < seat.Frame.Revision &&
            seat.Pending.Track(ready, now) && seat.ResumeRequest() == null, "one click on the actual displayed picture");
        int calls = 0;
        seat.Pending.Receive(host.Handle(ready, "Ready", ready: () => calls++));
        Receive("Map");
        seat.Displayed(seat.Frame);
        seat.Pending.Tick(seat.Frame, now, seat.PresentedSync, _ => { });
        Receive("Ready");
        Assert.True(calls == 1 && !seat.Pending.Blocked("ready") && !seat.CanResume, "a new phase needs another display");
        seat.Displayed(seat.Frame);
        now += MapClient.StaleMilliseconds;
        Receive("Ready");
        Assert.True(!seat.CanResume, "an unseen update cannot extend the display's freshness");
    }

    public static void HostChecksOnlyFreshOrderedProofsAtTheDisplayDeadline()
    {
        foreach (bool expired in new[] { false, true })
        {
            long now = 0;
            var host = new CampaignLink(TestWorld.NewSim(), () => now);
            var seat = new MapClient(() => now);
            var stream = new MapUpdates();
            host.WaitForDisplay();
            host.Refresh(stream, seat.RequestRefresh().SyncId);
            MapRequest Present()
            {
                Assert.True(seat.Apply(stream.Publish(host.Capture("Map", false, 100), now)) &&
                    seat.Displayed(seat.Frame), "visible map");
                return seat.DisplayAcknowledgement();
            }
            var first = Present();
            host.Handle(first, "Map");
            now = expired ? 1000 : 2000;
            var queued = Present();
            now = CampaignLink.DisplayTimeout;
            var inbox = new Queue<MapRequest>(new[] { first, queued });
            Assert.True(host.DisplayStalled, "host woke at the deadline");
            int n = host.DrainDisplayProofs("Map", () => inbox.Count == 0 ? null : inbox.Dequeue());
            Assert.True(n == 2 && host.DisplayStalled == expired, "only a valid queued proof can avert recovery");
            now += 2000;
            Assert.True(host.DisplayStalled, "credit from publication, never from dequeue");
        }
    }

    public static void BurstsLeaveRoomForControlTrafficAndRefusedOrdersNeverBecomePending()
    {
        var queue = new OutboundQueue();
        var pending = new PendingCommands();
        int count = 0;
        while (queue.HasRoom && !pending.AtCapacity)
        {
            var request = new MapRequest { Session = "session", Number = ++count, Action = "speed" };
            Assert.True(pending.Track(request, 0) && queue.Add(new MapMessage { Request = request }, 0), "admitted");
        }
        Assert.True(count > 0 && pending.AtCapacity && count < OutboundQueue.MaxCount &&
            !pending.Track(new MapRequest { Number = 1000 }, 0) && pending.Feedback.Outstanding == count,
            "refuse before accepting another order");
        while (queue.HasRoom) Assert.True(queue.Add(new MapMessage { Reply = new MapReply() }, 0), "reply");
        Assert.True(queue.Count <= OutboundQueue.MaxCount - OutboundQueue.ReservedSlots &&
            queue.Add(new MapMessage { Resync = true, SyncId = 2 }, 1), "refresh has reserved space");
        var large = new OutboundQueue();
        var page = new MapMessage { Report = new ReportPacket { Page = new string('r', ReportPacket.PageLimit) } };
        while (large.HasRoom) Assert.True(large.Add(page, 0), "admitted page");
        Assert.True(large.Count < queue.Count && large.Bytes < OutboundQueue.MaxBytes &&
            large.Add(new MapMessage { Reply = new MapReply() }, 1), "byte limit reserves reply space too");
    }

    public static void AStalledReaderKeepsTheOrderedReplyBurstAndItsFollowingDeltas()
    {
        var host = new CampaignLink(TestWorld.NewSim(), () => 0);
        var updates = new MapUpdates();
        var seat = new MapClient(() => 0);
        var messages = new List<MapMessage>();
        for (int i = 0; i < 48; ++i)
            messages.Add(new MapMessage { Reply = new MapReply { Number = i + 1, Session = host.Session }, ReceivedBytes = 128 });
        for (int i = 0; i < 19; ++i)
            messages.Add(MultiplayerLagTests.Transfer(updates.Publish(host.Capture("Map", false, 100), 100 * i), true, out _));

        using var inbox = new MapConnection();
        for (int i = 0; i < 64; ++i) inbox.Enqueue(messages[i]);
        var reader = System.Threading.Tasks.Task.Run(() =>
        {
            for (int i = 64; i < messages.Count; ++i) inbox.Enqueue(messages[i]);
        });
        Assert.True(System.Threading.SpinWait.SpinUntil(() => inbox.ReaderWaiting, 5000), "reader waits at the exact message count limit");
        for (int i = 0; i < messages.Count; ++i)
        {
            if (i == 64) Assert.True(reader.Wait(5000), "reading frees space for the remaining updates");
            Assert.True(inbox.TryRead(out var packet) && packet == messages[i], "retain input order");
            if (i < 48) Assert.True(packet.Reply.Number == i + 1, "reply delivered once");
            else Assert.True(seat.Apply(packet), "keep every parent in the delta chain");
        }
        Assert.True(!inbox.Backlogged && seat.Frame.Revision == 19 && seat.Displayed(seat.Frame), "caught up without reconnect");
    }

    public static void ClosingABlockedReaderReleasesTheByteBoundWithoutEnqueuingAfterClose()
    {
        using var inbox = new MapConnection();
        for (int i = 0; i < 16; ++i)
            inbox.Enqueue(new MapMessage { Reply = new MapReply { Number = i + 1 }, ReceivedBytes = MapTransport.Limit });
        var reader = System.Threading.Tasks.Task.Run(() =>
        {
            inbox.Enqueue(new MapMessage { Reply = new MapReply { Number = 17 }, ReceivedBytes = MapTransport.Limit });
        });
        Assert.True(System.Threading.SpinWait.SpinUntil(() => inbox.ReaderWaiting, 5000), "reader waits at the exact byte limit");
        inbox.Dispose();
        Assert.True(reader.Wait(5000), "cancellation releases a blocked reader");
        for (int i = 0; i < 16; ++i)
            Assert.True(inbox.TryRead(out var message) && message.Reply.Number == i + 1, "preserve queued bytes");
        Assert.True(!inbox.Backlogged, "no extra message was admitted");
    }

    public static void ReportTimeoutCanShowSummaryWhileInputIsBlocked()
    {
        long now = 1;
        var seat = new MapClient(() => now);
        var host = new CampaignLink(TestWorld.NewSim(), () => now);
        var updates = new MapUpdates();
        host.Refresh(updates, seat.RequestRefresh().SyncId);
        Assert.True(seat.Apply(updates.Publish(host.Capture("Map", true, 0))) && seat.Displayed(seat.Frame), "map");
        var report = new BattleReport { EngagementId = 10 };
        seat.Reports.Index(new List<BattleReport> { report }, new List<string> { new string('x', 44) });
        int timeouts = 0, cancelled = 0;
        seat.Reports.Open(seat, report, page => { if (page == null) timeouts++; });
        var query = seat.Reports.Tick(seat, now);
        seat.Backlogged = true;
        seat.Reports.Expire(now + 9999);
        Assert.True(timeouts == 0, "keep waiting within deadline");
        seat.Reports.Expire(now + 10000);
        seat.Reports.Receive(query.Reply(""));
        seat.Backlogged = false;
        seat.Reports.Tick(seat, now + 11000);
        Assert.True(timeouts == 1, "one fallback even after a late reply");
        seat.Reports.Open(seat, report, _ => timeouts++, () => cancelled++);
        seat.RequestRefresh();
        seat.Reports.Expire(now + 20000);
        Assert.True(cancelled == 1 && timeouts == 1, "refresh interrupts without reviving the old page");
    }
}
