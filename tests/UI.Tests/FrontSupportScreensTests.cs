using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// (Rework G10, stage B) The squadron on the front on the real view models: the order's card and briefing,
// AIR OPS (the button, the fronts' list, assigned, blocked, Recall), the map's mark and the MISSION panel of a sortie.
internal static class FrontSupportScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures, IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private const string Blue = "blue", Red = "red", Korea = "korea", Tsuiki = "tsuiki", Bomber = "usaf_b-52g";

    private static LoadoutSpec[] Loads(string ini) => ini == Bomber
        ? new[]
        {
            new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 },
            new LoadoutSpec { Name = "CAS", ReadyUpMinutes = 15, CoolDownMinutes = 120, RangeFactor = 1, Weapons = { ["bomb"] = 6 }, FuelKg = 20000 },
        }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    private static void InWar(Action<CampaignSim> test)
    {
        var previous = FixedCatalog.ExtraLoadouts;
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.warPlan = new List<WarPlanEntry>();
            definition.ground.airDefence.Clear();
            _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
            sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = previous;
        }
    }

    private static Squadron Based(CampaignSim sim, string baseId = Tsuiki)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = baseId;
        while (wing.Airframes.Count > 4)
            wing.Airframes.RemoveAt(wing.Airframes.Count - 1);
        while (wing.Airframes.Count < 4)
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Ready;
        sim.State.StockOf(baseId).JetFuelT = 5000;
        return wing;
    }

    private static AdmiraltyOrder Underway(CampaignSim sim)
    {
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(order != null && sim.Admiralty.Accept(order) == null, "(under way)");
        return order;
    }

    private static AirOpsViewModel AirOps(CampaignSim sim, string unit = Bomber, string baseId = Tsuiki)
    {
        var model = new AirOpsViewModel(sim, new Pictures(), sim.State.Base(baseId), unit, m => { });
        model.Refresh();
        return model;
    }

    private static void Advance(CampaignSim sim, double minutes)
    {
        DateTime end = sim.State.Now.AddMinutes(minutes);
        while (sim.State.Now < end)
        {
            sim.Advance(sim.State.Now.AddMinutes(1));
            sim.State.PendingEngagement = null;
        }
    }

    private static Flight Out(CampaignSim sim)
    {
        for (int i = 0; i < 180 && !sim.State.Flights.Any(f => f.FrontSupportId != 0); i++)
            Advance(sim, 1);
        return sim.State.Flights.First(f => f.FrontSupportId != 0);
    }

    private static Flight Over(CampaignSim sim)
    {
        for (int i = 0; i < 240 && !sim.State.Flights.Any(f => f.Mission?.Kind == MissionKind.FrontSupport && f.Mission.HoldSince != null); i++)
            Advance(sim, 1);
        return sim.State.Flights.First(f => f.Mission?.HoldSince != null);
    }

    private static void Assigned(CampaignSim sim, AirOpsViewModel model)
    {
        model.FrontCommand.Execute(null);
        model.FrontGoCommand.Execute(null);
    }

    // --- The order -----------------------------------------------------------------------------------------------------------------------------------------

    private static string Fact(AdmiraltyViewModel model, string label) => model.Brief.Facts.Single(f => f.Label == label).Value;

    public static void TheOrderReadsAsDesigned() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        model.Refresh();
        model.Refresh();
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "AIR SUPPORT" && card.Title == "Air support on the Korea front" && card.Situation == "Front support · up to 5 days" && card.Chips.Single() == "Serves the Korea front" && card.Reward == "+80 renown · +100 pts", $"{card.Tag}, {card.Situation}, {card.Reward}");
        card.SelectCommand.Execute(null);
        OrderBrief b = model.Brief;
        Assert.True(b.Text == "Put a strike squadron on the Korea front from AIR OPS. It launches by itself each day, flies to the front, bombs, comes home and re-arms. The order is done after 3 days on which aircraft reached the front, within 5 days.", b.Text);
        Assert.True(b.EffectHead == "WHAT IT DOES" && b.Effect == "8 strike aircraft on the front take 30 % off the enemy's attack and defence there; fewer count pro rata, so 4 take 15 %. Squadrons add up, to 8.", b.Effect);
        Assert.True(b.Why == "The Korea front is being fought, and your aircraft reach it." && b.ChartCaption == "Front of the order", b.Why);
        Assert.True(b.How == "In AIR OPS pick a squadron with a strike loadout, press FRONT SUPPORT and choose the front: once, and it flies by itself.", b.How);
        Assert.True(b.HowNote.StartsWith("Enemy fighters can intercept it on the way; over the front, ground fire takes about 1 aircraft in 25 a day."), b.HowNote);
        Assert.True(b.Reach.Any(r => r.From == "JASDF Tsuiki" && r.What.Contains("43rd Bomb Wing")), "who can reach it");
        Assert.True(Fact(model, "NEEDED") == "3 days of aircraft at the front", Fact(model, "NEEDED"));
        Assert.True(b.FrontLine != null, "the line on the chart");
    });

    public static void CareerCardIsInPoints() => InWar(sim =>
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        Assert.True(Career.SetPlayerNode(sim.State, sim.State.Command.FleetOf(sim.State.Command.NodeOfBase(Tsuiki)), tell: false) == null, "(a fleet post: orders come as offers)");
        Promotions.Tick(sim.State, sim.Catalog);
        Based(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        model.Refresh();
        model.Refresh();
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Reward == "+10 promotion points", card.Reward);
        card.SelectCommand.Execute(null);
        Assert.True(model.Brief.HowNote.StartsWith("Only strikes by your own command count."), model.Brief.HowNote);
        Assert.True(Fact(model, "REWARD").Contains("+10 promotion points"), Fact(model, "REWARD"));
    });

    // --- AIR OPS --------------------------------------------------------------------------------------------------------------------------------------------

    public static void TheButtonFollowsTheLoadout() => InWar(sim =>
    {
        Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assert.True(model.FrontEnabled && model.FrontTip == "Put this squadron on a front under an air support order: once, and it flies by itself.", model.FrontTip);
        model.Loadouts.Single(c => c.Name == "CAS").Command.Execute(null);
        Assert.True(model.FrontEnabled, "CAS too");
        model.Loadouts.Single(c => c.Name == "AirToAir").Command.Execute(null);
        Assert.True(!model.FrontEnabled && model.FrontTip.StartsWith("AirToAir is no strike loadout"), model.FrontTip);
    });

    public static void NoStrikeLoadoutGreysIt() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        wing.Airframes[0].UnitIni = "usaf_f-4e";
        AirOpsViewModel model = AirOps(sim, "usaf_f-4e");
        Assert.True(!model.FrontEnabled, "greyed");
        Assert.True(model.FrontTip.EndsWith(" has no strike loadout: it can't go on a front."), model.FrontTip);
    });

    // (A campaign with no land war: greyed, with its reason, no empty list.)
    public static void NoLandWarGreysIt() => InWar(sim =>
    {
        Based(sim);
        sim.Supports.Fronts = null;
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assert.True(!model.FrontEnabled && model.FrontTip == FrontSupports.NoLandWar, model.FrontTip);
    });

    public static void ThePickListReadsAsDesigned() => InWar(sim =>
    {
        Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        model.FrontCommand.Execute(null);
        Assert.True(model.FrontListVisibility == Visibility.Visible && model.LoadoutColumnVisibility == Visibility.Collapsed, "the list in the loadouts' place");
        FrontRow korea = model.FrontRows.First();
        Assert.True(korea.Front == "Korea" && korea.Order == "Air support, 5 days left" && korea.OnIt == "0 of 8" && korea.Gives == "enemy −15 %" && korea.Can && korea.Selected, $"{korea.Order}, {korea.OnIt}, {korea.Gives}");
        Assert.True(model.FrontHead.StartsWith("FRONT SUPPORT 4 × ") && model.FrontHead.EndsWith(" · STRIKEHEAVY"), model.FrontHead);
        Assert.True(!model.FrontHead.Split('·')[1].Any(char.IsDigit), $"its callsign without the flight's number, as VIPER: {model.FrontHead}");
        Assert.True(model.FrontNote.StartsWith("radius ≈ 552 nm · launches "), model.FrontNote);
        Assert.True(model.FrontFoot.StartsWith("Launches by itself each day at ") && model.FrontFoot.Contains("over the front about"), model.FrontFoot);
        Assert.True(model.FrontHint == "Assigned once: it needs no mission. It flies until the order ends or you recall it." && model.FrontGoEnabled, model.FrontHint);
        Assert.True(model.FrontRows.Skip(1).All(r => !r.Can && r.Opacity == 0.45), "the others greyed");
        Assert.True(model.FrontRows.Any(r => r.Order == "No order for it" || r.Order == "Quiet, no order for it" || r.Order.StartsWith("Too far")), "with their reasons");
        model.FrontBackCommand.Execute(null);
        Assert.True(model.FrontListVisibility == Visibility.Collapsed && model.LoadoutColumnVisibility == Visibility.Visible, "BACK");
    });

    public static void MultiplayerPausedSupportCreditAppearsOnBothOpenFlightLines() => InWar(host => InWar(guest =>
    {
        var squadron = Based(host);
        var order = Underway(host);
        Assert.True(host.Supports.Assign(squadron, Bomber, "StrikeHeavy", 4, "Flight", Korea) == null, "support");
        var pair = new SharedMapFixture(host, guest);
        var home = AirOps(host);
        var away = AirOps(guest);
        string Read(AirOpsViewModel panel)
        {
            panel.Refresh();
            return panel.FrontLines.Single().Info;
        }
        var before = Read(away);
        Assert.True(before == Read(home) && before.Contains("would give"), "awaiting arrival");
        var held = host.State.Now;
        var effect = FrontEffects.AirKey(Korea, squadron.Id, 0, Bomber);
        host.Fronts.Effects.OverFront(effect, host.Fronts.Sides.First(id => id != Blue), Korea, 4,
            held.AddHours(FrontSupports.EffectHours));
        pair.Sync();
        string active = Read(away);
        Assert.True(active == Read(home) && active != before && !active.Contains("would give"), "credit changed on its own");
        order.Progress++;
        pair.Sync();
        Assert.True(Read(away) == Read(home) && Read(away) != active && guest.State.Now == held,
            "new credit appears without waiting for another minute");
    }));

    public static void MultiplayerAnAssignedSquadronCannotHideAnotherFreePool() => InWar(host => InWar(guest =>
    {
        var busy = Based(host);
        Underway(host);
        Assert.True(host.Supports.Assign(busy, Bomber, "StrikeHeavy", 4, "Flight", Korea) == null, "reserve first squadron");
        var free = new Squadron { Id = host.State.NextId(), BaseId = Tsuiki, SideId = Blue, Name = "Detachment" };
        for (int i = 0; i < 2; ++i)
            free.Airframes.Add(new Airframe { Id = host.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        host.State.Squadrons.Add(free);
        host.State.StockOf(Tsuiki).Add(SupplyClasses.Key(SupplyClass.Bomb), 500);
        var pair = new SharedMapFixture(host, guest);
        foreach (var seat in new[] { host, guest })
        {
            var panel = AirOps(seat);
            panel.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
            Assert.True(panel.Count == 2 && panel.OfReady.Contains(free.Name), "name the free pool");
            if (seat == guest) panel.ReadyCommand.Execute(null);
        }
        Assert.True(pair.Sent.Single().Squadron == free.Id, "submitted the free squadron");
        pair.Deliver();
        Assert.True(host.State.PendingFlights.Single(p => p.SquadronId == free.Id).Airframes.Count == 2 &&
            guest.State.FrontSupports.Single().SquadronId == busy.Id, "original reservation stays in place");
    }));

    public static void MultiplayerFrontChoiceStaysWithTheReviewedOrder() => InWar(host => InWar(guest =>
    {
        Based(host);
        var first = Underway(host);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        MapRequest sent = null;
        guest.SubmitOrder = request =>
        {
            Assert.True(seat.Pending.Track(request, 0), "one submission");
            sent = GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(request));
        };
        void Present()
        {
            Assert.True(seat.Receive(link.Capture("Map", true, 0), true), "support map");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
            seat.Pending.Tick(seat.Frame, 0, seat.PresentedSync, _ => { });
        }
        void Accept()
        {
            Assert.True(sent != null, "guest requested a change");
            var result = link.Handle(sent, "Map");
            Assert.True(result.Error == null, result.Error ?? "support order accepted");
            seat.Pending.Receive(result);
            sent = null;
            Present();
        }
        Present();
        var owner = AirOps(host);
        var client = AirOps(guest);
        foreach (var panel in new[] { owner, client })
        {
            panel.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
            panel.FrontCommand.Execute(null);
            Assert.True(panel.FrontGoEnabled && panel.FrontRows.Single(r => r.Selected).OrderId == first.Id,
                "both players see the first active order");
        }
        first.Status = OrderStatus.Completed;
        var next = Underway(host);
        Present();
        foreach (var panel in new[] { owner, client })
        {
            panel.FrontGoCommand.Execute(null);
            Assert.True(sent == null && host.State.FrontSupports.Count == 0 && guest.State.FrontSupports.Count == 0 &&
                panel.FrontListVisibility == Visibility.Collapsed && panel.Message.Contains("changed"),
                "a replacement on the same front needs a fresh choice");
        }
        client.FrontCommand.Execute(null);
        client.FrontGoCommand.Execute(null);
        Accept();
        Assert.True(host.State.FrontSupports.Single().OrderId == next.Id &&
            guest.State.FrontSupports.Single().OrderId == next.Id, "fresh assignment on both maps");

        var flight = Out(host);
        Present();
        var copy = (Flight)guest.State.Mover(flight.Id);
        Assert.True(SharedMissions.RecallSupport(guest, copy) == null && sent != null &&
            !copy.Returning && guest.Supports.Of(copy) != null && !flight.Returning,
            "the mission panel waits for the host before recalling the squadron");
        Accept();
        Assert.True(flight.Returning && copy.Returning && host.Supports.Of(flight) == null && guest.Supports.Of(copy) == null,
            "recall ends the assignment and brings the flight home on both maps");
    }));

    public static void TooFarAway() => InWar(sim =>
    {
        Based(sim, "misawa");
        FixedCatalog.ExtraLoadouts = ini => ini == Bomber ? new[] { new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 0.2, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 } } : new LoadoutSpec[0];
        Underway(sim);
        AirOpsViewModel model = AirOps(sim, Bomber, "misawa");
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        model.FrontCommand.Execute(null);
        FrontRow korea = model.FrontRows.Single(r => r.Front == "Korea");
        Assert.True(!korea.Can && korea.Warned && korea.Order.StartsWith("Too far: radius ≈ ") && !model.FrontGoEnabled, korea.Order);
        Assert.True(model.FrontFoot == "Nothing to assign: no fought front under an order is within this loadout's radius." && model.FrontHint == "Rebase it nearer the front, or put a squadron in reach on it." && model.FrontGoTip == "Out of reach", model.FrontFoot);
    });

    // ((1.0.1 frontSupport, item 8) 12 bombers, 4 put on Korea: the row "4 on front support: Korea · 8 free", the loadouts
    // lit, How many "of 8 free" with the buttons, FRONT SUPPORT off, the line under them; no red blocked line. LAUNCH arms only free ones.
    public static void SomeOnAFrontTheRestAreFree() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        while (wing.Airframes.Count < 12)
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        sim.State.StockOf(Tsuiki).Add(SupplyClasses.Key(SupplyClass.Bomb), 500);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assert.True(model.CountText == "4", $"(4 to put on it: {model.CountText})");
        Assigned(sim, model);
        Assert.True(sim.State.FrontSupports.Single().Count == 4, "(4 assigned)");
        model.Refresh();
        Assert.True(model.Types.Single(t => t.Key == Bomber).Second == "4 on front support: Korea · 8 free", model.Types.Single(t => t.Key == Bomber).Second);
        Assert.True(model.PickVisibility == Visibility.Visible && model.OfReady == "of 8 free" && model.FrontBlockedVisibility == Visibility.Collapsed, $"{model.OfReady} {model.FrontBlocked}");
        Assert.True(model.Loadouts.All(c => c.Opacity == 1) && model.Loadouts.Any(c => c.Selected), "its loadouts lit");
        Assert.True(!model.FrontEnabled && model.FrontTip == FrontSupports.Busy, "FRONT SUPPORT off: " + model.FrontTip);
        Assert.True(model.FrontHeld == "4 stay for the Korea front and launch by themselves; Recall below frees them." && model.FrontHeldVisibility == Visibility.Visible, model.FrontHeld);
        var alternate = model.Loadouts.First(c => c.Name != "StrikeHeavy");
        alternate.Command.Execute(null);
        Assert.True(alternate.Selected && model.Loadouts.Count(c => c.Selected) == 1, "free aircraft can choose another loadout");
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.MostCommand.Execute(null);
        Assert.True(model.CountText == "8", "max is the free ones: " + model.CountText);
        model.ReadyCommand.Execute(null);
        PendingFlight armed = sim.State.PendingFlights.Single(p => p.FrontSupportId == 0);
        Assert.True(armed.Airframes.Count == 8 && wing.Airframes.Count(a => a.Status == AirframeStatus.Ready) == 4, $"8 arm, the front's 4 stay ({armed.Airframes.Count})");
        model.Refresh();
        Assert.True(model.PickVisibility == Visibility.Collapsed && model.FrontBlockedVisibility == Visibility.Visible && model.Types.Single(t => t.Key == Bomber).Second == "4 on front support: Korea · 0 free",
                    "none free: blocked as before");
    });

    public static void AssignedItIsBlockedAndHasItsLine() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assigned(sim, model);
        Assert.True(model.FrontListVisibility == Visibility.Collapsed && sim.State.FrontSupports.Count == 1, "assigned");
        model.Refresh();
        Assert.True(model.PickVisibility == Visibility.Collapsed && model.FrontBlocked == "43rd Bomb Wing is on front support: Korea. It launches by itself; recall it below to use these aircraft." && model.FrontBlockedVisibility == Visibility.Visible, model.FrontBlocked);
        Assert.True(model.Loadouts.All(c => c.Opacity == 0.45 && !c.Selected), "its loadouts dim");
        Assert.True(model.Types.Single(t => t.Key == Bomber).Second == "4 on front support: Korea · 0 free" && model.FrontHeldVisibility == Visibility.Collapsed, model.Types.Single(t => t.Key == Bomber).Second);
        Assert.True(model.FrontsVisibility == Visibility.Visible && model.FrontLines.Single().Info.StartsWith("Korea · 0 of 3 days flown · these 4 would give enemy −15 % · at home, off again "), model.FrontLines.Single().Info);
        Assert.True(model.FrontsCount == "1 squadron here · Korea 4 of 8: enemy −15 %", model.FrontsCount);
        Out(sim);
        model.Refresh();
        Assert.True(model.FrontLines.Single().Info.Contains("flight out") || model.FrontLines.Single().Info.Contains("over the front"), model.FrontLines.Single().Info);
        Assert.True(model.FrontLines.Single().ShowVisibility == Visibility.Visible, "Show, with a flight out");
        FlightRow flight = model.FlightLine.Single(r => r.Tag == "AIRBORNE");
        Assert.True(flight.Info.StartsWith("Front support, Korea · fuel"), flight.Info);
        model.FrontLines.Single().RecallCommand.Execute(null);
        Assert.True(sim.State.FrontSupports.Count == 0 && model.FrontBlockedVisibility == Visibility.Collapsed && model.PickVisibility == Visibility.Visible && model.FrontsVisibility == Visibility.Collapsed, "Recall");
        Assert.True(model.ActionsTip.Contains("RTB on one flight brings that flight home and leaves the squadron on the front."), model.ActionsTip);
    });

    // (Cancel on a sortie arming would lose the day without a word: Recall, on its line, is the way out.)
    // ((1.0.1 relief, players: "no button to cancel arming") The arming row's button reads Recall and recalls the squadron, as its line's.)
    public static void MultiplayerTwoRecallButtonsStopTheSameAssignmentOnce() => InWar(host => InWar(guest =>
    {
        Based(host);
        Underway(host);
        var owner = AirOps(host);
        owner.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        owner.Refresh();
        Assigned(host, owner);
        for (int i = 0; i < 59 && host.State.PendingFlights.All(p => p.FrontSupportId == 0); ++i)
            Advance(host, 1);
        int assignment = host.State.PendingFlights.Single(p => p.FrontSupportId != 0).FrontSupportId;
        var pair = new SharedMapFixture(host, guest);
        var panel = AirOps(guest);
        panel.FrontLines.Single().RecallCommand.Execute(null);
        panel.FlightLine.Single(r => r.PendingId != 0).CancelCommand.Execute(null);
        Assert.True(pair.Sent.Count == 1 && panel.Message.Contains("Waiting") && guest.Supports.ById(assignment) != null,
            "support and arming controls share the pending assignment");
        pair.Receive();
        pair.Sync(presented: panel.Refresh);
        Assert.True(host.Supports.ById(assignment) == null && guest.Supports.ById(assignment) == null &&
            panel.Message == "Front support recalled." && !host.State.PendingFlights.Any(p => p.FrontSupportId == assignment),
            "one confirmation after the updated rows are displayed");
    }));

    public static void ASortieArmingRecallsNotCancels() => InWar(sim =>
    {
        Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assigned(sim, model);
        for (int i = 0; i < 59 && sim.State.PendingFlights.All(p => p.FrontSupportId == 0); i++)
            Advance(sim, 1);
        Assert.True(sim.State.PendingFlights.Any(p => p.FrontSupportId != 0), "(arming)");
        model.Refresh();
        FlightRow arming = model.FlightLine.Single(r => r.PendingId != 0);
        Assert.True(arming.CancelVisibility == Visibility.Visible && arming.CancelLabel == "Recall" && arming.LaunchVisibility == Visibility.Collapsed, "Recall, not Cancel; no Launch");
        arming.CancelCommand.Execute(null);
        Assert.True(sim.State.FrontSupports.Count == 0 && !sim.State.PendingFlights.Any(p => p.FrontSupportId != 0), "recalled: off the front, the arming stood down");
    });

    // ((1.0.1 relief) Its front support gone from under it (a stale id): the button still stands the arming down, as a plain Cancel.)
    public static void AStaleSortieArmingIsStillStoodDown() => InWar(sim =>
    {
        Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.Loadouts.Single(c => c.Name == "StrikeHeavy").Command.Execute(null);
        model.Refresh();
        Assigned(sim, model);
        for (int i = 0; i < 59 && sim.State.PendingFlights.All(p => p.FrontSupportId == 0); i++)
            Advance(sim, 1);
        PendingFlight pending = sim.State.PendingFlights.First(p => p.FrontSupportId != 0);
        model.Refresh();
        FlightRow arming = model.FlightLine.Single(r => r.PendingId == pending.Id);
        sim.State.FrontSupports.Clear();
        arming.CancelCommand.Execute(null);
        Assert.True(!sim.State.PendingFlights.Contains(pending), "stood down all the same");
    });

    public static void AnIdleTickBuildsNothing() => InWar(sim =>
    {
        Based(sim);
        Underway(sim);
        AirOpsViewModel model = AirOps(sim);
        model.FrontCommand.Execute(null);
        model.FrontGoCommand.Execute(null);
        model.Refresh();
        int builds = model.Builds;
        for (int i = 0; i < 20; i++)
            model.Refresh();
        Assert.True(model.Builds == builds, "no change, nothing made");
    });

    // --- The map -------------------------------------------------------------------------------------------------------------------------------------------

    public static void TheMarkOnTheLine() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        AdmiraltyMarks offered = AdmiraltyMarks.Of(sim.Admiralty, 0, true);
        Assert.True(!offered.Areas.Any(m => m.Order == order) && !offered.Sites.Contains(order), "only while it runs");
        Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        AdmiraltyMarks marks = AdmiraltyMarks.Of(sim.Admiralty, 0, true);
        AreaMark mark = marks.Areas.Single(m => m.Order == order);
        Assert.True(marks.Sites.Contains(order) && mark.Colour == AdmiraltyMarks.Offensive && mark.Title == "Air support on the Korea front", "its circle and symbol");
        Assert.True(mark.Progress == "0 of 3 days flown · none over it yet", mark.Progress);
        Assert.True(order.SiteName == "Korea front" && order.SiteType == "air support" && Geometry.Parse(LandSites.Glyph(LandTargetKind.AirSupport)) != null, "its symbol and name");
        sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea);
        Over(sim);
        string progress = AdmiraltyMarks.Of(sim.Admiralty, 0, true).Areas.Single(m => m.Order == order).Progress;
        Assert.True(progress.StartsWith("1 of 3 days flown · ") && progress.Contains("aircraft · enemy −"), progress);
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, false).Sites.Contains(order) && AdmiraltyMarks.Of(sim.Admiralty, 0, false).Areas.Count == 0, "with the order areas off its symbol stays");
    });

    // --- MISSION (the panel and OrdersMenu are the game's: what they read is here; the XAML is XamlTests') ----------------------------------------------------

    private static string Lines(List<(string Label, string Value)> lines) => string.Join("|", lines.Select(l => l.Label + "=" + l.Value));

    public static void AFlightOutAsDesigned() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        Underway(sim);
        sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea);
        Flight flight = Out(sim);
        List<(string Label, string Value)> lines = sim.Supports.UnderWay(flight);
        Assert.True(lines.Any(l => l.Label == "Where" && l.Value.StartsWith("Korea front, near ")) && lines.Any(l => l.Label == "Transit" && l.Value.EndsWith("min to the front")), Lines(lines));
        Assert.True(lines.Any(l => l.Label == "Ground fire" && l.Value == "about 1 aircraft in 25 a day, over the front") && lines.Any(l => l.Label == "Known threats"), Lines(lines));
        var verdict = sim.Supports.Verdict(flight);
        Assert.True(verdict.Verdict == "Today will count once it reaches the front" && verdict.Line == "Air support on the Korea front: 0 of 3 days flown; reaching the front makes it 1." && verdict.Good, verdict.Line);
        Assert.True(sim.Supports.NowLine(flight) == "Front support, Korea", sim.Supports.NowLine(flight));
        Assert.True(FrontSupports.Busy == "On front support from AIR OPS: recall it to give it another mission.", "the panel's reason");
    });

    public static void OverTheFrontAsDesigned() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        Underway(sim);
        sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea);
        Flight flight = Over(sim);
        List<(string Label, string Value)> lines = sim.Supports.UnderWay(flight);
        Assert.True(sim.Supports.NowLine(flight) == "Front support, over the Korea front", sim.Supports.NowLine(flight));
        Assert.True(lines.Any(l => l.Label == "Over it" && l.Value.StartsWith("bombing, about ")) && lines.Any(l => l.Label == "Known threats" && l.Value == "enemy fighters can intercept"), Lines(lines));
        var verdict = sim.Supports.Verdict(flight);
        Assert.True(verdict.Verdict == "Today has counted" && verdict.Line.StartsWith("Air support on the Korea front: 1 of 3 days flown."), verdict.Line);
    });

    public static void ComingHomeAsDesigned() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        Underway(sim);
        sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea);
        Flight flight = Over(sim);
        for (int i = 0; i < 40 && !flight.Returning; i++)
            Advance(sim, 1);
        Assert.True(flight.Returning && flight.ReturnReason == "front support flown" && flight.FrontSupportId != 0, "(home)");
        List<(string Label, string Value)> lines = sim.Supports.UnderWay(flight);
        Assert.True(sim.Supports.NowLine(flight) == "Front support, coming home", sim.Supports.NowLine(flight));
        Assert.True(lines.Any(l => l.Label == "Where" && l.Value == "on the way home to JASDF Tsuiki") && lines.Any(l => l.Label == "Home" && l.Value.EndsWith("then re-arms")) && lines.Any(l => l.Label == "Next launch"), Lines(lines));
        Assert.True(sim.Supports.Verdict(flight).Verdict == "Today has counted", sim.Supports.Verdict(flight).Verdict);
    });
}
