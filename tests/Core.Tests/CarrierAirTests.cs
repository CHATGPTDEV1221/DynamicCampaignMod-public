using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.24, carrier flights on the map; alpha-findings F13) A carrier's fighters and E-2Cs on the campaign map (Sim/CarrierAir): the
// player's only. Launch takes the aircraft off the deck and the weapons from the carrier's magazine; the flight lands aboard wherever
// the carrier is now; Aboard + Aloft + Lost == Full; bingo is to the carrier; fighters and the E-2C only; the deck cycle; a carrier sunk
// loses her flights; ordered into port she waits for them; a relief from the same carrier; the carrier and her flights fight together.
internal static class CarrierAirTests
{
    // The wing catalogue (Kitty Hawk: 24 F-14As with AirToAir, 10 A-7Es, a 20,000-point magazine, "aam" 400 points) with the attack
    // aircraft as the game has them (an A-7E with no air-to-air loadout), and 4 E-2Cs (the AEW loadout) and 6 S-3As (ASW only) more.
    internal sealed class DeckCatalog : IUnitCatalog
    {
        private readonly CarrierWingTests.WingCatalog _wing = new CarrierWingTests.WingCatalog();
        public static readonly Dictionary<string, string> Lines = new Dictionary<string, string>
        {
            ["usn_f-14a"] = "Squadron1,12|Squadron2,12",
            ["usn_a-7e"] = "Squadron3,10",
            ["usn_e-2c"] = "Squadron4,4",
            ["usn_s-3a"] = "Squadron5,6",
        };

        // (0.25, base strikes from a deck) With Strikers, the A-7E also has a Strike loadout (6 Mk-82s an aircraft, 100 points each
        // in her magazine), for the tests that strike a base from her deck (no other test's wing changes).
        public bool Strikers;
        public const int StrikeBombs = 6, BombPoints = 100;

