using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using World = MultiplayerPlaythroughTests.World;

internal static class MultiplayerSaveIdentityTests
{
    internal static void Refused(Action action)
    {
        try { action(); }
        catch (IOException) { return; }
        throw new InvalidOperationException("expected a refused save operation");
    }

    public static void MissingOrNewerCacheCannotChangeSoloContinueOrOverwriteSelection()
    {
        using var w = new World();
        var slots = new CampaignSlots(w.Root, false);
        var h = new CampaignSave.Header { Name = "Real", CampaignId = w.A.Definition.Id,
            PlayerSideId = w.A.PlayerSideId, CampaignTime = w.A.Now, SavedAt = w.A.Now };
        var path = Path.Combine(w.Root, "real.json");
        File.WriteAllText(path, CampaignSave.Write(w.A, h));
        var meta = Path.Combine(w.Root, "real.meta.json");
        h.Name = "Other";
        h.Autosave = true;
        File.WriteAllText(meta, CampaignSave.WriteHeader(h));
        File.SetLastWriteTimeUtc(meta, DateTime.UtcNow.AddHours(1));
        foreach (bool stale in new[] { true, false })
        {
            if (!stale) File.Delete(meta);
            var menu = slots.Ordinary(null, null).Single();
            var latest = slots.Ordinary((_, _) => throw new IOException("read only"), null, pin: false).Single();
            Assert.True(menu.Header.Name == "Real" && !latest.Header.Autosave &&
                SharedRecovery.SameHeader(menu.Header, latest.Header), "menu and automatic selection use the same generation");
            latest.Revision = SaveRevision.Capture(latest);
            Assert.True(SharedRecovery.SameSave(menu, latest) && SaveRevision.Read(latest) == File.ReadAllText(path),
                "Continue loads exactly what the menu displayed");
        }
    }

    public static void InterruptedClaimCanBeOpenedWithoutBlockingTheNextExitOrEnteringRotation()
    {
        using var w = new World();
        var named = w.Write(w.A, "interrupted-" + Guid.NewGuid().ToString("N"));
        Assert.True(!named.Retained, "a legal manual name is never an interrupted claim");
        var original = w.Write(w.A, CampaignSlots.ExitName, exit: true);
        var copy = Path.Combine(original.Folder, ".interrupted-" + Guid.NewGuid().ToString("N") + ".json");
        File.Copy(SaveRevision.PathOf(original), copy);
        int old = w.A.PointsOf(w.A.PlayerSideId);
        w.A.Points[w.A.PlayerSideId] += 12;
        var latest = w.Write(w.A, CampaignSlots.ExitName, exit: true);
        var retained = w.All().Single(e => e.Retained);
        Assert.True(w.Load(retained).PointsOf(w.A.PlayerSideId) == old && latest.Slot == original.Slot &&
            w.Load(latest).PointsOf(w.A.PlayerSideId) == old + 12, "the retained prior is distinct from the live exit slot");
        var auto = w.Write(w.A, "Auto", auto: true);
        File.Move(SaveRevision.PathOf(auto), Path.Combine(auto.Folder, ".interrupted-" + Guid.NewGuid().ToString("N") + ".json"));
        for (int i = 0; i < 5; ++i) w.Write(w.A, "New", auto: true);
        Assert.True(w.All().Count(e => e.Retained) == 2 && w.All().Count(e => !e.Retained && e.Header.Autosave) == 3,
            "interrupted generations are never considered expendable");
    }

    public static void AnInterruptedDeleteDoesNotReportSuccessOrEraseANewOccupant()
    {
        using var w = new World();
        var selected = w.Write(w.A, "A");
        string original = SaveRevision.PathOf(selected);
        string bytes = SaveRevision.Read(selected);
        Refused(() => SaveRevision.Delete(selected, path =>
        {
            File.WriteAllText(original, "unrelated");
            throw new IOException("held");
        }));
        var remaining = w.All().Single(e => e.Retained);
        Assert.True(File.ReadAllText(original) == "unrelated" && SaveRevision.Read(remaining) == bytes,
            "new occupant and the exact previous copy survive");
        SaveRevision.Delete(remaining);
        Assert.True(!w.All().Any(e => e.Retained) && File.ReadAllText(original) == "unrelated", "explicit retry deletes only its copy");
    }

