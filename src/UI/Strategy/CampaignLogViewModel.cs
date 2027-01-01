using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Strategy
{
    // A line of the loss or kill log (Core/State/CampaignLog.LogEntry), kept by its entry's number (Core/Sim/RowSync): the log only grows, so
    // a kept line's text never changes. ((Rework Q1.4, view 6) As the Fleet's unit rows: the game's profile 96 x 38 (its type's letters where
    // the game has none, or where the log has no unit file: an older save's, an enemy never identified), the flag, the name; the class with the
    // unit reference's Ref; Report where its battle's report is kept.)
    public sealed class LogLine : FleetPictureRow
    {
        internal int Seq;
        public string When { get; internal set; }
        public string WhenTip { get; internal set; }
        public string Class { get; internal set; }
        public string Where { get; internal set; }
        public string Event { get; internal set; }
        public string Credit { get; internal set; }
        public string Tip { get; internal set; }
        // ((Q1.4) Report while its report is kept (one of the last Battles.ReportsKept): gone, the kept row loses it in place.)
        internal int Engagement;
        private ICommand _report;
        public ICommand ReportCommand
        {
            get => _report;
            internal set
            {
                if (Set(ref _report, value))
                    OnChanged(nameof(ReportVisibility));
            }
        }
        public Visibility ReportVisibility => ReportCommand != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // A line of the honours table (Core/State/CampaignLog.UnitHonours), kept by the unit's key, its figures updated in place.
    public sealed class HonoursLine : FleetPictureRow
    {
        internal string Key;
        // (The unit file and nation its picture and flag were looked up for.)
        internal string PictureIni, PictureNation;
        private string _rank, _class, _kills, _battles, _weapons, _status, _tip;
        private bool _lost;
        public string Rank { get => _rank; internal set => Set(ref _rank, value); }
        public string Class { get => _class; internal set => Set(ref _class, value); }
        public string Kills { get => _kills; internal set => Set(ref _kills, value); }
        public string Battles { get => _battles; internal set => Set(ref _battles, value); }
        public string Weapons { get => _weapons; internal set => Set(ref _weapons, value); }
        public string Status { get => _status; internal set => Set(ref _status, value); }
        // (Lost: its "sunk 12 May" in the enemy's red.)
        public bool Lost { get => _lost; internal set => Set(ref _lost, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }

        internal void Fill(UnitHonours honours, int rank)
        {
            Rank = $"{rank}";
            Class = honours.Class;
            Kills = $"{honours.Kills}";
            Battles = $"{honours.Battles}";
            Weapons = CampaignLogs.WeaponsOf(honours, 3);
            bool ship = honours.Kind != RecapKind.Aircraft;
            Status = honours.LostAt is DateTime lost ? $"{(ship ? "sunk" : "lost")} {TimeText.Day(lost)}" : ship ? "afloat" : "in service";
            Lost = honours.LostAt != null;
            var lines = new List<string> { $"{honours.Name} ({honours.Class}): {honours.Kills} kill{(honours.Kills == 1 ? "" : "s")} in {honours.Battles} battle{(honours.Battles == 1 ? "" : "s")} and strike{(honours.Battles == 1 ? "" : "s")}." };
            if (honours.Weapons.Count > 0)
                lines.Add("Weapons: " + CampaignLogs.WeaponsOf(honours, int.MaxValue) + ".");
            if (honours.Fought.Count > 0)
                lines.Add((honours.Battles > honours.Fought.Count ? $"The last {honours.Fought.Count}:\n" : "") + string.Join("\n", honours.Fought));
            if (honours.LostAt != null)
                lines.Add($"Lost: {honours.LostIn}.");
            Tip = string.Join("\n", lines);
        }
    }

    // (0.26, auto-resolve step 4) A battle of the battle history (the Battles tab): when, where (an air strike by its base), its result as a
    // tag (VICTORY, DEFEAT, DRAW; an air strike STRIKE), each side's losses as its report lists them (under the fog, only what we saw), its one
    // line as a tip (Sim/BattleLogs.OneLine), Report to open it again (the window put away).
    public sealed class BattleLine
    {
        internal int Key;
        public string When { get; internal set; }
        public string WhenTip { get; internal set; }
        public string Name { get; internal set; }
        public string Result { get; internal set; }
        // (The tag's colour: green won, the enemy's red lost, grey a draw, the game's sand a strike.)
        public Brush ResultBrush { get; internal set; }
        public string Lost { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand ReportCommand { get; internal set; }
    }

    // (0.25, Batch 10: a detailed, separate sub-panel in the Victory panel) The campaign's log unit by unit on the Victory window's Losses,
    // Kills, Honours and Battles tabs (Core/Sim/CampaignLogs, VictoryList).
    // ((Rework Q1.4) One table look for the four: sortable heads (each column, again the other way), the
    // game's profile and flag per unit with Ref where a class is named, Report where its battle's report is kept, the kind as a segmented switch
    // (All / Ships / Aircraft / Ashore; the honours without Ashore, the battles All / Battles / Air strikes) and the nation as another (All and up
    // to three, the most frequent, where the log has two or more), the page control (1-40 of 112, Newer, Older); each tab keeps its own filters,
    // order and page. Built only for the page shown, only when the log, the reports, a filter, the order or the page changed (an integer
    // signature, ViewSignature), its rows kept in place (RowSync). The cuts: the filter bar's own look, the Summary prose and the Note.)
    public sealed class CampaignLogViewModel : Observable
    {
        public const int PageSize = VictoryList.LogPage;
        // The tabs it fills (VictoryPanelViewModel's).
        public const int LossesTab = 1, KillsTab = 2, HonoursTab = 3, BattlesTab = 4;

        private static readonly Brush Won = new SolidColorBrush(Color.FromArgb(255, 0x63, 0xB9, 0x70)), Defeat = new SolidColorBrush(Color.FromArgb(255, 0xD3, 0x5B, 0x55)),
            Even = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1)), Strike = new SolidColorBrush(Color.FromArgb(255, 0xD5, 0xA8, 0x76));

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        // Each tab's own (index 1-4): its kind, nation (null: all), column, the other way, page.
        private readonly LogKind[] _kind = new LogKind[5];
        private readonly string[] _nation = new string[5];
        private readonly LogSort[] _sort = { LogSort.When, LogSort.When, LogSort.When, LogSort.Rank, LogSort.When };
        private readonly bool[] _reversed = new bool[5];
        private readonly int[] _page = new int[5];
        private readonly List<SwitchChoice>[] _kinds = new List<SwitchChoice>[5];
        private readonly List<string>[] _nations = { null, new List<string>(), new List<string>(), new List<string>(), new List<string>() };
        private readonly ViewSignature _signature = new ViewSignature(), _totalsSignature = new ViewSignature();
        private int _tab = LossesTab;
        private Dictionary<int, BattleReport> _reports = new Dictionary<int, BattleReport>();
        // (How many pages were built: the tests' idle-tick check.)
        internal int Builds;

        internal CampaignLogViewModel(CampaignSim sim, IFleetPictures pictures)
        {
            _sim = sim;
            _pictures = pictures;
            for (int tab = LossesTab; tab <= BattlesTab; tab++)
            {
                int at = tab;
                var kinds = new List<SwitchChoice>();
                foreach (var (kind, name, tip) in tab == BattlesTab
                             ? new[] { (LogKind.All, "All", "Every battle and air strike"), (LogKind.Ships, "Battles", "Only the battles"), (LogKind.Aircraft, "Air strikes", "Only the air strikes on bases") }
                             : tab == HonoursTab
                                 ? new[] { (LogKind.All, "All", "Every unit"), (LogKind.Ships, "Ships", "Only ships and submarines"), (LogKind.Aircraft, "Aircraft", "Only squadrons and air wings") }
                                 : new[] { (LogKind.All, "All", "Every kind"), (LogKind.Ships, "Ships", "Only ships and submarines"), (LogKind.Aircraft, "Aircraft", "Only aircraft"),
                                           (LogKind.Ashore, "Ashore", "Only defences and units ashore") })
                {
                    LogKind chosen = kind;
                    kinds.Add(new SwitchChoice(name, Command($"Victory filter {name}", () => Filter(at, chosen)), tip, kind == LogKind.All));
                }
                _kinds[tab] = kinds;
            }
            NewerCommand = Command("Victory log page", () => Turn(-1));
            OlderCommand = Command("Victory log page", () => Turn(1));
            WhenSortCommand = SortCommand(LogSort.When);
            NameSortCommand = SortCommand(LogSort.Name);
            ClassSortCommand = SortCommand(LogSort.Class);
            WhereSortCommand = SortCommand(LogSort.Where);
            EventSortCommand = SortCommand(LogSort.Event);
            CreditSortCommand = SortCommand(LogSort.Credit);
            KillsSortCommand = SortCommand(LogSort.Kills);
            BattlesSortCommand = SortCommand(LogSort.Battles);
            ResultSortCommand = SortCommand(LogSort.Result);
            WeaponsSortCommand = SortCommand(LogSort.Weapons);
            NowSortCommand = SortCommand(LogSort.Now);
            LostSortCommand = SortCommand(LogSort.Lost);
        }

        // Opens a report again (CampaignUI.OpenReport: the window put away first).
        internal Action<BattleReport> OpenReport;

        private static ICommand Command(string what, Action action) => new DelegateCommand(_ =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{what}: {e}");
            }
        });

        // ---- The filters, the order, the page ----

        public List<SwitchChoice> KindChoices => _kinds[_tab];
        public List<SwitchChoice> NationChoices { get; private set; } = new List<SwitchChoice>();
        public Visibility NationVisibility => NationChoices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        private string _pageText = "", _empty = "";
        private bool _canNewer, _canOlder;
        public string PageText { get => _pageText; private set => Set(ref _pageText, value); }
        public bool CanNewer { get => _canNewer; private set => Set(ref _canNewer, value); }
        public bool CanOlder { get => _canOlder; private set => Set(ref _canOlder, value); }
        public ICommand NewerCommand { get; }
        public ICommand OlderCommand { get; }
        public string Empty
        {
            get => _empty;
            private set
            {
                if (Set(ref _empty, value ?? ""))
                    OnChanged(nameof(EmptyVisibility));
            }
        }
        public Visibility EmptyVisibility => _empty.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // (The rule the Note spelt out, in the filter bar's (i).)
        public string LogTip { get; private set; } = "";

        public ICommand WhenSortCommand { get; }
        public ICommand NameSortCommand { get; }
        public ICommand ClassSortCommand { get; }
        public ICommand WhereSortCommand { get; }
        public ICommand EventSortCommand { get; }
        public ICommand CreditSortCommand { get; }
        // (The honours' KILLS head sorts as ranked: most kills, then battles; the "#" is the rank itself.)
        public ICommand KillsSortCommand { get; }
        public ICommand BattlesSortCommand { get; }
        public ICommand ResultSortCommand { get; }
        // ((Q1.4: every head sorts) The honours' weapons fired and NOW, the battles' LOST.)
        public ICommand WeaponsSortCommand { get; }
        public ICommand NowSortCommand { get; }
        public ICommand LostSortCommand { get; }
        public string WeaponsTag => Tag(LogSort.Weapons);
        public string NowTag => Tag(LogSort.Now);
        public string LostTag => Tag(LogSort.Lost);
        // A head's arrow: "down" for its first order where that is newest or most first, "up" for A to Z; the other way after a second press.
        public string WhenTag => Tag(LogSort.When);
        public string NameTag => Tag(LogSort.Name);
        public string ClassTag => Tag(LogSort.Class);
        public string WhereTag => Tag(LogSort.Where);
        public string EventTag => Tag(LogSort.Event);
        public string CreditTag => Tag(LogSort.Credit);
        public string KillsTag => Tag(LogSort.Kills);
        public string BattlesTag => Tag(LogSort.Battles);
        public string ResultTag => Tag(LogSort.Result);

        private string Tag(LogSort sort)
        {
            LogSort shown = _sort[_tab] == LogSort.Kills ? LogSort.Rank : _sort[_tab];
            if (sort == LogSort.Kills)
                sort = LogSort.Rank;
            if (shown != sort)
                return null;
            bool firstDown = sort == LogSort.When || sort == LogSort.Rank || sort == LogSort.Battles || sort == LogSort.Result || sort == LogSort.Weapons || sort == LogSort.Lost;
            return firstDown != _reversed[_tab] ? "down" : "up";
        }

        private ICommand SortCommand(LogSort sort) => Command("Victory log sort", () =>
        {
            LogSort was = _sort[_tab] == LogSort.Kills ? LogSort.Rank : _sort[_tab], now = sort == LogSort.Kills ? LogSort.Rank : sort;
            _reversed[_tab] = was == now && !_reversed[_tab];
            _sort[_tab] = now;
            _page[_tab] = 0;
            TagsChanged();
            Changed?.Invoke();
        });

        private void TagsChanged()
        {
            foreach (string name in new[] { nameof(WhenTag), nameof(NameTag), nameof(ClassTag), nameof(WhereTag), nameof(EventTag), nameof(CreditTag), nameof(KillsTag),
                         nameof(BattlesTag), nameof(ResultTag), nameof(WeaponsTag), nameof(NowTag), nameof(LostTag) })
                OnChanged(name);
        }

        private void Filter(int tab, LogKind kind)
        {
            _kind[tab] = kind;
            _page[tab] = 0;
            foreach (SwitchChoice choice in _kinds[tab])
                choice.On = choice.Name == KindName(tab, kind);
            Changed?.Invoke();
        }

        private string KindName(int tab, LogKind kind)
        {
            int i = (int)kind;
            return i < _kinds[tab].Count ? _kinds[tab][i].Name : "";
        }

        private void Turn(int by)
        {
            _page[_tab] = Math.Max(0, _page[_tab] + by);
            Changed?.Invoke();
        }

        // Told when a filter, the order or the page changed (the Victory window refreshes at once).
        internal Action Changed;

        // The tab chosen (1-4): its own filters, order and page shown.
        internal void ForTab(int tab)
        {
            if (tab < LossesTab || tab > BattlesTab || tab == _tab)
                return;
            _tab = tab;
            OnChanged(nameof(KindChoices));
            NationChoices = Nations(tab);
            OnChanged(nameof(NationChoices));
            OnChanged(nameof(NationVisibility));
            TagsChanged();
            _signature.Reset();
        }

        // ---- The rows ----

        public ObservableCollection<LogLine> Losses { get; } = new ObservableCollection<LogLine>();
        public ObservableCollection<LogLine> Kills { get; } = new ObservableCollection<LogLine>();
        public ObservableCollection<HonoursLine> Honours { get; } = new ObservableCollection<HonoursLine>();
        public ObservableCollection<BattleLine> Battles { get; } = new ObservableCollection<BattleLine>();

        // ---- The totals (the header's boxes and the tabs' counts: VictoryPanelViewModel) ----

        internal (int Ships, int Submarines, int Aircraft, int Ashore) LostUnits, KilledUnits;
        internal int LossLines, KillLines, UnitsFought, UnitsLost, ReportsKept, StrikesKept;
        internal UnitHonours Top;

        // The log's and the reports' version, as the totals were counted (VictoryPanelViewModel's header compares it).
        internal int TotalsVersion;

        private void Totals(CampaignState state, CampaignLog log)
        {
            TotalsVersion++;
            Builds++;
            LostUnits = VictoryList.Units(log.Losses);
            KilledUnits = VictoryList.Units(log.Kills);
            LossLines = log.Losses.Count;
            KillLines = log.Kills.Count;
            UnitsFought = log.Honours.Count;
            UnitsLost = 0;
            Top = null;
            foreach (UnitHonours honours in log.Honours.Values)
            {
                if (honours.LostAt != null)
                    UnitsLost++;
                if (Top == null || honours.Kills > Top.Kills || honours.Kills == Top.Kills && honours.Battles > Top.Battles)
                    Top = honours;
            }
            ReportsKept = StrikesKept = 0;
            _reports = new Dictionary<int, BattleReport>();
            foreach (BattleReport report in state.Reports)
                if (report.PlayerSideId == state.PlayerSideId && report.Player != null)
                {
                    ReportsKept++;
                    if (report.IsStrike)
                        StrikesKept++;
                    _reports[report.EngagementId] = report;
                }
            for (int tab = LossesTab; tab <= HonoursTab; tab++)
            {
                var nations = new List<string>();
                if (tab == HonoursTab)
                    foreach (UnitHonours honours in log.Honours.Values)
                        nations.Add(honours.Nation);
                else
                    foreach (LogEntry entry in tab == LossesTab ? log.Losses : log.Kills)
                        nations.Add(entry.Nation);
                List<string> found = VictoryList.Nations(nations);
                if (!SameList(found, _nations[tab]))
                {
                    _nations[tab] = found;
                    if (_nation[tab] != null && !found.Contains(_nation[tab]))
                        _nation[tab] = null;
                    if (tab == _tab)
                    {
                        NationChoices = Nations(tab);
                        OnChanged(nameof(NationChoices));
                        OnChanged(nameof(NationVisibility));
                    }
                }
            }
        }

        private static bool SameList(List<string> a, List<string> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }

        // A tab's nation switch: All and its nations (none: hidden).
        private List<SwitchChoice> Nations(int tab)
        {
            var choices = new List<SwitchChoice>();
            if (tab == BattlesTab || _nations[tab].Count == 0)
                return choices;
            choices.Add(new SwitchChoice("All", Command("Victory nation All", () => Nation(tab, null)), "Every nation", _nation[tab] == null));
            foreach (string nation in _nations[tab])
            {
                string chosen = nation;
                choices.Add(new SwitchChoice(VictoryList.NationLabel(nation), Command($"Victory nation {nation}", () => Nation(tab, chosen)),
                                             $"Only {CareerRecord.NationName(nation)}'s", _nation[tab] == nation));
            }
            return choices;
        }

        private void Nation(int tab, string nation)
        {
            _nation[tab] = nation;
            _page[tab] = 0;
            for (int i = 0; i < NationChoices.Count; i++)
                NationChoices[i].On = i == 0 ? nation == null : _nations[tab][i - 1] == nation;
            Changed?.Invoke();
        }

        // Each tick while a log tab shows: the totals when the log or the reports changed; the tab's page when they, a filter, the order or
        // the page changed.
        internal void Refresh(int tab)
        {
            CampaignState state = _sim.State;
            CampaignLog log = state.Log ?? Blank;
            int reports = state.Reports.Count, last = reports > 0 ? state.Reports[reports - 1].EngagementId : 0, first = reports > 0 ? state.Reports[0].EngagementId : 0;
            if (_totalsSignature.Begin().Add(log.Version).Add(log.Losses.Count).Add(log.Kills.Count).Add(reports).Add(last).Add(first).Changed())
                Totals(state, log);
            if (tab < LossesTab || tab > BattlesTab)
                return;
            ForTab(tab);
            int nation = _nation[tab] == null ? -1 : _nations[tab].IndexOf(_nation[tab]);
            if (!_signature.Begin().Add(tab).Add((int)_kind[tab]).Add(nation).Add((int)_sort[tab]).Add(_reversed[tab]).Add(_page[tab]).Add(TotalsVersion).Changed())
                return;
            Builds++;
            int total;
            if (tab == HonoursTab)
                total = FillHonours(log);
            else if (tab == BattlesTab)
                total = FillBattles(state);
            else
                total = FillLog(state, log, tab == LossesTab);
            PageText = total <= PageSize ? "" : VictoryList.PageText(_page[tab], PageSize, total);
            CanNewer = _page[tab] > 0;
            CanOlder = (_page[tab] + 1) * PageSize < total;
            bool filtered = _kind[tab] != LogKind.All || _nation[tab] != null;
            Empty = total > 0 ? "" : filtered ? "None of this kind."
                : tab == LossesTab ? "None lost yet." : tab == KillsTab ? "None destroyed yet." : tab == HonoursTab ? "None has fought yet."
                : "No battle yet: each battle and air strike is listed once its report is in.";
            LogTip = tab == BattlesTab
                ? _sim.GuestView ? $"Latest {Core.Multiplayer.MapBriefing.SharedReports} shared battle reports. Open a report for details."
                : $"Our battles and air strikes, the last {Core.Sim.Battles.ReportsKept} kept. Report opens one again; an auto-resolved battle's has its exchange salvo by salvo."
                : CampaignLogs.Note(state) + (tab == HonoursTab ? " Unit citations are not shown here: the awards go to the task forces and the commander (the Career record)." : "");
            OnChanged(nameof(LogTip));
        }

        private static readonly CampaignLog Blank = new CampaignLog();

        // The tab's page of the loss or kill log; the total of its filter.
        private int FillLog(CampaignState state, CampaignLog log, bool losses)
        {
            int tab = losses ? LossesTab : KillsTab;
            List<LogEntry> entries = VictoryList.Sorted(losses ? log.Losses : log.Kills, _kind[tab], _nation[tab], _sort[tab], _reversed[tab]);
            int total = entries.Count;
            _page[tab] = Math.Min(_page[tab], VictoryList.LastPage(total, PageSize));
            var page = entries.GetRange(_page[tab] * PageSize, Math.Max(0, Math.Min(PageSize, total - _page[tab] * PageSize)));
            RowSync.Sync(losses ? Losses : Kills, page, r => r.Seq, e => e.Seq, e => Line(state, e, losses), (r, e) => Report(r));
            return total;
        }

        private LogLine Line(CampaignState state, LogEntry entry, bool loss)
        {
            string units = CampaignLogs.Units(entry);
            string whose = string.Join(" · ", NotEmpty(entry.Class, entry.Unit));
            var line = new LogLine
            {
                Seq = entry.Seq,
                When = VictoryList.When(state, entry.When),
                WhenTip = TimeText.Dated(entry.When),
                Name = units,
                Class = loss ? whose : entry.Unit ?? "",
                Where = entry.Place ?? "",
                Event = entry.Event ?? "",
                Credit = string.IsNullOrEmpty(entry.Credit) ? "—" : entry.Credit,
                Tip = loss ? $"{units}{(whose.Length > 0 ? $" ({whose})" : "")}: {entry.Event}, {entry.Place}, {TimeText.Dated(entry.When)}."
                    : $"{units}{(string.IsNullOrEmpty(entry.Unit) ? "" : $" ({entry.Unit})")}: {entry.Event}, {entry.Place}, {TimeText.Dated(entry.When)}. "
                      // ((Allied battle AI, package 4) In a battle beside allies a kill is shared only among the side the game
                      // credits it to (Sim/Recaps.Count): none of that side's units may have fired a weapon able to hit it. Allied battles are
                      // Career's alone: outside Career the line is word for word as before.)
                      + (string.IsNullOrEmpty(entry.Credit)
                          ? Career.On(state) ? "No unit of ours is credited with it: none of the units it is shared among fired a weapon able to hit it."
                              : "No unit of ours is credited with it (none fired a weapon able to hit it)."
                          : $"Credited to {entry.Credit}."),
            };
            line.Engagement = entry.Engagement;
            Picture(line, entry.UnitIni, entry.Nation, entry.Kind);
            Report(line);
            return line;
        }

        // A log row's Report while its battle's report is kept; gone once it is not (the reports kept are the last Battles.ReportsKept).
        private void Report(LogLine line)
        {
            if (line.Engagement != 0 && _reports.TryGetValue(line.Engagement, out BattleReport report))
            {
                if (line.ReportCommand == null)
                    line.ReportCommand = ReportCommand(report);
            }
            else
                line.ReportCommand = null;
        }

        private static IEnumerable<string> NotEmpty(params string[] parts)
        {
            foreach (string part in parts)
                if (!string.IsNullOrEmpty(part))
                    yield return part;
        }

        // A row's picture, flag and Ref (looked up once a row: the row is kept while it is on the page).
        private void Picture(FleetPictureRow row, string unitIni, string nation, RecapKind kind)
        {
            string letters = kind == RecapKind.Submarine ? "SUB" : kind == RecapKind.Aircraft ? "AIR" : kind == RecapKind.Land ? "LAND" : "SHIP";
            if (!string.IsNullOrEmpty(unitIni))
            {
                row.Profile = _pictures.Profile(unitIni);
                string abbreviation = kind == RecapKind.Ship || kind == RecapKind.Submarine ? _pictures.TypeOf(unitIni).Abbreviation : null;
                row.Placeholder = string.IsNullOrEmpty(abbreviation) ? letters : abbreviation;
                string ini = unitIni;
                row.ReferenceCommand = _pictures.HasReference(unitIni) ? Command("Unit reference", () => _pictures.OpenReference(ini)) : null;
            }
            else
            {
                row.Profile = null;
                row.Placeholder = letters;
                row.ReferenceCommand = null;
            }
            row.Flag = nation == null ? null : _pictures.Flag(nation);
        }

        private ICommand ReportCommand(BattleReport report) => Command("Battle report", () => OpenReport?.Invoke(report));

        private int FillHonours(CampaignLog log)
        {
            List<(UnitHonours Honours, int Rank)> ranked = VictoryList.Honours(log, _kind[HonoursTab], _nation[HonoursTab], _sort[HonoursTab], _reversed[HonoursTab]);
            int total = ranked.Count;
            _page[HonoursTab] = Math.Min(_page[HonoursTab], VictoryList.LastPage(total, PageSize));
            var page = ranked.GetRange(_page[HonoursTab] * PageSize, Math.Max(0, Math.Min(PageSize, total - _page[HonoursTab] * PageSize)));
            RowSync.Sync(Honours, page, r => r.Key, h => h.Honours.Key, h =>
            {
                var row = new HonoursLine { Key = h.Honours.Key, Name = h.Honours.Name, PictureIni = h.Honours.UnitIni, PictureNation = h.Honours.Nation };
                Picture(row, h.Honours.UnitIni, h.Honours.Nation, h.Honours.Kind);
                row.Fill(h.Honours, h.Rank);
                return row;
            }, (r, h) =>
            {
                // ((Q1.4) An older save's record given its unit file and nation when it fights again: its picture and flag then.)
                if (r.PictureIni != h.Honours.UnitIni || r.PictureNation != h.Honours.Nation)
                {
                    r.PictureIni = h.Honours.UnitIni;
                    r.PictureNation = h.Honours.Nation;
                    Picture(r, h.Honours.UnitIni, h.Honours.Nation, h.Honours.Kind);
                }
                r.Fill(h.Honours, h.Rank);
            });
            return total;
        }

        private int FillBattles(CampaignState state)
        {
            List<BattleReport> reports = VictoryList.Battles(state, _kind[BattlesTab], _sort[BattlesTab], _reversed[BattlesTab]);
            int total = reports.Count;
            _page[BattlesTab] = Math.Min(_page[BattlesTab], VictoryList.LastPage(total, PageSize));
            var page = reports.GetRange(_page[BattlesTab] * PageSize, Math.Max(0, Math.Min(PageSize, total - _page[BattlesTab] * PageSize)));
            RowSync.Sync(Battles, page, r => r.Key, r => r.EngagementId, r => new BattleLine
            {
                Key = r.EngagementId,
                When = VictoryList.When(state, r.At),
                WhenTip = TimeText.Dated(r.At),
                Name = VictoryList.BattleName(r),
                Result = VictoryList.ResultTag(r),
                ResultBrush = r.IsStrike ? Strike : r.Outcome == "Victory" ? Won : r.Outcome == "Defeat" ? Defeat : Even,
                Lost = $"ours {r.Player.LossCount} · theirs {r.Enemy?.LossCount ?? 0}",
                Tip = BattleLogs.OneLine(r),
                ReportCommand = ReportCommand(r),
            }, null);
            return total;
        }
    }
}
