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
using DynamicCampaignMod.UI.Forces;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.UI.WeatherPanel;
using Noesis;
using Path = System.IO.Path;

namespace DynamicCampaignMod.Game.Session
{
    // ((Rework Q4.1) The options as the weather panel reads them (the real one keeps them under the game's data path).)
    internal sealed class ModOptions
    {
        public static readonly ModOptions Current = new ModOptions();
        public Core.Sim.UiScaling.PortraitSize PortraitSize = Core.Sim.UiScaling.PortraitSize.Normal;
        public string WeatherLayer = "Wind";
        public bool WeatherParticles = true, WeatherIsobars = true, WeatherZones, WeatherSymbols;
        // ((Rework Q3.5) The speed the battle viewer opens at.)
        public double ViewerSpeed = 1;
        public int Saves;
        public void Save() => Saves++;
    }
}

// ((Rework Q4.1) The tools on the campaign map, their real view models over the real East Asia 1985
// campaign: the bottom bar for every kind of selection (a task force at sea, in port, on a landing, with a carrier; a flight, a tanker; a port, an
// airfield, an enemy base; a contact, identified or not; missiles; a convoy; nothing), the Formation Manager and the weather panel. Every button
// through its command; closed and reopened; inputs changed with the clock held and the texts asserted exactly; idle ticks rebuild and allocate
// nothing; no exception and nothing logged (Noesis's own log too). Each view parsed and laid out by the game's Noesis: the bar at its real row (30
// high), as wide as the screen less the game's log toggle at 1080p and at 150 %, with the longest names; every binding a public member of its model.
internal static class ToolsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private sealed class Orders : IBarOrders
    {
        private readonly CampaignSim _sim;
        public Mover Picked;
        public int Corners;
        public Orders(CampaignSim sim) => _sim = sim;

        public bool OrdersAllowed { get; set; } = true;
        public bool CanTakeMission(Mover mover) => OrdersAllowed && mover != null && Career.Commands(_sim.State, mover) && mover switch
        {
            TaskForce t => t.AtSea && t.Convoy == null,
            Flight f => !f.Returning && f.Airlift == null,
            _ => false,
        };

        public bool CanBeRefuelled(Flight flight) => OrdersAllowed && Career.Commands(_sim.State, flight) && _sim.State.Flights.Any(f => f != flight && !f.Returning);
        public string RulesText(Rules rules) => rules == Rules.AvoidContact ? "Avoid contact" : rules.ToString();
        public Mover PickMover => Picked;
        public string PickHint => Picked == null ? null : $"Click the map for the patrol area ({Corners} so far)";
        public int PickVersion => Picked == null ? 0 : Corners + 1;
    }

    // The bar with its windows: what CampaignUI's callbacks do, as flags.
    private sealed class Bar
    {
        public BottomBarViewModel Model;
        public Pictures Pictures = new Pictures();
        public Orders Orders;
        public bool Forces, Weather, Mission, Deck, Details;
        public BaseDefinition Panel;
        public Mover MissionFor;

        public Bar(CampaignSim sim, CampaignLink link = null)
        {
            Orders = new Orders(sim);
            Model = new BottomBarViewModel(sim, Pictures, Orders, b => Panel == b, (b, open) => Panel = open ? b : null, () => Forces, open => Forces = open,
                m => Details && m != null, (m, open) => Details = open, g => Deck && g != null, (g, open) => Deck = open, () => Weather, open => Weather = open,
                () => Mission, (m, open) =>
                {
                    Mission = open;
                    MissionFor = open ? m : null;
                }, () => link);
        }

        public string Value(string caps) => Model.Fields.FirstOrDefault(f => f.Caps == caps)?.Value;
        public string Caps => string.Join(" ", Model.Fields.Select(f => f.Caps));
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Same(string actual, string expected, string what) => Assert.True(actual == expected, $"{what}: \"{actual}\", not \"{expected}\"");

    private static TaskForce Sailing(CampaignSim sim, Func<TaskForce, bool> which = null)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => t.SideId == state.PlayerSideId && t.Convoy == null && !t.AtSea && (which == null || which(t)));
        Assert.True(sim.Orders.Sortie(group, force: true) == null, $"{group.Name} sails");
        group.LeavingPortUntil = default;
        return group;
    }

    private static Flight Launched(CampaignSim sim, Func<Squadron, bool> which = null)
    {
        CampaignState state = sim.State;
        Squadron field = state.Squadrons.First(s => s.SideId == state.PlayerSideId && s.AirliftOf == null && s.Airframes.Count >= 2 && sim.Catalog.Aircraft(s.Airframes[0].UnitIni).Loadouts.Count > 0
                                                    && (which == null || which(s)));
        string type = field.Airframes[0].UnitIni;
        Assert.True(sim.Air.Launch(sim.Air.Prepare(field, type, sim.Catalog.Aircraft(type).Loadouts[0].Name, 2, "Viper 1", launchWhenReady: true, out _)) == null, "a flight up");
        // (A launch takes its time on the field.)
        for (int guard = 0; guard < 40 && state.Flights.All(f => f.SideId != state.PlayerSideId || f.Name != "Viper 1" || f.SquadronId != field.Id); guard++)
        {
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.Advance(state.Now.AddMinutes(4));
        }
        return state.Flights.Last(f => f.SideId == state.PlayerSideId);
    }

    private static TaskForce EnemyAtSea(CampaignSim sim) => sim.State.TaskForces.First(t => t.SideId != sim.State.PlayerSideId && t.AtSea && t.Convoy == null);

    private static BaseDefinition PortOf(CampaignSim sim, string side, bool withAirfield) =>
        sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == side && sim.State.Definition.ColocatedAirfield(b) != null == withAirfield);

    // Eight idle ticks: nothing rebuilt, no picture looked up, no byte made.
    private static void Idle(DynamicCampaignMod.UI.Kit.ViewModel model, Func<int> builds, Func<int> lookups, string when)
    {
        model.Refresh();
        model.Refresh();
        int built = builds(), looked = lookups();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(builds() == built, $"{when}: idle ticks rebuilt {builds() - built} times");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(lookups() == looked, $"{when}: idle ticks looked up {lookups() - looked} pictures");
    }

    private static void BarIdle(Bar bar, string when) => Idle(bar.Model, () => bar.Model.Rebuilds, () => bar.Pictures.Lookups, when);

    // --- The bottom bar ----------------------------------------------------------------------------------------------------------------------

    // A selected group with the clock held: its speed, fuel, ammunition, destination, rules, mission and the area being placed, each changed and
    // read back exactly, as the tick after it shows them; the five fields, every other in the (i).
    public static void TheBarFollowsTheSelectedGroupWithTheClockHeld()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce group = Sailing(sim);
        var bar = new Bar(sim);
        bar.Model.Select(null, group);
        DateTime held = state.Now;
        Same(bar.Model.Name, group.Name, "the name");
        Assert.True(bar.Model.Line.StartsWith($"{group.Ships.Count} ships · ") && bar.Model.Line.Contains(" · holding · "), $"the line: {bar.Model.Line}");
        Same(bar.Value("SPEED"), "0 kn", "holding");
        Assert.True(bar.Model.Fields.Count <= BottomBarViewModel.MostFields && bar.Model.Fields[0].RuleVisibility == Visibility.Collapsed
                    && bar.Model.Fields.Skip(1).All(f => f.RuleVisibility == Visibility.Visible), "a rule between the fields, none before the first");

        BaseDefinition port = PortOf(sim, state.PlayerSideId, true);
        Assert.True(sim.Orders.SetCourse(group, state.Position(port), false) == null, "a course");
        group.SpeedKnots = 18;
        foreach (Hull ship in group.Ships)
            ship.Fuel = 0.8;
        group.Ships[0].Fuel = 0.62;
        bar.Model.Refresh();
        Same(bar.Caps, "SPEED FUEL AMMO TO WEATHER AHEAD", "a group under way");
        Same(bar.Value("SPEED"), "18 kn", "its speed");
        Same(bar.Value("FUEL"), "62 %", "its fuel, the lowest ship's");
        double[] hours = Movement.HoursToRoutePoints(group);
        string destination = group.DestinationPortId != null ? state.Base(group.DestinationPortId).name : "last waypoint";
        Same(bar.Value("TO"), $"{destination} {TimeText.At(held.AddHours(hours[hours.Length - 1]), held)}", "its destination");
        Assert.True(bar.Model.Line.Contains(" · en route · "), $"under way: {bar.Model.Line}");

        // The speed, then the fuel, each alone, still the same minute.
        group.SpeedKnots = 12;
        bar.Model.Refresh();
        Same(bar.Value("SPEED"), "12 kn", "its speed changed");
        group.Ships[0].Fuel = 0.41;
        bar.Model.Refresh();
        Same(bar.Value("FUEL"), "41 %", "its fuel changed");
        Assert.True(state.Now == held, "(the clock held)");

        // The ammunition: every magazine emptied.
        foreach (Hull ship in group.Ships)
            foreach (string key in ship.Ammo.Keys.ToList())
                ship.Ammo[key] = 0;
        bar.Model.Refresh();
        Same(bar.Value("AMMO"), Supplies.AmmoText(sim, group.Ships), "its ammunition");
        Assert.True(bar.Value("AMMO") == "0 %" || bar.Value("AMMO") == "unarmed", $"its ammunition: {bar.Value("AMMO")}");

        // Another destination, the clock held: the name and the time.
        BaseDefinition other = state.Definition.bases.First(b => b.kind != BaseKind.AirBase && b != port && state.OwnerOf(b.id) == state.PlayerSideId);
        Assert.True(sim.Orders.SetCourse(group, state.Position(other), false) == null, "another course");
        bar.Model.Refresh();
        hours = Movement.HoursToRoutePoints(group);
        destination = group.DestinationPortId != null ? state.Base(group.DestinationPortId).name : "last waypoint";
        Same(bar.Value("TO"), $"{destination} {TimeText.At(held.AddHours(hours[hours.Length - 1]), held)}", "its other destination");

        // A course changed with the same destination, the clock held: the arrival (a waypoint before the port).
        string before = bar.Value("TO");
        group.Route.Insert(0, new RoutePoint { Point = new GeoPoint(group.Position.Lat + 3, group.Position.Lon + 3) });
        bar.Model.Refresh();
        hours = Movement.HoursToRoutePoints(group);
        Same(bar.Value("TO"), $"{destination} {TimeText.At(held.AddHours(hours[hours.Length - 1]), held)}", "the arrival by the new course");
        Assert.True(bar.Value("TO") != before, "the arrival moved");
        group.Route.RemoveAt(0);
        bar.Model.Refresh();

        // Rules and EMCON aren't on the bar with five others: in the (i).
        group.Rules = Rules.AvoidContact;
        group.Emcon = EmconSetting.Off;
        bar.Model.Refresh();
        Assert.True(bar.Model.FieldsTip.Contains("Rules Avoid contact") && bar.Model.FieldsTip.Contains("EMCON Off"), $"the (i): {bar.Model.FieldsTip}");
        foreach (string line in new[] { $"Ships {group.Ships.Count}", "Speed 12 kn", "Fuel 41 %" })
            Assert.True(bar.Model.FieldsTip.Split('\n').Contains(line), $"the (i) has \"{line}\": {bar.Model.FieldsTip}");
        Assert.True(bar.Model.FieldsTip.Split('\n').Any(l => l.StartsWith("Course ") && l.EndsWith("°")), "the (i) has its course");

        // A mission, the clock held.
        group.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = group.Position, AreaNm = 50 };
        bar.Model.Refresh();
        Assert.True(bar.Model.Line.Contains(" · patrol · "), $"the mission on the line: {bar.Model.Line}");
        Assert.True(bar.Model.FieldsTip.Split('\n').Contains("Mission Patrol"), "the mission in the (i)");

        // An area being placed: what the click will do, in the fields' place, and each corner.
        bar.Orders.Picked = group;
        bar.Model.Refresh();
        Same(bar.Model.Hint, "Click the map for the patrol area (0 so far)", "the area being placed");
        Assert.True(bar.Model.HintVisibility == Visibility.Visible && bar.Model.FieldsVisibility == Visibility.Collapsed, "the hint in the fields' place");
        bar.Orders.Corners = 2;
        bar.Model.Refresh();
        Same(bar.Model.Hint, "Click the map for the patrol area (2 so far)", "a corner placed");
        bar.Orders.Picked = null;
        bar.Model.Refresh();
        Assert.True(bar.Model.Hint == null && bar.Model.FieldsVisibility == Visibility.Visible, "the fields back");

        // The name, and the fields' rows kept in place (not new ones under the mouse) as a value changes.
        BarField fuel = bar.Model.Fields.First(f => f.Caps == "FUEL");
        group.Ships[0].Fuel = 0.4;
        Assert.True(sim.Orders.Rename(group, "TF Lancer 1") == null, "renamed");
        bar.Model.Refresh();
        Same(bar.Model.Name, "TF Lancer 1", "renamed");
        Assert.True(ReferenceEquals(fuel, bar.Model.Fields.First(f => f.Caps == "FUEL")) && fuel.Value == "40 %", "the field kept, its value updated");
        NothingLogged("the group followed");
    }

    // Every kind of selection: its name, its line, its five, its buttons; the kind changing in one bar.
    public static void EveryKindOfSelectionHasItsFields()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var bar = new Bar(sim);
        BottomBarViewModel model = bar.Model;
        Assert.True(model.Visibility == Visibility.Collapsed, "nothing selected: the left of the bar hidden");

        BaseDefinition port = PortOf(sim, us, true);
        model.Select(port, null);
        BaseDefinition airfield = state.Definition.ColocatedAirfield(port);
        Assert.True(model.Visibility == Visibility.Visible && model.Name == port.name && model.Line.Contains($" and {airfield.name}"), $"a port: {model.Name}: {model.Line}");
        Same(bar.Caps, "IN PORT AIRCRAFT READY AIRBORNE INCOME", "a port and its airfield");
        Same(bar.Value("INCOME"), $"+{port.income + airfield.income} pts/day", "the two incomes' sum");
        Assert.True(model.FieldsTip.Split('\n').Contains($"Income +{port.income} pts/day") && model.FieldsTip.Split('\n').Contains($"Income +{airfield.income} pts/day"), "each income in the (i)");
        Assert.True(model.AirOpsVisibility == Visibility.Visible && model.PortVisibility == Visibility.Visible && model.DetailsVisibility == Visibility.Collapsed
                    && model.MissionVisibility == Visibility.Collapsed && model.ProfileVisibility == Visibility.Collapsed, "a port's buttons, no profile");

        // An airfield: its aircraft arming.
        BaseDefinition field = state.Definition.bases.First(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == us && state.Squadrons.Any(s => s.BaseId == b.id && s.Airframes.Count > 0 && s.SideId == us && s.AirliftOf == null));
        model.Select(field, null);
        Assert.True(model.PortVisibility == Visibility.Collapsed && model.AirOpsVisibility == Visibility.Visible, "an airfield's buttons");
        Same(bar.Caps.Substring(0, 13), "AIRCRAFT READ", "an airfield");
        Airframe frame = state.Squadrons.First(s => s.BaseId == field.id && s.SideId == us && s.AirliftOf == null && s.Airframes.Any(a => a.Status == AirframeStatus.Ready)).Airframes.First(a => a.Status == AirframeStatus.Ready);
        string ready = bar.Value("READY");
        frame.Status = AirframeStatus.Maintenance;
        model.Refresh();
        Same(bar.Value("READY"), (int.Parse(ready) - 1).ToString(), "an aircraft gone to maintenance, the clock held");
        Assert.True(model.FieldsTip.Contains("Maintenance "), "maintenance in the (i)");

        // An enemy base.
        BaseDefinition enemy = state.Definition.bases.First(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) != us && state.OwnerOf(b.id) != null);
        model.Select(enemy, null);
        Assert.True(model.Line.EndsWith(" · Enemy") && model.AirOpsVisibility == Visibility.Collapsed && model.PortVisibility == Visibility.Collapsed, $"an enemy base: {model.Line}");
        Same(bar.Caps, "TO INVADE", "an enemy base");

        // A group at sea, then a carrier's.
        TaskForce group = Sailing(sim, t => sim.Deck.Carriers(t).Count == 0);
        model.Select(null, group);
        Assert.True(model.ProfileVisibility == Visibility.Visible && model.DetailsVisibility == Visibility.Visible && model.MissionVisibility == Visibility.Visible
                    && model.AirOpsVisibility == Visibility.Collapsed && model.Actions.Count == 0, "a group's buttons");
        Assert.True(model.MissionTip.StartsWith("MISSION: patrol"), model.MissionTip);
        TaskForce carrier = Sailing(sim, t => sim.Deck.Carriers(t).Count > 0);
        model.Select(null, carrier);
        Assert.True(model.AirOpsVisibility == Visibility.Visible && model.AirOpsTip.Contains("carrier's fixed-wing"), "a carrier group's AIR OPS");

        // A landing: its mission first.
        group.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = enemy.id, Point = state.Position(enemy) };
        model.Select(null, group);
        Assert.True(model.Fields[0].Caps == "MISSION" && model.Fields.Count >= 4 && model.Fields.Count <= 5, $"a landing: {bar.Caps}");
        Assert.True(model.Line.Contains($" · invade {enemy.name} · "), $"a landing's line: {model.Line}");
        group.Mission = null;

        // A flight, its RTB; the kind changing clears the group's fields.
        Flight flight = Launched(sim);
        model.Select(null, flight);
        Same(model.Name, flight.Name, "a flight");
        Assert.True(model.Fields.All(f => f.Caps != "AMMO"), $"a flight has none of the group's fields: {bar.Caps}");
        Assert.True(model.Fields[0].Caps == "FUEL" && bar.Value("SPEED") != null, $"a flight: {bar.Caps}");
        Same(bar.Value("FUEL"), $"{100 * flight.FuelNm / flight.MaxFuelNm:0} % · {flight.FuelNm:N0} nm", "its fuel");
        Assert.True(model.Line.StartsWith($"2 × {sim.Catalog.Aircraft(flight.UnitIni).DisplayName} · "), $"a flight's line: {model.Line}");
        Assert.True(model.FieldsTip.Contains($"Loadout {flight.LoadoutName}") || bar.Value("LOADOUT") == flight.LoadoutName, "its loadout");
        // (DETAILS: a flight of ours has its panel too.)
        Assert.True(model.Actions.Count == 1 && model.Actions[0].Label == "RTB" && model.DetailsVisibility == Visibility.Visible && model.AirOpsVisibility == Visibility.Collapsed, "a flight's buttons");
        flight.FuelNm -= flight.MaxFuelNm / 10;
        model.Refresh();
        Same(bar.Value("FUEL"), $"{100 * flight.FuelNm / flight.MaxFuelNm:0} % · {flight.FuelNm:N0} nm", "its fuel with the clock held");

        // A contact, not identified, then identified, then old.
        TaskForce them = EnemyAtSea(sim);
        var contact = new Contact { MoverId = them.Id, Kind = ContactKind.Surface, Position = them.Position, LastSeen = state.Now, Count = 3 };
        state.IntelOf(us).Contacts[them.Id] = contact;
        // ((1.0.1 clean-up: the test was stale, not a fog leak) By now (Launched's half hour and more on the clock) the side's
        // radar sweep holds the Minsk group as a datum (Rework O3: a group held as a datum hides its firm contact everywhere for the player),
        // so the bar stayed hidden and kept the flight's name. A firm fix drops the datum (Detection.SatelliteFix): the contact is planted so.)
        if (DynamicCampaignMod.Core.Intel.ContactMarkers.HeldAsDatum(state, them.Id))
        {
            model.Select(null, them);
            Assert.True(model.Visibility == Visibility.Collapsed, "a group held only as a datum: not shown by its old firm contact");
            state.IntelOf(us).Datums.Remove(them.Id);
        }
        model.Select(null, them);
        Same(model.Name, "Unknown surface contact", "a contact");
        Same(model.Line, "Not identified", "a contact's line");
        Assert.True(model.ProfileVisibility == Visibility.Collapsed && model.Flag == null, "no picture, no flag, not identified");
        Same(bar.Value("SHIPS"), "3", "its count");
        Assert.True(model.MissionVisibility == Visibility.Collapsed && model.DetailsVisibility == Visibility.Collapsed && model.Actions.Count == 0, "a contact: no buttons");
        contact.Identified = true;
        model.Refresh();
        Same(model.Line, "Identified", "identified, the clock held");
        Same(model.Name, them.Name, "its name");
        Assert.True(model.Flag != null, "its flag");
        contact.LastSeen = state.Now.AddHours(-3);
        model.Refresh();
        Same(bar.Value("SEEN"), Core_SeenText(contact, state.Now), "seen 3 h ago");
        Assert.True(bar.Value("COULD BE WITHIN") != null && model.Fields.First(f => f.Caps == "SEEN").Tinted, "how far, its age's colour");

        // Missiles: ours.
        BaseDefinition target = enemy;
        var salvo = new Salvo { Id = 9001, SideId = us, Name = "Viper 1", Weapon = state.TaskForces.SelectMany(t => t.Ships).SelectMany(s => s.Ammo.Keys).First(), Count = 4, BaseId = target.id,
            Position = state.Position(target), LaunchedFrom = state.Position(target), LaunchedAt = state.Now, SpeedKnots = 500, Nation = "USA", UnitIni = flight.UnitIni, Aircraft = 2 };
        state.Salvos.Add(salvo);
        model.Select(salvo);
        Same(model.Name, "Viper 1's missiles", "missiles");
        Assert.True(model.Fields.Count == 5 && model.Fields[0].Caps == "MISSILES", $"missiles: {bar.Caps}");
        Same(bar.Value("AT"), target.name, "their base");
        Assert.True(model.MissionVisibility == Visibility.Collapsed && model.Line.Length == 0 && model.LineVisibility == Visibility.Collapsed, "no line, no buttons");
        Assert.True(model.FieldsTip.Contains("Launched "), "the rest in the (i)");
        state.Salvos.Remove(salvo);
        model.Refresh();
        Assert.True(model.Visibility == Visibility.Collapsed, "arrived: gone");

        // A convoy of ours.
        TaskForce convoy = state.TaskForces.FirstOrDefault(t => t.SideId == us && t.Convoy != null && t.AtSea);
        if (convoy == null)
        {
            convoy = group;
            group.Convoy = new Convoy { FromBaseId = port.id, ToBaseId = port.id, Ships = group.Ships.Count };
            group.Convoy.Cargo.ShipFuelT = 800;
        }
        model.Select(null, convoy);
        Assert.True(model.Line.Contains(" · convoy to ") && bar.Value("CARGO") != null && model.MissionVisibility == Visibility.Collapsed, $"a convoy: {model.Line} {bar.Caps}");

        // Nothing.
        model.Select(null, null);
        Assert.True(model.Visibility == Visibility.Collapsed, "nothing selected");
        NothingLogged("every selection");
    }

    private static string Core_SeenText(Contact contact, DateTime now) => DynamicCampaignMod.Core.Intel.ContactAge.SeenText(contact, now);

    // ((The bottom bar's button stays, and a click raises one line) A port of ours selected, its
    // airfield (drawn with it) fallen to the enemy: AIR OPS stays on the bar; pressed, the field's line is said and nothing opens (as
    // CampaignUI.ShowAirOps refuses it), and the toggle is told to let go although its value never changed. The field ours again: it opens.
    // CampaignUI's own part (the line before any window, the BASE window's row before the window is put away, the map's plane) needs the
    // game, so it is pinned by reading it.
    public static void AirOpsAtAFieldInEnemyHandsSaysSoAndOpensNothing()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = state.Definition.sides.First(s => s.id != us).id;
        BaseDefinition port = PortOf(sim, us, true), airfield = state.Definition.ColocatedAirfield(port);
        Assert.True(state.OwnerOf(airfield.id) == us && DynamicCampaignMod.Core.Sim.AirOpsList.EnemyHeldText(state, airfield) == null && DynamicCampaignMod.Core.Sim.AirOpsList.EnemyHeldText(state, null) == null,
            "(the airfield ours: no line)");
        var said = new List<string>();
        BaseDefinition open = null;
        var model = new BottomBarViewModel(sim, new Pictures(), new Orders(sim), b => open == b,
            (b, wanted) =>
            {
                // (As CampaignUI.SetPanelOpen -> ShowAirOps: the line through the game's alert, no window.)
                if (wanted && DynamicCampaignMod.Core.Sim.AirOpsList.EnemyHeldText(state, b) is string line)
                {
                    said.Add(line);
                    return;
                }
                open = wanted ? b : null;
            },
            () => false, o => { }, m => false, (m, o) => { }, g => false, (g, o) => { }, () => false, o => { }, () => false, (m, o) => { });
        model.Select(port, null);
        Assert.True(model.AirOpsVisibility == Visibility.Visible, "(AIR OPS on the bar of a port with its airfield)");

        state.SetOwner(airfield.id, them);
        model.Refresh();
        Assert.True(state.OwnerOf(port.id) == us && model.AirOpsVisibility == Visibility.Visible, "the airfield lost, the port ours: the button stays");
        var told = new List<string>();
        model.PropertyChanged += (s, e) => told.Add(e.PropertyName);
        model.AirOpsOpen = true;
        Assert.True(!model.AirOpsOpen && open == null, "refused: nothing opened, the toggle not lit");
        Assert.True(told.Contains(nameof(BottomBarViewModel.AirOpsOpen)), $"the pressed toggle told to let go ({string.Join(", ", told)})");
        Same(said.Single(), $"{airfield.name} is in enemy hands: no air operations from it.", "its line");
        model.AirOpsOpen = true;
        Assert.True(said.Count == 2 && !model.AirOpsOpen, "pressed again: the line again");

        state.SetOwner(airfield.id, us);
        model.Refresh();
        model.AirOpsOpen = true;
        Assert.True(open == airfield && model.AirOpsOpen && said.Count == 2, "ours again: AIR OPS opens");

        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = File.ReadAllText(Path.Combine(repo, "src", "UI", "CampaignUI.cs")), layer = File.ReadAllText(Path.Combine(repo, "src", "UI", "Map", "BaseLayer.cs"));
        string show = ui.Substring(ui.IndexOf("private void ShowAirOps(BaseDefinition b, string unitIni)", StringComparison.Ordinal));
        int refused = show.IndexOf("if (OutsideCommand(Core.Sim.AirOpsList.EnemyHeldText(_sim.State, b)))", StringComparison.Ordinal), window = show.IndexOf("WindowService.Show(PanelWindow", StringComparison.Ordinal),
            career = show.IndexOf("Career.OutsideBaseText(", StringComparison.Ordinal);
        Assert.True(career >= 0 && refused > career && window > refused && show.IndexOf("_panelBase = b;", StringComparison.Ordinal) > refused,
            "ShowAirOps: after the lessons' and Career's lines, before the window and before the panel's base is set");
        string row = ui.Substring(ui.IndexOf("_baseScreen = new BaseScreenViewModel(", StringComparison.Ordinal));
        int rowRefused = row.IndexOf("if (OutsideCommand(Core.Sim.AirOpsList.EnemyHeldText(_sim.State, field)))", StringComparison.Ordinal), close = row.IndexOf("CloseBase();", StringComparison.Ordinal);
        Assert.True(rowRefused >= 0 && close > rowRefused && row.IndexOf("ShowAirOps(field, type);", StringComparison.Ordinal) > close, "the BASE window's squadron row: the line before the window is put away");
        Assert.True(layer.Contains("|| !_sim.State.IsPlayerSide(_sim.State.OwnerOf(airfield.id)) && !_sim.State.IsPlayerSide(_sim.State.OwnerOf(port.id)))"),
            "the map's plane: a port of ours with a lost airfield still asks for AIR OPS (its line)");
        NothingLogged("AIR OPS at a lost field");
    }

    // Every button through its command or its two-way property, lit as the window follows; closed behind its back (the window's X); RTB.
    public static void EveryButtonOfTheBarWorks()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var bar = new Bar(sim);
        BottomBarViewModel model = bar.Model;
        // WEATHER and FORMATIONS with nothing selected.
        model.WeatherOpen = true;
        model.ForcesOpen = true;
        Assert.True(bar.Weather && bar.Forces && model.WeatherOpen && model.ForcesOpen, "both open");
        bar.Weather = bar.Forces = false;
        model.Refresh();
        Assert.True(!model.WeatherOpen && !model.ForcesOpen, "closed with their X: the toggles follow");

        TaskForce group = Sailing(sim, t => sim.Deck.Carriers(t).Count > 0);
        model.Select(null, group);
        model.MissionOpen = true;
        Assert.True(bar.Mission && bar.MissionFor == group && model.MissionOpen, "MISSION for the selection");
        model.MissionOpen = false;
        Assert.True(!bar.Mission && !model.MissionOpen, "MISSION closed");
        model.DetailsOpen = true;
        Assert.True(bar.Details && model.DetailsOpen, "DETAILS");
        bar.Details = false;
        model.Refresh();
        Assert.True(!model.DetailsOpen, "DETAILS closed with its X");
        model.AirOpsOpen = true;
        Assert.True(bar.Deck && model.AirOpsOpen, "a carrier's AIR OPS");
        model.AirOpsOpen = false;
        Assert.True(!bar.Deck, "closed");

        BaseDefinition port = PortOf(sim, state.PlayerSideId, true);
        BaseDefinition airfield = state.Definition.ColocatedAirfield(port);
        model.Select(port, null);
        model.PanelOpen = true;
        Assert.True(bar.Panel == port && model.PanelOpen && !model.AirOpsOpen, "PORT: the base screen");
        model.PanelOpen = false;
        model.AirOpsOpen = true;
        Assert.True(bar.Panel == airfield && model.AirOpsOpen && !model.PanelOpen, "AIR OPS: the airfield next to the port");
        bar.Panel = null;
        model.Refresh();
        Assert.True(!model.AirOpsOpen, "AIR OPS follows its window");

        Flight flight = Launched(sim);
        Flight other = Launched(sim, s => s.Id != flight.SquadronId);
        foreach (Flight rest in state.Flights.Where(f => f != flight && f != other).ToList())
            state.Flights.Remove(rest);
        model.Select(null, flight);
        Assert.True(model.MissionVisibility == Visibility.Visible, "a flight's MISSION");
        model.Actions[0].Command.Execute(null);
        Assert.True(flight.Returning, "RTB ordered");
        Assert.True(model.Actions.Count == 0, "going home: no RTB");
        Assert.True(model.Line.Contains(" · returning to "), model.Line);
        // Going home: MISSION's refuel while a tanker may come; the other going home too, with the clock held: none.
        Assert.True(model.MissionVisibility == Visibility.Visible && model.MissionTip.StartsWith("MISSION: refuel from a tanker"), $"going home, a tanker up: {model.MissionTip}");
        sim.Orders.ReturnToBase(other);
        model.Refresh();
        Assert.True(model.MissionVisibility == Visibility.Collapsed, "no tanker left: no MISSION");
        NothingLogged("the buttons");
    }

    public static void MultiplayerBarRtbLeavesNewOrdersAndDiversionsIntact()
    {
        var pair = new FlightDetailsViewModelTests.SharedFlight();
        var owner = new Bar(pair.Host, pair.Link).Model;
        var client = new Bar(pair.Guest).Model;
        owner.Select(null, pair.Live);
        client.Select(null, pair.Copy);
        var local = owner.Actions.Single();
        var remote = client.Actions.Single();

        // A destination can change while both the old and new orders have no mission.
        Assert.True(pair.Host.Missions.LandAtField(pair.Live, pair.Near.id) == null, "alternate field selected");
        pair.Present();
        local.Command.Execute(null);
        remote.Command.Execute(null);
        Assert.True(pair.Sent.Count == 0 && !pair.Live.Returning && !pair.Copy.Returning &&
            pair.Live.Route.Single().Point.Equals(pair.Host.State.Position(pair.Near)) &&
            owner.Actions.Single() != local && client.Actions.Single() != remote, "old RTB preserves the new course");

        local = owner.Actions.Single();
        remote = client.Actions.Single();
        Assert.True(pair.Host.Missions.Search(pair.Live, GeoPoint.Offset(pair.Live.Position, 90, 20)) == null,
            "search issued after the bar was drawn");
        pair.Present();
        local.Command.Execute(null);
        remote.Command.Execute(null);
        local.Command.Execute(null);
        remote.Command.Execute(null);
        Assert.True(pair.Sent.Count == 0 && pair.Live.Mission?.Kind == MissionKind.Search &&
            pair.Copy.Mission?.Kind == MissionKind.Search, "a stale click cannot cancel the search even after redraw");

        local = owner.Actions.Single();
        remote = client.Actions.Single();
        pair.Host.Air.ReturnToBase(pair.Live, "diverted", pair.Near.id);
        local.Command.Execute(null);
        pair.Present();
        remote.Command.Execute(null);
        Assert.True(pair.Sent.Count == 0 && pair.Live.Returning && pair.Live.ReturnReason == "diverted" &&
            pair.Live.LandingBaseId == pair.Near.id && pair.Copy.LandingBaseId == pair.Near.id &&
            owner.Actions.Count == 0 && client.Actions.Count == 0, "RTB cannot replace a diversion already under way");
        NothingLogged("shared bottom bar");
    }

    public static void MultiplayerBarRtbSurvivesMovementButNotReselection()
    {
        var pair = new FlightDetailsViewModelTests.SharedFlight();
        var bar = new Bar(pair.Host, pair.Link).Model;
        bar.Select(null, pair.Live);
        var old = bar.Actions.Single();
        bar.Select(pair.Near, null);
        old.Command.Execute(null);
        Assert.True(!pair.Live.Returning, "a previous selection cannot be recalled");
        bar.Select(null, pair.Live);
        var current = bar.Actions.Single();
        pair.Live.FuelNm -= 1;
        pair.Present();
        bar.Refresh();
        Assert.True(bar.Actions.Single() == current, "fuel alone keeps the button");
        current.Command.Execute(null);
        pair.Present();
        Assert.True(pair.Live.Returning && pair.Copy.Returning && bar.Actions.Count == 0, "fresh RTB on both maps");
        NothingLogged("shared return order");
    }

    // Idle ticks, every selection kind: not a rebuild, not a picture, not a byte. And the minute: one rebuild.
    public static void IdleTicksOfTheBarMakeNothing()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var bar = new Bar(sim);
        BottomBarViewModel model = bar.Model;
        BarIdle(bar, "nothing selected");
        TaskForce group = Sailing(sim, t => sim.Deck.Carriers(t).Count > 0);
        Assert.True(sim.Orders.SetCourse(group, state.Position(PortOf(sim, us, true)), false) == null, "a course");
        model.Select(null, group);
        BarIdle(bar, "a carrier group under way");
        group.Rules = Rules.AvoidContact;
        group.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = group.Position, AreaNm = 50 };
        model.Refresh();
        BarIdle(bar, "on a mission");
        bar.Orders.Picked = group;
        model.Refresh();
        BarIdle(bar, "an area being placed");
        bar.Orders.Picked = null;
        BaseDefinition port = PortOf(sim, us, true);
        model.Select(port, null);
        BarIdle(bar, "a port and its airfield");
        model.Select(state.Definition.bases.First(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) != us), null);
        BarIdle(bar, "an enemy base");
        Flight flight = Launched(sim);
        model.Select(null, flight);
        BarIdle(bar, "a flight");
        sim.Orders.ReturnToBase(flight);
        model.Refresh();
        BarIdle(bar, "a flight going home");
        TaskForce them = EnemyAtSea(sim);
        state.IntelOf(us).Contacts[them.Id] = new Contact { MoverId = them.Id, Kind = ContactKind.Surface, Position = them.Position, LastSeen = state.Now, Count = 3 };
        model.Select(null, them);
        BarIdle(bar, "a contact");
        var salvo = new Salvo { Id = 9001, SideId = us, Name = "Viper 1", Weapon = state.TaskForces.SelectMany(t => t.Ships).SelectMany(s => s.Ammo.Keys).First(), Count = 4, BaseId = port.id, Position = state.Position(port), LaunchedFrom = state.Position(port), LaunchedAt = state.Now, SpeedKnots = 500 };
        state.Salvos.Add(salvo);
        model.Select(salvo);
        BarIdle(bar, "missiles");
        // The next game minute: rebuilt once, then idle again.
        model.Select(null, group);
        int built = model.Rebuilds;
        state.Now = state.Now.AddMinutes(1);
        model.Refresh();
        model.Refresh();
        Assert.True(model.Rebuilds == built + 1, $"one rebuild a game minute ({model.Rebuilds - built})");
        NothingLogged("the idle ticks");
    }

    // In Career: a flight outside his post has no RTB and no MISSION and says whose it is, its checks not repeated on an idle tick; his post moved
    // with the clock held: orders back. The deployment scene up, the clock held: no MISSION.
    public static void InCareerTheBarKeepsToHisCommand()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Flight flight = Launched(sim);
        var bar = new Bar(sim);
        BottomBarViewModel model = bar.Model;
        model.Select(null, flight);
        Assert.True(model.Actions.Count == 1 && model.MissionVisibility == Visibility.Visible, "in Theatre Commander: his");
        bar.Orders.OrdersAllowed = false;
        model.Refresh();
        Assert.True(model.MissionVisibility == Visibility.Collapsed, "the scene up: no MISSION");
        bar.Orders.OrdersAllowed = true;
        model.Refresh();
        state.Mode = CampaignMode.Career;
        CommandTree tree = state.Command;
        CommandNode outside = tree.Nodes.First(node => { tree.PlayerNodeId = node.Id; return node.Level == CommandLevel.Sector && !Career.Commands(state, flight); });
        tree.PlayerNodeId = outside.Id;
        model.Refresh();
        string line = Career.OutsideText(state, flight);
        Assert.True(line != null && model.Line.EndsWith(line) && model.FieldsTip.Contains(line), $"whose it is: {model.Line}");
        Assert.True(model.Actions.Count == 0 && model.MissionVisibility == Visibility.Collapsed, "no RTB, no MISSION");
        BarIdle(bar, "a flight outside his post");
        tree.PlayerNodeId = 0;
        model.Refresh();
        Assert.True(model.Actions.Count == 1 && model.MissionVisibility == Visibility.Visible, "his post gone: his again");
        NothingLogged("Career");
    }

    // (Paused, which is when players plan: a waypoint of a course moved through the real order, the middle one and the first, the
    // count and the ends the same: the arrival on the bar and in the Formation Manager at once.)
    public static void AWaypointMovedWhilePausedShowsAtOnce()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce group = Sailing(sim);
        group.Position = new GeoPoint(20, 135);
        group.SpeedKnots = 15;
        Assert.True(sim.Orders.SetCourse(group, new GeoPoint(21, 137), false) == null, "the first waypoint");
        Assert.True(sim.Orders.SetCourse(group, new GeoPoint(22, 139), true) == null, "the second");
        Assert.True(sim.Orders.SetCourse(group, new GeoPoint(23, 141), true) == null, "the third");
        var bar = new Bar(sim);
        bar.Model.Select(null, group);
        var forces = new ForcesViewModel(sim, new Pictures(), m => { });
        forces.Refresh();
        ForceNode node = forces.Groups.First(g => ReferenceEquals(g.Mover, group));
        DateTime held = state.Now;
        string ships = $"{group.Ships.Count} ships";
        foreach (var (index, to, what) in new[] { (1, new GeoPoint(19, 141), "the middle waypoint"), (0, new GeoPoint(17, 133), "the first waypoint") })
        {
            string before = bar.Value("TO");
            Assert.True(sim.Orders.MoveWaypoint(group, index, to) == null, $"{what} moved");
            double[] hours = Movement.HoursToRoutePoints(group);
            string arrival = TimeText.At(held.AddHours(hours[hours.Length - 1]), held);
            bar.Model.Refresh();
            forces.Refresh();
            Same(bar.Value("TO"), $"last waypoint {arrival}", $"the bar, {what}");
            Assert.True(bar.Value("TO") != before, $"{what}: the arrival moved");
            Assert.True(node.Summary.EndsWith($"waypoint {arrival}"), $"the Formation Manager, {what}: {node.Summary}");
        }
        Assert.True(state.Now == held, "(the clock held)");
        BarIdle(bar, "a long course");
        NothingLogged("the waypoints");
    }

    // ("Escort X": X renamed, a holding group and a flight, the clock held, on both surfaces.)
    public static void ARenamedTargetShowsAtOnce()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce target = Sailing(sim);
        TaskForce group = Sailing(sim);
        Flight flight = Launched(sim);
        group.Mission = new GroupMission { Kind = MissionKind.Escort, TargetId = target.Id, Point = group.Position };
        flight.Mission = new GroupMission { Kind = MissionKind.Cover, TargetId = target.Id, Point = target.Position };
        var bar = new Bar(sim);
        bar.Model.Select(null, group);
        var flightBar = new Bar(sim);
        flightBar.Model.Select(null, flight);
        var forces = new ForcesViewModel(sim, new Pictures(), m => { });
        forces.Refresh();
        ForceNode groupNode = forces.Groups.First(g => ReferenceEquals(g.Mover, group)), flightNode = forces.Groups.First(g => ReferenceEquals(g.Mover, flight));
        Assert.True(sim.Orders.Rename(target, "TF Lancer 2") == null, "renamed");
        bar.Model.Refresh();
        flightBar.Model.Refresh();
        forces.Refresh();
        Assert.True(bar.Model.Line.Contains("escort TF Lancer 2") && bar.Model.FieldsTip.Contains("Mission Escort TF Lancer 2"), $"the bar: {bar.Model.Line}");
        Assert.True(flightBar.Model.Line.Contains("cover TF Lancer 2"), $"the flight's bar: {flightBar.Model.Line}");
        Assert.True(groupNode.Summary.Contains("escort TF Lancer 2") && groupNode.Summary.EndsWith("holding"), $"the Formation Manager: {groupNode.Summary}");
        Assert.True(flightNode.Summary.Contains("cover TF Lancer 2"), $"the flight's row: {flightNode.Summary}");
        ForcesIdle(forces, new Pictures(), "a target named");
        BarIdle(bar, "a target named");
        NothingLogged("the rename");
    }

    // (A port of no income with an airfield of one: the sum, not the first; an enemy flight as a contact; the fog off.)
    public static void AnIncomeOfNothingAContactFlightAndTheFogOff()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var bar = new Bar(sim);
        BottomBarViewModel model = bar.Model;
        BaseDefinition port = PortOf(sim, us, true), airfield = state.Definition.ColocatedAirfield(port);
        int portIncome = port.income, fieldIncome = airfield.income;
        try
        {
            port.income = 0;
            airfield.income = 1;
            model.Select(port, null);
            Same(bar.Value("INCOME"), "+1 pts/day", "the sum, the port's nothing first");
        }
        finally
        {
            port.income = portIncome;
            airfield.income = fieldIncome;
        }

        string them = state.Definition.bases.Select(b => state.OwnerOf(b.id)).First(s => s != null && s != us);
        string type = state.Squadrons.First(s => s.SideId == them && s.Airframes.Count > 0).Airframes[0].UnitIni;
        var raid = new Flight { Id = 99001, Name = "Bear 1", SideId = them, Nation = "USSR", UnitIni = type, Position = new GeoPoint(20, 135), FuelNm = 500, MaxFuelNm = 1000 };
        raid.Airframes.Add(new Airframe { Id = 99002, UnitIni = type });
        raid.Airframes.Add(new Airframe { Id = 99003, UnitIni = type });
        state.Flights.Add(raid);
        var contact = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, Position = raid.Position, LastSeen = state.Now, Count = 2 };
        state.IntelOf(us).Contacts[raid.Id] = contact;
        model.Select(null, raid);
        Same(model.Name, "Unknown aircraft", "an enemy flight under the fog");
        Same(model.Line, "Not identified", "its line");
        Same(bar.Value("AIRCRAFT"), "2", "its count");
        Assert.True(model.ProfileVisibility == Visibility.Collapsed && model.Flag == null && model.MissionVisibility == Visibility.Collapsed && model.Actions.Count == 0, "no picture, flag or buttons");
        BarIdle(bar, "an air contact");

        TaskForce fleet = EnemyAtSea(sim);
        try
        {
            state.Definition.fogOfWar = false;
            model.Select(null, raid);
            Same(model.Name, raid.Name, "the fog off: its name");
            Same(model.Line, "Enemy", "the fog off: its line");
            Same(bar.Value("AIRCRAFT"), "2", "the fog off: aircraft");
            Assert.True(model.ProfileVisibility == Visibility.Visible && model.Flag != null, "the fog off: its picture and flag");
            BarIdle(bar, "the fog off, a flight");
            model.Select(null, fleet);
            Same(model.Name, fleet.Name, "the fog off: a group");
            Same(bar.Value("SHIPS"), fleet.Ships.Count.ToString(), "the fog off: ships");
            BarIdle(bar, "the fog off, a group");
        }
        finally
        {
            state.Definition.fogOfWar = true;
        }
        NothingLogged("the contacts");
    }

    // A closed bar's model made again over the same campaign (a save loaded): the same.
    public static void TheBarComesBackAfterReopening()
    {
        CampaignSim sim = NewSim();
        TaskForce group = Sailing(sim);
        var first = new Bar(sim);
        first.Model.Select(null, group);
        string tip = first.Model.FieldsTip;
        var second = new Bar(sim);
        second.Model.Select(null, group);
        Same(second.Model.FieldsTip, tip, "reopened");
        NothingLogged("reopened");
    }

    // --- The Formation Manager --------------------------------------------------------------------------------------------------------------

    private static ForcesViewModel Forces(CampaignSim sim, Pictures pictures, List<Mover> selected) => new ForcesViewModel(sim, pictures, selected.Add);

    private static void ForcesIdle(ForcesViewModel model, Pictures pictures, string when) =>
        Idle(model, () => model.ListBuilds + model.SummaryBuilds + model.MemberBuilds, () => pictures.Lookups, when);

    public static void TheFormationManagerFollowsItsGroups()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var pictures = new Pictures();
        var selected = new List<Mover>();
        ForcesViewModel model = Forces(sim, pictures, selected);
        int start = state.TaskForces.Count(t => t.SideId == us && t.AtSea && t.Convoy == null) + state.Flights.Count(f => f.SideId == us);
        model.Refresh();
        Assert.True(model.Groups.Count == start, "the groups at sea and flights in the air");
        foreach (TaskForce away in state.TaskForces.Where(t => t.SideId == us && t.AtSea && t.Convoy == null).ToList())
            state.TaskForces.Remove(away);
        foreach (Flight away in state.Flights.Where(f => f.SideId == us).ToList())
            state.Flights.Remove(away);
        model.Refresh();
        Assert.True(model.Groups.Count == 0 && model.EmptyVisibility == Visibility.Visible, "none: the empty line");
        ForcesIdle(model, pictures, "empty");

        TaskForce group = Sailing(sim);
        model.Refresh();
        Assert.True(model.Groups.Count == 1 && model.EmptyVisibility == Visibility.Collapsed, "a group sailed");
        ForceNode node = model.Groups[0];
        string ships = group.Ships.Count == 1 ? "1 ship" : $"{group.Ships.Count} ships";
        Same(node.Name, group.Name, "its name");
        Same(node.Summary, $"{ships} · holding", "holding");
        Assert.True(node.Flag != null && node.Members.Count == group.Ships.Count && node.Members[0].Name == group.Ships[0].Name, "its flag and ships");
        Assert.True(node.Members[0].LeaderVisibility == Visibility.Visible && node.Members.Skip(1).All(m => m.LeaderVisibility == Visibility.Collapsed), "the crown on the leader");
        Assert.True(node.Members.All(m => m.Profile != null && m.SummaryVisibility == Visibility.Collapsed), "ships: a profile, no line under");
        ForcesIdle(model, pictures, "a group");

        // With the clock held: a course, a speed, a mission.
        DateTime held = state.Now;
        BaseDefinition port = PortOf(sim, us, true);
        Assert.True(sim.Orders.SetCourse(group, state.Position(port), false) == null, "a course");
        group.SpeedKnots = 18;
        model.Refresh();
        double[] hours = Movement.HoursToRoutePoints(group);
        string to = group.DestinationPortId != null ? state.Base(group.DestinationPortId).name : "waypoint";
        Same(node.Summary, $"{ships} · 18 kn → {to} {TimeText.At(held.AddHours(hours[hours.Length - 1]), held)}", "under way");
        group.Mission = new GroupMission { Kind = MissionKind.Patrol, Point = group.Position, AreaNm = 50 };
        group.SpeedKnots = 12;
        model.Refresh();
        hours = Movement.HoursToRoutePoints(group);
        Same(node.Summary, $"{ships} · patrol · 12 kn → {to} {TimeText.At(held.AddHours(hours[hours.Length - 1]), held)}", "on patrol, slower");
        ForcesIdle(model, pictures, "under way");

        // A flight added, its aircraft; the group's node kept (the tree keeps what was expanded).
        Flight flight = Launched(sim);
        model.Refresh();
        Assert.True(model.Groups.Count == 2 && ReferenceEquals(model.Groups[0], node), "a flight added, the group's row kept");
        ForceNode air = model.Groups[1];
        string type = sim.Catalog.Aircraft(flight.UnitIni).DisplayName;
        Same(air.Name, flight.Name, "the flight's name");
        Same(air.Summary, $"2 × {type} · {(flight.Route.Count > 0 ? "en route" : "on station")} · fuel {100 * flight.FuelNm / flight.MaxFuelNm:0} %", "a flight");
        Assert.True(air.Members.Count == 2 && air.Members[1].Name == $"{flight.Name}-2" && air.Members[0].Summary == type && air.Members[0].SummaryVisibility == Visibility.Visible
                    && air.Members[0].Profile != null, "its aircraft");
        flight.FuelNm = flight.MaxFuelNm * 0.58;
        model.Refresh();
        Assert.True(air.Summary.EndsWith(" · fuel 58 %"), $"its fuel, the clock held: {air.Summary}");
        sim.Orders.ReturnToBase(flight);
        model.Refresh();
        Assert.True(air.Summary.Contains(" · RTB "), $"going home: {air.Summary}");
        ForcesIdle(model, pictures, "a flight");

        // A ship leaving the group: its members.
        Hull last = group.Ships[group.Ships.Count - 1];
        if (group.Ships.Count > 1)
        {
            group.Ships.Remove(last);
            model.Refresh();
            Assert.True(node.Members.Count == group.Ships.Count, "a ship gone");
            group.Ships.Add(last);
        }

        // Double-click: a group and one of its ships select it on the map.
        node.SelectCommand.Execute(null);
        node.Members[0].SelectCommand.Execute(null);
        air.SelectCommand.Execute(null);
        Assert.True(selected.Count == 3 && selected[0] == group && selected[1] == group && selected[2] == flight, "selected on the map");

        // A game minute, a holding group: nothing to do. A group under way: its arrival.
        state.Now = state.Now.AddMinutes(1);
        int builds = model.SummaryBuilds;
        model.Refresh();
        Assert.True(model.SummaryBuilds == builds + 1, $"the group under way's arrival, the minute it moves ({model.SummaryBuilds - builds})");

        // The flight gone: its row goes; closed and reopened on the same campaign.
        state.Flights.Remove(flight);
        model.Refresh();
        Assert.True(model.Groups.Count == 1, "the flight landed");
        ForcesViewModel again = Forces(sim, pictures, selected);
        again.Refresh();
        Same(again.Groups[0].Summary, node.Summary, "reopened");
        NothingLogged("the Formation Manager");
    }

    // --- The weather panel ------------------------------------------------------------------------------------------------------------------

    private static void WeatherIdle(WeatherViewModel model, string when)
    {
        Idle(model, () => model.TimelineBuilds + model.StormBuilds, () => 0, when);
    }

    public static void TheWeatherPanelKeepsItsContentAndIdles()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var model = new WeatherViewModel(sim);
        int changed = 0;
        model.Changed += () => changed++;
        model.Refresh();
        Assert.True(model.Tiles.Count == WeatherRamps.Layers.Count() && model.Tiles.Count(t => t.Selected) == 1 && model.ZoneLegend.Count > 0 && model.Cells.Count == 25
                    && model.HourLabels.Count == 4 && model.DayLabels.Count > 0 && model.ScaleTicks.Count > 0, "every part of it");
        Same(model.TimeLabel, state.Now.Hour == 0 ? model.TimeLabel : $"Now · {TimeText.At(WeatherTimeline.HourOf(state.Now))}", "now");
        WeatherIdle(model, "at now");

        // The layers, each a tile through its command, the scale following.
        foreach (LayerTile tile in model.Tiles)
        {
            tile.Command.Execute(null);
            Assert.True(tile.Selected && model.Tiles.Count(t => t.Selected) == 1, $"{tile.Name} chosen");
            WeatherScale scale = WeatherRamps.Of(tile.Layer);
            Same(model.ScaleName, string.IsNullOrEmpty(scale.Unit) ? scale.Name.ToUpperInvariant() : $"{scale.Name.ToUpperInvariant()} ({scale.Unit})", "its scale");
            Assert.True(model.ScaleTicks.All(t => t.Margin.Left >= 0 && t.Margin.Left + t.Width <= WeatherViewModel.BarWidth + 0.5f), "the ticks within the bar");
        }

        // The switches.
        bool zones = model.ShowZones;
        model.ShowZones = !zones;
        Assert.True(model.LegendVisibility == (zones ? Visibility.Collapsed : Visibility.Visible), "the legend with the zones");
        model.ShowZones = true;
        model.ShowParticles = !model.ShowParticles;
        model.ShowIsobars = !model.ShowIsobars;
        model.ShowSymbols = !model.ShowSymbols;

        // The timeline: a cell, forecast; play; NOW.
        changed = 0;
        model.Cells[8].Command.Execute(null);
        Assert.True(model.Forecast && model.ForecastVisibility == Visibility.Visible && model.Cells[8].Current && model.Cells.Take(8).All(c => c.Lit && !c.Current) && changed == 1, "a forecast chosen");
        Same(model.TimeLabel, $"Forecast +24 h · {TimeText.At(WeatherTimeline.HourOf(state.Now).AddHours(24))}", "the forecast's moment");
        WeatherIdle(model, "a forecast");
        model.PlayCommand.Execute(null);
        Assert.True(model.Playing && model.PauseVisibility == Visibility.Visible && model.PlayVisibility == Visibility.Collapsed, "playing");
        WeatherIdle(model, "playing, between steps");
        model.Advance(WeatherTimeline.PlaySeconds + 0.01);
        Assert.True(model.Cells[9].Current, "a step");
        model.PlayCommand.Execute(null);
        Assert.True(!model.Playing, "paused");
        model.NowCommand.Execute(null);
        Assert.True(!model.Forecast && model.Cells[0].Current && model.ForecastVisibility == Visibility.Collapsed, "back to now");

        // The hour: once a game hour, the next idle.
        int built = model.TimelineBuilds;
        state.Now = state.Now.AddHours(1);
        model.Refresh();
        model.Refresh();
        Assert.True(model.TimelineBuilds == built + 1, $"the timeline once ({model.TimelineBuilds - built})");
        Same(model.TimeLabel, $"Now · {TimeText.At(WeatherTimeline.HourOf(state.Now))}", "the next hour");
        WeatherIdle(model, "the next hour");
        NothingLogged("the weather panel");
    }

    // A storm appearing, with the panel open: its card, clicked for its track; gone: the track goes with it.
    public static void AStormAppearsOnTheWeatherPanel()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var model = new WeatherViewModel(sim);
        WeatherModel weather = WeatherModel.For(state);
        DateTime start = WeatherTimeline.HourOf(state.Now);
        DateTime calm = Enumerable.Range(0, 24 * 120).Select(h => start.AddHours(h)).First(t => weather.Storms(t).Count == 0 && weather.Storms(t.AddHours(1)).Count > 0);
        state.Now = calm;
        model.Refresh();
        Same(model.StormsHint, "No storms tracked in the theatre now", "calm");
        Assert.True(model.Storms.Count == 0, "no card");
        WeatherIdle(model, "calm");
        state.Now = calm.AddHours(1);
        model.Refresh();
        int count = weather.Storms(state.Now).Count;
        StormCard card = StormCard.Of(weather.Storms(state.Now)[0]);
        Same(model.StormsHint, $"{count} tracked · click one for its track and 72 h forecast", "a storm appeared");
        Assert.True(model.Storms.Count == count && model.Storms[0].Title == card.Title && model.Storms[0].Figures == card.Figures && model.Storms[0].Category == card.Category, "its card");
        Same(model.Storms[0].Moving, card.Moving ?? "just formed", "its motion");
        WeatherIdle(model, "a storm");
        model.Storms[0].Command.Execute(null);
        Assert.True(model.SelectedStorm == model.Storms[0].Id && model.Storms[0].Selected, "its track drawn");
        model.Storms[0].Command.Execute(null);
        Assert.True(model.SelectedStorm == null && !model.Storms[0].Selected, "its track hidden");
        model.Storms[0].Command.Execute(null);
        // Reopened over the same campaign.
        var again = new WeatherViewModel(sim);
        again.Refresh();
        Assert.True(again.Storms.Count == count, "reopened");
        NothingLogged("the storm");
    }

    // --- The views, parsed and laid out ------------------------------------------------------------------------------------------------------

    private static string Ui => Path.Combine(typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value, "src", "UI");

    internal static string Xaml(string name)
    {
        string Read(string file) => Directory.GetFiles(Ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(name), Read);
    }

    private const string LongestName = "South Sea Fleet Landing Squadron Number Eleven of the Long Names";

    // The bar on its plate: 52 high, the screen less the game's log toggle, at 1080p and at 150 %; every kind, the longest names and
    // values; nothing off the screen, nothing cut but what trims; at 1080p the five fields shown, narrow at least three; the right group whole.
    public static void TheBarParsesAndFitsItsRow()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        TaskForce group = Sailing(sim, t => sim.Deck.Carriers(t).Count > 0);
        Flight flight = Launched(sim);
        flight.Name = LongestName;
        // (After the launch's wait: a long course still under way, its five fields.)
        group.Position = new GeoPoint(20, 135);
        Assert.True(sim.Orders.SetCourse(group, new GeoPoint(30, 150), false) == null, "a course");
        sim.Orders.Rename(group, LongestName);
        group.Rules = Rules.AvoidContact;
        group.Mission = new GroupMission { Kind = MissionKind.Rendezvous, TargetId = group.Id, Point = group.Position };
        BaseDefinition port = PortOf(sim, us, true);
        foreach (double width in new[] { 1920.0 - 30, 1920 / 1.5 - 30 })
        {
            var bar = new Bar(sim);
            var root = (FrameworkElement)GUI.ParseXaml(Xaml("BottomBar.xaml"));
            Assert.True(root != null, "parsed");
            root.DataContext = bar.Model;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, 52);
            double time = 0;
            foreach (var (name, select) in new (string, Action)[]
                     {
                         ("a group", () => bar.Model.Select(null, group)), ("a flight", () => bar.Model.Select(null, flight)), ("a port", () => bar.Model.Select(port, null)), ("nothing", () => bar.Model.Select(null, null)),
                     })
            {
                select();
                bar.Model.Refresh();
                bar.Weather = bar.Forces = bar.Mission = name != "nothing";
                bar.Model.Refresh();
                Layout.Settle(view, root, ref time);
                string at = $"{name} at {width}";
                if (name != "nothing")
                    Layout.Check(root, at);
                List<FrameworkElement> buttons = Layout.Descendants(root).OfType<FrameworkElement>().Where(e => (e is ToggleButton || e is Button) && Layout.Shown(e)).ToList();
                Assert.True(buttons.Count >= 2, $"{at}: the buttons");
                foreach (FrameworkElement button in buttons)
                {
                    Point corner = button.TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= 0 && corner.X + button.ActualWidth <= width + 0.5 && corner.Y >= 0 && corner.Y + button.ActualHeight <= 52.5, $"{at}: a button at {corner.X:0},{corner.Y:0} {button.ActualWidth:0}x{button.ActualHeight:0}");
                    TextBlock label = Layout.Descendants(button).OfType<TextBlock>().FirstOrDefault();
                    Assert.True(label != null && label.Text == (string)button.Tag && label.Text.Length > 0, $"{at}: its label ({button.Tag})");
                    Noesis.Path glyph = Layout.Descendants(button).OfType<Noesis.Path>().FirstOrDefault();
                    Assert.True(glyph == null || glyph.Stroke != null, $"{at}: {button.Tag}'s glyph has its button's ink");
                }
                if (name == "nothing")
                    continue;
                List<FrameworkElement> fields = Layout.Descendants(root).OfType<ContentPresenter>().Where(c => c.Content is BarField).Cast<FrameworkElement>().ToList();
                ItemsControl list = Layout.Descendants(root).OfType<ItemsControl>().First(c => c.ItemsSource == bar.Model.Fields);
                double right = list.TranslatePoint(new Point(list.ActualWidth, 0), root).X;
                var first = fields.Where(f => f.TranslatePoint(new Point(0, 0), root).Y < 1).ToList();
                Assert.True(first.All(f => f.TranslatePoint(new Point(f.ActualWidth, 0), root).X <= right + 0.5), $"{at}: the fields within their place");
                Assert.True(first.Count == fields.Count || width < 1500, $"{at}: every field shown at 1080p ({first.Count} of {fields.Count})");
                Assert.True(first.Count >= 3, $"{at}: at least three fields on the bar ({first.Count})");
                ContentControl info = Layout.Descendants(root).OfType<ContentControl>().First(c => c.ToolTip as string == bar.Model.FieldsTip && !(c is ContentPresenter) && Layout.Shown(c));
                Assert.True(info.TranslatePoint(new Point(info.ActualWidth, 0), root).X < list.TranslatePoint(new Point(0, 0), root).X + 0.5, $"{at}: the (i) whole, before the fields");
                Assert.True(Math.Abs(root.ActualHeight - 52) < 0.5, $"{at}: the bar 52 high ({root.ActualHeight})");
                Assert.True(Layout.Descendants(root).OfType<Image>().Any(Layout.Shown), $"{at}: the pictures");
                view.Update(time += 0.1);
            }
        }
        NothingLogged("the bar laid out");
    }

    // The real placement on a real Noesis Grid in the game's child order (with the mod's top bar and strip in): Children[3] the same
    // element (the log toggle's image binds it), the row still 30, the map unmoved, the plate before the toggle and the width of the screen, the bar
    // last and in the first column; a hit on the map's foot is the plate, on the toggle the toggle, above the plate the map.
    public static void TheOverlayGoesIntoTheGamesGrid()
    {
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        var ink = new SolidColorBrush(Color.FromArgb(255, 40, 60, 80));
        var map = new Border { Background = ink };
        Grid.SetColumnSpan(map, 2);
        var toggle = new ToggleButton { Background = ink };
        Grid.SetRow(toggle, 1);
        Grid.SetColumn(toggle, 1);
        var selection = new ContentControl();
        Grid.SetRow(selection, 1);
        var windows = new ItemsControl();
        foreach (UIElement child in new UIElement[] { map, new Border(), new Border(), windows, new ContentControl(), new Rectangle(), selection, toggle })
            root.Children.Add(child);
        var bar = new Grid { Height = 52, VerticalAlignment = VerticalAlignment.Bottom };
        var plate = new Border { Background = ink };
        BottomBarOverlay.Attach(root, bar, plate);
        Assert.True(ReferenceEquals(root.Children[3], windows), "Children[3] the same element");
        Assert.True(root.Children.IndexOf(plate) == root.Children.IndexOf(toggle) - 1, "the plate just before the toggle");
        Assert.True(ReferenceEquals(root.Children[root.Children.Count - 1], bar), "the bar on top");
        View view = GUI.CreateView(root);
        view.SetSize(1000, 720);
        view.Update(0.1);
        Assert.True(Math.Abs(root.RowDefinitions[1].ActualHeight - 30) < 0.5 && root.RowDefinitions[1].Height.IsAbsolute, "the game's row still 30");
        Assert.True(Math.Abs(map.ActualHeight - 690) < 0.5, $"the map unmoved ({map.ActualHeight})");
        Assert.True(Math.Abs(plate.ActualWidth - 1000) < 0.5 && Math.Abs(plate.ActualHeight - 52) < 0.5 && Math.Abs(plate.TranslatePoint(new Point(0, 0), root).Y - 668) < 0.5, "the plate the screen's width at the foot");
        Assert.True(Math.Abs(bar.ActualWidth - 970) < 0.5 && Math.Abs(bar.TranslatePoint(new Point(0, 0), root).Y - 668) < 0.5, "the bar 52 high in the first column");
        Assert.True(Grid.GetRow(bar) == 0 && Grid.GetRowSpan(bar) == 2 && VisualTreeHelper.GetClip(bar) == null, "the bar over the map, not cut by the game's row");
        Assert.True(ReferenceEquals(VisualTreeHelper.HitTest(root, new Point(500, 680)).VisualHit, plate), "the map's foot is the plate");
        Assert.True(ReferenceEquals(VisualTreeHelper.HitTest(root, new Point(985, 680)).VisualHit, plate), "above the toggle, the plate: no notch");
        Assert.True(!ReferenceEquals(VisualTreeHelper.HitTest(root, new Point(985, 705)).VisualHit, plate), "the toggle over the plate");
        Assert.True(ReferenceEquals(VisualTreeHelper.HitTest(root, new Point(500, 660)).VisualHit, map), "above the plate, the map");
        string ui = File.ReadAllText(Path.Combine(Ui, "CampaignUI.cs"));
        string service = File.ReadAllText(Path.Combine(Ui, "Kit", "WindowService.cs"));
        Assert.True(!Regex.IsMatch(ui, @"RowDefinitions\[\d\]\.Height\s*=") && ui.Contains("BottomBarOverlay.Attach(root, _bottomBarView, _bottomPlate);"), "the game's row untouched, the helper used");
        Assert.True(Regex.IsMatch(ui, @"new\[\] \{ _topBarView, _strategyView, _bottomBarView, _bottomPlate") && ui.Contains("_bottomBarView = _bottomPlate ="), "gone on detach");
        Assert.True(Regex.Matches(ui, @"new\[\] \{ _strategyView, _bottomBarView, _bottomPlate \}").Count == 2, "hidden with the scene and back");
        Assert.True(BottomBarOverlay.Height == 52 && BottomBarOverlay.Row == 30 && service.Contains("height = Math.Min(height, view.ActualHeight - BottomBarHeight);"), "windows clear it");
        Assert.True(ui.Contains("WindowService.BottomBarCover);"), "the strip's foot above it");
        Assert.True(Regex.IsMatch(Xaml("BottomBar.xaml"), @"Height=""52"" VerticalAlignment=""Bottom"""), "the view 52 high at the foot");
        foreach (string toggleMethod in new[] { "private void SetForcesOpen(bool open)", "private void SetWeatherOpen(bool open)" })
        {
            string body = ui.Substring(ui.IndexOf(toggleMethod) + toggleMethod.Length, 200);
            Assert.True(Regex.IsMatch(body, @"^\s*\{\s*//[^\n]*\s*if \(Report\.ReportGate\.Refuses\(open, "), $"{toggleMethod}: the report's gate first");
        }
    }

    // (The left strip above the 52 px bar, no scroll: 594 high at the game's UI scale 150 %, 611 at the slider's: the real XAML laid
    // out, every button whole, none over another, the foot's group (Options, the Guide) under the top's.)
    public static void TheLeftStripFitsAboveTheBar()
    {
        foreach (double room in new[] { 594.0, 611.0 })
        {
            var root = (FrameworkElement)GUI.ParseXaml(Xaml("StrategyBar.xaml"));
            Assert.True(root != null, "parsed");
            View view = GUI.CreateView(root);
            view.SetSize(800, (int)room);
            double time = 0;
            Layout.Settle(view, root, ref time);
            var buttons = Layout.Descendants(root).OfType<ToggleButton>().Where(Layout.Shown)
                .Select(b => (Top: b.TranslatePoint(new Point(0, 0), root).Y, b.ActualHeight, Left: b.TranslatePoint(new Point(0, 0), root).X))
                .Where(b => b.Left < 56).OrderBy(b => b.Top).ToList();
            Assert.True(buttons.Count >= 10, $"at {room}: the strip's buttons ({buttons.Count})");
            for (int i = 1; i < buttons.Count; i++)
                Assert.True(buttons[i].Top >= buttons[i - 1].Top + buttons[i - 1].ActualHeight - 0.5, $"at {room}: button {i} at {buttons[i].Top:0} over the one before, to {buttons[i - 1].Top + buttons[i - 1].ActualHeight:0}");
            var last = buttons[buttons.Count - 1];
            Assert.True(last.Top + last.ActualHeight <= room + 0.5, $"at {room}: the foot's last button ends at {last.Top + last.ActualHeight:0}");
        }
        NothingLogged("the strip laid out");
    }

    // The Options window's bare template parses and hosts the page: no frame, no title bar wider than the page.
    public static void TheOptionsPageHasItsOwnBareWindow()
    {
        var page = (FrameworkElement)GUI.ParseXaml(Xaml("StandingOrders.xaml"));
        Assert.True(page != null, "parsed");
        Assert.True(page.Resources["BareWindow"] is ControlTemplate, "its template");
        var window = new HeaderedContentControl { Template = (ControlTemplate)page.Resources["BareWindow"], Content = new Border { Width = 200, Height = 100 } };
        View view = GUI.CreateView(window);
        view.SetSize(400, 300);
        double time = 0;
        Layout.Settle(view, window, ref time);
        Assert.True(Layout.Descendants(window).OfType<Border>().Any(b => b.ActualWidth == 200), "the page shown in it");
        NothingLogged("the bare window laid out");
    }

    // (The new Guide) What GuidePanel.xaml binds above the Guide itself.
    public sealed class GuideHost
    {
        public GuideViewModel Guide { get; set; }
        public Visibility GuideVisibility => Visibility.Visible;
        public string PanelTitle => "Guide";
        public System.Windows.Input.ICommand CloseCommand => null;
    }

    // (The new Guide) Nine topics and the Encyclopedia: each card's link and each See also leads to an entry, every entry has lines, titles are one
    // of a kind; the search finds by title first, says when it finds nothing, and an entry opens by name from under a search that hid it.
    public static void TheGuidesLinksAllLead()
    {
        CampaignSim sim = NewSim();
        var guide = new GuideViewModel(null, sim.State.Definition, sim.State.PlayerSideId);
        Assert.True(guide.Topics.Count == 9 && guide.Tabs.Items.Count == 10, "nine topics and the Encyclopedia");
        GuideEncyclopedia library = guide.Encyclopedia;
        library.Load();
        var titles = new HashSet<string>(library.Entries.Select(e => e.Title), StringComparer.OrdinalIgnoreCase);
        Assert.True(titles.Count == library.Entries.Count, "each title once");
        foreach (GuideEntry entry in library.Entries)
        {
            Assert.True(entry.Blocks.Count > 0, $"{entry.Title}: its lines");
            string lost = string.Join(", ", entry.SeeAlsoTitles.Where(t => !titles.Contains(t)));
            Assert.True(lost == "", $"{entry.Title}: See also leads nowhere: {lost}");
        }
        foreach (GuidePage page in guide.AllPages())
        {
            Assert.True(page.Cards.Count == 6 || page.Steps.Count > 0, $"{page.Title}: its cards or steps");
            foreach (GuideCard card in page.Cards)
                Assert.True(titles.Contains(card.Entry), $"{page.Title}, {card.Title}: no entry {card.Entry}");
        }
        library.Find = "lane quality";
        Assert.True(library.Rows.Count > 0 && library.Rows[0].Title == "Lane quality" && library.Entry.Title == "Lane quality", $"search: {library.Rows.FirstOrDefault()?.Title}");
        library.Find = "zzzzqq";
        Assert.True(library.Rows.Count == 0 && library.EmptyVisibility == Visibility.Visible && library.CountText == "0 entries", "nothing found");
        Assert.True(library.Open("Bases fight") && library.Entry.Title == "Bases fight" && library.Find == "" && library.Rows.Any(r => r.Title == "Bases fight"), "opened by name");
        Assert.True(library.Rows.Single(r => r.Title == "Bases fight").BarVisibility == Visibility.Visible, "its row lit");
        NothingLogged("the Guide's links");
    }

    // (The Guide's rewrite: the text rewritten, the shape kept, the long entries cut) The text stays short: no Encyclopedia
    // paragraph, bullet, legend, step or example over 420 characters, no entry over 16 blocks (a table's rows aside), no card's text over 260.
    public static void TheGuideStaysShort()
    {
        // (Every campaign's, as each reads its own words from campaign.json "texts", for its first playable side.)
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            var guide = new GuideViewModel(null, campaign, campaign.PlayerSide(null).id);
            guide.Encyclopedia.Load();
            foreach (GuideEntry entry in guide.Encyclopedia.Entries)
            {
                int blocks = entry.Blocks.Count(b => b.Kind != GuideBlock.Kinds.Row && b.Kind != GuideBlock.Kinds.Head);
                Assert.True(blocks <= 16, $"{id}, {entry.Title}: {blocks} blocks");
                foreach (GuideBlock block in entry.Blocks.Where(b => b.Kind != GuideBlock.Kinds.Row && b.Kind != GuideBlock.Kinds.Head))
                    Assert.True((block.Text ?? "").Length <= 420, $"{id}, {entry.Title}: {(block.Text ?? "").Length} characters in \"{block.Text?.Substring(0, System.Math.Min(60, block.Text.Length))}...\"");
            }
            foreach (GuidePage page in guide.AllPages())
            {
                foreach (GuideCard card in page.Cards)
                    Assert.True(card.Text.Length <= 260, $"{id}, {page.Title}, {card.Title}: {card.Text.Length} characters");
                foreach (GuideStep step in page.Steps)
                    Assert.True(step.Text.Length <= 260, $"{id}, {page.Title}, step {step.Number}: {step.Text.Length} characters");
            }
        }
        NothingLogged("the Guide's lengths");
    }

    // (The new Guide) Every page and entry laid out at 1080p and at the game's UI scale 150 %, the real XAML: nothing cut, no word off its picture.
    public static void TheGuideLaysOut()
    {
        CampaignSim sim = NewSim();
        foreach ((int width, int height) in new[] { (1856, 1006), (1216, 646) })
        {
            var guide = new GuideViewModel(null, sim.State.Definition, sim.State.PlayerSideId);
            var root = (FrameworkElement)GUI.ParseXaml(Xaml("GuidePanel.xaml"));
            Assert.True(root != null, "parsed");
            root.DataContext = new GuideHost { Guide = guide };
            View view = GUI.CreateView(root);
            view.SetSize(width, height);
            guide.Opened();
            double time = 0;
            foreach (PanelTab tab in guide.Tabs.Items.Take(9))
            {
                guide.Tabs.Choose(tab);
                Layout.Settle(view, root, ref time);
                Layout.Check(root, $"{tab.Name} at {width}");
                foreach (TextBlock label in Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && t.DataContext is GuideLabel))
                {
                    var place = ((GuideLabel)label.DataContext).Place;
                    Assert.True(place.Left + label.ActualWidth <= 520.5 && place.Top + label.ActualHeight <= 190.5, $"{tab.Name}: \"{label.Text}\" off its picture");
                }
                if (width == 1856)
                    Assert.True(Layout.Descendants(root).OfType<ScrollViewer>().First(s => s.Name == "PanelScroll").ExtentHeight <= height - 26 + 0.5, $"{tab.Name}: a page fits 1080p without scrolling");
            }
            guide.Tabs.Choose(guide.Library.Tab);
            foreach (GuideEntry entry in guide.Encyclopedia.Entries)
            {
                guide.Encyclopedia.Open(entry.Title);
                Layout.Settle(view, root, ref time);
                Layout.Check(root, $"{entry.Title} at {width}");
            }
        }
        NothingLogged("the Guide laid out");
    }

    // A contact sheet of the Guide's pages as HTML, for a look at the drawings outside the game: set GUIDE_SHEET to a file to write it.
    public static void TheGuideSheet()
    {
        string file = Environment.GetEnvironmentVariable("GUIDE_SHEET");
        if (string.IsNullOrEmpty(file))
            return;
        string Colour(Brush brush) => brush is SolidColorBrush solid
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "rgba({0:0},{1:0},{2:0},{3:0.##})", solid.Color.R, solid.Color.G, solid.Color.B, solid.Color.A / 255.0) : "none";
        CampaignSim sim = NewSim();
        var guide = new GuideViewModel(null, sim.State.Definition, sim.State.PlayerSideId);
        var html = new System.Text.StringBuilder("<!doctype html><meta charset=utf-8><body style='background:#222;font:13px Roboto,Arial;color:#b4b9bf;margin:12px'>");
        foreach (GuidePage page in guide.AllPages())
        {
            html.Append($"<h2 style='color:#fff;font-weight:300;font-size:26px;margin:14px 0 2px'>{page.Title}</h2><div style='margin-bottom:10px'>{page.Intro}</div><div style='display:grid;grid-template-columns:repeat(3,1fr);gap:12px'>");
            foreach (GuideCard card in page.Cards)
            {
                html.Append("<div style='border:1px solid #3f4147;background:#26282c'><svg viewBox='0 0 520 190' style='display:block;width:100%'>");
                html.Append($"<rect width=520 height=190 fill='{Colour(card.Picture.Back)}'/>");
                foreach (GuideShape shape in card.Picture.Shapes)
                    html.Append($"<path d='{shape.Source}' fill='{(shape.Fill == null ? "none" : Colour(shape.Fill))}' stroke='{(shape.Stroke == null ? "none" : Colour(shape.Stroke))}' stroke-width='{shape.Thickness}' stroke-dasharray='{shape.Dashes}' stroke-linecap=round stroke-linejoin=round />");
                foreach (GuideLabel label in card.Picture.Labels)
                {
                    bool centre = label.Align == TextAlignment.Center, right = label.Align == TextAlignment.Right;
                    double x = label.Place.Left + (centre ? label.Width / 2 : right ? label.Width : 0);
                    html.Append($"<text x='{x}' y='{label.Place.Top + label.Size}' fill='{Colour(label.Ink)}' font-size='{label.Size}' text-anchor='{(centre ? "middle" : right ? "end" : "start")}'>{label.Text}</text>");
                }
                html.Append("</svg>");
                html.Append($"<div style='padding:10px 14px'><div style='font-size:15px;font-weight:bold;color:#ddd;margin-bottom:5px'>{card.Title}</div>{card.Text}<div style='color:#d5a876;font-size:12px;margin-top:8px'>{card.LinkText}</div></div></div>");
            }
            html.Append("</div>");
        }
        File.WriteAllText(file, html.ToString());
    }

    // The Formation Manager at its default size and narrowest, groups expanded, the longest names: nothing cut but what trims.
    public static void TheFormationManagerLaysOut()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce group = Sailing(sim);
        sim.Orders.Rename(group, LongestName);
        Assert.True(sim.Orders.SetCourse(group, state.Position(PortOf(sim, state.PlayerSideId, true)), false) == null, "a course");
        Flight flight = Launched(sim);
        var model = new ForcesViewModel(sim, new Pictures(), m => { });
        model.Refresh();
        foreach (var (width, height) in new[] { (320.0, 300.0), (200.0, 100.0), (400.0, 800.0) })
        {
            var root = (FrameworkElement)GUI.ParseXaml(Xaml("Forces.xaml"));
            Assert.True(root != null, "parsed");
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(view, root, ref time);
            foreach (TreeViewItem item in Layout.Descendants(root).OfType<TreeViewItem>().ToList())
                item.IsExpanded = true;
            Layout.Settle(view, root, ref time);
            string at = $"{width} x {height}";
            Layout.Check(root, at);
            List<TreeViewItem> items = Layout.Descendants(root).OfType<TreeViewItem>().Where(Layout.Shown).ToList();
            Assert.True(items.Count > model.Groups.Count, $"{at}: the groups and their members ({items.Count})");
            TextBlock summary = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == model.Groups[0].Summary);
            Assert.True(summary.TranslatePoint(new Point(summary.ActualWidth, 0), root).X <= width + 0.5, $"{at}: the summary within the window");
            Assert.True(Layout.Descendants(root).OfType<ToggleButton>().Any(t => t.IsChecked == true), $"{at}: the chevrons");
        }
        NothingLogged("the Formation Manager laid out");
    }

    // ((1.0.1 rq-formation) In Career: his groups first under "YOUR COMMAND · n", ringed orange (task forces, as the map rings
    // them), the allied AI's under "ALLIED · n", unringed; the headings no groups (no double-click, no members); a group handed out of his command
    // moves section; idle ticks make nothing; laid out at the window's sizes with the headings and rings, nothing cut.
    public static void TheFormationManagerSplitsHisCommandInCareer()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce his = Sailing(sim);
        TaskForce allied = Sailing(sim, t => t != his);
        Flight flight = Launched(sim);
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        Assert.True(Career.SetPlayerNode(state, state.Command.NodeOf(his.Id), tell: false) == null && Career.Commands(state, his) && !Career.Commands(state, allied),
                    "(his post: one task force; the other the allies')");
        var pictures = new Pictures();
        var selected = new List<Mover>();
        ForcesViewModel model = Forces(sim, pictures, selected);
        model.Refresh();
        int alliedCount = state.TaskForces.Count(t => t.SideId == state.PlayerSideId && t.AtSea && t.Convoy == null && !Career.Commands(state, t))
                          + state.Flights.Count(f => f.SideId == state.PlayerSideId && !Career.Commands(state, f));
        int ownCount = state.TaskForces.Count(t => t.SideId == state.PlayerSideId && t.AtSea && t.Convoy == null && Career.Commands(state, t))
                       + state.Flights.Count(f => f.SideId == state.PlayerSideId && Career.Commands(state, f));
        Assert.True(model.Groups[0].HeadingVisibility == Visibility.Visible && model.Groups[0].Name == $"YOUR COMMAND · {ownCount}" && ReferenceEquals(model.Groups[1].Mover, his),
                    $"his command first: {string.Join(" / ", model.Groups.Select(g => g.Name))}");
        ForceNode alliedHead = model.Groups.Single(g => g.Heading && g.Name.StartsWith("ALLIED"));
        int at = model.Groups.IndexOf(alliedHead);
        Assert.True(alliedHead.Name == $"ALLIED · {alliedCount}" && model.Groups.Skip(at + 1).All(g => !g.Heading && !Career.Commands(state, g.Mover))
                    && model.Groups.Skip(1).Take(at - 1).All(g => !g.Heading && Career.Commands(state, g.Mover)), "the allies' after, under their heading");
        Assert.True(model.Groups[1].RingVisibility == Visibility.Visible && model.Groups.Where(g => !g.Heading && !ReferenceEquals(g.Mover, his) && g.Mover is TaskForce t && !Career.Commands(state, t))
                        .All(g => g.RingVisibility == Visibility.Collapsed) && model.Groups.Where(g => g.Mover is Flight).All(g => g.RingVisibility == Visibility.Collapsed),
                    "his task force ringed; the allies' and the flights not");
        Assert.True(model.Groups.Where(g => g.Heading).All(g => g.Members.Count == 0 && g.SelectCommand == null && g.RowVisibility == Visibility.Collapsed), "the headings: no group");
        ForcesIdle(model, pictures, "career split");

        // Laid out, expanded, at the window's sizes.
        foreach (var (width, height) in new[] { (320.0, 300.0), (200.0, 100.0), (400.0, 800.0) })
        {
            var root = (FrameworkElement)GUI.ParseXaml(Xaml("Forces.xaml"));
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(view, root, ref time);
            foreach (TreeViewItem item in Layout.Descendants(root).OfType<TreeViewItem>().ToList())
                item.IsExpanded = true;
            Layout.Settle(view, root, ref time);
            string where = $"career {width} x {height}";
            Layout.Check(root, where);
            TextBlock head = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == model.Groups[0].Name);
            Ellipse ring = Layout.Descendants(root).OfType<Ellipse>().First(Layout.Shown);
            TextBlock name = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == his.Name && t.FontWeight == FontWeights.Bold);
            Assert.True(head.TranslatePoint(new Point(0, 0), root).X < name.TranslatePoint(new Point(0, 0), root).X - 10
                        && ring.TranslatePoint(new Point(0, 0), root).X < name.TranslatePoint(new Point(0, 0), root).X, $"{where}: the heading at the left, the ring before the name");
        }

        // Out of his command: the group moves to the allies.
        Assert.True(Career.SetPlayerNode(state, state.Command.NodeOf(allied.Id), tell: false) == null, "(his post now the other)");
        model.Refresh();
        Assert.True(ReferenceEquals(model.Groups[1].Mover, allied) && model.Groups[1].RingVisibility == Visibility.Visible
                    && model.Groups.First(g => ReferenceEquals(g.Mover, his)).RingVisibility == Visibility.Collapsed, "the sections follow his post");
        // In Theatre Commander: one list as before.
        state.Mode = CampaignMode.TheatreCommander;
        model.Refresh();
        Assert.True(model.Groups.All(g => !g.Heading && g.RingVisibility == Visibility.Collapsed), "Theatre Commander: no headings, no rings");
        NothingLogged("the Formation Manager in Career");
    }

    public static void TheWeatherPanelLaysOut()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var model = new WeatherViewModel(sim);
        WeatherModel weather = WeatherModel.For(state);
        DateTime start = WeatherTimeline.HourOf(state.Now);
        state.Now = Enumerable.Range(0, 24 * 120).Select(h => start.AddHours(h)).First(t => weather.Storms(t).Count > 0);
        model.ShowZones = true;
        model.Refresh();
        var root = (FrameworkElement)GUI.ParseXaml(Xaml("WeatherPanel.xaml"));
        Assert.True(root != null, "parsed");
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize(316, 900);
        double time = 0;
        foreach (LayerTile tile in model.Tiles)
        {
            tile.Command.Execute(null);
            Layout.Settle(view, root, ref time);
            Layout.Check(root, tile.Name);
        }
        model.Cells[8].Command.Execute(null);
        Layout.Settle(view, root, ref time);
        Layout.Check(root, "a forecast");
        Assert.True(Math.Abs(root.ActualWidth - WeatherViewModel.BarWidth) < 1, $"the panel's width is the model's bars' ({root.ActualWidth})");
        NothingLogged("the weather panel laid out");
    }

    // Every {Binding} of the three views, includes put in, a public member of the type it reads, each element against its own data context; a
    // binding by RelativeSource reads an element, not the model.
    public static void EveryBindingOfTheToolsExists()
    {
        foreach (var (file, model) in new[] { ("BottomBar.xaml", typeof(BottomBarViewModel)), ("Forces.xaml", typeof(ForcesViewModel)), ("WeatherPanel.xaml", typeof(WeatherViewModel)),
                     ("Merge.xaml", typeof(DynamicCampaignMod.UI.Merge.MergeViewModel)), ("Formation.xaml", typeof(DynamicCampaignMod.UI.Formation.FormationViewModel)) })
        {
            XElement view = XDocument.Parse(Xaml(file)).Root;
            string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
            var templates = view.Descendants().Where(e => (e.Name.LocalName == "DataTemplate" || e.Name.LocalName == "HierarchicalDataTemplate") && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
            var missing = new List<string>();
            var read = new HashSet<string>();
            int bindings = 0;
            Type Item(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
            string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
            bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("RelativeSource");
            string Static(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

            Type Resolve(Type at, string path, string where)
            {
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

            void Walk(XElement e, Type at, string where)
            {
                string local = e.Name.LocalName;
                if (local.EndsWith(".Resources"))
                    return;
                foreach (XAttribute attribute in e.Attributes())
                {
                    if (!Bound(attribute.Value) || PathOf(attribute.Value).Length == 0)
                        continue;
                    bindings++;
                    Type type = Resolve(at, PathOf(attribute.Value), $"{where}/{local}.{attribute.Name.LocalName}");
                    if (attribute.Name.LocalName == "ItemsSource")
                    {
                        string key = Static(e.Attribute("ItemTemplate")?.Value);
                        XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName.EndsWith(".ItemTemplate"))?.Elements().FirstOrDefault();
                        XElement template = key.Length > 0 ? templates.GetValueOrDefault(key) : inline;
                        if (template != null && Item(type) != null)
                        {
                            read.Add(key.Length > 0 ? key : $"{where}/{attribute.Value}");
                            // A hierarchical template's own ItemsSource read against its item.
                            if (template.Name.LocalName == "HierarchicalDataTemplate")
                                Walk(new XElement(template.Name.Namespace + "ItemsControl", template.Attributes().Where(a => a.Name.LocalName != "Key" && !a.IsNamespaceDeclaration)), Item(type), key);
                            foreach (XElement child in template.Elements())
                                Walk(child, Item(type), key);
                        }
                    }
                }
                foreach (XElement child in e.Elements())
                    if (!child.Name.LocalName.EndsWith(".ItemTemplate"))
                        Walk(child, at, where);
            }

            Walk(view, model, file);
            Assert.True(missing.Count == 0, $"{file}: bindings with no public property: {string.Join("; ", missing.Distinct())}");
            Assert.True(bindings >= 8, $"{file}: bindings read ({bindings})");
            if (file == "BottomBar.xaml")
                Assert.True(read.Any(r => r.Contains("{Binding Fields}")), "the fields' template read");
            if (file == "Forces.xaml")
                Assert.True(read.Contains("ForcesGroup") && read.Contains("ForcesMember"), "the tree's templates read");
        }
    }

    // No hard-coded colour left in the three views, no 10 px but the bar's small button labels.
    public static void TheToolsUseTheSharedBrushes()
    {
        foreach (string file in new[] { "BottomBar.xaml", "Forces.xaml", "WeatherPanel.xaml", "Merge.xaml", "Formation.xaml" })
        {
            string text = File.ReadAllText(Directory.GetFiles(Ui, file, SearchOption.AllDirectories).First());
            text = Regex.Replace(text, "<!--.*?-->", "", RegexOptions.Singleline);
            Assert.True(!Regex.IsMatch(text, "#[0-9A-Fa-f]{6,8}"), $"{file}: no hard-coded colour");
            Assert.True(Regex.Matches(text, "FontSize\" Value=\"10\"|FontSize=\"10\"").Count == (file == "BottomBar.xaml" ? 1 : 0), $"{file}: 10 px");
        }
    }
}
