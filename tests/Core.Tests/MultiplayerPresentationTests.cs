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
        Assert.True(!Show(null) && Show(true), "a new phase requires its own panel tick");
        Receive("Hold");
        Assert.True(Show(null), "subsequent hold updates can use that successful tick");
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
