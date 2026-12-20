using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (0.23: the weapon visible on the map travelling to the target) A stand-off strike's missiles in flight
    // as the player's side knows them: UI/Map/SalvoLayer's marker and label, and the bottom bar once one is clicked.
    // - Ours, and all of them with the fog off: where they are, how many of what, at which base and when over it ("48 × AGM-86C →
    //   Longtian AB 13:20Z"), the line on to it (Target), and who launched them from how far.
    // - The enemy's under the fog as its flights are (Game/Mirror/MapMirror, the bottom bar's contact fields), never more: only once
    //   our sensors have seen them (Salvo.Sighting, Detection), where last seen, "(seen 13:05Z)" and fading once out of sight until
    //   forgotten (Contact.Visibility); the weapon and its flag only once identified ("4 missiles" before); neither their base nor
    //   when they get there, as a flight's route is hidden (the Missiles inbound alert tells it, as Raid inbound does a raid's).
    internal sealed class SalvoView
    {
        public GeoPoint Position;
        public string Label, Title;
        // Its flag (null: none, as an unidentified contact's).
        public string Nation;
        public double Visibility = 1;
        // The base it flies at, for its line (null: not shown).
        public GeoPoint? Target;
        public readonly List<(string Label, string Value)> Fields = new List<(string, string)>();

        // The player's side knows of `salvo`: its own, all without the fog, the enemy's under it once seen, until forgotten.
        public static bool Known(CampaignState state, Salvo salvo) =>
            All(state, salvo) || salvo.Sighting != null && (state.Now - salvo.Sighting.LastSeen).TotalHours <= Detection.ForgetAfterHours;

        private static bool All(CampaignState state, Salvo salvo) => state.IsPlayerSide(salvo.SideId) || !state.Definition.fogOfWar;

        // Where it is shown (every frame, UI/Map/SalvoLayer.Follow): where it is, the enemy's under the fog where last seen.
        public static GeoPoint ShownAt(CampaignState state, Salvo salvo) => All(state, salvo) || salvo.Sighting == null ? salvo.Position : salvo.Sighting.Position;

        // How the player's side sees `salvo`; null when it doesn't (or its base is gone from the campaign).
        public static SalvoView Of(CampaignState state, IUnitCatalog catalog, Salvo salvo)
        {
            BaseDefinition b = salvo.BaseId == null ? null : state.Base(salvo.BaseId);
            // ((Rework I3, round I-21) A group's salvo at a rail node: its node's name and place.)
            RailNodeDefinition node = salvo.RailNodeId == null ? null : state.Definition.landWar?.rail?.Node(salvo.RailNodeId);
            // ((Rework G7) A salvo at a land site: its order's name and place.)
            AdmiraltyOrder site = salvo.SiteOrderId == 0 ? null : state.AdmiraltyOrders.FirstOrDefault(o => o.Id == salvo.SiteOrderId && o.IsSite);
            if (!Known(state, salvo))
                return null;
            string weapon = salvo.Weapon == null ? null : catalog.AmmoName(salvo.Weapon);
            DateTime now = state.Now;
            if (All(state, salvo))
            {
                if (b == null && node == null && site == null) return null;
                string targetName = b?.name ?? site?.SiteName ?? $"the rail at {node.name}";
                GeoPoint at = b != null ? state.Position(b) : site != null ? site.Area : new GeoPoint(node.lat, node.lon);
                double hours = salvo.SpeedKnots > 0 ? GeoPoint.DistanceNm(salvo.Position, at) / salvo.SpeedKnots : 0;
                var view = new SalvoView
                {
                    Position = ShownAt(state, salvo), Target = at, Nation = salvo.Nation, Title = $"{salvo.Name}'s missiles",
                    // (To the minute, as the Over it countdown.)
                    Label = $"{salvo.Count} × {weapon} → {targetName} {TimeText.At(now.AddMinutes(Math.Round(hours * 60)), now)}",
                };
                view.Fields.Add(("Missiles", $"{salvo.Count} × {weapon}"));
                view.Fields.Add(("At", targetName));
                view.Fields.Add(("Over it", TimeText.Countdown(now, hours)));
                view.Fields.Add(("Speed", $"{salvo.SpeedKnots:0} kn"));
                // ((Rework N5b) A group's salvo: its ships that fired, not aircraft.)
                if (salvo.GroupId != 0)
                    view.Fields.Add(("Launched by", $"{salvo.Name}, {salvo.Hulls.Count} {(salvo.Hulls.Count == 1 ? "ship" : "ships")}"));
                else
                {
                    string type = salvo.UnitIni == null ? "aircraft" : catalog.Aircraft(salvo.UnitIni)?.DisplayName ?? salvo.UnitIni;
                    view.Fields.Add(("Launched by", $"{salvo.Name}, {salvo.Aircraft} × {type}"));
                }
                view.Fields.Add(("Launched", $"{TimeText.At(salvo.LaunchedAt, now)}, {GeoPoint.DistanceNm(salvo.LaunchedFrom, at):N0} nm out"));
                return view;
            }
            Contact seen = salvo.Sighting;
            bool fresh = (now - seen.LastSeen).TotalHours <= SideIntel.FreshHours;
            string what = seen.Identified ? $"{seen.Count} × {weapon}" : $"{seen.Count} missiles";
            var contact = new SalvoView
            {
                Position = ShownAt(state, salvo), Nation = seen.Identified ? salvo.Nation : null, Title = "Enemy missiles",
                Label = fresh ? what : $"{what} (seen {TimeText.At(seen.LastSeen, now)})",
                Visibility = seen.Visibility(now, Detection.ForgetAfterHours),
            };
            contact.Fields.Add((null, seen.Identified ? "Identified" : "Not identified"));
            contact.Fields.Add(("Missiles", seen.Identified ? what : $"{seen.Count}"));
            contact.Fields.Add(("Seen", fresh ? "now" : TimeText.At(seen.LastSeen, now)));
            if (!fresh)
                contact.Fields.Add(("Could be within", $"{seen.UncertaintyNm(now):0} nm"));
            return contact;
        }
    }
}
