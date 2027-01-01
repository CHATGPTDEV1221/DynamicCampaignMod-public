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
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.3, the rule for every Q item) The real Logistics window's view model over the real East Asia 1985 campaign
// (the game's unit data, its 1985 snapshot): lanes good, strained and cut (with a threat), an escort bought, a base with its stocks emptied,
// the depots, airlift transports (one flight in the air), ships short of fuel. Opened, refreshed tick after tick while the campaign runs, every
// tab, every sort both ways, every button and switch pressed; inputs changed with the clock held (an escort, a slider, a priority, a source,
// a lane's quality, a base's stock) and the texts follow; idle ticks make nothing; closed while the campaign runs on, reopened; no exception and
// nothing logged. And every binding of its XAML is a public member of the model it binds to (Noesis fails silently).
// The window's model as the view binds it at its root (StripWindowViewModel, which needs the game: its size, the body and its header); public,
// as Noesis binds only to public types.
public sealed class WindowStandIn : Observable
{
    public double ViewWidth { get; set; }
    public double ViewHeight { get; set; }
    public object Body { get; set; }
    public PanelHeader Header { get; set; }
}

internal static class LogisticsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public readonly List<string> Opened = new List<string>();
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            ShipSpec spec = _catalog.Ship(unitIni);
            return (spec.TypeAbbr, spec.TypeAbbr, _catalog.DisplayName(unitIni) ?? unitIni);
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null || StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public bool HasReference(string unitIni) => StableHash.Of(unitIni) % 7 != 0;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 2000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    private static void Ticks(ConvoysViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    // A lane's segments' qualities set (the clock held: the panel must follow), with a cause that lowers them.
    private static void SetQuality(CampaignSim sim, SupplyLane lane, double quality, string cause = null)
    {
        foreach (LaneSegment segment in lane.Segments)
        {
            LaneSegmentState record = sim.Lanes.StateOf(segment);
            if (record == null)
            {
                record = new LaneSegmentState { Id = segment.Id, SideId = segment.SideId, Mid = segment.Mid };
                sim.State.SeaLanes.Segments.Add(record);
            }
            record.Quality = quality;
            record.Causes.Clear();
            if (cause != null)
                record.Causes.Add(new LaneCause { Kind = LaneCauseKind.Submarine, Text = cause, Points = -30 });
        }
    }

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        state.Points[us] = 1000;
        Run(sim, 60);

        // Lanes: one strained, one cut (each with a threat), one escorted Light.
        List<SupplyLane> lanes = LogisticsReadout.LanesOf(sim, us).Select(l => l.Lane).ToList();
        Assert.True(lanes.Count >= 4, $"(our lanes: {lanes.Count})");
        // (Lanes that share no segment: a trunk's segments are every lane's on it.)
        bool Apart(SupplyLane a, SupplyLane b) => !a.Segments.Any(b.Segments.Contains);
        var (cut, strained, escorted) = (from a in lanes from b in lanes where a != b && Apart(a, b) from c in lanes where c != a && c != b && Apart(c, a) && Apart(c, b) select (a, b, c)).First();
        SetQuality(sim, strained, 52, "Submarine contact");
        SetQuality(sim, cut, 10, "Enemy surface group");
        Assert.True(sim.Attrition.SetEscortLevel(escorted.Key, EscortLevel.Light) == null, "Light escorts bought");
        // A base a lane supplies, its stocks emptied.
        BaseDefinition empty = state.Base(LogisticsReadout.LanesOf(sim, us).First(l => !l.Lane.TopUp && !state.IsDepot(state.Base(l.Lane.ToId))).Lane.ToId);
        BaseStock emptied = state.StockOf(empty.id);
        foreach (string key in emptied.Ammo.Keys.ToList())
            emptied.Ammo[key] = 0;
        emptied.ShipFuelT = emptied.JetFuelT = 0;
        // Airlift transports (a flight bought where none are kept), one sent.
        BaseDefinition depot = sim.Supply.DepotsOf(us).First(d => sim.Airlift.FieldOfDepot(d) is BaseDefinition f && state.OwnerOf(f.id) == us);
        if (sim.Airlift.FleetOf(depot) == null || sim.Airlift.FleetOf(depot).Airframes.Count == 0)
            Assert.True(sim.Airlift.BuyAt(us, depot) == null, "a flight of transports bought");
        // A ship short of fuel.
        TaskForce thirstyGroup = state.TaskForces.First(t => t.SideId == us && t.Convoy == null && t.Ships.Any(s => !catalog.Ship(s.UnitIni).Nuclear));
        Hull thirsty = thirstyGroup.Ships.First(s => !catalog.Ship(s.UnitIni).Nuclear);
        thirsty.Fuel = 0.2;
        sim.Flow.Invalidate();

        var shown = new List<string>();
        var pictures = new Pictures(catalog);
        var model = new ConvoysViewModel(sim, pictures, b => shown.Add("open " + b.name), b => shown.Add("show " + b.name), p => shown.Add("centre"));

        // --- Opened on Sea lanes ---------------------------------------------------------------------------------------------------------
        Ticks(model, 3);
        List<LogisticsReadout.LaneLine> lines = LogisticsReadout.LanesOf(sim, us);
        Assert.True(model.SeaLanes.Count == lines.Count && model.LanesTab.Count == lines.Count.ToString(), $"every lane a row: {model.SeaLanes.Count} of {lines.Count}");
        Assert.True(model.Header[0].Key == "LANES" && model.Header[0].Value == lines.Count.ToString() && model.Header[0].Warn
                    && model.Header[0].Sub == LogisticsList.LanesSub(lines.Count(l => l.Condition == LaneCondition.Secure), lines.Count(l => l.Condition == LaneCondition.Contested),
                                                                     lines.Count(l => l.Condition == LaneCondition.Interdicted))
                    && !model.Header[0].Sub.Contains(" 0 strained") && !model.Header[0].Sub.Contains(" 0 cut"), $"LANES: {model.Header[0].Value} / {model.Header[0].Sub}");
        Assert.True(model.Header[1].Key == "MERCHANT FLEET" && model.Header[1].Value == Lanes.AboutTonnes(sim.Flow.TonnageOf(us)) && model.Header[1].Sub.StartsWith("strain "),
                    $"MERCHANT FLEET: {model.Header[1].Value} / {model.Header[1].Sub}");
        Assert.True(model.Header[2].Key == "ESCORTS" && model.Header[2].Value == $"−{LaneAttrition.LightCost} a day" && model.Header[2].Sub == "1 lane escorted",
                    $"ESCORTS: {model.Header[2].Value} / {model.Header[2].Sub}");
        Assert.True(model.Header[3].Key == "AIRLIFT", "AIRLIFT");
        Assert.True(model.Header.Context.Contains("supply from") && model.Header.Context.Contains(depot.name), $"the context line: {model.Header.Context}");
        SeaLaneRow Row(SupplyLane lane) => model.SeaLanes.Single(r => r.Key == lane.Key);
        Assert.True(model.SeaLanes[0].Quality == "10" && Row(cut).Quality == "10" && Row(cut).Threats.Contains("Enemy surface group")
                    && Row(strained).Quality == "52" && Row(strained).Threats.Contains("Submarine contact"), "the worst first, quality and threats");
        Assert.True(Row(escorted).Escorts.Count(e => e.On) == 1 && Row(escorted).Escorts[1].On && Row(escorted).Escorts[1].Tip.EndsWith("Chosen now."), "the escort switch");
        Assert.True(model.SeaLanes.All(r => r.Escorts.Count == 3 && r.Escorts.Count(e => e.On) == 1 && !string.IsNullOrEmpty(r.Sub) && r.Escorts.All(e => !string.IsNullOrEmpty(e.Tip))),
                    "each row its switch, line and tips");
        Assert.True(model.EscortCost.Contains($"{LaneAttrition.LightCost} points a day") && model.EscortCost.Contains($"you have {state.PointsOf(us):N0} points"), $"the cost line: {model.EscortCost}");
        // The selected lane: the worst at first; the cut one picked: its chart, segments, why and feeds.
        Assert.True(model.SeaLanes[0].Selected && model.SeaLanes.Count(r => r.Selected) == 1, "the worst selected at first");
        Row(cut).SelectCommand.Execute(null);
        Assert.True(model.Lane.Visibility == Visibility.Visible && model.Lane.Name.Contains(state.Base(cut.ToId).name)
                    && model.Lane.Segments.Count == cut.Segments.Count && model.Lane.Chart.Count >= cut.Segments.Count + 1 && model.Lane.Labels.Count == 2
                    && model.Lane.Why.Contains("Enemy surface group") && model.Lane.Feeds.StartsWith(state.Base(cut.ToId).name),
                    $"the selected lane: {model.Lane.Name}, {model.Lane.Chart.Count} parts, {model.Lane.Segments.Count} segments; {model.Lane.Why}");
        Assert.True(model.SeaLanes.Count(r => r.Selected) == 1 && Row(cut).Selected, "its row selected");
        Row(strained).SelectCommand.Execute(null);
        Assert.True(Row(strained).Selected && !Row(cut).Selected && model.Lane.Name.Contains(state.Base(strained.ToId).name) && model.Lane.Why.Contains("Submarine contact"),
                    "another lane picked");
        // Every sort, both ways.
        foreach (var (command, tag, key) in new[] { (model.NameSortCommand, (Func<string>)(() => model.NameTag), "name"), (model.StrainSortCommand, () => model.StrainTag, "strain"),
                                                    (model.QualitySortCommand, () => model.QualityTag, "quality") })
        {
            command.Execute(null);
            Ticks(model, 1);
            string first = tag();
            List<string> once = model.SeaLanes.Select(r => r.Key).ToList();
            command.Execute(null);
            Ticks(model, 1);
            Assert.True(first == "up" && tag() == "down" && model.SeaLanes.Count == lines.Count, $"by {key} both ways ({first}, {tag()})");
            List<string> names = once.Select(k => model.SeaLanes.Single(r => r.Key == k).Name).ToList();
            List<string> reversed = model.SeaLanes.Select(r => r.Name).ToList();
            if (key == "name")
                Assert.True(names.Zip(names.Skip(1), (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0).All(x => x)
                            && reversed.Zip(reversed.Skip(1), (a, b) => string.Compare(a, b, StringComparison.OrdinalIgnoreCase) >= 0).All(x => x), $"by name both ways: {string.Join(", ", names.Take(4))}");
        }
        Assert.True(model.QualityTag == "down" && model.SeaLanes.Last().Quality == "10", "by quality the other way: the worst last");
        model.QualitySortCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.QualityTag == "up" && model.SeaLanes[0].Quality == "10" && Row(strained).Selected, "and back, the selection kept");
        // The escort switch ((1.0.3, B13) a pick previewed, nothing paid; its Set pays), Show.
        int before = state.PointsOf(us);
        Row(cut).Escorts[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Attrition.GetEscortLevel(cut.Key) == EscortLevel.None && Row(cut).Escorts[0].On && Row(cut).Escorts[2].Preview && !Row(cut).Escorts[2].On
                    && state.PointsOf(us) == before && Row(cut).SetVisibility == Visibility.Visible && Row(cut).SetText == $"Set · {LaneAttrition.StrongCost}" && Row(cut).SetEnabled
                    && model.PendingEscorts == $"{cut.Name}: None → Strong, {LaneAttrition.StrongCost} points a day · Set pays {LaneAttrition.StrongCost} now for today",
                    $"Strong picked: previewed, nothing paid ({Row(cut).SetText}; {model.PendingEscorts})");
        Row(cut).SetCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Attrition.GetEscortLevel(cut.Key) == EscortLevel.Strong && Row(cut).Escorts[2].On && !Row(cut).Escorts[2].Preview && !Row(cut).Escorts[0].On
                    && state.PointsOf(us) == before - LaneAttrition.StrongCost && Row(cut).SetVisibility == Visibility.Collapsed && model.PendingEscorts == ""
                    && model.Header[2].Value == $"−{LaneAttrition.LightCost + LaneAttrition.StrongCost} a day" && model.Header[2].Sub == "2 lanes escorted"
                    && model.Message == $"Strong escorts on the {cut.Name} lane.", $"Strong set on the cut lane: {model.Header[2].Value}, {model.Message}");
        Row(cut).Escorts[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(Row(cut).SetText == "Set" && model.PendingEscorts.EndsWith("nothing is paid back for today"), $"a cut picked: {Row(cut).SetText}, {model.PendingEscorts}");
        Row(cut).SetCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Attrition.GetEscortLevel(cut.Key) == EscortLevel.Light && Row(cut).Escorts[1].On && !Row(cut).Escorts[2].On
                    && model.Header[2].Value == $"−{2 * LaneAttrition.LightCost} a day", $"Light on the cut lane: {model.Header[2].Value}");
        // The level in force picked again: the preview dropped.
        Row(cut).Escorts[0].Command.Execute(null);
        Row(cut).Escorts[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(Row(cut).Escorts.All(e => !e.Preview) && Row(cut).SetVisibility == Visibility.Collapsed && model.PendingEscorts == "", "the level in force picked again: no preview");
        Row(cut).Escorts[0].Command.Execute(null);
        Row(cut).SetCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Attrition.GetEscortLevel(cut.Key) == EscortLevel.None && Row(cut).Escorts[0].On && model.Header[2].Sub == "1 lane escorted"
                    && model.Message.Contains("stood down"), $"None on the cut lane: {model.Header[2].Sub}, {model.Message}");
        Row(cut).ShowCommand.Execute(null);
        Assert.True(shown.Last() == "centre", "Show centres the map");

        // --- Idle ticks make nothing; the clock held, the inputs changed: the texts follow ----------------------------------------------
        int builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks made {model.Builds - builds} parts");
        Run(sim, 4);
        Ticks(model, 1);
        int afterMinute = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == afterMinute, $"after the clock moved, idle ticks made {model.Builds - afterMinute} parts");
        SetQuality(sim, strained, 75);
        Ticks(model, 1);
        Assert.True(Row(strained).Quality == "75" && Row(strained).Threats == "—", $"a lane's quality changed, the clock held: {Row(strained).Quality}");
        state.Points[us] = 3;
        Ticks(model, 1);
        Assert.True(model.EscortCost.Contains("you have 3 points") && Row(lanes.First(l => sim.Attrition.GetEscortLevel(l.Key) == EscortLevel.None)).Escorts[2].Tip.Contains("Not enough points"), $"the points: {model.EscortCost}");
        state.Points[us] = 1000;
        Ticks(model, 1);

        // --- Bases -------------------------------------------------------------------------------------------------------------------
        model.SupplyTab.Command.Execute(null);
        Ticks(model, 2);
        int ours = state.Definition.bases.Count(b => state.OwnerOf(b.id) == us);
        Assert.True(model.Bases.Count == ours && model.SupplyTab.Count == ours.ToString() && model.Base.Visibility == Visibility.Visible, $"every base a row: {model.Bases.Count} of {ours}");
        Assert.True(model.ShownBases.Select(b => b.id).SequenceEqual(model.Bases.Select(r => r.BaseId)), "as the lanes supply them, by default");
        StockBaseRow emptyRow = model.Bases.Single(r => r.BaseId == empty.id);
        Assert.True(emptyRow.Fuel.Text == "0 %" && emptyRow.Fuel.Short && emptyRow.Pips.All(p => !p.On), $"the emptied base: fuel {emptyRow.Fuel.Text}");
        emptyRow.SelectCommand.Execute(null);
        Assert.True(emptyRow.Selected && model.Base.Name == empty.name && model.Base.FuelBox.Warn && model.Base.FuelBox.Value == "0 %"
                    && model.Base.Stocks.All(s => s.Short) && model.Base.LimitsVisibility == Visibility.Visible && model.Base.PriorityVisibility == Visibility.Visible,
                    $"its detail: {model.Base.Name}, fuel {model.Base.FuelBox.Value}, {model.Base.Stocks.Count} stock lines");
        // ((1.0.1 package 7, item 2) Its lane's Deliveries block and its NEXT.)
        Assert.True(model.Base.DeliveriesVisibility == Visibility.Visible && model.Base.DeliveriesRhythm.StartsWith("a ship from ") && model.Base.DeliveriesNext.StartsWith("in about ")
                    && emptyRow.Next.EndsWith(" h"), $"its deliveries: {model.Base.DeliveriesRhythm} / {model.Base.DeliveriesNext} / NEXT {emptyRow.Next}");
        // The Bases tab's own KPIs (view 10): BASES with those low on weapons (the amber rule), FUEL ASHORE (the real total); no others.
        int low = model.Bases.Count(r => r.Weapons.Short);
        double ashore = state.Definition.bases.Where(b => state.OwnerOf(b.id) == us).Sum(b => state.StockOf(b.id).ShipFuelT + state.StockOf(b.id).JetFuelT);
        Assert.True(model.Header[0].Key == "BASES" && model.Header[0].Value == ours.ToString() && model.Header[0].Sub == $"{low} low on weapons" && model.Header[0].Warn == (low > 0)
                    && model.Header[1].Key == "FUEL ASHORE" && model.Header[1].Value == Lanes.AboutTonnes(ashore)
                    && model.Header[2].Visibility == Visibility.Collapsed && model.Header[3].Visibility == Visibility.Collapsed,
                    $"the Bases KPIs: {model.Header[0].Value} / {model.Header[0].Sub}, {model.Header[1].Value}");
        // A new minute in which only its lane's quality changed: "limited by its weakest segment" and the supply tip follow.
        LogisticsReadout.LaneLine emptyLane = LogisticsReadout.LanesOf(sim, us).First(l => l.Lane.ToId == empty.id);
        SetQuality(sim, emptyLane.Lane, 64);
        state.Now = state.Now.AddMinutes(1);
        Ticks(model, 1);
        Assert.True(model.Base.Limit != null && model.Base.Limit.Contains("64 %") && model.Base.SupplyBox.Tip.Contains("64 %"), $"its limit: {model.Base.Limit} / {model.Base.SupplyBox.Tip}");
        // The same, the clock held: a quality changed again.
        SetQuality(sim, emptyLane.Lane, 61);
        sim.Flow.Invalidate();
        Ticks(model, 1);
        Assert.True(model.Base.Limit.Contains("61 %"), $"its limit, the clock held: {model.Base.Limit}");
        // The sliders, the priority, the source; Open and Show.
        model.Base.WeaponsDownCommand.Execute(null);
        Assert.True(model.Base.WeaponsText == "95 %" && Math.Abs(sim.Flow.LimitsOf(empty.id).Weapons - 0.95) < 1e-9, $"weapons a step down: {model.Base.WeaponsText}");
        model.Base.FuelDownCommand.Execute(null);
        model.Base.FuelUpCommand.Execute(null);
        model.Base.FuelDownCommand.Execute(null);
        model.Base.WeaponsUpCommand.Execute(null);
        Assert.True(model.Base.FuelText == "95 %" && model.Base.WeaponsText == "100 %", "fuel down, weapons back");
        string lockNote = BaseOrders.LockNote(state, empty.id);
        Assert.True(model.Base.LockNote == lockNote && model.Base.LockNoteVisibility == (string.IsNullOrEmpty(lockNote) ? Visibility.Collapsed : Visibility.Visible),
                    $"the lock line as BaseOrders words it: {model.Base.LockNote} / {lockNote}");
        model.Base.Priorities[2].Command.Execute(null);
        Assert.True(state.PriorityOf(empty.id) == SupplyPriority.High && model.Base.Priorities[2].On && !model.Base.Priorities[1].On && emptyRow.Priority == "High",
                    "High priority");
        model.Base.Priorities[0].Command.Execute(null);
        Assert.True(state.PriorityOf(empty.id) == SupplyPriority.Low && model.Base.Priorities[0].On && emptyRow.Priority == "Low", "Low priority");
        // (Change shown only where it can draw from another depot: SourceRowShowsChangeOnlyWhereADepotCanBeChosen.)
        Assert.True(model.Base.SourceChangeVisibility == (model.Base.CanChangeSource ? Visibility.Visible : Visibility.Collapsed)
                    && (!model.Base.CanChangeSource || SupplyChain.ChoosesDepot(state, empty)), "Change only where a depot can be chosen");
        model.Base.SourceCommand.Execute(null);
        if (model.Base.CanChangeSource)
        {
            Assert.True(model.Base.Sources.Count > 0 && model.Base.SourcesVisibility == Visibility.Visible, "the depots to choose from");
            ConvoyChoice choice = model.Base.Sources.Last();
            choice.Command.Execute(null);
            Ticks(model, 1);
            Assert.True(model.Base.Sources.Count == 0 && model.Message.Contains("is supplied from"), $"a depot chosen: {model.Message}");
        }
        else
        {
            Assert.True(model.Base.Sources.Count == 0, "no other depot to choose: no list");
            model.Base.SourceCommand.Execute(null);
        }
        model.Base.OpenCommand.Execute(null);
        model.Base.ShowCommand.Execute(null);
        Assert.True(shown.Contains("open " + empty.name) && shown.Contains("show " + empty.name), "Open and Show");
        // A stock refilled, the clock held: its row and its detail follow.
        emptied.ShipFuelT = 1e6;
        emptied.JetFuelT = 1e6;
        Ticks(model, 1);
        Assert.True(emptyRow.Fuel.Text == "100 %" && model.Base.FuelBox.Value == "100 %" && !model.Base.FuelBox.Warn, $"refuelled: {emptyRow.Fuel.Text}, {model.Base.FuelBox.Value}");
        // Every sort, both ways; a depot's and a drawing airfield's detail.
        foreach (System.Windows.Input.ICommand sort in new[] { model.StockedSortCommand, model.FuelSortCommand, model.WeaponsSortCommand, model.PrioritySortCommand, model.BaseSortCommand })
        {
            sort.Execute(null);
            Ticks(model, 1);
            sort.Execute(null);
            Ticks(model, 1);
            Assert.True(model.Bases.Count == ours && model.Bases.Count(r => r.Selected) == 1, "sorted, the selection kept");
        }
        model.BaseSortCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.BaseTag == "up" && model.ShownBases.Select(b => b.id).SequenceEqual(model.Bases.Select(r => r.BaseId)), "back to the lanes' order");
        foreach (StockBaseRow row in model.Bases.Where(r => state.IsDepot(state.Base(r.BaseId))).Take(1).Concat(model.Bases.Where(r => state.Base(r.BaseId).kind == BaseKind.AirBase && state.Base(r.BaseId).port != null).Take(1)))
        {
            row.SelectCommand.Execute(null);
            Ticks(model, 1);
            Assert.True(model.Base.Name == state.Base(row.BaseId).name && model.Base.LimitsVisibility == Visibility.Collapsed && model.Base.PriorityVisibility == Visibility.Collapsed
                        && model.Base.SupplyVisibility == Visibility.Visible && model.Base.DeliveriesVisibility == Visibility.Collapsed
                        && (row.Next == "makes its own" || row.Next == "hourly"), $"{model.Base.Name}: no sliders, how it is supplied ({model.Base.Supply}), NEXT {row.Next}");
        }
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks on Bases made {model.Builds - builds} parts");

        // --- Depots ------------------------------------------------------------------------------------------------------------------
        model.DepotsTab.Command.Execute(null);
        Ticks(model, 2);
        int depots = sim.Supply.DepotsOf(us).Count();
        Assert.True(model.Depots.Count == depots && model.DepotsTab.Count == depots.ToString() && model.Depot.Visibility == Visibility.Visible
                    && model.Depots.All(d => d.Output.EndsWith("a day") && d.Damage == "Undamaged"), $"the depots: {model.Depots.Count} of {depots}");
        Assert.True(model.PoolFigure == Lanes.AboutTonnes(sim.Flow.TonnageOf(us)) && model.Pool.Contains("Merchant fleet") && model.CanBuy, $"the merchant fleet: {model.Pool}");
        model.Depots.Last().SelectCommand.Execute(null);
        int fed = sim.Flow.FlowOf(us).Rows.Count(r => r.From.name == model.Depots.Last().Name);
        Assert.True(model.Depots.Last().Selected && model.Depot.Name == model.Depots.Last().Name && model.Depot.Lanes.Count == fed
                    && model.Depot.Feeds.StartsWith(fed == 0 ? "Feeds no lane" : $"Feeds {fed} lane"), $"a depot picked: {model.Depot.Feeds}");
        // A new minute in which only a lane's quality changed: the depot's lane line follows.
        // (Its lane as the flow has it now: its depot was changed above.)
        LaneFlowRow emptyFlow = sim.Flow.RowOf(empty);
        model.Depots.Single(d => d.Name == emptyFlow.From.name).SelectCommand.Execute(null);
        SetQuality(sim, emptyFlow.Lane, 57);
        state.Now = state.Now.AddMinutes(1);
        Ticks(model, 1);
        Assert.True(model.Depot.Lanes.Any(l => l.To.StartsWith(empty.name) && l.Quality == "57"), $"the depot's lanes: {model.Depot.Name} ({emptyLane.From} > {empty.name}), {model.Depot.Feeds}: {string.Join(", ", model.Depot.Lanes.Select(l => l.To + " " + l.Quality))}; flow from {string.Join(",", sim.Flow.FlowOf(us).Rows.Select(r => r.From.name + ">" + r.To.name).Take(8))}");
        double tonnage = sim.Flow.TonnageOf(us);
        model.BuyCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Flow.TonnageOf(us) > tonnage && model.PoolFigure == Lanes.AboutTonnes(sim.Flow.TonnageOf(us)) && model.Header[1].Value == model.PoolFigure,
                    $"tonnage bought: {model.PoolFigure}");
        model.Depot.OpenCommand.Execute(null);
        model.Depot.ShowCommand.Execute(null);
        Assert.True(shown.Contains("open " + model.Depot.Name) && shown.Contains("show " + model.Depot.Name), "the depot's Open and Show");
        state.Points[us] = 10;
        Ticks(model, 1);
        Assert.True(!model.CanBuy && model.BuyTip.Contains("you have 10"), $"short of points, the clock held: {model.BuyTip}");
        state.Points[us] = 1000;
        // Strikes recorded with the clock held show at once: a depot damaged anew, then struck again.
        BaseDefinition struck = state.Base(model.Depot.BaseId);
        DepotStrikes.Hit(state, struck);
        Ticks(model, 1);
        Assert.True(model.Depot.Damage.Contains("(1 strike)") && model.Depots.Single(d => d.BaseId == struck.id).Damage.Contains("(1 strike)"), $"struck: {model.Depot.Damage}");
        DepotStrikes.Hit(state, struck);
        Ticks(model, 1);
        Assert.True(model.Depot.Damage.Contains("(2 strikes)"), $"struck again: {model.Depot.Damage}");
        state.SeaLanes.DepotDamage.Clear();
        Ticks(model, 1);
        Assert.True(model.Depot.Damage == "Undamaged", $"repaired: {model.Depot.Damage}");
        Ticks(model, 1);

        // --- Airlifts ----------------------------------------------------------------------------------------------------------------
        model.AirliftsTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(model.Airlifts.Count > 0 && model.Airlifts.Any(a => a.Transports.Contains(" × ") && a.Status.Contains("ready") && a.CanBuy), "our transports");
        AirliftFleetRow fleet = model.Airlifts.First(a => a.UnitIni != null);
        Assert.True(fleet.ReferenceVisibility == (pictures.HasReference(fleet.UnitIni) ? Visibility.Visible : Visibility.Collapsed), "Ref where the reference has its class");
        fleet.ReferenceCommand?.Execute(null);
        int transports = sim.Airlift.FleetsOf(us).Sum(f => f.Airframes.Count);
        fleet.BuyFlightCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sim.Airlift.FleetsOf(us).Sum(f => f.Airframes.Count) == transports + Airlift.FlightSize && model.Message.Contains("transports more"), $"a flight bought: {model.Message}");
        AirliftDestinationRow destination = model.AirliftDestinations.FirstOrDefault(d => d.CanSend);
        Assert.True(destination != null || model.DestinationsEmptyVisibility == Visibility.Visible, "the destinations, or the empty line");
        if (destination == null)
        {
            // (The emptied base refuelled above; empty it again for an airlift to have somewhere to go.)
            emptied.ShipFuelT = emptied.JetFuelT = 0;
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) == us && b.kind == BaseKind.AirBase))
            {
                BaseStock stock = state.StockOf(b.id);
                stock.JetFuelT = 0;
                foreach (string key in stock.Ammo.Keys.ToList())
                    stock.Ammo[key] = 0;
            }
            Ticks(model, 1);
            destination = model.AirliftDestinations.FirstOrDefault(d => d.CanSend);
        }
        Assert.True(destination != null, $"a base an airlift can fly to ({model.AirliftDestinations.Count} listed)");
        destination.OpenCommand.Execute(null);
        destination.SendCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.Message.Contains("airlift is loading"), $"sent: {model.Message}");
        Assert.True(model.Header[3].Value.EndsWith("flight") || model.Header[3].Value.EndsWith("flights"), $"AIRLIFT: {model.Header[3].Value} / {model.Header[3].Sub}");
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks on Airlifts made {model.Builds - builds} parts");

        // --- Fleet needs ---------------------------------------------------------------------------------------------------------------
        model.NeedsTab.Command.Execute(null);
        Ticks(model, 2);
        NeedShipRow need = model.NeedShips.FirstOrDefault(r => r.Ship == thirsty);
        Assert.True(need != null && need.Fuel.Short && need.Fuel.Text == "fuel 20 %" && need.Where.StartsWith(thirstyGroup.Name) && model.NeedsTab.Count.EndsWith("short"),
                    $"the thirsty ship: {need?.Fuel.Text}, {need?.Where}, tab {model.NeedsTab.Count}");
        int Worst(NeedShipRow r) => Math.Min(r.Fuel.Percent < 0 ? 100 : r.Fuel.Percent, r.Ammo.Percent < 0 ? 100 : r.Ammo.Percent);
        List<int> worst = model.NeedShips.Select(Worst).ToList();
        Assert.True(worst.Zip(worst.Skip(1), (a, b) => a <= b).All(x => x) && worst.All(w => w < FleetList.ShortPercent), $"only the short, the worst first: {string.Join(" ", worst)}");
        Assert.True(model.NeedsTab.Count == $"{model.NeedShips.Count + (model.NeedsMore.Length == 0 ? 0 : int.Parse(model.NeedsMore.Split(' ')[0]))} short", $"the tab's count: {model.NeedsTab.Count}, {model.NeedsMore}");
        Assert.True(model.FuelNeeded.Value != "none" && model.FuelNeeded.Value.EndsWith(" t"), $"the fleet's fuel: {model.FuelNeeded.Value}");
        Assert.True(model.NeedShips.All(r => (r.ReferenceVisibility == Visibility.Visible) == pictures.HasReference(r.Ship.UnitIni)), "Ref where the reference has her class");
        model.NeedShips.First(r => r.ReferenceCommand != null).ReferenceCommand.Execute(null);
        thirsty.Fuel = 0.6;
        Ticks(model, 1);
        Assert.True(model.NeedShips.All(r => r.Ship != thirsty) || ReferenceEquals(model.NeedShips.First(r => r.Ship == thirsty), need) && model.NeedShips.First(r => r.Ship == thirsty).Ammo.Short,
                    "refuelled, the clock held: no longer listed (unless short of ammunition)");
        thirsty.Fuel = 0.25;
        Ticks(model, 1);
        NeedShipRow again = model.NeedShips.FirstOrDefault(r => r.Ship == thirsty);
        Assert.True(again != null && again.Fuel.Text == "fuel 25 %", $"short again: {again?.Fuel.Text}");
        builds = model.Builds;
        Ticks(model, 8);
        Assert.True(model.Builds == builds, $"idle ticks on Fleet needs made {model.Builds - builds} parts");

        // --- Closed while the campaign runs on (a group gone, a lane's base retaken by none), reopened on each tab -------------------
        TaskForce gone = state.TaskForces.First(t => t.SideId == us && t.Convoy == null && t != thirstyGroup);
        state.TaskForces.Remove(gone);
        Run(sim, 360);
        foreach (PanelTab tab in model.Tabs.Items)
        {
            tab.Command.Execute(null);
            Ticks(model, 2);
        }
        Assert.True(model.NeedShips.All(r => r.Group != gone), "reopened: the group gone");
        model.LanesTab.Command.Execute(null);
        Ticks(model, 2);
        Assert.True(model.SeaLanes.Count == LogisticsReadout.LanesOf(sim, us).Count && model.Lane.Visibility == Visibility.Visible, "reopened on Sea lanes");
        int lookups = pictures.Lookups;
        Ticks(model, 5);
        model.NeedsTab.Command.Execute(null);
        Ticks(model, 5);
        model.AirliftsTab.Command.Execute(null);
        Ticks(model, 5);
        Assert.True(pictures.Lookups == lookups, $"no picture looked up per tick ({pictures.Lookups - lookups} more)");
        NothingLogged("the window's run");
    }

    public static void MultiplayerSupplyChoicesCannotOverwriteAChangeOnEitherSeat()
    {
        const string port = "yokosuka";
        var catalog = SnapshotCatalog.Load(1985);
        CampaignSim Start()
        {
            var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
            GuestProjection.UseDirectCommand(sim);
            sim.Lanes.Update();
            return sim;
        }
        var host = Start();
        var guest = Start();
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var sent = new List<MapRequest>();
        guest.GuestView = true;
        guest.SubmitOrder = sent.Add;
        void Sync()
        {
            var frame = link.Capture("Map", true, 0);
            Assert.True(seat.Receive(frame, true), "receive the supply update");
            projection.Apply(guest, frame);
            seat.Displayed(frame);
        }
        ConvoysViewModel Open(CampaignSim sim)
        {
            var model = new ConvoysViewModel(sim, new Pictures(catalog), b => { }, b => { }, p => { });
            model.ShowBase(sim.State.Base(port), false);
            return model;
        }

        var hub = host.State.Base(port);
        var original = host.Supply.SourceOf(hub);
        var other = host.Supply.DepotsOf(host.State.PlayerSideId).First(d => d != original);
        BaseOrders.PlayerSetsPriority(host.State, host.Flow, port, SupplyPriority.Medium);
        Sync();
        var home = Open(host);
        var away = Open(guest);
        var panels = new[] { home, away };
        var high = panels.Select(p => p.Base.Priorities[2].Command).ToArray();
        BaseOrders.PlayerSetsPriority(host.State, host.Flow, port, SupplyPriority.Low);
        Sync();
        // One click lands before the panel's next tick and the other after the controls have been rebound.
        away.Refresh();
        foreach (var command in high) command.Execute(null);
        Assert.True(sent.Count == 0 && host.State.PriorityOf(port) == SupplyPriority.Low &&
            panels.All(p => p.Message == DecisionGuard.Conflict && p.Base.Priorities[0].On),
            "neither old priority switch replaces the new priority");
        away.Base.Priorities[2].Command.Execute(null);
        Assert.True(link.Handle(sent.Single(), "Map").Error == null, "accept the reviewed priority");
        sent.Clear();
        Sync();
        Assert.True(guest.State.PriorityOf(port) == SupplyPriority.High, "the reviewed priority reaches both seats");

        foreach (var panel in panels) panel.Base.SourceCommand.Execute(null);
        var oldChoices = panels.Select(p => p.Base.Sources.Single(c => c.Name == original.name).Command).ToArray();
        Assert.True(host.Supply.SetSource(hub, other) == null, "the other commander picks a different depot");
        Sync();
        home.Refresh();
        foreach (var command in oldChoices) command.Execute(null);
        Assert.True(sent.Count == 0 && host.State.SupplySources[port] == other.id &&
            panels.All(p => p.Message == DecisionGuard.Conflict && p.Base.Sources.Count == 0),
            "neither old depot menu overrides the new source");
        foreach (var panel in panels)
        {
            panel.Refresh();
            var row = panel.Bases.Single(r => r.BaseId == port);
            Assert.True(row.Next == LogisticsReadout.NextCell(host, hub, host.State.IsDepot(hub), false),
                "the existing list reflects the reviewed supplier before the clock moves");
        }

        foreach (var panel in panels) panel.Base.SourceCommand.Execute(null);
        var resets = panels.Select(p => p.Base.Sources.Last().Command).ToArray();
        Assert.True(host.Supply.SetSource(hub, original) == null, "choose another explicit source");
        Sync();
        foreach (var command in resets) command.Execute(null);
        Assert.True(sent.Count == 0 && host.State.SupplySources[port] == original.id,
            "a stale reset cannot clear a newer explicit choice");
        away.Base.SourceCommand.Execute(null);
        away.Base.Sources.Last().Command.Execute(null);
        Assert.True(link.Handle(sent.Single(), "Map").Error == null, "accept the reviewed reset");
        Sync();
        Assert.True(!host.State.SupplySources.ContainsKey(port) && !guest.State.SupplySources.ContainsKey(port),
            "both seats return to automatic depot selection");
        home.Refresh();
        var lost = home.Base.Priorities[0].Command;
        host.State.SetOwner(port, "red");
        var beforeLossClick = host.State.PriorityOf(port);
        lost.Execute(null);
        Assert.True(host.State.PriorityOf(port) == beforeLossClick && home.Message == DecisionGuard.Conflict,
            "a control shown before capture cannot change an enemy port");
    }

    public static void MultiplayerEscortDraftCannotUndoAnInterveningChange()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        GuestProjection.UseDirectCommand(sim);
        sim.Lanes.Update();
        string side = sim.State.PlayerSideId;
        sim.State.Points[side] = 1000;
        var model = new ConvoysViewModel(sim, new Pictures(catalog), b => { }, b => { }, p => { });
        Ticks(model, 2);
        var row = model.SeaLanes.First(r => sim.Attrition.GetEscortLevel(r.Key) == EscortLevel.None);
        row.Escorts[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(row.Escorts[2].Preview && sim.Attrition.SetEscortLevel(row.Key, EscortLevel.Light) == null,
            "light escorts ordered while a stronger escort was being considered");
        int points = sim.State.PointsOf(side);
        row.SetCommand.Execute(null);
        Assert.True(model.Message == DecisionGuard.Conflict &&
            sim.Attrition.GetEscortLevel(row.Key) == EscortLevel.Light && sim.State.PointsOf(side) == points,
            "a stale draft cannot override the other commander or change the cost");
    }

    // ((1.0.3, B13) Trying levels on a lane pays nothing: Strong picked, then Light, then Strong again, no
    // point paid, the switch still at None; Set pays once, Strong's day; without the points Set is greyed, the refusal in its tip, and pressed
    // anyway sets nothing.
    public static void PickingTwiceThenSetPaysOnce()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        var model = new ConvoysViewModel(sim, new Pictures(catalog), b => { }, b => { }, p => { });
        Ticks(model, 2);
        SeaLaneRow row = model.SeaLanes.First(r => sim.Attrition.GetEscortLevel(r.Key) == EscortLevel.None);
        state.Points[us] = 1000;
        Ticks(model, 1);
        row.Escorts[2].Command.Execute(null);
        row.Escorts[1].Command.Execute(null);
        row.Escorts[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(state.PointsOf(us) == 1000 && sim.Attrition.GetEscortLevel(row.Key) == EscortLevel.None && row.Escorts[0].On && row.Escorts[2].Preview && !row.Escorts[1].Preview
                    && row.SetText == $"Set · {LaneAttrition.StrongCost}", $"three picks, nothing paid ({state.PointsOf(us)}, {row.SetText})");
        row.SetCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(state.PointsOf(us) == 1000 - LaneAttrition.StrongCost && sim.Attrition.GetEscortLevel(row.Key) == EscortLevel.Strong && row.Escorts[2].On
                    && row.SetVisibility == Visibility.Collapsed, $"Set pays once: {state.PointsOf(us)}");
        row.SetCommand.Execute(null);
        Assert.True(state.PointsOf(us) == 1000 - LaneAttrition.StrongCost, "Set again with nothing picked: nothing");
        // Without the points: greyed, the refusal in its tip; pressed anyway, nothing set.
        SeaLaneRow other = model.SeaLanes.First(r => r.Key != row.Key && sim.Attrition.GetEscortLevel(r.Key) == EscortLevel.None);
        state.Points[us] = 1;
        other.Escorts[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!other.SetEnabled && other.SetTip == $"Not enough points: {LaneAttrition.LightCost} needed for today (you have 1).", $"greyed: {other.SetTip}");
        other.SetCommand.Execute(null);
        Assert.True(sim.Attrition.GetEscortLevel(other.Key) == EscortLevel.None && state.PointsOf(us) == 1 && model.Message.StartsWith("Not enough points"), $"refused: {model.Message}");
        // (The window closed: the pick not set forgotten.)
        model.Closed();
        Ticks(model, 1);
        Assert.True(other.SetVisibility == Visibility.Collapsed && other.Escorts.All(e => !e.Preview) && model.PendingEscorts == "", "closed: no pick left");
        NothingLogged("picking and Set");
    }

    // (Audit M03) The Bases tab says an airfield draws from its port only while we hold that port: Tsuiki with Sasebo ours, "its port's";
    // Sasebo lost, Tsuiki has its own lane, its own priority and its own SUPPLY box.
    public static void AFieldWhosePortIsLostNoLongerDrawsFromIt()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.Lanes.Update();
        CampaignState state = sim.State;
        BaseDefinition field = state.Base("tsuiki");
        var model = new ConvoysViewModel(sim, new Pictures(catalog), b => { }, b => { }, p => { });
        model.ShowBase(field, false);
        Ticks(model, 1);
        Assert.True(model.Base.SupplyBox.Value == "its port's" && model.Base.SupplyBox.Sub.StartsWith("draws from")
                    && model.Bases.Single(r => r.BaseId == field.id).Priority == "its port's", $"Sasebo ours: {model.Base.SupplyBox.Value} / {model.Base.SupplyBox.Sub}");
        state.BaseOwner["sasebo"] = "red";
        sim.Lanes.Rebuild();
        sim.Flow.Invalidate();
        model.ShowBase(field, false);
        Ticks(model, 1);
        Assert.True(model.Base.SupplyBox.Value != "its port's" && !model.Base.SupplyBox.Sub.StartsWith("draws from")
                    && model.Bases.Single(r => r.BaseId == field.id).Priority != "its port's",
                    $"Sasebo lost: {model.Base.SupplyBox.Value} / {model.Base.SupplyBox.Sub} / {model.Bases.Single(r => r.BaseId == field.id).Priority}");
        NothingLogged("a field whose port is lost");
    }

    // (The supply row, no hover line) The selected base's Source row shows Change only where the base
    // can really draw from another depot: Istanbul taken by red in Red Storm Rising (a port under the Black Sea Fleet's base) its source said,
    // no button and no list even when asked; Yokosuka in East Asia (a fleet base, blue holds other depots) Change and its depots, one chosen:
    // Change kept (the way back); Faslane in Hold the Gap (a fleet base, Norfolk NATO's only depot) none; Norfolk chosen for it all the same:
    // Change kept for the way back to its fleet's depot, gone again once back.
    public static void SourceRowShowsChangeOnlyWhereADepotCanBeChosen()
    {
        (CampaignSim, IUnitCatalog) Start(string folder, string side)
        {
            bool east = folder == "east_asia_1985";
            CampaignDefinition definition = east ? Real : CampaignDefinition.Load(TestPaths.Campaign(folder));
            NavGrid nav = east ? Nav : new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var catalog = SnapshotCatalog.Load(definition.start.Year);
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = side }), nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.Lanes.Update();
            Assert.True(sim.State.PlayerSideId == side, $"({folder}: the side {sim.State.PlayerSideId})");
            return (sim, catalog);
        }
        ConvoysViewModel Open(CampaignSim sim, IUnitCatalog catalog, BaseDefinition b)
        {
            var model = new ConvoysViewModel(sim, new Pictures(catalog), x => { }, x => { }, p => { });
            model.ShowBase(b, false);
            Ticks(model, 1);
            Assert.True(model.Base.Name == b.name && model.Base.SourceVisibility == Visibility.Visible && !string.IsNullOrEmpty(model.Base.Source),
                        $"{b.name} selected, its source said: {model.Base.Name} / {model.Base.Source}");
            return model;
        }

        // Istanbul, red's: a port under the Black Sea Fleet's base, Sevastopol; its source said, no Change, no list when asked.
        var (rsr, rsrCatalog) = Start("atlantic_1972_red_storm_rising", "red");
        BaseDefinition istanbul = rsr.State.Base("istanbul");
        rsr.Invasions.Capture(istanbul, "red", new List<GroundUnit>());
        rsr.Lanes.Rebuild();
        rsr.Flow.Invalidate();
        Assert.True(rsr.State.OwnerOf(istanbul.id) == "red" && !SupplyChain.ChoosesDepot(rsr.State, istanbul), "(Istanbul red, a port of the Black Sea Fleet's)");
        ConvoysViewModel model = Open(rsr, rsrCatalog, istanbul);
        Assert.True(model.Base.Source.StartsWith(Supply.SourceOf(rsr.State, istanbul).name) && !model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Collapsed,
                    $"Istanbul: {model.Base.Source}, no Change");
        model.Base.SourceCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.Base.Sources.Count == 0 && model.Base.SourcesVisibility == Visibility.Collapsed && !model.Base.CanChangeSource, "Istanbul: no list left open");

        // Yokosuka: a fleet base, blue holds other depots: Change, its depots; one chosen, Change kept with the way back.
        var (east, eastCatalog) = Start("east_asia_1985", "blue");
        BaseDefinition yokosuka = east.State.Base("yokosuka");
        BaseDefinition now = east.Supply.SourceOf(yokosuka);
        Assert.True(SupplyChain.IsHub(east.State, yokosuka) && now != null && east.Supply.DepotsOf("blue").Any(d => d != now), "(Yokosuka a fleet base, blue other depots)");
        model = Open(east, eastCatalog, yokosuka);
        Assert.True(model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Visible && model.Base.Sources.Count == 0, "Yokosuka: Change, the list shut");
        model.Base.SourceCommand.Execute(null);
        Assert.True(model.Base.Sources.Count == east.Supply.DepotsOf("blue").Count() && model.Base.SourcesVisibility == Visibility.Visible
                    && model.Base.Sources.Any(c => c.Name != now.name), $"Yokosuka: its depots ({string.Join(", ", model.Base.Sources.Select(c => c.Name))})");
        model.Base.Sources.First(c => c.Name != now.name).Command.Execute(null);
        Ticks(model, 1);
        Assert.True(east.State.SupplySources.ContainsKey(yokosuka.id) && model.Message.Contains("is supplied from") && model.Base.Sources.Count == 0
                    && model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Visible, $"Yokosuka: a depot chosen, Change kept: {model.Message}");
        model.Base.SourceCommand.Execute(null);
        Assert.True(model.Base.Sources.Last().Name == "Its fleet's depot", $"Yokosuka: the way back listed ({model.Base.Sources.Last().Name})");

        // Faslane: a fleet base, Norfolk NATO's only depot and the one it draws from: no Change, no list.
        var (gap, gapCatalog) = Start("atlantic_1972_hold_the_gap", "blue");
        BaseDefinition faslane = gap.State.Base("faslane"), norfolk = gap.State.Base("norfolk");
        Assert.True(SupplyChain.ChoosesDepot(gap.State, faslane) && gap.Supply.DepotsOf("blue").Select(d => d.id).SequenceEqual(new[] { "norfolk" })
                    && gap.Supply.SourceOf(faslane) == norfolk, "(Faslane a fleet base, Norfolk the only depot, its source)");
        model = Open(gap, gapCatalog, faslane);
        Assert.True(model.Base.Source.StartsWith("Norfolk") && !model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Collapsed,
                    $"Faslane: {model.Base.Source}, no Change");
        model.Base.SourceCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(model.Base.Sources.Count == 0 && model.Base.SourcesVisibility == Visibility.Collapsed, "Faslane: no list left open");
        // Norfolk chosen all the same (by a choice made earlier): the way back keeps Change; taken, Change gone again.
        Assert.True(gap.Supply.SetSource(faslane, norfolk) == null, "(Norfolk chosen for Faslane)");
        Ticks(model, 1);
        Assert.True(model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Visible, "Faslane: a choice made, Change for the way back");
        model.Base.SourceCommand.Execute(null);
        Assert.True(model.Base.Sources.Count == 2 && model.Base.Sources[0].Name == norfolk.name && model.Base.Sources[1].Name == "Its fleet's depot",
                    $"Faslane: Norfolk and the way back ({string.Join(", ", model.Base.Sources.Select(c => c.Name))})");
        model.Base.Sources[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!gap.State.SupplySources.ContainsKey(faslane.id) && !model.Base.CanChangeSource && model.Base.SourceChangeVisibility == Visibility.Collapsed
                    && model.Base.Sources.Count == 0, $"Faslane: back on its fleet's depot, no Change ({model.Message})");
        NothingLogged("the Source row's Change");
    }

    // ((Rework Q1.3) The window parsed by the game's own Noesis as the game parses it (its includes put in, Core/Data/XamlInclude), bound to the
    // real view model over a live campaign, and laid out on every tab at the narrowest window (1100 x 560) and the widest (1824 x 900): no
    // parse error, no exception, every column inside the window (the ScrollViewers' widths from the window, none past its right edge).
    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("LogisticsWindow.xaml"), Read);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Run(sim, 60);
        var model = new ConvoysViewModel(sim, new Pictures(catalog), b => { }, b => { }, p => { });
        // ((1.0.3, B13) A lane with a level picked: its Set · n laid out with the rest.)
        Ticks(model, 2);
        SeaLaneRow pickedRow = model.SeaLanes.First(r => !r.Escorts[2].On);
        pickedRow.Escorts[2].Command.Execute(null);
        Assert.True(pickedRow.SetVisibility == Visibility.Visible, "(a lane picked, its Set shown)");
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            // (In a view of its own, as the game shows it: its bindings and templates applied as the view updates.)
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            foreach (PanelTab tab in model.Tabs.Items)
            {
                tab.Command.Execute(null);
                Ticks(model, 2);
                Layout.Settle(view, root, ref time);
                Layout.Check(root, $"{tab.Name} at {width} x {height}");
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{tab.Name} at {width}: the window {root.ActualWidth} x {root.ActualHeight}");
                // ((1.0.3, B13) The picked lane's Set laid out, and a lane's name keeps its room beside the wider escorts.)
                if (tab == model.LanesTab)
                {
                    Assert.True(Descendants(root).OfType<Button>().Any(bt => Shown(bt) && bt.Content is string s && s.StartsWith("Set · ")), $"Sea lanes at {width}: the Set button laid out");
                    double lane = Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && t.Text == pickedRow.Name).Select(t => t.ActualWidth).DefaultIfEmpty(0).Max();
                    Assert.True(lane >= 100, $"Sea lanes at {width}: a lane's name {lane:0} px wide");
                }
                // ((1.0.1 package 7, item 2) A depot's NEXT, "makes its own", whole on two lines, never trimmed.)
                if (tab == model.SupplyTab)
                    foreach (TextBlock own in Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && t.Text == "makes its own"))
                        Assert.True(own.TextTrimming == TextTrimming.None && own.TextWrapping == TextWrapping.Wrap && own.ActualHeight > 14 && own.DesiredSize.Width - own.Margin.Left - own.Margin.Right <= own.ActualWidth + 0.5,
                                    $"Bases at {width}: \"makes its own\" whole ({own.ActualWidth:0} x {own.ActualHeight:0})");
                // Every text whole or trimmed: one that neither wraps nor trims is never cut by its place (its desired width within it).
                var texts = Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                Assert.True(texts.Count > 10 && texts.Any(t => t.ActualWidth > 5), $"{tab.Name} at {width}: texts measured ({texts.Count}: {string.Join(", ", texts.Select(t => t.Text))}; "
                    + $"{string.Join(", ", Descendants(root).Take(30).Select(d => d.GetType().Name + (d is UIElement u ? ":" + u.Visibility : "")))})");
                List<string> cut = texts.Where(t => t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap && t.DesiredSize.Width - t.Margin.Left - t.Margin.Right > t.ActualWidth + 0.5)
                    .Select(t => $"\"{t.Text}\" {t.DesiredSize.Width:0}>{t.ActualWidth:0}").ToList();
                Assert.True(cut.Count == 0, $"{tab.Name} at {width}: cut texts: {string.Join("; ", cut.Take(6))}");
                // Every button and switch whole: none laid out narrower than it asks.
                List<string> squeezed = Descendants(root).OfType<FrameworkElement>().Where(e => (e is Button || e is ItemsControl && !(e is ListBox)) && Shown(e)
                                                                                              && e.DesiredSize.Width - e.Margin.Left - e.Margin.Right > e.ActualWidth + 0.5)
                    .Select(e => $"{e.GetType().Name} {(e as ContentControl)?.Content} {e.DesiredSize.Width:0}>{e.ActualWidth:0}").ToList();
                // A row of things side by side (a switch's choices, a pair of buttons, a heading and its (i)) never wider than its place.
                foreach (StackPanel row in Descendants(root).OfType<StackPanel>().Where(p => p.Orientation == Orientation.Horizontal && Shown(p)))
                {
                    double sum = 0;
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(row); i++)
                        if (VisualTreeHelper.GetChild(row, i) is FrameworkElement child && child.Visibility != Visibility.Collapsed)
                            sum += child.ActualWidth + child.Margin.Left + child.Margin.Right;
                    // (Its place: the narrowest of it and what holds it, up to the grid cell it is in; an items control's panel is wider than its
                    // control when the control's width is fixed.)
                    double place = row.ActualWidth;
                    for (DependencyObject up = VisualTreeHelper.GetParent(row); up is FrameworkElement holder && !(holder is Grid); up = VisualTreeHelper.GetParent(up))
                        place = Math.Min(place, holder.ActualWidth);
                    if (Environment.GetEnvironmentVariable("TRACE") != null && sum > place * 0.9 && sum > 100)
                        Console.WriteLine($"    {tab.Name} {width}: a row {sum:0} of {place:0} ({string.Join(" ", Descendants(row).OfType<TextBlock>().Select(t => t.Text).Take(4))})");
                    squeezed.Add(sum > place + 0.5 ? $"a row {sum:0}>{place:0} ({string.Join(" ", Descendants(row).OfType<TextBlock>().Select(t => t.Text).Take(4))})" : null);
                }
                squeezed.RemoveAll(s => s == null);
                Assert.True(squeezed.Count == 0, $"{tab.Name} at {width}: squeezed: {string.Join("; ", squeezed.Take(6))}");
                List<ScrollViewer> scrolls = Descendants(root).OfType<ScrollViewer>().Where(Shown).ToList();
                Assert.True(scrolls.Count >= 2, $"{tab.Name} at {width}: its columns ({scrolls.Count})");
                foreach (ScrollViewer scroll in scrolls)
                {
                    Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualWidth > 200,
                                $"{tab.Name} at {width}: a column at {corner.X:0}, {scroll.ActualWidth:0} wide");
                }
            }
        }
        model.LanesTab.Command.Execute(null);
        NothingLogged("the window laid out");
    }

    // Shown: it and every element above it Visible (IsVisible needs a view on screen).
    private static bool Shown(UIElement element)
    {
        for (DependencyObject at = element; at != null; at = VisualTreeHelper.GetParent(at))
            if (at is UIElement e && e.Visibility != Visibility.Visible)
                return false;
        return true;
    }

    // ((Q1.3) Noesis's own errors reach the tests' log (tests/UI.Tests/Program.cs): a binding to a property that isn't there, in a
    // view, is reported (the binding checker reads the XAML; this is what Noesis itself says at run time).
    public static void NoesisErrorsReachTheLogisticsTestsLog()
    {
        var root = (FrameworkElement)GUI.ParseXaml("<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><TextBlock Text=\"{Binding NoSuchProperty}\"/></Grid>");
        root.DataContext = new WindowStandIn();
        View view = GUI.CreateView(root);
        view.SetSize(200, 100);
        view.Update(0.1);
        view.Update(0.2);
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            bool caught = DynamicCampaignMod.Plugin.Problems.Any(p => p.Contains("NoSuchProperty"));
            string seen = string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(2));
            DynamicCampaignMod.Plugin.Problems.Clear();
            Assert.True(caught, $"a missing property reported by Noesis ({seen})");
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject at)
    {
        int n = VisualTreeHelper.GetChildrenCount(at);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(at, i);
            yield return child;
            foreach (DependencyObject deeper in Descendants(child))
                yield return deeper;
        }
    }

    // Every {Binding a.b} of the Logistics window's XAML is a public property of the model it binds to, each element read against its own
    // data context: the window's model at the root (StripWindowViewModel: ViewWidth, ViewHeight, Body, Header; read from its source), the
    // Logistics view model under DataContext="{Binding Body}", each detail under its own DataContext, each ItemsControl's item template against
    // its items' type, each ContentControl's template against its content's type (the keyed templates, the window's own and the shared
    // styles', checked where they are used); the shared header against the Logistics view model.
    public static void EveryBindingOfTheLogisticsWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "LogisticsWindow.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        Type Window = typeof(UiTestRunner); // (a marker: the window's model, not compiled here)

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(ConvoysViewModel);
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
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding");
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
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            if (local == "ContentControl" && e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Content")?.Value == "{Binding}")
                Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), context, $"{where}/.");
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, Window, "LogisticsWindow");
        // The shared header put in at the window's root (its "include: StripHeader.xaml"): the window's Header is the body's own (IStripPanel).
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(ConvoysViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "Picture", "Gauge", "ShareBar", "FigureBox", "StockLine", "SegmentItem", "PreviewSegmentItem", "TabRow", "KpiBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        Assert.True(checkedTemplates.Count >= 20, $"(the item templates read: {checkedTemplates.Count})");
    }
}
