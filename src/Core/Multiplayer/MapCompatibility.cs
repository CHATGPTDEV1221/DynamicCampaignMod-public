using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Resolve all file names locally. Never use an incoming string as a path.
    internal static class MapCompatibility
    {
        private static readonly string[] Files = { "campaign.json", "hull_names.json", "seal_spots.json",
            "land_borders.bin", "land_cells.bin", "land_raster.bin", "sectors.bin" };

        public static string Fingerprint(string campaign, string terrain)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(campaign));
            string regions = (string)JObject.Parse(File.ReadAllText(campaign))["seaRegions"];
            if (!string.IsNullOrWhiteSpace(regions) && Path.GetFileName(regions) != regions)
                throw new InvalidDataException("Expected a local sea regions file.");
            using var sha = SHA256.Create();
            string Hash(string path)
            {
                using var data = File.OpenRead(path);
                return Convert.ToBase64String(sha.ComputeHash(data));
            }
            var parts = new List<string> { Hash(terrain) };
            foreach (var file in Files)
            {
                string path = file == "campaign.json" ? campaign : Path.Combine(folder, file);
                parts.Add(File.Exists(path) ? Hash(path) : "-");
            }
            if (!string.IsNullOrWhiteSpace(regions))
                parts.Add(Hash(Path.Combine(Path.GetDirectoryName(folder), regions.Trim())));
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
                    using var input = File.OpenRead(path);
                    if (Convert.ToBase64String(sha.ComputeHash(input)) == expected.Substring(0, 44) &&
                        Fingerprint(path, terrain) == expected) return true;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                    e is Newtonsoft.Json.JsonException || e is ArgumentException) { }
            }
            return false;
        }
    }
}
