using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerConsistencyTests
{
    public static void MovingOriginDoesNotMoveAnUneditedPreview()
    {
        foreach (var type in new[] { OperationTemplate.AswArea, OperationTemplate.Barrier })
        {
            var sim = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            var link = new CampaignLink(sim);
            var seat = new MapClient();
            seat.Receive(link.Capture("Map", true, 0), true);
            var staff = sim.Admiralty;
            var target = staff.PlanTargets(type).Single();
            var draft = staff.Draft(type, target);
            var displayed = draft.Phases[0].Area;
            var request = seat.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = "plan", Count = (int)type, Key = target.Key,
                Areas = new[] { displayed }, Hours = new[] { draft.Phases[0].DurationHours }, EditedAreas = Array.Empty<int>() });
            var origin = sim.State.TaskForces.First(t => t.SideId == sim.State.PlayerSideId && t.Convoy == null && t.Ships.Count > 0);
            origin.Position = GeoPoint.Offset(origin.Position, 90, 25);
            Assert.True(GeoPoint.DistanceNm(staff.PlanTargets(type).Single().At, displayed) > 0.01, "default moved");
            var error = link.Handle(request, "Map").Error;
            Assert.True(error == null, error ?? "issued");
            var issued = staff.PhasesOf(sim.State.Operations.Single(o => o.Planned)).First();
            Assert.True(GeoPoint.DistanceNm(issued.Area, displayed) < 0.01, "confirmed preview stays fixed");
        }
    }

    public static void PausedRosterCacheMatchesFreshSerialization()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(sim);
        var panel = new MapBriefing();
        var s = sim.State;
        string prior = panel.Capture(sim)[2];
        Assert.True(ReferenceEquals(prior, panel.Capture(sim)[2]), "reuse immutable roster");
        void Change(Action edit)
        {
            edit();
            string current = panel.Capture(sim)[2];
            Assert.True(current != prior && current == new MapBriefing().Capture(sim)[2], "changed roster matches a fresh capture");
            prior = current;
        }
        var node = s.Command.Nodes.First();
        var person = s.Command.Staff.People.First();
        Change(() => node.Reserve += 0.01);
        Change(() => node.Steering.KeepCarrierBack = !node.Steering.KeepCarrierBack);
        Change(() => node.Locked.Add("reserve"));
        Change(() => person.Xp++);
        Change(() => person.Deeds.FirstDetections++);
        Change(() => person.Career.Add(new CommanderPost { Post = "Fleet" }));
        Change(() => person.Career.Last().Ended = "Transferred");
        Change(() => s.Command.Staff.Events.Add(new CommanderEvent { When = s.Now, Text = "Transferred" }));
        Change(() => s.Command.Staff.Events.Last().Text = "Returned");
        Change(() => s.Command.Staff.Replacements.Add(new Replacement { NodeId = node.Id, Opened = s.Now }));
        Change(() => s.Command.Staff.Replacements.Last().Candidates.Add(person.Id));
        Change(() => s.FleetBaseChoices["fleet"] = "port");
        Change(() => s.Command.Help = new GroupHelp { HelperId = 1, ForId = 2, Until = s.Now });
        var other = TestWorld.NewSim();
        Assert.True(panel.Capture(other)[2] == new MapBriefing().Capture(other)[2], "new campaign has no stale roster");
    }

    public static void RejectedPicturesLeaveTheEntireLaneDisplayIntact()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var display = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        var projection = new GuestProjection();
        var host = new CampaignLink(sim);
        var first = host.Capture("Map", true, 0);
        projection.Apply(display, first);
        var state = display.State;
        var group = state.TaskForces.First(t => state.IsPlayerSide(t.SideId));
        string name = group.Name;
        var lanes = display.Lanes;
        var network = lanes.Network;
        var segments = state.SeaLanes.Segments.ToArray();
        var revision = lanes.Revision;
        Assert.True(segments.Length > 1 && network.Lanes.Count > 0, "real network");
        void Reject(Action<MapLayers> damage)
        {
            var next = host.Capture("Map", true, 0);
            next.Points += 17;
            next.Find(group.Id).Name = "Replacement";
            var layers = GuestProjection.Unpack<MapLayers>(next.Layers);
            damage(layers);
            next.Layers = GuestProjection.Pack(layers);
            next.LayerHash = MapLayers.Hash(next.Layers);
            bool failed = false;
            try { projection.Apply(display, next); }
            catch (InvalidDataException) { failed = true; }
            Assert.True(failed && projection.AppliedRevision == first.Revision && state.PointsOf(first.Side) == first.Points &&
                group.Name == name && ReferenceEquals(group, state.TaskForces.Single(t => t.Id == group.Id)) &&
                lanes.Network == network && lanes.Revision == revision && state.SeaLanes.Segments.SequenceEqual(segments),
                "no partial group, points, network, segment or revision changes");
        }
        Reject(l => l.Routes[0].From = "missing-port");
        Reject(l => l.Segments.RemoveAt(0));
        Reject(l => l.Segments.Last().Id = l.Segments[0].Id);
        Reject(l => l.Segments.Last().Id = "unknown-segment");
        Reject(l => l.Crosses.Add(new MapLayers.Sinking { Ticks = -1 }));
        Reject(l => l.Crosses.Add(new MapLayers.Sinking { Lat = 91 }));
        var fresh = host.Capture("Map", true, 0);
        Assert.True(fresh.LayerHash == first.LayerHash, "identical authoritative layer");
        projection.Apply(display, fresh);
        Assert.True(projection.AppliedRevision == fresh.Revision && state.SeaLanes.Segments.Select(x => x.Id)
            .SequenceEqual(sim.State.SeaLanes.Segments.Select(x => x.Id)) && state.TaskForces.Contains(group),
            "same-hash recovery with stable UI reference");
    }

    public static void FreshNetworkDeadlineWhileDisplayIsLoading()
    {
        long now = 0;
        var client = new MapClient(() => now);
        var link = new CampaignLink(TestWorld.NewSim(), () => now);
        var pub = new MapUpdates();
        void Refresh()
        {
            var req = client.RequestRefresh();
            Assert.True(req != null && !client.RecoveryTimedOut, "independent deadline");
            pub.Reset(req.SyncId);
            now += 100;
            Assert.True(client.Apply(pub.Publish(link.Capture("Map", true, 0), now)), "fresh map");
        }
        Refresh();
        now = 13100;
        Refresh();
        Assert.True(!client.RecoveryTimedOut && !client.Waiting, "network is healthy before display");
        for (int i = 0; i < 3; i++)
        {
            client.ProjectionFailed();
            Assert.True(client.Request("pause") == null, "no input on rejected picture");
            Refresh();
        }
        client.ProjectionFailed();
        Assert.True(client.RecoveryTimedOut, "repeated projection failures are bounded separately");
        client.Disconnect();
        Assert.True(!client.RecoveryTimedOut && client.Frozen, "disconnect clears deadlines");
    }

    public static void DockedRenamesUseTheSameGuardsAsAtSea()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var s = sim.State;
        var group = s.TaskForces.First(g => MapOrders.Docked(sim, g) && g.Convoy == null);
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        guest.Receive(host.Capture("Map", true, 0), true);
        MapRequest Rename(string text)
        {
            var request = guest.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = "rename", Id = group.Id, Text = text,
                Expected = DecisionGuard.Stamp(group.Name) });
            return request;
        }
        Assert.True(s.Mover(group.Id) == null && host.Handle(Rename("Port group"), "Map").Error == null &&
            group.Name == "Port group", "rename while docked without making a navigable mover");
        var stale = Rename("Stale");
        group.Name = "Host edit";
        Assert.True(host.Handle(stale, "Map").Error == DecisionGuard.Conflict && group.Name == "Host edit", "host rename wins");
        var port = group.PortId;
        group.PortId = null;
        var docking = Rename("Arrived");
        group.PortId = port;
        Assert.True(host.Handle(docking, "Map").Error == null && group.Name == "Arrived", "docking during debounce");
        var denied = Rename("No authority");
        group.SideId = "other";
        Assert.True(host.Handle(denied, "Map").Error != null && group.Name == "Arrived", "changed side");
        group.SideId = s.PlayerSideId;
        var removed = Rename("Disbanded");
        s.TaskForces.Remove(group);
        Assert.True(host.Handle(removed, "Map").Error != null, "removed group");
    }
}