        public AircraftSpec Aircraft(string unitIni)
        {
            AircraftSpec spec = _wing.Aircraft(unitIni);
            if (unitIni == "usn_a-7e")
            {
                spec.Loadouts.RemoveAll(l => l.Name == "AirToAir");
                if (Strikers)
                {
                    spec.Loadouts.Add(new LoadoutSpec { Name = "Strike", ReadyUpMinutes = 30, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["bomb"] = StrikeBombs }, FuelKg = 6000 });
                    // (Item 2) And SEADAdvanced: 2 AGM-88As ("harm", AdvancedARM), a store her magazine holds none of.
                    spec.Loadouts.Add(new LoadoutSpec { Name = "SEADAdvanced", ReadyUpMinutes = 30, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["harm"] = 2 }, FuelKg = 6000 });
                }
            }
            if (unitIni == "usn_e-2c")
            {
                spec.Roles = new List<string> { "AEW", "ESM" };
                spec.Loadouts = new List<LoadoutSpec> { new LoadoutSpec { Name = "AEW", ReadyUpMinutes = 30, CoolDownMinutes = 60, FuelKg = 5000 } };
            }
            if (unitIni == "usn_s-3a")
            {
                spec.Roles = new List<string> { "MPA", "ASW" };
                spec.Loadouts = new List<LoadoutSpec> { new LoadoutSpec { Name = "ASW", ReadyUpMinutes = 30, CoolDownMinutes = 120, Weapons = { ["mk46"] = 4 }, FuelKg = 5000 } };
            }
            return spec;
        }

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _wing.Ship(unitIni);
            if (unitIni == "usn_cv_kitty_hawk")
            {
                spec.WingLines[""] = new Dictionary<string, string>(Lines);
                spec.AirGroup = AirWings.Counts(Lines);
            }
            return spec;
        }

        public WeaponSpec Weapon(string ammo)
        {
            WeaponSpec weapon = _wing.Weapon(ammo);
            if (Strikers && ammo == "bomb")
                weapon.AmmoPoints = BombPoints;
            if (Strikers && ammo == "harm")
            {
                weapon.SupplyCategory = "AdvancedARM";
                weapon.Asuw = true;
            }
            return weapon;
        }
        public string DisplayName(string unitIni) => _wing.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _wing.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _wing.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _wing.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _wing.AmmoCategory(ammo);
    }

    private const string Fighter = "usn_f-14a";
    private static readonly GeoPoint Sea = new GeoPoint(27.5, 125.0);

    // CVBG Kitty Hawk at sea in the East China Sea, the AI quiet.
    internal static (CampaignSim Sim, TaskForce Group, Hull Hawk) World(bool atSea = true, bool atEgress = false, bool strikers = false)
    {
        var catalog = new DeckCatalog { Strikers = strikers };
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        if (atSea)
        {
            sim.Orders.Sortie(group);
            // (`atEgress`: left where she came out of her port.)
            if (!atEgress)
                group.Position = Sea;
            group.LeavingPortUntil = default;
            group.Route.Clear();
        }
        return (sim, group, group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk"));
    }

    private static void Minutes(CampaignSim sim, int minutes, int each = 2)
    {
        for (int i = 0; i < minutes; i += each)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(each));
        }
    }

    // `count` F-14s armed and launched at once; the flight once it is up.
    private static Flight Launch(CampaignSim sim, Hull hawk, int count = 4, string name = "Tomcat 1", string type = Fighter, string loadout = "AirToAir")
    {
        PendingFlight pending = sim.Deck.Prepare(hawk, type, loadout, count, name, launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"armed ({refused})");
        for (int i = 0; i < 20 && !sim.State.Flights.Any(f => f.Name == name); i++)
            Minutes(sim, 4);
        return sim.State.Flights.Single(f => f.Name == name);
    }

    private static int AboardOf(CampaignSim sim, Hull hawk, string type) =>
        CarrierWings.Aboard(sim.Catalog.Ship(hawk.UnitIni), hawk).Where(g => g.Aircraft == type).Sum(g => g.Count);

    private static string Fine(CampaignSim sim) => string.Join("; ", StateInvariants.Check(sim.State));

    // The carriers' flights flying and arming (the AI's own are about too).
    private static (List<Flight> Flying, List<PendingFlight> Arming) Deck(CampaignSim sim) =>
        (sim.State.Flights.Where(f => f.CarrierHullId != 0).ToList(), sim.State.PendingFlights.Where(p => p.CarrierHullId != 0).ToList());

    // Launching arms the aircraft off the deck and from the carrier's magazine (as many points as their loadout costs), and they take
    // off over her place with their weapons.
    public static void CarrierLaunchTakesAircraftAndMagazine()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Assert.True(CarrierAir.IsCarrier(sim.Catalog, spec, hawk) && sim.Deck.Launchable(hawk, Fighter) == 24 && hawk.Wing == null, "a whole wing of 24 launchable Tomcats");
        double before = CarrierWings.PointsOf(spec, hawk);
        PendingFlight pending = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null && pending.CarrierHullId == hawk.Id && pending.SquadronId == 0 && pending.Airframes.Count == 4, $"armed ({refused})");
        Assert.True(AboardOf(sim, hawk, Fighter) == 20 && CarrierWings.AloftOf(sim.State, hawk) == 4, "four off the deck, aloft already while arming");
        Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - (before - 4 * 4 * 400)) < 1e-6, $"their 16 missiles from the magazine ({CarrierWings.PointsOf(spec, hawk):0} points)");
        Minutes(sim, 10);
        Assert.True(Deck(sim).Arming.Count == 1 && Deck(sim).Flying.Count == 0, "still arming (15 minutes)");
        Minutes(sim, 10);
        Flight flight = Deck(sim).Flying.Single();
        Assert.True(flight.CarrierHullId == hawk.Id && flight.SquadronId == 0 && flight.Airframes.Count == 4 && flight.Weapons["aam"] == 16, "up, with its weapons");
        // (0.25, audit F48: holding off her, a few miles out, for orders.)
        Assert.True(GeoPoint.DistanceNm(flight.Position, group.Position) < AirOperations.HoldOffNm + 1 && flight.MaxFuelNm > 0 && flight.HoldsOverCarrier, "over the carrier");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Tomcat 1 airborne from") && m.Text.Contains(hawk.Name)), "told");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // ((1.0.4: fields and carriers alike) A mission given to a flight still on her deck (Missions.Ground): its stand-in
    // at her place with her deck's range; armed, it takes off on it, told in one line, and doesn't hold off her.
    public static void AnOrderGivenOnDeckFliesFromHer()
    {
        var (sim, group, hawk) = World();
        PendingFlight pending = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 1", launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        Flight standIn = sim.Missions.StandIn(pending);
        LoadoutSpec loadout = sim.Catalog.Aircraft(Fighter).Loadout("AirToAir");
        Assert.True(standIn != null && GeoPoint.DistanceNm(standIn.Position, group.Position) < 0.01 && standIn.CarrierHullId == hawk.Id && standIn.SideId == group.SideId
                    && Math.Abs(standIn.MaxFuelNm - sim.Deck.DeckRangeNm(hawk, Fighter, loadout)) < 1e-6, "at her place, her deck's range");
        GeoPoint over = GeoPoint.Offset(group.Position, 0, 60);
        Assert.True(sim.Missions.Cap(standIn, over) == null && pending.Order?.Kind == MissionKind.Cap && pending.LaunchWhenReady, "ordered on deck");
        for (int i = 0; i < 30 && !sim.State.Flights.Any(f => f.Name == "Tomcat 1"); i++)
            Minutes(sim, 4);
        Flight flight = sim.State.Flights.Single(f => f.Name == "Tomcat 1");
        Assert.True(flight.Mission?.Kind == MissionKind.Cap && !flight.HoldsOverCarrier && flight.CarrierHullId == hawk.Id, "up on its patrol, not holding off her");
        SideMessage line = sim.State.Messages.Single(m => m.Text.StartsWith("Tomcat 1 airborne from", StringComparison.Ordinal));
        Assert.True(line.Text.StartsWith($"Tomcat 1 airborne from {hawk.Name} (AirToAir): on combat air patrol over ", StringComparison.Ordinal) && line.Level == MessageLevel.Routine,
                    $"one routine line: {line.Text}");
        Assert.True(Fine(sim) == "", $"the state holds: {Fine(sim)}");
    }

    // ((1.0.4) A strike ordered on her deck, she then sailing out of the target's reach before it is armed: it stays armed on her
    // deck, held, its order dropped, told once in plain words (no advice). And a deck's own refusal (no CAP for an A-7E) as a Notice reads.
    public static void ADeckOrderOutOfReachOnceArmedStaysAboard()
    {
        var (sim, group, hawk) = World(strikers: true);
        PendingFlight pending = sim.Deck.Prepare(hawk, "usn_a-7e", "Strike", 2, "Corsair 1", launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        Flight standIn = sim.Missions.StandIn(pending);
        BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.AirBase)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), group.Position)).First(b => sim.Strikes.Refused(standIn, b) == null);
        Assert.True(sim.Missions.StrikeBase(standIn, target) == null && pending.Order?.Kind == MissionKind.StrikeBase, "ordered on deck");
        string noCap = sim.Missions.Cap(standIn, GeoPoint.Offset(group.Position, 0, 60));
        Assert.True(AirOpsList.OrderDroppedText(hawk.Name, "Corsair 1", noCap) == $"{hawk.Name}: Corsair 1 is armed but can't fly its order: it has no air-to-air loadout: no combat air patrol from a deck. It waits for orders (AIR OPS).",
                    $"a deck's refusal as a Notice: {AirOpsList.OrderDroppedText(hawk.Name, "Corsair 1", noCap)}");
        GeoPoint at = sim.State.Position(target);
        group.Position = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, group.Position), 900);
        group.Route.Clear();
        for (int i = 0; i < 30 && pending.ReadyAt > sim.State.Now; i++)
            Minutes(sim, 4);
        Minutes(sim, 4);
        Assert.True(!sim.State.Flights.Any(f => f.Name == "Corsair 1") && sim.State.PendingFlights.Contains(pending) && pending.Order == null && !pending.LaunchWhenReady,
                    "armed on her deck, held, its order gone");
        string head = $"{hawk.Name}: Corsair 1 is armed but can't fly its order: {target.name} is out of Corsair 1's reach: ";
        var told = sim.State.Messages.Where(m => m.Text.StartsWith(head, StringComparison.Ordinal)).ToList();
        Assert.True(told.Count == 1 && told[0].Text.EndsWith(". It waits for orders (AIR OPS).") && !told[0].Text.Contains("Untick") && told[0].Level == MessageLevel.Notice,
                    $"told once: {sim.State.Messages.LastOrDefault(m => m.Text.Contains("Corsair 1"))?.Text}");
        Console.WriteLine($"        {told[0].Text}");
    }

    // The flight lands aboard wherever the carrier is now: homing on her as she sails, within LandingNm; the aircraft are back on her deck
    // and what they didn't fire in her magazine; they cool down by their loadout's cool-down before they launch again.
    public static void CarrierFlightLandsOnAMovingCarrier()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double full = CarrierWings.PointsOf(spec, hawk);
        Flight flight = Launch(sim, hawk);
        GeoPoint origin = group.Position;
        flight.Position = GeoPoint.Offset(origin, 90, 150);
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(origin, 0, 100), append: false) == null, "the carrier sails north");
        Minutes(sim, 60);
        Assert.True(GeoPoint.DistanceNm(group.Position, origin) > 15, $"she has moved ({GeoPoint.DistanceNm(group.Position, origin):0} nm)");
        sim.Orders.ReturnToBase(flight);
        Assert.True(flight.Returning && flight.LandingBaseId == null && sim.Air.HomeOf(flight).IsCarrier, "home is the carrier, not a field");
        for (int i = 0; i < 40 && sim.State.Flights.Contains(flight); i++)
        {
            Minutes(sim, 2);
            if (sim.State.Flights.Contains(flight) && flight.Route.Count > 0)
                Assert.True(GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, group.Position) < 12, "aimed at her place as she moves");
        }
        Assert.True(!sim.State.Flights.Contains(flight), "landed aboard");
        Assert.True(AboardOf(sim, hawk, Fighter) == 24 && CarrierWings.AloftOf(sim.State, hawk) == 0 && Math.Abs(CarrierWings.PointsOf(spec, hawk) - full) < 1e-6,
            $"the aircraft and the 16 unfired missiles back ({AboardOf(sim, hawk, Fighter)}, {CarrierWings.PointsOf(spec, hawk):0} of {full:0})");
        Assert.True(sim.State.Messages.Any(m => m.Text == $"Tomcat 1 landed aboard {hawk.Name}."), "told");
        Assert.True(sim.Deck.Launchable(hawk, Fighter) == 20 && sim.Deck.CoolingDown(hawk, Fighter) == 4, "the four cool down: not launchable");
        PendingFlight again = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 21, "Tomcat 2", launchWhenReady: false, out string refused);
        Assert.True(again == null && refused.Contains("Only 20"), refused);
        Minutes(sim, 125);
        Assert.True(sim.Deck.Launchable(hawk, Fighter) == 24 && hawk.Recovering.Count == 0, "launchable again after 120 minutes");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // Aircraft aloft are neither aboard nor lost: Missing stays the deck's shortfall, the wing is kept while they are out (never taken
    // for whole), "Replace lost aircraft" offers none for them, and one shot down is lost.
    public static void AircraftAloftAreNotMissing()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Flight flight = Launch(sim, hawk);
        PendingFlight arming = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out _);
        void Whole(string what)
        {
            foreach (var (type, count) in CarrierWings.Full(spec, hawk))
                Assert.True(AboardOf(sim, hawk, type) + CarrierWings.AloftOf(sim.State, hawk, type) + CarrierWings.LostOf(sim.State, spec, hawk, type) == count, $"{what}: {type} aboard + aloft + lost == full");
        }
        Whole("six aloft");
        Assert.True(CarrierWings.Missing(spec, hawk) == 6 && CarrierWings.AloftOf(sim.State, hawk) == 6 && CarrierWings.Lost(sim.State, spec, hawk) == 0 && hawk.Wing != null,
            "missing from the deck 6, aloft 6, lost none");
        Assert.True(sim.Wings.ReplenishCost(group).Aircraft == 0 && CarrierWings.Lines(spec, hawk) != null, "nothing to replace");
        // The deck's lines in a played battle: the wing less the aircraft aloft (no duplicates), none lost.
        Dictionary<string, int> lines = AirWings.Counts(CarrierWings.Lines(spec, hawk)).ToDictionary(g => g.Aircraft, g => g.Count);
        Assert.True(lines[Fighter] == 18 && lines.Values.Sum() == 44 - 6, $"the deck spawns the wing less those aloft ({lines[Fighter]} Tomcats)");
        flight.Airframes.RemoveAt(0);
        Whole("one shot down");
        Assert.True(CarrierWings.Lost(sim.State, spec, hawk) == 1 && sim.Wings.ReplenishCost(group).Aircraft == 1, "one lost: one to replace");
        sim.Deck.Cancel(arming);
        Whole("the arming stood down");
        Assert.True(AboardOf(sim, hawk, Fighter) == 20 && CarrierWings.AloftOf(sim.State, hawk) == 3, "the two back aboard");
        // ((Rework P2) The AI's cap on the player's aircraft, Shipyards.AircraftOf, went with its orders: its check here with it.)
    }

    // Bingo is the distance to the carrier's place, not to a field: a flight out of fuel for her turns for her though Kadena is nearer
    // her than she is.
    public static void BingoCountsTheCarriersPosition()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk);
        flight.Position = GeoPoint.Offset(group.Position, 90, 200);
        flight.Route.Add(new RoutePoint { Point = GeoPoint.Offset(group.Position, 90, 400), IsWaypoint = true });
        flight.FuelNm = 200 + AirOperations.ReserveNm(flight) + 30;
        Minutes(sim, 2);
        Assert.True(flight.Returning && flight.ReturnReason == "bingo fuel" && flight.LandingBaseId == null, $"bingo: {flight.ReturnReason}");
        Assert.True(flight.Route.Count == 1 && GeoPoint.DistanceNm(flight.Route[0].Point, group.Position) < 1, "bound for the carrier");
        Assert.True(sim.Air.DestinationOf(flight).HullId == hawk.Id && sim.Air.DestinationOf(flight).BaseId == null, "its destination is her deck");
        Minutes(sim, 40);
        Assert.True(!sim.State.Flights.Contains(flight) && AboardOf(sim, hawk, Fighter) == 24, "landed aboard her");
    }

    // A carrier entering a battle has her arming flights stood down, refunded: the aircraft back on the deck, the weapons in the magazine.
    public static void ArmingFlightsStandDownForABattle()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        PendingFlight held = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out string refused);
        Assert.True(held != null && AboardOf(sim, hawk, Fighter) == 20 && CarrierWings.PointsOf(spec, hawk) < 20000, refused);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(Deck(sim).Arming.Count == 0 && AboardOf(sim, hawk, Fighter) == 24 && CarrierWings.MagazineFull(spec, hawk) && hawk.Wing == null, "stood down, refunded");
        Assert.True(CarrierWings.Lines(spec, hawk) == null || AirWings.Counts(CarrierWings.Lines(spec, hawk)).Single(g => g.Aircraft == Fighter).Count == 24, "the deck she fights with is whole");
        Assert.True(plan.Units.Any(u => u.Hull == hawk) && sim.State.Messages.Any(m => m.Text.Contains("stood down")), "told");
    }

    // ((Audit L32, its second case) Play plans the battle, standing her arming flights down, before its mission is written. If that fails the player is
    // left on the contact screen.) Her flight goes back as it was: arming, as far on as it had got, its aircraft and weapons off her deck
    // again, told; once only; a new try stands it down afresh. PlayBattle does this on both of its failures.
    public static void AMissionNotWrittenPutsHerFlightsBack()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        PendingFlight arming = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out string refused);
        Assert.True(arming != null && AboardOf(sim, hawk, Fighter) == 20, $"(arming: {refused})");
        DateTime readyAt = arming.ReadyAt;
        double points = CarrierWings.PointsOf(spec, hawk);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Assert.True(Deck(sim).Arming.Count == 0 && AboardOf(sim, hawk, Fighter) == 24 && CarrierWings.MagazineFull(spec, hawk), "(stood down for the battle)");
        sim.Battles.PutBackStoodDown(plan);
        Assert.True(sim.State.PendingFlights.Contains(arming) && arming.ReadyAt == readyAt && AboardOf(sim, hawk, Fighter) == 20 && CarrierWings.PointsOf(spec, hawk) == points,
            $"back as it was ({AboardOf(sim, hawk, Fighter)} aboard, {CarrierWings.PointsOf(spec, hawk)} of {points} points)");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Tomcat 1") && m.Text.Contains("back")), "told");
        sim.Battles.PutBackStoodDown(plan);
        Assert.True(sim.State.PendingFlights.Count(p => p == arming) == 1 && AboardOf(sim, hawk, Fighter) == 20, "once only");
        sim.Battles.Plan(engagement, deployment);
        Assert.True(Deck(sim).Arming.Count == 0 && AboardOf(sim, hawk, Fighter) == 24 && CarrierWings.MagazineFull(spec, hawk), "a new try stands it down again");
        string ui = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI", "CampaignUI.cs"));
        int play = ui.IndexOf("private void PlayBattle(", StringComparison.Ordinal), next = ui.IndexOf("private AutoResolveViewModel _odds", play, StringComparison.Ordinal);
        Assert.True(play > 0 && next > play, "battle launch section");
        string launch = ui.Substring(play, next - play);
        bool Restores(string pattern) => System.Text.RegularExpressions.Regex.IsMatch(launch, pattern);
        Assert.True(Restores(@"void RefusePreparation\(string reason\)\s*\{\s*_sim\.Battles\.PutBackStoodDown\(plan\)") &&
            Restores(@"WriteMission\(plan, title\);[^}]*\}\s*catch \(Exception e\)\s*\{[^;]*;\s*RefusePreparation\("),
            "a failed mission write restores the original flight queue");
        Assert.True(Restores(@"void RefuseLaunch\(\)\s*\{[^}]*RefusePreparation\(") &&
            Restores(@"BattleSession\.Launch\(plan, mission, RefuseLaunch\);\s*\}\s*catch \(Exception e\)\s*\{[^}]*RefuseLaunch\(\);"),
            "both synchronous refusal and a delayed launch failure use the same flight restoration");
    }

    // ((Audit L32) Pressing Auto-resolve stood her arming flights down for good, Back or not.) The odds' plan (Plan's standDown false) leaves
    // her arming flight arming, nothing told, counted aboard as if stood down (ParkedReady, her rating as she fights); RESOLVE (StandDownReady)
    // stands it down, refunded and told.
    public static void TheOddsLeaveArmingCarrierFlightsArming()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        PendingFlight arming = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out string refused);
        Assert.True(arming != null && arming.Airframes.Any(a => a.Status == AirframeStatus.Arming), $"(arming: {refused})");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        int told = sim.State.Messages.Count;
        BattlePlan plan = sim.Battles.Plan(engagement, deployment, standDown: false);
        BattleUnit carrier = plan.Units.First(u => u.Hull == hawk);
        Assert.True(sim.State.PendingFlights.Contains(arming) && AboardOf(sim, hawk, Fighter) == 20 && sim.State.Messages.Count == told, "still arming, nothing told");
        Assert.True(CarrierWings.CameIn(spec, hawk, carrier.ParkedReady).Single(g => g.Aircraft == Fighter).Count == 24, "counted aboard as if stood down");
        var rated = CarrierWings.Rating(sim.Catalog, spec, hawk, carrier.ParkedReady);
        sim.Battles.StandDownReady(plan);
        Assert.True(!sim.State.PendingFlights.Contains(arming) && AboardOf(sim, hawk, Fighter) == 24 && CarrierWings.MagazineFull(spec, hawk), "RESOLVE: stood down, refunded");
        Assert.True(CarrierWings.Rating(sim.Catalog, spec, hawk) == rated && sim.State.Messages.Any(m => m.Text.Contains("Tomcat 1") && m.Text.Contains("stood down")), "rated as she fights, told");
    }

    // (0.25: all fixed-wing types launch from a carrier on the map, helicopters stay aboard for battles; 0.24: fighters and the
    // E-2C only) Every fixed-wing type flies from her deck in any of its loadouts, the A-7E in AntiShip, the S-3A in ASW, within the same
    // deck cycle and from her magazine (2 A-7Es: 4 Harpoons of her 16); a helicopter is refused, it stays aboard. Combat air patrol only
    // for a type with an air-to-air loadout (the Tomcat; not the E-2C, nor the A-7E or S-3A here): cover and search for all.
    public static void EveryFixedWingTypeLaunchesHelicoptersStayAboard()
    {
        var (sim, group, hawk) = World();
        var catalog = sim.Catalog;
        ShipSpec spec = catalog.Ship(hawk.UnitIni);
        Assert.True(new[] { Fighter, "usn_e-2c", "usn_a-7e", "usn_s-3a" }.All(t => CarrierAir.Eligible(catalog, t)) && !CarrierAir.Eligible(catalog, "usn_sh-2f"),
            "the Tomcat, E-2C, A-7E and S-3A fly; the helicopter doesn't");
        Assert.True(sim.Deck.Launchable(hawk, "usn_a-7e") == 10 && sim.Deck.Launchable(hawk, "usn_s-3a") == 6 && sim.Deck.Launchable(hawk, "usn_e-2c") == 4, "launchable counts");
        Assert.True(CarrierAir.Loadouts(catalog, "usn_a-7e", spec).Select(l => l.Name).SequenceEqual(new[] { "AntiShip" })
                    && CarrierAir.Loadouts(catalog, Fighter, spec).Any(l => l.Name == "AirToAir"), "every loadout of the type");
        Assert.True(CarrierAir.MayCap(catalog, Fighter) && !CarrierAir.MayCap(catalog, "usn_e-2c") && !CarrierAir.MayCap(catalog, "usn_a-7e") && !CarrierAir.MayCap(catalog, "usn_s-3a"),
            "combat air patrol: a type with an air-to-air loadout, not the E-2C");
        PendingFlight helo = sim.Deck.Prepare(hawk, "usn_sh-2f", "AirToAir", 1, "Seasprite 1", launchWhenReady: true, out string refused);
        Assert.True(helo == null && refused.Contains("stays aboard") && refused.Contains("helicopters"), refused);
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "NoSuchLoadout", 2, "Tomcat 9", false, out refused) == null && refused.Contains("can't fly"), refused);
        List<DeckTypeRow> rows = sim.Deck.Wing(hawk).Select(w => new DeckTypeRow(w.Type, w.Flies, w.Launchable)).ToList();
        Assert.True(rows.All(r => r.Flies) && rows.Single(r => r.Type == "usn_a-7e").Launchable == 10, "the panel's rows: all of this wing fly");

        // Two of each type armed at once: the eight places of her hour, whatever the type.
        int harpoons = CarrierWings.StoreOf(spec, hawk, "Harpoon");
        foreach (var (type, loadout, name) in new[] { ("usn_a-7e", "AntiShip", "Corsair 1"), ("usn_s-3a", "ASW", "Viking 1"), ("usn_e-2c", "AEW", "Hawkeye 1"), (Fighter, "AirToAir", "Tomcat 1") })
            Assert.True(sim.Deck.Prepare(hawk, type, loadout, 2, name, launchWhenReady: true, out refused) != null, $"{name} armed ({refused})");
        Assert.True(CarrierWings.StoreOf(spec, hawk, "Harpoon") == harpoons - 4 && AboardOf(sim, hawk, "usn_a-7e") == 8,
            $"the A-7Es' Harpoons from her magazine ({CarrierWings.StoreOf(spec, hawk, "Harpoon")} of {harpoons})");
        Assert.True(sim.Deck.CycleUsed(hawk) == 8 && sim.Deck.CycleLeft(hawk) == 0 && sim.Deck.Prepare(hawk, "usn_a-7e", "AntiShip", 1, "Corsair 2", false, out refused) == null
                    && refused.Contains("this hour"), $"one deck cycle for every type ({sim.Deck.CycleUsed(hawk)}: {refused})");
        Minutes(sim, 34);
        Flight corsairs = Deck(sim).Flying.Single(f => f.Name == "Corsair 1"), vikings = Deck(sim).Flying.Single(f => f.Name == "Viking 1");
        Flight hawkeye = Deck(sim).Flying.Single(f => f.Name == "Hawkeye 1"), tomcats = Deck(sim).Flying.Single(f => f.Name == "Tomcat 1");
        Assert.True(corsairs.CarrierHullId == hawk.Id && corsairs.LoadoutName == "AntiShip" && corsairs.Weapons["asm"] == 4 && vikings.Weapons["mk46"] == 8 && hawk.Launches.Sum(l => l.Count) == 8,
            "all up in their loadouts, eight launches this hour");
        Assert.True(sim.Missions.Cap(corsairs, GeoPoint.Offset(group.Position, 90, 80)) is string corsairCap && corsairCap.Contains("no air-to-air loadout"), "no combat air patrol for the A-7E");
        Assert.True(sim.Missions.Cover(corsairs, group) == null && corsairs.Mission.Kind == MissionKind.Cover, "the A-7Es cover a group");
        Assert.True(sim.Missions.Search(vikings, GeoPoint.Offset(group.Position, 180, 80)) == null && vikings.Mission.Kind == MissionKind.Search, "the S-3As search an area");
        Assert.True(sim.Missions.Cap(hawkeye, GeoPoint.Offset(group.Position, 90, 80)) is string noCap && noCap.Contains("early-warning"), "no combat air patrol for the E-2C");
        Assert.True(sim.Missions.Cover(hawkeye, group) == null && hawkeye.Mission.Kind == MissionKind.Cover, "it covers a group");
        Assert.True(sim.Missions.Search(hawkeye, GeoPoint.Offset(group.Position, 90, 80)) == null && hawkeye.Mission.Kind == MissionKind.Search, "it searches an area");
        Assert.True(sim.Missions.Cap(tomcats, GeoPoint.Offset(group.Position, 270, 60)) == null && tomcats.Mission.Kind == MissionKind.Cap, "the Tomcats fly a combat air patrol");
        // (A fighter in AirToAir can't strike a base: the strike loadout, as a field's.)
        BaseDefinition enemy = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red");
        Assert.True(sim.Missions.StrikeBase(tomcats, enemy) is string noStrike && noStrike.Contains("needs a strike loadout"), "a strike loadout needed");
        Assert.True(sim.Orders.SetCourse(tomcats, GeoPoint.Offset(group.Position, 90, 100), append: false) == null, "fly here");
    }

    // (0.25: base strikes from carriers now allowed, reversing 0.24) Four A-7Es in Strike off her deck: their 24 bombs drawn
    // from her magazine as they arm, four places of her deck cycle. Strike a base is ranged there and back to her place now (her moving
    // away puts it out of reach on the same fuel); over the base it is settled as a field's strike (the runway out, its SAM sites
    // firing), the bombs spent, and the flight turns for her, homes on her as she sails and lands aboard: her A-7Es back less any shot
    // down (lost from her wing), her magazine short of the bombs dropped.
    public static void ACarrierFlightStrikesABaseAndLandsAboard()
    {
        var (sim, group, hawk) = World(strikers: true);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        const string attack = "usn_a-7e";
        double full = CarrierWings.PointsOf(spec, hawk), drawn = 4 * DeckCatalog.StrikeBombs * DeckCatalog.BombPoints;
        Assert.True(CarrierAir.Loadouts(sim.Catalog, attack, spec).Any(l => l.Name == "Strike"), "the A-7E's Strike loadout is offered");
        Flight corsairs = Launch(sim, hawk, 4, "Corsair 1", attack, "Strike");
        Assert.True(corsairs.Weapons["bomb"] == 24 && Math.Abs(CarrierWings.PointsOf(spec, hawk) - (full - drawn)) < 1e-6 && hawk.Launches.Sum(l => l.Count) == 4 && sim.Deck.CycleUsed(hawk) == 4,
            $"armed from her magazine ({CarrierWings.PointsOf(spec, hawk):0} of {full:0} points), four places of her hour");

        BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.AirBase)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), group.Position)).First();
        GeoPoint at = sim.State.Position(target), carrier = group.Position;
        corsairs.Position = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, carrier), 60);
        corsairs.Route.Clear();
        corsairs.HoldsOverCarrier = false;
        double way = GeoPoint.DistanceNm(corsairs.Position, at) + GeoPoint.DistanceNm(at, carrier);
        corsairs.FuelNm = way + AirOperations.ReserveNm(corsairs) + 5;
        Assert.True(sim.Strikes.Refused(corsairs, target) == null, $"within reach there and back to her ({sim.Strikes.Refused(corsairs, target)})");
        group.Position = GeoPoint.Offset(carrier, GeoPoint.BearingDeg(at, carrier), 30);
        Assert.True(sim.Strikes.Refused(corsairs, target) is string far && far.Contains("out of") && far.Contains("reach"), "her 30 nm farther off: out of reach on the same fuel");
        group.Position = carrier;
        corsairs.FuelNm = corsairs.MaxFuelNm;
        Assert.True(sim.Missions.StrikeBase(corsairs, target) == null && corsairs.Mission?.Kind == MissionKind.StrikeBase, "Strike a base from her deck");

        for (int i = 0; i < 30 && sim.State.Flights.Contains(corsairs) && corsairs.Mission != null; i++)
            Minutes(sim, 2);
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains($"Air strike on {target.name}")) && sim.State.StrikesTaken.Count > 0, "struck, as a field's strike");
        int lost = 4 - (sim.State.Flights.Contains(corsairs) ? corsairs.Airframes.Count : 0);
        Assert.True(CarrierWings.LostOf(sim.State, spec, hawk, attack) == lost && AboardOf(sim, hawk, attack) + CarrierWings.AloftOf(sim.State, hawk, attack) + lost == 10,
            $"those shot down lost from her wing ({lost}): aboard + aloft + lost == full");
        // (Seeded by the flight, the base and the minute: the same each run, some get through.)
        Assert.True(lost < 4 && corsairs.Returning && corsairs.Weapons["bomb"] == 0 && sim.Air.HomeOf(corsairs).HullId == hawk.Id, $"its bombs spent, home to her ({lost} lost)");

        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(carrier, 90, 100), append: false) == null, "she sails on");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(corsairs); i++)
            Minutes(sim, 2);
        Assert.True(!sim.State.Flights.Contains(corsairs) && AboardOf(sim, hawk, attack) == 10 - lost && CarrierWings.AloftOf(sim.State, hawk, attack) == 0,
            $"landed aboard her ({AboardOf(sim, hawk, attack)} aboard, {lost} lost)");
        Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - (full - drawn)) < 1e-6, $"the bombs dropped are gone from her magazine ({CarrierWings.PointsOf(spec, hawk):0})");
        Assert.True(sim.State.Messages.Any(m => m.Text == $"Corsair 1 landed aboard {hawk.Name}.") && sim.Deck.CoolingDown(hawk, attack) == 4 - lost, "told, cooling down");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // Four A-7Es in Strike off Kitty Hawk at sea (strikers), up, and the enemy's nearest airfield.
    private static (CampaignSim Sim, TaskForce Group, Hull Hawk, Flight Corsairs, BaseDefinition Target) Strikers()
    {
        var (sim, group, hawk) = World(strikers: true);
        Flight corsairs = Launch(sim, hawk, 4, "Corsair 1", "usn_a-7e", "Strike");
        BaseDefinition target = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.AirBase)
            .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), group.Position)).First();
        return (sim, group, hawk, corsairs, target);
    }

    // (0.25, item 2) A deck strike with her gone has no home: refused, said so. An A-7E with a strike loadout is refused a
    // combat air patrol, its strike named; the A-7E of the plain wing (no strike loadout) isn't told of one.
    public static void ADeckStrikeWithHerGoneIsRefused()
    {
        var (sim, group, hawk, corsairs, target) = Strikers();
        Assert.True(sim.Missions.Cap(corsairs, GeoPoint.Offset(group.Position, 90, 60)) is string cap && cap.Contains("(usn_a-7e) has no air-to-air loadout") && cap.Contains("strikes a base"),
            "no CAP; armed to strike, it strikes a base");
        Assert.True(sim.Strikes.Refused(corsairs, target) == null, $"within reach of her ({sim.Strikes.Refused(corsairs, target)})");
        group.Ships.Remove(hawk);
        Assert.True(sim.Strikes.Refused(corsairs, target) is string gone && gone.Contains("carrier is gone"), "her gone: refused");

        var (plain, plainGroup, plainHawk) = World();
        Flight attack = Launch(plain, plainHawk, 2, "Corsair 1", "usn_a-7e", "AntiShip");
        Assert.True(plain.Missions.Cap(attack, GeoPoint.Offset(plainGroup.Position, 90, 60)) is string noStrike && noStrike.Contains("no air-to-air loadout") && !noStrike.Contains("strikes a base"),
            "no strike named for a type with no strike loadout");
    }

    // (0.25, item 2) A loadout needing a store her magazine never holds (the A-7E's SEADAdvanced: AGM-88As, AdvancedARM) is
    // refused saying so, not as a shortage; a buddy tanker's loadout is known as one (AIR OPS says it refuels in battles only).
    public static void ALoadoutHerMagazineNeverHoldsIsNamed()
    {
        var (sim, group, hawk) = World(strikers: true);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        AircraftSpec corsair = sim.Catalog.Aircraft("usn_a-7e");
        Assert.True(CarrierAir.StoresMissing(sim.Catalog, spec, hawk, corsair.Loadout("SEADAdvanced")).SequenceEqual(new[] { "AdvancedARM" })
                    && CarrierAir.StoresMissing(sim.Catalog, spec, hawk, corsair.Loadout("AntiShip")).Count == 0 && CarrierAir.StoresMissing(sim.Catalog, spec, hawk, corsair.Loadout("Strike")).Count == 0,
            "AdvancedARM is missing; her Harpoons and points are not");
        PendingFlight pending = sim.Deck.Prepare(hawk, "usn_a-7e", "SEADAdvanced", 2, "Corsair 2", false, out string refused);
        Assert.True(pending == null && refused.Contains("magazine holds no AdvancedARM"), refused);
        Assert.True(CarrierAir.BuddyTanker(new LoadoutSpec { Name = "Tanker" }) && !CarrierAir.BuddyTanker(new LoadoutSpec { Name = "Strike" }) && !CarrierAir.BuddyTanker(new LoadoutSpec { Name = "AEW" }),
            "a buddy tanker's loadout");
    }

    // (0.25, item 2) A deck strike on its way when she is ordered into port: called home with the others (PortOrdered), its
    // mission over; it lands aboard and its bombs go back into her magazine (whole again); nothing struck.
    public static void ADeckStrikeIsCalledHomeByAPortOrder()
    {
        var (sim, group, hawk, corsairs, target) = Strikers();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double full = CarrierWings.Capacity(spec, hawk).Points;
        Assert.True(CarrierWings.PointsOf(spec, hawk) < full && sim.Missions.StrikeBase(corsairs, target) == null && corsairs.Mission?.Kind == MissionKind.StrikeBase, "on its way to strike");
        BaseDefinition port = sim.State.Base(group.SailedFrom);
        Assert.True(sim.Orders.SetCourse(group, sim.State.Position(port), append: false) == null && group.DestinationPortId == port.id, "she is ordered into port");
        Assert.True(corsairs.Returning && corsairs.Mission == null && corsairs.ReturnReason.Contains("entering port"), $"the strike is called home ({corsairs.ReturnReason})");
        for (int i = 0; i < 60 && sim.State.Flights.Contains(corsairs); i++)
            Minutes(sim, 2);
        Assert.True(!sim.State.Flights.Contains(corsairs) && AboardOf(sim, hawk, "usn_a-7e") == 10 && Math.Abs(CarrierWings.PointsOf(spec, hawk) - full) < 1e-6,
            $"landed aboard, its bombs back in her magazine ({CarrierWings.PointsOf(spec, hawk):0} of {full:0})");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains($"Air strike on {target.name}")), "nothing struck");
    }

    // (0.25, item 2, with item 1) A-7Es armed in Strike and held wait ready on her deck in a battle played, in their
    // loadout, under her A-7E squadron, as her fighters do; their bombs' load on top of her magazine for the ready-up task.
    public static void AStrikeFlightWaitsReadyOnDeck()
    {
        var (sim, group, hawk) = World(strikers: true);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        PendingFlight held = sim.Deck.Prepare(hawk, "usn_a-7e", "Strike", 4, "Corsair 1", launchWhenReady: false, out string refused);
        Assert.True(held != null, refused);
        Minutes(sim, 34);
        Assert.True(sim.State.PendingFlights.Contains(held) && sim.Battles.IsHeldArmed(held) && sim.Battles.ReadiesOnDeck(held), "armed and held");
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit carrier = plan.Units.First(u => u.Hull == hawk);
        ParkedReady ready = carrier.ParkedReady.SingleOrDefault();
        Assert.True(sim.State.PendingFlights.Contains(held) && ready != null && ready.Pending == held && ready.UnitIni == "usn_a-7e" && ready.LoadoutName == "Strike"
                    && ready.Squadron == "Squadron3" && ready.Airframes.Count == 4, "ready on her deck in Strike, under her A-7E squadron");
        Assert.True(CarrierWings.CameIn(spec, hawk, carrier.ParkedReady).Single(g => g.Aircraft == "usn_a-7e").Count == 10, "she brings all ten A-7Es into the battle");
        WingDraw load = CarrierWings.ReadyLoad(sim.Catalog, carrier.ParkedReady);
        Assert.True(Math.Abs(load.Points - 4 * DeckCatalog.StrikeBombs * DeckCatalog.BombPoints) < 1e-6, $"their bombs' load on top of her magazine ({load.Points:0} points)");
    }

    private sealed class DeckTypeRow
    {
        public readonly string Type;
        public readonly bool Flies;
        public readonly int Launchable;
        public DeckTypeRow(string type, bool flies, int launchable)
        {
            Type = type;
            Flies = flies;
            Launchable = launchable;
        }
    }

    // The deck cycle: aircraft launched in the last 60 minutes (and those arming) at most Midway 6, Forrestal, Kitty Hawk and America 8,
    // Enterprise and Nimitz 10; a Kitty Hawk hull named Midway is Midway.
    public static void DeckCycleHoldsPerClass()
    {
        Assert.True(CarrierAir.CycleOf(new Hull { UnitIni = "usn_cv_kitty_hawk", Name = "Midway CV-41" }) == 6, "Midway, a Kitty Hawk hull by name");
        Assert.True(CarrierAir.CycleOf(new Hull { UnitIni = "usn_cv_kitty_hawk", Name = "Kitty Hawk CV-63" }) == 8 && CarrierAir.CycleOf(new Hull { UnitIni = "usn_cv_forrestal_75", Name = "Forrestal CV-59" }) == 8
                    && CarrierAir.CycleOf(new Hull { UnitIni = "usn_cv_america_79", Name = "America CV-66" }) == 8, "Forrestal, Kitty Hawk, America: 8");
        Assert.True(CarrierAir.CycleOf(new Hull { UnitIni = "usn_cvn_enterprise", Name = "Enterprise CVN-65" }) == 10 && CarrierAir.CycleOf(new Hull { UnitIni = "usn_cvn_nimitz", Name = "Nimitz CVN-68" }) == 10, "Enterprise, Nimitz: 10");

        var (sim, group, hawk) = World();
        hawk.Name = "Kitty Hawk CV-63";
        Assert.True(sim.Deck.CycleLeft(hawk) == 8, "eight an hour");
        Flight first = Launch(sim, hawk, 4, "Tomcat 1");
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 2", launchWhenReady: true, out string refused) != null, refused);
        Assert.True(sim.Deck.CycleLeft(hawk) == 0, "the arming hold their places");
        PendingFlight ninth = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 1, "Tomcat 3", launchWhenReady: true, out refused);
        Assert.True(ninth == null && refused.Contains("0 more aircraft this hour") && refused.Contains("8 an hour"), refused);
        Minutes(sim, 30);
        Assert.True(sim.State.Flights.Count(f => f.CarrierHullId == hawk.Id) == 2 && sim.Deck.CycleLeft(hawk) == 0, $"eight launched in the hour ({sim.State.Flights.Count} flights, {sim.State.PendingFlights.Count} arming, {sim.Deck.CycleLeft(hawk)} left, {hawk.Launches.Count} launches)");
        Minutes(sim, 35);
        Assert.True(sim.Deck.CycleLeft(hawk) >= 4, $"the first four's places are free after the hour ({sim.Deck.CycleLeft(hawk)})");
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 4", launchWhenReady: false, out refused) != null, refused);

        (sim, group, hawk) = World();
        hawk.Name = "Midway CV-41";
        Assert.True(sim.Deck.CycleLeft(hawk) == 6, "Midway: six an hour");
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out refused) != null, refused);
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 2", launchWhenReady: false, out refused) == null && refused.Contains("2 more"), refused);
        Assert.True(sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out refused) != null, refused);
    }

    // No launch in port.
    public static void NoLaunchInPort()
    {
        var (sim, group, hawk) = World(atSea: false);
        Assert.True(!group.AtSea, "in port");
        PendingFlight pending = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 1", launchWhenReady: true, out string refused);
        Assert.True(pending == null && refused.Contains("in port") && Deck(sim).Arming.Count == 0 && hawk.Wing == null, refused);
    }

    // (0.25, Batch 10) A carrier sunk in a battle with flights aloft, one of them in the battle: the campaign's loss
    // log has each aircraft once (the two shot down in the battle; the rest of that flight and the other flight aloft when she was
    // lost, named after the battle and written after its lines), and her air wing's record is marked lost.
    public static void ASunkCarriersFlightsAreLoggedOnce()
    {
        var (sim, group, hawk) = World();
        Flight inBattle = Launch(sim, hawk, 4, "Tomcat 1");
        Flight away = Launch(sim, hawk, 2, "Tomcat 2");
        var plan = new BattlePlan { Engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "hawk", SideId = "blue", UnitIni = hawk.UnitIni, Kind = BattleUnitKind.Ship, Hull = hawk, TaskForce = group,
                                        GroupName = group.Name, GroupId = group.Id, Position = group.Position });
        for (int i = 0; i < 4; i++)
            plan.Units.Add(new BattleUnit { Tag = $"tc{i}", SideId = "blue", UnitIni = Fighter, Kind = BattleUnitKind.Aircraft, Flight = inBattle, Airframe = inBattle.Airframes[i],
                                            GroupName = inBattle.Name, GroupId = inBattle.Id, Position = inBattle.Position, LoadoutName = inBattle.LoadoutName });
        sim.Battles.Apply(plan, new HashSet<string> { "hawk", "tc0", "tc1" }, 0.5);
        List<LogEntry> losses = sim.State.Log.Losses;
        List<LogEntry> aircraft = losses.Where(e => e.Kind == RecapKind.Aircraft).ToList();
        LogEntry carrier = losses.Single(e => e.Kind == RecapKind.Ship);
        Assert.True(carrier.Name == hawk.Name && carrier.Event == "Battle", $"her line ({carrier.Name}: {carrier.Event})");
        Assert.True(aircraft.Sum(e => e.Count) == 6, $"each aircraft once, 6 in all: {string.Join(" / ", aircraft.Select(e => $"{e.Count} {e.Name}: {e.Event}"))}");
        Assert.True(aircraft.Where(e => e.Event == "Battle").Sum(e => e.Count) == 2, "the two shot down in it");
        List<LogEntry> aloft = aircraft.Where(e => e.Event != "Battle").ToList();
        Assert.True(aloft.Sum(e => e.Count) == 4 && aloft.All(e => e.Event == $"Battle: aloft when {hawk.Name} was lost" && e.Seq > carrier.Seq && e.Unit == $"{Hull.ShortName(hawk.Name)} air wing"),
                    $"the rest aloft, after her line, named after the battle: {string.Join(" / ", aloft.Select(e => $"{e.Count} {e.Unit}: {e.Event} ({e.Seq} > {carrier.Seq})"))}");
        Assert.True(sim.State.Log.Honours[CampaignLogs.WingKeyOf(hawk.Id)].LostAt == sim.State.Now && sim.State.Log.Honours[CampaignLogs.KeyOf(hawk)].LostAt == sim.State.Now,
                    "her record and her wing's marked lost");
        Assert.True(sim.State.Log.Held == null, "nothing held after the battle");
    }

    // A carrier sunk loses her flights aloft (flying and arming) at once, in one message.
    public static void SunkCarrierLosesItsFlights()
    {
        var (sim, group, hawk) = World();
        Launch(sim, hawk, 4, "Tomcat 1");
        Launch(sim, hawk, 2, "Hawkeye 1", "usn_e-2c", "AEW");
        sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out _);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        int messages = sim.State.Messages.Count;
        group.Ships.Remove(hawk);
        sim.Battles.CarriersLost(engagement, new[] { new BattleUnit { Tag = "hawk", SideId = "blue", UnitIni = hawk.UnitIni, Kind = BattleUnitKind.Ship, Hull = hawk, TaskForce = group } });
        List<SideMessage> told = sim.State.Messages.Skip(messages).ToList();
        Assert.True(!sim.State.Flights.Any(f => f.CarrierHullId != 0) && !sim.State.PendingFlights.Any(p => p.CarrierHullId != 0), $"every flight aloft lost at once ({sim.State.Flights.Count} flying, {sim.State.PendingFlights.Count} arming)");
        Assert.True(told.Count == 1 && told[0].Level == MessageLevel.Alert && told[0].Text.Contains("Tomcat 1") && told[0].Text.Contains("Hawkeye 1") && told[0].Text.Contains("Tomcat 2") && told[0].Text.Contains("lost with her"),
            $"one message: {string.Join(" / ", told.Select(t => t.Text))}");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // Ordered into port with flights aloft, the carrier calls them home and enters port only once all are aboard, the player told she waits.
    public static void PortWaitsForRecovery()
    {
        var (sim, group, hawk) = World(atEgress: true);
        BaseDefinition port = sim.State.Base(group.SailedFrom);
        GeoPoint portAt = sim.State.Position(port);
        Flight flight = Launch(sim, hawk);
        // The flight is so far off that she is at the port long before it is home.
        double hoursToPort = GeoPoint.DistanceNm(group.Position, portAt) / 20;
        flight.Position = GeoPoint.Offset(group.Position, 270, Math.Min(1250, 540 * (hoursToPort + 0.7)));
        flight.FuelNm = flight.MaxFuelNm;
        Assert.True(sim.Orders.SetCourse(group, portAt, append: false) == null && group.DestinationPortId == port.id, "ordered into port");
        Assert.True(flight.Returning && flight.ReturnReason.Contains("entering port"), $"the flight is called home ({flight.ReturnReason})");
        for (int i = 0; i < 400 && GeoPoint.DistanceNm(group.Position, portAt) > 5 && sim.State.Flights.Contains(flight); i++)
            Minutes(sim, 2);
        Assert.True(sim.State.Flights.Contains(flight), "the flight is still aloft when she is there");
        for (int i = 0; i < 10; i++)
        {
            Minutes(sim, 2);
            Assert.True(!sim.State.Flights.Contains(flight) || group.AtSea, "she waits outside while a flight is aloft");
        }
        int told = sim.State.Messages.Count(m => m.Text.Contains("waits off") && m.Text.Contains("until her aircraft are aboard"));
        Assert.True(sim.State.Flights.Contains(flight) && group.AtSea && told == 1, $"waiting, told once ({told}x)");
        Minutes(sim, 180);
        Assert.True(Deck(sim).Flying.Count == 0 && AboardOf(sim, hawk, Fighter) == 24, "all aboard");
        Minutes(sim, 10);
        Assert.True(!group.AtSea && group.PortId == port.id, "then she enters port");
    }

    // One onto her own deck means land aboard; going home, it flies for her, not for the field it is over. ((Decks and fields)
    // A course onto a field of ours lands it there now, DecksAndFieldsTests; before, refused: "own deck only".)
    public static void ACarrierFlightGoingHomeFliesForHer()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk);
        GeoPoint kadena = sim.State.Position(sim.State.Base("kadena"));
        flight.Position = GeoPoint.Offset(group.Position, 90, 100);
        Assert.True(sim.Orders.SetCourse(flight, GeoPoint.Offset(group.Position, 0, 5), append: false) == null && flight.Returning && sim.Air.DestinationOf(flight).IsCarrier, "a course onto her deck is home");
        // Not even short of fuel: no field is its home.
        flight.Returning = false;
        flight.Route.Clear();
        flight.Position = kadena;
        flight.FuelNm = 290;
        Minutes(sim, 2);
        Assert.True(sim.State.Flights.Contains(flight) && flight.Returning && flight.LandingBaseId == null, "it flies for the carrier, not the field it is over");
    }

    // Hulls move between groups (a split at sea): home is where the hull's group is now.
    public static void HomeFollowsTheHullThroughASplit()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk);
        Assert.True(GeoPoint.DistanceNm(sim.Air.HomeOf(flight).Point, group.Position) < 0.001, "home is her group's place");
        var (split, refused) = sim.Orders.SplitAtSea(group, new List<int> { group.Ships.IndexOf(hawk) }, "Hawk alone");
        Assert.True(split != null, refused);
        split.Position = GeoPoint.Offset(group.Position, 45, 30);
        Home home = sim.Air.HomeOf(flight);
        Assert.True(home.HullId == hawk.Id && GeoPoint.DistanceNm(home.Point, split.Position) < 0.001 && home.Name == hawk.Name, "her new group's place");
        Assert.True(sim.Deck.GroupOf(hawk) == split && sim.Deck.HullOf(hawk.Id, out TaskForce found) == hawk && found == split, "looked up each time");
    }

    // A relieved patrol from the carrier: the relief armed from the same deck, launched in time, taking over; held back when the deck
    // cycle is full, until a place is free.
    public static void ReliefFromTheCarrier()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        GeoPoint over = GeoPoint.Offset(group.Position, 90, 150);
        Assert.True(sim.Missions.Cap(flight, over, relieved: true) == null, "on combat air patrol, relieved");
        ReliefStation station = sim.State.ReliefStations.Single();
        Assert.True(station.CarrierHullId == hawk.Id && station.BaseId == null && station.SquadronId == 0 && station.Count == 2 && station.UnitIni == Fighter, "a station on her deck");
        // The cycle full (2 launched + 6 held): the relief waits and is told once.
        PendingFlight filler = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 6, "Tomcat 9", launchWhenReady: false, out string refused);
        Assert.True(filler != null, refused);
        flight.FuelNm = GeoPoint.DistanceNm(over, group.Position) + AirOperations.ReserveNm(flight) + flight.SpeedKnots * 40 / 60;
        for (int i = 0; i < 40 && !station.Waiting; i++)
            Minutes(sim, 2);
        Assert.True(station.Waiting && station.ReliefPendingId == 0 && sim.State.Messages.Count(m => m.Text.Contains("no relief for") && m.Text.Contains("deck can launch")) == 1, "waiting for a place on the deck");
        sim.Deck.Cancel(filler);
        Flight relief = null;
        for (int i = 0; i < 120 && relief == null; i++)
        {
            Minutes(sim, 2);
            if (station.ReliefFlightId != 0)
                relief = sim.State.Flights.Single(f => f.Id == station.ReliefFlightId);
        }
        Assert.True(relief != null && relief.CarrierHullId == hawk.Id && relief.Airframes.Count == 2 && relief.Mission.Kind == MissionKind.Cap && relief.Mission.StationId == station.Id,
            "the relief flies out from the same carrier");
        for (int i = 0; i < 120 && station.FlightId != relief.Id; i++)
            Minutes(sim, 2);
        Assert.True(station.FlightId == relief.Id && flight.Returning, "it takes over as the old flight turns home");
        // Her sunk, the station ends.
        group.Ships.Remove(hawk);
        Minutes(sim, 2);
        Assert.True(!sim.State.ReliefStations.Any(), "no station without her");
    }

    // A contact with a carrier brings all her flights aloft into it, wherever they are; one with any of her flights brings in her group
    // and so her other flights: always fighting (in the contact itself), each at its real place.
    public static void ContactLinksTheCarrierAndHerFlights()
    {
        var (sim, group, hawk) = World();
        Flight near = Launch(sim, hawk, 2, "Tomcat 1");
        Flight far = Launch(sim, hawk, 2, "Tomcat 2");
        far.Position = GeoPoint.Offset(group.Position, 90, 600);
        near.Position = GeoPoint.Offset(group.Position, 180, 150);
        TaskForce red = sim.State.TaskForces.First(t => t.SideId == "red");
        Engagement New(Mover ours) => new Engagement { Id = sim.State.NextId(), Point = ours.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red", Contacts = { ours, red } };

        Engagement viaCarrier = New(group);
        sim.Battles.Link(viaCarrier);
        Assert.True(viaCarrier.Contacts.Contains(near) && viaCarrier.Contacts.Contains(far) && viaCarrier.Linked.Contains(far.Id), "the carrier brings all her flights, wherever they are");
        Assert.True(sim.Battles.InReach(viaCarrier, "blue").Contains(far), "even 600 nm off: in reach, always fighting");

        Engagement viaFlight = New(far);
        sim.Battles.Link(viaFlight);
        Assert.True(viaFlight.Contacts.Contains(group) && viaFlight.Contacts.Contains(near) && viaFlight.Linked.Contains(group.Id) && viaFlight.Linked.Contains(near.Id), "a flight brings her group, and so her other flights");
        List<Mover> ours = sim.Battles.InReach(viaFlight, "blue");
        Assert.True(ours.Contains(group) && ours.Contains(near) && ours.Contains(far), "all in reach, at their real places");

        // Planned as they stand: each flight's aircraft where it is, bound for the carrier.
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        deployment.Flights.Add(far);
        deployment.Flights.Add(near);
        BattlePlan plan = sim.Battles.Plan(viaFlight, deployment);
        BattleUnit aircraft = plan.Units.First(u => u.Flight == far);
        Assert.True(GeoPoint.DistanceNm(aircraft.Position, far.Position) < 5 && aircraft.HomeField is GeoPoint home && GeoPoint.DistanceNm(home, group.Position) < 0.5, "at its real place, home her place");
        Assert.True(plan.Units.Count(u => u.Flight == far || u.Flight == near) == 4, "four Tomcats");
    }

    // (0.25, battle fixes item 3: a land-based F/A-18 never makes for a carrier, no emergency divert) A ship's deck is a
    // home in a played battle only for her own flights: a land-based F/A-18 (or a field's sortie) the game gave Nimitz's deck has
    // none (it flies home, the mod's way); a carrier's flight on her deck keeps it, on another carrier's is given her own (none when
    // she isn't in the battle), and with no home or a field is given her when she is there; one with a field or none and no ship is
    // left to the far-RTB rule (Keep). A carrier's flight never has a field as its home in the battle, even short of fuel.
    public static void ADeckIsAHomeOnlyForHerOwnFlights()
    {
        var nimitz = new BattleUnit { Tag = "nimitz", SideId = "blue", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 501 } };
        var hawk = new BattleUnit { Tag = "hawk", SideId = "blue", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 502 } };
        var field = new BattleUnit { Tag = "kadena", SideId = "blue", Kind = BattleUnitKind.Field, Position = new GeoPoint(26.35, 127.77) };
        var hornet = new BattleUnit { Tag = "f18", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 1 } };
        var tomcat = new BattleUnit { Tag = "f14", SideId = "blue", Kind = BattleUnitKind.Aircraft, Flight = new Flight { Id = 2, CarrierHullId = 501 } };
        var sortie = new BattleUnit { Tag = "f15", SideId = "blue", Kind = BattleUnitKind.Aircraft };
        Assert.True(BattleFields.OwnDeck(tomcat, nimitz) && !BattleFields.OwnDeck(tomcat, hawk) && !BattleFields.OwnDeck(tomcat, field) && !BattleFields.OwnDeck(tomcat, null),
                    "her own flight's deck: hers only");
        Assert.True(!BattleFields.OwnDeck(hornet, nimitz) && !BattleFields.OwnDeck(sortie, nimitz), "a land-based flight's, a field's sortie's: none");
        Assert.True(BattleFields.DeckHome(hornet, nimitz, onShip: true, ownCarrierHere: false) == BattleFields.DeckChange.Unbase
                    && BattleFields.DeckHome(sortie, nimitz, true, false) == BattleFields.DeckChange.Unbase, "a land-based F/A-18 on Nimitz's deck: none");
        Assert.True(BattleFields.DeckHome(tomcat, nimitz, true, true) == BattleFields.DeckChange.Keep, "on her own deck: kept");
        // (Kept with her flight deck out, it flew the mod's way home and was never taken out, circling till dry.)
        Assert.True(BattleFields.DeckHome(tomcat, nimitz, true, ownCarrierHere: false, deckWorks: false) == BattleFields.DeckChange.Unbase
                    && BattleFields.DeckHome(tomcat, null, false, ownCarrierHere: false) == BattleFields.DeckChange.Keep,
                    "her flight deck out: none (it flies its way home and leaves there), and none given while it is out");
        Assert.True(BattleFields.DeckHome(tomcat, hawk, true, true) == BattleFields.DeckChange.ToOwn && BattleFields.DeckHome(tomcat, hawk, true, false) == BattleFields.DeckChange.Unbase,
                    "on another carrier's: hers, or none without her (no cross-decking)");
        Assert.True(BattleFields.DeckHome(tomcat, null, false, true) == BattleFields.DeckChange.ToOwn && BattleFields.DeckHome(tomcat, null, false, false) == BattleFields.DeckChange.Keep,
                    "a field or none: hers when she is in the battle");
        Assert.True(BattleFields.DeckHome(hornet, null, false, false) == BattleFields.DeckChange.Keep, "a land-based flight with a field or none: the far-RTB rule's");
        var plan = new BattlePlan { Engagement = new Engagement { Id = 9901, Point = Sea, PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.AddRange(new[] { hawk, nimitz, tomcat, hornet });
        Assert.True(BattleFields.CarrierOf(plan, tomcat) == nimitz && BattleFields.CarrierOf(plan, hornet) == null && BattleFields.CarrierOf(null, tomcat) == null, "her carrier by her hull");
        // Short of fuel 100 nm from Kadena with its campaign home 400 nm off: a field's flight diverts there, a carrier's never.
        GeoPoint at = GeoPoint.Offset(field.Position, 0, 100);
        foreach (BattleUnit aircraft in new[] { hornet, tomcat })
        {
            aircraft.FullFuelNm = 1000;
            aircraft.ReserveNm = 80;
            aircraft.HomeField = GeoPoint.Offset(at, 0, 400);
        }
        Assert.True(BattleFuel.FieldHome(hornet, at, 0.3, new[] { field }) == "kadena" && BattleFuel.FieldHome(tomcat, at, 0.3, new[] { field }) == null,
                    "a carrier's flight never has a field as its home");
    }

    // (0.25, battle fixes item 3) A carrier's flight in a played battle has her as its home (HomeTag, her ship's tag), written as its
    // HomeBase (her Vessel section, as the enemy carriers' search pairs have theirs), so that the game gives it no other deck.
    public static void ACarrierFlightIsHomedOnHerInTheBattle()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk, 2, "Tomcat 1");
        flight.Position = GeoPoint.Offset(group.Position, 90, 40);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        deployment.Flights.Add(flight);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit carrier = plan.Units.First(u => u.Hull == hawk);
        List<BattleUnit> tomcats = plan.Units.Where(u => u.Flight == flight).ToList();
        Assert.True(tomcats.Count == 2 && tomcats.All(u => u.HomeTag == carrier.Tag && u.HomeField is GeoPoint home && GeoPoint.DistanceNm(home, group.Position) < 0.5),
                    "her tag as its home, her campaign place as its way home");
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "carrier-home");
        try
        {
            var ini = AirfieldsInBattleTests.Ini(DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, "Carrier home", folder, new MissionWriterTests.Stores { Catalog = sim.Catalog }));
            string SectionOf(BattleUnit unit) => ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == unit.Tag).Key;
            string section = SectionOf(carrier);
            Assert.True(section.StartsWith("Taskforce1Vessel"), $"she is a vessel of ours ({section})");
            Assert.True(tomcats.All(u => ini[SectionOf(u)].TryGetValue("HomeBase", out string h) && h == section),
                        $"each Tomcat's HomeBase her section ({string.Join(", ", tomcats.Select(u => ini[SectionOf(u)].TryGetValue("HomeBase", out string h) ? h : "none"))})");
        }
        finally
        {
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    // A deck flight recovered aboard in a played battle is landed aboard at once after it (the aircraft, their unfired weapons, the
    // cool-down); the aircraft still flying carry on.
    public static void PlayedBattleDeckReadback()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double full = CarrierWings.PointsOf(spec, hawk);
        Flight flight = Launch(sim, hawk, 4, "Tomcat 1");
        flight.Position = GeoPoint.Offset(group.Position, 90, 20);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        deployment.Flights.Add(flight);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit carrier = plan.Units.First(u => u.Hull == hawk);
        List<BattleUnit> tomcats = plan.Units.Where(u => u.Flight == flight).ToList();
        // Two aboard, two still flying.
        var exits = tomcats.Take(2).ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = carrier.Tag, Left = FlightLeft.Landed });
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: exits);
        Assert.True(sim.State.Flights.Contains(flight) && flight.Airframes.Count == 2 && AboardOf(sim, hawk, Fighter) == 22, "two landed aboard at once, two fly on");
        Assert.True(sim.Deck.Launchable(hawk, Fighter) == 20 && sim.State.Reports.Last().AfterBattle.Any(l => l.Contains("landed aboard")), "cooling down; told on the report");
        // The rest aboard too.
        plan = sim.Battles.Plan(new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" }, deployment);
        carrier = plan.Units.First(u => u.Hull == hawk);
        sim.Battles.Apply(plan, new HashSet<string>(), 1, flights: plan.Units.Where(u => u.Flight == flight).ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = carrier.Tag, Left = FlightLeft.Landed }));
        Assert.True(Deck(sim).Flying.Count == 0 && AboardOf(sim, hawk, Fighter) == 24 && Math.Abs(CarrierWings.PointsOf(spec, hawk) - full) < 1e-6, "all aboard: the wing and the magazine whole");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // A deck flight shot down in a battle is lost for good (Lost, to be replaced in port), not aloft; the others land aboard.
    public static void ADeckFlightShotDownInABattleIsLost()
    {
        var (sim, group, hawk) = World();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        double full = CarrierWings.PointsOf(spec, hawk);
        Flight flight = Launch(sim, hawk, 4, "Tomcat 1");
        flight.Position = GeoPoint.Offset(group.Position, 90, 20);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        deployment.Flights.Add(flight);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BattleUnit carrier = plan.Units.First(u => u.Hull == hawk);
        List<BattleUnit> tomcats = plan.Units.Where(u => u.Flight == flight).ToList();
        var down = new HashSet<string> { tomcats[0].Tag };
        sim.Battles.Apply(plan, down, 1, flights: tomcats.Skip(1).ToDictionary(u => u.Tag, u => new FlightExit { LandedOn = carrier.Tag, Left = FlightLeft.Landed }));
        Assert.True(Deck(sim).Flying.Count == 0 && AboardOf(sim, hawk, Fighter) == 23, $"one lost, three aboard ({AboardOf(sim, hawk, Fighter)})");
        Assert.True(CarrierWings.Lost(sim.State, spec, hawk) == 1 && CarrierWings.AloftOf(sim.State, hawk) == 0 && hawk.Wing != null, "lost, not aloft");
        Assert.True(CarrierWings.PointsOf(spec, hawk) < full && sim.Wings.ReplenishCost(group).Aircraft == 1, "its four missiles went with it; one to replace in port");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // A carrier's flights, arming and aloft, a relieved station and the launch history survive a save and carry on.
    public static void CarrierFlightRoundTrip()
    {
        var (sim, group, hawk) = World();
        Flight flight = Launch(sim, hawk, 4, "Tomcat 1");
        sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out _);
        sim.Missions.Cap(flight, GeoPoint.Offset(group.Position, 90, 100), relieved: true);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 9, 29, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        Flight again = loaded.Flights.Single(f => f.Name == "Tomcat 1");
        PendingFlight arming = loaded.PendingFlights.Single(p => p.Callsign == "Tomcat 2");
        Hull hull = loaded.TaskForces.SelectMany(t => t.Ships).First(h => h.Id == hawk.Id);
        Assert.True(again.CarrierHullId == hawk.Id && again.SquadronId == 0 && arming.CarrierHullId == hawk.Id && hull.Launches.Count == 1 && hull.Launches[0].Count == 4
                    && loaded.ReliefStations.Single().CarrierHullId == hawk.Id, "hull ids, the launch history and the station");
        Assert.True(StateInvariants.Check(loaded).Count == 0, string.Join("; ", StateInvariants.Check(loaded)));
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        resumed.AI.Memory("red").NextPlan = DateTime.MaxValue;
        resumed.Orders.ReturnToBase(again);
        for (int i = 0; i < 40 && loaded.Flights.Contains(again); i++)
        {
            loaded.PendingEngagement = null;
            resumed.Advance(loaded.Now.AddMinutes(2));
        }
        Assert.True(!loaded.Flights.Contains(again) && hull.Recovering.Count >= 1, "the loaded flight lands aboard");
        // An older save has none of it: the fields read as nothing.
        Assert.True(new Flight().CarrierHullId == 0 && new PendingFlight().CarrierHullId == 0 && new ReliefStation().CarrierHullId == 0 && new Hull().Launches.Count == 0, "defaults: a field's");
    }

    // --- (0.25, the same for carriers) Her armed, held flights ready on her deck in a battle ------------------------------------------

    // Kitty Hawk at sea with 4 F-14As armed and held (Tomcat 1, READY, armed 20 minutes ago) and 2 more still arming (Tomcat 2), planned
    // into a battle: the plan, its carrier unit and the armed flight.
    internal static (CampaignSim Sim, TaskForce Group, Hull Hawk, BattlePlan Plan, BattleUnit Carrier, PendingFlight Held) ReadyDeck()
    {
        var (sim, group, hawk) = World();
        PendingFlight held = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out string refused);
        Assert.True(held != null, refused);
        Minutes(sim, 20);
        Assert.True(sim.State.PendingFlights.Contains(held) && held.Airframes.All(a => a.Status == AirframeStatus.Armed) && sim.Battles.IsHeldArmed(held), "(armed and held)");
        PendingFlight arming = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out refused);
        Assert.True(arming != null && AboardOf(sim, hawk, Fighter) == 18, refused);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        return (sim, group, hawk, plan, plan.Units.First(u => u.Hull == hawk), held);
    }

    // The armed, held flight is not stood down: it waits ready on her deck in its loadout (BattleUnit.ParkedReady, under the squadron of
    // her lines that has its aircraft), aboard in her wing lines (24 F-14As, not 20), a ready-up task in her section, ready at once and
    // held, with its load on top of her magazine (13,600 points held + 6,400 of its 16 missiles: 20,000); the one still arming is stood
    // down as before, refunded, told. The flight ready is told once, as the battle is launched (TellReady), not at each plan (the
    // contact screen plans again at each click). The briefing names it.
    public static void ArmedCarrierFlightsWaitReadyOnDeck()
    {
        var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        Assert.True(sim.State.PendingFlights.Contains(held) && Deck(sim).Arming.Count == 1 && AboardOf(sim, hawk, Fighter) == 20
                    && Math.Abs(CarrierWings.PointsOf(spec, hawk) - (CarrierWingTests.WingCatalog.DeckPoints - 4 * 1600)) < 1e-6,
                    $"the armed flight kept (still aloft from her deck), the arming one stood down and refunded ({AboardOf(sim, hawk, Fighter)} aboard, {CarrierWings.PointsOf(spec, hawk):0} points)");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Tomcat 2 (arming) stood down") && !m.Text.Contains("Tomcat 1")),
                    $"told: {sim.State.Messages.Last(m => m.Text.Contains("Tomcat")).Text}");
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("ready to launch")), "the flight ready not told as it is planned");
        sim.Battles.Plan(plan.Engagement, new Deployment { TaskForces = { group } });
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("ready to launch")) && sim.State.Messages.Count(m => m.Text.Contains("stood down")) == 1, "planned again: nothing told again");
        sim.Battles.TellReady(plan);
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains($"Tomcat 1 (4 {sim.Catalog.DisplayName(Fighter)}, AirToAir) armed on {hawk.Name}'s deck, ready to launch")) == 1,
                    $"told once launched: {sim.State.Messages.Last().Text}");
        ParkedReady ready = carrier.ParkedReady.SingleOrDefault();
        Assert.True(ready != null && ready.Pending == held && ready.Airframes.SequenceEqual(held.Airframes) && ready.LoadoutName == "AirToAir" && ready.Squadron == "Squadron1",
                    "ready on her deck, in its loadout, under her first F-14 squadron");
        Assert.True(plan.Units.Where(u => u != carrier).All(u => u.ParkedReady.Count == 0), "none on another unit");
        Assert.True(CarrierWings.CameIn(spec, hawk, carrier.ParkedReady).Single(g => g.Aircraft == Fighter).Count == 24, "she brings 24 into the battle");

        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "ready-deck");
        try
        {
            var ini = AirfieldsInBattleTests.Ini(DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, "Ready deck", folder, new MissionWriterTests.Stores { Catalog = sim.Catalog }));
            Dictionary<string, string> keys = ini.First(s => s.Value.TryGetValue("CampaignTag", out string t) && t == carrier.Tag).Value;
            string Keys() => string.Join(", ", keys.Where(k => k.Key.StartsWith("FlightDeck") || k.Key.StartsWith("usn_")).Select(k => $"{k.Key}={k.Value}"));
            Assert.True(keys.TryGetValue("CustomAirGroup", out string custom) && custom == "True" && keys[Fighter] == "Squadron1,12,Seasoned|Squadron2,12,Seasoned", $"her lines (her crews: package I) with them aboard ({Keys()})");
            Assert.True(keys.TryGetValue("FlightDeck_ReadyUpTasks", out string n) && n == "1" && keys["FlightDeck_ReadyUpTask1"] == "usn_f-14a,Squadron1,AirToAir,4,0",
                        $"a ready-up task, at once, held ({Keys()})");
            Assert.True(keys["FlightDeck_AmmoCapacity"] == "20000/20000" && keys["FlightDeck_AccountableAmmunitionCategory_1"] == "Harpoon,16/16",
                        $"their load on top of her magazine ({Keys()})");
        }
        finally
        {
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, recursive: true);
        }
        Briefing briefing = ContactBriefing.Of(sim, plan.Engagement, new Deployment { TaskForces = { group } });
        Assert.True(briefing.Sections.SelectMany(s => s.Lines).Any(l => l.Contains($"Armed on deck: 4 {sim.Catalog.DisplayName(Fighter)} (AirToAir) on {hawk.Name}, ready to launch")),
                    "the briefing names them");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // A flight ready on her deck goes under a squadron of her lines that has its aircraft (the game's ready-up task readies no more than
    // its squadron has): shared between two when the first has too few left, the next flight from what is left; with no line, Default.
    public static void ReadyCarrierFlightsTakeASquadronOfHerLines()
    {
        ParkedReady Flight(string type, int n)
        {
            var ready = new ParkedReady { Pending = new PendingFlight(), UnitIni = type, LoadoutName = "AirToAir" };
            for (int i = 0; i < n; i++)
                ready.Airframes.Add(new Airframe { Id = i + 1, UnitIni = type });
            return ready;
        }
        var lines = new Dictionary<string, string> { [Fighter] = "Squadron1,3|Squadron2,12" };
        List<ParkedReady> split = CarrierWings.ReadySquadrons(lines, new[] { Flight(Fighter, 5), Flight(Fighter, 2), Flight("usn_e-2c", 1) });
        Assert.True(split.Count == 4 && split[0].Squadron == "Squadron1" && split[0].Airframes.Count == 3 && split[1].Squadron == "Squadron2" && split[1].Airframes.Count == 2
                    && split[0].Pending == split[1].Pending && split[2].Squadron == "Squadron2" && split[2].Airframes.Count == 2 && split[3].Squadron == "Default",
                    string.Join(", ", split.Select(s => $"{s.UnitIni} {s.Squadron} x{s.Airframes.Count}")));
    }

    // Auto-resolved (the odds window, a landing left to its garrison), her flights ready on deck stand down after all: aircraft back
    // aboard, weapons back in the magazine, so that they fight with her wing; told.
    public static void ReadyCarrierFlightsStandDownWhenAutoResolved()
    {
        var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        sim.Battles.StandDownReady(plan);
        Assert.True(!sim.State.PendingFlights.Contains(held) && Deck(sim).Arming.Count == 0 && carrier.ParkedReady.Count == 0 && AboardOf(sim, hawk, Fighter) == 24
                    && CarrierWings.MagazineFull(spec, hawk) && hawk.Wing == null, "stood down, refunded");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("auto-resolved") && m.Text.Contains("Tomcat 1")), "told");
        Assert.True(Fine(sim) == "", Fine(sim));
    }

    // The auto-resolve window's odds change nothing: looked at and dropped, the flight is still armed and held on
    // her deck, nothing told; they count its aircraft aboard and its load in her magazine (her rating as once they stand down).
    public static void AutoResolveOddsLeaveReadyCarrierFlightsAlone()
    {
        var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        int told = sim.State.Messages.Count;
        AutoResolve.Estimate odds = AutoResolve.EstimateOf(AutoResolve.Assumed(plan, sim.State, sim.Catalog), sim.Catalog, 1);
        var ready = CarrierWings.Rating(sim.Catalog, spec, hawk, carrier.ParkedReady);
        Assert.True(odds != null && sim.State.PendingFlights.Contains(held) && held.Airframes.All(a => a.Status == AirframeStatus.Armed) && carrier.ParkedReady.Count == 1
                    && AboardOf(sim, hawk, Fighter) == 20 && sim.State.Messages.Count == told, "the odds looked at: still armed and held, nothing told");
        Assert.True(ready.Aaw > 0 && ready.Aaw >= CarrierWings.Rating(sim.Catalog, spec, hawk).Aaw, "(rated with them)");
        sim.Battles.StandDownReady(plan);
        Assert.True(CarrierWings.Rating(sim.Catalog, spec, hawk) == ready, "rated as she fights once they stand down");
    }

    // A landing left to its garrison (auto-resolved at once, Plan's `autoResolved`): every flight on her deck stands down, armed or
    // arming, in one line, and none waits ready.
    public static void AnAutoResolvedPlanStandsDownEveryCarrierFlight()
    {
        var (sim, group, hawk) = World();
        PendingFlight held = sim.Deck.Prepare(hawk, Fighter, "AirToAir", 4, "Tomcat 1", launchWhenReady: false, out string refused);
        Minutes(sim, 20);
        sim.Deck.Prepare(hawk, Fighter, "AirToAir", 2, "Tomcat 2", launchWhenReady: false, out refused);
        var engagement = new Engagement { Id = sim.State.NextId(), Point = group.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { group } }, autoResolved: true);
        Assert.True(Deck(sim).Arming.Count == 0 && AboardOf(sim, hawk, Fighter) == 24 && plan.Units.All(u => u.ParkedReady.Count == 0), "all stood down");
        List<SideMessage> lines =sim.State.Messages.Where(m => m.Text.Contains("stood down")).ToList();
        Assert.True(lines.Count == 1 && lines[0].Text.Contains("Tomcat 1 (armed)") && lines[0].Text.Contains("Tomcat 2 (arming)") && lines[0].Text.Contains("auto-resolved"),
                    string.Join(" / ", lines.Select(m => m.Text)));
    }

    // After the battle (counts, not identity): her flight's aircraft still waiting on her deck stay armed and held as they were, nothing
    // drawn (as with none read); those launched leave it, back aboard with their load in her magazine, the battle then taking those
    // read lost from her deck and what she gave from her magazine, which ends where the game's did. 2 of 4 launched, one shot down
    // with its 4 missiles, the other fired 2 and landed with 2: the game's deck ends with 14,400 points (13,600 + 6,400 on top, 6,400
    // taken by the task, 800 landed back) and 3,200 in the task still waiting; she gave 13,600 + 6,400 - 17,600 = 2,400. In the
    // campaign: 21 aboard, 2 armed in the flight with their 8 missiles, 1 lost (Aboard + Aloft + Lost == Full), 14,400 points. Sunk,
    // she loses them with her.
    public static void ReadyCarrierFlightsAreSettledAfterTheBattle()
    {
        foreach (int? waiting in new int?[] { 4, null })
        {
            var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
            ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
            carrier.ParkedReady.Single().Waiting = waiting;
            sim.Battles.Apply(plan, new HashSet<string>(), 1, wingUsed: new Dictionary<string, WingDraw> { [carrier.Tag] = new WingDraw() });
            Assert.True(sim.State.PendingFlights.Contains(held) && held.Airframes.Count == 4 && held.Airframes.All(a => a.Status == AirframeStatus.Armed) && held.Weapons["aam"] == 16
                        && AboardOf(sim, hawk, Fighter) == 20 && Math.Abs(CarrierWings.PointsOf(spec, hawk) - 13600) < 1e-6,
                        $"not launched ({(waiting == null ? "none read" : "read")}): still armed and held, nothing drawn ({AboardOf(sim, hawk, Fighter)} aboard, {CarrierWings.PointsOf(spec, hawk):0} points)");
            Assert.True(Fine(sim) == "", Fine(sim));
        }

        {
            var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
            ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
            carrier.ParkedReady.Single().Waiting = 2;
            sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("blue", carrier.Tag, Fighter) },
                              wingUsed: new Dictionary<string, WingDraw> { [carrier.Tag] = new WingDraw { Points = 2400 } });
            Assert.True(sim.State.PendingFlights.Contains(held) && held.Airframes.Count == 2 && held.Weapons["aam"] == 8, $"two still armed and held, with their missiles ({held.Airframes.Count})");
            Assert.True(AboardOf(sim, hawk, Fighter) == 21 && CarrierWings.AloftOf(sim.State, hawk, Fighter) == 2 && CarrierWings.LostOf(sim.State, spec, hawk, Fighter) == 1,
                        $"21 aboard, 2 aloft, 1 lost: 24 ({AboardOf(sim, hawk, Fighter)}, {CarrierWings.AloftOf(sim.State, hawk, Fighter)}, {CarrierWings.LostOf(sim.State, spec, hawk, Fighter)})");
            Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - 14400) < 1e-6, $"her magazine where the game's ended ({CarrierWings.PointsOf(spec, hawk):0})");
            Assert.True(Fine(sim) == "", Fine(sim));
        }

        // Her magazine refilled while the flight was held armed (full, 20,000, with its 6,400 on top in the game):
        // the load of the 2 launched (3,200) is netted against what she gave, never lost to the cap and drawn again. She gave 4,000:
        // 20,000 - 800 = 19,200 (given back first, capped, then drawn: 16,000). She gave 2,400: full, the 800 left over capped.
        foreach (var (gave, left) in new[] { (4000.0, 19200.0), (2400.0, 20000.0) })
        {
            var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
            ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
            hawk.Wing.Points = CarrierWingTests.WingCatalog.DeckPoints;
            carrier.ParkedReady.Single().Waiting = 2;
            sim.Battles.Apply(plan, new HashSet<string>(), 1, airWingLost: new List<(string, string, string)> { ("blue", carrier.Tag, Fighter) },
                              wingUsed: new Dictionary<string, WingDraw> { [carrier.Tag] = new WingDraw { Points = gave } });
            Assert.True(Math.Abs(CarrierWings.PointsOf(spec, hawk) - left) < 1e-6 && held.Weapons["aam"] == 8 && AboardOf(sim, hawk, Fighter) == 21,
                        $"a full magazine, {gave:0} given: {left:0} ({CarrierWings.PointsOf(spec, hawk):0})");
            Assert.True(Fine(sim) == "", Fine(sim));
        }

        {
            var (sim, group, hawk, plan, carrier, held) = ReadyDeck();
            sim.Battles.Apply(plan, new HashSet<string> { carrier.Tag }, 1);
            Assert.True(!sim.State.PendingFlights.Contains(held) && sim.State.Messages.Any(m => m.Text.Contains("Tomcat 1 (4 ") && m.Text.Contains("armed)")),
                        "sunk: lost with her, named armed");
        }
    }

    // (An aircraft's source carrier or airfield is part of the battle whatever the distance, except aircraft in a rebase transit, which never
    // join; an aircraft that joins pulls its carrier in, and another aircraft from the same carrier, though
    // out of reach, is pulled in too) Tomcat 1 at a contact 600 nm from Kitty Hawk brings her in, and Tomcat 2, 900 nm off the other way,
    // with her; not a flight of hers rebasing. No flight of hers in it: none of them.
    public static void AFlightBringsItsCarrierAndHerOtherFlights()
    {
        var (sim, group, hawk) = World();
        Flight one = Launch(sim, hawk, 2, "Tomcat 1"), two = Launch(sim, hawk, 2, "Tomcat 2"), three = Launch(sim, hawk, 2, "Tomcat 3");
        var engagement = new Engagement { Point = GeoPoint.Offset(group.Position, 90, 600), PlayerSideId = "blue", EnemySideId = "red" };
        Assert.True(!sim.Battles.InReach(engagement, "blue").Contains(group), "(none of hers near: she stays out)");
        one.Position = engagement.Point;
        two.Position = GeoPoint.Offset(group.Position, 270, 300);
        three.Position = two.Position;
        three.Unarmed = true;
        List<Mover> ours = sim.Battles.InReach(engagement, "blue");
        Assert.True(ours.Contains(one) && ours.Contains(group) && ours.Contains(two), $"Tomcat 1 brings Kitty Hawk 600 nm off, and Tomcat 2 900 nm off ({string.Join(", ", ours.Select(m => m.Name))})");
        Assert.True(!ours.Contains(three), "never one rebasing");
        Assert.True(ours.Select(m => GeoPoint.DistanceNm(m.Position, engagement.Point)).SequenceEqual(ours.Select(m => GeoPoint.DistanceNm(m.Position, engagement.Point)).OrderBy(d => d)), "nearest first");
    }

    // (A flight of hers aloft on a strike or a search more than 300 nm from the contact stays about its business:
    // Tomcat 2, 900 nm off, searching or striking a base, is not pulled in by Tomcat 1's contact; searching 200 nm off, it is; on a CAP 900 nm
    // off, as before, it is.)
    public static void HerFarStrikesAndSearchesStayOut()
    {
        var (sim, group, hawk) = World();
        Flight one = Launch(sim, hawk, 2, "Tomcat 1"), two = Launch(sim, hawk, 2, "Tomcat 2");
        var engagement = new Engagement { Point = GeoPoint.Offset(group.Position, 90, 600), PlayerSideId = "blue", EnemySideId = "red" };
        one.Position = engagement.Point;
        two.Position = GeoPoint.Offset(group.Position, 270, 300);
        foreach (MissionKind kind in new[] { MissionKind.Search, MissionKind.StrikeBase })
        {
            two.Mission = new GroupMission { Kind = kind, Point = two.Position };
            List<Mover> ours = sim.Battles.InReach(engagement, "blue");
            Assert.True(ours.Contains(group) && !ours.Contains(two), $"{kind} 900 nm off: Kitty Hawk in, Tomcat 2 out");
        }
        two.Position = GeoPoint.Offset(engagement.Point, 0, 200);
        two.Mission = new GroupMission { Kind = MissionKind.Search, Point = two.Position };
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(two), "searching 200 nm off: in");
        two.Position = GeoPoint.Offset(group.Position, 270, 300);
        two.Mission = new GroupMission { Kind = MissionKind.Cap, Point = two.Position };
        Assert.True(sim.Battles.InReach(engagement, "blue").Contains(two), "on a CAP 900 nm off: in, as the rule has it");
    }

    // (A carrier and her flights brought in from afar by one of hers in the battle are linked, on the enemy's side
    // too (here the carrier's side is the enemy's), so the far-group rules cover them: Kitty Hawk 600 nm off and Tomcat 2 900 nm off linked, not
    // Tomcat 1 at the contact.)
    public static void CarriersBroughtInFromAfarAreLinkedOnBothSides()
    {
        var (sim, group, hawk) = World();
        Flight one = Launch(sim, hawk, 2, "Tomcat 1"), two = Launch(sim, hawk, 2, "Tomcat 2");
        var engagement = new Engagement { Point = GeoPoint.Offset(group.Position, 90, 600), PlayerSideId = "red", EnemySideId = "blue" };
        one.Position = engagement.Point;
        two.Position = GeoPoint.Offset(group.Position, 270, 300);
        List<Mover> theirs = sim.Battles.InReach(engagement, "blue");
        Assert.True(theirs.Contains(one) && theirs.Contains(group) && theirs.Contains(two), $"(all three in: {string.Join(", ", theirs.Select(m => m.Name))})");
        Assert.True(engagement.Linked.Contains(group.Id) && engagement.Linked.Contains(two.Id) && !engagement.Linked.Contains(one.Id),
                    $"the carrier and her far flight linked, the one in reach not ({engagement.Linked.Count})");
        sim.Battles.InReach(engagement, "blue");
        Assert.True(engagement.Linked.Count == 2, "asked again, no doubles");
    }

    // (1.0.1: her aircraft sent ashore) A carrier decommissioned in port: her aircraft aboard aren't lost; they go ashore to the
    // port's own field (else the nearest field of ours in their reach) as squadrons of their type there, ready; the first press says where; the
    // refund is the hull's alone; one arming on her deck is refused. A port with no field of ours in reach: lost, and said so.
    public static void ADecommissionedCarriersAircraftGoAshore()
    {
        var (sim, group, hawk) = World(atSea: false);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        CarrierWings.Lose(spec, hawk, Fighter, 4);
        List<(string Aircraft, int Count)> aboard = CarrierWings.Aboard(spec, hawk).Where(g => g.Count > 0).ToList();
        Assert.True(aboard.Sum(g => g.Count) > 10 && !group.AtSea, $"(her wing aboard in port: {aboard.Sum(g => g.Count)})");
        List<(string Type, int Count, BaseDefinition Field)> going = sim.Shipyards.AircraftAshore(group, hawk);
        BaseDefinition own = BattleFields.FieldOf(sim.State.Definition, group.PortId);
        Assert.True(going.Count == aboard.Count && going.All(g => g.Field != null) && (own == null || going.All(g => g.Field == own)),
                    $"to the port's own field ({own?.name}): {string.Join(", ", going.Select(g => $"{g.Count} {g.Type} to {g.Field?.name}"))}");
        // ((1.0.1, package 3) The test world's Yokosuka has no field of its own: the nearest with room for all her types together,
        // the rest on to the next (here 24 to Atsugi, 16 to Misawa).)
        BaseDefinition FieldOf(string type) => going.First(g => g.Type == type).Field;
        string line = sim.Shipyards.AshoreLine(going);
        Assert.True(line == "Her aircraft go ashore: " + string.Join(", ", going.GroupBy(g => g.Field).Select(g => $"{g.Sum(x => x.Count)} to {g.Key.name}")) + ".", line);
        int points = sim.State.PointsOf(group.SideId), back = sim.Shipyards.DecommissionPoints(hawk, group.SideId);
        var before = aboard.ToDictionary(g => g.Aircraft, g => sim.State.Squadrons.Where(s => s.BaseId == FieldOf(g.Aircraft).id).SelectMany(s => s.Airframes).Count(a => a.UnitIni == g.Aircraft));
        // (Arming on her deck: refused.)
        sim.State.PendingFlights.Add(new PendingFlight { Id = sim.State.NextId(), CarrierHullId = hawk.Id });
        Assert.True(sim.Shipyards.DecommissionRefused(group, hawk)?.Contains("arming on deck") == true, "arming on her deck: refused");
        sim.State.PendingFlights.Clear();
        // ((Package 3) Two Tomcats landed aboard and still being seen to: they arrive in maintenance until then.)
        DateTime seen = sim.State.Now.AddHours(2);
        hawk.Recovering.Add(new DeckRecovery { Type = Fighter, Count = 2, Until = seen });
        var had = new HashSet<int>(sim.State.Squadrons.SelectMany(s => s.Airframes).Select(a => a.Id));
        Assert.True(sim.Shipyards.Decommission(new List<(TaskForce, Hull)> { (group, hawk) }) == null && !group.Ships.Contains(hawk), "decommissioned");
        List<Airframe> came = sim.State.Squadrons.SelectMany(s => s.Airframes).Where(a => !had.Contains(a.Id)).ToList();
        Assert.True(came.Count(a => a.UnitIni == Fighter && a.Status == AirframeStatus.Maintenance && a.Until == seen) == 2
                    && came.Count(a => a.Status == AirframeStatus.Maintenance) == 2, "those under repair aboard arrive under repair, the rest ready");
        Assert.True(came.All(a => a.TankerFuelT == (Tankers.Capacity(sim.State.Definition, a.UnitIni)?.fuelT ?? 0)), "a tanker comes loaded, as any made");
        Assert.True(sim.State.PointsOf(group.SideId) == points + back, "the hull's refund alone");
        foreach (var (type, count) in aboard)
        {
            BaseDefinition field = FieldOf(type);
            int now = sim.State.Squadrons.Where(s => s.BaseId == field.id).SelectMany(s => s.Airframes).Count(a => a.UnitIni == type);
            int was = before[type];
            Assert.True(now - was == count && sim.State.Squadrons.Any(s => s.BaseId == field.id && s.Airframes.Count(a => a.UnitIni == type) >= count && s.Airframes.All(a => a.UnitIni == type)),
                        $"{count} {type} ashore at {field.name} in a squadron of their type ({now - was})");
        }
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains($"{hawk.Name} decommissioned") && m.Text.EndsWith(line)), "told where they went");

        // ((Package 3) The port's own field the enemy's: the nearest of ours in reach with room.)
        (sim, group, hawk) = World(atSea: false);
        if (BattleFields.FieldOf(sim.State.Definition, group.PortId) is BaseDefinition portField)
        {
            sim.State.BaseOwner[portField.id] = "red";
            going = sim.Shipyards.AircraftAshore(group, hawk);
            Assert.True(going.All(g => g.Field == null || g.Field != portField && sim.State.OwnerOf(g.Field.id) == group.SideId), "not the enemy's field");
        }

        // No field of ours in reach: lost, said so.
        (sim, group, hawk) = World(atSea: false);
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase))
            sim.State.BaseOwner[b.id] = "red";
        going = sim.Shipyards.AircraftAshore(group, hawk);
        Assert.True(going.All(g => g.Field == null) && sim.Shipyards.AshoreLine(going).EndsWith("lost (no field of ours in reach)."), sim.Shipyards.AshoreLine(going));
    }

    // (1.0.1, package 3) A field's room counts all her types going there together, and a batch's ships ahead of her (`planned`, as the
    // first press counts them): the nearest field of ours with room for her first type only takes that one, the next type goes on to the next field.
    public static void ADecommissionedCarriersAircraftShareAFieldsRoom()
    {
        var (sim, group, hawk) = World(atSea: false);
        CampaignState state = sim.State;
        Assert.True(state.IsPlayerSide(group.SideId), "(ours: the limits count)");
        if (BattleFields.FieldOf(state.Definition, group.PortId) is BaseDefinition portField)
            state.BaseOwner[portField.id] = "red";
        List<(string Type, int Count, BaseDefinition Field)> going = sim.Shipyards.AircraftAshore(group, hawk);
        Assert.True(going.Count >= 2 && going.All(g => g.Field != null), $"(two types or more, a field in reach: {string.Join(", ", going.Select(g => $"{g.Count} {g.Type} to {g.Field?.name}"))})");
        BaseDefinition nearest = going[0].Field;
        int free = 0;
        while (FieldLimits.HasRoom(state, sim.Catalog, group.SideId, free + 1)(nearest.id))
            free++;
        Assert.True(free >= going[0].Count, $"(room at {nearest.name}: {free})");
        // A batch ahead of her has taken all but her first type's room there.
        var planned = new Dictionary<string, int> { [nearest.id] = free - going[0].Count };
        List<(string Type, int Count, BaseDefinition Field)> shared = sim.Shipyards.AircraftAshore(group, hawk, planned);
        Assert.True(shared[0].Field == nearest && shared.Skip(1).All(g => g.Field != null && g.Field != nearest),
                    $"her first type to {nearest.name}, the others on: {string.Join(", ", shared.Select(g => $"{g.Count} {g.Type} to {g.Field?.name}"))}");
        Assert.True(planned[nearest.id] == free && planned.Values.Sum() == free - going[0].Count + shared.Sum(g => g.Count), "the batch's count added to");
    }
}
