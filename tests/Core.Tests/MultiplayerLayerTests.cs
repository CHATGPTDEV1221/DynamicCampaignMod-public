using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerLayerTests
{
    public static void CampaignMarkersAndLanesFollowTheHostWithoutRevealingHiddenDivisions()
    {
        var host = GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        var display = GameMasterWorlds.Start("east_asia_1985", "blue", newRules: true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var state = host.State;
        var link = new CampaignLink(host);
        var client = new MapClient();
        var publisher = new MapUpdates();
        var projection = new GuestProjection();
        int totalBytes = 0;
        MapMessage Update(bool changed)
        {
            var view = link.Capture("Map", true, 0);
            var packet = MultiplayerLagTests.Transfer(publisher.Publish(view), true, out int size);
            totalBytes += size;
            Assert.True((packet.Layers != null || packet.Fronts != null || packet.MarkerChanges != null) == changed && client.Apply(packet), "overlay delivery at " + view.Revision);
            projection.Apply(display, client.Frame);
            return packet;
        }
        Assert.True(host.Fronts.On && state.SeaLanes.Segments.Count > 0, "real fronts and shipping lanes");
        var first = Update(true);
        var visible = FrontCounters.Visible(state, host.Fronts, state.PlayerSideId, host.Detection.RecceOf(state.PlayerSideId));
        Assert.True(visible.Count > 0 && visible.Count == display.GuestCounters.Count &&
            display.GuestCounters.Count(t => t.Ours) == visible.Count(t => t.Ours), "visible counters agree");
        Assert.True(display.GuestCounters.Where(u => !u.Ours && u.Known != CounterKnowledge.Exact)
            .All(u => u.Division.Strength == 0 && u.Division.Nation == null && u.Division.Id.StartsWith("unknown-")),
            "no exact enemy strength or identity");
        var content = GuestProjection.Unpack<MapLayers.Land>(first.Fronts);
        Assert.True(content.Markers.All(m => m.Side == state.PlayerSideId || m.Known == CounterKnowledge.Exact ||
            m.Id == null && m.Name == null && m.Nation == null && m.Attack == null), "no enemy plans in the packet");
        Assert.True(host.Lanes.Network.Lanes.Select(l => l.Key).SequenceEqual(display.Lanes.Network.Lanes.Select(l => l.Key)),
            "native route topology");
        int revision = display.Lanes.Revision;
        Update(false);
        Assert.True(display.Lanes.Revision == revision, "unchanged frame reuses geometry");
        var lane = state.SeaLanes.Segments.First(r => r.SideId == state.PlayerSideId);
        var other = state.SeaLanes.Segments.First(r => r.SideId != state.PlayerSideId);
        other.Causes.Add(new LaneCause { Kind = LaneCauseKind.Submarine, Text = "hidden boat" });
        lane.Quality = 14;
        host.Lanes.RecordSinking(lane.SideId, lane.Mid, state.Now);
        var cell = host.Fronts.Map.Cells.First(c => host.Fronts.StartOwnerOf(c) == "blue" && !state.Fronts.Owners.ContainsKey(c.Id));
        host.Fronts.SetOwner(cell, "red");
        var changed = Update(true);
        Assert.True(!changed.Layers.Contains("hidden boat") && display.Lanes.StateOf(lane.Id).Quality == 14 &&
            display.Lanes.RecentSinkings().Any(t => t.At.Lat == lane.Mid.Lat) &&
            display.State.Fronts.Owners[cell.Id] == "red", "damaged lane, visible sinking and border change");
        host.Fronts.SetOwner(cell, "blue");
        Update(true);
        Assert.True(!display.State.Fronts.Owners.ContainsKey(cell.Id), "reverted border");
        publisher.Reset();
        var broken = publisher.Publish(link.Capture("Map", true, 0));
        broken.Layers += " ";
        Assert.True(!client.Apply(broken) && client.Frozen, "damaged layer refused before display");
        Console.WriteLine($"  MP overlays | {visible.Count} counters | {state.SeaLanes.Segments.Count} lane segments | {totalBytes} bytes in four updates");
    }

    public static void BearingOnlyContactsAndTravelTimesMatchTheDisplayedPicture()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var display = TestWorld.NewSim(c => c.fogOfWar = sim.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(sim);
        var updates = new MapUpdates();
        var guest = new MapClient();
        var projection = new GuestProjection();
        var state = sim.State;
        var intel = state.IntelOf(state.PlayerSideId);
        intel.Contacts.Clear();
        intel.Datums.Clear();
        var secret = new GeoPoint(44, 142);
        var report = new Contact { MoverId = 892991, Name = "Unreported vessel", Position = secret,
            Kind = ContactKind.Surface, DatumOf = DatumKind.Esm, DatumFrom = group.Position,
            DatumBearingDeg = 31, DatumHalfAngleDeg = 18, DatumInnerNm = 0, DatumOuterNm = 120, LastSeen = state.Now };
        intel.Datums.Add(report.MoverId, report);
        state.EmconDefault = EmconMode.Off;
        Assert.True(sim.Missions.Course(group, GeoPoint.Offset(group.Position, 90, 50), false) == null, "course");
        group.WeatherKnots = 8;
        group.AtRealSpeed = true;
        void Sync()
        {
            var message = updates.Publish(link.Capture("Map", true, 0));
            Assert.True(guest.Apply(MultiplayerLagTests.Transfer(message, true, out _)), "map");
            projection.Apply(display, guest.Frame);
        }
        Sync();
        var incompatible = TestWorld.NewSim(c => c.fogOfWar = false);
        GuestProjection.UseDirectCommand(incompatible);
        bool rejected = false;
        try { new GuestProjection().Apply(incompatible, guest.Frame); }
        catch (System.IO.InvalidDataException) { rejected = true; }
        Assert.True(rejected && incompatible.State.IntelOf(state.PlayerSideId).Datums.Count == 0, "different visibility settings refused");
        var track = guest.Frame.Tracks.Single(t => t.Outer > 0);
        Assert.True(track.Lat == group.Position.Lat && track.Lon == group.Position.Lon && track.Lat != secret.Lat &&
            track.Label == null && !track.Key.Contains("892991"), "sensor origin only");
        var bearing = ContactMarkers.Datums(display.State).Single(t => t.DatumBearingDeg == 31);
        Assert.True(bearing.DatumHalfAngleDeg == 18 && bearing.DatumOuterNm == 120, "ESM wedge");
        var label = ContactMarkers.DatumLabel(bearing, bearing.DatumFrom);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(bearing.DatumFrom, label) - 60) < 0.01 &&
            GeoPoint.DistanceNm(label, secret) > 1, "label at the public wedge midpoint instead of the sensor or target");
        report.DatumOf = DatumKind.Radar;
        report.DatumInnerNm = 30;
        report.DatumSensorId = group.Id;
        report.Position = GeoPoint.Offset(report.DatumFrom, report.DatumBearingDeg, 75);
        group.Position = GeoPoint.Offset(group.Position, 10, 5);
        Sync();
        var radar = ContactMarkers.Datums(display.State).Single(t => t.DatumBearingDeg == 31);
        Assert.True(radar.DatumFrom.Equals(group.Position) &&
            Math.Abs(GeoPoint.DistanceNm(group.Position, radar.Position) - 75) < 0.01,
            "moving radar origin retains the displayed range");
        var localLine = IntelBoard.Datums(state).Single(d => d.Kind == DatumKind.Radar);
        var remoteLine = IntelBoard.Datums(display.State).Single(d => d.Kind == DatumKind.Radar);
        Assert.True(localLine.From.Equals(group.Position) && remoteLine.From.Equals(localLine.From) &&
            GeoPoint.DistanceNm(localLine.At, remoteLine.At) < .01 &&
            GeoPoint.DistanceNm(localLine.At, ContactMarkers.DatumLabel(report, group.Position)) < .01,
            "Show uses the visible bearing origin and label on both maps");
        Assert.True(Movement.MapKnots(display.State.Mover(group.Id)) == Movement.MapKnots(group) &&
            display.State.EmconDefault == EmconMode.Off, "host weather and standing order");
        intel.Datums.Clear();
        Sync();
        Assert.True(!ContactMarkers.Datums(display.State).Any(t => t.DatumBearingDeg == 31), "stale bearing removed");
    }
}
