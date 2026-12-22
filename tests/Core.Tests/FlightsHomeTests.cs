using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, flights home in a battle (the audit's B1, B1b): one record per campaign aircraft
// (FlightExit) through BattleExit.Leave into Battles.Apply, the way already flown home counted, a fuel-out named, and the
// rule for a flight ordered home: it flies to its base in battle.
internal static class FlightsHomeTests
{
    // Two F/A-18As of Atsugi's squadron `fromAtsugiNm` south-east of it (the open Pacific: no other field of ours within 600 nm),
    // or at `at`, with `fuelNm` of fuel (1,500 nm full, reserve 120), in a battle of their own; the point `nm` from Atsugi on their
    // way home.
    private static (CampaignSim Sim, Flight Flight, BattlePlan Plan, Func<double, GeoPoint> FromAtsugi) World(double fromAtsugiNm = 400, double fuelNm = 1200, GeoPoint? at = null, bool privateDefinition = false)
    {
        CampaignSim sim = privateDefinition ? TestWorld.NewSim(_ => { }) : TestWorld.NewSim();
        sim.State.AiSides.Clear();
        GeoPoint atsugi = sim.State.Position(sim.State.Base("atsugi"));
        GeoPoint FromAtsugi(double nm) => GeoPoint.Offset(atsugi, 135, nm);
        Squadron home = sim.State.Squadrons.First(s => s.BaseId == "atsugi");
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = "usn_fa-18a", LoadoutName = "AirToAir",
            Position = at ?? FromAtsugi(fromAtsugiNm), SpeedKnots = 540, MaxFuelNm = 1500, FuelNm = fuelNm,
        };
        for (int i = 0; i < 2; i++)
        {
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "usn_fa-18a", Status = AirframeStatus.Airborne };
            home.Airframes.Add(airframe);
            flight.Airframes.Add(airframe);
        }
        sim.State.Flights.Add(flight);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = flight.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Flights.Add(flight);
        return (sim, flight, sim.Battles.Plan(engagement, deployment), FromAtsugi);
    }

    // Where a field of the test campaign is (Misawa AB, Chitose AB: blue's, north of Atsugi).
    private static GeoPoint FieldAt(string id)
    {
        CampaignSim sim = TestWorld.NewSim();
        return sim.State.Position(sim.State.Base(id));
    }

    // The reason an aircraft went home for comes back with its flight, through leaving the battle (BattleExit.Leave, its
    // Readback.Flights) and applying it: "ordered home" (B1a) is no longer "bingo fuel". Of several, the one with the least fuel.
    // One with no reason sends nothing home. (B1b)Kept through a diversion: 100 nm east of Misawa with 300 nm, short of
    // Atsugi (about 370 nm) and its reserve, it diverts to Misawa "ordered home, diverted", not "bingo fuel, diverted".
    public static void TheReasonIsKeptThroughLeaveAndApply()
    {
        var (sim, flight, plan, _) = World(fromAtsugiNm: 200);
        List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
        var readback = new BattleExit.Readback
        {
            Hours = 0.5,
            Alive = new Dictionary<string, GeoPoint> { [ours[1].Tag] = flight.Position },
            OutOfBattle = new HashSet<string> { ours[0].Tag },
            Flights = new Dictionary<string, FlightExit>
            {
                [ours[0].Tag] = new FlightExit { Reason = "ordered home", FuelShare = 0.6, Left = FlightLeft.GoneHome, LastPosition = flight.Position },
                [ours[1].Tag] = new FlightExit { FuelShare = 0.7, LastPosition = flight.Position },
            },
        };
        BattleExit.Leave(sim, plan, readback);
        Assert.True(sim.State.Flights.Contains(flight) && flight.Airframes.Count == 2 && flight.Returning && flight.ReturnReason == "ordered home"
                    && flight.LandingBaseId == "atsugi" && Math.Abs(flight.FuelNm - 0.6 * 1500) < 1e-6,
                    $"left the battle: home for its reason, not lost ({flight.ReturnReason}, {flight.LandingBaseId}, {flight.FuelNm:0} nm)");

        (sim, flight, plan, _) = World(fromAtsugiNm: 200);
        ours = plan.Units.Where(u => u.Flight == flight).ToList();
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: new Dictionary<string, FlightExit>
        {
            [ours[0].Tag] = new FlightExit { Reason = "ordered home", FuelShare = 0.6 },
            [ours[1].Tag] = new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = 0.5 },
        });
        Assert.True(flight.Returning && flight.ReturnReason == BattleFuel.BingoReason, $"the reason of the one with the least fuel ({flight.ReturnReason})");

        (sim, flight, plan, _) = World(fromAtsugiNm: 200);
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight).ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = 0.6 }));
        Assert.True(!flight.Returning, "none going home: it flies on");

        GeoPoint offMisawa = GeoPoint.Offset(FieldAt("misawa"), 90, 100);
        (sim, flight, plan, _) = World(at: offMisawa);
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight)
            .ToDictionary(u => u.Tag, u => new FlightExit { Reason = "ordered home", FuelShare = 0.2, LastPosition = offMisawa, Left = FlightLeft.GoneHome }));
        string diverted = $"ordered home, diverted: short of fuel for {sim.State.Base("atsugi").name}";
        Assert.True(sim.State.Flights.Contains(flight) && flight.LandingBaseId == "misawa" && flight.ReturnReason == diverted && Math.Abs(flight.FuelNm - 300) < 1e-6,
                    $"diverted, its reason kept ({flight.LandingBaseId}, {flight.ReturnReason}, {flight.FuelNm:0} nm)");
    }

    // (B1b)One that landed at a field of ours in the battle (FlightLeft.Landed, within 20 nm of it) takes its flight
    // there, for its reason, the way to that field counted: Chitose, 5 nm off it, from 100 nm east of Misawa (Chitose some 150 nm
    // off). With fuel enough for Atsugi too; and short of Atsugi (AfterBattle checks the fuel against Chitose: neither diverted to
    // Misawa, the nearer, nor called "bingo fuel"). Landed nowhere near a field: to its own, nothing counted.
    public static void LandedTakesItsFlightToThatField()
    {
        GeoPoint offMisawa = GeoPoint.Offset(FieldAt("misawa"), 90, 100), chitose = FieldAt("chitose");
        GeoPoint landed = GeoPoint.Offset(chitose, 180, 5), atSea = GeoPoint.Offset(offMisawa, 0, 30);
        double credit = GeoPoint.DistanceNm(offMisawa, chitose) - GeoPoint.DistanceNm(landed, chitose);
        Dictionary<string, FlightExit> Read(BattlePlan plan, Flight flight, double share, GeoPoint at)
        {
            List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
            return new Dictionary<string, FlightExit>
            {
                [ours[0].Tag] = new FlightExit { Reason = "ordered home", FuelShare = share, LastPosition = at, Left = FlightLeft.Landed },
                [ours[1].Tag] = new FlightExit { FuelShare = 0.6, LastPosition = offMisawa },
            };
        }

        foreach (double share in new[] { 0.5, 0.1 })
        {
            var (sim, flight, plan, _) = World(at: offMisawa);
            sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: Read(plan, flight, share, landed));
            Assert.True(sim.State.Flights.Contains(flight) && flight.LandingBaseId == "chitose" && flight.ReturnReason == "ordered home"
                        && Math.Abs(flight.FuelNm - (share * 1500 + credit)) < 1e-6,
                        $"{share:P0} read: to Chitose for its reason, the way to it counted ({flight.LandingBaseId}, {flight.ReturnReason}, {flight.FuelNm:0} of {share * 1500 + credit:0} nm)");
        }

        var (sim2, flight2, plan2, _) = World(at: offMisawa);
        sim2.Battles.Apply(plan2, new HashSet<string>(), 0.5, flights: Read(plan2, flight2, 0.5, atSea));
        Assert.True(flight2.LandingBaseId == "atsugi" && flight2.ReturnReason == "ordered home" && Math.Abs(flight2.FuelNm - 750) < 1e-6,
                    $"no field within 20 nm: to its own ({flight2.LandingBaseId}, {flight2.ReturnReason}, {flight2.FuelNm:0} nm)");
    }

    // (B1b)A flight already on its way home as the battle began (to Atsugi, weapons expended) goes home the battle's
    // way: one of it landed at Chitose, there, "ordered home", the way to it counted (it kept Atsugi and its old reason, the fuel
    // checked against Chitose); at bingo with fuel enough for Atsugi, home "bingo fuel" (told). Already home at bingo: not sent
    // again, nor told.
    public static void OneAlreadyGoingHomeGoesTheBattlesWay()
    {
        GeoPoint offMisawa = GeoPoint.Offset(FieldAt("misawa"), 90, 100), chitose = FieldAt("chitose");
        GeoPoint landed = GeoPoint.Offset(chitose, 180, 5);
        double credit = GeoPoint.DistanceNm(offMisawa, chitose) - GeoPoint.DistanceNm(landed, chitose);
        var (sim, flight, plan, _) = World(at: offMisawa);
        sim.Air.ReturnToBase(flight, "weapons expended");
        List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: new Dictionary<string, FlightExit>
        {
            [ours[0].Tag] = new FlightExit { Reason = "ordered home", FuelShare = 0.2, LastPosition = landed, Left = FlightLeft.Landed },
            [ours[1].Tag] = new FlightExit { FuelShare = 0.6, LastPosition = offMisawa },
        });
        Assert.True(flight.Returning && flight.LandingBaseId == "chitose" && flight.ReturnReason == "ordered home" && Math.Abs(flight.FuelNm - (300 + credit)) < 1e-6,
                    $"landed at Chitose: there, ordered home ({flight.LandingBaseId}, {flight.ReturnReason}, {flight.FuelNm:0} of {300 + credit:0} nm)");

        foreach (string before in new[] { "weapons expended", BattleFuel.BingoReason })
        {
            (sim, flight, plan, _) = World(fromAtsugiNm: 200);
            sim.Air.ReturnToBase(flight, before);
            int told = sim.State.Feed.Count(m => m.Text.Contains("returning to"));
            sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: plan.Units.Where(u => u.Flight == flight)
                .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = 0.6, Left = FlightLeft.Clear }));
            int again = sim.State.Feed.Count(m => m.Text.Contains("returning to")) - told;
            Assert.True(flight.Returning && flight.LandingBaseId == "atsugi" && flight.ReturnReason == BattleFuel.BingoReason
                        && again == (before == BattleFuel.BingoReason ? 0 : 1),
                        $"home for {before}, at bingo in the battle: home for bingo fuel, told {again} time(s) ({flight.LandingBaseId}, {flight.ReturnReason})");
        }
    }

    // (F1 B: the campaign keeps a flight where it was as the battle began, and measured the fuel the battle read from there) A
    // flight going home 400 nm out, read at 30 % (450 nm) after it flew 150 nm home in the battle, is short of Atsugi and its
    // reserve (520 nm) from where the campaign has it: the 150 nm flown are counted, it goes home with 600. Never more than it came
    // in with; from its aircraft with the least fuel; for a flight not going home only when it is short of its way home (0.23); no
    // charge for one that flew away first.
    public static void TheWayFlownHomeIsCounted()
    {
        Dictionary<string, FlightExit> Read(BattlePlan plan, Flight flight, string reason, params (double Share, GeoPoint At)[] each)
        {
            List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
            return ours.Select((u, i) => (u, i)).ToDictionary(x => x.u.Tag,
                x => new FlightExit { Reason = reason, FuelShare = each[x.i].Share, LastPosition = each[x.i].At, Left = reason != null ? FlightLeft.Clear : FlightLeft.Stayed });
        }

        var (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, BattleFuel.BingoReason, (0.3, fromAtsugi(250)), (0.3, fromAtsugi(250))));
        Assert.True(flight.Returning && flight.LandingBaseId == "atsugi" && Math.Abs(flight.FuelNm - 600) < 1e-6 && flight.ReturnReason == BattleFuel.BingoReason,
                    $"the 150 nm flown home counted: home with 600 nm ({flight.LandingBaseId}, {flight.FuelNm:0} nm, {flight.ReturnReason})");

        (sim, flight, plan, fromAtsugi) = World(fuelNm: 500);
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, BattleFuel.BingoReason, (0.3, fromAtsugi(250)), (0.3, fromAtsugi(250))));
        Assert.True(Math.Abs(flight.FuelNm - 500) < 1e-6, $"never more than it came in with ({flight.FuelNm:0} of 500 nm)");

        (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, BattleFuel.BingoReason, (0.3, fromAtsugi(250)), (0.28, fromAtsugi(400))));
        Assert.True(Math.Abs(flight.FuelNm - 420) < 1e-6, $"its aircraft with the least fuel still where it began: nothing counted ({flight.FuelNm:0} nm)");

        // (0.23, a player: jets pulled back in the battle, not at bingo as it ended, lost after it) Not going home but short of its
        // way home from where the campaign has it: the 150 nm counted all the same, home on them at bingo; its way home covered, the
        // reading as it is.
        (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, null, (0.3, fromAtsugi(250)), (0.3, fromAtsugi(250))));
        Assert.True(flight.Returning && flight.ReturnReason == BattleFuel.BingoReason && Math.Abs(flight.FuelNm - 600) < 1e-6,
                    $"not going home, short of its way home: the 150 nm counted, home at bingo ({flight.FuelNm:0} nm, {flight.ReturnReason})");

        (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, null, (0.4, fromAtsugi(250)), (0.4, fromAtsugi(250))));
        Assert.True(!flight.Returning && Math.Abs(flight.FuelNm - 600) < 1e-6, $"not going home, its way home covered: the reading as it is ({flight.FuelNm:0} nm)");

        (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: Read(plan, flight, BattleFuel.BingoReason, (0.3, fromAtsugi(450)), (0.3, fromAtsugi(450))));
        Assert.True(Math.Abs(flight.FuelNm - 450) < 1e-6, $"flown away from home first: not charged ({flight.FuelNm:0} nm)");

        // (B1b)The one that turned for home shot down, the one still flying, not turned for home, gives the way: its
        // reading is the flight's fuel, measured where it was.
        (sim, flight, plan, fromAtsugi) = World();
        List<BattleUnit> pair = plan.Units.Where(u => u.Flight == flight).ToList();
        sim.Battles.Apply(plan, new HashSet<string> { pair[0].Tag }, 1, flights: new Dictionary<string, FlightExit>
        {
            [pair[0].Tag] = new FlightExit { Reason = BattleFuel.BingoReason },
            [pair[1].Tag] = new FlightExit { FuelShare = 0.3, LastPosition = fromAtsugi(250) },
        });
        Assert.True(flight.Airframes.Count == 1 && flight.Returning && flight.ReturnReason == BattleFuel.BingoReason && Math.Abs(flight.FuelNm - 600) < 1e-6,
                    $"the one left flying: its 150 nm counted ({flight.Airframes.Count} aircraft, {flight.ReturnReason}, {flight.FuelNm:0} nm)");

        // (B1b)Read with no position (the positions readback failed): nothing counted. Nor another aircraft's way on the
        // least reading: the one gone at bingo 150 nm on (35 %), the one still flying read lower (30 %) with no position.
        (sim, flight, plan, fromAtsugi) = World();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: plan.Units.Where(u => u.Flight == flight)
            .ToDictionary(u => u.Tag, u => new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = 0.3, Left = FlightLeft.Clear }));
        Assert.True(flight.Returning && Math.Abs(flight.FuelNm - 450) < 1e-6, $"no position read: the reading as it is ({flight.FuelNm:0} nm)");

        (sim, flight, plan, fromAtsugi) = World();
        pair = plan.Units.Where(u => u.Flight == flight).ToList();
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: new Dictionary<string, FlightExit>
        {
            [pair[0].Tag] = new FlightExit { Reason = BattleFuel.BingoReason, FuelShare = 0.35, LastPosition = fromAtsugi(250), Left = FlightLeft.Clear },
            [pair[1].Tag] = new FlightExit { FuelShare = 0.3 },
        });
        Assert.True(flight.Returning && Math.Abs(flight.FuelNm - 450) < 1e-6, $"the least reading with no position: not the other's way ({flight.FuelNm:0} nm)");
    }

    // (F1 D: the game destroys an aircraft with no home on its map when its fuel runs out, and that read as shot down) One found
    // destroyed with no fuel left is "out of fuel, ditched" on the battle report, through leaving the battle; one shot down isn't,
    // nor one marked so that wasn't lost.
    public static void RunningDryIsTheLossReason()
    {
        // ((The battle report said "ditched" of a plane shot down by AA) One with a home on the map can fly on with empty
        // tanks, and a hit then is a hit, whatever the tanks read: the game's own mark of a kill, ObjectBase._externalDestructionNotified.)
        Assert.True(BattleFuel.RanDry(0, hit: false) && !BattleFuel.RanDry(0.01, hit: false), "no fuel left: ran dry");
        Assert.True(!BattleFuel.RanDry(0, hit: true) && !BattleFuel.RanDry(0.4, hit: true), "shot down with its tanks empty: shot down");
        var (sim, flight, plan, _) = World();
        List<BattleUnit> ours = plan.Units.Where(u => u.Flight == flight).ToList();
        BattleExit.Leave(sim, plan, new BattleExit.Readback
        {
            Hours = 1,
            Destroyed = new HashSet<string> { ours[0].Tag, ours[1].Tag },
            Flights = new Dictionary<string, FlightExit> { [ours[0].Tag] = new FlightExit { FuelOut = true }, [ours[1].Tag] = new FlightExit() },
        });
        List<string> lost = sim.State.Reports.Last().Player.Lost;
        Assert.True(lost.Count == 2 && lost.Count(l => l == $"usn_fa-18a (Ripper 1): {BattleFuel.FuelOutText}") == 1 && lost.Count(l => l == "usn_fa-18a (Ripper 1)") == 1,
                    $"one ran dry, one shot down: {string.Join("; ", lost)}");

        (sim, flight, plan, _) = World();
        ours = plan.Units.Where(u => u.Flight == flight).ToList();
        sim.Battles.Apply(plan, new HashSet<string> { ours[1].Tag }, 1, flights: new Dictionary<string, FlightExit> { [ours[0].Tag] = new FlightExit { FuelOut = true, FuelShare = 0.5 } });
        lost = sim.State.Reports.Last().Player.Lost;
        Assert.True(lost.Count == 1 && !lost[0].Contains(BattleFuel.FuelOutText), $"not lost, not named: {string.Join("; ", lost)}");
    }

    // (0.25, battle fixes item 2: aircraft whose base is not in the battle fly far, about 300 nm) A flight
    // ordered home flies its way home and is out of the battle only there (within 5 nm of its waypoint home), or 300 nm from every
    // unit of either side, or all but dry: 110 nm from every enemy (0.23's rule) no longer takes it out, and a weapon
    // coming at it holds it even there. One with its home on the map (a field of the battle, its own carrier) is never taken out.
    public static void OrderedHomeLeavesAtItsWayHome()
    {
        var at = new GeoPoint(30, 140);
        Assert.True(BattleFuel.Leaves(BattleFuel.OrderedHomeReason, false, false, false, at, new[] { GeoPoint.Offset(at, 0, 111) }) == FlightLeft.Stayed,
                    "every enemy beyond 110 nm, short of its way home: still in it (0.23 took it out)");
        Assert.True(BattleFuel.Leaves(BattleFuel.OrderedHomeReason, false, false, true, at, new[] { GeoPoint.Offset(at, 0, 20) }) == FlightLeft.GoneHome,
                    "at its way home, an enemy 20 nm off: gone home");
        Assert.True(BattleFuel.Leaves(BattleFuel.MissionOverReason, false, false, false, at, new[] { GeoPoint.Offset(at, 0, 300.5), GeoPoint.Offset(at, 90, 310) }) == FlightLeft.GoneHome
                    && BattleFuel.Leaves(BattleFuel.MissionOverReason, false, false, false, at, new[] { GeoPoint.Offset(at, 0, 400), GeoPoint.Offset(at, 90, 250) }) == FlightLeft.Stayed,
                    "300 nm from every unit, not the nearest");
        Assert.True(BattleFuel.Leaves(BattleFuel.MissionOverReason, false, true, true, at, null, runningDry: true) == FlightLeft.Stayed, "a weapon coming at it holds it at its way home too");
        Assert.True(BattleFuel.Leaves(BattleFuel.OrderedHomeReason, true, false, true, at, null, runningDry: true) == FlightLeft.Stayed, "its home on the map: it lands there, never taken out");
    }

    // (0.25, battle fixes item 2; the 0.23 rule kept: enemy strikers that go home stop holding the exit)
    // Aircraft going home stay on the map until their way home, but hold no battle open: an enemy strike turned for home 30 nm from
    // our frigate, its other ship sunk, no longer keeps "no enemy left" away; not going home, it does. Either side's: ours going home
    // are no survivors the enemy is measured from either.
    public static void GoingHomeHoldsNoBattleOpen()
    {
        var at = new GeoPoint(30, 140);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9801, Point = at, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = at, GroupName = "Knox", GroupId = 1 });
        plan.Units.Add(new BattleUnit { Tag = "badger", SideId = "red", UnitIni = "wp_tu-16k", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(at, 0, 150), GroupName = "Red 1", GroupId = 7 });
        plan.Units.Add(new BattleUnit { Tag = "krivak", SideId = "red", UnitIni = "wp_ffg_krivak_1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(at, 90, 60), GroupName = "Red SAG", GroupId = 8 });
        var alive = new Dictionary<string, GeoPoint> { ["knox"] = at, ["badger"] = GeoPoint.Offset(at, 0, 30) };
        var sunk = new HashSet<string> { "krivak" };
        Assert.True(!BattleExit.EnemyGone(plan, alive, sunk), "the strike 30 nm off holds it");
        Dictionary<string, GeoPoint> holding = BattleFuel.NotGoingHome(alive, new HashSet<string> { "badger" });
        Assert.True(holding.Count == 1 && holding.ContainsKey("knox") && BattleExit.EnemyGone(plan, holding, sunk), "turned for home: it no longer does");
        Assert.True(BattleFuel.NotGoingHome(alive, null).Count == 2 && BattleFuel.NotGoingHome(null, new HashSet<string>()).Count == 0, "none going home: all hold");
    }

    // (0.25, battle fixes item 2: the prompt said "no enemy" while the Exit's verdict and settling still counted the
    // strike going home, and End battle fought a round against it) Left an hour in, an enemy strike going home 30 nm from our frigate,
    // out of the battle with those taken out (BattleFuel.OutOfBattle, Readback.OutOfBattle), holds no leave: free, nothing settled;
    // not going home, it holds it. The enemy's group 200 nm off is out of reach either way.
    public static void GoingHomeHoldsNoLeave()
    {
        var at = new GeoPoint(30, 140);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9802, Point = at, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "knox", SideId = "blue", UnitIni = "usn_ff_knox_84", Kind = BattleUnitKind.Ship, Position = at, GroupName = "Knox", GroupId = 1 });
        plan.Units.Add(new BattleUnit { Tag = "badger", SideId = "red", UnitIni = "wp_tu-16k", Kind = BattleUnitKind.Aircraft, Position = GeoPoint.Offset(at, 0, 150), GroupName = "Red 1", GroupId = 7 });
        plan.Units.Add(new BattleUnit { Tag = "krivak", SideId = "red", UnitIni = "wp_ffg_krivak_1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(at, 90, 200), GroupName = "Red SAG", GroupId = 8 });
        var alive = new Dictionary<string, GeoPoint> { ["knox"] = at, ["badger"] = GeoPoint.Offset(at, 0, 30), ["krivak"] = GeoPoint.Offset(at, 90, 200) };
        var held = new BattleExit.Readback { Hours = 1, Alive = alive, OutOfBattle = BattleFuel.OutOfBattle(new string[0], new string[0]) };
        Assert.True(!BattleExit.Verdict(plan, held).Free, "the strike 30 nm off, not going home: it holds the leave");
        var left = new BattleExit.Readback { Hours = 1, Alive = alive, OutOfBattle = BattleFuel.OutOfBattle(new[] { "spy" }, new HashSet<string> { "badger" }) };
        BattleExit.LeaveVerdict verdict = BattleExit.Verdict(plan, left);
        Assert.True(verdict.Free && verdict.Groups.Count == 0, $"going home: free ({verdict.Free}, {verdict.Groups.Count} groups)");
        BattleExit.Result settled = BattleExit.Settle(plan, left, new FixedCatalog());
        Assert.True(settled.Settled == null && settled.Destroyed.Count == 0, "nothing fought");
        Assert.True(left.OutOfBattle.Count == 2 && left.OutOfBattle.Contains("spy") && BattleFuel.OutOfBattle(null, null).Count == 0, "those taken out and those going home");
    }

    // (0.25, battle fixes item 2) With only aircraft of ours flying home left (out of the battle, still on the map),
    // the Exit says so, not "nothing of ours is left"; with ours all gone or taken out, as before.
    public static void TheExitNamesOursFlyingHome()
    {
        var at = new GeoPoint(30, 140);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9803, Point = at, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "hornet", SideId = "blue", UnitIni = "usn_fa-18a", Kind = BattleUnitKind.Aircraft, Position = at, GroupName = "Hornet 1", GroupId = 1 });
        plan.Units.Add(new BattleUnit { Tag = "krivak", SideId = "red", UnitIni = "wp_ffg_krivak_1", Kind = BattleUnitKind.Ship, Position = GeoPoint.Offset(at, 90, 60), GroupName = "Red SAG", GroupId = 8 });
        var alive = new Dictionary<string, GeoPoint> { ["hornet"] = GeoPoint.Offset(at, 270, 50), ["krivak"] = GeoPoint.Offset(at, 90, 60) };
        var goingHome = new HashSet<string> { "hornet" };
        BattleExit.LeaveVerdict flying = BattleExit.Verdict(plan, new BattleExit.Readback { Hours = 1, Alive = alive, OutOfBattle = BattleFuel.OutOfBattle(null, goingHome), GoingHome = goingHome });
        string text = ExitQuestion.Text(plan, flying, new FixedCatalog(), _ => null, canGoBack: true).Replace('\n', ' ');
        Assert.True(flying.Free && flying.NothingOfOurs && flying.OursFlyingHome && text.Contains("Only aircraft flying home are left of ours") && !text.Contains("Nothing of ours"), text);
        BattleExit.LeaveVerdict gone = BattleExit.Verdict(plan, new BattleExit.Readback { Hours = 1, Alive = alive, OutOfBattle = new HashSet<string> { "hornet" } });
        string goneText = ExitQuestion.Text(plan, gone, new FixedCatalog(), _ => null, canGoBack: true).Replace('\n', ' ');
        Assert.True(gone.NothingOfOurs && !gone.OursFlyingHome && goneText.Contains("Nothing of ours is left in it"), goneText);
    }

    // (0.23: every RTB counts, both sides) Why a flight sent home in a battle goes: the T key
    // is the player's order, the game's ReturnToBase state entered by its own RTB order (the order it came in with) or as its
    // Winchester is the game's. What the player is told, once a flight, is the campaign map's line with its field's name; and as it
    // leaves, the reason in the 0.22 bingo line.
    public static void ReturnToBaseReasonsAndWhatIsTold()
    {
        Assert.True(BattleFuel.OrderedHomeReason == "ordered home" && BattleFuel.MissionOverReason == "mission over: going home", "the two reasons");
        Assert.True(BattleFuel.StateReason(winchester: false, orderWasReturnToBase: false) == BattleFuel.OrderedHomeReason, "the T key: the player's");
        Assert.True(BattleFuel.StateReason(winchester: false, orderWasReturnToBase: true) == BattleFuel.MissionOverReason
                    && BattleFuel.StateReason(winchester: true, orderWasReturnToBase: false) == BattleFuel.MissionOverReason, "an RTB order, a Winchester: the game's");
        Assert.True(BattleFuel.ReturningText("Ripper 1", "NAF Atsugi", BattleFuel.OrderedHomeReason) == "Ripper 1 returning to NAF Atsugi (ordered home).",
                    BattleFuel.ReturningText("Ripper 1", "NAF Atsugi", BattleFuel.OrderedHomeReason));
        Assert.True(BattleFuel.ReturningText("Ripper 1", null, BattleFuel.MissionOverReason) == "Ripper 1 returning to base (mission over: going home).", "no field known");

        // The extra piers below must not appear in the next campaign's base list.
        var (sim, flight, plan, _) = World(privateDefinition: true);
        BattleUnit ours = plan.Units.First(u => u.Flight == flight);
        Assert.True(BattleFuel.FieldName(sim.State, ours) == "NAF Atsugi", $"its field by name: {BattleFuel.FieldName(sim.State, ours)}");
        GeoPoint home = ours.HomeField.Value;
        ours.HomeField = GeoPoint.Offset(home, 90, 30);
        Assert.True(BattleFuel.FieldName(sim.State, ours) == null, "no base there");
        ours.HomeField = null;
        Assert.True(BattleFuel.FieldName(sim.State, ours) == null, "no field");
        // (B1a)Two bases within FieldNameNm: the air base first, a port nearer or not; of two others, the nearer.
        GeoPoint Pier(string id, double nm)
        {
            GeoPoint p = GeoPoint.Offset(home, 90, nm);
            sim.State.Definition.bases.Add(new BaseDefinition { id = id, name = id, side = "blue", nation = "US", kind = BaseKind.Port, lat = p.Lat, lon = p.Lon });
            return p;
        }
        ours.HomeField = Pier("Pier A", 0.6);
        Assert.True(BattleFuel.FieldName(sim.State, ours) == "NAF Atsugi", $"the air base 0.6 nm off before the port at its field: {BattleFuel.FieldName(sim.State, ours)}");
        Pier("Pier B", 1.5);
        ours.HomeField = GeoPoint.Offset(home, 90, 1.3);
        Assert.True(BattleFuel.FieldName(sim.State, ours) == "Pier B", $"Atsugi 1.3 nm off: the nearer of two ports: {BattleFuel.FieldName(sim.State, ours)}");

        Assert.True(BattleFuel.LeftText("Ripper 1", 2, true, BattleFuel.OrderedHomeReason) == "Ripper 1 has left the battle for home (ordered home): not lost.",
                    BattleFuel.LeftText("Ripper 1", 2, true, BattleFuel.OrderedHomeReason));
        Assert.True(BattleFuel.LeftText("Ripper 1", 1, false, BattleFuel.BingoReason) == "1 of Ripper 1 has left the battle for home (bingo fuel): it isn't lost."
                    && BattleFuel.LeftText("Ripper 1", 2, false, BattleFuel.MissionOverReason) == "2 of Ripper 1 have left the battle for home (mission over: going home): they aren't lost.",
                    "some of it, or one shot down");
    }

    // (0.23, B1a; the audit: "Without the cancel step, an RTB'd flight that is re-tasked vanishes later") A flight sent home goes on
    // while the one home is all its route has; a new order of the player's or another waypoint calls it off; one at bingo isn't
    // called off. With no waypoint left: reached short of its field, set on the way again; over its field, it holds there; far
    // from where it was sent, its waypoints were taken off: called off.
    public static void ANewOrderOrWaypointCallsItOffUnlessAtBingo()
    {
        string ordered = BattleFuel.OrderedHomeReason, home = BattleFuel.HomeWaypoint;
        Assert.True(BattleFuel.LookHome(ordered, false, home, 200, 400) == BattleFuel.HomeLook.Keep, "on its way");
        Assert.True(BattleFuel.LookHome(ordered, true, home, 200, 400) == BattleFuel.HomeLook.Cancel, "a new order");
        Assert.True(BattleFuel.LookHome(ordered, false, "wp", 200, 400) == BattleFuel.HomeLook.Cancel, "a new waypoint");
        Assert.True(BattleFuel.LookHome(BattleFuel.MissionOverReason, false, "wp", 200, 400) == BattleFuel.HomeLook.Cancel, "the game's own too");
        Assert.True(BattleFuel.LookHome(BattleFuel.BingoReason, true, "wp", 200, 400) == BattleFuel.HomeLook.Keep, "at bingo it goes whatever it is told");
        Assert.True(BattleFuel.LookHome(null, true, "wp", 200, 400) == BattleFuel.HomeLook.Keep, "not going home: nothing to call off");
        Assert.True(BattleFuel.LookHome(ordered, false, "", 2, 300) == BattleFuel.HomeLook.TurnAgain, "its waypoint 300 nm on reached: on again");
        Assert.True(BattleFuel.LookHome(ordered, false, "", 2, 2) == BattleFuel.HomeLook.Keep, "over its field: holds there until clear");
        Assert.True(BattleFuel.LookHome(ordered, false, null, 50, 300) == BattleFuel.HomeLook.Cancel, "its waypoints taken off");
        Assert.True(BattleFuel.LookHome(ordered, false, "", double.MaxValue, 300) == BattleFuel.HomeLook.Cancel, "never sent anywhere");
        // (B1a)On station on its leader, the leader's: its waypoint reached, the wingman goes on (the leader's own look
        // turns it); a leader no longer going home takes it along; a leader at bingo, or its waypoint home, keeps it going.
        Assert.True(BattleFuel.LookHome(ordered, false, "", 2, 300, onLeader: true, leaderGoingHome: true) == BattleFuel.HomeLook.Keep, "the leader's waypoint reached");
        Assert.True(BattleFuel.LookHome(ordered, false, "", 50, 300, onLeader: true, leaderGoingHome: true) == BattleFuel.HomeLook.Cancel, "the leader's waypoints taken off");
        Assert.True(BattleFuel.LookHome(ordered, false, home, 200, 400, onLeader: true, leaderGoingHome: false) == BattleFuel.HomeLook.Cancel, "its leader called off");
        Assert.True(BattleFuel.LookHome(ordered, false, home, 200, 400, onLeader: true, leaderGoingHome: true) == BattleFuel.HomeLook.Keep, "its leader on its way");
        Assert.True(BattleFuel.LookHome(ordered, false, home, 200, 400, onLeader: false, leaderGoingHome: false) == BattleFuel.HomeLook.Keep, "alone, no leader to follow");
        // (B1a)The player's attack sets no order and leaves the route as it was: noted as it runs, it is a new order,
        // the waypoint home still first; at bingo it goes all the same.
        Assert.True(BattleFuel.LookHome(ordered, true, home, 200, 400, onLeader: true, leaderGoingHome: true) == BattleFuel.HomeLook.Cancel, "an attack, on station");
        Assert.True(BattleFuel.LookHome(BattleFuel.BingoReason, true, home, 200, 400) == BattleFuel.HomeLook.Keep, "an attack at bingo");
        // (B1a)A wingman goes home on its leader's way, given none of its own: once it flies alone (its leader gone home,
        // it took the lead with the leader's route copied, or nothing left), it is set on its way; a waypoint of its own calls it off;
        // on station on a leader not yet set on its own way, it goes on (the leader's look sets it on its way).
        Assert.True(BattleFuel.LookHome(ordered, false, home, double.MaxValue, 300, ownWay: false) == BattleFuel.HomeLook.TurnAgain, "took the lead, the route copied");
        Assert.True(BattleFuel.LookHome(ordered, false, "", double.MaxValue, 300, ownWay: false) == BattleFuel.HomeLook.TurnAgain, "alone, no route");
        Assert.True(BattleFuel.LookHome(ordered, false, "wp", double.MaxValue, 300, ownWay: false) == BattleFuel.HomeLook.Cancel, "alone, a waypoint of its own");
        Assert.True(BattleFuel.LookHome(ordered, true, home, double.MaxValue, 300, ownWay: false) == BattleFuel.HomeLook.Cancel, "alone, an attack");
        Assert.True(BattleFuel.LookHome(ordered, false, "", double.MaxValue, 300, onLeader: true, leaderGoingHome: true, ownWay: false) == BattleFuel.HomeLook.Keep,
                    "on a new leader not yet on its way");
        Assert.True(BattleFuel.LookHome(BattleFuel.BingoReason, false, "wp", double.MaxValue, 300, ownWay: false) == BattleFuel.HomeLook.Keep, "at bingo, as before");
        // (B1a)What the look reads of a route: a waypoint added after the one home is a new waypoint too.
        Assert.True(BattleFuel.RouteWaypoint(new[] { home }) == home && BattleFuel.RouteWaypoint(new string[0]) == "" && BattleFuel.RouteWaypoint(null) == "",
                    "the one home; none");
        Assert.True(BattleFuel.RouteWaypoint(new[] { "wp", home }) == "wp" && BattleFuel.RouteWaypoint(new[] { home, "Strike" }) == "Strike",
                    $"ahead of it, after it: {BattleFuel.RouteWaypoint(new[] { home, "Strike" })}");
        Assert.True(BattleFuel.RouteWaypoint(new[] { home, "" }) == "unnamed", "one with no name");
        Assert.True(BattleFuel.LookHome(ordered, false, BattleFuel.RouteWaypoint(new[] { home, "Strike" }), 200, 400) == BattleFuel.HomeLook.Cancel, "one added after it");
    }

    // (0.25, battle fixes item 2) How an aircraft going home leaves the battle: at bingo or sent home alike, only at its way home
    // (FlightLeft.Clear at bingo, GoneHome sent home); an enemy ship 60 nm off and a fighter 120 nm off neither hold it there (0.23
    // held the one sent home by the ship) nor take it out short of it (0.23 let the one at bingo go there).
    public static void AtBingoAndSentHomeLeaveTheSameWay()
    {
        var at = new GeoPoint(30, 140);
        GeoPoint ship = GeoPoint.Offset(at, 0, 60), fighter = GeoPoint.Offset(at, 180, 120);
        foreach (string reason in new[] { BattleFuel.BingoReason, BattleFuel.OrderedHomeReason, BattleFuel.MissionOverReason })
        {
            Assert.True(BattleFuel.Leaves(reason, false, false, false, at, new[] { ship, fighter }) == FlightLeft.Stayed, $"{reason}: short of its way home, it stays");
            Assert.True(BattleFuel.Leaves(reason, false, false, true, at, new[] { ship, fighter }) == (reason == BattleFuel.BingoReason ? FlightLeft.Clear : FlightLeft.GoneHome),
                        $"{reason}: at its way home, gone");
        }
    }
    // (0.23: enemy strikers that go home stop holding the exit) The AI's raids in a battle: a flight on
    // its Strike at a group of ours with the fighters escorting it there, a StrikeBase with those escorting it over that base, a
    // field's sortie sent at our ships, a flight in an anti-ship loadout; not a CAP, nor the player's in an anti-ship loadout. An
    // escort over no strike's base is a raid of its own, with no striker. Its escorts go home once none of its strikers is still on
    // its strike, and stay while one is (or none is in the battle).
    public static void TheEnemysStrikesAndTheirEscortsAreRaids()
    {
        CampaignSim sim = TestWorld.NewSim();
        var ai = new SideAiState { SideId = "red" };
        sim.State.AiSides["red"] = ai;
        var plan = new BattlePlan { Engagement = new Engagement { Id = sim.State.NextId(), PlayerSideId = "blue", EnemySideId = "red" } };
        var misawa = new GeoPoint(40.7, 141.4);
        BattleUnit Up(string side, string loadout, AirMission? mission = null, int target = 0, string baseId = null, GeoPoint? point = null, string missionType = null)
        {
            Flight flight = missionType != null ? null : new Flight { Id = sim.State.NextId(), Name = $"Flight {plan.Units.Count + 1}", SideId = side, UnitIni = "x", LoadoutName = loadout };
            if (mission is AirMission m)
                ai.Tasks.Add(new AirMissionTask { Mission = m, MoverId = flight.Id, TargetId = target, BaseId = baseId, Point = point ?? default });
            var unit = new BattleUnit { Tag = $"t{plan.Units.Count + 1}", SideId = side, Kind = BattleUnitKind.Aircraft, UnitIni = "x", LoadoutName = loadout,
                                        MissionType = missionType, Flight = flight, GroupId = flight?.Id ?? -7 };
            plan.Units.Add(unit);
            return unit;
        }
        BattleUnit strike = Up("red", "AirToAir", AirMission.Strike, target: 42), escort = Up("red", "AirToAir", AirMission.Escort, target: 42);
        BattleUnit baseStrike = Up("red", "StrikeHeavy", AirMission.StrikeBase, baseId: "misawa", point: misawa);
        BattleUnit baseEscort = Up("red", "AirToAir", AirMission.Escort, point: GeoPoint.Offset(misawa, 0, 0.5));
        BattleUnit stray = Up("red", "AirToAir", AirMission.Escort, point: GeoPoint.Offset(misawa, 90, 50));
        BattleUnit cap = Up("red", "AirToAir", AirMission.Cap), sortie = Up("red", "StrikeHeavy", missionType: "AntiShip"), loaded = Up("red", "AntiShip");
        BattleUnit ours = Up("blue", "AntiShip");
        Dictionary<string, RaidMember> raids = BattleFuel.Raids(sim.State, plan);
        string Of(BattleUnit u) => raids.TryGetValue(u.Tag, out RaidMember r) ? $"{r.Raid}{(r.Striker ? "" : ", escort")}" : "none";
        Assert.True(Of(strike) == "ships 42" && Of(escort) == "ships 42, escort", $"a strike at ships and its escort: {Of(strike)}; {Of(escort)}");
        Assert.True(Of(baseStrike) == "base misawa" && Of(baseEscort) == "base misawa, escort", $"a base strike and its escort: {Of(baseStrike)}; {Of(baseEscort)}");
        Assert.True(Of(stray) == $"{BattleFuel.FlightKey(stray)}, escort", $"an escort over no strike's base: {Of(stray)}");
        Assert.True(Of(sortie) == "sortie -7:x:StrikeHeavy" && Of(loaded) == BattleFuel.FlightKey(loaded), $"a sortie at our ships, an anti-ship loadout: {Of(sortie)}; {Of(loaded)}");
        Assert.True(Of(cap) == "none" && Of(ours) == "none" && raids.Count == 7, $"no CAP, none of ours: {Of(cap)}; {Of(ours)}; {raids.Count}");
        Assert.True(!BattleFuel.EscortsGo(2, 1) && BattleFuel.EscortsGo(2, 0) && !BattleFuel.EscortsGo(0, 0), "escorts: one striker still on it; none; no striker there");
    }

    // A raid's flight has done its strike once each of its aircraft still on it has released every strike weapon it came in
    // with (anti-ship and land-attack missiles, bombs, a torpedo for ships); its air-to-air missiles, a SAM's anti-ship mode, its gun
    // and an ASW torpedo don't count. Not while one of it has some left, not before it is read, nor a flight that came in with none.
    public static void AStrikeIsDoneOnceItsStrikeWeaponsAreReleased()
    {
        IUnitCatalog catalog = TestWorld.NewSim().Catalog;
        IReadOnlyDictionary<string, int> R(params (string Ammo, int Count)[] rounds) => rounds.ToDictionary(r => r.Ammo, r => r.Count);
        Assert.True(new[] { "asm", "tlam", "bomb", "mk46s" }.All(a => BattleFuel.StrikeWeapon(catalog.Weapon(a)))
                    && !new[] { "aam", "sam", "shell", "mk46" }.Any(a => BattleFuel.StrikeWeapon(catalog.Weapon(a))) && !BattleFuel.StrikeWeapon(null), "strike weapons");
        IReadOnlyDictionary<string, int> came = R(("asm", 2), ("aam", 2), ("shell", 200)), none = R(("aam", 2)), unread = null;
        Assert.True(!BattleFuel.StrikeDone(catalog, new[] { (came, R(("asm", 1), ("aam", 2))) }), "one missile left");
        Assert.True(BattleFuel.StrikeDone(catalog, new[] { (came, R(("asm", 0), ("aam", 2), ("shell", 150))) }), "its missiles released, air-to-air ones and its gun left: done");
        Assert.True(!BattleFuel.StrikeDone(catalog, new[] { (came, none), (came, R(("asm", 2), ("aam", 2))) }), "one of the flight still with its two");
        Assert.True(BattleFuel.StrikeDone(catalog, new[] { (came, none), (none, none) }), "one released its missiles, one came in with none: done");
        Assert.True(BattleFuel.StrikeDone(catalog, new[] { (R(("bomb", 12)), R(("bomb", 0))) }), "its bombs dropped");
        Assert.True(!BattleFuel.StrikeDone(catalog, new[] { (none, none) }), "came in with none: no strike done");
        Assert.True(!BattleFuel.StrikeDone(catalog, new[] { (unread, none) }) && !BattleFuel.StrikeDone(catalog, new[] { (came, unread) }), "not read yet");
        Assert.True(!BattleFuel.StrikeDone(catalog, new (IReadOnlyDictionary<string, int>, IReadOnlyDictionary<string, int>)[0]) && !BattleFuel.StrikeDone(catalog, null),
                    "none on it");
    }
}
