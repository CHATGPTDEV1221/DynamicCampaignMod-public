using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // A briefing's words, varied (0.19.1: more story telling in the briefing, for immersion): each phrase
    // chosen among its alternatives by a Random seeded from the briefing's own id (a contact's, an order's) and the slot the
    // phrase fills, so that two briefings don't read alike while one reads the same each time it is opened (and a phrase
    // doesn't change because another was added or left out). The seeded Random is the same on the game's runtime and the
    // tests'.
    internal sealed class Voice
    {
        private readonly int _seed;

        public Voice(string kind, int id) => _seed = Story.Hash($"{kind}:{id}");

        public string Pick(string slot, params string[] options) =>
            options[new Random(Story.Mix(_seed ^ Story.Hash(slot))).Next(options.Length)];
    }

    // The story the briefings tell around their facts (ContactBriefing, OrderBriefing), and the campaign's opening SITREP
    // (Opening). Told from what the side knows, never more: its own forces and bases, the enemy's as its intelligence holds
    // them, its battle reports, campaign.json's story. The rest is colour that claims nothing the state could contradict
    // (an intent, a caution, how far a source is trusted).
    internal static class Story
    {
        // How long a battle stays news (its report recalled in later briefings).
        public const double RecentHours = 72;
        // A base this close to a contact belongs to its story (one we lost there).
        public const double NearbyNm = 300;
        // Bases this close together are one place (a port and its airfield): not "near" each other in the stakes.
        public const double SamePlaceNm = 30;

        // A stable hash (not string.GetHashCode, which differs from run to run).
        public static int Hash(string text)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in text ?? "")
                    h = (h ^ c) * 16777619;
                return (int)h;
            }
        }

        // Spreads a seed (seeds next to each other would draw alike from Random).
        public static int Mix(int x)
        {
            unchecked
            {
                uint h = (uint)x;
                h ^= h >> 16;
                h *= 0x85EBCA6B;
                h ^= h >> 13;
                h *= 0xC2B2AE35;
                h ^= h >> 16;
                return (int)(h & 0x7FFFFFFF);
            }
        }

        // A nation as an adjective: "Chinese forces", "Soviet forces".
        public static string Adjective(string nation) => nation switch
        {
            "China" => "Chinese",
            "Japan" => "Japanese",
            "Australia" => "Australian",
            // (0.25, Red Tide's allied nations, as the game names them.)
            "RoC" => "Taiwanese",
            "South_Korea" => "South Korean",
            "Philippines" => "Philippine",
            "Singapore" => "Singaporean",
            "Malaysia" => "Malaysian",
            "Indonesia" => "Indonesian",
            // (Atlantic 1972's nations.)
            "UK" => "British",
            "US" => "American",
            "Canada" => "Canadian",
            "Norway" => "Norwegian",
            "Denmark" => "Danish",
            "Germany" => "West German",
            "Netherlands" => "Dutch",
            "France" => "French",
            "Portugal" => "Portuguese",
            "Spain" => "Spanish",
            "Italy" => "Italian",
            "Greece" => "Greek",
            "Turkey" => "Turkish",
            "Iceland" => "Icelandic",
            "DDR" => "East German",
            "Poland" => "Polish",
            "Bulgaria" => "Bulgarian",
            "Romania" => "Romanian",
            "Egypt" => "Egyptian",
            "Syria" => "Syrian",
            null => "unknown",
            _ => nation,
        };

        // A list in prose: "A", "A and B", "A, B and C".
        public static string Join(IEnumerable<string> items)
        {
            List<string> list = items.ToList();
            return list.Count <= 1 ? list.FirstOrDefault() ?? "" : string.Join(", ", list.Take(list.Count - 1)) + " and " + list.Last();
        }

        // The nearest base `which` accepts, and how far it is; (null, 0) when none.
        public static (BaseDefinition Base, double Nm) Nearest(CampaignState state, GeoPoint point, Func<BaseDefinition, bool> which)
        {
            BaseDefinition nearest = state.Definition.bases.Where(which).OrderBy(b => GeoPoint.DistanceNm(point, state.Position(b))).FirstOrDefault();
            return nearest == null ? (null, 0) : (nearest, GeoPoint.DistanceNm(point, state.Position(nearest)));
        }

        // "85 nm from Sasebo", as Battles.Where (here without a sim: the opening).
        public static string Off(CampaignState state, GeoPoint point)
        {
            var (nearest, nm) = Nearest(state, point, b => true);
            return nearest == null ? "at sea" : $"{nm:0} nm from {nearest.name}";
        }

        private static bool Harbour(BaseDefinition b) => b.kind != BaseKind.AirBase;

        // The side's bases (campaign.json's) now in enemy hands, and the enemy's in its own.
        public static List<BaseDefinition> Lost(CampaignState state, string sideId) =>
            state.Definition.bases.Where(b => b.side == sideId && state.OwnerOf(b.id) != sideId).ToList();

        public static List<BaseDefinition> Taken(CampaignState state, string sideId) =>
            state.Definition.bases.Where(b => b.side != sideId && state.OwnerOf(b.id) == sideId).ToList();

        // What a base of ours at stake means: the enemy, holding it, would be this close to the next base we hold (not one
        // in the same place: its airfield or port). Null when there is no other.
        public static string Stakes(CampaignState state, BaseDefinition at, string sideId, Voice voice)
        {
            if (at == null)
                return null;
            GeoPoint here = state.Position(at);
            var (next, nm) = Nearest(state, here, b => b != at && state.OwnerOf(b.id) == sideId && GeoPoint.DistanceNm(here, state.Position(b)) > SamePlaceNm);
            if (next == null)
                return null;
            string what = Harbour(at) ? "a harbour" : "an airfield";
            return voice.Pick("stakes",
                $"If {at.name} falls, the enemy gains {what} {nm:0} nm from {next.name}.",
                $"Its loss would give the enemy {what} within {nm:0} nm of {next.name}.",
                $"Lose {at.name} and the enemy has {what} {nm:0} nm from {next.name}.");
        }

        // The war so far as the side knows it: its bases lost since the outbreak (only those within NearbyNm of `near`
        // when given, the one at stake left out), the enemy's it has taken, and its last action within RecentHours.
        public static List<string> SoFar(CampaignState state, string sideId, Voice voice, GeoPoint? near = null, string exceptBaseId = null)
        {
            var lines = new List<string>();
            List<BaseDefinition> lost = Lost(state, sideId).Where(b => b.id != exceptBaseId
                                                                       && (near == null || GeoPoint.DistanceNm(near.Value, state.Position(b)) <= NearbyNm)).ToList();
            if (lost.Count > 0)
            {
                string names = Join(lost.Take(4).Select(b => b.name)) + (lost.Count > 4 ? $" and {lost.Count - 4} more" : "");
                lines.Add(near == null
                    ? voice.Pick("lost", $"Since the outbreak we have lost {names}.", $"Lost to the enemy since the outbreak: {names}.")
                    : voice.Pick("lost", $"{names}, close by, {(lost.Count == 1 ? "is" : "are")} in enemy hands.", $"Nearby, {names} {(lost.Count == 1 ? "has" : "have")} fallen to the enemy."));
            }
            List<BaseDefinition> taken = Taken(state, sideId);
            if (near == null && taken.Count > 0)
                lines.Add($"Taken from the enemy: {Join(taken.Take(4).Select(b => b.name))}{(taken.Count > 4 ? $" and {taken.Count - 4} more" : "")}.");
            string action = LastAction(state, sideId, voice);
            if (action != null)
                lines.Add(action);
            return lines;
        }

        // The side's last action within RecentHours (its battle report): where and when, how it went, the toll.
        public static string LastAction(CampaignState state, string sideId, Voice voice)
        {
            BattleReport report = state.Reports.LastOrDefault(r => r.PlayerSideId == sideId && r.At <= state.Now && (state.Now - r.At).TotalHours <= RecentHours);
            if (report == null)
                return null;
            int ours = report.Player?.LossCount ?? 0, theirs = report.Enemy?.LossCount ?? 0;
            string outcome = report.Outcome == "Victory" ? "went our way" : report.Outcome == "Defeat" ? "went against us" : "was indecisive";
            string toll = ours == 0 && theirs == 0 ? "no losses on either side"
                : $"{theirs} enemy unit{(theirs == 1 ? "" : "s")} destroyed for {ours} of ours";
            return voice.Pick("last action",
                $"Our last action, {report.Where} at {ContactBriefing.Dtg(report.At)}, {outcome}: {toll}.",
                $"This follows the action of {ContactBriefing.Dtg(report.At)}, {report.Where}, which {outcome}: {toll}.");
        }

        // What the weather means for the fight (the sea, fog, the dark); null when it is fair and day.
        public static string WeatherNote(BattleWeather weather, bool night, Voice voice)
        {
            var notes = new List<string>();
            if (weather.Typhoon)
                notes.Add(voice.Pick("typhoon", "Typhoon conditions: flying and weapon handling will be at their limits", "A typhoon is on the area: expect every ship to struggle to fight"));
            else if (weather.SeaState >= 6)
                notes.Add(voice.Pick("sea", "Heavy seas: flight deck operations and the escorts' weapons will be hampered", "Heavy seas will slow the small ships and hamper flying"));
            else if (weather.SeaState >= 4)
                notes.Add(voice.Pick("sea", "A moderate sea: some limit on flying and on the small ships' speed", "Moderate seas, workable for flying"));
            if (weather.Fog)
                notes.Add(voice.Pick("fog", "fog will hold visual identification to short range: rely on radar and ESM", "in fog, expect to identify late"));
            else if (weather.Thunderstorm || weather.Rain)
                notes.Add(voice.Pick("rain", "rain will clutter the radars at short range", "squalls will give cover to both sides"));
            if (night)
                notes.Add(voice.Pick("night", "the dark favours whoever finds the other first", "a night action is likely"));
            if (notes.Count == 0)
                return voice.Pick("fair", "Good visibility: expect to be seen as early as we see.", "Fair conditions for flying and for the weapons.");
            string text = string.Join("; ", notes);
            return char.ToUpperInvariant(text[0]) + text.Substring(1) + ".";
        }

        // The opening SITREP (0.19.1): the side's headquarters to all commands at the outbreak, before the Admiralty's
        // first orders (its warning of the opening landing comes AdmiraltyIntel.OpeningWarningHours in):
        // 1. situation: the story's (campaign.json "story"), then the bases in enemy hands, by the nation holding them;
        // 2. enemy forces: the story's, then the enemy's surface groups at sea that the side tracks (StateFactory.Deployed:
        //    peacetime tracking), the landings under way against our bases ("invasions") (not yet where they go), and, under the fog,
        //    that his submarines are not held;
        // 3. friendly forces: our carrier and amphibious groups and where they are, the landing troops ashore, our other
        //    groups at sea, our submarines (those nearer an enemy base than one of ours: in enemy waters), our air
        //    strength, our depots;
        // 4. commander's intent: the story's, else a general one;
        // 5. command and signal: the Admiralty's orders to follow, how to report.
        public static Briefing Opening(CampaignState state, IUnitCatalog catalog) => OrderBriefing.Invariant(() => BuildOpening(state, catalog));

        private static Briefing BuildOpening(CampaignState state, IUnitCatalog catalog)
        {
            CampaignDefinition definition = state.Definition;
            string player = state.PlayerSideId;
            SideDefinition side = definition.Side(player);
            OpeningStory story = definition.story?.opening != null && definition.story.opening.TryGetValue(player, out OpeningStory s) ? s : new OpeningStory();
            var voice = new Voice("opening", Hash(definition.Seed));
            string hq = !string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : $"COMMANDER, {(side?.name ?? player).ToUpperInvariant()}";
            var briefing = new Briefing
            {
                From = hq,
                To = "ALL COMMANDS",
                Info = !string.IsNullOrWhiteSpace(side?.command) ? side.command.ToUpperInvariant() : "FILE",
                Subject = "SITREP 001 - GENERAL SITUATION",
                DateTimeGroup = ContactBriefing.Dtg(state.Now),
                Closing = $"{hq} sends.",
                // ((Rework M1g-2) The naval message's heading: the side's navy, the time sent.)
                Department = OrderBriefing.SideNavy(state, player),
                At = state.Now,
            };
            string enemyName = Join(definition.sides.Where(x => x.id != player).Select(x => x.name));

            // 1. Situation.
            var situation = new List<string>(story.situation ?? new List<string>());
            if (situation.Count == 0)
                situation.Add(voice.Pick("war", $"We are at war with {enemyName}.", $"Hostilities with {enemyName} have begun."));
            // Bases in enemy hands: those taken in the war's first days (campaign.json "captured") and any of ours lost, by
            // the nation holding them; harbours by name, then airfields.
            var held = definition.bases.Where(b => (b.captured || b.side == player) && state.OwnerOf(b.id) is string owner && owner != player)
                .GroupBy(b => b.side == player ? state.NationOf(state.OwnerOf(b.id), b.nation) : b.nation);
            foreach (var nation in held)
            {
                List<string> harbours = nation.Where(Harbour).Select(b => b.name).ToList();
                List<string> airfields = nation.Where(b => !Harbour(b)).Select(b => b.name).ToList();
                var parts = new List<string>();
                if (harbours.Count > 0)
                    parts.Add(Join(harbours));
                if (airfields.Count > 0)
                    parts.Add($"airfield{(airfields.Count == 1 ? "" : "s")} at {Join(airfields)}");
                situation.Add($"In {Adjective(nation.Key)} hands: {string.Join("; ", parts)}.");
            }
            briefing.Add("SITUATION", situation);

            // 2. Enemy forces: the story's, then what our intelligence holds.
            var enemy = new List<string>(story.enemy ?? new List<string>());
            bool fog = definition.fogOfWar;
            SideIntel intel = state.IntelOf(player);
            bool Held(TaskForce t) => !fog || intel.Contacts.TryGetValue(t.Id, out Contact c) && c.Identified;
            List<TaskForce> atSea = state.TaskForces.Where(t => t.SideId != player && t.AtSea && t.Convoy == null && t.Ships.Any(x => !catalog.IsSubmarine(x.UnitIni)) && Held(t)).ToList();
            var landings = definition.invasions
                .Select(i => (Invasion: i, Force: atSea.FirstOrDefault(t => t.Name == i.landing), Target: definition.Base(i.target)))
                .Where(l => l.Force != null && l.Target != null && state.OwnerOf(l.Target.id) == player).ToList();
            List<TaskForce> others = atSea.Where(t => landings.All(l => l.Force != t)).ToList();
            if (others.Count > 0)
                enemy.Add(voice.Pick("tracked", "Held by our tracking, positions firm: ", "Tracked at sea, identified: ")
                          + string.Join("; ", others.Select(t => $"{t.Name}, {Off(state, t.Position)}")) + ".");
            // The landings at sea, where they are; not yet where they go (the Admiralty learns that OpeningWarningHours into
            // the war: AdmiraltyIntel).
            if (landings.Count > 0)
                enemy.Add($"Landing forces at sea with troops embarked: {Join(landings.Select(l => $"{l.Force.Name} ({Adjective(l.Force.Nation)}), {Off(state, l.Force.Position)}"))}. "
                          + voice.Pick("objective", "Their objective is not yet known.", "Where they are bound is not yet known."));
            if (fog)
                enemy.Add(voice.Pick("submarines", "Enemy submarines are not held by our sensors. Assume them on every approach.",
                                     "No enemy submarine is held. Their absence from the plot means nothing."));
            else if (atSea.Count == 0)
                enemy.Add("No enemy surface force is at sea.");
            briefing.Add("ENEMY FORCES", enemy);

            // 3. Friendly forces, where they are.
            var friendly = new List<string>();
            Dictionary<string, int> lift = definition.ground?.lift ?? new Dictionary<string, int>();
            string Place(TaskForce t) => t.AtSea ? $"at sea, {Off(state, t.Position)}" : $"at {definition.Base(t.PortId)?.name}";
            List<TaskForce> ours = state.TaskForces.Where(t => t.SideId == player && t.Convoy == null && t.Ships.Count > 0).ToList();
            bool Submarines(TaskForce t) => t.Ships.All(x => catalog.IsSubmarine(x.UnitIni));
            // (An assault ship with a flight deck is amphibious, not a carrier.)
            bool Assault(Hull x) => lift.ContainsKey(x.UnitIni) || catalog.Ship(x.UnitIni).HasRole("Landing");
            List<TaskForce> amphibious = ours.Where(t => t.Ships.Any(Assault)).ToList();
            // (0.25, audit F68: a Kiev with her Yak-38s too, CarrierAir.AviationCruiser: Red Tide's Novorossiysk Group.)
            List<TaskForce> carriers = ours.Where(t => !amphibious.Contains(t)
                                                       && t.Ships.Any(x => catalog.Ship(x.UnitIni).HasRole("Carrier") || CarrierAir.AviationCruiser(catalog, catalog.Ship(x.UnitIni), x))).ToList();
            if (carriers.Count > 0)
                friendly.Add($"Carrier groups: {string.Join("; ", carriers.Select(t => $"{t.Name} {Place(t)}"))}.");
            // Our own landings at sea (0.25, the red campaign's: campaign.json "invasions" of ours), told with the base each is for;
            // the other amphibious groups as before.
            List<(TaskForce Force, BaseDefinition Target)> ownLandings = OwnLandings(state);
            List<TaskForce> otherAmphibious = amphibious.Where(t => ownLandings.All(l => l.Force != t)).ToList();
            if (otherAmphibious.Count > 0)
                friendly.Add($"Amphibious: {string.Join("; ", otherAmphibious.Select(t => $"{t.Name} {Place(t)}"))}.");
            if (ownLandings.Count > 0)
                friendly.Add(voice.Pick("landings", "Our landing groups are at sea with troops embarked: ", "Landing forces at sea, loaded and ready: ")
                             + string.Join("; ", ownLandings.Select(l => OwnLandingText(state, l.Force, l.Target))) + ".");
            var troops = state.GroundUnits.Where(g => g.SideId == player && !g.Embarked && g.BaseId != null).GroupBy(g => g.BaseId).ToList();
            if (troops.Count > 0)
                friendly.Add($"Landing troops: {string.Join("; ", troops.Select(g => $"{g.Count()} battalion{(g.Count() == 1 ? "" : "s")} at {definition.Base(g.Key)?.name}"))}.");
            List<TaskForce> surface = ours.Where(t => t.AtSea && !Submarines(t) && !carriers.Contains(t) && !amphibious.Contains(t)).ToList();
            if (surface.Count > 0)
                friendly.Add($"At sea: {string.Join("; ", surface.Select(t => $"{t.Name}, {Off(state, t.Position)}"))}.");
            // Our submarines out: in enemy waters when the nearest base is the enemy's.
            List<TaskForce> boats = ours.Where(t => t.AtSea && Submarines(t)).ToList();
            bool Behind(TaskForce t) => Nearest(state, t.Position, b => true).Base is BaseDefinition b && state.OwnerOf(b.id) != player;
            List<TaskForce> behind = boats.Where(Behind).ToList();
            if (behind.Count > 0)
                friendly.Add(voice.Pick("behind", "Left behind the enemy's lines: ", "In enemy waters, on their own: ")
                             + string.Join("; ", behind.Select(t => $"{t.Name}, {Off(state, t.Position)}")) + ".");
            List<TaskForce> patrolling = boats.Except(behind).ToList();
            if (patrolling.Count > 0)
                friendly.Add($"Submarines on patrol: {string.Join("; ", patrolling.Select(t => $"{t.Name}, {Off(state, t.Position)}"))}.");
            List<Squadron> squadrons = state.Squadrons.Where(q => q.SideId == player && q.AirliftOf == null && q.Airframes.Count > 0).ToList();
            if (squadrons.Count > 0)
                friendly.Add($"Air: {squadrons.Count} squadron{(squadrons.Count == 1 ? "" : "s")}, {squadrons.Sum(q => q.Airframes.Count)} aircraft, at "
                             + $"{Join(squadrons.Select(q => definition.Base(q.BaseId)?.name).Where(n => n != null).Distinct())}.");
            List<string> depots = definition.bases.Where(b => b.depot && state.IsDepot(b) && state.OwnerOf(b.id) == player).Select(b => b.name).ToList();
            if (depots.Count > 0)
                friendly.Add($"Depots: {Join(depots)}. All supply now comes from them.");
            briefing.Add("FRIENDLY FORCES", friendly);

            // 4. Commander's intent.
            var intent = new List<string>(story.intent ?? new List<string>());
            if (intent.Count == 0 && ownLandings.Count > 0)
            {
                // (0.25) Landings of ours at sea: the war begins on the offensive.
                intent.Add($"Take {Join(ownLandings.Select(l => l.Target.name).Distinct())}. The landing forces are at sea and loaded: every hour the defence has to prepare is against us.");
                intent.Add(voice.Pick("escort", "Keep the escorts round the landing ships, and strike the defending airfields before the landing goes in.",
                                      "Escort the landing ships in, and hit the airfields that could strike them first."));
                intent.Add(voice.Pick("convoys", "Keep the sea lanes open: a fleet without fuel and weapons cannot fight.", "Keep the supply lines open."));
            }
            else if (intent.Count == 0)
            {
                intent.Add("Hold what we have. No base is to be given up without a fight.");
                intent.Add(voice.Pick("convoys", "Keep the sea lanes open: a fleet without fuel and weapons cannot fight.", "Keep the supply lines open."));
                intent.Add(voice.Pick("strike", "Strike where the enemy is weak, and keep the fleet in being.", "Preserve the fleet, and hit the enemy where the line is thin."));
            }
            briefing.Add("COMMANDER'S INTENT", intent);

            // 5. Command and signal.
            briefing.Add("COMMAND AND SIGNAL", new[]
            {
                voice.Pick("orders", "Admiralty orders follow by separate message.", "Tasking from the Admiralty to follow."),
                "Contact reports by FLASH precedence; losses and battle damage by IMMEDIATE.",
            });
            return briefing;
        }

        // The player's own landing forces at sea at the start (campaign.json "invasions" whose landing force is the player's; 0.25)
        // with the base each is for, in campaign.json's order. The AI's sail by themselves; these wait for the player's order.
        public static List<(TaskForce Force, BaseDefinition Target)> OwnLandings(CampaignState state) =>
            state.Definition.invasions
                .Select(i => (Force: state.TaskForces.FirstOrDefault(t => t.Name == i.landing && t.SideId == state.PlayerSideId && t.AtSea && t.Convoy == null), Target: state.Definition.Base(i.target)))
                .Where(l => l.Force != null && l.Target != null && state.OwnerOf(l.Target.id) != state.PlayerSideId).ToList();

        // "Landing Group 1, 5 battalions aboard, 85 nm from Sasebo, for Tsoying (about 9 hours at its speed)".
        // (Its battalions are its landing ships' lift, as Invasions.Battalions counts them since 0.20; package A counted the ground units
        // embarked, which a lift-only campaign such as Red Tide has none of.)
        public static string OwnLandingText(CampaignState state, TaskForce force, BaseDefinition target)
        {
            Dictionary<string, int> lift = state.Definition.ground?.lift ?? new Dictionary<string, int>();
            int battalions = force.Ships.Sum(s => lift.TryGetValue(s.UnitIni, out int n) ? n : 0);
            // ((Rework A) At its map speed, 6x its own, Movement.MapFactor: under an hour, in minutes, "about 25 min".)
            double hours = GeoPoint.DistanceNm(force.Position, state.Position(target)) / Math.Max(1, force.SpeedKnots * Movement.MapFactor(force));
            string about = hours < 0.95 ? $"about {Math.Max(5, (int)Math.Round(hours * 12) * 5)} min"
                : hours < 47.5 ? $"about {Math.Max(1, (int)Math.Round(hours))} hour{((int)Math.Round(hours) <= 1 ? "" : "s")}" : $"about {(int)Math.Round(hours / 24)} days";
            return $"{force.Name}, {(battalions > 0 ? $"{battalions} battalion{(battalions == 1 ? "" : "s")} aboard, " : "")}{Off(state, force.Position)}, for {target.name} ({about} at its speed)";
        }

        // Tells the opening SITREP: kept in the Messages panel (routine: no toast, too long for one); the notice that
        // points to it is the caller's (StateFactory.Deployed).
        public static void TellOpening(CampaignState state, IUnitCatalog catalog) =>
            state.Tell(state.PlayerSideId, Opening(state, catalog).Text(), MessageKind.Admiralty, MessageLevel.Routine);

        // Whether a message is the opening SITREP (TellOpening), to read again as its paper (0.22: Messages' Read, the Guide).
        public static bool IsOpening(SideMessage message) =>
            message != null && message.Kind == MessageKind.Admiralty && message.Text != null && message.Text.StartsWith("From: ", System.StringComparison.Ordinal)
            && message.Text.Contains("SUBJ: SITREP 001");

        // The opening SITREP as it was told (its message, while the Messages panel keeps it), else null.
        // ((Rework M1g-2) Its naval message's heading given back: the side's navy, the time it was told.)
        public static Briefing OpeningAsTold(CampaignState state)
        {
            SideMessage told = state.Feed.FirstOrDefault(IsOpening);
            Briefing briefing = Briefing.Parse(told?.Text);
            if (briefing != null)
            {
                briefing.Department = OrderBriefing.SideNavy(state, state.PlayerSideId);
                briefing.At = told.At;
            }
            return briefing;
        }
    }
}
