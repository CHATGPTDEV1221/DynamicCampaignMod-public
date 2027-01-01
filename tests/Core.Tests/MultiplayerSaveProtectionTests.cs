using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSaveProtectionTests
{
    private const string Version = "1.0.5";

    private sealed class Folder : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "dcm-shared-" + Guid.NewGuid().ToString("N"));
        internal readonly CampaignSlots Slots;
        internal readonly CampaignState State = TestWorld.NewSim().State;
        private int _sequence;

        internal Folder()
        {
            Slots = new CampaignSlots(_root, true);
            Directory.CreateDirectory(Slots.Folder);
        }

        public void Dispose() => Directory.Delete(_root, true);

        internal string Write(string slot, string name, bool auto = false, string campaign = null, string version = Version)
        {
            var header = new CampaignSave.Header
            {
                CampaignId = campaign ?? State.Definition.Id, Name = name, Autosave = auto,
                ModVersion = version, PlayerSideId = State.PlayerSideId, CampaignTime = State.Now,
                SavedAt = State.Now.AddSeconds(++_sequence)
            };
            string path = Path.Combine(Slots.Folder, slot + SaveFolder.StateSuffix);
            File.WriteAllText(path, CampaignSave.Write(State, header));
            return path;
        }
    }

    public static void SharedExitAndRotationProtectTransferredCampaigns()
    {
        using var folder = new Folder();
        var slots = folder.Slots;
        var campaign = folder.State.Definition;
        const string name = "Saved on leaving";
        folder.Write("Saved-on-leaving", name, campaign: "another.campaign");
        folder.Write("foreign-day", "Daily", true, "another.campaign");
        folder.Write("local-old", "Daily", true);
        folder.Write("local-new", "Daily", true, campaign.FolderName);
        var entries = slots.All(null, null);
        string target = SaveSlots.Named(name, CampaignSlots.Existing(entries, Version, campaign));
        Assert.True(target == "Saved-on-leaving-2" && slots.CanReplace(target, Version, entries, campaign),
            "exit gets a fresh filename while the transferred save occupies the original");
        Assert.True(!slots.CanReplace("Saved-on-leaving", Version, entries, campaign) &&
            !slots.CanReplace("foreign-day", Version, entries, campaign), "foreign files cannot be replaced or pruned");
        var old = CampaignSlots.Pruned(entries, null, 1, current: Version, definition: campaign);
        Assert.True(old.Single().Slot == "local-old" && slots.CanReplace(old[0].Slot, Version, entries, campaign) &&
            slots.CanReplace("local-new", Version, entries, campaign), "only this campaign rotates, including legacy campaign IDs");
    }

    public static void SharedNamesStayDistinctAfterAReleaseChange()
    {
        using var folder = new Folder();
        var slots = folder.Slots;
        var campaign = folder.State.Definition;
        const string name = "Saved on leaving";
        folder.Write("Saved-on-leaving", name, version: "1.0.6");
        string other = SaveSlots.Named(name, CampaignSlots.Existing(slots.All(null, null), Version, campaign));
        folder.Write(other, name.ToUpperInvariant());
        var entries = slots.All(null, null);
        Assert.True(entries.Count == 2 && !CampaignSlots.Ambiguous(entries, name, Version, campaign) &&
            SaveSlots.Named(name, CampaignSlots.Existing(entries, Version, campaign)) == other,
            "the older build can still use its single compatible exit slot");
        Assert.True(CampaignSlots.Ambiguous(entries, name, "1.0.6", campaign),
            "after upgrading, the same name is no longer enough to choose an overwrite target");
    }

    public static void AmbiguousExitOffersAnActionTheHostCanActuallyTake()
    {
        using var folder = new Folder();
        var state = folder.State;
        var slots = new CampaignSlots(Directory.GetParent(folder.Slots.Folder).FullName, true,
            CampaignSlots.EnsureRun(state));
        foreach (string slot in new[] { "first", "second" })
        {
            var header = new CampaignSave.Header { CampaignId = state.Definition.Id, Name = CampaignSlots.ExitName,
                ModVersion = Version, Note = CampaignSlots.ExitNote, SavedAt = state.Now, CampaignTime = state.Now,
                PlayerSideId = state.PlayerSideId };
            File.WriteAllText(Path.Combine(slots.Folder, slot + SaveFolder.StateSuffix), CampaignSave.Write(state, header));
        }
        var all = slots.All(null, null);
        string error = null;
        try { slots.Choose(all, state.Definition, Version, CampaignSlots.ExitName, true, null, out _); }
        catch (IOException e) { error = e.Message; }
        Assert.True(error?.Contains("named save") == true && all.Count == 2, "explain how to leave without replacing either exit");
        slots.Choose(all, state.Definition, Version, "Reserve", false, null, out var replaced);
        Assert.True(replaced == null && slots.All(null, null).Count == 2, "a distinct manual backup remains possible");
    }

    public static void SharedHeadersSurviveCacheFailureAndReplacementIsRechecked()
    {
        using var folder = new Folder();
        var slots = folder.Slots;
        var campaign = folder.State.Definition;
        string state = folder.Write("A-B", "A B");
        string original = File.ReadAllText(state);
        var entries = slots.All((_, _) => throw new IOException("Cache unavailable"), null);
        Assert.True(entries.Count == 1 && SaveSlots.Named("A_B", CampaignSlots.Existing(entries, Version, campaign)) == "A-B-2",
            "an unwritable cache cannot hide a valid save whose name uses the same filename");
        var cached = new CampaignSave.Header { CampaignId = campaign.Id, Name = "Daily", Autosave = true };
        string meta = Path.Combine(slots.Folder, "A-B" + SaveFolder.MetaSuffix);
        File.WriteAllText(meta, CampaignSave.WriteHeader(cached));
        File.SetLastWriteTimeUtc(meta, File.GetLastWriteTimeUtc(state).AddMinutes(1));
        var refreshed = slots.All(File.WriteAllText, null);
        Assert.True(refreshed.Single().Header.Name == "A B" &&
            CampaignSlots.Pruned(refreshed, null, 0, current: Version, definition: campaign).Count == 0 &&
            File.ReadAllText(state) == original, "a stale cache cannot turn a named save into an autosave");
        folder.Write("A-B", "Different save");
        folder.Write("unlisted", "Another save");
        Assert.True(!slots.CanReplace("A-B", Version, entries, campaign) &&
            !slots.CanReplace("unlisted", Version, entries, campaign), "changed and unlisted files cannot be overwritten");
    }
}
