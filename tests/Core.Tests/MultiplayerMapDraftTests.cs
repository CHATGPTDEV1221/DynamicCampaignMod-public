using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerMapDraftTests
{
    private sealed class Map
    {
        internal readonly CampaignSim Host, Guest;
        internal readonly TaskForce Group;
        internal readonly CampaignLink Link;
        internal readonly MapClient Seat = new(() => 0);
        internal readonly List<MapRequest> Sent = new();
        private readonly MapUpdates _publisher = new();
        private readonly GuestProjection _projection = new();

        internal Map()
        {
            (Host, Group) = MultiplayerSyncTests.AtSea();
            Group.LeavingPortUntil = default;
            Guest = TestWorld.NewSim(c => c.fogOfWar = true);
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            Link = new CampaignLink(Host, () => 0);
            Guest.GuestView = true;
            Guest.RemoteSeat = Seat;
            Guest.SubmitOrder = Sent.Add;
        }

        internal Mover Copy => Guest.State.Mover(Group.Id);

        internal void Sync(bool repair = false, bool display = true)
        {
            if (repair) Link.Refresh(_publisher, Seat.RequestRefresh().SyncId);
            var packet = _publisher.Publish(Link.Capture("Map", true, 0), 0);
            Assert.True(Seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "receive paused map");
            _projection.Apply(Guest, Seat.Frame);
            if (display) Assert.True(Seat.Displayed(Seat.Frame), "display map");
        }
    }

    public static void PausedWaypointCannotAdoptAReplacementPatrolBeforeThePanelRefreshes()
    {
        var map = new Map();
        var first = GeoPoint.Offset(map.Group.Position, 90, 35);
        Assert.True(map.Host.Missions.Course(map.Group, first, false) == null, "place first waypoint");
        map.Sync();
        var shown = new ReviewedRoute(map.Guest, map.Copy, null);
        var point = map.Copy.Route.First(p => p.IsWaypoint);
        var area = DrawnAreaTests.Ring(map.Group.Position, 60);
        Assert.True(map.Host.Missions.Patrol(map.Group, map.Group.Position, area: area) == null, "replace course");
        map.Sync();
        Assert.True(map.Copy.Route.Contains(point) && !shown.Current(map.Guest, map.Copy, null),
            "the projection reused the object but the square is stale");
        Assert.True(shown.Move(map.Guest, map.Copy, null, point, 0, first) == ReviewedRoute.Conflict &&
            map.Sent.Count == 0 && map.Group.Mission.Kind == MissionKind.Patrol, "no move can cancel the new patrol");
    }

    public static void AHostCanAppendToItsRedrawnCourseBeforeTheNextPublication()
    {
        var map = new Map();
        map.Sync();
        var host = new ReviewedRoute(map.Host, map.Group, map.Link);
        var start = GeoPoint.Offset(map.Group.Position, 90, 15);
        var next = GeoPoint.Offset(start, 90, 10);
        var delayed = map.Seat.Request("course", next.Lat, next.Lon, unitId: map.Group.Id);
        Assert.True(host.Plot(map.Host, map.Group, map.Link, start, false) == null, "new course");
        Assert.True(!host.Current(map.Host, map.Group, map.Link), "the previous picture cannot authorize an append");
        var drawn = new ReviewedRoute(map.Host, map.Group, map.Link);
        Assert.True(drawn.Plot(map.Host, map.Group, map.Link, next, true) == null, "second click after redraw");
        Assert.True(map.Link.Handle(delayed, "Map").Error != null, "old guest request still stale");
        map.Sync();
        Assert.True(map.Copy.Route.Count(p => p.IsWaypoint) == 2, "both points arrive together");
    }

    public static void ADirectClickUsesTheRouteThatWasDrawnEvenWhenItWasEmpty()
    {
        foreach (bool append in new[] { false, true })
        {
            var map = new Map();
            map.Group.Route.Clear();
            map.Sync();
            var remote = new ReviewedRoute(map.Guest, map.Copy, null);
            var local = new ReviewedRoute(map.Host, map.Group, map.Link);
            var point = GeoPoint.Offset(map.Group.Position, 90, 20);
            var area = DrawnAreaTests.Ring(map.Group.Position, 60);
            Assert.True(map.Host.Missions.Patrol(map.Group, map.Group.Position, area: area) == null, "intervening patrol");
            map.Sync(display: false);
            Assert.True(remote.Plot(map.Guest, map.Copy, null, point, append) != null &&
                local.Plot(map.Host, map.Group, map.Link, point, append) != null, "both stale direct actions refused");
            map.Seat.Displayed(map.Seat.Frame);
            Assert.True(remote.Plot(map.Guest, map.Copy, null, point, append) != null && map.Sent.Count == 0 &&
                map.Group.Mission.Kind == MissionKind.Patrol, "a map receipt cannot replace the panel review");
            var fresh = new ReviewedRoute(map.Guest, map.Copy, null);
            Assert.True(fresh.Plot(map.Guest, map.Copy, null, point, append) == null &&
                map.Link.Handle(map.Sent.Single(), "Map").Error == null && map.Group.Mission == null, "deliberate replacement");
        }
    }

    public static void WaypointSurvivesMovementButNotARepairDuringTheDrag()
    {
        var map = new Map();
        var to = GeoPoint.Offset(map.Group.Position, 90, 35);
        Assert.True(map.Host.Missions.Course(map.Group, to, false) == null, "course");
        map.Sync();
        var shown = new ReviewedRoute(map.Guest, map.Copy, null);
        var local = new ReviewedRoute(map.Host, map.Group, map.Link);
        map.Group.Position = GeoPoint.Offset(map.Group.Position, 90, 1);
        map.Sync();
        Assert.True(shown.Current(map.Guest, map.Copy, null) && local.Current(map.Host, map.Group, map.Link),
            "movement on the same leg keeps the visible marker valid");
        map.Sync(repair: true, display: false);
        var repaired = new ReviewedRoute(map.Guest, map.Copy, null);
        Assert.True(!repaired.Current(map.Guest, map.Copy, null), "wait for display before input");
        Assert.True(map.Seat.Displayed(map.Seat.Frame), "display repaired map");
        var point = map.Copy.Route.First(p => p.IsWaypoint);
        var drop = GeoPoint.Offset(to, 0, 5);
        Assert.True(shown.Move(map.Guest, map.Copy, null, point, 0, drop) == ReviewedRoute.Conflict &&
            !local.Current(map.Host, map.Group, map.Link) && map.Sent.Count == 0, "both old drags ended");
        Assert.True(repaired.Move(map.Guest, map.Copy, null, point, 0, drop) == null &&
            map.Link.Handle(map.Sent.Single(), "Map").Error == null, "a fresh drag reaches the host");
        map.Sync();
        Assert.True(GeoPoint.DistanceNm(map.Copy.Route.Last(p => p.IsWaypoint).Point, drop) < 0.01, "new point displayed");
    }

    public static void PatrolHandlesBelongToTheDisplayedAreaAndOwner()
    {
        var map = new Map();
        var other = GameMasterWorlds.AtSea(map.Host, "CVBG Kitty Hawk", GeoPoint.Offset(map.Group.Position, 0, 40));
        var area = DrawnAreaTests.Ring(map.Group.Position, 60);
        Assert.True(map.Host.Missions.Patrol(map.Group, map.Group.Position, area: area) == null, "patrol");
        other.Mission = map.Group.Mission;
        map.Sync();
        var shown = new PatrolEdit(map.Guest, map.Copy, null);
        var second = map.Guest.State.Mover(other.Id);
        Assert.True(second.Mission.Area.SequenceEqual(map.Copy.Mission.Area) &&
            !shown.Current(map.Guest, second, null), "identical geometry cannot reuse the previous owner's handles");
        var changed = map.Group.Mission.Area.ToList();
        changed[1] = GeoPoint.Offset(changed[1], 90, 8);
        Assert.True(map.Host.Missions.Redraw(map.Group, changed) == null, "change corner");
        map.Sync();
        Assert.True(!shown.Current(map.Guest, map.Copy, null) && shown.Apply(map.Guest, null, area) == PatrolEdit.Conflict &&
            map.Sent.Count == 0, "old handle cannot redraw the new area");
    }

    public static void SoloDragKeepsTheOriginalPointWhenAnEarlierWaypointIsReached()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        group.LeavingPortUntil = default;
        var to = GeoPoint.Offset(group.Position, 90, 35);
        group.Route.Add(new RoutePoint { Point = group.Position, IsWaypoint = true });
        var second = new RoutePoint { Point = to, IsWaypoint = true };
        group.Route.Add(second);
        var shown = new ReviewedRoute(sim, group, null);
        group.Route.RemoveAt(0);
        var drop = GeoPoint.Offset(to, 0, 4);
        Assert.True(shown.Move(sim, group, null, second, 1, drop) == null &&
            GeoPoint.DistanceNm(group.Route.Last(p => p.IsWaypoint).Point, drop) < 0.01, "move the surviving point");
    }

    public static void OnlyTheSubmittedAreaCanBeRetiredByItsReceipt()
    {
        var order = new MissionSubmission();
        var first = new GroupMission { Kind = MissionKind.Hunt };
        var later = new GroupMission { Kind = first.Kind }; // even another draft at the same point
        order.Sent = first;
        Assert.True(order.Waiting(first) && !order.Waiting(later), "pending state follows the original area");
        Assert.True(!order.Finish(first, later) && order.Sent == null, "old reply cannot consume the next draft");
        order.Sent = later;
        Assert.True(!order.Finish(first, later) && order.Waiting(later), "a duplicate cannot unlock the new submission");
        Assert.True(order.Finish(later, later) && !order.Finish(later, later), "one reply for the displayed order");
    }

    public static void IdleChartCannotEraseAMarkerButExplicitClearStillWorks()
    {
        var map = new Map();
        map.Sync();
        var chart = map.Seat.Chart;
        var rows = new List<MapDrawing> { new MapDrawing { Kind = "Marker", Lat = 32 } };
        string host = GuestProjection.Pack(rows);
        chart.Displayed(host, host);
        Assert.True(!chart.Update(map.Guest, null, host, false) && chart.Draft == null && map.Sent.Count == 0,
            "no tool input even if the renderer lost the marker");
        Assert.True(chart.Update(map.Guest, null, host, true), "repair requests a replacement from the host");
        chart.Displayed(host, host);
        chart.Update(map.Guest, new List<MapDrawing>(), host, false);
        Assert.True(GuestProjection.Unpack<Decision>(map.Sent.Single().Type).Drawings.Count == 0,
            "an intentional clear still sends the empty chart");
    }

    public static void MovingAnExistingLabelPreservesTheEditAcrossAHostChartUpdate()
    {
        // Only the game runs the drawing state manager. Check its handoff to the shared chart.
        string adapter = File.ReadAllText(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")),
            "..", "..", "..", "src", "UI", "Map", "DrawingTools.cs"));
        Assert.True(adapter.Contains("EditingChart => InUseNow || _tool == typeof(EditTextInteractionState)") &&
            adapter.Contains("if (EditingChart)") && adapter.Contains("sim?.RemoteSeat?.Chart.BeginEdit();") &&
            adapter.Contains("_edited = true;") && adapter.Contains("&& !EditingChart &&") &&
            adapter.Contains("chart.Update(sim, _edited ? CurrentDrawings() : null") &&
            adapter.Contains("if (_layer == null || EditingChart)"),
            "both seats defer chart replacement while an existing label is being moved");

        var map = new Map();
        map.Host.State.Drawings.Add(new MapDrawing { Kind = "Text", Text = "Patrol", Lat = 32, Lon = 140 });
        map.Sync();
        var chart = map.Seat.Chart;
        string original = GuestProjection.Pack(map.Guest.State.Drawings);
        chart.Displayed(original, original);
        var layer = GuestProjection.Unpack<List<MapDrawing>>(original);
        layer.Single().Lat = 33;
        map.Host.State.Drawings.Single().Lat = 34;
        map.Sync();
        string updated = GuestProjection.Pack(map.Guest.State.Drawings);
        Assert.True(map.Guest.State.Drawings.Single().Lat == 34 &&
            !chart.Update(map.Guest, layer, updated, true) && chart.Review && map.Sent.Count == 0,
            "the host's change requires review after the gesture");
        chart.Resolve(true);
        chart.Update(map.Guest, null, updated, false);
        var request = GuestProjection.Unpack<Decision>(map.Sent.Single().Type);
        var moved = request.Drawings.Single();
        Assert.True(request.Key == MapLayers.Hash(updated) && moved.Lat == 33 && moved.Text == "Patrol",
            "retained the moved label against the reviewed chart");
    }

    public static void AClickOnAnOldChartDraftCannotDecideANewerOne()
    {
        foreach (bool keep in new[] { false, true })
        foreach (bool before in new[] { false, true })
        {
            var map = new Map();
            map.Sync();
            var chart = map.Seat.Chart;
            chart.Displayed("[]", "[]");
            var local = new List<MapDrawing> { new MapDrawing { Kind = "Text", Text = "A" } };
            string host = GuestProjection.Pack(new[] { new MapDrawing { Kind = "Marker", Lat = 4 } });
            chart.Update(map.Guest, local, host, true);
            int original = chart.Revision;
            if (before) chart.BeginEdit();
            chart.Resolve(keep, original);
            if (!before) chart.BeginEdit();
            local[0].Text = "B";
            Assert.True(!chart.Update(map.Guest, local, host, false) && chart.Review && !chart.Editing &&
                chart.Draft == GuestProjection.Pack(local) && map.Sent.Count == 0, "new gesture survives both decisions");
            chart.Resolve(keep, original);
            Assert.True(chart.Review && chart.Revision != original && !chart.UseHost, "stale review click refused");
            chart.Resolve(keep, chart.Revision);
            bool replace = chart.Update(map.Guest, null, host, false);
            Assert.True(keep ? !replace && GuestProjection.Unpack<Decision>(map.Sent.Single().Type).Drawings.Single().Text == "B" :
                replace && map.Sent.Count == 0, "only the new review may resolve the latest chart");
        }
    }

    public static void IdleChartRetriesTheExactRetainedDraft()
    {
        var map = new Map();
        map.Sync();
        var chart = map.Seat.Chart;
        chart.Displayed("[]", "[]");
        var rows = new List<MapDrawing> { new MapDrawing { Kind = "Marker", Lat = 32 } };
        map.Seat.Backlogged = true;
        chart.Update(map.Guest, rows, "[]", false);
        rows.Clear();
        map.Seat.Backlogged = false;
        chart.Update(map.Guest, null, "[]", false);
        Assert.True(GuestProjection.Unpack<Decision>(map.Sent.Single().Type).Drawings.Single().Lat == 32,
            "a later render failure cannot clear the waiting draft");
    }
}
