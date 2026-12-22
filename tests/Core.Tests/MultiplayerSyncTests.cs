using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Started only by the test runner. The peer gets no simulation, fixture or expected state.
internal static class MultiplayerPeer
{
    public static int Run(int port)
    {
        using var peer = MapConnection.Join("127.0.0.1", port, Console.ReadLine(), "test-1");
        var view = new MapClient();
        var watch = Stopwatch.StartNew();
        int snapshots = 0;
        bool accepted = false, refreshing = false;
        while (watch.Elapsed.TotalSeconds < 25 && peer.Error == null)
        {
            if (!peer.TryRead(out var packet)) { Thread.Sleep(5); continue; }
            if (packet.Reply != null)
            {
                if (packet.Reply.Error != null) return 4;
                accepted = true;
                continue;
            }
            if (!view.Apply(packet))
            {
                if (refreshing || !accepted || !view.Frozen || view.Request("course", unitId: view.Frame.Units.Single(u => u.Name == "DESRON 15").Id) != null) return 5;
                refreshing = true;
                peer.Send(view.RequestRefresh());
                continue;
            }
            snapshots++;
            if (snapshots == 1)
            {
                var own = view.Frame.Units.Single(u => u.Name == "DESRON 15");
                var at = GeoPoint.Offset(new GeoPoint(own.Lat, own.Lon), 90, 60);
                peer.Send(new MapMessage { Request = view.Request("course", at.Lat, at.Lon, unitId: own.Id) });
            }
            else
            {
                if (!accepted || !refreshing || view.Frozen || packet.Previous != 0) return 6;
                Console.WriteLine(JsonConvert.SerializeObject(view.Frame));
                return 0;
            }
        }
        return 7;
    }
}

