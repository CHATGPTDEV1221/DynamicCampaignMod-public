using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DynamicCampaignMod.Core.Data;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Resolve all file names locally. Never use an incoming string as a path.
    internal static class MapCompatibility
    {
        // Bump this when the format or meaning of campaign messages changes.
        public const string Protocol = "DCM/27";

        public static string Version(string source, Guid game, Guid keel, Guid multiplayer)
        {
            if (source == null || source.Length != 64 || !source.All(Uri.IsHexDigit) ||
                game == Guid.Empty || keel == Guid.Empty || multiplayer == Guid.Empty)
                throw new InvalidDataException("Missing multiplayer build information.");
            return $"{Protocol}/{source}/{game:D}/{keel:D}/{multiplayer:D}";
        }

        // Only display local messages. Never echo untrusted handshake text in the panel.
        public static string Mismatch(string local, string remote)
        {
            const string protocol = "Campaign protocol differs. Update DCM on both PCs.";
            var expected = local?.Split('/');
            var actual = remote?.Split('/');
            if (expected?.Length != 6) return "Campaign builds differ.";
            if (actual?.Length != 6 || actual[0] != expected[0] || actual[1] != expected[1]) return protocol;
            if (actual[2] != expected[2]) return "DCM sources differ. Rebuild the same revision in Release mode.";
            if (actual[3] != expected[3]) return "Sea Power builds differ.";
            if (actual[4] != expected[4]) return "Keel builds differ.";
            return "Seapower Multiplayer builds differ.";
        }

        private static string TextHash(SHA256 sha, string path)
        {
            var utf8 = new UTF8Encoding(false, true);
            var text = File.ReadAllText(path, utf8).Replace("\r\n", "\n").Replace('\r', '\n');
            return Convert.ToBase64String(sha.ComputeHash(utf8.GetBytes(text)));
        }

        private static readonly string[] Files = { "campaign.json", "hull_names.json", "seal_spots.json",
            "land_borders.bin", "land_cells.bin", "land_raster.bin", "sectors.bin" };

        // A custom scenario may retain the same ID when its bounds or
        // navigable passages change. Compare the inputs loaded by each seat.
        internal static string Navigation(CampaignDefinition definition) =>
            MapLayers.Hash(GuestProjection.Pack(new { definition.Id, definition.bounds, definition.straits }));

        internal static string Catalogue(CampaignDefinition definition)
        {
            var commanders = definition.commanders;
            var awards = definition.awards;
            return MapLayers.Hash(GuestProjection.Pack(new
            {
                commanders.navies, commanders.traits, awards.awards, AwardNavies = awards.navies,
                Geometry = Navigation(definition)
            }));
        }

        public static string Fingerprint(string campaign, string terrain, string loadedCatalogue = null)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(campaign));
            string regions = (string)JObject.Parse(File.ReadAllText(campaign))["seaRegions"];
            if (!string.IsNullOrWhiteSpace(regions) && Path.GetFileName(regions) != regions)
                throw new InvalidDataException("Expected a local sea regions file.");
            using var sha = SHA256.Create();
            string BinaryHash(string path)
            {
                using var data = File.OpenRead(path);
                return Convert.ToBase64String(sha.ComputeHash(data));
            }
            var parts = new List<string> { BinaryHash(terrain) };
            foreach (var file in Files)
            {
                string path = file == "campaign.json" ? campaign : Path.Combine(folder, file);
                parts.Add(!File.Exists(path) ? "-" : file.EndsWith(".json", StringComparison.Ordinal)
                    ? TextHash(sha, path) : BinaryHash(path));
            }
            if (!string.IsNullOrWhiteSpace(regions))
                parts.Add(TextHash(sha, Path.Combine(Path.GetDirectoryName(folder), regions.Trim())));
            // Match the loader's independent fallback choices without loading
            // or populating its caches. Portrait files are local preferences.
            string root = Directory.GetParent(folder)?.Parent?.FullName;
            string Resolve(string subfolder, string file)
            {
                foreach (var mod in new[] { root, CommanderBook.Fallback })
                    if (!string.IsNullOrEmpty(mod) && File.Exists(Path.Combine(mod, subfolder, file)))
                        return Path.Combine(mod, subfolder);
                return null;
            }
            void Include(string directory, string file)
            {
                string path = directory == null ? null : Path.Combine(directory, file);
                parts.Add(File.Exists(path) ? TextHash(sha, path) : "-");
            }
            var commanders = Resolve(CommanderBook.Folder, CommanderBook.NaviesFile);
            Include(commanders, CommanderBook.NaviesFile);
            Include(commanders, CommanderBook.TraitsFile);
            Include(Resolve(AwardBook.Folder, AwardBook.File), AwardBook.File);
            if (loadedCatalogue != null) parts.Add(loadedCatalogue);
            return parts[1] + "." + Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(string.Join("|", parts))));
        }

        public static bool Matches(IEnumerable<string> candidates, string terrain, string expected)
        {
            if (expected == null || expected.Length != 89 || expected[44] != '.') return false;
            using var sha = SHA256.Create();
            foreach (string path in new HashSet<string>(candidates, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (TextHash(sha, path) == expected.Substring(0, 44) &&
                        Fingerprint(path, terrain) == expected) return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                    e is Newtonsoft.Json.JsonException || e is ArgumentException) { }
            }
            return false;
        }
    }
}
