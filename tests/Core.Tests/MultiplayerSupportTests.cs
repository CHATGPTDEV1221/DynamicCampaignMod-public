using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSupportTests
{
    private sealed class Pair
    {
        public readonly CampaignSim Display;
        private readonly CampaignLink _link;
        private readonly MapClient _client = new MapClient();
        private readonly MapUpdates _updates = new MapUpdates();
        private readonly GuestProjection _projection = new GuestProjection();
        private MapRequest _order;

        public Pair(CampaignSim host, CampaignSim display)
        {
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(display);
            _link = new CampaignLink(host);
            Display = display;
            display.GuestView = true;
            display.RemoteSeat = _client;
            display.SubmitOrder = order => _order = order;
            Refresh();
        }

        public void Refresh()
        {
            var frame = _link.Capture("Map", true, 0);
            var packet = MultiplayerLagTests.Transfer(_updates.Publish(frame), true, out _);
            Assert.True(_client.Apply(packet), "verified guest picture");
            _projection.Apply(Display, _client.Frame);
        }

        public MapRequest Order(string action, Mover mover, int target = 0, string key = null, GeoPoint at = default)
        {
            _order = null;
            var message = Display.Forward(action, mover.Id, at, target, type: key);
            Assert.True(message == null && _order != null, message ?? action);
            return MultiplayerLagTests.Transfer(new MapMessage { Request = _order }, false, out _).Request;
        }

        public void Send(MapRequest order, bool valid = true)
        {
            var reply = _link.Handle(order, "Map");
            Assert.True((reply.Error == null) == valid, order.Action + ": " + (reply.Error ?? "unexpected acceptance"));
            Refresh();
        }
    }

    public static void TankerAndReceiverMustBothMatchTheLatestOrders()
    {
        var sim = TankerTests.Sim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(34.5, 141);
        var (tanker, receiver) = TankerTests.SharedFlights(sim, at);
        var pair = new Pair(sim, TankerTests.Sim());
        var remote = (Flight)pair.Display.State.Mover(tanker.Id);
        var other = (Flight)pair.Display.State.Mover(receiver.Id);
        Assert.True(remote.TankerFuelT == 90, "project the transferable load separately from aircraft fuel");
        pair.Send(pair.Order("tanker-station", tanker, at: tanker.Position));
        Assert.True(remote.Mission?.Kind == MissionKind.TankerStation && tanker.Mission?.Kind == remote.Mission.Kind,
            "station acknowledged on both maps");

        var late = pair.Order("refuel", tanker, receiver.Id);
        Assert.True(sim.Missions.Course(receiver, GeoPoint.Offset(at, 90, 5), false) == null, "host changes receiver course");
        pair.Send(late, false);
        Assert.True(tanker.Mission?.Kind == MissionKind.TankerStation && receiver.MeetingTankerId == 0,
            "stale rendezvous cannot redirect either aircraft");

        pair.Send(pair.Order("refuel", tanker, tanker.Id), false);
        pair.Send(pair.Order("refuel", tanker, int.MaxValue), false);
        var order = pair.Order("refuel", tanker, receiver.Id);
        pair.Send(order);
        Assert.True(remote.Mission?.Kind == MissionKind.Refuel && remote.Mission.TargetId == receiver.Id &&
            other.MeetingTankerId == receiver.MeetingTankerId, "same receiver and rendezvous");
        for (int i = 0; i < 30 && tanker.Mission != null; i++) sim.Advance(sim.State.Now.AddMinutes(1));
        pair.Send(order); // A retry returns the original receipt without transferring more fuel.
        Assert.True(tanker.Mission == null && remote.Mission == null && receiver.FuelNm > receiver.MaxFuelNm * 0.95 &&
            tanker.TankerFuelT < 90 && Math.Abs(remote.TankerFuelT - tanker.TankerFuelT) < 1e-6 &&
            Math.Abs(other.FuelNm - receiver.FuelNm) < 1e-6, "actual transfer reflected on the guest map");
    }

    public static void FleetSupportUsesFriendlyTargetsAndKeepsTheExactLane()
    {
        CampaignSim Start() => GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        var sim = Start();
        var group = sim.State.TaskForces.Single(g => g.Name == "DESRON 15");
        var landing = GameMasterWorlds.AtSea(sim, "Darwin Amphibious Group", GeoPoint.Offset(group.Position, 90, 20));
        landing.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = landing.Position };
        var pair = new Pair(sim, Start());
        var copy = (TaskForce)pair.Display.State.Mover(group.Id);
        pair.Send(pair.Order("guard", group, key: "yokosuka"));
        Assert.True(copy.Mission?.Kind == MissionKind.GuardBase && copy.Mission.BaseId == "yokosuka", "guard a friendly port");
        pair.Send(pair.Order("guard", group, key: "vladivostok"), false);
        pair.Send(pair.Order("coverlanding", group, group.Id), false);
        Assert.True(copy.Mission?.Kind == MissionKind.GuardBase, "a refusal preserves the guard order");
        pair.Send(pair.Order("coverlanding", group, landing.Id));
        Assert.True(copy.Mission?.Kind == MissionKind.CoverLanding && copy.Mission.TargetId == landing.Id, "screen landing group");

        var lanes = sim.Lanes.Network.Segments;
        var ours = lanes.Where(s => s.SideId == group.SideId).OrderBy(s => s.DistanceNm(group.Position)).First();
        var enemy = lanes.First(s => s.SideId != group.SideId);
        pair.Send(pair.Order("coverlane", group, key: enemy.Id), false);
        pair.Send(pair.Order("coverlane", group, key: ours.Id));
        Assert.True(copy.Mission?.Kind == MissionKind.CoverLane && copy.Mission.SegmentId == ours.Id &&
            group.Mission.SegmentId == ours.Id && copy.Route.Count == group.Route.Count, "same supply lane and route");

        var squadron = sim.State.Squadrons.Single(s => s.Name == "VP-40");
        var aircraft = squadron.Airframes.First(a => a.UnitIni == "usn_p-3c");
        var spec = sim.Catalog.Aircraft(aircraft.UnitIni);
        var patrol = new Flight
        {
            Id = sim.State.NextId(), Name = "Patrol", SquadronId = squadron.Id, SideId = squadron.SideId,
            UnitIni = aircraft.UnitIni, LoadoutName = spec.LoadoutsIn(sim.State.Now.Year).First().Name,
            Position = ours.Mid, SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm
        };
        aircraft.Status = AirframeStatus.Airborne;
        patrol.Airframes.Add(aircraft);
        sim.State.Flights.Add(patrol);
        pair.Refresh();
        pair.Send(pair.Order("coverlane", patrol, key: enemy.Id), false);
        pair.Send(pair.Order("coverlane", patrol, key: ours.Id));
        var search = pair.Display.State.Mover(patrol.Id).Mission;
        Assert.True(search?.Kind == MissionKind.Search && search.SegmentId == ours.Id &&
            patrol.Mission.SegmentId == ours.Id, "the guest sees the patrol aircraft covering the same lane");
    }
}
