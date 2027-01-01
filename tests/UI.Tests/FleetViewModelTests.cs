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
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.2, the rule for every Q item) The real Fleet panel's view model over the real East Asia 1985 campaign (the game's unit
// data, its 1985 snapshot): task forces in port and at sea, damaged ships, ships short of fuel, a carrier with her wing, flights in the air
// from a field and from her deck, airfields with squadrons. Opened, refreshed tick after tick while the campaign runs, every filter, the
// sort both ways, both tabs, every button pressed; closed while the campaign runs on (a ship sunk, a group gone), reopened; no exception and
// nothing logged. And every binding of its XAML is a public member of the model it binds to (Noesis fails silently).
internal static class FleetViewModelTests
{
    // The game's pictures as the panel asks for them: the snapshot's type and class; a profile for most classes (a real Noesis image), none
    // for the rest (the placeholder), a flag for every nation but one.
    private sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int ProfileLookups;
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            ShipSpec spec = _catalog.Ship(unitIni);
            return (spec.TypeAbbr, spec.TypeAbbr, _catalog.DisplayName(unitIni) ?? unitIni);
        }

        public ImageSource Profile(string unitIni)
        {
            ProfileLookups++;
            return unitIni == null || StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation) => nation == null || nation.StartsWith("Japan", StringComparison.OrdinalIgnoreCase) ? null : _image;
        // The unit reference: every class but a few has an entry; what was opened.
        public readonly List<string> Opened = new List<string>();
        public bool HasReference(string unitIni) => StableHash.Of(unitIni) % 7 != 0;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap), Real.bounds);

    // The campaign run on for `minutes`, in 4-minute steps, each contact passed over unfought (TestWorld.Pass: a contact stops the clock).
    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 2000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm}, {(sim.ClockStopped ? "its clock stopped" : "")})");
    }

    private static void Ticks(FleetViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    public static void MultiplayerFleetKeepsTheRowsButRefreshesTheirHullAndSquadron()
    {
        var catalog = SnapshotCatalog.Load(1985);
        CampaignSim Sim() => new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        var pair = new SharedMapFixture(Sim(), Sim());
        var state = pair.Host.State;
        var guest = pair.Guest;
        var model = new FleetViewModel(guest, new Pictures(catalog), _ => { }, _ => { }, _ => { }, _ => { }, _ => { });
        model.ShipsTab.Command.Execute(null);
        Ticks(model, 2);
        var ship = model.Groups.SelectMany(g => g.Ships).First(r => !catalog.Ship(r.Ship.UnitIni).Nuclear);
        var hull = state.TaskForces.SelectMany(g => g.Ships).Single(s => s.Id == ship.Ship.Id);
        var previous = ship.Ship;
        hull.Damage = 0.8;
        hull.Fuel = 0.2;
        hull.Ammo.Clear();
        pair.Sync();
        model.Refresh();
        Assert.True(ship.Ship != previous && ship.Fuel.Text == "fuel 20 %" && ship.DamagePercent == 80 &&
            ship.Ship.Ammo.Count == 0, "the same card follows replacement hulls");
        hull.Fuel = 0.7;
        pair.Sync();
        model.Refresh();
        Assert.True(ship.Fuel.Text == "fuel 70 %", "the following fuel patch reaches the open row");
        model.AircraftTab.Command.Execute(null);
        Ticks(model, 2);
        var squadron = model.AirBases.SelectMany(b => b.Squadrons).First(r =>
            r.Squadron.Airframes.Any(a => a.Status == AirframeStatus.Ready));
        var source = state.Squadron(squadron.Squadron.Id);
        string ready = squadron.Status;
        source.Airframes.First(a => a.Status == AirframeStatus.Ready).Status = AirframeStatus.Maintenance;
        pair.Sync();
        model.Refresh();
        Assert.True(squadron.Status != ready && squadron.Squadron == guest.State.Squadron(source.Id),
            "the same squadron row tallies the current aircraft");
        string next = squadron.Status;
        pair.Repair();
        model.Refresh();
        Assert.True(squadron.Status == next && squadron.Squadron == guest.State.Squadron(source.Id),
            "verified repair rebinds identical numbers");
    }

    public static void TheRealPanelRunsOverALiveCampaign()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == us && t.Convoy == null).ToList();
        Assert.True(ours.Count >= 4, $"(the campaign has our task forces: {ours.Count})");

        // At sea: two groups sortied (one of them the carrier's if she is in port), the rest in port.
        TaskForce carrierGroup = ours.FirstOrDefault(t => t.Ships.Any(s => CarrierWings.Tracked(catalog.Ship(s.UnitIni), s)));
        Assert.True(carrierGroup != null, "(a carrier with a kept wing among ours)");
        foreach (TaskForce group in new[] { carrierGroup }.Concat(ours.Where(t => t != carrierGroup && !t.AtSea).Take(1)))
            if (!group.AtSea)
                Assert.True(sim.Orders.Sortie(group, force: true) == null, $"{group.Name} sails");
        // Damage at the game's three levels, a ship short of fuel, one short of ammunition.
        List<Hull> hulls = ours.SelectMany(t => t.Ships).ToList();
        hulls[0].Damage = 0.3;
        hulls[1].Damage = 0.6;
        hulls[2].Damage = 0.8;

        // Flights in the air: from an airfield of ours and from the carrier's deck.
        Squadron field = state.Squadrons.First(s => s.SideId == us && s.AirliftOf == null && s.Airframes.Count >= 2
                                                    && catalog.Aircraft(s.Airframes[0].UnitIni).Loadouts.Count > 0);
        string type = field.Airframes[0].UnitIni;
        string refused = sim.Air.Launch(sim.Air.Prepare(field, type, catalog.Aircraft(type).Loadouts[0].Name, 2, "Test 1", launchWhenReady: true, out string why));
        Assert.True(refused == null, $"a flight from {field.Name} ({why ?? refused})");
        Hull carrier = carrierGroup.Ships.First(s => CarrierWings.Tracked(catalog.Ship(s.UnitIni), s));
        // A tanker up too (its load to give on its status line).
        Squadron tankers = state.Squadrons.First(s => s.SideId == us && s.AirliftOf == null && s.Airframes.Any(a => Tankers.IsTanker(state.Definition, a.UnitIni)));
        string tankerType = tankers.Airframes.First(a => Tankers.IsTanker(state.Definition, a.UnitIni)).UnitIni;
        refused = sim.Air.Launch(sim.Air.Prepare(tankers, tankerType, catalog.Aircraft(tankerType).Loadouts[0].Name, 1, "Tanker 1", launchWhenReady: true, out why));
        Assert.True(refused == null, $"a tanker from {tankers.Name} ({why ?? refused})");
        Run(sim, 120);
        var deckWhy = new List<string>();
        foreach (var (wingType, _) in CarrierWings.Full(catalog.Ship(carrier.UnitIni), carrier))
        {
            AircraftSpec spec = catalog.Aircraft(wingType);
            if (spec.Loadouts.Count == 0)
                continue;
            PendingFlight pending = sim.Deck.Prepare(carrier, wingType, spec.Loadouts[0].Name, 2, "Deck 1", launchWhenReady: true, out string deckRefused);
            deckWhy.Add($"{wingType}/{spec.Loadouts[0].Name}: {deckRefused}");
            if (pending != null)
            {
                for (int i = 0; i < 30 && !state.Flights.Any(f => f.Name == "Deck 1"); i++)
                    Run(sim, 4);
                break;
            }
        }
        Assert.True(state.Flights.Count(f => f.SideId == us) >= 2 && state.Flights.Any(f => f.SideId == us && f.CarrierHullId == carrier.Id), $"flights of ours in the air, one from her deck ({carrier.Name}: {string.Join("; ", deckWhy)}; up: {string.Join(", ", state.Flights.Where(f => f.SideId == us).Select(f => f.Name + "/" + f.CarrierHullId))}; pending {string.Join(", ", state.PendingFlights.Select(p => p.Callsign + "@" + p.ReadyAt))} now {state.Now})");

        // (Short of fuel at sea, where nothing refuels her: set as the panel opens.)
        Hull thirsty = ours.Where(t => t.AtSea).SelectMany(t => t.Ships).First(s => !catalog.Ship(s.UnitIni).Nuclear && !hulls.Take(4).Contains(s));
        thirsty.Fuel = 0.2;
        var shown = new List<string>();
        var pictures = new Pictures(catalog);
        var model = new FleetViewModel(sim, pictures, t => shown.Add("show " + t.Name), t => shown.Add("details " + t.Name), m => shown.Add("flight " + m.Name),
                                       b => shown.Add("base " + b.name), b => shown.Add("air ops " + b.name));

        // Opened: every group of ours a card, the player's own first; the header's honest counts and the tabs'.
        Ticks(model, 3);
        int ships = ours.Sum(t => t.Ships.Count);
        Assert.True(model.Groups.Count == ours.Count && model.Header.Context == FleetList.Context(ours.Count, ships) && model.ShipsTab.Count == ships.ToString(),
                    $"the cards and the counts: {model.Groups.Count} of {ours.Count}, \"{model.Header.Context}\", tab {model.ShipsTab.Count}");
        Assert.True(model.Groups.Sum(g => g.Ships.Count) == ships && model.Groups.All(g => g.Ships.All(s => !string.IsNullOrEmpty(s.Name) && s.Fuel.Text.Length > 0)),
                    "every ship a row with her figures");
        Assert.True(model.Groups.Select(g => g.Group.Name).SequenceEqual(model.Groups.Select(g => g.Group).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Id).Select(g => g.Name))
                    || sim.FlagshipId != 0, "by name");
        FleetShipRow Row(Hull hull) => model.Groups.SelectMany(g => g.Ships).Single(s => s.Ship == hull);
        Assert.True(Row(hulls[0]).Damage == "Light" && Row(hulls[1]).Damage == "Moderate" && Row(hulls[2]).Damage == "Heavy"
                    && Row(hulls[2]).DamageLevel == "Heavy" && Row(hulls[2]).DamageTip == "Damaged 80 %" && Row(hulls[3]).DamageVisibility == Visibility.Collapsed,
                    "the damage pills at the game's levels");
        Assert.True(Row(thirsty).Fuel.Short && Row(thirsty).Fuel.Text == "fuel 20 %" && Math.Abs(Row(thirsty).Fuel.Width - 12) < 0.01, "short of fuel: amber, its bar 12 of 60");
        Assert.True(model.Groups.SelectMany(g => g.Ships).All(s => s.CrewVisibility == Visibility.Visible && new[] { "Green", "Trained", "Seasoned", "Veterans", "Ultra" }.Contains(s.CrewKey)),
                    "every crew's skill, keyed as the game's brushes");
        Assert.True(Row(carrier).Wing.StartsWith("Wing ") && Row(carrier).WingVisibility == Visibility.Visible, $"the carrier's wing: {Row(carrier).Wing}");
        Assert.True(model.Groups.SelectMany(g => g.Ships).Any(s => s.ProfileVisibility == Visibility.Collapsed && s.PlaceholderVisibility == Visibility.Visible && s.Placeholder != null)
                    && model.Groups.SelectMany(g => g.Ships).Any(s => s.ProfileVisibility == Visibility.Visible), "pictures, and the placeholder where there is none");
        FleetGroupRow atSea = model.Groups.First(g => g.Group == carrierGroup);
        Assert.True(atSea.ShowText == "Show" && atSea.Line.Contains(" kn") && model.Groups.First(g => !g.Group.AtSea).ShowText == "Open port"
                    && model.Groups.First(g => !g.Group.AtSea).Line.Contains("in port"), $"where they are: \"{atSea.Line}\"");

        // Ticks while the campaign runs: the cards kept (the same rows), their figures read again.
        FleetShipRow kept = Row(hulls[3]);
        for (int i = 0; i < 6; i++)
        {
            Run(sim, 20);
            Ticks(model, 2);
        }
        Assert.True(ReferenceEquals(Row(hulls[3]), kept), "the rows kept in place while nothing but figures changes");

        // Every filter, the sort both ways.
        foreach (SwitchChoice filter in model.Filters)
        {
            filter.Command.Execute(null);
            Ticks(model, 2);
            Assert.True(model.Filters.Count(f => f.On) == 1 && filter.On, $"{filter.Name}: chosen alone");
            List<TaskForce> listed = model.Groups.Select(g => g.Group).ToList();
            switch (filter.Name)
            {
                case "At sea": Assert.True(listed.Count > 0 && listed.All(t => t.AtSea), "At sea"); break;
                case "In port": Assert.True(listed.Count > 0 && listed.All(t => !t.AtSea), "In port"); break;
                case "All": Assert.True(listed.Count == ours.Count, "All"); break;
                default:
                    Assert.True(listed.Contains(ours.First(t => t.Ships.Contains(thirsty)))
                                && model.Groups.All(g => g.Ships.Any(s => s.Fuel.Short || s.Ammo.Short)), "Short of fuel or ammo: the thirsty one's group, each with a short ship");
                    break;
            }
            Assert.True(model.EmptyVisibility == (listed.Count == 0 ? Visibility.Visible : Visibility.Collapsed), $"{filter.Name}: the empty line");
        }
        model.Filters[0].Command.Execute(null);
        model.SortCommand.Execute(null);
        Ticks(model, 1);
        List<FleetGroupRow> others = model.Groups.Where(g => g.Group.Id != sim.FlagshipId).ToList();
        Assert.True(model.SortTag == "down" && others.Select(g => g.Group.Name).SequenceEqual(others.Select(g => g.Group.Name).OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)),
                    "by name the other way");
        model.SortCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.SortTag == "up", "and back");

        // Its buttons.
        foreach (FleetGroupRow group in model.Groups.Take(2))
        {
            group.DetailsCommand.Execute(null);
            group.ShowCommand.Execute(null);
        }
        Assert.True(shown.Count(s => s.StartsWith("details ")) == 2 && shown.Count(s => s.StartsWith("show ")) == 2, "Details and Show");
        // The unit reference after each class: shown where the reference has the class, opening it.
        List<FleetShipRow> rows = model.Groups.SelectMany(g => g.Ships).ToList();
        Assert.True(rows.All(r => (r.ReferenceVisibility == Visibility.Visible) == pictures.HasReference(r.Ship.UnitIni)), "Ref where the reference has her class");
        FleetShipRow referenced = rows.First(r => r.ReferenceCommand != null);
        referenced.ReferenceCommand.Execute(null);
        Assert.True(pictures.Opened.Last() == referenced.Ship.UnitIni, "a ship's Ref opens her class");

        // A tick that changes nothing (the clock held) makes no line anew.
        int builds = model.LineBuilds;
        Ticks(model, 8);
        Assert.True(model.LineBuilds == builds, $"idle ticks made {model.LineBuilds - builds} lines");
        Run(sim, 4);
        Ticks(model, 1);
        int afterMinute = model.LineBuilds;
        Ticks(model, 8);
        Assert.True(model.LineBuilds == afterMinute, $"after the clock moved, idle ticks made {model.LineBuilds - afterMinute} lines");

        // The other side, the clock held: the line follows a slower speed, a middle waypoint dragged, a new mission.
        FleetGroupRow card = model.Groups.First(g => g.Group == carrierGroup);
        carrierGroup.LeavingPortUntil = default;
        carrierGroup.Route.Clear();
        foreach (int nm in new[] { 100, 200, 300 })
            carrierGroup.Route.Add(new RoutePoint { Point = GeoPoint.Offset(carrierGroup.Position, 90, nm), IsWaypoint = true });
        Ticks(model, 1);
        string before = card.Line;
        carrierGroup.SpeedKnots /= 2;
        Ticks(model, 1);
        string slower = card.Line;
        Assert.True(slower != before, $"a slower speed: \"{before}\" then \"{slower}\"");
        carrierGroup.Route[1].Point = GeoPoint.Offset(carrierGroup.Position, 0, 400);
        Ticks(model, 1);
        Assert.True(card.Line != slower, $"a middle waypoint dragged: the ETA again (\"{card.Line}\")");
        string dragged = card.Line;
        carrierGroup.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = carrierGroup.Position, AreaNm = 50 };
        Ticks(model, 1);
        Assert.True(card.Line != dragged && card.Line.EndsWith(MissionNames.Of(sim, carrierGroup)), $"a new mission: \"{card.Line}\"");

        // The Aircraft tab: the flights in the air, the airfields' cards, their buttons.
        model.AircraftTab.Command.Execute(null);
        for (int i = 0; i < 3; i++)
        {
            Run(sim, 10);
            Ticks(model, 2);
        }
        int flights = state.Flights.Count(f => f.SideId == us);
        Assert.True(model.Flights.Count == flights && model.FlightsVisibility == (flights > 0 ? Visibility.Visible : Visibility.Collapsed), $"the flights in the air: {model.Flights.Count} of {flights}");
        Assert.True(model.Flights.All(f => f.Aircraft.Contains(" × ") && f.Fuel.Text.StartsWith("fuel ") && !string.IsNullOrEmpty(f.Status)), "each flight's aircraft, status and fuel");
        Assert.True(model.AirBases.Count > 0 && model.AirBases.All(b => b.Squadrons.Count > 0 && b.Summary.Contains("aircraft")) && model.AirBasesVisibility == Visibility.Visible,
                    "the airfields with their squadrons");
        int aircraft = state.Squadrons.Where(s => s.SideId == us && s.AirliftOf == null && s.BaseId != null && state.Base(s.BaseId) != null).Sum(s => s.Airframes.Count);
        Assert.True(model.AircraftTab.Count == aircraft.ToString() && model.AirSummary.Contains("aircraft"), $"the tab's count: {model.AircraftTab.Count} of {aircraft}");
        model.Flights.FirstOrDefault()?.ShowCommand.Execute(null);
        FleetSquadronRow squadronRow = model.AirBases.SelectMany(b => b.Squadrons).First(q => q.ReferenceCommand != null);
        squadronRow.ReferenceCommand.Execute(null);
        Assert.True(pictures.Opened.Last() == squadronRow.Squadron.Airframes[0].UnitIni, "a squadron's Ref opens its aircraft");
        int flightBuilds = model.LineBuilds;
        Ticks(model, 8);
        Assert.True(model.LineBuilds == flightBuilds, $"idle ticks on Aircraft made {model.LineBuilds - flightBuilds} statuses");
        // A tanker's load as Tankers.Describe shows it, the clock held: whole tons, "empty" below half a ton.
        FleetFlightRow tankerRow = model.Flights.First(f => Tankers.IsTanker(state.Definition, f.Flight.UnitIni));
        tankerRow.Flight.TankerFuelT = 12.6;
        Ticks(model, 1);
        Assert.True(tankerRow.Status.Contains("13 of 90 t"), $"12.6 t to give: \"{tankerRow.Status}\"");
        tankerRow.Flight.TankerFuelT = 0.4;
        Ticks(model, 1);
        Assert.True(tankerRow.Status.EndsWith("empty"), $"0.4 t to give: \"{tankerRow.Status}\"");
        model.AirBases[0].AirOpsCommand.Execute(null);
        model.AirBases[0].ShowCommand.Execute(null);
        Assert.True(shown.Any(s => s.StartsWith("flight ")) == (flights > 0) && shown.Any(s => s.StartsWith("air ops ")) && shown.Any(s => s.StartsWith("base ")), "Show and AIR OPS");

        // Closed (no ticks) while the campaign runs on: a ship sunk, a whole group gone, the flights landing; reopened on Ships.
        TaskForce gone = ours.First(t => t != carrierGroup && !t.Ships.Contains(thirsty));
        state.TaskForces.Remove(gone);
        TaskForce hit = ours.First(t => t != gone && t.Ships.Count > 1);
        Hull sunk = hit.Ships[hit.Ships.Count - 1];
        hit.Ships.Remove(sunk);
        Run(sim, 360);
        model.ShipsTab.Command.Execute(null);
        Ticks(model, 2);
        int left = state.TaskForces.Where(t => t.SideId == us && t.Convoy == null).Sum(t => t.Ships.Count);
        Assert.True(model.Groups.All(g => g.Group != gone) && model.Groups.SelectMany(g => g.Ships).All(s => s.Ship != sunk)
                    && model.Groups.Sum(g => g.Ships.Count) == left && model.ShipsTab.Count == left.ToString(), "reopened: the group gone, the ship sunk, the counts");
        model.AircraftTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(model.Flights.Count == state.Flights.Count(f => f.SideId == us), "reopened on Aircraft: the flights as they are");

        // The pictures looked up once a row, not per tick.
        int lookups = pictures.ProfileLookups;
        Ticks(model, 5);
        model.ShipsTab.Command.Execute(null);
        Ticks(model, 5);
        Assert.True(pictures.ProfileLookups == lookups, $"no picture looked up per tick ({pictures.ProfileLookups - lookups} more)");
        NothingLogged("the panel's run");
    }

    // ((Rework Q1.6) The Fleet's docked panel parsed by the game's own Noesis as the game parses it (its includes put in), bound
    // to a stand-in of the strip's model (its FleetVisibility, CloseCommand and Fleet) with the real Fleet view model over a live campaign (two
    // groups at sea, a flight in the air), and laid out on both tabs and every filter at its real size: 600 wide, the top bar to the bottom
    // bar at 1080p, at 100 % and 150 % UI scale (Layout.FleetSizes), every scroll the theme's: the shared checks (Layout.Check), one scroll
    // (FleetScroll) inside the panel, the pictures shown.
    public static void ThePanelParsesAndLaysOutDocked()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("FleetPanel.xaml"), Read);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        foreach (TaskForce group in state.TaskForces.Where(t => t.SideId == us && t.Convoy == null && !t.AtSea).Take(2).ToList())
            Assert.True(sim.Orders.Sortie(group, force: true) == null, $"{group.Name} sails");
        Squadron field = state.Squadrons.First(s => s.SideId == us && s.AirliftOf == null && s.Airframes.Count >= 2 && catalog.Aircraft(s.Airframes[0].UnitIni).Loadouts.Count > 0);
        string type = field.Airframes[0].UnitIni;
        Assert.True(sim.Air.Launch(sim.Air.Prepare(field, type, catalog.Aircraft(type).Loadouts[0].Name, 2, "Test 1", launchWhenReady: true, out _)) == null, "a flight up");
        Run(sim, 60);
        var model = new FleetViewModel(sim, new Pictures(catalog), t => { }, t => { }, m => { }, b => { }, b => { });
        foreach (var (width, height) in Layout.FleetSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new FleetHostStandIn { Fleet = model };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            // ((1.0.1 package 7, item 3) Every tab shown: Your command is hidden outside Career.)
            foreach (PanelTab tab in model.Tabs.Items.Where(t => t.TabVisibility == Visibility.Visible))
            {
                tab.Command.Execute(null);
                Ticks(model, 2);
                foreach (SwitchChoice filter in tab == model.ShipsTab ? model.Filters : new List<SwitchChoice> { null })
                {
                    filter?.Command.Execute(null);
                    Ticks(model, 2);
                    Layout.Settle(view, root, ref time);
                    string at = $"{tab.Name} {filter?.Name} at {width} x {height}";
                    Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{at}: the panel {root.ActualWidth} x {root.ActualHeight}");
                    Layout.Check(root, at);
                    List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                    Assert.True(scrolls.Count == 1 && scrolls[0].Name == "FleetScroll", $"{at}: one scroll ({scrolls.Count})");
                    Point corner = scrolls[0].TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= 0 && corner.X + scrolls[0].ActualWidth <= width + 1 && scrolls[0].ActualWidth > width - 40 && scrolls[0].ActualHeight > 250,
                                $"{at}: the scroll at {corner.X:0}, {scrolls[0].ActualWidth:0} x {scrolls[0].ActualHeight:0}");
                    // (The pictures where every row shows: All and the Aircraft tab; a filter may leave none, honestly.)
                    if (filter == null || filter == model.Filters[0])
                        Assert.True(Layout.Descendants(root).OfType<Image>().Any(Layout.Shown), $"{at}: the pictures and flags");
                }
            }
            model.ShipsTab.Command.Execute(null);
            model.Filters[0].Command.Execute(null);
        }
        NothingLogged("the panel laid out");
    }

    // ((1.0.1 package 7, item 3; only Fly home allowed) In Career the panel opens on
    // Your command: his task forces only, his squadrons by field with a detachment of his squadron landed at a field outside his command under
    // its squadron (AWAY, "at <field>, outside your command"), Fly home sending its ready aircraft back to the squadron's field (a rebase); the
    // header line his post and totals; laid out at the panel's sizes. Theatre Commander has no such tab (the other tests).
    public static void YourCommandListsWhatTakesHisOrders()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        CommandTree tree = state.Command;
        CommandNode sector = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).First(n =>
            state.Squadrons.Any(s => s.SideId == us && s.AirliftOf == null && s.ParentId == 0 && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2 && tree.NodeOfBase(s.BaseId) is CommandNode b && tree.SectorOf(b) == n)
            && state.TaskForces.Any(t => t.SideId == us && t.Convoy == null && tree.NodeOf(t.Id) is CommandNode g && tree.SectorOf(g) == n));
        Assert.True(Career.SetPlayerNode(state, sector, tell: false) == null, "(his post a sector)");
        Squadron parent = state.Squadrons.First(s => s.SideId == us && s.AirliftOf == null && s.ParentId == 0 && Career.CommandsSquadron(state, s) && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
        // ((1.0.1, the new starting air forces: two of a type at most fields) One more, so that the squadron keeps one at home beside the
        // two that land away.)
        parent.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = parent.Airframes[0].UnitIni, Status = AirframeStatus.Ready });
        GeoPoint parentAt = state.Position(state.Base(parent.BaseId));
        string away = state.Squadrons.Where(s => s.SideId == us && s.AirliftOf == null && s.Airframes.Count > 0 && !Career.CommandsSquadron(state, s) && state.Base(s.BaseId) != null)
            .OrderBy(s => GeoPoint.DistanceNm(state.Position(state.Base(s.BaseId)), parentAt)).First().BaseId;
        // (Two of its ready aircraft landed at a field outside his command: a detachment, as AirOperations makes one.)
        var detachment = new Squadron { Id = state.NextId(), Name = parent.Name + " det.", SideId = us, BaseId = away, ParentId = parent.Id, Nation = parent.Nation };
        foreach (Airframe airframe in parent.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(2).ToList())
        {
            parent.Airframes.Remove(airframe);
            detachment.Airframes.Add(airframe);
        }
        state.Squadrons.Add(detachment);
        Assert.True(!Career.CommandsSquadron(state, detachment), "(the detachment outside his command by its field)");

        var model = new FleetViewModel(sim, new Pictures(catalog), t => { }, t => { }, m => { }, b => { }, b => { });
        Ticks(model, 2);
        Assert.True(model.LedgerTab.On && model.LedgerTab.TabVisibility == Visibility.Visible, "opens on Your command");
        List<TaskForce> his = state.TaskForces.Where(t => t.SideId == us && t.Convoy == null && Career.Commands(state, t)).ToList();
        Assert.True(model.LedgerGroups.Count == his.Count && model.LedgerGroups.All(g => Career.Commands(state, g.Group)) && model.LedgerGroupsHead == $"Task forces · {his.Count}",
                    $"his task forces only: {model.LedgerGroups.Count} of {his.Count}");
        FleetAirBaseRow home = model.LedgerFields.FirstOrDefault(f => f.BaseId == parent.BaseId);
        Assert.True(home != null && model.LedgerFields.All(f => Career.CommandsBase(state, f.BaseId)), "his fields, the squadron's among them");
        FleetSquadronRow det = home.Squadrons.FirstOrDefault(s => s.Squadron == detachment);
        Assert.True(det != null && det.Away && det.AwayVisibility == Visibility.Visible && home.Squadrons.IndexOf(det) > home.Squadrons.IndexOf(home.Squadrons.First(s => s.Squadron == parent)),
                    "the detachment under its squadron, AWAY");
        Assert.True(det.AwayLine.Contains($"at {state.Base(away).name}, outside your command") && det.AwayLine.StartsWith("2 × "), det.AwayLine);
        Assert.True(home.Squadrons.Where(s => s != det).All(s => !s.Away) && model.LedgerAircraft.EndsWith(", 2 of them away"), model.LedgerAircraft);
        Assert.True(model.Header.Context.StartsWith($"Your command, {PlayerCommander.RankName(state)} · ") && model.Header.Context.Contains(" task force"), model.Header.Context);
        Assert.True(model.LedgerFlights.All(f => Career.Commands(state, f.Flight)), "his flights only");

        // Laid out at the panel's sizes on Your command.
        string xaml = XamlInclude.Expand(Read("FleetPanel.xaml"), Read);
        foreach (var (width, height) in Layout.FleetSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new FleetHostStandIn { Fleet = model };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Ticks(model, 2);
            Layout.Settle(view, root, ref time);
            Layout.Check(root, $"Your command at {width} x {height}");
            Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == "AWAY"), "the AWAY tag shown");
        }

        // Fly home: its ready aircraft rebase to the squadron's field.
        det.FlyHomeCommand.Execute(null);
        Assert.True(model.LedgerMessage == "" && state.PendingFlights.Any(p => p.Rebase != null && p.Rebase.ToId == parent.BaseId), $"sent home: {model.LedgerMessage}");
        // (Pressed again with nothing ready: why, under the squadrons; his post changed (the theatre's): the answer
        // cleared, the AWAY line made again (the field now inside his command).)
        det.FlyHomeCommand.Execute(null);
        Assert.True(model.LedgerMessage.Length > 0, "nothing ready: said");
        Assert.True(Career.SetPlayerNode(state, tree.Root, tell: false) == null, "(his post the theatre)");
        Ticks(model, 2);
        FleetSquadronRow again = model.LedgerFields.SelectMany(f => f.Squadrons).FirstOrDefault(s => s.Squadron == detachment);
        Assert.True(model.LedgerMessage == "" && again != null && again.Away && !again.AwayLine.Contains("outside your command"),
                    $"a new post: the answer cleared ({model.LedgerMessage}), the line made again ({again?.AwayLine})");
        NothingLogged("Your command");
    }

    // Every {Binding a.b} of the Fleet's XAML is a public property of the model it binds to, each element read against its own data context:
    // the strip's model at the root (its FleetVisibility, CloseCommand and Fleet, read from its source), the Fleet's view model under
    // DataContext="{Binding Fleet}", each ItemsControl's item template against its items' type, each ContentControl's template against its
    // content's type (the keyed templates, the panel's own and the shared styles', checked where they are used).
    public static void EveryBindingOfTheFleetPanelExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement panel = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "FleetPanel.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string strategy = File.ReadAllText(Path.Combine(ui, "Strategy", "StrategyViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = panel.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        Type Strategy = typeof(UiTestRunner); // (a marker: the strip's model, not compiled here)

        // A path's type from `at` (null: not found); the strip's three by its source.
        Type Resolve(Type at, string path, string where)
        {
            if (at == Strategy)
            {
                if (path == "Fleet")
                    return typeof(FleetViewModel);
                if (!Regex.IsMatch(strategy, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StrategyViewModel)");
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
        bool Bound(string value) => value != null && value.StartsWith("{Binding");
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
            // Keyed templates and styles in resources: read where they are used.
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
                // An ItemsControl's items: its template against their type; a ContentControl's content: its template against it.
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

        Walk(panel, Strategy, "FleetPanel");
        // The shared header put in under the Fleet's DataContext (its "include: StripHeader.xaml"): against the Fleet's view model.
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(FleetViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "ShipRow", "FuelGauge", "AmmoGauge", "Picture", "FlagName", "SegmentItem", "TabRow", "KpiBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        Assert.True(checkedTemplates.Count >= 10, $"(the item templates read: {checkedTemplates.Count})");
    }
}
