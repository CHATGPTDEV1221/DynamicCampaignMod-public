using System;
using System.Linq;
using System.IO;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRecoveryTests
{
    private static void WaitFor(Func<bool> done, string message)
    {
        Assert.True(System.Threading.SpinWait.SpinUntil(done, TimeSpan.FromSeconds(15)), message);
    }

    public static void ContentMismatchRefusesConnectionBeforeAnyFrames()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string file = Path.Combine(root, "campaign.json");
            string terrain = Path.Combine(root, "terrain.raw");
            File.WriteAllText(file, "{}");
            File.WriteAllBytes(terrain, new byte[] { 1, 2 });
            var fingerprint = MapCompatibility.Fingerprint(file, terrain);
            Assert.True(MapCompatibility.Matches(new[] { file }, terrain, fingerprint), "matching local files");
            File.WriteAllText(Path.Combine(root, "hull_names.json"), "{}");
            Assert.True(!MapCompatibility.Matches(new[] { file }, terrain, fingerprint), "changed campaign detected");
            using var host = MapConnection.Host("127.0.0.1", 0, "version-a", () => fingerprint);
            WaitFor(() => host.Code != null, "invite generation");
            using var guest = MapConnection.Join("127.0.0.1", host.Port, host.Code, "version-a",
                digest => MapCompatibility.Matches(new[] { file }, terrain, digest));
            WaitFor(() => guest.Error != null && host.Error != null, "content rejection");
            Assert.True(!guest.Connected && !host.Connected && !guest.TryRead(out _), "no world data released");
        }
        finally { Directory.Delete(root, true); }
    }

    public static void RealReconnectPreservesOrdersAndDropsOldAuthority()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var old = new CampaignLink(sim);
        var guest = new MapClient();
        Assert.True(old.Assign(group.Id), "grant");
        var at = GeoPoint.Offset(group.Position, 90, 40);
        MapRequest request;
        using (var host = MapConnection.Host("127.0.0.1", 0, "reconnect"))
        {
            WaitFor(() => host.Code != null, "first invite");
            using var peer = MapConnection.Join("127.0.0.1", host.Port, host.Code, "reconnect");
            WaitFor(() => peer.Connected && host.Connected, "first join");
            host.Send(new MapUpdates().Publish(old.Capture("Map", true, 0)));
            MapMessage packet = null;
            WaitFor(() => peer.TryRead(out packet), "first view");
            Assert.True(guest.Apply(packet), "snapshot accepted");
            request = guest.Request("course", at.Lat, at.Lon);
            peer.Send(new MapMessage { Request = request });
            WaitFor(() => host.TryRead(out packet), "order");
            Assert.True(old.Handle(packet.Request, "Map").Error == null, "course applied");
            peer.Dispose();
            WaitFor(() => host.Error != null, "disconnect observed before receipt");
        }
        guest.Disconnect();
        var next = new CampaignLink(sim);
        using var server = MapConnection.Host("127.0.0.1", 0, "reconnect");
        WaitFor(() => server.Code != null, "new invite");
        using var rejoined = MapConnection.Join("127.0.0.1", server.Port, server.Code, "reconnect");
        WaitFor(() => server.Connected && rejoined.Connected, "second join");
        server.Send(new MapUpdates().Publish(next.Capture("Map", true, 0)));
        MapMessage received = null;
        WaitFor(() => rejoined.TryRead(out received), "recovery picture");
        Assert.True(guest.Apply(received) && guest.Frame.Assigned == 0, "rejoin as observer");
        var endpoint = guest.Frame.Find(group.Id).Route.Last(p => p.Waypoint);
        Assert.True(GeoPoint.DistanceNm(at, new GeoPoint(endpoint.Lat, endpoint.Lon)) < 1, "order retained");
        Assert.True(next.Assign(group.Id) && next.Handle(request, "Map").Error != null, "old receipt cannot repeat order");
    }

    // Match the real codec, including the encrypted record, rather than passing shared objects.
    private static MapMessage ThroughWire(MapMessage message)
    {
        var key = new byte[32];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);
        using var data = new MemoryStream();
        using var writer = new MapTransport(data, key, true);
        using var reader = new MapTransport(data, key, false);
        writer.Send(message);
        data.Position = 0;
        return reader.Receive();
    }

    public static void DamagedViewFreezesUntilAFreshSnapshot()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        var updates = new MapUpdates();
        MapMessage Next() => ThroughWire(updates.Publish(host.Capture("Map", true, 0)));
        Assert.True(host.Assign(group.Id) && guest.Apply(Next()), "initial full picture");
        var quiet = Next();
        Assert.True(quiet.Previous > 0 && quiet.Frame.Units.Count == 0 && quiet.SameBases &&
            quiet.Retained.Contains(group.Id) && guest.Apply(quiet), "suppress unchanged data");
        var target = GeoPoint.Offset(group.Position, 90, 60);
        Assert.True(host.Handle(guest.Request("course", target.Lat, target.Lon), "Map").Error == null, "course");
        var change = Next();
        Assert.True(change.Frame.Find(group.Id).Route.Any() && guest.Apply(change), "incremental route");
        guest.Frame.Find(group.Id).Route[0].Lat += 1;
        Assert.True(!guest.Apply(Next()) && guest.Frozen && guest.Request("pause") == null, "guest detected local drift");
        updates.Reset();
        Assert.True(guest.Apply(Next()) && !guest.Frozen &&
            guest.Frame.Find(group.Id).Route[0].Lat == group.Route[0].Point.Lat, "repaired from host");
        var replay = Next();
        Assert.True(guest.Apply(replay) && guest.Apply(replay) && !guest.Frozen, "duplicate view ignored");
        var other = new CampaignLink(sim);
        Assert.True(!guest.Apply(new MapUpdates().Publish(other.Capture("Map", true, 0))), "foreign session rejected");
        guest.Disconnect();
        Assert.True(guest.Apply(new MapUpdates().Publish(other.Capture("Map", true, 0))) &&
            guest.Frame.Assigned == 0 && guest.Request("course") == null, "reconnected without a stale assignment");
    }

    public static void TwoEncountersUseOneCampaignAndRejectPreviousPhase()
    {
        var sim = TestWorld.NewSim(c => c.fogOfWar = false);
        var state = sim.State;
        var link = new CampaignLink(sim);
        var guest = new MapClient();
        var updates = new MapUpdates();
        void Phase(string phase)
        {
            var visible = link.Capture(phase, true, 0);
            Assert.True(guest.Apply(ThroughWire(updates.Publish(visible))) &&
                guest.Frame.Ticks == state.Now.Ticks && guest.Frame.Points == state.PointsOf(state.PlayerSideId), phase);
        }
        Engagement Contact(TaskForce ours, TaskForce theirs)
        {
            var e = new Engagement { Id = state.NextId(), Point = GeoPoint.Midpoint(ours.Position, theirs.Position),
                At = state.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.OpenSea };
            e.Contacts.Add(ours);
            e.Contacts.Add(theirs);
            state.PendingEngagement = e;
            return e;
        }
        var sea = new GeoPoint(39.5, 134.5);
        var first = GameMasterWorlds.AtSea(sim, "Escort Flotilla 3", sea);
        var foe = GameMasterWorlds.AtSea(sim, "East Sea Fleet Destroyer Flotilla", GeoPoint.Offset(sea, 150, 90));
        Assert.True(link.Assign(first.Id), "first group");
        Phase("Map");
        var queued = guest.Request("course", 25, 135);
        var e = Contact(first, foe);
        Phase("Hold");
        Assert.True(guest.Request("course") == null, "no command during deployment");
        var plan = ContactDefaults.Plan(sim, e, ContactDefaults.Preset(sim, e));
        ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(e)));
        Assert.True(state.PendingEngagement == null && state.Reports.Single(r => r.EngagementId == e.Id).AutoResolved,
            "auto settlement");
        Phase("Ready");
        int ready = 0;
        link.Handle(guest.Request("ready"), "Ready", ready: () => ready++);
        Phase("Map");
        Assert.True(ready == 1 && link.Handle(queued, "Map").Error != null, "old phase refused");

        var second = GameMasterWorlds.AtSea(sim, "DESRON 15", new GeoPoint(25, 135));
        var red = GameMasterWorlds.AtSea(sim, "Frunze Group", GeoPoint.Offset(second.Position, 90, 60));
        Assert.True(link.Assign(second.Id), "delegate before the played encounter");
        Phase("Map");
        var stale = guest.Request("course", 26, 135);
        var beforeBattle = second.Ships.Count;
        var next = Contact(second, red);
        var deployment = new Deployment();
        deployment.TaskForces.Add(second);
        var fight = sim.Battles.Plan(next, deployment);
        var guard = new BattleHandoff();
        int attempt = guard.Begin(next, BattleMode.Cooperative, true);
        Phase("Battle");
        var lost = fight.Units.First(u => u.TaskForce == second);
        var positions = fight.Units.Where(u => u != lost).ToDictionary(u => u.Tag, u => u.SideId == "blue" ? u.Position :
            GeoPoint.Offset(next.Point, 90, 180));
        var readback = new BattleExit.Readback { Hours = 2, Alive = positions, Ended = positions, Destroyed = new[] { lost.Tag } };
        Assert.True(BattleExit.Verdict(fight, readback).Free, "uncontested debrief");
        void Apply() => BattleExit.Leave(sim, fight, readback);
        Assert.True(guard.Complete(attempt, next, Apply) && !guard.Complete(attempt, next, Apply), "settled once");
        Phase("Ready");
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        new GuestProjection().Apply(display, guest.Frame);
        var surviving = display.State.Mover(second.Id) as TaskForce;
        Assert.True(guest.Frame.Assigned == 0 && surviving != null && surviving.Ships.Count == beforeBattle - 1 &&
            surviving.Ships.Select(h => h.Id).SequenceEqual(second.Ships.Select(h => h.Id)),
            "a new guest map has the exact surviving hulls and no stale assignment");
        link.Handle(guest.Request("ready"), "Ready", ready: () => ready++);
        Phase("Map");
        Assert.True(ready == 2 && state.PendingEngagement == null && link.Handle(stale, "Map").Error != null, "second handoff complete");
        string saved = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id,
            Name = "Paired encounters", CampaignTime = state.Now, PlayerSideId = state.PlayerSideId });
        var loaded = CampaignSave.Read(saved, state.Definition, out _, out var error);
        Assert.True(loaded != null && loaded.Reports.Single(r => r.EngagementId == e.Id).AutoResolved &&
            !loaded.Reports.Single(r => r.EngagementId == next.Id).AutoResolved, error ?? "two reports on reload");
    }
}
