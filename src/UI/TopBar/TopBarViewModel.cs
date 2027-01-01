using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.TopBar
{
    // The strip across the top of the campaign map. (Rework D3) Under the new rules both war wills, and Offer terms while our terms can be
    // offered (the permanent button; WarEnding.AskTerms puts their paper up to confirm).
    // (Rework M1f-3) The commander plate, the war will as a tug-of-war, the status cards, the bell, FAST-FORWARD beside the game's
    // own time controls, the FLASH line under it; its figures from Core/Sim/TopBarView.
    // (Rework M1g-3) In the game's own design language: a flat strip in its window
    // colours as high as its time block (TopBarView.BarHeight), and
    // - one clock, the game's: our day-of-war clock gone, the war's day kept in the war will's title ("WAR WILL · DAY 28");
    // - the plate: the game's flag and rank insignia (the drawn shoulder board where the game has none) before the name with its rank, the post
    //   line, then the climb labelled as the NEXT rank ("next: Commodore 41 / 60", "+12 today"); the hover card says "Current rank" and "Next
    //   rank" apart (before, the plate's next-rank label read as the current rank), with his ribbons in the game's art;
    // - the war will's names chosen to fit, never cut (before: "VAR WIL", "WARSA..."): TopBarView.Fit folds the bar's parts as it narrows and
    //   TopBarView.Header / Footer pick each label's longest form that fits;
    // - the status cards (label, figure, a line under it; an alert tinted red), the bell, FAST-FORWARD with the game's own
    //   fast-forward triangles.
    // Each part rebuilt only when what it shows moved (signatures): the bar ticks a few times a second, never per frame.
    public sealed class TopBarViewModel : ViewModel
    {
        // (The game's time controls over the bar's right end, host units: about 222 wide at a 1080-high screen, room kept for them.)
        public const double TimeControlsWidth = 222;
        public const double RibbonWidth = 40, RibbonHeight = 10;
        // (The status cards' widths, full and narrow, the bell's; FAST-FORWARD's, with its word and without.)
        public const double CardWidth = 112, CardCompactWidth = 88, BellWidth = 44, FastForwardWidth = 160, FastForwardIconWidth = 64, FastForwardMargin = 16;
        public const double ProgressBarWidth = TopBarView.ProgressBlockWidth, ThinBarWidth = 120;
        // (The plate's text column: the name, the post line or the folded climb; every line chosen to fit it.)
        public const double TextColumnWidth = 230;

        private static double TodayRoom(int points) => points > 0 ? TopBarView.TextWidth($"+{points} today", 11) + TopBarView.NameGap : 0;

        private static readonly Brush Green = new SolidColorBrush(GameTheme.Green), RedText = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xB0, 0xA6)),
            Muted = new SolidColorBrush(GameTheme.IconGrey), White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            Clear = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)), AlertBack = new SolidColorBrush(Color.FromArgb(0x38, 0xC0, 0x4A, 0x3C)),
            AlertEdge = new SolidColorBrush(GameTheme.SeaPowerRed), Falling = new SolidColorBrush(GameTheme.SeaPowerRed);
        private static readonly Geometry Up = Geometry.Parse("M 0,7 L 4.5,0 L 9,7 Z"), Down = Geometry.Parse("M 0,0 L 9,0 L 4.5,7 Z");

        private readonly CampaignSim _sim;
        private int _shownOffers;
        private readonly string _sideId;
        private readonly StrategyViewModel _strategy;
        private readonly List<string> _ourNames, _theirNames;

        internal TopBarViewModel(CampaignSim sim, StrategyViewModel strategy = null)
        {
            _sim = sim;
            _strategy = strategy;
            _sideId = sim.State.PlayerSideId;
            SideName = sim.State.Definition.Side(_sideId).name;
            WarWillVisibility = WarWillView.Shown(sim.State) ? Visibility.Visible : Visibility.Collapsed;
            string enemy = WarEnding.EnemyOf(sim.State, _sideId);
            _ourNames = TopBarView.SideNames(SideName);
            _theirNames = TopBarView.SideNames(enemy == null ? "" : sim.State.Definition.Side(enemy)?.name);
            OfferTermsCommand = Command("Offer terms (top bar)", () =>
            {
                // ((Tutorial fixes: locked by default) Offering terms ends the war: an order no lesson opens ("war.terms"),
                // refused with the lessons' line (on the LESSON strip) until they end. It had no gate.
                if (Lessons.Refused(_sim.State, Tutorial.LessonGates.Terms) is string locked)
                {
                    DynamicCampaignMod.Game.Session.GameAlerts.Raise(locked);
                    return;
                }
                if ((WarWillPanel.SharedTerms(_sim) ? WarWillPanel.RequestTerms(_sim, _shownOffers) : WarEnding.AskTerms(_sim.State)) is string refused)
                    Plugin.Log.LogInfo($"Offer terms: {refused}");
            });
            FastForwardCommand = SoloCommand(_sim, "Fast-forward menu (top bar)", () => FastForwardRequested?.Invoke());
            CareerCommand = Command("Career panel (top bar)", () => CareerRequested?.Invoke());
            WarWillCommand = Command("War will (top bar)", () => Open(s => s.VictoryOpen = !s.VictoryOpen));
            AtSeaCommand = Command("Fleet (top bar)", () => Open(s => s.FleetOpen = !s.FleetOpen));
            SupplyCommand = Command("Logistics (top bar)", () => Open(s => s.ConvoysOpen = !s.ConvoysOpen));
            FrontsCommand = Command("Fronts (top bar)", () => Open(s => s.FrontsOpen = !s.FrontsOpen));
            SectorCommand = Command("Sector alerts (top bar)", () =>
            {
                if (_flash != null)
                    FlashRequested?.Invoke(_flash.Message, _flash.Where);
                else
                    Open(s => s.MessagesOpen = !s.MessagesOpen);
            });
            YardCommand = Command("Shipyard (top bar)", () => Open(s => s.ShipyardOpen = !s.ShipyardOpen));
            BellCommand = Command("Messages (top bar)", () => Open(s => s.MessagesOpen = !s.MessagesOpen));
            FlashCommand = Command("FLASH line (top bar)", () =>
            {
                if (_flash != null)
                    FlashRequested?.Invoke(_flash.Message, _flash.Where);
            });
            // (The PAUSED line's click: its message or place shown, as the FLASH line's.)
            PausedCommand = Command("PAUSED line (top bar)", () =>
            {
                if (_sharedReason == CampaignPause.Outcome)
                {
                    OpenResult?.Invoke();
                    return;
                }
                if (_paused != null && (_paused.Message != null || _paused.Where != null))
                    FlashRequested?.Invoke(_paused.Message, _paused.Where);
            });
            Scaled();
        }

        private void Open(Action<StrategyViewModel> open)
        {
            // ((Audit L48) Not over a contact's screen: said why, nothing opened.)
            if (Refused?.Invoke() is string why)
            {
                DynamicCampaignMod.Game.Session.GameAlerts.Raise(why);
                return;
            }
            if (_strategy != null)
                open(_strategy);
        }

        // ((Audit L48) Why the cards' windows can't open now (CampaignUI: a contact's screen is up), else null.)
        internal Func<string> Refused;

        public string SideName { get; }

        // ---- What the campaign screen does on a click ----

        // ((Rework M1e) The Career panel (CampaignUI.ToggleCareer); (Rework E2) the fast-forward's menu
        // (CampaignUI.ToggleFastForwardMenu); ((Rework M1f-3) the FLASH line's alert shown: its message's place, or a raid's.)
        internal Action CareerRequested;
        internal Action FastForwardRequested;
        internal Action<SideMessage, GeoPoint?> FlashRequested;
        public ICommand CareerCommand { get; }
        public ICommand FastForwardCommand { get; }
        public ICommand WarWillCommand { get; }
        public ICommand AtSeaCommand { get; }
        public ICommand SupplyCommand { get; }
        public ICommand FrontsCommand { get; }
        public ICommand SectorCommand { get; }
        public ICommand YardCommand { get; }
        public ICommand BellCommand { get; }
        public ICommand FlashCommand { get; }

        // ((Rework M1f-3) The Messages bell: the strategy bar's Messages panel's own count and colour.)
        public MessagesViewModel Messages => _strategy?.Messages;

        // ---- The size: the interface scale and the bar's width ----

        private double _timeRoom = TimeControlsWidth, _tugWidth = TopBarView.TugFull, _cardWidth = CardWidth, _fastForwardWidth = FastForwardWidth;
        private string _sizedKey;
        private Visibility _progressBlock = Visibility.Visible, _progressThin = Visibility.Hidden, _fastForwardWord = Visibility.Visible;
        // The room kept on the right for the game's time controls, in the bar's own units (it is drawn at the mod's interface scale).
        public double TimeRoom { get => _timeRoom; private set => Set(ref _timeRoom, value); }
        // The rope's length, and the war will's block round it.
        public double TugWidth { get => _tugWidth; private set { if (Set(ref _tugWidth, value)) OnChanged(nameof(WillWidth)); } }
        public double WillWidth => TugWidth + TopBarView.WillPadding;
        public Visibility ProgressBlockVisibility { get => _progressBlock; private set => Set(ref _progressBlock, value); }
        public Visibility ProgressThinVisibility { get => _progressThin; private set { if (Set(ref _progressThin, value)) OnChanged(nameof(PostVisibility)); } }
        // (Folded, the climb's line takes the post line's place (the post is on the hover card); the one not shown Hidden, keeping its room.)
        public Visibility PostVisibility => ProgressThinVisibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
        public double StatusCardWidth => _cardWidth;
        public double FastForwardButtonWidth => _fastForwardWidth;
        public Visibility FastForwardWordVisibility { get => _fastForwardWord; private set => Set(ref _fastForwardWord, value); }

        // (UiScale.Changed) The time controls' room in the bar's units again.
        internal void Scaled() => TimeRoom = TimeControlsWidth / Math.Max(0.25, UiScale.Factor);

        // ((Rework M1g-3: the war will labels clipped) From the bar's width and the plate's, measured (the campaign screen's tick, in
        // the bar's own units; the cards and FAST-FORWARD have fixed widths): Core/Sim/TopBarView.Fit folds the plate's climb, then narrows the
        // cards, then leaves FAST-FORWARD its icon, until the rope has room; the war will's labels chosen again for its length. ((M1g-3a:
        // the fold oscillated) The plate is measured less its climb block (TopBarView.PlateCore): its text column is as wide folded as
        // not (the post line and the folded climb share one cell, the one not shown Hidden, keeping its room), so its core is the same in both
        // states; and a fold made comes undone only with TopBarView.UnfoldMargin more room (the last fit given back to Fit).
        private TopBarView.BarFit _fit;

        internal void Sized(double bar, double plate)
        {
            if (bar <= 0 || plate <= 0)
                return;
            double core = TopBarView.PlateCore(plate, ProgressBlockVisibility != Visibility.Visible);
            string key = $"{Math.Round(bar)}|{Math.Round(core / 8)}|{Math.Round(TimeRoom)}";
            if (key == _sizedKey)
                return;
            _sizedKey = key;
            TopBarView.BarFit fit = _fit = TopBarView.Fit(bar, core + TopBarView.ProgressBlockRoom, CardCount * CardWidth + BellWidth, FastForwardWidth + FastForwardMargin, TimeRoom, _fit, CardCount);
            ProgressBlockVisibility = fit.ProgressFolded ? Visibility.Collapsed : Visibility.Visible;
            ProgressThinVisibility = fit.ProgressFolded ? Visibility.Visible : Visibility.Hidden;
            if (Set(ref _cardWidth, fit.CardsCompact ? CardCompactWidth : CardWidth, nameof(StatusCardWidth)))
                _cardsSignature = null;
            if (Set(ref _fastForwardWidth, fit.FastForwardIconOnly ? FastForwardIconWidth : FastForwardWidth, nameof(FastForwardButtonWidth)))
            {
                FastForwardWordVisibility = fit.FastForwardIconOnly ? Visibility.Collapsed : Visibility.Visible;
                OnChanged(nameof(PauseBadge));
            }
            TugWidth = fit.TugWidth;
            Rope();
            Labels();
        }

        // ---- The commander plate ----

        public Start.PortraitTile Portrait { get; } = new Start.PortraitTile();
        private string _playerTitle, _portraitKey, _postLine, _progressLabel, _progressHead, _progressFigure, _progressUnit, _progressToday, _progressShort, _progressCompact,
            _plateSignature, _commandSignature, _hoverPromotion, _hoverPoints, _currentRankLabel, _currentRankText, _nextRankLabel, _nextRankText, _rankTip;
        private Geometry _boardMarks;
        private int _boardRank = -1, _ribbonAwards = -1;
        private double _progressWidth;
        private TextureSource _nationFlag, _rankInsignia;
        private List<RibbonModel> _ribbons = new List<RibbonModel>();
        private Visibility _todayVisibility = Visibility.Collapsed, _ribbonsVisibility = Visibility.Collapsed;
        public string PlayerTitle { get => _playerTitle; private set => Set(ref _playerTitle, value); }
        public string PostLine { get => _postLine; private set => Set(ref _postLine, value); }
        // ((Rework M1g-3) The game's own pictures: the nation's flag, the rank's insignia (the game's linear campaign's); without an
        // insignia (a navy the game has none for), the mod's drawn shoulder board in its place.)
        public TextureSource NationFlag { get => _nationFlag; private set { if (Set(ref _nationFlag, value)) OnChanged(nameof(FlagVisibility)); } }
        public Visibility FlagVisibility => NationFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public TextureSource RankInsignia { get => _rankInsignia; private set { if (Set(ref _rankInsignia, value)) OnChanged(nameof(InsigniaVisibility)); } }
        public Visibility InsigniaVisibility => RankInsignia != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BoardVisibility => RankInsignia == null && Career.On(_sim.State) ? Visibility.Visible : Visibility.Collapsed;
        // "Your rank: Captain (O-6)" on the name's hover.
        public string RankTip { get => _rankTip; private set => Set(ref _rankTip, value); }
        // The shoulder board's stripes or stars (Core/Sim/TopBarView.BoardMarks), in a TopBarView.BoardWidth x BoardHeight box.
        public Geometry BoardMarks { get => _boardMarks; private set => Set(ref _boardMarks, value); }
        // His senior ribbons, in the game's art (the hover card).
        public List<RibbonModel> Ribbons { get => _ribbons; private set => Set(ref _ribbons, value); }
        public Visibility RibbonsVisibility { get => _ribbonsVisibility; private set => Set(ref _ribbonsVisibility, value); }
        // The climb, labelled as the next rank: ProgressHead "next: Commodore" (ProgressLabel the rank alone), ProgressFigure "41 / 60",
        // ProgressToday "+12 today"; folded, ProgressCompact on one line ("next: Commodore 41 / 60"). Theatre Commander: the next catalogue tier
        // and renown.
        public string ProgressLabel { get => _progressLabel; private set => Set(ref _progressLabel, value); }
        public string ProgressHead { get => _progressHead; private set => Set(ref _progressHead, value); }
        public string ProgressFigure { get => _progressFigure; private set => Set(ref _progressFigure, value); }
        public string ProgressUnit { get => _progressUnit; private set => Set(ref _progressUnit, value); }
        public string ProgressShort { get => _progressShort; private set => Set(ref _progressShort, value); }
        public string ProgressCompact { get => _progressCompact; private set => Set(ref _progressCompact, value); }
        public string ProgressToday { get => _progressToday; private set => Set(ref _progressToday, value); }
        public Visibility TodayVisibility { get => _todayVisibility; private set => Set(ref _todayVisibility, value); }
        public double ProgressWidth { get => _progressWidth; private set { if (Set(ref _progressWidth, value)) OnChanged(nameof(ThinWidth)); } }
        public double ThinWidth => ProgressWidth / ProgressBarWidth * ThinBarWidth;

        // The hover card ("Your command"): the large portrait (Options' portrait size), his title, background and character, his
        // current rank with its insignia and his next with what it takes, his command, his orders, his ribbons, his points and his citations.
        private string _hoverTitle, _hoverCharacter, _hoverCommand, _hoverOrders, _hoverProgress, _hoverCitations;
        public string HoverTitle { get => _hoverTitle; private set => Set(ref _hoverTitle, value); }
        public string HoverCharacter { get => _hoverCharacter; private set => Set(ref _hoverCharacter, value); }
        public string HoverCommand { get => _hoverCommand; private set => Set(ref _hoverCommand, value); }
        public string HoverOrders { get => _hoverOrders; private set => Set(ref _hoverOrders, value); }
        public string HoverPromotion { get => _hoverPromotion; private set => Set(ref _hoverPromotion, value); }
        public string HoverProgress { get => _hoverProgress; private set => Set(ref _hoverProgress, value); }
        public string HoverPoints { get => _hoverPoints; private set => Set(ref _hoverPoints, value); }
        public string CurrentRankLabel { get => _currentRankLabel; private set => Set(ref _currentRankLabel, value); }
        public string CurrentRankText { get => _currentRankText; private set => Set(ref _currentRankText, value); }
        public string NextRankLabel { get => _nextRankLabel; private set => Set(ref _nextRankLabel, value); }
        public string NextRankText { get => _nextRankText; private set => Set(ref _nextRankText, value); }
        public string HoverCitations { get => _hoverCitations; private set { if (Set(ref _hoverCitations, value)) OnChanged(nameof(CitationsVisibility)); } }
        public Visibility CitationsVisibility => string.IsNullOrEmpty(HoverCitations) ? Visibility.Collapsed : Visibility.Visible;
        public double HoverPortraitWidth => 120 * UiScaling.PortraitFactor(Game.Session.ModOptions.Current.PortraitSize);
        public double HoverPortraitHeight => 160 * UiScaling.PortraitFactor(Game.Session.ModOptions.Current.PortraitSize);
        public string HoverHeader => Career.On(_sim.State) ? "Your command" : "The theatre";

        // (Options' portrait size changed.)
        internal void PortraitsResized()
        {
            OnChanged(nameof(HoverPortraitWidth));
            OnChanged(nameof(HoverPortraitHeight));
        }

        private void RefreshPlate()
        {
            CampaignState state = _sim.State;
            bool career = Career.On(state);
            PlayerCharacter player = PlayerCommander.Of(state);
            int rank = PlayerCommander.RankIndex(state);
            CommandTree tree = state.Command;
            CommandNode post = career ? tree?.PlayerNode : null;
            int points = Promotions.Points(state);
            int unread = state.Service?.Awards.Count(a => !a.Shown) ?? 0;
            int awards = state.Service?.Awards.Count ?? 0;
            int flagship = career ? state.CareerProgress?.FlagshipHullId ?? 0 : 0;
            int renown = state.RenownOf(_sideId);
            DateTime today = state.Now.Date;
            // ((M1f-3) The plate rebuilt only when what it shows moved; the day (for "+n today") but not the hour.)
            string signature = $"{rank}|{post?.Id}|{post?.Commander}|{points}|{unread}|{awards}|{flagship}|{renown}|{state.CareerProgress?.PendingOffer != null}"
                               + $"|{player?.Name}|{player?.Trait}|{player?.Flaw}|{player?.Portrait}|{player?.Nation}|{today:yyyyMMdd}|{(post == null ? 0 : tree.Superior(post)?.PersonId)}";
            if (signature != _plateSignature)
            {
                _plateSignature = signature;
                Plate(state, career, player, rank, tree, post, points, unread, awards, flagship, renown, today);
            }
            // His command's line on the hover card: its ships, fuel and days at sea, by the hour.
            TaskForce own = career && state.CareerProgress != null && tree != null ? Promotions.Own(state) : null;
            int fuel = own == null || own.Ships.Count == 0 ? 100 : (int)Math.Round(own.Ships.Average(h => h.Fuel) * 100);
            string command = $"{own?.Id}|{own?.Ships.Count}|{own?.AtSea}|{fuel}|{state.Now:yyyyMMddHH}|{post?.Id}";
            if (command == _commandSignature)
                return;
            _commandSignature = command;
            if (career)
            {
                if (own != null)
                {
                    string sea = own.AtSea ? $", {TimeText.Days(Math.Max(0, (state.Now - own.SailedAt).TotalDays))} at sea" : ", in port";
                    HoverCommand = $"{own.Name}: {own.Ships.Count} ship{(own.Ships.Count == 1 ? "" : "s")}, {fuel} % fuel{sea}";
                }
                else
                    HoverCommand = post != null ? Career.PostName(state, post) : "No post yet: HQ is choosing one.";
            }
            else
            {
                int groups = state.TaskForces.Count(t => t.SideId == _sideId && t.Convoy == null);
                int bases = state.Definition.bases.Count(b => state.OwnerOf(b.id) == _sideId);
                HoverCommand = $"The whole theatre: {groups} task force{(groups == 1 ? "" : "s")}, {bases} base{(bases == 1 ? "" : "s")}.";
            }
        }

        private void Plate(CampaignState state, bool career, PlayerCharacter player, int rank, CommandTree tree, CommandNode post, int points, int unread, int awards,
                           int flagship, int renown, DateTime today)
        {
            PlayerTitle = PlayerCommander.Title(state);
            NavyDefinition navy = PlayerCommander.NavyOf(state, player);
            if (rank != _boardRank)
            {
                _boardRank = rank;
                BoardMarks = Geometry.Parse(TopBarView.BoardMarks(rank));
            }
            // (Theatre Commander holds no rank of the ladder: no insignia, no board.)
            RankInsignia = career ? GamePictures.Load(CareerRecord.InsigniaPath(navy?.id, rank)) : null;
            OnChanged(nameof(BoardVisibility));
            NationFlag = UnitImages.Flag(player?.Nation);
            RankTip = career ? $"Your rank: {CareerRecord.RankWithGrade(PlayerCommander.RankName(state), navy?.id, rank)}" : "Theatre Commander";
            RefreshPortrait(state, player);

            // His post, its sector and his flag.
            var parts = new List<string>();
            if (career)
            {
                if (post != null)
                {
                    parts.Add(post.Commander);
                    if (post.Level != CommandLevel.Sector && tree.SectorOf(post) is CommandNode sector)
                        parts.Add($"{sector.Commander} sector");
                }
                else
                    parts.Add("awaiting a post");
                if (flagship != 0 && state.TaskForces.SelectMany(t => t.Ships).FirstOrDefault(h => h.Id == flagship) is Hull flag)
                    parts.Add($"flag in {flag.Name}");
            }
            else
            {
                parts.Add("Theatre command");
                parts.Add(state.Definition.name);
            }
            // ((M1g-3a) The longest form that fits the text column, never cut: all of it, without the flag, the post alone.)
            parts = parts.Where(s => !string.IsNullOrEmpty(s)).ToList();
            PostLine = TopBarView.Longest(Enumerable.Range(0, parts.Count).Select(n => string.Join(" · ", parts.Take(parts.Count - n))), TextColumnWidth, 11);

            // His senior ribbons in the game's art: made again only when his awards changed.
            if (awards != _ribbonAwards)
            {
                _ribbonAwards = awards;
                Ribbons = Awards.Rack(state).Take(3).Select(r => new RibbonModel(state, r.Definition.id, "topbar", RibbonWidth, RibbonHeight)).ToList();
                RibbonsVisibility = Ribbons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            // The climb: always the NEXT rank, said so.
            // ((The top bar and the Career page must show the same promotion points: +62 here, +72 there before) The Career panel's own sum, his
            // orders' and rescues' points with his awards': Awards.PointsToday.
            int todayPoints = Awards.PointsToday(state);
            if (career)
            {
                CurrentRankLabel = "Current rank";
                CurrentRankText = CareerRecord.RankWithGrade(PlayerCommander.RankName(state), navy?.id, rank);
                NextRankLabel = "Next rank";
                // ((M1g-3a) The head beside its figure in the block's width: the next rank in full, its short form, or "next" alone; the
                // folded line in the text column's width likewise.)
                string Short(int r) => PlayerCommander.RankName(state.Definition, navy, _sideId, r, Commanders.Year(state), true);
                if (state.CareerProgress?.PendingOffer is CareerPaper waiting)
                {
                    ProgressLabel = Promotions.RankName(state, waiting.Rank);
                    ProgressFigure = "";
                    ProgressHead = TopBarView.ClimbHead(new[] { $"promoted: {ProgressLabel}", $"promoted: {Short(waiting.Rank)}", "promoted" }, ProgressFigure);
                    ProgressWidth = ProgressBarWidth;
                    ProgressUnit = "a post waits for your choice";
                    ProgressShort = "promoted: choose a post";
                    ProgressCompact = TopBarView.Longest(new[] { "promoted: choose a post", "promoted" }, TextColumnWidth, 11);
                    NextRankText = $"{ProgressLabel} · a post waits for your choice";
                }
                else if (Awards.Next(state) is var (nextRank, table))
                {
                    // ((1.0.1 package 5) The real next figure, as the Career panel's line says: a promotion declined or taken
                    // late waits for NextOfferAt (Promotions.Bar).)
                    var (from, need) = Promotions.Bar(state, rank, nextRank, table);
                    ProgressLabel = Promotions.RankName(state, nextRank);
                    // ("41/60": the figure as short as it reads.)
                    ProgressFigure = $"{Promotions.Figure(points)}/{Promotions.Figure(need)}";
                    ProgressHead = TopBarView.ClimbHead(new[] { $"next: {ProgressLabel}", $"next: {Short(nextRank)}", "next" }, ProgressFigure);
                    ProgressWidth = ProgressBarWidth * Math.Max(0, Math.Min(1, (points - from) / (double)Math.Max(1, need - from)));
                    ProgressUnit = "promotion points";
                    ProgressShort = $"{Promotions.Figure(points)} / {Promotions.Figure(need)} points";
                    ProgressCompact = TopBarView.Longest(new[] { $"next: {ProgressLabel} {Promotions.Figure(points)} / {Promotions.Figure(need)}", $"next: {Short(nextRank)} {Promotions.Figure(points)} / {Promotions.Figure(need)}", $"next {Promotions.Figure(points)} / {Promotions.Figure(need)}" },
                        TextColumnWidth - TodayRoom(todayPoints), 11);
                    int left = Math.Max(0, need - points);
                    // ((Time in grade) The points earned and his days in the rank not yet served: when it can come.
                    NextRankText = left == 0 && Promotions.NotBefore(state, nextRank) is string wait ? $"{ProgressLabel} · {wait}"
                        : $"{ProgressLabel} · {left} point{(left == 1 ? "" : "s")} to go";
                }
                else
                {
                    ProgressLabel = "Top of the ladder";
                    ProgressFigure = Promotions.Figure(points);
                    ProgressHead = TopBarView.ClimbHead(new[] { "top of the ladder", "the top" }, ProgressFigure);
                    ProgressWidth = ProgressBarWidth;
                    ProgressUnit = "promotion points";
                    ProgressShort = $"{Promotions.Figure(points)} points";
                    ProgressCompact = TopBarView.Longest(new[] { $"top of the ladder · {Promotions.Figure(points)} points", $"the top · {Promotions.Figure(points)}" }, TextColumnWidth, 11);
                    NextRankText = "none: the top of the ladder";
                }
                ProgressToday = todayPoints > 0 ? $"+{todayPoints} today" : "";
                // ((M1g-3a) No double space where a post waits and there is no figure.)
                HoverPromotion = $"Next: {ProgressLabel}, " + string.Join(" ", new[] { ProgressFigure, ProgressUnit }.Where(s => !string.IsNullOrEmpty(s)))
                                 + (todayPoints > 0 ? $" ({ProgressToday})" : "") + ".";
                HoverProgress = Promotions.ProgressLine(state);
            }
            else
            {
                // ((Rework M1d) Theatre Commander: the Shipyard tier renown opens; (Rework M1g-3) the tier held and the next, apart. By number: he holds no such rank.)
                RankDefinition next = _sim.Shipyards.NextRank(_sideId);
                RankDefinition tier = _sim.Shipyards.Rank(_sideId);
                int was = tier?.renown ?? 0, tierNumber = _sim.Shipyards.RankOf(_sideId) + 1, tiers = _sim.Shipyards.RanksOf(_sideId).Count;
                ProgressLabel = $"Shipyard tier {tierNumber} of {tiers}";
                ProgressFigure = next != null ? $"{renown:N0}/{next.renown:N0}" : $"{renown:N0}";
                ProgressHead = TopBarView.ClimbHead(next != null ? new[] { $"next tier {tierNumber + 1}", "next" } : new[] { "the last tier", "last" }, ProgressFigure);
                ProgressWidth = next == null ? ProgressBarWidth : ProgressBarWidth * Math.Max(0, Math.Min(1, (renown - was) / (double)Math.Max(1, next.renown - was)));
                ProgressUnit = next != null ? $"renown · next tier {tierNumber + 1}" : "renown · the last tier";
                ProgressShort = $"renown {ProgressFigure}";
                ProgressCompact = TopBarView.Longest(new[] { next != null ? $"next tier {tierNumber + 1} · renown {ProgressFigure}" : $"the last tier · renown {ProgressFigure}",
                                                             $"renown {ProgressFigure}", ProgressFigure }, TextColumnWidth, 11);
                // ((M1g-3a: "renown renown") No points of the day in Theatre Commander.)
                ProgressToday = "";
                CurrentRankLabel = "Shipyard tier";
                CurrentRankText = $"{tierNumber} of {tiers}";
                NextRankLabel = "Next tier";
                NextRankText = next != null ? $"{tierNumber + 1} · renown {renown:N0} / {next.renown:N0}" : "none: the last tier";
                HoverPromotion = $"{ProgressLabel} · renown {ProgressFigure}" + (next != null ? $" (next tier {tierNumber + 1})." : " (the last tier).");
                HoverProgress = "Renown, won in battle and from Admiralty orders, opens bigger ships in the Shipyard.";
            }
            TodayVisibility = string.IsNullOrEmpty(ProgressToday) ? Visibility.Collapsed : Visibility.Visible;

            // The hover card.
            HoverTitle = PlayerCommander.FullTitle(state);
            // ((Rework M1g-1) His branch, his strength and his flaw.)
            string trait = PlayerCommander.CharacterText(Commanders.Book(state), player);
            HoverCharacter = string.Join(" · ", new[] { PlayerCommander.BackgroundName(player?.Background), trait }.Where(s => !string.IsNullOrEmpty(s)));
            CommandNode above = post == null ? null : tree.Superior(post);
            HoverOrders = !career ? $"You answer to {Admiralty.StaffOf(state.Definition.Side(state.PlayerSideId))}."
                : above == null ? "You answer to the theatre's HQ." : $"Orders from {Commanders.Who(state, above) ?? "HQ"}.";
            HoverPoints = $"Award points {Awards.Points(state)}: your ribbons, record and promotion in the Service Record.";
            HoverCitations = unread > 0 ? $"{unread} citation{(unread == 1 ? "" : "s")} to read." : "";
        }

        // His portrait drawn again only when it changed.
        private void RefreshPortrait(CampaignState state, PlayerCharacter player)
        {
            string key = player?.Portrait;
            if (key == _portraitKey)
                return;
            _portraitKey = key;
            string file = PlayerCommander.PortraitPath(player?.Portrait, (state.Definition?.commanders ?? CommanderBook.Builtin).PortraitsPath, Game.Session.Saves.MyPortraits);
            Portrait.Picture = file == null ? null
                : player.Portrait.StartsWith(PlayerCommander.MinePrefix, StringComparison.Ordinal) ? Start.MyPortraits.Load(file, out _) : UnitImages.Portrait(file);
        }

        // ---- The war will (Rework D3; M1f-3: the tug-of-war; M1g-3: its labels fitted) ----

        public Visibility WarWillVisibility { get; }
        // ((M1f-3) Without the war will (the classic rules) the side's name stands in its place, with the war's day.)
        public Visibility SideFallbackVisibility => WarWillVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        private string _ourSides, _theirSides, _willCentre, _dayTitle;
        // Each side's name as it fits (TopBarView.Header), the centre's title.
        public string OurSides { get => _ourSides; private set => Set(ref _ourSides, value); }
        public string TheirSides { get => _theirSides; private set => Set(ref _theirSides, value); }
        public string WillCentre { get => _willCentre; private set => Set(ref _willCentre, value); }
        // "DAY 28": the war's day, the bar's only time (the clock is the game's).
        public string DayTitle { get => _dayTitle; private set => Set(ref _dayTitle, value); }
        private string _ourWill, _theirWill, _willTip, _ourTrend, _theirTrend, _talksText, _wearyText, _signature, _talksFull;
        private List<string> _wearyForms = new List<string>();
        private double _ourWidth, _theirWidth, _middleMark, _talksOursMark, _talksTheirsMark;
        // (The rope's share, and the talks' marks as shares of it.)
        private double _ourShare = 0.5, _talksOursShare, _talksTheirsShare = 1;
        private Geometry _ourArrow, _theirArrow;
        private Brush _ourTrendBrush = Muted, _theirTrendBrush = Muted;
        private Visibility _offerTerms = Visibility.Collapsed;
        public string OurWill { get => _ourWill; private set => Set(ref _ourWill, value); }
        public string TheirWill { get => _theirWill; private set => Set(ref _theirWill, value); }
        // The rope's blue and red lengths (OurWidth + TheirWidth = TugWidth), the middle's mark and the talks' marks, in the rope's units.
        public double OurWidth { get => _ourWidth; private set => Set(ref _ourWidth, value); }
        public double TheirWidth { get => _theirWidth; private set => Set(ref _theirWidth, value); }
        public double MiddleMark { get => _middleMark; private set => Set(ref _middleMark, value); }
        public double TalksOursMark { get => _talksOursMark; private set => Set(ref _talksOursMark, value); }
        public double TalksTheirsMark { get => _talksTheirsMark; private set => Set(ref _talksTheirsMark, value); }
        public string OurTrend { get => _ourTrend; private set => Set(ref _ourTrend, value); }
        public string TheirTrend { get => _theirTrend; private set => Set(ref _theirTrend, value); }
        public Geometry OurArrow { get => _ourArrow; private set => Set(ref _ourArrow, value); }
        public Geometry TheirArrow { get => _theirArrow; private set => Set(ref _theirArrow, value); }
        public Brush OurTrendBrush { get => _ourTrendBrush; private set => Set(ref _ourTrendBrush, value); }
        public Brush TheirTrendBrush { get => _theirTrendBrush; private set => Set(ref _theirTrendBrush, value); }
        public string TalksText { get => _talksText; private set => Set(ref _talksText, value); }
        public string WearyText { get => _wearyText; private set => Set(ref _wearyText, value); }
        public string WarWillTip { get => _willTip; private set => Set(ref _willTip, value); }
        public Visibility OfferTermsVisibility { get => _offerTerms; private set { if (Set(ref _offerTerms, value)) OnChanged(nameof(WearyVisibility)); } }
        // (Offer terms stands in the weariness' place while it can be offered.)
        public Visibility WearyVisibility => OfferTermsVisibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        public ICommand OfferTermsCommand { get; }
        public string OfferTermsTip => "Offer the enemy our terms: their paper comes up to confirm. Accepted, the war ends in a marginal victory; the campaign goes on as a sandbox.";

        // The rope laid out at its width (on a change of the war will or of the bar's width).
        private void Rope()
        {
            double width = TugWidth;
            OurWidth = width * _ourShare;
            TheirWidth = width - OurWidth;
            MiddleMark = Math.Max(0, Math.Min(width - 2, OurWidth - 1));
            TalksOursMark = Math.Max(0, Math.Min(width - 1, width * _talksOursShare));
            TalksTheirsMark = Math.Max(0, Math.Min(width - 1, width * _talksTheirsShare));
        }

        // ((Rework M1g-3) The labels over and under the rope, each the longest form that fits at its length: never cut.)
        private void Labels()
        {
            var centre = new List<string> { $"WAR WILL · {DayTitle}", DayTitle ?? "" };
            var (ours, mid, theirs) = TopBarView.Header(TugWidth, _ourNames, _theirNames, centre,
                TopBarView.NumbersWidth(OurWill, OurTrend), TopBarView.NumbersWidth(TheirWill, TheirTrend));
            OurSides = ours;
            TheirSides = theirs;
            WillCentre = mid;
            // ((M1g-3a) OFFER TERMS in the weariness' place keeps its room.)
            var (talks, weary) = TopBarView.Footer(TugWidth, _talksFull ?? "", _wearyForms, OfferTermsVisibility == Visibility.Visible);
            TalksText = talks;
            WearyText = weary;
        }

        private void RefreshWarWill()
        {
            CampaignState state = _sim.State;
            string enemy = WarEnding.EnemyOf(state, _sideId);
            // (Rebuilt only when what it shows moved: the meters to a tenth, the log, the offer, the result, the talks; ((Rework
            // M1f-3) and the hour, the trends' window.)
            string signature = $"{WarWill.Of(state, _sideId):0.0}|{WarWill.Of(state, enemy):0.0}|{state.WarWill.Changes.Count}+{state.WarWill.Dropped}|{state.WarWill.Offer?.Id}|{state.Decided}"
                               + $"|{WarEnding.Standing(state)}|{state.Now:yyyyMMddHH}|{state.WarWill.OffersMade}";
            if (signature == _signature)
                return;
            _signature = signature;
            double ours = WarWill.Of(state, _sideId), theirs = WarWill.Of(state, enemy);
            // ((1.0.1) The save's own threshold: a campaign begun on 400 keeps its 25.)
            double talksAt = WarWill.TalksAt(state);
            OurWill = WarWill.Shown(ours);
            TheirWill = WarWill.Shown(theirs);
            _ourShare = TopBarView.Share(ours, theirs);
            (_talksOursShare, _talksTheirsShare) = TopBarView.TalksMarks(state, ours, theirs);
            Rope();
            double ourChange = TopBarView.Trend(state, _sideId), theirChange = TopBarView.Trend(state, enemy);
            Trend(ourChange, out string ourTrend, out Geometry ourArrow, out Brush ourBrush);
            Trend(theirChange, out string theirTrend, out Geometry theirArrow, out Brush theirBrush);
            OurTrend = ourTrend;
            OurArrow = ourArrow;
            OurTrendBrush = ourBrush;
            TheirTrend = theirTrend;
            TheirArrow = theirArrow;
            TheirTrendBrush = theirBrush;
            _talksFull = $"talks at {talksAt:0}";
            string ourRate = WarWill.WearinessRate(state, _sideId).ToString("0.#", CultureInfo.InvariantCulture), theirRate = WarWill.WearinessRate(state, enemy).ToString("0.#", CultureInfo.InvariantCulture);
            _wearyForms = state.Decided ? new List<string> { "the war is over" }
                : ourRate == theirRate ? new List<string> { $"weariness -{ourRate} a day each", $"-{ourRate} a day each", $"-{ourRate}/day" }
                : new List<string> { $"weariness -{ourRate} / -{theirRate} a day", $"-{ourRate} / -{theirRate} a day", $"-{ourRate}/-{theirRate}" };
            _shownOffers = state.WarWill.OffersMade;
            OfferTermsVisibility = WarWillPanel.CanPropose(_sim) ? Visibility.Visible : Visibility.Collapsed;
            Labels();
            WarWillTip = WarWillView.Tip(state) + Environment.NewLine + $"24 h: ours {TopBarView.TrendText(ourChange)}, the enemy's {TopBarView.TrendText(theirChange)}. "
                         + $"The thin marks: where the rope would stand with a side at the talks' threshold ({talksAt:0}); weariness -{ourRate} a day for us, -{theirRate} for them. "
                         + "Click: the Victory panel.";
        }

        // A trend's figure, arrow and colour: up the game's green, down its red, none muted with no arrow.
        private static void Trend(double change, out string text, out Geometry arrow, out Brush brush)
        {
            double r = Math.Round(change, MidpointRounding.AwayFromZero);
            text = r == 0 ? "0" : Math.Abs(r).ToString("0", CultureInfo.InvariantCulture);
            arrow = r > 0 ? Up : r < 0 ? Down : null;
            brush = r > 0 ? Green : r < 0 ? Falling : Muted;
        }

        // ---- The day ----

        private long _minute = -1;

        // ---- The status cards (a spaced label, the figure, a line under it; an alert tinted red with a red foot) ----

        private string _atSeaGroups, _atSeaAir, _atSeaTip, _supplyValue, _supplyTip, _sectorTitle, _sectorValue, _sectorSub, _sectorTip, _yardValue, _yardUnit, _yardTip,
            _cardsSignature, _supplySignature;
        private Brush _sectorInk = White, _sectorBack = Clear, _sectorEdge = Clear, _supplyInk = White, _supplyBack = Clear, _supplyEdge = Clear;
        private double _yardOpacity = 1;
        public string AtSeaGroups { get => _atSeaGroups; private set => Set(ref _atSeaGroups, value); }
        public string AtSeaAir { get => _atSeaAir; private set => Set(ref _atSeaAir, value); }
        public string AtSeaTip { get => _atSeaTip; private set => Set(ref _atSeaTip, value); }
        public string SupplyValue { get => _supplyValue; private set => Set(ref _supplyValue, value); }
        public string SupplyTip { get => _supplyTip; private set => Set(ref _supplyTip, value); }
        public Brush SupplyInk { get => _supplyInk; private set => Set(ref _supplyInk, value); }
        public Brush SupplyBack { get => _supplyBack; private set => Set(ref _supplyBack, value); }
        public Brush SupplyEdge { get => _supplyEdge; private set => Set(ref _supplyEdge, value); }
        public string SectorTitle { get => _sectorTitle; private set => Set(ref _sectorTitle, value); }
        public string SectorValue { get => _sectorValue; private set => Set(ref _sectorValue, value); }
        public string SectorSub { get => _sectorSub; private set => Set(ref _sectorSub, value); }
        public string SectorTip { get => _sectorTip; private set => Set(ref _sectorTip, value); }
        public Brush SectorInk { get => _sectorInk; private set => Set(ref _sectorInk, value); }
        public Brush SectorBack { get => _sectorBack; private set => Set(ref _sectorBack, value); }
        public Brush SectorEdge { get => _sectorEdge; private set => Set(ref _sectorEdge, value); }
        // (F7, kept) The side's points and daily income: the Yard card, where they are spent.
        public string YardValue { get => _yardValue; private set => Set(ref _yardValue, value); }
        public string YardUnit { get => _yardUnit; private set => Set(ref _yardUnit, value); }
        public string YardTip { get => _yardTip; private set => Set(ref _yardTip, value); }
        public double YardOpacity { get => _yardOpacity; private set => Set(ref _yardOpacity, value); }
        // ((Rework I1c, round I-12: "a FRONTS box in the top bar: attacks, pockets; opens the Fronts panel") The land war's card (Core/Sim/
        // Fronts/FrontCorps.TopBarBox), red with a pocket of ours; shown only with a land war (the fit then counts five cards).
        private string _frontsValue, _frontsSub, _frontsTip, _frontsSignature;
        private Brush _frontsInk = White, _frontsBack = Clear, _frontsEdge = Clear;
        public string FrontsValue { get => _frontsValue; private set => Set(ref _frontsValue, value); }
        public string FrontsSub { get => _frontsSub; private set => Set(ref _frontsSub, value); }
        public string FrontsTip { get => _frontsTip; private set => Set(ref _frontsTip, value); }
        public Brush FrontsInk => _frontsInk;
        public Brush FrontsBack => _frontsBack;
        public Brush FrontsEdge => _frontsEdge;
        public Visibility FrontsCardVisibility => _sim.Fronts?.On == true ? Visibility.Visible : Visibility.Collapsed;
        private int CardCount => _sim.Fronts?.On == true ? 5 : 4;

        private void RefreshFronts()
        {
            if (_sim.Fronts?.On != true)
                return;
            CampaignState state = _sim.State;
            int attacks = _sim.GuestView ? _sim.GuestFrontRevision : _sim.Corps.RefreshAttacks();
            string signature = $"{state.Fronts.SteppedThrough.Ticks}|{_sim.Fronts.OwnerVersion}|{state.Fronts.Divisions.Count}|{attacks}";
            if (signature == _frontsSignature)
                return;
            _frontsSignature = signature;
            var (value, sub, tip, alert) = _sim.Corps.TopBarBox(_sideId);
            FrontsValue = value;
            FrontsSub = sub;
            FrontsTip = tip;
            Alert(alert, out _frontsInk, out _frontsBack, out _frontsEdge);
            foreach (string name in new[] { nameof(FrontsInk), nameof(FrontsBack), nameof(FrontsEdge) })
                OnChanged(name);
        }

        private void RefreshCards(List<TopBarView.Inbound> inbound)
        {
            RefreshFronts();
            CampaignState state = _sim.State;
            bool career = Career.On(state);
            int atSea = state.TaskForces.Count(t => t.SideId == _sideId && t.AtSea && t.Convoy == null);
            int airborne = state.Flights.Count(f => f.SideId == _sideId);
            int points = state.PointsOf(_sideId), income = _sim.Economy.IncomePerDay(_sideId);
            int rank = PlayerCommander.RankIndex(state);
            CommandNode post = career ? state.Command?.PlayerNode : null;
            CommandNode sector = post == null ? null : post.Level == CommandLevel.Sector ? post : state.Command.SectorOf(post);
            // ((M1f-3) The bases threatened, each once (a base told twice counts once), notices and alerts only.)
            int threatened = state.Feed.Where(m => m.Stop == FastForwardStop.BaseThreatened && m.Level != MessageLevel.Routine && (state.Now - m.At).TotalHours <= TopBarView.FlashHours)
                .Select(m => m.BaseId ?? TopBarView.FirstSentence(m.Text)).Distinct().Count();
            string signature = $"{atSea}|{airborne}|{points}|{income}|{rank}|{post?.Id}|{sector?.Id}|{inbound.Count}|{threatened}|{(inbound.Count > 0 ? inbound[0].Text : "")}";
            if (signature != _cardsSignature)
            {
                _cardsSignature = signature;
                AtSeaGroups = $"{atSea}";
                AtSeaAir = $"{airborne}";
                AtSeaTip = $"At sea: {atSea} task force{(atSea == 1 ? "" : "s")} of your side (convoys not counted) and {airborne} flight{(airborne == 1 ? "" : "s")} in the air. Click: the Fleet panel.";
                SectorTitle = sector != null ? "SECTOR" : "COMMAND";
                string where = sector != null ? $"the {sector.Commander} sector" : career && post != null ? "your command" : "your side's bases";
                if (inbound.Count > 0)
                {
                    SectorValue = inbound.Count == 1 ? "1 raid" : $"{inbound.Count} raids";
                    SectorSub = "inbound";
                    Alert(true, out _sectorInk, out _sectorBack, out _sectorEdge);
                    SectorTip = $"Inbound at {where}:{Environment.NewLine}" + string.Join(Environment.NewLine, inbound.Take(6).Select(i => i.Text))
                                + $"{Environment.NewLine}Click: the most urgent on the map.";
                }
                else if (threatened > 0)
                {
                    SectorValue = threatened == 1 ? "1 base" : $"{threatened} bases";
                    SectorSub = "threatened";
                    Alert(true, out _sectorInk, out _sectorBack, out _sectorEdge);
                    SectorTip = $"Bases of ours threatened by the line in the last {TopBarView.FlashHours:0} h. Click: the most urgent on the map.";
                }
                else
                {
                    SectorValue = "quiet";
                    SectorSub = "no raids";
                    Alert(false, out _sectorInk, out _sectorBack, out _sectorEdge);
                    SectorTip = $"No raid or missiles inbound at {where}, no base threatened. It turns red when one is. Click: the Messages panel.";
                }
                foreach (string name in new[] { nameof(SectorInk), nameof(SectorBack), nameof(SectorEdge) })
                    OnChanged(name);
                // ((Rework G6: only the player has credits) His points at every rank; below the theatre post they pay for what he asks for.)
                string spent = Career.Asks(state) ? "what your requests are paid with" : "what your side spends on ships and aircraft, lane escorts and merchant tonnage, refits, defences and airlifts";
                YardValue = $"{points:N0}";
                YardUnit = $"pts +{income}/d";
                YardOpacity = 1;
                YardTip = $"Points {points:N0} (+{income} a day): {spent}. Your bases pay their income every day at 00:00Z; battles and Admiralty orders add more. Click: the Shipyard.";
            }

            // The supply lanes, only when the lanes moved.
            string supply = $"{_sim.Lanes?.Revision}|{_sim.Lanes?.Network?.Lanes.Count}";
            if (supply != _supplySignature)
            {
                _supplySignature = supply;
                double? quality = TopBarView.SupplyQuality(state, _sim.Lanes);
                SupplyValue = quality == null ? "-" : $"{Math.Round(quality.Value):0} %";
                Alert(quality != null && quality.Value < 50, out _supplyInk, out _supplyBack, out _supplyEdge);
                foreach (string name in new[] { nameof(SupplyInk), nameof(SupplyBack), nameof(SupplyEdge) })
                    OnChanged(name);
                int lanes = _sim.Lanes?.Network?.LanesOf(_sideId).Count() ?? 0;
                SupplyTip = quality == null ? "Supply: no sea lanes of your side."
                    : $"Supply: the mean state of your side's {lanes} sea lane{(lanes == 1 ? "" : "s")} (100 % secure). Click: the Logistics panel, each lane and its escorts.";
            }
        }

        // A card's alert look: its figure light red, its ground tinted the game's red, a red foot; else white on the strip.
        private static void Alert(bool on, out Brush ink, out Brush back, out Brush edge)
        {
            ink = on ? RedText : White;
            back = on ? AlertBack : Clear;
            edge = on ? AlertEdge : Clear;
        }

        // ---- The FLASH line ----

        private TopBarView.Flash _flash;
        private string _flashText, _flashMore, _flashSignature;
        private Visibility _flashVisibility = Visibility.Collapsed;
        public string FlashText { get => _flashText; private set => Set(ref _flashText, value); }
        public string FlashMore { get => _flashMore; private set => Set(ref _flashMore, value); }
        public Visibility FlashVisibility { get => _flashVisibility; private set => Set(ref _flashVisibility, value); }

        // ---- The PAUSED line ----

        // ((A clock stopped always shows the player a warning and its reason) Why the campaign paused the clock
        // (CampaignSim.PausedFor, set by the driver where it pauses), while it stands; a click shows its message or place as the FLASH line's
        // does, when it has one. One reference compared a tick.
        internal Func<CampaignPause> SharedPause;
        internal Action OpenResult;
        private CampaignPause _sharedReason;
        private bool Shared => _sim.GuestView || SharedRecovery.OwnsCampaign(_sim);
        public Visibility ClockPauseVisibility => Shared ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FastForwardVisibility => Shared ? Visibility.Collapsed : Visibility.Visible;
        public string ClockHeading => SharedClock.Heading(_sharedReason, Shared);
        public string ClockTip => Shared && _sharedReason == CampaignPause.None
            ? "The host controls the campaign clock. Fast-forward is unavailable in co-op."
            : PausedTip;
        public string PauseBadge => SharedClock.Badge(_sharedReason, _fastForwardWidth == FastForwardIconWidth);
        private CampaignSim.PauseReason _paused;
        private string _pausedText, _pausedHint, _pausedTip;
        private Visibility _pausedVisibility = Visibility.Collapsed;
        public string PausedText { get => _pausedText; private set => Set(ref _pausedText, value); }
        public string PausedHint { get => _pausedHint; private set => Set(ref _pausedHint, value); }
        public string PausedTip { get => _pausedTip; private set { if (Set(ref _pausedTip, value)) OnChanged(nameof(ClockTip)); } }
        public Visibility PausedVisibility { get => _pausedVisibility; private set => Set(ref _pausedVisibility, value); }
        public ICommand PausedCommand { get; }

        private void RefreshPaused()
        {
            bool shared = _sim.GuestView || SharedRecovery.OwnsCampaign(_sim);
            var reason = shared && SharedPause != null ? SharedPause() : CampaignPause.None;
            CampaignSim.PauseReason paused = _sim.PausedFor;
            if (ReferenceEquals(paused, _paused) && reason == _sharedReason) return;
            if (_sharedReason != reason)
            {
                _sharedReason = reason;
                OnChanged(nameof(ClockHeading));
                OnChanged(nameof(ClockTip));
                OnChanged(nameof(ClockPauseVisibility));
                OnChanged(nameof(FastForwardVisibility));
                OnChanged(nameof(PauseBadge));
            }
            _paused = paused;
            if (shared && (reason != CampaignPause.Manual || paused == null))
            {
                _paused = null;
                PausedText = SharedClock.Text(reason, _sim.GuestView);
                PausedHint = reason == CampaignPause.Outcome ? "Open result" : "";
                PausedTip = reason == CampaignPause.Outcome
                    ? "Open the Admiralty result. Only the host can release this pause."
                    : PausedText;
                PausedVisibility = reason == CampaignPause.None ? Visibility.Collapsed : Visibility.Visible;
                return;
            }
            bool shows = paused != null && (paused.Message != null || paused.Where != null);
            PausedText = paused?.Text;
            PausedHint = shows ? "click: show on the map" : "";
            PausedTip = paused == null ? null : shows ? "Why the campaign paused the clock. Click: show it on the map. Gone once the clock runs again."
                : "Why the campaign paused the clock. Gone once the clock runs again.";
            PausedVisibility = paused == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- The LESSON line ----

        // ((Tutorial lessons) A lesson's refused line, the PAUSED line's twin under it (UI/Lessons/
        // LessonLine): taken from the game's alert (CampaignUI sets GameAlerts.Intercept to TakeLesson), gone after its seconds. One string compared a tick.
        private readonly Tutorial.LessonLine _lessonLine = new Tutorial.LessonLine();
        private string _lessonText;
        private Visibility _lessonVisibility = Visibility.Collapsed;
        public string LessonText { get => _lessonText; private set => Set(ref _lessonText, value); }
        public Visibility LessonVisibility { get => _lessonVisibility; private set => Set(ref _lessonVisibility, value); }

        // True if `text` is a lesson's refused line, now shown on the strip (the game's alert not raised for it).
        internal bool TakeLesson(string text, double now)
        {
            if (!_lessonLine.Take(_sim.State, text, now))
                return false;
            RefreshLesson(now);
            return true;
        }

        private void RefreshLesson(double now)
        {
            string line = _lessonLine.At(_sim.State, now);
            if (line == _lessonText)
                return;
            LessonText = line;
            LessonVisibility = line == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- Each tick ----

        private List<TopBarView.Inbound> _inbound = new List<TopBarView.Inbound>();
        private string _inboundSignature;

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            RefreshPlate();
            RefreshPaused();
            RefreshLesson(UnityEngine.Time.unscaledTime);
            // The war's day, on each minute.
            long minute = state.Now.Ticks / TimeSpan.TicksPerMinute;
            if (minute != _minute)
            {
                _minute = minute;
                string day = TopBarView.DayTitle(state);
                if (day != DayTitle)
                {
                    DayTitle = day;
                    Labels();
                }
            }
            // What comes at us: looked for again only when the raids, the missiles, the news or the minute moved.
            string inbound = _sim.GuestView ? $"{minute}|{_sim.GuestAlertRevision}|{_sim.GuestFeedRevision}" :
                $"{minute}|{state.RaidsWarned.Count}|{state.Flights.Count}|{state.Salvos.Count}|{state.FeedTold}";
            // A held contact may become a bearing or change speed before
            // the minute or flight count changes. The host must use the
            // same current public warning as the guest.
            if (inbound != _inboundSignature || !_sim.GuestView && Shared &&
                (state.RaidsWarned.Count != 0 || state.Salvos.Count != 0))
            {
                _inboundSignature = inbound;
                _inbound = _sim.GuestView ? _sim.GuestInbound ?? new List<TopBarView.Inbound>() :
                    TopBarView.InboundNow(state, _sim.Catalog);
                // A later raid can change while the first line and count stay the same.
                if (_inbound.Count > 1) _cardsSignature = null;
                _flash = TopBarView.Of(state, _sim.Catalog, _inbound);
                string flash = _flash == null ? null : $"{_flash.Text}|{_flash.More}";
                if (flash != _flashSignature)
                {
                    _flashSignature = flash;
                    FlashText = _flash?.Text;
                    FlashMore = _flash == null || _flash.More <= 0 ? "" : $"+{_flash.More} more";
                    FlashVisibility = _flash == null ? Visibility.Collapsed : Visibility.Visible;
                }
            }
            RefreshCards(_inbound);
            if (WarWillVisibility == Visibility.Visible)
                RefreshWarWill();
        }
    }
}
