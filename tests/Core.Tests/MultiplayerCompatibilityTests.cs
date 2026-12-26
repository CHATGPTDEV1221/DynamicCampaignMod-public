using System;
using System.IO;
using System.Threading;
using DynamicCampaignMod.Core.Multiplayer;

internal static class MultiplayerCompatibilityTests
{
    public static void CampaignHandshakeIdentifiesTheIncompatibleComponentBeforeSendingTheMap()
    {
        var game = Guid.NewGuid();
        var keel = Guid.NewGuid();
        var tactical = Guid.NewGuid();
        string source = new string('A', 64);
        string version = MapCompatibility.Version(source, game, keel, tactical);
        void Refuse(string other, string component)
        {
            using var host = MapConnection.Host("127.0.0.1", 0, version, () => "map");
            Assert.True(SpinWait.SpinUntil(() => host.Code != null, 5000), "host invitation");
            bool receivedContent = false;
            using var guest = MapConnection.Join("127.0.0.1", host.Port, host.Code, other,
                _ => receivedContent = true);
            Assert.True(SpinWait.SpinUntil(() => host.Error != null && guest.Error != null, 10000),
                "both peers reject " + component);
            Assert.True(!receivedContent && !host.Connected && !guest.Connected && !guest.TryRead(out _) &&
                host.Error.Contains(component) && guest.Error.Contains(component), "wrong refusal for " + component);
        }
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/4/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/9/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/10/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/11/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/12/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/13/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/14/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/15/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/16/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/17/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/18/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/19/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/20/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/21/"), "protocol");
        Refuse(version.Replace(MapCompatibility.Protocol + "/", "DCM/22/"), "protocol");
        Refuse(MapCompatibility.Version(new string('B', 64), game, keel, tactical), "DCM sources");
        Refuse(MapCompatibility.Version(source, Guid.NewGuid(), keel, tactical), "Sea Power");
        Refuse(MapCompatibility.Version(source, game, Guid.NewGuid(), tactical), "Keel");
        Refuse(MapCompatibility.Version(source, game, keel, Guid.NewGuid()), "Seapower Multiplayer");
    }

    public static void CheckoutLineEndingsMatchButContentAndBinaryChangesStillFail()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string folder = Directory.CreateDirectory(Path.Combine(root, "campaign")).FullName;
        try
        {
            string campaign = Path.Combine(folder, "campaign.json");
            string region = Path.Combine(root, "regions.json");
            string names = Path.Combine(folder, "hull_names.json");
            string map = Path.Combine(folder, "land_cells.bin");
            string terrain = Path.Combine(root, "terrain.raw");
            void Write(string end)
            {
                File.WriteAllText(campaign, "{" + end + "\"seaRegions\":\"regions.json\"" + end + "}");
                File.WriteAllText(names, "[" + end + "]");
                File.WriteAllText(region, "{" + end + "}");
            }
            Write("\n");
            File.WriteAllBytes(map, new byte[] { 13, 10 });
            File.WriteAllBytes(terrain, new byte[] { 13, 10 });
            var stamp = MapCompatibility.Fingerprint(campaign, terrain);
            bool Matches() => MapCompatibility.Matches(new[] { campaign }, terrain, stamp);
            Write("\r\n");
            Assert.True(Matches() && MapCompatibility.Fingerprint(campaign, terrain) == stamp, "Git line endings");
            File.WriteAllText(region, "{\"change\":true}");
            Assert.True(!Matches(), "changed region");
            Write("\n");
            File.WriteAllText(campaign, "{\"seaRegions\":\"regions.json\",\"change\":true}");
            Assert.True(!Matches(), "changed campaign");
            Write("\n");
            File.WriteAllBytes(map, new byte[] { 10 });
            Assert.True(!Matches(), "binary map must match exactly");
            File.WriteAllBytes(map, new byte[] { 13, 10 });
            File.WriteAllBytes(terrain, new byte[] { 10 });
            Assert.True(!Matches(), "terrain must match exactly");
        }
        finally { Directory.Delete(root, true); }
    }
}
