using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// (Ship refits; Custom weapons, CS-rules R6)
// The base screen's Refits tab as the custom refit: at a fleet base only; the list (In port with her weapons' worth, In refit with the work, the line of those not listed); the
// chosen ship's Fit row (a locked fit), Aboard now, the editor with Port holds (good, short, plain); the card of a change that costs, one that pays her, a named fit picked as a
// shortcut, one with other launchers, nothing changed; each refusal under a greyed REFIT; ordering passes the loadout and the fit to Refits.Order and the points move as shown;
// the work in hand with CANCEL and ABANDON both ways; read-only; a class without pools; live as the real state changes, nothing rebuilt on an idle tick. The snapshot has no
// pools: the Spruance ABL is given the Merrill's by hand, and a Late fit three years ahead with other launchers.
internal static class BaseRefitsViewModelTests
{
    private const string Abl = "usn_dd_spruance_abl";
    internal const string Tasm = "usn_rgm-109b", Tlam = "usn_rgm-109c", Harpoon = "usn_rgm-84c", Sparrow = "usn_rim-7m", Asroc = "usn_rur-5", Mk46 = "usn_mk46_mod5_ship";

    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public (string, string, string) TypeOf(string unitIni) => ("DD", "Destroyer", unitIni == Abl ? "Spruance ABL" : unitIni);
        public ImageSource Profile(string unitIni) => StableHash.Of(unitIni) % 2 == 0 ? _image : null;
        public ImageSource Flag(string nation) => _image;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private sealed class Faces : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => file == null ? null : _image;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => path == null ? null : _image;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Profile(string unitIni) => unitIni == null ? null : _image;
        public ImageSource Chart(byte[] rgba, int width, int height) => _image;
        public void Alert(string message) { }
    }

    // ((Custom weapons) The Spruance ABL's weapons as the game's pools: the Mk 143 boxes (8 rounds, Tomahawk TASM and TLAM), the Mk 141 canisters (8 Harpoons), the
    // Mk 29 and Mk 16 magazines (24 cells each); the Mk 46 torpedoes, guns and decoys outside the pools. Default 4 + 4 Tomahawks, Anti Ship 8 TASM, Land Attack 8 TLAM: the same
    // launchers. Late, three years ahead, a Mk 41 magazine of 16 for the Tomahawks: other launchers. Prices a round: 9, 8, 5, 1.2, 0.9.)
    internal static void GivePools(CampaignSim sim)
    {
        ShipSpec spec = sim.Catalog.Ship(Abl);
        Dictionary<string, int> guns = spec.Ammo.Where(a => sim.Catalog.AmmoCategory(a.Key) is AmmoCategory.Gun or AmmoCategory.Countermeasure).ToDictionary(a => a.Key, a => a.Value);
        Dictionary<string, int> Load(params (string, int)[] rounds)
        {
            var load = new Dictionary<string, int>(guns) { [Mk46] = 16, [Harpoon] = 8, [Sparrow] = 24, [Asroc] = 24 };
            foreach (var (w, n) in rounds)
                load[w] = n;
            return load;
        }
        List<StorePool> Pools(StorePool box) => new List<StorePool>
        {
            box,
            new StorePool { Id = "Canisters", Kind = PoolKind.Launcher, System = "Mk 141 Harpoon canisters", Sections = { "WeaponSystem3", "WeaponSystem4" }, Cells = 8, Standard = { (Harpoon, 8) } },
            new StorePool { Id = "Sparrow", Kind = PoolKind.Magazine, System = "Mk 29 Sea Sparrow launcher", Sections = { "WeaponSystem5" }, Cells = 24, Standard = { (Sparrow, 24) } },
            new StorePool { Id = "Asroc", Kind = PoolKind.Magazine, System = "Mk 16 ASROC launcher", Sections = { "WeaponSystem6" }, Cells = 24, Standard = { (Asroc, 24) } },
        };
        StorePool Box(params (string, int)[] standard) =>
            new StorePool { Id = "Box", Kind = PoolKind.Launcher, System = "Mk 143 armoured box launchers", Sections = { "WeaponSystem1", "WeaponSystem2" }, Cells = 8, Standard = standard.ToList(), Allowed = { Tasm, Tlam } };
        spec.DefaultLoadout = "Default";
        spec.Ammo = Load((Tasm, 4), (Tlam, 4));
        spec.Loadouts.Clear();
        spec.Loadouts.Add(new ShipLoadout { Name = "Default", Ammo = Load((Tasm, 4), (Tlam, 4)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "AntiShip", Ammo = Load((Tasm, 8)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "LandAttack", Ammo = Load((Tlam, 8)) });
        spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = sim.State.Definition.start.Year + 3, Ammo = Load((Tasm, 8), (Tlam, 8)) });
        spec.Pools.Clear();
        spec.Pools["Default"] = Pools(Box((Tasm, 4), (Tlam, 4)));
        spec.Pools["AntiShip"] = Pools(Box((Tasm, 8)));
        spec.Pools["LandAttack"] = Pools(Box((Tlam, 8)));
        spec.Pools["Late"] = Pools(new StorePool { Id = "Vls", Kind = PoolKind.Magazine, System = "Mk 41 VLS", Sections = { "WeaponSystem1" }, Cells = 16, Standard = { (Tasm, 8), (Tlam, 8) }, Allowed = { Tasm, Tlam } });
        spec.RoundPrice.Clear();
        spec.LoadoutRoundPrice.Clear();
        spec.RoundPrice[Tasm] = 9;
        spec.RoundPrice[Tlam] = 8;
        spec.RoundPrice[Harpoon] = 5;
        spec.RoundPrice[Sparrow] = 1.2;
        spec.RoundPrice[Asroc] = 0.9;
        Assert.True(Fits.StandardValue(spec, "Default") == 158 && Fits.SameLaunchers(spec, "Default", "AntiShip") && !Fits.SameLaunchers(spec, "Default", "Late"),
                    $"(the pools: {Fits.StandardValue(spec, "Default")})");
    }

    private static CampaignSim NewSim(bool career = false, bool pools = true)
    {
        var catalog = SnapshotCatalog.Load(1985);
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(real.bounds, TestPaths.Heightmap).Carve(real.straits), real.bounds);
        var sim = new CampaignSim(StateFactory.Create(real, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Points[sim.State.PlayerSideId] = 500;
        sim.State.Ranks[sim.State.PlayerSideId] = 3;
        sim.State.TaskForces.RemoveAll(t => t.PortId == "yokosuka");
        // ((Custom weapons, CS-rules R6) The rounds a refit adds must be in the port's stock at the order: Yokosuka holds plenty of each.)
        sim.State.StockOf("yokosuka").Clear();
        foreach (string supply in new[] { "SurfaceToAir", "AntiShip", "LandAttack", "Torpedo", "AntiSubmarine" })
            sim.State.StockOf("yokosuka").Add(supply, 1000);
        if (career)
            sim.State.Mode = CampaignMode.Career;
        if (pools)
            GivePools(sim);
        return sim;
    }

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Definition.Base(id);

    private static (TaskForce Group, Hull Ship) InPort(CampaignSim sim, string port = "yokosuka", string unit = Abl, string name = "USS Merrill", string group = "TF 70.3")
    {
        var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = name, HomeId = port };
        Logistics.Fill(ship, sim.Catalog.Ship(unit));
        var taskForce = new TaskForce { Id = sim.State.NextId(), Name = group, SideId = sim.State.PlayerSideId, Nation = "US", PortId = port, Position = sim.State.Position(B(sim, port)), InPortSince = sim.State.Now.AddHours(-10) };
        taskForce.Ships.Add(ship);
        sim.State.TaskForces.Add(taskForce);
        return (taskForce, ship);
    }

    private static BaseScreenViewModel Open(CampaignSim sim, BaseDefinition b, Func<bool> allowed = null, bool onTab = true)
    {
        var model = new BaseScreenViewModel(sim, b, new Pictures(), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { }, allowed);
        model.Refresh();
        if (onTab)
            model.Tabs.Choose(model.RefitsTab);
        model.Refresh();
        return model;
    }

    private static RefitShipRow Row(BaseRefitsPanel panel, string name) => panel.Groups.SelectMany(g => g.Rows).Single(r => r.Name == name);

    private static StoresRow EditorRow(BaseRefitsPanel panel, string weapon) => panel.Editor.Groups.SelectMany(g => g.Rows).Single(r => r.Weapon == weapon);

    private static FitChoice Fit(BaseRefitsPanel panel, string name) => panel.FitChoices.Single(f => f.Name.StartsWith(name, StringComparison.Ordinal));

    private static string Short(CampaignSim sim, string key) => BaseRefitsPanel.ShortName(sim.Catalog.AmmoName(key));

    // 4 TLAM off, 4 TASM on: the change (4 × 9 − 4 × 8 = 4 points).
    private static void SwapTomahawks(BaseRefitsPanel panel)
    {
        Assert.True(panel.Editor.SetRounds("Box", Tlam, 0) && panel.Editor.SetRounds("Box", Tasm, 8), $"(the swap: {panel.Editor.Status})");
    }

    private static void Press(BaseRefitsPanel panel)
    {
        Assert.True(panel.CardVisibility == Visibility.Visible && panel.CanRefit && panel.RefitWhyVisibility == Visibility.Collapsed && panel.RefitCommand.CanExecute(null), $"REFIT can be pressed ({panel.RefitWhy})");
        panel.RefitCommand.Execute(null);
    }

    // At a fleet base it stands between Defences and Command; elsewhere it isn't in the row; an airfield hasn't one.
    public static void OnlyAtAFleetBaseBetweenDefencesAndCommand()
    {
        CampaignSim sim = NewSim();
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        Assert.True(model.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Fleet", "Air", "Base", "Stocks", "Defences", "Refits", "Command" }), string.Join(",", model.Tabs.Items.Select(t => t.Name)));
        Assert.True(model.RefitsTab.TabVisibility == Visibility.Visible && model.RefitsTab.Visibility == Visibility.Visible && model.DefencesTab.Visibility == Visibility.Collapsed, "it shows");
        BaseScreenViewModel sasebo = Open(sim, B(sim, "sasebo"), onTab: false);
        Assert.True(sasebo.RefitsTab.TabVisibility == Visibility.Collapsed, "a plain port: left out");
        BaseDefinition field = sim.State.Definition.bases.First(x => x.kind == BaseKind.AirBase && sim.State.OwnerOf(x.id) == sim.State.PlayerSideId && sim.State.Definition.ColocatedPort(x) == null);
        BaseScreenViewModel air = Open(sim, field, onTab: false);
        Assert.True(air.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Air", "Base", "Stocks", "Defences", "Command" }), "an airfield: none");
    }

    // The list: In port, every ship with weapons to change, her weapons' worth (standard or custom; a class without pools by named fit); In refit; the line of those
    // not listed and why, only the reasons that apply; a berthing group listed once its 2 hours are up.
    public static void TheListGroupsAndTexts()
    {
        CampaignSim sim = NewSim();
        var (_, merrill) = InPort(sim);
        var (_, chandler) = InPort(sim, name: "USS Chandler", group: "TF 2");
        ShipSpec spec = sim.Catalog.Ship(Abl);
        ShipFit custom = Fits.Standard(spec, "Default");
        custom.Pools["Canisters"][Harpoon] = 4;
        chandler.Fit = custom;
        InPort(sim, unit: "usn_dd_spruance", name: "USS Plain", group: "TF 3");
        InPort(sim, unit: "usn_cg_belknap", name: "USS Belknap", group: "TF 4");
        var (_, hurt) = InPort(sim, name: "USS Hurt", group: "TF 5");
        hurt.Damage = 0.12;
        var (berthing, _) = InPort(sim, name: "USS Late", group: "TF 6");
        berthing.InPortSince = sim.State.Now.AddMinutes(-30);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(panel.ShipsTitle == "Ships at Yokosuka" && panel.ShipsNote == "a fleet base", panel.ShipsNote);
        Assert.True(panel.Groups.Select(g => g.Title).SequenceEqual(new[] { "In port" }) && panel.Groups[0].Note == "weapons aboard", string.Join(",", panel.Groups.Select(g => g.Title)));
        Assert.True(panel.Groups[0].Rows.Select(r => r.Name).SequenceEqual(new[] { "USS Merrill", "USS Chandler", "USS Plain" }), string.Join(",", panel.Groups[0].Rows.Select(r => r.Name)));
        Assert.True(panel.Others == "2 other ships here are damaged, or berthed under 2 hours: listed once they can be refitted. 1 more ship here has no weapons to change.", panel.Others);
        RefitShipRow first = Row(panel, "USS Merrill");
        Assert.True(first.Sub == "Spruance ABL · Default" && first.State == $"standard · {Fits.StandardValue(spec, "Default")} pts" && !first.Warn && first.Selected && first.Flag != null, $"{first.Sub} / {first.State}");
        Assert.True(Row(panel, "USS Chandler").State == $"custom · {Fits.Value(spec, "Default", custom)} pts", Row(panel, "USS Chandler").State);
        Assert.True(Row(panel, "USS Plain").State == "named fits only", Row(panel, "USS Plain").State);
        // Only the reasons that apply.
        Assert.True(BaseRefitsPanel.OthersText(1, 0, 0, 0) == "1 other ship here is damaged: listed once it can be refitted." && BaseRefitsPanel.OthersText(0, 0, 0, 2) == "2 other ships here are lent for an order."
                    && BaseRefitsPanel.OthersText(0, 0, 0, 0) == "", BaseRefitsPanel.OthersText(0, 0, 0, 2));
        // The berthing group's 2 hours up: listed, without a rebuild by the minute before.
        int builds = panel.Builds;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        model.Refresh();
        Assert.True(panel.Builds == builds, "no rebuild by the minute");
        sim.State.Now = sim.State.Now.AddMinutes(90);
        model.Refresh();
        Assert.True(panel.Groups[0].Rows.Any(r => r.Name == "USS Late") && panel.Others == "1 other ship here is damaged: listed once it can be refitted. 1 more ship here has no weapons to change.", panel.Others);
        // Another row picked: the right side follows.
        Row(panel, "USS Chandler").SelectCommand.Execute(null);
        Assert.True(Row(panel, "USS Chandler").Selected && !Row(panel, "USS Merrill").Selected && panel.ChosenTitle == "USS Chandler · Spruance ABL", panel.ChosenTitle);
        Assert.True(EditorRow(panel, Harpoon).Rounds == "4" && !EditorRow(panel, Harpoon).Differs && panel.QuietVisibility == Visibility.Visible, "her own fit, compared with itself");
        _ = merrill;
    }

    // The Fit row (her fit on, a fit ahead locked with its rank), Aboard now, the editor with Port holds: plain, good for what is added, short when the port
    // can't cover it.
    public static void TheFitRowAboardNowAndPortHolds()
    {
        CampaignSim sim = NewSim();
        InPort(sim);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(panel.ChosenTitle == "USS Merrill · Spruance ABL" && panel.ChosenNote == "Shipyard tier 4 of 6 · 500 points", panel.ChosenNote);
        Assert.True(panel.InPortVisibility == Visibility.Visible && panel.EditorVisibility == Visibility.Visible && panel.WorkVisibility == Visibility.Collapsed && panel.ClosedVisibility == Visibility.Collapsed, "the editor");
        int year = sim.State.Definition.start.Year + 3;
        Assert.True(panel.FitVisibility == Visibility.Visible && panel.FitChoices.Select(f => f.Name).SequenceEqual(new[] { "Default", "Anti Ship", "Land Attack", $"Late ({year})" }),
                    string.Join(",", panel.FitChoices.Select(f => f.Name)));
        FitChoice late = Fit(panel, "Late");
        Assert.True(Fit(panel, "Default").On && !late.On && !late.Unlocked && late.Opacity == 0.5f && late.Lock.StartsWith("at ", StringComparison.Ordinal) && late.Tip == $"Unlocks {late.Lock}", $"{late.Lock} / {late.Tip}");
        late.Command.Execute(null);
        Assert.True(Fit(panel, "Default").On && panel.Editor.Loadout == "Default", "a locked fit's click does nothing");
        Assert.True(panel.Aboard == $"Aboard now: {Short(sim, Tasm)} 4 · {Short(sim, Tlam)} 4 · {Short(sim, Harpoon)} 8 · {Short(sim, Sparrow)} 24 · {Short(sim, Asroc)} 24", panel.Aboard);
        // (What is aboard: a ship that has fired 6 Harpoons and 10 Sea Sparrows.)
        Hull fired = sim.State.TaskForces.SelectMany(t => t.Ships).Single(s => s.Name == "USS Merrill");
        fired.Ammo[Harpoon] = 2;
        fired.Ammo[Sparrow] = 14;
        model.Refresh();
        Assert.True(panel.Aboard == $"Aboard now: {Short(sim, Tasm)} 4 · {Short(sim, Tlam)} 4 · {Short(sim, Harpoon)} 2 of 8 · {Short(sim, Sparrow)} 14 of 24 · {Short(sim, Asroc)} 24", panel.Aboard);
        fired.Ammo[Harpoon] = 8;
        fired.Ammo[Sparrow] = 24;
        model.Refresh();
        Assert.True(BaseRefitsPanel.ShortName("RGM-84A Harpoon") == "Harpoon" && BaseRefitsPanel.ShortName("RIM-66B Standard SM-1MR") == "Standard SM-1MR" && BaseRefitsPanel.ShortName("Mk 46 Mod 5") == "Mk 46 Mod 5", "short names");
        // Port holds: the column on, every row plain with nothing added; the Stocks tab's numbers.
        Assert.True(panel.Editor.PortVisibility == Visibility.Visible && panel.Editor.Groups.SelectMany(g => g.Rows).All(r => r.Hold == StoresHold.Plain), "plain");
        Assert.True(EditorRow(panel, Tasm).Port == "1,000 anti-ship" && EditorRow(panel, Sparrow).Port == "1,000 anti-air" && EditorRow(panel, Asroc).Port == "1,000 anti-submarine"
                    && EditorRow(panel, Tlam).Port == "1,000 land-attack", $"{EditorRow(panel, Tasm).Port} / {EditorRow(panel, Sparrow).Port} / {EditorRow(panel, Asroc).Port} / {EditorRow(panel, Tlam).Port}");
        SwapTomahawks(panel);
        Assert.True(EditorRow(panel, Tasm).Hold == StoresHold.Good && EditorRow(panel, Harpoon).Hold == StoresHold.Good && EditorRow(panel, Tlam).Hold == StoresHold.Plain && EditorRow(panel, Sparrow).Hold == StoresHold.Plain,
                    "good for the class added (anti-ship: the Harpoons' row too), plain for the rest");
        Assert.True(EditorRow(panel, Tasm).Differs && EditorRow(panel, Tlam).Differs && !EditorRow(panel, Harpoon).Differs, "the discs against what she has now");
        // The port short: the row in the warning colour, REFIT greyed with Core's sentence; the stock back: good again.
        sim.State.StockOf("yokosuka").Add("AntiShip", -998);
        model.Refresh();
        Assert.True(EditorRow(panel, Tasm).Port == "2 anti-ship" && EditorRow(panel, Tasm).Hold == StoresHold.Short && EditorRow(panel, Tasm).Rounds == "8", "short, the edit kept through the rebuild");
        Assert.True(!panel.CanRefit && panel.RefitWhy == "Yokosuka holds 2 of 4 anti-ship missiles" && panel.RefitWhyVisibility == Visibility.Visible, panel.RefitWhy);
        Assert.True(panel.CardLines.All(l => !l.Contains("holds the")), "the card doesn't say it holds them");
        sim.State.StockOf("yokosuka").Add("AntiShip", 998);
        model.Refresh();
        Assert.True(EditorRow(panel, Tasm).Hold == StoresHold.Good && panel.CanRefit, "good again");
    }

    // The card: nothing changed (the quiet line); a change that costs; one that pays her; a named fit picked as a shortcut (priced and timed as the change it
    // is); Revert; a fit with other launchers (half the build time).
    public static void MultiplayerPortRefitDraftSurvivesMissingReceipt()
    {
        var sim = NewSim();
        InPort(sim);
        GuestProjection.UseDirectCommand(sim);
        var host = new CampaignLink(sim);
        var client = sim.RemoteSeat = new MapClient(() => 0);
        client.Receive(host.Capture("Map", true, 0), true);
        sim.GuestView = true;
        int count = 0;
        sim.SubmitOrder = r => { client.Pending.Track(r, 0); count++; };
        var panel = Open(sim, B(sim, "yokosuka")).Refits;
        SwapTomahawks(panel);
        Press(panel);
        Assert.True(count == 1 && panel.Message.Contains("Waiting") && panel.CardVisibility == Visibility.Visible, "pending");
        Assert.True(client.Pending.Tick(client.Frame, 8000, 0, _ => { }), "request refresh");
        client.Pending.BindRecovery(1);
        client.Pending.Tick(host.Capture("Map", true, 0), 8001, 1, _ => { });
        panel.Refresh();
        Assert.True(count == 1 && panel.CardVisibility == Visibility.Visible && panel.CanRefit &&
            panel.Message.Contains("Confirmation lost"), "retain the draft without resubmitting");
    }

    public static void MultiplayerPortReceiptWaitsForDisplayAndKeepsNewerEdits()
    {
        var sim = NewSim();
        InPort(sim);
        GuestProjection.UseDirectCommand(sim);
        var host = new CampaignLink(sim);
        var client = sim.RemoteSeat = new MapClient(() => 0);
        client.Receive(host.Capture("Map", true, 0), true);
        sim.GuestView = true;
        MapRequest sent = null;
        sim.SubmitOrder = r => { client.Pending.Track(r, 0); sent = r; };
        var panel = Open(sim, B(sim, "yokosuka")).Refits;
        SwapTomahawks(panel);
        Press(panel);
        var next = host.Capture("Map", true, 0);
        client.Pending.Receive(new MapReply { Session = sent.Session, Number = sent.Number, Revision = next.Revision });
        client.Pending.Tick(client.Frame, 5, 0, _ => { });
        Assert.True(panel.Message.Contains("Waiting") && !panel.CanRefit, "wait for the matching display");
        Assert.True(panel.Editor.SetRounds("Box", Tasm, 6), "continue editing");
        client.Pending.Tick(next, 10, 0, _ => { });
        Assert.True(panel.Editor.Stored.Of("Box", Tasm) == 6 && panel.CanRefit &&
            panel.Message.Contains("newer"), "late receipt cannot clear a newer fit");
    }

    public static void MultiplayerPortDecommissionNeedsASecondLookAfterRearming()
    {
        var sim = NewSim();
        var (group, ship) = InPort(sim);
        GuestProjection.UseDirectCommand(sim);
        var host = new CampaignLink(sim);
        var client = sim.RemoteSeat = new MapClient(() => 0);
        client.Receive(host.Capture("Map", true, 0), true);
        sim.GuestView = true;
        var requests = new List<MapRequest>();
        sim.SubmitOrder = requests.Add;
        var model = Open(sim, B(sim, "yokosuka"), onTab: false);
        var row = model.TaskForces.Single(t => t.TaskForce == group).Ships.Single();
        row.Tick(true);
        int before = sim.Shipyards.DecommissionPoints(ship, group.SideId);
        model.DecommissionCommand.Execute(null);
        Assert.True(model.Message.Contains(group.Name) && model.Message.Contains("disband"), "task force consequence shown");
        ship.Ammo.Clear();
        ship.Ammo["shell"] = 1;
        Assert.True(before != sim.Shipyards.DecommissionPoints(ship, group.SideId), "changed payout");
        model.DecommissionCommand.Execute(null);
        Assert.True(requests.Count == 0 && model.Message.Contains("terms changed"), "show revised quote");
        model.DecommissionCommand.Execute(null);
        Assert.True(requests.Count == 1 && group.Ships.Contains(ship), "only host may remove");
    }

    public static void TheCardOfEachChange()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        ShipSpec spec = sim.Catalog.Ship(Abl);
        CatalogueEntry entry = sim.Refits.EntryOf(group.SideId, Abl);
        // Nothing changed.
        Assert.True(panel.CardVisibility == Visibility.Collapsed && panel.QuietVisibility == Visibility.Visible && panel.Quiet == "Change her weapons to see what a refit costs." && !panel.CanRefit, panel.Quiet);
        // A change that costs: 4 TASM on, 4 TLAM off.
        SwapTomahawks(panel);
        string tasm = sim.Catalog.AmmoName(Tasm), tlam = sim.Catalog.AmmoName(Tlam);
        Assert.True(panel.CardVisibility == Visibility.Visible && panel.QuietVisibility == Visibility.Collapsed, "the card");
        Assert.True(panel.ChangeRuns.Count == 2 && panel.ChangeRuns.Any(r => r.Text == tasm && r.Delta == "+4" && r.Plus) && panel.ChangeRuns.Any(r => r.Text == tlam && r.Delta == "−4" && !r.Plus)
                    && panel.ChangeRuns.Last().SeparatorVisibility == Visibility.Collapsed, string.Join(" · ", panel.ChangeRuns.Select(r => $"{r.Text} {r.Delta}")));
        Assert.True(panel.CardLines.Count == 3 && panel.CardLines[0] == $"{Short(sim, Tasm)} × 4 at 9.0 = 36 points. {Short(sim, Tlam)} × 4 taken off = 32 points back."
                    && panel.CardLines[1] == $"Yokosuka holds the {Short(sim, Tasm)} × 4. What comes off goes back to its stock."
                    && panel.CardLines[2] == "USS Merrill can't sail during the work. Her group waits, or split her off on the Fleet tab.", string.Join(" | ", panel.CardLines));
        Assert.True(panel.CardPoints == "4 pts" && panel.CardTime == "8 rounds · 2 h" && panel.RefitText == "REFIT · 4 pts" && panel.CanRefit, $"{panel.CardPoints} / {panel.CardTime} / {panel.RefitText}");
        // Revert: what she has now.
        panel.RevertCommand.Execute(null);
        Assert.True(panel.CardVisibility == Visibility.Collapsed && EditorRow(panel, Tasm).Rounds == "4" && !EditorRow(panel, Tasm).Differs, "reverted");
        // One that pays her: the Harpoons off.
        Assert.True(panel.Editor.SetRounds("Canisters", Harpoon, 0), "(no Harpoons)");
        Assert.True(panel.CardPoints == "40 pts back when done" && panel.RefitText == "REFIT" && panel.CardTime == "8 rounds · 2 h"
                    && panel.CardLines[0] == $"{Short(sim, Harpoon)} × 8 taken off = 40 points back." && panel.CardLines[1] == "What comes off goes back to its stock.", string.Join(" | ", panel.CardLines));
        panel.RevertCommand.Execute(null);
        // A named fit with the same launchers as a shortcut: Anti Ship's standard weapons in the editor, priced and timed as the round swap it is, its hull's difference named.
        Fit(panel, "Anti Ship").Command.Execute(null);
        int worth = sim.Shipyards.WorthOf(entry, "AntiShip", null), now = sim.Shipyards.WorthOf(entry, "Default", null);
        RefitOffer anti = sim.Refits.Quote(group, ship, "AntiShip", null);
        Assert.True(Fit(panel, "Anti Ship").On && !Fit(panel, "Default").On && panel.Editor.Loadout == "AntiShip" && EditorRow(panel, Tasm).Rounds == "8" && EditorRow(panel, Tasm).Differs, "Anti Ship loaded");
        Assert.True(anti.Points == worth - now && anti.PointsIn == 36 && anti.PointsOff == 32 && anti.PointsHull == worth - now - 4, $"(Core: {anti.PointsIn} − {anti.PointsOff} + {anti.PointsHull})");
        Assert.True(panel.CardPoints == (worth - now > 0 ? $"{worth - now} pts" : worth - now < 0 ? $"{now - worth} pts back when done" : "no points") && panel.CardTime == "8 rounds · 2 h"
                    && panel.CardLines[0] == $"{Short(sim, Tasm)} × 4 at 9.0 = 36 points. {Short(sim, Tlam)} × 4 taken off = 32 points back."
                    && (anti.PointsHull == 0 ? panel.CardLines.All(l => !l.Contains("hull")) : panel.CardLines[1] == $"The Anti Ship fit's hull is worth {Math.Abs(anti.PointsHull)} {(anti.PointsHull > 0 ? "more" : "less")}."),
                    $"{panel.CardPoints} / {string.Join(" | ", panel.CardLines)}");
        panel.RevertCommand.Execute(null);
        Assert.True(Fit(panel, "Default").On && panel.Editor.Loadout == "Default" && panel.CardVisibility == Visibility.Collapsed, "Revert: her own fit again");
        // A fit with other launchers: half the build time, at the rank that opens it.
        sim.State.Ranks[sim.State.PlayerSideId] = sim.Shipyards.RanksOf(sim.State.PlayerSideId).Count - 1;
        model.Refresh();
        Assert.True(Fit(panel, "Late").Unlocked && Fit(panel, "Late").Lock == "", "Late open");
        Fit(panel, "Late").Command.Execute(null);
        RefitOffer late = sim.Refits.Quote(group, ship, "Late", null);
        Assert.True(late.OtherLaunchers && panel.Editor.Loadout == "Late" && panel.CardTime == $"half the build time: {(late.Days == 1 ? "1 day" : $"{late.Days:0.#} days")}" && panel.CardPoints.StartsWith($"{Math.Abs(late.Points)} pts", StringComparison.Ordinal),
                    $"{panel.CardTime} / {panel.CardPoints}");
        Assert.True(panel.CardLines[0].StartsWith("Late with these weapons is worth ", StringComparison.Ordinal), panel.CardLines[0]);
    }

    // (The card prints Core's figures unchanged: fractional prices where the rounding bites (4 × 3.875 = 15.5 → 16, 4 × 8.125 = 32.5 → 33: 17 back), and a
    // premium said plainly.)
    public static void TheCardsFiguresAreCores()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        ShipSpec spec = sim.Catalog.Ship(Abl);
        spec.RoundPrice[Tasm] = 3.875;
        spec.RoundPrice[Tlam] = 8.125;
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        SwapTomahawks(panel);
        RefitOffer offer = sim.Refits.Quote(group, ship, "Default", panel.Editor.Stored);
        Assert.True(offer.PointsIn == 16 && offer.PointsOff == 33 && offer.PointsHull == 0 && offer.Points == -17, $"(Core: {offer.PointsIn} − {offer.PointsOff} = {offer.Points})");
        Assert.True(panel.CardLines[0] == $"{Short(sim, Tasm)} × 4 at 3.9 = 16 points. {Short(sim, Tlam)} × 4 taken off = 33 points back." && panel.CardPoints == "17 pts back when done",
                    $"{panel.CardLines[0]} / {panel.CardPoints}");
        // A premium: the 4 TASM beyond her standard 4 at x2.
        spec.RoundPrice[Tasm] = 9;
        spec.RoundPrice[Tlam] = 8;
        spec.Premium[Tasm] = 2;
        BaseScreenViewModel again = Open(sim, B(sim, "yokosuka"));
        SwapTomahawks(again.Refits);
        Assert.True(again.Refits.CardLines[0] == $"{Short(sim, Tasm)} × 4 at 9.0, x2 beyond her standard load = 72 points. {Short(sim, Tlam)} × 4 taken off = 32 points back."
                    && again.Refits.CardPoints == "40 pts", $"{again.Refits.CardLines[0]} / {again.Refits.CardPoints}");
    }

    // (Edits never vanish unsaid: another ship picked with changes pending, or the chosen ship turning damaged (out of the list, counted in the line under it).)
    public static void DroppedEditsAreSaid()
    {
        CampaignSim sim = NewSim();
        var (_, merrill) = InPort(sim);
        InPort(sim, name: "USS Other", group: "TF 2");
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Row(panel, "USS Other").SelectCommand.Execute(null);
        Assert.True(panel.Message == "", "nothing pending: nothing said");
        Row(panel, "USS Merrill").SelectCommand.Execute(null);
        SwapTomahawks(panel);
        Row(panel, "USS Other").SelectCommand.Execute(null);
        Assert.True(panel.Message == "USS Merrill's changes were dropped." && panel.ChosenTitle.StartsWith("USS Other", StringComparison.Ordinal), panel.Message);
        Row(panel, "USS Merrill").SelectCommand.Execute(null);
        SwapTomahawks(panel);
        merrill.Damage = 0.2;
        model.Refresh();
        Assert.True(panel.Groups.SelectMany(g => g.Rows).All(r => r.Name != "USS Merrill") && panel.Others == "1 other ship here is damaged: listed once it can be refitted."
                    && panel.Message == "USS Merrill's changes were dropped." && panel.ChosenTitle.StartsWith("USS Other", StringComparison.Ordinal), $"{panel.Others} / {panel.Message}");
    }

    // Each refusal Core gives, under a greyed REFIT: points short, the port short (TheFitRowAboardNowAndPortHolds), orders not open now, the dry dock struck, a base no longer a
    // fleet base (AFormerFleetBaseKeepsTheTabForWorkInHand), outside the Career post (AGroupOutsideThePostIsGreyedWithWhoseItIs). Damaged and berthing ships aren't listed (the line).
    public static void WhatStopsARefitSitsUnderAGreyedRefit()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        string side = sim.State.PlayerSideId;
        sim.State.Points[side] = 3;
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        SwapTomahawks(panel);
        Assert.True(!panel.CanRefit && panel.RefitWhy == "1 points short" && panel.CardVisibility == Visibility.Visible, panel.RefitWhy);
        panel.RefitCommand.Execute(null);
        Assert.True(ship.RefitTo == null && sim.State.PointsOf(side) == 3, "a greyed REFIT orders nothing");
        sim.State.Points[side] = 500;
        model.Refresh();
        Assert.True(panel.CanRefit && panel.RefitWhy == "", "open again");
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.DryDock, BaseId = sim.Invasions.PlaceKey(B(sim, "yokosuka")), SideId = side, Until = sim.State.Now.AddHours(18) });
        model.Refresh();
        Assert.True(!panel.CanRefit && panel.RefitWhy == "Fleet base has no dry dock now: struck, back in 18 h", panel.RefitWhy);
        sim.State.LandSiteEffects.Clear();
        bool allowed = false;
        BaseScreenViewModel fast = Open(sim, B(sim, "yokosuka"), () => allowed);
        SwapTomahawks(fast.Refits);
        Assert.True(!fast.Refits.CanRefit && fast.Refits.RefitWhy == "Not now", "fast-forwarding: not now");
        allowed = true;
        fast.Refresh();
        Assert.True(fast.Refits.CanRefit && fast.Refits.Editor.Groups.SelectMany(g => g.Rows).Single(r => r.Weapon == Tasm).Rounds == "8", "back with the orders, the edit kept");
        _ = group;
    }

    // REFIT: the loadout and the fit passed to Refits.Order, the points as the card said; the ship under In refit, the work in hand; the Fleet tab's note, the group's line, Sortie.
    public static void AnOrderShowsTheWorkInHandEverywhere()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        string side = sim.State.PlayerSideId;
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(model.RefitsTab.Count == "" && model.Header[3].Key == "POINTS" && model.Header[3].Value == "500", $"{model.Header[3].Key} {model.Header[3].Value}");
        SwapTomahawks(panel);
        int anti = sim.State.StockOf("yokosuka").AmmoOf("AntiShip");
        Press(panel);
        model.Refresh();
        Assert.True(sim.State.PointsOf(side) == 496 && ship.RefitTo == "Default" && ship.RefitFit != null && ship.RefitFit.Pools["Box"].GetValueOrDefault(Tasm) == 8
                    && ship.RefitFit.Pools["Box"].GetValueOrDefault(Tlam) == 0 && ship.RefitPaid == 4 && sim.State.StockOf("yokosuka").AmmoOf("AntiShip") == anti - 4, $"ordered: {ship.RefitPaid}");
        Assert.True(panel.Message == "USS Merrill's refit at Yokosuka: 8 rounds, 2 h, 4 points.", panel.Message);
        Assert.True(model.RefitsTab.Count == "1 in refit" && panel.Groups.Select(g => g.Title).SequenceEqual(new[] { "In refit" }), string.Join(",", panel.Groups.Select(g => g.Title)));
        RefitShipRow row = Row(panel, "USS Merrill");
        string left = Refits.Left(ship.RefitHoursLeft);
        Assert.True(row.Warn && row.State == $"8 rounds to swap\n{left} left" && row.Selected, row.State);
        Assert.True(panel.WorkVisibility == Visibility.Visible && panel.EditorVisibility == Visibility.Collapsed && panel.CardVisibility == Visibility.Collapsed && panel.QuietVisibility == Visibility.Collapsed
                    && panel.ChosenNote == "in refit" && panel.To == "New weapons · 8 rounds to swap", panel.To);
        Assert.True(panel.ToRuns.Count == 2 && panel.ToRuns.Any(r => r.Delta == "+4") && panel.ToRuns.Any(r => r.Delta == "−4") && panel.Paid == "4 points paid at the order.", panel.Paid);
        Assert.True(panel.Due.StartsWith("done ", StringComparison.Ordinal) && panel.Due.EndsWith($"· {left} left", StringComparison.Ordinal) && panel.Share == 0, $"{panel.Due} {panel.Share}");
        Assert.True(panel.CancelText == "CANCEL · 4 points back" && panel.CancelNote == "Full refund for 1 d more. After that the button reads ABANDON and the points are gone." && panel.CancelVisibility == Visibility.Visible, panel.CancelNote);
        Assert.True(panel.Keeps == "Until the work is done USS Merrill keeps her old weapons:" && panel.KeepsWeapons.Count == 2 && panel.KeepsWeapons.All(w => w.Text.EndsWith(" × 4", StringComparison.Ordinal))
                    && panel.KeepsEnd == "In a battle at Yokosuka she fights with those.", string.Join(" · ", panel.KeepsWeapons.Select(w => w.Text)));
        Assert.True(panel.StoppedVisibility == Visibility.Collapsed, "the dock stands");
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.DryDock, BaseId = sim.Invasions.PlaceKey(B(sim, "yokosuka")), SideId = side, Until = sim.State.Now.AddHours(18) });
        model.Refresh();
        Assert.True(panel.StoppedVisibility == Visibility.Visible && panel.Stopped == "Work stopped: dry dock struck, back in 18 h." && panel.StoppedRest.Length > 0, panel.Stopped);
        sim.State.LandSiteEffects.Clear();
        // The Fleet tab: its note (a round swap: new weapons) and its group's sentence; Sortie refused.
        model.Tabs.Choose(model.FleetTab);
        model.Refresh();
        Assert.True(model.Header[3].Key == "WEAPONS", "off the tab: WEAPONS");
        TaskForceGroup card = model.TaskForces.Single(c => c.TaskForce == group);
        Assert.True(card.RefitLine == "USS Merrill is in refit: the group waits, or split it off.", card.RefitLine);
        Assert.True(card.Ships.Single().Note == $"In refit: new weapons · {left} left", card.Ships.Single().Note);
        Assert.True(Refits.CardNote(ship, false, "Default") == $" · in refit, {left} left" && Refits.CardNote(ship, true, "Default") == $" · refit waiting, {left} left"
                    && Refits.CardNote(ship, false, "AntiShip") == $" · in refit to Default, {left} left", "the Task Force details' note");
        card.SortieCommand.Execute(null);
        Assert.True(!group.AtSea && model.Message == $"USS Merrill is in refit for {left}: TF 70.3 can't sail. Split it off on this tab, or cancel the refit on the Refits tab.", model.Message);
        // The hours go by: the bar and the time left follow; done, her new fit, the message without "to Default".
        model.Tabs.Choose(model.RefitsTab);
        sim.Logistics.Update();
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Logistics.Update();
        model.Refresh();
        Assert.True(panel.Share > 0 && Row(panel, "USS Merrill").State.Contains(Refits.Left(ship.RefitHoursLeft)), $"{panel.Share}");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Logistics.Update();
        model.Refresh();
        Assert.True(ship.RefitTo == null && ship.Fit != null && ship.Fit.Pools["Box"][Tasm] == 8 && sim.State.Messages.Any(m => m.Text.StartsWith("USS Merrill's refit is finished at Yokosuka", StringComparison.Ordinal)),
                    string.Join(" | ", sim.State.Messages.Select(m => m.Text).TakeLast(2)));
        Assert.True(Row(panel, "USS Merrill").State == $"custom · {Fits.Value(sim.Catalog.Ship(Abl), "Default", ship.Fit)} pts" && panel.QuietVisibility == Visibility.Visible && EditorRow(panel, Tasm).Rounds == "8"
                    && !EditorRow(panel, Tasm).Differs, Row(panel, "USS Merrill").State);
    }

    // A named fit ordered: "to Anti Ship" in the list, the work view and the message.
    public static void ANamedFitOrderedReadsAsOne()
    {
        CampaignSim sim = NewSim();
        var (_, ship) = InPort(sim);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Fit(panel, "Land Attack").Command.Execute(null);
        Press(panel);
        Assert.True(ship.RefitTo == "LandAttack" && ship.RefitFit == null && panel.Message.StartsWith("USS Merrill to Land Attack at Yokosuka: 8 rounds, ", StringComparison.Ordinal), panel.Message);
        Assert.True(Row(panel, "USS Merrill").State.StartsWith("to Land Attack\n", StringComparison.Ordinal) && panel.To == "To Land Attack", $"{Row(panel, "USS Merrill").State} / {panel.To}");
    }

    // Cancelled within 24 hours, the points back; after that ABANDON and the points are gone. A refit that would pay her: nothing to lose either way.
    public static void MultiplayerHostMustReviewReplacementJobsAndChangedRefunds()
    {
        foreach (bool replace in new[] { false, true })
        {
            var sim = NewSim();
            var (group, ship) = InPort(sim);
            GuestProjection.UseDirectCommand(sim);
            var model = Open(sim, B(sim, "yokosuka"));
            var panel = model.Refits;
            SwapTomahawks(panel);
            Press(panel);
            long generation = ship.RefitGeneration;
            if (replace)
            {
                var link = new CampaignLink(sim, () => 0);
                var seat = new MapClient(() => 0);
                void GuestOrder(Decision d)
                {
                    Assert.True(seat.Receive(link.Capture("Map", true, 0), true), "guest map");
                    var request = seat.Request("decision");
                    d.Expected = DecisionGuard.Expected(sim, d);
                    request.Type = GuestProjection.Pack(d);
                    Assert.True(link.Handle(request, "Map").Error == null, "guest refit change");
                }
                var replacement = new Decision { Kind = "refit", Place = group.PortId, Id = group.Id, Target = ship.Id,
                    Text = ship.RefitTo, Fit = ship.RefitFit?.Copy() };
                GuestOrder(new Decision { Kind = "cancel-refit", Place = group.PortId, Id = group.Id, Target = ship.Id });
                GuestOrder(replacement);
                Assert.True(ship.RefitGeneration > generation, "identical replacement on the same tick");
            }
            else
            {
                ship.RefitOrdered = sim.State.Now.AddHours(-24).AddSeconds(1);
                model.Refresh();
                sim.State.Now = sim.State.Now.AddSeconds(2);
            }
            var points = sim.State.PointsOf(sim.State.PlayerSideId);
            int paid = ship.RefitPaid;
            Assert.True(paid > 0 && panel.CancelText.StartsWith("CANCEL"), "reviewed a refund");
            panel.CancelCommand.Execute(null);
            Assert.True(ship.RefitTo != null && panel.Message.Contains("changed") &&
                sim.State.PointsOf(sim.State.PlayerSideId) == points, "outdated press does nothing");
            Assert.True(panel.CancelText.StartsWith(replace ? "CANCEL" : "ABANDON"), "updated terms shown");
            panel.CancelCommand.Execute(null);
            Assert.True(ship.RefitTo == null && sim.State.PointsOf(sim.State.PlayerSideId) == points + (replace ? paid : 0),
                "second press applies the reviewed terms");
        }
    }

    public static void CancelThenAbandonBothWays()
    {
        CampaignSim sim = NewSim();
        var (_, ship) = InPort(sim);
        string side = sim.State.PlayerSideId;
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        SwapTomahawks(panel);
        Press(panel);
        panel.CancelCommand.Execute(null);
        model.Refresh();
        Assert.True(sim.State.PointsOf(side) == 500 && ship.RefitTo == null && panel.Message == "USS Merrill's refit is cancelled: 4 points back." && model.RefitsTab.Count == "", panel.Message);
        Assert.True(panel.Groups.Select(g => g.Title).SequenceEqual(new[] { "In port" }) && panel.EditorVisibility == Visibility.Visible && EditorRow(panel, Tasm).Rounds == "4", "back in the list, her weapons as they were");
        SwapTomahawks(panel);
        Press(panel);
        // (The window closes between two whole hours: the button says so at once, or a click on "points back" would lose them.)
        Assert.True(panel.CancelText.StartsWith("CANCEL · ", StringComparison.Ordinal), panel.CancelText);
        ship.RefitOrdered = sim.State.Now.AddHours(-24);
        model.Refresh();
        Assert.True(panel.CancelText == "ABANDON · points lost" && panel.CancelNote == "The points are gone. USS Merrill keeps her old weapons and can sail.", panel.CancelNote);
        panel.CancelCommand.Execute(null);
        Assert.True(sim.State.PointsOf(side) == 496 && ship.RefitTo == null && panel.Message == "USS Merrill's refit is abandoned: the points are gone.", panel.Message);
        // One that pays her when done: paid nothing at the order, nothing to lose.
        model.Refresh();
        Assert.True(panel.Editor.SetRounds("Canisters", Harpoon, 0), "(no Harpoons)");
        Press(panel);
        model.Refresh();
        Assert.True(sim.State.PointsOf(side) == 496 && ship.RefitPaid == -40 && panel.Paid == "40 points come to you when the work is done." && panel.CancelText == "CANCEL · nothing to lose"
                    && panel.CancelNote == "Nothing is lost: the 40 points come only when the work is done. USS Merrill keeps her old weapons and can sail.", $"{panel.Paid} / {panel.CancelNote}");
        ship.RefitOrdered = sim.State.Now.AddHours(-30);
        model.Refresh();
        Assert.True(panel.CancelText == "CANCEL · nothing to lose", "still nothing to lose after a day");
        panel.CancelCommand.Execute(null);
        Assert.True(sim.State.PointsOf(side) == 496 && ship.RefitTo == null && panel.Message == "USS Merrill's refit is cancelled: the 40 points it would have paid are not paid.", panel.Message);
    }

    // A class without pools (a Spruance): no editor, its named fits in the Fit row, the card of a change of named fit at today's price and half the build time.
    public static void AClassWithoutPoolsChangesByNamedFit()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim, unit: "usn_dd_spruance", name: "USS Plain");
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(panel.EditorVisibility == Visibility.Collapsed && panel.NoPoolsVisibility == Visibility.Visible && panel.FitVisibility == Visibility.Visible && panel.Quiet == "Pick another fit to see what a refit costs.", panel.Quiet);
        FitChoice early = Fit(panel, "Early");
        early.Command.Execute(null);
        RefitOffer offer = sim.Refits.Quote(group, ship, "Early", null);
        Assert.True(panel.CardVisibility == Visibility.Visible && panel.CardPoints == $"{offer.Points} pts" && panel.CardTime.StartsWith("half the build time: ", StringComparison.Ordinal)
                    && panel.CardLines[0] == $"A class refitted by named fits: 10 % of her price, {offer.Points} points.", $"{panel.CardPoints} / {panel.CardLines[0]}");
        Press(panel);
        Assert.True(ship.RefitTo == "Early" && panel.To == "To Early" && panel.Message.StartsWith("USS Plain to Early at Yokosuka: ", StringComparison.Ordinal), panel.Message);
    }

    // The editor's edits survive a rebuild (points, the hour), and another ship picked and back starts again from what she has.
    public static void EditsSurviveARebuild()
    {
        CampaignSim sim = NewSim();
        InPort(sim);
        InPort(sim, name: "USS Other", group: "TF 2");
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        SwapTomahawks(panel);
        int builds = panel.Builds;
        sim.State.Points[sim.State.PlayerSideId] = 450;
        model.Refresh();
        Assert.True(panel.Builds > builds && EditorRow(panel, Tasm).Rounds == "8" && panel.CardPoints == "4 pts" && panel.ChosenNote.EndsWith("450 points", StringComparison.Ordinal), "kept");
        Row(panel, "USS Other").SelectCommand.Execute(null);
        Row(panel, "USS Merrill").SelectCommand.Execute(null);
        Assert.True(EditorRow(panel, Tasm).Rounds == "4" && panel.CardVisibility == Visibility.Collapsed, "picked again: what she has");
    }

    // Nothing rebuilt on an idle tick, hours going by with nothing that reads by the clock, a berthing group's minutes, or with the tab away.
    public static void IdleTicksBuildNothing()
    {
        CampaignSim sim = NewSim();
        var (first, _) = InPort(sim);
        var (other, _) = InPort(sim, name: "USS Other", group: "TF 2");
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        int builds = panel.Builds;
        model.Refresh();
        model.Refresh();
        sim.State.Now = sim.State.Now.AddSeconds(30);
        model.Refresh();
        sim.State.Now = sim.State.Now.AddHours(3);
        model.Refresh();
        Assert.True(panel.Builds == builds, $"nothing by the clock: {panel.Builds} from {builds}");
        other.InPortSince = sim.State.Now.AddMinutes(-30);
        model.Refresh();
        builds = panel.Builds;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        model.Refresh();
        Assert.True(panel.Builds == builds, "a berthing group's minutes");
        other.InPortSince = sim.State.Now.AddHours(-10);
        first.InPortSince = sim.State.Now.AddHours(-10);
        model.Refresh();
        builds = panel.Builds;
        // (Its own walk makes nothing, four times a second: the panel's tick alone.)
        panel.Update(true);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            panel.Update(true);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0, $"idle ticks made {bytes} bytes");
        model.Tabs.Choose(model.FleetTab);
        model.Refresh();
        sim.State.Now = sim.State.Now.AddHours(3);
        model.Refresh();
        Assert.True(panel.Builds == builds, "the tab away: nothing built");
        sim.State.Points[sim.State.PlayerSideId] = 400;
        model.Tabs.Choose(model.RefitsTab);
        Assert.True(panel.Builds > builds && panel.ChosenNote.EndsWith("400 points", StringComparison.Ordinal), $"what changed while away: {panel.ChosenNote}");
    }

    // (A chosen ship in refit whose group has just come back in: by the hour, not the minute.)
    public static void AChosenShipInRefitDoesNotCountTheMinutes()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        SwapTomahawks(model.Refits);
        Press(model.Refits);
        group.InPortSince = sim.State.Now.AddMinutes(-10);
        sim.State.Now = new DateTime(sim.State.Now.Year, sim.State.Now.Month, sim.State.Now.Day, sim.State.Now.Hour, 10, 0, sim.State.Now.Kind);
        model.Refresh();
        int builds = model.Refits.Builds;
        sim.State.Now = sim.State.Now.AddMinutes(1);
        model.Refresh();
        sim.State.Now = sim.State.Now.AddMinutes(1);
        model.Refresh();
        Assert.True(ship.RefitTo != null && model.Refits.Builds == builds, $"{model.Refits.Builds} from {builds}");
    }

    // (In Career a group at his base outside his post: listed, REFIT greyed with whose it is said once; in refit, no button and no word of a refund.)
    public static void AGroupOutsideThePostIsGreyedWithWhoseItIs()
    {
        CampaignSim sim = NewSim(career: true);
        sim.State.CareerProgress = new CareerState { Rank = 5 };
        var (group, ship) = InPort(sim);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        tree.PlayerNodeId = tree.FleetNode("7th_fleet_north").Id;
        tree.NodeOf(group.Id).ParentId = tree.FleetNode("3rd_fleet").Id;
        string outside = Career.OutsideText(sim.State, group);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(panel.ClosedVisibility == Visibility.Collapsed && Row(panel, "USS Merrill").Selected && panel.EditorVisibility == Visibility.Visible, "the tab open, the ship listed");
        SwapTomahawks(panel);
        Assert.True(panel.RefitWhy == "Outside your command" && !panel.CanRefit, panel.RefitWhy);
        Assert.True(panel.Outside == outside && panel.OutsideVisibility == Visibility.Visible, $"said once, over the editor: {panel.Outside}");
        ship.RefitTo = "LandAttack";
        ship.RefitPort = "yokosuka";
        ship.RefitHoursLeft = 26;
        ship.RefitPaid = 20;
        ship.RefitOrdered = sim.State.Now;
        model.Refresh();
        Assert.True(panel.WorkVisibility == Visibility.Visible && panel.CancelVisibility == Visibility.Collapsed && panel.CancelNote == "" && panel.Outside == outside, panel.CancelNote);
    }

    // Below the task group's post ((1.0.3, C2) a Commodore orders refits): read-only, the commander named, her weapons as a plain line, no
    // editor, no REFIT, no points; a fleet commander elsewhere the second sentence.
    public static void TheCareerPostsSeeItReadOnly()
    {
        CampaignSim sim = NewSim(career: true);
        var (group, ship) = InPort(sim);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        tree.PlayerNodeId = tree.NodeOf(group.Id).Id;
        Commanders.Sync(sim.State);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        BaseRefitsPanel panel = model.Refits;
        Assert.True(panel.Closed == "Refits are ordered by the fleet commander." && panel.ClosedVisibility == Visibility.Visible && panel.ClosedSub.Contains("what is in hand"), panel.ClosedSub);
        Assert.True(panel.ReadOnlyVisibility == Visibility.Visible && panel.EditorVisibility == Visibility.Collapsed && panel.CardVisibility == Visibility.Collapsed && panel.QuietVisibility == Visibility.Collapsed
                    && panel.InPortVisibility == Visibility.Collapsed, "read-only: no editor, no card");
        Assert.True(panel.ChosenNote == "Default · standard weapons" && panel.ReadOnlyRuns.Count == 5 && panel.ReadOnlyRuns[0].Text == $"{sim.Catalog.AmmoName(Tasm)} × 4" && panel.ReadOnlyRuns.Last().Last,
                    string.Join(" · ", panel.ReadOnlyRuns.Select(r => r.Text)));
        Assert.True(model.Header[3].Key == "POINTS" && model.Header[3].Value == "—", "no points");
        Assert.True(Row(panel, "USS Merrill").State.Length > 0, "the list stays");
        // What is in hand: shown, without its button.
        ship.RefitTo = "LandAttack";
        ship.RefitHoursLeft = 26;
        ship.RefitOrdered = sim.State.Now;
        model.Refresh();
        Assert.True(panel.WorkVisibility == Visibility.Visible && panel.CancelVisibility == Visibility.Collapsed && panel.CancelNote == "" && panel.ReadOnlyVisibility == Visibility.Collapsed, $"no button, no word of a refund: {panel.CancelNote}");
        ship.RefitTo = null;
        // A fleet commander at another fleet's base.
        tree.PlayerNodeId = tree.FleetNode("3rd_fleet").Id;
        BaseScreenViewModel other = Open(sim, B(sim, "yokosuka"));
        Assert.True(other.Refits.Closed == "This is 7th Fleet North's base. You order refits at Pearl Harbor, the base of your fleet.", other.Refits.Closed);
        _ = group;
    }

    // The base lost while the window is open: the tab goes, no error; a ship in refit there isn't any more.
    public static void ABaseLostWhileOpen()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        SwapTomahawks(model.Refits);
        Press(model.Refits);
        string enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        sim.Invasions.Capture(B(sim, "yokosuka"), enemy, new List<GroundUnit>());
        model.Refresh();
        Assert.True(model.RefitsTab.TabVisibility == Visibility.Collapsed && model.FleetTab.On && !model.RefitsTab.On, "back to the Fleet tab");
        Assert.True(ship.RefitTo == null && model.RefitsTab.Count == "", "over");
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
        _ = group;
    }

    // A port that stopped being a fleet base with a refit still in hand keeps the tab, for its Cancel; a new one is refused there.
    public static void AFormerFleetBaseKeepsTheTabForWorkInHand()
    {
        CampaignSim sim = NewSim();
        var (group, ship) = InPort(sim);
        InPort(sim, name: "USS Other", group: "TF 2");
        BaseScreenViewModel model = Open(sim, B(sim, "yokosuka"));
        SwapTomahawks(model.Refits);
        Press(model.Refits);
        Assert.True(sim.SetFleetBase("7th_fleet_north", "kure") == null, "(moved)");
        sim.State.Now = sim.State.Now.AddHours(1);
        model.Refresh();
        Assert.True(model.RefitsTab.TabVisibility == Visibility.Visible && model.Refits.ShipsNote == "no longer a fleet base", model.Refits.ShipsNote);
        Row(model.Refits, "USS Other").SelectCommand.Execute(null);
        SwapTomahawks(model.Refits);
        Assert.True(model.Refits.RefitWhy == "Yokosuka is not a fleet base now" && !model.Refits.CanRefit, model.Refits.RefitWhy);
        Row(model.Refits, "USS Merrill").SelectCommand.Execute(null);
        model.Refits.CancelCommand.Execute(null);
        model.Refresh();
        Assert.True(ship.RefitTo == null && model.RefitsTab.TabVisibility == Visibility.Collapsed && model.FleetTab.On, "cancelled: the tab goes with it");
        _ = group;
    }
}
