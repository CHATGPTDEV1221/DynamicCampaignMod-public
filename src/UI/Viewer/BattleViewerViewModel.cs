using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Viewer
{
    // (0.26, battle viewer: 8b) The battle viewer's window (BattleViewer.xaml), over Core/Sim/BattleViewer, which
    // works out everything shown: the playback, the grid, the card, the feed. Refreshed by the window service (a few times a second: the grid,
    // the card, the feed, rebuilt only when what they show changed, so a button isn't swapped under the mouse); the plot is drawn every frame
    // by ViewerPlot. The orders go to the run's ViewerOrders; the end (played out or skipped) is told to `ended` once, which applies the
    // battle and hands back its report (ReportReady), shown in the Action report tab, whose CONTINUE closes it all.
    // ((0.26, battle viewer redesign: plan 10c) The phase banner over the plot, held at each new half hour (4); the event feed in place of
    // the raw log, the salvos a click away (5); at the end no jump to the report: the battle stays, a "Battle over" bar with See the report
    // and Replay (6); the replay from the first half hour, back and forward by half hour (7).)
    // ((Rework Q3.5) The frame round the replay in the Q rules' shared look; the replay, the
    // plot and Core/Sim/BattleViewer's rules stay as they were. The header: both sides' flags and names, one line (the banner: Context), the KPIs
    // OURS LEFT, THEIRS LEFT and SALVOS (the fog's: what the grid and the plot show); playback a segmented switch; the selected unit's card with
    // its profile and flag once identified; the feed as rows; the grid with its columns from the window, its orders as 22 high buttons. No colour
    // of its own: the states and tones go to the view's triggers over the shared brushes.
    // Refresh compares integers first (AllInputs): nothing asked of the battle and nothing allocated while paused; the rows, the columns, the
    // card and the sides' KPIs only when the frame, the band's phase, the selection or an order moved (RowsInputs); each shown text told on change.
    public sealed class BattleViewerViewModel : ViewModel
    {
        // The window's sizes in the content's units: "c3"'s 1840 x 930 at most, under the top bar and the step strip.
        public const double MostWidth = 1840, MostHeight = 930, SideRoom = 40;

        // ((Rework Q3.5) From the host's width and what WindowService lets a window's content be (`contentHeight`, in the content's units), less the step
        // strip and the gap under it.)
        internal static (double Width, double Height) Sizes(double hostWidth, double contentHeight, double factor)
        {
            factor = factor > 0 ? factor : 1;
            return (Math.Round(Math.Min(MostWidth, Math.Max(400, (hostWidth - 2 * SideRoom) / factor))),
                    Math.Round(Math.Min(MostHeight, Math.Max(320, contentHeight - BattleSteps.Height - 4 / factor))));
        }

        // The tone of a feed row (the view's Edge style: our loss red, damage to ours amber, our action blue, else grey).
        internal static string ToneOf(BattleLogs.FeedEdge edge) => edge switch
        {
            BattleLogs.FeedEdge.Loss => "Bad",
            BattleLogs.FeedEdge.Damage => "Warn",
            BattleLogs.FeedEdge.Ours => "Ours",
            _ => "",
        };

        // A state as the view's triggers read it, the grid's cells and the damage bar's segments alike.
        internal static string StateName(BattleViewer.CellState state) => state switch
        {
            BattleViewer.CellState.NotYet => "NotYet",
            BattleViewer.CellState.Untouched => "Untouched",
            BattleViewer.CellState.Damaged => "Damaged",
            BattleViewer.CellState.Hard => "Hard",
            _ => "Lost",
        };

        internal readonly BattleViewer Viewer;
        internal readonly string FriendlyNation, EnemyNation;
        private readonly Action _ended, _continue;
        private readonly IFleetPictures _pictures;
        private bool _endTold, _reportReady, _autoZoom = true, _salvos, _stale = true, _fightShown;
        private string _rowsKey, _feedKey, _columnsKey, _result = "", _reason = "", _overTone = "";
        private int _shownCount, _inputs, _rowsInputs, _flags = -1;
        private readonly PanelTab _battleTab, _reportTab;
        private readonly SwitchChoice _pause, _speed1, _speed2, _speed4, _eventsChoice, _salvosChoice;
        private List<BattleLogs.BandColumn> _columns = new List<BattleLogs.BandColumn>();
        private string _context = "", _bannerTitle = "", _bannerWhy = "", _replayText = "", _feedEmpty = "", _feedTitle = "";
        private int _replayFrame = -1, _salvosFired = -1, _salvosFlying = -1;

        internal BattleViewerViewModel(BattleViewer viewer, Action ended, Action @continue, CampaignDefinition definition, IFleetPictures pictures)
        {
            Viewer = viewer;
            _ended = ended;
            _continue = @continue;
            _pictures = pictures;
            _battleTab = Tab("Battle", "The battle on the plot and the timeline");
            _reportTab = Tab("Action report", "What happened, and what it earned");
            _battleTab.Choose(true);
            Tabs = new List<PanelTab> { _battleTab };
            // ((Rework Q3.5) The sides as the odds' and the contact's windows name them: our flag the nation most of our units fly, his his side's first
            // (as his name: nothing the fog hides).)
            BattlePlan plan = viewer.Plan;
            string player = plan.Engagement.PlayerSideId, enemy = plan.Engagement.EnemySideId;
            OurName = definition?.Side(player)?.name ?? player;
            EnemyName = definition?.Side(enemy)?.name ?? enemy;
            string ourNation = plan.Units.Where(u => u.SideId == player && !string.IsNullOrEmpty(u.Nation)).GroupBy(u => u.Nation).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                               ?? definition?.Side(player)?.nations?.FirstOrDefault();
            string enemyNation = definition?.Side(enemy)?.nations?.FirstOrDefault();
            FriendlyNation = ourNation;
            EnemyNation = enemyNation;
            OurFlag = string.IsNullOrEmpty(ourNation) ? null : pictures?.Flag(ourNation);
            EnemyFlag = string.IsNullOrEmpty(enemyNation) ? null : pictures?.Flag(enemyNation);
            // ((F1) Opened at the speed the player last picked, in any battle and any session (the mod's options).)
            _lastSpeed = BattleViewer.PlayingSpeed(Game.Session.ModOptions.Current.ViewerSpeed);
            Viewer.Speed = _lastSpeed;
            PauseCommand = Command("Viewer: pause", () =>
            {
                Viewer.Speed = Viewer.Speed > 0 ? 0 : Math.Max(1, _lastSpeed);
                Refresh();
            });
            Speed1Command = Command("Viewer: x1", () => SetSpeed(1));
            Speed2Command = Command("Viewer: x2", () => SetSpeed(2));
            Speed4Command = Command("Viewer: x4", () => SetSpeed(4));
            _pause = new SwitchChoice("Pause", PauseCommand, "Pause or play (Esc pauses it too)");
            _speed1 = new SwitchChoice("×1", Speed1Command, "Normal speed");
            _speed2 = new SwitchChoice("×2", Speed2Command, "Twice as fast");
            _speed4 = new SwitchChoice("×4", Speed4Command, "Four times as fast");
            Playback = new List<SwitchChoice> { _pause, _speed1, _speed2, _speed4 };
            SkipCommand = Command("Viewer: skip", () =>
            {
                Viewer.Skip();
                Refresh();
            });
            AutoZoomCommand = Command("Viewer: auto zoom", () => AutoZoom = true);
            ClearCommand = Command("Viewer: clear", () =>
            {
                Viewer.ClearSelection();
                Again();
            });
            BreakOffAllCommand = Command("Viewer: break off all", () =>
            {
                Viewer.Orders.BreakOffSide();
                Refresh();
            });
            SeeReportCommand = Command("Viewer: see the report", () => Choose(_reportTab));
            // ((10c, 7) The replay: from the first half hour, its feed in full, the plot framed on the whole engagement again.)
            ReplayCommand = Command("Viewer: replay", () =>
            {
                Choose(_battleTab);
                Viewer.StartReplay();
                if (Viewer.Speed <= 0)
                    Viewer.Speed = Math.Max(1, _lastSpeed);
                AutoZoom = true;
                Refresh();
            });
            ReplayBackCommand = Command("Viewer: replay back", () =>
            {
                Viewer.ReplayStep(-1);
                Refresh();
            });
            ReplayNextCommand = Command("Viewer: replay next", () =>
            {
                Viewer.ReplayStep(1);
                Refresh();
            });
            EventsCommand = Command("Viewer: events", () => ShowSalvos(false));
            SalvosCommand = Command("Viewer: salvos", () => ShowSalvos(true));
            _eventsChoice = new SwitchChoice("Events", EventsCommand, "What has happened, a row an event", true);
            _salvosChoice = new SwitchChoice("Salvos", SalvosCommand, "Every salvo in full: who fired what, what stopped it, what hit");
            FeedSwitch = new List<SwitchChoice> { _eventsChoice, _salvosChoice };
            ReferenceCommand = Command("Viewer: reference", () =>
            {
                if (!string.IsNullOrEmpty(_card?.UnitIni))
                    _pictures?.OpenReference(_card.UnitIni);
            });
            ContinueCommand = Command("Viewer: continue", () => _continue?.Invoke());
            Legend = "Cells: grey untouched, amber damaged, red hit hard, black lost; dark: not fought. Click a group, a cell or a symbol to follow it.";
        }

        private PanelTab Tab(string name, string tip)
        {
            var tab = new PanelTab { Name = name, ToolTip = tip };
            tab.Command = Command($"Viewer tab {name}", () => Choose(tab));
            return tab;
        }

        private void Choose(PanelTab tab)
        {
            foreach (PanelTab t in new[] { _battleTab, _reportTab })
                t.Choose(t == tab);
            foreach (string name in new[] { nameof(BattleVisibility), nameof(ReportVisibility) })
                OnChanged(name);
            Refresh();
        }

        // ((10c, 5) The feed (rows), or the salvos in full (the report's tables) a click away.)
        private void ShowSalvos(bool salvos)
        {
            if (_salvos == salvos)
                return;
            _salvos = salvos;
            _eventsChoice.On = !salvos;
            _salvosChoice.On = salvos;
            _feedKey = null;
            _shownCount = 0;
            Refresh();
        }

        // A selection, a row's fold or an order given: all shown again at once.
        private void Again()
        {
            _rowsKey = null;
            _stale = true;
            Refresh();
        }

        private double _lastSpeed = 1;

        private void SetSpeed(double speed)
        {
            _lastSpeed = speed;
            Viewer.Speed = speed;
            // ((F1) Kept for the next battle and session; pausing doesn't change it.)
            Game.Session.ModOptions options = Game.Session.ModOptions.Current;
            if (Math.Abs(options.ViewerSpeed - speed) > 1e-9)
            {
                options.ViewerSpeed = speed;
                options.Save();
            }
            Refresh();
        }

        // (The viewer PAUSES itself when the game's Esc menu opens, and stays paused after.)
        internal void Pause()
        {
            if (Viewer.Speed > 0)
                _lastSpeed = Viewer.Speed;
            Viewer.Speed = 0;
        }

        // The plot frames the action by itself until the player drags or zooms it; AUTO again.
        internal bool AutoZoom
        {
            get => _autoZoom;
            set
            {
                if (Set(ref _autoZoom, value))
                    OnChanged(nameof(AutoOn));
            }
        }

        public bool AutoOn => _autoZoom;

        public List<PanelTab> Tabs { get; private set; }
        // (The header's KPIs: OURS LEFT, THEIRS LEFT, SALVOS.)
        public PanelHeader Header { get; } = new PanelHeader("", null);
        public string OurName { get; }
        public string EnemyName { get; }
        public ImageSource OurFlag { get; }
        public ImageSource EnemyFlag { get; }
        public Visibility OurFlagVisibility => OurFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyFlagVisibility => EnemyFlag != null ? Visibility.Visible : Visibility.Collapsed;
        // Pause, ×1, ×2, ×4: the chosen one orange.
        public List<SwitchChoice> Playback { get; }
        public List<SwitchChoice> FeedSwitch { get; }
        public ICommand PauseCommand { get; }
        public ICommand Speed1Command { get; }
        public ICommand Speed2Command { get; }
        public ICommand Speed4Command { get; }
        public ICommand SkipCommand { get; }
        public ICommand AutoZoomCommand { get; }
        public ICommand ClearCommand { get; }
        public ICommand BreakOffAllCommand { get; }
        public ICommand SeeReportCommand { get; }
        public ICommand ReplayCommand { get; }
        public ICommand ReplayBackCommand { get; }
        public ICommand ReplayNextCommand { get; }
        public ICommand EventsCommand { get; }
        public ICommand SalvosCommand { get; }
        public ICommand ReferenceCommand { get; }
        public ICommand ContinueCommand { get; }
        public string Legend { get; }

        // ((10c, 4) The phase banner: "Phase 1 of up to 5: long range, 100 nm, from 80" and its line on why; the battle over, the result.)
        // (At the end the result and its reason are the "Battle over" bar's only; the banner says why it ended.)
        // ((Rework Q3.5, c3: "the half-hour banner once, not twice") While it holds big over the plot, the header's one line says only where the battle is
        // (BattleViewer.Status) and the line beside the playback gives way; then the header's line is the banner's title, its why beside the playback; the
        // battle over, both on the header's line.)
        public string BannerTitle => _bannerTitle;
        public string BannerWhy => _bannerWhy;
        public string Context => _context;
        public Visibility HoldVisibility => Viewer.Holding ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WhyVisibility => Viewer.Holding || OverVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

        // The battle being fought, or (over) its replay: the playback; the report tab: none.
        // ((Rework Q3.4) The step strip's: its Action report tab is the flow's Report step.)
        internal bool ReportChosen => _reportTab.Chosen;
        public Visibility BattleVisibility => _reportTab.Chosen ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ReportVisibility => _reportTab.Chosen ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlaybackVisibility => !_reportTab.Chosen && (!Viewer.Over || Viewer.Replaying) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SkipVisibility => Viewer.Over ? Visibility.Collapsed : Visibility.Visible;
        public Visibility OrdersVisibility => Viewer.Over ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ReplayVisibility => !_reportTab.Chosen && Viewer.Over && Viewer.Replaying ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework Q3.5) The bar of the playback and the replay's half hours: gone only with the "Battle over" bar in its place.)
        public Visibility BarVisibility => OverVisibility == Visibility.Collapsed || Viewer.Replaying ? Visibility.Visible : Visibility.Collapsed;
        public string ReplayText => _replayText;

        // ((10c, 6) The end: the battle stays, a bar says so with the result, See the report and Replay.)
        public Visibility OverVisibility => Viewer.Over && Viewer.Ended && Viewer.Current.Done ? Visibility.Visible : Visibility.Collapsed;
        public string OverResult => _result.Length > 0 ? _result : "The battle is over";
        public string OverReason => _reportReady ? _reason : "";
        // (Good, Bad, or "" a draw in the game's white: PaperStyles' ToneHeading.)
        public string Tone => _overTone;

        public bool FightToEnd
        {
            get => Viewer.Orders.FightToEnd;
            set
            {
                if (Viewer.Orders.BreakOffAll || Viewer.Over)
                {
                    OnChanged(nameof(FightToEnd));
                    return;
                }
                if (Viewer.Orders.FightToEnd == value)
                    return;
                Viewer.Orders.FightToEnd = value;
                OnChanged(nameof(FightToEnd));
            }
        }

        public string BreakOffAllText => Viewer.Orders.BreakOffAll ? "Breaking off" : "Break off all";
        public bool BreakOffAllEnabled => !Viewer.Orders.BreakOffAll && !Viewer.Over;

        public List<ColumnItem> Columns { get; private set; } = new List<ColumnItem>();
        public List<RowItem> Rows { get; private set; } = new List<RowItem>();

        // ((10c, 5) The feed (rows), or the salvos in full (the report's tables) a click away.)
        public List<FeedItem> FeedItems { get; private set; } = new List<FeedItem>();
        public List<LogLineItem> LogLines { get; private set; } = new List<LogLineItem>();
        public string FeedTitle => _feedTitle;
        public Visibility FeedVisibility => _salvos ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LogVisibility => _salvos ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FeedEmptyVisibility => !_salvos && FeedItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // (While missiles fly and no card yet: say so.)
        public string FeedEmpty => _feedEmpty;

        // ((Rework Q3.5, c3) The selected unit's card: its profile and flag once identified (a dashed "?" until then), its name, its state as a tag, the lines.)
        private BattleViewer.Card _card;
        private ImageSource _cardProfile, _cardFlag;
        private string _cardKind = "";
        public Visibility CardVisibility => _card == null ? Visibility.Collapsed : Visibility.Visible;
        public string CardTitle => _card?.Title ?? "";
        public string CardKind => _cardKind;
        public string CardState => _card == null ? "" : string.IsNullOrEmpty(_card.Damage) ? _card.State : $"{_card.State} · {_card.Damage}";
        public string CardLeft => _card?.Left ?? "";
        public Visibility CardLeftVisibility => string.IsNullOrEmpty(_card?.Left) ? Visibility.Collapsed : Visibility.Visible;
        public string CardFired => _card?.Fired ?? "";
        public string CardHitBy => _card?.HitBy ?? "";
        public ImageSource CardProfile => _cardProfile;
        public ImageSource CardFlag => _cardFlag;
        public Visibility CardProfileVisibility => _cardProfile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardFlagVisibility => _cardFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardUnknownVisibility => _card != null && !_card.Identified ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ReferenceVisibility => _card != null && _card.Identified && !string.IsNullOrEmpty(_card.UnitIni) && _pictures != null && _pictures.HasReference(_card.UnitIni)
            ? Visibility.Visible : Visibility.Collapsed;
        // ((The Q rules) Its state as the report's words on a tag, in the game's Damage colours; none untouched.)
        public string CardTag => _card == null || _card.Condition == BattleViewer.CellState.Untouched || _card.Condition == BattleViewer.CellState.NotYet
            ? "" : BattleViewer.Words(_card.Condition, _card.UnitKind).ToUpperInvariant();
        public string CardTone => _card == null ? "" : StateName(_card.Condition);
        public Visibility CardTagVisibility => CardTag.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The battle over (played out or skipped): applied once (`ended`); its report handed back (ReportReady).
        internal bool EndTold => _endTold;

        // ((10c, 6) The report made (or none): its result and the line on why for the bar; the Action report tab offered, not chosen.)
        internal void ReportReady(BattleReport report)
        {
            _reportReady = true;
            if (report != null)
            {
                _result = report.Outcome;
                _overTone = report.Outcome == "Victory" ? "Good" : report.Outcome == "Defeat" ? "Bad" : "";
                string reason = BattleLogs.Reason(report) ?? "";
                _reason = reason.StartsWith(report.Outcome + ": ", StringComparison.Ordinal) ? Capital(reason.Substring(report.Outcome.Length + 2)) : reason;
            }
            else
                _reason = "Its report could not be shown here (the Action report tab says where it is)";
            Tabs = new List<PanelTab> { _battleTab, _reportTab };
            _stale = true;
            foreach (string name in new[] { nameof(Tabs), nameof(OverResult), nameof(OverReason), nameof(Tone) })
                OnChanged(name);
        }

        private static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        // What the grid, the columns, the card and the sides' KPIs read.
        private int RowsInputs()
        {
            int hash = Signature.Mix(Signature.Mix(Signature.Mix(17, Viewer.Index), Viewer.RowsPhase), Viewer.Over);
            hash = Signature.Mix(Signature.Mix(hash, Viewer.Ended), Viewer.Replaying);
            hash = Signature.Mix(Signature.Mix(hash, Viewer.SelectedRow), Viewer.SelectedUnit);
            return Signature.Mix(Signature.Mix(hash, Viewer.Expanded.Count), Viewer.Orders.Version);
        }

        // Everything shown: those, the clock to the millisecond (the moving texts and the feed follow it), the speed, the feed's switch, the tab, the tick.
        private int AllInputs(int rows)
        {
            int hash = Signature.Mix(Signature.Mix(rows, Viewer.Clock, 1000), Viewer.Speed, 100);
            return Signature.Mix(Signature.Mix(Signature.Mix(hash, _salvos), _reportTab.Chosen), Viewer.Orders.FightToEnd);
        }

        // What the windows' parts hang on: told only when one moved.
        private int FlagsNow() =>
            (Viewer.Holding ? 1 : 0) | (Viewer.Over ? 2 : 0) | (Viewer.Ended ? 4 : 0) | (Viewer.Replaying ? 8 : 0) | (_reportTab.Chosen ? 16 : 0) | (_salvos ? 32 : 0) | (Viewer.Current.Done ? 64 : 0);

        private static readonly string[] FlagNames =
        {
            nameof(HoldVisibility), nameof(WhyVisibility), nameof(PlaybackVisibility), nameof(SkipVisibility), nameof(OrdersVisibility), nameof(ReplayVisibility), nameof(BarVisibility),
            nameof(OverVisibility), nameof(FeedVisibility), nameof(LogVisibility), nameof(FeedEmptyVisibility),
        };

        public override void Refresh()
        {
            if (Viewer.Ended && Viewer.Over && !_endTold)
            {
                _endTold = true;
                _ended?.Invoke();
            }
            int rowsInputs = RowsInputs(), inputs = AllInputs(rowsInputs);
            if (!_stale && inputs == _inputs)
                return;
            bool rowsMoved = _stale || rowsInputs != _rowsInputs;
            _inputs = inputs;
            _rowsInputs = rowsInputs;
            _stale = false;
            int flags = FlagsNow();
            if (flags != _flags)
            {
                _flags = flags;
                foreach (string name in FlagNames)
                    OnChanged(name);
            }
            ShowBanner();
            ShowPlayback();
            if (rowsMoved)
            {
                OnChanged(nameof(BreakOffAllText));
                OnChanged(nameof(BreakOffAllEnabled));
                ShowGrid();
                ShowCard();
            }
            ShowSalvoCount();
            ShowFeed();
        }

        private void ShowBanner()
        {
            (string title, string why) = Viewer.Banner();
            Set(ref _bannerTitle, title, nameof(BannerTitle));
            Set(ref _bannerWhy, why, nameof(BannerWhy));
            string context = Viewer.Holding ? Viewer.Status() : OverVisibility == Visibility.Visible && !string.IsNullOrEmpty(why) ? $"{title} · {why}" : title;
            Set(ref _context, context, nameof(Context));
            // (The half hours of the replay's bar: counted once a frame.)
            if (_replayFrame != Viewer.Index)
            {
                _replayFrame = Viewer.Index;
                Set(ref _replayText, $"{(Viewer.Current.Round < 0 ? "Contact" : Viewer.Current.Done ? "The end" : $"Half hour {Viewer.Current.Round + 1}")} of {Viewer.Frames.Count(f => f.Round >= 0 && !f.Done)}", nameof(ReplayText));
            }
        }

        private void ShowPlayback()
        {
            double speed = Viewer.Speed;
            _pause.Name = speed > 0 ? "Pause" : "Play";
            _pause.On = speed <= 0;
            _speed1.On = Math.Abs(speed - 1) < 1e-9;
            _speed2.On = Math.Abs(speed - 2) < 1e-9;
            _speed4.On = Math.Abs(speed - 4) < 1e-9;
            if (_fightShown != Viewer.Orders.FightToEnd)
            {
                _fightShown = Viewer.Orders.FightToEnd;
                OnChanged(nameof(FightToEnd));
            }
        }

        // The columns and the rows, then what the header says of them: the sides' units as the rows show them, so no more than the fog lets through.
        private void ShowGrid()
        {
            _columns = Viewer.Columns();
            string columnsKey = string.Join("|", _columns.Select(c => $"{c.Key}{c.Fought}{c.Title}{c.Note}"));
            if (columnsKey != _columnsKey)
            {
                _columnsKey = columnsKey;
                Columns = _columns.Select(c => new ColumnItem { Title = c.Head, Note = c.Note, Tip = c.Tip, Fought = c.Fought }).ToList();
                OnChanged(nameof(Columns));
            }
            List<BattleViewer.Row> rows = Viewer.Rows();
            HashSet<int> selected = Viewer.Selected();
            string rowsKey = string.Join("/", rows.Select(r => Key(r, selected))) + $"|{Viewer.SelectedRow}|{Viewer.SelectedUnit}|{Viewer.Ended}|{Viewer.Over}|{columnsKey}";
            if (rowsKey != _rowsKey)
            {
                _rowsKey = rowsKey;
                Rows = rows.Select(r => Item(r, selected, false, _columns)).ToList();
                OnChanged(nameof(Rows));
            }
            ShowSide(Header[0], "Ours left", rows, true, "Our units still in the battle's count: those lost are taken off");
            ShowSide(Header[1], "Theirs left", rows, false, "Only the enemy units we have held so far: there may be more");
        }

        private static void ShowSide(Kpi box, string key, List<BattleViewer.Row> rows, bool ours, string tip)
        {
            int total = 0, lost = 0, damaged = 0;
            foreach (BattleViewer.Row row in rows)
                if (row.Ours == ours)
                    foreach (BattleViewer.Segment unit in row.Segments)
                    {
                        total++;
                        if (unit.State == BattleViewer.CellState.Lost)
                            lost++;
                        else if (unit.State == BattleViewer.CellState.Damaged || unit.State == BattleViewer.CellState.Hard)
                            damaged++;
                    }
            string sub = lost > 0 && damaged > 0 ? $"{lost} lost · {damaged} damaged" : lost > 0 ? $"{lost} lost" : damaged > 0 ? $"{damaged} damaged" : "";
            box.Fill(key, total == 0 ? "None held" : $"{total - lost} of {total}", sub, false, tip);
        }

        private void ShowSalvoCount()
        {
            (int fired, int flying) = Viewer.SalvosShown();
            if (fired == _salvosFired && flying == _salvosFlying)
                return;
            (_salvosFired, _salvosFlying) = (fired, flying);
            Header[2].Fill("Salvos", fired.ToString(), flying > 0 ? $"in flight: {flying}" : "", false, "The attacks seen so far, those of launchers we don't hold among them");
        }

        private static readonly string[] CardNames =
        {
            nameof(CardVisibility), nameof(CardTitle), nameof(CardKind), nameof(CardState), nameof(CardLeft), nameof(CardLeftVisibility), nameof(CardFired), nameof(CardHitBy), nameof(CardProfile),
            nameof(CardFlag), nameof(CardProfileVisibility), nameof(CardFlagVisibility), nameof(CardUnknownVisibility), nameof(ReferenceVisibility), nameof(CardTag), nameof(CardTone), nameof(CardTagVisibility),
        };

        private void ShowCard()
        {
            BattleViewer.Card card = Viewer.CardOf();
            string cardKey(BattleViewer.Card c) => c == null ? "" : string.Join("|", c.Title, c.State, c.Damage, c.Left, c.Fired, c.HitBy, c.LogId, c.Identified, c.Condition);
            if (cardKey(card) == cardKey(_card))
                return;
            bool sameUnit = card != null && _card != null && card.LogId == _card.LogId && card.Identified == _card.Identified;
            _card = card;
            if (!sameUnit)
            {
                // (The fog's: no picture of what isn't identified.)
                string ini = card != null && card.Identified ? card.UnitIni : null;
                _cardProfile = string.IsNullOrEmpty(ini) ? null : _pictures?.Profile(ini);
                _cardFlag = card == null || !card.Identified || string.IsNullOrEmpty(card.Nation) ? null : _pictures?.Flag(card.Nation);
                _cardKind = card == null ? "" : KindOf(card);
            }
            foreach (string name in CardNames)
                OnChanged(name);
        }

        // "Ours · DDG · Kidd"; of what isn't identified, "Enemy · ship" as ever.
        private string KindOf(BattleViewer.Card card)
        {
            if (!card.Identified || string.IsNullOrEmpty(card.UnitIni) || _pictures == null)
                return card.Kind;
            var (abbreviation, _, classOf) = _pictures.TypeOf(card.UnitIni);
            return string.Join(" · ", new[] { card.Kind.Split(' ')[0], abbreviation, classOf }.Where(s => !string.IsNullOrEmpty(s)));
        }

        private void ShowFeed()
        {
            bool selection = Viewer.SelectedUnit >= 0 || Viewer.SelectedRow != null;
            Set(ref _feedTitle, _salvos ? selection ? "Salvos: the selection only" : "Salvos" : selection ? "Events: the selection only" : "Events", nameof(FeedTitle));
            if (_salvos)
            {
                var lines = Viewer.LogLines();
                string logKey = $"L{lines.Count}|{(lines.Count > 0 ? lines[lines.Count - 1].Text : "")}|{Viewer.SelectedRow}|{Viewer.SelectedUnit}|{Viewer.Index}";
                if (logKey != _feedKey)
                {
                    _feedKey = logKey;
                    LogLines = lines.Select(l => new LogLineItem
                    {
                        Text = l.Text, Kind = l.Heading ? "Heading" : l.Ours ? "Ours" : "",
                        Margin = l.Heading ? new Thickness(0, 6, 0, 2) : new Thickness(6, 0, 0, 1),
                    }).ToList();
                    OnChanged(nameof(LogLines));
                    // (Scrolled down only when a line is added (the view follows only if it was at the end).)
                    if (lines.Count > _shownCount)
                        LogChanged?.Invoke();
                    _shownCount = lines.Count;
                }
                return;
            }
            List<BattleLogs.FeedCard> cards = Viewer.Feed();
            // (Every card's words, edge and flight, so that results coming in rebuild it.)
            string feedKey = $"F{string.Join("\n", cards.Select(c => $"{c.Text}{c.Edge}{c.Flying}"))}|{Viewer.SelectedRow}|{Viewer.SelectedUnit}|{Viewer.Index}";
            if (feedKey != _feedKey)
            {
                _feedKey = feedKey;
                FeedItems = Items(cards, _columns);
                OnChanged(nameof(FeedItems));
                OnChanged(nameof(FeedEmptyVisibility));
                // (A tally ticking doesn't scroll: only a card added (and then only if the view was at
                // the end, CampaignUI.ShowViewer).)
                if (cards.Count > _shownCount)
                    LogChanged?.Invoke();
                _shownCount = cards.Count;
            }
            if (FeedItems.Count == 0)
                Set(ref _feedEmpty, selection ? "Nothing about the selection yet." : AnyFlying() ? "Missiles in the air…" : "Nothing has happened yet.", nameof(FeedEmpty));
        }

        private bool AnyFlying()
        {
            foreach (BattleViewer.Track t in Viewer.Tracks())
                if (t.Progress >= 0 && t.Progress < 1)
                    return true;
            return false;
        }

        // The feed's rows, a heading at each half hour ("HALF HOUR 1 · 100 NM, FROM 80 · LONG RANGE", the banner's and the report's words).
        internal static List<FeedItem> Items(List<BattleLogs.FeedCard> cards, List<BattleLogs.BandColumn> columns)
        {
            var items = new List<FeedItem>();
            int band = int.MinValue, half = 0;
            var order = columns.Where(c => c.Fought).Select(c => c.Key).ToList();
            foreach (BattleLogs.FeedCard card in cards)
            {
                if (card.Band != band)
                {
                    band = card.Band;
                    half = order.IndexOf(band) + 1;
                    BattleLogs.BandColumn column = columns.FirstOrDefault(c => c.Fought && c.Key == band);
                    double nm = ExchangeLog.NmOf(band);
                    items.Add(new FeedItem
                    {
                        Heading = $"HALF HOUR {Math.Max(1, half)} · {(column?.Title ?? $"{nm:0} nm").ToUpperInvariant()}" + (double.IsNaN(nm) ? "" : $" · {BattleLogs.RangeName(nm).ToUpperInvariant()}"),
                    });
                }
                items.Add(new FeedItem
                {
                    Title = card.Title, Details = card.Details, Tone = ToneOf(card.Edge),
                    // (The row whose salvos are in the air now, lit.)
                    Flying = card.Flying,
                });
            }
            return items;
        }

        // The feed grew: scrolled to its end (the view does it).
        internal event Action LogChanged;

        private string Key(BattleViewer.Row r, HashSet<int> selected) =>
            $"{r.Key}:{r.Leader}:{string.Join(",", r.Segments.Select(s => $"{s.State}{s.Fill:0.00}"))}:{string.Join(",", r.Cells.Select(c => $"{c.State}{c.Text}"))}:"
            + $"{r.Radiating}{r.RadarsOrdered}{r.CanBreakOff}{r.BreakOffOrdered}{r.CanSwitchRadars}{r.CanHold}{r.Holding}{r.Held}:{Viewer.Expanded.Contains(r.Key)}:{string.Join(";", r.Members.Select(m => Key(m, selected)))}";

        // The room the damage bar has in the name's column at its narrowest: a unit's segment from it, 12 wide at most.
        private const double BarRoom = 108;

        // Allocate stable display numbers only to rows and units that have
        // actually been shown. Never put an enemy group tag on the wire.
        private Dictionary<string, int> _rowKeys;
        private Dictionary<int, int> _unitKeys;
        internal int PublicRow(string name)
        {
            _rowKeys ??= new Dictionary<string, int>(StringComparer.Ordinal);
            if (!_rowKeys.TryGetValue(name, out int id)) _rowKeys[name] = id = _rowKeys.Count + 1;
            return id;
        }

        internal int PublicUnit(int logId)
        {
            _unitKeys ??= new Dictionary<int, int>();
            if (!_unitKeys.TryGetValue(logId, out int id)) _unitKeys[logId] = id = _unitKeys.Count + 1;
            return id;
        }

        internal List<RowItem> SharedRows()
        {
            var selection = new HashSet<int>();
            return Viewer.Rows(allMembers: true).Select(row => Item(row, selection, false, _columns)).ToList();
        }

        private RowItem Item(BattleViewer.Row r, HashSet<int> selected, bool member, List<BattleLogs.BandColumn> columns)
        {
            bool isSelected = member ? selected.Count == 1 && selected.Contains(r.LeaderId) && Viewer.SelectedUnit >= 0 : Viewer.SelectedRow == r.Key;
            string key = r.Key;
            double pitch = Math.Min(14, BarRoom / Math.Max(1, r.Segments.Count)), gap = Math.Min(2, pitch / 4), width = pitch - gap;
            var item = new RowItem
            {
                DisplayId = r.LeaderId, DisplayRow = r.Key,
                Leader = r.Leader,
                Ours = r.Ours,
                Selected = isSelected,
                NameMargin = new Thickness(member ? 18 : 4, 0, 4, 0),
                OrdersVisibility = OrdersVisibility,
                ExpandText = Viewer.Expanded.Contains(key) ? "−" : "+",
                ExpandVisibility = !member && r.Units.Count > 1 ? Visibility.Visible : Visibility.Hidden,
                ToggleCommand = Command("Viewer: expand", () =>
                {
                    Viewer.Toggle(key);
                    Again();
                }),
                SelectCommand = Command("Viewer: select row", () =>
                {
                    Viewer.SelectRow(key);
                    Again();
                }),
                Segments = r.Segments.Select(s => new SegmentItem
                {
                    Width = width, FillWidth = width * Math.Max(0, Math.Min(1, s.Fill)), Gap = new Thickness(0, 0, (float)gap, 0),
                    // (Ours with its share; the enemy's full width, in the report's words only.)
                    State = StateName(s.State), Tip = $"{Viewer.Name(s.LogId)}: {(r.Ours && s.State != BattleViewer.CellState.Lost && s.Fill > 1e-9 ? $"damaged {s.Fill * 100:0} %" : BattleViewer.Words(s.State, Viewer.KindOf(s.LogId)))}",
                }).ToList(),
                Cells = r.Cells.Select((c, i) =>
                {
                    BattleLogs.BandColumn column = i < columns.Count ? columns[i] : null;
                    // ((10c, 10: skip reasons hover-only) A band not fought: dark, its reason in a few words in the
                    // cell ("met at 80 nm", "enemy destroyed"), the sentence in the tooltip; one still to come: empty, "not fought yet".)
                    bool skipped = column != null && column.Skipped;
                    return new CellItem
                    {
                        Text = c.State == BattleViewer.CellState.NotYet ? skipped ? column.Note : "" : c.Text.Replace("\n", " · "),
                        State = skipped ? "Skipped" : StateName(c.State),
                        Tip = c.State == BattleViewer.CellState.NotYet ? column?.Tip ?? "Not fought yet" : c.Text.Replace("\n", "; "),
                        SelectCommand = Command("Viewer: select cell", () =>
                        {
                            Viewer.SelectRow(key);
                            Again();
                        }),
                    };
                }).ToList(),
            };
            if (!member && r.Ours && r.Ships && r.CanSwitchRadars)
            {
                bool on = r.RadarsOrdered ?? r.Radiating;
                item.RadarsVisibility = Visibility.Visible;
                item.RadarsText = r.RadarsOrdered.HasValue ? (on ? "On next" : "Off next") : on ? "Radars on" : "Radars off";
                item.RadarsOn = on;
                item.RadarsCommand = Command("Viewer: radars", () =>
                {
                    Viewer.Orders.Radars(key, !on);
                    Again();
                });
            }
            if (!member && r.Ours && (r.CanBreakOff || r.BreakOffOrdered))
            {
                item.BreakOffVisibility = Visibility.Visible;
                item.BreakOffText = r.BreakOffOrdered ? "Breaking off" : "Break off";
                item.BreakOffEnabled = !r.BreakOffOrdered && r.CanBreakOff;
                item.BreakOffTip = r.BreakOffOrdered ? "Ordered off: it only defends itself from the next half hour, then withdraws"
                    : "This group breaks off: from the next half hour it only defends itself, then withdraws (an enemy faster than it may still fire as it goes)";
                List<string> orderKeys = r.OrderKeys.Count > 0 ? r.OrderKeys.ToList() : new List<string> { key };
                item.BreakOffCommand = Command("Viewer: break off", () =>
                {
                    foreach (string k in orderKeys)
                        Viewer.Orders.BreakOff(k);
                    Again();
                });
            }
            // ((0.26, battle viewer: a carrier can stay far at bay and not get closer) A carrier group's
            // Hold toggle, beside Break off: lit while it holds at its launch distance (the default), "Closing" when it closes band by
            // band with the others; a change from the next half hour ("... next" until then). Its engine rows each (Row.OrderKeys).
            if (!member && r.Ours && r.CanHold)
            {
                bool hold = r.Holding;
                item.HoldVisibility = Visibility.Visible;
                item.HoldText = hold != r.Held ? (hold ? "Hold next" : "Close next") : hold ? "Hold" : "Closing";
                item.HoldOn = hold;
                item.HoldTip = hold
                    ? "This carrier group holds at its launch distance while its aircraft fight, instead of closing band by band. Click to close in with the others from the next half hour."
                    : "This carrier group closes band by band with the others. Click to hold it at its launch distance from the next half hour.";
                List<string> holdKeys = r.OrderKeys.Count > 0 ? r.OrderKeys.ToList() : new List<string> { key };
                item.HoldCommand = Command("Viewer: hold at range", () =>
                {
                    foreach (string k in holdKeys)
                        Viewer.Orders.HoldAtRange(k, !hold);
                    Again();
                });
            }
            item.Members = r.Members.Select(m => Item(m, selected, true, columns)).ToList();
            return item;
        }
    }

    public sealed class ColumnItem
    {
        public string Title { get; internal set; }
        public string Note { get; internal set; }
        public string Tip { get; internal set; }
        public bool Fought { get; internal set; }
    }

    public sealed class SegmentItem
    {
        public double Width { get; internal set; }
        public double FillWidth { get; internal set; }
        public Thickness Gap { get; internal set; }
        // (The view's triggers: Untouched, Damaged, Hard, Lost.)
        public string State { get; internal set; }
        public string Tip { get; internal set; }
    }

    public sealed class CellItem
    {
        public string Text { get; internal set; }
        // (The view's triggers: NotYet, Skipped, Untouched, Damaged, Hard, Lost.)
        public string State { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand SelectCommand { get; internal set; }
    }

    public sealed class RowItem
    {
        internal int DisplayId;
        internal string DisplayRow;
        public string Leader { get; internal set; }
        public bool Ours { get; internal set; }
        public bool Selected { get; internal set; }
        public Thickness NameMargin { get; internal set; }
        public Visibility OrdersVisibility { get; internal set; }
        public string ExpandText { get; internal set; }
        public Visibility ExpandVisibility { get; internal set; }
        public ICommand ToggleCommand { get; internal set; }
        public ICommand SelectCommand { get; internal set; }
        public List<SegmentItem> Segments { get; internal set; }
        public List<CellItem> Cells { get; internal set; }
        public string RadarsText { get; internal set; } = "";
        public bool RadarsOn { get; internal set; }
        public Visibility RadarsVisibility { get; internal set; } = Visibility.Hidden;
        public ICommand RadarsCommand { get; internal set; }
        public string BreakOffText { get; internal set; } = "";
        public bool BreakOffEnabled { get; internal set; }
        public string BreakOffTip { get; internal set; } = "";
        public Visibility BreakOffVisibility { get; internal set; } = Visibility.Hidden;
        public ICommand BreakOffCommand { get; internal set; }
        public string HoldText { get; internal set; } = "";
        public bool HoldOn { get; internal set; }
        public string HoldTip { get; internal set; } = "";
        public Visibility HoldVisibility { get; internal set; } = Visibility.Hidden;
        public ICommand HoldCommand { get; internal set; }
        public List<RowItem> Members { get; internal set; } = new List<RowItem>();
    }

    public sealed class LogLineItem
    {
        public string Text { get; internal set; }
        // (The view's triggers: Heading, Ours, "" the others.)
        public string Kind { get; internal set; }
        public Thickness Margin { get; internal set; }
    }

    // ((10c, 5) A feed row (its edge, title and lines), or a half hour's heading.)
    public sealed class FeedItem
    {
        public string Heading { get; internal set; } = "";
        public string Title { get; internal set; } = "";
        public List<string> Details { get; internal set; } = new List<string>();
        // (The view's triggers: Bad our loss, Warn damage to ours, Ours our action, "".)
        public string Tone { get; internal set; } = "";
        public bool Flying { get; internal set; }
        public Visibility HeadingVisibility => Heading.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CardVisibility => Heading.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
