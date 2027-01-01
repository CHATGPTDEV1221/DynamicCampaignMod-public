using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N6) What the Logistics panel, the base screen and the map's airlift paths read
// (Sim/Lanes/LogisticsReadout; the UI isn't built into the tests): the escort selector's refusal, the base sliders' steps into SetLimits,
// Buy tonnage's gating, the strain's levels and words, the Sea lanes list (ours only, the worst first, the tooltip's causes, fog-safe for
// the enemy's) and the airlifts drawn (ours always, the enemy's only while seen, its cargo never).
internal static class LogisticsPanelTests
{
    private static NavGrid _pacificNav;

    // Pacific 1985 with the tests' plain catalogue, no aircraft and no group at sea, the lanes weighed once.
    private static CampaignSim Pacific(bool fog = false)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = fog;
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.Lanes.Update();
        return sim;
    }

    // A raise without the points for today's difference is refused with the reason (what is needed, what we have), the level kept; with
    // them it pays the difference; a cut, or the same level, costs nothing.
    public static void TheEscortSelectorRefusesARaiseWithoutPoints()
    {
        CampaignSim sim = Pacific();
        string blue = sim.State.PlayerSideId;
        SupplyLane lane = sim.Lanes.Network.LanesOf(blue).First();
        sim.State.Points[blue] = 1;
        string refused = LogisticsReadout.EscortRefusal(sim.State, lane, EscortLevel.Light);
        Assert.True(refused != null && refused.Contains("2 needed") && refused.Contains("you have 1"), $"Light refused with the reason: {refused}");
        Assert.True(sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Light)?.Contains("Not enough points") == true
                    && sim.Attrition.GetEscortLevel(lane.Key) == EscortLevel.None && sim.State.PointsOf(blue) == 1, "the sim refuses it too, nothing paid");
        Assert.True(LogisticsReadout.EscortRefusal(sim.State, lane, EscortLevel.None) == null && LogisticsReadout.RaiseCost(sim.State, lane, EscortLevel.None) == 0, "None is free");
        sim.State.Points[blue] = 10;
        Assert.True(LogisticsReadout.EscortRefusal(sim.State, lane, EscortLevel.Strong) == null && LogisticsReadout.RaiseCost(sim.State, lane, EscortLevel.Strong) == 5, "Strong: 5 now");
        Assert.True(sim.Attrition.SetEscortLevel(lane.Key, EscortLevel.Strong) == null && sim.State.PointsOf(blue) == 5, "paid at once");
        Assert.True(LogisticsReadout.RaiseCost(sim.State, lane, EscortLevel.Light) == 0 && LogisticsReadout.EscortRefusal(sim.State, lane, EscortLevel.Light) == null,
                    "a cut costs nothing");
        LogisticsReadout.LaneLine line = LogisticsReadout.LanesOf(sim, blue).Single(l => l.Key == lane.Key);
        Assert.True(line.Level == EscortLevel.Strong, "the list shows the level set");
    }

    // The sliders move in 10 % steps on the grid, clamped to 0-100 %, and set the base's limits (its holder's), which its lane asks by.
    public static void TheSlidersStepIntoTheBasesLimits()
    {
        Assert.True(LogisticsReadout.LimitStep == 0.05, "steps of 5 %");
        Assert.True(Math.Abs(LogisticsReadout.Step(1, -1) - 0.95) < 1e-9 && Math.Abs(LogisticsReadout.Step(0.3, 1) - 0.35) < 1e-9, "a step of 5 %");
        Assert.True(LogisticsReadout.Step(0.97, 1) == 1 && LogisticsReadout.Step(0.02, -1) == 0 && LogisticsReadout.Step(1, 1) == 1 && LogisticsReadout.Step(0, -1) == 0,
                    "on the grid, within 0-100 %");
        CampaignSim sim = Pacific();
        string blue = sim.State.PlayerSideId;
        foreach (BaseDefinition b in Supply.Destinations(sim.State, blue))
        {
            BaseStock stock = sim.State.StockOf(b.id);
            foreach (string key in stock.Ammo.Keys.ToList())
                stock.Ammo[key] = 0;
            stock.ShipFuelT = stock.JetFuelT = 0;
        }
        sim.Flow.Invalidate();
        LaneFlowRow row = sim.Flow.FlowOf(blue).Rows.First(r => r.AskT > 0 && !r.Lane.TopUp);
        double before = row.LackShipFuelT;
        double fuel = 1;
        for (int i = 0; i < 10; i++)
            fuel = LogisticsReadout.Step(fuel, -1);
        Assert.True(sim.Flow.SetLimits(row.To.id, sim.Flow.LimitsOf(row.To.id).Weapons, fuel) == null, "set");
        SupplyLimits limits = sim.Flow.LimitsOf(row.To.id);
        Assert.True(Math.Abs(limits.Fuel - 0.5) < 1e-9 && limits.Weapons == 1, $"fuel 50 %, weapons kept ({limits.Weapons}/{limits.Fuel})");
        LaneFlowRow after = sim.Flow.RowOf(row.Lane.Key);
        Assert.True(after.LackShipFuelT < before, $"its lane asks for less fuel ({before:0} > {after.LackShipFuelT:0} t)");
    }

    // Buy tonnage greys with the reason while short of the 60 points (what we have), and buys 5 % of the need with them.
    public static void BuyTonnageIsGatedByPoints()
    {
        CampaignSim sim = Pacific();
        string blue = sim.State.PlayerSideId;
        sim.State.Points[blue] = LaneFlow.BuyCost - 1;
        string refused = sim.Flow.BuyRefusal(blue);
        Assert.True(refused != null && refused.Contains("60 needed") && refused.Contains($"you have {LaneFlow.BuyCost - 1}"), $"short: {refused}");
        Assert.True(sim.Flow.BuyTonnage(blue) == refused, "the buy refused the same");
        sim.State.Points[blue] = LaneFlow.BuyCost;
        double before = sim.Flow.TonnageOf(blue), need = sim.Flow.NeedOf(blue);
        Assert.True(sim.Flow.BuyRefusal(blue) == null && sim.Flow.BuyTonnage(blue) == null, "with 60: bought");
        Assert.InRange(sim.Flow.TonnageOf(blue) - before, need * 0.05 * 0.999, need * 0.05 * 1.001, "5 % of the need");
        Assert.True(sim.State.PointsOf(blue) == 0 && sim.Flow.BuyRefusal(blue) != null, "paid; greyed again");
        Assert.True(LogisticsReadout.PoolLine(sim, blue).Contains("% of what the lanes need"), "the pool line: tonnes and share");
    }

    // Strain: green under 80 %, amber to 100 %, red past it; its words: a percentage, "no tonnage" (asked with nothing to carry), "nothing
    // asked".
    public static void StrainLevelsAndWords()
    {
        Assert.True(LaneFlow.StrainLevelOf(0.79) == StrainLevel.Green && LaneFlow.StrainLevelOf(0.8) == StrainLevel.Amber
                    && LaneFlow.StrainLevelOf(1.0) == StrainLevel.Amber && LaneFlow.StrainLevelOf(1.01) == StrainLevel.Red
                    && LaneFlow.StrainLevelOf(double.PositiveInfinity) == StrainLevel.Red, "the levels");
        Assert.True(LogisticsReadout.StrainText(0.854) == "85 %" && LogisticsReadout.StrainText(double.PositiveInfinity) == "no tonnage"
                    && LogisticsReadout.StrainText(0) == "no ask", "the words");
        Assert.True(LogisticsReadout.SideStrainTip.Contains($"{LaneFlow.StrainAmber * 100:0} %") && LogisticsReadout.StepUpTip == "5 % more"
                    && LogisticsReadout.EscortsTip.Contains($"Light {LaneAttrition.LightCost}") && LogisticsReadout.DepotDamageTip.Contains($"{DepotStrikes.CutPerStrike * 100:0} %"),
                    "the tooltips follow the constants");
    }

    // (Audit L46) A lane asks nothing either because its base needs nothing or because its depot has nothing to give: told apart by its
    // lack (a day's ask is a third of the lack, so a base a few tonnes short of a full depot asks under 1 t too).
    // A base 2 t short of a full depot: nothing more needed, nothing limits it by stocks. 30 t short of a depot with nothing: nothing comes,
    // limited by the depot's stocks (nothing to spare). With 4 t to give (its ask cut from 10 to 4 t a day): an inflow, limited by its
    // stocks (little to spare). With 8 t (cut to 8 of 10) or all 30 t: no stocks limit, whatever its merchant tonnage. (Mixed
    // items: 4 t short, 1.1 t to give of what it hardly lacks, asking 0.4 t a day: starved, never "nothing more needed now".)
    public static void ADepotWithNothingToSpareIsToldApartFromABaseThatNeedsNothing()
    {
        CampaignSim sim = Pacific();
        string blue = sim.State.PlayerSideId;
        LaneFlowRow row = sim.Flow.FlowOf(blue).Rows.First(r => !r.Lane.TopUp && sim.Flow.RowOf(r.To) == r && LogisticsReadout.FirstDelivery(sim, r.To) == null);
        row.OutputCut = 0;
        row.Strain = 0;
        row.AskStoreT = 0;
        string Line(double lackT, double availT, double askT)
        {
            row.LackT = lackT;
            row.AvailT = availT;
            row.AskT = askT;
            return LogisticsReadout.InflowLine(sim, row.To);
        }
        string spare = $"{row.From.name}'s stocks";
        string shortOfFull = Line(2, 2, 2 / LaneFlow.AskDays);
        Assert.True(!LogisticsReadout.Starved(row) && !LogisticsReadout.LittleSpare(row) && shortOfFull.Contains("nothing more needed now") && !shortOfFull.Contains(spare),
                    $"2 t short of a full depot: {shortOfFull}");
        string empty = Line(30, 0, 0);
        Assert.True(LogisticsReadout.Starved(row) && empty.Contains("nothing comes now") && empty.Contains(spare + " (nothing to spare)"), $"a depot with nothing: {empty}");
        string little = Line(30, 4, 4);
        Assert.True(!LogisticsReadout.Starved(row) && little.Contains("Inflow about") && little.Contains(spare + " (little to spare)"), $"a depot with little: {little}");
        string enough = Line(30, 8, 8);
        Assert.True(!LogisticsReadout.Starved(row) && !LogisticsReadout.LittleSpare(row) && !enough.Contains(spare), $"a depot with most of it: {enough}");
        string plenty = Line(30, 30, 10);
        Assert.True(!LogisticsReadout.Starved(row) && !LogisticsReadout.LittleSpare(row) && !plenty.Contains(spare), $"a depot with plenty: {plenty}");
        row.Strain = LaneFlow.StrainRed + 1;
        string tonnage = Line(30, 30, 10);
        Assert.True(tonnage.Contains("merchant tonnage") && !tonnage.Contains(spare), $"merchant tonnage binding, not its stocks: {tonnage}");
        row.Strain = 0;
        string mixed = Line(4, 1.1, 0.4);
        Assert.True(LogisticsReadout.Starved(row) && mixed.Contains("nothing comes now") && !mixed.Contains("nothing more needed"), $"mixed items: {mixed}");
    }

    // (Audit L46) A fleet base (a hub, twice a port's stock) full to its own target, its storage for its feeders open, its depot
    // empty: its own lack is nothing, so it is not starved ("full", not a red "nothing to spare"); the storage is not its lack.
    public static void AFullHubWithItsStorageOpenIsNotStarved()
    {
        CampaignSim sim = Pacific();
        CampaignState state = sim.State;
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.id == "guam" || b.port == "guam" || b.id == "pearl_harbor"))
        {
            BaseStock stock = state.StockOf(b.id);
            foreach (string ammo in stock.Ammo.Keys.ToList())
                stock.Ammo[ammo] = 0;
            stock.ShipFuelT = stock.JetFuelT = 0;
        }
        state.StockOf("guam").Add(sim.Supply.TargetWithAirfields(state.Base("guam")));
        sim.Flow.Invalidate();
        LaneFlowRow trunk = sim.Flow.RowOf("pearl_harbor>guam");
        Assert.True(trunk != null && trunk.Lane.Trunk && trunk.StoreShipFuelT >= 1, $"Guam's storage open ({trunk?.StoreShipFuelT:N0} t of fuel)");
        Assert.True(trunk.LackT < 1 && !LogisticsReadout.Starved(trunk) && !LogisticsReadout.LittleSpare(trunk),
                    $"full to its own target: lacks {trunk.LackT:N1} t, starved {LogisticsReadout.Starved(trunk)}");
        string line = LogisticsReadout.InflowLine(sim, state.Base("guam"));
        Assert.True(line != null && !line.Contains("nothing comes now"), line);
    }

    // The Sea lanes tab lists the side's own lanes only, the worst first, each with its weakest segment and where it is, the causes in the
    // tooltip's words; an enemy segment's causes as the fog lets us know them (its contacts and groups never).
    public static void SeaLanesAreOursWorstFirstAndFogSafe()
    {
        CampaignSim sim = Pacific();
        string blue = sim.State.PlayerSideId;
        var lines = LogisticsReadout.LanesOf(sim, blue);
        Assert.True(lines.Count > 3 && lines.All(l => l.Lane.SideId == blue), $"ours only ({lines.Count})");
        for (int i = 1; i < lines.Count; i++)
            Assert.True(lines[i - 1].Quality <= lines[i].Quality, "the worst first");
        Assert.True(lines.All(l => l.Weakest != null && l.WeakestPlace.Contains("nm from")), "each its weakest segment and where");
        foreach (var line in lines)
        {
            LaneSegmentState record = sim.Lanes.StateOf(line.Weakest);
            Assert.True(line.Causes.Count >= record.Causes.Count, "our own causes all listed");
            Assert.True(record.Causes.All(c => line.Causes.Any(t => t.EndsWith(c.Text))), "in the tooltip's words");
        }
        LaneSegment enemy = sim.Lanes.Network.Segments.First(s => s.SideId != blue);
        var fake = new LaneSegmentState { Id = enemy.Id, SideId = enemy.SideId };
        fake.Causes.Add(new LaneCause { Kind = LaneCauseKind.Submarine, Text = "Submarine contact (theirs)", Points = -30 });
        fake.Causes.Add(new LaneCause { Kind = LaneCauseKind.Airfield, Text = "Our airfield near it", Points = -20 });
        var shown = LogisticsReadout.CauseLines(sim.State, enemy, fake, blue);
        Assert.True(!shown.Any(t => t.Contains("Submarine")) && shown.Any(t => t.Contains("airfield")), $"the enemy's: fog-safe ({string.Join(" | ", shown)})");
        Assert.True(shown.Contains("−20  Our airfield near it"), "the points first, as the tooltip");
    }

    // What the panels' XAML relies on (the views the tests can't run): the Sea lanes tab with its escort choices and Show, the bases'
    // sliders, Buy tonnage greyed with its reason shown, the base screen's inflow line, and the stale convoy wording gone.
    public static void TheLogisticsXamlIsWired()
    {
        string ui = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));
        // ((Rework Q1.0) The Logistics panel a full window of its own now.)
        var bar = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(ui, "Strategy", "Panels", "LogisticsWindow.xaml"));
        string Attr(System.Xml.Linq.XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;
        bool Has(string attr, string value) => bar.Descendants().Any(e => Attr(e, attr) == value);
        Assert.True(Has("Visibility", "{Binding LanesTab.Visibility}") && Has("ItemsSource", "{Binding SeaLanes}"), "the Sea lanes tab");
        // ((Rework Q1.3, view 9) The three escort choices one segmented switch.) ((1.0.3, B13) Its
        // segments the kit's PreviewSegmentItem (a pick previewed in the orange outline), the lane's Set beside them.)
        Assert.True(bar.Descendants().Any(e => Attr(e, "ItemsSource") == "{Binding Escorts}" && Attr(e, "ItemTemplate") == "{StaticResource PreviewSegmentItem}")
                    && Has("Command", "{Binding SetCommand}") && Has("Command", "{Binding ShowCommand}"), "escort choices, Set and Show");
        Assert.True(new[] { "WeaponsDownCommand", "WeaponsUpCommand", "FuelDownCommand", "FuelUpCommand" }.All(c => Has("Command", "{Binding " + c + "}")), "the sliders");
        var buy = bar.Descendants().Single(e => Attr(e, "Command") == "{Binding BuyCommand}" && Attr(e, "ToolTip") == "{Binding BuyTip}");
        Assert.True(Attr(buy, "IsEnabled") == "{Binding CanBuy}" && Attr(buy, "ToolTipService.ShowOnDisabled") == "True" && Attr(buy, "Content") == "{Binding BuyText}",
                    "Buy tonnage greys and says why");
        string text = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Strategy", "Panels", "LogisticsWindow.xaml"));
        Assert.True(!text.Contains("send convoys to bases") && !text.Contains("a convoy sails once") && !text.Contains("its convoys come from"), "no routine convoys in the panel's words");
        // (The rules' numbers come from the view models (LogisticsReadout's tips), not written into the XAML.)
        Assert.True(new[] { "SideStrainTip", "QualityTip", "LaneStrainTip", "EscortsTip", "StrainTip", "LimitsTip", "StepDownTip", "StepUpTip", "PriorityTip", "DamageTip" }
                        .All(t => Has("ToolTip", "{Binding " + t + "}")) && Has("ToolTip", "{Binding LanesHelp}") && Has("ToolTip", "{Binding EscortRule}"),
                    "the tooltips bound ((rework Q1.3) the lanes' help and the escorts' rule in (i) tooltips)");
        Assert.True(!text.Contains("10 % less") && !text.Contains("Light 2, Strong 5") && !text.Contains("High 3, Medium 2") && !text.Contains("25 % for 2 days"), "no rule numbers in the XAML");
        string screen = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Base", "BaseScreenViewModel.cs"));
        Assert.True(screen.Contains("LogisticsReadout.InflowLine(_sim, Base)") && !screen.Contains("sends convoys"), "the base screen's inflow and limiting segment");
        Assert.True(!System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Base", "BaseScreen.xaml")).Contains("\"Income, supply level, convoys and airlifts\""), "its Base tab's tooltip");
        string layer = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Map", "LaneLayer.cs"));
        Assert.True(layer.Contains("LogisticsReadout.AirliftShown(") && layer.Contains("LogisticsReadout.AirliftTip(") && layer.Contains("LogisticsReadout.CauseLines("),
                    "the map's airlift paths (the tooltip made when hovered), and the causes in shared words");
        string panel = System.IO.File.ReadAllText(System.IO.Path.Combine(ui, "Strategy", "ConvoysViewModel.cs"));
        Assert.True(!panel.Contains("›"), "the arrow glyph used elsewhere");
    }

    // Our airlifts are always drawn, with their cargo; the enemy's only while our side sees the flight and has identified it (or with the
    // fog off), its type and count as the contact saw them, never with its cargo.
    public static void AirliftPathsFollowTheFog()
    {
        CampaignSim sim = Pacific(fog: true);
        CampaignState state = sim.State;
        string blue = state.PlayerSideId, red = state.Definition.sides.First(s => s.id != blue).id;
        BaseDefinition ourHome = state.Definition.bases.First(b => state.OwnerOf(b.id) == blue && b.kind == BaseKind.AirBase);
        BaseDefinition ourField = state.Definition.bases.Last(b => state.OwnerOf(b.id) == blue && b.kind == BaseKind.AirBase);
        BaseDefinition theirHome = state.Definition.bases.First(b => state.OwnerOf(b.id) == red && b.kind == BaseKind.AirBase);
        BaseDefinition theirField = state.Definition.bases.Last(b => state.OwnerOf(b.id) == red && b.kind == BaseKind.AirBase);
        Flight Make(int id, string side, BaseDefinition home, BaseDefinition field)
        {
            var f = new Flight { Id = id, SideId = side, Name = "Airlift", UnitIni = "usaf_c-141b", LandingBaseId = home.id, Position = state.Position(home) };
            f.Airlift = new AirliftLoad { ToBaseId = field.id, FieldId = field.id, Airframes = 0 };
            f.Airlift.Cargo.JetFuelT = 40;
            f.Route.Add(new RoutePoint { Point = state.Position(field), IsWaypoint = true });
            state.Flights.Add(f);
            return f;
        }
        Flight ours = Make(900001, blue, ourHome, ourField), theirs = Make(900002, red, theirHome, theirField);
        // (Theirs flies 3 Il-62s; its contact saw 2.)
        for (int i = 0; i < 3; i++)
            theirs.Airframes.Add(new Airframe { UnitIni = "civ_il-62" });
        theirs.UnitIni = "civ_il-62";
        state.IntelOf(blue).Contacts.Remove(theirs.Id);
        var pair = new MultiplayerJointOrdersTests.Pair(sim, Pacific(fog: true));
        Assert.True(pair.Guest.GuestAirlifts.Count == 0, "no hidden airlift data");
        Assert.True(LogisticsReadout.AirliftShown(state, ours) && LogisticsReadout.AirliftEnds(state, ours, out BaseDefinition from, out BaseDefinition to)
                    && from == ourHome && to == ourField, "ours drawn, from its home to its field");
        Assert.True(LogisticsReadout.AirliftTip(state, sim.Catalog, ours).Body.Contains("40 t of fuel"), "ours, with its cargo");
        Assert.True(!LogisticsReadout.AirliftShown(state, theirs), "theirs unseen: not drawn");
        var contact = new Contact { MoverId = theirs.Id, Kind = ContactKind.Air, Position = theirs.Position, LastSeen = state.Now, SideId = red, Count = 2 };
        contact.Units.AddRange(new[] { "civ_il-62", "civ_il-62" });
        state.IntelOf(blue).Contacts[theirs.Id] = contact;
        Assert.True(!LogisticsReadout.AirliftShown(state, theirs), "seen but not identified: not drawn");
        pair.Sync();
        Assert.True(pair.Guest.GuestAirlifts.Count == 0, "identification required to share the lane");
        contact.Identified = true;
        Assert.True(LogisticsReadout.AirliftShown(state, theirs), "identified: drawn");
        var (head, body) = LogisticsReadout.AirliftTip(state, sim.Catalog, theirs);
        Assert.True(head.StartsWith("Enemy airlift to " + theirField.name) && body.Contains("arriv") && body.Contains("Cargo not known") && !body.Contains("40 t"),
                    $"its destination and arrival, never its cargo ({head} / {body})");
        Assert.True(body.Contains("2 civ_il-62") && !body.Contains("3 "), $"the type and count its contact saw, not the flight's ({body})");
        pair.Sync();
        var visible = pair.Guest.GuestAirlifts.Single();
        Assert.True(visible.Key < 0 && visible.Value.From == theirHome.id && visible.Value.To == theirField.id &&
            visible.Value.Head == head && visible.Value.Body == body && !pair.Guest.State.Flights.Any(f => f.Id == theirs.Id),
            "the guest sees only the public route and masked tooltip");
        contact.LastSeen = state.Now.AddHours(-48);
        pair.Sync();
        Assert.True(pair.Guest.GuestAirlifts.Count == 0, "a stale flight cannot hold its route");
        Assert.True(!LogisticsReadout.AirliftShown(state, theirs), "a stale contact: not drawn");
        state.Definition.fogOfWar = false;
        Assert.True(LogisticsReadout.AirliftShown(state, theirs), "the fog off: every airlift");
        pair = new MultiplayerJointOrdersTests.Pair(sim, Pacific(fog: false));
        Assert.True(pair.Guest.GuestAirlifts.Count == 1, "known airlift with fog off");
        theirs.Airlift = null;
        pair.Sync();
        Assert.True(pair.Guest.GuestAirlifts.Count == 0, "empty transport keeps no guest lane");
        Assert.True(!LogisticsReadout.AirliftShown(state, theirs), "a transport with no load (home, empty) isn't an airlift");
    }
}
