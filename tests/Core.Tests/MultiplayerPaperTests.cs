using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerPaperTests
{
    public static void ADeferredBattleAnswersOnceAfterTheCheckpointOutcome()
    {
        foreach (string failure in new[] { (string)null, "Unable to save." })
        {
            var sim = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            var link = new CampaignLink(sim, () => 0);
            var seat = new MapClient(() => 0);
            Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "hold");
            sim.State.PendingEngagement = new Engagement { Id = 12 };
            System.Action<string> finish = null;
            int starts = 0;
            sim.DecidePrompt = choice =>
            {
                ++starts;
                finish = link.DeferBattleAnswer();
                return null;
            };
            var request = seat.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = "resolve", Id = 12 });
            request.ChangesDeployment = true;
            int completions = 0;
            string outcome = "not yet";
            request.Completed = error => { completions++; outcome = error; };
            Assert.True(seat.Pending.Track(request, 0) && link.Handle(request, "Hold") == null && finish != null,
                "the host reserved the decision but has not approved it");
            Assert.True(link.Handle(request, "Hold") == null && link.TakeBattleAnswer() == null && starts == 1,
                "duplicates cannot bypass the wait");
            sim.State.PendingEngagement = null;
            var earlier = link.Capture("Hold", true, 0);
            finish(failure);
            finish("late completion");
            var answer = link.TakeBattleAnswer();
            Assert.True(answer != null && answer.Error == failure && answer.Revision > earlier.Revision &&
                link.TakeBattleAnswer() == null && link.Handle(request, "Map") == answer, "one replayable result");
            seat.Pending.Receive(answer);
            seat.Pending.Tick(earlier, 1, 0, _ => { });
            Assert.True(completions == 0 && seat.Pending.EditingDeployment, "do not unlock controls on an earlier picture");
            seat.Pending.Tick(link.Capture("Hold", true, 0), 2, 0, _ => { });
            Assert.True(completions == 1 && outcome == failure && !seat.Pending.EditingDeployment, "outcome shown once");
        }
    }

    public static void ABusyGuestKeepsReadOnlyPapersAcrossHostDismissalAndResync()
    {
        var host = TestWorld.NewSim();
        var guest = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        long now = 0;
        var seat = guest.RemoteSeat = new MapClient(() => now);
        var link = new CampaignLink(host, () => now);
        var projection = new GuestProjection();
        var stream = new MapUpdates();
        var state = host.State;
        var first = new OrderOutcome { Id = state.NextId(), SideId = state.PlayerSideId };
        var second = new OrderOutcome { Id = state.NextId(), SideId = state.PlayerSideId };
        var medal = new Award { Id = 7, Name = "Citation" };
        state.Outcomes.Add(first);
        host.ReadPrompts = () => new MapPrompts { Outcome = host.Admiralty.NextOutcome };
        void Frame(bool ready)
        {
            now += 1100;
            var message = stream.Publish(link.Capture("Map", false, 1), now);
            Assert.True(seat.Apply(MultiplayerLagTests.Transfer(message, true, out _)), "receipt");
            projection.Apply(guest, seat.Frame);
            if (!ready) return;
            Assert.True(seat.Displayed(seat.Frame), "presented");
            var ack = seat.DisplayAcknowledgement();
            Assert.True(ack != null && link.Handle(ack, "Map").Error == null, "display proof");
        }

        link.WaitForDisplay();
        link.Refresh(stream, seat.RequestRefresh().SyncId);
        Frame(true);
        // The first result was projected while another window blocked it.
        // The host reads the next one before publishing even a single frame.
        link.Papers.Outcomes.Add(first);
        host.Admiralty.Read(first);
        state.Outcomes.Add(second);
        link.Papers.Outcomes.Add(second);
        host.Admiralty.Read(second);
        link.Papers.Awards.Add(medal);
        Frame(false);
        Frame(false);
        Assert.True(guest.Prompts.Award?.Id == medal.Id, "decoding alone cannot retire an undelivered paper");
        link.Refresh(stream, seat.RequestRefresh().SyncId);
        Frame(true);
        Frame(true);
        Frame(true);
        Assert.True(guest.Prompts.Award == null && guest.Prompts.Outcome == null, "delivery ends with proof");
        var papers = seat.Papers;
        Assert.True(host.Admiralty.NextOutcome == null && guest.Admiralty.NextOutcome == null &&
            papers.Outcomes.First?.Id == first.Id && papers.Awards.First?.Id == medal.Id,
            "neither campaign clock is held by copies");
        papers.Outcomes.Finish(first.Id);
        papers.Outcomes.Finish(first.Id);
        Assert.True(papers.Outcomes.First?.Id == second.Id, "late close cannot dismiss a newer result");
        papers.Outcomes.Finish(second.Id);
        Assert.True(papers.Outcomes.First == null, "every result once");
        seat.Disconnect();
        Assert.True(papers.Awards.First == null, "a different campaign cannot inherit unread papers");
    }

    public static void ReadingHistoryOutOfOrderRetiresOnlyThatReport()
    {
        var state = TestWorld.NewSim().State;
        var papers = new SharedPapers();
        for (int id = 1; id <= 3; ++id)
        {
            state.Reports.Add(new BattleReport { EngagementId = id, PlayerSideId = state.PlayerSideId });
            papers.Receive(state, new MapPrompts { Report = id });
        }
        papers.MarkReportRead(2);
        papers.MarkReportRead(2);
        papers.Receive(state, new MapPrompts { Report = 2 });
        Assert.True(papers.Reports.First == 1 && papers.Reports.Count == 2, "an independent read keeps the older report");
        papers.Reports.Finish(1);
        Assert.True(papers.Reports.First == 3, "the already read report is not shown twice");
    }

    public static void TheClosingPictureCarriesAllPendingReportsBeforeTheOutcome()
    {
        var sim = TestWorld.NewSim();
        var state = sim.State;
        state.Victor = state.PlayerSideId;
        state.VictoryAt = state.Now;
        var host = new SharedPapers();
        var copy = new SharedPapers();
        for (int id = 1; id <= 5; id++)
            state.Reports.Add(new BattleReport { PlayerSideId = id == 4 ? "other" : state.PlayerSideId,
                EngagementId = id, Seen = id < 3 });
        host.Reports.Add(2);
        copy.MarkReportRead(3); // Read manually, before any host pointer.
        var ending = new MapPrompts();
        host.Publish(state, ending, 1);
        copy.Receive(state, ending);
        copy.Receive(state, ending);
        Assert.True(copy.Reports.Count == 2 && copy.Reports.First == 2, "only our unread and queued reports, in order");
        copy.MarkReportRead(2);
        Assert.True(copy.Reports.First == 5 && ending.FinalReports.Length == 3, "final report available without another host tick");
        copy.MarkReportRead(5);
        copy.Receive(state, new MapPrompts { Report = 3 });
        Assert.True(copy.Reports.Count == 0, "a late host popup cannot repeat a manual read");
    }

    public static void NoticesRespectVisibilityAndStayBoundedWhileTheClockIsHeld()
    {
        var sim = TestWorld.NewSim();
        var papers = new SharedPapers();
        var state = sim.State;
        papers.Receive(state, new MapPrompts { Outcome = new OrderOutcome { Id = 1, SideId = "other" }, Report = 5 });
        Assert.True(papers.Outcomes.First == null && papers.Reports.First == 0, "no foreign outcome or missing report");
        for (int i = 1; i <= 100; i++)
            papers.Outcomes.Add(new OrderOutcome { Id = i, SideId = state.PlayerSideId });
        Assert.True(papers.Outcomes.Count == SharedPapers.Limit, "bounded");
        var active = new OrderOutcome { Id = 101, SideId = state.PlayerSideId };
        var prompts = new MapPrompts { Outcome = active };
        papers.Publish(state, prompts, 1);
        Assert.True(prompts.Outcome == active, "the current decision always takes precedence");
        papers.Confirm(1);
        Assert.True(papers.Outcomes.Count == SharedPapers.Limit, "an unrelated proof cannot retire a deferred paper");
        state.Reports.Add(new BattleReport { EngagementId = 9, PlayerSideId = state.PlayerSideId });
        papers.Receive(state, new MapPrompts { Report = 9 });
        papers.Receive(state, new MapPrompts { Report = 9 });
        Assert.True(papers.Reports.Count == 1 && papers.Reports.First == 9, "one pointer to the shared report");
    }
}
