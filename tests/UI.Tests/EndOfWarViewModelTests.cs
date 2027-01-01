using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Ending;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Report;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q4.4, the rule for every Q item) The end of the war's real view model (Ending/VictoryViewModel) over real endings of
// the real East Asia 1985 campaign, each brought about through the sim's own calls: terms won and lost, an armistice, a collapse either way, an
// overrun either way, a conquest either way, both rules; exact texts for each; the paper's words kept whole; the figures and the honours from
// real battles and awards, one input changed at a time; old saves' missing data; a page that can't be made; CONTINUE, close and reopen; idle
// ticks allocating nothing; laid out by the game's Noesis at the real sizes with the longest names; every binding typed, includes in; and the
// campaign screen's wiring read from its source.
internal static class EndOfWarViewModelTests
{
    public static void MultiplayerNoticeFailuresStayLocalAndBounded()
    {
        var notice = new ReportGate.Notice();
        foreach (ReportGate.Notice.Kind kind in Enum.GetValues(typeof(ReportGate.Notice.Kind)))
        {
            int calls = 0;
            bool Throw()
            {
                calls++;
                throw new InvalidOperationException("Unavailable read-only view");
            }
            for (int i = 0; i < 5; ++i)
                Assert.True(!notice.Open(kind, 4, Throw), "optional notice never becomes a map error");
            Assert.True(calls == 3 && notice.Waiting && notice.Type == kind && notice.Id == 4, "bounded view-specific failure");
            notice.Reset();
            Assert.True(notice.Open(kind, 4, () => true) && !notice.Waiting, "retry after recovery");
            for (int i = 0; i < 3; ++i) notice.Open(kind, 5, () => false);
            Assert.True(notice.Waiting && notice.Open(kind, 6, () => true), "different notice can display immediately");
        }
    }

    public static void MultiplayerEndOfWarPageOffersOnlyGuestActions()
    {
        var sim = NewSim(newRules: false);
        Conquest(sim, sim.State.PlayerSideId);
        sim.GuestView = true;
        int closed = 0, left = 0;
        var model = new VictoryViewModel(sim, new Pictures(), (award, side) => null, () => (1800, 960),
            () => closed++, endCampaign: () => left++);
        Assert.True(model.MainText == "CLOSE OUTCOME" && model.SecondText == "LEAVE CAMPAIGN" &&
            model.NoteTip.Contains("host") && !model.SecondTip.Contains("your last save"), "guest knows who keeps progress");
        model.MainCommand.Execute(null);
        Assert.True(closed == 1 && left == 0 && sim.State.Decided, "a local read cannot leave or change the war");
        model.SecondCommand.Execute(null);
        Assert.True(left == 1 && sim.State.Decided, "leave is separate from closing the outcome");
    }

    public static void MultiplayerPreparationIsPartOfTheReportAndEndingRetryLimit()
    {
        foreach (int? id in new int?[] { 17, null })
        {
            var gate = new ReportGate.Presentation();
            int calls = 0;
            bool Prepare()
            {
                calls++;
                throw new System.InvalidOperationException("Window setup failed");
            }
            for (int attempt = 0; attempt < 4; ++attempt)
            {
                try { gate.Present(id, Prepare, "retry"); }
                catch (System.InvalidOperationException) { }
            }
            Assert.True(calls == 3 && gate.Waiting && gate.Report == id, "bounded preparation attempts");
            gate.Reset();
            Assert.True(gate.Present(id, () => true, "retry") && !gate.Waiting, "manual retry installs the correct window");
        }
    }

    public static void MultiplayerAFailedEndingOrReportOffersRecoveryWithoutRetiringAnotherPaper()
    {
        var p = new ReportGate.Presentation();
        foreach (int? paper in new int?[] { 22, null })
        {
            Assert.True(p.Begin(paper), "first attempt");
            p.Failed("unavailable");
            Assert.True(p.Begin(paper) && !p.Waiting, "transient failure can retry");
            p.Reset();
            for (int i = 0; i < 3; ++i)
            {
                Assert.True(p.Begin(paper), "presentation before the retry limit");
                p.Failed("unavailable");
            }
            Assert.True(!p.Begin(paper) && p.Report == paper && p.Summary == "unavailable", "show fallback instead of looping");
            Assert.True(p.Begin(23) && !p.Waiting, "a different report cannot inherit the failure count");
            p.Reset();
        }
    }

    private sealed class Pictures : IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Papers;

        public ImageSource Paper()
        {
            Papers++;
            return _image;
        }

