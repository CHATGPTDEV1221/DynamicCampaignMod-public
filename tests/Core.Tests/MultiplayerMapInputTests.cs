using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Pair = MultiplayerJointOrdersTests.Pair;

internal static class MultiplayerMapInputTests
{
    public static void DockedEscortsCanChangeStationsButCannotSailByCourse()
    {
        var host = TestWorld.NewSim();
        var group = host.State.TaskForces.First(t => t.Ships.Count >= 2 && MapOrders.Docked(host, t));
        var port = group.PortId;
        var pair = new Pair(host);
        var copy = pair.Guest.State.TaskForces.Single(t => t.Id == group.Id);
        int ship = group.Ships[1].Id;
        MapRequest Order(string action) => pair.Send(() => pair.Guest.Forward(action, group.Id, group.Position,
            index: ship, station: new Station { Right = 2, Ahead = -1 }));
        pair.Accept(Order("station"));
        Assert.True(copy.Stations[ship].Right == 2 && group.Stations[ship].Ahead == -1, "station set in port");
        var oldReset = Order("reset-formation");
        host.Orders.SetStation(group, group.Ships[1], new Station { Ahead = 4 });
        pair.Refuse(new[] { oldReset });
        pair.Sync();
        pair.Accept(Order("lead"));
        Assert.True(copy.Ships[0].Id == ship && group.Ships[0].Id == ship, "the same leader before sailing");
        pair.Accept(Order("reset-formation"));
        Assert.True(copy.Stations.Count == 0 && group.Stations.Count == 0, "default screen restored");
        var speed = group.Telegraph == SpeedStep.Full ? SpeedStep.Half : SpeedStep.Full;
        pair.Accept(pair.Send(() => pair.Guest.Forward("speed", group.Id, count: (int)speed)));
        Assert.True(copy.Telegraph == speed && group.Telegraph == speed, "both seats can set the next sortie's speed");
        pair.Refuse(new[] { Order("course"), Order("patrol") }, "Group unavailable.");
        Assert.True(group.PortId == port && copy.PortId == port, "formation orders cannot sortie the group");
    }

