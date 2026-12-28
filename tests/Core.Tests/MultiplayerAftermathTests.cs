using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerAftermathTests
{
    public static void HostClosingTheVictoryPageRestoresSharedCommandAndKeepsTheOutcome()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        group.LeavingPortUntil = default;
        var pair = new Pair(host);
        MapRequest RulesOrder(Rules value) => pair.Send(() => pair.Guest.Forward("rules", group.Id, count: (int)value));
        MapRequest Rename(string name) => pair.Decide(new Decision { Kind = "rename", Id = group.Id, Text = name });
        Rules oldRules = group.Rules;
        string oldName = group.Name;
        var next = oldRules == Rules.EngageAll ? Rules.AvoidContact : Rules.EngageAll;
        var order = RulesOrder(next);
        var name = Rename("Aftermath");
        host.State.Victor = host.State.PlayerSideId;
        host.State.VictoryAt = host.State.Now;
        Assert.True(pair.Deliver(order).Error != null && pair.Deliver(name).Error != null &&
            group.Rules == oldRules && group.Name == oldName, "the initial outcome stops even in-flight commands");

        host.State.VictoryShown = true;
        pair.Sync();
        var stale = RulesOrder(next);
        Assert.True(pair.Link.Handle(stale, "Hold").Error != null && group.Rules == oldRules,
            "a drawn victory page still holds orders until the host closes it");
        pair.Sync();
        pair.Accept(RulesOrder(next));
        pair.Accept(Rename("Aftermath"));
        var displayed = (TaskForce)pair.Guest.State.Mover(group.Id);
        Assert.True(displayed.Rules == next && displayed.Name == "Aftermath" && pair.Guest.State.Decided,
            "both direct orders and decisions are available after Continue");

        pair.Seat.ReadOutcome(pair.Guest.State);
        var rebuilt = TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
        DynamicCampaignMod.Core.Multiplayer.GuestProjection.UseDirectCommand(rebuilt);
        rebuilt.GuestView = true;
        rebuilt.RemoteSeat = pair.Seat;
        new GuestProjection().Apply(rebuilt, pair.Seat.Frame);
        Assert.True(pair.Seat.AlreadyReadOutcome(rebuilt.State), "returning from battle does not repeat the outcome page");
        var previous = Rename("Expired");
        pair = new Pair(host);
        Assert.True(pair.Deliver(previous).Error != null && !pair.Seat.AlreadyReadOutcome(pair.Guest.State),
            "a new connection has its own prompt history and authority");
        pair.Accept(RulesOrder(oldRules));
        pair.Accept(Rename("Regrouped"));
        Assert.True(group.Rules == oldRules && group.Name == "Regrouped" && host.State.Decided &&
            host.State.Victor == pair.Guest.State.Victor, "rejoined orders do not reopen the campaign outcome");
    }
}