        public ImageSource Emblem(string navyId) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => null;
        public object KindIcon(char kind, bool ours) => null;
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static CampaignSim NewSim(bool newRules = true, CampaignDefinition definition = null)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition ?? Real, catalog, new StartOptions { NewRules = newRules }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Assert.True(sim.State.NewRules == newRules, $"(the rules: {sim.State.NewRules})");
        return sim;
    }

    private static string Enemy(CampaignState state) => WarEnding.EnemyOf(state, state.PlayerSideId);

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static VictoryViewModel Model(CampaignSim sim, Pictures pictures = null, Action close = null, (double, double)? size = null) =>
        new VictoryViewModel(sim, pictures ?? new Pictures(), (award, side) => null, () => size ?? (1800, 960), close ?? (() => { }));

    // ---- The endings, each through the sim's own calls ----

    private static void TermsWon(CampaignSim sim)
    {
        WarEnding.TestTalks(sim.State, 150, 20);
        WarEnding.Update(sim.State);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.OurTerms, "(our terms' paper up)");
        Assert.True(WarEnding.Accept(sim.State) == null, "(accepted)");
    }

    private static void TermsLost(CampaignSim sim)
    {
        WarEnding.TestTalks(sim.State, 20, 150);
        WarEnding.Update(sim.State);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.TheirTerms, "(their terms up)");
        Assert.True(WarEnding.Accept(sim.State) == null, "(accepted)");
    }

    private static void Armistice(CampaignSim sim)
    {
        WarEnding.TestTalks(sim.State, 24, 22);
        WarEnding.Update(sim.State);
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.Armistice, "(an armistice up)");
        Assert.True(WarEnding.Accept(sim.State) == null, "(accepted)");
    }

    private static void Collapse(CampaignSim sim, string fallen)
    {
        WarWill.TestSet(sim.State, fallen, 0);
        WarEnding.Thresholds(sim.State);
    }

    // Every objective of `winner` taken: Sim/Victory ends it. ((1.0.1 package 5: the conquest ending removed, since it is out of the
    // player's hands) Under the classic rules only; under the new rules the war as an older save ended by conquest loads it, its pages unchanged.)
    private static void Conquest(CampaignSim sim, string winner)
    {
        foreach (BaseDefinition b in Victory.Objectives(sim.State, winner))
            sim.State.BaseOwner[b.id] = winner;
        Victory.Check(sim.State);
        if (sim.State.NewRules)
        {
            Assert.True(!sim.State.Decided, "the new rules: every objective taken ends nothing");
            sim.State.Victor = winner;
            sim.State.VictoryAt = sim.State.Now;
            sim.State.EndedBy = WarEndKind.Conquest;
        }
    }

    private static void Ended(CampaignState state, string kind, WarEndKind how, string victor)
    {
        Assert.True(state.Decided && state.EndedBy == how && state.Victor == victor && !state.VictoryShown, $"(ended {kind}: {state.Decided} {state.EndedBy} {state.Victor})");
    }

    private static string Join(IEnumerable<string> lines) => string.Join("\n", lines);

    // ---- Each way the war ends: its exact words, the new rules ----

    public static void EachEndingSaysHowItEnded()
    {
        var ends = new (string Name, Action<CampaignSim> End, WarEndKind How, bool? Won, string Headline, string Deck, string Result, string Tone)[]
        {
            ("terms won", TermsWon, WarEndKind.Terms, true, "THE ENEMY YIELDS", "The enemy accepts our terms after 71 days of war", "MARGINAL VICTORY", "Good"),
            ("terms lost", TermsLost, WarEndKind.Terms, false, "TERMS ACCEPTED", "We accept the enemy's terms after 71 days of war", "MARGINAL DEFEAT", "Bad"),
            ("armistice", Armistice, WarEndKind.Armistice, null, "ARMISTICE", "Neither side could force the issue after 71 days of war", "DRAW", "Warn"),
            ("collapse won", s => Collapse(s, Enemy(s.State)), WarEndKind.Collapse, true, "THE ENEMY BREAKS", "The enemy can fight no more after 71 days of war", "DECISIVE VICTORY", "Good"),
            ("collapse lost", s => Collapse(s, s.State.PlayerSideId), WarEndKind.Collapse, false, "WAR LOST", "We can fight no more after 71 days of war", "DECISIVE DEFEAT", "Bad"),
            ("conquest won", s => Conquest(s, s.State.PlayerSideId), WarEndKind.Conquest, true, "VICTORY", "Every objective taken after 71 days of war", "DECISIVE VICTORY", "Good"),
            ("conquest lost", s => Conquest(s, Enemy(s.State)), WarEndKind.Conquest, false, "DEFEAT", "The enemy takes every objective after 71 days of war", "DECISIVE DEFEAT", "Bad"),
        };
        foreach (var end in ends)
        {
            CampaignSim sim = NewSim();
            CampaignState state = sim.State;
            string us = state.PlayerSideId, them = Enemy(state);
            state.Now = state.Now.AddDays(70);
            end.End(sim);
            Ended(state, end.Name, end.How, end.Won == null ? null : end.Won.Value ? us : them);
            var pictures = new Pictures();
            VictoryViewModel model = Model(sim, pictures);
            Assert.True(model.Headline == end.Headline, $"{end.Name}: headline {model.Headline}");
            Assert.True(model.Deck == end.Deck, $"{end.Name}: deck {model.Deck}");
            Assert.True(model.Heading == end.Result && model.Tone == end.Tone, $"{end.Name}: result {model.Heading} {model.Tone}");
            Assert.True(model.Masthead == $"THE PACIFIC STARS AND STRIPES · {state.VictoryAt.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant()}", model.Masthead);
            Assert.True(model.ResultLine == $"71 days · war will {WarWill.Shown(WarWill.Of(state, us))} / {WarWill.Shown(WarWill.Of(state, them))}", model.ResultLine);
            Assert.True(!model.Failed && pictures.Papers == 1 && model.PaperBrush != null, $"{end.Name}: the paper ({pictures.Papers})");

            // The paper's own words, none lost nor added: the lead its first section, the columns the others, its closing, its sender.
            Briefing paper = WarPapers.End(state);
            var sections = paper.Sections;
            Assert.True(sections.Count == 5 && sections[0].Title == "HOW IT ENDED", $"(the paper's sections: {sections.Count})");
            Assert.True(Join(model.Lead) == Join(sections[0].Lines.Select(WarEndPage.Minus)), $"{end.Name}: the lead {Join(model.Lead)}");
            Assert.True(Join(model.Left.Concat(model.Right).Select(b => b.Title)) == Join(sections.Skip(1).Select(s => s.Title)), "the sections in order");
            Assert.True(Join(model.Left.Concat(model.Right).SelectMany(b => b.Lines)) == Join(sections.Skip(1).SelectMany(s => s.Lines).Select(WarEndPage.Minus)), "their lines whole");
            Assert.True(model.Closing == paper.Closing && model.Signed == "CNO WASHINGTON DC" && model.ClosingVisibility == Visibility.Visible, $"{model.Closing} {model.Signed}");

            Assert.True(model.ChartVisibility == Visibility.Visible && model.ObjectivesVisibility == Visibility.Collapsed, "the chart, not the objectives");
            Assert.True(model.OurLine != null && model.TheirLine != null && model.TalksLine != null, "the chart's three lines");
            Assert.True(model.TalksCaption == $"TALKS AT {WarWill.Rules(state).talksAt:0}" && model.LastDay == "DAY 71", $"{model.TalksCaption} {model.LastDay}");
            Assert.True(model.Note == "The war is over. Carry on in its aftermath, or end the campaign here." && model.NoteTip.StartsWith("Continue: this page closes and the campaign goes on as a sandbox, the war will frozen and the result kept. End:"), model.NoteTip);
            NothingLogged(end.Name);
        }
    }

    // ---- Overrun on land, through the land war itself: the cells taken, FrontOutcomes.EndsTheWar. Hold the Gap (blue played): Moscow taken, continental Europe lost. ----

    private static CampaignSim Atlantic(string side)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("atlantic_1972_hold_the_gap"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(definition.start.Year);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true, PlayerSideId = side }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Assert.True(sim.State.PlayerSideId == side, $"(the side: {sim.State.PlayerSideId})");
        return sim;
    }

    private static void Take(CampaignSim sim, Func<LandCell, bool> which, string side)
    {
        foreach (LandCell cell in sim.Fronts.Map.Cells.Where(which))
            sim.Fronts.SetOwner(cell, side);
        sim.State.Fronts.Divisions.RemoveAll(d => sim.Fronts.OwnerOf(sim.Fronts.Map.Cell(d.CellId)) != d.SideId);
    }

    public static void OverrunEndingsComeFromTheLandWar()
    {
        foreach (bool won in new[] { false, true })
        {
            string loser = won ? "red" : "blue", winner = won ? "blue" : "red";
            CampaignSim sim = Atlantic("blue");
            CampaignState state = sim.State;
            state.Now = state.Now.AddDays(70);
            LandEndDefinition end = sim.FrontOutcomes.Ends.First(e => e.loser == loser);
            if (loser == "blue")
            {
                var countries = new HashSet<string>(end.countries);
                Take(sim, c => countries.Contains(c.Country) && sim.Fronts.PieceSize[c.Index] >= end.minPieceCells, "red");
            }
            else
                Take(sim, c => c.Country == end.country, "blue");
            Assert.True(!state.Decided, "(not yet)");
            sim.FrontOutcomes.EndsTheWar();
            Ended(state, $"overrun of {loser}", WarEndKind.Overrun, winner);
            VictoryViewModel model = Model(sim);
            Assert.True(model.Headline == (won ? "VICTORY ON LAND" : "OVERRUN"), model.Headline);
            Assert.True(model.Deck == (won ? "The enemy is overrun on land after 71 days of war" : "We are overrun on land after 71 days of war"), model.Deck);
            Assert.True(model.Heading == (won ? "DECISIVE VICTORY" : "DECISIVE DEFEAT") && model.Tone == (won ? "Good" : "Bad"), $"{model.Heading} {model.Tone}");
            Assert.True(state.OverrunWhat == end.name && Join(model.Lead).Contains($"{end.name}."), Join(model.Lead));
            Assert.True(model.Masthead.StartsWith("STARS AND STRIPES · "), model.Masthead);
            lock (DynamicCampaignMod.Plugin.Problems)
                DynamicCampaignMod.Plugin.Problems.Clear();
        }
    }

    // The war will chart: each side's own line, one input at a time.
    public static void TheChartDrawsEachSidesLine()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        state.Now = state.Now.AddHours(30);
        TermsWon(sim);
        double scale = WarWill.Scale(state);
        string Data(string side) => VictoryList.LineData(WarWillView.Hourly(state, side), VictoryViewModel.ChartWidth, VictoryViewModel.ChartHeight, scale);
        VictoryViewModel model = Model(sim);
        Assert.True(model.OurLineData == Data(us) && model.TheirLineData == Data(them) && Data(us) != Data(them), "each side's line");
        string ours = model.OurLineData, theirs = model.TheirLineData;
        state.WarWill.Hourly[them] = Enumerable.Repeat(77.0, 30).ToList();
        model = Model(sim);
        Assert.True(model.TheirLineData == Data(them) && model.TheirLineData != theirs && model.OurLineData == ours, "their hours: their line alone");
        theirs = model.TheirLineData;
        state.WarWill.Hourly[us] = Enumerable.Repeat(33.0, 30).ToList();
        model = Model(sim);
        Assert.True(model.OurLineData == Data(us) && model.OurLineData != ours && model.TheirLineData == theirs, "our hours: our line alone");
    }

    // One day of war reads "1 day", the war's last day counted as the paper counts it.
    public static void ADayOfWarIsOneDay()
    {
        CampaignSim sim = NewSim();
        TermsWon(sim);
        VictoryViewModel model = Model(sim);
        Assert.True(model.Deck == "The enemy accepts our terms after 1 day of war" && model.ResultLine.StartsWith("1 day · war will ") && model.LastDay == "DAY 1", $"{model.Deck}; {model.ResultLine}");
    }

    // ---- The classic rules: story, objectives held in the chart's place, the figures ----

    public static void TheClassicEndingsKeepEverythingTheyShowed()
    {
        foreach (bool won in new[] { true, false })
        {
            CampaignSim sim = NewSim(newRules: false);
            CampaignState state = sim.State;
            string us = state.PlayerSideId, them = Enemy(state);
            state.Now = state.Now.AddDays(12);
            state.War.Battles = 7;
            state.War.Won = 4;
            state.War.Lost = 2;
            state.War.Strikes = 9;
            state.War.OurLosses = 21;
            state.War.TheirLosses = 34;
            Conquest(sim, won ? us : them);
            Ended(state, "classic", WarEndKind.Conquest, won ? us : them);
            VictoryViewModel model = Model(sim);
            var (held, needed) = Victory.Progress(state, us);
            Assert.True(model.Headline == (won ? "VICTORY" : "DEFEAT") && model.Heading == model.Headline && model.Tone == (won ? "Good" : "Bad"), $"{model.Headline} {model.Tone}");
            Assert.True(model.Deck == (won ? "Every objective taken after 12 days of war" : "The enemy takes every objective after 12 days of war"), model.Deck);
            Assert.True(model.ResultLine == $"12 days · objectives {held} of {needed}", model.ResultLine);
            // The story: the campaign's own words.
            Assert.True(Join(model.Lead) == state.Definition.Text(won ? "endingWon" : "endingLost", "?"), Join(model.Lead));
            // The figures, every line of the old panel.
            Assert.True(Join(model.Left.Concat(model.Right).SelectMany(b => b.Lines)) == Join(new[]
                {
                    $"Ended {TimeText.Dated(state.VictoryAt)}, after 12 days of war.", "Battles: 7 (4 won, 2 lost).", "Air strikes on bases: 9 (ours and the enemy's).",
                    "Losses in battles and air strikes: 21 of ours, 34 of theirs (ships and aircraft).", $"Bases held: {held} of the {needed} that count.", $"Renown: {state.RenownOf(us)}.",
                }), Join(model.Left.Concat(model.Right).SelectMany(b => b.Lines)));
            Assert.True(model.ObjectivesVisibility == Visibility.Visible && model.ChartVisibility == Visibility.Collapsed && model.ObjectivesText == $"{held} of {needed}", model.ObjectivesText);
            Assert.True(model.HeldWidth.Value == held && model.RestWidth.Value == needed - held, $"the bar {model.HeldWidth.Value} {model.RestWidth.Value}");
            Assert.True(model.OurLine == null && model.TheirLine == null, "no chart");
            Assert.True(model.ClosingVisibility == Visibility.Collapsed, "no closing");
            Assert.True(model.Note == "The war is over. Carry on in its aftermath, or end the campaign here." && model.NoteTip == "Continue: this page closes and the campaign goes on. End: back to the main menu, your last save kept.", model.NoteTip);
            NothingLogged("classic");
        }
    }

    // ---- The figures and the honours: real battles and awards, one input at a time ----

    private static (TaskForce Group, Hull Ship) Warship(CampaignSim sim, string side, HashSet<Hull> used)
    {
        foreach (TaskForce group in sim.State.TaskForces.Where(t => t.SideId == side && t.Convoy == null))
            foreach (Hull hull in group.Ships)
                if (sim.Catalog.Ship(hull.UnitIni) is ShipSpec && used.Add(hull))
                    return (group, hull);
        throw new Exception($"(no warship left of {side})");
    }

    private static void Duel(CampaignSim sim, TaskForce ourGroup, Hull our, TaskForce theirGroup, Hull their, bool oursLost, bool theirsLost)
    {
        CampaignState state = sim.State;
        var plan = new BattlePlan { Engagement = new Engagement { Id = state.NextId(), Point = ourGroup.Position, At = state.Now, PlayerSideId = state.PlayerSideId, EnemySideId = Enemy(state) } };
        plan.Units.Add(new BattleUnit { Tag = $"o{our.Id}", SideId = state.PlayerSideId, Nation = our.Nation, UnitIni = our.UnitIni, Kind = BattleUnitKind.Ship, Hull = our,
                                        TaskForce = ourGroup, GroupName = ourGroup.Name, GroupId = ourGroup.Id, Position = ourGroup.Position });
        plan.Units.Add(new BattleUnit { Tag = $"e{their.Id}", SideId = Enemy(state), Nation = their.Nation, UnitIni = their.UnitIni, Kind = BattleUnitKind.Ship, Hull = their,
                                        TaskForce = theirGroup, GroupName = theirGroup.Name, GroupId = theirGroup.Id, Position = theirGroup.Position });
        var destroyed = new HashSet<string>();
        if (oursLost)
            destroyed.Add($"o{our.Id}");
        if (theirsLost)
            destroyed.Add($"e{their.Id}");
        sim.Battles.Apply(plan, destroyed, 1, new Dictionary<string, Dictionary<string, int>> { [$"o{our.Id}"] = new Dictionary<string, int> { ["usn_rgm-84a"] = 4 } });
    }

    private static List<EndTile> Figures(CampaignSim sim) => Model(sim).Tiles;

    public static void TheFiguresAreTheCampaignsOwn()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        var used = new HashSet<Hull>();
        TermsWon(sim);
        // No battle yet: zeros, no unit, and the sub lines as honest as that.
        List<EndTile> tiles = Figures(sim);
        Assert.True(Join(tiles.Select(t => t.Key)) == "KILLED\nLOST\nWEAPONS\nTOP UNIT", Join(tiles.Select(t => t.Key)));
        Assert.True(tiles[0].Value == "0 ships" && tiles[0].Sub == "0 aircraft" && tiles[1].Value == "0 ships" && tiles[2].Value == "0" && tiles[2].Sub == "fired"
                    && tiles[3].Value == "None" && tiles[3].Sub == "no kills credited", Join(tiles.Select(t => $"{t.Value}/{t.Sub}")));

        // A ship of theirs sunk by ours: KILLED and WEAPONS and TOP UNIT move, LOST doesn't.
        var (ourGroup, our) = Warship(sim, us, used);
        var (theirGroup, their) = Warship(sim, them, used);
        Duel(sim, ourGroup, our, theirGroup, their, oursLost: false, theirsLost: true);
        tiles = Figures(sim);
        Assert.True(tiles[0].Value == "1 ship" && tiles[1].Value == "0 ships", $"{tiles[0].Value} {tiles[1].Value}");
        Assert.True(tiles[2].Value == "4", $"weapons {tiles[2].Value}");
        var top = Recaps.TopUnit(state);
        Assert.True(top != null && tiles[3].Value == top.Value.Name && tiles[3].Sub == "1 kill" && tiles[3].Value.Contains(our.Name), $"top {tiles[3].Value} {tiles[3].Sub}");

        // One of ours lost: LOST alone moves.
        var (secondGroup, second) = Warship(sim, us, used);
        var (thirdGroup, third) = Warship(sim, them, used);
        string weapons = tiles[2].Value;
        Duel(sim, secondGroup, second, thirdGroup, third, oursLost: true, theirsLost: false);
        tiles = Figures(sim);
        Assert.True(tiles[0].Value == "1 ship" && tiles[1].Value == "1 ship", $"{tiles[0].Value} {tiles[1].Value}");

        // The page agrees with the paper beside it: the paper counts from the log, the tiles from the recap.
        CampaignLog log = state.Log;
        int Of(List<LogEntry> entries, params RecapKind[] kinds) => entries.Where(e => kinds.Contains(e.Kind)).Sum(e => e.Count);
        VictoryViewModel model = Model(sim);
        string figures = Join(model.Right.First(b => b.Title == "THE WAR IN FIGURES").Lines);
        Assert.True(figures.Contains($"Our losses: {Of(log.Losses, RecapKind.Ship, RecapKind.Submarine)} ships and submarines") && Of(log.Losses, RecapKind.Ship, RecapKind.Submarine) == 1
                    && figures.Contains($"as our reports had them: {Of(log.Kills, RecapKind.Ship, RecapKind.Submarine)} ships and submarines") && Of(log.Kills, RecapKind.Ship, RecapKind.Submarine) == 1, figures);

        // The tips carry the full lists; the kills' ships by class (whatever the fog showed), their aircraft "as our
        // reports had them"; the (i) how it is counted.
        Recaps.Lines lines = Recaps.Text(state);
        Assert.True(model.Tiles[0].Tip == $"Enemy destroyed, ships by class, the rest as our reports had them: 1\n{Recaps.ByKind(log.Kills)}" && model.Tiles[0].Tip.Contains("Ships 1:"), model.Tiles[0].Tip);
        Assert.True(model.Tiles[1].Tip == $"Our losses: 1\n{Recaps.ByKind(log.Losses)}" && model.Tiles[1].Tip.Contains("Ships 1:"), model.Tiles[1].Tip);
        Assert.True(model.Tiles[2].Tip == $"{lines.WeaponsTitle}\n{lines.Weapons}" && model.Tiles[3].Tip == $"{lines.TopTitle}\n{lines.Top}" && model.RecapTip == lines.Note, model.Tiles[2].Tip);
        NothingLogged("figures");
    }

    // Losses outside a battle: in the log, never in the recap. The tile says what the paper beside it says.
    public static void LossesOutsideABattleCountAsOnThePaper()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var (group, hull) = Warship(sim, us, new HashSet<Hull>());
        CampaignLogs.ShipLost(state, sim.Catalog, group, hull, "Trapped in port", "Sasebo");
        Squadron squadron = state.Squadrons.First(q => q.SideId == us && q.Airframes.Count >= 2 && !string.IsNullOrEmpty(q.Name));
        var flight = new Flight
        {
            Id = state.NextId(), Name = "Ripper 1", SideId = us, Nation = squadron.Nation, SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni,
            Position = state.Position(state.Base(squadron.BaseId)), SpeedKnots = 400, MaxFuelNm = 1500, FuelNm = 0,
        };
        CampaignLogs.AircraftLost(state, sim.Catalog, flight, 3, "Out of fuel");
        Assert.True(state.Recap.LossesOf(RecapKind.Ship) == 0 && state.Recap.LossesOf(RecapKind.Aircraft) == 0, "(no battle: none in the recap)");
        TermsWon(sim);
        VictoryViewModel model = Model(sim);
        string paper = Join(model.Right.First(b => b.Title == "THE WAR IN FIGURES").Lines);
        Assert.True(paper.Contains("Our losses: 1 ships and submarines, 3 aircraft."), paper);
        Assert.True(model.Tiles[1].Value == "1 ship" && model.Tiles[1].Sub == "3 aircraft", $"the tile {model.Tiles[1].Value} / {model.Tiles[1].Sub}");
        Assert.True(model.Tiles[1].Tip.StartsWith("Our losses: 4\n") && model.Tiles[1].Tip.Contains("Ships 1:") && model.Tiles[1].Tip.Contains("Aircraft 3:"), model.Tiles[1].Tip);

        // A squadron lost with its base too.
        int airframes = squadron.Airframes.Count;
        CampaignLogs.SquadronLost(state, sim.Catalog, squadron, "Lost with its base", "Sasebo");
        model = Model(sim);
        paper = Join(model.Right.First(b => b.Title == "THE WAR IN FIGURES").Lines);
        Assert.True(paper.Contains($"Our losses: 1 ships and submarines, {3 + airframes} aircraft.") && model.Tiles[1].Sub == $"{3 + airframes} aircraft", $"{paper}; {model.Tiles[1].Sub}");
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
    }

    public static void TheFiguresCountSubmarinesAircraftAndDefences()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TermsWon(sim);
        CampaignRecap.Add(state.Recap.Kills, CampaignRecap.Key(RecapKind.Ship, "Krivak I"), 1200);
        CampaignRecap.Add(state.Recap.Kills, CampaignRecap.Key(RecapKind.Submarine, "Victor III"), 34);
        CampaignRecap.Add(state.Recap.Kills, CampaignRecap.Key(RecapKind.Aircraft, "Su-24"), 2112);
        CampaignRecap.Add(state.Recap.Kills, CampaignRecap.Key(RecapKind.Land, "SA-5"), 3);
        CampaignRecap.Add(state.Recap.Losses, CampaignRecap.Key(RecapKind.Aircraft, "F-14A"), 1);
        CampaignRecap.Add(state.Recap.Weapons, "AIM-54C", 4120);
        // (No log entry: an older save's, the recap's figures and lists.)
        Assert.True(state.Log.Kills.Count == 0, "(an empty log)");
        List<EndTile> tiles = Figures(sim);
        Assert.True(tiles[0].Tip.StartsWith("Enemy destroyed, ships by class, the rest as our reports had them: 3,349\n") && tiles[0].Tip.Contains(Recaps.Text(state).Killed), tiles[0].Tip);
        Assert.True(tiles[0].Value == "1,234 ships" && tiles[0].Sub == "2,112 aircraft · 3 ashore", $"{tiles[0].Value} / {tiles[0].Sub}");
        Assert.True(tiles[1].Value == "0 ships" && tiles[1].Sub == "1 aircraft", $"{tiles[1].Value} / {tiles[1].Sub}");
        Assert.True(tiles[2].Value == "4,120", tiles[2].Value);
    }

    public static void TheHonoursAreHisAwards()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TermsWon(sim);
        VictoryViewModel none = Model(sim);
        Assert.True(none.Ribbons.Count == 0 && none.HonoursVisibility == Visibility.Collapsed && none.NoHonoursVisibility == Visibility.Visible, "no awards: the one line");
        AwardBook book = Awards.Book(state);
        Awards.Give(state, AwardBook.Ids.NavyCross, "for the Battle of Tsushima", "Tsushima", 0);
        Awards.Give(state, AwardBook.Ids.CombatAction, "for his first action", "Tsushima", 0);
        Awards.Give(state, AwardBook.Ids.CombatAction, "for his second action", "Okinawa", 0);
        var art = new List<(string Ribbon, int Side)>();
        var image = new BitmapImage();
        var model = new VictoryViewModel(sim, new Pictures(), (award, side) => { art.Add((award.ribbon, side)); return award.id == AwardBook.Ids.NavyCross ? image : null; }, () => (1800, 960), () => { });
        var rack = Awards.Rack(state);
        Assert.True(model.Ribbons.Count == 2 && rack.Count == 2 && model.HonoursVisibility == Visibility.Visible && model.NoHonoursVisibility == Visibility.Collapsed, $"{model.Ribbons.Count} ribbons");
        Assert.True(art.Count == 2 && art.All(a => a.Side == 120) && art[0].Ribbon == rack[0].Definition.ribbon, $"the game's ribbons asked at twice their width: {art.Count}");
        // The game's picture where it is read; its stripes where not; the count beside a ribbon held twice.
        RibbonModel cross = model.Ribbons[0], action = model.Ribbons[1];
        Assert.True(cross.Picture == image && cross.PictureVisibility == Visibility.Visible && cross.StripesVisibility == Visibility.Collapsed && cross.Width == 60 && cross.Height == 15, "the Navy Cross's art");
        Assert.True(action.Picture == null && action.StripesVisibility == Visibility.Visible && action.Stripes.Count > 0 && action.Count == "x2" && action.CountVisibility == Visibility.Visible, $"the ribbon held twice: {action.Count}");
        Award first = rack[0].Latest;
        Assert.True(cross.ToolTip == $"{first.Name}\n{first.Deed}", cross.ToolTip);
        Assert.True(model.HonourNames == $"{rack[0].Latest.Name} · {rack[1].Latest.Name} x2", model.HonourNames);
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
    }

    // ---- Older saves, a page that can't be made ----

    public static void AnOlderSavesEndingShows()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.Side("blue").newspaper = null;
        CampaignSim sim = NewSim(definition: definition);
        CampaignState state = sim.State;
        TermsWon(sim);
        state.Log = null;
        state.Recap = null;
        state.Service = null;
        state.WarWill.Hourly.Clear();
        state.WarWill.Starts.Clear();
        state.WarWill.Changes.Clear();
        VictoryViewModel model = Model(sim);
        Assert.True(!model.Failed && model.Masthead.StartsWith("SPECIAL EDITION · "), model.Masthead);
        Assert.True(model.Tiles[0].Value == "0 ships" && model.Tiles[3].Value == "None" && model.NoHonoursVisibility == Visibility.Visible, model.Tiles[0].Value);
        Assert.True(model.OurLine != null, "the chart from what the save keeps");
        Assert.True(Join(model.Right[0].Lines).Contains("Our losses: 0 ships and submarines, 0 aircraft."), Join(model.Right[0].Lines));
        NothingLogged("an older save");

        // A classic save too.
        CampaignSim classic = NewSim(newRules: false, definition: definition);
        Conquest(classic, classic.State.PlayerSideId);
        classic.State.Log = null;
        classic.State.Recap = null;
        classic.State.Service = null;
        Assert.True(!Model(classic).Failed, "the classic older save");
        NothingLogged("a classic older save");
    }

    public static void APageThatCantBeMadeSaysSo()
    {
        CampaignSim sim = NewSim();
        TermsWon(sim);
        sim.State.WarWill.Changes.Add(null);
        int closed = 0;
        VictoryViewModel model = Model(sim, close: () => closed++);
        Assert.True(model.Failed && Join(model.Lead) == "THE WAR IS OVER - MARGINAL VICTORY. (The page could not be laid out.)" && model.Heading == "MARGINAL VICTORY" && model.Tone == "Good", Join(model.Lead));
        Assert.True(model.Tiles.Count == 0 && model.FiguresVisibility == Visibility.Collapsed && model.ChartVisibility == Visibility.Collapsed && model.ObjectivesVisibility == Visibility.Collapsed, "no figures");
        model.MainCommand.Execute(null);
        Assert.True(closed == 1, "CONTINUE still closes it");
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 1 && DynamicCampaignMod.Plugin.Problems[0].Contains("End of the war not laid out"), string.Join(" | ", DynamicCampaignMod.Plugin.Problems));
            DynamicCampaignMod.Plugin.Problems.Clear();
        }
    }

    // The chart and the honours fail as the page would: the result still shown, nothing lost (VictoryShown is set before the page is made).
    public static void AChartOrAnAwardThatCantBeMadeLosesNothing()
    {
        foreach (bool chart in new[] { true, false })
        {
            CampaignSim sim = NewSim();
            TermsWon(sim);
            if (chart)
                sim.State.WarWill.Hourly[sim.State.PlayerSideId] = null;
            else
                sim.State.Service.Awards.Add(null);
            VictoryViewModel model = Model(sim);
            Assert.True(model.Failed && Join(model.Lead).EndsWith(WarEndPage.CouldNotLayOut) && model.Heading == "MARGINAL VICTORY", $"chart {chart}: {Join(model.Lead)}");
            Assert.True(model.ChartVisibility == Visibility.Collapsed && model.OurLine == null && model.Ribbons.Count == 0 && model.NoHonoursVisibility == Visibility.Visible && model.MainCommand != null, $"chart {chart}: left over");
            lock (DynamicCampaignMod.Plugin.Problems)
            {
                Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 1 && DynamicCampaignMod.Plugin.Problems[0].Contains("End of the war not laid out"), string.Join(" | ", DynamicCampaignMod.Plugin.Problems));
                DynamicCampaignMod.Plugin.Problems.Clear();
            }
        }
    }

    // The report of the battle that ended the war first, with no lock: held behind a window, the page waits; the window closed, the report comes, then the page.
    public static void TheReportThatEndedTheWarComesFirst()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        var used = new HashSet<Hull>();
        var (ourGroup, our) = Warship(sim, us, used);
        var (theirGroup, their) = Warship(sim, them, used);
        Assert.True(!ReportGate.EndWaits(state), "(no report: nothing to wait for)");
        Duel(sim, ourGroup, our, theirGroup, their, oursLost: false, theirsLost: true);
        TermsWon(sim);
        BattleReport report = state.UnseenReports(us).Single();
        // A full window open: the report held, so the page waits for it; nothing else is holding it.
        Assert.True(ReportGate.Next(state, held: true) == null && ReportGate.EndWaits(state), "behind a window: the report held, the page waits");
        // The window closed: the report comes up (marked read as it does, CampaignUI.ShowReport), the page follows.
        Assert.True(ReportGate.Next(state, held: false) == report, "the window closed: the report");
        report.Seen = true;
        Assert.True(!ReportGate.EndWaits(state), "read: the page follows");
        // Another side's report never holds it.
        report.Seen = false;
        string player = report.PlayerSideId;
        report.PlayerSideId = them;
        Assert.True(!ReportGate.EndWaits(state), "the enemy's report: no wait");
        report.PlayerSideId = player;
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
    }

    // ---- CONTINUE, close and reopen, a refresh ----

    public static void ContinueCloseAndReopen()
    {
        CampaignSim sim = NewSim();
        Armistice(sim);
        var pictures = new Pictures();
        int closed = 0;
        (double, double) room = (1800, 960);
        var model = new VictoryViewModel(sim, pictures, (a, s) => null, () => room, () => closed++);
        Assert.True(model.MainText == "CONTINUE THE AFTERMATH" && model.MainVisibility == Visibility.Visible && model.ShowVisibility == Visibility.Collapsed && model.SecondVisibility == Visibility.Collapsed
                    && model.ThirdVisibility == Visibility.Collapsed, "CONTINUE alone, with no way given to end the campaign");
        Assert.True(model.ViewWidth == 1400 && model.ViewHeight == 930, $"at most its full size: {model.ViewWidth} x {model.ViewHeight}");
        Assert.True(model.MainCommand.CanExecute(null), "CONTINUE enabled");
        model.MainCommand.Execute(null);
        Assert.True(closed == 1, "CONTINUE closes it");

        // The room changing: only then the size; two numbers, no byte on an idle tick.
        room = (1100, 538);
        model.Refresh();
        Assert.True(model.ViewWidth == 1100 && model.ViewHeight == 538, $"{model.ViewWidth} x {model.ViewHeight}");
        int papers = pictures.Papers;
        model.Refresh();
        model.Refresh();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0, $"idle ticks made {bytes} bytes");
        Assert.True(pictures.Papers == papers && model.Builds == 0, "idle ticks looked nothing up");

        // Opened again over the same war, the same page; the war's facts unchanged by showing it.
        string Page(VictoryViewModel m) => Join(new[] { m.Masthead, m.Headline, m.Deck, m.Heading, m.ResultLine, Join(m.Lead), Join(m.Tiles.Select(t => t.Value)), m.Closing, m.Signed });
        Assert.True(Page(Model(sim)) == Page(model), "reopened: the same page");
        Assert.True(!sim.State.VictoryShown && sim.State.Decided, "(the screen itself marks nothing: CampaignUI.ShowVictory does)");
        NothingLogged("close and reopen");
    }

    // ---- At the real sizes ----

    private static string Xaml()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("Victory.xaml"), Read);
    }

    private static void LayOut(VictoryViewModel model, double width, double height, string at)
    {
        var root = (FrameworkElement)GUI.ParseXaml(Xaml());
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        string where = $"{at} at {width} x {height}";
        Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
        Layout.Check(root, where);

        // One scroll a column, none in another.
        List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
        Assert.True(scrolls.Count == 2 && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)), $"{where}: {scrolls.Count} scrolls");
        ScrollViewer page = scrolls.Single(s => s.Name == "PageScroll"), side = scrolls.Single(s => s.Name != "PageScroll");
        Assert.True(side.ActualWidth <= 420 && Math.Abs(page.ActualWidth - (width - 420)) < 1 && side.ActualHeight > 150, $"{where}: the columns {page.ActualWidth:0} and {side.ActualWidth:0} wide, {side.ActualHeight:0} high");

        // The one button: 24 high, whole, on the screen, in sand, under the column's scroll.
        Button main = Layout.Descendants(root).OfType<Button>().Single(Layout.Shown);
        Point corner = main.TranslatePoint(new Point(0, 0), root);
        Assert.True(Math.Abs(main.ActualHeight - 24) < 0.5 && (string)main.Content == "CONTINUE THE AFTERMATH" && corner.X + main.ActualWidth <= width + 0.5 && corner.Y + main.ActualHeight <= height + 0.5
                    && corner.X >= width - 420 && corner.Y >= side.TranslatePoint(new Point(0, 0), root).Y + side.ActualHeight - 0.5, $"{where}: the button at {corner.X:0}, {corner.Y:0}");
        Assert.True(main.Style != null && main.Style == main.TryFindResource("MainButton") as Style, $"{where}: CONTINUE in sand");

        // The headline fits the page whatever its length; the result fits its column.
        FrameworkElement headline = (FrameworkElement)root.FindName("Headline");
        Viewbox box = Layout.Descendants(root).OfType<Viewbox>().Single();
        Assert.True(Layout.Shown(headline) && box.ActualWidth <= page.ViewportWidth - 2 * 44 + 1 && box.ActualHeight > 20, $"{where}: the headline {box.ActualWidth:0} in {page.ViewportWidth:0}");
        TextBlock result = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == model.Heading && t.FontSize == 34);
        Assert.True(result.DesiredSize.Width <= result.ActualWidth + 0.5, $"{where}: the result {result.DesiredSize.Width:0}>{result.ActualWidth:0}");

        // The chart (or the objectives) beside the lead, at its width.
        if (model.ChartVisibility == Visibility.Visible)
        {
            List<Noesis.Path> lines = Layout.Descendants(root).OfType<Noesis.Path>().Where(p => p.Stretch == Stretch.Fill && Layout.Shown(p)).ToList();
            Assert.True(lines.Count == 3 && lines.All(p => p.ActualWidth > 100 && Math.Abs(p.ActualHeight - 130) < 1), $"{where}: the chart's lines {lines.Count}, {lines.FirstOrDefault()?.ActualWidth:0} wide");
        }
        else
            Assert.True(Layout.Shown((FrameworkElement)root.FindName("Objectives")), $"{where}: the objectives");
        // Every tile whole, in two columns.
        List<Border> tiles = Layout.Descendants(root).OfType<TextBlock>().Where(t => model.Tiles.Any(k => k.Key == t.Text)).Select(t => (Border)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(t))).ToList();
        Assert.True(tiles.Count == 4 && tiles.All(t => t.ActualWidth > 150 && t.ActualHeight >= 56) && tiles.Select(t => (int)t.TranslatePoint(new Point(0, 0), root).X).Distinct().Count() == 2,
                    $"{where}: tiles {tiles.Count} {tiles.FirstOrDefault()?.ActualWidth:0} x {tiles.FirstOrDefault()?.ActualHeight:0}");
        NothingLogged(where);
    }

    public static void TheScreenLaysOutAtTheRealSizes()
    {
        var sizes = new List<(double Width, double Height)>();
        foreach (var (width, height) in Layout.WindowSizes.Concat(new[] { (1920.0, 1080 - 58 - 52.0), (1400.0, 930.0) }))
        {
            (double, double) size = (Math.Min(VictoryViewModel.MostWidth, width), Math.Min(VictoryViewModel.MostHeight, height));
            if (!sizes.Contains(size))
                sizes.Add(size);
        }
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Now = state.Now.AddDays(70);
        TermsWon(sim);
        foreach (var (width, height) in sizes)
            LayOut(Model(sim, size: (width, height)), width, height, "terms won");

        // The longest: the war's longest headline, a very long unit, every ribbon, a page of long swings.
        CampaignSim longest = NewSim();
        CampaignState s = longest.State;
        s.Now = s.Now.AddDays(1200);
        for (int i = 0; i < 6; i++)
            s.WarWill.Add(new WarWillChange { When = s.Now, SideId = i % 2 == 0 ? s.PlayerSideId : Enemy(s), Amount = -7.5 - i, Kind = WarWillCause.BaseLost, Known = true,
                                              Cause = "the loss of a very long-named naval air facility on the far side of the Sea of Okhotsk, with everything in it" });
        Collapse(longest, Enemy(s));
        s.Log.Honours["longest"] = new UnitHonours { Key = "longest", Name = "Admiral Flota Sovetskogo Soyuza Kuznetsov (sunk 12 May, after a very long war)", Kills = 2345 };
        foreach (AwardDefinition award in Awards.Book(s).awards)
            for (int i = 0; i < 2; i++)
                Awards.Give(s, award.id, "for a deed of very long words that goes on and on and on", "Tsushima", 0);
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
        foreach (var (width, height) in sizes)
            LayOut(Model(longest, size: (width, height)), width, height, "the longest");

        // The classic page; a page that couldn't be made.
        CampaignSim classic = NewSim(newRules: false);
        Conquest(classic, classic.State.PlayerSideId);
        foreach (var (width, height) in sizes)
            LayOut(Model(classic, size: (width, height)), width, height, "classic");
    }

    // ---- Every binding, typed ----

    public static void EveryBindingOfTheEndOfTheWarExists()
    {
        XElement root = XDocument.Parse(Xaml()).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        Dictionary<string, XElement> templates = root.Descendants().Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        var missing = new List<string>();
        var seen = new HashSet<string>();
        var used = new HashSet<string>();
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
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
            seen.Add($"{at.Name}.{path}");
            return type;
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources") || at == null)
                return;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (!Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(at, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement template = key.Length > 0 ? templates[key] : e.Elements().First(c => c.Name.LocalName == "ItemsControl.ItemTemplate").Elements().First();
                    if (key.Length > 0)
                        used.Add(key);
                    foreach (XElement child in template.Elements())
                        Walk(child, ItemOf(type), $"{where}/{path}[]");
                }
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, at, where);
        }

        Walk(root, typeof(VictoryViewModel), "Victory");
        Assert.True(missing.Count == 0, $"unbound: {string.Join("; ", missing)}");
        Assert.True(used.SetEquals(new[] { "PageBlock", "PaperLine", "EndFigure", "EndRibbon", "CareerLine" }), $"the templates walked: {string.Join(", ", used)}");
        foreach (string needed in new[] { "EndBlock.Lines", "EndTile.Tip", "RibbonModel.Stripes", "RibbonModel.Count", "Stripe.Brush" })
            Assert.True(seen.Contains(needed), $"{needed} not walked");
        // Each thing the model offers is shown.
        List<string> unused = typeof(VictoryViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(p => p.Name).Where(n => !seen.Contains($"VictoryViewModel.{n}")).ToList();
        Assert.True(unused.Count == 0, $"never bound: {string.Join(", ", unused)}");
        // Tone is read by the shared heading style's triggers.
        Assert.True(typeof(VictoryViewModel).GetProperty("Tone") != null && root.Descendants().Any(e => e.Attributes().Any(a => a.Value == "{StaticResource ToneHeading}")), "the result in its tone");
    }

    // ---- The campaign screen's wiring (it needs the game: read from its source) ----

    public static void TheEndingWaitsAndLocksAsAReportDoes()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string[] sources = { "CampaignUI.cs", "CampaignUI.Career.cs", "CampaignUI.FastForward.cs" };
        string all = string.Concat(sources.Select(f => File.ReadAllText(Path.Combine(ui, f))));
        Assert.True(!Regex.IsMatch(all, @"ReportGate\.Refuses\([^)]*IsOpen\(ReportWindow"), "every lock asks ReportOrEndOpen");
        Assert.True(Regex.Matches(all, @"ReportGate\.Refuses\((true|open), ReportOrEndOpen\)").Count >= 12, "the locks");
        Assert.True(all.Contains("internal bool VictoryOpen => WindowService.IsOpen(VictoryWindow);") &&
            all.Contains("private bool ReportOrEndOpen => WindowService.IsOpen(ReportWindow) || VictoryOpen || _viewer != null || _guestViewer != null;"),
            "the report, ending and either seat's viewer lock the panels");
        Assert.True(all.Contains("_strategy.ReportOpen = () => ReportOrEndOpen;"), "the strip's lock too");

        // It waits for what it waited for, and a watched battle.
        string Method(string name) => Regex.Match(all, $@"private void {name}\([^)]*\)\s*\{{(?<body>.*?)\n        \}}", RegexOptions.Singleline).Groups["body"].Value;
        string show = Method("ShowVictory");
        string guard = show.Substring(0, show.IndexOf("VictoryShown = true", StringComparison.Ordinal));
        foreach (string held in new[] { "_sim.State.VictoryShown", "!_sim.State.Decided", "_scene != null", "WindowService.IsOpen(ReportWindow)", "_split != null", "_mergeShown != null", "WindowService.IsOpen(AwayWindow)", "_viewer != null", "Report.ReportGate.EndWaits(_sim.State)" })
            Assert.True(guard.Contains(held), $"ShowVictory waits on {held}");
        Assert.True(show.Contains("PutFullWindowsAway()") && show.IndexOf("PutFullWindowsAway()", StringComparison.Ordinal) < show.IndexOf("WindowService.Show(VictoryWindow", StringComparison.Ordinal), "the full windows put away first");
        Assert.True(show.Contains("WindowLayout.CenteredFixed"), "centred, its view scrolling itself");

        // What arrives while it is open waits for it: a report, a briefing, an outcome paper, a peace offer.
        string full = Regex.Match(all, @"private bool FullWindowOpen\(\) =>(?<body>.*?);", RegexOptions.Singleline).Groups["body"].Value;
        Assert.True(full.Contains("WindowService.IsOpen(VictoryWindow)"), "a report waits for its CONTINUE");
        string briefing = Regex.Match(all, @"private void ShowBriefing\(\)\s*\{(?<body>.*?)return;", RegexOptions.Singleline).Groups["body"].Value;
        Assert.True(briefing.Contains("WindowService.IsOpen(VictoryWindow)"), "a briefing waits for its CONTINUE");
        Assert.True(Regex.IsMatch(all, @"OutcomeBlocker\(\) =>.*?IsOpen\(VictoryWindow\).*?""victory panel""", RegexOptions.Singleline), "an outcome paper does");
        Assert.True(Regex.IsMatch(all, @"offer == null \|\| _scene != null.*?IsOpen\(VictoryWindow\)", RegexOptions.Singleline), "a peace offer does");
        Assert.True(ReportGate.Refuses(true, true) && !ReportGate.Refuses(false, true), "closing is let through");

        Assert.True(Method("ShowMerge").Contains("WindowService.IsOpen(VictoryWindow)"), "a merge does");

        // The dim follows its window whichever way it closes, its ribbons' pictures freed with it, under their own owner.
        Assert.True(show.Contains("AddEndDim()") && show.Contains("if (_endShown && !WindowService.IsOpen(VictoryWindow))") && show.IndexOf("RemoveEndDim", StringComparison.Ordinal) < show.IndexOf("_sim.State.VictoryShown ||", StringComparison.Ordinal),
                    "the dim is taken away before anything returns");
        Assert.True(show.Contains("MedalArt.Release(Ending.VictoryViewModel.RibbonOwner);") && show.Contains("award.ribbon, side, Ending.VictoryViewModel.RibbonOwner)") && !show.Contains("PaperArt.Owner"), "the ribbons' own owner, released");

        // The bottom bar lies over the dim: faded and dead to the mouse while it is up, back after; its Visibility stays the scene's.
        Assert.True(Method("AddEndDim").Contains("EndBar(EndBarOpacity, false);") && Method("RemoveEndDim").Contains("EndBar(1, true);"), "faded with the dim, back with it");
        string bar = Method("EndBar");
        Assert.True(bar.Contains("new[] { _bottomBarView, _bottomPlate }") && bar.Contains("view.Opacity = opacity;") && bar.Contains("view.IsHitTestVisible = live;") && !bar.Contains("Visibility"), "both views, never their Visibility");
        string down = all.Substring(all.IndexOf("_gameSelectionStrip.Visibility = Visibility.Visible;", StringComparison.Ordinal) - 700, 700);
        Assert.True(down.Contains("RemoveEndDim();") && down.IndexOf("RemoveEndDim();", StringComparison.Ordinal) < down.IndexOf("root.Children.Remove(view)", StringComparison.Ordinal), "undone before a screen is taken down");
    }

    // ---- Each campaign's own newspaper, each side ----

    public static void EachCampaignNamesItsNewspaper()
    {
        foreach (var (campaign, side, paper) in new[]
        {
            ("east_asia_1985", "blue", "The Pacific Stars and Stripes"), ("east_asia_1985", "red", "Krasnaya Zvezda"), ("pacific_1985_red_tide", "red", "Krasnaya Zvezda"),
            ("pacific_1985_red_tide", "blue", "The Pacific Stars and Stripes"), ("atlantic_1972_hold_the_gap", "blue", "Stars and Stripes"), ("atlantic_1972_hold_the_gap", "red", "Krasnaya Zvezda"),
        })
            Assert.True(CampaignDefinition.Load(TestPaths.Campaign(campaign)).Side(side)?.newspaper == paper, $"{campaign} {side}");
    }
}
