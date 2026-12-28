using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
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
            var entries = SaveFolder.List(Folder, write, warn, told, embeddedHeaders: _shared);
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

        // A transferred file can belong to a different campaign. It still occupies its
        // filename, but it cannot be a replacement target or take a place in rotation.
        private static bool ProtectedHeader(CampaignSave.Header header, string current, CampaignDefinition definition) =>
            header == null || header.Career || CampaignSave.Old(header) || header.Format > CampaignSave.FormatVersion ||
            SharedRecovery.NewerWriter(header, current) || definition != null &&
                (string.IsNullOrEmpty(header.CampaignId) || !definition.IsCampaign(header.CampaignId));

        internal static bool Reserved(SaveEntry entry, string current, CampaignDefinition definition = null) =>
            entry.RecoveryDigest != null || entry.Shared && ProtectedHeader(entry.Header, current, definition);

        // A downgrade can create a second exit slot. After upgrading, both can be
        // writable again. A name alone cannot identify which save to replace.
        internal const string AmbiguousName = "Several shared saves have this name. Save under a different name.";

        internal static bool Ambiguous(IEnumerable<SaveEntry> entries, string name, string current, CampaignDefinition definition) =>
            entries.Where(e => e.Shared && !e.Header.Autosave && string.Equals(e.Header.Name, name, StringComparison.OrdinalIgnoreCase)
                && !Reserved(e, current, definition)).Skip(1).Any();

        internal static List<SaveSlots.Existing> Existing(List<SaveEntry> entries, string current, CampaignDefinition definition = null) =>
            entries.Select(e => new SaveSlots.Existing
            {
                Slot = e.Slot, Name = Reserved(e, current, definition) ? null : e.Header.Name, Autosave = e.Header.Autosave
            }).ToList();

        internal bool CanReplace(string slot, string current, IReadOnlyCollection<SaveEntry> listed = null,
            CampaignDefinition definition = null)
        {
            if (!_shared) return true;
            string path = Path.Combine(Folder, slot + SaveFolder.StateSuffix);
            if (!File.Exists(path)) return true;
            var expected = listed?.FirstOrDefault(e => e.Slot == slot && e.Folder == Folder && e.Shared);
            if (listed != null && (expected == null || Reserved(expected, current, definition))) return false;
            try
            {
                using var reader = File.OpenText(path);
                var header = CampaignSave.ReadHeaderOf(reader);
                return !ProtectedHeader(header, current, definition) && (expected == null ||
                    SharedRecovery.SameHeader(expected.Header, header) && expected.Header.Run == header.Run &&
                    expected.Header.ModVersion == header.ModVersion);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
            {
                return false;
            }
        }

        public static List<SaveEntry> Pruned(List<SaveEntry> entries, string lastGood, int kept,
            string published = null, string current = null, CampaignDefinition definition = null) =>
            SaveSlots.Pruned(entries, e => e.Header.Autosave, e => e.Header.Note == "battle",
                e => Reserved(e, current, definition) || Path.Combine(e.Folder, e.Slot) == lastGood ||
                    SaveSlots.OutOfRotation(e.Header.Note), kept)
                .Where(e => !string.Equals(e.Slot, published, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
