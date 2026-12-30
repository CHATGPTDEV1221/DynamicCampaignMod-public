using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Saves;

internal static partial class StartSavesViewModelTests
{
    private sealed class CheckedStore : ISaveStore
    {
        internal readonly CampaignSlots Slots;
        public int Lists, Successes;
        public CheckedStore(string root, string run) => Slots = new CampaignSlots(root, true, run);
        public Task<List<SaveEntry>> List()
        {
            Lists++;
            return Task.FromResult(Slots.Ordinary(null, null));
        }
        private string Act(Action act)
        {
            try { act(); Successes++; return null; }
            catch (IOException) { return SaveRevision.Changed; }
        }
        public string Save(string name, SaveEntry expected) => Act(() =>
        {
            if (expected == null) throw new InvalidOperationException("overwrite lost its selection");
            SaveRevision.Read(expected);
        });
        public string Delete(SaveEntry entry) => Act(() => SaveRevision.Delete(entry));
        public string Load(SaveEntry entry) => Act(() => SaveRevision.Read(entry));
    }

    public static void MultiplayerStaleButtonsRelistBeforeRetrying()
    {
        foreach (string action in new[] { "overwrite", "typed", "load", "delete" })
        {
            var sim = NewSim();
            var world = sim.State;
            var root = Path.Combine(Path.GetTempPath(), "selection-" + Guid.NewGuid().ToString("N"));
            var store = new CheckedStore(root, CampaignSlots.EnsureRun(world));
            Directory.CreateDirectory(store.Slots.Folder);
            try
            {
                var h = new CampaignSave.Header { CampaignId = Real.Id, PlayerSideId = world.PlayerSideId,
                    Name = "Campaign", CampaignTime = world.Now, SavedAt = Wall };
                string path = Path.Combine(store.Slots.Folder, "Campaign.json");
                File.WriteAllText(path, CampaignSave.Write(world, h));
                var model = new SaveLoadViewModel(action is "typed" or "overwrite", Real, store, new Chart(),
                    () => world.Now, () => Wall, () => { }, null);
                model.Refresh();
                model.Rows.Single().SelectCommand.Execute(null);
                model.SaveName = h.Name;
                var cmd = action == "typed" ? model.SaveCommand : action == "delete" ? model.DeleteCommand : model.MainCommand;
                if (action != "load") cmd.Execute(null);
                world.Points[world.PlayerSideId]++;
                string replacement = CampaignSave.Write(world, h);
                File.WriteAllText(path, replacement);
                cmd.Execute(null);
                Assert.True(store.Successes == 0 && store.Lists == 2 && File.ReadAllText(path) == replacement,
                    action + " refuses and relists");
                model.Refresh();
                model.Rows.Single().SelectCommand.Execute(null);
                cmd.Execute(null);
                if (action != "load")
                {
                    Assert.True(store.Successes == 0, "stale confirmation cleared");
                    cmd.Execute(null);
                }
                Assert.True(store.Successes == 1, "fresh choice succeeds");
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
