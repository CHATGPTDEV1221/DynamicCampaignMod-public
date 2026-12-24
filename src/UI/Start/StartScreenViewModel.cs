using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Saves;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using SeaPower;
using SeapowerUI;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework Q4.3) The small pictures the start screen shows beside the profiles and flags (StartPictures): a rank insignia, a commander's
    // portrait, a ribbon.)
    internal interface IStartPictures : IFleetPictures
    {
        ImageSource Insignia(string path);
        ImageSource Portrait(string file);
        ImageSource Ribbon(AwardBook book, AwardDefinition award);
    }

    // A flag of the start screen's sides.
    public sealed class SideFlag
    {
        public ImageSource Flag { get; internal set; }
        public string Tip { get; internal set; }
        public double FlagWidth { get; internal set; }
        public double FlagHeight { get; internal set; }
    }

    // ((Tutorial lessons) A row of THE LESSONS: "04", "Orders at sea".
    public sealed class StartLesson
    {
        public string Number { get; internal set; }
        public string Title { get; internal set; }
    }
    // A box of the campaign's figures: "FLEETS", "3", "62 ships".
    public sealed class StartFact
    {
        public string Key { get; internal set; }
        public string Value { get; internal set; }
        public string Sub { get; internal set; }
    }

    // The start screen, shown in the game's menu when a dynamic campaign is picked: the campaign's briefing, the side the player commands, how
    // he fights the war (Career or Theatre Commander, and Theatre Commander's delegation preset), then Back or NEXT (the setup screen, UI/Start/
    // CareerSetupViewModel); Continue (the newest save) and All saves (the save list on a menu page: UI/Saves/SavesPage). A menu page for the game
    // (IMenuSystemPage: Back returns to the page it came from). Bound by StartScreen.xaml.
    // ((Rework M1d) The side cards gone (each campaign keeps its one playable side, said in a line),
    // the difficulty gone (StartOptions.Difficulty stays Normal; back under the cards later), the two mode cards with Career chosen first, NEXT for
    // both: Career's whole setup, Theatre Commander's commander part only.)
    // ((Rework Q4.3) On the game's menu page: the
    // campaign large on the left with its sides' flags, stars, briefing, figures and Continue; the modes as big picture cards with what each means;
    // the rules in (i)s. The saves are read off the game's frame (ISaveStore.List, once on opening, again back from the save list) and the
    // theatre's chart too: Refresh, four times a second while the page shows, takes what is done and makes nothing otherwise.)
    public sealed class StartScreenViewModel : Observable, IMenuSystemPage
    {
        private readonly CampaignDefinition _campaign;
        private readonly Action<StartOptions> _next;
        private readonly Action _back;
        private readonly Action _openSaves;
        private readonly ISaveStore _store;
        private readonly ITheatreChart _chart;
        private readonly Func<DateTime> _wall;
        private readonly StartOptions _options = new StartOptions();
        private Task<List<SaveEntry>> _listing;
        private ImageSource _shownChart;

        internal StartScreenViewModel(CampaignDefinition campaign, Action<StartOptions> next, Action back, ISaveStore store, ITheatreChart chart, IStartPictures pictures,
                                      Func<DateTime> wall, Func<string> continueLatest, Action openSaves,
                                      Func<string> requirements = null, Action host = null, Action join = null, Action resume = null,
                                      Action<SaveEntry> recover = null)
        {
            _campaign = campaign;
            _next = next;
            _requirements = requirements;
            MultiplayerCommand = new DelegateCommand(_ => ShowMultiplayer(true));
            CancelMultiplayer = new DelegateCommand(_ => ShowMultiplayer(false));
            HostCommand = new DelegateCommand(_ =>
            {
                if (!CanConnect() || host == null) return;
                ShowMultiplayer(false);
                ChooseMode(CampaignMode.TheatreCommander);
                ChoosePreset(CommandPreset.AllDirect);
                host();
            });
            RecoverBattleCommand = new DelegateCommand(_ =>
            {
                var checkpoint = _checkpoint;
                if (!CanConnect() || checkpoint == null || recover == null || _resumeEarlier != null) return;
                ConfirmSharedResume(Core.Multiplayer.SharedCheckpoint.Warning(checkpoint), () => recover(checkpoint));
            });
            ResumeHostCommand = new DelegateCommand(_ =>
            {
                if (!CanConnect() || !_sharedSave || resume == null) return;
                var action = _resumeEarlier ?? resume;
                ShowMultiplayer(false);
                action();
            });
            JoinCommand = new DelegateCommand(_ =>
            {
                if (!CanConnect() || join == null) return;
                ShowMultiplayer(false);
                join();
            });
            _back = back;
            _store = store;
            _chart = chart;
            _wall = wall;
            _openSaves = openSaves;
            ContinueCommand = new DelegateCommand(_ => Run("Continuing the campaign", continueLatest));
            LoadCommand = new DelegateCommand(_ => _openSaves());
            // ((M1f) Without the "DCM " the game's Campaign menu shows before the name.)
            Title = CampaignDefinition.WithoutPrefix(campaign.name);
            Briefing = campaign.description;
            // (0.25: placeholder campaigns greyed "Coming soon", not startable) The campaign's own "comingSoon".
            ComingSoon = campaign.comingSoon;
            // ((Rework M1d: no difficulty setting here; each start gets a difficulty rating instead) The dates alone.)
            Dates = ComingSoon ? $"Starts {campaign.start:d MMMM yyyy} · Coming soon" : $"Starts {campaign.start:d MMMM yyyy}";
            // (0.25: difficulty stars, out of 5) The campaign's rating beside its title, filled stars then empty ones; drawn (a Path, the
            // game's own star) rather than "★", which the menu's font may not have.
            for (int i = 1; i <= CampaignDefinition.MaxStars; i++)
                Stars.Add(StartChoice.Star(i <= campaign.stars));
            StarsTip = campaign.StarsText;
            StarsVisibility = campaign.stars > 0 ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework M1d: each campaign keeps its one playable side) The side he commands and its nations, in a line.
            SideDefinition side = campaign.PlayerSide(null);
            _options.PlayerSideId = side.id;
            SideLine = $"You command {side.name}: {string.Join(", ", side.nations.Select(NationName))}";
            // ((Rework Q4.3) The flags of his side against the others'; smaller when there are many (NATO's thirteen).)
            List<string> theirs = campaign.sides.Where(s => s.id != side.id).SelectMany(s => s.nations).ToList();
            bool many = side.nations.Count + theirs.Count > 8;
            OurFlags = Flags(side.nations, pictures, many);
            TheirFlags = Flags(theirs, pictures, many);
            // ((Rework Q4.3) What the campaign holds, as it starts.)
            int bases = campaign.bases.Count(b => b.side == side.id), depots = campaign.bases.Count(b => b.side == side.id && b.depot), fronts = campaign.Regions.Count;
            // (None for a campaign coming soon that holds nothing yet.)
            if (campaign.bases.Count > 0)
            {
                Facts.Add(new StartFact { Key = "FLEETS", Value = campaign.FleetsOf(side.id).Count().ToString(), Sub = $"{SaveList.Ships(campaign, side.id):N0} ships" });
                Facts.Add(new StartFact { Key = "BASES", Value = bases.ToString(), Sub = depots == 1 ? "1 depot" : $"{depots} depots" });
                Facts.Add(new StartFact { Key = "FRONTS", Value = fronts.ToString(), Sub = fronts == 0 ? "at sea only" : SaveList.Fronts(campaign) });
            }
            // ((F8: new games use war will only) No rules choice: a new campaign is war will's. An older save on the classic
            // rules (conquest) keeps them: CampaignState.NewRules is saved.)
            _options.NewRules = true;
            // ((Tutorial lessons) A campaign with lessons (the tutorial) is played
            // as Theatre Commander alone: no Career card and no "At the start, commanders run" (a base handed to a commander would break the
            // lessons); where the Career card was, THE LESSONS, their titles from the data and a line from their real count.
            // (The words from the lesson data: the heading, THE LESSONS' line with the count.)
            int lessons = campaign.lessons?.steps?.Count ?? 0;
            LessonsOffered = lessons > 0 && !campaign.comingSoon;
            LessonStartDefinition start = campaign.lessons?.start ?? new LessonStartDefinition();
            if (LessonsOffered)
            {
                for (int i = 0; i < lessons; i++)
                    Lessons.Add(new StartLesson { Number = (i + 1).ToString("00"), Title = campaign.lessons.steps[i].title });
                // ((Lessons 11 to 14) Past eight, two columns side by side, the first half on the left: fourteen rows at the game's size.)
                int left = lessons > 8 ? (lessons + 1) / 2 : lessons;
                LessonsLeft.AddRange(Lessons.Take(left));
                LessonsRight.AddRange(Lessons.Skip(left));
                LessonsLine = (start.count ?? "").Replace("{n}", CountWord(lessons));
                ModesHeading = start.heading ?? ModesHeading;
            }
            // (Career is the start screen's default mode. The two cards; Career only where the campaign has starts for the side.)
            CareerOffered = CareerStarts.Nations(campaign).Count > 0 && !LessonsOffered;
            CommanderBook book = campaign.commanders ?? CommanderBook.Builtin;
            NavyDefinition navy = book.NavyOfNation(side.nations.FirstOrDefault());
            int year = campaign.start.Year;
            Career = new StartMode
            {
                Id = nameof(CampaignMode.Career), Name = "CAREER", Enabled = CareerOffered && !ComingSoon, Sub = "one officer, rising through the ranks",
                Text = CareerOffered ? "Start as a Captain: your own commander, nation, task force and start. Earn promotion up to the whole theatre."
                    : "Not in this campaign yet: it has no Career starts.",
                Lines = CareerOffered
                    ? new List<string> { "You command one ship or group; orders come from your superior", "Promotion widens your command, relief narrows it", "Medals, a service record, a name the navy remembers" }
                    : new List<string> { "Not in this campaign yet: it has no Career starts." },
                Command = new DelegateCommand(_ => ChooseMode(CampaignMode.Career)),
                // (The photograph: the navy's first portrait, a captain's age, the same for the campaign and side every time; none, no photo.)
                Photo = book.PortraitFile(book.Portrait(navy?.id, CommanderBook.Captain, year, 0)) is string photo ? pictures.Portrait(photo) : null,
                // ("Captain, US Navy", one line: nothing under it (a second line naming the kind of
                // command read like the captain's name).)
                PhotoRank = $"{PlayerCommander.RankName(campaign, navy, side.id, 0, year)}, {navy?.name ?? NationName(side.nations.FirstOrDefault())}",
            };
            if (CareerOffered)
                Career.Rungs.AddRange(Ladder(campaign, navy, side.id, year));
            Theatre = new StartMode
            {
                Id = nameof(CampaignMode.TheatreCommander), Name = "THEATRE COMMANDER", Enabled = !ComingSoon, Sub = "the whole theatre from day one",
                Text = "The sandbox: every fleet, base and purchase is yours from day one. Hand any part to a commander.",
                Lines = new List<string> { "Every fleet, base and squadron is yours", "Hand out command to admirals as you choose", "Win the war at sea and break the enemy's will" },
                Command = new DelegateCommand(_ => ChooseMode(CampaignMode.TheatreCommander)),
            };
            // (A campaign with lessons: the card's sub line and its three lines the tutorial's, from the lesson data.)
            // ((Audit) Its tooltip too, those lines: handing command to commanders is shut in the lessons.)
            if (LessonsOffered)
            {
                Theatre.Sub = start.sub ?? Theatre.Sub;
                Theatre.Lines = start.Lines.ToList();
                Theatre.Text = string.Join(" ", Theatre.Lines);
            }
            // (His rank as Theatre Commander under its four-star flag, with the figures of the boxes on the left; the commanders who
            // report to him, five at most, drawn for the card alone (CardCommanders: not the started game's men).)
            if (campaign.bases.Count > 0)
            {
                int fleets = campaign.FleetsOf(side.id).Count();
                Theatre.TopFlag = Rung(CommandFlags.OfRankIndex(PlayerCommander.AdmiralRank), null, null, false);
                Theatre.TheatreLine = $"{PlayerCommander.RankName(campaign, navy, side.id, PlayerCommander.AdmiralRank, year)} · {Count(fleets, "fleet")} · {Count(bases, "base")} · {Count(fronts, "front")}";
                foreach (var (fleet, title, portrait) in CardCommanders(campaign, side.id))
                    Theatre.Admirals.Add(new StartAdmiral { Title = title, Post = fleet.name, Portrait = portrait == null ? null : pictures.Portrait(portrait) });
            }
            // (A campaign coming soon may have no theatre yet: no chart, no marks.)
            if (campaign.bounds != null)
            {
                SaveMarks marks = SaveChart.Marks(campaign, side.id);
                StartMap.Frame frame = SaveChart.FrameOf(campaign.bounds);
                Theatre.OursMarks = SaveRow.Parsed(SaveChart.BaseData(frame, marks.Ours));
                Theatre.TheirsMarks = SaveRow.Parsed(SaveChart.BaseData(frame, marks.Theirs));
            }
            // ((Rework M1d) Theatre Commander's delegation preset, F5's four, applied at the start; All direct control as a new game has it. (Rework
            // Q4.3, d3) "At the start, commanders run": the four by what they run.)
            foreach (CommandPreset preset in CommandPresets.All)
            {
                CommandPreset p = preset;
                Presets.Add(new StartChoice { Id = p.ToString(), Name = PresetName(p), Tip = CommandPresets.Tip(p), Command = new DelegateCommand(_ => ChoosePreset(p)) });
            }
            ChoosePreset(CommandPreset.AllDirect);
            // ((The difficulty underneath, without telling exactly what it does) The difficulty, Normal
            // first, for the whole campaign; not offered where the campaign sets its own (the Black Sea tutorial's held enemy: its game master runs
            // on Easy once the hold is lifted, AI/Hold), nor for a campaign coming soon.
            // ((The difficulty buttons showed an empty tooltip) Each button now has
            // a tip, in general terms (DifficultyTip): the shared segment template gives every segment a tooltip, and these had no text.)
            DifficultyOffered = !ComingSoon && Core.AI.Hold.AtStart(campaign) == EnemyHold.None;
            foreach (Difficulty difficulty in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
            {
                Difficulty d = difficulty;
                Difficulties.Add(new StartChoice { Id = d.ToString(), Name = d.ToString(), Tip = DifficultyTip(d), Command = new DelegateCommand(_ => ChooseDifficulty(d)) });
            }
            ChooseDifficulty(Difficulty.Normal);
            // (A campaign coming soon: neither card shown as chosen.)
            if (!ComingSoon)
                ChooseMode(CareerOffered ? CampaignMode.Career : CampaignMode.TheatreCommander);
            StartCommand = new DelegateCommand(_ => Next());
            BackCommand = new DelegateCommand(_ => _back());
            ReloadSaves();
            Refresh();
            Sized(1920, 1080);
        }

        // ((Rework Q4.3) The page's width in its own units (the view's size at the mod's scale: Start/StartScreen): the full margins and 520 column
        // where there is room; narrower, the left column stays at 380 down to CompactWidth; under it the margins and the column give way to the cards.)
        internal const double CompactWidth = 1100;
        private const double LeftNarrow = 270, LeftLeast = 380, LeftMost = 520;
        private double _leftWidth;
        private Thickness _bodyMargin, _rightMargin;
        public double LeftWidth { get => _leftWidth; private set => Set(ref _leftWidth, value); }
        public Thickness BodyMargin { get => _bodyMargin; private set => Set(ref _bodyMargin, value); }
        public Thickness RightMargin { get => _rightMargin; private set => Set(ref _rightMargin, value); }

        // ((Difficulty joins the row below) And its height: under DifficultyJoinsBelow the Difficulty choice sits in the strip of
        // "At the start, commanders run" (DifficultyInStrip), so the cards keep their height; at every larger size its own row between the cards
        // and that strip, as built. Decided here, when the page is laid out at a new size (StartScreen's SizeChanged), never per frame.
        internal void Sized(double width, double height)
        {
            bool compact = width < CompactWidth;
            LeftWidth = compact ? LeftNarrow : Math.Min(LeftMost, Math.Max(LeftLeast, 0.3 * (width - 160)));
            BodyMargin = compact ? new Thickness(20, 12, 20, 12) : new Thickness(60, 30, 60, 24);
            RightMargin = new Thickness(compact ? 20 : 40, 0, 0, 0);
            Career.Compact = Theatre.Compact = compact;
            DifficultyInStrip = height < DifficultyJoinsBelow;
        }

        // The page's height (in its own units) under which the Difficulty row on its own would leave the cards less than the 199 px
        // TheStartScreenFitsItsSizes asks: measured at 853 x 480 (1280 x 720 at 150 %), the row on its own leaves them 144, so a page 55 px
        // taller would give 199: 480 + 55 = 535. Under it the choice moves into the strip, and the strip and the gaps around it are tighter
        // (StartScreen.xaml's TitleGap, CommandersStrip, StripHead, StripGroup, StripLast, triggered by this flag), which brings the cards to
        // 199 with every word kept. Every other size the tests lay out (720 high and more) keeps the row on its own and the
        // usual spacing. (Public for the XAML's triggers.)
        internal const double DifficultyJoinsBelow = 535;
        private bool _difficultyInStrip;
        public bool DifficultyInStrip
        {
            get => _difficultyInStrip;
            private set
            {
                if (Set(ref _difficultyInStrip, value))
                {
                    OnChanged(nameof(DifficultyRowVisibility));
                    OnChanged(nameof(DifficultyInStripVisibility));
                }
            }
        }

        private static List<SideFlag> Flags(IEnumerable<string> nations, IFleetPictures pictures, bool many)
        {
            var flags = new List<SideFlag>();
            foreach (string nation in nations)
                if (pictures.Flag(nation) is ImageSource flag)
                    flags.Add(new SideFlag { Flag = flag, Tip = NationName(nation), FlagWidth = many ? 26 : 34, FlagHeight = many ? 17 : 22 });
            return flags;
        }

        // "South_Korea" as "South Korea".
        internal static string NationName(string nation) => (nation ?? "").Replace('_', ' ');

        private static string PresetName(CommandPreset preset) => preset switch
        {
            CommandPreset.ReleaseBases => "Bases",
            CommandPreset.ReleaseSectors => "Sectors",
            CommandPreset.ReleaseEverything => "Everything",
            _ => "Nothing",
        };

        public string Title { get; }
        public string Briefing { get; }
        public string Dates { get; }
        public string SideLine { get; }
        public List<SideFlag> OurFlags { get; }
        public List<SideFlag> TheirFlags { get; }
        public Visibility TheirFlagsVisibility => TheirFlags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<StartFact> Facts { get; } = new List<StartFact>();

        // (0.25) The campaign's difficulty stars (out of CampaignDefinition.MaxStars, each a fill), "Difficulty 2 of 5"; hidden when unrated.
        public List<Brush> Stars { get; } = new List<Brush>();
        public string StarsTip { get; }
        public Visibility StarsVisibility { get; }

        // (0.25) A campaign coming soon: listed and shown, greyed, never started (NEXT disabled, "Coming soon"; no CONTINUE or LOAD).
        public bool ComingSoon { get; }
        private readonly Func<string> _requirements;
        private bool _multiplayer;
        public ICommand MultiplayerCommand { get; }
        public ICommand CancelMultiplayer { get; }
        public ICommand HostCommand { get; }
        private SaveEntry _checkpoint;
        public ICommand RecoverBattleCommand { get; }
        public Visibility RecoverBattleVisibility => _checkpoint != null && _resumeEarlier == null ? Visibility.Visible : Visibility.Collapsed;
        public ICommand ResumeHostCommand { get; }
        public ICommand JoinCommand { get; }
        public Visibility MultiplayerVisibility => !ComingSoon && !LessonsOffered ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LobbyVisibility => _multiplayer ? Visibility.Visible : Visibility.Collapsed;
        private Action _resumeEarlier;
        private string _resumeWarning;
        public string ResumeLabel => _resumeEarlier == null ? "Resume latest" : "Confirm restore";
        public string LobbyStatus => _requirements?.Invoke() ?? _resumeWarning ?? "Both players need matching versions of DCM, Keel and Seapower Multiplayer.";
        internal void ConfirmSharedResume(string warning, Action confirm)
        {
            _resumeEarlier = confirm;
            _resumeWarning = warning;
            ShowMultiplayer(true);
        }
        public bool MultiplayerReady => _multiplayer && _requirements != null && _requirements() == null;
        private void ShowMultiplayer(bool show)
        {
            if (!show) { _resumeEarlier = null; _resumeWarning = null; }
            OnChanged(nameof(ResumeLabel));
            OnChanged(nameof(RecoverBattleVisibility));
            _multiplayer = show && !ComingSoon && !LessonsOffered;
            OnChanged(nameof(LobbyVisibility));
            OnChanged(nameof(LobbyStatus));
            OnChanged(nameof(MultiplayerReady));
        }

        private bool CanConnect()
        {
            if (MultiplayerReady) return true;
            OnChanged(nameof(LobbyStatus));
            OnChanged(nameof(MultiplayerReady));
            return false;
        }

        internal StartOptions SharedOptions() => new StartOptions
        {
            PlayerSideId = _options.PlayerSideId, Difficulty = _options.Difficulty, NewRules = true,
            Mode = CampaignMode.TheatreCommander, Preset = CommandPreset.AllDirect
        };

        public bool CanStart => !ComingSoon;
        public string StartText => ComingSoon ? "COMING SOON" : "NEXT: YOUR COMMANDER";
        public string StartTip => ComingSoon ? "Coming soon"
            : Mode == CampaignMode.Career ? "Your commander, nation, start and task force" : "Your commander: name, portrait, background and nation";
        // (The arrow drawn after NEXT's words: "→" may not be in the menu's font.)
        public Visibility ArrowVisibility => ComingSoon ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ComingSoonVisibility => ComingSoon ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PlayableVisibility => ComingSoon ? Visibility.Collapsed : Visibility.Visible;
        public float BriefingOpacity => ComingSoon ? 0.6f : 1f;
        public string ModVersion => "Dynamic Campaign Mod v" + Plugin.Label;
        public ICommand StartCommand { get; }
        public ICommand BackCommand { get; }

        // --- How he fights the war (Rework M1d) ---

        public bool CareerOffered { get; }
        public StartMode Career { get; }
        public StartMode Theatre { get; }
        public List<StartChoice> Presets { get; } = new List<StartChoice>();
        internal CampaignMode Mode => _options.Mode;
        public Visibility PresetVisibility => Mode == CampaignMode.TheatreCommander && !ComingSoon && !LessonsOffered ? Visibility.Visible : Visibility.Collapsed;

        // --- The lessons (the tutorial) ---

        public bool LessonsOffered { get; }
        public List<StartLesson> Lessons { get; } = new List<StartLesson>();
        // ((Lessons 11 to 14) The titles as the panel lays them out: one column, or past eight two side by side (the first half on the left).
        public List<StartLesson> LessonsLeft { get; } = new List<StartLesson>();
        public List<StartLesson> LessonsRight { get; } = new List<StartLesson>();
        public Visibility LessonsRightVisibility => LessonsRight.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string LessonsLine { get; } = "";
        public Visibility LessonsVisibility => LessonsOffered ? Visibility.Visible : Visibility.Collapsed;
        public Visibility CareerCardVisibility => LessonsOffered ? Visibility.Collapsed : Visibility.Visible;
        // With lessons the Theatre Commander card stands on the left of the two places, THE LESSONS on the right;
        // else on the right as ever, Career on the left.
        public int TheatreColumn => LessonsOffered ? 0 : 2;
        // Over the cards: "How do you want to fight this war?", or the lesson data's heading ("Your first command").
        public string ModesHeading { get; } = "How do you want to fight this war?";

        // "Six", "Twelve": the count in words at the head of a line, as in "Twelve short tasks"; in figures past twenty. ((Lessons 11 to
        // 14) To twenty, so the tutorial's line reads "Fourteen short tasks", no figure opening the sentence.)
        internal static string CountWord(int n)
        {
            string[] words = { "No", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen",
                "Sixteen", "Seventeen", "Eighteen", "Nineteen", "Twenty" };
            return n >= 0 && n < words.Length ? words[n] : n.ToString();
        }
        private CommandPreset _preset;
        public string PresetTip => CommandPresets.Tip(_preset);

        private void ChooseMode(CampaignMode mode)
        {
            if (mode == CampaignMode.Career && !CareerOffered)
                return;
            _options.Mode = mode;
            Career.Selected = mode == CampaignMode.Career;
            Theatre.Selected = mode == CampaignMode.TheatreCommander;
            OnChanged(nameof(PresetVisibility));
            OnChanged(nameof(StartTip));
        }

        private void ChoosePreset(CommandPreset preset)
        {
            _preset = preset;
            StartChoice.Pick(Presets, preset.ToString());
            OnChanged(nameof(PresetTip));
        }

        // --- The difficulty ---

        // Easy, Normal, Hard: StartOptions.Difficulty (the player's starting points, the game master's rhythm), said in a line and no more.
        public List<StartChoice> Difficulties { get; } = new List<StartChoice>();
        public bool DifficultyOffered { get; }
        public Visibility DifficultyVisibility => DifficultyOffered ? Visibility.Visible : Visibility.Collapsed;
        // (Where it sits: its own row under the cards, or at the smallest size in the commanders' strip: Sized.)
        public Visibility DifficultyRowVisibility => DifficultyOffered && !DifficultyInStrip ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DifficultyInStripVisibility => DifficultyOffered && DifficultyInStrip ? Visibility.Visible : Visibility.Collapsed;
        // (True for Career too: there the points are what the setup's budget left (Sim/GameStart), whatever the
        // difficulty; only Theatre Commander's starting points follow it (StartOptions.StartingPoints).
        public string DifficultyLine => "Sets how hard the enemy pushes, and as Theatre Commander your starting points. For the whole campaign.";
        internal Difficulty Difficulty => _options.Difficulty;

        // ((General terms, no figures) What a difficulty changes, on its button's
        // tip: the starting points (Theatre Commander only) and the enemy's pace (AI/Rhythm: how much it sends, its peaks, its warnings, the
        // quiet after a defeat, its counter-moves); never its ships nor a battle's odds. The figures are in the Encyclopedia's Difficulty
        // entry once a campaign runs (GuideEntries).
        internal const string DifficultySame = "Its ships and their chances in a battle are the same on every difficulty.";
        internal static string DifficultyTip(Difficulty difficulty) => difficulty switch
        {
            Difficulty.Easy => "More starting points as Theatre Commander. The enemy sends less against you, peaks less hard and less often, warns you of most of its landings and attacks, "
                               + "and leaves a region alone longer after a defeat there. Your losses cost you less war will, the enemy's cost it more. " + DifficultySame,
            Difficulty.Hard => "Fewer starting points as Theatre Commander. The enemy sends more against you, peaks harder and more often, warns you of only some of its landings and attacks, "
                               + "comes back sooner after a defeat and answers your moves more often. Your losses cost you more war will, the enemy's cost it less. " + DifficultySame,
            _ => "The campaign's own starting points and the enemy's usual pressure. " + DifficultySame,
        };

        private void ChooseDifficulty(Difficulty difficulty)
        {
            if (!DifficultyOffered && difficulty != Difficulty.Normal)
                return;
            _options.Difficulty = difficulty;
            StartChoice.Pick(Difficulties, difficulty.ToString());
        }

        // --- The cards' insides ---

        // (The card's panel: five commanders at most.)
        internal const int MostAdmirals = 5;

        // "3 fleets", "1 base".
        private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

        // THEY REPORT TO YOU: up to five of the side's fleet commanders, drawn for the card
        // alone and in the simplest way that leaves the game's own draw untouched: the side's fleets in campaign.json's order, the first five, each
        // given a vice admiral of the fleet's navy by the game's own drawing of a commander (Commanders.Draw: name, rank, portrait from the same
        // lists) into a staff of the card's own, from the card's own seed ("startscreen/" and the campaign's id: the same men every time the
        // screen opens). They need not be, and mostly are not, the men the started game puts on those fleets (it draws from its own seed, every
        // post in the tree's order, Commanders.Sync). None where the side has no fleets in campaign.json.
        internal static List<(FleetDefinition Fleet, string Title, string Portrait)> CardCommanders(CampaignDefinition campaign, string sideId)
        {
            var list = new List<(FleetDefinition, string, string)>();
            var state = new CampaignState { Definition = campaign, PlayerSideId = sideId };
            var staff = new CommanderStaff();
            CommanderBook book = Commanders.Book(state);
            foreach (FleetDefinition fleet in campaign.FleetsOf(sideId).Take(MostAdmirals))
            {
                NavyDefinition navy = Commanders.NavyFor(state, new CommandNode { Level = CommandLevel.Fleet, FleetId = fleet.id });
                CommanderPerson person = Commanders.Draw(state, staff, CardSeed + campaign.Id, navy, CommanderBook.ViceAdmiral, false, CommanderStatus.Active);
                list.Add((fleet, Commanders.Title(state, person), book.PortraitFile(book.Portrait(navy.id, person.RankKey, Commanders.Year(state), person.Id))));
            }
            return list;
        }

        internal const string CardSeed = "startscreen/";

        // ((Rank is command) Career's ladder for the side, top first: each rank in the navy's words for the campaign's year
        // (PlayerCommander.RankName), what its post commands (Career.LevelOf) and its command flag (CommandFlags); the Captain's at the foot, where
        // he starts. Five rungs at most, the four-star rank on top (PlayerCommander.
        // AdmiralRank, "the theatre: every fleet and base"): the Career's highest rank above it (the US Fleet Admiral) is left off the card, the
        // Career keeps it (CareerTopRank). A side with fewer ranks shows fewer. Each rung 58, the ladder 290.
        internal static List<StartRung> Ladder(CampaignDefinition campaign, NavyDefinition navy, string sideId, int year)
        {
            var rungs = new List<StartRung>();
            int last = Math.Min(CareerTopRank(campaign, sideId), PlayerCommander.AdmiralRank);
            for (int rank = last; rank >= 0; rank--)
                rungs.Add(Rung(CommandFlags.OfRankIndex(rank), PlayerCommander.RankName(campaign, navy, sideId, rank, year), Post(rank), rank == 0));
            // (The line's pieces: StartMode's comment.)
            if (rungs.Count > 0)
                rungs[0].Top = true;
            if (rungs.Count > 1)
                rungs[rungs.Count - 2].AboveStart = true;
            return rungs;
        }

        // The top of Career's ladder for a side, worked out as Awards.Next does (its last rank that has a promotion step); kept here so the
        // start screen adds nothing to Core (A4: Core as at c3933555).
        internal static int CareerTopRank(CampaignDefinition campaign, string sideId) =>
            Math.Min(Awards.PromotionPoints.Length, Shipyards.RanksOf(campaign, sideId).Count) - 1;

        // What a rank's post commands, in a few words.
        internal static string Post(int rank) => Core.Sim.Career.LevelOf(rank) switch
        {
            CommandLevel.TaskForce => "a few ships of your own navy · you start here",
            CommandLevel.TaskGroup => "a carrier or task group",
            CommandLevel.Sector => "a sea sector and its bases",
            CommandLevel.Fleet => "a fleet",
            _ => "the theatre: every fleet and base",
        };

        private static StartRung Rung((CommandFlags.Kind Kind, int Stars) flag, string rank, string what, bool start) => new StartRung
        {
            Rank = rank, What = what, Start = start, FlagTip = CommandFlags.Name(flag.Kind, flag.Stars),
            Outline = SaveRow.Parsed(CommandFlags.Outline(flag.Kind)),
            Stars = SaveRow.Parsed(flag.Kind == CommandFlags.Kind.Pennant ? "" : CommandFlags.Stars(flag.Kind, Math.Max(1, flag.Stars))),
        };

        // (Rework D1; F8) How the war is won, in a line: by war will, the only rules for a new campaign. ((Rework M1d)
        // And where the other settings are.) ((Rework Q4.3, d3) In its (i).)
        public string RulesNote => "War will decides the war: each side's falls with bases lost, ships sunk, operations failed and war weariness, and rises "
                                   + "with operations accomplished and bases retaken. The war ends when one collapses, or on terms once talks open. "
                                   + "Speed, pauses and the other settings: Options, in the campaign.";

        // --- The saves ---

        // Continue: the newest save of this campaign (autosave or not), said in the box.
        public ICommand ContinueCommand { get; }
        private string _latest = "", _latestSaved = "", _latestTip;
        public string Latest { get => _latest; private set => Set(ref _latest, value); }
        public string LatestSaved { get => _latestSaved; private set => Set(ref _latestSaved, value); }
        public string LatestTip { get => _latestTip; private set => Set(ref _latestTip, value); }
        private bool _hasLatest, _noSaves, _sharedSave;
        public Visibility SharedSaveVisibility => _sharedSave ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ContinueVisibility => _hasLatest ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoSavesVisibility => _noSaves ? Visibility.Visible : Visibility.Collapsed;
        // ((1.0.1 oldSavesGrey) With none newer than 0.25: how many of those can't be loaded.)
        private string _noSavesText = SaveList.NoSave(0);
        public string NoSavesText { get => _noSavesText; private set => Set(ref _noSavesText, value); }

        // All saves: the list, on its own menu page.
        public ICommand LoadCommand { get; }

        private string _problem = "";
        public string Problem { get => _problem; private set { if (Set(ref _problem, value)) OnChanged(nameof(ProblemVisibility)); } }
        public Visibility ProblemVisibility => string.IsNullOrEmpty(_problem) ? Visibility.Collapsed : Visibility.Visible;

        // IMenuSystemPage
        public object PreviousWindow { get; set; }
        public LanguageResourceHandler LanguageResourceHandler => Singleton<LanguageResourceHandler>.Instance;

        // Read again: the page opening, or back from the save list. (0.25: a campaign coming soon has no saves to continue or load: none looked for.)
        internal void ReloadSaves()
        {
            if (!ComingSoon)
                _listing = _store.List();
        }

        // What is done taken, the list and the chart; nothing made when neither is (four times a second while the page shows: Start/StartScreen).
        internal void Refresh()
        {
            if (_listing != null && _listing.IsCompleted)
                Take();
            ImageSource chart = _chart?.Picture;
            if (!ReferenceEquals(chart, _shownChart))
            {
                _shownChart = chart;
                Theatre.Chart = chart;
            }
        }

        private void Take()
        {
            Task<List<SaveEntry>> done = _listing;
            _listing = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                Exception e = done.Exception?.GetBaseException();
                Plugin.Log.LogError($"Listing the saves: {e}");
                Problem = $"The saves could not be listed: {e?.Message}";
                return;
            }
            // ((1.0.1 oldSavesGrey) CONTINUE passes over 0.25 saves (Game/Session/Saves.LoadLatest the same).)
            SaveEntry newest = done.Result.FirstOrDefault(e => !CampaignSave.Old(e.Header));
            _sharedSave = done.Result.Any(e => !CampaignSave.Old(e.Header) && !e.Header.Career);
            _checkpoint = done.Result.FirstOrDefault(e => e.RecoveryDigest != null && !CampaignSave.Old(e.Header) && !e.Header.Career);
            OnChanged(nameof(RecoverBattleVisibility));
            OnChanged(nameof(SharedSaveVisibility));
            _hasLatest = newest != null;
            _noSaves = newest == null;
            NoSavesText = SaveList.NoSave(newest == null ? done.Result.Count(e => CampaignSave.Old(e.Header)) : 0);
            if (newest != null)
            {
                Latest = SaveList.Continue(newest.Header, _campaign);
                LatestSaved = $"saved {SaveList.When(newest.Header.SavedAt, _wall())}";
                LatestTip = SaveList.ContinueTip(newest.Header);
            }
            OnChanged(nameof(ContinueVisibility));
            OnChanged(nameof(NoSavesVisibility));
        }

        // Continue: null once it is loading, else why not (shown).
        private void Run(string what, Func<string> load)
        {
            try
            {
                Problem = load() ?? "";
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{what}: {e}");
                Problem = $"The save could not be loaded: {e.Message}";
            }
        }

        // ((Audit L22) Continue refused under the game's load screen (Game/Session/CampaignSession.Continue): why, on this page as it comes back.)
        internal void Refused(string why) => Problem = why ?? "";

        // ((Rework M1d) NEXT: the setup screen with the choices so far (a copy: this screen keeps its own).)
        private void Next()
        {
            // (0.25: the button is disabled; nor does its command go on for a campaign coming soon.)
            if (ComingSoon)
                return;
            if (_multiplayer)
                return;
            try
            {
                Problem = "";
                _next(new StartOptions
                {
                    PlayerSideId = _options.PlayerSideId, NewRules = _options.NewRules, Mode = _options.Mode,
                    Preset = _options.Mode == CampaignMode.TheatreCommander ? _preset : (CommandPreset?)null,
                    Difficulty = _options.Difficulty,
                });
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Opening the setup screen: {e}");
                Problem = $"The setup screen can't open: {e.Message} (more in BepInEx/LogOutput.log)";
            }
        }
    }
}
