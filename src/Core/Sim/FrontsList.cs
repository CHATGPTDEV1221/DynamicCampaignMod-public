using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.5) One of our corps in a row of the Fronts window: its counter (FrontCorps.Groups: mark, type, count, name, figures), its
    // posture (the most of its divisions by size; cut off when every one is), its cells of front, and when its last division was cut off.)
    internal sealed class FrontsCorpsLine
    {
        public CorpsCounter Counter;
        public CorpsPosture Posture;
        public int Cells;
    }

    // A rail node that feeds one of our fronts: held, cut by a strike (repaired at its time), or held by the enemy.
    internal enum FrontsRailState
    {
        Held,
        Struck,
        Enemy,
    }

    internal sealed class FrontsRailLine
    {
        public int Node;
        public string Name, Kind;
        public FrontsRailState State;
    }

    // One line of a row's last 24 hours: when, what, and whether it went our way (a dot in our blue, else the enemy's red).
    internal sealed class FrontsEvent
    {
        public DateTime When;
        public string Text;
        public bool Good;
    }

    // One of the detail's figure boxes.
    internal sealed class FrontsFigure
    {
        public string Key, Value, Sub, Tip;
        public bool Warn;
    }

    // One row of the Fronts window: a front fighting, or one of our beachheads not yet linked to our ground by land (package I keeps them apart,
    // FrontState.Beachheads, until then). What the row and the detail on its right show; texts on a clock (the threats' countdowns, the rail's
    // repair hours) are the view model's, from Threats and the rail lines.
    internal sealed class FrontsEntry
    {
        public string Key, FrontId, Name, Sub, Line;
        public bool Beach, Established;
        public string OurNation, TheirNation;
        public int Ours, Theirs, Contact;
        public double Share;
        public string Holds, HoldsTip;
        public readonly List<BaseThreat> Threats = new List<BaseThreat>();
        public readonly List<FrontsCorpsLine> Corps = new List<FrontsCorpsLine>();
        // The enemy as the fog lets us see him: how many of his divisions are seen, the counter's mark, size (a band; exact with the fog off),
        // its type, seen only by our recce (dashed), the words, his formations we have named.
        public int EnemySeen;
        public string EnemyMark, EnemyCount, EnemyType, EnemyText, Identified;
        public bool EnemySpotted;
        public string OurSupply, Feed, FeedTip, TheirSupply;
        public bool FeedWarn, RailNote;
        // Our supply there (0-1).
        public double Supply;
        public readonly List<FrontsEvent> Events = new List<FrontsEvent>();
        public string Tally;
        public GeoPoint Centre;
        public readonly List<FrontsFigure> Figures = new List<FrontsFigure>();
        public readonly List<FrontsRailLine> Rail = new List<FrontsRailLine>();
        public string OverBeach, LinkLine;
        // ((Rework P7, package U) An enemy beachhead's row (Key "e:<cell>"): the enemy's forces first, his port
        // threatened in red (EnemyThreat), "Cut that lane at sea and it starves" in amber (CutLine); its detail's ASHORE and WHAT WE HAVE NEAR IT
        // lines (text, state), in place of our corps.)
        public bool EnemyBeach;
        public string EnemyThreat, CutLine;
        public readonly List<(string Text, string State)> AshoreLines = new List<(string, string)>(), NearLines = new List<(string, string)>();
        // ((Rework G7) Its headquarters and training strike effects running: LandSites.FrontLines.)
        // ((Rework G10) And a blockaded coast, and reserves hit.)
        public List<string> StrikeLines = new List<string>();
        // ((Rework G10) While a squadron counts there under an order: the row's line, and the detail's section; null: none.)
        public string AirLine;
        public FrontsAir Air;
        // A signature of everything above but the texts on a clock (the view model fills a row again only when it changes).
        public int Hash;
    }

    // ((Rework G10) The detail's AIR SUPPORT: its two figures and each squadron on the front.)
    internal sealed class FrontsAir
    {
        public string Share, Aircraft, Days, Due;
        public readonly List<(string Unit, string What, string Doing)> Squadrons = new List<(string, string, string)>();
    }

    // The Fronts window's whole content at one moment (FrontsList.Build).
    internal sealed class FrontsWindowData
    {
        public bool On;
        public string Context;
        public readonly List<FrontsEntry> Rows = new List<FrontsEntry>();
        public string Quiet;
        // The header's KPIs: our divisions and those cut off (where the first is), the cells taken and lost in 24 h, our lowest supply and
        // where, the rail (our nodes cut by a strike, the soonest repaired first), the beachheads.
        public int OurDivisions, CutOff;
        public string CutOffNear;
        public int Taken, Lost;
        public FrontsEntry Lowest;
        public bool RailOn;
        public readonly List<int> RailCuts = new List<int>();
        public int Beachheads, Established;
        public string BeachSub;
        // ((Rework P7, package U, view 6) The enemy's beachheads his side sees (EnemyBeachheads.Marks): the header's warning figure.)
        public int EnemyBeachheads;
        public string EnemyBeachSub;
        // When the next line leaves a row's last 24 hours (the window built again then).
        public DateTime Expires = DateTime.MaxValue;
    }

    // ((Rework Q1.5) The Fronts window's content, pure and tested
    // (tests/UI.Tests FrontsViewModelTests): FrontReadout's fronts in their order (a base of ours threatened first, then the largest fighting)
    // with each one's holdings, our corps as the map draws them (FrontCorps.Groups over what the fog shows, FrontCounters.Visible), the enemy
    // as one counter of what we see of him (a size band, his formations named once identified: never more than the map's fog lets the map
    // show), our supply and what feeds it (the rail's cut, else the sea lanes and overland), his supply as a word, the last 24 hours; each of our
    // beachheads not yet linked a row of its own (its ground the land group its cell is in, its line over the beach, the port it pushes for).
    // LINQ throughout: built only when an input changes (FrontsViewModel's signature).
    internal static class FrontsList
    {
        // A row's counters at most (the rest "+n more"; the detail lists them all), its last-24-hours lines, the detail's rail nodes.
        public const int MostCounters = 6, MostEvents = 3, MostRail = 6;
        // (The corps card's amber rule: a supply under it a warning.)
        public const double SupplyWarnBelow = 0.7;

        private static string Cells(int n) => n == 1 ? "1 cell" : $"{n} cells";

        private static int Percent(double share) => (int)Math.Round(100 * Math.Max(0, Math.Min(1, share)));

        public static FrontsWindowData Build(CampaignSim sim, string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            var data = new FrontsWindowData();
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            int day = WarPapers.DayOfWar(state, state.Now);
            if (fronts == null || !fronts.On)
            {
                data.Context = "No land war in this campaign (an older save, or a campaign without land)";
                return data;
            }
            data.On = true;
            fronts.Battle?.Prepare(theatres: false);
            string enemy = state.Definition.sides.Select(s => s.id).FirstOrDefault(s => s != viewer);
            int me = fronts.SideIndex(viewer);
            FrontReadout.FrontsView view = FrontReadout.Fronts(sim, viewer, recce);
            List<CounterUnit> seen = sim.GuestCounters ?? FrontCounters.Visible(state, fronts, viewer, recce);
            DateTime since = state.Now.AddHours(-FrontReadout.RecentHours);

            // Our beachheads not yet linked, each with its ground (its cell's land group).
            var beaches = new List<(Beachhead Head, LandCell Cell, HashSet<int> Ground)>();
            foreach (Beachhead head in state.Fronts.Beachheads)
            {
                // ((1.0.3, C4) A supply harbour once its group unloads there (Invasions.Shown), as the map marks it.)
                if (head.SideId != viewer || fronts.Map.Cell(head.CellId) is not LandCell cell || fronts.OwnerOf(cell) != viewer || !Invasions.Shown(state, head)
                    || fronts.BeachheadSupply(head).Linked)
                    continue;
                beaches.Add((head, cell, Ground(fronts, cell.Index)));
            }
            // ((1.0.3, C4) A supply harbour's pocket is our own ground cut off, not a landing's: it stays the front's (its row
            // kept, its ground counted there); the harbour has a row of its own beside it.)
            var inBeach = new HashSet<int>(beaches.Where(b => !b.Head.Harbour).SelectMany(b => b.Ground));

            var placed = new HashSet<string>(StringComparer.Ordinal);
            foreach (FrontReadout.FrontRow row in view.Fighting)
            {
                if (fronts.Key(row.Id) is not LandFronts.FrontKey key)
                    continue;
                var here = beaches.Where(b => fronts.FrontOf(b.Cell) == row.Id).ToList();
                int beachCells = inBeach.Count(i => fronts.KeyOf[i] == key.Index);
                // (Our ground there only our beachheads': they stand for the front, its threats with the first of them.)
                bool beachesOnly = row.Ours > 0 && row.Ours == beachCells && here.Any(b => !b.Head.Harbour);
                if (beachesOnly)
                    here = here.OrderBy(b => b.Head.Harbour ? 1 : 0).ToList();
                if (!beachesOnly)
                    data.Rows.Add(Front(sim, row, key, viewer, enemy, seen, inBeach, since, data));
                bool first = true;
                foreach (var (head, cell, ground) in here)
                {
                    FrontsEntry entry = Beach(sim, head, cell, ground, viewer, enemy, seen, since, data);
                    if (beachesOnly && first)
                    {
                        entry.Threats.AddRange(state.Fronts.Threats.Where(t => t.SideId == viewer && t.FrontId == row.Id).OrderBy(t => t.Deadline).ThenBy(t => t.BaseId, StringComparer.Ordinal));
                        // ((Rework G10) Its front's effects with it too.)
                        Effects(sim, entry, row.Id, viewer);
                    }
                    data.Rows.Add(entry);
                    placed.Add(entry.Key);
                    first = false;
                }
            }
            foreach (var (head, cell, ground) in beaches.Where(b => !placed.Contains("b:" + b.Head.CellId)))
                data.Rows.Add(Beach(sim, head, cell, ground, viewer, enemy, seen, since, data));
            // ((Rework P7, package U) The enemy's beachheads his side sees, each a row at the top (the most pressing).)
            var enemyMarks = sim.GuestEnemyBeaches ?? EnemyBeachheads.Marks(sim, viewer, recce);
            var listed = new List<EnemyBeachMark>();
            foreach (var mark in enemyMarks)
            {
                if (mark.State == EnemyBeachState.Battle || fronts.Map.Cell(mark.CellId) is not LandCell cell) continue;
                var head = state.Fronts.Beachheads.FirstOrDefault(h => h.CellId == mark.CellId && h.SideId != viewer);
                data.Rows.Insert(listed.Count, EnemyBeach(sim, head, cell, mark, viewer, seen, since, data));
                listed.Add(mark);
            }
            data.EnemyBeachheads = listed.Count;
            if (listed.Count == 1)
                data.EnemyBeachSub = $"{EnemyStateWord(listed[0].State)} · {listed[0].Place}";
            else if (listed.Count > 1)
                data.EnemyBeachSub = $"{listed.Count(l => l.State != EnemyBeachState.Unloading)} established, {listed.Count(l => l.State == EnemyBeachState.Unloading)} unloading";
            foreach (FrontsEntry entry in data.Rows)
                entry.Hash = HashOf(entry);

            data.Quiet = view.Quiet.Count == 0 ? "" : string.Join(" · ", view.Quiet);
            data.Context = view.Fighting.Count == 0 && data.Rows.Count == 0 ? $"The land war · day {day} · no fighting on land now" : $"The land war · day {day} · the most pressing first";
            // ((Rework G7) "2 strike effects running", gone when the last ends.)
            if ((sim.GuestFronts == null ? LandSites.RunningText(state, viewer) : sim.GuestFronts.StrikeSummary) is string running)
                data.Context += $" · {running}";

            // The KPIs.
            DivisionState firstCut = null;
            foreach (DivisionState d in state.Fronts.Divisions)
            {
                if (d.SideId != viewer || fronts.Map.Cell(d.CellId) is not LandCell)
                    continue;
                data.OurDivisions++;
                if (state.Fronts.Corps.CutOffSince.ContainsKey(d.Id) || sim.Corps.InPocket(d))
                {
                    data.CutOff++;
                    firstCut ??= d;
                }
            }
            data.CutOffNear = firstCut != null ? Invasions.At(sim.FrontOutcomes.PlaceName(fronts.Map.Cell(firstCut.CellId))) : null;
            foreach (FrontTally t in state.Fronts.Tallies)
            {
                if (t.Hour.AddHours(1) <= since)
                    continue;
                // ((Q1.5) Every front's tallies, the quiet ones' too: the KPI built again as one leaves the 24 h.)
                Expire(data, t.Hour.AddHours(1 + FrontReadout.RecentHours));
                if (t.SideId == viewer)
                    data.Taken += t.Cells;
                else
                    data.Lost += t.Cells;
            }
            data.Lowest = data.Rows.Where(r => r.Ours > 0).OrderBy(r => Percent(r.Supply)).ThenBy(r => data.Rows.IndexOf(r)).FirstOrDefault();
            LandRail rail = fronts.Rail;
            data.RailOn = rail != null && rail.On;
            if (data.RailOn)
                data.RailCuts.AddRange(Enumerable.Range(0, rail.Nodes.Count).Where(n => rail.RepairedAt(n) != null && rail.NodeCell[n] >= 0 && fronts.Owner[rail.NodeCell[n]] == me)
                                           .OrderBy(n => rail.RepairedAt(n).Value).ThenBy(n => rail.Nodes[n].id, StringComparer.Ordinal));
            // ((1.0.3, C4) The Beachheads figure counts landings only: a supply harbour has its row, not a place in it.)
            var landings = beaches.Where(b => !b.Head.Harbour).ToList();
            data.Beachheads = landings.Count;
            data.Established = landings.Count(b => b.Head.Established);
            if (landings.Count == 1)
            {
                Beachhead head = landings[0].Head;
                data.BeachSub = $"{(head.Established ? "established" : "unloading")} · {(state.Base(head.Aim)?.name is string aim ? aim : head.Name)}";
            }
            else if (landings.Count > 1)
                data.BeachSub = $"{data.Established} established, {landings.Count - data.Established} unloading";
            return data;
        }

        // A cell's land group of its holder (its cells by index): a beachhead's ground.
        private static HashSet<int> Ground(LandFronts fronts, int i)
        {
            fronts.Relabel();
            var ground = new HashSet<int>();
            int g = fronts.Comp[i];
            if (g < 0)
                return ground;
            byte side = fronts.Owner[i];
            foreach (int m in fronts.Groups[g].Members)
                if (fronts.Comp[m] == g && fronts.Owner[m] == side)
                    ground.Add(m);
            ground.Add(i);
            return ground;
        }

        // ---- A front ----

        private static FrontsEntry Front(CampaignSim sim, FrontReadout.FrontRow row, LandFronts.FrontKey key, string viewer, string enemy, List<CounterUnit> seen,
                                         HashSet<int> inBeach, DateTime since, FrontsWindowData data)
        {
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            var e = new FrontsEntry { Key = "f:" + row.Id, FrontId = row.Id, Name = row.Name, Ours = row.Ours, Theirs = row.Theirs, Contact = row.Contact, Share = row.Share, Centre = row.Centre };
            List<string> stretches = fronts.StretchNames(row.Id);
            LandFrontState standing = state.Fronts.Front(row.Id);
            e.Sub = stretches.Count >= 2 ? $"{stretches.Count} stretches · {string.Join(" · ", stretches)}"
                : standing?.Open == true ? $"fighting since day {WarPapers.DayOfWar(state, standing.OpenedAt)}" : "";
            e.Line = e.Sub;
            e.Holds = $"ours {Percent(e.Share)} % · {Cells(e.Ours)} · {e.Contact} on the line";
            e.HoldsTip = $"Who holds the {row.Name}'s {e.Ours + e.Theirs} cells: ours {e.Ours} (blue), the enemy's {e.Theirs} (red); {e.Contact} of them on the line";
            Effects(sim, e, row.Id, viewer);
            e.Threats.AddRange(state.Fronts.Threats.Where(t => t.SideId == viewer && t.FrontId == row.Id).OrderBy(t => t.Deadline).ThenBy(t => t.BaseId, StringComparer.Ordinal));
            bool InFront(CounterUnit u) => fronts.Map.Cell(u.CellId) is LandCell c && fronts.KeyOf[c.Index] == key.Index;
            List<CounterUnit> ours = seen.Where(u => u.Ours && InFront(u) && !inBeach.Contains(fronts.Map.Cell(u.CellId).Index)).ToList();
            List<CounterUnit> theirs = seen.Where(u => !u.Ours && InFront(u)).ToList();
            Corps(sim, e, ours, viewer);
            Enemy(sim, e, theirs, viewer);
            e.OurNation = MostNation(seen.Where(u => u.Ours && InFront(u)));
            var shown = sim.GuestFronts != null && sim.GuestFronts.Lines.TryGetValue(row.Id, out var read) ? read : null;
            e.Supply = shown?.Supply ?? fronts.Battle?.SupplyOf(row.Id, viewer) ?? 0;
            e.OurSupply = $"Ours: supply {row.OurSupply}";
            e.FeedTip = $"Fed by: {row.OurFeed}";
            if ((shown != null ? shown.Rail : FrontReadout.RailNote(fronts, row.Id, viewer)) is string note)
            {
                e.Feed = note;
                e.FeedWarn = e.RailNote = true;
            }
            else
                e.Feed = shown?.OurFeed ?? FrontReadout.Feed(sim, fronts.SupplySources(key.Cells.Where(i => fronts.Contact[i]), viewer), viewer, exact: true);
            e.TheirSupply = $"The enemy's: supply {row.TheirSupply}";
            Events(state, e, viewer, ev => ev.FrontId == row.Id, since, data);
            AircraftOver(sim, e, row.Id, viewer);
            int took = state.Fronts.CellsTaken(row.Id, viewer, since), lost = state.Fronts.CellsTaken(row.Id, enemy, since);
            if (took > 0 || lost > 0)
            {
                e.Tally = $"{Cells(took)} taken by us, {Cells(lost)} by the enemy";
                foreach (FrontTally t in state.Fronts.Tallies)
                    if (t.FrontId == row.Id && t.Hour.AddHours(1) > since)
                        Expire(data, t.Hour.AddHours(1 + FrontReadout.RecentHours));
            }
            e.Figures.Add(new FrontsFigure
            {
                Key = "Holds", Value = $"{Percent(e.Share)} %", Sub = $"{e.Ours} of {e.Ours + e.Theirs} cells", Tip = e.HoldsTip,
            });
            e.Figures.Add(new FrontsFigure
            {
                Key = "On the line", Value = Cells(e.Contact), Sub = took > 0 || lost > 0 ? $"{took} taken, {lost} lost in 24 h" : "no change in 24 h",
                Tip = "The front's cells next to the enemy's, and the cells each side took there in the last 24 hours",
            });
            e.Figures.Add(new FrontsFigure
            {
                Key = "Supply", Value = $"{Percent(e.Supply)} %", Sub = FrontReadout.PostureWord(shown?.Posture ?? fronts.Battle?.PostureOf(row.Id, viewer) ?? FrontPosture.Hold),
                Warn = e.Supply < SupplyWarnBelow, Tip = "Our supply on the front as the fighting weighs it, and our posture there",
            });
            RailLines(sim, e, key, viewer);
            return e;
        }

        // ---- What weakens the enemy on a front ----

        // ((Rework G10) A front's effects running, in this order: air support (its figure, while an order runs and aircraft count), a blockaded coast, the strikes' (a reserve hit,
        // a headquarters, a training centre). Air support has a section of its own in the detail, so no line under STRIKE EFFECTS. Never the enemy's live numbers: only what is being done to him.
        internal static List<string> StrikeLines(CampaignState state, string frontId, string viewer) =>
            state.Fronts.Effects.Where(x => x.Kind == FrontEffects.Coast && x.FrontId == frontId && x.SideId != viewer && x.Until > state.Now)
                .OrderBy(x => x.Until).ThenBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => $"{state.Base(x.Key)?.name ?? x.Key} blockaded: enemy divisions on 150 nm of this coast at half-supply strength until {TimeText.Day(x.Until)}.")
                .Concat(LandSites.FrontLines(state, frontId, viewer)).ToList();

        private static void Effects(CampaignSim sim, FrontsEntry e, string frontId, string viewer)
        {
            CampaignState state = sim.State;
            if (sim.GuestFronts == null) e.StrikeLines = StrikeLines(state, frontId, viewer);
            else if (sim.GuestFronts.Effects.TryGetValue(frontId, out var effect)) e.StrikeLines = effect.Strikes.ToList();
            FrontSupports supports = sim.Supports;
            if (supports?.OrderOn(viewer, frontId) is not AdmiraltyOrder order)
                return;
            List<FrontSupport> squadrons = state.FrontSupports.Where(s => s.FrontId == frontId).OrderBy(s => s.Id).ToList();
            int over = Math.Min(FrontEffects.AirFull, supports.AircraftOver(viewer, frontId));
            if (over == 0 && squadrons.Count == 0)
                return;
            // (A squadron assigned, none there yet: no "−0 %".)
            string share = over > 0 ? $"−{100 * FrontEffects.AirShare(over):0} %" : "0 %";
            if (over > 0)
                e.AirLine = $"Air support: {over} aircraft, the enemy here at {share} attack and defence.";
            e.Air = new FrontsAir { Share = share, Aircraft = $"{over} of {FrontEffects.AirFull} aircraft", Days = $"{Math.Min(order.Progress, order.Required):0} of {order.Required}", Due = $"order due {TimeText.Day(order.Deadline)}" };
            foreach (FrontSupport squadron in squadrons)
                e.Air.Squadrons.Add((supports.UnitName(squadron), supports.WhatFlies(squadron), supports.StatusWord(squadron)));
        }

        // (The row's last 24 hours: when aircraft were last over the front, where it falls among the newest first.)
        private static void AircraftOver(CampaignSim sim, FrontsEntry e, string frontId, string viewer)
        {
            DateTime when;
            if (sim.GuestFronts != null)
            {
                if (!sim.GuestFronts.Effects.TryGetValue(frontId, out var effect) || effect.LastArrival is not DateTime arrival) return;
                when = arrival;
            }
            else
            {
                DateTime until = default;
                foreach (FrontEffect x in sim.State.Fronts.Effects)
                    if (x.Kind == FrontEffects.Air && x.FrontId == frontId && x.SideId != viewer && x.Until > sim.State.Now && x.Until > until)
                        until = x.Until;
                if (until == default) return;
                when = until.AddHours(-FrontSupports.EffectHours);
            }
            var line = new FrontsEvent { When = when, Text = "Aircraft over the front", Good = true };
            int at = e.Events.FindIndex(ev => ev.When <= line.When);
            e.Events.Insert(at < 0 ? e.Events.Count : at, line);
            if (e.Events.Count > MostEvents)
                e.Events.RemoveAt(e.Events.Count - 1);
        }

        // ---- A beachhead ----

        private static FrontsEntry Beach(CampaignSim sim, Beachhead head, LandCell cell, HashSet<int> ground, string viewer, string enemy, List<CounterUnit> seen, DateTime since,
                                         FrontsWindowData data)
        {
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            string frontId = fronts.FrontOf(cell), frontName = fronts.FrontName(frontId);
            if (!frontName.EndsWith("front", StringComparison.OrdinalIgnoreCase))
                frontName += " front";
            var e = new FrontsEntry
            {
                Key = "b:" + head.CellId, FrontId = frontId, Beach = true, Established = head.Established, Centre = cell.Centre,
                Name = head.Harbour ? $"Supply harbour {Invasions.At(head.Name)}" : $"Beachhead {Invasions.At(head.Name)}",
                Ours = ground.Count, Contact = ground.Count(i => fronts.Contact[i]),
            };
            int total = Math.Max(1, fronts.HeldIn(frontId, viewer) + fronts.HeldIn(frontId, enemy));
            e.Theirs = Math.Max(0, total - e.Ours);
            e.Share = (double)e.Ours / total;
            int landed = WarPapers.DayOfWar(state, head.LandedAt);
            // ((1.0.3, C4: harbour words throughout) A supply harbour's row: "set up" for "landed", "over the shore", its
            // ships for landing ships, no port it pushes for: it ends when the land is lost or a port links up.)
            bool harbour = head.Harbour;
            string landedWord = harbour ? (head.Established ? "set up" : "unloading since") : "landed";
            string over = harbour ? "over the shore" : "over the beach", ships = harbour ? "its ships" : "landing ships";
            e.Sub = harbour ? (head.Established ? $"set up day {landed} · supplying the pocket" : $"unloading since day {landed}")
                : $"{landedWord} day {landed} · {(head.Established ? "established" : "unloading")}";
            BaseDefinition aim = state.Base(head.Aim);
            e.Holds = $"ours {Percent(e.Share)} % · {Cells(e.Ours)} · {(head.Harbour ? "until the land is lost or a port links up" : aim != null ? $"pushes for {aim.name}" : "no enemy port on its land")}";
            e.HoldsTip = $"Its ground, {Cells(e.Ours)}, of the {frontName}'s {total}; {e.Contact} of them on the line";
            e.Line = $"On the {frontName}, {landedWord} {TimeText.At(head.LandedAt, state.Now)}";
            var near = new HashSet<int>(ground);
            foreach (int i in ground)
                foreach (int x in fronts.Next[i])
                    near.Add(x);
            bool On(CounterUnit u, HashSet<int> cells) => fronts.Map.Cell(u.CellId) is LandCell c && cells.Contains(c.Index);
            List<CounterUnit> ours = seen.Where(u => u.Ours && On(u, ground)).ToList();
            List<CounterUnit> theirs = seen.Where(u => !u.Ours && On(u, near)).ToList();
            Corps(sim, e, ours, viewer);
            Enemy(sim, e, theirs, viewer);
            e.OurNation = MostNation(ours);
            e.Supply = fronts.SupplyAt(cell, viewer);
            var (port, value) = fronts.BeachLine(head);
            SupplyLane lane = port != null ? sim.Lanes?.Network?.LanesOf(viewer).FirstOrDefault(l => l.ToId == port.id) : null;
            string from = lane != null ? state.Base(lane.FromId)?.name ?? lane.FromId : null;
            int share = (int)Math.Round(100 * LandFronts.BeachShare);
            e.FeedWarn = true;
            if (!head.Established)
            {
                e.OurSupply = harbour ? "Ours: no supply yet, unloading off the coast" : "Ours: no supply yet, unloading over the beach";
                e.Feed = $"no supply until {ships} have unloaded there {Invasions.BeachUnloadHours:0} h";
                e.OverBeach = (harbour ? $"Not set up yet: no supply reaches the pocket until its ships have unloaded off the coast {Invasions.HarbourUnloadHours:0} h. "
                                  : $"Not established yet: no supply reaches it until landing ships have unloaded over the beach {Invasions.BeachUnloadHours:0} h. ")
                              + (port != null ? $"Its line will then run from {port.name}, at {share} % of its lane's quality." : "No port of ours with a sea lane is left to feed it.");
            }
            else if (port != null && value > 0)
            {
                e.OurSupply = $"Ours: supply {Percent(e.Supply)} % {over}";
                e.Feed = $"from {port.name}, {share} % of its lane's quality";
                e.OverBeach = $"From {port.name}{(from != null ? $" (its sea lane from {from})" : "")}, at {share} % of its lane's quality: {Percent(value)} % now. "
                              + $"If the lane delivers nothing, the line {over} is cut.";
            }
            else if (port != null)
            {
                e.OurSupply = $"Ours: supply {Percent(e.Supply)} %, its line {over} cut";
                e.Feed = $"its line {over} from {port.name} cut (its lane delivers nothing)";
                e.OverBeach = $"Cut: the sea lane into {port.name} delivers nothing, so nothing crosses the {(harbour ? "shore" : "beach")}. Escort the lane (Logistics) to open it again.";
            }
            else
            {
                e.OurSupply = $"Ours: supply {Percent(e.Supply)} %, no line {over}";
                e.Feed = $"no line {over} (no port of ours with a sea lane)";
                e.OverBeach = $"No port of ours with a sea lane is left to feed it {over}.";
            }
            e.FeedTip = e.Feed;
            e.TheirSupply = $"The enemy's: supply {FrontReadout.TheirStanding(sim, frontId, enemy, viewer)}";
            Events(state, e, viewer, ev => fronts.Map.Cell(ev.CellId) is LandCell c && near.Contains(c.Index), since, data);
            e.Figures.Add(harbour
                ? new FrontsFigure
                {
                    Key = "Set up", Value = $"day {landed}", Sub = $"{TimeText.Clock(head.LandedAt)} · {(head.Established ? "supplying" : "unloading")}",
                    Tip = head.Established ? "Its ships have unloaded off the coast: its line over the shore runs" : $"Its ships unload off the coast {Invasions.HarbourUnloadHours:0} h before it is set up",
                }
                : new FrontsFigure
                {
                    Key = "Landed", Value = $"day {landed}", Sub = $"{TimeText.Clock(head.LandedAt)} · {(head.Established ? "established" : "unloading")}",
                    Tip = head.Established ? "Its landing ships have unloaded over the beach: its line over the beach runs" : $"Its landing ships unload over the beach {Invasions.BeachUnloadHours:0} h before it is established",
                });
            e.Figures.Add(new FrontsFigure
            {
                Key = "Supply", Value = $"{Percent(e.Supply)} %",
                Sub = head.Established && value > 0 ? $"{share} % of its lane ({Percent(value / LandFronts.BeachShare)} %)" : head.Established ? "its line cut" : harbour ? "none until set up" : "none until established",
                Warn = e.Supply < SupplyWarnBelow, Tip = $"Its supply {over}: {share} % of the quality of the lane into the port it comes from",
            });
            if (head.Harbour)
                e.Figures.Add(new FrontsFigure
                {
                    Key = "Ends", Value = "land lost", Sub = "or a port links up",
                    Tip = "A supply harbour lasts until the enemy takes its land, or until our troops there are joined to our supply again",
                });
            else
                e.Figures.Add(new FrontsFigure
                {
                    Key = "Pushes for", Value = aim?.name ?? "none",
                    Sub = aim != null ? $"the {(aim.kind == BaseKind.NavalBase ? "naval base" : "port")} · {GeoPoint.DistanceNm(cell.Centre, state.Position(aim)) * 1.852:0} km" : "no enemy port on its land",
                    Tip = "The enemy port its divisions push for, away from a front",
                });
            e.LinkLine = harbour ? "Once our troops there are joined to our supply again (by land, or a port of ours), the harbour is no longer needed and ends."
                : $"Once it links up by land with our ground, it becomes part of the {frontName}.";
            return e;
        }

        // ---- An enemy beachhead ((Rework P7, package U)) ----

        // "unloading", "established", "starving".
        public static string EnemyStateWord(EnemyBeachState state) =>
            state == EnemyBeachState.Unloading ? "unloading" : state == EnemyBeachState.Starving ? "starving" : "established";

        // The share of a lane's quality a line over the beach draws, in words: "three quarters" (LandFronts.BeachShare), else its percent.
        public static string BeachShareWords() =>
            Math.Abs(LandFronts.BeachShare - 0.75) < 1e-9 ? "three quarters" : $"{(int)Math.Round(100 * LandFronts.BeachShare)} %";

        // An enemy beachhead his side sees, mirrored from ours: the holdings (its ground the enemy's alone), the port it pushes for threatened,
        // THE ENEMY ashore as the fog shows him and OUR CORPS near it, its supply over the beach and how to cut it, the last 24 hours; the
        // detail's figures (Landed, Supply, Pushes for), SUPPLIED OVER THE BEACH, ASHORE, WHAT WE HAVE NEAR IT and the link-up line.
        private static FrontsEntry EnemyBeach(CampaignSim sim, Beachhead head, LandCell cell, EnemyBeachMark mark, string viewer, List<CounterUnit> seen, DateTime since,
                                              FrontsWindowData data)
        {
            CampaignState state = sim.State;
            LandFronts fronts = sim.Fronts;
            string frontId = fronts.FrontOf(cell), frontName = fronts.FrontName(frontId);
            if (!frontName.EndsWith("front", StringComparison.OrdinalIgnoreCase))
                frontName += " front";
            HashSet<int> ground = Ground(fronts, cell.Index);
            BaseDefinition aim = mark.Aim == null ? null : state.Base(mark.Aim);
            var e = new FrontsEntry
            {
                Key = mark.Key, FrontId = frontId, Beach = true, EnemyBeach = true, Established = mark.State != EnemyBeachState.Unloading, Name = mark.Name, Centre = cell.Centre,
                Ours = 0, Theirs = ground.Count, Contact = ground.Count(i => fronts.Contact[i]), Share = 0,
            };
            int landed = WarPapers.DayOfWar(state, mark.LandedAt);
            DateTime unloaded = mark.Unloads ?? mark.LandedAt;
            e.Sub = $"landed day {landed} · " + (mark.State == EnemyBeachState.Unloading ? $"unloading until {TimeText.Clock(unloaded)}" : EnemyStateWord(mark.State));
            e.Holds = $"theirs 100 % · {Cells(ground.Count)} · {(aim != null ? $"will push for {aim.name}" : "holds its beach")}";
            e.HoldsTip = $"Its ground, {Cells(ground.Count)}, the enemy's alone: landed from the sea, not yet joined to his ground by land";
            if (aim != null && state.IsPlayerSide(state.OwnerOf(aim.id)))
                e.EnemyThreat = mark.State != EnemyBeachState.Unloading ? $"{aim.name} threatened" : $"{aim.name} threatened once it is established";
            e.Line = $"On the {frontName}, landed {TimeText.At(mark.LandedAt, state.Now)}";
            var near = new HashSet<int>(ground);
            foreach (int i in ground)
                foreach (int x in fronts.Next[i])
                    near.Add(x);
            bool On(CounterUnit u, HashSet<int> cells) => fronts.Map.Cell(u.CellId) is LandCell c && cells.Contains(c.Index);
            List<CounterUnit> theirs = seen.Where(u => !u.Ours && On(u, ground)).ToList();
            List<CounterUnit> ours = seen.Where(u => u.Ours && On(u, near)).ToList();
            Corps(sim, e, ours, viewer);
            Enemy(sim, e, theirs, viewer);
            string ashore = mark.Ashore;
            e.EnemyText = ashore;
            BaseDefinition port = mark.SupplyFrom == null ? null : state.Base(mark.SupplyFrom);
            string share = BeachShareWords();
            if (mark.State == EnemyBeachState.Unloading)
            {
                e.OurSupply = "The enemy's: no supply yet, unloading over the beach";
                e.Feed = port != null ? $"then from {port.name} by its sea lane, at {share} of the lane's quality" : "then from no port of his with a sea lane";
                e.CutLine = port != null ? "Cut that lane at sea and it starves" : null;
            }
            else if (mark.State == EnemyBeachState.Starving)
            {
                e.OurSupply = "The enemy's: no supply, its line over the beach cut";
                e.Feed = "it starves like a pocket";
                e.FeedWarn = true;
            }
            else
            {
                e.OurSupply = $"The enemy's: supplied over the beach from {port.name}";
                e.Feed = $"by its sea lane, at {share} of the lane's quality";
                e.CutLine = "Cut that lane at sea and it starves";
            }
            e.FeedTip = e.Feed;
            e.TheirSupply = "";
            Events(state, e, viewer, ev => fronts.Map.Cell(ev.CellId) is LandCell c && near.Contains(c.Index), since, data);
            e.Figures.Add(new FrontsFigure
            {
                Key = "Landed", Value = $"day {landed}", Sub = $"{TimeText.Clock(mark.LandedAt)} · {EnemyStateWord(mark.State)}",
                Tip = $"Its landing ships unload over the beach {Invasions.BeachUnloadHours:0} h before it is established",
            });
            e.Figures.Add(new FrontsFigure
            {
                Key = "Supply", Value = mark.State == EnemyBeachState.Unloading ? "none yet" : mark.State == EnemyBeachState.Starving ? "none" : $"{mark.SupplyPercent} %",
                Sub = mark.State == EnemyBeachState.Unloading ? "until it is established" : mark.State == EnemyBeachState.Starving ? "its line cut" : $"of its lane, from {port.name}",
                Warn = mark.State == EnemyBeachState.Starving, Tip = $"Its supply over the beach: {share} of the quality of the lane into the port it comes from",
            });
            e.Figures.Add(new FrontsFigure
            {
                Key = "Pushes for", Value = aim?.name ?? "none", Sub = aim != null ? $"{GeoPoint.DistanceNm(cell.Centre, state.Position(aim)) * 1.852:0} km" : "it holds its beach",
                Tip = "The port of ours its divisions push for once it is established",
            });
            e.OverBeach = $"Fed from the enemy's nearest port that has a sea lane. It starts with nothing; once unloaded it draws {share} of that lane's quality. "
                          + "Cut the lane at sea, or take the cell back, and it starves like a pocket.";
            e.AshoreLines.Add((char.ToUpperInvariant(ashore[0]) + ashore.Substring(1), EnemyStateWord(mark.State)));
            bool fog = state.Definition.fogOfWar;
            SideIntel intel = state.IntelOf(viewer);
            // Do not infer a ship's live landing mission from a stale
            // contact. Co-op uses the publicly observed unloading time.
            if (head != null && state.Command?.HumanOnly != true)
            {
                foreach (TaskForce t in state.TaskForces.Where(t => t.SideId == head.SideId && t.Mission?.Kind == MissionKind.LandBeach && t.Mission.CellId == head.CellId)
                             .Where(t => !fog || intel.Contacts.ContainsKey(t.Id)).OrderBy(t => t.Id))
                {
                    int lift = t.Ships.Count(s => sim.Invasions.LiftOf(s) > 0);
                    if (lift > 0)
                        e.AshoreLines.Add(($"{lift} landing ship{(lift == 1 ? "" : "s")} off the beach", t.Mission.HoldSince is DateTime from ? $"until {TimeText.Clock(from.AddHours(Invasions.BeachUnloadHours))}" : "closing"));
                }
            }
            foreach (FrontsCorpsLine c in e.Corps)
                e.NearLines.Add(($"{c.Counter.Name ?? "Our divisions"}, {(c.Counter.Divisions == 1 ? "1 division" : $"{c.Counter.Divisions} divisions")}", FrontCorps.PostureWord(c.Posture)));
            if (aim != null && state.IsPlayerSide(state.OwnerOf(aim.id)))
            {
                BaseDefinition main = state.Definition.ColocatedPort(aim) ?? aim;
                int battalions = Data.PortAssaultTables.GarrisonBattalions(main.kind, state.IsDepot(main));
                e.NearLines.Add(($"{aim.name}'s garrison, {battalions} battalion{(battalions == 1 ? "" : "s")}", "in the port"));
            }
            e.LinkLine = $"Once it links up by land with the enemy's ground, it becomes part of the {frontName}.";
            return e;
        }

        // ---- The parts ----

        // Our corps from the units of ours there (FrontCorps.Groups), each with its posture and its cells of front.
        private static void Corps(CampaignSim sim, FrontsEntry e, List<CounterUnit> ours, string viewer)
        {
            if (ours.Count == 0)
                return;
            foreach (CorpsCounter c in sim.Corps.Groups(ours, viewer).Where(c => c.Ours))
                e.Corps.Add(new FrontsCorpsLine { Counter = c, Posture = Posture(sim.Corps, c), Cells = sim.Corps.FrontCells(c).Count });
        }

        // (A corps' chip) Cut off when every division of it is; else the posture most of it by size holds (ties: attacking, withdrawing,
        // holding, in reserve).
        public static CorpsPosture Posture(FrontCorps corps, CorpsCounter c)
        {
            if (c.CutOff)
                return CorpsPosture.CutOff;
            var sizes = new Dictionary<CorpsPosture, double>();
            foreach (CounterUnit u in c.Units)
            {
                CorpsPosture p = corps.PostureOf(u.Division);
                if (p == CorpsPosture.CutOff)
                    p = CorpsPosture.Holding;
                sizes[p] = (sizes.TryGetValue(p, out double s) ? s : 0) + LandBattle.Size(u.Division);
            }
            CorpsPosture[] order = { CorpsPosture.Attacking, CorpsPosture.Withdrawing, CorpsPosture.Holding, CorpsPosture.Reserve };
            return order.Where(sizes.ContainsKey).OrderByDescending(p => sizes[p]).ThenBy(p => Array.IndexOf(order, p)).FirstOrDefault();
        }

        // The enemy there as one counter of what we see: his divisions seen, a size band (exact with the fog off), the type most of them are,
        // seen only by our recce (dashed), in words by how we know him, and the formations of his we have named (FrontCorps.KnownTo).
        private static void Enemy(CampaignSim sim, FrontsEntry e, List<CounterUnit> theirs, string viewer)
        {
            e.EnemySeen = theirs.Count;
            e.TheirNation = TheirFlag(sim, e.FrontId, theirs, viewer);
            if (theirs.Count == 0)
            {
                e.EnemyText = "no division of his seen";
                return;
            }
            double size = theirs.Sum(u => LandBattle.Size(u.Division));
            bool exact = theirs.All(u => u.Known == CounterKnowledge.Exact);
            e.EnemyType = theirs.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Sum(u => LandBattle.Size(u.Division))).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
            e.EnemySpotted = theirs.All(u => u.Known == CounterKnowledge.Spotted);
            e.EnemyMark = exact ? FrontCounters.Mark(FrontCounters.EchelonOf(size)) : "XX+";
            e.EnemyCount = exact ? theirs.Count.ToString(CultureInfo.InvariantCulture) : FrontCorps.Band(size);
            if (exact)
                e.EnemyText = FrontReadout.OwnDivisions(theirs.Select(u => u.Division).ToList()) + " (the fog of war is off)";
            else
            {
                var parts = new List<string>();
                foreach (var (known, words) in new[] { (CounterKnowledge.Contact, "in contact"), (CounterKnowledge.Spotted, "behind the line") })
                {
                    List<CounterUnit> units = theirs.Where(u => u.Known == known).ToList();
                    if (units.Count == 0)
                        continue;
                    string types = string.Join(", ", units.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key));
                    parts.Add($"{words}: {types}, {FrontReadout.Band(units.Sum(u => LandBattle.Size(u.Division)))}");
                }
                e.EnemyText = string.Join(" · ", parts);
            }
            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (CounterUnit u in theirs)
                if (sim.Corps.CorpsIdOf(u.Division) is string corps && sim.Corps.KnownTo(viewer, corps, u.Division.SideId) && sim.Corps.Definition(corps) is CorpsDefinition k)
                    names.Add(k.name);
            if (names.Count > 0)
                e.Identified = "Identified: " + string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : "");
        }

        // ((Q1.5: fog) The enemy's flag as far as we know him: the fog off, the nation most of his divisions there are; under the fog
        // never the seen divisions' own nation (the fog shows type and rough size only): the nation of the largest of his formations there we
        // have identified (FrontCorps.KnownTo), else the country the ground he holds there belongs to, which the map shows
        // both sides: his own country's ground on the front, the most of it (North Korea on Korea); holding only ground he took (Taiwan), the
        // country of his own ground nearest it (China); his side's lead nation only when the country names no nation of the campaign.
        public static string TheirFlag(CampaignSim sim, string frontId, List<CounterUnit> theirs, string viewer)
        {
            CampaignState state = sim.State;
            if (!state.Definition.fogOfWar)
                return MostNation(theirs);
            string known = theirs.Select(u => (Unit: u, Corps: sim.Corps.CorpsIdOf(u.Division)))
                .Where(x => x.Corps != null && sim.Corps.KnownTo(viewer, x.Corps, x.Unit.Division.SideId) && sim.Corps.Definition(x.Corps)?.nation != null)
                .GroupBy(x => x.Corps).OrderByDescending(g => g.Sum(x => LandBattle.Size(x.Unit.Division))).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => sim.Corps.Definition(g.Key).nation).FirstOrDefault();
            if (known != null)
                return known;
            string enemy = state.Definition.sides.Select(s => s.id).FirstOrDefault(s => s != viewer);
            string lead = state.Definition.Side(enemy)?.nations?.FirstOrDefault();
            LandFronts fronts = sim.Fronts;
            int him = fronts.SideIndex(enemy);
            if (fronts.Key(frontId) is not LandFronts.FrontKey key || him == LandFronts.None)
                return lead;
            List<LandCell> held = key.Cells.Where(i => fronts.Owner[i] == him).Select(i => fronts.Map.Cells[i]).ToList();
            if (held.Count == 0)
                return lead;
            string country = held.Where(c => c.StartSide == enemy && c.Country != null).GroupBy(c => c.Country).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key).FirstOrDefault();
            if (country == null)
            {
                var middle = new GeoPoint(held.Average(c => c.Centre.Lat), held.Average(c => c.Centre.Lon));
                country = fronts.Map.Cells.Where(c => c.StartSide == enemy && c.Country != null && fronts.Owner[c.Index] == him)
                    .OrderBy(c => GeoPoint.DistanceNm(c.Centre, middle)).ThenBy(c => c.Index).Select(c => c.Country).FirstOrDefault();
            }
            return NationOfCountry(state, country) ?? lead;
        }

        // A land-map country's nation as the campaign names nations ("North Korea" North_Korea, "USSR" Soviet, "Taiwan" RoC), or null when it
        // names none of the campaign's (its sides' and its divisions' nations).
        private static readonly Dictionary<string, string> CountryNations = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["USSR"] = "Soviet", ["United States"] = "US", ["United Kingdom"] = "UK", ["West Germany"] = "Germany", ["East Germany"] = "DDR", ["Taiwan"] = "RoC",
        };

        public static string NationOfCountry(CampaignState state, string country)
        {
            if (country == null)
                return null;
            string nation = CountryNations.TryGetValue(country, out string alias) ? alias : country.Replace(' ', '_');
            bool known = state.Definition.sides.Any(s => s.nations != null && s.nations.Contains(nation)) || state.Fronts.Divisions.Any(d => d.Nation == nation);
            return known ? nation : null;
        }

        // The nation most of these units are, by size (null: none).
        private static string MostNation(IEnumerable<CounterUnit> units) =>
            units.Where(u => u.Division.Nation != null).GroupBy(u => u.Division.Nation).OrderByDescending(g => g.Sum(u => LandBattle.Size(u.Division))).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => g.Key).FirstOrDefault();

        // The row's last 24 hours: the events our side may see there (`where`), the newest first, MostEvents at most.
        private static void Events(CampaignState state, FrontsEntry e, string viewer, Func<FrontEvent, bool> where, DateTime since, FrontsWindowData data)
        {
            foreach (FrontEvent ev in state.Fronts.Events.Where(ev => ev.SeenBy(viewer) && ev.When > since && where(ev)).Reverse().Take(MostEvents))
            {
                e.Events.Add(new FrontsEvent { When = ev.When, Text = FrontReadout.EventText(state, ev), Good = Good(state, ev, viewer) });
                Expire(data, ev.When.AddHours(FrontReadout.RecentHours));
            }
        }

        private static void Expire(FrontsWindowData data, DateTime at)
        {
            if (at < data.Expires)
                data.Expires = at;
        }

        // An event that went our way: a place taken or a front opened or won by us; the enemy's ships caught in port; a threat to us never.
        public static bool Good(CampaignState state, FrontEvent e, string viewer) => e.Kind switch
        {
            FrontEventKind.BaseThreatened => false,
            FrontEventKind.ShipsLostInPort => e.SideId != viewer,
            _ => e.SideId == viewer,
        };

        // The rail nodes that matter to our ground on a front: those feeding our cells there (the node each cell is fed from and its nearest),
        // our own country's nodes on the front cut by a strike or held by the enemy; the cut ones first, then the enemy's, then held, at most
        // MostRail. None without the rail.
        private static void RailLines(CampaignSim sim, FrontsEntry e, LandFronts.FrontKey key, string viewer)
        {
            LandFronts fronts = sim.Fronts;
            LandRail rail = fronts.Rail;
            int me = fronts.SideIndex(viewer);
            if (rail == null || !rail.On || me == LandFronts.None)
                return;
            var nodes = new HashSet<int>();
            foreach (int i in key.Cells)
            {
                if (fronts.Owner[i] != me)
                    continue;
                if (rail.FedNodeOf(i, me) is int fed && fed >= 0)
                    nodes.Add(fed);
                if (rail.NearNodeOf(i, me) is int near && near >= 0)
                    nodes.Add(near);
            }
            for (int n = 0; n < rail.Nodes.Count; n++)
            {
                int cell = rail.NodeCell[n];
                if (cell < 0 || rail.Nodes[n].bend || fronts.KeyOf[cell] != key.Index)
                    continue;
                if (rail.RepairedAt(n) != null && fronts.Owner[cell] == me || fronts.Owner[cell] != me && fronts.CountrySide[cell] == me)
                    nodes.Add(n);
            }
            FrontsRailState StateOf(int n) => fronts.Owner[rail.NodeCell[n]] != me ? FrontsRailState.Enemy : rail.RepairedAt(n) != null ? FrontsRailState.Struck : FrontsRailState.Held;
            foreach (int n in nodes.Where(n => rail.NodeCell[n] >= 0 && !rail.Nodes[n].bend).OrderBy(n => StateOf(n) == FrontsRailState.Struck ? 0 : StateOf(n) == FrontsRailState.Enemy ? 1 : 2)
                         .ThenBy(n => rail.Nodes[n].name, StringComparer.Ordinal).Take(MostRail))
            {
                RailNodeDefinition node = rail.Nodes[n];
                string kind = node.kind == RailNodeDefinition.City && rail.Degree[n] >= 3 ? "rail junction" : node.kind == RailNodeDefinition.Junction ? "rail junction" : node.kind;
                e.Rail.Add(new FrontsRailLine { Node = n, Name = node.name, Kind = kind, State = StateOf(n) });
            }
        }

        // ---- The row's signature ----

        private static int Mix(int hash, int value) => unchecked(hash * 486187739 + value);

        private static int Mix(int hash, string text) => Mix(hash, text == null ? 7 : text.GetHashCode());

        private static int HashOf(FrontsEntry e)
        {
            int h = 17;
            foreach (string s in new[] { e.Name, e.Sub, e.Line, e.OurNation, e.TheirNation, e.Holds, e.HoldsTip, e.EnemyMark, e.EnemyCount, e.EnemyType, e.EnemyText, e.Identified,
                         e.OurSupply, e.Feed, e.FeedTip, e.TheirSupply, e.Tally, e.OverBeach, e.LinkLine, e.EnemyThreat, e.CutLine })
                h = Mix(h, s);
            // ((Rework P7, package U) An enemy beachhead's detail lines.)
            foreach (var (text, what) in e.AshoreLines.Concat(e.NearLines))
                h = Mix(Mix(h, text), what);
            h = Mix(h, e.EnemyBeach ? 43 : 47);
            h = Mix(Mix(Mix(Mix(h, e.Ours), e.Theirs), e.Contact), e.EnemySeen);
            h = Mix(Mix(Mix(h, e.EnemySpotted ? 3 : 5), e.FeedWarn ? 11 : 13), e.Threats.Count);
            h = Mix(Mix(h, (int)Math.Round(e.Centre.Lat * 1000)), (int)Math.Round(e.Centre.Lon * 1000));
            foreach (BaseThreat t in e.Threats)
                h = Mix(Mix(Mix(h, t.BaseId), t.CellLost ? 19 : 23), (int)(t.Deadline.Ticks / TimeSpan.TicksPerMinute));
            foreach (FrontsCorpsLine c in e.Corps)
            {
                CorpsCounter k = c.Counter;
                h = Mix(Mix(Mix(Mix(Mix(h, k.Key), k.Name), k.Mark), k.Count), k.Type);
                h = Mix(Mix(Mix(Mix(Mix(h, (int)c.Posture), c.Cells), k.CutOffHours), (int)Math.Round(k.Strength)), (int)Math.Round(k.Organisation));
                h = Mix(h, (int)Math.Round(k.Supply));
            }
            foreach (FrontsEvent ev in e.Events)
                h = Mix(Mix(Mix(h, ev.Text), ev.Good ? 29 : 31), (int)(ev.When.Ticks / TimeSpan.TicksPerMinute));
            foreach (FrontsFigure f in e.Figures)
                h = Mix(Mix(Mix(Mix(h, f.Value), f.Sub), f.Key), f.Warn ? 37 : 41);
            foreach (FrontsRailLine r in e.Rail)
                h = Mix(Mix(h, r.Node), (int)r.State);
            foreach (string line in e.StrikeLines)
                h = Mix(h, line);
            h = Mix(h, e.AirLine);
            if (e.Air != null)
            {
                h = Mix(Mix(Mix(Mix(h, e.Air.Share), e.Air.Aircraft), e.Air.Days), e.Air.Due);
                foreach (var (unit, what, doing) in e.Air.Squadrons)
                    h = Mix(Mix(Mix(h, unit), what), doing);
            }
            return h;
        }
    }
}
