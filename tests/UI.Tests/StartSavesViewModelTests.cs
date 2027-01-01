using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Saves;
using DynamicCampaignMod.UI.Start;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q4.3) The start screen and Save/Load, their real view models over the four real campaigns
// and real save files in a temporary folder: real saves of a running campaign, an old-format one (the golden save of 0.21.1), a corrupt one, one of a
// newer format, one of another campaign. Every button through its command, close and reopen, the texts exact, each input alone; idle ticks make
// nothing; many saves opened; each view parsed and laid out by the game's Noesis at its real sizes, with every binding read against its type.
internal static partial class StartSavesViewModelTests
{
    private static readonly DateTime Wall = new DateTime(2026, 11, 5, 14, 20, 0, DateTimeKind.Local);

    // The real folder reader and the real format; the game's writer is the campaign's (Game/Session/Saves), its Write and meta files done here as it does.
    private sealed class Store : ISaveStore
    {
        public readonly string Folder;
        private readonly CampaignDefinition _definition;
        public CampaignSim Sim;
        public int Listed, Saved, Deleted;
        public bool HostScan;
        public string Refuse;
        public string LoadedName;
        public DateTime SavedAt = Wall;

        public Store(CampaignDefinition definition, CampaignSim sim)
        {
            _definition = definition;
            Sim = sim;
            Folder = Path.Combine(Path.GetTempPath(), "dcm-saves-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Folder);
        }

        public Task<List<SaveEntry>> List()
        {
            Listed++;
            if (HostScan) return Task.Run(() => new CampaignSlots(Folder, false).ForHosting(null));
            return Task.Run(() => SaveFolder.List(Folder, File.WriteAllText, m => DynamicCampaignMod.Plugin.Log.LogWarning(m)));
        }

        public string Save(string name, SaveEntry expected = null)
        {
            if (Refuse != null)
                return Refuse;
            if (name.Length == 0)
                return "Give the save a name.";
            Saved++;
            Write(name, autosave: false);
            return null;
        }

        public void Write(string name, bool autosave, DateTime? at = null, string slot = null, int format = CampaignSave.FormatVersion, Action<CampaignSave.Header> edit = null)
        {
            CampaignState state = Sim.State;
            var header = new CampaignSave.Header
            {
                Format = format,
                ModVersion = "1.0", CampaignId = _definition.Id, CampaignName = _definition.name, Name = name, SavedAt = at ?? SavedAt, CampaignTime = state.Now,
                PlayerSideId = state.PlayerSideId, Rank = PlayerCommander.RankName(state), Points = state.PointsOf(state.PlayerSideId), Renown = state.RenownOf(state.PlayerSideId), Autosave = autosave,
            };
            SaveList.Fill(header, state);
            edit?.Invoke(header);
            slot = slot ?? SaveSlots.Named(name, ExistingSlots());
            File.WriteAllText(Path.Combine(Folder, slot + SaveFolder.StateSuffix), CampaignSave.Write(state, header));
            File.WriteAllText(Path.Combine(Folder, slot + SaveFolder.MetaSuffix), CampaignSave.WriteHeader(header));
        }

        private List<SaveSlots.Existing> ExistingSlots() => SaveFolder.List(Folder, File.WriteAllText, _ => { })
            .Select(e => new SaveSlots.Existing { Slot = e.Slot, Name = e.Header.Name, Autosave = e.Header.Autosave }).ToList();

        // As Saves.Load: the state file read, refused or not.
        public string Load(SaveEntry entry)
        {
            string json = File.ReadAllText(Path.Combine(entry.Folder, entry.Slot + SaveFolder.StateSuffix));
            CampaignState state = CampaignSave.Read(json, _definition, out _, out string refused);
            if (state == null)
                return $"'{entry.Header.Name}' can't be loaded: {refused}.";
            LoadedName = entry.Header.Name;
            return null;
        }

        public string Delete(SaveEntry entry)
        {
            Deleted++;
            File.Delete(Path.Combine(entry.Folder, entry.Slot + SaveFolder.StateSuffix));
            File.Delete(Path.Combine(entry.Folder, entry.Slot + SaveFolder.MetaSuffix));
            return null;
        }
    }

    private sealed class Chart : ITheatreChart
    {
        public ImageSource Shown;
        public ImageSource Picture => Shown;
    }

