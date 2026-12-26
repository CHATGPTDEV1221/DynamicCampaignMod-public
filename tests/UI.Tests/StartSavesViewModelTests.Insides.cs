using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Start;
using Noesis;
using Path = System.IO.Path;

// ((The large cards, reworked; the difficulty underneath, saying only that it sets points, enemy force and
// behaviour, not exactly how; no ships, something new inside the cards) The start screen's new insides over the real campaigns: the Difficulty row and what it starts, Career's ladder from
// the real ranks, THEY REPORT TO YOU as the game draws its commanders.
internal static partial class StartSavesViewModelTests
{
    private static string Source(params string[] path)
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        return File.ReadAllText(Path.Combine(new[] { repo, "src" }.Concat(path).ToArray())).Replace("\r\n", "\n");
    }

    // The Difficulty row: Easy, Normal and Hard, Normal at first; NEXT hands the choice on and the campaign starts with it (its difficulty, the
    // player's points); the setup screen and the game's start pass it through.
    // ((The difficulty buttons showed an empty tooltip) Each button has its tip,
    // in general terms and with no figure; the points are named as Theatre Commander's (in Career, the mode chosen first here, the points
    // are what the setup's budget left whatever the difficulty: Core/Sim/GameStart), on the tips and on the line beside the buttons.
    public static void TheDifficultyRowStartsTheCampaignWithIt()
    {
        Start s = Opened(withSaves: false);
        StartScreenViewModel m = s.Model;
        Assert.True(m.DifficultyOffered && m.DifficultyVisibility == Visibility.Visible, "offered");
        Same(string.Join(",", m.Difficulties.Select(d => d.Name)), "Easy,Normal,Hard", "the three");
        Assert.True(m.Difficulties.Count(d => d.On) == 1 && m.Difficulties[1].On && m.Difficulty == Difficulty.Normal, "Normal at first");
        Same(m.DifficultyLine, "Sets how hard the enemy pushes, and as Theatre Commander your starting points. For the whole campaign.", "the line");
        const string same = "Its ships and their chances in a battle are the same on every difficulty.";
        Same(m.Difficulties[0].Tip, "More starting points as Theatre Commander. The enemy sends less against you, peaks less hard and less often, warns you of most of its landings and attacks, "
                                    + "and leaves a region alone longer after a defeat there. Your losses cost you less war will, the enemy's cost it more. " + same, "Easy's tip");
        Same(m.Difficulties[1].Tip, "The campaign's own starting points and the enemy's usual pressure. " + same, "Normal's tip");
        Same(m.Difficulties[2].Tip, "Fewer starting points as Theatre Commander. The enemy sends more against you, peaks harder and more often, warns you of only some of its landings and attacks, "
                                    + "comes back sooner after a defeat and answers your moves more often. Your losses cost you more war will, the enemy's cost it less. " + same, "Hard's tip");
        Assert.True(m.Difficulties.All(d => !string.IsNullOrWhiteSpace(d.Tip) && d.Tip.EndsWith(same) && !d.Tip.Any(char.IsDigit) && d.Text == null), "every button a tip, no figure in it, no text under its name");
        Assert.True(m.Difficulties.Where(d => d.Id != "Normal").All(d => d.Tip.Contains("starting points as Theatre Commander")) && m.DifficultyLine.Contains("as Theatre Commander your starting points"),
                    "the points named as Theatre Commander's");
        m.StartCommand.Execute(null);
        Assert.True(s.Next.Difficulty == Difficulty.Normal, "NEXT with Normal untouched");
        SideDefinition side = Real.PlayerSide(null);
        foreach (Difficulty difficulty in new[] { Difficulty.Easy, Difficulty.Normal, Difficulty.Hard })
        {
            m.Difficulties.Single(d => d.Id == difficulty.ToString()).Command.Execute(null);
            Assert.True(m.Difficulty == difficulty && m.Difficulties.Single(d => d.On).Id == difficulty.ToString(), $"{difficulty} chosen alone");
            foreach (CampaignMode mode in new[] { CampaignMode.TheatreCommander, CampaignMode.Career })
            {
                (mode == CampaignMode.Career ? m.Career : m.Theatre).Command.Execute(null);
                m.StartCommand.Execute(null);
                Assert.True(s.Next.Difficulty == difficulty && s.Next.Mode == mode, $"NEXT with {difficulty} in {mode}");
            }
            CampaignState state = StateFactory.Create(Real, SnapshotCatalog.Load(1985), s.Next);
            int points = (int)Math.Round(side.startingPoints * (difficulty == Difficulty.Easy ? 1.5 : difficulty == Difficulty.Hard ? 0.75 : 1));
            Assert.True(state.Difficulty == difficulty && state.PointsOf(side.id) == points, $"{difficulty}: the campaign starts with it ({state.Difficulty}, {state.PointsOf(side.id)} points, not {points})");
        }
        // (What can't be built outside the game, read in its source: the setup screen's START and the game's start keep the choice;
        // no seed from the start screen any more: the game's start draws its own as at c3933555.)
        Assert.True(s.Next.GroupSeed == 0, "the start screen hands no seed on");
        string setup = Source("UI", "Start", "CareerSetupViewModel.cs"), session = Source("Game", "Session", "CampaignSession.cs");
        Assert.True(setup.Contains("Difficulty = _options.Difficulty,") && !setup.Contains("GroupSeed"), "the setup screen hands the difficulty on, no seed");
        Assert.True(session.Contains("PlayerSideId = options.PlayerSideId, Difficulty = options.Difficulty,")
                    && session.Contains("GroupSeed = options.GroupSeed != 0 ? options.GroupSeed : new System.Random().Next(1, int.MaxValue),"), "the game's start keeps the difficulty and draws its seed");
        NothingLogged("the difficulty row");
    }

    // The Black Sea tutorial sets its own (its held enemy's game master runs on Easy once the hold is lifted, AI/Hold): no row, Normal handed on as
    // before, a choice refused.
    public static void TheTutorialHasNoDifficultyRow()
    {
        Start s = Opened("black_sea_1985_tutorial", withSaves: false);
        StartScreenViewModel m = s.Model;
        Assert.True(!m.DifficultyOffered && m.DifficultyVisibility == Visibility.Collapsed && m.Difficulty == Difficulty.Normal, "not offered");
        m.Difficulties[0].Command.Execute(null);
        Assert.True(m.Difficulty == Difficulty.Normal, "Easy refused: the campaign's own stands");
        m.StartCommand.Execute(null);
        Assert.True(s.Next.Difficulty == Difficulty.Normal, "NEXT as before");
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
            Assert.True(Opened(id, withSaves: false).Model.DifficultyVisibility == Visibility.Visible, $"{id}: offered");
        NothingLogged("the tutorial");
    }

    // ((Tutorial lessons) A campaign with lessons: no Career card and no "At the
    // start, commanders run"; the Theatre Commander card alone in its place and size, chosen; where the Career card was, THE LESSONS with every
    // title from the data and the line from their real count; NEXT hands on Theatre Commander with no preset handing bases to commanders. Every
    // other campaign as before. At every size: nothing cut, the column's one scroll unused, the list whole inside its panel, the card as tall as
    // the size test asks.
    public static void TheTutorialStartScreenListsTheLessons()
    {
        Start s = Opened("black_sea_1985_tutorial", withSaves: false);
        StartScreenViewModel m = s.Model;
        CampaignDefinition tutorial = Campaign("black_sea_1985_tutorial");
        int count = tutorial.lessons.steps.Count;
        Assert.True(m.LessonsOffered && m.LessonsVisibility == Visibility.Visible && m.CareerCardVisibility == Visibility.Collapsed && !m.CareerOffered, "the lessons, no Career card");
        m.Multiplayer.Command.Execute(null);
        Assert.True(m.SelectorVisibility == Visibility.Collapsed && m.SinglePlayer.On, "lessons are solo only");
        Assert.True(m.PresetVisibility == Visibility.Collapsed && m.Theatre.Selected && m.Mode == CampaignMode.TheatreCommander, "no commanders' preset, Theatre Commander chosen");
        Same(string.Join(" | ", m.Lessons.Select(l => $"{l.Number} {l.Title}")), string.Join(" | ", tutorial.lessons.steps.Select((l, i) => $"{i + 1:00} {l.title}")), "every title from the data");
        Same(m.LessonsLine, $"{StartScreenViewModel.CountWord(count)} short tasks, about an hour. Each opens only what it needs.", "the line from the real count");
        // ((Lessons 11 to 14) In words to twenty: "Fourteen short tasks".)
        Assert.True(StartScreenViewModel.CountWord(6) == "Six" && StartScreenViewModel.CountWord(12) == "Twelve" && StartScreenViewModel.CountWord(14) == "Fourteen"
                    && StartScreenViewModel.CountWord(21) == "21" && count == 14 && m.LessonsLine.StartsWith("Fourteen short tasks, about an hour."), "six, twelve, fourteen, 21");
        // (The heading, and the Theatre Commander card's sub line and three lines the
        // tutorial's, from the lesson data; the card on the left of the two places.)
        Same(m.ModesHeading, "Your first command", "the heading");
        Same(m.Theatre.Sub, "Command everything from the first day", "the card's sub line");
        Same(string.Join(" | ", m.Theatre.Lines), "Every ship, base and squadron of your side is yours. | The lessons open them to you one at a time. | After the last lesson the enemy wakes and the war is yours.",
             "the card's lines");
        Assert.True(m.TheatreColumn == 0, "the card in the left place");
        Assert.True(Source("UI", "Start", "StartScreen.xaml").Contains("<TextBlock Text=\"{Binding Number}\" FontFamily=\"Roboto Mono\"") , "the numbers in the mono figures");
        m.Career.Command.Execute(null);
        m.StartCommand.Execute(null);
        Assert.True(s.Next.Mode == CampaignMode.TheatreCommander && s.Next.Preset == CommandPreset.AllDirect, "NEXT: Theatre Commander, every base his own");
        foreach (string id in new[] { "east_asia_1985", "atlantic_1972_hold_the_gap" })
        {
            StartScreenViewModel other = Opened(id, withSaves: false).Model;
            Assert.True(!other.LessonsOffered && other.LessonsVisibility == Visibility.Collapsed && other.CareerCardVisibility == Visibility.Visible && other.Lessons.Count == 0, $"{id}: as before");
            Assert.True(other.TheatreColumn == 2 && other.ModesHeading == "How do you want to fight this war?" && other.Theatre.Lines[0] == "Every fleet, base and squadron is yours"
                        && other.Theatre.Sub == "the whole theatre from day one", $"{id}: the Theatre Commander card as before, on the right");
        }
        foreach ((double width, double height) in Pages)
        {
            Start t = Opened("black_sea_1985_tutorial", withSaves: false);
            StartScreenViewModel model = t.Model;
            model.Sized(width, height);
            (View view, FrameworkElement root) = Host("StartScreen.xaml", model, width, height);
            double time = 0;
            string at = $"the tutorial at {width:0} x {height:0}";
            Layout.Settle(view, root, ref time);
            Layout.Check(root, at);
            List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().ToList();
            Assert.True(scrolls.Count == 2 && scrolls[1].ScrollableHeight <= 0.5, $"{at}: a scroll a column, the cards' unused ({scrolls[1].ScrollableHeight:0})");
            List<Button> cards = Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is StartMode && Layout.Shown(b)).ToList();
            Assert.True(cards.Count == 1 && cards[0].DataContext == model.Theatre && cards[0].ActualHeight >= 199, $"{at}: Theatre Commander alone ({cards.Count}, {cards[0].ActualHeight:0} high)");
            Inside(cards[0], root, $"{at}: the card");
            Border panel = Layout.Descendants(root).OfType<Border>().First(b => b.Visibility == Visibility.Visible && Layout.Descendants(b).OfType<TextBlock>().Any(x => x.Text == "THE LESSONS"));
            Assert.True(Layout.Shown(panel) && Math.Abs(panel.ActualWidth - cards[0].ActualWidth) < 1 && Math.Abs(panel.ActualHeight - cards[0].ActualHeight) < 1,
                        $"{at}: the lessons where the Career card was, its size ({panel.ActualWidth:0} x {panel.ActualHeight:0})");
            Point left = panel.TranslatePoint(new Point(0, 0), root), card = cards[0].TranslatePoint(new Point(0, 0), root);
            Assert.True(left.X > card.X, $"{at}: the lessons on the right, the card on the left");
            Assert.True(Layout.Descendants(cards[0]).OfType<TextBlock>().Any(x => x.Text == model.Theatre.Lines[0] && Layout.Shown(x)), $"{at}: the card carries the tutorial's lines");
            foreach (StartLesson lesson in model.Lessons)
            {
                TextBlock title = Layout.Descendants(panel).OfType<TextBlock>().Single(x => x.Text == lesson.Title);
                Point top = title.TranslatePoint(new Point(0, 0), panel), foot = title.TranslatePoint(new Point(title.ActualWidth, title.ActualHeight), panel);
                Assert.True(Layout.Shown(title) && top.Y >= 0 && foot.Y <= panel.ActualHeight + 0.5 && foot.X <= panel.ActualWidth + 0.5, $"{at}: {lesson.Title} inside the panel");
                // ((Lessons 11 to 14: fourteen rows) Never shrunk below the game's own size, from 1280 x 720 up: the title drawn as tall as it is laid out.)
                if (width >= 1280 && height >= 720)
                    Assert.True(foot.Y - top.Y >= title.ActualHeight - 0.5, $"{at}: {lesson.Title} at full size ({foot.Y - top.Y:0.0} of {title.ActualHeight:0.0} high, panel {panel.ActualWidth:0} wide)");
            }
            // ((Lessons 11 to 14) Fourteen titles in two columns, 01-07 on the left, 08-14 on the right.)
            if (model.Lessons.Count > 8)
            {
                Assert.True(model.LessonsLeft.Count == 7 && model.LessonsRight.Count == 7 && model.LessonsLeft[0].Number == "01" && model.LessonsRight[0].Number == "08", $"{at}: two columns of seven");
                TextBlock first = Layout.Descendants(panel).OfType<TextBlock>().Single(x => x.Text == model.LessonsLeft[0].Title), eighth = Layout.Descendants(panel).OfType<TextBlock>().Single(x => x.Text == model.LessonsRight[0].Title);
                Assert.True(eighth.TranslatePoint(new Point(0, 0), panel).X > first.TranslatePoint(new Point(first.ActualWidth, 0), panel).X
                            && Math.Abs(eighth.TranslatePoint(new Point(0, 0), panel).Y - first.TranslatePoint(new Point(0, 0), panel).Y) < 1, $"{at}: 08 beside 01");
            }
            Assert.True(!Layout.Descendants(root).OfType<TextBlock>().Any(x => x.Text == "At the start, commanders run" && Layout.Shown(x)), $"{at}: no commanders' preset");
            NothingLogged(at);
            Directory.Delete(t.Store.Folder, true);
        }
        Directory.Delete(s.Store.Folder, true);
    }

    // Career's ladder: (five ranks) five rungs, the four-star rank on top down to the start's, each
    // rank in the navy's own words for the campaign's year: the US Navy's one-star a Rear Admiral (lower half) in 1972 and a Commodore in 1985;
    // the Soviet Navy's its own; the Captain at the foot, where he starts; each rung's flag the map's (CommandFlags), 58 each in a ladder of 290.
    // The Career's sixth, highest rank (Fleet Admiral, the Soviet Admiral Flota Sovetskogo Soyuza) is off the card and still the Career's.
    // (A3) The photograph's caption one line, "Captain, US Navy": no kind of command under it.
    public static void TheLadderIsTheCareersRealRanks()
    {
        foreach ((string id, string[] expected, string sixth) in new[]
                 {
                     ("east_asia_1985", new[] { "Admiral", "Vice Admiral", "Rear Admiral", "Commodore", "Captain" }, "Fleet Admiral"),
                     ("atlantic_1972_hold_the_gap", new[] { "Admiral", "Vice Admiral", "Rear Admiral", "Rear Admiral (lower half)", "Captain" }, "Fleet Admiral"),
                     ("atlantic_1972_red_storm_rising", new[] { "Admiral flota", "Admiral", "Vitse-admiral", "Kontr-admiral", "Kapitan 1-go ranga" }, "Admiral Flota Sovetskogo Soyuza"),
                     ("pacific_1985_red_tide", new[] { "Admiral flota", "Admiral", "Vitse-admiral", "Kontr-admiral", "Kapitan 1-go ranga" }, "Admiral Flota Sovetskogo Soyuza"),
                 })
        {
            CampaignDefinition d = Campaign(id);
            StartScreenViewModel m = Opened(id, withSaves: false).Model;
            SideDefinition side = d.PlayerSide(null);
            CommanderBook book = d.commanders ?? CommanderBook.Builtin;
            NavyDefinition navy = book.NavyOfNation(side.nations.First());
            // (The Career's top as Awards.Next works it out: its last rank with a promotion step.)
            int last = Math.Min(Awards.PromotionPoints.Length, Shipyards.RanksOf(d, side.id).Count) - 1;
            List<StartRung> rungs = m.Career.Rungs;
            // (The Career keeps its six steps: its top rank is still reachable, only the card leaves it off.)
            Assert.True(last == 5 && PlayerCommander.RankName(d, navy, side.id, last, d.start.Year) == sixth, $"{id}: the Career's six steps, {sixth} on top");
            Same(string.Join(" | ", rungs.Select(r => r.Rank)), string.Join(" | ", Enumerable.Range(0, PlayerCommander.AdmiralRank + 1).Reverse().Select(i => PlayerCommander.RankName(d, navy, side.id, i, d.start.Year))),
                 $"{id}: the ranks, the four-star on top");
            Same(string.Join(" | ", rungs.Select(r => r.Rank)), string.Join(" | ", expected), $"{id}: in {navy.name}'s words of {d.start.Year}");
            Assert.True(rungs.Count == 5 && rungs.Count(r => r.Start) == 1 && rungs.Last().Start && rungs.All(r => r.Rank != sixth), $"{id}: five rungs, the start at the foot, {sixth} off the card");
            Same(string.Join(" | ", rungs.Select(r => r.What)), "the theatre: every fleet and base | a fleet | a sea sector and its bases | a carrier or task group | "
                                                                 + "a few ships of your own navy · you start here", $"{id}: what each commands");
            Same(string.Join(" | ", rungs.Select(r => r.FlagTip)), "four-star flag | three-star flag | two-star flag | broad pennant | commissioning pennant", $"{id}: the map's flags");
            Assert.True(rungs.All(r => r.Outline != null && r.Stars != null), $"{id}: drawn");
            // (Five rungs of 58, the ladder 290.)
            Assert.True(rungs.All(r => r.Height == StartMode.RungHeight) && Math.Abs(rungs.Sum(r => r.Height) - StartMode.LadderHeight) < 0.01 && StartMode.RungHeight == 58,
                        $"{id}: the rungs' heights ({string.Join(", ", rungs.Select(r => r.Height))})");
            // (The fixer's round) The line in the rungs, from the top dot to the start's, turning orange from the dot above the start's; where
            // it lies is TheLadderLineEndsAtItsDots'.
            Assert.True(rungs[0].Top && rungs.Count(r => r.Top) == 1 && rungs[rungs.Count - 2].AboveStart && rungs.Count(r => r.AboveStart) == 1, $"{id}: the top and the turn's rungs");
            Same(string.Join(" ", rungs.Select(r => $"{(r.LineAboveVisibility == Visibility.Visible ? "|" : ".")}{(r.LineBelowVisibility == Visibility.Visible ? "|" : ".")}")),
                 ".| || || || |.", $"{id}: the line's halves in the rungs");
            Same(m.Career.PhotoRank, $"{expected.Last()}, {navy.name}", $"{id}: the photograph's rank and navy");
        }
        // (A3) No second line: the property and its binding gone, and the Career setup screen's first start chosen as at c3933555.
        Assert.True(typeof(StartMode).GetProperty("PhotoPost") == null && !Source("UI", "Start", "StartScreen.xaml").Contains("PhotoPost"), "the caption's second line gone");
        Assert.True(Source("UI", "Start", "CareerSetupViewModel.Orders.cs").Contains("ChooseStart(starts.FirstOrDefault()?.id);") && typeof(CareerStarts).GetMethod("Preselected") == null,
                    "the setup screen as before the branch");
        // (A Career of fewer steps shows fewer: a side with four ranks in campaign.json.)
        CampaignDefinition fewer = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        fewer.ranks["blue"] = fewer.ranks["blue"].Take(4).ToList();
        var start = new Start { Store = Opened(withSaves: false).Store };
        StartMode four = start.Open(fewer).Career;
        Same(string.Join(" | ", four.Rungs.Select(r => r.Rank)), "Vice Admiral | Rear Admiral | Commodore | Captain", "four steps");
        Assert.True(four.Rungs.All(r => r.Height == StartMode.RungHeight) && four.Rungs[0].Top && four.Rungs[2].AboveStart
                    && four.Rungs[0].LineAboveVisibility == Visibility.Collapsed && four.Rungs[3].LineBelowVisibility == Visibility.Collapsed, "four steps: 58 each");
        NothingLogged("the ladder");
    }

    // THEY REPORT TO YOU: (the card may then show other men than the started game has) drawn for the card
    // alone (StartScreenViewModel.CardCommanders): for every campaign in mod/dynamic_campaigns and each playable side, the side's first five
    // fleets in campaign.json's order, each with a commander of the fleet's navy, never two the same, each with his portrait; the same men
    // every time the screen opens; the fleet each runs; none, no panel. The game's own draw is untouched: the screen hands no seed on, and
    // drawing the card leaves Commanders' draw (its seed text and its staff) as it was.
    public static void TheyReportToYouAreDrawnForTheCard()
    {
        string folder = Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")));
        int shown = 0;
        foreach (string dir in Directory.GetDirectories(folder).Where(f => File.Exists(Path.Combine(f, "campaign.json"))))
        {
            string id = Path.GetFileName(dir);
            CampaignDefinition d = Campaign(id);
            foreach (SideDefinition side in d.PlayableSides())
            {
                var list = StartScreenViewModel.CardCommanders(d, side.id);
                List<FleetDefinition> fleets = d.FleetsOf(side.id).ToList();
                Assert.True(list.Count == Math.Min(StartScreenViewModel.MostAdmirals, fleets.Count), $"{id} {side.id}: a commander a fleet, five at most ({list.Count} of {fleets.Count})");
                Assert.True(list.Select(c => c.Fleet.id).SequenceEqual(fleets.Take(list.Count).Select(f => f.id)), $"{id} {side.id}: campaign.json's order");
                Assert.True(list.Select(c => c.Title).Distinct().Count() == list.Count && list.All(c => c.Title.Length > 4 && c.Portrait != null && File.Exists(c.Portrait)),
                            $"{id} {side.id}: none twice, each with his portrait ({string.Join(", ", list.Select(c => c.Title))})");
                Assert.True(StartScreenViewModel.CardCommanders(d, side.id).Select(c => c.Title + c.Portrait).SequenceEqual(list.Select(c => c.Title + c.Portrait)), $"{id} {side.id}: the same men every time");
            }
            SideDefinition player = d.PlayerSide(null);
            Start s = Opened(id, withSaves: false);
            StartScreenViewModel m = s.Model;
            var drawn = StartScreenViewModel.CardCommanders(d, player.id);
            Assert.True(m.Theatre.Admirals.Count == (d.bases.Count > 0 ? drawn.Count : 0) && m.Theatre.Admirals.Count <= 5, $"{id}: five at most ({m.Theatre.Admirals.Count})");
            Assert.True(m.Theatre.Admirals.Select(a => a.Title).SequenceEqual(drawn.Take(m.Theatre.Admirals.Count).Select(c => c.Title))
                        && m.Theatre.Admirals.Select(a => a.Post).SequenceEqual(drawn.Take(m.Theatre.Admirals.Count).Select(c => c.Fleet.name)), $"{id}: the card's commanders and their fleets");
            Assert.True(m.Theatre.Admirals.All(a => a.Portrait != null), $"{id}: each with his portrait");
            Assert.True(m.Theatre.AdmiralsVisibility == (m.Theatre.Admirals.Count > 0 ? Visibility.Visible : Visibility.Collapsed), $"{id}: none, no panel");
            shown += m.Theatre.Admirals.Count;
            if (d.bases.Count > 0)
            {
                Same(m.Theatre.TheatreLine, $"{PlayerCommander.RankName(d, (d.commanders ?? CommanderBook.Builtin).NavyOfNation(player.nations.First()), player.id, PlayerCommander.AdmiralRank, d.start.Year)} · "
                                            + $"{m.Facts[0].Value} fleet{(m.Facts[0].Value == "1" ? "" : "s")} · {m.Facts[1].Value} base{(m.Facts[1].Value == "1" ? "" : "s")} · {m.Facts[2].Value} front{(m.Facts[2].Value == "1" ? "" : "s")}",
                     $"{id}: the line, the boxes' figures");
                Assert.True(m.Theatre.TopFlag?.FlagTip == "four-star flag", $"{id}: under his four-star flag");
            }
            // (The game draws its own: no seed handed on, so CampaignSession draws one at random as before the branch.)
            m.Theatre.Command.Execute(null);
            m.StartCommand.Execute(null);
            Assert.True(s.Next.GroupSeed == 0, $"{id}: no seed from the start screen");
        }
        Assert.True(shown >= 10, $"commanders shown ({shown})");
        // (A side of seven fleets: five shown, campaign.json's first five.)
        CampaignDefinition seven = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        List<FleetDefinition> blue = seven.FleetsOf("blue").ToList();
        for (int i = 0; seven.FleetsOf("blue").Count() < 7; i++)
            seven.fleets.Add(new FleetDefinition { id = $"extra_{i}", name = $"Extra Fleet {i}", side = "blue", @base = blue[0].@base, navy = blue[0].navy });
        StartScreenViewModel many = new Start { Store = Opened(withSaves: false).Store }.Open(seven);
        Assert.True(many.Theatre.Admirals.Count == 5 && many.Theatre.Admirals.Select(a => a.Post).SequenceEqual(seven.FleetsOf("blue").Take(5).Select(f => f.name)),
                    $"seven fleets, five shown ({many.Theatre.Admirals.Count})");
        // (The card's draw leaves the game's alone: a game's commanders drawn with and without the card drawn first are the same men.)
        CampaignDefinition ea = Campaign("east_asia_1985");
        var game = new CampaignState { Definition = ea, PlayerSideId = "blue", GroupSeed = 4242 };
        NavyDefinition usn = (ea.commanders ?? CommanderBook.Builtin).NavyOfNation("US");
        string before = Commanders.Title(game, Commanders.Draw(game, new CommanderStaff(), "commanders/4242", usn, CommanderBook.ViceAdmiral, false, CommanderStatus.Active));
        StartScreenViewModel.CardCommanders(ea, "blue");
        Same(Commanders.Title(game, Commanders.Draw(game, new CommanderStaff(), "commanders/4242", usn, CommanderBook.ViceAdmiral, false, CommanderStatus.Active)), before, "the game's draw untouched by the card's");
        Assert.True(!Source("Core", "Sim", "Commanders.cs").Contains("start screen") && !Source("Core", "Data", "CommanderBook.cs").Contains("start screen"), "nothing of the start screen in the game's draw");
        NothingLogged("they report to you");
    }

    private readonly struct Box
    {
        public readonly double Left, Top, Right, Bottom;
        public Box(double left, double top, double right, double bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
        public double Width => Right - Left;
        public double Height => Bottom - Top;
    }

    // At 1920 x 1080: the cards keep their 562 row, the Difficulty row under them and above the commanders' row; every rung
    // whole inside the Career card's picture, the start's in orange; the line, the panel and its commanders inside the Theatre card's picture.
    // (DUMP set: each element's place printed.)
    public static void TheNewInsidesAsDrawn()
    {
        // ((Tutorial lessons) The tutorial no longer shows the Career card: its screen is TheTutorialStartScreenListsTheLessons'.)
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "east_asia_1985", "atlantic_1972_red_storm_rising", "pacific_1985_red_tide" })
            foreach (bool theatre in new[] { false, true })
            {
                Start s = Opened(id, withSaves: false);
                StartScreenViewModel m = s.Model;
                if (theatre)
                    m.Theatre.Command.Execute(null);
                m.Sized(1920, 1080);
                (View view, FrameworkElement root) = Host("StartScreen.xaml", m, 1920, 1080);
                double time = 0;
                Layout.Settle(view, root, ref time);
                string at = $"{id}, {(theatre ? "Theatre Commander" : "Career")}";
                Layout.Check(root, at);
                bool dump = Environment.GetEnvironmentVariable("DUMP") != null;
                Box Place(FrameworkElement e)
                {
                    Point a = e.TranslatePoint(new Point(0, 0), root), b = e.TranslatePoint(new Point(e.ActualWidth, e.ActualHeight), root);
                    var r = new Box(a.X, a.Y, b.X, b.Y);
                    if (dump)
                        Console.WriteLine($"    {at}: {e.GetType().Name} {(e as TextBlock)?.Text ?? e.Name} at {r.Left:0},{r.Top:0} {r.Width:0}x{r.Height:0}");
                    return r;
                }
                List<Button> cards = Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is StartMode).ToList();
                Box career = Place(cards[0]), theatreCard = Place((FrameworkElement)root.FindName("TheatreCard"));
                Assert.True(Math.Abs(career.Height - 562) < 1 && Math.Abs(theatreCard.Height - 562) < 1 && Math.Abs(career.Width - 610) < 1, $"{at}: the cards 610 x 562 ({career.Width:0} x {career.Height:0})");
                if (m.DifficultyOffered)
                {
                    TextBlock difficulty = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == "Difficulty" && Layout.Shown(t));
                    TextBlock commanders = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == "New to the campaign?");
                    Box row = Place(difficulty), strip = Place(commanders);
                    Assert.True(row.Top > career.Bottom && row.Bottom < strip.Top, $"{at}: Difficulty under the cards, over the commanders' row ({career.Bottom:0} < {row.Top:0} < {strip.Top:0})");
                    Place(Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == m.DifficultyLine && Layout.Shown(t)));
                }
                // Every word in the cards' pictures whole: no "…" (a trimmed text's own size is already the cut one, so each is
                // measured anew at its full width), a wrapped one inside its place: a rung's lines inside its rung, the photograph's caption on its
                // paper.
                foreach (Button card in cards)
                    foreach (TextBlock t in Layout.Descendants(card).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)
                                                                                                 && (t.DataContext is StartRung || t.DataContext is StartAdmiral || t.DataContext is StartMode)))
                    {
                        var whole = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight, FontFamily = t.FontFamily, TextWrapping = t.TextWrapping };
                        whole.Measure(new Size(t.TextWrapping == TextWrapping.NoWrap ? float.PositiveInfinity : t.ActualWidth, float.PositiveInfinity));
                        if (dump)
                            Console.WriteLine($"    {at}: \"{t.Text}\" needs {whole.DesiredSize.Width:0}x{whole.DesiredSize.Height:0}, has {t.ActualWidth:0}x{t.ActualHeight:0}");
                        Assert.True(whole.DesiredSize.Width <= t.ActualWidth + 0.5 && whole.DesiredSize.Height <= t.ActualHeight + 0.5,
                                    $"{at}: \"{t.Text}\" whole ({whole.DesiredSize.Width:0}x{whole.DesiredSize.Height:0} in {t.ActualWidth:0}x{t.ActualHeight:0})");
                        if (t.DataContext is StartRung rung && rung.Rank != null)
                        {
                            FrameworkElement place = t;
                            while (!(place is ContentPresenter) || place.DataContext != rung)
                                place = (FrameworkElement)VisualTreeHelper.GetParent(place);
                            Box inRung = Place(t), rungBox = Place(place);
                            Assert.True(inRung.Top >= rungBox.Top - 0.5 && inRung.Bottom <= rungBox.Bottom + 0.5, $"{at}: \"{t.Text}\" inside its rung ({inRung.Top:0}-{inRung.Bottom:0} in {rungBox.Top:0}-{rungBox.Bottom:0})");
                            Assert.True(inRung.Bottom <= Place(Layout.Descendants(cards[0]).OfType<TextBlock>().Single(n => n.Text == "CAREER - SINGLE PLAYER")).Top, $"{at}: \"{t.Text}\" above the card's name");
                        }
                    }
                StackPanel caption = (StackPanel)VisualTreeHelper.GetParent(Layout.Descendants(cards[0]).OfType<TextBlock>().First(t => t.Text == m.Career.PhotoRank));
                Assert.True(caption.ActualHeight <= ((Border)VisualTreeHelper.GetParent(caption)).ActualHeight - 16 + 0.5, $"{at}: the photograph's caption on its paper ({caption.ActualHeight:0})");
                // The ladder: every rung's rank whole, inside the Career card's picture, above its name.
                List<TextBlock> ranks = Layout.Descendants(cards[0]).OfType<TextBlock>().Where(t => m.Career.Rungs.Any(r => r.Rank == t.Text) && t.DataContext is StartRung).ToList();
                Assert.True(ranks.Count == m.Career.Rungs.Count, $"{at}: the rungs ({ranks.Count})");
                TextBlock name = Layout.Descendants(cards[0]).OfType<TextBlock>().Single(t => t.Text == "CAREER - SINGLE PLAYER");
                foreach (TextBlock rank in ranks)
                {
                    Box r = Place(rank);
                    Assert.True(r.Left >= career.Left && r.Right <= career.Right && r.Bottom <= Place(name).Top, $"{at}: {rank.Text} inside the picture");
                    Assert.True(rank.ActualWidth >= rank.DesiredSize.Width - 0.5, $"{at}: {rank.Text} whole");
                    bool start = ((StartRung)rank.DataContext).Start;
                    Assert.True(((SolidColorBrush)rank.Foreground).Color.G == (start ? 160 : 255) && rank.FontWeight == (start ? FontWeight.Bold : FontWeight.Normal), $"{at}: {rank.Text}'s ink");
                }
                // The Theatre card: the line whole, the panel and its commanders inside the picture.
                TextBlock line = Layout.Descendants(cards[1]).OfType<TextBlock>().Single(t => t.Text == m.Theatre.TheatreLine);
                Box lineBox = Place(line);
                Assert.True(lineBox.Left > theatreCard.Left && line.ActualWidth >= line.DesiredSize.Width - 0.5, $"{at}: the line whole");
                TextBlock head = Layout.Descendants(cards[1]).OfType<TextBlock>().Single(t => t.Text == "THEY REPORT TO YOU");
                List<TextBlock> titles = Layout.Descendants(cards[1]).OfType<TextBlock>().Where(t => t.DataContext is StartAdmiral && m.Theatre.Admirals.Any(a => a.Title == t.Text)).ToList();
                Assert.True(titles.Count == m.Theatre.Admirals.Count && titles.Count > 0, $"{at}: the commanders ({titles.Count})");
                Box theatreName = Place(Layout.Descendants(cards[1]).OfType<TextBlock>().Single(t => t.Text == "THEATRE COMMANDER"));
                foreach (TextBlock title in titles.Prepend(head))
                {
                    Box r = Place(title);
                    Assert.True(r.Left >= theatreCard.Left && r.Right <= theatreCard.Right && r.Bottom <= theatreName.Top, $"{at}: {title.Text} inside the picture");
                }
                // (A3) The caption one line on the paper: the rank and navy, nothing under it.
                Assert.True(caption.Children.Count == 2 && caption.Children.OfType<TextBlock>().Count() == 1, $"{at}: the caption's one line");
                // (The fixer's round) A Soviet ladder and caption whole: Red Storm Rising's and Red Tide's in the navy's words; (A2) five rungs,
                // Admiral flota on top.
                if (id == "atlantic_1972_red_storm_rising" || id == "pacific_1985_red_tide")
                {
                    Same(m.Career.PhotoRank, "Kapitan 1-go ranga, Soviet Navy", $"{at}: the Soviet caption");
                    Assert.True(ranks.Count == 5 && ranks.Any(t => t.Text == "Admiral flota") && ranks.Any(t => t.Text == "Kapitan 1-go ranga")
                                && ranks.All(t => t.Text != "Admiral Flota Sovetskogo Soyuza"), $"{at}: the Soviet ladder");
                }
                NothingLogged(at);
                Directory.Delete(s.Store.Folder, true);
            }
    }

    // (The fixer's round) The line joining the ladder's dots ends exactly at the top and bottom dots, also where the top rung's rank runs to two
    // lines (the Soviet "Admiral Flota Sovetskogo Soyuza") and the rung is taller than its share: its pieces follow one another without a gap,
    // from the top dot's middle to the start's. And Hold the Gap's "Rear Admiral (lower half)" on one line at 1920 x 1080.
    public static void TheLadderLineEndsAtItsDots()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "east_asia_1985", "atlantic_1972_red_storm_rising", "pacific_1985_red_tide" })
        {
            Start s = Opened(id, withSaves: false);
            StartScreenViewModel m = s.Model;
            m.Sized(1920, 1080);
            // ((A2) The five rungs' real names all fit one line now that the Soviet top rank is off the card: the case of a top rung taller than
            // its share kept by giving the Soviet ladders' top rung that two-line name.)
            bool soviet = id == "atlantic_1972_red_storm_rising" || id == "pacific_1985_red_tide";
            if (soviet)
                m.Career.Rungs[0].Rank = "Admiral Flota Sovetskogo Soyuza";
            (View view, FrameworkElement root) = Host("StartScreen.xaml", m, 1920, 1080);
            double time = 0;
            Layout.Settle(view, root, ref time);
            Layout.Check(root, id);
            Button card = Layout.Descendants(root).OfType<Button>().First(b => b.DataContext == m.Career);
            double Y(FrameworkElement e, double at) => e.TranslatePoint(new Point(0, (float)at), root).Y;
            double X(FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth / 2, 0), root).X;
            List<Ellipse> dots = Layout.Descendants(card).OfType<Ellipse>().Where(e => e.DataContext is StartRung).OrderBy(e => Y(e, 0)).ToList();
            Assert.True(dots.Count == m.Career.Rungs.Count && dots.Count >= 2, $"{id}: a dot a rung ({dots.Count})");
            List<double> middles = dots.Select(d => Y(d, d.ActualHeight / 2)).ToList();
            List<Rectangle> pieces = Layout.Descendants(card).OfType<Rectangle>().Where(r => r.DataContext is StartRung && Layout.Shown(r) && r.ActualHeight > 0)
                .OrderBy(r => Y(r, 0)).ToList();
            string Where() => $"dots at {string.Join(", ", middles.Select(v => v.ToString("0.0")))}; pieces {string.Join(", ", pieces.Select(p => $"{Y(p, 0):0.0}-{Y(p, p.ActualHeight):0.0}"))}";
            Assert.True(pieces.Count == 2 * (dots.Count - 1), $"{id}: two halves between each two dots ({Where()})");
            Assert.True(Math.Abs(Y(pieces[0], 0) - middles[0]) < 0.6, $"{id}: the line starts at the top dot, not above it ({Where()})");
            Assert.True(Math.Abs(Y(pieces.Last(), pieces.Last().ActualHeight) - middles.Last()) < 0.6, $"{id}: it ends at the start's dot ({Where()})");
            for (int i = 1; i < pieces.Count; i++)
                Assert.True(Math.Abs(Y(pieces[i], 0) - Y(pieces[i - 1], pieces[i - 1].ActualHeight)) < 0.6, $"{id}: no gap and no overlap between its pieces ({Where()})");
            for (int i = 0; i < dots.Count - 1; i++)
                Assert.True(Math.Abs(Y(pieces[2 * i], 0) - middles[i]) < 0.6 && Math.Abs(Y(pieces[2 * i + 1], pieces[2 * i + 1].ActualHeight) - middles[i + 1]) < 0.6, $"{id}: dot to dot ({Where()})");
            Assert.True(pieces.All(p => Math.Abs(X(p) - X(dots[0])) < 0.6) && dots.All(d => Math.Abs(X(d) - X(dots[0])) < 0.6), $"{id}: through the dots' middles");
            // Grey, turning to the palette's orange from the dot above the start's to the start's.
            Color orange = ((SolidColorBrush)card.FindResource("Brush.Chosen")).Color, grey = ((SolidColorBrush)card.FindResource("RungDot")).Color;
            Assert.True(pieces.Take(pieces.Count - 2).All(p => p.Fill is SolidColorBrush b && b.Color.Equals(grey)), $"{id}: grey down to the dot above the start's");
            Assert.True(pieces[pieces.Count - 2].Fill is LinearGradientBrush head && head.GradientStops[0].Color.Equals(grey) && head.EndPoint.Y > 1.5
                        && pieces.Last().Fill is LinearGradientBrush foot && foot.GradientStops[foot.GradientStops.Count - 1].Color.Equals(orange) && foot.StartPoint.Y < -0.5,
                        $"{id}: then one gradient to the orange over the last two halves");
            // (The case it is made for: the Soviet top rung taller than its share.)
            FrameworkElement top = (FrameworkElement)VisualTreeHelper.GetParent(dots[0]);
            if (soviet)
                Assert.True(top.ActualHeight > m.Career.Rungs[0].Height + 4, $"{id}: the top rung taller than its share ({top.ActualHeight:0} for {m.Career.Rungs[0].Height:0})");
            // Every rank on one line where it fits its column: Hold the Gap's "Rear Admiral (lower half)" (it needed exactly the 212 px it had).
            foreach (TextBlock rank in Layout.Descendants(card).OfType<TextBlock>().Where(t => t.DataContext is StartRung r && r.Rank == t.Text))
            {
                var line = new TextBlock { Text = rank.Text, FontSize = rank.FontSize, FontWeight = rank.FontWeight, FontFamily = rank.FontFamily };
                line.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                if (rank.Text == "Rear Admiral (lower half)" || line.DesiredSize.Width <= ((FrameworkElement)VisualTreeHelper.GetParent(rank)).ActualWidth)
                    Assert.True(rank.ActualHeight <= line.DesiredSize.Height + 0.5, $"{id}: \"{rank.Text}\" on one line ({rank.ActualWidth:0} x {rank.ActualHeight:0}, a line {line.DesiredSize.Width:0} x {line.DesiredSize.Height:0})");
            }
            NothingLogged(id);
            Directory.Delete(s.Store.Folder, true);
        }
    }

    // (A1: Difficulty joins the row below) At the smallest page (1280 x 720 at the 150 % UI scale: 853 x 480) the Difficulty
    // choice sits in the strip of "At the start, commanders run", its line whole there, and works: Hard chosen there is the campaign's; the
    // cards keep TheStartScreenFitsItsSizes' height. At 1920 x 1080 it is on its own row between the cards and that strip. Both modes (Career
    // hides the commanders' choice), the four campaigns that offer it. (DUMP set: the strip's pieces printed.)
    public static void TheDifficultyJoinsTheStripAtTheSmallestSize()
    {
        bool dump = Environment.GetEnvironmentVariable("DUMP") != null;
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
            foreach (bool theatre in new[] { true, false })
                foreach ((double width, double height) in new[] { (1280 / 1.5, 720 / 1.5), (1920.0, 1080.0) })
                {
                    Start s = Opened(id, withSaves: false);
                    StartScreenViewModel m = s.Model;
                    (theatre ? m.Theatre : m.Career).Command.Execute(null);
                    bool small = height < 500;
                    // (At the smallest size, first laid out with the row on its own as at a larger size: the cards' height it would give.)
                    double alone = 0;
                    if (small)
                    {
                        m.Sized(width, 1080);
                        (View first, FrameworkElement firstRoot) = Host("StartScreen.xaml", m, width, height);
                        double t0 = 0;
                        Layout.Settle(first, firstRoot, ref t0);
                        alone = Layout.Descendants(firstRoot).OfType<Button>().First(b => b.DataContext is StartMode).ActualHeight;
                    }
                    m.Sized(width, height);
                    (View view, FrameworkElement root) = Host("StartScreen.xaml", m, width, height);
                    double time = 0;
                    Layout.Settle(view, root, ref time);
                    string at = $"{id}, {(theatre ? "Theatre Commander" : "Career")} at {width:0} x {height:0}";
                    Layout.Check(root, at);
                    Box Place(FrameworkElement e)
                    {
                        Point a = e.TranslatePoint(new Point(0, 0), root), b = e.TranslatePoint(new Point(e.ActualWidth, e.ActualHeight), root);
                        if (dump)
                            Console.WriteLine($"    {at}: {e.GetType().Name} {(e as TextBlock)?.Text} at {a.X:0},{a.Y:0} {b.X - a.X:0}x{b.Y - a.Y:0}");
                        return new Box(a.X, a.Y, b.X, b.Y);
                    }
                    Assert.True(m.DifficultyInStrip == small, $"{at}: in the strip only at the smallest size ({m.DifficultyInStrip})");
                    List<TextBlock> labels = Layout.Descendants(root).OfType<TextBlock>().Where(t => t.Text == "Difficulty" && Layout.Shown(t)).ToList();
                    List<TextBlock> lines = Layout.Descendants(root).OfType<TextBlock>().Where(t => t.Text == m.DifficultyLine && Layout.Shown(t)).ToList();
                    Assert.True(labels.Count == 1 && lines.Count == 1, $"{at}: the choice shown once ({labels.Count}, {lines.Count})");
                    // The strip: the Border holding "New to the campaign?" (shown in both modes).
                    TextBlock newTo = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == "New to the campaign?");
                    FrameworkElement strip = newTo;
                    while (!(strip is Border))
                        strip = (FrameworkElement)VisualTreeHelper.GetParent(strip);
                    bool InStrip(DependencyObject e)
                    {
                        for (DependencyObject p = e; p != null; p = VisualTreeHelper.GetParent(p))
                            if (p == strip)
                                return true;
                        return false;
                    }
                    List<Button> cards = Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is StartMode).ToList();
                    Box card = Place(cards[0]), stripBox = Place(strip), label = Place(labels[0]), line = Place(lines[0]);
                    if (dump)
                        foreach (FrameworkElement e in Layout.Descendants(strip).OfType<FrameworkElement>().Where(e => Layout.Shown(e) && (e is TextBlock || e is ItemsControl)))
                            Place(e);
                    // The line whole: measured anew at the width it has, every word inside the page.
                    var whole = new TextBlock { Text = lines[0].Text, FontSize = lines[0].FontSize, FontFamily = lines[0].FontFamily, TextWrapping = TextWrapping.Wrap };
                    whole.Measure(new Size(lines[0].ActualWidth, float.PositiveInfinity));
                    Assert.True((!small || lines[0].TextTrimming == TextTrimming.None) && whole.DesiredSize.Width <= lines[0].ActualWidth + 0.5 && whole.DesiredSize.Height <= lines[0].ActualHeight + 0.5,
                                $"{at}: the line whole ({whole.DesiredSize.Width:0}x{whole.DesiredSize.Height:0} in {lines[0].ActualWidth:0}x{lines[0].ActualHeight:0})");
                    Inside(lines[0], root, $"{at}: the line");
                    Inside(labels[0], root, $"{at}: Difficulty");
                    if (small)
                    {
                        Assert.True(InStrip(labels[0]) && InStrip(lines[0]) && label.Top >= stripBox.Top && line.Bottom <= stripBox.Bottom + 0.5, $"{at}: in the commanders' strip");
                        // (The cards reach TheStartScreenFitsItsSizes' 199 in both modes, the strip and its gaps tighter there; taller than with
                        // the row on its own.)
                        if (dump)
                            Console.WriteLine($"    {at}: the cards {card.Height:0} high, {alone:0} with the row on its own");
                        Assert.True(card.Height >= 199 && card.Height > alone + 5, $"{at}: the cards 199 high at least, taller than with the row on its own ({card.Height:0}, {alone:0})");
                    }
                    else
                        Assert.True(!InStrip(labels[0]) && !InStrip(lines[0]) && label.Top > card.Bottom && line.Bottom < stripBox.Top, $"{at}: its own row between the cards and the strip");
                    // The strip's spacing: tighter only at the smallest size, the usual one (padding 4, 12 above) everywhere else.
                    var stripBorder = (Border)strip;
                    Assert.True(small ? stripBorder.Padding.Top == 0 && stripBorder.Margin.Top == 4 : stripBorder.Padding.Top == 4 && stripBorder.Margin.Top == 12,
                                $"{at}: the strip's spacing ({stripBorder.Padding.Top}, {stripBorder.Margin.Top})");
                    // It works where it is: Hard pressed there is the campaign's.
                    Button hard = Layout.Descendants(root).OfType<Button>().Single(b => b.DataContext is StartChoice c && c.Id == nameof(Difficulty.Hard) && Layout.Shown(b));
                    Assert.True(InStrip(hard) == small, $"{at}: Hard beside its label");
                    hard.Command.Execute(hard.CommandParameter);
                    view.Update(time += 0.1);
                    Assert.True(m.Difficulty == Difficulty.Hard && m.Difficulties.Single(d => d.On).Id == "Hard", $"{at}: Hard chosen");
                    m.StartCommand.Execute(null);
                    Assert.True(s.Next.Difficulty == Difficulty.Hard, $"{at}: and handed on");
                    NothingLogged(at);
                    Directory.Delete(s.Store.Folder, true);
                }
    }}
