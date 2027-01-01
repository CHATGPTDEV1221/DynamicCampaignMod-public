using System;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using Pair = MultiplayerJointOrdersTests.Pair;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerAdmiraltyTests
{
    public static void CounterLandingInstructions()
    {
        var (sim, enemy) = AdmiraltyTests.Threatened();
        var (_, troops) = AdmiraltyTests.LandAtSasebo(sim, enemy);
        var extra = new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = "Transport", Fuel = 1 };
        enemy.Ships.Add(extra);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var op = sim.State.Operations.Single(o => o.Template == OperationTemplate.CounterLanding);
        Assert.True(sim.Admiralty.Accept(op) == null, "operation accepted");
        var pair = new Pair(sim);
        void Observe(string key)
        {
            var phase = sim.Admiralty.PhasesOf(op).Single(o => o.Status == OrderStatus.Active);
            var copy = pair.Guest.State.AdmiraltyOrders.Single(o => o.Id == phase.Id);
            var almostDue = phase.Deadline.AddMinutes(-5);
            Assert.True(phase.TargetId == 0 || copy.TargetId == 0 && copy.TargetHulls.Count == 0, "enemy targets remain private");
            Assert.True(sim.Admiralty.ProgressOf(phase) == pair.Guest.Admiralty.ProgressOf(copy) &&
                Admiralty.HoldsArea(phase) == Admiralty.HoldsArea(copy) &&
                AdmiraltyList.CountsHours(phase) == AdmiraltyList.CountsHours(copy) &&
                AdmiraltyList.Fraction(phase) == AdmiraltyList.Fraction(copy) &&
                AdmiraltyList.Behind(phase, almostDue) == AdmiraltyList.Behind(copy, almostDue), key);
        }
        Observe("counter_start");
        enemy.Ships.Remove(troops[0]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        pair.Sync();
        Observe("counter_one_loss");
        enemy.Ships.Remove(troops[1]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        pair.Sync();
        Observe("counter_hold_control");
    }

    public static void BeachOfferCanBeRedrawnOnEitherSeat()
    {
        // Same campaign and operation builder as BeachLandingTests.TheStaffOffersABeachWhenNoPortFits.
        var host = PortAssaultTests.NewSim();
        var guest = PortAssaultTests.NewSim();
        host.Admiralty.CaptureCandidate = null;
        var op = host.Admiralty.OfferOperation(host.State.PlayerSideId, OperationTemplate.Amphibious);
        Assert.True(op != null, "staff beach offer");
        var phase = host.Admiralty.PhasesOf(op).First();
        Assert.True(phase.Kind == OrderKind.PrepareBeach && phase.CellId != null, "beach identified");
        var pair = new Pair(host, guest);
        var projected = guest.State.Operations.Single(o => o.Id == op.Id);
        var first = guest.Admiralty.PhasesOf(projected).First();
        Assert.True(phase.CellId == first.CellId && host.Admiralty.ChangeDraft(op) != null &&
            guest.Admiralty.ChangeDraft(projected) != null, "both planners can redraw the same beach");
    }

    public static void RepeatedVacancy()
    {
        var host = TestWorld.NewSim(commanderTraits: true);
        var s = host.State;
        var tree = s.Command;
        var node = tree.NodeOf(s.TaskForces.First(t => t.Name == "DESRON 15").Id);
        var veteran = Commanders.PersonOf(s, node);
        veteran.Xp = 1000;
        Replacement Open()
        {
            Assert.True(Commanders.Relieve(s, node) == null, "relieved");
            return tree.Staff.ReplacementFor(node.Id);
        }
        var initial = Open();
        Assert.True(Commanders.Pick(s, node, initial.Candidates[1]) == null, "replacement");
        var old = Open();
        Assert.True(old.Candidates.Contains(veteran.Id), "returning candidate");
        var pair = new Pair(host, TestWorld.NewSim(commanderTraits: true));
        var pending = pair.Decide(new Decision { Kind = "appoint", Id = node.Id, Target = veteran.Id });
        Assert.True(Commanders.Pick(s, node, old.Candidates.First(id => id != veteran.Id)) == null, "slate replaced");
        var current = Open();
        Assert.True(current.Candidates.Contains(veteran.Id) && old.Opened == current.Opened &&
            !old.Candidates.SequenceEqual(current.Candidates), "same time and candidate, different vacancy");
        pair.Refuse(new[] { pending }, DecisionGuard.Conflict, conflict: true);
        Assert.True(node.PersonId == 0 && tree.Staff.ReplacementFor(node.Id) == current, "new slate intact");
        pair.Sync();
        pair.Accept(pair.Decide(new Decision { Kind = "appoint", Id = node.Id, Target = veteran.Id }));
        Assert.True(node.PersonId == veteran.Id, "fresh appointment");
    }

    public static void AnOfferedEscortCannotFollowADiversionWithItsOldObjective()
    {
        foreach (bool divert in new[] { false, true })
        {
            var (host, _) = AdmiraltyTests.Threatened(edit: c => c.Base("yokosuka").depot = true);
            var state = host.State;
            var side = state.PlayerSideId;
            var group = host.Supply.Sail(side, state.Base("yokosuka"), state.Base("guam"),
                new BaseStock { ShipFuelT = 5000 });
            group.LeavingPortUntil = default;
            const OperationTemplate type = OperationTemplate.ConvoyRun;
            var target = host.Admiralty.PlanTargets(type).Single(t => t.MoverId == group.Id);
            var route = host.Admiralty.Draft(type, target).Phases.First().Area;
            foreach (var guard in state.TaskForces.Where(t => t.SideId == side && t.Convoy == null))
            {
                guard.PortId = null;
                guard.Position = route;
            }
            var offer = host.Admiralty.OfferOperation(side, type);
            Assert.True(offer != null && host.Admiralty.PhasesOf(offer).Any(o => o.Kind == OrderKind.CoverConvoy &&
                o.TargetId == group.Id), "staff offer for the sailing convoy");
            var pair = new Pair(host, TestWorld.NewSim(c => { c.fogOfWar = true; c.Base("yokosuka").depot = true; }));
            var answer = pair.Decide(new Decision { Kind = "operation", Id = offer.Id, On = true });
            if (!divert)
            {
                Assert.True(Movement.Advance(group, 2.0 / 60) > 0 && pair.Deliver(answer).Error == null &&
                    offer.Status == OrderStatus.Active, "normal progress keeps an existing staff offer");
                continue;
            }
            var destination = host.Supply.RerouteTargets(group).First(b => b.id != group.Convoy.FromBaseId &&
                host.Nav.SameSea(group.Position, state.Position(b)));
            Assert.True(host.Supply.Reroute(group, destination) == null, "divert the actual loaded convoy");
            Assert.True(pair.Deliver(answer).Error == Decision.RouteChanged &&
                Decision.Answer(host, null, offer, true) == Decision.RouteChanged && offer.Status == OrderStatus.Offered,
                "neither commander can activate the old destination");
            pair.Sync();
            var visible = pair.Guest.State.Operations.Single(o => o.Id == offer.Id);
            var reviewed = pair.Guest.Admiralty.ChangeDraft(visible);
            Assert.True(reviewed?.Target.BaseId == destination.id &&
                reviewed.Phases.Any(o => o.Kind == OrderKind.CoverConvoy && o.TargetId == group.Id) &&
                reviewed.Phases.Any(o => o.Kind == OrderKind.DefendBase && o.BaseId == destination.id),
                "the guest reviews escort and defense for the diverted port");
            var change = pair.Decide(new Decision
            {
                Kind = "plan", Count = (int)type, Id = offer.Id, Index = 1, Key = reviewed.Target.Key,
                Hours = reviewed.Phases.Select(p => p.DurationHours).ToArray(),
                Areas = reviewed.Phases.Select(p => p.Area).ToArray()
            });
            Assert.True(pair.Deliver(change).Error == null && offer.Status == OrderStatus.Cancelled,
                "a reviewed diversion replaces the obsolete operation");
            var active = state.Operations.Single(o => o.Template == type && o.Status == OrderStatus.Active);
            Assert.True(host.Admiralty.PhasesOf(active).Single(o => o.Kind == OrderKind.DefendBase).BaseId == destination.id &&
                active.Summary.Contains(destination.name), "escort and destination agree");
        }
    }

    public static void ConvoyDuration()
    {
        foreach (bool moved in new[] { false, true })
        foreach (bool rerouted in new[] { false, true })
        {
            var (host, _) = AdmiraltyTests.Threatened(edit: c => c.Base("yokosuka").depot = true);
            var s = host.State;
            var convoy = host.Supply.Sail(s.PlayerSideId, s.Base("yokosuka"), s.Base("guam"), new BaseStock { ShipFuelT = 5000 });
            Assert.True(convoy != null && convoy.Route.Count > 0, "convoy sailed");
            convoy.LeavingPortUntil = default;
            var pair = new Pair(host, TestWorld.NewSim(c => { c.fogOfWar = true; c.Base("yokosuka").depot = true; }));
            const OperationTemplate type = OperationTemplate.ConvoyRun;
            PlanDraft Read(CampaignSim sim)
            {
                var target = sim.Admiralty.PlanTargets(type).FirstOrDefault(x => x.MoverId == convoy.Id);
                return target == null ? null : sim.Admiralty.Draft(type, target);
            }
            var draft = Read(pair.Guest);
            var baseline = Read(host);
            Assert.True(draft != null && baseline != null, "convoy eligible on both seats");
            var request = pair.Decide(new Decision
            {
                Kind = "plan", Count = (int)type, Key = draft.Target.Key,
                Hours = draft.Phases.Select(p => p.DurationHours).ToArray(),
                Areas = draft.Phases.Select(p => p.Area).ToArray(), EditedAreas = Array.Empty<int>()
            });
            if (moved)
            {
                Assert.True(Movement.Advance(convoy, 2.0 / 60) > 0, "two minutes underway");
                s.Now = s.Now.AddMinutes(2);
            }
            if (rerouted)
            {
                convoy.Convoy.ToBaseId = "misawa";
                pair.Refuse(new[] { request }, DecisionGuard.Conflict, conflict: true);
                Assert.True(!s.Operations.Any(o => o.Planned), "a different destination must be reviewed");
                continue;
            }
            var live = Read(host);
            Assert.True(live != null, "same convoy still eligible");
            double Cover(PlanDraft plan) => plan.Phases.Single(x => x.Kind == OrderKind.CoverConvoy).DurationHours;
            var delta = (int)Math.Round(Math.Abs(Cover(draft) - Cover(live)) * 3600);
            var reply = pair.Deliver(request);
            Assert.True(!moved || delta >= 60, "remaining time changed during delivery");
            Assert.True(reply.Error == null, reply.Error ?? "live ETA accepted");
            var ordered = s.Operations.Single(o => o.Planned);
            Assert.True(Math.Abs(host.Admiralty.PhasesOf(ordered).Single(p => p.Kind == OrderKind.CoverConvoy).DurationHours -
                Cover(live)) < .01, "the authoritative duration uses the current ETA");
        }
    }

    public static void NextOperationNameSurvivesPruningAndTargetedInterdictionStaysSpecific()
    {
        var host = TestWorld.NewSim();
        var s = host.State;
        var pair = new Pair(host);
        s.AdmiraltyPruned.Operations[s.PlayerSideId] = 4;
        var order = new AdmiraltyOrder { Id = s.NextId(), SideId = s.PlayerSideId, Kind = OrderKind.Interdict,
            TargetId = 44444, BaseId = "guam", Required = 2, Progress = 1, Status = OrderStatus.Active };
        s.AdmiraltyOrders.Add(order);
        pair.Sync();
        var copy = pair.Guest.State.AdmiraltyOrders.Single(o => o.Id == order.Id);
        Assert.True(copy.TargetId == 0 && host.Admiralty.ProgressOf(order) == pair.Guest.Admiralty.ProgressOf(copy) &&
            host.Admiralty.NextName(s.PlayerSideId) == pair.Guest.Admiralty.NextName(s.PlayerSideId),
            "the public objective and next operation name agree without disclosing the target");
    }

    public static void FirstAnswerWinsWhenTheTwoSeatsDisagree()
    {
        foreach (bool operation in new[] { false, true })
        foreach (bool guestFirst in new[] { false, true })
        foreach (bool accept in new[] { false, true })
        {
            var sim = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            var s = sim.State;
            var order = new AdmiraltyOrder
            {
                Id = s.NextId(), SideId = s.PlayerSideId, Kind = OrderKind.Barrier, Title = "Cover the strait",
                Status = OrderStatus.Offered, Offered = s.Now, OfferLapses = s.Now.AddHours(8), DurationHours = 24
            };
            s.AdmiraltyOrders.Add(order);
            AdmiraltyOperation op = null;
            if (operation)
            {
                op = new AdmiraltyOperation { Id = s.NextId(), SideId = s.PlayerSideId, Name = "Barrier",
                    Template = OperationTemplate.SeaControl, Status = OrderStatus.Offered, Offered = s.Now,
                    OfferLapses = order.OfferLapses };
                s.Operations.Add(op);
                op.Phases.Add(order.Id);
                order.OperationId = op.Id;
                order.Phase = 1;
                order.Status = OrderStatus.Pending;
            }
            var host = new CampaignLink(sim);
            var guest = new MapClient();
            guest.Receive(host.Capture("Map", true, 0), true);
            var request = guest.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = operation ? "operation" : "order",
                Id = op?.Id ?? order.Id, On = guestFirst ? accept : !accept });
            string GuestAnswer() => host.Handle(request, "Map").Error;
            string HostAnswer() => Decision.Answer(sim, operation ? null : order, op, guestFirst ? !accept : accept);
            Assert.True((guestFirst ? GuestAnswer() : HostAnswer()) == null, "first valid answer accepted");
            Assert.True((guestFirst ? HostAnswer() : GuestAnswer()) != null, "opposite answer rejected");
            var expected = accept ? OrderStatus.Active : OrderStatus.Declined;
            Assert.True((op?.Status ?? order.Status) == expected, "first answer retained on host");
            guest.Receive(host.Capture("Map", true, 0), true);
            var display = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(display);
            display.GuestView = true;
            new GuestProjection().Apply(display, guest.Frame);
            Assert.True((operation ? display.State.Operations.Single(o => o.Id == op.Id).Status :
                display.State.AdmiraltyOrders.Single(o => o.Id == order.Id).Status) == expected, "guest sees the same result");
        }
    }

    public static void OrdersFollowHostDecisionsWithoutDisclosingEnemyTargets()
    {
        var sim = TestWorld.NewSim();
        var s = sim.State;
        var enemy = s.TaskForces.First(t => !s.IsPlayerSide(t.SideId));
        var op = new AdmiraltyOperation { Id = s.NextId(), Name = "Barrier", SideId = s.PlayerSideId, Status = OrderStatus.Offered };
        var order = new AdmiraltyOrder
        {
            Id = s.NextId(), SideId = s.PlayerSideId, Title = "Cover the strait", Briefing = "Stay on station",
            Kind = OrderKind.Barrier, Offered = s.Now, OfferLapses = s.Now.AddHours(8), Status = OrderStatus.Offered,
            TargetId = enemy.Id, TargetHulls = { 987654 }, Area = new GeoPoint(32.25, 129.5), AreaNm = 40,
            ThreatArea = new GeoPoint(34, 130), Required = 24, OperationId = op.Id
        };
        op.Phases.Add(order.Id);
        s.Operations.Add(op);
        s.AdmiraltyPruned.Done = 3;
        s.AdmiraltyPruned.Renown = 40;
        s.AdmiraltyOrders.Add(order);
        s.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = s.NextId(), SideId = enemy.SideId, Title = "Hidden report" });
        s.Operations.Add(new AdmiraltyOperation { Id = s.NextId(), SideId = enemy.SideId, Name = "Hidden plan" });
        var link = new CampaignLink(sim);
        var guest = new MapClient();
        var updates = new MapUpdates();
        var map = new GuestProjection();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        display.GuestView = true;
        MapMessage Send() => MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
        void Receive(MapMessage message)
        {
            Assert.True(guest.Apply(message), "received host board");
            map.Apply(display, guest.Frame);
        }
        var first = Send();
        Assert.True(!first.Frame.Admiralty.Contains("Hidden") && !first.Frame.Admiralty.Contains("987654"), "no private orders or hulls on the wire");
        Receive(first);
        var old = guest.Frame;
        var board = display.State;
        Assert.True(board.AdmiraltyPruned.Done == 3 && board.AdmiraltyPruned.Renown == 40, "order history totals");
        AdmiraltyOrder Phase() => board.AdmiraltyOrders.Single(o => o.Id == order.Id);
        Assert.True(Phase().TargetId == 0 && Phase().TargetHulls.Count == 0 && Phase().Area.Lat == 32.25 &&
            Phase().Area.Lon == 129.5 && Phase().ThreatArea.Lat == 34 && Phase().OfferLapses == order.OfferLapses &&
            board.Operations.Single(o => o.Id == op.Id).Phases.Single() == order.Id, "briefing and map positions");
        var same = Send();
        Assert.True(same.SameAdmiralty && same.Frame.Admiralty == null, "omit unchanged board");
        Receive(same);
        op.Status = order.Status = OrderStatus.Active;
        order.Progress = 4;
        Receive(Send());
        map.Apply(display, old);
        Assert.True(Phase().Status == OrderStatus.Active && Phase().Progress == 4, "host progress wins over stale frame");
        order.Progress = 12;
        Receive(Send());
        Assert.True(Phase().Progress == 12 && board.Now == s.Now, "progress while paused");
        s.Operations.Remove(op);
        s.AdmiraltyOrders.Remove(order);
        Receive(Send());
        Assert.True(board.AdmiraltyOrders.All(o => o.Id != order.Id) && board.Operations.All(o => o.Id != op.Id), "pruned on both maps");
    }
}
