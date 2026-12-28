using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerAirTests
{
    private static MapRequest Prepare(MapClient client, int squadron, int deck, string type, string loadout, int count, bool launch = false)
    {
        var request = client.Request(launch ? "air-launch" : "air-prepare");
        request.Squadron = squadron;
        request.Deck = deck;
        request.Type = type;
        request.Loadout = loadout;
        request.Count = count;
        return request;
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
        Assert.True(host.Handle(Prepare(guest, squadron.Id, 0, "usaf_f-15c", "unknown", 1), "Map").Error != null, "no fallback loadout");
        Assert.True(host.Handle(Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", int.MaxValue), "Map").Error != null, "no partial fill");
        Assert.True(stock.JetFuelT == initial && state.PendingFlights.Count == pending, "invalid orders cost nothing");
        var order = Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", 2);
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
        var old = Prepare(guest, squadron.Id, 0, "usaf_f-15c", "AirToAir", 1);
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
        string error = link.Handle(Prepare(guest, s.Id, 0, "usaf_f-15c", "AirToAir", 2, true), "Map").Error;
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
        Assert.True(host.Handle(more, "Map").Error != null, "cannot double-book cycle");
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
}
