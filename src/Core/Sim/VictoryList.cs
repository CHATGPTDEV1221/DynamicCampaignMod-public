using System;
using System.Collections.Generic;
using System.Globalization;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.4) The Victory window's pure part (UI/Strategy/VictoryPanelViewModel, WarWillPanel,
    // CampaignLogViewModel), from the state alone so the tests read what the window shows:
    // - the header's war-will figures: a side's change over the last 24 hours and its biggest cause (fog-safe: WarWillChange.CauseFor), the
    //   talks' estimate (only where the state has a weariness rate: none otherwise, never invented);
    // - the War will tab's chart: each side's hour-by-hour line in a box, the day labels, and the big events marked from the changes already
    //   logged (the rule: a change of EventAt or more either way, war weariness not; the newest MostMarks);
    // - "What moved it": the changes newest first, a weariness day of both sides at the same time one "Both" line;
    // - the bases by weight: each base's holder as a word ("held", "lost day 7", "taken by us", "held by them");
    // - the log tabs: their filters (four; Ships counts submarines too), the nations they can be filtered by, every column's order,
    //   the page's "1-40 of 112", a battle's result tag.
    // Plain loops where the window's ticks run them (the 24-hour sums, the talks); lists only where a change rebuilds them.
    internal enum LogSort
    {
        When,
        Name,
        Class,
        Where,
        Event,
        Credit,
        // (The honours table's.)
        Rank,
        Kills,
        Battles,
        // ((Q1.4: every head sorts) The honours table's weapons fired (most rounds first) and NOW (afloat first, then those lost,
        // the first lost first).
        Weapons,
        Now,
        // (The battles table's: the result, our losses in it most first.)
        Result,
        Lost,
    }

    // A log tab's kind filter (a segmented switch): all, ships (submarines too), aircraft, ashore.
    internal enum LogKind
    {
        All,
        Ships,
        Aircraft,
        Ashore,
    }

    // ((Rework Q1.4, the Q rules' perf: a text rebuilt only when an integer signature of all its inputs changes) The integers a part of a panel
    // shows, as they were the last time it was built: Begin, Add each input (rounded as shown), then Changed says whether any differs (and
    // keeps the new ones). Two arrays that grow once: nothing made on a tick that changes nothing.
    internal sealed class ViewSignature
    {
        private int[] _now = new int[16], _was = new int[16];
        private int _count, _wasCount = -1;

        public ViewSignature Begin()
        {
            _count = 0;
            return this;
        }

        public ViewSignature Add(int value)
        {
            if (_count == _now.Length)
            {
                Array.Resize(ref _now, _now.Length * 2);
                Array.Resize(ref _was, _now.Length);
            }
            _now[_count++] = value;
            return this;
        }

        public ViewSignature Add(bool value) => Add(value ? 1 : 0);
        public ViewSignature Add(long value) => Add((int)value).Add((int)(value >> 32));
        // A figure as shown: rounded to 1 / `per` (10: a tenth).
        public ViewSignature Add(double value, double per) => Add((int)Math.Round(value * per, MidpointRounding.AwayFromZero));

        // True (and the new inputs kept) when one differs from the last build's, or there was none.
        public bool Changed()
        {
            bool same = _count == _wasCount;
            for (int i = 0; same && i < _count; i++)
                same = _now[i] == _was[i];
            if (same)
                return false;
            Array.Copy(_now, _was, _count);
            _wasCount = _count;
            return true;
        }

        // The next Changed is true (a tab chosen, a filter changed: rebuilt at once).
        public void Reset() => _wasCount = -1;
    }

    internal static class VictoryList
    {
        // The chart's big events: a change of this much or more either way (war weariness not), the newest MostMarks of them.
        public const double EventAt = 5;
        public const int MostMarks = 8;
        // "What moved it" a page of ChangesPage lines; the log tabs' pages LogPage lines (CampaignLogViewModel).
        public const int ChangesPage = 20, LogPage = 40;
        // The most nations a log's filter offers (the segmented switch: All and up to three, the most frequent first).
        public const int MostNations = 3;
        // The most day labels under the chart (a long war labels every few days).
        public const int MostDayLabels = 10;

        // "7 · 14:02": the day of the war and the time, as the WHEN columns write it.
        public static string When(CampaignState state, DateTime at) => $"{WarPapers.DayOfWar(state, at)} · {at.ToString("HH:mm", CultureInfo.InvariantCulture)}";

        // ---- The header ----

        // A side's change over the last 24 hours (the changes logged since; war weariness as its daily line), its number of changes and the
        // biggest of them (null: none). No list made: the changes walked back from the newest.
        public static double Last24(CampaignState state, string sideId, out int count, out WarWillChange biggest)
        {
            count = 0;
            biggest = null;
            double sum = 0;
            DateTime since = state.Now.AddHours(-24);
            List<WarWillChange> changes = state.WarWill.Changes;
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                WarWillChange change = changes[i];
                // (Written in time order, a day's weariness at its day's end: one older than a day before the window ends the walk.)
                if (change.When < since.AddDays(-1))
                    break;
                if (change.When <= since || change.SideId != sideId || change.Amount == 0 || change.When > state.Now)
                    continue;
                sum += change.Amount;
                count++;
                if (biggest == null || Math.Abs(change.Amount) > Math.Abs(biggest.Amount))
                    biggest = change;
            }
            return sum;
        }

        // In how many days the talks open at the weariness rates now (the first side down to talksAt), or null: no rate in the state (the
        // campaign's weariness 0), the war over, or the talks open already. Weariness alone: what the war does is not foreseen.
        public static double? TalksInDays(CampaignState state, out bool oursFirst)
        {
            oursFirst = false;
            if (!WarWill.On(state) || state.Decided || WarEnding.Standing(state) != null)
                return null;
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            double ourRate = WarWill.WearinessRate(state, player), theirRate = WarWill.WearinessRate(state, enemy);
            if (!(ourRate > 1e-9) || !(theirRate > 1e-9))
                return null;
            double ours = (WarWill.Of(state, player) - WarWill.TalksAt(state)) / ourRate, theirs = (WarWill.Of(state, enemy) - WarWill.TalksAt(state)) / theirRate;
            oursFirst = ours < theirs;
            return Math.Max(0, Math.Min(ours, theirs));
        }

        // "0.5", "2", "3.4": a rate as the header writes it.
        public static string Rate(double perDay) => perDay.ToString("0.#", CultureInfo.InvariantCulture);

        // ---- The chart ----

        // A side's line in a `width` x `height` box: the hourly values (WarWillView.Hourly) with the box's two corners as moves first, so the
        // path's bounds are the whole box whatever the values (the view stretches it to its width: Stretch="Fill").
        public static string LineData(List<double> values, double width, double height, double scale)
        {
            string line = WarWillView.Line(values, width, height, scale);
            return line.Length == 0 ? "" : $"M 0,0 M {F(width)},{F(height)} {line}";
        }

        // A level across the box (the talks' line), with the same corners.
        public static string LevelData(double value, double width, double height, double scale) =>
            $"M 0,0 M {F(width)},{F(height)} {WarWillView.Level(value, width, height, scale)}";

        // Where a value falls down the box (0 at the bottom).
        public static double Y(double value, double height, double scale) => height - Math.Max(0, Math.Min(scale, value)) / scale * height;

        // A big event on the chart: where along it (0-1), which side, its height in the box, its words.
        public sealed class Mark
        {
            public double X, Y, Amount;
            public bool Ours;
            public string Label;
        }

        // The big events (EventAt or more either way, war weariness not), the newest MostMarks, oldest first; each at its hour along the
        // `hours` the chart spans (the hourly values' count less one), at its side's value after it.
        public static List<Mark> Marks(CampaignState state, int hours, double height, double scale)
        {
            var marks = new List<Mark>();
            List<WarWillChange> changes = state.WarWill.Changes;
            DateTime start = state.Definition.start;
            for (int i = changes.Count - 1; i >= 0 && marks.Count < MostMarks; i--)
            {
                WarWillChange change = changes[i];
                if (change.Kind == WarWillCause.Weariness || Math.Abs(change.Amount) < EventAt - 1e-9)
                    continue;
                double at = hours <= 0 ? 1 : Math.Max(0, Math.Min(1, (change.When - start).TotalHours / hours));
                marks.Add(new Mark { X = at, Y = Y(change.After, height, scale), Amount = change.Amount, Ours = state.IsPlayerSide(change.SideId), Label = change.CauseFor(state.PlayerSideId) });
            }
            marks.Reverse();
            return marks;
        }

        // The day labels under the chart: "day 1" at the start, then each day (every few days in a long war, at most MostDayLabels), where
        // along it (0-1) each falls.
        public static List<(double X, string Text)> DayLabels(CampaignState state, int hours)
        {
            var labels = new List<(double, string)>();
            int days = Math.Max(1, (int)Math.Ceiling(Math.Max(1, hours) / 24.0));
            int every = Math.Max(1, (int)Math.Ceiling(days / (double)MostDayLabels));
            for (int day = 0; day < days; day += every)
            {
                double x = hours <= 0 ? 0 : Math.Min(1, day * 24.0 / hours);
                // (None squeezed against the right end: its words would have no room.)
                if (day > 0 && x > 0.96)
                    break;
                labels.Add((x, $"day {WarPapers.DayOfWar(state, state.Definition.start.AddDays(day))}"));
            }
            return labels;
        }

        // ---- What moved it ----

        public sealed class Change
        {
            // The newest change of the line (its place in WarWillState.Changes, counted from the first ever: Dropped + index), for the rows.
            public int Key;
            public DateTime When;
            // 0 ours, 1 theirs, 2 both (a weariness day of both sides at once).
            public int Side;
            public string Amount, Cause;
        }

        // Every change but those of 0, newest first, as our side knows them; the weariness of both sides at the same moment one "Both" line
        // ("-3 / -2", ours first).
        public static List<Change> Changes(CampaignState state)
        {
            var lines = new List<Change>();
            List<WarWillChange> changes = state.WarWill.Changes;
            string player = state.PlayerSideId;
            for (int i = changes.Count - 1; i >= 0; i--)
            {
                WarWillChange change = changes[i];
                if (change.Amount == 0)
                    continue;
                bool ours = state.IsPlayerSide(change.SideId);
                if (change.Kind == WarWillCause.Weariness && i > 0)
                {
                    int j = i - 1;
                    while (j >= 0 && changes[j].Amount == 0)
                        j--;
                    WarWillChange other = j >= 0 ? changes[j] : null;
                    if (other != null && other.Kind == WarWillCause.Weariness && other.When == change.When && state.IsPlayerSide(other.SideId) != ours)
                    {
                        WarWillChange mine = ours ? change : other, theirs = ours ? other : change;
                        lines.Add(new Change
                        {
                            Key = state.WarWill.Dropped + i, When = change.When, Side = 2, Cause = "War weariness",
                            Amount = $"{WarWill.Signed(Math.Round(mine.Amount, 1))} / {WarWill.Signed(Math.Round(theirs.Amount, 1))}",
                        });
                        i = j;
                        continue;
                    }
                }
                lines.Add(new Change
                {
                    Key = state.WarWill.Dropped + i, When = change.When, Side = ours ? 0 : 1, Amount = WarWill.Signed(Math.Round(change.Amount, 1)), Cause = change.CauseFor(player),
                });
            }
            return lines;
        }

        // ---- The bases by weight ----

        // 0: ours held (or a base no side holds); 1: against us (ours lost, or theirs still held by them: the enemy's red); 2: good for us
        // (theirs taken).
        public static (string Text, int Tone) BaseStatus(CampaignState state, BaseDefinition b)
        {
            string player = state.PlayerSideId, holder = state.OwnerOf(b.id);
            bool home = state.IsPlayerSide(WarWill.HomeSide(state, b)), held = holder != null && state.IsPlayerSide(holder);
            if (holder == null)
                return ("unheld", 0);
            if (home && held)
                return ("held", 0);
            if (!home && !held)
                return ("held by them", 1);
            // (When it changed hands, from the change it brought: the base lost for the side that lost it.)
            string loser = home ? player : holder == player ? WarWill.HomeSide(state, b) : null;
            List<WarWillChange> changes = state.WarWill.Changes;
            for (int i = changes.Count - 1; i >= 0; i--)
                if (changes[i].BaseId == b.id && changes[i].Kind == WarWillCause.BaseLost && (loser == null || changes[i].SideId == loser))
                {
                    int day = WarPapers.DayOfWar(state, changes[i].When);
                    return home ? ($"lost day {day}", 1) : ($"taken day {day}", 2);
                }
            return home ? ("lost", 1) : ("taken by us", 2);
        }

        // ---- The log tabs ----

        public static bool Keep(RecapKind kind, LogKind filter) =>
            filter == LogKind.All || filter == LogKind.Ships && (kind == RecapKind.Ship || kind == RecapKind.Submarine)
            || filter == LogKind.Aircraft && kind == RecapKind.Aircraft || filter == LogKind.Ashore && kind == RecapKind.Land;

        // A nation as a switch writes it ("US", "Soviet", "South Korea"); its whole name in the tip (CareerRecord.NationName).
        public static string NationLabel(string nation) => (nation ?? "").Replace('_', ' ');

        // The nations of a log's lines, the most lines first (ties by name), at most MostNations; none when fewer than two (nothing to filter).
        public static List<string> Nations(IEnumerable<string> nations)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string nation in nations)
                if (!string.IsNullOrEmpty(nation))
                    counts[nation] = counts.TryGetValue(nation, out int n) ? n + 1 : 1;
            var list = new List<KeyValuePair<string, int>>(counts);
            list.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            var names = new List<string>();
            for (int i = 0; i < list.Count && i < MostNations; i++)
                names.Add(list[i].Key);
            return names.Count < 2 ? new List<string>() : names;
        }

        // A loss or kill log's lines of a kind and nation (null: any), in a column's order: When newest first, the others alphabetic, ties
        // newest first; `reversed` the other way round.
        public static List<LogEntry> Sorted(List<LogEntry> entries, LogKind kind, string nation, LogSort sort, bool reversed)
        {
            bool text = sort == LogSort.Name || sort == LogSort.Class || sort == LogSort.Where || sort == LogSort.Event || sort == LogSort.Credit;
            bool descending = text ? reversed : !reversed;
            var kept = new List<LogEntry>();
            foreach (LogEntry entry in entries)
                if (Keep(entry.Kind, kind) && (nation == null || entry.Nation == nation))
                    kept.Add(entry);
            Comparison<LogEntry> newest = (a, b) => a.When != b.When ? b.When.CompareTo(a.When) : b.Seq.CompareTo(a.Seq);
            Func<LogEntry, string> words = sort switch
            {
                LogSort.Name => e => CampaignLogs.Units(e),
                LogSort.Class => e => string.IsNullOrEmpty(e.Class) ? e.Unit ?? "" : e.Class,
                LogSort.Where => e => e.Place ?? "",
                LogSort.Event => e => e.Event ?? "",
                LogSort.Credit => e => e.Credit ?? "",
                _ => null,
            };
            if (words == null)
                kept.Sort((a, b) => descending ? newest(a, b) : -newest(a, b));
            else
                kept.Sort((a, b) =>
                {
                    int by = string.Compare(words(a), words(b), StringComparison.OrdinalIgnoreCase);
                    return by != 0 ? (descending ? -by : by) : newest(a, b);
                });
            return kept;
        }

        // The honours table's lines of a kind and nation, ranked (CampaignLogs.Ranked: most kills, then battles, then name) with each one's
        // rank, then in a column's order: Rank (and Kills) as ranked, Battles most first, Name alphabetic; `reversed` the other way round.
        public static List<(UnitHonours Honours, int Rank)> Honours(CampaignLog log, LogKind kind, string nation, LogSort sort, bool reversed)
        {
            List<UnitHonours> ranked = CampaignLogs.Ranked(log);
            var kept = new List<(UnitHonours, int)>();
            foreach (UnitHonours honours in ranked)
                if (Keep(honours.Kind, kind) && (nation == null || honours.Nation == nation))
                    kept.Add((honours, kept.Count + 1));
            Comparison<(UnitHonours Honours, int Rank)> order = sort switch
            {
                LogSort.Name => (a, b) => string.Compare(a.Honours.Name, b.Honours.Name, StringComparison.OrdinalIgnoreCase) is int c && c != 0 ? c : a.Rank.CompareTo(b.Rank),
                LogSort.Battles => (a, b) => a.Honours.Battles != b.Honours.Battles ? b.Honours.Battles.CompareTo(a.Honours.Battles) : a.Rank.CompareTo(b.Rank),
                LogSort.Class => (a, b) => string.Compare(a.Honours.Class, b.Honours.Class, StringComparison.OrdinalIgnoreCase) is int c && c != 0 ? c : a.Rank.CompareTo(b.Rank),
                LogSort.Weapons => (a, b) => Fired(a.Honours) != Fired(b.Honours) ? Fired(b.Honours).CompareTo(Fired(a.Honours)) : a.Rank.CompareTo(b.Rank),
                LogSort.Now => (a, b) => a.Honours.LostAt != b.Honours.LostAt
                    ? (a.Honours.LostAt ?? DateTime.MinValue).CompareTo(b.Honours.LostAt ?? DateTime.MinValue) : a.Rank.CompareTo(b.Rank),
                _ => (a, b) => a.Rank.CompareTo(b.Rank),
            };
            kept.Sort((a, b) => reversed ? -order(a, b) : order(a, b));
            return kept;
        }

        // The battles table's reports (ours, ReportsKept of them), of a kind (All; Ships: the battles at sea; Aircraft: the air strikes), in a
        // column's order: When newest first; Name alphabetic; Result (victories, draws, defeats, strikes); `reversed` the other way round.
        public static List<BattleReport> Battles(CampaignState state, LogKind kind, LogSort sort, bool reversed)
        {
            var kept = new List<BattleReport>();
            foreach (BattleReport report in state.Reports)
                if (report.PlayerSideId == state.PlayerSideId && report.Player != null
                    && (kind == LogKind.All || kind == LogKind.Ships && !report.IsStrike || kind == LogKind.Aircraft && report.IsStrike))
                    kept.Add(report);
            Comparison<BattleReport> newest = (a, b) => a.At != b.At ? b.At.CompareTo(a.At) : b.EngagementId.CompareTo(a.EngagementId);
            Comparison<BattleReport> order = sort switch
            {
                LogSort.Name => (a, b) => string.Compare(BattleName(a), BattleName(b), StringComparison.OrdinalIgnoreCase) is int c && c != 0 ? c : newest(a, b),
                LogSort.Result => (a, b) => ResultOrder(a) != ResultOrder(b) ? ResultOrder(a).CompareTo(ResultOrder(b)) : newest(a, b),
                LogSort.Lost => (a, b) => a.Player.LossCount != b.Player.LossCount ? b.Player.LossCount.CompareTo(a.Player.LossCount) : newest(a, b),
                _ => newest,
            };
            kept.Sort((a, b) => reversed ? -order(a, b) : order(a, b));
            return kept;
        }

        // A battle's name as the table writes it: "Air strike on Kadena", "Battle off Danjo Gunto (auto-resolved)".
        public static string BattleName(BattleReport report) =>
            report.IsStrike ? $"{(report.MissileStrike ? "Missile strike" : "Air strike")} on {report.StrikeOn ?? report.Where}"
            : report.Where + (report.AutoResolved ? " (auto-resolved)" : report.Settled != null ? " (left early)" : "");

        // Its tag: "VICTORY", "DEFEAT", "DRAW"; an air strike's "STRIKE" (no result for us).
        public static string ResultTag(BattleReport report) => report.IsStrike ? "STRIKE" : report.Outcome.ToUpperInvariant();

        // A unit's rounds fired, all weapons.
        public static int Fired(UnitHonours honours)
        {
            int n = 0;
            foreach (int count in honours.Weapons.Values)
                n += Math.Max(0, count);
            return n;
        }

        private static int ResultOrder(BattleReport report) => report.IsStrike ? 3 : report.Outcome == "Victory" ? 0 : report.Outcome == "Draw" ? 1 : 2;

        // A log's units of each kind (ships counts submarines): the header's boxes.
        public static (int Ships, int Submarines, int Aircraft, int Ashore) Units(List<LogEntry> entries)
        {
            int ships = 0, subs = 0, aircraft = 0, ashore = 0;
            foreach (LogEntry entry in entries)
                switch (entry.Kind)
                {
                    case RecapKind.Ship: ships += entry.Count; break;
                    case RecapKind.Submarine: subs += entry.Count; break;
                    case RecapKind.Aircraft: aircraft += entry.Count; break;
                    case RecapKind.Land: ashore += entry.Count; break;
                }
            return (ships, subs, aircraft, ashore);
        }

        // "1-40 of 112"; "" for none.
        public static string PageText(int page, int size, int total) =>
            total <= 0 ? "" : $"{page * size + 1}-{Math.Min(total, (page + 1) * size)} of {total}";

        // The last page a list of `total` has (0 for none).
        public static int LastPage(int total, int size) => Math.Max(0, (total - 1) / size);

        private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
