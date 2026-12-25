using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerMissionTests
{
    private sealed class World
    {
        internal readonly CampaignSim Host, Guest;
        internal readonly CampaignLink Link;
        internal readonly MapClient Seat = new MapClient(() => 0);
        private readonly MapUpdates _stream = new();
        private readonly GuestProjection _projection = new();
        internal MapRequest Sent;

        internal World(CampaignSim host)
        {
            Host = host;
            Guest = TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            Guest.GuestView = true;
            Guest.RemoteSeat = Seat;
            Guest.SubmitOrder = q => Sent = MultiplayerLagTests.Transfer(new MapMessage { Request = q }, false, out _).Request;
            Link = new CampaignLink(host, () => 0);
        }

        internal void Sync(bool repair = false)
        {
            if (repair) Link.Refresh(_stream, Seat.RequestRefresh().SyncId);
            var packet = _stream.Publish(Link.Capture("Map", true, 0));
            Assert.True(Seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "valid frame");
            _projection.Apply(Guest, Seat.Frame);
            Seat.Displayed(Seat.Frame);
        }

        internal PendingFlight Prepare(string name)
        {
            var squadron = Host.State.Squadrons.First(s => s.Name == "18th TFW");
            var flight = Host.Air.Prepare(squadron, "usaf_f-15c", "AirToAir", 2, name, false, out string why);
            Assert.True(flight != null, why);
            return flight;
        }

        internal MapRequest Order(PendingFlight p, string kind, GeoPoint point)
        {
            Sent = null;
            string error = Guest.Decide(new Decision { Kind = "ground-mission", Id = p.Id, Key = kind, Lat = point.Lat, Lon = point.Lon });
            Assert.True(error == null && Sent != null, error);
            return Sent;
        }
    }

    public static void ADelayedGroundOrderCannotReplaceOrCancelANewerPatrol()
    {
        foreach (bool deck in new[] { false, true })
        foreach (string action in new[] { "cap", "clearorder", "air-cancel" })
        {
            var (carrierSim, _, hull) = CarrierAirTests.World();
            var w = new World(deck ? carrierSim : TestWorld.NewSim());
            var p = deck ? w.Host.Deck.Prepare(hull, "usn_f-14a", "AirToAir", 2, "Flight", false, out _) : w.Prepare("Flight");
            Assert.True(p != null, "flight prepared");
            var f = w.Host.Missions.StandIn(p);
            GeoPoint At(int bearing) => GeoPoint.Offset(f.Position, bearing, 80);
            Assert.True(w.Host.Missions.Cap(f, At(90)) == null && p.LaunchWhenReady, "first patrol");
            w.Sync();
            var old = action == "air-cancel" ? w.Seat.Request(action, index: p.Id) : w.Order(p, action, At(15));
            Assert.True(w.Host.Missions.Cap(f, At(180)) == null && p.LaunchWhenReady, "same launch flag, changed order");
            var current = p.Order;
            var aircraft = p.Airframes.ToArray();
            int queued = w.Host.State.PendingFlights.Count;
            var reply = w.Link.Handle(old, "Map");
            Assert.True(reply.Conflict && reply.Error != null && p.Order == current && p.LaunchWhenReady &&
                w.Host.State.PendingFlights.Count == queued && w.Host.State.PendingFlights.Contains(p) &&
                p.Airframes.SequenceEqual(aircraft), "stale action refused before the next publication");
            w.Sync();
            var fresh = w.Order(p, "cap", At(45));
            Assert.True(w.Link.Handle(fresh, "Map").Error == null && GeoPoint.DistanceNm(p.Order.Point, At(45)) < .01,
                "fresh patrol accepted");
        }
    }

    public static void FlightIdentitySurvivesUnrelatedPreparationButNotReplacementOrRepair()
    {
        var w = new World(TestWorld.NewSim());
        var p = w.Prepare("First");
        w.Sync();
        var original = w.Guest.State.PendingFlights.Single(x => x.Id == p.Id);
        var editor = w.Guest.Missions.StandIn(original);
        var intent = new MissionIntent(w.Guest, editor);
        var version = w.Seat.Frame.Air.Versions[p.Id];
        w.Prepare("Second");
        w.Host.State.Now = w.Host.State.Now.AddMinutes(1);
        w.Sync();
        Assert.True(w.Guest.State.LiveFlight(editor) && intent.Current(w.Guest, editor) &&
            version.Equals(w.Seat.Frame.Air.Versions[p.Id]), "unrelated preparation and time do not invalidate an editor");
        w.Sync(repair: true);
        var replacement = w.Guest.Missions.StandIn(w.Guest.State.PendingFlights.Single(x => x.Id == p.Id));
        Assert.True(!intent.Current(w.Guest, replacement), "review after explicit repair");
        var cancel = w.Seat.Request("air-cancel", index: p.Id);
        var clone = GuestProjection.Unpack<PendingFlight>(GuestProjection.Pack(p));
        w.Host.State.PendingFlights.Remove(p);
        w.Host.State.PendingFlights.Add(clone);
        Assert.True(w.Link.Handle(cancel, "Map").Conflict && w.Host.State.PendingFlights.Contains(clone), "reused queue slot");
        w.Sync();
        Assert.True(w.Seat.Frame.Air.Versions[p.Id].Generation != version.Generation, "new generation");
        var missing = w.Seat.Request("air-release", index: p.Id);
        missing.FlightRevision = 0;
        Assert.True(w.Link.Handle(missing, "Map").Error != null && !clone.LaunchWhenReady, "missing revision refused");
    }

    public static void DraftRetainsItsOriginalOrdersAcrossBothDeliveryOrders()
    {
        foreach (bool delivered in new[] { true, false })
        {
            var (sim, group) = MultiplayerSyncTests.AtSea();
            var w = new World(sim);
            w.Sync();
            var source = w.Guest.State.Mover(group.Id);
            var draft = new MissionIntent(w.Guest, source);
            group.Position = GeoPoint.Offset(group.Position, 90, 1);
            w.Sync();
            Assert.True(draft.Current(w.Guest, source), "movement alone");
            var old = w.Seat.Request("decision", unitId: group.Id);
            var target = GeoPoint.Offset(group.Position, 90, 50);
            old.Type = GuestProjection.Pack(new Decision { Kind = "mission", Key = "hunt", Id = group.Id,
                Count = (int)Missions.AreaNm, Lat = target.Lat, Lon = target.Lon });
            Assert.True(sim.Missions.Patrol(group, GeoPoint.Offset(group.Position, 0, 30)) == null, "changed on host");
            var patrol = group.Mission;
            if (delivered) w.Sync();
            Assert.True(draft.Current(w.Guest, source) != delivered, "old draft never silently retargeted");
            Assert.True(w.Link.Handle(old, "Map").Error != null && group.Mission == patrol, "host guards in-flight order");
        }
    }
}
