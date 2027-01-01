using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A kind in the MESSAGES window's KINDS column (All, or one of MessageKind's): its colour square, its name and its count beside it; the
    // chosen one the orange tint and edge. (0.25, audit F38) Kept, its count and choice updated in place.
    public sealed class MessageFilter : Observable
    {
        // Its key (MessageLog.KeyOf: never null, -1 for All) and kind.
        internal int Key;
        internal MessageKind? Kind => MessageLog.KindOf(Key);
        private string _count;
        private bool _selected;
        public string Name { get; internal set; }
        public string Count { get => _count; internal set => Set(ref _count, value); }
        public Brush Swatch { get; internal set; }
        public bool Selected { get => _selected; internal set { if (Set(ref _selected, value)) OnChanged(nameof(Weight)); } }
        public FontWeight Weight => _selected ? FontWeights.Bold : FontWeights.Normal;
        public ICommand Command { get; internal set; }
    }

    // One message in its day: the unread dot (a notable one not yet seen), its time, its kind in its colour, its text (bold when notable,
    // wrapped); the selected one tinted, its Show and Read on it. (0.25, audit F38) Kept while it is listed, its marks updated in place.
    public sealed class MessageRow : Observable
    {
        internal SideMessage Message;
        internal bool CanShow, CanRead;
        private bool _selected, _unread;
        public string Time { get; internal set; }
        public string Category { get; internal set; }
        public Brush CategoryBrush { get; internal set; }
        public string Text { get; internal set; }
        public FontWeight Weight { get; internal set; }
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (!Set(ref _selected, value))
                    return;
                OnChanged(nameof(ShowVisibility));
                OnChanged(nameof(ReadVisibility));
            }
        }
        public bool Unread { get => _unread; internal set { if (Set(ref _unread, value)) OnChanged(nameof(UnreadVisibility)); } }
        public Visibility UnreadVisibility => _unread ? Visibility.Visible : Visibility.Collapsed;
        public ICommand SelectCommand { get; internal set; }
        // Show centres the map where it happened (and selects the group it is about), the window put away; Read opens its paper again (the
        // opening SITREP, a battle's report). On the selected row only.
        public ICommand ShowCommand { get; internal set; }
        public Visibility ShowVisibility => _selected && CanShow ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ReadCommand { get; internal set; }
        public Visibility ReadVisibility => _selected && CanRead ? Visibility.Visible : Visibility.Collapsed;
    }

    // A day of the log: "Day 7 · Fri 7 Jun", how many messages, its fold chevron; its rows made only while it is open.
    public sealed class MessageDay : Observable
    {
        internal DateTime Date;
        private string _title, _count;
        private bool _open;
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Count { get => _count; internal set => Set(ref _count, value); }
        public bool Open
        {
            get => _open;
            internal set
            {
                if (!Set(ref _open, value))
                    return;
                OnChanged(nameof(RowsVisibility));
                OnChanged(nameof(ChevronAngle));
                OnChanged(nameof(TitleWeight));
            }
        }
        public Visibility RowsVisibility => _open ? Visibility.Visible : Visibility.Collapsed;
        // (The chevron points down when open, right when folded.)
        public double ChevronAngle => _open ? 0 : -90;
        public FontWeight TitleWeight => _open ? FontWeights.Bold : FontWeights.Normal;
        public ICommand ToggleCommand { get; internal set; }
        public ObservableCollection<MessageRow> Rows { get; } = new ObservableCollection<MessageRow>();
    }

    // ((Rework Q1.1) The MESSAGES window (the strategy bar's bell): every message of ours this campaign
    // (CampaignState.Feed) in three columns: KINDS (All or one kind, each with its count; Mark all read, Notable only), the log by day (the newest
    // first, the newest day open, the others folded; three days built, "Older days" adds three more: Core/Sim/MessageLog), and the selected
    // message as the campaign's naval message on the game's paper (as INTEL's reports, Kit/PaperArt), with Show on map and, for a message that
    // came with a paper (the opening SITREP, a battle's report), Read. Rebuilt only when the feed, the filter, the days or the marks change
    // (counters compared each tick, nothing made). The bell's badge counts the notable ones told since the window was last open.
    public sealed class MessagesViewModel : ViewModel, IStripPanel
    {
        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Messages", StripGlyphs.Bell, "the newest first"));

        private static readonly Brush Lit = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        private static readonly Brush AllSwatch = new SolidColorBrush(Color.FromArgb(255, 0xE6, 0xE8, 0xEA));
        private static readonly Dictionary<MessageKind, Brush> Brushes = new Dictionary<MessageKind, Brush>
        {
            [MessageKind.Contact] = new SolidColorBrush(Color.FromArgb(255, 0xE2, 0x60, 0x60)),
            [MessageKind.Battle] = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0x8A, 0x50)),
            [MessageKind.Landing] = new SolidColorBrush(Color.FromArgb(255, 0xD9, 0xA4, 0x41)),
            [MessageKind.Fleet] = new SolidColorBrush(Color.FromArgb(255, 0x7F, 0xB2, 0xE5)),
            [MessageKind.Air] = new SolidColorBrush(Color.FromArgb(255, 0x9F, 0xC8, 0xF0)),
            [MessageKind.Supply] = new SolidColorBrush(Color.FromArgb(255, 0x8F, 0xD1, 0x8F)),
            [MessageKind.Production] = new SolidColorBrush(Color.FromArgb(255, 0xC0, 0xA0, 0xE0)),
            [MessageKind.Admiralty] = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xD0, 0x80)),
            [MessageKind.Economy] = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xB8, 0xC0)),
            [MessageKind.Other] = new SolidColorBrush(Color.FromArgb(255, 0xB0, 0xB8, 0xC0)),
        };

        private readonly CampaignSim _sim;
        private readonly Action<SideMessage> _show;
        private readonly Action _readSitrep;
        // ((Rework Q1.1) Opens a battle report again (CampaignUI.OpenReport, as the Victory window's Battles tab does): set by CampaignUI.)
        internal Action<BattleReport> OpenReport;
        // ((Rework P7, package U) "Read the report" under a warning's paper: its report in INTELLIGENCE, REPORTS
        // (CampaignUI.OpenIntelReport): set by CampaignUI.)
        internal Action<int> OpenIntelReport;

        private MessageKind? _filter;
        private bool _notableOnly;
        private int _days = MessageLog.DaysBuilt;
        // The days the player folded or opened (open: true); the others by default, the newest open, the others folded.
        private readonly Dictionary<DateTime, bool> _folds = new Dictionary<DateTime, bool>();
        private SideMessage _selected;
        // The notable messages counted seen when the window was opened (those told after unread: their dots), and those read since (selected).
        private int _seenAtOpen;
        private readonly HashSet<SideMessage> _read = new HashSet<SideMessage>();
        private bool _wasOpen;
        // What the columns were built from (compared each tick: nothing made): the feed's count, the day, the revision of our own marks
        // (filter, tick, folds, selection, older days, mark all read).
        private int _feedRevision;
        private int _builtTold = -1, _builtNotable = -1, _builtRevision = -1, _revision;
        private readonly List<int> _filterKeys = new List<int>(MessageLog.KindCount + 1);
        private DateTime _builtDay;
        private readonly List<MessageLog.Day> _groups = new List<MessageLog.Day>();
        private readonly int[] _counts = new int[MessageLog.KindCount];
        private int _all;
        // The badge's last figures (told on change only).
        private int _badgeTold = -1, _badgeSeen = -1, _badgeNotable = -1;
        private Brush _badgeBrush;

        // How many notices and alerts there had been when the panel was last open (the badge counts the rest): kept in the campaign's state,
        // saved (0.22: this view model is made again after every battle and load).
        private int SeenNotable { get => _sim.State.FeedSeen; set => _sim.State.FeedSeen = value; }

        internal MessagesViewModel(CampaignSim sim, Action<SideMessage> show, Action readSitrep)
        {
            _sim = sim;
            _show = show;
            _readSitrep = readSitrep;
            MarkAllReadCommand = Command("Messages: mark all read", () =>
            {
                _seenAtOpen = _sim.State.FeedNotable;
                _read.Clear();
                Changed();
            });
            OlderCommand = Command("Messages: older days", () =>
            {
                _days += MessageLog.DaysBuilt;
                Changed();
            });
            PaperShowCommand = Command("Messages: show on map", () =>
            {
                if (_selected?.Where != null && (!_sim.GuestView || Ours.Contains(_selected)))
                    _show(_selected);
            });
            PaperReadCommand = Command("Messages: read its paper", () => Read(_selected));
        }

        private List<SideMessage> Ours => _sim.State.Feed;

        private void Changed()
        {
            _revision++;
            Refresh();
        }

        // --- The bell's badge (every tick, told on change only) ---------------------------------------------------------------------------

        // The badge: notices and alerts come since the panel was last open ("" when none; routine news doesn't count).
        public string Unread
        {
            get
            {
                int n = _sim.State.FeedNotable - SeenNotable;
                return n <= 0 ? "" : n > 99 ? "99+" : n.ToString();
            }
        }

        public Visibility UnreadVisibility => _sim.State.FeedNotable - SeenNotable > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The badge's colour: an alert among the unread makes it red. (Worked out only when the feed or the seen mark changes: a LINQ chain over
        // the whole feed ran every tick.)
        public Brush UnreadBrush => _badgeBrush ?? (_badgeBrush = UnreadAlert() ? Brushes[MessageKind.Contact] : Lit);

        private bool UnreadAlert()
        {
            int unread = _sim.State.FeedNotable - SeenNotable;
            List<SideMessage> feed = Ours;
            for (int i = feed.Count - 1; i >= 0 && unread > 0; i--)
            {
                if (!MessageLog.IsNotable(feed[i]))
                    continue;
                if (feed[i].Level == MessageLevel.Alert)
                    return true;
                unread--;
            }
            return false;
        }

        // Called each tick: the badge follows the feed; the open window counts all as seen (its own dots keep what was unread at its opening).
        internal void Tick(bool open)
        {
            if (open)
                Opened();
            else
                _wasOpen = false;
            CampaignState state = _sim.State;
            if (state.FeedTold == _badgeTold && SeenNotable == _badgeSeen && state.FeedNotable == _badgeNotable)
                return;
            _badgeTold = state.FeedTold;
            _badgeSeen = SeenNotable;
            _badgeNotable = state.FeedNotable;
            _badgeBrush = null;
            OnChanged(nameof(Unread));
            OnChanged(nameof(UnreadVisibility));
            OnChanged(nameof(UnreadBrush));
        }

        // The window open: at its opening the unread ones are noted (their dots), then everything counts as seen for the badge.
        private void Opened()
        {
            if (!_wasOpen)
            {
                _wasOpen = true;
                _seenAtOpen = SeenNotable;
                _read.Clear();
                _revision++;
            }
            SeenNotable = _sim.State.FeedNotable;
        }

        // --- The columns ------------------------------------------------------------------------------------------------------------------

        public ObservableCollection<MessageFilter> Filters { get; } = new ObservableCollection<MessageFilter>();
        public ObservableCollection<MessageDay> Days { get; } = new ObservableCollection<MessageDay>();
        private string _empty;
        public string Empty { get => _empty; private set { if (Set(ref _empty, value)) OnChanged(nameof(EmptyVisibility)); } }
        public Visibility EmptyVisibility => string.IsNullOrEmpty(_empty) ? Visibility.Collapsed : Visibility.Visible;
        private bool _older;
        public Visibility OlderVisibility => _older ? Visibility.Visible : Visibility.Collapsed;
        public ICommand OlderCommand { get; }
        public ICommand MarkAllReadCommand { get; }

        // The "Notable only" tick: notices and alerts only.
        public bool NotableOnly
        {
            get => _notableOnly;
            set
            {
                if (Set(ref _notableOnly, value))
                    Changed();
            }
        }

        public override void Refresh()
        {
            Opened();
            CampaignState state = _sim.State;
            DateTime day = state.Now.Date;
            if (_sim.GuestView && _feedRevision != _sim.GuestFeedRevision)
            {
                _feedRevision = _sim.GuestFeedRevision;
                SideMessage Current(SideMessage item)
                {
                    if (item == null) return null;
                    long index = item.SharedSequence - state.FeedTold + state.Feed.Count;
                    return index >= 0 && index < state.Feed.Count && state.Feed[(int)index].SharedSequence == item.SharedSequence
                        ? state.Feed[(int)index] : null;
                }
                _selected = Current(_selected);
                var before = new List<SideMessage>(_read);
                _read.Clear();
                foreach (var read in before) if (Current(read) is SideMessage current) _read.Add(current);
                _revision++;
            }
            // (FeedNotable too: CampaignState.Quiet turns a notice told routine without a new message.)
            if (state.FeedTold == _builtTold && state.FeedNotable == _builtNotable && _revision == _builtRevision && day == _builtDay)
                return;
            _builtTold = state.FeedTold;
            _builtNotable = state.FeedNotable;
            _builtRevision = _revision;
            _builtDay = day;
            List<SideMessage> ours = Ours;

            // KINDS: All, then each kind told (under the Notable only tick; the one chosen kept), its count beside its name.
            _all = MessageLog.Counts(ours, _notableOnly, _counts);
            // (Keyed by MessageLog.KeyOf, never null: All's null key threw in RowSync's dictionary.)
            MessageLog.FilterKeys(_counts, _filter, _filterKeys);
            RowSync.Sync(Filters, _filterKeys, f => f.Key, k => k, Filter, (row, k) => FillFilter(row));

            // The log: the days shown, the newest first; the newest open unless folded, the others folded unless opened; rows only in open days.
            bool older = MessageLog.Group(ours, _filter, _notableOnly, _days, state.Definition.start, state.FeedNotable, _seenAtOpen, _groups);
            if (older != _older)
            {
                _older = older;
                OnChanged(nameof(OlderVisibility));
            }
            // (Selected, by a click or as the newest when none is: read, its dot gone for good.)
            if (_selected == null || !Listed(_selected))
            {
                _selected = _groups.Count > 0 ? _groups[0].Entries[0].Message : null;
                if (_selected != null)
                    _read.Add(_selected);
            }
            RowSync.Sync(Days, _groups, d => d.Date, g => g.Date, MakeDay, FillDay);
            Empty = _groups.Count == 0 ? MessageLog.EmptyText(ours.Count, _filter, _notableOnly, Name) : "";
            FillPaper();
            FillHeader(state);
        }

        private bool Listed(SideMessage message)
        {
            foreach (MessageLog.Day d in _groups)
                foreach (MessageLog.Entry e in d.Entries)
                    if (ReferenceEquals(e.Message, message))
                        return true;
            return false;
        }

        private MessageFilter Filter(int key)
        {
            MessageKind? kind = MessageLog.KindOf(key);
            var row = new MessageFilter
            {
                Key = key,
                Name = kind is MessageKind k ? Name(k) : "All",
                Swatch = kind is MessageKind s ? Brushes[s] : AllSwatch,
                Command = Command("Messages: filter", () =>
                {
                    if (_filter == kind)
                        return;
                    _filter = kind;
                    _selected = null;
                    Changed();
                }),
            };
            FillFilter(row);
            return row;
        }

        private void FillFilter(MessageFilter row)
        {
            row.Count = (row.Kind is MessageKind k ? _counts[(int)k] : _all).ToString();
            row.Selected = row.Kind == _filter;
        }

        private MessageDay MakeDay(MessageLog.Day group)
        {
            var day = new MessageDay { Date = group.Date };
            day.ToggleCommand = Command("Messages: fold the day", () =>
            {
                _folds[day.Date] = !day.Open;
                Changed();
            });
            FillDay(day, group);
            return day;
        }

        private void FillDay(MessageDay day, MessageLog.Day group)
        {
            day.Title = group.Title;
            day.Count = group.CountText;
            day.Open = _folds.TryGetValue(group.Date, out bool open) ? open : ReferenceEquals(_groups[0], group);
            if (!day.Open)
            {
                // (A folded day keeps no rows: only the open days' are built.)
                if (day.Rows.Count > 0)
                    day.Rows.Clear();
                return;
            }
            RowSync.Sync(day.Rows, group.Entries, r => r.Message, e => e.Message, Row, FillRow);
        }

        private MessageRow Row(MessageLog.Entry entry)
        {
            SideMessage message = entry.Message;
            var row = new MessageRow
            {
                Message = message,
                Time = TimeText.Clock(message.At),
                Category = Name(message.Kind),
                CategoryBrush = Brushes[message.Kind],
                // (The opening SITREP by its subject and first line, 0.22: it was a wall of text here; Read opens the paper.)
                Text = Story.IsOpening(message) ? MessageLog.OpeningRow(message.Text) : message.Text,
                Weight = MessageLog.IsNotable(message) ? FontWeights.Bold : FontWeights.Normal,
                CanShow = message.Where != null,
                SelectCommand = Command("Messages: select", () => Select(message)),
                ShowCommand = Command("Show", () => { if (!_sim.GuestView || Ours.Contains(message)) _show(message); }),
                ReadCommand = Command("Read", () => Read(message)),
            };
            FillRow(row, entry);
            return row;
        }

        private void FillRow(MessageRow row, MessageLog.Entry entry)
        {
            row.CanRead = Readable(entry.Message);
            row.Selected = ReferenceEquals(entry.Message, _selected);
            row.Unread = entry.Unread && !_read.Contains(entry.Message) && !row.Selected;
        }

        private void Select(SideMessage message)
        {
            if (ReferenceEquals(message, _selected) || _sim.GuestView && !Ours.Contains(message))
                return;
            _selected = message;
            _read.Add(message);
            Changed();
        }

        // Whether a message comes with a paper to read again: the opening SITREP, a battle's report while it is kept.
        // ((Rework P7, package U) And a warning's line, its report while it is kept: IntelWarnings.ReportOf.)
        private bool Readable(SideMessage message) =>
            Story.IsOpening(message) ? _readSitrep != null
            : message?.IntelReport > 0 ? OpenIntelReport != null && IntelWarnings.ReportOf(_sim.State, message) != null
            : OpenReport != null && MessageLog.ReportOf(_sim.State, message) != null;

        private void Read(SideMessage message)
        {
            if (_sim.GuestView && !Ours.Contains(message)) return;
            if (message == null)
                return;
            if (Story.IsOpening(message))
                _readSitrep?.Invoke();
            else if (message.IntelReport > 0)
            {
                if (IntelWarnings.ReportOf(_sim.State, message) != null)
                    OpenIntelReport?.Invoke(message.IntelReport);
            }
            else if (MessageLog.ReportOf(_sim.State, message) is BattleReport report)
                OpenReport?.Invoke(report);
        }

        // --- The header -------------------------------------------------------------------------------------------------------------------

        private void FillHeader(CampaignState state)
        {
            MessageLog.TodayFigures today = MessageLog.Today(state, state.Now);
            Header.Context = $"Day {WarPapers.DayOfWar(state, state.Now)} · the newest first";
            Header[0].Fill("Today", today.All.ToString(), today.Notable == 1 ? "1 notable" : $"{today.Notable} notable",
                           tip: "Messages told today (Z), and the notices and alerts among them");
            Header[1].Fill("Battles", today.Battles.ToString(), today.Lost > 0 ? $"today · {today.Lost} lost" : "today",
                           tip: "Our battles and air strikes today (their reports), and those lost");
            Header[2].Fill("Contacts", today.Contacts.ToString(), "reports today", tip: "Contact reports told today");
            string kinds = "";
            foreach (MessageKind k in today.AlertKinds)
                kinds = kinds.Length == 0 ? Name(k) : $"{kinds}, {Name(k)}";
            // ((Rework P7, package U) With warnings today: "2 warnings · 1 raid".)
            Header[3].Fill("Alerts", today.Alerts.ToString(), today.Alerts > 0 ? MessageLog.AlertsLine(today) ?? kinds : "none today", warn: today.Alerts > 0,
                           tip: today.Alerts > 0 ? $"Alerts today: {kinds}" : "No alerts today");
        }

        // --- The selected message on the paper --------------------------------------------------------------------------------------------

        private SideMessage _paperFor;
        private IntelBoard.Message _message;
        private TextureSource _paper;
        public TextureSource PaperImage { get => _paper; private set => Set(ref _paper, value); }
        public Visibility MessageVisibility => _message != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoMessageVisibility => _message == null ? Visibility.Visible : Visibility.Collapsed;
        public string MsgDepartment => _message?.Department;
        public string MsgBanner => _message?.Banner;
        public string MsgPrecedence => _message?.Precedence;
        public string MsgPrecedenceLine => _message?.PrecedenceLine;
        public string MsgRouting => _message?.Routing;
        public string MsgFrom => _message?.From;
        public string MsgTo => _message?.To;
        public string MsgInfo => _message?.Info;
        public string MsgSubject => _message?.Subject;
        public string MsgClassification => _message?.Classification;
        public string MsgNumber => _message?.Number;
        public string MsgSender => _message?.Sender;
        public List<string> MsgParagraphs => _message?.Paragraphs;
        private bool _canShow, _canRead;
        private string _readLabel;
        public Visibility PaperShowVisibility => _canShow ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PaperReadVisibility => _canRead ? Visibility.Visible : Visibility.Collapsed;
        public string PaperReadLabel { get => _readLabel; private set => Set(ref _readLabel, value); }
        public ICommand PaperShowCommand { get; }
        public ICommand PaperReadCommand { get; }

        private void FillPaper()
        {
            bool canShow = _selected?.Where != null, canRead = _selected != null && Readable(_selected);
            if (canShow != _canShow)
            {
                _canShow = canShow;
                OnChanged(nameof(PaperShowVisibility));
            }
            if (canRead != _canRead)
            {
                _canRead = canRead;
                OnChanged(nameof(PaperReadVisibility));
            }
            PaperReadLabel = Story.IsOpening(_selected) ? "Read the SITREP" : _selected?.IntelReport > 0 ? "Read the report" : "Read the battle report";
            if (ReferenceEquals(_selected, _paperFor))
                return;
            bool had = _message != null;
            _paperFor = _selected;
            // (The game's paper, read once and kept while the campaign screen is up: Kit/PaperArt.)
            if (_selected != null)
                PaperImage ??= PaperArt.Picture();
            _message = _selected != null ? MessageLog.PaperOf(_sim.State, _selected) : null;
            if (had != (_message != null))
            {
                OnChanged(nameof(MessageVisibility));
                OnChanged(nameof(NoMessageVisibility));
            }
            foreach (string name in PaperFields)
                OnChanged(name);
        }

        private static readonly string[] PaperFields = { nameof(MsgDepartment), nameof(MsgBanner), nameof(MsgPrecedence), nameof(MsgPrecedenceLine), nameof(MsgRouting),
            nameof(MsgFrom), nameof(MsgTo), nameof(MsgInfo), nameof(MsgSubject), nameof(MsgClassification), nameof(MsgNumber), nameof(MsgSender), nameof(MsgParagraphs) };

        internal static string Name(MessageKind kind) => kind switch
        {
            MessageKind.Contact => "Contacts",
            MessageKind.Battle => "Battles",
            MessageKind.Landing => "Landings",
            MessageKind.Fleet => "Fleet",
            MessageKind.Air => "Air",
            MessageKind.Supply => "Supply",
            MessageKind.Production => "Shipyard",
            MessageKind.Admiralty => "Admiralty",
            MessageKind.Economy => "Economy",
            _ => "Other",
        };
    }
}
