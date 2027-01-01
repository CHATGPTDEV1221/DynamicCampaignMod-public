using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework F5) One post of a commander's career as shown: "Captain · DESRON 15", its dates, how it ended (Core/Sim/CommanderView.
    // Career). Kept by its post's place in the career (RowSync).)
    public sealed class CareerRow : Observable
    {
        internal string Key;
        private string _post, _dates, _ended;
        private Brush _brush;
        public string Post { get => _post; internal set => Set(ref _post, value); }
        public string Dates { get => _dates; internal set => Set(ref _dates, value); }
        public string Ended { get => _ended; internal set => Set(ref _ended, value); }
        public Brush Brush { get => _brush; internal set => Set(ref _brush, value); }
    }

    // ((Rework Q1.8, view 4) A line of the roster table: a commander at a post, in the reserve pool or lost; their portrait thumb, name, post,
    // rank insignia, traits (what each does in the tip), grade and record; selected the orange tint and edge. Kept by person (RowSync).)
    public sealed class RosterRow : Observable
    {
        internal int PersonId, NodeId;
        private string _title, _post, _traits, _traitsTip, _record;
        private bool _selected;
        private double _opacity = 1;
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Post { get => _post; internal set => Set(ref _post, value); }
        public string Traits { get => _traits; internal set => Set(ref _traits, value); }
        public string TraitsTip { get => _traitsTip; internal set => Set(ref _traitsTip, value); }
        public string Record { get => _record; internal set => Set(ref _record, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public double Opacity { get => _opacity; internal set => Set(ref _opacity, value); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public ICommand SelectCommand { get; internal set; }
        // (Their navy: its flag (the game's, its first nation's) and name; their status: at post, reserve, lost.)
        private string _navyName, _status;
        private ImageSource _flag;
        public string NavyName { get => _navyName; internal set => Set(ref _navyName, value); }
        public ImageSource Flag
        {
            get => _flag;
            internal set
            {
                if (Set(ref _flag, value))
                    OnChanged(nameof(FlagVisibility));
            }
        }
        public Visibility FlagVisibility => _flag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Status { get => _status; internal set => Set(ref _status, value); }
    }

    // ((Rework Q1.8, view 4: "Post to fill" band) One of a vacant post's three candidates as a card: portrait, name, traits, record, Appoint.)
    public sealed class CandidateCard : Observable
    {
        internal int PersonId;
        public string Title { get; internal set; }
        public string Traits { get; internal set; }
        public string Record { get; internal set; }
        public string Tip { get; internal set; }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public ICommand AppointCommand { get; internal set; }
    }

    // ((Rework Q1.8) A vacant post: its name, the countdown to the first's taking over, its three candidates.)
    public sealed class VacancyBand : Observable
    {
        internal int NodeId;
        internal string Review;
        private string _countdown = "";
        public string Title { get; internal set; }
        public string Countdown { get => _countdown; internal set => Set(ref _countdown, value); }
        public ObservableCollection<CandidateCard> Candidates { get; } = new ObservableCollection<CandidateCard>();
    }

    // ((Rework Q1.8, view 4) The commander selected in the roster: the large portrait (or no photo), the rank insignia, name, rank, navy and
    // post, the grade, the figure boxes, the traits with what each does, a Veteran's trait to assign (once), the career; Show his command, Relieve
    // (two clicks).
    public sealed class PersonPanel : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _showVisibility = Visibility.Collapsed, _relieveVisibility = Visibility.Collapsed, _assignVisibility = Visibility.Collapsed;
        private string _name = "", _rankLine = "", _grade = "", _assignText = "", _message = "", _relieveText = CommandDetail.RelieveLabel, _relieveTip, _status = "";
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string RankLine { get => _rankLine; internal set => Set(ref _rankLine, value); }
        public string Grade { get => _grade; internal set => Set(ref _grade, value); }
        public string Status { get => _status; internal set => Set(ref _status, value); }
        public ObservableCollection<FigureBox> Figures { get; } = new ObservableCollection<FigureBox>();
        public ObservableCollection<TraitTag> Traits { get; } = new ObservableCollection<TraitTag>();
        public Visibility AssignVisibility { get => _assignVisibility; internal set => Set(ref _assignVisibility, value); }
        public string AssignText { get => _assignText; internal set => Set(ref _assignText, value); }
        public ObservableCollection<TraitTag> Assignable { get; } = new ObservableCollection<TraitTag>();
        public ObservableCollection<CareerRow> Career { get; } = new ObservableCollection<CareerRow>();
        public ICommand ShowCommand { get; internal set; }
        public Visibility ShowVisibility { get => _showVisibility; internal set => Set(ref _showVisibility, value); }
        public ICommand RelieveCommand { get; internal set; }
        public string RelieveText { get => _relieveText; internal set => Set(ref _relieveText, value); }
        public string RelieveTip { get => _relieveTip; internal set => Set(ref _relieveTip, value); }
        public Visibility RelieveVisibility { get => _relieveVisibility; internal set => Set(ref _relieveVisibility, value); }
        public string Message { get => _message; internal set => Set(ref _message, value); }
        internal readonly TwoClick Confirm = new TwoClick();
    }

    // --- (Rework Q1.8; Rework F5) The Commanders tab: "Post to fill" bands (each vacant post's
    // three candidates as cards, Appoint; the countdown to the first's taking over); the roster as a sortable table (COMMANDER, POST, RANK,
    // RECORD) filtered by one switch (All / At posts / Reserve / Lost); the selected commander's record on the right. Cut: RosterNote (the
    // header's context line), the 20-high chip filters with a 60 label (one switch), Status as a second line (the filter says it). Rebuilt on a
    // change of the staff (WalkStaff: plain loops into integers), the filter, the sort, the selection; the countdown on a new clock minute. ---
    public sealed partial class AdmiraltyViewModel
    {
        private static readonly Brush PersonalityBrush = new SolidColorBrush(Color.FromArgb(255, 0x9E, 0xC3, 0xE6));
        private static readonly Brush FlawBrush = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x8A, 0x70));
        private static readonly Brush EarnedBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xC0, 0x50));
        private static readonly Brush AssignedBrush = GoodBar;

        internal static Brush KindBrush(string kind) => kind switch
        {
            "Flaw" => FlawBrush,
            "Earned" => EarnedBrush,
            "Assigned" => AssignedBrush,
            _ => PersonalityBrush,
        };

        private readonly CommanderView.RosterFilter _rosterFilter = new CommanderView.RosterFilter();
        private int _personId;
        private Visibility _rosterEmptyVisibility = Visibility.Collapsed, _vacantVisibility = Visibility.Collapsed;
        private string _nameTag, _postTag, _rankTag, _recordTag, _navyTag, _statusTag, _naviesKey;

        public ObservableCollection<VacancyBand> Vacancies { get; } = new ObservableCollection<VacancyBand>();
        public Visibility VacantVisibility { get => _vacantVisibility; private set => Set(ref _vacantVisibility, value); }
        public ObservableCollection<RosterRow> RosterRows { get; } = new ObservableCollection<RosterRow>();
        public ObservableCollection<SwitchChoice> RosterFilters { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility RosterEmptyVisibility { get => _rosterEmptyVisibility; private set => Set(ref _rosterEmptyVisibility, value); }
        public PersonPanel Person { get; } = new PersonPanel();
        public string NameTag { get => _nameTag; private set => Set(ref _nameTag, value); }
        public string PostTag { get => _postTag; private set => Set(ref _postTag, value); }
        public string RankTag { get => _rankTag; private set => Set(ref _rankTag, value); }
        public string RecordTag { get => _recordTag; private set => Set(ref _recordTag, value); }
        public ICommand NameSortCommand { get; private set; }
        public ICommand PostSortCommand { get; private set; }
        public ICommand RankSortCommand { get; private set; }
        public ICommand RecordSortCommand { get; private set; }
        // (The navy and grade filters back, as two small switches beside the status one; sorting by navy and status too.)
        public ObservableCollection<SwitchChoice> RosterNavies { get; } = new ObservableCollection<SwitchChoice>();
        public ObservableCollection<SwitchChoice> RosterGrades { get; } = new ObservableCollection<SwitchChoice>();
        public string NavyTag { get => _navyTag; private set => Set(ref _navyTag, value); }
        public string StatusTag { get => _statusTag; private set => Set(ref _statusTag, value); }
        public ICommand NavySortCommand { get; private set; }
        public ICommand StatusSortCommand { get; private set; }
        public string RosterRule => "Relieve sends a commander to the reserve pool; you pick the new one among three (the first takes over after an hour). "
                                    + "A commander gains experience in battle: Green, Seasoned, then Veteran, when you pick one trait to assign (once).";

        private void MakeCommanders()
        {
            (CommanderStatus? Status, string Name, string Tip)[] filters =
            {
                (null, "All", "At their posts, in the reserve and lost"), (CommanderStatus.Active, "At posts", "Only those at their posts"),
                (CommanderStatus.Reserve, "Reserve", "Only the reserve pool"), (CommanderStatus.Lost, "Lost", "Only those lost"),
            };
            foreach (var f in filters)
            {
                CommanderStatus? status = f.Status;
                RosterFilters.Add(new SwitchChoice(f.Name, Command("Roster filter", () =>
                {
                    _rosterFilter.Status = status;
                    _rosterSignature.Reset();
                    Refresh();
                }), f.Tip, status == null));
            }
            NameSortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Name));
            PostSortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Post));
            RankSortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Rank));
            RecordSortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Grade));
            NavySortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Navy));
            StatusSortCommand = Command("Roster sort", () => SortBy(CommanderView.RosterSort.Status));
            RosterGrades.Add(GradeChoice(null, "All", "Every grade"));
            foreach (string grade in CommanderView.Grades)
                RosterGrades.Add(GradeChoice(grade, grade, $"Only the {grade} ones"));
            Person.ShowCommand = Command("Commander show his command", () =>
            {
                if (Commanders.NodeOf(_sim.State, PersonNow()) is CommandNode node)
                    ShowNode(node.Id);
            });
            Person.RelieveCommand = Command("Roster relieve", RelievePerson);
            SortTags();
        }

        private void ResetCommanders()
        {
            _rosterSignature.Reset();
            _vacanciesSignature.Reset();
            _personSignature.Reset();
            _commandersHeaderSignature.Reset();
        }

        private void SortBy(CommanderView.RosterSort sort)
        {
            CommanderView.RosterFilter f = _rosterFilter;
            if (f.Sort == sort)
                f.Descending = !f.Descending;
            else
            {
                f.Sort = sort;
                f.Descending = false;
            }
            SortTags();
            _rosterSignature.Reset();
            Refresh();
        }

        // (SortHead's Tag: "up" while sorted by it as it first sorts, "down" the other way; null otherwise.)
        private void SortTags()
        {
            CommanderView.RosterFilter f = _rosterFilter;
            string Tag(CommanderView.RosterSort s) => f.Sort != s ? null : f.Descending ? "down" : "up";
            NameTag = Tag(CommanderView.RosterSort.Name);
            PostTag = Tag(CommanderView.RosterSort.Post);
            RankTag = Tag(CommanderView.RosterSort.Rank);
            RecordTag = Tag(CommanderView.RosterSort.Grade);
            NavyTag = Tag(CommanderView.RosterSort.Navy);
            StatusTag = Tag(CommanderView.RosterSort.Status);
        }

        private SwitchChoice GradeChoice(string grade, string name, string tip) => new SwitchChoice(name, Command("Roster grade", () =>
        {
            _rosterFilter.Grade = grade;
            _rosterSignature.Reset();
            Refresh();
        }), tip, grade == null);

        // The navy switch: All, then each navy in the roster (its short name, the whole in the tip); made again only when the navies change.
        private void RefreshNavies(List<CommanderView.RosterLine> all)
        {
            CommanderView.RosterFilter f = _rosterFilter;
            // (A navy filtered on that has no one left: back to all.)
            if (f.Navy != null && all.All(l => l.Navy != f.Navy))
                f.Navy = null;
            var navies = all.GroupBy(l => l.Navy).OrderBy(g => g.First().NavyName, StringComparer.OrdinalIgnoreCase).Select(g => (Id: g.Key, Name: g.First().NavyName)).ToList();
            string key = string.Join(",", navies.Select(n => n.Id));
            if (key != _naviesKey)
            {
                _naviesKey = key;
                RosterNavies.Clear();
                RosterNavies.Add(NavyChoice(null, "All", "Every navy"));
                foreach (var (id, name) in navies)
                    RosterNavies.Add(NavyChoice(id, (id ?? "").ToUpperInvariant(), $"Only the {name}'s"));
            }
            foreach (SwitchChoice c in RosterNavies)
                c.On = c.Name == "All" ? f.Navy == null : string.Equals(c.Name, f.Navy?.ToUpperInvariant(), StringComparison.Ordinal);
            for (int i = 0; i < RosterGrades.Count; i++)
                RosterGrades[i].On = i == 0 ? f.Grade == null : f.Grade == CommanderView.Grades[i - 1];
        }

        private SwitchChoice NavyChoice(string navy, string name, string tip) => new SwitchChoice(name, Command("Roster navy", () =>
        {
            _rosterFilter.Navy = navy;
            _rosterSignature.Reset();
            Refresh();
        }), tip);

        private CommanderPerson PersonNow() => _personId == 0 ? null : Commanders.StaffOf(_sim.State)?.Person(_personId);

        // ---- The walk: the staff into integers (plain loops) ----

        private int _staffHash, _atPosts, _flagOfficers, _reserve, _lost;
        private CommanderPerson _lastLost;
        private readonly ViewSignature _rosterSignature = new ViewSignature(), _vacanciesSignature = new ViewSignature(), _personSignature = new ViewSignature(),
            _commandersHeaderSignature = new ViewSignature(), _countdownSignature = new ViewSignature();

        private void WalkStaff(CampaignState state)
        {
            CommanderStaff staff = state.Command?.Staff;
            int hash = 17, atPosts = 0, flags = 0, reserve = 0, lost = 0, vacant = 0, takeover = int.MaxValue;
            CommanderPerson lastLost = null;
            DateTime lastEnded = default;
            if (staff != null)
            {
                List<CommanderPerson> people = staff.People;
                for (int i = 0; i < people.Count; i++)
                {
                    CommanderPerson p = people[i];
                    hash = unchecked((((hash * 31 + p.Id) * 5 + (int)p.Status) * 31 + p.NodeId) * 31 + (int)Math.Floor(p.Xp * 10));
                    hash = unchecked((((hash * 31 + p.Battles) * 31 + p.Won) * 31 + p.Lost) * 31 + p.ShipsLost);
                    hash = unchecked((hash * 31 + (int)Math.Floor(p.TonnageSunk)) * 31 + AdmiraltyList.Hash(p.RankKey));
                    hash = unchecked((((hash * 7 + p.Personality.Count) * 7 + p.Flaws.Count) * 7 + p.Earned.Count) * 31 + AdmiraltyList.Hash(p.Assigned));
                    for (int k = 0; k < p.Earned.Count; k++)
                        hash = unchecked(hash * 31 + AdmiraltyList.Hash(p.Earned[k]));
                    hash = unchecked((hash * 31 + p.Career.Count) * 31 + (int)(p.Since.Ticks / TimeSpan.TicksPerMinute) + AdmiraltyList.Hash(p.Post));
                    switch (p.Status)
                    {
                        case CommanderStatus.Active:
                            atPosts++;
                            if (AdmiraltyList.RankIndex(p.RankKey) > 0)
                                flags++;
                            break;
                        case CommanderStatus.Reserve:
                            reserve++;
                            break;
                        case CommanderStatus.Lost:
                            lost++;
                            // ((Q1.8) The latest lost: his last post ended last (an older save's, no career: by its order).)
                            DateTime ended = p.Career.Count > 0 ? p.Career[p.Career.Count - 1].To : default;
                            if (lastLost == null || ended >= lastEnded)
                            {
                                lastLost = p;
                                lastEnded = ended;
                            }
                            break;
                    }
                }
                List<Replacement> open = staff.Replacements;
                for (int i = 0; i < open.Count; i++)
                {
                    Replacement r = open[i];
                    vacant++;
                    hash = unchecked((hash * 31 + r.NodeId) * 31 + (int)(r.Opened.Ticks / TimeSpan.TicksPerMinute));
                    for (int k = 0; k < r.Candidates.Count; k++)
                        hash = unchecked(hash * 31 + r.Candidates[k]);
                    takeover = Math.Min(takeover, TakeoverMinutes(state, r));
                }
            }
            _staffHash = hash;
            _atPosts = atPosts;
            _flagOfficers = flags;
            _reserve = reserve;
            _lost = lost;
            _lastLost = lastLost;
            _vacant = vacant;
            _takeoverMinutes = takeover == int.MaxValue ? -1 : takeover;
        }

        private void RefreshCommanders(CampaignState state)
        {
            if (_vacanciesSignature.Begin().Add(_staffHash).Changed())
                BuildVacancies(state);
            if (_countdownSignature.Begin().Add(_staffHash).Add(_minute).Changed())
                BuildCountdowns(state);
            if (_rosterSignature.Begin().Add(_staffHash).Add(_treeHash).Add(_personId).Changed())
                BuildRoster(state);
            if (_personSignature.Begin().Add(_staffHash).Add(_treeHash).Add(_personId).Add((int)(state.Now.Ticks / TimeSpan.TicksPerDay)).Changed())
                BuildPerson(state);
            if (_commandersHeaderSignature.Begin().Add(_atPosts).Add(_flagOfficers).Add(_reserve).Add(_lost).Add(_lastLost?.Id ?? 0).Add(_staffHash).Changed())
                BuildCommandersHeader(state);
            if (!Person.Confirm.Armed(DateTime.UtcNow) && Person.RelieveText != CommandDetail.RelieveLabel)
                Person.RelieveText = CommandDetail.RelieveLabel;
        }

        private void BuildCommandersHeader(CampaignState state)
        {
            Built("commanders header");
            Header.Context = $"Our commanders · {_atPosts} at their posts, {_reserve} in reserve, {_lost} lost";
            Header[0].Fill("At posts", $"{_atPosts}", _flagOfficers == 0 ? "no flag officers" : $"{_flagOfficers} flag {(_flagOfficers == 1 ? "officer" : "officers")}", tip: "Commanders at their posts");
            Header[1].Fill("Reserve", $"{_reserve}", _reserve == 0 ? "none" : "ready", tip: "The reserve pool: candidates for a post to fill");
            CommanderPost last = _lastLost?.Career.LastOrDefault();
            Header[2].Fill("Lost", $"{_lost}", _lastLost == null ? "none" : $"{Commanders.Title(state, _lastLost)}" + (last != null && !last.Open ? $", {TimeText.Day(last.To)}" : ""),
                tip: "Commanders lost with their flagship or their command");
            Header[3].Clear();
            Header[4].Clear();
        }

        // The posts to fill: each its three candidates (from CommanderView.CardOf: who, their traits; their record and portrait).
        private void BuildVacancies(CampaignState state)
        {
            Built("vacancies");
            List<CommandNode> vacant = CommanderView.Vacant(state);
            CommanderStaff staff = Commanders.StaffOf(state);
            RowSync.Sync(Vacancies, vacant, v => v.NodeId, n => n.Id, n => new VacancyBand { NodeId = n.Id, Title = $"Post to fill: {n.Commander}" }, null);
            foreach (VacancyBand band in Vacancies)
            {
                CommandNode node = state.Command.Node(band.NodeId);
                CommanderView.Card card = CommanderView.CardOf(state, node);
                int nodeId = band.NodeId;
                string review = SharedControl ? Core.Multiplayer.DecisionGuard.Vacancy(state, nodeId) : null;
                if (band.Review != review) { band.Candidates.Clear(); band.Review = review; }
                RowSync.Sync(band.Candidates, card?.Candidates ?? new List<CommanderView.CandidateLine>(), c => c.PersonId, c => c.PersonId, c => new CandidateCard
                {
                    PersonId = c.PersonId, Title = c.Title, Traits = $"{c.Grade} · {c.Traits}", Tip = c.Tip,
                    Record = AdmiraltyList.ShortRecord(staff?.Person(c.PersonId)),
                    AppointCommand = Command("Appoint commander", () => Appoint(nodeId, c.PersonId, review)),
                }, null);
                foreach (CandidateCard c in band.Candidates)
                    c.Picture.Show(state, staff?.Person(c.PersonId), _pictures);
            }
            VacantVisibility = Vacancies.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _countdownSignature.Reset();
        }

        private void BuildCountdowns(CampaignState state)
        {
            Built("countdowns");
            CommanderStaff staff = Commanders.StaffOf(state);
            foreach (VacancyBand band in Vacancies)
            {
                Replacement open = staff?.ReplacementFor(band.NodeId);
                band.Countdown = open == null ? "being appointed" : $"the first takes over in {TakeoverMinutes(state, open)} min";
            }
        }

        private Action<string> StaffNotice(string action) => error =>
        {
            if (error != null) _pictures?.Alert(action + " · " + error);
        };

        private void Appoint(int nodeId, int personId, string review)
        {
            string refused = Core.Multiplayer.DecisionGuard.Appoint(_sim, _sim.State.Command?.Node(nodeId), personId, review, StaffNotice("Appointment"));
            if (refused != null)
                _pictures?.Alert(refused);
            Refresh();
        }

        // The roster sorted and filtered (Core: CommanderView.Query), the person selected lit.
        private void BuildRoster(CampaignState state)
        {
            Built("roster");
            CommanderStaff staff = Commanders.StaffOf(state);
            List<CommanderView.RosterLine> all = CommanderView.Roster(state);
            RefreshNavies(all);
            List<CommanderView.RosterLine> roster = CommanderView.Query(all, _rosterFilter);
            if (_personId != 0 && PersonNow() == null)
                _personId = 0;
            RowSync.Sync(RosterRows, roster, r => r.PersonId, l => l.PersonId, l =>
            {
                var row = new RosterRow { PersonId = l.PersonId };
                row.SelectCommand = Command("Roster select", () => SelectPerson(row.PersonId));
                return row;
            }, null);
            for (int i = 0; i < RosterRows.Count; i++)
            {
                RosterRow row = RosterRows[i];
                CommanderView.RosterLine l = roster[i];
                CommanderPerson p = staff?.Person(l.PersonId);
                row.NodeId = l.NodeId;
                row.Title = l.Title;
                // (At a post: it; in the reserve or lost: the last he held. His status in its own column.)
                row.Post = l.Post;
                row.Traits = l.Traits;
                row.TraitsTip = l.TraitsTip;
                row.Record = $"{l.Grade} · {AdmiraltyList.ShortRecord(p)}";
                row.Selected = l.PersonId == _personId;
                row.Opacity = l.Kind == CommanderStatus.Lost ? 0.6 : 1;
                row.NavyName = l.NavyName;
                row.Flag = _pictures?.Flag(Commanders.Book(state).Navy(l.Navy)?.nations?.FirstOrDefault());
                row.Status = l.Kind == CommanderStatus.Active ? "at post" : l.Kind == CommanderStatus.Reserve ? "reserve" : "lost";
                row.Picture.Show(state, p, _pictures);
            }
            for (int i = 0; i < RosterFilters.Count; i++)
                RosterFilters[i].On = i == 0 ? _rosterFilter.Status == null : _rosterFilter.Status == (i == 1 ? CommanderStatus.Active : i == 2 ? CommanderStatus.Reserve : CommanderStatus.Lost);
            RosterEmptyVisibility = roster.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            // (None selected: the first.)
            if (_personId == 0 && RosterRows.Count > 0)
            {
                _personId = RosterRows[0].PersonId;
                RosterRows[0].Selected = true;
            }
        }

        private void SelectPerson(int personId)
        {
            _personId = personId;
            Person.Confirm.Disarm();
            Person.RelieveText = CommandDetail.RelieveLabel;
            Person.Message = "";
            foreach (RosterRow row in RosterRows)
                row.Selected = row.PersonId == personId;
            Refresh();
        }

        // The selected commander's record.
        private void BuildPerson(CampaignState state)
        {
            Built("person");
            CommanderPerson person = PersonNow();
            PersonPanel d = Person;
            d.Visibility = person == null ? Visibility.Collapsed : Visibility.Visible;
            if (person == null)
                return;
            CommanderBook book = Commanders.Book(state);
            CommandNode node = Commanders.NodeOf(state, person);
            CommanderView.Card card = CommanderView.CardOfPerson(state, person);
            NavyDefinition navy = Commanders.NavyOf(state, person);
            d.Picture.Show(state, person, _pictures);
            d.Name = Commanders.Title(state, person);
            d.RankLine = $"{Commanders.RankName(state, person)}, {navy.name}" + (node != null ? $" · {node.Commander}" : "");
            d.Grade = card?.XpText ?? Commanders.Grade(person.Xp);
            d.Status = card?.Since ?? "";
            var figures = new List<FigureBox>
            {
                new FigureBox { Key = "BATTLES", Value = $"{person.Battles}", Sub = person.Battles == 0 ? "none yet" : $"{person.Won} won · {person.Lost} lost" },
                new FigureBox { Key = "SUNK", Value = person.TonnageSunk >= 1 ? $"{person.TonnageSunk.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture)} t" : "0 t", Sub = person.ShipsLost > 0 ? $"{person.ShipsLost} of ours lost" : "none of ours lost" },
            };
            int days = AdmiraltyList.DaysInPost(person, state.Now);
            if (days >= 0)
                figures.Add(new FigureBox { Key = "DAYS IN POST", Value = $"{days}", Sub = $"since {TimeText.Day(person.Since)}" });
            Replace(d.Figures, figures);
            d.Traits.Clear();
            foreach (string t in person.Traits)
            {
                CommanderView.TraitLine line = CommanderView.Line(book, t);
                d.Traits.Add(new TraitTag { Key = t, Name = line.Name, Text = book.Trait(t)?.text ?? "", Tip = line.Tip, Brush = KindBrush(line.Kind) });
            }
            d.AssignVisibility = card?.AssignOpen == true ? Visibility.Visible : Visibility.Collapsed;
            d.AssignText = card?.AssignText ?? "";
            d.Assignable.Clear();
            int officerId = person.Id, postId = person.NodeId;
            string appointment = SharedControl ? Core.Multiplayer.DecisionGuard.Appointment(person) : null;
            if (d.Confirm.Show(appointment)) d.RelieveText = CommandDetail.RelieveLabel;
            if (card?.AssignOpen == true)
                foreach (CommanderView.TraitLine t in card.Assignable)
                {
                    string id = t.Id;
                    d.Assignable.Add(new TraitTag { Key = id, Name = t.Name, Tip = t.Tip, Brush = AssignedBrush, Command = Command("Assign trait", () => AssignTrait(id, officerId, postId, appointment)) });
                }
            List<CommanderView.CareerLine> career = CommanderView.Career(state, person);
            var keyed = career.Select((l, i) => (Key: $"{person.Id}:{career.Count - 1 - i}", Line: l)).ToList();
            RowSync.Sync(d.Career, keyed, r => r.Key, k => k.Key, k => new CareerRow { Key = k.Key }, null);
            for (int i = 0; i < d.Career.Count; i++)
            {
                CareerRow row = d.Career[i];
                CommanderView.CareerLine l = keyed[i].Line;
                row.Post = l.Post;
                row.Dates = l.Dates;
                row.Ended = l.Ended;
                row.Brush = l.Now ? Chosen : White;
            }
            d.ShowVisibility = node != null && node.Level != CommandLevel.Fleet ? Visibility.Visible : Visibility.Collapsed;
            d.RelieveVisibility = card?.CanRelieve == true ? Visibility.Visible : Visibility.Collapsed;
            d.RelieveTip = card?.RelieveTip;
        }

        private void AssignTrait(string traitId, int officerId, int postId, string appointment)
        {
            if (SharedControl && (PersonNow()?.Id != officerId || PersonNow()?.NodeId != postId))
            {
                Person.Message = Core.Multiplayer.DecisionGuard.Conflict;
                return;
            }
            string refused = Core.Multiplayer.DecisionGuard.Assign(_sim, PersonNow(), traitId, appointment, failure =>
            {
                if (failure == null) return;
                if (PersonNow()?.Id == officerId && PersonNow()?.NodeId == postId) Person.Message = "Trait · " + failure;
                else _pictures?.Alert("Trait · " + failure);
            });
            Person.Message = refused ?? "";
            Refresh();
        }

        private void RelievePerson()
        {
            PersonPanel d = Person;
            var person = PersonNow();
            var holder = Commanders.NodeOf(_sim.State, person);
            if (!Core.Multiplayer.DecisionGuard.SameAppointment(_sim.State, holder, d.Confirm))
            {
                d.Confirm.Disarm();
                d.RelieveText = CommandDetail.RelieveLabel;
                d.Message = Core.Multiplayer.DecisionGuard.Conflict;
                _personSignature.Reset();
                return;
            }
            if (!d.Confirm.Click(DateTime.UtcNow, holder?.Id ?? 0, person?.Id ?? 0))
            {
                d.RelieveText = CommandDetail.ConfirmText;
                return;
            }
            d.RelieveText = CommandDetail.RelieveLabel;
            string refused = _sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision { Kind = "relieve", Id = holder?.Id ?? 0, Target = person?.Id ?? 0, Expected = d.Confirm.Displayed },
                error => { if (PersonNow()?.Id == person?.Id) d.Message = error ?? "Commander relieved."; })
                : Commanders.Relieve(_sim.State, holder);
            d.Message = refused ?? (_sim.GuestView ? "Waiting for host." : "Relieved: to the reserve pool. Pick the new commander above.");
            if (refused != null)
                _pictures?.Alert(refused);
            Refresh();
        }
    }
}
