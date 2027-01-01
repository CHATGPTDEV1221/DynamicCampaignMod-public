using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerBriefingDeliveryTests
{
    private static (CampaignSim Host, AdmiraltyOperation Operation) Operation(bool invasion)
    {
        var (sim, target) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
        });
        if (invasion)
        {
            sim.State.BaseOwner["white_beach"] = "red";
            sim.State.Garrisons["white_beach"] = 4;
            sim.State.Garrisons["fuzhou"] = 1;
            sim.Admiralty.BeachChance = 0;
            return (sim, sim.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious));
        }
        AdmiraltyTests.LandAtSasebo(sim, target);
        sim.Advance(sim.State.Now.AddMinutes(1));
        return (sim, sim.State.Operations.Single(o => o.Template == OperationTemplate.CounterLanding));
    }

    public static void BothLandingOperationsReachEachSeatOnceEvenIfTheOfferWasMissed()
    {
        foreach (bool invasion in new[] { false, true })
        foreach (string timing in new[] { "visible", "immediate", "busy", "deferred", "manual", "stalled", "outcome" })
        {
            var (host, op) = Operation(invasion);
            Assert.True(op?.Status == OrderStatus.Offered, "a real landing operation");
            var guest = TestWorld.NewSim(c => c.fogOfWar = true);
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            long now = 0;
            var seat = guest.RemoteSeat = new MapClient(() => now);
            var link = new CampaignLink(host, () => now);
            var stream = new MapUpdates();
            var projection = new GuestProjection();
            var prompts = new MapPrompts { Operation = timing == "manual" ? 0 : op.Id };
            host.ReadPrompts = () => prompts;
            void Deliver(bool show = true)
            {
                var packet = stream.Publish(link.Capture(prompts.Pause == CampaignPause.Outcome ? "Hold" : "Map", true, 0), now);
                Assert.True(seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "deliver");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame, show);
                if (seat.DisplayAcknowledgement() is MapRequest ack)
                    Assert.True(link.Handle(ack, seat.Frame.Phase).Error == null, "current display proof");
            }
            link.WaitForDisplay();
            link.Refresh(stream, seat.RequestRefresh().SyncId);
            // The first frame can contain only the accepted operation.
            if (timing != "immediate")
            {
                Deliver();
                var offered = guest.State.Operations.Single(o => o.Id == op.Id);
                if (timing != "deferred") guest.Briefings.Observe(true, op.Id, offered.Status);
                if (timing == "visible") guest.Briefings.Presented(null, offered);
            }
            if (timing != "manual") host.Briefings.Presented(null, op);
            Assert.True(host.Admiralty.Accept(op) == null && op.Status == OrderStatus.Active, "accepted on host");
            if (timing == "outcome") prompts.Pause = CampaignPause.Outcome;
            Deliver(timing != "stalled");
            if (timing == "stalled")
            {
                now += 5200;
                Assert.True(link.DisplayStalled && SharedClock.Guest(seat, guest.Prompts) == CampaignPause.Sync, "display hold");
                link.ResumePair(stream, seat.RequestRefresh(true).SyncId);
                Deliver();
                Assert.True(!link.Joining, "presented refresh");
            }
            if (timing == "outcome")
            {
                Assert.True(SharedClock.Guest(seat, guest.Prompts) == CampaignPause.Outcome, "the guest knows who must read");
                prompts.Pause = CampaignPause.None;
                Deliver();
            }
            foreach (var sim in new[] { host, guest })
            {
                bool missed = sim == guest ? timing != "visible" : timing == "manual";
                bool pending = sim.Briefings.Next(sim.State, sim.Prompts, out var order, out var operation);
                Assert.True(pending == missed && order == null, timing + " offers only the unseen operation");
                if (pending)
                {
                    Assert.True(operation.Id == op.Id && operation.Status == OrderStatus.Active, "current decision");
                    sim.Briefings.Presented(null, operation);
                }
            }
            link.Refresh(stream, seat.RequestRefresh().SyncId);
            Deliver();
            Assert.True(!guest.Briefings.Next(guest.State, guest.Prompts, out _, out _) &&
                guest.State.Operations.Single(o => o.Id == op.Id).Status == OrderStatus.Active &&
                host.Admiralty.NextOutcome == null, "no repeat or second decision on repair");
        }
    }

    public static void AManualDeclineAppearingBetweenPicturesIsNewEvidenceButOldDecisionsStayQuiet()
    {
        foreach (bool operation in new[] { false, true })
        {
            var host = TestWorld.NewSim(c => c.fogOfWar = true);
            var s = host.State;
            string side = s.PlayerSideId;
            s.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = s.NextId(), SideId = side, Status = OrderStatus.Declined });
            s.Operations.Add(new AdmiraltyOperation { Id = s.NextId(), SideId = side, Status = OrderStatus.Declined });
            host.ReadPrompts = () => new MapPrompts();
            var pair = new MultiplayerJointOrdersTests.Pair(host);
            int id = s.NextId();
            if (operation)
            {
                var choice = new AdmiraltyOperation { Id = id, SideId = side, Status = OrderStatus.Offered };
                s.Operations.Add(choice);
                Assert.True(host.Admiralty.Decline(choice) == null, "board decline");
            }
            else
            {
                var choice = new AdmiraltyOrder { Id = id, SideId = side, Status = OrderStatus.Offered };
                s.AdmiraltyOrders.Add(choice);
                Assert.True(host.Admiralty.Decline(choice) == null, "order decline");
            }
            pair.Sync();
            var guest = pair.Guest;
            Assert.True(guest.Briefings.Next(guest.State, guest.Prompts, out var order, out var op) &&
                (operation ? op?.Id : order?.Id) == id, "decline visible even with no offered picture or automatic ID");
            guest.Briefings.Presented(order, op);
            pair.Sync();
            Assert.True(!guest.Briefings.Next(guest.State, guest.Prompts, out _, out _), "no historical replays");
        }
    }

    public static void AcceptingTheLastBoardOfferDoesNotGenerateDeclinesForTheOtherSeats()
    {
        var (host, chosen) = Operation(true);
        var s = host.State;
        var alternatives = new[] { new AdmiraltyOperation { Id = s.NextId(), SideId = s.PlayerSideId,
            Template = OperationTemplate.SeaControl, Status = OrderStatus.Offered },
            new AdmiraltyOperation { Id = s.NextId(), SideId = s.PlayerSideId,
                Template = OperationTemplate.Barrier, Status = OrderStatus.Offered } };
        s.Operations.InsertRange(0, alternatives);
        var pair = new MultiplayerJointOrdersTests.Pair(host);
        var guest = pair.Guest;
        Assert.True(host.Admiralty.Accept(chosen) == null && chosen.Status == OrderStatus.Active &&
            alternatives.All(o => o.Status == OrderStatus.Declined && o.WithdrawnWithBoard), "other offers automatically withdrawn");
        pair.Sync();
        Assert.True(guest.Briefings.Next(guest.State, guest.Prompts, out _, out var result) && result.Id == chosen.Id,
            "the accepted operation is the first paper");
        guest.Briefings.Presented(null, result);
        Assert.True(!guest.Briefings.Next(guest.State, guest.Prompts, out _, out _), "no misleading decline notices");
    }

    public static void ResultAndMapHoldsHaveDifferentReasonsAndIndependentRelease()
    {
        var host = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        var state = host.State;
        var outcome = new OrderOutcome { Id = state.NextId(), SideId = state.PlayerSideId };
        state.Outcomes.Add(outcome);
        bool sync = true;
        CampaignPause Reason() => SharedClock.Host(sync ? CampaignPause.Sync : CampaignPause.None,
            host.Admiralty.NextOutcome != null, true);

        Assert.True(Reason() == CampaignPause.Outcome && SharedClock.Badge(Reason(), false) == "Open result" &&
            SharedClock.Text(Reason(), true).Contains("Host"), "name the result and the clock owner");
        Assert.True(SharedClock.ResultAccess(false, true, false, false) == SharedClock.ResultAction.CloseBoard &&
            SharedClock.ResultAccess(false, false, false, false) == SharedClock.ResultAction.Wait &&
            SharedClock.ResultAccess(true, false, false, false) == SharedClock.ResultAction.ClosePanels,
            "replace Admiralty automatically and allow deliberate access from other panels");
        foreach (bool requested in new[] { false, true })
            Assert.True(SharedClock.ResultAccess(requested, true, true, false) == SharedClock.ResultAction.Wait &&
                SharedClock.ResultAccess(requested, true, false, true) == SharedClock.ResultAction.Wait,
                "protect unsent plans, reports and other decisions");
        Assert.True(host.Admiralty.NextOutcome == outcome, "revealing a result cannot acknowledge it");
        host.Admiralty.Read(outcome);
        Assert.True(Reason() == CampaignPause.Sync && SharedClock.Badge(Reason(), true) == "SYNC",
            "the display hold remains after the result is read");
        sync = false;
        Assert.True(Reason() == CampaignPause.Manual &&
            SharedClock.Host(CampaignPause.None, false, false) == CampaignPause.None, "the host chooses when to resume");
    }

    public static void UnreadAssignmentsDoNotDisplaceEachOtherOrExposeTheOtherSide()
    {
        var sim = TestWorld.NewSim();
        var state = sim.State;
        var first = new AdmiraltyOrder { Id = 1, SideId = state.PlayerSideId, Status = OrderStatus.Active };
        var second = new AdmiraltyOrder { Id = 2, SideId = state.PlayerSideId, Status = OrderStatus.Declined };
        state.AdmiraltyOrders.Add(new AdmiraltyOrder { Id = 3, SideId = "red", Status = OrderStatus.Active });
        state.AdmiraltyOrders.Add(first);
        state.AdmiraltyOrders.Add(second);
        var inbox = sim.Briefings;
        inbox.Observe(false, second.Id, OrderStatus.Offered);
        Assert.True(inbox.Next(state, null, out var one, out _) && one == first &&
            inbox.Next(state, null, out var retry, out _) && retry == first, "no loss before successful opening");
        inbox.Presented(first, null);
        Assert.True(inbox.Next(state, null, out var two, out _) && two == second, "an earlier notice cannot displace another");
        inbox.Presented(second, null);
        Assert.True(!inbox.Next(state, null, out _, out _), "empty after both");
    }
}
