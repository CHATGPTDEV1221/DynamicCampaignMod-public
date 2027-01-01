using DynamicCampaignMod.Core.Multiplayer;
using Step = DynamicCampaignMod.Core.Multiplayer.BattleParty.Step;

internal static class MultiplayerPartyTests
{
    private static Step Tick(BattleParty party, int phase, bool battle, bool scene = true,
        string notice = null, bool connected = false, bool sending = false, bool ready = false) =>
        party.Advance(phase, battle, scene, notice, connected, sending, ready);

    public static void AGuestMapIsDetachedOnceAndMustActuallyDisappear()
    {
        foreach (string finish in new[] { "success", "no removal", "interrupted", "immediate" })
        {
            int detaches = 0;
            System.Collections.IEnumerator Steps()
            {
                detaches++;
                if (finish == "immediate") yield break;
                yield return null;
                if (finish == "interrupted") throw new System.InvalidOperationException();
            }
            var action = new GuestMapExit(Steps(), () => finish != "no removal");
            if (finish != "immediate") Assert.True(action.Tick() == GuestMapExit.Result.Waiting, "no early join");
            Assert.True(action.Tick() == (finish is "success" or "immediate"
                ? GuestMapExit.Result.Left : GuestMapExit.Result.Failed), finish);
            Assert.True(action.Tick() == GuestMapExit.Result.Failed && detaches == 1, "never detach the controls again");
        }
    }

