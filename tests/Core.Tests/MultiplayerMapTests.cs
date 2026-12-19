using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerMapTests
{
    public static void SameUnitOrdersRejectStaleInput()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var host = new CampaignLink(sim);
        var client = new MapClient();
        MapFrame Frame() => host.Capture("Map", true, 0);
        Assert.True(client.Receive(Frame(), true), "join");
        void Plot(string action, int bearing, int miles)
        {
            var at = GeoPoint.Offset(group.Position, bearing, miles);
            var request = client.Request(action, at.Lat, at.Lon, unitId: group.Id);
            string refused = host.Handle(request, "Map").Error;
            Assert.True(refused == null, refused ?? action);
            Assert.True(host.Handle(request, "Map").Error == null, "receipt reissued");
            Assert.True(client.Receive(Frame(), false), "view");
        }
        Plot("course", 90, 60);
        Plot("append", 45, 150);
        Plot("move", 0, 80);
        var path = group.Route.Where(p => p.IsWaypoint).ToList();
        Assert.True(path.Count == 2 && GeoPoint.DistanceNm(path[0].Point, GeoPoint.Offset(group.Position, 0, 80)) < 1,
            "retry did not append a second time");
        var old = client.Request("course", 25, 135, unitId: group.Id);
        group.Rules = group.Rules == Rules.AvoidContact ? default : Rules.AvoidContact;
        Assert.True(host.Handle(old, "Map").Error != null && group.Route.Contains(path[0]), "stale order refused after a host change");
        Frame();
        Assert.True(!client.Receive(Frame(), false) && client.Frozen && client.Request("course", unitId: group.Id) == null, "gap freezes input");
        Assert.True(client.Receive(Frame(), true) && !client.Frozen, "fresh picture");
        Assert.True(host.Handle(client.Request("course", 25, 135, unitId: group.Id), "Battle").Error != null, "orders held during battle");
    }

    public static void EnemyWithoutContactIsAbsent()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        sim.State.IntelOf(sim.State.PlayerSideId).Contacts.Clear();
        var frame = new CampaignLink(sim).Capture("Map", true, 0);
        Assert.True(sim.State.Definition.fogOfWar && frame.Tracks.Count == 0 && frame.Find(group.Id) != null,
            "no hidden groups leaked");
        // Mover() excludes docked groups. Verify their side and port against the full roster.
        Assert.True(frame.Units.All(u => u.Port == null
            ? sim.State.Mover(u.Id)?.SideId == sim.State.PlayerSideId
            : !u.Airborne && sim.State.TaskForces.Any(g => g.Id == u.Id && g.PortId == u.Port &&
                g.SideId == sim.State.PlayerSideId)), "own forces only, including ships in port");
        var enemy = sim.State.TaskForces.First(t => t.SideId != sim.State.PlayerSideId);
        var intel = sim.State.IntelOf(sim.State.PlayerSideId);
        var previous = new GeoPoint(25, 135);
        intel.Contacts[enemy.Id] = new Contact { MoverId = enemy.Id, Position = previous,
            LastSeen = sim.State.Now, Kind = ContactKind.Surface, Identified = false, Name = "CLASSIFIED" };
        var observed = intel.Contacts[enemy.Id];
        observed.Remember(enemy);
        Assert.True(observed.Units.Count > 0, "fixture remembers the actual hull type before identification");
        var host = new CampaignLink(sim);
        var contact = host.Capture("Map", true, 0).Tracks.Single();
        Assert.True(contact.Lat == previous.Lat && contact.Lon == previous.Lon && contact.Label == "Surface" &&
            contact.Types.Count == 0 && contact.Nation == null,
            "use last known position and classification");
        enemy.Position = new GeoPoint(27, 136);
        var next = host.Capture("Map", true, 0).Tracks.Single();
        Assert.True(next.Key == contact.Key && next.Lat == previous.Lat && next.Lon == previous.Lon, "track did not follow hidden mover");
        intel.Contacts.Clear();
        Assert.True(host.Capture("Map", true, 0).Tracks.Count == 0, "forgotten contact removed");
        observed.Identified = true;
        intel.Contacts[enemy.Id] = observed;
        var reacquired = host.Capture("Map", true, 0).Tracks.Single();
        Assert.True(reacquired.Key != contact.Key && reacquired.Types.SequenceEqual(observed.Units),
            "reacquiring an identified track cannot reveal its previous anonymous identity");
    }

    public static void InvalidOrdersRemainHarmlessAfterReconnect()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        Assert.True(guest.Receive(host.Capture("Map", true, 0), true), "join");
        foreach (var invalid in new[] { guest.Request("course", double.NaN, 135, unitId: group.Id), guest.Request("buy", unitId: group.Id), guest.Request("move", 25, 135, -1, group.Id) })
            Assert.True(host.Handle(invalid, "Map").Error != null, "invalid request rejected");
        var stale = guest.Request("course", 25, 135, unitId: group.Id);
        guest.Disconnect();
        var again = new CampaignLink(sim);
        Assert.True(guest.Frozen && again.Handle(stale, "Map").Error != null &&
            group.Route.Count == 0, "previous connection cannot move group");
        Assert.True(guest.Receive(again.Capture("Map", true, 0), true), "rejoin from snapshot");
    }

    public static void ClockCommandsAreBoundToTheCurrentPhase()
    {
        var host = new CampaignLink(MultiplayerSyncTests.AtSea().Sim);
        var client = new MapClient();
        int holds = 0, ready = 0;
        client.Receive(host.Capture("Map", false, 30), true);
        var pause = client.Request("pause");
        host.Handle(pause, "Map", () => holds++);
        host.Handle(pause, "Map", () => holds++);
        Assert.True(holds == 1, "one pause per request");
        var wrong = client.Request("ready");
        client.Receive(host.Capture("Battle", true, 0), false);
        client.Receive(host.Capture("Ready", true, 0), false);
        Assert.True(host.Handle(wrong, "Ready", ready: () => ready++).Error != null, "old phase cannot resume");
        host.Handle(client.Request("ready"), "Ready", ready: () => ready++);
        Assert.True(ready == 1 && holds == 1, "ready at the barrier");
    }
}
