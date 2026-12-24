using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRecovery19Tests
{
    public static void InterruptedBattleCanBeFoundAfterTeardownAndOnlyTheVerifiedGenerationMatches()
    {
        string folder = Path.Combine(Path.GetTempPath(), "dcm-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var sim = TestWorld.NewSim();
            GuestProjection.UseDirectCommand(sim);
            var state = sim.State;
            var encounter = state.PendingEngagement = new Engagement
            {
                Id = state.NextId(), At = state.Now, PlayerSideId = state.PlayerSideId, EnemySideId = "red"
            };
            var header = new CampaignSave.Header
            {
                CampaignId = state.Definition.Id, CampaignTime = state.Now, PlayerSideId = state.PlayerSideId,
                Name = "Before battle", Autosave = true, Note = "battle", SavedAt = DateTime.Now
            };
            var entry = new SaveEntry { Folder = folder, Slot = "before", Header = header };
            string saved = CampaignSave.Write(state, header);
            string path = Path.Combine(folder, entry.Slot + SaveFolder.StateSuffix);
            File.WriteAllText(path, saved);
            sim.Recovery.Remember(entry, saved, encounter);
            Assert.True(!SharedCheckpoint.Protected(folder, entry.Slot), "planning alone does not pin a battle");
            bool refused = false;
            try { sim.Recovery.Protect((_, __) => throw new IOException()); }
            catch (IOException) { refused = true; }
            Assert.True(refused && !SharedCheckpoint.Protected(folder, entry.Slot), "stop on failed protection");
            sim.Recovery.Protect(File.WriteAllText);
            sim.Recovery.Settled(false);
            File.WriteAllText(Path.Combine(folder, "other" + SaveFolder.StateSuffix), saved);
            var listed = SaveFolder.List(folder, File.WriteAllText, _ => { });
            var found = listed.Single(e => e.RecoveryDigest != null);
            Assert.True(found.Slot == entry.Slot && SharedCheckpoint.Matches(found, File.ReadAllText(path)) &&
                !SharedCheckpoint.Matches(found, saved + " ") && !SharedCheckpoint.Protected(folder, "other"),
                "failed settlement survives a fresh listing and cannot be redirected");
            var restored = CampaignSave.Read(saved, state.Definition, out _, out string error);
            Assert.True(restored?.PendingEngagement?.Id == encounter.Id, error);
            File.WriteAllText(Path.Combine(folder, "before.recovery"), "changed");
            SharedCheckpoint.Release(found);
            Assert.True(!SharedCheckpoint.Matches(found, saved) && SharedCheckpoint.Protected(folder, entry.Slot),
                "stale approval cannot release a different generation");
            File.WriteAllText(Path.Combine(folder, "before.recovery"), found.RecoveryDigest);
            SharedCheckpoint.Release(found);
            Assert.True(!SharedCheckpoint.Protected(folder, entry.Slot) && File.ReadAllText(path) == saved,
                "release keeps the save intact");
        }
        finally { Directory.Delete(folder, true); }
    }

    public static void ProtectUntilThePostBattleSaveHasBeenVerified()
    {
        var sim = TestWorld.NewSim();
        var encounter = new Engagement { Id = 7 };
        var slot = new SaveEntry { Slot = "before" };
        sim.Recovery.Remember(slot, "before", encounter);
        sim.Recovery.Settled(true);
        Assert.True(sim.Recovery.Checkpoint == slot && sim.Recovery.AwaitingSave &&
            sim.Recovery.SaveRefusal(false) != null && sim.Recovery.Matches("before"), "retry keeps the same checkpoint");
        sim.Recovery.Saved();
        Assert.True(sim.Recovery.Checkpoint == null && !sim.Recovery.Matches("before"), "verified save ends recovery");
    }

    public static void FriendlyPlatesFollowOrdersSupplyAndCutOffTimeWithoutSharingEnemyOrders()
    {
        foreach (bool fog in new[] { true, false })
        {
            var host = GameMasterWorlds.Start("east_asia_1985", newRules: true);
            var guest = GameMasterWorlds.Start("east_asia_1985", newRules: true);
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            var state = host.State;
            state.Definition.fogOfWar = guest.State.Definition.fogOfWar = fog;
            var unit = FrontCounters.Visible(state, host.Fronts, state.PlayerSideId, null)
                .First(u => u.Ours && host.Corps.PostureOf(u.Division) != CorpsPosture.CutOff);
            var d = unit.Division;
            d.Attacking = d.ExploitTo = d.MarchTo = d.MovingTo = null;
            var to = host.Fronts.Map.Cells.First(c => c.Id != d.CellId);
            var link = new CampaignLink(host);
            var updates = new MapUpdates();
            var seat = new MapClient(() => 0);
            var projection = new GuestProjection();
            int at = 0;
            void Check()
            {
                var message = updates.Publish(link.Capture("Map", true, 0), at);
                at += 100;
                Assert.True(seat.Apply(MultiplayerLagTests.Transfer(message, true, out _)), "verified update");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
                var markers = MapLayers.Land.Read(seat.Frame).Markers;
                Assert.True(markers.Where(m => m.Side != state.PlayerSideId).All(m =>
                    m.Friendly == null && m.Attack == null && !m.UnderAttack), "no enemy orders or logistics");
                var copy = guest.GuestCounters.Single(u => u.Division.Id == d.Id);
                var a = new[] { unit };
                var b = new[] { copy };
                Assert.True(host.Corps.PlateStates(a).Equals(guest.Corps.PlateStates(b)) &&
                    host.Corps.PlateFigures(a).Equals(guest.Corps.PlateFigures(b)) &&
                    host.Corps.PostureOf(d) == guest.Corps.PostureOf(copy.Division) &&
                    copy.Division.Presented.Value.Equals(host.Corps.StatusOf(d)), "same friendly figures and posture");
                Assert.True(copy.Division.MovingTo == null && copy.Division.MarchTo == null &&
                    copy.Division.ExploitTo == null, "no guest orders invented");
            }
            Check();
            d.MovingTo = to.Id;
            Check();
            d.MovingTo = null;
            d.MarchTo = to.Id;
            Check();
            d.MarchTo = null;
            d.ExploitTo = to.Id;
            Check();
            d.ExploitTo = null;
            d.Organisation = 0;
            Check();
            state.Fronts.Corps.CutOffSince[d.Id] = state.Now.AddHours(-7);
            Check();
            guest.State.Fronts.Corps.CutOffSince.Clear();
            link.Refresh(updates, seat.RequestRefresh().SyncId);
            Check();
            Assert.True(guest.State.Fronts.Corps.CutOffSince[d.Id] == state.Now.AddHours(-7), "repair restores duration");
            state.Fronts.Corps.CutOffSince.Remove(d.Id);
            Check();
            Assert.True(!guest.State.Fronts.Corps.CutOffSince.ContainsKey(d.Id), "relief clears duration");
            var enemy = state.Fronts.Divisions.First(x => x.SideId != state.PlayerSideId);
            host.Fronts.SetOwner(host.Fronts.Map.Cell(d.CellId), enemy.SideId);
            Check();
            var stranded = guest.GuestCounters.Single(u => u.Division.Id == d.Id);
            Assert.True(guest.Corps.PlateStates(new[] { stranded }).LowSupply == 1, "isolated division has a supply warning");
            var marker = MapLayers.Land.Read(seat.Frame).Markers.Single(m => m.Id == d.Id).Copy();
            marker.Side = enemy.SideId;
            var invalid = new MapLayers.Land();
            invalid.Markers.Add(marker);
            bool rejected = false;
            try { MapValidation.Land(guest, invalid, state.Now.Ticks); }
            catch (InvalidDataException) { rejected = true; }
            Assert.True(rejected, "reject friendly assessments on an enemy marker");
        }
    }

    public static void InvalidFormationReportsCannotReachTheMap()
    {
        var status = new FormationStatus { Supply = 70, Organisation = 99, Posture = CorpsPosture.CutOff, CutSince = 11 };
        Assert.True(status.Valid(11) && !status.Valid(10), "no future cut-off time");
        status.Supply = double.NaN;
        Assert.True(!status.Valid(11), "finite supply");
        status.Supply = 100;
        status.Direction = 1;
        Assert.True(!status.Valid(11), "only an attack has a direction");
        status.CutSince = null;
        status.Posture = CorpsPosture.Attacking;
        status.Direction = -2;
        Assert.True(!status.Valid(11), "only east or west");
    }
}
