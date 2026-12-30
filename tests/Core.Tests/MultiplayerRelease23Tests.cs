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

    public static void DisplayCreditUsesPublicationTimeAcrossRepeatedHolds()
    {
        long now = 0;
        var link = new CampaignLink(TestWorld.NewSim(), () => now);
        var seat = new MapClient(() => now);
        var updates = new MapUpdates();
        void Publish(string phase = "Map")
        {
            var packet = updates.Publish(link.Capture(phase, phase != "Map", 100), now);
            Assert.True(seat.Apply(packet), "receive a current picture");
            seat.Displayed(seat.Frame);
        }
        void Join()
        {
            link.WaitForDisplay();
            now += 30000;
            link.ResumePair(updates, seat.RequestRefresh(true).SyncId);
            Publish();
            Assert.True(link.Joining && !link.DisplayStalled, "loading reserves no strategic time");
            Assert.True(link.Handle(seat.DisplayAcknowledgement(), "Map").Error == null, "join current baseline");
        }
        Join();
        now += 1000;
        Publish();
        var delayed = seat.DisplayAcknowledgement();
        now += 3900;
        Assert.True(link.Handle(delayed, "Map").Error == null && !link.DisplayStalled, "late but valid");
        now += 1099;
        link.Handle(delayed, "Map");
        Assert.True(!link.DisplayStalled, "grace remains for one millisecond");
        now++;
        Assert.True(link.DisplayStalled, "late delivery and replay cannot extend five seconds");

        Join();
        now += 3500;
        link.Capture("Hold", true, 0);
        now += 500;
        link.Capture("Map", false, 100);
        now += 1000;
        link.Capture("Ready", true, 0);
        now += 120000;
        Assert.True(!link.DisplayStalled, "a long non-map phase spends no budget");
        link.Capture("Map", false, 100);
        now += 499;
        Assert.True(!link.DisplayStalled, "4999 active milliseconds");
        now++;
        Assert.True(link.DisplayStalled, "resuming does not grant a new grace period");

        Join();
        now += 1100;
        Publish();
        var previous = seat.DisplayAcknowledgement();
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Assert.True(link.Handle(previous, "Map").Error != null, "old sync cannot pay for map time");
        Publish();
        now += 3900;
        Assert.True(link.DisplayStalled, "decoding cannot renew the deadline");
        Join();
        now += 1100;
        Publish();
        var stale = seat.DisplayAcknowledgement();
        now += 4000;
        Assert.True(link.Handle(stale, "Map").Stale && link.DisplayStalled, "wall-clock freshness is still enforced");
    }

    public static void OneHundredSpeedStopsWithinTheActiveMapBudget()
    {
        foreach (int hold in new[] { 0, 500, 120000 })
        {
            long now = 0;
            var link = new CampaignLink(TestWorld.NewSim(), () => now);
            var seat = new MapClient(() => now);
            var stream = new MapUpdates();
            link.ResumePair(stream, seat.RequestRefresh(true).SyncId);
            void Receive()
            {
                Assert.True(seat.Apply(stream.Publish(link.Capture("Map", false, 100), now)), "packets still arriving");
            }
            Receive();
            seat.Displayed(seat.Frame);
            var proof = seat.DisplayAcknowledgement();
            Assert.True(link.Handle(proof, "Map").Error == null, "joined");
            long simulatedMilliseconds = 0;
            for (int tick = 0; tick < 140; tick++)
            {
                if (hold != 0 && tick != 0 && tick % 35 == 0)
                {
                    link.Capture("Hold", true, 0);
                    now += hold;
                    link.TrackMapTime(true);
                }
                Receive();
                if (link.DisplayStalled) break;
                now += 100;
                simulatedMilliseconds += 100 * 100;
            }
            Assert.True(link.DisplayStalled && simulatedMilliseconds == 500000, "five active seconds at x100");
            link.ResumePair(stream, seat.RequestRefresh(true).SyncId);
            Receive();
            link.Handle(proof, "Map");
            Assert.True(link.Joining && seat.DisplayAcknowledgement() == null, "old evidence cannot resume");
            seat.Displayed(seat.Frame);
            Assert.True(link.Handle(seat.DisplayAcknowledgement(), "Map").Error == null && !link.Joining, "repair completed");
        }
    }

    public static void NoHandleIsOnlyAFailureIfNeitherIteratorRan()
    {
        var work = new BattleParty.Cleanup();
        int first = work.Schedule();
        Assert.True(!work.NeverStarted(first, true), "a delayed scheduler with a handle is left alone");
        Assert.True(work.NeverStarted(first, false) && work.Retire(first) && work.CanRestart, "unstarted handle retired");
        int retry = work.Schedule();
        Assert.True(!work.EnterWatch(first) && !work.Start(first) && !work.Retire(first), "retired callbacks ignored");
        Assert.True(work.EnterWatch(retry) && !work.NeverStarted(retry, false), "watch already entered");
        Assert.True(work.Start(retry) && !work.Start(retry), "cleanup runs once");
        work.End(retry, true);
        Assert.True(work.Retire(retry) && !work.NeverStarted(retry, false) && !work.CanRestart,
            "synchronous completion is not a failure");
        var partial = new BattleParty.Cleanup();
        int generation = partial.Schedule();
        Assert.True(partial.Start(generation) && !partial.NeverStarted(generation, false) &&
            partial.Retire(generation) && !partial.CanRestart, "partial work cannot be replayed");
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