    public static void BattleSaveRetryVerifiesTheSamePublicationAfterAReadOrRetentionFailure()
    {
        using var w = new World();
        var slots = w.Slots(w.A);
        var h = new CampaignSave.Header { Name = "Result", Autosave = true, CampaignId = w.A.Definition.Id,
            PlayerSideId = w.A.PlayerSideId, CampaignTime = w.A.Now, SavedAt = w.A.Now };
        w.A.Reports.Add(new BattleReport { EngagementId = 29, PlayerSideId = h.PlayerSideId, At = h.CampaignTime });
        string text = CampaignSave.Write(w.A, h);
        var result = new SaveFolder.Result(slots.Folder, "after", text, CampaignSave.WriteHeader(h));
        string path = Path.Combine(slots.Folder, "after.json");
        int writes = 0, verified = 0, warnings = 0;
        void Submit(Action<string> prune) => result.Publish((f, data) => { writes++; File.WriteAllText(f, data); },
            (data, _) => { verified++; Assert.True(data == text, "staged bytes"); }, prune, _ => warnings++);
        FileStream locked = null;
        try { Refused(() => Submit(_ => locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))); }
        finally { locked?.Dispose(); }
        Assert.True(result.Moved && writes == 2 && verified == 1, "read failed after the state move");
        Submit(_ => throw new IOException("previous save still open"));
        var restored = w.Load(w.All().Single());
        Assert.True(warnings == 1 && writes == 2 && verified == 1 && restored.Reports.Single().EngagementId == 29,
            "retry verifies one durable outcome despite a locked older autosave");
        File.WriteAllText(path, "replacement");
        Refused(result.Check);
        Assert.True(File.ReadAllText(path) == "replacement", "never overwrite a competing generation");
    }

    public static void ListedBytesNotNamesOrTimestampsAuthorizeDestructiveActions()
    {
        foreach (string change in new[] { "state", "seed", "writer", "publication", "time", "run" })
        {
            using var w = new World();
            var original = w.Write(w.A, "Slot");
            var path = SaveRevision.PathOf(original);
            var date = File.GetLastWriteTimeUtc(path);
            var h = CampaignSave.ReadHeader(CampaignSave.WriteHeader(original.Header));
            var replacement = w.B;
            replacement.SharedRun = w.A.SharedRun;
            replacement.Points[replacement.PlayerSideId] += 17;
            switch (change)
            {
                case "seed": h.Run = "another"; break;
                case "writer": h.ModVersion = "9.0.0"; break;
                case "publication": h.Publication++; break;
                case "time": h.SavedAt = h.SavedAt.AddSeconds(1); break;
                case "run": CampaignSlots.EnsureRun(replacement, true); break;
            }
            File.WriteAllText(path, CampaignSave.Write(replacement, h));
            File.SetLastWriteTimeUtc(path, date);
            var bytes = File.ReadAllBytes(path);
            var current = w.All().Single();
            Assert.True(!SharedRecovery.SameSave(original, current), change + " changed selection");
            Refused(() => SaveRevision.Read(original));
            Refused(() => SaveRevision.Delete(original));
            Refused(() => w.Write(w.A, "Slot", selected: original));
            Assert.True(File.ReadAllBytes(path).SequenceEqual(bytes) && w.Load(current).PointsOf(replacement.PlayerSideId) ==
                replacement.PointsOf(replacement.PlayerSideId), change + " preserves the replacement");
        }
    }

    public static void FinalWriteCannotClobberAChangedOrNewlyOccupiedSlot()
    {
        foreach (bool replace in new[] { true, false })
        {
            using var w = new World();
            var original = replace ? w.Write(w.A, "Slot") : null;
            string folder = w.Slots(w.A).Folder;
            string file = Path.Combine(folder, "Slot.json");
            var other = w.Write(w.B, "Second");
            var bytes = File.ReadAllBytes(SaveRevision.PathOf(other));
            var index = Path.Combine(folder, "Slot.meta.json");
            string metadata = CampaignSave.WriteHeader(other.Header);
            int writes = 0;
            Refused(() => w.Write(w.A, "Slot", selected: original, write: (path, data) =>
            {
                File.WriteAllText(path, data);
                if (++writes != 2) return;
                File.WriteAllBytes(file, bytes);
                File.WriteAllText(index, metadata);
            }));
            Assert.True(writes == 2 && File.ReadAllBytes(file).SequenceEqual(bytes) &&
                File.ReadAllText(index) == metadata && !Directory.EnumerateFiles(folder, "*.pending*").Any(),
                "replacement during staging survives with its index");
        }
    }

    public static void ProtectionAndFailedWritesPreserveTheSelectedGeneration()
    {
        using var w = new World();
        var selected = w.Write(w.A, "Manual");
        string path = SaveRevision.PathOf(selected);
        var before = File.ReadAllBytes(path);
        Refused(() => w.Write(w.A, "Manual", selected: selected, write: (p, data) =>
        {
            if (p.EndsWith(".meta")) throw new IOException("test write failure");
            File.WriteAllText(p, data);
        }));
        Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "no early replacement");
        string marker = Path.Combine(selected.Folder, selected.Slot + ".recovery");
        File.WriteAllText(marker, "protected");
        Refused(() => SaveRevision.Read(selected));
        Refused(() => SaveRevision.Delete(selected));
        Refused(() => w.Write(w.A, "Manual", selected: selected));
        Assert.True(before.SequenceEqual(File.ReadAllBytes(path)), "new marker blocks all stale actions");
        File.Delete(marker);
        w.A.Points[w.A.PlayerSideId] += 15;
        var fresh = w.Write(w.A, "Manual", selected: w.All().Single());
        Assert.True(w.Load(fresh).PointsOf(w.A.PlayerSideId) == w.A.PointsOf(w.A.PlayerSideId), "confirmed replacement works");
        SaveRevision.Delete(fresh);
        Assert.True(!Directory.EnumerateFiles(fresh.Folder).Any(), "confirmed deletion removes state and index");
    }
}
