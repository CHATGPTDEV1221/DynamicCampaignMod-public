using System;
using System.IO;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The slot comes from the save folder listing, never from the record.
    // A separate file survives mission teardown without changing campaign saves.
    internal static class SharedCheckpoint
    {
        private static string Record(string folder, string slot) => Path.Combine(folder, slot + ".recovery");

        internal static string Warning(SaveEntry entry) =>
            $"Restore the pre-battle campaign from {entry.Header.CampaignTime:yyyy-MM-dd HH:mm}Z? The battle result will be lost. Invite the guest again.";

        internal static bool Protected(string folder, string slot) => File.Exists(Record(folder, slot));

        internal static string Proof(string folder, string slot)
        {
            if (!Protected(folder, slot)) return null;
            try
            {
                var file = new FileInfo(Record(folder, slot));
                if (file.Length <= 64) return File.ReadAllText(file.FullName);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // Keep a damaged record distinct from an ordinary save.
            return "";
        }

        internal static void Protect(SaveEntry entry, string digest, Action<string, string> write)
        {
            if (string.IsNullOrEmpty(digest) || !entry.Header.Autosave || entry.Header.Note != "battle" ||
                MapLayers.Hash(File.ReadAllText(Path.Combine(entry.Folder, entry.Slot + SaveFolder.StateSuffix))) != digest)
                throw new InvalidDataException("The verified pre-battle save changed.");
            write(Record(entry.Folder, entry.Slot), digest);
            if (Proof(entry.Folder, entry.Slot) != digest)
                throw new IOException("Could not verify the recovery record.");
            entry.RecoveryDigest = digest;
        }

        internal static bool Matches(SaveEntry entry, string text) =>
            !string.IsNullOrEmpty(entry.RecoveryDigest) && text != null &&
            Proof(entry.Folder, entry.Slot) == entry.RecoveryDigest && MapLayers.Hash(text) == entry.RecoveryDigest;

        internal static void Release(SaveEntry entry)
        {
            if (string.IsNullOrEmpty(entry?.RecoveryDigest)) return;
            if (Proof(entry.Folder, entry.Slot) == entry.RecoveryDigest &&
                Matches(entry, File.ReadAllText(SaveRevision.PathOf(entry), System.Text.Encoding.UTF8)))
                File.Delete(Record(entry.Folder, entry.Slot));
        }
    }
}
