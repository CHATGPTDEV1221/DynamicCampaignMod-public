using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Strategy;

internal static class MultiplayerLogisticsTests
{
    private static ConvoysViewModel Open(CampaignSim sim)
    {
        var model = new ConvoysViewModel(sim, new ShipyardViewModelTests.Pictures(sim.Catalog),
            b => { }, b => { }, p => { });
        model.Refresh();
        return model;
    }

    // Same paused minute, no local button callback on the receiving host.
    // Both existing panels should match the fresh control after a guest order.
    public static void PausedLaneAskAfterRemoteLimit()
    {
        var host = ShipyardViewModelTests.NewSim();
        var guest = ShipyardViewModelTests.NewSim();
        host.Lanes.Update();
        guest.Lanes.Update();
        var s = host.State;
        var lane = host.Lanes.Network.LanesOf(s.PlayerSideId)
            .FirstOrDefault(l => !l.TopUp && !l.Trunk && !s.IsDepot(s.Base(l.ToId)));
        Assert.True(lane != null, "a non-trunk supply lane");
        var target = s.TargetOf(lane.ToId).Copy();
        target.ShipFuelT = 6000;
        s.Targets[lane.ToId] = target;
        s.StockOf(lane.ToId).ShipFuelT = 0;
        s.StockOf(lane.FromId).ShipFuelT += 1000000;
        Assert.True(host.Flow.SetLimits(lane.ToId, 1, 1) == null, "set initial supply limit");
        var pair = new SharedMapFixture(host, guest);
        var home = Open(host);
        var away = Open(guest);
        int Displayed(ConvoysViewModel m) => (int)Math.Round(m.SeaLanes.Single(r => r.Key == lane.Key).Line.AskT);
        int before = Displayed(home);
        Assert.True(before > 0, "nonzero demand");
        int beforeGuest = Displayed(away);
        var now = s.Now;
        Assert.True(guest.Decide(new Decision { Kind = "supply-limit", Place = lane.ToId, On = false, Count = -1 }) == null, "guest changed fuel limit");
        pair.Deliver();
        Assert.True(s.Now == now && host.Flow.LimitsOf(lane.ToId).Fuel < 1, "same campaign minute");
        home.Refresh();
        away.Refresh();
        int panel = Displayed(home), projected = Displayed(away);
        int actual = (int)Math.Round(host.Flow.RowOf(lane.Key).AskT);
        int fresh = Displayed(Open(host));
        Assert.True(actual != before && actual == fresh, "new flow shown in a freshly opened panel");
        Assert.True(before == beforeGuest && actual == projected && panel == actual,
            "the two open panels recalculate at the same paused minute");
        int builds = away.Builds;
        pair.Sync();
        away.Refresh();
        Assert.True(away.Builds == builds, "idle publishing does not rebuild unchanged lanes");
    }

    // Use an existing open depot tab and retain the paused campaign time.
    // A healthy deployed guest sees the same damaged badge and later repair.
    public static void DepotPanelAfterStrike()
    {
        var host = ShipyardViewModelTests.NewSim();
        var guest = ShipyardViewModelTests.NewSim();
        host.Lanes.Update();
        guest.Lanes.Update();
        var pair = new SharedMapFixture(host, guest);
        var home = Open(host);
        var away = Open(guest);
        home.DepotsTab.Command.Execute(null);
        away.DepotsTab.Command.Execute(null);
        home.Refresh();
        away.Refresh();
        var id = home.Depot.BaseId;
        var depot = host.State.Base(id);
        Assert.True(depot != null && host.State.IsDepot(depot), "a friendly depot");
        away.Depots.Single(r => r.BaseId == id).SelectCommand.Execute(null);
        int Damaged(ConvoysViewModel m) => m.Depot.Damage.Contains("strike") ? 1 : 0;
        Assert.True(Damaged(home) == 0 && Damaged(away) == 0, "new depot starts undamaged");
        DepotStrikes.Hit(host.State, depot);
        host.Flow.Invalidate();
        pair.Sync();
        home.Refresh();
        away.Refresh();
        Assert.True(Damaged(home) == 1, "host displayed the strike");
        Assert.True(Damaged(away) == 1 && away.Depot.Damage == home.Depot.Damage,
            "the same strike and completion time on both depot panels");
        host.State.SeaLanes.DepotDamage.Clear();
        host.Flow.Invalidate();
        pair.Sync();
        home.Refresh();
        away.Refresh();
        Assert.True(Damaged(home) == 0 && Damaged(away) == 0, "both panels see repairs");
    }

    private static CampaignSim Yard()
    {
        var sim = ShipyardViewModelTests.NewSim();
        sim.State.Ranks[sim.State.PlayerSideId] = 9;
        sim.State.Points[sim.State.PlayerSideId] = 20000;
        return sim;
    }
    private static ProcurementViewModel PrepareWing(CampaignSim sim)
    {
        var model = new ProcurementViewModel(sim, new ShipyardViewModelTests.Pictures(sim.Catalog));
        model.Refresh();
        model.Refresh();
        var row = ShipyardViewModelTests.Rows(model).Single(r => r.Entry.unit == "usn_cv_forrestal_75");
        row.SelectCommand.Execute(null);
        model.Refresh();
        WingRow jets = model.WingRows.Single(r => r.Type == "usn_f-4j");
        Assert.True(jets.CanPlus, "available carrier wing");
        for (int i = 0; i < 3; i++) jets.PlusCommand.Execute(null);
        Assert.True(WingCount(model) == 3 && model.CanOrder, "three aircraft selected");
        return model;
    }
    private static int WingCount(ProcurementViewModel model) =>
        model.WingRows.Where(w => !w.Helicopter).Sum(w => w.Count);

    // The acknowledged unedited purchase should reset to zero on both seats.
    // New changes to the draft made while the order travels should survive.
    public static void AcknowledgedWingDraft()
    {
        var local = Yard();
        GuestProjection.UseDirectCommand(local);
        var control = PrepareWing(local);
        control.OrderCommand.Execute(null);
        control.Refresh();
        Assert.True(WingCount(control) == 0 && local.State.BuildOrders.Last().Wing.Values.Sum() == 3, "local order clears the wing");
        foreach (bool edit in new[] { false, true })
        {
            var pair = new SharedMapFixture(Yard(), Yard());
            var model = PrepareWing(pair.Guest);
            var state = pair.Host.State;
            int before = state.PointsOf(state.PlayerSideId);
            model.OrderCommand.Execute(null);
            if (edit) model.WingRows.Single(r => r.Type == "usn_f-4j").PlusCommand.Execute(null);
            int draft = WingCount(model);
            pair.Deliver();
            model.Refresh();
            var ordered = state.BuildOrders.Last();
            int bought = ordered.Wing.Values.Sum();
            int debit = before - state.PointsOf(state.PlayerSideId);
            Assert.True(bought == 3 && debit == ordered.Cost && debit > 0, "one purchase billed once");
            Assert.True(draft == (edit ? 4 : 3) && WingCount(model) == (edit ? 4 : 0),
                "only the unchanged, paid wing is cleared");
        }
    }
}