    public static void PreviousMissionSyncAloneNeverConfirmsTheNextGuestScene()
    {
        var party = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), false);
        Tick(party, 1, false);
        party.Bind(2, 45, 3);
        var f = new MapFrame { Session = "same", Phase = "Battle", PhaseId = 2, BattlePhase = 2, Encounter = 45, Attempt = 3 };
        Assert.True(Tick(party, 2, true, notice: party.Listener(2)) == Step.Join, "paired");
        foreach (string evidence in new[] { "no change", "receiving", "reset", "progress" })
        {
            var scene = new GuestMission(party, f, "Synchronized");
            var manager = new object();
            scene.ObserveTransfer(false, "Synchronized");
            scene.Opened(7);
            Assert.True(!scene.Loaded(party, f, 7, manager), "an old state and a new scene are not proof");
            if (evidence == "reset") scene.ObserveTransfer(false, "Idle");
            scene.ObserveTransfer(evidence == "receiving", evidence == "progress" ? "Transferring" : "Synchronized");
            Assert.True(scene.Loaded(party, f, 7, manager) == (evidence != "no change"), evidence);
            Assert.True(!scene.Loaded(party, f, 7, new object()), "never bind a second mission");
        }
    }

    public static void PublishingTheSettledResultDoesNotAuthorizeAReplacementMission()
    {
        var world = new object();
        var mission = new object();
        var debrief = new object();
        var model = new object();
        var owner = new BattleReturn(world, 101, mission, debrief, model);
        Assert.True(owner.Owns(world) && owner.Current(world, 101, mission, debrief, model), "original owner");
        Assert.True(!owner.Current(new object(), 101, mission, debrief, model) &&
            !owner.Current(world, 102, mission, debrief, model) &&
            !owner.Current(world, 101, new object(), debrief, model) &&
            !owner.Current(world, 101, mission, new object(), model) &&
            !owner.Current(world, 101, mission, debrief, new object()), "no replacement menu, simulation or mission can inherit exit");
        Assert.True(owner.Owns(world) && !owner.Owns(new object()) && owner.Mission(world, 101, mission) &&
            !owner.Mission(world, 101, new object()), "revalidate native work independently of retrying the write");
    }

    public static void LaunchCanRetryOnlyBeforeTheOriginalSceneStartsLeaving()
    {
        var sim = new object();
        var map = new object();
        var cancelled = new BattleLaunch(sim, 6, map, 10);
        Assert.True(!cancelled.Request(sim, 6, true), "do not load a mission before observing a leave");
        Assert.True(!cancelled.Leave(new object(), 6, map, 10) && !cancelled.Leave(sim, 5, map, 10) &&
            !cancelled.Leave(sim, 6, new object(), 10) && !cancelled.Leave(sim, 6, map, 11),
            "a replacement world, attempt, map or campaign scene cannot be torn down");
        Assert.True(cancelled.Retire() && !cancelled.Retire(), "a refused start gets one rollback");
        Assert.True(!cancelled.Leave(sim, 6, map, 10), "late scheduled leave cannot tear down a retry");

        var partial = new BattleLaunch(sim, 7, map, 10);
        Assert.True(partial.Leave(sim, 7, map, 10) && !partial.Request(sim, 7, false), "wait for actual scene removal");
        Assert.True(!partial.Retire() && !partial.Request(sim, 7, true), "interrupted unload keeps the verified checkpoint");

        var good = new BattleLaunch(sim, 8, map, 10);
        Assert.True(good.Leave(sim, 8, map, 10) && !good.Leave(sim, 8, map, 10), "one teardown");
        Assert.True(!good.Request(sim, 7, true) && !good.Request(new object(), 8, true), "same attempt owns the continuation");
        Assert.True(good.Request(sim, 8, true) && !good.Request(sim, 8, true) && !good.Retire(), "one mission request");
    }

    public static void AutomaticExitOwnsOnlyOneObservedTransferAndMission()
    {
        foreach (string mismatch in new[] { "none", "another mission", "scene", "reused handle", "attempt", "session", "missing transfer", "lobby" })
        {
            var invite = CampaignInvite.Create(11, 22, "campaign");
            var party = new BattleParty(123, invite, false);
            Tick(party, 1, false);
            party.Bind(2, 45, 3);
            var f = new MapFrame { Session = "first", Phase = "Battle", PhaseId = 2, BattlePhase = 2, Encounter = 45, Attempt = 3 };
            Assert.True(!party.Joined(f), "lobby alone never proves ownership");
            Assert.True(Tick(party, 2, true, notice: party.Listener(2)) == Step.Join, "matching invitation");
            var scene = new GuestMission(party, f);
            var manager = new object();
            Assert.True(!scene.Loaded(party, f, 7, manager), "no scene has been observed");
            if (mismatch != "missing transfer") scene.ObserveTransfer(true, "Idle");
            scene.Opened(7);
            Assert.True(scene.Loaded(party, f, 7, manager) == (mismatch != "missing transfer"),
                "only the loaded mission of this transfer can be acknowledged");
            f.Phase = "Hold";
            f.PhaseId = 3;
            Tick(party, 3, false, false);
            switch (mismatch)
            {
                case "another mission": manager = new object(); break;
                case "scene": scene.Opened(8); break;
                case "reused handle": scene.Closed(7); scene.Opened(7); break;
                case "attempt": ++f.Attempt; break;
                case "session": f.Session = "second"; break;
                case "lobby": party = new BattleParty(124, invite, false); break;
            }
            Assert.True(scene.BeginExit(party, f, 7, manager) == (mismatch == "none"), mismatch);
            Assert.True(!scene.BeginExit(party, f, 7, manager), "no duplicate cleanup");
        }
    }

    public static void AShortBattleWaitsForAQueuedGuestLoadAndConfirmedParking()
    {
        var party = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), false);
        Tick(party, 1, false);
        party.Bind(2, 41, 1);
        var frame = new MapFrame { Session = "joined", Phase = "Battle", PhaseId = 2, BattlePhase = 2, Encounter = 41, Attempt = 1 };
        var listener = party.Listener(2);
        Assert.True(Tick(party, 2, true, notice: listener) == Step.Join, "guest starts connecting");
        var scene = new GuestMission(party, frame);
        frame.Phase = "Hold";
        frame.PhaseId = 3;
        Assert.True(!scene.CanReturn(party, frame, true) &&
            Tick(party, 3, false, false) == Step.Wait && party.Returning, "an idle-looking frame cannot retire a queued load");
        scene.ObserveTransfer(true, "Idle");
        scene.Opened(5);
        var manager = new object();
        Assert.True(!scene.Loaded(party, frame, 5, manager) && scene.BeginExit(party, frame, 5, manager),
            "the guest follows the host out after finishing a delayed load");
        scene.Closed(5);
        Assert.True(!scene.CanReturn(party, frame, false) && scene.CanReturn(party, frame, true) &&
            Tick(party, 3, false) == Step.Park, "only the original scene leaving permits parking");
        party.BeginPark();
        Assert.True(!party.ConfirmPark(false) && !party.CanLoadMap(3) && !party.Parked &&
            party.ReturnedPhase(listener) == 0 && Tick(party, 3, false) == Step.Wait, "one stop, no premature receipt");
        Assert.True(party.ConfirmPark(true) && party.CanLoadMap(3) && party.ReturnedPhase(listener) == 2, "verified return");
    }

    public static void AGuestStillLoadingFollowsTheHostOutOfOnlyTheJoinedBattle()
    {
        var guest = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), false);
        Tick(guest, 1, false);
        Tick(guest, 2, true, false, guest.Listener(2));
        Tick(guest, 3, false);
        Assert.True(!guest.Returning && !guest.CanLeaveMap(2), "a missed battle needs no tactical exit");
        Assert.True(Tick(guest, 4, true, notice: guest.Listener(4)) == Step.Join, "joined next mission");
        Tick(guest, 3, false);
        Assert.True(!guest.Returning, "an old map cannot end a live mission");
        Assert.True(Tick(guest, 5, false, false) == Step.Wait && guest.Returning &&
            !guest.CanLoadMap(5) && guest.ReturnedPhase(guest.Listener(4)) == 0, "no return acknowledgement during load");
        Assert.True(Tick(guest, 4, true, notice: guest.Listener(4)) == Step.Wait && guest.Returning,
            "late listener cannot restart the battle");
        Assert.True(Tick(guest, 5, false) == Step.Park && !guest.Returning && guest.CanLoadMap(5) &&
            guest.ReturnedPhase(guest.Listener(4)) == 4, "rebuild only after the tactical scene releases");
    }

    public static void OnlyTheGuestReturningFromTheSameAttemptCanRetryAnUnload()
    {
        var guest = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), false);
        Tick(guest, 1, false);
        guest.Bind(2, 45, 3);
        var frame = new MapFrame { Phase = "Hold", PhaseId = 3, BattlePhase = 2, Encounter = 45, Attempt = 3 };
        Assert.True(Tick(guest, 2, true, notice: guest.Listener(2)) == Step.Join &&
            !guest.CanRetryUnload(frame), "a live mission cannot be retried");
        Tick(guest, 3, false, scene: false);
        Assert.True(guest.CanRetryUnload(frame) && guest.ReturnedPhase(guest.Listener(2)) == 0,
            "waiting for the scene to close without acknowledging an early return");
        frame.Attempt--;
        Assert.True(!guest.CanRetryUnload(frame), "prior attempt of the same encounter");
        frame.Attempt++;
        frame.Phase = "Battle";
        Assert.True(!guest.CanRetryUnload(frame), "late battle frame");
        frame.Phase = "Hold";
        Assert.True(Tick(guest, 3, false) == Step.Park && !guest.CanRetryUnload(frame),
            "retry expires once the scene is gone");
    }

    public static void TwoBattlesKeepOneLobbyAndDoNotReplayOldAnnouncements()
    {
        var token = CampaignInvite.Create(11, 22, "campaign");
        var host = new BattleParty(123, token, true);
        var guest = new BattleParty(123, CampaignInvite.Parse(token.Encode(), 22, 11), false);
        foreach (var party in new[] { host, guest })
            Assert.True(Tick(party, 1, false) == Step.Park, "park the plugin on the initial map");
        string previous = null;
        foreach (int phase in new[] { 2, 5 })
        {
            Assert.True(Tick(host, phase, true, false) == Step.Wait, "host still loading");
            Assert.True(Tick(guest, phase, true, notice: previous) == Step.Wait, "old announcement");
            Assert.True(guest.ReturnedPhase(host.Listener(phase)) == 0, "never acknowledge a live battle");
            Assert.True(!guest.CanLeaveMap(phase), "retain the globe while the host loads");
            Assert.True(Tick(host, phase, true) == Step.Listen, "start host once");
            string signal = host.Listener(phase);
            Assert.True(Tick(guest, phase, true, false, signal) == Step.Wait, "guest map not yet closed");
            Assert.True(guest.CanLeaveMap(phase) && !guest.CanLeaveMap(phase - 1), "only this encounter can unload");
            Assert.True(Tick(guest, phase, true, true, null) == Step.Join, "join once despite a delayed lobby refresh");
            Assert.True(Tick(guest, phase, true, true, signal) == Step.Wait, "duplicate join");
            Assert.True(Tick(host, phase, true, connected: true) == Step.SendMission, "first synchronization");
            Assert.True(Tick(host, phase, true, connected: true) == Step.Wait, "do not resend");
            foreach (var party in new[] { guest, host })
            {
                Assert.True(Tick(party, phase + 1, false, false) == Step.Wait, "still in mission");
                Assert.True(!party.CanLoadMap(phase + 1), "do not recreate the campaign during tactical loading");
                Assert.True(Tick(party, phase + 1, false) == Step.Park, "stop tactical time controls");
                Assert.True(party.CanLoadMap(phase + 1) == (party == guest) && !party.CanLoadMap(phase),
                    "only the guest loads a map and only for its current phase");
                if (party == guest) Assert.True(guest.ReturnedPhase(signal) == phase, "confirm guest return");
                Assert.True(Tick(party, phase, true, notice: signal) == Step.Wait, "stale battle");
                Assert.True(Tick(party, phase + 2, false) == Step.Wait && party.Lobby == 123, "same lobby");
            }
            previous = signal;
        }
        Assert.True(Tick(guest, 9, false) == Step.Wait && guest.ReturnedPhase(host.Listener(8)) == 8 &&
            guest.ReturnedPhase(host.Listener(10)) == 0, "acknowledge a missed battle without joining the next one early");
    }

    public static void OtherOwnersPeersAndLobbiesCannotTakeOver()
    {
        var invite = CampaignInvite.Create(11, 22, "campaign");
        var party = new BattleParty(123, invite, false);
        Assert.True(party.Matches(123, 11, 22, 22, 11, 2), "correct participants");
        Assert.True(!party.Matches(333, 11, 22, 11, 22, 2) && !party.Matches(123, 22, 22, 11, 22, 2) &&
            !party.Matches(123, 11, 11, 11, 22, 2) && !party.Matches(123, 11, 22, 11, 33, 2) &&
            !party.Matches(123, 11, 22, 11, 22, 8), "invalid lobby");
        Tick(party, 1, false);
        var other = new BattleParty(333, CampaignInvite.Create(11, 22, "campaign"), true);
        Assert.True(Tick(party, 2, true, notice: other.Listener(2)) == Step.Wait, "different invitation");
        party.Disable();
        Assert.True(Tick(party, 2, true, notice: party.Listener(2)) == Step.Manual, "manual control stays manual");
    }

    public static void ExistingTacticalSyncIsNeverSentAgain()
    {
        foreach (bool sending in new[] { true, false })
        {
            var host = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), true);
            Tick(host, 1, false);
            Tick(host, 2, true);
            Assert.True(Tick(host, 2, true, connected: true, sending: sending, ready: !sending) == Step.Wait &&
                Tick(host, 2, true, connected: true) == Step.Wait, "plugin already handling transfer");
        }
    }
}
