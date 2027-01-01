using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((1.0.3, C5) A flight's map label is its squadron's name and a number
// (Core/Sim/FlightLabels, ContactMarkers.MapLabel): a name that fits whole, a long one with its usual words shortened, cut only if still too long;
// the number the lowest free among the squadron's flights up; a carrier's flights and the airlift transports keep their callsigns; an enemy flight
// by its squadron's name once identified, "Unknown aircraft" before; kept, not made again a frame.
internal static class FlightLabelsTests
{
    // The rule: the full name up to about 24 characters with its number; else Short form A.
    public static void LongNamesGetTheShortForm()
    {
        string Label(string name) => FlightLabels.Short(name) + " 1";
        Assert.True(Label("18th TFW") == "18th TFW 1" && Label("43rd Bomb Wing") == "43rd Bomb Wing 1", "short names whole");
        Assert.True(Label("No. 1 Squadron RAAF") == "No. 1 Squadron RAAF 1", $"one that fits keeps its words: {Label("No. 1 Squadron RAAF")}");
        Assert.True(Label("Egyptian Fighters det.") == "Egyptian Fighters det. 1", $"24 with its number: whole ({Label("Egyptian Fighters det.")})");
        Assert.True(Label("2nd Air Wing Detachment") == "2nd Air Wing Det 1", Label("2nd Air Wing Detachment"));
        Assert.True(Label("Kamchatka Interceptor Regiment") == "Kamchatka Int Regt 1", Label("Kamchatka Interceptor Regiment"));
        Assert.True(Label("Air Defence Fighter Regiment") == "Air Defence Ftr Regt 1", Label("Air Defence Fighter Regiment"));
        // Every word of the list, as whole words only ("Fighters" is not "Fighter").
        Assert.True(FlightLabels.Short("Long Squadron Regiment Detachment") == "Long Sqn Regt Det", FlightLabels.Short("Long Squadron Regiment Detachment"));
        // (Still too long after the words: cut after the last whole word that fits, with "…"; within Slack of fitting,
        // kept whole rather than cut for a character or two.)
        Assert.True(FlightLabels.Short("Northern Fleet Fighters Wing") == "Northern Fleet…", FlightLabels.Short("Northern Fleet Fighters Wing"));
        string cut = FlightLabels.Short("Twenty-Second Independent Maritime Reconnaissance Squadron");
        Assert.True(cut == "Twenty-Second…" && cut.Length <= FlightLabels.MaxLabel - 2, $"cut: {cut}");
        Assert.True(Label("Cam Ranh Naval Aviation") == "Cam Ranh Naval Aviation 1", Label("Cam Ranh Naval Aviation"));
        // (A name SquadronRule.NewName made ("{type} Squadron, {field}"): the word with its comma shortened, its comma
        // kept; still too long, the field's tail dropped before any cut.)
        Assert.True(Label("MiG-23 Squadron, Cam Ranh") == "MiG-23 Sqn, Cam Ranh 1", Label("MiG-23 Squadron, Cam Ranh"));
        Assert.True(Label("F-15C Eagle Squadron, Andersen AFB") == "F-15C Eagle Sqn 1", Label("F-15C Eagle Squadron, Andersen AFB"));
        Assert.True(Label("MiG-21 Squadron, Varna") == "MiG-21 Squadron, Varna 1", "one that fits whole");
        Assert.True(Label("Long Range Fighter. Interceptor Regiment") == "Long Range Ftr. Int Regt 1", Label("Long Range Fighter. Interceptor Regiment"));
    }

    // ((Stale labels) A flight that moves to another squadron (SquadronRule.Repoint) takes that squadron's name and number;
    // one adopted by a carrier (CarrierAir.Adopt) goes back to its callsign.
    public static void ALabelFollowsItsSquadronAndDeck()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        Squadron a = NewSquadron(state, "blue", "18th TFW"), b = NewSquadron(state, "blue", "43rd Bomb Wing");
        Flight up = Up(state, "blue", a.Id, "Eagle 1"), viper = Up(state, "blue", b.Id, "Viper 1");
        Assert.True(ContactMarkers.MapLabel(state, up) == "18th TFW 1" && ContactMarkers.MapLabel(state, viper) == "43rd Bomb Wing 1", ContactMarkers.MapLabel(state, up));
        up.SquadronId = b.Id;
        Assert.True(ContactMarkers.MapLabel(state, up) == "43rd Bomb Wing 2" && FlightLabels.Full(state, up) == "43rd Bomb Wing 2", $"repointed: {ContactMarkers.MapLabel(state, up)}");
        up.CarrierHullId = 9;
        Assert.True(ContactMarkers.MapLabel(state, up) == "Eagle 1" && FlightLabels.Full(state, up) == null, $"adopted by a carrier: {ContactMarkers.MapLabel(state, up)}");
    }

    // Our flights: their squadron's name and number (the lowest free, kept while up); a carrier's and a transport's keep their callsigns; the
    // full name for the tooltip; asked again, the very same string.
    public static void OurFlightsAreNamedAfterTheirSquadron()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        CampaignState state = sim.State;
        Squadron wing = NewSquadron(state, "blue", "Kamchatka Interceptor Regiment");
        Flight first = Up(state, "blue", wing.Id, "Eagle 1"), second = Up(state, "blue", wing.Id, "Viper 1");
        Assert.True(ContactMarkers.MapLabel(state, second) == "Kamchatka Int Regt 2" && ContactMarkers.MapLabel(state, first) == "Kamchatka Int Regt 1",
                    $"numbered by id: {ContactMarkers.MapLabel(state, first)}, {ContactMarkers.MapLabel(state, second)}");
        Assert.True(FlightLabels.Full(state, first) == "Kamchatka Interceptor Regiment 1", $"the tooltip: {FlightLabels.Full(state, first)}");
        Assert.True(ReferenceEquals(ContactMarkers.MapLabel(state, first), ContactMarkers.MapLabel(state, first)), "kept, not made again");
        Assert.True(first.Name == "Eagle 1", "its callsign itself unchanged");
        // The first lands: its number free for the next one up; the second keeps its own.
        state.Flights.Remove(first);
        Flight third = Up(state, "blue", wing.Id, "Hawk 1");
        Assert.True(ContactMarkers.MapLabel(state, third) == "Kamchatka Int Regt 1" && ContactMarkers.MapLabel(state, second) == "Kamchatka Int Regt 2",
                    $"the lowest free: {ContactMarkers.MapLabel(state, third)}");
        // A carrier's flight and an airlift transport: their callsigns.
        Flight deck = Up(state, "blue", 0, "Falcon 1");
        deck.CarrierHullId = 7;
        Squadron airlift = NewSquadron(state, "blue", "Pearl Harbor transports");
        airlift.AirliftOf = "pearl";
        Flight reach = Up(state, "blue", airlift.Id, "Reach 1");
        Assert.True(ContactMarkers.MapLabel(state, deck) == "Falcon 1" && ContactMarkers.MapLabel(state, reach) == "Reach 1" && FlightLabels.Full(state, deck) == null,
                    "a carrier's flight and a transport keep their callsigns");
    }

    // An enemy flight: "Unknown aircraft" until identified, then his squadron's name as ours ("A"), its age badge after it as any contact's; the
    // tooltip's full name only for one shown by it. Fog off: his squadron's name.
    public static void AnIdentifiedEnemyFlightShowsItsSquadron()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        CampaignState state = sim.State;
        Squadron regiment = NewSquadron(state, "red", "Air Defence Fighter Regiment");
        Flight enemy = Up(state, "red", regiment.Id, "Flight 101");
        var contact = new Contact { MoverId = enemy.Id, Kind = ContactKind.Air, Position = enemy.Position, LastSeen = state.Now, SideId = "red", Name = enemy.Name };
        state.IntelOf(state.PlayerSideId).Contacts[enemy.Id] = contact;
        Assert.True(ContactMarkers.MapLabel(state, enemy) == "Unknown aircraft", $"unidentified: {ContactMarkers.MapLabel(state, enemy)}");
        contact.Identified = true;
        Assert.True(ContactMarkers.MapLabel(state, enemy) == "Air Defence Ftr Regt 1", $"identified: {ContactMarkers.MapLabel(state, enemy)}");
        state.Now = contact.LastSeen.AddMinutes(12);
        Assert.True(ContactMarkers.MapLabel(state, enemy) == "Air Defence Ftr Regt 1 · 12 min", $"out of sight: {ContactMarkers.MapLabel(state, enemy)}");
        // ((No leak) Numbered only among his identified contacts of the squadron: a flight of it up but never seen counts
        // for nothing, the second identified one is 2.)
        Flight unseen = Up(state, "red", regiment.Id, "Flight 102"), other = Up(state, "red", regiment.Id, "Flight 103");
        state.IntelOf(state.PlayerSideId).Contacts[other.Id] = new Contact { MoverId = other.Id, Kind = ContactKind.Air, Position = other.Position, LastSeen = state.Now, SideId = "red",
                                                                             Name = other.Name, Identified = true };
        Assert.True(ContactMarkers.MapLabel(state, other) == "Air Defence Ftr Regt 2" && unseen.Id < other.Id, $"the second identified: {ContactMarkers.MapLabel(state, other)}");
        state.Definition.fogOfWar = false;
        Assert.True(ContactMarkers.MapLabel(state, enemy) == "Air Defence Ftr Regt 1", "fog off: his squadron's name");
    }

    // (Two enemy flights never share a label: one asked of while unidentified (the map's tooltip asks of every label) gets
    // nothing and keeps nothing; identified after another of its squadron took 1, it is 2; forgotten while a third takes 2, then seen and
    // identified again, it is numbered again (3).
    public static void TwoEnemyFlightsNeverShareALabel()
    {
        CampaignSim sim = TestWorld.NewSim(d => d.fogOfWar = true);
        CampaignState state = sim.State;
        Squadron regiment = NewSquadron(state, "red", "Air Defence Fighter Regiment");
        Flight u = Up(state, "red", regiment.Id, "Flight 101"), b = Up(state, "red", regiment.Id, "Flight 102"), c = Up(state, "red", regiment.Id, "Flight 103");
        SortedDictionary<int, Contact> contacts = state.IntelOf(state.PlayerSideId).Contacts;
        Contact Seen(Flight f, bool identified) => contacts[f.Id] = new Contact { MoverId = f.Id, Kind = ContactKind.Air, Position = f.Position, LastSeen = state.Now, SideId = "red",
                                                                                  Name = f.Name, Identified = identified };
        Contact cu = Seen(u, false);
        Assert.True(ContactMarkers.MapLabel(state, u) == "Unknown aircraft" && FlightLabels.Label(state, u) == null && FlightLabels.Full(state, u) == null,
                    "unidentified: no label, no tooltip, nothing kept");
        Seen(b, true);
        Assert.True(ContactMarkers.MapLabel(state, b) == "Air Defence Ftr Regt 1", ContactMarkers.MapLabel(state, b));
        cu.Identified = true;
        Assert.True(ContactMarkers.MapLabel(state, u) == "Air Defence Ftr Regt 2", $"identified after: {ContactMarkers.MapLabel(state, u)}");
        // Forgotten; another takes 2; seen and identified again: numbered again.
        contacts.Remove(u.Id);
        Seen(c, true);
        Assert.True(ContactMarkers.MapLabel(state, c) == "Air Defence Ftr Regt 2", ContactMarkers.MapLabel(state, c));
        Seen(u, true);
        Assert.True(ContactMarkers.MapLabel(state, u) == "Air Defence Ftr Regt 3" && FlightLabels.Full(state, u) == "Air Defence Fighter Regiment 3",
                    $"seen again: {ContactMarkers.MapLabel(state, u)}");
        Assert.True(new[] { b, c, u }.Select(f => ContactMarkers.MapLabel(state, f)).Distinct().Count() == 3, "three labels, all apart");
    }

    public static void MultiplayerRejoinKeepsTheHostsFlightNumbersAndOnlyIdentifiedLabels()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var state = host.State;
        var wing = NewSquadron(state, "blue", "Kamchatka Interceptor Regiment");
        var first = Up(state, "blue", wing.Id, "Eagle 1");
        var second = Up(state, "blue", wing.Id, "Viper 1");
        Assert.True(FlightLabels.Label(state, first).EndsWith(" 1") && FlightLabels.Label(state, second).EndsWith(" 2"),
            "host assigned both numbers");
        state.Flights.Remove(first);
        var pair = new MultiplayerJointOrdersTests.Pair(host);
        void Same(Flight flight)
        {
            var map = pair.Guest.State;
            var projection = map.Flights.Single(f => f.Id == flight.Id);
            Assert.True(projection.Name == flight.Name && ContactMarkers.MapLabel(map, projection) == ContactMarkers.MapLabel(state, flight) &&
                FlightLabels.Full(map, projection) == FlightLabels.Full(state, flight), "same callsign, label and tooltip");
        }
        Same(second);
        var third = Up(state, "blue", wing.Id, "Hawk 1");
        var carrier = Up(state, "blue", 0, "Falcon 1");
        carrier.CarrierHullId = state.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 0).Ships[0].Id;
        pair.Sync();
        Same(second);
        Same(third);
        Same(carrier);
        Assert.True(FlightLabels.Label(state, third).EndsWith(" 1"), "reuse only the free number");
        var enemy = NewSquadron(state, "red", "Air Defence Fighter Regiment");
        Up(state, "red", enemy.Id, "Unseen");
        var contact = Up(state, "red", enemy.Id, "Flight 101");
        var seen = new Contact { MoverId = contact.Id, Kind = ContactKind.Air, SideId = "red", LastSeen = state.Now,
            Position = contact.Position, Name = contact.Name, Count = 1 };
        state.IntelOf("blue").Contacts.Clear();
        state.IntelOf("blue").Contacts[contact.Id] = seen;
        pair.Sync();
        Assert.True(pair.Seat.Frame.Tracks.Single().FlightLabel == null && pair.Seat.Frame.Tracks.Single().FlightTip == null,
            "no squadron label before identification");
        seen.Identified = true;
        pair.Sync();
        var guest = pair.Guest.State;
        var other = ContactMarkers.Enemies(guest).Single().Group;
        Assert.True(FlightLabels.Full(guest, other) == "Air Defence Fighter Regiment 1" && other.Id != contact.Id,
            "identified label, no enemy ID or unseen sibling count");
        state.Now = state.Now.AddMinutes(12);
        pair.Sync();
        string stale = ContactMarkers.MapLabel(guest, ContactMarkers.Enemies(guest).Single().Group);
        Assert.True(stale == ContactMarkers.MapLabel(state, contact) && stale.EndsWith("12 min"), "single age suffix on a held sighting");
        state.IntelOf("blue").Contacts.Clear();
        pair.Sync();
        Assert.True(FlightLabels.Full(guest, other) == null, "lost contact loses the tooltip");
        pair = new MultiplayerJointOrdersTests.Pair(host);
        Same(second);
        Same(third);
    }

    private static Squadron NewSquadron(CampaignState state, string side, string name)
    {
        var squadron = new Squadron { Id = state.NextId(), Name = name, SideId = side, BaseId = state.Definition.bases.First(b => b.side == side).id };
        state.Squadrons.Add(squadron);
        return squadron;
    }

    private static Flight Up(CampaignState state, string side, int squadronId, string callsign)
    {
        var flight = new Flight { Id = state.NextId(), Name = callsign, SideId = side, SquadronId = squadronId, Position = new GeoPoint(30, 140) };
        state.Flights.Add(flight);
        return flight;
    }
}
