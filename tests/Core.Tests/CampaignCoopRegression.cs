using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerCampaignCoopRegressionTests
{
    public static void UncertainRenameRetainsLatestDraftUntilReviewed()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var group = sim.State.TaskForces.First(g => MapOrders.Docked(sim, g));
        var link = new CampaignLink(sim);
        var seat = sim.RemoteSeat = new MapClient();
        sim.GuestView = true;
        var sent = new List<MapRequest>();
        sim.SubmitOrder = sent.Add;
        seat.Receive(link.Capture("Map", true, 0), true);
        sim.QueueRename(group, "Pacific", _ => { });
        sim.FlushRenames(long.MaxValue);
        sim.QueueRename(group, "Pacific Patrol", _ => { });
        sim.FlushRenames(long.MaxValue);
        Assert.True(sent.Count == 1, "one in flight");
        group.Name = "Pacific";
        sent[0].Completed(PendingCommands.Unconfirmed);
        sim.FlushRenames(long.MaxValue);
        var review = seat.Renames.Review;
        Assert.True(sent.Count == 1 && review?.Text == "Pacific Patrol", "uncertain draft kept");
        seat.Renames.Resolve(review, group.Name, true);
        seat.Receive(link.Capture("Hold", true, 0), true);
        sim.FlushRenames(long.MaxValue);
        Assert.True(sent.Count == 1, "no rename on hold");
        seat.Receive(link.Capture("Map", true, 0), true);
        seat.Backlogged = true;
        sim.FlushRenames(long.MaxValue);
        Assert.True(sent.Count == 1, "no rename during backlog");
        seat.Backlogged = false;
        sim.FlushRenames(long.MaxValue);
        Assert.True(sent.Count == 2 && GuestProjection.Unpack<Decision>(sent[1].Type).Expected ==
            DecisionGuard.Stamp("Pacific"), "reviewed value used as the new base");
        sim.GuestView = false;
        group.Name = "Another order";
        Assert.True(link.Handle(sent[1], "Map").Error == DecisionGuard.Conflict && group.Name == "Another order",
            "late edit cannot overwrite a newer name");
    }

    public static void DrawingsMeasureTheCompleteDecisionAndKeepRejectedWork()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim);
        var seat = sim.RemoteSeat = new MapClient();
        seat.Receive(link.Capture("Map", true, 0), true);
        sim.GuestView = true;
        var sent = new List<MapRequest>();
        sim.SubmitOrder = sent.Add;
        var chart = seat.Chart;
        string blank = GuestProjection.Pack(new List<MapDrawing>());
        chart.Displayed(blank, blank);
        var rows = new List<MapDrawing> { new MapDrawing { Kind = "Text", Text = "航路 \"A\" \\ 1" } };
        int Size() => GuestProjection.Pack(new Decision { Kind = "drawings", Drawings = rows,
            Key = MapLayers.Hash(blank) }).Length;
        while (Size() < CampaignDecisions.MaxPayload - 500)
            rows.Add(new MapDrawing { Kind = "Marker" });
        rows[0].Text += new string('x', CampaignDecisions.MaxPayload - Size());
        string boundary = rows[0].Text;
        rows[0].Text += "x";
        chart.Update(sim, rows, blank, false);
        Assert.True(sent.Count == 0 && chart.Problem.Contains("32769") && chart.Draft != null, "over limit before send");
        rows[0].Text = boundary;
        chart.Update(sim, rows, blank, false);
        Assert.True(sent.Count == 1 && sent[0].Type.Length == CampaignDecisions.MaxPayload && chart.InFlight,
            "exact limit includes escaping and base key");
        rows[0].Text = "Later edit";
        chart.Update(sim, rows, blank, false);
        sent[0].Completed("Chart changed");
        string remote = GuestProjection.Pack(new[] { new MapDrawing { Kind = "Marker", Lat = 5 } });
        chart.Update(sim, rows, remote, true);
        Assert.True(chart.Review && chart.Draft.Contains("Later edit") && sent.Count == 1, "explicit choice after rejection");
        chart.Resolve(true);
        chart.Update(sim, rows, remote, false);
        Assert.True(sent.Count == 2 && GuestProjection.Unpack<Decision>(sent.Last().Type).Key == MapLayers.Hash(remote),
            "replace only the reviewed version");
        sent.Last().Completed(null);
        chart.Update(sim, rows, GuestProjection.Pack(rows), true);
        Assert.True(!chart.InFlight && chart.Draft == null && sent.Count == 2, "confirmation ends submission");
        rows.Add(new MapDrawing { Kind = "Marker" });
        chart.Update(sim, rows, remote, true);
        Assert.True(chart.Review && sent.Count == 2, "concurrent edit stays local");
        chart.Resolve(false);
        Assert.True(chart.Update(sim, rows, remote, false), "show host chart by explicit choice");
    }

    public static void ChartReferencesAndEntryCountsAreChecked()
    {
        var points = new List<MapDrawing>();
        for (int i = 0; i < CampaignDecisions.MaxDrawings - 1; i++) points.Add(new MapDrawing { Kind = "PolygonMarker" });
        var polygon = new MapDrawing { Kind = "Polygon", Points = { 0, 1, 2 } };
        points.Add(polygon);
        Assert.True(CampaignDecisions.ValidDrawings(points), "valid geometry at the entry limit");
        polygon.Points[0] = points.Count;
        Assert.True(!CampaignDecisions.ValidDrawings(points), "missing polygon point");
        polygon.Points[0] = 0;
        points.Add(new MapDrawing { Kind = "Marker" });
        Assert.True(!CampaignDecisions.ValidDrawings(points), "one too many");
    }

    public static void SharedResumeInitializesTheHostRulesBeforeConstructingFronts()
    {
        foreach (bool modern in new[] { false, true })
        {
            const string id = "east_asia_1985";
            var sim = GameMasterWorlds.Start(id, newRules: modern);
            var frame = new CampaignLink(sim).Capture("Map", true, 0);
            var display = GameMasterWorlds.Start(id, newRules: MapBriefing.NewRulesFor(frame));
            GuestProjection.UseDirectCommand(display);
            new GuestProjection().Apply(display, frame);
            Assert.True(display.State.NewRules == modern && display.Fronts.On == sim.Fronts.On &&
                display.State.Fronts.Started == sim.State.Fronts.Started, "matching land rules");
        }
    }

    public static void DivisionLossUpdatesImmediately() => CheckDivision(false);
    public static void DivisionRemovalUpdatesImmediately() => CheckDivision(true);

    private static void CheckDivision(bool remove)
    {
        foreach (var campaign in new[] { "east_asia_1985", "pacific_1985_red_tide",
            "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            var sim = GameMasterWorlds.Start(campaign, newRules: true);
            GuestProjection.UseDirectCommand(sim);
            var link = new CampaignLink(sim);
            var updates = new MapUpdates();
            var client = new MapClient();
            MapFrame Send()
            {
                var message = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
                Assert.True(client.Apply(message), "map received");
                return client.Frame;
            }
            var first = Send();
            var d = sim.State.Fronts.Divisions.First(unit => unit.SideId == first.Side && unit.Strength >= 75);
            double before = d.Strength;
            sim.Fronts.Beaten(d, remove ? 1 : 0.25, "test");
            var next = Send();
            var marker = GuestProjection.Unpack<MapLayers.Land>(next.Fronts).Markers.SingleOrDefault(m => m.Id == d.Id);
            Assert.True(next.Ticks == first.Ticks && next.FrontHash != first.FrontHash && next.LayerHash == first.LayerHash, "fixed clock marker update");
            Assert.True(remove ? marker == null : marker?.Strength == before * 0.75 && marker.Organisation == d.Organisation,
                "division loss visible immediately");
            var quiet = link.Capture("Map", true, 0);
            Assert.True(ReferenceEquals(quiet.Layers, updates.Latest.Layers) && quiet.Layers == next.Layers,
                "same host cache object, identical content on guest");
            var request = client.RequestRefresh();
            link.Refresh(updates, request.SyncId);
            var rebuilt = link.Capture("Map", true, 0);
            Assert.True(rebuilt.Layers == quiet.Layers && !ReferenceEquals(rebuilt.Layers, quiet.Layers), "fresh host capture");
            var seen = FrontCounters.Visible(sim.State, sim.Fronts, first.Side, sim.Detection.RecceOf(first.Side));
            var markers = GuestProjection.Unpack<MapLayers.Land>(rebuilt.Fronts).Markers;
            Assert.True(markers.Count == seen.Count, "matches the native visibility grid");
            for (int i = 0; i < markers.Count; i++)
            {
                var m = markers[i];
                var unit = seen[i];
                Assert.True(m.Known == unit.Known && m.Side == unit.Division.SideId &&
                    m.Lat == unit.At.Lat && m.Lon == unit.At.Lon, "visible location and side");
                if (!unit.Ours && unit.Known != CounterKnowledge.Exact)
                    Assert.True(m.Id == null && m.Nation == null && m.Attack == null &&
                        m.Organisation == 0 && m.Strength == 0, "hidden details stay hidden after refresh");
            }
            Assert.True(client.Apply(updates.Publish(rebuilt)) && client.Frame.FrontHash == next.FrontHash && client.Frame.LayerHash == next.LayerHash, "refresh retains loss");
        }
    }

    public static void ExplicitSyncRepairsLocalDivergence()
    {
        const string id = "east_asia_1985";
        var sim = GameMasterWorlds.Start(id, newRules: true);
        var display = GameMasterWorlds.Start(id, newRules: true);
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        sim.State.Drawings.Add(new MapDrawing { Kind = "Marker", Lat = 30, Lon = 130 });
        var link = new CampaignLink(sim);
        var updates = new MapUpdates();
        var client = new MapClient();
        var projection = new GuestProjection();
        void Send() => Assert.True(client.Apply(updates.Publish(link.Capture("Map", true, 0))), "received");
        Send();
        projection.Apply(display, client.Frame);
        display.State.Drawings.Clear();
        var segments = display.State.SeaLanes.Segments;
        segments.RemoveAt(segments.Count - 1);
        var request = client.RequestRefresh();
        link.Refresh(updates, request.SyncId);
        Send();
        Assert.True(client.RepairPending && client.Request("decision") == null, "verified but not displayed");
        for (int i = 0; i < 4; ++i) Send();
        projection.Apply(display, client.Frame);
        client.Displayed(client.Frame);
        Assert.True(segments.Count == sim.State.SeaLanes.Segments.Count && display.State.Drawings.Count == 1 &&
            !client.RepairPending && client.Request("decision") != null, "descendant repaired both sections");
        var retained = segments[0];
        Send();
        projection.Apply(display, client.Frame);
        Assert.True(ReferenceEquals(segments[0], retained), "repair only once");
    }

    public static void OutOfOrderRecoveryDoesNotCompleteTwice()
    {
        var link = new CampaignLink(TestWorld.NewSim());
        var client = new MapClient();
        var updates = new MapUpdates();
        MapMessage Fresh()
        {
            link.Refresh(updates, client.RequestRefresh().SyncId);
            return updates.Publish(link.Capture("Map", true, 0));
        }
        var first = Fresh();
        Assert.True(client.Apply(first), "first recovery");
        var old = client.Frame;
        var second = Fresh();
        Assert.True(!client.Apply(first) && client.Apply(second), "matching sync only");
        client.Displayed(old);
        Assert.True(client.RepairPending, "old display cannot finish new sync");
        client.Displayed(client.Frame);
        long presented = client.PresentedSync;
        Assert.True(client.Apply(second) && !client.RepairPending && client.PresentedSync == presented, "idempotent");
    }

    public static void IndexedLaneQualityTracksLiveStateAndSameCountReplacements()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var lane = sim.Lanes.Network.Lanes.First(l => l.Segments.Count > 1);
        var list = sim.State.SeaLanes.Segments;
        foreach (var item in lane.Segments) sim.Lanes.StateOf(item).Quality = 80;
        var first = lane.Segments.OrderBy(s => s.Id, StringComparer.Ordinal).First();
        Assert.True(sim.Lanes.QualityOf(lane).Weakest == first, "ordinal tie");
        int at = list.FindIndex(s => s.Id == first.Id);
        var changed = new LaneSegmentState { Id = first.Id, Quality = 3 };
        list[at] = changed;
        Assert.True(sim.Lanes.StateOf(first) == changed && sim.Lanes.QualityOf(lane).Quality == 3, "same count");
        changed.Quality = 7;
        Assert.True(sim.Lanes.QualityOf(lane).Quality == 7, "live value");
        list.Reverse();
        Assert.True(sim.Lanes.StateOf(first) == changed, "reordered records");
        list.Remove(changed);
        Assert.True(sim.Lanes.StateOf(first) == null && sim.Lanes.QualityOf(lane).Quality == 80, "missing quality defaults to 100");
    }
}
