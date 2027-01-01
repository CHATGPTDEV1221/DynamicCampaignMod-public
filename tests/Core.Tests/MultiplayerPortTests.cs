using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerPortTests
{
    // Queue through the actual guest submission path. Change the host's terms
    // while the serialized request is in transit.
    private sealed class Exchange
    {
        private readonly CampaignSim _sim;
        private readonly CampaignLink _host;
        public readonly MapClient Guest = new MapClient(() => 0);
        public readonly List<MapRequest> Sent = new List<MapRequest>();

        internal Exchange(CampaignSim sim)
        {
            GuestProjection.UseDirectCommand(sim);
            _sim = sim;
            _host = new CampaignLink(sim, () => 0);
            Guest.Receive(_host.Capture("Map", true, 0), true);
            sim.RemoteSeat = Guest;
            sim.SubmitOrder = request =>
            {
                Assert.True(Guest.Pending.Track(request, 0), "track once");
                Sent.Add(request);
            };
        }

        internal string Send(Decision d)
        {
            _sim.GuestView = true;
            try { return _sim.Decide(d); }
            finally { _sim.GuestView = false; }
        }

        internal MapReply Deliver() => _host.Handle(Sent.Single(), "Map");
    }

    private static Decision Cancel(TaskForce group, Hull ship) => new Decision
        { Kind = "cancel-refit", Place = group.PortId, Id = group.Id, Target = ship.Id };

    public static void ReplacementRefitCannotBeCancelled() => ChangedJob("LandAttack");
    public static void IdenticalSameTickRefitCannotBeCancelled() => ChangedJob("Late");
    public static void RefundAtTwentyFourHoursRequiresReview() => ChangedJob(null);

    private static void ChangedJob(string replacement)
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var port = sim.State.Base(group.PortId);
        var link = new Exchange(sim);
        Assert.True(sim.Refits.Order(port, group, ship, "Late") == null && ship.RefitPaid > 0, "paid order");
        Assert.True(link.Send(Cancel(group, ship)) == null, "queued cancellation");
        if (replacement == null) sim.State.Now = sim.State.Now.AddHours(24);
        else Assert.True(sim.Refits.Cancel(port, group, ship) == null &&
            sim.Refits.Order(port, group, ship, replacement) == null, "replacement");
        int balance = sim.State.PointsOf(group.SideId);
        string stock = GuestProjection.Pack(sim.State.StockOf(port.id));
        string work = GuestProjection.Pack(ship);
        var reply = link.Deliver();
        Assert.True(reply.Conflict && reply.Refresh && reply.Error == DecisionGuard.Conflict &&
            balance == sim.State.PointsOf(group.SideId) && stock == GuestProjection.Pack(sim.State.StockOf(port.id)) &&
            work == GuestProjection.Pack(ship), "no stale cancellation or inventory change");
    }

    public static void ProgressDoesNotInvalidateRefund()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var link = new Exchange(sim);
        int points = sim.State.PointsOf(group.SideId);
        Assert.True(sim.Refits.Order(sim.State.Base(group.PortId), group, ship, "Late") == null, "order");
        link.Send(Cancel(group, ship));
        ship.RefitHoursLeft -= 1;
        sim.State.Now = sim.State.Now.AddHours(1);
        Assert.True(link.Deliver().Error == null && ship.RefitTo == null && sim.State.PointsOf(group.SideId) == points,
            "same job and refund");
    }

    public static void RefitIdentitySurvivesCancellationAndReplication()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        GuestProjection.UseDirectCommand(sim);
        var port = sim.State.Base(group.PortId);
        Assert.True(sim.Refits.Order(port, group, ship, "Late") == null && ship.RefitGeneration == 1, "first job");
        Assert.True(sim.Refits.Order(port, group, ship, "Late") != null && ship.RefitGeneration == 1, "rejected job");
        Assert.True(sim.Refits.Cancel(port, group, ship) == null && ship.RefitGeneration == 1, "cancel keeps generation");
        Assert.True(sim.Refits.Order(port, group, ship, "Late") == null && ship.RefitGeneration == 2, "same tick replacement");
        var copy = RefitTests.World();
        GuestProjection.UseDirectCommand(copy);
        var view = new CampaignLink(sim).Capture("Map", true, 0);
        new GuestProjection().Apply(copy, view);
        var received = copy.State.TaskForces.Single(t => t.Id == group.Id).Ships.Single();
        var choice = Cancel(group, ship);
        Assert.True(received.RefitGeneration == 2 &&
            DecisionGuard.Expected(sim, choice) == DecisionGuard.Expected(copy, choice), "guest sees the same job");
    }

    public static void OnePendingRefitPerHull()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var second = new Hull { Id = sim.State.NextShipId(), UnitIni = ship.UnitIni, Name = "Second" };
        group.Ships.Add(second);
        var link = new Exchange(sim);
        Decision Order(Hull hull) => new Decision { Kind = "refit", Id = group.Id, Target = hull.Id, Place = group.PortId, Text = "Late" };
        Assert.True(link.Send(Order(ship)) == null && link.Send(Order(second)) == null, "independent jobs");
        Assert.True(link.Send(Cancel(group, ship)) != null && link.Sent.Count == 2, "order still pending");
    }

    public static void CancellationBlocksDuplicatesAndReplacement()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var link = new Exchange(sim);
        sim.Refits.Order(sim.State.Base(group.PortId), group, ship, "Late");
        Assert.True(link.Send(Cancel(group, ship)) == null && link.Send(Cancel(group, ship)) != null &&
            link.Send(new Decision { Kind = "refit", Place = group.PortId, Id = group.Id, Target = ship.Id, Text = "Late" }) != null &&
            link.Sent.Count == 1, "one outstanding cancellation");
    }

    public static void ChangedDecommissionPriceProtectsWholeBatch()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var second = new Hull { Id = sim.State.NextShipId(), UnitIni = ship.UnitIni, Name = "Second" };
        group.Ships.Add(second);
        var link = new Exchange(sim);
        ship.Ammo.Clear();
        ship.Ammo["shell"] = 1;
        int quote = sim.Shipyards.DecommissionPoints(ship, group.SideId);
        int balance = sim.State.PointsOf(group.SideId);
        link.Send(new Decision { Kind = "decommission", Place = group.PortId, Items = new[] { second.Id, ship.Id } });
        Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
        Assert.True(quote != sim.Shipyards.DecommissionPoints(ship, group.SideId), "rearming changes price");
        var reply = link.Deliver();
        Assert.True(reply.Conflict && reply.Refresh && reply.Error == DecisionGuard.Conflict && group.Ships.Count == 2 &&
            sim.State.PointsOf(group.SideId) == balance, "reject entire changed batch");
    }

    public static void LastEscortLeavesBeforeDelivery() => ReviewGroups(1, -1, false);
    public static void EscortArrivesBeforeDelivery() => ReviewGroups(0, 1, false);
    public static void ChangedGroupInvalidatesTheWholeBatch() => ReviewGroups(1, -1, true);
    public static void UnchangedSurvivalAllowsAnEscortTransfer() => ReviewGroups(2, -1, false);
    public static void UnrelatedTransfersDoNotBlockRemoval() => ReviewGroups(1, 0, false);
    public static void ConfirmedDissolutionSurvivesClockProgress() => ReviewGroups(0, 0, true);

    private static void ReviewGroups(int escorts, int change, bool batch)
    {
        var sim = RefitTests.World();
        var (group, chosen) = RefitTests.InPort(sim, group: "Patrol");
        var (other, second) = RefitTests.InPort(sim, group: "Reserve");
        var (support, spare) = RefitTests.InPort(sim, group: "Support");
        void AddEscort(TaskForce to) => to.Ships.Add(new Hull
            { Id = sim.State.NextShipId(), UnitIni = chosen.UnitIni, Name = "Escort" });
        for (int i = 0; i < escorts; i++) AddEscort(group);
        AddEscort(support);
        var link = new Exchange(sim);
        int[] selected = batch ? new[] { second.Id, chosen.Id } : new[] { chosen.Id };
        Assert.True(link.Send(new Decision { Kind = "decommission", Place = group.PortId, Items = selected }) == null,
            "reviewed removal queued");
        if (change != 0 || !batch)
        {
            var from = change < 0 ? group : support;
            var to = change < 0 ? support : change > 0 ? group : other;
            Assert.True(sim.Orders.MoveShips(new[] { (from, from.Ships.Count - 1) }, to) == null, "escort transferred");
        }
        sim.State.Now = sim.State.Now.AddMinutes(2);
        int points = sim.State.PointsOf(group.SideId);
        var reply = link.Deliver();
        bool changed = (escorts == 0) != (escorts + change == 0);
        if (changed)
            Assert.True(reply.Conflict && reply.Refresh && sim.State.PointsOf(group.SideId) == points &&
                group.Ships.Contains(chosen) && other.Ships.Contains(second) && sim.State.TaskForces.Contains(group),
                "no part of the batch applied after survival changed");
        else
            Assert.True(reply.Error == null && !group.Ships.Contains(chosen) && sim.State.TaskForces.Contains(group) == (escorts > 0) &&
                sim.State.TaskForces.Contains(other) == !batch && support.Ships.Contains(spare), "approved consequences only");
    }

    public static void APendingDepartureCannotBeUndoneByAnOlderYardOrder()
    {
        foreach (bool remove in new[] { false, true })
        foreach (bool same in new[] { false, true })
        {
            var sim = RefitTests.World();
            var (group, ship) = RefitTests.InPort(sim);
            var (other, _) = RefitTests.InPort(sim, port: group.PortId, group: "Independent");
            var exchange = new Exchange(sim);
            var choice = remove ? new Decision { Kind = "decommission", Place = group.PortId, Items = new[] { ship.Id } } :
                new Decision { Kind = "refit", Id = group.Id, Place = group.PortId, Target = ship.Id, Text = "Late" };
            Assert.True(exchange.Send(choice) == null, "reviewed in port");
            int points = sim.State.PointsOf(group.SideId);
            string stores = GuestProjection.Pack(sim.State.StockOf(group.PortId));
            var departing = same ? group : other;
            departing.SailWhenCalm = true;
            var result = exchange.Deliver();
            Assert.True(departing.SailWhenCalm, "the newer departure remains queued");
            if (same)
                Assert.True(result.Conflict && result.Refresh && group.Ships.Contains(ship) && ship.RefitTo == null &&
                    sim.State.PointsOf(group.SideId) == points && stores == GuestProjection.Pack(sim.State.StockOf(group.PortId)),
                    "a stale yard request cannot dissolve or immobilize a departing force");
            else
                Assert.True(result.Error == null && (remove ? !group.Ships.Contains(ship) : ship.RefitTo == "Late"),
                    "an unrelated departure does not block work");
        }
    }

    public static void ConfirmedDecommissionPaysExactlyOnce()
    {
        var sim = RefitTests.World();
        var (group, ship) = RefitTests.InPort(sim);
        var link = new Exchange(sim);
        int expected = sim.State.PointsOf(group.SideId) + sim.Shipyards.DecommissionPoints(ship, group.SideId);
        link.Send(new Decision { Kind = "decommission", Place = group.PortId, Items = new[] { ship.Id } });
        Assert.True(link.Deliver().Error == null && link.Deliver().Error == null && group.Ships.Count == 0 &&
            sim.State.PointsOf(group.SideId) == expected, "one payout for a repeated request");
    }

    public static void CarrierDestinationMustStillMatch()
    {
        var (sim, group, ship) = CarrierAirTests.World(atSea: false);
        var link = new Exchange(sim);
        var first = sim.Shipyards.AircraftAshore(group, ship).First().Field;
        link.Send(new Decision { Kind = "decommission", Place = group.PortId, Items = new[] { ship.Id } });
        sim.Invasions.Capture(first, "red", new List<GroundUnit>());
        Assert.True(sim.Shipyards.AircraftAshore(group, ship).First().Field != first, "new destination");
        var reply = link.Deliver();
        Assert.True(reply.Conflict && reply.Refresh && reply.Error == DecisionGuard.Conflict && group.Ships.Contains(ship), "carrier kept");
    }

    public static void CrossingSevenDaysExpiresOnlySeaMarkers()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim);
        var now = sim.State.Now;
        sim.Lanes.RecordSinking(sim.State.PlayerSideId, sim.State.TaskForces.First().Position, now.AddDays(-7));
        MapFrame Frame() => link.Capture("Map", true, 0);
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        var projection = new GuestProjection();
        var boundary = Frame();
        projection.Apply(display, boundary);
        int revision = display.Lanes.SinkingsRevision;
        Assert.True(display.Lanes.RecentSinkings().Count() == 1, "inclusive boundary");
        sim.State.Now = now.AddTicks(1);
        var expired = Frame();
        Assert.True(GuestProjection.Unpack<MapLayers>(expired.Layers).Crosses.Count == 0 &&
            ReferenceEquals(expired.Fronts, boundary.Fronts), "expired without a land rebuild");
        projection.Apply(display, expired);
        Assert.True(display.Lanes.SinkingsRevision != revision && !display.Lanes.RecentSinkings().Any(),
            "renderer receives the removal");
        sim.State.Now = now;
        var restored = Frame();
        projection.Apply(display, restored);
        Assert.True(restored.LayerHash == boundary.LayerHash && display.Lanes.RecentSinkings().Count() == 1, "rollback");
        link.Refresh(new MapUpdates(), 1);
        Assert.True(Frame().LayerHash == restored.LayerHash, "full refresh agrees");
    }
}
