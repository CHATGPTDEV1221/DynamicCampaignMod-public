using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerAmphibiousTests
{
    private static CampaignSim World() => TestWorld.NewSim(c =>
    {
        c.ground.lift["usn_lha_tarawa"] = 3;
        c.ground.lift["usn_lpd_austin"] = 2;
        c.ground.lift["usn_lst_newport"] = 1;
        c.Base("yokosuka").depot = true;
        c.Base("atsugi").port = "yokosuka";
    });

    public static void AGuestSeesActualBattalionsOnEachShipUntilTheyReturn()
    {
        var host = World();
        var s = host.State;
        var group = s.TaskForces.First(g => g.Name == "ARG Tarawa");
        var ships = group.Ships.Where(h => host.Invasions.LiftOf(h) > 0).OrderBy(h => host.Invasions.LiftOf(h)).ToArray();
        int enemy = s.TaskForces.First(t => !s.IsPlayerSide(t.SideId) && t.Ships.Count > 0).Ships[0].Id;
        s.Consolidating.Add(new Consolidation { ShipId = ships[0].Id, BaseId = group.PortId, Until = s.Now.AddDays(1) });
        s.Fronts.EmptyShips.Add(new EmptyLift { ShipId = ships[1].Id, Since = s.Now, InPortSince = s.Now });
        s.WornLifts.Add(new WornLift { ShipId = ships[2].Id, InPortSince = s.Now, Strengths = { 0.5, 1 } });
        s.Fronts.EmptyShips.Add(new EmptyLift { ShipId = enemy, Since = s.Now });
        s.WornLifts.Add(new WornLift { ShipId = enemy, Strengths = { 0.75 } });
        s.Consolidating.Add(new Consolidation { ShipId = enemy, BaseId = "vladivostok", Until = s.Now.AddDays(2) });
        var pair = new Pair(host, World());
        var guest = pair.Guest;
        var copy = guest.State.TaskForces.Single(t => t.Id == group.Id);
        void Check(int aboard)
        {
            var local = host.Invasions.BattalionsReadout(group);
            var remote = guest.Invasions.BattalionsReadout(copy);
            Assert.True(local.Aboard == aboard && remote.Aboard == aboard && local.Lift == 6 &&
                remote.Details == local.Details && remote.Bar == local.Bar && remote.Card == local.Card &&
                remote.Countdown == local.Countdown, "same capacity, troops aboard and re-embarkation clocks");
        }
        Check(2);
        Assert.True(guest.State.Fronts.EmptyShips.Single().ShipId == ships[1].Id &&
            guest.State.WornLifts.Single().Strengths.SequenceEqual(new[] { 0.5, 1.0 }) &&
            guest.State.Consolidating.Single().ShipId == ships[0].Id, "only friendly ships");

        s.WornLifts[0].Strengths.Clear();
        pair.Sync();
        Check(0);
        Assert.True(guest.Invasions.AssaultRefused(copy, guest.State.Base("vladivostok")) ==
            host.Invasions.AssaultRefused(group, s.Base("vladivostok")) &&
            guest.Invasions.AssaultRefused(copy, guest.State.Base("vladivostok")) != null, "cannot invade while empty");
        s.Consolidating.Clear();
        s.WornLifts.Clear();
        s.Fronts.EmptyShips.Clear();
        pair.Sync();
        Check(6);
        Assert.True(guest.Invasions.AssaultRefused(copy, guest.State.Base("vladivostok")) == null,
            "a restocked force can invade again");
    }

    public static void EmptyAirliftPoolRemovesTroopOnlyDestinationsAndRefillsOnBothMaps()
    {
        var host = World();
        var s = host.State;
        string side = s.PlayerSideId;
        s.StockOf("misawa").Add(s.TargetOf("misawa"));
        s.Garrisons["misawa"] = 0;
        s.AirliftTroops[side] = 0;
        s.AirliftTroops["red"] = 1.75;
        var pair = new Pair(host, World());
        bool Listed(CampaignSim sim) => sim.Airlift.Destinations(side).Any(d => d.Base.id == "misawa");
        Assert.True(!Listed(host) && !Listed(pair.Guest) && pair.Guest.State.AirliftTroops.Count == 1 &&
            pair.Guest.Airlift.TroopsPool(side) == 0, "no troops available, only our pool is shared");
        s.AirliftTroops[side] = Airlift.PoolMax;
        pair.Sync();
        Assert.True(Listed(host) && Listed(pair.Guest), "replenishment makes the destination available");
        pair.Accept(pair.Decide(new Decision { Kind = "airlift", Place = "misawa" }));
        Assert.True(s.AirliftTroops[side] < Airlift.PoolMax && pair.Guest.Airlift.TroopsPool(side) == s.AirliftTroops[side] &&
            pair.Guest.State.PendingFlights.Single(p => p.Airlift?.ToBaseId == "misawa").Airlift.Troops > 0,
            "both seats see the troops spent and the loaded flight");
    }

    public static void InvalidLandingShipOrPoolCannotPartiallyApplyAnUpdate()
    {
        var pair = new Pair(World(), World());
        int points = pair.Guest.State.PointsOf("blue");
        pair.Host.State.Points["blue"] = points + 1;
        foreach (bool pool in new[] { false, true })
        {
            var frame = pair.Link.Capture("Map", true, 0);
            var section = MapBriefing.Read<JObject>(frame.Panels[1]);
            if (pool) section["AirliftTroops"] = Airlift.PoolMax + 1;
            else ((JArray)section["EmptyShips"]).Add(new JObject { ["ShipId"] = int.MaxValue });
            frame.Panels[1] = MapBriefing.Compress(GuestProjection.Pack(section));
            bool rejected = false;
            try { new GuestProjection().Apply(pair.Guest, frame); }
            catch (InvalidDataException) { rejected = true; }
            Assert.True(rejected && pair.Guest.State.PointsOf("blue") == points, "bad landing data rejected before publication");
        }
    }
}
