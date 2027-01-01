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
using DynamicCampaignMod.UI.Contact;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using SeaPower;
using Path = System.IO.Path;
using Squadron = DynamicCampaignMod.Core.State.Squadron;

// ((Rework Q3.4, the rule for every Q item) The battle flow's CONTACT and DEPLOY window (Contact/DeploymentScene.xaml, "DCM Battle
// Flow" c1) and the step strip (Kit/StepStrip.xaml): the real DeploymentViewModel over a real contact of the live East Asia 1985 campaign under the fog of
// war (the game's 1985 unit snapshot), off Kadena so a field is in reach: our group in contact, one that can join, our flight; the enemy's group
// identified, one seen but not identified (its contact counting fewer ships than it has), an unidentified submarine, an identified flight, an unidentified
// flight, one group unseen. Held clock, exact texts; every tab, tick, stepper, switch and answer through its command; close and reopen; a landing with
// defences ashore; a commanders' contact; the fog off; fog honesty over every public text; idle ticks allocate nothing; nothing logged (Noesis's own log
// too). The window laid out by the game's Noesis at 1100 x 560, 1824 x 900, 1080p and 150 % UI scale; every binding read against its type.
internal static class DeploymentViewModelTests
{
    private sealed class Pictures : IFleetPictures, IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Asked = new List<string>(), Flags = new List<string>(), Opened = new List<string>();
        public int Lookups;
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            Asked.Add(unitIni);
            return unitIni != null && StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            Flags.Add(nation);
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => true;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public ImageSource Chart(byte[] mask, int width, int height) => null;
        public object KindIcon(char kind, bool ours) => null;
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);
    private const string Kirov = "wp_rkr_kirov", Slava = "wp_rkr_slava", Kresta = "wp_bpk_kresta2", Kara = "wp_bpk_kara", Kilo = "wp_ss_kilo";

    private sealed class Meeting
    {
        public CampaignSim Sim;
        public Engagement Engagement;
        public TaskForce Ours, Joiner, Known, Seen, Sub, Unseen;
        public Flight OurFlight, KnownFlight, HiddenFlight;
        public string FlightUnit;
        public BaseDefinition Home;
        public readonly Pictures Pictures = new Pictures();
        public readonly List<BattlePlan> Played = new List<BattlePlan>(), Resolved = new List<BattlePlan>();
        public readonly List<DeployGroup> Shown = new List<DeployGroup>();
        public readonly List<TaskForce> Stations = new List<TaskForce>();
        public string PlayedTitle;
        public bool ReportOpen;
        public DeploymentViewModel Open(Func<string> beforePlay = null) => new DeploymentViewModel(Sim, Engagement, Pictures, Pictures, new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                                                                     (plan, title) => { Played.Add(plan); PlayedTitle = title; }, Resolved.Add, Shown.Add, Stations.Add,
                                                                     () => ReportGate.Refuses(true, ReportOpen), beforePlay);
    }

    private static class Brushes
    {
        public static readonly Brush Blue = new SolidColorBrush(Color.FromArgb(255, 0, 0, 255)), Red = new SolidColorBrush(Color.FromArgb(255, 255, 0, 0));
    }

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        foreach (var ai in sim.State.AiSides.Values)
            ai.NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static TaskForce Group(CampaignSim sim, GeoPoint point, string side, string name, string nation, double eastNm, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = nation, Position = GeoPoint.Offset(point, 90, eastNm), SpeedKnots = 15 };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", Nation = nation };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    private static Flight FlightOf(CampaignSim sim, GeoPoint point, string side, string nation, string unit, int count, double eastNm)
    {
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == side && s.Airframes.Count > 0 && sim.State.Base(s.BaseId) != null);
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Flight {sim.State.Flights.Count + 1}", SideId = side, Nation = nation, SquadronId = squadron.Id, UnitIni = unit,
            LoadoutName = sim.Catalog.Aircraft(unit).Loadouts[0].Name, Position = GeoPoint.Offset(point, 90, eastNm), FuelNm = 1500, MaxFuelNm = 2000,
        };
        for (int i = 0; i < count; i++)
            flight.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Airborne });
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static Meeting Meet()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        // (Off a field of ours with aircraft ready.)
        BaseDefinition home = state.Squadrons.Where(s => s.SideId == "blue" && state.OwnerOf(s.BaseId) == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready && sim.Catalog.Aircraft(a.UnitIni).Loadouts.Count > 0) >= 4)
            .Select(s => state.Base(s.BaseId)).First(b => b != null);
        GeoPoint point = GeoPoint.Offset(state.Position(home), 90, 120);
        state.TaskForces.RemoveAll(t => t.AtSea && GeoPoint.DistanceNm(t.Position, point) < 500);
        state.Flights.RemoveAll(f => GeoPoint.DistanceNm(f.Position, point) < 500);
        string redType = state.Definition.catalogue.First(e => e.side == "red" && e.aircraft && sim.Catalog.Aircraft(e.unit).Loadouts.Count > 0).unit;
        string blueType = state.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0).Airframes[0].UnitIni;
        var m = new Meeting
        {
            Sim = sim, FlightUnit = redType, Home = home,
            Ours = Group(sim, point, "blue", "TG 77.4", "US", 0, "usn_cg_ticonderoga", "usn_cg_ticonderoga", "usn_dd_spruance", "usn_ddg_kidd"),
            Joiner = Group(sim, point, "blue", "TG 77.5", "Japan", 70, "usn_dd_spruance", "usn_ddg_kidd"),
            Known = Group(sim, point, "red", "KUG 1", "Soviet", 20, Kirov, Slava, Slava),
            Seen = Group(sim, point, "red", "KUG 2", "Soviet", 25, Kresta, Kresta, Kresta),
            Sub = Group(sim, point, "red", "PL 1", "Soviet", 26, Kilo),
            Unseen = Group(sim, point, "red", "KUG 3", "Soviet", 30, Kara),
        };
        m.OurFlight = FlightOf(sim, point, "blue", "US", blueType, 2, 5);
        m.KnownFlight = FlightOf(sim, point, "red", "Soviet", redType, 2, 22);
        m.HiddenFlight = FlightOf(sim, point, "red", "Soviet", redType, 4, 24);
        SideIntel intel = state.IntelOf("blue");
        void Held(Mover mover, ContactKind kind, int count, bool identified, string source = null, double hoursAgo = 0)
        {
            var contact = new DynamicCampaignMod.Core.State.Contact
            {
                MoverId = mover.Id, Kind = kind, Position = mover.Position, LastSeen = state.Now.AddHours(-hoursAgo), Count = count, Identified = identified, Source = source,
            };
            contact.Remember(mover);
            intel.Contacts[mover.Id] = contact;
        }
        Held(m.Known, ContactKind.Surface, 3, true, "TG 77.4", 0.05);
        Held(m.Seen, ContactKind.Surface, 2, false, null, 3);
        Held(m.Sub, ContactKind.Submarine, 1, false, null, 0.05);
        Held(m.KnownFlight, ContactKind.Air, 2, true, null, 0.2);
        Held(m.HiddenFlight, ContactKind.Air, 2, false, null, 0.2);
        m.Engagement = new Engagement { Id = state.NextId(), Point = point, At = state.Now, PlayerSideId = "blue", EnemySideId = "red" };
        m.Engagement.Contacts.Add(m.Ours);
        m.Engagement.Contacts.Add(m.Known);
        state.PendingEngagement = m.Engagement;
        Assert.True(state.Definition.fogOfWar, "(the campaign under the fog of war)");
        return m;
    }

    private static DeployGroup Row(DeploymentViewModel model, Mover mover) => model.Groups.Concat(model.Enemies).FirstOrDefault(g => g.Mover == mover);

    // An enemy row's or our row's every public text (a leak anywhere shows).
    private static IEnumerable<string> Texts(object row) => row.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0).Select(p => (string)p.GetValue(row)).Where(t => !string.IsNullOrEmpty(t));

    // Idle ticks: the model's Refresh and the map layer's Refit (4 times a second), the step strip told the same again: no byte.
    private static void Idle(DeploymentViewModel model, Pictures pictures, string when)
    {
        model.Refresh();
        model.Refit();
        int lookups = pictures.Lookups;
        string title = model.Kpis[0].Value;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
        {
            model.Refresh();
            model.Refit();
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups && ReferenceEquals(title, model.Kpis[0].Value), $"{when}: an idle tick looked up or rebuilt");
    }

    // ((Rework P5, A3: Avoid not possible) The game master's surprise submarine in the contact: the Avoid button is not offered; the
    // same contact without it: offered.
    public static void ASurpriseSubmarineContactOffersNoAvoid()
    {
        Meeting m = Meet();
        m.Sub.HiddenSub = true;
        m.Engagement.Contacts.Add(m.Sub);
        Assert.True(m.Open().AvoidVisibility == Visibility.Collapsed, "the surprise submarine's contact: no Avoid");
        m.Sub.HiddenSub = false;
        Assert.True(m.Open().AvoidVisibility == Visibility.Visible, "the same contact without it: Avoid offered");
    }

    // ((Rework G8, G8a: played or broken off, never auto-resolved) A SEAL insertion's contact, even one its commanders
    // would take: Break off in Avoid's place (no roll), Auto-resolve refused with a line (nothing resolved, the contact and the order as they were), no
    // Leave to commander; Break off parts it, the order still open and marked stood off.
    public static void AnInsertionIsPlayedOrBrokenOffNeverAutoResolved()
    {
        Meeting m = Meet();
        CampaignState state = m.Sim.State;
        TaskForce theirs = state.TaskForces.First(t => t.SideId == "blue" && state.Command.NodeOf(t.Id) != null);
        state.Command.Set(state.Command.NodeOf(theirs.Id), Automation.Automatic);
        state.Command.Sync(state);
        theirs.Position = m.Engagement.Point;
        m.Engagement.Contacts.Remove(m.Ours);
        m.Engagement.Contacts.Insert(0, theirs);
        Assert.True(CommandBattles.Commanders(state, m.Engagement), "(without the insertion, a commanders' contact)");
        var order = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = "blue", Kind = OrderKind.SealInsertion, Status = OrderStatus.Active, Title = "SEAL insertion", Issued = state.Now,
            Deadline = state.Now.AddDays(3), SealGroupId = theirs.Id,
        };
        state.AdmiraltyOrders.Add(order);
        m.Engagement.Insertion = new Insertion { OrderId = order.Id, TaskForceId = theirs.Id, Ring = m.Engagement.Point };
        DeploymentViewModel model = m.Open();
        Assert.True(model.AvoidText == "Break off" && model.AvoidVisibility == Visibility.Visible, $"Break off in Avoid's place: {model.AvoidText}");
        Assert.True(model.LeaveVisibility == Visibility.Collapsed && !model.Commanders, "no Leave to commander");
        var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(model.Share());
        var contact = screen.ContactFor(m.Sim);
        var guest = new DeploymentViewModel(m.Sim, contact, screen, m.Pictures, m.Pictures, new DeployLook(default, Brushes.Blue),
            new DeployLook(default, Brushes.Red), _ => { }, _ => { }, () => false);
        guest.Tabs.Choose(guest.DeployTab);
        Assert.True(guest.AutoResolveVisibility == Visibility.Collapsed && guest.Help.Contains("host") &&
            guest.Help.Contains("Break off") && !guest.Help.Contains("auto-resolve"), "only available insertion actions");
        model.AutoResolveCommand.Execute(null);
        Assert.True(m.Resolved.Count == 0 && state.PendingEngagement == m.Engagement && order.Status == OrderStatus.Active && !order.SealStoodOff,
                    "Auto-resolve resolves nothing: the contact and the order as they were");
        Assert.True(model.Message == "A SEAL insertion is played, never auto-resolved: play the battle or break off.", model.Message);
        model.AvoidCommand.Execute(null);
        Assert.True(state.PendingEngagement == null && order.Status == OrderStatus.Active && order.SealStoodOff, "Break off: parted, the order open, stood off");
        NothingLogged("an insertion's contact");
    }

    public static void MultiplayerCheckpointRefusalStopsTacticalPreparation()
    {
        var m = Meet();
        int attempts = 0;
        var model = m.Open(() => ++attempts == 1 ? "Checkpoint unavailable" : null);
        model.DeployCommand.Execute(null);
        model.PlayCommand.Execute(null);
        Assert.True(attempts == 1 && model.Message == "Checkpoint unavailable" && m.Played.Count == 0,
            "a failed checkpoint must leave the deployment open");
        model.PlayCommand.Execute(null);
        Assert.True(attempts == 2 && m.Played.Count == 1, "one launch after successful retry");
    }

    public static void MultiplayerEmptyDeploymentNeverSchedulesAnAutosave()
    {
        var meeting = LandingWithoutGroups();
        GuestProjection.UseDirectCommand(meeting.Sim);
        int preflights = 0;
        var model = meeting.Open(() => { preflights++; return null; });
        model.DeployCommand.Execute(null);
        foreach (var field in model.Airfields) field.SelectedCount = 0;
        int scheduled = 0;
        Action pending = null;
        model.SchedulePlay = launch => { scheduled++; pending = launch; };

        model.PlayCommand.Execute(null);
        model.PlayCommand.Execute(null);
        Assert.True(scheduled == 0 && pending == null && preflights == 0 && model.StillPending &&
            model.Message.Contains("Deploy at least one"), "empty attempts leave the autosave rotation alone");

        var row = model.Airfields.First(f => f.Most > 0);
        row.MoreCommand.Execute(null);
        model.PlayCommand.Execute(null);
        Assert.True(scheduled == 1 && pending != null, "one aircraft alone can start a shared defence");
        row.LessCommand.Execute(null);
        pending();
        Assert.True(preflights == 0 && meeting.Played.Count == 0 && model.StillPending,
            "recheck the selection after the wait");
    }

    public static void MultiplayerWaitingForDeploymentOnlyAllowsTheScheduledDecision()
    {
        var meeting = Meet();
        GuestProjection.UseDirectCommand(meeting.Sim);
        var home = meeting.Open();
        home.DeployCommand.Execute(null);
        Action next = null;
        int scheduled = 0;
        home.SchedulePlay = action => { next = action; scheduled++; };
        home.DecisionPending = () => next != null;
        var competing = new Decision { Kind = "odds", Id = meeting.Engagement.Id, Key = home.SharedKey() };
        home.PlayCommand.Execute(null);
        home.AutoResolveCommand.Execute(null);
        home.AvoidCommand.Execute(null);
        home.PlayCommand.Execute(null);
        Assert.True(scheduled == 1 && home.StillPending && home.ApplyDecision(competing) != null &&
            meeting.Resolved.Count == 0 && meeting.Played.Count == 0, "only one decision may own the checkpoint");
        next();
        Assert.True(meeting.Played.Count == 1 && meeting.Resolved.Count == 0, "the scheduled launch remains available");
    }

    public static void MultiplayerGarrisonChoicesScheduleOneProtectedDefence()
    {
        foreach (bool guestFirst in new[] { false, true })
        {
            var meeting = Meet();
            var sim = meeting.Sim;
            GuestProjection.UseDirectCommand(sim);
            var contact = meeting.Engagement;
            contact.Landing = new Landing
                { BaseId = meeting.Home.id, TaskForceId = meeting.Known.Id, AttackerSideId = "red", Approach = true };
            var home = meeting.Open();
            home.AvoidCommand.Execute(null);
            Assert.True(home.StillPending && sim.State.Reports.Count == 0, "no unprotected fallback without the scheduler");

            int queued = 0;
            home.ScheduleGarrison = () => queued++;
            home.DecisionPending = () => queued != 0;
            sim.ReadPrompts = () => new MapPrompts { Encounter = contact.Id, Contact = home.Share(), Deployment = home.SharedKey() };
            sim.DecidePrompt = home.ApplyDecision;
            var link = new CampaignLink(sim, () => 0);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            Assert.True(seat.Apply(new MapUpdates().Publish(link.Capture("Hold", true, 0))), "landing received");
            new GuestProjection().Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
            var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(guest.Prompts.Contact);
            guest.State.PendingEngagement = screen.ContactFor(guest);
            var away = new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, meeting.Pictures,
                meeting.Pictures, new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                g => { }, g => { }, () => false);
            MapRequest request = null;
            guest.SubmitOrder = r => request = r;
            away.AvoidCommand.Execute(null);
            Assert.True(request != null && away.StillPending && queued == 0, "guest submits only");
            if (!guestFirst) home.AvoidCommand.Execute(null);
            var reply = link.Handle(request, "Hold");
            Assert.True((reply.Error == null) == guestFirst && link.Handle(request, "Hold").Error == reply.Error,
                "only the first decision can reserve the encounter");
            home.AvoidCommand.Execute(null);
            Assert.True(queued == 1 && home.StillPending && sim.State.Reports.Count == 0,
                "duplicate decisions never fight before the checkpoint");
        }
    }

    public static void MultiplayerBothSeeDeploymentButOnlyTheHostCanStart()
    {
        var m = Meet();
        GuestProjection.UseDirectCommand(m.Sim);
        var home = m.Open();
        m.Sim.ReadPrompts = () => new MapPrompts { Contact = home.Share(), Encounter = m.Engagement.Id };
        m.Sim.DecidePrompt = home.ApplyDecision;
        var host = new CampaignLink(m.Sim);
        var client = new MapClient();
        var guest = NewSim();
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        guest.RemoteSeat = client;
        MapRequest request = null;
        guest.SubmitOrder = q => request = q;
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        void Receive()
        {
            Assert.True(client.Apply(updates.Publish(host.Capture("Hold", true, 0))), "contact delivered");
            projection.Apply(guest, client.Frame);
        }
        Receive();
        var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(guest.Prompts.Contact);
        guest.State.PendingEngagement = screen.ContactFor(guest);
        var away = new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, m.Pictures, m.Pictures,
            new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red), g => { }, g => { }, () => false);
        Assert.True(away.Paper != null && home.Title == away.Title && home.Context == away.Context &&
            home.Groups.Select(g => g.Name).SequenceEqual(away.Groups.Select(g => g.Name)) &&
            home.Enemies.Select(g => g.Name).SequenceEqual(away.Enemies.Select(g => g.Name)) &&
            home.Airfields.Select(a => a.Summary).SequenceEqual(away.Airfields.Select(a => a.Summary)), "same deployment page");
        Assert.True(screen.Enemies.All(r => r.Id == 0 && (!r.Unknown || r.Profile == null && r.Nation == null)), "no private enemy roster");
        away.DeployCommand.Execute(null);
        Assert.True(away.DeployTab.On && home.BriefingTab.On, "independent tabs");
        LayOut(View(), away, 1920, 1022, "shared battle");
        NothingLogged("guest briefing and deployment");
        var row = home.Groups.First(g => g.Deploy && g.Mover is TaskForce);
        string original = home.SharedKey();
        var version = screen.Groups.Single(g => g.Id == row.Mover.Id).Version;
        var stale = new Decision { Kind = "deploy-position", Target = row.Mover.Id, Id = m.Engagement.Id,
            Lat = row.Position.Lat, Lon = row.Position.Lon, Expected = version };
        var prior = row.Position;
        row.Position = GeoPoint.Offset(prior, 90, 1);
        Assert.True(home.ApplyDecision(stale) != null && !row.Position.Equals(prior) &&
            home.ApplyDecision(new Decision { Kind = "play", Id = m.Engagement.Id, Key = original }) != null &&
            m.Played.Count == 0, "late drag and launch cannot replace newer deployment");
        row.Position = prior;
        request = null;
        away.PlayCommand.Execute(null);
        Assert.True(request == null && m.Played.Count == 0, "no local or remote guest launch");
        Assert.True(home.ApplyDecision(new Decision { Kind = "play", Id = m.Engagement.Id, Key = home.SharedKey() }) != null &&
            m.Played.Count == 0, "even a current remote launch is refused");
        home.DeployCommand.Execute(null);
        Assert.True(home.PlayVisibility == Visibility.Visible && away.PlayVisibility == Visibility.Collapsed, "host only");
        home.PlayCommand.Execute(null);
        Assert.True(m.Played.Count == 1 && m.Played[0].Engagement == m.Engagement, "host launches the shared deployment");
    }

    public static void MultiplayerIdenticalDeploymentAfterRepairUsesTheNewHulls()
    {
        var meeting = Meet();
        GuestProjection.UseDirectCommand(meeting.Sim);
        var hostPage = meeting.Open();
        var home = hostPage.Groups.First(g => g.Deploy && g.Disposition != null && g.Ships.Count > 1);
        hostPage.SetDispersed(home, true);
        var prompt = new MapPrompts
        {
            Encounter = meeting.Engagement.Id, Contact = hostPage.Share(), Deployment = hostPage.SharedKey()
        };
        meeting.Sim.ReadPrompts = () => prompt;
        var link = new CampaignLink(meeting.Sim, () => 0);
        var guest = NewSim();
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        void Receive(bool repair)
        {
            if (repair) link.Refresh(updates, seat.RequestRefresh().SyncId);
            Assert.True(seat.Apply(updates.Publish(link.Capture("Hold", true, 0), 0)), "deployment received");
            projection.Apply(guest, seat.Frame);
        }
        DeploymentViewModel Bind()
        {
            var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(guest.Prompts.Contact);
            guest.State.PendingEngagement = screen.ContactFor(guest);
            return new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, meeting.Pictures,
                meeting.Pictures, new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                g => { }, g => { }, () => false);
        }
        Receive(true);
        var page = Bind();
        Assert.True(!page.NeedsRebind && seat.Displayed(seat.Frame), "initial page");
        Receive(false);
        Assert.True(!page.NeedsRebind, "an ordinary frame keeps the current page");
        Receive(true);
        Assert.True(guest.Prompts.Contact == prompt.Contact && page.NeedsRebind,
            "a repair can replace ships without changing a single deployment choice");
        page = Bind();
        var group = page.Groups.Single(g => g.Mover.Id == home.Mover.Id);
        var positions = page.ShipPositions(group);
        Assert.True(!page.NeedsRebind && group.Dispersed && group.Ships.Count == home.Ships.Count &&
            group.Ships.Count(s => DeploymentViewModel.IsLeader(group, s)) == 1 && positions.Count == group.Ships.Count,
            "every ship has a position and only one is the leader");
        Assert.True(seat.Displayed(seat.Frame), "the rebound deployment is ready");
    }

    // The real window host is only available inside the game. Check the
    // handoff order around the early return for an active deployment.
    public static void MultiplayerDeploymentRetiresPreviousWindowsBeforeAcknowledging()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string shared = File.ReadAllText(Path.Combine(ui, "CampaignUI.Shared.cs"));
        int start = shared.IndexOf("private void GuestPrompts()", StringComparison.Ordinal);
        int stop = shared.IndexOf("if (_scene != null) return;", start, StringComparison.Ordinal);
        string handoff = shared.Substring(start, stop - start);
        int open = handoff.IndexOf("OpenScene(contact, screen)", StringComparison.Ordinal);
        Assert.True(open > 0, "the guest receives the new scene");
        foreach (string cleanup in new[] { "WindowService.Close(ViewerWindow)", "SplitClosed(null)", "MergeClosed(null)" })
            Assert.True(handoff.Substring(0, open).Contains(cleanup), "retire before deployment " + cleanup);
        Assert.True(handoff.Contains("_scene?.NeedsRebind") && handoff.Contains("!WindowService.IsOpen(AutoResolveWindow)") &&
            handoff.Contains("NoClose = true") &&
            handoff.IndexOf("WindowService.Show(AutoResolveWindow", StringComparison.Ordinal) <
            handoff.IndexOf("_oddsData = p.Odds", StringComparison.Ordinal), "restore missing odds before recording them");
        string campaign = File.ReadAllText(Path.Combine(ui, "CampaignUI.cs"));
        int visible = campaign.IndexOf("internal bool DeploymentVisible(", StringComparison.Ordinal);
        var guard = campaign.Substring(visible, campaign.IndexOf(';', visible) - visible);
        foreach (var condition in new[] { "prompt.Odds == null", "!WindowService.IsOpen(AutoResolveWindow)",
            "!WindowService.IsOpen(FormationWindow)", "!_scene.NeedsRebind", "!ReportOrEndOpen" })
            Assert.True(guard.Contains(condition), "ready requires " + condition);
    }

    public static void MultiplayerDeploymentEditsRequireTheReviewedGroupFieldOrWholePlan()
    {
        foreach (string action in new[] { "deploy-air", "deploy-group", "deploy-join", "deploy-lead",
            "deploy-station", "deploy-reset-formation", "deploy-spread", "deploy-position",
            "deploy-heading", "deploy-ship", "odds", "avoid" })
        {
            var meeting = action == "deploy-join" ? Ringed().Meeting : Meet();
            var sim = meeting.Sim;
            GuestProjection.UseDirectCommand(sim);
            var host = meeting.Open();
            sim.State.PendingEngagement = meeting.Engagement;
            if (action == "deploy-ship")
                host.Groups.First(g => g.Deploy && g.Disposition != null && g.Ships.Count > 1).Disposition[1].Command.Execute(null);
            sim.ReadPrompts = () => new MapPrompts
                { Encounter = meeting.Engagement.Id, Contact = host.Share(), Deployment = host.SharedKey() };
            sim.DecidePrompt = host.ApplyDecision;
            var link = new CampaignLink(sim, () => 0);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            var projection = new GuestProjection();
            var updates = new MapUpdates();
            DeploymentViewModel.Screen Present()
            {
                var wire = updates.Publish(link.Capture("Hold", true, 0));
                Assert.True(seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(wire))), action + " map");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
                return GuestProjection.Unpack<DeploymentViewModel.Screen>(guest.Prompts.Contact);
            }

            var screen = Present();
            guest.State.PendingEngagement = screen.ContactFor(guest);
            var client = new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, meeting.Pictures,
                meeting.Pictures, new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red),
                g => { }, g => { }, () => false);
            MapRequest sent = null;
            guest.SubmitOrder = r => sent = GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(r));
            var group = client.Groups.First(g => g.Deploy && g.Mover is TaskForce t && t.Ships.Count > 1);
            var force = (TaskForce)group.Mover;
            switch (action)
            {
                case "deploy-air":
                    var field = client.Airfields.First(f => f.Most > 0);
                    field.SelectedCount = field.SelectedCount == 0 ? 1 : field.SelectedCount - 1;
                    break;
                case "deploy-join":
                    var joining = client.Groups.First(g => g.CanJoin);
                    joining.Ticked = !joining.Ticked;
                    break;
                case "deploy-group":
                    var row = client.Groups.First(g => g.CanChange);
                    row.Deploy = !row.Deploy;
                    break;
                case "deploy-spread": group.Disposition[1].Command.Execute(null); break;
                case "deploy-ship":
                    group = client.Groups.First(g => g.Dispersed);
                    client.MoveShip(group, group.Ships.Last(), GeoPoint.Offset(group.Position, 15, 1));
                    client.FinishDrag();
                    break;
                case "deploy-position":
                    client.MoveGroup(group, GeoPoint.Offset(group.Position, 10, 1));
                    client.FinishDrag();
                    break;
                case "deploy-heading":
                    client.MoveWaypoint(group, GeoPoint.Offset(group.Position, 120, 12));
                    client.FinishDrag();
                    break;
                case "deploy-reset-formation": guest.Forward("reset-formation", force.Id); break;
                case "deploy-station": guest.Forward("station", force.Id, index: force.Ships.Last().Id,
                    station: new DynamicCampaignMod.Core.State.Station { Right = 1, Ahead = 1 }); break;
                case "deploy-lead": guest.Forward("lead", force.Id, index: force.Ships.Last().Id); break;
                case "odds": client.AutoResolveCommand.Execute(null); break;
                case "avoid": client.AvoidCommand.Execute(null); break;
            }
            Assert.True(sent != null, action + " reached transport");
            var order = GuestProjection.Unpack<Decision>(sent.Type);
            Assert.True(order.Kind == action, action + " routed correctly");

            // The host edits the same resource while the guest packet is in flight.
            if (action == "deploy-air")
            {
                var field = host.Airfields[order.Index];
                field.SelectedCount = order.Count;
            }
            else if (action is "deploy-lead" or "deploy-station" or "deploy-reset-formation")
            {
                var task = sim.State.TaskForces.Single(t => t.Id == order.Target);
                sim.Orders.SetStation(task, task.Ships.Last(), new DynamicCampaignMod.Core.State.Station { Right = 3, Ahead = 2 });
            }
            else
            {
                var target = host.Groups.Single(g => g.Mover.Id == (action is "odds" or "avoid" ? force.Id : order.Target));
                if (action == "deploy-join") target.Ticked = !target.Ticked;
                else if (action == "deploy-group") target.Deploy = !target.Deploy;
                else target.Position = GeoPoint.Offset(target.Position, 220, 0.5);
            }
            string latest = host.Share();
            var refused = link.Handle(sent, "Hold");
            Assert.True(refused.Error != null && link.Handle(sent, "Hold").Error == refused.Error &&
                host.Share() == latest && meeting.Played.Count == 0 && meeting.Resolved.Count == 0 && host.StillPending,
                action + " cannot overwrite the host or commit the encounter");
            Assert.True(Present().Key == host.SharedKey(), action + " both players see the host edit");
        }
    }

    public static void MultiplayerInvalidAirCountAndConcurrentDragDoNotChangeTheDeployment()
    {
        var meeting = Meet();
        GuestProjection.UseDirectCommand(meeting.Sim);
        var home = meeting.Open();
        var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(home.Share());
        int id = meeting.Engagement.Id;
        var row = home.Groups.First(g => g.Deploy && g.Mover is TaskForce);
        var picture = screen.Groups.Single(g => g.Id == row.Mover.Id);
        string original = home.SharedKey();
        var move = new Decision { Kind = "deploy-position", Id = id, Target = row.Mover.Id,
            Lat = row.Position.Lat, Lon = row.Position.Lon, Expected = picture.Version };
        home.BeginDrag(row);
        Assert.True(home.ApplyDecision(move) != null && home.SharedKey() == original, "host drag owns only its group");
        home.CancelDrag();
        Assert.True(home.ApplyDecision(move) == null, "host released the group");
        var field = home.Airfields.First(f => f.Armed == null && f.Ready > 0);
        int index = home.Airfields.IndexOf(field);
        string loadout = field.SelectedLoadout;
        int count = field.SelectedCount;
        var request = new Decision { Kind = "deploy-air", Id = id, Index = index, Target = field.Squadron.Id,
            Type = field.UnitIni, Text = loadout, Count = 1, Expected = screen.Fields[index].Version };
        field.Armable = _ => 0;
        Assert.True(home.ApplyDecision(request) != null && field.SelectedCount == count && field.SelectedLoadout == loadout,
            "no partial deployment or loadout change after supplies change");
    }

    public static void MultiplayerDeploymentControlsWaitForTheirOwnConfirmedRow()
    {
        foreach (string edit in new[] { "sortie", "join", "drag", "conflict" })
        {
            var meeting = edit == "join" ? Ringed().Meeting : Meet();
            GuestProjection.UseDirectCommand(meeting.Sim);
            var host = meeting.Open();
            meeting.Sim.DecidePrompt = host.ApplyDecision;
            var link = new CampaignLink(meeting.Sim, () => 0);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            meeting.Sim.ReadPrompts = () => new MapPrompts
                { Encounter = meeting.Engagement.Id, Contact = host.Share(), Deployment = host.SharedKey() };
            var projection = new GuestProjection();
            var stream = new MapUpdates();
            void Show()
            {
                var packet = stream.Publish(link.Capture("Hold", true, 0));
                Assert.True(seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(packet))), "contact picture");
                projection.Apply(guest, seat.Frame);
                Assert.True(seat.Displayed(seat.Frame), "present the authoritative deployment");
            }
            Show();
            var sent = new List<MapRequest>();
            guest.SubmitOrder = r =>
            {
                Assert.True(seat.Pending.Track(r, 0), "one operation for this row");
                sent.Add(r);
            };
            DeploymentViewModel.Screen Picture() => GuestProjection.Unpack<DeploymentViewModel.Screen>(host.Share());
            var screen = Picture();
            guest.State.PendingEngagement = screen.ContactFor(guest);
            var view = new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, meeting.Pictures, meeting.Pictures,
                new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red), _ => { }, _ => { }, () => false);
            if (edit == "sortie")
            {
                var field = view.Airfields.First(a => a.CanMore);
                int before = field.SelectedCount;
                field.MoreCommand.Execute(null);
                field.MoreCommand.Execute(null);
                field.LessCommand.Execute(null);
                string picked = field.SelectedLoadout;
                field.SelectedLoadout = "another loadout";
                Assert.True(!field.CanEdit && !field.CanMore && !field.CanLess &&
                    field.SelectedCount == before + 1 && field.SelectedLoadout == picked, "no misleading second preview");
            }
            else if (edit == "join")
            {
                var group = view.Groups.First(g => g.CanJoin);
                bool original = group.Ticked;
                group.Ticked = !original;
                group.Ticked = original;
                Assert.True(group.Ticked != original && !group.CanEdit, "join stays visibly locked until confirmed");
            }
            else
            {
                var row = view.Groups.First(g => g.Deploy && g.Mover is TaskForce);
                view.BeginDrag(row);
                view.MoveGroup(row, GeoPoint.Offset(row.Position, 10, 1));
                var moved = host.Groups.First(g => (g.Mover.Id == row.Mover.Id) == (edit == "conflict"));
                var original = moved.Position;
                moved.Position = GeoPoint.Offset(original, 220, 0.5);
                view.ShowHint("Waiting for the guest.");
                Assert.True(view.KeepGesture(Picture()) && view.EditingDeployment && sent.Count == 0, "hold mouse ownership");
                if (edit == "conflict")
                {
                    moved.Position = original;
                    Assert.True(view.KeepGesture(Picture()), "a restored group cannot revive the old press");
                    view.FinishDrag();
                    Assert.True(sent.Count == 0 && view.RefreshFromHost && view.Message.Contains("changed"), "conflict explained");
                    continue;
                }
                view.FinishDrag();
            }
            view.AutoResolveCommand.Execute(null);
            Assert.True(sent.Count == 1 && view.EditingDeployment, "one submitted change, no early action");
            var result = link.Handle(sent[0], "Hold");
            Assert.True(result.Error == null, edit + " accepted: " + result.Error);
            seat.Pending.Receive(result);
            seat.Pending.Tick(seat.Frame, 1, 0, _ => { });
            Assert.True(!view.RefreshFromHost && seat.Pending.EditingDeployment, "receipt waits for publication");
            Show();
            seat.Pending.Tick(seat.Frame, 2, seat.PresentedSync, _ => { });
            Assert.True(view.RefreshFromHost && !seat.Pending.EditingDeployment, "rebind the authoritative row before readiness");
            var updated = GuestProjection.Unpack<DeploymentViewModel.Screen>(guest.Prompts.Contact);
            guest.State.PendingEngagement = updated.ContactFor(guest);
            var current = new DeploymentViewModel(guest, guest.State.PendingEngagement, updated, meeting.Pictures, meeting.Pictures,
                new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red), _ => { }, _ => { }, () => false);
            var accepted = GuestProjection.Unpack<Decision>(sent[0].Type);
            if (edit == "sortie")
                Assert.True(current.Airfields[accepted.Index].SelectedCount == accepted.Count &&
                    current.Airfields[accepted.Index].SelectedLoadout == accepted.Text, "accepted sortie appears on the guest");
            else
            {
                var placed = current.Groups.Single(g => g.Mover.Id == accepted.Target);
                var actual = host.Groups.Single(g => g.Mover.Id == accepted.Target);
                Assert.True(edit == "join" ? placed.Ticked == accepted.On && actual.Ticked == placed.Ticked :
                    GeoPoint.DistanceNm(placed.Position, actual.Position) < 0.001,
                    "guest shows accepted join and drag choices");
            }
        }
    }

    public static void MultiplayerRejectedPreviewCannotAuthorizeLaunch()
    {
        var meeting = Meet();
        GuestProjection.UseDirectCommand(meeting.Sim);
        var home = meeting.Open();
        var screen = GuestProjection.Unpack<DeploymentViewModel.Screen>(home.Share());
        var guest = NewSim();
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient();
        var host = new CampaignLink(meeting.Sim);
        Assert.True(seat.Receive(host.Capture("Hold", true, 0), true), "hold");
        new GuestProjection().Apply(guest, seat.Frame);
        guest.State.PendingEngagement = screen.ContactFor(guest);
        var view = new DeploymentViewModel(guest, guest.State.PendingEngagement, screen, meeting.Pictures, meeting.Pictures,
            new DeployLook(default, Brushes.Blue), new DeployLook(default, Brushes.Red), _ => { }, _ => { }, () => false);
        var row = view.Groups.First(g => g.Deploy && g.Mover is TaskForce);
        view.BeginDrag(row);
        view.MoveGroup(row, row.Position);
        Assert.True(view.EditingDeployment, "moving is not ready");
        view.FinishDrag();
        Assert.True(view.RefreshFromHost && view.EditingDeployment && !string.IsNullOrEmpty(view.Message),
            "without a connection the preview must be replaced even if the host screen is unchanged");
    }

    public static void TheRealContactRunsOverALiveFoggedCampaign()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        CampaignState state = sim.State;
        DeploymentViewModel model = m.Open();
        string where = sim.Battles.Where(m.Engagement.Point);
        string at = TimeText.At(m.Engagement.At);

        // --- The header ---------------------------------------------------------------------------------------------------------------------
        Assert.True(model.Title == $"Contact {where}" && model.WindowTitle == $"Battle · contact {where}", $"the title: {model.Title} / {model.WindowTitle}");
        Assert.True(model.OurName == "US / Japan / Australia" && model.EnemyName == "Soviet Union / China" && model.OurFlag != null && model.EnemyFlag != null
                    && m.Pictures.Flags.First() == "US", $"the sides: {model.OurName} vs {model.EnemyName}");
        string conditions = $"{sim.Battles.WeatherOf(m.Engagement).Describe()} · {Weather.Light(m.Engagement.Point, m.Engagement.At)}";
        Assert.True(model.Context == $"{at} · {conditions}" && model.Subtitle == $"{at} · TG 77.4 has met enemy forces.", $"the line: {model.Context} / {model.Subtitle}");
        Assert.True(model.Kpis.Count == 2 && model.Kpis[0].Key == "IN REACH" && model.Kpis[0].Value == "3 groups" && model.Kpis[0].Sub == "3 deployed"
                    && model.Kpis[1].Key == "AIR" && model.Kpis[1].Value == "0" && model.Kpis[1].Sub == "from airfields",
                    $"the KPIs: {model.Kpis[0].Value} {model.Kpis[0].Sub} / {model.Kpis[1].Value} {model.Kpis[1].Sub}");
        Assert.True(model.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Briefing", "Deploy" }) && model.BriefingTab.On && model.Paper != null, "the tabs, the Briefing first, on its paper");
        Assert.True(model.JoinNote == "within 200 nm fight" && model.AirNote == "within 300 nm", $"the notes: {model.JoinNote} / {model.AirNote}");
        Assert.True(model.Intro == "Open sea: task forces within 200 nm and aircraft within 300 nm can join.", model.Intro);
        Assert.True(model.Help.StartsWith("1. Every group listed fights") && model.Help.Contains("4. On a group's row, In formation") && model.Help.Contains("6. PLAY BATTLE"), model.Help);

        // --- Our groups ---------------------------------------------------------------------------------------------------------------------
        DeployGroup ours = Row(model, m.Ours), joiner = Row(model, m.Joiner), flight = Row(model, m.OurFlight);
        Assert.True(model.Groups.Count == 3 && ours != null && joiner != null && flight != null, $"our rows: {model.Groups.Count}");
        Assert.True(ours.Name == "TG 77.4" && ours.Summary == "4 ships · 15 kn · fuel 100 %" && ours.Line == $"in contact · {ours.Distance}" && ours.Distance == "0 nm"
                    && ours.Flag != null && !ours.CanChange && ours.Deploy && ours.FormationVisibility == Visibility.Visible,
                    $"our group: {ours.Summary} / {ours.Line} / {ours.Distance}");
        Assert.True(joiner.Summary == "2 ships · 15 kn · fuel 100 %" && joiner.Distance == "70 nm" && joiner.Line == "70 nm · joins" && joiner.CanChange && joiner.Deploy, $"the joiner: {joiner.Line}");
        Assert.True(flight.Summary.StartsWith($"2 × {sim.Catalog.Aircraft(m.OurFlight.UnitIni).DisplayName} · fuel ") && flight.FormationVisibility == Visibility.Collapsed
                    && flight.Placeholder == "AIR", $"the flight: {flight.Summary} ({flight.Placeholder})");
        m.Pictures.Asked.Clear();

        // (No ticks: every group in reach fights.)
        int changes = 0;
        model.GroupsChanged += () => changes++;
        Assert.True(model.Groups.All(g => g.Deploy), "all deployed");
        // Show centres the map on it, Stations opens its editor, a single ship's row has none.
        joiner.ShowCommand.Execute(null);
        Assert.True(m.Shown.Single() == joiner && joiner.Selected && !ours.Selected, "Show");
        ours.FormationCommand.Execute(null);
        Assert.True(m.Stations.Single() == m.Ours, "Stations");

        // --- The airfields ------------------------------------------------------------------------------------------------------------------
        Assert.True(model.Airfields.Count > 0 && model.AirfieldsVisibility == Visibility.Visible && model.NoAirfieldVisibility == Visibility.Collapsed, $"airfields: {model.Airfields.Count}");
        AirfieldRow row = model.Airfields.First(r => r.Armed == null && r.Most > 1);
        string field = state.Base(row.Squadron.BaseId).name;
        Assert.True(row.Name == $"{field} · {sim.Catalog.Aircraft(row.UnitIni).DisplayName}" && row.Summary == $"{row.Squadron.Name} · {GeoPoint.DistanceNm(state.Position(state.Base(row.Squadron.BaseId)), m.Engagement.Point):0} nm · {row.Ready} ready"
                    && row.SelectedCount == 0 && !row.CanLess && row.CanMore && row.ReferenceCommand != null, $"the row: {row.Name} / {row.Summary}");
        row.MoreCommand.Execute(null);
        row.MoreCommand.Execute(null);
        Assert.True(row.SelectedCount == 2 && row.CanLess && model.Kpis[1].Value == "2" && model.Kpis[1].Sub == "from 1 field", $"the stepper: {row.SelectedCount}, {model.Kpis[1].Value} {model.Kpis[1].Sub}");
        row.LessCommand.Execute(null);
        Assert.True(row.SelectedCount == 1 && model.Kpis[1].Value == "1", "one less");
        for (int i = 0; i < row.Most + 3; i++)
            row.MoreCommand.Execute(null);
        Assert.True(row.SelectedCount == row.Most && !row.CanMore, $"stops at its most ({row.SelectedCount} of {row.Most})");
        row.ReferenceCommand.Execute(null);
        Assert.True(m.Pictures.Opened.Single() == row.UnitIni, "its Ref");
        // A loadout chosen: asked again, the count held to what it can arm.
        if (row.Loadouts.Count > 1)
            row.SelectedLoadout = row.Loadouts.Last(l => l != row.SelectedLoadout);
        Assert.True(row.SelectedCount <= row.Most, "the count within the loadout");
        Assert.True(model.DeploymentKey().Contains($"={row.SelectedCount}x{row.SelectedLoadout}"), "the odds' key follows the row");

        // --- The ships' switch, the tabs ----------------------------------------------------------------------------------------------------
        // ((The ship formation dispersed everything instead of one group) Each group's own switch; a flight has none.)
        Assert.True(ours.Disposition.Select(c => c.Name).SequenceEqual(new[] { "In formation", "Dispersed" }) && ours.Disposition[0].On && !ours.Disposition[1].On
                    && joiner.Disposition != null && flight.Disposition == null, "In formation at first, a switch a ship group");
        changes = 0;
        ours.Disposition[1].Command.Execute(null);
        Assert.True(ours.Dispersed && ours.Disposition[1].On && !ours.Disposition[0].On && !joiner.Dispersed && joiner.Disposition[0].On && changes == 1, "Dispersed: that group alone");
        ours.Disposition[0].Command.Execute(null);
        Assert.True(!ours.Dispersed && ours.Disposition[0].On && changes == 2, "back in formation");
        // ((The deploy is mandatory) The Briefing's DEPLOY ›: the Deploy tab.)
        model.DeployCommand.Execute(null);
        Assert.True(model.DeployTab.On && !model.BriefingTab.On && model.DeployTab.Visibility == Visibility.Visible && model.BriefingTab.Visibility == Visibility.Collapsed, "the Deploy tab");

        // --- Idle, the answers --------------------------------------------------------------------------------------------------------------
        Idle(model, m.Pictures, "the contact");
        Assert.True(model.LeaveVisibility == Visibility.Collapsed && !model.Commanders, "no commander in it");
        model.PlayCommand.Execute(null);
        Assert.True(m.Played.Count == 1 && m.PlayedTitle == model.Title && m.Played[0].Units.Any(u => u.TaskForce == m.Joiner) && m.Played[0].Units.Any(u => u.TaskForce == m.Ours),
                    "PLAY BATTLE: the plan as deployed");
        model.AutoResolveCommand.Execute(null);
        Assert.True(m.Resolved.Count == 1 && m.Resolved[0].Engagement == m.Engagement, "Auto-resolve: the plan as deployed");
        string key = model.DeploymentKey();
        model.AutoResolveAgain();
        Assert.True(m.Resolved.Count == 2 && model.Message == "The deployment changed after the odds were worked out: these are the odds for it now." && model.MessageVisibility == Visibility.Visible
                    && model.DeploymentKey() == key, $"the odds again: {model.Message}");
        // Avoid: it worked, or the screen says it didn't and takes the button away.
        Assert.True(model.AvoidText == $"Avoid · {(int)Math.Round(100 * sim.Battles.AvoidChance(m.Engagement))} %" && model.AvoidVisibility == Visibility.Visible, model.AvoidText);
        model.AvoidCommand.Execute(null);
        Assert.True(m.Engagement.AvoidFailed ? model.AvoidVisibility == Visibility.Collapsed && model.Message == "The enemy closes in: we could not break away. Fight the battle or auto-resolve it."
                        : state.PendingEngagement == null, $"Avoid: {model.Message}");
        // Closed and opened again: the same contact, the same rows, as new.
        state.PendingEngagement = m.Engagement;
        DeploymentViewModel again = m.Open();
        Assert.True(again.Groups.Count == 3 && again.Enemies.Select(e => e.Name).SequenceEqual(model.Enemies.Select(e => e.Name)) && again.BriefingTab.On && again.Kpis[1].Value == "0", "reopened");
        NothingLogged("the contact");
    }

    // ((The fog, a must) Nothing shown that the old screen and its briefing didn't: no flag, profile, class or reference until identified, no count
    // beyond the contact's, no group we hold no contact on, no field of his; the words the shared ones.)
    public static void TheFogShowsNothingMoreThanTheOldScreen()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        DeploymentViewModel model = m.Open();
        Assert.True(Row(model, m.Unseen) == null && model.Enemies.Count == 5, $"no row for the unseen group ({model.Enemies.Count})");
        DeployGroup known = Row(model, m.Known), seen = Row(model, m.Seen), sub = Row(model, m.Sub), air = Row(model, m.KnownFlight), hidden = Row(model, m.HiddenFlight);

        // Identified: what the old row said, the composition the briefing beside it gave, its nation's flag, the largest class's picture.
        Assert.True(known.Name == "Soviet task force, 3 ships" && known.Summary == $"2 {sim.Catalog.DisplayName(Slava)}, 1 {sim.Catalog.DisplayName(Kirov)} · {known.Status}"
                    && known.Flag != null && !known.Unknown && known.ReferenceCommand != null && known.Age == "fresh", $"identified: {known.Name} / {known.Summary} / {known.Age}");
        Assert.True(m.Pictures.Flags.Contains("Soviet") && m.Pictures.Asked.Contains(Slava) && !m.Pictures.Asked.Contains(Kirov), "its largest class's profile, nothing else's");
        Assert.True(air.Name == $"Soviet flight, 2 × {sim.Catalog.Aircraft(m.FlightUnit).DisplayName}" && air.Flag != null && !air.Unknown && air.Placeholder == "AIR", $"an identified flight: {air.Name}");

        // Not identified: the shared words, the contact's own count; no flag, no picture, no reference.
        Assert.True(seen.Name == ContactBriefing.Unidentified(ContactKind.Surface, 2) && seen.Name == "Unidentified surface group, 2 ships", seen.Name);
        Assert.True(sub.Name == "Submarine contact" && hidden.Name == "Unidentified aircraft, 2", $"{sub.Name} / {hidden.Name}");
        string[] classes = { sim.Catalog.DisplayName(Kresta), sim.Catalog.DisplayName(Kilo), sim.Catalog.DisplayName(Kara), sim.Catalog.Aircraft(m.FlightUnit).DisplayName, "Soviet", "KUG", "PL 1", "3 ships", "4 ships", "4 ×", "boat" };
        foreach (DeployGroup row in new[] { seen, sub, hidden })
        {
            Assert.True(row.Unknown && row.Flag == null && row.Profile == null && row.ReferenceCommand == null && string.IsNullOrEmpty(row.Placeholder)
                        && row.UnknownVisibility == Visibility.Visible && row.KnownVisibility == Visibility.Collapsed, $"{row.Name}: no flag, no picture");
            foreach (string text in Texts(row))
                foreach (string word in classes)
                    Assert.True(!text.Contains(word), $"{row.Name}: \"{text}\" gives away \"{word}\"");
            Assert.True(row.Summary.StartsWith("not identified · "), row.Summary);
        }
        foreach (string unit in new[] { Kresta, Kilo, Kara })
            Assert.True(!m.Pictures.Asked.Contains(unit), $"no picture of {unit} even asked for");
        // An old fix says so; the newest fix names its source and age, as the briefing does.
        Assert.True(seen.Age == "stale" && seen.Status.Contains("last fix 3 h ago") && seen.Tip.Contains(seen.Status) && model.EnemyHint.Contains("An area from an old fix is where it is believed now"), $"{seen.Age}: {seen.Status}");
        Assert.True(model.EnemyNote == "TG 77.4 · 3 min ago" && model.EnemyNoteVisibility == Visibility.Visible, model.EnemyNote);
        Assert.True(model.EnemyHint.Contains("Only what our sensors have seen is shown") && model.EnemyHint.Contains("somewhere in the red areas"), model.EnemyHint);
        // His rows name none of his fields.
        foreach (string text in model.Enemies.SelectMany(Texts))
            foreach (BaseDefinition place in sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red"))
                Assert.True(!text.Contains(place.name + " ·") && !text.Contains("from " + place.name), $"\"{text}\" names his field {place.name}");
        NothingLogged("the fog");
    }

    // An identified group as last seen: ships it took on since don't show, on the row or in the briefing; a contact holding no units says only its own.
    public static void AnIdentifiedGroupStaysAsLastSeen()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        var joined = new Hull { Id = sim.State.NextShipId(), UnitIni = Kara, Name = "Joined", Nation = "Soviet" };
        Logistics.Fill(joined, sim.Catalog.Ship(Kara));
        m.Known.Ships.Add(joined);
        m.Known.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Kara, Name = "Joined 2", Nation = "Soviet" });
        m.Known.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Kara, Name = "Joined 3", Nation = "Soviet" });
        m.Known.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = Kara, Name = "Joined 4", Nation = "Soviet" });
        DeploymentViewModel model = m.Open();
        DeployGroup known = Row(model, m.Known);
        string kara = sim.Catalog.DisplayName(Kara);
        Assert.True(known.Name == "Soviet task force, 3 ships" && known.Summary == $"2 {sim.Catalog.DisplayName(Slava)}, 1 {sim.Catalog.DisplayName(Kirov)} · {known.Status}" && !m.Pictures.Asked.Contains(Kara),
                    $"as last seen: {known.Name} / {known.Summary}");
        string briefing = BriefingPaper.Paper(ContactBriefing.Of(sim, m.Engagement));
        Assert.True(!briefing.Contains(kara) && briefing.Contains($"2 {sim.Catalog.DisplayName(Slava)}, 1 {sim.Catalog.DisplayName(Kirov)}"), "the briefing too");

        // An older save's contact: its count, never the group's; the flight's and the boat's words.
        SideIntel intel = sim.State.IntelOf("blue");
        intel.Contacts[m.Known.Id].Units.Clear();
        intel.Contacts[m.KnownFlight.Id].Units.Clear();
        intel.Contacts[m.Sub.Id].Units.Clear();
        intel.Contacts[m.Sub.Id].Identified = true;
        model = m.Open();
        known = Row(model, m.Known);
        Assert.True(known.Name == "Soviet task force, 3 ships" && known.Summary == $"3 ships · {known.Status}" && known.Flag != null && known.Profile == null && known.Placeholder == "SHIP" && known.ReferenceCommand == null,
                    $"no units held: {known.Name} / {known.Summary}");
        Assert.True(Row(model, m.KnownFlight).Name == "Soviet flight, 2 aircraft" && Row(model, m.KnownFlight).Summary.StartsWith("2 aircraft · ")
                    && Row(model, m.Sub).Name == "Soviet submarine task force, 1 boat" && Row(model, m.Sub).Summary.StartsWith("1 boat · "), $"{Row(model, m.KnownFlight).Name} / {Row(model, m.Sub).Name}");
        intel.Contacts[m.Known.Id].Count = 0;
        Assert.True(ContactBriefing.Composition(sim, m.Known, intel.Contacts[m.Known.Id]) == "size unknown", "no count either");
        Assert.True(ContactBriefing.Composition(sim, m.Ours).Contains("2 ") && ContactBriefing.Composition(sim, m.Ours).Contains(sim.Catalog.DisplayName("usn_cg_ticonderoga")), "our own as they are");
        NothingLogged("as last seen");
    }

    // A flight's row names a class: its Ref opens the reference, ignored with a report open; a group's row has none.
    public static void RefIsOnAFlightsRowAndGated()
    {
        Meeting m = Meet();
        DeploymentViewModel model = m.Open();
        DeployGroup flight = Row(model, m.OurFlight);
        Assert.True(flight.ReferenceCommand != null && flight.ReferenceVisibility == Visibility.Visible && Row(model, m.Ours).ReferenceCommand == null && Row(model, m.Ours).ReferenceVisibility == Visibility.Collapsed,
                    "Ref on the flight's row only");
        flight.ReferenceCommand.Execute(null);
        Assert.True(m.Pictures.Opened.Single() == m.OurFlight.UnitIni, "opened");
        m.ReportOpen = true;
        flight.ReferenceCommand.Execute(null);
        Row(model, m.Known).ReferenceCommand.Execute(null);
        model.Airfields[0].ReferenceCommand.Execute(null);
        Assert.True(m.Pictures.Opened.Count == 1, $"ignored with a report open ({m.Pictures.Opened.Count})");
        m.ReportOpen = false;
        Row(model, m.Known).ReferenceCommand.Execute(null);
        Assert.True(m.Pictures.Opened.Count == 2 && m.Pictures.Opened[1] == Slava, "the enemy's largest class");
        LayOut(View(), model, 1100, 560, "a flight's Ref");
        NothingLogged("Ref");
    }

    private static Meeting LandingWithoutGroups()
    {
        Meeting m = Meet();
        CampaignState state = m.Sim.State;
        state.TaskForces.RemoveAll(t => t.SideId == "blue" && GeoPoint.DistanceNm(t.Position, m.Engagement.Point) < 400);
        state.Flights.RemoveAll(f => f.SideId == "blue");
        m.Engagement.Contacts.Remove(m.Ours);
        m.Engagement.Landing = new Landing { BaseId = m.Home.id, TaskForceId = m.Known.Id, AttackerSideId = "red", Approach = true };
        return m;
    }

    // An enemy landing with nothing of ours near: the empty line, the window whole.
    public static void NoGroupInReachSaysSo()
    {
        Meeting m = LandingWithoutGroups();
        DeploymentViewModel model = m.Open();
        Assert.True(model.Groups.Count == 0 && model.NoGroupVisibility == Visibility.Visible && model.Kpis[0].Value == "0 groups" && model.Kpis[0].Sub == "0 deployed", $"{model.Groups.Count}, {model.Kpis[0].Value}");
        Assert.True(Regex.IsMatch(View(), "\"None of our groups in reach\\.\"[^>]*NoGroupVisibility"), "its line");
        LayOut(View(), model, 1920, 1022, "no group in reach");
        DeploymentViewModel some = Meet().Open();
        Assert.True(some.NoGroupVisibility == Visibility.Collapsed, "no line with groups");
        NothingLogged("no group");
    }

    // Our strike on his base: nothing of his at sea, his defences ashore told, his field unnamed as a sortie.
    public static void ABaseStrikeContact()
    {
        Meeting m = Meet();
        CampaignState state = m.Sim.State;
        BaseDefinition target = state.Definition.bases.First(b => state.OwnerOf(b.id) == "red" && m.Sim.Invasions.DefendersOf(b).Count > 0);
        state.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea && GeoPoint.DistanceNm(t.Position, state.Position(target)) < 500);
        state.Flights.RemoveAll(f => f.SideId == "red");
        var point = state.Position(target);
        m.OurFlight.Position = point;
        var engagement = new Engagement { Id = state.NextId(), Point = point, At = state.Now, PlayerSideId = "blue", EnemySideId = "red", Ranges = ContactRanges.Coastal };
        engagement.Contacts.Add(m.OurFlight);
        m.Engagement = engagement;
        state.PendingEngagement = engagement;
        DeploymentViewModel model = m.Open();
        Assert.True(model.Enemies.Count == 0 && model.NoEnemyVisibility == Visibility.Visible && model.EnemyNote == "", $"no enemy row ({model.Enemies.Count})");
        Assert.True(model.Groups.Single().Mover == m.OurFlight && model.Groups.Single().ReferenceVisibility == Visibility.Visible && !model.Groups.Single().CanChange, "the flight in contact");
        Assert.True(model.AshoreVisibility == Visibility.Visible && model.Ashore.Contains($"{target.name}'s defences"), $"ashore: {model.Ashore}");
        Assert.True(model.Subtitle.EndsWith($"{m.OurFlight.Name} has met enemy forces.") && model.JoinNote == "within 150 nm fight", $"{model.Subtitle} / {model.JoinNote}");
        LayOut(View(), model, 1920, 1022, "a base strike");
        NothingLogged("a base strike");
    }

    // Our battle for a beach: no base of its own; its title, its defenders, Call off.
    public static void ABeachLandingContact()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        LandCell cell = sim.Fronts.Map.Cells.First(c => c.Coast && sim.Fronts.OwnerOf(c) == "red" && c.BaseIds.Length == 0);
        m.Engagement.Landing = new Landing { BeachCellId = cell.Id, BeachPoint = cell.Centre, TaskForceId = m.Ours.Id, AttackerSideId = "blue", Beach = true, Ashore = true };
        DeploymentViewModel model = m.Open();
        string place = Invasions.At(sim.Invasions.BeachName(cell));
        Assert.True(model.Title == $"Landing on the beach {place}" && model.WindowTitle == $"Battle · landing on the beach {place}", model.WindowTitle);
        Assert.True(model.Subtitle.Contains("TG 77.4: its 0 battalions are ashore from the start") && model.EnemyHint.StartsWith("The beach's defenders: ") && model.AvoidText == "Call off", $"{model.Subtitle} / {model.EnemyHint} / {model.AvoidText}");
        Assert.True(model.Paper != null, "its briefing on paper");
        LayOut(View(), model, 1920, 1022, "a beach landing");
        NothingLogged("a beach landing");
    }

    public static void WithTheFogOffAllIsShown()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        bool fog = sim.State.Definition.fogOfWar;
        sim.State.Definition.fogOfWar = false;
        try
        {
            DeploymentViewModel model = m.Open();
            Assert.True(model.Enemies.Count == 6 && model.Enemies.All(e => !e.Unknown && e.Flag != null && e.Age == "" && e.AgeVisibility == Visibility.Collapsed), $"every group, named ({model.Enemies.Count})");
            Assert.True(Row(model, m.Unseen).Name == "Soviet task force, 1 ship" && Row(model, m.Sub).Name == "Soviet submarine task force, 1 boat" && Row(model, m.Seen).Name == "Soviet task force, 3 ships"
                        && Row(model, m.HiddenFlight).Summary.StartsWith($"4 {sim.Catalog.DisplayName(m.FlightUnit)}"), $"{Row(model, m.Seen).Name} / {Row(model, m.Sub).Name} / {Row(model, m.HiddenFlight).Summary}");
            Assert.True(model.EnemyNote == "" && model.EnemyNoteVisibility == Visibility.Collapsed && !model.EnemyHint.Contains("Only what our sensors"), "no fix to tell of");
            Assert.True(Row(model, m.Seen).Status.StartsWith("somewhere within "), Row(model, m.Seen).Status);
            NothingLogged("the fog off");
        }
        finally
        {
            sim.State.Definition.fogOfWar = fog;
        }
    }

    // (A field's row whose loadout can't fly there and back (a source field beyond 300 nm, Battles.SortieReaches)
    // says so, none to send; another loadout that reaches sends as before.)
    public static void ALoadoutOutOfReachSaysSo()
    {
        var row = new AirfieldRow
        {
            Ready = 4, Loadouts = new List<string> { "AirToAir", "AntiShip" },
            Reaches = l => l != "AntiShip", Lacking = _ => null,
        };
        row.Armable = l => row.Reaches(l) ? 4 : 0;
        row.SelectedLoadout = "AntiShip";
        Assert.True(row.Most == 0 && row.Arming == "can't fly there and back in this loadout" && row.ArmingNone, $"out of reach: {row.Arming}");
        row.SelectedLoadout = "AirToAir";
        Assert.True(row.Most == 4 && row.Arming == "", $"in reach: {row.Arming}");
    }

    // An armed, held flight's row (its loadout fixed, its callsign and count, the stepper up to them) and one of our boats' row.
    public static void AnArmedFlightAndOurBoatsHaveTheirRows()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        CampaignState state = sim.State;
        Squadron squadron = state.Squadrons.First(s => s.BaseId == m.Home.id && s.SideId == "blue" && s.Airframes.Count(a => a.Status == AirframeStatus.Ready && sim.Catalog.Aircraft(a.UnitIni).Loadouts.Count > 0) >= 4);
        List<Airframe> two = squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && sim.Catalog.Aircraft(a.UnitIni).Loadouts.Count > 0).Take(2).ToList();
        string unit = two[0].UnitIni, loadout = sim.Catalog.Aircraft(unit).Loadouts[0].Name;
        two = squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready && a.UnitIni == unit).Take(2).ToList();
        var armed = new PendingFlight { Id = state.NextId(), Callsign = "Tomcat 1", SquadronId = squadron.Id, UnitIni = unit, LoadoutName = loadout, ReadyAt = state.Now.AddMinutes(-20) };
        foreach (Airframe airframe in two)
        {
            airframe.Status = AirframeStatus.Armed;
            armed.Airframes.Add(airframe);
        }
        state.PendingFlights.Add(armed);
        TaskForce boats = Group(sim, m.Engagement.Point, "blue", "SUBRON 7", "US", 40, Boat(sim), Boat(sim));
        DeploymentViewModel model = m.Open();
        AirfieldRow row = model.Airfields.Single(r => r.Armed == armed);
        Assert.True(row.Summary == $"{squadron.Name} · {GeoPoint.DistanceNm(state.Position(m.Home), m.Engagement.Point):0} nm · Tomcat 1 · 2 armed" && row.SelectedLoadout == loadout
                    && row.ArmedVisibility == Visibility.Visible && row.LoadoutVisibility == Visibility.Collapsed && row.Most == 2 && row.ArmingVisibility == Visibility.Collapsed, $"the armed row: {row.Summary} / {row.SelectedLoadout}");
        row.MoreCommand.Execute(null);
        row.MoreCommand.Execute(null);
        row.MoreCommand.Execute(null);
        Assert.True(row.SelectedCount == 2 && model.Kpis[1].Value == "2" && model.DeploymentKey().Contains($":{armed.Id}=2x{loadout}"), $"sent: {row.SelectedCount}");
        DeployGroup ours = Row(model, boats);
        Assert.True(ours.Summary == "2 boats · 15 kn · fuel 100 %" && ours.Placeholder == "SUB" && ours.VisualType == SeapowerUI.MapVisualType.Submarine && ours.FormationVisibility == Visibility.Visible, $"our boats: {ours.Summary} ({ours.Placeholder})");
        LayOut(View(), model, 1920, 1022, "an armed flight and boats");
        NothingLogged("an armed flight");
    }

    private static string Boat(CampaignSim sim) => sim.State.Definition.catalogue.First(e => e.side == "blue" && !e.aircraft && sim.Catalog.IsSubmarine(e.unit)).unit;

    // A landing on one of our bases: the title, its (i)s, the defences ashore, Leave to the garrison.
    public static void ALandingKeepsItsWords()
    {
        Meeting m = Meet();
        CampaignSim sim = m.Sim;
        CampaignState state = sim.State;
        BaseDefinition home = m.Home;
        m.Engagement.Landing = new Landing { BaseId = home.id, TaskForceId = m.Known.Id, AttackerSideId = "red", Approach = true };
        DeploymentViewModel model = m.Open();
        Assert.True(model.Title == $"Enemy landing at {home.name}" && model.WindowTitle == $"Battle · enemy landing at {home.name}", model.WindowTitle);
        Assert.True(model.Subtitle.Contains($"An enemy landing group") && model.EnemyHint.Contains("Sink the landing ships"), $"{model.Subtitle} / {model.EnemyHint}");
        Assert.True(model.AvoidText == "Leave to the garrison" && model.AvoidTip.StartsWith("Commit nothing more"), model.AvoidText);
        Assert.True(model.AshoreVisibility == (string.IsNullOrEmpty(model.Ashore) ? Visibility.Collapsed : Visibility.Visible) && !string.IsNullOrEmpty(model.Ashore), $"ashore: {model.Ashore}");
        NothingLogged("a landing");
    }

    // ((Rework P6, package B) A game master's keyed landing on one of our bases: the defender's line on the deploy screen says the
    // battle ashore ("must destroy every defender ashore"), never the hold; today's enemy landing keeps the hold (the gate by the group,
    // Invasions.AshoreRules(TaskForce), as the contact's briefing has it).
    public static void AKeyedEnemyLandingsLineHasNoHold()
    {
        foreach (bool keyed in new[] { true, false })
        {
            Meeting m = Meet();
            CampaignSim sim = m.Sim;
            m.Engagement.Landing = new Landing { BaseId = m.Home.id, TaskForceId = m.Known.Id, AttackerSideId = "red", Approach = true };
            if (keyed)
            {
                DynamicCampaignMod.Core.AI.SideAiState red = sim.AI.Memory("red");
                DynamicCampaignMod.Core.AI.EnemyLanding record = DynamicCampaignMod.Core.AI.EnemyLandings.Decide(sim.State, red, m.Home, warned: false);
                record.GroupId = m.Known.Id;
                red.Tasks.Add(new DynamicCampaignMod.Core.AI.InvasionTask { Id = sim.State.NextId(), MoverId = m.Known.Id, BaseId = m.Home.id, Since = sim.State.Now, EnemyLandingKey = record.Key });
            }
            DeploymentViewModel model = m.Open();
            if (keyed)
                Assert.True(model.Subtitle.Contains("must destroy every defender ashore") && !model.Subtitle.Contains("hold within"), model.Subtitle);
            else
                Assert.True(model.Subtitle.Contains("hold within"), $"today's: the hold ({model.Subtitle})");
            NothingLogged(keyed ? "a keyed landing" : "today's landing");
        }
    }

    // ((Rework P6, package C) A game master's landing on a beach of ours: the deploy screen gives the enemy landing's lines (the battle ashore
    // must destroy every defender), the landing group unnamed, never "ours once"; our own landing on a beach keeps its lines.)
    public static void AnEnemyBeachLandingsLinesAreTheDefenders()
    {
        foreach (bool enemy in new[] { true, false })
        {
            Meeting m = Meet();
            CampaignSim sim = m.Sim;
            string attacker = enemy ? "red" : "blue", defender = enemy ? "blue" : "red";
            LandCell cell = sim.Fronts.Map.Cells.First(c => c.Coast && c.BaseIds.Length == 0 && sim.Fronts.OwnerOf(c) == defender && sim.Invasions.BeachOf(c, c.Centre) != null);
            TaskForce lander = enemy ? m.Known : m.Ours;
            m.Engagement.Landing = new Landing { TaskForceId = lander.Id, AttackerSideId = attacker, Beach = true, Ashore = true, BeachCellId = cell.Id, BeachPoint = cell.Centre };
            DeploymentViewModel model = m.Open();
            if (enemy)
                Assert.True(model.Title.StartsWith("Enemy landing at the beach") && model.Subtitle.Contains("must destroy every defender ashore") && !model.Subtitle.Contains("is ours once")
                            && !model.Subtitle.Contains(lander.Name) && !model.EnemyHint.Contains("is ours"), $"{model.Title} | {model.Subtitle} | {model.EnemyHint}");
            else
                Assert.True(model.Title.StartsWith("Landing on the beach") && model.Subtitle.Contains("is ours once"), $"ours: {model.Title} | {model.Subtitle}");
            NothingLogged(enemy ? "an enemy beach landing" : "our beach landing");
        }
    }

    // A commanders' contact: Leave to commander shown, the default (sand, Enter: CampaignUI), and settled by its command.
    public static void ACommandersContactHasLeaveAsItsDefault()
    {
        Meeting m = Meet();
        CampaignState state = m.Sim.State;
        TaskForce theirs = state.TaskForces.First(t => t.SideId == "blue" && state.Command.NodeOf(t.Id) != null);
        state.Command.Set(state.Command.NodeOf(theirs.Id), Automation.Automatic);
        state.Command.Sync(state);
        theirs.Position = m.Engagement.Point;
        m.Engagement.Contacts.Remove(m.Ours);
        m.Engagement.Contacts.Insert(0, theirs);
        // ((1.0.1 package 5, item 15: the player is asked) His own groups and flight he runs himself, left in reach of his
        // commanders' contact, now make it ask (STAY OUT, CommandBattles.HisInReach): taken out of reach here, so this stays the plain
        // commanders' contact with Leave to commander.)
        foreach (TaskForce own in new[] { m.Ours, m.Joiner })
            own.Position = GeoPoint.Offset(m.Engagement.Point, 0, 800);
        state.Flights.Remove(m.OurFlight);
        Assert.True(!CommandBattles.JoinAsked(m.Sim, m.Engagement), "(none of his own in reach)");
        Assert.True(CommandBattles.Commanders(state, m.Engagement), "(a commanders' contact)");
        DeploymentViewModel model = m.Open();
        Assert.True(model.Commanders && model.LeaveVisibility == Visibility.Visible && model.LeaveCommand != null && model.LeaveTip.StartsWith("Its commander fights it"), "Leave to commander shown");
        // ((Rework G) No renown in Career's words.)
        Assert.True(model.LeaveTip.EndsWith("(renown and points as your own)."), model.LeaveTip);
        state.Mode = CampaignMode.Career;
        Assert.True(m.Open().LeaveTip.EndsWith("doesn't call you (points as your own)."), "Career's tip");
        state.Mode = CampaignMode.TheatreCommander;
        LayOut(View(), model, 1920, 1022, "a commanders' contact");
        NothingLogged("a commanders' contact");
    }

    // ---- The step strip ----

    public static void TheStepStripWalksTheFlow()
    {
        // Which step is up.
        Assert.True(BattleSteps.Of(false, false, false, false, true, false) == BattleStepKind.Contact && BattleSteps.Of(false, false, false, false, true, true) == BattleStepKind.Deploy
                    && BattleSteps.Of(false, false, false, true, true, true) == BattleStepKind.Odds && BattleSteps.Of(true, false, false, false, true, true) == BattleStepKind.Battle
                    && BattleSteps.Of(true, true, false, false, false, false) == BattleStepKind.Report && BattleSteps.Of(false, false, true, false, false, false) == BattleStepKind.Report
                    && BattleSteps.Of(false, false, false, false, false, false) == BattleStepKind.None, "the steps");
        // The viewer over the odds and the scene under it; a report left behind a new contact still its own step.
        Assert.True(BattleSteps.Of(true, false, false, true, true, false) == BattleStepKind.Battle && BattleSteps.Of(false, false, true, false, true, true) == BattleStepKind.Report, "over each other");

        var steps = new BattleSteps();
        string[] States() => steps.Steps.Select(s => s.State).ToArray();
        Assert.True(steps.Visibility == Visibility.Collapsed && steps.Steps.Select(s => s.Name).SequenceEqual(new[] { "CONTACT", "DEPLOY", "ODDS", "BATTLE", "REPORT" }), "five steps, hidden");
        Assert.True(steps.Steps.Take(4).All(s => s.NextVisibility == Visibility.Visible) && steps.Steps[4].NextVisibility == Visibility.Collapsed, "a chevron after each but the last");
        string line = BattleSteps.LineOf("Contact off Danjo Gunto", new DateTime(1985, 6, 7, 13, 48, 0));
        Assert.True(line == "CONTACT OFF DANJO GUNTO · 7 JUN 13:48Z", line);
        steps.Show(BattleStepKind.Contact, line, true);
        Assert.True(steps.Visibility == Visibility.Visible && steps.HeldVisibility == Visibility.Visible && steps.Line == line
                    && States().SequenceEqual(new[] { "Current", "Coming", "Coming", "Coming", "Coming" }), $"Contact: {string.Join(" ", States())}");
        steps.Show(BattleStepKind.Odds, line, true);
        Assert.True(States().SequenceEqual(new[] { "Passed", "Passed", "Current", "Coming", "Coming" }), $"Odds: {string.Join(" ", States())}");
        Assert.True(steps.Steps[0].TickVisibility == Visibility.Visible && steps.Steps[0].NumberVisibility == Visibility.Collapsed && steps.Steps[2].NumberVisibility == Visibility.Visible
                    && steps.Steps[2].TickVisibility == Visibility.Collapsed && steps.Steps[4].NumberVisibility == Visibility.Visible, "a tick on those passed");
        // Back from the odds: the steps follow, nothing stuck.
        steps.Show(BattleStepKind.Deploy, line, true);
        Assert.True(States().SequenceEqual(new[] { "Passed", "Current", "Coming", "Coming", "Coming" }) && steps.Steps[2].TickVisibility == Visibility.Collapsed, $"Back: {string.Join(" ", States())}");
        steps.Show(BattleStepKind.Report, line, false);
        Assert.True(States().SequenceEqual(new[] { "Passed", "Passed", "Passed", "Passed", "Current" }) && steps.HeldVisibility == Visibility.Collapsed, "the report");
        steps.Show(BattleStepKind.None, line, false);
        Assert.True(steps.Visibility == Visibility.Collapsed && States().All(s => s == "Coming"), "the flow over");

        // The line: a landing's report keeps the contact's; a played battle's, its screen gone, its own; the open report's over a contact opened behind it.
        const string landing = "LANDING AT SASEBO · 7 JUN 13:48Z";
        var report = new BattleReport { EngagementId = 7, Where = "off Sasebo", At = new DateTime(1985, 6, 7, 15, 0, 0) };
        Assert.True(BattleSteps.ReportLine(report, 7, landing) == landing && BattleSteps.ReportLine(report, 9, landing) == "CONTACT OFF SASEBO · 7 JUN 15:00Z", BattleSteps.ReportLine(report, 9, landing));
        Assert.True(BattleSteps.LineFor(BattleStepKind.Report, false, "R", "C") == "R" && BattleSteps.LineFor(BattleStepKind.Deploy, false, "R", "C") == "C" && BattleSteps.LineFor(BattleStepKind.Report, true, "R", "C") == "C",
                    "the report's line on its window's step only");

        // Idle: told the same each tick, nothing told, no byte.
        steps.Show(BattleStepKind.Deploy, line, true);
        int told = 0;
        steps.PropertyChanged += (s, e) => told++;
        foreach (BattleStep step in steps.Steps)
            step.PropertyChanged += (s, e) => told++;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
        {
            BattleStepKind now = BattleSteps.Of(false, false, false, false, true, true);
            steps.Show(now, line, true);
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0 && told == 0, $"idle: {bytes} bytes, {told} told");
        NothingLogged("the strip");
    }

    // Which report is the flow's last step: the report gate holds it the same either way.
    public static void TheReportsOfTheFlow()
    {
        var played = new BattleReport { EngagementId = 5 };
        var settled = new BattleReport { EngagementId = 7, AutoResolved = true };
        var strike = new BattleReport { EngagementId = 9, StrikeOn = "Kadena" };
        var others = new BattleReport { EngagementId = 11, OtherCommanders = true };
        var away = new BattleReport { EngagementId = 12, AutoResolved = true };
        Assert.True(ReportGate.OfTheFlow(played, 0) && ReportGate.OfTheFlow(settled, 7) && !ReportGate.OfTheFlow(away, 7) && !ReportGate.OfTheFlow(away, 0) && !ReportGate.OfTheFlow(strike, 7) && !ReportGate.OfTheFlow(others, 7),
                    "a battle played or the contact on the screen; not a strike, nor the commanders'");
        Assert.True(ReportGate.OfTheFlow(strike, 9) && ReportGate.OfTheFlow(others, 11), "(the contact he had on screen, whatever it was)");
    }

    // ---- (1.0.4 contact rings, S4-S5) A ringed contact ----

    // The meeting above opened at TG 77.4's Medium ring (80 nm) against KUG 1, 20 nm apart; TG 77.5 (70 nm east, 50 off the line) inside it;
    // TG 77.6 150 nm east (about 130 off the line, its enemy end where the screen shows KUG 1), out in the ships' can-join area (160 nm).
    private static (Meeting Meeting, TaskForce Far) Ringed(bool theyOpened = false)
    {
        Meeting m = Meet();
        TaskForce far = Group(m.Sim, m.Engagement.Point, "blue", "TG 77.6", "US", 150, "usn_dd_spruance", "usn_ddg_kidd");
        // (Our flight far from its field is at bingo in this meeting, and a flight at bingo neither fights nor can join: fuel enough, so it fights.)
        m.OurFlight.FuelNm = m.OurFlight.MaxFuelNm = 20000;
        Engagement e = m.Engagement;
        e.RingNm = 80;
        e.RingSetting = ContactRing.Medium;
        e.RingMoverId = theyOpened ? m.Known.Id : m.Ours.Id;
        e.RingCentre = theyOpened ? m.Known.Position : m.Ours.Position;
        e.TheyOpened = theyOpened;
        e.HisId = m.Ours.Id;
        e.TheirId = m.Known.Id;
        e.HisAt = m.Ours.Position;
        e.TheirAt = m.Known.Position;
        // (The enemy end as shown: where the screen draws it, ContactBriefing.Believed's centre, as Core stores it at opening.)
        e.TheirShownAt = ContactBriefing.Believed(m.Sim, e, m.Known, m.Sim.State.IntelOf("blue").Contacts[m.Known.Id]).Item1;
        e.ApartNm = GeoPoint.DistanceNm(m.Ours.Position, m.Known.Position);
        e.ShipJoinNm = ContactRings.ShipJoinNm(e.RingNm);
        e.AirJoinNm = ContactRings.AirJoinNm;
        return (m, far);
    }

    // The two sections and their headings' texts, a tick bringing a group into the fight and taking it out again (the contact, the tiles, the
    // map's deployment and the plan follow), no arrival time anywhere, Avoid as usual; a contact that is not ringed keeps its one list.
    public static void ARingedContactHasInTheFightAndCanJoin()
    {
        var (m, far) = Ringed();
        CampaignSim sim = m.Sim;
        DeploymentViewModel model = m.Open();
        Engagement e = m.Engagement;
        Assert.True(model.Ringed && model.RingedVisibility == Visibility.Visible && model.ClassicVisibility == Visibility.Collapsed, "ringed: the two sections shown");
        Assert.True(model.FightNote == "inside TG 77.4's ring · Medium · 80 nm", model.FightNote);
        Assert.True(model.CanJoinNote == "tick to bring · ships within 160 nm, aircraft and fields within 250 nm", model.CanJoinNote);
        DeployGroup ours = Row(model, m.Ours), joiner = Row(model, m.Joiner), flight = Row(model, m.OurFlight), farRow = Row(model, far);
        Assert.True(model.FightGroups.Contains(ours) && model.FightGroups.Contains(joiner) && model.FightGroups.Contains(flight) && !model.FightGroups.Contains(farRow),
                    $"in the fight: {string.Join(", ", model.FightGroups.Select(g => g.Name))}; can join: {string.Join(", ", model.JoinGroups.Select(g => g.Name))}");
        Assert.True(model.JoinGroups.Count == 1 && model.JoinGroups[0] == farRow && model.Groups.Contains(farRow), $"can join: {string.Join(", ", model.JoinGroups.Select(g => g.Name))}");
        string farNm = $"{Battles.FromContactNm(e, far.Position):0} nm", joinerNm = $"{Battles.FromContactNm(e, m.Joiner.Position):0} nm";
        Assert.True(ours.Line == "in contact" && joiner.Line == joinerNm && joiner.Distance == joinerNm && farRow.Line == farNm,
                    $"the lines: {ours.Line} / {joiner.Line} / {farRow.Line}");
        Assert.True(farRow.CanJoin && !farRow.Ticked && !farRow.Deploy && !ours.CanJoin && farRow.Disposition != null && farRow.FormationVisibility == Visibility.Visible,
                    "the far group unticked, not deployed, with its own switch and Stations");
        Assert.True(model.Kpis[0].Key == "IN THE FIGHT" && model.Kpis[0].Value == "3 groups" && model.Kpis[0].Sub == "none joining", $"the tile: {model.Kpis[0].Key} {model.Kpis[0].Value} {model.Kpis[0].Sub}");
        Assert.True(!model.DeploymentKey().Contains($"{far.Id}@") && !sim.Battles.InReach(e, "blue").Contains(far), "unticked: not deployed, not in the fight");
        // No arrival time anywhere on the screen's rows.
        foreach (DeployGroup row in model.Groups)
            Assert.True(!Texts(row).Any(t => Regex.IsMatch(t, @"arriv|\bETA\b|\bin \d+ ?(h|min)\b", RegexOptions.IgnoreCase)), $"{row.Name}: no arrival time");

        int changes = 0;
        model.GroupsChanged += () => changes++;
        farRow.Ticked = true;
        Assert.True(e.Ticked.Contains(far.Id) && farRow.Ticked && farRow.Deploy && changes > 0, "ticked: the contact holds it, deployed");
        Assert.True(model.Kpis[0].Value == "3 groups" && model.Kpis[0].Sub == "1 joining", $"the tile: {model.Kpis[0].Value} {model.Kpis[0].Sub}");
        Assert.True(model.DeploymentKey().Contains($"{far.Id}@") && sim.Battles.InReach(e, "blue").Contains(far), "ticked: placed and in the fight");
        farRow.Ticked = false;
        Assert.True(!e.Ticked.Contains(far.Id) && !farRow.Deploy && model.Kpis[0].Sub == "none joining" && !model.DeploymentKey().Contains($"{far.Id}@"), "unticked again: out");
        // A row in the fight has no tick.
        ours.Ticked = true;
        Assert.True(!ours.Ticked && !e.Ticked.Contains(m.Ours.Id), "a row in the fight is not ticked");
        // His own opening: Avoid as usual.
        Assert.True(model.AvoidEnabled && model.AvoidText.StartsWith("Avoid · ") && model.AvoidVisibility == Visibility.Visible, $"Avoid offered: {model.AvoidText}");
        // A ticked group kept on the contact: the screen opened again shows it ticked.
        farRow.Ticked = true;
        DeploymentViewModel again = m.Open();
        Assert.True(Row(again, far).Ticked && Row(again, far).Deploy && again.Kpis[0].Sub == "1 joining", "reopened: still ticked");

        // The same meeting not ringed: one list, as before.
        Meeting plain = Meet();
        DeploymentViewModel classic = plain.Open();
        Assert.True(!classic.Ringed && classic.ClassicVisibility == Visibility.Visible && classic.RingedVisibility == Visibility.Collapsed && classic.JoinGroups.Count == 0
                    && classic.FightGroups.SequenceEqual(classic.Groups) && classic.Kpis[0].Key == "IN REACH" && classic.AvoidEnabled && Row(classic, plain.Joiner).Line == "70 nm · joins",
                    "not ringed: as before");
        NothingLogged("a ringed contact");
    }

    // They opened it: "they opened it · at 80 nm" (never their group's name nor setting), Avoid greyed with its tip and doing nothing; a landing
    // made ringed keeps its own buttons.
    public static void WhenTheyOpenedItAvoidIsGreyed()
    {
        var (m, _) = Ringed(theyOpened: true);
        DeploymentViewModel model = m.Open();
        Assert.True(model.FightNote == "they opened it · at 80 nm" && !model.FightNote.Contains(m.Known.Name), model.FightNote);
        Assert.True(!model.AvoidEnabled && model.AvoidText == "Avoid" && model.AvoidTip == "They opened this fight. Only the side that opens a contact decides." && model.AvoidVisibility == Visibility.Visible,
                    $"Avoid greyed: {model.AvoidText} / {model.AvoidTip}");
        model.AvoidCommand.Execute(null);
        Assert.True(m.Sim.State.PendingEngagement == m.Engagement && !m.Engagement.AvoidFailed, "a press does nothing");
        // An enemy landing made ringed: its own button, as before.
        var (landing, _) = Ringed();
        landing.Engagement.Landing = new Landing { BaseId = landing.Home.id, TaskForceId = landing.Known.Id, AttackerSideId = "red", Approach = true };
        DeploymentViewModel defence = landing.Open();
        Assert.True(defence.AvoidText == "Leave to the garrison" && defence.AvoidEnabled, $"a landing's own button: {defence.AvoidText}");
        NothingLogged("they opened it");
    }

    // (A tick brings exactly what Core brings (Battles.InReach's deck rule), and an untick takes it away:
    // A, a far carrier group ticked brings her flight aloft 350 nm off (beyond 250 nm: no row before), shown ticked and deployed;
    // B, a flight ticked 200 nm off brings her carrier 400 nm off (beyond 160 nm: no row before).
    public static void ATickBringsWhatCoreBrings()
    {
        foreach (bool tickCarrier in new[] { true, false })
        {
            var (m, _) = Ringed();
            CampaignSim sim = m.Sim;
            Engagement e = m.Engagement;
            string cv = sim.State.Definition.catalogue.Where(x => !x.aircraft && x.side == "blue").Select(x => x.unit)
                .First(u => sim.Catalog.Ship(u) is ShipSpec s && s.HasRole("Carrier"));
            TaskForce carrier = Group(sim, e.Point, "blue", "CVBG Midway", "US", tickCarrier ? 150 : 420, cv, "usn_ddg_kidd");
            Flight flight = FlightOf(sim, e.Point, "blue", "US", sim.State.Squadrons.First(q => q.SideId == "blue" && q.Airframes.Count > 0).Airframes[0].UnitIni, 2, tickCarrier ? 370 : 220);
            flight.FuelNm = flight.MaxFuelNm = 20000;
            flight.CarrierHullId = carrier.Ships[0].Id;
            DeploymentViewModel model = m.Open();
            string which = tickCarrier ? "A, the carrier ticked" : "B, her flight ticked";
            DeployGroup ticked = Row(model, tickCarrier ? (Mover)carrier : flight);
            Mover broughtMover = tickCarrier ? flight : carrier;
            Assert.True(ticked != null && model.JoinGroups.Contains(ticked) && Row(model, broughtMover) == null && model.Kpis[0].Sub == "none joining",
                        $"{which}: the one on the list, the other without a row ({string.Join(", ", model.JoinGroups.Select(g => g.Name))})");
            int version = model.RowsVersion;
            ticked.Ticked = true;
            Assert.True(sim.Battles.InReach(e, "blue").Contains(broughtMover), $"{which}: (Core brings the other)");
            DeployGroup brought = Row(model, broughtMover);
            Assert.True(brought != null && model.JoinGroups.Contains(brought) && brought.Ticked && brought.Deploy && ticked.Ticked && ticked.Deploy && model.RowsVersion > version,
                        $"{which}: the other shown ticked and deployed on the Can join list");
            Assert.True(model.Kpis[0].Sub == "2 joining" && model.DeploymentKey().Contains($"{broughtMover.Id}@") && model.DeploymentKey().Contains($"{ticked.Mover.Id}@"),
                        $"{which}: both placed and counted: {model.Kpis[0].Sub}");
            ticked.Ticked = false;
            Assert.True(!sim.Battles.InReach(e, "blue").Contains(broughtMover) && Row(model, broughtMover) == null && !ticked.Ticked && !ticked.Deploy
                        && model.Kpis[0].Sub == "none joining" && !model.DeploymentKey().Contains($"{broughtMover.Id}@"), $"{which}: unticked, both out again");
        }
        NothingLogged("a tick brings what Core brings");
    }

    // The ringed screen laid out at the strip windows' sizes, 1080p and 150 % UI scale: nothing cut, a ticked and an unticked Can join row.
    public static void ARingedContactLaysOut()
    {
        string xaml = View();
        foreach (var (width, height) in Layout.WindowSizes.Concat(new[] { (1920.0, 1080.0 - 58), (1280.0, 720.0 - 58) }))
        {
            var (m, far) = Ringed();
            DeploymentViewModel model = m.Open();
            LayOut(xaml, model, width, height, "a ringed contact");
            Row(model, far).Ticked = true;
            LayOut(xaml, model, width, height, "a ringed contact, ticked");
        }
        var (them, _) = Ringed(theyOpened: true);
        LayOut(xaml, them.Open(), 1920, 1080 - 58, "they opened it");
        NothingLogged("the ringed window laid out");
    }

    // ---- The views parsed and laid out ----

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string Xaml(string file)
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(file), Read);
    }

    private static string View() => Xaml("DeploymentScene.xaml");

    private static void LayOut(string xaml, DeploymentViewModel model, double width, double height, string at)
    {
        // (As CampaignUI: narrow, each group's switch under its summary.)
        model.Fit(width);
        Assert.True(model.Groups.Where(g => g.Disposition != null).All(g => (g.SwitchBelowVisibility == Visibility.Visible) == (DeploymentViewModel.PanelWidth(width) < DeploymentViewModel.CompactWidth)
                                                                          && (g.SwitchVisibility == Visibility.Visible) != (g.SwitchBelowVisibility == Visibility.Visible)),
                    $"{at} at {width}: the switch beside the line, or under the summary when narrow");
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        foreach (PanelTab tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Layout.Settle(view, root, ref time);
            string where = $"{at}, {tab.Name}, at {width} x {height}";
            var panel = (FrameworkElement)root.FindName("Panel");
            Assert.True(Math.Abs(panel.ActualWidth - DeploymentViewModel.PanelWidth(width)) < 1 && Math.Abs(panel.ActualHeight - (height - BattleSteps.Height)) < 1
                        && Math.Abs(panel.TranslatePoint(new Point(0, 0), root).X + panel.ActualWidth - width) < 1, $"{where}: docked right, {panel.ActualWidth} x {panel.ActualHeight}");
            Layout.Check(root, where);
            List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
            Assert.True(scrolls.Count == 1 && !Layout.Descendants(scrolls[0]).OfType<ScrollViewer>().Any(Layout.Shown) && scrolls[0].ActualHeight > 120,
                        $"{where}: one scroll ({scrolls.Count}, {scrolls.FirstOrDefault()?.ActualHeight:0} high)");
            foreach (Button button in Layout.Descendants(root).OfType<Button>().Where(Layout.Shown))
            {
                Point corner = button.TranslatePoint(new Point(0, 0), root);
                bool main = button.Command == model.PlayCommand || button.Command == model.LeaveCommand || button.Command == model.DeployCommand;
                bool tabButton = model.Tabs.Items.Any(t => t.Command == button.Command);
                bool row = !main && !tabButton && scrolls.Any(s => Layout.Descendants(s).Contains(button));
                if (!ReferenceEquals(button.Style, root.FindResource("Segment")) && !tabButton && !ReferenceEquals(button.Style, root.FindResource("RowButton")))
                    Assert.True(Math.Abs(button.ActualHeight - (main ? 36 : row ? 22 : 24)) < 0.5, $"{where}: the button {button.Content} {button.ActualHeight:0} high");
                // (A row's may be scrolled out of sight; every other whole on screen.)
                bool inScroll = scrolls.Any(s => Layout.Descendants(s).Contains(button));
                Assert.True(corner.X >= panel.TranslatePoint(new Point(0, 0), root).X - 0.5 && corner.X + button.ActualWidth <= width + 0.5 && (inScroll || corner.Y + button.ActualHeight <= height + 0.5),
                            $"{where}: the button {button.Content} at {corner.X:0}, {corner.Y:0}");
            }
            // ((1.0.4) A row stretched across the list: its Stations at the right edge, in the fight and on the Can join list alike.)
            double listRight = scrolls[0].TranslatePoint(new Point(0, 0), root).X + scrolls[0].ActualWidth;
            foreach (Button stations in Layout.Descendants(root).OfType<Button>().Where(b => Layout.Shown(b) && "Stations".Equals(b.Content)))
                Assert.True(listRight - (stations.TranslatePoint(new Point(0, 0), root).X + stations.ActualWidth) < 40,
                            $"{where}: Stations at the row's right ({stations.TranslatePoint(new Point(0, 0), root).X + stations.ActualWidth:0} against {listRight:0})");
            Button play = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.PlayCommand);
            // (The sand main action unless Leave to commander is the default, then plain.)
            Assert.True((string)play.Content == "PLAY BATTLE" && ReferenceEquals(play.Style, panel.FindResource("PlayButton")) && play.FontWeight == (model.Commanders ? FontWeight.Normal : FontWeight.Bold),
                        $"{where}: one PLAY BATTLE, {play.FontWeight}");
            // ((The deploy is mandatory, so no play battle in the contact) On Briefing DEPLOY › in its place, PLAY BATTLE
            // and Auto-resolve on Deploy alone.)
            Button deploy = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.DeployCommand);
            Button auto = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.AutoResolveCommand);
            bool briefing = tab == model.BriefingTab;
            Assert.True(Layout.Shown(play) == (!briefing && !model.GuestDeployment) && Layout.Shown(auto) != briefing && Layout.Shown(deploy) == briefing && (string)deploy.Content == "DEPLOY ›"
                        && ReferenceEquals(deploy.Style, panel.FindResource("PlayButton")), $"{where}: DEPLOY › on Briefing, PLAY BATTLE and Auto-resolve on Deploy");
            // ((1.0.4 contact rings) "IN THE FIGHT" on a ringed contact's.)
            TextBlock kpi = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == model.Kpis[0].Key);
            Assert.True(Layout.Shown(kpi) && kpi.TranslatePoint(new Point(0, 0), root).X + 140 <= width, $"{where}: the KPIs on screen");
        }
        model.Tabs.Choose(model.BriefingTab);
    }

    public static void TheWindowLaysOutAtItsSizes()
    {
        Assert.True(DeploymentViewModel.PanelWidth(1920) == 680 && DeploymentViewModel.PanelWidth(1280) == 640 && DeploymentViewModel.PanelWidth(1100) == 550, "its widths");
        string xaml = View(), strip = Xaml("StepStrip.xaml");
        Assert.True(!Regex.IsMatch(xaml, @"<!--\s*include:") && xaml.Contains("x:Key=\"KpiBox\"") && !Regex.IsMatch(strip, @"<!--\s*include:"), "(the shared styles put in)");
        // The view's sizes: the strip windows' least and largest; 1080p and 150 % UI scale, less the top bar (the bars collapse under the scene).
        var sizes = Layout.WindowSizes.Concat(new[] { (1920.0, 1080.0 - 58), (1280.0, 720.0 - 58) }).ToList();
        foreach (var (width, height) in sizes)
        {
            Meeting m = Meet();
            DeploymentViewModel model = m.Open();
            LayOut(xaml, model, width, height, "the contact");
            // A group dispersed (its own switch), a message at its foot.
            Row(model, m.Joiner).Disposition[1].Command.Execute(null);
            model.AutoResolveAgain();
            LayOut(xaml, model, width, height, "with a message");
            // ((1.0.1 package 7, item 7) The command tags on every row, a long name before the longest: each tag whole, the
            // name trimmed before it.)
            for (int i = 0; i < model.Groups.Count; i++)
            {
                DeployGroup row = model.Groups[i];
                row.Yours = i == 0;
                row.Beside = i == 0 ? null : "LT. CDR. JOHNSON · BESIDE YOU";
                if (i == 1)
                    row.Name = "Amphibious Ready Group Okinawa Relief Squadron";
            }
            LayOut(xaml, model, width, height, "with the command tags");

            var steps = new BattleSteps();
            var root = (FrameworkElement)GUI.ParseXaml(strip);
            root.DataContext = steps;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)BattleSteps.Height);
            double time = 0;
            foreach (BattleStepKind step in new[] { BattleStepKind.Contact, BattleStepKind.Odds, BattleStepKind.Report })
            {
                steps.Show(step, BattleSteps.LineOf("Landing on the beach at the far end of the longest named coast", new DateTime(1985, 6, 7, 13, 48, 0)), true);
                Layout.Settle(view, root, ref time);
                Assert.True(Math.Abs(root.ActualHeight - BattleSteps.Height) < 0.5 && Math.Abs(root.ActualWidth - width) < 1, $"the strip {root.ActualWidth} x {root.ActualHeight}");
                Layout.Check(root, $"the strip at {step}, {width}");
                TextBlock report = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == "REPORT"), held = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == "clock held");
                Assert.True(report.TranslatePoint(new Point(0, 0), root).X + report.ActualWidth < held.TranslatePoint(new Point(0, 0), root).X && Layout.Shown(held)
                            && held.TranslatePoint(new Point(0, 0), root).X + held.ActualWidth <= width, $"the strip's five steps and its note fit at {width}");
            }
        }
        NothingLogged("the window laid out");
    }

    // A narrow view: the row of answers with Leave to commander whole beside the longest Avoid, on an armed flight's row.
    public static void TheLongestAnswersFit()
    {
        Meeting m = Meet();
        CampaignState state = m.Sim.State;
        BaseDefinition home = m.Home;
        m.Engagement.Landing = new Landing { BaseId = home.id, TaskForceId = m.Known.Id, AttackerSideId = "red", Approach = true };
        TaskForce theirs = state.TaskForces.First(t => t.SideId == "blue" && state.Command.NodeOf(t.Id) != null);
        state.Command.Set(state.Command.NodeOf(theirs.Id), Automation.Automatic);
        state.Command.Sync(state);
        m.Engagement.Contacts.Remove(m.Ours);
        m.Engagement.Contacts.Insert(0, theirs);
        DeploymentViewModel model = m.Open();
        Assert.True(model.AvoidText == "Leave to the garrison" && model.Commanders, $"(both: {model.AvoidText}, {model.Commanders})");
        foreach (var (width, height) in new[] { (1100.0, 560.0), (1280.0, 662.0) })
            LayOut(View(), model, width, height, "the longest answers");
        NothingLogged("the longest answers");
    }

    // Every {Binding a.b} of a view (with StripStyles' templates and styles put in) is a public property of the type it binds to, each element read
    // against its own data context; no colour of its own in the model nor a hex colour in the view.
    private static void BindingsOf(string xaml, Type model, string name, string[] bound, string[] templated)
    {
        XElement root = XDocument.Parse(xaml).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        Dictionary<string, XElement> Keyed(string kind) => root.Descendants().Where(e => e.Name.LocalName == kind && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        Dictionary<string, XElement> templates = Keyed("DataTemplate"), styles = Keyed("Style");
        var missing = new List<string>();
        var seen = new HashSet<string>();
        var walked = new HashSet<string>();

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
        string Attr(XElement e, string attr) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == attr)?.Value;

        void Template(string key, XElement inline, Type type, string where)
        {
            XElement template = key.Length > 0 && templates.TryGetValue(key, out XElement found) ? found : inline;
            if (template == null || type == null)
                return;
            string id = key.Length > 0 ? key : where;
            if (!walked.Add($"{id}:{type.Name}"))
                return;
            foreach (XElement child in template.Elements())
                Walk(child, type, $"{where}[{type.Name}]");
        }

        void Styled(string key, Type context, string where)
        {
            for (int guard = 0; key.Length > 0 && styles.TryGetValue(key, out XElement style) && guard < 4; guard++)
            {
                foreach (XElement trigger in style.Descendants().Where(d => d.Name.LocalName == "DataTrigger"))
                    Resolve(context, PathOf(Attr(trigger, "Binding")), $"{where} {key}");
                key = StaticKey(Attr(style, "BasedOn"));
            }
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
            Type content = null, items = null;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                {
                    if (attribute.Name.LocalName == "Content")
                        content = context;
                    continue;
                }
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "Content")
                    content = type;
                if (attribute.Name.LocalName == "ItemsSource")
                    items = ItemOf(type);
            }
            if (items != null)
                Template(StaticKey(Attr(e, "ItemTemplate")), e.Elements().FirstOrDefault(c => c.Name.LocalName.EndsWith(".ItemTemplate"))?.Elements().FirstOrDefault(), items, $"{where}/{local}");
            if (content != null)
                Template(StaticKey(Attr(e, "ContentTemplate")), null, content, $"{where}/{local}");
            Styled(StaticKey(Attr(e, "Style")), context, $"{where}/{local}");
            foreach (XElement child in e.Elements())
                if (!child.Name.LocalName.EndsWith(".ItemTemplate"))
                    Walk(child, context, where);
        }

        Walk(root, model, name);
        Assert.True(missing.Count == 0, $"{name}: bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string one in bound)
            Assert.True(seen.Contains(one), $"{name}: (read against its type: {one})");
        foreach (string key in templated)
            Assert.True(walked.Any(w => w.StartsWith(key + ":")), $"{name}: (the template read: {key}; {string.Join(", ", walked)})");
    }

    public static void EveryBindingExists()
    {
        BindingsOf(View(), typeof(DeploymentViewModel), "DeploymentScene.xaml",
                   new[] { "DeploymentViewModel.NoGroupVisibility", "DeploymentViewModel.WindowTitle", "DeploymentViewModel.OurFlag", "DeploymentViewModel.Subtitle", "DeploymentViewModel.Intro", "DeploymentViewModel.EnemyHint", "DeploymentViewModel.Help",
                       "DeploymentViewModel.AirfieldsHint", "DeploymentViewModel.Ashore", "DeploymentViewModel.Message", "DeploymentViewModel.OutsideCommand", "DeploymentViewModel.LeaveTip", "DeploymentViewModel.AvoidTip",
                       "DeploymentViewModel.Commanders", "DeploymentViewModel.BriefingTab.Visibility", "DeploymentViewModel.DeployTab.Visibility", "DeploymentViewModel.DeployCommand", "DeployGroup.Disposition", "DeployGroup.Line", "DeployGroup.Age", "DeployGroup.UnknownVisibility", "DeployGroup.Selected",
                       "DeployGroup.ReferenceCommand", "AirfieldRow.SelectedCount", "AirfieldRow.SelectedLoadout", "AirfieldRow.Arming", "AirfieldRow.ArmingTip", "AirfieldRow.ArmingNone", "AirfieldRow.LessCommand", "AirfieldRow.CanMore",
                       "AirfieldRow.Selected", "Kpi.Warn", "SwitchChoice.On", "PanelTab.On",
                       // ((1.0.4 contact rings) The two sections, the tick, the greyed Avoid.)
                       "DeploymentViewModel.FightNote", "DeploymentViewModel.FightHint", "DeploymentViewModel.CanJoinNote", "DeploymentViewModel.CanJoinHint", "DeploymentViewModel.FightGroups",
                       "DeploymentViewModel.JoinGroups", "DeploymentViewModel.RingedVisibility", "DeploymentViewModel.ClassicVisibility", "DeploymentViewModel.NoJoinVisibility", "DeploymentViewModel.AvoidEnabled",
                       "DeployGroup.Ticked" },
                   new[] { "KpiBox", "TabHeader", "TabRow", "OurRow", "OurRowBody", "JoinRow", "EnemyRow", "AirRow", "AirRowBody", "JoinAirRow", "Picture", "SegmentItem" });
        BindingsOf(Xaml("StepStrip.xaml"), typeof(BattleSteps), "StepStrip.xaml",
                   new[] { "BattleSteps.Line", "BattleSteps.Visibility", "BattleSteps.HeldVisibility", "BattleStep.State", "BattleStep.Number", "BattleStep.TickVisibility", "BattleStep.NextVisibility" }, new[] { "Step" });
        string ui = Path.Combine(Repo, "src", "UI");
        Assert.True(!File.ReadAllText(Path.Combine(ui, "Contact", "DeploymentViewModel.cs")).Contains("Color.FromArgb") && !File.ReadAllText(Path.Combine(ui, "Kit", "BattleSteps.cs")).Contains("Color.FromArgb"), "no colour of its own");
        foreach (string file in new[] { Path.Combine(ui, "Contact", "DeploymentScene.xaml"), Path.Combine(ui, "Kit", "StepStrip.xaml") })
            Assert.True(!Regex.IsMatch(File.ReadAllText(file), "=\"#[0-9A-Fa-f]{6,8}\""), $"{Path.GetFileName(file)}: the shared brushes");
    }
}
