using DynamicCampaignMod.Core.Multiplayer;
using Step = DynamicCampaignMod.Core.Multiplayer.BattleParty.Step;

internal static class MultiplayerPartyTests
{
    private static Step Tick(BattleParty party, int phase, bool battle, bool scene = true,
        string notice = null, bool connected = false, bool sending = false, bool ready = false) =>
        party.Advance(phase, battle, scene, notice, connected, sending, ready);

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
