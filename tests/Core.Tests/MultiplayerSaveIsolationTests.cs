using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSaveIsolationTests
{
    public static void SharedExitAndRotationLeaveTheOriginalCampaignIntact()
    {
        string root = Path.Combine(Path.GetTempPath(), "campaign-" + Guid.NewGuid().ToString("N"));
        var solo = new CampaignSlots(root, false);
        var shared = new CampaignSlots(root, true);
        var initial = TestWorld.NewSim();
        var state = initial.State;
        int next = 0;
        void Write(CampaignSlots slots, CampaignSim sim, string name, bool auto = false, bool before = false)
        {
            var all = slots.All(File.WriteAllText, null);
            var known = all.Select(e => new SaveSlots.Existing
                { Slot = e.Slot, Name = e.Header.Name, Autosave = e.Header.Autosave }).ToList();
            var header = new CampaignSave.Header
            {
                CampaignId = state.Definition.Id, Name = name, Autosave = auto,
                CampaignTime = state.Now, SavedAt = state.Now.AddSeconds(++next),
                PlayerSideId = state.PlayerSideId, Note = before ? "battle" : null
            };
            string slot = auto ? SaveSlots.Auto(state.Now, before, known) : SaveSlots.Named(name, known);
            Directory.CreateDirectory(slots.Folder);
            File.WriteAllText(Path.Combine(slots.Folder, slot + SaveFolder.StateSuffix), CampaignSave.Write(sim.State, header));
            if (auto)
                foreach (var old in CampaignSlots.Pruned(slots.All(File.WriteAllText, null), null, 3))
                    File.Delete(Path.Combine(old.Folder, old.Slot + SaveFolder.StateSuffix));
        }

        try
        {
            Write(solo, initial, "Saved on leaving");
            Write(solo, initial, "Manual");
            for (int i = 0; i < 3; i++) Write(solo, initial, "Daily " + i, true);
            var files = Directory.GetFiles(root).ToDictionary(p => p, File.ReadAllBytes);
            var before = solo.Ordinary(File.WriteAllText, null);
            var original = before.Single(e => e.Header.Name == "Manual");
            var json = File.ReadAllText(Path.Combine(original.Folder, original.Slot + SaveFolder.StateSuffix));
            var loaded = CampaignSave.Read(json, state.Definition, out _, out string error);
            Assert.True(loaded != null, error);
            var host = new CampaignSim(loaded, TestWorld.Nav, initial.Catalog);
            SharedRecovery.RestoreHost(host);
            Write(shared, host, "Manual");
            Write(shared, host, "Saved on leaving");
            Write(shared, host, "Checkpoint", true, true);
            Write(shared, host, "After battle", true);
            for (int i = 0; i < 3; i++) Write(shared, host, "New day " + i, true);

            var reopened = new CampaignSlots(root, false);
            var after = reopened.Ordinary(File.WriteAllText, null);
            Assert.True(before.Select(e => e.Header.Name).SequenceEqual(after.Select(e => e.Header.Name)) &&
                after.Count == 5 && files.All(p => p.Value.SequenceEqual(File.ReadAllBytes(p.Key))), "original saves and headers intact");
            var sharedOnly = shared.Ordinary(File.WriteAllText, null);
            var sharedManual = sharedOnly.Single(e => e.Header.Name == "Manual");
            Assert.True(sharedOnly.All(e => e.Shared) && sharedOnly.Count(e => e.Header.Autosave) == 4 &&
                !shared.CanLoad(original) && !reopened.CanLoad(sharedManual) && !SharedRecovery.SameSave(original, sharedManual),
                "independent rotation, including latest pre-battle save");
            var combined = reopened.ForHosting(null);
            Assert.True(combined.Count == after.Count + sharedOnly.Count && combined.Count(e => e.Header.Name == "Manual") == 2,
                "one picker with distinct sources");
            var cold = CampaignSave.Read(File.ReadAllText(Path.Combine(original.Folder, original.Slot + SaveFolder.StateSuffix)),
                state.Definition, out _, out _);
            Assert.True(!cold.Command.HumanOnly && cold.Command.Nodes.Select(n => n.Setting)
                .SequenceEqual(state.Command.Nodes.Select(n => n.Setting)), "automation survives a cold solo reload");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    public static void ProtectedCheckpointsAreNeverAutomaticAndUnsavedOutcomesBlockReplacement()
    {
        string root = Path.Combine(Path.GetTempPath(), "recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var sim = TestWorld.NewSim();
            var state = sim.State;
            var encounter = state.PendingEngagement = new Engagement { Id = state.NextId(), At = state.Now,
                PlayerSideId = state.PlayerSideId, EnemySideId = "red" };
            var h = new CampaignSave.Header { CampaignId = state.Definition.Id, Name = "Before", Note = "battle",
                CampaignTime = state.Now, SavedAt = state.Now, PlayerSideId = state.PlayerSideId, Autosave = true };
            string text = CampaignSave.Write(state, h);
            File.WriteAllText(Path.Combine(root, "before.json"), text);
            var slots = new CampaignSlots(root, false);
            var entry = slots.Ordinary(File.WriteAllText, null).Single();
            sim.Recovery.Remember(entry, text, encounter);
            sim.Recovery.Protect(File.WriteAllText);
            Assert.True(!slots.CanLoad(entry) && slots.Ordinary(File.WriteAllText, null).Count == 0 &&
                SharedCheckpoint.Matches(slots.ForHosting(null).Single(), text), "legacy checkpoint only in Host Saved");
            sim.Recovery.Settled(true);
            sim.Recovery.WriteFailed();
            Assert.True(sim.Recovery.SaveFailed && sim.Recovery.ReplacementRefusal() != null &&
                sim.Recovery.ReplacementRefusal(entry) != null && sim.Recovery.SaveRefusal(true) == null &&
                sim.Recovery.SaveRefusal(false) != null, "only a verified write is allowed");
            SharedCheckpoint.Release(entry);
            sim.Recovery.Saved();
            Assert.True(!sim.Recovery.SaveFailed && sim.Recovery.ReplacementRefusal() == null && slots.CanLoad(slots.Ordinary(File.WriteAllText, null).Single()),
                "ordinary loading resumes after verification");
        }
        finally { Directory.Delete(root, true); }
    }
}
