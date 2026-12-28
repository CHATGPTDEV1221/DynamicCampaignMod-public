using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerFlightStrikeTests
{
    private const string Bomber = "usaf_b-52g";
    private const string Base = "vladivostok", Alternate = "knevichi", Rail = "pyongyang";

    private static CampaignSim World()
    {
        var sim = LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true).Sim;
        sim.Weather.Sample = (point, utc) => default;
        // Give this campaign's bomber the strike load and the range for the return leg to Guam.
        ((FixedCatalog)sim.Catalog).EditAircraft = aircraft =>
        {
            if (aircraft.IniName != Bomber) return;
            aircraft.CruiseRangeNm = 9000;
            aircraft.Loadouts.AddRange(FixedCatalog.HeavyStrike(Bomber));
        };
        return sim;
    }

    public static void FlightStrikesRespectNewTargetsWhileArmingAndAfterTakeoff()
    {
        foreach (bool delivered in new[] { false, true })
        {
            var host = World();
            var state = host.State;
            var site = host.Admiralty.SitesFor("blue", LandTargetKind.AmmunitionStore).First();
            var order = host.Admiralty.OfferSite("blue", site, "Strike", "Site");
            if (order.Status == OrderStatus.Offered)
                Assert.True(host.Admiralty.Accept(order) == null, "active site order");
            var wing = state.Squadrons.First(s => s.SideId == state.PlayerSideId &&
                s.Airframes.Any(a => a.UnitIni == Bomber && a.Status == AirframeStatus.Ready));
            Logistics.AddAircraftStores(state.StockOf(wing.BaseId), host.Catalog, host.Catalog.Aircraft(Bomber), 1);
            var job = host.Air.Prepare(wing, Bomber, "StrikeHeavy", 1, "Strike", false, out var why);
            Assert.True(job != null && job.ReadyAt > state.Now, why ?? "bomber arming");
            var editor = host.Missions.StandIn(job);
            Assert.True(host.Missions.StrikeBase(editor, state.Base(Base)) == null, "first base selected");
            var pair = new Pair(host, World());
            Exercise(pair, editor, order.Id, delivered);

            var late = pair.Decide(new Decision { Kind = "ground-mission", Key = "strike", Id = job.Id, Text = Base });
            state.Now = job.ReadyAt;
            host.Air.UpdateGround();
            var airborne = state.Flights.Single(f => f.Name == job.Callsign);
            Assert.True(airborne.Mission?.SiteOrderId == order.Id && !state.PendingFlights.Contains(job),
                "the reviewed site strike went airborne");
            if (delivered) pair.Sync();
            pair.Refuse(new[] { late }, conflict: true);
            if (!delivered) pair.Sync();
            Assert.True(pair.Guest.State.PendingFlights.All(p => p.Id != job.Id) &&
                pair.Guest.State.Mover(airborne.Id)?.Mission?.SiteOrderId == order.Id,
                "a late ground order cannot redirect the airborne flight");
            Exercise(pair, airborne, order.Id, delivered);

            // The aircraft's own orders can still be current when a target closes.
            var rail = pair.Decide(new Decision { Kind = "mission", Key = "strikerail", Id = airborne.Id, Text = Rail });
            host.Fronts.Rail.Cut(Rail);
            if (delivered) pair.Sync();
            pair.Refuse(new[] { rail });
            if (!delivered) pair.Sync();
            Assert.True(airborne.Mission?.SiteOrderId == order.Id && pair.Guest.State.Mover(airborne.Id)?.Mission?.SiteOrderId == order.Id &&
                pair.Guest.Fronts.Rail.Closed(pair.Guest.Fronts.Rail.IndexOf(Rail)), "a closed junction leaves the site strike in place");
        }
    }

    private static void Exercise(Pair pair, Flight flight, int site, bool delivered)
    {
        var host = pair.Host;
        var guest = pair.Guest;
        bool ground = flight.OnGround != null;
        Flight Shown() => ground
            ? guest.Missions.StandIn(guest.State.PendingFlights.Single(p => p.Id == flight.Id))
            : (Flight)guest.State.Mover(flight.Id);
        MapRequest Attack(string key) => pair.Decide(new Decision
        {
            Kind = ground ? "ground-mission" : "mission", Id = flight.Id, Key = key,
            Text = key == "strike" ? Base : key == "strikerail" ? Rail : $"site:{site}",
            Target = key == "strike-site" ? site : 0
        });
        bool Targets(GroupMission mission, string key) => key switch
        {
            "strike" => mission?.Kind == MissionKind.StrikeBase && mission.BaseId == Base,
            "strikerail" => mission?.Kind == MissionKind.StrikeRail && mission.RailNodeId == Rail,
            _ => mission?.Kind == MissionKind.StrikeSite && mission.SiteOrderId == site
        };

        var draft = new MissionIntent(guest, Shown());
        string[] choices = { "strike", "strikerail", "strike-site" };
        var delayed = choices.Select(Attack).ToArray();
        Assert.True(host.Missions.StrikeBase(flight, host.State.Base(Alternate)) == null, "host retargeted the bomber");
        if (delivered) pair.Sync();
        Assert.True(draft.Current(guest, Shown()) != delivered, "the new target expires the displayed strike selection");
        pair.Refuse(delayed, conflict: ground);
        if (!delivered) pair.Sync();
        Assert.True(Shown().Mission?.BaseId == Alternate && flight.Mission?.BaseId == Alternate, "host target preserved");

        var accepted = new MapRequest[choices.Length];
        for (int i = 0; i < choices.Length; i++)
        {
            string key = choices[i];
            var local = new MissionIntent(host, flight, pair.Link);
            Assert.True(local.Current(host, flight, pair.Link), "host preview was current");
            accepted[i] = Attack(key);
            var reply = pair.Deliver(accepted[i]);
            Assert.True(reply.Error == null && !local.Current(host, flight, pair.Link),
                reply.Error ?? "guest retargeting expires the host preview before publication");
            pair.Sync();
            Assert.True(Targets(flight.Mission, key) && Targets(Shown().Mission, key) &&
                (!ground || flight.OnGround.LaunchWhenReady && Shown().OnGround.LaunchWhenReady),
                $"reviewed {key} reaches both seats");
        }
        var last = flight.Mission;
        foreach (var request in accepted)
            Assert.True(pair.Deliver(request).Error == null && flight.Mission == last, "replay preserves the latest target");
        pair.Sync();
        Assert.True(Targets(Shown().Mission, "strike-site") && flight.Weapons["bomb"] == 12 &&
            Shown().Weapons["bomb"] == 12, "retargeting and replay leave the bombs aboard");
    }
}
