using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerExperienceTests
{
    public static void SharedSettlementAndRecoveryBelongToTheSimulation()
    {
        var sim = TestWorld.NewSim();
        Assert.True(!SharedRecovery.OwnsCampaign(sim), "ordinary solo campaign");
        Assert.True(SharedRecovery.MenuRefusal(sim, false, false) == null &&
            SharedRecovery.MenuRefusal(sim, true, false) != null &&
            SharedRecovery.MenuRefusal(sim, false, true) != null, "only an idle local owner may replace the campaign");
        SharedRecovery.RestoreHost(sim);
        Assert.True(SharedRecovery.OwnsCampaign(sim), "no guest required");
        var encounter = new Engagement { Id = sim.State.NextId() };
        var recovery = sim.Recovery;
        var slot = new SaveEntry { Header = new CampaignSave.Header { Autosave = true, Note = "battle" } };
        recovery.Remember(slot, "verified", encounter);
        bool refused = false;
        try { recovery.StartAuto(encounter); }
        catch (InvalidOperationException) { refused = true; }
        Assert.True(refused && !recovery.Resolving, "protection before changing aircraft or units");
        slot.RecoveryDigest = MapLayers.Hash("verified");
        recovery.StartAuto(encounter);
        Assert.True(recovery.SaveRefusal(false) != null && recovery.ReplacementRefusal() != null &&
            SharedRecovery.MenuRefusal(sim, false, false) != null, "no save or new campaign during playback");
        int count = 0;
        recovery.ApplyAuto(encounter, () => count++);
        recovery.WriteFailed();
        try { recovery.ApplyAuto(encounter, () => count++); }
        catch (InvalidOperationException) { }
        Assert.True(count == 1 && recovery.SaveFailed && recovery.AwaitingSave && recovery.SaveRefusal(true) == null,
            "retry the write only");
        Assert.True(SharedRecovery.MenuRefusal(sim, false, false) != null, "no fresh start over an unsaved result");
        recovery.Saved();
        recovery.Remember(slot, "verified", encounter);
        recovery.StartAuto(encounter);
        try { recovery.ApplyAuto(encounter, () => throw new IOException()); }
        catch (IOException) { }
        Assert.True(recovery.Failed && recovery.SaveRefusal(true) != null && recovery.Checkpoint == slot &&
            SharedRecovery.MenuRefusal(sim, false, false) != null && recovery.ReplacementRefusal(slot) == null,
            "partial settlement remains protected");
        sim.GuestView = true;
        Assert.True(!SharedRecovery.OwnsCampaign(sim) && SharedRecovery.MenuRefusal(sim, false, false) != null, "guest never writes");
    }

    public static void RapidSettingsWaitForTheAcceptedUnitRevisionAndPendingCourseCanBeCancelled()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var link = new CampaignLink(host, () => 0);
        var guest = TestWorld.NewSim();
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        guest.GuestView = true;
        var sent = new Queue<MapRequest>();
        guest.SubmitOrder = q => { Assert.True(seat.Pending.Track(q, 0), "track"); sent.Enqueue(q); };
        void Display()
        {
            Assert.True(seat.Receive(link.Capture("Map", true, 0), true), "accepted update");
            seat.Displayed(seat.Frame);
            seat.Pending.Tick(seat.Frame, 0, 0, _ => { });
            seat.Routes.Flush(seat, guest.SubmitOrder, _ => { });
        }
        Display();
        var point = GeoPoint.Offset(group.Position, 90, 40);
        Assert.True(guest.Forward("course", group.Id, point) == null &&
            guest.Forward("rules", group.Id, count: (int)Rules.AvoidContact) == null &&
            guest.Forward("emcon", group.Id, count: (int)EmconSetting.Off) == null, "rapid inputs");
        for (int i = 0; i < 3; i++)
        {
            Assert.True(sent.Count == 1, "single outstanding command");
            var reply = link.Handle(sent.Dequeue(), "Map");
            Assert.True(reply.Error == null && reply.OrderRevision > 0, reply.Error);
            seat.Pending.Receive(reply);
            Display();
        }
        Assert.True(group.Rules == Rules.AvoidContact && group.Emcon == EmconSetting.Off && sent.Count == 0, "both settings applied");
        guest.Forward("course", group.Id, point);
        guest.Forward("append", group.Id, GeoPoint.Offset(point, 90, 20));
        var path = new List<GeoPoint>();
        seat.Routes.Preview(group, path);
        Assert.True(path.Count == 3 && seat.Routes.Unsent == 1, "preview includes both clicks");
        seat.Routes.CancelUnsent();
        seat.Pending.Receive(link.Handle(sent.Dequeue(), "Map"));
        Display();
        Assert.True(sent.Count == 0 && seat.Routes.Count == 0, "cancellation never replays an outstanding point");
    }

    public static void ANewerSuccessDoesNotHideARejectedOrUnknownOrder()
    {
        var pending = new PendingCommands();
        for (int i = 1; i <= 3; i++)
            pending.Track(new MapRequest { Action = "course", Id = 40 + i, Number = i, Session = "map" }, 0);
        pending.Receive(new MapReply { Session = "map", Number = 1, Error = "private data" });
        pending.Receive(new MapReply { Session = "map", Number = 2 });
        pending.Tick(new MapFrame { Session = "map", Revision = 2 }, 20, 0, _ => { });
        Assert.True(pending.Feedback.Issues == 1 && pending.Feedback.Outstanding == 1 &&
            pending.Feedback.Lines.Any(s => s.Contains("unit 41") && s.Contains("Rejected")) &&
            !pending.Feedback.Lines.Any(s => s.Contains("private data")), "separate sanitized outcomes");
        pending.Clear();
        Assert.True(pending.Feedback.Issues == 2 && pending.Feedback.Lines.Any(s => s.Contains("Unknown")), "unknown on loss");
        pending.Feedback.Acknowledge();
        Assert.True(!pending.Feedback.Lines.Any(), "explicit acknowledgement");
    }

    public static void HistoryMatchesFreshSerializationAfterPausedCorrectionsAndExpiry()
    {
        var sim = TestWorld.NewSim();
        var s = sim.State;
        var cache = new MapBriefing();
        string Read()
        {
            var section = cache.Capture(sim)[4];
            Assert.True(section == new MapBriefing().Capture(sim)[4], "fresh history equivalence");
            return section;
        }
        var report = new BattleReport { EngagementId = 1, PlayerSideId = s.PlayerSideId, Fog = true, At = s.Now };
        var other = new SideResult { SideId = "red", Present = { "Unidentified" } };
        report.Sides.Add("red", other);
        s.Reports.Add(report);
        string saved = Read();
        Assert.True(ReferenceEquals(saved, Read()), "unchanged cached section");
        other.Present[0] = "Still hidden";
        Assert.True(Read() == saved, "private roster stays hidden");
        other.Lost.Add("Reported");
        Assert.True(Read() != saved, "late correction");
        report.AfterBattle.Add("Correction");
        saved = Read();
        report.AfterBattle[0] = "Updated";
        Assert.True(Read() != saved, "same-length list edit");
        for (int n = 2; n <= 100; n++)
        {
            s.Reports.Add(new BattleReport { EngagementId = n, PlayerSideId = s.PlayerSideId, At = s.Now });
            if (n == 63 || n == 64 || n == 65) Read();
        }
        saved = Read();
        report.Where = "Expired";
        Assert.True(Read() == saved, "older report expired");
        cache.InvalidateReports();
        Assert.True(Read() == saved, "full refresh");
    }
}
