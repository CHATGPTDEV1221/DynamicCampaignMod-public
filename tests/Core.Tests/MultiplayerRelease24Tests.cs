using System;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRelease24Tests
{
    public static void DeploymentNeedsFreshDisplayProgressEvenWithUnchangedLobbyData()
    {
        long now = 0;
        var sim = TestWorld.NewSim();
        var prompt = new MapPrompts { Encounter = 41, Deployment = "first", Contact = "visible" };
        sim.ReadPrompts = () => prompt;
        var host = new CampaignLink(sim, () => now);
        var guest = new MapClient(() => now);
        var publisher = new MapUpdates();
        void Publish(bool present = true)
        {
            var packet = publisher.Publish(host.Capture("Hold", true, 0), now);
            Assert.True(guest.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(packet))), "hold received");
            if (present) guest.Displayed(guest.Frame);
        }
        string Key() => prompt.ReadyKey(publisher.Latest, host.LastSync);
        void Show()
        {
            var ack = guest.DisplayAcknowledgement(Key());
            Assert.True(ack != null && host.Handle(GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(ack)), "Hold").Error == null,
                "current visible deployment acknowledged");
        }

        host.Refresh(publisher, guest.RequestRefresh().SyncId);
        Publish();
        string lobby = Key();
        Assert.True(lobby != null && !host.DeploymentPresented(lobby), "lobby metadata alone cannot authorize launch");
        Show();
        now = 1100;
        Publish();
        Assert.True(host.DeploymentPresented(lobby), "ordinary publication retains readiness");
        var delayed = guest.DisplayAcknowledgement(lobby);
        now += MapClient.StaleMilliseconds;
        Publish(false);
        Assert.True(lobby == Key() && !host.DeploymentPresented(lobby), "a hung guest cannot leave launch enabled");
        Assert.True(host.Handle(delayed, "Hold").Stale && !host.DeploymentPresented(lobby), "late acknowledgement");
        Assert.True(guest.DisplayAcknowledgement(lobby) == null, "decoding is insufficient");
        guest.Displayed(guest.Frame);
        Show();
        Assert.True(host.DeploymentPresented(lobby), "fresh presentation enables launch again");

        now += 200;
        Publish();
        var hidden = guest.DisplayAcknowledgement();
        Assert.True(hidden != null && host.Handle(hidden, "Hold").Error == null && !host.DeploymentPresented(lobby),
            "hiding deployment revokes permission before the next heartbeat");
        prompt.Deployment = "second";
        Publish();
        Assert.True(Key() != lobby && !host.DeploymentPresented(Key()), "changed deployment needs its own receipt");
        Show();
        string current = Key();
        Assert.True(host.DeploymentPresented(current), "changed position confirmed");
        host.Refresh(publisher, guest.RequestRefresh().SyncId);
        Assert.True(!host.DeploymentPresented(current), "refresh invalidates the prior display");
        Publish();
        Assert.True(!host.DeploymentPresented(Key()), "fresh sync waits for presentation confirmation");
        Show();
        Assert.True(host.DeploymentPresented(Key()), "confirmed after repair");
        var tactical = publisher.Publish(host.Capture("Battle", true, 0), now);
        Assert.True(guest.Apply(tactical), "tactical phase");
        guest.Displayed(guest.Frame);
        now += 120000;
        Assert.True(guest.DisplayAcknowledgement(current) == null && !host.DeploymentPresented(current) &&
            !guest.CheckLag() && !host.DisplayStalled, "no active battle timeout");
    }

    public static void SharedLoadingChecksBothTheChosenAndEmbeddedWriterVersion()
    {
        var current = new CampaignSave.Header { ModVersion = "1.0.5" };
        var next = new CampaignSave.Header { ModVersion = "1.0.7" };
        var state = TestWorld.NewSim().State;
        string text = CampaignSave.Write(state, next);
        Assert.True(SharedRecovery.NewerSave(current, text, "1.0.5"), "metadata cannot hide newer embedded state");
        Assert.True(SharedRecovery.NewerSave(next, CampaignSave.Write(state, current), "1.0.5"), "newer index");
        Assert.True(!SharedRecovery.NewerSave(current, text, "1.0.7"), "compatible game");
        foreach (var version in new[] { "1.0.5.0", "1.0.4", "1.0", null })
        {
            var source = new CampaignSave.Header { ModVersion = version };
            Assert.True(!SharedRecovery.NewerWriter(source, "1.0.5"), "supported or legacy writer");
        }
        Assert.True(SharedRecovery.NewerWriter(new CampaignSave.Header { ModVersion = "1.0.5.1" }, "1.0.5"),
            "newer fourth component");
    }
}
