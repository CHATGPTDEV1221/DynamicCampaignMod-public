using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerLagTests
{
    // Use the production encoder, decoder and sequence checks. Delay delivery in
    // virtual milliseconds so a slow build machine and a fast one see the same faults.
    internal static MapMessage Transfer(MapMessage m, bool fromHost, out int bytes)
    {
        byte[] key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);
        using var stream = new MemoryStream();
        using var sender = new MapTransport(stream, key, fromHost);
        using var receiver = new MapTransport(stream, key, !fromHost);
        sender.Send(m);
        bytes = (int)stream.Length;
        stream.Position = 0;
        return receiver.Receive();
    }

    public static void UpdateDeadlinesTrackWallTimeAndSkipMissedTicks()
    {
        int Updates(float interval)
        {
            float due = 0;
            int count = 0;
            // A 30 FPS render loop cannot divide the guest panel interval evenly.
            for (int i = 0; i < 30 * 10; i++)
            {
                float now = i / 30f;
                if (now < due) continue;
                count++;
                due = CampaignTiming.NextDeadline(now, due, interval);
            }
            return count;
        }
        Assert.True(Updates(CampaignTiming.MapSeconds(false, false)) == 100, "10 Hz on the advancing map");
        Assert.True(Updates(CampaignTiming.MapSeconds(false, true)) == 50, "5 Hz while paused");
        Assert.True(Updates(CampaignTiming.GuestPanelSeconds) == 80, "8 Hz guest panels");
        Assert.True(Updates(CampaignTiming.MapSeconds(true, true)) == 5 &&
            Updates(CampaignTiming.LobbySeconds) == 40, "lobby checks independent of battle map rate");
        Assert.True(CampaignTiming.NextDeadline(10, 1, 0.125f) == 10.125f &&
            CampaignTiming.NextDeadline(10, 0, 0.125f) == 10.125f, "no burst after a stall or forced update");
    }

    public static void RegularSnapshotsFollowElapsedTimeAndBoundTheDeltaChain()
    {
        var sender = new MapUpdates();
        int revision = 0;
        MapMessage Frame(long ms, int phase = 1) => sender.Publish(new MapFrame
        {
            Session = "test", Revision = ++revision, PhaseId = phase, Phase = phase == 1 ? "Map" : "Battle"
        }, ms);
        Assert.True(Frame(0).Previous == 0, "full snapshot at join");
        for (int i = 1; i < 50; i++)
            Assert.True(Frame(100 * i).Previous == i, "active update uses a delta");
        Assert.True(Frame(5000).Previous == 0, "active snapshot at five seconds");
        for (int i = 1; i < 25; i++)
            Assert.True(Frame(5000 + 200 * i).Previous != 0, "paused update uses a delta");
        Assert.True(Frame(10000).Previous == 0, "paused snapshot at five seconds");
        for (int i = 1; i < 50; i++)
            Assert.True(Frame(10000 + i).Previous != 0, "burst deltas");
        Assert.True(Frame(10050).Previous == 0, "limit delta chain during a burst");
        Assert.True(Frame(10051, 2).Previous == 0 && Frame(16051, 2).Previous != 0, "battle transition and sparse updates");
        sender.Reset(42);
        var recovery = Frame(16052, 2);
        Assert.True(recovery.Previous == 0 && recovery.SyncId == 42, "immediate resynchronization");
    }

    public static void BurstsAndJitterConvergeAtEveryCampaignSpeed()
    {
        CheckBursts(200);
        CheckBursts(100);
    }

    private static void CheckBursts(int interval)
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var display = TestWorld.NewSim(c => c.fogOfWar = sim.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        long ms = 0;
        var link = new CampaignLink(sim, () => ms);
        var guest = new MapClient(() => ms);
        var updates = new MapUpdates();
        var map = new GuestProjection();
        var queue = new Queue<(long Due, MapMessage Packet, MapFrame Expected)>();
        int peak = 0, largest = 0, frames = 0, pauses = 0;
        long bytes = 0, maxLag = 0, tail = 0;
        var start = group.Position;
        Assert.True(sim.Missions.Course(group, GeoPoint.Offset(start, 90, 65), false) == null, "initial order");
        void Drain()
        {
            while (queue.Count > 0 && queue.Peek().Due <= ms)
            {
                var (due, packet, expected) = queue.Dequeue();
                var step = "revision " + expected.Revision;
                Assert.True(guest.Apply(packet) && !guest.Frozen && guest.Frame.Revision == expected.Revision, step);
                map.Apply(display, guest.Frame);
                var actual = (TaskForce)display.State.Mover(group.Id);
                var unit = expected.Find(group.Id);
                Assert.True(display.State.Now.Ticks == expected.Ticks && actual.Position.Lat == unit.Lat &&
                    actual.Position.Lon == unit.Lon && actual.SpeedKnots == unit.Speed &&
                    actual.Route.Select(p => p.Point.Lat).SequenceEqual(unit.Route.Select(p => p.Lat)) &&
                    actual.Route.Select(p => p.Point.Lon).SequenceEqual(unit.Route.Select(p => p.Lon)),
                    step + " position, clock and waypoints");
                maxLag = Math.Max(maxLag, due - (expected.Revision - 1) * interval);
            }
        }
        foreach (int speed in new[] { 1, 30, 100 })
        {
            var jitter = new Random(speed == 1 ? 302 : speed == 30 ? 336 : 345);
            foreach (int rtt in new[] { 0, 50, 150, 300 })
            {
                for (int i = 0; i < 10; i++)
                {
                    ms = frames++ * interval;
                    if (i > 0) sim.Run(speed * interval / 1000.0);
                    var view = link.Capture("Map", false, speed);
                    var packet = Transfer(updates.Publish(view, ms), true, out var size);
                    bytes += size;
                    largest = Math.Max(largest, size);
                    // An ordered stream holds the following frames behind a delayed one.
                    long delay = rtt / 2 + (rtt == 0 ? 0 : jitter.Next(0, 45)) + (i == 2 ? 800 : 0);
                    tail = Math.Max(tail, ms + delay);
                    queue.Enqueue((tail, packet, view));
                    peak = Math.Max(queue.Count, peak);
                    Drain();
                }
                ms = tail;
                Drain();
                Assert.True(queue.Count == 0 && guest.Frame.Ticks == sim.State.Now.Ticks &&
                    guest.Frame.Speed == speed && guest.Frame.Revision == frames, $"barrier {speed}x at {rtt} ms");
                var command = guest.Request("pause");
                var request = Transfer(new MapMessage { Request = command }, false, out _).Request;
                ms += rtt / 2;
                int before = pauses;
                var response = link.Handle(request, "Map", () => pauses++);
                ms += rtt / 2;
                Assert.True(response.Error == null && response.Number == command.Number &&
                    link.Handle(request, "Map", () => pauses++).Error == null && pauses == before + 1,
                    "delayed receipt and repeat must pause only once");
                // Advance the next network tick past this round trip.
                while (frames * interval < ms)
                {
                    var barrier = link.Capture("Map", true, 0);
                    frames++;
                    Assert.True(guest.Apply(Transfer(updates.Publish(barrier, ms), true, out _)), "pause barrier");
                    map.Apply(display, guest.Frame);
                }
            }
        }
        Assert.True(peak >= 5 && maxLag >= 800 && maxLag < 1000 && pauses == 12 &&
            GeoPoint.DistanceNm(group.Position, start) > 0 && !guest.Frozen, "burst and movement exercised");
        Console.WriteLine($"  MP lag | {interval} ms | 12 profiles | 120 sampled updates | {bytes} bytes | peak packet {largest} | queue {peak} | maximum injected lag {maxLag} ms");
    }

    public static void StallsRequireARequestedSnapshotAndRejectLateCommands()
    {
        long now = 5;
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var link = new CampaignLink(sim, () => now);
        var guest = new MapClient(() => now);
        var sender = new MapUpdates();
        MapMessage Send() => Transfer(sender.Publish(link.Capture("Map", true, 0)), true, out _);
        Assert.True(guest.Apply(Send()), "initial");
        var late = guest.Request("speed", unitId: group.Id);
        late.Count = (int)SpeedStep.Half;
        var held = Send();
        sender.Reset();
        var oldSnapshot = Send();
        now += MapClient.StaleMilliseconds - 1;
        Assert.True(!guest.CheckLag(), "within update window");
        now++;
        Assert.True(guest.Request("pause") == null && guest.Frozen && link.Handle(late, "Map").Error != null &&
            group.Telegraph != SpeedStep.Half, "a silent connection cannot move the fleet");
        var refresh = Transfer(guest.RequestRefresh(), false, out _);
        Assert.True(refresh.Resync && guest.RequestRefresh() == null &&
            !guest.Apply(held) && !guest.Apply(oldSnapshot) && guest.Frozen, "queued data cannot acknowledge the refresh");
        sender.Reset(refresh.SyncId);
        now += 150;
        Assert.True(guest.Apply(Send()) && !guest.Waiting && !guest.Frozen && guest.Age == 0, "verified snapshot");
        Assert.True(guest.Request("speed", unitId: group.Id) == null, "wait until the snapshot is presented");
        guest.Displayed(guest.Frame);
        var current = guest.Request("speed", unitId: group.Id);
        current.Count = (int)SpeedStep.Half;
        Assert.True(link.Handle(current, "Map").Error == null && group.Telegraph == SpeedStep.Half, "input restored");
        Send();
        Assert.True(!guest.Apply(Send()) && guest.Frozen, "gap during recovery");
        guest.RequestRefresh();
        now += 12000;
        Assert.True(guest.RecoveryTimedOut && guest.Request("course", unitId: group.Id) == null, "bounded recovery");
        guest.Disconnect();
        Assert.True(!guest.Waiting && guest.Frozen && guest.Frame == null, "clean disconnect");
    }

    public static void LoopbackMeasuresReceiptAndDisplayWithoutClockAssumptions()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var guest = new MapClient();
        var link = new CampaignLink(sim);
        var sender = new MapUpdates();
        using var host = MapConnection.Host("127.0.0.1", 0, "lag");
        void Wait(Func<bool> ready) => Assert.True(SpinWait.SpinUntil(ready, TimeSpan.FromSeconds(20)), "loopback watchdog");
        Wait(() => host.Code != null);
        using var peer = MapConnection.Join("127.0.0.1", host.Port, host.Code, "lag");
        Wait(() => host.Connected && peer.Connected);
        MapMessage Read(MapConnection socket)
        {
            MapMessage packet = null;
            Wait(() => socket.TryRead(out packet));
            return packet;
        }
        host.Send(sender.Publish(link.Capture("Map", true, 0)));
        Assert.True(guest.Apply(Read(peer)), "initial picture");
        var times = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            var timer = Stopwatch.StartNew();
            var command = guest.Request("speed", unitId: group.Id);
            command.Count = (int)(i % 2 == 0 ? SpeedStep.Half : SpeedStep.Standard);
            peer.Send(new MapMessage { Request = command });
            var reply = link.Handle(Read(host).Request, "Map");
            host.Send(new MapMessage { Reply = reply });
            host.Send(sender.Publish(link.Capture("Map", true, 0)));
            var receipt = Read(peer).Reply;
            Assert.True(receipt.Number == command.Number && receipt.Error == null && guest.Apply(Read(peer)) &&
                guest.Frame.Find(group.Id).Speed == group.SpeedKnots && guest.Frame.Revision == i + 2,
                "end-to-end receipt and verified frame");
            times.Add(timer.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Console.WriteLine($"  MP loopback | 20 order-to-verified-frame samples | median {(times[9] + times[10]) / 2:F1} ms | p95 {times[18]:F1} ms | maximum {times.Last():F1} ms");
    }
}
