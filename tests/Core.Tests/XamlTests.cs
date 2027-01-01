using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// The UI's XAML files (embedded and parsed by Noesis only in the game): every one well-formed XML, so a broken tag is
// caught here rather than as an empty panel in game (0.21.1); and (0.22) what the newcomer fixes rely on.
internal static class XamlTests
{
    private static string UiRoot => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));

    // ((Rework F4b) As the game reads it: its shared parts put in (Core/Data/XamlInclude, "<!-- include: CommanderCard.xaml -->").)
    private static XDocument Load(string relative) =>
        XDocument.Parse(DynamicCampaignMod.Core.Data.XamlInclude.Expand(File.ReadAllText(Path.Combine(UiRoot, relative)), Part));

    // A shared part's text by its file name, anywhere under the UI's folder; null when there is none.
    private static string Part(string name) =>
        Directory.GetFiles(UiRoot, name, SearchOption.AllDirectories).FirstOrDefault() is string file ? File.ReadAllText(file) : null;

    private static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    // ((Rework F4b) A copy without the commander's card (its bindings are its own view model's), its "{Binding Card}" kept on an empty element.)
    private static XElement WithoutCard(XElement element)
    {
        var copy = new XElement(element);
        foreach (XElement card in copy.Descendants().Where(e => Attr(e, "DataContext") == "{Binding Card}").ToList())
            card.ReplaceWith(new XElement(card.Name, new XAttribute("DataContext", "{Binding Card}")));
        return copy;
    }

    private static XDocument WithoutCard(XDocument document) => new XDocument(WithoutCard(document.Root));

    // ((Rework Q1.0) The strip's panels are full windows now, each its own file (Strategy/Panels/*Window.xaml), the Fleet a part of
    // the strip (Panels/FleetPanel.xaml, put in by include): the strip and its windows read as the game reads each, under one root, for the
    // tests that look for a panel's bindings wherever it now lives. A window's body is bound to {Binding Body} (StripWindowViewModel.Body), which
    // is the strip's own view model of that panel: named here as the strip names it ({Binding Admiralty}, StrategyViewModel.Admiralty).)
    private static readonly (string File, string Model)[] StripWindows = { ("MessagesWindow.xaml", "Messages"), ("AdmiraltyWindow.xaml", "Admiralty"),
        ("VictoryWindow.xaml", "Victory"), ("FrontsWindow.xaml", "Fronts"), ("LogisticsWindow.xaml", "Convoys"), ("ShipyardWindow.xaml", "Procurement"),
        ("EconomyWindow.xaml", "Economy") };

    private static XDocument Strip() =>
        new XDocument(new XElement("Strip", new[] { Load(Path.Combine("Strategy", "StrategyBar.xaml")).Root }.Concat(StripWindows.Select(w => StripWindow(w.File, w.Model)))));

    private static XElement StripWindow(string file, string model)
    {
        XElement root = Load(Path.Combine("Strategy", "Panels", file)).Root;
        XElement body = root.Descendants().Single(e => Attr(e, "DataContext") == "{Binding Body}");
        body.Attributes().First(a => a.Name.LocalName == "DataContext").Value = $"{{Binding {model}}}";
        return root;
    }

    // Their texts, as written (the Fleet's part and each window's file after the strip's).
    private static string StripText() =>
        string.Join("\n", new[] { File.ReadAllText(Path.Combine(UiRoot, "Strategy", "StrategyBar.xaml")), File.ReadAllText(Path.Combine(UiRoot, "Strategy", "Panels", "FleetPanel.xaml")) }
            .Concat(StripWindows.Select(w => File.ReadAllText(Path.Combine(UiRoot, "Strategy", "Panels", w.File)))));

    public static void EveryXamlFileIsWellFormed()
    {
        string root = UiRoot;
        string[] files = Directory.GetFiles(root, "*.xaml", SearchOption.AllDirectories);
        Assert.True(files.Length > 10, $"(the UI's XAML files, {files.Length} under {root})");
        foreach (string file in files)
        {
            try
            {
                XDocument.Load(file);
            }
            catch (System.Xml.XmlException e)
            {
                Assert.True(false, $"{Path.GetFileName(file)}: {e.Message}");
            }
        }
    }

    // A control greyed by a binding that has a tooltip shows it while greyed (ToolTipService.ShowOnDisabled): the reason a
    // button can't be used is never hidden (0.22: Merge's Confirm, Buy a convoy, Buy a flight, Send airlift).
    public static void GreyedControlsSayWhy()
    {
        foreach (string file in Directory.GetFiles(UiRoot, "*.xaml", SearchOption.AllDirectories))
            foreach (XElement e in XDocument.Load(file).Descendants())
            {
                string enabled = Attr(e, "IsEnabled");
                if (enabled == null || !enabled.StartsWith("{Binding") || Attr(e, "ToolTip") == null)
                    continue;
                Assert.True(Attr(e, "ToolTipService.ShowOnDisabled") == "True", $"{Path.GetFileName(file)}: {e.Name.LocalName} bound {enabled} hides its tooltip when greyed");
            }
    }

    // (0.22.1, U2) The battle report's CONTINUE says how many more wait, and stays on screen. ((Rework Q3.2) Each tab its own one scroll
    // in the window's middle row, CONTINUE in the footer below it: no height estimated; laid out at its sizes by tests/UI.Tests' report tests.)
    public static void TheReportKeepsContinueOnScreen()
    {
        XDocument report = Load(Path.Combine("Report", "BattleReport.xaml"));
        Assert.True(report.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Content") == "{Binding ContinueText}"), "CONTINUE's text is bound");
        var scrolls = report.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").ToList();
        Assert.True(scrolls.Count == 5 && scrolls.All(s => Attr(s, "Visibility")?.EndsWith("Tab.Visibility}") == true && !s.Descendants().Any(d => d.Name.LocalName == "ScrollViewer")),
                    "a scroll a tab, none inside another");
        string text = report.ToString();
        Assert.True(!text.Contains("MaxHeight=\"{Binding") && !File.ReadAllText(Path.Combine(UiRoot, "Report", "BattleReportViewModel.cs")).Contains("FixedPartHeight"), "no estimated heights");
    }

    // (0.22.1, F12) The contact screen's "Airfields within reach" is always shown, its hint bound (why it is empty, when it is).
    public static void AirfieldsWithinReachAreAlwaysShown()
    {
        XDocument scene = Load(Path.Combine("Contact", "DeploymentScene.xaml"));
        XElement header = scene.Descendants().FirstOrDefault(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "Airfields within reach");
        Assert.True(header != null, "(the section's header)");
        Assert.True(header.Ancestors().All(a => Attr(a, "Visibility") != "{Binding AirfieldsVisibility}"), "the header not hidden with the list");
        // ((Rework Q3.4) The hint in the header's (i); with none, one short line.)
        Assert.True(scene.Descendants().Any(e => Attr(e, "Style") == "{StaticResource Info}" && Attr(e, "ToolTip") == "{Binding AirfieldsHint}")
                    && scene.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "Visibility") == "{Binding NoAirfieldVisibility}"), "the hint bound");
        // (1.0) The row's loadout box is 22 high: the game theme's ComboBox padding (6,7) left its text an 8 px
        // slot and showed only the top half of the loadout's name; its own vertical padding is 0.
        XElement loadouts = scene.Descendants().FirstOrDefault(e => e.Name.LocalName == "ComboBox" && Attr(e, "ItemsSource") == "{Binding Loadouts}");
        Assert.True(loadouts != null && Attr(loadouts, "Height") == "22" && Attr(loadouts, "Padding") == "6,0", "the loadout box's text gets the full height");
        // (1.0: Keflavik listed 787 nm off under a 300 nm (i)) The (i) names the source fields, in reach at any distance.
        string model = File.ReadAllText(Path.Combine(UiRoot, "Contact", "DeploymentViewModel.cs"));
        Assert.True(model.Contains("and at any field whose aircraft are already in this battle (from farther off, only in a loadout that gets there and back), can join")
                    && model.Contains("or at a field whose aircraft are already in this battle, can join"), "the (i) gives the source fields' rule");
    }

    // ((The Guide's rewrite) The tests below read its three files and the campaign's words, GuideText.All(), and pin one or two
    // short phrases of the new text where the rule stands; the long developer sections were cut.)

    // (0.23) The Guide's leave rule is BattleExit.Verdict's: 110 nm in the battle's first half hour, 40 nm after, and only the
    // units in reach of each other fight on (it said the first half hour auto-resolved the rest, whatever the range); the holding groups'
    // rule; the Exit names our unit held there; no asking to end while a weapon of ours flies.
    public static void TheGuideStatesTheLeaveRule()
    {
        string guide = GuideText.All();
        Assert.True(!guide.Contains("Within its first half hour, or with an enemy within 40 nm") && !guide.Contains("leaving within the first half hour, or with an enemy"),
                    "the old rule gone");
        // (And the added hold: a known ship tracking you within its reach.)
        // ((1.0.1 package 5, item 18: only what's close fights on) The rule as it is now.)
        Assert.True(guide.Contains("no enemy within 40 nm of yours or attacking them, and no shore defence in reach")
                    && guide.Contains("only the enemy units within 40 nm of yours, or already attacking them"), "the rule as it is");
        // (The far-off aircraft's start, an enemy carrier's aircraft fighting as themselves and the leave's losses message: cut in the rewrite.)
        Assert.True(guide.Contains("a holding group that never came within 40 nm and hasn't fired for 10 minutes is gone too"), "holding groups gone after the first half hour");
        Assert.True(guide.Contains("names your unit the enemy holds there"), "the Exit names our unit");
        Assert.True(guide.Contains("after the first half hour one round of 30 minutes with no new launches, inside it down to close range"), "what fights on, and how long");
        Assert.True(guide.Contains("but not while a weapon of yours is in the air or the water"), "not asked while our weapon flies");
    }

    // ((When Leave to commander is offered) The contact screen's entry gives the rule in full
    // (CommandBattles.Commanders: BaseCommandTests and CommandTests have the rule itself): every group and flight of yours in the contact a
    // commander's; what "in the contact" means, a carrier and her flights aloft from any distance among it; why it is rarely seen (the
    // default CALL ME FOR: important battles only, with the list the fast-forward's entry gives); and Auto-resolve beside it.
    public static void TheGuideStatesWhenLeaveToCommanderIsOffered()
    {
        string guide = GuideText.All();
        int entry = guide.IndexOf("S(\"The contact screen\",", System.StringComparison.Ordinal), next = guide.IndexOf("S(\"Avoid\",", System.StringComparison.Ordinal);
        Assert.True(entry >= 0 && next > entry, "(the contact screen's entry)");
        string screen = guide.Substring(entry, next - entry);
        Assert.True(!guide.Contains("When all your groups in it are your commanders'"), "the short line gone");
        Assert.True(screen.Contains("L(\"Leave to commander\", Sky, \"Shown only when every group and flight of yours in the contact is run by a commander: task forces not under Direct control, flights a base's or carrier's commander sent.")
                    && screen.Contains("One unit under your own orders in it, a flight you launched yourself included, and it is not offered."), "the rule");
        Assert.True(screen.Contains("The commanders fight it with the Deploy tab as it stands, settled at once (Enter). In Career it pays points only."), "what it does, as before");
        Assert.True(screen.Contains("In the contact: the units that met, those within contact range of them, and a carrier with her flights aloft from any distance.")
                    && screen.Contains("Units that only join from the wider join ranges (see Who joins a battle) don't decide it."), "what is in the contact");
        Assert.True(screen.Contains("comes to you only as their CALL ME FOR says: by default an important battle (your flagship, a landing, a carrier or capital ship, 10 or more of your ships and aircraft). The rest they settle without the screen."),
            "why it is rarely seen");
        // (The same list as the fast-forward's entry: one may not change without the other.)
        Assert.True(guide.Contains("It stops by default for an important battle (your flagship, a landing, a carrier or capital ship, or 10 or more of your ships and aircraft)"), "(the fast-forward's list)");
        Assert.True(screen.Contains("Auto-resolve, on the Deploy tab, is there for every contact but a SEAL insertion; Leave to commander is one more answer beside it."), "Auto-resolve beside it");
        // In its place: under the Leave to commander line, before Stay out.
        int leave = screen.IndexOf("L(\"Leave to commander\"", System.StringComparison.Ordinal), stay = screen.IndexOf("L(\"Stay out\"", System.StringComparison.Ordinal);
        Assert.True(leave > 0 && stay > leave && screen.IndexOf("B(\"Auto-resolve, on the Deploy tab", System.StringComparison.Ordinal) is int last && last > leave && last < stay, "under its line");
    }

    // (0.23, G1) The Guide states what 0.22.1 changed without it: idle aircraft and (0.24) those armed on READY join a battle; rebasing,
    // and a port's marker shared with its airfield; an enemy Kiev's air. ((Rewrite) The bingo climb and the after-battle fuel
    // sums were cut as detail.)
    public static void TheGuideStatesWhat0221Changed()
    {
        string guide = GuideText.All();
        Assert.True(!guide.Contains("no enemy aircraft within 110 nm") && !guide.Contains("no aircraft within 110 nm"), "the old bingo hold rule gone");
        Assert.True(!guide.Contains("Your aircraft ready at airfields") && guide.Contains("armed ones (READY, alert lines) as they are") && !guide.Contains("not those put on READY in AIR OPS"),
                    "idle aircraft and those armed on READY join (0.24)");
        Assert.True(guide.Contains("A flight landing at a field that isn't its own is based there") && guide.Contains("double-click the plane for its AIR OPS"), "rebasing and the shared marker");
        Assert.True(guide.Contains("An enemy Kiev flies no patrol until it knows of you"), "an enemy Kiev's air");
    }

    // (0.23: missiles visible on the map travelling to the target) The Guide says how missiles in flight show:
    // ours as a diamond on the map; the enemy's as its aircraft are under the fog, never with their target.
    public static void TheGuideStatesMissilesOnTheMap()
    {
        string guide = GuideText.All();
        Assert.True(!guide.Contains("only if you were warned of it") && !guide.Contains("Its missiles show on the map once launched"), "the old rule gone");
        Assert.True(guide.Contains("fly on as a diamond on the map"), "ours on the map");
        Assert.True(guide.Contains("Its missiles show as aircraft do, only once seen, never with their target"), "the enemy's as its aircraft");
    }

    // (0.23, B1b) The Guide says what becomes of flights going home: never lost to fuel on the map, only in a played battle;
    // (B1a) Return to base in a battle; the enemy's strikes go home once they have fired. ((Rewrite) The way flown home and the reasons as
    // the battle words them were cut as detail.)
    public static void TheGuideStatesFlightsHome()
    {
        string guide = GuideText.All();
        Assert.True(guide.Contains("Aircraft are never lost to fuel on the campaign map") && guide.Contains("Only in a played battle can one run dry and be lost"), "lost to fuel only in a battle");
        Assert.True(guide.Contains("Return to base (the aircraft's menu, or T) sends a flight with no deck of its side there home off the map, not lost"), "Return to base");
        Assert.True(!guide.Contains("nowhere to land") && !guide.Contains("8 aircraft lost (out of fuel after the battle)"), "no losses to fuel after a battle");
        Assert.True(guide.Contains("A strike that has fired all its strike weapons goes home, its escort with it"), "the enemy's strikes home once done");
    }

    // (0.23: mirror the map) The Guide says where the enemy starts: where the campaign map has it, the group in contact held to
    // the band, a carrier pair's 60-120 nm; the DEPLOY tab's enemy tile says how old its area is (ContactBriefing.AreaStatus).
    public static void TheGuideStatesWhereTheEnemyStarts()
    {
        string guide = GuideText.All();
        // ((1.0.4 contact rings, S3: "The battle starts at the distance the contact opened at") The waters' table of contact ranges gone with the rings.)
        Assert.True(guide.Contains("The enemy starts where the campaign map has it, on its bearing from your nearest group, at the distance the contact opened at")
                    && !guide.Contains("\"60-120 nm off\"") && !guide.Contains("up to 120 nm off"), "where the enemy starts");
        // (Which enemy ships join a contact of aircraft, and an old fix's area on the DEPLOY tab: cut in the rewrite; Who joins a battle has the ranges.)
        // (Her far strikes and searches stay out.) ((1.0.4 contact rings) Beyond the can-join area, 250 nm: FarErrand.)
        Assert.True(guide.Contains("\"Any distance, with her flights aloft; strikes and searches within 250 nm\""), "who joins: a flight's carrier");
        string deploy = File.ReadAllText(Path.Combine(UiRoot, "Contact", "DeploymentViewModel.cs"));
        Assert.True(deploy.Contains("group.Status = ContactBriefing.AreaStatus(") && !deploy.Contains("\"somewhere within {radius"), "the tile's text from AreaStatus");
    }

    // (0.23, the audit's battle orders) The Guide says what enemy groups do in a battle by their campaign task, on deep water: one sent after
    // ours closes, a holding group charges once ours are found within BattleOrders.ChargeReachNm; groups with no business fighting leave;
    // (0.25, audit F08; battle fixes item 1) convoys keep together, the escort on its leash; our submarines start quiet. ((Rewrite) The
    // distances of each hold, loop and way out were cut as detail.)
    public static void TheGuideStatesTheEnemyOrders()
    {
        string guide = GuideText.All();
        Assert.True(guide.Contains("Enemy groups do what their campaign task calls for, on deep water") && guide.Contains("one sent after your group closes at Ahead Full"), "the tasks");
        Assert.True(guide.Contains($"then charges once your ships are found within {BattleOrders.ChargeReachNm:0} nm"), "the charge");
        Assert.True(guide.Contains("Groups with no business fighting (convoys, ships in transit, groups going home, scouts) head out of the battle at once"), "breaking away");
        Assert.True(!TestWorld.NewSim().Battles.ConvoysScatter, "the scatter is off in the game");
        Assert.True(guide.Contains("Convoys keep together with their escort and turn away together") && !Regex.IsMatch(guide, "merchants (scatter |once they scatter)"),
                    "the convoys keep together");
        Assert.True(ConvoyHelm.LeashNm == 12 && guide.Contains($"hunts a submarine its side finds within {ConvoyHelm.LeashNm:0} nm of the convoy"), "the escort's leash, ConvoyHelm's");
        Assert.True(guide.Contains("Your submarines start quiet: at periscope depth, at Ahead Slow"), "the submarines' start");
        Assert.True(guide.Contains("Enemy fighters go after aircraft only") && guide.Contains("one on a base only after targets ashore"), "the aircraft's missions");
    }

    // (0.23: ships should not run aground in the first place) The keel watch: enemy ships steered off shallows, ours left
    // to the player. ((Rewrite) Its figures, the game's seabed and the neutrals were cut as detail.)
    public static void TheGuideStatesTheKeelWatch()
    {
        string guide = GuideText.All();
        Assert.True(KeelWatch.AheadLeastNm == 1 && guide.Contains("Enemy ships are steered off shallows") && guide.Contains("Yours are yours to steer"), "whom it steers");
        Assert.True(!guide.Contains("Keel watch: the figures"), "the developer's section gone");
    }

    // (0.23; submarines too) Torpedo evasion off shallows. ((Rewrite) Its figures cut as detail.)
    public static void TheGuideStatesTheTorpedoEvasion()
    {
        string guide = GuideText.All();
        Assert.True(EvasionHelm.LookSeconds == 1 && guide.Contains("Enemy ships are steered off shallows, dodging torpedoes too"), "dodging torpedoes too");
    }

    // (0.23, enemy Ka-27s hovering after a dip) The dip watch is a fix to the game's helicopters, nothing a player acts on:
    // (rewrite) cut from the Guide; this keeps it out.
    public static void TheGuideStatesTheDipWatch()
    {
        string guide = GuideText.All();
        Assert.True(DipWatch.LookSeconds == 15 && !guide.Contains("dipping their sonar") && !guide.Contains("dip is over with its sonar still down"), "the dip watch's text cut");
    }

    // (0.23, G1) No string literal run on after a gap of spaces on one line (the deployment help's step 5 was one, an edit's
    // left-over).
    public static void NoTextRunsOnAfterAGap()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(UiRoot, ".."), "*.cs", SearchOption.AllDirectories))
            foreach (string line in File.ReadLines(file))
                Assert.True(!Regex.IsMatch(line, "\"\\s{2,}\\+ \""), $"{Path.GetFileName(file)}: {line.Trim()}");
    }

    // "Orders" names only the Admiralty's (0.22): the shop is the Shipyard, the Guide's topic Commanding forces.
    public static void TheShopIsTheShipyard()
    {
        foreach (string file in Directory.GetFiles(UiRoot, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".xaml") || f.EndsWith(".cs")))
        {
            string text = File.ReadAllText(file);
            Assert.True(!text.Contains("\"Orders panel") && !text.Contains("in the Orders panel") && !text.Contains("(Orders)"), $"{Path.GetFileName(file)}: the shop called Orders");
        }
        XDocument strip = Strip();
        // ((Rework M1g-3) Every strip tooltip the game's: its name in bold, then one line of what it is.)
        string TipName(XElement toggle) => toggle.Elements().FirstOrDefault(c => c.Name.LocalName == "ToggleButton.ToolTip")?.Descendants()
            .FirstOrDefault(t => t.Name.LocalName == "TextBlock" && Attr(t, "Style") == "{StaticResource TipName}") is XElement name ? Attr(name, "Text") : null;
        Assert.True(strip.Descendants().Any(e => Attr(e, "IsChecked") == "{Binding ShipyardOpen, Mode=TwoWay}" && TipName(e) == "Shipyard"), "the strip's Shipyard");
        foreach (XElement toggle in strip.Descendants().Where(e => e.Name.LocalName == "ToggleButton" && Attr(e, "Style")?.StartsWith("{StaticResource") == true
                                                                  && (Attr(e, "Style") == "{StaticResource StrategyButton}" || Attr(e, "Style") == "{StaticResource DrawButton}")))
            Assert.True(!string.IsNullOrEmpty(TipName(toggle)) && toggle.Elements().First(c => c.Name.LocalName == "ToggleButton.ToolTip").Descendants()
                            .Any(t => Attr(t, "Style") == "{StaticResource TipLine}" && !string.IsNullOrEmpty(Attr(t, "Text"))), $"strip button {Attr(toggle, "IsChecked")}: its name and line");
        Assert.True(strip.Descendants().Any(e => Attr(e, "Visibility") == "{Binding OffersVisibility}"), "the Admiralty's badge");
        Assert.True(strip.Descendants().Any(e => Attr(e, "Visibility") == "{Binding GuideHintVisibility}"), "the Guide's light");
        Assert.True(strip.Descendants().Any(e => Attr(e, "Visibility") == "{Binding ActionVisibility}"), "the Guide's actions");
    }

    // The SITREP points to the Guide and says how to start the clock; the deployment help opens with a click; Merge's
    // primary action comes last, in capitals; the start screen scrolls above a fixed footer (0.22).
    public static void NewcomerHandOffs()
    {
        // ((Rework Q3.1) The SITREP on the papers' one window: Open the Guide its second button, its footer one line and its (i).)
        XDocument sitrep = Load(Path.Combine("Report", "Paper.xaml"));
        string sitrepModel = File.ReadAllText(Path.Combine(UiRoot, "Report", "SitrepViewModel.cs"));
        Assert.True(sitrep.Descendants().Any(e => Attr(e, "Command") == "{Binding SecondCommand}") && sitrepModel.Contains("SecondText = \"Open the Guide\";")
                    && sitrepModel.Contains("openGuide();"), "Open the Guide on the SITREP");
        Assert.True(sitrep.Descendants().Any(e => Attr(e, "Text") == "{Binding Note}" && Attr(e, "Opacity") == null) && sitrep.Descendants().Any(e => Attr(e, "ToolTip") == "{Binding NoteTip}")
                    && sitrepModel.Contains("\"The clock is paused: Space starts it\"") && sitrepModel.Contains("The Guide (the book at the bottom of the left strip)"), "its footer readable");
        XDocument scene = Load(Path.Combine("Contact", "DeploymentScene.xaml"));
        // ((Rework Q3.4, c1's cuts) How to deploy in an (i).)
        Assert.True(scene.Descendants().Any(e => Attr(e, "Style") == "{StaticResource Info}" && Attr(e, "ToolTip") == "{Binding Help}") && !scene.ToString().Contains("(hover)"), "How to deploy in its (i)");
        XDocument merge = Load(Path.Combine("Merge", "Merge.xaml"));
        XElement buttons = merge.Descendants().Last(e => e.Name.LocalName == "StackPanel" && Attr(e, "Orientation") == "Horizontal");
        Assert.True(Attr(buttons.Elements().Last(), "Content") == "CONFIRM", "CONFIRM last");
        XDocument start = Load(Path.Combine("Start", "StartScreen.xaml"));
        XElement grid = start.Root.Descendants().First(e => Attr(e, "Name") == "StartRoot");
        Assert.True(grid.Descendants().Any(e => e.Name.LocalName == "ScrollViewer") && start.Descendants().Any(e => Attr(e, "Command") == "{Binding StartCommand}"
                    && !e.Ancestors().Any(a => a.Name.LocalName == "ScrollViewer")), "the start screen's buttons outside its scrolling content");
        // (The top bar's figures explain themselves: (F7) no bases figure any more. ((Rework M1f-3) The v5 bar takes the
        // mouse as a whole, its map hidden under it; the plate, the war will, the cards, the bell, FAST-FORWARD and the FLASH line each say what
        // they are on hover.)
        XDocument top = Load(Path.Combine("TopBar", "TopBar.xaml"));
        Assert.True(top.Descendants().Count(e => e.Name.LocalName == "Button" && (Attr(e, "ToolTip") != null || e.Elements().Any(c => c.Name.LocalName == "Button.ToolTip"))) >= 9,
                    "the top bar's parts explain themselves");
        // (Instructions readable: 12 px or more, 85 % opacity or more.) ((Rework Q1.7, the cuts) The Shipyard's tab hint is the (i)'s tooltip
        // beside its nation switch now, the game's ToolTip look.)
        Assert.True(Load(Path.Combine("Strategy", "Panels", "ShipyardWindow.xaml")).Descendants().Any(e => Attr(e, "Style") == "{StaticResource Info}" && Attr(e, "ToolTip") == "{Binding TabHint}"),
                    "the Shipyard's tab hint in its (i)");
        // ((Rework Q4.2, d2) The escort stations' help is the (i)'s tooltip beside Default screen now.)
        Assert.True(Load(Path.Combine("Formation", "Formation.xaml")).Descendants().Any(e => Attr(e, "Style") == "{StaticResource Info}" && Attr(e, "ToolTip")?.StartsWith("Drag an escort") == true),
                    "the escort stations' help in its (i)");
        foreach (var (file, binding) in new[] { (Path.Combine("Ending", "Victory.xaml"), "{Binding Note}"), (Path.Combine("Strategy", "Panels", "AdmiraltyWindow.xaml"), "{Binding Reward}") })
        {
            XElement text = Load(file).Descendants().First(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == binding);
            Assert.True(double.Parse(Attr(text, "FontSize"), System.Globalization.CultureInfo.InvariantCulture) >= 12
                        && (Attr(text, "Opacity") == null || double.Parse(Attr(text, "Opacity"), System.Globalization.CultureInfo.InvariantCulture) >= 0.85), $"{file} {binding}: readable");
        }
    }

    // The newcomer fixes, batch R2 (0.22): the raids' own pause box (a separate raid pause option)
    // and the Options' labels (N25); Replace lost aircraft greyed with its reason in both places, and a carrier's wing and
    // magazine on the base screen and the Fleet panel (N7, N23, N32); enemy bases' defences and a runway struck in Intelligence,
    // and the runway chip in AIR OPS and on the base screen (N2, N18); shore defences on the DEPLOY tab (N6); a strike's report
    // header wraps (N12); the error panel's Close first and its primary last (N33); no campaign name on the top bar (N34); the
    // Guide's clock note bound (N26).
    public static void SecondReviewNewcomerFixes()
    {
        XDocument strip = Strip();
        // ((Rework M1f-3b) The raids' own pause switch: the Standing orders' "Raids inbound" line, Core/Sim/StandingOrders.)
        Assert.True(StandingOrders.Events.Any(e => e.Name == "Raids inbound" && e.Pause.Switch == StandingOrders.Switch.PauseOnRaids), "its own box: Raids inbound");
        StandingOrders.Event Of(StandingOrders.Switch s) => StandingOrders.Events.First(e => e.Pause.Switch == s);
        Assert.True(!Of(StandingOrders.Switch.PauseOnAlerts).Name.Contains("raid"), $"the alerts' line no longer names raids: {Of(StandingOrders.Switch.PauseOnAlerts).Name}");
        Assert.True(Of(StandingOrders.Switch.PauseOnFleet).Name.StartsWith("Fleet news") && Of(StandingOrders.Switch.PauseOnAir).Name == "Air news"
                    && Of(StandingOrders.Switch.PauseOnAir).Detail == "flights back, losses, strikes", "the fleet and air lines");
        Assert.True(Of(StandingOrders.Switch.PauseOnRaids).Detail.Contains("time to send fighters"), "explained");
        // ((Rework O6) The enemy bases' defences as last seen and a runway struck: the INTELLIGENCE window's ORDER OF BATTLE now, each part with
        // its own time.)
        XDocument intel = Load(Path.Combine("Intel", "IntelWindow.xaml"));
        Assert.True(strip.Descendants().Any(e => Attr(e, "Text") == "{Binding Wing}") && intel.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding BaseParts}")
                    && intel.Descendants().Any(e => Attr(e, "Text") == "{Binding BaseStruck}" && Attr(e, "Visibility") == "{Binding BaseStruckVisibility}")
                    && intel.Descendants().Any(e => Attr(e, "Text") == "BASES · AS LAST SEEN"), "Fleet rows' wing; Intelligence's defences and runway struck");
        Assert.True(strip.Descendants().Any(e => Attr(e, "Text") == "{Binding ClockNote}"), "the Guide's clock note bound");

        // ((Decks and fields) Replace lost aircraft gone from both: the player's carriers refill only from fields; the base
        // screen's wing line wraps, a type's open slots on a line of its own.)
        XDocument details = Load(Path.Combine("Details", "TaskForceDetails.xaml"));
        Assert.True(!details.Descendants().Any(e => Attr(e, "Command") == "{Binding WingCommand}"), "no Replace lost aircraft in the task force panel");
        XDocument base_ = Load(Path.Combine("Base", "BaseScreen.xaml"));
        Assert.True(!base_.Descendants().Any(e => Attr(e, "Command") == "{Binding WingCommand}")
                    && base_.Descendants().Any(e => Attr(e, "Text") == "{Binding WingText}" && Attr(e, "TextWrapping") == "Wrap"), "nor on the base screen; its wing line wraps");
        Assert.True(base_.Descendants().Any(e => Attr(e, "Visibility") == "{Binding RunwayVisibility}") && base_.Descendants().Any(e => Attr(e, "Text") == "{Binding Runway}"), "the base screen's runway chip");
        // ((Rework Q2.2) The shared AIR OPS: the runway out its RUNWAY KPI and its block over the buttons.)
        XDocument airOps = Load(Path.Combine("AirBase", "AirOps.xaml"));
        Assert.True(airOps.Descendants().Any(e => Attr(e, "Visibility") == "{Binding BlockedVisibility}") && airOps.Descendants().Any(e => Attr(e, "Text") == "{Binding Blocked}"), "AIR OPS' runway block");
        Assert.True(Load(Path.Combine("Contact", "DeploymentScene.xaml")).Descendants().Any(e => Attr(e, "Text") == "{Binding Ashore}" && Attr(e, "Visibility") == "{Binding AshoreVisibility}"),
                    "the DEPLOY tab's defences ashore");
        XElement outcome = Load(Path.Combine("Report", "BattleReport.xaml")).Descendants().First(e => Attr(e, "Text") == "{Binding Outcome}");
        Assert.True(Attr(outcome, "TextWrapping") == "Wrap", "a strike's header wraps");

        XElement buttons = Load(Path.Combine("Ending", "CampaignError.xaml")).Descendants().Last(e => e.Name.LocalName == "StackPanel" && Attr(e, "Orientation") == "Horizontal");
        Assert.True(Attr(buttons.Elements().First(), "Content") == "Close" && Attr(buttons.Elements().Last(), "Content") == "LOAD THE LAST AUTOSAVE", "the error panel: Close first, the primary last");
        Assert.True(!Load(Path.Combine("TopBar", "TopBar.xaml")).ToString().Contains("CampaignName"), "no campaign name on the top bar");
    }

    // (0.23: stand-off raiders start beyond their minimum range in played battles) The Guide says where such a raid
    // starts, by Battles.StandOffMarginNm (its text takes the constant itself).
    public static void TheGuideStatesWhereStandOffRaidsStart()
    {
        string guide = GuideText.All();
        Assert.True(Battles.StandOffMarginNm == 10 && guide.Contains("A stand-off raid starts at least {Core.Sim.Battles.StandOffMarginNm:0} nm beyond its missiles' minimum range"),
                    "where a stand-off raid starts");
    }

    // (0.24: carrier flights on the map) A carrier's AIR OPS ((Rework Q2.2) the shared window, AirOps.xaml: its bindings checked in
    // tests/UI.Tests' AirOpsViewModelTests): the alert lines and ALERT a field's only, the deck cycle and magazine KPIs, the carrier switch, the
    // wing by type, READY and LAUNCH; opened from the bottom bar, the task force panel and the MISSION menu; her flights' MISSION menu has no
    // strike and no CAP for the E-2C; the Guide says it.
    public static void TheCarrierAirOpsPanelIsWired()
    {
        XDocument deck = Load(Path.Combine("AirBase", "AirOps.xaml"));
        XElement root = deck.Root;
        Assert.True(Attr(root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}", "the root has its foreground");
        string model = File.ReadAllText(Path.Combine(UiRoot, "AirBase", "AirOpsViewModel.cs"));
        Assert.True(deck.Descendants().Any(e => Attr(e, "Visibility") == "{Binding AlertsVisibility}") && deck.Descendants().Any(e => Attr(e, "Command") == "{Binding AlertCommand}" && Attr(e, "Visibility") == "{Binding AlertVisibility}")
                    && model.Contains("AlertVisibility = Visibility.Collapsed;"), "no alert lines nor ALERT on a carrier");
        Assert.True(model.Contains("Kpis[0].Fill(\"Deck\"") && model.Contains("Kpis[2].Fill(\"Magazine\"")
                    && deck.Descendants().Any(e => Attr(e, "Visibility") == "{Binding CarriersVisibility}") && deck.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Types}"),
                    "the deck cycle, the magazine, the carrier switch and the wing by type");
        Assert.True(deck.Descendants().Any(e => Attr(e, "Command") == "{Binding ReadyCommand}") && deck.Descendants().Any(e => Attr(e, "Command") == "{Binding LaunchCommand}"),
                    "READY and LAUNCH");
        Assert.True(model.Contains("fights in battles only", System.StringComparison.OrdinalIgnoreCase), "the greyed types say why");

        Assert.True(Load(Path.Combine("Details", "TaskForceDetails.xaml")).Descendants().Any(e => Attr(e, "Command") == "{Binding AirOpsCommand}" && Attr(e, "Visibility") == "{Binding AirOpsVisibility}"),
                    "the task force panel's AIR OPS");
        Assert.True(Load(Path.Combine("BottomBar", "BottomBar.xaml")).Descendants().Any(e => Attr(e, "IsChecked") == "{Binding AirOpsOpen, Mode=TwoWay}" && Attr(e, "ToolTip") == "{Binding AirOpsTip}"),
                    "the bottom bar's AIR OPS follows a carrier group too");
        string menu = File.ReadAllText(Path.Combine(UiRoot, "Map", "OrdersMenu.cs"));
        // (0.25: base strikes from carriers are allowed: Strike a base for every flight, a carrier's too.) (0.25, the MISSION
        // panel: the menu's items are OrdersMenu's entries now.)
        Assert.True(menu.Contains("E(taskForce, \"airops\", \"Air ops\"") && menu.Contains("CarrierAir.MayCap(sim.Catalog, flight.UnitIni)") && !menu.Contains("if (!deck)")
                    && menu.Contains("entries.Add(StrikeEntry(sim, flight, mission));"),
                    "Air ops in the group's missions; a carrier's flights: CAP only for a type with an air-to-air loadout, Strike a base");
        string guide = GuideText.All();
        Assert.True(guide.Contains("Map AIR OPS at sea: fleet carriers") && guide.Contains("waits outside until all are aboard"), "the Guide's Carrier air");
    }

    // (0.25: the mission context menu as its own draggable panel, like AIR OPS) The MISSION panel: a view of
    // its own, every binding a public member of MissionPanelViewModel or its rows (MissionRow, same file), the menu's entries as rows
    // (labels, lines, the Keep relieved tick, orders side by side, groups with their choices in a row or one under another, the one
    // under way lit, a greyed one saying why); a window docked bottom-right as AIR OPS, opened and closed by the bottom bar's MISSION
    // toggle and the task force panel's MISSION, following the selection, closed by the deployment scene; its entries made once by
    // OrdersMenu (Entries, Give), the right-click menus on the map still context menus; the Guide calls it a panel.
    public static void TheMissionPanelIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        string Between(string code, string from, string to)
        {
            int start = code.IndexOf(from), end = start < 0 ? -1 : code.IndexOf(to, start + from.Length);
            return start < 0 ? "" : end < 0 ? code.Substring(start) : code.Substring(start, end - start);
        }
        XDocument panel = Load(Path.Combine("Mission", "MissionPanel.xaml"));
        Assert.True(Attr(panel.Root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}" && !panel.ToString().Contains("StaticResource"),
                    "the root has its foreground; game brushes are dynamic resources");
        string model = Source("Mission", "MissionPanelViewModel.cs");
        // ((Rework F4b) The commander's card binds its own view model: TheCommanderCardIsBoundAlike.)
        foreach (Match binding in Regex.Matches(WithoutCard(panel).ToString(), @"\{Binding (\w+)"))
        {
            string path = binding.Groups[1].Value;
            Assert.True(Regex.IsMatch(model, $@"public [\w<>\.]+ {path}\b"), $"MissionPanelViewModel or MissionRow has no public {path}");
        }
        XElement Bound(string attribute, string binding) => panel.Descendants().FirstOrDefault(e => Attr(e, attribute) == binding);
        // (Rework F0) The header; the six kinds on the left; the kind's missions as chips (a greyed one
        // dashed, the reasons in a line under them); the chosen one's description, choices in a row or one under another, settings; the
        // step, the preview, Cancel / Order; the rules as a segmented control; F1's automation light and commander block, hidden for now.
        // ((Rework F1) The header's "Direct control" or "Commander: <title>"; the commander block below, filled.)
        Assert.True(Bound("Text", "{Binding NowText}") != null && Bound("Source", "{Binding Icon}") != null && Bound("Visibility", "{Binding AutomationVisibility}") != null
                    && Bound("Text", "{Binding AutomationText}") != null && model.Contains("FillCommander();"),
                    "the header: picture, Now line, the command line");
        Assert.True(Bound("ItemsSource", "{Binding Kinds}") != null && Bound("Data", "{Binding Icon}")?.Name.LocalName == "Path"
                    && Regex.Matches(model, @"\(MissionClass\.\w+, """).Count == 6,
                    "the six kinds, with their icons");
        Assert.True(Bound("ItemsSource", "{Binding Chips}")?.Descendants().Any(e => e.Name.LocalName == "WrapPanel") == true
                    && Bound("Visibility", "{Binding DashedVisibility}")?.Name.LocalName == "Rectangle" && Attr(Bound("Visibility", "{Binding DashedVisibility}"), "StrokeDashArray") != null
                    && Bound("Text", "{Binding Refusal}") != null,
                    "the chips; a greyed one dashed, the reasons under them");
        Assert.True(panel.Descendants().Count(e => Attr(e, "ItemsSource") == "{Binding Choices}") == 3
                    && Bound("Visibility", "{Binding InlineVisibility}")?.Descendants().Any(e => e.Name.LocalName == "WrapPanel") == true
                    && Bound("Visibility", "{Binding ListVisibility}") != null && Bound("ItemsSource", "{Binding Settings}") != null
                    && Bound("IsChecked", "{Binding IsOn, Mode=TwoWay}")?.Name.LocalName == "CheckBox" && Bound("Text", "{Binding Description}") != null,
                    "the description, the choices in a row (the sizes) or one under another, the settings (the Keep relieved tick, the salvo)");
        Assert.True(Bound("Text", "{Binding Step}") != null && Bound("ItemsSource", "{Binding PreviewLines}") != null
                    && Bound("Command", "{Binding OrderCommand}") != null && Bound("Command", "{Binding CancelCommand}") != null,
                    "what to do next, the preview, Cancel and Order");
        Assert.True(Bound("ItemsSource", "{Binding Rules}")?.Descendants().Any(e => e.Name.LocalName == "UniformGrid") == true
                    && Bound("Visibility", "{Binding CommanderVisibility}") != null,
                    "the rules as a segmented control; the commander block");
        // ((Rework F1: commanders always exist, the player chooses direct control or not) The commander block: its title, the
        // Direct control tick (no other switch), Release to commander after a direct order; its steering always shown, dimmed with "Used when
        // you release it" under direct control: stance and Call me for as segmented controls, the priorities ranked with up and down, the
        // limits (the carrier kept back, its escorts, a drawn area). No "hand over" nor "Return to automatic" for the player to read.)
        // ((Rework F6c) The card, Direct control and Release in the commander header on top (CommanderHeader.xaml, above the unit's
        // header); the steering in the block at the bottom.)
        XElement header = Bound("Visibility", "{Binding CommanderVisibility}"), block = Bound("Visibility", "{Binding SteeringVisibility}");
        Assert.True(header.Descendants().Any(e => e.Name.LocalName == "CheckBox" && Attr(e, "Content") == "Direct control" && Attr(e, "IsChecked") == "{Binding DirectControl, Mode=TwoWay}")
                    && header.Descendants().Any(e => Attr(e, "Content") == "Release to commander" && Attr(e, "Command") == "{Binding ReleaseCommand}")
                    && header.Descendants().Any(e => Attr(e, "DataContext") == "{Binding Card}")
                    && panel.Descendants().ToList() is var all && all.IndexOf(header) < all.IndexOf(Bound("Text", "{Binding NowText}"))
                    && block != null && !block.Descendants().Any(e => Attr(e, "DataContext") == "{Binding Card}" || Attr(e, "Content") == "Direct control"),
                    "the commander header on top: card, Direct control, Release");
        Assert.True(block.Descendants().Any(e => Attr(e, "Text") == "Used when you release it." && Attr(e, "Visibility") == "{Binding SteeringNoteVisibility}")
                    && block.Descendants().Any(e => Attr(e, "Opacity") == "{Binding SteeringOpacity}")
                    && new[] { "{Binding Stances}", "{Binding CallMes}" }.All(s => block.Descendants().FirstOrDefault(e => Attr(e, "ItemsSource") == s)?.Descendants().Any(e => e.Name.LocalName == "UniformGrid") == true)
                    && block.Descendants().Any(e => Attr(e, "Command") == "{Binding UpCommand}") && block.Descendants().Any(e => Attr(e, "Command") == "{Binding DownCommand}")
                    && block.Descendants().Any(e => Attr(e, "IsChecked") == "{Binding KeepCarrierBack, Mode=TwoWay}")
                    && block.Descendants().Any(e => Attr(e, "Command") == "{Binding DrawLimitCommand}") && block.Descendants().Any(e => Attr(e, "Command") == "{Binding EscortsUpCommand}"),
                    "the commander block: stance, Call me for, priorities, limits");
        string shown = panel.ToString() + model;
        Assert.True(!Regex.IsMatch(shown, @"""[^""]*(Return to automatic|[Hh]and over|Give to commander)[^""]*"""), "no hand-over wording for the player");
        // (No setting of the block is an order: none of it goes through OrdersMenu.Give, which detaches.)
        string block2 = Between(model, "private void Steer(", "// The block as the node is now");
        Assert.True(block2.Length > 0 && !block2.Contains("OrdersMenu.Give") && !block2.Contains("Detach("), "the steering is no order: it never detaches");
        Assert.True(panel.Descendants().Count(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding Command}" && Attr(e, "IsEnabled") == "{Binding Enabled}"
                                                   && Attr(e, "ToolTip") == "{Binding ToolTip}") == 8
                    // ((Rework O2) +1 each: the EMCON segmented control under the rules of engagement.) ((1.0.4 contact rings) +1 each: the
                    // CONTACT RING segmented control between them.)
                    && panel.Descendants().Count(e => e.Name.LocalName == "DataTrigger" && Attr(e, "Binding") == "{Binding Checked}") == 11,
                    "every order's button greyed with its reason, the one under way lit (and the stance and Call me for in force)");
        // No button nor the tick keeps the keyboard: Space and Enter belong to the map (pause, closing a drawn area).
        Assert.True(panel.Descendants().Where(e => e.Name.LocalName == "Button" || e.Name.LocalName == "CheckBox").All(e => Attr(e, "Focusable") == "False")
                    // ((Rework F4b) And the commander's card's three: Relieve, a candidate's Pick, a trait to assign.)
                    // ((Rework O2) And the EMCON control's.)
                    // ((Rework G10) And Recall.) ((1.0.4 contact rings) And the CONTACT RING control's.)
                    // ((1.0.4, the shorter panel) And the steering's Show / Hide.)
                    && panel.Descendants().Count(e => e.Name.LocalName == "Button" || e.Name.LocalName == "CheckBox") == 27,
                    "the panel's buttons and ticks are not focusable");
        Assert.True(Bound("Text", "{Binding Hint}") != null, "the hint");
        // ((Audit M24) The rows synced in its Rebuild, behind Refresh's key.)
        string refresh = Between(model, "private void Rebuild()", "\n        }\n");
        Assert.True(model.Contains("OrdersMenu.Entries(_sim, Mover)") && model.Contains("OrdersMenu.Give(_sim, row.Entry)")
                    && new[] { "Chips", "Choices", "Settings", "Rules" }.All(c => Regex.IsMatch(refresh, $@"RowSync\.Sync\({c},")) && !model.Contains("Chips = new"),
                    "the menu's entries, given by OrdersMenu; rows kept in place");
        // (Rework F0: choosing a chip no longer fires the order immediately) A placed area is a draft, given by Order.
        string pick = Source("Map", "MissionPick.cs").Replace("\r\n", "\n");
        Assert.True(Between(pick, "public static void Frame(", "\n        }\n").Contains("Draft = new GroupMission") && !Between(pick, "public static void Frame(", "\n        }\n").Contains("missions.Patrol(")
                    && model.Contains("MissionPick.Give(_sim)") && Source("Map", "WaypointLayer.cs").Contains("ShowDraft(picking);"),
                    "a placed area is a draft, drawn dashed, given by Order");

        string menu = Source("Map", "OrdersMenu.cs");
        Assert.True(!menu.Contains("public static void Open(") && menu.Contains("public static List<OrderEntry> Entries(CampaignSim sim, Mover mover)")
                    // (Five since I5 added the beach's menu; six with a unit's own, report #7.)
                    && Regex.Matches(menu, @"ShowMenu\(sim, host, ").Count == 6 && menu.Contains("new ContextMenu"),
                    "no mission menu; the right-click menus show entries as context menus");
        XDocument bar = Load(Path.Combine("BottomBar", "BottomBar.xaml"));
        Assert.True(bar.Descendants().Any(e => e.Name.LocalName == "ToggleButton" && Attr(e, "IsChecked") == "{Binding MissionOpen, Mode=TwoWay}"
                                               && Attr(e, "ToolTip") == "{Binding MissionTip}" && Attr(e, "Visibility") == "{Binding MissionVisibility}"),
                    "the bottom bar's MISSION toggle");
        string barModel = Source("BottomBar", "BottomBarViewModel.cs");
        Assert.True(!barModel.Contains("OrdersMenu.Open(") && !barModel.Contains("RowCommand(\"MISSION\""), "MISSION no longer an action button");
        Assert.True(Source("Details", "TaskForceDetailsViewModel.cs").Contains("OrdersMenu.MissionPanelRequested?.Invoke(TaskForce)"), "the task force panel's MISSION");
        string ui = Source("CampaignUI.cs");
        // Docked at the bottom beside AIR OPS and the task force panel, not on them; opening it can't throw into the toggle.
        Assert.True(ui.Contains("WindowService.Show(MissionWindow, _missionPanel.Title, \"MissionPanel.xaml\", _missionPanel, WindowLayout.DockedBesideCorner)")
                    && ui.Contains("OrdersMenu.MissionPanelRequested = ToggleMission;") && ui.Contains("() => WindowService.IsOpen(MissionWindow), SetMissionOpen, () => Game.Session.SharedCampaign.HostLink)")
                    && Between(ui, "private void SetMissionOpen(", "\n        }\n").Contains("catch (Exception e)")
                    && Between(ui, "private void FollowMission(", "\n        }\n").Contains("SetMissionOpen(mover, true)"),
                    "a window docked beside the corner, opened and closed by MISSION, its failures logged");
        Assert.True(Source("Kit", "WindowService.cs").Contains("entry.Layout.DockRightGap"), "the gap used when docking");
        Assert.True(Between(ui, "if (!ReferenceEquals(selection, _lastSelection))", "_bottomBar.Refresh();").Contains("FollowMission(selectedBase == null ? selectedMover : null)")
                    && Between(ui, "private void ShowSalvo(", "\n        }\n").Contains("FollowMission(null)")
                    && Between(ui, "private void ShowEnemy(Mover enemy, bool centre)", "\n        }\n").Contains("FollowMission(enemy)")
                    && Between(ui, "private void OpenScene(", "\n        }\n").Contains("WindowService.Close(MissionWindow)"),
                    "it follows the selection; the deployment scene closes it");
        string guide = Source("Strategy", "GuideViewModel.cs");
        Assert.True(guide.Contains("S(\"The MISSION panel\"") && !guide.Contains("MISSION menu"), "the Guide calls it a panel");
    }

    // (Rework F1) The command's other places: the Admiralty window's Orders and Command tabs (a plain list of our task forces and bases, each
    // bound to CommandRow, Show and Direct control switched there); the contact screen's LEAVE TO COMMANDER, shown for our commanders'
    // contacts, settling it as their own battles are (CommandBattles.Settle); the Options' "needs orders" stop, saved and handed to the
    // fast-forward; none of it worded as a hand-over.
    public static void TheCommandIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument bar = Strip();
        XElement admiralty = bar.Descendants().First(e => Attr(e, "DataContext") == "{Binding Admiralty}");
        string model = Source("Strategy", "AdmiraltyViewModel.cs");
        // ((Rework Q1.0) Its tabs in its window's header: the shared header's tab row over the Admiralty's TabStrip.)
        Assert.True(Load(Path.Combine("Strategy", "Panels", "AdmiraltyWindow.xaml")).Descendants().Any(e => Attr(e, "ContentTemplate") == "{StaticResource TabRow}" && Attr(e, "Content") == "{Binding Tabs}")
                    && Regex.IsMatch(model, @"new PanelHeader\(""Admiralty"", [^;]*, Tabs\)")
                    && admiralty.Elements().Any(e => Attr(e, "Visibility") == "{Binding OrdersTab.Visibility}") && admiralty.Elements().Any(e => Attr(e, "Visibility") == "{Binding CommandTab.Visibility}")
                    && model.Contains("new TabStrip((\"Orders\"") && model.Contains("(\"Command\""),
                    "the Admiralty's Orders and Command tabs");
        // ((Rework Q1.8) The list view's rows (CommandRow: every binding a public member; tests/UI.Tests checks each against its type),
        // kept in place; Direct control switched and Show in the right column, for the box or row selected; no button takes the focus.)
        string command = model + Source("Strategy", "AdmiraltyOrganigram.cs");
        XElement rows = bar.Descendants().First(e => Attr(e, "ItemsSource") == "{Binding CommandRows}");
        foreach (Match binding in Regex.Matches(rows.ToString(), @"\{Binding (\w+)"))
            Assert.True(Regex.IsMatch(command, $@"public [\w<>\.]+ {binding.Groups[1].Value}\b"), $"CommandRow has no public {binding.Groups[1].Value}");
        Assert.True(command.Contains("RowSync.Sync(CommandRows,"), "the tab's rows kept in place");
        XElement detail = bar.Descendants().First(e => Attr(e, "DataContext") == "{Binding Selected}");
        Assert.True(admiralty.Descendants().Where(e => e.Name.LocalName == "Button").All(e => Attr(e, "Focusable") == "False")
                    && detail.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Control}") && detail.Descendants().Any(e => Attr(e, "Command") == "{Binding ShowCommand}")
                    && command.Contains("new SwitchChoice(\"Direct control\"") && command.Contains("new SwitchChoice(\"Delegated\""),
                    "Direct control switched and Show, not focusable");

        XDocument scene = Load(Path.Combine("Contact", "DeploymentScene.xaml"));
        string deployment = Source("Contact", "DeploymentViewModel.cs");
        // (The highlighted default: ((Rework Q3.4) sand and first among the answers), Enter gives it, PLAY BATTLE then plain; the warning
        // line for an important battle.)
        // (Its words: "Leave to commander", or "Stay out" of another command's battle his units are in reach of.)
        XElement leave = scene.Descendants().FirstOrDefault(e => e.Name.LocalName == "Button" && Attr(e, "Content") == "{Binding LeaveText}" && Attr(e, "Command") == "{Binding LeaveCommand}");
        Assert.True(deployment.Contains("LeaveText { get; } = \"Leave to commander\"") && deployment.Contains("LeaveText = \"Stay out\"") && deployment.Contains("CommandBattles.JoinLine(sim, engagement)"),
                    "the button's two readings");
        Assert.True(leave != null && Attr(leave, "Style") == "{StaticResource LeaveButton}" && Attr(leave, "Visibility") == "{Binding LeaveVisibility}" && leave.ElementsBeforeSelf().All(e => e.Name.LocalName != "Button")
                    && scene.Descendants().First(e => Attr(e, "Key") == "LeaveButton").Attributes().Any(a => a.Value == "{StaticResource MainButton}")
                    && deployment.Contains("CommandBattles.Commanders(state, engagement)") && deployment.Contains("CommandBattles.Settle(_sim, _engagement, chosen)") && deployment.Contains("chosen = ScreenDeployment();"),
                    "Leave to commander first and sand, for our commanders' contacts");
        // (Enter polled by CampaignUI, once a press, only for a commanders' contact and not under the odds window; no key binding in
        // the scene, and no button there takes the focus, so Enter never clicks one.)
        string ui = Source("CampaignUI.cs");
        Assert.True(!scene.Descendants().Any(e => e.Name.LocalName == "KeyBinding")
                    && ui.Contains("if (_scene != null && _scene.Commanders && !WindowService.IsOpen(AutoResolveWindow)")
                    && ui.Contains("UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return) || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter)")
                    && ui.Contains("_scene.LeaveCommand?.Execute(null);"),
                    "Enter leaves it to the commander (nothing otherwise)");
        Assert.True(scene.Descendants().Where(e => new[] { "Button", "RadioButton", "CheckBox", "ToggleButton" }.Contains(e.Name.LocalName)).All(e => Attr(e, "Focusable") == "False"),
                    "no button of the scene takes the focus");
        Assert.True(Source("Map", "WaypointLayer.cs").Contains("_sim.State.PendingEngagement != null ? null : CommandRules.LimitOf(_sim.State, _mover)"),
                    "the limit hidden under the contact's screen");
        // ((Rework Q3.4, c1's cuts) One PLAY BATTLE; sand unless the commander's button is there (UI tests: DeploymentViewModelTests).)
        var plays = scene.Descendants().Where(e => e.Name.LocalName == "Button" && Attr(e, "Content") == "PLAY BATTLE").ToList();
        XElement playStyle = scene.Descendants().First(e => Attr(e, "Key") == "PlayButton");
        Assert.True(plays.Count == 1 && Attr(plays[0], "Style") == "{StaticResource PlayButton}" && playStyle.Attributes().Any(a => a.Value == "{StaticResource MainButton}")
                    && playStyle.Descendants().Any(e => e.Name.LocalName == "DataTrigger" && Attr(e, "Binding") == "{Binding Commanders}" && Attr(e, "Value") == "True"),
                    "PLAY BATTLE sand only without the commander's button");
        Assert.True(deployment.Contains("CommandBattles.LeaveWarning(sim, engagement) is string warning") && deployment.Contains("Message = warning;"),
                    "the warning for an important battle in the screen's line");

        // ((Rework M1f-3b) Its switch in the Standing orders' table.)
        Assert.True(StandingOrders.Events.Any(e => e.Stop.Switch == StandingOrders.Switch.StopOnCommanderNeedsOrders)
                    && Source("Strategy", "OptionsViewModel.cs").Contains("public bool StopOnCommanderNeedsOrders")
                    && File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "ModOptions.cs")).Contains("CommanderNeedsOrders = StopOnCommanderNeedsOrders")
                    && File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "ModOptions.cs")).Contains("public bool StopOnCommanderNeedsOrders = true;"),
                    "the needs-orders stop: on by default, saved, handed to the fast-forward");

        Assert.True(!Regex.IsMatch(bar.ToString() + model + scene, @"""[^""]*(Return to automatic|[Hh]and over|Give to commander)[^""]*"""), "no hand-over wording");
    }

    // (Rework F2b) The base's commander: the base screen's Command tab (every binding in it a public property of BaseCommandPanel
    // or its lines, its buttons not focusable: Direct control, Replan, stance, Call me for, the reserve's steppers, "Let the commander set it"),
    // the Admiralty's Command tab switching bases too, the Logistics panel's lock line, and a base commander's notice opening its Command tab.
    public static void TheBaseCommandTabIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument screen = Load(Path.Combine("Base", "BaseScreen.xaml"));
        string panel = Source("Base", "BaseCommandPanel.cs"), model = Source("Base", "BaseScreenViewModel.cs");
        // ((Rework Q2.1, view b5) The tab one of the window's TabStrip (the shared header), its content the Command tab's visibility, bound to the
        // panel; the commander's column beside every tab bound to the same panel: his picture, the Control switch (Direct control / Delegated:
        // the old tick and Release in one), Doing now, Relieve. Every binding a public member: the UI tests' EveryBindingOfTheBaseWindowExists.)
        Assert.True(model.Contains("(\"Command\", CommandTip)") && Regex.IsMatch(model, @"public PanelTab CommandTab\b"), "the Command tab");
        XElement tab = screen.Descendants().First(e => Attr(e, "DataContext") == "{Binding CommandPanel}" && Attr(e.Parent, "Visibility") == "{Binding CommandTab.Visibility}");
        Assert.True(Regex.IsMatch(model, @"public BaseCommandPanel CommandPanel\b"), "shown by the screen's tab, bound to its panel");
        XElement column = screen.Descendants().First(e => Attr(e, "DataContext") == "{Binding CommandPanel}" && Attr(e.Parent, "Name") == "CommanderScroll");
        // ((1.0.3, A1) The Control switch no longer in the column: the Command tab's Control block, a row a
        // base (the port and its co-located airfield), each its own Direct control / Delegated switch.)
        Assert.True(!column.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Control}")
                    && tab.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding ControlRows}")
                    && tab.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Control}" && Attr(e, "ItemTemplate") == "{StaticResource SegmentItem}")
                    && column.Descendants().Any(e => Attr(e, "Command") == "{Binding RelieveCommand}") && column.Descendants().Any(e => Attr(e, "DataContext") == "{Binding Picture}")
                    && !screen.ToString().Contains("{Binding Card}") && panel.Contains("row.Control.Add(new SwitchChoice(\"Direct control\"") && panel.Contains("row.Control.Add(new SwitchChoice(\"Delegated\""),
                    "the commander's column beside every tab; the Control block on the Command tab");
        foreach (string c in new[] { "ReplanCommand", "ReserveDownCommand", "ReserveUpCommand", "Command", "UpCommand", "DownCommand", "LogisticsCommand" })
            Assert.True(tab.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == $"{{Binding {c}}}"), $"the tab's {c}");
        Assert.True(new[] { "{Binding Stances}", "{Binding Calls}" }.All(s => tab.Descendants().Any(e => Attr(e, "ItemsSource") == s && Attr(e, "ItemTemplate") == "{StaticResource SegmentItem}"))
                    && tab.Descendants().Where(e => e.Name.LocalName == "Button").All(e => Attr(e, "Focusable") == "False"), "its switches; its buttons, not focusable");
        Assert.True(panel.Contains("\"Let the commander set it\"") && screen.ToString().Contains("Used when you release it.")
                    && panel.Contains("_sim.AI.Replan(node)") && !panel.Contains("CommandText = \"First\""), "the wording, Replan; no First (up and down)");
        string admiralty = Source("Strategy", "AdmiraltyOrganigram.cs");
        // ((Rework F3-2b) Bases, fleets and sectors: everything but the Theatre's own group.)
        // ((Rework M1a) In Career, only inside the player's post, not the post itself.) ((Rework Q1.8) The right column's Control switch.)
        Assert.True(admiralty.Contains("if (now == null || now.Level == CommandLevel.Theatre || !_controlSwitchable || !Career.CommandsNode(_sim.State, now) || now.Id == tree.PlayerNodeId)")
                    && admiralty.Contains("bool switchable = !theatre && inside && !you;"),
                    "the Admiralty switches bases too");
        XDocument bar = Strip();
        Assert.True(bar.Descendants().Any(e => Attr(e, "Text") == "{Binding LockNote}" && Attr(e, "Visibility") == "{Binding LockNoteVisibility}")
                    && Regex.IsMatch(Source("Strategy", "StockBaseRow.cs"), @"public string LockNote\b") && Source("Strategy", "ConvoysViewModel.cs").Contains("BaseOrders.PlayerSetsLimits(")
                    && Source("Strategy", "ConvoysViewModel.cs").Contains("BaseOrders.PlayerSetsPriority("), "the Logistics panel locks what the player sets, and says so");
        Assert.True(Source("CampaignUI.cs").Contains("message.BaseId != null") && Source("CampaignUI.cs").Contains("_baseScreen.ShowCommandTab();"),
                    "a base commander's notice opens its Command tab");
        Assert.True(!Regex.IsMatch(screen.ToString() + panel, @"""[^""]*(Return to automatic|[Hh]and over|Give to commander)[^""]*"""), "no hand-over wording");
    }

    // (Rework F3-2b) The Command tab grouped by fleet and sector: each header folded by its arrow, its steering lines
    // (choices, whose each is, "Let the commander set it") and a task force's Assign to sector, every binding a public property, every button
    // unfocusable, every list kept in place (RowSync, the rule since F2b); Assign to sector in the MISSION panel and the right-click
    // menu on a group, never a detach; the player reads "sector", never "region".
    public static void TheSectorCommandIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument bar = Strip();
        // ((Rework Q1.8) The list's rows folded by their arrow; the steering of the box or row selected in the right column (the steering
        // lines under every row cut): stance, priorities in order, Call me for (dimmed under direct control), "Let the commander set it", a task
        // force's Assign to sector and its choices.)
        XElement rows = bar.Descendants().First(e => Attr(e, "ItemsSource") == "{Binding CommandRows}");
        XElement detail = bar.Descendants().First(e => Attr(e, "DataContext") == "{Binding Selected}");
        string model = Source("Strategy", "AdmiraltyViewModel.cs") + Source("Strategy", "AdmiraltyOrganigram.cs");
        Assert.True(rows.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding ExpandCommand}"), "a row's fold arrow");
        foreach (string binding in new[] { "{Binding AssignCommand}", "{Binding StanceLetCommand}", "{Binding PrioritiesLetCommand}", "{Binding CallMeLetCommand}", "{Binding UpCommand}", "{Binding Command}" })
            Assert.True(detail.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == binding), $"a button bound to {binding}");
        Assert.True(detail.Descendants().Any(e => Attr(e, "Visibility") == "{Binding SteerVisibility}" && Attr(e, "Opacity") == "{Binding SteerOpacity}")
                    && detail.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Stance}") && detail.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Priorities}")
                    && detail.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding AssignOptions}" && Attr(e, "Visibility") == "{Binding AssignVisibility}"),
                    "the steering (dimmed under direct control) and the sector choices");
        Assert.True(rows.Descendants().Concat(detail.Descendants()).Where(e => e.Name.LocalName == "Button").All(e => Attr(e, "Focusable") == "False"), "no button takes the focus");
        Assert.True(model.Contains("RowSync.Sync(CommandRows, lines,"), "the rows kept in place");
        Assert.True(model.Contains("PlayerSets(n, CommandRules.StanceKey,") && model.Contains("Lines(state, _folded)") && model.Contains("LetCommanderSteer(now, key)")
                    && detail.Descendants().Any(e => Attr(e, "Content") == "Let the commander set it" && Attr(e, "Visibility") == "{Binding StanceLetVisibility}"),
                    "the player's settings locked, handed back");
        Assert.True(model.Contains("AssignToSector(_sim.State, moverId, sectorId)") && model.Contains("\"Direct control\"") && model.Contains("\"Delegated\""),
                    "Assign to sector, Direct control");
        string menu = Source("Map", "OrdersMenu.cs");
        Assert.True(menu.Contains("private static OrderEntry AssignEntry(") && menu.Contains("entry.Key?.StartsWith(\"assign\") != true")
                    && menu.Contains("AssignEntry(sim, other) is OrderEntry assign") && menu.Contains("AssignEntry(sim, taskForce) is OrderEntry assign"),
                    "Assign to sector in the MISSION panel and the right-click menu, no detach");
        // (One name for the player.)
        string region = File.ReadAllText(Path.Combine(UiRoot, "..", "Core", "AI", "RegionCommand.cs"));
        // (Its string literals outside comments, their interpolations taken out: "in {region.Commander}" is code, not a word shown.)
        foreach (string code in new[] { model, menu, region, Source("Map", "SectorLayer.cs"), Source("Strategy", "OptionsViewModel.cs") })
        {
            string text = string.Join("\n", code.Split('\n').Where(l => !l.TrimStart().StartsWith("//")));
            // (Brace groups on one line taken out, innermost first, until none is left: the interpolations with their own quotes.)
            for (string was = null; was != text;)
            {
                was = text;
                text = Regex.Replace(text, @"\{[^{}\n]*\}", "");
            }
            foreach (Match literal in Regex.Matches(text, @"""[^""\n]*"""))
                Assert.True(!Regex.IsMatch(literal.Value, @"\b[Rr]egions?\b"), $"the player reads \"sector\", never \"region\": {literal.Value}");
        }
        Assert.True(!Regex.IsMatch(bar.ToString(), @"\b[Rr]egions?\b"), "the panels' texts: \"sector\"");
    }

    // (0.25, after the carrier air test: "AIR OPS focus") The AIR OPS panels' buttons leave the keyboard to the map as the MISSION
    // panel's (TheMissionPanelIsWired): a focused LAUNCH or READY took Space (pause) and Enter and gave its order again. So do the
    // other panels open on the map whose buttons give orders (the base screen, the task force panel, the bottom bar, the strategy bar's
    // panels: Shipyard, Admiralty, Logistics' convoys, Victory, Options; the formation manager, split and merge); their combo boxes and
    // text boxes keep the keyboard (a callsign picked, a name typed).
    public static void ThePanelsLeaveTheKeyboardToTheMap()
    {
        string[] clickables = { "Button", "ToggleButton", "CheckBox", "RadioButton" };
        foreach (var (file, least) in new[]
                 {
                     (Path.Combine("AirBase", "AirOps.xaml"), 18), (Path.Combine("Base", "BaseScreen.xaml"), 14),
                     (Path.Combine("Details", "TaskForceDetails.xaml"), 12), (Path.Combine("Details", "FlightDetails.xaml"), 8), (Path.Combine("BottomBar", "BottomBar.xaml"), 6), (Path.Combine("Strategy", "StrategyBar.xaml"), 30),
                     (Path.Combine("Formation", "Formation.xaml"), 2), (Path.Combine("Merge", "Merge.xaml"), 6), (Path.Combine("WeatherPanel", "WeatherPanel.xaml"), 8),
                     // ((Rework O6) The INTELLIGENCE window.)
                     (Path.Combine("Intel", "IntelWindow.xaml"), 24),
                     // ((Rework Q1.0) The strip panels' windows, the Fleet's docked part and the shared styles.)
                     (Path.Combine("Strategy", "Panels", "MessagesWindow.xaml"), 3), (Path.Combine("Strategy", "Panels", "AdmiraltyWindow.xaml"), 20),
                     (Path.Combine("Strategy", "Panels", "VictoryWindow.xaml"), 6), (Path.Combine("Strategy", "Panels", "FrontsWindow.xaml"), 1),
                     (Path.Combine("Strategy", "Panels", "LogisticsWindow.xaml"), 10), (Path.Combine("Strategy", "Panels", "ShipyardWindow.xaml"), 3),
                     // ((Rework Q1.6) The Economy window's one control is its switch, StripStyles.xaml's SegmentItem: counted there.)
                     (Path.Combine("Strategy", "Panels", "EconomyWindow.xaml"), 0), (Path.Combine("Strategy", "Panels", "FleetPanel.xaml"), 3),
                     (Path.Combine("Kit", "StripStyles.xaml"), 2),
                 })
        {
            XDocument panel = Load(file);
            var clickable = panel.Descendants().Where(e => clickables.Contains(e.Name.LocalName)).ToList();
            Assert.True(clickable.Count >= least && clickable.All(e => Attr(e, "Focusable") == "False"),
                        $"{file}: its buttons and ticks not focusable ({clickable.Count(e => Attr(e, "Focusable") != "False")} of {clickable.Count} still are)");
            Assert.True(panel.Descendants().Where(e => e.Name.LocalName == "ComboBox" || e.Name.LocalName == "TextBox").All(e => Attr(e, "Focusable") == null),
                        $"{file}: its combo boxes and text boxes keep the keyboard");
        }
        // ((Rework Q2.2) The shared AIR OPS: READY, LAUNCH, ALERT and the stepper.)
        XDocument airOps = Load(Path.Combine("AirBase", "AirOps.xaml"));
        Assert.True(new[] { "{Binding ReadyCommand}", "{Binding LaunchCommand}", "{Binding AlertCommand}", "{Binding MostCommand}" }
                        .All(c => airOps.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == c && Attr(e, "Focusable") == "False")),
                    "READY, LAUNCH, ALERT and max");
    }

    // ((Rework M1a) Career's scope in the views the tests can't run: the bottom bar's RTB only for a flight of the player's
    // command (else its line); an in-port group's name a box only for one of his command (the base screen), plain text for another's; the
    // contact screen's line naming the friendly groups outside his command.)
    public static void CareerScopeInTheBarAndTheBaseScreen()
    {
        string bar = File.ReadAllText(Path.Combine(UiRoot, "BottomBar", "BottomBarViewModel.cs"));
        int outside = bar.IndexOf("Career.OutsideText(_sim.State, flight) is string outside"), rtb = bar.IndexOf("new RowCommand(\"RTB\"");
        // ((Tutorial lessons, the lock in the UI) Career.MayOrder: his command, and opened by the lessons while they run.)
        Assert.True(outside > 0 && rtb > outside && bar.Contains("if (Career.MayOrder(_sim.State, flight))"), "RTB only for his flights, the line for another's");
        string screen = File.ReadAllText(Path.Combine(UiRoot, "Base", "BaseScreenViewModel.cs"));
        Assert.True(screen.Contains("public bool CanRename => Career.MayOrder(_sim.State, TaskForce);") && Regex.IsMatch(screen, @"if \(!CanRename\)\s*return;"),
                    "a group outside his command isn't renamed");
        XDocument view = Load(Path.Combine("Base", "BaseScreen.xaml"));
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "TextBox" && Attr(e, "Text")?.StartsWith("{Binding Name") == true && Attr(e, "Visibility") == "{Binding NameBoxVisibility}")
                    && view.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding Name}" && Attr(e, "Visibility") == "{Binding NameTextVisibility}"),
                    "the name a box or plain text");
        XDocument scene = Load(Path.Combine("Contact", "DeploymentScene.xaml"));
        Assert.True(scene.Descendants().Any(e => Attr(e, "Text") == "{Binding OutsideCommand}" && Attr(e, "Visibility") == "{Binding OutsideCommandVisibility}"),
                    "the contact screen names the groups outside his command");
    }

    // (0.25, the audit's batch 1: fog of war on the map) What its UI fixes rely on: the task force panel's escort stations and Follow
    // for our groups only, the panel itself opened for ours only, an enemy convoy's dot described as a contact (F01); a convoy's dot
    // leaving a map tool's click to the tool (F43); the depot badge set again when its base changes hands (F45).
    public static void FogOfWarGuardsOnTheMap()
    {
        Assert.True(Load(Path.Combine("Details", "TaskForceDetails.xaml")).Descendants()
                        .Any(e => Attr(e, "Command") == "{Binding FormationCommand}" && Attr(e, "Visibility") == "{Binding FormationVisibility}"),
                    "the escort stations button has a visibility");
        string details = File.ReadAllText(Path.Combine(UiRoot, "Details", "TaskForceDetailsViewModel.cs"));
        // ((Rework M1a) The escort stations: in Career only for a group of the player's command, Sim/Career.Commands (ours in Theatre Commander).)
        Assert.True(details.Contains("FollowVisibility => TaskForce.AtSea && _sim.State.IsPlayerSide(TaskForce.SideId)")
                    && details.Contains("FormationVisibility => InCommand && (TaskForce.Convoy == null ||") &&
                    details.Contains("MapOrders.ConvoyFormation(_sim, TaskForce)") && details.Contains("bool InCommand => Career.Commands(_sim.State, TaskForce)"), "Follow and the escort stations: ours only");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        Assert.True(ui.Contains("new ConvoyLayer(sim, ShowDetails, ShowEnemy)") && Regex.IsMatch(ui, @"void ShowDetails\(TaskForce taskForce\)\s*\{[^}]*IsPlayerSide"),
                    "an enemy convoy's dot described as a contact; the panel ours only");
        string convoys = File.ReadAllText(Path.Combine(UiRoot, "Map", "ConvoyLayer.cs"));
        Assert.True(convoys.Contains("bool tool = DrawingTools.InUse") && convoys.Contains("_describe(clicked)"), "a map tool's click isn't the dot's");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Map", "SalvoLayer.cs")).Contains("bool tool = DrawingTools.InUse"), "nor the missiles' marker's");
        string bases = File.ReadAllText(Path.Combine(UiRoot, "Map", "BaseLayer.cs"));
        Assert.True(bases.Contains("marker.Depot.Visibility = _sim.State.IsDepot(marker.Base)"), "the depot badge follows its holder");
    }

    // (0.25, the audit's batch 7: UI panels) What its fixes rely on, in the views the tests can't run: the panels' rows kept and updated
    // in place by Core/Sim/RowSync (F11 Intelligence, F12 the bottom bar's fields and buttons, F38 Admiralty, Shipyard orders,
    // Messages); a drawn area's corner handles above the waypoints' squares (F15); the selected group's own symbol looked through
    // by a right-click (F16); a docked paper closed by a panel or the base screen (F37); the panels' scroll back to the top (F39);
    // the bottom bar's long values cut short with their tooltip (F41); a flight's aircraft in place (F42); the formation plot drawn
    // again when the group's ships change (F44).
    public static void ThePanelsKeepTheirRowsUnderTheMouse()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        // (The part of `code` from `from` to `to`: a method's body, roughly.)
        string Between(string code, string from, string to)
        {
            int start = code.IndexOf(from), end = start < 0 ? -1 : code.IndexOf(to, start + from.Length);
            return start < 0 ? "" : end < 0 ? code.Substring(start) : code.Substring(start, end - start);
        }
        // ((Rework O6) The Intelligence panel's rows are the INTELLIGENCE window's now, synced in its tabs' own methods: TheIntelWindowIsWired.)
        foreach (var (file, lists) in new[] { (Path.Combine("BottomBar", "BottomBarViewModel.cs"), new[] { "Fields", "Actions" }),
                                             (Path.Combine("Strategy", "ProcurementViewModel.cs"), new[] { "Building" }),
                                             // ((Rework Q1.1) The messages by day: the days synced in Refresh, each open day's rows in FillDay.)
                                             (Path.Combine("Strategy", "MessagesViewModel.cs"), new[] { "Filters", "Days" }) })
        {
            // ((Rework Q4.1) The bar's lists synced in its Rebuild, behind Refresh's signature.)
            string refresh = Between(Source(file), file.Contains("BottomBar") ? "private void Rebuild()" : "public override void Refresh()", "\n        }\n");
            foreach (string list in lists)
                Assert.True(Regex.IsMatch(refresh, $@"RowSync\.Sync\(\s*{list}\b") && !refresh.Contains($"{list}.Clear()") && !refresh.Contains($"{list} = new ObservableCollection"),
                            $"{file}: {list} kept, synced in place");
        }
        // ((Rework Q1.8) The Admiralty's orders rebuilt each in its own part (BuildOffers, BuildUnderWay, BuildPast), on its signature: synced, never
        // cleared.)
        string orders = Source("Strategy", "AdmiraltyViewModel.cs");
        foreach (string list in new[] { "Offers", "UnderWay", "Past" })
            Assert.True(Regex.IsMatch(orders, $@"RowSync\.Sync\({list}, ") && !orders.Contains($"{list}.Clear()"), $"AdmiraltyViewModel.cs: {list} kept, synced in place");
        Assert.True(Regex.IsMatch(Between(Source("Strategy", "FleetViewModel.cs"), "void UpdateFlight(", "\n        }\n"), @"row\.Aircraft\s*="),
                    "a flight's aircraft read again (F42)");
        string waypoints = Source("Map", "WaypointLayer.cs");
        Assert.True(Regex.IsMatch(Between(waypoints, "Rectangle CreateHandle(", "\n        }\n"), @"Panel\.SetZIndex\(handle,")
                    && Regex.IsMatch(Between(waypoints, "void ShowWaypoints(", "\n        }\n"), @"Square\.IsHitTestVisible\s*="),
                    "the corner handles above the waypoints, a square on a corner taking no click (F15)");
        string patch = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Patches", "RightClickOrdersPatch.cs"));
        // ((Rework M1a) The click taken after the own symbol is looked through (an earlier one only refuses a group outside the player's command).)
        int own = patch.IndexOf("ReferenceEquals(clicked, mover)"), taken = own < 0 ? -1 : patch.IndexOf("_lastClick = args;", own);
        Assert.True(own > 0 && taken > own && patch.Substring(own, taken - own).Contains("HitTestResultBehavior.Continue"),
                    "the selected group's own symbol looked through, the click not taken (F16)");
        string ui = Source("CampaignUI.cs");
        Assert.True(Between(ui, "PanelOpened += open =>", "};").Contains("ClosePapers()") && Between(ui, "void OpenBase(", "void CloseBase(").Contains("ClosePapers()")
                    && Between(ui, "void OpenScene(", "\n        }\n").Contains("ClosePapers()"),
                    "the papers closed by a panel, the base screen and a contact (F37)");
        Assert.True(Regex.IsMatch(Between(ui, "_strategy.Switched +=", ";"), @"FindName\(""PanelScroll""\)[\s\S]*ScrollToTop\(\)")
                    && Strip().Descendants().Count(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Name") == "PanelScroll") == 1,
                    "the panels' one ScrollViewer named, back to its top on a switch (F39)");
        XDocument bar = Load(Path.Combine("BottomBar", "BottomBar.xaml"));
        XElement fields = bar.Descendants().FirstOrDefault(e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == "{Binding Fields}");
        Assert.True(fields != null && Attr(fields, "ToolTip") == "{Binding FieldsTip}"
                    && fields.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "TextTrimming") == "CharacterEllipsis" && Attr(e, "MaxWidth") != null),
                    "the bottom bar's long values cut short, every field whole in the bar's tooltip (F41)");
        Assert.True(Regex.IsMatch(Between(Source("Formation", "FormationViewModel.cs"), "private bool Update()", "\n        }\n"), @"_ships[\s\S]*Redraw\?\.Invoke\(\)"),
                    "the formation plot drawn again when its ships change (F44)");
    }

    // (0.25, the Admiralty outcome paper) The paper's window: the heading, the paper, Show on map and CLOSE bound; the campaign screen
    // shows it after the victory panel and before new offers' briefings, which wait for it; a panel, the scene or a briefing hides it
    // unread; the driver holds the clock while one is unread, and pauses in the frame one comes; NEXT swaps the paper in place.
    public static void TheOutcomePaperIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        string Between(string code, string from, string to)
        {
            int start = code.IndexOf(from), end = start < 0 ? -1 : code.IndexOf(to, start + from.Length);
            return start < 0 ? "" : end < 0 ? code.Substring(start) : code.Substring(start, end - start);
        }
        // ((Rework Q3.1) On the papers' one window, Paper.xaml, its members PaperViewModel's.)
        XDocument window = Load(Path.Combine("Report", "Paper.xaml"));
        string[] bindings = window.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).Where(v => v.StartsWith("{Binding")).ToArray();
        foreach (string bound in new[] { "{Binding Heading}", "{Binding Waiting}", "{Binding Paper}", "{Binding ShowCommand}", "{Binding ShowVisibility}", "{Binding MainCommand}", "{Binding MainText}", "{Binding Note}" })
            Assert.True(bindings.Contains(bound), $"Paper.xaml binds {bound}");
        string model = Source("Report", "PaperViewModel.cs");
        foreach (string property in new[] { "Heading", "Tone", "Waiting", "Paper", "ShowCommand", "ShowVisibility", "MainCommand", "MainText", "MainTip", "Note", "NoteTip" })
            Assert.True(Regex.IsMatch(model, $@"public [\w<>]+ {property}\b"), $"PaperViewModel.{property}");
        Assert.True(Source("Report", "OutcomeViewModel.cs").Contains("class OutcomeViewModel : PaperViewModel") && Source("Report", "OutcomeViewModel.cs").Contains("\"NEXT\" : \"CLOSE\""), "NEXT or CLOSE");
        string ui = Source("CampaignUI.cs");
        string tick = Between(ui, "public void Tick()", "_convoys.Hidden");
        int report = tick.IndexOf("ShowReport);"), victory = tick.IndexOf("ShowVictory);"), outcome = tick.IndexOf("OutcomeTick();"), briefing = tick.IndexOf("ShowBriefing);");
        Assert.True(report > 0 && report < victory && victory < outcome && outcome < briefing, "after the report and victory panel, before the offers' briefings");
        Assert.True(Between(ui, "private void ShowBriefing()", "\n        }\n").Contains("_sim.Admiralty.NextOutcome != null"), "offers wait for the outcome papers");
        Assert.True(Between(ui, "private void ClosePapers()", "\n        }\n").Contains("HideOutcome()") && Between(ui, "private void OpenBriefing(", "\n        }\n").Contains("HideOutcome()")
                    && Between(ui, "private void ReadSitrep()", "\n        }\n").Contains("HideOutcome()"), "hidden unread by a panel, the scene, a briefing, the SITREP");
        string driver = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "CampaignDriver.cs"));
        Assert.True(Regex.IsMatch(driver, @"bool paper = CampaignSession\.UI\?\.OutcomeHolds == true;") && Regex.IsMatch(driver, @"bool contact = [^;]*\bpaper\b")
                    && Regex.IsMatch(driver, @"decided \|\| paper \? 0\.0 : GameTime\.deltaTime") && driver.Contains("OutcomePausedClock()"),
                    "the clock held (by the campaign screen) while a paper is unread, shown or waiting; a pause for it alone noted");
        Assert.True(Regex.Matches(driver, @"UI\?\.SayOutcomeHolds\(\)").Count == 2, "Space and Play under the hold say why");
        string run = Between(driver, "decided || paper ? 0.0", "Guard(\"Clock\"");
        Assert.True(run.Contains("UI?.OutcomeHolds == true") && run.Contains("PauseFor("), "paused in the frame the outcome comes");
        // ((Rework D2) With a standing peace offer's hold beside it, PeaceHolds, its own failure guard.)
        // ((Rework M1e) And an unread award's citation, AwardHolds.)
        // ((Rework M1b) And HQ's career paper, CareerPaperHolds.)
        Assert.True(Regex.IsMatch(ui, @"public bool OutcomeHolds => !_outcomeFailing && _sim\.Admiralty\.NextOutcome != null \|\| PeaceHolds \|\| AwardHolds \|\| CareerPaperHolds;")
                    && ui.Contains("private bool PeaceHolds => !_peaceFailing"), "no hold while the paper can't be shown");
        foreach (string step in new[] { "ShowOpening", "GuideClock", "ShowContact", "ShowMerge", "CheckSplit", "ShowReport", "ShowVictory", "ShowBriefing" })
            Assert.True(Regex.IsMatch(tick, $@"TickPart\(""[^""]+"", {step}\);"), $"{step} on its own");
        Assert.True(Between(ui, "private void OutcomeTick()", "\n        }\n").Contains("TickPart(\"Outcome paper\", ShowOutcome)"), "the paper on its own, the hold let go if it keeps failing");
        string resume = Between(ui, "private void ResumeAfterOutcome()", "\n        }\n");
        Assert.True(resume.IndexOf("_split != null") > 0 && resume.IndexOf("_split != null") < resume.LastIndexOf("_outcomePaused = false"), "the resume kept while the split panel is open");
        string show = Between(ui, "private void ShowOutcome()", "\n        }\n");
        Assert.True(show.Contains(".Max(o => o.Id)") && show.Contains("GameAlerts.Raise(") && show.Contains("_outcomePaused = false") && show.Contains("ResumeAfterOutcome()"),
                    "each new outcome noticed by the newest id, told when its paper must wait; a pause not ours forgotten; a resume put off tried again");
        string close = Between(ui, "private void CloseOutcome()", "\n        }\n");
        string present = Between(ui, "private void PresentOutcome(OrderOutcome next)", "\n        }\n");
        Assert.True(close.IndexOf("PresentOutcome(next)") >= 0 && close.IndexOf("PresentOutcome(next)") < close.IndexOf("WindowService.Close(OutcomeWindow)") &&
                    present.Contains("WindowService.Show(OutcomeWindow") && present.Contains("WindowService.ModelOf(OutcomeWindow) == paper") &&
                    present.IndexOf("WindowService.Show(OutcomeWindow") < present.IndexOf("_outcomeShown = next;"),
                    "NEXT swaps the paper in the open window");
    }

    public static void MultiplayerDecisionsRequireAWindowBeforeTreatingItsAbsenceAsAnAnswer()
    {
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs")).Replace("\r\n", "\n");
        void Check(string method, string key, string visible)
        {
            int start = ui.IndexOf("private void " + method + "(", System.StringComparison.Ordinal);
            string body = ui.Substring(start, ui.IndexOf("\n        }\n", start, System.StringComparison.Ordinal) - start);
            int show = body.IndexOf("WindowService.Show(" + key, System.StringComparison.Ordinal);
            int check = show < 0 ? -1 : body.IndexOf("WindowService.ModelOf(" + key, show, System.StringComparison.Ordinal);
            Assert.True(show >= 0 && check > show && body.LastIndexOf(visible, System.StringComparison.Ordinal) > check,
                method + " records only a successfully hosted decision");
        }
        Check("ShowPeace", "PeaceWindow", "_peaceShown = offer.Id");
        Check("ShowMerge", "MergeWindow", "_mergeShown = merge");
        Check("ShowSplit", "SplitWindow", "_sim.Held = true");
        Check("ShowVictory", "VictoryWindow", "_sim.State.VictoryShown = true");
        var shared = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.Shared.cs"));
        Assert.True(shared.Contains("if (WindowService.ModelOf(PeaceWindow) == terms) _guestPeace = offer.Id") &&
            shared.Contains("_guestOpening = WindowService.ModelOf(SitrepWindow) as SitrepViewModel") &&
            shared.Contains("if (_guestOpening != null && !WindowService.IsOpen(SitrepWindow))") &&
            shared.Contains("ReadPrompts.Add(\"opening\")") &&
            shared.Contains("if (_strategy.AdmiraltyOpen) read.Add"), "a failed guest window stays eligible");
    }

    // (0.26, battle viewer) The viewer's window: light text at its root (Noesis' default is black), the plot's canvas, the log's scroller and
    // the report's host named as UI/CampaignUI finds them; every button and tick unfocusable (the keyboard stays the map's); every binding of
    // the view a property of BattleViewerViewModel, of its rows' items or of its tabs (Kit/Tabs' PanelTab); the unit symbol the game's UnitIcons style through an element named
    // UnitIcon (as the deployment screen's); and Auto-resolve opens the viewer, which applies the battle (no longer Resolve then Apply at once).
    public static void TheBattleViewerIsWired()
    {
        XDocument view = Load(Path.Combine("Viewer", "BattleViewer.xaml"));
        XElement root = view.Root;
        Assert.True(Attr(root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}", "light text at the root");
        foreach (var (kind, name) in new[] { ("Canvas", "Plot"), ("ScrollViewer", "LogScroll"), ("ContentControl", "ReportHost") })
            Assert.True(view.Descendants().Any(e => e.Name.LocalName == kind && Attr(e, "Name") == name), $"{kind} {name}");
        var clickable = view.Descendants().Where(e => e.Name.LocalName == "Button" || e.Name.LocalName == "CheckBox").ToList();
        Assert.True(clickable.Count >= 15 && clickable.All(e => Attr(e, "Focusable") == "False"), $"{clickable.Count(e => Attr(e, "Focusable") != "False")} of {clickable.Count} focusable");
        // (Line endings as the checkout has them: the code is cut out below by "\n        }\n".)
        // ((Rework Q3.5) The header's KPIs and the switches: PanelHeader's Kpi and SwitchChoice; the timeline's own heights (ElementName) the view's.)
        string model = (File.ReadAllText(Path.Combine(UiRoot, "Viewer", "BattleViewerViewModel.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Kit", "Tabs.cs"))
                        + File.ReadAllText(Path.Combine(UiRoot, "Kit", "PanelHeader.cs"))).Replace("\r\n", "\n");
        // (The view's own, the shared styles' being checked with the models they bind: BattleViewerViewModelTests.EveryBindingExists types them all.)
        foreach (string bound in XDocument.Parse(File.ReadAllText(Path.Combine(UiRoot, "Viewer", "BattleViewer.xaml"))).Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value)
                     .Where(v => v.StartsWith("{Binding ") && !v.Contains("ElementName=")))
        {
            string property = Regex.Match(bound, @"\{Binding (\w+)").Groups[1].Value;
            Assert.True(Regex.IsMatch(model, $@"public [\w<>.]+ {property}\b"), $"BattleViewer.xaml binds {property}, which no item has");
        }
        foreach (string command in new[] { "SkipCommand", "BreakOffAllCommand", "AutoZoomCommand" })
            Assert.True(view.Descendants().Any(e => Attr(e, "Command") == $"{{Binding {command}}}"), $"a button for {command}");
        // ((Rework Q3.5) Pause and the speeds a segmented switch.)
        Assert.True(view.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Playback}" && Attr(e, "ItemTemplate") == "{StaticResource SegmentItem}")
                    && model.Contains("new SwitchChoice(\"Pause\", PauseCommand") && model.Contains("new SwitchChoice(\"×1\", Speed1Command") && model.Contains("new SwitchChoice(\"×2\", Speed2Command")
                    && model.Contains("new SwitchChoice(\"×4\", Speed4Command"), "the playback's switch");
        // ((A1: the AUTO button was covered) AUTO the shared button: 24 high, the label centred by its template.)
        XElement auto = view.Descendants().Single(e => Attr(e, "Command") == "{Binding AutoZoomCommand}");
        Assert.True(Attr(auto, "Style") == "{StaticResource AutoButton}" && Attr(auto, "Height") == null, "AUTO's label fits");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "CheckBox" && Attr(e, "IsChecked") == "{Binding FightToEnd, Mode=TwoWay}"), "Fight to the end");
        XDocument icon = Load(Path.Combine("Viewer", "ViewerIcon.xaml"));
        Assert.True(icon.Descendants().Any(e => e.Name.LocalName == "ContentControl" && Attr(e, "Name") == "UnitIcon" && Attr(e, "Style") == "{DynamicResource UnitIcons}"),
                    "the game's unit symbols");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs")).Replace("\r\n", "\n");
        int start = ui.IndexOf("private void AutoResolveBattle(BattlePlan plan)"), end = ui.IndexOf("WindowService.Show(AutoResolveWindow", start);
        string autoResolve = ui.Substring(start, end - start);
        Assert.True(autoResolve.Contains("StartViewer(plan, seed, model.FightToEnd)") && !autoResolve.Contains("AutoResolve.Resolve(") && !autoResolve.Contains("Battles.Apply("),
                    "Auto-resolve opens the viewer");
        Assert.True(ui.Contains("_viewed = new ViewedBattle(steps, outcome => ApplyResolved(plan, outcome))") && ui.Contains("_sim.Held = true;") && ui.Contains("_sim.Held = _heldBeforeViewer;"),
                    "applied once; the clock held while watched");
        // ((0.26, battle viewer redesign: plan 10c) No jump to the report: the report made is offered (its tab), never chosen by itself; the
        // "Battle over" bar's SEE THE REPORT and REPLAY, the replay's half hours, the salvos a click away; the game's combat sounds, not the
        // sensor switch and the teletype.)
        int at = model.IndexOf("internal void ReportReady(");
        string ready = at < 0 ? "" : model.Substring(at, model.IndexOf("\n        }\n", at) - at);
        Assert.True(!ready.Contains("Choose(") && model.Contains("SeeReportCommand = Command(\"Viewer: see the report\", () => Choose(_reportTab))")
                    && ui.Contains("_viewer.ReportReady(report);") && !ui.Contains("_viewer.ShowReport()"), "the report only when asked");
        foreach (string command in new[] { "SeeReportCommand", "ReplayCommand", "ReplayBackCommand", "ReplayNextCommand" })
            Assert.True(view.Descendants().Any(e => Attr(e, "Command") == $"{{Binding {command}}}"), $"a button for {command}");
        Assert.True(view.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding FeedSwitch}") && model.Contains("new SwitchChoice(\"Salvos\", SalvosCommand"), "the salvos a click away");
        string sounds = File.ReadAllText(Path.Combine(UiRoot, "Viewer", "ViewerSounds.cs"));
        Assert.True(!sounds.Contains("sensor_switch") && !sounds.Contains("teletype") && sounds.Contains("\"audio/weapons/ssm_medium\"")
                    && sounds.Contains("\"audio/explosions/explosion_medium_distant\"") && sounds.Contains("FindMatchingGroups(\"Sfx\")"), "the game's combat sounds on its Sfx group");
        // (The action report: every binding a property of its model's items, the losses with the game's symbols, key moments, the timeline.)
        XDocument report = Load(Path.Combine("Report", "BattleReport.xaml"));
        // ((Rework Q3.2) Its rows the game's profile rows (FleetPictureRow), its header the shared one's KPIs (PanelHeader); bindings checked by
        // type in tests/UI.Tests' report tests too.)
        string reportModel = File.ReadAllText(Path.Combine(UiRoot, "Report", "BattleReportViewModel.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Strategy", "FleetViewModel.cs"))
                             + File.ReadAllText(Path.Combine(UiRoot, "Kit", "PanelHeader.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Kit", "Tabs.cs"));
        // (Its own file's bindings; the shared styles' are read by their own contexts in those tests.)
        XDocument reportOwn = XDocument.Load(Path.Combine(UiRoot, "Report", "BattleReport.xaml"));
        foreach (string bound in reportOwn.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).Where(v => v.StartsWith("{Binding ")))
        {
            string property = Regex.Match(bound, @"\{Binding (\w+)").Groups[1].Value;
            Assert.True(Regex.IsMatch(reportModel, $@"public [\w<>.]+ {property}\b"), $"BattleReport.xaml binds {property}, which no item has");
        }
        Assert.True(report.Descendants().Any(e => e.Name.LocalName == "ContentControl" && Attr(e, "Name") == "UnitIcon" && Attr(e, "Style") == "{DynamicResource UnitIcons}"),
                    "the losses' symbols, the game's");
        foreach (string list in new[] { "OurLosses", "EnemyLosses", "KeyMoments", "TimelineColumns", "OurTimeline", "EnemyTimeline", "EwSides" })
            Assert.True(report.Descendants().Any(e => Attr(e, "ItemsSource") == $"{{Binding {list}}}"), $"the report shows {list}");
        // ((0.26, auto-resolve 10d D) The EW panel: why there is none (an old save's), each side's lines, the radars behind their button,
        // unfocusable as the salvos' (the shared GameButton). ((Rework Q3.2) Its own tab, "Electronic warfare".)
        XElement ewButton = report.Descendants().SingleOrDefault(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding EwRadarsCommand}");
        Assert.True(report.Descendants().Any(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Visibility") == "{Binding EwTab.Visibility}")
                    && report.Descendants().Any(e => Attr(e, "Text") == "{Binding EwMissing}") && report.Descendants().Any(e => Attr(e, "Text") == "{Binding EwRadars}" && Attr(e, "Visibility") == "{Binding EwRadarsVisibility}")
                    && ewButton != null && Attr(ewButton, "Style") == "{StaticResource GameButton}" && Attr(ewButton, "Content") == "{Binding EwRadarsButtonText}",
                    "the EW panel wired");
    }

    // (0.26, auto-resolve step 10: a range of outcomes only, best / typical / worst case) The
    // auto-resolve window's range: ((Rework Q3.3) a range bar each for ours, theirs and ours with the unseen groups (RangeRow:
    // Figures; the method in one (i): tests/UI.Tests' AutoResolveViewModelTests has the texts, the layout and every binding by type); no expected-loss
    // lines and no warning; "Fight to the end" kept; every binding has its property; the odds worked out only on what the player can weigh
    // (Assumed, WithOthers), never the true plan.
    public static void TheOddsWindowShowsARange()
    {
        XDocument view = Load(Path.Combine("Contact", "AutoResolve.xaml"));
        Assert.True(Attr(view.Root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}", "light text at the root");
        foreach (string range in new[] { "OursRange", "TheirsRange", "OthersRange" })
            Assert.True(view.Descendants().Any(e => e.Name.LocalName == "ContentControl" && Attr(e, "Content") == $"{{Binding {range}}}" && Attr(e, "ContentTemplate") == "{StaticResource RangeRow}"), $"a range bar for {range}");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding Figures}") && view.Descendants().Any(e => Attr(e, "ToolTip") == "{Binding Method}"), "the figures; the method in its (i)");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "CheckBox" && Attr(e, "IsChecked") == "{Binding FightToEnd, Mode=TwoWay}"), "Fight to the end");
        string model = File.ReadAllText(Path.Combine(UiRoot, "Contact", "AutoResolveViewModel.cs"));
        // ((Rework Q3.3) The view's own file (the shared styles' bindings are read by type in tests/UI.Tests); a unit row's picture members are its base's, FleetPictureRow.)
        string members = model + File.ReadAllText(Path.Combine(UiRoot, "Strategy", "FleetViewModel.cs"));
        XDocument own = XDocument.Parse(File.ReadAllText(Path.Combine(UiRoot, "Contact", "AutoResolve.xaml")));
        foreach (string bound in own.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).Where(v => v.StartsWith("{Binding ")))
        {
            string property = Regex.Match(bound, @"\{Binding (\w+)").Groups[1].Value;
            Assert.True(Regex.IsMatch(members, $@"public [\w<>.]+ {property}\b"), $"AutoResolve.xaml binds {property}, which the model hasn't");
        }
        string shown = view.ToString() + model + File.ReadAllText(Path.Combine(UiRoot, "..", "Core", "Sim", "AutoResolveOdds.cs"));
        Assert.True(!shown.Contains("OurLoss") && !shown.Contains("EnemyLoss") && !Regex.IsMatch(shown, @"""[^""\n]*(beyond|outrange|warning|Warning)[^""\n]*"""),
                    "no expected-loss lines, no warning text");
        // (The runs spread over frames; closing, RESOLVE and ticking Fight to the end handled while it's still working) Each way
        // of the checkbox worked out once, a tick starting the new work in place of the old; the window opens on "Working out the odds".
        Assert.True(model.Contains("_worked.TryGetValue(value, out var odds)") && model.Contains("_work = _start(value);") && model.Contains("ShowWorking();")
                    && model.Contains("internal void Cancel() => _work = null;"), "Fight to the end: once each way, the old work dropped");
        Assert.True(!Regex.IsMatch(model, @"EstimateOf\(|\.Step\(\s*AutoResolve\.EstimateRuns"), "the window never works the odds out at once");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs")).Replace("\r\n", "\n");
        int start = ui.IndexOf("private void AutoResolveBattle(BattlePlan plan)"), end = ui.IndexOf("WindowService.Show(AutoResolveWindow", start);
        string autoResolve = ui.Substring(start, end - start);
        Assert.True(!autoResolve.Contains("EstimateOf(") && autoResolve.Contains("BattlePlan assumed = AutoResolve.Assumed(plan, _sim.State, _sim.Catalog);")
                    && autoResolve.Contains("BattlePlan others = AutoResolve.WithOthers(plan, _sim.State, _sim.Catalog);")
                    && autoResolve.Contains("new AutoResolveOdds.Work(assumed, others, _sim.Catalog, seed, fightToEnd)"), "the odds of what the player knows, over frames");
        int resolve = autoResolve.IndexOf("model.Cancel();"), viewer = autoResolve.IndexOf("StartViewer(plan, seed, model.FightToEnd)");
        Assert.True(resolve >= 0 && resolve < viewer && Regex.Matches(autoResolve, @"model\.Cancel\(\);").Count == 2, "RESOLVE and Back drop the work; RESOLVE waits on nothing");
        Assert.True(ui.Contains("_oddsFrame = OddsFrame;") && ui.Contains("TickPart(\"Auto-resolve odds\", _oddsFrame);") && ui.Contains("if (!ReferenceEquals(WindowService.ModelOf(AutoResolveWindow), _odds))"),
                    "stepped every frame, dropped once the window is gone");
    }

    // (0.26, auto-resolve test menu: a second tab next to the AI dev battles, the options, WATCH and Run 1,000
    // times with a statistics screen) The test panel's two tabs (BATTLE AI, AUTO-RESOLVE: Kit/Tabs), each its own block; the AUTO-RESOLVE
    // tab's four options (combo boxes keeping the keyboard, two-way), its three lists sharing one row template whose WATCH and RUN 1,000 TIMES
    // are unfocusable and say why when greyed, and no Day / Night in it; every binding of the panel and of the statistics window a public
    // member of their models; CampaignUI steps the runs every frame and drops them with their window, watches a test applying nothing, and
    // fights the benchmarks on the game's own data for their year.
    public static void TheAutoResolveTestTabIsWired()
    {
        XDocument view = Load(Path.Combine("Cheats", "AiTests.xaml"));
        Assert.True(Attr(view.Root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}", "light text at the root");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == "{Binding Tabs.Items}"), "the tab strip");
        XElement Block(string tab) => view.Descendants().Single(e => e.Name.LocalName == "StackPanel" && Attr(e, "Visibility") == $"{{Binding {tab}.Visibility}}");
        XElement ai = Block("AiTab"), resolve = Block("ResolveTab");
        Assert.True(ai.Descendants().Any(e => Attr(e, "Command") == "{Binding DayCommand}") && !resolve.Descendants().Any(e => Attr(e, "Content") == "Day" || Attr(e, "Content") == "Night"),
                    "Day and Night only in the Battle AI tab");
        foreach (var (items, selected) in new[] { ("Sides", "Side"), ("Weathers", "Weather"), ("Starts", "Start"), ("Emcons", "Emcon") })
            Assert.True(resolve.Descendants().Any(e => e.Name.LocalName == "ComboBox" && Attr(e, "ItemsSource") == $"{{Binding {items}}}"
                                                       && Attr(e, "SelectedItem") == $"{{Binding {selected}, Mode=TwoWay}}" && Attr(e, "Focusable") == null), $"the {selected} option");
        foreach (string list in new[] { "BenchmarkRows", "AiRows", "BigRows" })
            Assert.True(resolve.Descendants().Any(e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == $"{{Binding {list}}}" && Attr(e, "ItemTemplate") == "{StaticResource ResolveRow}"),
                        $"the {list} list");
        XElement row = view.Descendants().Single(e => e.Name.LocalName == "DataTemplate" && Attr(e, "Key") == "ResolveRow");
        var buttons = row.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
        Assert.True(buttons.Select(b => Attr(b, "Content")).SequenceEqual(new[] { "WATCH", "RUN 1,000 TIMES" }) && buttons.All(b => Attr(b, "Focusable") == "False")
                    && Attr(buttons[0], "Command") == "{Binding WatchCommand}" && Attr(buttons[1], "Command") == "{Binding RunCommand}", "WATCH and RUN 1,000 TIMES");
        Assert.True(row.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding Ranges}"), "a benchmark's ranges on its row");
        string Bound(XDocument doc) => string.Join(" ", doc.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).Where(v => v.StartsWith("{Binding ")));
        void Check(XDocument doc, string file, string model)
        {
            foreach (string bound in doc.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).Where(v => v.StartsWith("{Binding ")))
            {
                string property = Regex.Match(bound, @"\{Binding (\w+)").Groups[1].Value;
                Assert.True(Regex.IsMatch(model, $@"public [\w<>.]+ {property}\b"), $"{file} binds {property}, which no model of it has");
            }
        }
        Check(view, "AiTests.xaml", File.ReadAllText(Path.Combine(UiRoot, "Cheats", "AiTestsViewModel.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Cheats", "ResolveTestsViewModel.cs"))
                                    + File.ReadAllText(Path.Combine(UiRoot, "Kit", "Tabs.cs")));
        XDocument stats = Load(Path.Combine("Cheats", "ResolveTestStats.xaml"));
        Check(stats, "ResolveTestStats.xaml", File.ReadAllText(Path.Combine(UiRoot, "Cheats", "ResolveTestStatsViewModel.cs")));
        foreach (string binding in new[] { "Progress", "Banner", "Metrics", "Sides", "CloseText", "Status", "Value", "Range" })
            Assert.True(Bound(stats).Contains($"{{Binding {binding}"), $"the statistics show {binding}");
        Assert.True(stats.Descendants().Where(e => e.Name.LocalName == "Button").All(b => Attr(b, "Focusable") == "False"), "its button unfocusable");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        Assert.True(ui.Contains("_testRunFrame = TestRunFrame;") && ui.Contains("TickPart(\"Auto-resolve test runs\", _testRunFrame);") && ui.Contains("if (!ReferenceEquals(WindowService.ModelOf(ResolveStatsWindow), _testRun))"),
                    "the runs stepped every frame, dropped once their window is gone");
        int start = ui.IndexOf("private string WatchTest(PreparedTest test, int seed)"), end = ui.IndexOf("private void ShowViewer(string title)", start);
        string watch = ui.Substring(start, end - start);
        Assert.True(watch.Contains("_viewed = new ViewedBattle(steps, null);") && !watch.Contains("ApplyResolved") && !watch.Contains("Battles.Apply"), "watched: nothing applied");
        Assert.True(ui.Contains("new Game.Units.UnitCatalog(year)") && ui.Contains("new Cheats.ResolveTestsViewModel(_sim, YearCatalog, WatchTest, RunTest)"),
                    "the benchmarks on the game's own data for their year");
    }

    // (Rework C2: the weather panel acts like the Formation Manager, opened and closed from the bottom bar, Windy's layout) What the
    // panel and its toggle rely on: the WEATHER toggle in the bottom bar beside the Formation Manager's, bound both ways; the panel's
    // parts bound to its model (tiles, switches, legend, storm cards, timeline with play and NOW, the scale); its bars as wide as the
    // model lays its labels out for (WeatherViewModel.BarWidth); the panel put up and taken down with the Formation Manager (the same
    // hiding rules), closed with its X remembered, its overlay shown only while it is open; the layer under the units, above the fog.
    public static void TheWeatherPanelIsWired()
    {
        XDocument bar = Load(Path.Combine("BottomBar", "BottomBar.xaml"));
        Assert.True(bar.Descendants().Any(e => e.Name.LocalName == "ToggleButton" && Attr(e, "IsChecked") == "{Binding WeatherOpen, Mode=TwoWay}" && Attr(e, "ToolTip") != null),
                    "the bottom bar's WEATHER toggle");
        XDocument panel = Load(Path.Combine("WeatherPanel", "WeatherPanel.xaml"));
        string[] bound =
        {
            "{Binding Tiles}", "{Binding ShowParticles, Mode=TwoWay}", "{Binding ShowIsobars, Mode=TwoWay}", "{Binding ShowZones, Mode=TwoWay}",
            "{Binding ShowSymbols, Mode=TwoWay}", "{Binding ZoneLegend}", "{Binding Storms}", "{Binding PlayCommand}", "{Binding NowCommand}",
            "{Binding TimeLabel}", "{Binding Cells}", "{Binding DayLabels}", "{Binding HourLabels}", "{Binding ScaleBrush}", "{Binding ScaleTicks}",
            "{Binding ForecastVisibility}", "{Binding Preview}",
        };
        var values = panel.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in bound)
            Assert.True(values.Contains(b), $"the weather panel binds {b}");
        string model = File.ReadAllText(Path.Combine(UiRoot, "WeatherPanel", "WeatherViewModel.cs"));
        Assert.True(Attr(panel.Root, "Width") == "300" && model.Contains("internal const float BarWidth = 300;"), "the bars as wide as the model's labels are laid out for");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        int start = ui.IndexOf("private void UpdateForces()"), end = ui.IndexOf("private void SetWeatherOpen(bool open)", start);
        Assert.True(start > 0 && end > start && ui.Substring(start, end - start).Contains("UpdateWeather();"), "the weather panel follows the Formation Manager's rules");
        Assert.True(ui.Contains("bool show = WeatherWanted && _scene == null && _guestViewer == null && _baseScreen == null && !_strategy.IsOpen;")
                    && ui.Contains("WindowService.Show(WeatherWindow, \"Weather\", \"WeatherPanel.xaml\", _weather, WeatherLayout);"), "shown as the Formation Manager is");
        Assert.True(ui.Contains("if (_weatherShown && !WindowService.IsOpen(WeatherWindow))") && ui.Contains("_weatherLayer.Shown = _weatherShown && _scene == null && WindowService.IsOpen(WeatherWindow);"),
                    "closed with its X: not wanted; the overlay only while the panel is open");
        int fog = ui.IndexOf("Part(\"the fog\", _fog.Attach);"), weather = ui.IndexOf("Part(\"the weather overlay\", _weatherLayer.Attach);"), bases = ui.IndexOf("Part(\"the base markers\", _baseLayer.Attach);");
        Assert.True(fog > 0 && weather > fog && bases > weather, "the overlay attached after the fog (above it) and before the bases (under them)");
    }

    // (Rework D1, F8: new games use war will only) The start screen has no rules choice any more: a line under the sides
    // says how the war is won, and every new campaign is started on the new rules (CampaignSession.Start's copy of the options).
    public static void TheStartScreenSaysHowTheWarIsWon()
    {
        XDocument start = Load(Path.Combine("Start", "StartScreen.xaml"));
        Assert.True(!start.Descendants().Any(e => e.Name.LocalName == "Button" && (Attr(e, "Command") == "{Binding NewRulesCommand}" || Attr(e, "Command") == "{Binding ClassicRulesCommand}")),
                    "no rules buttons");
        Assert.True(start.Descendants().Any(e => e.Name.LocalName == "TextBlock" && Attr(e, "Text") == "{Binding RulesNote}"), "how the war is won");
        string model = File.ReadAllText(Path.Combine(UiRoot, "Start", "StartScreenViewModel.cs"));
        Assert.True(model.Contains("_options.NewRules = true;") && !model.Contains("ChooseRules"), "the new rules, no choice");
        string session = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "CampaignSession.cs"));
        Assert.True(session.Contains("NewRules = true,"), "every new campaign on them");
    }

    // (Rework D2) A peace offer's paper (Peace.xaml): its heading, paper, Fight on and its own answer bound; shown by CampaignUI.ShowPeace, its
    // X fighting on. The end panel under the new rules: the end-of-war paper in place of the classic story and figures.
    public static void ThePeacePaperAndTheEndPaperAreWired()
    {
        // ((Rework Q3.1) On the papers' one window: Fight on its second button, the offer's answer its main one.)
        XDocument peace = Load(Path.Combine("Report", "Paper.xaml"));
        var values = peace.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding Heading}", "{Binding Paper}", "{Binding SecondCommand}", "{Binding SecondText}", "{Binding MainCommand}", "{Binding MainText}", "{Binding MainTip}", "{Binding Note}" })
            Assert.True(values.Contains(b), $"the peace paper binds {b}");
        string peaceModel = File.ReadAllText(Path.Combine(UiRoot, "Report", "PeaceViewModel.cs"));
        Assert.True(peaceModel.Contains("SecondText = \"Fight on\";") && peaceModel.Contains("WarEnding.FightOn(sim.State);") && peaceModel.Contains("MainText = WarPapers.AcceptText(offer);")
                    && peaceModel.Contains("WarEnding.Accept(sim.State)"), "Fight on and the offer's own answer");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        Assert.True(ui.Contains("TickPart(\"Peace offer\", ShowPeace)") && ui.Contains("terms = new PeaceViewModel(") &&
                    ui.Contains("var terms = PeacePaper(offer);") && ui.Contains("\"Paper.xaml\", terms, BriefingLayoutNow()") && ui.Contains("Core.Sim.WarEnding.FightOn(_sim.State);"),
                    "shown each tick; its X fights on");
        XDocument victory = Load(Path.Combine("Ending", "Victory.xaml"));
        // ((Rework Q4.4) A full page: the paper's text set on it, the war will chart under the new rules, the objectives under the classic.)
        XElement page = victory.Descendants().SingleOrDefault(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Name") == "PageScroll");
        Assert.True(page != null && new[] { "Lead", "Left", "Right" }.All(b => page.Descendants().Any(e => Attr(e, "ItemsSource") == $"{{Binding {b}}}")), "the end paper, new rules");
        Assert.True(page.Descendants().Any(e => Attr(e, "Visibility") == "{Binding ChartVisibility}" && e.Descendants().Any(d => Attr(d, "Data") == "{Binding OurLine}"))
                    && page.Descendants().Any(e => Attr(e, "Visibility") == "{Binding ObjectivesVisibility}" && e.Descendants().Any(d => Attr(d, "Text") == "{Binding ObjectivesText}")),
                    "the chart, or the objectives under the classic rules");
        Assert.True(ui.Contains("_sim.State.VictoryShown || !_sim.State.Decided"), "the end panel for any decided war, a draw too");
        // (A standing offer holds the clock as an outcome paper does; a battle's launch closing it is no answer; the
        // driver pauses on PauseNow whatever "Pause on alerts" says.)
        Assert.True(ui.Contains("public bool OutcomeHolds => !_outcomeFailing && _sim.Admiralty.NextOutcome != null || PeaceHolds || AwardHolds || CareerPaperHolds;")
                    && Regex.Matches(ui, @"_peaceShown = 0;\s+WindowService\.CloseAll\(\);").Count == 2, "held; reopened after a battle");
        string driver = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "CampaignDriver.cs"));
        Assert.True(driver.Contains("if (CampaignSession.Sim.State.WarWill.PauseNow)"), "paused always");
        Assert.True(!File.ReadAllText(Path.Combine(UiRoot, "Report", "PeaceViewModel.cs")).Contains("The war goes on meanwhile"), "no footer saying the clock runs");
    }

    // (Rework D3) The war will on screen, new rules only: the top bar's meters, tooltip and Offer terms; the Victory panel's War will tab
    // (meters with marks, the chart, the talks and Offer terms, the change list and the bases by weight in their own scrolls, the recap
    // kept) beside the classic tab's content, each shown by the rules; the base tooltips' weight line.
    public static void TheWarWillIsOnScreen()
    {
        XDocument top = Load(Path.Combine("TopBar", "TopBar.xaml"));
        var topValues = top.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding WarWillVisibility}", "{Binding WarWillTip}", "{Binding OurWill}", "{Binding TheirWill}", "{Binding OurWidth}", "{Binding TheirWidth}",
                     "{Binding OfferTermsVisibility}", "{Binding OfferTermsCommand}", "{Binding OfferTermsTip}",
                     // ((Rework M1f-3) The tug-of-war: the trends, the marks, the line under it, the click.)
                     "{Binding OurTrend}", "{Binding TheirTrend}", "{Binding OurArrow}", "{Binding TheirArrow}", "{Binding MiddleMark}", "{Binding TalksOursMark}",
                     "{Binding TalksTheirsMark}", "{Binding TalksText}", "{Binding WearyText}", "{Binding WarWillCommand}" })
            Assert.True(topValues.Contains(b), $"the top bar binds {b}");
        // ((Rework M1g-3) The sides in the game's own blue and red.)
        Assert.True(top.Descendants().Any(e => Attr(e, "Width") == "{Binding OurWidth}" && Attr(e, "Background") == "{DynamicResource Brush.Glyph.SeaPowerBlue}")
                    && top.Descendants().Any(e => Attr(e, "Width") == "{Binding TheirWidth}" && Attr(e, "Background") == "{DynamicResource Brush.Glyph.SeaPowerRed}"), "the sides' colours");
        XDocument bar = Strip();
        XElement block = bar.Descendants().Single(e => Attr(e, "DataContext") == "{Binding WarWill}");
        Assert.True(Attr(block.Parent, "Visibility") == "{Binding WarWillVisibility}", "the tab's block shown by the rules");
        var values = block.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        // ((Rework Q1.4) The meters cut (the top bar has them); the chart at the window's width, its lines stretched to it; the change list
        // and the bases without scrolls of their own (one scroll per column), the change list paged.)
        foreach (string b in new[] { "{Binding Marks}", "{Binding OurLine}", "{Binding TheirLine}", "{Binding TalksLine}", "{Binding ChartTip}", "{Binding Talks}", "{Binding OfferTermsCommand}",
                     "{Binding CanOfferTerms}", "{Binding Rows}", "{Binding RowsTip}", "{Binding OlderCommand}", "{Binding BaseGroups}", "{Binding ShowCommand}" })
            Assert.True(values.Contains(b), $"the War will tab binds {b}");
        Assert.True(!values.Contains("{Binding OurValue}") && !values.Contains("{Binding ChartNote}") && !values.Contains("{Binding RowsNote}"), "the meters and the notes cut");
        Assert.True(block.Descendants().Count(e => e.Name.LocalName == "ScrollViewer") == 2 && block.Descendants().All(e => e.Name.LocalName != "ScrollViewer" || Attr(e, "MaxHeight") == null)
                    && block.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").All(s => !s.Descendants().Any(d => d.Name.LocalName == "ScrollViewer")), "a scroll per column, none inside");
        Assert.True(block.Descendants().Count(e => e.Name.LocalName == "Path" && Attr(e, "Stretch") == "Fill") == 3 && !block.Descendants().Any(e => Attr(e, "Width") == "1080"),
                    "the chart's lines stretched to the window");
        Assert.True(bar.Descendants().Any(e => e.Name.LocalName == "Grid" && Attr(e, "Visibility") == "{Binding ObjectivesVisibility}"
                                               && e.Descendants().Any(d => Attr(d, "ContentTemplate") == "{StaticResource ObjectiveTemplate}")), "the classic objectives, classic rules");
        string victory = File.ReadAllText(Path.Combine(UiRoot, "Strategy", "VictoryPanelViewModel.cs"));
        Assert.True(victory.Contains("FirstTab.Name = \"War will\";") && Regex.IsMatch(victory, @"if \(state\.NewRules\)\s*WarWill\.Refresh\(_owners\);"), "the tab renamed, filled when chosen");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Map", "BaseLayer.cs")).Contains("WarWillView.BaseLine(_sim.State, b)"), "the base tooltips' weight");
        string topModel = File.ReadAllText(Path.Combine(UiRoot, "TopBar", "TopBarViewModel.cs"));
        Assert.True(topModel.Contains("if (signature == _signature)") && topModel.IndexOf("if (signature == _signature)") < topModel.IndexOf("WarWillTip = WarWillView.Tip(state)"),
                    "the top bar's tooltip rebuilt only when it moved");
        // ((0.25.1 TEST G2) The Economy panel's war tile; (Rework Q1.6, the cuts) gone: the top bar and the Victory window show the war
        // will. The Economy window reads no war will at all (its per-tick read of the last change is gone).)
        XElement economy = bar.Descendants().Single(e => Attr(e, "DataContext") == "{Binding Economy}");
        var economyValues = economy.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding WarWillVisibility}", "{Binding OurWill}", "{Binding TheirWill}", "{Binding WillLast}", "{Binding VictoryHeld}", "{Binding RankName}" })
            Assert.True(!economyValues.Contains(b), $"the Economy window's cut tiles: {b}");
        string economyModel = File.ReadAllText(Path.Combine(UiRoot, "Strategy", "EconomyViewModel.cs"));
        Assert.True(!economyModel.Contains("WarWillView.") && !economyModel.Contains("RefreshWarWill"), "no war will read by the Economy window");
    }

    // (Rework F4b) The commander's card is the same in the MISSION panel and the base's Command tab (bound to "Card", every binding a public
    // member of CommanderCardViewModel or of its rows): the badge (initials, the navy's colour, the rank's short form) or the portrait, the
    // experience bar, the traits with their tips, Relieve, the candidates and countdown, the trait to assign. The Admiralty's Command tab names
    // each row's commander and has the posts to fill and the roster.
    public static void TheCommanderCardIsBoundAlike()
    {
        string model = File.ReadAllText(Path.Combine(UiRoot, "Command", "CommanderCardViewModel.cs"));
        var members = new System.Collections.Generic.HashSet<string>(Regex.Matches(model, @"public [\w<>.]+ (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value));
        string Card(string file)
        {
            XDocument view = Load(file);
            XElement card = view.Descendants().FirstOrDefault(e => Attr(e, "DataContext") == "{Binding Card}");
            Assert.True(card != null, $"{file}: the card bound");
            var bindings = card.DescendantsAndSelf().SelectMany(e => e.Attributes()).Select(a => Regex.Match(a.Value, @"^\{Binding (\w+)")).Where(m => m.Success)
                .Select(m => m.Groups[1].Value).Where(b => b != "Card").ToList();
            foreach (string b in bindings)
                Assert.True(members.Contains(b), $"{file}: {b} isn't a member of the card's view model");
            // (What the card binds.)
            foreach (string needed in new[] { "NoPhotoVisibility", "RankShort", "Portrait", "XpWidth", "Traits", "Tip", "RelieveCommand", "Candidates", "Countdown", "Assignable" })
                Assert.True(bindings.Contains(needed), $"{file}: binds {needed}");
            // ((M1f: no initials on the pictures) The placeholder draws no initials.)
            Assert.True(!bindings.Contains("Initials"), $"{file}: no initials on the card's picture");
            return string.Join(",", bindings);
        }
        // ((Rework Q2.1) The BASE window draws its commander itself, as the Admiralty does (CommanderPicture, its column: BaseCommandPanel; the
        // UI tests' BaseScreenViewModelTests): the card stays the MISSION panel's and DETAILS'.)
        Assert.True(Card(Path.Combine("Mission", "MissionPanel.xaml")) == Card(Path.Combine("Details", "TaskForceDetails.xaml")), "the same card in both");
        // ((F4b) Written once: both views include it; Relieve says "click again" (two clicks). (Rework F6c) Through the
        // commander header, CommanderHeader.xaml, which includes the card.)
        foreach (string host in new[] { Path.Combine("Mission", "MissionPanel.xaml"), Path.Combine("Details", "TaskForceDetails.xaml") })
            Assert.True(File.ReadAllText(Path.Combine(UiRoot, host)).Contains("<!-- include: CommanderHeader.xaml") && !File.ReadAllText(Path.Combine(UiRoot, host)).Contains("{Binding XpWidth}"),
                        $"{host}: the header included, not copied");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Command", "CommanderHeader.xaml")).Contains("<!-- include: CommanderCard.xaml"), "the header holds the card");
        // (No picture: an empty dark frame, NO PHOTO, nothing drawn.)
        XDocument cardView = Load(Path.Combine("Command", "CommanderCard.xaml"));
        Assert.True(!cardView.Descendants().Any(e => e.Name.LocalName == "Path") && cardView.Descendants().Any(e => Attr(e, "Text") == "NO PHOTO")
                    && model.Contains("NoPhotoVisibility = Portrait != null ? Visibility.Collapsed : Visibility.Visible"), "no picture: an empty dark frame, NO PHOTO");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Command", "CommanderCard.xaml")).Contains("Content=\"{Binding RelieveText}\"")
                    && StripText().Contains("Content=\"{Binding RelieveText}\""), "Relieve's text bound (its confirmation)");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Kit", "XamlLoader.cs")).Contains("XamlInclude.Expand("), "the game puts it in");
        Assert.True(DynamicCampaignMod.Core.Data.XamlInclude.Expand("<a><!-- include: X.xaml --></a>", n => n == "X.xaml" ? "<?xml version=\"1.0\"?><b/>" : null) == "<a><b/></a>"
                    && DynamicCampaignMod.Core.Data.XamlInclude.Expand("<a><!-- include: Y.xaml --></a>", n => null) == "<a><!-- include: Y.xaml --></a>", "the include itself");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Mission", "MissionPanelViewModel.cs")).Contains("Card = new UI.Command.CommanderCardViewModel(")
                    && File.ReadAllText(Path.Combine(UiRoot, "Details", "TaskForceDetailsViewModel.cs")).Contains("Card = new UI.Command.CommanderCardViewModel("), "both make it");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Base", "BaseScreen.xaml")).Contains("Content=\"{Binding RelieveText}\"")
                    && File.ReadAllText(Path.Combine(UiRoot, "Base", "BaseCommandPanel.cs")).Contains("private readonly TwoClick _relieve"), "the BASE window's Relieve: two clicks");
        string bar = StripText();
        // ((Rework Q1.8) The Admiralty draws its commanders itself (CommanderPicture: the portrait or no photo, the insignia):
        // the posts to fill, the roster, the selected one's traits and record.)
        foreach (string b in new[] { "{Binding Vacancies}", "{Binding Candidates}", "{Binding RosterRows}", "{Binding TraitsTip}", "{Binding Record}", "{Binding Picture}" })
            Assert.True(bar.Contains(b), $"the Admiralty binds {b}");
        Assert.True(model.Contains("RowSync.Sync(Traits") && model.Contains("RowSync.Sync(Candidates") && model.Contains("RowSync.Sync(Assignable"), "rows kept in place (RowSync)");
    }

    // (Rework F6, the MISSION panel of CVBG Midway at 2000×1125 in game) Its labels whole, its arrows drawn, its content
    // scrolling inside a window kept under the top bar, its long choice lists in their own scroll area: no button or tick of the MISSION
    // panel, the base screen or the Admiralty Command tab's rows held to a fixed height (the game's template clipped their text to its top
    // half; MinHeight lets it grow), no ▲ ▼ glyph on a button (not in the game's font), the panel's content in a ScrollViewer capped to the
    // screen (WindowService.ContentMaxHeight) and its pick lists in one of about seven rows; windows placed under the top bar.
    public static void TheCommandPanelsFitTheScreen()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        string[] clickables = { "Button", "CheckBox" };
        foreach (string file in new[] { Path.Combine("Mission", "MissionPanel.xaml"), Path.Combine("Base", "BaseScreen.xaml"), Path.Combine("Command", "CommanderCard.xaml"),
                                        Path.Combine("Command", "CommanderHeader.xaml"), Path.Combine("Details", "TaskForceDetails.xaml") })
        {
            XDocument view = Load(file);
            var fixedHeight = view.Descendants().Where(e => clickables.Contains(e.Name.LocalName) && Attr(e, "Height") != null).ToList();
            Assert.True(fixedHeight.Count == 0, $"{file}: {fixedHeight.Count} buttons or ticks of a fixed height (their text clipped): use MinHeight");
            Assert.True(!view.Descendants().Any(e => e.Name.LocalName == "Button" && Regex.IsMatch(Attr(e, "Content") ?? "", "[▲▼△▽]")), $"{file}: no ▲▼ glyph on a button");
        }
        XDocument bar = Strip();
        // ((Rework Q1.8) The list view's rows: their buttons the shared styles' heights, none set on the button.)
        XElement rows = bar.Descendants().First(e => Attr(e, "ItemsSource") == "{Binding CommandRows}");
        Assert.True(!rows.Descendants().Any(e => clickables.Contains(e.Name.LocalName) && Attr(e, "Height") != null), "the Admiralty Command tab's rows: no fixed-height button");
        XDocument panel = Load(Path.Combine("Mission", "MissionPanel.xaml"));
        string model = Source("Mission", "MissionPanelViewModel.cs");
        XElement scroll = panel.Root.Elements().FirstOrDefault();
        Assert.True(scroll?.Name.LocalName == "ScrollViewer" && Attr(scroll, "MaxHeight") == "{Binding ContentMaxHeight}" && model.Contains("WindowService.ContentMaxHeight()"),
                    "the panel's content scrolls inside a window that fits the screen");
        XElement list = panel.Descendants().First(e => Attr(e, "Visibility") == "{Binding ListVisibility}");
        Assert.True(list.Name.LocalName == "ScrollViewer" && Attr(list, "MaxHeight") == "{Binding ChoicesMaxHeight}" && model.Contains("ChoiceRowsShown = 7"),
                    "the pick lists (sectors, bases, groups) in their own scroll area of about seven rows");
        Assert.True(panel.Descendants().Count(e => e.Name.LocalName == "Path" && Attr(e, "Data") is string d && d.StartsWith("M 0,")) >= 4, "the arrows and steppers drawn");
        string windows = Source("Kit", "WindowService.cs");
        Assert.True(windows.Contains("entry.Layout.DockRightGap, TopBarHeight,") && windows.Contains("hostHeight - TopBarHeight)"), "windows kept under the top bar");
    }

    // (Rework F6b: the DETAILS panel reworked in the MISSION panel's style) The commander header on top (the
    // shared CommanderHeader.xaml, above the unit header), the unit header's buttons, the sections on the left with the chosen one's content,
    // the ship cards in their own scroll area handing the wheel on, the content capped to the screen; every binding a public member of the
    // view model or its rows; rows kept in place (RowSync); and the organigram's fleet and sector boxes.
    public static void TheDetailsPanelIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument panel = Load(Path.Combine("Details", "TaskForceDetails.xaml"));
        string model = Source("Details", "TaskForceDetailsViewModel.cs");
        // ((1.0.1 rq-speed) And the shared styles' rows (StripStyles.xaml, put in for the telegraph switch): SwitchChoice, the tabs.)
        string rows = string.Concat(Directory.GetFiles(UiRoot, "*.cs", SearchOption.AllDirectories).Select(File.ReadAllText)
                                             .Where(t => t.Contains("class StockRow") || t.Contains("class SwitchChoice") || t.Contains("class PanelTab")));
        foreach (Match binding in Regex.Matches(WithoutCard(panel).ToString(), @"\{Binding (\w+)"))
            Assert.True(Regex.IsMatch(model, $@"public [\w<>\.]+ {binding.Groups[1].Value}\b") || Regex.IsMatch(rows, $@"public [\w<>\.]+ {binding.Groups[1].Value}\b"),
                        $"TaskForceDetailsViewModel or its rows have no public {binding.Groups[1].Value}");
        XElement Bound(string attribute, string binding) => panel.Descendants().FirstOrDefault(e => Attr(e, attribute) == binding);
        var all = panel.Descendants().ToList();
        XElement header = Bound("Visibility", "{Binding CommanderVisibility}");
        Assert.True(Source("Details", "TaskForceDetails.xaml").Contains("<!-- include: CommanderHeader.xaml") && header != null
                    && all.IndexOf(header) < all.IndexOf(Bound("Text", "{Binding HeaderLine}")) && model.Contains("Card = new UI.Command.CommanderCardViewModel("),
                    "the commander header on top, above the unit header");
        foreach (string command in new[] { "MissionCommand", "AirOpsCommand", "FormationCommand", "ShowCommand", "FollowCommand", "ReferenceCommand", "WeaponsCommand" })
            Assert.True(Bound("Command", $"{{Binding {command}}}")?.Name.LocalName == "Button", $"its {command} button");
        Assert.True(Bound("Text", "{Binding Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}")?.Name.LocalName == "TextBox", "renamed as before");
        Assert.True(Bound("ItemsSource", "{Binding Sections}") != null
                    && new[] { "Overview", "Ships", "Air", "Supply", "CommanderSection" }.All(s => Bound("Visibility", $"{{Binding {s}Visibility}}") != null),
                    "the sections and their content");
        // ((M1f) Rules of engagement out of DETAILS: only in the MISSION panel.)
        Assert.True(Bound("ItemsSource", "{Binding RulesOfEngagement}") == null && Bound("Visibility", "{Binding RulesVisibility}") == null
                    && !panel.ToString().Contains("RULES OF ENGAGEMENT") && !model.Contains("RulesOfEngagement") && !model.Contains("RuleChoice"),
                    "no rules of engagement in DETAILS");
        Assert.True(Source("Mission", "MissionPanel.xaml").Contains("{Binding RulesVisibility}") && Source("Mission", "MissionPanelViewModel.cs").Contains("RulesVisibility"),
                    "the rules of engagement kept in the MISSION panel");
        XElement ships = all.First(e => Attr(e, "Name") == "ShipsScroll");
        Assert.True(ships.Name.LocalName == "ScrollViewer" && Attr(ships, "MaxHeight") == "{Binding ShipsMaxHeight}" && panel.Root.Elements().Any(e => Attr(e, "Name") == "PanelBody")
                    && Source("CampaignUI.cs").Contains("WheelHandOff.Attach(shown?.FindName(\"ShipsScroll\")"), "the ship cards scroll on their own, the wheel handed on");
        Assert.True(Bound("Data", "{Binding ExpandGlyph}")?.Name.LocalName == "Path" && Bound("Visibility", "{Binding ExpandedVisibility}") != null, "a card opens by a drawn arrow");
        Assert.True(new[] { "Ships", "Sections", "OverviewLines", "AirLines", "SupplyLines", "CareerLines" }.All(c => Regex.IsMatch(model, $@"RowSync\.Sync\({c},")) && !model.Contains("Ships.Clear()"),
                    "rows kept in place");
        // ((1.0.1 rq-speed) The telegraph switch under the Speed line, in the value's column (104), the shared segmented switch;
        // the lines after Speed below it, kept in place too.)
        XElement steps = Bound("ItemsSource", "{Binding SpeedSteps}"), stepsBox = steps?.Parent;
        Assert.True(steps != null && Attr(steps, "ItemTemplate") == "{StaticResource SegmentItem}" && Attr(steps, "ItemsPanel") == "{StaticResource RowPanel}"
                    && Attr(stepsBox, "Visibility") == "{Binding SpeedStepsVisibility}" && Attr(stepsBox, "Margin").StartsWith("104,")
                    && stepsBox.Descendants().Any(e => Attr(e, "Text") == "{Binding SpeedStepsNote}")
                    && all.IndexOf(Bound("ItemsSource", "{Binding OverviewLines}")) < all.IndexOf(stepsBox) && all.IndexOf(stepsBox) < all.IndexOf(Bound("ItemsSource", "{Binding OverviewLinesBelow}"))
                    && Regex.IsMatch(model, @"RowSync\.Sync\(OverviewLinesBelow,") && Source("Details", "TaskForceDetails.xaml").Contains("<!-- include: StripStyles.xaml"),
                    "the telegraph switch under the Speed line");
        Assert.True(model.Contains("FollowVisibility => TaskForce.AtSea && _sim.State.IsPlayerSide(TaskForce.SideId)") && model.Contains("WeaponsButtonVisibility = _sim.Catalog.Ship(ship.UnitIni).Unarmed"),
                    "Follow ours only; merchants have no weapons");
        // ((Control in words, the card's edge in the same colour, no legend) The
        // organigram's cards say their control in words in its colour (StateOf), their left edge the same colour, a portrait on every card; no
        // dots and no legend in the chart (the list keeps its dots); its task forces' lines the lead ship's profile; no initials.)
        string bar = StripText();
        XElement boxes = Strip().Descendants().First(e => Attr(e, "ItemsSource") == "{Binding OrgBoxes}");
        XElement lines = boxes.Descendants().First(e => Attr(e, "ItemsSource") == "{Binding Lines}");
        string organigram = Source("Strategy", "AdmiraltyOrganigram.cs");
        Assert.True(boxes.Descendants().Count(e => Attr(e, "Text") == "{Binding StateWord}" && Attr(e, "Foreground") == "{Binding StateBrush}") == 3
                    && boxes.Descendants().Any(e => Attr(e, "Width") == "3" && Attr(e, "Background") == "{Binding StateBrush}")
                    && boxes.Descendants().Count(e => Attr(e, "Content") == "{Binding Picture}" && Attr(e, "ContentTemplate") is "{StaticResource Portrait}" or "{StaticResource PortraitSmall}") == 3
                    && !boxes.Descendants().Any(e => e.Name.LocalName == "Ellipse") && !bar.Contains("Text=\"stance set by you\"")
                    && lines.Descendants().Any(e => e.Name.LocalName == "Image" && Attr(e, "Source") == "{Binding Profile}")
                    && organigram.Contains("(string word, string tail, Brush brush) = StateOf(state, node);") && organigram.Contains("line.Profile = group != null && group.Ships.Count > 0 ? _pictures?.Profile(group.Ships[0].UnitIni) : null;"),
                    "the organigram's control in words, portraits on its cards, profiles on its lines, no legend");
        // (Every picture: no initials bound anywhere in the mod's views.)
        foreach (string file in Directory.GetFiles(UiRoot, "*.xaml", SearchOption.AllDirectories))
            Assert.True(!Load(Path.GetRelativePath(UiRoot, file)).Descendants().Any(x => x.Attributes().Any(a => a.Value == "{Binding Initials}")),
                        $"{Path.GetFileName(file)}: initials bound");
        Assert.True(!Regex.IsMatch(bar, @"Content=""\{Binding (FoldText|ExpandText)\}"""), "its fold arrows drawn");
    }

    // (Rework F6: no ● dot marking the chosen option among several; the orange highlight is enough) No choice's
    // label made with a "●" (or "• ") in front, in the views or their models; the start screen's "● YOUR SIDE" badge, not a choice, kept.
    // ((F6b) The MISSION and DETAILS headers' control light is drawn now, an 8 px Ellipse (UI/Kit/Lights), no glyph.)
    public static void NoDotMarksAChoice()
    {
        string[] kept = { "Text=\"● YOUR SIDE\"" };
        foreach (string file in new[] { Path.Combine("Mission", "MissionPanel.xaml"), Path.Combine("Details", "TaskForceDetails.xaml") })
            Assert.True(Load(file).Descendants().Any(e => e.Name.LocalName == "Ellipse" && Attr(e, "Fill") == "{Binding AutomationFill}" && Attr(e, "Width") == "8"),
                        $"{file}: the control light drawn");
        foreach (string file in Directory.GetFiles(UiRoot, "*.cs", SearchOption.AllDirectories).Concat(Directory.GetFiles(UiRoot, "*.xaml", SearchOption.AllDirectories)))
            foreach (string line in File.ReadAllLines(file))
            {
                string code = line.TrimStart();
                if (code.StartsWith("//") || code.StartsWith("<!--") || kept.Any(k => line.Contains(k)))
                    continue;
                Assert.True(!Regex.IsMatch(line, @"[""'](●|• )"), $"{Path.GetFileName(file)}: a label starting with a dot: {code}");
            }
    }

    // (Rework F5) The Command tab's organigram: the presets and the view toggle (buttons bound, unfocusable), the viewport, content
    // and ghost named for the mouse (OrganigramPan, made by the campaign screen), the boxes and lines placed by their bindings (every one a
    // public property of OrgBox / OrgLine / OrgLink / the view model), the selected box's line (the list's template) and the commander card
    // included; every list kept in place (RowSync); the drop goes through Core (Organigram.Drop), the presets through CommandPresets.
    public static void TheOrganigramIsWired()
    {
        string bar = StripText();
        XDocument doc = Strip();
        XElement tab = doc.Descendants().First(e => Attr(e, "Visibility") == "{Binding OrganigramVisibility}");
        string model = File.ReadAllText(Path.Combine(UiRoot, "Strategy", "AdmiraltyOrganigram.cs"))
                       + File.ReadAllText(Path.Combine(UiRoot, "Strategy", "AdmiraltyViewModel.cs"));
        var members = new System.Collections.Generic.HashSet<string>(Regex.Matches(model, @"public [\w<>.]+ (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value));
        foreach (string name in new[] { "OrgViewport", "OrgContent", "OrgGhost" })
            Assert.True(tab.Descendants().Any(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name)), $"{name} named");
        // ((Rework Q1.8) The selected box's commander and steering in the right column (CommandDetail), the stickman card cut.)
        var bindings = tab.DescendantsAndSelf().SelectMany(e => e.Attributes())
            .Select(a => Regex.Match(a.Value, @"^\{Binding (\w+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        foreach (string b in bindings)
            Assert.True(members.Contains(b), $"the organigram binds {b}, not a public member");
        foreach (string needed in new[] { "OrgBoxes", "OrgLinks", "Place", "Lines", "LinesMargin", "Title", "Post", "Summary", "StateWord", "StateTail", "Bases", "AppointCommand",
                                          "Flag", "Band", "Profile", "Doing", "Mark", "CanVisibility", "DropVisibility", "OrgScale", "OrgShownHeight", "GhostText" })
            Assert.True(bindings.Contains(needed), $"binds {needed}");
        // (No zoom, no pan, no Fit, no folding in the chart, no vacancy band: the canvas in its own scroll, the wheel scrolling it.)
        Assert.True(bar.Contains("ItemsSource=\"{Binding Presets}\"") && bar.Contains("ItemsSource=\"{Binding Views}\"") && bar.Contains("Visibility=\"{Binding ListVisibility}\"")
                    && !bar.Contains("{Binding FitCommand}") && !bar.Contains("{Binding VacancyText}") && !tab.Descendants().Any(e => Attr(e, "Command") == "{Binding FoldCommand}")
                    && tab.Descendants().Any(e => e.Name.LocalName == "ScrollViewer" && e.Descendants().Any(c => Attr(c, "Name") == "OrgViewport")) && bar.Contains("DataContext=\"{Binding Selected}\""),
            "the presets and the view switch, the chart in its scroll, the right column");
        Assert.True(bar.Contains("ItemsSource=\"{Binding Under}\"") && bar.Contains("Text=\"{Binding ReportsTo}\"") && model.Contains("private void FillUnder(CampaignState state, CommandNode node)"),
            "the right column: what the selected card holds, whom it reports to");
        Assert.True(tab.Descendants().Where(e => e.Name.LocalName == "Button").All(e => Attr(e, "Focusable") == "False") && !bar.Contains("<!-- include: CommanderCard.xaml"),
                    "no button takes the focus; no stickman card");
        Assert.True(model.Contains("RowSync.Sync(OrgBoxes,") && model.Contains("RowSync.Sync(box.Lines,") && model.Contains("RowSync.Sync(OrgLinks,"), "every list kept in place");
        Assert.True(model.Contains("Organigram.Build(state, state.Command, _orgViewWidth)") && model.Contains("Organigram.Drop(_sim.State, _layout, nodeId, x, y, out bool assigned)")
                    && model.Contains("CommandPresets.Apply(_sim.State, preset)") && model.Contains("CommandPresets.Current(state.Command)"), "Core does the work");
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        Assert.True(ui.Contains("new UI.Strategy.OrganigramPan(orgViewport, orgContent, orgGhost, orgScroll, _strategy.Admiralty)"), "the mouse wired");
        // (The organigram) A sector's name has its row's whole width; the base screen shows a tall rank board as the Admiralty does.
        XElement sectorCard = tab.Descendants().First(e => Attr(e, "Visibility") == "{Binding SectorVisibility}");
        Assert.True(sectorCard.Descendants().First(e => Attr(e, "Text") == "{Binding Post}").Parent != sectorCard.Descendants().First(e => Attr(e, "Text") == "{Binding Title}").Parent, "a sector's name and its commander in rows of their own");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Base", "BaseScreen.xaml")).Contains("{Binding SideBoardVisibility}"), "the base screen's tall rank board");
        // (The organigram) A vacant post's Appoint on a fleet's card as on a sector's.
        foreach (string level in new[] { "{Binding FleetVisibility}", "{Binding SectorVisibility}" })
            Assert.True(tab.Descendants().First(e => Attr(e, "Visibility") == level).Descendants().Any(e => Attr(e, "Command") == "{Binding AppointCommand}" && Attr(e, "Visibility") == "{Binding AppointVisibility}"), $"Appoint on the card of {level}");
        string pan = File.ReadAllText(Path.Combine(UiRoot, "Strategy", "OrganigramPan.cs"));
        Assert.True(pan.Contains("_model.OrgDrop(dragging, p.X, p.Y)") && pan.Contains("_model.OrgClick(p.X, p.Y)") && !pan.Contains("MouseWheel") && !pan.Contains("ScaleTransform")
                    && pan.Contains("_model.OrgViewWidth(ViewWidth)") && pan.Contains("ViewWidth => _scroll.ActualWidth - ScrollBarWidth"), "click, drop, the view's width whatever the scroll bar; no zoom");
        // ((F5a) Let go on Detach, a drag cancelled by the right button (said); a preset over the player's own settings confirmed by a
        // second click; a drag's marks changed in place, no whole refresh.)
        Assert.True(pan.Contains("_scroll.SizeChanged -= OnSize;") && pan.Contains("MouseRightButtonDown += OnRight") && ui.Contains("_organigramPan?.Detach()")
                    && model.Contains("(every card that can take it is outlined; right-click cancels)") && bar.Contains("ToolTip=\"{Binding CommandRule}\""),
                    "detached, cancelled (said in the (i))");
        Assert.True(model.Contains("_presetConfirm.Click(DateTime.UtcNow)") && model.Contains("PresetConfirmText = \"Click again\""), "a preset over own settings: a second click");
        int from = model.IndexOf("internal void OrgDragOver("), to = model.IndexOf("internal void OrgDrop(");
        Assert.True(from > 0 && to > from && !model.Substring(from, to - from).Contains("Refresh()") && model.Substring(from, to - from).Contains("box.CanVisibility =")
                    && model.Substring(from, to - from).Contains("line.Opacity = line.NodeId == _dragged ? 0.35 : 1;"),
            "the drag's marks in place");
    }

    // (Rework F5b) The Commanders tab: the third Admiralty tab, Posts to fill on top and the roster moved there from the Command tab
    // (which keeps a line to them), the sort and filter lines, a line clicked opening the card (CommanderCard.xaml included, by person) and the
    // career; every binding a public member, every button unfocusable, every list kept in place (RowSync), the work Core's (Query, Career,
    // CardOfPerson). The map's commander markers: their layer from Core's data, its Options switch saved and bound, attached, refreshed and
    // taken down by the campaign screen. The test menu's Commanders group.
    public static void TheCommandersTabIsWired()
    {
        XDocument doc = Strip();
        string bar = StripText();
        XElement tab = doc.Descendants().First(e => Attr(e, "Visibility") == "{Binding CommandersTab.Visibility}");
        XElement command = doc.Descendants().First(e => Attr(e, "Visibility") == "{Binding CommandTab.Visibility}");
        string model = File.ReadAllText(Path.Combine(UiRoot, "Strategy", "AdmiraltyCommanders.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Strategy", "AdmiraltyViewModel.cs"));
        var members = new System.Collections.Generic.HashSet<string>(Regex.Matches(model, @"public [\w<>.]+ (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value));
        // ((Rework Q1.8) The posts to fill as bands of candidate cards (Appoint), the roster a sortable table with one filter switch, the
        // selected commander's record on the right (PersonPanel; the picture CommanderPicture's): every binding a public member (tests/UI.Tests
        // checks each against its own type).)
        model += File.ReadAllText(Path.Combine(UiRoot, "Strategy", "AdmiraltyOrganigram.cs")) + File.ReadAllText(Path.Combine(UiRoot, "Strategy", "StockBaseRow.cs"));
        members = new System.Collections.Generic.HashSet<string>(Regex.Matches(model, @"public [\w<>.]+ (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value));
        var bindings = tab.DescendantsAndSelf().SelectMany(e => e.Attributes())
            .Select(a => Regex.Match(a.Value, @"^\{Binding (\w+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        foreach (string b in bindings)
            Assert.True(members.Contains(b), $"the Commanders tab binds {b}, not a public member");
        foreach (string needed in new[] { "Vacancies", "Candidates", "AppointCommand", "RosterRows", "RosterFilters", "SelectCommand", "RelieveCommand", "Person", "Career", "Dates", "Ended",
                     "RosterEmptyVisibility", "NameSortCommand", "Figures", "Assignable" })
            Assert.True(bindings.Contains(needed), $"binds {needed}");
        Assert.True(tab.Descendants().Where(e => e.Name.LocalName == "Button").All(e => Attr(e, "Focusable") == "False"), "no button takes the focus");
        Assert.True(!command.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding RosterRows}" || Attr(e, "ItemsSource") == "{Binding Vacancies}")
                    && command.Descendants().Any(e => Attr(e, "Command") == "{Binding AppointCommand}" && Attr(e, "Visibility") == "{Binding AppointVisibility}"),
                    "moved from the Command tab, a vacant post's card leading to them (its Appoint, the band cut)");
        Assert.True(model.Contains("(\"Commanders\", ") && model.Contains("CommanderView.Roster(state)") && model.Contains("CommanderView.Query(all, _rosterFilter)") && model.Contains("CommanderView.Career(state, person)")
                    && model.Contains("CommanderView.CardOfPerson(state, person)")
                    && model.Contains("RowSync.Sync(RosterRows,") && model.Contains("RowSync.Sync(d.Career,") && model.Contains("RowSync.Sync(Vacancies,"), "Core does the work; lists kept in place");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Command", "CommanderCardViewModel.cs")).Contains("CommanderView.CardOfPerson(_sim.State, _person())"), "the card by person");

        string layer = File.ReadAllText(Path.Combine(UiRoot, "Map", "CommandMarkerLayer.cs"));
        string ui = File.ReadAllText(Path.Combine(UiRoot, "CampaignUI.cs"));
        Assert.True(layer.Contains("CommandMarkers.Of(_sim.State)") && layer.Contains("CommandMarkers.Opacity(ppd)") && layer.Contains("ShowCommandMarkers") && layer.Contains("IsHitTestVisible = false"),
            "the markers from Core, faded, switched, never hit");
        Assert.True(ui.Contains("_commandMarkers.Attach") && ui.Contains("_commandMarkers.Detach") && ui.Contains("TickPart(\"Commander markers\", _commandMarkers.Refresh)"), "attached, refreshed, taken down");
        // ((Rework M1f-3b) A layer card of the Standing orders now.)
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "Map", "IntelLayers.cs")).Contains("() => ModOptions.Current.ShowCommandMarkers, v =>")
                    && File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "ModOptions.cs")).Contains("public bool ShowCommandMarkers = true;"), "the Options switch, on by default");
        string cheats = File.ReadAllText(Path.Combine(UiRoot, "Cheats", "CheatsViewModel.cs"));
        foreach (string label in new[] { "\"Release all\"", "\"Take back all\"", "\"+5 XP to the selected unit's commander\"", "\"Open a vacancy\"", "\"Sink the selected group's flagship\"", "\"Fill the reserve with 3\"" })
            Assert.True(cheats.Contains(label), $"the test menu's {label}");
        Assert.True(cheats.Contains("var commanders = new List<ExerciseRow>") && cheats.Contains("Card(ExerciseControl.Groups[4], commanders)") && ui.Contains("_mirror.MoverOf(selection), b)"), "the Commanders group, on the selection");
    }

    // ((M1f) Both start screens' titles without the "DCM " the game's Campaign menu keeps (CampaignDefinition.WithoutPrefix);
    // the Career panel's header, his full rank and name, wraps rather than being cut.)
    public static void TheStartTitlesDropTheModPrefix()
    {
        string start = File.ReadAllText(Path.Combine(UiRoot, "Start", "StartScreenViewModel.cs"));
        string setup = File.ReadAllText(Path.Combine(UiRoot, "Start", "CareerSetupViewModel.cs"));
        Assert.True(start.Contains("Title = CampaignDefinition.WithoutPrefix(campaign.name);") && !start.Contains("Title = campaign.name;"), "the start screen's title");
        Assert.True(setup.Contains("CampaignDefinition.WithoutPrefix(campaign.name)") && !setup.Contains("{campaign.name}"), "the setup screen's title");
        // ((Rework M1g-2: the game's service record) His name at the game's 34 under "Commander", wrapping; his rank beside it with the
        // insignia, the one he holds (no longer before his name).)
        XElement header = Load(Path.Combine("Honours", "CareerPanel.xaml")).Descendants().First(e => Attr(e, "Text") == "{Binding Name}" && Attr(e, "FontSize") == "{Binding Sizes.NameSize}");
        Assert.True(Attr(header, "TextWrapping") == "Wrap" && Attr(header, "TextTrimming") == null, "the Career panel's header wraps");
        string panelModel = File.ReadAllText(Path.Combine(UiRoot, "Honours", "CareerPanelViewModel.cs"));
        Assert.True(panelModel.Contains("Name = player?.Name ?? PlayerCommander.Unnamed;") && panelModel.Contains("RankName = PlayerCommander.RankName(state);"), "his name, his rank beside it");
    }

    // ((Rework M1g-2) The Career panel as the game's service record, the citation as the
    // game's ribbon citation, HQ's career papers and the mod's other papers as the game's naval message: every binding a public member of their
    // models; the game's structure, sizes and theme keys (the left column of 240 with its Button-grey boxes, the name 34 and the rank 24 with
    // the game's insignia, the rack's 34-high header and 116 x 36 slots, the big CONTINUE; the citation's frame, paper and type sizes; the
    // message's title, grid, BT and the post's ruled frame in black ink at 22); the mod's orange for the chosen post, the game's red for hover;
    // nothing of the game's own XAML text pasted in; the papers on the game's paper picture; no dot, no region, nothing technical shown.
    public static void TheServiceRecordAndPapersAreTheGames()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        System.Collections.Generic.HashSet<string> Members(params string[] files) => new System.Collections.Generic.HashSet<string>(files.SelectMany(f =>
            Regex.Matches(Source(f), @"public [\w<>.,]+(?:\s[\w<>.,]+)*? (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value)));
        void Bound(string view, System.Collections.Generic.HashSet<string> members)
        {
            XDocument doc = Load(view);
            var bindings = doc.Descendants().SelectMany(e => e.Attributes()).Where(a => !a.Value.Contains("RelativeSource"))
                .SelectMany(a => Regex.Matches(a.Value, @"\{Binding (\w+)(?:\.(\w+))?").SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value })).Where(b => b.Length > 0).ToList();
            Assert.True(bindings.Count > 15, $"{view}: {bindings.Count} bindings");
            foreach (string b in bindings)
                Assert.True(members.Contains(b), $"{view}: {b} isn't a member of its view models");
            string text = Source(view);
            Assert.True(!text.Contains("●") && !Regex.IsMatch(text, @"\bregion", RegexOptions.IgnoreCase), $"{view}: no dot, no region");
            // (Our own XAML in the game's layout, never its text: none of the game's bindings, behaviours, keys or comments.)
            foreach (string pasted in new[] { "LanguageDictionary", "LanguageResourceInterface", "ButtonCommandBroker", "LinearCampaign", "viewModels:", "local:Window",
                                              "OpenRibbonCitationCommand", "RibbonRackRows", "CloudAndBanner", "CommanderFullName", "Compact nation/navy summary",
                                              "Commander identity and rank share one header row", "PersistentData", "Assets[bkg_paper]" })
                Assert.True(!text.Contains(pasted), $"{view}: none of the game's XAML ({pasted})");
            Assert.True(doc.Root.Attributes().Any(a => a.Name.LocalName == "TextElement.Foreground" && a.Value == "{DynamicResource Brush.Foreground.Highlight}"), $"{view}: the game's foreground");
            Assert.True(!Regex.IsMatch(text, @"[A-Z]:\\|\.png|Explorer", RegexOptions.IgnoreCase), $"{view}: nothing technical shown");
        }
        var tiles = new[] { Path.Combine("Start", "CareerSetupRows.cs") };
        Bound(Path.Combine("Honours", "CareerPanel.xaml"), Members(new[] { Path.Combine("Honours", "CareerPanelViewModel.cs"), Path.Combine("Honours", "CitationViewModel.cs"), Path.Combine("Honours", "RibbonModel.cs") }.Concat(tiles).ToArray()));
        Bound(Path.Combine("Honours", "Citation.xaml"), Members(new[] { Path.Combine("Honours", "CitationViewModel.cs"), Path.Combine("Honours", "RibbonModel.cs") }.Concat(tiles).ToArray()));
        Bound(Path.Combine("Honours", "CareerPaper.xaml"), Members(Path.Combine("Honours", "CareerPaperViewModel.cs")));

        // The service record: the left column, its boxes, the header row, the rack, CONTINUE.
        XDocument panel = Load(Path.Combine("Honours", "CareerPanel.xaml"));
        var all = panel.Descendants().ToList();
        Assert.True(all.Any(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Width") == "{Binding Sizes.LeftWidth}") && all.Any(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "RecordBox"
                    && e.Elements().Any(s => Attr(s, "Property") == "Background" && Attr(s, "Value") == "{DynamicResource Brush.Button.Background}")), "the left column's Button-grey boxes");
        Assert.True(all.Any(e => Attr(e, "Source") == "{Binding NationFlag}" && Attr(e, "Width") == "{Binding Sizes.FlagWidth}" && Attr(e, "Height") == "{Binding Sizes.FlagHeight}")
                    && all.Any(e => Attr(e, "Source") == "{Binding NavyEmblem}") && all.Any(e => Attr(e, "Text") == "Nation") && all.Any(e => Attr(e, "Text") == "Navy")
                    && all.Any(e => Attr(e, "Text") == "Campaign record") && all.Any(e => Attr(e, "Text") == "Posts held"), "nation, navy, the record, the posts");
        Assert.True(all.Any(e => Attr(e, "Text") == "{Binding Value}" && Attr(e, "FontSize") == "20" && Attr(e, "FontWeight") == "Bold"), "the record's figures at 20 bold");
        Assert.True(all.Any(e => Attr(e, "Text") == "{Binding RankName}" && Attr(e, "FontSize") == "{Binding Sizes.RankSize}") && all.Any(e => Attr(e, "Source") == "{Binding RankInsignia}")
                    && all.Any(e => Attr(e, "Data") == "{Binding BoardMarks}"), "the rank: the game's insignia, the drawn board else");
        Assert.True(all.Any(e => e.Name.LocalName == "RowDefinition" && Attr(e, "Height") == "38") && all.Any(e => Attr(e, "Text") == "Ribbons")
                    && all.Any(e => e.Name.LocalName == "Border" && Attr(e, "Width") == "{Binding SlotWidth}" && Attr(e, "Height") == "{Binding SlotHeight}")
                    && all.Any(e => Attr(e, "Text") == "{Binding Count}" && Attr(e, "FontSize") == "10"), "the game's rack: its header, slots, badges");
        Assert.True(all.Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding OpenCommand}" && e.Descendants().Any(d => Attr(d, "Source") == "{Binding Picture}")),
                    "a ribbon opens its citation");
        // ((A larger service record) At the Admiralty window's size: its
        // view's own width and height (the strip windows'), its sizes by the window's (RecordSizes: the larger ones at the full width, the game's
        // own at the least), a ribbon's name and date under it, the citation's signer, when the next rank can come; the window centred beside
        // the strip, not resizable, under a new key (the 1157 x 600 remembered for the old one not taken up).
        Assert.True(Attr(panel.Root, "Width") == "{Binding ViewWidth}" && Attr(panel.Root, "Height") == "{Binding ViewHeight}"
                    && all.Any(e => Attr(e, "Height") == "{Binding Sizes.ColumnHeight}") && all.Any(e => Attr(e, "MinHeight") == "{Binding Sizes.ColumnHeight}"), "the view sizes itself");
        Assert.True(all.Any(e => Attr(e, "Text") == "{Binding Line}") && all.Any(e => Attr(e, "Visibility") == "{Binding CaptionVisibility}") && all.Any(e => Attr(e, "Text") == "{Binding LatestSigned}")
                    && all.Any(e => Attr(e, "Text") == "{Binding WaitLine}") && all.Any(e => Attr(e, "Content") == "Open the citation"), "the captions, the signer, the wait, Open the citation");
        string ribbons = Source("Honours", "RibbonModel.cs"), recordWindow = Source("CampaignUI.Career.cs");
        Assert.True(ribbons.Contains("PortraitWidth = Math.Round(Between(180, 255) * portraitFactor * cap);") && ribbons.Contains("public double MedalWidth => Between(120, 238);")
                    && ribbons.Contains("public double LeftWidth => Between(240, 300);")
                    && ribbons.Contains("public double NameSize => Between(34, 46);") && ribbons.Contains("public double RibbonWidth => Between(112, 166);"), "the sizes between the game's and the larger ones");
        Assert.True(recordWindow.Contains("CareerWindow = \"serviceRecord\"") && recordWindow.Contains("Docked = true, Center = true, NoScroll = true, CenterLeftGap = (float)Core.Sim.TopBarView.StripWidth,")
                    && !recordWindow.Contains("MinHeight = 600, CanResize = true"), "the window: the Admiralty's place and size, a new key");
        // ((No use for a continue button, since the panel has an X) No CONTINUE any more: the window's X closes it.)
        Assert.True(!all.Any(e => e.Name.LocalName == "Button" && (Attr(e, "Command") == "{Binding ContinueCommand}" || Attr(e, "Content") == "Continue")), "no CONTINUE: the X closes it");
        Assert.True(all.Any(e => Attr(e, "Text") == "{Binding NextRank}") && all.Any(e => Attr(e, "Text") == "next:") && all.Any(e => Attr(e, "Background") == "#FFF0A030")
                    && all.Any(e => Attr(e, "Text") == "{Binding Today}"), "next: the rank, the bar in the mod's orange, today's points");
        string panelModel = Source("Honours", "CareerPanelViewModel.cs");
        Assert.True(panelModel.Contains("GamePictures.Load(CareerRecord.InsigniaPath(navy?.id, rank))") && panelModel.Contains("GamePictures.Load(CareerRecord.EmblemPath(navy?.id))")
                    && panelModel.Contains("ProgressVisibility = career ? Visibility.Visible : Visibility.Collapsed;") && panelModel.Contains("Awards.Log(record)"),
                    "the game's insignia and emblem; Theatre Commander without the next rank; the log from Core");

        // The citation: the game's frame, paper and type.
        XDocument citation = Load(Path.Combine("Honours", "Citation.xaml"));
        var c = citation.Descendants().ToList();
        Assert.True(c.Any(e => e.Name.LocalName == "Border" && Attr(e, "BorderBrush") == "#FF685534" && Attr(e, "BorderThickness") == "2" && Attr(e, "Padding") == "46,34,46,28"
                              && Attr(e, "TextElement.FontFamily") == "Times New Roman" && Attr(e, "TextElement.Foreground") == "#FF1E1B16"), "the frame and the ink");
        Assert.True(c.Any(e => e.Name.LocalName == "ImageBrush" && Attr(e, "ImageSource") == "{Binding PaperImage}" && Attr(e, "Stretch") == "UniformToFill"), "the game's paper");
        foreach (var (binding, size) in new[] { ("IssuingBody", "38"), ("Issuance", "19"), ("AwardName", "30"), ("RecipientDisplay", "18"), ("RecipientService", "12"), ("PresentationDate", "13") })
            Assert.True(c.Any(e => Attr(e, "Text") == $"{{Binding {binding}}}" && Attr(e, "FontSize") == size), $"{binding} at {size}");
        Assert.True(c.Any(e => Attr(e, "Text") == "FOR" && Attr(e, "FontSize") == "21") && c.Any(e => Attr(e, "Text") == "TO" && Attr(e, "FontSize") == "21")
                    && c.Any(e => Attr(e, "Text") == "GIVEN ON THIS DAY" && Attr(e, "FontSize") == "10"), "FOR, TO, GIVEN ON THIS DAY");
        Assert.True(c.Any(e => Attr(e, "Text") == "{Binding CitationBody}" && Attr(e, "FontFamily") == "Courier New" && Attr(e, "FontSize") == "14" && Attr(e, "LineHeight") == "16"
                              && Attr(e, "TextAlignment") == "Justify"), "the citation typed");
        Assert.True(c.Any(e => Attr(e, "Source") == "{Binding MedalImage}" && Attr(e, "Width") == "300" && Attr(e, "Height") == "150")
                    && c.Any(e => Attr(e, "Source") == "{Binding SealImage}" && Attr(e, "Width") == "120" && Attr(e, "Opacity") == "0.65"), "the medal, the seal");
        Assert.True(c.Any(e => Attr(e, "DataContext") == "{Binding Portrait}") && c.Any(e => Attr(e, "Text") == "{Binding PointsLine}"), "the mod's portrait and points");

        // HQ's paper: the naval message.
        XDocument paper = Load(Path.Combine("Honours", "CareerPaper.xaml"));
        var p = paper.Descendants().ToList();
        Assert.True(p.Any(e => e.Name.LocalName == "Grid" && Attr(e, "Width") == "900") && p.Any(e => e.Name.LocalName == "StackPanel" && Attr(e, "Margin") == "45")
                    && p.Any(e => e.Name.LocalName == "DropShadowEffect") && p.Any(e => Attr(e, "ImageSource") == "{Binding PaperImage}"), "900 wide, 45 in, its shadow, the game's paper");
        Assert.True(p.Any(e => Attr(e, "Text") == "NAVAL MESSAGE" && Attr(e, "FontSize") == "26") && new[] { "FM", "TO", "INFO", "SUBJ", "BT" }.All(t => p.Any(e => Attr(e, "Text") == t))
                    && p.Any(e => Attr(e, "Property") == "FontFamily" && Attr(e, "Value") == "Courier New") && p.Any(e => Attr(e, "Property") == "Foreground" && Attr(e, "Value") == "#FF000000"),
                    "the title, the grid, BT; black ink in the typewriter face");
        XElement post = p.First(e => Attr(e, "Text") == "{Binding Name}");
        Assert.True(Attr(post, "FontSize") == "22" && Attr(post, "FontWeight") == "Bold" && post.Ancestors().Any(a => a.Name.LocalName == "Border" && Attr(a, "BorderBrush") == "{Binding BorderBrush}"),
                    "the post at 22 bold in its ruled frame");
        string paperModel = Source("Honours", "CareerPaperViewModel.cs");
        Assert.True(paperModel.Contains("Color.FromArgb(255, 0xF0, 0xA0, 0x30)") && paperModel.Contains("Color.FromArgb(255, 0, 0, 0)") && Source("Honours", "CareerPaper.xaml").Contains("#FFC04A3C"),
                    "chosen in the mod's orange, black ink else, the game's red on hover");
        Assert.True(paperModel.Contains("CareerOrders.Of(state, paper)"), "worded by Core");

        // ((Rework Q4.4) The end of the war on the game's paper, from the papers' pictures.)
        Assert.True(Source("Ending", "VictoryViewModel.cs").Contains("pictures?.Paper() is ImageSource picture") && Source("Ending", "VictoryViewModel.cs").Contains("new ImageBrush(picture)"), "the end of the war on the game's paper");
        // ((Rework Q3.4) The contact's Briefing tab on the docked papers' one template.)
        Assert.True(Source("Contact", "DeploymentViewModel.cs").Contains("PaperViewModel.OnPaper(_briefing, "), "the contact's briefing on the game's paper");
        // ((Rework Q3.1) The docked papers made once on their one window's model (Report/PaperViewModel), the game's paper from PaperPictures.)
        Assert.True(Source("Report", "PaperViewModel.cs").Contains("XamlLoader.Parse(BriefingPaper.Paper(briefing))") && Source("Report", "PaperViewModel.cs").Contains("new ImageBrush(picture)")
                    && Source("Report", "PaperPictures.cs").Contains("public ImageSource Paper() => PaperArt.Picture();"), "the docked papers on the game's paper");
        foreach (string model in new[] { "OutcomeViewModel.cs", "PeaceViewModel.cs", "BriefingViewModel.cs", "SitrepViewModel.cs" })
            Assert.True(Source("Report", model).Contains(" : PaperViewModel") && Source("Report", model).Contains("MakePaper("), $"{model}: on the one paper template");
        string art = Source("Kit", "PaperArt.cs");
        Assert.True(art.Contains("\"bkg_paper.png\"") && art.Contains("PaperSide = 1024") && art.Contains("MedalArt.Load(ArtRoot, PaperFile, PaperSide, Owner)"), "the paper shrunk through MedalArt");
        // (The papers' windows without their own scroller, their buttons pinned under the scrolling paper; the panel's
        // left column scrolling as a whole; a log line without a citation not a button; the citation's office at 11 under the name line.)
        string career = Source("CampaignUI.Career.cs");
        // ((Rework G4) The promotion's paper on PromotionLayout, PaperLayout's own with no X.)
        Assert.True(career.Contains("PaperLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true }")
                    && career.Contains("PromotionLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true, NoClose = true }")
                    && Regex.Matches(career, @"(\),|PromotionLayout :) PaperLayout\);").Count == 4
                    && !career.Contains("WindowLayout.Centered"), "every paper's window pins its buttons");
        foreach (XDocument doc in new[] { citation, paper })
            Assert.True(doc.Root.Elements().Any(e => e.Name.LocalName == "Grid.RowDefinitions" && e.Elements().First().Attributes().Any(a => a.Name.LocalName == "Height" && a.Value == "*"))
                        && doc.Root.Elements().Any(e => e.Name.LocalName == "ScrollViewer"), "the paper scrolls in the bounded row");
        // ((The larger Service Record) Both columns scroll as a whole on a short window: the two scrolls inside the view's margin.)
        Assert.True(panel.Root.Elements().Where(e => e.Name.LocalName == "Grid").SelectMany(g => g.Elements())
                        .Count(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "VerticalScrollBarVisibility") == "Auto") == 2
                    && all.Any(e => e.Name.LocalName == "Button" && Attr(e, "IsHitTestVisible") == "{Binding HasCitation}"), "the columns scroll; plain log lines aren't buttons");
        Assert.True(c.Any(e => Attr(e, "Text") == "{Binding SignatureTitle}" && Attr(e, "FontSize") == "11"), "the office under the name line");
        // The naval message itself: its title, BT and number around the sections, the department and routing.
        var briefing = new Briefing { From = "CINCPACFLT", To = "COMMANDER, DESRON 15", Info = "FILE", Subject = "ORDER CARRIED OUT", DateTimeGroup = "141820ZJUN85",
                                      Department = "NAVY DEPARTMENT", At = new System.DateTime(1985, 6, 14, 18, 20, 0) };
        briefing.Add("RESULT", new[] { "Carried out." });
        XDocument message = XDocument.Parse(BriefingPaper.Paper(briefing));
        var texts = message.Descendants().Select(e => Attr(e, "Text")).Where(t => t != null).ToList();
        Assert.True(texts.Contains(NavalMessage.Title) && texts.Contains("NAVY DEPARTMENT") && texts.Count(t => t == NavalMessage.Break) == 2 && texts.Contains("PRIORITY")
                    && texts.Contains("P 141820Z JUN 85") && texts.Any(t => t.StartsWith("ZYUW R") && t.EndsWith(" 1651820")) && texts.Any(t => Regex.IsMatch(t, @"^#\d{4}$"))
                    && texts.Contains("FM") && texts.Contains("SUBJ") && texts.Contains("1. (S) RESULT:"), string.Join(" | ", texts));
    }

    // (Rework M1d) The start screen and the Career setup screen: every binding a public member of their view models
    // (or of their rows: StartChoice, the portrait tiles); the start screen's two mode cards and the delegation preset, no side
    // cards, no difficulty; the setup screen's four sections (3 and 4 Career only), the portrait picker's three lists, the map with its pins,
    // the budget; START CAREER and NEXT in footers outside the scrolling content, greyed with why; no dot marking a chosen option,
    // "sector" never "region" in what the player reads.
    public static void TheStartScreensAreBound()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        System.Collections.Generic.HashSet<string> Members(params string[] files) => new System.Collections.Generic.HashSet<string>(files.SelectMany(f =>
            Regex.Matches(File.ReadAllText(Path.Combine(UiRoot, f)), @"public [\w<>.,]+(?:\s[\w<>.,]+)*? (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value)));
        void Bound(string view, System.Collections.Generic.HashSet<string> members)
        {
            XDocument doc = Load(view);
            // ((Rework M1g-1) A binding to an element's own property (RelativeSource) is no view model's; ((Custom weapons) nor one to another element's
            // (ElementName: the weapons editor's price cell).)
            var bindings = doc.Descendants().SelectMany(e => e.Attributes()).Where(a => !a.Value.Contains("RelativeSource") && !a.Value.Contains("ElementName="))
                .Select(a => Regex.Match(a.Value, @"^\{Binding (\w+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
            Assert.True(bindings.Count > 20, $"{view}: {bindings.Count} bindings");
            foreach (string b in bindings)
                Assert.True(members.Contains(b), $"{view}: {b} isn't a member of its view models");
            string text = File.ReadAllText(Path.Combine(UiRoot, view));
            Assert.True(!text.Contains("●") && !Regex.IsMatch(text, @"\bregion", RegexOptions.IgnoreCase), $"{view}: no dot, no region");
            Assert.True(doc.Descendants().Any(e => Attr(e, "Command") == "{Binding StartCommand}" && Attr(e, "IsEnabled") == "{Binding CanStart}"
                                                   && Attr(e, "ToolTipService.ShowOnDisabled") == "True" && !e.Ancestors().Any(a => a.Name.LocalName == "ScrollViewer")),
                        $"{view}: its main button in the footer, greyed with why");
        }
        var start = Members(Path.Combine("Start", "StartScreenViewModel.cs"), Path.Combine("Start", "StartChoice.cs"), Path.Combine("Kit", "Tabs.cs"), Path.Combine("Kit", "PanelHeader.cs"));
        Bound(Path.Combine("Start", "StartScreen.xaml"), start);
        // ((Rework M1f-2) The setup screen's view model in three parts, its rows in their own file.)
        // ((Custom weapons) And its ships and weapons, CareerWeapons: the WEAPONS tab's body and the group's weapons are bound to it;
        // the parts it now includes, the strip windows' styles (their tab and KPI templates: Kit/Tabs, Kit/PanelHeader) and the weapons editor (Kit/StoresEditor).)
        var setup = Members(Path.Combine("Start", "CareerSetupViewModel.cs"), Path.Combine("Start", "CareerSetupViewModel.Orders.cs"), Path.Combine("Start", "CareerSetupViewModel.Force.cs"),
                            Path.Combine("Start", "CareerSetupRows.cs"), Path.Combine("Start", "StartChoice.cs"), Path.Combine("Start", "CareerWeapons.cs"), Path.Combine("Kit", "Tabs.cs"),
                            Path.Combine("Kit", "PanelHeader.cs"), Path.Combine("Kit", "StoresEditor.cs"));
        Bound(Path.Combine("Start", "CareerSetup.xaml"), setup);

        XDocument screen = Load(Path.Combine("Start", "StartScreen.xaml"));
        Assert.True(screen.Descendants().Count(e => e.Name.LocalName == "Button" && (Attr(e, "DataContext") == "{Binding Career}" || Attr(e, "DataContext") == "{Binding Theatre}")) == 2
                    && screen.Descendants().Any(e => Attr(e, "Text") == "{Binding ModesHeading}"), "the two mode cards");
        Assert.True(screen.Descendants().Any(e => Attr(e, "Visibility") == "{Binding PresetVisibility}" && e.Descendants().Any(d => Attr(d, "ItemsSource") == "{Binding Presets}")),
                    "Theatre Commander's preset");
        // ((The difficulty underneath) The difficulty back, only as its one row under the cards: the three segments,
        // its line, shown where the campaign doesn't set its own. (Difficulty joins the row below) Its label, segments and
        // line twice: on their own row, and in the commanders' strip at the smallest size, never both shown; the same switch's five triggers
        // tighten the strip's spacing there (TitleGap, CommandersStrip, StripHead, StripGroup, StripLast).)
        Assert.True(!screen.ToString().Contains("{Binding Sides}")
                    && screen.Descendants().SelectMany(e => e.Attributes()).Where(a => a.Value.Contains("Difficult")).Select(a => a.Value).OrderBy(v => v, System.StringComparer.Ordinal)
                        .SequenceEqual(new[] { "Difficulty", "Difficulty", "{Binding Difficulties}", "{Binding Difficulties}", "{Binding DifficultyInStripVisibility}",
                                               "{Binding DifficultyInStrip}", "{Binding DifficultyInStrip}", "{Binding DifficultyInStrip}", "{Binding DifficultyInStrip}",
                                               "{Binding DifficultyInStrip}",
                                               "{Binding DifficultyLine}", "{Binding DifficultyLine}", "{Binding DifficultyRowVisibility}" }),
                    "no side cards; the difficulty only as its row, or in the commanders' strip");
        string model = Source("Start", "StartScreenViewModel.cs");
        Assert.True(model.Contains("ChooseMode(CareerOffered ? CampaignMode.Career : CampaignMode.TheatreCommander);") && model.Contains("CommandPresets.All")
                    && model.Contains("\"NEXT: YOUR COMMANDER\"") && !model.Contains("Difficulty:"), "Career first, the four presets, NEXT, no difficulty");

        // ((Rework M1g-1: "vanilla++") Steps 01 and 02 on the game's menu page (its 100 | 560 | *
        // columns and 62 | 1 | Auto | * | 33 | 1 | 62 rows, the 36 px COMMISSION header, the dark left column), the steps as rows and the record
        // so far in it (the game's rank insignia or the drawn board, the navy emblem), Back and Next in its button pane; 03 the game's task force
        // builder in a window (its name box with Random, ORDERS, the points left, the BUILDER tab, Available units with the roster tabs and the
        // type groups, the class rows with Add, flag, badges, the 96 x 38 profile and price, the versions, Unit details with the hulls, the large
        // profile, the loadouts, Add to task force and Unit reference, Current task force with the FLAG tag, the budget and the balance, TAKE
        // COMMAND); the game's theme by its keys; no path, no Explorer button, no Refresh; the root that the UI scale scales.
        XDocument view = Load(Path.Combine("Start", "CareerSetup.xaml"));
        string viewText = File.ReadAllText(Path.Combine(UiRoot, "Start", "CareerSetup.xaml"));
        foreach (string label in new[] { "COMMISSION", "Portrait", "Your navy's portraits", "Your pictures", "Commander name", "Random", "Navy", "Rank", "Branch", "Character",
                                         "STRENGTHS", "FLAWS", "Selected", "How others will see you", "Starts", "Your command", "Reports to", "Branch fit", "ORDERS · DRAFT",
                                         "Task Force Builder", "ORDERS", "BUILDER", "Available units", "Unit details", "Add to task force", "Unit reference", "Current task force",
                                         "Budget", "FLAG", "Add" })
            Assert.True(view.Descendants().Any(e => Attr(e, "Text") == label), $"the label {label}");
        foreach (string field in new[] { "RecordName", "RecordRank", "RecordService", "RecordBranch", "RecordNote", "RecordFile", "Reputation" })
            Assert.True(view.Descendants().Any(e => Attr(e, "Text") == $"{{Binding {field}}}"), $"the record's {field}");
        Assert.True(view.Root.Descendants().Any(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "SetupRoot")), "one root to scale");
        // (The game's menu page: its columns and rows, its header, the dark column.)
        XElement page = view.Descendants().Single(e => e.Name.LocalName == "Grid" && Attr(e, "Visibility") == "{Binding MenuVisibility}");
        Assert.True(string.Join("|", page.Elements().First(e => e.Name.LocalName == "Grid.ColumnDefinitions").Elements().Select(c => Attr(c, "Width"))) == "100|560|*"
                    && string.Join("|", page.Elements().First(e => e.Name.LocalName == "Grid.RowDefinitions").Elements().Select(r => Attr(r, "Height"))) == "62|1|Auto|*|33|1|62",
                    "the game's MenuPage layout");
        Assert.True(page.Descendants().Any(e => Attr(e, "Text") == "COMMISSION" && Attr(e, "FontSize") == "36")
                    && page.Descendants().Any(e => e.Name.LocalName == "Rectangle" && Attr(e, "Grid.Column") == "1" && Attr(e, "Fill") == "{DynamicResource Brush.Window.BackgroundDark}"),
                    "the 36 px header, the dark left column");
        foreach (string step in new[] { "{Binding Step1Visibility}", "{Binding Step2Visibility}", "{Binding Step3Visibility}" })
            Assert.True(view.Descendants().Count(e => Attr(e, "Visibility") == step) == 1, $"one body for {step}");
        XElement step1 = view.Descendants().Single(e => Attr(e, "Visibility") == "{Binding Step1Visibility}"), step2 = view.Descendants().Single(e => Attr(e, "Visibility") == "{Binding Step2Visibility}"),
            step3 = view.Descendants().Single(e => Attr(e, "Visibility") == "{Binding Step3Visibility}");
        Assert.True(step1.Ancestors().Contains(page) && step2.Ancestors().Contains(page) && !step3.Ancestors().Contains(page), "01 and 02 on the menu page, 03 its own window");
        bool Lists(XElement root, string list) => root.Descendants().Any(e => Attr(e, "ItemsSource") == list);
        Assert.True(Lists(step1, "{Binding PortraitGrid}") && Lists(step1, "{Binding MineGrid}") && Lists(step1, "{Binding Branches}") && Lists(step1, "{Binding StrengthGroups}")
                    && Lists(step1, "{Binding FlawGroups}") && Lists(step1, "{Binding Nations}")
                    && step1.Descendants().Count(e => e.Name.LocalName == "TextBox" && Attr(e, "Text") == "{Binding Name, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}") == 1
                    && step1.Descendants().Any(e => Attr(e, "Source") == "{Binding RankInsignia}") && step1.Descendants().Any(e => Attr(e, "Source") == "{Binding NavyEmblem}")
                    && step1.Descendants().Any(e => Attr(e, "Visibility") == "{Binding BoardVisibility}"),
                    "01: the poses and his pictures as tiles, the branches, the two folding lists, the navy tiles, one name box, the game's insignia (or the board) and emblem");
        Assert.True(!Lists(step2, "{Binding Nations}") && Lists(step2, "{Binding StartGroups}") && Lists(step2, "{Binding Pins}") && Lists(step2, "{Binding EnemyAreas}")
                    && Lists(step2, "{Binding ChartBases}") && Lists(step2, "{Binding Intel}") && step2.Descendants().Any(e => Attr(e, "Text") == "ORDERS · DRAFT")
                    && step2.Descendants().Any(e => Attr(e, "Content") == "{Binding StartStars}"), "02: no navy tiles (01 has them), the starts by kind with stars, the chart, the briefing");
        // (No version rows under a class: her fit is chosen in Unit details' Fit box (Loadouts) only.)
        Assert.True(Lists(step3, "{Binding RosterTabs}") && Lists(step3, "{Binding TypeGroups}") && !viewText.Contains("{Binding Versions}") && Lists(step3, "{Binding Loadouts}")
                    && Lists(step3, "{Binding DetailFacts}") && Lists(step3, "{Binding Lineup}") && Lists(step3, "{Binding Balance}") && Lists(step3, "{Binding Dots}"),
                    "03: the roster tabs, the type groups, no versions, the loadouts, the facts, the task force, the balance");
        // (The builder's class row: Add, flag 24 x 16, the name bold, the badges, the profile 96 wide and 38 high, the price;
        // ((Custom weapons) the profile's width the screen's narrow rule (96, 64 narrow), then the year, EMPTY
        // and STANDARD in columns of their own under the list's header CLASS / YEAR / EMPTY (sand) / STANDARD, the numbers alone.)
        XElement classRow = step3.Descendants().First(e => e.Name.LocalName == "Grid" && e.Elements().Any(c => c.Name.LocalName == "Grid.ColumnDefinitions"
            && string.Join("|", c.Elements().Select(d => Attr(d, "Width"))) == "28|8|*|Auto|6|{Binding ProfileWidth}|6|40|6|{Binding EmptyColumnWidth}|6|{Binding PriceColumnWidth}"));
        Assert.True(classRow.Descendants().Any(e => Attr(e, "Text") == "{Binding Year}" && Attr(e, "Grid.Column") == "7")
                    && classRow.Descendants().Any(e => Attr(e, "Text") == "{Binding EmptyText}" && Attr(e, "Grid.Column") == "9" && Attr(e, "Foreground") == "{DynamicResource Brush.Foreground.Emphasis}")
                    && classRow.Descendants().Any(e => Attr(e, "Text") == "{Binding PriceText}" && Attr(e, "Grid.Column") == "11") && !viewText.Contains("PriceUnit"), "YEAR, EMPTY, then STANDARD");
        // (Every class row's Add always shown, no chevron for versions: the row's own Add, one per class.)
        XElement classItem = classRow.Ancestors().First(e => e.Name.LocalName == "StackPanel");
        Assert.True(classItem.Descendants().Count(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding AddCommand}") == 1
                    && classItem.Descendants().Any(e => Attr(e, "Command") == "{Binding AddCommand}" && Attr(e, "Visibility") == null && Attr(e, "IsEnabled") == "{Binding CanAdd}")
                    && !viewText.Contains("ChevronVisibility") && !viewText.Contains("Its versions"), "one Add a class, always shown; no chevron");
        XElement classHead = step3.Descendants().First(e => e.Name.LocalName == "Grid" && e.Elements().Any(c => c.Name.LocalName == "Grid.ColumnDefinitions"
            && string.Join("|", c.Elements().Select(d => Attr(d, "Width"))) == "36|*|6|{Binding ClassProfileWidth}|6|40|6|{Binding EmptyColumnWidth}|6|{Binding PriceColumnWidth}"));
        Assert.True(classHead.Elements().Any(e => Attr(e, "Text") == "CLASS") && classHead.Elements().Any(e => Attr(e, "Text") == "YEAR" && Attr(e, "Grid.Column") == "5")
                    && classHead.Elements().Any(e => Attr(e, "Text") == "{Binding EmptyHead}" && Attr(e, "Grid.Column") == "7" && Attr(e, "Foreground") == "{DynamicResource Brush.Foreground.Emphasis}")
                    && classHead.Elements().Any(e => Attr(e, "Text") == "{Binding PriceHead}" && Attr(e, "Grid.Column") == "9")
                    && classHead.ElementsAfterSelf().Any(e => Attr(e, "ItemsSource") == "{Binding TypeGroups}"), "the list's header over the type groups, on the rows' columns");
        // ((Custom weapons) BUILDER and WEAPONS; Add empty beside Add to task force; the budget's hulls and weapons; the WEAPONS
        // tab's ships, its editor hosted (the element the wheel looks for, the editor's scope included inside StripStyles'), the group's weapons; a
        // drawn disc, never a glyph; TAKE COMMAND still the builder's one.)
        // ((Custom weapons, Career fit choice) "Hull, empty" names the fit picked now: DetailHullLabel.)
        foreach (string label in new[] { "WEAPONS", "{Binding DetailHullLabel}", "With her standard weapons", "Hulls, empty", "Weapons", "Left", "Ships", "Group's weapons", "Shift-click: ±10" })
            Assert.True(step3.Descendants().Any(e => Attr(e, "Text") == label), $"the label {label}");
        // ((Custom weapons, Career fit choice) Unit details' fits a choice: a row button with its command, the round mark two
        // drawn Ellipses; the WEAPONS tab's Fit row the Shipyard's segments.)
        XElement fitRows = step3.Descendants().First(e => Attr(e, "ItemsSource") == "{Binding Loadouts}");
        Assert.True(fitRows.Descendants().Any(e => e.Name.LocalName == "Button" && Attr(e, "Command") == "{Binding ChooseCommand}")
                    && fitRows.Descendants().Count(e => e.Name.LocalName == "Ellipse") == 2 && fitRows.Descendants().Any(e => e.Name.LocalName == "Ellipse" && Attr(e, "Visibility") == "{Binding DotVisibility}")
                    && step3.Descendants().Any(e => Attr(e, "Name") == "CareerFitRow" && e.Descendants().Any(d => Attr(d, "ItemsSource") == "{Binding FitChoices}" && Attr(d, "ItemTemplate") == "{StaticResource StoresFitItem}")),
                    "the fits a choice: the round mark drawn; the WEAPONS tab's Fit row");
        Assert.True(step3.Descendants().Any(e => Attr(e, "Command") == "{Binding AddEmptyCommand}" && Attr(e, "IsEnabled") == "{Binding CanAddEmpty}" && Attr(e, "ToolTipService.ShowOnDisabled") == "True")
                    && step3.Descendants().Any(e => Attr(e, "Command") == "{Binding WeaponsTabCommand}" && Attr(e, "Visibility") == "{Binding WeaponsTabVisibility}"), "Add empty; the WEAPONS tab");
        XElement weaponsBody = step3.Descendants().Single(e => Attr(e, "Name") == "WeaponsBody");
        Assert.True(Attr(weaponsBody, "DataContext") == "{Binding Weapons}" && Lists(weaponsBody, "{Binding ShipRows}") && weaponsBody.Descendants().Any(e => Attr(e, "Name") == "StoresEditorPlace"
                    && Attr(e, "ContentTemplate") == "{StaticResource StoresEditor}") && weaponsBody.Descendants().Any(e => e.Name.LocalName == "Ellipse" && Attr(e, "Visibility") == "{Binding DiscVisibility}")
                    && weaponsBody.Descendants().Any(e => e.Name.LocalName == "ScrollViewer" && Attr(e, "Style") == "{StaticResource TabScroll}" && e.Descendants().Any(d => Attr(d, "Name") == "StoresEditorPlace")),
                    "the WEAPONS tab: its ships, the editor in the strip windows' scroll, the drawn disc");
        // (One scroll look on the WEAPONS tab: its ships, its editor and the group's weapons all TabScroll (the strip windows' ColumnScroll).)
        Assert.True(weaponsBody.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").Concat(step3.Descendants().Single(e => Attr(e, "Name") == "GroupWeapons").Descendants().Where(e => e.Name.LocalName == "ScrollViewer"))
                        .All(e => Attr(e, "Style") == "{StaticResource TabScroll}") && weaponsBody.Descendants().Count(e => e.Name.LocalName == "ScrollViewer") == 2,
                    "one scroll look on the tab");
        Assert.True(Regex.IsMatch(viewText, @"<!-- include: StripStyles\.xaml[^>]*-->\s*</Grid\.Resources>\s*<Grid>\s*<Grid\.Resources>\s*<!-- include: StoresEditor\.xaml"), "the editor's scope inside StripStyles'");
        Assert.True(Lists(step3, "{Binding Totals}") && step3.Descendants().Single(e => Attr(e, "Name") == "GroupWeapons").Attributes().Any(a => a.Value == "{Binding Weapons}"), "the group's weapons");
        Assert.True(classRow.Descendants().Any(e => e.Name.LocalName == "Image" && Attr(e, "Source") == "{Binding Flag}" && Attr(e, "Width") == "24" && Attr(e, "Height") == "16")
                    && classRow.Descendants().Any(e => Attr(e, "Height") == "38" && e.Descendants().Any(d => Attr(d, "Source") == "{Binding Profile}"))
                    && classRow.Descendants().Any(e => Attr(e, "Data") == "{DynamicResource HelipadCircleIcon}") && classRow.Descendants().Any(e => Attr(e, "Data") == "{DynamicResource PlaneIcon}"),
                    "the class row as the game's");
        Assert.True(step3.Descendants().Any(e => Attr(e, "Command") == "{Binding ReferenceCommand}" && Attr(e, "IsEnabled") == "{Binding CanReference}")
                    && step3.Descendants().Any(e => Attr(e, "Command") == "{Binding RandomForceNameCommand}") && step3.Descendants().Any(e => Attr(e, "Text") == "{Binding ForceName, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}")
                    && step3.Descendants().Any(e => Attr(e, "Visibility") == "{Binding FlagshipVisibility}"), "the unit reference, the name box with Random, the FLAG tag");
        // ((The fog rule) The enemy only as hatched areas labelled by kind, no names, no lines.)
        XElement areas = view.Descendants().Single(e => Attr(e, "ItemsSource") == "{Binding EnemyAreas}");
        Assert.True(!viewText.Contains("EnemyLines") && !viewText.Contains("EnemyMarks") && areas.Descendants().Any(e => e.Name.LocalName == "Ellipse")
                    && areas.Descendants().Where(e => e.Name.LocalName == "TextBlock").All(t => Attr(t, "Text") == "{Binding Kind}"), "areas only, their kind only");
        // ((DCM Commission v2: the large portrait removed, the left bar always there) One portrait: the record's, outside the steps' panes.)
        List<XElement> pictures = view.Descendants().Where(e => Attr(e, "DataContext") == "{Binding Preview}").ToList();
        Assert.True(pictures.Count == 1 && !pictures[0].Ancestors().Contains(step1) && !pictures[0].Ancestors().Contains(step2) && !viewText.Contains("PreviewLabel"),
                    "the portrait in the left column only");
        Assert.True(view.Descendants().Any(e => Attr(e, "Command") == "{Binding NextCommand}" && !e.Ancestors().Any(a => a.Name.LocalName == "ScrollViewer"))
                    && view.Descendants().Count(e => Attr(e, "Command") == "{Binding StartCommand}") == 2, "Next in the button pane; START CAMPAIGN there, TAKE COMMAND in the builder");
        // (No path line, no Explorer button, no Refresh: his pictures appear by themselves (read as step 01 shows).)
        string setupAll = Source("Start", "CareerSetupViewModel.cs") + Source("Start", "CareerSetupViewModel.Orders.cs") + Source("Start", "CareerSetupViewModel.Force.cs");
        Assert.True(!viewText.Contains("FolderCommand") && !viewText.Contains("RefreshCommand") && !viewText.Contains("MineNote") && !setupAll.Contains("explorer.exe")
                    && !setupAll.Contains("_mineFolder}") && !setupAll.Contains("LogOutput.log") && Regex.IsMatch(setupAll, @"if \(_step == 1 && _shown\)\s+ListMine\(\);"),
                    "no folder path, no Explorer, read again as the step shows");
        // (The game's theme by its keys, each with a fallback; the mod's orange for chosen only; the game's red for hover.)
        var keys = Regex.Matches(viewText, @"\{DynamicResource ([\w.]+)\}").Select(m => m.Groups[1].Value).Distinct().ToList();
        string theme = File.ReadAllText(Path.Combine(UiRoot, "Kit", "GameTheme.cs"));
        foreach (string key in keys)
            Assert.True(theme.Contains($"[\"{key}\"]"), $"a fallback for the game's key {key}");
        Assert.True(keys.Contains("Brush.Button.BackgroundOver") && keys.Contains("Brush.Border.FocusAccent") && viewText.Contains("#FFF0A030") && !viewText.Contains("●"),
                    "red for hover, orange for chosen, no dot");
        Assert.True(Source("Start", "StartScreen.cs").Contains("GameTheme.Fallbacks(view, \"career setup\")") && Source("Start", "StartScreen.cs").Contains("UnitReference.Host(view, view.FindName(\"WindowLayer\") as ItemsControl)")
                    && Source("Kit", "UnitReference.cs").Contains("new ObjectInformationViewModel(from, iniRef, 0, true, loadout)"), "the fallbacks and the game's reference wired");
        // ((M1g-1) The reference windows closed and disposed as the screen is left (Back, the start).)
        string screenText = Source("Start", "StartScreen.cs");
        Assert.True(Regex.Matches(screenText, @"UnitReference\.CloseAll\(host\);").Count == 2 && Source("Kit", "UnitReference.cs").Contains("(window as IDisposeOnClose)?.Dispose();"),
                    "reference windows closed on leaving");
        // (One strength and an optional flaw: both shown, both into the start.)
        Assert.True(view.Descendants().Any(e => Attr(e, "Text") == " · one strength, one flaw")
                    && new[] { "StrengthName", "StrengthKind", "StrengthText", "FlawName", "FlawKind", "FlawText" }.All(b => step1.Descendants().Any(e => Attr(e, "Text") == $"{{Binding {b}}}"))
                    && setupAll.Contains("PlayerCommander.Make(_campaign, _options.Mode, _nation, _name, _background, _strength, _portrait, _flaw)")
                    && setupAll.Contains("_flaw = _flaw == id ? null : id;"), "strength and optional flaw");
        // (At a large UI scale: the rail scrolls as a last resort, its portrait gives way; the name panel stacks.)
        Assert.True(page.Descendants().Any(e => e.Name.LocalName == "RowDefinition" && Attr(e, "MinHeight") == "140" && Attr(e, "MaxHeight") == "288")
                    && step1.Descendants().Any(e => Attr(e, "Grid.Row") == "{Binding NavyRow}") && screenText.Contains("setup.Sized(root.ActualWidth)")
                    && step3.Descendants().Any(e => e.Name.LocalName == "RowDefinition" && Attr(e, "MinHeight") == "140" && Attr(e, "MaxHeight") == "256"),
                    "the rail, the name panel and the unit details give way");
        Assert.True(viewText.Contains("{Binding ForceNameNote}") && Source("Start", "CareerSetupViewModel.Force.cs").Contains("CareerStarts.TakenNames(_campaign, SideId).Contains(name)"),
                    "a taken group name said");
        // (The pins on a Canvas (one by the edge not clipped); the trait's line; My portraits read small, files over
        // 4 MB skipped; one map texture painted again, its line while the heightmap is read; Theatre Commander's nations every navy's of the side.)
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "Setter" && Attr(e, "Property") == "Canvas.Left" && Attr(e, "Value") == "{Binding Left}")
                    && view.Descendants().Any(e => Attr(e, "Text") == "{Binding TraitHint}"), "the pins placed on a Canvas; the trait");
        string portraits = Source("Start", "MyPortraits.cs"), setupText = Source("Start", "CareerSetupViewModel.cs") + Source("Start", "CareerSetupViewModel.Orders.cs") + Source("Start", "CareerSetupViewModel.Force.cs");
        // ((1.0.1 portrait, a player: "very blurry") Cropped to 4:5 and kept at the mod's own portraits' 384 x 480, from its mipmaps, not shrunk to
        // 256 px on its long side. (1.0.1 package 5) The fitted one with its own mip chain, as the mod's portraits.)
        Assert.True(portraits.Contains("MaxBytes = 4L * 1024 * 1024") && portraits.Contains("Width = 384, Height = 480") && portraits.Contains("LoadImage(raw, File.ReadAllBytes(file), true)")
                    && portraits.Contains("new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, true)") && portraits.Contains("Fitted(raw)")
                    && portraits.Contains("Graphics.Blit(raw, target, new UnityEngine.Vector2(scale.X, scale.Y), new UnityEngine.Vector2(offset.X, offset.Y))")
                    && portraits.Contains("fitted = new UnityEngine.Texture2D(Width, Height, UnityEngine.TextureFormat.RGBA32, true);")
                    && portraits.Contains("fitted.Apply(true, true);") && portraits.Contains("RenderTexture.ReleaseTemporary(target)")
                    && portraits.Contains("info.LastWriteTimeUtc.Ticks") && setupText.Contains("MyPortraits.Prune(files)"),
                    "My portraits loaded with care");
        // The 4:5 window about the middle: a landscape photo loses its sides, a tall one its top and bottom, a 4:5 one nothing.
        int crop = portraits.IndexOf("internal static ((float X, float Y) Scale, (float X, float Y) Offset) Crop(int width, int height)", System.StringComparison.Ordinal);
        Assert.True(crop >= 0 && portraits.Substring(crop).Contains("float x = aspect > wanted ? (float)(wanted / aspect) : 1, y = aspect > wanted ? 1 : (float)(aspect / wanted);")
                    && portraits.Substring(crop).Contains("return ((x, y), ((1 - x) / 2, (1 - y) / 2));"), "the crop");
        Assert.True(setupText.Contains("private static UnityEngine.Texture2D MapTexture;") && setupText.Contains("MapTexture.SetPixels32(pixels);")
                    && setupText.Contains("MapNote = \"Drawing the chart...\";") && setupText.Contains(": side.nations.Where(n => (campaign.commanders ?? CommanderBook.Builtin).NavyOfNation(n) != null)"),
                    "one map texture; its line while drawn; every navy's nation for Theatre Commander");
        string top = Source("TopBar", "TopBarViewModel.cs");
        // ((Rework M1e) His title on his portrait's button beside it.)
        Assert.True(top.Contains("ProgressLabel = $\"Shipyard tier {tierNumber} of {tiers}\";") && top.Contains("PlayerTitle = PlayerCommander.Title(state)"),
                    "Theatre Commander's top bar: his title and the Shipyard tier by number");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "Image" && Attr(e, "Source") == "{Binding MapImage}"), "the map");
        // ((Rework M1g-1; DCM Commission v2) NO PHOTO: the record's, each tile's.)
        Assert.True(view.Descendants().Count(e => Attr(e, "Text") == "NO PHOTO") == 2, "no photo: the record and each tile");
        // ((Custom weapons) The count moved into CareerWeapons (tested in tests/UI.Tests): Core's Refused and CostOf there, the screen's
        // TAKE COMMAND from it.)
        string setupModel = setupText + Source("Start", "CareerWeapons.cs");
        Assert.True(setupModel.Contains("CareerStarts.Refused(_definition, Catalog, _start, _nation, pick, rank: _rank)") && setupModel.Contains("CareerStarts.CostOf(")
                    && setupModel.Contains("internal bool CanStart => _start != null && Refusal.Length == 0;")
                    && setupModel.Contains("public bool CanStart => !Career || Weapons.CanStart;"), "TAKE COMMAND only when Refused has nothing against it");
        Assert.True(setupModel.Contains("CareerBrief.Of(_campaign, Catalog, start, _nation, SectorAt)") && setupModel.Contains("CareerForce.Balance(") && setupModel.Contains("CareerRecord.Reputation(")
                    && setupModel.Contains("UnitImages.Profile(c.Unit)") && setupModel.Contains("StartMap.ChartFrame("), "the derivations from Core; the game's profile pictures; the chart's frame");
        Assert.True(setupModel.Contains("StartMap.Mask(frame, heights.At, w, h)") && setupModel.Contains("Directory.CreateDirectory(_mineFolder)")
                    && setupModel.Contains("p.navy == null || p.navy == navy"), "the map from the heightmap; My portraits made; his navy's portraits only");
        string session = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "CampaignSession.cs"));
        Assert.True(session.Contains("Mode = options.Mode, Commander = options.Commander, Preset = options.Preset,") && session.Contains("Core.Sim.GameStart.Apply(sim, options)"),
                    "the choices carried into the start and applied");
        Assert.True(File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "Saves.cs")).Contains("PlayerCommander.MyPortraitsFolder"), "My portraits beside the saves");
    }

    // (Rework M1f-3) The v5 top bar (the plate, the tug-of-war, the clock, the cards, the bell, FAST-FORWARD on the right beside
    // the game's time controls, the FLASH line), its parts each bound; the interface scale on every root of the mod's (bars, windows, the base
    // screen, the scene, the banner, the start and setup screens) and the windows' room under the scaled bar; the command flags' hover; the
    // setup chart's card beside it when the chart is small; no glyphs the font lacks.
    public static void TheTopBarV5AndTheScaleAreWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument top = Load(Path.Combine("TopBar", "TopBar.xaml"));
        var values = top.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding CareerCommand}", "{Binding PlayerTitle}", "{Binding BoardMarks}", "{Binding PostLine}", "{Binding Ribbons}",
                     "{Binding ProgressCompact}", "{Binding HoverPromotion}", "{Binding ProgressWidth}", "{Binding ProgressToday}", "{Binding HoverTitle}", "{Binding HoverCommand}", "{Binding HoverOrders}",
                     "{Binding HoverPortraitWidth}", "{Binding DayTitle}", "{Binding WillCentre}", "{Binding AtSeaGroups}", "{Binding SupplyValue}", "{Binding SectorValue}",
                     "{Binding SectorInk}", "{Binding YardValue}", "{Binding YardOpacity}", "{Binding BellCommand}", "{Binding Messages}", "{Binding Unread}",
                     "{Binding FastForwardCommand}", "{Binding TimeRoom}", "{Binding FlashText}", "{Binding FlashVisibility}", "{Binding FlashCommand}", "{Binding TugWidth}",
                     // ((Rework M1g-3) The game's flag and insignia, the next rank said as next, the current as current, the cards' alert
                     // look, the fold's widths.)
                     "{Binding NationFlag}", "{Binding RankInsignia}", "{Binding BoardVisibility}", "{Binding ProgressHead}", "{Binding ProgressFigure}", "{Binding CurrentRankLabel}",
                     "{Binding CurrentRankText}", "{Binding NextRankLabel}", "{Binding NextRankText}", "{Binding SectorBack}", "{Binding SectorEdge}", "{Binding SupplyBack}",
                     "{Binding StatusCardWidth}", "{Binding FastForwardButtonWidth}", "{Binding FastForwardWordVisibility}", "{Binding WillWidth}", "{Binding OurSides}", "{Binding TheirSides}" })
            Assert.True(values.Contains(b), $"the top bar binds {b}");
        // ((Rework M1g-3: the time was shown twice, a label cut to "VAR WIL") One clock (the game's): none of ours; no label cut by the bar.
        Assert.True(!values.Contains("{Binding Zulu}") && !values.Contains("{Binding DayLine}") && top.Descendants().All(e => Attr(e, "Name") != "Clock"), "no clock of ours");
        Assert.True(top.Descendants().Where(e => new[] { "{Binding OurSides}", "{Binding TheirSides}", "{Binding WillCentre}", "{Binding TalksText}", "{Binding WearyText}" }.Contains(Attr(e, "Text")))
                        .All(e => Attr(e, "TextTrimming") == null && Attr(e, "MaxWidth") == null), "the war will's labels chosen to fit, never trimmed");
        Assert.True(Attr(top.Root.Elements().First(e => e.Name.LocalName == "Grid.RowDefinitions").Elements().First(), "Height") == "58"
                    && top.Descendants().Any(e => Attr(e, "Background") == "{DynamicResource Brush.Window.Background}"), "the flat strip, the game's window colour, 58 high");
        string model = Source("TopBar", "TopBarViewModel.cs");
        foreach (string b in values.Where(v => v.StartsWith("{Binding ") && !v.Contains(".") && !v.Contains(",")).Select(v => v.Substring(9).TrimEnd('}')))
            Assert.True(model.Contains($"public {b} ") || model.Contains($" {b} {{") || model.Contains($" {b} =>") || model.Contains($"{b} {{ get")
                        || new[] { "NoPhotoVisibility", "Picture",
                                   "PictureVisibility", "Stripes", "StripesVisibility", "Width", "Height", "Brush", "ToolTip", "UnreadVisibility", "UnreadBrush", "Unread" }.Contains(b),
                        $"TopBarViewModel has {b}");
        // (Time compression on the right: FAST-FORWARD last but one, with the game's own fast-forward triangles, then the room for the game's time
        // controls.)
        XElement right = top.Descendants().First(e => e.Name.LocalName == "Button" && Attr(e, "Name") == "FastForwardButton");
        Assert.True(Attr(right, "Grid.Column") == "4" && top.Descendants().Any(e => Attr(e, "Grid.Column") == "5" && Attr(e, "Width") == "{Binding TimeRoom}")
                    && right.Descendants().Any(e => Attr(e, "Data") == "M 0 0 L 6 6 L 0 12 L 0 0 M 6 0 L 12 6 L 6 12 L 6 0 M 12 0 L 18 6 L 12 12 L 12 0"),
                    "FAST-FORWARD on the right with the game's glyph, then the time controls");
        XElement pause = top.Descendants().Single(e => e.Name.LocalName == "Button" && Attr(e, "Name") == "ClockPause");
        Assert.True(Attr(pause, "Grid.Column") == Attr(right, "Grid.Column") &&
                    Attr(pause, "Width") == Attr(right, "Width") &&
                    Attr(pause, "Visibility") == "{Binding ClockPauseVisibility}" &&
                    Attr(right, "Visibility") == "{Binding FastForwardVisibility}" &&
                    pause.Descendants().Any(e => Attr(e, "Text") == "{Binding PauseBadge}") &&
                    Attr(pause, "Command") == "{Binding PausedCommand}" &&
                    model.Contains("OpenResult?.Invoke()") && Source("CampaignUI.cs").Contains("_topBar.OpenResult = RevealOutcome"),
                    "the shared pause replaces fast-forward next to the clock and opens an unread result");
        Assert.True(!top.ToString().Contains("\u25B2") && !top.ToString().Contains("\u25BC") && !top.ToString().Contains("\u25B8") && !top.ToString().Contains("\u25CF"), "drawn, not glyphs");
        Assert.True(model.Contains("if (signature == _signature)") && model.Contains("if (signature != _plateSignature)") && model.Contains("if (command == _commandSignature)")
                    && model.Contains("if (awards != _ribbonAwards)") && model.Contains("if (supply != _supplySignature)")
                    && model.Contains("if (minute != _minute)"), "each part rebuilt only when it moved");
        // The interface scale on every root.
        string ui = Source("CampaignUI.cs"), windows = Source("Kit", "WindowService.cs"), start = Source("Start", "StartScreen.cs"), banner = Source("CampaignUI.FastForward.cs");
        // ((Rework Q2.1) The BASE window is a game window under the strip windows' key: scaled as every window is, "window:" + key.)
        foreach (string root in new[] { "UiScale.Apply(\"topbar\"", "UiScale.Apply(\"strategy\"", "UiScale.Apply(\"scene\"" })
            Assert.True(ui.Contains(root), root);
        Assert.True(ui.Contains("WindowService.Show(StripWindow, b.name, \"BaseScreen.xaml\", _baseWindow, StripLayout);"), "the BASE window shown as a strip window");
        Assert.True(windows.Contains("UiScale.Apply(\"window:\" + key, view)") && windows.Contains("TopBarView.BarHeight * UiScale.Factor") && banner.Contains("UiScale.Apply(\"ffbanner\"")
                    && start.Contains("UiScale.Apply(\"start\", view.FindName(\"StartRoot\")") && start.Contains("UiScale.Apply(\"saves page\", view.FindName(\"PageRoot\")") && start.Contains("UiScale.Apply(\"setup\", view.FindName(\"SetupRoot\")"), "windows, banner, start and setup scaled");
        // (Windows sized at the scale: the layout's sizes and limits at open, a remembered size in the content's units, the open ones
        // resized when the scale moves.)
        Assert.True(windows.Contains("Scaled(layout.Width)") && windows.Contains("WindowPlacement.Cap(Scaled(entry.Layout.MaxWidth), hostWidth)")
                    && windows.Contains("window.ActualWidth / (float)UiScale.Factor") && windows.Contains("internal static void Rescaled()")
                    && Source("Kit", "UiScale.cs").Contains("WindowService.Rescaled();"), "windows sized at the interface scale");
        Assert.True(ui.Contains("UiScale.Update();") && ui.Contains("UiScale.Changed += UiScaleChanged;") && ui.Contains("UiScale.Changed -= UiScaleChanged;"), "followed live, let go");
        XDocument setup = Load(Path.Combine("Start", "CareerSetup.xaml"));
        // ((Rework M1g-1) The briefing card under the chart now: it scales with the screen, never over a pin.)
        XElement chartFrame = setup.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ChartFrame"));
        Assert.True(chartFrame.Parent.Descendants().Any(e => Attr(e, "Text") == "ORDERS · DRAFT" && !e.Ancestors().Contains(chartFrame)) && !setup.ToString().Contains("BriefInsideVisibility"),
                    "the briefing card under the chart");
        // The flags' hover and the Options' Display.
        string layer = Source("Map", "CommandMarkerLayer.cs");
        Assert.True(layer.Contains("hit.MouseEnter += (sender, args) => hit.ToolTip = Tip(drawn);") && layer.Contains("XamlLoader.Load(\"CommanderCard.xaml\")")
                    && layer.Contains("CommandFlags.Draw(marker.Kind, marker.Stars, marker.Pattern, marker.Player)") && !layer.Contains("Initials"), "flags, the card on hover, no initials");
        // ((Rework M1f-3b) The Display tab of the Standing orders: the slider, back to the game's, the portraits' and labels' chips.)
        XDocument bar = Load(Path.Combine("Strategy", "StandingOrders.xaml"));
        var options = bar.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding PendingScale, Mode=TwoWay}", "{Binding UiScaleGameCommand}", "{Binding PortraitChips}", "{Binding LabelChips}" })
            Assert.True(options.Contains(b), $"the Options bind {b}");
        Assert.True(Source("Map", "BaseLayer.cs").Contains("MapLabels.Sized(") && Source("Map", "SectorLayer.cs").Contains("MapLabels.Sized(")
                    && Source("Map", "FrontLayer.cs").Contains("MapLabels.Sized("), "the map labels sized");
    }

    // (Rework M1f-3b) The Options as "Standing orders" (a window, five tabs, the events table from Core/Sim/StandingOrders, the presets,
    // the layer cards, the scale's slider applied as it is let go with its preview, the battles and saves) and F7 as "Exercise control" (the
    // search, the target, the group cards, the pins kept in the options, the log, the state): every binding a public member of its models, every
    // test of before still there, every option of before still bound or in the table.
    public static void TheStandingOrdersAndExerciseControlAreWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        void Bound(XDocument view, string name, string models)
        {
            foreach (string path in view.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value)
                         .Select(v => System.Text.RegularExpressions.Regex.Match(v, @"^\{Binding (\w+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct())
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(models, $@"public [\w<>\.\?, ]+ {path}\b"), $"{name}: no public {path}");
        }
        XDocument orders = Load(Path.Combine("Strategy", "StandingOrders.xaml"));
        string options = Source("Strategy", "OptionsViewModel.cs");
        Bound(orders, "StandingOrders.xaml", options);
        var values = orders.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding Tabs}", "{Binding EventGroups}", "{Binding Presets}", "{Binding Speeds}", "{Binding AutosaveChips}", "{Binding PendingScale, Mode=TwoWay}",
                     "{Binding PreviewWidth}", "{Binding ApplyScaleCommand}", "{Binding UiScaleGameCommand}", "{Binding PortraitChips}", "{Binding LabelChips}",
                     "{Binding BattleAiWarning}", "{Binding AutoEndBattle, Mode=TwoWay}", "{Binding AiTestBattles, Mode=TwoWay}", "{Binding OpenAiTestsCommand}",
                     "{Binding DailyAutosave, Mode=TwoWay}", "{Binding VerboseLog, Mode=TwoWay}" })
            Assert.True(values.Contains(b), $"the Standing orders bind {b}");
        // ((Globe map, package 5) The "Fewer map files kept" row went with the flat map's terrain tiles.)
        Assert.True(!values.Contains("{Binding FewerMapFiles, Mode=TwoWay}"), "no map files option");
        // (The battle AI's switch off the Options, kept in the developer file; a stored "off" no longer read.)
        Assert.True(!values.Contains("{Binding BattleAi, Mode=TwoWay}") && !System.Text.RegularExpressions.Regex.IsMatch(options, @"public bool BattleAi\b"),
                    "no battle AI switch on the Options");
        string layerRow = Source("Map", "IntelLayers.cs");
        foreach (string layer in new[] { "ShowFog", "ShowSectors", "ShowFleetAreas", "ShowCommandMarkers", "ShowLandTint", "ShowRail", "ShowOrderAreas", "ShowOtherCommands", "ShowConvoys", "ShowDayNight" })
            Assert.True(layerRow.Contains($"() => ModOptions.Current.{layer}, v =>"), $"a LAYERS switch for {layer}");
        string modOptions = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "ModOptions.cs"));
        // Fleet area, sectors and satellites off by default: off in a new file, turned off once in an older one
        // (Version 4), and their switches say so.
        Assert.True(modOptions.Contains("public bool ShowSectors;") && modOptions.Contains("public bool ShowFleetAreas;") && modOptions.Contains("public bool ShowSatellites;")
                    && modOptions.Contains("public const int CurrentVersion = 4;")
                    && modOptions.Contains("if (options.Version < 4)\r\n                            options.ShowSectors = options.ShowFleetAreas = options.ShowSatellites = false;".Replace("\r\n", modOptions.Contains("\r\n") ? "\r\n" : "\n")),
                    "sectors, fleet areas and satellite passes off by default, an older file's turned off once");
        foreach (string off in new[] { "Toggle(\"Sectors\"", "Toggle(\"Fleet areas\"", "Toggle(\"Satellite passes\"", "Toggle(DayNight," })
        {
            int at = layerRow.IndexOf(off, System.StringComparison.Ordinal);
            Assert.True(at >= 0 && layerRow.IndexOf("Off by default.", at, System.StringComparison.Ordinal) is int said && said > at && said < layerRow.IndexOf('\n', at), $"{off}: its tip says off by default");
        }
        foreach (string name in System.Enum.GetNames(typeof(DynamicCampaignMod.Core.Sim.StandingOrders.Switch)))
            Assert.True(modOptions.Contains($"StandingOrders.Switch.{name} => {name},") && modOptions.Contains($"case StandingOrders.Switch.{name}: {name} = on; break;"), $"ModOptions reads and writes {name}");
        // (The battle AI no longer an options-file field: a player's stored "off" is not read (always on), only the devtools
        // file's line forces the classic battle.)
        string driver = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "CampaignDriver.cs"));
        Assert.True(modOptions.Contains("[JsonIgnore]\r\n        public bool BattleAi => !CampaignDriver.ClassicBattles;") || modOptions.Contains("[JsonIgnore]\n        public bool BattleAi => !CampaignDriver.ClassicBattles;"),
                    "the battle AI read from the developer file alone");
        Assert.True(driver.Contains("public const string ClassicBattlesLine = \"classic battle ai\";") && driver.Contains("\"DynamicCampaignMod\", \"devtools\""), "a line in the devtools file");
        // (1.0: the public build without the dev tools, F7 included) The developer tools only in a Debug build: the devtools
        // file never turns them on, nor forces the classic battle, in the Release build.
        Assert.True(driver.Contains("_devTools = BuildInfo.DevTools;") && !driver.Contains("_devTools = System.IO.File.Exists")
                    && driver.Contains("if (_classicBattles == null && !BuildInfo.DevTools)"), "no developer tools in the Release build");
        // (The doctrine setting read by nothing is gone.)
        Assert.True(typeof(DynamicCampaignMod.Core.BattleAI.Doctrine).GetField("OthHeloNm") == null, "no OthHeloNm");
        Assert.True(orders.Descendants().Any(e => e.Name.LocalName == "Slider" && e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "ScaleSlider"))
                    && Source("CampaignUI.cs").Contains("slider.PreviewMouseLeftButtonUp += (sender, args) => _strategy.Options.ApplyPending();"), "the scale applied as the slider is let go");
        Assert.True(Source("Strategy", "StrategyViewModel.cs").Contains("ToggleOptions?.Invoke();") && Source("CampaignUI.cs").Contains("\"StandingOrders.xaml\", _strategy.Options, WindowLayout.Centered")
                    && !Strip().ToString().Contains("{Binding PauseOnAlerts"), "the Options a window, no longer a panel");
        // ((Rework M1g-3b) The campaign records its stops now (Core/Sim/LastStops): a "last time" cell on every row of the table.)
        Assert.True(values.Contains("{Binding LastTime}") && values.Contains("{Binding ShowLastCommand}"), "a last-time cell per row (the record kept)");

        XDocument f7 = Load(Path.Combine("Cheats", "Cheats.xaml"));
        string cheats = Source("Cheats", "CheatsViewModel.cs");
        Bound(f7, "Cheats.xaml", cheats);
        var f7Values = f7.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding Query, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", "{Binding Target}", "{Binding Columns}", "{Binding Rows}", "{Binding Choices}",
                     "{Binding PinCommand}", "{Binding Pinned}", "{Binding Log}", "{Binding Mode}", "{Binding Rank}", "{Binding OurWill}", "{Binding Day}", "{Binding TargetVisibility}" })
            Assert.True(f7Values.Contains(b), $"Exercise control binds {b}");
        // Every test of the old menu still there. ((Globe map, package 5) But "Map lines baked" and "Sea lanes as a texture": the
        // flat map's bakes they switched went with it.) ((1.0.1: the talks at the save's own mark) "Ours to 26" / "Enemy's to 26"
        // are "Ours just above" / "Enemy's just above".)
        Assert.True(!cheats.Contains("\"Map lines baked\"") && !cheats.Contains("\"Sea lanes as a texture\""), "the flat map's two switches gone");
        foreach (string test in new[] { "+1,000 points", "+1,000 enemy points", "+250 renown", "Top rank", "Finish all orders", "Fill our bases", "Our bases to 20 %", "Refit the fleet",
                     "All aircraft ready", "Fog of war", "Enemy knowledge", "Inspect enemy bases", "Perf: hide {what}", "Airways", "+6 hours", "+1 day",
                     "Admiralty operation now", "Admiralty intelligence now", "Airlift now", "Enemy landing now", "Enemy plans now", "Our war will -10", "Enemy war will -10",
                     "Our war will +10", "Both just above pressure", "Ours just above", "Enemy's just above", "+3 days of weariness", "Talks now", "Enemy offers terms now", "Armistice now",
                     "Collapse the enemy", "Offer terms", "Release all", "Take back all", "+5 XP to the selected unit's commander", "Open a vacancy", "Sink the selected group's flagship",
                     "Fill the reserve with 3", "Switch to Career (testing)", "Command the selected unit", "Command its sector", "Command its fleet", "Command the theatre",
                     "Form a task group and command it", "Give 50 promotion points", "Promote me now", "Sink my flagship", "Relieve me now", "Back to Theatre Commander", "Start: {start.name} ({nation})" })
            Assert.True(cheats.Contains($"\"{test}\"") || cheats.Contains($"$\"{test}\""), $"the test {test} kept");
        // ((Rework P7) The old landing row told apart from "Enemy landing on the selected base" by its sub line.)
        Assert.True(cheats.Contains("}, small: \"the old kind; kept for the opening landings\"),")
                    && cheats.IndexOf("Row(\"Enemy landing now\"", System.StringComparison.Ordinal) < cheats.IndexOf("small: \"the old kind; kept for the opening landings\"", System.StringComparison.Ordinal)
                    && cheats.IndexOf("Row(\"Enemy plans now\"", System.StringComparison.Ordinal) > cheats.IndexOf("small: \"the old kind; kept for the opening landings\"", System.StringComparison.Ordinal)
                    && cheats.Contains("small: \"a big landing by the new rules: the force is made in its port and sails 4 hours later\""), "the sub lines on both landing rows");
        // ((M1f-3b) A row pinned as one entry (a folded row's chip brings the row up, however many choices); pins this campaign lacks
        // hidden, never deleted.)
        Assert.True(cheats.Contains("ExerciseControl.TogglePins(Game.Session.ModOptions.Current.PinnedExercises, new[] { row.PinId });") && cheats.Contains("Game.Session.ModOptions.Current.Save();")
                    && cheats.Contains("Command = Command($\"Show {label}\", () => Query = label)") && !cheats.Contains("PinnedExercises = known")
                    && modOptions.Contains("public System.Collections.Generic.List<string> PinnedExercises"), "the pins kept per user in the options");
        // ((Rework P1) The enemy's knowledge a toggle right after the fog row, in its style, on ExerciseControl's rule (Core: EnemyKnowledgeTests).)
        int fogRow = cheats.IndexOf("Toggle(\"Fog of war\"", System.StringComparison.Ordinal), knowledgeRow = cheats.IndexOf("Toggle(\"Enemy knowledge\"", System.StringComparison.Ordinal);
        Assert.True(fogRow > 0 && knowledgeRow > fogRow && cheats.IndexOf("Toggle(", fogRow + 1, System.StringComparison.Ordinal) == knowledgeRow
                    && cheats.Contains("() => ExerciseControl.EnemyKnows(_sim.State), () => Say(ExerciseControl.FlipEnemyKnowledge(_sim.State))"), "Enemy knowledge beside the fog row");
        // ((M1f-3b) Three columns of cards; both windows held to the host; the hotkeys given back however F7 goes.)
        Assert.True(f7.Descendants().Any(e => e.Name.LocalName == "UniformGrid" && Attr(e, "Columns") == "3") && cheats.Contains("Columns = Enumerable.Range(0, 3)"), "three columns");
        Assert.True(Attr(f7.Root, "Width") == "{Binding ViewWidth}" && Attr(orders.Root, "Height") == "{Binding ViewHeight}", "held to the host");
        string ui = Source("CampaignUI.cs");
        Assert.True(ui.Contains("if (_cheatsBox != null && !WindowService.IsOpen(CheatsWindow))") && ui.Contains("CloseBase, EndCheatsTyping, EndSavesTyping,")
                    && ui.Contains("() => { EndIntelTyping(); _intelView = null; }, WindowService.CloseAll")
                    && System.Text.RegularExpressions.Regex.Matches(ui, @"EndCheatsTyping\(\);\s+ForgetCareerWindows\(\);").Count == 2, "F7's search lets the hotkeys go");
        foreach (string text in new[] { orders.ToString(), f7.ToString() })
            Assert.True(!text.Contains("\u2212") && !text.Contains("\u2014") && !text.Contains("\u2026"), "no glyph the font may lack");
        Assert.True(cheats.Contains("ExerciseControl.Matches(_query, row.Texts)") && cheats.Contains("ExerciseControl.Log(_log,"), "the search and the log from Core");
        Assert.True(f7.Descendants().Any(e => e.Name.LocalName == "LinearGradientBrush" && e.Attributes().Any(a => a.Name.LocalName == "SpreadMethod" && a.Value == "Repeat"))
                    && ui.Contains("\"F7 · developer tools · nothing here is part of the game\""), "the hazard stripe, developer tools");
        Assert.True(Source("CampaignUI.cs").Contains("view.GotKeyboardFocus += (sender, args) =>") && Source("CampaignUI.cs").Contains("private void CloseCheats()"), "the search keeps the keyboard");
    }

    // (Rework M1g-3b) The Options titled "Options" again (the window, the header, the
    // strip; no "Standing orders" left in the mod's texts) in the game's Options look: OPTIONS, the tabs as one full-width row, section headers
    // over the 35 % rule, label rows (150 wide), the game's tick boxes for every switch, Back and Defaults; the map seen through beside the page
    // with the Last stops panel and the scale preview. F7 in the game's theme: its window titled "Exercise control", the stripe in the game's
    // red, the cards as the game's panels, Run as the game's button. Both on the theme's keys, each with a fallback; orange for chosen, red hover.
    public static void TheOptionsAndExerciseControlInTheGamesLook()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument orders = Load(Path.Combine("Strategy", "StandingOrders.xaml"));
        XDocument f7 = Load(Path.Combine("Cheats", "Cheats.xaml"));
        string ui = Source("CampaignUI.cs"), options = Source("Strategy", "OptionsViewModel.cs"), theme = Source("Kit", "GameTheme.cs");

        // "Options" everywhere the player reads it.
        Assert.True(ui.Contains("WindowService.Show(OptionsWindow, \"Options\", \"StandingOrders.xaml\"") && orders.Descendants().Any(e => Attr(e, "Text") == "OPTIONS"),
                    "the window and its header: Options");
        foreach (string file in Directory.GetFiles(UiRoot, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs") || f.EndsWith(".xaml")))
            Assert.True(!File.ReadAllText(file).Contains("Standing orders") && !File.ReadAllText(file).Contains("STANDING ORDERS"), $"{Path.GetFileName(file)}: no \"Standing orders\"");
        Assert.True(options.Contains("{ \"Clock and alerts\", \"Display\", \"Battles\", \"Saves and log\" }"), "four tabs: the map layers are in the MAP flyout");

        // The game's Options page: the tabs across, the sections with their rule, labels 150 wide, 12 px hints, the game's tick boxes.
        Assert.True(orders.Descendants().Any(e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == "{Binding Tabs}"
                                                 && e.Descendants().Any(d => d.Name.LocalName == "UniformGrid" && Attr(d, "Rows") == "1")), "the tabs as one full-width row");
        XElement rule = orders.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "SectionRule");
        Assert.True(rule.Elements().Any(s => Attr(s, "Property") == "Opacity" && Attr(s, "Value") == "0.35") && rule.Elements().Any(s => Attr(s, "Property") == "Height" && Attr(s, "Value") == "1"),
                    "the section rule: 1 px at 35 %");
        Assert.True(orders.Descendants().Count(e => Attr(e, "Style") == "{StaticResource SectionRule}") == 5, "a rule under each section");
        XElement label = orders.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "Label");
        Assert.True(label.Elements().Any(s => Attr(s, "Property") == "MinWidth" && Attr(s, "Value") == "150"), "labels 150 wide");
        XElement hint = orders.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "Hint");
        Assert.True(hint.Elements().Any(s => Attr(s, "Property") == "FontSize" && Attr(s, "Value") == "12"), "12 px hints");
        var ticks = orders.Descendants().Where(e => e.Name.LocalName == "CheckBox").ToList();
        // (One fewer: the battle AI's switch gone.) ((Globe map, package 5) And the map files'.)
        Assert.True(ticks.Count >= 6 && ticks.All(t => Attr(t, "Style") == "{StaticResource Tick}") && !orders.Descendants().Any(e => e.Name.LocalName == "ToggleButton"),
                    "every switch the game's tick box");
        foreach (string b in new[] { "{Binding AutoEndBattle, Mode=TwoWay}", "{Binding AiTestBattles, Mode=TwoWay}", "{Binding DailyAutosave, Mode=TwoWay}",
                     "{Binding VerboseLog, Mode=TwoWay}" })
            Assert.True(ticks.Any(t => Attr(t, "IsChecked") == b), $"a tick box for {b}");
        Assert.True(orders.Descendants().Any(e => Attr(e, "Command") == "{Binding BackCommand}") && orders.Descendants().Any(e => Attr(e, "Command") == "{Binding DefaultsCommand}")
                    && ui.Contains("_strategy.Options.Close = () => WindowService.Close(OptionsWindow);"), "Back and Defaults");
        // The map beside the page, the Last stops panel and the preview on it.
        Assert.True(ui.Contains("\"StandingOrders.xaml\", _strategy.Options, WindowLayout.CenteredBare);") && orders.Descendants().Any(e => Attr(e, "Key") == "BareWindow")
                    && ui.Contains("view.Resources[\"Brush.Window.Background\"] = GameTheme.Of(\"Brush.Window.Background\");"), "no frame beside its page: the bar no wider than what it heads");
        var values = orders.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToHashSet();
        foreach (string b in new[] { "{Binding LastStopLines}", "{Binding LastFilters}", "{Binding KindFilterText}", "{Binding ClearKindCommand}", "{Binding NoStopsText}",
                     "{Binding LastTime}", "{Binding LastTip}", "{Binding PreviewTitle}", "{Binding PreviewHeight}" })
            Assert.True(values.Contains(b), $"the Options bind {b}");
        Assert.True(orders.Descendants().Any(e => Attr(e, "Visibility") == "{Binding ClockVisibility}" && e.Descendants().Any(d => Attr(d, "ItemsSource") == "{Binding LastStopLines}")),
                    "the Last stops on the Clock tab");

        // F7: the game's window and theme.
        Assert.True(ui.Contains("WindowService.Show(CheatsWindow, \"Exercise control\", \"Cheats.xaml\"") && ui.Contains("GameTheme.Fallbacks(view, \"Exercise control\");")
                    && ui.Contains("window.Header = title;"), "the game's window, titled Exercise control");
        Assert.True(f7.Descendants().Any(e => e.Name.LocalName == "GradientStop" && Attr(e, "Color") == "#FFC04A3C"), "the stripe in the game's red");
        foreach (string panel in new[] { "Pinned", "Exercise log", "State" })
            Assert.True(f7.Descendants().Any(e => Attr(e, "Text") == panel && Attr(e, "Style") == "{StaticResource PanelTitle}"), $"the {panel} panel");
        XElement run = f7.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "RunButton");
        Assert.True(run.Descendants().Any(e => Attr(e, "Binding") == "{Binding Destructive}") && run.Descendants().Any(e => Attr(e, "Value") == "#FFE48A7E"),
                    "Run in red text when it can't be undone");
        Assert.True(f7.Descendants().Any(e => Attr(e, "Text") == "TARGET") && f7.Descendants().Any(e => Attr(e, "Style") == "{StaticResource RowSwitch}"), "the target bar, the switches");

        // Both on the theme's keys, each with a fallback; the mod's orange for chosen, the game's red for hover; no dot.
        foreach (XDocument view in new[] { orders, f7 })
        {
            string text = view.ToString();
            var keys = Regex.Matches(text, @"\{DynamicResource ([\w.]+)\}").Select(m => m.Groups[1].Value).Distinct().ToList();
            foreach (string key in keys)
                Assert.True(theme.Contains($"[\"{key}\"]"), $"a fallback for the game's key {key}");
            Assert.True(keys.Contains("Brush.Button.BackgroundOver") && text.Contains("#FFF0A030") && !text.Contains("●") && !text.Contains("LinearGradientBrush StartPoint=\"0,0\" EndPoint=\"0,1\""),
                        "red for hover, orange for chosen, no dot, flat");
        }
    }

    // (Rework M1g-3) The map's left strip regrouped in the game's toolbar style: COMMAND
    // (Messages, Admiralty, Intelligence), WAR (Victory, Fronts), FORCES (Fleet, Logistics, Shipyard, Economy), MAP (one Drawing tools button and
    // its flyout of the seven tools), Options and the Guide at the foot: 12 slots, each panel still opened by its button; hover the game's red,
    // open the mod's orange edge; the badges (Messages by its brush, Admiralty the game's sand); the Shipyard greyed, never hidden; every
    // drawing tool still bound; every binding a public member of the strip's models.
    public static void TheLeftStripIsRegrouped()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument bar = Load(Path.Combine("Strategy", "StrategyBar.xaml"));
        XElement strip = bar.Root.Elements().First(e => e.Name.LocalName == "Border" && Attr(e, "Grid.Column") == "0");
        var order = strip.Descendants().Where(e => e.Name.LocalName == "TextBlock" && Attr(e, "Style") == "{StaticResource GroupLabel}").Select(e => Attr(e, "Text")).ToList();
        Assert.True(order.SequenceEqual(new[] { "COMMAND", "WAR", "FORCES", "MAP" }), $"the groups: {string.Join(", ", order)}");
        var toggles = strip.Descendants().Where(e => e.Name.LocalName == "ToggleButton").Select(e => Attr(e, "IsChecked")).ToList();
        Assert.True(toggles.SequenceEqual(new[] { "{Binding MessagesOpen, Mode=TwoWay}", "{Binding AdmiraltyOpen, Mode=TwoWay}", "{Binding IntelOpen, Mode=TwoWay}",
                                                  "{Binding VictoryOpen, Mode=TwoWay}", "{Binding FrontsOpen, Mode=TwoWay}", "{Binding FleetOpen, Mode=TwoWay}",
                                                  "{Binding ConvoysOpen, Mode=TwoWay}", "{Binding ShipyardOpen, Mode=TwoWay}", "{Binding EconomyOpen, Mode=TwoWay}",
                                                  "{Binding Drawing.FlyoutOpen, Mode=TwoWay}", "{Binding OptionsOpen, Mode=TwoWay}", "{Binding EncyclopediaOpen, Mode=TwoWay}", "{Binding GuideOpen, Mode=TwoWay}" }),
                    $"13 slots in the new order: {string.Join(", ", toggles)}");
        // The game's toggle look: 48 x 38 (44 until the 52 px bar over the strip's foot, Q4.1; 40 until the Encyclopedia's 13th slot), hover its red, open the orange edge and glyph.
        XElement style = bar.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "StrategyButton");
        Assert.True(style.Descendants().Any(e => Attr(e, "Property") == "Width" && Attr(e, "Value") == "48") && style.Descendants().Any(e => Attr(e, "Property") == "Height" && Attr(e, "Value") == "38")
                    && style.Descendants().Any(e => Attr(e, "Name") == "Hover" && Attr(e, "Background") == "{DynamicResource Brush.Button.BackgroundOver}")
                    && style.Descendants().Any(e => Attr(e, "Name") == "Edge" && Attr(e, "Background") == "#FFF0A030" && Attr(e, "Width") == "3"), "the game's icon toggle, orange when open");
        // The badges: Messages' unread by its brush (red with an alert), the Admiralty's offers in sand; the Shipyard greyed with its rank.
        Assert.True(strip.Descendants().Any(e => Attr(e, "Background") == "{Binding Messages.UnreadBrush}") && strip.Descendants().Any(e => Attr(e, "Visibility") == "{Binding OffersVisibility}"
                    && Attr(e, "Background") == "{DynamicResource Brush.Foreground.Emphasis}"), "the badges");
        Assert.True(strip.Descendants().Any(e => Attr(e, "Text") == "{Binding ShipyardOpensAt}" && Attr(e, "Visibility") == "{Binding ShipyardLockedVisibility}")
                    && !bar.ToString().Contains("ShipyardButtonVisibility") && !Source("Strategy", "StrategyViewModel.cs").Contains("Career.ShipyardRefused(_sim.State) is string refused"),
                    "(Rework G6) the Shipyard never locked: below the theatre post it opens the request window");
        // The drawing tools: one button showing the tool in use, the flyout's seven, each still bound; the flyout shut by a pick.
        XElement popup = strip.Descendants().Single(e => e.Name.LocalName == "Popup");
        foreach (string tool in new[] { "Ruler", "Ring", "Marker", "Area", "Text", "Erase" })
            Assert.True(popup.Descendants().Any(e => Attr(e, "Command") == $"{{Binding Drawing.{tool}Command}}" && Attr(e, "Background") == $"{{Binding Drawing.{tool}Back}}"), $"the {tool} in the flyout");
        Assert.True(popup.Descendants().Any(e => Attr(e, "Command") == "{Binding Drawing.ClearCommand}") && strip.Descendants().Any(e => Attr(e, "Data") == "{Binding Drawing.ActiveGlyph}"),
                    "Clear all; the tool in use on the button");
        string drawing = Source("Map", "DrawingTools.cs");
        Assert.True(drawing.Contains("FlyoutOpen = false;") && drawing.Contains("public bool InUseNow") && drawing.Contains("manager.PopState<PolygonInteractionState>()"), "shut by a pick; areas kept");
        // ((M1g-3a) Shut too by another screen (EndTool), a panel or the Options opening, Esc or a right-click with no tool in use.)
        Assert.True(Regex.IsMatch(drawing, @"public void EndTool\(\)\s*\{\s*FlyoutOpen = false;") && drawing.Contains("UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape) || UnityEngine.Input.GetMouseButtonDown(1)")
                    && Regex.Matches(Source("Strategy", "StrategyViewModel.cs"), @"Drawing\.FlyoutOpen = false;").Count == 3, "the flyout shut when something else takes over (a panel, the Options, ((Rework O6) the INTELLIGENCE window))");
        // ((M1g-3a) The strip added up from its own styles fits 1080 at 150 % (the bar's 58 off, 681 high) with the foot on screen: the
        // 12 buttons, the four labels (a line a third over their font size, their margins), the rules with their margins, the strip's margins.)
        double Setter(string key, string property)
        {
            XElement s = bar.Descendants().First(e => e.Name.LocalName == "Style" && Attr(e, "Key") == key);
            string v = s.Elements().First(e => Attr(e, "Property") == property).Attributes().First(a => a.Name.LocalName == "Value").Value;
            double[] parts = v.Split(',').Select(p => double.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return parts.Length == 1 ? (property == "Margin" ? 2 * parts[0] : parts[0]) : parts.Length == 2 ? 2 * parts[1] : parts[1] + parts[3];
        }
        int labels = strip.Descendants().Count(e => Attr(e, "Style") == "{StaticResource GroupLabel}"), rules = strip.Descendants().Count(e => Attr(e, "Style") == "{StaticResource GroupRule}");
        double height = toggles.Count * (Setter("StrategyButton", "Height") + Setter("StrategyButton", "Margin"))
                        + labels * (Setter("GroupLabel", "FontSize") * 1.34 + Setter("GroupLabel", "Margin"))
                        + rules * (Setter("GroupRule", "Height") + Setter("GroupRule", "Margin")) + 6 + 8;
        Assert.True(Attr(strip.Descendants().First(e => e.Name.LocalName == "Grid"), "Margin") == "0,6,0,8"
                    && height <= (1080 - DynamicCampaignMod.Core.Sim.TopBarView.BarHeight) / 1.5, $"the strip {height:0} high at 150 %");
        // ((The flyout as two lists ran off a 1080 screen at 125 and 150 %) The flyout stays between the strip's top
        // and the bottom bar at 150 %: its button's top added up as the strip is (what stands before it), its height from its own styles
        // (borders and padding 12, the DRAW row, the rule 9, a list's label, the LAYERS switches, the longer list, each with its 2 under it).
        // ((The layer panel draws down from the tool button, not up) Its VerticalOffset worked out as it opens
        // (TopBarView.FlyoutOffset, bound; CampaignUI measures the real elements): at 100 % on a 1080 screen 0, it drops down from its button;
        // at 150 % up by exactly what would run past the bottom bar, its foot on it. A twelfth switch adapts (the flyout moves up a line more
        // at 150 %); this fails only once the flyout is taller than the strip at 150 %.)
        var before = strip.Descendants().TakeWhile(e => Attr(e, "Name") != "DrawToolsButton").ToList();
        double buttonTop = 6 + before.Count(e => e.Name.LocalName == "ToggleButton") * (Setter("StrategyButton", "Height") + Setter("StrategyButton", "Margin"))
                           + before.Count(e => Attr(e, "Style") == "{StaticResource GroupLabel}") * (Setter("GroupLabel", "FontSize") * 1.34 + Setter("GroupLabel", "Margin"))
                           + before.Count(e => Attr(e, "Style") == "{StaticResource GroupRule}") * (Setter("GroupRule", "Height") + Setter("GroupRule", "Margin"));
        // (The longer of the two lists, LAYERS (MakeLayers) and INTEL (Make).)
        string layerSource = Source("Map", "IntelLayers.cs");
        int makeAt = layerSource.IndexOf("public static List<IntelToggle> Make(Action changed)", System.StringComparison.Ordinal);
        int toggleAt = layerSource.IndexOf("private static IntelToggle Toggle(", System.StringComparison.Ordinal);
        int layerCount = Regex.Matches(layerSource.Substring(0, makeAt), @"\bToggle\(").Count;
        int intelCount = Regex.Matches(layerSource.Substring(makeAt, toggleAt - makeAt), @"\bToggle\(").Count;
        int longer = System.Math.Max(layerCount, intelCount);
        double flyout = 12 + Setter("ToolButton", "Height") + 9 + Setter("FlyoutRowLabel", "FontSize") * 1.34 + 6 + longer * (Setter("IntelToggle", "MinHeight") + 2);
        // (The first opening's height before it is measured, CampaignUI's, from TopBarView's copy of these figures: the same sum.)
        Assert.True(System.Math.Abs(TopBarView.FlyoutHeight(longer) - flyout) < 1e-9, $"TopBarView.FlyoutHeight({longer}) {TopBarView.FlyoutHeight(longer):0.0} against the XAML's {flyout:0.0}");
        XElement flyoutPopup = strip.Descendants().Single(e => e.Name.LocalName == "Popup");
        Assert.True(Attr(flyoutPopup, "Placement") == "Right" && Attr(flyoutPopup, "VerticalOffset") == "{Binding Drawing.FlyoutOffset}" && Attr(flyoutPopup, "Name") == "DrawToolsFlyout"
                    && Source("CampaignUI.cs").Contains("flyout.Opened += (sender, args) => PlaceFlyout(flyout);") && Source("CampaignUI.cs").Contains("TopBarView.FlyoutOffset(top, height, strip)")
                    && Source("CampaignUI.cs").Contains("_strategy.Drawing.BeforeFlyoutOpens = PlaceFlyoutBeforeOpening;") && drawing.Contains("BeforeFlyoutOpens?.Invoke();"),
                    "the flyout's offset bound, worked out before it opens and corrected at Opened");
        double strip100 = TopBarView.StripHeight(1080, 1), strip150 = TopBarView.StripHeight(1080, 1.5);
        double at100 = TopBarView.FlyoutOffset(buttonTop, flyout, strip100), at150 = TopBarView.FlyoutOffset(buttonTop, flyout, strip150);
        Assert.True(layerCount >= 11 && at100 == 0 && buttonTop + flyout <= strip100,
                    $"at 100 % the flyout {flyout:0} high drops down from its button at {buttonTop:0} (offset {at100:0}), its foot {buttonTop + flyout:0} above the bottom bar at {strip100:0}");
        double overshoot = buttonTop + flyout - strip150;
        Assert.True((overshoot > 0 ? System.Math.Abs(at150 + overshoot) < 1e-9 : at150 == 0) && buttonTop + at150 >= 0 && buttonTop + at150 + flyout <= strip150 + 1e-9,
                    $"at 150 % moved up by exactly its overshoot {overshoot:0} (offset {at150:0}): from {buttonTop + at150:0} to {buttonTop + at150 + flyout:0}, the bottom bar at {strip150:0}");
        Assert.True(TopBarView.FlyoutOffset(500, 900, 700) == -500 && TopBarView.FlyoutOffset(100, 200, 700) == 0, "never above the strip's top; 0 when it fits");
        // Options named Options again.
        Assert.True(strip.Descendants().Any(e => Attr(e, "Style") == "{StaticResource TipName}" && Attr(e, "Text") == "Options") && !strip.ToString().Contains("Standing orders"), "Options");
        // Every binding of the strip a public member of its models.
        // ((Rework O6) And the flyout's INTEL row's switches, Map/IntelLayers.)
        string models = Source("Strategy", "StrategyViewModel.cs") + drawing + Source("Strategy", "MessagesViewModel.cs") + Source("Map", "IntelLayers.cs");
        foreach (string path in strip.Descendants().SelectMany(e => e.Attributes()).Where(a => !a.Value.Contains("RelativeSource"))
                     .Select(a => Regex.Match(a.Value, @"^\{Binding (?:Drawing\.|Messages\.)?(\w+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct())
            Assert.True(path == "ElementName" || Regex.IsMatch(models, $@"public [\w<>\.\?, ]+ {path}\b"), $"the strip: no public {path}");
        Assert.True(Source("CampaignUI.cs").Contains("private const double StrategyStrip = Core.Sim.TopBarView.StripWidth;")
                    && Source("Strategy", "StrategyViewModel.cs").Contains("StripWidth = Core.Sim.TopBarView.StripWidth"), "the strip's width one figure");
    }

    // (Rework O6) The INTELLIGENCE window: a game window of its own (the strip's Intelligence button opens
    // and closes it, the old panel and its model gone), sized to the host, four tabs; every binding a public member of its models; the game's
    // theme keys and the mod's orange for chosen, no glyph the font may lack, nothing technical shown; its rows synced in place (RowSync, never
    // cleared) and only on the revision counters (Refresh returns at once otherwise); the reports' list virtualised; the selected report on the
    // game's paper (Kit/PaperArt); the flyout's INTEL row of six switches, persisted, the satellite one the Options' card's too.
    public static void TheIntelWindowIsWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        string Between(string code, string from, string to)
        {
            int start = code.IndexOf(from), end = start < 0 ? -1 : code.IndexOf(to, start + from.Length);
            return start < 0 ? "" : end < 0 ? code.Substring(start) : code.Substring(start, end - start);
        }
        XDocument view = Load(Path.Combine("Intel", "IntelWindow.xaml"));
        string models = string.Join("\n", Directory.GetFiles(Path.Combine(UiRoot, "Intel"), "*.cs").Select(File.ReadAllText)) + Source("Kit", "ViewModel.cs");
        var bindings = view.Descendants().SelectMany(e => e.Attributes()).Where(a => !a.Value.Contains("RelativeSource"))
            .SelectMany(a => Regex.Matches(a.Value, @"\{Binding (\w+)").Select(m => m.Groups[1].Value)).Distinct().ToList();
        Assert.True(bindings.Count > 150, $"({bindings.Count} bindings)");
        foreach (string b in bindings)
            Assert.True(Regex.IsMatch(models, $@"public [\w<>\.\?, \[\]]+ {b}\s*(\{{|=>)"), $"IntelWindow.xaml: {b} isn't a public member of its models");
        Assert.True(Attr(view.Root, "Width") == "{Binding ViewWidth}" && Attr(view.Root, "Height") == "{Binding ViewHeight}"
                    && Attr(view.Root, "TextElement.Foreground") == "{DynamicResource Brush.Foreground.Highlight}", "sized to the host, the game's foreground");
        string text = view.ToString();
        Assert.True(!text.Contains("−") && !text.Contains("—") && !text.Contains("…") && !text.Contains("◆") && !text.Contains("▮") && !text.Contains("●"),
                    "no glyph the font may lack");
        Assert.True(!Regex.IsMatch(text, @"[A-Z]:\\|\.png|Explorer|MoverId|Wrong|Guess", RegexOptions.IgnoreCase), "nothing technical shown, no truth bound");
        foreach (string page in new[] { "ContactsVisibility", "ReportsVisibility", "SatellitesVisibility", "OrbatVisibility" })
            Assert.True(view.Descendants().Count(e => Attr(e, "Visibility") == $"{{Binding {page}}}") == 1, $"the page {page}");
        string vm = Source("Intel", "IntelWindowViewModel.cs");
        Assert.True(Regex.Matches(vm, @"new IntelChoice \{ Name = names\[i\]").Count == 1 && vm.Contains("\"CONTACTS\", \"REPORTS\", \"SATELLITES\", \"ORDER OF BATTLE\""), "four tabs");
        // Chosen orange, hover the game's red, the game's panels.
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "Choice" && e.ToString().Contains("#FFF0A030") && e.ToString().Contains("Brush.Button.BackgroundOver"))
                    && view.Descendants().Any(e => e.Name.LocalName == "Style" && Attr(e, "Key") == "Panel" && e.ToString().Contains("Brush.Window.BackgroundDark")), "the game's look, orange for chosen");
        // Refresh: the counters, or nothing.
        string refresh = Between(vm, "public override void Refresh()", "\n        private void Header(");
        string simulation = File.ReadAllText(Path.Combine(UiRoot, "..", "Core", "Sim", "CampaignSim.cs"));
        Assert.True(refresh.Contains("_sim.IntelRevision") && simulation.Contains("IntelRevision => GuestView ? GuestIntelRevision : Detection.Revision") &&
                    refresh.Contains("IntelReports?.Revision") && refresh.Contains("_sim.Satellites?.Revision")
                    && Regex.IsMatch(refresh, @"if \(!contacts && !reportsChanged && !passes && !_dirty\)\s*return;"), "Refresh returns unless a counter moved");
        // Rows synced in place, never cleared.
        foreach (var (file, lists) in new[] { ("IntelWindowViewModel.Contacts.cs", new[] { "Contacts", "Datums" }), ("IntelWindowViewModel.Reports.cs", new[] { "Reports" }),
                     ("IntelWindowViewModel.Satellites.cs", new[] { "Passes" }), ("IntelWindowViewModel.Orbat.cs", new[] { "Orbat", "EnemyBases" }) })
        {
            string code = Source("Intel", file);
            foreach (string list in lists)
                Assert.True(Regex.IsMatch(code, $@"RowSync\.Sync\(\s*{list}\b") && !code.Contains($"{list}.Clear()"), $"{file}: {list} synced in place");
        }
        // The long lists virtualised.
        foreach (string list in new[] { "Reports", "Contacts", "Passes" })
            Assert.True(view.Descendants().Any(e => e.Name.LocalName == "ItemsControl" && Attr(e, "ItemsSource") == $"{{Binding {list}}}" && Attr(e, "ItemsPanel") == "{StaticResource Virtual}"
                                                    && Attr(e, "Template") == "{StaticResource ScrollingList}"), $"{list}: virtualised");
        Assert.True(view.Descendants().Any(e => e.Name.LocalName == "VirtualizingStackPanel") && text.Contains("CanContentScroll=\"True\""), "a virtualising panel in a scrolling viewer");
        // The report's paper, the grade chips, the unverified look; the dossier in the service record's look.
        Assert.True(Source("Intel", "IntelWindowViewModel.Reports.cs").Contains("PaperArt.Picture()") && view.Descendants().Any(e => Attr(e, "ImageSource") == "{Binding PaperImage}")
                    && view.Descendants().Any(e => Attr(e, "Text") == "NAVAL MESSAGE"), "the naval message on the game's paper");
        Assert.True(view.Descendants().Any(e => Attr(e, "Text") == "UNVERIFIED" ) && view.Descendants().Any(e => Attr(e, "StrokeDashArray") == "{Binding EdgeDashes}"), "unverified: stamp and dashed edge");
        Assert.True(view.Descendants().Any(e => Attr(e, "Text") == "Record against us") && view.Descendants().Any(e => Attr(e, "Text") == "NO PHOTO")
                    && view.Descendants().Any(e => Attr(e, "Data") == "{Binding DossierBoardMarks}"), "the dossier: record, no photo, the drawn board");
        // A window, not a panel: opened by the strip's button; the old panel gone.
        string ui = Source("CampaignUI.cs");
        Assert.True(ui.Contains("WindowService.Show(IntelWindow, \"Intelligence\", \"IntelWindow.xaml\", _strategy.Intel, IntelLayout);") && ui.Contains("_strategy.ToggleIntel = ToggleIntel;"),
                    "the strip's Intelligence opens the window");
        Assert.True(!File.Exists(Path.Combine(UiRoot, "Strategy", "IntelViewModel.cs")) && !Strip().ToString().Contains("{Binding IntelVisibility}"), "the old panel gone");
        // The flyout's INTEL row: six switches, persisted, on by default; the satellite one the Options' card's.
        XElement popup = Strip().Descendants().Single(e => e.Name.LocalName == "Popup");
        Assert.True(popup.Descendants().Any(e => Attr(e, "Text") == "INTEL") && popup.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Drawing.IntelToggles}"), "the INTEL row");
        string layers = Source("Map", "IntelLayers.cs");
        foreach (string name in new[] { "Datums & cones", "ESM", "Report areas", "Satellite passes", "Reckoning arrows", "Horizon ring" })
            Assert.True(layers.Contains($"Toggle(\"{name}\""), $"the {name} switch");
        string options = File.ReadAllText(Path.Combine(UiRoot, "..", "Game", "Session", "ModOptions.cs"));
        // (The satellite passes off by default; the rest of the INTEL row on.)
        Assert.True(options.Contains("public bool ShowDatums = true, ShowEsm = true, ShowReportAreas = true, ShowReckoning = true, ShowHorizon = true;") && options.Contains("public bool ShowSatellites;"),
                    "the INTEL row on by default but the satellite passes, saved with the options");
        Assert.True(layers.Contains("ModOptions.Current.Save();") && Source("Strategy", "StrategyViewModel.cs").Contains("Drawing.IntelToggles = Map.IntelLayers.Make(null);"), "the switches saved");
        Assert.True(popup.Descendants().Any(e => Attr(e, "Text") == "LAYERS") && popup.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Drawing.LayerToggles}") && layers.Contains("Toggle(\"Weather\""), "the LAYERS row, with Weather");
        // (Switches no longer put on the same line; two lists) A switch a line: neither list
        // is given a horizontal panel, and the Day and night switch is among the layers.
        Assert.True(popup.Descendants().Where(e => Attr(e, "ItemsSource") == "{Binding Drawing.LayerToggles}" || Attr(e, "ItemsSource") == "{Binding Drawing.IntelToggles}").All(e => !e.Elements().Any())
                    && layers.Contains("Toggle(DayNight,") && layers.Contains("GlobeSun.Show(v);") && options.Contains("public bool ShowDayNight;"),
                    "LAYERS and INTEL as two lists, a switch a line; Day and night among the layers, off by default");
        // Day and night before Weather; the palette made with GlobeSun's setting after the option is read; off is the
        // game's Light theme; the switch hidden on the black map of a globe that could not be made (package 5).
        string globeMap = Source("Map", "GlobeMap.cs"), globeSun = Source("Map", "GlobeSun.cs");
        int show = globeMap.IndexOf("GlobeSun.Show(Game.Session.ModOptions.Current.ShowDayNight);", System.StringComparison.Ordinal);
        Assert.True(layers.IndexOf("Toggle(DayNight,", System.StringComparison.Ordinal) < layers.IndexOf("Toggle(\"Weather\"", System.StringComparison.Ordinal)
                    && show > 0 && show < globeMap.IndexOf("new MapPalette(GlobeSun.Setting, GlobeSun.Clock, GlobeSun.NeverDark)", System.StringComparison.Ordinal)
                    && globeSun.Contains("ThemeMode wanted = dayAndNight ? ThemeMode.Auto : ThemeMode.Light;")
                    && ui.Contains("dayNightSwitch.Visibility = GlobeMap.Black ? Visibility.Collapsed : Visibility.Visible;"),
                    "Day and night: before Weather, read before the palette is made, off = the Light theme, hidden on the black map");
        Assert.True(ui.Contains("_datums.ShowEsm = intelOptions.ShowEsm;") && ui.Contains("!intelOptions.ShowReckoning") && ui.Contains("!Game.Session.ModOptions.Current.ShowHorizon")
                    && Source("Map", "DatumLayer.cs").Contains("if (!Shows(datum.DatumOf))"), "each switch hides only its own drawings");
        // ((Globe map, package 5: the globe is a total conversion, no more old map) No switch, layer or test-menu
        // chip reads the flat map's state any more: nothing hidden "on the globe" behind a switch that cannot act there, no chip marked flat.
        // (The UI and Game layers: Core/Sim/Fronts/LandBorders.cs keeps its old comment, its text hashed into the baked land files.)
        // ((The lat/long marks were missing from the map limits) Core/Geo/TheatreEdge back for the globe's figures
        // (Map/EdgeFigures): no longer in the list.)
        foreach (string file in Directory.GetFiles(UiRoot, "*.cs", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(Path.Combine(UiRoot, "..", "Game"), "*.cs", SearchOption.AllDirectories)))
        {
            string code = File.ReadAllText(file);
            foreach (string gone in new[] { "HidesFlat", "GlobeMap.Failed", "BakedLine.Off", "BakedLine.Baked", "LaneRaster", "FrontRaster", "MapTilesPatch", "TheatreSheet", "flat: true",
                         "EdgeLayer", "MapTileCache", "FewerMapFiles", "HideFrontLineChosen", "StraightAlpha", "GlobeLines.OnGlobe", "IsobarNumbersOnGlobe" })
                Assert.True(!code.Contains(gone), $"{Path.GetFileName(file)}: still names {gone}");
        }
        Assert.True(!Regex.IsMatch(globeMap, @"\bFailed\b") && !Regex.IsMatch(Source("Map", "BakedLine.cs"), @"public static bool (Off|Baked)\b"),
                    "no Failed on GlobeMap, no Off or Baked on BakedLine");
        string cheats = Source("Cheats", "CheatsViewModel.cs"), perf = Source("Map", "MapPerf.cs");
        Assert.True(!cheats.Contains("(globe)") && Regex.IsMatch(cheats, @"private ExerciseChoice Hide\(string what, string detail, Func<bool> hidden, Action<bool> set\)")
                    && perf.Contains("public static bool HideFrontLine, HideCounters, HideCities;") && perf.Contains("public static bool HideBorders, HideLandTint;"),
                    "the test menu's perf chips each a plain switch of its own drawings");
        // (A pass row selects, its Show centres; the timeline's ticks observable; the reports' unread marks, Mark all
        // read and the strip's badge; one tab per enemy side; the dossier's superior and status, its cards two a row when narrow; Options and the
        // window never stacked.)
        string satellites = Source("Intel", "IntelWindowViewModel.Satellites.cs");
        Assert.True(satellites.Contains("public ObservableCollection<TimelineTick> TimelineTicks") && satellites.Contains("row.ShowCommand = Command(\"INTEL: show a pass\", () => ShowOnMap(row.Label));")
                    && !Between(satellites, "row.SelectCommand = Command(", "});").Contains("ShowOnMap"), "a pass row selects, its Show centres");
        Assert.True(view.Descendants().Any(e => Attr(e, "Command") == "{Binding MarkAllReadCommand}") && view.Descendants().Any(e => Attr(e, "Visibility") == "{Binding UnreadVisibility}")
                    && Strip().Descendants().Any(e => Attr(e, "Visibility") == "{Binding IntelUnreadVisibility}"), "unread marks, Mark all read, the strip's badge");
        Assert.True(view.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding OrbatSides}") && view.Descendants().Any(e => Attr(e, "Command") == "{Binding NextSideCommand}"), "one tab per enemy side");
        Assert.True(view.Descendants().Any(e => Attr(e, "Text") == "{Binding DossierUnder}") && view.Descendants().Any(e => Attr(e, "Text") == "{Binding DossierStatusLine}")
                    && view.Descendants().Any(e => e.Name.LocalName == "UniformGrid" && Attr(e, "Columns") == "{Binding TraitColumns}"), "the dossier's superior, status, narrow cards");
        Assert.True(Between(ui, "private void ToggleOptions()", "\n        }\n").Contains("WindowService.Close(IntelWindow);"), "Options put the INTEL window away");
    }

    // ((Rework Q1.0, the Q rules) The strip panels' shared frame: each of the seven windows and the Fleet's docked part parses as
    // the game reads it (its includes put in), takes the shared styles and the shared header, binds its body to Body; every StaticResource in
    // them resolves (the shared styles, or the window's own); the frame's bindings are public members of their models (Noesis fails silently);
    // every panel's view model owns its header; the strip opens each as a full window, one at a time, beside the strip, and a Show puts it away.
    public static void TheStripWindowsShareTheFrame()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        string Between(string code, string from, string to)
        {
            int start = code.IndexOf(from), end = start < 0 ? -1 : code.IndexOf(to, start + from.Length);
            return start < 0 ? "" : end < 0 ? code.Substring(start) : code.Substring(start, end - start);
        }
        string[] Keys(XElement root) => root.DescendantsAndSelf().Select(e => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value).Where(k => k != null).ToArray();
        string[] Used(XElement root) => Regex.Matches(root.ToString(), @"\{StaticResource ([\w.]+)\}").Select(m => m.Groups[1].Value).Distinct().ToArray();
        string[] Bound(XElement root) => Regex.Matches(root.ToString(), @"\{Binding (\w+)").Select(m => m.Groups[1].Value).Distinct().ToArray();
        System.Collections.Generic.HashSet<string> Members(string code) =>
            new System.Collections.Generic.HashSet<string>(Regex.Matches(code, @"public [\w<>.,\[\] ]+? (\w+)\s*(\{|=>)").Select(m => m.Groups[1].Value));

        XDocument styles = Load(Path.Combine("Kit", "StripStyles.xaml"));
        string[] shared = Keys(styles.Root);
        Assert.True(styles.Root.Name.LocalName == "ResourceDictionary", "the shared styles a resource dictionary, put in whole");
        foreach (string key in new[] { "Brush.Ours", "Brush.Theirs", "Brush.Chosen", "Brush.RowRule", "Section", "CardTitle", "Body", "Secondary", "Head", "Cell", "Number", "Figure",
                     "FigureLarge", "FigureHuge", "GameButton", "TableButton", "MainButton", "Tab", "Segment", "TabRow", "TabHeader", "SegmentItem", "SortHead", "TableRow",
                     "RowLine", "Card", "Panel", "ColumnScroll", "KpiBox", "Info" })
            Assert.True(shared.Contains(key), $"the shared {key}");
        Assert.True(styles.Descendants().Any(e => Attr(e, "Key") == "Brush.Ours" && Attr(e, "Color") == "#FF277DCD")
                    && styles.Descendants().Any(e => Attr(e, "Key") == "Brush.Theirs" && Attr(e, "Color") == "#FFD35B55"), "ours #277dcd, theirs #d35b55");
        Assert.True(Used(styles.Root).All(shared.Contains), "the shared styles resolve among themselves");
        // (The orange by its key only; a row's hover grey; the KPI boxes on the window's background, ruled apart.)
        string stylesText = Source("Kit", "StripStyles.xaml"), headerText = Source("Kit", "StripHeader.xaml");
        Assert.True(Regex.Matches(stylesText, "F0A030").Count == 2 && !headerText.Contains("F0A030"), "the orange as Brush.Chosen everywhere");
        XElement row = styles.Descendants().Single(e => Attr(e, "Key") == "TableRow");
        Assert.True(row.Descendants().Any(e => Attr(e, "Name") == "Hover" && Attr(e, "Background") == "{DynamicResource Brush.Item.BackgroundOver}")
                    && row.Descendants().Any(e => e.Name.LocalName == "Trigger" && Attr(e, "Property") == "IsMouseOver")
                    && Source("Kit", "GameTheme.cs").Contains("[\"Brush.Item.BackgroundOver\"] = ButtonGrey"), "a table row's hover grey");
        Assert.True(!headerText.Contains("BackgroundDark") && styles.Descendants().Single(e => Attr(e, "Key") == "KpiBox").Descendants()
                        .Any(e => Attr(e, "BorderBrush") == "{StaticResource Brush.KpiRule}" && Attr(e, "BorderThickness") == "1,0,0,0")
                    && styles.Descendants().Any(e => Attr(e, "Key") == "Brush.KpiRule" && Attr(e, "Color") == "#FF3F4147"), "the KPI boxes' rule");

        // The windows and the Fleet's part: the frame put in, every resource resolved, the body bound to Body.
        foreach (string file in StripWindows.Select(w => w.File).Concat(new[] { "FleetPanel.xaml" }))
        {
            string text = Source("Strategy", "Panels", file);
            XDocument view = Load(Path.Combine("Strategy", "Panels", file));
            Assert.True(text.Contains("<!-- include: StripStyles.xaml") && text.Contains("<!-- include: StripHeader.xaml"), $"{file}: the shared styles and header");
            string[] defined = Keys(view.Root);
            string[] missing = Used(view.Root).Where(k => !defined.Contains(k)).ToArray();
            Assert.True(missing.Length == 0, $"{file}: resources not found: {string.Join(", ", missing)}");
            Assert.True(!Regex.IsMatch(text, "#FF4A90E2|#FFE24A4A|#FF6CB4F4|#FFE84A40"), $"{file}: the old blues and reds gone (Brush.Ours, Brush.Theirs)");
            if (file == "FleetPanel.xaml")
                continue;
            Assert.True(Attr(view.Root, "Width") == "{Binding ViewWidth}" && Attr(view.Root, "Height") == "{Binding ViewHeight}", $"{file}: sized by its window's model");
            Assert.True(view.Descendants().Count(e => Attr(e, "DataContext") == "{Binding Body}") == 1, $"{file}: one body, bound to Body");
            Assert.True(view.Descendants().Count(e => Attr(e, "DataContext") == "{Binding Header}") == 1, $"{file}: one header");
        }

        // The frame's bindings: the header's (PanelHeader), its KPI boxes (Kpi), its tabs (PanelTab), the switches (SwitchChoice), the window's.
        string kit = Source("Kit", "PanelHeader.cs"), tabs = Source("Kit", "Tabs.cs"), window = Source("Strategy", "StripWindowViewModel.cs");
        string Part(string from, string to) => kit.Substring(kit.IndexOf(from), kit.IndexOf(to) - kit.IndexOf(from));
        var header = Members(Part("public sealed class PanelHeader", "public sealed class Kpi"));
        var kpi = Members(Part("public sealed class Kpi", "public sealed class SwitchChoice"));
        var choice = Members(Part("public sealed class SwitchChoice", "public interface IStripPanel"));
        XElement headerView = XDocument.Parse(Source("Kit", "StripHeader.xaml")).Root;
        Assert.True(Bound(headerView).Where(b => b != "Header").All(header.Contains), $"the header's bindings: {string.Join(", ", Bound(headerView).Where(b => b != "Header" && !header.Contains(b)))}");
        XElement Template(string key) => styles.Descendants().Single(e => Attr(e, "Key") == key);
        Assert.True(Bound(Template("KpiBox")).All(kpi.Contains), $"the KPI box's bindings: {string.Join(", ", Bound(Template("KpiBox")).Where(b => !kpi.Contains(b)))}");
        Assert.True(Bound(Template("SegmentItem")).All(choice.Contains), "the segments' bindings");
        var tab = Members(tabs);
        Assert.True(Bound(Template("TabRow")).All(tab.Contains) && Bound(Template("Tab")).All(tab.Contains), $"the tabs' bindings: {string.Join(", ", Bound(Template("TabRow")).Where(b => !tab.Contains(b)))}");
        var frame = Members(window);
        Assert.True(new[] { "ViewWidth", "ViewHeight", "Body", "Header" }.All(frame.Contains) && window.Contains("public const double MostWidth = UI.Intel.IntelWindowViewModel.MostWidth, MostHeight = UI.Intel.IntelWindowViewModel.MostHeight")
                    && !window.Contains("1856"), "the window's model: INTEL's size, its body and header");

        // Every panel's view model owns its header (title, the strip's glyph, its context line; its tabs where it has them).
        foreach (var (model, title, glyph) in new[] { ("MessagesViewModel.cs", "Messages", "Bell"), ("AdmiraltyViewModel.cs", "Admiralty", "Orders"), ("VictoryPanelViewModel.cs", "Victory", "Cup"),
                     ("FrontsViewModel.cs", "Fronts", "Front"), ("ConvoysViewModel.cs", "Logistics", "Crate"), ("ProcurementViewModel.cs", "Shipyard", "Factory"),
                     ("EconomyViewModel.cs", "Economy", "Chart"), ("FleetViewModel.cs", "Fleet", "Ship") })
        {
            string code = Source("Strategy", model);
            Assert.True(code.Contains("IStripPanel") && Regex.IsMatch(code, $@"PanelHeader\(""{title}"", (UI\.Kit\.)?StripGlyphs\.{glyph}\b"), $"{model}: its header");
        }
        Assert.True(Source("Strategy", "ProcurementViewModel.cs").Contains("public TabStrip Tabs { get; }") && !Source("Strategy", "ProcurementViewModel.cs").Contains("ShipsTabCommand"),
                    "the Shipyard's hand-made tabs a TabStrip in the header");

        // The strip: the seven panels' windows, one at a time beside the strip; the Fleet docked at full height; a Show puts a window away.
        string strategy = Source("Strategy", "StrategyViewModel.cs"), ui = Source("CampaignUI.cs");
        foreach (var w in StripWindows)
            Assert.True(strategy.Contains($"\"{w.File}\""), $"{w.File} opened by its panel");
        Assert.True(strategy.Contains("internal static bool Windowed(string panel) => panel != null && panel != FleetPanel && panel != GuidePanel;")
                    && strategy.Contains("Action<Core.Geo.GeoPoint> centerAway = p => { PutAway(); center(p); };")
                    // (The X's check the switch's own (StripPanels, its order tested in StripPanelsTests).)
                    && strategy.Contains("if (_panels.WindowLost())") && strategy.Contains("_panels.Switch(panel, () =>")
                    && strategy.Contains("}, Refresh, open => PanelOpened?.Invoke(open));"), "windowed panels, Show puts away, the X lets go");
        // ((Q4.4) "\n" alone ends the method only in a file with LF ends: the whole text from the method on would pass it by chance.)
        Assert.True(Regex.IsMatch(ui, @"internal void OpenReport\(BattleReport report\).*?\r?\n        \}\r?\n", RegexOptions.Singleline) && Regex.Match(ui, @"internal void OpenReport\(BattleReport report\).*?\r?\n        \}\r?\n", RegexOptions.Singleline).Value.Contains("PutFullWindowsAway();")
                    && Regex.Match(ui, @"private void PutFullWindowsAway\(\).*?\r?\n        \}\r?\n", RegexOptions.Singleline).Value.Contains("_strategy.SetPanel(null);"), "a battle report puts the Victory window away");
        string sync = Between(ui, "private void SyncStripWindow()", "\n        }\n");
        Assert.True(sync.Contains("WindowService.Close(StripWindow);") && sync.Contains("WindowService.Close(OptionsWindow);") && sync.Contains("WindowService.Close(IntelWindow);")
                    && sync.Contains("WindowService.Show(StripWindow, wanted.Title, wanted.View, wanted, StripLayout);") && sync.Contains("new UI.Strategy.OrganigramPan(")
                    && ui.Contains("CenterLeftGap = (float)Core.Sim.TopBarView.StripWidth") && ui.Contains(": _strategy.IsDocked ? StrategyPanelEdge"),
                    "one strip window at a time, beside the strip, the organigram's mouse on its view");
        Assert.True(Between(ui, "private void ToggleOptions()", "\n        }\n").Contains("_strategy.SetPanel(null);"), "the Options put a strip window away");
        XDocument bar = Load(Path.Combine("Strategy", "StrategyBar.xaml"));
        Assert.True(Source("Strategy", "StrategyBar.xaml").Contains("<!-- include: FleetPanel.xaml") && bar.Descendants().Any(e => Attr(e, "Name") == "FleetScroll")
                    && bar.Descendants().Any(e => Attr(e, "VerticalAlignment") == "{Binding PanelAlignment}") && strategy.Contains("_panel == FleetPanel ? VerticalAlignment.Stretch"),
                    "the Fleet docked at full height, in its own scroll");
        Assert.True(!bar.Descendants().Any(e => new[] { "{Binding Economy}", "{Binding Messages}", "{Binding Admiralty}", "{Binding Victory}", "{Binding Convoys}", "{Binding Fronts}", "{Binding Procurement}" }
                        .Contains(Attr(e, "DataContext"))), "no panel body left in the strip but the Fleet's and the Guide's");
    }

    // ((Rework P7, package U, screens S1-S7) The warnings' and the enemy beachhead's screens wired:
    // the REPORTS card's red WARNING tag and the "Warnings" tick; the Messages window's "Read the report" for a warning;
    // the away report's Intelligence section; the deploy panel's foot line for the battle for his port; the map's enemy beachhead layer attached,
    // refreshed on the throttled tick and its click opening Fronts on its row; the Fronts window's enemy rows (THE ENEMY first, the threat, the
    // cut line) and their detail (ASHORE, WHAT WE HAVE NEAR IT). Each new control leaves the keyboard to the map.
    public static void TheWarningScreensAreWired()
    {
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { UiRoot }.Concat(path).ToArray()));
        XDocument intel = Load(Path.Combine("Intel", "IntelWindow.xaml"));
        Assert.True(intel.Descendants().Any(e => e.Name.LocalName == "Border" && Attr(e, "Visibility") == "{Binding WarningVisibility}" && e.Descendants().Any(t => Attr(t, "Text") == "WARNING")),
                    "the card's WARNING tag");
        Assert.True(Source("Intel", "IntelWindowViewModel.Reports.cs").Contains("Name = \"Warnings\", Warnings = true"), "the Warnings tick");
        string messages = Source("Strategy", "MessagesViewModel.cs");
        Assert.True(messages.Contains("\"Read the report\"") && messages.Contains("OpenIntelReport?.Invoke(message.IntelReport)") && Source("CampaignUI.cs").Contains("_strategy.Messages.OpenIntelReport = OpenIntelReport;"),
                    "Read the report opens it in REPORTS");
        XDocument away = Load(Path.Combine("Report", "AwayReport.xaml"));
        Assert.True(new[] { "{Binding IntelTitle}", "{Binding IntelRows}", "{Binding IntelMore}", "{Binding IntelVisibility}" }.All(b => away.Descendants().SelectMany(e => e.Attributes()).Any(a => a.Value == b)),
                    "the away report's Intelligence section");
        Assert.True(Source("Contact", "DeploymentViewModel.cs").Contains("ContactBriefing.HoldPortLine(state, engagement)"), "the deploy panel's foot line");
        string ui = Source("CampaignUI.cs");
        Assert.True(ui.Contains("new EnemyBeachLayer(sim, OpenFrontsRow)") && ui.Contains("_enemyBeaches.Attach") && ui.Contains("_enemyBeaches.Refresh") && ui.Contains("_enemyBeaches.Detach")
                    && ui.Contains("_strategy.Fronts.SelectRow(key);"), "the map's enemy beachheads");
        string layer = Source("Map", "EnemyBeachLayer.cs");
        Assert.True(layer.Contains("EnemyBeachheads.Marks(") && !layer.Contains("CompositionTarget") && !layer.Contains("Rendering +="), "drawn on change, nothing per frame");
        XDocument fronts = Load(Path.Combine("Strategy", "Panels", "FrontsWindow.xaml"));
        var values = fronts.Descendants().SelectMany(e => e.Attributes()).Select(a => a.Value).ToList();
        Assert.True(new[] { "{Binding EnemyFirstVisibility}", "{Binding EnemyLastVisibility}", "{Binding EnemyThreat}", "{Binding CutLine}", "{Binding Ashore}", "{Binding Near}", "{Binding OursVisibility}" }
                        .All(values.Contains) && values.Contains("ASHORE") && values.Contains("WHAT WE HAVE NEAR IT"), "the Fronts window's enemy beachhead");
        foreach (XDocument doc in new[] { intel, fronts })
            Assert.True(doc.Descendants().Where(e => new[] { "Button", "CheckBox" }.Contains(e.Name.LocalName)).All(e => Attr(e, "Focusable") == "False"), "not focusable");
    }
}
