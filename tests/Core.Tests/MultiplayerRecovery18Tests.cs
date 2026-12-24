using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRecovery18Tests
{
    public static void PartialSettlementCannotBeSavedOrContinued()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var host = new CampaignLink(sim);
        var seat = new MapClient();
        seat.Receive(host.Capture("Map", true, 0), true);
        var pause = seat.Request("pause");
        var before = sim.State.Now;
        var encounter = new Engagement { PlayerSideId = "blue", EnemySideId = "red" };
        var guard = new BattleHandoff();
        int attempt = guard.Begin(encounter, BattleMode.Cooperative, true);
        int applied = 0;
        try
        {
            guard.Complete(attempt, encounter, () =>
            {
                applied++;
                sim.State.Points["blue"]++;
                throw new InvalidOperationException("interrupted");
            });
        }
        catch (InvalidOperationException) { sim.Recovery.Settled(false); }
        sim.Recovery.Saved();
        sim.Recovery.Settled(true);
        Assert.True(sim.Recovery.Failed && sim.Recovery.SaveRefusal(false) != null &&
            sim.Recovery.SaveRefusal(true) != null && !guard.Complete(attempt, encounter, () => applied++),
            "no save, retry or success notification clears a failed settlement");
        Assert.True(sim.Run(60) == 0 && sim.State.Now == before &&
            host.Handle(pause, "Map", pause: () => applied++).Error != null && applied == 1, "no time or command after failure");
    }

    public static void RecoveryRestoresArmingFlightAndRequiresANewSession()
    {
        var (sim, group, carrier) = CarrierAirTests.World();
        GuestProjection.UseDirectCommand(sim);
        var state = sim.State;
        var arming = sim.Deck.Prepare(carrier, "usn_f-14a", "AirToAir", 4, "Flight", false, out string refusal);
        Assert.True(arming != null, refusal);
        var encounter = state.PendingEngagement = new Engagement
        {
            Id = state.NextId(), Point = group.Position, At = state.Now, PlayerSideId = "blue", EnemySideId = "red"
        };
        encounter.Contacts.Add(group);
        var old = new CampaignLink(sim);
        var header = new CampaignSave.Header
        {
            CampaignId = state.Definition.Id, PlayerSideId = state.PlayerSideId, CampaignTime = state.Now,
            Name = "Before battle", Autosave = true, Note = "battle"
        };
        var slot = new SaveEntry { Header = header, Slot = "checkpoint" };
        string saved = CampaignSave.Write(state, header);
        sim.Recovery.Remember(slot, saved, encounter);
        Assert.True(sim.Recovery.Prepared(encounter) && !sim.Recovery.Prepared(new Engagement { Id = encounter.Id }),
            "checkpoint belongs to the original encounter");
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        sim.Battles.Plan(encounter, deployment);
        Assert.True(!state.PendingFlights.Contains(arming), "tactical plan stood down the flight");
        sim.Recovery.Settled(false);
        Assert.True(sim.Recovery.Checkpoint == slot && sim.Recovery.Matches(saved) &&
            !sim.Recovery.Matches(saved + " "), "only the verified generation");
        var restored = CampaignSave.Read(saved, state.Definition, out _, out string error);
        Assert.True(restored != null && restored.PendingEngagement?.Id == encounter.Id, error);
        var flight = restored.PendingFlights.Single(p => p.Id == arming.Id);
        Assert.True(flight.CarrierHullId == carrier.Id && flight.ReadyAt == arming.ReadyAt &&
            flight.Airframes.Count == 4 && flight.LoadoutName == arming.LoadoutName, "deck queue restored");
        var loaded = new CampaignSim(restored, TestWorld.Nav, sim.Catalog);
        SharedRecovery.RestoreHost(loaded);
        var fresh = new CampaignLink(loaded);
        Assert.True(loaded.State.Command.HumanOnly && !loaded.Recovery.Failed && loaded.Recovery.SaveRefusal(false) == null &&
            fresh.Session != old.Session && fresh.Handle(new MapRequest { Session = old.Session, Number = 1 }, "Hold").Error != null,
            "shared control with fresh identity");
    }

    public static void PostBattleSaveMustBeVerifiedAndSoloIsUnaffected()
    {
        var sim = TestWorld.NewSim();
        var other = TestWorld.NewSim();
        sim.Recovery.Settled(true);
        Assert.True(sim.Recovery.SaveRefusal(false) != null && sim.Recovery.SaveRefusal(true) == null &&
            other.Recovery.SaveRefusal(false) == null && !other.State.Command.HumanOnly, "isolated verified save gate");
        sim.Recovery.Saved();
        Assert.True(sim.Recovery.SaveRefusal(false) == null, "save confirmed");
        other.State.Mode = CampaignMode.Career;
        bool refused = false;
        try { SharedRecovery.RestoreHost(other); }
        catch (InvalidOperationException) { refused = true; }
        Assert.True(refused && !other.State.Command.HumanOnly, "never convert career saves");
    }

    public static void BattleReceiptRetriesHaveBoundedBackoffAndIndependentIdentities()
    {
        var report = new BattleParty.Receipt();
        Assert.True(report.Due("one", 0) && !report.Due("one", 499) && report.Due("one", 500), "lost first write");
        report.Observed(500);
        Assert.True(!report.Due("one", 2999) && report.Due("one", 3000), "allow host time to acknowledge");
        Assert.True(report.Due("one", 5000) && report.Due("one", 9000) && report.Exhausted &&
            !report.Due("one", 100000), "bounded even without remote confirmation");
        Assert.True(report.Due("two", 100000) && !report.Exhausted, "new encounter");
        report.Reset();
        Assert.True(report.Due("two", 100000), "manual recovery");
    }
}
