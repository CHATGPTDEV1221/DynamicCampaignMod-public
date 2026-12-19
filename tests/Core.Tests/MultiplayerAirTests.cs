using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerAirTests
{
    private static MapRequest Prepare(MapClient client, string type, string loadout, int count, bool launch = false)
    {
        var option = client.Frame.Air.Choices.First(c => c.Type == type);
        var request = client.Request(launch ? "air-launch" : "air-prepare");
        request.Squadron = option.Squadron;
        request.Type = type;
        request.Loadout = loadout;
        request.Count = count;
        return request;
    }

    public static void FieldAssignmentSpendsAndReturnsStoresOnce()
    {
        var sim = TestWorld.NewSim();
        var state = sim.State;
        var squadron = state.Squadrons.First(s => s.Name == "18th TFW");
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        sim.GuestSeat = host.Reserved;
        void Refresh() => Assert.True(guest.Receive(host.Capture("Map", true, 0), guest.Frame == null), "field view");
        Assert.True(host.AssignAir(squadron.BaseId), "base assignment");
        Refresh();
        var reserve = guest.Request("air-reserve");
        reserve.Count = 45;
        Assert.True(host.Handle(reserve, "Map").Error == null, "change base reserve");
        Refresh();
        Assert.True(Math.Abs(guest.Frame.Air.Reserve - .45) < .001, "base reserve shown");
        Assert.True(host.AssignAir(squadron.BaseId, squadron.Id), "narrow to squadron");
        Refresh();
        Assert.True(host.Handle(guest.Request("air-reserve"), "Map").Error != null, "squadron cannot manage base");
        var stock = state.StockOf(squadron.BaseId);
        var initial = stock.JetFuelT;
        var pending = state.PendingFlights.Count;
        Assert.True(host.Handle(Prepare(guest, "usaf_f-15c", "unknown", 1), "Map").Error != null, "no fallback loadout");
        Assert.True(host.Handle(Prepare(guest, "usaf_f-15c", "AirToAir", int.MaxValue), "Map").Error != null, "no partial fill");
        Assert.True(stock.JetFuelT == initial && state.PendingFlights.Count == pending, "invalid orders cost nothing");
        var order = Prepare(guest, "usaf_f-15c", "AirToAir", 2);
        string error = host.Handle(order, "Map").Error;
        Assert.True(error == null && host.Handle(order, "Map").Error == null, error ?? "retry");
        Refresh();
        var item = guest.Frame.Air.Pending.Single();
        Assert.True(sim.GuestCommands(item.Id), "pending flight protected from host edits");
        Assert.True(state.PendingFlights.Count == pending + 1, "one pending flight");
        var cancel = guest.Request("air-cancel", index: item.Id);
        Assert.True(host.Handle(cancel, "Map").Error == null && host.Handle(cancel, "Map").Error == null, "cancel retry");
        Assert.True(state.PendingFlights.Count == pending && Math.Abs(stock.JetFuelT - initial) < .0001, "stores returned once");
        Assert.True(!sim.GuestCommands(item.Id), "cancelled flight is no longer reserved");
        var old = Prepare(guest, "usaf_f-15c", "AirToAir", 1);
        host.AssignAir();
        Assert.True(host.Handle(old, "Map").Error != null, "revoked authority");
    }

    public static void SquadronHandsOffToFlightAndRecallsIt()
    {
        var sim = TestWorld.NewSim();
        var s = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        var link = new CampaignLink(sim);
        var guest = new MapClient();
        Assert.True(link.AssignAir(s.BaseId, s.Id), "squadron");
        guest.Receive(link.Capture("Map", true, 0), true);
        string error = link.Handle(Prepare(guest, "usaf_f-15c", "AirToAir", 2, true), "Map").Error;
        Assert.True(error == null, error ?? "launch");
        var item = link.Capture("Map", true, 0).Air.Pending.Single();
        for (int i = 0; i < 12 && sim.State.PendingFlights.Any(p => p.Id == item.Id); i++)
            sim.Advance(sim.State.Now.AddMinutes(10));
        guest.Receive(link.Capture("Map", true, 0), true);
        var unit = guest.Frame.Units.Single(u => u.Airborne && u.Controllable);
        Assert.True(unit.Id != item.Id && unit.Ships == 2, "track new airborne identity");
        var live = sim.State.Flights.Single(f => f.Id == unit.Id);
        var early = guest.Request("rtb", flightId: unit.Id);
        Assert.True(link.AssignAir() && !link.Reserved(unit.Id) && !link.GrantFlight(live), "no station authority");
        Assert.True(link.AssignAir(s.BaseId, s.Id) && link.GrantFlight(live), "explicit reassignment after reclaim");
        Assert.True(link.Handle(early, "Map").Error != null && !live.Returning, "old air seat refused");
        guest.Receive(link.Capture("Map", true, 0), true);
        var at = GeoPoint.Offset(new GeoPoint(unit.Lat, unit.Lon), 0, 10);
        Assert.True(link.Handle(guest.Request("cap", at.Lat, at.Lon, flightId: unit.Id), "Map").Error == null, "CAP");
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
        Assert.True(display.Forward("cover", unit.Id, index: nearby.Id) == null &&
            display.State.Mover(unit.Id).Mission?.TargetId == nearby.Id, "cover the host's task force");
        Assert.True(display.Forward("search", unit.Id, at, count: 20) == null &&
            display.State.Mover(unit.Id).Mission?.Kind == MissionKind.Search, "search area shown");
        Assert.True(display.Forward("cancel", unit.Id) == null &&
            live.Mission == null && display.State.Mover(unit.Id).Mission == null, "cancel requires no map position");
        Assert.True(link.Handle(guest.Request("rtb", flightId: unit.Id), "Map").Error == null, "recall");
        var returning = link.Capture("Map", true, 0);
        map.Apply(display, returning);
        var home = (Flight)display.State.Mover(live.Id);
        Assert.True(returning.Find(unit.Id)?.Controllable != true && home.Returning &&
            !string.IsNullOrEmpty(home.ReturnReason) && home.ReturnReason == live.ReturnReason &&
            home.LandingBaseId == live.LandingBaseId, "return destination and reason survive the handoff");
    }

    public static void DeckCapacityAndRevocationFollowTheCarrier()
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        var group = GameMasterWorlds.AtSea(sim, "CVBG Kitty Hawk", new GeoPoint(27.5, 125));
        var deck = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        Assert.True(!host.AssignAir(deck: deck.Id), "no access to an unassigned group");
        Assert.True(host.Assign(group.Id) && host.AssignAir(deck: deck.Id), "grant flight deck");
        guest.Receive(host.Capture("Map", true, 0), true);
        int before = sim.Deck.CycleLeft(deck);
        var request = Prepare(guest, "usn_f-14a", "AirToAir", 4, true);
        var reply = host.Handle(request, "Map");
        Assert.True(reply.Error == null && sim.Deck.CycleLeft(deck) == before - 4, reply.Error ?? "deck places reserved");
        Assert.True(host.Handle(request, "Map").Error == null && sim.Deck.CycleLeft(deck) == before - 4, "duplicate");
        var more = Prepare(guest, "usn_f-14a", "AirToAir", before);
        Assert.True(host.Handle(more, "Map").Error != null, "cannot double-book cycle");
        for (int i = 0; i < 10; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(2));
        }
        var airborne = host.Capture("Map", true, 0).Units.Single(u => u.Airborne && u.Controllable);
        var flight = sim.State.Flights.Single(f => f.Id == airborne.Id);
        Assert.True(flight.CarrierHullId == deck.Id && flight.Weapons["aam"] == 16, "carrier sortie has its own airframes and stores");
        host.Assign(0);
        Assert.True(host.Capture("Map", true, 0).Air == null && !host.Reserved(flight.Id), "deck reclaimed with naval group");
    }
}
