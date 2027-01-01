using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // How much of a division a side knows (Rework H4: enemy divisions fogged: the line exact, units in contact by type and rough
    // size, the rest by recon).
    internal enum CounterKnowledge
    {
        // Our own, or any with the fog of war off: everything.
        Exact,
        // An enemy division next to our ground, or a cell behind it (FrontFog's band): its type and rough size only.
        Contact,
        // An enemy division behind its line seen by our reconnaissance (aircraft or ships whose sensors reach it): its type and rough size.
        Spotted,
    }

    // (Rework H4) A division as the map may show it to a side: where (its cell's centre), whose, how known.
    internal sealed class CounterUnit
    {
        public DivisionState Division;
        public bool Ours, UnderAttack;
        internal bool AttackingLine;
        internal int BlindPart;
        public CounterKnowledge Known;
        public GeoPoint At;
        public string CellId;
    }

    // (Rework H4) One counter on the map: the divisions of one side drawn together at a zoom (one, a cell's stack, or a stretch of front far
    // out), its type (the most of them by size), its echelon by their total size, its place (their middle), and for our own their strength.
    internal sealed class CounterStack
    {
        public bool Ours;
        public readonly List<CounterUnit> Units = new List<CounterUnit>();
        public GeoPoint At;
        public string Type;
        public FrontCounters.Echelon Echelon;
        // Ours: the strength and organisation (% of full) weighed by size; -1 for the enemy's (never shown).
        public double Strength = -1, Organisation = -1;
        // A key that stays while the stack holds the same divisions (the map reuses its element).
        public string Key;
        public int Count => Units.Count;
    }

    // (Rework H4) The division counters' rules, pure and tested (FrontMapTests):
    // FOG (Visible): our divisions exact; the enemy's next to our ground (in contact) by type and rough size; the rest only where one of our
    //   aircraft or ships at sea sees that far (Recce: the map's own sensors, Detection.SensorsOf's surface ranges, bases left out: "aircraft
    //   or ships whose sensors reach that land"), as roughly; none else. The fog of war off (campaign.json, the test menu): all exact.
    //   Now FrontFog.Sight's rule, the map's land shade's too: "in contact" two cells deep, the recce by cell.
    // AGGREGATION (Aggregate: aggregated when zoomed out, e.g. one counter per stack or per stretch of front with a count): one
    //   side's counters within StackPx of each other on the screen are one (a grid of StackPx cells at the zoom, in the campaign's degrees
    //   (the map is equirectangular: one scale for both), then the grid's neighbours closer than MergeShare of it merged); the zoom taken in
    //   half-steps of its scale (ZoomLevel), so a stack holds while the zoom stays in its step and the map only moves.
    // FADES (as the base names, Data/MapLabelFade, in its steps): the key cities' dots faded always (CityDotAlpha), their names only zoomed
    //   in (CityNameFullPpd, gone under CityNameGonePpd); the line thinner far out (LineWidth), its teeth only from TeethPpd. (H4)
    //   A capital's name from the opening zoom (as the base names, CityNameOpacity with its tier). The key cities'
    //   names and dots by tier (CityNameOpacity, CityDotOpacity), the borders (BorderOpacity). (Rework I1c: zoomed out, divisions
    //   merge into real named corps) The division counters whole from FrontCorps.DivisionsFullPpd, gone at FrontCorps.CorpsFullPpd, where
    //   the corps counters (FrontCorps) are whole: they replace H4's far-out counters per stretch of front and its 30 px clusters there.
    internal static class FrontCounters
    {
        public enum Echelon
        {
            Brigade,
            Division,
            Corps,
            Army,
        }

        public const double StackPx = 30, MergeShare = 0.75;
        // (Pixels a degree, as MapLabelFade: the opening view about 22, a zoom step out 11, two 5.5. (Rework I1c) The division counters
        // whole some three zoom steps in from where the corps are, the corps and army counters short of that:
        // FrontCorps.)
        public const double CounterFullPpd = FrontCorps.DivisionsFullPpd, CounterGonePpd = FrontCorps.CorpsLastPpd;
        public const double CityDotAlpha = 0.55;
        // (Capitals' names appear only when the minor base names do, together with them; other cities one zoom step later;
        // the dots fade in just before their names; the same MapLabelFade thresholds as the bases.) A capital's name fades with the base names (MapLabelFade: 16-24 px a degree); another key city's a
        // zoom step (x2) later (32-48); each dot ahead of its name by DotLead (a capital's 12.8-19.2, another's 25.6-38.4).
        public const double CapitalNameGonePpd = MapLabelFade.GonePpd, CapitalNameFullPpd = MapLabelFade.FullPpd;
        public const double CityNameStep = 2, DotLead = 1.25;
        public const double LineFullPpd = 12, LineThinPpd = 4, LineThinShare = 0.6, TeethPpd = 8;
        // (Subtle, under the front line, faded when zoomed far out.) The country borders' opacity at full, whole from
        // BorderFullPpd (the opening view's 22 a degree is past it), gone at BorderGonePpd (two zoom steps out).
        public const double BorderAlpha = 0.5, BorderFullPpd = 8, BorderGonePpd = 4;

        // --- Fog -------------------------------------------------------------------------------------------------------------------

        // The divisions `viewer` may see on the map, with how (see the class): `recce`, where its aircraft and ships at sea are and how far
        // each sees the surface (nm). In the divisions' order.
        // The fog as the map's land shade has it (FrontFog.Sight: the band BandCells deep behind the line as "in contact", the
        // recce's cells as spotted), so a counter shows exactly where the land is clear. (Counters drawn evenly along the line,
        // one per sector at its centre.) One of ours holding a sector in place is drawn at its sector's centre (LandBattle.SectorInPlace); the
        // others, and every enemy one, where they stand.
        public static List<CounterUnit> Visible(CampaignState state, LandFronts fronts, string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            var units = new List<CounterUnit>();
            if (fronts == null || !fronts.On)
                return units;
            bool fog = state.Definition.fogOfWar;
            byte[] sight = fog ? FrontFog.Sight(fronts, viewer, recce) : null;
            foreach (var item in VisiblePositions(state, fronts, viewer, sight))
                units.Add(new CounterUnit { Division = item.Division, Ours = item.Ours, Known = item.Known,
                    At = item.At, CellId = item.Cell.Id });
            return units;
        }

        // The map and replication must use exactly the same visibility and
        // sector placement rules. The publisher can reuse a verified sight grid.
        internal static IEnumerable<(DivisionState Division, bool Ours, CounterKnowledge Known, GeoPoint At, LandCell Cell)>
            VisiblePositions(CampaignState state, LandFronts fronts, string viewer, byte[] sight,
                IReadOnlyList<(GeoPoint At, double Nm)> recce = null)
        {
            bool fog = state.Definition.fogOfWar;
            foreach (DivisionState d in state.Fronts.Divisions)
            {
                if (fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                bool ours = d.SideId == viewer;
                CounterKnowledge? known = ours || !fog ? CounterKnowledge.Exact
                    : sight[cell.Index] == FrontFog.Band || sight[cell.Index] == FrontFog.Own ? CounterKnowledge.Contact
                    : sight[cell.Index] == FrontFog.Recce || FrontFog.Spotted(cell.Centre, recce) ? CounterKnowledge.Spotted
                    : (CounterKnowledge?)null;
                if (known == null)
                    continue;
                // (Only ours, and only while in place: the enemy's where seen, never his sector plan.)
                LandCell at = ours && fronts.Battle?.SectorInPlace(d) is FrontSectors.Sector sector ? fronts.Map.Cells[sector.Centre] : cell;
                yield return (d, ours, known.Value, at.Centre, cell);
            }
        }

        // ((Audit L09) What the division counters show of `units`, as one number: each division's id, side, how known, place, type,
        // size, strength and organisation, in order. The map fills its counters again only when it changes (the hour and the recce re-key the
        // list far more often than any of these change). Not saved, never compared across runs.)
        public static long Signature(IReadOnlyList<CounterUnit> units)
        {
            long hash = units.Count;
            unchecked
            {
                foreach (CounterUnit u in units)
                {
                    DivisionState d = u.Division;
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(d.Id ?? "");
                    hash = hash * 31 + (u.Ours ? 1 : 2) * 7 + (int)u.Known;
                    hash = hash * 31 + BitConverter.DoubleToInt64Bits(u.At.Lat);
                    hash = hash * 31 + BitConverter.DoubleToInt64Bits(u.At.Lon);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(d.Type ?? "");
                    hash = hash * 31 + BitConverter.DoubleToInt64Bits(LandBattle.Size(d));
                    hash = hash * 31 + BitConverter.DoubleToInt64Bits(d.Strength);
                    hash = hash * 31 + BitConverter.DoubleToInt64Bits(d.Organisation);
                }
            }
            return hash;
        }

        // A cell next to ground `side` holds (the line: known to both).
        public static bool InContact(LandFronts fronts, LandCell cell, int side)
        {
            if (side == LandFronts.None || !fronts.Contact[cell.Index])
                return false;
            foreach (int x in fronts.Next[cell.Index])
                if (fronts.Owner[x] == side)
                    return true;
            return false;
        }

        public static bool Seen(GeoPoint at, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            if (recce == null)
                return false;
            foreach (var (from, nm) in recce)
                if (nm > 0 && Math.Abs(from.Lat - at.Lat) * 60 <= nm && GeoPoint.DistanceNm(from, at) <= nm)
                    return true;
            return false;
        }

        // --- Aggregation -----------------------------------------------------------------------------------------------------------

        // The zoom's half-step (pixels a degree as 2^(level/2)): the stacks change only when it does.
        public static int ZoomLevel(double ppd) => ppd > 0 ? (int)Math.Round(2 * Math.Log(ppd, 2)) : int.MinValue;

        public static double PpdOf(int level) => Math.Pow(2, level / 2.0);

        // The counters at `ppd` (see the class): each side's apart, in a stable order (ours first, then west to east, north to south).
        public static List<CounterStack> Aggregate(IEnumerable<CounterUnit> units, double ppd)
        {
            double deg = StackPx / PpdOf(ZoomLevel(Math.Max(0.5, ppd)));
            var stacks = new List<CounterStack>();
            foreach (var side in units.GroupBy(u => u.Ours).OrderByDescending(g => g.Key))
            {
                // The grid.
                var cells = new SortedDictionary<(long X, long Y), List<CounterUnit>>();
                foreach (CounterUnit u in side)
                {
                    var key = ((long)Math.Floor(u.At.Lon / deg), (long)Math.Floor(u.At.Lat / deg));
                    if (!cells.TryGetValue(key, out List<CounterUnit> list))
                        cells[key] = list = new List<CounterUnit>();
                    list.Add(u);
                }
                var groups = cells.Values.Select(l => l.ToList()).ToList();
                // The neighbours closer than MergeShare of a grid cell merged, nearest first, until none.
                bool merged = true;
                var middles = groups.Select(Middle).ToList();
                while (merged && groups.Count > 1)
                {
                    merged = false;
                    double best = MergeShare * deg;
                    int bi = -1, bj = -1;
                    for (int i = 0; i < groups.Count; i++)
                        for (int j = i + 1; j < groups.Count; j++)
                        {
                            double d = Math.Max(Math.Abs(middles[i].Lat - middles[j].Lat), Math.Abs(middles[i].Lon - middles[j].Lon));
                            if (d < best)
                                (best, bi, bj) = (d, i, j);
                        }
                    if (bi >= 0)
                    {
                        groups[bi].AddRange(groups[bj]);
                        groups.RemoveAt(bj);
                        middles.RemoveAt(bj);
                        middles[bi] = Middle(groups[bi]);
                        merged = true;
                    }
                }
                foreach (List<CounterUnit> group in groups)
                    stacks.Add(StackOf(group, side.Key));
            }
            return stacks.OrderByDescending(s => s.Ours).ThenBy(s => s.At.Lon).ThenByDescending(s => s.At.Lat).ThenBy(s => s.Key, StringComparer.Ordinal).ToList();
        }

        private static GeoPoint Middle(List<CounterUnit> units) => new GeoPoint(units.Average(u => u.At.Lat), units.Average(u => u.At.Lon));

        // ((Land unit plates) Also the map's stack plates' own: one place's divisions, for today's division tooltip.)
        internal static CounterStack StackOf(List<CounterUnit> units, bool ours)
        {
            units.Sort((a, b) => string.CompareOrdinal(a.Division.Id, b.Division.Id));
            var stack = new CounterStack { Ours = ours, At = Middle(units), Key = (ours ? "o:" : "e:") + string.Join(",", units.Select(u => u.Division.Id)) };
            stack.Units.AddRange(units);
            double size = units.Sum(u => LandBattle.Size(u.Division));
            stack.Type = units.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Sum(u => LandBattle.Size(u.Division))).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
            stack.Echelon = EchelonOf(size);
            if (ours)
            {
                stack.Strength = units.Sum(u => u.Division.Strength * LandBattle.Size(u.Division)) / size;
                stack.Organisation = units.Sum(u => u.Division.Organisation * LandBattle.Size(u.Division)) / size;
            }
            return stack;
        }

        // The echelon of a total size (a brigade a third of a division): a brigade, a division (to 1.5), a corps (to 4), an army.
        public static Echelon EchelonOf(double size) => size < 0.75 ? Echelon.Brigade : size <= 1.5 ? Echelon.Division : size <= 4 ? Echelon.Corps : Echelon.Army;

        // NATO's size marks: X, XX, XXX, XXXX.
        public static string Mark(Echelon echelon) => echelon switch
        {
            Echelon.Brigade => "X",
            Echelon.Division => "XX",
            Echelon.Corps => "XXX",
            _ => "XXXX",
        };

        public static string Word(Echelon echelon) => echelon switch
        {
            Echelon.Brigade => "brigade",
            Echelon.Division => "division",
            Echelon.Corps => "corps",
            _ => "army",
        };

        // (H4: enemy sizes in bands only, never an echelon mark from the exact total) The mark over a counter: ours
        // its echelon; the enemy's (fogged) its band, X brigade-sized, XX division-sized, XX+ several divisions; exact with the fog off.
        public static string MarkOf(CounterStack stack)
        {
            if (stack.Ours || stack.Units.All(u => u.Known == CounterKnowledge.Exact))
                return Mark(stack.Echelon);
            double size = stack.Units.Sum(u => LandBattle.Size(u.Division));
            return size < 0.75 ? "X" : size <= 1.5 ? "XX" : "XX+";
        }

        // --- Fades -----------------------------------------------------------------------------------------------------------------

        // (Rework I1c) The division counters: as the corps counters fade out (FrontCorps.CorpsOpacity, its complement).
        public static double CounterOpacity(double ppd) => Ramp(ppd, CounterGonePpd, CounterFullPpd);

        // A key city's dot, by its tier: ahead of its name by DotLead.
        public static double CityDotOpacity(double ppd, string tier = null) => CityDotAlpha * CityNameOpacity(ppd * DotLead, tier);

        // A key city's name, by its tier (see the constants): a capital's from where the base names are whole, another's a zoom
        // step later.
        public static double CityNameOpacity(double ppd, string tier = null)
        {
            double step = tier == KeyCityDefinition.Capital ? 1 : CityNameStep;
            return Ramp(ppd, CapitalNameGonePpd * step, CapitalNameFullPpd * step);
        }

        // The country borders' opacity at a zoom (see the constants).
        public static double BorderOpacity(double ppd) => BorderAlpha * Ramp(ppd, BorderGonePpd, BorderFullPpd);

        // The line's width as a share of its full width: whole from LineFullPpd, LineThinShare at LineThinPpd and below.
        public static double LineWidth(double ppd) =>
            double.IsNaN(ppd) || ppd >= LineFullPpd ? 1 : ppd <= LineThinPpd ? LineThinShare : LineThinShare + (1 - LineThinShare) * (ppd - LineThinPpd) / (LineFullPpd - LineThinPpd);

        public static bool Teeth(double ppd) => !(ppd < TeethPpd);

        // 0 at `gone` and below, 1 at `full` and above, in MapLabelFade's steps between (a zoom sets the elements again only when it changes).
        private static double Ramp(double ppd, double gone, double full)
        {
            if (double.IsNaN(ppd) || ppd >= full)
                return 1;
            if (ppd <= gone)
                return 0;
            return Math.Round((ppd - gone) / (full - gone) / MapLabelFade.Step) * MapLabelFade.Step;
        }
    }
}