    private sealed class Pictures : IStartPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Insignias = new List<string>();
        public readonly List<string> Profiles = new List<string>();
        public int Ribbons;
        public int Lookups;
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("CG", "Cruiser", "Ticonderoga");

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            Profiles.Add(unitIni);
            return _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == "Iceland" ? null : _image;
        }

        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }

        public ImageSource Insignia(string path)
        {
            Insignias.Add(path);
            return path == null ? null : _image;
        }

        public readonly List<string> Faces = new List<string>();

        public ImageSource Portrait(string file)
        {
            Faces.Add(file);
            return _image;
        }

        public ImageSource Ribbon(AwardBook book, AwardDefinition award)
        {
            Ribbons++;
            return _image;
        }
    }

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();
    private static CampaignDefinition Campaign(string id) => Definitions.TryGetValue(id, out CampaignDefinition d) ? d : Definitions[id] = CampaignDefinition.Load(TestPaths.Campaign(id));
    private static CampaignDefinition Real => Campaign("east_asia_1985");
    private static NavGrid _nav;
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(StartOptions options = null)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, options ?? new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Same(string actual, string expected, string what) => Assert.True(actual == expected, $"{what}: \"{actual}\", not \"{expected}\"");

    // A refreshed view model, the list read.
    private static void Listed(Action refresh, Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < 10000)
        {
            refresh();
            System.Threading.Thread.Sleep(1);
        }
        Assert.True(done(), "(the list was read)");
    }

    private sealed class Screen
    {
        public Store Store;
        public Chart Chart = new Chart();
        public SaveLoadViewModel Model;
        public DateTime Now = Wall;
        public int Closes;
        public (double Width, double Height) Room = (2000, 2000);
        public Func<(double Width, double Height)> RoomOf;
        public CampaignSave.Header Playing;

        public void Open(bool saving, CampaignDefinition definition, DateTime? campaignNow = null)
        {
            DateTime at = campaignNow ?? Store.Sim.State.Now;
            Model = new SaveLoadViewModel(saving, definition, Store, Chart, () => at, () => Now, () => Closes++, RoomOf, Playing == null ? null : () => Playing);
            Settle();
        }

        public void Settle()
        {
            Listed(Model.Refresh, () => Model.Empty.Length > 0 || Model.Rows.Count > 0 || Model.MessageVisibility == Visibility.Visible);
            for (int i = 0; i < 3 && Pending; i++)
                Model.Refresh();
        }

        // (A save or a delete asks for the list again: its result taken.)
        private bool Pending => typeof(SaveLoadViewModel).GetField("_listing", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(Model) != null;

        public void Reread()
        {
            Listed(Model.Refresh, () => !Pending);
        }
    }

    private static Screen WithSaves(out CampaignSim sim)
    {
        sim = NewSim();
        var store = new Store(Real, sim);
        store.Write("Before Okinawa", autosave: false, Wall.AddHours(-2));
        sim.State.Now = sim.State.Now.AddDays(3).AddHours(4);
        store.Write("Autosave before the battle off Tsushima, 8 May 1985 04:00Z", autosave: true, Wall, "auto1");
        store.Write("Hold the line", autosave: false, Wall.AddDays(-3));
        store.Write("Last year", autosave: false, Wall.AddYears(-1));
        return new Screen { Store = store };
    }

    private static string Names(SaveLoadViewModel model) => string.Join(" | ", model.Rows.Select(r => r.Name));

    // ((Rework G) A Career save's row: its points alone.)
    public static void ACareerSavesRowHasNoRenown()
    {
        CampaignSim sim = NewSim();
        sim.State.Mode = CampaignMode.Career;
        sim.State.Points[sim.State.PlayerSideId] = 1240;
        sim.State.Renown[sim.State.PlayerSideId] = 300;
        var store = new Store(Real, sim);
        store.Write("His career", autosave: false, Wall);
        var s = new Screen { Store = store };
        s.Open(saving: false, Real);
        Same(s.Model.Selected.Points, "1,240", "the points alone");
        NothingLogged("a Career save's row");
    }

    // The list as it opens: newest first, one line each, the newest selected and told in full; every button; the window closed and opened again.
    public static void LoadOverRealSaves()
    {
        Screen s = WithSaves(out CampaignSim sim);
        s.Open(saving: false, Real);
        SaveLoadViewModel m = s.Model;
        Same(Names(m), "Autosave · before the battle off Tsushima, 8 May 1985 04:00Z | Before Okinawa | Hold the line | Last year", "the rows, newest first");
        string campaign = CampaignDefinition.WithoutPrefix(Real.name);
        string rank = PlayerCommander.RankName(sim.State);
        string points = sim.State.PointsOf(sim.State.PlayerSideId).ToString("N0");
        int day = (int)Math.Floor((sim.State.Now - Real.start).TotalDays) + 1;
        // ((1.0.1 save-profiles) Without the campaign's name, which the context and the run's header give.)
        Same(m.Rows[0].Line, $"day {day} · {rank} · {points} points", "the row's line");
        Same(m.Rows[1].Line, $"day {day - 3} · {rank} · {points} points", "another's day, from its own time");
        Same(m.Rows[0].When, "today 14:20", "today");
        Same(m.Rows[2].When, "2 Nov 14:20", "this year");
        Same(m.Rows[3].When, "5 Nov 2025 14:20", "another year");
        Assert.True(m.Rows[0].Selected && !m.Rows[1].Selected && ReferenceEquals(m.Selected, m.Rows[0]), "the newest selected");
        Same(m.Selected.Campaign, campaign, "the detail's campaign");
        Same(m.Selected.Day, $"{day} · {TimeText.Dated(sim.State.Now)}", "the detail's day");
        Same(m.Selected.Command, $"{PlayerCommander.Title(sim.State)}", "the detail's command");
        Same(m.Selected.Will, $"ours {WarWill.Shown(WarWill.Of(sim.State, "blue"))} · theirs {WarWill.Shown(WarWill.Of(sim.State, "red"))}", "the war will");
        Assert.True(m.Selected.WillVisibility == Visibility.Visible, "shown");
        Same(m.Selected.Points, $"{points} · renown {sim.State.RenownOf("blue"):N0}", "points and renown");
        Same(m.Selected.Saved, "today 14:20 · mod 1.0", "saved, the mod");
        Same(m.Context, $"{campaign} · 4 saves", "the context");
        Same(m.Intro, "Load a saved campaign. What happened in the campaign running now since it was last saved is lost.", "the (i)");
        Same(m.MainText, "LOAD", "the main button");
        Assert.True(m.LoadVisibility == Visibility.Visible && m.OverwriteVisibility == Visibility.Collapsed && m.SaveVisibility == Visibility.Collapsed, "no saving here");
        Assert.True(m.Empty.Length == 0 && m.EmptyVisibility == Visibility.Collapsed && m.DetailVisibility == Visibility.Visible, "not empty");
        Assert.True(s.Store.Listed == 1, $"read once on opening ({s.Store.Listed})");

        // Select another: the detail follows; Delete asks, then a click elsewhere forgets it.
        m.Rows[1].SelectCommand.Execute(null);
        Same(m.Selected.Name, "Before Okinawa", "selected");
        Assert.True(!m.Rows[0].Selected && m.Rows[1].Selected, "one selected");
        m.DeleteCommand.Execute(null);
        Same(m.DeleteText, "Sure?", "Delete asks");
        Assert.True(s.Store.Deleted == 0, "not yet");
        m.Rows[2].SelectCommand.Execute(null);
        Same(m.DeleteText, "Delete", "another selected, it is forgotten");
        m.DeleteCommand.Execute(null);
        m.DeleteCommand.Execute(null);
        Assert.True(s.Store.Deleted == 1, "deleted on the second press");
        Same(m.Message, "'Hold the line' deleted.", "said");
        s.Reread();
        Same(Names(m), "Autosave · before the battle off Tsushima, 8 May 1985 04:00Z | Before Okinawa | Last year", "gone");
        Same(m.Selected.Name, m.Rows[0].Name, "the newest selected after it");
        Same(m.Context, $"{campaign} · 3 saves", "the count follows");

        // LOAD: closes when it loads, stays with why when it can't.
        m.Rows[1].SelectCommand.Execute(null);
        m.MainCommand.Execute(null);
        Assert.True(s.Store.LoadedName == "Before Okinawa" && s.Closes == 1, $"loaded and closed ({s.Store.LoadedName}, {s.Closes})");

        // Close and reopen: read afresh, selected the newest again.
        s.Open(saving: false, Real);
        Assert.True(s.Store.Listed == 3 && s.Model.Rows.Count == 3 && s.Model.Rows[0].Selected, "reopened");
        NothingLogged("Load");
    }

    // Newest first by when they were saved, whatever the files are called.
    public static void TheNewestFirstNotByName()
    {
        var store = new Store(Real, NewSim());
        store.Write("Alpha", autosave: false, Wall.AddDays(-5));
        store.Write("Bravo", autosave: false, Wall.AddDays(-1));
        store.Write("Charlie", autosave: false, Wall.AddDays(-3));
        var s = new Screen { Store = store };
        s.Open(saving: false, Real);
        Same(Names(s.Model), "Bravo | Charlie | Alpha", "by date");
        Same(s.Model.Selected.Name, "Bravo", "the newest selected");
        NothingLogged("the order");
    }

    // Saving: the default name dated when saved, the name asked twice, Overwrite twice and never an autosave, an empty name refused.
    public static void MultiplayerOverwriteAndDeleteNeverConfirmEachOther()
    {
        Screen s = WithSaves(out CampaignSim sim);
        try
        {
            s.Open(saving: true, Real);
            var m = s.Model;
            m.Rows[1].SelectCommand.Execute(null);
            m.MainCommand.Execute(null);
            m.DeleteCommand.Execute(null);
            Assert.True(m.MainText == "Overwrite" && m.DeleteText == "Sure?", "delete disarms overwrite");
            m.MainCommand.Execute(null);
            Assert.True(m.MainText == "Sure?" && m.DeleteText == "Delete", "overwrite disarms delete");
            m.SaveName = "Before Okinawa";
            m.SaveCommand.Execute(null);
            m.Rows[0].SelectCommand.Execute(null);
            m.SaveCommand.Execute(null);
            Assert.True(s.Store.Saved == 0 && s.Store.Deleted == 0 && m.Message.Contains("press SAVE again"),
                "a changed selection cannot confirm the earlier typed overwrite");
        }
        finally { Directory.Delete(s.Store.Folder, true); }
    }

    public static void SaveOverRealSaves()
    {
        Screen s = WithSaves(out CampaignSim sim);
        s.Open(saving: true, Real);
        SaveLoadViewModel m = s.Model;
        Assert.True(m.SaveVisibility == Visibility.Visible && m.LoadVisibility == Visibility.Collapsed, "the name and SAVE");
        Same(m.Intro, "Save the campaign as it is now. It is also saved by itself as often as Options, Saves and log says, and before and after every battle (the last three autosaves kept).", "the (i)");
        Same(m.SaveName, $"{Real.name}, {TimeText.Dated(sim.State.Now)}", "the default name");
        Assert.True(m.OverwriteVisibility == Visibility.Collapsed, "an autosave isn't written over");
        m.MainCommand.Execute(null);
        m.MainCommand.Execute(null);
        Assert.True(s.Store.Saved == 0, "not by the command either");

        m.Rows[1].SelectCommand.Execute(null);
        Same(m.Selected.Name, "Before Okinawa", "a named save");
        Assert.True(m.OverwriteVisibility == Visibility.Visible, "Overwrite");
        Same(m.MainText, "Overwrite", "its word");
        m.MainCommand.Execute(null);
        Same(m.MainText, "Sure?", "asked");
        Assert.True(s.Store.Saved == 0, "not yet");
        m.MainCommand.Execute(null);
        Assert.True(s.Store.Saved == 1, "saved over");
        Same(m.Message, "Saved as 'Before Okinawa'.", "said");
        Same(m.MainText, "Overwrite", "asked again next time");
        s.Reread();

        m.SaveName = "Before Okinawa";
        m.SaveCommand.Execute(null);
        Same(m.Message, "A save named 'Before Okinawa' exists: press SAVE again to replace it.", "a used name asks");
        Assert.True(s.Store.Saved == 1, "not yet");
        m.SaveCommand.Execute(null);
        Assert.True(s.Store.Saved == 2, "replaced");
        s.Reread();

        // Changing the name forgets the question.
        m.SaveCommand.Execute(null);
        m.SaveName = "before okinawa";
        m.SaveCommand.Execute(null);
        Same(m.Message, "A save named 'before okinawa' exists: press SAVE again to replace it.", "asks again, whatever the case");
        m.SaveName = "   ";
        m.SaveCommand.Execute(null);
        Same(m.Message, "Give the save a name.", "an empty name refused");
        s.Store.Refuse = "The campaign could not be saved: disk full";
        m.SaveName = "New one";
        m.SaveCommand.Execute(null);
        Same(m.Message, "The campaign could not be saved: disk full", "why not");
        s.Store.Refuse = null;
        s.Reread();
        m.SaveCommand.Execute(null);
        s.Reread();
        Same(m.Message, "Saved as 'New one'.", "saved");
        Assert.True(m.Rows.Any(r => r.Name == "New one"), "listed");
        NothingLogged("Save");
    }

    // A save list opened with SAVE pressed before it is read still asks about a used name.
    public static void SavingWaitsForTheList()
    {
        Screen s = WithSaves(out CampaignSim sim);
        var model = new SaveLoadViewModel(true, Real, s.Store, s.Chart, () => sim.State.Now, () => s.Now, () => { }, null);
        model.SaveName = "Before Okinawa";
        model.SaveCommand.Execute(null);
        Same(model.Message, "A save named 'Before Okinawa' exists: press SAVE again to replace it.", "the list known first");
        Assert.True(s.Store.Saved == 0, "not replaced unasked");
        NothingLogged("SAVE at once");
    }

    // Real awkward files: a save of 0.21.1 (format 1, its header as 0.21.1 wrote it: no commander, war will nor marks), a corrupt file, a newer
    // format, a save of another campaign, a state with no small file. The list holds what it can read; what can't be loaded says why, and the
    // view stays. ((Rework P1) The old save was the golden save of 0.21.1, which went with the migrations; its header is written as that
    // save's was. ((1.0.1 oldSavesGrey) It is greyed, says "0.25 save, can't be loaded", and offers Delete only: LOAD off.)
    public static void OldCorruptAndForeignSaves()
    {
        CampaignDefinition definition = TestWorld.Campaign;
        CampaignSim sim = NewSim();
        var store = new Store(definition, sim);
        var header = new CampaignSave.Header
        {
            Format = 1, ModVersion = "0.21.1", CampaignId = definition.Id, CampaignName = definition.name, Name = "Golden 0.21.1",
            SavedAt = new DateTime(2026, 10, 2, 12, 0, 0), CampaignTime = new DateTime(1985, 6, 2, 0, 0, 0, DateTimeKind.Utc), PlayerSideId = "blue",
        };
        string golden = CampaignSave.Write(sim.State, header);
        Assert.True(golden.Contains("\"Format\":1,"), "(written as format 1)");
        File.WriteAllText(Path.Combine(store.Folder, "golden.json"), golden);
        File.WriteAllText(Path.Combine(store.Folder, "corrupt.json"), "{ \"Header\": { \"Name\": ");
        File.WriteAllText(Path.Combine(store.Folder, "newer.json"), golden.Replace("\"Format\":1", "\"Format\":99"));
        // (Another campaign's in today's format: refused as another campaign's, not as 0.25's.)
        string foreign = Regex.Replace(golden.Replace("\"Format\":1,", "\"Format\":6,"), "\"CampaignId\":\"[^\"]*\"", "\"CampaignId\":\"somewhere_else\"");
        foreign = Regex.Replace(foreign, "\"CampaignName\":\"[^\"]*\"", "\"CampaignName\":\"Somewhere Else\"");
        File.WriteAllText(Path.Combine(store.Folder, "foreign.json"), foreign);
        var s = new Screen { Store = store };
        s.Open(saving: false, definition, definition.start);
        SaveLoadViewModel m = s.Model;
        Assert.True(m.Rows.Count == 3, $"what can be read is listed ({Names(m)})");
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 1 && DynamicCampaignMod.Plugin.Problems[0].Contains("Save corrupt not listed"), $"the corrupt one logged ({string.Join(" | ", DynamicCampaignMod.Plugin.Problems)})");
            DynamicCampaignMod.Plugin.Problems.Clear();
        }
        Assert.True(File.Exists(Path.Combine(store.Folder, "golden" + SaveFolder.MetaSuffix)), "its small file made again from the save");

        SaveRow Row(string slot) => m.Rows.First(r => r.Entry.Slot == slot);
        SaveRow old = Row("golden");
        Same(old.Name, "Golden 0.21.1", "the old save's name");
        Same(old.Command, old.Entry.Header.Rank, "an old save's command: its rank");
        Assert.True(old.Will == null && old.WillVisibility == Visibility.Collapsed, "no war will told");
        Assert.True(old.Line.StartsWith("0.25 save, can't be loaded · ") && old.Saved.Contains("mod 0.21.1"), $"said old, its version ({old.Line}, {old.Saved})");
        Assert.True(old.Entry.Header.Marks == null && old.OursMarks != null && old.GroupMarks != null, "no marks: an empty path, no failure");
        Assert.True(old.Crop != null, "the middle of the theatre");
        Assert.True(old.RowOpacity < 1 && old.ReasonVisibility == Visibility.Visible && old.Reason == "Saved by DCM 0.25: this version can't load it. Delete it, or keep it for 0.25.",
                    $"greyed, why ({old.RowOpacity}, {old.Reason})");
        old.SelectCommand.Execute(null);
        Assert.True(!m.CanLoad && m.OverwriteVisibility == Visibility.Collapsed, "LOAD off");
        m.MainCommand.Execute(null);
        Assert.True(string.IsNullOrEmpty(m.Message) && store.LoadedName == null && s.Closes == 0 && m.Rows.Count == 3, $"nothing loaded, the list stays ({m.Message})");

        Row("newer").SelectCommand.Execute(null);
        m.MainCommand.Execute(null);
        Same(m.Message, "'Golden 0.21.1' can't be loaded: the save was written by a newer version of the mod (0.21.1).", "a newer format refused");
        Assert.True(s.Closes == 0 && m.Rows.Count == 3, "the list stays");
        Row("foreign").SelectCommand.Execute(null);
        m.MainCommand.Execute(null);
        Same(m.Message, "'Golden 0.21.1' can't be loaded: the save is of another campaign (Somewhere Else).", "another campaign's refused");
        // ((Audit L22) The start screen's All saves: a load refused later, under the game's load screen, said on the page as it comes back.)
        m.Refused("'Golden 0.21.1' can't be loaded: the unit x isn't in this game.");
        Assert.True(m.Message == "'Golden 0.21.1' can't be loaded: the unit x isn't in this game." && m.MessageVisibility == Visibility.Visible && s.Closes == 0,
                    $"a later refusal said ({m.Message})");
        SaveRow other = Row("foreign");
        Same(other.Campaign, "Somewhere Else", "another campaign's own name");
        Assert.True(other.Line.StartsWith("Somewhere Else · ") && !other.Line.Contains(" day ") && !other.Day.Contains("·"), $"no day of ours ({other.Line}; {other.Day})");
        s.Chart.Shown = new BitmapImage();
        m.Refresh();
        Assert.True(other.Chart == null && old.Chart == null && ReferenceEquals(Row("newer").Chart, s.Chart.Shown), "not on our chart, nor a 0.25 save");
        Assert.True(Row("newer").RowOpacity == 1 && Row("newer").ReasonVisibility == Visibility.Collapsed && other.RowOpacity == 1, "the others not greyed");
        NothingLogged("the awkward saves");
    }

    // The list's reading failing is said; an empty folder says so.
    public static void NoSavesAndAFailedList()
    {
        var store = new Store(Real, NewSim());
        var s = new Screen { Store = store };
        s.Open(saving: false, Real);
        SaveLoadViewModel m = s.Model;
        Same(m.Empty, "No saves yet.", "empty");
        Assert.True(m.EmptyVisibility == Visibility.Visible && m.DetailVisibility == Visibility.Collapsed && m.Selected == null, "nothing to show");
        m.MainCommand.Execute(null);
        m.DeleteCommand.Execute(null);
        Assert.True(store.Deleted == 0 && s.Closes == 0, "nothing to act on");
        Directory.Delete(store.Folder, true);
        s.Open(saving: false, Real);
        Same(s.Model.Empty, "No saves yet.", "no folder");
        NothingLogged("no saves");

        var broken = new BrokenStore();
        var model = new SaveLoadViewModel(false, Real, broken, null, () => Real.start, () => Wall, () => { }, null);
        Listed(model.Refresh, () => model.MessageVisibility == Visibility.Visible);
        Same(model.Message, "The saves could not be listed: the disk is gone", "said");
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 1 && DynamicCampaignMod.Plugin.Problems[0].Contains("Listing the saves"), "and logged");
            DynamicCampaignMod.Plugin.Problems.Clear();
        }
        // (A store that throws on load: the old start screen's catch kept.)
        broken.Rows = 1;
        var thrower = new SaveLoadViewModel(false, Real, broken, null, () => Real.start, () => Wall, () => { }, null);
        Listed(thrower.Refresh, () => thrower.Rows.Count > 0);
        thrower.MainCommand.Execute(null);
        Same(thrower.Message, "The save could not be loaded: unreadable", "a throw is said");
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
    }

    private sealed class BrokenStore : ISaveStore
    {
        public int Rows;
        public Task<List<SaveEntry>> List() => Rows == 0 ? Task.FromException<List<SaveEntry>>(new IOException("the disk is gone"))
            : Task.FromResult(new List<SaveEntry> { new SaveEntry { Slot = "x", Header = new CampaignSave.Header { Name = "x", Rank = "Captain", SavedAt = Wall, CampaignTime = Real.start } } });
        public string Save(string name, SaveEntry expected = null) => null;
        public string Load(SaveEntry entry) => throw new IOException("unreadable");
        public string Delete(SaveEntry entry) => null;
    }

    // Each input alone moves what it should, nothing else; idle ticks make nothing and read nothing.
    public static void EachInputAloneAndIdleTicks()
    {
        Screen s = WithSaves(out CampaignSim sim);
        s.Room = (1000, 600);
        s.RoomOf = () => s.Room;
        s.Open(saving: false, Real);
        SaveLoadViewModel m = s.Model;
        Assert.True(m.ViewWidth == 1000 && m.ViewHeight == 600, $"the room ({m.ViewWidth} x {m.ViewHeight})");
        long Idle(string when)
        {
            int listed = s.Store.Listed;
            m.Refresh();
            m.Refresh();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 16; i++)
                m.Refresh();
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
            Assert.True(s.Store.Listed == listed, $"{when}: the folder read again");
            return bytes;
        }
        Idle("opened");

        // The chart arrives: on every row, nothing else.
        Assert.True(m.Rows.All(r => r.Chart == null), "no chart yet");
        string before = m.Rows[0].When;
        s.Chart.Shown = new BitmapImage();
        m.Refresh();
        Assert.True(m.Rows.All(r => ReferenceEquals(r.Chart, s.Chart.Shown)), "the chart on every row");
        Same(m.Rows[0].When, before, "nothing else moved");
        Idle("the chart shown");

        // The room alone.
        s.Room = (1600, 1000);
        m.Refresh();
        Assert.True(m.ViewWidth == SaveLoadViewModel.MostWidth && m.ViewHeight == SaveLoadViewModel.MostHeight, $"at most the largest ({m.ViewWidth} x {m.ViewHeight})");
        Same(m.Rows[0].When, before, "the room moved nothing else");
        Idle("resized");

        // The day alone: today becomes a date, the folder not read.
        int listed = s.Store.Listed;
        s.Now = Wall.AddDays(1);
        m.Refresh();
        Same(m.Rows[0].When, "5 Nov 14:20", "past midnight");
        Same(m.Selected.Saved, "5 Nov 14:20 · mod 1.0", "the detail too");
        Assert.True(s.Store.Listed == listed, "no reading for it");
        Idle("the next day");
        NothingLogged("each input");
    }

    // The marks: real positions on the chart; a group moved changes its save's alone; the fog: no enemy ship; a row's crop stays inside the chart.
    public static void AThumbnailShowsThatDay()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        StartMap.Frame frame = SaveChart.FrameOf(Real.bounds);
        TaskForce group = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && !t.AtSea);
        Assert.True(sim.Orders.Sortie(group, force: true) == null, "a group sails");
        TaskForce enemy = state.TaskForces.First(t => t.SideId == "red" && t.Convoy == null);
        SaveMarks marks = SaveChart.Marks(state);
        int ours = Real.bases.Count(b => state.OwnerOf(b.id) == "blue"), theirs = Real.bases.Count(b => state.OwnerOf(b.id) != null && state.OwnerOf(b.id) != "blue");
        Assert.True(marks.Ours.Length == ours * 2 && marks.Theirs.Length == theirs * 2, $"every base by its holder ({marks.Ours.Length}, {ours})");
        int groups = state.TaskForces.Count(t => t.SideId == "blue" && t.AtSea && t.Convoy == null);
        Assert.True(groups > 0 && marks.Groups.Length == groups * 2, $"our groups at sea ({marks.Groups.Length / 2} of {groups})");
        // A convoy at sea isn't a group of ours on the chart.
        TaskForce convoy = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && !t.AtSea);
        Assert.True(sim.Orders.Sortie(convoy, force: true) == null, "another sails");
        Assert.True(SaveChart.Marks(state).Groups.Length == marks.Groups.Length + 2, "marked at first");
        convoy.Convoy = new Convoy();
        Assert.True(SaveChart.Marks(state).Groups.Length == marks.Groups.Length, "a convoy isn't");
        convoy.Convoy = null;
        convoy.PortId = group.PortId ?? Real.bases.First(b => state.OwnerOf(b.id) == "blue").id;
        // (The enemy's ships aren't among them, wherever they are.)
        enemy.Position = new GeoPoint(10, 130);
        Assert.True(string.Join(",", SaveChart.Marks(state).Groups) == string.Join(",", marks.Groups), "the enemy's moves show nowhere");
        // A base changing hands moves one mark.
        BaseDefinition taken = Real.bases.First(b => state.OwnerOf(b.id) == "blue");
        state.BaseOwner[taken.id] = "red";
        SaveMarks after = SaveChart.Marks(state);
        Assert.True(after.Ours.Length == marks.Ours.Length - 2 && after.Theirs.Length == marks.Theirs.Length + 2, "the base among theirs");
        state.BaseOwner[taken.id] = "blue";

        // The focus: our groups' middle, moving with them.
        Assert.True(marks.HasFocus, "a focus");
        GeoPoint where = group.Position;
        group.Position = new GeoPoint(where.Lat + 5, where.Lon + 5);
        SaveMarks moved = SaveChart.Marks(state);
        Assert.True(moved.FocusLat != marks.FocusLat && moved.FocusLon != marks.FocusLon, "the focus follows them");
        group.Position = where;

        // Text as it is drawn: each mark a figure; a base inside the chart.
        string data = SaveChart.BaseData(frame, marks.Ours);
        Assert.True(Regex.Matches(data, "M ").Count == ours && !data.Contains("NaN"), $"a square a base ({Regex.Matches(data, "M ").Count} of {ours})");
        Assert.True(Regex.Matches(SaveChart.GroupData(frame, marks.Groups), "M ").Count == groups, "a diamond a group");
        Assert.True(SaveChart.BaseData(frame, null).Length == 0 && SaveChart.GroupData(frame, new int[0]).Length == 0, "none, nothing");
        (double x, double y) = SaveChart.Place(frame, 35, Real.bounds.lonMin + 2);
        Assert.True(x > 0 && x < SaveChart.Width && y > 0 && y < SaveChart.Height, $"a point inside ({x:0}, {y:0})");

        foreach (var (lat, lon) in new[] { (frame.LatMax, frame.LonMax), (frame.LatMin, frame.LonMin), (35.0, 135.0) })
        {
            var focus = new SaveMarks { HasFocus = true, FocusLat = (int)(lat * 100), FocusLon = (int)(lon * 100) };
            (double sx, double sy) = SaveChart.RowShift(frame, focus);
            Assert.True(sx <= 0 && sx >= SaveChart.Width * (1 - SaveChart.RowZoom) && sy <= 0 && sy >= SaveChart.Height * (1 - SaveChart.RowZoom), $"the crop stays on the chart ({sx:0}, {sy:0})");
        }
        (double mx, double my) = SaveChart.RowShift(frame, null);
        Assert.True(Math.Abs(mx - SaveChart.Width * (1 - SaveChart.RowZoom) / 2) < 0.01 && Math.Abs(my - SaveChart.Height * (1 - SaveChart.RowZoom) / 2) < 0.01, "the middle without a focus");

        // A Career save: the row's focus his group; the header's new fields survive the small file and the state file.
        var header = new CampaignSave.Header { Name = "x" };
        SaveList.Fill(header, state);
        CampaignSave.Header read = CampaignSave.ReadHeader(CampaignSave.WriteHeader(header));
        Assert.True(read.Marks?.Ours?.Length == marks.Ours.Length && read.WillOurs != null && read.Commander == header.Commander && read.Career == header.Career, "in the small file");
        CampaignSave.Header whole = CampaignSave.ReadHeaderOf(CampaignSave.Write(state, header));
        Assert.True(whole.Marks?.Groups?.Length == marks.Groups.Length && whole.WillTheirs == header.WillTheirs, "in the save");
        NothingLogged("the marks");
    }

    // What only the list reads must never fail a save: a broken state saves as an older save's header, said; the header reads back whole.
    public static void TheListsExtrasNeverFailASave()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var whole = new CampaignSave.Header { Name = "Whole" };
        var told = new List<string>();
        SaveList.FillSafely(whole, state, told.Add);
        Assert.True(told.Count == 0 && whole.Marks != null && whole.Commander != null, "a sound state: all of it");
        // (Marks is the last to be made: what came before it taken back too.)
        state.TaskForces.Add(null);
        var header = new CampaignSave.Header { Name = "Broken", Points = 7, Rank = "Captain" };
        SaveList.FillSafely(header, state, told.Add);
        state.TaskForces.RemoveAt(state.TaskForces.Count - 1);
        Assert.True(told.Count == 1 && told[0].StartsWith("Save 'Broken': saved without the list's extras:"), $"said ({string.Join(" | ", told)})");
        Assert.True(header.Marks == null && header.Commander == null && header.Post == null && header.WillOurs == null && header.WillTheirs == null && !header.Career, "as an older save's");
        Assert.True(header.Points == 7 && header.Rank == "Captain", "what the save itself needs kept");
        CampaignSave.Header back = CampaignSave.ReadHeader(CampaignSave.WriteHeader(header));
        Assert.True(back.Name == "Broken" && back.Marks == null, "it reads back");
        Same(SaveList.Command(back), "Captain", "and shows");
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string saves = File.ReadAllText(Path.Combine(repo, "src", "Game", "Session", "Saves.cs"));
        Assert.True(saves.Contains("SaveList.FillSafely(header, state, Plugin.Log.LogWarning);") && !saves.Contains("SaveList.Fill(header"), "the game's Save goes through it");
        NothingLogged("the extras");
    }

    // The selection kept after a save or a delete deep in a list: scrolled back into view, in the hosted view.
    public static void TheSelectionStaysInView()
    {
        Screen s = WithSaves(out CampaignSim sim);
        for (int i = 0; i < 24; i++)
            s.Store.Write($"Save {i:00}", autosave: false, Wall.AddMinutes(-10 - i));
        s.RoomOf = () => (1400, 854);
        s.Open(saving: false, Real);
        SaveLoadViewModel m = s.Model;
        (View view, FrameworkElement root) = Host("SaveLoad.xaml", m, 1400, 854);
        double time = 0;
        Layout.Settle(view, root, ref time);
        ForgetFallbackScroll();
        SaveListScroll.Attach(root, m);
        ScrollViewer list = Layout.Descendants(root).OfType<ScrollViewer>().First();
        SaveRow chosen = m.Rows[20];
        string name = chosen.Name;
        chosen.SelectCommand.Execute(null);
        // Another deleted from the top: the list read anew, the selection kept and shown.
        m.Rows[0].SelectCommand.Execute(null);
        m.DeleteCommand.Execute(null);
        m.DeleteCommand.Execute(null);
        chosen.SelectCommand.Execute(null);
        s.Reread();
        view.Update(time += 0.1);
        Same(m.Selected.Name, name, "kept");
        Assert.True(list.VerticalOffset > 0, $"not left at the top ({list.VerticalOffset:0} of {list.ScrollableHeight:0})");
        view.Update(time += 0.1);
        Assert.True(Layout.Descendants(list).OfType<TextBlock>().Any(t => t.Text == name), "its row on screen");
        ForgetFallbackScroll();
        NothingLogged("in view");
    }

    // The chart for each of the four campaigns: 16:9, land and sea, past the bounds Beyond; how long it takes (a once-a-campaign job off the frame).
    public static void TheTheatreChartIsCheap()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = Campaign(id);
            // (The campaign coming soon has no theatre yet: no chart, Kit/TheatreChart.)
            if (d.bounds == null)
            {
                Assert.True(d.comingSoon, $"{id}: bounds");
                continue;
            }
            var clock = Stopwatch.StartNew();
            Heightmap heights = Heightmap.Load(d.bounds, TestPaths.Heightmap);
            double read = clock.Elapsed.TotalMilliseconds;
            byte[] mask = SaveChart.Mask(d.bounds, heights.At);
            double total = clock.Elapsed.TotalMilliseconds;
            Console.WriteLine($"        {id}: heightmap read {read:0} ms, chart {total - read:0} ms");
            Assert.True(mask.Length == SaveChart.Width * SaveChart.Height, "its size");
            int Count(byte kind) => mask.Count(p => p == kind);
            Assert.True(Count(StartMap.Sea) > 1000 && Count(StartMap.Land) > 1000 && Count(StartMap.Coast) > 100, $"{id}: sea, land and coast ({Count(StartMap.Sea)}, {Count(StartMap.Land)}, {Count(StartMap.Coast)})");
            StartMap.Frame frame = SaveChart.FrameOf(d.bounds);
            double shape = (frame.LonMax - frame.LonMin) * Math.Cos((frame.LatMin + frame.LatMax) / 2 * Math.PI / 180) / (frame.LatMax - frame.LatMin);
            Assert.True(Math.Abs(shape - 16.0 / 9) < 0.01, $"{id}: the chart's shape ({shape:0.00})");
            Assert.True(frame.LatMin <= d.bounds.latMin + 0.01 && frame.LatMax >= d.bounds.latMax - 0.01 && frame.LonMin <= d.bounds.lonMin + 0.01 && frame.LonMax >= d.bounds.lonMax - 0.01, $"{id}: the whole theatre");
            Assert.True(total < 5000, $"{id}: {total:0} ms");
        }
    }

    // Many saves: the window opens at once, the list is read off the frame; how long the list takes with the small files and without (their states read
    // to the header only); a virtual list.
    public static void OpeningWithManySaves()
    {
        CampaignSim sim = NewSim();
        var store = new Store(Real, sim);
        const int saves = 300;
        store.Write("Save 0", autosave: false, Wall);
        string state = File.ReadAllText(Path.Combine(store.Folder, "Save 0.json".Replace(" ", "_")).Replace("Save_0", SlotOf(store)));
        string meta = File.ReadAllText(Path.Combine(store.Folder, SlotOf(store) + SaveFolder.MetaSuffix));
        for (int i = 1; i < saves; i++)
        {
            File.WriteAllText(Path.Combine(store.Folder, $"s{i}.json"), state);
            File.WriteAllText(Path.Combine(store.Folder, $"s{i}{SaveFolder.MetaSuffix}"), meta);
        }
        long megabytes = new FileInfo(Path.Combine(store.Folder, "s1.json")).Length / (1024 * 1024);
        var clock = Stopwatch.StartNew();
        var model = new SaveLoadViewModel(false, Real, store, null, () => Real.start, () => Wall, () => { }, null);
        double opened = clock.Elapsed.TotalMilliseconds;
        Listed(model.Refresh, () => model.Rows.Count > 0);
        double listed = clock.Elapsed.TotalMilliseconds;
        Assert.True(model.Rows.Count == saves, $"{model.Rows.Count} rows");
        // Without the small files: each state's header only.
        foreach (string file in Directory.GetFiles(store.Folder, "*" + SaveFolder.MetaSuffix))
            File.Delete(file);
        clock.Restart();
        store.List().Wait();
        double remade = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"        {saves} saves of {megabytes} MB: window built {opened:0} ms, list read off the frame in {listed:0} ms ({listed / saves:0.0} ms a save), without the small files {remade:0} ms");
        Assert.True(opened < 200, $"the window opens at once ({opened:0} ms)");
        Assert.True(remade < 30000, $"{remade:0} ms");
        Directory.Delete(store.Folder, true);
        NothingLogged("many saves");
    }

    private static string SlotOf(Store store) => Path.GetFileName(Directory.GetFiles(store.Folder, "*" + SaveFolder.MetaSuffix)[0]).Replace(SaveFolder.MetaSuffix, "");

    // --- The start screen ---

    private sealed class Start
    {
        public Store Store;
        public Chart Chart = new Chart();
        public Pictures Pictures = new Pictures();
        public StartScreenViewModel Model;
        public StartOptions Next;
        public int Backs, Saves;
        public string ContinueSays;
        public string ImmediateRefusal;
        public int Continues;

        public StartScreenViewModel Open(CampaignDefinition definition)
        {
            Model = new StartScreenViewModel(definition, o => Next = o, () => Backs++, Store, Chart, Pictures, () => Wall, () =>
            {
                Continues++;
                if (ImmediateRefusal != null) Model.Refused(ImmediateRefusal);
                return ContinueSays;
            }, () => Saves++);
            return Model;
        }
    }

    public static void MultiplayerAnImmediateLoadRefusalStaysVisibleOnTheMenu()
    {
        var start = Opened();
        try
        {
            start.ImmediateRefusal = "Finish the shared battle first.";
            start.Model.ContinueCommand.Execute(null);
            Same(start.Model.Problem, start.ImmediateRefusal, "show a synchronous refusal");
            start.ImmediateRefusal = null;
            start.Model.ContinueCommand.Execute(null);
            Same(start.Model.Problem, "", "a later attempt clears an old warning");
        }
        finally { Directory.Delete(start.Store.Folder, true); }
    }

    private static Start Opened(string id = "east_asia_1985", bool withSaves = true)
    {
        CampaignSim sim = NewSim();
        var start = new Start { Store = new Store(Campaign(id), sim) };
        if (withSaves)
        {
            start.Store.Write("Before Okinawa", autosave: false, Wall.AddHours(-2));
            start.Store.Write("Old one", autosave: false, Wall.AddDays(-2));
        }
        start.Open(Campaign(id));
        if (!Campaign(id).comingSoon)
            Listed(start.Model.Refresh, () => start.Model.ContinueVisibility == Visibility.Visible || start.Model.NoSavesVisibility == Visibility.Visible || start.Model.ProblemVisibility == Visibility.Visible);
        return start;
    }

    // East Asia: every line, every choice, what NEXT hands on, Continue and its refusal, All saves, Back; the page opened again.
    public static void TheStartScreenOverTheRealCampaign()
    {
        Start s = Opened();
        StartScreenViewModel m = s.Model;
        Same(m.Title, CampaignDefinition.WithoutPrefix(Real.name), "the title");
        Same(m.Dates, $"Starts {Real.start:d MMMM yyyy}", "the dates");
        Same(m.SideLine, "You command " + Real.PlayerSide(null).name + ": " + string.Join(", ", Real.PlayerSide(null).nations.Select(StartScreenViewModel.NationName)), "the side");
        Same(m.Briefing, Real.description, "the briefing");
        Assert.True(m.OurFlags.Select(f => f.Tip).SequenceEqual(Real.PlayerSide(null).nations.Select(StartScreenViewModel.NationName)), "our flags, named on hover");
        Assert.True(m.TheirFlags.Count == Real.sides.Where(x => x.id != "blue").Sum(x => x.nations.Count) && m.TheirFlagsVisibility == Visibility.Visible, "theirs");
        Assert.True(m.Stars.Count == 5 && m.StarsVisibility == Visibility.Visible, "the stars");
        Same(m.StarsTip, $"Difficulty {Real.stars} of 5", "their tip");
        Same(string.Join("; ", m.Facts.Select(f => $"{f.Key} {f.Value} {f.Sub}")),
             $"FLEETS {Real.FleetsOf("blue").Count()} {SaveList.Ships(Real, "blue"):N0} ships; BASES {Real.bases.Count(b => b.side == "blue")} {Real.bases.Count(b => b.side == "blue" && b.depot)} depots; "
             + $"FRONTS {Real.Regions.Count} {string.Join(", ", Real.Regions.Select(r => r.name))}", "the figures");
        Assert.True(SaveList.Ships(Real, "blue") > 20, $"ships counted with their x counts ({SaveList.Ships(Real, "blue")})");

        // The cards: Career chosen first, then Theatre Commander; the preset only there.
        Assert.True(m.Career.Selected && !m.Theatre.Selected && m.Career.ChosenVisibility == Visibility.Visible && m.Theatre.ChosenVisibility == Visibility.Collapsed, "Career chosen first");
        Assert.True(m.Career.Enabled && m.Theatre.Enabled && m.Career.Lines.Count == 3 && m.Theatre.Lines.Count == 3, "both offered, three lines each");
        Same(m.Career.Lines[0], "You command one ship or group; orders come from your superior", "a line");
        Same(m.Theatre.Sub, "the whole theatre from day one", "a sub");
        Same(m.Career.Text, "Start as a Captain: your own commander, nation, task force and start. Earn promotion up to the whole theatre.", "its tip keeps the old words");
        Assert.True(m.Theatre.Text.StartsWith("The sandbox:"), "and the other's");
        Assert.True(m.PresetVisibility == Visibility.Collapsed, "no preset for Career");
        Same(m.StartTip, "Your commander, nation, start and task force", "NEXT's tip");
        m.Theatre.Command.Execute(null);
        Assert.True(m.Theatre.Selected && !m.Career.Selected && m.PresetVisibility == Visibility.Visible, "Theatre Commander");
        Same(m.StartTip, "Your commander: name, portrait, background and nation", "its tip");
        Same(string.Join(",", m.Presets.Select(p => p.Name)), "Nothing,Bases,Sectors,Everything", "the four");
        Assert.True(m.Presets[0].Selected && m.Presets[0].On && !m.Presets[1].On, "nothing released first");
        Same(m.PresetTip, CommandPresets.Tip(CommandPreset.AllDirect), "its (i)");
        foreach (CommandPreset preset in CommandPresets.All)
        {
            StartChoice choice = m.Presets.Single(p => p.Id == preset.ToString());
            choice.Command.Execute(null);
            Assert.True(choice.On && m.Presets.Count(p => p.On) == 1, $"{preset} chosen alone");
            Same(m.PresetTip, CommandPresets.Tip(preset), "its (i) follows");
            Same(choice.Tip, CommandPresets.Tip(preset), "its own tip");
            m.StartCommand.Execute(null);
            Assert.True(s.Next.Mode == CampaignMode.TheatreCommander && s.Next.Preset == preset && s.Next.NewRules && s.Next.PlayerSideId == "blue", $"NEXT with {preset}");
        }
        m.Career.Command.Execute(null);
        m.StartCommand.Execute(null);
        Assert.True(s.Next.Mode == CampaignMode.Career && s.Next.Preset == null, "NEXT for Career, no preset");

        // Continue, its save in the box; a save that can't load says why; All saves opens the page; Back; the list read once.
        Same(m.Latest, "Theatre Commander · " + PlayerCommander.Title(s.Store.Sim.State) + " · day 1", "the newest save");
        Same(m.LatestSaved, "saved today 12:20", "when");
        Same(m.LatestTip, $"Before Okinawa\n{TimeText.Dated(s.Store.Sim.State.Now)} · {PlayerCommander.RankName(s.Store.Sim.State)}", "the whole of it");
        Assert.True(m.ContinueVisibility == Visibility.Visible && m.NoSavesVisibility == Visibility.Collapsed, "the box");
        m.ContinueCommand.Execute(null);
        Assert.True(s.Continues == 1 && m.ProblemVisibility == Visibility.Collapsed, "Continue");
        s.ContinueSays = "No save of this campaign.";
        m.ContinueCommand.Execute(null);
        Same(m.Problem, "No save of this campaign.", "why not");
        s.ContinueSays = null;
        m.ContinueCommand.Execute(null);
        Assert.True(m.ProblemVisibility == Visibility.Collapsed, "gone once it loads");
        m.LoadCommand.Execute(null);
        Assert.True(s.Saves == 1, "All saves");
        m.BackCommand.Execute(null);
        Assert.True(s.Backs == 1, "Back");
        Assert.True(s.Store.Listed == 1, $"the folder read once ({s.Store.Listed})");

        // The chart arrives alone; idle ticks make nothing.
        Assert.True(m.Theatre.Chart == null && m.Theatre.OursMarks != null && m.Theatre.TheirsMarks != null, "the marks at once, the chart when it comes");
        s.Chart.Shown = new BitmapImage();
        m.Refresh();
        Assert.True(ReferenceEquals(m.Theatre.Chart, s.Chart.Shown) && m.Career.Chart == null, "the chart on the Theatre card");
        m.Refresh();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        int looked = s.Pictures.Lookups;
        for (int i = 0; i < 16; i++)
            m.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0 && s.Pictures.Lookups == looked, $"idle ticks made {bytes} bytes");

        // Back from the save list: read again; a save deleted there moves Continue; the last one gone says so.
        string oldest = Directory.GetFiles(s.Store.Folder, "*" + SaveFolder.MetaSuffix).OrderBy(File.GetCreationTimeUtc).First();
        foreach (string file in Directory.GetFiles(s.Store.Folder).Where(f => Path.GetFileName(f).StartsWith("Before", StringComparison.OrdinalIgnoreCase)))
            File.Delete(file);
        m.ReloadSaves();
        Listed(m.Refresh, () => m.LatestSaved == "saved 3 Nov 14:20");
        Assert.True(s.Store.Listed == 2, "read again");
        foreach (string file in Directory.GetFiles(s.Store.Folder))
            File.Delete(file);
        m.ReloadSaves();
        Listed(m.Refresh, () => m.NoSavesVisibility == Visibility.Visible);
        Assert.True(m.ContinueVisibility == Visibility.Collapsed, "no Continue");
        Same(m.NoSavesText, "No save of this campaign yet.", "none at all");
        NothingLogged("the start screen");
    }

    // (1.0.1 oldSavesGrey) CONTINUE passes over 0.25 saves, newest or not; with none newer the box says how many can't be
    // loaded and offers All saves.
    public static void ContinueSkipsOldSaves()
    {
        Start s = Opened(withSaves: false);
        s.Store.Write("Kuril push", autosave: false, Wall.AddHours(-1), format: 5);
        s.Store.Write("Autosave", autosave: true, Wall.AddHours(-3), slot: "auto_1", format: 5);
        StartScreenViewModel m = s.Model;
        m.ReloadSaves();
        Listed(m.Refresh, () => m.NoSavesText != SaveList.NoSave(0));
        Assert.True(m.ContinueVisibility == Visibility.Collapsed && m.NoSavesVisibility == Visibility.Visible && m.PlayableVisibility == Visibility.Visible, "no Continue, All saves");
        Same(m.NoSavesText, "No save of this campaign yet. 2 saves from 0.25 can't be loaded.", "how many");
        Same(SaveList.NoSave(1), "No save of this campaign yet. 1 save from 0.25 can't be loaded.", "one");
        s.Store.Write("Before Okinawa", autosave: false, Wall.AddHours(-2));
        m.ReloadSaves();
        Listed(m.Refresh, () => m.ContinueVisibility == Visibility.Visible);
        Assert.True(m.LatestTip.StartsWith("Before Okinawa\n") && m.NoSavesVisibility == Visibility.Collapsed, $"the newest that loads, past the newer 0.25 one ({m.LatestTip})");
        NothingLogged("old saves on the start screen");
    }

    // (1.0.1 save-profiles) The save list by run: one folding header per Career commander (name, rank and post now, how many,
    // the latest), then Theatre Commander, then From 0.25; the run being played opened, the others as left; a 1.0 save (no run id) joins its
    // commander's run by his name with the rank cut off; the rows without the campaign's name.
    public static void SavesGroupedByRun()
    {
        CampaignSim sim = NewSim();
        var store = new Store(Real, sim);
        Action<CampaignSave.Header> Career(string run, string name, string rank, string post) => h =>
        {
            h.Run = run;
            h.Career = true;
            h.CommanderName = name;
            h.Commander = $"Capt. {name}";
            h.Rank = rank;
            h.Post = post;
        };
        store.Write("Autosave, before the battle off Tsushima", autosave: true, Wall.AddMinutes(-30), "auto_1", edit: Career("11", "James Harlan", "Commodore", "TG 72.1"));
        store.Write("Tsushima holds", autosave: false, Wall.AddHours(-1), edit: Career("11", "James Harlan", "Commodore", "TG 72.1"));
        store.Write("Okinawa first", autosave: false, Wall.AddHours(-2), edit: Career("22", "Hayashida Hiroshi", "Rear Admiral", "Escort Flotilla 1"));
        store.Write("Sandbox", autosave: false, Wall.AddHours(-3), edit: h => { h.Run = "33"; h.Career = false; h.CommanderName = null; });
        store.Write("Kuril push", autosave: false, Wall.AddHours(-4), format: 5, edit: h => { h.Run = null; h.CommanderName = null; });
        // (A 1.0 save of Harlan's run: no run id nor name, his title of then.)
        store.Write("Sasebo", autosave: false, Wall.AddDays(-1), edit: h => { h.Run = null; h.CommanderName = null; h.Career = true; h.Commander = "Capt. James Harlan"; h.Rank = "Captain"; });
        var s = new Screen { Store = store, Playing = new CampaignSave.Header { Run = "22", Career = true, CommanderName = "Hayashida Hiroshi" } };
        s.Open(saving: false, Real);
        SaveLoadViewModel m = s.Model;
        Same(string.Join(" | ", m.Groups.Select(g => g.Name)), "Career · James Harlan | Career · Hayashida Hiroshi | Theatre Commander | From 0.25", "the runs, Career first");
        Same(m.Groups[0].Sub, "Commodore, TG 72.1 · 3 saves · last today 13:50", "Harlan's line: rank and post now");
        Same(m.Groups[1].Sub, "Rear Admiral, Escort Flotilla 1 · 1 save · last today 12:20", "Hayashida's");
        Assert.True(m.Groups[2].Sub.StartsWith("day ") && m.Groups[2].Sub.EndsWith(" · 1 save · last today 11:20"), m.Groups[2].Sub);
        Same(m.Groups[3].Sub, "can't be loaded · 1 save", "From 0.25");
        Assert.True(m.Groups[3].NameInk != m.Groups[0].NameInk, "From 0.25 in grey");
        Assert.True(m.Groups.Take(3).All(g => g.Expanded) && !m.Groups[3].Expanded, "open, the 0.25 saves folded");
        Assert.True(m.Items.Count == 4 + 3 + 1 + 1 && m.Items[0].Group == m.Groups[0] && m.Items[1].Row?.Name == "Autosave · before the battle off Tsushima", $"headers are rows of the one list ({m.Items.Count})");
        Assert.True(m.Groups[0].Margin.Top == 0 && m.Groups[1].Margin.Top == 6, "a gap between runs");
        Assert.True(m.Rows.All(r => !r.Line.Contains(CampaignDefinition.WithoutPrefix(Real.name))), "no campaign name on a row");
        Same(m.Selected?.Name, "Autosave · before the battle off Tsushima", "the newest shown, selected");

        // A click folds; opened again (the run being played Harlan's now) his stays as left, Hayashida's too. ((Package 3, S6) Folding
        // the run holding the selection moves it to the first save still shown; only that run's rows leave the list (no reset: the scroll stays).)
        SaveItem top = m.Items[0];
        int resets = 0;
        m.Items.CollectionChanged += (_, e) => resets += e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset ? 1 : 0;
        var kept = new List<int>();
        m.KeptSelection += kept.Add;
        m.Groups[0].ToggleCommand.Execute(null);
        Assert.True(!m.Groups[0].Expanded && m.Items.Count == 9 - 3, $"folded ({m.Items.Count})");
        Assert.True(resets == 0 && ReferenceEquals(m.Items[0], top), "only its rows taken out, the list not made anew");
        Assert.True(m.Selected?.Name == "Okinawa first" && m.Items.Contains(m.Selected.Item), $"the selection moved to a save shown ({m.Selected?.Name})");
        // ((1.0.1, package 3) And scrolled into view.)
        Assert.True(kept.SequenceEqual(new[] { m.Items.IndexOf(m.Selected.Item) }), $"the moved selection shown ({string.Join(", ", kept)})");
        m.Groups[3].ToggleCommand.Execute(null);
        Assert.True(m.Items.Count == 7 && m.Items.Last().Row?.Old == true, "the 0.25 save shown");
        m.Groups[1].ToggleCommand.Execute(null);
        s.Open(saving: false, Real);
        m = s.Model;
        Assert.True(!m.Groups[0].Expanded && m.Groups[1].Expanded && m.Groups[3].Expanded, "the run being played opened, the others as left");
        Same(m.Selected?.Name, "Okinawa first", "the newest shown");
        // From the start screen (no run played) as left.
        s.Playing = null;
        s.Open(saving: false, Real);
        Assert.True(!s.Model.Groups[0].Expanded && s.Model.Groups[1].Expanded, "as left");
        Assert.True(s.Model.Selected == null || s.Model.Items.Contains(s.Model.Selected.Item), "never a selection hidden in a folded run");

        // ((Package 3, S6) A campaign with only 0.25 saves: its one run, folded by default, opened, its newest selected.)
        // (The folds remembered so far forgotten: the From 0.25 run opened above.)
        ((System.Collections.IDictionary)typeof(SaveLoadViewModel).GetField("Folds", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Clear();
        var oldOnly = new Store(Real, NewSim());
        oldOnly.Write("Kuril push", autosave: false, Wall.AddHours(-1), format: 5);
        var o = new Screen { Store = oldOnly };
        o.Open(saving: false, Real);
        Assert.True(o.Model.Groups.Count == 1 && o.Model.Groups[0].Expanded && o.Model.Selected?.Name == "Kuril push" && o.Model.Items.Contains(o.Model.Selected.Item),
                    "the one run opened, its save selected");
        NothingLogged("runs");
    }

    // The page's width: the designed column and margins, the left column giving way, then all of it, the cards' lines trimmed.
    public static void ThePageGivesWay()
    {
        StartScreenViewModel m = Opened().Model;
        m.Sized(1920, 1080);
        Assert.True(m.LeftWidth == 520 && m.BodyMargin.Left == 60 && m.RightMargin.Left == 40 && !m.Career.Compact && !m.DifficultyInStrip, $"full size ({m.LeftWidth})");
        m.Sized(1280, 720);
        Assert.True(m.LeftWidth == 380 && m.BodyMargin.Left == 60 && !m.Theatre.Compact && !m.DifficultyInStrip, $"720p ({m.LeftWidth})");
        m.Sized(853, 480);
        Assert.True(m.LeftWidth == 270 && m.BodyMargin.Left == 20 && m.RightMargin.Left == 20 && m.Career.Compact && m.Theatre.Compact, $"150 % ({m.LeftWidth})");
        Assert.True(m.Theatre.LinesMargin.Left == 14, "the lines' room");
        // ((A1) Only the smallest page puts the Difficulty choice in the commanders' strip.)
        Assert.True(m.DifficultyInStrip && m.DifficultyInStripVisibility == Visibility.Visible && m.DifficultyRowVisibility == Visibility.Collapsed, "150 % of 720p: Difficulty in the strip");
        m.Sized(1920, 1080);
        Assert.True(m.LeftWidth == 520 && !m.Career.Compact && m.Career.LinesMargin.Left == 20, "and back");
        Assert.True(!m.DifficultyInStrip && m.DifficultyInStripVisibility == Visibility.Collapsed && m.DifficultyRowVisibility == Visibility.Visible, "and its own row again");
        Assert.True(ReferenceEquals(StartChoice.Star(true), StartChoice.Star(true)) && !ReferenceEquals(StartChoice.Star(true), StartChoice.Star(false)), "the stars' two brushes");
        Assert.True(((SolidColorBrush)StartChoice.Star(true)).Color.R == 0xd5, "a filled star in sand, not the orange of a choice");
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string host = File.ReadAllText(Path.Combine(repo, "src", "UI", "Start", "StartScreen.cs"));
        Assert.True(host.Contains("root.SizeChanged += (sender, args) => model.Sized(root.ActualWidth, root.ActualHeight);"), "the view tells its width and height");
        // ((Audit L22) Loaded under the game's load screen: the ribbons freed once it is loading, else why not on the page.)
        Assert.True(host.Contains("Game.Session.Saves.LoadLatest(campaign, failed =>")
                    && host.Replace("\r\n", "\n").Contains("if (failed == null)\n                            MedalArt.Release(StartPictures.Owner);\n                        else\n                            model.Refused(failed);"),
                    "Continue frees the ribbons");
        string flat = host.Replace("\r\n", "\n");
        Assert.True(flat.Contains("if (_hosting) Game.Session.Saves.LoadShared(_campaign, entry, Completed, Page?.Confirming(entry) == true);")
                    && flat.Contains("else Game.Session.Saves.LoadUnder(entry, _campaign, Completed);")
                    && flat.Contains("void Completed(string failed)") && flat.Contains("Page?.Refused(failed);")
                    && flat.Contains("new SaveLoadViewModel(false, campaign, loads, chart,"),
                    "Host Saved and All saves use their own load paths and report failures on the picker");
        Assert.True(flat.Contains("if (failed == null)\n                        {\n                            MedalArt.Release(StartPictures.Owner);\n                            setup.FreeMap();")
                    && !flat.Contains("UnitReference.CloseAll(host);\n                    MedalArt.Release("), "START frees the ribbons only once the campaign is made");
        NothingLogged("the page's width");
    }

    // The saves failing on the start screen: said; a throwing Continue; a failing NEXT.
    public static void TheStartScreensFailures()
    {
        var s = new Start { Store = null };
        var model = new StartScreenViewModel(Real, _ => throw new IOException("no setup"), () => { }, new BrokenStore(), null, s.Pictures, () => Wall, () => throw new IOException("bad file"), () => { });
        Listed(model.Refresh, () => model.ProblemVisibility == Visibility.Visible);
        Same(model.Problem, "The saves could not be listed: the disk is gone", "listing");
        model.ContinueCommand.Execute(null);
        Same(model.Problem, "The save could not be loaded: bad file", "Continue");
        model.StartCommand.Execute(null);
        Same(model.Problem, "The setup screen can't open: no setup (more in BepInEx/LogOutput.log)", "NEXT");
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 3, $"logged ({DynamicCampaignMod.Plugin.Problems.Count})");
            DynamicCampaignMod.Plugin.Problems.Clear();
        }
    }

    // All four campaigns: each opens, its side, flags and figures from its own data; the one coming soon greyed, no saves looked for, NEXT refused.
    public static void TheFourCampaigns()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignDefinition d = Campaign(id);
            Start s = Opened(id, withSaves: false);
            StartScreenViewModel m = s.Model;
            SideDefinition side = d.PlayerSide(null);
            Assert.True(m.OurFlags.Count == side.nations.Count(n => n != "Iceland") && m.TheirFlags.Count > 0, $"{id}: the flags");
            bool many = side.nations.Count + d.sides.Where(x => x.id != side.id).Sum(x => x.nations.Count) > 8;
            Assert.True(m.OurFlags[0].FlagWidth == (many ? 26 : 34), $"{id}: the flags' size");
            Assert.True(m.Facts.Count == (d.bases.Count > 0 ? 3 : 0) && m.Facts.All(f => f.Value.Length > 0 && f.Sub.Length > 0), $"{id}: the figures");
            Assert.True(d.bases.Count == 0 || int.Parse(m.Facts[1].Value) > 0, $"{id}: its bases");
            // ((The ships not necessary) No ship, insignia or ribbon on the cards any more.)
            Assert.True(s.Pictures.Profiles.Count == 0 && s.Pictures.Insignias.Count == 0 && s.Pictures.Ribbons == 0, $"{id}: no ships, insignia or ribbons on the cards");
            // (The Career card's photograph: its navy's first portrait, a real file, asked for first; then the portraits of THEY REPORT TO YOU; a campaign
            // coming soon reads no commanders' lists: NO PHOTO.)
            Assert.True(d.comingSoon ? s.Pictures.Faces.Count == 0 && m.Career.NoPhotoVisibility == Visibility.Visible
                                     : s.Pictures.Faces.Count == 1 + m.Theatre.Admirals.Count && s.Pictures.Faces.All(File.Exists) && s.Pictures.Faces[0].EndsWith("_01.png")
                                       && m.Career.PhotoVisibility == Visibility.Visible && m.Career.NoPhotoVisibility == Visibility.Collapsed, $"{id}: the card's photograph");
            if (d.comingSoon)
            {
                Assert.True(!m.CanStart && m.ComingSoon && !m.Career.Enabled && !m.Theatre.Enabled && !m.Career.Selected && !m.Theatre.Selected, $"{id}: greyed");
                Same(m.StartText, "COMING SOON", "its button");
                Same(m.StartTip, "Coming soon", "its tip");
                Assert.True(m.ArrowVisibility == Visibility.Collapsed && m.PlayableVisibility == Visibility.Collapsed && m.ComingSoonVisibility == Visibility.Visible, $"{id}: no arrow, no Continue");
                m.Multiplayer.Command.Execute(null);
                Assert.True(m.SelectorVisibility == Visibility.Collapsed && !m.Multiplayer.On, $"{id}: no multiplayer");
                Assert.True(s.Store.Listed == 0, $"{id}: no save looked for");
                m.StartCommand.Execute(null);
                Assert.True(s.Next == null, $"{id}: NEXT refused");
                Assert.True(m.Career.Opacity < 1, $"{id}: the card dim");
            }
            else
            {
                Assert.True(m.CanStart && m.Theatre.Enabled && s.Store.Listed == 1 && m.NoSavesVisibility == Visibility.Visible, $"{id}: playable, none saved");
                m.StartCommand.Execute(null);
                Assert.True(s.Next?.PlayerSideId == side.id, $"{id}: NEXT with its side");
                Same(m.StartText, "NEXT: YOUR COMMANDER", "NEXT");
            }
            Directory.Delete(s.Store.Folder, true);
            NothingLogged(id);
        }
    }

    // A campaign with no Career starts: the card says so, Theatre Commander chosen.
    public static void NoCareerInThisCampaign()
    {
        string file = TestPaths.Campaign("east_asia_1985");
        CampaignDefinition d = CampaignDefinition.Load(file);
        d.careerStarts = null;
        Start s = Opened();
        StartScreenViewModel m = s.Open(d);
        Assert.True(!m.CareerOffered && !m.Career.Enabled && m.Theatre.Selected && !m.Career.Selected, "Theatre Commander chosen");
        Same(m.Career.Text, "Not in this campaign yet: it has no Career starts.", "said on hover");
        Same(m.Career.Lines.Single(), "Not in this campaign yet: it has no Career starts.", "and on the card, a disabled button's tip being no sure thing");
        m.Career.Command.Execute(null);
        Assert.True(m.Theatre.Selected, "not taken");
        NothingLogged("no Career");
    }

    // The texts of a save.
    public static void TheWordsOfASave()
    {
        CampaignDefinition d = Real;
        var h = new CampaignSave.Header { Name = "Autosave, 12 May 1985 00:00Z", Autosave = true, Rank = "Captain", Points = 1240, CampaignTime = d.start.AddDays(7.5), SavedAt = Wall };
        Same(SaveList.Name(h), "Autosave · 12 May 1985 00:00Z", "the daily one");
        h.Name = "Autosave";
        Same(SaveList.Name(h), "Autosave", "bare");
        h.Name = "Mine";
        Same(SaveList.Name(h), "Autosave · Mine", "any other");
        h.Autosave = false;
        Same(SaveList.Name(h), "Mine", "a named save untouched");
        Assert.True(SaveList.Day(h, d) == 8, $"the eighth day ({SaveList.Day(h, d)})");
        Assert.True(SaveList.Day(new CampaignSave.Header { CampaignTime = d.start.AddDays(-2) }, d) == 1, "never before the first");
        Same(SaveList.Line(h, d), $"day 8 · Captain · 1,240 points", "the line");
        Same(SaveList.Command(h), "Captain", "an older save's command");
        h.Commander = "Cdre Quinlan";
        Same(SaveList.Command(h), "Cdre Quinlan", "his title");
        h.Post = "BG 8";
        Same(SaveList.Command(h), "Cdre Quinlan · BG 8", "and post");
        Same(SaveList.Continue(h, d), "Theatre Commander · Cdre Quinlan · day 8", "Continue");
        h.Career = true;
        Same(SaveList.Continue(h, d), "Career · Cdre Quinlan · day 8", "in Career");
        h.Commander = null;
        Same(SaveList.Continue(h, d), "Mine · day 8", "an older save");
        Assert.True(SaveList.Will(h) == null, "no will");
        h.WillOurs = 79.5;
        Assert.True(SaveList.Will(h) == null, "one side alone");
        h.WillTheirs = 31.2;
        Same(SaveList.Will(h), "ours 80 · theirs 31", "both, as shown");
        Same(SaveList.When(Wall.AddMinutes(-1), Wall), "today 14:19", "today");
        Same(SaveList.When(Wall.AddDays(-1), Wall), "4 Nov 14:20", "yesterday");
        Same(SaveList.When(Wall.AddYears(-1), Wall), "5 Nov 2025 14:20", "last year");
    }

    // --- The views ---

    private static (View View, FrameworkElement Root) Host(string file, object model, double width, double height)
    {
        var root = (FrameworkElement)GUI.ParseXaml(ToolsViewModelTests.Xaml(file));
        Assert.True(root != null, $"{file} parsed");
        foreach (KeyValuePair<string, Color> brush in ThemeBrushes)
            root.Resources[brush.Key] = new SolidColorBrush(brush.Value);
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)Math.Ceiling(width), (int)Math.Ceiling(height));
        return (view, root);
    }

    // (The tests' Noesis has no theme: the keys these views ask for, the game's values, Kit/GameTheme. On a page of the menu the game's own or GameTheme's.)
    private static readonly Dictionary<string, Color> ThemeBrushes = new Dictionary<string, Color>
    {
        ["Brush.Window.BackgroundDark"] = Color.FromArgb(255, 0x24, 0x26, 0x29), ["Brush.Window.Header"] = Color.FromArgb(255, 0x1e, 0x1f, 0x22), ["Brush.Border.Normal"] = Color.FromArgb(255, 0x3f, 0x41, 0x47),
        ["Brush.Border.FocusAccent"] = Color.FromArgb(255, 0xc0, 0x4a, 0x3c), ["Brush.Foreground.Highlight"] = Color.FromArgb(255, 0xd7, 0xd7, 0xd7), ["Brush.Foreground.Normal"] = Color.FromArgb(255, 0x94, 0x9a, 0xa1),
        ["Brush.Foreground.Emphasis"] = Color.FromArgb(255, 0xd5, 0xa8, 0x76), ["Brush.Button.Background"] = Color.FromArgb(255, 0x39, 0x3d, 0x40), ["Brush.Button.BackgroundOver"] = Color.FromArgb(255, 0xc0, 0x4a, 0x3c),
        ["Brush.Button.Foreground"] = Color.FromArgb(255, 0x94, 0x9a, 0xa1), ["Brush.Button.ForegroundOver"] = Color.FromArgb(255, 0xd7, 0xd7, 0xd7), ["Brush.Button.BackgroundDisabled"] = Color.FromArgb(255, 0x24, 0x26, 0x29),
        ["Brush.Button.ForegroundDisabled"] = Color.FromArgb(255, 0x3f, 0x41, 0x47), ["Brush.Item.BackgroundOver"] = Color.FromArgb(255, 0x39, 0x3d, 0x40),
    };

    // The room: the largest window; 150 % at 1080p; 720p; 720p at 150 %.
    private static readonly (double Width, double Height)[] WindowRooms = { (2000, 2000), (1920 / 1.5 - 48, 1080 / 1.5 - 58 - 56), (1280 - 48, 720 - 58 - 56), (1280 / 1.5 - 48, 720 / 1.5 - 58 - 56) };
    private static readonly (double Width, double Height)[] Pages = { (1920, 1080), (1920 / 1.5, 1080 / 1.5), (1280, 720), (1280 / 1.5, 720 / 1.5), (1920 / 0.75, 1080 / 0.75) };

    private const string LongName = "Autosave before the battle off the Very Longest Name a Strait Ever Had, 12 May 1985 04:00Z and more";

    // (The tests' Noesis has no theme: its fallback ScrollViewer, before Layout.Settle puts the template on, says it can't virtualize; the game's theme
    // passes CanContentScroll on, and the count of rows made says it did here.)
    private static void ForgetFallbackScroll()
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.RemoveAll(p => p.Contains("Virtualization disabled"));
    }

    private static void Inside(FrameworkElement element, FrameworkElement root, string what)
    {
        Point corner = element.TranslatePoint(new Point(0, 0), root);
        Assert.True(corner.X >= -0.5 && corner.Y >= -0.5 && corner.X + element.ActualWidth <= root.ActualWidth + 0.5 && corner.Y + element.ActualHeight <= root.ActualHeight + 0.5,
                    $"{what}: at {corner.X:0},{corner.Y:0} size {element.ActualWidth:0} x {element.ActualHeight:0} in {root.ActualWidth:0} x {root.ActualHeight:0}");
    }

    // The save window at each size, saving and loading: nothing cut, one scroll a column, the rows' sizes, the buttons' heights, its detail whole.
    public static void TheSaveWindowFitsItsSizes()
    {
        foreach ((double width, double height) in WindowRooms)
            foreach (bool saving in new[] { false, true })
            {
                Screen s = WithSaves(out CampaignSim sim);
                for (int i = 0; i < 12; i++)
                    s.Store.Write(i == 0 ? LongName : $"Save {i}", autosave: false, Wall.AddMinutes(-i));
                s.RoomOf = () => (width, height);
                s.Open(saving, Real);
                SaveLoadViewModel m = s.Model;
                s.Chart.Shown = new BitmapImage();
                m.Refresh();
                (View view, FrameworkElement root) = Host("SaveLoad.xaml", m, width, height);
                double time = 0;
                string at = $"{width:0} x {height:0}, {(saving ? "saving" : "loading")}";
                m.Rows[1].SelectCommand.Execute(null);
                m.SaveCommand.Execute(null);
                s.Reread();
                Layout.Settle(view, root, ref time);
                ForgetFallbackScroll();
                Layout.Check(root, at);
                Assert.True(Math.Abs(root.ActualWidth - Math.Min(1400, width)) < 1 && Math.Abs(root.ActualHeight - Math.Min(854, height)) < 1, $"{at}: the view {root.ActualWidth} x {root.ActualHeight}");
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().ToList();
                Assert.True(scrolls.Count == 2, $"{at}: one scroll a column ({scrolls.Count})");
                Assert.True(!scrolls.Any(x => Layout.Descendants(x).OfType<ScrollViewer>().Any()), $"{at}: never one inside another");
                ScrollViewer list = scrolls[0];
                Assert.True(list.ScrollableHeight > 0, $"{at}: the list scrolls");
                List<Button> buttons = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
                Button main = buttons.Single(b => (b.Content as string) == m.MainText);
                Assert.True(Math.Abs(main.ActualHeight - (saving ? 24 : 32)) < 0.5, $"{at}: the main button's height");
                Inside(main, root, $"{at}: {m.MainText}");
                Button delete = buttons.Single(b => (b.Content as string) == "Delete");
                Assert.True(Math.Abs(delete.ActualHeight - 24) < 0.5, $"{at}: Delete 24 high");
                Inside(delete, root, $"{at}: Delete");
                if (saving)
                {
                    TextBox box = Layout.Descendants(root).OfType<TextBox>().Single(Layout.Shown);
                    Assert.True(Math.Abs(box.ActualHeight - 28) < 0.5, $"{at}: the name box 28 high (24 clipped the name)");
                }
                // Only the rows on screen were made, the thumbnails 160 x 90.
                int made = Layout.Descendants(list).OfType<Canvas>().Count();
                Assert.True(made > 0 && made / 2 < m.Rows.Count, $"{at}: a virtual list ({made / 2} of {m.Rows.Count} rows made)");
                List<Border> thumbnails = Layout.Descendants(list).OfType<Border>().Where(b => Math.Abs(b.Width - 160) < 0.5).ToList();
                Assert.True(thumbnails.Count > 0 && thumbnails.All(b => Math.Abs(b.ActualHeight - 90) < 0.5), $"{at}: the thumbnails");
                // The detail's own texts readable: the save's long name wraps, its fields there.
                foreach (string text in new[] { m.Selected.Campaign, m.Selected.Day, m.Selected.Command, m.Selected.Will, m.Selected.Saved })
                    Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => t.Text == text && Layout.Shown(t)), $"{at}: {text} shown");
                // ((1.0.1 save-profiles) The run's header, a row of the list: 28 high, its name whole.)
                TextBlock run = Layout.Descendants(list).OfType<TextBlock>().FirstOrDefault(t => t.Text == m.Groups[0].Name && Layout.Shown(t));
                Assert.True(run != null && run.ActualWidth + run.Margin.Left + run.Margin.Right >= run.DesiredSize.Width - 0.5,
                            $"{at}: the run's header named whole ({m.Groups[0].Name}: {run?.ActualWidth} of {run?.DesiredSize.Width})");
                Border band = Layout.Descendants(list).OfType<Border>().First(b => Math.Abs(b.Height - 28) < 0.5 && Layout.Shown(b));
                Assert.True(Math.Abs(band.ActualHeight - 28) < 0.5, $"{at}: the header 28 high ({band.ActualHeight})");
                NothingLogged(at);
                Directory.Delete(s.Store.Folder, true);
            }
    }

    // No save at all, in the window: the empty line, no detail, nothing logged (its bindings over no selected save).
    public static void TheEmptySaveWindowLaysOut()
    {
        var store = new Store(Real, NewSim());
        var s = new Screen { Store = store, RoomOf = () => (1400, 854) };
        s.Open(saving: true, Real);
        (View view, FrameworkElement root) = Host("SaveLoad.xaml", s.Model, 1400, 854);
        double time = 0;
        Layout.Settle(view, root, ref time);
        ForgetFallbackScroll();
        Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => t.Text == "No saves yet." && Layout.Shown(t)), "the empty line");
        Assert.True(!Layout.Descendants(root).OfType<Button>().Any(b => (b.Content as string) == "Delete" && Layout.Shown(b)), "no Delete");
        NothingLogged("no saves, laid out");
    }

    // The page of the menu: the header, the list, Back.
    public static void TheSavesPageFitsAndBacks()
    {
        foreach ((double width, double height) in Pages)
        {
            Screen s = WithSaves(out CampaignSim sim);
            for (int i = 0; i < 12; i++)
                s.Store.Write($"Save {i}", autosave: false, Wall.AddMinutes(-i));
            s.Open(saving: false, Real);
            int backs = 0;
            var page = new SavesPageViewModel(s.Model, "Dynamic Campaign Mod v1.0", () => backs++);
            (View view, FrameworkElement root) = Host("SavesPage.xaml", page, width, height);
            double time = 0;
            string at = $"the page at {width:0} x {height:0}";
            Layout.Settle(view, root, ref time);
            ForgetFallbackScroll();
            Layout.Check(root, at);
            Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => t.Text == "LOAD CAMPAIGN" && t.FontSize == 36), $"{at}: the title");
            Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => t.Text == "Dynamic Campaign Mod v1.0"), $"{at}: the version");
            Button back = Layout.Descendants(root).OfType<Button>().Single(b => (b.Content as string) == "Back");
            Inside(back, root, $"{at}: Back");
            Button load = Layout.Descendants(root).OfType<Button>().Single(b => (b.Content as string) == "LOAD" && Layout.Shown(b));
            Inside(load, root, $"{at}: LOAD");
            page.BackCommand.Execute(null);
            Assert.True(backs == 1, "Back");
            NothingLogged(at);
            Directory.Delete(s.Store.Folder, true);
        }
    }

    // The start screen at each size and campaign, with NATO's flags and the longest briefing: nothing cut, one scroll, NEXT and Back on screen, the cards
    // side by side; at 1080p no scroll at all; a problem shown.
    public static void TheStartScreenFitsItsSizes()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
            foreach ((double width, double height) in Pages)
            {
                Start s = Opened(id);
                StartScreenViewModel m = s.Model;
                m.Theatre.Command.Execute(null);
                m.Sized(width, height);
                (View view, FrameworkElement root) = Host("StartScreen.xaml", m, width, height);
                double time = 0;
                string at = $"{id} at {width:0} x {height:0}";
                Layout.Settle(view, root, ref time);
                Layout.Check(root, at);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().ToList();
                Assert.True(scrolls.Count == 2, $"{at}: a scroll a column ({scrolls.Count})");
                Assert.True(!scrolls.Any(x => Layout.Descendants(x).OfType<ScrollViewer>().Any()), $"{at}: never one inside another");
                Assert.True(scrolls[1].ScrollableHeight <= 0.5, $"{at}: the cards fit without a scroll ({scrolls[1].ScrollableHeight:0})");
                Button next = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == m.StartCommand);
                Assert.True(next.Height == 44 && Layout.Shown(next), $"{at}: the solo NEXT button");
                Inside(next, root, $"{at}: NEXT");
                Button back = Layout.Descendants(root).OfType<Button>().Single(b => (b.Content as string) == "Back");
                Inside(back, root, $"{at}: Back");
                Assert.True(Math.Abs(back.ActualHeight - 36) < 0.5, $"{at}: Back's height");
                List<Button> cards = Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is StartMode).ToList();
                Assert.True(cards.Count == 2 && Math.Abs(cards[0].ActualWidth - cards[1].ActualWidth) < 1 && cards[0].ActualHeight >= 199, $"{at}: the cards ({cards[0].ActualWidth:0} x {cards[0].ActualHeight:0})");
                foreach (Button card in cards)
                    Inside(card, root, $"{at}: a card");
                // The strip: its texts and four (i)s, a Grid's overflow being no text cut.
                foreach (string word in new[] { "At the start, commanders run", "New to the campaign?", "War will decides the war", "Difficulty", m.DifficultyLine }.Where(w => !m.ComingSoon))
                    // ((A1) "Difficulty" and its line are in the view twice, its own row's and the strip's at the smallest size: the one shown.)
                    Inside(Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == word && Layout.Shown(t)), root, $"{at}: {word}");
                List<ContentControl> infos = Layout.Descendants(root).OfType<ContentControl>().Where(c => c.Width == 14 && Layout.Shown(c)).ToList();
                Assert.True(infos.Count == (m.ComingSoon ? 0 : 3), $"{at}: the (i)s ({infos.Count})");
                foreach (ContentControl info in infos)
                    Inside(info, root, $"{at}: an (i)");
                // The cards' names whole, however narrow.
                foreach (TextBlock name in Layout.Descendants(root).OfType<TextBlock>().Where(t => t.Text == "CAREER - SINGLE PLAYER" || t.Text == "THEATRE COMMANDER"))
                {
                    Point left = name.TranslatePoint(new Point(0, 0), root), right = name.TranslatePoint(new Point(name.ActualWidth, 0), root);
                    Button card = cards.Single(c => (c.DataContext as StartMode).Name == name.Text);
                    Point edge = card.TranslatePoint(new Point(0, 0), root);
                    Assert.True(left.X >= edge.X && right.X <= edge.X + card.ActualWidth, $"{at}: {name.Text} inside its card ({left.X:0}..{right.X:0}, {edge.X:0}..{edge.X + card.ActualWidth:0})");
                }
                if (!m.ComingSoon)
                {
                    Button saves = Layout.Descendants(root).OfType<Button>().Single(b => (b.Content as string) == "All saves");
                    Assert.True(Math.Abs(saves.ActualHeight - 24) < 0.5, $"{at}: All saves");
                    Inside(saves, root, $"{at}: All saves");
                    Inside(Layout.Descendants(root).OfType<Button>().Single(b => (b.Content as string) == "Load" && Layout.Shown(b)), root, $"{at}: Load");
                }
                // The whole briefing, at the end of the column's scroll, and the figures after it.
                TextBlock briefing = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == Campaign(id).description);
                Assert.True(briefing.TextTrimming == TextTrimming.None, $"{at}: the briefing whole");
                ScrollViewer column = scrolls[0];
                column.ScrollToVerticalOffset(column.ScrollableHeight);
                view.Update(time += 0.1);
                FrameworkElement end = (FrameworkElement)Layout.Descendants(column).OfType<ItemsControl>().LastOrDefault(i => i.ItemsSource == m.Facts) ?? briefing;
                double bottom = end.TranslatePoint(new Point(0, end.ActualHeight), column).Y, foot = briefing.TranslatePoint(new Point(0, briefing.ActualHeight), column).Y;
                Assert.True(Math.Max(bottom, foot) <= column.ActualHeight + 0.5, $"{at}: the column's end reachable ({bottom:0}, {foot:0} in {column.ActualHeight:0})");
                NothingLogged(at);
                Directory.Delete(s.Store.Folder, true);
            }
    }

    // Every binding read against its type, with the included styles; the shared brushes; no leftover of the old card; no (n) in a button.
    public static void EveryBindingExists()
    {
        Bindings(ToolsViewModelTests.Xaml("StartScreen.xaml"), typeof(StartScreenViewModel), "StartScreen.xaml",
                 new[] { "StartScreenViewModel.OurFlags", "StartScreenViewModel.Facts", "StartScreenViewModel.Latest", "StartScreenViewModel.RulesNote", "StartScreenViewModel.PresetTip", "StartMode.Lines",
                     "StartMode.Chart", "StartMode.OursMarks", "StartMode.PhotoRank", "StartMode.EdgeThickness", "SideFlag.Tip", "StartFact.Sub", "StartChoice.On",
                     // (The cards' new insides and the Difficulty row.)
                     "StartMode.Rungs", "StartRung.AboveStart", "StartRung.LineAboveVisibility", "StartRung.LineBelowVisibility", "StartRung.Rank", "StartRung.What", "StartRung.Outline", "StartRung.Stars", "StartRung.Start", "StartMode.TopFlag",
                     "StartMode.TheatreLine", "StartMode.Admirals", "StartAdmiral.Portrait", "StartAdmiral.Title", "StartAdmiral.Post", "StartScreenViewModel.Difficulties",
                     "StartScreenViewModel.DifficultyLine", "StartScreenViewModel.DifficultyRowVisibility", "StartScreenViewModel.DifficultyInStripVisibility",
                     "StartScreenViewModel.SinglePlayer", "StartScreenViewModel.Multiplayer", "StartScreenViewModel.ModeNote",
                     "StartScreenViewModel.SharedCommandNote", "StartScreenViewModel.HostSavedCommand" },
                 new[] { "ModeName", "ModeLines", "FlagItem", "SegmentItem", "LadderRung", "CommandFlag" });
        Bindings(ToolsViewModelTests.Xaml("SaveLoad.xaml"), typeof(SaveLoadViewModel), "SaveLoad.xaml",
                 new[] { "SaveLoadViewModel.Context", "SaveLoadViewModel.Intro", "SaveRow.Line", "SaveRow.When", "SaveRow.Crop", "SaveRow.OursMarks", "SaveRow.Will", "SaveRow.WillVisibility", "SaveRow.Saved", "SaveRow.Selected", "SaveRow.Reason", "SaveRow.RowOpacity", "SaveItem.Group", "SaveGroup.Name", "SaveGroup.Sub", "SaveGroup.Expanded", "SaveGroup.ToggleCommand" },
                 new[] { "ChartLayers" });
        Bindings(ToolsViewModelTests.Xaml("SavesPage.xaml"), typeof(SavesPageViewModel), "SavesPage.xaml",
                 new[] { "SavesPageViewModel.Version", "SavesPageViewModel.Saves", "SaveLoadViewModel.Items", "SaveItem.Row", "SaveRow.Name" }, new[] { "ChartLayers" });
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        foreach (string file in new[] { "Start/StartScreen.xaml", "Saves/SaveLoad.xaml", "Saves/SavesPage.xaml" })
        {
            string text = File.ReadAllText(Path.Combine(ui, file));
            Assert.True(!Regex.IsMatch(text, "=\"#[0-9A-Fa-f]{6,8}\""), $"{file}: the shared brushes");
            Assert.True(!Regex.IsMatch(text, "FontSize=\"10\""), $"{file}: no 10 px");
        }
        foreach (string file in new[] { "Start/StartScreenViewModel.cs", "Saves/SaveLoadViewModel.cs" })
            Assert.True(!File.ReadAllText(Path.Combine(ui, file)).Contains("Color.FromArgb"), $"{file}: no colour of its own");
    }

    private static void Bindings(string xaml, Type model, string name, string[] bound, string[] templated)
    {
        XElement root = XDocument.Parse(xaml).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        Dictionary<string, XElement> templates = root.Descendants().Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        Dictionary<string, XElement> styles = root.Descendants().Where(e => e.Name.LocalName == "Style" && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        var missing = new List<string>();
        var seen = new HashSet<string>();
        var walked = new HashSet<string>();
        string Attr(XElement e, string attr) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == attr)?.Value;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=") && !value.Contains("RelativeSource");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

        Type Resolve(Type at, string path, string where)
        {
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at?.Name})");
                    return null;
                }
            }
            for (Type owner = at; owner != null && owner != typeof(object); owner = owner.BaseType)
                seen.Add($"{owner.Name}.{path}");
            return type;
        }

        void Template(string key, XElement inline, Type type, string where)
        {
            XElement template = key.Length > 0 && templates.TryGetValue(key, out XElement found) ? found : inline;
            if (template == null || type == null || !walked.Add($"{(key.Length > 0 ? key : where)}:{type.Name}"))
                return;
            foreach (XElement child in template.Elements())
                Walk(child, type, $"{where}[{type.Name}]");
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources") || at == null)
                return;
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where);
            Type content = null, items = null;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                {
                    if (attribute.Name.LocalName == "Content")
                        content = context;
                    continue;
                }
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "Content")
                    content = type;
                if (attribute.Name.LocalName == "ItemsSource")
                    items = type?.IsGenericType == true ? type.GetGenericArguments()[0] : null;
            }
            if (items != null)
                Template(StaticKey(Attr(e, "ItemTemplate")), e.Elements().FirstOrDefault(c => c.Name.LocalName.EndsWith(".ItemTemplate"))?.Elements().FirstOrDefault(), items, $"{where}/{local}");
            if (content != null)
                Template(StaticKey(Attr(e, "ContentTemplate")), null, content, $"{where}/{local}");
            string style = StaticKey(Attr(e, "Style"));
            for (int guard = 0; style.Length > 0 && styles.TryGetValue(style, out XElement found) && guard < 4; guard++)
            {
                foreach (XElement trigger in found.Descendants().Where(d => d.Name.LocalName == "DataTrigger"))
                    Resolve(context, PathOf(Attr(trigger, "Binding")), $"{where} {style}");
                style = StaticKey(Attr(found, "BasedOn"));
            }
            foreach (XElement child in e.Elements())
                if (!child.Name.LocalName.EndsWith(".ItemTemplate"))
                    Walk(child, context, where);
        }

        Walk(root, model, name);
        Assert.True(missing.Count == 0, $"{name}: bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string one in bound)
            Assert.True(seen.Contains(one), $"{name}: (read against its type: {one})");
        foreach (string key in templated)
            Assert.True(walked.Any(w => w.StartsWith(key + ":")), $"{name}: (the template read: {key}; {string.Join(", ", walked)})");
    }
}
