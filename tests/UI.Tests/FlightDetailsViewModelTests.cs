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
using DynamicCampaignMod.UI.BottomBar;
using DynamicCampaignMod.UI.Details;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// The flight panel's real view model over the real East Asia 1985 campaign: opened, refreshed with the clock
// running, every state and button through its command, Land at opened and closed and sent, a carrier's row, Career's read-only view, the orders off, the flight gone while open, closed
// and reopened, idle ticks making nothing, nothing logged; the window laid out by the game's Noesis in each state; every binding a public member of its model.
internal static class FlightDetailsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => _image;
        public ImageSource Flag(string nation) => _image;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private sealed class Orders : IBarOrders
    {
        private readonly CampaignSim _sim;
        public Orders(CampaignSim sim) => _sim = sim;
        public bool OrdersAllowed { get; set; } = true;
        public bool CanTakeMission(Mover mover) => OrdersAllowed && Career.Commands(_sim.State, mover) && mover is Flight f && !f.Returning && f.Airlift == null && !f.Unarmed;
        // (As Map/OrdersMenu.CanBeRefuelled: one of our tankers in the air can take the order.)
        public bool CanBeRefuelled(Flight flight) => OrdersAllowed && Career.Commands(_sim.State, flight) && _sim.State.Flights.Contains(flight) && flight.Airlift == null
                                                     && !Tankers.IsTanker(_sim.State.Definition, flight.UnitIni) && !Airlift.IsTransport(_sim.State.Definition, flight.UnitIni)
                                                     && _sim.State.Flights.Any(f => f.SideId == flight.SideId && Tankers.IsTanker(_sim.State.Definition, f.UnitIni) && CanTakeMission(f));
        public string RulesText(Rules rules) => rules.ToString();
        public Mover PickMover => null;
        public string PickHint => null;
        public int PickVersion => 0;
    }

    // The panel, and what its buttons asked of the campaign screen.
    private sealed class Hooks
    {
        public readonly Orders Orders;
        // (The screen's own rules for Follow.)
        public readonly MapFollow Map;
        public Flight Missioned, Shown;
        public FlightDetailsViewModel Model;
        public double MaxHeight = 900;
        public Hooks(CampaignSim sim, Flight flight, CampaignLink link = null)
        {
            Orders = new Orders(sim);
            Map = new MapFollow(sim.State);
            Model = new FlightDetailsViewModel(sim, flight, new Pictures(), Orders, () => MaxHeight, f => Missioned = f, f => Shown = f, Map.Following, f => Map.Start(f), () => link);
        }
        public Flight Followed => Map.Followed as Flight;
    }

    private static string Line(FlightDetailsViewModel model, string key) => model.Lines.SingleOrDefault(l => l.Key == key)?.Value;

    // The docked window as the screen has it (WindowService needs the game): the model shown, or none.
    private sealed class DockedWindow
    {
        public ViewModel Model;
        public int Opened;
    }

    // A task force's panel as the docked window sees it (its view model needs the game).
    private sealed class GroupPanel : ViewModel, IDetailsPanel
    {
        private readonly CampaignState _state;
        private readonly TaskForce _group;
        public GroupPanel(CampaignState state, TaskForce group) { _state = state; _group = group; }
        public Mover Unit => _group;
        public bool Gone => !_state.TaskForces.Contains(_group);
        public override void Refresh() { }
    }

    private static DetailsDoor Door(CampaignSim sim, DockedWindow window, Func<bool> refused = null) =>
        new DetailsDoor(sim.State, () => window.Model, refused ?? (() => false),
            group => { window.Model = new GroupPanel(sim.State, group); window.Opened++; },
            flight => { window.Model = new Hooks(sim, flight).Model; window.Opened++; },
            () => window.Model = null);

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(bool career = false)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        foreach (var ai in sim.State.AiSides.Values)
            ai.NextPlan = DateTime.MaxValue;
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            Promotions.Tick(sim.State, sim.Catalog);
        }
        return sim;
    }

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(2);
            sim.Advance(next < until ? next : until);
        }
    }

    private static void Ticks(FlightDetailsViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static Flight Launched(CampaignSim sim, string name = "Viper 1")
    {
        CampaignState state = sim.State;
        Squadron field = state.Squadrons.First(s => s.SideId == state.PlayerSideId && s.AirliftOf == null && s.DetachedFromHullId == 0 && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2
                                                    && sim.Catalog.Aircraft(s.Airframes[0].UnitIni).Loadouts.Any(l => l.Weapons.Values.Any(v => v > 0)) && !Tankers.IsTanker(state.Definition, s.Airframes[0].UnitIni));
        string type = field.Airframes.First(a => a.Status == AirframeStatus.Ready).UnitIni;
        LoadoutSpec loadout = sim.Catalog.Aircraft(type).Loadouts.First(l => l.Weapons.Values.Any(v => v > 0));
        PendingFlight pending = sim.Air.Prepare(field, type, loadout.Name, 2, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed: {refused}");
        for (int guard = 0; guard < 40 && state.Flights.All(f => f.Name != name); guard++)
        {
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.Advance(state.Now.AddMinutes(4));
        }
        return state.Flights.Single(f => f.Name == name);
    }

    private static (TaskForce Group, Hull First, Hull Second) TwoCarriers(CampaignSim sim)
    {
        CampaignState state = sim.State;
        var groups = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && sim.Deck.Carriers(t).Count > 0).OrderBy(t => t.Id).ToList();
        Assert.True(groups.Count >= 2, $"(two carrier groups: {groups.Count})");
        TaskForce group = groups[0];
        Hull second = sim.Deck.Carriers(groups[1])[0];
        groups[1].Ships.Remove(second);
        group.Ships.Add(second);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (group, sim.Deck.Carriers(group)[0], second);
    }

    private static Flight DeckFlight(CampaignSim sim, Hull hull, string type, string name = "Tomcat 1")
    {
        LoadoutSpec loadout = CarrierAir.Loadouts(sim.Catalog, type, sim.Catalog.Ship(hull.UnitIni)).First();
        PendingFlight pending = sim.Deck.Prepare(hull, type, loadout.Name, 2, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed: {refused}");
        for (int guard = 0; guard < 40 && sim.State.Flights.All(f => f.Name != name); guard++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(4));
        }
        return sim.State.Flights.Single(f => f.Name == name);
    }

    private static string DeckType(CampaignSim sim, Hull hull) => sim.Deck.Wing(hull).First(t => t.Flies && t.Launchable >= 2).Type;

    private static void Press(System.Windows.Input.ICommand command) => command.Execute(null);

    public static void ThePanelRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Ticks(model, 2);
        string display = sim.Catalog.Aircraft(flight.UnitIni).DisplayName;
        Assert.True(model.Name == flight.Name && model.Count == $"2 × {display}" && model.Icon != null, $"{model.Name}, {model.Count}");
        Assert.True(model.BodyVisibility == Visibility.Visible && model.GoneVisibility == Visibility.Collapsed && model.StatusVisibility == Visibility.Visible && model.ListVisibility == Visibility.Collapsed, "the status shown");
        Assert.True(model.MissionVisibility == Visibility.Visible && model.MissionEnabled && model.RtbVisibility == Visibility.Visible && model.RtbEnabled && model.LandAtVisibility == Visibility.Visible && model.LandAtEnabled, "its buttons");
        Assert.True(model.OutsideVisibility == Visibility.Collapsed, "ours: no amber line");
        Assert.True(new[] { "status", "mission", "loadout", "from", "speed" }.All(k => model.Lines.Any(l => l.Key == k && l.Value.Length > 0)), string.Join(" | ", model.Lines.Select(l => l.Key)));
        Assert.True(model.Weapons.Count > 0 && model.WeaponsNote == "of what it took off with" && model.WeaponsLineVisibility == Visibility.Collapsed, $"its weapons: {model.Weapons.Count}");
        Assert.True(model.FuelLeft == $"Fuel {100 * flight.FuelNm / flight.MaxFuelNm:0} % · {flight.FuelNm:N0} nm", model.FuelLeft);
        Assert.True(model.BingoLead.StartsWith("Bingo in about ") && model.NowLead == "" && model.PlainLead == "" && model.TickVisibility == Visibility.Visible, $"{model.BingoLead}|{model.PlainLead}");

        // An idle tick makes nothing.
        int builds = model.Rebuilds;
        Ticks(model, 10);
        Assert.True(model.Rebuilds == builds, $"idle: {model.Rebuilds - builds} rebuilds");

        // The clock on.
        string fuel = model.FuelLeft;
        Run(sim, 30);
        Ticks(model, 1);
        Assert.True(model.Rebuilds > builds && model.FuelLeft != fuel, $"live: {model.FuelLeft}");

        // Each button.
        Press(model.ShowCommand);
        Assert.True(hooks.Shown == flight, "Show");
        Press(model.FollowCommand);
        Assert.True(hooks.Followed == flight && model.FollowText == "Stop following", $"Follow: {model.FollowText}");
        Press(model.FollowCommand);
        Assert.True(hooks.Followed == null && model.FollowText == "Follow", $"Stop following: {model.FollowText}");
        Press(model.MissionCommand);
        Assert.True(hooks.Missioned == flight, "MISSION");
        Press(model.RtbCommand);
        Assert.True(flight.Returning, "RTB");
        Assert.True(model.RtbVisibility == Visibility.Collapsed && model.LandAtVisibility == Visibility.Visible && model.PlainLead.StartsWith("Lands about ") && model.BingoLead == "" && model.TickVisibility == Visibility.Collapsed,
                    $"going home: {model.PlainLead}");
        Assert.True(!model.MissionEnabled && model.MissionTip.Contains("returning"), $"MISSION greyed: {model.MissionTip}");
        NothingLogged("the live panel");
    }

    public static void LandAtOpensSendsAndCloses()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        BaseDefinition near = sim.State.Definition.bases.First(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == flight.SideId && b.id != sim.State.Squadron(flight.SquadronId).BaseId);
        flight.Position = GeoPoint.Offset(sim.State.Position(near), 0, 50);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Ticks(model, 1);

        Press(model.LandAtCommand);
        Assert.True(model.LandAtLit && model.StatusVisibility == Visibility.Collapsed && model.ListVisibility == Visibility.Visible, "the list in the status's place");
        Assert.True(model.BingoLead.Length + model.NowLead.Length > 0 && model.FuelRest == "" && model.FuelUnderVisibility == Visibility.Collapsed, "the fuel stays, its words make way");
        Assert.True(model.ListHead.StartsWith("Land at · 2 × ") && model.LandRows.Count > 0 && !model.LandEnabled && model.Footer == "", $"{model.ListHead}, {model.LandRows.Count} rows");
        Assert.True(model.LandRows.Where(r => r.Reaches).All(r => r.Arrives.EndsWith("Z") && r.Opacity == 1) && model.LandRows.Where(r => !r.Reaches).All(r => r.Arrives == "—" && r.Opacity == 0.5), "greyed rows");

        // (A field's room before its stocks; a carrier's stays in There. A field it won't fit: amber, said once picked, LAND AT stays lit.)
        CampaignState limits = sim.State;
        Assert.True(model.LandRows.Where(r => limits.Base(r.Key) != null).All(r => r.Room.Length > 0 && r.RoomVisibility == Visibility.Visible) && model.RoomWarningVisibility == Visibility.Collapsed, "the room");
        LandAtRow tight = model.LandRows.First(r => r.Reaches && limits.Base(r.Key) != null);
        BaseDefinition tightField = limits.Base(tight.Key);
        int fieldLimit = FieldLimits.Of(tightField, sim.Catalog);
        var filler = new Squadron { Id = limits.NextId(), Name = "Filler", SideId = limits.PlayerSideId, BaseId = tightField.id };
        for (int i = FieldLimits.Count(FieldLimits.Based(limits, limits.PlayerSideId, flight), tightField.id); i < fieldLimit; i++)
            filler.Airframes.Add(new Airframe { Id = limits.NextId(), UnitIni = flight.UnitIni, Status = AirframeStatus.Ready });
        limits.Squadrons.Add(filler);
        Run(sim, 2);
        Ticks(model, 1);
        Assert.True(tight.Room == "full" && tight.RoomShort && tight.Reaches, $"{tight.Room}, {tight.RoomShort}");
        Press(tight.Command);
        Ticks(model, 1);
        Assert.True(model.LandEnabled && model.RoomWarningVisibility == Visibility.Visible && model.RoomWarning == FieldLimits.WouldBeOver(tightField.name, fieldLimit + flight.Airframes.Count, fieldLimit), model.RoomWarning);
        limits.Squadrons.Remove(filler);
        Run(sim, 2);
        Ticks(model, 1);
        Assert.True(!tight.RoomShort && model.RoomWarningVisibility == Visibility.Collapsed, "room again: the warning goes");

        // Live: the same rows, kept.
        LandAtRow first = model.LandRows[0];
        Ticks(model, 3);
        Assert.True(model.LandRows[0] == first, "rows kept");

        // Back and in again.
        Press(model.BackCommand);
        Assert.True(!model.LandAtLit && model.StatusVisibility == Visibility.Visible && model.ListVisibility == Visibility.Collapsed && model.LandRows.Count == 0, "Back");
        Press(model.LandAtCommand);
        Press(model.LandAtCommand);
        Assert.True(!model.LandAtLit, "its button closes it too");
        Press(model.LandAtCommand);

        // One in reach picked, then sent.
        Squadron own = sim.State.Squadron(flight.SquadronId);
        LandAtRow row = model.LandRows.First(r => r.Reaches && r.Key != own.BaseId);
        Press(row.Command);
        LandAtRow chosen = model.LandRows.Single(r => r.Selected);
        Assert.True(chosen.Key == row.Key && model.LandEnabled && model.Footer == $"{flight.Name} → {row.Name}. It goes now and joins the field." && !model.FooterWarns, model.Footer);
        Press(model.LandCommand);
        Assert.True(!model.LandAtLit && model.StatusVisibility == Visibility.Visible, "sent: the list shut");
        BaseDefinition field = sim.State.Base(row.Key);
        Assert.True(flight.Route.Count == 1 && GeoPoint.DistanceNm(flight.Route[0].Point, sim.State.Position(field)) < 0.1 && !flight.Returning, "on its way");
        Assert.True(model.PlainLead.StartsWith($"Fuel enough to land at {field.name}"), model.PlainLead);
        NothingLogged("Land at");
    }

    // Project a live flight first and leave the panel redraw to each test.
    internal sealed class SharedFlight
    {
        internal readonly CampaignSim Host = NewSim(), Guest = NewSim();
        internal readonly Flight Live, Copy;
        internal readonly BaseDefinition Near;
        internal readonly CampaignLink Link;
        internal readonly List<MapRequest> Sent = new();
        private readonly GuestProjection _projection = new();

        internal SharedFlight()
        {
            Live = Launched(Host);
            Host.State.PendingEngagement = null;
            Near = Host.State.Definition.bases.First(b => b.kind == BaseKind.AirBase &&
                Host.State.OwnerOf(b.id) == Live.SideId && b.id != Host.State.Squadron(Live.SquadronId).BaseId);
            Live.Position = GeoPoint.Offset(Host.State.Position(Near), 0, 50);
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            Link = new CampaignLink(Host, () => 0);
            Guest.GuestView = true;
            Guest.RemoteSeat = new MapClient(() => 0);
            Guest.SubmitOrder = Sent.Add;
            Present();
            Copy = (Flight)Guest.State.Mover(Live.Id);
        }

        internal void Present()
        {
            var seat = Guest.RemoteSeat;
            Assert.True(seat.Receive(Link.Capture("Map", true, 0), true), "shared flight");
            _projection.Apply(Guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }
    }

    public static void MultiplayerDetailsRtbCannotCancelANewerPatrol()
    {
        var pair = new SharedFlight();
        var owner = new Hooks(pair.Host, pair.Live, pair.Link).Model;
        var client = new Hooks(pair.Guest, pair.Copy).Model;
        owner.Refresh();
        client.Refresh();
        var local = owner.RtbCommand;
        var remote = client.RtbCommand;
        var at = GeoPoint.Offset(pair.Live.Position, 90, 20);
        Assert.True(pair.Host.Missions.Search(pair.Live, at) == null, "new patrol on the host");
        pair.Present();

        // The map arrives before the panel, then an old command survives the redraw.
        Press(local);
        Press(remote);
        Assert.True(owner.Message.Contains("orders changed") && client.Message.Contains("orders changed") &&
            owner.RtbCommand != local && client.RtbCommand != remote, "both panels require a fresh RTB");
        Press(local);
        Press(remote);
        Assert.True(pair.Sent.Count == 0 && pair.Live.Mission?.Kind == MissionKind.Search &&
            pair.Copy.Mission?.Kind == MissionKind.Search, "neither stale button ended the patrol");

        var reviewed = client.RtbCommand;
        pair.Live.Position = GeoPoint.Offset(pair.Live.Position, 90, 1);
        pair.Present();
        client.Refresh();
        Assert.True(client.RtbCommand == reviewed, "ordinary movement keeps the button");
        Press(reviewed);
        var request = pair.Sent.Single();
        Assert.True(request.Action == "rtb" && !pair.Copy.Returning && pair.Link.Handle(request, "Map").Error == null,
            "a fresh guest RTB reaches the host");
        pair.Present();
        Assert.True(pair.Live.Returning && pair.Copy.Returning, "both maps show RTB");
        NothingLogged("shared RTB");
    }

    public static void MultiplayerLandingRequiresANewPickAfterReturnOrders()
    {
        var pair = new SharedFlight();
        var host = pair.Host;
        var flight = pair.Live;
        var copy = pair.Copy;
        var near = pair.Near;
        var owner = new Hooks(host, flight, pair.Link).Model;
        var client = new Hooks(pair.Guest, copy).Model;
        void Pick(FlightDetailsViewModel panel)
        {
            Press(panel.LandRows.Single(row => row.Key == near.id && row.Reaches).Command);
            Assert.True(panel.LandEnabled, "reachable destination selected");
        }
        foreach (var panel in new[] { owner, client })
        {
            panel.Refresh();
            Press(panel.LandAtCommand);
            Pick(panel);
        }
        host.Orders.ReturnToBase(flight);
        pair.Present();
        foreach (var panel in new[] { owner, client })
        {
            panel.Refresh();
            Press(panel.LandCommand);
            Assert.True(panel.LandAtLit && !panel.LandEnabled && panel.Message.Contains("orders changed") &&
                pair.Sent.Count == 0 && flight.Returning && copy.Returning, "stale choice cannot override RTB");
        }
        Pick(client);
        flight.Position = GeoPoint.Offset(flight.Position, 90, 1);
        pair.Present();
        Press(client.LandCommand);
        var sent = pair.Sent.Single();
        Assert.True(sent.Action == "land" && sent.Type == near.id && pair.Link.Handle(sent, "Map").Error == null,
            "ordinary movement permits the reviewed destination");
        pair.Present();
        Assert.True(!flight.Returning && !copy.Returning && copy.Route.Single().Point.Equals(host.State.Position(near)),
            "fresh landing order on both maps");
        NothingLogged("shared landing");
    }

    public static void NothingInReachSaysOnlyRtbIsLeft()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        flight.FuelNm = AirOperations.ReserveNm(flight) * 0.5;
        Press(model.LandAtCommand);
        Assert.True(model.LandRows.Count > 0 && model.LandRows.All(r => !r.Reaches) && model.LandRows.Any(r => r.Way == FlightDetails.BeyondFuel) && model.Footer == "Nothing in reach: only RTB is left." && !model.LandEnabled, model.Footer);
        // Picked while in reach, gone out of it: nothing chosen any more.
        flight.FuelNm = flight.MaxFuelNm;
        Ticks(model, 1);
        LandAtRow row = model.LandRows.First(r => r.Reaches);
        Press(row.Command);
        Assert.True(model.LandEnabled, "picked");
        flight.FuelNm = 1;
        Ticks(model, 1);
        Assert.True(!model.LandEnabled && model.LandRows.All(r => !r.Selected), "gone out of reach");
        NothingLogged("nothing in reach");
    }

    public static void ACarrierRowIsHersFromTheOrder()
    {
        CampaignSim sim = NewSim();
        var (group, first, second) = TwoCarriers(sim);
        string type = sim.Deck.Wing(first).Select(t => t.Type).First(t => sim.Deck.Carries(second, t) && sim.Deck.Launchable(first, t) >= 2 && CarrierAir.Eligible(sim.Catalog, t));
        Flight flight = DeckFlight(sim, first, type);
        CarrierWings.Take(sim.Catalog.Ship(second.UnitIni), second, type, 2);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Press(model.LandAtCommand);
        Assert.True(!model.LandRows.Any(r => r.Key == Rebases.CarrierKey(first)), "not its own carrier");
        LandAtRow row = model.LandRows.Single(r => r.Key == Rebases.CarrierKey(second));
        Assert.True(row.Reaches && row.Way == Rebases.SteerForHer && row.There.StartsWith("room "), $"{row.Way}, {row.There}");
        Press(row.Command);
        Assert.True(model.FooterWarns && model.Footer.Contains("can't be undone"), model.Footer);
        Press(model.LandCommand);
        Assert.True(flight.CarrierHullId == second.Id && flight.Unarmed, "hers");
        Assert.True(model.WeaponsLine != null && model.Weapons.Count == 0, "unarmed: the one line");
        NothingLogged("aboard");
    }

    public static void TheOtherStates()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;

        // Bingo now.
        BaseDefinition home = sim.State.Base(sim.State.Squadron(flight.SquadronId).BaseId);
        flight.Position = GeoPoint.Offset(sim.State.Position(home), 90, flight.MaxFuelNm * 0.6);
        flight.FuelNm = flight.MaxFuelNm * 0.5;
        Ticks(model, 1);
        Assert.True(model.NowLead == "Bingo now" && model.FuelRest == " · turning home" && model.TickVisibility == Visibility.Visible && model.BingoLead == "", $"{model.NowLead}{model.FuelRest}");

        // On station, a course onto a field.
        flight.Position = sim.State.Position(home);
        flight.FuelNm = flight.MaxFuelNm;
        Ticks(model, 1);
        Assert.True(model.FuelRest == " · on station", model.FuelRest);
        BaseDefinition other = sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == flight.SideId && b != home).OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), flight.Position)).First();
        Assert.True(sim.Orders.SetCourse(flight, sim.State.Position(other), append: false) == null, "a course");
        Ticks(model, 1);
        Assert.True(model.PlainLead.StartsWith($"Fuel enough to land at {other.name}") && model.TickVisibility == Visibility.Collapsed && model.Lines.Any(l => l.Key == "eta" && l.Label == "Arrives"), model.PlainLead);

        // Turned to meet a tanker, then flying to one.
        Flight tanker = Launched(sim, "Shell 1");
        flight.MeetingTankerId = tanker.Id;
        Ticks(model, 1);
        Assert.True(Line(model, "status") == "Turning to meet Shell 1", Line(model, "status"));
        flight.MeetingTankerId = 0;
        flight.BingoTankerId = tanker.Id;
        flight.Route.Clear();
        flight.Route.Add(new RoutePoint { Point = tanker.Position, IsWaypoint = true });
        Ticks(model, 1);
        Assert.True(model.PlainLead == "Flying to Shell 1 to tank", model.PlainLead);
        flight.BingoTankerId = 0;

        // A rebase: unarmed, no figure, its one line.
        flight.Unarmed = true;
        flight.Rebase = new RebaseOrder { ToId = other.id };
        flight.Route.Clear();
        flight.Route.Add(new RoutePoint { Point = sim.State.Position(other), IsWaypoint = true });
        Ticks(model, 1);
        Assert.True(model.PlainLead.StartsWith(other.name) && model.TickVisibility == Visibility.Collapsed, model.PlainLead);
        Assert.True(model.Weapons.Count == 0 && model.WeaponsLine == "Unarmed: it sees nothing and is never met until it lands." && model.WeaponsNote == "", model.WeaponsLine);
        Assert.True(!model.MissionEnabled && model.MissionTip.Contains("unarmed"), model.MissionTip);
        NothingLogged("the states");
    }

    // Launched with no orders it holds off her, following her.
    public static void HoldingOffHerSaysSo()
    {
        CampaignSim sim = NewSim();
        var (group, first, _) = TwoCarriers(sim);
        Flight flight = DeckFlight(sim, first, DeckType(sim, first));
        Assert.True(flight.HoldsOverCarrier && flight.Mission == null, "(holding off her)");
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Ticks(model, 1);
        Assert.True(Line(model, "status") == $"Holding off {first.Name}, following her, for orders" && model.FuelRest == " · on station" && Line(model, "from") == first.Name, $"{Line(model, "status")} | {model.FuelRest}");
        NothingLogged("holding off her");
    }

    public static void AirliftTransportsHaveNoLandAt()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        flight.Airlift = new AirliftLoad();
        Ticks(hooks.Model, 1);
        Assert.True(hooks.Model.LandAtVisibility == Visibility.Collapsed, "no Land at for an airlift");
        flight.Airlift = null;
        flight.DetachedFromHullId = 501;
        Ticks(hooks.Model, 1);
        Assert.True(hooks.Model.LandAtVisibility == Visibility.Collapsed, "nor a detachment ashore");
    }

    // Orders off over a contact's screen, a split or a fast-forward: greyed, the reason said; RTB not given though his command's.
    public static void WithTheOrdersOffItsButtonsAreGreyed()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Press(model.LandAtCommand);
        hooks.Orders.OrdersAllowed = false;
        Ticks(model, 1);
        Assert.True(!model.MissionEnabled && !model.RtbEnabled && !model.LandAtEnabled && model.RtbTip.StartsWith("No orders now") && model.LandAtTip.StartsWith("No orders now"), model.RtbTip);
        Assert.True(!model.LandAtLit, "its list shut");
        Press(model.RtbCommand);
        Press(model.LandAtCommand);
        Press(model.MissionCommand);
        Assert.True(!flight.Returning && hooks.Missioned == null && !model.LandAtLit, "pressed anyway: nothing");
        NothingLogged("orders off");
    }

    // In Career one outside his command: read-only, Show and Follow, the amber line.
    public static void OutsideHisCommandItIsReadOnly()
    {
        CampaignSim sim = NewSim(career: true);
        Flight flight = Launched(sim);
        Assert.True(!Career.Commands(sim.State, flight), "(outside his post)");
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Ticks(model, 1);
        Assert.True(model.MissionVisibility == Visibility.Collapsed && model.RtbVisibility == Visibility.Collapsed && model.LandAtVisibility == Visibility.Collapsed, "no orders");
        Assert.True(model.OutsideVisibility == Visibility.Visible && model.Outside == "Outside your command: you can look, not order", model.Outside);
        Assert.True(model.Header.StartsWith("Flies for ") && model.Header.Contains(" · "), model.Header);
        Press(model.ShowCommand);
        Press(model.FollowCommand);
        Assert.True(hooks.Shown == flight && hooks.Followed == flight, "Show and Follow");
        Press(model.RtbCommand);
        Press(model.LandCommand);
        Assert.True(!flight.Returning, "an order pressed anyway: nothing");
        NothingLogged("outside");
    }

    public static void AFlightGoneWhileOpenSaysSo()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Press(model.LandAtCommand);
        Press(model.LandRows.First(r => r.Reaches).Command);
        sim.State.Flights.Remove(flight);
        Ticks(model, 3);
        Assert.True(model.Gone && model.GoneVisibility == Visibility.Visible && model.BodyVisibility == Visibility.Collapsed && model.ListVisibility == Visibility.Collapsed && model.StatusVisibility == Visibility.Collapsed, "gone");
        Press(model.ShowCommand);
        Press(model.FollowCommand);
        Press(model.MissionCommand);
        Press(model.RtbCommand);
        Press(model.LandCommand);
        Press(model.BackCommand);
        Assert.True(hooks.Shown == null && hooks.Followed == null && hooks.Missioned == null, "nothing asked for it");
        NothingLogged("gone");
    }

    // The docked window through the screen's own rules (DetailsDoor): closed by DETAILS and opened again it starts afresh, its list shut.
    public static void ClosedAndReopenedItStartsAfresh()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var window = new DockedWindow();
        DetailsDoor door = Door(sim, window);
        door.Set(flight, true);
        var first = (FlightDetailsViewModel)window.Model;
        Ticks(first, 1);
        Press(first.LandAtCommand);
        Press(first.LandRows.First(r => r.Reaches).Command);
        Assert.True(first.LandAtLit && first.LandEnabled, "(its list open, one picked)");
        door.Set(flight, false);
        Assert.True(window.Model == null && !door.IsOpenFor(flight), "closed");
        door.Set(flight, true);
        var again = (FlightDetailsViewModel)window.Model;
        Ticks(again, 2);
        Assert.True(again != first && window.Opened == 2 && door.IsOpenFor(flight), "a new panel for it");
        Assert.True(!again.LandAtLit && again.StatusVisibility == Visibility.Visible && again.LandRows.Count == 0 && !again.LandEnabled, "reopened on its status");
        NothingLogged("reopened");
    }

    // The window's two kinds in turn, what opens and what does not, and the panel closing with its unit.
    public static void TheDockedWindowSwapsAndClosesWithItsUnit()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == sim.State.PlayerSideId && t.Convoy == null);
        var window = new DockedWindow();
        bool report = false;
        DetailsDoor door = Door(sim, window, () => report);

        door.Set(group, true);
        Assert.True(door.Unit == group && door.IsOpenFor(group) && !door.IsOpenFor(flight), "a task force's");
        door.Set(flight, true);
        Assert.True(door.Unit == flight && !door.IsOpenFor(group) && door.IsOpenFor(flight) && window.Model is FlightDetailsViewModel, "swapped for a flight's");
        door.Set(group, true);
        Assert.True(door.Unit == group && window.Model is GroupPanel, "and back");

        report = true;
        door.Set(flight, true);
        Assert.True(door.Unit == group, "not over an unread report");
        report = false;
        var enemy = new Flight { Id = sim.State.NextId(), Name = "Bandit", SideId = "red", UnitIni = flight.UnitIni, LoadoutName = flight.LoadoutName };
        sim.State.Flights.Add(enemy);
        door.OpenFlight(enemy);
        Assert.True(door.Unit == group, "not the enemy's");
        sim.State.Flights.Remove(enemy);
        door.OpenFlight(enemy);
        Assert.True(door.Unit == group, "not one gone");

        Assert.True(!door.CloseIfGone() && window.Model != null, "its unit there: stays");
        door.Set(flight, true);
        sim.State.Flights.Remove(flight);
        var panel = (FlightDetailsViewModel)window.Model;
        Ticks(panel, 1);
        Assert.True(panel.GoneVisibility == Visibility.Visible, "refreshed first: it says so");
        Assert.True(door.CloseIfGone() && window.Model == null && door.Unit == null, "the flight gone: closed");
        Assert.True(!door.CloseIfGone(), "nothing open");
        door.Set(group, true);
        sim.State.TaskForces.Remove(group);
        Assert.True(door.CloseIfGone() && window.Model == null, "a task force sunk: closed");
        NothingLogged("the docked window");
    }

    // ((The menu opens for every unit of ours) The right-click menu's Details… (OrdersMenu.CanLook: any task force or
    // flight of ours) asks the screen's own DetailsDoor.Set, as the bottom bar's DETAILS does: it shows a unit with no order to take as well, in Career
    // one outside his command (a flight read-only, its line saying so), the same flight going home with no tanker, unarmed, and a group in port or a
    // convoy of ours. (The menu itself needs the game: RightClickOwnMenuTests pins it.)
    public static void DetailsShowsAUnitOfOursWithNoOrderToTake()
    {
        CampaignSim sim = NewSim(career: true);
        CampaignState state = sim.State;
        Flight flight = Launched(sim);
        Assert.True(!Career.Commands(state, flight), "(outside his post)");
        var window = new DockedWindow();
        DetailsDoor door = Door(sim, window);
        door.Set(flight, true);
        Assert.True(door.IsOpenFor(flight) && window.Model is FlightDetailsViewModel, "outside his command: shown");
        Ticks((FlightDetailsViewModel)window.Model, 1);
        Assert.True(((FlightDetailsViewModel)window.Model).OutsideVisibility == Visibility.Visible, "read-only, its line saying so");
        door.Set(flight, false);
        flight.Returning = true;
        flight.Unarmed = true;
        door.Set(flight, true);
        Assert.True(door.IsOpenFor(flight), "going home, unarmed, no tanker in the air: shown");
        TaskForce idle = state.TaskForces.First(t => state.IsPlayerSide(t.SideId) && (t.Convoy != null || !t.AtSea));
        door.Set(idle, true);
        Assert.True(door.IsOpenFor(idle) && window.Model is GroupPanel, $"{idle.Name} ({(idle.Convoy != null ? "a convoy" : "in port")}): shown");
        NothingLogged("Details… for a unit with no order");
    }

    // Follow stops when it lands, through the screen's own rules; the button says so.
    public static void FollowStopsWhenItLands()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Press(model.FollowCommand);
        Assert.True(hooks.Map.Where(out GeoPoint at) && GeoPoint.DistanceNm(at, flight.Position) < 0.01 && model.FollowText == "Stop following", model.FollowText);
        hooks.Map.SelectionChanged(true, flight);
        Ticks(model, 1);
        Assert.True(model.FollowText == "Stop following", "itself picked: still");
        sim.State.Flights.Remove(flight);
        Assert.True(!hooks.Map.Where(out _) && hooks.Followed == null, "landed: stopped");
        NothingLogged("follow");
    }

    // A flight going home takes no mission, but one of our tankers may still be sent to it: MISSION for that alone, greyed again with no tanker in the air.
    public static void GoingHomeItMayStillBeSentATanker()
    {
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        Squadron lift = sim.State.Squadrons.First(s => s.SideId == sim.State.PlayerSideId && s.Airframes.Any(a => Tankers.IsTanker(sim.State.Definition, a.UnitIni) && a.Status == AirframeStatus.Ready));
        string type = lift.Airframes.First(a => Tankers.IsTanker(sim.State.Definition, a.UnitIni)).UnitIni;
        Assert.True(sim.Air.Prepare(lift, type, sim.Catalog.Aircraft(type).Loadouts[0].Name, 1, "Shell 1", launchWhenReady: true, out string refused) != null, refused);
        for (int guard = 0; guard < 40 && sim.State.Flights.All(f => f.Name != "Shell 1"); guard++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(4));
        }
        Flight tanker = sim.State.Flights.Single(f => f.Name == "Shell 1");
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        sim.Orders.ReturnToBase(flight);
        Ticks(model, 1);
        Assert.True(model.MissionEnabled && model.MissionTip.StartsWith("MISSION: refuel from a tanker"), model.MissionTip);
        Press(model.MissionCommand);
        Assert.True(hooks.Missioned == flight, "its panel asked for");
        sim.State.Flights.Remove(tanker);
        Ticks(model, 1);
        Assert.True(!model.MissionEnabled && model.MissionTip.Contains("returning"), model.MissionTip);
        NothingLogged("a tanker sent");
    }

    // Re-routing her while paused moves the figures: what they hang on is in the signature; nothing else is rebuilt.
    public static void ReRoutingHerWhilePausedMovesTheFigures()
    {
        CampaignSim sim = NewSim();
        var (group, first, second) = TwoCarriers(sim);
        Flight flight = DeckFlight(sim, first, DeckType(sim, first));
        flight.HoldsOverCarrier = false;
        flight.Route.Clear();
        flight.Position = GeoPoint.Offset(group.Position, 180, 200);
        flight.FuelNm = flight.MaxFuelNm;
        group.Route.Clear();
        var hooks = new Hooks(sim, flight);
        FlightDetailsViewModel model = hooks.Model;
        Press(model.LandAtCommand);
        Ticks(model, 2);
        string lead = model.BingoLead, nm = model.LandRows.Single(r => r.Key == Rebases.CarrierKey(second)).Nm;
        int builds = model.Rebuilds;
        Ticks(model, 5);
        Assert.True(model.Rebuilds == builds, "idle: nothing made");
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(group.Position, 0, 2000), IsWaypoint = true });
        Ticks(model, 1);
        Assert.True(model.Rebuilds == builds + 1 && model.BingoLead != lead, $"the way home: {model.BingoLead} (was {lead})");
        Assert.True(model.LandRows.Single(r => r.Key == Rebases.CarrierKey(second)).Nm != nm, "the row to where it meets her");
        NothingLogged("paused");
    }

    // --- The window ----------------------------------------------------------------------------------------------------------------------

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string WindowXaml()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("FlightDetails.xaml"), Read);
    }

    private static void LayOut(Hooks hooks, string xaml, string what, bool list = false)
    {
        FlightDetailsViewModel model = hooks.Model;
        foreach (double height in new[] { 900.0, 420.0 })
        {
            hooks.MaxHeight = height - 20;
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize(620, (int)height);
            double time = 0;
            Ticks(model, 1);
            Layout.Settle(view, root, ref time);
            string where = $"{what} at {height:0}";
            Assert.True(Math.Abs(root.ActualWidth - 600) < 1, $"{where}: 600 wide, {root.ActualWidth}");
            Layout.Check(root, where);
            ScrollViewer body = Layout.Descendants(root).OfType<ScrollViewer>().Single(s => s.Name == "PanelBody");
            Assert.True(body.ActualHeight <= hooks.MaxHeight + 1, $"{where}: scrolls inside the window ({body.ActualHeight:0})");
            if (!list)
                continue;
            // The rows scroll in their own area, LAND AT in view with no scrolling of the panel.
            ScrollViewer rows = Layout.Descendants(root).OfType<ScrollViewer>().Single(s => s.Name == "LandScroll");
            Button land = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.LandCommand);
            Point top = land.TranslatePoint(new Point(0, 0), body);
            Assert.True(rows.ActualHeight <= model.ListMaxHeight + 1 && (height > 500 || rows.ScrollableHeight > 0), $"{where}: the rows {rows.ActualHeight:0} of {rows.ExtentHeight:0}, most {model.ListMaxHeight:0}");
            Assert.True(body.ScrollableHeight < 1 && top.Y >= 0 && top.Y + land.ActualHeight <= body.ActualHeight + 1, $"{where}: LAND AT at {top.Y:0} of {body.ActualHeight:0}, the panel scrolls {body.ScrollableHeight:0}");
            // A date on the arrival fits its column whole.
            List<TextBlock> arrivals = Layout.Descendants(rows).OfType<TextBlock>().Where(t => t.Text != null && Regex.IsMatch(t.Text, @"^\d+ \w+ \d\d:\d\dZ$")).ToList();
            Assert.True(arrivals.Count > 0, $"{where}: arrivals with a date");
            foreach (TextBlock arrival in arrivals)
                arrival.TextTrimming = TextTrimming.None;
            view.Update(time += 0.1);
            List<string> cut = arrivals.Where(t => t.DesiredSize.Width - t.Margin.Left - t.Margin.Right > t.ActualWidth + 0.5).Select(t => $"\"{t.Text}\" {t.DesiredSize.Width:0}>{t.ActualWidth:0}").ToList();
            Assert.True(cut.Count == 0, $"{where}: cut: {string.Join("; ", cut.Take(3))}");
        }
    }

    public static void TheWindowParsesAndLaysOut()
    {
        string xaml = WindowXaml();
        CampaignSim sim = NewSim();
        Flight flight = Launched(sim);
        var hooks = new Hooks(sim, flight);
        Ticks(hooks.Model, 1);
        LayOut(hooks, xaml, "its status");
        Press(hooks.Model.LandAtCommand);
        // (Near midnight: the rows' arrivals say their date; 50 nm off a field of ours, one in reach.)
        BaseDefinition near = sim.State.Definition.bases.First(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == flight.SideId && b.id != sim.State.Squadron(flight.SquadronId).BaseId);
        flight.Position = GeoPoint.Offset(sim.State.Position(near), 0, 50);
        sim.State.Now = sim.State.Now.Date.AddHours(23).AddMinutes(58);
        LayOut(hooks, xaml, "Land at", list: true);
        Press(hooks.Model.LandRows.First(r => r.Reaches).Command);
        LayOut(hooks, xaml, "Land at, one chosen", list: true);
        Press(hooks.Model.BackCommand);
        sim.Orders.ReturnToBase(flight);
        LayOut(hooks, xaml, "going home");
        flight.Returning = false;
        flight.Unarmed = true;
        LayOut(hooks, xaml, "unarmed");
        var career = NewSim(career: true);
        var outside = new Hooks(career, Launched(career));
        LayOut(outside, xaml, "outside his command");
        NothingLogged("the window laid out");
    }

    // Every {Binding a} of the view is a public property of the model it binds to, each row template against its items' type; its buttons not focusable, no fixed height on one but
    // Auto; its one ScrollViewer with no keyed style (a keyed ScrollViewer style with no template made pink bars once).
    public static void EveryBindingOfTheWindowExists()
    {
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(Repo, "src", "UI", "Details", "FlightDetails.xaml"))).Root;
        string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        var templates = view.Descendants().Where(e => e.Name.LocalName == "DataTemplate" && Attr(e, "Key") != null).ToDictionary(e => Attr(e, "Key"));
        var missing = new List<string>();
        int seen = 0;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]+)").Groups[1].Value;
        Type ItemOf(Type at, string list) => at.GetProperty(list, BindingFlags.Public | BindingFlags.Instance)?.PropertyType.GetGenericArguments().FirstOrDefault();

        void Walk(XElement e, Type at)
        {
            if (e.Name.LocalName == "Grid.Resources" || e.Name.LocalName == "DataTemplate" && Attr(e, "Key") != null)
                return;
            foreach (XAttribute attribute in e.Attributes())
            {
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                seen++;
                if (at.GetProperty(path, BindingFlags.Public | BindingFlags.Instance) == null)
                    missing.Add($"{e.Name.LocalName}.{attribute.Name.LocalName}: {path} ({at.Name})");
            }
            Type inside = at;
            if (e.Name.LocalName == "ItemsControl" && ItemOf(at, PathOf(Attr(e, "ItemsSource"))) is Type item)
            {
                inside = item;
                if (Regex.Match(Attr(e, "ItemTemplate") ?? "", @"StaticResource ([\w.]+)").Groups[1].Value is string key && key.Length > 0)
                    foreach (XElement child in templates[key].Elements())
                        Walk(child, inside);
            }
            foreach (XElement child in e.Elements())
                Walk(child, inside);
        }
        Walk(view, typeof(FlightDetailsViewModel));
        Assert.True(seen > 40 && missing.Count == 0, $"{seen} bindings, missing: {string.Join("; ", missing)}");

        List<XElement> buttons = view.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
        Assert.True(buttons.Count >= 8 && buttons.All(b => Attr(b, "Focusable") == "False"), "buttons not focusable");
        Assert.True(buttons.All(b => Attr(b, "Height") == null || Attr(b, "Height") == "Auto"), "no fixed heights");
        Assert.True(view.Descendants().Where(e => e.Name.LocalName == "ScrollViewer").All(s => Attr(s, "Style") == null), "the game's own ScrollViewer");
        Assert.True(buttons.Select(b => Attr(b, "Content") ?? "").Where(c => c.Length > 0).Take(2).SequenceEqual(new[] { "MISSION", "RTB" }), "the buttons' order");
    }
}
