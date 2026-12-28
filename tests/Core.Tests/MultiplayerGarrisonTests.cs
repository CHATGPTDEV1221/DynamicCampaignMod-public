using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerGarrisonTests
{
    private static CampaignSim Defence()
    {
        var sim = BaseDefenceTests.World();
        GuestProjection.UseDirectCommand(sim);
        BaseDefenceTests.Stock(sim, "sasebo", 1);
        var landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        BaseDefenceTests.Out(sim, landing, "sasebo", 40);
        BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true });
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement?.Landing?.TaskForceId == landing.Id, "enemy landing awaits our decision");
        return sim;
    }

    public static void SharedGarrisonRequiresProtectionAndRetriesOnlyTheResultSave()
    {
        var sim = Defence();
        var state = sim.State;
        var contact = state.PendingEngagement;
        var recovery = sim.Recovery;
        var folder = Directory.CreateTempSubdirectory("dcm-garrison-");
        try
        {
            var header = new CampaignSave.Header
            {
                CampaignId = state.Definition.Id, CampaignTime = state.Now, PlayerSideId = state.PlayerSideId,
                Name = "Before defence", Autosave = true, Note = "battle", SavedAt = DateTime.Now
            };
            var entry = new SaveEntry { Folder = folder.FullName, Slot = "before", Header = header };
            string saved = CampaignSave.Write(state, header);
            File.WriteAllText(Path.Combine(entry.Folder, entry.Slot + SaveFolder.StateSuffix), saved);
            recovery.Remember(entry, saved, contact);
            bool refused = false;
            try { recovery.StartAuto(contact); }
            catch (InvalidOperationException) { refused = true; }
            Assert.True(refused && state.PendingEngagement == contact && !recovery.Resolving, "no unprotected defence");

            recovery.Protect(File.WriteAllText);
            recovery.StartAuto(contact);
            int applied = 0;
            sim.Battles.Applying += (_, __) => applied++;
            recovery.ApplyGarrison(sim, contact);
            recovery.WriteFailed();
            bool replay = false;
            try { recovery.ApplyGarrison(sim, contact); }
            catch (InvalidOperationException) { replay = true; }
            Assert.True(replay && applied == 1 && state.PendingEngagement == null &&
                state.Reports.Count(r => r.EngagementId == contact.Id && r.AutoResolved) == 1,
                "a completed defence cannot be applied twice");
            Assert.True(recovery.SaveFailed && recovery.AwaitingSave && recovery.SaveRefusal(false) != null &&
                recovery.SaveRefusal(true) == null && SharedCheckpoint.Matches(entry, saved),
                "the failed write leaves a verified way back");
            var result = CampaignSave.Read(CampaignSave.Write(state, new CampaignSave.Header
            {
                CampaignId = state.Definition.Id, CampaignTime = state.Now, PlayerSideId = state.PlayerSideId,
                Autosave = true, Name = "After defence", SavedAt = DateTime.Now
            }), state.Definition, out _, out string error);
            Assert.True(result != null && result.PendingEngagement == null &&
                result.Reports.Count(r => r.EngagementId == contact.Id) == 1, error);
            SharedCheckpoint.Release(entry);
            recovery.Saved();
            Assert.True(!recovery.AwaitingSave && !SharedCheckpoint.Protected(entry.Folder, entry.Slot) && applied == 1,
                "retry writes the result and releases the checkpoint");
        }
        finally { folder.Delete(true); }
    }

    public static void InterruptedGarrisonBlocksFurtherOrdersAndSaves()
    {
        var sim = Defence();
        var contact = sim.State.PendingEngagement;
        var recovery = sim.Recovery;
        var entry = new SaveEntry { RecoveryDigest = MapLayers.Hash("verified") };
        recovery.Remember(entry, "verified", contact);
        recovery.StartAuto(contact);
        sim.Battles.Applying += (_, __) => throw new IOException("interrupted defence");
        bool interrupted = false;
        try { recovery.ApplyGarrison(sim, contact); }
        catch (IOException) { interrupted = true; }
        Assert.True(interrupted && recovery.Failed && !recovery.Resolving && !recovery.AwaitingSave &&
            recovery.SaveRefusal(true) != null && recovery.ReplacementRefusal() != null &&
            recovery.ReplacementRefusal(entry) == null && recovery.Checkpoint == entry,
            "only the original checkpoint is available after settlement fails");
    }
}
