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
