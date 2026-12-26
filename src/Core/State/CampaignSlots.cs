using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;

namespace DynamicCampaignMod.Core.State
{
    // Bind a save operation to one campaign and one mode on the game thread.
    // The folder identifies new shared saves even after the session is gone.
    internal sealed class CampaignSlots
    {
        internal static long OrderOf(CampaignSave.Header header) =>
            Math.Max(header.SavedAt.Ticks, header.Publication);

        // Allocate after waiting for the previous writer, in this folder only.
        internal static long NextPublication(List<SaveEntry> entries, DateTime savedAt)
        {
            long latest = entries.Count == 0 ? 0 : entries.Max(e => OrderOf(e.Header));
            return savedAt.Ticks > latest ? 0 : checked(latest + 1);
        }

        private readonly string _root;
        private readonly bool _shared;
        public string Folder { get; }

        public CampaignSlots(string root, bool shared)
        {
            _root = root;
            _shared = shared;
            Folder = shared ? Path.Combine(root, "multiplayer") : root;
        }

        // Include protected slots for name allocation and retention, never for ordinary loads.
        public List<SaveEntry> All(Action<string, string> write, Action<string> warn, Action<string> told = null)
        {
            var entries = SaveFolder.List(Folder, write, warn, told);
            foreach (var entry in entries) entry.Shared = _shared;
            return entries;
        }

        public List<SaveEntry> Ordinary(Action<string, string> write, Action<string> warn, Action<string> told = null) =>
            All(write, warn, told).Where(e => e.RecoveryDigest == null).ToList();

        // Old shared games and solo games are indistinguishable. Read both sources
        // without moving files or repairing a legacy header on disk.
        public List<SaveEntry> ForHosting(Action<string> warn)
        {
            var legacy = new CampaignSlots(_root, false);
            var shared = new CampaignSlots(_root, true);
            return legacy.All(null, warn).Concat(shared.All(null, warn))
                .OrderByDescending(e => OrderOf(e.Header)).ToList();
        }

        public bool CanLoad(SaveEntry entry) => entry != null && entry.Folder == Folder &&
            entry.RecoveryDigest == null && !SharedCheckpoint.Protected(Folder, entry.Slot);

        public static List<SaveEntry> Pruned(List<SaveEntry> entries, string lastGood, int kept, string published = null) =>
            SaveSlots.Pruned(entries, e => e.Header.Autosave, e => e.Header.Note == "battle",
                e => e.RecoveryDigest != null || Path.Combine(e.Folder, e.Slot) == lastGood ||
                    SaveSlots.OutOfRotation(e.Header.Note), kept)
                .Where(e => !string.Equals(e.Slot, published, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
