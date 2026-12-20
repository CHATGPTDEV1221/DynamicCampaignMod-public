using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerNativeTests
{
    public static void NativeMapFollowsAcknowledgedOrdersOnly()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var display = TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(host);
        var sender = new MapUpdates();
        var seat = new MapClient();
        var projection = new GuestProjection();
        var sq = host.State.Squadrons.First(s => s.Name == "18th TFW");
        void Sync()
        {
            Assert.True(seat.Apply(sender.Publish(link.Capture("Map", true, 0))), "verified frame");
            projection.Apply(display, seat.Frame);
        }
        Sync();
        Assert.True(display.State.TaskForces.All(g => g.SideId == host.State.PlayerSideId) &&
            display.State.Squadron(sq.Id).Airframes.Count == sq.Airframes.Count, "only projected groups and airfield");
        var target = display.State.Mover(group.Id) as TaskForce;
        Assert.True(target != null && target != group && target.Ships.Count == group.Ships.Count &&
            target.Ships.First().UnitIni == group.Ships.First().UnitIni && target.Ships.First() != group.Ships.First(), "real ship symbols from detached data");
        MapRequest sent = null;
        display.GuestView = true;
        display.RemoteSeat = seat;
        display.SubmitOrder = request => sent = request;
        var at = GeoPoint.Offset(group.Position, 90, 60);
        Assert.True(display.Forward("course", group.Id, at) == null && sent != null &&
            target.Route.Count == 0 && group.Route.Count == 0, "no local prediction");
        Assert.True(link.Handle(sent, "Map").Error == null && target.Route.Count == 0, "host decided");
        Sync();
        Assert.True(display.State.Mover(group.Id) == target && target.Route.Count == group.Route.Count &&
            target.Route.Count > 0 && target.Route.Last().Point.Lat == group.Route.Last().Point.Lat, "native route refreshed without losing selection");
        Assert.True(display.Forward("air-launch", type: "usaf_f-15c", load: "AirToAir", count: 2, squadron: sq.Id) == null &&
            link.Handle(sent, "Map").Error == null, "native air ops");
        Sync();
        Assert.True(display.State.PendingFlights.Single().Airframes.Count == 2, "native queue");
        seat.Disconnect();
        Assert.True(display.Forward("course", group.Id, at) != null, "closed connection blocks controls");
    }

    public static void BothHelmsCanOrderEveryFriendlyGroup()
    {
        var (host, destroyers) = MultiplayerSyncTests.AtSea();
        var s = host.State;
        var at = new GeoPoint(39.5, 134.5);
        var carrier = GameMasterWorlds.AtSea(host, "CVBG Kitty Hawk", GeoPoint.Offset(at, 0, 40));
        destroyers.LeavingPortUntil = default;
        var display = TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var seat = new MapClient();
        var projection = new GuestProjection();
        var stream = new MapUpdates();
        var link = new CampaignLink(host);
        var convoy = host.Supply.Sail("blue", s.Definition.Base("yokosuka"), s.Definition.Base("guam"),
            new BaseStock { ShipFuelT = 9000 });
        void Sync()
        {
            Assert.True(seat.Apply(stream.Publish(link.Capture("Map", true, 0))), "shared picture");
            projection.Apply(display, seat.Frame);
        }
        display.GuestView = true;
        display.RemoteSeat = seat;
        display.SubmitOrder = request =>
        {
            var result = link.Handle(request, "Map");
            Assert.True(result.Error == null, request.Action + " refused: " + result.Error);
            Sync();
        };
        foreach (var ours in new[] { carrier, destroyers })
        {
            var theirs = ours == carrier ? destroyers : carrier;
            Sync();
            var copy = (TaskForce)display.State.Mover(theirs.Id);
            void Send(string action, int target = 0, int count = 0, string port = null, GeoPoint point = default)
            {
                var error = display.Forward(action, theirs.Id, point, target, type: port, count: count);
                Assert.True(error == null, action + ": " + error);
                Assert.True(copy.Mission?.Kind == theirs.Mission?.Kind && copy.Route.Count == theirs.Route.Count &&
                    copy.SpeedKnots == theirs.SpeedKnots && copy.Position.Lat == theirs.Position.Lat, "consistent " + action);
            }
            Assert.True(display.Forward("course", ours.Id, GeoPoint.Offset(at, 45, 48)) == null, "guest can also order the host group");
            Assert.True(host.Missions.Course(ours, GeoPoint.Offset(at, 90, 60), false) == null, "host plots route");
            Send("course", point: GeoPoint.Offset(at, 45, 50));
            Send("append", point: GeoPoint.Offset(at, 100, 60));
            Send("move", point: GeoPoint.Offset(at, 30, 40));
            Assert.True(copy.Route.Count(p => p.IsWaypoint) == 2 && display.State.Mover(ours.Id).Route.Count == ours.Route.Count,
                "two independent plotted routes");
            Send("speed", count: (int)SpeedStep.Half);
            Send("rules", count: (int)Rules.AvoidContact);
            Send("emcon", count: (int)EmconSetting.Off);
            Send("ring", count: (int)ContactRing.Close);
            Assert.True(copy.Telegraph == SpeedStep.Half && copy.Rules == Rules.AvoidContact &&
                copy.Emcon == EmconSetting.Off && copy.Ring == ContactRing.Close, "formation controls mirrored");
            var invalid = seat.Request("rules", unitId: theirs.Id);
            invalid.Count = 1;
            Assert.True(link.Handle(invalid, "Map").Error != null && theirs.Rules == Rules.AvoidContact, "reject invalid rules");
            Send("patrol", point: at, count: 40);
            Assert.True(copy.Mission?.Kind == MissionKind.Patrol && copy.Route.Count(p => p.IsWaypoint) == 4, "four corners");
            Send("hunt", point: at, count: 20);
            Assert.True(copy.Mission?.Kind == MissionKind.Hunt && copy.Mission.AreaNm == 20, "hunt perimeter");
            Send("follow", ours.Id);
            Assert.True(copy.Mission?.TargetId == ours.Id, "follow");
            Send("rendezvous", ours.Id);
            Assert.True(copy.Mission?.Kind == MissionKind.Rendezvous, "meet");
            Send("escort", convoy.Id);
            Assert.True(copy.Mission?.TargetId == convoy.Id && copy.Mission.Kind == MissionKind.Escort, "escort");
            Send("cancel");
            Assert.True(copy.Mission == null, "mission cancelled");
            Send("returnport", port: "yokosuka");
            Assert.True(copy.Mission?.BaseId == "yokosuka" && copy.DestinationPortId == theirs.DestinationPortId, "port selected");
            var badPort = seat.Request("returnport", unitId: theirs.Id);
            badPort.Type = "no-port";
            Assert.True(link.Handle(badPort, "Map").Error != null && theirs.Mission.BaseId == "yokosuka", "no silent port substitution");
        }
    }

    public static void FriendlyPortSortiesReachTheMapAndNeverExposeEnemyGroups()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var group = sim.State.TaskForces.First(g => MapOrders.Docked(sim, g) && g.Name == "DESRON 15");
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(sim);
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        var guest = new MapClient();
        void Sync()
        {
            Assert.True(guest.Apply(updates.Publish(link.Capture("Map", true, 0))), "guest snapshot");
            projection.Apply(display, guest.Frame);
        }
        Sync();
        Assert.True(guest.Frame.Units.All(u => u.Airborne || sim.State.TaskForces.Any(g =>
            g.Id == u.Id && sim.State.IsPlayerSide(g.SideId))), "friendly groups only");
        var copy = display.State.TaskForces.Single(g => g.Id == group.Id);
        Assert.True(!copy.AtSea && copy.PortId == group.PortId && guest.Frame.Find(group.Id).Controllable, "port visible");
        var order = guest.Request("sortie", unitId: group.Id);
        var error = link.Handle(order, "Map").Error;
        Assert.True(error == null && group.AtSea, error ?? "sortie");
        Sync();
        Assert.True(display.State.Mover(group.Id) == copy && copy.AtSea, "sortied on both displays");
        Assert.True(link.Handle(guest.Request("sortie", unitId: group.Id), "Map").Error != null, "no second sortie");
    }

    public static void FlightAndConvoyDetailsSurviveAHostUpdateWithoutGrantingExtraOrders()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var guest = TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var s = host.State;
        var sq = s.Squadrons.First(q => q.Name == "18th TFW");
        var enemy = s.Squadrons.First(q => !s.IsPlayerSide(q.SideId));
        var pending = new PendingFlight { Id = s.NextId(), SquadronId = sq.Id, Callsign = "Patrol", StationId = 22, ReadyAt = s.Now.AddMinutes(10) };
        s.PendingFlights.Add(pending);
        s.PendingFlights.Add(new PendingFlight { Id = s.NextId(), SquadronId = enemy.Id, Callsign = "Hidden" });
        s.ReliefStations.Add(new ReliefStation { Id = 22, SquadronId = sq.Id, ReliefPendingId = pending.Id });
        group.Convoy = new Convoy { Number = 32, Holding = true, Ships = 1, Cargo = { JetFuelT = 71 } };
        var link = new CampaignLink(host);
        var seat = new MapClient();
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        void Apply()
        {
            var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
            Assert.True(seat.Apply(packet), "guest accepted logistics picture");
            projection.Apply(guest, seat.Frame);
        }
        Apply();
        Assert.True(guest.State.PendingFlights.Single().Id == pending.Id &&
            guest.State.ReliefStations.Single().ReliefPendingId == pending.Id && !seat.Frame.Air.Pending.ContainsKey(pending.Id),
            "friendly relief is visible and protected, enemy queue is private");
        Assert.True(seat.Request("air-cancel", index: pending.Id) == null, "no cancel for station-owned flight");
        var convoy = (TaskForce)guest.State.Mover(group.Id);
        Assert.True(convoy.Convoy.Holding && convoy.Convoy.Number == 32 && convoy.Convoy.Cargo.JetFuelT == 71, "cargo shown");
        s.PendingFlights.Remove(pending);
        s.ReliefStations.Clear();
        group.Convoy.Cargo.JetFuelT = 17;
        Apply();
        Assert.True(!guest.State.PendingFlights.Any() && !guest.State.ReliefStations.Any() && convoy.Convoy.Cargo.JetFuelT == 17,
            "cleared queue and changed cargo reflected without reopening");
    }

    public static void SharedCommandFitsEveryPlayableCampaignAndKeepsEnemyAirfieldsPrivate()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide",
            "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            var sim = GameMasterWorlds.Start(id, newRules: true);
            GuestProjection.UseDirectCommand(sim);
            var link = new CampaignLink(sim);
            var updates = new MapUpdates();
            var view = new MapClient();
            MapMessage Receive(out int bytes)
            {
                var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out bytes);
                Assert.True(view.Apply(packet), id + " verified map");
                return packet;
            }
            Receive(out int initial);
            var picture = view.Frame;
            var state = sim.State;
            foreach (var group in state.TaskForces)
            {
                var unit = picture.Find(group.Id);
                if (!state.IsPlayerSide(group.SideId))
                    Assert.True(unit == null, id + " concealed enemy group");
                else
                    Assert.True(unit != null && unit.Port == group.PortId &&
                        unit.Controllable == (group.Convoy == null && group.Ships.Count > 0), id + " " + group.Name);
            }
            var stations = GuestProjection.Unpack<GuestProjection.Station>(picture.Air.Station);
            var display = GameMasterWorlds.Start(id, newRules: true);
            GuestProjection.UseDirectCommand(display);
            new GuestProjection().Apply(display, picture);
            Assert.True(display.State.Squadrons.Select(q => q.Id).SequenceEqual(state.Squadrons.Where(q => state.IsPlayerSide(q.SideId)).Select(q => q.Id)) &&
                display.State.Command.Nodes.Count == state.Command.Nodes.Count && display.State.FeedTold == state.FeedTold,
                id + " same friendly air roster, command posts and feed");
            Assert.True(stations.Squadrons.Count > 0 && stations.Squadrons.All(q => state.IsPlayerSide(q.SideId)) &&
                stations.Stocks.Keys.All(b => state.IsPlayerSide(state.OwnerOf(b))), id + " friendly air only");
            Assert.True(Receive(out int delta).SameAir && delta < initial, id + " unchanged stations sent once");
            Console.WriteLine($"  Shared command | {id} | {picture.Units.Count} units | {stations.Squadrons.Count} squadrons | {initial} bytes, {delta} delta");
        }
    }

    public static void CooperativeGroundWarStillAdvancesOnTheCampaignMap()
    {
        var campaign = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var catalog = new FixedCatalog();
        var nav = new NavGrid(Heightmap.Load(campaign.bounds, TestPaths.Heightmap).Carve(campaign.straits), campaign.bounds);
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog, new StartOptions { NewRules = true }), nav, catalog);
        GuestProjection.UseDirectCommand(sim);
        Assert.True(sim.Fronts.On, "land front active");
        int steps = 0;
        sim.Fronts.Stepped += () => steps++;
        sim.Fronts.Update();
        var initial = sim.State.Fronts.SteppedThrough;
        TestWorld.Run(sim, TimeSpan.FromHours(2));
        Assert.True(steps >= 2 && sim.State.Fronts.SteppedThrough >= initial.AddHours(2) &&
            !sim.State.Command.Nodes.Any(n => sim.State.Command.Automatic(n)), "land war runs without delegating ships or airfields");
    }

    public static void MultiplayerLocksOnlyFriendlyCommanders()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var s = sim.State;
        var tree = s.Command;
        tree.Sync(s);
        var node = tree.NodeOf(group.Id);
        tree.Set(node, Automation.Automatic);
        Assert.True(tree.Automatic(node), "ordinary theatre still allows delegation");
        GuestProjection.UseDirectCommand(sim);
        tree.ReturnToAutomatic(node);
        tree.Set(node, Automation.Automatic);
        sim.AI.CommandNow();
        Assert.True(!tree.Nodes.Any(n => tree.Automatic(n)) && sim.AI.Replan(node) == 0, "no friendly commander takeover");
        sim.Advance(s.Now.AddMinutes(20));
        Assert.True(s.AiSides.Values.Any(a => a.SideId != s.PlayerSideId && a.NextPlan > s.Now), "enemy still plans");
        string save = CampaignSave.Write(s, new CampaignSave.Header { CampaignId = s.Definition.Id,
            Name = "Cooperative session", CampaignTime = s.Now, PlayerSideId = s.PlayerSideId });
        var restored = CampaignSave.Read(save, s.Definition, out _, out string reason);
        Assert.True(restored != null && !restored.Command.HumanOnly && !save.Contains("HumanOnly"), reason ?? "solo reload has no session lock");
        var other = TestWorld.NewSim();
        other.State.Mode = CampaignMode.Career;
        bool rejected = false;
        try { GuestProjection.UseDirectCommand(other); }
        catch (InvalidOperationException) { rejected = true; }
        Assert.True(rejected && !other.State.Command.HumanOnly, "career cannot enter multiplayer");
    }
}
