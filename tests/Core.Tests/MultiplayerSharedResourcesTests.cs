using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSharedResourcesTests
{
    // Keep a real guest projection. Hold the serialized request while the host
    // changes the same resource, sometimes publishing that change before delivery.
    private sealed class Pair
    {
        public readonly CampaignSim Host, Guest;
        private readonly CampaignLink _link;
        private readonly MapUpdates _stream = new MapUpdates();
        private readonly GuestProjection _projection = new GuestProjection();
        private MapRequest _sent;
        private long _now;

        public Pair(CampaignSim host, CampaignSim guest)
        {
            Host = host;
            Guest = guest;
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            _link = new CampaignLink(host, () => _now);
            guest.GuestView = true;
            guest.RemoteSeat = new MapClient(() => _now);
            guest.SubmitOrder = request => _sent = MultiplayerLagTests.Transfer(
                new MapMessage { Request = request }, false, out _).Request;
            Show();
        }

        public void Show()
        {
            _now += 100;
            var frame = _stream.Publish(_link.Capture("Map", true, 0), _now);
            var seat = Guest.RemoteSeat;
            Assert.True(seat.Apply(MultiplayerLagTests.Transfer(frame, true, out _)), "guest accepts picture");
            _projection.Apply(Guest, seat.Frame);
            seat.Displayed(seat.Frame);
            Assert.True(Guest.State.PointsOf("blue") == Host.State.PointsOf("blue"), "same points on both maps");
        }

        public MapRequest Hold(Decision choice)
        {
            _sent = null;
            Assert.True(Guest.Decide(choice) == null && _sent != null, "submitted " + choice.Kind);
            return _sent;
        }

        public MapReply Deliver(MapRequest request) => _link.Handle(request, "Map");

        public void Conflict(MapRequest request)
        {
            int before = Host.State.PointsOf("blue");
            var reply = Deliver(request);
            Assert.True(reply.Conflict && reply.Error == DecisionGuard.Conflict &&
                Host.State.PointsOf("blue") == before, "conflicting order refused without billing");
        }
    }

    private static CampaignSim Logistics()
    {
        var sim = TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.Base("kure").depot = true;
        });
        sim.State.Points["blue"] = 1000;
        return sim;
    }

    public static void DelayedDepotAndPriorityChangesNeverReplaceNewerOrders()
    {
        var pair = new Pair(Logistics(), Logistics());
        var host = pair.Host;
        var state = host.State;
        var port = state.Base("guam");
        var source = pair.Hold(new Decision { Kind = "supply-source", Place = port.id, Text = "yokosuka" });
        Assert.True(host.Supply.SetSource(port, state.Base("kure")) == null, "host selects another depot");
        pair.Conflict(source);
        pair.Show();
        Assert.True(pair.Guest.State.SupplySources[port.id] == "kure", "host depot retained");

        var reset = pair.Hold(new Decision { Kind = "supply-source", Place = port.id });
        var priority = pair.Hold(new Decision { Kind = "supply-priority", Place = port.id, Count = (int)SupplyPriority.High });
        var level = state.PriorityOf(port.id) == SupplyPriority.Low ? SupplyPriority.Medium : SupplyPriority.Low;
        BaseOrders.PlayerSetsPriority(state, host.Flow, port.id, level);
        pair.Show();
        Assert.True(pair.Deliver(reset).Error == null, "priority does not block a source edit on the same base");
        pair.Conflict(priority);
        Assert.True(host.Supply.SetSource(port, state.Base("kure")) == null && pair.Deliver(reset).Error == null,
            "an old successful receipt cannot reset a later host selection");
        pair.Show();
        Assert.True(pair.Guest.State.SupplySources[port.id] == "kure" && pair.Guest.State.PriorityOf(port.id) == level,
            "both edits survive delayed replies");
    }

    public static void RelativeSupplyAndReserveStepsAccumulateOnceWithoutResettingOtherValues()
    {
        var pair = new Pair(Logistics(), Logistics());
        const string field = "kadena";
        var weapons = pair.Hold(new Decision { Kind = "supply-limit", Place = field, Count = 1, On = true });
        var fuel = pair.Hold(new Decision { Kind = "supply-limit", Place = field, Count = -1 });
        var reserve = pair.Hold(new Decision { Kind = "reserve", Place = field, Count = 1 });
        var host = pair.Host;
        Assert.True(BaseOrders.PlayerSetsLimits(host.State, host.Flow, field, 0.5, 0.8) == null &&
            BaseOrders.SetReserve(host.State, field, 0.5), "host changes stocks before delivery");
        foreach (var request in new[] { weapons, fuel, reserve })
            Assert.True(pair.Deliver(request).Error == null && pair.Deliver(request).Error == null, "step and duplicate");
        pair.Show();
        foreach (var sim in new[] { host, pair.Guest })
        {
            var values = sim.Flow.LimitsOf(field);
            Assert.True(values.Weapons == LogisticsReadout.Step(0.5, 1) && values.Fuel == LogisticsReadout.Step(0.8, -1) &&
                Math.Abs(BaseOrders.ReserveOf(sim.State, field) - 0.5 - BaseOrders.ReserveStep) < 1e-9,
                "each step uses the latest base settings exactly once");
        }
    }

    public static void EscortChangesUseTheReviewedLaneAndKeepUnrelatedPurchases()
    {
        var sim = RefitTests.World();
        sim.Lanes.Update();
        var pair = new Pair(sim, RefitTests.World());
        var lanes = sim.Lanes.Network.LanesOf("blue").Where(l => sim.Attrition.GetEscortLevel(l.Key) == EscortLevel.None).Take(2).ToArray();
        MapRequest Raise(int index) => pair.Hold(new Decision { Kind = "escort-level", Key = lanes[index].Key, Count = (int)EscortLevel.Strong });
        var contested = Raise(0);
        var independent = Raise(1);
        int points = sim.State.PointsOf("blue");
        Assert.True(sim.Attrition.SetEscortLevel(lanes[0].Key, EscortLevel.Light) == null, "host selects light");
        pair.Show();
        pair.Conflict(contested);
        Assert.True(pair.Deliver(independent).Error == null && pair.Deliver(independent).Error == null, "different lane");
        pair.Show();
        Assert.True(pair.Guest.Attrition.GetEscortLevel(lanes[0].Key) == EscortLevel.Light &&
            pair.Guest.Attrition.GetEscortLevel(lanes[1].Key) == EscortLevel.Strong &&
            sim.State.PointsOf("blue") == points - LaneAttrition.StrongCost - LaneAttrition.LightCost, "pay for each accepted level once");
    }

    public static void FleetPurchasesRecheckTheBalanceAndNeverSpendTheSamePointsTwice()
    {
        var sim = RefitTests.World();
        var state = sim.State;
        state.Points["blue"] = LaneFlow.BuyCost;
        sim.Lanes.Update();
        var pair = new Pair(sim, RefitTests.World());
        var late = pair.Hold(new Decision { Kind = "tonnage" });
        Assert.True(sim.Flow.BuyTonnage("blue") == null, "host spends the remaining points");
        double pool = state.SeaLanes.TonnageOf("blue");
        Assert.True(pair.Deliver(late).Error != null && state.PointsOf("blue") == 0, "no credit for the guest");
        state.Points["blue"] = LaneFlow.BuyCost;
        Assert.True(pair.Deliver(late).Error != null && state.SeaLanes.TonnageOf("blue") == pool, "replenished funds do not revive a refusal");
        pair.Show();
        var next = pair.Hold(new Decision { Kind = "tonnage" });
        Assert.True(pair.Deliver(next).Error == null && state.SeaLanes.TonnageOf("blue") > pool, "a new purchase succeeds");
        pair.Show();
        Assert.True(pair.Guest.State.SeaLanes.TonnageOf("blue") == state.SeaLanes.TonnageOf("blue") && state.PointsOf("blue") == 0, "shared merchant fleet");
    }

    public static void AirliftAndTransportRequestsShareAircraftAndInventoryExactlyOnce()
    {
        var sim = Logistics();
        var state = sim.State;
        var depot = state.Base("yokosuka");
        state.SupplyPriorities["misawa"] = SupplyPriority.High;
        state.StockOf("misawa").Ammo["AirToAir"] = 0;
        state.StockOf("atsugi").Add("AirToAir", state.TargetOf("atsugi").AmmoOf("AirToAir") + 200);
        var pair = new Pair(sim, Logistics());
        var flight = pair.Hold(new Decision { Kind = "airlift", Place = "misawa" });
        var purchase = pair.Hold(new Decision { Kind = "transport", Place = depot.id });
        Assert.True(sim.Airlift.Request("blue", state.Base("misawa"), out _) == null, "host dispatches a flight");
        int remaining = state.StockOf("atsugi").AmmoOf("AirToAir");
        int transports = sim.Airlift.FleetOf(depot).Airframes.Count;
        int points = state.PointsOf("blue");
        Assert.True(pair.Deliver(flight).Error != null && state.StockOf("atsugi").AmmoOf("AirToAir") == remaining,
            "another request for the same destination takes no cargo");
        Assert.True(pair.Deliver(purchase).Error == null && pair.Deliver(purchase).Error == null, "independent transport purchase");
        pair.Show();
        foreach (var seat in new[] { sim, pair.Guest })
            Assert.True(seat.State.PendingFlights.Count(p => p.Airlift != null) == 1 &&
                seat.Airlift.FleetOf(seat.State.Base(depot.id)).Airframes.Count == transports + Airlift.FlightSize &&
                seat.State.PointsOf("blue") == points - Airlift.NewAirliftCost, "one flight and one paid addition");
    }

    public static void CompetingDefencePurchasesDoNotBuyTheSameOfferTwice()
    {
        CampaignSim World()
        {
            var sim = BaseDefenceTests.World();
            sim.State.Definition.ground.defences["US"] = new List<DefenceOffer>
            {
                new DefenceOffer { unit = "usa_sam_site_nike_hercules", tier = "long" },
                new DefenceOffer { unit = "usa_aaa_vulcan", tier = "aa" }
            };
            sim.State.Defenders["sasebo"].Clear();
            sim.State.Points["blue"] = 1000;
            return sim;
        }
        var pair = new Pair(World(), World());
        var port = pair.Host.State.Base("sasebo");
        var offers = pair.Host.Invasions.OffersAt(port);
        MapRequest Buy(DefenceOffer offer) => pair.Hold(new Decision
            { Kind = "defence", Place = port.id, Type = offer.unit, Text = offer.tier });
        var same = Buy(offers[0]);
        var other = Buy(offers[1]);
        Assert.True(pair.Host.Invasions.BuyDefence(port, offers[0]) == null, "host orders the first defence");
        pair.Show();
        pair.Conflict(same);
        Assert.True(pair.Deliver(other).Error == null, "unrelated offer still has room");
        pair.Show();
        Assert.True(pair.Guest.State.BuildOrders.Where(o => o.Defence).Select(o => o.UnitIni).SequenceEqual(offers.Select(o => o.unit)) &&
            pair.Guest.State.PointsOf("blue") == 1000 - offers.Sum(o => Invasions.PriceOf(o.tier).Points), "two different defences paid once");
    }

    public static void ShipyardRechecksOrdersAndCancellationCannotRemoveAReplacement()
    {
        CampaignSim World() => TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue", nation = "US", tier = 0 });
        });
        var host = World();
        host.State.Points["blue"] = 2000;
        var pair = new Pair(host, World());
        var yard = host.Shipyards;
        var ship = yard.CatalogueOf("blue").First(e => e.unit == "usn_ff_knox_84");
        var port = yard.ChoiceYards(ship).First();
        MapRequest Buy() => pair.Hold(new Decision
        {
            Kind = "yard", Place = port.id, Type = ship.unit, Count = 1, Price = yard.OrderCostOf(ship),
            Index = yard.CatalogueOf("blue").ToList().IndexOf(ship)
        });
        var stale = Buy();
        Assert.True(yard.Order(ship, yardId: port.id) == null, "host order");
        pair.Conflict(stale);
        pair.Show();
        var original = yard.OrdersOf("blue").Single();
        var cancel = pair.Hold(new Decision { Kind = "cancel-build", Id = original.Id });
        Assert.True(yard.Cancel(original) == null && yard.Order(ship, yardId: port.id) == null, "same-tick replacement");
        var replacement = yard.OrdersOf("blue").Single();
        pair.Show();
        pair.Conflict(cancel);
        Assert.True(replacement.Id != original.Id && yard.OrdersOf("blue").Single() == replacement, "original receipt cannot target its replacement");
        var reviewed = pair.Hold(new Decision { Kind = "cancel-build", Id = replacement.Id });
        Assert.True(pair.Deliver(reviewed).Error == null && pair.Deliver(reviewed).Error == null &&
            host.State.PointsOf("blue") == 2000, "reviewed cancellation refunds once");
        pair.Show();
        Assert.True(pair.Deliver(Buy()).Error == null, "current purchase after a cancellation");
        pair.Show();
        Assert.True(pair.Guest.Shipyards.OrdersOf("blue").Single().YardId == port.id &&
            pair.Guest.State.PointsOf("blue") == 2000 - yard.OrderCostOf(ship), "new order and charge agree");
    }

    public static void PortEditsRequireTheOriginalSourceAndDestinationRosters()
    {
        foreach (string action in new[] { "form", "transfer" })
        {
            var sim = RefitTests.World();
            var (from, selected) = RefitTests.InPort(sim, group: "Source");
            var (to, resident) = RefitTests.InPort(sim, group: "Destination");
            var (other, moved) = RefitTests.InPort(sim, group: "Reserve");
            var pair = new Pair(sim, RefitTests.World());
            MapRequest Order() => pair.Hold(new Decision { Kind = action, Place = from.PortId,
                Items = new[] { selected.Id }, Target = action == "transfer" ? to.Id : 0 });
            var delayed = Order();
            var changed = action == "transfer" ? to : from;
            Assert.True(sim.Orders.MoveShips(new[] { (other, 0) }, changed) == null, "host moves another ship");
            pair.Show();
            pair.Conflict(delayed);
            Assert.True(from.Ships.Contains(selected) && to.Ships.Contains(resident) && changed.Ships.Contains(moved),
                "a stale edit cannot undo the host move");
            var fresh = Order();
            Assert.True(pair.Deliver(fresh).Error == null && pair.Deliver(fresh).Error == null, "reviewed roster accepted once");
            pair.Show();
            foreach (var seat in new[] { sim, pair.Guest })
            {
                int Group(Hull ship) => seat.State.TaskForces.Single(t => t.Ships.Any(h => h.Id == ship.Id)).Id;
                Assert.True(Group(selected) != from.Id && (Group(selected) == to.Id) == (action == "transfer") &&
                    Group(moved) == changed.Id && Group(resident) == to.Id, "both maps retain the accepted roster");
            }
        }
    }

    public static void SimultaneousSplitsUseHullIdentitiesInsteadOfStaleRowNumbers()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var pair = new Pair(sim, TestWorld.NewSim(c => c.fogOfWar = true));
        var ships = group.Ships.ToArray();
        MapRequest Split() => pair.Hold(new Decision { Kind = "split", Id = group.Id, Items = new[] { ships[1].Id } });
        var before = Split();
        var (first, error) = sim.Orders.SplitAtSea(group, new[] { 0 }, "First");
        Assert.True(error == null && first.Ships.Single() == ships[0], "host removes the first row");
        pair.Conflict(before);
        Assert.True(group.Ships.SequenceEqual(ships.Skip(1)), "no other hull is split");
        pair.Show();
        Assert.True(pair.Deliver(Split()).Error == null, "select the same ship on the new roster");
        pair.Show();
        foreach (var seat in new[] { sim, pair.Guest })
        {
            int Group(Hull ship) => seat.State.TaskForces.Single(t => t.Ships.Any(h => h.Id == ship.Id)).Id;
            Assert.True(Group(ships[0]) == first.Id && Group(ships[2]) == group.Id &&
                Group(ships[1]) != group.Id && Group(ships[1]) != first.Id, "three groups and no lost hulls");
        }
    }
}
