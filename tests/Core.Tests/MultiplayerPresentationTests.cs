using DynamicCampaignMod.Core.Multiplayer;

internal static class MultiplayerPresentationTests
{
    public static void ClosingOddsRequiresAnotherVisibleDeploymentBeforePlay()
    {
        var sim = TestWorld.NewSim();
        var prompt = new MapPrompts { Encounter = 14, Contact = "contact", Deployment = "positions" };
        sim.ReadPrompts = () => prompt;
        var host = new CampaignLink(sim, () => 0);
        var guest = new MapClient(() => 0);
        var updates = new MapUpdates();
        host.Refresh(updates, guest.RequestRefresh().SyncId);
        string Present()
        {
            Assert.True(guest.Apply(updates.Publish(host.Capture("Hold", true, 0), 0)) &&
                guest.Displayed(guest.Frame), "guest displays the current prompt");
            return prompt.ReadyKey(guest.Frame, guest.PresentedSync);
        }
        void Confirm(string key) =>
            Assert.True(host.Handle(guest.DisplayAcknowledgement(key), "Hold").Error == null, "display receipt");

        string before = Present();
        Confirm(before);
        Assert.True(host.DeploymentPresented(before), "the initial deployment is ready");
        prompt.Odds = "working";
        Assert.True(Present() == null && guest.Frame.DeploymentRevision == 0 && !host.DeploymentPresented(before),
            "the host invalidates launch even while a withdrawal is in transit");
        Confirm(null);
        prompt.Odds = "finished";
        Assert.True(Present() == null, "a finished estimate still covers deployment");
        prompt.Odds = null;
        string after = Present();
        Assert.True(after != null && after != before && !host.DeploymentPresented(after),
            "the old receipt cannot launch the identical deployment after Back");
        Confirm(after);
        Assert.True(host.DeploymentPresented(after), "fresh presentation after Back");
    }

    public static void GuestPanelProgressSurvivesFasterMapsButRequiresFreshPromptsAfterARepairOrPhaseChange()
    {
        long now = 0;
        var host = new CampaignLink(TestWorld.NewSim(), () => now);
        var guest = new MapClient(() => now);
        var updates = new MapUpdates();
        void Receive(string phase)
        {
            now += 100;
            Assert.True(guest.Apply(updates.Publish(host.Capture(phase, true, 0), now)), "map received");
        }
        bool Show(bool? panelTick) => guest.Displayed(guest.Frame, guest.PanelsReady(guest.Frame, panelTick));

        host.Refresh(updates, guest.RequestRefresh().SyncId);
        Receive("Map");
        Assert.True(!Show(null) && Show(true), "a first panel tick is required");
        var earlier = guest.Frame;
        Receive("Map");
        Assert.True(Show(null) && guest.Request("pause") != null, "ordinary map updates can outpace panels");
        Assert.True(!Show(false) && !guest.InputReady, "the shared prompt failed inside the panel tick");
        Receive("Map");
        Assert.True(!guest.PanelsReady(earlier, true) && !Show(null) && guest.DisplayAcknowledgement() == null,
            "neither a stale tick nor another map packet repairs a failed prompt");
        Assert.True(Show(true) && guest.InputReady, "a successful panel retry restores input");

        host.WaitForDisplay();
        host.Refresh(updates, guest.RequestRefresh().SyncId);
        Receive("Map");
        Assert.True(!Show(null) && guest.RepairPending && guest.DisplayAcknowledgement() == null,
            "the last sync cannot release the join hold");
        Receive("Map");
        Assert.True(Show(true) && host.Handle(guest.DisplayAcknowledgement(), "Map").Error == null && !host.Joining,
            "a fresh tick on a later map completes the repair");
        Receive("Hold");
        Assert.True(!guest.InputReady && guest.Request("decision") == null, "new hold awaiting first presentation");
        Assert.True(!Show(null) && Show(true), "a new phase requires its own panel tick");
        Receive("Hold");
        Assert.True(guest.InputReady && Show(null), "subsequent hold updates can use that successful tick");
        Receive("Map");
        Assert.True(!guest.InputReady && guest.Request("decision") == null &&
            guest.DisplayAcknowledgement() == null, "an old hold cannot authorize the next phase");
        Assert.True(Show(true) && guest.Request("decision") != null, "a displayed map accepts input again");
    }

