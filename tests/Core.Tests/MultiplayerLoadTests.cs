using System;
using System.Collections;
using DynamicCampaignMod.Core.Multiplayer;

internal static class MultiplayerLoadTests
{
    public static void LateLoadActionsCannotReplaceACampaignAfterARefusedOrCancelledStart()
    {
        foreach (bool handle in new[] { true, false })
        {
            int callbacks = 0, actions = 0;
            var ticket = new LoadAttempt(ok => { Assert.True(!ok, "no load"); ++callbacks; });
            IEnumerator Work()
            {
                if (ticket.Begin()) ++actions;
                yield return null;
            }
            var late = ticket.Watch(Work());
            ticket.Scheduled(handle);
            if (handle) ticket.Finish(false);
            Assert.True(!late.MoveNext() && !ticket.Begin() && !ticket.Current &&
                callbacks == 1 && actions == 0, "neither a delayed screen nor a delayed action owns this load");
        }
    }

    public static void AFailedHostRestoreCannotClaimTheNextNewOrGuestMap()
    {
        var abandoned = TestWorld.NewSim();
        foreach (bool refused in new[] { false, true })
        {
            var old = new LoadAttempt(ok => Assert.True(!ok, "failed host load"));
            Assert.True(old.Begin(), "start host restore");
            old.Stage(abandoned);
            Assert.True(old.Prepared == abandoned, "staged under this ticket only");
            if (refused) old.Refuse();
            old.Finish(false);
            Assert.True(old.Prepared == null, "failed restore dropped the candidate");
            bool stale = false;
            try { old.Stage(abandoned); } catch (InvalidOperationException) { stale = true; }
            Assert.True(stale, "a retired menu cannot restage");
            foreach (bool guest in new[] { false, true })
            {
                var next = TestWorld.NewSim();
                next.GuestView = guest;
                var attempt = new LoadAttempt(ok => Assert.True(ok, "new owner installed"));
                Assert.True(attempt.Begin() && attempt.Prepared == null, "no candidate leaked to next screen");
                attempt.Expect(attempt.Prepared ?? next);
                attempt.Presented(abandoned, true, true, true);
                Assert.True(!attempt.Installed, "stale campaign cannot finish a later transition");
                attempt.Presented(next, true, true, true);
                attempt.Finish(true);
                Assert.True(attempt.Completed, "new campaign or guest display belongs to the current ticket");
            }
        }
    }

    public static void InterruptedMapGuidanceBelongsToItsOriginalOperation()
    {
        string guest = LoadAttempt.Guidance(LoadAttempt.Purpose.Join);
        Assert.True(guest.Contains("invitation") && !guest.Contains("Host Saved"), "no guest save ownership");
        Assert.True(LoadAttempt.Guidance(LoadAttempt.Purpose.HostSaved).Contains("original save") &&
            !LoadAttempt.Guidance(LoadAttempt.Purpose.Load).Contains("Host Saved") &&
            LoadAttempt.Guidance(LoadAttempt.Purpose.New).Contains("campaign setup"), "new and selected campaigns");
        Assert.True(LoadAttempt.Guidance(LoadAttempt.Purpose.Launch).Contains("pre-battle") &&
            LoadAttempt.Guidance(LoadAttempt.Purpose.SavedReturn).Contains("result was saved"), "which side of settlement");
    }

    public static void SynchronousAndInterruptedLoadsCompleteExactlyOnce()
    {
        foreach (bool fail in new[] { false, true })
        {
            int callbacks = 0;
            var ticket = new LoadAttempt(ok => { Assert.True(ok != fail, "outcome"); callbacks++; });
            IEnumerator Work()
            {
                Assert.True(ticket.Begin() && !ticket.Begin(), "first step once");
                if (fail) throw new InvalidOperationException("interrupted");
                ticket.Expect(ticket);
                ticket.Presented(ticket, true, true, true);
                yield break;
            }
            try { ticket.Watch(Work()).MoveNext(); }
            catch (InvalidOperationException e) when (e.Message == "interrupted" && fail) { }
            ticket.Scheduled(false);
            ticket.Finish(false);
            Assert.True(!ticket.Current && ticket.Completed != fail && callbacks == 1 &&
                !ticket.Watch(Work()).MoveNext(), "null handle cannot restart an entered or completed action");
        }
    }

    public static void LoaderExhaustionCannotApproveAPartialOrStaleMap()
    {
        foreach (string fault in new[] { "refusal", "no final step", "wrong owner", "no scene", "no driver", "no controls", "success" })
        {
            int callbacks = 0;
            var owner = new object();
            var attempt = new LoadAttempt(ok => { Assert.True(ok == (fault == "success"), fault); callbacks++; });
            IEnumerator Child()
            {
                Assert.True(attempt.Begin(), "first action");
                if (fault == "refusal") attempt.Refuse();
                attempt.Expect(owner);
                if (fault == "no final step") yield break;
                attempt.Presented(fault == "wrong owner" ? new object() : owner,
                    fault != "no scene", fault != "no driver", fault != "no controls");
            }
            Assert.True(!attempt.Watch(Child()).MoveNext() && callbacks == 1, "screen finished");
            attempt.Presented(owner, true, true, true);
            Assert.True(attempt.Completed == (fault == "success") && attempt.Refused == (fault == "refusal"),
                "late completion cannot claim an earlier attempt");
        }
    }

    public static void SlowStartedWorkIsNotAnUnscheduledLoad()
    {
        int callbacks = 0;
        var ticket = new LoadAttempt(ok => { Assert.True(ok, "loaded"); callbacks++; });
        IEnumerator Work()
        {
            yield return null;
            Assert.True(ticket.Begin(), "scene transition");
            ticket.Expect(ticket);
            yield return null;
            ticket.Presented(ticket, true, true, true);
        }
        var watcher = ticket.Watch(Work());
        Assert.True(watcher.MoveNext(), "waiting for the first action");
        ticket.Scheduled(false);
        Assert.True(watcher.MoveNext() && ticket.Current && ticket.Started, "slow load stays owned");
        Assert.True(!watcher.MoveNext() && callbacks == 1 && ticket.Completed, "normal completion");
    }
}
