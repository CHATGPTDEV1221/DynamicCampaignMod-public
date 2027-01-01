using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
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

    private static CampaignSim Pacific()
    {
        var sim = RefitTests.World();
        sim.Lanes.Update();
        return sim;
    }
    private static BaseDefinition Destination(CampaignSim sim)
    {
        var s = sim.State;
        var side = s.PlayerSideId;
        var to = Supply.Destinations(s, side).FirstOrDefault(b =>
            Supply.SourceOf(s, b) is BaseDefinition d &&
            sim.Lanes.Network.Lane(d.id + ">" + b.id) != null &&
            sim.Supply.DepotsOf(side).Any(o => o.id != d.id && o.id != b.id) &&
            !s.IsDepot(b) && SupplyChain.ChoosesDepot(s, b));
        Assert.True(to != null, "supply destination");
        return to;
    }

    // Healthy: both recent counts are 3. Both reroute waits are 2880 minutes.
    // Read through the normal panel API so local timer reconstruction is visible.
    public static void RerouteAndRecentDeliveries()
    {
        var host = Pacific();
        var s = host.State;
        var b = Destination(host);
        var usual = Supply.SourceOf(s, b);
        var other = host.Supply.DepotsOf(s.PlayerSideId)
            .Where(d => d.id != usual.id && d.id != b.id)
            .OrderBy(d => GeoPoint.DistanceNm(s.Position(d), s.Position(b))).First();
        var held = host.Flow.DeliveriesInto(b);
        Assert.True(held.HasValue, "active lane");
        var record = held.Value.Record;
        record.Last = s.Now.AddHours(-2);
        record.Next = s.Now.AddHours(4);
        record.Count = 3;
        record.Recent.Clear();
        for (int i = 0; i < 3; ++i)
            record.Recent.Add(new LaneDeliveryRecord
            {
                At = record.Last.AddHours(6 * (i - 2)), LoadedT = 100, ArrivedT = 70 + i, Quality = 70 + i
            });
        var pair = new Pair(host, Pacific());
        var guest = pair.Guest;
        var copy = guest.State.Base(b.id);
        int hostHistory = LogisticsReadout.Deliveries(host, b).Last.Count;
        int guestHistory = LogisticsReadout.Deliveries(guest, copy)?.Last.Count ?? -1;
        Assert.True(hostHistory == 3, "three arrivals");
        Assert.True(hostHistory == guestHistory && guest.State.SeaLanes.Deliveries.Keys.All(k =>
            guest.Lanes.Network.Lane(k)?.SideId == s.PlayerSideId), "three real deliveries and no opposing schedules");
        var change = pair.Hold(new Decision { Kind = "supply-source", Place = b.id, Text = other.id });
        Assert.True(pair.Deliver(change).Error == null, "change supplier");
        pair.Show();
        Assert.True(guest.Supply.SourceOf(copy)?.id == other.id, "displayed route");
        var from = host.Flow.FirstDeliveryOf(b);
        Assert.True(from.HasValue && from.Value.At == s.Now.AddHours(LaneFlow.FirstDeliveryHours), "first delivery after two days");
        int hostWait = (int)(from.Value.At - s.Now).TotalMinutes;
        int guestWait = Minutes(guest, copy);
        int guestNotice = LogisticsReadout.FirstDelivery(guest, copy) != null ? 1 : 0;
        var rejoin = new Pair(host, Pacific()).Guest;
        int rejoinWait = Minutes(rejoin, rejoin.State.Base(b.id));
        Assert.True(guestWait == hostWait && guestNotice == 1 && rejoinWait == hostWait, "48-hour reroute wait survives a fresh join");
        s.Now = s.Now.AddHours(47);
        pair.Show();
        Assert.True(Minutes(guest, copy) == 60, "one hour remains on the authoritative clock");
    }

    private static int Minutes(CampaignSim sim, BaseDefinition b)
    {
        var delivery = sim.Flow.DeliveriesInto(b);
        return delivery.HasValue ? (int)System.Math.Round((delivery.Value.Record.Next - sim.State.Now).TotalMinutes) : -1;
    }

    // Both cuts should move from zero to 50 percent, then expire.
    // Both readouts should show the friendly loss before expiry.
    public static void DepotDamageAndShippingLoss()
    {
        var host = Pacific();
        var s = host.State;
        var b = Destination(host);
        var depot = Supply.SourceOf(s, b);
        string key = depot.id + ">" + b.id;
        var pair = new Pair(host, Pacific());
        var guest = pair.Guest;
        var copy = guest.State.Base(b.id);
        int Cut(CampaignSim sim) => (int)System.Math.Round(100 * sim.Flow.RowOf(key).OutputCut);
        Assert.True(Cut(host) == 0 && Cut(guest) == 0, "initial output");
        DepotStrikes.Hit(s, depot);
        DepotStrikes.Hit(s, depot);
        host.Flow.Invalidate();
        host.Lanes.RecordSinking(s.PlayerSideId, s.Position(b), s.Now, tonnes: 180);
        pair.Show();
        int local = Cut(host), remote = Cut(guest);
        int hostLoss = LogisticsReadout.Deliveries(host, b)?.Sunk != null ? 1 : 0;
        int guestLoss = LogisticsReadout.Deliveries(guest, copy)?.Sunk != null ? 1 : 0;
        Assert.True(local == 50 && hostLoss == 1, "two strikes and a sinking");
        Assert.True(remote == local && guestLoss == hostLoss &&
            DepotStrikes.RepairedAt(s, depot.id) == DepotStrikes.RepairedAt(guest.State, depot.id),
            "output cuts, repair time and friendly lost tonnage match");
        host.Lanes.RecordSinking("red", s.Position(depot), s.Now, tonnes: 600);
        pair.Show();
        Assert.True(guest.Lanes.RecentSinkings().Count() == 2 && guest.Lanes.RecentSinkings().Sum(x => x.Tonnes) == 180,
            "enemy crosses reveal no cargo losses");
        s.Now = s.Now.AddDays(8);
        pair.Show();
        int expired = Cut(host), expiredCopy = Cut(guest);
        Assert.True(expired == 0 && !host.Lanes.RecentSinkings().Any(), "host repair and expiry");
        Assert.True(expiredCopy == 0 && !guest.Lanes.RecentSinkings().Any(), "damage and crosses expire on both seats");
    }

    // Control should move one ship. A newly queued sortie should require review.
    public static void TransferAcrossQueuedSortie()
    {
        foreach (bool queue in new[] { false, true })
        {
            var catalog = new WeatherEffectsTests.SmallCraftCatalog();
            var host = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
            GuestProjection.UseDirectCommand(host);
            var to = host.State.TaskForces.First(t => MapOrders.Docked(host, t) && t.Name == "DESRON 15");
            to.Ships.Add(new Hull { Id = host.State.NextShipId(), Name = "Patrol boat", UnitIni = "jmsdf_ptg_test", Fuel = 1 });
            var (from, selected) = RefitTests.InPort(host, port: to.PortId, group: "Source");
            host.Weather.Sample = (at, time) => new WeatherSample { Point = at, Utc = time, SeaState = 7, WindKnots = 45 };
            var pair = new Pair(host, TestWorld.NewSim());
            var removal = queue ? pair.Hold(new Decision { Kind = "decommission", Place = to.PortId, Items = new[] { to.Ships[0].Id } }) : null;
            var delayed = pair.Hold(new Decision
            {
                Kind = "transfer", Place = to.PortId, Target = to.Id, Items = new[] { selected.Id }
            });
            Assert.True(!to.SailWhenCalm && !to.Ships.Contains(selected), "initial roster");
            if (queue)
            {
                host.Orders.SortieWhenCalm(to);
                pair.Conflict(removal);
            }
            Assert.True(to.SailWhenCalm == queue && !to.AtSea, "weather-delayed sortie");
            var reply = pair.Deliver(delayed);
            int moved = to.Ships.Contains(selected) ? 1 : 0;
            Assert.True(queue || moved == 1 && reply.Error == null, "ordinary transfer succeeds");
            pair.Show();
            int displayed = pair.Guest.State.TaskForces.Single(t => t.Id == to.Id).Ships.Any(h => h.Id == selected.Id) ? 1 : 0;
            Assert.True(displayed == moved && (queue ? reply.Conflict && moved == 0 : reply.Error == null && moved == 1),
                "a queued sortie changes the terms of a transfer even in the same port");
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

    public static void DepotRunsAreBoundToTheSourceShownBeforeIssue()
    {
        var host = Logistics();
        const OperationTemplate kind = OperationTemplate.ConvoyRun;
        var state = host.State;
        var port = state.Base("guam");
        var a = state.Base("yokosuka");
        var b = state.Base("kure");
        state.StockOf(port.id).ShipFuelT = 0;
        state.StockOf(a.id).ShipFuelT = state.StockOf(b.id).ShipFuelT = 1000000;
        Assert.True(host.Supply.SetSource(port, a) == null, "first depot");
        host.Lanes.Update();
        var pair = new Pair(host, Logistics());
        PlanDraft Read(CampaignSim sim)
        {
            var target = sim.Admiralty.PlanTargets(kind).FirstOrDefault(t => t.MoverId == 0 && t.BaseId == port.id);
            Assert.True(target != null, "a long run to the receiving port");
            return sim.Admiralty.Draft(kind, target);
        }
        Decision Issue(PlanDraft draft) => new Decision { Kind = "plan", Key = draft.Target.Key, Count = (int)kind,
            Expected = DecisionGuard.RunLeg(pair.Guest.State, draft.Target), Hours = draft.Phases.Select(p => p.DurationHours).ToArray(),
            Areas = draft.Phases.Select(p => p.Area).ToArray() };
        var choice = Issue(Read(pair.Guest));
        var delayed = pair.Hold(choice);
        double left = state.StockOf(a.id).ShipFuelT, right = state.StockOf(b.id).ShipFuelT;
        var quota = state.NextPlanned;
        int before = state.TaskForces.Count;
        Assert.True(host.Supply.SetSource(port, b) == null, "change supplier behind the planner");
        pair.Conflict(delayed);
        Assert.True(CampaignDecisions.ReviewPlan(host, choice, null, null, out _, out _) != null &&
            left == state.StockOf(a.id).ShipFuelT && right == state.StockOf(b.id).ShipFuelT &&
            state.NextPlanned == quota && state.TaskForces.Count == before && !state.Operations.Any(o => o.Planned),
            "neither submission path can charge the new depot or consume the plan");
        pair.Show();
        var current = Issue(Read(pair.Guest));
        Assert.True(current.Expected != choice.Expected, "explicitly review the new depot");
        var fresh = pair.Hold(current);
        Assert.True(pair.Deliver(fresh).Error == null && pair.Deliver(fresh).Error == null &&
            state.TaskForces.Count == before + 1 && state.StockOf(a.id).ShipFuelT == left &&
            state.StockOf(b.id).ShipFuelT < right, "one new sailing from the reviewed depot");
    }

    public static void AGuestCannotReleaseSharedBaseSettingsToAutomation()
    {
        var pair = new Pair(Logistics(), Logistics());
        var sim = pair.Host;
        var s = sim.State;
        const string port = "guam";
        BaseOrders.PlayerSetsPriority(s, sim.Flow, port, SupplyPriority.High);
        pair.Show();
        const string setting = BaseOrders.Priority;
        Assert.True(BaseOrders.Locked(s, port, setting), "reviewed manual supply setting");
        var result = pair.Deliver(pair.Hold(new Decision { Kind = "let-base", Place = port, Text = setting }));
        Assert.True(result.Error != null && BaseOrders.Locked(s, port, setting) && s.PriorityOf(port) == SupplyPriority.High,
            "a retired release action cannot restore automation under direct command");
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

    public static void TransportPurchasesInvalidateSameMinuteMerchantEstimates()
    {
        var host = Logistics();
        host.Lanes.Update();
        var pair = new Pair(host, Logistics());
        string side = host.State.PlayerSideId;
        double first = host.Flow.NeedOf(side);
        var when = host.State.Now;
        var purchase = pair.Hold(new Decision { Kind = "transport", Place = "yokosuka" });
        Assert.True(pair.Deliver(purchase).Error == null, "transport purchase");
        double current = host.Flow.NeedOf(side);
        host.Flow.Invalidate();
        double fresh = host.Flow.NeedOf(side);
        pair.Show();
        double quoted = pair.Guest.Flow.NeedOf(side);
        Assert.True(first > 0 && System.Math.Abs(first - fresh) > .001 && current == fresh && System.Math.Abs(quoted - fresh) < .001,
            $"same-minute need {first}, host {current}, guest {quoted}, recalculated {fresh}");
        double before = host.Flow.TonnageOf(side);
        int points = host.State.PointsOf(side);
        var buy = pair.Hold(new Decision { Kind = "tonnage" });
        Assert.True(pair.Deliver(buy).Error == null && pair.Deliver(buy).Error == null && host.State.Now == when &&
            host.State.PointsOf(side) == points - LaneFlow.BuyCost &&
            System.Math.Abs(host.Flow.TonnageOf(side) - before - LaneFlow.BuyShare * quoted) < .001,
            "the paid shipping amount matches the displayed quantity");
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

    public static void ASharedAirliftCarriesTheHostsRouteWarningOnce()
    {
        var sim = TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.Base("vladivostok").depot = true;
            c.Base("knevichi").port = "vladivostok";
        });
        var state = sim.State;
        state.StockOf("chitose").Ammo["AirToAir"] = 0;
        state.StockOf("atsugi").Add("AirToAir", state.TargetOf("atsugi").AmmoOf("AirToAir") + 200);
        state.BaseOwner["misawa"] = "red";
        var pair = new Pair(sim, TestWorld.NewSim());
        var request = pair.Hold(new Decision { Kind = "airlift", Place = "chitose" });
        Assert.True(pair.Deliver(request).Error == null && pair.Deliver(request).Error == null, "airlift accepted once");
        pair.Show();
        foreach (var view in new[] { sim, pair.Guest })
            Assert.True(view.State.PendingFlights.Count(p => p.Airlift?.ToBaseId == "chitose") == 1 &&
                view.State.Feed.Count(m => m.Text?.Contains("Unescorted") == true) == 1, "both seats see the route warning once");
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
