using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSync13Tests
{
    public static void OperationAndPlannerShareOnePendingAnswer()
    {
        foreach (bool plannerFirst in new[] { true, false })
        {
            var sim = TestWorld.NewSim();
            var authority = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(authority);
            var link = new CampaignLink(authority);
            var seat = sim.RemoteSeat = new MapClient();
            sim.GuestView = true;
            seat.Receive(link.Capture("Map", true, 0), true);
            var sent = new List<MapRequest>();
            sim.SubmitOrder = request => { Assert.True(seat.Pending.Track(request, 0), "unique"); sent.Add(request); };
            var plan = new Decision { Kind = "plan", Id = 13 };
            var direct = new Decision { Kind = "operation", Id = 13 };
            Assert.True(sim.Decide(plannerFirst ? plan : direct) == null &&
                sim.Decide(plannerFirst ? direct : plan) != null && sent.Count == 1, "only one answer");
            Assert.True(sim.Decide(new Decision { Kind = "plan", Id = 14 }) == null &&
                sim.Decide(new Decision { Kind = "plan", Key = "north" }) == null &&
                sim.Decide(new Decision { Kind = "plan", Key = "south" }) == null &&
                sim.Decide(new Decision { Kind = "plan", Key = "north" }) != null, "other plans stay available");
            var reply = link.Handle(sent[0], "Map");
            Assert.True(reply.Refresh && reply.Error.Contains("closed"), "same closed offer response");
            seat.Pending.Receive(reply);
            seat.Pending.BindRecovery(1);
            var next = link.Capture("Hold", true, 0);
            seat.Pending.Tick(next, 100, 0, _ => { });
            Assert.True(seat.Pending.Blocked("operation/13"), "wait for display");
            seat.Pending.Tick(next, 200, 1, _ => { });
            Assert.True(!seat.Pending.Blocked("operation/13"), "release after recovery");
        }
    }

    public static void SingleRenameSurvivesAStaleReceipt()
    {
        foreach (bool hold in new[] { true, false })
        {
            var sim = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            var group = sim.State.TaskForces.First(t => MapOrders.Docked(sim, t));
            long now = 0;
            var link = new CampaignLink(sim, () => now);
            var seat = sim.RemoteSeat = new MapClient();
            sim.GuestView = true;
            seat.Receive(link.Capture("Map", true, 0), true);
            var sent = new List<MapRequest>();
            sim.SubmitOrder = r => { seat.Pending.Track(r, 0); sent.Add(r); };
            sim.QueueRename(group, "Patrol", _ => { });
            sim.FlushRenames(long.MaxValue);
            string phase = hold ? "Hold" : "Map";
            now = hold ? 10 : 4100;
            link.Capture(phase, true, 0);
            var reply = link.Handle(sent.Single(), phase);
            seat.Pending.Receive(reply);
            seat.Pending.BindRecovery(1);
            seat.Pending.Tick(link.Capture(phase, true, 0), now, 1, _ => { });
            sim.FlushRenames(long.MaxValue);
            Assert.True(seat.Renames.Review?.Text == "Patrol" && sent.Count == 1, "review without replay");
        }
    }

    public static void DrawingDependenciesMustEndAtAnAnchor()
    {
        MapDrawing Relative(int index) => new MapDrawing { Kind = "RelativeMarker", RelTo = index };
        bool Valid(params MapDrawing[] rows) => CampaignDecisions.ValidDrawings(rows.ToList());
        Assert.True(Valid(new MapDrawing { Kind = "Text", RelTo = -1 }, Relative(2), Relative(3),
            new MapDrawing { Kind = "Marker" }), "forward chain and independent text");
        Assert.True(!Valid(Relative(-1)) && !Valid(Relative(0)) && !Valid(Relative(1), Relative(0)), "invalid anchors");
    }

    public static void ChartReviewDoesNotAdvanceSilently()
    {
        var sim = TestWorld.NewSim();
        var seat = sim.RemoteSeat = new MapClient();
        sim.GuestView = true;
        seat.Receive(new CampaignLink(sim).Capture("Map", true, 0), true);
        var sent = new List<MapRequest>();
        sim.SubmitOrder = sent.Add;
        var chart = seat.Chart;
        var rows = new List<MapDrawing> { new MapDrawing { Kind = "Marker" } };
        chart.Displayed("[]", "[]");
        chart.Update(sim, rows, "first", true);
        chart.Update(sim, rows, "second", true);
        chart.Resolve(true);
        chart.Update(sim, rows, "second", false);
        Assert.True(chart.Review && sent.Count == 0, "renew review for a later change");
        chart.Resolve(true);
        chart.Update(sim, rows, "second", false);
        Assert.True(sent.Count == 1, "explicit second approval");
    }

    public static void ArrivalTimeSurvivesRepeatedVisitsAndRepair()
    {
        var host = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var group = host.State.TaskForces.First(t => t.Name == "DESRON 15");
        foreach (var ship in group.Ships) ship.Fuel = 0.5;
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient();
        var projection = new GuestProjection();
        string port = group.PortId;
        foreach (int minute in new[] { 0, 60, 119, 120, -1, 0, 60 })
        {
            group.PortId = minute < 0 ? null : port;
            group.InPortSince = minute < 0 ? default : host.State.Now.AddMinutes(-minute);
            if (minute == 120) updates.Reset();
            var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
            Assert.True(client.Apply(packet), "valid arrival picture");
            projection.Apply(display, client.Frame);
            var copy = display.State.TaskForces.Single(t => t.Id == group.Id);
            Assert.True(copy.InPortSince == group.InPortSince && copy.PortId == group.PortId &&
                host.Logistics.HoursToSupply(group) == display.Logistics.HoursToSupply(copy), "port timing " + minute);
            if (minute == 0) Assert.True(display.Logistics.HoursToSupply(copy) == 6, "berth then refuel");
        }
    }

    public static void InvalidArrivalCannotChangeTheDisplayedGroup()
    {
        var sim = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(sim);
        var projection = new GuestProjection();
        var first = link.Capture("Map", true, 0);
        projection.Apply(display, first);
        var group = display.State.TaskForces.First(t => !t.AtSea);
        DateTime arrival = group.InPortSince;
        foreach (long invalid in new[] { -1, first.Ticks + 1 })
        {
            var frame = link.Capture("Map", true, 0);
            frame.Points++;
            var unit = frame.Find(group.Id);
            var detail = GuestProjection.Unpack<GuestProjection.Detail>(unit.Detail);
            detail.InPortSince = invalid;
            unit.Detail = GuestProjection.Pack(detail);
            bool refused = false;
            try { projection.Apply(display, frame); }
            catch (System.IO.InvalidDataException) { refused = true; }
            Assert.True(refused && projection.AppliedRevision == first.Revision &&
                display.State.PointsOf(first.Side) == first.Points && group.InPortSince == arrival, "atomic rejection");
        }
    }

    public static void DeploymentReadinessExpiresWithThePictureItDescribes()
    {
        var prompt = new MapPrompts { Encounter = 7, Contact = "contact", Deployment = "first" };
        var frame = new MapFrame { Phase = "Hold", Session = "session", PhaseId = 2 };
        string key = prompt.ReadyKey(frame, 1);
        frame.Revision++;
        Assert.True(key != null && key == prompt.ReadyKey(frame, 1) && key != prompt.ReadyKey(frame, 2), "recovery barrier");
        prompt.Deployment = "second";
        Assert.True(key != prompt.ReadyKey(frame, 1), "revised positions");
        prompt.Deployment = "first";
        prompt.Encounter++;
        Assert.True(key != prompt.ReadyKey(frame, 1), "different encounter");
        prompt.Encounter--;
        frame.PhaseId++;
        Assert.True(key != prompt.ReadyKey(frame, 1), "next phase");
        frame.Phase = "Battle";
        Assert.True(prompt.ReadyKey(frame, 1) == null, "inactive during tactical play");
    }

    public static void FormationDamageKeepsGuestLaneObjects()
    {
        var host = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var display = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(host);
        var projection = new GuestProjection();
        var updates = new MapUpdates();
        var client = new MapClient();
        var first = updates.Publish(link.Capture("Map", true, 0), 0);
        Assert.True(client.Apply(first), "initial snapshot");
        projection.Apply(display, client.Frame);
        var lane = display.State.SeaLanes.Segments.First();
        var unit = host.State.Fronts.Divisions.First(d => d.SideId == host.State.PlayerSideId && d.Strength >= 75);
        host.Fronts.Beaten(unit, 0.25, "test");
        var change = updates.Publish(link.Capture("Map", true, 0), 100);
        Assert.True(change.Layers == null && change.Fronts == null && change.MarkerChanges != null &&
            change.Previous != 0, "only the changed formation");
        var payload = change.MarkerChanges;
        change.MarkerChanges = null;
        Assert.True(MapUpdates.Rebuild(change, client.Frame) == null, "different baseline rejected");
        change.Fronts = updates.Latest.Fronts + " ";
        Assert.True(MapUpdates.Rebuild(change, client.Frame) == null, "damaged land layer rejected");
        change.Fronts = null;
        change.MarkerChanges = payload;
        Assert.True(client.Apply(change), "valid delta");
        projection.Apply(display, client.Frame);
        Assert.True(ReferenceEquals(lane, display.State.SeaLanes.Segments.First()) &&
            display.GuestCounters.Single(c => c.Division.Id == unit.Id).Division.Strength == unit.Strength,
            "marker-only change keeps verified lanes");
    }
}
