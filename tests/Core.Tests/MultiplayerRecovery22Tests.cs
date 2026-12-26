using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRecovery22Tests
{
    public static void PublicationOrderSurvivesClockRollbackTiesAndARestart()
    {
        var sim = TestWorld.NewSim();
        var now = sim.State.Now;
        var entries = Enumerable.Range(1, 3).Select(i => new SaveEntry
        {
            Folder = "campaign", Slot = "old" + i,
            Header = new CampaignSave.Header { SavedAt = now.AddMinutes(i * 10), Autosave = true }
        }).ToList();
        var before = new SaveEntry { Folder = "campaign", Slot = "before",
            Header = new CampaignSave.Header { Autosave = true, SavedAt = now, Note = "battle",
                Publication = CampaignSlots.NextPublication(entries, now) } };
        entries.Add(before);
        var result = new CampaignSave.Header { Name = "After battle", SavedAt = now, CampaignTime = now,
            CampaignId = sim.State.Definition.Id, Autosave = true, PlayerSideId = sim.State.PlayerSideId,
            Publication = CampaignSlots.NextPublication(entries, now) };
        var loaded = CampaignSave.Read(CampaignSave.Write(sim.State, result), sim.State.Definition, out var header, out var error);
        Assert.True(loaded != null && SharedRecovery.SameHeader(result, header) &&
            SharedRecovery.SameHeader(header, CampaignSave.ReadHeader(CampaignSave.WriteHeader(result))), error);
        entries.Add(new SaveEntry { Folder = "campaign", Slot = "result", Header = header });
        var ordered = entries.OrderByDescending(e => CampaignSlots.OrderOf(e.Header)).ToList();
        var remove = CampaignSlots.Pruned(ordered, null, 3, "result");
        Assert.True(ordered.First().Slot == "result" && ordered[1] == before && header.SavedAt == now &&
            remove.Count == 2 && remove.All(e => e.Slot.StartsWith("old")), "rotation keeps newest even with identical timestamps");
        Assert.True(!CampaignSlots.Pruned(entries, null, 3, "result").Any(e => e.Slot == "result"),
            "never delete the file just written, even in a misordered listing");
        var legacy = CampaignSave.ReadHeader("{\"Name\":\"Existing\",\"Format\":6}");
        Assert.True(legacy.Publication == 0 && CampaignSlots.OrderOf(legacy) == legacy.SavedAt.Ticks,
            "old headers retain their original order");
    }

    public static void MissingMembershipPausesAndCannotExtendTheDeadline()
    {
        var gate = new LobbyRecovery();
        Assert.True(gate.Observe(LobbyRecovery.Membership.Unavailable, 0) == LobbyRecovery.Result.Suspend &&
            gate.Suspended && !gate.Due(1, true), "pause immediately and throttle retries");
        Assert.True(gate.Observe(LobbyRecovery.Membership.Unavailable, 300) == LobbyRecovery.Result.Wait &&
            gate.Observe(LobbyRecovery.Membership.Verified, 550) == LobbyRecovery.Result.Repair &&
            !gate.Suspended, "the original pair requires repair");
        Assert.True(gate.Observe(LobbyRecovery.Membership.Replaced, 600) == LobbyRecovery.Result.Disconnect,
            "a different seat is never a repair");
        gate.Reset();
        gate.Observe(LobbyRecovery.Membership.Unavailable, 1000);
        gate.Observe(LobbyRecovery.Membership.Unavailable, 1000 + LobbyRecovery.GraceMs - 1);
        Assert.True(gate.Observe(LobbyRecovery.Membership.Verified, 1000 + LobbyRecovery.GraceMs) ==
            LobbyRecovery.Result.Disconnect, "late success cannot extend the grace period");
    }

    public static void ResumeRequiresAFreshDisplayedMapAndRejectsOldCommands()
    {
        foreach (bool guestObservedLoss in new[] { true, false })
        {
            long now = 0;
            var (sim, group) = MultiplayerSyncTests.AtSea();
            var host = new CampaignLink(sim, () => now);
            var client = new MapClient(() => now);
            var publisher = new MapUpdates();
            bool Sync() => client.Apply(MultiplayerLagTests.Transfer(publisher.Publish(host.Capture("Map", true, 0)), true, out _));
            host.WaitForDisplay();
            host.Refresh(publisher, client.RequestRefresh().SyncId);
            Assert.True(Sync(), "first sync");
            client.Displayed(client.Frame);
            var previous = client.DisplayAcknowledgement();
            Assert.True(host.Handle(previous, "Map").Error == null && Sync(), "initial join");
            client.Displayed(client.Frame);
            var old = client.Request("rules", unitId: group.Id);
            var request = guestObservedLoss ? client.RequestRefresh(rejoin: true) : null;
            if (request != null) Assert.True(request.Allowed(true) && !request.Allowed(false), "guest-only rejoin");
            host.ResumePair(publisher, request?.SyncId ?? host.LastSync);
            Assert.True(host.Handle(previous, "Map").Error == null && host.Joining,
                "receipt replay does not resume a new map");
            if (!guestObservedLoss)
            {
                Assert.True(!Sync() && client.Frozen, "host requests a repair");
                host.Refresh(publisher, client.RequestRefresh().SyncId);
            }
            Assert.True(Sync() && client.DisplayAcknowledgement() == null && host.Joining, "decoding alone does not unlock");
            Assert.True(host.Handle(old, "Map").Stale, "the old order is rejected");
            client.Displayed(client.Frame);
            now += 1100;
            var ack = client.DisplayAcknowledgement();
            Assert.True(ack != null && host.Handle(ack, "Map").Error == null && !host.Joining && Sync(), "fresh confirmation");
            client.Displayed(client.Frame);
            var fresh = client.Request("rules", unitId: group.Id);
            Assert.True(fresh != null && host.Handle(fresh, "Map").Error == null, "valid order after repair");
        }
    }
}
