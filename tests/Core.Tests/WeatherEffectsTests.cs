using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework C3) The weather's effects on the campaign map,
// both sides alike (Sim/WeatherRules, Sim/WeatherEffects): decks close in a typhoon or at sea state 8+, fields in a typhoon only, no
// launches nor landings there, flights recalled and diverted, reopened; ship speed caps by sea state at the slowest member's, patrol craft
// kept in port at sea state 7+ (the player's order waits), submerged submarines not slowed; detection cut by fog, rain and the sea; the
// route's weather, its warning and its red stretches. Each with the weather pinned (WeatherEffects.Sample), the model's own left out.
internal static class WeatherEffectsTests
{
    private const string Eagle = "usaf_f-15c", Tomcat = "usn_f-14a";
    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);
    private static readonly GeoPoint Kadena = new GeoPoint(26.36, 127.77);

    // A catalogue as the fixed one, a missile boat ("_ptg_": the Type 024, a test's "jmsdf_ptg_test") of 80 t: a patrol craft (Commander's
    // PatrolCraftTonnes, 1,200 t), the rest as FixedCatalog has them (4,000 t escorts, 80,000 t carriers).
    internal sealed class SmallCraftCatalog : IUnitCatalog
    {
        private readonly FixedCatalog _inner = new FixedCatalog();
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            if (unitIni.Contains("_ptg_"))
                spec.DisplacementT = 80;
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => unitIni.Contains("_ptg_") ? 36 : unitIni.Contains("_cv") ? 30 : _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    private static CampaignSim NewSim(IUnitCatalog catalog = null)
    {
        catalog ??= new SmallCraftCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Weather.Sample = Calm;
        return sim;
    }

    private static WeatherSample Calm(GeoPoint p, DateTime utc) => new WeatherSample { Point = p, Utc = utc, SeaState = 2, WindKnots = 8, CloudIndex = 2 };

    private static Func<GeoPoint, DateTime, WeatherSample> SeaState(int seaState) =>
        (p, utc) => new WeatherSample { Point = p, Utc = utc, SeaState = seaState, WindKnots = 10 + 5 * seaState };

    // A typhoon (sea state 10) within `nm` of `centre`, calm elsewhere.
    private static Func<GeoPoint, DateTime, WeatherSample> TyphoonAt(GeoPoint centre, double nm, string label = "Typhoon Test") =>
        (p, utc) => GeoPoint.DistanceNm(p, centre) <= nm
            ? new WeatherSample { Point = p, Utc = utc, SeaState = 10, WindKnots = 60, Typhoon = true, StormLabel = label, Rain = true, HeavyRain = true, CloudIndex = 7 }
            : Calm(p, utc);

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    private static string Fine(CampaignSim sim) => string.Join("; ", StateInvariants.Check(sim.State));

    // A group of `units` of a side at sea in the open Sea of Japan, sailing east.
    private static TaskForce AtSea(CampaignSim sim, string side, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Test group {units.Length}", SideId = side, Position = OpenSea };
        foreach (string unit in units)
            group.Ships.Add(new Hull { Id = sim.State.NextId(), Name = unit, UnitIni = unit, Fuel = 1 });
        group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
        group.Route.Add(new RoutePoint { Point = GeoPoint.Offset(OpenSea, 90, 600), IsWaypoint = true });
        sim.State.TaskForces.Add(group);
        return group;
    }

    // --- The rules -------------------------------------------------------------------------------------------------------------------

    // The rules read the C2 zones' thresholds: a deck closes at sea state 8+ or in a typhoon, a field in a typhoon only (not at sea state
    // 12 without one), patrol craft stay in port at 7+; the caps are the sea-state table.
    public static void TheRulesAreTheZonesThresholdsAndTheTable()
    {
        var ss7 = new WeatherSample { SeaState = 7 };
        var ss8 = new WeatherSample { SeaState = 8 };
        var ss12 = new WeatherSample { SeaState = 12 };
        var typhoon = new WeatherSample { SeaState = 8, Typhoon = true, StormLabel = "Typhoon Kit" };
        Assert.True(!WeatherRules.DeckClosed(ss7) && WeatherRules.DeckClosed(ss8) && WeatherRules.DeckClosed(typhoon), "decks: sea state 8+ or a typhoon");
        Assert.True(WeatherRules.DeckClosed(ss8) == WeatherZones.DecksClosed(ss8) && WeatherRules.PatrolCraftStayInPort(ss7) == WeatherZones.PatrolInPort(ss7), "the zones' own tests");
        Assert.True(!WeatherRules.FieldClosed(ss12) && WeatherRules.FieldClosed(typhoon), "fields: a typhoon only");
        Assert.True(WeatherRules.PatrolCraftStayInPort(ss7) && !WeatherRules.PatrolCraftStayInPort(new WeatherSample { SeaState = 6 }), "patrol craft in port at 7+");
        Assert.True(WeatherRules.ClosedBy(typhoon) == "Typhoon Kit" && WeatherRules.ClosedBy(ss8) == "sea state 8", WeatherRules.ClosedBy(ss8));
        var k = WeatherRules.SeaKeeping.PatrolCraft;
        Assert.True(double.IsInfinity(WeatherRules.CapKnots(k, 4)) && WeatherRules.CapKnots(k, 5) == 25 && WeatherRules.CapKnots(k, 6) == 15 && WeatherRules.CapKnots(k, 7) == 8 && WeatherRules.CapKnots(k, 11) == 8, "patrol craft 25/15/8");
        k = WeatherRules.SeaKeeping.Escort;
        Assert.True(double.IsInfinity(WeatherRules.CapKnots(k, 6)) && WeatherRules.CapKnots(k, 7) == 22 && WeatherRules.CapKnots(k, 8) == 15 && WeatherRules.CapKnots(k, 10) == 15, "escorts 22/15");
        k = WeatherRules.SeaKeeping.Capital;
        Assert.True(double.IsInfinity(WeatherRules.CapKnots(k, 7)) && WeatherRules.CapKnots(k, 8) == 18 && WeatherRules.CapKnots(k, 12) == 18, "capital ships 18 at 8+");
        Assert.True(double.IsInfinity(WeatherRules.CapKnots(WeatherRules.SeaKeeping.Submerged, 12)), "submerged submarines never slowed");
    }

    // A hull's keeping: an 80 t missile boat is a patrol craft, a frigate an escort, a carrier a capital ship, a big auxiliary (a 15,000 t
    // merchant) capital, a submarine submerged.
    public static void HullsKeepTheSeaByTheirClass()
    {
        CampaignSim sim = NewSim();
        WeatherRules.SeaKeeping Of(string unit) => WeatherRules.KeepingOf(sim.State, sim.Catalog, new Hull { UnitIni = unit });
        Assert.True(Of("plan_ptg_type_024") == WeatherRules.SeaKeeping.PatrolCraft, "missile boat");
        Assert.True(Of("usn_ff_knox_84") == WeatherRules.SeaKeeping.Escort, "frigate");
        Assert.True(Of("usn_cv_kitty_hawk") == WeatherRules.SeaKeeping.Capital, "carrier");
        Assert.True(Of("jmsdf_ss_yushio") == WeatherRules.SeaKeeping.Submerged && Of("usn_ssn_los_angeles") == WeatherRules.SeaKeeping.Submerged, "diesel and nuclear boats: submerged");
    }

    // --- Ship speeds -----------------------------------------------------------------------------------------------------------------

    // A group sails at its slowest member's cap where it is: escorts 22 at sea state 7, 15 at 8; a carrier group at 8 at the escorts' 15
    // (her own cap 18); a carrier alone 18; the ETA (6x on the map) follows, the speed shown says why; a group slower than the cap is
    // shown as it is; submarines not slowed at sea state 9; both sides alike (the AI's group too).
    public static void GroupsSailAtTheirSlowestMembersCap()
    {
        CampaignSim sim = NewSim();
        TaskForce escorts = AtSea(sim, "blue", "usn_ff_knox_84", "usn_ff_knox_84");
        TaskForce carrier = AtSea(sim, "blue", "usn_cv_kitty_hawk", "usn_ff_knox_84");
        TaskForce alone = AtSea(sim, "blue", "usn_cv_kitty_hawk");
        TaskForce boats = AtSea(sim, "red", "sov_ss_kilo", "sov_ss_kilo");
        TaskForce red = AtSea(sim, "red", "plan_dd_luda1");
        sim.Weather.Sample = SeaState(7);
        sim.Weather.UpdateCaps();
        Assert.True(Movement.SpeedOf(escorts) == 20 && Movement.SpeedText(escorts) == "20 kn", $"20 kn escorts under a 22 kn cap: as they are ({Movement.SpeedText(escorts)})");
        escorts.SpeedKnots = 28;
        Assert.True(Movement.SpeedOf(escorts) == 22 && Movement.SpeedText(escorts) == "22 kn (heavy seas)", Movement.SpeedText(escorts));
        Assert.True(Movement.SpeedOf(alone) == 30, $"a carrier at sea state 7: not slowed ({Movement.SpeedOf(alone)})");
        sim.Weather.Sample = SeaState(8);
        sim.Weather.UpdateCaps();
        Assert.True(Movement.SpeedOf(escorts) == 15 && Movement.SpeedOf(alone) == 18, $"sea state 8: escorts 15, a carrier 18 ({Movement.SpeedOf(escorts)}, {Movement.SpeedOf(alone)})");
        Assert.True(Movement.SpeedOf(carrier) == 15, $"a carrier with an escort: the escort's 15 ({Movement.SpeedOf(carrier)})");
        Assert.True(Movement.SpeedOf(red) == 15, "the AI's escorts too");
        double[] eta = Movement.HoursToRoutePoints(escorts);
        Assert.InRange(eta[0], 600 / (15.0 * Movement.ShipMapFactor) - 0.01, 600 / (15.0 * Movement.ShipMapFactor) + 0.01, "the ETA at 6 x 15 kn");
        Assert.InRange(Movement.Advance(escorts, 1), 15 * Movement.ShipMapFactor - 0.1, 15 * Movement.ShipMapFactor + 0.1, "and it sails it");
        sim.Weather.Sample = SeaState(9);
        sim.Weather.UpdateCaps();
        Assert.True(Movement.SpeedOf(boats) == boats.SpeedKnots && !Movement.HeldByWeather(boats), "submarines: not slowed");
        sim.Weather.Sample = Calm;
        sim.Weather.UpdateCaps();
        Assert.True(Movement.SpeedOf(escorts) == 28 && escorts.WeatherKnots == 0, "the sea down: its own speed again");
    }

    // Patrol craft: 25 kn at sea state 5, 15 at 6, 8 at 7+, a group with one at its pace; in a step, before anything moves.
    public static void PatrolCraftSlowFirstAndMost()
    {
        CampaignSim sim = NewSim();
        TaskForce boats = AtSea(sim, "red", "plan_ptg_type_024", "plan_ptg_type_024");
        TaskForce mixed = AtSea(sim, "red", "plan_ptg_type_024", "plan_dd_luda1");
        Assert.True(boats.SpeedKnots == 36, "36 kn boats");
        foreach (var (sea, cap) in new[] { (4, 36.0), (5, 25.0), (6, 15.0), (7, 8.0), (9, 8.0) })
        {
            sim.Weather.Sample = SeaState(sea);
            GeoPoint from = boats.Position;
            Minutes(sim, 2);
            Assert.True(Movement.SpeedOf(boats) == cap, $"sea state {sea}: {cap} kn ({Movement.SpeedOf(boats)})");
            Assert.InRange(GeoPoint.DistanceNm(from, boats.Position), cap * Movement.ShipMapFactor / 30 - 0.05, cap * Movement.ShipMapFactor / 30 + 0.05, $"sailed at it for the step (sea state {sea})");
            Assert.True(Movement.SpeedOf(mixed) == Math.Min(20, cap), $"a destroyer with a boat: the boat's pace at sea state {sea}");
        }
    }

    // Patrol craft don't sail at sea state 7+ outside their port: the player's order waits (told, kept, carried out once the sea goes down,
    // told again); the AI's sortie is refused as any (its task asks again: no new routing); a group without patrol craft sails; a port that
    // falls lets them out whatever the sea (Orders.Sortie's force).
    public static void PatrolCraftWaitInPortForTheSeaToGoDown()
    {
        CampaignSim sim = NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        desron.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "PG 1", UnitIni = "jmsdf_ptg_test", Fuel = 1 });
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Fujian Missile Boat Squadron");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Weather.Sample = SeaState(7);
        string refused = sim.Orders.Sortie(desron);
        Assert.True(refused != null && refused.Contains("too rough for its patrol craft") && !desron.AtSea, $"refused: {refused}");
        string waits = sim.Orders.SortieWhenCalm(desron);
        Assert.True(waits.Contains("waits") && desron.SailWhenCalm && sim.State.Messages.Any(m => m.Text == waits), $"the player's order waits, told: {waits}");
        Assert.True(sim.Orders.Sortie(boats) != null && !boats.AtSea, "the AI's missile boats stay in too");
        Assert.True(frunze.AtSea || sim.Orders.Sortie(frunze) == null, "a group without patrol craft sails");
        Minutes(sim, 30);
        Assert.True(!desron.AtSea && desron.SailWhenCalm, "still in port while the sea is up");
        // (The wait can be called off, and given again.)
        Assert.True(sim.Orders.CancelSailWhenCalm(desron) != null && !desron.SailWhenCalm, "cancelled");
        sim.Weather.Sample = SeaState(6);
        Minutes(sim, 2);
        Assert.True(!desron.AtSea, "cancelled: it stays in port when the sea goes down");
        sim.Weather.Sample = SeaState(7);
        sim.Orders.SortieWhenCalm(desron);
        Assert.True(desron.SailWhenCalm, "ordered again: it waits again");
        sim.Weather.Sample = SeaState(6);
        Minutes(sim, 2);
        Assert.True(desron.AtSea && !desron.SailWhenCalm && sim.State.Messages.Any(m => m.Text.StartsWith("DESRON 15 sailed from Yokosuka: the sea has gone down")), "sailed once it went down, told");
        sim.Weather.Sample = SeaState(8);
        Assert.True(sim.Orders.Sortie(boats, force: true) == null && boats.AtSea, "a port falling: out whatever the sea");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // --- Air operations: fields ------------------------------------------------------------------------------------------------------

    // A typhoon over a field: its launches are refused with the reason (READY still arms, LAUNCH waits armed and goes once it has passed),
    // nothing lands there; the closure told once, the reopening once it has stayed open an hour. The AI's field the same.
    public static void ATyphoonClosesAFieldToLaunchesForBothSides()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        Squadron red = sim.State.Squadrons.First(s => s.BaseId == "longtian");
        sim.Weather.Sample = (p, t) => GeoPoint.DistanceNm(p, Kadena) <= 80 || GeoPoint.DistanceNm(p, new GeoPoint(25.73, 119.53)) <= 80
            ? TyphoonAt(p, 1)(p, t) : Calm(p, t);
        PendingFlight pending = sim.Air.Prepare(eagles, Eagle, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"READY arms in a typhoon ({refused})");
        Minutes(sim, 30);
        Assert.True(!sim.State.Flights.Any(f => f.Name == "Eagle 1") && sim.State.PendingFlights.Contains(pending), "it waits armed");
        string why = sim.Air.LaunchRefused(pending);
        Assert.True(why != null && why.StartsWith("Kadena AB is closed by Typhoon Test"), $"the reason: {why}");
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Kadena AB closed by Typhoon Test")) == 1, "the closure told once");
        PendingFlight redPending = sim.Air.Prepare(red, red.Airframes[0].UnitIni, "AirToAir", 2, "Red 1", launchWhenReady: true, out _);
        Minutes(sim, 30);
        Assert.True(sim.Air.LaunchRefused(redPending) != null && !sim.State.Flights.Any(f => f.Name == "Red 1"), "the AI's field closed alike");
        sim.Weather.Sample = Calm;
        Minutes(sim, 4);
        Assert.True(sim.State.Flights.Any(f => f.Name == "Eagle 1") && sim.State.Flights.Any(f => f.Name == "Red 1"), "both up once it has passed");
        Assert.True(!sim.State.Messages.Any(m => m.Text.StartsWith("Kadena AB open again")), "not told open at once");
        Minutes(sim, 62);
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Kadena AB open again")) == 1, "told open again after an hour");
    }

    // Flights aloft whose field closes are recalled and diverted to the nearest open field of theirs they can reach (based there once
    // landed, as any diversion), named in the closure's line; one sent there by the player afterwards is diverted again; none lands at the
    // closed field.
    public static void FlightsAloftAreDivertedFromAClosedField()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Prepare(eagles, Eagle, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _);
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); i++)
            Minutes(sim, 4);
        Flight flight = sim.State.Flights.Single(f => f.Name == "Eagle 1");
        Assert.True(sim.Missions.Course(flight, GeoPoint.Offset(Kadena, 0, 150), append: false) == null, "sent north");
        Minutes(sim, 10);
        sim.Weather.Sample = TyphoonAt(Kadena, 60);
        Minutes(sim, 2);
        Assert.True(flight.Returning && flight.LandingBaseId != null && flight.LandingBaseId != "kadena", $"recalled and diverted ({flight.LandingBaseId})");
        string to = sim.State.Base(flight.LandingBaseId).name;
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Kadena AB closed by Typhoon Test") && m.Text.Contains($"Diverted: Eagle 1 to {to}")), "the diversion named in the closure's line");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(flight); i++)
            Minutes(sim, 4);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Squadrons.Any(s => s.BaseId != "kadena" && s.Airframes.Any(a => a.UnitIni == Eagle)), $"landed at {to}, based there");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // ((Audit L28) Every field of its side closed: a flight home over its own holds there, its course spent, and lands once the field reopens.)
    public static void AFlightHoldingOverItsClosedFieldLandsWhenItReopens()
    {
        CampaignSim sim = NewSim();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        sim.Air.Prepare(eagles, Eagle, "AirToAir", 2, "Eagle 1", launchWhenReady: true, out _);
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == "Eagle 1"); i++)
            Minutes(sim, 4);
        Flight flight = sim.State.Flights.Single(f => f.Name == "Eagle 1");
        Assert.True(sim.Missions.Course(flight, GeoPoint.Offset(Kadena, 0, 60), append: false) == null, "sent north");
        Minutes(sim, 10);
        sim.Weather.Sample = (p, t) => TyphoonAt(p, 1)(p, t);
        sim.Air.ReturnToBase(flight, "ordered home", "kadena");
        for (int i = 0; i < 30 && flight.Route.Count > 0; i++)
            Minutes(sim, 4);
        Assert.True(sim.State.Flights.Contains(flight) && flight.Returning && flight.Route.Count == 0 && GeoPoint.DistanceNm(flight.Position, Kadena) <= AirOperations.LandingNm,
                    "over Kadena, holding: every field closed");
        sim.Weather.Sample = Calm;
        Minutes(sim, 4);
        Assert.True(!sim.State.Flights.Contains(flight), "landed once it reopened");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // --- Air operations: decks -------------------------------------------------------------------------------------------------------

    public static void MultiplayerAChangedCourseCannotKeepThePreviousTrackOrWeather()
    {
        var sim = NewSim();
        var group = AtSea(sim, "blue", "usn_ff_knox_84");
        group.Position = new GeoPoint(20, 145);
        group.Route[0].Point = new GeoPoint(20, 150);
        var shown = RouteLine.Capture(group.Route);
        Assert.True(RouteLine.Matches(shown, group.Route), "idle route needs no rebuild");
        group.Route[0].Point = new GeoPoint(20.1, 148.3);
        Assert.True(!RouteLine.Matches(shown, group.Route), "different course with the same old mirror hash");
        group.Route[0].Point = new GeoPoint(20, 150);
        var storm = new GeoPoint(20.5, 146.5);
        sim.Weather.Sample = TyphoonAt(storm, 20);
        var first = sim.Weather.RouteOf(group);
        Assert.True(first.Typhoons.Count == 0 && ReferenceEquals(first, sim.Weather.RouteOf(group)), "clear first course reused");
        group.Route[0].Point = storm; // same former latitude * 7 + longitude value
        var next = sim.Weather.RouteOf(group);
        Assert.True(next.Typhoons.Count > 0 && next.Line() ==
            RouteWeather.Of(sim.Weather.Sample, group.Position, group.Route, Movement.MapKnots(group), sim.State.Now).Line(),
            "a changed destination immediately warns of the storm");
    }

    private static (CampaignSim Sim, TaskForce Group, Hull Hawk) CarrierWorld()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Weather.Sample = Calm;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        sim.Orders.Sortie(group);
        group.Position = new GeoPoint(27.5, 125.0);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    private static Flight LaunchFrom(CampaignSim sim, Hull hawk, string name)
    {
        PendingFlight pending = sim.Deck.Prepare(hawk, Tomcat, "AirToAir", 4, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == name); i++)
            Minutes(sim, 4);
        return sim.State.Flights.Single(f => f.Name == name);
    }

    // Sea state 8 at her place: her deck takes no launch (an armed flight waits, AIR OPS and LAUNCH say why) and no recovery; a flight away
    // is recalled once and holds off her; told once; the sea down, it lands aboard and the armed one goes; told open again after an hour.
    public static void HeavySeasCloseADeckAndItsFlightsWaitOffHer()
    {
        var (sim, group, hawk) = CarrierWorld();
        Flight flight = LaunchFrom(sim, hawk, "Tomcat 1");
        Assert.True(sim.Missions.Course(flight, GeoPoint.Offset(group.Position, 0, 120), append: false) == null, "sent north");
        Minutes(sim, 8);
        sim.Weather.Sample = (p, t) => GeoPoint.DistanceNm(p, group.Position) <= 60 ? SeaState(8)(p, t) : Calm(p, t);
        PendingFlight held = sim.Deck.Prepare(hawk, Tomcat, "AirToAir", 2, "Tomcat 2", launchWhenReady: true, out string refused);
        Assert.True(held != null, $"she still arms ({refused})");
        Minutes(sim, 2);
        Assert.True(flight.Returning && flight.CarrierHullId == hawk.Id, "recalled to her");
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith($"{hawk.Name}'s deck closed by sea state 8") && m.Text.Contains("Recalled to hold off her: Tomcat 1.")) == 1, "told once, the recall named");
        Minutes(sim, 60);
        Assert.True(sim.State.Flights.Contains(flight) && GeoPoint.DistanceNm(flight.Position, group.Position) <= AirOperations.LandingNm + 1, "back over her, not aboard");
        Assert.True(!sim.State.Flights.Any(f => f.Name == "Tomcat 2") && sim.Air.LaunchRefused(held) is string why && why.Contains("deck is closed"), "the armed one waits, with the reason");
        sim.Weather.Sample = Calm;
        Minutes(sim, 4);
        Assert.True(!sim.State.Flights.Contains(flight) && sim.State.Flights.Any(f => f.Name == "Tomcat 2"), "the sea down: aboard, and the other up");
        Minutes(sim, 62);
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith($"{hawk.Name}'s deck open again")), "told open again");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // A flight recalled by her closed deck and sent off again stays on the player's course through a load, and the closure isn't told twice.
    public static void ARecallIsNotRepeatedAfterALoad()
    {
        var (sim, group, hawk) = CarrierWorld();
        Flight flight = LaunchFrom(sim, hawk, "Tomcat 1");
        Func<GeoPoint, DateTime, WeatherSample> rough = (p, t) => GeoPoint.DistanceNm(p, group.Position) <= 60 ? SeaState(8)(p, t) : Calm(p, t);
        sim.Weather.Sample = rough;
        Minutes(sim, 2);
        Assert.True(flight.Returning, "recalled to her");
        Assert.True(sim.Missions.Course(flight, GeoPoint.Offset(group.Position, 0, 120), append: false) == null && !flight.Returning, "sent off again");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Recall" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        again.Weather.Sample = rough;
        Minutes(again, 2);
        Assert.True(!again.State.Flights.Single(f => f.Name == "Tomcat 1").Returning, "still on the player's course");
        Assert.True(again.State.Messages.Count(m => m.Text.StartsWith($"{hawk.Name}'s deck closed by sea state 8")) == 1, "told once");
    }

    // Ashore: the nearest open field with room for it within its fuel, FieldLimits.)
    public static void ACarrierFlightDivertedAshoreTakesTheNearestFieldWithRoom()
    {
        var (sim, group, hawk) = CarrierWorld();
        Flight flight = LaunchFrom(sim, hawk, "Tomcat 1");
        sim.Weather.Sample = (p, t) => GeoPoint.DistanceNm(p, group.Position) <= 60 ? SeaState(9)(p, t) : Calm(p, t);
        Minutes(sim, 2);
        List<BaseDefinition> fields = sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == flight.SideId)
            .OrderBy(b => GeoPoint.DistanceNm(flight.Position, sim.State.Position(b))).ToList();
        // Halfway between the two nearest, so the second is in reach once it is short of fuel for the first.
        GeoPoint a = sim.State.Position(fields[0]), b2 = sim.State.Position(fields[1]);
        flight.Position = new GeoPoint((a.Lat + b2.Lat) / 2, (a.Lon + b2.Lon) / 2);
        fields = fields.OrderBy(b => GeoPoint.DistanceNm(flight.Position, sim.State.Position(b))).ToList();
        BaseDefinition full = fields[0], next = fields[1];
        var filler = new Squadron { Id = sim.State.NextId(), Name = "Filler", SideId = flight.SideId, BaseId = full.id };
        for (int i = FieldLimits.Count(FieldLimits.Based(sim.State, flight.SideId), full.id); i < FieldLimits.Of(full, sim.Catalog); i++)
            filler.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = flight.UnitIni, Status = AirframeStatus.Ready });
        sim.State.Squadrons.Add(filler);
        flight.FuelNm = GeoPoint.DistanceNm(flight.Position, sim.State.Position(next)) + 1;
        Minutes(sim, 2);
        Assert.True(flight.DetachedFromHullId == hawk.Id && flight.LandingBaseId == next.id, $"ashore at {flight.LandingBaseId}, {full.id} full, {next.id} next");
    }

    // A carrier's flight waiting for her closed deck diverts, once its fuel is down to the way to the nearest open landing, to a field
    // ashore, or, nearer, another carrier of its side with room for its type (her wing takes them aboard). Ashore
    // they stay hers: no squadron until they land (then her wing's detachment, by her hull), never "lost" (nothing to buy again at a
    // depot), and they fly back aboard once her deck is open and she is within their reach; the detachment is gone after.
    public static void ACarrierFlightShortOfFuelDivertsAshoreOrToAnotherDeck()
    {
        var (sim, group, hawk) = CarrierWorld();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Flight flight = LaunchFrom(sim, hawk, "Tomcat 1");
        sim.Weather.Sample = (p, t) => GeoPoint.DistanceNm(p, group.Position) <= 60 ? SeaState(9)(p, t) : Calm(p, t);
        Minutes(sim, 2);
        var (field, deck, way) = sim.Weather.NearestOpenLanding(flight, hawk);
        Assert.True(field != null && deck == null, $"a field ashore is the nearest open landing ({field})");
        flight.FuelNm = way + AirOperations.ReserveNm(flight) + 10;
        int squadrons = sim.State.Squadrons.Count;
        Minutes(sim, 2);
        Assert.True(flight.CarrierHullId == 0 && flight.DetachedFromHullId == hawk.Id && flight.Returning && flight.LandingBaseId != null, $"diverted ashore ({flight.LandingBaseId})");
        Assert.True(sim.State.Squadrons.Count == squadrons && flight.SquadronId == 0, "no squadron before it lands");
        Assert.True(CarrierWings.LostOf(sim.State, spec, hawk, Tomcat) == 0 && sim.Wings.ReplenishCost(group).Aircraft == 0, "hers, not lost: nothing to buy");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Tomcat 1 diverted ashore to")), "told");
        Assert.True(Fine(sim) == "", Fine(sim));
        for (int i = 0; i < 40 && sim.State.Flights.Contains(flight); i++)
            Minutes(sim, 4);
        Squadron det = sim.State.Squadrons.Single(s => s.DetachedFromHullId == hawk.Id);
        Assert.True(!sim.State.Flights.Contains(flight) && det.Airframes.Count == 4 && det.Name == $"{hawk.Name} air wing det." && det.BaseId == flight.LandingBaseId, $"landed, her detachment there ({det.Name})");
        Assert.True(CarrierWings.LostOf(sim.State, spec, hawk, Tomcat) == 0 && sim.Wings.ReplenishCost(group).Aircraft == 0, "still not lost");
        Assert.True(Fine(sim) == "", Fine(sim));
        // Her deck open again: once cooled down (2 h), they fly back aboard and the detachment is gone.
        sim.Weather.Sample = Calm;
        for (int i = 0; i < 60 && sim.State.Squadrons.Contains(det); i++)
            Minutes(sim, 4);
        Flight back = sim.State.Flights.SingleOrDefault(f => f.CarrierHullId == hawk.Id && f.Name == det.Name);
        Assert.True(!sim.State.Squadrons.Contains(det) && back != null && back.Returning, "rejoining her, the detachment gone");
        for (int i = 0; i < 40 && sim.State.Flights.Contains(back); i++)
            Minutes(sim, 4);
        Assert.True(!sim.State.Flights.Contains(back) && sim.Deck.Wing(hawk).Single(w => w.Type == Tomcat).Aboard == 24 && CarrierWings.LostOf(sim.State, spec, hawk, Tomcat) == 0, "all 24 aboard again");
        Assert.True(Fine(sim) == "", Fine(sim));

        // Another carrier of ours with room for F-14s (the four just gone ashore are her room), her deck open, nearer than any field.
        var (sim2, group2, hawk2) = CarrierWorld();
        Flight lost = LaunchFrom(sim2, hawk2, "Tomcat 9");
        // (A second group of ours 80 nm off: a carrier of the class short of four F-14s, lost before.)
        TaskForce other = AtSea(sim2, "blue");
        Hull second = new Hull { Id = sim2.State.NextId(), Name = "Constellation", UnitIni = "usn_cv_kitty_hawk", Fuel = 1 };
        other.Ships.Add(second);
        other.Position = GeoPoint.Offset(group2.Position, 270, 80);
        other.Route.Clear();
        CarrierWings.Take(sim2.Catalog.Ship(second.UnitIni), second, Tomcat, 4);
        Assert.True(CarrierWings.LostOf(sim2.State, sim2.Catalog.Ship(second.UnitIni), second, Tomcat) == 4, "room for four");
        sim2.Weather.Sample = (p, t) => GeoPoint.DistanceNm(p, group2.Position) <= 30 ? SeaState(9)(p, t) : Calm(p, t);
        Minutes(sim2, 2);
        // (80 nm to her, its reserve and two steps' flying on top: it turns now; no field within 90 nm of the East China Sea.)
        var (noField, other2, way2) = sim2.Weather.NearestOpenLanding(lost, hawk2);
        Assert.True(other2 == second && noField == null, $"the other deck is the nearest landing ({way2:0} nm)");
        lost.FuelNm = 90 + AirOperations.ReserveNm(lost);
        Minutes(sim2, 2);
        Assert.True(lost.CarrierHullId == second.Id && lost.Returning, $"aboard the other carrier ({lost.CarrierHullId})");
        for (int i = 0; i < 30 && sim2.State.Flights.Contains(lost); i++)
            Minutes(sim2, 2);
        Assert.True(!sim2.State.Flights.Contains(lost) && CarrierWings.LostOf(sim2.State, sim2.Catalog.Ship(second.UnitIni), second, Tomcat) == 0, "landed: her wing whole again");
    }

    // On the real East Asia campaign: CVBG Midway's carrier 150 nm from a Kirov holds at range by her wing in calm
    // (Battles.HoldsAtRange, AirHurts); at sea state 8 where she is (her deck closed, WeaponExchange.Grounded's rule) her wing counts for
    // nothing, both sides alike (the Minsk the same against Midway).
    public static void AClosedDeckMakesNoContactByHerWing()
    {
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        IUnitCatalog catalog = RatingsTests.CatalogOf(1985);
        Heightmap heights = Heightmap.Load(campaign.bounds, TestPaths.Heightmap);
        if (campaign.straits != null && campaign.straits.Count > 0)
            heights = heights.Carve(campaign.straits);
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), new NavGrid(heights, campaign.bounds), catalog);
        sim.Weather.Sample = Calm;
        TaskForce midway = sim.State.TaskForces.First(t => t.Name == "CVBG Midway");
        Hull carrier = midway.Ships.First(s => catalog.Ship(s.UnitIni).HasRole("Carrier"));
        var deck = new TaskForce { Id = sim.State.NextId(), Name = "Midway alone", SideId = "blue", Position = new GeoPoint(25, 140) };
        deck.Ships.Add(carrier);
        var kirov = new TaskForce { Id = sim.State.NextId(), Name = "Kirov", SideId = "red", Position = GeoPoint.Offset(deck.Position, 90, 150) };
        kirov.Ships.Add(new Hull { Id = sim.State.NextId(), Name = "Frunze", UnitIni = "wp_rkr_kirov", Fuel = 1 });
        Assert.True(sim.Battles.HoldsAtRange(deck, kirov, 150), "calm: her wing reaches the Kirov, she holds at range");
        sim.Weather.Sample = SeaState(8);
        Assert.True(!sim.Battles.HoldsAtRange(deck, kirov, 150), "sea state 8: her wing stays aboard, it counts for nothing");
        sim.Weather.Sample = TyphoonAt(deck.Position, 50);
        Assert.True(!sim.Battles.HoldsAtRange(deck, kirov, 150), "in a typhoon too");
    }

    // --- Detection -------------------------------------------------------------------------------------------------------------------

    // The multipliers: fog x0.6 on an aircraft's search against ships, not a ship's radar nor its air search; heavy rain or thunder x0.85 on
    // radar (ships, bases, aircraft); sea state 6+ at the target x0.7 on sonar (any searcher against a submarine, a submarine's own
    // listening) and x0.6 on a surfaced boat's radar sighting; ESM: no sensor on the map to cut.
    public static void DetectionRangesAreCutByTheWeather()
    {
        var fog = new WeatherSample { Fog = true };
        var rain = new WeatherSample { Rain = true, HeavyRain = true };
        var thunder = new WeatherSample { Rain = true, Thunderstorm = true };
        var rough = new WeatherSample { SeaState = 6 };
        var calm = new WeatherSample { SeaState = 3 };
        double F(WeatherRules.Searcher s, ContactKind k, WeatherSample at, WeatherSample target, bool surfaced = false) => WeatherRules.RangeFactor(s, k, at, target, surfaced);
        Assert.True(F(WeatherRules.Searcher.Aircraft, ContactKind.Surface, fog, calm) == 0.6, "fog: aircraft vs ships");
        Assert.True(F(WeatherRules.Searcher.Aircraft, ContactKind.Air, fog, calm) == 1 && F(WeatherRules.Searcher.Ship, ContactKind.Surface, fog, calm) == 1, "not air search, not ship radar");
        Assert.True(F(WeatherRules.Searcher.Ship, ContactKind.Surface, rain, calm) == 0.85 && F(WeatherRules.Searcher.Base, ContactKind.Air, thunder, calm) == 0.85
                    && F(WeatherRules.Searcher.Aircraft, ContactKind.Air, rain, calm) == 0.85, "rain: radar");
        Assert.True(F(WeatherRules.Searcher.Ship, ContactKind.Submarine, calm, rough) == 0.7 && F(WeatherRules.Searcher.Aircraft, ContactKind.Submarine, rain, rough) == 0.7
                    && F(WeatherRules.Searcher.Ship, ContactKind.Submarine, rough, calm) == 1, "sonar: the sea at the target");
        Assert.True(F(WeatherRules.Searcher.Submarine, ContactKind.Surface, rain, rough) == 0.7 && F(WeatherRules.Searcher.Submarine, ContactKind.Surface, rain, calm) == 1, "a boat's listening: the sea, not the rain");
        Assert.True(Math.Abs(F(WeatherRules.Searcher.Ship, ContactKind.Surface, calm, rough, surfaced: true) - 0.6) < 1e-9 && F(WeatherRules.Searcher.Ship, ContactKind.Surface, calm, rough) == 1, "a surfaced boat x0.6, a ship not");
    }

    // On the map: a group of ours 62 nm from an enemy group (radar 70) sees it in calm, not in heavy rain where ours is (70 x 0.85 = 59.5); the
    // fog layer's ranges say so (SensorsOf); the AI's sensors the same.
    public static void TheSweepsSeeLessInRain()
    {
        CampaignSim sim = NewSim();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Flights.Clear();
        TaskForce ours = AtSea(sim, "blue", "usn_ff_knox_84");
        TaskForce theirs = AtSea(sim, "red", "plan_dd_luda1");
        ours.Route.Clear();
        theirs.Route.Clear();
        theirs.Position = GeoPoint.Offset(ours.Position, 90, 62);
        sim.Detection.Update();
        Assert.True(sim.State.IntelOf("blue").Contacts.ContainsKey(theirs.Id) && sim.State.IntelOf("red").Contacts.ContainsKey(ours.Id), "seen in calm, both ways");
        sim.State.IntelOf("blue").Contacts.Clear();
        sim.State.IntelOf("red").Contacts.Clear();
        sim.Weather.Sample = (p, t) => new WeatherSample { Point = p, Utc = t, SeaState = 3, Rain = true, HeavyRain = true };
        sim.Detection.Update();
        Assert.True(!sim.State.IntelOf("blue").Contacts.ContainsKey(theirs.Id) && !sim.State.IntelOf("red").Contacts.ContainsKey(ours.Id), "not in heavy rain, both ways");
        var (_, profile) = sim.Detection.SensorsOf("blue").First(s => GeoPoint.DistanceNm(s.Position, ours.Position) < 0.1);
        Assert.InRange(profile.SurfaceNm, 59.4, 59.6, "the fog layer's range: 70 x 0.85");
    }

    // --- The route's weather ---------------------------------------------------------------------------------------------------------

    // A course across a typhoon within the forecast: its stretch (points, when in and out at the group's map speed), the worst sea state, the
    // panel's line, the warning; a course further than the forecast says so; the player's order is warned once, never blocked; an enemy's
    // route nothing.
    public static void ARouteIntoATyphoonIsWarnedAndDrawnRed()
    {
        CampaignSim sim = NewSim();
        TaskForce group = AtSea(sim, "blue", "usn_ff_knox_84", "usn_ff_knox_84");
        group.Route.Clear();
        // South of Japan, open ocean. 20 kn = 60 nm an hour on the map (3x); the typhoon 300 nm east, 100 nm round: in at about +3.5 h, out at about +6.4 h.
        var start = new GeoPoint(25.0, 140.0);
        group.Position = start;
        GeoPoint eye = GeoPoint.Offset(start, 90, 300);
        sim.Weather.Sample = TyphoonAt(eye, 100);
        Assert.True(sim.Missions.Course(group, GeoPoint.Offset(start, 90, 600), append: false) == null, "the order stands");
        RouteWeather r = sim.Weather.RouteOf(group);
        Assert.True(r.Typhoons.Count == 1 && r.Typhoons[0].Storm == "Typhoon Test", "one typhoon stretch");
        Assert.InRange(r.Typhoons[0].FromHours, 3.2, 3.7, "in at about +3.5 h");
        Assert.InRange(r.Typhoons[0].ToHours, 6.3, 6.6, "out at about +6.4 h");
        Assert.True(r.Typhoons[0].Points.Count >= 3 && r.Typhoons[0].Points.Take(r.Typhoons[0].Points.Count - 1).All(p => GeoPoint.DistanceNm(p, eye) <= 100.01), "its red stretch's points");
        Assert.True(r.WorstSeaState == 10 && !r.PastForecast, "sea state 10, within the forecast");
        string line = r.Line();
        Assert.True(line.StartsWith("Typhoon Test +4 h to +6 h") && line.Contains("worst sea state 10"), line);
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Test group 2's course runs into Typhoon Test in about 4 h") && m.Text.Contains("drawn red")) == 1, "warned once");
        // Past the forecast: a course of 72 h and more.
        RouteWeather far = RouteWeather.Of(Calm, group.Position, group.Route, 5, sim.State.Now);
        Assert.True(far.PastForecast && far.Typhoons.Count == 0 && far.Line().StartsWith("fair, worst sea state 2") && far.Line().EndsWith("(forecast to +72 h)"), far.Line());
        // An enemy's: no warning, nothing to draw.
        TaskForce red = AtSea(sim, "red", "plan_dd_luda1");
        sim.Weather.Sample = TyphoonAt(eye, 100);
        int told = sim.State.Messages.Count;
        sim.Weather.WarnRoute(red);
        Assert.True(sim.State.Messages.Count == told, "the AI's course: no warning");
    }

    // --- Smoke ----------------------------------------------------------------------------------------------------------------------

    // Three days of the fixture in the typhoon season (from 1 September) with the model's own weather, stepped every
    // 10 minutes, the AI on: nothing throws, the state holds, every group at sea is held to the cap of the sea state it was given (none in
    // port), and the route's weather of every group under way (either side's: only the player's is shown) is read without fault.
    public static void ThreeDaysOfRealWeatherHoldTogether()
    {
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.start = new DateTime(1985, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var catalog = new SmallCraftCatalog();
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.Open();
        DateTime end = sim.State.Now.AddDays(3);
        int capped = 0, routes = 0;
        while (sim.State.Now < end)
        {
            sim.State.PendingEngagement = null;
            sim.State.PendingMerge = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            foreach (TaskForce group in sim.State.TaskForces)
            {
                if (!group.AtSea)
                {
                    Assert.True(group.WeatherKnots == 0, $"{group.Name}: no cap in port");
                    continue;
                }
                // (The cap was set before it moved this step, for the sea state where it was: WeatherSeaState.)
                double cap = sim.Weather.CapOf(group, group.WeatherSeaState);
                Assert.True(double.IsInfinity(cap) ? group.WeatherKnots == 0 : Math.Abs(group.WeatherKnots - cap) < 1e-9, $"{group.Name}: the cap of its sea");
                Assert.True(Movement.SpeedOf(group) <= (group.WeatherKnots > 0 ? group.WeatherKnots : double.MaxValue) + 1e-9, $"{group.Name}: never faster than its cap");
                if (group.WeatherKnots > 0)
                    capped++;
                if (group.Route.Count > 0 && sim.Weather.RouteOf(group).Any)
                    routes++;
            }
        }
        Assert.True(Fine(sim) == "", Fine(sim));
        Assert.True(routes > 0, $"routes read ({routes}); {capped} group-steps capped");
    }
}
