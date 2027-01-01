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
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q2.2, the rule for every Q item) The real shared AIR OPS view model (AirOpsViewModel) over the real East Asia 1985
// campaign (the game's 1985 unit snapshot), for a field (several types with a KC-10 tanker, an alert line, a relief, maintenance, flights
// airborne, the runway out) and a carrier group of two carriers (her wing with its helicopters, the deck cycle, the magazine, a relief): opened,
// refreshed with the clock running; every type, loadout, the stepper, the callsign, READY / LAUNCH / ALERT, Launch / Cancel / Show / Stop /
// Delete and the alert line's buttons through their commands; the carrier switch; closed and reopened; auto-close when Gone; texts asserted
// exactly with the clock held (arming to armed, a launch, a maintenance countdown, a flight's fuel, an alert line's counts, a relief, the
// runway, the deck cycle, the carrier switch, the magazine); idle ticks rebuild nothing and allocate nothing; nothing logged. The window laid
// out by the game's Noesis at 1100 x 760 and at 1080p's room at 150 % UI scale; every binding a public member of its model.
internal static class AirOpsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public readonly List<string> Opened = new List<string>();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);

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
    private const string Tanker = "usaf_kc-10";

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        foreach (var ai in sim.State.AiSides.Values)
            ai.NextPlan = DateTime.MaxValue;
        return sim;
    }

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(2);
            sim.Advance(next < until ? next : until);
        }
    }

    private static void Ticks(AirOpsViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(AirOpsViewModel model, Pictures pictures, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} times (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups, $"{when}: idle ticks looked up pictures");
    }

    // (BASED against the real limit, amber past it; the room in the REBASE rows, amber for the number picked and said
    // for the field picked, REBASE staying lit.)
    public static void TheFieldsLimitInTheTileAndTheRebaseList()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition field = Field(sim);
        string side = state.PlayerSideId;
        int limit = FieldLimits.Of(field, sim.Catalog), based = FieldLimits.Count(FieldLimits.Based(state, side), field.id);
        var pictures = new Pictures();
        var model = new AirOpsViewModel(sim, pictures, field, null, m => { });
        Ticks(model, 2);
        Assert.True(model.Kpis[0].Value == $"{based} / {limit}" && model.Kpis[0].Sub == "aircraft" && !model.Kpis[0].Caution && !model.Kpis[0].Warn, $"{model.Kpis[0].Value}, {model.Kpis[0].Sub}");
        Assert.True(model.Kpis[0].Tip.EndsWith(FieldLimits.PastTheLimit), model.Kpis[0].Tip);

        // The list: a field's room before its stocks.
        model.RebaseCommand.Execute(null);
        RebaseRow row = model.RebaseRows.First(r => r.Reaches && !r.Key.StartsWith("#"));
        string key = row.Key;
        int free = FieldLimits.Of(state.Base(key), sim.Catalog) - FieldLimits.Count(FieldLimits.Based(state, side), key);
        Assert.True(row.Room == $"room {free}" && row.RoomVisibility == Visibility.Visible && !row.RoomShort && model.RebaseRoomWarnVisibility == Visibility.Collapsed, $"{row.Room}");
        Assert.True(model.RebaseRows.Where(r => r.Key.StartsWith("#")).All(r => r.Room == "" && r.RoomVisibility == Visibility.Collapsed), "a carrier's room stays in There");
        model.RebaseBackCommand.Execute(null);

        // That field left with room for one, the rest of the count past it.
        var filler = new Squadron { Id = state.NextId(), Name = "Filler", SideId = side, BaseId = key };
        for (int i = 0; i < free - 1; i++)
            filler.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = model.SelectedType, Status = AirframeStatus.Ready });
        state.Squadrons.Add(filler);
        model.MoreCommand.Execute(null);
        model.RebaseCommand.Execute(null);
        row = model.RebaseRows.Single(r => r.Key == key);
        Assert.True(model.Count > 1 && row.Room == "room 1" && row.RoomShort && row.Reaches, $"{model.Count}: {row.Room}, {row.RoomShort}");
        row.Command.Execute(null);
        int theLimit = FieldLimits.Of(state.Base(key), sim.Catalog);
        Assert.True(model.RebaseGoEnabled && model.RebaseRoomWarnVisibility == Visibility.Visible && model.RebaseRoomWarn == FieldLimits.WouldBeOver(row.Field, theLimit - 1 + model.Count, theLimit), model.RebaseRoomWarn);

        // Fewer picked: it fits, the amber and the line go, as the number changes.
        while (model.Count > 1)
            model.LessCommand.Execute(null);
        Assert.True(!row.RoomShort && model.RebaseRoomWarnVisibility == Visibility.Collapsed, $"{model.Count}: {row.RoomShort}, {model.RebaseRoomWarn}");
        model.RebaseBackCommand.Execute(null);
        Assert.True(model.RebaseRoomWarn == "", "gone with the list");

        // Past its limit: amber, not red, and how far.
        var more = new Squadron { Id = state.NextId(), Name = "More", SideId = side, BaseId = field.id };
        for (int i = 0; i < limit + 3 - based; i++)
            more.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = model.SelectedType, Status = AirframeStatus.Ready });
        state.Squadrons.Add(more);
        var over = new AirOpsViewModel(sim, pictures, field, null, m => { });
        Ticks(over, 2);
        Assert.True(over.Kpis[0].Value == $"{limit + 3} / {limit}" && over.Kpis[0].Sub == "3 over the limit" && over.Kpis[0].Caution && !over.Kpis[0].Warn, $"{over.Kpis[0].Value}, {over.Kpis[0].Sub}");
    }

    // The field: our airfield with the most types, a KC-10 squadron added if it has none.
    private static BaseDefinition Field(CampaignSim sim)
    {
        CampaignState state = sim.State;
        BaseDefinition field = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId)
            .OrderByDescending(b => state.Squadrons.Where(s => s.BaseId == b.id && s.AirliftOf == null).SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct().Count())
            .ThenBy(b => b.id, StringComparer.Ordinal).First();
        if (!state.Squadrons.Any(s => s.BaseId == field.id && s.Airframes.Any(a => a.UnitIni == Tanker)))
        {
            var tankers = new Squadron { Id = state.NextId(), Name = "Test Tankers", SideId = state.PlayerSideId, BaseId = field.id };
            for (int i = 0; i < 2; i++)
                tankers.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = Tanker, Status = AirframeStatus.Ready, TankerFuelT = 90 });
            state.Squadrons.Add(tankers);
        }
        state.StockOf(field.id).JetFuelT += 5000;
        return field;
    }

    private static List<Airframe> Of(CampaignState state, BaseDefinition field, string type) =>
        state.Squadrons.Where(s => s.BaseId == field.id && s.AirliftOf == null && state.IsPlayerSide(s.SideId)).SelectMany(s => s.Airframes).Where(a => a.UnitIni == type).ToList();

    private static string FieldLineOf(CampaignState state, BaseDefinition field, string type)
    {
        List<Airframe> all = Of(state, field, type);
        int N(AirframeStatus s) => all.Count(a => a.Status == s);
        return AirOpsList.FieldLine(all.Count, N(AirframeStatus.Ready), N(AirframeStatus.Arming) + N(AirframeStatus.Armed), N(AirframeStatus.Airborne), N(AirframeStatus.Maintenance));
    }

    private static string TypeKey(AirTypeRow row) => row.Key;
    private static AirTypeRow TypeRow(AirOpsViewModel model, string type) => model.Types.Single(t => t.Key == type);
    private static FlightRow Line(AirOpsViewModel model, string key) => model.FlightLine.SingleOrDefault(r => r.Key == key);

    public static void TheFieldsWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        BaseDefinition field = Field(sim);
        // ((1.0.1, the new starting air forces: two of a type at most fields) The field's fighters (an air-to-air loadout, the most
        // ready) brought to eight ready with their stores, as the scene was written, before the window opens.)
        string fighterType = state.Squadrons.Where(s => s.BaseId == field.id && SquadronRule.Pooled(s) && s.SideId == state.PlayerSideId).SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct()
            .Where(t => sim.Catalog.Aircraft(t).Loadouts.Any(l => sim.Alerts.AirToAir(t, l.Name))).OrderByDescending(t => Of(state, field, t).Count(a => a.Status == AirframeStatus.Ready)).ThenBy(t => t, StringComparer.Ordinal).First();
        Squadron squad = state.Squadrons.First(s => s.BaseId == field.id && SquadronRule.Pooled(s) && s.SideId == state.PlayerSideId && s.Airframes.Any(a => a.UnitIni == fighterType));
        int brought = 0;
        for (; Of(state, field, fighterType).Count(a => a.Status == AirframeStatus.Ready) < 8; brought++)
            squad.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = fighterType, Status = AirframeStatus.Ready });
        Logistics.AddAircraftStores(Logistics.TargetFor(state, field.id), sim.Catalog, sim.Catalog.Aircraft(fighterType), brought);
        Logistics.AddAircraftStores(state.StockOf(field.id), sim.Catalog, sim.Catalog.Aircraft(fighterType), brought);
        var pictures = new Pictures();
        var shown = new List<Mover>();
        var model = new AirOpsViewModel(sim, pictures, field, null, shown.Add);
        Ticks(model, 2);
        Assert.True(model.Title == $"{field.name} · AIR OPS" && model.Name == field.name && model.Context.StartsWith("Airfield · ") && !model.IsCarrier, $"the header: {model.Title} / {model.Context}");
        Assert.True(model.Kpis.Select(k => k.Key).SequenceEqual(new[] { "BASED", "READY", "RUNWAY" }) && model.Kpis[2].Value == "open", $"the KPIs: {string.Join(", ", model.Kpis.Select(k => k.Key + " " + k.Value))}");
        List<string> types = state.Squadrons.Where(s => s.BaseId == field.id && s.AirliftOf == null && state.IsPlayerSide(s.SideId)).SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct().ToList();
        Assert.True(types.Count >= 2 && model.Types.Count == types.Count && model.Types.All(t => t.Command != null && t.Profile != null || t.Placeholder == "AIR"), $"a row a type ({model.Types.Count} of {types.Count})");
        // One squadron a type: the rule held at the start.
        Assert.True(types.All(t => state.Squadrons.Count(s => s.BaseId == field.id && SquadronRule.Pooled(s) && s.SideId == state.PlayerSideId && s.Airframes.Any(a => a.UnitIni == t)) == 1), "one squadron a type here");
        foreach (string type in types)
            Assert.True(TypeRow(model, type).Line == FieldLineOf(state, field, type), $"{type}: {TypeRow(model, type).Line}");
        Assert.True(TypeRow(model, Tanker).Tanker.StartsWith("tanker · ") && TypeRow(model, Tanker).TankerVisibility == Visibility.Visible, $"the tanker's line: {TypeRow(model, Tanker).Tanker}");
        Idle(model, pictures, "opened");

        // Every type picked, every loadout card.
        foreach (string type in types)
        {
            TypeRow(model, type).Command.Execute(null);
            Assert.True(model.SelectedType == type && TypeRow(model, type).Selected && model.Types.Count(t => t.Selected) == 1 && model.LoadoutHead == $"LOADOUT · {sim.Catalog.DisplayName(type)}",
                        $"{type} picked: {model.LoadoutHead}");
            AircraftSpec spec = sim.Catalog.Aircraft(type);
            // ((1.0.1, the new starting air forces) The field with the most types is now Andersen, the B-52G among them: AIR OPS lists the
            // loadouts in service by the campaign's date (LoadoutSpec.InService), as the window does.)
            Assert.True(model.Loadouts.Select(c => c.Name).SequenceEqual(spec.Loadouts.Where(l => l.InService(state.Now.Year)).Select(l => l.Name)), $"{type}: its loadouts");
            foreach (LoadoutCard card in model.Loadouts.ToList())
            {
                card.Command.Execute(null);
                LoadoutSpec l = spec.Loadout(card.Name);
                int armable = sim.Logistics.CanArm(field.id, l, AirOpsList.MostCounted);
                Assert.True(card.Selected && model.SelectedLoadout == card.Name && card.Range == AirOpsList.RangeLine(spec, spec.RangeNm(l), false)
                            && card.Weapons == AirOpsList.WeaponsLine(sim.Catalog, l) && card.Arms == AirOpsList.ArmsLine(armable, false, true, null) && card.Short == armable < Math.Max(1, model.Count),
                            $"{type} {card.Name}: {card.Range} / {card.Weapons} / {card.Arms}");
            }
            if (model.ReferenceVisibility == Visibility.Visible)
            {
                model.ReferenceCommand.Execute(null);
                Assert.True(pictures.Opened.Last() == type, "the unit reference");
            }
        }
        // ((1.0.1 loadouts, players: AIR OPS offered loadouts the battle's deck panel hides) A loadout dated after the campaign's year
        // (LoadoutDate_<name>) is not offered; one of its year is.)
        LoadoutSpec dated = sim.Catalog.Aircraft(types[0]).Loadouts.Last();
        try
        {
            dated.Year = state.Now.Year + 1;
            TypeRow(model, types[1]).Command.Execute(null);
            TypeRow(model, types[0]).Command.Execute(null);
            Assert.True(model.Loadouts.All(c => c.Name != dated.Name), $"{types[0]} {dated.Name} of {dated.Year}: not offered in {state.Now.Year}");
            dated.Year = state.Now.Year;
            TypeRow(model, types[1]).Command.Execute(null);
            TypeRow(model, types[0]).Command.Execute(null);
            Assert.True(model.Loadouts.Any(c => c.Name == dated.Name), $"{types[0]} {dated.Name} of {dated.Year}: offered");
        }
        finally
        {
            dated.Year = 0;
        }
        // A fighter with an air-to-air loadout, the most ready.
        string fighter = types.Where(t => sim.Catalog.Aircraft(t).Loadouts.Any(l => sim.Alerts.AirToAir(t, l.Name)))
            .OrderByDescending(t => Of(state, field, t).Count(a => a.Status == AirframeStatus.Ready)).First();
        string aa = sim.Catalog.Aircraft(fighter).Loadouts.First(l => sim.Alerts.AirToAir(fighter, l.Name)).Name;
        TypeRow(model, fighter).Command.Execute(null);
        model.Loadouts.Single(c => c.Name == aa).Command.Execute(null);
        int ready = Of(state, field, fighter).Count(a => a.Status == AirframeStatus.Ready);
        Assert.True(ready >= 6, $"(the fighters ready: {ready})");
        Assert.True(model.Count == 4 && model.CountText == "4" && model.OfReady == $"of {ready} ready", $"the stepper: {model.CountText} {model.OfReady}");
        model.MostCommand.Execute(null);
        Assert.True(model.Count == ready, "max");
        model.LessCommand.Execute(null);
        Assert.True(model.Count == ready - 1, "−");
        for (int i = 0; i < 40; i++)
            model.LessCommand.Execute(null);
        Assert.True(model.Count == 1, "at least one");
        model.MoreCommand.Execute(null);
        Assert.True(model.Count == 2 && model.CountText == "2", "+");
        Assert.True(model.Callsigns.Count == 8 && model.SelectedCallsign == model.Callsigns[0], "the callsigns");
        model.SelectedCallsign = model.Callsigns[1];

        // ---- Held clock ----
        DateTime held = state.Now;
        // READY: two arming.
        string first = model.SelectedCallsign;
        model.ReadyCommand.Execute(null);
        PendingFlight arming = state.PendingFlights.Single(p => p.Callsign == first);
        FlightRow row = Line(model, $"p{arming.Id}");
        Assert.True(row != null && row.Tag == AirOpsList.Arming && row.Aircraft == AirOpsList.Count(sim.Catalog, 2, fighter) && row.Info == AirOpsList.PendingLine(arming, state.Now, null)
                    && row.Info.EndsWith(Durations.ReadyIn(arming.ReadyAt, state.Now)) && row.LaunchVisibility == Visibility.Visible && row.CancelVisibility == Visibility.Visible,
                    $"READY: {row?.Tag} {row?.Info}");
        Assert.True(TypeRow(model, fighter).Line == FieldLineOf(state, field, fighter) && TypeRow(model, fighter).Line.Contains(" · 2 arming"), $"the type line: {TypeRow(model, fighter).Line}");
        Assert.True(model.Kpis[1].Value == $"{Of(state, field, fighter).Count(a => a.Status == AirframeStatus.Ready) + types.Where(t => t != fighter).Sum(t => Of(state, field, t).Count(a => a.Status == AirframeStatus.Ready))}",
                    $"READY: {model.Kpis[1].Value}");
        Idle(model, pictures, "arming, the clock held");
        // Cancel it.
        row.CancelCommand.Execute(null);
        Assert.True(!state.PendingFlights.Contains(arming) && Line(model, $"p{arming.Id}") == null, "Cancel");
        // A maintenance countdown.
        Airframe tired = Of(state, field, fighter).First(a => a.Status == AirframeStatus.Ready);
        tired.Status = AirframeStatus.Maintenance;
        tired.Until = state.Now.AddMinutes(40);
        Ticks(model, 1);
        Squadron eagles = state.Squadrons.Single(s => s.Airframes.Contains(tired));
        FlightRow maintenance = Line(model, $"m{eagles.Id}:{fighter}");
        Assert.True(maintenance != null && maintenance.Tag == AirOpsList.Maintenance && maintenance.Info == "ready in 40 min" && maintenance.Aircraft == AirOpsList.Count(sim.Catalog, 1, fighter),
                    $"maintenance: {maintenance?.Info}");
        // A status alone changed (its time not): the type line and READY follow.
        Airframe away = Of(state, field, fighter).First(a => a.Status == AirframeStatus.Ready);
        away.Status = AirframeStatus.Airborne;
        Ticks(model, 1);
        Assert.True(TypeRow(model, fighter).Line == FieldLineOf(state, field, fighter) && TypeRow(model, fighter).Line.Contains(" · 1 airborne"), $"a status: {TypeRow(model, fighter).Line}");
        away.Status = AirframeStatus.Ready;
        Ticks(model, 1);
        // The runway struck.
        state.RunwayDamagedUntil[field.id] = state.Now.AddHours(5);
        Ticks(model, 1);
        Assert.True(model.Kpis[2].Value == "out" && model.Kpis[2].Sub == $"until {TimeText.At(state.Now.AddHours(5), state.Now)}" && model.Kpis[2].Warn && !model.LaunchEnabled
                    && model.BlockedVisibility == Visibility.Visible && model.Blocked.StartsWith(BaseStrikes.RunwayOutText(state, field.id)), $"runway out: {model.Kpis[2].Sub} / {model.Blocked}");
        model.LaunchCommand.Execute(null);
        Assert.True(model.Message == BaseStrikes.RunwayOutText(state, field.id) && !state.PendingFlights.Any(p => p.Callsign == model.SelectedCallsign), "LAUNCH refused, nothing armed");
        state.RunwayDamagedUntil.Remove(field.id);
        Ticks(model, 1);
        Assert.True(model.Kpis[2].Value == "open" && model.LaunchEnabled && model.BlockedVisibility == Visibility.Collapsed, "repaired");
        // ALERT: a line of two.
        model.AlertCommand.Execute(null);
        AlertLine line = state.AlertLines.Single(l => l.BaseId == field.id);
        AlertRow alert = model.Alerts.Single();
        Assert.True(model.AlertsVisibility == Visibility.Visible && model.AlertsCount == "1 line" && alert.Aircraft == AirOpsList.Count(sim.Catalog, 2, fighter) && alert.Loadout == aa
                    && alert.State == AirOpsList.AlertLine(sim.Alerts.Armed(line), sim.Alerts.Held(line)) && alert.Keep == "2" && alert.AutoVisibility == Visibility.Visible, $"the alert line: {alert.State}");
        alert.KeepUpCommand.Execute(null);
        Assert.True(line.Count == 3 && alert.Keep == "3" && alert.Aircraft == AirOpsList.Count(sim.Catalog, 3, fighter), "keep +");
        alert.KeepDownCommand.Execute(null);
        Assert.True(line.Count == 2 && alert.Keep == "2", "keep −");
        alert.Auto[0].Command.Execute(null);
        Assert.True(line.AutoIntercept && alert.Auto[0].On && !alert.Auto[1].On && alert.SendVisibility == Visibility.Visible, "auto intercept on");
        alert.SendDownCommand.Execute(null);
        Assert.True(line.SendPerRaid == 1 && alert.Send == "1", "send −");
        alert.SendUpCommand.Execute(null);
        Assert.True(line.SendPerRaid == 2 && alert.Send == "2", "send +");
        alert.Auto[1].Command.Execute(null);
        Assert.True(!line.AutoIntercept && alert.SendVisibility == Visibility.Collapsed, "auto intercept off");
        Idle(model, pictures, "the alert line");
        // LAUNCH: two take off when armed.
        model.MoreCommand.Execute(null);
        model.LessCommand.Execute(null);
        string viper = model.SelectedCallsign;
        model.LaunchCommand.Execute(null);
        PendingFlight going = state.PendingFlights.Single(p => p.Callsign == viper);
        Assert.True(going.LaunchWhenReady && Line(model, $"p{going.Id}").LaunchVisibility == Visibility.Collapsed && Line(model, $"p{going.Id}").Info.Contains("launches when armed"),
                    $"LAUNCH: {Line(model, $"p{going.Id}").Info}");
        Assert.True(state.Now == held, "(the clock held)");

        // ---- The clock running ----
        int before = model.Builds;
        Run(sim, 4);
        Ticks(model, 1);
        Assert.True(maintenance.Info == "ready in 36 min" && model.Builds > before, $"the countdown: {maintenance.Info}");
        for (int i = 0; i < 40 && !state.Flights.Any(f => f.Name == viper); i++)
        {
            Run(sim, 2);
            Ticks(model, 1);
        }
        Flight flight = state.Flights.Single(f => f.Name == viper);
        Ticks(model, 1);
        FlightRow up = Line(model, $"f{flight.Id}");
        Assert.True(up != null && up.Tag == AirOpsList.Airborne && up.Aircraft == $"{viper} · {AirOpsList.Count(sim.Catalog, 2, fighter)}"
                    && up.Info.EndsWith($"fuel {100 * flight.FuelNm / flight.MaxFuelNm:N0} %") && up.ShowVisibility == Visibility.Visible, $"airborne: {up?.Info}");
        up.ShowCommand.Execute(null);
        Assert.True(shown.Single() == flight, "Show");
        // The alert line's two armed in time.
        for (int i = 0; i < 40 && sim.Alerts.Armed(line) < 2; i++)
        {
            Run(sim, 4);
            Ticks(model, 1);
        }
        Ticks(model, 1);
        Assert.True(alert.State == "2 armed", $"the line armed: {alert.State}");
        // ((Q2.2) An alert line's flight: Launch, never Cancel (the line would arm them again: Delete stands them down).)
        // ((1.0.1 relief, players: "no button to cancel arming") Its button reads Delete, the line's own way out.)
        List<FlightRow> lineRows = state.PendingFlights.Where(p => p.AlertLineId == line.Id).Select(p => Line(model, $"p{p.Id}")).ToList();
        Assert.True(lineRows.Count > 0 && lineRows.All(r => r != null && r.CancelVisibility == Visibility.Visible && r.CancelLabel == "Delete" && r.CancelTip.StartsWith("Delete the alert line")
                                                            && r.LaunchVisibility == Visibility.Visible && r.Info.Contains("alert line · ")),
                    "the alert line's flight: Launch, and Delete, not Cancel");
        // ((Q2.2, item 7) A callsign taken elsewhere, the flights' counts the same: no longer offered.)
        string offered = model.Callsigns.Last();
        PendingFlight someone = state.PendingFlights.First(p => p.AlertLineId == line.Id);
        string had = someone.Callsign;
        someone.Callsign = offered;
        Ticks(model, 1);
        Assert.True(!model.Callsigns.Contains(offered), $"{offered} taken: not offered");
        someone.Callsign = had;
        Ticks(model, 1);
        // Its flight on a relieved CAP.
        Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(state.Position(field), 90, 60), relieved: true) == null, "a relieved CAP");
        Ticks(model, 1);
        ReliefStation station = state.ReliefStations.Single(s => s.BaseId == field.id);
        ReliefRow relief = model.Reliefs.Single();
        Assert.True(model.ReliefsVisibility == Visibility.Visible && model.ReliefsCount == "1 station" && relief.Info == sim.Reliefs.Describe(station)
                    && relief.Aircraft == AirOpsList.Count(sim.Catalog, 2, fighter), $"the relief: {relief.Info}");
        // Held: the fuel shown as the flight burns it, only once a whole percent changes.
        DateTime pause = state.Now;
        Ticks(model, 1);
        int builds = model.Builds;
        flight.FuelNm = flight.MaxFuelNm * 0.555;
        Ticks(model, 1);
        // ((Q2.2) Only the timed parts redone for a fuel step, not the types, loadouts and callsigns.)
        Assert.True(up.Info.EndsWith("fuel 56 %") && state.Now == pause && model.Builds == builds + 1 && model.LastBuilt == "times", $"the fuel: {up.Info} ({model.LastBuilt})");
        flight.FuelNm = flight.MaxFuelNm * 0.558;
        Ticks(model, 1);
        Assert.True(model.Builds == builds + 1, "under a whole percent: nothing made");
        Idle(model, pictures, "airborne, relieved");
        relief.StopCommand.Execute(null);
        Assert.True(state.ReliefStations.Count(s => s.BaseId == field.id) == 0 && model.ReliefsVisibility == Visibility.Collapsed, "Stop");
        alert.DeleteCommand.Execute(null);
        Assert.True(!state.AlertLines.Contains(line) && model.AlertsVisibility == Visibility.Collapsed, "Delete");
        // Arming to armed, then Launch from the flight line.
        model.ReadyCommand.Execute(null);
        PendingFlight held2 = state.PendingFlights.Last(p => p.SquadronId == eagles.Id && p.AlertLineId == 0 && !p.LaunchWhenReady);
        for (int i = 0; i < 60 && held2.ReadyAt > state.Now; i++)
        {
            Run(sim, 2);
            Ticks(model, 1);
        }
        Ticks(model, 1);
        FlightRow armedRow = Line(model, $"p{held2.Id}");
        Assert.True(armedRow.Tag == AirOpsList.Armed && armedRow.Info.EndsWith(" · armed"), $"armed: {armedRow.Tag} {armedRow.Info}");
        armedRow.LaunchCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(!state.PendingFlights.Contains(held2) && state.Flights.Any(f => f.Name == held2.Callsign), "Launch from the line");
        for (int i = 0; i < 6; i++)
        {
            Run(sim, 4);
            Ticks(model, 2);
        }
        NothingLogged("the field's window");

        // ---- Closed while the campaign runs on, reopened with a type preselected ----
        Run(sim, 30);
        var again = new AirOpsViewModel(sim, pictures, field, Tanker, shown.Add);
        Ticks(again, 2);
        Assert.True(again.SelectedType == Tanker && TypeRow(again, Tanker).Selected, "reopened with the KC-10 preselected");
        var other = new AirOpsViewModel(sim, pictures, field, "no_such_type", shown.Add);
        Ticks(other, 2);
        Assert.True(other.SelectedType == TypeKey(other.Types[0]), "a type not here: ignored, the first");
        Idle(again, pictures, "reopened");
        NothingLogged("reopened");
    }

    // A carrier group of two carriers: the second brought into the first's group at sea.
    private static (TaskForce Group, Hull First, Hull Second) TwoCarriers(CampaignSim sim)
    {
        CampaignState state = sim.State;
        var groups = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && sim.Deck.Carriers(t).Count > 0).OrderBy(t => t.Id).ToList();
        Assert.True(groups.Count >= 2, $"(two carrier groups: {groups.Count})");
        TaskForce group = groups[0];
        Hull second = sim.Deck.Carriers(groups[1])[0];
        groups[1].Ships.Remove(second);
        group.Ships.Add(second);
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.LeavingPortUntil = default;
        group.Route.Clear();
        return (group, sim.Deck.Carriers(group)[0], second);
    }

    public static void TheCarriersWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        var (group, first, second) = TwoCarriers(sim);
        Run(sim, 10);
        var pictures = new Pictures();
        var shown = new List<Mover>();
        var model = new AirOpsViewModel(sim, pictures, group, null, null, shown.Add);
        Ticks(model, 2);
        Assert.True(model.IsCarrier && model.Title == $"{first.Name} · air ops" && model.ProfileVisibility == Visibility.Visible && model.Context.StartsWith("Carrier · ")
                    && model.CarriersVisibility == Visibility.Visible && model.Carriers.Count == 2 && model.Carriers[0].On, $"the header: {model.Title} / {model.Context}");
        Assert.True(model.Kpis.Select(k => k.Key).SequenceEqual(new[] { "DECK", "ABOARD", "MAGAZINE" }) && model.AlertVisibility == Visibility.Collapsed, "her KPIs, no ALERT");
        List<CarrierAir.DeckType> wing = sim.Deck.Wing(first);
        Assert.True(model.Types.Count == wing.Count && wing.All(w => TypeRow(model, w.Type).Line == AirOpsList.DeckLines(w).Line), "her wing by type");
        CarrierAir.DeckType helo = wing.FirstOrDefault(w => !w.Flies);
        Assert.True(helo != null, "(her helicopters)");
        if (helo != null)
        {
            AirTypeRow heloRow = TypeRow(model, helo.Type);
            Assert.True(!heloRow.Flies && heloRow.Opacity < 1 && heloRow.Line == $"{helo.Aboard} · battles only" + (helo.Lost > 0 ? $" · {helo.Lost} open" : "") && heloRow.Tip != null, $"the helicopters greyed: {heloRow.Line}");
            heloRow.Command.Execute(null);
            Assert.True(model.SelectedType != helo.Type, "never picked");
        }
        ShipSpec spec = sim.Catalog.Ship(first.UnitIni);
        var (deckValue, deckSub) = AirOpsList.Deck(sim.Deck.CycleUsed(first), CarrierAir.CycleOf(first), sim.Deck.NextPlace(first), state.Now);
        Assert.True(model.Kpis[0].Value == deckValue && model.Kpis[0].Sub == deckSub, $"DECK {model.Kpis[0].Value} / {model.Kpis[0].Sub}");
        Idle(model, pictures, "a carrier opened");
        // Every type and loadout.
        foreach (CarrierAir.DeckType w in wing.Where(w => w.Flies))
        {
            TypeRow(model, w.Type).Command.Execute(null);
            Assert.True(model.SelectedType == w.Type && model.OfReady == $"of {sim.Deck.Launchable(first, w.Type)} launchable", $"{w.Type}: {model.OfReady}");
            // ((1.0.1 clean-up: stale since package 4 regenerated the snapshots with the aircraft loadouts' years) Only those in
            // service by the campaign's year, as AIR OPS lists them (1.0.1 loadouts): an A-7E's SEADAdvanced (1988) not in 1985.)
            List<LoadoutSpec> loadouts = CarrierAir.Loadouts(sim.Catalog, w.Type, spec, state.Now.Year).OrderBy(l => CarrierAir.StoresMissing(sim.Catalog, spec, first, l).Count > 0).ToList();
            Assert.True(model.Loadouts.Select(c => c.Name).SequenceEqual(loadouts.Select(l => l.Name)), $"{w.Type}: its deck loadouts, those she lacks stores for last");
            foreach (LoadoutCard card in model.Loadouts.ToList())
            {
                card.Command.Execute(null);
                LoadoutSpec l = loadouts.Single(x => x.Name == card.Name);
                Assert.True(card.Selected && card.Range == AirOpsList.RangeLine(sim.Catalog.Aircraft(w.Type), sim.Deck.DeckRangeNm(first, w.Type, l), true), $"{card.Name}: {card.Range}");
            }
        }
        // ---- Held clock: the deck cycle, the magazine ----
        CarrierAir.DeckType jets = wing.Where(w => w.Flies).OrderByDescending(w => w.Launchable).First();
        TypeRow(model, jets.Type).Command.Execute(null);
        string loadout = model.Loadouts.First(c => !c.Arms.StartsWith("her magazine holds no")).Name;
        model.Loadouts.Single(c => c.Name == loadout).Command.Execute(null);
        string callsign = model.SelectedCallsign;
        int count = model.Count;
        model.ReadyCommand.Execute(null);
        PendingFlight pending = state.PendingFlights.Single(p => p.Callsign == callsign);
        Assert.True(pending.CarrierHullId == first.Id && model.Kpis[0].Value == $"{count} of {CarrierAir.CycleOf(first)}" && model.FlightNote == $"Deck cycle: {count} of {CarrierAir.CycleOf(first)} used",
                    $"the deck cycle: {model.Kpis[0].Value} / {model.FlightNote}");
        FlightRow arming = Line(model, $"p{pending.Id}");
        Assert.True(arming.Tag == AirOpsList.Arming && arming.Info == AirOpsList.PendingLine(pending, state.Now, null), $"arming: {arming.Info}");
        bool counted = CarrierWings.Capacity(spec, first) != null;
        if (counted)
        {
            first.Wing.Points *= 0.5;
            Ticks(model, 1);
            Assert.True(model.Kpis[2].Value == $"{CarrierWings.MagazineLevel(spec, first) * 100:0} %", $"the magazine: {model.Kpis[2].Value}");
        }
        else
            Assert.True(model.Kpis[2].Value == "not counted", "not counted");
        Idle(model, pictures, "arming aboard");
        arming.CancelCommand.Execute(null);
        Assert.True(!state.PendingFlights.Contains(pending) && model.Kpis[0].Value.StartsWith("0 of "), "Cancel: her place back");
        // ((Q2.2) Her deck closed by the weather (sea state 8): the block and DECK red, from the next minute.)
        sim.Weather.Sample = (p, utc) => new WeatherSample { SeaState = 8 };
        Run(sim, 2);
        Ticks(model, 1);
        string closed = sim.Weather.DeckClosedText(first.Id);
        Assert.True(closed != null && model.Blocked == closed + "." && model.BlockedVisibility == Visibility.Visible && model.Kpis[0].Warn && model.Kpis[0].Tip == closed + ".",
                    $"the deck closed: {model.Blocked}");
        sim.Weather.Sample = (p, utc) => default;
        Run(sim, 2);
        Ticks(model, 1);
        Assert.True(model.BlockedVisibility == Visibility.Collapsed && !model.Kpis[0].Warn, "open again");
        // The carrier switch: the title follows, the selection isn't reset each tick.
        model.Carriers[1].Command.Execute(null);
        Ticks(model, 3);
        Assert.True(model.Title == $"{second.Name} · air ops" && model.Name == second.Name && model.Carriers[1].On && !model.Carriers[0].On
                    && model.Types.Count == sim.Deck.Wing(second).Count, $"switched: {model.Title}");
        Idle(model, pictures, "the second carrier");
        model.Carriers[0].Command.Execute(null);
        Ticks(model, 1);
        TypeRow(model, jets.Type).Command.Execute(null);
        model.Loadouts.Single(c => c.Name == loadout).Command.Execute(null);
        // LAUNCH, airborne; a relieved CAP off her.
        string launched = model.SelectedCallsign;
        model.LaunchCommand.Execute(null);
        for (int i = 0; i < 40 && !state.Flights.Any(f => f.Name == launched); i++)
        {
            Run(sim, 2);
            Ticks(model, 1);
        }
        Flight flight = state.Flights.Single(f => f.Name == launched);
        Ticks(model, 1);
        FlightRow up = Line(model, $"f{flight.Id}");
        Assert.True(up != null && up.Tag == AirOpsList.Airborne && up.Info.EndsWith($"fuel {100 * flight.FuelNm / flight.MaxFuelNm:N0} %"), $"airborne: {up?.Info}");
        up.ShowCommand.Execute(null);
        Assert.True(shown.Single() == flight, "Show");
        if (CarrierAir.MayCap(sim.Catalog, flight.UnitIni))
        {
            Assert.True(sim.Missions.Cap(flight, GeoPoint.Offset(group.Position, 45, 60), relieved: true) == null, "a relieved CAP");
            Ticks(model, 1);
            ReliefStation station = state.ReliefStations.Single(s => s.CarrierHullId == first.Id);
            Assert.True(model.Reliefs.Single().Info == sim.Reliefs.Describe(station) && model.ReliefsCount == "1 station", $"her relief: {model.Reliefs.Single().Info}");
            model.Reliefs.Single().StopCommand.Execute(null);
            Assert.True(!state.ReliefStations.Contains(station), "Stop");
        }
        // A flight landed aboard: cooling.
        sim.Air.LandAboard(flight);
        Ticks(model, 1);
        FlightRow cooling = Line(model, $"c{flight.UnitIni}");
        Assert.True(cooling != null && cooling.Tag == AirOpsList.Cooling && cooling.Info.StartsWith("back aboard · launchable in "), $"cooling: {cooling?.Info}");
        for (int i = 0; i < 6; i++)
        {
            Run(sim, 4);
            Ticks(model, 2);
        }
        NothingLogged("the carrier's window");
        // Reopened; then gone: both carriers out of the group.
        var again = new AirOpsViewModel(sim, pictures, group, second, null, shown.Add);
        Ticks(again, 2);
        Assert.True(again.Title == $"{second.Name} · air ops" && !again.Gone, "reopened on the second");
        Idle(again, pictures, "reopened");
        group.Ships.Remove(second);
        Ticks(again, 2);
        Assert.True(!again.Gone && again.Title == $"{first.Name} · air ops", "the second gone: the first shown");
        group.Ships.Remove(first);
        Assert.True(again.Gone, "no carrier left: gone (CampaignUI closes it)");
        Ticks(again, 2);
        NothingLogged("gone");
    }

    // ((Q2.2) The Shipyard's squadron choice never shows for the player: at the field an aircraft class joins, two squadrons
    // of its type (an older save's second, a carrier's wing ashore) and still no choice, the one its delivery joins offered.
    public static void TheShipyardShowsNoSquadronChoice()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var pictures = new Pictures();
        var model = new ProcurementViewModel(sim, pictures);
        model.Refresh();
        model.Tabs.Items[1].Command.Execute(null);
        model.Refresh();
        ShipyardRow row = model.Groups.SelectMany(g => g.Rows).First(r => r.Entry.aircraft && sim.Shipyards.JoinsAt(r.Entry, null) != null);
        BaseDefinition field = sim.Shipyards.JoinsAt(row.Entry, null);
        foreach (string name in new[] { "Old split", "Wing ashore" })
        {
            var squadron = new Squadron { Id = state.NextId(), Name = name, SideId = state.PlayerSideId, BaseId = field.id, DetachedFromHullId = name == "Wing ashore" ? 1 : 0 };
            for (int i = 0; i < 2; i++)
                squadron.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = row.Entry.unit, Status = AirframeStatus.Ready });
            state.Squadrons.Add(squadron);
        }
        row.SelectCommand.Execute(null);
        model.Refresh();
        Assert.True(model.Selected == row.Entry && model.SquadronChoices.Count == 0 && model.SquadronChoicesVisibility == Visibility.Collapsed
                    && sim.Shipyards.SquadronsFor(row.Entry).Single() == SquadronRule.TypeAt(state, field.id, state.PlayerSideId, row.Entry.unit), "no squadron choice");
        NothingLogged("the Shipyard");
    }

    // ((Q2.2) The base window's row for a squadron opens AIR OPS with its type: CampaignUI passes `type`.)
    public static void TheBaseWindowsRowPassesItsType()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = File.ReadAllText(Path.Combine(repo, "src", "UI", "CampaignUI.cs"));
        int screen = ui.IndexOf("_baseScreen = new BaseScreenViewModel(", StringComparison.Ordinal);
        Match lambda = Regex.Match(ui.Substring(Math.Max(0, screen)), @"type\s*=>\s*\{[^}]*ShowAirOps\(field, type\);", RegexOptions.Singleline);
        Assert.True(screen >= 0 && lambda.Success && lambda.Index < 800, "the base window's AIR OPS lambda passes its type to ShowAirOps");
        Assert.True(Regex.IsMatch(ui, @"private void ShowAirOps\(BaseDefinition b, string unitIni\)") && ui.Contains("new AirOpsViewModel(_sim, UI.Strategy.FleetPictures.Game, b, unitIni,"),
                    "ShowAirOps hands the type to the view model");
    }

    // ---- The window parsed and laid out ----

    private static string WindowXaml()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("AirOps.xaml"), Read);
    }

    // 1100 x 760 at 1080p; at 150 % UI scale the room under the top bar (1080 / 1.5 less the top bar and the window's strip, about 600).
    private static readonly double[] Heights = { 760, 1080 / 1.5 - 58 - 62 };

    private static void LayOut(AirOpsViewModel model, string xaml, string what)
    {
        foreach (double height in Heights)
        {
            model.ViewHeight = height;
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize((int)AirOpsList.Width, (int)height);
            double time = 0;
            Ticks(model, 1);
            Layout.Settle(view, root, ref time);
            string where = $"{what} at {AirOpsList.Width} x {height:0}";
            Assert.True(Math.Abs(root.ActualWidth - AirOpsList.Width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
            Layout.Check(root, where);
            List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
            Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "LinesScroll", "LoadoutScroll", "TypesScroll" })
                        && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)), $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
            foreach (ScrollViewer scroll in scrolls)
            {
                Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= AirOpsList.Width + 1 && corner.Y + scroll.ActualHeight <= height + 1 && scroll.ActualHeight > (scroll.Name == "LinesScroll" ? 30 : 150),
                            $"{where}: {scroll.Name} at {corner.X:0},{corner.Y:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0} ("
                            + string.Join(", ", scrolls.Select(s => $"{s.Name} {s.TranslatePoint(new Point(0, 0), root).Y:0}+{s.ActualHeight:0}")) + ")");
            }
            Button launch = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.LaunchCommand);
            Assert.True(Layout.Shown(launch) && launch.ActualHeight >= 23, $"{where}: LAUNCH shown");
            // ((1.0.1 frontSupport, item 8) How many, Callsign and the buttons fixed below the loadout
            // list: none of them inside its scroll.)
            ScrollViewer loadouts = scrolls.Single(s => s.Name == "LoadoutScroll");
            Assert.True(!Layout.Descendants(loadouts).Contains(launch) && launch.TranslatePoint(new Point(0, 0), root).Y >= loadouts.TranslatePoint(new Point(0, 0), root).Y + loadouts.ActualHeight - 1,
                        $"{where}: the buttons below the loadouts' scroll, not in it");
            // ((2c) The red line (here the runway out, or her deck closed) with them, in the fixed block under the buttons.)
            if (model.BlockedVisibility == Visibility.Visible)
            {
                TextBlock red = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == model.Blocked && Layout.Shown(t));
                Assert.True(!Layout.Descendants(loadouts).Contains(red) && red.TranslatePoint(new Point(0, 0), root).Y > launch.TranslatePoint(new Point(0, 0), root).Y
                            && red.TranslatePoint(new Point(0, 0), root).Y + red.ActualHeight <= height + 1, $"{where}: the red line under the buttons, fixed and shown");
            }
        }
    }

    // Keep map delivery separate from the next panel refresh to exercise stale controls.
    private sealed class SharedAir
    {
        internal readonly AirOpsViewModel Owner, Client;
        internal readonly List<MapRequest> Sent = new();
        internal readonly CampaignSim Guest;
        private readonly CampaignLink _link;
        private readonly MapClient _seat = new(() => 0);
        private readonly MapUpdates _updates = new();
        private readonly GuestProjection _projection = new();

        internal SharedAir(CampaignSim host, CampaignSim guest, string field)
        {
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            Guest = guest;
            guest.GuestView = true;
            guest.RemoteSeat = _seat;
            guest.SubmitOrder = r =>
            {
                Assert.True(_seat.Pending.Track(r, 0), "one request per source");
                Sent.Add(GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(r)));
            };
            _link = new CampaignLink(host, () => 0);
            Present();
            Owner = new AirOpsViewModel(host, new Pictures(), host.State.Base(field), null, _ => { });
            Client = new AirOpsViewModel(guest, new Pictures(), guest.State.Base(field), null, _ => { });
            Ticks(Owner, 2);
            Ticks(Client, 2);
        }

        internal void Accept()
        {
            var result = _link.Handle(Sent.Last(), "Map");
            Assert.True(result.Error == null, result.Error ?? "accepted");
            _seat.Pending.Receive(result);
        }

        internal string Refusal()
        {
            var result = _link.Handle(Sent.Last(), "Map");
            Assert.True(result.Error != null, "expected the host to refuse the flight");
            _seat.Pending.Receive(result);
            Present();
            return result.Error;
        }

        internal void Present(Action refresh = null)
        {
            var wire = _updates.Publish(_link.Capture("Map", true, 0));
            Assert.True(_seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(wire))), "map");
            _projection.Apply(Guest, _seat.Frame);
            refresh?.Invoke();
            Assert.True(_seat.Displayed(_seat.Frame), "guest presentation");
            _seat.Pending.Tick(_seat.Frame, 0, _seat.PresentedSync, _ => { });
        }
    }

    public static void MultiplayerDispatchAndRebaseShowTheirActualSquadronsAtBothScales()
    {
        const string unit = "usaf_f-15c";
        var sim = TestWorld.NewSim();
        var s = sim.State;
        var field = s.Squadrons.First(q => q.SideId == s.PlayerSideId && q.BaseId == "kadena" && q.Airframes.Any(a => a.UnitIni == unit));
        string label = string.Concat(Enumerable.Repeat("Escadron régional de défense aérienne ", 4));
        field.Name = label + "A";
        int ready = 0;
        foreach (var other in s.Squadrons.Where(q => q.SideId == field.SideId && q.BaseId == field.BaseId))
            foreach (var a in other.Airframes.Where(a => a.UnitIni == unit))
            {
                a.Status = other == field && ++ready <= 4 ? AirframeStatus.Ready : AirframeStatus.Maintenance;
                a.Until = s.Now.AddDays(1);
            }
        var wing = new Squadron
        {
            Id = s.NextId(), Name = label + "B", SideId = field.SideId, BaseId = field.BaseId,
            DetachedFromHullId = s.TaskForces.First(g => g.SideId == field.SideId && g.Ships.Count > 0).Ships[0].Id
        };
        for (int n = 0; n < 6; ++n)
            wing.Airframes.Add(new Airframe { Id = s.NextId(), UnitIni = unit, Status = AirframeStatus.Ready });
        s.Squadrons.Add(wing);
        s.StockOf(field.BaseId).JetFuelT = 5000;
        var pair = new SharedAir(sim, TestWorld.NewSim(), field.BaseId);
        var xaml = WindowXaml();
        foreach (var active in new[] { sim, pair.Guest })
        {
            var model = new AirOpsViewModel(active, new Pictures(), active.State.Base(field.BaseId), unit, _ => { });
            Ticks(model, 2);
            Assert.True(model.Count == 4 && model.OfReady.EndsWith(wing.Name), "detachment has more launchable aircraft");
            foreach (double height in Heights)
            {
                model.ViewHeight = height;
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                root.DataContext = model;
                var view = GUI.CreateView(root);
                view.SetSize((int)AirOpsList.Width, (int)height);
                double time = 0;
                Layout.Settle(view, root, ref time);
                TextBlock Label(string value) => Layout.Descendants(root).OfType<TextBlock>()
                    .Single(t => t.Text == value && Layout.Shown(t));
                var more = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.MostCommand);
                var line = Label(model.OfReady);
                double at = more.TranslatePoint(new Point(0, 0), root).X;
                Assert.True(Layout.Shown(more) && more.IsEnabled && more.IsHitTestVisible && more.ActualWidth > 10 &&
                    at + more.ActualWidth <= root.ActualWidth + 1 && line.ActualWidth > 0 &&
                    line.TranslatePoint(new Point(0, 0), root).X + line.ActualWidth <= at + 1 &&
                    (string)line.ToolTip == model.OfReady, "source fits beside a usable max button");
                model.RebaseCommand.Execute(null);
                Layout.Settle(view, root, ref time);
                Assert.True(model.RebaseSource == "From " + field.Name, "only the permanent squadron can rebase");
                var source = Label(model.RebaseSource);
                Assert.True(source.ActualWidth > 40 && source.TranslatePoint(new Point(0, 0), root).X +
                    source.ActualWidth <= root.ActualWidth + 1 && (string)source.ToolTip == model.RebaseSource,
                    "the complete alternate source is accessible");
                model.RebaseBackCommand.Execute(null);
            }
            if (active == pair.Guest)
            {
                model.RebaseCommand.Execute(null);
                model.RebaseRows.First(r => r.Reaches && !r.Key.StartsWith("#", StringComparison.Ordinal)).Command.Execute(null);
                model.RebaseGoCommand.Execute(null);
                Assert.True(GuestProjection.Unpack<Decision>(pair.Sent.Single().Type).Id == field.Id, "send the named source");
                pair.Accept();
                pair.Present(model.Refresh);
                Assert.True(sim.State.PendingFlights.Any(p => p.SquadronId == field.Id && p.Rebase != null) &&
                    model.Message == "Rebase confirmed.", "host used the named source and confirmed it after the panel tick");
            }
        }
    }

    public static void MultiplayerPreparationCompletesEvenIfThePreferredSourceChangesDuringRedraw()
    {
        const string field = "kadena", type = "usaf_f-15c";
        var host = TestWorld.NewSim();
        var s = host.State;
        var source = s.Squadrons.First(q => q.SideId == s.PlayerSideId && q.BaseId == field && q.Airframes.Any(a => a.UnitIni == type));
        int ready = 0;
        foreach (var unit in s.Squadrons.Where(q => q.BaseId == field && q.SideId == source.SideId))
            foreach (var a in unit.Airframes.Where(a => a.UnitIni == type))
            {
                a.Status = unit == source && ++ready <= 4 ? AirframeStatus.Ready : AirframeStatus.Maintenance;
                a.Until = s.Now.AddDays(1);
            }
        var extra = new Squadron { Id = s.NextId(), SideId = source.SideId, BaseId = field, Name = "Second squadron" };
        for (int i = 0; i < 3; i++)
            extra.Airframes.Add(new Airframe { Id = s.NextId(), UnitIni = type, Status = AirframeStatus.Ready });
        s.Squadrons.Add(extra);
        var pair = new SharedAir(host, TestWorld.NewSim(), field);
        var panel = pair.Client;
        TypeRow(panel, type).Command.Execute(null);
        panel.Loadouts.Single(c => c.Name == "AirToAir").Command.Execute(null);
        Assert.True(panel.Count == 4 && panel.OfReady.EndsWith(source.Name), "larger pool originally selected");
        panel.ReadyCommand.Execute(null);
        Assert.True(panel.Message.Contains("Waiting") && pair.Sent.Single().Squadron == source.Id, "one request for the displayed squadron");
        pair.Accept();
        pair.Present(panel.Refresh);
        Assert.True(panel.OfReady.EndsWith(extra.Name) && panel.Message == "Flight order confirmed." &&
            pair.Guest.RemoteSeat.Pending.Feedback.Outstanding == 0 &&
            s.PendingFlights.Any(p => p.SquadronId == source.Id && p.Airframes.Count == 4),
            "changing the preferred source cannot hide the terminal receipt");
    }

    public static void MultiplayerCarrierDisplaysTheDeckRefusalOnBothSeats()
    {
        var host = NewSim();
        var (group, deck, _) = TwoCarriers(host);
        var jets = host.Deck.Wing(deck).Where(w => w.Flies).OrderByDescending(w => w.Launchable).First();
        deck.Launches.Add(new DeckLaunch { At = host.State.Now.AddMinutes(-20), Count = CarrierAir.CycleOf(deck) });
        var pair = new SharedAir(host, NewSim(), "kadena");
        AirOpsViewModel Panel(CampaignSim sim)
        {
            var copy = sim.State.TaskForces.Single(g => g.Id == group.Id);
            var panel = new AirOpsViewModel(sim, new Pictures(), copy, null, null, _ => { });
            Ticks(panel, 2);
            TypeRow(panel, jets.Type).Command.Execute(null);
            panel.Loadouts.First(c => !c.Arms.StartsWith("her magazine holds no")).Command.Execute(null);
            return panel;
        }
        var owner = Panel(host);
        var client = Panel(pair.Guest);
        int before = host.State.PendingFlights.Count;
        owner.LaunchCommand.Execute(null);
        client.LaunchCommand.Execute(null);
        string reason = pair.Refusal();
        Assert.True(reason.Contains("deck can launch 0 more") && reason.Contains("next place is free") &&
            client.Message == reason && owner.Message == reason && host.State.PendingFlights.Count == before,
            "both panels explain the same cycle limit without arming a flight");

        host.Weather.Sample = pair.Guest.Weather.Sample = (p, utc) => new WeatherSample { SeaState = 8 };
        host.State.Now = host.State.Now.AddHours(1);
        pair.Present();
        foreach (var panel in new[] { owner, client })
        {
            Ticks(panel, 2);
            Assert.True(!panel.LaunchEnabled && panel.ReadyEnabled && panel.Blocked.Contains("sea state 8"),
                "a closed deck permits preparation but not launch");
            panel.LaunchCommand.Execute(null);
        }
        Assert.True(host.State.PendingFlights.Count == before && pair.Sent.Count == 1,
            "clicks during the closure cannot reserve aircraft");

        host.Weather.Sample = (p, utc) => default;
        var pending = host.Deck.Prepare(deck, jets.Type, owner.Loadouts.First(c => c.Selected).Name,
            1, "Patrol", true, out string problem);
        Assert.True(pending != null, problem ?? "automatic deck launch queued");
        host.State.Now = pending.ReadyAt;
        host.Weather.Sample = (p, utc) => new WeatherSample { SeaState = 8 };
        host.Air.UpdateGround();
        pair.Present();
        foreach (var panel in new[] { owner, client })
        {
            Ticks(panel, 2);
            Assert.True(Line(panel, $"p{pending.Id}").Info.Contains("sea state 8"), "a weather hold explains the automatic launch delay");
        }
        host.Weather.Sample = (p, utc) => default;
        host.Air.UpdateGround();
        host.Air.UpdateGround();
        Assert.True(!host.State.PendingFlights.Contains(pending) && host.State.Flights.Count(f => f.CarrierHullId == deck.Id) == 1,
            "exactly one launch after the storm");
        group.PortId = "yokosuka";
        pair.Present();
        foreach (var panel in new[] { owner, client })
        {
            Ticks(panel, 2);
            Assert.True(!panel.ReadyEnabled && !panel.LaunchEnabled, "both seats can inspect but cannot arm in port");
            panel.ReadyCommand.Execute(null);
            Assert.True(panel.Message.Contains("in port"), "explain a stale prepare command");
        }
    }

    public static void MultiplayerLaunchReportsWeatherThatChangedInTransit()
    {
        var host = TestWorld.NewSim();
        var sq = host.State.Squadrons.First(q => q.Name == "18th TFW");
        var flight = host.Air.Prepare(sq, "usaf_f-15c", "AirToAir", 2, "Patrol", false, out _);
        var pair = new SharedAir(host, TestWorld.NewSim(), sq.BaseId);
        Line(pair.Client, $"p{flight.Id}").LaunchCommand.Execute(null);
        Assert.True(pair.Sent.Single().Action == "air-release", "guest requested takeoff");
        host.Weather.Sample = (p, utc) => new WeatherSample { Typhoon = true };
        string reason = pair.Refusal();
        Assert.True(reason == host.Weather.FieldClosedText(sq.BaseId) && pair.Client.Message == reason &&
            !flight.LaunchWhenReady && host.State.PendingFlights.Contains(flight),
            "the guest sees the closure and the armed flight stays in place");
    }

    public static void MultiplayerAnEarlierLaunchCannotHideASecondRowsRefusal()
    {
        var host = TestWorld.NewSim();
        var sq = host.State.Squadrons.First(s => s.Name == "18th TFW");
        var a = host.Air.Prepare(sq, "usaf_f-15c", "AirToAir", 1, "One", false, out _);
        var b = host.Air.Prepare(sq, "usaf_f-15c", "AirToAir", 1, "Two", false, out _);
        var pair = new SharedAir(host, TestWorld.NewSim(), sq.BaseId);
        var panel = pair.Client;
        Line(panel, $"p{a.Id}").LaunchCommand.Execute(null);
        var pending = Line(panel, $"p{a.Id}");
        Assert.True(!pending.LaunchEnabled && !pending.CancelEnabled, "waiting on this flight only");
        b.LaunchWhenReady = true;
        pair.Present();
        Line(panel, $"p{b.Id}").CancelCommand.Execute(null);
        string refusal = panel.Message;
        Assert.True(pair.Sent.Count == 1 && refusal.Contains("changed"), "second flight changed");
        pair.Accept();
        pair.Present();
        Assert.True(a.LaunchWhenReady && panel.Message == refusal, "late success cannot cover the more recent refusal");
    }

    public static void MultiplayerCancelChecksTheDisplayedFlightEvenWhenItsIdIsReused()
    {
        var host = TestWorld.NewSim();
        var sq = host.State.Squadrons.First(q => q.Name == "18th TFW");
        PendingFlight Prepare() => host.Air.Prepare(sq, "usaf_f-15c", "AirToAir", 2, "Patrol", false, out _);
        var first = Prepare();
        var pair = new SharedAir(host, TestWorld.NewSim(), sq.BaseId);
        FlightRow Row(AirOpsViewModel panel) => Line(panel, $"p{first.Id}");
        host.Air.Cancel(first);
        var replacement = Prepare();
        replacement.Id = first.Id;
        pair.Present();
        Row(pair.Owner).CancelCommand.Execute(null);
        Row(pair.Client).CancelCommand.Execute(null);
        Assert.True(pair.Sent.Count == 0 && host.State.PendingFlights.Contains(replacement),
            "neither stale control may stand down a replacement");
        Row(pair.Client).CancelCommand.Execute(null);
        Assert.True(pair.Sent.Single().Action == "air-cancel", "reviewed the new row");
        pair.Accept();
        pair.Present();
        Assert.True(!host.State.PendingFlights.Contains(replacement) &&
            pair.Guest.State.PendingFlights.All(p => p.Id != replacement.Id), "replacement stood down on both seats");
    }

    public static void MultiplayerAddAlertCannotDuplicateALineBeforeThePanelRefreshes()
    {
        const string field = "kadena", type = "usaf_f-15c", loadout = "AirToAir";
        var host = TestWorld.NewSim();
        var pair = new SharedAir(host, TestWorld.NewSim(), field);
        foreach (var panel in new[] { pair.Owner, pair.Client })
        {
            TypeRow(panel, type).Command.Execute(null);
            panel.Loadouts.Single(c => c.Name == loadout).Command.Execute(null);
            Assert.True(panel.Count > 0 && panel.Alerts.Count == 0, "both commanders reviewed an empty list");
        }
        var first = host.Alerts.Add(field, type, loadout, 1, out var why);
        Assert.True(first != null && host.Alerts.Held(first) == 1, why);
        pair.Present();
        pair.Owner.AlertCommand.Execute(null);
        pair.Client.AlertCommand.Execute(null);
        Assert.True(pair.Sent.Count == 0 && host.State.AlertLines.Single() == first && host.Alerts.Held(first) == 1,
            "neither stale panel can submit a duplicate line");
        Ticks(pair.Client, 2);
        Assert.True(pair.Client.Alerts.Count == 1, "the first line is visible");
        pair.Client.AlertCommand.Execute(null);
        Assert.True(pair.Sent.Count == 1, "a second line may be requested after review");
        pair.Accept();
        pair.Present();
        Assert.True(host.State.AlertLines.Count == 2 && pair.Guest.State.AlertLines.Count == 2,
            "the deliberately added line reaches both seats");
    }

    public static void MultiplayerAlertLaunchChecksTheDisplayedLineOnBothSeats()
    {
        foreach (bool remote in new[] { false, true })
        {
            var host = TestWorld.NewSim();
            var alert = host.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 2, out var why);
            Assert.True(alert != null && host.Alerts.Held(alert) == 2, why);
            var job = host.Alerts.Pending(alert).First();
            var pair = new SharedAir(host, TestWorld.NewSim(), alert.BaseId);
            FlightRow Row(AirOpsViewModel panel) => Line(panel, $"p{job.Id}");
            alert.AutoIntercept = !alert.AutoIntercept;
            pair.Present();
            foreach (var panel in new[] { pair.Owner, pair.Client })
            {
                var row = Row(panel);
                Assert.True(row.LaunchVisibility == Visibility.Visible && row.LaunchEnabled &&
                    row.MissionVisibility == Visibility.Collapsed && row.CancelLabel == "Delete",
                    "both seats can launch or delete the line");
                row.LaunchCommand.Execute(null);
            }
            Assert.True(pair.Sent.Count == 0 && !job.LaunchWhenReady && job.AlertLineId == alert.Id,
                "neither outdated row can release the flight");
            Row(remote ? pair.Client : pair.Owner).LaunchCommand.Execute(null);
            if (remote)
            {
                Assert.True(pair.Sent.Single().Action == "air-release" && !job.LaunchWhenReady, "guest asks the host");
                pair.Accept();
            }
            pair.Present();
            var copy = pair.Guest.State.PendingFlights.Single(p => p.Id == job.Id);
            Assert.True(job.LaunchWhenReady && copy.LaunchWhenReady && job.AlertLineId == 0 && copy.AlertLineId == 0 &&
                host.State.AlertLines.Contains(alert) && pair.Guest.State.AlertLines.Any(l => l.Id == alert.Id),
                "either seat releases only the selected flight");
        }
    }

    public static void MultiplayerARebaseChoiceCannotApproveAChangedAircraftCount()
    {
        foreach (bool guestSeat in new[] { false, true })
        foreach (bool chooseFirst in new[] { false, true })
        {
            const string unit = "usaf_f-15c";
            var sim = TestWorld.NewSim();
            var s = sim.State;
            var q = s.Squadrons.First(a => a.BaseId == "kadena" && a.SideId == s.PlayerSideId && a.Airframes.Any(f => f.UnitIni == unit));
            var ready = q.Airframes.Where(f => f.UnitIni == unit).Take(6).ToList();
            Assert.True(ready.Count == 6, "six aircraft available");
            foreach (var plane in q.Airframes)
            {
                plane.Status = ready.Contains(plane) ? AirframeStatus.Ready : AirframeStatus.Maintenance;
                plane.Until = s.Now.AddDays(1);
            }
            s.StockOf(q.BaseId).JetFuelT = 5000;
            s.StockOf(q.BaseId).Add("aam", 200);
            var pair = new SharedAir(sim, TestWorld.NewSim(), q.BaseId);
            var local = guestSeat ? pair.Guest : sim;
            var panel = new AirOpsViewModel(local, new Pictures(), local.State.Base(q.BaseId), unit, _ => { });
            panel.Refresh();
            Assert.True(panel.Count == 4 && panel.RebaseEnabled, "four aircraft selected");
            panel.RebaseCommand.Execute(null);
            var destination = panel.RebaseRows.First(x => x.Reaches && !x.Key.StartsWith("#", StringComparison.Ordinal));
            var heading = panel.RebaseHead;
            Assert.True(heading.Contains("4 ×"), "shown count");

            if (chooseFirst) destination.Command.Execute(null);
            var callsign = Callsigns.Available(s, s.PlayerSideId, 8).First(n => n != panel.SelectedCallsign);
            Assert.True(sim.Air.Prepare(q, unit, "AirToAir", 4, callsign, false, out _) != null, "competing order");
            pair.Present();
            panel.Refresh();
            Assert.True(panel.Count == 2, "two aircraft left");
            destination.Command.Execute(null);
            panel.RebaseGoCommand.Execute(null);
            Assert.True(pair.Sent.Count == 0 && s.PendingFlights.All(p => p.Rebase == null) &&
                panel.RebaseListVisibility == Visibility.Collapsed && panel.Message.Contains("changed"), "require a new review");
            panel.RebaseCommand.Execute(null);
            panel.RebaseRows.First(x => x.Reaches && !x.Key.StartsWith("#", StringComparison.Ordinal)).Command.Execute(null);
            panel.RebaseGoCommand.Execute(null);
            if (guestSeat) pair.Accept();
            Assert.True(s.PendingFlights.Single(p => p.Rebase != null).Airframes.Count == 2, "confirmed new count");
        }
    }

    public static void MultiplayerRebaseWaitsForPresentationAndBothSeatsCanCancel()
    {
        var host = NewSim();
        Run(host, 20);
        var pair = new SharedAir(host, NewSim(), Field(host).id);
        var owner = pair.Owner;
        var client = pair.Client;
        for (int i = 0; i < 64 && client.Count > 1; i++) client.LessCommand.Execute(null);
        client.RebaseCommand.Execute(null);
        client.RebaseRows.First(r => r.Reaches && !r.Key.StartsWith("#")).Command.Execute(null);
        client.RebaseGoCommand.Execute(null);
        client.RebaseGoCommand.Execute(null);
        Assert.True(pair.Sent.Count == 1 && !client.RebaseGoEnabled && host.State.PendingFlights.All(p => p.Rebase == null),
            "pending rebase is not applied locally or repeated");
        pair.Accept();
        Assert.True(!client.RebaseGoEnabled && client.RebaseListVisibility == Visibility.Visible, "wait for the actual map");
        pair.Present();
        Ticks(owner, 2);
        Ticks(client, 2);
        FlightRow Row(AirOpsViewModel panel) => panel.FlightLine.Single(l => l.Tag == AirOpsList.Preparing);
        Assert.True(client.RebaseListVisibility == Visibility.Collapsed && Row(client).CancelVisibility == Visibility.Visible &&
            Row(owner).CancelVisibility == Visibility.Visible && Row(client).LaunchVisibility == Visibility.Collapsed &&
            Row(client).MissionVisibility == Visibility.Collapsed, "both may cancel, neither may redirect a rebase");
        Row(client).CancelCommand.Execute(null);
        Assert.True(pair.Sent.Count == 2 && pair.Sent.Last().Action == "air-cancel", "verified cancellation");
        pair.Accept();
        pair.Present();
        Ticks(owner, 2);
        Ticks(client, 2);
        Assert.True(!owner.FlightLine.Concat(client.FlightLine).Any(l => l.Tag == AirOpsList.Preparing), "both queues empty");
    }

    // (Sim/Rebases) REBASE swaps the loadouts for the fields of ours; Back returns; a field picked shows its whole way, and
    // REBASE sends them: PREPARING in the flight line, its Cancel standing them down, the rows' times moving with the clock, idle ticks making nothing.
    public static void TheRebaseListSendsAFlight()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        BaseDefinition field = Field(sim);
        var pictures = new Pictures();
        var model = new AirOpsViewModel(sim, pictures, field, null, m => { });
        Ticks(model, 2);
        Assert.True(model.RebaseEnabled && model.RebaseListVisibility == Visibility.Collapsed && model.LoadoutColumnVisibility == Visibility.Visible, "REBASE offered, the loadouts shown");
        model.RebaseCommand.Execute(null);
        Assert.True(model.RebaseListVisibility == Visibility.Visible && model.LoadoutColumnVisibility == Visibility.Collapsed, "the list in the loadouts' place");
        Assert.True(model.RebaseRows.Count > 0 && model.RebaseRows.All(r => r.Key != field.id && !string.IsNullOrEmpty(r.Stocks)), $"the fields: {model.RebaseRows.Count}");
        Assert.True(model.RebaseRows.Where(r => r.Reaches).All(r => r.Arrives.Length > 0 && r.Way.Length > 0), "each with its way and time");
        Assert.True(model.RebaseHead.StartsWith($"REBASE {model.Count} × ") && model.RebaseHead.EndsWith("UNARMED") && model.RebaseNote.Contains("nm a leg"), $"the head: {model.RebaseHead} | {model.RebaseNote}");
        Assert.True(!model.RebaseGoEnabled, "nothing picked yet");
        model.RebaseBackCommand.Execute(null);
        Assert.True(model.RebaseListVisibility == Visibility.Collapsed && model.RebaseRows.Count == 0, "Back");

        model.RebaseCommand.Execute(null);
        // ((Decks and fields) A field's row: our carriers at sea are listed too, keyed "#<hull>": TheCarrierRebaseList... below.)
        RebaseRow row = model.RebaseRows.First(r => r.Reaches && !r.Key.StartsWith("#"));
        string arrives = row.Arrives;
        row.Command.Execute(null);
        Assert.True(row.Selected && model.RebaseGoEnabled && model.RebaseWay.StartsWith(field.name) && model.RebaseWay.EndsWith(row.Field), $"the way: {model.RebaseWay}");
        Idle(model, pictures, "the list open");
        Run(sim, 10);
        Ticks(model, 1);
        Assert.True(row.Arrives != arrives, "the time moves with the clock");
        string type = model.SelectedType;
        int count = model.Count;
        model.RebaseGoCommand.Execute(null);
        Assert.True(model.RebaseListVisibility == Visibility.Collapsed, "sent: the loadouts back");
        FlightRow line = model.FlightLine.Single(l => l.Tag == AirOpsList.Preparing);
        Assert.True(line.Aircraft.StartsWith($"{count} × ") && line.Info.Contains("to " + row.Field) && line.CancelVisibility == Visibility.Visible, $"the flight line: {line.Info}");
        PendingFlight pending = state.PendingFlights.Single(p => p.Rebase != null);
        Assert.True(pending.UnitIni == type && pending.Weapons.Count == 0, "unarmed");
        Run(sim, 60);
        Ticks(model, 2);
        Assert.True(state.Flights.Any(f => f.Rebase != null) || state.Squadrons.Any(s => s.BaseId == row.Key && s.Airframes.Any(a => a.UnitIni == type)), "on its way, or there");
        NothingLogged("rebasing");
    }

    // (Decks and fields) REBASE aboard a carrier, after LAUNCH (no ALERT on a deck), its (i) with one line more; the list
    // "Field or carrier": the fields and her group's other carrier, "steer for her" and her room for the type in There; picked, the way line
    // "<her> → <other>, steering for her as she moves", REBASE greyed with "<other> has room for N <type>" when more are picked than that; sent,
    // PREPARING to her; in port, greyed "her aircraft launch at sea".
    public static void TheCarrierRebaseListShowsFieldsAndCarriers()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        var (group, first, second) = TwoCarriers(sim);
        Run(sim, 4);
        var pictures = new Pictures();
        var model = new AirOpsViewModel(sim, pictures, group, first, null, m => { });
        Ticks(model, 2);
        string type = model.SelectedType;
        Assert.True(type != null && model.RebaseEnabled && model.RebaseTip == "Fly them unarmed to a field of ours or to another carrier with room."
                    && model.ActionsTip.Contains("REBASE: fly them unarmed to a field of ours or to another carrier with room.") && model.AlertVisibility == Visibility.Collapsed,
                    $"REBASE aboard: {model.RebaseTip} | {model.ActionsTip}");
        if (sim.Deck.Carries(second, type))
            CarrierWings.Lose(sim.Catalog.Ship(second.UnitIni), second, type, 2);
        model.RebaseCommand.Execute(null);
        Assert.True(model.RebaseListVisibility == Visibility.Visible && model.RebaseRows.Any(r => !r.Key.StartsWith("#")), $"the fields: {model.Message}");
        RebaseRow other = model.RebaseRows.Single(r => r.Key == Rebases.CarrierKey(second));
        Assert.True(!model.RebaseRows.Any(r => r.Key == Rebases.CarrierKey(first)), "not herself");
        int room = sim.Deck.Room(second, type);
        string name = sim.Catalog.DisplayName(type);
        if (!sim.Deck.Carries(second, type))
        {
            Assert.True(!other.Reaches && other.Stocks == Rebases.NotHerType && other.StocksShort, $"not her type: {other.Stocks}");
            return;
        }
        Assert.True(other.Reaches && other.Field == second.Name && other.Way.StartsWith(Rebases.SteerForHer) && other.Stocks == $"room {room} {name}" && !other.StocksShort && other.Arrives.Length > 0,
                    $"her row: {other.Way} | {other.Stocks} | {other.Arrives}");
        other.Command.Execute(null);
        Assert.True(model.RebaseWay == $"{first.Name} → {second.Name}, steering for her as she moves", $"the way: {model.RebaseWay}");
        Assert.True(model.RebaseGoEnabled == (model.Count <= room) && (model.Count <= room || model.RebaseGoTip == $"{second.Name} has room for {room} {name}"),
                    $"REBASE {model.RebaseGoEnabled} for {model.Count} with room {room}: {model.RebaseGoTip}");
        if (model.RebaseGoEnabled)
        {
            model.RebaseGoCommand.Execute(null);
            FlightRow line = model.FlightLine.Single(l => l.Tag == AirOpsList.Preparing);
            Assert.True(line.Info.Contains("to " + second.Name), $"the flight line: {line.Info}");
            Assert.True(state.PendingFlights.Single(p => p.Rebase != null).Rebase.ToHullId == second.Id, "to her");
        }
        group.PortId = state.Definition.bases.First(b => b.kind == BaseKind.NavalBase && state.IsPlayerSide(state.OwnerOf(b.id))).id;
        Ticks(model, 2);
        Assert.True(!model.RebaseEnabled && model.RebaseTip.Contains("her aircraft launch at sea"), $"in port: {model.RebaseTip}");
        NothingLogged("rebasing from a deck");
    }

    public static void TheWindowParsesAndLaysOut()
    {
        string xaml = WindowXaml();
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        BaseDefinition field = Field(sim);
        state.RunwayDamagedUntil[field.id] = state.Now.AddDays(2);
        var pictures = new Pictures();
        var model = new AirOpsViewModel(sim, pictures, field, null, m => { });
        Ticks(model, 2);
        string fighter = model.SelectedType;
        // ((1.0.1, the new starting air forces: two of a type at a field) Two more of the type, so that one is still ready beside the
        // alert line's pair.)
        Squadron squadron = state.Squadrons.First(s => s.BaseId == field.id && s.Airframes.Any(a => a.UnitIni == fighter));
        for (int i = 0; i < 2; i++)
            squadron.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = fighter, Status = AirframeStatus.Ready });
        Assert.True(sim.Alerts.Add(field.id, fighter, model.SelectedLoadout, 2, out string refused) != null, refused);
        Airframe a0 = squadron.Airframes.First(a => a.UnitIni == fighter && a.Status == AirframeStatus.Ready);
        a0.Status = AirframeStatus.Maintenance;
        a0.Until = state.Now.AddHours(2);
        Ticks(model, 2);
        Assert.True(model.BlockedVisibility == Visibility.Visible && model.AlertsVisibility == Visibility.Visible && model.FlightLine.Count > 0, "(the block, an alert line, the flight line)");
        LayOut(model, xaml, "a field");
        var (group, first, _) = TwoCarriers(sim);
        var deck = new AirOpsViewModel(sim, pictures, group, null, null, m => { });
        Ticks(deck, 2);
        Assert.True(deck.CarriersVisibility == Visibility.Visible, "(the carrier switch)");
        LayOut(deck, xaml, "a carrier");
        NothingLogged("the window laid out");
    }

    // ((1.0.4) The flight line's Mission on a flight still on the ground: shown on one the player
    // armed (not on an alert line's), it opens the MISSION panel on its stand-in; given an order, the row shows no Launch and its line names it;
    // the order cleared, Launch is back.
    public static void TheMissionButtonOnAFlightOnTheGround()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition field = Field(sim);
        string fighter = state.Squadrons.Where(s => s.BaseId == field.id && SquadronRule.Pooled(s) && s.SideId == state.PlayerSideId).SelectMany(s => s.Airframes)
            .Where(a => a.Status == AirframeStatus.Ready).Select(a => a.UnitIni).Distinct()
            .Where(t => sim.Catalog.Aircraft(t).Loadouts.Any(l => sim.Alerts.AirToAir(t, l.Name))).OrderBy(t => t, StringComparer.Ordinal).First();
        string aa = sim.Catalog.Aircraft(fighter).Loadouts.First(l => sim.Alerts.AirToAir(fighter, l.Name)).Name;
        Squadron squad = state.Squadrons.First(s => s.BaseId == field.id && SquadronRule.Pooled(s) && s.SideId == state.PlayerSideId && s.Airframes.Any(a => a.UnitIni == fighter && a.Status == AirframeStatus.Ready));
        Logistics.AddAircraftStores(state.StockOf(field.id), sim.Catalog, sim.Catalog.Aircraft(fighter), 2);
        var opened = new List<Mover>();
        var model = new AirOpsViewModel(sim, new Pictures(), field, null, m => { }) { OpenMission = opened.Add };
        Ticks(model, 2);
        PendingFlight pending = sim.Air.Prepare(squad, fighter, aa, 1, "Mission 1", launchWhenReady: false, out string refused);
        Assert.True(pending != null, $"(armed: {refused})");
        Ticks(model, 1);
        FlightRow row = Line(model, $"p{pending.Id}");
        Assert.True(row != null && row.MissionVisibility == Visibility.Visible && row.LaunchVisibility == Visibility.Visible && row.MissionTip == AirOpsList.MissionTip,
                    $"Mission in front of Launch: {row?.MissionVisibility} {row?.LaunchVisibility}");
        row.MissionCommand.Execute(null);
        Assert.True(opened.Count == 1 && opened[0] is Flight standIn && standIn.OnGround == pending && !state.Flights.Contains(standIn), "the MISSION panel on its stand-in");
        Flight ground = (Flight)opened[0];
        Assert.True(sim.Missions.Cap(ground, GeoPoint.Offset(state.Position(field), 90, 80)) == null, "(ordered)");
        Ticks(model, 1);
        string name = MissionNames.Of(sim, sim.Missions.StandIn(pending));
        Assert.True(row.LaunchVisibility == Visibility.Collapsed && row.MissionVisibility == Visibility.Visible && row.Info == AirOpsList.PendingLine(pending, state.Now, null, name)
                    && row.Info.Contains($"{name} when armed, ready in "), $"no Launch, its line names the order: {row.Info}");
        sim.Missions.ClearOrder(ground);
        Ticks(model, 1);
        Assert.True(row.LaunchVisibility == Visibility.Visible && row.Info == AirOpsList.PendingLine(pending, state.Now, null), $"cleared: Launch back, {row.Info}");
        // An alert line's arming flight: no Mission.
        pending.AlertLineId = 999;
        Ticks(model, 1);
        Assert.True(row.MissionVisibility == Visibility.Collapsed, "none on an alert line's");
        NothingLogged("the Mission button");
    }

    // Every {Binding a.b} of AirOps.xaml is a public property of the model it binds to, each element read against its own data context: the
    // window's model at the root, each item template against its items' type, each ContentControl's template against its content's; the
    // shared KpiBox and SegmentItem too.
    public static void EveryBindingOfTheAirOpsWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "AirBase", "AirOps.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        var seen = new HashSet<string>();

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
            seen.Add($"{at.Name}.{path}");
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=") && !value.Contains("RelativeSource");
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
                {
                    if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                        Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), context, $"{where}/(itself)");
                    continue;
                }
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, typeof(AirOpsViewModel), "AirOps");
        // (The styles' templates bound to their row's Selected: the card's and the row's.)
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "KpiBox", "SegmentItem", "Picture", "SmallPicture", "TagBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "AirTypeRow.Line", "AirTypeRow.Tanker", "AirTypeRow.Flies", "LoadoutCard.Arms", "LoadoutCard.Short", "AlertRow.Auto", "AlertRow.SendDownCommand",
                     "ReliefRow.StopCommand", "FlightRow.Tag", "FlightRow.LaunchEnabled", "FlightRow.ShowCommand", "Kpi.Warn", "SwitchChoice.Name", "AirOpsViewModel.SelectedCallsign",
                     "AirOpsViewModel.Carriers", "AirOpsViewModel.Blocked", "FlagPicture.Flag" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(view.ToString().Contains("−") && !Regex.IsMatch(view.ToString(), "Content=\"-\""), "the minus sign U+2212");
    }
}
