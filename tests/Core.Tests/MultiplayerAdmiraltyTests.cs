using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerAdmiraltyTests
{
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
