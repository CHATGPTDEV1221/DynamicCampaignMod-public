using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;

internal static class MultiplayerFrontTests
{
    private static CampaignSim World()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(sim);
        return sim;
    }

    public static void HostAttackAndUnderAttackPlatesFollowRetargeting()
    {
        var sim = World();
        var state = sim.State;
        foreach (var d in state.Fronts.Divisions) d.Attacking = null;
        var ours = FrontCounters.Visible(state, sim.Fronts, state.PlayerSideId, null).Where(u => u.Ours).ToArray();
        var first = ours.First();
        var second = ours.First(u => u.CellId != first.CellId);
        var enemy = state.Fronts.Divisions.First(d => d.SideId != state.PlayerSideId);
        bool Hit(CounterUnit unit) => sim.Corps.PlateStates(new[] { unit }).UnderAttack != 0;
        var hour = state.Fronts.SteppedThrough;
        int revision = sim.Corps.RefreshAttacks();
        Assert.True(!Hit(first) && !Hit(second), "no attack");
        enemy.Attacking = first.CellId;
        Assert.True(Hit(first) && !Hit(second) && sim.Corps.RefreshAttacks() != revision, "new attack");
        revision = sim.Corps.RefreshAttacks();
        Assert.True(sim.Corps.RefreshAttacks() == revision, "stable refresh");
        enemy.Attacking = second.CellId;
        Assert.True(!Hit(first) && Hit(second) && sim.Corps.RefreshAttacks() != revision, "retarget");
        enemy.Attacking = null;
        Assert.True(!Hit(second) && state.Fronts.SteppedThrough == hour, "ended without an hour tick");
    }

    public static void AnOldLobbyKeyCannotAuthorizeAnIdenticalReplacement()
    {
        var sim = World();
        var prompt = new MapPrompts { Encounter = 44, Contact = "contact", Deployment = "first" };
        sim.ReadPrompts = () => prompt;
        var link = new CampaignLink(sim);
        string Ready() => prompt.ReadyKey(link.Capture("Hold", true, 0), 3);
        string first = Ready();
        Assert.True(first != null && Ready() == first, "ordinary ticks keep readiness");
        prompt.Deployment = "second";
        Assert.True(Ready() != first, "changed deployment");
        prompt.Deployment = "first";
        Assert.True(Ready() != first, "delayed first acknowledgement rejected");
        var replacement = new CampaignLink(sim);
        Assert.True(prompt.ReadyKey(replacement.Capture("Hold", true, 0), 3) != first, "old session rejected");
    }

    public static void GuestSeesIncomingAttacksWithoutReceivingEnemyOrders()
    {
        foreach (bool fog in new[] { true, false })
        {
            var host = World();
            var guest = World();
            host.State.Definition.fogOfWar = guest.State.Definition.fogOfWar = fog;
            var state = host.State;
            foreach (var d in state.Fronts.Divisions) d.Attacking = null;
            var friendly = state.Fronts.Divisions.First(d => d.SideId == state.PlayerSideId);
            var enemy = state.Fronts.Divisions.First(d => d.SideId != state.PlayerSideId);
            var client = new MapClient(() => 0);
            var link = new CampaignLink(host);
            var updates = new MapUpdates();
            var projection = new GuestProjection();
            void Check(int time, bool hit, bool full)
            {
                var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0), time), true, out _);
                Assert.True((packet.Previous == 0) == full && client.Apply(packet), "valid full or incremental picture");
                projection.Apply(guest, client.Frame);
                client.Displayed(client.Frame);
                var markers = MapLayers.Land.Read(client.Frame).Markers;
                Assert.True(markers.Where(m => m.Side != state.PlayerSideId).All(m => !m.UnderAttack && m.Attack == null &&
                    (!fog || m.Id == null && m.Name == null && m.Nation == null && m.Strength == 0)), "enemy orders remain private");
                var unit = guest.GuestCounters.Single(u => u.Division.Id == friendly.Id);
                Assert.True(unit.UnderAttack == hit && FrontCorps.Shown(guest.Corps.PlateStates(new[] { unit })).UnderAttack == hit,
                    "friendly plate agrees with the host");
            }
            Check(0, false, true);
            enemy.Attacking = friendly.CellId;
            Check(100, true, false);
            link.Refresh(updates, client.RequestRefresh().SyncId);
            Check(200, true, true);
            enemy.Attacking = null;
            Check(300, false, false);
        }
    }

    public static void MissingHourFreezesOrdersUntilTheRepairedPictureIsDisplayed()
    {
        var host = World();
        var guest = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient(() => 0);
        var projection = new GuestProjection();
        MapMessage Picture(long time, bool paused) => MultiplayerLagTests.Transfer(
            updates.Publish(link.Capture("Map", paused, paused ? 0 : 60), time), true, out _);
        int stepped = 0;
        host.Fronts.Stepped += () => stepped++;
        host.Fronts.Update();
        DateTime start = host.State.Now;
        host.Run(0);
        Assert.True(stepped == 0 && host.State.Now == start && client.Apply(Picture(0, true)), "paused");
        projection.Apply(guest, client.Frame);
        client.Displayed(client.Frame);
        for (int i = 0; i < 90 && stepped == 0; i++)
        {
            TestWorld.Pass(host);
            host.State.PendingMerge = null;
            host.Held = false;
            host.Run(60);
        }
        Assert.True(stepped == 1 && host.State.Fronts.SteppedThrough == LandFronts.Hour(start).AddHours(1),
            "one actual land step");
        var lost = Picture(100, false);
        var boundary = host.State.Now;
        host.Run(0);
        Assert.True(host.State.Now == boundary && stepped == 1, "paused after the boundary");
        Assert.True(!client.Apply(Picture(200, true)) && client.Request("decision") == null, "missing hour blocks orders");
        var refresh = client.RequestRefresh();
        Assert.True(!client.Apply(lost), "delayed delta cannot satisfy refresh");
        link.Refresh(updates, refresh.SyncId);
        Assert.True(client.Apply(Picture(300, true)) && client.Request("decision") == null, "await presentation");
        projection.Apply(guest, client.Frame);
        client.Displayed(client.Frame);
        Assert.True(client.Request("decision") != null && guest.State.Now == host.State.Now &&
            guest.State.Fronts.SteppedThrough == host.State.Fronts.SteppedThrough, "hour and input recovered");
    }
}
