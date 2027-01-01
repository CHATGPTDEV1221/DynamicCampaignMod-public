using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;

namespace DynamicCampaignMod.UI.Saves
{
    // The saves as the screens see them (Saves/GameSaveStore: Game/Session/Saves): listed off the game's frame, saved, loaded, deleted; null or why not.
    internal interface ISaveStore
    {
        Task<List<SaveEntry>> List();
        string Save(string name, SaveEntry expected);
        string Load(SaveEntry entry);
        string Delete(SaveEntry entry);
    }

    // The theatre's chart (Kit/TheatreChart): null until it is drawn.
    internal interface ITheatreChart
    {
        ImageSource Picture { get; }
    }

    // ((Rework Q4.3) One save of the list: a thumbnail of the theatre round the save's focus, its name, one line (campaign,
    // day, rank, points), when; all the rest in the detail beside the list (Overwrite, Load and Delete there too). Its Geometries are made as
    // the row first shows (a virtual list): a list of hundreds parses no more than the rows on screen.
    public sealed class SaveRow : Observable
    {
        private readonly StartMap.Frame _frame;
        private Geometry _ours, _theirs, _groups;
        private Transform _crop;

        internal SaveRow(SaveEntry entry, StartMap.Frame frame)
        {
            Entry = entry;
            _frame = frame;
        }

        internal SaveEntry Entry { get; }
        public string Name { get; internal set; }
        public string Line { get; internal set; }
        private string _when;
        public string When { get => _when; internal set => Set(ref _when, value); }
        public string Campaign { get; internal set; }
        public string Day { get; internal set; }
        public string Command { get; internal set; }
        public string Will { get; internal set; }
        public Visibility WillVisibility => Will != null ? Visibility.Visible : Visibility.Collapsed;
        public string Points { get; internal set; }
        private string _saved;
        public string Saved { get => _saved; internal set => Set(ref _saved, value); }
        public ICommand SelectCommand { get; internal set; }

        private bool _selected;
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }

        private ImageSource _chart;
        public ImageSource Chart { get => _chart; internal set => Set(ref _chart, value); }

        // ((Rework Q4.3) Another campaign's save in the folder: not on this theatre's chart.)
        internal bool Foreign { get; set; }
        // ((1.0.1 oldSavesGrey) A 0.25 save: greyed, a blank thumbnail, why under its details; Delete only.)
        internal bool Old { get; set; }
        internal bool NoChart => Foreign || Old;
        public double RowOpacity => Old ? 0.45 : 1;
        internal string OverwriteWarning { get; set; }
        public string Reason => Old ? SaveList.OldReason : OverwriteWarning;
        public Visibility ReasonVisibility => Reason != null ? Visibility.Visible : Visibility.Collapsed;
        private SaveMarks Marks => NoChart ? null : Entry.Header.Marks;
        public Geometry OursMarks => _ours ?? (_ours = Parsed(SaveChart.BaseData(_frame, Marks?.Ours)));
        public Geometry TheirsMarks => _theirs ?? (_theirs = Parsed(SaveChart.BaseData(_frame, Marks?.Theirs)));
        public Geometry GroupMarks => _groups ?? (_groups = Parsed(SaveChart.GroupData(_frame, Marks?.Groups)));

        // The chart enlarged round the save's focus, for the row's thumbnail.
        public Transform Crop
        {
            get
            {
                if (_crop == null)
                {
                    (double x, double y) = SaveChart.RowShift(_frame, Marks);
                    var group = new TransformGroup();
                    group.Children.Add(new ScaleTransform((float)SaveChart.RowZoom, (float)SaveChart.RowZoom));
                    group.Children.Add(new TranslateTransform { X = (float)x, Y = (float)y });
                    _crop = group;
                }
                return _crop;
            }
        }

        // ("": an empty path, kept, so that an older save's row doesn't parse it again.)
        internal static Geometry Parsed(string data) => Geometry.Parse(data.Length == 0 ? "M 0,0" : data);

