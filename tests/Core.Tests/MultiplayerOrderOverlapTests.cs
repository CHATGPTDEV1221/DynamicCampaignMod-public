using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerOrderOverlapTests
{
    public static void AlertStepsApplyOnceToTheLatestCountsAndNeverToAReplacementLine()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var host = TestWorld.NewSim();
            AlertLine Add() => host.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 3, out _);
            var line = Add();
            Assert.True(line != null && host.Alerts.Held(line) == 3, "three fighters on alert");
            line.AutoIntercept = true;
            var pair = new Pair(host);
            MapRequest Step(string action) =>
                pair.Decide(new Decision { Kind = "alert-line", Id = line.Id, Text = action });
            string[] actions = { "more", "less", "send-more", "send-less" };
            var queued = actions.Select(Step).ToArray();
            host.Alerts.SetCount(line, 4);
            line.SendPerRaid = 3;
            if (delivered) pair.Sync();

            void Apply(MapRequest request, int count, int raid)
            {
                var reply = pair.Deliver(request);
                Assert.True(reply.Error == null, reply.Error ?? "relative step accepted");
                pair.Accept(request); // A repeated packet must return the receipt without stepping again.
                var copy = pair.Guest.State.AlertLines.Single(l => l.Id == line.Id);
                Assert.True(line.Count == count && copy.Count == count && line.SendPerRaid == raid &&
                    copy.SendPerRaid == raid && host.Alerts.Held(line) == count && pair.Guest.Alerts.Held(copy) == count,
                    $"both seats keep {count} fighters and send {raid} per raid");
            }
            Apply(queued[0], 5, 3);
            Apply(queued[1], 4, 3);
            Apply(queued[2], 4, 4);
            Apply(queued[3], 4, 3);

            host.Alerts.SetCount(line, 2);
            pair.Sync();
            Apply(Step("send-more"), 2, 3);
            Assert.True(AirCommand.RaidSize(pair.Guest.State.AlertLines.Single(l => l.Id == line.Id)) == 2,
                "the display caps aircraft sent without reducing an existing preference");
            Apply(Step("send-less"), 2, 1);

            var late = actions.Select(Step).ToArray();
            host.Alerts.Remove(line);
            var replacement = Add();
            Assert.True(replacement != null && replacement.Id != line.Id, "new line at the same field");
            if (delivered) pair.Sync();
            pair.Refuse(late);
            foreach (var request in queued)
                Assert.True(pair.Deliver(request).Error == null, "old receipt remains available after removal");
            pair.Sync();
            var shown = pair.Guest.State.AlertLines.Single();
            Assert.True(shown.Id == replacement.Id && shown.Count == 3 && shown.SendPerRaid == 2 &&
                pair.Guest.Alerts.Held(shown) == 3 && host.Alerts.Held(replacement) == 3,
                "no old step follows the aircraft onto the replacement line");
        }
    }

    public static void ADelayedEmconDefaultCannotUndoTheOtherCommandersSetting()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var (host, group) = MultiplayerSyncTests.AtSea();
            host.State.EmconDefault = EmconMode.Full;
            group.Emcon = EmconSetting.Default;
            var pair = new Pair(host);
            var copy = (TaskForce)pair.Guest.State.Mover(group.Id);
            MapRequest Set(EmconMode mode) =>
                pair.Decide(new Decision { Kind = "emcon-default", Count = (int)mode });
            var delayed = new[] { Set(EmconMode.Off), Set(EmconMode.Full) };
            host.State.EmconDefault = EmconMode.Off;
            if (delivered) pair.Sync();
            pair.Refuse(delayed, DecisionGuard.Conflict, conflict: true);
            if (!delivered) pair.Sync();
            Assert.True(Emcon.Of(host.State, group) == EmconMode.Off && Emcon.Of(pair.Guest.State, copy) == EmconMode.Off,
                "both maps inherit the new default");

            var reviewed = Set(EmconMode.Full);
            group.Emcon = EmconSetting.Off;
            pair.Accept(reviewed);
            Assert.True(host.State.EmconDefault == EmconMode.Full && pair.Guest.State.EmconDefault == EmconMode.Full &&
                group.Emcon == EmconSetting.Off && copy.Emcon == EmconSetting.Off &&
                Emcon.Of(pair.Guest.State, copy) == EmconMode.Off, "the explicit group order is independent");
            host.State.EmconDefault = EmconMode.Off;
            pair.Accept(reviewed);
            Assert.True(host.State.EmconDefault == EmconMode.Off && pair.Guest.State.EmconDefault == EmconMode.Off,
                "a replay cannot overwrite a later change");
        }
    }
}
