using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Intel;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using Path = System.IO.Path;

// (Rework P8, package U) The real INTELLIGENCE window's view model
// (IntelWindowViewModel, its chart texture, window host and the game's pictures stood in: IntelStandIns.cs) over East Asia 1985 under the fog:
// - ORDER OF BATTLE: an enemy admiral whose flagship our group sank is struck through with a LOST tag in place of his bars (as a captured one),
//   and his dossier reads LOST, "Lost with <ship>, <date>" beside a grey diamond, the reason, "closed <date>" beside "Record against us", the
//   loss first in his career, the closed traits note and unknown cards; one met and not lost as before, with the new traits note;
// - SATELLITES: no EMCON advice box or buttons any more (gone from the model and the view), the ELINT row's shorter words, the last passes'
//   reports with no "Shown as a warning" tail;
// - the window parsed and laid out by the game's Noesis with the model as its data context on both tabs; every binding the changes added is
//   a public member of its row or model; nothing logged.
internal static class IntelScreensTests
{
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    public static void MultiplayerIntelligenceRefreshesAnOpenBoardWithoutLosingItsSelection()
    {
        var host = World();
        var state = host.State;
        var intel = state.IntelOf(state.PlayerSideId);
        intel.Contacts.Clear();
        intel.Datums.Clear();
        intel.Reveals.Clear();
        intel.ReportAreas.Clear();
        var guest = World();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var updates = new MapUpdates();
        void Sync()
        {
            var message = updates.Publish(link.Capture("Map", true, 0));
            Assert.True(seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(message))), "map verified");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }
        Sync();
        var panel = new IntelWindowViewModel(guest, _ => { });
        panel.Refresh();
        Assert.True(panel.Contacts.Count == 0, "no initial sightings");
        var enemies = state.TaskForces.Where(t => t.SideId != state.PlayerSideId && t.Ships.Count > 0).Take(2).ToList();
        foreach (var target in enemies)
        {
            var contact = new Contact { MoverId = target.Id, Position = new GeoPoint(26 + intel.Contacts.Count, 135),
                Kind = ContactKind.Surface, Count = target.Ships.Count, LastSeen = state.Now };
            contact.Remember(target);
            intel.Contacts[target.Id] = contact;
        }
        Sync();
        panel.Refresh();
        Assert.True(panel.Contacts.Count == 2, "an open board sees new intelligence");
        panel.Contacts[1].SelectCommand.Execute(null);
        var label = panel.Contacts[1].Label;
        Sync();
        panel.Refresh();
        Assert.True(panel.Contacts[1].Selected && panel.Contacts[1].Label == label, "contact selection retained");
        intel.Contacts.Clear();
        var (officer, _, _) = SinkHisFlagship(host);
        Sync();
        panel.Refresh();
        Assert.True(panel.Contacts.Count == IntelBoard.Contacts(host).Count, "old observations removed");
        var ours = IntelBoard.Orbat(state);
        var theirs = IntelBoard.Orbat(guest.State);
        Assert.True(ours.Any(row => row.Kind == EnemyPost.FleetKind) &&
            ours.Select(x => (x.Name, x.Depth, x.Line, x.PersonId, x.Lost, x.TraitsAll))
                .SequenceEqual(theirs.Select(x => (x.Name, x.Depth, x.Line, x.PersonId, x.Lost, x.TraitsAll))),
            "only the known public hierarchy, loss and trait counts");
        var report = IntelBoard.DossierOf(state, officer.Id);
        var copy = IntelBoard.DossierOf(guest.State, officer.Id);
        Assert.True(report.Lost && copy.Lost && report.StatusLine == copy.StatusLine && report.Unknown == copy.Unknown,
            "the known loss is shown without an enemy roster");
    }

    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: true);
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static void Clean()
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
    }

    // ((Rework P8, package U) One binding slip older than P8 is set aside here, untouched as not part of P8's screens: the timeline's hour
    // ticks (TimelineTick) have no Top for the plot's Canvas.Top (they sit at the top either way); left for a later fix.)
    // (And as StartSavesViewModelTests.ForgetFallbackScroll: the tests' Noesis has no theme, its fallback ScrollViewer, before Layout.Settle puts
    // the template on, says it can't virtualize; the game's theme passes CanContentScroll on.)
    private static bool Older(string problem) => problem.Contains("TimelineTick") || problem.Contains("Virtualization disabled");

    private static void NothingLogged(string what)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            List<string> left = DynamicCampaignMod.Plugin.Problems.Where(p => !Older(p)).ToList();
            Assert.True(left.Count == 0, $"{what}: nothing logged ({string.Join(" / ", left.Take(4))})");
        }
    }

    // A red group's commander met in a battle with our group, his flagship sunk: lost (Sim/EnemyCommanders.AfterBattle).
    private static (CommanderPerson Him, string Ship, TaskForce Ours) SinkHisFlagship(CampaignSim sim)
    {
        CampaignState state = sim.State;
        TaskForce enemy = state.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(state, t.Id) != null && t.Ships.Count >= 2);
        TaskForce ours = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count >= 1);
        CommanderPerson him = EnemyCommanders.OfGroup(state, enemy.Id);
        Hull flagship = enemy.Ships.First(h => h.Id == EnemyCommanders.Of(state).PostOfGroup(enemy.Id).FlagshipHullId);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 99001, Point = enemy.Position, PlayerSideId = "blue", EnemySideId = "red", At = state.Now } };
        plan.Units.Add(new BattleUnit { Tag = "e1", SideId = "red", TaskForce = enemy, Hull = flagship, UnitIni = flagship.UnitIni, Kind = BattleUnitKind.Ship });
        plan.Units.Add(new BattleUnit { Tag = "o1", SideId = "blue", TaskForce = ours, Hull = ours.Ships[0], UnitIni = ours.Ships[0].UnitIni, Kind = BattleUnitKind.Ship });
        EnemyCommanders.AfterBattle(state, sim.Catalog, plan, new HashSet<string> { "e1" });
        return (him, flagship.Name ?? sim.Catalog.DisplayName(flagship.UnitIni), ours);
    }

    private static Visibility V(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    // The order of battle and the dossier of a lost admiral, through the real model: his row struck through with LOST, no
    // bars; selected, his dossier closed. Another commander met (not lost) as before, with "some shape his choices, none his strength".
    public static void ALostAdmiralShowsAsLost()
    {
        Clean();
        CampaignSim sim = World();
        var (him, ship, ours) = SinkHisFlagship(sim);
        // Another man met by a report, not lost.
        EnemyPost fleet = EnemyCommanders.Of(sim.State).Posts.First(p => p.Kind == EnemyPost.FleetKind && p.SideId == "red");
        CommanderPerson admiral = EnemyCommanders.PersonOf(sim.State, fleet);
        IntelReports.Meet(sim.State, "blue", admiral, "report B2", fleet.Title);
        var vm = new IntelWindowViewModel(sim, _ => { });
        vm.ChooseTab(3);
        OrbatRow lost = vm.Orbat.Single(r => r.PersonId == him.Id);
        Assert.True(lost.LostVisibility == Visibility.Visible && lost.StruckVisibility == Visibility.Visible && lost.CapturedVisibility == Visibility.Collapsed
                    && lost.BarsVisibility == Visibility.Collapsed, "his row: struck through, LOST in place of his bars");
        foreach (OrbatRow other in vm.Orbat.Where(r => r.PersonId != him.Id))
            Assert.True(other.LostVisibility == Visibility.Collapsed && other.StruckVisibility == other.CapturedVisibility, $"{other.Name}: not LOST");
        // His dossier.
        lost.SelectCommand.Execute(null);
        string day = TimeText.Day(sim.State.Now);
        Assert.True(vm.DossierStatus == "LOST" && vm.DossierStatusLine == $"Lost with {ship}, {day} {sim.State.Now.Year}", $"{vm.DossierStatus} · {vm.DossierStatusLine}");
        Assert.True(vm.DossierCaptureNote == "his flagship was sunk and he was not among the survivors we picked up", vm.DossierCaptureNote);
        Assert.True(vm.DossierClosed == $"closed {day}" && vm.DossierClosedVisibility == Visibility.Visible, vm.DossierClosed);
        Assert.True(vm.DossierStatusMark == IntelInk.Faint && vm.DossierStatusInk == IntelInk.Unverified, "the status in grey, its diamond grey");
        Assert.True(vm.DossierCareer[0].When == day && vm.DossierCareer[0].What == $"Lost with {ship}" && vm.DossierCareer[0].Note.StartsWith($"sunk by {ours.Name}, "),
            $"{vm.DossierCareer[0].When} | {vm.DossierCareer[0].What} | {vm.DossierCareer[0].Note}");
        Assert.True(vm.DossierTraitsNote.EndsWith("; the record is closed"), vm.DossierTraitsNote);
        TraitRow firstUnknown = vm.DossierTraits.FirstOrDefault(t => t.Name == "?");
        Assert.True(firstUnknown != null && firstUnknown.Text == "The record is closed: nothing more will be learnt.", firstUnknown?.Text);
        // The other man: as before.
        vm.Orbat.First(r => r.PersonId == admiral.Id).SelectCommand.Execute(null);
        Assert.True(vm.DossierStatus == "NOT CAPTURED" && vm.DossierClosedVisibility == Visibility.Collapsed && vm.DossierStatusMark != IntelInk.Faint
                    && vm.DossierTraitsNote.EndsWith("; some shape his choices, none his strength"), $"not lost: {vm.DossierStatus} · {vm.DossierTraitsNote}");
        NothingLogged("the order of battle");
    }

    // (No EMCON advice box, no 'EMCON Off' buttons) An enemy ELINT pass coming over our radiating group, the
    // case the box was shown for: the model has no box, no buttons, no advice; the ELINT row reads "hears radiating groups and radar sites" and
    // "radiating groups are heard"; a pass reported has its own words only, no "Shown as a warning".
    public static void TheSatellitesTabGivesNoEmconAdvice()
    {
        Clean();
        CampaignSim sim = World();
        TaskForce desron = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0 && t.Ships.All(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
        sim.Orders.Sortie(desron);
        desron.Emcon = EmconSetting.Full;
        var vm = new IntelWindowViewModel(sim, _ => { });
        foreach (string gone in new[] { "EmconVisibility", "EmconText", "EmconButtons", "SatelliteGlyph" })
            Assert.True(typeof(IntelWindowViewModel).GetProperty(gone) == null, $"no {gone} on the model");
        vm.ChooseTab(2);
        foreach (PassRow row in vm.Passes)
            Assert.True(!(row.Sees ?? "").Contains("EMCON") && !(row.OverNote ?? "").Contains("EMCON Off"), $"{row.Name}: no EMCON advice ({row.Sees} | {row.OverNote})");
        foreach (PassRow row in vm.Passes.Where(r => r.KindName == "ELINT"))
            Assert.True(row.Sees == "hears radiating groups and radar sites", row.Sees);
        // A day on: the enemy's passes reported; their lines in "Last passes" as told.
        for (int i = 0; i < 24 * 6; i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        vm.Refresh();
        Assert.True(sim.Satellites.Recent.Any(r => !r.Pass.Player), "(an enemy pass reported in the day)");
        foreach (RecentRow row in vm.Recent)
            Assert.True(!row.Text.Contains("Shown as a warning") && !row.Text.Contains("EMCON") && !row.Text.Contains("may know"), row.Text);
        NothingLogged("the satellites");
    }

    // (1.0.1 sat-globe) SATELLITES' pass tracks on a small globe centred on the theatre: each chosen pass along its
    // orbit inside the disc, our groups' rings on the near side, the labels pushed apart, the selected pass orange, bold and drawn last; made again
    // only when the chosen passes change; the TIME column's day on its own line; the strip to the hour after now + 24 h.
    public static void ThePassTracksOnAGlobe()
    {
        Clean();
        CampaignSim sim = World();
        // (The day's orbits worked out by the watch's first step.)
        sim.Advance(sim.State.Now.AddMinutes(10));
        var vm = new IntelWindowViewModel(sim, _ => { });
        vm.ChooseTab(2);
        vm.Refresh();
        Assert.True(vm.DiscClip != null && vm.TheatreClip != null && vm.GlobeWidth == 720 && vm.GlobeHeight == 380, "the globe's clips");
        Assert.True(vm.Passes.Count > 0 && vm.TrackLines.Count > 0, $"passes drawn ({vm.Passes.Count}, {vm.TrackLines.Count})");
        OrthoGlobe g = OrthoGlobe.For(sim.State.Definition.bounds);
        foreach (ChartLine line in vm.TrackLines)
        {
            Rect r = line.Data.Bounds;
            Assert.True(r.Left >= g.Cx - g.R - 1 && r.Right <= g.Cx + g.R + 1 && r.Top >= g.Cy - g.R - 1 && r.Bottom <= g.Cy + g.R + 1, $"inside the disc ({r})");
        }
        // (Rim to rim: a band reaches well beyond the theatre's outline.)
        Rect theatre = vm.TheatreClip.Bounds;
        Assert.True(vm.TrackLines.Any(l => l.Data.Bounds.Top < theatre.Top - 5 || l.Data.Bounds.Bottom > theatre.Bottom + 5 || l.Data.Bounds.Left < theatre.Left - 5 || l.Data.Bounds.Right > theatre.Right + 5),
                    "an orbit beyond the theatre");
        foreach (ChartMark ring in vm.OurRings)
            Assert.True(Math.Pow(ring.Left + 4 - g.Cx, 2) + Math.Pow(ring.Top + 4 - g.Cy, 2) <= g.R * g.R + 1, "a ring on the near side");
        List<ChartMark> names = vm.TrackMarks.Where(m => !string.IsNullOrEmpty(m.Text)).ToList();
        for (int i = 0; i < names.Count; i++)
            for (int j = i + 1; j < names.Count; j++)
            {
                ChartMark a = names[i], b = names[j];
                double wa = 18 + a.Text.Length * 7.3, wb = 18 + b.Text.Length * 7.3;
                bool overlap = a.Left < b.Left + wb && b.Left < a.Left + wa && Math.Abs(a.Top - b.Top) < 17 - 0.5;
                Assert.True(!overlap, $"labels apart: {a.Text} at {a.Left:0},{a.Top:0} / {b.Text} at {b.Left:0},{b.Top:0}");
            }
        // Drawn again only when the passes shown change.
        ChartLine first = vm.TrackLines[0];
        vm.Refresh();
        Assert.True(ReferenceEquals(vm.TrackLines[0], first), "not drawn again on a refresh");
        PassRow pick = vm.Passes[0];
        pick.SelectCommand.Execute(null);
        Assert.True(!ReferenceEquals(vm.TrackLines[0], first), "drawn again for a selection");
        ChartLine last = vm.TrackLines[vm.TrackLines.Count - 1];
        Assert.True(ReferenceEquals(last.Ink, IntelInk.Orange) && last.Thickness > 2, "the selected pass orange, bold, drawn last");
        Assert.True(vm.TrackMarks.Any(m => m.Text.StartsWith(pick.Name) && ReferenceEquals(m.Ink, IntelInk.Orange) && m.Weight == FontWeights.Bold), "its name orange and bold");
        // The two small fixes.
        foreach (PassRow row in vm.Passes)
            Assert.True(row.Until.StartsWith("to ") && !row.Until.Contains("·") && (row.DayVisibility == Visibility.Visible) == !string.IsNullOrEmpty(row.Day), $"{row.Until} / {row.Day}");
        DateTime hour = new DateTime(1985, 7, 1, 1, 0, 0, DateTimeKind.Utc);
        Assert.True(IntelWindowViewModel.TimelineHours(hour) == 24 && IntelWindowViewModel.TimelineHours(hour.AddMinutes(58)) == 25, "the strip: 24 h on the hour, else to the hour after now + 24 h");
        foreach (TimelineMark mark in vm.TimelineMarks)
            Assert.True(mark.Left + 7 <= IntelWindowViewModel.TimelineWidth + 0.5, $"a pass on the strip ({mark.Left + 7:0})");
        NothingLogged("the globe");
    }

    // ((Rework P8, package T7) An enemy admiral met, two of his traits known (Aggressive by battle, Submariner by a C3 report),
    // one not: in the real model's dossier their cards read the trait's name, its kind and the one enemy line; a neutral trait its own line; the
    // unknown card "?" with nothing of a style; the order of battle still names the known traits.
    public static void AnEnemyTraitCardShowsItsOneLine()
    {
        Clean();
        CampaignSim sim = World();
        EnemyPost sector = EnemyCommanders.Of(sim.State).Posts.First(p => p.Kind == EnemyPost.SectorKind && p.SideId == "red" && EnemyCommanders.PersonOf(sim.State, p) != null);
        CommanderPerson him = EnemyCommanders.PersonOf(sim.State, sector);
        him.Personality.Clear();
        him.Flaws.Clear();
        him.Personality.Add("aggressive");
        him.Personality.Add("submariner");
        him.Flaws.Add("political");
        IntelReports.Meet(sim.State, "blue", him, "battle", sector.Title);
        IntelReports.Learn(sim.State, "blue", him, "aggressive", "battle", null, true);
        IntelReports.Learn(sim.State, "blue", him, "submariner", "report", "C3", true);
        var vm = new IntelWindowViewModel(sim, _ => { });
        vm.ChooseTab(3);
        OrbatRow row = vm.Orbat.First(r => r.PersonId == him.Id);
        row.SelectCommand.Execute(null);
        List<TraitRow> cards = vm.DossierTraits.ToList();
        Assert.True(cards.Count == 3, $"(three cards: {string.Join(" | ", cards.Select(c => c.Name))})");
        Assert.True(cards[0].Name == "Aggressive" && cards[0].Kind == "Personality" && cards[0].Text == "Bold: opens with combined attacks and air raids.", $"{cards[0].Name} · {cards[0].Kind} · {cards[0].Text}");
        Assert.True(cards[1].Name == "Submariner" && cards[1].Text == "Sends boats: his answers come more often as submarines.", $"{cards[1].Name} · {cards[1].Text}");
        Assert.True(cards[2].Name == "?" && !cards[2].Text.Contains("Bold") && !cards[2].Text.Contains("Careful") && !cards[2].Text.Contains("boats"), $"unknown: {cards[2].Text}");
        // A neutral trait learnt: its own line.
        IntelReports.Learn(sim.State, "blue", him, "political", "captured", null, true);
        vm.Refresh();
        vm.Orbat.First(r => r.PersonId == him.Id).SelectCommand.Execute(null);
        Assert.True(vm.DossierTraits[2].Name == "Political" && vm.DossierTraits[2].Text == "Political: watches his superiors; no change in how he comes at you.", vm.DossierTraits[2].Text);
        NothingLogged("the trait cards");
    }

    // ((Rework P8, package T4) A big red group at sea whose commander we have met, a true report about it naming him: its
    // card in REPORTS and its naval message end ", believed to be under <rank short> <name>."; a report about a group whose man we never met names
    // no one.
    public static void AGroupAtSeaCardAndPaperNameTheKnownAdmiral()
    {
        Clean();
        CampaignSim sim = World();
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(sim.State, t.Id) != null && t.Ships.Any(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
        CommanderPerson him = EnemyCommanders.OfGroup(sim.State, group.Id);
        // (A Soviet Kontr-admiral, as view 1's Sokolov: the card reads "R-Adm.", never his navy's long rank.)
        him.Navy = "soviet";
        him.RankKey = "flag1";
        Assert.True(Commanders.RankName(sim.State, him) == "Kontr-admiral", $"(a Soviet Kontr-admiral: {Commanders.RankName(sim.State, him)})");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red" && t != group))
            t.PortId ??= "vladivostok";
        group.PortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(35.0, 141.0);
        IntelReports.Meet(sim.State, "blue", him, "contact");
        IntelReport named = null;
        for (int i = 0; i < 40 && named == null; i++)
            if (sim.GradedReports.Make("blue", "red", new Random(i), "SIGINT", kind: ReportKind.GroupAtSea, grade: (1, 2)) is IntelReport r && r.NamedPersonId == him.Id)
                named = r;
        Assert.True(named != null, "(a report naming him)");
        string clause = $", believed to be under R-Adm. {him.Last}.";
        var vm = new IntelWindowViewModel(sim, _ => { });
        vm.ChooseTab(1);
        ReportRow card = vm.Reports.FirstOrDefault(r => r.Id == named.Id);
        Assert.True(card != null && card.Text.EndsWith(clause) && card.KindName == "GROUP AT SEA", $"the card: {card?.Text}");
        card.SelectCommand.Execute(null);
        // (The naval message is set in capitals.)
        Assert.True(vm.MsgParagraphs.Any(p => p.EndsWith(clause.ToUpperInvariant())), $"the paper: {string.Join(" / ", vm.MsgParagraphs)}");
        Assert.True(vm.Reports.Where(r => r.Id != named.Id).All(r => !r.Text.Contains("believed to be under") || sim.State.IntelReports.Of("blue").Reports.First(x => x.Id == r.Id).NamedPersonId == him.Id),
                    "no other card names anyone else");
        NothingLogged("the named report");
    }

    // The window parsed by the game's Noesis as the mod reads it (its includes expanded), the model as its data context on the ORDER OF BATTLE
    // tab (the lost admiral selected: his LOST tag, the closed note) and on SATELLITES, laid out at its widest; Noesis logs nothing. Every
    // binding the changes added names a public member, the removed ones are gone from the markup.
    public static void TheIntelWindowLoadsWithTheChanges()
    {
        Clean();
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string raw = Read("IntelWindow.xaml");
        foreach (string gone in new[] { "EmconVisibility", "EmconText", "EmconButtons", "SatelliteGlyph" })
            Assert.True(!raw.Contains(gone), $"the markup binds no {gone}");
        foreach (var (name, type) in new[] { ("LostVisibility", typeof(OrbatRow)), ("StruckVisibility", typeof(OrbatRow)), ("DossierClosed", typeof(IntelWindowViewModel)),
                     ("DossierClosedVisibility", typeof(IntelWindowViewModel)), ("DossierStatusMark", typeof(IntelWindowViewModel)) })
        {
            Assert.True(raw.Contains($"{{Binding {name}}}"), $"the markup binds {name}");
            Assert.True(type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) != null, $"{type.Name}.{name} public");
        }
        Assert.True(raw.Contains("{Binding DataContext.CareerNoteWidth,") && typeof(IntelWindowViewModel).GetProperty("CareerNoteWidth") != null, "the career note's width bound");
        Assert.True(Regex.IsMatch(raw, @"<Border Style=""\{StaticResource Tag\}"" Visibility=""\{Binding LostVisibility\}""><TextBlock Text=""LOST"" FontSize=""10""/></Border>"),
            "LOST in the dossier's own tag style");
        CampaignSim sim = World();
        CommanderPerson him = SinkHisFlagship(sim).Him;
        var vm = new IntelWindowViewModel(sim, _ => { });
        foreach (var (width, height) in Layout.WindowSizes)
            foreach (int tab in new[] { 3, 2 })
            {
                // (The model sized to that room, as the window host gives it: IntelStandIns' WindowService.)
                WindowService.Width = (float)width + 24;
                WindowService.ContentHeight = (float)height;
                vm.ChooseTab(tab);
                vm.Refresh();
                if (tab == 3)
                    vm.Orbat.Single(r => r.PersonId == him.Id).SelectCommand.Execute(null);
                Assert.True(vm.ViewWidth == width && vm.ViewHeight == height, $"(sized {vm.ViewWidth} x {vm.ViewHeight})");
                var root = GUI.ParseXaml(XamlInclude.Expand(raw, Read)) as FrameworkElement;
                Assert.True(root != null, "parsed");
                root.DataContext = vm;
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                Layout.Settle(view, root, ref time);
                string at = $"tab {tab} at {width} x {height}";
                Assert.True(root.ActualWidth > 0, $"{at}: laid out");
                // (The shared checks at the widest; at the narrowest the order of battle's "Commands" switch was cut by 5 px before P8 (left for
                // a later fix), so there only what P8 shows is checked whole.)
                if (width == Layout.WindowSizes.Max(s => s.Width))
                    Layout.Check(root, at);
                else
                {
                    List<string> ours = Layout.Clipped(root).Where(c => c.StartsWith("LOST") || c.StartsWith("closed ") || c.StartsWith("Lost with ") || c.StartsWith("hears radiating")
                                                                         || c.StartsWith("radiating groups")).ToList();
                    Assert.True(ours.Count == 0, $"{at}: clipped: {string.Join("; ", ours)}");
                }
                List<string> shown = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text).ToList();
                if (tab == 3)
                    Assert.True(shown.Count(t => t == "LOST") >= 2 && shown.Any(t => t.StartsWith("closed ")) && shown.Any(t => t.StartsWith("Lost with ")) && !shown.Contains("NOT CAPTURED"),
                        $"{at}: LOST in the list and on the dossier, the record closed ({shown.Count(t => t == "LOST")} LOST; {string.Join(" | ", shown.Where(t => t.StartsWith("closed") || t.StartsWith("Lost") || t.Contains("CAPTURED")))})");
                else
                {
                    Assert.True(!shown.Any(t => t.Contains("EMCON Off") || t.Contains("EMCON before")), $"{at}: no EMCON advice shown");
                    // ((1.0.1 sat-globe) The globe's legend shown whole, the TIME column's day on its own line (never "· 2…").)
                    foreach (string legend in new[] { "over the theatre: the part that reports", "beyond it: the rest of the orbit", "our groups at sea" })
                        Assert.True(shown.Contains(legend) && !Layout.Clipped(root).Contains(legend), $"{at}: the legend's \"{legend}\"");
                    Assert.True(!shown.Any(t => t.StartsWith("to ") && t.Contains(" · ")), $"{at}: the day off the Until line");
                }
            }
        WindowService.Width = 1920f;
        WindowService.ContentHeight = 900f;
        NothingLogged("the window");
    }
}
