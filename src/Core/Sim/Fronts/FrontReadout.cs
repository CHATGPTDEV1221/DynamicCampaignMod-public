using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework H4) The land war in words, for the map's tooltips (UI/Map/FrontLayer) and the
    // FRONTS tab (UI/Strategy/FrontsViewModel): pure, tested (FrontMapTests). Fogged as the counters are (FrontCounters.Visible): our
    // divisions exact (strength, organisation, supply, their fight and its odds as a word); the enemy's only as seen (type and a size band);
    // the line itself exact; (H4) the enemy's supply as a word, his posture only as seen, his ports by name only; all
    // exact with the fog of war off.
    internal static class FrontReadout
    {
        // The last hours of changes the panel and the line's tooltip tell.
        public const double RecentHours = 24;

        // --- Words -----------------------------------------------------------------------------------------------------------------

        // (Its current fight: against whom, the odds as a word.) Our odds (attack over defence, as the fight weighs them) as a word.
        public static string OddsWord(double ratio) =>
            double.IsPositiveInfinity(ratio) ? "unopposed" : ratio >= 2 ? "overwhelming" : ratio >= 1.3 ? "favourable" : ratio >= 0.77 ? "even" : ratio >= 0.5 ? "poor" : "hopeless";

        public static string PostureWord(FrontPosture posture) => posture switch
        {
            FrontPosture.Push => "attacking",
            FrontPosture.Counter => "holding, counter-attacking where it can",
            _ => "holding",
        };

        private static string Percent(double share) => $"{Math.Round(100 * Math.Max(0, Math.Min(1, share))):0} %";

        // (H4: the enemy's supply and posture are rough under fog: supply as good / strained / cut; posture only as
        // seen) The enemy's supply in a word: good from GoodSupply, strained from StrainedSupply, else cut.
        public const double GoodSupply = 0.7, StrainedSupply = 0.35;

        public static string SupplyWord(double share) => share >= GoodSupply ? "good" : share >= StrainedSupply ? "strained" : "cut";

        // The enemy's standing on a front as our side can judge it: with the fog of war off, exact as ours; else his supply as a word and
        // his posture as seen: attacking where his divisions attack our ground on it, else "no attack seen".
        public static string TheirStanding(CampaignSim sim, string frontId, string enemy, string viewer)
        {
            LandFronts fronts = sim.Fronts;
            if (sim.GuestFronts != null && frontId != null && sim.GuestFronts.Lines.TryGetValue(frontId, out var line))
                return line.Theirs;
            double supply = fronts.Battle?.SupplyOf(frontId, enemy) ?? 0;
            if (!sim.State.Definition.fogOfWar)
                return $"{Percent(supply)}, {PostureWord(fronts.Battle?.PostureOf(frontId, enemy) ?? FrontPosture.Hold)}";
            return $"{SupplyWord(supply)}, {(AttackSeen(sim, frontId, enemy, viewer) ? "attacking" : "no attack seen")}";
        }

        // An enemy division attacking ground of ours on that front now (felt by the troops attacked: known whatever the fog).
        public static bool AttackSeen(CampaignSim sim, string frontId, string enemy, string viewer)
        {
            LandFronts fronts = sim.Fronts;
            foreach (DivisionState d in sim.State.Fronts.Divisions)
                if (d.SideId == enemy && fronts.Map.Cell(d.Attacking) is LandCell target && fronts.OwnerOf(target) == viewer && fronts.FrontOf(target) == frontId)
                    return true;
            return false;
        }

        // (H4: enemy sizes in bands only: brigade-sized / division-sized / several divisions) A total size (a brigade
        // a third of a division) as a band, never an echelon.
        public static string Band(double size) => size < 0.75 ? "brigade-sized" : size <= 1.5 ? "division-sized" : "several divisions";

        private static string Side(CampaignState state, string side) => state.IsPlayerSide(side) ? "us" : "the enemy";

        // --- The counters' tooltips ------------------------------------------------------------------------------------------------

        // A counter's tooltip: its head and its lines (see the class).
        // ((Rework I1c) The corps counters' own: FrontCorps.Tip.)
        public static (string Head, string Body) CounterTip(CampaignSim sim, CounterStack stack)
        {
            LandFronts fronts = sim.Fronts;
            fronts.Battle?.Prepare(theatres: false);
            if (stack.Ours)
            {
                if (stack.Count == 1)
                    return (OwnHead(stack.Units[0].Division), string.Join("\n", OwnLines(sim, stack.Units[0].Division)));
                var lines = new List<string> { $"Strength {stack.Strength:0} % · organisation {stack.Organisation:0} %" };
                foreach (CounterUnit u in stack.Units.Take(8))
                    lines.Add($"{u.Division.Name}: {u.Division.Strength:0} %, {Activity(sim, u.Division)}");
                if (stack.Count > 8)
                    lines.Add($"and {stack.Count - 8} more");
                return ($"{stack.Count} of our {(stack.Units.All(u => u.Division.Brigade) ? "brigades" : "divisions")} ({FrontCounters.Word(stack.Echelon)})", string.Join("\n", lines));
            }
            // (The enemy's: type and rough size only, how we know it, and an attack on our ground, which we feel.)
            bool exact = stack.Units.All(u => u.Known == CounterKnowledge.Exact);
            if (exact)
            {
                var lines = stack.Units.Take(8).Select(u => $"{u.Division.Name}: {u.Division.Type}, {u.Division.Strength:0} % (the fog of war is off)").ToList();
                return ($"Enemy {Types(stack)}, {FrontCounters.Word(stack.Echelon)}-size", string.Join("\n", lines));
            }
            var body = new List<string>
            {
                stack.Units.Any(u => u.Known == CounterKnowledge.Contact) ? "In contact with our line: its type and rough size are all we know"
                    : "Seen behind the line by our reconnaissance: its type and rough size are all we know",
            };
            string player = sim.State.PlayerSideId;
            if (stack.Units.Any(u => u.Known == CounterKnowledge.Contact && (u.AttackingLine ||
                fronts.Map.Cell(u.Division.Attacking) is LandCell t && fronts.OwnerOf(t) == player)))
                body.Add("Attacking our line");
            return ($"Enemy {Types(stack)}, {Band(stack.Units.Sum(u => LandBattle.Size(u.Division)))}", string.Join("\n", body));
        }

        private static string Types(CounterStack stack)
        {
            List<string> types = stack.Units.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();
            return types.Count <= 2 ? string.Join(" and ", types) : $"{types[0]}, {types[1]} and others";
        }

        private static string OwnHead(DivisionState d) => $"{d.Name} ({d.Type} {(d.Brigade ? "brigade" : "division")})";

        // Our division: strength, organisation, supply; its fight.
        public static List<string> OwnLines(CampaignSim sim, DivisionState d)
        {
            LandFronts fronts = sim.Fronts;
            LandCell cell = fronts.Map.Cell(d.CellId);
            if (d.Presented is FormationStatus display)
                return new List<string>
                {
                    $"Strength {d.Strength:0} % · organisation {display.Organisation:0} % · supply {display.Supply:0} %",
                    Capitalised(Activity(sim, d)),
                };
            double full = fronts.Battle?.FullOrganisation(d) ?? 0;
            string organisation = full > 0 ? $"{100 * d.Organisation / full:0} %" : $"{d.Organisation:0}";
            return new List<string>
            {
                $"Strength {d.Strength:0} % · organisation {organisation} · supply {Percent(fronts.SupplyAt(cell, d.SideId))}",
                Capitalised(Activity(sim, d)),
            };
        }

        private static string Capitalised(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // What one of our divisions is doing: its attack and the odds, an attack on it and its odds, moving, marching, on the line, behind it.
        public static string Activity(CampaignSim sim, DivisionState d)
        {
            LandFronts fronts = sim.Fronts;
            LandBattle battle = fronts.Battle;
            LandCell cell = fronts.Map.Cell(d.CellId);
            if (cell == null || battle == null)
                return "out of the line";
            if (sim.GuestFronts != null && d.Presented is FormationStatus status)
            {
                // Never compute the odds against an incomplete enemy roster.
                if (sim.GuestFronts.Activity.TryGetValue(d.Id, out string order)) return order;
                if (status.Moving) return "moving";
                if (status.Marching) return "marching";
                return FrontCounters.InContact(fronts, cell, fronts.SideIndex(Enemy(sim.State, d.SideId))) ? "holding the line" : "behind the line";
            }
            if (fronts.Map.Cell(d.Attacking) is LandCell target)
                return $"attacking {sim.FrontOutcomes.PlaceName(target)}: odds {OddsWord(battle.ThreatOdds(target))}";
            if (battle.Attacked(cell))
            {
                double theirs = battle.ThreatOdds(cell);
                return $"under attack: odds {OddsWord(theirs > 0 ? 1 / theirs : double.PositiveInfinity)}";
            }
            if (d.MovingTo != null)
                return "moving";
            if (fronts.Map.Cell(d.MarchTo) is LandCell to)
                return $"marching to {fronts.FrontName(fronts.FrontOf(to), to)}";
            return FrontCounters.InContact(fronts, cell, fronts.SideIndex(Enemy(sim.State, d.SideId))) ? "holding the line" : "behind the line";
        }

        private static string Enemy(CampaignState state, string side) => state.Definition.sides.Select(s => s.id).FirstOrDefault(s => s != side);

        // --- The line's tooltip ----------------------------------------------------------------------------------------------------

        // The line between cells `a` and `b` (indices): its front's name, both sides' supply and posture, who attacks across it, the last
        // 24 h there.
        public static (string Head, string Body) LineTip(CampaignSim sim, int a, int b)
        {
            LandFronts fronts = sim.Fronts;
            CampaignState state = sim.State;
            string player = state.PlayerSideId, enemy = Enemy(state, player);
            LandCell ca = fronts.Map.Cells[a], cb = fronts.Map.Cells[b];
            LandCell ours = fronts.OwnerOf(ca) == player ? ca : fronts.OwnerOf(cb) == player ? cb : ca;
            string front = fronts.FrontOf(ours);
            var shown = sim.GuestFronts != null && front != null && sim.GuestFronts.Lines.TryGetValue(front, out var read) ? read : null;
            var lines = new List<string>
            {
                shown != null ? $"Ours: supply {shown.Ours}" :
                    $"Ours: supply {Percent(fronts.Battle?.SupplyOf(front, player) ?? 0)}, {PostureWord(fronts.Battle?.PostureOf(front, player) ?? FrontPosture.Hold)}",
                $"The enemy's: supply {TheirStanding(sim, front, enemy, player)}",
            };
            // ((Rework I3: "rail cut at Daejeon (14 h)") Our ground on this front the rail starves, and why.)
            if ((shown != null ? shown.Rail : RailNote(fronts, front, player)) is string rail)
                lines.Insert(1, $"Ours: {rail}");
            // ((Rework I6) Our beachhead there and its line over the beach.)
            if ((shown != null ? shown.Beach : BeachNote(fronts, state, front, player)) is string beach)
                lines.Insert(1, $"Ours: {beach}");
            if ((sim.GuestFronts?.Attacks ?? FrontLines.Attacks(fronts, state.Fronts)).TryGetValue(FrontLines.PairKey(a, b), out byte attacker))
                lines.Add(fronts.SideOf(attacker) == player ? "Here: our troops attack" : "Here: the enemy attacks");
            lines.AddRange(Recent(sim, front, player, 3));
            return (fronts.FrontName(front, ours), string.Join("\n", lines));
        }

        // (Rework I3) A side's ground on a front the rail starves: "rail cut at Daejeon (14 h), 12 cells out of supply" (LandRail.
        // CutNote); null when none is.
        public static string RailNote(LandFronts fronts, string front, string side)
        {
            if (fronts?.Rail == null || !fronts.Rail.On || fronts.Key(front) is not LandFronts.FrontKey key)
                return null;
            var note = fronts.Rail.CutNote(key.Cells, side);
            return note == null ? null : $"{note.Value.Text}, {Cells(note.Value.Starved)} out of supply";
        }

        // (Rework I6: a beachhead's supply comes from the nearest allied port, abstractly, at 75 %) A side's beachheads on a
        // front and their line over the beach (FrontState.Beachheads, LandFronts.BeachLine): "beachhead near Hamhung supplied over the beach from
        // Sasebo, 75 % of its lane's quality (54 % now)", "... unloading over the beach: no supply until established", "... its line over the
        // beach cut"; null with none.
        public static string BeachNote(LandFronts fronts, CampaignState state, string front, string side)
        {
            if (fronts?.On != true || state.Fronts.Beachheads.Count == 0)
                return null;
            var notes = new List<string>();
            foreach (Beachhead head in state.Fronts.Beachheads.Where(h => h.SideId == side))
            {
                if (fronts.Map.Cell(head.CellId) is not LandCell cell || fronts.FrontOf(cell) != front)
                    continue;
                // ((1.0.3, C4) A supply harbour: said once set up only, as a beachhead's line "over the shore".)
                if (head.Harbour && !head.Established)
                    continue;
                string name = head.Harbour ? $"supply harbour {Invasions.At(head.Name)}" : $"beachhead {Invasions.At(head.Name)}";
                string over = head.Harbour ? "over the shore" : "over the beach";
                // (Joined to our supply, established or not: the land war's supply is its, nothing to say.)
                var (linked, overFrom) = fronts.BeachheadSupply(head);
                if (linked)
                    continue;
                if (!head.Established)
                {
                    notes.Add($"{name} not yet established, unloading over the beach: no supply until landing ships have unloaded there {Invasions.BeachUnloadHours:0} h");
                    continue;
                }
                var (port, value) = fronts.BeachLine(head);
                notes.Add(overFrom != null && port != null && value > 0
                    ? $"{name} supplied {over} from {port.name}, {100 * LandFronts.BeachShare:0} % of its lane's quality ({Percent(value)} now)"
                    : port != null ? $"{name}: its line {over} from {port.name} cut (its lane delivers nothing)" : $"{name}: no line {over} (no port of ours with a lane)");
            }
            return notes.Count == 0 ? null : string.Join("; ", notes);
        }

        // A front's last RecentHours: the cells taken each way, and its events our side may see, the newest first (at most `most`).
        public static List<string> Recent(CampaignSim sim, string front, string viewer, int most = int.MaxValue) => Recent(sim.State, front, viewer, most);

        // ((Rework I1c) The same from the state alone: the corps card's, FrontCorps.Card.)
        public static List<string> Recent(CampaignState state, string front, string viewer, int most = int.MaxValue)
        {
            DateTime since = state.Now.AddHours(-RecentHours);
            string enemy = Enemy(state, viewer);
            var lines = new List<string>();
            int took = state.Fronts.CellsTaken(front, viewer, since), lost = state.Fronts.CellsTaken(front, enemy, since);
            if (took > 0 || lost > 0)
                lines.Add($"Last 24 h: {Cells(took)} taken by us, {Cells(lost)} by the enemy");
            foreach (FrontEvent e in state.Fronts.ForSide(viewer).Where(e => e.FrontId == front && e.When >= since).Reverse().Take(most))
                lines.Add($"{TimeText.At(e.When, state.Now)}: {EventText(state, e)}");
            if (lines.Count == 0)
                lines.Add("No change in the last 24 h");
            return lines;
        }

        private static string Cells(int n) => n == 1 ? "1 cell" : $"{n} cells";

        // A front event in the panel's words.
        public static string EventText(CampaignState state, FrontEvent e) => e.Kind switch
        {
            FrontEventKind.CityTaken => $"{e.Name} taken by {Side(state, e.SideId)}",
            FrontEventKind.CityRetaken => $"{e.Name} retaken by {Side(state, e.SideId)}",
            FrontEventKind.BaseThreatened => $"{e.Name} threatened by the front",
            FrontEventKind.BaseFallen => $"{e.Name} fallen to {Side(state, e.SideId)}",
            FrontEventKind.FrontOpened => $"fighting opened at {e.Name} by {Side(state, e.SideId)}",
            FrontEventKind.FrontWon => $"{e.Name} won by {Side(state, e.SideId)}",
            FrontEventKind.ShipsLostInPort => $"ships caught in port at {e.Name}",
            _ => e.Name,
        };

        // --- The FRONTS tab ----------------------------------------------------------------------------------------------------------

        public sealed class FrontRow
        {
            public string Id, Name, Stretches;
            public int Ours, Theirs, Contact;
            public double Share;
            public string OurSupply, TheirSupply, OurFeed, TheirFeed, OurDivisions, TheirDivisions;
            public readonly List<string> Changes = new List<string>(), Threats = new List<string>();
            public DateTime? SoonestThreat;
            public GeoPoint Centre;
        }

        public sealed class FrontsView
        {
            // The fronts fighting now (enemy cells touching), the most pressing first; the quiet ones in a line each.
            public readonly List<FrontRow> Fighting = new List<FrontRow>();
            public readonly List<string> Quiet = new List<string>();
            public string Note;
        }

        // (H4: per front, who holds how much of it; each side's supply and posture, and the lanes and ports feeding it; divisions
        // in it (own exact; enemy by fog); the last 24 h of changes; threatened bases with countdowns; fronts with no fighting can be
        // collapsed or listed below.) Every front with contact, ordered: one with a base of ours threatened first (the soonest deadline
        // first), then the most contact cells (the largest fighting), then by name; the quiet fronts below, one line each.
        public static FrontsView Fronts(CampaignSim sim, string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            var view = new FrontsView();
            LandFronts fronts = sim.Fronts;
            CampaignState state = sim.State;
            if (fronts == null || !fronts.On)
            {
                view.Note = "No land war in this campaign (an older save, or a campaign without land).";
                return view;
            }
            fronts.Battle?.Prepare(theatres: false);
            string enemy = Enemy(state, viewer);
            List<CounterUnit> seen = sim.GuestCounters ?? FrontCounters.Visible(state, fronts, viewer, recce);
            var contact = fronts.ContactCells().GroupBy(i => fronts.KeyOf[i]).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var entry in contact)
            {
                LandFronts.FrontKey key = fronts.Keys[entry.Key];
                var row = new FrontRow { Id = key.Id, Name = key.Name, Contact = entry.Value.Count };
                List<string> stretches = fronts.StretchNames(key.Id);
                row.Stretches = stretches.Count >= 2 ? string.Join(" · ", stretches) : "";
                row.Ours = fronts.HeldIn(key.Id, viewer);
                row.Theirs = fronts.HeldIn(key.Id, enemy);
                row.Share = row.Ours + row.Theirs > 0 ? (double)row.Ours / (row.Ours + row.Theirs) : 0;
                List<int> cells = entry.Value;
                row.Centre = new GeoPoint(cells.Average(i => fronts.Map.Cells[i].Centre.Lat), cells.Average(i => fronts.Map.Cells[i].Centre.Lon));
                // (Supply as LandBattle weighs it for the front; the sources from the group holding the most of its contact cells.)
                var shown = sim.GuestFronts != null && sim.GuestFronts.Lines.TryGetValue(key.Id, out var read) ? read : null;
                row.OurSupply = shown?.Ours ?? $"{Percent(fronts.Battle?.SupplyOf(key.Id, viewer) ?? 0)}, {PostureWord(fronts.Battle?.PostureOf(key.Id, viewer) ?? FrontPosture.Hold)}";
                row.TheirSupply = TheirStanding(sim, key.Id, enemy, viewer);
                row.OurFeed = shown?.OurFeed ?? Feed(sim, fronts.SupplySources(cells, viewer), viewer, exact: true);
                row.TheirFeed = shown?.TheirFeed ?? Feed(sim, fronts.SupplySources(cells, enemy), enemy, exact: !state.Definition.fogOfWar);
                // ((Rework I3) The rail's cuts starving either side's ground there: ours always, the enemy's without the fog.)
                if ((shown != null ? shown.Rail : RailNote(fronts, key.Id, viewer)) is string ourRail)
                    row.OurFeed += $" · {ourRail}";
                // ((Rework I6) Our beachheads there and their line over the beach.)
                if ((shown != null ? shown.Beach : BeachNote(fronts, state, key.Id, viewer)) is string ourBeach)
                    row.OurFeed += $" · {ourBeach}";
                if (!state.Definition.fogOfWar && RailNote(fronts, key.Id, enemy) is string theirRail)
                    row.TheirFeed += $" · {theirRail}";
                bool InFront(string cellId) => fronts.Map.Cell(cellId) is LandCell c && fronts.KeyOf[c.Index] == key.Index;
                row.OurDivisions = OwnDivisions(state.Fronts.Divisions.Where(d => d.SideId == viewer && InFront(d.CellId)).ToList());
                row.TheirDivisions = EnemyDivisions(seen.Where(u => !u.Ours && InFront(u.CellId)).ToList());
                row.Changes.AddRange(Recent(sim, key.Id, viewer));
                foreach (BaseThreat threat in state.Fronts.Threats.Where(t => t.SideId == viewer && t.FrontId == key.Id).OrderBy(t => t.Deadline).ThenBy(t => t.BaseId, StringComparer.Ordinal))
                {
                    row.Threats.Add(ThreatText(state, threat));
                    row.SoonestThreat ??= threat.Deadline;
                }
                view.Fighting.Add(row);
            }
            view.Fighting.Sort(Order);
            foreach (LandFrontState front in state.Fronts.Fronts.Where(f => fronts.Key(f.Id) is LandFronts.FrontKey k && !contact.ContainsKey(k.Index))
                         .OrderBy(f => fronts.FrontName(f.Id), StringComparer.Ordinal))
            {
                string name = fronts.FrontName(front.Id);
                int ours = fronts.HeldIn(front.Id, viewer), theirs = fronts.HeldIn(front.Id, enemy);
                view.Quiet.Add(theirs == 0 ? $"{name}: all ours" : ours == 0 ? $"{name}: all the enemy's" : $"{name}: no fighting");
            }
            int threatened = state.Fronts.Threats.Count(t => t.SideId == viewer);
            view.Note = view.Fighting.Count == 0 ? "No fighting on land now."
                : $"{view.Fighting.Count} front{(view.Fighting.Count == 1 ? "" : "s")} fighting, the most pressing first"
                  + (threatened > 0 ? $"; {threatened} of our bases threatened" : "") + ".";
            return view;
        }

        // The panel's order (see Fronts).
        public static int Order(FrontRow x, FrontRow y)
        {
            if (x.SoonestThreat.HasValue != y.SoonestThreat.HasValue)
                return x.SoonestThreat.HasValue ? -1 : 1;
            if (x.SoonestThreat.HasValue && x.SoonestThreat != y.SoonestThreat)
                return x.SoonestThreat.Value.CompareTo(y.SoonestThreat.Value);
            if (x.Contact != y.Contact)
                return y.Contact.CompareTo(x.Contact);
            return string.CompareOrdinal(x.Name, y.Name);
        }

        // "Overland 30 % · Pusan 64 % (sea lane from Sasebo) · Sasebo 100 % (depot)"; none: "no supply". (H4: feeding
        // ports only those the side knows of) Not `exact` (the enemy's under the fog): its overland supply and the ports serving it that
        // our side knows it holds (every base's holder is on our map), by name only.
        // ((Rework Q1.5) The Fronts window's feed line too: FrontsList.)
        internal static string Feed(CampaignSim sim, (double Land, double Supply, List<(string BaseId, double Value)> Ports) sources, string side, bool exact)
        {
            if (sources.Land < 0)
                return "holds none of it";
            var parts = new List<string>();
            if (!exact)
            {
                if (sources.Land > 0)
                    parts.Add("overland");
                List<string> names = sources.Ports.Select(p => sim.State.Base(p.BaseId)).Where(b => b != null && sim.State.OwnerOf(b.id) == side)
                    .Select(b => b.name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (names.Count > 0)
                    parts.Add($"ports {string.Join(", ", names.Take(4))}{(names.Count > 4 ? $" and {names.Count - 4} more" : "")}");
                return parts.Count == 0 ? "nothing we know of" : string.Join(" · ", parts);
            }
            if (sources.Land > 0)
                parts.Add($"overland {Percent(sources.Land)}");
            foreach (var (id, value) in sources.Ports.Take(4))
            {
                BaseDefinition b = sim.State.Base(id);
                string how = b != null && sim.State.IsDepot(b) ? "depot"
                    : sim.Lanes?.Network?.LanesOf(side).FirstOrDefault(l => l.ToId == id) is SupplyLane lane ? $"sea lane from {sim.State.Base(lane.FromId)?.name ?? lane.FromId}"
                    : "no sea lane";
                parts.Add($"{b?.name ?? id} {Percent(value)} ({how})");
            }
            if (sources.Ports.Count > 4)
                parts.Add($"{sources.Ports.Count - 4} more ports");
            return parts.Count == 0 ? "no supply" : string.Join(" · ", parts);
        }

        // "9 divisions, 2 brigades: 4 armour, 5 infantry, 2 marines · strength 81 %, organisation 70 %".
        public static string OwnDivisions(List<DivisionState> divisions)
        {
            if (divisions.Count == 0)
                return "none";
            int brigades = divisions.Count(d => d.Brigade), whole = divisions.Count - brigades;
            var count = new List<string>();
            if (whole > 0)
                count.Add($"{whole} division{(whole == 1 ? "" : "s")}");
            if (brigades > 0)
                count.Add($"{brigades} brigade{(brigades == 1 ? "" : "s")}");
            string types = string.Join(", ", divisions.GroupBy(d => d.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}"));
            double size = divisions.Sum(LandBattle.Size);
            double strength = divisions.Sum(d => d.Strength * LandBattle.Size(d)) / size;
            return $"{string.Join(", ", count)}: {types} · strength {strength:0} %";
        }

        // The enemy's divisions as seen: in contact and spotted behind, each by type and rough size; or exact with the fog off.
        public static string EnemyDivisions(List<CounterUnit> seen)
        {
            if (seen.Count > 0 && seen.All(u => u.Known == CounterKnowledge.Exact))
                return OwnDivisions(seen.Select(u => u.Division).ToList());
            var parts = new List<string>();
            foreach (var (known, words) in new[] { (CounterKnowledge.Contact, "in contact"), (CounterKnowledge.Spotted, "seen behind the line") })
            {
                List<CounterUnit> units = seen.Where(u => u.Known == known).ToList();
                if (units.Count == 0)
                    continue;
                string types = string.Join(", ", units.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key));
                parts.Add($"{words}: {types}, {Band(units.Sum(u => LandBattle.Size(u.Division)))}");
            }
            parts.Add("the rest unknown");
            return string.Join(" · ", parts);
        }

        // "Pusan: the front is 15 km away; ships should sail by 14:00Z (11 h)", or "Pusan: its ground lost; falls 14:00Z (11 h)".
        public static string ThreatText(CampaignState state, BaseThreat threat)
        {
            string name = state.Base(threat.BaseId)?.name ?? threat.BaseId;
            double hours = (threat.Deadline - state.Now).TotalHours;
            if (threat.CellLost)
                return $"{name}: its ground lost; falls {TimeText.Countdown(state.Now, hours)}";
            return hours > 0 ? $"{name}: the front is {threat.DistanceKm:0} km away; ships should sail by {TimeText.Countdown(state.Now, hours)}"
                : $"{name}: the front is next to it; it falls once its ground is lost";
        }

        // --- The key cities on the map -----------------------------------------------------------------------------------------------

        // (The key cities as a faded dot, the name shown only when zoomed in.) Every key city of the land map, with its
        // tier and its holder now (its cell's); one a base of the same name or within SameAsBaseKm of a base stands for is left out (the base's
        // marker names it already).
        public const double SameAsBaseKm = 15;

        public static List<(string Name, string Tier, GeoPoint At, string Holder)> KeyCities(CampaignSim sim)
        {
            var cities = new List<(string, string, GeoPoint, string)>();
            CampaignState state = sim.State;
            foreach (KeyCityDefinition city in state.Definition.AllKeyCities())
            {
                var at = new GeoPoint(city.lat, city.lon);
                if (state.Definition.bases.Any(b => b.name == city.name || GeoPoint.DistanceNm(new GeoPoint(b.lat, b.lon), at) * 1.852 <= SameAsBaseKm))
                    continue;
                LandCell cell = sim.Fronts?.On == true ? sim.Fronts.Map.CellAt(city.lat, city.lon) ?? sim.Fronts.Map.NearestCell(city.lat, city.lon, 10) : null;
                cities.Add((city.name, city.Tier, at, cell != null ? sim.Fronts.OwnerOf(cell) : null));
            }
            return cities;
        }
    }
}
