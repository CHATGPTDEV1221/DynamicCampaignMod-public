using DynamicCampaignMod.Core.Multiplayer;
using Area = DynamicCampaignMod.Core.Multiplayer.PanelPress.Area;

internal static class MultiplayerPanelInputTests
{
    public static void APanelCannotPassItsGestureThroughToTheMap()
    {
        var panel = new PanelPress();
        var box = new Area(30, 40, 120, 80);
        int drag = panel.Generation;
        panel.Show(true, 1);
        Assert.True(panel.Generation != drag && panel.OwnsKeys(1) && panel.Covers(1, box, 40, 50) &&
            !panel.Covers(1, box, 151, 70), "opening the panel retires an old drag and owns only the covered pointer");
        panel.Begin(panel, 1);
        panel.Draw(1, 5, box);
        panel.End();
        panel.Pointer(2, 28, 48, true, true, false);
        panel.Pointer(3, 31, 48, false, false, true);
        Assert.True(!panel.Activate(3, 1, 5, box, 31, 48) && panel.Covers(3, box, 31, 48),
            "outside press and covered release cannot commit either action");
        panel.Show(false, 4);
        panel.Reset();
        Assert.True(panel.Covers(4, box, 48, 52) && panel.OwnsKeys(4), "hide consumes the entire dismissal frame");
        Assert.True(!panel.Covers(5, box, 48, 52) && !panel.OwnsKeys(5), "fresh input returns to the map");
    }

    public static void AChangedHostNameOrDraftCancelsAReviewPress()
    {
        foreach (var change in new[] { "none", "host", "draft", "replacement" })
        {
            var panel = new PanelPress();
            var names = new GuestRenames();
            var draft = new GuestRenames.Draft { Id = 17, Text = "Convoy", Review = true };
            var box = new Area(10, 10, 100, 24);
            int first = names.ReviewVersion(draft, "Escort");
            panel.Begin(names, 1);
            panel.Draw(11, first, box);
            panel.End();
            panel.Pointer(5, 40, 15, true, true, false);
            panel.Pointer(6, 40, 15, false, false, true);
            if (change == "draft") draft.Text = "Transport";
            if (change == "replacement") draft = new GuestRenames.Draft { Id = 17, Text = "Convoy", Review = true };
            int now = names.ReviewVersion(draft, change == "host" ? "Patrol" : "Escort");
            Assert.True(panel.Activate(6, 11, now, box, 40, 15) == (change == "none"), change);
        }
    }

    public static void ClosedPanelCallbacksCannotLoseOtherReceiptsOrRetainLocks()
    {
        foreach (string fault in new[] { "completed", "stale", "notice", "disconnect" })
        {
            var seat = new MapClient();
            var pending = seat.Pending;
            int first = 0, next = 0;
            string outcome = null;
            void Broken() { first++; throw new System.InvalidOperationException(); }
            Assert.True(pending.Track(new MapRequest { Session = "room", Number = 1, Exclusive = "a",
                Completed = _ => Broken(), Stale = Broken }, 0) &&
                pending.Track(new MapRequest { Session = "room", Number = 2, Exclusive = "b", Completed = result => { next++; outcome = result; } }, 0),
                "both operations started");
            if (fault == "disconnect") seat.Disconnect();
            else
            {
                pending.Receive(new MapReply { Session = "room", Number = 1, Revision = 1, Stale = fault == "stale" });
                pending.Receive(new MapReply { Session = "room", Number = 2, Revision = 1 });
                pending.Tick(new MapFrame { Session = "room", Revision = 1 }, 0, 0,
                    _ => { if (fault == "notice") throw new System.InvalidOperationException(); });
            }
            seat.Disconnect();
            Assert.True(fault == "disconnect" ? outcome == PendingCommands.Unconfirmed : outcome == null,
                "disconnect without presentation is neither a success nor a rejection");
            Assert.True(first == 1 && next == 1 && pending.Feedback.Outstanding == 0 && pending.Feedback.Issues > 0 &&
                !pending.Blocked("a") && !pending.Blocked("b"), "each result settles even with a broken " + fault);
        }
    }

