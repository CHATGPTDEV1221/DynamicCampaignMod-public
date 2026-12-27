using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSerializationTests
{
    private static string Fresh(object value)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        MapTransport.Serializer().Serialize(writer, value);
        return writer.ToString();
    }

    private sealed class Nested
    {
        public string Inner => GuestProjection.Pack(new { Number = 42 });
    }

    private sealed class Broken
    {
        public int Value => throw new InvalidOperationException();
    }

    public static void NestedConcurrentAndFailedWritesLeaveIndependentBuffers()
    {
        var nested = new Nested();
        string expected = Fresh(nested);
        Parallel.For(0, 32, i =>
        {
            string value = new string((char)('a' + i % 20), i == 0 ? 160000 : 4096);
            Assert.True(GuestProjection.Pack(value) == Fresh(value), "writer isolation");
            Assert.True(GuestProjection.Pack(nested) == expected, "nested write");
        });
        bool failed = false;
        try { GuestProjection.Pack(new Broken()); }
        catch (Newtonsoft.Json.JsonSerializationException) { failed = true; }
        Assert.True(failed && GuestProjection.Pack(nested) == expected, "failed partial write");
    }

    public static void PausedHullChangesAlwaysMatchFreshUnitDetails()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        GuestProjection.UseDirectCommand(sim);
        group.Mission = null;
        var link = new CampaignLink(sim);
        var ship = group.Ships.First();
        MapUnit Check()
        {
            var unit = link.Capture("Map", true, 0).Find(group.Id);
            Assert.True(unit.Detail == GuestProjection.Describe(group), "stale detail after paused edit");
            return unit;
        }
        var initial = Check();
        ship.Fuel = 0.37;
        var fuel = Check();
        Assert.True(ReferenceEquals(initial.Detail, fuel.Detail) && fuel.Hulls[0].Fuel == ship.Fuel,
            "fuel is separate from the reused roster");
        ship.Ammo["round"] = 3;
        Check();
        ship.Ammo["round"]--;
        Check();
        ship.Damage = 0.23;
        Check();
        ship.RefitGeneration++;
        Check();
        ship.RefitFit = new ShipFit();
        ship.RefitFit.Pools["store"] = new Dictionary<string, int> { ["round"] = 1 };
        Check();
        ship.RefitFit.Pools["store"]["round"]++;
        Check();
        ship.Wing = new CarrierWing();
        ship.Wing.Aircraft["air"] = 1;
        ship.Launches.Add(new DeckLaunch { At = sim.State.Now, Count = 1 });
        Check();
        ship.Wing.Aircraft["air"]++;
        Check();
        ship.Launches.Last().Count++;
        Check();
        ship.Cargo = new BaseStock { ShipFuelT = 1 };
        Check();
        ship.Cargo.ShipFuelT++;
        Check();
        group.Stations[ship.Id] = new Station { Right = 3 };
        Check();
        group.Stations[ship.Id] = new Station { Right = 4 };
        Check();
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = ship.UnitIni });
        Check();
        group.Ships.Reverse();
        Check();
        group.Mission = new GroupMission { Kind = MissionKind.Hunt, TargetId = 812345 };
        var mission = Check();
        Assert.True(GuestProjection.Unpack<GuestProjection.Detail>(mission.Detail).Mission.TargetId == 0, "private target");
        group.Mission = null;
        var before = Check();
        link.Refresh(new MapUpdates(), 1);
        Assert.True(!ReferenceEquals(before.Detail, Check().Detail), "repair discards cached details");
    }

    public static void RepeatedStringsKeepTheFullDigestAndRejectTampering()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        GuestProjection.UseDirectCommand(sim);
        var squadron = sim.State.Squadrons.First(s => sim.State.IsPlayerSide(s.SideId));
        var link = new CampaignLink(sim);
        var maps = new MapUpdates();
        var client = new MapClient(() => 0);
        string escaped = new string('a', 500) + "\"\\\r\n\t\b\u0001\u0085\u2028\u2029 \u2603 \U0001F6A2";
        group.Name = escaped;
        group.Ships[0].Name = escaped;
        string station = null;
        for (int i = 0; i < 8; i++)
        {
            if (i == 3) squadron.Name = escaped;
            if (i == 4) group.Name = escaped.Replace('a', 'b');
            if (i == 5) link.Refresh(maps, client.RequestRefresh().SyncId);
            var frame = link.Capture("Map", true, 0);
            if (i == 1) Assert.True(ReferenceEquals(station, frame.Air.Station), "unchanged station");
            if (i == 3) Assert.True(station != frame.Air.Station, "airfield edit");
            station = frame.Air.Station;
            var packet = maps.Publish(frame, i * 2000);
            if (i == 3) Assert.True(packet.Previous == 0, "periodic full snapshot");
            Assert.True(packet.Digest == MapUpdates.Digest(frame), "digest matches uncached writer");
            var copy = GuestProjection.Unpack<MapMessage>(Fresh(packet));
            Assert.True(client.Apply(copy) && Fresh(client.Frame) == Fresh(frame), "exact reconstructed picture");
            client.Displayed(client.Frame);
        }
        var last = client.Frame;
        var changed = maps.Publish(link.Capture("Map", true, 0), 800);
        changed.Frame.Points++;
        Assert.True(!client.Apply(changed) && client.Frame == last, "no stale digest acceptance");
    }
}
