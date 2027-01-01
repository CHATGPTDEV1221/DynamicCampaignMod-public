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
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q3.2, the rule for every Q item) The real battle report view model on the game's Noesis, over reports the sim itself
// made: an auto-resolved battle with its BattleLog (ContactDefaults, as the contact screen's Auto-resolve), an air strike on a base
// (Missions.StrikeBase), a played battle (Battles.Apply, no log), and an older save's report (none of the new fields). Each opened, every tab and
// button through its command, closed and reopened; held-clock inputs with exact texts: a second report arriving while one is open ("CONTINUE (1
// more)"), a reopened one (CLOSE), the placeholders, the war-will figures, a damaged row; idle ticks rebuild and allocate nothing; no exception and
// nothing logged (Noesis's too). The window parsed and laid out at 1100 x 560, 1824 x 900 and in the viewer's report host, every tab; every binding
// typed against its model, the shared styles included.
internal static class BattleReportViewModelTests
{
    private sealed class Pictures : IFleetPictures, IPaperPictures
    {
        private ImageSource _image = new BitmapImage();
        public bool Symbols = true;
        // (A picture of real pixels, 192 x 76 as the game's profiles' shape, in place of the empty one.)
        public void RealPictures() => _image = BitmapSource.Create(192, 76, 96, 96, new byte[192 * 76 * 4], 192 * 4, BitmapSource.Format.BGRA8);
        public int Lookups;
        public readonly List<string> Opened = new List<string>();

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("DD", "Destroyer", "Test");
        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return _image;
        }
        public ImageSource Flag(string nation)
        {
            Lookups++;
            return _image;
        }
        public bool HasReference(string unitIni) => true;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
        public ImageSource Paper() => null;
        public ImageSource Emblem(string navyId) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => null;
        public object KindIcon(char kind, bool ours)
        {
            Lookups++;
            return Symbols ? (object)$"{kind}" : null;
        }
    }

    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Two groups about to meet in open water (as FastForwardTests), new rules on; the contact made.
    private static (CampaignSim Sim, Engagement Contact) AContact(bool fog = false)
    {
        CampaignSim sim = fog ? TestWorld.NewSim(campaign => campaign.fogOfWar = true) : TestWorld.NewSim();
        sim.State.NewRules = true;
        sim.Advance(sim.State.Now.AddHours(6));
        sim.State.PendingEngagement = null;
        TaskForce frunze = Group(sim, "Frunze Group");
        frunze.Position = OpenSea;
        frunze.Route.Clear();
        sim.AI.Memory("red").Tasks.RemoveAll(t => t.MoverId == frunze.Id);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce group = Group(sim, "Escort Flotilla 3");
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        // (Under the fog a contact needs them to be seen: closer in, a few minutes.)
        group.Position = GeoPoint.Offset(frunze.Position, fog ? 30 : 150, 90);
        for (int step = 0; step < 36 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(fog ? 5 : 1));
        Assert.True(sim.State.PendingEngagement != null, "(the contact made)");
        return (sim, sim.State.PendingEngagement);
    }

    private static BattleReport Resolved(CampaignSim sim, Engagement contact)
    {
        BattlePlan plan = ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact));
        ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
        return sim.State.Reports.Last(r => r.EngagementId == contact.Id);
    }

    // A battle played to its end: one ship each sunk, no log.
    private static (CampaignSim Sim, BattleReport Report, BattlePlan Plan) Played(bool fog = false)
    {
        var (sim, contact) = AContact(fog);
        BattlePlan plan = ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact));
        BattleUnit ours = plan.Units.First(u => u.SideId == contact.PlayerSideId && u.Kind == BattleUnitKind.Ship);
        BattleUnit theirs = plan.Units.First(u => u.SideId == contact.EnemySideId && u.Kind == BattleUnitKind.Ship);
        sim.Battles.Apply(plan, new HashSet<string> { ours.Tag, theirs.Tag }, 1.5);
        return (sim, sim.State.Reports.Last(r => r.EngagementId == contact.Id), plan);
    }

    // ((1.0.1, the squadron rule for every side) `spent`: ids spent before the strike's flight, whose rolls go by its id.)
    private static CampaignSim Strike(int spent = 0)
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_hy-1_launcher" };
                campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
                campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63", "pla_aaa_type65", "pla_apc_type63" };
            });
            sim.State.NewRules = true;
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base("longtian")))
            {
                sim.State.StockOf(b.id).Clear();
                sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
            }
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            wing.BaseId = "kadena";
            for (int i = 0; i < spent; i++)
                sim.State.NextId();
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = "Buff 1", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g", LoadoutName = "StrikeHeavy",
                Position = GeoPoint.Offset(sim.State.Position(longtian), 90, 3), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
            };
            foreach (Airframe a in wing.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(4))
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Weapons["bomb"] = 12 * flight.Airframes.Count;
            sim.State.Flights.Add(flight);
            Assert.True(sim.Missions.StrikeBase(flight, longtian) == null, "(strike ordered)");
            return sim;
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // As an older save's report reads: none of Q3.2's fields.
    private static void Old(BattleReport report)
    {
        foreach (SideResult side in report.Sides.Values)
        {
            side.LostUnits = side.LostNations = null;
            side.LostValues = null;
        }
        if (report.Log != null)
            report.Log.Files = null;
    }

    private static readonly (double Width, double Height) Window = (1824, 900);

    private static BattleReportViewModel Open(CampaignSim sim, Pictures pictures, BattleReport report, Action close = null, bool reopened = false) =>
        new BattleReportViewModel(sim, pictures, pictures, report, reopened ? null : () => BattleReportViewModel.Unseen(sim.State), close ?? (() => { }), () => Window);

    private static void Idle(BattleReportViewModel model, Pictures pictures, string when)
    {
        model.Refresh();
        model.Refresh();
        int lookups = pictures.Lookups;
        var (losses, kills, tabs) = (model.OurLosses, model.Kills, model.Tabs);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups && ReferenceEquals(losses, model.OurLosses) && ReferenceEquals(kills, model.Kills) && ReferenceEquals(tabs, model.Tabs),
                    $"{when}: idle ticks rebuilt or looked up");
    }

    // Every tab and button of an open report through its command.
    private static void Walk(BattleReportViewModel model, string when)
    {
        foreach (var tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Assert.True(tab.Visibility == Visibility.Visible && model.Tabs.Items.Count(t => t.Visibility == Visibility.Visible) == 1, $"{when}: tab {tab.Name}");
        }
        foreach (var command in new[] { model.DetailCommand, model.EwRadarsCommand })
        {
            command.Execute(null);
            command.Execute(null);
        }
        model.Tabs.Items[0].Command.Execute(null);
        NothingLogged(when);
    }

    // ---- ((Rework G) Career: a PROMOTION tile, no renown; Theatre Commander as it was ----

    private static void Decorate(CampaignSim sim, int battle, string name, string kind, int points) =>
        sim.State.Service.Awards.Add(new Award { Id = sim.State.Service.NextAwardId++, Name = name, Kind = kind, Points = points, At = sim.State.Now, Battle = battle });

    private static void Tile(BattleReportViewModel model, string value, string sub, string tip, string when) =>
        Assert.True(model.Header[1].Key == "PROMOTION" && model.Header[1].Value == value && model.Header[1].Sub == sub && model.Header[1].Tip == tip,
                    $"{when}: {model.Header[1].Key} {model.Header[1].Value} / {model.Header[1].Sub} / {model.Header[1].Tip}");

    private static bool Renown(string text) => text.IndexOf("renown", StringComparison.OrdinalIgnoreCase) >= 0;

    private const string NoAwardTip = "This battle brought no award.";

    public static void ACareerReportsPromotionTileIsThisBattlesAwards()
    {
        var (sim, report, _) = Played();
        sim.State.Mode = CampaignMode.Career;
        sim.State.Service.Awards.Clear();
        var pictures = new Pictures();
        int battle = report.EngagementId;
        Assert.True(battle != 0, "(a real engagement)");
        BattleReportViewModel Model() => Open(sim, pictures, report);

        Tile(Model(), "+0", "no award", NoAwardTip, "none");
        // Another battle's award and one of no battle (a service ribbon's 0) are not this battle's.
        Decorate(sim, battle + 1, "Navy Cross", AwardBook.Personal, 30);
        Decorate(sim, 0, "Sea Service Ribbon", AwardBook.Service, 5);
        Tile(Model(), "+0", "no award", NoAwardTip, "only others'");

        const string Head = "What this battle's awards brought towards your next rank: ";
        Decorate(sim, battle, "Bronze Star", AwardBook.Personal, 12);
        Tile(Model(), "+12", "Bronze Star", Head + "Bronze Star +12.", "one");
        Decorate(sim, battle, "Meritorious Unit Commendation", AwardBook.Unit, 5);
        Tile(Model(), "+17", "Bronze Star, unit citation", Head + "Bronze Star +12; Meritorious Unit Commendation +5.", "two awards");
        Decorate(sim, battle, "Combat Action Ribbon", AwardBook.Personal, 3);
        Tile(Model(), "+20", "Bronze Star, +2 more", Head + "Bronze Star +12; Meritorious Unit Commendation +5; Combat Action Ribbon +3.", "three");

        // The book's real name loses " Medal" only beside "unit citation", so the box holds both halves.
        sim.State.Service.Awards.Clear();
        Decorate(sim, battle, "Bronze Star Medal", AwardBook.Personal, 12);
        Tile(Model(), "+12", "Bronze Star Medal", Head + "Bronze Star Medal +12.", "the real name alone");
        Decorate(sim, battle, "Meritorious Unit Commendation", AwardBook.Unit, 5);
        Tile(Model(), "+17", "Bronze Star, unit citation", Head + "Bronze Star Medal +12; Meritorious Unit Commendation +5.", "the real name with a unit award");

        // The highest first whatever the order they were given in; two whose second is no unit award.
        sim.State.Service.Awards.Clear();
        Decorate(sim, battle, "Combat Action Ribbon", AwardBook.Personal, 3);
        Decorate(sim, battle, "Commendation", AwardBook.Personal, 8);
        Tile(Model(), "+11", "Commendation, +1 more", Head + "Commendation +8; Combat Action Ribbon +3.", "second no unit award");
        sim.State.Service.Awards.Clear();
        Decorate(sim, battle, "Navy Unit Commendation", AwardBook.Unit, 10);
        Decorate(sim, battle, "Silver Star", AwardBook.Personal, 20);
        Tile(Model(), "+30", "Silver Star, unit citation", Head + "Silver Star +20; Navy Unit Commendation +10.", "given unit first");

        // No engagement matches nothing, not even awards of no battle; no record at all.
        report.EngagementId = 0;
        Tile(Model(), "+0", "no award", NoAwardTip, "report of no engagement");
        report.EngagementId = battle;
        ServiceRecord record = sim.State.Service;
        sim.State.Service = null;
        Tile(Model(), "+0", "no award", NoAwardTip, "no service record");
        sim.State.Service = record;

        BattleReportViewModel model = Model();
        Assert.True(Enumerable.Range(0, PanelHeader.MostKpis).All(i => model.Header[i].Key != "RENOWN") && model.Header[0].Key == "POINTS" && model.Header[2].Key == "WAR WILL",
                    string.Join(", ", model.Header.Kpis.Select(k => k.Key)));
        Assert.True(!Renown(model.EarnedTip) && model.EarnedTip.Contains("for a victory. Merchants") && model.EarnedTip.Contains(" h before. War will:"), model.EarnedTip);
        // Where war will is off, the foot and the (i) as clean sentences.
        sim.State.NewRules = false;
        BattleReportViewModel classic = Model();
        Assert.True(classic.Effects == $"+{report.Player.Points} points" && classic.Header[2].Key.Length == 0, classic.Effects);
        Assert.True(!Renown(classic.EarnedTip) && classic.EarnedTip.EndsWith(" h before."), classic.EarnedTip);
        NothingLogged("the PROMOTION tile");
    }

    public static void ATheatreCommanderReportKeepsItsRenown()
    {
        var (sim, report, _) = Played();
        var pictures = new Pictures();
        Assert.True(!Career.On(sim.State), "(Theatre Commander)");
        Decorate(sim, report.EngagementId, "Bronze Star", AwardBook.Personal, 12);
        BattleReportViewModel model = Open(sim, pictures, report);
        Kpi tile = model.Header[1];
        Assert.True(tile.Key == "RENOWN" && tile.Value == $"+{report.Player.Renown}" && tile.Sub == "towards the next rank" && tile.Tip == "The renown this battle earned us, towards the next rank",
                    $"{tile.Key} {tile.Value} / {tile.Sub}");
        Assert.True(model.EarnedTip == $"Value: what the units were worth (a carrier far more than a frigate). Points to spend: {Scoring.PointShare * Scoring.PlayerBattleShare:P0} of the enemy value destroyed, "
                    + $"+{Scoring.BattlePoints(0, victory: true, player: true)} for a victory. Renown (towards your next rank): {Scoring.RenownShare:P0} of the enemy value destroyed "
                    + $"(our own losses take none away), +{Scoring.VictoryRenown} for a victory. Merchants (and an enemy convoy's escort) count {Scoring.MerchantShare:P0}, halved again "
                    + $"for each other convoy hit in the {Scoring.ConvoyRewardHours:0} h before; an enemy patrol shot down again at the same station within "
                    + $"{Scoring.CapRewardHours:0} h earns {Scoring.CapRewardShare:P0} of the renown."
                    + " War will: each side's losses in it (carriers and capital ships, other warships, aircraft by the ten, a convoy that lost half its ships) take from its meter.", model.EarnedTip);
        sim.State.NewRules = false;
        Assert.True(Open(sim, pictures, report).Effects == $"+{report.Player.Points} points · +{report.Player.Renown} renown", "the foot where war will is off");
        NothingLogged("Theatre Commander's report");
    }

    // The real order of events: Battles.Apply keeps the report and gives its awards, played or auto-resolved, so the tile has them whenever a report opens, and later again.
    public static void ACareerBattlesOwnAwardsAreOnItsReport()
    {
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = pacific.fleets;
            c.sectors = pacific.sectors;
            c.ranks = pacific.ranks;
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && t.Name != "East Sea Fleet Destroyer Flotilla");
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(pacific);
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, CampaignMode.Career, "US", "James Harlan", "surface");
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.NodeOf(Group(sim, "DESRON 15").Id), tell: false) == null, "(his post)");

        BattleReport Fight(bool autoResolved)
        {
            TaskForce ours = Group(sim, "DESRON 15"), enemy = Group(sim, "East Sea Fleet Destroyer Flotilla");
            foreach (TaskForce group in new[] { ours, enemy })
                if (!group.AtSea)
                    sim.Orders.Sortie(group);
            ours.Position = new GeoPoint(30.0, 132.0);
            ours.Route.Clear();
            enemy.Position = GeoPoint.Offset(ours.Position, 90, 40);
            var engagement = new Engagement { Id = sim.State.NextId(), Point = ours.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
            engagement.Contacts.Add(ours);
            engagement.Contacts.Add(enemy);
            var deployment = new Deployment();
            deployment.TaskForces.Add(ours);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            sim.Battles.Apply(plan, new HashSet<string>(new[] { 0, 1 }.Select(i => plan.Units.First(u => u.TaskForce == enemy && u.ShipIndex == i).Tag)), 2, autoResolved: autoResolved);
            return sim.State.Reports.Last(r => r.EngagementId == engagement.Id);
        }

        var pictures = new Pictures();
        void Reads(BattleReport report, int awards, string when)
        {
            int points = sim.State.Service.Awards.Where(a => a.Battle == report.EngagementId).Sum(a => a.Points);
            Assert.True(sim.State.Service.Awards.Count(a => a.Battle == report.EngagementId) == awards && points > 0, $"{when}: {awards} awards ({string.Join(", ", sim.State.Service.Awards.Select(a => $"{a.Name}@{a.Battle}"))})");
            Kpi tile = Open(sim, pictures, report, reopened: when.StartsWith("reopened")).Header[1];
            Assert.True(tile.Key == "PROMOTION" && tile.Value == $"+{points}" && tile.Sub != "no award", $"{when}: {tile.Value} {tile.Sub}");
        }

        BattleReport played = Fight(autoResolved: false);
        Reads(played, 3, "played");
        BattleReport resolved = Fight(autoResolved: true);
        Reads(resolved, 2, "auto-resolved");
        Reads(played, 3, "reopened later");
        Reads(resolved, 2, "reopened, the newest");
        NothingLogged("real battles");
    }

    public static void MultiplayerReportsKeepTheirLossCountsWhileWaitingForDetails()
    {
        var (host, contact) = AContact(fog: true);
        var report = Resolved(host, contact);
        report.Player.Lost.Add("Ship");
        report.Enemy.Lost.Add("Aircraft");
        report.AfterBattle.Add(new string('x', 5000));
        var (guest, _) = AContact(fog: true);
        guest.State.PendingEngagement = null;
        var pair = new SharedMapFixture(host, guest);
        var index = guest.State.Reports.Single(r => r.EngagementId == report.EngagementId);
        Assert.True(index.Player.Lost.Count == 0 && index.Enemy.Lost.Count == 0 &&
            index.Player.LossCount == report.Player.Lost.Count && index.Enemy.LossCount == report.Enemy.Lost.Count,
            "summary counts do not depend on the detail page");
        Assert.True(BattleLogs.OneLine(index) == BattleLogs.OneLine(report), "the history tooltip agrees with the detailed page");
        var pictures = new Pictures();
        var card = new BattleReportViewModel(guest, pictures, pictures, index, null, () => { },
            () => (1824, 900), summary: "Details pending.");
        Assert.True(card.LossesTab.Count == (report.Player.Lost.Count + report.Enemy.Lost.Count).ToString() &&
            !card.OurSection.Contains("none lost") && !card.EnemySection.Contains("none lost"),
            "neither side reports zero casualties while waiting");
    }

    public static void MultiplayerOlderReportFetchesTheSamePublicTabs()
    {
        var (host, contact) = AContact(fog: true);
        var report = Resolved(host, contact);
        host.State.NewRules = true;
        host.State.WarWill.Changes.RemoveAll(c => c.Engagement == contact.Id);
        host.State.WarWill.Changes.Add(new WarWillChange
        {
            Engagement = contact.Id, Kind = WarWillCause.Losses, SideId = report.PlayerSideId, Amount = -3,
            When = report.At, Known = true, Cause = "Battle: one destroyer"
        });
        host.State.Reports.Add(new BattleReport { EngagementId = report.EngagementId + 1,
            PlayerSideId = report.PlayerSideId, At = host.State.Now });
        var (guest, _) = AContact(fog: true);
        guest.State.PendingEngagement = null;
        guest.GuestView = true;
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = guest.RemoteSeat = new MapClient();
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "joined");
        new GuestProjection().Apply(guest, seat.Frame);
        seat.Displayed(seat.Frame);
        var index = guest.State.Reports.Single(r => r.EngagementId == report.EngagementId);
        Assert.True(!guest.ReportPages.ContainsKey(index) && index.Log == null, "older details were not sent with the map");

        ReportArchive.Detail received = null;
        seat.Reports.Open(seat, index, page => received = page);
        seat.Reports.Receive(link.ReportPage(seat.Reports.Tick(seat, 1)));
        seat.Reports.Tick(seat, 2);
        Assert.True(received?.Report.Log == null && received?.Tabs != null, "filtered pages arrived");
        var pictures = new Pictures();
        var owner = Open(host, pictures, report);
        var copy = new BattleReportViewModel(guest, pictures, pictures, received.Report, null,
            () => { }, () => (1824, 900), received.Tabs);
        Assert.True(owner.TabNames.SequenceEqual(copy.TabNames) && owner.ExchangeSummary == copy.ExchangeSummary &&
            owner.OurLosses.Count == copy.OurLosses.Count && owner.EnemyLosses.Count == copy.EnemyLosses.Count &&
            owner.KeyMoments.Select(k => k.Title).SequenceEqual(copy.KeyMoments.Select(k => k.Title)),
            "the archived guest view agrees with the host debrief");
        Assert.True(owner.WarWillShown && copy.WarWillShown && copy.Effects == owner.Effects &&
            copy.Header[2].Sub == owner.Header[2].Sub, "verified old details keep the original war-will changes");
        guest.State.Reports.Remove(index);
        Assert.True(WarWill.OfReport(guest.State, received.Report) == null, "removed history cannot confer report membership");
    }

    public static void MultiplayerAfterActionTabsMatchWithoutCopyingThePrivateBattleLog()
    {
        var (host, contact) = AContact();
        var report = Resolved(host, contact);
        if (!host.State.Reports.Contains(report)) host.State.Reports.Add(report);
        var (guest, _) = AContact();
        guest.State.PendingEngagement = null;
        guest.GuestView = true;
        DynamicCampaignMod.Core.Multiplayer.GuestProjection.UseDirectCommand(guest);
        var link = new DynamicCampaignMod.Core.Multiplayer.CampaignLink(host);
        new DynamicCampaignMod.Core.Multiplayer.GuestProjection().Apply(guest, link.Capture("Map", true, 0));
        var copy = guest.State.Reports.Last(r => r.EngagementId == report.EngagementId);
        Assert.True(copy.Log == null && guest.ReportPages.ContainsKey(copy), "only display pages crossed the connection");
        var pictures = new Pictures();
        var a = Open(host, pictures, report);
        var b = Open(guest, pictures, copy);
        Assert.True(a.TabNames.SequenceEqual(b.TabNames) && a.ExchangeSummary == b.ExchangeSummary &&
            a.OurLosses.Count == b.OurLosses.Count && a.EnemyLosses.Count == b.EnemyLosses.Count &&
            a.EnemyTimeline.Count == b.EnemyTimeline.Count && a.EwSides.Count == b.EwSides.Count &&
            a.KeyMoments.Select(m => m.Title).SequenceEqual(b.KeyMoments.Select(m => m.Title)), "same battle report pages");
    }

    public static void AnAutoResolvedBattleReadsFromTheSim()
    {
        var (sim, contact) = AContact();
        BattleReport report = Resolved(sim, contact);
        var pictures = new Pictures();
        Assert.True(report.Log != null && report.AutoResolved && report.Player.Lost.Count + report.Enemy.Lost.Count > 0, "(an auto-resolved battle with losses)");
        BattleReportViewModel model = Open(sim, pictures, report);
        string banner = report.Outcome.ToUpperInvariant();
        Assert.True(model.Outcome == banner && model.Context.Contains("auto-resolved") && model.Context.Contains($"{report.Hours:0.0} h"), $"the header: {model.Outcome} / {model.Context}");
        Assert.True(model.Tabs.Items[0].Name == BattleReportViewModel.LossesName && model.Tabs.Items.Any(t => t.Name == BattleReportViewModel.TimelineName)
                    && model.Tabs.Items.Any(t => t.Name == BattleReportViewModel.ExchangeName), $"its tabs: {string.Join(", ", model.TabNames)}");
        // (A row a loss, then those damaged: each with its unit file's profile and Ref where the fog allows.)
        SideResult ours = report.Player;
        Assert.True(model.OurLosses.Count(r => r.Lost) == ours.Lost.Count && ours.LostUnits.Count == ours.Lost.Count && ours.LostValues.Count == ours.Lost.Count,
                    "our rows, each with its file and value");
        Assert.True(ours.LostUnits.All(u => u != null) && model.OurLosses.Where(r => r.Lost).All(r => r.ProfileVisibility == Visibility.Visible && r.ReferenceCommand != null && r.Value.Length > 0),
                    "ours known: profile, Ref, value");
        Assert.True(Math.Abs(ours.LostValues.Sum(v => v ?? 0) - ours.ValueLost) < 1e-6 && Math.Abs(report.Enemy.LostValues.Sum(v => v ?? 0) - report.Enemy.ValueLost) < 1e-6, "the rows' values add up to the side's");
        // (The war will from its own changes, the battle's.)
        double taken = sim.State.WarWill.Changes.Where(c => c.SideId == report.Enemy.SideId && c.Engagement == contact.Id).Sum(c => c.Amount);
        Assert.True(model.WarWillShown && model.Header[2].Value == $"them {BattleReportViewModel.Signed(taken)}", $"WAR WILL: {model.Header[2].Value} ({taken})");
        Walk(model, "auto-resolved");
        Idle(model, pictures, "auto-resolved");
        // (Reopened from the history: CLOSE; closed through its command.)
        int closed = 0;
        BattleReportViewModel again = Open(sim, pictures, report, () => closed++, reopened: true);
        Assert.True(again.ContinueText == "CLOSE" && again.ContinueTip == "Close the report", again.ContinueText);
        again.CloseCommand.Execute(null);
        Assert.True(closed == 1, "CLOSE closes");
        Idle(again, pictures, "reopened");
        NothingLogged("auto-resolved");
    }

    // A second report arriving while one is open: the count follows, on change only, the texts exact; none left: CONTINUE.
    public static void ASecondReportArrivingCountsInContinue()
    {
        var (sim, report, _) = Played();
        foreach (BattleReport r in sim.State.Reports)
            r.Seen = true;
        var pictures = new Pictures();
        BattleReportViewModel model = Open(sim, pictures, report);
        Assert.True(model.ContinueText == "CONTINUE" && model.ContinueTip == "Close the report", model.ContinueText);
        var told = new List<string>();
        model.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        sim.State.Reports.Add(new BattleReport { PlayerSideId = report.PlayerSideId, At = sim.State.Now });
        model.Refresh();
        Assert.True(model.ContinueText == "CONTINUE (1 more)" && model.ContinueTip == "Close this report; 1 more report waits, oldest first", $"{model.ContinueText} / {model.ContinueTip}");
        Assert.True(told.Count(p => p == nameof(model.ContinueText)) == 1, "told once");
        model.Refresh();
        Assert.True(told.Count(p => p == nameof(model.ContinueText)) == 1, "not told again with no change");
        sim.State.Reports.Add(new BattleReport { PlayerSideId = report.PlayerSideId, At = sim.State.Now });
        model.Refresh();
        Assert.True(model.ContinueText == "CONTINUE (2 more)" && model.ContinueTip == "Close this report; 2 more reports wait, oldest first", model.ContinueText);
        Idle(model, pictures, "two waiting");
        foreach (BattleReport r in sim.State.Reports)
            r.Seen = true;
        model.Refresh();
        Assert.True(model.ContinueText == "CONTINUE", model.ContinueText);
        NothingLogged("n more");
    }

    // A played battle: no BattleLog tabs, no damage counted (the report has none), the losses as profile rows, exact texts.
    public static void APlayedBattleHasNoLogTabs()
    {
        var (sim, report, plan) = Played();
        var pictures = new Pictures();
        Assert.True(report.Log == null && !report.AutoResolved, "(played, no log)");
        BattleReportViewModel model = Open(sim, pictures, report);
        Assert.True(model.Tabs.Items.All(t => t.Name != BattleReportViewModel.TimelineName && t.Name != BattleReportViewModel.ExchangeName && t.Name != BattleReportViewModel.EwName),
                    $"no log tabs: {string.Join(", ", model.TabNames)}");
        Assert.True(model.TimelineTab.Visibility == Visibility.Collapsed && model.ExchangeTab.Visibility == Visibility.Collapsed && model.EwTab.Visibility == Visibility.Collapsed,
                    "their bodies stay collapsed");
        Assert.True(model.Context.Contains(" · 1.5 h · played"), model.Context);
        Assert.True(model.OurSection == $"1 sunk · value {report.Player.ValueLost:0}", $"no damage figure without a log: {model.OurSection}");
        LossRow row = model.OurLosses.Single();
        BattleUnit ship = plan.Units.First(u => u.SideId == report.PlayerSideId && u.Kind == BattleUnitKind.Ship);
        Assert.True(row.Tag == "SUNK" && row.Level == "Heavy" && row.Name == BattleLogs.Losses(report.Player)[0].Name && row.Value == $"{report.Player.LostValues[0]:0}"
                    && report.Player.LostUnits[0] == ship.UnitIni && report.Player.LostNations[0] == ship.Nation, $"the row: {row.Tag} {row.Name} {row.Value}");
        row.ReferenceCommand.Execute(null);
        Assert.True(pictures.Opened.Single() == ship.UnitIni, "Ref opens its class");
        Assert.True(model.Balance == $"Value lost: ours {report.Player.ValueLost:0} · theirs {report.Enemy.ValueLost:0}", model.Balance);
        // (Its war will from WarWill.Losses, kept by the battle: an enemy warship sunk moved it.)
        Assert.True(model.WarWillShown && model.Header[2].Value.StartsWith("them −", StringComparison.Ordinal) && model.Effects.StartsWith("The enemy's war will −", StringComparison.Ordinal),
                    $"the war will: {model.Header[2].Value} / {model.Effects}");
        // (Under the fog an unidentified loss keeps no file or flag, and shows no value that would tell what it was.)
        BattleReport fogged = Scoring.Report(plan, new HashSet<string> { plan.Units.First(u => u.SideId == report.Enemy.SideId && u.Kind == BattleUnitKind.Ship).Tag }, 1, sim.Catalog, "test", false,
                                             sight: u => Scoring.Sight.Seen);
        fogged.Fog = true;
        Assert.True(fogged.Enemy.LostUnits.Single() == null && fogged.Enemy.LostNations.Single() == null && fogged.Enemy.LostValues.Single() == null, "no file, flag or value kept under the fog");
        LossRow unseen = Open(sim, pictures, fogged).EnemyLosses.Single();
        Assert.True(unseen.ProfileVisibility == Visibility.Collapsed && unseen.Value == "" && unseen.ReferenceCommand == null && unseen.Name.StartsWith("Unidentified", StringComparison.Ordinal),
                    $"the fog's row: {unseen.Name} {unseen.Value}");
        Walk(model, "played");
        Idle(model, pictures, "played");
    }

    // An air strike on a base: its banner, no battle's line; an older save's report: the kinds' symbols, no flag, no value a row, no WAR WILL; the
    // letters where no symbol either; the exchange's "no report" for an older auto-resolved battle kept.
    public static void AStrikeAndAnOlderSavesReport()
    {
        // ((1.0.1, the squadron rule for every side) One squadron a type moved the frozen campaign's ids at its start (its mixed Bear Regiment
        // made two), and the strike's rolls go by its flight's id: the first of a few worlds, each with one more id spent first, whose strike
        // destroys parked aircraft.)
        CampaignSim sim = null;
        for (int spent = 0; spent < 8; spent++)
        {
            sim = Strike(spent);
            // (Its parked aircraft destroyed, read as the striker's would be: the rows the test reads.)
            BattleReport made = sim.State.Reports.Last(r => r.IsStrike);
            string by = made.Striker;
            made.Striker = made.Enemy.SideId;
            bool aircraft = Open(sim, new Pictures(), made).EnemyLosses.Where(r => r.Lost).Any(r => r.Tag == "SHOT DOWN");
            made.Striker = by;
            if (aircraft)
                break;
        }
        BattleReport strike = sim.State.Reports.Last(r => r.IsStrike);
        var pictures = new Pictures();
        BattleReportViewModel model = Open(sim, pictures, strike);
        Assert.True(model.Outcome == "AIR STRIKE ON LONGTIAN AB" && model.Tone == "Sand" && model.Context.StartsWith("Our strike · ", StringComparison.Ordinal), $"{model.Outcome} / {model.Context}");
        Assert.True(model.Notices.Any(n => n.Text == strike.Strike), "the strike's line a notice");
        // (The defender's aircraft destroyed on the ground, each under its flag; the same rows as the attacker's: shot down.)
        Assert.True(strike.Striker == strike.Player.SideId && model.EnemyLosses.Count(r => r.Lost) > 0 && model.EnemyLosses.Where(r => r.Lost).All(r => r.Tag != "SHOT DOWN")
                    && model.EnemyLosses.Where(r => r.Lost).Any(r => r.Tag == "DESTROYED") && model.EnemySection.Contains(" destroyed") && !model.EnemySection.Contains("shot down"),
                    $"the defender's rows: {string.Join(", ", model.EnemyLosses.Select(r => r.Tag))} / {model.EnemySection}");
        Assert.True(strike.Enemy.LostNations.All(n => !string.IsNullOrEmpty(n)) && model.EnemyLosses.Where(r => r.Lost).All(r => r.FlagVisibility == Visibility.Visible),
                    $"the defender's flags: {string.Join(", ", strike.Enemy.LostNations)}");
        string striker = strike.Striker;
        strike.Striker = strike.Enemy.SideId;
        Assert.True(Open(sim, pictures, strike).EnemyLosses.Where(r => r.Lost).Any(r => r.Tag == "SHOT DOWN"), "the striker's aircraft: shot down");
        strike.Striker = striker;
        Walk(model, "strike");
        Idle(model, pictures, "strike");

        Old(strike);
        BattleReportViewModel old = Open(sim, pictures, strike);
        Assert.True(!old.WarWillShown && old.Header[2].Key.Length == 0 && old.Effects == $"+{strike.Player.Points} points · +{strike.Player.Renown} renown", $"no WAR WILL: {old.Effects}");
        LossRow row = old.EnemyLosses.Concat(old.OurLosses).FirstOrDefault();
        Assert.True(row != null && row.ProfileVisibility == Visibility.Collapsed && row.IconVisibility == Visibility.Visible && row.LettersVisibility == Visibility.Collapsed
                    && row.Value == "" && row.FlagVisibility == Visibility.Collapsed && row.ReferenceCommand == null, "the placeholder: its kind's symbol, no flag, value or Ref");
        pictures.Symbols = false;
        BattleReportViewModel bare = Open(sim, pictures, strike);
        LossRow letters = bare.EnemyLosses.Concat(bare.OurLosses).First();
        Assert.True(letters.LettersVisibility == Visibility.Visible && letters.Placeholder.Length > 0, "no symbol: its letters");

        var (other, contact) = AContact();
        BattleReport resolved = Resolved(other, contact);
        resolved.Log = null;
        Old(resolved);
        BattleReportViewModel saved = Open(other, pictures, resolved);
        Assert.True(saved.TabNames.Contains(BattleReportViewModel.ExchangeName) && saved.ExchangeMissing == BattleLogs.NoReport && !saved.TabNames.Contains(BattleReportViewModel.TimelineName),
                    $"an older auto-resolved battle: {string.Join(", ", saved.TabNames)}");
        Walk(saved, "old save");
        Idle(saved, pictures, "old save");
    }

    // Damage from the log: ours with its share, theirs by its name only, a row after the losses, the section counting it; under the fog an
    // unidentified enemy shows no profile, flag or Ref. Kills from the campaign log's lines of this battle; the war will's cause in the footer.
    public static void DamageKillsAndTheWarWillAreTheDatas()
    {
        var (sim, contact) = AContact();
        BattleReport report = Resolved(sim, contact);
        BattleLog log = report.Log;
        bool Lost(int i) => log.Events.Any(e => e.Split(';')[1] == "L" && e.Split(';')[2] == $"{i}");
        string[] Fields(int i) => log.Units[i].Split('|');
        int mine = Enumerable.Range(0, log.Units.Count).First(i => Fields(i)[0] == report.PlayerSideId && Fields(i)[1] == "S" && !Lost(i));
        int theirs = Enumerable.Range(0, log.Units.Count).First(i => Fields(i)[0] != report.PlayerSideId && Fields(i)[1] == "S" && !Lost(i));
        log.Events.RemoveAll(e => e.Split(';')[1] == "D" || (e.Split(';')[1] == "S" && e.Split(';')[2] == $"{theirs}"));
        log.Events.Add($"{log.Bands[0]};D;{mine};34");
        log.Events.Add($"{log.Bands[0]};D;{theirs};60");
        log.Units[theirs] = string.Join("|", Fields(theirs).Select((f, i) => i == 2 ? "1" : f));
        var pictures = new Pictures();
        BattleReportViewModel model = Open(sim, pictures, report);
        LossRow ours = model.OurLosses.Last(), enemy = model.EnemyLosses.Last();
        Assert.True(ours.Tag == "DAMAGED" && ours.Level == "Moderate" && ours.Line == "DD · 34 % damage" && ours.Value == "" && ours.ProfileVisibility == Visibility.Visible, $"ours: {ours.Tag} / {ours.Line}");
        Assert.True(model.OurSection.Contains("1 damaged") && model.EnemySection.Contains("1 damaged"), $"{model.OurSection} / {model.EnemySection}");
        Assert.True(enemy.Tag == "DAMAGED" && enemy.Line == "damaged" && enemy.Name.StartsWith("Unidentified ship", StringComparison.Ordinal) && enemy.ProfileVisibility == Visibility.Collapsed
                    && enemy.FlagVisibility == Visibility.Collapsed && enemy.ReferenceCommand == null, $"theirs unidentified: {enemy.Name} / {enemy.Line}");
        // (Kills: exactly the log's lines of this engagement.)
        sim.State.Log.Kills.Add(new LogEntry { Engagement = contact.Id, Credit = "Knox × 2, VF-84", Name = "MiG-23", Count = 3 });
        sim.State.Log.Kills.Add(new LogEntry { Engagement = contact.Id, Credit = "Knox × 2, VF-84", Name = "Tu-16" });
        // (A ship sunk unidentified: named by class in the statistics, in the report as the report saw her (SeenAs).)
        sim.State.Log.Kills.Add(new LogEntry { Engagement = contact.Id, Credit = "Stump", Name = "Kresta II", SeenAs = "Unidentified ship", UnitIni = "wp_bpk_kresta2" });
        sim.State.Log.Kills.Add(new LogEntry { Engagement = contact.Id, Credit = "Stump", Name = "Kashin", SeenAs = "Unidentified ship", UnitIni = "wp_bpk_kashin" });
        sim.State.Log.Kills.Add(new LogEntry { Engagement = contact.Id + 100000, Credit = "Not this battle", Name = "Tu-16" });
        List<KillItem> credited = Open(sim, pictures, report).Kills;
        KillItem kill = credited.Single(k => k.Credit.StartsWith("Knox"));
        Assert.True(kill.Credit == "Knox × 2, VF-84" && kill.Victim == "3 × MiG-23, Tu-16" && credited.Count(k => k.Credit == kill.Credit) == 1, $"{kill.Credit} / {kill.Victim}");
        Assert.True(credited.Single(k => k.Credit == "Stump").Victim == "2 × Unidentified ship" && credited.All(k => !k.Victim.Contains("Kresta") && !k.Victim.Contains("Kashin")),
                    $"the report's rows as the report saw them: {string.Join(" | ", credited.Select(k => k.Victim))}");
        // (The war will: each side's own change of this battle, its cause after its place.)
        sim.State.WarWill.Changes.RemoveAll(c => c.Engagement == contact.Id);
        sim.State.WarWill.Changes.Add(new WarWillChange
        {
            Engagement = contact.Id, Kind = WarWillCause.Losses, SideId = report.Enemy.SideId, Amount = -3, When = report.At, Known = true, Cause = "Battle, off Sasebo: a destroyer",
        });
        BattleReportViewModel told = Open(sim, pictures, report);
        Assert.True(told.Header[2].Value == "them −3" && told.Header[2].Sub == "us 0" && told.Effects == "The enemy's war will −3 (a destroyer)", $"{told.Header[2].Value} / {told.Header[2].Sub} / {told.Effects}");
        sim.State.WarWill.Changes.RemoveAll(c => c.Engagement == contact.Id);
        Assert.True(Open(sim, pictures, report).Effects == "Neither side's war will moved", "none: said");
        // (A report older than the change list kept, the classic rules, a report not kept: left out.)
        sim.State.WarWill.Dropped = 1;
        sim.State.WarWill.Changes.Clear();
        Assert.True(!Open(sim, pictures, report).WarWillShown, "the changes dropped: left out");
        sim.State.WarWill.Dropped = 0;
        sim.State.NewRules = false;
        Assert.True(!Open(sim, pictures, report).WarWillShown, "classic rules: left out");
        sim.State.NewRules = true;
        sim.State.Reports.Remove(report);
        Assert.True(!Open(sim, pictures, report).WarWillShown, "a report not kept (a test's): left out");
        NothingLogged("the data");
    }

    // A fogged battle from the sim: the unidentified loss shows no type, flag, value or Ref, its section the true value; one that ran dry names
    // its fate, not a shot; saved and loaded with a null value.
    public static void AFoggedReportFromTheSim()
    {
        var (sim, report, _) = Played(fog: true);
        var pictures = new Pictures();
        Assert.True(report.Fog && report.Enemy.Lost.Single().StartsWith("Unidentified", StringComparison.Ordinal), $"(a fogged report: {report.Enemy.Lost.Single()})");
        BattleReportViewModel model = Open(sim, pictures, report);
        LossRow row = model.EnemyLosses.Single();
        Assert.True(report.Enemy.LostUnits.Single() == null && report.Enemy.LostNations.Single() == null && report.Enemy.LostValues.Single() == null && report.Enemy.ValueLost > 0,
                    "nothing of it kept but its name");
        Assert.True(row.ProfileVisibility == Visibility.Collapsed && row.IconVisibility == Visibility.Visible && row.FlagVisibility == Visibility.Collapsed && row.Value == "" && row.ReferenceCommand == null,
                    "its row: the symbol alone");
        Assert.True(model.EnemyFog == Scoring.FogLine && model.EnemySection == $"1 sunk · value {report.Enemy.ValueLost:0}", model.EnemySection);
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test",
            SavedAt = new DateTime(2026, 11, 5, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState back = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(back != null && back.Reports.Last(r => r.EngagementId == report.EngagementId).Enemy.LostValues.Single() == null, $"the null value saved ({refused})");
        report.Enemy.Lost.Add($"Unidentified aircraft: {BattleFuel.FuelOutText}");
        report.Enemy.LostKinds += "A";
        report.Enemy.LostUnits.Add(null);
        report.Enemy.LostNations.Add(null);
        report.Enemy.LostValues.Add(null);
        BattleReportViewModel dry = Open(sim, pictures, report);
        LossRow lost = dry.EnemyLosses.Last();
        Assert.True(lost.Tag == "LOST" && lost.Name == "Unidentified aircraft" && lost.Line == BattleFuel.FuelOutText && dry.EnemySection.Contains("1 lost to fuel"), $"{lost.Tag} / {lost.Name} / {dry.EnemySection}");
        NothingLogged("fogged");
    }

    // The away report's losses: the game's profile and flag where the type is known, the kind's symbol where not.
    public static void TheAwayReportShowsProfiles()
    {
        var (sim, report, _) = Played();
        var pictures = new Pictures();
        pictures.RealPictures();
        var record = new FastForwardRecord();
        record.Battles.Add(report);
        var model = new AwayReportViewModel(sim.State, pictures, pictures, AwayReport.Of(sim, record), r => { }, () => false, () => { }, () => { });
        AwayReportViewModel.LossRow row = model.OurLosses.Single();
        Assert.True(row.ProfileVisibility == Visibility.Visible && row.IconVisibility == Visibility.Collapsed && row.FlagVisibility == Visibility.Visible && row.Icon == null, "a known type: profile and flag");
        // (Laid out on the paper at its widths (780, beside a contact at 150 %, the least): the profile 96 x 38 whole and inside it, its text whole.)
        foreach (double width in new[] { 780.0, 660, 480 })
        {
            var paper = (FrameworkElement)GUI.ParseXaml(View("AwayReport.xaml"));
            paper.DataContext = model;
            View view = GUI.CreateView(paper);
            view.SetSize((int)width, 956);
            double time = 0;
            Layout.Settle(view, paper, ref time);
            Layout.Check(paper, $"the away report at {width}");
            var scroll = (ScrollViewer)paper.FindName("AwayScroll");
            double right = scroll.TranslatePoint(new Point(scroll.ViewportWidth, 0), paper).X;
            FrameworkElement profile = Layout.Descendants(paper).OfType<Grid>().Where(Layout.Shown).FirstOrDefault(g => Math.Abs(g.Width - 96) < 0.1 && Math.Abs(g.Height - 38) < 0.1);
            Assert.True(profile != null && Math.Abs(profile.ActualWidth - 96) < 0.5 && Math.Abs(profile.ActualHeight - 38) < 0.5, $"at {width}: the profile {profile?.ActualWidth:0} x {profile?.ActualHeight:0}");
            Point at = profile.TranslatePoint(new Point(0, 0), paper);
            TextBlock line = Layout.Descendants(paper).OfType<TextBlock>().First(t => t.Text == row.Line);
            Point lineAt = line.TranslatePoint(new Point(0, 0), paper);
            Assert.True(at.X >= 0 && at.X + 96 <= right + 0.5 && lineAt.X >= at.X + 96 && lineAt.X + line.ActualWidth <= right + 0.5, $"at {width}: the profile at {at.X:0}, its line {lineAt.X:0} + {line.ActualWidth:0}, in {right:0}");
            NothingLogged($"the away report at {width}");
        }
        Old(report);
        var old = new AwayReportViewModel(sim.State, pictures, pictures, AwayReport.Of(sim, record), r => { }, () => false, () => { }, () => { });
        row = old.OurLosses.Single();
        Assert.True(row.ProfileVisibility == Visibility.Collapsed && row.IconVisibility == Visibility.Visible && row.FlagVisibility == Visibility.Collapsed && row.Icon != null, "an older save: the symbol");
        NothingLogged("the away report");
    }

    // ((Rework P7, package U) The away report's last section: "n. INTELLIGENCE (9)" numbered after the others, each row its
    // grade chip in its band's colours, its date-time group and short text, "And 3 more: ..."; laid out whole on the paper at its widths; none
    // without reports.)
    public static void TheAwayReportListsIntelligence()
    {
        var (sim, report, _) = Played();
        var pictures = new Pictures();
        var record = new FastForwardRecord();
        record.Battles.Add(report);
        AwayReport away = AwayReport.Of(sim, record);
        var none = new AwayReportViewModel(sim.State, pictures, pictures, away, r => { }, () => false, () => { }, () => { });
        Assert.True(none.IntelVisibility == Visibility.Collapsed && none.IntelTitle == "", "no report: no section");
        away.Intel.Clear();
        away.Intel.Add(new AwayIntel { Grade = "C3", Band = 1, Time = "221405Z", Text = "WARNING. Enemy forces massing, Norwegian Sea, within about 12 hours.", Warning = true });
        away.Intel.Add(new AwayIntel { Grade = "B2", Band = 0, Time = "221140Z", Text = "LANDING WARNING. Lerwick, within about 20 hours.", Warning = true });
        for (int i = 0; i < 4; i++)
            away.Intel.Add(new AwayIntel { Grade = "D4", Band = 2, Time = $"21{22 - i}10Z", Text = $"Enemy naval force {i} north of the Faroes. Unverified." });
        away.IntelCount = 9;
        var model = new AwayReportViewModel(sim.State, pictures, pictures, away, r => { }, () => false, () => { }, () => { });
        int sections = new[] { model.WarWillTitle, model.BattlesTitle, model.LossesTitle, model.RestTitle, model.QuietLine }.Count(t => !string.IsNullOrEmpty(t));
        Assert.True(model.IntelVisibility == Visibility.Visible && model.IntelTitle == $"{sections + 1}. INTELLIGENCE (9)", model.IntelTitle);
        Assert.True(model.IntelRows.Count == 6 && model.IntelRows[0].Grade == "C3" && model.IntelRows[0].Time == "221405Z" && model.IntelRows[0].Text.StartsWith("WARNING.")
                    && model.IntelRows[0].GradeFill != model.IntelRows[2].GradeFill && model.IntelRows[1].GradeFill != model.IntelRows[0].GradeFill, "the rows, each chip its band's");
        Assert.True(model.IntelMore == "And 3 more: all of them are under Intelligence, Reports." && model.IntelMoreVisibility == Visibility.Visible, model.IntelMore);
        foreach (double width in new[] { 780.0, 480 })
        {
            var paper = (FrameworkElement)GUI.ParseXaml(View("AwayReport.xaml"));
            paper.DataContext = model;
            View view = GUI.CreateView(paper);
            view.SetSize((int)width, 956);
            double time = 0;
            Layout.Settle(view, paper, ref time);
            Layout.Check(paper, $"the away report's intelligence at {width}");
            Assert.True(Layout.Descendants(paper).OfType<TextBlock>().Any(t => t.Text == model.IntelTitle) && Layout.Descendants(paper).OfType<TextBlock>().Any(t => t.Text == "221405Z"),
                        $"at {width}: the section's texts");
            NothingLogged($"the away report's intelligence at {width}");
        }
    }

    // (Hold then open, the oldest first, allocating nothing while held or with none waiting; a contact arriving while one waits behind
    // a window: the contact's screen comes first (CampaignUI.OpenScene closes the base, the strip window and the papers, not INTEL, Options or the
    // Service Record, which stay the player's to close), the report follows its end and theirs: nothing waits on anything else. The ignored click, and every way in going through the gate.
    public static void AReportWaitsBehindAFullWindowAndClicksWaitBehindAReport()
    {
        var (sim, report, _) = Played();
        foreach (BattleReport r in sim.State.Reports)
            r.Seen = true;
        CampaignState state = sim.State;
        report.Seen = false;
        var newer = new BattleReport { PlayerSideId = report.PlayerSideId, At = report.At.AddHours(1) };
        state.Reports.Add(newer);
        Assert.True(ReportGate.Next(state, held: true) == null, "held behind a full window");
        Assert.True(ReportGate.Next(state, held: false) == report, "the window closed: the oldest comes up");
        // (Idle: held, or nothing waiting.)
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            ReportGate.Next(state, held: true);
        foreach (BattleReport r in state.Reports)
            r.Seen = true;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        for (int i = 0; i < 8; i++)
            Assert.True(ReportGate.Next(state, held: false) == null, "none waiting");
        Assert.True(bytes == 0, $"idle ticks made {bytes} bytes");
        // (A contact while one waits: held by the scene whether or not the window went, shown once neither holds; a scene never waits for it.)
        newer.Seen = false;
        bool Held(bool scene, bool window) => scene || window;
        Assert.True(ReportGate.Next(state, Held(scene: true, window: true)) == null && ReportGate.Next(state, Held(scene: true, window: false)) == null
                    && ReportGate.Next(state, Held(scene: false, window: false)) == newer, "the contact first, the report after it");
        Assert.True(ReportGate.Refuses(opening: true, reportOpen: true) && !ReportGate.Refuses(opening: false, reportOpen: true) && !ReportGate.Refuses(opening: true, reportOpen: false),
                    "opening over a report ignored, closing let through");
        // (Every way in asks the gate, or comes through one that does: CampaignUI and StrategyViewModel need the game, so read here.)
        string ui = Path.Combine(Repo, "src", "UI");
        string campaign = File.ReadAllText(Path.Combine(ui, "CampaignUI.cs")), career = File.ReadAllText(Path.Combine(ui, "CampaignUI.Career.cs")),
               strategy = File.ReadAllText(Path.Combine(ui, "Strategy", "StrategyViewModel.cs")), top = File.ReadAllText(Path.Combine(ui, "TopBar", "TopBarViewModel.cs"));
        string Body(string text, string head)
        {
            int at = text.IndexOf(head, StringComparison.Ordinal);
            Assert.True(at >= 0, $"({head})");
            return text.Substring(at, Math.Min(900, text.Length - at));
        }
        foreach (string way in new[] { "private void OpenBase(BaseDefinition b)", "private void SetPanelOpen(BaseDefinition b, bool open)", "private void ToggleIntel()", "private void ToggleOptions()",
                     "private void ShowDetails(TaskForce taskForce)", "private void ShowDeckOps(TaskForce group)", "private void SetForcesOpen(bool open)" })
            Assert.True(Body(campaign, way).Contains("ReportGate.Refuses("), $"{way} asks the gate");
        Assert.True(Body(career, "private void ToggleCareer()").Contains("ReportGate.Refuses("), "the Service Record");
        Assert.True(Body(File.ReadAllText(Path.Combine(ui, "CampaignUI.FastForward.cs")), "private void ToggleFastForwardMenu()").Contains("ReportGate.Refuses("), "FAST-FORWARD's menu");
        Assert.True(Body(campaign, "private void SetForcesOpen(bool open)").IndexOf("ReportGate.Refuses(open,", StringComparison.Ordinal) < Body(campaign, "private void SetForcesOpen(bool open)").IndexOf("ForcesWanted = open", StringComparison.Ordinal),
                    "Forces: refused before it is wanted, closing let through");
        Assert.True(Body(campaign, "private bool FullWindowOpen()").Contains("_strategy.GuideOpen"), "the Guide holds a report too");
        Assert.True(Body(strategy, "internal void SetPanel(string panel)").Contains("ReportRefuses(panel != null") && Body(strategy, "public bool IntelOpen").Contains("ReportRefuses(")
                    && Body(strategy, "public bool OptionsOpen").Contains("ReportRefuses("), "the strip");
        // (The top bar's cards and bell only set the panels' properties; the strip's toggles bind them; nothing opens a strip window but SetPanel.)
        Assert.True(Regex.Matches(top, @"Open\(s => s\.\w+Open = !s\.\w+Open\)").Count >= 6 && !top.Contains("OpenBase") && !top.Contains("WindowService.Show"), "the top bar goes through the panels");
        string show = Body(campaign, "private void ShowReport()");
        Assert.True(show.Contains("bool ending = _sim.State.Decided && !_sim.State.VictoryShown;") &&
                    show.Contains("bool blocked = ending ? _split != null || _mergeShown != null || WindowService.IsOpen(AwayWindow) || VictoryOpen : FullWindowOpen();") &&
                    show.Contains("ReportGate.Next(_sim.State, _scene != null || WindowService.IsOpen(ReportWindow) || _viewer != null || blocked)"),
                    "ShowReport holds behind the full windows");
        Assert.True(Regex.IsMatch(campaign, @"RemoveBaseView\(\);\s+_strategy\.SetPanel\(null\);"), "a contact's screen takes the base and strip windows down");
    }

    public static void TheNewFieldsSaveAndLoad()
    {
        var (sim, contact) = AContact();
        BattleReport report = Resolved(sim, contact);
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test",
            SavedAt = new DateTime(2026, 11, 5, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        CampaignState back = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(back != null && refused == null, $"loaded ({refused})");
        BattleReport loaded = back.Reports.Last(r => r.EngagementId == contact.Id);
        Assert.True(loaded.Player.LostUnits.SequenceEqual(report.Player.LostUnits) && loaded.Enemy.LostValues.SequenceEqual(report.Enemy.LostValues)
                    && loaded.Log.Files.SequenceEqual(report.Log.Files), "the report's new fields kept");
        Assert.True(back.WarWill.Changes.Count(c => c.Engagement == contact.Id) == sim.State.WarWill.Changes.Count(c => c.Engagement == contact.Id), "the change's battle kept");
    }

    // ---- The window parsed and laid out ----

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string View(string name = "BattleReport.xaml")
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(name), Read);
    }

    private static void LayOut(string xaml, BattleReportViewModel model, double width, double height, string at)
    {
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        foreach (var tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Layout.Settle(view, root, ref time);
            string where = $"{at}, {tab.Name}, at {width} x {height}";
            // (The header as c4 at the full window: the sides beside the banner, not under it.)
            if (width >= 1800 && model.Outcome.Length < 10)
            {
                TextBlock banner = Layout.Descendants(root).OfType<TextBlock>().Single(b => b.Text == model.Outcome), side = Layout.Descendants(root).OfType<TextBlock>().First(b => b.Text == model.EnemyName);
                Point bannerAt = banner.TranslatePoint(new Point(0, 0), root), sideAt = side.TranslatePoint(new Point(0, 0), root);
                Assert.True(sideAt.X > bannerAt.X + banner.ActualWidth && sideAt.Y < bannerAt.Y + banner.ActualHeight, $"{where}: the sides at {sideAt.X:0}, {sideAt.Y:0}");
            }
            Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
            Layout.Check(root, where);
            List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
            Assert.True(scrolls.Count == 1 && !Layout.Descendants(scrolls[0]).OfType<ScrollViewer>().Any(Layout.Shown), $"{where}: one scroll ({scrolls.Count})");
            Button main = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.CloseCommand);
            Point corner = main.TranslatePoint(new Point(0, 0), root);
            Assert.True(Layout.Shown(main) && Math.Abs(main.ActualHeight - 24) < 0.5 && corner.X + main.ActualWidth <= width + 0.5 && corner.Y + main.ActualHeight <= height + 0.5,
                        $"{where}: CONTINUE {main.ActualWidth:0} x {main.ActualHeight:0} at {corner.X:0}, {corner.Y:0}");
            foreach (var open in new[] { model.DetailCommand, model.EwRadarsCommand })
            {
                open.Execute(null);
                Layout.Settle(view, root, ref time);
                Layout.Check(root, $"{where}, opened");
                open.Execute(null);
            }
            Layout.Settle(view, root, ref time);
        }
        NothingLogged(at);
    }

    public static void TheWindowLaysOutAtItsSizesAndInTheViewer()
    {
        string xaml = View();
        Assert.True(!Regex.IsMatch(xaml, @"<!--\s*include:") && xaml.Contains("x:Key=\"KpiBox\"") && xaml.Contains("x:Key=\"ToneHeading\""), "(the shared styles put in)");
        var (sim, contact) = AContact();
        BattleReport report = Resolved(sim, contact);
        report.AfterBattle.Add("Ripper 1 diverted to Misawa AB, short of fuel for NAF Atsugi: based there once it lands.");
        report.Rescue = "Own aircrew rescued 2 · ship survivors 14 · enemy captured 3 · left behind 1";
        report.Intentions.Add("The enemy massed its missiles for one salvo.");
        report.Landing = "The landing at Chinhae was thrown back";
        report.Airliners.Add("Nippon 707, an airliner, shot down by us: -50 renown");
        var pictures = new Pictures { Symbols = false };
        List<(double Width, double Height)> sizes = Layout.WindowSizes.ToList();
        foreach (var (width, height) in sizes)
            LayOut(xaml, new BattleReportViewModel(sim, pictures, pictures, report, () => 12, () => { }, () => (width, height)), width, height, "auto-resolved");
        // (Inside the viewer's report host: no size of its own, the host's; 80 % of 1080p less the window's header and strip, and at 150 %.)
        var filling = new BattleReportViewModel(sim, pictures, pictures, report, () => 0, () => { });
        Assert.True(double.IsNaN(filling.ViewWidth) && double.IsNaN(filling.ViewHeight), "filling the host");
        LayOut(xaml, filling, 1528, 748, "in the viewer");
        LayOut(xaml, new BattleReportViewModel(sim, pictures, pictures, report, () => 0, () => { }), 1020, 480, "in the viewer at 150 %");
        var (played, playedReport, _) = Played();
        foreach (var (width, height) in sizes)
            LayOut(xaml, new BattleReportViewModel(played, pictures, pictures, playedReport, null, () => { }, () => (width, height)), width, height, "played");
        CampaignSim struck = Strike();
        BattleReport strike = struck.State.Reports.Last(r => r.IsStrike);
        foreach (var (width, height) in sizes)
            LayOut(xaml, new BattleReportViewModel(struck, pictures, pictures, strike, null, () => { }, () => (width, height)), width, height, "strike");
    }

    // Inside the real BattleViewer.xaml: its ReportHost holds the report whole, CONTINUE on screen, one scroll in the host.
    public static void TheReportFillsTheViewersRealHost()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        var viewer = (FrameworkElement)GUI.ParseXaml(XamlInclude.Expand(Read("BattleViewer.xaml"), Read));
        var host = (ContentControl)viewer.FindName("ReportHost");
        Assert.True(host != null && Layout.Descendants(viewer).OfType<ScrollViewer>().All(s => !Layout.Descendants(s).Contains(host)), "(the host in no scroll)");
        var (sim, contact) = AContact();
        var pictures = new Pictures { Symbols = false };
        BattleReport report = Resolved(sim, contact);
        var model = new BattleReportViewModel(sim, pictures, pictures, report, () => 1, () => { });
        var content = (FrameworkElement)GUI.ParseXaml(View());
        content.DataContext = model;
        host.Content = content;
        foreach (var (width, height) in new[] { (1536, 864), (1024, 576) })
        {
            View view = GUI.CreateView(viewer);
            view.SetSize(width, height);
            double time = 0;
            Layout.Settle(view, viewer, ref time);
            Assert.True(content.ActualWidth > width * 0.9 && content.ActualHeight > 200 && content.ActualHeight <= height && Math.Abs(content.ActualHeight - host.ActualHeight) < 1,
                        $"the report {content.ActualWidth:0} x {content.ActualHeight:0} in the host {host.ActualWidth:0} x {host.ActualHeight:0}");
            Button main = Layout.Descendants(content).OfType<Button>().Single(b => b.Command == model.CloseCommand);
            Point corner = main.TranslatePoint(new Point(0, 0), viewer);
            Assert.True(Layout.Shown(main) && corner.Y + main.ActualHeight <= height + 0.5 && (string)main.Content == "CONTINUE (1 more)", $"CONTINUE at {corner.Y:0}");
            Assert.True(Layout.Descendants(content).OfType<ScrollViewer>().Count(Layout.Shown) == 1, "one scroll");
        }
    }

    // Every {Binding a.b} of the window, the shared styles and templates included, a public property of the model it binds to, each element read
    // against its own data context; no colour of its own in the view model or the view.
    public static void EveryBindingOfTheReportExists()
    {
        XElement root = XDocument.Parse(View()).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        string Attribute(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        var missing = new List<string>();
        var seen = new HashSet<string>();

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
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=") && !value.Contains("RelativeSource");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;
        XElement Resource(string name, string key) => root.Descendants().FirstOrDefault(e => e.Name.LocalName == name && Key(e) == key);

        void Style(string key, Type context, string where)
        {
            XElement style = Resource("Style", key);
            if (style == null)
                return;
            foreach (XElement trigger in style.Descendants().Where(d => d.Name.LocalName == "DataTrigger"))
                Resolve(context, PathOf(Attribute(trigger, "Binding")), $"{where} {key}");
            string based = StaticKey(Attribute(style, "BasedOn"));
            if (based.Length > 0)
                Style(based, context, where);
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources") || at == null)
                return;
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where);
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
                    string key = StaticKey(Attribute(e, "ItemTemplate"));
                    XElement template = key.Length > 0 ? Resource("DataTemplate", key) : e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    if (template != null)
                        foreach (XElement child in template.Elements())
                            Walk(child, ItemOf(type), $"{where}/{path}[]");
                    if (Attribute(e, "ItemsPanel") == "{StaticResource BandPanel}")
                        Resolve(context, "TimelineCount", where);
                }
                string shown = StaticKey(Attribute(e, "ContentTemplate"));
                if (attribute.Name.LocalName == "Content" && shown.Length > 0)
                    foreach (XElement child in Resource("DataTemplate", shown)?.Elements() ?? Enumerable.Empty<XElement>())
                        Walk(child, type, $"{where}/{path}");
            }
            Style(StaticKey(Attribute(e, "Style")), context, where);
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(root, typeof(BattleReportViewModel), "BattleReport.xaml");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string bound in new[] { "BattleReportViewModel.Tone", "PanelHeader.Kpis", "Kpi.Sub", "PanelTab.Count", "LossRow.Profile", "LossRow.Tag", "LossRow.Level", "LossRow.Icon",
                     "NoticeItem.Tone", "NoticeItem.Site", "BattleReportViewModel.SiteStrike", "KillItem.Credit", "MomentItem.Tag", "MomentItem.Tone", "TimelineCellItem.State", "TimelineColumnItem.Fought", "ReportRowItem.Ours", "EwSideItem.Ours",
                     "ReportTableItem.Rows", "BattleReportViewModel.LossesTab.Visibility", "BattleReportViewModel.AfterTab.Visibility", "BattleReportViewModel.TimelineCount" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        string model = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Report", "BattleReportViewModel.cs"));
        Assert.True(!model.Contains("Color.FromArgb") && !model.Contains("SolidColorBrush"), "no colour of its own");
        string view = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Report", "BattleReport.xaml"));
        Assert.True(!Regex.IsMatch(view, "=\"#[0-9A-Fa-f]{6,8}\""), "the shared brushes only");
    }
}