        // ((1.0.1 save-profiles) Its place in the list shown (SaveItem), made once.)
        internal SaveItem Item { get; set; }
    }

    // ((1.0.1 save-profiles) One run's folding header in the save list: "Career · James Harlan", "Commodore, TG 72.1 · 3 saves ·
    // last today 14:20"; a click folds or unfolds it. "From 0.25" in grey.
    public sealed class SaveGroup : Observable
    {
        internal SaveGroup(SaveList.Run run, List<SaveRow> rows)
        {
            Run = run;
            Rows = rows;
            Item = new SaveItem(null, this);
        }

        internal SaveList.Run Run { get; }
        internal List<SaveRow> Rows { get; }
        internal SaveItem Item { get; }
        internal string Key => Run.Key;
        public string Name { get; internal set; }
        private string _sub;
        public string Sub { get => _sub; internal set => Set(ref _sub, value); }
        public Brush NameInk => Run.Kind == SaveList.RunKind.Old ? SaveLook.Grey : SaveLook.White;
        private bool _expanded;
        public bool Expanded { get => _expanded; internal set => Set(ref _expanded, value); }
        public ICommand ToggleCommand { get; internal set; }
        private Thickness _margin;
        public Thickness Margin { get => _margin; internal set => Set(ref _margin, value); }
    }

    // ((1.0.1 save-profiles) A line of the list shown: a run's header or a save. One list, so the headers are rows of the virtual list.)
    public sealed class SaveItem
    {
        internal SaveItem(SaveRow row, SaveGroup group)
        {
            Row = row;
            Group = group;
        }

        public SaveRow Row { get; }
        public SaveGroup Group { get; }
        public Visibility RowVisibility => Row != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GroupVisibility => Group != null ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static class SaveLook
    {
        private static Brush _white, _grey;
        public static Brush White => _white ?? (_white = new SolidColorBrush(GameTheme.HighlightWhite));
        public static Brush Grey => _grey ?? (_grey = new SolidColorBrush(GameTheme.IconGrey));
    }

    // Saving and loading a campaign (0.17), from the game's Escape menu (Save, Load: Game/Patches/PauseMenuPatch), centred over the map as the game's
    // windows are; and (Rework Q4.3) the start screen's All saves, on a menu page of its own (SavesPage.xaml):
    // - Save: a name (the campaign and its date by default: the date when SAVE is pressed, while the name isn't edited) and SAVE; a name already
    //   used asks to press SAVE again to replace it; Overwrite on the selected save, pressed twice, saves over it (never an autosave);
    // - Load: the saves, newest first (autosaves marked); LOAD on the selected one; a save that can't be loaded says why here;
    // - both: Delete, pressed twice.
    // What happened (saved, or why not) shows under the name. ((Rework Q4.3, d4) The list on the left, one line a row with a thumbnail of the theatre,
    // the newest selected; the selected save's details on the right. Cut: the grey lines of each row, Overwrite / Load / Delete on every row, the
    // 640 width. What it does is the (i) now.)
    // The list is read when the window opens and after a save or a delete, never on the windows' refresh, and off the game's frame
    // (ISaveStore.List: the folder isn't read four times a second, and "Sure?" stays): Refresh takes the result when it is done; idle, it
    // compares integers and the chart's reference and makes nothing.
    public sealed class SaveLoadViewModel : ViewModel
    {
        // The window, 1400 x 880, less the window's strip (26).
        internal const double MostWidth = 1400, MostHeight = 854;
        private const string Word = "Sure?";

        private readonly CampaignDefinition _definition;
        private readonly ISaveStore _store;
        private readonly ITheatreChart _chart;
        private readonly Func<DateTime> _now, _wall;
        private readonly Func<(double Width, double Height)> _room;
        private readonly Action _close;
        private readonly StartMap.Frame _frame;
        private string _defaultName, _confirmName;
        private Task<List<SaveEntry>> _listing;
        private ImageSource _shownChart;
        private int _shownDay, _shownRoom;
        private bool _mainArmed, _deleteArmed;
        // ((1.0.1 save-profiles) The run being played (null from the start screen), opened when the window opens; each run's header as the player
        // left it, for the game's session, by campaign and run.)
        private readonly Func<CampaignSave.Header> _playing;
        private bool _openPlaying = true;
        private static readonly Dictionary<string, bool> Folds = new Dictionary<string, bool>();
        private readonly List<SaveGroup> _groups = new List<SaveGroup>();

        internal SaveLoadViewModel(bool saving, CampaignDefinition definition, ISaveStore store, ITheatreChart chart, Func<DateTime> now, Func<DateTime> wall, Action close,
                                   Func<(double Width, double Height)> room, Func<CampaignSave.Header> playing = null, bool hosting = false)
        {
            Hosting = hosting;
            _playing = playing;
            Saving = saving;
            _definition = definition;
            _store = store;
            _chart = chart;
            _now = now;
            _wall = wall;
            _close = close;
            _room = room;
            _frame = SaveChart.FrameOf(definition.bounds);
            _saveName = _defaultName = DefaultName();
            SaveCommand = Command("Save", () => Save(SaveName));
            MainCommand = Command("Load or overwrite", Main);
            DeleteCommand = Command("Delete a save", Delete);
            _shownDay = Day(_wall());
            Fit();
            Reload();
        }

        public bool Hosting { get; }
        public Visibility DeleteVisibility => Hosting ? Visibility.Collapsed : Visibility.Visible;
        public bool Saving { get; }
        public Visibility SaveVisibility => Saving ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LoadVisibility => Saving ? Visibility.Collapsed : Visibility.Visible;
        public string Intro => Hosting ? "Choose a solo or shared Theatre Commander save. Invite the guest after the map opens." : Saving
            ? "Save the campaign as it is now. It is also saved by itself as often as Options, Saves and log says, and before and after every battle (the last three autosaves kept)."
            : "Load a saved campaign. What happened in the campaign running now since it was last saved is lost.";
        public string Context => $"{CampaignDefinition.WithoutPrefix(_definition.name)} · {(Rows.Count == 1 ? "1 save" : $"{Rows.Count} saves")}";

        private double _viewWidth, _viewHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        // (In the window; on the menu page it fills the page: NaN, Auto.)
        private void Fit()
        {
            if (_room == null)
            {
                ViewWidth = ViewHeight = double.NaN;
                return;
            }
            (double width, double height) = _room();
            ViewWidth = Math.Min(MostWidth, width);
            ViewHeight = Math.Min(MostHeight, height);
            _shownRoom = RoomSignature(width, height);
        }

        private static int RoomSignature(double width, double height) => Signature.Mix(Signature.Mix(0, width, 1), height, 1);

        private string _saveName;
        public string SaveName
        {
            get => _saveName;
            set { if (Set(ref _saveName, value)) Disarm(); }
        }

        private void Disarm()
        {
            if (_confirmName != null) Message = "";
            _confirmName = null;
            if (!_mainArmed && !_deleteArmed) return;
            _mainArmed = _deleteArmed = false;
            ButtonsChanged();
        }
        public ICommand SaveCommand { get; }

        private string _message = "";
        public string Message { get => _message; private set { if (Set(ref _message, value)) OnChanged(nameof(MessageVisibility)); } }
        public Visibility MessageVisibility => string.IsNullOrEmpty(_message) ? Visibility.Collapsed : Visibility.Visible;

        public ObservableCollection<SaveRow> Rows { get; } = new ObservableCollection<SaveRow>();
        // ((1.0.1 save-profiles) What the list shows: each run's header, its saves under it while unfolded.)
        public ObservableCollection<SaveItem> Items { get; } = new ObservableCollection<SaveItem>();
        internal IReadOnlyList<SaveGroup> Groups => _groups;
        // (Nothing while the list is read.)
        private bool _incomplete;
        private const string Incomplete = "Some saves could not be read. Reopen Host Saved to refresh the list.";
        public string Empty => _listing != null || Rows.Count != 0 ? "" : _incomplete ? "No readable saves to host." :
            Hosting ? "No compatible Theatre Commander saves for this campaign." : "No saves yet.";
        public Visibility EmptyVisibility => Empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // --- The selected save ---

        private SaveRow _selected;
        public SaveRow Selected
        {
            get => _selected;
            private set
            {
                if (ReferenceEquals(_selected, value) || value != null &&
                    (Hosting || value.Entry.Shared ? !Visible(value) : !Rows.Contains(value)))
                    return;
                Disarm();
                if (_selected != null)
                    _selected.Selected = false;
                bool sharedChoice = Hosting || _selected?.Entry.Shared == true || value?.Entry.Shared == true;
                _selected = value;
                if (sharedChoice && !Saving) Message = NewerSharedSave ? SharedRecovery.NewerSaveMessage : _incomplete ? Incomplete : "";
                if (Saving && value?.Entry.Shared == true && !value.Entry.Header.Autosave)
                    value.OverwriteWarning = SharedNameRefusal(value.Entry.Header.Name);
                if (value != null)
                    value.Selected = true;
                _mainArmed = _deleteArmed = false;
                OnChanged(nameof(Selected));
                OnChanged(nameof(DetailVisibility));
                ButtonsChanged();
            }
        }

        public Visibility DetailVisibility => _selected != null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand MainCommand { get; }
        public ICommand DeleteCommand { get; }
        public string MainText => Hosting ? (_mainArmed ? "CONFIRM RESTORE" : "HOST") :
            !Saving ? "LOAD" : _mainArmed ? Word : "Overwrite";
        public string DeleteText => _deleteArmed ? Word : "Delete";
        // (An autosave isn't written over by hand.) ((1.0.1 oldSavesGrey) Nor a 0.25 save: Delete only.)
        public Visibility OverwriteVisibility => Saving && _selected != null && !_selected.Entry.Retained && !_selected.Entry.Header.Autosave &&
            _selected.Reason == null ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.1 oldSavesGrey) LOAD off on a 0.25 save.)
        private bool NewerSharedSave => !Saving && _selected != null && (Hosting || _selected.Entry.Shared) &&
            SharedRecovery.NewerWriter(_selected.Entry.Header, Plugin.Version);
        private bool Visible(SaveRow row) => _listing == null && row?.Item != null &&
            (Hosting || row.Entry.Shared ? Items.Contains(row.Item) : Rows.Contains(row));
        public bool CanLoad => Visible(_selected) && !_selected.Old && !NewerSharedSave;
        public string LoadTip => NewerSharedSave ? SharedRecovery.NewerSaveMessage :
            Hosting ? "Host this save with shared command of friendly forces." : _selected != null && _selected.Old ? "A save from 0.25 can't be loaded by this version" : "Load this save";

        private void ButtonsChanged()
        {
            OnChanged(nameof(MainText));
            OnChanged(nameof(DeleteText));
            OnChanged(nameof(OverwriteVisibility));
            OnChanged(nameof(CanLoad));
            OnChanged(nameof(LoadTip));
        }

        // Only valid for the synchronous dispatch of this particular confirmed row.
        internal bool Confirming(SaveEntry entry) => Hosting && _mainArmed &&
            _selected?.Entry == entry && entry.RecoveryDigest != null;

        private void Main()
        {
            if (_deleteArmed || _confirmName != null) Disarm();
            SaveRow row = _selected;
            if (!Visible(row) || row.Old)
                return;
            CampaignSave.Header h = row.Entry.Header;
            if (!Saving)
            {
                if (NewerSharedSave)
                {
                    Message = SharedRecovery.NewerSaveMessage;
                    return;
                }
                if (Hosting && row.Entry.RecoveryDigest != null && !_mainArmed)
                {
                    Message = SharedCheckpoint.Warning(row.Entry);
                    _mainArmed = true;
                    ButtonsChanged();
                    return;
                }
                try { Load(row.Entry); }
                finally
                {
                    if (Hosting)
                    {
                        _mainArmed = false;
                        ButtonsChanged();
                    }
                }
                return;
            }
            if (h.Autosave || row.Entry.Retained)
                return;
            if (row.Entry.Shared && SharedNameRefusal(h.Name) is string refusal)
            {
                Message = refusal;
                return;
            }
            if (!_mainArmed)
            {
                _mainArmed = true;
                ButtonsChanged();
                return;
            }
            _confirmName = h.Name;
            Save(h.Name, row.Entry);
        }

        private void Delete()
        {
            if (Hosting) return;
            if (_mainArmed || _confirmName != null) Disarm();
            SaveRow row = _selected;
            if (!Visible(row))
                return;
            if (!_deleteArmed)
            {
                _deleteArmed = true;
                ButtonsChanged();
                return;
            }
            string failed = _store.Delete(row.Entry);
            Message = failed ?? $"'{row.Entry.Header.Name}' deleted.";
            _deleteArmed = false;
            ButtonsChanged();
            Reload(failed);
        }

        // --- The list ---

        private static int Day(DateTime wall) => (int)(wall.Ticks / TimeSpan.TicksPerDay);

        public override void Refresh()
        {
            if (_listing != null && _listing.IsCompleted)
                Take();
            ImageSource chart = _chart?.Picture;
            if (!ReferenceEquals(chart, _shownChart))
            {
                _shownChart = chart;
                foreach (SaveRow row in Rows)
                    row.Chart = row.NoChart ? null : chart;
            }
            // ("today" stays true past midnight.)
            int day = Day(_wall());
            if (day != _shownDay)
            {
                _shownDay = day;
                foreach (SaveRow row in Rows)
                    Dated(row);
                foreach (SaveGroup group in _groups)
                    group.Sub = SaveList.RunLine(group.Run, _definition, _wall());
            }
            if (_room != null)
            {
                (double width, double height) = _room();
                if (RoomSignature(width, height) != _shownRoom)
                    Fit();
            }
        }

        private string _afterListing;

        private void Reload(string notice = null)
        {
            _afterListing = notice;
            _confirmName = null;
            _mainArmed = _deleteArmed = false;
            _listing = _store.List();
            ButtonsChanged();
            OnChanged(nameof(Empty));
            OnChanged(nameof(EmptyVisibility));
        }

        // The list read: its rows, the one selected kept if it is still there, else the newest.
        private void Take()
        {
            Task<List<SaveEntry>> done = _listing;
            _listing = null;
            _incomplete = Hosting && !done.IsCanceled && !done.IsFaulted &&
                done.Result is CampaignSlots.HostList { Incomplete: true };
            string slot = _selected?.Entry.Slot;
            string folder = _selected?.Entry.Folder;
            bool again = slot != null;
            Selected = null;
            Rows.Clear();
            if (done.IsFaulted || done.IsCanceled)
            {
                Exception e = done.Exception?.GetBaseException();
                Plugin.Log.LogError($"Listing the saves: {e}");
                Message = $"The saves could not be listed: {e?.Message}";
            }
            else
            {
                foreach (SaveEntry entry in done.Result)
                    if (Hosting ? SharedRecovery.CanHost(_definition, entry) : entry.RecoveryDigest == null) Rows.Add(Row(entry));
            }
            Grouped();
            SaveRow keep = null;
            foreach (SaveRow row in Rows)
                if (row.Entry.Slot == slot && row.Entry.Folder == folder)
                    keep = row;
            // ((1.0.1 save-profiles) Else the newest one shown (the run being played opens). ((Package 3, S6) Never one hidden in a folded
            // run: a list of one run all folded (only 0.25 saves, say) opens it; several, all folded, select none.)
            if (keep != null && !Items.Contains(keep.Item))
                keep = null;
            if (keep == null && !Items.Any(i => i.Row != null) && _groups.Count == 1 && _groups[0].Rows.Count > 0)
                Unfold(_groups[0], true);
            // Hosting always requires a deliberate choice, even with only one save.
            Selected = Hosting ? null : keep ?? Items.FirstOrDefault(i => i.Row != null)?.Row;
            if (_afterListing != null && !done.IsFaulted && !done.IsCanceled) Message = _afterListing;
            else if (_incomplete) Message = Incomplete;
            else if (Message == Incomplete) Message = "";
            ButtonsChanged();
            _afterListing = null;
            OnChanged(nameof(Context));
            OnChanged(nameof(Empty));
            OnChanged(nameof(EmptyVisibility));
            // ((Rework Q4.3) The list made anew stands at its top: the selection shown again (Saves/SaveListScroll).)
            if (again && _selected?.Item != null && Items.IndexOf(_selected.Item) is int at && at >= 0)
                KeptSelection?.Invoke(at);
        }

        // ((1.0.1 save-profiles) The rows by run (SaveList.Runs): a header each, unfolded as the player left it (the run being played opened as
        // the window opens, the saves from 0.25 folded until opened), then what the list shows.
        private void Grouped()
        {
            _groups.Clear();
            var rowOf = new Dictionary<SaveEntry, SaveRow>();
            foreach (SaveRow row in Rows)
                rowOf[row.Entry] = row;
            CampaignSave.Header playing = null;
            if (_openPlaying && _playing != null)
            {
                try
                {
                    playing = _playing();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Save list: the run being played not told ({e.Message}).");
                }
            }
            DateTime now = _wall();
            foreach (SaveList.Run run in SaveList.Runs(Rows.Select(r => r.Entry), _definition, playing))
            {
                var group = new SaveGroup(run, run.Saves.Select(e => rowOf[e]).ToList())
                {
                    Name = SaveList.RunName(run, _definition),
                    Sub = SaveList.RunLine(run, _definition, now),
                    Margin = new Thickness(0, _groups.Count == 0 ? 0 : 6, 0, 0),
                };
                string fold = $"{_definition.Id}|{run.Key}";
                group.Expanded = run.Playing && _openPlaying || (Folds.TryGetValue(fold, out bool open) ? open : run.Kind != SaveList.RunKind.Old);
                Folds[fold] = group.Expanded;
                group.ToggleCommand = Command("Fold a run's saves", () =>
                {
                    if (_listing != null || !_groups.Contains(group)) return;
                    Unfold(group, !group.Expanded);
                    // ((Package 3, S6) The selection folded away: the first save still shown instead, else none.)
                    if (_selected != null && !Items.Contains(_selected.Item))
                    {
                        Selected = Hosting ? null : Items.FirstOrDefault(i => i.Row != null)?.Row;
                        // ((1.0.1, package 3) And scrolled into view (Saves/SaveListScroll), the list's scroll otherwise kept.)
                        if (_selected?.Item != null && Items.IndexOf(_selected.Item) is int at && at >= 0)
                            KeptSelection?.Invoke(at);
                    }
                });
                _groups.Add(group);
            }
            if (playing != null)
                _openPlaying = false;
            Shown();
        }

        // ((Package 3, S6) A run folded or opened: only its rows taken out of or put back into the list shown, after its header, so the
        // list keeps its scroll (a list made anew stands at its top); remembered as the player left it.)
        private void Unfold(SaveGroup group, bool open)
        {
            if (group.Expanded == open)
                return;
            group.Expanded = open;
            Folds[$"{_definition.Id}|{group.Key}"] = open;
            int at = Items.IndexOf(group.Item);
            if (at < 0)
                return;
            if (open)
                for (int i = 0; i < group.Rows.Count; i++)
                    Items.Insert(at + 1 + i, group.Rows[i].Item);
            else
                for (int i = 0; i < group.Rows.Count && at + 1 < Items.Count && Items[at + 1].Row != null; i++)
                    Items.RemoveAt(at + 1);
        }

        // The list shown made again (a list read): the headers and the unfolded runs' rows, each line made once.
        private void Shown()
        {
            Items.Clear();
            foreach (SaveGroup group in _groups)
            {
                Items.Add(group.Item);
                if (group.Expanded)
                    foreach (SaveRow row in group.Rows)
                        Items.Add(row.Item);
            }
        }

        // The row to bring into view after a list read again.
        internal event Action<int> KeptSelection;

        private string DefaultName() => $"{_definition.name}, {TimeText.Dated(_now())}";

        private SaveRow Row(SaveEntry entry)
        {
            CampaignSave.Header h = entry.Header;
            bool ours = SaveList.Ours(h, _definition), old = CampaignSave.Old(h);
            var row = new SaveRow(entry, _frame)
            {
                Foreign = !ours,
                Old = old,
                Name = (Hosting ? (entry.Shared ? "Multiplayer · " : "Solo or legacy · ") : "") +
                    (entry.Retained ? "Interrupted save · " : "") +
                    (Hosting && entry.RecoveryDigest != null ? "Recover battle · " : "") +
                    (h.Note == CampaignSlots.ExitNote && h.SharedRun != null ? "Save & Exit · " + CampaignSlots.Label(h.SharedRun) : SaveList.Name(h)),
                Line = SaveList.Line(h, _definition),
                Campaign = SaveList.CampaignName(h, _definition),
                Day = ours ? $"{SaveList.Day(h, _definition)} · {TimeText.Dated(h.CampaignTime)}" : TimeText.Dated(h.CampaignTime),
                Command = SaveList.Command(h),
                Will = SaveList.Will(h),
                // ((Rework G) No renown on a Career save's row.)
                Points = h.Career ? $"{h.Points:N0}" : $"{h.Points:N0} · renown {h.Renown:N0}",
                Chart = ours && !old ? _shownChart : null,
            };
            Dated(row);
            row.SelectCommand = Command("Select a save", () => Selected = row);
            row.Item = new SaveItem(row, null);
            return row;
        }

        private void Dated(SaveRow row)
        {
            CampaignSave.Header h = row.Entry.Header;
            row.When = SaveList.When(h.SavedAt, _wall());
            row.Saved = row.When + (string.IsNullOrEmpty(h.ModVersion) ? "" : $" · mod {h.ModVersion}");
        }

        // Overwrite and typed SAVE honor the same reserved names and confirmed slot.
        private string SharedNameRefusal(string name)
        {
            if ((_playing?.Invoke()?.SharedRun != null || Rows.Any(r => r.Entry.Header.SharedRun != null)) &&
                string.Equals(name, CampaignSlots.ExitName, StringComparison.OrdinalIgnoreCase))
                return "This name is reserved for Save & Exit. Choose another name.";
            if (CampaignSlots.Ambiguous(Rows.Select(r => r.Entry), name, Plugin.Version, _definition))
                return CampaignSlots.AmbiguousName;
            return Rows.Any(r => r.Entry.Shared && !r.Entry.Retained && string.Equals(r.Entry.Header.Name, name, StringComparison.OrdinalIgnoreCase)
                && CampaignSlots.Reserved(r.Entry, Plugin.Version, _definition))
                ? "A shared save with this name is protected. Choose a different name." : null;
        }

        private void Save(string name, SaveEntry selected = null)
        {
            if (Hosting) return;
            if (selected == null && (_mainArmed || _deleteArmed)) Disarm();
            // (A list still being read: known first, for the question below.)
            if (_listing != null)
            {
                ((IAsyncResult)_listing).AsyncWaitHandle.WaitOne();
                Take();
            }
            // The default name untouched: the time it is saved at, not when the window opened.
            if (selected == null && name == _defaultName)
            {
                name = _defaultName = _saveName = DefaultName();
                OnChanged(nameof(SaveName));
            }
            name = (name ?? "").Trim();
            if (SharedNameRefusal(name) is string refusal)
            {
                Message = refusal;
                return;
            }
            if (name.Length > 0 && !string.Equals(_confirmName, name, StringComparison.OrdinalIgnoreCase)
                && Rows.Any(r => !r.Entry.Retained && !r.Entry.Header.Autosave && string.Equals(r.Entry.Header.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                _confirmName = name;
                Message = $"A save named '{name}' exists: press SAVE again to replace it.";
                return;
            }
            var expected = selected ?? Rows.FirstOrDefault(r => !r.Entry.Retained && !r.Entry.Header.Autosave &&
                string.Equals(r.Entry.Header.Name, name, StringComparison.OrdinalIgnoreCase))?.Entry;
            string failed = _store.Save(name, expected);
            _confirmName = null;
            _mainArmed = false;
            Message = failed ?? $"Saved as '{name}'.";
            ButtonsChanged();
            Reload(failed);
        }

        private void Load(SaveEntry entry)
        {
            string failed;
            try
            {
                failed = _store.Load(entry);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Loading '{entry.Header.Name}': {e}");
                failed = $"The save could not be loaded: {e.Message}";
            }
            if (failed == null)
                _close();
            else Refused(failed);
        }

        // ((Audit L22) A load refused later, under the game's load screen (the start screen's All saves: UI/Start/StartScreen.StartLoads):
        // why, on the page as it comes back.)
        internal void Refused(string why)
        {
            // Relist a versioned selection. A general error on an unselected
            // page (such as an unavailable campaign) is not a file change.
            if (Hosting || _selected?.Entry.Revision != null)
            {
                Reload(why);
                ButtonsChanged();
            }
            Message = why;
        }
    }

    // ((Rework Q4.3) The start screen's All saves: the list on a page of the game's menu, Back to the start screen (a page for the game, as
    // the start screen is). Bound by SavesPage.xaml.
    public sealed class SavesPageViewModel : Observable, IMenuSystemPage
    {
        internal SavesPageViewModel(SaveLoadViewModel saves, string version, Action back)
        {
            Saves = saves;
            Version = version;
            BackCommand = new DelegateCommand(_ => back());
        }

        public string Title => Saves.Hosting ? "HOST SAVED CAMPAIGN" : "LOAD CAMPAIGN";
        public SaveLoadViewModel Saves { get; }
        public string Version { get; }
        public ICommand BackCommand { get; }

        // IMenuSystemPage
        public object PreviousWindow { get; set; }
        public LanguageResourceHandler LanguageResourceHandler => Singleton<LanguageResourceHandler>.Instance;
    }
}
