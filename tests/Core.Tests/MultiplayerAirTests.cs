using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerAirTests
{
    private static MapRequest Prepare(MapClient client, int squadron, int deck, string type, string loadout, int count, bool launch = false, string origin = null)
    {
        var request = client.Request(launch ? "air-launch" : "air-prepare");
        request.Squadron = squadron;
        request.OriginField = origin;
        request.Deck = deck;
        request.Type = type;
        request.Loadout = loadout;
        request.Count = count;
        return request;
    }

    public static void RefuellingStopsKeepTheirHourAcrossAStopOnlyDelta()
    {
        var host = TestWorld.NewSim();
        var s = host.State;
        var f = new Flight { Id = s.NextId(), Name = "Ferry", SideId = s.PlayerSideId, Nation = "USA",
            Position = new GeoPoint(25, 128), UnitIni = "usaf_f-15c", FuelNm = 2000, MaxFuelNm = 2000, SpeedKnots = 400 };
        f.Airframes.Add(new Airframe { Id = s.NextId(), UnitIni = f.UnitIni, Status = AirframeStatus.Airborne });
        f.Route.Add(new RoutePoint { Point = new GeoPoint(26, 128), Stop = true });
        f.Route.Add(new RoutePoint { Point = new GeoPoint(27, 128), Stop = true });
        f.Route.Add(new RoutePoint { Point = new GeoPoint(28, 128) });
        s.Flights.Add(f);
        var pair = new Pair(host);
        var shown = pair.Guest.State.Flights.Single(a => a.Id == f.Id);
        double first = Movement.HoursToRoutePoints(f, s.Now).Last();
        for (int i = 0; i <= 2; i++)
        {
            if (i != 0)
            {
                f.Route[i - 1].Stop = false;
                pair.Sync();
            }
            var expected = Movement.HoursToRoutePoints(f, s.Now);
            var actual = Movement.HoursToRoutePoints(shown, pair.Guest.State.Now);
            Assert.True(shown.Route.Select(p => p.Stop).SequenceEqual(f.Route.Select(p => p.Stop)) &&
                expected.SequenceEqual(actual) && Math.Abs(first - actual.Last() - i) < 0.000001,
                "each stop contributes one hour even when every route coordinate stays the same");
        }
    }

    public static void ARefuellingFlightCountsTheRemainingWaitOnceOnBothSeats()
    {
        foreach (bool ferry in new[] { false, true })
        {
            var host = TestWorld.NewSim();
            var s = host.State;
            var f = new Flight { Id = s.NextId(), Name = "Transport", SideId = s.PlayerSideId, Nation = "US",
                Position = new GeoPoint(25, 128), UnitIni = "usaf_f-15c", FuelNm = 2500, MaxFuelNm = 2500, SpeedKnots = 400 };
            var stop = new RebaseOrder { AtStopId = "kadena", OffAt = s.Now.AddMinutes(40), ToId = "misawa" };
            if (ferry) f.Rebase = stop; else f.Hops = stop;
            f.Route.Add(new RoutePoint { Point = new GeoPoint(26, 129), IsWaypoint = true });
            s.Flights.Add(f);
            var pair = new Pair(host);
            var depart = s.Now;
            double air = Movement.HoursToRoutePoints(f).Single();
            foreach (int minutes in new[] { 0, 20, 40, 55 })
            {
                s.Now = depart.AddMinutes(minutes);
                pair.Sync();
                var g = pair.Guest.State.Flights.Single(x => x.Id == f.Id);
                double expected = air + Math.Max(0, 40 - minutes) / 60.0;
                Assert.True(Math.Abs(Movement.HoursToRoutePoints(f, s.Now).Single() - expected) < 1e-8 &&
                    Math.Abs(Movement.HoursToRoutePoints(g, pair.Guest.State.Now).Single() - expected) < 1e-8,
                    "only remaining time to departure plus flight time");
            }
        }
    }

    public static void OriginChangesBeforeDispatch()
    {
        foreach (bool launch in new[] { false, true })
        foreach (bool move in new[] { false, true })
        {
            var host = TestWorld.NewSim();
            var s = host.State;
            const string type = "usaf_f-15c";
            var source = s.Squadrons.First(q => q.BaseId == "kadena" && q.SideId == s.PlayerSideId && q.Airframes.Any(a => a.UnitIni == type));
            var original = source.BaseId;
            var alternate = s.Definition.bases.First(b => b.id != original && s.OwnerOf(b.id) == s.PlayerSideId &&
                b.kind == DynamicCampaignMod.Core.Data.BaseKind.AirBase && !s.Squadrons.Any(q => q.BaseId == b.id && q.Airframes.Any(a => a.UnitIni == type))).id;
            foreach (var id in new[] { original, alternate })
            {
                s.StockOf(id).JetFuelT = 5000;
                s.StockOf(id).Add("aam", 500);
                foreach (var item in s.StockOf(original).Ammo.ToArray())
                    s.StockOf(id).Ammo[item.Key] = Math.Max(500, item.Value);
            }
            Assert.True(host.Supports.Free(source, type) >= 2, "aircraft are available");
            var pair = new Pair(host);
            var request = pair.Send(() => pair.Guest.Forward(launch ? "air-launch" : "air-prepare",
                type: type, load: "AirToAir", count: 2, squadron: source.Id, callsign: pair.Seat.Frame.Air.Callsigns.First()));
            // Isolate the source change performed by a withdrawal, without simulating a ground battle.
            if (move)
            {
                source.BaseId = alternate;
                SquadronRule.Merge(s, host.Catalog, alternate, new[] { source });
            }
            var fuel = s.StockOf(alternate).JetFuelT;
            int prior = s.PendingFlights.Count;
            var reply = pair.Deliver(request);
            Assert.True(move ? reply.Error != null && reply.Error.Contains("departure field") &&
                s.PendingFlights.Count == prior && s.StockOf(alternate).JetFuelT == fuel :
                reply.Error == null && s.PendingFlights.Count == prior + 1, "a withdrawal cannot retarget a held dispatch");
            if (move)
            {
                pair.Sync();
                var reviewed = pair.Send(() => pair.Guest.Forward(launch ? "air-launch" : "air-prepare",
                    type: type, load: "AirToAir", count: 2, squadron: source.Id, callsign: pair.Seat.Frame.Air.Callsigns.First()));
                Assert.True(pair.Deliver(reviewed).Error == null && s.PendingFlights.Count == prior + 1,
                    "a deliberately reviewed departure at the new field still works");
            }
        }
    }

    public static void AWaypointDragCannotBecomeAnUnreviewedReturnToAMovingDeck()
    {
        var (sim, group, deck) = CarrierAirTests.World();
        sim.Weather.Sample = (p, utc) => default;
        var ready = sim.Deck.Prepare(deck, "usn_f-14a", "AirToAir", 2, "Test", true, out string error);
        Assert.True(ready != null, error ?? "prepared");
        sim.State.Now = ready.ReadyAt;
        sim.Air.UpdateGround();
        var flight = sim.State.Flights.Single(f => f.CarrierHullId == deck.Id);
        var original = GeoPoint.Offset(group.Position, 0, 35);
        var drop = GeoPoint.Offset(group.Position, 0, 21);
        Assert.True(sim.Missions.Course(flight, original, false) == null && !flight.Returning, "course outside the deck radius");
        var pair = new Pair(sim, CarrierAirTests.World().Sim);
        MapRequest Move() => pair.Send(() => pair.Guest.Forward("move", flight.Id, drop, 0));
        var delayed = Move();
        group.Position = GeoPoint.Offset(group.Position, 0, 2);
        pair.Refuse(new[] { delayed }, AirCommand.DestinationChanged, conflict: true);
        Assert.True(!flight.Returning && GeoPoint.DistanceNm(flight.Route.Last().Point, original) < .01, "route intact");
        pair.Sync();
        pair.Accept(Move());
        Assert.True(flight.Returning, "a fresh drop can deliberately recall the flight");
    }

    public static void DeckCrossesFlightWaypoint()
    {
        foreach (int start in new[] { 25, 18, 19, 21, 22 })
        {
            var (host, group, deck) = CarrierAirTests.World();
            host.Weather.Sample = (p, utc) => default;
            var s = host.State;
            const string type = "usn_f-14a";
            CarrierWings.Lose(host.Catalog.Ship(deck.UnitIni), deck, type, 2);
            var sq = new Squadron { Id = s.NextId(), Name = "Flight unit", SideId = s.PlayerSideId, BaseId = "kadena" };
            for (int i = 0; i < 2; i++)
                sq.Airframes.Add(new Airframe { Id = s.NextId(), UnitIni = type, Status = AirframeStatus.Ready });
            s.Squadrons.Add(sq);
            s.StockOf(sq.BaseId).JetFuelT = 5000;
            s.StockOf(sq.BaseId).Add("aam", 100);
            var ready = host.Air.Prepare(sq, type, "AirToAir", 2, "Flight 1", true, out _);
            Assert.True(ready != null, "flight prepared");
            s.Now = ready.ReadyAt;
            host.Air.UpdateGround();
            var flight = s.Flights.Single(f => f.SquadronId == sq.Id);
            var point = GeoPoint.Offset(group.Position, 0, start);
            Assert.True(host.Air.FieldNear(s.PlayerSideId, point) == null && host.Deck.Room(deck, type) == 2, "eligible carrier in open water");
            var pair = new Pair(host, CarrierAirTests.World().Sim);
            if (start == 18)
            {
                group.Position = GeoPoint.Offset(group.Position, 180, 1);
                s.StockOf(sq.BaseId).JetFuelT += 10;
                pair.Sync(present: false);
                Assert.True(pair.Deliver(pair.Send(() => pair.Guest.Forward("course", flight.Id, point))).Error == null &&
                    flight.CarrierHullId == deck.Id, "normal movement and unrelated stocks cannot invalidate the same destination");
                continue;
            }
            if (start == 22)
            {
                var old = new ReviewedRoute(pair.Guest, pair.Guest.State.Mover(flight.Id), null);
                group.Position = GeoPoint.Offset(group.Position, 0, 3);
                pair.Sync(present: false);
                Assert.True(old.Plot(pair.Guest, pair.Guest.State.Mover(flight.Id), null, point, false) == AirCommand.DestinationChanged &&
                    flight.CarrierHullId == 0 && !flight.Unarmed, "a decoded carrier movement is not yet on screen");
                Assert.True(pair.Seat.Displayed(pair.Seat.Frame), "carrier now visible");
                pair.Accept(pair.Send(() => pair.Guest.Forward("course", flight.Id, point)));
                Assert.True(flight.CarrierHullId == deck.Id, "a reviewed destination can board");
                continue;
            }
            var request = pair.Send(() => pair.Guest.Forward("course", flight.Id, point));
            if (start == 21) group.Position = GeoPoint.Offset(group.Position, 0, 2);
            int before = flight.Weapons.Values.Sum();
            var reply = pair.Deliver(request);
            Assert.True((start == 21) == (reply.Error == AirCommand.DestinationChanged && reply.Conflict) &&
                (start == 21 || reply.Error == null), "block only an unreviewed change in destination");
            Assert.True(start == 19 ? flight.CarrierHullId == deck.Id && flight.Unarmed && sq.Airframes.Count == 0 :
                flight.CarrierHullId == 0 && !flight.Unarmed && sq.Airframes.Count == 2 && flight.Weapons.Values.Sum() == before,
                "no unintended boarding, disarmament or inventory transfer");
        }
    }

    public static void BothPlayersShareFieldsAndSpendStoresOnce()
    {
        var sim = TestWorld.NewSim();
        var state = sim.State;
        var squadron = state.Squadrons.First(s => s.Name == "18th TFW");
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        void Refresh() => Assert.True(guest.Receive(host.Capture("Map", true, 0), guest.Frame == null), "field view");
        Refresh();
        var reserve = guest.Request("air-reserve", field: squadron.BaseId);
        Assert.True(guest.Frame.Air.Fields.Count > 1, "all friendly stations available together");
        reserve.Type = squadron.BaseId;
        reserve.Count = 45;
        Assert.True(host.Handle(reserve, "Map").Error == null, "change base reserve");
        Refresh();
        Assert.True(Math.Abs(guest.Frame.Air.Fields[squadron.BaseId] - .45) < .001, "base reserve shown");
        Assert.True(host.Handle(guest.Request("air-reserve"), "Map").Error != null, "reserve order needs a field");
        var outdated = guest.Request("air-reserve", field: squadron.BaseId);
        outdated.Type = squadron.BaseId;
        BaseOrders.SetReserve(state, squadron.BaseId, 0.25);
        Assert.True(host.Handle(outdated, "Map").Error != null &&
            Math.Abs(BaseOrders.ReserveOf(state, squadron.BaseId) - 0.25) < 0.001, "newer host reserve kept");
        Refresh();
        var stock = state.StockOf(squadron.BaseId);
        var initial = stock.JetFuelT;
        var pending = state.PendingFlights.Count;
        Assert.True(host.Handle(Prepare(guest, squadron.Id, 0, "usaf_f-15c", "unknown", 1, origin: squadron.BaseId), "Map").Error != null, "no fallback loadout");
        var shortage = host.Handle(Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", int.MaxValue, origin: squadron.BaseId), "Map");
        Assert.True(shortage.Error != null && shortage.Error.Contains($"{sim.Supports.Free(squadron, "usaf_f-15c")} of {int.MaxValue} requested"),
            "no partial fill and the actual availability is reported");
        Assert.True(stock.JetFuelT == initial && state.PendingFlights.Count == pending, "invalid orders cost nothing");
        var order = Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", 2, origin: squadron.BaseId);
        string error = host.Handle(order, "Map").Error;
        Assert.True(error == null && host.Handle(order, "Map").Error == null, error ?? "retry");
        Refresh();
        var item = guest.Frame.Air.Pending.Single().Key;
        Assert.True(state.PendingFlights.Any(p => p.Id == item), "one common queue");
        Assert.True(state.PendingFlights.Count == pending + 1, "one pending flight");
        var stale = guest.Request("air-cancel", index: item);
        var flight = state.PendingFlights.Single(p => p.Id == item);
        Assert.True(sim.Air.Launch(flight) == null && flight.LaunchWhenReady, "host can launch the same flight");
        Assert.True(host.Handle(stale, "Map").Error != null && state.PendingFlights.Contains(flight), "late cancel rejected");
        Refresh();
        var cancel = guest.Request("air-cancel", index: item);
        Assert.True(host.Handle(cancel, "Map").Error == null && host.Handle(cancel, "Map").Error == null, "cancel retry");
        Assert.True(state.PendingFlights.Count == pending && Math.Abs(stock.JetFuelT - initial) < .0001, "stores returned once");
        Assert.True(host.Handle(guest.Request("air-release", index: item), "Map").Error != null, "cannot launch a cancelled flight");
        var old = Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", 1, origin: squadron.BaseId);
        old.Squadron = state.Squadrons.First(q => !state.IsPlayerSide(q.SideId)).Id;
        Assert.True(host.Handle(old, "Map").Error != null, "enemy squadron rejected");
    }

    private static void CheckArming(CampaignSim sim, CampaignLink host)
    {
        var pending = sim.State.PendingFlights.Single();
        Assert.True(pending.LaunchWhenReady && pending.ReadyAt > sim.State.Now, "ordered to launch after arming");
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        display.GuestView = true;
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        var remote = new MapClient();
        void CheckQueue()
        {
            var message = MultiplayerLagTests.Transfer(updates.Publish(host.Capture("Map", true, 0)), true, out _);
            Assert.True(remote.Apply(message), "received flight queue");
            projection.Apply(display, remote.Frame);
            var copy = display.State.PendingFlights.Single(p => p.Id == pending.Id);
            Assert.True(copy.ReadyAt == pending.ReadyAt && copy.LaunchWhenReady &&
                !display.State.Flights.Any(f => f.Name == pending.Callsign) &&
                !sim.State.Flights.Any(f => f.Name == pending.Callsign), "neither map shows premature takeoff");
        }
        CheckQueue();
        sim.State.Now = pending.ReadyAt.AddSeconds(-1);
        sim.Air.UpdateGround();
        CheckQueue();
    }

    public static void SquadronHandsOffToFlightAndRecallsIt()
    {
        var sim = TestWorld.NewSim();
        var s = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        var link = new CampaignLink(sim);
        var guest = new MapClient();
        guest.Receive(link.Capture("Map", true, 0), true);
        string error = link.Handle(Prepare(guest, s.Id, 0, "usaf_f-15c", "AirToAir", 2, true, origin: s.BaseId), "Map").Error;
        Assert.True(error == null, error ?? "launch");
        var item = link.Capture("Map", true, 0).Air.Pending.Single().Key;
        CheckArming(sim, link);
        for (int i = 0; i < 12 && sim.State.PendingFlights.Any(p => p.Id == item); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        guest.Receive(link.Capture("Map", true, 0), true);
        var unit = guest.Frame.Units.Single(u => u.Airborne && u.Controllable);
        Assert.True(unit.Id != item && unit.Ships == 2, "track new airborne identity");
        var live = sim.State.Flights.Single(f => f.Id == unit.Id);
        var early = guest.Request("rtb", unitId: unit.Id);
        Assert.True(sim.Missions.Cap(live, GeoPoint.Offset(live.Position, 0, 10)) == null, "host orders guest launch");
        Assert.True(link.Handle(early, "Map").Error != null && !live.Returning, "stale flight order refused");
        guest.Receive(link.Capture("Map", true, 0), true);
        var at = GeoPoint.Offset(new GeoPoint(unit.Lat, unit.Lon), 0, 10);
        Assert.True(link.Handle(guest.Request("cap", at.Lat, at.Lon, unitId: unit.Id), "Map").Error == null, "CAP");
        guest.Receive(link.Capture("Map", true, 0), false);
        Assert.True(guest.Frame.Find(unit.Id).Mission == "Cap", "patrol reached host");
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        var map = new GuestProjection();
        display.RemoteSeat = guest;
        display.GuestView = true;
        display.SubmitOrder = request =>
        {
            var error = link.Handle(request, "Map").Error;
            Assert.True(error == null, request.Action + " " + error);
            Assert.True(guest.Receive(link.Capture("Map", true, 0), false), "flight refresh");
            map.Apply(display, guest.Frame);
        };
        var nearby = GameMasterWorlds.AtSea(sim, "DESRON 15", at);
        var staleCover = guest.Request("cover", unitId: unit.Id, index: nearby.Id);
        Assert.True(link.Handle(staleCover, "Map").Error == MissionIntent.Changed &&
            live.Mission?.Kind == MissionKind.Cap, "a group that just sortied must be reviewed before assigning cover");
        Assert.True(guest.Receive(link.Capture("Map", true, 0), false), "receive the sortie");
        map.Apply(display, guest.Frame);
        Assert.True(display.Forward("cover", unit.Id, index: nearby.Id) == null &&
            display.State.Mover(unit.Id).Mission?.TargetId == nearby.Id, "cover the host's task force");
        Assert.True(display.Forward("search", unit.Id, at, count: 20) == null &&
            display.State.Mover(unit.Id).Mission?.Kind == MissionKind.Search, "search area shown");
        Assert.True(display.Forward("cancel", unit.Id) == null &&
            live.Mission == null && display.State.Mover(unit.Id).Mission == null, "cancel requires no map position");
        Assert.True(link.Handle(guest.Request("rtb", unitId: unit.Id), "Map").Error == null, "recall");
        var returning = link.Capture("Map", true, 0);
        map.Apply(display, returning);
        var home = (Flight)display.State.Mover(live.Id);
        Assert.True(returning.Find(unit.Id)?.Controllable != true && home.Returning &&
            !string.IsNullOrEmpty(home.ReturnReason) && home.ReturnReason == live.ReturnReason &&
            home.LandingBaseId == live.LandingBaseId, "return destination and reason survive the handoff");
        Assert.True(guest.Receive(returning, false), "return view");
        var invalid = guest.Request("land", unitId: live.Id);
        invalid.Type = "not-a-field";
        Assert.True(link.Handle(invalid, "Map").Error != null, "unknown recovery destination rejected");
        var landing = new FlightDetails(sim).Choices(live).First(c => c.Reaches);
        Assert.True(display.Forward("land", live.Id, type: landing.Key) == null, "send landing to host");
    }

    public static void SharedFlightDeckChecksAvailabilityAndCapacity()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        var group = GameMasterWorlds.AtSea(sim, "CVBG Kitty Hawk", new GeoPoint(27.5, 125));
        var deck = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        guest.Receive(host.Capture("Map", true, 0), true);
        Assert.True(guest.Frame.Air.Decks.Contains(deck.Id), "carrier immediately available");
        var wrong = Prepare(guest, 0, int.MaxValue, "usn_f-14a", "AirToAir", 1, true);
        Assert.True(host.Handle(wrong, "Map").Error != null, "unknown deck");
        int before = sim.Deck.CycleLeft(deck);
        var request = Prepare(guest, 0, deck.Id, "usn_f-14a", "AirToAir", 4, true);
        var reply = host.Handle(request, "Map");
        Assert.True(reply.Error == null && sim.Deck.CycleLeft(deck) == before - 4, reply.Error ?? "deck places reserved");
        Assert.True(host.Handle(request, "Map").Error == null && sim.Deck.CycleLeft(deck) == before - 4, "duplicate");
        var more = Prepare(guest, 0, deck.Id, "usn_f-14a", "AirToAir", before);
        var blocked = host.Handle(more, "Map");
        Assert.True(blocked.Error != null && blocked.Error.Contains("deck can launch 4 more") &&
            !blocked.Error.Contains("next place"), "arming flights reserve places without a known release time");
        CheckArming(sim, host);
        for (int i = 0; i < 10; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(2));
        }
        var airborne = host.Capture("Map", true, 0).Units.Single(u => u.Airborne && u.Controllable);
        var flight = sim.State.Flights.Single(f => f.Id == airborne.Id);
        Assert.True(flight.CarrierHullId == deck.Id && flight.Weapons["aam"] == 16, "carrier sortie has its own airframes and stores");
        group.PortId = "yokosuka";
        Assert.True(!host.Capture("Map", true, 0).Air.Decks.Contains(deck.Id), "docked deck unavailable");
    }

    public static void GuestGetsTheSameDeckLimitAndNextSlotAsLocalPreparation()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        var group = GameMasterWorlds.AtSea(sim, "CVBG Kitty Hawk", new GeoPoint(27.5, 125));
        var deck = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        sim.Weather.Sample = (p, utc) => default;
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        int capacity = CarrierAir.CycleOf(deck);
        deck.Launches.Add(new DeckLaunch { At = sim.State.Now.AddMinutes(-20), Count = capacity - 1 });
        Assert.True(guest.Receive(host.Capture("Map", true, 0), true), "guest sees the deck");
        int aircraft = sim.Deck.Launchable(deck, "usn_f-14a");
        Assert.True(aircraft >= 2 && sim.Deck.CycleLeft(deck) == 1, "aircraft available but only one slot");
        Assert.True(sim.Deck.Prepare(deck, "usn_f-14a", "AirToAir", 2, "Flight", false, out string reason) == null &&
            reason.Contains("next place is free"), "local refusal includes the next slot");
        foreach (bool launch in new[] { false, true })
        {
            var request = Prepare(guest, 0, deck.Id, "usn_f-14a", "AirToAir", 2, launch);
            var reply = host.Handle(request, "Map");
            var received = MultiplayerLagTests.Transfer(new MapMessage { Reply = reply }, true, out _);
            Assert.True(received.Reply.Error == reason && sim.Deck.CycleLeft(deck) == 1 &&
                sim.Deck.Launchable(deck, "usn_f-14a") == aircraft, "same reason, no extra reservations");
        }
        sim.State.Now = sim.State.Now.AddMinutes(40);
        Assert.True(guest.Receive(host.Capture("Map", true, 0), false) && sim.Deck.CycleLeft(deck) == capacity,
            "slots released on the hour boundary");
        var allowed = Prepare(guest, 0, deck.Id, "usn_f-14a", "AirToAir", 2, true);
        Assert.True(host.Handle(allowed, "Map").Error == null, "flight can now launch");
    }
}