internal static class MultiplayerSyncTests
{
    public static void WrongInvitationTamperingAndReplayFailClosed()
    {
        var key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);
        using var bytes = new MemoryStream();
        using var sender = new MapTransport(bytes, key, true);
        sender.Send(new MapMessage { Version = "fixture" });
        var record = bytes.ToArray();
        void Reject(byte[] packet, byte[] invitation, bool host, bool replay = false)
        {
            using var stream = new MemoryStream(packet);
            using var receiver = new MapTransport(stream, invitation, host);
            if (replay)
            {
                Assert.True(receiver.Receive().Version == "fixture", "first record");
                stream.Position = 0;
            }
            try { receiver.Receive(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Accepted an unauthenticated record");
        }
        Reject(record, key, false, true);
        Reject(record, key, true);
        Reject(record, new byte[32], false);
        record[20] ^= 1;
        Reject(record, key, false);
    }

    // Compare an independently decoded view with host truth, preserving the first bad field.
    private static string Difference(JToken expected, JToken actual)
    {
        if (JToken.DeepEquals(expected, actual)) return null;
        if (expected is JObject obj && actual is JObject seen)
        {
            foreach (var field in obj.Properties())
            {
                if (seen[field.Name] == null) return field.Path;
                string error = Difference(field.Value, seen[field.Name]);
                if (error != null) return error;
            }
            return seen.Properties().First(p => obj[p.Name] == null).Path;
        }
        if (expected is JArray list && actual is JArray other && list.Count == other.Count)
            for (int i = 0; i < list.Count; i++)
            {
                string error = Difference(list[i], other[i]);
                if (error != null) return error;
            }
        return expected.Path;
    }

    public static void ObserverDetectsWrongWaypointAndConcealedData()
    {
        var view = new MapFrame { Session = "sample", Revision = 41 };
        view.Units.Add(new MapUnit { Id = 14, Route = { new MapPoint { Lat = 13.5, Lon = 144 } } });
        var expected = JObject.FromObject(view);
        var guest = (JObject)expected.DeepClone();
        guest["Units"][0]["Route"][0]["Lat"] = 13.51;
        Assert.True(Difference(expected, guest) == "Units[0].Route[0].Lat", "first incorrect waypoint");
        guest = (JObject)expected.DeepClone();
        guest["EnemyPlan"] = "hidden";
        Assert.True(Difference(expected, guest) == "EnemyPlan", "unexpected private field");
    }

    internal static (CampaignSim Sim, TaskForce Group) AtSea()
    {
        var sim = TestWorld.NewSim(c => c.fogOfWar = true);
        var group = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        if (!group.AtSea) sim.Orders.Sortie(group);
        group.Position = new GeoPoint(39.5, 134.5);
        group.Route.Clear();
        return (sim, group);
    }

    private static void Wait(Func<bool> done, string where)
    {
        Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(30)), "timeout at " + where);
    }

    public static void SeparateGuestSteersARealGroupOverLoopback()
    {
        var (sim, group) = AtSea();
        var target = GeoPoint.Offset(group.Position, 90, 60);
        var link = new CampaignLink(sim);
        using var host = MapConnection.Host("127.0.0.1", 0, "test-1");
        Wait(() => host.Code != null || host.Error != null, "hosting");
        Assert.True(host.Code != null, host.Error ?? "missing invite");
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, CreateNoWindow = true };
        start.ArgumentList.Add(typeof(MultiplayerPeer).Assembly.Location);
        start.ArgumentList.Add("--multiplayer-peer");
        start.ArgumentList.Add(host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var child = Process.Start(start);
        try
        {
            var output = child.StandardOutput.ReadToEndAsync();
            child.StandardInput.WriteLine(host.Code);
            child.StandardInput.Close();
            Wait(() => host.Connected || host.Error != null || child.HasExited, "handshake");
            Assert.True(host.Connected, host.Error ?? "guest could not join");
            var updates = new MapUpdates();
            host.Send(updates.Publish(link.Capture("Map", true, 0)));
            MapMessage incoming = null;
            Wait(() => host.TryRead(out incoming) || host.Error != null || child.HasExited, "course order");
            Assert.True(incoming?.Request != null, host.Error ?? "no guest order");
            var reply = link.Handle(incoming.Request, "Map");
            Assert.True(reply.Error == null, reply.Error ?? "course failed");
            host.Send(new MapMessage { Reply = reply });
            sim.Advance(sim.State.Now.AddMinutes(1));
            // Omit one application update while keeping the encrypted stream intact.
            updates.Publish(link.Capture("Map", true, 0));
            host.Send(updates.Publish(link.Capture("Map", true, 0)));
            Wait(() => host.TryRead(out incoming) || host.Error != null || child.HasExited, "resync request");
            Assert.True(incoming?.Resync == true && incoming.SyncId > 0, "missing revision detected by guest");
            updates.Reset(incoming.SyncId);
            var expected = link.Capture("Map", true, 0);
            host.Send(updates.Publish(expected));
            Assert.True(child.WaitForExit(30000) && child.ExitCode == 0, "guest exit");
            var actual = JsonConvert.DeserializeObject<MapFrame>(output.GetAwaiter().GetResult());
            Assert.True(actual != null && actual.Revision == expected.Revision &&
                actual.Ticks == sim.State.Now.Ticks && actual.Find(group.Id)?.Controllable == true, "shared helm, revision and clock");
            string difference = Difference(JObject.FromObject(expected), JObject.FromObject(actual));
            Assert.True(difference == null, $"revision {expected.Revision}, tick {expected.Ticks} differs at {difference}");
            var waypoint = actual.Find(group.Id).Route.Last(p => p.Waypoint);
            Assert.True(GeoPoint.DistanceNm(target, new GeoPoint(waypoint.Lat, waypoint.Lon)) < 1 &&
                GeoPoint.DistanceNm(group.Route.Last(p => p.IsWaypoint).Point, target) < 1, "independent route check");
        }
        finally
        {
            if (!child.HasExited) { child.Kill(true); child.WaitForExit(5000); }
        }
    }
}
