using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22 batch R5) The KC-10 tanker (a KC-10 at Tokyo, working the same way as the supply ships but only to refuel
// aircraft, buyable as an aircraft as well under admiral rank): Sim/Tankers.
internal static class TankerTests
{
    private const string Kc10 = "usaf_kc-10";

    internal static CampaignSim Sim() => TestWorld.NewSim(c => c.tankers[Kc10] = new TankerDefinition { fuelT = 90 });

    internal static (Flight Tanker, Flight Fighters) SharedFlights(CampaignSim sim, GeoPoint at) =>
        (Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(at, 270, 60), 90), Fighters(sim, at, 0.3));

    // A squadron of one KC-10 at NAF Atsugi with `load` aboard.
    private static Squadron TankerSquadron(CampaignSim sim, double load, string baseId = "atsugi", string side = "blue")
    {
        var squadron = new Squadron { Id = sim.State.NextId(), Name = "9th ARS Detachment", SideId = side, BaseId = baseId };
        squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Kc10, Status = AirframeStatus.Ready, TankerFuelT = load });
        sim.State.Squadrons.Add(squadron);
        return squadron;
    }

    // A flight of ours in the air at `at`: the KC-10 with `load` to give, or two fighters at `fuelShare` of their fuel.
    private static Flight Tanker(CampaignSim sim, Squadron squadron, GeoPoint at, double load)
    {
        AircraftSpec spec = sim.Catalog.Aircraft(Kc10);
        Airframe airframe = squadron.Airframes[0];
        airframe.Status = AirframeStatus.Airborne;
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Shell 1", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = Kc10, LoadoutName = "Default",
            Position = at, SpeedKnots = spec.CruiseKnots, FuelNm = spec.CruiseRangeNm, MaxFuelNm = spec.CruiseRangeNm, TankerFuelT = load,
        };
        flight.Airframes.Add(airframe);
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static Flight Fighters(CampaignSim sim, GeoPoint at, double fuelShare)
    {
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi" && !Tankers.IsTanker(sim.State.Definition, s.Airframes.FirstOrDefault()?.UnitIni));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at, SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = 1500 * fuelShare,
        };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        return flight;
    }

    // On the ground it loads from its field's jet fuel, LoadTPerHour an hour up to its 90 t, told once full; never taking the field
    // below half of what it should hold, and then it says once that it can't load, and why (the air operations panel too).
    public static void TankersLoadAtTheirFieldAndKeepTheReserve()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        BaseStock stock = sim.State.StockOf("atsugi"), target = sim.State.TargetOf("atsugi");
        stock.JetFuelT = target.JetFuelT;
        Squadron squadron = TankerSquadron(sim, 0);
        Airframe kc10 = squadron.Airframes[0];
        double before = stock.JetFuelT;
        Tankers.Load(sim.State);
        Assert.True(Math.Abs(kc10.TankerFuelT - Tankers.LoadTPerHour) < 1e-6 && Math.Abs(before - stock.JetFuelT - Tankers.LoadTPerHour) < 1e-6,
            $"an hour: {kc10.TankerFuelT:0.#} t, from the field's jet fuel");
        var full = Tankers.Load(sim.State);
        Assert.True(Math.Abs(kc10.TankerFuelT - 90) < 1e-6 && full.Count == 1, "full: its 90 t");

        // A field at its reserve: only what is above half, then a warning, once.
        CampaignSim poor = Sim();
        poor.State.AiSides.Clear();
        BaseStock low = poor.State.StockOf("atsugi"), should = poor.State.TargetOf("atsugi");
        low.JetFuelT = Replenishment.ReserveShare * should.JetFuelT + 20;
        Squadron waiting = TankerSquadron(poor, 0);
        Tankers.Load(poor.State);
        Assert.True(Math.Abs(waiting.Airframes[0].TankerFuelT - 20) < 1e-6 && low.JetFuelT >= Replenishment.ReserveShare * should.JetFuelT - 1e-6,
            $"only what is above half ({waiting.Airframes[0].TankerFuelT:0.#} t); the field keeps its half");
        string why = Tankers.Waiting(poor.State, waiting, waiting.Airframes[0]);
        Assert.True(why != null && why.Contains("half its jet fuel in reserve") && why.Contains("% of target"), $"why: {why}");
        poor.Advance(poor.State.Now.AddHours(4));
        int told = poor.State.Feed.Count(m => m.Text.Contains("can't load at NAF Atsugi") && m.Text.Contains("half its jet fuel in reserve"));
        Assert.True(told == 1, $"told once ({told})");
        Assert.True(Tankers.Waiting(sim.State, squadron, kc10) == null, "a full one doesn't wait");
        // Through the simulation's hours, told once full.
        CampaignSim run = Sim();
        run.State.AiSides.Clear();
        run.State.StockOf("atsugi").JetFuelT = run.State.TargetOf("atsugi").JetFuelT;
        Squadron hourly = TankerSquadron(run, 0);
        run.Advance(run.State.Now.AddHours(3));
        Assert.True(Math.Abs(hourly.Airframes[0].TankerFuelT - 90) < 1e-6 && run.State.Feed.Any(m => m.Text.Contains("loaded at NAF Atsugi") && m.Text.Contains("90 of 90 t")),
            "loaded hour by hour, told");
    }

    // Refuel <flight>: the tanker flies to it and, within MeetNm, fills its tanks from its load (its FuelNm up, the load down by
    // the tonnes its loadout's fuel makes); then holds. Refused for a flight that is no tanker, an empty one, tanks full.
    public static void RefuellingRaisesAFlightsFuel()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(34.5, 141.0);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(at, 270, 60), 90);
        Flight fighters = Fighters(sim, at, 0.3);
        Assert.True(sim.Missions.Refuel(fighters, tanker)?.Contains("no tanker") == true, "a fighter is no tanker: refused");
        Flight full = Fighters(sim, GeoPoint.Offset(at, 0, 30), 1);
        Assert.True(sim.Missions.Refuel(tanker, full)?.Contains("tanks are full") == true, "tanks full: refused");
        sim.State.Flights.Remove(full);
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null && tanker.Mission?.Kind == MissionKind.Refuel, "under way");
        double own = tanker.FuelNm;
        for (int i = 0; i < 30 && tanker.Mission != null; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        double perNm = 2 * 6.0 / 1500;
        Assert.True(tanker.Mission == null && fighters.FuelNm >= 0.97 * fighters.MaxFuelNm, $"refuelled (full, less the minute flown since): {100 * fighters.FuelNm / fighters.MaxFuelNm:0} %");
        double given = 90 - tanker.TankerFuelT;
        Assert.True(given > 0.6 * 1500 * perNm && given < 0.8 * 1500 * perNm, $"from its load: {given:0.0} t given (about 70 % of 12 t: 30 % less what it burnt waiting)");
        Assert.True(tanker.FuelNm < own && own - tanker.FuelNm < 200 && !tanker.Returning, "its own fuel only flown; holding with load left");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Shell 1 has refuelled Ripper 1")), "told");
        // Landed, what it didn't give stays aboard for next time.
        double left = tanker.TankerFuelT;
        sim.Orders.ReturnToBase(tanker);
        for (int i = 0; i < 40 && sim.State.Flights.Contains(tanker); i++)
            sim.Advance(sim.State.Now.AddMinutes(5));
        Airframe kc10 = sim.State.Squadrons.SelectMany(s => s.Airframes).First(a => a.UnitIni == Kc10);
        Assert.True(!sim.State.Flights.Contains(tanker) && kc10.TankerFuelT >= left - 1e-6, $"landed with {kc10.TankerFuelT:0.0} t aboard");
    }

    // Its own tanks are never given: with too little load for a flight, it gives all it carries and goes home on its own fuel, its
    // reserve untouched. Empty, it is refused another Refuel.
    public static void TheTankerKeepsItsOwnReserveAndGoesHome()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(34.5, 141.0);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 5), GeoPoint.Offset(at, 90, 3), 5);
        Flight fighters = Fighters(sim, at, 0.2);
        double own = tanker.FuelNm;
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null, "ordered");
        Assert.True(tanker.TankerFuelT < Tankers.EmptyT && Math.Abs(tanker.FuelNm - own) < 1e-6, $"its whole load given ({tanker.TankerFuelT:0.0} t left), its own fuel kept");
        double home = GeoPoint.DistanceNm(tanker.Position, sim.State.Position(sim.State.Base("atsugi")));
        Assert.True(tanker.Returning && tanker.LandingBaseId == "atsugi" && tanker.FuelNm >= home + AirOperations.ReserveNm(tanker),
            $"home to Atsugi ({home:0} nm) with its reserve ({tanker.ReturnReason})");
        Assert.True(fighters.FuelNm > 0.2 * 1500 && fighters.FuelNm < fighters.MaxFuelNm, "the fighters took what there was");
        Flight other = Fighters(sim, GeoPoint.Offset(at, 0, 20), 0.5);
        Assert.True(sim.Missions.Refuel(tanker, other) != null, "empty, or going home: refused");
        Flight second = Tanker(sim, TankerSquadron(sim, 0), at, 0);
        Assert.True(sim.Missions.Refuel(second, other)?.Contains("no fuel to give") == true, "an empty tanker: refused");
    }

    // A tanker station: orbiting a point, it fills any flight of ours below 90 % of its fuel within 20 nm of it, not one farther off,
    // nor a transport.
    public static void ATankerStationRefuelsFlightsPassingBy()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var station = new GeoPoint(33.0, 142.0);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), station, 90);
        Assert.True(sim.Missions.TankerStation(tanker, station) == null && tanker.Mission?.Kind == MissionKind.TankerStation, "on station");
        Flight passing = Fighters(sim, GeoPoint.Offset(station, 0, 15), 0.4);
        Flight far = Fighters(sim, GeoPoint.Offset(station, 0, 60), 0.4);
        double farFuel = far.FuelNm;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(passing.FuelNm >= 0.97 * passing.MaxFuelNm, $"within 20 nm: tanked full ({100 * passing.FuelNm / passing.MaxFuelNm:0} %)");
        Assert.True(far.FuelNm <= farFuel, "60 nm off: not");
        Assert.True(tanker.Mission?.Kind == MissionKind.TankerStation && tanker.TankerFuelT < 90 && tanker.TankerFuelT > 80, $"still on station, {tanker.TankerFuelT:0.0} t left");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 tanked from Shell 1 on station")), "told");
    }

    // Blue's, at the Admiral rank (tier 4), 100 points an aircraft; one at NAF Atsugi at the start, loaded; the AI never wishes for
    // nor orders one, whatever it has in hand.
    public static void TankersAreTheAdmiralsAndThePlayers()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CatalogueEntry entry = real.catalogue.Single(e => e.unit == Kc10);
        Assert.True(entry.side == "blue" && entry.aircraft && entry.tier == 4 && real.values[Kc10] == 100 && real.ranks["blue"][4].name == "Admiral", "blue's, at Admiral");
        Assert.True(real.tankers[Kc10].fuelT == 90 && !real.catalogue.Any(e => e.side == "red" && real.tankers.ContainsKey(e.unit)), "90 t; none for red");
        ForceDefinition force = real.forces.Single(f => f.units.Any(u => ForceDefinition.ParseUnit(u).Unit == Kc10));
        Assert.True(force.side == "blue" && force.@base == "atsugi" && force.units.Sum(u => ForceDefinition.ParseUnit(u).Count) == 1, "one, at NAF Atsugi");
        CampaignState state = StateFactory.Create(real, new FixedCatalog(), new StartOptions { PlayerSideId = "blue" });
        Airframe kc10 = state.Squadrons.SelectMany(s => s.Airframes).Single(a => a.UnitIni == Kc10);
        Assert.True(kc10.TankerFuelT == 90, "loaded at the start");
        var yards = new Shipyards(state, new FixedCatalog());
        // (Its 100 points, since 0.23.1 in campaign.json "values", come with the game's catalogue: Game/Units/UnitCatalog.)
        Assert.True(yards.UnlockedAt(entry).name == "Admiral", "unlocked at Admiral");

        // The AI: never ordered (its catalogue made to sell it to red from the start). ((Rework P2) It orders nothing at all now: its
        // wish's half of this went with its orders.)
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.tankers[Kc10] = new TankerDefinition { fuelT = 90 };
            c.catalogue.RemoveAll(e => e.side == "red");
            c.catalogue.Add(new CatalogueEntry { unit = Kc10, side = "red", nation = "Soviet", tier = 0, aircraft = true, cost = 1 });
            c.catalogue.Add(new CatalogueEntry { unit = "wp_su-15", side = "red", nation = "Soviet", tier = 0, aircraft = true, cost = 1 });
        });
        sim.State.Points["red"] = 100000;
        DateTime until = sim.State.Now.AddDays(2);
        while (sim.State.Now < until)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
        }
        Assert.True(!sim.State.BuildOrders.Any(o => o.UnitIni == Kc10) && !sim.State.Squadrons.Any(s => s.SideId == "red" && s.Airframes.Any(a => a.UnitIni == Kc10)),
            "never ordered");
    }

    // (The AI never uses tankers) One in an AI squadron never flies, while the squadron's fighters do.
    public static void TheAiNeverFliesATanker()
    {
        CampaignSim sim = Sim();
        Squadron regiment = sim.State.Squadrons.First(s => s.SideId == "red" && s.BaseId == "sokol");
        regiment.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Kc10, Status = AirframeStatus.Ready, TankerFuelT = 90 });
        bool flew = false;
        DateTime until = sim.State.Now.AddDays(1);
        while (sim.State.Now < until)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            flew |= sim.State.Flights.Any(f => f.UnitIni == Kc10) || sim.State.PendingFlights.Any(p => p.UnitIni == Kc10);
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
        }
        Assert.True(!flew, "never flown by the AI");
    }

    // (The same 50 nm detection as fighters) A tanker sees as any aircraft, 50 nm of surface and air and no submarines,
    // whatever its loadout is called: not an AEW, recon or ASW aircraft.
    public static void ATankerSeesAsAFighter()
    {
        CampaignSim sim = Sim();
        var at = new GeoPoint(30.0, 150.0);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        foreach (string loadout in new[] { "Default", "AEW", "Recon", "ASW", "Tanker" })
        {
            tanker.LoadoutName = loadout;
            SensorProfile seen = sim.Detection.SensorsOf("blue").Single(s => GeoPoint.DistanceNm(s.Position, at) < 0.01).Sensors;
            Assert.True(seen.SurfaceNm == SensorProfile.Aircraft.SurfaceNm && seen.AirNm == SensorProfile.Aircraft.AirNm && seen.SubsurfaceNm == 0
                        && seen.SurfaceNm == 50 && seen.AirNm == 50, $"{loadout}: {seen.SurfaceNm}/{seen.AirNm}/{seen.SubsurfaceNm} nm");
        }
    }

    // Steps of a minute until the tanker's Refuel is over (or `most` minutes): the minutes it took.
    private static int RunRefuel(CampaignSim sim, Flight tanker, int most)
    {
        int minutes = 0;
        while (tanker.Mission?.Kind == MissionKind.Refuel && minutes < most)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            minutes++;
        }
        return minutes;
    }

    // (R5: aimed along the other's course by their distance times its speed over the tanker's, the KC-10 flew
    // west away from a pair coming west at it, and never met it.) A pair on a mission keeps to it; the tanker meets it head-on
    // (closing at 1,000 kn, 200 nm: about 12 minutes), never flying away from it.
    public static void ATankerMeetsAFasterFlightHeadOn()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = GeoPoint.Offset(sim.State.Position(sim.State.Base("atsugi")), 135, 150);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 90, 200), 0.9);
        Assert.True(sim.Missions.Cap(fighters, GeoPoint.Offset(at, 270, 400)) == null, "(a pair on combat air patrol 400 nm west of the tanker, flying west past it)");
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null, "ordered");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 keeps to its mission")) && fighters.MeetingTankerId == 0, "on a mission: it keeps to it");
        double east = GeoPoint.BearingDeg(at, tanker.Route[0].Point);
        Assert.True(east > 45 && east < 135, $"the tanker heads east, at it ({east:0}°)");
        int minutes = RunRefuel(sim, tanker, 40);
        Assert.True(tanker.Mission == null && tanker.TankerFuelT < 90 && fighters.FuelNm > 0.95 * fighters.MaxFuelNm, $"met and refuelled in {minutes} min");
        Assert.True(minutes <= 16, $"head-on, about 12 min ({minutes})");
        Assert.True(fighters.Mission?.Kind == MissionKind.Cap, "the pair still on its patrol");
    }

    // A pair on a mission crossing ahead of the tanker, 100-200 nm east of it: met on its course.
    public static void ATankerMeetsACrossingFlight()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = GeoPoint.Offset(sim.State.Position(sim.State.Base("atsugi")), 135, 150);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 45, 150), 0.9);
        Assert.True(sim.Missions.Cap(fighters, GeoPoint.Offset(at, 135, 300)) == null, "(crossing from north-east to south-east)");
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null, "ordered");
        int minutes = RunRefuel(sim, tanker, 60);
        Assert.True(tanker.Mission == null && tanker.TankerFuelT < 90 && fighters.FuelNm > 0.9 * fighters.MaxFuelNm, $"met on its course and refuelled in {minutes} min");
    }

    // A pair on patrol keeps to it; its mission ended (End mission), free with fuel to spare, it turns to meet the tanker. Sent home
    // at bingo far out instead (650 nm), it can't turn back and still get home: it keeps its course home (told).
    public static void AFlightFreeOfItsMissionTurnsToMeetTheTanker()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = GeoPoint.Offset(sim.State.Position(sim.State.Base("atsugi")), 135, 150);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 45, 150), 0.9);
        Assert.True(sim.Missions.Cap(fighters, GeoPoint.Offset(at, 45, 600)) == null && sim.Missions.Refuel(tanker, fighters) == null && fighters.MeetingTankerId == 0,
            "(on patrol: it keeps to it)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.Missions.End(fighters);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(fighters.MeetingTankerId == tanker.Id && sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 turns to meet Shell 1")), "its mission over: it turns to meet the tanker");
        int minutes = RunRefuel(sim, tanker, 40);
        Assert.True(tanker.Mission == null && fighters.FuelNm > 0.9 * fighters.MaxFuelNm && fighters.MeetingTankerId == 0, $"met and refuelled in {minutes} min");

        CampaignSim far = Sim();
        far.State.AiSides.Clear();
        var out650 = new GeoPoint(30.0, 150.0);
        Flight kc10 = Tanker(far, TankerSquadron(far, 90), out650, 90);
        Flight pair = Fighters(far, GeoPoint.Offset(out650, 45, 150), 0.6);
        Assert.True(far.Missions.Cap(pair, GeoPoint.Offset(out650, 135, 300)) == null && far.Missions.Refuel(kc10, pair) == null, "(on patrol far out)");
        for (int i = 0; i < 60 && !pair.Returning; i++)
            far.Advance(far.State.Now.AddMinutes(1));
        far.Advance(far.State.Now.AddMinutes(1));
        Assert.True(far.State.Feed.Any(m => m.Text.Contains("Ripper 1 returning to")) && pair.Returning && pair.MeetingTankerId == 0
                    && far.State.Feed.Any(m => m.Text.Contains("Ripper 1 is too short of fuel to turn to meet Shell 1")), "home at bingo, too short to turn back: told");
    }

    // A pair going home at bingo (no mission): it turns to meet the tanker, then goes home and lands; and a free one flying away
    // faster turns back to meet it, then takes up its course again.
    public static void AFreeFlightTurnsToMeetTheTanker()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(atsugi, 180, 30), 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(atsugi, 135, 250), 0.3);
        sim.Air.ReturnToBase(fighters, "bingo fuel");
        Assert.True(fighters.Returning && fighters.LandingBaseId == "atsugi", "(going home)");
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null && fighters.MeetingTankerId == tanker.Id, "a pair going home can be refuelled: it turns to meet the tanker");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 turns to meet Shell 1")), "told");
        int minutes = RunRefuel(sim, tanker, 40);
        Assert.True(tanker.Mission == null && fighters.FuelNm > 0.95 * fighters.MaxFuelNm, $"met and refuelled in {minutes} min");
        Assert.True(fighters.MeetingTankerId == 0 && fighters.Returning && fighters.Route.Count == 1
                    && GeoPoint.DistanceNm(fighters.Route[0].Point, atsugi) < 0.1, "home again to Atsugi");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(fighters); i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Flights.Contains(fighters), "landed");

        // Free, flying away faster: it turns back, then takes up its course.
        CampaignSim open = Sim();
        open.State.AiSides.Clear();
        var at = new GeoPoint(30.0, 150.0);
        Flight kc10 = Tanker(open, TankerSquadron(open, 90), at, 90);
        Flight away = Fighters(open, GeoPoint.Offset(at, 90, 50), 0.6);
        GeoPoint destination = GeoPoint.Offset(at, 90, 700);
        Assert.True(open.Missions.Course(away, destination, append: false) == null, "(flying east, away from the tanker)");
        Assert.True(open.Missions.Refuel(kc10, away) == null && away.MeetingTankerId == kc10.Id, "it turns to meet the tanker");
        minutes = RunRefuel(open, kc10, 30);
        Assert.True(kc10.Mission == null && away.FuelNm > 0.9 * away.MaxFuelNm, $"met and refuelled in {minutes} min");
        Assert.True(away.MeetingTankerId == 0 && away.Route.Count == 1 && GeoPoint.DistanceNm(away.Route[0].Point, destination) < 0.1, "on its course again");
    }

    // (A pair at bingo turned to meet a tanker far off, the tanker never came, and the pair ran dry.) A
    // pair 300 nm from Atsugi with just its way home, reserve and 20 nm, going home; a KC-10 600 nm beyond it is sent to it: it
    // doesn't turn back (it couldn't get home from the meeting point), keeps its course home and, the tanker gone, lands.
    public static void APairAtBingoDoesntTurnBackForAFarTanker()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        Flight fighters = Fighters(sim, GeoPoint.Offset(atsugi, 135, 300), 0.5);
        fighters.FuelNm = 300 + AirOperations.ReserveNm(fighters) + 20;
        sim.Air.ReturnToBase(fighters, "bingo fuel");
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(atsugi, 135, 900), 90);
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null && fighters.MeetingTankerId == 0
                    && sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 is too short of fuel to turn to meet Shell 1")), "too short to turn back: told");
        Assert.True(fighters.Returning && GeoPoint.DistanceNm(fighters.Route.Last().Point, atsugi) < 0.1, "still on its way home");
        for (int i = 0; i < 12; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        sim.State.Flights.Remove(tanker);
        for (int i = 0; i < 60 && sim.State.Flights.Contains(fighters); i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.State.Flights.Contains(fighters) && !sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 ran out of fuel")), "landed, not lost");
    }

    // A meeting under way ends, its course not given back, when something else changes the flight's course (a diversion after a
    // battle, home at bingo).
    public static void ACourseFromElsewhereEndsAMeeting()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        var at = GeoPoint.Offset(atsugi, 135, 150);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 90, 150), 0.9);
        sim.Missions.Course(fighters, GeoPoint.Offset(at, 90, 600), append: false);
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null && fighters.MeetingTankerId == tanker.Id, "(meeting)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        // Diverted from elsewhere: home to Atsugi.
        fighters.Returning = true;
        fighters.LandingBaseId = "atsugi";
        fighters.Route.Clear();
        fighters.Route.Add(new RoutePoint { Point = atsugi, IsWaypoint = true });
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(fighters.MeetingTankerId == 0 && fighters.MeetingRoute.Count == 0 && fighters.Route.Count == 1
                    && GeoPoint.DistanceNm(fighters.Route[0].Point, atsugi) < 0.1, "the meeting over, the diversion kept");
        Assert.True(tanker.Mission?.Kind == MissionKind.Refuel, "the tanker still after it, on its new course");
    }

    // A faster pair on a mission opening from the tanker can't be caught: told once, the tanker at it all the same.
    public static void ATankerThatCantCatchAFlightSaysSo()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(30.0, 150.0);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 90, 50), 0.9);
        Assert.True(sim.Missions.Cap(fighters, GeoPoint.Offset(at, 90, 2000)) == null, "(on patrol 2,000 nm east)");
        Assert.True(Missions.Intercept(tanker, fighters) == null, "no meeting within 3 hours");
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null, "ordered all the same");
        for (int i = 0; i < 10; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        int told = sim.State.Feed.Count(m => m.Text.Contains("Shell 1 can't catch Ripper 1: faster and opening"));
        Assert.True(told == 1 && tanker.Mission?.Kind == MissionKind.Refuel, $"told once ({told}), still after it");
    }

    // A tanker flight losing one of its two aircraft in a battle loses half its load.
    public static void ABattleTakesATankersLoadWithItsLosses()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = new GeoPoint(30.0, 150.0);
        Squadron squadron = TankerSquadron(sim, 60);
        squadron.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Kc10, Status = AirframeStatus.Ready, TankerFuelT = 60 });
        Flight tanker = Tanker(sim, squadron, at, 0);
        squadron.Airframes[1].Status = AirframeStatus.Airborne;
        tanker.Airframes.Add(squadron.Airframes[1]);
        Tankers.TakeUp(tanker);
        Assert.True(Math.Abs(tanker.TankerFuelT - 120) < 1e-6, "(two KC-10s, 120 t)");
        var engagement = new Engagement { Id = 9101, Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.Add(tanker);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> ours = plan.Units.Where(u => u.Flight == tanker).ToList();
        Assert.True(ours.Count == 2 && ours.All(u => u.Tanker), "both in the battle, tankers");
        sim.Battles.Apply(plan, new HashSet<string> { ours[0].Tag }, 0.5);
        Assert.True(tanker.Airframes.Count == 1 && Math.Abs(tanker.TankerFuelT - 60) < 1e-6, $"one shot down: half its load left ({tanker.TankerFuelT:0.#} t)");
        // (The merge with R4b's fuel after a battle: with its own fuel for Atsugi and its reserve, it flies on, neither lost nor diverted.)
        Assert.True(sim.State.Flights.Contains(tanker) && !tanker.Returning && tanker.Mission == null, "flying on, not sent home");
    }

    // A battle at `at` for `flights`, the fighters with `before` when they went in: auto-resolved, burning them down to 50 nm (the
    // bingo model, R4b's AirOperations.AfterBattle); or, with `read`, a played battle that read them at `read` nm (gone home for
    // `reason`, if one: 0.23, B1b).
    private static void Battle(CampaignSim sim, GeoPoint at, double before, double? read, params Flight[] flights) => Battle(sim, at, before, read, (string)null, flights);

    private static void Battle(CampaignSim sim, GeoPoint at, double before, double? read, string reason, Flight[] flights)
    {
        List<Flight> fighters = flights.Where(f => !Tankers.IsTanker(sim.State.Definition, f.UnitIni)).ToList();
        foreach (Flight f in fighters)
            f.FuelNm = before;
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.AddRange(flights);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        if (read is double nm)
        {
            var fuel = plan.Units.Where(u => fighters.Contains(u.Flight)).ToDictionary(u => u.Tag,
                u => new FlightExit { Reason = reason, FuelShare = nm / u.Flight.MaxFuelNm, Left = reason != null ? FlightLeft.Clear : FlightLeft.Stayed });
            sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: fuel);
            return;
        }
        double burn = sim.Catalog.Aircraft(fighters[0].UnitIni).LoiterBurnNmPerHour;
        sim.Battles.Apply(plan, new HashSet<string>(), (before - 50) / burn, autoResolved: true);
    }

    private static void BattleBurns(CampaignSim sim, Flight fighters, GeoPoint at, double before) => Battle(sim, at, before, null, fighters);

    // (The merge with R4b) A pair meeting a tanker that a battle then sends home at bingo (R4b's diversion: a new course, Returning):
    // the meeting is over, its old course not given back; the tanker still after it, it meets it on its way home.
    public static void ABattlesDiversionEndsAMeeting()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        var at = GeoPoint.Offset(atsugi, 135, 150);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), at, 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 90, 150), 0.9);
        GeoPoint destination = GeoPoint.Offset(at, 90, 600);
        sim.Missions.Course(fighters, destination, append: false);
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null && fighters.MeetingTankerId == tanker.Id, "(meeting)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        BattleBurns(sim, fighters, fighters.Position, 1300);
        Assert.True(sim.State.Flights.Contains(fighters) && fighters.Returning && fighters.LandingBaseId == "atsugi" && fighters.ReturnReason.Contains("bingo fuel"),
            $"the battle sends it home at bingo ({fighters.LandingBaseId}, {fighters.ReturnReason})");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(fighters.MeetingTankerId == 0 && fighters.MeetingRoute.Count == 0 && fighters.Route.Count == 1
                    && GeoPoint.DistanceNm(fighters.Route[0].Point, atsugi) < 0.1, "the meeting over, its course east not given back: home to Atsugi");
        Assert.True(tanker.Mission?.Kind == MissionKind.Refuel && tanker.Mission.TargetId == fighters.Id, "the tanker still after it");
        int minutes = RunRefuel(sim, tanker, 40);
        Assert.True(tanker.Mission == null && fighters.FuelNm > 0.9 * fighters.MaxFuelNm && fighters.Returning && fighters.LandingBaseId == "atsugi",
            $"met on its way home and refuelled in {minutes} min, still going home");
    }

    // The flights short of fuel after a battle at 30°N 150°E below: 300 nm when they went in, no field of ours within that.
    private static readonly GeoPoint FarOut = new GeoPoint(30.0, 150.0);

    // A sim with the tanker `tanker` makes (given the bearing home to Atsugi; none: null), a pair at FarOut, `before` done to them
    // both, then the battle (`read`: played, the pair read at that, gone home for `reason` if one).
    private static (CampaignSim Sim, Flight Fighters, Flight Tanker) ShortAfter(Func<CampaignSim, double, Flight> tanker, Action<CampaignSim, Flight, Flight> before = null,
                                                                                 double? read = null, bool tankerInBattle = false, double wentIn = 300, string reason = null)
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        double home = GeoPoint.BearingDeg(FarOut, sim.State.Position(sim.State.Base("atsugi")));
        Flight kc10 = tanker?.Invoke(sim, home);
        Flight fighters = Fighters(sim, FarOut, 0.2);
        before?.Invoke(sim, kc10, fighters);
        Battle(sim, FarOut, wentIn, read, reason, tankerInBattle ? new[] { fighters, kc10 } : new[] { fighters });
        return (sim, fighters, kc10);
    }

    // Minute by minute for up to 4 hours: it landed, not lost.
    private static bool Lands(CampaignSim sim, Flight fighters)
    {
        for (int i = 0; i < 240 && sim.State.Flights.Contains(fighters); i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        return !sim.State.Flights.Contains(fighters) && !sim.State.Feed.Any(m => m.Text.Contains($"{fighters.Name} ran out of fuel"));
    }

    // ((Aircraft can no longer run out of fuel on the campaign map: they always reach the base when they RTB) A flight
    // short of fuel for any field after a battle with no tanker for it: on its way home all the same, nothing lost; it was lost before.)
    private static bool HomeAlone(CampaignSim sim, Flight fighters) =>
        sim.State.Flights.Contains(fighters) && fighters.Returning && !sim.State.Feed.Any(m => m.Text.Contains($"{fighters.Name} ran out of fuel"));

    // (The merge with R4b: a flight out of a battle short of fuel for any field was lost; now home alone.) A pair at
    // FarOut: home alone with no tanker of ours, nor with one too far behind it to catch it; left to one on a Refuel for it already
    // catching it on its way home, one holding (sent to it), or one on station it reaches. Each time refuelled, it lands.
    public static void AFlightShortOfFuelAfterABattleIsLeftToATanker()
    {
        var (none, alone, _) = ShortAfter(null);
        Assert.True(HomeAlone(none, alone), "no tanker: home alone");
        var (behind, chased, far) = ShortAfter((sim, home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home + 180, 400), 90));
        Assert.True(HomeAlone(behind, chased) && far.Mission == null, "a tanker 400 nm behind it can't catch it before its reserve: home alone, not sent");

        var (ordered, pair, kc) = ShortAfter((sim, home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 150), 90),
            (sim, t, f) => Assert.True(sim.Missions.Refuel(t, f) == null, "(sent to it before the battle)"));
        Assert.True(ordered.State.Flights.Contains(pair) && Math.Abs(pair.FuelNm - 300) < 1 && pair.Returning
                    && kc.Mission?.Kind == MissionKind.Refuel && kc.Mission.TargetId == pair.Id
                    && ordered.State.Feed.Any(m => m.Text.Contains("Ripper 1 is short of fuel for any field after the battle: Shell 1 is on its way")),
            $"a tanker on a Refuel for it that catches it: left to it, on its way home with what it had ({pair.FuelNm:0} nm; {pair.LandingBaseId})");
        Assert.True(Lands(ordered, pair), "refuelled, it lands");

        var (holding, saved, idle) = ShortAfter((sim, home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 150), 90));
        Assert.True(holding.State.Flights.Contains(saved) && idle.Mission?.Kind == MissionKind.Refuel && idle.Mission.TargetId == saved.Id
                    && saved.LandingBaseId == "atsugi"
                    && holding.State.Feed.Any(m => m.Text.Contains("Ripper 1 is short of fuel for any field after the battle: Shell 1 flies to refuel it")),
            $"a tanker holding 150 nm towards home: sent to it, the pair home to Atsugi ({saved.LandingBaseId})");
        Assert.True(Lands(holding, saved), "refuelled, it lands");

        var (station, passing, orbiting) = ShortAfter((sim, home) =>
        {
            Flight t = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 100), 90);
            sim.Missions.TankerStation(t, t.Position);
            return t;
        });
        Assert.True(station.State.Flights.Contains(passing) && passing.Returning && passing.Route.Count == 2 && passing.LandingBaseId == "atsugi"
                    && GeoPoint.DistanceNm(passing.Route[0].Point, orbiting.Mission.Point) < 0.1 && orbiting.Mission.Kind == MissionKind.TankerStation
                    && station.State.Feed.Any(m => m.Text.Contains("it flies by Shell 1's tanker station")), "a tanker on station 100 nm towards home: by it, on its way home");
        for (int i = 0; i < 30 && passing.FuelNm < 0.9 * passing.MaxFuelNm; i++)
            station.Advance(station.State.Now.AddMinutes(1));
        Assert.True(passing.FuelNm >= 0.9 * passing.MaxFuelNm && orbiting.Mission?.Kind == MissionKind.TankerStation, $"tanked on station ({100 * passing.FuelNm / passing.MaxFuelNm:0} %)");
        Assert.True(Lands(station, passing), "it lands");
    }

    // (0.23, B1b) By a tanker station a flight keeps the reason it went home from the battle for: at bingo, auto-resolved,
    // "bingo fuel"; ordered home in a played one (B1a), "ordered home", not "bingo fuel".
    public static void ByATankerStationItKeepsItsReason()
    {
        Flight Station(CampaignSim sim, double home)
        {
            Flight t = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 100), 90);
            sim.Missions.TankerStation(t, t.Position);
            return t;
        }
        foreach (string reason in new[] { null, "ordered home" })
        {
            var (sim, pair, _) = reason == null ? ShortAfter(Station) : ShortAfter(Station, read: 300, reason: reason);
            string expected = $"{reason ?? BattleFuel.BingoReason}, by Shell 1's tanker station";
            Assert.True(sim.State.Flights.Contains(pair) && pair.Returning && pair.ReturnReason == expected, $"{expected} ({pair.ReturnReason})");
        }
    }

    // (The merge: a Refuel already under way counted as a rescue, unchecked.) One 400 nm behind the pair, already
    // sent to it, can't catch it before its reserve: alone, the pair is lost; with another holding 150 nm towards home, that one is
    // sent and the first called off (told).
    public static void ARefuelThatCantCatchItIsNoRescue()
    {
        Flight Behind(CampaignSim sim, double home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home + 180, 400), 90);
        void Order(CampaignSim sim, Flight t, Flight f) => Assert.True(sim.Missions.Refuel(t, f) == null, "(sent to it before the battle)");
        var (alone, pair, _) = ShortAfter(Behind, Order);
        Assert.True(HomeAlone(alone, pair) && !alone.State.Feed.Any(m => m.Text.Contains("is on its way to refuel it")), "it can't catch it: home alone, nothing promised");

        Flight second = null;
        var (two, saved, first) = ShortAfter(Behind, (sim, t, f) =>
        {
            Order(sim, t, f);
            double home = GeoPoint.BearingDeg(FarOut, sim.State.Position(sim.State.Base("atsugi")));
            second = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 150), 90);
            second.Name = "Shell 2";
        });
        Assert.True(two.State.Flights.Contains(saved) && second.Mission?.Kind == MissionKind.Refuel && second.Mission.TargetId == saved.Id
                    && first.Mission == null && two.State.Feed.Any(m => m.Text.Contains("Shell 1 can't reach Ripper 1 in time")),
            "the one that can catch it sent, the other called off");
        Assert.True(Lands(two, saved), "refuelled by the second, it lands");
    }

    // A tanker station is a rescue only if its tanker stays until the pair is there (its fuel for that, StationMarginHours more and
    // its way home with its reserve) and has load for it after the flights already sent by it: one about to go home is none (lost);
    // one with 9 t for two pairs of one battle (each needs 10 t, 9 gets one home) takes only the first, the other is lost.
    public static void ATankerStationMustStayAndHaveLoadForIt()
    {
        var (leaving, pair, t1) = ShortAfter((sim, home) =>
        {
            Flight t = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 100), 90);
            sim.Missions.TankerStation(t, t.Position);
            t.FuelNm = GeoPoint.DistanceNm(t.Position, sim.State.Position(sim.State.Base("atsugi"))) + AirOperations.ReserveNm(t) + 30;
            return t;
        });
        Assert.True(HomeAlone(leaving, pair), "its tanker going home before it is there: home alone");

        CampaignSim shared = Sim();
        shared.State.AiSides.Clear();
        double bearing = GeoPoint.BearingDeg(FarOut, shared.State.Position(shared.State.Base("atsugi")));
        Flight tanker = Tanker(shared, TankerSquadron(shared, 9), GeoPoint.Offset(FarOut, bearing, 100), 9);
        shared.Missions.TankerStation(tanker, tanker.Position);
        Flight one = Fighters(shared, FarOut, 0.2), other = Fighters(shared, GeoPoint.Offset(FarOut, 0, 2), 0.2);
        other.Name = "Ripper 2";
        Battle(shared, FarOut, 300, null, one, other);
        // (The other no longer lost: home alone.)
        List<Flight> byStation = new[] { one, other }.Where(f => f.Route.Count == 2 && GeoPoint.DistanceNm(f.Route[0].Point, tanker.Mission.Point) < 0.1).ToList();
        Assert.True(shared.State.Flights.Contains(one) && shared.State.Flights.Contains(other) && byStation.Count == 1
                    && !shared.State.Feed.Any(m => m.Text.Contains("ran out of fuel")), $"one sent by the station, the other home alone ({byStation.Count} by it)");
        Assert.True(Lands(shared, byStation[0]), "the one sent tanks there and lands");
    }

    // Never a tanker of the same battle (its own fuel not settled yet): lost. A played battle's reading is what the pair has: 300 nm
    // read (the bingo model would have had it go in with 1,300), a tanker holding saves it, on its 300.
    public static void ATankerOfTheBattleIsNoRescueAndAReadingCounts()
    {
        var (fought, pair, _) = ShortAfter((sim, home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 150), 90), tankerInBattle: true);
        Assert.True(HomeAlone(fought, pair), "the tanker in the same battle: no rescue, home alone");

        var (played, read, idle) = ShortAfter((sim, home) => Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 150), 90),
            read: 300, wentIn: 1300);
        Assert.True(played.State.Flights.Contains(read) && Math.Abs(read.FuelNm - 300) < 1 && idle.Mission?.Kind == MissionKind.Refuel && idle.Mission.TargetId == read.Id,
            $"read at 300 nm, no field within it: the tanker sent ({read.FuelNm:0} nm)");
        Assert.True(Lands(played, read), "refuelled, it lands");
    }

    // The AI has no tankers: its flight short of fuel for any field after a battle is lost, whatever tanker of ours is near.
    public static void AnAiFlightShortAfterABattleIsLost()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        double home = GeoPoint.BearingDeg(FarOut, sim.State.Position(sim.State.Base("atsugi")));
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(FarOut, home, 50), 90);
        Squadron regiment = sim.State.Squadrons.First(s => s.SideId == "red" && s.BaseId == "sokol");
        Airframe airframe = regiment.Airframes.First(a => a.Status == AirframeStatus.Ready);
        airframe.Status = AirframeStatus.Airborne;
        var red = new Flight
        {
            Id = sim.State.NextId(), Name = "Red 1", SideId = "red", Nation = "Soviet", SquadronId = regiment.Id, UnitIni = airframe.UnitIni, LoadoutName = "AirToAir",
            Position = FarOut, SpeedKnots = 500, MaxFuelNm = 1500, FuelNm = 300,
        };
        red.Airframes.Add(airframe);
        sim.State.Flights.Add(red);
        // (Not lost: home all the same.)
        Assert.True(sim.Air.AfterBattle(red, 300, 50) && sim.State.Flights.Contains(red) && red.Returning && regiment.Airframes.Contains(airframe) && tanker.Mission == null,
            "home alone, our tanker not sent");
    }

    // Kept out of a battle unless in its contact (as transports), and never sent up from its field into one.
    public static void TankersStayOutOfBattlesTheyArentIn()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        Squadron squadron = TankerSquadron(sim, 90);
        var engagement = new Engagement { Id = 9102, Point = GeoPoint.Offset(atsugi, 135, 60), At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(sim.Battles.AirfieldsInReach(engagement, "blue").All(a => a.UnitIni != Kc10)
                    && sim.Battles.AirfieldsInReach(engagement, "blue").Any(a => a.Squadron.BaseId == "atsugi"), "Atsugi's other aircraft may sortie, not the KC-10");
        // ((0.25: every contact within 100 nm joins) Beyond Battles.AlwaysJoinNm a tanker stays out; within it, it joins.)
        Flight tanker = Tanker(sim, squadron, GeoPoint.Offset(engagement.Point, 0, 150), 90);
        Flight fighters = Fighters(sim, GeoPoint.Offset(engagement.Point, 180, 10), 0.6);
        List<Mover> reach = sim.Battles.InReach(engagement, "blue");
        Assert.True(!reach.Contains(tanker) && reach.Contains(fighters), "150 nm off: the fighters in reach, the tanker not");
        tanker.Position = GeoPoint.Offset(engagement.Point, 0, 10);
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(tanker), "10 nm off: within 100 nm, the tanker joins");
        tanker.Position = GeoPoint.Offset(engagement.Point, 0, 150);
        engagement.Contacts.Add(tanker);
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(tanker), "in the contact itself: in it");
    }

    // Saved and loaded: its load on the ground and in the air, and a meeting under way, come back.
    public static void TankerLoadsSurviveASave()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        var at = GeoPoint.Offset(sim.State.Position(sim.State.Base("atsugi")), 135, 150);
        Squadron ground = TankerSquadron(sim, 42);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 0), at, 33);
        Flight fighters = Fighters(sim, GeoPoint.Offset(at, 90, 100), 0.9);
        GeoPoint destination = GeoPoint.Offset(at, 90, 600);
        sim.Missions.Course(fighters, destination, append: false);
        Assert.True(sim.Missions.Refuel(tanker, fighters) == null, "(a meeting under way)");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test",
            SavedAt = new DateTime(2026, 10, 3, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, $"loaded ({refused})");
        Assert.True(loaded.Squadron(ground.Id).Airframes[0].TankerFuelT == 42, "on the ground: 42 t");
        Flight kc10 = loaded.Flights.Single(f => f.Id == tanker.Id), pair = loaded.Flights.Single(f => f.Id == fighters.Id);
        Assert.True(kc10.TankerFuelT == 33 && kc10.Mission?.Kind == MissionKind.Refuel && kc10.Mission.TargetId == pair.Id, "in the air: 33 t, refuelling the pair");
        Assert.True(pair.MeetingTankerId == kc10.Id && pair.MeetingAt != null && pair.MeetingRoute.Count == 1
                    && GeoPoint.DistanceNm(pair.MeetingRoute[0].Point, destination) < 0.1, "the meeting, and the course to take up again");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // In battle it is no combat unit: an enemy near our tanker, far from the rest of ours, doesn't keep the battle going (with
    // nothing else of ours left, it counts as ever).
    public static void ATankerDoesntKeepABattleGoing()
    {
        var at = new GeoPoint(30.0, 150.0);
        var plan = new BattlePlan { Engagement = new Engagement { PlayerSideId = "blue", EnemySideId = "red" } };
        var ship = new BattleUnit { Tag = "s", SideId = "blue", Kind = BattleUnitKind.Ship, Position = at };
        var tanker = new BattleUnit { Tag = "t", SideId = "blue", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(at, 90, 150), Tanker = true };
        var enemy = new BattleUnit { Tag = "e", SideId = "red", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(at, 90, 60) };
        plan.Units.AddRange(new[] { ship, tanker, enemy });
        var alive = new Dictionary<string, GeoPoint> { ["s"] = at, ["t"] = GeoPoint.Offset(at, 90, 150), ["e"] = GeoPoint.Offset(at, 90, 200) };
        var none = new HashSet<string>();
        Assert.True(BattleExit.EnemyGone(plan, alive, none), "the enemy 200 nm from our ship, 50 from our tanker: gone");
        tanker.Tanker = false;
        Assert.True(!BattleExit.EnemyGone(plan, alive, none), "(were it a combat unit: still there)");
        tanker.Tanker = true;
        alive.Remove("s");
        Assert.True(!BattleExit.EnemyGone(plan, alive, new HashSet<string> { "s" }), "only the tanker left: it counts");
    }

    // (0.24.3: at bingo the flight flies to a tanker, refuels and resumes its mission) A pair on patrol 350 nm east of
    // Atsugi, at bingo: with a tanker station 60 nm nearer home it flies there, tanks and goes back to its patrol.
    private static (CampaignSim Sim, Flight Fighters, GeoPoint Patrol, GeoPoint Atsugi) AtBingo(bool patrol)
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi")), point = GeoPoint.Offset(atsugi, 90, 350);
        Flight fighters = Fighters(sim, point, 0.5);
        if (patrol)
            Assert.True(sim.Missions.Cap(fighters, point) == null && fighters.Mission?.Kind == MissionKind.Cap, "on patrol");
        else
        {
            fighters.Route.Clear();
            fighters.Route.Add(new RoutePoint { Point = GeoPoint.Offset(point, 90, 300), IsWaypoint = true });
        }
        fighters.FuelNm = 470;
        return (sim, fighters, point, atsugi);
    }

    public static void AtBingoAFlightTanksAtAStationAndResumesItsMission()
    {
        var (sim, fighters, point, _) = AtBingo(patrol: true);
        var station = GeoPoint.Offset(point, 270, 60);
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), station, 90);
        Assert.True(sim.Missions.TankerStation(tanker, station) == null, "tanker on station");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!fighters.Returning && fighters.BingoTankerId == tanker.Id && fighters.Mission?.Kind == MissionKind.Cap
                    && sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 is at bingo fuel: it flies to Shell 1 to tank")), "to the tanker, mission held");
        for (int i = 0; i < 40 && fighters.BingoTankerId != 0; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(fighters.BingoTankerId == 0 && !fighters.Returning && fighters.Mission?.Kind == MissionKind.Cap && fighters.FuelNm >= 0.9 * fighters.MaxFuelNm,
            $"tanked and on its patrol ({100 * fighters.FuelNm / fighters.MaxFuelNm:0} %)");
        Assert.True(tanker.TankerFuelT < 90 && sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 tanked from Shell 1")), "told, load given");
        for (int i = 0; i < 30; i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.Flights.Contains(fighters) && !fighters.Returning && fighters.Mission?.Kind == MissionKind.Cap, "back on patrol, not bingo again");
    }

    // A flight on a plain course gets it back; a tanker holding with no mission serves too.
    public static void AtBingoAFlightOnACourseTanksFromAHoldingTankerAndGoesOn()
    {
        var (sim, fighters, point, _) = AtBingo(patrol: false);
        GeoPoint goal = fighters.Route[0].Point;
        Flight tanker = Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(point, 270, 40), 90);
        for (int i = 0; i < 60 && !sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 tanked from Shell 1 at bingo")); i++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("Ripper 1 tanked from Shell 1 at bingo")), "tanked from the holding tanker");
        Assert.True(!fighters.Returning && fighters.BingoTankerId == 0 && fighters.Route.Count == 1 && GeoPoint.DistanceNm(fighters.Route[0].Point, goal) < 0.5
                    && fighters.FuelNm >= 0.9 * fighters.MaxFuelNm, "its own course again");
    }

    // No tanker, one beyond the reserve's reach, or one with nothing to give: home as before.
    public static void AtBingoWithNoTankerThatCanHelpAFlightGoesHome()
    {
        var (none, f1, _, _) = AtBingo(patrol: true);
        none.Advance(none.State.Now.AddMinutes(1));
        Assert.True(f1.Returning && f1.BingoTankerId == 0 && f1.ReturnReason == "bingo fuel", "no tanker: home");

        var (far, f2, point, _) = AtBingo(patrol: true);
        var station = GeoPoint.Offset(point, 90, 600);
        Flight tanker = Tanker(far, TankerSquadron(far, 90), station, 90);
        Assert.True(far.Missions.TankerStation(tanker, station) == null, "tanker 600 nm beyond");
        far.Advance(far.State.Now.AddMinutes(1));
        Assert.True(f2.Returning && f2.BingoTankerId == 0, "out of reach with the reserve: home");

        var (dry, f3, point3, _) = AtBingo(patrol: true);
        Tanker(dry, TankerSquadron(dry, 0), GeoPoint.Offset(point3, 270, 40), 0);
        dry.Advance(dry.State.Now.AddMinutes(1));
        Assert.True(f3.Returning && f3.BingoTankerId == 0, "a tanker without fuel to give doesn't count");

        var (little, f4, point4, _) = AtBingo(patrol: true);
        Tanker(little, TankerSquadron(little, 1), GeoPoint.Offset(point4, 270, 40), 1);
        little.Advance(little.State.Now.AddMinutes(1));
        Assert.True(f4.Returning && f4.BingoTankerId == 0, "a tanker that can't give enough: home");
    }

    // The AI's flights never look for a tanker (it has none).
    public static void AtBingoOnlyThePlayersFlightsLookForATanker()
    {
        var (sim, fighters, point, _) = AtBingo(patrol: true);
        fighters.SideId = "red";
        Tanker(sim, TankerSquadron(sim, 90), GeoPoint.Offset(point, 270, 40), 90).SideId = "red";
        Assert.True(!sim.Missions.TankerAtBingo(fighters), "not the AI's");
    }
}
