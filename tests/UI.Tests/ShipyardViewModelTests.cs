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

// ((Rework Q1.7, the rule for every Q item) The real Shipyard window's view model over the real East Asia 1985 campaign (the
// game's unit data, its 1985 snapshot), in Theatre Commander (a Captain: most classes locked) and in Career (a Vice Admiral: the last two tiers
// locked; a Rear Admiral: the side's commanders buy, his order refused with the reason). Orders on the books (a ship building, aircraft
// arriving); opened, refreshed tick after tick while the campaign runs; every tab, the nation switch, Unlocked only, every sort both ways,
// select, a loadout, a count, a port, a squadron, ORDER and Cancel pressed through their commands; inputs changed with the clock held (the points,
// an order placed and cancelled, a class unlocked, a requisition arriving) and the texts follow; the arrivals on a new clock minute only; idle
// ticks rebuild nothing and allocate nothing; closed while the campaign runs on, reopened; no exception and nothing logged (Noesis's own log
// too). The window parsed and laid out by the game's Noesis on every tab at its real bounds (1100 x 560, 1824 x 900); every binding of its XAML a
// public member of its model.
internal static class ShipyardViewModelTests
{
    internal sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public readonly List<string> Opened = new List<string>();
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;
        // ((1.0.5 fix, a game not in English) The code as the game SHOWS it in another language (Russian: "РКР" for a cruiser's "CG"); none:
        // the English one, as the snapshot has it.
        public Func<string, string> Shown;

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            Lookups++;
            // (The game's unit file for a ship or an aircraft: the snapshot has a ship's hull code, an aircraft's none.)
            try
            {
                string code = _catalog.Ship(unitIni).TypeAbbr;
                return (Shown == null ? code : Shown(code), "", _catalog.DisplayName(unitIni) ?? unitIni);
            }
            catch (KeyNotFoundException)
            {
                return ("", "", _catalog.DisplayName(unitIni) ?? unitIni);
            }
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null || StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => StableHash.Of(unitIni) % 7 != 0;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    internal static CampaignSim NewSim(bool career = false, int rank = 0)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.CareerProgress.Rank = rank;
        }
        sim.State.Points[sim.State.PlayerSideId] = 4000;
        return sim;
    }

    internal static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    internal static void Ticks(ProcurementViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    internal static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    internal static void Idle(ProcurementViewModel model, Pictures pictures, string when)
    {
        int builds = model.Builds, lookups = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups, $"{when}: idle ticks looked up {pictures.Lookups - lookups} pictures");
    }

    internal static List<ShipyardRow> Rows(ProcurementViewModel model) => model.Groups.SelectMany(g => g.Rows).ToList();

    // The tab's classes by hand: the side's catalogue, ships without lift, aircraft, ships with lift.
    internal static List<CatalogueEntry> TabOf(CampaignSim sim, int tab) =>
        sim.State.Definition.catalogue.Where(e => e.side == sim.State.PlayerSideId && !e.ground
                                                  && (tab == 1 ? e.aircraft : !e.aircraft && (tab == 2) == (sim.Invasions.LiftOf(new Hull { UnitIni = e.unit }) > 0))).ToList();

    internal static List<BuildOrder> Open(CampaignSim sim) =>
        sim.State.BuildOrders.Where(o => o.SideId == sim.State.PlayerSideId && !sim.Shipyards.IsReady(o)).ToList();

    internal static void Choose(ProcurementViewModel model, int tab)
    {
        model.Tabs.Items[tab].Command.Execute(null);
        Assert.True(model.Tabs.Items[tab].On, $"(tab {tab} chosen)");
    }

    internal static void Select(ProcurementViewModel model, ShipyardRow row)
    {
        row.SelectCommand.Execute(null);
        Assert.True(model.Selected == row.Entry && row.Selected && Rows(model).Count(r => r.Selected) == 1, $"{row.Name} selected");
    }

    // ---- Theatre Commander: a Captain ----

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        Shipyards yards = sim.Shipyards;
        Run(sim, 30);
        // Orders on the books: a ship building, aircraft arriving soonest.
        CatalogueEntry ship = TabOf(sim, 0).Where(yards.Unlocked).OrderBy(e => yards.OrderCostOf(e)).First();
        CatalogueEntry plane = TabOf(sim, 1).Where(yards.Unlocked).OrderBy(e => yards.CostOf(e)).First();
        Assert.True(yards.Order(ship) == null && yards.Order(plane, aircraft: 2) == null, "(two orders on the books)");
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 3);

        // --- Opened: the header, the tabs ---------------------------------------------------------------------------------------------------
        PanelHeader header = model.Header;
        Assert.True(header.Title == "Shipyard" && header.Context == "New ships and aircraft · paid when ordered, they join where JOIN AT says", $"the header: {header.Context}");
        Assert.True(header[0].Key == "AFTER THIS ORDER" && header[1].Key == "ON ORDER" && header[2].Key == "CLASSES" && header[3].Key == "" && header[4].Key == "",
                    $"the boxes: {string.Join(", ", header.Kpis.Select(k => k.Key))}");
        for (int t = 0; t < 3; t++)
            Assert.True(model.Tabs.Items[t].Count == $"{TabOf(sim, t).Count}" && TabOf(sim, t).Count > 0, $"tab {t}: {model.Tabs.Items[t].Count} classes");
        CatalogueEntry selected = model.Selected;
        Assert.True(selected != null && yards.Unlocked(selected) && TabOf(sim, 0).Contains(selected), $"a class selected: {selected?.unit}");
        int cost = yards.OrderCostOf(selected, yards.BestLoadout(selected), 1), points = state.PointsOf(us);
        Assert.True(header[0].Value == $"{points - cost:N0} pts" && header[0].Sub == $"of {points:N0}" && !header[0].Warn, $"AFTER THIS ORDER: {header[0].Value} {header[0].Sub}");
        List<BuildOrder> open = Open(sim);
        BuildOrder next = open.Where(o => o.Due != null).OrderBy(o => o.Due).First();
        Assert.True(header[1].Value == $"{open.Count}" && header[1].Sub == $"next: {yards.Describe(next)} {ShipyardList.In(ShipyardList.MinutesTo(state.Now, next.Due.Value))}",
                    $"ON ORDER: {header[1].Value} {header[1].Sub}");
        Assert.True(header[2].Value == $"{TabOf(sim, 0).Count(yards.Unlocked)} of {TabOf(sim, 0).Count}" && header[2].Sub == "unlocked", $"CLASSES: {header[2].Value}");

        // --- The catalogue: by type, unlocked first, a Captain's locks -----------------------------------------------------------------------
        List<ShipyardRow> rows = Rows(model);
        Assert.True(rows.Select(r => r.Entry).OrderBy(e => e.unit).SequenceEqual(TabOf(sim, 0).OrderBy(e => e.unit)), $"every ship class a row ({rows.Count})");
        Assert.True(model.Groups.Select(g => UnitCategories.OrderOf(g.Title)).SequenceEqual(model.Groups.Select(g => UnitCategories.OrderOf(g.Title)).OrderBy(i => i)), "the types in order");
        foreach (ShipyardGroup group in model.Groups)
        {
            List<bool> unlocked = group.Rows.Select(r => yards.Unlocked(r.Entry)).ToList();
            Assert.True(unlocked.SequenceEqual(unlocked.OrderByDescending(u => u)), $"{group.Title}: unlocked first");
            List<string> names = group.Rows.Where(r => yards.Unlocked(r.Entry)).Select(r => r.Name).ToList();
            Assert.True(names.SequenceEqual(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)), $"{group.Title}: by class");
            // ((1.0.1 package 5, item 17: all units show even if the player cannot buy them yet) None unlocked: "none
            // unlocked · <rank or renown> opens the first".)
            Assert.True(group.Summary.StartsWith($"{group.Classes} class") && group.Unlocked == unlocked.Count(u => u)
                        && (group.Unlocked > 0 ? group.Summary.Contains($"{group.Unlocked} unlocked") : group.Summary.Contains("none unlocked · ") && group.Summary.Contains(" opens the first")),
                        $"{group.Title}: {group.Summary}");
            Assert.True(group.Expanded == group.Unlocked > 0, $"{group.Title}: open with a class unlocked");
        }
        ShipyardRow locked = rows.First(r => !yards.Unlocked(r.Entry));
        // (Theatre Commander: the tier's renown, no rank name.)
        string gate = $"{yards.UnlockedAt(locked.Entry).renown:N0} renown";
        Assert.True(locked.Lock == $" · {gate}" && locked.Opacity < 1 && locked.Tip == $"Unlocked at {gate}" && !locked.Tip.Contains(yards.UnlockedAt(locked.Entry).name),
                    $"a locked row: {locked.Name}{locked.Lock} ({locked.Tip})");
        ShipyardRow limited = rows.First(r => r.Entry.Limit != null);
        Assert.True(limited.Service == $"{ClassLimits.InService(state, sim.Catalog, limited.Entry)} / {limited.Entry.Limit}", $"in service: {limited.Service}");
        Assert.True(rows.Where(r => r.Entry.Limit == null).All(r => r.Service == ""), "no limit, no figure");
        ShipyardRow first = rows.First(r => r.Entry == ship);
        Assert.True(first.Cost == $"{yards.OrderCostOf(ship):N0}" && first.Days == ShipyardList.Days(yards.DaysOf(ship)) && first.Flag != null, $"a row's figures: {first.Cost} {first.Days}");
        Assert.True(rows.All(r => r.Profile != null || !string.IsNullOrEmpty(r.Placeholder)), "a picture or its type's letters");
        // The detail: data honesty (the game's tonnage and speed, no crew), the lines, ORDER.
        ShipSpec spec = sim.Catalog.Ship(selected.unit);
        Assert.True(model.DetailName == yards.NameOf(selected) && model.DetailCost == $"{cost:N0} pts" && model.DetailType.Contains($"{spec.DisplacementT:N0} t")
                    && model.DetailType.Contains($"{sim.Catalog.ShipSpeedKnots(selected.unit):0} kn"), $"the detail: {model.DetailName} {model.DetailType}");
        Assert.True(model.DetailLines.Any(l => l.Label == "BUILD" && l.Value.StartsWith(TimeText.Days(yards.DaysOf(selected)))) && !model.DetailLines.Any(l => l.Label == "CREW")
                    && model.DetailLines.Any(l => l.Label == "RATINGS"), $"the lines: {string.Join(", ", model.DetailLines.Select(l => l.Label))}");
        Assert.True(model.CanOrder && model.OrderText == $"ORDER · {cost:N0} pts", $"ORDER: {model.OrderText}");
        Idle(model, pictures, "opened");

        // --- Every sort, both ways (the heads' tags) ----------------------------------------------------------------------------------------
        foreach (var (command, tag, key) in new (System.Windows.Input.ICommand, Func<string>, Func<CatalogueEntry, double>)[]
                 {
                     (model.CostSortCommand, () => model.CostTag, e => yards.OrderCostOf(e)),
                     (model.BuildSortCommand, () => model.BuildTag, e => yards.DaysOf(e)),
                     (model.ServiceSortCommand, () => model.ServiceTag, e => e.Limit != null ? ClassLimits.InService(state, sim.Catalog, e) : -1),
                 })
        {
            command.Execute(null);
            Assert.True(tag() == "up" && model.ClassTag == "", "sorted up");
            foreach (ShipyardGroup group in model.Groups)
            {
                List<double> keys = group.Rows.Where(r => yards.Unlocked(r.Entry)).Select(r => key(r.Entry)).ToList();
                Assert.True(keys.SequenceEqual(keys.OrderBy(k => k)), $"{group.Title}: sorted up ({string.Join(" ", keys)})");
            }
            command.Execute(null);
            Assert.True(tag() == "down", "sorted down");
            foreach (ShipyardGroup group in model.Groups)
            {
                List<double> keys = group.Rows.Where(r => yards.Unlocked(r.Entry)).Select(r => key(r.Entry)).ToList();
                Assert.True(keys.SequenceEqual(keys.OrderByDescending(k => k)), $"{group.Title}: sorted down ({string.Join(" ", keys)})");
            }
            Idle(model, pictures, "sorted");
        }
        model.ClassSortCommand.Execute(null);
        Assert.True(model.ClassTag == "up" && model.CostTag == "", "by class again");
        Assert.True(model.Selected == selected, "the selection kept through the sorts");

        // --- The nation switch, Unlocked only ---------------------------------------------------------------------------------------------
        Assert.True(model.Nations.Count >= 3 && model.Nations[0].Name == "All" && model.Nations[0].On && model.NationsVisibility == Visibility.Visible,
                    $"the nations: {string.Join(", ", model.Nations.Select(n => n.Name))}");
        for (int i = 1; i < model.Nations.Count; i++)
        {
            model.Nations[i].Command.Execute(null);
            List<ShipyardRow> theirs = Rows(model);
            Assert.True(model.Nations[i].On && !model.Nations[0].On && theirs.Count > 0 && theirs.Select(r => r.Entry.nation).Distinct().Count() == 1
                        && CareerRecord.NationName(theirs[0].Entry.nation) == model.Nations[i].Name
                        && theirs.Count == TabOf(sim, 0).Count(e => e.nation == theirs[0].Entry.nation), $"{model.Nations[i].Name}: {theirs.Count} rows");
            Assert.True(model.Selected != null && model.Selected.nation == theirs[0].Entry.nation, $"{model.Nations[i].Name}: a class of theirs selected");
            Idle(model, pictures, model.Nations[i].Name);
        }
        model.Nations[0].Command.Execute(null);
        Assert.True(Rows(model).Count == TabOf(sim, 0).Count, "All again");
        model.UnlockedOnly = true;
        Assert.True(Rows(model).Count == TabOf(sim, 0).Count(yards.Unlocked) && Rows(model).All(r => r.Lock == ""), "unlocked only");
        Idle(model, pictures, "unlocked only");
        model.UnlockedOnly = false;
        Assert.True(Rows(model).Count == TabOf(sim, 0).Count, "every class again");

        // --- A type closed and opened ----------------------------------------------------------------------------------------------------------
        ShipyardGroup holding = model.Groups.First(g => g.Rows.Any(r => r.Selected));
        holding.ToggleCommand.Execute(null);
        holding = model.Groups.First(g => g.Title == holding.Title);
        Assert.True(!holding.Expanded && holding.RowsVisibility == Visibility.Collapsed && holding.Summary.Contains($"selected: {yards.NameOf(model.Selected)}"), $"closed: {holding.Summary}");
        holding.ToggleCommand.Execute(null);
        holding = model.Groups.First(g => g.Title == holding.Title);
        Assert.True(holding.Expanded && !holding.Summary.Contains("selected"), "open again");

        // --- A locked class: LOCKED, said why --------------------------------------------------------------------------------------------------
        Select(model, Rows(model).First(r => r.Entry == locked.Entry));
        Assert.True(!model.CanOrder && model.OrderText == "LOCKED" && model.DetailLines.Any(l => l.Label == "LOCKED" && l.Warn && l.Value == $"unlocked at {yards.UnlockedAt(locked.Entry).renown:N0} renown"),
                    $"locked: {model.OrderText}");
        Assert.True(header[0].Value == $"{state.PointsOf(us) - yards.OrderCostOf(locked.Entry, yards.BestLoadout(locked.Entry), 1):N0} pts", "AFTER THIS ORDER follows the selection");

        // --- A ship with loadouts: one chosen, ORDER, Cancel -----------------------------------------------------------------------------------
        // ((Custom weapons)On the Ships tab the loadouts are the Fit row's segments, the loadout rows gone.)
        ShipyardRow withLoadouts = Rows(model).First(r => yards.Unlocked(r.Entry) && sim.Catalog.Ship(r.Entry.unit).Loadouts.Count(l => yards.LoadoutUnlocked(r.Entry, l.Name)) >= 2);
        Select(model, withLoadouts);
        Assert.True(model.FitVisibility == Visibility.Visible && model.FitChoices.Count(l => l.On) == 1 && model.LoadoutsVisibility == Visibility.Collapsed, "its fits");
        // ((The Refits tab) The fits' names as the Refits tab writes them: "Anti Ship", "Late (1986)".)
        Assert.True(model.FitChoices.Select(f => f.Name).SequenceEqual(sim.Catalog.Ship(withLoadouts.Entry.unit).Loadouts.Select(Refits.TitleOf)), string.Join(", ", model.FitChoices.Select(f => f.Name)));
        Assert.True(Refits.TitleOf(new ShipLoadout { Name = "AntiShip" }) == "Anti Ship" && Refits.TitleOf(new ShipLoadout { Name = "LandAttack", Year = 1986 }) == "Land Attack (1986)", "split names");
        FitChoice other = model.FitChoices.First(l => l.Unlocked && !l.On);
        string otherName = other.Name;
        other.Command.Execute(null);
        Assert.True(model.FitChoices.Single(l => l.On).Name == otherName, $"fit chosen: {otherName}");
        if (model.ReferenceVisibility == Visibility.Visible)
        {
            model.ReferenceCommand.Execute(null);
            Assert.True(pictures.Opened.Last() == withLoadouts.Entry.unit, "the unit reference opened");
        }
        int before = state.PointsOf(us), orders = Open(sim).Count, rowsBefore = model.Building.Count;
        int price = int.Parse(model.DetailCost.Replace(" pts", "").Replace(",", ""));
        Assert.True(model.OrderText == $"ORDER · {price:N0} pts" && header[0].Value == $"{before - price:N0} pts", $"the order's price: {model.OrderText}");
        model.OrderCommand.Execute(null);
        Assert.True(state.PointsOf(us) == before - price && Open(sim).Count == orders + 1 && model.Building.Count == rowsBefore + 1 && model.Message.StartsWith("Ordered: "),
                    $"ordered: {model.Message}");
        Assert.True(header[1].Value == $"{orders + 1}" && header[0].Sub == $"of {state.PointsOf(us):N0}", $"the header follows: {header[1].Value}, {header[0].Sub}");
        BuildOrder placed = state.BuildOrders.Last();
        BuildRow placedRow = model.Building.Single(r => r.OrderId == placed.Id);
        Assert.True(placedRow.CancelVisibility == Visibility.Visible && placedRow.Name.StartsWith(yards.Describe(placed)), $"its row: {placedRow.Name} · {placedRow.Status}");
        Idle(model, pictures, "ordered");
        placedRow.CancelCommand.Execute(null);
        Assert.True(state.PointsOf(us) == before && Open(sim).Count == orders && model.Building.All(r => r.OrderId != placed.Id) && model.Message.StartsWith("Cancelled: "),
                    $"cancelled: {model.Message}");
        Idle(model, pictures, "cancelled");

        // --- With the clock held: the points change, a class unlocks ---------------------------------------------------------------------------
        state.Points[us] = state.PointsOf(us) + 137;
        string afterWas = header[0].Value;
        Ticks(model, 1);
        Assert.True(header[0].Value != afterWas && header[0].Sub == $"of {state.PointsOf(us):N0}", $"the points: {afterWas} → {header[0].Value}");
        state.Points[us] = 5;
        Ticks(model, 1);
        Assert.True(header[0].Warn && header[0].Value.StartsWith("−") && !model.CanOrder && model.OrderText.StartsWith("NOT ENOUGH POINTS"), $"short: {header[0].Value} {model.OrderText}");
        state.Points[us] = 4000;
        Ticks(model, 1);
        Assert.True(!header[0].Warn && model.CanOrder, "enough again");
        int unlockedBefore = TabOf(sim, 0).Count(yards.Unlocked);
        state.Ranks[us] = 1;
        Ticks(model, 1);
        Assert.True(TabOf(sim, 0).Count(yards.Unlocked) > unlockedBefore && header[2].Value == $"{TabOf(sim, 0).Count(yards.Unlocked)} of {TabOf(sim, 0).Count}"
                    && Rows(model).Where(r => r.Entry.tier == 1).All(r => r.Lock == "" && r.Opacity == 1f), $"a rank up: {header[2].Value}");
        Idle(model, pictures, "a rank up");

        // --- With the clock held: a ship of a limited class sunk (the ships alone change): its row's IN SERVICE and the detail's follow -------
        bool sunk = false;
        foreach (ShipyardRow row in Rows(model).Where(r => r.Entry.Limit != null).ToList())
        {
            CatalogueEntry entry = row.Entry;
            foreach (TaskForce group in state.TaskForces.Where(g => g.SideId == us && g.Convoy == null).ToList())
            {
                Hull hull = group.Ships.FirstOrDefault(s => ClassLimits.UnitsOf(state.Definition, entry).Contains(s.UnitIni));
                if (hull == null)
                    continue;
                int was = ClassLimits.InService(state, sim.Catalog, entry);
                group.Ships.Remove(hull);
                if (ClassLimits.InService(state, sim.Catalog, entry) == was)
                {
                    group.Ships.Add(hull);
                    continue;
                }
                group.Ships.Add(hull);
                Select(model, Rows(model).Single(r => r.Entry == entry));
                string serviceWas = Rows(model).Single(r => r.Entry == entry).Service, lineWas = model.DetailLines.Single(l => l.Label == "IN SERVICE").Value;
                group.Ships.Remove(hull);
                Ticks(model, 1);
                int now = ClassLimits.InService(state, sim.Catalog, entry);
                string service = Rows(model).Single(r => r.Entry == entry).Service, line = model.DetailLines.Single(l => l.Label == "IN SERVICE").Value;
                Assert.True(service == $"{now} / {entry.Limit}" && service != serviceWas && line != lineWas && line.Contains($"{now} of {entry.Limit}"),
                            $"a {yards.NameOf(entry)} sunk: {serviceWas} → {service}; {lineWas} → {line}");
                sunk = true;
                break;
            }
            if (sunk)
                break;
        }
        Assert.True(sunk, "(a limited class's ship afloat, sunk)");
        Idle(model, pictures, "a ship sunk");

        // --- The arrivals on a new clock minute only (an order within the day, its minutes shown); a requisition arriving --------------------
        BuildOrder soon = Open(sim).Where(o => o.Due != null).OrderBy(o => o.Due).First();
        DateTime due = soon.Due.Value;
        DateTime minute = new DateTime(due.Year, due.Month, due.Day, due.Hour, due.Minute, 0, due.Kind).AddMinutes(-90);
        state.Now = minute.AddSeconds(10);
        Ticks(model, 1);
        int builds = model.Builds;
        BuildRow soonRow = model.Building.Single(r => r.OrderId == soon.Id);
        string status = soonRow.Status;
        Assert.True(status == $"arrives {ShipyardList.In(ShipyardList.MinutesTo(state.Now, due))} · {TimeText.At(due, state.Now)}" && status.Contains(" min"), $"its arrival: {status}");
        state.Now = minute.AddSeconds(50);
        Ticks(model, 3);
        Assert.True(model.Builds == builds && soonRow.Status == status, "within the minute: nothing rebuilt");
        state.Now = minute.AddMinutes(1).AddSeconds(5);
        Ticks(model, 1);
        string expected = $"arrives {ShipyardList.In(ShipyardList.MinutesTo(state.Now, due))} · {TimeText.At(due, state.Now)}";
        Assert.True(model.Building.Single(r => r.OrderId == soon.Id) == soonRow && soonRow.Status == expected && soonRow.Status != status,
                    $"a new minute: the requisition follows ({status} → {soonRow.Status}, expected {expected})");
        BuildOrder arriving = soon;
        int count = Open(sim).Count;
        state.Now = arriving.Due.Value.AddMinutes(1);
        yards.Update();
        Ticks(model, 1);
        Assert.True(!state.BuildOrders.Contains(arriving) && model.Building.All(r => r.OrderId != arriving.Id) && header[1].Value == $"{Open(sim).Count}" && Open(sim).Count < count,
                    $"arrived: {yards.Describe(arriving)}, ON ORDER {header[1].Value}");
        Idle(model, pictures, "arrived");

        // --- The aircraft tab: How many, Join at, Squadron ------------------------------------------------------------------------------------
        Choose(model, 1);
        Assert.True(Rows(model).All(r => r.Entry.aircraft) && Rows(model).Count == TabOf(sim, 1).Count && model.Selected.aircraft, "the aircraft");
        Assert.True(header[2].Value == $"{TabOf(sim, 1).Count(yards.Unlocked)} of {TabOf(sim, 1).Count}", $"CLASSES on the aircraft tab: {header[2].Value}");
        Assert.True(model.CountsVisibility == Visibility.Visible && model.Counts.Select(c => c.Name).SequenceEqual(Shipyards.AircraftCounts.Select(n => $"{n}"))
                    && model.Counts.Single(c => c.On).Name == $"{Shipyards.AircraftPerOrder}", "How many");
        Assert.True(Rows(model).All(r => r.Cost.EndsWith(" each")), "priced each");
        model.Counts.First(c => c.Name == "2").Command.Execute(null);
        Assert.True(model.Counts.Single(c => c.On).Name == "2" && model.DetailName.StartsWith("2 × ") && model.DetailCost == $"{yards.OrderCostOf(model.Selected, null, 2):N0} pts",
                    $"two: {model.DetailName} {model.DetailCost}");
        // A class with ports to pick (and, where its field has several, squadrons).
        foreach (ShipyardRow row in Rows(model).Where(r => yards.Unlocked(r.Entry)))
        {
            Select(model, row);
            if (model.YardChoices.Count >= 2)
                break;
        }
        Assert.True(model.YardChoices.Count >= 2, "(an aircraft class with airfields to pick)");
        // (Each field's room at the end of its row; the (i) says what it means.)
        Assert.True(model.YardChoices.All(c => c.Label.Contains(" · room ") || c.Label.EndsWith(" · no room")) && model.JoinTip.EndsWith(FieldLimits.JoinRuleLine), $"{model.YardChoices[0].Label}; {model.JoinTip}");
        // (The room moves: the rows stay, a pick must not clear the list under the drop-down, and their labels follow in place.)
        {
            List<CountRow> kept = model.YardChoices.ToList();
            List<string> labels = kept.Select(c => c.Label).ToList();
            foreach (BaseDefinition airfield in state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId))
            {
                var extra = new Squadron { Id = state.NextId(), Name = "Extra", SideId = state.PlayerSideId, BaseId = airfield.id };
                extra.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = model.Selected.unit, Status = AirframeStatus.Ready });
                state.Squadrons.Add(extra);
            }
            model.SelectedYardChoice = kept.First(c => c != model.SelectedYardChoice);
            Assert.True(model.YardChoices.SequenceEqual(kept) && !kept.Select(c => c.Label).SequenceEqual(labels), $"kept, relabelled: {kept[0].Label} (was {labels[0]})");
            foreach (Squadron extra in state.Squadrons.Where(s => s.Name == "Extra").ToList())
                state.Squadrons.Remove(extra);
            model.SelectedYardChoice = kept.First(c => c != model.SelectedYardChoice);
            Assert.True(kept.Select(c => c.Label).SequenceEqual(labels), "and back");
        }
        {
            CountRow pick = model.YardChoices.First(c => c != model.SelectedYardChoice);
            string label = pick.Label;
            model.SelectedYardChoice = pick;
            string at = label.Split(new[] { " (", " · " }, StringSplitOptions.None)[0];
            Assert.True(model.SelectedYardChoice.Label == label && model.YardChoicesVisibility == Visibility.Visible
                        && model.DetailLines.Single(l => l.Label == "BUILD").Value.Contains(at), $"joins at {label}: {model.DetailLines.Single(l => l.Label == "BUILD").Value}");
        }
        foreach (ShipyardRow row in Rows(model).Where(r => yards.Unlocked(r.Entry)))
        {
            Select(model, row);
            if (model.SquadronChoices.Count >= 2)
                break;
        }
        if (model.SquadronChoices.Count >= 2)
        {
            SwitchChoice squadron = model.SquadronChoices.First(s => !s.On);
            string name = squadron.Name;
            squadron.Command.Execute(null);
            Assert.True(model.SquadronChoices.Single(s => s.On).Name == name, $"the squadron {name}");
        }
        int aircraftOrders = Open(sim).Count;
        model.OrderCommand.Execute(null);
        Assert.True(Open(sim).Count == aircraftOrders + 1 && model.Message.StartsWith("Ordered: "), $"aircraft ordered: {model.Message}");
        Idle(model, pictures, "aircraft");

        // --- The amphibious tab ---------------------------------------------------------------------------------------------------------------
        Choose(model, 2);
        Assert.True(Rows(model).Count == TabOf(sim, 2).Count && model.Selected != null && model.DetailType.Contains("lift "), $"the assault ships: {model.DetailType}");
        Idle(model, pictures, "amphibious");
        Choose(model, 0);
        Assert.True(Rows(model).Count == TabOf(sim, 0).Count && model.CountsVisibility == Visibility.Collapsed, "ships again");

        // --- Closed while the campaign runs on, reopened --------------------------------------------------------------------------------------
        Run(sim, 120);
        Ticks(model, 2);
        Assert.True(header[1].Value == $"{Open(sim).Count}" && header[0].Sub == $"of {state.PointsOf(us):N0}", "reopened: the header now");
        Idle(model, pictures, "reopened");
        NothingLogged("the window's run");
    }

    // ---- Career: the theatre's post (his shipyard, the last tiers locked); below it he asks (CareerRequestsViewModelTests) ----

    public static void TheRealWindowRunsInCareerMode()
    {
        CampaignSim sim = NewSim(career: true, rank: Career.ShipyardRank);
        CampaignState state = sim.State;
        Shipyards yards = sim.Shipyards;
        state.Command.Sync(state);
        Assert.True(Career.SetPlayerNode(state, state.Command.Root, tell: false) == null, "(the theatre's post)");
        Assert.True(Career.On(state) && Career.ShipyardRefused(state) == null, "(the theatre's post: the shipyard his)");
        Run(sim, 30);
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        List<ShipyardRow> rows = Rows(model);
        List<RankDefinition> ranks = yards.RanksOf(state.PlayerSideId);
        Assert.True(rows.Any(r => r.Entry.tier > Career.ShipyardRank) && rows.Where(r => r.Entry.tier > Career.ShipyardRank).All(r => r.Lock == $" · {ranks[r.Entry.tier].name}")
                    && rows.Where(r => r.Entry.tier <= Career.ShipyardRank).All(r => r.Lock == ""), "his career rank's tiers");
        int points = state.PointsOf(state.PlayerSideId), cost = int.Parse(model.DetailCost.Replace(" pts", "").Replace(",", ""));
        model.OrderCommand.Execute(null);
        Assert.True(state.PointsOf(state.PlayerSideId) == points - cost && model.Message.StartsWith("Ordered: ") && model.Building.Count == 1, $"his order taken: {model.Message}");
        Choose(model, 1);
        Choose(model, 2);
        Choose(model, 0);
        Idle(model, pictures, "career");
        // ((Rework G6) Below the theatre post he asks: CareerRequestsViewModelTests.)
        NothingLogged("the career window's run");
    }

    // ---- (1.0.5 fix) A game not in English ----

    // The game gives a ship's type code in the player's language ("РКР" for a Russian cruiser's "CG"); the catalog keeps the English one for the
    // rules (ShipSpec.TypeAbbr: Game/UnitCatalog.EnglishType). The window sorts its classes by the English code and SHOWS the game's own: the same
    // groups with every class in the same one as in English, the letters of a class with no picture in the player's language.
    public static void MultiplayerShipyardChecksTheDisplayedOrderBookBeforeSpending()
    {
        var sim = NewSim();
        DynamicCampaignMod.Core.Multiplayer.GuestProjection.UseDirectCommand(sim);
        var model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
        Ticks(model, 2);
        var ship = TabOf(sim, 0).Where(sim.Shipyards.Unlocked).OrderBy(e => sim.Shipyards.OrderCostOf(e)).First();
        Select(model, Rows(model).First(r => r.Entry == ship));
        Assert.True(model.CanOrder && sim.Shipyards.Order(ship) == null, "another order arrived before the next refresh");
        int points = sim.State.PointsOf(sim.State.PlayerSideId);
        int count = Open(sim).Count;
        model.OrderCommand.Execute(null);
        Assert.True(model.Message == DynamicCampaignMod.Core.Multiplayer.DecisionGuard.Conflict &&
            sim.State.PointsOf(sim.State.PlayerSideId) == points && Open(sim).Count == count, "review changes before placing another order");
    }

    public static void ARussianGameKeepsTheTypesAndShowsItsOwnCodes()
    {
        CampaignSim sim = NewSim();
        var english = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
        Ticks(english, 2);
        var russian = new ProcurementViewModel(sim, new Pictures(sim.Catalog) { Shown = code => string.IsNullOrEmpty(code) ? code : "Р-" + code });
        Ticks(russian, 2);
        string Grouping(ProcurementViewModel m) => string.Join(" / ", m.Groups.Select(g => g.Title + ": " + string.Join(", ", g.Rows.Select(r => r.Entry.unit).OrderBy(u => u))));
        Assert.True(english.Groups.Count > 2 && Grouping(russian) == Grouping(english), $"the same types, every class in the same one ({russian.Groups.Count} groups)");
        List<ShipyardRow> lettered = Rows(russian).Where(r => r.Profile == null && !string.IsNullOrEmpty(sim.Catalog.Ship(r.Entry.unit).TypeAbbr)).ToList();
        Assert.True(lettered.Count > 0 && lettered.All(r => r.Placeholder == "Р-" + sim.Catalog.Ship(r.Entry.unit).TypeAbbr),
                    $"the letters shown are the game's own ({string.Join(", ", lettered.Take(3).Select(r => r.Placeholder))})");
        NothingLogged("a Russian game's shipyard");
    }

    // ---- The window parsed and laid out ----

    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("ShipyardWindow.xaml"), Read);
        CampaignSim sim = NewSim();
        Shipyards yards = sim.Shipyards;
        Run(sim, 30);
        foreach (CatalogueEntry e in TabOf(sim, 0).Where(yards.Unlocked).Take(3).Concat(TabOf(sim, 1).Where(yards.Unlocked).Take(2)))
            Assert.True(yards.Order(e) == null, $"(ordered {e.unit})");
        var model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            for (int tab = 0; tab < 3; tab++)
            {
                Choose(model, tab);
                Ticks(model, 2);
                // A locked class shown in detail (its LOCKED line), then an unlocked one with the most to show.
                foreach (bool open in new[] { false, true })
                {
                    ShipyardRow row = Rows(model).Where(r => yards.Unlocked(r.Entry) == open).OrderByDescending(r => r.Name.Length).FirstOrDefault();
                    if (row == null)
                        continue;
                    Select(model, row);
                    Layout.Settle(view, root, ref time);
                    string at = $"tab {tab}, {row.Name} at {width} x {height}";
                    Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{at}: the window {root.ActualWidth} x {root.ActualHeight}");
                    Layout.Check(root, at);
                    List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                    Assert.True(scrolls.Count == 2 && scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "ShipyardScroll", "ShipyardSideScroll" })
                                && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)), $"{at}: one scroll a column ({scrolls.Count})");
                    foreach (ScrollViewer scroll in scrolls)
                    {
                        Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                        Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualHeight > 150, $"{at}: {scroll.Name} at {corner.X:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                    }
                    double left = scrolls.Single(s => s.Name == "ShipyardScroll").ActualWidth, right = scrolls.Single(s => s.Name == "ShipyardSideScroll").ActualWidth;
                    Assert.True(left > right && right >= 380 && left + right > width - 80, $"{at}: the columns {left:0} and {right:0}");
                    // The class names inside the list, the heads over their columns, the ORDER button whole and in sand.
                    var texts = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                    ScrollViewer list = scrolls.Single(s => s.Name == "ShipyardScroll");
                    List<TextBlock> names = Layout.Descendants(list).OfType<TextBlock>().Where(t => Layout.Shown(t) && Rows(model).Any(r => r.Name == t.Text)).ToList();
                    Assert.True(names.Count > 0 && names.All(t => t.ActualWidth > 60 && t.TranslatePoint(new Point(t.ActualWidth, 0), root).X < left + 30), $"{at}: the names ({names.Count}; {string.Join(", ", names.Where(t => !(t.ActualWidth > 60 && t.TranslatePoint(new Point(t.ActualWidth, 0), root).X < left + 30)).Take(3).Select(t => $"{t.Text} {t.ActualWidth:0} to {t.TranslatePoint(new Point(t.ActualWidth, 0), root).X:0}"))}; the list {left:0})");
                    Button orderButton = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.OrderCommand);
                    TextBlock order = Layout.Descendants(orderButton).OfType<TextBlock>().Single(t => t.Text == model.OrderText);
                    Assert.True(order.ActualWidth >= order.DesiredSize.Width - 0.5, $"{at}: ORDER whole ({order.Text})");
                    // ((Custom weapons)STANDARD on the Ships tab, COST on the others.)
                    Button cost = Layout.Descendants(root).OfType<Button>().Single(b => Layout.Shown(b) && (b.Content as string) == model.CostHead);
                    TextBlock firstCost = Layout.Descendants(list).OfType<TextBlock>().First(t => Layout.Shown(t) && Rows(model).Any(r => r.Cost == t.Text));
                    double headRight = cost.TranslatePoint(new Point(cost.ActualWidth, 0), root).X, costRight = firstCost.TranslatePoint(new Point(firstCost.ActualWidth, 0), root).X;
                    Assert.True(Math.Abs(headRight - costRight) < 12, $"{at}: COST over its column ({headRight:0} / {costRight:0})");
                    Assert.True(Layout.Descendants(root).OfType<Image>().Count(Layout.Shown) > 4, $"{at}: the pictures and flags");
                }
                // ((1.0.3, B6) A carrier's Air wing table at every width: each type's name whole (wrapped, never cut).)
                if (tab == 0 && Rows(model).FirstOrDefault(r => yards.SellsWing(r.Entry)) is ShipyardRow carrier)
                {
                    Select(model, carrier);
                    Ticks(model, 1);
                    Layout.Settle(view, root, ref time);
                    string at = $"{carrier.Name}'s Air wing at {width} x {height}";
                    Layout.Check(root, at);
                    List<TextBlock> types = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && model.WingRows.Any(w => w.Name == t.Text)).ToList();
                    Assert.True(model.WingVisibility == Visibility.Visible && types.Count >= model.WingRows.Count
                                && types.All(t => t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.Wrap && t.ActualWidth > 40),
                                $"{at}: the types whole ({string.Join(", ", types.Select(t => $"{t.Text} {t.ActualWidth:0}"))})");
                }
            }
            Choose(model, 0);
        }
        NothingLogged("the window laid out");
    }

    // Every {Binding a.b} of the Shipyard window's XAML is a public property of the model it binds to, each element read against its own data
    // context: the window's model at the root, the Shipyard's view model under DataContext="{Binding Body}", each item template against its items'
    // type (the shared SegmentItem and KpiBox too); the shared header against the Shipyard's view model.
    public static void EveryBindingOfTheShipyardWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "ShipyardWindow.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        // ((Custom weapons) The weapons editor's shared templates, Kit/StoresEditor.xaml, put into the window's resources.)
        XElement stores = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StoresEditor.xaml"))).Root;
        var templates = view.Descendants().Concat(styles.Descendants()).Concat(stores.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        var seen = new HashSet<string>();
        Type Window = typeof(UiTestRunner);

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(ProcurementViewModel);
                if (!Regex.IsMatch(window, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StripWindowViewModel)");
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
            seen.Add($"{at.Name}.{path}");
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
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
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName is "ItemsControl.ItemTemplate" or "ComboBox.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                    // (A drop-down's rows named by DisplayMemberPath: a property of its items.)
                    string member = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DisplayMemberPath")?.Value;
                    if (member != null)
                        Resolve(ItemOf(type), member, $"{where}/{path}[].DisplayMemberPath");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName is not ("ItemsControl.ItemTemplate" or "ComboBox.ItemTemplate"))
                    Walk(child, context, where);
        }

        Walk(view, Window, "ShipyardWindow");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(ProcurementViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "SegmentItem", "KpiBox", "TabRow", "StoresEditor", "StoresGroupItem", "StoresRowItem", "StoresFitItem", "StoresRun" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "ShipyardRow.ServiceFull", "ShipyardRow.Lock", "ShipyardGroup.Rows", "BuildRow.DoneWidth", "LoadoutRow.Chosen", "DetailLine.Warn",
                     "CountRow.Label", "SwitchChoice.Name", "ProcurementViewModel.UnlockedOnly", "ProcurementViewModel.ClassTag",
                     "ShipyardRow.Empty", "ShipyardRow.EmptyWidth", "StoresEditor.Groups", "StoresPoolGroup.SelectedAdd", "StoresRow.Rounds", "StoresRow.StepColumn", "StoresAddChoice.Price",
                     "FitChoice.Lock", "StoresWeaponRun.Delta", "PriceLine.Total" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(checkedTemplates.Count >= 8, $"(the item templates read: {checkedTemplates.Count})");
    }
}
