using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;

internal static class MultiplayerMarkerTests
{
    private static CampaignSim World(bool fog = true)
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", change: d => d.fogOfWar = fog, newRules: true);
        GuestProjection.UseDirectCommand(sim);
        return sim;
    }

    public static void SparseAndFullLayersConvergeAcrossCampaigns()
    {
        foreach (var campaign in new[] { "east_asia_1985", "pacific_1985_red_tide",
            "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            var host = GameMasterWorlds.Start(campaign, newRules: true);
            GuestProjection.UseDirectCommand(host);
            var link = new CampaignLink(host);
            var updates = new MapUpdates();
            var client = new MapClient();
            var units = host.State.Fronts.Divisions.Where(d => d.SideId == host.State.PlayerSideId).ToList();
            MapMessage Send(long elapsed, bool sparse, string phase = "Map")
            {
                var view = link.Capture(phase, false, 1200);
                var packet = Transfer(updates.Publish(view, elapsed));
                Assert.True(sparse ? packet.MarkerChanges != null && packet.Fronts == null :
                    packet.Fronts != null && packet.MarkerChanges == null, "layer choice at " + elapsed);
                Assert.True(client.Apply(packet) && client.Frame.Fronts == view.Fronts &&
                    MapUpdates.Digest(client.Frame) == MapUpdates.Digest(view), "exact reconstruction");
                return packet;
            }

            Send(0, false);
            units[0].Strength -= 1;
            units[1].Organisation -= 1;
            var few = Send(100, true);
            Assert.True(few.MarkerChanges.Edits.Count == 2, "two changed markers");
            foreach (var d in units) d.Strength -= 1;
            Send(200, false);
            units[0].Organisation -= 1;
            Assert.True(Send(5000, false).Previous == 0, "scheduled snapshot");
            units[0].Strength -= 1;
            Assert.True(Send(5100, false, "Hold").Previous == 0, "phase barrier");
        }
    }

    private static MapMessage Transfer(MapMessage packet) =>
        MultiplayerLagTests.Transfer(packet, true, out _);

    public static void ReorderedDivisionsAndBorderChangesRequireACompleteLayer()
    {
        var host = World(false);
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var state = host.State;
        var units = state.Fronts.Divisions;
        var client = new MapClient();
        MapMessage Step(int ms)
        {
            var picture = link.Capture("Map", true, 0);
            var packet = Transfer(updates.Publish(picture, ms));
            Assert.True(client.Apply(packet) && client.Frame.Fronts == picture.Fronts, "identical ordered layer");
            return packet;
        }
        Step(0);
        var enemy = units.First(d => d.SideId != state.PlayerSideId);
        enemy.Strength -= 1;
        var exposed = Step(100).MarkerChanges.Edits.Single().Value;
        Assert.True(exposed.Id == enemy.Id && exposed.Attack == null, "no enemy plan with fog off");
        (units[0], units[1]) = (units[1], units[0]);
        Assert.True(Step(200).Fronts != null, "same count with different identities");
        var cell = host.Fronts.Map.Cells.First(c => host.Fronts.StartOwnerOf(c) == "blue" &&
            !state.Fronts.Owners.ContainsKey(c.Id));
        host.Fronts.SetOwner(cell, "red");
        enemy.Strength -= 1;
        Assert.True(Step(300).Fronts != null, "owner and marker changed");
    }

    public static void DamagedDeltaDoesNotChangeTheParentAndRecoveryRepairsTheDisplay()
    {
        var host = World();
        var display = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient(() => 0);
        var projection = new GuestProjection();
        MapMessage Send(int ms) => Transfer(updates.Publish(link.Capture("Map", true, 0), ms));
        Assert.True(client.Apply(Send(0)), "initial picture");
        var parent = client.Frame;
        projection.Apply(display, parent);
        var d = host.State.Fronts.Divisions.First(u => u.SideId == host.State.PlayerSideId);
        double prior = d.Strength;
        d.Strength -= 1;
        var packet = Send(100);
        var patch = packet.MarkerChanges;
        var edit = patch.Edits.Single();
        void Reject() => Assert.True(MapUpdates.Rebuild(packet, parent) == null, "invalid marker delta rejected");
        string basis = patch.Parent;
        patch.Parent = "wrong";
        Reject();
        patch.Parent = basis;
        string id = edit.Value.Id;
        edit.Value.Id = null;
        Reject();
        edit.Value.Id = id;
        patch.Edits.Add(edit);
        Reject();
        patch.Edits.RemoveAt(1);
        var wrongSide = edit.Value.Side;
        edit.Value.Side = "other";
        Reject();
        edit.Value.Side = wrongSide;
        var gap = packet.Previous;
        packet.Previous = 0;
        Assert.True(!packet.Allowed(false), "no sparse snapshot");
        Reject();
        packet.Previous = gap;
        int index = edit.Index;
        edit.Index = int.MaxValue;
        Reject();
        edit.Index = index;
        packet.Fronts = updates.Latest.Fronts;
        Assert.True(!packet.Allowed(false), "ambiguous payload");
        Reject();
        packet.Fronts = null;
        string digest = packet.Digest;
        packet.Digest = "wrong";
        Reject();
        packet.Digest = digest;
        edit.Value.Strength += 10;
        Assert.True(!client.Apply(packet) && client.Frozen && !client.InputReady, "corrupt reconstruction freezes input");
        Assert.True(client.Frame == parent && projection.AppliedRevision == parent.Revision &&
            display.GuestCounters.Single(c => c.Division.Id == id).Division.Strength == prior &&
            MapLayers.Land.Read(parent).Markers[index].Strength == prior, "previous display and parent intact");
        var refresh = client.RequestRefresh();
        link.Refresh(updates, refresh.SyncId);
        var full = Send(200);
        Assert.True(full.Previous == 0 && full.Fronts != null && full.MarkerChanges == null && client.Apply(full) &&
            !client.InputReady, "complete recovery picture before input");
        projection.Apply(display, client.Frame);
        client.Displayed(client.Frame);
        Assert.True(client.InputReady && display.GuestCounters.Single(c => c.Division.Id == id).Division.Strength ==
            d.Strength, "repaired from host");
    }

    public static void FogChangesReplaceAnonymousContactsAndHideLostSight()
    {
        var host = World();
        var display = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient();
        var projection = new GuestProjection();
        var state = host.State;
        var side = state.PlayerSideId;
        var sight = FrontFog.Sight(host.Fronts, side, host.Detection.RecceOf(side));
        var hidden = host.Fronts.Map.Cells.First(c => sight[c.Index] == FrontFog.None);
        var seen = host.Fronts.Map.Cells.First(c => sight[c.Index] == FrontFog.Own);
        var enemy = state.Fronts.Divisions.First(d => d.SideId != side);
        int Send(int ms)
        {
            var packet = Transfer(updates.Publish(link.Capture("Map", true, 0), ms));
            Assert.True(packet.Fronts != null && packet.MarkerChanges == null && client.Apply(packet), "visibility fallback");
            projection.Apply(display, client.Frame);
            var land = MapLayers.Land.Read(client.Frame);
            Assert.True(land.Markers.Where(m => m.Side != side).All(m => m.Id == null && m.Name == null &&
                m.Nation == null && m.Attack == null && m.Strength == 0 && m.Organisation == 0), "only public contacts");
            return display.GuestCounters.Count;
        }
        enemy.CellId = hidden.Id;
        int initial = Send(0);
        enemy.CellId = seen.Id;
        Assert.True(Send(100) == initial + 1, "contact appears");
        enemy.CellId = hidden.Id;
        Assert.True(Send(200) == initial, "contact disappears");
        var ours = state.Fronts.Divisions.First(d => d.SideId == side);
        ours.Strength -= 1;
        var sparse = Transfer(updates.Publish(link.Capture("Map", true, 0), 300));
        Assert.True(sparse.MarkerChanges.Edits.Single().Value.Id == ours.Id && client.Apply(sparse), "no enemy marker in patch");
    }

    public static void SameHourAttacksAppearAndDisappearOnTheGuest()
    {
        var host = World();
        var guest = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = new MapClient(() => 0);
        var projection = new GuestProjection();
        var state = host.State;
        foreach (var unit in state.Fronts.Divisions) unit.Attacking = null;
        var attacker = state.Fronts.Divisions.First(d => d.SideId == state.PlayerSideId);
        var hour = state.Fronts.SteppedThrough;
        int revision = 0;
        void Check(int ms, int expected, bool changed)
        {
            var packet = Transfer(updates.Publish(link.Capture("Map", true, 0), ms));
            Assert.True(seat.Apply(packet), "valid attack picture");
            projection.Apply(guest, seat.Frame);
            Assert.True(guest.State.Fronts.SteppedThrough == hour &&
                FrontLines.Attacks(guest.Fronts, guest.State.Fronts).Count == expected &&
                (guest.GuestCounterRevision != revision) == changed, "attack redraw signal at " + ms);
            revision = guest.GuestCounterRevision;
        }

        Check(0, 0, true);
        attacker.Attacking = host.Fronts.Map.Cells.First(c => c.Id != attacker.CellId).Id;
        Check(100, 1, true);
        Check(200, 1, false);
        host.Fronts.Beaten(attacker, 1, "test");
        Check(300, 0, true);
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Check(400, 0, true);
    }

    public static void OnlyUnchangedVerifiedMarkersAreReused()
    {
        var host = World();
        var guest = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = new MapClient(() => 0);
        var projection = new GuestProjection();
        void Apply(int ms)
        {
            Assert.True(seat.Apply(Transfer(updates.Publish(link.Capture("Map", true, 0), ms))), "valid markers");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }
        Apply(0);
        var units = guest.GuestCounters.Where(c => c.Ours).Take(3).ToArray();
        var changed = units[0].Division;
        var divergent = units[1].Division;
        var stable = units[2].Division;
        var saved = MapLayers.Land.Read(seat.Frame);
        double old = changed.Strength;
        host.State.Fronts.Division(changed.Id).Strength -= 1;
        divergent.Strength = -1;
        Apply(100);
        var now = guest.State.Fronts;
        Assert.True(now.Division(changed.Id).Strength == old - 1 && changed.Strength == old &&
            saved.Markers.Single(m => m.Id == changed.Id).Strength == old, "previous objects and parent are immutable");
        Assert.True(now.Division(divergent.Id).Strength == host.State.Fronts.Division(divergent.Id).Strength &&
            now.Division(divergent.Id) != divergent, "locally changed slot repaired");
        Assert.True(now.Division(stable.Id) == stable && guest.GuestCounters.Contains(units[2]), "unchanged slot retained");
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Apply(200);
        Assert.True(now.Division(stable.Id) != stable && !guest.GuestCounters.Contains(units[2]), "full repair replaces all slots");
    }

    public static void MissingDeltaAndDepartedFormationCannotLeaveGhosts()
    {
        var host = World();
        var display = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient(() => 0);
        var projection = new GuestProjection();
        MapMessage Send(int ms) => Transfer(updates.Publish(link.Capture("Map", true, 0), ms));
        Assert.True(client.Apply(Send(0)), "connected");
        projection.Apply(display, client.Frame);
        var unit = host.State.Fronts.Divisions.First(u => u.SideId == host.State.PlayerSideId);
        unit.Strength -= 1;
        var lost = Send(100);
        unit.Strength -= 1;
        Assert.True(!client.Apply(Send(200)) && client.Frozen, "gap refused");
        var request = client.RequestRefresh();
        Assert.True(!client.Apply(lost), "late picture cannot satisfy refresh");
        link.Refresh(updates, request.SyncId);
        Assert.True(client.Apply(Send(300)), "requested snapshot");
        projection.Apply(display, client.Frame);
        client.Displayed(client.Frame);
        host.Fronts.Beaten(unit, 1, "test");
        var removed = Send(400);
        Assert.True(removed.Fronts != null && removed.MarkerChanges == null && client.Apply(removed), "membership fallback");
        projection.Apply(display, client.Frame);
        Assert.True(!display.GuestCounters.Any(c => c.Division.Id == unit.Id), "gone from the guest map");
    }
}
