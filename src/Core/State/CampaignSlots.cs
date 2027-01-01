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

        internal const string ExitNote = "shared-exit";
        internal const string ExitName = "Saved on leaving";
        internal readonly string Run;

        internal static bool ValidRun(string id) => Guid.TryParseExact(id, "N", out var value) && value != Guid.Empty;
        internal static string Label(string id) => ValidRun(id) ? id.Substring(0, 8).ToUpperInvariant() : "legacy";

        // Host New starts with no ID. Hosting solo or unmarked data starts a copy.
        // A load of marked shared data (including recovery) keeps its ID.
        internal static string EnsureRun(CampaignState state, bool fork = false)
        {
            if (fork || state.SharedRun == null) state.SharedRun = Guid.NewGuid().ToString("N");
            if (!ValidRun(state.SharedRun)) throw new InvalidDataException("Invalid shared playthrough.");
            return state.SharedRun;
        }

        public CampaignSlots(string root, bool shared, string run = null)
        {
            if (run != null && (!shared || !ValidRun(run))) throw new ArgumentException("Invalid save destination.");
            Run = run;
            _root = root;
            _shared = shared;
            Folder = shared ? Path.Combine(root, "multiplayer") : root;
        }

        // Include protected slots for name allocation and retention, never for ordinary loads.
        public List<SaveEntry> All(Action<string, string> write, Action<string> warn, Action<string> told = null, bool pin = true)
        {
            // A copied or stale metadata cache must never change what Continue
            // selects or what rotation considers an autosave.
            var entries = SaveFolder.List(Folder, write, warn, told, embeddedHeaders: true);
            for (int i = entries.Count - 1; i >= 0; --i)
            {
                var entry = entries[i];
                entry.Shared = _shared;
                if (!pin) continue;
                try { entry.Revision = SaveRevision.Capture(entry); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Newtonsoft.Json.JsonException)
                {
                    warn?.Invoke("A save changed while opening the list. Reopen it to try again.");
                    entries.RemoveAt(i);
                }
            }
            return entries;
        }

        internal bool InRun(SaveEntry entry) => entry.Shared == _shared && entry.Folder == Folder &&
            (!_shared || Run != null && entry.Header.SharedRun == Run);

        public List<SaveEntry> Ordinary(Action<string, string> write, Action<string> warn, Action<string> told = null, bool pin = true) =>
            All(write, warn, told, pin).Where(e => e.RecoveryDigest == null && (Run == null || InRun(e))).ToList();

        // Old shared games and solo games are indistinguishable. Read both sources
        // without moving files or repairing a legacy header on disk.
        internal sealed class HostList : List<SaveEntry>
        {
            internal bool Incomplete;
        }

        public List<SaveEntry> ForHosting(Action<string> warn)
        {
            var legacy = new CampaignSlots(_root, false);
            var shared = new CampaignSlots(_root, true);
            var result = new HostList();
            void Skipped(string _)
            {
                result.Incomplete = true;
                warn?.Invoke("A save could not be included in Host Saved.");
            }
            result.AddRange(legacy.All(null, Skipped).Concat(shared.All(null, Skipped))
                .OrderByDescending(e => OrderOf(e.Header)));
            return result;
        }

        public bool CanLoad(SaveEntry entry) => entry != null && entry.Folder == Folder && entry.Shared == _shared &&
            (Run == null || InRun(entry)) &&
            entry.RecoveryDigest == null && !SharedCheckpoint.Protected(Folder, entry.Slot);

        // A previous interrupted move may leave an orphaned index or
        // recovery marker. Reserve these paths even without a listed state.
        internal string NextAuto(DateTime now, bool beforeBattle, List<SaveSlots.Existing> existing)
        {
            string slot = SaveSlots.Auto(now, beforeBattle, existing);
            while (SharedCheckpoint.Protected(Folder, slot) || File.Exists(Path.Combine(Folder, slot + SaveFolder.StateSuffix)) ||
                File.Exists(Path.Combine(Folder, slot + SaveFolder.MetaSuffix)))
            {
                existing.Add(new SaveSlots.Existing { Slot = slot, Autosave = true });
                slot = SaveSlots.Auto(now, beforeBattle, existing);
            }
            return slot;
        }

        // Only the run's own exit may be replaced automatically. An explicit
        // manual confirmation must identify the same slot the player reviewed.
        internal string Choose(List<SaveEntry> all, CampaignDefinition definition, string version,
            string name, bool exit, SaveEntry selected, out SaveEntry replace)
        {
            replace = null;
            if (_shared && Run == null) throw new IOException("Select a shared playthrough first.");
            if (_shared && !exit && string.Equals(name, ExitName, StringComparison.OrdinalIgnoreCase))
                throw new IOException("That name is reserved for Save & Exit. Choose another name.");
            var matches = all.Where(e => InRun(e) && !e.Retained && !e.Header.Autosave &&
                (_shared && exit ? e.Header.Note == ExitNote :
                    (!_shared || e.Header.Note != ExitNote) && string.Equals(e.Header.Name, name, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (exit) matches.RemoveAll(e => Reserved(e, version, definition));
            if (matches.Count > 1) throw new IOException(_shared && exit
                ? "This campaign has multiple exit saves. Make a named save, then exit without saving again."
                : AmbiguousName);
            var match = matches.FirstOrDefault();
            if (exit && match != null)
            {
                match.Revision ??= SaveRevision.Capture(match);
                replace = match;
            }
            else if (!exit)
            {
                if (selected == null && match != null || selected != null && (match == null ||
                    selected.Revision == null || !InRun(selected) || Reserved(match, version, definition) ||
                    match.Slot != selected.Slot || !SharedRecovery.SameHeader(selected.Header, match.Header)))
                    throw new IOException(SaveRevision.Changed);
                replace = selected;
            }
            if (replace != null) return replace.Slot;

            // Reserve every physical slot, including files that could not be listed.
            var occupied = all.Select(e => new SaveSlots.Existing { Slot = e.Slot }).ToList();
            while (true)
            {
                string slot = SaveSlots.Named(name, occupied);
                if (!File.Exists(Path.Combine(Folder, slot + SaveFolder.StateSuffix)) &&
                    !File.Exists(Path.Combine(Folder, slot + SaveFolder.MetaSuffix)) &&
                    !SharedCheckpoint.Protected(Folder, slot)) return slot;
                occupied.Add(new SaveSlots.Existing { Slot = slot });
            }
        }

        internal List<SaveEntry> Rotation(List<SaveEntry> all, string lastGood, int kept,
            string published, string version, CampaignDefinition definition) =>
            Pruned(all.Where(InRun).ToList(), lastGood, kept, published, version, definition);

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
            entries.Where(e => e.Shared && !e.Retained && !e.Header.Autosave && string.Equals(e.Header.Name, name, StringComparison.OrdinalIgnoreCase)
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
            if (!File.Exists(path)) return listed == null || !listed.Any(e => e.Slot == slot);
            var expected = listed?.FirstOrDefault(e => e.Slot == slot && e.Folder == Folder && e.Shared);
            if (listed != null && (expected == null || Reserved(expected, current, definition) ||
                Run != null && !InRun(expected))) return false;
            try
            {
                if (expected?.Revision != null && !SaveRevision.Current(expected)) return false;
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
                e => e.Retained || Reserved(e, current, definition) || Path.Combine(e.Folder, e.Slot) == lastGood ||
                    SaveSlots.OutOfRotation(e.Header.Note), kept)
                .Where(e => !string.Equals(e.Slot, published, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
