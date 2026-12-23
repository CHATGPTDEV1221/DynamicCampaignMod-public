using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerBriefingTests
{
    public static void MultiplayerPortraitUsesOnlyBuiltInArtwork()
    {
        var host = TestWorld.NewSim(c => { });
        var display = TestWorld.NewSim(c => { });
        GuestProjection.UseDirectCommand(display);
        var book = new CommanderBook();
        book.portraits.Add(new PortraitEntry { file = "standard.png" });
        book.portraits.Add(new PortraitEntry { file = "selected.png" });
        host.State.Definition.commanders = display.State.Definition.commanders = book;
        host.State.Player = new PlayerCharacter { Portrait = "mod:selected.png" };
        var link = new CampaignLink(host);
        var projection = new GuestProjection();
        void Check(string expected)
        {
            var frame = link.Capture("Map", true, 0);
            projection.Apply(display, frame);
            Assert.True(display.State.Player.Portrait == expected, "shared manifest portrait");
        }
        Check("mod:selected.png");
        host.State.Player.Portrait = "mine:private.png";
        Check("mod:standard.png");
        host.State.Player.Portrait = "mod:unknown.png";
        Check("mod:standard.png");
        host.State.Player.Portrait = null;
        Check(null);
    }

    public static void TheSameCampaignIsVisibleWithoutTheOtherSidesPrivateRecords()
    {
        var host = TestWorld.NewSim();
        var guest = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var state = host.State;
        var copy = guest.State;
        string side = state.PlayerSideId;
        string enemy = state.TaskForces.First(t => t.SideId != side).SideId;
        string port = state.Definition.bases.First(b => state.OwnerOf(b.id) == side).id;
        string hidden = state.Definition.bases.First(b => state.OwnerOf(b.id) == enemy).id;
        state.Tell(side, "Supply received", where: new GeoPoint(30, 130));
        state.Tell(enemy, "Secret sailing");
        state.Drawings.Add(new MapDrawing { Kind = "Marker", Lat = 34, Lon = 128 });
        state.Salvos.Add(new Salvo { SideId = enemy, Weapon = "Unknown", BaseId = port, Sighting =
            new Contact { Position = new GeoPoint(32, 131), LastSeen = state.Now, Count = 3 } });
        state.RunwayDamagedUntil[port] = state.Now.AddHours(2);
        state.RunwayDamagedUntil[hidden] = state.Now.AddHours(4);
        state.BuildOrders.Add(new BuildOrder { Id = 700, SideId = side, BaseId = port });
        state.BuildOrders.Add(new BuildOrder { Id = 701, SideId = enemy, BaseId = hidden });
        state.IntelReports.Of(side).Reports.Add(new IntelReport { Id = 620, SideId = side, Text = "Unconfirmed", Wrong = true, MoverId = 7744 });
        state.IntelReports.Of(enemy).Reports.Add(new IntelReport { Id = 621, SideId = enemy, Text = "Private intelligence" });
        state.WarWill.Changes.Add(new WarWillChange { SideId = enemy, Cause = "Hidden cause", Known = false });
        var report = new BattleReport { PlayerSideId = side, EngagementId = 901, Fog = true, Where = "At sea" };
        report.Sides.Add(side, new SideResult { SideId = side, Victory = true });
        report.Sides.Add(enemy, new SideResult { SideId = enemy, Present = { "Hidden unit" } });
        state.Reports.Add(report);
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = new MapClient();
        var projection = new GuestProjection();
        MapMessage Receive()
        {
            var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
            Assert.True(seat.Apply(packet), "board digest");
            projection.Apply(guest, seat.Frame);
            return packet;
        }
        Receive();
        Assert.True(copy.Drawings.Single().Lon == 128, "shared map annotation");
        if (state.Definition.fogOfWar)
            Assert.True(copy.Salvos.Single().Weapon == null && copy.Salvos.Single().BaseId == null &&
                copy.Salvos.Single().Position.Lat == 32, "visible salvo without its target or true position");
        Assert.True(copy.Feed.Last().Text == "Supply received" && copy.Feed.Last().Where?.Lon == 130 &&
            copy.Messages.All(m => m.SideId == side), "only messages for this side, including the map location");
        Assert.True(copy.RunwayDamagedUntil[port] == state.RunwayDamagedUntil[port] && !copy.RunwayDamagedUntil.ContainsKey(hidden) &&
            copy.BuildOrders.Any(o => o.Id == 700) && copy.BuildOrders.All(o => o.SideId == side), "friendly facilities and orders");
        var intel = copy.IntelReports.Of(side).Reports.Single(r => r.Id == 620);
        Assert.True(intel.Text == "Unconfirmed" && !intel.Wrong && intel.MoverId == 0 &&
            copy.WarWill.Changes.Last().Cause != "Hidden cause", "do not disclose ground truth");
        var after = copy.Reports.Single(r => r.EngagementId == 901);
        Assert.True(after.Player.Victory && !after.Enemy.Present.Any(), "debrief without hidden roster");
        Assert.True(copy.Command.HumanOnly && copy.Command.Nodes.Count == state.Command.Nodes.Count, "command tree");
        var node = state.Command.Nodes.First();
        var cached = copy.Command.Node(node.Id);
        Assert.True(Receive().Frame.Panels.All(p => p == null), "unchanged panels omitted");
        state.RunwayDamagedUntil.Remove(port);
        state.Drawings.Clear();
        state.BuildOrders.RemoveAll(o => o.Id == 700);
        state.Tell(side, "Runway open");
        node.EscortCap += 1;
        Receive();
        Assert.True(copy.Command.Node(node.Id) != cached && copy.Command.Node(node.Id).EscortCap == node.EscortCap,
            "the same post resolves to the current roster after a command decision");
        Assert.True(copy.Feed.Last().Text == "Runway open" && copy.Drawings.Count == 0 && !copy.RunwayDamagedUntil.ContainsKey(port) &&
            copy.BuildOrders.All(o => o.Id != 700), "changes while paused");
    }
}