    public static void AConvoyCanArrangeItsEscortWithoutTakingNavigationOrders()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        group.LeavingPortUntil = default;
        group.Convoy = new Convoy { Ships = group.Ships.Count - 1, EscortId = group.Ships[1].Id };
        var pair = new Pair(host);
        int escort = group.Ships[1].Id;
        Assert.True(!pair.Seat.Frame.Find(group.Id).Controllable && pair.Seat.Request("course", unitId: group.Id) == null,
            "convoy navigation remains under logistics");
        var station = pair.Send(() => pair.Guest.Forward("station", group.Id, index: escort, station: new Station { Right = 2 }));
        pair.Accept(station);
        Assert.True(group.Stations[escort].Right == 2, "convoy escort station set");
        var forged = pair.Seat.Request("lead", unitId: group.Id);
        forged.Action = "course";
        forged.Lat = group.Position.Lat;
        forged.Lon = group.Position.Lon;
        pair.Refuse(new[] { forged }, "Group unavailable.");
        pair.Accept(pair.Send(() => pair.Guest.Forward("reset-formation", group.Id)));
        Assert.True(group.Stations.Count == 0 && group.Convoy.EscortId == escort, "the manifest is unchanged");
    }

    public static void FormationCanBeRedrawnAndEditedBeforeTheNextHostPublication()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        group.LeavingPortUntil = default;
        var pair = new Pair(host);
        var hull = group.Ships[1];
        var old = pair.Send(() => pair.Guest.Forward("station", group.Id, index: hull.Id, station: new Station { Right = 1 }));
        host.Orders.SetStation(group, hull, new Station { Ahead = 2 });
        var now = new FormationEdit(host, group, hull.Id, FormationEdit.Stamp(group), pair.Link);
        Assert.True(now.Current(host, group, hull.Id, pair.Link), "redraw is immediately usable");
        pair.Refuse(new[] { old });
        pair.Sync();
        Assert.True(now.Current(host, group, hull.Id, pair.Link), "unchanged publication preserves an active drag");
        host.Orders.SetStation(group, hull, new Station { Ahead = 3 });
        Assert.True(!now.Current(host, group, hull.Id, pair.Link), "a competing station invalidates the drag");
    }

    public static void AChangedMergePartnerInvalidatesInstantActionsAndAppearsOnBothMaps()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var target = GameMasterWorlds.AtSea(host, "CVBG Kitty Hawk", GeoPoint.Offset(group.Position, 0, 40));
        var other = GameMasterWorlds.AtSea(host, "Escort Flotilla 2", GeoPoint.Offset(group.Position, 90, 40));
        group.Mission = new GroupMission { Kind = MissionKind.Join, TargetId = target.Id };
        var pair = new Pair(host);
        var copy = pair.Guest.State.Mover(group.Id);
        var end = new MissionIntent(host, group, pair.Link);
        var guestEnd = new MissionIntent(pair.Guest, copy);
        var cancel = pair.Send(() => pair.Guest.Forward("cancel", group.Id));
        Assert.True(copy.Mission.TargetId == target.Id && MissionNames.Of(pair.Guest, copy) == MissionNames.Of(host, group),
            "the guest sees which friendly group will absorb the ships");
        // Regrouping redirects friendly orders in place without changing the route.
        Missions.Regrouped(host.State, target, other);
        Assert.True(group.Mission.TargetId == other.Id && !end.Current(host, group, pair.Link),
            "the old End mission click cannot cancel the redirected merge");
        pair.Refuse(new[] { cancel });
        pair.Sync();
        Assert.True(copy.Mission.TargetId == other.Id && !guestEnd.Current(pair.Guest, copy),
            "the new partner also invalidates the displayed guest action");
        var hunt = GuestProjection.VisibleMission(new GroupMission { Kind = MissionKind.Hunt, TargetId = 42 });
        Assert.True(hunt.TargetId == 0, "a hunt's quarry stays private");
        var round = new GroupMission { Kind = MissionKind.Refuel, TargetId = 1, Then = { 2, 3 } };
        var visible = GuestProjection.VisibleMission(round);
        round.Then.Clear();
        Assert.True(visible.Then.SequenceEqual(new[] { 2, 3 }), "the guest can review all the friendly receivers");
    }

    public static void ClearOrderCannotCancelAReplacementPendingMissionBetweenPanelTicks()
    {
        var host = TankerTests.Sim();
        var squadron = host.State.Squadrons.First(q => q.Name == "18th TFW");
        var job = host.Air.Prepare(squadron, "usaf_f-15c", "AirToAir", 2, "Patrol", false, out var refusal);
        Assert.True(job != null && job.ReadyAt > host.State.Now, refusal ?? "a flight is arming");
        var group = GameMasterWorlds.AtSea(host, "DESRON 15", new GeoPoint(34.5, 141));
        var standIn = host.Missions.StandIn(job);
        var first = host.State.Position(host.State.Base(squadron.BaseId));
        Assert.True(host.Missions.Cap(standIn, first) == null, "the host assigned a patrol");
        var pair = new Pair(host, TankerTests.Sim());
        var clear = new MissionIntent(host, standIn, pair.Link);
        Assert.True(clear.Current(host, standIn, pair.Link), "the displayed order is initially current");
        var change = pair.Decide(new Decision { Kind = "ground-mission", Key = "cover", Id = job.Id, Target = group.Id });
        Assert.True(pair.Deliver(change).Error == null && !clear.Current(host, standIn, pair.Link) &&
            job.Order?.TargetId == group.Id && job.LaunchWhenReady, "the new cover order survives an older Clear button");
    }

    private static (LandCell Cell, GeoPoint Click, GeoPoint Sea) Pocket(CampaignSim sim, GeoPoint near)
    {
        string side = sim.State.PlayerSideId;
        for (double nm = 0; nm <= 40; nm += 4)
            for (int bearing = 0; bearing < 360; bearing += nm == 0 ? 360 : 30)
            {
                var click = GeoPoint.Offset(near, bearing, nm);
                var cell = sim.Fronts.Map.CellAt(click.Lat, click.Lon);
                if (cell == null || !cell.Coast || cell.BaseIds.Length != 0 || sim.Fronts.OwnerOf(cell) != "red") continue;
                var landing = sim.Invasions.BeachOf(cell, cell.Centre);
                if (landing == null || sim.Invasions.BeachOf(cell, click) == null) continue;
                sim.Fronts.HandOver(cell, side);
                sim.Fronts.AddDivision(side, "Japan", "infantry", "Coast guard", cell, 100);
                sim.Fronts.ForgetPortValues();
                sim.Fronts.ForgetGroups();
                if (sim.Fronts.CutOff(cell.Index, sim.Fronts.SideIndex(side)))
                    return (cell, click, landing.Value.Sea);
            }
        throw new InvalidOperationException("Expected an isolated coastal cell.");
    }

    private static TaskForce LandingGroup(CampaignSim sim, GeoPoint sea)
    {
        var group = sim.State.TaskForces.Where(t => t.SideId == sim.State.PlayerSideId && t.Convoy == null && sim.Invasions.LiftOf(t) > 0)
            .OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        if (!group.AtSea) sim.Orders.Sortie(group, force: true);
        group.PortId = group.DestinationPortId = null;
        group.Position = sea;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        group.Mission = null;
        return group;
    }

    public static void RepeatingTheCheckedLandingActionPreservesFiveHoursOfUnloading()
    {
        var host = PortAssaultTests.NewSim();
        var (cell, click, _) = Pocket(host, new GeoPoint(42.82, 132.88));
        var group = LandingGroup(host, host.Invasions.BeachOf(cell, click).Value.Sea);
        var since = host.State.Now.AddHours(-5);
        host.State.Fronts.Beachheads.Add(new Beachhead { SideId = group.SideId, CellId = cell.Id, Name = "Beach", LandedAt = since });
        Assert.True(host.Missions.LandBeach(group, cell, click) == null && group.Mission.HoldSince != null, "unloading");
        var mission = group.Mission;
        mission.HoldSince = since;
        var pair = new Pair(host, PortAssaultTests.NewSim());
        pair.Accept(pair.Decide(new Decision { Kind = "mission", Key = "landbeach", Id = group.Id, Lat = click.Lat, Lon = click.Lon }));
        Assert.True(group.Mission == mission && mission.HoldSince == since && pair.Guest.State.Mover(group.Id).Mission.HoldSince == since,
            "both seats preserve progress even when the checked entry is clicked again");
        var port = host.State.Definition.bases.First(b => host.Invasions.Invadable(b, group.SideId));
        group.Mission = mission = new GroupMission { Kind = MissionKind.Invade, BaseId = port.id, Point = host.State.Position(port) };
        pair.Sync();
        pair.Accept(pair.Decide(new Decision { Kind = "mission", Key = "invade", Id = group.Id, Text = port.id }));
        Assert.True(group.Mission == mission, "the checked port attack also retains the original mission");
    }

    public static void AHarbourOrderStaysBoundToTheQuotedCoastAndCost()
    {
        var host = PortAssaultTests.NewSim();
        string side = host.State.PlayerSideId;
        var east = Pocket(host, new GeoPoint(42.82, 132.88));
        var west = Pocket(host, new GeoPoint(38.95, 121.62));
        var group = LandingGroup(host, east.Sea);
        host.State.Points[side] = 1000;
        host.State.Fronts.HarbourWait["red"] = host.State.Now.AddHours(12);
        var pair = new Pair(host, PortAssaultTests.NewSim());
        var copy = (TaskForce)pair.Guest.State.Mover(group.Id);
        var quote = DecisionGuard.HarbourTerms(pair.Guest, copy);
        Assert.True(quote != null && quote == DecisionGuard.HarbourTerms(host, group) &&
            host.Invasions.HarbourSite(group).Cell == east.Cell, "both menus name the same coast");
        var local = new MissionIntent(host, group, pair.Link, harbourTerms: quote);
        var remote = new MissionIntent(pair.Guest, copy, harbourTerms: quote);
        MapRequest Order(string reviewed) => pair.Decide(new Decision { Kind = "mission", Key = "harbour", Id = group.Id, Expected = reviewed });
        var old = Order(quote);
        group.Position = west.Sea;
        Assert.True(host.Invasions.HarbourSite(group).Cell == west.Cell && !local.Current(host, group, pair.Link),
            "the nearest site changed without any new ship orders");
        pair.Refuse(new[] { old }, DecisionGuard.Conflict, conflict: true);
        pair.Sync();
        Assert.True(!remote.Current(pair.Guest, copy) && host.State.PointsOf(side) == 1000 &&
            !host.State.Fronts.HarbourWait.ContainsKey(side), "review before paying or starting the wait");
        pair.Refuse(new[] { Order(quote) }, DecisionGuard.Conflict, conflict: true);
        var reviewed = DecisionGuard.HarbourTerms(pair.Guest, copy);
        var fresh = Order(reviewed);
        pair.Accept(fresh);
        pair.Accept(fresh);
        Assert.True(group.Mission?.CellId == west.Cell.Id && copy.Mission?.CellId == west.Cell.Id &&
            host.State.PointsOf(side) == 1000 - Invasions.HarbourPoints && pair.Guest.State.PointsOf(side) == host.State.PointsOf(side) &&
            pair.Guest.State.Fronts.HarbourWait.Count == 1 && pair.Guest.Invasions.HarbourWaitLeft(side) == Invasions.HarbourWaitHours,
            "one charge and only our side's waiting period are visible after replay");
        host.Missions.End(group);
        host.Invasions.HarbourStep();
        pair.Sync();
        Assert.True(pair.Guest.Invasions.HarbourWaitLeft(side) == 0 && pair.Guest.State.PointsOf(side) == 1000,
            "a refund clears the guest's timer too");
    }

    // The standalone Core runner does not load the game's map controls. Check
    // their entry points as well as exercising the underlying orders above.
    public static void BothMenusRetainReviewedPartnersAndInstantActions()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));
        string menu = File.ReadAllText(Path.Combine(root, "Map", "OrdersMenu.cs"));
        string panel = File.ReadAllText(Path.Combine(root, "Mission", "MissionPanelViewModel.cs"));
        Assert.True(menu.Contains("if (kind != null) item.ReceiverId = other.Id;") &&
            menu.Contains("replenish.ReceiverId = taskForce.Id;") && menu.Contains("int target = entry.ReceiverId;"),
            "the direct and reverse map entries supply a partner even on the host");
        Assert.True(panel.Contains("entry.InstantReview = OrdersMenu.Review(_sim, entry)") &&
            panel.Contains("!row.Entry.InstantReview.Current(") && menu.Contains("Expected = entry.StrikeTerms ?? entry.HarbourTerms"),
            "instant actions and harbour orders check the choice as shown");
    }
}
