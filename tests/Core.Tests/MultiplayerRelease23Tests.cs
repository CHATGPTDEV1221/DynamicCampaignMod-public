using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRelease23Tests
{
    public static void AStalledDisplayMustPresentANewBaseline()
    {
        long now = 0;
        var link = new CampaignLink(TestWorld.NewSim(), () => now);
        var seat = new MapClient(() => now);
        var updates = new MapUpdates();
        void Present()
        {
            Assert.True(seat.Apply(updates.Publish(link.Capture("Map", false, 100), now)), "verified picture");
            seat.Displayed(seat.Frame);
        }
        link.WaitForDisplay();
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Present();
        var joined = seat.DisplayAcknowledgement();
        Assert.True(link.Handle(joined, "Map").Error == null, "join");
        Present();
        now = 1000;
        Present();
        var progress = seat.DisplayAcknowledgement();
        Assert.True(progress != null && link.Handle(progress, "Map").Error == null, "progress");
        now += 3300;
        Assert.True(!seat.CheckLag() && !link.DisplayStalled, "short jitter");
        link.Handle(progress, "Map");
        now += 700;
        Assert.True(seat.CheckLag(), "stale after four seconds");
        var refresh = seat.RequestRefresh();
        Assert.True(refresh.Rejoin, "request a clock hold");
        link.ResumePair(updates, refresh.SyncId);
        link.Handle(progress, "Map");
        Assert.True(link.Joining && seat.Apply(updates.Publish(link.Capture("Map", true, 0), now)) &&
            seat.DisplayAcknowledgement() == null, "old receipt and decoding alone cannot release the hold");
        Present();
        Assert.True(link.Handle(seat.DisplayAcknowledgement(), "Map").Error == null && !link.Joining,
            "presented successor of the requested full map releases the hold");
        Present();
        var ordinary = seat.RequestRefresh();
        Assert.True(!ordinary.Rejoin, "routine refresh");
        link.Refresh(updates, ordinary.SyncId);
        Present();
        for (int i = 0; i < 5; i++)
        {
            now += 1000;
            Assert.True(seat.Apply(updates.Publish(link.Capture("Map", false, 30), now)), "network still live");
            Assert.True(seat.DisplayAcknowledgement() == null, "unpresented progress is not acknowledged");
            Assert.True(link.DisplayStalled == (i == 4), "stalled display even with arriving frames");
        }
        link.Capture("Battle", true, 0);
        now += 120000;
        Assert.True(!link.DisplayStalled, "no strategic deadline during a battle");
    }

    public static void CleanupMayRestartOnlyBeforeItsFirstStep()
    {
        var work = new BattleParty.Cleanup();
        int old = work.Schedule();
        Assert.True(!work.CanRestart && work.Retire(old) && work.CanRestart, "retire failed scheduler first");
        int retry = work.Schedule();
        Assert.True(!work.Start(old) && !work.Retire(old) && work.Start(retry), "late callbacks do nothing");
        work.End(retry, true);
        Assert.True(work.Retire(retry) && work.Completed && !work.CanRestart, "never replay completed cleanup");
        work = new BattleParty.Cleanup();
        int partial = work.Schedule();
        Assert.True(work.Start(partial) && work.Retire(partial) && !work.CanRestart && !work.Completed,
            "interrupted cleanup cannot run twice");
        work = new BattleParty.Cleanup();
        work.Retire(work.Schedule());
        work.Retire(work.Schedule());
        Assert.True(!work.CanRestart, "at most one restart");
    }

    public static void ARejectedFullPictureNeverBecomesTheDeltaParent()
    {
        var link = new CampaignLink(TestWorld.NewSim());
        var updates = new MapUpdates();
        var first = link.Capture("Map", true, 0);
        updates.Publish(first, 0);
        var huge = link.Capture("Map", true, 0);
        huge.Prompts = new string('海', 360000);
        bool refused = false;
        try { updates.Publish(huge, 100); }
        catch (InvalidDataException e) { refused = e.Message == MapTransport.TooLarge; }
        Assert.True(refused && updates.Latest == first, "UTF-8 envelope checked even for a delta");
        var next = link.Capture("Map", true, 0);
        Assert.True(updates.Publish(next, 200, _ => false) == null && updates.Latest == first, "queue refusal");
        Assert.True(updates.Publish(next, 300).Previous == 0, "restore from a full picture after a gap");
    }
}
