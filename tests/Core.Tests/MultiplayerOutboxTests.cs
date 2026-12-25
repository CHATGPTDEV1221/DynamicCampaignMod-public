using System;
using System.IO;
using DynamicCampaignMod.Core.Multiplayer;

internal static class MultiplayerOutboxTests
{
    // Drain through the same framing, codec and reconstruction path used by a peer.
    private static MapMessage Take(OutboundQueue queue)
    {
        var bytes = queue.Take(0);
        Assert.True(bytes != null, "packet queued");
        using var data = new MemoryStream();
        var key = new byte[32];
        using var sender = new MapTransport(data, key, true);
        using var receiver = new MapTransport(data, key, false);
        sender.SendEncoded(bytes);
        data.Position = 0;
        queue.Written();
        return receiver.Receive();
    }

    public static void BlockedWriterKeepsRepliesPhaseBarriersAndExactMap()
    {
        foreach (int delay in new[] { 2400, 3600, 5000 })
        {
            long now = 0;
            var link = new CampaignLink(TestWorld.NewSim(), () => now);
            var guest = new MapClient(() => now);
            var updates = new MapUpdates();
            var queue = new OutboundQueue();
            void Send(string phase)
            {
                var frame = link.Capture(phase, true, 0);
                Assert.True(queue.Add(updates.Publish(frame, now), now), "bounded pressure");
            }
            Send("Map");
            Assert.True(guest.Apply(Take(queue)), "initial");
            for (int burst = 0; burst < 2; burst++)
            {
                long start = now;
                for (int i = 0; i < delay / 100; i++)
                {
                    now = start + i * 100;
                    if (i == 8) Assert.True(queue.Add(new MapMessage { Reply = new MapReply { Number = 41 } }, now), "receipt retained");
                    Send(i is >= 10 and < 15 ? "Hold" : "Map");
                }
                Assert.True(queue.Count < 12 && queue.Bytes <= OutboundQueue.MaxBytes, "limited backlog");
                bool hold = false;
                int receipts = 0;
                while (queue.Count > 0)
                {
                    var msg = Take(queue);
                    if (msg.Reply != null) { if (msg.Reply.Number == 41) receipts++; continue; }
                    Assert.True(guest.Apply(msg), "no dangling delta");
                    if (guest.Frame.Phase == "Hold") hold = true;
                }
                Assert.True(hold && receipts == 1 && guest.Frame.Phase == "Map" &&
                    MapUpdates.Digest(guest.Frame) == MapUpdates.Digest(updates.Latest), "converged with one reply");
                now += 100;
                Send("Map");
                Assert.True(guest.Apply(Take(queue)), "the next delta still has its parent");
            }
        }
    }

    public static void ARequestedMapIsNeverSupersededAndSustainedOutagesStop()
    {
        var link = new CampaignLink(TestWorld.NewSim());
        var guest = new MapClient(() => 0);
        var updates = new MapUpdates();
        var queue = new OutboundQueue();
        long sync = guest.RequestRefresh().SyncId;
        link.Refresh(updates, sync);
        for (int i = 0; i < 46; i++)
            Assert.True(queue.Add(updates.Publish(link.Capture("Map", true, 0), i * 100), i * 100), "publication");
        var response = Take(queue);
        Assert.True(response.SyncId == sync && guest.Apply(response), "explicit sync preserved");
        while (queue.Count != 0) Assert.True(guest.Apply(Take(queue)), "valid descendants");
        Assert.True(queue.Add(new MapMessage { Reply = new MapReply { Number = 1 } }, 0), "blocked");
        queue.Take(0);
        Assert.True(!queue.Add(new MapMessage(), OutboundQueue.FailureMs), "in-flight age bounded");
        queue.Close();
        Assert.True(queue.Bytes == 0 && !queue.Add(new MapMessage(), 0), "closed");
    }

    public static void FirstReadyRequiresTheDisplayedPictureAndTheCurrentSession()
    {
        long now = 0;
        var host = new CampaignLink(TestWorld.NewSim(), () => now);
        var seat = new MapClient(() => now);
        var publisher = new MapUpdates();
        host.WaitForDisplay();
        host.Refresh(publisher, seat.RequestRefresh().SyncId);
        Assert.True(seat.Apply(publisher.Publish(host.Capture("Map", true, 0))) && host.Joining &&
            seat.DisplayAcknowledgement() == null, "connected and verified but still loading");
        seat.Displayed(seat.Frame);
        var stale = seat.DisplayAcknowledgement();
        host.Refresh(publisher, seat.RequestRefresh().SyncId);
        Assert.True(host.Handle(stale, "Map").Error != null && host.Joining, "old sync");
        Assert.True(seat.Apply(publisher.Publish(host.Capture("Map", true, 0))), "repair");
        seat.Displayed(seat.Frame);
        seat.Backlogged = true;
        now += 1100;
        Assert.True(seat.DisplayAcknowledgement() == null, "backlog");
        seat.Backlogged = false;
        var ready = seat.DisplayAcknowledgement();
        Assert.True(host.Handle(ready, "Map").Error == null && !host.Joining, "ready");
        var next = new CampaignLink(TestWorld.NewSim());
        next.WaitForDisplay();
        Assert.True(next.Handle(ready, "Map").Error != null && next.Joining, "rejoin requires a fresh acknowledgement");
    }
}
