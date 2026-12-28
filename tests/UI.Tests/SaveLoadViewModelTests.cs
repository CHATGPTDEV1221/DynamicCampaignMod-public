using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.State;
using Noesis;

internal static partial class StartSavesViewModelTests
{
    public static void MultiplayerOverwriteCannotSubstituteAnotherSharedSave()
    {
        var store = new Store(Real, NewSim());
        try
        {
            store.Write("Exit", false, Wall.AddDays(-1), "first");
            store.Write("EXIT", false, Wall, "second");
            store.Write("Other", false, Wall, "foreign", edit: h => h.CampaignId = "another.campaign");
            var screen = new Screen { Store = store };
            screen.Open(true, Real);
            var model = screen.Model;
            foreach (var row in model.Rows) row.Entry.Shared = true;
            model.Rows.Single(r => r.Entry.Slot == "first").SelectCommand.Execute(null);
            Assert.True(model.OverwriteVisibility == Visibility.Collapsed && model.Selected.Reason == CampaignSlots.AmbiguousName,
                "duplicate names explain why Overwrite is hidden before a click");
            model.MainCommand.Execute(null);
            model.MainCommand.Execute(null);
            Assert.True(store.Saved == 0 && model.Message == CampaignSlots.AmbiguousName,
                "selecting the older row cannot overwrite the newer save");
            model.SaveName = "exit";
            model.SaveCommand.Execute(null);
            model.SaveCommand.Execute(null);
            Assert.True(store.Saved == 0 && model.Message.Contains("different name"), "typed duplicates are also refused");
            model.Rows.Single(r => r.Entry.Slot == "foreign").SelectCommand.Execute(null);
            Assert.True(model.OverwriteVisibility == Visibility.Collapsed, "a transferred campaign has no overwrite button");
            model.SaveName = "other";
            model.SaveCommand.Execute(null);
            model.SaveCommand.Execute(null);
            Assert.True(store.Saved == 0 && model.Message.Contains("protected"), "typing a foreign name is refused");
            model.SaveName = "Fresh";
            model.SaveCommand.Execute(null);
            screen.Reread();
            Assert.True(store.Saved == 1 && model.Rows.Count == 4, "a different name keeps all three existing files");
        }
        finally { Directory.Delete(store.Folder, true); }
    }

    public static void MultiplayerOverwriteExplainsProtectedNamesakesWithoutChangingSolo()
    {
        var store = new Store(Real, NewSim());
        try
        {
            store.Write("Exit", false, Wall.AddDays(-2), "compatible");
            store.Write("EXIT", false, Wall.AddDays(-1), "protected", edit: h => h.CampaignId = "another.campaign");
            store.Write("Unique", false, Wall, "unique");
            var screen = new Screen { Store = store };
            screen.Open(true, Real);
            var model = screen.Model;
            void Select(string slot) => model.Rows.Single(r => r.Entry.Slot == slot).SelectCommand.Execute(null);
            Select("compatible");
            Assert.True(model.OverwriteVisibility == Visibility.Visible && model.Selected.ReasonVisibility == Visibility.Collapsed,
                "solo keeps its usual overwrite action");

            foreach (var row in model.Rows) row.Entry.Shared = true;
            foreach (string slot in new[] { "protected", "compatible" })
            {
                Select(slot);
                Assert.True(model.OverwriteVisibility == Visibility.Collapsed && model.Selected.ReasonVisibility == Visibility.Visible &&
                    model.Selected.Reason.Contains("different name"), "neither namesake offers an unavailable overwrite");
                model.MainCommand.Execute(null);
                Assert.True(model.MainText == "Overwrite" && model.Message.Contains("protected"), "the hidden action cannot arm");
            }
            model.SaveName = "exit";
            model.SaveCommand.Execute(null);
            model.SaveCommand.Execute(null);
            Assert.True(store.Saved == 0 && model.Message.Contains("protected"), "typing the shared name cannot bypass protection");
            Select("unique");
            Assert.True(model.OverwriteVisibility == Visibility.Visible && model.Selected.ReasonVisibility == Visibility.Collapsed,
                "a unique shared name remains writable");
            model.MainCommand.Execute(null);
            model.MainCommand.Execute(null);
            screen.Reread();
            Assert.True(store.Saved == 1 && model.Rows.Count == 3, "the unique shared save can be overwritten normally");
        }
        finally { Directory.Delete(store.Folder, true); }
    }
}
