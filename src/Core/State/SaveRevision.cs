using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DynamicCampaignMod.Core.Multiplayer;

namespace DynamicCampaignMod.Core.State
{
    // One immutable selection. The digest covers the complete original file,
    // including the embedded header, even if timestamps and lengths are reused.
    internal sealed class SaveRevision
    {
        internal const string Changed = "This save changed. Refresh the list and select it again.";
        private readonly string _folder, _slot, _recovery, _digest;
        private readonly bool _shared;

        private SaveRevision(SaveEntry e, string digest)
        {
            _folder = e.Folder;
            _slot = e.Slot;
            _shared = e.Shared;
            _recovery = e.RecoveryDigest;
            _digest = digest;
        }

        internal static string PathOf(SaveEntry e) => Path.Combine(e.Folder, e.Slot + SaveFolder.StateSuffix);
        private static string Hash(Stream stream)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(stream));
        }

        // Executed on the listing worker, or on a single automatically selected file.
        internal static SaveRevision Capture(SaveEntry entry)
        {
            using var input = File.Open(PathOf(entry), FileMode.Open, FileAccess.Read, FileShare.Read);
            // ReadHeaderOf owns its reader. Keep this exact file open for the fingerprint.
            using var reader = new StreamReader(input, Encoding.UTF8, true, 4096, leaveOpen: true);
            if (!SharedRecovery.SameHeader(entry.Header, CampaignSave.ReadHeaderOf(reader)) ||
                entry.RecoveryDigest != SharedCheckpoint.Proof(entry.Folder, entry.Slot))
                throw new IOException(Changed);
            input.Position = 0;
            return new SaveRevision(entry, Hash(input));
        }

        private bool Bound(SaveEntry e) => _folder == e.Folder && _slot == e.Slot &&
            _shared == e.Shared && _recovery == e.RecoveryDigest && _recovery == SharedCheckpoint.Proof(_folder, _slot);

        internal static bool Same(SaveEntry a, SaveEntry b) =>
            a.Revision == null && b.Revision == null ||
            a.Revision != null && b.Revision != null && a.Revision.Bound(a) && b.Revision.Bound(b) &&
            a.Revision._digest == b.Revision._digest;

        internal static bool Current(SaveEntry e)
        {
            try { e.Revision.Check(e, PathOf(e)); return true; }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return false; }
        }

        internal static string Read(SaveEntry e)
        {
            var revision = e.Revision;
            if (revision == null || !revision.Bound(e)) throw new IOException(Changed);
            byte[] data = File.ReadAllBytes(PathOf(e));
            using var stream = new MemoryStream(data, false);
            if (!revision.Bound(e) || Hash(stream) != revision._digest)
                throw new IOException(Changed);
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private void Check(SaveEntry entry, string path)
        {
            if (_recovery != null || !Bound(entry)) throw new IOException(Changed);
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (Hash(file) != _digest) throw new IOException(Changed);
        }

        // The caller holds the store lock. Never unlink the public path after
        // checking it. Claim the file by rename, verify the file actually moved,
        // then publish with a create-only move. A competing creator always wins.
        private static void Commit(string folder, string slot, SaveEntry expected, string state, string meta, Action<string> erase = null)
        {
            string destination = Path.Combine(folder, slot + SaveFolder.StateSuffix);
            string index = Path.Combine(folder, slot + SaveFolder.MetaSuffix);
            string backup = Path.Combine(folder, ".interrupted-" + Guid.NewGuid().ToString("N"));
            string original = backup + SaveFolder.StateSuffix, originalMeta = backup + SaveFolder.MetaSuffix;
            bool claimed = false, movedMeta = false, installedMeta = false;
            if (SharedCheckpoint.Protected(folder, slot) || expected == null && File.Exists(destination)) throw new IOException(Changed);
            try
            {
                if (expected != null)
                {
                    if (expected.Revision == null || expected.Folder != folder || expected.Slot != slot)
                        throw new IOException(Changed);
                    expected.Revision.Check(expected, destination);
                    File.Move(destination, original);
                    claimed = true;
                    expected.Revision.Check(expected, original);
                    if (File.Exists(index))
                    {
                        File.Move(index, originalMeta);
                        movedMeta = true;
                    }
                }
                if (SharedCheckpoint.Protected(folder, slot)) throw new IOException(Changed);
                if (state != null)
                {
                    File.Move(meta, index);
                    installedMeta = true;
                    File.Move(state, destination);
                }
            }
            catch
            {
                // Retain the original under its unique name if another writer
                // already owns this path. Never overwrite that writer's state.
                if (!File.Exists(destination))
                {
                    if (installedMeta && File.Exists(index)) File.Move(index, meta);
                    if (claimed) File.Move(original, destination);
                    if (movedMeta && !File.Exists(index)) File.Move(originalMeta, index);
                }
                throw;
            }
            if (claimed && state == null)
            {
                // This generation is what Delete was asked to remove. A
                // failed removal leaves an explicit, recoverable list entry.
                try { (erase ?? File.Delete)(original); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new IOException("The original remains listed as an interrupted save. Close other programs using it and retry.", ex);
                }
            }
            else if (claimed) SaveFolder.Clean(original);
            if (movedMeta) SaveFolder.Clean(originalMeta);
        }

        internal static void Delete(SaveEntry entry) => Delete(entry, File.Delete);

        internal static void Delete(SaveEntry entry, Action<string> erase) =>
            Commit(entry.Folder, entry.Slot, entry, null, null, erase);

        internal static void Write(string folder, string slot, SaveEntry expected, string text, string meta,
            Action<string, string> write)
        {
            string pending = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".pending");
            string sidecar = pending + ".meta";
            try
            {
                write(pending, text);
                write(sidecar, meta);
                Commit(folder, slot, expected, pending, sidecar);
            }
            finally
            {
                SaveFolder.Clean(pending);
                SaveFolder.Clean(sidecar);
            }
        }
    }
}
