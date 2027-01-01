using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DynamicCampaignMod.Core.State
{
    // ((Rework Q4.3) What a save list row draws over the theatre's chart (Sim/SaveChart): pairs of hundredths of a degree, latitude then longitude.)
    public sealed class SaveMarks
    {
        public int[] Ours, Theirs, Groups;
        public int FocusLat, FocusLon;
        public bool HasFocus;
    }

    // One save in a campaign's folder: its header, its slot (the files' name) and the folder.
    internal sealed class SaveEntry
    {
        public CampaignSave.Header Header;
        public string Slot;
        public string Folder;
        internal string RecoveryDigest;
        internal bool Shared;
        internal SaveRevision Revision;

        // A crash or competing writer can leave the original under its claim name.
        // Offer it for deliberate loading, never for automatic selection or pruning.
        internal bool Retained => Slot != null && Slot.StartsWith(".interrupted-", StringComparison.Ordinal) &&
            Guid.TryParseExact(Slot.Substring(".interrupted-".Length), "N", out _);
    }

    // ((Rework Q4.3) A campaign's saves folder read, the headers only: moved here from Game/Session/Saves so that the screens' tests read real
    // files. No Unity call and no state parsed: the list's own small files, or the first bytes of a save that has none (ReadHeaderOf stops after
    // the header). What can't be read is left out and told through `warn`.)
    internal static class SaveFolder
    {
        public const string MetaSuffix = ".meta.json", StateSuffix = ".json";

        // Staging cleanup and clearing an obsolete generation are housekeeping.
        // A failure here must not turn a completed move into another publication.
        internal static void Clean(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // Keep the exact generation until its final readback, including across retries.
        // No part of the live simulation is read again after the state move.
        internal sealed class Result
        {
            private readonly string _folder, _slot, _text, _meta;
            internal bool Moved { get; private set; }

            internal Result(string folder, string slot, string text, string meta)
            {
                _folder = folder;
                _slot = slot;
                _text = text;
                _meta = meta;
            }

            internal void Publish(Action<string, string> write, Action<string, string> verify,
                Action<string> rotate, Action<string> warn)
            {
                if (!Moved)
                {
                    PublishCheckpoint(_folder, _slot, _text, _meta, write, verify);
                    Moved = true;
                }
                // A later lock or replacement is an uncertain outcome. Never
                // mint a different slot or try to overwrite the published one.
                Check();
                try { rotate(_slot); }
                catch (Exception e) { warn?.Invoke("Autosave retention deferred (" + e.GetType().Name + ")."); }
                Check();
            }

            internal void Check()
            {
                if (Multiplayer.SharedCheckpoint.Protected(_folder, _slot) ||
                    File.ReadAllText(Path.Combine(_folder, _slot + StateSuffix), Encoding.UTF8) != _text)
                    throw new IOException("The published battle save has changed. Check Host Saved before continuing.");
            }
        }

        // The state file makes a fresh autosave visible. Publish it last and never
        // overwrite an existing generation, even one with unreadable metadata.
        internal static void PublishCheckpoint(string folder, string slot, string text, string meta,
            Action<string, string> write, Action<string, string> verify)
        {
            string state = Path.Combine(folder, slot + StateSuffix), header = Path.Combine(folder, slot + MetaSuffix);
            string pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pending");
            string sidecar = pending + ".meta";
            try
            {
                write(pending, text);
                write(sidecar, meta);
                string saved = File.ReadAllText(pending, Encoding.UTF8);
                string info = File.ReadAllText(sidecar, Encoding.UTF8);
                if (saved != text || info != meta) throw new IOException("Checkpoint readback failed.");
                verify(saved, info);
                if (Multiplayer.SharedCheckpoint.Protected(folder, slot))
                    throw new IOException("This save now has a battle recovery record.");
                File.Move(sidecar, header);
                // On a race never remove another writer's cache. A lone cache
                // reserves the filename but is never offered for loading.
                File.Move(pending, state);
            }
            finally
            {
                Clean(pending);
                Clean(sidecar);
            }
        }

        // List omits saves whose header and sidecar are both unreadable. Do not
        // silently roll back when such a file is newer than the selected save.
        internal static bool HasNewerUnreadable(string folder, List<SaveEntry> listed)
        {
            var candidate = listed.FirstOrDefault(e => !CampaignSave.Old(e.Header) && !e.Header.Career);
            if (candidate == null || !Directory.Exists(folder)) return false;
            var known = new HashSet<string>(listed.Select(e => e.Slot + StateSuffix), StringComparer.OrdinalIgnoreCase);
            var date = File.GetLastWriteTimeUtc(Path.Combine(folder, candidate.Slot + StateSuffix));
            return Directory.EnumerateFiles(folder, "*" + StateSuffix).Any(file =>
                !file.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase) && !known.Contains(Path.GetFileName(file)) &&
                File.GetLastWriteTimeUtc(file) >= date);
        }

        // The saves in `folder`, newest first; `write` puts a header's small file back (safely, in the game), `told` hears that it did.
        public static List<SaveEntry> List(string folder, Action<string, string> write, Action<string> warn, Action<string> told = null,
            bool embeddedHeaders = false)
        {
            var entries = new List<SaveEntry>();
            if (!Directory.Exists(folder))
                return entries;
            foreach (string state in Directory.GetFiles(folder, "*" + StateSuffix).Where(f => !f.EndsWith(MetaSuffix, StringComparison.OrdinalIgnoreCase)))
            {
                string slot = Path.GetFileName(state);
                slot = slot.Substring(0, slot.Length - StateSuffix.Length);
                try
                {
                    // Shared saves can be copied between hosts without their cache. Read only the
                    // embedded header so a stale or unwritable cache cannot redirect a save.
                    CampaignSave.Header header = embeddedHeaders ? EmbeddedHeader(state) :
                        HeaderOf(state, Path.Combine(folder, slot + MetaSuffix), write, told);
                    if (header != null)
                        entries.Add(new SaveEntry { Header = header, Slot = slot, Folder = folder,
                            RecoveryDigest = Multiplayer.SharedCheckpoint.Proof(folder, slot) });
                    else if (embeddedHeaders) warn?.Invoke("A save header could not be read.");
                }
                catch (Exception e)
                {
                    warn?.Invoke($"Save {slot} not listed: {e.Message}");
                }
            }
            return entries.OrderByDescending(e => CampaignSlots.OrderOf(e.Header)).ToList();
        }

        private static CampaignSave.Header EmbeddedHeader(string state)
        {
            using var reader = new StreamReader(state, Encoding.UTF8);
            return CampaignSave.ReadHeaderOf(reader);
        }

        // A save's header: its small file when that is as new as the state, else read from the state and its small file written again.
        private static CampaignSave.Header HeaderOf(string state, string meta, Action<string, string> write, Action<string> told)
        {
            if (File.Exists(meta) && File.GetLastWriteTimeUtc(meta) >= File.GetLastWriteTimeUtc(state))
            {
                try
                {
                    var cached = CampaignSave.ReadHeader(File.ReadAllText(meta, Encoding.UTF8));
                    if (!string.IsNullOrEmpty(cached?.CampaignId)) return cached;
                }
                catch (Newtonsoft.Json.JsonException) { /* Rebuild from the authoritative file. */ }
            }
            var header = EmbeddedHeader(state);
            if (header != null && write != null)
            {
                write(meta, CampaignSave.WriteHeader(header));
                told?.Invoke($"Save {Path.GetFileName(state)}: its header file made again from the save.");
            }
            return header;
        }
    }
}
