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
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.UI.Viewer;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q3.5, the rule for every Q item) The real battle viewer's view model on the game's Noesis, over battles the sim itself
// fights (WeaponExchange.Start, as CampaignUI.StartViewer): opened, every control through its command, played band by band, skipped, the end applied
// once, replayed and sought, its report tab, closed and reopened; the report handed back a played battle's, an older save's and none. With the clock held,
// each input moved alone and the texts asserted exactly; the signature's gate against an ungated model at every step of a whole battle; the fog: what
// isn't identified has no picture, flag, class or reference, the KPIs say what the rows say; paused and idle: nothing rebuilt, nothing allocated; playing:
// no rows rebuilt between phases. The window parsed and laid out by the game's Noesis at the viewer's sizes, 150 % included, and every binding typed.
internal static class BattleViewerViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Profiles = new List<string>(), Flags = new List<string>(), Opened = new List<string>(), Typed = new List<string>();

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            Typed.Add(unitIni);
            return ("DD", "Destroyer", "Test");
        }
        public ImageSource Profile(string unitIni)
        {
            Profiles.Add(unitIni);
            return _image;
        }
        public ImageSource Flag(string nation)
        {
            Flags.Add(nation);
            return _image;
        }
        public bool HasReference(string unitIni) => true;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private sealed class Run
    {
        public CampaignSim Sim;
        public BattlePlan Plan;
        public ViewerOrders Orders;
        public ViewedBattle Viewed;
        public BattleViewer Viewer;
        public BattleViewerViewModel Model;
        public Pictures Pictures = new Pictures();
        public int Ended, Continued, Applied;
    }

    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // Two groups about to meet in open water (as the report's tests), new rules on; the contact made.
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
        group.Position = GeoPoint.Offset(frunze.Position, fog ? 30 : 150, 90);
        for (int step = 0; step < 36 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(fog ? 5 : 1));
        Assert.True(sim.State.PendingEngagement != null, "(the contact made)");
        return (sim, sim.State.PendingEngagement);
    }

    // The battle watched, wired as CampaignUI.StartViewer: `ended` applies it once and hands its report back.
    private static Run Open(bool fog = false)
    {
        var (sim, contact) = AContact(fog);
        return Watch(sim, ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact)), ContactDefaults.Seed(contact));
    }

    private static Run Watch(CampaignSim sim, BattlePlan plan, int seed, bool unseen = false)
    {
        var run = new Run { Sim = sim, Plan = plan, Orders = new ViewerOrders() };
        ExchangeSteps steps = WeaponExchange.Start(plan, sim.Catalog, seed, run.Orders);
        run.Viewed = new ViewedBattle(steps, outcome =>
        {
            run.Applied++;
            ContactDefaults.Apply(sim, plan, outcome);
        });
        run.Viewer = new BattleViewer(steps, plan, sim.Catalog,
            unseen ? _ => _ => Scoring.Sight.Unseen : destroyed => Scoring.SightOf(sim.State, plan, destroyed));
        run.Model = new BattleViewerViewModel(run.Viewer, () =>
        {
            run.Ended++;
            run.Viewed.End();
            run.Model.ReportReady(sim.State.Reports.LastOrDefault(r => r.EngagementId == plan.Engagement.Id && r.AutoResolved));
        }, () => run.Continued++, sim.State.Definition, run.Pictures);
        run.Model.Refresh();
        return run;
    }

    // The clock moved on `seconds` at the speed set, in the game's steps, the window refreshed as often as the service does.
    private static void Play(Run run, double seconds)
    {
        for (double t = 0; t < seconds && !run.Viewer.Ended; t += 0.1)
        {
            run.Viewer.Tick(0.1);
            if (Math.Abs(t / 0.25 - Math.Round(t / 0.25)) < 0.21)
                run.Model.Refresh();
        }
        run.Model.Refresh();
    }

    private static void PlayToEnd(Run run)
    {
        for (int i = 0; i < 4000 && !run.Viewer.Ended; i++)
            run.Viewer.Tick(0.1);
        run.Model.Refresh();
    }

    private static void PlayToFirstBand(Run run)
    {
        for (int i = 0; i < 400 && run.Viewer.Current.Round < 0; i++)
            run.Viewer.Tick(0.1);
        run.Model.Refresh();
    }

    private static void PlayPastHold(Run run)
    {
        PlayToFirstBand(run);
        for (int i = 0; i < 400 && run.Viewer.Holding; i++)
            run.Viewer.Tick(0.1);
        run.Model.Refresh();
    }

    private static string Summary(RowItem r) =>
        $"{r.Leader}|{r.Ours}|{r.Selected}|{r.ExpandText}|{r.ExpandVisibility}|{r.OrdersVisibility}|{r.RadarsText}|{r.RadarsOn}|{r.RadarsVisibility}|{r.BreakOffText}|{r.BreakOffEnabled}|{r.BreakOffVisibility}|{r.HoldText}|{r.HoldOn}|{r.HoldVisibility}"
        + $"|{string.Join(",", r.Cells.Select(c => $"{c.State}:{c.Text}:{c.Tip}"))}|{string.Join(",", r.Segments.Select(s => $"{s.State}:{s.Width:0.00}:{s.FillWidth:0.00}:{s.Tip}"))}|{string.Join(";", r.Members.Select(Summary))}";

    private static string Shown(BattleViewerViewModel m) => string.Join("\n", new[]
    {
        m.Context, m.BannerTitle, m.BannerWhy, m.ReplayText, m.FeedTitle, m.FeedEmptyVisibility == Visibility.Visible ? m.FeedEmpty : "", m.BreakOffAllText, m.BreakOffAllEnabled.ToString(),
        m.CardTitle, m.CardKind, m.CardState, m.CardLeft, m.CardFired, m.CardHitBy, m.CardTag, m.CardTone, m.CardVisibility.ToString(), m.ReferenceVisibility.ToString(),
        m.HoldVisibility.ToString(), m.WhyVisibility.ToString(), m.PlaybackVisibility.ToString(), m.SkipVisibility.ToString(), m.OrdersVisibility.ToString(), m.ReplayVisibility.ToString(), m.BarVisibility.ToString(), m.OverVisibility.ToString(),
        m.FeedVisibility.ToString(), m.LogVisibility.ToString(), m.FeedEmptyVisibility.ToString(),
        string.Join(",", m.Playback.Select(c => $"{c.Name}{c.On}")), string.Join(",", m.FeedSwitch.Select(c => $"{c.Name}{c.On}")),
        string.Join(",", m.Header.Kpis.Select(k => $"{k.Key}={k.Value}/{k.Sub}")), string.Join(",", m.Columns.Select(c => $"{c.Title}/{c.Note}/{c.Fought}")),
        string.Join("/", m.Rows.Select(Summary)), string.Join("/", m.FeedItems.Select(f => $"{f.Heading}{f.Title}{f.Tone}{f.Flying}{string.Join("+", f.Details)}")), string.Join("/", m.LogLines.Select(l => $"{l.Text}{l.Kind}")),
    });

    // What a fresh model says of the battle as it stands (nothing gated): on the same battle, its speed unchanged.
    private static string Fresh(Run run)
    {
        double speed = run.Viewer.Speed;
        var fresh = new BattleViewerViewModel(run.Viewer, null, null, run.Sim.State.Definition, new Pictures());
        run.Viewer.Speed = speed;
        fresh.Refresh();
        return Shown(fresh);
    }

    private static BattleViewerViewModel Ungated(Run run, bool salvos)
    {
        double speed = run.Viewer.Speed;
        var fresh = new BattleViewerViewModel(run.Viewer, null, null, run.Sim.State.Definition, new Pictures());
        run.Viewer.Speed = speed;
        if (salvos)
            fresh.SalvosCommand.Execute(null);
        fresh.Refresh();
        return fresh;
    }

    public static void MultiplayerViewerShowsThePublicBattleAndSendsOrdersWithoutRunningItTwice()
    {
        Run run = Open(fog: true);
        var view = new GuestBattleViewer(run.Sim, run.Pictures);
        var home = run.Model;
        var picture = GuestBattleViewer.Capture(home);
        view.Apply(run.Plan.Engagement.Id, picture);
        var root = (FrameworkElement)GUI.ParseXaml(View());
        root.DataContext = view;
        View layout = GUI.CreateView(root);
        layout.SetSize(1600, 850);
        double time = 0;
        Layout.Settle(layout, root, ref time);
        string icon = View("ViewerIcon.xaml");
        view.Attach((Canvas)root.FindName("Plot"), () => (FrameworkElement)GUI.ParseXaml(icon));
        Layout.Settle(layout, root, ref time);
        Layout.Check(root, "guest battle viewer");
        Assert.True(view.Rows.Select(r => r.Leader).SequenceEqual(home.Rows.Select(r => r.Leader)) &&
            view.BannerTitle == home.BannerTitle && view.Header[0].Value == home.Header[0].Value &&
            view.PlaybackVisibility == Visibility.Collapsed, "same visible battle, host owns playback");
        var row = view.Rows.First(r => r.Ours);
        row.SelectCommand.Execute(null);
        Assert.True(view.CardVisibility == Visibility.Visible && run.Viewer.SelectedRow == null, "guest selection is local");
        PlayToFirstBand(run);
        view.Apply(run.Plan.Engagement.Id, GuestBattleViewer.Capture(home));
        Layout.Settle(layout, root, ref time);
        NothingLogged("guest battle viewer");
        var order = new DynamicCampaignMod.Core.Multiplayer.Decision { Kind = "viewer-withdraw", On = home.FightToEnd };
        home.FightToEnd = !order.On;
        Assert.True(GuestBattleViewer.Give(home, order) != null && !run.Viewer.Orders.BreakOffAll,
            "a withdrawal cannot override an intervening fight policy");
        order.On = home.FightToEnd;
        Assert.True(GuestBattleViewer.Give(home, order) == null && run.Viewer.Orders.BreakOffAll,
            "host applies a guest withdrawal");
        var fight = new DynamicCampaignMod.Core.Multiplayer.Decision { Kind = "viewer-fight", On = !order.On };
        Assert.True(GuestBattleViewer.Give(home, order) != null && GuestBattleViewer.Give(home, fight) != null &&
            home.FightToEnd == order.On, "no repeat withdrawal or late policy change");
    }

    public static void MultiplayerViewerUsesPublicIdentifiersIndependentOfCaptionsAndHostSelection()
    {
        var run = Open();
        PlayPastHold(run);
        var home = run.Model;
        run.Viewer.Speed = 0;
        home.Refresh();
        int id = run.Plan.Engagement.Id;
        var away = new GuestBattleViewer(run.Sim, run.Pictures);
        var plot = (IBattlePlot)away;
        var initial = GuestBattleViewer.Capture(home);
        away.Apply(id, initial);
        var bounds = plot.Extent(1);
        string Labels() => string.Join("|", plot.Marks(1).Select(m => m.Label));
        string labels = Labels();
        var selection = home.Rows.First(r => r.Ours && r.ExpandVisibility == Visibility.Visible);
        selection.SelectCommand.Execute(null);
        selection.ToggleCommand.Execute(null);
        away.Apply(id, GuestBattleViewer.Capture(home));
        Assert.True(run.Viewer.SelectedRow != null && plot.Extent(1) == bounds && labels == Labels() &&
            away.Context.Contains("Host paused") && plot.Selected().Count == 0, "host camera and rows stay local");

        var escort = plot.Marks(1).First(m => m.Ours && m.Kind == BattleUnitKind.Ship && !m.Leads && m.Label.Length == 0);
        var publicRow = home.SharedRows().First(r => r.Ours && r.Members.Any(m => home.PublicUnit(m.DisplayId) == escort.LogId));
        int index = home.SharedRows().FindIndex(r => r.DisplayRow == publicRow.DisplayRow);
        away.Rows[index].ToggleCommand.Execute(null);
        Assert.True(Labels() != labels && escort.Label.Length > 0 && plot.Selected().Count == 0,
            "expanding a guest group reveals its ships without moving the view");
        away.Rows[index].ToggleCommand.Execute(null);
        Assert.True(Labels() == labels, "collapsing restores public labels");

        // Equal captions, and an opening whose leader gains a new casualty suffix.
        var display = DynamicCampaignMod.Core.Multiplayer.MapBriefing.Read<Newtonsoft.Json.Linq.JObject>(initial);
        var rows = (Newtonsoft.Json.Linq.JArray)display["Rows"];
        var choices = rows.Where(r => r["Card"] is Newtonsoft.Json.Linq.JObject).Take(2).ToArray();
        Assert.True(choices.Length == 2, "two public rows");
        choices[0]["Leader"] = choices[1]["Leader"] = "Flight";
        choices[0]["Card"]["Title"] = "First";
        choices[1]["Card"]["Title"] = "Second";
        void Present() => away.Apply(id, DynamicCampaignMod.Core.Multiplayer.MapBriefing.Compress(
            display.ToString(Newtonsoft.Json.Formatting.None)));
        Present();
        away.Rows[rows.IndexOf(choices[1])].SelectCommand.Execute(null);
        Assert.True(away.Rows.Count(r => r.Selected) == 1 && away.CardTitle == "Second" &&
            away.FeedTitle.Contains("selection"), "the second identical caption owns its own card");
        choices[1]["Leader"] = "Flight, one lost";
        Present();
        Assert.True(away.CardTitle == "Second" && away.Rows.Single(r => r.Selected).Leader == "Flight, one lost",
            "a changed label keeps the same selection");
        away.ClearCommand.Execute(null);
        Assert.True(plot.Extent(1) == bounds && plot.Selected().Count == 0, "whole engagement restored");
    }

    public static void MultiplayerViewerDisclosesSalvoOutcomesOnlyAfterArrival()
    {
        int flying = 0, stopped = 0, hits = 0, hidden = 0;
        // The ordinary contact can identify all its shooters. The seeded
        // carrier scenario also exercises a known masked launch from the east.
        Run Masked()
        {
            var catalog = SnapshotCatalog.Load(1985);
            var definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            var plan = DynamicCampaignMod.Core.Sim.Benchmarking.BigBattles.Build(
                DynamicCampaignMod.Core.Sim.Benchmarking.BigBattles.Of("big-carrier"), definition,
                catalog, new DateTime(1985, 6, 1), out string refused);
            Assert.True(refused == null, "seeded carrier battle");
            var world = new CampaignSim(StateFactory.Create(definition, catalog), TestWorld.Nav, catalog);
            return Watch(world, plan, 66, unseen: true);
        }
        foreach (var run in new[] { Open(false), Open(true), Masked() })
        {
            int airborne = 0;
            var away = new GuestBattleViewer(run.Sim, run.Pictures);
            var display = (IBattlePlot)away;
            run.Viewer.Speed = 1;
            var sampled = new HashSet<string>();
            for (int i = 0; i < 900 && !run.Viewer.Ended; ++i)
            {
                run.Viewer.Tick(0.1);
                var current = run.Viewer.Tracks();
                if (!current.Any(t => t.Progress >= 0 && t.Progress <= 2.5 &&
                    sampled.Add($"{run.Viewer.Index}/{t.Unseen}/{(t.Progress < 1 ? "flight" : t.Hits > 0 ? "hit" : t.Stopped > 0 ? "stop" : "miss")}")))
                    continue;
                run.Model.Refresh();
                var extent = run.Viewer.PublicExtent();
                var visible = run.Viewer.PublicMarks(600 / Math.Max(1, extent.Span)).Select(m => m.LogId).ToHashSet();
                var expected = current.Where(t => t.Progress >= 0 && t.Progress <= 2.5 && visible.Contains(t.To) &&
                    (t.Unseen ? t.Compass >= 0 : visible.Contains(t.From))).ToList();
                away.Apply(run.Plan.Engagement.Id, GuestBattleViewer.Capture(run.Model));
                var actual = display.Tracks().ToList();
                Assert.True(actual.Count == expected.Count, "no dropped visible or sector-based tracks");
                for (int shot = 0; shot < expected.Count; ++shot)
                {
                    var source = expected[shot];
                    var guest = actual[shot];
                    Assert.True(guest.Unseen == source.Unseen && guest.Compass == source.Compass &&
                        guest.Phase == source.Phase && guest.To == run.Model.PublicUnit(source.To) &&
                        Math.Abs(guest.Progress - source.Progress) < 1e-8, "same public target, time, phase and bearing");
                }
                foreach (var t in actual)
                {
                    Assert.True(display.Spot(t.To, 1).HasValue && t.Progress >= 0 && t.Progress <= 2.5, "public target and active track");
                    if (t.Unseen)
                    {
                        ++hidden;
                        var sector = display.Sectors().Single(x => x.Compass == t.Compass);
                        var middle = display.RingCentre();
                        double dx = t.FromX - middle.X, dy = t.FromY - middle.Y;
                        Assert.True(t.From == -1 && Math.Abs(Math.Sqrt(dx * dx + dy * dy) -
                            (sector.Lo + sector.Hi) / 2) < 1e-6, "show only the sector centre of a hidden launch");
                    }
                    else Assert.True(display.Spot(t.From, 1).HasValue, "visible shooter");
                    if (t.Progress < 1)
                    {
                        ++flying;
                        ++airborne;
                        Assert.True(t.Stopped == 0 && t.Hits == 0, "a flying missile shows neither a cross nor an impact");
                    }
                    else
                    {
                        stopped += t.Stopped;
                        hits += t.Hits;
                    }
                }
            }
            Assert.True(airborne > 0, "in-flight samples from this visibility mode");
        }
        Assert.True(hidden > 0, "exercise an actual masked launch through the guest viewer");
        Assert.True(flying > 0 && stopped > 0 && hits > 0, $"flights {flying}, interceptions {stopped}, hits {hits}");
    }

    public static void MultiplayerCarrierAndWithdrawalOrdersRejectCompetingClicks()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var plan = DynamicCampaignMod.Core.Sim.Benchmarking.BigBattles.Build(
            DynamicCampaignMod.Core.Sim.Benchmarking.BigBattles.Of("big-carrier"), definition,
            catalog, new DateTime(1985, 6, 1), out _);
        var world = new CampaignSim(StateFactory.Create(definition, catalog), TestWorld.Nav, catalog);
        var run = Watch(world, plan, 66);
        for (int i = 0; i < 400 && !run.Viewer.Ended && !run.Viewer.Rows().Any(x => x.Ours && x.CanHold); i++)
            run.Viewer.Tick(0.5);
        run.Viewer.Speed = 0;
        var home = run.Model;
        home.Refresh();
        var guest = TestWorld.NewSim();
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new DynamicCampaignMod.Core.Multiplayer.MapClient(() => 0);
        var link = new DynamicCampaignMod.Core.Multiplayer.CampaignLink(world, () => 0);
        Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "viewer link");
        var away = new GuestBattleViewer(guest, run.Pictures);
        DynamicCampaignMod.Core.Multiplayer.Decision order = null;
        guest.SubmitOrder = r => order = DynamicCampaignMod.Core.Multiplayer.GuestProjection.Unpack<
            DynamicCampaignMod.Core.Multiplayer.Decision>(r.Type);
        void Present() => away.Apply(plan.Engagement.Id, GuestBattleViewer.Capture(home));
        Present();

        var row = away.Rows.First(r => r.Ours && r.HoldVisibility == Visibility.Visible);
        row.HoldCommand.Execute(null);
        Assert.True(order.Kind == "viewer-hold" && order.On != row.HoldOn, "guest requests a specific carrier policy");
        home.SharedRows().First(r => r.Ours && r.DisplayId == order.Target && r.Leader == order.Text).HoldCommand.Execute(null);
        int version = run.Orders.Version;
        Assert.True(GuestBattleViewer.Give(home, order) != null && run.Orders.Version == version, "the policy cannot toggle twice");
        Present();
        var updated = away.Rows.First(r => r.Ours && r.Leader == row.Leader);
        Assert.True(updated.HoldOn == order.On, "the guest sees the accepted policy");
        updated.HoldCommand.Execute(null);
        Assert.True(GuestBattleViewer.Give(home, order) == null, "the guest can deliberately reverse a confirmed change");

        Present();
        away.Rows.First(r => r.Ours && r.BreakOffEnabled).BreakOffCommand.Execute(null);
        Assert.True(order.Kind == "viewer-break" && GuestBattleViewer.Give(home, order) == null, "withdraw the reviewed group");
        version = run.Orders.Version;
        Assert.True(GuestBattleViewer.Give(home, order) != null && run.Orders.Version == version, "one withdrawal per group");
        Assert.True(run.Applied == 0, "interaction never settles the battle");
        home.BreakOffAllCommand.Execute(null);
        Present();
        bool fight = home.FightToEnd;
        order = null;
        home.FightToEnd = !fight;
        away.FightToEnd = !fight;
        Assert.True(!away.BreakOffAllEnabled && order == null && home.FightToEnd == fight && away.FightToEnd == fight,
            "neither player can request a contradictory policy during withdrawal");
    }

    public static void MultiplayerViewerMatchesTheFriendlyLeaderAndRejectsAnOutdatedToggle()
    {
        var run = Open();
        var home = run.Model;
        PlayPastHold(run);
        run.Viewer.Speed = 0;
        home.Refresh();
        var guest = TestWorld.NewSim();
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new DynamicCampaignMod.Core.Multiplayer.MapClient();
        var link = new DynamicCampaignMod.Core.Multiplayer.CampaignLink(run.Sim);
        Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "shared battle");
        DynamicCampaignMod.Core.Multiplayer.MapRequest sent = null;
        guest.SubmitOrder = r => sent = r;
        var view = new GuestBattleViewer(guest, run.Pictures);
        void Display() => view.Apply(run.Plan.Engagement.Id, GuestBattleViewer.Capture(home));
        Display();
        var row = view.Rows.First(r => r.Ours && r.RadarsVisibility == Visibility.Visible);
        bool initial = row.RadarsOn;
        row.RadarsCommand.Execute(null);
        var action = DynamicCampaignMod.Core.Multiplayer.GuestProjection.Unpack<DynamicCampaignMod.Core.Multiplayer.Decision>(sent.Type);
        Assert.True(action.Kind == "viewer-radar" && action.On != initial, "requested radar state");
        int target = action.Target;
        action.Target = int.MaxValue;
        Assert.True(GuestBattleViewer.Give(home, action) != null, "a matching label cannot authorize another unit");
        action.Target = target;
        action.Index = int.MaxValue;
        Assert.True(GuestBattleViewer.Give(home, action) == null, "row order does not select the target");
        home.Refresh();
        Display();
        Assert.True(view.Rows.Any(r => r.Ours && r.Leader == row.Leader && r.RadarsOn == !initial) &&
            GuestBattleViewer.Give(home, action) != null, "both views agree and the old toggle cannot reverse itself");
        view.Apply(run.Plan.Engagement.Id + 1, GuestBattleViewer.Capture(home));
        sent = null;
        row.RadarsCommand.Execute(null);
        Assert.True(view.Encounter == run.Plan.Engagement.Id + 1 && sent == null,
            "a command retained by an earlier viewer cannot act in a later battle");
    }

    public static void ABattleOpensWithTheFramesTexts()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        Assert.True(m.Tabs.Select(t => t.Name).SequenceEqual(new[] { "Battle" }), "one tab until it is over");
        Assert.True(m.OurName == run.Sim.State.Definition.Side(run.Plan.Engagement.PlayerSideId).name && m.EnemyName == run.Sim.State.Definition.Side(run.Plan.Engagement.EnemySideId).name, $"{m.OurName} vs {m.EnemyName}");
        Assert.True(m.OurFlag != null && m.EnemyFlag != null && run.Pictures.Flags.Count == 2 && m.OurFlagVisibility == Visibility.Visible, "both flags");
        Assert.True(m.Playback.Select(c => c.Name).SequenceEqual(new[] { "Pause", "×1", "×2", "×4" }) && m.FeedSwitch.Select(c => c.Name).SequenceEqual(new[] { "Events", "Salvos" }), "the switches");
        Assert.True(m.Playback.Single(c => c.On).Name == "×1" && m.FeedSwitch.Single(c => c.On).Name == "Events", "speed and feed chosen");
        Assert.True(m.Context == m.BannerTitle && m.Context.StartsWith("Contact, ", StringComparison.Ordinal) && m.BannerWhy.Length > 0, $"context: {m.Context}");
        Assert.True(m.FeedTitle == "Events" && m.FeedEmpty == "Nothing has happened yet." && m.FeedEmptyVisibility == Visibility.Visible, $"{m.FeedTitle}, {m.FeedEmpty}");
        Assert.True(m.Legend == "Cells: grey untouched, amber damaged, red hit hard, black lost; dark: not fought. Click a group, a cell or a symbol to follow it.", m.Legend);
        Assert.True(m.BreakOffAllText == "Break off all" && m.BreakOffAllEnabled && m.OrdersVisibility == Visibility.Visible && m.SkipVisibility == Visibility.Visible, "orders offered");
        Assert.True(m.CardVisibility == Visibility.Collapsed && m.OverVisibility == Visibility.Collapsed && m.ReplayVisibility == Visibility.Collapsed && m.BarVisibility == Visibility.Visible, "no card, no end, no replay");
        // The KPIs: what the rows say.
        int ours = run.Viewer.Rows().Where(r => r.Ours).Sum(r => r.Segments.Count);
        Assert.True(m.Header[0].Key == "OURS LEFT" && m.Header[0].Value == $"{ours} of {ours}" && m.Header[0].Sub == "", $"{m.Header[0].Value} / {m.Header[0].Sub}");
        Assert.True(m.Header[1].Key == "THEIRS LEFT" && m.Header[2].Key == "SALVOS" && m.Header[2].Value == "0" && m.Header[2].Sub == "", $"{m.Header[1].Key}, {m.Header[2].Value}");
        Assert.True(m.Header.Kpis.Count(k => k.Visibility == Visibility.Visible) == 3, "three boxes");
        NothingLogged("opened");
    }

    public static void TheHalfHourBannerShowsOnce()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        PlayToFirstBand(run);
        Assert.True(run.Viewer.Holding && m.HoldVisibility == Visibility.Visible, "the banner holds");
        Assert.True(m.Context == run.Viewer.Status() && m.Context != m.BannerTitle && m.WhyVisibility == Visibility.Collapsed, $"while it holds: {m.Context}; {m.WhyVisibility}");
        PlayPastHold(run);
        Assert.True(!run.Viewer.Holding && m.HoldVisibility == Visibility.Collapsed && m.Context == m.BannerTitle && m.WhyVisibility == Visibility.Visible, $"after: {m.Context}");
        Assert.True(m.BannerTitle.StartsWith("Phase 1 of up to ", StringComparison.Ordinal), m.BannerTitle);
    }

    public static void EveryControlThroughItsCommand()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        DynamicCampaignMod.Game.Session.ModOptions options = DynamicCampaignMod.Game.Session.ModOptions.Current;
        options.ViewerSpeed = 1;
        PlayPastHold(run);
        foreach (var (command, name, speed) in new[] { (m.Speed2Command, "×2", 2.0), (m.Speed4Command, "×4", 4.0), (m.Speed1Command, "×1", 1.0) })
        {
            command.Execute(null);
            Assert.True(run.Viewer.Speed == speed && options.ViewerSpeed == speed && m.Playback.Single(c => c.On).Name == name, $"{name}: {run.Viewer.Speed}");
        }
        m.PauseCommand.Execute(null);
        Assert.True(run.Viewer.Speed == 0 && m.Playback[0].Name == "Play" && m.Playback.Single(c => c.On).Name == "Play", "paused");
        m.PauseCommand.Execute(null);
        Assert.True(run.Viewer.Speed == 1 && m.Playback[0].Name == "Pause" && m.Playback.Single(c => c.On).Name == "×1", "playing again");
        // Esc pauses it (CampaignUI.ViewerFrame): seen at the next refresh.
        m.Pause();
        m.Refresh();
        Assert.True(m.Playback[0].Name == "Play", "Esc");
        m.PauseCommand.Execute(null);
        Assert.True(run.Viewer.Speed == 1, "Esc: the speed kept");
        // AUTO.
        Assert.True(m.AutoOn, "AUTO on");
        m.AutoZoom = false;
        Assert.True(!m.AutoOn, "AUTO off");
        m.AutoZoomCommand.Execute(null);
        Assert.True(m.AutoOn && m.AutoZoom, "AUTO again");
        // The feed's switch.
        m.SalvosCommand.Execute(null);
        Assert.True(m.FeedTitle == "Salvos" && m.LogVisibility == Visibility.Visible && m.FeedVisibility == Visibility.Collapsed && m.FeedSwitch.Single(c => c.On).Name == "Salvos", m.FeedTitle);
        m.EventsCommand.Execute(null);
        Assert.True(m.FeedTitle == "Events" && m.LogVisibility == Visibility.Collapsed && m.FeedVisibility == Visibility.Visible && m.FeedSwitch.Single(c => c.On).Name == "Events", m.FeedTitle);
        // A group selected, its units folded out and one of them; the card; cleared.
        RowItem group = m.Rows.First(r => r.Ours && r.ExpandVisibility == Visibility.Visible);
        group.SelectCommand.Execute(null);
        RowItem selected = m.Rows.Single(r => r.Leader == group.Leader);
        Assert.True(selected.Selected && m.Rows.Count(r => r.Selected) == 1 && m.CardVisibility == Visibility.Visible && m.FeedTitle == "Events: the selection only", m.FeedTitle);
        Assert.True(m.CardKind == "Ours · DD · Test" && m.CardProfile != null && m.CardFlag != null && m.CardUnknownVisibility == Visibility.Collapsed && m.ReferenceVisibility == Visibility.Visible, m.CardKind);
        Assert.True(m.CardFired.StartsWith("Fired: ", StringComparison.Ordinal) && m.CardHitBy.StartsWith("Hit by: ", StringComparison.Ordinal) && m.CardLeft.StartsWith("Weapons left: ", StringComparison.Ordinal), m.CardFired);
        m.ReferenceCommand.Execute(null);
        Assert.True(run.Pictures.Opened.Count == 1 && !string.IsNullOrEmpty(run.Pictures.Opened[0]), "the reference opened");
        selected.ToggleCommand.Execute(null);
        selected = m.Rows.Single(r => r.Leader == group.Leader);
        Assert.True(selected.ExpandText == "−" && selected.ExpandText[0] == '−' && selected.Members.Count > 1, "folded out");
        RowItem member = selected.Members[1];
        member.SelectCommand.Execute(null);
        member = m.Rows.Single(r => r.Leader == group.Leader).Members.Single(u => u.Leader == member.Leader);
        Assert.True(member.Selected && m.CardTitle == member.Leader, $"{m.CardTitle}");
        selected = m.Rows.Single(r => r.Leader == group.Leader);
        selected.ToggleCommand.Execute(null);
        Assert.True(m.Rows.Single(r => r.Leader == group.Leader).ExpandText == "+", "folded in");
        m.ClearCommand.Execute(null);
        Assert.True(m.CardVisibility == Visibility.Collapsed && m.CardTitle == "" && m.Rows.All(r => !r.Selected) && m.FeedTitle == "Events", "cleared");
        // A band's cell selects its group too.
        m.Rows.First(r => r.Ours).Cells[0].SelectCommand.Execute(null);
        Assert.True(m.Rows.First(r => r.Ours).Selected, "by a cell");
        m.ClearCommand.Execute(null);
        // The orders.
        RowItem ship = m.Rows.First(r => r.RadarsVisibility == Visibility.Visible);
        bool radiating = run.Viewer.Rows().First(r => r.Leader == ship.Leader).Radiating;
        Assert.True(ship.RadarsText == (radiating ? "Radars on" : "Radars off") && ship.RadarsOn == radiating && ship.BreakOffText == "Break off" && ship.BreakOffEnabled, ship.RadarsText);
        ship.RadarsCommand.Execute(null);
        ship = m.Rows.Single(r => r.Leader == ship.Leader);
        Assert.True(ship.RadarsText == (radiating ? "Off next" : "On next") && ship.RadarsOn == !radiating, ship.RadarsText);
        ship.RadarsCommand.Execute(null);
        ship = m.Rows.Single(r => r.Leader == ship.Leader);
        Assert.True(ship.RadarsText == (radiating ? "On next" : "Off next") && ship.RadarsOn == radiating, ship.RadarsText);
        ship.BreakOffCommand.Execute(null);
        ship = m.Rows.Single(r => r.Leader == ship.Leader);
        Assert.True(ship.BreakOffText == "Breaking off" && !ship.BreakOffEnabled, ship.BreakOffText);
        m.FightToEnd = true;
        Assert.True(run.Orders.FightToEnd, "Fight to the end");
        m.BreakOffAllCommand.Execute(null);
        Assert.True(run.Orders.BreakOffAll && m.BreakOffAllText == "Breaking off" && !m.BreakOffAllEnabled, m.BreakOffAllText);
        NothingLogged("the controls");
    }

    public static void ACarriersHoldOrderReads()
    {
        // (The hold's words: a group offering it, built by hand: the sim's two groups here have no carrier.)
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        foreach (string text in new[] { m.BreakOffAllText })
            Assert.True(text.Length > 0, "(a model)");
        var row = new BattleViewer.Row { Key = "x", Leader = "Kitty Hawk", Ours = true, CanHold = true, Holding = true, Held = true };
        row.OrderKeys.Add("x");
        MethodInfo item = typeof(BattleViewerViewModel).GetMethod("Item", BindingFlags.NonPublic | BindingFlags.Instance);
        var none = new HashSet<int>();
        RowItem Made(bool holding, bool held)
        {
            row.Holding = holding;
            row.Held = held;
            return (RowItem)item.Invoke(m, new object[] { row, none, false, new List<BattleLogs.BandColumn>() });
        }
        foreach (var (holding, held, text, lit) in new[] { (true, true, "Hold", true), (false, false, "Closing", false), (false, true, "Close next", false), (true, false, "Hold next", true) })
        {
            RowItem made = Made(holding, held);
            Assert.True(made.HoldText == text && made.HoldOn == lit && made.HoldVisibility == Visibility.Visible, $"{holding}, {held}: {made.HoldText}");
        }
        Made(true, true).HoldCommand.Execute(null);
        Assert.True(!run.Orders.HoldsAtRange("x"), "the order given");
    }

    // With the clock held each input alone moves what it should: the integer gate misses none.
    public static void EachInputAloneIsSeenPaused()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        PlayPastHold(run);
        run.Viewer.Speed = 0;
        m.Refresh();
        string before = Shown(m);
        void Moved(string what, Action change, Func<bool> shows)
        {
            change();
            m.Refresh();
            Assert.True(shows(), $"{what}: not shown");
            string shown = Shown(m), fresh = Fresh(run);
            Assert.True(shown == fresh, $"{what}: {string.Join(" || ", shown.Split('\n').Zip(fresh.Split('\n')).Where(p => p.First != p.Second).Take(2))}");
        }
        RowItem ship = m.Rows.First(r => r.RadarsVisibility == Visibility.Visible);
        string key = run.Viewer.Rows().First(r => r.Leader == ship.Leader).Key;
        // (Orders given behind the model's back, as nothing in the game does: only the order's version can show them.)
        Moved("radars", () => run.Orders.Radars(key, !ship.RadarsOn), () => m.Rows.First(r => r.Leader == ship.Leader).RadarsText == (ship.RadarsOn ? "Off next" : "On next"));
        Moved("a break off", () => run.Orders.BreakOff(key), () => m.Rows.First(r => r.Leader == ship.Leader).BreakOffText == "Breaking off");
        Moved("all off", () => run.Orders.BreakOffSide(), () => m.BreakOffAllText == "Breaking off" && !m.BreakOffAllEnabled);
        Moved("a selection", () => run.Viewer.SelectRow(key), () => m.Rows.First(r => r.Leader == ship.Leader).Selected && m.CardVisibility == Visibility.Visible);
        Moved("a unit's selection", () => run.Viewer.Select(run.Viewer.Rows().First(r => r.Key == key).LeaderId), () => m.CardVisibility == Visibility.Visible && m.Rows.All(r => !r.Selected));
        Moved("none", () => run.Viewer.ClearSelection(), () => m.CardVisibility == Visibility.Collapsed);
        Moved("a fold", () => run.Viewer.Toggle(key), () => m.Rows.First(r => r.Leader == ship.Leader).ExpandText == "−");
        Moved("the speed", () => run.Viewer.Speed = 2, () => m.Playback.Single(c => c.On).Name == "×2");
        run.Viewer.Speed = 0;
        Moved("the tick", () => run.Orders.FightToEnd = true, () => m.FightToEnd);
        Assert.True(before != Shown(m), "(the model moved)");
        NothingLogged("inputs");
    }

    // Every step of a whole battle, played, its salvos' view too, as a model with no gate says: the gate hides nothing.
    public static void TheGateHidesNothingOverAWholeBattle()
    {
        foreach (bool salvos in new[] { false, true })
        {
            Run run = Open();
            BattleViewerViewModel m = run.Model;
            if (salvos)
                m.SalvosCommand.Execute(null);
            run.Viewer.SelectRow(run.Viewer.Rows().First(r => r.Ours).Key);
            int steps = 0;
            for (int i = 0; i < 4000 && !run.Viewer.Ended; i++)
            {
                run.Viewer.Tick(0.1);
                if (i % 3 != 0)
                    continue;
                m.Refresh();
                steps++;
                string fresh = Shown(Ungated(run, salvos));
                string shown = Shown(m);
                Assert.True(shown == fresh, $"step {i} (band {run.Viewer.Index}, clock {run.Viewer.Clock:0.00}): {string.Join(" || ", shown.Split('\n').Zip(fresh.Split('\n')).Where(p => p.First != p.Second).Take(2))}");
            }
            Assert.True(run.Viewer.Ended && steps > 30, $"(played {steps})");
        }
        NothingLogged("played");
    }

    public static void TheEndAppliesOnceTheReportOfferedNotChosen()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        Assert.True(run.Ended == 0 && !m.EndTold, "not yet");
        m.SkipCommand.Execute(null);
        Assert.True(run.Ended == 1 && run.Applied == 1 && m.EndTold, $"ended {run.Ended}, applied {run.Applied}");
        for (int i = 0; i < 5; i++)
            m.Refresh();
        Assert.True(run.Ended == 1 && run.Applied == 1, "once");
        BattleReport report = run.Sim.State.Reports.Last(r => r.EngagementId == run.Plan.Engagement.Id);
        Assert.True(!m.ReportChosen && m.Tabs.Select(t => t.Name).SequenceEqual(new[] { "Battle", "Action report" }), "offered, not chosen");
        Assert.True(m.OverVisibility == Visibility.Visible && m.OverResult == report.Outcome && m.OverReason.Length > 0 && m.PlaybackVisibility == Visibility.Collapsed && m.BarVisibility == Visibility.Collapsed
                    && m.OrdersVisibility == Visibility.Collapsed && m.SkipVisibility == Visibility.Collapsed, $"{m.OverResult}; {m.OverReason}");
        Assert.True(m.Tone == (report.Outcome == "Victory" ? "Good" : report.Outcome == "Defeat" ? "Bad" : ""), m.Tone);
        Assert.True(m.Context.StartsWith("Battle over · ", StringComparison.Ordinal) && m.Context == $"Battle over · {m.BannerWhy}", m.Context);
        Assert.True(m.Rows.All(r => r.OrdersVisibility == Visibility.Collapsed), "no orders once over");
        // See the report, back to the battle, the replay: sought both ways, to the end.
        m.SeeReportCommand.Execute(null);
        Assert.True(m.ReportChosen && m.ReportVisibility == Visibility.Visible && m.BattleVisibility == Visibility.Collapsed && m.PlaybackVisibility == Visibility.Collapsed, "the report");
        m.Tabs[0].Command.Execute(null);
        Assert.True(!m.ReportChosen && m.BattleVisibility == Visibility.Visible && m.ReportVisibility == Visibility.Collapsed, "the battle");
        m.ReplayCommand.Execute(null);
        int halves = run.Viewer.Frames.Count(f => f.Round >= 0 && !f.Done);
        Assert.True(run.Viewer.Replaying && m.ReplayVisibility == Visibility.Visible && m.PlaybackVisibility == Visibility.Visible && m.BarVisibility == Visibility.Visible && m.AutoZoom, "replaying");
        Assert.True(m.ReplayText == $"Half hour 1 of {halves}" && m.Header[2].Value == "0", $"{m.ReplayText}, {m.Header[2].Value}");
        m.ReplayNextCommand.Execute(null);
        Assert.True(m.ReplayText == $"Half hour 2 of {halves}", m.ReplayText);
        m.ReplayBackCommand.Execute(null);
        Assert.True(m.ReplayText == $"Half hour 1 of {halves}", m.ReplayText);
        for (int i = 0; i < halves + 3; i++)
            m.ReplayNextCommand.Execute(null);
        Assert.True(m.ReplayText == $"The end of {halves}" && m.OverVisibility == Visibility.Visible && m.ReplayVisibility == Visibility.Visible && m.BarVisibility == Visibility.Visible, m.ReplayText);
        Assert.True(run.Ended == 1 && run.Applied == 1, "a replay applies nothing");
        m.ContinueCommand.Execute(null);
        Assert.True(run.Continued == 1, "CONTINUE");
        // Reopened: a new battle's new model, nothing of the old.
        var (sim, contact) = AContact();
        Run again = Watch(sim, ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact)), ContactDefaults.Seed(contact));
        Assert.True(again.Model.Tabs.Count == 1 && again.Model.OverVisibility == Visibility.Collapsed && again.Ended == 0, "reopened");
        NothingLogged("the end");
    }

    public static void APlayedOutBattleEndsAsASkippedOne()
    {
        Run run = Open();
        PlayToEnd(run);
        Assert.True(run.Viewer.Ended && run.Ended == 1 && run.Applied == 1, "played out");
        Assert.True(Shown(run.Model) == Shown(RefreshedCopy(run)), "as a fresh model");
    }

    private static BattleViewerViewModel RefreshedCopy(Run run)
    {
        BattleViewerViewModel fresh = Ungated(run, false);
        fresh.ReportReady(run.Sim.State.Reports.LastOrDefault(r => r.EngagementId == run.Plan.Engagement.Id && r.AutoResolved));
        return fresh;
    }

    // The report handed back: none (a test's that could not be made), a played battle's (no log) and an older save's (none of the new fields).
    public static void AnyReportCanBeHandedBack()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        m.ReportReady(null);
        Assert.True(m.OverReason == "Its report could not be shown here (the Action report tab says where it is)" && m.OverResult == "The battle is over" && m.Tone == "", m.OverReason);
        Assert.True(m.Tabs.Count == 2, "offered");

        var (sim, contact) = AContact();
        BattlePlan plan = ContactDefaults.Plan(sim, contact, ContactDefaults.Preset(sim, contact));
        sim.Battles.Apply(plan, new HashSet<string> { plan.Units.First(u => u.SideId == contact.PlayerSideId && u.Kind == BattleUnitKind.Ship).Tag }, 1.5);
        BattleReport played = sim.State.Reports.Last(r => r.EngagementId == contact.Id);
        Assert.True(!played.AutoResolved, "(a played battle: no log)");
        m = Open().Model;
        m.ReportReady(played);
        string tone = played.Outcome == "Victory" ? "Good" : played.Outcome == "Defeat" ? "Bad" : "";
        Assert.True(m.OverResult == played.Outcome && m.Tone == tone, $"{m.OverResult}, {m.Tone}");

        // (As an older save reads: none of Q3.2's fields.)
        foreach (SideResult side in played.Sides.Values)
        {
            side.LostUnits = side.LostNations = null;
            side.LostValues = null;
        }
        m = Open().Model;
        m.ReportReady(played);
        Assert.True(m.OverResult == played.Outcome && m.Tone == tone && m.OverReason != null, m.OverResult);
        NothingLogged("reports");
    }

    public static void ReportGateIsUntouched()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string campaign = File.ReadAllText(Path.Combine(ui, "CampaignUI.cs"));
        Assert.True(Regex.IsMatch(campaign, @"ReportGate\.Next\(_sim\.State, _scene != null \|\| WindowService\.IsOpen\(ReportWindow\) \|\| _viewer != null"), "a report waits behind the viewer");
        Assert.True(!File.ReadAllText(Path.Combine(ui, "Viewer", "BattleViewerViewModel.cs")).Contains("ReportGate"), "the viewer asks nothing of the gate");
    }

    // ---- The fog ----

    private static Run Foggy() => Open(fog: true);

    public static void TheFogHidesWhatTheReplayDoesNotSee()
    {
        Run run = Foggy();
        BattleViewerViewModel m = run.Model;
        int checkedUnknown = 0, checkedKnown = 0;
        var refused = new HashSet<string>();
        for (int i = 0; i < 4000 && !run.Viewer.Ended; i++)
        {
            run.Viewer.Tick(0.1);
            if (i % 5 != 0)
                continue;
            m.Refresh();
            // The sides' KPIs: exactly what the rows show, never a unit the rows don't.
            List<BattleViewer.Row> rows = run.Viewer.Rows();
            int theirs = rows.Where(r => !r.Ours).Sum(r => r.Segments.Count), lost = rows.Where(r => !r.Ours).Sum(r => r.Segments.Count(s => s.State == BattleViewer.CellState.Lost));
            Assert.True(m.Header[1].Value == (theirs == 0 ? "None held" : $"{theirs - lost} of {theirs}"), $"step {i}: {m.Header[1].Value} of {theirs} held");
            Assert.True(theirs <= run.Viewer.Current.Units.Count(u => !u.Ours), "no more than exist");
            foreach (FrameUnit unit in run.Viewer.Current.Units.Where(u => !u.Ours && !run.Viewer.Visible(u)))
                Assert.True(m.Rows.All(r => !r.Segments.Any(s => s.Tip.StartsWith(run.Viewer.Name(unit.LogId) + ":", StringComparison.Ordinal) && run.Viewer.Known(unit.LogId))), $"{unit.LogId} in the rows unseen");
            foreach (BattleViewer.Row row in rows.Where(r => !r.Ours))
                foreach (int id in row.Units)
                {
                    run.Viewer.Select(id);
                    m.Refresh();
                    bool known = run.Viewer.Known(id);
                    string ini = run.Viewer.Log.Units[id].UnitIni;
                    if (!known)
                    {
                        checkedUnknown++;
                        refused.Add(ini);
                        Assert.True(m.CardProfile == null && m.CardFlag == null && m.CardUnknownVisibility == Visibility.Visible && m.CardProfileVisibility == Visibility.Collapsed
                                    && m.CardFlagVisibility == Visibility.Collapsed && m.ReferenceVisibility == Visibility.Collapsed, $"unit {id}: a picture of what isn't identified");
                        Assert.True(m.CardKind == run.Viewer.CardOf().Kind && m.CardKind.StartsWith("Enemy · ", StringComparison.Ordinal), m.CardKind);
                        Assert.True(!m.CardTitle.Contains(ini, StringComparison.OrdinalIgnoreCase), m.CardTitle);
                        m.ReferenceCommand.Execute(null);
                        Assert.True(run.Pictures.Opened.Count == 0, "no reference of the unknown");
                    }
                    else
                    {
                        checkedKnown++;
                        Assert.True(m.CardProfile != null && m.CardUnknownVisibility == Visibility.Collapsed && m.CardKind.StartsWith("Enemy · DD", StringComparison.Ordinal), m.CardKind);
                    }
                    run.Viewer.Select(id);
                }
        }
        m.Refresh();
        Assert.True(checkedUnknown > 0, $"(an enemy not identified met: {checkedUnknown}, identified {checkedKnown})");
        Assert.True(!run.Pictures.Typed.Any(t => refused.Contains(t) && !run.Plan.Units.Any(u => u.UnitIni == t && u.SideId == run.Plan.Engagement.PlayerSideId) && !KnownSometime(run, t)), "the class of an unknown never asked");
        NothingLogged("the fog");
    }

    private static bool KnownSometime(Run run, string ini) => run.Viewer.Log.Units.Any(u => u.UnitIni == ini && run.Viewer.Known(u.Id));

    // The sides' KPIs, each case exactly: lost taken off, damaged counted, the words.
    public static void TheSidesKpisReadExactly()
    {
        MethodInfo show = typeof(BattleViewerViewModel).GetMethod("ShowSide", BindingFlags.NonPublic | BindingFlags.Static);
        var row = new BattleViewer.Row { Ours = true };
        foreach (BattleViewer.CellState state in new[] { BattleViewer.CellState.Lost, BattleViewer.CellState.Lost, BattleViewer.CellState.Hard, BattleViewer.CellState.Damaged, BattleViewer.CellState.Untouched })
            row.Segments.Add(new BattleViewer.Segment { State = state });
        var other = new BattleViewer.Row { Ours = false };
        other.Segments.Add(new BattleViewer.Segment { State = BattleViewer.CellState.Lost });
        var rows = new List<BattleViewer.Row> { row, other };
        var kpi = new Kpi();
        void Show(bool ours) => show.Invoke(null, new object[] { kpi, "Key", rows, ours, "tip" });
        Show(true);
        Assert.True(kpi.Key == "KEY" && kpi.Value == "3 of 5" && kpi.Sub == "2 lost · 2 damaged" && kpi.Tip == "tip", $"{kpi.Value} / {kpi.Sub}");
        Show(false);
        Assert.True(kpi.Value == "0 of 1" && kpi.Sub == "1 lost", $"{kpi.Value} / {kpi.Sub}");
        row.Segments.RemoveRange(0, 2);
        Show(true);
        Assert.True(kpi.Value == "3 of 3" && kpi.Sub == "2 damaged", $"{kpi.Value} / {kpi.Sub}");
        row.Segments.RemoveRange(0, 2);
        Show(true);
        Assert.True(kpi.Value == "1 of 1" && kpi.Sub == "", $"{kpi.Value} / {kpi.Sub}");
        rows.Clear();
        Show(false);
        Assert.True(kpi.Value == "None held" && kpi.Sub == "", kpi.Value);
    }

    // Before anything of the enemy is held the header says so; salvos from a launcher not held count, naming nothing.
    public static void NoneHeldReads()
    {
        Run run = Foggy();
        BattleViewerViewModel m = run.Model;
        if (run.Viewer.Rows().All(r => r.Ours))
            Assert.True(m.Header[1].Value == "None held" && m.Header[1].Sub == "", m.Header[1].Value);
        else
            Assert.True(m.Header[1].Value.Contains(" of ", StringComparison.Ordinal), m.Header[1].Value);
        Assert.True(m.Header[1].Tip == "Only the enemy units we have held so far: there may be more", m.Header[1].Tip);
    }

    // ---- Performance ----

    private static long Allocated(Action a, int times)
    {
        GC.Collect();
        long from = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < times; i++)
            a();
        return GC.GetAllocatedBytesForCurrentThread() - from;
    }

    public static void PausedNothingIsRebuiltOrAllocated()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        PlayPastHold(run);
        Play(run, 3);
        run.Viewer.Speed = 0;
        m.SalvosCommand.Execute(null);
        m.EventsCommand.Execute(null);
        m.Refresh();
        List<RowItem> rows = m.Rows;
        List<FeedItem> feed = m.FeedItems;
        var told = new List<string>();
        m.PropertyChanged += (sender, args) => told.Add(args.PropertyName);
        for (int i = 0; i < 20; i++)
            m.Refresh();
        Assert.True(told.Count == 0 && ReferenceEquals(rows, m.Rows) && ReferenceEquals(feed, m.FeedItems), $"told {string.Join(",", told.Take(6))}");
        long bytes = Allocated(m.Refresh, 2000);
        Assert.True(bytes == 0, $"{bytes} bytes paused");
        // With a selection, unit list folded out, over and in the report tab too.
        m.Rows.First(r => r.Ours).SelectCommand.Execute(null);
        m.Refresh();
        bytes = Allocated(m.Refresh, 2000);
        Assert.True(bytes == 0, $"{bytes} bytes with a selection");
        m.SkipCommand.Execute(null);
        m.Refresh();
        bytes = Allocated(m.Refresh, 2000);
        Assert.True(bytes == 0, $"{bytes} bytes over");
        m.SeeReportCommand.Execute(null);
        m.Refresh();
        bytes = Allocated(m.Refresh, 2000);
        Assert.True(bytes == 0, $"{bytes} bytes on the report tab");
    }

    public static void PlayingTheRowsAreRebuiltOnChangeOnly()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        PlayPastHold(run);
        int rebuilt = 0, keys = 0, refreshes = 0;
        var told = new Dictionary<string, int>();
        m.PropertyChanged += (sender, args) =>
        {
            told[args.PropertyName] = (told.TryGetValue(args.PropertyName, out int n) ? n : 0) + 1;
            if (args.PropertyName == nameof(m.Rows))
                rebuilt++;
        };
        int band = run.Viewer.Index;
        for (int i = 0; i < 200 && run.Viewer.Index == band && !run.Viewer.Ended; i++)
        {
            run.Viewer.Tick(0.1);
            if (i % 2 != 0)
                continue;
            m.Refresh();
            refreshes++;
            keys++;
        }
        // (The band's hits landing is the one change in it: the rows once, not at every refresh.)
        Assert.True(refreshes > 20 && rebuilt <= 3, $"{rebuilt} rebuilt in {refreshes} refreshes");
        foreach (string name in new[] { nameof(m.Context), nameof(m.ReplayText), nameof(m.BreakOffAllText), nameof(m.PlaybackVisibility), nameof(m.FightToEnd) })
            Assert.True((told.TryGetValue(name, out int n) ? n : 0) <= 2, $"{name} told {n} times in a band");
    }

    // What a playing refresh allocates, printed: the "before" of this figure is the report's (the same harness over the old model).
    public static void PlayingAllocationsAreMeasured()
    {
        foreach (bool bound in new[] { false, true })
        {
            Run run = Open();
            BattleViewerViewModel m = run.Model;
            PlayPastHold(run);
            long bytes = 0;
            int refreshes = 0, told = 0;
            // (As the view's bindings read what is told; each once, so the figure is the model's, reflection's boxing aside.)
            var getters = new Dictionary<string, MethodInfo>();
            if (bound)
                m.PropertyChanged += (sender, args) =>
                {
                    told++;
                    if (!getters.TryGetValue(args.PropertyName, out MethodInfo getter))
                        getters[args.PropertyName] = getter = typeof(BattleViewerViewModel).GetProperty(args.PropertyName)?.GetGetMethod();
                    getter?.Invoke(m, null);
                };
            for (int i = 0; i < 4000 && !run.Viewer.Ended; i++)
            {
                run.Viewer.Tick(0.1);
                if (i % 3 != 0 || run.Viewer.Ended)
                    continue;
                long from = GC.GetAllocatedBytesForCurrentThread();
                m.Refresh();
                bytes += GC.GetAllocatedBytesForCurrentThread() - from;
                refreshes++;
            }
            Console.WriteLine($"  (playing{(bound ? ", bindings read" : "")}: {bytes / Math.Max(1, refreshes)} bytes a refresh over {refreshes} refreshes, {told / Math.Max(1, refreshes)} told a refresh)");
            Assert.True(refreshes > 10, "(played)");
        }
    }

    // ---- The window parsed and laid out ----

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string View(string name = "BattleViewer.xaml")
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(name), Read);
    }

    // The viewer's content in its real sizes: 1080p and 150 % at the old 80 %, and at its full windows (Sizes) on the common screens.
    private static IEnumerable<(double Width, double Height)> ViewSizes()
    {
        yield return (1024, 550);
        yield return (1536, 852);
        foreach (var (host, height, factor) in new[] { (1920.0, 1028.0, 1.0), (1920.0, 1028.0, 1.5), (1366.0, 716.0, 1.0), (2560.0, 1388.0, 1.0), (1920.0, 1028.0, 0.75) })
        {
            double content = (height - 58 * factor - 26 * factor - 8) / factor;
            var (w, h) = BattleViewerViewModel.Sizes(host, content, factor);
            yield return (w, h - 26);
        }
    }

    private static (FrameworkElement Root, View View) Laid(BattleViewerViewModel model, double width, double height, ref double time)
    {
        var root = (FrameworkElement)GUI.ParseXaml(View());
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        Layout.Settle(view, root, ref time);
        return (root, view);
    }

    private static void Check(FrameworkElement root, double width, double height, string where)
    {
        Layout.Check(root, where);
        var plot = (FrameworkElement)root.FindName("Plot");
        Assert.True(plot.ActualHeight >= 239.5 && plot.ActualWidth >= 300, $"{where}: the plot {plot.ActualWidth:0} x {plot.ActualHeight:0}");
        var list = (FrameworkElement)root.FindName("RowsList");
        var scroll = Layout.Descendants(root).OfType<ScrollViewer>().Single(s => Layout.Descendants(s).Contains(list));
        Assert.True(scroll.ActualHeight >= Math.Min(50, list.ActualHeight) - 0.5 && scroll.ActualHeight <= 300.5, $"{where}: the timeline's rows {scroll.ActualHeight:0} of {list.ActualHeight:0}");
        // No column scrolls sideways; a scroll a column; none in a scroll.
        List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
        Assert.True(scrolls.Count == 2 && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown) && s.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled), $"{where}: {scrolls.Count} scrolls");
        foreach (Button button in Layout.Descendants(root).OfType<Button>().Where(b => Layout.Shown(b) && b.ActualHeight > 0 && !scrolls.Any(s => Layout.Descendants(s).Contains(b))))
        {
            Point at = button.TranslatePoint(new Point(0, 0), root);
            Assert.True(at.X >= -0.5 && at.Y >= -0.5 && at.X + button.ActualWidth <= width + 0.5 && at.Y + button.ActualHeight <= height + 0.5, $"{where}: {button.Content} at {at.X:0}, {at.Y:0}");
        }
    }

    public static void TheWindowLaysOutAtItsSizesInEveryState()
    {
        Assert.True(!Regex.IsMatch(View(), @"<!--\s*include:") && View().Contains("x:Key=\"KpiBox\"") && View().Contains("x:Key=\"ToneHeading\""), "(the shared styles put in)");
        foreach (var (width, height) in ViewSizes())
        {
            string at = $"{width} x {height}";
            Run run = Open();
            BattleViewerViewModel m = run.Model;
            double time = 0;
            var (root, view) = Laid(m, width, height, ref time);
            Check(root, width, height, $"{at}, opened");
            PlayPastHold(run);
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, a band");
            // A unit selected, its group folded out: the card and every unit a row.
            RowItem group = m.Rows.First(r => r.Ours);
            group.ToggleCommand.Execute(null);
            m.Rows.First(r => r.Ours).SelectCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, selected");
            var card = (FrameworkElement)Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == m.CardFired);
            Assert.True(Layout.Shown(card), $"{at}: the card's lines");
            var feed = (FrameworkElement)root.FindName("LogScroll");
            Assert.True(feed.ActualHeight >= 50, $"{at}: the feed {feed.ActualHeight:0}");
            m.SalvosCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, salvos");
            m.EventsCommand.Execute(null);
            Play(run, 4);
            run.Viewer.Speed = 0;
            m.Refresh();
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, later");
            m.SkipCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, over");
            m.ReplayCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Check(root, width, height, $"{at}, replay");
            Button back = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == m.ReplayBackCommand);
            Assert.True(Layout.Shown(back) && Math.Abs(back.ActualHeight - 24) < 0.5, $"{at}: back {back.ActualHeight}");
            NothingLogged(at);
        }
    }

    // A carrier's row with the longest words of every order and a long name, many units, at the narrowest window: every button's label whole.
    public static void TheLongestOrdersFit()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        PlayPastHold(run);
        var row = new BattleViewer.Row { Key = "x", Leader = "Very long carrier battle group name of the Pacific Fleet +11", Ours = true, Ships = true, CanHold = true, Holding = false, Held = true, CanSwitchRadars = true, CanBreakOff = true, Radiating = true, RadarsOrdered = false };
        row.Units.AddRange(Enumerable.Range(0, 40));
        for (int i = 0; i < 40; i++)
            row.Segments.Add(new BattleViewer.Segment { LogId = 0, Fill = 0.5, State = BattleViewer.CellState.Damaged });
        foreach (BattleLogs.BandColumn column in run.Viewer.Columns())
            row.Cells.Add(new BattleViewer.Cell { Key = column.Key, State = BattleViewer.CellState.Hard, Text = "fired 180, 24 hit\ntook 12 hits\n11 lost" });
        row.BreakOffOrdered = true;
        MethodInfo item = typeof(BattleViewerViewModel).GetMethod("Item", BindingFlags.NonPublic | BindingFlags.Instance);
        var made = (RowItem)item.Invoke(m, new object[] { row, new HashSet<int>(), false, run.Viewer.Columns() });
        Assert.True(made.RadarsText == "Off next" && made.BreakOffText == "Breaking off" && made.HoldText == "Close next" && Math.Abs(made.Segments.Sum(s => s.Width + s.Gap.Right) - 108) < 0.5, $"{made.RadarsText}, {made.Segments.Sum(s => s.Width + s.Gap.Right):0}");
        typeof(BattleViewerViewModel).GetProperty(nameof(m.Rows)).SetValue(m, new List<RowItem> { made, made, made, made });
        double time = 0;
        var (root, view) = Laid(m, 1024, 550, ref time);
        Check(root, 1024, 550, "the longest");
        typeof(RowItem).GetProperty(nameof(RowItem.RadarsText)).SetValue(made, "Radars off");
        foreach (string text in new[] { "Hold", "Closing", "Hold next" })
        {
            typeof(RowItem).GetProperty(nameof(RowItem.HoldText)).SetValue(made, text);
            root.DataContext = null;
            root.DataContext = m;
            Layout.Settle(view, root, ref time);
            Check(root, 1024, 550, text);
        }
        NothingLogged("the longest");
    }

    // Every button in the shared sizes: 24, 22 in a row; the one main action in sand.
    public static void TheButtonsHaveTheSharedSizes()
    {
        Run run = Open();
        BattleViewerViewModel m = run.Model;
        double time = 0;
        var (root, view) = Laid(m, 1536, 852, ref time);
        PlayPastHold(run);
        Layout.Settle(view, root, ref time);
        foreach (Button button in Layout.Descendants(root).OfType<Button>().Where(Layout.Shown))
            if (button.Command == m.Rows[0].SelectCommand || button.Command == m.Rows[0].Cells[0].SelectCommand)
                continue;
            else if (button.ActualHeight > 0 && !(button.DataContext is RowItem) && !(button.DataContext is CellItem) && !(button.DataContext is PanelTab))
                Assert.True(Math.Abs(button.ActualHeight - 24) < 0.5 || Math.Abs(button.ActualHeight - 22) < 0.5, $"{button.Content}: {button.ActualHeight}");
        RowItem ship = m.Rows.First(r => r.RadarsVisibility == Visibility.Visible);
        Button radars = Layout.Descendants(root).OfType<Button>().First(b => b.Command == ship.RadarsCommand), off = Layout.Descendants(root).OfType<Button>().First(b => b.Command == ship.BreakOffCommand);
        Assert.True(Math.Abs(radars.ActualHeight - 22) < 0.5 && Math.Abs(off.ActualHeight - 22) < 0.5, $"orders {radars.ActualHeight}");
        Assert.True(Layout.Descendants(root).OfType<Button>().Single(b => b.Command == m.SkipCommand) is Button skip && Math.Abs(skip.ActualHeight - 24) < 0.5, "Skip");
        // Rows and heads line up: a band's cell under its head.
        TextBlock head = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == m.Columns[1].Title);
        Button cell = Layout.Descendants(root).OfType<Button>().First(b => b.Command == m.Rows[0].Cells[1].SelectCommand);
        double headX = head.TranslatePoint(new Point(0, 0), root).X + head.ActualWidth / 2, cellX = cell.TranslatePoint(new Point(0, 0), root).X + cell.ActualWidth / 2;
        Assert.True(Math.Abs(headX - cellX) < 3, $"head at {headX:0}, cell at {cellX:0}");
    }

    // The plot's parts are code-made shapes in the view: none takes a style by its type from the shared keys ("Invalid style TargetType", Q4.2's key "Line").
    public static void ThePlotsShapesTakeNoSharedStyle()
    {
        string xaml = View();
        var keys = Regex.Matches(xaml, "x:Key=\"([\\w.]+)\"").Select(k => k.Groups[1].Value).ToList();
        foreach (string type in new[] { "Line", "Ellipse", "Rectangle", "Path", "Canvas", "Border", "TextBlock", "Grid", "ContentControl" })
            Assert.True(!keys.Contains(type), $"a key named as the type {type}");
        Assert.True(keys.Contains("RowLine") && !keys.Contains("Line"), "the shared key RowLine");
        double time = 0;
        Run run = Open();
        var (root, view) = Laid(run.Model, 1536, 852, ref time);
        var plot = (Canvas)root.FindName("Plot");
        var layer = new Canvas();
        layer.Children.Add(new Line { X1 = 1, Y1 = 1, X2 = 50, Y2 = 50, Stroke = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)) });
        layer.Children.Add(new Ellipse { Width = 8, Height = 8 });
        layer.Children.Add(new Rectangle { Width = 8, Height = 8 });
        layer.Children.Add(new Noesis.Path());
        layer.Children.Add(new Border { Child = new TextBlock { Text = "plot label" } });
        plot.Children.Add(layer);
        Layout.Settle(view, root, ref time);
        NothingLogged("the plot's shapes");
        // The named parts the code finds.
        Assert.True(root.FindName("LogScroll") is ScrollViewer && root.FindName("ReportHost") is ContentControl, "the named parts");
    }

    public static void TheKeyShowsThePlotsOwnColours()
    {
        string plot = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Viewer", "ViewerPlot.cs"));
        string xaml = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Viewer", "BattleViewer.xaml"));
        foreach (var (key, code, colour) in new[] { ("Plot.Ours", "Ours = Color.FromArgb(255, 0x6F, 0xA8, 0xF0)", "#FF6FA8F0"), ("Plot.Theirs", "Theirs = Color.FromArgb(255, 0xF0, 0x90, 0x50)", "#FFF09050") })
            Assert.True(plot.Contains(code) && xaml.Contains($"x:Key=\"{key}\" Color=\"{colour}\""), key);
        Assert.True(plot.Contains("Color.FromArgb(255, 0xFF, 0xE0, 0x60)") && xaml.Contains("x:Key=\"Plot.Hit\" Color=\"#FFFFE060\""), "the hit's ring");
        // No other colour of its own in the view, none at all in the model.
        var own = Regex.Matches(Regex.Replace(xaml, "<!--.*?-->", "", RegexOptions.Singleline), "=\"(#[0-9A-Fa-f]{6,8})\"").Select(c => c.Groups[1].Value).ToList();
        Assert.True(own.Count == 6 && own.Contains("#01000000"), $"its colours: {string.Join(",", own)}");
        string model = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Viewer", "BattleViewerViewModel.cs"));
        Assert.True(!model.Contains("Color.FromArgb") && !model.Contains("SolidColorBrush"), "no colour in the model");
    }

    public static void EveryBindingExists()
    {
        MethodInfo bindings = typeof(DeploymentViewModelTests).GetMethod("BindingsOf", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(bindings != null, "(the typed check)");
        try
        {
            bindings.Invoke(null, new object[]
            {
                View(), typeof(BattleViewerViewModel), "BattleViewer.xaml",
                new[]
                {
                    "BattleViewerViewModel.Context", "BattleViewerViewModel.BannerWhy", "BattleViewerViewModel.Playback", "BattleViewerViewModel.FeedSwitch", "BattleViewerViewModel.CardProfile", "BattleViewerViewModel.Header",
                    "BattleViewerViewModel.Rows", "RowItem.Cells", "RowItem.Segments", "RowItem.Members", "CellItem.State", "SegmentItem.State", "FeedItem.Tone", "FeedItem.Flying", "LogLineItem.Kind", "ColumnItem.Fought",
                    "SwitchChoice.On", "PanelTab.On", "Kpi.Warn", "BattleViewerViewModel.Tone", "BattleViewerViewModel.CardTone", "BattleViewerViewModel.AutoOn", "RowItem.RadarsOn", "RowItem.HoldOn", "RowItem.Ours", "RowItem.Selected",
                },
                new[] { "ViewerTab", "GroupRow", "BandCell", "DamageSegment", "KpiBox", "SegmentItem" },
            });
        }
        catch (TargetInvocationException e)
        {
            throw e.InnerException;
        }
    }

    // Every control of the old viewer still there (those in the model's lists, Pause and the speeds and Events / Salvos, through their switches).
    public static void EveryControlOfTheOldViewerStays()
    {
        Run run = Open();
        string view = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Viewer", "BattleViewer.xaml"));
        foreach (string command in new[] { "SkipCommand", "AutoZoomCommand", "ClearCommand", "BreakOffAllCommand", "SeeReportCommand", "ReplayCommand", "ReplayBackCommand", "ReplayNextCommand", "ToggleCommand", "SelectCommand", "RadarsCommand", "BreakOffCommand", "HoldCommand" })
            Assert.True(view.Contains($"Command=\"{{Binding {command}}}\""), command);
        Assert.True(view.Contains("IsChecked=\"{Binding FightToEnd, Mode=TwoWay}\""), "Fight to the end");
        BattleViewerViewModel m = run.Model;
        Assert.True(m.Playback.Select(c => c.Command).SequenceEqual(new[] { m.PauseCommand, m.Speed1Command, m.Speed2Command, m.Speed4Command }), "the playback's");
        Assert.True(m.FeedSwitch.Select(c => c.Command).SequenceEqual(new[] { m.EventsCommand, m.SalvosCommand }), "the feed's");
        Assert.True(view.Split("ItemsSource=\"{Binding Tabs}\"").Length == 2 && view.Contains("Binding LogLines") && view.Contains("Binding FeedItems") && view.Contains("x:Name=\"ReportHost\""), "the tabs, the feed, the report");
    }

    public static void TheWindowFitsTheScreenAtEveryScale()
    {
        foreach (var (host, content, factor, width, height) in new[] { (1920.0, 900.0, 1.0, 1840.0, 862.0), (1920.0, 590.0, 1.5, 1227.0, 553.0), (1366.0, 600.0, 1.0, 1286.0, 562.0), (2560.0, 1300.0, 1.0, 1840.0, 930.0) })
        {
            var (w, h) = BattleViewerViewModel.Sizes(host, content, factor);
            Assert.True(Math.Abs(w - width) < 1 && Math.Abs(h - height) < 1, $"{host} at {factor}: {w} x {h}");
            Assert.True(w * factor <= host && h <= content, $"{host} at {factor}: inside");
        }
    }
}
