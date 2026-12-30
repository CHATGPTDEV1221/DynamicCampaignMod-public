using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q4.3) What the save list and the start screen say of a save and of a campaign, made once when a list
    // is read, from the header alone (an older save's as far as it goes).
    internal static class SaveList
    {
        // The extra fields of a header, as it saves.
        public static void Fill(CampaignSave.Header header, CampaignState state)
        {
            FillRun(header, state);
            header.Commander = PlayerCommander.Of(state) != null ? PlayerCommander.Title(state) : null;
            CommandNode post = Career.PlayerNode(state);
            header.Post = post?.Commander;
            if (state.NewRules)
            {
                header.WillOurs = WarWill.Of(state, state.PlayerSideId);
                header.WillTheirs = WarWill.Of(state, state.Definition.sides.FirstOrDefault(s => s.id != state.PlayerSideId)?.id);
            }
            header.Marks = SaveChart.Marks(state);
        }

        // The same, never failing the save it is for: a failure said, and the header as an older save's.
        public static void FillSafely(CampaignSave.Header header, CampaignState state, Action<string> warn)
        {
            try
            {
                Fill(header, state);
            }
            catch (Exception e)
            {
                header.Career = false;
                header.Commander = header.Post = header.CommanderName = null;
                header.WillOurs = header.WillTheirs = null;
                header.Marks = null;
                // (Its run kept where it can be: the game's seed alone.)
                header.Run = state != null && state.GroupSeed != 0 ? state.GroupSeed.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
                warn?.Invoke($"Save '{header.Name}': saved without the list's extras: {e.Message}");
            }
        }

        // --- (1.0.1 save-profiles) The runs of a campaign's saves ---

        // Which run a save is of: this game's seed (drawn at each new start, StartOptions' GroupSeed), Career or not, and a Career commander's name as
        // he wrote it (his title changes with each promotion). Also the run being played, for the list to open it.
        public static void FillRun(CampaignSave.Header header, CampaignState state)
        {
            header.SharedRun = state.SharedRun;
            header.Career = Career.On(state);
            header.Run = state.GroupSeed != 0 ? state.GroupSeed.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
            header.CommanderName = header.Career ? PlayerCommander.Of(state)?.Name : null;
        }

        // The run being played, as a save of it would say (null when it can't be told).
        public static CampaignSave.Header Playing(CampaignState state)
        {
            if (state == null)
                return null;
            try
            {
                var header = new CampaignSave.Header();
                FillRun(header, state);
                return header;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public enum RunKind { Career, Theatre, Old }

        // One run's saves, newest first, and what its header says.
        public sealed class Run
        {
            public string Key;
            public RunKind Kind;
            public List<SaveEntry> Saves = new List<SaveEntry>();
            public bool Playing;
            public SaveEntry Newest => Saves[0];
        }

        // The saves of a campaign by run: one Career commander's after another (the newest run first), then Theatre Commander's, then the saves from
        // 0.25. A save from before the run id (1.0) goes by the commander's name with the rank cut off, joining the one run of that name if there
        // is just one (best effort: two runs of one name merge); a Theatre Commander save so, with the one Theatre Commander run. `playing`: the run
        // being played (Playing), marked.
        public static List<Run> Runs(IEnumerable<SaveEntry> newestFirst, CampaignDefinition definition, CampaignSave.Header playing = null)
        {
            List<SaveEntry> saves = newestFirst.Where(e => e?.Header != null).ToList();
            Func<string, string> named = Unranked(definition);
            // The runs with an id: by commander's name (Career) or as Theatre Commander, to join the older saves to.
            var careerRuns = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var theatreRuns = new HashSet<string>();
            foreach (SaveEntry e in saves.Where(e => !CampaignSave.Old(e.Header) && e.Header.Run != null))
            {
                if (e.Header.SharedRun != null) continue;
                if (!e.Header.Career)
                    theatreRuns.Add(e.Header.Run);
                else if (!string.IsNullOrEmpty(e.Header.CommanderName))
                {
                    if (!careerRuns.TryGetValue(e.Header.CommanderName, out HashSet<string> runs))
                        careerRuns[e.Header.CommanderName] = runs = new HashSet<string>();
                    runs.Add(e.Header.Run);
                }
            }
            string KeyOf(CampaignSave.Header h)
            {
                if (CampaignSave.Old(h))
                    return "old";
                if (h.SharedRun != null) return "shared:" + h.SharedRun;
                if (h.Run != null)
                    return "run:" + h.Run;
                if (!h.Career)
                    return theatreRuns.Count == 1 ? "run:" + theatreRuns.First() : "theatre";
                string name = h.CommanderName ?? named(h.Commander) ?? "";
                return careerRuns.TryGetValue(name, out HashSet<string> one) && one.Count == 1 ? "run:" + one.First() : "career:" + name;
            }
            var byKey = new Dictionary<string, Run>();
            var order = new List<Run>();
            foreach (SaveEntry e in saves)
            {
                string key = KeyOf(e.Header);
                if (!byKey.TryGetValue(key, out Run run))
                {
                    byKey[key] = run = new Run { Key = key, Kind = key == "old" ? RunKind.Old : e.Header.Career ? RunKind.Career : RunKind.Theatre };
                    order.Add(run);
                }
                run.Saves.Add(e);
            }
            if (playing != null && !CampaignSave.Old(playing))
            {
                string key = KeyOf(playing);
                // (A run with no save of this version yet: its older saves by name.)
                if (!byKey.ContainsKey(key) && playing.SharedRun == null && playing.Run != null)
                    key = KeyOf(new CampaignSave.Header { Career = playing.Career, CommanderName = playing.CommanderName });
                if (byKey.TryGetValue(key, out Run run))
                    run.Playing = true;
            }
            // (Each list newest first, so the runs come in their newest saves' order within a kind.)
            return order.Where(r => r.Kind == RunKind.Career).Concat(order.Where(r => r.Kind == RunKind.Theatre)).Concat(order.Where(r => r.Kind == RunKind.Old)).ToList();
        }

        // A header's words: "Career · James Harlan", "Theatre Commander", "From 0.25".
        public static string RunName(Run run, CampaignDefinition definition)
        {
            if (run.Kind == RunKind.Old)
                return "From 0.25";
            if (run.Kind == RunKind.Theatre)
                return run.Newest.Header.SharedRun is string id ? "Shared campaign · " + CampaignSlots.Label(id) : "Theatre Commander";
            CampaignSave.Header h = run.Saves.Select(s => s.Header).FirstOrDefault(x => !string.IsNullOrEmpty(x.CommanderName)) ?? run.Newest.Header;
            string name = !string.IsNullOrEmpty(h.CommanderName) ? h.CommanderName : Unranked(definition)(h.Commander);
            return $"Career · {(string.IsNullOrWhiteSpace(name) ? PlayerCommander.Unnamed : name)}";
        }

        // And the rest of the line: "Commodore, TG 72.1 · 3 saves · last today 14:20", "day 15 · 1 save · last 18 Nov 22:40", "can't be loaded · 1 save".
        public static string RunLine(Run run, CampaignDefinition definition, DateTime now)
        {
            CampaignSave.Header h = run.Newest.Header;
            string count = run.Saves.Count == 1 ? "1 save" : $"{run.Saves.Count:N0} saves";
            string last = $"last {When(h.SavedAt, now)}";
            return run.Kind switch
            {
                RunKind.Old => $"{OldLine.Replace("0.25 save, ", "")} · {count}",
                RunKind.Theatre => $"day {Day(h, definition)} · {count} · {last}",
                _ => $"{(string.IsNullOrEmpty(h.Post) ? h.Rank : $"{h.Rank}, {h.Post}")} · {count} · {last}",
            };
        }

        // A 1.0 save's commander title with the rank cut off ("Capt. James Harlan" → "James Harlan"): the longest of the campaign's and its navies'
        // rank names (long and short) it starts with. Null for none.
        private static Func<string, string> Unranked(CampaignDefinition definition)
        {
            List<string> ranks = null;
            return title =>
            {
                if (string.IsNullOrWhiteSpace(title))
                    return null;
                if (ranks == null)
                {
                    var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (List<RankDefinition> side in definition?.ranks?.Values ?? Enumerable.Empty<List<RankDefinition>>())
                        foreach (RankDefinition r in side.Where(r => !string.IsNullOrEmpty(r?.name)))
                        {
                            all.Add(r.name);
                            all.Add(PlayerCommander.ShortOf(r.name));
                        }
                    foreach (NavyDefinition navy in definition?.commanders?.navies ?? new List<NavyDefinition>())
                    {
                        foreach (string r in navy.ranks?.Values ?? Enumerable.Empty<string>())
                            all.Add(r);
                        foreach (EraRanksDefinition era in navy.eraRanks ?? new List<EraRanksDefinition>())
                            foreach (string r in era.ranks?.Values ?? Enumerable.Empty<string>())
                                all.Add(r);
                    }
                    foreach (string r in new[] { "Captain", "Commodore", "Rear Admiral", "Vice Admiral", "Admiral", "Fleet Admiral", "Adm.", "FADM" })
                        all.Add(r);
                    ranks = all.Where(r => !string.IsNullOrWhiteSpace(r)).OrderByDescending(r => r.Length).ToList();
                }
                string t = title.Trim();
                foreach (string rank in ranks)
                    if (t.Length > rank.Length + 1 && t.StartsWith(rank + " ", StringComparison.OrdinalIgnoreCase))
                        return t.Substring(rank.Length + 1).Trim();
                return t;
            };
        }

        // A save of this campaign (an older one may name none): another's is shown by its header's name, with no day and no chart of ours.
        public static bool Ours(CampaignSave.Header header, CampaignDefinition definition) => string.IsNullOrEmpty(header.CampaignId) || definition.IsCampaign(header.CampaignId);

        public static string CampaignName(CampaignSave.Header header, CampaignDefinition definition) =>
            CampaignDefinition.WithoutPrefix(Ours(header, definition) || string.IsNullOrEmpty(header.CampaignName) ? definition.name : header.CampaignName);

        // The day of the war at a save's time (the top bar's "DAY 7": WarPapers.DayOfWar).
        public static int Day(CampaignSave.Header header, CampaignDefinition definition) => (int)Math.Floor(Math.Max(0, (header.CampaignTime - definition.start).TotalDays)) + 1;

        // "Autosave · before the battle off Tsushima, 8 Jun 1985": the word once, then what kind; a named save its name.
        public static string Name(CampaignSave.Header header)
        {
            string name = header.Name ?? "";
            if (!header.Autosave)
                return name;
            const string word = "Autosave";
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(word.Length).TrimStart(',', ' ');
            return name.Length == 0 ? word : $"{word} · {name}";
        }

        // A row's one line: "East Asia 1985 · day 8 · Commodore · 1,240 points". ((1.0.1 oldSavesGrey) A 0.25 save's says so in place of the
        // campaign and day: "0.25 save, can't be loaded · Captain · 980 points".)
        // ((1.0.1 save-profiles) This campaign's without its name, which the list's context and the run's header give: "day 8 · Commodore · 1,240
        // points"; another campaign's keeps its own.)
        public static string Line(CampaignSave.Header header, CampaignDefinition definition) => CampaignSave.Old(header)
            ? $"{OldLine} · {header.Rank} · {header.Points:N0} points"
            : Ours(header, definition)
            ? $"day {Day(header, definition)} · {header.Rank} · {header.Points:N0} points"
            : $"{CampaignName(header, definition)} · {header.Rank} · {header.Points:N0} points";

        // ((1.0.1 oldSavesGrey) A 0.25 save: its row's words, and why under the selected one's details.)
        public const string OldLine = "0.25 save, can't be loaded";
        public const string OldReason = "Saved by DCM 0.25: this version can't load it. Delete it, or keep it for 0.25.";

        // The start screen's box with no save to continue: "No save of this campaign yet." and, with 0.25 saves there, how many can't be loaded.
        public static string NoSave(int old) => old <= 0 ? "No save of this campaign yet."
            : $"No save of this campaign yet. {(old == 1 ? "1 save" : $"{old:N0} saves")} from 0.25 can't be loaded.";

        // "today 14:20", "2 Nov 21:10", another year's with its year.
        public static string When(DateTime saved, DateTime now) =>
            saved.Date == now.Date ? $"today {saved:HH:mm}" : saved.Year == now.Year ? $"{saved:d MMM HH:mm}" : $"{saved:d MMM yyyy HH:mm}";

        // The start screen's CONTINUE line: "Career · Cdre Quinlan · day 7"; an older save's its name and day.
        public static string Continue(CampaignSave.Header header, CampaignDefinition definition)
        {
            string who = header.Commander == null ? Name(header) : $"{(header.Career ? "Career" : "Theatre Commander")} · {header.Commander}";
            return $"{who} · day {Day(header, definition)}";
        }

        // The whole of it, on hover: the name, the date, the rank.
        public static string ContinueTip(CampaignSave.Header header) => $"{Name(header)}\n{TimeText.Dated(header.CampaignTime)} · {header.Rank}";

        // The detail's command: "Cdre Quinlan · TG 8", "Cdre Quinlan", an older save's rank.
        public static string Command(CampaignSave.Header header) =>
            header.Commander == null ? header.Rank : string.IsNullOrEmpty(header.Post) ? header.Commander : $"{header.Commander} · {header.Post}";

        // "ours 80 · theirs 31"; null without (classic rules, an older save).
        public static string Will(CampaignSave.Header header) =>
            header.WillOurs is double ours && header.WillTheirs is double theirs ? $"ours {WarWill.Shown(ours)} · theirs {WarWill.Shown(theirs)}" : null;

        // --- The start screen's boxes ---

        // The ships of a surface force's units: "ini x4", "ini x2 named A; B", "ini".
        private static int Count(string unit)
        {
            string[] words = (unit ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length > 1 && words[1].StartsWith("x", StringComparison.OrdinalIgnoreCase) && int.TryParse(words[1].Substring(1), out int count) ? count : 1;
        }

        private static string Ini(string unit) => (unit ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

        public static int Ships(CampaignDefinition definition, string sideId) =>
            definition.forces.Where(f => f.side == sideId && f.type == ForceType.Surface).SelectMany(f => f.units).Sum(Count);

        // "Korea, Taiwan": the land fronts' names.
        public static string Fronts(CampaignDefinition definition) => string.Join(", ", definition.Regions.Select(r => r.name));

        // A ship class of the side's forces at the start, the first whose unit file names `kind`, else its first ship; null with none.
        public static string ShipOf(CampaignDefinition definition, string sideId, params string[] kinds)
        {
            List<string> ships = definition.forces.Where(f => f.side == sideId && f.type == ForceType.Surface).SelectMany(f => f.units).Select(Ini).Where(u => u != null).ToList();
            foreach (string kind in kinds)
                if (ships.FirstOrDefault(u => u.IndexOf(kind, StringComparison.OrdinalIgnoreCase) >= 0) is string found)
                    return found;
            return ships.FirstOrDefault();
        }
    }
}