    public static void AnAppliedOrderWithAnUnsavedResultDoesNotRaiseARejection()
    {
        var client = new MapClient(() => 0);
        var feedback = client.Pending.Feedback;
        var request = new MapRequest { Label = "Defence", Number = 1 };
        feedback.Sent(request);
        feedback.Complete(request, new MapReply { SavePending = true });
        string notice = client.TakeWarning(false, false);
        Assert.True(notice != null && notice.Contains("Ctrl+F6") && !notice.Contains("rejected") &&
            client.TakeWarning(false, false) == null, "one neutral prompt for a result that was already applied");
        feedback.Refused("Deployment changed.");
        Assert.True(client.TakeWarning(false, false) != null, "a new problem must still alert");
    }

    public static void LocalBacklogNeverClaimsTheHostHasPaused()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim, () => 0);
        var seat = new MapClient(() => 0);
        Assert.True(seat.Receive(link.Capture("Map", false, 100), true), "running at speed");
        seat.Backlogged = true;
        var delay = SharedClock.Guest(seat, null);
        Assert.True(!seat.InputReady && SharedClock.Heading(delay, true) == "LINK" &&
            SharedClock.Text(delay, true).Contains("may still be running"), "orders blocked locally only");
        seat.Backlogged = false;
        Assert.True(SharedClock.Heading(SharedClock.Guest(seat, null), true) == "CO-OP", "synchronized");
        Assert.True(seat.Receive(link.Capture("Map", true, 0), true) &&
            SharedClock.Heading(SharedClock.Guest(seat, null), true) == "PAUSED", "the host actually stopped the clock");
    }

    public static void ADelayedTacticalReturnCannotAskForAHiddenButton()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim, () => 0);
        var seat = new MapClient(() => 0);
        var prompt = new MapPrompts { Pause = CampaignPause.Return };
        Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "returning");
        Assert.True(SharedClock.Guest(seat, prompt) == CampaignPause.Returning &&
            !SharedClock.Text(SharedClock.Guest(seat, prompt), true).Contains("Ready"), "finish parking first");
        Assert.True(seat.Receive(link.Capture("Ready", true, 0), true) &&
            SharedClock.Guest(seat, prompt) == CampaignPause.Return, "ready phase can give the instruction");
    }

    public static void OnlyAnUninterruptedPressOnTheSameVisibleControlCanActivateIt()
    {
        foreach (var test in new[] { "click", "drag out and back", "start outside", "scroll", "replacement",
            "hide", "different session", "phase", "no press", "clipped", "reflow" })
        {
            var panel = new PanelPress();
            var context = new object();
            var box = new Area(10, 20, 120, 30);
            void Draw(object owner, int phase, int row, Area region)
            {
                panel.Begin(owner, phase);
                panel.Draw(10, row, region);
                panel.Clip(0, new Area(10, test == "clipped" ? 35 : 20, 120, 50));
                panel.End();
            }

            Draw(context, 1, 5, box);
            if (test != "no press") panel.Pointer(1, test == "start outside" ? 8 : 12, 30, true, true, false);
            if (test == "drag out and back") panel.Pointer(2, 94, 30, false, true, false);
            if (test == "hide") panel.Reset();
            int version = test == "replacement" ? 6 : 5;
            var next = test == "scroll" ? new Area(10, 55, 120, 30) : box;
            Draw(test == "different session" ? new object() : context, test == "phase" ? 2 : 1, version, next);
            panel.Pointer(3, 12, 30, false, false, true);
            if (test == "reflow") next = new Area(60, 20, 120, 30);
            Assert.True(panel.Activate(3, 10, version, next, 12, 30) == (test == "click"), test);
            Assert.True(!panel.Activate(3, 10, version, box, 12, 30) && !panel.Activate(4, 10, version, box, 12, 30),
                "a second repaint cannot repeat or resurrect a click");
        }
    }
}
