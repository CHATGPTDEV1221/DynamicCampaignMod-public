using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerPaperTests
{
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
