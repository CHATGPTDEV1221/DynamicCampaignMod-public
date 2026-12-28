using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.4) The real Victory window's view models (VictoryPanelViewModel, WarWillPanel,
// CampaignLogViewModel) over the real East Asia 1985 campaign (the game's unit data, its 1985 snapshot), on both rules:
// - new rules: the war will moved (changes of both sides, a base lost, our terms offered, the war decided at the end), battles applied by
//   the campaign's own Battles.Apply (ships and aircraft of both sides lost, their reports kept), aircraft lost outside a battle;
// - classic rules: the objectives, a base changing hands.
// Opened, refreshed tick after tick while the campaign runs; every tab, every kind and nation switch, every sort both ways, every page,
// every button pressed (Show, Report, Ref, Offer terms, Newer, Older); inputs changed with the clock held (a change logged, a loss, a kill, a
// base changing hands, the talks opening) and the texts, the chart and the counts follow; idle ticks rebuild nothing; closed while the
// campaign runs on, reopened; no exception and nothing logged (Noesis's own log too). The window parsed and laid out by the game's Noesis on
// every tab at 1100 x 560 and 1824 x 900, both rules; every binding of its XAML a public member of the model it binds to.
internal static class VictoryViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups, Flags;
        public readonly List<string> Opened = new List<string>();
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            ShipSpec spec = _catalog.Ship(unitIni);
            return (spec?.TypeAbbr ?? "", spec?.TypeAbbr ?? "", _catalog.DisplayName(unitIni) ?? unitIni);
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null || StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Flags++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => StableHash.Of(unitIni) % 7 != 0;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(bool newRules)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = newRules }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Assert.True(sim.State.NewRules == newRules, $"(the rules: {sim.State.NewRules})");
        return sim;
    }

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    private static void Ticks(VictoryPanelViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static string Enemy(CampaignState state) => WarEnding.EnemyOf(state, state.PlayerSideId);

    // A battle of one ship of each side (and, `aircraft`, two of our aircraft of a squadron lost in it), applied by the campaign's own
    // Battles.Apply: its log lines, our honours, its report kept.
    private static void Duel(CampaignSim sim, TaskForce ourGroup, Hull our, TaskForce theirGroup, Hull their, bool oursLost, bool theirsLost, Squadron aircraft = null)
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
        if (aircraft != null)
            for (int i = 0; i < 2; i++)
            {
                string tag = $"a{aircraft.Id}-{i}-{state.NextId()}";
                plan.Units.Add(new BattleUnit { Tag = tag, SideId = state.PlayerSideId, Nation = aircraft.Nation, UnitIni = aircraft.Airframes[0].UnitIni, Kind = BattleUnitKind.Aircraft,
                                                Squadron = aircraft, GroupName = aircraft.Name, GroupId = -aircraft.Id, Position = ourGroup.Position });
                destroyed.Add(tag);
            }
        sim.Battles.Apply(plan, destroyed, 1, new Dictionary<string, Dictionary<string, int>> { [$"o{our.Id}"] = new Dictionary<string, int> { ["usn_rgm-84a"] = 4 } });
    }

    // Our flight of a squadron's type, made at a base of ours (for aircraft lost outside a battle).
    private static Flight FlightOf(CampaignSim sim, Squadron squadron)
    {
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = squadron.SideId, Nation = squadron.Nation, SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni,
            Position = sim.State.Position(sim.State.Base(squadron.BaseId)), SpeedKnots = 400, MaxFuelNm = 1500, FuelNm = 0,
        };
        return flight;
    }

    // Our and the enemy's warships at sea or in port, two nations each where the campaign has them.
    private static (TaskForce Group, Hull Ship) Warship(CampaignSim sim, string side, string nation, ICollection<Hull> used)
    {
        foreach (TaskForce group in sim.State.TaskForces.Where(t => t.SideId == side && t.Convoy == null))
            foreach (Hull hull in group.Ships)
                if (!used.Contains(hull) && sim.Catalog.Ship(hull.UnitIni) is ShipSpec spec && !spec.Merchant && (nation == null || Flags.InBattle(sim.State, sim.Catalog, group, hull) == nation) && !sim.Catalog.IsSubmarine(hull.UnitIni))
                {
                    used.Add(hull);
                    return (group, hull);
                }
        return (null, null);
    }

    // The campaign with the window's data: two battles (our two nations' ships against two of the enemy's), aircraft lost in one and
    // outside it (45 more lines, the loss log over a page), a base of ours lost.
    private static void Fight(CampaignSim sim, out BaseDefinition lost)
    {
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        var used = new HashSet<Hull>();
        SideDefinition ours = state.Definition.Side(us), theirs = state.Definition.Side(them);
        var (g1, s1) = Warship(sim, us, ours.nations[0], used);
        var (g2, s2) = Warship(sim, us, ours.nations.Skip(1).FirstOrDefault(n => state.TaskForces.Any(t => t.SideId == us && t.Convoy == null && t.Ships.Any(h => sim.Catalog.Ship(h.UnitIni) is ShipSpec x && !x.Merchant && Flags.InBattle(state, sim.Catalog, t, h) == n))), used);
        var (e1, t1) = Warship(sim, them, theirs.nations[0], used);
        var (e2, t2) = Warship(sim, them, theirs.nations.Skip(1).FirstOrDefault(n => state.TaskForces.Any(t => t.SideId == them && t.Convoy == null && t.Ships.Any(h => sim.Catalog.Ship(h.UnitIni) is ShipSpec x && !x.Merchant && Flags.InBattle(state, sim.Catalog, t, h) == n))), used);
        Assert.True(s1 != null && s2 != null && t1 != null && t2 != null && Flags.InBattle(state, sim.Catalog, g1, s1) != Flags.InBattle(state, sim.Catalog, g2, s2) && Flags.InBattle(state, sim.Catalog, e1, t1) != Flags.InBattle(state, sim.Catalog, e2, t2),
                    $"(two nations a side: {s1?.Nation}/{s2?.Nation} against {t1?.Nation}/{t2?.Nation})");
        Squadron squadron = state.Squadrons.First(q => q.SideId == us && q.Airframes.Count > 0 && !string.IsNullOrEmpty(q.Name));
        Duel(sim, g1, s1, e1, t1, oursLost: false, theirsLost: true, aircraft: squadron);
        state.Now = state.Now.AddMinutes(30);
        Duel(sim, g2, s2, e2, t2, oursLost: true, theirsLost: true);
        for (int i = 0; i < 45; i++)
            CampaignLogs.AircraftLost(state, sim.Catalog, FlightOf(sim, squadron), 1, "Ran out of fuel");
        lost = state.Definition.bases.First(b => b.side == us && !b.homeland && !b.captured && state.OwnerOf(b.id) == us && b.Weight == BaseWeight.Minor);
        sim.Invasions.Capture(lost, them, new List<GroundUnit>());
        Assert.True(state.OwnerOf(lost.id) == them, "(a base of ours lost)");
    }

    public static void MultiplayerOfferTermsWaitsForTheHostAndPreservesAnInterveningPaper()
    {
        var host = NewSim(true);
        var guest = NewSim(true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var link = new CampaignLink(host, () => 0);
        var updates = new MapUpdates();
        var projection = new GuestProjection();
        var sent = new List<MapRequest>();
        guest.SubmitOrder = r => sent.Add(GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(r)));
        void Sync()
        {
            Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "map");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }

        var state = host.State;
        WarEnding.TestTalks(state, 40, 25);
        Sync();
        var owner = new VictoryPanelViewModel(host, new Pictures(host.Catalog), _ => { });
        var client = new VictoryPanelViewModel(guest, new Pictures(guest.Catalog), _ => { });
        owner.Refresh();
        client.Refresh();
        Assert.True(owner.WarWill.CanOfferTerms && client.WarWill.CanOfferTerms, "both buttons available");
        client.WarWill.OfferTermsCommand.Execute(null);
        var pending = sent.Single();
        Assert.True(GuestProjection.Unpack<Decision>(pending.Type).Kind == "terms" &&
            guest.State.WarWill.Offer == null && state.WarWill.Offer == null, "no paper before delivery");

        // The situation changes twice before the panels refresh. A solo offer
        // would replace the armistice, but shared command must keep it open.
        WarEnding.TestTalks(state, 25, 25);
        WarEnding.Update(state);
        var paper = state.WarWill.Offer;
        WarEnding.TestTalks(state, 40, 25);
        Assert.True(paper?.Kind == PeaceKind.Armistice && WarEnding.TermsAvailable(state), "competing paper");
        owner.WarWill.OfferTermsCommand.Execute(null);
        Assert.True(!owner.WarWill.CanOfferTerms && state.WarWill.Offer == paper, "host keeps the armistice");
        Assert.True(link.Handle(pending, "Map").Error != null && state.WarWill.Offer == paper, "delayed guest request refused");
        Sync();
        Assert.True(guest.State.WarWill.Offer?.Id == paper.Id, "the guest sees the host's armistice");
        WarEnding.FightOn(state);
        Sync();
        client.WarWill.OfferTermsCommand.Execute(null);
        Assert.True(sent.Count == 1 && guest.State.WarWill.Offer == null, "an old button cannot reopen talks");
        client.Refresh();
        Assert.True(client.WarWill.CanOfferTerms, "the refreshed selection is available");
        client.WarWill.OfferTermsCommand.Execute(null);
        Assert.True(sent.Count == 2 && link.Handle(sent[1], "Map").Error == null, "new request approved");
        Sync();
        client.Refresh();
        var offer = state.WarWill.Offer;
        Assert.True(offer?.Kind == PeaceKind.OurTerms && offer.Id != paper.Id &&
            guest.State.WarWill.Offer?.Id == offer.Id && !client.WarWill.CanOfferTerms, "one shared offer");
        WarEnding.FightOn(state);
        Assert.True(link.Handle(sent[1], "Map").Error == null && state.WarWill.Offer == null &&
            state.WarWill.OffersMade == offer.Id, "replaying the receipt cannot reopen the offer");
        Sync();
        Assert.True(guest.State.WarWill.Offer == null && !guest.State.Decided, "both continue after declining");

        // The game top bar is outside this runner. Check it uses the same shared
        // action and refreshes the counter alongside the visibility of the button.
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string bar = File.ReadAllText(Path.Combine(repo, "src", "UI", "TopBar", "TopBarViewModel.cs"));
        Assert.True(bar.Contains("WarWillPanel.RequestTerms(_sim, _shownOffers)") &&
            bar.Contains("_shownOffers = state.WarWill.OffersMade") && bar.Contains("WarWillPanel.CanPropose(_sim)"),
            "both entry points use the same offer checks");
    }

    public static void TheRealWindowRunsOverALiveCampaignOnTheNewRules()
    {
        CampaignSim sim = NewSim(newRules: true);
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        WarWillDefinition rules = WarWill.Rules(state);
        Run(sim, 90);
        var shown = new List<string>();
        var opened = new List<BattleReport>();
        var pictures = new Pictures(sim.Catalog);
        var model = new VictoryPanelViewModel(sim, pictures, p => shown.Add("centre")) { OpenReport = r => opened.Add(r) };
        WarWillPanel will = model.WarWill;

        // --- Opened on War will, before any battle -------------------------------------------------------------------------------------
        Ticks(model, 3);
        Assert.True(model.FirstTab.Name == "War will" && model.WarWillVisibility == Visibility.Visible && model.ObjectivesVisibility == Visibility.Collapsed
                    && model.LogVisibility == Visibility.Collapsed, "the War will tab");
        Assert.True(model.Header.Context == $"War will · talks open when a side falls to {rules.talksAt:0}", $"the context: {model.Header.Context}");
        Assert.True(model.Header[0].Key == "OURS, 24 H" && model.Header[1].Key == "THEIRS, 24 H" && model.Header[2].Key == "TALKS" && model.Header[3].Key == "WEARINESS"
                    && model.Header[4].Key == "", $"the boxes: {string.Join(", ", model.Header.Kpis.Select(k => k.Key))}");
        Assert.True(model.Header[2].Value == $"at {rules.talksAt:0}" && model.Header[2].Sub.StartsWith($"theirs {WarWill.Shown(WarWill.Of(state, them))} · in ~")
                    && model.Header[2].Sub.EndsWith("at this rate"), $"TALKS: {model.Header[2].Value} / {model.Header[2].Sub}");
        Assert.True(model.Header[3].Value == $"-{VictoryList.Rate(WarWill.WearinessRate(state, us))} / -{VictoryList.Rate(WarWill.WearinessRate(state, them))}",
                    $"WEARINESS: {model.Header[3].Value}");
        Assert.True(will.OurLine != null && will.OurLine.Bounds.X == 0 && will.OurLine.Bounds.Y == 0 && Math.Abs(will.OurLine.Bounds.Width - WarWillPanel.PlotWidth) < 0.01
                    && Math.Abs(will.TheirLine.Bounds.Height - WarWillPanel.PlotHeight) < 0.01, $"each line's box the whole plot: {will.OurLine?.Bounds.Width} x {will.TheirLine?.Bounds.Height}");
        Assert.True(will.Ticks.Count == 5 && will.Ticks[4].Text == $"{WarWill.Scale(state):0}" && will.Days.Count >= 1 && will.Days[0].Text == "day 1"
                    && will.TalksLabel == $"talks open at {rules.talksAt:0}" && will.OurEnd == WarWill.Shown(WarWill.Of(state, us)), $"the scale, days, end values ({will.OurEnd})");
        Assert.True(will.BaseGroups.Count == 3 && will.BaseGroups.Sum(g => g.Bases.Count) == state.Definition.bases.Count && will.BaseGroups[0].Title == "Key bases"
                    && will.BaseGroups[0].Each == $"{WarWill.Signed(-rules.Lost(BaseWeight.Key))} each", $"the bases by weight: {will.BaseGroups.Sum(g => g.Bases.Count)}");
        Assert.True(!will.CanOfferTerms && will.OfferTermsVisibility == Visibility.Visible
                    && will.Talks == $"Not yet: theirs is at {WarWill.Shown(WarWill.Of(state, them))}, talks open at {rules.talksAt:0}.", $"the talks: {will.Talks}");
        will.BaseGroups[1].Bases[0].ShowCommand.Execute(null);
        Assert.True(shown.Count == 1 && shown[0] == "centre", "a base's Show");

        // --- The clock held: a change of theirs, one of ours, a base lost, battles: the header, the chart, the list, the counts follow --
        int marks = will.Marks.Count, rows = will.Rows.Count;
        WarWill.TestShift(state, them, -12);
        Ticks(model, 1);
        Assert.True(will.Rows.Count == rows + 1 && will.Rows[0].Side == "Theirs" && will.Rows[0].Amount == "-12" && will.Rows[0].Cause == "test menu", $"the list: {will.Rows.FirstOrDefault()?.Cause}");
        Assert.True(will.Marks.Count == marks + 1 && will.Marks.Last().Text == "test menu" && will.TheirEnd == WarWill.Shown(WarWill.Of(state, them)), "the chart marks it");
        Assert.True(model.Header[1].Value == "-12" && model.Header[1].Value == TopBarView.TrendText(TopBarView.Trend(state, them)) && model.Header[1].Sub == "test menu" && !model.Header[1].Warn, $"THEIRS, 24 H: {model.Header[1].Value} / {model.Header[1].Sub}");
        WarWill.TestShift(state, us, -3);
        Ticks(model, 1);
        Assert.True(model.Header[0].Value == "-3" && model.Header[0].Value == TopBarView.TrendText(TopBarView.Trend(state, us)) && model.Header[0].Warn && will.Rows[0].Side == "Ours" && will.Marks.Count == marks + 1, "ours: red, listed, not marked (under 5)");
        Fight(sim, out BaseDefinition lost);
        Ticks(model, 1);
        WarWillBase lostRow = will.BaseGroups.SelectMany(g => g.Bases).Single(b => b.Name == lost.name);
        Assert.True(lostRow.Status == $"lost day {WarPapers.DayOfWar(state, state.Now)}", $"the base lost: {lostRow.Status}");
        Assert.True(model.LossesTab.Count == state.Log.Losses.Count.ToString() && model.KillsTab.Count == state.Log.Kills.Count.ToString()
                    && model.HonoursTab.Count == state.Log.Honours.Count.ToString() && model.BattlesTab.Count == "2", $"the tabs' counts: {model.LossesTab.Count}, {model.BattlesTab.Count}");
        Assert.True(model.Header[0].Sub.Contains(" more"), $"OURS, 24 H's cause and the rest: {model.Header[0].Sub}");

        // --- What moved it, paged ----------------------------------------------------------------------------------------------------
        for (int i = 0; i < 25; i++)
            WarWill.TestShift(state, i % 2 == 0 ? us : them, -0.5);
        Ticks(model, 1);
        int total = VictoryList.Changes(state).Count;
        Assert.True(will.Rows.Count == VictoryList.ChangesPage && will.CanOlder && !will.CanNewer && will.PageText == $"1-{VictoryList.ChangesPage} of {total}"
                    && will.ChangesNote == $"newest first · {total} in all", $"a page: {will.Rows.Count}, {will.PageText}");
        will.OlderCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(will.Rows.Count == total - VictoryList.ChangesPage && will.CanNewer && !will.CanOlder,
                    $"older: {will.Rows.Count} of {total}");
        Assert.True(will.PageText.StartsWith($"{VictoryList.ChangesPage + 1}-"), will.PageText);
        will.NewerCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(will.Rows.Count == VictoryList.ChangesPage && will.Rows[0].Amount == "-0.5" && !will.CanNewer, "newer: back to the newest");

        // --- Idle ticks rebuild nothing; a new minute only the header -----------------------------------------------------------------
        int builds = model.Builds, lookups = pictures.Lookups, flags = pictures.Flags;
        Ticks(model, 8);
        Assert.True(model.Builds == builds && pictures.Lookups == lookups && pictures.Flags == flags, $"idle ticks rebuilt {model.Builds - builds} parts");
        Run(sim, 4);
        Ticks(model, 1);
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"after the clock moved, idle ticks rebuilt {model.Builds - builds} parts");

        // --- The clock runs, no change logged: weariness moves both values; the chart's end values and the talks follow,
        // as the top bar shows them -------------------------------------------------------------------------------------------------------
        // (Weariness writes the meters, WarWillState.Will, with no change logged: done here with the clock held, in the same hour, both sides.)
        string talks = will.Talks;
        int logged = state.WarWill.Changes.Count;
        state.WarWill.Will[them] = WarWill.Of(state, them) - 1;
        state.WarWill.Will[us] = WarWill.Of(state, us) - 1;
        Ticks(model, 1);
        Assert.True(state.WarWill.Changes.Count == logged && will.TheirEnd == WarWill.Shown(WarWill.Of(state, them)) && will.OurEnd == WarWill.Shown(WarWill.Of(state, us))
                    && will.Talks != talks && will.Talks.Contains($"theirs is at {WarWill.Shown(WarWill.Of(state, them))},"), $"weariness alone: ends {will.OurEnd}/{will.TheirEnd}, {will.Talks}");
        // (A hair's move, the clock held: across a shown number (x.54 to x.46), and across the talks' threshold.
        double whole = Math.Floor(WarWill.Of(state, them));
        state.WarWill.Will[them] = whole + 0.54;
        Ticks(model, 1);
        Assert.True(will.Talks.Contains($"theirs is at {whole + 1:0},"), $"at {whole + 0.54}: {will.Talks}");
        state.WarWill.Will[them] = whole + 0.46;
        Ticks(model, 1);
        Assert.True(will.Talks.Contains($"theirs is at {whole:0},"), $"at {whole + 0.46}: {will.Talks}");
        double wasOurs = WarWill.Of(state, us), wasTheirs = WarWill.Of(state, them);
        state.WarWill.Will[us] = rules.talksAt + rules.termsLead + 20;
        state.WarWill.Will[them] = rules.talksAt + 0.02;
        Ticks(model, 1);
        Assert.True(!will.CanOfferTerms && will.Talks.StartsWith("Not yet"), $"just above the talks: {will.Talks}");
        state.WarWill.Will[them] = rules.talksAt - 0.02;
        Ticks(model, 1);
        Assert.True(will.CanOfferTerms && will.Talks.StartsWith("Talks are open"), $"just below: {will.Talks}");
        state.WarWill.Will[us] = wasOurs;
        state.WarWill.Will[them] = wasTheirs;
        Ticks(model, 1);
        Assert.True(!will.CanOfferTerms && will.Talks.StartsWith("Not yet"), $"back: {will.Talks}");
        // And the clock run for a day: still the top bar's figures.
        Run(sim, 24 * 60);
        Ticks(model, 1);
        Assert.True(will.TheirEnd == WarWill.Shown(WarWill.Of(state, them)) && will.OurEnd == WarWill.Shown(WarWill.Of(state, us))
                    && will.Talks.Contains($"theirs is at {WarWill.Shown(WarWill.Of(state, them))},"), $"a day on: ends {will.OurEnd}/{will.TheirEnd}, {will.Talks}");
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"and idle again: {model.Builds - builds} parts");

        // --- The talks open (the clock held): Offer terms -------------------------------------------------------------------------------
        WarWill.TestSet(state, them, rules.talksAt - 5);
        WarWill.TestSet(state, us, rules.talksAt + rules.termsLead + 20);
        Ticks(model, 1);
        Assert.True(will.CanOfferTerms && model.Header[2].Value == "open" && model.Header[2].Sub == "we can offer terms", $"the talks open: {model.Header[2].Value} / {model.Header[2].Sub}");
        will.OfferTermsCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(state.WarWill.Offer?.Kind == PeaceKind.OurTerms && !will.CanOfferTerms && will.Talks.Contains("our terms' paper waits"), $"offered: {will.Talks}");

        // --- The log tabs ---------------------------------------------------------------------------------------------------------------
        CampaignLogViewModel log = model.Log;
        model.LossesTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(model.LogVisibility == Visibility.Visible && model.WarWillVisibility == Visibility.Collapsed, "a log tab");
        var (ships, subs, aircraft, ashore) = VictoryList.Units(state.Log.Losses);
        Assert.True(model.Header[0].Key == "SHIPS" && model.Header[0].Value == $"{ships + subs}" && model.Header[1].Key == "AIRCRAFT" && model.Header[1].Value == $"{aircraft}"
                    && model.Header[2].Key == "ASHORE" && model.Header[3].Key == "" && model.Header.Context.StartsWith("Our losses · "), $"the Losses boxes: {model.Header.Context}");
        Assert.True(log.Losses.Count == CampaignLogViewModel.PageSize && log.CanOlder && log.PageText == $"1-{CampaignLogViewModel.PageSize} of {state.Log.Losses.Count}" && log.WhenTag == "down",
                    $"the first page newest first: {log.Losses.Count}, {log.PageText}");
        LogEntry newest = state.Log.Losses.OrderByDescending(e => e.When).ThenByDescending(e => e.Seq).First();
        Assert.True(log.Losses[0].Seq == newest.Seq && (newest.Nation == null) == (log.Losses[0].Flag == null), "the newest first, its flag");
        Assert.True(log.Losses.Where(r => r.Event == "Ran out of fuel").All(r => r.Placeholder == "AIR" && r.Flag != null), "our aircraft run dry: their placeholder and flag");
        log.OlderCommand.Execute(null);
        Ticks(model, 1);
        LogLine sunk = log.Losses.FirstOrDefault(r => r.ReportVisibility == Visibility.Visible && r.Placeholder != "AIR");
        Assert.True(sunk != null && sunk.Class.Length > 0 && log.CanNewer && !log.CanOlder, $"the older page: the ship sunk in a battle, with Report ({log.Losses.Count} lines)");
        sunk.ReportCommand.Execute(null);
        Assert.True(opened.Count == 1 && opened[0].PlayerSideId == us, "Report opens its battle's report");
        LogLine referenced = log.Losses.FirstOrDefault(r => r.ReferenceCommand != null);
        Assert.True(referenced != null, "a class with its Ref");
        referenced.ReferenceCommand.Execute(null);
        Assert.True(pictures.Opened.Count == 1, "Ref opens the unit reference");
        log.NewerCommand.Execute(null);
        Ticks(model, 1);
        // Kind and nation switches.
        Assert.True(log.KindChoices.Select(c => c.Name).SequenceEqual(new[] { "All", "Ships", "Aircraft", "Ashore" }) && log.KindChoices[0].On, "the kind switch");
        log.KindChoices[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.KindChoices[1].On && !log.KindChoices[0].On && log.Losses.Count == ships + subs && log.Losses.All(r => r.Placeholder != "AIR") && log.PageText == "", $"ships: {log.Losses.Count}");
        log.KindChoices[3].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Losses.Count == state.Log.Losses.Count(e => e.Kind == RecapKind.Land) && (log.Losses.Count > 0 || log.Empty == "None of this kind."), $"ashore: {log.Empty}");
        log.KindChoices[0].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.NationVisibility == Visibility.Visible && log.NationChoices.Count >= 3 && log.NationChoices[0].On, $"the nation switch: {string.Join(", ", log.NationChoices.Select(c => c.Name))}");
        string second = state.Log.Losses.Where(e => e.Nation != null).GroupBy(e => e.Nation).OrderBy(g => g.Count()).First().Key;
        log.NationChoices.First(c => c.Name == VictoryList.NationLabel(second)).Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Losses.Count == state.Log.Losses.Count(e => e.Nation == second) && log.NationChoices.Count(c => c.On) == 1, $"{second}: {log.Losses.Count}");
        log.NationChoices[0].Command.Execute(null);
        Ticks(model, 1);
        // Every sort both ways.
        foreach (var (command, tag, name) in new[] { (log.NameSortCommand, (Func<string>)(() => log.NameTag), "name"), (log.ClassSortCommand, () => log.ClassTag, "class"),
                                                     (log.WhereSortCommand, () => log.WhereTag, "where"), (log.EventSortCommand, () => log.EventTag, "in"), (log.WhenSortCommand, () => log.WhenTag, "when") })
        {
            command.Execute(null);
            Ticks(model, 1);
            string first = tag();
            List<int> once = log.Losses.Select(r => r.Seq).ToList();
            command.Execute(null);
            Ticks(model, 1);
            Assert.True(first != null && tag() != null && first != tag() && log.WhenTag == (name == "when" ? tag() : null), $"by {name} both ways ({first}, {tag()})");
            if (name == "name")
            {
                List<string> names = log.Losses.Select(r => r.Name).ToList();
                Assert.True(first == "up" && names.Zip(names.Skip(1), (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase) >= 0).All(x => x), $"by name Z-A: {string.Join(", ", names.Take(4))}");
            }
            Assert.True(!once.SequenceEqual(log.Losses.Select(r => r.Seq)) || once.Count < 2, $"by {name}: the other way changed the order");
        }
        Assert.True(log.WhenTag == "up", "back to When, the other way: oldest first");
        log.WhenSortCommand.Execute(null);
        Ticks(model, 1);
        // A loss with the clock held: on top, counted.
        var (g, h) = Warship(sim, us, null, new HashSet<Hull>());
        int lossesBefore = state.Log.Losses.Count;
        CampaignLogs.ShipLost(state, sim.Catalog, g, h, "No way out of port", "Sasebo");
        g.Ships.Remove(h);
        Ticks(model, 1);
        Assert.True(log.WhenTag == "down" && log.Losses[0].Name == h.Name && log.Losses[0].Event == "No way out of port" && model.LossesTab.Count == $"{lossesBefore + 1}"
                    && model.Header[0].Value == $"{ships + subs + 1}", $"a loss, the clock held: {log.Losses[0].Name}, {model.Header[0].Value}");

        // Kills: the credit, the enemy's nations.
        model.KillsTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(log.Kills.Count == state.Log.Kills.Count && log.Kills.All(r => r.Credit.Length > 0) && log.Kills.Count(r => r.ReportVisibility == Visibility.Visible) == log.Kills.Count
                    && model.Header.Context.StartsWith("The enemy's losses to us"), $"the kills: {log.Kills.Count}");
        Assert.True(log.NationChoices.Count == 3 && log.KindChoices.Count == 4 && log.KindChoices[0].On, $"the enemy's two nations: {string.Join(", ", log.NationChoices.Select(c => c.Name))}");
        log.NationChoices[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Kills.Count == 1, $"one nation's kill: {log.Kills.Count}");
        log.CreditSortCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(log.CreditTag == "up" && log.WhenTag == null, "by credit");
        log.NationChoices[0].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Kills.Count == state.Log.Kills.Count, "all again");

        // Honours: ranked, without Ashore; by battles and by name.
        model.HonoursTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(log.Honours.Count == state.Log.Honours.Count && log.Honours[0].Rank == "1" && log.KillsTag == "down" && log.KindChoices.Count == 3
                    && model.Header[0].Key == "UNITS" && model.Header[0].Value == $"{state.Log.Honours.Count}", $"the honours: {log.Honours.Count}, {model.Header[0].Value}");
        Assert.True(log.Honours.Any(r => r.Lost && r.Status.StartsWith("sunk ")) && log.Honours.Any(r => !r.Lost), "afloat and sunk");
        Assert.True(log.Honours.All(r => r.Profile != null || r.Placeholder.Length > 0), "each its picture or placeholder");
        // (An older save's record without its unit file and nation gets them when it fights again: the kept row follows.)
        HonoursLine kept = log.Honours.First(r => r.Flag != null);
        UnitHonours record = state.Log.Honours[kept.Key];
        string keptIni = record.UnitIni, keptNation = record.Nation;
        record.UnitIni = record.Nation = null;
        state.Log.Version++;
        Ticks(model, 1);
        Assert.True(log.Honours.Contains(kept) && kept.Flag == null && kept.Profile == null && kept.ReferenceCommand == null, "an older save's record: the placeholder, no flag");
        record.UnitIni = keptIni;
        record.Nation = keptNation;
        state.Log.Version++;
        Ticks(model, 1);
        Assert.True(log.Honours.Contains(kept) && kept.Flag != null && kept.Placeholder.Length > 0, "given them again: its flag back");
        log.BattlesSortCommand.Execute(null);
        Ticks(model, 1);
        List<int> battles = log.Honours.Select(r => int.Parse(r.Battles)).ToList();
        Assert.True(log.BattlesTag == "down" && battles.Zip(battles.Skip(1), (a, b) => a >= b).All(x => x), $"by battles: {string.Join(" ", battles)}");
        // ((Every head sorts) Class A-Z, weapons fired most first, NOW afloat first then the first lost; each both ways.)
        List<UnitHonours> records = state.Log.Honours.Values.ToList();
        foreach (var (command, tag, firstTag, ordered) in new[]
                 {
                     (log.ClassSortCommand, (Func<string>)(() => log.ClassTag), "up",
                      (Func<List<HonoursLine>, bool>)(rs => rs.Zip(rs.Skip(1), (a, b) => string.Compare(a.Class, b.Class, StringComparison.OrdinalIgnoreCase) <= 0).All(x => x))),
                     (log.WeaponsSortCommand, () => log.WeaponsTag, "down",
                      rs => rs.Select(r => VictoryList.Fired(records.Single(h => h.Key == r.Key))).Zip(rs.Skip(1).Select(r => VictoryList.Fired(records.Single(h => h.Key == r.Key))), (a, b) => a >= b).All(x => x)),
                     (log.NowSortCommand, () => log.NowTag, "up",
                      rs => rs.Select(r => records.Single(h => h.Key == r.Key).LostAt ?? DateTime.MinValue).Zip(rs.Skip(1).Select(r => records.Single(h => h.Key == r.Key).LostAt ?? DateTime.MinValue), (a, b) => a <= b).All(x => x)),
                     (log.NameSortCommand, () => log.NameTag, "up",
                      rs => rs.Zip(rs.Skip(1), (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) <= 0).All(x => x)),
                 })
        {
            command.Execute(null);
            Ticks(model, 1);
            List<HonoursLine> once = log.Honours.ToList();
            Assert.True(tag() == firstTag && ordered(once) && log.KillsTag == null, $"honours by {firstTag}: {tag()}, {string.Join(" | ", once.Select(r => $"{r.Name} {r.Class} {r.Status}"))}");
            command.Execute(null);
            Ticks(model, 1);
            Assert.True(tag() != null && tag() != firstTag && log.Honours.Count == once.Count, $"and the other way: {tag()}");
        }
        log.NameSortCommand.Execute(null);
        Ticks(model, 1);
        log.KindChoices[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Honours.All(r => r.Placeholder == "AIR"), "aircraft only");
        log.KindChoices[0].Command.Execute(null);
        log.KillsSortCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(log.KillsTag == "down" && log.Honours[0].Rank == "1", "by kills again");

        // Battles: the result tags, Report, the kind switch, the sorts.
        model.BattlesTab.Command.Execute(null);
        Ticks(model, 2);
        List<BattleReport> ourReports = state.Reports.Where(r => r.PlayerSideId == us && r.Player != null).ToList();
        int fought = ourReports.Count(r => !r.IsStrike), strikes = ourReports.Count(r => r.IsStrike);
        Assert.True(log.Battles.Count == ourReports.Count && fought >= 2 && log.Battles.All(b => new[] { "VICTORY", "DEFEAT", "DRAW", "STRIKE" }.Contains(b.Result))
                    && log.KindChoices.Select(c => c.Name).SequenceEqual(new[] { "All", "Battles", "Air strikes" })
                    && log.NationVisibility == Visibility.Collapsed && model.Header[0].Key == "BATTLES" && model.Header[0].Value == $"{state.War.Battles}", $"the battles: {log.Battles.Count}");
        log.Battles[0].ReportCommand.Execute(null);
        Assert.True(opened.Count == 2, "Report");
        log.KindChoices[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Battles.Count == strikes && (strikes > 0 || log.Empty == "None of this kind.") && log.Battles.All(b => b.Result == "STRIKE"), $"the air strikes: {strikes}");
        log.KindChoices[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(log.Battles.Count == fought && log.Battles.All(b => b.Result != "STRIKE"), "the battles");
        // (LOST: ours most first.)
        log.LostSortCommand.Execute(null);
        Ticks(model, 1);
        List<int> lostCounts = log.Battles.Select(b => int.Parse(b.Lost.Split(' ')[1])).ToList();
        Assert.True(log.LostTag == "down" && lostCounts.Zip(lostCounts.Skip(1), (a, b) => a >= b).All(x => x) && lostCounts.Distinct().Count() > 1,
                    $"by our losses: {string.Join(" / ", log.Battles.Select(b => b.Lost))}");
        foreach (var (command, tag) in new[] { (log.NameSortCommand, (Func<string>)(() => log.NameTag)), (log.ResultSortCommand, () => log.ResultTag), (log.LostSortCommand, () => log.LostTag),
                                               (log.WhenSortCommand, () => log.WhenTag) })
        {
            command.Execute(null);
            Ticks(model, 1);
            string first = tag();
            command.Execute(null);
            Ticks(model, 1);
            Assert.True(first != null && tag() != null && first != tag() && log.Battles.Count == fought, $"a battles sort both ways ({first}, {tag()})");
        }
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks on Battles rebuilt {model.Builds - builds} parts");

        // --- A loss line's report no longer kept (the clock held): its row keeps its place, its Report gone ---------------
        model.LossesTab.Command.Execute(null);
        Ticks(model, 1);
        log.OlderCommand.Execute(null);
        Ticks(model, 1);
        LogLine reported = log.Losses.First(r => r.ReportVisibility == Visibility.Visible);
        state.Reports.RemoveAll(r => r.EngagementId == reported.Engagement);
        Ticks(model, 1);
        Assert.True(log.Losses.Contains(reported) && reported.ReportVisibility == Visibility.Collapsed && reported.ReportCommand == null, "its report gone: no Report");
        log.NewerCommand.Execute(null);
        Ticks(model, 1);

        // --- Back to War will, the war decided; closed while the campaign runs on, reopened on each tab --------------------------------
        model.FirstTab.Command.Execute(null);
        Ticks(model, 1);
        Assert.True(WarEnding.Accept(state) == null && state.Decided, "(our terms accepted)");
        Ticks(model, 1);
        Assert.True(model.Header.Context.StartsWith("War will · ") && model.Header.Context.Contains(WarEnding.Name(WarEnding.TierOf(state, us))) && model.Header[2].Value == "over"
                    && will.OfferTermsVisibility == Visibility.Collapsed && model.Header[3].Value == "frozen" && will.Talks.StartsWith("The war is over"), $"decided: {model.Header.Context}; {will.Talks}");
        Run(sim, 180);
        foreach (PanelTab tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Ticks(model, 2);
        }
        model.FirstTab.Command.Execute(null);
        Ticks(model, 2);
        lookups = pictures.Lookups;
        builds = model.Builds;
        Ticks(model, 5);
        Assert.True(pictures.Lookups == lookups && model.Builds == builds, "reopened: nothing rebuilt per tick");
        NothingLogged("the window's run");
    }

    public static void TheRealWindowRunsOnTheClassicRules()
    {
        CampaignSim sim = NewSim(newRules: false);
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        Run(sim, 60);
        var shown = new List<string>();
        var model = new VictoryPanelViewModel(sim, new Pictures(sim.Catalog), p => shown.Add("centre"));
        Ticks(model, 3);
        var (held, needed) = Victory.Progress(state, us);
        Assert.True(model.FirstTab.Name == "Objectives" && model.ObjectivesVisibility == Visibility.Visible && model.WarWillVisibility == Visibility.Collapsed
                    && model.Our != null && model.Their != null && model.Our.Progress.StartsWith($"{held} of {needed} held"), $"the objectives: {model.Our?.Progress}");
        Assert.True(model.Header.Context.StartsWith("Objectives · ") && model.Header[0].Key == "OURS" && model.Header[0].Value == $"{held} / {needed}" && model.Header[1].Key == "THEIRS"
                    && model.Header[2].Key == "", $"the boxes: {model.Header[0].Value}");
        Assert.True(model.Our.Bases.Count == Victory.ToTake(state, us).Count && model.Our.Bases.All(b => b.ShowCommand != null), "the bases still to take");
        model.Our.Bases[0].ShowCommand.Execute(null);
        Assert.True(shown.Count == 1, "Show");
        int builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks rebuilt {model.Builds - builds} parts");
        // A base changing hands, the clock held.
        Fight(sim, out BaseDefinition lost);
        Ticks(model, 1);
        var (heldTheirs, neededTheirs) = Victory.Progress(state, them);
        Assert.True(model.Their.Progress.StartsWith($"{heldTheirs} of {neededTheirs} held") && model.Header[1].Value == $"{heldTheirs} / {neededTheirs}"
                    && model.Their.Bases.All(b => b.Name != lost.name) && model.BattlesTab.Count == "2", $"the base lost: {model.Their.Progress}");
        foreach (PanelTab tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Ticks(model, 2);
        }
        Assert.True(model.Log.Battles.Count == 2, "the classic campaign's battles");
        model.FirstTab.Command.Execute(null);
        Ticks(model, 2);
        Run(sim, 60);
        Ticks(model, 2);
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"reopened, idle ticks rebuilt {model.Builds - builds} parts");
        NothingLogged("the classic window's run");
    }

    // ((Rework Q1.4, as Q1.3's) The window parsed by the game's own Noesis as the game parses it (its includes put in, Core/Data/XamlInclude),
    // bound to the real view model over a live campaign with battles fought, and laid out on every tab at the narrowest window (1100 x 560) and
    // the widest (1824 x 900), both rules: no parse error, no exception, every text whole or trimmed, every switch and button whole, every
    // column inside the window; the chart's lines as wide as the plot.
    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("VictoryWindow.xaml"), Read);
        foreach (bool newRules in new[] { true, false })
        {
            CampaignSim sim = NewSim(newRules);
            Run(sim, 60);
            Fight(sim, out _);
            if (newRules)
                WarWill.TestShift(sim.State, Enemy(sim.State), -9);
            var model = new VictoryPanelViewModel(sim, new Pictures(sim.Catalog), p => { });
            foreach (var (width, height) in Layout.WindowSizes)
            {
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                Assert.True(root != null, "parsed");
                root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                foreach (PanelTab tab in model.Tabs.Items)
                {
                    tab.Command.Execute(null);
                    Ticks(model, 2);
                    Layout.Settle(view, root, ref time);
                    string at = $"{(newRules ? "new" : "classic")} {tab.Name} at {width}";
                    Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{at}: the window {root.ActualWidth} x {root.ActualHeight}");
                    var texts = Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                    Assert.True(texts.Count > 10, $"{at}: texts measured ({texts.Count})");
                    List<string> cut = texts.Where(t => t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap && t.DesiredSize.Width - t.Margin.Left - t.Margin.Right > t.ActualWidth + 0.5)
                        .Select(t => $"\"{t.Text}\" {t.DesiredSize.Width:0}>{t.ActualWidth:0}").ToList();
                    Assert.True(cut.Count == 0, $"{at}: cut texts: {string.Join("; ", cut.Take(6))}");
                    // (Nor cut by its place's height (a label at the chart's bottom level, a value at its end): no layout clip on a
                    // text or an event's dot shorter or narrower than it.)
                    List<string> clipped = Descendants(root).OfType<FrameworkElement>().Where(e => (e is TextBlock t && !string.IsNullOrEmpty(t.Text) || e is Ellipse) && Shown(e))
                        .Select(e => (Element: e, Clip: VisualTreeHelper.GetClip(e)))
                        .Where(c => c.Clip != null && (c.Clip.Bounds.Height < c.Element.ActualHeight - 0.5 || c.Clip.Bounds.Width < c.Element.ActualWidth - 0.5))
                        .Select(c => $"{(c.Element as TextBlock)?.Text ?? c.Element.GetType().Name} {c.Clip.Bounds.Width:0}x{c.Clip.Bounds.Height:0} of {c.Element.ActualWidth:0}x{c.Element.ActualHeight:0}").ToList();
                    Assert.True(clipped.Count == 0, $"{at}: clipped: {string.Join("; ", clipped.Take(6))}");
                    List<string> squeezed = Descendants(root).OfType<FrameworkElement>().Where(e => (e is Button || e is ItemsControl && !(e is ListBox)) && Shown(e)
                                                                                                  && e.DesiredSize.Width - e.Margin.Left - e.Margin.Right > e.ActualWidth + 0.5)
                        .Select(e => $"{e.GetType().Name} {(e as ContentControl)?.Content} {e.DesiredSize.Width:0}>{e.ActualWidth:0}").ToList();
                    foreach (StackPanel row in Descendants(root).OfType<StackPanel>().Where(p => p.Orientation == Orientation.Horizontal && Shown(p)))
                    {
                        double sum = 0;
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(row); i++)
                            if (VisualTreeHelper.GetChild(row, i) is FrameworkElement child && child.Visibility != Visibility.Collapsed)
                                sum += child.ActualWidth + child.Margin.Left + child.Margin.Right;
                        double place = row.ActualWidth;
                        for (DependencyObject up = VisualTreeHelper.GetParent(row); up is FrameworkElement holder && !(holder is Grid); up = VisualTreeHelper.GetParent(up))
                            place = Math.Min(place, holder.ActualWidth);
                        squeezed.Add(sum > place + 0.5 ? $"a row {sum:0}>{place:0} ({string.Join(" ", Descendants(row).OfType<TextBlock>().Select(t => t.Text).Take(4))})" : null);
                    }
                    squeezed.RemoveAll(s => s == null);
                    Assert.True(squeezed.Count == 0, $"{at}: squeezed: {string.Join("; ", squeezed.Take(6))}");
                    List<ScrollViewer> scrolls = Descendants(root).OfType<ScrollViewer>().Where(Shown).ToList();
                    int columns = tab == model.FirstTab ? 2 : 1;
                    Assert.True(scrolls.Count == columns, $"{at}: its columns ({scrolls.Count})");
                    Assert.True(scrolls.All(s => !Descendants(s).OfType<ScrollViewer>().Any(Shown)), $"{at}: a scroll inside a scroll");
                    foreach (ScrollViewer scroll in scrolls)
                    {
                        Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                        Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualWidth > 300 && scroll.ActualHeight > 100,
                                    $"{at}: a column at {corner.X:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                    }
                    if (tab == model.FirstTab && newRules)
                    {
                        // The chart's lines as wide as the plot (the window's width less the scale and the end labels), its marks along it.
                        List<Noesis.Path> lines = Descendants(root).OfType<Noesis.Path>().Where(p => Shown(p) && p.Stretch == Stretch.Fill && p.ActualWidth > 100).ToList();
                        Assert.True(lines.Count == 3 && lines.All(p => Math.Abs(p.ActualWidth - lines[0].ActualWidth) < 1 && p.ActualWidth > width - 200 && Math.Abs(p.ActualHeight - WarWillPanel.PlotHeight) < 1),
                                    $"{at}: the chart's lines {string.Join(", ", lines.Select(p => $"{p.ActualWidth:0}x{p.ActualHeight:0}"))}");
                        List<Ellipse> dots = Descendants(root).OfType<Ellipse>().Where(e => Shown(e) && e.Width == 9).ToList();
                        Assert.True(dots.Count == model.WarWill.Marks.Count && dots.Count >= 1, $"{at}: the marks ({dots.Count})");
                    }
                    if (tab != model.FirstTab)
                    {
                        // (The heads outside the rows' scroll, as wide as its rows: the scroll's width less its padding (8) and its bar
                        // (a see-through bar of the theme's width beside the heads, shown as the scroll's own is: ComputedVerticalScrollBarVisibility),
                        // the heads' and the rows' 4 each side. (The rows' own width and whether the bar shows are the game theme's ScrollViewer's: the
                        // tests' Noesis has no theme, so the heads' width is checked against the scroll's and the spacer's; the bar's coming and going
                        // is to be seen in the game.)
                        ScrollViewer body = scrolls.Single();
                        string headText = tab == model.LossesTab || tab == model.KillsTab ? "WHERE" : tab == model.HonoursTab ? "KILLS" : "LOST";
                        Button head = Descendants(root).OfType<Button>().Single(b => Shown(b) && b.Content as string == headText);
                        Assert.True(!Descendants(body).Contains(head), $"{at}: the heads outside the scroll");
                        var heads = (FrameworkElement)VisualTreeHelper.GetParent(head);
                        ScrollBar spacer = Descendants(root).OfType<ScrollBar>().Single(b => b.Name == "HeadsSpacer");
                        double bar = spacer.Visibility == Visibility.Visible ? spacer.ActualWidth : 0;
                        Assert.True(body.VerticalScrollBarVisibility == ScrollBarVisibility.Auto && spacer.Visibility == body.ComputedVerticalScrollBarVisibility && spacer.Opacity == 0
                                    && Math.Abs(heads.ActualWidth + 8 + 8 + bar - body.ActualWidth) < 1,
                                    $"{at}: the heads {heads.ActualWidth:0} wide, the scroll {body.ActualWidth:0} ({body.ComputedVerticalScrollBarVisibility}), the spacer {bar:0} ({spacer.Visibility})");
                    }
                    if (tab != model.FirstTab && tab != model.BattlesTab)
                        Assert.True(Descendants(root).OfType<Image>().Any(Shown), $"{at}: the units' pictures and flags");
                }
            }
            model.FirstTab.Command.Execute(null);
        }
        NothingLogged("the window laid out");
    }

    private static bool Shown(UIElement element)
    {
        for (DependencyObject at = element; at != null; at = VisualTreeHelper.GetParent(at))
            if (at is UIElement e && e.Visibility != Visibility.Visible)
                return false;
        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject at)
    {
        int n = VisualTreeHelper.GetChildrenCount(at);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(at, i);
            yield return child;
            foreach (DependencyObject deeper in Descendants(child))
                yield return deeper;
        }
    }

    // Every {Binding a.b} of the Victory window's XAML is a public property of the model it binds to, each element read against its own data
    // context (as the Logistics window's checker): the window's model at the root, the Victory view model under DataContext="{Binding Body}",
    // WarWill and Log under their own, each item template against its items' type, each content template against its content's; the shared
    // header against the Victory view model.
    public static void EveryBindingOfTheVictoryWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "VictoryWindow.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        Type Window = typeof(UiTestRunner);

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(VictoryPanelViewModel);
                if (!Regex.IsMatch(window, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StripWindowViewModel)");
                return null;
            }
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at.Name})");
                    return null;
                }
            }
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        // (A binding to another element, ElementName=, is that element's, not the model's.)
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

        void Template(XElement template, Type type, string where)
        {
            if (template == null || type == null)
                return;
            checkedTemplates.Add(Key(template) ?? where);
            foreach (XElement child in template.Elements())
                Walk(child, type, where);
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources"))
                return;
            if (local == "DataTemplate")
            {
                Template(e, at, where);
                return;
            }
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where) ?? at;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            if (local == "ContentControl" && e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Content")?.Value == "{Binding}")
                Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), context, $"{where}/.");
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, Window, "VictoryWindow");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(VictoryPanelViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "Picture", "FlagName", "ObjectiveTemplate", "SegmentItem", "TabRow", "KpiBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        Assert.True(checkedTemplates.Count >= 16, $"(the item templates read: {checkedTemplates.Count})");
    }
}
