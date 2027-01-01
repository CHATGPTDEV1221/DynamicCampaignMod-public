using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerJointOrdersTests
{
    // Hold the guest's serialized requests while the host changes the campaign.
    // An old request must be refused on either side of the next publication.
    internal sealed class Pair
    {
        internal readonly CampaignSim Host, Guest;
        internal readonly CampaignLink Link;
        internal readonly MapClient Seat = new(() => 0);
        private readonly MapUpdates _stream = new();
        private readonly GuestProjection _projection = new();
        private MapRequest _sent;

        internal Pair(CampaignSim host, CampaignSim guest = null)
        {
            Host = host;
            Guest = guest ?? TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            Guest.GuestView = true;
            Guest.RemoteSeat = Seat;
            Guest.SubmitOrder = q =>
            {
                Assert.True(_sent == null, "one dispatch per action");
                _sent = MultiplayerLagTests.Transfer(new MapMessage { Request = q }, false, out _).Request;
            };
            Link = new CampaignLink(Host, () => 0);
            Sync();
        }

        internal void Sync() => Sync(present: true);

        internal void Sync(bool present)
        {
            var packet = _stream.Publish(Link.Capture("Map", true, 0));
            Assert.True(Seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "received map");
            _projection.Apply(Guest, Seat.Frame);
            if (present) Seat.Displayed(Seat.Frame);
        }

        internal MapRequest Send(Func<string> submit)
        {
            // Each held request represents an independent click on the same map.
            // Otherwise RouteQueue batches subsequent edits behind the first one.
            Seat.Routes.Clear();
            _sent = null;
            var error = submit();
            Assert.True(error == null && _sent != null, error ?? "guest sent a request");
            return _sent;
        }

        internal MapRequest Decide(Decision choice) => Send(() => Guest.Decide(choice));

        internal MapReply Deliver(MapRequest request)
        {
            var result = Link.Handle(request, "Map");
            return MultiplayerLagTests.Transfer(new MapMessage { Reply = result }, true, out _).Reply;
        }

        internal void Accept(MapRequest request)
        {
            var reply = Deliver(request);
            Assert.True(reply.Error == null, reply.Error ?? request.Action);
            Sync();
        }

        internal void Refuse(MapRequest[] requests, string reason = null, bool conflict = false, bool refresh = false)
        {
            var header = new CampaignSave.Header { CampaignId = Host.State.Definition.Id, CampaignTime = Host.State.Now };
            string before = CampaignSave.Write(Host.State, header);
            foreach (var q in requests)
            {
                var reply = Deliver(q);
                var replay = Deliver(q);
                Assert.True(reply.Error != null && reply.Error != "Stale order." && !reply.Stale &&
                    (reason == null || reply.Error == reason) && (!conflict || reply.Conflict) && (!refresh || reply.Refresh) &&
                    replay.Error == reply.Error && replay.Conflict == reply.Conflict && replay.Refresh == reply.Refresh,
                    $"refused {q.Action} on the current map and repeated its receipt");
            }
            Assert.True(before == CampaignSave.Write(Host.State, header), "no change to orders, resources or roster");
        }
    }

    public static void FormationChangesInvalidateOutstandingCourseAndControlEdits()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var (host, group) = MultiplayerSyncTests.AtSea();
            group.LeavingPortUntil = default;
            var point = GeoPoint.Offset(group.Position, 90, 55);
            Assert.True(host.Missions.Patrol(group, point, 40) == null, "host patrol");
            var pair = new Pair(host);
            var ship = group.Ships[1];
            MapRequest Plot(string action, int index = 0, int count = 0, string key = null) =>
                pair.Send(() => pair.Guest.Forward(action, group.Id, point, index, count: count, type: key,
                    station: new Station { Right = 3, Ahead = 2 }));
            var queued = new[]
            {
                Plot("course"), Plot("move"), Plot("append"), Plot("speed", count: (int)SpeedStep.Half),
                Plot("rules", count: (int)Rules.AvoidContact), Plot("emcon", count: (int)EmconSetting.Off),
                Plot("ring", count: (int)ContactRing.Close), Plot("station", ship.Id), Plot("lead", ship.Id),
                Plot("reset-formation"), Plot("patrol", count: 20), Plot("hunt", count: 20), Plot("cancel"),
                Plot("guard", key: "yokosuka"), Plot("returnport", key: "yokosuka")
            };
            var copy = (TaskForce)pair.Guest.State.Mover(group.Id);
            var draft = new MissionIntent(pair.Guest, copy);
            host.Orders.SetStation(group, ship, new Station { Right = -4, Ahead = 1 });
            if (delivered) pair.Sync();
            Assert.True(draft.Current(pair.Guest, copy) != delivered, "visible formation change invalidates the guest draft");
            pair.Refuse(queued);
            if (!delivered) pair.Sync();
            Assert.True(copy.Stations[ship.Id].Equals(group.Stations[ship.Id]) &&
                copy.Mission.Kind == MissionKind.Patrol, "host formation and patrol retained");

            var local = new MissionIntent(host, group, pair.Link);
            var change = Plot("station", ship.Id);
            var result = pair.Deliver(change);
            Assert.True(result.Error == null && result.OrderRevision > 0 && !local.Current(host, group, pair.Link),
                "an accepted guest edit invalidates the host draft before publication");
            pair.Sync();
            Assert.True(copy.Stations[ship.Id].Right == 3 && copy.Stations[ship.Id].Ahead == 2, "new station displayed");
            host.Orders.SetLeader(group, ship);
            Assert.True(pair.Deliver(change).OrderRevision == result.OrderRevision, "replayed station receipt");
            pair.Sync();
            Assert.True(copy.Ships.Select(h => h.Id).SequenceEqual(group.Ships.Select(h => h.Id)) &&
                copy.Ships[0].Id == ship.Id && !copy.Stations.ContainsKey(ship.Id), "replay cannot displace the new leader");
        }
    }

    public static void SectorChoicesRetainTheParentShownToEachCommander()
    {
        CampaignSim World() => GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        var host = World();
        var group = GameMasterWorlds.AtSea(host, "DESRON 15", new GeoPoint(39.5, 134.5));
        var tree = host.State.Command;
        var sectors = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).Take(2).ToArray();
        Assert.True(tree.AssignToSector(host.State, group.Id, null) == null, "initial theatre command");
        var pair = new Pair(host, World());
        var guest = pair.Guest;
        var copy = guest.State.Mover(group.Id);
        int shown = guest.State.Command.NodeOf(group.Id).ParentId;
        MapRequest Select(string sector, int parent) => pair.Decide(new Decision
            { Kind = "sector", Id = group.Id, Text = sector, Expected = DecisionGuard.Stamp(parent) });

        var draft = new MissionIntent(guest, copy, sectorParent: shown);
        var course = new MissionIntent(guest, copy);
        var delayed = Select(sectors[0].SectorId, shown);
        Assert.True(shown == tree.Root.Id && draft.Current(guest, copy) &&
            tree.AssignToSector(host.State, group.Id, sectors[1].SectorId) == null, "host assigned a different sector");
        pair.Refuse(new[] { delayed }, DecisionGuard.Conflict, conflict: true);
        pair.Sync();

        // A panel selection can predate the refresh, or the first click can be on a row still showing the old parent.
        var oldRow = new MissionIntent(guest, copy, sectorParent: shown);
        Assert.True(!draft.Current(guest, copy) && !oldRow.Current(guest, copy) && course.Current(guest, copy),
            "the changed commander invalidates only the sector choices");
        pair.Refuse(new[] { Select(sectors[0].SectorId, shown) }, DecisionGuard.Conflict, conflict: true);

        int current = guest.State.Command.NodeOf(group.Id).ParentId;
        var local = new MissionIntent(host, group, pair.Link, sectorParent: current);
        Assert.True(current == sectors[1].Id && local.Current(host, group, pair.Link), "both see the new sector");
        var fresh = Select(null, current);
        Assert.True(pair.Deliver(fresh).Error == null && !local.Current(host, group, pair.Link),
            "the guest's reassignment invalidates the host menu before publication");
        pair.Sync();
        Assert.True(tree.NodeOf(group.Id).ParentId == shown && guest.State.Command.NodeOf(group.Id).ParentId == shown,
            "both commanders see the return to theatre command");
    }

    public static void OrdersForTwoGroupsCheckTheOtherGroupsIntentAsWell()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var (host, group) = MultiplayerSyncTests.AtSea();
            group.LeavingPortUntil = default;
            var target = GameMasterWorlds.AtSea(host, "CVBG Kitty Hawk", GeoPoint.Offset(group.Position, 0, 40));
            var pair = new Pair(host);
            var copy = pair.Guest.State.Mover(group.Id);
            var draft = new MissionIntent(pair.Guest, copy, target: target.Id);
            MapRequest To(string action) => pair.Send(() => pair.Guest.Forward(action, group.Id, index: target.Id));
            var queued = new[]
            {
                To("follow"), To("escort"), To("rendezvous"), To("replenish"), To("coverlanding"),
                pair.Decide(new Decision { Kind = "mission", Id = group.Id, Key = "merge", Target = target.Id })
            };
            host.Orders.SetLeader(target, target.Ships[1]);
            if (delivered) pair.Sync();
            Assert.True(draft.Current(pair.Guest, copy) != delivered, "the guest reviews the changed target");
            pair.Refuse(queued, MissionIntent.Changed);
            if (!delivered) pair.Sync();

            var local = new MissionIntent(host, group, pair.Link, target.Id);
            var follow = To("follow");
            target.Position = GeoPoint.Offset(target.Position, 90, 1);
            pair.Accept(follow);
            Assert.True(!local.Current(host, group, pair.Link) && group.Mission?.Kind == MissionKind.Follow &&
                copy.Mission?.TargetId == target.Id, "ordinary motion permits the reviewed order and both seats see it");

            local = new MissionIntent(host, group, pair.Link, target.Id);
            var order = pair.Send(() => pair.Guest.Forward("course", target.Id, GeoPoint.Offset(target.Position, 90, 40)));
            Assert.True(pair.Deliver(order).Error == null && !local.Current(host, group, pair.Link),
                "changing only the target also invalidates the host's review");
            pair.Sync();
            Assert.True(pair.Guest.State.Mover(target.Id).Route.Last().Point.Equals(target.Route.Last().Point),
                "the target's new course reaches the guest");
        }
    }
}
