using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// A ship in port at a fleet base refitted to another loadout of its class: which, for how much, who may order it, what stops it, what it
// does to the magazines, the ways it ends.
internal static class RefitTests
{
    private const string Knox = "usn_ff_knox_84";
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();

    // A catalogue as `inner` with some classes' specs edited.
    private sealed class Edited : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        private readonly Action<string, ShipSpec> _edit;
        public Edited(IUnitCatalog inner, Action<string, ShipSpec> edit)
        {
            _inner = inner;
            _edit = edit;
        }
        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            _edit(unitIni, spec);
            return spec;
        }
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    private static NavGrid NavOf(CampaignDefinition definition, string id)
    {
        if (!Navs.TryGetValue(id, out NavGrid nav))
            Navs[id] = nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        return nav;
    }

    // East Asia 1985, its sectors and fleet bases, the tests' plain catalogue (a Knox has Default, Late 1986 and LandAttack), nothing at sea, Fleet Admiral's rank, points in hand.
    internal static CampaignSim World(IUnitCatalog catalog = null, bool career = false)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        catalog ??= new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), NavOf(definition, "east_asia_1985"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Points["blue"] = 1000;
        sim.State.Ranks["blue"] = 5;
        // ((Custom weapons, CS-rules R6) The rounds a refit adds must be in the port's stock at the order: Yokosuka holds plenty of each.)
        foreach (string supply in new[] { "SurfaceToAir", "AntiShip", "LandAttack" })
            sim.State.StockOf("yokosuka").Add(supply, 1000);
        if (career)
            sim.State.Mode = CampaignMode.Career;
        return sim;
    }

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    // A group of ours in port there, long berthed, of one ship (full, in its class's default).
    internal static (TaskForce Group, Hull Ship) InPort(CampaignSim sim, string port = "yokosuka", string unit = Knox, string name = "USS Stump", string group = "TF 70.3")
    {
        var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = name, HomeId = port };
        Logistics.Fill(ship, sim.Catalog.Ship(unit));
        var taskForce = new TaskForce { Id = sim.State.NextId(), Name = group, SideId = "blue", Nation = "US", PortId = port, Position = sim.State.Position(B(sim, port)), InPortSince = sim.State.Now.AddHours(-10) };
        taskForce.Ships.Add(ship);
        sim.State.TaskForces.Add(taskForce);
        return (taskForce, ship);
    }

    private static List<SideMessage> Told(CampaignSim sim, string text) => sim.State.Messages.Where(m => m.Text.Contains(text)).ToList();

    private static void Hours(CampaignSim sim, int hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Logistics.Update();
    }

    private static void StrikeDock(CampaignSim sim, string port, double hours) =>
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.DryDock, BaseId = sim.Invasions.PlaceKey(B(sim, port)), SideId = "blue", Until = sim.State.Now.AddHours(hours) });

    private static RefitOffer Offer(CampaignSim sim, TaskForce group, Hull ship, string loadout) => sim.Refits.OffersFor(group, ship).Single(o => o.Loadout.Name == loadout);

    // --- Which ---------------------------------------------------------------------------------------------------

    public static void NamesAreTheGamesSplitAtTheirCapitals()
    {
        Assert.True(Refits.LoadoutName("AntiShip") == "Anti Ship" && Refits.LoadoutName("LandAttack") == "Land Attack" && Refits.LoadoutName("Late") == "Late" && Refits.LoadoutName("Default") == "Default", "split");
        Assert.True(Refits.TitleOf(new ShipLoadout { Name = "Late", Year = 1986 }) == "Late (1986)" && Refits.TitleOf(new ShipLoadout { Name = "LandAttack" }) == "Land Attack", "its year where the game has one");
        Assert.True(Refits.Left(26) == "1 d 2 h" && Refits.Left(24) == "1 d" && Refits.Left(5) == "5 h" && Refits.Left(0.5) == "1 h", "time left");
        var ship = new Hull { RefitTo = "LandAttack", RefitHoursLeft = 26 };
        Assert.True(Refits.ShipNote(ship) == "In refit to Land Attack · 1 d 2 h left" && Refits.CardNote(ship) == " · in refit to Land Attack, 1 d 2 h left", Refits.ShipNote(ship));
    }

    // Special and newer, the Shipyard's rule; never the current one; locked ones listed with their rank.
    public static void TheOffersAreTheShipyardsSpecialAndNewer()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "Late", "LandAttack" }), "the two above the class");
        RefitOffer late = Offer(sim, group, ship, "Late");
        Assert.True(late.Title == "Late (1986)" && late.Name == "Late" && late.Open && !late.Back, late.Title);
        sim.State.Ranks["blue"] = 0;
        late = Offer(sim, group, ship, "Late");
        Assert.True(!late.Open && late.AtRank == "1,200 renown" && late.Tier == 1, $"locked: {late.AtRank} (tier {late.Tier})");
        Assert.True(sim.Refits.Refused(B(sim, "yokosuka"), group, ship, late) == "At 1,200 renown", sim.Refits.Refused(B(sim, "yokosuka"), group, ship, late));
    }

    // ((Custom weapons, CS-rules R6: "hers, or another she may have by rank") Every loadout her rank allows, older ones too (only special or newer ones, and the way
    // back, before R6); the way back to the standard one marked; each at its own points: its standard weapons' value less hers.
    public static void AnyLoadoutHerRankAllowsAndTheWayBack()
    {
        var catalog = new Edited(new FixedCatalog(), (unit, spec) =>
        {
            if (unit != Knox)
                return;
            spec.Loadouts.Insert(0, new ShipLoadout { Name = "Early", Year = 1975, Ammo = { ["sam"] = 20, ["ssm"] = 4, ["shell"] = 600 } });
            spec.Loadouts.Single(l => l.Name == "Default").Year = 1980;
        });
        CampaignSim sim = World(catalog);
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "Early", "Late", "LandAttack" }), "Early is offered now");
        ship.Loadout = "LandAttack";
        List<RefitOffer> offers = sim.Refits.OffersFor(group, ship);
        Assert.True(offers.Select(o => o.Loadout.Name).SequenceEqual(new[] { "Early", "Default", "Late" }) && offers[1].Back && !offers[0].Back && !offers[2].Back, string.Join(",", offers.Select(o => o.Loadout.Name)));
        Assert.True(offers[1].Points == 150 - 170 && offers[2].Points == 240 - 170 && offers[1].Hours == offers[2].Hours, $"{offers[1].Points} and {offers[2].Points}: their worth less hers (prices as the game's, P7); other launchers both");
        ship.Loadout = "Early";
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "Default", "Late", "LandAttack" }), "an Early hull: the rest");
    }

    // Each exclusion: one loadout, identical weapons, an auxiliary, unarmed, a convoy's ship, no catalogue entry.
    public static void TheExclusions()
    {
        var catalog = new Edited(new FixedCatalog(), (unit, spec) =>
        {
            if (unit == "usn_ff_knox_same")
            {
                spec.Loadouts.Clear();
                spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = new Dictionary<string, int>(spec.Ammo) });
                spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = 1990, Ammo = new Dictionary<string, int>(spec.Ammo) });
            }
            if (unit == "usn_ff_knox_ras")
                spec.Roles.Add("RAS");
            if (unit == "usn_ff_knox_dry")
            {
                spec.Ammo.Clear();
            }
        });
        CampaignSim sim = World(catalog);
        CatalogueEntry Add(string unit)
        {
            var entry = new CatalogueEntry { unit = unit, side = "blue", nation = "US", tier = 0 };
            sim.State.Definition.catalogue.Add(entry);
            return entry;
        }
        foreach (string unit in new[] { "usn_ff_knox_same", "usn_ff_knox_ras", "usn_ff_knox_dry" })
            Add(unit);
        Assert.True(sim.Catalog.Ship("usn_dd_oneloadout").Loadouts.Count == 0, "(a class of one fit has no list)");
        foreach (string unit in new[] { "usn_ff_knox_same", "usn_ff_knox_ras", "usn_ff_knox_dry" })
        {
            var (g, s) = InPort(sim, unit: unit);
            Assert.True(sim.Refits.OffersFor(g, s).Count == 0, unit);
        }
        var (oneG, oneS) = InPort(sim, unit: "usn_dd_oneloadout");
        sim.State.Definition.catalogue.Add(new CatalogueEntry { unit = "usn_dd_oneloadout", side = "blue", nation = "US" });
        Assert.True(sim.Refits.OffersFor(oneG, oneS).Count == 0, "one loadout");
        var (noEntry, noEntryShip) = InPort(sim, unit: "usn_ff_knox_noentry");
        // ((1.0.1 package 7: patrol craft could be refitted in 1972 but not in 1985) A class the side has but cannot order refits too now,
        // on a stand-in entry (Refits.EntryOf).)
        Assert.True(sim.Refits.OffersFor(noEntry, noEntryShip).Count > 0, "no catalogue entry for the side: refitted on a stand-in entry");
        var (convoy, convoyShip) = InPort(sim);
        convoy.Convoy = new Convoy { FromBaseId = "yokosuka", ToBaseId = "yokosuka" };
        Assert.True(sim.Refits.OffersFor(convoy, convoyShip).Count == 0, "a convoy's");
        var (lent, lentShip) = InPort(sim);
        lentShip.LoanedFor = 42;
        Assert.True(sim.Refits.OffersFor(lent, lentShip).Count == 0, "a ship lent for an order");
    }

    // A class of three, one of them the Default's weapons under another name: never offered for nothing, nor as the way back; the Udaloy's and the Canadian Oberon's real rows go.
    public static void ALoadoutWithTheSameWeaponsIsNotOffered()
    {
        var catalog = new Edited(new FixedCatalog(), (unit, spec) =>
        {
            if (unit == Knox)
            {
                spec.Loadouts.Single(l => l.Name == "Late").Ammo = new Dictionary<string, int>(spec.Ammo);
                // ((Custom weapons) And its launchers: the Default's under another name.)
                spec.Pools["Late"] = spec.Pools["Default"];
            }
        });
        CampaignSim sim = World(catalog);
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.ClassRefits(Knox, sim.Catalog.Ship(Knox)), "(the class has a real choice)");
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "LandAttack" }), "Late is the Default's weapons: not offered");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "Late") == Refits.NothingText && ship.RefitTo == null && sim.State.PointsOf("blue") == 1000, "nor can it be ordered");
        // The way back: from LandAttack both have other weapons.
        ship.Loadout = "LandAttack";
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "Default", "Late" }), "from LandAttack they differ");
        // On Late, the way back to Default would change nothing.
        ship.Loadout = "Late";
        Assert.True(sim.Refits.OffersFor(group, ship).Select(o => o.Loadout.Name).SequenceEqual(new[] { "LandAttack" }), "no way back that changes nothing");
        foreach (var (id, year, side, unit, gone) in new[] { ("east_asia_1985", 1985, "red", "wp_bpk_udaloy", "Late"), ("atlantic_1972_hold_the_gap", 1972, "blue", "rcn_ss_oberon", "Default") })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            SnapshotCatalog real = SnapshotCatalog.Load(year);
            var refits = new Refits(StateFactory.Create(definition, real), real, new Shipyards(StateFactory.Create(definition, real), real));
            Assert.True(refits.OffersFor(new TaskForce { SideId = side }, new Hull { UnitIni = unit }).All(o => o.Loadout.Name != gone), $"{unit}: {gone}");
        }
    }

    // Each campaign's real classes: the T2 and the Charlie II out, the ones without an entry named; printed for the report.
    public static void TheRealCampaignsCensus()
    {
        foreach (var (id, year) in new[] { ("east_asia_1985", 1985), ("pacific_1985_red_tide", 1985), ("atlantic_1972_hold_the_gap", 1972), ("atlantic_1972_red_storm_rising", 1972), ("black_sea_1985_tutorial", 1985) })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            SnapshotCatalog catalog = SnapshotCatalog.Load(year);
            CampaignState state = StateFactory.Create(definition, catalog);
            var sim = new CampaignSim(state, NavOf(definition, id), catalog);
            Refits refits = sim.Refits;
            int fleets = definition.fleets?.Count ?? 0, hubs = definition.bases.Count(b => state.OwnerOf(b.id) != null && SupplyChain.IsHub(state, b));
            // (IsHub says yes for each fleet's own base, on either side.)
            foreach (SideDefinition side in definition.sides)
                foreach (FleetDefinition fleet in definition.FleetsOf(side.id))
                    Assert.True(SupplyChain.HubOf(state, side.id, fleet) is BaseDefinition hub && SupplyChain.IsHub(state, hub), $"{id} {side.id} {fleet.name}");
            foreach (SideDefinition side in definition.sides)
            {
                var hulls = state.TaskForces.Where(t => t.SideId == side.id && t.Convoy == null).SelectMany(t => t.Ships).Select(s => s.UnitIni).Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();
                var entries = definition.catalogue.Where(e => e.side == side.id && !e.aircraft && !e.ground).Select(e => e.unit).Distinct().ToList();
                var noEntry = hulls.Where(u => catalog.Ship(u).Loadouts.Count >= 2 && !entries.Contains(u) && refits.ClassRefits(u, catalog.Ship(u))).ToList();
                var offered = new List<string>();
                foreach (string unit in hulls.Union(entries).OrderBy(u => u, StringComparer.Ordinal))
                {
                    ShipSpec spec = catalog.Ship(unit);
                    CatalogueEntry entry = refits.EntryOf(side.id, unit);
                    if (entry == null || !refits.ClassRefits(unit, spec))
                        continue;
                    var group = new TaskForce { SideId = side.id };
                    var offers = refits.OffersFor(group, new Hull { UnitIni = unit });
                    if (offers.Count > 0)
                        offered.Add($"{unit} ({string.Join("/", offers.Select(o => $"{o.Title} t{o.Tier} {o.Points}p {o.Days}d"))})");
                }
                Console.WriteLine($"    {id} {side.id} (fleets {fleets}, hubs {hubs}): offered: {string.Join("; ", offered)}");
                Console.WriteLine($"    {id} {side.id}: no catalogue entry: {string.Join(", ", noEntry)}");
                Assert.True(!offered.Any(o => o.StartsWith("usn_ao_t2", StringComparison.Ordinal) || o.StartsWith("wp_ssgn_charlie2", StringComparison.Ordinal)), string.Join("; ", offered));
                Assert.True(!hulls.Contains("usn_ao_t2") || !refits.ClassRefits("usn_ao_t2", catalog.Ship("usn_ao_t2")), "the T2 oiler");
            }
        }
    }

    // ((1.0.3, B3: in Red 1985 only some ships could be refitted, patrol craft in 1972 but not in 1985, a bug)
    // Each campaign's classes, both sides (its forces and its catalogue), as the refit rule takes them: a catalogue entry or a stand-in
    // (EntryOf), and a refit by a second loadout of other weapons (ClassRefits without pools: the snapshot has none) or only through the pools
    // the game's files give in game (StoreLayout.Pools: a non-gun launcher or magazine whose weapons are worth NoValue a round to the game).
    // Printed for the report; asserted on every machine: every armed class a side fields stands in for a catalogue entry, and each torpedo boat
    // of the campaigns (the report's) has an entry and torpedo tubes, what its pool is made of in game. Only where the game's cache of round
    // values (ammo_prices.csv, this machine's LocalLow) is there: the pool-only classes whose every launcher weapon is below NoValue named apart
    // (no refit in game at all), and the torpedo boats' torpedoes asserted worth NoValue or more; without it that part is skipped, said so.
    // (B3: the report was the 1.0.1 build's, fixed by ddf32a44's stand-ins in 1.0.2; the classes
    // still without a refit left as they are.)
    public static void RefittableByClassInEachCampaign()
    {
        var torpedoBoats = new HashSet<string> { "wp_pt_shershen", "wp_pt_turya", "wp_pt_stenka", "wp_pt_wisla" };
        int boatsSeen = 0;
        string cache = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Triassic Games", "Sea Power", "cache", "ammo_prices.csv");
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        if (System.IO.File.Exists(cache))
            foreach (string line in System.IO.File.ReadLines(cache).Skip(1))
            {
                string[] cells = line.Split(',');
                if (cells.Length > 2 && double.TryParse(cells[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                    values[cells[0].Trim('"')] = v;
            }
        foreach (var (id, year) in new[] { ("east_asia_1985", 1985), ("pacific_1985_red_tide", 1985), ("atlantic_1972_hold_the_gap", 1972), ("atlantic_1972_red_storm_rising", 1972) })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(id));
            SnapshotCatalog catalog = SnapshotCatalog.Load(year);
            CampaignState state = StateFactory.Create(definition, catalog);
            var refits = new Refits(state, catalog, new Shipyards(state, catalog));
            foreach (SideDefinition side in definition.sides)
            {
                var units = state.TaskForces.Where(t => t.SideId == side.id && t.Convoy == null).SelectMany(t => t.Ships).Select(s => s.UnitIni)
                    .Union(definition.catalogue.Where(e => e.side == side.id && !e.aircraft && !e.ground).Select(e => e.unit)).Distinct().OrderBy(u => u, StringComparer.Ordinal).ToList();
                var byLoadout = new List<string>();
                var poolsOnly = new List<string>();
                var none = new List<string>();
                foreach (string unit in units)
                {
                    ShipSpec spec = catalog.Ship(unit);
                    if (spec == null || spec.Unarmed || spec.HasRole("RAS") || Replenishment.Carrier(definition, unit))
                        continue;
                    Assert.True(refits.EntryOf(side.id, unit) != null, $"{id} {side.id} {unit}: an entry or a stand-in");
                    if (refits.ClassRefits(unit, spec))
                    {
                        byLoadout.Add(unit);
                        continue;
                    }
                    // (Its launchers' weapons, guns and decoys aside: what a pool would be made of in game.)
                    var weapons = (spec.Facts?.Launchers != null && spec.Facts.Launchers.TryGetValue(spec.DefaultLoadout ?? "Default", out List<LauncherFact> l) ? l : new List<LauncherFact>())
                        .Where(f => !StoreLayout.IsMount(f.Type) && f.Type != "Noisemaker" && f.Type != "Decoy").SelectMany(f => f.Ammo).Distinct().ToList();
                    if (torpedoBoats.Contains(unit))
                    {
                        boatsSeen++;
                        List<string> torpedoes = weapons.Where(w => catalog.AmmoCategory(w) == AmmoCategory.Torpedo).ToList();
                        Assert.True(torpedoes.Count > 0, $"{id} {unit}: torpedo tubes, its pool in game ({string.Join(", ", weapons)})");
                        if (values.Count > 0)
                            Assert.True(torpedoes.All(w => values.TryGetValue(w, out double v) && v >= StoreLayout.NoValue), $"{id} {unit}: its torpedoes worth a pool");
                    }
                    string Worth(string w) => values.TryGetValue(w, out double v) ? $"{w} {v:0.###}" : $"{w} ?";
                    bool worthless = values.Count > 0 && weapons.All(w => values.TryGetValue(w, out double v) && v < StoreLayout.NoValue);
                    (worthless ? none : poolsOnly).Add($"{unit} [{string.Join(", ", weapons.Select(Worth))}]");
                }
                Console.WriteLine($"    {id} {side.id}: by a loadout ({byLoadout.Count}): {string.Join(", ", byLoadout)}");
                Console.WriteLine($"    {id} {side.id}: pools only, in game ({poolsOnly.Count}): {string.Join("; ", poolsOnly)}");
                Console.WriteLine(values.Count > 0 ? $"    {id} {side.id}: no pool in game, no refit ({none.Count}): {string.Join("; ", none)}"
                                                   : $"    {id} {side.id}: (no ammo_prices.csv on this machine: the classes without a pool are among the pool-only ones above)");
            }
        }
        Assert.True(boatsSeen > 0, "the campaigns' torpedo boats were looked at");
    }

    // --- Price and time ----------------------------------------------------------------------------------------------

    // ((Custom weapons, CS-rules R6) The 10 % of her price is gone: the value of the fit going in less hers, whatever her price; other launchers half the build time.)
    public static void PriceAndTimeRoundLikeTheRules()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(Offer(sim, group, ship, "Late").Points == 240 - 150 && Offer(sim, group, ship, "LandAttack").Points == 170 - 150, "by their worth (prices as the game's, P7: the loadout's price, the test Knox's 150 + 90 or + 20)");
        Assert.True(Offer(sim, group, ship, "Late").Hours == sim.Refits.DaysOf(sim.Refits.EntryOf("blue", Knox)) * 24, "other launchers: half the build time");
        foreach (var (scale, days) in new[] { (5, 0.5), (6, 1.0), (8, 1.0), (9, 1.5), (11, 1.5), (12, 2.0), (14, 2.0), (15, 2.5), (17, 2.5), (18, 3.0), (20, 3.0) })
            Assert.True(sim.Refits.DaysOf(new CatalogueEntry { unit = Knox, side = "blue", days = scale }) == days, $"{scale} on the old scale: {sim.Refits.DaysOf(new CatalogueEntry { unit = Knox, side = "blue", days = scale })}, wanted {days}");
    }

    // Paid at the order, the hours set, the old loadout and magazines untouched.
    public static void AnOrderPaysAndChangesNothingAboardYet()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        int price = Offer(sim, group, ship, "LandAttack").Points;
        double days = Offer(sim, group, ship, "LandAttack").Days;
        var before = new Dictionary<string, int>(ship.Ammo);
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "ordered");
        Assert.True(sim.State.PointsOf("blue") == 1000 - price && ship.RefitTo == "LandAttack" && ship.RefitHoursLeft == days * 24 && ship.RefitPaid == price && ship.RefitOrdered == sim.State.Now,
                    $"{sim.State.PointsOf("blue")} {ship.RefitTo} {ship.RefitHoursLeft}");
        Assert.True(ship.Loadout == null && ship.Ammo.SequenceEqual(before), "the old loadout and magazines stand");
    }

    // --- What stops it ------------------------------------------------------------------------------------------------

    public static void EachRefusalWithItsWords()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        RefitOffer offer = Offer(sim, group, ship, "LandAttack");
        string Why() => sim.Refits.Refused(yokosuka, group, ship, offer);
        Assert.True(Why() == null, Why());
        ship.Damage = 0.115;
        Assert.True(Why() == "Repair first: 12 % damaged", Why());
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == "Repair first: 12 % damaged" && ship.RefitTo == null && sim.State.PointsOf("blue") == 1000, "refused, nothing paid");
        ship.Damage = 0;
        group.InPortSince = sim.State.Now.AddMinutes(-80);
        Assert.True(Why() == "In port 1 h 20 m: 40 min more", Why());
        group.InPortSince = sim.State.Now.AddMinutes(-40);
        Assert.True(Why() == "In port 40 m: 1 h 20 min more", Why());
        group.InPortSince = sim.State.Now.AddHours(-2);
        Assert.True(Why() == null, "2 h exactly: berthed");
        StrikeDock(sim, "yokosuka", 18);
        Assert.True(Why() == "Fleet base has no dry dock now: struck, back in 18 h", Why());
        sim.State.LandSiteEffects.Clear();
        sim.State.Points["blue"] = offer.Points - 37;
        Assert.True(Why() == "37 points short", Why());
        sim.State.Points["blue"] = 1000;
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "ordered");
        Assert.True(sim.Refits.ShipRefused(group, ship) == "Already in refit", sim.Refits.ShipRefused(group, ship));
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "Late") != null && ship.RefitTo == "LandAttack", "not twice");
        Assert.True(sim.Refits.Order(yokosuka, group, new Hull { Name = "Stranger", UnitIni = Knox }, "Late") != null, "only a ship in port here");
    }

    // Only at a fleet base: IsHub answers for each side, a plain port refuses; a loadout not among the offers is refused.
    public static void OnlyAtAFleetBase()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        foreach (var (id, hub) in new[] { ("yokosuka", true), ("guam", true), ("darwin", true), ("pearl_harbor", true), ("sasebo", false), ("vladivostok", true), ("cam_ranh", true) })
            Assert.True(SupplyChain.IsHub(state, B(sim, id)) == hub, $"{id}: {SupplyChain.IsHub(state, B(sim, id))}");
        var (group, ship) = InPort(sim, port: "sasebo");
        BaseDefinition sasebo = B(sim, "sasebo");
        Assert.True(sim.Refits.Refused(sasebo, group, ship, Offer(sim, group, ship, "LandAttack")) == "Sasebo is not a fleet base now", sim.Refits.Refused(sasebo, group, ship, Offer(sim, group, ship, "LandAttack")));
        Assert.True(sim.Refits.Order(sasebo, group, ship, "LandAttack") != null && ship.RefitTo == null, "refused");
        var (g2, s2) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), g2, s2, "NoSuchThing") != null && s2.RefitTo == null, "a name not among the offers");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), g2, s2, "Default") != null && s2.RefitTo == null, "nor the one fitted");
    }

    // A fleet base that stops being one mid-refit: the work goes on; only a new order needs the fleet base.
    public static void AFleetBaseMovedLetsTheWorkGoOn()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        double left = ship.RefitHoursLeft;
        Assert.True(sim.SetFleetBase("7th_fleet_north", "kure") == null && !SupplyChain.IsHub(sim.State, B(sim, "yokosuka")), "(based at Kure now)");
        var (g2, s2) = InPort(sim, name: "USS Other", group: "TF 70.4");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), g2, s2, "LandAttack") != null, "no new order");
        Hours(sim, 1);
        Assert.True(ship.RefitHoursLeft == left - 1, "the work goes on");
        Assert.True(sim.Refits.Cancel(B(sim, "yokosuka"), group, ship) == null && ship.RefitTo == null, "and it can still be cancelled");
    }

    // --- Career -----------------------------------------------------------------------------------------------------

    private static CommandNode Post(CampaignSim sim, CommandLevel level, string fleet = "7th_fleet_north")
    {
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        CommandNode node = level == CommandLevel.Theatre ? tree.Root : level == CommandLevel.Fleet ? tree.FleetNode(fleet) : tree.SectorsOf(tree.FleetNode(fleet)).First();
        tree.PlayerNodeId = node.Id;
        return node;
    }

    public static void CareerGatesAtEachLevel()
    {
        CampaignSim sim = World(career: true);
        var (group, ship) = InPort(sim);
        var (pearlG, pearlS) = InPort(sim, port: "pearl_harbor", name: "USS Pearl", group: "TF 30.1");
        BaseDefinition yokosuka = B(sim, "yokosuka"), pearl = B(sim, "pearl_harbor");
        // (The Shipyard's rank, in Career the career's.)
        sim.State.CareerProgress = new CareerState { Rank = 5 };
        // The theatre post: any fleet base.
        Post(sim, CommandLevel.Theatre);
        Assert.True(sim.Refits.Closed(yokosuka).Line == null && sim.Refits.Closed(pearl).Line == null, "the theatre: any");
        // A fleet post: its own fleet's base.
        Post(sim, CommandLevel.Fleet);
        Assert.True(Career.CommandsBase(sim.State, "yokosuka") && !Career.CommandsBase(sim.State, "pearl_harbor"), "(7th Fleet North's post)");
        Assert.True(sim.Refits.Closed(yokosuka).Line == null, sim.Refits.Closed(yokosuka).Line);
        string other = sim.Refits.Closed(pearl).Line;
        Assert.True(other == "This is 3rd Fleet's base. You order refits at Yokosuka, the base of your fleet.", other);
        Assert.True(sim.Refits.Order(pearl, pearlG, pearlS, "LandAttack") == other && pearlS.RefitTo == null, "refused");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "its own: ordered");
        Assert.True(sim.Refits.Cancel(yokosuka, group, ship) == null, "and cancelled");
        // ((1.0.3, C2: the refit rank lowered to commodore) A sector post (Rear Admiral) and a task group's (Commodore):
        // his fleet's base open, another fleet's closed as for a fleet post.
        CommandNode sector = Post(sim, CommandLevel.Sector);
        Assert.True(sim.Refits.Closed(yokosuka).Line == null, $"a sector post: {sim.Refits.Closed(yokosuka).Line}");
        Assert.True(sim.Refits.Closed(pearl).Line == other, $"a sector post elsewhere: {sim.Refits.Closed(pearl).Line}");
        var (second, _) = InPort(sim, name: "USS Second", group: "TF 70.9");
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        tree.Move(tree.NodeOf(group.Id), sector);
        tree.Move(tree.NodeOf(second.Id), sector);
        Assert.True(tree.FormTaskGroup(sim.State, new[] { group.Id, second.Id }, "TG 70.1", out CommandNode taskGroup) == null, "a task group formed");
        tree.PlayerNodeId = taskGroup.Id;
        Assert.True(sim.Refits.Closed(yokosuka).Line == null && sim.Refits.Closed(pearl).Line == other, $"a task group's post: {sim.Refits.Closed(yokosuka).Line} / {sim.Refits.Closed(pearl).Line}");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null && sim.Refits.Cancel(yokosuka, group, ship) == null, "his group: ordered and cancelled");
        // A Captain's post: read-only, the fleet's commander named.
        tree.PlayerNodeId = tree.NodeOf(group.Id).Id;
        Commanders.Sync(sim.State);
        var (line, sub) = sim.Refits.Closed(yokosuka);
        Assert.True(line == "Refits are ordered by the fleet commander." && sub.EndsWith("You see which ships could be refitted and what is in hand.", StringComparison.Ordinal), $"{line} / {sub}");
        CommandNode north = sim.State.Command.FleetNode("7th_fleet_north");
        Assert.True(Commanders.PersonOf(sim.State, north) == null || sub.StartsWith($"{Commanders.Title(sim.State, Commanders.PersonOf(sim.State, north))} commands 7th Fleet North.", StringComparison.Ordinal), sub);
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == line && ship.RefitTo == null, "no order");
        // Theatre Commander: any fleet base of ours.
        sim.State.Mode = CampaignMode.TheatreCommander;
        Assert.True(sim.Refits.Closed(pearl).Line == null, "Theatre Commander");
    }

    // A base no longer ours is closed.
    public static void ABaseThatIsNotOursIsClosed()
    {
        CampaignSim sim = World();
        BaseDefinition vladivostok = B(sim, "vladivostok");
        Assert.True(sim.Refits.Closed(vladivostok).Line == "Vladivostok is no longer ours.", sim.Refits.Closed(vladivostok).Line);
    }

    // --- It can't sail --------------------------------------------------------------------------------------------------

    public static void ItsGroupCantSailAndSplittingItOffIsTheWay()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        var other = new Hull { Id = sim.State.NextShipId(), UnitIni = "usn_dd_oneloadout", Name = "USS Gary" };
        Logistics.Fill(other, sim.Catalog.Ship(other.UnitIni));
        group.Ships.Add(other);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        string left = Refits.Left(ship.RefitHoursLeft);
        string refused = sim.Orders.Sortie(group);
        Assert.True(refused == $"USS Stump is in refit for {left}: TF 70.3 can't sail. Split it off on this tab, or cancel the refit on the Refits tab." && !group.AtSea, refused);
        Assert.True(sim.Orders.SortieWhenCalm(group) == refused && !group.SailWhenCalm, "no order left waiting");
        Assert.True(Refits.GroupNote(group) == "USS Stump is in refit: the group waits, or split it off.", Refits.GroupNote(group));
        // Split off: the rest sail; a new group of only refitting ships can't.
        TaskForce split = sim.Orders.FormTaskForce(new[] { (group, 0) }, "Refit group");
        Assert.True(split != null && split.Ships.Single() == ship && ship.RefitTo == "LandAttack", "moved, still in refit");
        Assert.True(sim.Orders.Sortie(split) != null && !split.AtSea, "alone it can't sail");
        Assert.True(sim.Orders.Sortie(group) == null && group.AtSea, "the rest can");
        // Moved to a group that came in lately: the work is not held by its berth.
        double before = ship.RefitHoursLeft;
        split.InPortSince = sim.State.Now;
        Hours(sim, 1);
        Assert.True(ship.RefitHoursLeft == before - 1, "counted");
        // Two in refit.
        var (g2, s2) = InPort(sim, name: "USS One", group: "TF 2");
        var s3 = new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = "USS Two" };
        Logistics.Fill(s3, sim.Catalog.Ship(Knox));
        g2.Ships.Add(s3);
        foreach (Hull h in new[] { s2, s3 })
            Assert.True(sim.Refits.Order(B(sim, "yokosuka"), g2, h, "Late") == null, h.Name);
        Assert.True(sim.Orders.Sortie(g2).Contains("USS One and 1 more are in refit") && Refits.GroupNote(g2) == "2 of its ships are in refit: the group waits, or split them off.", sim.Orders.Sortie(g2));
    }

    public static void TheForcedSortieStillGoes()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        Assert.True(sim.Orders.Sortie(group, force: true) == null && group.AtSea, "forced: it goes");
        double left = ship.RefitHoursLeft;
        Hours(sim, 1);
        Assert.True(ship.RefitTo == "LandAttack" && ship.RefitHoursLeft == left && ship.Loadout == null, "(at sea it waits; the port falling is what ends it, BaseFell)");
    }

    // --- A landing at the base: it fights --------------------------------------------------------------------------------

    // The base defence world (the tests' fixture: no fleet bases, the refit set by hand) with an enemy landing 40 nm off Sasebo and two Knoxes in refit in a group in port there.
    private static (CampaignSim Sim, TaskForce Landing, TaskForce Group, Hull Ship, Hull Other) ALandingComes()
    {
        CampaignSim sim = BaseDefenceTests.World();
        BaseDefenceTests.Stock(sim, "sasebo", 1);
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        BaseDefenceTests.Out(sim, landing, "sasebo", 40);
        BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true });
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue" && t.PortId == "sasebo");
        Hull Add(string name)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = Knox, Name = name, HomeId = "sasebo", RefitTo = "LandAttack", RefitPort = "sasebo", RefitHoursLeft = 20, RefitOrdered = sim.State.Now, RefitPaid = 30 };
            Logistics.Fill(hull, sim.Catalog.Ship(Knox));
            group.Ships.Add(hull);
            return hull;
        }
        return (sim, landing, group, Add("USS Stump"), Add("USS Elliot"));
    }

    private static Engagement Contact(CampaignSim sim)
    {
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        return sim.State.PendingEngagement;
    }

    // The group goes out to the landing with the ship in refit, its old loadout and magazines aboard; the work waits; it is back in the port, the work goes on and finishes.
    public static void ALandingBringsTheGroupOutAndTheWorkWaits()
    {
        var (sim, landing, group, ship, _) = ALandingComes();
        Assert.True(sim.Orders.Sortie(group) != null && !group.AtSea, "(no sortie of its own)");
        var aboard = new Dictionary<string, int>(ship.Ammo);
        Engagement engagement = Contact(sim);
        Assert.True(engagement?.Landing?.Approach == true && group.AtSea && engagement.Landing.Sortied.Contains(group.Id) && engagement.Contacts.Contains(group), "the group sortied into the contact");
        Assert.True(ship.RefitTo == "LandAttack" && ship.Loadout == null && ship.Ammo.SequenceEqual(aboard), "the ship with it, on its old loadout and magazines");
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { group } });
        Assert.True(plan.Units.Any(u => u.Hull == ship), "in the battle");
        double left = ship.RefitHoursLeft;
        Hours(sim, 3);
        Assert.True(ship.RefitHoursLeft == left && ship.RefitTo != null, "the contact waiting: the work waits");
        TestWorld.Pass(sim);
        Assert.True(group.DestinationPortId == "sasebo" && ship.RefitTo != null, "sent back in");
        Hours(sim, 2);
        Assert.True(ship.RefitHoursLeft == left && ship.RefitTo != null, "sailing back: it waits");
        sim.State.TaskForces.Remove(landing);
        for (int step = 0; step < 300 && group.AtSea; step++)
        {
            sim.Advance(sim.State.Now.AddMinutes(5));
            TestWorld.Pass(sim);
        }
        Assert.True(!group.AtSea && group.PortId == "sasebo" && ship.RefitTo == "LandAttack", $"back in port ({group.PortId})");
        left = ship.RefitHoursLeft;
        Hours(sim, 2);
        Assert.True(ship.RefitHoursLeft == left - 2, $"the work goes on ({ship.RefitHoursLeft} of {left})");
        Assert.True(sim.Orders.Sortie(group) != null, "it holds the group again");
        ship.RefitHoursLeft = 1;
        Hours(sim, 1);
        Assert.True(ship.RefitTo == null && ship.Loadout == "LandAttack", "and finishes");
    }

    // Standing off the port while the landing is about: it waits for as long as that takes; the base falling then ends it, said as sailed.
    public static void StandingOffThePortItWaits()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        Assert.True(sim.Orders.Sortie(group, forBattle: true) == null && group.AtSea, "(out for a landing)");
        sim.State.Defending[group.Id] = new BaseDefence { BaseId = "yokosuka", LandingId = 1 };
        double left = ship.RefitHoursLeft;
        Hours(sim, 6);
        Assert.True(ship.RefitHoursLeft == left && ship.RefitTo != null, "standing off: it waits");
        int paid = ship.RefitPaid, points = sim.State.PointsOf("blue");
        sim.Invasions.Capture(B(sim, "yokosuka"), "red", new List<GroundUnit>());
        Assert.True(ship.RefitTo == null && sim.State.PointsOf("blue") == points
                    && Told(sim, $"Yokosuka fell: USS Stump's refit is lost, {paid} points gone. The rounds held for her are lost with it. It sailed with its old weapons.").Count == 1, "the base falls: over");
    }

    // At sea it waits, on any business; in another port: lost, told, the points gone, its old loadout aboard; no refund to be had there first.
    public static void InAnotherPortTheRefitIsLost()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        int paid = ship.RefitPaid, points = sim.State.PointsOf("blue");
        double left = ship.RefitHoursLeft;
        Assert.True(sim.Orders.Sortie(group, forBattle: true) == null, "(out)");
        Hours(sim, 5);
        Assert.True(ship.RefitTo == "LandAttack" && ship.RefitHoursLeft == left && Told(sim, "refit is lost").Count == 0, "at sea on other business: it waits");
        group.PortId = "kure";
        group.InPortSince = sim.State.Now;
        Assert.True(sim.Refits.Cancel(B(sim, "kure"), group, ship) != null && sim.State.PointsOf("blue") == points, "no cancel there, ahead of the hour");
        Hours(sim, 1);
        Assert.True(ship.RefitTo == null && ship.Loadout == null && sim.State.PointsOf("blue") == points, "put in elsewhere: over, no points back");
        Assert.True(Told(sim, $"USS Stump's refit is lost: it put in at Kure, not Yokosuka. {paid} points gone. Its old weapons are still aboard.").Count == 1, string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(3)));
    }

    // Nothing a group does at sea loses it: orders, a split, a merge into another; the ship paused all through; back in its port the work goes on; the same ship docking elsewhere then loses it.
    public static void OrdersSplitsAndMergesAtSeaKeepItWaiting()
    {
        CampaignSim sim = World();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        var (group, ship) = InPort(sim);
        var mate = new Hull { Id = sim.State.NextShipId(), UnitIni = "usn_dd_oneloadout", Name = "USS Gary" };
        Logistics.Fill(mate, sim.Catalog.Ship(mate.UnitIni));
        group.Ships.Add(mate);
        var (other, _) = InPort(sim, unit: "usn_dd_oneloadout", name: "USS Other", group: "TF 2");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        int paid = ship.RefitPaid, points = sim.State.PointsOf("blue");
        double left = ship.RefitHoursLeft;
        Assert.True(sim.Orders.Sortie(group, forBattle: true) == null && sim.Orders.Sortie(other) == null, "(both out)");
        void StillWaiting(string when)
        {
            Hours(sim, 1);
            Assert.True(ship.RefitTo == "LandAttack" && ship.RefitHoursLeft == left && Told(sim, "refit is lost").Count == 0, when);
        }
        GeoPoint away = GeoPoint.Offset(group.Position, 120, 60);
        Assert.True(sim.Orders.SetCourse(group, away, append: false) == null && group.DestinationPortId == null, "(a course of its own)");
        StillWaiting("re-ordered at sea");
        var (split, refused) = sim.Orders.SplitAtSea(group, new[] { group.Ships.IndexOf(ship) }, "Split");
        Assert.True(split != null && split.Ships.Single() == ship, $"(split: {refused})");
        StillWaiting("split at sea");
        split.Position = other.Position;
        Assert.True(sim.Orders.MergeAll(split, other) == null && other.Ships.Contains(ship) && !sim.State.TaskForces.Contains(split), "(merged)");
        StillWaiting("merged at sea");
        // Sailed back, the work goes on in the group it is in now.
        void Sail(TaskForce t, string port)
        {
            Assert.True(sim.Orders.SetCourse(t, sim.State.Position(B(sim, port)), append: false) == null, $"(course for {port})");
            for (int step = 0; step < 400 && t.AtSea; step++)
            {
                sim.Advance(sim.State.Now.AddMinutes(5));
                TestWorld.Pass(sim);
            }
            Assert.True(!t.AtSea && t.PortId == port, $"(in {port}: {t.PortId})");
        }
        Sail(other, "yokosuka");
        Assert.True(ship.RefitTo == "LandAttack", "back: still in hand");
        left = ship.RefitHoursLeft;
        Hours(sim, 2);
        Assert.True(ship.RefitHoursLeft == left - 2, $"the work goes on ({ship.RefitHoursLeft} of {left})");
        // Out again and in at another port.
        Assert.True(sim.Orders.Sortie(other, forBattle: true) == null, "(out again)");
        Sail(other, "kure");
        Hours(sim, 1);
        Assert.True(ship.RefitTo == null && ship.Loadout == null && sim.State.PointsOf("blue") == points, "docked elsewhere: lost");
        Assert.True(Told(sim, $"USS Stump's refit is lost: it put in at Kure, not Yokosuka. {paid} points gone").Count == 1, string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(3)));
    }

    // The sea too rough for a group's patrol craft still keeps it in, landing or no landing.
    public static void TheWeatherStillHoldsABattlesSortie()
    {
        var catalog = new Edited(new FixedCatalog(), (unit, spec) => { if (unit.Contains("_ptg_")) spec.DisplacementT = 300; });
        CampaignSim sim = World(catalog);
        var (group, _) = InPort(sim, unit: "jmsdf_ptg_test");
        sim.Weather.Sample = (p, utc) => new WeatherSample { SeaState = 8 };
        string rough = sim.Weather.SortieRefused(group);
        Assert.True(rough != null && sim.Orders.Sortie(group, forBattle: true) == rough && !group.AtSea, rough ?? "(the sea lets it out: a patrol craft expected)");
    }

    // A delegated group of ours: not ready, whatever it waits for, its commander leaves it in port; nothing said again and again.
    public static void AnAiTaskWaitsAndDoesNotSpam()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        var context = new AiContext { State = sim.State, Orders = sim.Orders, Air = sim.Air, Logistics = sim.Logistics, Catalog = sim.Catalog };
        Assert.True(AiTask.ReadyToSail(context, group), "(ready before)");
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        Assert.True(!AiTask.ReadyToSail(context, group), "not ready");
        group.InPortSince = sim.State.Now.AddDays(-30);
        Assert.True(!AiTask.ReadyToSail(context, group), "not even long waited");
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        tree.Set(tree.NodeOf(group.Id), Automation.Automatic);
        var task = new CommandSortieTask { MoverId = group.Id };
        task.Execute(context);
        Assert.True(!group.AtSea, "a sortie task can't take it out");
        int messages = sim.State.Messages.Count(m => m.Text.Contains(group.Name));
        for (int i = 0; i < 6; i++)
        {
            sim.Advance(sim.State.Now.AddMinutes(30));
            TestWorld.Pass(sim);
        }
        Assert.True(!group.AtSea && ship.RefitTo != null, "its commander leaves it in port");
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains(group.Name)) <= messages + 2, $"no spam ({sim.State.Messages.Count(m => m.Text.Contains(group.Name))} from {messages})");
    }

    // --- The work -----------------------------------------------------------------------------------------------------

    public static void TheWorkCountsDownAndAStruckDockStopsIt()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        double left = ship.RefitHoursLeft;
        sim.Logistics.Update();
        Hours(sim, 3);
        Assert.True(ship.RefitHoursLeft == left - 3, $"{ship.RefitHoursLeft} of {left}");
        StrikeDock(sim, "yokosuka", 10);
        Hours(sim, 5);
        Assert.True(ship.RefitHoursLeft == left - 3, "stands still");
        Assert.True(Told(sim, "USS Stump's refit stopped: Yokosuka's dry dock was struck. It goes on when the dock is back.").Count == 1, "told once");
        Hours(sim, 3);
        Assert.True(Told(sim, "refit stopped").Count == 1, "not again");
        Assert.True(sim.Refits.StoppedLine(group) != null && sim.Refits.StoppedLine(group).StartsWith("Work stopped: dry dock struck, back in", StringComparison.Ordinal), sim.Refits.StoppedLine(group));
        Hours(sim, 5);
        Assert.True(ship.RefitHoursLeft < left - 3 && sim.Refits.StoppedLine(group) == null, "goes on");
        StrikeDock(sim, "yokosuka", 4);
        Hours(sim, 1);
        Assert.True(Told(sim, "refit stopped").Count == 2, "a new strike: told again");
    }

    // The refit run to its end, the port's hourly replenishing held off meanwhile (the old loadout refills in port as ever): what the refit itself does.
    private static void Finish(CampaignSim sim, TaskForce group, Hull ship, string loadout)
    {
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, loadout) == null, "ordered");
        sim.Logistics.Update();
        DateTime berthed = group.InPortSince;
        group.InPortSince = sim.State.Now.AddDays(1000);
        Hours(sim, (int)ship.RefitHoursLeft);
        group.InPortSince = berthed;
        Assert.True(ship.RefitTo == null, $"(done: {ship.RefitTo} {ship.RefitHoursLeft})");
    }

    // Done: removed keys gone, what comes off in the port's stock by class, ((Custom weapons, CS-rules R6) the rounds held at the order aboard, the rest missing
    // by the usual rearm), the name a literal, told.
    public static void DoneTheMagazinesAreConverted()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        ship.Ammo["ssm"] = 3;
        ship.Ammo["sam"] = 20;
        BaseStock stock = sim.State.StockOf("yokosuka");
        int ssmStock = stock.AmmoOf("AntiShip"), samStock = stock.AmmoOf("SurfaceToAir"), laStock = stock.AmmoOf("LandAttack");
        Finish(sim, group, ship, "LandAttack");
        Assert.True(ship.Loadout == "LandAttack", ship.Loadout);
        Assert.True(!ship.Ammo.ContainsKey("ssm"), "the removed key is gone");
        Assert.True(ship.Ammo.TryGetValue("tlam", out int tlam) && tlam == 8 && stock.AmmoOf("LandAttack") == laStock - 8, "the 8 held at the order aboard");
        Assert.True(ship.Ammo["sam"] == 20 && ship.Ammo["shell"] == 600, "what is in both stays aboard");
        Assert.True(stock.AmmoOf("AntiShip") == ssmStock + 3 && stock.AmmoOf("SurfaceToAir") == samStock, "its 3 anti-ship missiles back in stock, nothing else");
        Assert.True(Told(sim, "USS Stump's refit to Land Attack is finished at Yokosuka: 20 rounds to load.").Count == 1, string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(3)));
        Assert.True(Logistics.FullLoad(sim.Catalog.Ship(Knox), ship).ContainsKey("tlam") && !sim.Logistics.IsFull(ship), "its full load is the new one");
    }

    // Load kept down to the new count, the excess in stock, the sum of rounds never higher than before; ((Custom weapons, CS-rules R6) going up, only the rounds
    // held at the order come aboard: a part-spent magazine stays as short as it was.)
    public static void ARefitDownKeepsTheRestAndUpAddsTheHeldRounds()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        ship.Loadout = "Late";
        Logistics.Fill(ship, sim.Catalog.Ship(Knox));
        Assert.True(ship.Ammo["sam"] == 80 && ship.Ammo["ssm"] == 16, "(a full Late)");
        BaseStock stock = sim.State.StockOf("yokosuka");
        int sam = stock.AmmoOf("SurfaceToAir"), ssm = stock.AmmoOf("AntiShip");
        int total = ship.Ammo.Values.Sum();
        Finish(sim, group, ship, "Default");
        Assert.True(ship.Loadout == "Default" && ship.Ammo["sam"] == 40 && ship.Ammo["ssm"] == 8 && ship.Ammo.Values.Sum() <= total, "down to the new count; Default a literal");
        Assert.True(stock.AmmoOf("SurfaceToAir") == sam + 40 && stock.AmmoOf("AntiShip") == ssm + 8, "the rest in the stock");
        Assert.True(Told(sim, "is finished at Yokosuka.").Count == 1, "nothing to load");
        // A part-spent magazine: the 40 sam and 8 ssm held at the order come aboard, the 35 she was short stay to load.
        var (g2, s2) = InPort(sim, name: "USS Spent", group: "TF 2");
        s2.Ammo["sam"] = 5;
        Finish(sim, g2, s2, "Late");
        Assert.True(s2.Ammo["sam"] == 45 && s2.Ammo["ssm"] == 16 && s2.Ammo["shell"] == 600, $"the held rounds aboard: {s2.Ammo["sam"]}");
    }

    // ((Custom weapons, CS-rules R6) The new weapons come aboard as held; what she was short of before loads by the usual replenishing, 6 an hour.)
    public static void TheRestLoadsAtTheUsualRate()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        ship.Ammo["sam"] = 28;
        Finish(sim, group, ship, "LandAttack");
        Assert.True(ship.Ammo["tlam"] == 8 && ship.Ammo["sam"] == 28, "(the held tlam aboard, the sam as short as before)");
        int stock = sim.State.StockOf("yokosuka").AmmoOf("SurfaceToAir");
        Hours(sim, 1);
        Assert.True(ship.Ammo["sam"] == 34 && sim.State.StockOf("yokosuka").AmmoOf("SurfaceToAir") == stock - 6, $"{ship.Ammo["sam"]}");
        Hours(sim, 1);
        Assert.True(ship.Ammo["sam"] == 40 && sim.Logistics.IsFull(ship), $"{ship.Ammo["sam"]}");
    }

    // ((Custom weapons, CS-rules R6) A port short of the rounds to add says so and refuses the order; what comes off doesn't count towards what goes on (it goes
    // back at the end).)
    public static void APortShortOfANewWeaponRefuses()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        BaseStock stock = sim.State.StockOf("yokosuka");
        stock.Clear();
        stock.Add("LandAttack", 5);
        RefitPreview preview = sim.Refits.Preview(yokosuka, group, ship, Offer(sim, group, ship, "LandAttack"));
        Assert.True(preview.Short == "Yokosuka holds 5 of 8 land-attack missiles." && preview.ToLoad == 8, preview.Short);
        Assert.True(preview.Line == $"Other launchers: half her build time, {Refits.Left(Offer(sim, group, ship, "LandAttack").Hours)}.", preview.Line);
        Assert.True(preview.Changes.Select(c => $"{c.Name} {c.Count} {c.Delta}").SequenceEqual(new[] { "ssm 0 -8", "tlam 8 8" }), string.Join("; ", preview.Changes.Select(c => $"{c.Name} {c.Count} {c.Delta}")));
        Assert.True(sim.Refits.Refused(yokosuka, group, ship, Offer(sim, group, ship, "LandAttack")) == "Yokosuka holds 5 of 8 land-attack missiles", "refused");
        stock.Add("LandAttack", 42);
        preview = sim.Refits.Preview(yokosuka, group, ship, Offer(sim, group, ship, "LandAttack"));
        Assert.True(preview.Short == "" && preview.Line.EndsWith("Yokosuka holds 47 land-attack missiles.", StringComparison.Ordinal), preview.Line);
        Assert.True(sim.Refits.Refused(yokosuka, group, ship, Offer(sim, group, ship, "LandAttack")) == null, "allowed");
    }

    // The port's targets follow, so that supply brings what the new fit wants.
    public static void SupplyWantsTheNewWeapons()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim, port: "yokosuka");
        BaseStock target = sim.State.TargetOf("yokosuka");
        int landAttack = target.AmmoOf("LandAttack"), antiShip = target.AmmoOf("AntiShip");
        Finish(sim, group, ship, "LandAttack");
        Assert.True(target.AmmoOf("LandAttack") == landAttack + 8 * Logistics.HomeLoads, $"{target.AmmoOf("LandAttack")} from {landAttack}");
        Assert.True(target.AmmoOf("AntiShip") == Math.Max(0, antiShip - 8 * Logistics.HomeLoads), "its old ones no longer held for it");
        // Refitted away from home: the port wants a load, at least.
        var (g2, s2) = InPort(sim, name: "USS Away", group: "TF 2");
        s2.HomeId = "pearl_harbor";
        target.Ammo.Remove("LandAttack");
        BaseStock home = sim.State.TargetOf("pearl_harbor");
        int atHome = home.AmmoOf("LandAttack");
        Finish(sim, g2, s2, "LandAttack");
        Assert.True(target.AmmoOf("LandAttack") == 8 && home.AmmoOf("LandAttack") == atHome + 8 * Logistics.HomeLoads, $"here {target.AmmoOf("LandAttack")}, at home {home.AmmoOf("LandAttack")}");
    }

    // --- Cancel ------------------------------------------------------------------------------------------------------

    public static void CancelInAndOutOfTwentyFourHours()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "Late") == null, "ordered");
        int paid = ship.RefitPaid;
        sim.State.Now = sim.State.Now.AddHours(23);
        Assert.True(sim.Refits.Refundable(ship) && Math.Abs(sim.Refits.RefundHoursLeft(ship) - 1) < 1e-6, "still");
        Assert.True(sim.Refits.Cancel(yokosuka, group, ship) == null && sim.State.PointsOf("blue") == 1000 && ship.RefitTo == null && ship.Loadout == null && ship.RefitPaid == 0, "full refund");
        Assert.True(sim.Orders.Sortie(group) == null, "free to sail");

        CampaignSim late = World();
        var (g2, s2) = InPort(late);
        Assert.True(late.Refits.Order(B(late, "yokosuka"), g2, s2, "Late") == null, "ordered");
        s2.RefitOrdered = late.State.Now.AddHours(-24);
        Assert.True(!late.Refits.Refundable(s2) && late.Refits.RefundHoursLeft(s2) == 0, "past 24 h");
        Assert.True(late.Refits.Cancel(B(late, "yokosuka"), g2, s2) == null && late.State.PointsOf("blue") == 1000 - paid && s2.RefitTo == null, "abandoned, points gone");
        Assert.True(late.Refits.Cancel(B(late, "yokosuka"), g2, s2) != null, "nothing to cancel now");
    }

    // --- The base falls -----------------------------------------------------------------------------------------------

    public static void TheBaseFallsAndTheRefitIsLost()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        int points = sim.State.PointsOf("blue"), paid = ship.RefitPaid;
        sim.Invasions.Capture(B(sim, "yokosuka"), "red", new List<GroundUnit>());
        Assert.True(ship.RefitTo == null && ship.Loadout == null && sim.State.PointsOf("blue") == points, "ended, points gone");
        Assert.True(Told(sim, $"Yokosuka fell: USS Stump's refit is lost, {paid} points gone. The rounds held for her are lost with it. It sailed with its old weapons.").Count == 1, string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(4)));
        Assert.True(group.AtSea, "it left by the forced sortie");
    }

    public static void AFrontTakingTheBaseEndsItToo()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "ordered");
        sim.Invasions.Capture(yokosuka, "red", new List<GroundUnit>(), new Invasions.FrontFall { Place = new List<BaseDefinition> { yokosuka }, FrontName = "test" });
        Assert.True(Told(sim, "Yokosuka fell: USS Stump's refit is lost").Count == 1 && Told(sim, "It sailed with its old weapons").Count == 0, "lost in port: no sailing said");
        Assert.True(!sim.State.TaskForces.Contains(group), "(caught in port)");
    }

    // A ship sunk in a battle at its base simply ends it, by the battle's own losses: the hull gone, no word of its refit, no points back; the other ship of its group works on.
    public static void ASunkShipEndsIt()
    {
        var (sim, landing, group, ship, other) = ALandingComes();
        Engagement engagement = Contact(sim);
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { group } });
        var sunk = new HashSet<string>(plan.Units.Where(u => u.Hull == ship).Select(u => u.Tag));
        Assert.True(sunk.Count == 1, "(its unit in the battle)");
        int points = sim.State.PointsOf("blue"), messages = sim.State.Messages.Count;
        sim.Battles.Apply(plan, sunk, 1);
        Assert.True(!sim.State.TaskForces.SelectMany(t => t.Ships).Contains(ship), "sunk: gone from the state");
        Assert.True(group.Ships.Contains(other) && other.RefitTo == "LandAttack", "the other still in refit");
        sim.State.TaskForces.Remove(landing);
        Hours(sim, 100);
        Assert.True(sim.State.Messages.Skip(messages).All(m => !m.Text.Contains("USS Stump's refit")), string.Join(" | ", sim.State.Messages.Skip(messages).Where(m => m.Text.Contains("USS Stump")).Select(m => m.Text)));
        Assert.True(sim.State.PointsOf("blue") == points, $"no points back ({sim.State.PointsOf("blue")} from {points})");
    }

    // --- The save -----------------------------------------------------------------------------------------------------

    public static void TheNewFieldsSaveAndLoad()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        Assert.True(sim.Refits.Order(B(sim, "yokosuka"), group, ship, "LandAttack") == null, "ordered");
        ship.RefitDockTold = true;
        ship.RefitHoursLeft = 13;
        Assert.True(CampaignSave.FormatVersion == 6, $"(6 since rework P1) format {CampaignSave.FormatVersion}");
        string saved = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Refit", CampaignTime = sim.State.Now });
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Hull back = loaded.TaskForces.First(t => t.Id == group.Id).Ships.Single();
        Assert.True(ship.RefitGeneration == 1 && back.RefitGeneration == ship.RefitGeneration, "saved job generation");
        Assert.True(back.RefitTo == "LandAttack" && back.RefitPort == "yokosuka" && back.RefitHoursLeft == 13 && back.RefitOrdered == ship.RefitOrdered && back.RefitPaid == ship.RefitPaid && back.RefitDockTold && back.Loadout == null, "read back");
    }

    private static CampaignState Saved(CampaignSim sim, Func<string, string> edit = null)
    {
        string json = CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Refit", CampaignTime = sim.State.Now });
        CampaignState loaded = CampaignSave.Read(edit == null ? json : edit(json), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        return loaded;
    }

    // Saved and loaded inside the 24 hours: the refund is still right, and only once.
    public static void CancelAfterASaveAndLoadRefundsOnce()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == null, "ordered");
        int paid = ship.RefitPaid;
        sim.State.Now = sim.State.Now.AddHours(23);
        CampaignState loaded = Saved(sim);
        var back = new CampaignSim(loaded, NavOf(sim.State.Definition, "east_asia_1985"), sim.Catalog);
        TaskForce g = loaded.TaskForces.First(t => t.Id == group.Id);
        Hull s = g.Ships.Single();
        Assert.True(back.Refits.Refundable(s) && loaded.PointsOf("blue") == 1000 - paid, "still in its 24 hours");
        Assert.True(back.Refits.Cancel(loaded.Definition.Base("yokosuka"), g, s) == null && loaded.PointsOf("blue") == 1000 && s.RefitTo == null, "refunded");
        Assert.True(back.Refits.Cancel(loaded.Definition.Base("yokosuka"), g, s) != null && loaded.PointsOf("blue") == 1000, "once");
        // Past them on the save's own clock: none.
        sim.State.Now = sim.State.Now.AddHours(2);
        CampaignState late = Saved(sim);
        var lateSim = new CampaignSim(late, NavOf(sim.State.Definition, "east_asia_1985"), sim.Catalog);
        TaskForce g2 = late.TaskForces.First(t => t.Id == group.Id);
        Assert.True(lateSim.Refits.Cancel(late.Definition.Base("yokosuka"), g2, g2.Ships.Single()) == null && late.PointsOf("blue") == 1000 - paid, "abandoned after a load: no points");
    }

    // A save from before refits, none of the new fields in it: it loads, every ship with none in hand, and the hours go by.
    public static void AnOlderSaveWithoutTheFields()
    {
        CampaignSim sim = World();
        var (group, ship) = InPort(sim);
        CampaignState loaded = Saved(sim, json =>
        {
            Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(json);
            int cut = 0;
            foreach (Newtonsoft.Json.Linq.JObject hull in root.SelectTokens("$..Ships[*]").OfType<Newtonsoft.Json.Linq.JObject>())
                foreach (string field in new[] { "RefitTo", "RefitPort", "RefitHoursLeft", "RefitOrdered", "RefitPaid", "RefitDockTold", "RefitGeneration" })
                    cut += hull.Remove(field) ? 1 : 0;
            Assert.True(cut >= 6, $"(the fields taken out: {cut})");
            return root.ToString();
        });
        var back = new CampaignSim(loaded, NavOf(sim.State.Definition, "east_asia_1985"), sim.Catalog);
        Assert.True(loaded.TaskForces.SelectMany(t => t.Ships).All(h => h.RefitGeneration == 0), "legacy generation");
        Assert.True(loaded.TaskForces.SelectMany(t => t.Ships).All(h => h.RefitTo == null && h.RefitPort == null && h.RefitHoursLeft == 0 && h.RefitPaid == 0 && !h.RefitDockTold), "none in hand");
        back.State.Now = back.State.Now.AddHours(3);
        back.Logistics.Update();
        TaskForce g = loaded.TaskForces.First(t => t.Id == group.Id);
        Assert.True(g.Ships.Single().Loadout == ship.Loadout && back.Orders.Sortie(g) == null, "and it sails");
    }

    // In Career the base being his doesn't make every group at it his: refused with whose it is, an order and a cancel alike.
    public static void AGroupOutsideTheCareerPostIsLeftAlone()
    {
        CampaignSim sim = World(career: true);
        sim.State.CareerProgress = new CareerState { Rank = 5 };
        var (group, ship) = InPort(sim);
        BaseDefinition yokosuka = B(sim, "yokosuka");
        Post(sim, CommandLevel.Fleet);
        CommandTree tree = sim.State.Command;
        tree.NodeOf(group.Id).ParentId = tree.FleetNode("3rd_fleet").Id;
        Assert.True(sim.Refits.Closed(yokosuka).Line == null && !Career.Commands(sim.State, group), "(his base, not his group)");
        string outside = Career.OutsideText(sim.State, group);
        Assert.True(outside != null && outside.StartsWith("Outside your command: TF 70.3", StringComparison.Ordinal), outside);
        Assert.True(sim.Refits.Refused(yokosuka, group, ship, Offer(sim, group, ship, "LandAttack")) == Refits.OutsideShort, "greyed, the short reason");
        Assert.True(sim.Refits.Order(yokosuka, group, ship, "LandAttack") == Refits.OutsideShort && ship.RefitTo == null && sim.State.PointsOf("blue") == 1000, "no order");
        ship.RefitTo = "LandAttack";
        ship.RefitPort = "yokosuka";
        ship.RefitPaid = 30;
        ship.RefitHoursLeft = 12;
        ship.RefitOrdered = sim.State.Now;
        Assert.True(sim.Refits.Cancel(yokosuka, group, ship) == outside && ship.RefitTo == "LandAttack" && sim.State.PointsOf("blue") == 1000, "no cancel");
    }
}