    public static void AnUndeliveredRefreshHasBoundedRetriesAndRejectsTheLateFirstAnswer()
    {
        foreach (bool recover in new[] { true, false })
        {
            long now = 0;
            var host = new CampaignLink(TestWorld.NewSim(), () => now);
            var guest = new MapClient(() => now);
            var updates = new MapUpdates();
            host.Refresh(updates, guest.RequestRefresh().SyncId);
            var late = updates.Publish(host.Capture("Map", true, 0), now);
            now = 3999;
            Assert.True(!guest.RetryDue && guest.RequestRefresh() == null && !guest.InputReady, "coalesce the first wait");
            now = 4000;
            Assert.True(!guest.Apply(updates.Publish(host.Capture("Map", true, 0), now)) && guest.RetryDue,
                "an ordinary map cannot answer a missing refresh");
            var repeat = guest.RequestRefresh();
            Assert.True(repeat.SyncId != late.SyncId && !guest.Apply(late) && guest.Waiting, "no old proof");
            host.Refresh(updates, repeat.SyncId);
            if (recover)
            {
                now += 100;
                Assert.True(guest.Apply(updates.Publish(host.Capture("Map", true, 0), now)) &&
                    !guest.InputReady && guest.VerifiedSync == repeat.SyncId, "verified but not shown");
                Assert.True(guest.Displayed(guest.Frame) && guest.InputReady && !guest.RecoveryTimedOut, "fresh presentation");
            }
            else
            {
                now = 8000;
                Assert.True(guest.RetryDue && guest.RequestRefresh() != null, "last retry");
                now = 11999;
                Assert.True(!guest.RetryDue && !guest.RecoveryTimedOut, "bounded total time");
                now++;
                Assert.True(!guest.RetryDue && guest.RecoveryTimedOut, "the original connection deadline still applies");
            }
        }
    }

    public static void AStalledPanelRequestsOneRepairAndWaitsForRealPresentation()
    {
        foreach (string phase in new[] { "Map", "Hold", "Ready" })
        {
            long now = 0;
            var host = new CampaignLink(TestWorld.NewSim(), () => now);
            var seat = new MapClient(() => now);
            var updates = new MapUpdates();
            host.Refresh(updates, seat.RequestRefresh().SyncId);
            int repairs = 0, completions = 0;
            var pending = new MapRequest { Session = host.Session, Number = 40, Exclusive = "decision",
                Completed = _ => ++completions };
            Assert.True(seat.Pending.Track(pending, now), "track the pending action");
            seat.Pending.Receive(new MapReply { Session = host.Session, Number = 40, Revision = 2 });
            for (int i = 0; i < 20; ++i)
            {
                now += 1000;
                Assert.True(seat.Apply(updates.Publish(host.Capture(phase, true, 0), now)), "traffic remains healthy");
                bool tick = i >= 6;
                Assert.True(!seat.Displayed(seat.Frame, false, attempted: tick) && seat.PresentedRevision == 0 &&
                    completions == 0, "no display or completion before presentation");
                Assert.True(!seat.InputReady && !seat.CanResume && seat.DisplayAcknowledgement() == null, "no unseen action");
                if (seat.TryDisplayRepair())
                {
                    Assert.True(tick && i >= 10, "skipped UI ticks cannot cause a repair");
                    var refresh = seat.RequestRefresh();
                    Assert.True(refresh.Rejoin == (phase == "Map"), "hold the active strategic clock only");
                    host.Refresh(updates, refresh.SyncId);
                    repairs++;
                }
            }
            Assert.True(repairs == 1 && seat.DisplayStuck && seat.DisplayStatus.Contains("Retry") &&
                completions == 0 && seat.Pending.Blocked("decision"), "recovery remains accessible and no replay");
            Assert.True(seat.Displayed(seat.Frame) && !seat.DisplayStuck && seat.InputReady, "actual render restores controls");
            seat.Pending.Tick(seat.Frame, now, seat.PresentedSync, _ => { });
            Assert.True(completions == 1, "completion follows presentation");
            seat.Pending.Tick(seat.Frame, now + 1, seat.PresentedSync, _ => { });
            Assert.True(completions == 1, "the valid receipt completes only once");
        }
    }

