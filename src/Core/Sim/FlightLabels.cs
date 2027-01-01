using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((1.0.3, C5) A flight's label on the campaign map: its squadron's name and a
    // number ("18th TFW 1", "43rd Bomb Wing 1", "Egyptian Fighters det. 1") where it showed a callsign from the list ("Eagle 1", "Flight 101").
    // - The number: the lowest free one among its squadron's flights up, kept while the flight is up (the second 18th TFW flight is
    //   "18th TFW 2"); flights first labelled together are numbered in the order of their ids. Not saved: after a reload the flights up are
    //   numbered afresh. ("Regt 3" would tell of two flights never seen: an enemy flight under the fog is numbered only among
    //   the player's identified contacts of its squadron, so its number tells nothing of the ones he has not seen.)
    // - A name too long for a label (MaxLabel, about 24 characters with its number, about 145 px at 12 px): the usual words shortened
    //   (Words: Squadron → Sqn, Regiment → Regt, Detachment → Det, Fighter → Ftr, Interceptor → Int, whole words, a comma or full stop after
    //   one kept: "Squadron," → "Sqn,"); still over by more than Slack, the ", field" tail of a name SquadronRule.NewName made ("F-15C Eagle
    //   Squadron, Andersen AFB") dropped; still too long, cut after the last whole word that fits, with "…". One that fits is kept whole
    //   ("No. 1 Squadron RAAF 1"). The full name and number for the label's tooltip (Full).
    // - Our flights, and an enemy flight once identified (ContactMarkers.MapLabel: "A", as the battle names them); a carrier's flights keep
    //   their callsigns ("2. As today": her wing has no squadron names), as do the airlift transports ("Reach 1": an airlift fleet is no squadron
    //   on the base screens either) and a flight with no squadron (a carrier's diverted ashore).
    // ((The map never chugs; bake what never moves.) Asked every frame by the map: the short name made once per squadron, the
    // label once per flight, kept per campaign; a frame's ask is a look-up and three compares, nothing allocated. Made again when the flight's
    // squadron or deck changes (SquadronRule.Repoint, CarrierAir.Adopt); entries of flights neither up nor among the player's contacts dropped
    // once there are many.)
    internal static class FlightLabels
    {
        public const int MaxLabel = 24, Slack = 2;

        public static readonly (string Word, string Short)[] Words =
        {
            ("Squadron", "Sqn"), ("Regiment", "Regt"), ("Detachment", "Det"), ("Fighter", "Ftr"), ("Interceptor", "Int"),
        };

        // The name as a label shows it before its number (" 1": MaxLabel less two): whole if it fits; else its usual words shortened; still too
        // long by more than Slack, its ", field" tail dropped; still too long, cut at a word with "…".
        public static string Short(string name)
        {
            if (string.IsNullOrEmpty(name))
                return name;
            int room = MaxLabel - 2;
            if (name.Length <= room)
                return name;
            string[] words = name.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                int end = w.Length;
                while (end > 0 && !char.IsLetterOrDigit(w[end - 1]))
                    end--;
                foreach (var (word, shorter) in Words)
                    if (end == word.Length && string.Compare(w, 0, word, 0, end, StringComparison.OrdinalIgnoreCase) == 0)
                        words[i] = shorter + w.Substring(end);
            }
            string shortened = string.Join(" ", words);
            if (shortened.Length <= room)
                return shortened;
            if (shortened.Length > room + Slack && shortened.IndexOf(", ", StringComparison.Ordinal) is int comma && comma > 0)
                shortened = shortened.Substring(0, comma);
            if (shortened.Length <= room + Slack)
                return shortened;
            string[] parts = shortened.Split(' ');
            string cut = parts[0];
            if (cut.Length > room - 1)
                return cut.Substring(0, room - 1) + "…";
            for (int i = 1; i < parts.Length && cut.Length + 1 + parts[i].Length <= room - 1; i++)
                cut += " " + parts[i];
            return cut.TrimEnd(',', ' ') + "…";
        }

        private sealed class Entry
        {
            // The flight it was made for (a stand-in for one gone, the same id, reads it as made), its squadron and deck then.
            public Flight Flight;
            public int SquadronId, CarrierHullId, Number;
            // Null: it keeps its callsign.
            public string Label, Full;
        }

        private sealed class Memo
        {
            // By flight id; kept after the flight is gone while the player holds a contact on it, for the enemy's last seen on the map.
            public readonly Dictionary<int, Entry> Flights = new Dictionary<int, Entry>();
            public Dictionary<int, (string Label, string Full)> Display;
            // By squadron id: its name and short name.
            public readonly Dictionary<int, (string Name, string Short)> Squadrons = new Dictionary<int, (string Name, string Short)>();
        }

        // Entries kept before the gone ones are dropped: this many, and four for each flight up.
        private const int KeepEntries = 256;

        private static readonly ConditionalWeakTable<CampaignState, Memo> Memos = new ConditionalWeakTable<CampaignState, Memo>();

        // Flight numbers are assigned as flights appear and land. A late
        // joiner cannot infer which lower numbers the host has already used.
        internal static Dictionary<int, (string Label, string Full)> BeginDisplay(CampaignState state)
        {
            var memo = Memos.GetOrCreateValue(state);
            var names = memo.Display ??= new Dictionary<int, (string, string)>();
            names.Clear();
            return names;
        }

        internal static (string Label, string Full) Caption(CampaignState state, Flight flight, bool held = false)
        {
            if (state == null || flight == null) return default;
            var memo = Memos.GetOrCreateValue(state);
            if (memo.Display != null) return memo.Display.TryGetValue(flight.Id, out var known) ? known : default;
            if (held) return memo.Flights.TryGetValue(flight.Id, out var prior) ? (prior.Label, prior.Full) : default;
            var entry = EntryOf(state, flight);
            return (entry?.Label, entry?.Full);
        }

        // Its label ("18th TFW 1"), or null: it keeps its callsign.
        public static string Label(CampaignState state, Mover mover) => Caption(state, mover as Flight).Label;

        // Its squadron's full name and its number, for the label's tooltip ("Kamchatka Interceptor Regiment 1"), or null.
        public static string Full(CampaignState state, Mover mover) => Caption(state, mover as Flight).Full;

        private static Entry EntryOf(CampaignState state, Mover mover)
        {
            if (state == null || !(mover is Flight flight))
                return null;
            Memo memo = Memos.GetOrCreateValue(state);
            // ((Else two enemy flights could read "Regt 1".) An enemy flight under the fog: nothing made or read until the player has it
            // identified (MapLabelLayer.Tip asks of every label); one identified again whose number another identified flight of its squadron
            // took meanwhile is numbered again. Ours, and any with the fog off: none of this, a frame's ask as before.)
            bool fogEnemy = state.Definition.fogOfWar && !state.IsPlayerSide(flight.SideId);
            if (fogEnemy && !(state.IntelOf(state.PlayerSideId).Contacts.TryGetValue(flight.Id, out Contact mine) && mine.Identified))
                return null;
            if (memo.Flights.TryGetValue(flight.Id, out Entry known)
                && (!ReferenceEquals(known.Flight, flight)
                    || known.SquadronId == flight.SquadronId && known.CarrierHullId == flight.CarrierHullId && !(fogEnemy && Clashes(state, memo, flight.Id, known))))
                return known;
            bool live = known != null || state.Flights.Contains(flight);
            if (!live)
                return null;
            if (memo.Flights.Count > KeepEntries + 4 * state.Flights.Count)
                Prune(state, memo);
            Squadron squadron = null;
            if (flight.SquadronId != 0 && flight.CarrierHullId == 0)
                foreach (Squadron s in state.Squadrons)
                    if (s.Id == flight.SquadronId)
                        squadron = s;
            if (squadron == null || squadron.AirliftOf != null || string.IsNullOrEmpty(squadron.Name))
                return memo.Flights[flight.Id] = new Entry { Flight = flight, SquadronId = flight.SquadronId, CarrierHullId = flight.CarrierHullId };
            if (!memo.Squadrons.TryGetValue(squadron.Id, out var names) || !ReferenceEquals(names.Name, squadron.Name))
                memo.Squadrons[squadron.Id] = names = (squadron.Name, Short(squadron.Name));
            var used = new HashSet<int>();
            var fresh = new List<Flight>();
            if (fogEnemy)
            {
                // (The enemy's under the fog: only among the player's identified contacts of its squadron, this flight alone.)
                foreach (Contact c in state.IntelOf(state.PlayerSideId).Contacts.Values)
                    if (c.Identified && c.MoverId != flight.Id && memo.Flights.TryGetValue(c.MoverId, out Entry e) && e.Label != null && e.SquadronId == squadron.Id)
                        used.Add(e.Number);
                fresh.Add(flight);
            }
            else
            {
                // Its squadron's flights up numbered at once, in the order of their ids, each the lowest number free.
                foreach (Flight f in state.Flights)
                    if (f.SquadronId == squadron.Id && f.CarrierHullId == 0)
                    {
                        if (f != flight && memo.Flights.TryGetValue(f.Id, out Entry e) && ReferenceEquals(e.Flight, f) && e.Label != null && e.SquadronId == f.SquadronId
                            && e.CarrierHullId == f.CarrierHullId)
                            used.Add(e.Number);
                        else
                            fresh.Add(f);
                    }
                if (!fresh.Contains(flight))
                    fresh.Add(flight);
                fresh.Sort((a, b) => a.Id.CompareTo(b.Id));
            }
            foreach (Flight f in fresh)
            {
                int n = 1;
                while (used.Contains(n))
                    n++;
                used.Add(n);
                memo.Flights[f.Id] = new Entry { Flight = f, SquadronId = f.SquadronId, CarrierHullId = f.CarrierHullId, Number = n, Label = $"{names.Short} {n}", Full = $"{names.Name} {n}" };
            }
            return memo.Flights[flight.Id];
        }

        // Whether another flight of its squadron the player has identified shows the same number (asked of the enemy's only, on their rare asks:
        // a new age step, a label found or renamed).
        private static bool Clashes(CampaignState state, Memo memo, int flightId, Entry entry)
        {
            if (entry.Label == null)
                return false;
            foreach (Contact c in state.IntelOf(state.PlayerSideId).Contacts.Values)
                if (c.Identified && c.MoverId != flightId && memo.Flights.TryGetValue(c.MoverId, out Entry e) && e.Label != null && e.SquadronId == entry.SquadronId
                    && e.Number == entry.Number)
                    return true;
            return false;
        }

        // The entries of flights neither up nor among the player's contacts dropped.
        private static void Prune(CampaignState state, Memo memo)
        {
            var keep = new HashSet<int>();
            foreach (Flight f in state.Flights)
                keep.Add(f.Id);
            foreach (int id in state.IntelOf(state.PlayerSideId).Contacts.Keys)
                keep.Add(id);
            foreach (int id in new List<int>(memo.Flights.Keys))
                if (!keep.Contains(id))
                    memo.Flights.Remove(id);
        }
    }
}
