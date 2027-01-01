using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework I4) The battle ashore at a port: the battalion mixes and garrisons valid
// against the game's units; the garrison by port size; every land unit of the battle placed on land (made-up heights and the game's DEM); the
// auto-resolve's ground exchange seeded and its odds plausible; a capture's survivors ashore as divisions or a brigade, attached to a corps;
// a stalled assault's worn battalions, made up in port; the save round trip.
internal static class PortAssaultTests
{
    private static string Terrain => Path.Combine(TestPaths.Units, "terrain", "data");

    // A land unit's variants as the game's files have them (land_units/<unit>_variants.ini: each section's Nation, in order, with its
    // section's name); null when the game hasn't the unit.
    private static List<(string Variant, string Nation)> GameFlags(string unit)
    {
        string path = Path.Combine(TestPaths.Units, "land_units", unit + "_variants.ini");
        if (!File.Exists(Path.Combine(TestPaths.Units, "land_units", unit + ".ini")))
            return null;
        var flags = new List<(string, string)>();
        string section = null;
        foreach (string raw in File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>())
        {
            string line = raw.Split(new[] { "//" }, StringSplitOptions.None)[0].Trim();
            if (line.StartsWith("[") && line.EndsWith("]"))
                section = line.Substring(1, line.Length - 2);
            else if (section != null && section != "General" && line.StartsWith("Nation="))
                flags.Add((section, line.Substring("Nation=".Length).Trim()));
        }
        return flags;
    }

    // (The unit snapshot names only the units the campaigns and benchmarks name, not the battle ashore's vehicles: tools/UnitSnapshot) The
    // snapshot's catalogue, a land unit it hasn't read from the game's files (its variants' flags; no weapons, as the game's catalogue has a
    // vehicle's for the campaign: the ground exchange rates them by role), as the game's UnitCatalog reads every land unit.
    internal sealed class AshoreCatalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        private readonly Dictionary<string, ShipSpec> _land = new Dictionary<string, ShipSpec>(StringComparer.Ordinal);

        public AshoreCatalog(IUnitCatalog inner) => _inner = inner;

        private ShipSpec Land(string unit)
        {
            if (!_land.TryGetValue(unit, out ShipSpec spec))
            {
                List<(string, string)> flags = GameFlags(unit) ?? throw new KeyNotFoundException($"{unit}: not one of the game's units");
                spec = new ShipSpec { IniName = unit };
                spec.Flags.AddRange(flags);
                _land[unit] = spec;
            }
            return spec;
        }