    public static void FailedGuestDisplayCannotReleaseJoinOrKeepTheCampaignRunning()
    {
        long now = 0;
        var sim = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        var host = new CampaignLink(sim, () => now);
        var guest = new MapClient(() => now);
        display.GuestView = true;
        display.RemoteSeat = guest;
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        MapMessage Publish() => updates.Publish(host.Capture("Map", host.Joining, 100), now);
        void Project()
        {
            Assert.True(guest.Apply(Publish()), "network delivery");
            projection.Apply(display, guest.Frame);
            Assert.True(projection.AppliedRevision == guest.Frame.Revision, "projection completed");
        }
        void Show()
        {
            Assert.True(guest.Displayed(guest.Frame, true), "driver completed");
            Assert.True(host.Handle(guest.DisplayAcknowledgement(), "Map").Error == null && !host.Joining,
                "presentation releases the host");
        }

        host.WaitForDisplay();
        host.Refresh(updates, guest.RequestRefresh().SyncId);
        Project();
        Assert.True(!guest.Displayed(guest.Frame, false) && guest.PresentedSync == 0 &&
            !guest.InputReady && guest.DisplayAcknowledgement() == null && host.Joining, "failed initial display");
        Show();
        Project();
        Assert.True(guest.Displayed(guest.Frame, true) && guest.InputReady, "input restored");
        var previous = guest.Frame;
        for (int i = 1; i <= 5; i++)
        {
            now += 1000;
            Project();
            Assert.True(!guest.Displayed(guest.Frame, false) && !guest.Displayed(previous, true) &&
                !guest.Frozen && !guest.InputReady && guest.Request("pause") == null &&
                guest.PresentedRevision == previous.Revision && guest.DisplayAcknowledgement() == null,
                "failed display with active traffic");
            Assert.True(host.DisplayStalled == (i == 5), "only successful presentations renew the deadline");
        }
        host.ResumePair(updates, host.LastSync);
        Assert.True(!guest.Apply(Publish()) && guest.Frozen, "host requests a fresh map");
        host.Refresh(updates, guest.RequestRefresh().SyncId);
        Project();
        Assert.True(!guest.Displayed(guest.Frame, false) && guest.RepairPending && host.Joining,
            "refresh alone cannot end the hold");
        Project();
        Show();
        Project();
        Assert.True(guest.Displayed(guest.Frame, true) && guest.Request("pause") != null,
            "orders resume after a successful display");
    }

    public static void DisplayFailureWithdrawsOnlyTheLastShownDeploymentAndAllowsReturn()
    {
        var sim = TestWorld.NewSim();
        var prompt = new MapPrompts { Encounter = 1, Contact = "visible", Deployment = "positions" };
        sim.ReadPrompts = () => prompt;
        var host = new CampaignLink(sim, () => 0);
        var guest = new MapClient(() => 0);
        var updates = new MapUpdates();
        void Receive(string phase) =>
            Assert.True(guest.Apply(updates.Publish(host.Capture(phase, true, 0), 0)), "received " + phase);
        host.Refresh(updates, guest.RequestRefresh().SyncId);
        Receive("Hold");
        guest.Displayed(guest.Frame);
        var key = prompt.ReadyKey(guest.Frame, guest.PresentedSync);
        var ready = guest.DisplayAcknowledgement(key);
        Assert.True(host.Handle(ready, "Hold").Error == null && host.DeploymentPresented(key), "ready");
        Receive("Hold");
        Assert.True(!guest.Displayed(guest.Frame, false) && guest.DisplayAcknowledgement(key) == null,
            "no acknowledgement for the failed picture");
        var withdrawal = guest.WithdrawDeployment();
        Assert.True(withdrawal?.Observed == ready.Observed && host.Handle(withdrawal, "Hold").Error == null &&
            !host.DeploymentPresented(key) && guest.WithdrawDeployment() == null, "withdraw once without advancing");
        Assert.True(guest.Displayed(guest.Frame, true) && host.Handle(guest.DisplayAcknowledgement(key), "Hold").Error == null &&
            host.DeploymentPresented(key), "successful retry of the new picture");
        Receive("Battle");
        Assert.True(guest.DisplayAcknowledgement() == null && guest.WithdrawDeployment() == null, "tactical loading");
        Receive("Ready");
        Assert.True(!guest.Displayed(guest.Frame, false) && guest.Request("ready") == null, "return waits for the map");
        Assert.True(guest.Displayed(guest.Frame, true) && guest.Request("ready") != null, "successful return");
    }
}
