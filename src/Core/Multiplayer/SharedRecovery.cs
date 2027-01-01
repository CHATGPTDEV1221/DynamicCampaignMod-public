using System;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Owned by one simulation. Never serialize recovery state into a campaign save.
    internal sealed class SharedRecovery
    {
        internal const string Blocked = "Battle settlement failed. Reload the verified pre-battle save or exit without saving.";
        // The live transport can disappear at any point during a battle.
        internal static bool OwnsCampaign(CampaignSim sim) =>
            sim != null && !sim.GuestView && sim.State.Command?.HumanOnly == true;
        internal bool Resolving { get; private set; }
        internal bool Failed { get; private set; }
        internal bool MayShowResult => !Resolving && !Failed;
        internal bool AwaitingSave { get; private set; }
        internal bool SaveFailed { get; private set; }
        internal SaveFolder.Result PendingResult { get; set; }
        internal const string SaveWarning = "Could not verify the battle save. Check disk space and retry the same result.";
        internal const string CheckpointRefused = "The host could not save the campaign. The battle has not started.";
        internal static string BattleNotice(string error) => error switch
        {
            CheckpointRefused => CheckpointRefused,
            PendingCommands.Unconfirmed => "Battle decision unconfirmed. Check with the host before trying again.",
            _ => "Battle decision declined. Review deployment with the host before trying again."
        };
        internal const string SavePending = "Battle settled. The host needs to retry saving.";
        internal const string ExitWarning = "Exiting loses any unsaved changes. Host Saved keeps the pre-battle save and any result already on disk.";

        internal void WriteFailed() => SaveFailed = AwaitingSave;

        // New and Continue enter through the same menu, before a load is
        // queued and again at its first step. Deliberate recovery uses Load.
        internal static string MenuRefusal(CampaignSim sim, bool guest, bool preparing) =>
            guest || sim?.GuestView == true ? "Only the host can start or load a campaign." :
            preparing ? "A battle is about to start." : sim?.Recovery.ReplacementRefusal();

        internal string ReplacementRefusal(SaveEntry restoring = null)
        {
            if (Resolving) return "Finish the shared battle first.";
            if (AwaitingSave) return "Retry saving or explicitly discard the unsaved battle result first.";
            if (Failed && (restoring == null || !ReferenceEquals(restoring, Checkpoint))) return Blocked;
            return null;
        }
        internal SaveEntry Checkpoint { get; private set; }
        internal SaveEntry Restoring { get; set; }
        private string _digest;
        private Engagement _pending;

        internal string SaveRefusal(bool verifiedResult)
        {
            if (Resolving) return "Finish the shared battle first.";
            if (Failed) return Blocked;
            if (AwaitingSave && !verifiedResult) return ReplacementRefusal();
            return null;
        }

        internal void Remember(SaveEntry entry, string text, Engagement encounter)
        {
            if (Failed || AwaitingSave || entry == null || encounter == null || string.IsNullOrEmpty(text))
                throw new InvalidOperationException("No verified pre-battle state.");
            _digest = MapLayers.Hash(text);
            Checkpoint = entry;
            _pending = encounter;
        }

        internal bool Prepared(Engagement encounter) =>
            !Failed && !AwaitingSave && Checkpoint != null && ReferenceEquals(encounter, _pending);

        internal bool Matches(string text) => Checkpoint != null && text != null && MapLayers.Hash(text) == _digest;

        // Arm only once preparation succeeds. A failed launch can release this
        // record, but a teardown during a mission must leave it in place.
        internal void Protect(Action<string, string> write)
        {
            if (!Prepared(_pending)) throw new InvalidOperationException("Verify the pre-battle save first.");
            SharedCheckpoint.Protect(Checkpoint, _digest, write);
        }

        internal void StartAuto(Engagement encounter)
        {
            if (Resolving || !Prepared(encounter) || string.IsNullOrEmpty(Checkpoint.RecoveryDigest))
                throw new InvalidOperationException("A protected checkpoint is required before auto-resolving.");
            Resolving = true;
        }

        internal void ApplyAuto(Engagement encounter, Action apply)
        {
            if (!Resolving || !Prepared(encounter)) throw new InvalidOperationException("This battle is no longer pending.");
            _pending = null;
            try { apply(); }
            catch { Settled(false); throw; }
            Settled(true);
        }

        internal void ApplyGarrison(CampaignSim sim, Engagement encounter)
        {
            ApplyAuto(encounter, () =>
            {
                if (!OwnsCampaign(sim) || sim.Recovery != this || sim.State.PendingEngagement != encounter ||
                    encounter.Landing == null || encounter.Landing.AttackerSideId != encounter.EnemySideId ||
                    !sim.State.IsPlayerSide(encounter.PlayerSideId))
                    throw new InvalidOperationException("This landing is no longer awaiting a defence.");
                sim.Invasions.LeaveToGarrison(encounter);
                if (sim.State.PendingEngagement == encounter)
                    throw new InvalidOperationException("The garrison did not settle this landing.");
            });
        }

        internal void Settled(bool success)
        {
            Resolving = false;
            if (!success) Failed = true;
            AwaitingSave = success && !Failed;
            _pending = null;
        }

        internal void Saved()
        {
            if (Failed) return;
            SaveFailed = AwaitingSave = false;
            PendingResult = null;
            Checkpoint = null;
            _pending = null;
            _digest = null;
        }

        // Later releases can add orders and persisted fields without changing
        // the format number. An older reader could silently drop that state.
        internal const string NewerSaveMessage = "This save needs a newer DCM version. Update both players' mods before hosting it.";

        internal static bool NewerWriter(CampaignSave.Header header, string current)
        {
            if (!Version.TryParse(header?.ModVersion, out var saved) || !Version.TryParse(current, out var installed))
                return false; // Legacy saves still go through the ordinary format and campaign checks.
            static Version Normalized(Version v) =>
                new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            return Normalized(saved) > Normalized(installed);
        }

        internal static bool NewerSave(CampaignSave.Header listing, string json, string current) =>
            NewerWriter(listing, current) || NewerWriter(CampaignSave.ReadHeaderOf(json), current);

        // Solo and shared Theatre Commander games use the same save format.
        // Recheck the selected slot against the current listing and its embedded header.
        internal static bool CanHost(CampaignDefinition definition, SaveEntry entry) =>
            entry?.Header is CampaignSave.Header h && definition.IsCampaign(h.CampaignId) &&
            !CampaignSave.Old(h) && h.Format <= CampaignSave.FormatVersion && !h.Career &&
            entry.Slot != SaveSlots.AiTestSlot && h.Note != SaveSlots.AiTestNote;

        internal static bool SameSave(SaveEntry selected, SaveEntry current) =>
            selected?.Header != null && current?.Header != null && selected.Folder == current.Folder &&
            selected.Slot == current.Slot && selected.Shared == current.Shared &&
            selected.RecoveryDigest == current.RecoveryDigest && SaveRevision.Same(selected, current) &&
            SameHeader(selected.Header, current.Header);

        internal static bool SameHeader(CampaignSave.Header a, CampaignSave.Header b) =>
            a != null && b != null && a.SavedAt == b.SavedAt && a.Publication == b.Publication && a.CampaignTime == b.CampaignTime &&
            a.CampaignId == b.CampaignId && a.PlayerSideId == b.PlayerSideId && a.Name == b.Name &&
            a.SharedRun == b.SharedRun && a.Run == b.Run && a.ModVersion == b.ModVersion &&
            a.Format == b.Format && a.Career == b.Career && a.Note == b.Note && a.Autosave == b.Autosave;

        internal static void RestoreHost(CampaignSim loaded)
        {
            if (loaded.State.Mode != CampaignMode.TheatreCommander)
                throw new InvalidOperationException("Load a Theatre Commander save to continue co-op.");
            if (Lessons.Running(loaded.State))
                throw new InvalidOperationException("Finish the campaign lessons before hosting.");
            CampaignSlots.EnsureRun(loaded.State);
            GuestProjection.UseDirectCommand(loaded);
        }
    }
}