        private bool Has(string unit)
        {
            try
            {
                _inner.Ship(unit);
                return true;
            }
            catch (KeyNotFoundException)
            {
                return false;
            }
        }

        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni) => _land.ContainsKey(unitIni ?? "") || !Has(unitIni) ? Land(unitIni) : _inner.Ship(unitIni);
        public string DisplayName(string unitIni) => _land.ContainsKey(unitIni ?? "") ? unitIni : _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _land.ContainsKey(unitIni ?? "") ? 16 : _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    private static (CampaignDefinition Definition, NavGrid Nav)? _eastAsia;

    // East Asia 1985 under the new rules (its land war), the snapshot's catalogue with the battle ashore's vehicles (AshoreCatalog).
    internal static CampaignSim NewSim()
    {
        if (_eastAsia == null)
        {
            CampaignDefinition definition = LandFrontTests.Definition("east_asia_1985");
            Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            _eastAsia = (definition, new NavGrid(heights, definition.bounds));
        }
        var (def, nav) = _eastAsia.Value;
        IUnitCatalog units = new AshoreCatalog(SnapshotCatalog.Load(def.start.Year));
        return new CampaignSim(StateFactory.Create(def, units, new StartOptions { NewRules = true }), nav, units);
    }

    // A force's land units as the ground exchange takes them: each unit of `units` a fighter of that side.
    private static List<PortAssault.Fighter> Fighters(IEnumerable<string> attackers, IEnumerable<string> defenders)
    {
        int n = 0;
        return attackers.Select(u => new PortAssault.Fighter { Tag = $"a{n++}", Attacker = true, Rating = PortAssaultTables.GroundRating(u) })
            .Concat(defenders.Select(u => new PortAssault.Fighter { Tag = $"d{n++}", Attacker = false, Rating = PortAssaultTables.GroundRating(u) })).ToList();
    }

    private static List<string> Units(string mix, int battalions, int year = 1985) =>
        PortAssaultTables.Force(PortAssaultTables.Mixes[mix], battalions, year).SelectMany(b => b).ToList();

    // The share of `runs` seeds an attack takes the ground in.
    private static double Odds(List<string> attackers, List<string> defenders, double support, int runs = 400)
    {
        int taken = 0;
        for (int seed = 0; seed < runs; seed++)
            if (PortAssault.Ground(Fighters(attackers, defenders), support, 0, seed).Taken)
                taken++;
        return (double)taken / runs;
    }

    // (A battalion is a vehicle mix by nation) The tables are whole (CampaignDefinition.Validate checks it as every campaign loads),
    // every vehicle one the game has in each campaign year's unit snapshot (1972 and 1985) and dated for it, each mix flies its own flag on at
    // least one vehicle, and every nation of every campaign's sides has its own garrison mix.
    public static void TheTablesAreValid()
    {
        Assert.True(PortAssaultTables.Problems().Count == 0, string.Join("; ", PortAssaultTables.Problems()));
        foreach (int year in new[] { 1972, 1985 })
        {
            IReadOnlyCollection<string> Flags(string unit) => GameFlags(unit)?.Select(f => f.Nation).Distinct().ToList();
            List<string> problems = PortAssaultTables.Problems(Flags);
            Assert.True(problems.Count == 0, $"{year}: {string.Join("; ", problems)}");
            foreach (BattalionMix mix in PortAssaultTables.Mixes.Values)
            {
                List<string> units = PortAssaultTables.Force(mix, 2, year).SelectMany(b => b).Distinct().ToList();
                Assert.True(units.All(u => File.Exists(Path.Combine(TestPaths.Units, "land_units", u + ".ini"))), $"{mix.Id}: every vehicle the game's");
                // (Where the game has ground vehicles of its flag at all: none of the ROC's, which stand as its side's first nation's, the US's.)
                if (PortAssaultTables.Roles.Keys.Any(u => Flags(u)?.Contains(mix.Flag) == true))
                    Assert.True(units.Any(u => Flags(u)?.Contains(mix.Flag) == true), $"{mix.Id}: some vehicle flies {mix.Flag}'s flag");
                if (year == 1972)
                    Assert.True(!units.Contains("usa_apc_aav7") && !units.Contains("usa_car_hmmwv_tow") && !units.Contains("wp_mbt_t-72a"), $"{mix.Id}: 1972's vehicles only");
            }
        }
        Assert.True(PortAssaultTables.Force(PortAssaultTables.Mixes["USMC"], 2, 1985)[0].SequenceEqual(new[] { "usa_apc_aav7", "usa_apc_aav7", "usa_mbt_m60", "usa_car_hmmwv_tow", "usa_spa_m109a2" }),
                    "a US Marine battalion: 2 AAV7, an M60, an HMMWV TOW, and the M109 of its pair");
        Assert.True(PortAssaultTables.Force(PortAssaultTables.Mixes["SovietNavalInfantry"], 3, 1985).Sum(b => b.Count) == 13, "3 naval infantry battalions: 12 vehicles and 1 BM-21");
        Assert.True(PortAssaultTables.LandingMixOf("US").Id == "USMC" && PortAssaultTables.LandingMixOf("Soviet").Id == "SovietNavalInfantry"
                    && PortAssaultTables.GarrisonMixOf("US").Id == "US" && PortAssaultTables.GarrisonMixOf("North_Korea").Id == "NorthKorea", "who fields which");
        Assert.True(PortAssaultTables.GarrisonMixOf("Atlantis", new[] { "UK" }).Id == "UK" && PortAssaultTables.GarrisonMixOf("Atlantis", new[] { "Mordor" }).Id == "WarsawPact",
                    "an unknown nation by its side");
        foreach (string folder in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            foreach (string nation in definition.sides.SelectMany(s => s.nations))
                Assert.True(PortAssaultTables.Garrison.ContainsKey(nation), $"{folder}: {nation} has its own garrison mix");
        }
    }

    // (A fixed garrison by port size: minor, major, depot) A minor port 2 battalions of its holder's mix, a naval base 3, a depot
    // 5, each with its support; with its batteries and SAM sites they are the defenders (AssaultDefenders), less those destroyed lately.
    public static void TheGarrisonIsByPortSize()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition Held(Func<BaseDefinition, bool> what) => state.Definition.bases.Where(b => state.OwnerOf(b.id) == "red" && what(b)).OrderBy(b => b.id).First();
        BaseDefinition minor = Held(b => b.kind == BaseKind.Port && !b.depot && state.Definition.ColocatedPort(b) == null);
        BaseDefinition major = Held(b => b.kind == BaseKind.NavalBase && !state.IsDepot(b));
        BaseDefinition depot = Held(b => state.IsDepot(b));
        Assert.True(sim.Invasions.GarrisonUnits(minor).Count == 9 && sim.Invasions.GarrisonUnits(major).Count == 13 && sim.Invasions.GarrisonUnits(depot).Count == 22,
                    $"9, 13 and 22 vehicles: {sim.Invasions.GarrisonUnits(minor).Count}, {sim.Invasions.GarrisonUnits(major).Count}, {sim.Invasions.GarrisonUnits(depot).Count}");
        string nation = sim.Invasions.GarrisonNation(major);
        BattalionMix mix = PortAssaultTables.GarrisonMixOf(nation);
        Assert.True(sim.Invasions.GarrisonUnits(major).All(u => mix.Each().Contains(u) || u == mix.Support), $"{major.name}: its holder's ({nation}) {mix.Name}s");
        List<string> defenders = sim.Invasions.AssaultDefenders(major);
        Assert.True(defenders.Count == sim.Invasions.BatteriesOf(major).Count + sim.Invasions.GarrisonOf(major).AirDefence + 13, $"{major.name}: batteries, SAM sites and garrison ({defenders.Count})");
        string lost = mix.Vehicles[0].Unit;
        state.LandUnitsLost.Add(new LandUnitLoss { BaseId = major.id, UnitIni = lost, Until = state.Now.AddHours(Invasions.LandLossHours) });
        Assert.True(sim.Invasions.AssaultDefenders(major).Count == defenders.Count - 1, "one destroyed lately stays down");
        Assert.True(sim.Invasions.DescribeAshore(major).Contains("a garrison of"), sim.Invasions.DescribeAshore(major));
    }

    // (The troops are ashore from the start, on the sea side of the garrison) On made-up ground (the sea west of
    // a straight coast, the port on it): every spot on land, two a pixel at most, the garrison round the port, the landing on a beach on the
    // sea's side (to its north or south along the coast, never inland of the port), clear of the garrison, with dry drives to the port; a
    // depot's 15 battalions (67 vehicles) and its 30 defenders fit.
    public static void EveryoneStandsOnLandOnMadeUpGround()
    {
        var port = new GeoPoint(39.2, 127.4);
        double Height(GeoPoint p) => (p.Lon - port.Lon) * 60 * Math.Cos(port.Lat * Math.PI / 180) * 30 + 0.5;
        foreach (var (garrison, landing) in new[] { (13, 22), (30, 67) })
        {
            PortAssault.Placed placed = PortAssault.Place(Height, port, GeoPoint.Offset(port, 270, 10), garrison, landing);
            Assert.True(placed.Garrison.Count == garrison && placed.Landing.Count == landing, $"room for {garrison} and {landing}: {placed.Garrison.Count}, {placed.Landing.Count}");
            Assert.True(placed.Garrison.Concat(placed.Landing).All(p => Height(p) >= PortAssault.LandM), "every one on land");
            Assert.True(placed.Garrison.All(p => GeoPoint.DistanceNm(p, port) <= PortAssault.MostNm), "the garrison round the port");
            double ring = placed.Garrison.Max(p => GeoPoint.DistanceNm(p, port));
            Assert.True(placed.Landing.All(p => GeoPoint.DistanceNm(p, port) >= ring + PortAssault.ApartNm - 1e-6), "the landing clear of it");
            Assert.True(placed.BeachFound && Height(placed.Beach) < 30 && GeoPoint.DistanceNm(placed.Beach, port) <= PortAssault.BeachToNm,
                        $"a beach on the coast: {placed.Beach.Lat:0.000}, {placed.Beach.Lon:0.000}");
            Assert.True(placed.Aims.Count(a => a != null) == landing, "every drive to the port dry");
        }
        // (No land at all: nothing placed, never on water.)
        PortAssault.Placed sea = PortAssault.Place(_ => -50, port, GeoPoint.Offset(port, 270, 10), 5, 5);
        Assert.True(sea.Garrison.Count == 0 && sea.Landing.Count == 0, "the sea: none");
    }

    // ((Audit M17) An islet of two DEM pixels (the port's and the one north of it), near the equator and far north
    // (a pixel narrower than PairNm there): the landers short of room stacked across their pixels, every one on its land, none on a point
    // another holds, none within 0.05 nm of a defender, more ashore than the two pixels' four spots.)
    public static void LandersStackedOnAnIsletStayOnItsLandApart()
    {
        foreach (double lat in new[] { 19.3, 70.2, 74.5 })
        {
            int px = Seabed.PixelX(166.6), py = Seabed.PixelY(lat);
            GeoPoint port = Seabed.PixelCentre(px, py);
            double Height(GeoPoint p) => Seabed.PixelX(p.Lon) == px && (Seabed.PixelY(p.Lat) == py || Seabed.PixelY(p.Lat) == py - 1) ? 10 : -50;
            PortAssault.Placed placed = PortAssault.Place(Height, port, GeoPoint.Offset(port, 180, 10), 2, 22);
            Assert.True(placed.Garrison.Count == 2 && placed.Landing.Count > 4, $"{lat}: stacked ({placed.Garrison.Count} defenders, {placed.Landing.Count} landers)");
            Assert.True(placed.Garrison.Concat(placed.Landing).All(p => Height(p) >= PortAssault.LandM), $"{lat}: every one on the islet");
            double closest = placed.Landing.Min(l => placed.Garrison.Min(g => GeoPoint.DistanceNm(l, g)));
            Assert.True(closest >= 0.05, $"{lat}: no lander within 0.05 nm of a defender ({closest:0.000} nm)");
            Assert.True(!placed.Landing.Where((l, i) => placed.Landing.Skip(i + 1).Any(o => GeoPoint.DistanceNm(l, o) < 0.01)).Any(), $"{lat}: no two landers on one point");
            Console.WriteLine($"    {lat:0.0} N: {placed.Landing.Count}/22 landers, {closest:0.000} nm from a defender at the closest");
        }
    }

    // On the game's own DEM (Geo/Seabed, the files the battle reads): ports of both Pacific campaigns, a landing of 5 battalions against a naval
    // base's defenders and of 15 against a depot's: every spot at least LandM up, the landing's within MostNm of its beach.
    public static void EveryoneStandsOnLandOnTheGamesDem()
    {
        if (!Directory.Exists(Terrain))
            throw new Exception($"no DEM at {Terrain}");
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var heights = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap), definition.bounds);
        var files = new SeabedFiles(Terrain, p => heights.DepthM(p));
        var checkedPorts = new List<string>();
        // (With Balikpapan, Subic Bay, Tsoying and White Beach, where no unit had a waypoint: every one now drives some
        // way towards the port, CloserNm nearer it at least.)
        foreach (string id in new[] { "sasebo", "vladivostok", "fuzhou", "yokosuka", "shanghai", "keelung", "balikpapan", "subic_bay", "tsoying", "white_beach" })
        {
            BaseDefinition b = definition.Base(id);
            if (b == null)
                continue;
            var port = new GeoPoint(b.lat, b.lon);
            Seabed bed = files.Around(port);
            Assert.True(bed != null, $"{b.name}: the DEM read ({files.Failure})");
            double Height(GeoPoint p) => -bed.DepthM(p);
            GeoPoint from = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(port, k * 10, 12)).First(p => Height(p) < -10);
            int defenders = b.depot ? 30 : 18, landing = b.depot ? 67 : 22;
            PortAssault.Placed placed = PortAssault.Place(Height, port, from, defenders, landing);
            Assert.True(placed.Garrison.Count == defenders && placed.Landing.Count == landing, $"{b.name}: room for all ({placed.Garrison.Count}/{defenders}, {placed.Landing.Count}/{landing})");
            Assert.True(placed.Garrison.Concat(placed.Landing).All(p => Height(p) >= PortAssault.LandM), $"{b.name}: every one on the DEM's land");
            int aimed = placed.Aims.Count(a => a != null);
            Assert.True(placed.Aims.Select((a, i) => a == null || GeoPoint.DistanceNm(a.Value, port) <= GeoPoint.DistanceNm(placed.Landing[i], port) - PortAssault.CloserNm + 1e-6).All(x => x)
                        && placed.Aims.Where(a => a != null).All(a => Height(a.Value) >= PortAssault.InlandM), $"{b.name}: every waypoint nearer the port, on land");
            // (White Beach's narrow peninsula leaves 6 of 22 with no straight dry way nearer: 16.)
            Assert.True(aimed * 10 >= landing * 7, $"{b.name}: most units have a waypoint ({aimed}/{landing})");
            checkedPorts.Add($"{b.name} {aimed}/{landing}");
        }
        Assert.True(checkedPorts.Count >= 9, "the ports checked");
        // ((Audit M17) The atolls, a garrison of 12 there: a 5-battalion landing's 22 vehicles all ashore (2-6 before at Wake and Kwajalein), on
        // the DEM's land.)
        int atolls = 0;
        foreach (string id in new[] { "wake", "kwajalein", "midway" })
        {
            BaseDefinition b = definition.Base(id);
            if (b == null)
                continue;
            var port = new GeoPoint(b.lat, b.lon);
            Seabed bed = files.Around(port);
            Assert.True(bed != null, $"{b.name}: the DEM read ({files.Failure})");
            double Height(GeoPoint p) => -bed.DepthM(p);
            GeoPoint from = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(port, k * 10, 12)).First(p => Height(p) < -10);
            PortAssault.Placed placed = PortAssault.Place(Height, port, from, 12, 22);
            Assert.True(placed.Landing.Count == 22 && placed.Aims.Count == 22, $"{b.name}: the whole landing ashore ({placed.Landing.Count}/22; garrison {placed.Garrison.Count}/12)");
            Assert.True(placed.Garrison.Concat(placed.Landing).All(p => Height(p) >= PortAssault.LandM), $"{b.name}: every one on the DEM's land");
            // (Never on a defender's spot: 12 of 22 stood exactly on one at Wake, 4 at Kwajalein and Midway.)
            double closest = placed.Landing.Min(l => placed.Garrison.Min(g => GeoPoint.DistanceNm(l, g)));
            Assert.True(closest >= 0.05, $"{b.name}: no lander within 0.05 nm of a defender ({closest:0.000} nm)");
            // (Nor two landers on one point.)
            Assert.True(!placed.Landing.Where((l, i) => placed.Landing.Skip(i + 1).Any(o => GeoPoint.DistanceNm(l, o) < 0.01)).Any(), $"{b.name}: no two landers on one point");
            checkedPorts.Add($"{b.name} {placed.Garrison.Count}/12 + {placed.Landing.Count}/22, {closest:0.000} nm apart");
            atolls++;
        }
        Assert.True(atolls == 3, "the atolls checked");
        Console.WriteLine("    " + string.Join("; ", checkedPorts));
    }

    // A straight walk on `height` from `a` to `b`, dry all the way (PortAssault's own step and floor).
    private static bool DryWalk(Func<GeoPoint, double> height, GeoPoint a, GeoPoint b)
    {
        int steps = Math.Max(1, (int)(GeoPoint.DistanceNm(a, b) / PortAssault.DryStepNm));
        for (int i = 0; i <= steps; i++)
            if (height(new GeoPoint(a.Lat + (b.Lat - a.Lat) * i / steps, a.Lon + (b.Lon - a.Lon) * i / steps)) < PortAssault.InlandM)
                return false;
        return true;
    }

    // ((A landing from the Black Sea at Istanbul could stand on the Asian shore, the garrison outside the city) On the game's own
    // files, every port of every campaign: a naval base's 18 defenders and a 5-battalion landing's 22 vehicles all placed, all on land. The
    // ports in the chunks the game stamps (before: no ground there at all, Halifax, Faslane and Liverpool with nobody ashore, Norfolk and
    // Istanbul with a short garrison pushed out of the chunk) by name, from the north, east, south and west: all placed on the chunk's own
    // ground, a dry straight line from the beach to the nearest defender; Istanbul's garrison in the old city round the port and the landing
    // on its side of the Bosporus from every side (a dry walk from each lander to the beach and on to the defenders: the strait is water in
    // the same table). Printed: the stamped ports' beaches, and where the dry drive to the garrison's ground moved one.
    public static void EveryPortHasItsGroundAndThoseInStampedChunksTheirOwnShores()
    {
        if (!Directory.Exists(Terrain))
            throw new Exception($"no DEM at {Terrain}");
        var named = new HashSet<string>();
        int ports = 0;
        foreach (string folder in new[] { "atlantic_1972_red_storm_rising", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial", "east_asia_1985", "pacific_1985_red_tide" })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            var heights = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var files = new SeabedFiles(Terrain, p => heights.DepthM(p));
            foreach (BaseDefinition b in definition.bases.Where(x => x.kind != BaseKind.AirBase))
            {
                var port = new GeoPoint(b.lat, b.lon);
                Seabed bed = files.Around(port);
                Assert.True(bed != null, $"{folder}, {b.name}: the DEM read ({files.Failure})");
                bool stamped = bed.Stamped(port);
                ports++;
                foreach (int bearing in stamped ? new[] { 0, 90, 180, 270 } : new[] { 0 })
                {
                    GeoPoint from = GeoPoint.Offset(port, bearing, 20);
                    PortAssault.Placed placed = PortAssault.Place(bed.LandHeightM, port, from, 18, 22, dryToGarrison: stamped);
                    string where = $"{folder}, {b.name} from {bearing}";
                    Assert.True(placed.Garrison.Count == 18 && placed.Landing.Count == 22, $"{where}: all placed ({placed.Garrison.Count}/18, {placed.Landing.Count}/22)");
                    Assert.True(placed.Garrison.Concat(placed.Landing).All(p => bed.LandHeightM(p) >= PortAssault.LandM), $"{where}: every one on land");
                    if (!stamped)
                        continue;
                    GeoPoint nearest = placed.Garrison.OrderBy(g => GeoPoint.DistanceNm(g, placed.Beach)).First();
                    Assert.True(placed.BeachFound && DryWalk(bed.LandHeightM, placed.Beach, nearest), $"{where}: a dry line from the beach to the nearest defender");
                    // (The ships' depth there as it was: the campaign's heightmap's.)
                    Assert.True(bed.DepthM(port) == heights.DepthM(port), $"{where}: the ships' depth still the heightmap's");
                    if (b.id == "istanbul")
                    {
                        Assert.True(placed.Garrison.All(g => GeoPoint.DistanceNm(g, port) <= 1.5 && DryWalk(bed.LandHeightM, g, port)), $"{where}: the garrison in the old city, dry to the port");
                        Assert.True(placed.Landing.All(l => DryWalk(bed.LandHeightM, l, placed.Beach)), $"{where}: every lander dry to its beach");
                        Assert.True(!DryWalk(bed.LandHeightM, port, new GeoPoint(40.99, 29.03)) && !DryWalk(bed.LandHeightM, port, new GeoPoint(41.025, 29.02)),
                                    $"{where}: (Kadikoy and Uskudar are across the water from the port)");
                    }
                    if (named.Add($"{b.id} {bearing}"))
                    {
                        PortAssault.Placed plain = PortAssault.Place(bed.LandHeightM, port, from, 18, 22);
                        string At(PortAssault.Placed x) => $"{GeoPoint.BearingDeg(port, x.Beach):000}° {GeoPoint.DistanceNm(port, x.Beach):0.0} nm";
                        Console.WriteLine($"    {b.name} from {bearing:000}°: beach {At(placed)}"
                                          + (GeoPoint.DistanceNm(plain.Beach, placed.Beach) > 0.05 ? $" (to the port's own point, water: {At(plain)})" : ""));
                    }
                }
            }
        }
        foreach (string id in new[] { "istanbul", "norfolk", "halifax", "faslane", "liverpool" })
            Assert.True(named.Contains($"{id} 0"), $"{id}: in a stamped chunk, checked");
        Console.WriteLine($"    {ports} ports of 5 campaigns placed");
    }

    // ((For the ports in stamped chunks only) Made-up ground: a port whose own point is water, the near bank
    // 0.4 nm west of it, the far bank 2.6 nm east, the landing coming from the east. Judged to the port's point (no beach has a dry drive to
    // it), the beach is on the far bank, the water between it and the garrison; judged to the garrison's ground (`dryToGarrison`), both
    // forces stand on the near bank. A port on dry ground is placed the same either way.
    public static void ABeachAcrossTheWaterFromTheGarrisonKeepsItsPenalty()
    {
        var port = new GeoPoint(39.2, 127.4);
        double EastNm(GeoPoint p) => (p.Lon - port.Lon) * 60 * Math.Cos(port.Lat * Math.PI / 180);
        double Channel(GeoPoint p) => EastNm(p) > -0.4 && EastNm(p) < 2.6 ? -30 : 20;
        GeoPoint from = GeoPoint.Offset(port, 90, 20);
        PortAssault.Placed plain = PortAssault.Place(Channel, port, from, 13, 22), fixedUp = PortAssault.Place(Channel, port, from, 13, 22, dryToGarrison: true);
        Assert.True(plain.Garrison.Count == 13 && plain.Garrison.All(g => EastNm(g) < 0), "the garrison on the near bank");
        Assert.True(plain.BeachFound && EastNm(plain.Beach) > 2.6 && plain.Landing.All(l => EastNm(l) > 2.6), $"to the port's point: the beach across the water ({EastNm(plain.Beach):0.0} nm east)");
        Assert.True(fixedUp.Garrison.SequenceEqual(plain.Garrison), "the garrison the same");
        Assert.True(fixedUp.BeachFound && EastNm(fixedUp.Beach) < 0 && fixedUp.Landing.Count == 22 && fixedUp.Landing.All(l => EastNm(l) < 0),
                    $"to the garrison's ground: the beach on its bank ({EastNm(fixedUp.Beach):0.0} nm east), every lander there");
        Assert.True(DryWalk(Channel, fixedUp.Beach, fixedUp.Garrison[0]), "a dry line between them");
        double Coast(GeoPoint p) => EastNm(p) * 30 + 5;
        PortAssault.Placed a = PortAssault.Place(Coast, port, GeoPoint.Offset(port, 270, 10), 13, 22), b = PortAssault.Place(Coast, port, GeoPoint.Offset(port, 270, 10), 13, 22, dryToGarrison: true);
        Assert.True(a.Beach.Equals(b.Beach) && a.Landing.SequenceEqual(b.Landing), "a port on dry ground: the same either way");
    }

    // (Auto-resolve plays the same rules) The ground exchange: the same seed the same outcome; odds that go with the force and the
    // garrison (5 US Marine battalions against a minor port of 2 Soviet battalions and its batteries and SAM site most often take it, against a
    // naval base's 3 less often, 2 battalions seldom; 15 against a depot's 5 most often), gunfire support helping.
    public static void TheGroundExchangeIsSeededAndPlausible()
    {
        List<string> marines = Units("USMC", 5), extras = new List<string> { "wp_asc_rubezh", "wp_asc_rubezh", "wp_sam_site_sa-3" };
        List<string> minor = Units("Soviet", PortAssaultTables.MinorBattalions).Concat(extras).ToList();
        List<string> major = Units("Soviet", PortAssaultTables.MajorBattalions).Concat(extras).Concat(new[] { "wp_sam_site_sa-3" }).ToList();
        List<string> depot = Units("Soviet", PortAssaultTables.DepotBattalions).Concat(extras).Concat(new[] { "wp_asc_rubezh", "wp_asc_rubezh", "wp_sam_site_sa-3", "wp_sam_site_sa-3" }).ToList();
        var a = PortAssault.Ground(Fighters(marines, major), 0.3, 0, 7);
        var b = PortAssault.Ground(Fighters(marines, major), 0.3, 0, 7);
        Assert.True(a.Destroyed.SetEquals(b.Destroyed) && a.Taken == b.Taken && a.Rounds == b.Rounds, "seeded: the same");
        // (Support as Invasions.Support gives it: East Asia's ARG Alpha alone +13 %, with two gun escorts about +40 %.)
        const double arg = 0.13, escorted = 0.4;
        double minorOdds = Odds(marines, minor, arg), majorOdds = Odds(marines, major, arg), unsupported = Odds(marines, major, 0), majorEscorted = Odds(marines, major, escorted);
        double twoBattalions = Odds(Units("USMC", 2), major, escorted), depotOdds = Odds(Units("USMC", 15), depot, arg);
        double navalInfantry = Odds(Units("SovietNavalInfantry", 5), Units("US", PortAssaultTables.MinorBattalions).Concat(extras).ToList(), arg);
        Console.WriteLine($"    5 bn USMC: minor {Odds(marines, minor, 0):P0} / {minorOdds:P0} / {Odds(marines, minor, escorted):P0} (support 0 / +13 % / +40 %), "
                          + $"major {unsupported:P0} / {majorOdds:P0} / {majorEscorted:P0}; 2 bn vs major {twoBattalions:P0}; 15 bn vs depot {Odds(Units("USMC", 15), depot, 0):P0} / {depotOdds:P0}; "
                          + $"5 bn naval infantry vs a US minor port {navalInfantry:P0}");
        Assert.InRange(minorOdds, 0.75, 1, "5 battalions against a minor port");
        Assert.InRange(majorOdds, 0.3, minorOdds, "against a naval base");
        Assert.True(unsupported <= majorOdds && majorOdds < majorEscorted, "support helps");
        Assert.InRange(twoBattalions, 0, 0.2, "2 battalions against a naval base");
        Assert.InRange(depotOdds, 0.6, 1, "15 against a depot");
        // Survivors: a battalion's strength from what is left of it; under BrokenShare it is gone.
        Assert.True(Math.Abs(PortAssault.StrengthAfter(1, new[] { ("usa_apc_aav7", true), ("usa_apc_aav7", true), ("usa_mbt_m60", false), ("usa_car_hmmwv_tow", true) }) - 4.0 / 7) < 1e-9,
                    "an M60 lost: 4/7 of its rating left");
        Assert.True(PortAssault.StrengthAfter(0.5, new[] { ("usa_apc_aav7", true), ("usa_mbt_m60", false), ("usa_car_hmmwv_tow", false) }) == 0, "under a fifth: gone");
        Assert.True(PortAssault.Fielded(5, 0.5) == 3 && PortAssault.Fielded(4, 0.1) == 1 && PortAssault.Fielded(4, 1) == 4, "a worn battalion fields its share");
    }

    // ((Rework G3b: no battalion requirement for ports) Under the new rules one landing ship, fewer than 5 battalions,
    // may invade a port or a depot; with none aboard it is refused for that; the panels say "any battalions".)
    public static void APortOrDepotNeedsAnyBattalions()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        Assert.True(sim.Invasions.AshoreRules(player), "the new rules");
        TaskForce group = state.TaskForces.Where(t => t.SideId == player && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        Hull keep = group.Ships.Where(s => sim.Invasions.LiftOf(s) > 0).OrderBy(sim.Invasions.LiftOf).ThenBy(s => s.Id).First();
        group.Ships.RemoveAll(s => s != keep && sim.Invasions.LiftOf(s) > 0);
        int have = sim.Invasions.Battalions(group);
        Assert.True(have > 0 && have < Invasions.PortBattalions, $"{have} battalions aboard");
        BaseDefinition port = state.Definition.bases.Where(b => sim.Invasions.Invadable(b, player) && b.kind != BaseKind.AirBase && !b.depot).OrderBy(b => b.id).First();
        BaseDefinition depot = state.Definition.bases.Where(b => sim.Invasions.Invadable(b, player) && b.depot).OrderBy(b => b.id).FirstOrDefault();
        Assert.True(sim.Invasions.AssaultRefused(group, port) == null && (depot == null || sim.Invasions.AssaultRefused(group, depot) == null), "a port and a depot both open");
        Assert.True(sim.Invasions.RequiredText(player, port) == "any battalions" && sim.Invasions.Required(player, port) == 1, sim.Invasions.RequiredText(player, port));
        group.Ships.Remove(keep);
        Assert.True(sim.Invasions.AssaultRefused(group, port) is string none && none.Contains("carries no battalions"), "none aboard: refused");
        // (The AI keeps its 6, a rule of how its landings are made up.)
        string enemy = state.Definition.sides.First(s => s.id != player).id;
        Assert.True(sim.Invasions.Required(enemy, port) == Invasions.AiBattalions, "the AI's six");
    }

    // (5 surviving battalions make one division, a full port landing one, a depot landing three; under 5, a brigade)
    // Counted by surviving battalion, not by strength: 5 at 60-80 % one division at their mean (about 70 %), 4 a brigade, 12 two divisions
    // and a brigade, 15 whole three divisions; broken ones (0) left out.
    public static void SurvivorsMakeDivisionsOrABrigade()
    {
        var f = PortAssault.Formations(new[] { 0.6, 0.65, 0.7, 0.75, 0.8 }, Invasions.PortBattalions);
        Assert.True(f.Count == 1 && !f[0].Brigade && Math.Abs(f[0].Strength - 70) < 1e-9, "5 at 60-80 %: one division at 70 %");
        f = PortAssault.Formations(new[] { 1.0, 0.5, 0.9, 0.6 }, Invasions.PortBattalions);
        Assert.True(f.Count == 1 && f[0].Brigade && Math.Abs(f[0].Strength - 60) < 1e-9, "4: a brigade at their mean by its size, 75 % x 4/5");
        f = PortAssault.Formations(new[] { 1.0 }, Invasions.PortBattalions);
        Assert.True(f.Count == 1 && f[0].Brigade && Math.Abs(f[0].Strength - 20) < 1e-9, "1 whole: a brigade at 20 %, not a 4-battalion one's");
        f = PortAssault.Formations(Enumerable.Repeat(0.9, 12).ToList(), Invasions.PortBattalions);
        Assert.True(f.Count == 3 && !f[0].Brigade && !f[1].Brigade && f[2].Brigade && Math.Abs(f[0].Strength - 90) < 1e-9 && Math.Abs(f[2].Strength - 36) < 1e-9,
                    "12: two divisions and a brigade of 2");
        f = PortAssault.Formations(Enumerable.Repeat(1.0, 15).ToList(), Invasions.PortBattalions);
        Assert.True(f.Count == 3 && f.All(x => !x.Brigade && x.Strength == 100), "a depot's 15: three divisions");
        f = PortAssault.Formations(new[] { 0.0, 0.8, 0.0, 0.7, 0.9, 0.6, 0.5 }, Invasions.PortBattalions);
        Assert.True(f.Count == 1 && !f[0].Brigade && Math.Abs(f[0].Strength - 70) < 1e-9, "7 with 2 broken: the 5 left a division");
        Assert.True(PortAssault.Formations(new double[0], Invasions.PortBattalions).Count == 0, "none left: none");
    }

    // The player's landing group of East Asia (new rules) set 8 nm off an enemy port on a land cell, on an Invade mission.
    private static (CampaignSim Sim, TaskForce Group, BaseDefinition Port) OffAPort()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        sim.Battles.Seabed = new SeabedFiles(Terrain, p => sim.Nav.DepthM(p));
        TaskForce group = state.TaskForces.Where(t => t.SideId == player && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        Assert.True(sim.Invasions.Battalions(group) >= Invasions.PortBattalions, $"{group.Name}: {sim.Invasions.Battalions(group)} battalions");
        var cells = new HashSet<string>(sim.Fronts.Map.Cells.SelectMany(c => c.BaseIds));
        BaseDefinition port = state.Definition.bases.Where(b => sim.Invasions.Invadable(b, player) && b.kind != BaseKind.AirBase && !state.IsDepot(b) && cells.Contains(b.id))
            .OrderBy(b => b.id).First();
        GeoPoint at = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(state.Position(port), k * 10, 8)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        Assert.True(sim.Missions.Invade(group, port) == null, "the Invade mission");
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        return (sim, group, port);
    }

    // The landing's approach contact first, within 20 nm too (taken as fought: the contact let go, its approach met),
    // then the battle ashore's contact; ((A 4 h timer in between, as in the old system) no sooner than
    // InvadeHours after the approach's.
    private static Engagement AshoreContact(CampaignSim sim, TaskForce group, BaseDefinition port)
    {
        sim.Invasions.Approaches();
        Engagement approach = sim.State.PendingEngagement;
        Assert.True(approach?.Landing?.Approach == true && !approach.Landing.Ashore && sim.State.AssaultsMet.Contains($"{group.Id}>{port.id}"), "the approach's contact first");
        sim.State.PendingEngagement = null;
        sim.Invasions.Approaches();
        Assert.True(sim.State.PendingEngagement == null, "no battle ashore at the next step: 4 h after the approach's at the earliest");
        sim.State.Now = sim.State.Now.AddHours(Invasions.InvadeHours);
        sim.Invasions.Approaches();
        return sim.State.PendingEngagement;
    }

    // ((The two battles kept separate, 4 h apart as in the old system) The player's landing
    // 8 nm off its port: the approach's contact, fought (nothing destroyed); its outcome says when the battalions go ashore, 4 h on by the
    // campaign's clock (Invasions.InvadeHours, the old hold's figure); until then no contact, the group in its place on its Invade mission,
    // its status naming the time; a minute before: still none; at the time: told once that the 4 h are up, and the battle ashore's contact.
    // Stalled, the next battle ashore comes 2 h later as before (BeachContactHours: no second 4 h). The wait crosses a save. A save from
    // before it (the approach met, no wait kept) goes ashore at once, as it did. A landing called off forgets its wait.
    public static void MultiplayerAshoreWaitFollowsTheCurrentFriendlyInvasionOnly()
    {
        var (host, group, port) = OffAPort();
        var s = host.State;
        host.Invasions.Approaches();
        var contact = s.PendingEngagement;
        Assert.True(contact?.Landing?.Approach == true, "real approach battle");
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        host.Battles.Apply(host.Battles.Plan(contact, deployment), new HashSet<string>(), 1);
        var end = host.Invasions.GoesAshoreAt(group, port);
        Assert.True(end == s.Now.AddHours(Invasions.InvadeHours), "approach created the hold");
        var pair = new MultiplayerJointOrdersTests.Pair(host, NewSim());
        var guest = pair.Guest;
        var copy = guest.State.TaskForces.Single(t => t.Id == group.Id);
        foreach (int minutes in new[] { -120, -1, 0 })
        {
            s.Now = end.Value.AddMinutes(minutes);
            pair.Sync();
            Assert.True(guest.Invasions.GoesAshoreAt(copy, guest.State.Base(port.id)) ==
                host.Invasions.GoesAshoreAt(group, port) && guest.Missions.Describe(copy) == host.Missions.Describe(group),
                "both panels show the same landing deadline through exact expiry");
        }
        group.Mission = null;
        pair.Sync();
        Assert.True(guest.State.AshoreWaits.Count == 0 && guest.Invasions.MapCountdowns().All(h => h.Group != group.Id),
            "a mission that ended cannot keep the old timer");
    }

    public static void MultiplayerGarrisonReportsOnlyCurrentFriendlyLosses()
    {
        var sim = NewSim();
        var state = sim.State;
        var places = state.Definition.bases.Where(b => state.IsPlayerSide(state.OwnerOf(b.id)) &&
            sim.Invasions.TroopsAt(b).Count > 0 && b.kind != BaseKind.AirBase).Take(2).ToArray();
        var other = state.Definition.bases.First(b => state.OwnerOf(b.id) == "red");
        var pair = new MultiplayerJointOrdersTests.Pair(sim, NewSim());
        int initial = sim.Invasions.TroopsAt(places[0]).Count;
        var loss = new LandUnitLoss { BaseId = places[0].id, UnitIni = sim.Invasions.TroopsAt(places[0])[0],
            Until = state.Now.AddHours(Invasions.LandLossHours) };
        state.LandUnitsLost.Add(loss);
        state.LandUnitsLost.Add(new LandUnitLoss { BaseId = other.id, UnitIni = "concealed", Until = loss.Until });
        pair.Sync();
        var guest = pair.Guest;
        Assert.True(guest.State.LandUnitsLost.Single().BaseId == places[0].id &&
            guest.Invasions.TroopsAt(guest.State.Base(places[0].id)).Count == initial - 1,
            "only the friendly garrison loses one defender");
        int first = guest.GuestLossRevision;
        loss.BaseId = places[1].id;
        loss.UnitIni = sim.Invasions.TroopsAt(places[1])[0];
        pair.Sync();
        Assert.True(guest.GuestLossRevision > first && places.All(b =>
            guest.Invasions.DefencesLine(guest.State.Base(b.id)) == sim.Invasions.DefencesLine(b)),
            "the count can stay constant while the affected base changes");
        state.Now = loss.Until;
        pair.Sync();
        Assert.True(guest.State.LandUnitsLost.Count == 0 && guest.GuestLossRevision > first,
            "aged losses disappear at the recovery boundary");
    }

    public static void TheBattleAshoreComesFourHoursAfterTheApproach()
    {
        var (sim, group, port) = OffAPort();
        CampaignState state = sim.State;
        string key = $"{group.Id}>{port.id}";
        GeoPoint place = group.Position;
        sim.Invasions.Approaches();
        Engagement approach = state.PendingEngagement;
        Assert.True(approach?.Landing?.Approach == true && !approach.Landing.Ashore, "the approach's contact");
        DateTime met = state.Now;
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        sim.Battles.Apply(sim.Battles.Plan(approach, deployment), new HashSet<string>(), 1);
        Assert.True(state.Now == met, "(a battle doesn't move the campaign's clock)");
        DateTime at = met.AddHours(Invasions.InvadeHours);
        Assert.True(Invasions.InvadeHours == 4 && state.AshoreWaits.TryGetValue(key, out AshoreWait wait) && wait.At == at && !wait.Over, "the wait: 4 h from the approach's contact");
        string outcome = state.Reports.Last().Landing;
        Assert.True(outcome != null && outcome.Contains($"They go ashore at {TimeText.At(at, state.Now)} at the earliest, 4 h after this battle."), outcome);
        Assert.True(state.Messages.Count(m => m.Text.Contains("ashore at") && m.Text.Contains("at the earliest")) == 1, "told once as it begins");
        for (int minutes = 0; minutes < 240; minutes += 30)
        {
            state.Now = met.AddMinutes(minutes);
            sim.Invasions.Approaches();
            sim.Missions.Update();
            Assert.True(state.PendingEngagement == null && state.OwnerOf(port.id) != state.PlayerSideId, $"{minutes} min on: no battle ashore yet");
        }
        Assert.True(group.Mission?.Kind == MissionKind.Invade && group.Mission.BaseId == port.id && GeoPoint.DistanceNm(group.Position, place) < 0.01, "the group in its place, on its Invade mission");
        Assert.True(sim.Missions.Describe(group).Contains($"its battalions go ashore at {TimeText.At(at, state.Now)}"), sim.Missions.Describe(group));
        state.Now = at.AddMinutes(-1);
        sim.Invasions.Approaches();
        Assert.True(state.PendingEngagement == null && !state.Messages.Any(m => m.Text.Contains("since the approach are up")), "a minute before: nothing");
        // The save round trip, the wait running.
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "wait" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json && loaded.AshoreWaits.TryGetValue(key, out AshoreWait kept) && kept.At == at && !kept.Over, $"the wait crosses a save ({refused})");
        state.Now = at;
        sim.Invasions.Approaches();
        Engagement ashore = state.PendingEngagement;
        Assert.True(ashore?.Landing?.Ashore == true && ashore.Landing.BaseId == port.id, "at the time: the battle ashore's contact");
        Assert.True(state.Messages.Count(m => m.Text == $"{group.Name}: the 4 h since the approach are up. Its battalions go ashore at {port.name} now.") == 1
                    && state.AshoreWaits[key].Over, "told once as it ends");
        Assert.True(sim.Missions.Describe(group).Contains("the battle ashore takes it"), sim.Missions.Describe(group));
        // That battle over with the port not taken (the contact let go): the next battle ashore 2 h on, no second wait.
        state.PendingEngagement = null;
        state.Now = at.AddHours(Invasions.BeachContactHours).AddMinutes(-1);
        sim.Invasions.Approaches();
        Assert.True(state.PendingEngagement == null, "(a minute before the 2 h: none)");
        state.Now = at.AddHours(Invasions.BeachContactHours);
        sim.Invasions.Approaches();
        Assert.True(state.PendingEngagement?.Landing?.Ashore == true && state.Messages.Count(m => m.Text.Contains("since the approach are up")) == 1, "the next battle ashore 2 h after the last, as before");
        // Called off: the wait forgotten with the approach.
        state.PendingEngagement = null;
        group.Mission = null;
        sim.Invasions.Approaches();
        Assert.True(state.AshoreWaits.Count == 0 && state.AssaultsMet.Count == 0, "called off: forgotten");

        // A save from before the wait: its approach met, nothing kept: ashore at the next step, as it did.
        var (older, g, p) = OffAPort();
        older.Invasions.Approaches();
        older.State.PendingEngagement = null;
        older.State.AshoreWaits.Clear();
        older.Invasions.Approaches();
        Assert.True(older.State.PendingEngagement?.Landing?.Ashore == true && !older.State.Messages.Any(m => m.Text.Contains("since the approach are up")), "an older save's landing: no wait");
    }

    // ((A port held by two tanks nobody could see; the last three defenders are revealed) The player's battle
    // ashore at a port, played: the mission has one more trigger, the last, as the game's own missions write a reveal: once all but three of
    // the TakePort objective's units are destroyed (UnitDestroyed with MinimumUnits), exactly those units are revealed to the player's
    // taskforce, identified, for good (Action_UnitRevealTime -1). Every trigger counted, the objective's own untouched. With three or fewer
    // from the start: five seconds in. The approach's mission has none; nor has the defender's battle ashore (EnemyLandingAshoreTests) or a
    // beach's. The briefing and the Guide say it.
    public static void TheLastThreeDefendersAreGivenToTheAttacker()
    {
        var (sim, group, port) = OffAPort();
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", "last-three");
        Dictionary<string, Dictionary<string, string>> Written(BattlePlan battle) =>
            AirfieldsInBattleTests.Ini(DynamicCampaignMod.Game.Battle.MissionWriter.Write(battle, "Ashore", folder, new MissionWriterTests.Stores()));
        List<string> Reveals(Dictionary<string, Dictionary<string, string>> ini) => ini.Where(s => s.Value.ContainsKey("Action_UnitRevealToTaskforce")).Select(s => s.Key).ToList();

        // The approach's battle: no reveal.
        sim.Invasions.Approaches();
        Engagement approach = sim.State.PendingEngagement;
        Assert.True(approach?.Landing?.Approach == true && !approach.Landing.Ashore, "(the approach's contact)");
        BattlePlan first = sim.Battles.Plan(approach, deployment);
        Assert.True(first.Objectives.All(o => o.RevealLast == 0) && Reveals(Written(first)).Count == 0, "the approach's mission: no reveal");
        sim.State.PendingEngagement = null;
        sim.State.Now = sim.State.Now.AddHours(Invasions.InvadeHours);
        sim.Invasions.Approaches();
        Engagement e = sim.State.PendingEngagement;
        Assert.True(e?.Landing?.Ashore == true, "(the battle ashore's contact)");
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        BattleObjective take = plan.Objectives.Single(o => o.Key == "TakePort");
        Assert.True(Invasions.LastDefendersKnown == 3 && take.RevealLast == 3 && take.UnitTags.Count > 3 && plan.Objectives.Count(o => o.RevealLast > 0) == 1, $"TakePort alone, the last three of {take.UnitTags.Count}");
        Dictionary<string, Dictionary<string, string>> ini = Written(plan);
        int triggers = int.Parse(ini["Mission"]["NumberOfTriggers"]);
        Assert.True(Enumerable.Range(1, triggers).All(k => ini.ContainsKey($"Trigger{k}")) && !ini.ContainsKey($"Trigger{triggers + 1}"), $"every trigger counted ({triggers})");
        Assert.True(Reveals(ini).SequenceEqual(new[] { $"Trigger{triggers}" }), $"one reveal, the last trigger ({string.Join(", ", Reveals(ini))})");
        Dictionary<string, string> own = ini.Values.Single(s => s.TryGetValue("Action_ObjectivesCompleted", out string key) && key == "TakePort"), reveal = ini[$"Trigger{triggers}"];
        string units = own["Condition_Condition1_Units"];
        Assert.True(units.Split(',').Length == take.UnitTags.Count && !own.ContainsKey("Condition_Condition1_MinimumUnits") && !own.ContainsKey("Action_UnitRevealToTaskforce"),
                    "(the objective's own trigger: every one of its units, as before)");
        Assert.True(reveal["Condition_Condition1_Type"] == "UnitDestroyed" && reveal["Condition_Condition1_Units"] == units
                    && reveal["Condition_Condition1_MinimumUnits"] == (take.UnitTags.Count - 3).ToString() && reveal["ConditionsCompleted"] == "<Condition1>",
                    $"once all but three are destroyed ({reveal["Condition_Condition1_MinimumUnits"]} of {take.UnitTags.Count})");
        Assert.True(reveal["Action_UnitRevealToTaskforce"] == "Taskforce1|Identify" && reveal["Action_UnitRevealTime"] == "-1" && reveal["Action_Units"] == units,
                    $"exactly the objective's units, to the player's taskforce, identified, for good ({reveal["Action_UnitRevealToTaskforce"]}, {reveal["Action_UnitRevealTime"]})");
        Assert.True(units.Split(',').All(u => u.StartsWith("Taskforce2LandUnit")), $"(the enemy's land units: {units})");
        string briefing = ContactBriefing.Of(sim, e).Text();
        Assert.True(briefing.Contains("In a battle you play, once 3 or fewer defenders still stand, their positions are given to you."), briefing);

        // Three or fewer from the start: five seconds in.
        var few = new BattlePlan { Engagement = plan.Engagement };
        few.Units.AddRange(plan.Units.Where(u => !take.UnitTags.Contains(u.Tag)).Concat(plan.Units.Where(u => take.UnitTags.Contains(u.Tag)).Take(2)));
        var last = new BattleObjective { Key = "TakePort", Text = take.Text, Score = 100, RevealLast = 3 };
        last.UnitTags.AddRange(few.Units.Where(u => take.UnitTags.Contains(u.Tag)).Select(u => u.Tag));
        few.Objectives.Add(last);
        Dictionary<string, Dictionary<string, string>> small = Written(few);
        Dictionary<string, string> early = small[Reveals(small).Single()];
        Assert.True(early["Condition_Condition1_Type"] == "Time" && early["Condition_Condition1_Time"] == "5" && !early.ContainsKey("Condition_Condition1_Units")
                    && early["Action_Units"].Split(',').Length == 2 && early["Action_UnitRevealTime"] == "-1", "two defenders in all: revealed five seconds in");

        // A beach's battle: none.
        Assert.True(new BattleObjective { Key = "TakeBeach" }.RevealLast == 0, "(an objective has none unless given)");
    }

    // (An approach found with nothing to fight it (the port's defences ashore down, nothing afloat or on its field): no
    // contact; the landing told once that its battalions go ashore 4 h on, however often the approach is looked at again (every 30 minutes);
    // then they land, the port taken with no battle.
    public static void AnUndefendedApproachWaitsFourHoursToo()
    {
        var (sim, group, port) = OffAPort();
        CampaignState state = sim.State;
        string holder = state.OwnerOf(port.id), key = $"{group.Id}>{port.id}";
        // (Nothing of the holder's anywhere: no ships, no aircraft, no defenders ashore.)
        state.TaskForces.RemoveAll(t => t.SideId == holder);
        state.Squadrons.RemoveAll(s => s.SideId == holder);
        state.Flights.RemoveAll(f => f.SideId == holder);
        state.PendingFlights.Clear();
        foreach (BaseDefinition b in sim.Invasions.Place(port))
        {
            state.Defenders.Remove(b.id);
            foreach (string unit in sim.Invasions.GarrisonUnits(b).Concat(sim.Invasions.DefendersOf(b)))
                state.LandUnitsLost.Add(new LandUnitLoss { BaseId = b.id, UnitIni = unit, Until = state.Now.AddHours(Invasions.LandLossHours) });
        }
        Assert.True(sim.Invasions.AssaultDefenders(port).Count == 0 && sim.Invasions.LandUnitsLeft(port) == 0, $"(nothing ashore: {sim.Invasions.AssaultDefenders(port).Count}, {sim.Invasions.LandUnitsLeft(port)})");
        DateTime found = state.Now, at = found.AddHours(Invasions.InvadeHours);
        for (int minutes = 0; minutes < 240; minutes += 10)
        {
            state.Now = found.AddMinutes(minutes);
            sim.Invasions.Approaches();
            Assert.True(state.PendingEngagement == null && state.OwnerOf(port.id) == holder, $"{minutes} min on: not taken yet");
        }
        Assert.True(state.AshoreWaits.TryGetValue(key, out AshoreWait wait) && wait.At == at, "the wait from the first finding");
        string told = $"{group.Name} finds nothing in its way off {port.name}: its battalions go ashore at {TimeText.At(at, found)} (4 h), once within 20 nm of it.";
        Assert.True(state.Messages.Count(m => m.Text == told) == 1 && state.Messages.Count(m => m.Text.Contains("finds nothing in its way")) == 1,
                    $"told once: {string.Join(" | ", state.Messages.Where(m => m.Text.Contains("ashore")).Select(m => m.Text))}");
        state.Now = at;
        sim.Invasions.Approaches();
        if (state.OwnerOf(port.id) == holder)
        {
            // (The approach's own look fell on this step: the landing the next.)
            state.Now = at.AddMinutes(1);
            sim.Invasions.Approaches();
        }
        Assert.True(state.OwnerOf(port.id) == state.PlayerSideId && state.PendingEngagement == null, "4 h on: the port taken, no battle");
        Assert.True(state.Messages.Count(m => m.Text.Contains("since the approach are up")) == 1, "the end told once");
    }

    // (Reaching the port is a battle like any contact) Within InvadeNm the player's landing makes the battle ashore: its
    // battalions ashore as Marines on the DEM's land, facing the port, against the port's defenders (every one the objective); every
    // defender destroyed, the port is ours and the battalions left ashore in its cell (all but 4 destroyed: a brigade), the port their
    // entry, attached to a corps; the landing ships empty. No hold, no beach contact.
    public static void ABattleAshoreTakesThePortAndLandsTheSurvivors()
    {
        var (sim, group, port) = OffAPort();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        int battalions = sim.Invasions.Battalions(group);
        Assert.True(sim.Missions.Describe(group).Contains("battle ashore") || sim.Invasions.StateOf(group, port, null) == Invasions.HoldState.Ashore, sim.Missions.Describe(group));
        Engagement e = AshoreContact(sim, group, port);
        Assert.True(e?.Landing?.Ashore == true && e.Landing.Beach && e.Landing.BaseId == port.id, "the battle ashore's contact");
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        List<BattleUnit> ours = plan.Units.Where(u => u.AshoreShipId != 0).ToList(), theirs = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).ToList();
        int fielded = sim.Invasions.LandingForce(group).Sum(f => f.Units.Count);
        Assert.True(ours.Count == fielded && ours.All(u => u.Ashore && u.SideId == player && u.Kind == BattleUnitKind.Land), $"the landing's {fielded} vehicles ashore ({ours.Count})");
        Assert.True(ours.Count(u => u.UnitIni == "usa_apc_aav7") == 2 * battalions, "as US Marines");
        Assert.True(theirs.Count == sim.Invasions.AssaultDefenders(port).Count && theirs.All(u => u.Ashore), $"the port's defenders ({theirs.Count})");
        Assert.True(plan.Objectives.Any(o => o.Key == "TakePort" && o.UnitTags.Count == theirs.Count && o.Message != null && theirs.All(t => o.UnitTags.Contains(t.Tag))),
                    "the objective in the mission: the same units as the campaign's rule");
        // (The landing group's gun-armed ships support it, wherever they start.)
        double support = sim.Invasions.Support(plan, new HashSet<string>(), player, ours: true);
        Assert.True(support > 0, "gunfire support");
        Console.WriteLine($"    {group.Name}'s gunfire support: +{support:P0}");
        // (Not another group of ours in the battle, wherever it is, unless it escorts or covers the landing; not a ship whose
        // gun rounds were all fired in it; the defender's only from the port's sortie or within gun range of it.)
        TaskForce other = state.TaskForces.First(t => t.SideId == player && t != group && t.Convoy == null && t.Ships.Any(s => state.Definition != null
                                                                                                                   && sim.Catalog.Ship(s.UnitIni).Ammo.Any(a => sim.Catalog.AmmoCategory(a.Key) == AmmoCategory.Gun)));
        Hull gunship = other.Ships.First(s => sim.Catalog.Ship(s.UnitIni).Ammo.Any(a => sim.Catalog.AmmoCategory(a.Key) == AmmoCategory.Gun));
        var stranger = new BattleUnit { Tag = "stranger", SideId = player, Kind = BattleUnitKind.Ship, UnitIni = gunship.UnitIni, Hull = gunship, TaskForce = other,
                                        Position = GeoPoint.Offset(state.Position(port), 0, 120) };
        plan.Units.Add(stranger);
        Assert.True(Math.Abs(sim.Invasions.Support(plan, new HashSet<string>(), player, ours: true) - support) < 1e-9 || support >= Invasions.SupportCap, "a group 120 nm off: none");
        GroupMission was = other.Mission;
        other.Mission = new GroupMission { Kind = MissionKind.Escort, TargetId = group.Id };
        Assert.True(sim.Invasions.Support(plan, new HashSet<string>(), player, ours: true) > support || support >= Invasions.SupportCap, "escorting the landing: it supports");
        other.Mission = was;
        plan.Units.Remove(stranger);
        var dry = plan.Units.Where(u => u.Kind == BattleUnitKind.Ship && u.Hull != null)
            .ToDictionary(u => u.Tag, u => u.Hull.Ammo.Where(a => sim.Catalog.AmmoCategory(a.Key) == AmmoCategory.Gun).ToDictionary(a => a.Key, a => a.Value));
        Assert.True(sim.Invasions.Support(plan, new HashSet<string>(), player, ours: true, fired: dry) == 0, "its guns fired dry: none");
        var enemyFar = new BattleUnit { Tag = "far", SideId = e.EnemySideId, Kind = BattleUnitKind.Ship, UnitIni = gunship.UnitIni, Hull = gunship, TaskForce = other,
                                        Position = GeoPoint.Offset(state.Position(port), 0, 60) };
        plan.Units.Add(enemyFar);
        double theirSupport = sim.Invasions.Support(plan, new HashSet<string>(), player, ours: false);
        Assert.True(theirSupport == sim.Invasions.Support(plan, new HashSet<string> { "far" }, player, ours: false), "an enemy ship 60 nm off: none");
        Assert.True(sim.Invasions.Support(plan, new HashSet<string>(), player, ours: false, ended: new Dictionary<string, GeoPoint> { ["far"] = GeoPoint.Offset(state.Position(port), 0, 5) })
                    > theirSupport, "one that ended the battle 5 nm off the port: it supports");
        plan.Units.Remove(enemyFar);
        Seabed bed = sim.Battles.Seabed.Around(e.Point);
        Assert.True(ours.Concat(theirs).All(u => -bed.DepthM(u.Position) >= PortAssault.LandM), "every one on the DEM's land");
        Assert.True(ours.All(u => GeoPoint.DistanceNm(u.Position, state.Position(port)) > theirs.Max(t => GeoPoint.DistanceNm(t.Position, state.Position(port)))), "outside the garrison's ring");
        // Every defender and all but 4 battalions' vehicles destroyed in the battle played.
        var destroyed = new HashSet<string>(theirs.Select(u => u.Tag));
        int lose = Math.Max(1, battalions - 4);
        foreach (var lost in ours.GroupBy(u => (u.AshoreShipId, u.AshoreBattalion)).Take(lose))
            destroyed.UnionWith(lost.Select(u => u.Tag));
        int divisions = state.Fronts.Divisions.Count;
        LandCell cell = sim.Fronts.Map.Cells.First(c => c.BaseIds.Contains(port.id));
        sim.Battles.Apply(plan, destroyed, 1.5);
        Assert.True(state.OwnerOf(port.id) == player, $"{port.name} taken");
        List<DivisionState> landed = state.Fronts.Divisions.Skip(divisions).ToList();
        var formations = PortAssault.Formations(Enumerable.Repeat(1.0, battalions - lose).ToList(), Invasions.PortBattalions);
        Assert.True(landed.Count == formations.Count && landed.Zip(formations, (d, f) => d.Brigade == f.Brigade && Math.Abs(d.Strength - f.Strength) < 1e-6).All(x => x) && landed[0].CellId == cell.Id && landed[0].SideId == player
                    && landed[0].Brigade, $"{battalions - lose} battalions left: a brigade in its cell ({string.Join(", ", landed)})");
        Assert.True(sim.Fronts.Standing(sim.Fronts.FrontOf(cell)).Entries.TryGetValue(player, out string entry) && entry == cell.Id, "the port their entry");
        Assert.True(sim.Invasions.Battalions(group) == 0 && state.WornLifts.Count == 0, "its landing ships empty");
        Assert.True(state.Reports.Last().Landing?.Contains("taken") == true, state.Reports.Last().Landing);
        sim.Corps.Resolve();
        Assert.True(sim.Corps.CorpsIdOf(landed[0]) != null && sim.Corps.IsAttached(landed[0]), "attached to a corps");
        Assert.True(state.Messages.All(m => !m.Text.Contains("hold within")), "no hold");
    }

    // A battle ashore lost: every vehicle of the landing destroyed, the port still the enemy's, the landing's lift empty (WornLift) and the
    // landing unable to go in again; the defenders destroyed stay down; the save round trip keeps the worn lift; in a port of ours the
    // battalions are made up again after ReembarkHoursAt. Auto-resolved, the same contact goes through the ground exchange, seeded.
    public static void AStalledAssaultWearsTheBattalionsUntilPort()
    {
        var (sim, group, port) = OffAPort();
        CampaignState state = sim.State;
        int battalions = sim.Invasions.Battalions(group);
        var deployment = new Deployment();
        deployment.TaskForces.Add(group);
        BattlePlan plan = sim.Battles.Plan(AshoreContact(sim, group, port), deployment);
        List<BattleUnit> ours = plan.Units.Where(u => u.AshoreShipId != 0).ToList();
        BattleUnit defender = plan.Units.First(u => u.Objective);
        var destroyed = new HashSet<string>(ours.Select(u => u.Tag)) { defender.Tag };
        sim.Battles.Apply(plan, destroyed, 1);
        Assert.True(state.OwnerOf(port.id) != state.PlayerSideId, "not taken");
        Assert.True(sim.Invasions.Battalions(group) == 0 && state.WornLifts.Count > 0 && sim.Invasions.AssaultRefused(group, port) != null, "nothing left aboard");
        // (A stored defender goes for good, by its id; troops stay down 48 h.)
        Assert.True(defender.DefenderId != 0 ? sim.Invasions.StoredAt(port).All(d => d.Id != defender.DefenderId) && state.LandUnitsLost.Count == 0
                        : state.LandUnitsLost.Any(l => l.BaseId == defender.BaseId && l.UnitIni == defender.UnitIni), "the defender destroyed stays down");
        Assert.True(state.Reports.Last().Landing?.Contains("thrown back") == true, state.Reports.Last().Landing);
        // The save round trip.
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "ashore" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json && loaded.WornLifts.Count == state.WornLifts.Count
                    && loaded.WornLifts.Zip(state.WornLifts, (x, y) => x.ShipId == y.ShipId && x.Strengths.SequenceEqual(y.Strengths)).All(s => s), $"round trip ({refused})");
        // Made up in a port of ours.
        BaseDefinition home = state.Definition.bases.Where(b => state.OwnerOf(b.id) == state.PlayerSideId && b.kind == BaseKind.NavalBase)
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), group.Position)).First();
        group.Mission = null;
        group.Route.Clear();
        group.PortId = home.id;
        group.Position = state.Position(home);
        state.Now = state.Now.AddHours(1);
        sim.Invasions.Update();
        state.Now = state.Now.AddHours(sim.Invasions.ReembarkHoursAt(home) + 1);
        sim.Invasions.Update();
        Assert.True(state.WornLifts.Count == 0 && sim.Invasions.Battalions(group) == battalions, $"made up again at {home.name}");

        // Auto-resolved: some defenders and some of ours left after the naval part, the ground exchange settles it, seeded.
        string Settle()
        {
            var (again, g, p) = OffAPort();
            var d = new Deployment();
            d.TaskForces.Add(g);
            BattlePlan battle = again.Battles.Plan(AshoreContact(again, g, p), d);
            // (The naval exchange first, with the land units ashore in it, then the ground exchange as it is applied.)
            AutoResolve.Outcome naval = AutoResolve.Resolve(battle, again.Catalog, 5);
            again.Battles.Apply(battle, naval.Destroyed, naval.Hours, naval.Fired, autoResolved: true, damage: naval.Damage, airWingLost: naval.AirWingLost,
                                wingUsed: naval.WingUsed, log: naval.Log);
            return $"{again.State.OwnerOf(p.id)} {battle.Engagement.Landing.GroundText} {again.Invasions.Battalions(g)}";
        }
        string one = Settle(), two = Settle();
        Assert.True(one == two && one.Contains("the fight ashore was settled"), $"the same: {one} / {two}");
        Console.WriteLine($"    auto-resolved: {one}");
    }

    // An older save's hold under way within reach finishes under the old rule: no battle ashore for it, its clock
    // running.
    public static void AHoldUnderWayFinishesUnderTheOldRule()
    {
        var (sim, group, port) = OffAPort();
        group.Mission.HoldSince = sim.State.Now.AddHours(-1);
        sim.State.AssaultsMet.Add($"{group.Id}>{port.id}");
        sim.Invasions.Approaches();
        Assert.True(sim.State.PendingEngagement?.Landing?.Ashore != true, "no battle ashore");
        Assert.True(sim.Invasions.StateOf(group, port, group.Mission.HoldSince) == Invasions.HoldState.Running, "its hold running");
    }

    // An older save: none of the battle ashore's state (no worn lift, no Ashore on a contact): it loads as whole lifts.
    public static void AnOlderSaveLoadsWithWholeLifts()
    {
        var (sim, group, _) = OffAPort();
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "old" };
        string json = CampaignSave.Write(sim.State, header).Replace("\"WornLifts\":[],", "");
        Assert.True(!json.Contains("WornLifts"), "(the field gone, as in an older save)");
        CampaignState loaded = CampaignSave.Read(json, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.WornLifts.Count == 0, $"loaded ({refused})");
        var again = new CampaignSim(loaded, _eastAsia.Value.Nav, new AshoreCatalog(SnapshotCatalog.Load(loaded.Definition.start.Year)));
        Assert.True(again.Invasions.Battalions(again.State.TaskForces.First(t => t.Id == group.Id)) == sim.Invasions.Battalions(group), "whole lifts");
    }
}
