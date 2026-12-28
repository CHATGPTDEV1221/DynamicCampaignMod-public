using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerConcurrentAirTests
{
    public static void OnlyOneSeatCanClaimACallsignOrReleaseTheSameFlight()
    {
        foreach (bool sea in new[] { false, true })
        {
            var (carrier, _, deck) = CarrierAirTests.World();
            var host = sea ? carrier : TestWorld.NewSim();
            host.Weather.Sample = (p, utc) => default;
            var squadron = host.State.Squadrons.First(q => q.Name == "18th TFW");
            var pair = new Pair(host);
            string name = pair.Seat.Frame.Air.Callsigns.First();
            string type = sea ? "usn_f-14a" : "usaf_f-15c";
            MapRequest Dispatch(string action) => pair.Send(() => pair.Guest.Forward(action, type: type, load: "AirToAir",
                count: 2, squadron: sea ? 0 : squadron.Id, deck: sea ? deck.Id : 0, callsign: name));
            var orders = new[] { Dispatch("air-prepare"), Dispatch("air-launch") };
            var job = sea ? host.Deck.Prepare(deck, type, "AirToAir", 2, name, false, out _)
                : host.Air.Prepare(squadron, type, "AirToAir", 2, name, false, out _);
            Assert.True(job != null && job.ReadyAt > host.State.Now, "host claimed the flight");
            pair.Refuse(orders);
            pair.Sync();
            Assert.True(pair.Guest.State.PendingFlights.Single(p => p.Callsign == name).Id == job.Id,
                "one order shown in the shared queue");

            var editor = host.Missions.StandIn(job);
            var review = new MissionIntent(host, editor, pair.Link);
            MapRequest Action(string action) => pair.Send(() => pair.Guest.Forward(action, index: job.Id));
            var release = Action("air-release");
            var cancel = Action("air-cancel");
            pair.Accept(release);
            Assert.True(job.LaunchWhenReady && !review.Current(host, editor, pair.Link) &&
                pair.Guest.State.PendingFlights.Single(p => p.Id == job.Id).LaunchWhenReady,
                "the guest launch updates both queues and expires the host's edit");
            pair.Refuse(new[] { cancel }, conflict: true);
            Assert.True(host.State.PendingFlights.Contains(job), "the stale cancellation left the flight intact");
            pair.Accept(Action("air-cancel"));
            Assert.True(!host.State.PendingFlights.Contains(job) && pair.Guest.State.PendingFlights.All(p => p.Id != job.Id),
                "only a reviewed cancellation stands down the flight");
        }
    }

    public static void ADelayedCancelCannotStandDownAReplacementWithTheSameFlightId()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var host = TestWorld.NewSim();
            var squadron = host.State.Squadrons.First(q => q.Name == "18th TFW");
            var first = host.Air.Prepare(squadron, "usaf_f-15c", "AirToAir", 2, "Patrol", false, out var why);
            Assert.True(first != null, why);
            var pair = new Pair(host);
            int id = first.Id;
            MapRequest Cancel() => pair.Send(() => pair.Guest.Forward("air-cancel", index: id));
            var old = Cancel();
            var version = pair.Seat.Frame.Air.Versions[id];
            var editor = pair.Guest.Missions.StandIn(pair.Guest.State.PendingFlights.Single(p => p.Id == id));
            var draft = new MissionIntent(pair.Guest, editor);

            // Keep every visible field and the real squadron roster identical.
            var replacement = GuestProjection.Unpack<PendingFlight>(GuestProjection.Pack(first));
            replacement.Airframes.Clear();
            replacement.Airframes.AddRange(first.Airframes);
            host.State.PendingFlights[host.State.PendingFlights.IndexOf(first)] = replacement;
            Assert.True(FlightOrders.Terms(host.State, first) == FlightOrders.Terms(host.State, replacement), "same orders");
            if (delivered) pair.Sync();
            pair.Refuse(new[] { old }, conflict: true);
            if (!delivered) pair.Sync();
            var current = pair.Guest.Missions.StandIn(pair.Guest.State.PendingFlights.Single(p => p.Id == id));
            Assert.True(pair.Seat.Frame.Air.Versions[id].Generation != version.Generation &&
                !draft.Current(pair.Guest, current) && host.State.PendingFlights.Contains(replacement),
                "a replacement requires review even when the visible orders match");
            pair.Accept(Cancel());
            Assert.True(!host.State.PendingFlights.Contains(replacement) &&
                replacement.Airframes.All(a => a.Status == AirframeStatus.Ready) &&
                pair.Guest.State.PendingFlights.All(p => p.Id != id), "a fresh cancellation stands down the replacement");
        }
    }

    public static void AlertAircraftCanBeReleasedButNeverSilentlyCancelledOrRedirected()
    {
        var host = TestWorld.NewSim();
        var alert = host.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 2, out var why);
        Assert.True(alert != null && host.Alerts.Held(alert) == 2, why ?? "alert aircraft prepared");
        var job = host.State.PendingFlights.First(p => p.AlertLineId == alert.Id);
        var pair = new Pair(host);
        MapRequest Launch() => pair.Send(() => pair.Guest.Forward("air-release", index: job.Id));
        // A modified release must still be refused at the authority, even with a valid revision.
        var cancel = Launch();
        cancel.Action = "air-cancel";
        var point = GeoPoint.Offset(host.State.Position(host.State.Base(alert.BaseId)), 90, 40);
        var redirect = pair.Decide(new Decision { Kind = "ground-mission", Key = "cap",
            Id = job.Id, Lat = point.Lat, Lon = point.Lon });
        pair.Refuse(new[] { cancel, redirect });

        var release = Launch();
        alert.AutoIntercept = !alert.AutoIntercept;
        pair.Refuse(new[] { release }, conflict: true);
        pair.Sync();
        Assert.True(!job.LaunchWhenReady && job.Order == null && host.Alerts.Held(alert) == 2,
            "an earlier launch cannot preempt changed alert orders");
        pair.Accept(Launch());
        var copy = pair.Guest.State.PendingFlights.Single(p => p.Id == job.Id);
        Assert.True(job.LaunchWhenReady && copy.LaunchWhenReady && copy.AlertLineId == 0 && job.AlertLineId == 0 &&
            host.State.AlertLines.Contains(alert), "a fresh release detaches the flight and keeps the alert line");
    }

    public static void CoverChecksTheChosenGroupEvenBeforeTakeoff()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var host = TankerTests.Sim();
            var at = new GeoPoint(34.5, 141);
            var (_, fighters) = TankerTests.SharedFlights(host, at);
            fighters.FuelNm = fighters.MaxFuelNm;
            var group = GameMasterWorlds.AtSea(host, "DESRON 15", GeoPoint.Offset(at, 90, 20));
            var squadron = host.State.Squadrons.First(q => q.Name == "18th TFW");
            var job = host.Air.Prepare(squadron, "usaf_f-15c", "AirToAir", 2, "Patrol", false, out _);
            Assert.True(job != null, "a second flight is arming");
            var pair = new Pair(host, TankerTests.Sim());
            MapRequest Cover(string kind, int id) =>
                pair.Decide(new Decision { Kind = kind, Key = "cover", Id = id, Target = group.Id });
            var commands = new[]
            {
                pair.Send(() => pair.Guest.Forward("cover", fighters.Id, index: group.Id)),
                Cover("mission", fighters.Id), Cover("ground-mission", job.Id)
            };
            Assert.True(host.Missions.Course(group, GeoPoint.Offset(at, 90, 40), false) == null, "target changed course");
            if (delivered) pair.Sync();
            pair.Refuse(commands, MissionIntent.Changed);
            if (!delivered) pair.Sync();
            Assert.True(job.Order == null && !job.LaunchWhenReady && fighters.Mission == null,
                "a stale cover order cannot launch or redirect a flight");
            pair.Accept(Cover("mission", fighters.Id));
            Assert.True(fighters.Mission?.TargetId == group.Id &&
                pair.Guest.State.Mover(fighters.Id).Mission?.TargetId == group.Id, "cover after reviewing the new course");
        }
    }

    public static void FlightOrdersCannotReplaceANewerPatrolOrReturnToBase()
    {
        var host = TankerTests.Sim();
        var at = new GeoPoint(34.5, 141);
        var (tanker, fighters) = TankerTests.SharedFlights(host, at);
        fighters.FuelNm = fighters.MaxFuelNm;
        var pair = new Pair(host, TankerTests.Sim());
        MapRequest Direct(string action) => pair.Send(() => pair.Guest.Forward(action, fighters.Id, at));
        MapRequest Mission(string key) => pair.Decide(new Decision { Kind = "mission", Key = key,
            Id = fighters.Id, Lat = at.Lat, Lon = at.Lon, Count = 20 });
        var queued = new[]
        {
            Direct("course"), Direct("move"), Direct("append"), Direct("cancel"), Direct("rtb"), Direct("land"),
            Direct("cap"), Direct("search"), Mission("cap"), Mission("search"),
            pair.Send(() => pair.Guest.Forward("refuel", tanker.Id, index: fighters.Id))
        };
        var station = GeoPoint.Offset(at, 0, 20);
        Assert.True(host.Missions.Cap(fighters, station) == null, "host assigned a patrol");
        pair.Refuse(queued);
        pair.Sync();
        var remote = (Flight)pair.Guest.State.Mover(fighters.Id);
        Assert.True(remote.Mission?.Kind == MissionKind.Cap && remote.Mission.Point.Equals(station) &&
            tanker.Mission == null, "no earlier order redirected the patrol or tanker");
        var intent = new MissionIntent(host, fighters, pair.Link);
        var recall = Direct("rtb");
        var patrol = Mission("cap");
        pair.Accept(recall);
        pair.Refuse(new[] { patrol });
        Assert.True(fighters.Returning && remote.Returning && !intent.Current(host, fighters, pair.Link),
            "an accepted return home supersedes the old flight editor and pending patrol");
    }

    public static void ARedrawnReliefMustBeReviewedBeforeStoppingIt()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var host = TankerTests.Sim();
            var at = new GeoPoint(34.5, 141);
            var (_, flight) = TankerTests.SharedFlights(host, at);
            flight.FuelNm = flight.MaxFuelNm;
            var area = DrawnAreaTests.Ring(at, 30);
            Assert.True(host.Missions.Cap(flight, at, relieved: true, area: area) == null, "relieved patrol");
            var station = host.State.ReliefStations.Single();
            var pair = new Pair(host, TankerTests.Sim());
            MapRequest Stop(bool viaMission) => pair.Decide(viaMission
                ? new Decision { Kind = "mission", Id = flight.Id, Key = "stoprelief" }
                : new Decision { Kind = "stop-relief", Id = station.Id });
            var orders = new[] { Stop(false), Stop(true) };
            var changed = area.ToList();
            changed[2] = GeoPoint.Offset(changed[2], 90, 20);
            Assert.True(host.Missions.Redraw(flight, changed) == null, "host changes the station perimeter");
            if (delivered) pair.Sync();
            pair.Refuse(orders, DecisionGuard.Conflict, conflict: true, refresh: true);
            if (!delivered) pair.Sync();
            Assert.True(pair.Guest.State.ReliefStations.Single().Mission.Area.SequenceEqual(changed),
                "the revised relief stays on the guest map");

            var draft = new MissionIntent(host, flight, pair.Link);
            // Exercise a reviewed stop through each entry point across the two delivery timings.
            pair.Accept(Stop(delivered));
            Assert.True(!draft.Current(host, flight, pair.Link) && !host.State.ReliefStations.Any() &&
                !pair.Guest.State.ReliefStations.Any() && flight.Mission?.StationId == 0 &&
                flight.Mission.Area.SequenceEqual(changed), "stopping relief preserves the current patrol and expires its old editor");
        }
    }

    public static void FlyHomeCannotRedispatchAircraftJustStoodDown()
    {
        var host = TestWorld.NewSim();
        var state = host.State;
        state.StockOf("misawa").JetFuelT = 5000;
        var home = new Squadron { Id = state.NextId(), Name = "Home", BaseId = "atsugi", SideId = state.PlayerSideId };
        var away = new Squadron { Id = state.NextId(), Name = "Away", BaseId = "misawa", SideId = state.PlayerSideId, ParentId = home.Id };
        state.Squadrons.Add(home);
        state.Squadrons.Add(away);
        const string type = "usaf_f-15c";
        for (int i = 0; i < 4; ++i)
            away.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = type, Status = AirframeStatus.Ready });
        var held = host.Rebases.Send(away, type, 2, "Transfer", home.BaseId, out var why);
        Assert.True(held != null, why);
        var pair = new Pair(host);
        MapRequest FlyHome() => pair.Decide(new Decision { Kind = "fly-home", Id = away.Id });
        var old = FlyHome();
        host.Air.Cancel(held);
        pair.Refuse(new[] { old }, DecisionGuard.Conflict, conflict: true, refresh: true);
        pair.Sync();
        var reviewed = FlyHome();
        pair.Accept(reviewed);
        var departed = state.PendingFlights.Single(p => p.SquadronId == away.Id);
        Assert.True(departed.Rebase.ToId == home.BaseId && departed.Airframes.Count == 4 &&
            pair.Guest.State.PendingFlights.Single(p => p.Id == departed.Id).Airframes.Count == 4 &&
            pair.Deliver(reviewed).Error == null && state.PendingFlights.Count(p => p.SquadronId == away.Id) == 1,
            "all four depart only after review and a retry cannot launch twice");
    }
}
