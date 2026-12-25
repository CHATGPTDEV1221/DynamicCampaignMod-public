using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSaveSelectionTests
{
    public static void HostLoadsSoloOrSharedStateAndGuestCommandsItFromTheFirstPicture()
    {
        foreach (bool shared in new[] { false, true })
        {
            var (sim, group) = MultiplayerSyncTests.AtSea();
            if (shared) GuestProjection.UseDirectCommand(sim);
            var state = sim.State;
            state.Points[state.PlayerSideId] = 1379;
            var header = new CampaignSave.Header
            {
                CampaignId = state.Definition.Id, Name = "Chosen campaign", SavedAt = DateTime.Now,
                CampaignTime = state.Now, PlayerSideId = state.PlayerSideId
            };
            string save = CampaignSave.Write(state, header);
            var restored = CampaignSave.Read(save, state.Definition, out var embedded, out string error);
            Assert.True(restored != null && SharedRecovery.SameHeader(header, embedded), error);
            var host = new CampaignSim(restored, TestWorld.Nav, sim.Catalog);
            Assert.True(!host.State.Command.HumanOnly, "shared mode is a session choice");
            SharedRecovery.RestoreHost(host);
            var link = new CampaignLink(host);
            var client = new MapClient();
            var guest = TestWorld.NewSim(c => c.fogOfWar = true);
            GuestProjection.UseDirectCommand(guest);
            var updates = new MapUpdates();
            var projection = new GuestProjection();
            void Sync()
            {
                var message = updates.Publish(link.Capture("Map", true, 0));
                Assert.True(client.Apply(MultiplayerLagTests.Transfer(message, true, out _)), "valid picture");
                projection.Apply(guest, client.Frame);
                client.Displayed(client.Frame);
            }
            Sync();
            Assert.True(host.State.Command.HumanOnly && guest.State.Now == state.Now &&
                guest.State.PointsOf(state.PlayerSideId) == 1379 && client.Frame.Find(group.Id)?.Controllable == true,
                "the guest joins the selected game without reading the host save");
            var target = GeoPoint.Offset(group.Position, 90, 40);
            var order = client.Request("course", target.Lat, target.Lon, unitId: group.Id);
            Assert.True(link.Handle(order, "Map").Error == null, "guest can give a shared order");
            Sync();
            var point = client.Frame.Find(group.Id).Route.Last(p => p.Waypoint);
            Assert.True(GeoPoint.DistanceNm(target, new GeoPoint(point.Lat, point.Lon)) < 1, "order replicated");
            Assert.True(group.Route.Count == 0 && state.Command.HumanOnly == shared, "original campaign unaffected");
        }
    }

    public static void MissingReplacedAndIncompatibleSlotsCannotSubstituteForTheSelection()
    {
        var definition = TestWorld.Campaign;
        SaveEntry Entry(string slot) => new SaveEntry
        {
            Folder = "campaign", Slot = slot, Header = new CampaignSave.Header
            {
                CampaignId = definition.Id, Name = "Chosen", SavedAt = definition.start
            }
        };
        var chosen = Entry("older");
        var current = Entry("older");
        Assert.True(SharedRecovery.CanHost(definition, chosen) && SharedRecovery.SameSave(chosen, current), "exact slot");
        Assert.True(!SharedRecovery.SameSave(chosen, null) && !SharedRecovery.SameSave(chosen, Entry("latest")), "no fallback");
        current.Header.SavedAt = current.Header.SavedAt.AddSeconds(1);
        Assert.True(!SharedRecovery.SameSave(chosen, current), "slot replaced");
        current = Entry("older");
        current.RecoveryDigest = "changed";
        Assert.True(!SharedRecovery.SameSave(chosen, current), "recovery changed");
        current.Header.Career = true;
        Assert.True(!SharedRecovery.CanHost(definition, current), "no career conversion");
        current.Header.Career = false;
        current.Header.CampaignId = "different";
        Assert.True(!SharedRecovery.CanHost(definition, current) && !SharedRecovery.CanHost(definition, Entry(SaveSlots.AiTestSlot)),
            "wrong campaign and test battle saves are excluded");
    }
}
