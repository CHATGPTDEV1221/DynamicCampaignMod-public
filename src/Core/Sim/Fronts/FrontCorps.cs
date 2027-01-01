using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I1c) What a division is doing, as the corps card and tooltip say it (FrontCorps.PostureOf).
    internal enum CorpsPosture
    {
        Holding,
        Attacking,
        Reserve,
        Withdrawing,
        CutOff,
    }

    // A friendly plate needs the host's assessment, not its private plans,
    // routes, supply network or the positions of hidden enemy formations.
    internal struct FormationStatus : IEquatable<FormationStatus>
    {
        [Newtonsoft.Json.JsonProperty("p", DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public CorpsPosture Posture;
        [Newtonsoft.Json.JsonProperty("m", DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool Moving;
        [Newtonsoft.Json.JsonProperty("r", DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool Marching;
        [Newtonsoft.Json.JsonProperty("d", DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int Direction;
        [Newtonsoft.Json.JsonProperty("s", Required = Newtonsoft.Json.Required.Always)] public double Supply;
        [Newtonsoft.Json.JsonProperty("o", Required = Newtonsoft.Json.Required.Always)] public double Organisation;
        [Newtonsoft.Json.JsonProperty("c")] public long? CutSince;

        public bool Equals(FormationStatus other) =>
            Posture == other.Posture && Moving == other.Moving && Marching == other.Marching &&
            Direction == other.Direction && Supply == other.Supply && Organisation == other.Organisation &&
            CutSince == other.CutSince;

        internal bool Valid(long now) =>
            Posture >= CorpsPosture.Holding && Posture <= CorpsPosture.CutOff &&
            Direction >= -1 && Direction <= 1 && (Direction == 0 || Posture == CorpsPosture.Attacking) &&
            Supply >= 0 && Supply <= 100 && Organisation >= 0 && Organisation <= 100 &&
            (!CutSince.HasValue || Posture == CorpsPosture.CutOff && CutSince >= 0 && CutSince <= now);
    }

    // (Rework I1c) One corps counter: a corps' (or army's) divisions a side may see on one front, in one place (FrontCorps.Groups), or
    // far out several corps of a side merged where their counters would overlap (FrontCorps.Merge). Its corps (the largest first), its
    // divisions as the fog shows them, its place (their middle), its type (the most of them by size), and what the counter shows: the mark
    // above, the count beside (ours exact, the enemy's a size band), its name (ours always, the enemy's once identified), the line under it
    // (cut off, a detachment); ours with their strength, organisation and supply (size-weighed, % of full).
    internal sealed class CorpsCounter
    {
        public bool Ours;
        public string Key, FrontId;
        public readonly List<CorpsDefinition> Corps = new List<CorpsDefinition>();
        // The corps' id (its first, or "~<front>" for divisions no corps took: FrontCorps.Resolve found none of their side).
        public string CorpsId;
        public readonly List<CounterUnit> Units = new List<CounterUnit>();
        public GeoPoint At;
        public string Type;
        public double Size;
        public double Strength = -1, Organisation = -1, Supply = -1;
        // Ours, or the fog off: every figure exact.
        public bool Exact;
        // The enemy's: named (one of its divisions once in contact or seen by recce: FrontCorps.Identify); ours always.
        public bool Identified;
        // The enemy's seen only by recce (the counter's dashed frame).
        public bool Spotted;
        // Every division of it cut off: the hours since the last of them was (else -1).
        public int CutOffHours = -1;
        // A detachment: a corps' smaller part on a front, its divisions over CorpsSpreadKm from the main body.
        public bool Detached;
        public string Name, Mark, Count, Sub;
        // ((Rework I1c: armies far, corps closer) An army-level counter (FrontCorps.Armies): the corps of one command
        // (Parent) on a front; the corps in it (Formations: "N CORPS" under ours; its count box its divisions, as every counter's).
        public bool Army;
        // ((Fog) A local merge of the enemy's unidentified formations by nearness (FrontCorps.Decide): XX+, a band,
        // FrontCorps.BlindName, no command implied.)
        public bool Blind;
        public string Parent;
        public int Formations = 1;
        // (Where it is drawn: At, or pushed off a neighbour it would overlap (FrontCorps.Spread); moved far, a leader line to At.)
        public GeoPoint Shown;
        public bool Leader;
        // ((Too big when zoomed out.) Its name and the line under it left to the tooltip at this zoom (FrontCorps.CounterNamed);
        // set by Layout, so the spreading reckons the box as drawn.)
        public bool Unnamed;

        public bool CutOff => CutOffHours >= 0;
        // (Several field formations: a support one joined at the army step doesn't make it a merge.)
        public bool Merged => Corps.Count(k => !k.support) > 1 && !Army;
        public int Divisions => Units.Count;
        // ((No stack shown when there is only one.) The frames drawn, 1 to 3: one a division as far as the count goes;
        // an enemy unidentified by its band, never by a count the fog hides.)
        public int Frames => Exact ? Math.Max(1, Math.Min(3, Divisions)) : Size < 0.75 ? 1 : Size <= 1.5 ? 2 : 3;
    }

    // (Rework I1c: at mid zoom each corps on screen outlined by a dashed bracket in its side's colour, with a name tab) A corps'
    // outline at a zoom step: a hull round its divisions' places, RadiusPx out, in pixels at Ppd from Anchor (its top-left corner, x east, y
    // south: the map is equirectangular); its tab's place (the hull's top) and text.
    internal sealed class CorpsBracket
    {
        public bool Ours;
        public string Key, Label;
        public CorpsCounter Group;
        public GeoPoint Anchor, Tab;
        public double Ppd, Width, Height;
        public readonly List<(double X, double Y)> Outline = new List<(double, double)>();
    }

    // (Rework I1c) The corps card's figures (UI/Corps/CorpsCardViewModel binds them).
    internal sealed class CorpsCardView
    {
        public string CorpsId, FrontId, Name, Line, Lead, Facing, Type, Mark;
        public bool Ours, CutOff;
        public int Divisions, OnLine, InReserve, FrontCells, CutOffHours;
        public double Strength, Organisation, Supply;
        // The changes over the last 24 h (whole per cent), null without a day's history.
        public int? Strength24, Organisation24, Supply24;
        public readonly List<int> StrengthTrend = new List<int>(), OrganisationTrend = new List<int>();
        public readonly List<CorpsCardRow> Rows = new List<CorpsCardRow>();
        // Its line cells (indices: the map ticks them) and the place to show.
        public readonly List<int> Cells = new List<int>();
        public readonly List<string> Recent = new List<string>();
        public GeoPoint At;
    }

    // (Rework I1c) A corps counter's tooltip as parts (FrontCorps.TipView): the meters' label, value (%) and 24 h change; the rows'
    // name, posture (none: a corps of an army-level counter) and note.
    internal sealed class CorpsTipView
    {
        public string Head, Tag, Summary;
        public readonly List<(string Label, double Value, int? Change)> Meters = new List<(string, double, int?)>();
        public readonly List<(string Name, CorpsPosture? Posture, string Note)> Rows = new List<(string, CorpsPosture?, string)>();
        public readonly List<string> Notes = new List<string>();
    }

    internal sealed class CorpsCardRow
    {
        public string DivisionId, Name, Detail, Type;
        public bool Brigade, Attached;
        public CorpsPosture Posture;
        public double Strength, Organisation, Supply;
    }

    // (Rework I1c) The land war's corps: zoomed out, a side's divisions
    // merge into the REAL NAMED corps and armies they belong to (campaign.json "landWar" "corps", each division's "corps": the period's orders
    // of battle), not into pixel clusters or stretches of front. Pure but for the state it keeps (FrontCorpsState), tested
    // in CorpsTests:
    // - WHO BELONGS (CorpsIdOf): a division of the order of battle its own corps, by its name (an older save's too: nothing to migrate); one with
    //   none (a territorial, a reinforcement, a landing's division) ATTACHED (Resolve: attached to the nearest corps on its front)
    //   to the corps of its side whose divisions' middle on its front is nearest it; none of its side there, the nearest of its side and nation
    //   anywhere, then of its side. (The simpler stable rule: it stays attached, through any march, until it stands on
    //   another front; there it is attached again, once.) Kept in the save (FrontCorpsState.Attached); the card marks it "attached".
    // - THE COUNTERS (Groups): one per corps per front, from the divisions the fog lets the viewer see (FrontCounters.Visible), at their middle; a
    //   corps' part over CorpsSpreadKm from its main body on a front its own counter ("detached"). Ours: XXX (XXXX an army), the dominant type's
    //   symbol, the exact count, the strength bar, the name. The enemy's: the mark and name only once IDENTIFIED (an unidentified
    //   enemy keeps XX+ and a size band, an identified army XXXX and its name; Identify: one of its divisions once in contact with our line or
    //   seen by our recce, the rule FrontCounters.Visible's fog draws by; kept for good in the save; package O may refine it), its size a band
    //   (Band) of what is seen. With the fog off, everything exact and named. CUT OFF: every division of it in a pocket (LandFronts.CutOff, one
    //   once supplied: a beachhead never linked is no pocket), the hours since in the line under it.
    // - FAR OUT (armies far, corps closer; Armies): one counter per army or army group (the corps' "parent" command) per
    //   front, XXXX (XXXXX over armies), its divisions in the count box as every counter's (the enemy's a band), "N CORPS" under ours, the
    //   enemy's name once one of its corps is identified; a support command (special forces, marines, airborne troops) with the nearest field
    //   army; an army without a command over its corps named by the front ("KOREA · 7 CORPS"), the enemy's by his largest identified
    //   formation "+ others". Never merged: counters pushed apart (Spread). In the corps band only a corps' own parts nearly on top of each
    //   other merge (Merge): every corps keeps its counter unless crowded: (merge locally when crowded) where
    //   a front's labels pile up the corps of one command merge into its counter, as at the army step (Local, Decide), decided at most once a
    //   campaign day for each front, side and half-step; elsewhere, and zoomed in, the corps stay corps.
    // - MID ZOOM (Brackets): each corps (ours, the enemy's identified ones) outlined round its divisions, made only on a zoom's half-step or a
    //   new set of divisions, never per frame (UI/Map/FrontLayer).
    // - EACH HOUR (Step, after the land war's): the attachments, the pockets' hours, each corps' figures on an open front (History, at most
    //   HistoryHours: the card's 72 h trend, the tooltip's 24 h change), the enemy formations our side identifies.
    // - THE ZOOM LADDER (ArmyOpacity, CorpsOpacity, FrontCounters.CounterOpacity, BracketOpacity): the
    //   army-level counters to ArmyFullPpd, the corps from CorpsFullPpd to CorpsLastPpd, the divisions from DivisionsFullPpd, a cross-fade at
    //   each change; the brackets with the divisions up to BracketsFullPpd, gone at BracketsGonePpd (zoomed in: divisions alone).
    internal sealed class FrontCorps
    {
        public const int HistoryHours = 72;
        public const double CorpsSpreadKm = 150;
        // ((Armies far, corps closer: a zoom step x2, the opening view 22.6) The
        // army-level counters whole to ArmyFullPpd (the opening view and a step in), cross-fading to the corps by CorpsFullPpd (two steps in:
        // Korea's front-line corps 25-35 px apart), the corps whole to CorpsLastPpd (two steps more; the corps views are at 95 and
        // 250), cross-fading to the divisions by DivisionsFullPpd (three steps after the corps arrive); the brackets with the divisions, whole
        // to BracketsFullPpd (the mid zoom is 440), gone at BracketsGonePpd. (The map's deepest zoom is the game's: a level past it is
        // simply not reached.)
        public const double ArmyFullPpd = 45.25, CorpsFullPpd = 90.5, CorpsLastPpd = 362, DivisionsFullPpd = 512, BracketsFullPpd = 724, BracketsGonePpd = 1024;
        // (Counters merged only when nearly on top of each other (20 x 15 px), within one front and side (on the map only a corps' a neighbour nearer than
        // parts: Layout); the others pushed apart instead (Spread).)
        public const double MergeWidthPx = 20, MergeHeightPx = 15, BracketRadiusPx = 20;
        // ((Too big when zoomed out.) The corps and army counters whole only from CorpsLastPpd in, shrinking on a log scale to
        // CounterSmallest at CorpsFullPpd and out; their names and lines only from CounterNamesPpd (a smaller name can't be read: the tooltip has it).)
        public const double CounterSmallest = 0.6, CounterNamesPpd = 256;
        // (The outline's circle round each division: so many points.)
        private const int CirclePoints = 12;

        private readonly CampaignState _state;
        private readonly LandFronts _fronts;
        private readonly Dictionary<string, CorpsDefinition> _byId = new Dictionary<string, CorpsDefinition>(StringComparer.Ordinal);
        // The order of battle's divisions' corps, by division name.
        private readonly Dictionary<string, string> _historical = new Dictionary<string, string>(StringComparer.Ordinal);
        // The divisions a Resolve last saw (so it looks for gone ones only when the count changes).
        private int _resolvedDivisions = -1;


        public FrontCorps(CampaignState state, LandFronts fronts)
        {
            _state = state;
            _fronts = fronts;
            foreach (CorpsDefinition c in state.Definition.landWar?.corps ?? new List<CorpsDefinition>())
                if (c?.id != null)
                    _byId[c.id] = c;
            foreach (DivisionDefinition d in state.Definition.OrderOfBattle())
                if (d?.name != null && d.corps != null && _byId.ContainsKey(d.corps))
                    _historical[d.name] = d.corps;
            if (fronts?.On == true)
                fronts.Stepped += () => Step(_state.Fronts.SteppedThrough);
        }

        public bool On => _fronts?.On == true;

        private FrontCorpsState Kept => _state.Fronts.Corps;

        public CorpsDefinition Definition(string id) => id != null && _byId.TryGetValue(id, out CorpsDefinition c) ? c : null;

        public IEnumerable<CorpsDefinition> All => _byId.Values;

        // --- Who belongs -------------------------------------------------------------------------------------------------------------

        // A division's corps: its own (the order of battle's, by name), else the one it is attached to; null for none yet.
        public string CorpsIdOf(DivisionState d)
        {
            if (d == null)
                return null;
            if (DisplayOnly) return d.DisplayCorps;
            if (d.Name != null && _historical.TryGetValue(d.Name, out string own))
                return own;
            return Kept.Attached.TryGetValue(d.Id, out CorpsAttachment a) && _byId.ContainsKey(a.Corps ?? "") ? a.Corps : null;
        }

        // Attached at runtime (no corps of its own in campaign.json).
        public bool IsAttached(DivisionState d) => d != null && !(d.Name != null && _historical.ContainsKey(d.Name));

        // (See the class) Every division with no corps of its own and no attachment good for the front it stands on attached; the attachments
        // of divisions gone forgotten. Cheap when nothing is new: a look-up a division. The number attached.
        // Never invent attachments by running the host's assignment
        // algorithm on a visibility-filtered set of divisions.
        internal bool DisplayOnly;
        internal Multiplayer.SharedFronts Display;

        public int Resolve()
        {
            if (DisplayOnly || !On || _byId.Count == 0)
                return 0;
            List<DivisionState> divisions = _state.Fronts.Divisions;
            SortedDictionary<string, CorpsAttachment> attached = Kept.Attached;
            if (divisions.Count != _resolvedDivisions)
            {
                _resolvedDivisions = divisions.Count;
                if (attached.Count > 0)
                {
                    var alive = new HashSet<string>(divisions.Select(d => d.Id), StringComparer.Ordinal);
                    foreach (string gone in attached.Keys.Where(id => !alive.Contains(id)).ToList())
                        attached.Remove(gone);
                }
            }
            List<(DivisionState Division, LandCell Cell, string Front)> wanted = null;
            foreach (DivisionState d in divisions)
            {
                if (d.Name != null && _historical.ContainsKey(d.Name) || _fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                string front = _fronts.FrontOf(cell);
                if (attached.TryGetValue(d.Id, out CorpsAttachment a) && _byId.ContainsKey(a.Corps ?? "")
                    && (a.Front == front || d.MarchTo != null || d.MovingTo != null))
                    continue;
                (wanted ??= new List<(DivisionState, LandCell, string)>()).Add((d, cell, front));
            }
            if (wanted == null)
                return 0;
            // (The order of battle's divisions' middles: by side, front and corps, and by side and corps anywhere.)
            var onFront = new Dictionary<(string Side, string Front, string Corps), (double Lat, double Lon, int N)>();
            var anywhere = new Dictionary<(string Side, string Corps), (double Lat, double Lon, int N)>();
            foreach (DivisionState d in divisions)
            {
                if (d.Name == null || !_historical.TryGetValue(d.Name, out string corps) || _fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                var key = (d.SideId, _fronts.FrontOf(cell), corps);
                onFront.TryGetValue(key, out var f);
                onFront[key] = (f.Lat + cell.Centre.Lat, f.Lon + cell.Centre.Lon, f.N + 1);
                anywhere.TryGetValue((d.SideId, corps), out var w);
                anywhere[(d.SideId, corps)] = (w.Lat + cell.Centre.Lat, w.Lon + cell.Centre.Lon, w.N + 1);
            }
            int made = 0;
            foreach (var (d, cell, front) in wanted)
            {
                string best = Nearest(cell.Centre, onFront.Where(e => e.Key.Side == d.SideId && e.Key.Front == front).Select(e => (e.Key.Corps, e.Value)))
                              ?? Nearest(cell.Centre, anywhere.Where(e => e.Key.Side == d.SideId && Definition(e.Key.Corps)?.nation == d.Nation).Select(e => (e.Key.Corps, e.Value)))
                              ?? Nearest(cell.Centre, anywhere.Where(e => e.Key.Side == d.SideId).Select(e => (e.Key.Corps, e.Value)));
                if (best == null)
                    continue;
                attached[d.Id] = new CorpsAttachment { Corps = best, Front = front };
                made++;
            }
            return made;
        }

        private static string Nearest(GeoPoint at, IEnumerable<(string Corps, (double Lat, double Lon, int N) Sum)> candidates)
        {
            string best = null;
            double nearest = double.MaxValue;
            foreach (var (corps, sum) in candidates)
            {
                if (sum.N <= 0)
                    continue;
                double nm = GeoPoint.DistanceNm(at, new GeoPoint(sum.Lat / sum.N, sum.Lon / sum.N));
                if (nm < nearest - 1e-9 || Math.Abs(nm - nearest) <= 1e-9 && string.CompareOrdinal(corps, best) < 0)
                    (best, nearest) = (corps, nm);
            }
            return best;
        }

        // --- Each hour -----------------------------------------------------------------------------------------------------------------

        // ((The hourly step's cost.) The figures recorded every RecordEveryHours (the 72 h trend at 3 h, the hours
        // between filled), the recce looked at every RecceEveryHours and only while an enemy formation out of contact is still unnamed.)
        public const int RecordEveryHours = 3, RecceEveryHours = 6;

        // Our reconnaissance (a side's aircraft and ships at sea and how far each sees the surface: Detection.RecceOf, set by CampaignSim);
        // null, none (a test). (Own state, the map is a view.) Asked here, never by the map.
        public Func<string, IReadOnlyList<(GeoPoint At, double Nm)>> Recce;

        // (See the class) After the land war's hour: the attachments, the pockets, the figures, the names our side has found.
        public void Step(DateTime hour)
        {
            if (!On)
                return;
            Resolve();
            Pockets(hour);
            if (hour.Hour % RecordEveryHours == 0)
                Record(hour);
            string viewer = _state.PlayerSideId;
            if (viewer != null && _state.Definition.fogOfWar)
                Look(viewer, hour.Hour % RecceEveryHours == 0 ? Recce : null);
            // ((The daily decision from the state, not from when it's first made.) The day's local merges, at its first
            // hour, from the state then (DecideDay).
            if (viewer != null && _wanted.Count > 0)
                DecideDay(viewer, _state.Definition.fogOfWar ? Recce?.Invoke(viewer) : null);
        }

        // A division in a pocket: cut off (LandFronts.CutOff) after it had once been supplied (a beachhead never linked to a port is none).
        public bool InPocket(DivisionState d) =>
            d?.Presented is FormationStatus shown ? shown.Posture == CorpsPosture.CutOff :
            d != null && d.WasSupplied && _fronts.Map.Cell(d.CellId) is LandCell cell && _fronts.CutOff(cell.Index, _fronts.SideIndex(d.SideId));

        private void Pockets(DateTime hour)
        {
            SortedDictionary<string, DateTime> since = Kept.CutOffSince;
            var cut = new HashSet<string>(StringComparer.Ordinal);
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (InPocket(d))
                {
                    cut.Add(d.Id);
                    if (!since.ContainsKey(d.Id))
                        since[d.Id] = hour;
                }
            if (since.Count > cut.Count)
                foreach (string id in since.Keys.Where(id => !cut.Contains(id)).ToList())
                    since.Remove(id);
        }

        // A division's figures as the card shows them: strength, organisation as a share of its full, supply (%).
        private (double Strength, double Organisation, double Supply) Figures(DivisionState d, LandCell cell)
        {
            if (d.Presented is FormationStatus shown) return (d.Strength, shown.Organisation, shown.Supply);
            double full = _fronts.Battle?.FullOrganisation(d) ?? 0;
            double organisation = full > 0 ? 100 * d.Organisation / full : d.Organisation;
            return (d.Strength, Math.Max(0, Math.Min(100, organisation)), 100 * _fronts.SupplyAt(cell, d.SideId));
        }

        // Each corps with a division on an open front: its figures this hour (size-weighed), into its history.
        private void Record(DateTime hour)
        {
            var open = new Dictionary<string, bool>(StringComparer.Ordinal);
            var sums = new Dictionary<string, (double Size, double Strength, double Organisation, double Supply)>(StringComparer.Ordinal);
            foreach (DivisionState d in _state.Fronts.Divisions)
            {
                if (CorpsIdOf(d) is not string corps || _fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                string front = _fronts.FrontOf(cell);
                if (!open.TryGetValue(front, out bool isOpen))
                    open[front] = isOpen = _state.Fronts.Front(front)?.Open == true;
                if (!isOpen && !sums.ContainsKey(corps))
                    continue;
                double size = LandBattle.Size(d);
                var (strength, organisation, supply) = Figures(d, cell);
                sums.TryGetValue(corps, out var s);
                sums[corps] = (s.Size + size, s.Strength + strength * size, s.Organisation + organisation * size, s.Supply + supply * size);
            }
            foreach (var entry in sums)
                if (entry.Value.Size > 0)
                    Add(entry.Key, hour, entry.Value.Strength / entry.Value.Size, entry.Value.Organisation / entry.Value.Size, entry.Value.Supply / entry.Value.Size);
        }

        // An hour's figures into a corps' history: the hours missed since its last filled with its last (a gap of HistoryHours or more starts it
        // again), the same hour again replacing it, at most HistoryHours kept.
        public void Add(string corps, DateTime hour, double strength, double organisation, double supply)
        {
            SortedDictionary<string, CorpsHistory> all = Kept.History;
            if (!all.TryGetValue(corps, out CorpsHistory h))
                all[corps] = h = new CorpsHistory();
            int s = (int)Math.Round(strength), o = (int)Math.Round(organisation), p = (int)Math.Round(supply);
            if (h.Strength.Count > 0 && hour <= h.Last)
            {
                h.Strength[h.Strength.Count - 1] = s;
                h.Organisation[h.Organisation.Count - 1] = o;
                h.Supply[h.Supply.Count - 1] = p;
                return;
            }
            if (h.Strength.Count > 0)
            {
                int gap = (int)Math.Round((hour - h.Last).TotalHours) - 1;
                if (gap >= HistoryHours)
                {
                    h.Strength.Clear();
                    h.Organisation.Clear();
                    h.Supply.Clear();
                }
                else
                    for (int i = 0; i < gap; i++)
                    {
                        h.Strength.Add(h.Strength[h.Strength.Count - 1]);
                        h.Organisation.Add(h.Organisation[h.Organisation.Count - 1]);
                        h.Supply.Add(h.Supply[h.Supply.Count - 1]);
                    }
            }
            h.Strength.Add(s);
            h.Organisation.Add(o);
            h.Supply.Add(p);
            h.Last = hour;
            int over = h.Strength.Count - HistoryHours;
            if (over > 0)
            {
                h.Strength.RemoveRange(0, over);
                h.Organisation.RemoveRange(0, over);
                h.Supply.RemoveRange(0, over);
            }
        }

        // A figure's change over the last `hours` of a corps' history (whole per cent); null without that much of it.
        public int? Change(string corps, Func<CorpsHistory, List<int>> figure, int hours = 24)
        {
            if (corps == null || !Kept.History.TryGetValue(corps, out CorpsHistory h))
                return null;
            List<int> values = figure(h);
            if (values.Count <= hours)
                return null;
            return values[values.Count - 1] - values[values.Count - 1 - hours];
        }

        // --- Identification ----------------------------------------------------------------------------------------------------------

        // The hour's look (Step): the enemy divisions in FrontFog's band (in contact, or a cell behind it: BandCells 2), their formations named;
        // only those not named yet are looked at. (The saved names never depend on the map.) Then, given `recce` (every
        // RecceEveryHours) and only while some unnamed one is out of contact, our reconnaissance's look (Detection.RecceOf: FrontFog's
        // Recce, as FrontCounters.Visible draws by) naming those it sees. The map never names anything.
        private void Look(string viewer, Func<string, IReadOnlyList<(GeoPoint At, double Nm)>> recce)
        {
            int me = _fronts.SideIndex(viewer);
            if (me == LandFronts.None)
                return;
            List<(LandCell Cell, string Corps)> rest = null;
            // (The names found once a look, not a string made for each division.)
            string prefix = viewer + "/";
            var named = new HashSet<string>(Kept.Identified.Where(s => s.StartsWith(prefix, StringComparison.Ordinal)).Select(s => s.Substring(prefix.Length)), StringComparer.Ordinal);
            foreach (DivisionState d in _state.Fronts.Divisions)
            {
                if (d.SideId == viewer || CorpsIdOf(d) is not string corps || named.Contains(corps) || _fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                if (_fronts.Owner[cell.Index] == me)
                    continue;
                bool seen = FrontCounters.InContact(_fronts, cell, me);
                if (!seen)
                    foreach (int x in _fronts.Next[cell.Index])
                        if (_fronts.Owner[x] != me && FrontCounters.InContact(_fronts, _fronts.Map.Cells[x], me))
                        {
                            seen = true;
                            break;
                        }
                if (seen)
                {
                    Kept.Identified.Add(prefix + corps);
                    named.Add(corps);
                }
                else if (recce != null)
                    (rest ??= new List<(LandCell, string)>()).Add((cell, corps));
            }
            if (rest == null)
                return;
            RecceLooks++;
            IReadOnlyList<(GeoPoint At, double Nm)> sensors = recce(viewer);
            if (sensors == null || sensors.Count == 0)
                return;
            foreach (var (cell, corps) in rest)
                if (!Kept.IsIdentified(viewer, corps) && FrontCounters.Seen(cell.Centre, sensors))
                    Kept.Identified.Add(viewer + "/" + corps);
        }

        // (How many times the step asked for the recce: the tests' measure of its cost.)
        public int RecceLooks;

        // Named for `viewer`: its own side's, or the fog off, or identified.
        public bool KnownTo(string viewer, string corps, string side) =>
            side == viewer || !_state.Definition.fogOfWar || corps != null && Kept.IsIdentified(viewer, corps);

        // --- Postures ------------------------------------------------------------------------------------------------------------------

        // (The card's chips) What a division is doing: cut off (in a pocket), attacking (an attack or a breakthrough's bound), withdrawing
        // (fell back this hour, or still broken: under LandBattle.BreakOffShare of its organisation), holding (a sector of the line, or next to
        // the enemy), else in reserve (behind the line, marching, moving up).
        public CorpsPosture PostureOf(DivisionState d)
        {
            if (d.Presented is FormationStatus shown) return shown.Posture;
            if (_fronts.Map.Cell(d.CellId) is not LandCell cell)
                return CorpsPosture.Reserve;
            if (Kept.CutOffSince.ContainsKey(d.Id) || InPocket(d))
                return CorpsPosture.CutOff;
            if (d.Attacking != null || d.ExploitTo != null)
                return CorpsPosture.Attacking;
            LandBattle battle = _fronts.Battle;
            double full = battle?.FullOrganisation(d) ?? 0;
            if (battle != null && (battle.Withdrew(d) || full > 0 && d.Organisation < LandBattle.BreakOffShare * full))
                return CorpsPosture.Withdrawing;
            if (battle?.SectorOf(d) != null)
                return CorpsPosture.Holding;
            int me = _fronts.SideIndex(d.SideId);
            for (int s = 0; s < _fronts.Sides.Length; s++)
                if (s != me && FrontCounters.InContact(_fronts, cell, s))
                    return CorpsPosture.Holding;
            return CorpsPosture.Reserve;
        }

        public static string PostureWord(CorpsPosture posture) => posture switch
        {
            CorpsPosture.Attacking => "attacking",
            CorpsPosture.Reserve => "in reserve",
            CorpsPosture.Withdrawing => "withdrawing",
            CorpsPosture.CutOff => "cut off",
            _ => "holding",
        };

        // --- The counters --------------------------------------------------------------------------------------------------------------

        // (H4's bands, as numbers: a size band) The enemy's seen size as a band of divisions, never the exact count.
        // (A brigade-sized one "<1", never "X" in the count box; each band holds the size it stands for.)
        public static string Band(double size) =>
            size < 0.75 ? "<1" : size <= 1.5 ? "1-2" : size <= 2.5 ? "2-4" : size <= 3.5 ? "3-5" : size <= 4.5 ? "4-6" : size <= 6.5 ? "5-8"
            : size <= 9.5 ? "7-10" : size <= 14.5 ? "10-15" : "15+";

        // (See the class) One counter per corps per front (a far part of it apart) from `units` as `viewer` sees them: ours first, then west to
        // east, north to south. Attachments made first (Resolve).
        public List<CorpsCounter> Groups(IReadOnlyList<CounterUnit> units, string viewer)
        {
            var counters = new List<CorpsCounter>();
            if (!On || units == null)
                return counters;
            Resolve();
            var groups = new Dictionary<(bool Ours, string Corps, string Front), List<CounterUnit>>();
            foreach (CounterUnit u in units)
            {
                LandCell cell = _fronts.Map.Cell(u.CellId);
                string front = _fronts.FrontOf(cell) ?? "";
                string corps = CorpsIdOf(u.Division) ?? AnonymousPart(u) ?? "~" + front;
                var key = (u.Ours, corps, front);
                if (!groups.TryGetValue(key, out List<CounterUnit> list))
                    groups[key] = list = new List<CounterUnit>();
                list.Add(u);
            }
            foreach (var entry in groups)
            {
                List<List<CounterUnit>> parts = Clusters(entry.Value);
                for (int i = 0; i < parts.Count; i++)
                {
                    // (A far part a detachment, said ("DETACHMENT", Words) on ours only: on the enemy's it would tell
                    // where the rest of it is.)
                    CorpsCounter c = Make(parts[i], entry.Key.Ours, entry.Key.Corps, entry.Key.Front, viewer, detached: i > 0);
                    c.Key = (c.Ours ? "o:" : "e:") + entry.Key.Corps + "@" + entry.Key.Front + (i > 0 ? "#" + i.ToString(CultureInfo.InvariantCulture) : "");
                    counters.Add(c);
                }
            }
            return counters.OrderByDescending(c => c.Ours).ThenBy(c => c.At.Lon).ThenByDescending(c => c.At.Lat).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        // A corps' divisions on a front split where they stand over CorpsSpreadKm apart (single linkage), the largest part first.
        private static List<List<CounterUnit>> Clusters(List<CounterUnit> units)
        {
            if (units.Count == 1)
                return new List<List<CounterUnit>> { units };
            units.Sort((a, b) => string.CompareOrdinal(a.Division.Id, b.Division.Id));
            var groups = ClusterIndices(units, u => u.At);
            return Enumerable.Range(0, units.Count).GroupBy(i => groups[i]).Select(g => g.Select(i => units[i]).ToList())
                .OrderByDescending(p => p.Sum(u => LandBattle.Size(u.Division))).ThenBy(p => p[0].Division.Id, StringComparer.Ordinal).ToList();
        }

        internal static int[] ClusterIndices<T>(IReadOnlyList<T> units, Func<T, GeoPoint> position)
        {
            int n = units.Count;
            var of = new int[n];
            for (int i = 0; i < n; i++)
                of[i] = i;
            int Root(int i) => of[i] == i ? i : of[i] = Root(of[i]);
            double nm = CorpsSpreadKm / 1.852;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    if (Root(i) != Root(j) && GeoPoint.DistanceNm(position(units[i]), position(units[j])) <= nm)
                        of[Root(j)] = Root(i);
            for (int i = 0; i < n; i++) of[i] = Root(i);
            return of;
        }

        private CorpsCounter Make(List<CounterUnit> units, bool ours, string corps, string front, string viewer, bool detached = false)
        {
            var c = new CorpsCounter { Ours = ours, CorpsId = corps, FrontId = front, Detached = detached };
            c.Units.AddRange(units);
            if (Definition(corps) is CorpsDefinition definition)
                c.Corps.Add(definition);
            Figure(c, viewer);
            return c;
        }

        // A counter's place, type, figures and words from its units and corps.
        private readonly List<(string Type, double Size)> _typeSizes = new List<(string, double)>();
        private readonly List<CorpsDefinition> _field = new List<CorpsDefinition>(), _named = new List<CorpsDefinition>();

        private void Figure(CorpsCounter c, string viewer)
        {
            List<CounterUnit> units = c.Units;
            // ((No garbage per rebuild.) Worked out in loops, the types' sizes in a list kept: no LINQ an hour.)
            double total = 0, lat = 0, lon = 0;
            bool exact = true, spotted = true;
            _typeSizes.Clear();
            foreach (CounterUnit u in units)
            {
                double size = LandBattle.Size(u.Division);
                total += size;
                lat += u.At.Lat;
                lon += u.At.Lon;
                exact &= u.Known == CounterKnowledge.Exact;
                spotted &= u.Known == CounterKnowledge.Spotted;
                int at = -1;
                for (int i = 0; i < _typeSizes.Count && at < 0; i++)
                    if (_typeSizes[i].Type == u.Division.Type)
                        at = i;
                if (at < 0)
                    _typeSizes.Add((u.Division.Type, size));
                else
                    _typeSizes[at] = (u.Division.Type, _typeSizes[at].Size + size);
            }
            c.Size = total;
            c.At = c.Shown = new GeoPoint(lat / units.Count, lon / units.Count);
            var type = _typeSizes[0];
            foreach (var t in _typeSizes)
                if (t.Size > type.Size || t.Size == type.Size && string.CompareOrdinal(t.Type, type.Type) < 0)
                    type = t;
            c.Type = type.Type;
            c.Exact = c.Ours || exact;
            c.Spotted = !c.Ours && spotted;
            string side = units[0].Division.SideId;
            c.Identified = false;
            foreach (CorpsDefinition k in c.Corps)
                c.Identified |= KnownTo(viewer, k.id, side);
            if (c.Exact)
            {
                double strength = 0, organisation = 0, supply = 0;
                foreach (CounterUnit u in units)
                {
                    double size = LandBattle.Size(u.Division);
                    var f = Figures(u.Division, _fronts.Map.Cell(u.Division.CellId));
                    strength += f.Strength * size;
                    organisation += f.Organisation * size;
                    supply += f.Supply * size;
                }
                (c.Strength, c.Organisation, c.Supply) = (strength / c.Size, organisation / c.Size, supply / c.Size);
            }
            // (Cut off: every division of it in a pocket; the hours since the last of them was.)
            DateTime last = DateTime.MinValue;
            bool all = true;
            foreach (CounterUnit u in units)
            {
                if (!Kept.CutOffSince.TryGetValue(u.Division.Id, out DateTime since))
                {
                    all = false;
                    break;
                }
                if (since > last)
                    last = since;
            }
            c.CutOffHours = all ? Math.Max(0, (int)Math.Floor((_state.Now - last).TotalHours)) : -1;
            Words(c, viewer);
        }

        // The counter's mark, count, name and line (see the class). A corps: its echelon, its divisions (the enemy's a band), its name. An
        // army-level counter: XXXX over corps, XXXXX over armies, its divisions too, "N CORPS" under ours, its command's name. A
        // merge (the fallback) of one command: its name; of several, the front's ("KOREA · 7 CORPS"). (Fog in
        // merges.) The enemy's named only once identified: a merge led by its largest identified formation, the rest "+ others" (never how
        // many), XX+ while none is.
        private void Words(CorpsCounter c, string viewer)
        {
            if (c.Blind)
            {
                (c.Mark, c.Count, c.Name, c.Formations) = ("XX+", c.Exact ? c.Divisions.ToString(CultureInfo.InvariantCulture) : Band(c.Size), BlindName, 1);
                c.Sub = c.CutOff ? $"CUT OFF {c.CutOffHours} h" : null;
                return;
            }
            // (A support formation joined at the army step counts for the names, not as one of its corps or for its command.)
            // ((No garbage per rebuild.) Its field formations and those named in lists kept.)
            List<CorpsDefinition> field = _field, named = _named;
            field.Clear();
            named.Clear();
            bool anyArmy = false, armies = true, oneParent = true;
            foreach (CorpsDefinition k in c.Corps)
            {
                if (!k.support)
                    field.Add(k);
                if (c.Exact || KnownTo(viewer, k.id, k.side))
                    named.Add(k);
                anyArmy |= k.IsArmy;
            }
            if (field.Count == 0 && c.Corps.Count > 0 && c.Corps[0] != null)
                field.Add(c.Corps[0]);
            CorpsDefinition first = field.Count > 0 ? field[0] : null;
            bool fieldArmy = false;
            foreach (CorpsDefinition k in field)
            {
                armies &= k.IsArmy;
                fieldArmy |= k.IsArmy;
                oneParent &= k.parent == first.parent;
            }
            armies &= field.Count > 0;
            bool several = c.Army || c.Merged;
            if (named.Count == 0 && !c.Exact)
                c.Mark = "XX+";
            else if (several)
                c.Mark = fieldArmy ? "XXXXX" : "XXXX";
            else
                c.Mark = first != null ? (first.IsArmy ? "XXXX" : "XXX") : FrontCounters.Mark(FrontCounters.EchelonOf(c.Size));
            c.Formations = Math.Max(1, field.Count);
            // ((One meaning for the count box.) Always its divisions (the enemy's a band of what is seen); an army's
            // corps in the line under its name, ours only.)
            c.Count = c.Exact ? c.Divisions.ToString(CultureInfo.InvariantCulture) : Band(c.Size);
            if (several)
            {
                string parent = field.Count > 0 && oneParent ? first?.parent : null;
                string word = armies ? "ARMIES" : "CORPS";
                if (named.Count == c.Corps.Count)
                    c.Name = parent != null ? (c.Army ? parent.ToUpperInvariant() : $"{parent.ToUpperInvariant()} · {field.Count} {word}")
                        : $"{_fronts.FrontName(c.FrontId).ToUpperInvariant()} · {field.Count} {word}";
                else
                    c.Name = named.Count == 0 ? null : c.Army && parent != null ? parent.ToUpperInvariant() : $"{named[0].name} + others";
            }
            else
            {
                // (Its own corps named once known; only a joined support formation known: that one, "+ others".)
                bool known = c.Exact || first != null && KnownTo(viewer, first.id, first.side);
                c.Name = known ? first?.name ?? (c.Ours ? $"{_fronts.FrontName(c.FrontId).ToUpperInvariant()} GROUP" : null)
                    : named.Count > 0 ? $"{named[0].name} + others" : null;
            }
            string formations = armies ? "ARMIES" : anyArmy ? "FORMATIONS" : "CORPS";
            c.Sub = c.CutOff ? $"CUT OFF {c.CutOffHours} h" : c.Army && c.Ours ? $"{c.Formations} {formations}" : c.Detached && c.Ours ? "DETACHMENT" : null;
        }

        // (Armies far, corps closer.) The army-level counters: each side's corps on a front gathered by the command above them
        // (their "parent": NORTHAG, the Third ROK Army, the KPA's fronts, GSFG), one counter each at their divisions' middle, the largest corps
        // first; a command with one corps there (or a corps with none above it) its corps' own counter. (A command that
        // isn't a field army attaches to the nearest field army.) A "support" command's divisions (special forces, marines, airborne troops) go
        // with the nearest field army's counter of their side on their front, its name with them, never a counter of their own
        // (none there: their own). Every counter made anew (the corps' groups, cached by the map, never changed). From Groups.
        public List<CorpsCounter> Armies(List<CorpsCounter> groups, string viewer)
        {
            bool Support(CorpsCounter g) => g.Corps.FirstOrDefault()?.support == true;
            var armies = new List<CorpsCounter>();
            foreach (var set in groups.Where(g => !Support(g)).GroupBy(g => (g.Ours, g.FrontId, Parent: g.Corps.FirstOrDefault()?.parent ?? "#" + g.CorpsId)))
            {
                List<CorpsCounter> parts = set.OrderByDescending(p => p.Size).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                if (parts.Select(p => p.CorpsId).Distinct().Count() == 1)
                {
                    armies.AddRange(parts.Select(p => Copy(p, "a" + p.Key)));
                    continue;
                }
                var c = new CorpsCounter { Ours = set.Key.Ours, CorpsId = parts[0].CorpsId, FrontId = set.Key.FrontId, Army = true, Parent = parts[0].Corps.FirstOrDefault()?.parent };
                foreach (CorpsCounter p in parts)
                {
                    c.Units.AddRange(p.Units);
                    foreach (CorpsDefinition k in p.Corps)
                        if (!c.Corps.Contains(k))
                            c.Corps.Add(k);
                }
                c.Key = (c.Ours ? "ao:" : "ae:") + set.Key.Parent + "@" + set.Key.FrontId;
                armies.Add(c);
            }
            var joined = new List<CorpsCounter>();
            foreach (CorpsCounter s in groups.Where(Support))
            {
                CorpsCounter field = armies.Where(a => a.Ours == s.Ours && a.FrontId == s.FrontId && a.Corps.FirstOrDefault()?.support != true)
                    .OrderBy(a => GeoPoint.DistanceNm(a.Units.Count > 0 ? new GeoPoint(a.Units.Average(u => u.At.Lat), a.Units.Average(u => u.At.Lon)) : s.At, s.At))
                    .ThenBy(a => a.Key, StringComparer.Ordinal).FirstOrDefault();
                // (Its divisions and its name with the field army's: an identified support formation keeps it known there.)
                if (field != null)
                {
                    field.Units.AddRange(s.Units);
                    foreach (CorpsDefinition k in s.Corps)
                        if (!field.Corps.Contains(k))
                            field.Corps.Add(k);
                }
                else
                    joined.Add(Copy(s, "a" + s.Key));
            }
            armies.AddRange(joined);
            foreach (CorpsCounter a in armies)
                Figure(a, viewer);
            return armies.OrderByDescending(c => c.Ours).ThenBy(c => c.At.Lon).ThenByDescending(c => c.At.Lat).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        // ((Land unit plates: the added top level, armies into one plate per side
        // per front, named as today's cross-command merge is) One counter for several of a side's counters on one front: their divisions and
        // corps, the largest first, its figures and words as any merge's (Words: one command's name, else "KOREA · 7 CORPS"). Made anew; the
        // parts left as they are.
        public CorpsCounter Combine(IReadOnlyList<CorpsCounter> parts, string key, string viewer)
        {
            List<CorpsCounter> ordered = parts.OrderByDescending(p => p.Size).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
            // (A merge holding a blind part is blind itself (XX+, a band, BlindName): never named after the identified
            // formations alone.)
            var c = new CorpsCounter { Ours = ordered[0].Ours, CorpsId = ordered[0].CorpsId, FrontId = ordered[0].FrontId, Key = key, Blind = ordered.Any(p => p.Blind) };
            foreach (CorpsCounter p in ordered)
            {
                c.Units.AddRange(p.Units);
                foreach (CorpsDefinition k in p.Corps)
                    if (!c.Corps.Contains(k))
                        c.Corps.Add(k);
            }
            c.Parent = c.Corps.Select(k => k.parent).Distinct().Count() == 1 ? c.Corps.FirstOrDefault()?.parent : null;
            Figure(c, viewer);
            return c;
        }

        // ((Land unit plates) The plates' tree (PlateClusters.Build) for `units` as
        // `viewer` sees them, `groups` their corps parts (Groups): each division a leaf in its corps part and its army (Armies: by command, a
        // support command's divisions with the nearest field army); each node given what it stands for (a stack its CounterStack, a corps part
        // its Groups counter, an army its Armies counter, a side's front Combine of its armies) and its box: `box` from the node and its name on
        // the map (PlateName: null for a plate without one). `corpsOf`: each unit's corps part (its card).
        public List<PlateNode> PlateTree(IReadOnlyList<CounterUnit> units, List<CorpsCounter> groups, string viewer, Func<PlateNode, string, (double W, double H)> box,
                                         out Dictionary<CounterUnit, CorpsCounter> corpsOf)
        {
            var parts = new Dictionary<CounterUnit, CorpsCounter>();
            var armyOf = new Dictionary<CounterUnit, CorpsCounter>();
            corpsOf = parts;
            if (!On || units == null || groups == null)
                return new List<PlateNode>();
            foreach (CorpsCounter g in groups)
                foreach (CounterUnit u in g.Units)
                    parts[u] = g;
            // ((The fog rule, Decide: an enemy merge of unidentified formations by command would leak that they
            // share one.) The enemy's divisions of formations not identified, seen through the fog, never grouped by their real corps or army:
            // on each front they go under one blind army. ((The fog as before.) Each unidentified corps part
            // (a Groups counter) stays its own blind part, as the old map showed one XX+ counter for each: keyed by its front and a stable hash of
            // its Groups key (below), no corps on it (Words' Blind: XX+, a band, BlindName), so no real id or name shows; the layout merges them only where they
            // crowd.) Every fogged enemy stack by place alone (no nation).)
            var blind = new SortedDictionary<string, List<CorpsCounter>>(StringComparer.Ordinal);
            foreach (CorpsCounter g in groups)
                if (!g.Ours && !g.Exact && !g.Identified)
                {
                    if (!blind.TryGetValue(g.FrontId ?? "", out List<CorpsCounter> list))
                        blind[g.FrontId ?? ""] = list = new List<CorpsCounter>();
                    list.Add(g);
                }
            foreach (var entry in blind)
            {
                var army = new CorpsCounter { Ours = false, CorpsId = "?", FrontId = entry.Key, Blind = true, Key = "ae:?@" + entry.Key };
                foreach (CorpsCounter g in entry.Value)
                    army.Units.AddRange(g.Units);
                Figure(army, viewer);
                // (Keyed by a short hash of its Groups counter's own key, stable from hour to hour (the order in Groups
                // renumbers as formations come, go or cross): the hourly split memory stays on the same formation. Never shown to the player nor
                // logged; two alike (a hash clash) told apart by their order.)
                var used = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < entry.Value.Count; i++)
                {
                    string key = "e:?@" + entry.Key + "#" + StableHash(entry.Value[i].Key);
                    if (!used.Add(key))
                        used.Add(key += "-" + i.ToString(CultureInfo.InvariantCulture));
                    var part = new CorpsCounter { Ours = false, CorpsId = "?", FrontId = entry.Key, Blind = true, Key = key };
                    part.Units.AddRange(entry.Value[i].Units);
                    Figure(part, viewer);
                    foreach (CounterUnit u in part.Units)
                        (parts[u], armyOf[u]) = (part, army);
                }
            }
            foreach (CorpsCounter a in Armies(groups.Where(g => g.Ours || g.Exact || g.Identified).ToList(), viewer))
                foreach (CounterUnit u in a.Units)
                    armyOf[u] = a;
            var leaves = new List<PlateLeaf>(units.Count);
            foreach (CounterUnit u in units)
            {
                if (!parts.TryGetValue(u, out CorpsCounter g))
                    continue;
                CorpsCounter a = armyOf.TryGetValue(u, out CorpsCounter found) ? found : g;
                bool fogged = !u.Ours && u.Known != CounterKnowledge.Exact;
                leaves.Add(new PlateLeaf
                {
                    Key = u.Division.Id, Ours = u.Ours, Front = g.FrontId, Army = a.Key, Corps = g.Key, Nation = fogged ? null : u.Division.Nation,
                    Lat = u.At.Lat, Lon = u.At.Lon, Size = LandBattle.Size(u.Division), Tag = u,
                });
            }
            return PlateClusters.Build(leaves, node =>
            {
                var first = (CounterUnit)node.Leaves[0].Tag;
                node.Tag = node.Level switch
                {
                    PlateNode.Stack => FrontCounters.StackOf(node.Leaves.Select(l => (CounterUnit)l.Tag).ToList(), node.Ours),
                    PlateNode.Corps => parts[first],
                    PlateNode.Army => armyOf.TryGetValue(first, out CorpsCounter army) ? army : parts[first],
                    _ => node.Children.Count > 1 ? Combine(node.Children.Select(c => (CorpsCounter)c.Tag).ToList(), node.Key, viewer) : node.Children[0].Tag,
                };
                return box(node, PlateName(node));
            });
        }

        // ((Land unit plates) A short hash of a key, the same in every run (FNV-1a, 32 bits, as 8 hex digits): string.GetHashCode
        // differs between runs.)
        internal static string StableHash(string text)
        {
            uint hash = 2166136261;
            foreach (char ch in text ?? "")
                hash = (hash ^ ch) * 16777619;
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        // ((Land unit plates) A plate's name on the map: an army's or a side's front's only (the stacks' and corps' are the tooltip's), and
        // only a merged one (a node of one child is never drawn: its child is); the enemy's only once identified (Words).)
        // (None for a merge on no named front: Words would give it " · N CORPS".)
        public static string PlateName(PlateNode node) =>
            node.Level >= PlateNode.Army && node.Children.Count > 1 && node.Tag is CorpsCounter c && !string.IsNullOrEmpty(c.Name) && !c.Name.StartsWith(" ", StringComparison.Ordinal)
                ? c.Name : null;

        // ((Land unit plates) A stack plate's bars and cut-off state from its divisions, as a corps counter's (Figure): strength and
        // organisation as a share of full (the corps card's Figures: DivisionState.Organisation is the template's value at full, never averaged
        // raw), weighed by size (a brigade a third); the hours since the last of them was cut off when every one is, else -1.)
        public (double Strength, double Organisation, int CutOffHours) PlateFigures(IReadOnlyList<CounterUnit> units)
        {
            double size = 0, strength = 0, organisation = 0;
            DateTime last = DateTime.MinValue;
            bool all = units.Count > 0;
            foreach (CounterUnit u in units)
            {
                double s = LandBattle.Size(u.Division);
                var f = Figures(u.Division, _fronts.Map.Cell(u.Division.CellId));
                size += s;
                strength += f.Strength * s;
                organisation += f.Organisation * s;
                if (!Kept.CutOffSince.TryGetValue(u.Division.Id, out DateTime since))
                    all = false;
                else if (since > last)
                    last = since;
            }
            return size > 0 ? (strength / size, organisation / size, all ? Math.Max(0, (int)Math.Floor((_state.Now - last).TotalHours)) : -1) : (-1, -1, -1);
        }

        // ((Land unit plates, part 2: the plate states) What a plate's
        // divisions are doing, counted from what the land war already keeps (nothing new is worked out): moving (MovingTo, on its way to a
        // neighbouring cell, or MarchTo, sent to another front), attacking (PostureOf: Attacking or ExploitTo) and towards which side (the
        // attacked cell east or west of its own), withdrawing (PostureOf: fell back this hour or broken), in reserve (PostureOf: behind the line),
        // under attack (its cell the Attacking target of a division of another side this hour), low supply (its cell's supply, the card's
        // figure, under CorpsLook's 70 %: SupplyAt), cut off (FrontCorpsState.CutOffSince).
        internal struct PlateState
        {
            public int Divisions, Moving, Attacking, Withdrawing, Reserve, UnderAttack, LowSupply, CutOff;
            public int AttackEast, AttackWest;
        }

        public const double LowSupplyBelow = 70;

        // These orders can change while the campaign clock is stopped. Keep
        // their values, never references to mutable or replaced divisions.
        private readonly List<(string Id, string Side, string From, string To, string Exploit)> _attackInputs = new();
        private int _attackRevision;
        private readonly Dictionary<string, HashSet<string>> _attackedBy = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        internal int RefreshAttacks()
        {
            int n = 0;
            bool changed = false;
            foreach (var d in _state.Fronts.Divisions)
            {
                if (d.Attacking == null && d.ExploitTo == null) continue;
                var input = (d.Id, d.SideId, d.CellId, d.Attacking, d.ExploitTo);
                if (n == _attackInputs.Count) { _attackInputs.Add(input); changed = true; }
                else if (input != _attackInputs[n]) { _attackInputs[n] = input; changed = true; }
                n++;
            }
            if (!changed && n == _attackInputs.Count) return _attackRevision;
            if (n < _attackInputs.Count) _attackInputs.RemoveRange(n, _attackInputs.Count - n);
            _attackedBy.Clear();
            foreach (var attack in _attackInputs)
            {
                if (attack.To == null) continue;
                if (!_attackedBy.TryGetValue(attack.Side ?? "", out var cells))
                    _attackedBy[attack.Side ?? ""] = cells = new HashSet<string>(StringComparer.Ordinal);
                cells.Add(attack.To);
            }
            return ++_attackRevision;
        }

        internal bool IsUnderAttack(DivisionState division)
        {
            foreach (var entry in _attackedBy)
                if (entry.Key != division.SideId && entry.Value.Contains(division.CellId))
                    return true;
            return false;
        }

        private int AttackDirection(DivisionState d)
        {
            LandCell from = _fronts.Map.Cell(d.CellId), to = _fronts.Map.Cell(d.Attacking ?? d.ExploitTo);
            if (from == null || to == null) return 0;
            return GeoPoint.Lon180(to.Centre.Lon - from.Centre.Lon) < 0 ? -1 : 1;
        }

        internal FormationStatus StatusOf(DivisionState d)
        {
            var posture = PostureOf(d);
            var figures = Figures(d, _fronts.Map.Cell(d.CellId));
            return new FormationStatus
            {
                Posture = posture, Moving = d.MovingTo != null, Marching = d.MarchTo != null,
                Direction = posture == CorpsPosture.Attacking ? AttackDirection(d) : 0,
                Supply = figures.Supply, Organisation = figures.Organisation,
                CutSince = Kept.CutOffSince.TryGetValue(d.Id, out var since) ? since.Ticks : (long?)null
            };
        }

        public PlateState PlateStates(IReadOnlyList<CounterUnit> units, bool attacksPrepared = false)
        {
            var s = new PlateState();
            if (!On || units == null)
                return s;
            if (!attacksPrepared) RefreshAttacks();
            foreach (CounterUnit u in units)
            {
                DivisionState d = u.Division;
                s.Divisions++;
                var status = d.Presented;
                if (status.HasValue ? status.Value.Moving || status.Value.Marching : d.MovingTo != null || d.MarchTo != null)
                    s.Moving++;
                CorpsPosture posture = PostureOf(d);
                if (posture == CorpsPosture.Attacking)
                {
                    s.Attacking++;
                    int direction = status?.Direction ?? AttackDirection(d);
                    if (direction < 0) s.AttackWest++;
                    if (direction > 0) s.AttackEast++;
                }
                else if (posture == CorpsPosture.Withdrawing)
                    s.Withdrawing++;
                else if (posture == CorpsPosture.Reserve)
                    s.Reserve++;
                if (u.Ours && u.UnderAttack || IsUnderAttack(d)) s.UnderAttack++;
                if ((status?.Supply ?? 100 * _fronts.SupplyAt(_fronts.Map.Cell(d.CellId), d.SideId)) < LowSupplyBelow)
                    s.LowSupply++;
                if (Kept.CutOffSince.ContainsKey(d.Id))
                    s.CutOff++;
            }
            return s;
        }

        // ((Land unit plates, part 2) Which states a plate shows from its divisions' counts (the rule):
        // moving, withdrawing and in reserve when at least half its divisions are; attacking when any is (any member's attack),
        // its triangle on the side most of the attackers face (east on a tie); under attack and low supply when any is (the worst member). Cut
        // off is not decided here: only when every one is (today's rule: else one cut-off division would grey a whole army), from
        // PlateFigures' and the corps counter's hours, which the plate shows. ((Part 2) A Shown cut off the map never read: dropped.)
        internal static (bool Moving, int Attack, bool Withdrawing, bool Reserve, bool UnderAttack, bool LowSupply) Shown(PlateState s)
        {
            if (s.Divisions == 0)
                return default;
            bool half(int n) => 2 * n >= s.Divisions;
            int attack = s.Attacking == 0 ? 0 : s.AttackWest > s.AttackEast ? -1 : 1;
            return (half(s.Moving), attack, attack == 0 && half(s.Withdrawing), half(s.Reserve), s.UnderAttack > 0, s.LowSupply > 0);
        }

        // A counter's copy, its figures worked out by the caller.
        private static CorpsCounter Copy(CorpsCounter p, string key)
        {
            var c = new CorpsCounter { Ours = p.Ours, CorpsId = p.CorpsId, FrontId = p.FrontId, Detached = p.Detached, Key = key };
            c.Units.AddRange(p.Units);
            c.Corps.AddRange(p.Corps);
            return c;
        }

        // (See the class.) A corps' own parts on one front (a detachment beside its body) closer than MergeWidthPx by MergeHeightPx
        // at `ppd`'s half-step merged (transitively): one counter, its place the middle of its divisions. Only that: every
        // corps keeps its own counter, different corps are spread apart, never merged.
        private readonly HashSet<(bool, string, string)> _parted = new HashSet<(bool, string, string)>();
        private readonly List<int> _partIndex = new List<int>();
        private int[] _mergeOf = new int[64];

        public List<CorpsCounter> Merge(List<CorpsCounter> groups, double ppd, string viewer)
        {
            // ((An hour's layout under 2 ms.) Only a corps in several parts on a front and side looked at, its parts
            // against each other (few); none close: the counters as they are. None in parts (Groups keys a detachment "#n"): nothing
            // looked at.)
            bool parted = false;
            foreach (CorpsCounter g in groups)
                if (g.Key != null && g.Key.IndexOf('#') >= 0)
                {
                    parted = true;
                    break;
                }
            if (!parted)
                return new List<CorpsCounter>(groups);
            double step = FrontCounters.PpdOf(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)));
            double w = MergeWidthPx / step, h = MergeHeightPx / step;
            int n = groups.Count;
            // ((No garbage per rebuild.) Only the parted corps' counters looked at, in buffers kept.)
            _parted.Clear();
            foreach (CorpsCounter g in groups)
                if (g.Key != null && g.Key.IndexOf('#') >= 0)
                    _parted.Add((g.Ours, g.FrontId, g.CorpsId));
            _partIndex.Clear();
            for (int i = 0; i < n; i++)
                if (_parted.Contains((groups[i].Ours, groups[i].FrontId, groups[i].CorpsId)))
                    _partIndex.Add(i);
            if (_mergeOf.Length < n)
                _mergeOf = new int[Math.Max(n, 2 * _mergeOf.Length)];
            int[] of = _mergeOf;
            for (int i = 0; i < n; i++)
                of[i] = i;
            int Root(int i) => of[i] == i ? i : of[i] = Root(of[i]);
            bool any = false;
            for (int x = 0; x < _partIndex.Count; x++)
                for (int y = x + 1; y < _partIndex.Count; y++)
                {
                    int i = _partIndex[x], j = _partIndex[y];
                    CorpsCounter a = groups[i], b = groups[j];
                    if (a.Ours != b.Ours || a.FrontId != b.FrontId || a.CorpsId != b.CorpsId)
                        continue;
                    if (Math.Abs(b.At.Lon - a.At.Lon) < w && Math.Abs(b.At.Lat - a.At.Lat) < h && Root(i) != Root(j))
                    {
                        int ri = Root(i), rj = Root(j);
                        of[Math.Max(ri, rj)] = Math.Min(ri, rj);
                        any = true;
                    }
                }
            if (!any)
                return new List<CorpsCounter>(groups);
            var merged = new List<CorpsCounter>();
            foreach (var set in Enumerable.Range(0, n).GroupBy(Root))
            {
                List<CorpsCounter> parts = set.Select(i => groups[i]).ToList();
                if (parts.Count == 1)
                {
                    merged.Add(parts[0]);
                    continue;
                }
                parts = parts.OrderByDescending(p => p.Size).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                var c = new CorpsCounter { Ours = parts[0].Ours, CorpsId = parts[0].CorpsId, FrontId = parts[0].FrontId, Army = parts.Any(p => p.Army) };
                foreach (CorpsCounter p in parts)
                {
                    c.Units.AddRange(p.Units);
                    foreach (CorpsDefinition k in p.Corps)
                        if (!c.Corps.Contains(k))
                            c.Corps.Add(k);
                }
                // ((Audit) Its corps in the same order as a local merge's: Combine.)
                LargestCorpsFirst(c);
                c.Parent = c.Corps.Select(k => k.parent).Distinct().Count() == 1 ? c.Corps.FirstOrDefault()?.parent : null;
                Figure(c, viewer);
                c.Key = "m:" + string.Join("+", parts.Select(p => p.Key));
                merged.Add(c);
            }
            return merged.OrderByDescending(c => c.Ours).ThenBy(c => c.At.Lon).ThenByDescending(c => c.At.Lat).ThenBy(c => c.Key, StringComparer.Ordinal).ToList();
        }

        // --- (A deterministic greedy collision push in pixel space) Spreading the counters -----------------------

        // A counter's box on the screen (px) as the map draws it (UI/Map/FrontLayer.MakeCorps): the mark above, the stacked frames and the count
        // box, the bar, the name (its letters at the label's size and spacing: 9.5 px capitals, spacing 25), the line under it; at least
        // the frame's own width.
        public const double BoxMinWidthPx = 54, BoxHeightPx = 56, SubLinePx = 12, NameLetterPx = 6.0;
        // (A counter pushed at most MaxPushPx from its divisions' middle (in PushStepPx steps); one moved more than LeaderPx gets a
        // thin line back to it (Leader); (corps may overlap some, up to about 40 %) up to AcceptedShare of the smaller box
        // overlapping accepted. (Measured: at the start the worst 21 %; as Korea's front shrinks south in the war's first three days it
        // climbs to 57 % at 90.5 within the 80 px cap: CorpsTests.KoreasCorpsOverlapLittleAndNeverFlicker.)
        // ((Merge locally when crowded.) The crowded corps of a command merged (Local), the labels kept readable
        // (CorpsTests.KoreasCorpsLabelsStayReadableAndNeverFlicker); the easing at most WarmPasses warm, StallPasses without a better state, then
        // at most PolishRounds counters placed again (Spread).)
        public const double MaxPushPx = 80, PushStepPx = 5, LeaderPx = 31, AcceptedShare = 0.4, PlacedShare = 0.05;
        public const int RelaxPasses = 120, WarmPasses = 24, StallPasses = 8, PolishRounds = 4;
        // (A long name wraps at NameWidthPx, a line more for each.)
        public const double NameWidthPx = 100, NameLinePx = 13;

        public static (double Width, double Height) BoxPx(CorpsCounter c)
        {
            if (c.Unnamed)
                return (BoxMinWidthPx, BoxHeightPx - NameLinePx);
            double name = NameLetterPx * (c.Name?.Length ?? 0) + 8;
            int lines = Math.Max(1, (int)Math.Ceiling(name / NameWidthPx));
            return (Math.Max(BoxMinWidthPx, Math.Min(NameWidthPx, name)), BoxHeightPx + (lines - 1) * NameLinePx + (c.Sub != null ? SubLinePx : 0));
        }

        // Two counters' overlap as drawn: their boxes' common area over the smaller box's, at `step` px a degree (their Shown places).
        public static double Overlap(CorpsCounter a, CorpsCounter b, double step)
        {
            var (aw, ah) = BoxPx(a);
            var (bw, bh) = BoxPx(b);
            double dx = Math.Abs(a.Shown.Lon - b.Shown.Lon) * step, dy = Math.Abs(a.Shown.Lat - b.Shown.Lat) * step;
            double ox = Math.Max(0, (aw + bw) / 2 - dx), oy = Math.Max(0, (ah + bh) / 2 - dy);
            ox = Math.Min(ox, Math.Min(aw, bw));
            oy = Math.Min(oy, Math.Min(ah, bh));
            return ox * oy / Math.Min(aw * ah, bw * bh);
        }

        // The worst overlap between any two counters of `counters` on `front` (null: any), at `ppd`'s half-step.
        public static double WorstOverlap(IReadOnlyList<CorpsCounter> counters, double ppd, string front = null)
        {
            double step = FrontCounters.PpdOf(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)));
            List<CorpsCounter> on = counters.Where(c => front == null || c.FrontId == front).ToList();
            double worst = 0;
            for (int i = 0; i < on.Count; i++)
                for (int j = i + 1; j < on.Count; j++)
                    worst = Math.Max(worst, Overlap(on[i], on[j], step));
            return worst;
        }

        // ((Every counter keeps its name and count readable.) A counter as the map lays it out (UI/Map/FrontLayer.MakeCorps),
        // in px from its centre (x east, y south): the column's height, the frames' rectangle (the mark, the stacked frames, the bar), its count
        // box's and its name's (the line under it with it): what LabelCover measures. (Spreading the labels apart within MaxPushPx was tried
        // and could not keep Korea's labels readable once its front crowds; the spreading left as it was.)
        public const double MarkPx = 14, RowPx = 23.4, BarPx = 5, NameGapPx = 2, CountMinPx = 15, CountLetterPx = 7, FramePx = 35.4;
        // (A count box covered past CountCoverShare by other labels, or a name past NameCoverShare, is unreadable: the spreading's bar.)
        public const double CountCoverShare = 0.25, NameCoverShare = 0.5;

        internal readonly struct Rect
        {
            public readonly double X0, Y0, X1, Y1;

            public Rect(double x0, double y0, double x1, double y1) => (X0, Y0, X1, Y1) = (x0, y0, x1, y1);

            public double Area => (X1 - X0) * (Y1 - Y0);

            public Rect At(double x, double y) => new Rect(X0 + x, Y0 + y, X1 + x, Y1 + y);

            public static double Common(in Rect a, in Rect b) =>
                Math.Max(0, Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0)) * Math.Max(0, Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0));
        }

        public sealed class CounterLayout
        {
            public double Height, RowWidth, CountWidth, NameWidth, NameHeight;
            internal Rect Frames, Count, Name;
            // (The frames' own box under the mark: where the type symbol is.)
            internal Rect Symbol;
        }

        public static CounterLayout LayoutOf(CorpsCounter c) => LayoutInto(c, new CounterLayout());

        // ((No garbage per rebuild.) Into a layout kept (Spread's).)
        private static CounterLayout LayoutInto(CorpsCounter c, CounterLayout into)
        {
            var (_, height) = BoxPx(c);
            string shown = c.Unnamed ? null : c.Name;
            double name = NameLetterPx * (shown?.Length ?? 0) + 8;
            int lines = shown == null ? 0 : Math.Max(1, (int)Math.Ceiling(name / NameWidthPx));
            double nameWidth = shown == null ? 0 : Math.Min(NameWidthPx, name), nameHeight = lines * NameLinePx + (c.Sub != null && !c.Unnamed ? SubLinePx : 0);
            double count = Math.Max(CountMinPx, CountLetterPx * (c.Count?.Length ?? 0) + 4), row = FramePx + count;
            double top = -(MarkPx + RowPx + BarPx + NameGapPx + nameHeight) / 2;
            (into.Height, into.RowWidth, into.CountWidth, into.NameWidth, into.NameHeight) = (height, row, count, nameWidth, nameHeight);
            into.Frames = new Rect(-row / 2, top, row / 2 - count, top + MarkPx + RowPx + BarPx);
            into.Symbol = new Rect(-row / 2, top + MarkPx, row / 2 - count, top + MarkPx + RowPx);
            into.Count = new Rect(row / 2 - count, top + MarkPx + RowPx - 19, row / 2, top + MarkPx + RowPx);
            into.Name = new Rect(-Math.Max(nameWidth, 1) / 2, top + MarkPx + RowPx + BarPx + NameGapPx, Math.Max(nameWidth, 1) / 2,
                                 top + MarkPx + RowPx + BarPx + NameGapPx + Math.Max(nameHeight, 1));
            return into;
        }

        // How much of each counter's count box and name the other counters' labels cover (shares 0-1, by `counters`' order), at `step` px a
        // degree, their Shown places: what a player reads (CorpsTests asserts it). (The frames are drawn under all the
        // labels (UI/Map/FrontLayer: every count box and name in the labels' panel above every counter's frames), so only labels hide labels:
        // the frames are rightly not counted.)
        public static List<(double Count, double Name)> LabelCover(IReadOnlyList<CorpsCounter> counters, double step)
        {
            int n = counters.Count;
            var layouts = counters.Select(LayoutOf).ToArray();
            var x = counters.Select(c => c.Shown.Lon * step).ToArray();
            var y = counters.Select(c => -c.Shown.Lat * step).ToArray();
            var cover = new List<(double, double)>(n);
            for (int k = 0; k < n; k++)
            {
                Rect count = layouts[k].Count.At(x[k], y[k]), name = layouts[k].Name.At(x[k], y[k]);
                double onCount = 0, onName = 0;
                for (int o = 0; o < n; o++)
                {
                    if (o == k || Math.Abs(x[o] - x[k]) > 260 || Math.Abs(y[o] - y[k]) > 200)
                        continue;
                    Rect oc = layouts[o].Count.At(x[o], y[o]), on = layouts[o].Name.At(x[o], y[o]);
                    onCount += Rect.Common(count, oc) + Rect.Common(count, on);
                    onName += Rect.Common(name, oc) + Rect.Common(name, on);
                }
                cover.Add((Math.Min(1, onCount / count.Area), counters[k].Name == null ? 0 : Math.Min(1, onName / name.Area)));
            }
            return cover;
        }

        // ((Hidden frames.) How much of each counter's symbol box (CounterLayout.Symbol) is hidden as the map draws them:
        // under every other counter's count box and name (the labels' panel, above all frames) and under the frames of those drawn after it (later in
        // counters, the map's order). Measured, not a bar.
        public static List<double> FrameCover(IReadOnlyList<CorpsCounter> counters, double step)
        {
            int n = counters.Count;
            var layouts = counters.Select(LayoutOf).ToArray();
            var cover = new List<double>(n);
            for (int k = 0; k < n; k++)
            {
                double x = counters[k].Shown.Lon * step, y = -counters[k].Shown.Lat * step;
                Rect symbol = layouts[k].Symbol.At(x, y);
                double hidden = 0;
                for (int o = 0; o < n; o++)
                {
                    double ox = counters[o].Shown.Lon * step, oy = -counters[o].Shown.Lat * step;
                    if (o == k || Math.Abs(ox - x) > 260 || Math.Abs(oy - y) > 200)
                        continue;
                    hidden += Rect.Common(symbol, layouts[o].Count.At(ox, oy)) + Rect.Common(symbol, layouts[o].Name.At(ox, oy)) + (o > k ? Rect.Common(symbol, layouts[o].Frames.At(ox, oy)) : 0);
                }
                cover.Add(Math.Min(1, hidden / symbol.Area));
            }
            return cover;
        }

        // ((Cache what doesn't change.) The line as Spread reads it, made again only when cells change hands
        // (LandFronts.OwnerVersion): each side's contact cells (ours, theirs) and each one's normal into its own side (unit, x east, y south).
        private int _lineVersion = -1;
        private string _linePlayer;
        private int[] _ourLine = Array.Empty<int>(), _theirLine = Array.Empty<int>();
        private readonly Dictionary<int, (double X, double Y)> _lineNormal = new Dictionary<int, (double, double)>();

        private void Line()
        {
            string player = _state.PlayerSideId;
            if (_lineVersion == _fronts.OwnerVersion && _linePlayer == player)
                return;
            (_lineVersion, _linePlayer) = (_fronts.OwnerVersion, player);
            int me = _fronts.SideIndex(player);
            var ours = new List<int>();
            var theirs = new List<int>();
            _lineNormal.Clear();
            foreach (int i in _fronts.ContactCells())
            {
                (_fronts.Owner[i] == me ? ours : theirs).Add(i);
                int q = -1;
                foreach (int x in _fronts.Next[i])
                    if (_fronts.Owner[x] != _fronts.Owner[i] && (q < 0 || x < q))
                        q = x;
                if (q < 0)
                    continue;
                GeoPoint at = _fronts.Map.Cells[i].Centre, them = _fronts.Map.Cells[q].Centre;
                double nx = at.Lon - them.Lon, ny = -(at.Lat - them.Lat), length = Math.Sqrt(nx * nx + ny * ny);
                if (length > 1e-12)
                    _lineNormal[i] = (nx / length, ny / length);
            }
            (_ourLine, _theirLine) = (ours.ToArray(), theirs.ToArray());
        }

        // (See the class) Each counter placed in turn (the largest box first, then the nearest the line, then by key) at its divisions' middle,
        // or if that crowds one placed already, at the nearest free place within MaxPushPx: back from the line along its local normal there
        // first (from the nearest enemy cell to the nearest of its side's on the line: the front's counters spread into rows on their own side,
        // the rear stays behind), then along the line either way, then round, toward the line last; none free, the least crowded. Then eased
        // (relax). Both sides together. Shown and Leader set; At stays. Made with the counters, never per frame. The boxes and
        // normals worked out once a call, the line once a change of hands, each counter's possible neighbours once.
        // (With relax: the easing passes too (the corps); the armies, far fewer and far out, placed greedily only.)
        // ((Rework I1c: merge locally when crowded; the bars: no count box over 25 % covered, no name over 50 %) Crowding
        // measured as the player reads it (LabelCover): a counter's count box and name under the others' count boxes and names, as a share of
        // its bar (CountCoverShare, NameCoverShare), both ways, and two counters' frames overlapping as a share of AcceptedShare (some
        // overlap allowed); a place at GoodCost or under good. (The whole boxes' overlap used before kept names apart that could
        // share the room and left count boxes under names.) Given `warm` (each counter's last offset from its home in px, by key: Layout's last
        // spread at this half-step), a counter whose old offset is still good is put back there without a search, the easing at most
        // WarmPasses: an hour's small moves cost little.)
        // (A warm place kept without a search while at WarmCost or under: still well under the bars.)
        // (The easing only while the worst is over RelaxCost: near a bar.)
        // ((Otherwise every later counter's frame would be drawn over earlier labels.) The map draws every count box and name above
        // every frame (UI/Map/FrontLayer: the labels' own panel), so no frame hides a label: the frames' overlap only a soft cost, FrameWeight of
        // its share of AcceptedShare added, never a bar. `also`: more warm places (a decision's estimate) for counters `warm` doesn't know.)
        public const double GoodCost = 0.2, WarmCost = 0.6, RelaxCost = 0.5, FrameWeight = 0.15;
        // ((Hidden frames.) A nudge for a symbol box hidden under others' labels or later frames was tried (its hidden
        // share added at 0.1 and 0.25, in the map's spread or in the decision's too): Korea's frames over half hidden in its worst hour stayed
        // 2-6 (2-5 without), and a name went over its bar; left out. FrameCover measures it.)

        // ((No garbage per rebuild.) Spread's arrays kept and grown, never made anew a call (it is never re-entered).)
        private double[] _bNx, _bNy, _bFar, _bHw, _bHh, _bCountArea, _bNameArea, _bFrameArea, _bPx, _bPy, _bOnCount, _bOnName, _bHomeX, _bHomeY, _bBestX, _bBestY;
        private bool[] _bNamed, _bPlaced, _bTried;
        private CounterLayout[] _bLayouts;
        private List<int>[] _bNear;
        private Rect[] _bPlacedCount, _bPlacedName, _bPlacedFrames;
        private readonly PlaceOrder _byPlace = new PlaceOrder();

        private static T[] Buf<T>(ref T[] array, int n)
        {
            if (array == null || array.Length < n)
                array = new T[Math.Max(n, array == null ? 32 : 2 * array.Length)];
            return array;
        }

        // (The placing order: the largest box first, then the nearest the line, then by key.)
        private sealed class PlaceOrder : IComparer<int>
        {
            public double[] Hw, Hh, Far;
            public List<CorpsCounter> Counters;

            public int Compare(int a, int b)
            {
                double x = Hw[a] * Hh[a], y = Hw[b] * Hh[b];
                if (x != y)
                    return y.CompareTo(x);
                if (Far[a] != Far[b])
                    return Far[a].CompareTo(Far[b]);
                return string.CompareOrdinal(Counters[a].Key, Counters[b].Key);
            }
        }

        public void Spread(List<CorpsCounter> counters, double ppd, bool relax = true, IReadOnlyDictionary<string, Place> warm = null, double push = MaxPushPx,
                           IReadOnlyDictionary<string, Place> also = null)
        {
            double step = FrontCounters.PpdOf(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)));
            Line();
            int n = counters.Count;
            double[] nx = Buf(ref _bNx, n);
            double[] ny = Buf(ref _bNy, n);
            double[] far = Buf(ref _bFar, n);
            // (Each counter's laid-out parts (LayoutOf), its half extents round its centre, its count box's, name's and frames' areas.)
            CounterLayout[] layouts = Buf(ref _bLayouts, n);
            double[] hw = Buf(ref _bHw, n);
            double[] hh = Buf(ref _bHh, n);
            double[] countArea = Buf(ref _bCountArea, n);
            double[] nameArea = Buf(ref _bNameArea, n);
            double[] frameArea = Buf(ref _bFrameArea, n);
            bool[] named = Buf(ref _bNamed, n);
            for (int k = 0; k < n; k++)
            {
                CorpsCounter c = counters[k];
                c.Shown = c.At;
                c.Leader = false;
                CounterLayout l = layouts[k] = LayoutInto(c, layouts[k] ?? new CounterLayout());
                hw[k] = Math.Max(Math.Max(l.RowWidth, l.NameWidth), BoxMinWidthPx) / 2;
                hh[k] = Math.Max(Math.Abs(l.Frames.Y0), l.Name.Y1);
                (countArea[k], nameArea[k], frameArea[k], named[k]) = (l.Count.Area, l.Name.Area, Math.Max(1, l.Frames.Area), c.Name != null);
                (nx[k], ny[k], far[k]) = (0, 1, double.MaxValue);
                int[] own = c.Ours ? _ourLine : _theirLine;
                int best = -1;
                double nearest = double.MaxValue;
                foreach (int i in own)
                {
                    GeoPoint p = _fronts.Map.Cells[i].Centre;
                    double d = Math.Abs(p.Lat - c.At.Lat) + Math.Abs(p.Lon - c.At.Lon);
                    if (d < nearest)
                        (nearest, best) = (d, i);
                }
                if (best >= 0 && _lineNormal.TryGetValue(best, out var normal))
                    (nx[k], ny[k], far[k]) = (normal.X, normal.Y, nearest * step);
            }
            // (Its own length: walked whole.)
            int[] order = new int[n];
            for (int k = 0; k < n; k++)
                order[k] = k;
            (_byPlace.Hw, _byPlace.Hh, _byPlace.Far, _byPlace.Counters) = (hw, hh, far, counters);
            Array.Sort(order, 0, n, _byPlace);
            _byPlace.Counters = null;
            // (The placed counters' centres in px; the area of each one's count box and name the placed others cover.)
            double[] px = Buf(ref _bPx, n);
            double[] py = Buf(ref _bPy, n);
            bool[] isPlaced = Buf(ref _bPlaced, n);
            double[] onCount = Buf(ref _bOnCount, n);
            double[] onName = Buf(ref _bOnName, n);
            double[] homeX = Buf(ref _bHomeX, n);
            double[] homeY = Buf(ref _bHomeY, n);
            for (int k = 0; k < n; k++)
                (homeX[k], homeY[k], isPlaced[k], onCount[k], onName[k]) = (counters[k].At.Lon * step, -counters[k].At.Lat * step, false, 0, 0);
            // (Each counter's possible neighbours: those whose home is near enough to touch once both are pushed their most.)
            List<int>[] near = Buf(ref _bNear, n);
            for (int k = 0; k < n; k++)
            {
                (near[k] ??= new List<int>()).Clear();
                for (int o = 0; o < n; o++)
                    if (o != k && Math.Abs(homeX[o] - homeX[k]) < 2 * MaxPushPx + hw[k] + hw[o] && Math.Abs(homeY[o] - homeY[k]) < 2 * MaxPushPx + hh[k] + hh[o])
                        near[k].Add(o);
            }
            // (The placed counters' parts where they are.)
            Rect[] placedCount = Buf(ref _bPlacedCount, n);
            Rect[] placedName = Buf(ref _bPlacedName, n);
            Rect[] placedFrames = Buf(ref _bPlacedFrames, n);
            // (k at x, y against the placed: the worst of its own labels' cover, theirs with it added, and the frames' overlap, each over its bar.)
            // (Given `bound` (the search's best so far), given up once it can only be worse.)
            double Cost(int k, double x, double y, double bound = double.MaxValue)
            {
                CounterLayout a = layouts[k];
                Rect ac = a.Count.At(x, y), an = a.Name.At(x, y), af = a.Frames.At(x, y);
                double myCount = 0, myName = 0, worst = 0, soft = 0;
                double countBar = countArea[k] * CountCoverShare, nameBar = named[k] ? nameArea[k] * NameCoverShare : double.MaxValue;
                foreach (int o in near[k])
                {
                    if (!isPlaced[o] || Math.Abs(px[o] - x) >= hw[k] + hw[o] || Math.Abs(py[o] - y) >= hh[k] + hh[o])
                        continue;
                    if (worst >= bound || myCount >= bound * countBar || myName >= bound * nameBar)
                        return bound;
                    double cc = Rect.Common(ac, placedCount[o]), cn = Rect.Common(ac, placedName[o]), nc = Rect.Common(an, placedCount[o]), nn = Rect.Common(an, placedName[o]);
                    myCount += cc + cn;
                    myName += nc + nn;
                    if (cc + nc > 0)
                        worst = Math.Max(worst, (onCount[o] + cc + nc) / countArea[o] / CountCoverShare);
                    if (named[o] && cn + nn > 0)
                        worst = Math.Max(worst, (onName[o] + cn + nn) / nameArea[o] / NameCoverShare);
                    double frames = Rect.Common(af, placedFrames[o]);
                    if (frames > 0)
                        soft = Math.Max(soft, frames / Math.Min(frameArea[k], frameArea[o]) / AcceptedShare);
                }
                worst = Math.Max(worst, myCount / countArea[k] / CountCoverShare);
                return (named[k] ? Math.Max(worst, myName / nameArea[k] / NameCoverShare) : worst) + FrameWeight * soft;
            }
            // (k placed at px, py: its cover of the placed and theirs of it counted.)
            void Commit(int k)
            {
                CounterLayout a = layouts[k];
                Rect ac = placedCount[k] = a.Count.At(px[k], py[k]), an = placedName[k] = a.Name.At(px[k], py[k]);
                placedFrames[k] = a.Frames.At(px[k], py[k]);
                foreach (int o in near[k])
                {
                    if (!isPlaced[o] || Math.Abs(px[o] - px[k]) >= hw[k] + hw[o] || Math.Abs(py[o] - py[k]) >= hh[k] + hh[o])
                        continue;
                    Rect bc = placedCount[o], bn = placedName[o];
                    double cc = Rect.Common(ac, bc), cn = Rect.Common(ac, bn), nc = Rect.Common(an, bc), nn = Rect.Common(an, bn);
                    onCount[k] += cc + cn;
                    onName[k] += nc + nn;
                    onCount[o] += cc + nc;
                    onName[o] += cn + nn;
                }
                isPlaced[k] = true;
            }
            // (First the greedy placing, each against those placed before it.)
            foreach (int k in order)
            {
                double hx = homeX[k], hy = homeY[k];
                double bx = hx, by = hy, bestCost = Cost(k, hx, hy);
                bool kept = false;
                Place was = default;
                if (counters[k].Key != null && bestCost > GoodCost && (warm != null && warm.TryGetValue(counters[k].Key, out was) || also != null && also.TryGetValue(counters[k].Key, out was)))
                {
                    double length = Math.Sqrt(was.X * was.X + was.Y * was.Y), scale = length > push ? push / length : 1;
                    double wx = hx + was.X * scale, wy = hy + was.Y * scale, cost = Cost(k, wx, wy);
                    if (cost < bestCost)
                        (bestCost, bx, by) = (cost, wx, wy);
                    kept = cost <= WarmCost;
                }
                if (bestCost > GoodCost && !kept)
                {
                    // (The armies' greedy placing coarser: every other direction, twice the step.)
                    var directions = Directions(nx[k], ny[k], coarse: !relax);
                    double pace = relax ? PushStepPx : 2 * PushStepPx;
                    // (A ring searched whole stops the search once its best is at WarmCost or under: the nearest fair place.)
                    for (double d = pace; d <= push + 1e-9 && bestCost > GoodCost && (d <= pace + 1e-9 || bestCost > WarmCost); d += pace)
                        foreach (var (dx, dy) in directions)
                        {
                            double length = Math.Sqrt(dx * dx + dy * dy), x = hx + dx / length * d, y = hy + dy / length * d;
                            double cost = Cost(k, x, y, bestCost);
                            if (cost < bestCost - 1e-9)
                                (bestCost, bx, by) = (cost, x, y);
                            if (bestCost <= GoodCost)
                                break;
                        }
                }
                (px[k], py[k]) = (bx, by);
                Commit(k);
            }
            // (Then the easing: each pair still crowding (a label under the other's, or the frames over AcceptedShare) moved apart, a
            // quarter of their overlap each (damped), across the side they overlap least on, each kept within MaxPushPx of its home: what the greedy
            // order left piled up spread evenly. The best state seen kept: its worst crowding the least.)
            double Worst()
            {
                double worst = 0;
                for (int k = 0; k < n; k++)
                {
                    onCount[k] = onName[k] = 0;
                    isPlaced[k] = false;
                }
                foreach (int k in order)
                {
                    worst = Math.Max(worst, Cost(k, px[k], py[k]));
                    Commit(k);
                }
                for (int k = 0; k < n; k++)
                    worst = Math.Max(worst, Math.Max(onCount[k] / countArea[k] / CountCoverShare, named[k] ? onName[k] / nameArea[k] / NameCoverShare : 0));
                return worst;
            }
            bool Crowding(int k, int o)
            {
                CounterLayout a = layouts[k], b = layouts[o];
                Rect ac = a.Count.At(px[k], py[k]), an = a.Name.At(px[k], py[k]), bc = b.Count.At(px[o], py[o]), bn = b.Name.At(px[o], py[o]);
                // (Labels over labels only: the frames are drawn under them all.)
                return Rect.Common(ac, bc) + Rect.Common(ac, bn) + Rect.Common(an, bc) + Rect.Common(an, bn) > 0;
            }
            double bestWorst = relax ? Worst() : 0;
            int stalled = 0;
            double[] bestX = Buf(ref _bBestX, n), bestY = Buf(ref _bBestY, n);
            Array.Copy(px, bestX, n);
            Array.Copy(py, bestY, n);
            for (int pass = 0; relax && pass < (warm != null ? WarmPasses : RelaxPasses) && bestWorst > RelaxCost; pass++)
            {
                bool moved = false;
                foreach (int k in order)
                    foreach (int o in near[k])
                    {
                        if (o < k)
                            continue;
                        double ox = hw[k] + hw[o] - Math.Abs(px[o] - px[k]), oy = hh[k] + hh[o] - Math.Abs(py[o] - py[k]);
                        if (ox <= 0 || oy <= 0 || !Crowding(k, o))
                            continue;
                        moved = true;
                        if (ox / hw[k] < oy / hh[k])
                        {
                            double s = px[o] > px[k] || px[o] == px[k] && o > k ? 1 : -1;
                            px[k] -= s * ox / 4;
                            px[o] += s * ox / 4;
                        }
                        else
                        {
                            double s = py[o] > py[k] || py[o] == py[k] && o > k ? 1 : -1;
                            py[k] -= s * oy / 4;
                            py[o] += s * oy / 4;
                        }
                        for (int m = k, turn = 0; turn < 2; m = o, turn++)
                        {
                            double dx = px[m] - homeX[m], dy = py[m] - homeY[m], d = Math.Sqrt(dx * dx + dy * dy);
                            if (d > push)
                                (px[m], py[m]) = (homeX[m] + dx / d * push, homeY[m] + dy / d * push);
                        }
                    }
                if (!moved)
                    break;
                double now = Worst();
                if (now < bestWorst - 1e-9)
                {
                    bestWorst = now;
                    Array.Copy(px, bestX, n);
                    Array.Copy(py, bestY, n);
                    stalled = 0;
                }
                // (StallPasses with no better state: the easing has done what it can.)
                else if (++stalled >= StallPasses)
                    break;
            }
            Array.Copy(bestX, px, n);
            Array.Copy(bestY, py, n);
            // (Then the most covered counter (its own count box or name over RelaxCost of its bar) lifted and placed again against
            // all the others, if a place round its home is better: what the greedy order and the easing left, at most PolishRounds, each once.)
            bool[] tried = Buf(ref _bTried, n);
            Array.Clear(tried, 0, n);
            for (int round = 0; relax && round < PolishRounds; round++)
            {
                Worst();
                int k = -1;
                double most = RelaxCost;
                for (int i = 0; i < n; i++)
                {
                    double own = Math.Max(onCount[i] / countArea[i] / CountCoverShare, named[i] ? onName[i] / nameArea[i] / NameCoverShare : 0);
                    if (!tried[i] && own > most + 1e-9)
                        (most, k) = (own, i);
                }
                if (k < 0)
                    break;
                tried[k] = true;
                for (int i = 0; i < n; i++)
                {
                    onCount[i] = onName[i] = 0;
                    isPlaced[i] = false;
                }
                foreach (int i in order)
                    if (i != k)
                        Commit(i);
                double hx = homeX[k], hy = homeY[k], bx = px[k], by = py[k], bestCost = Cost(k, px[k], py[k]), was = bestCost;
                foreach (var (dx, dy) in Directions(nx[k], ny[k], coarse: false))
                    for (double d = 0; d <= push + 1e-9; d += 2 * PushStepPx)
                    {
                        double length = Math.Sqrt(dx * dx + dy * dy), x = hx + dx / length * d, y = hy + dy / length * d;
                        double cost = Cost(k, x, y, bestCost);
                        if (cost < bestCost - 1e-9)
                            (bestCost, bx, by) = (cost, x, y);
                    }
                if (bestCost < was - 1e-9)
                    (px[k], py[k]) = (bx, by);
            }
            for (int k = 0; k < n; k++)
            {
                counters[k].Shown = new GeoPoint(-py[k] / step, px[k] / step);
                counters[k].Leader = Math.Sqrt((px[k] - homeX[k]) * (px[k] - homeX[k]) + (py[k] - homeY[k]) * (py[k] - homeY[k])) > LeaderPx;
            }
        }

        // (The directions a counter is tried in, the normal first: back from the line, then along it either way, then sixteen
        // round, the ones toward the line last.) (The armies' greedy placing coarser: every other direction, twice the step.)
        // ((An hour's layout under 2 ms.) Each normal's made once (the line's cells are few).)
        private readonly Dictionary<(double, double, bool), (double, double)[]> _directions = new Dictionary<(double, double, bool), (double, double)[]>();

        private (double, double)[] Directions(double nx, double ny, bool coarse)
        {
            if (_directions.TryGetValue((nx, ny, coarse), out var made))
                return made;
            if (_directions.Count > 4096)
                _directions.Clear();
            made = Directions(nx, ny);
            if (coarse)
                made = made.Where((_, i) => i % 2 == 0).ToArray();
            return _directions[(nx, ny, coarse)] = made;
        }

        private static (double, double)[] Directions(double nx, double ny)
        {
            var all = new List<(double, double, double)>();
            for (int i = 0; i < 16; i++)
            {
                double a = Math.PI * 2 * i / 16, dx = nx * Math.Cos(a) - ny * Math.Sin(a), dy = nx * Math.Sin(a) + ny * Math.Cos(a);
                all.Add((dx, dy, Math.Abs(Math.Abs(a - Math.PI) - Math.PI) + (i > 8 ? 0.01 : 0)));
            }
            return all.OrderBy(d => Math.Round(d.Item3, 6) == 0 ? 0 : Math.Abs(Math.Round(d.Item3 - Math.PI / 2, 6)) < 0.02 ? 1 : 2 + d.Item3).Select(d => (d.Item1, d.Item2)).ToArray();
        }

        // ((Don't spread again on an hour where nothing moved.) The last layout of each level: its counters' keys,
        // places and boxes at a half-step, and where each was drawn.)
        // (Its half-step too, each counter's offset from its home in px (the next spread's warm start at that half-step), and
        // each cluster's layout by its signature (a cluster not changed since kept as it was). (No garbage per rebuild.)
        // One for each level (armies or corps) and half-step, its signature a hash, two of each table kept and swapped, filled again in place.)
        private sealed class LaidOut
        {
            public bool Made;
            public ulong Signature;
            public Dictionary<string, Place> Places = new Dictionary<string, Place>(StringComparer.Ordinal), Next = new Dictionary<string, Place>(StringComparer.Ordinal);
            public Dictionary<ulong, (GeoPoint Shown, bool Leader)[]> Clusters = new Dictionary<ulong, (GeoPoint, bool)[]>(), NextClusters = new Dictionary<ulong, (GeoPoint, bool)[]>();
        }

        // (Where a counter was drawn, and its offset from its home in px at that half-step.)
        internal readonly struct Place
        {
            public readonly GeoPoint Shown;
            public readonly bool Leader;
            public readonly double X, Y;

            public Place(GeoPoint shown, bool leader, double x, double y) => (Shown, Leader, X, Y) = (shown, leader, x, y);

            public static Place Of(CorpsCounter c, double step) => new Place(c.Shown, c.Leader, (c.Shown.Lon - c.At.Lon) * step, -(c.Shown.Lat - c.At.Lat) * step);
        }

        private readonly Dictionary<(bool, int), LaidOut> _laidOut = new Dictionary<(bool, int), LaidOut>();
        private ulong[] _hashes = new ulong[64];
        private readonly List<CorpsCounter> _members = new List<CorpsCounter>();

        // (A 64-bit FNV-1a of a string's characters (none: 0), and a mix of two hashes: the signatures without strings made.)
        private static ulong HashOf(string s)
        {
            if (s == null)
                return 0;
            ulong h = 14695981039346656037UL;
            foreach (char ch in s)
                h = (h ^ ch) * 1099511628211UL;
            return h;
        }

        private static ulong Mix(ulong h, ulong v) => (h ^ (v + 0x9E3779B97F4A7C15UL + (h << 6) + (h >> 2))) * 1099511628211UL;

        // (A counter's signature: its key, place, box and words.)
        private static ulong HashOf(CorpsCounter c)
        {
            var (w, h) = BoxPx(c);
            ulong x = Mix(HashOf(c.Key), (ulong)(long)Math.Round(c.At.Lat * 1e4));
            x = Mix(x, (ulong)(long)Math.Round(c.At.Lon * 1e4));
            x = Mix(x, ((ulong)(uint)(int)w << 32) | (uint)(int)h);
            x = Mix(x, HashOf(c.Count));
            x = Mix(x, HashOf(c.Name));
            return Mix(x, HashOf(c.Sub));
        }

        // What the map draws at a zoom: far out the army-level counters, from CorpsFullPpd the corps; spread apart (Spread).
        // The armies never merged, the corps only with their own parts. (Corps may overlap some.) Every front at the
        // same step, whatever its crowding: never a front switched back to its armies in play, so no flicker. Spread only when the
        // counters, their places or boxes, or the half-step changed since the last layout of this level.
        // (Merge locally when crowded.) In the corps band, where a front's labels pile up, the corps of one command merged
        // into its counter (Local), decided once a campaign day for each front, side and half-step. (An hour's layout under 2 ms.)
        // The counters spread in clusters (Clusters: those that could touch once pushed their most), a cluster spread only when its own counters
        // changed, warm from the last layout at this half-step.
        // (`named` false: drawn without their names (CounterNamed), the boxes reckoned so. The day's merges (Local) always
        // reckon them named: the same decision at every zoom.)
        public List<CorpsCounter> Layout(List<CorpsCounter> groups, double ppd, string viewer, bool armies, bool named = true)
        {
            int level = FrontCounters.ZoomLevel(Math.Max(0.5, ppd));
            foreach (CorpsCounter g in groups)
                g.Unnamed = false;
            List<CorpsCounter> counters = armies ? Armies(groups, viewer) : Local(Merge(groups, ppd, viewer), ppd, viewer);
            foreach (CorpsCounter c in counters)
                c.Unnamed = !named;

            int n = counters.Count;
            if (_hashes.Length < n)
                _hashes = new ulong[Math.Max(n, 2 * _hashes.Length)];
            ulong signature = (ulong)(long)level;
            for (int i = 0; i < n; i++)
                signature = Mix(signature, _hashes[i] = HashOf(counters[i]));
            if (!_laidOut.TryGetValue((armies, level), out LaidOut last))
                _laidOut[(armies, level)] = last = new LaidOut();
            _estimated.TryGetValue(level, out Dictionary<string, Place> estimated);
            if (last.Made && last.Signature == signature)
            {
                foreach (CorpsCounter c in counters)
                    (c.Shown, c.Leader) = last.Places.TryGetValue(c.Key, out Place place) ? (place.Shown, place.Leader) : (c.At, false);
                estimated?.Clear();
                return counters;
            }
            double step = FrontCounters.PpdOf(level);
            // (A decision's new counters warm from its estimate: no search for them on the hour it is made.)
            IReadOnlyDictionary<string, Place> warm = last.Made ? last.Places : null;
            last.Next.Clear();
            last.NextClusters.Clear();
            foreach (List<int> cluster in Clusters(counters, step))
            {
                ulong id = 0x51ED27UL;
                _members.Clear();
                foreach (int i in cluster)
                {
                    id = Mix(id, _hashes[i]);
                    _members.Add(counters[i]);
                }
                if (last.Made && last.Clusters.TryGetValue(id, out var kept) && kept.Length == _members.Count)
                    for (int i = 0; i < kept.Length; i++)
                        (_members[i].Shown, _members[i].Leader) = kept[i];
                else
                {
                    Spread(_members, ppd, relax: !armies, warm: warm, also: estimated);
                    kept = new (GeoPoint, bool)[_members.Count];
                    for (int i = 0; i < kept.Length; i++)
                        kept[i] = (_members[i].Shown, _members[i].Leader);
                }
                last.NextClusters[id] = kept;
            }
            foreach (CorpsCounter c in counters)
                last.Next[c.Key] = Place.Of(c, step);
            (last.Places, last.Next) = (last.Next, last.Places);
            (last.Clusters, last.NextClusters) = (last.NextClusters, last.Clusters);
            (last.Made, last.Signature) = (true, signature);
            estimated?.Clear();
            return counters;
        }

        // (The counters in clusters: two in one when their homes are near enough for their labels to touch once both are pushed
        // their most (transitively), each cluster in the counters' order, the clusters by their first. Its lists kept and reused.)
        private int[] _of = new int[64], _clusterOf = new int[64];
        private readonly List<List<int>> _clusterPool = new List<List<int>>(), _clusters = new List<List<int>>();

        private List<List<int>> Clusters(List<CorpsCounter> counters, double step)
        {
            int n = counters.Count;
            if (_of.Length < n)
                (_of, _clusterOf) = (new int[Math.Max(n, 2 * _of.Length)], new int[Math.Max(n, 2 * _of.Length)]);
            int[] of = _of;
            for (int i = 0; i < n; i++)
                (of[i], _clusterOf[i]) = (i, -1);
            int Root(int i)
            {
                while (of[i] != i)
                    i = of[i] = of[of[i]];
                return i;
            }
            double reachX = (2 * MaxPushPx + NameWidthPx + 2 * CountMinPx) / step, reachY = (2 * MaxPushPx + BoxHeightPx + 3 * NameLinePx + SubLinePx) / step;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                    if (Math.Abs(counters[i].At.Lon - counters[j].At.Lon) < reachX && Math.Abs(counters[i].At.Lat - counters[j].At.Lat) < reachY)
                    {
                        int a = Root(i), b = Root(j);
                        if (a != b)
                            of[Math.Max(a, b)] = Math.Min(a, b);
                    }
            foreach (List<int> used in _clusters)
            {
                used.Clear();
                _clusterPool.Add(used);
            }
            _clusters.Clear();
            for (int i = 0; i < n; i++)
            {
                int root = Root(i);
                if (_clusterOf[root] < 0)
                {
                    List<int> cluster;
                    if (_clusterPool.Count > 0)
                    {
                        cluster = _clusterPool[_clusterPool.Count - 1];
                        _clusterPool.RemoveAt(_clusterPool.Count - 1);
                    }
                    else
                        cluster = new List<int>();
                    _clusterOf[root] = _clusters.Count;
                    _clusters.Add(cluster);
                }
                _clusters[_clusterOf[root]].Add(i);
            }
            return _clusters;
        }

        // --- (Merge locally when crowded) Local merges -------------------------------------------------------------

        // (The bars a decision aims under, on its quick estimate (a coarse greedy spread of the front alone, within DecidePushPx):
        // far below the readability bars (CountCoverShare, NameCoverShare), so that the front's moves over the rest of the day (a decision holds
        // a day) keep the map's full spread under them; from RoomyPpd the bars themselves at the full push. A crowd: the same side's counters
        // within CrowdMarginPx of an over one. At most MaxLocalMerges rounds a decision.)
        public const double CrowdCountShare = 0.02, CrowdNameShare = 0.1, CrowdMarginPx = 20, DecidePushPx = 50, RoomyPpd = 181;
        public const int MaxLocalMerges = 40;

        // ((An enemy merge of unidentified formations by command would leak that they share one.) Unidentified enemy
        // formations merged by nearness alone: one XX+ counter under this name, a band of their size, its tooltip naming only those identified.)
        public const string BlindName = "ENEMY FORMATIONS";

        // (The last decisions' estimated places (by half-step, then key): that half-step's next spread warm from them.)
        private readonly Dictionary<int, Dictionary<string, Place>> _estimated = new Dictionary<int, Dictionary<string, Place>>();

        // (How many decisions made (a half-step's, all fronts): the tests' measure of the "once a day".)
        public int CrowdDecisions;

        // ((The daily decision depends on the state, not on when it's first made.) The half-steps the corps are
        // drawn at (CorpsOpacity over 0): those the map draws decided at the land war's first hour of a campaign day (Step), from the state then, kept for the
        // day in the view (_merges; never saved), by half-step, viewer and fog (the fog cheat, the player's side).)
        private static readonly int[] CorpsLevels = Enumerable.Range(8, 14).Where(l => CorpsOpacity(FrontCounters.PpdOf(l)) > 0).ToArray();

        // ((Save the state, not the view.) The day's decisions by half-step, viewer and fog ("13|blue|fog"): the map's
        // view, never saved (a load decides again, from the state, the first time each half-step is drawn); only today's kept.
        private readonly SortedDictionary<string, CorpsMerges> _merges = new SortedDictionary<string, CorpsMerges>(StringComparer.Ordinal);

        // (The tests' look at them.)
        internal SortedDictionary<string, CorpsMerges> Merges => _merges;

        // (A half-step's local merges for a day: each "front|o|a+b" (ours) or "front|e|a+b" (the enemy's; "?a+b" his unidentified, by nearness).)
        internal sealed class CorpsMerges
        {
            public DateTime Day;
            public readonly List<string> Sets = new List<string>();
        }

        private string MergeKey(int level, string viewer) => level.ToString(CultureInfo.InvariantCulture) + "|" + viewer + "|" + (_state.Definition.fogOfWar ? "fog" : "clear");

        // (A day's decision as read: by front and side, the sets' corps ids and whether a set is the enemy's unidentified (by nearness).)
        private readonly Dictionary<string, (CorpsMerges Source, DateTime Day, int Count, Dictionary<(string, bool), List<(string[] Ids, bool Blind, string Text)>> Sets)> _parsed =
            new Dictionary<string, (CorpsMerges, DateTime, int, Dictionary<(string, bool), List<(string[], bool, string)>>)>(StringComparer.Ordinal);
        private readonly Dictionary<(int, string, bool), string> _mergeKeys = new Dictionary<(int, string, bool), string>();

        private Dictionary<(string, bool), List<(string[] Ids, bool Blind, string Text)>> Decided(int level, string viewer)
        {
            var at = (level, viewer, _state.Definition.fogOfWar);
            if (!_mergeKeys.TryGetValue(at, out string key))
                _mergeKeys[at] = key = MergeKey(level, viewer);
            if (!_merges.TryGetValue(key, out CorpsMerges merges) || merges.Day != _state.Now.Date)
                return null;
            if (_parsed.TryGetValue(key, out var parsed) && ReferenceEquals(parsed.Source, merges) && parsed.Day == merges.Day && parsed.Count == merges.Sets.Count)
                return parsed.Sets;
            var sets = new Dictionary<(string, bool), List<(string[], bool, string)>>();
            foreach (string set in merges.Sets)
            {
                // ("front|o|a+b", "front|e|?a+b": the enemy's unidentified, by nearness.)
                int bar = set.IndexOf('|'), second = set.IndexOf('|', bar + 1);
                if (bar < 0 || second < 0)
                    continue;
                string front = set.Substring(0, bar), text = set.Substring(second + 1);
                bool ours = set[bar + 1] == 'o', blind = text.StartsWith("?", StringComparison.Ordinal);
                if (!sets.TryGetValue((front, ours), out var list))
                    sets[(front, ours)] = list = new List<(string[], bool, string)>();
                list.Add(((blind ? text.Substring(1) : text).Split('+'), blind, text));
            }
            _parsed[key] = (merges, merges.Day, merges.Sets.Count, sets);
            return sets;
        }

        // The local merges in force for `front`'s `ours` side at `ppd`'s half-step for the player (none decided: empty), as "a+b" ("?a+b": the
        // enemy's unidentified, by nearness).
        public IReadOnlyList<string> LocalMerges(string front, bool ours, double ppd)
        {
            var sets = Decided(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)), _state.PlayerSideId);
            return sets != null && sets.TryGetValue((front, ours), out var list) ? list.Select(s => s.Text).ToList() : new List<string>();
        }

        // The day's decisions at the corps half-steps the map has drawn (_wanted), from the state at the land war's first hour of
        // the day (Step); a half-step already decided today kept; one first drawn later in the day decided then (Local) and kept for the day.
        // The days before forgotten. (Measured: every half-step at once cost the day's first hour some 20 ms; only those drawn, a few ms.)
        private readonly HashSet<int> _wanted = new HashSet<int>();

        private void DecideDay(string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            DateTime day = _state.Now.Date;
            List<int> due = null;
            foreach (int level in CorpsLevels)
                if (_wanted.Contains(level) && Decided(level, viewer) == null)
                    (due ??= new List<int>()).Add(level);
            if (due == null)
                return;
            foreach (string old in _merges.Where(e => e.Value.Day != day).Select(e => e.Key).ToList())
                _merges.Remove(old);
            List<CorpsCounter> groups = Groups(FrontCounters.Visible(_state, _fronts, viewer, recce ?? new List<(GeoPoint, double)>()), viewer);
            foreach (int level in due)
                DecideLevel(level, Merge(groups, FrontCounters.PpdOf(level), viewer), viewer);
        }

        // One half-step's decision, every front with counters (Decide), kept for the day (_merges).
        private CorpsMerges DecideLevel(int level, List<CorpsCounter> counters, string viewer)
        {
            var merges = new CorpsMerges { Day = _state.Now.Date };
            double ppd = FrontCounters.PpdOf(level);
            var fronts = new SortedDictionary<string, List<CorpsCounter>>(StringComparer.Ordinal);
            foreach (CorpsCounter c in counters)
            {
                if (!fronts.TryGetValue(c.FrontId ?? "", out List<CorpsCounter> list))
                    fronts[c.FrontId ?? ""] = list = new List<CorpsCounter>();
                list.Add(c);
            }
            foreach (var front in fronts)
            {
                var (ours, theirs) = Decide(front.Value, ppd, viewer, level);
                foreach (string set in ours)
                    merges.Sets.Add(front.Key + "|o|" + set);
                foreach (string set in theirs)
                    merges.Sets.Add(front.Key + "|e|" + set);
            }
            _merges[MergeKey(level, viewer)] = merges;
            CrowdDecisions++;
            return merges;
        }

        // (Only where counters pile up, the corps of one army merge into that army's counter; at most one change per front
        // per day; zooming in shows them all.) The corps band's counters (Merge's) with the day's local merges applied (decided at the day's
        // first land war hour, DecideDay; none yet today: now, DecideLevel). A merged command an army-level counter (as at the army step: XXXX, its
        // divisions in the count box, "N CORPS" under ours, the enemy's fog as there); one corps' parts rejoined its own counter; the enemy's
        // unidentified, near each other, one XX+ counter (BlindName).
        private List<CorpsCounter> Local(List<CorpsCounter> counters, double ppd, string viewer)
        {
            int level = FrontCounters.ZoomLevel(Math.Max(0.5, ppd));
            _wanted.Add(level);
            var decided = Decided(level, viewer);
            if (decided == null)
            {
                DecideLevel(level, counters, viewer);
                decided = Decided(level, viewer);
            }
            if (decided == null || decided.Count == 0)
                return counters;
            List<CorpsCounter> result = null;
            foreach (var entry in decided)
                foreach (var (ids, blind, _) in entry.Value)
                {
                    List<CorpsCounter> parts = null;
                    foreach (CorpsCounter c in result ?? counters)
                        if (c.FrontId == entry.Key.Item1 && c.Ours == entry.Key.Item2 && Array.IndexOf(ids, c.CorpsId) >= 0)
                            (parts ??= new List<CorpsCounter>()).Add(c);
                    if (parts == null || parts.Count < 2)
                        continue;
                    result ??= new List<CorpsCounter>(counters);
                    foreach (CorpsCounter p in parts)
                        result.Remove(p);
                    result.Add(Combine(parts, viewer, blind));
                }
            if (result == null)
                return counters;
            result.Sort(ShownOrder);
            return result;
        }

        // (The largest first, then by key.)
        private static readonly Comparison<CorpsCounter> LargestFirst = (a, b) => a.Size != b.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Key, b.Key);

        // (Ours first, then west to east, north to south, then by key: the counters' order everywhere.)
        private static readonly Comparison<CorpsCounter> ShownOrder = (a, b) =>
            a.Ours != b.Ours ? (a.Ours ? -1 : 1) : a.At.Lon != b.At.Lon ? a.At.Lon.CompareTo(b.At.Lon) : a.At.Lat != b.At.Lat ? b.At.Lat.CompareTo(a.At.Lat) : string.CompareOrdinal(a.Key, b.Key);

        // A command's (or one corps') counters on a front as one: the largest first (its corps first: the card a click opens), its figures and
        // words anew. Several corps: an army-level counter keyed by its corps; one corps: its own counter's key (its main body's).
        // `blind`: the enemy's unidentified by nearness, no command implied (BlindName).
        private CorpsCounter Combine(List<CorpsCounter> parts, string viewer, bool blind = false)
        {
            parts.Sort(LargestFirst);
            CorpsCounter head = parts[0];
            var ids = new List<string>(parts.Count);
            foreach (CorpsCounter p in parts)
                if (!ids.Contains(p.CorpsId))
                    ids.Add(p.CorpsId);
            var c = new CorpsCounter { Ours = head.Ours, CorpsId = head.CorpsId, FrontId = head.FrontId, Blind = blind && !head.Ours };
            foreach (CorpsCounter p in parts)
            {
                c.Units.AddRange(p.Units);
                foreach (CorpsDefinition k in p.Corps)
                    if (!c.Corps.Contains(k))
                        c.Corps.Add(k);
            }
            ids.Sort(StringComparer.Ordinal);
            // ((Audit) The largest corps first by its own total, not by its largest part: a corps split in two smaller parts
            // came after a smaller corps in one, and a click opened the smaller corps' card.)
            LargestCorpsFirst(c);
            if (ids.Count > 1 && c.Corps.Count > 0 && ids.Contains(c.Corps[0].id))
                c.CorpsId = c.Corps[0].id;
            if (c.Blind)
                c.Key = "lb:" + string.Join("+", ids) + "@" + c.FrontId;
            else if (ids.Count > 1)
            {
                // (As at the army step: a support formation joined to one field corps leaves it that corps' counter.)
                c.Army = c.Corps.Count(k => !k.support) > 1;
                c.Parent = c.Corps.FirstOrDefault()?.parent ?? head.Corps.FirstOrDefault()?.parent;
                c.Key = (c.Ours ? "lo:" : "le:") + string.Join("+", ids) + "@" + c.FrontId;
            }
            else
                c.Key = (c.Ours ? "o:" : "e:") + head.CorpsId + "@" + c.FrontId;
            Figure(c, viewer);
            return c;
        }

        // ((Audit) A merged counter's corps, the largest first by the size of its divisions in the counter (LandBattle.Size), then
        // by id: the first is the card a click opens and the tooltip's first row.)
        private void LargestCorpsFirst(CorpsCounter c)
        {
            if (c.Corps.Count < 2)
                return;
            var size = new Dictionary<string, double>();
            foreach (CounterUnit u in c.Units)
                if (CorpsIdOf(u.Division) is string id)
                    size[id] = (size.TryGetValue(id, out double s) ? s : 0) + LandBattle.Size(u.Division);
            double Of(CorpsDefinition k) => size.TryGetValue(k.id, out double s) ? s : 0;
            c.Corps.Sort((a, b) => Of(a) != Of(b) ? Of(b).CompareTo(Of(a)) : string.CompareOrdinal(a.id, b.id));
        }

        // A corps counter's command (its corps' "parent"; none: its own, never merged with another).
        private static string CommandOf(CorpsCounter c) => c.Corps.FirstOrDefault()?.parent;

        // (Merge locally when crowded; the design: crowding judged from the label boxes, LayoutOf) One front's decision, both
        // sides: its counters spread greedily on their own (Spread without easing: the estimate), each one's count box and name measured against
        // the others' labels (LabelCover); while one is over CrowdCountShare or CrowdNameShare, the crowds round those over (same side, boxes
        // within CrowdMarginPx) are looked at and the most crowded mergeable group in one merged: a corps' own parts first (a detachment rejoining
        // its corps), else the corps of one command (never two commands, fronts or sides); (fog) the enemy's by command
        // only once identified, his unidentified ones by nearness alone, last; then measured again; until they fit or nothing more merges.
        // Each side's sets of corps ids ("a+b", each sorted, the sets disjoint; "?a+b" the enemy's unidentified).
        private (List<string> Ours, List<string> Theirs) Decide(List<CorpsCounter> counters, double ppd, string viewer, int level)
        {
            double step = FrontCounters.PpdOf(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)));
            // (Near the corps' first step (under RoomyPpd) the decision keeps a day's room for the front's moves (the strict shares
            // and DecidePushPx: the day's later hours stay under the bars); further in, where the labels have room, only what would be over
            // the bars at the full push merges ("zooming in shows them all").)
            bool roomy = step >= RoomyPpd - 1e-6;
            double countShare = roomy ? CountCoverShare : CrowdCountShare, nameShare = roomy ? NameCoverShare : CrowdNameShare;
            var work = new List<CorpsCounter>(counters);
            // (Each working counter's corps ids: a merge's grows; the enemy's merged by nearness.)
            var ids = new Dictionary<CorpsCounter, List<string>>();
            var blind = new HashSet<CorpsCounter>();
            foreach (CorpsCounter c in work)
                ids[c] = new List<string> { c.CorpsId };
            bool Known(CorpsCounter c) => c.Ours || c.Exact || c.Identified && !blind.Contains(c);
            // ((A decision in a few ms.) Each round's estimate warm from the round before: only the merged and those they crowd
            // searched again. The first cold: the decision the same from the same state.)
            Dictionary<string, Place> warm = null;
            for (int round = 0; round < MaxLocalMerges && work.Count > 1; round++)
            {
                Spread(work, ppd, relax: false, warm: warm, push: roomy ? MaxPushPx : DecidePushPx);
                warm ??= new Dictionary<string, Place>(StringComparer.Ordinal);
                warm.Clear();
                foreach (CorpsCounter c in work)
                    warm[c.Key] = Place.Of(c, step);
                List<(double Count, double Name)> cover = LabelCover(work, step);
                var over = new List<int>();
                for (int k = 0; k < work.Count; k++)
                    if (cover[k].Count > countShare || cover[k].Name > nameShare)
                        over.Add(k);
                if (over.Count == 0)
                    break;
                var boxes = work.Select(c =>
                {
                    var (w, h) = BoxPx(c);
                    double x = c.Shown.Lon * step, y = -c.Shown.Lat * step;
                    return new Rect(x - w / 2, y - h / 2, x + w / 2, y + h / 2);
                }).ToArray();
                // (The candidates: a corps' own parts before a command's corps before the enemy's unidentified by nearness, then the most covered,
                // then by their keys. (A decision in a few ms.) Each round the best merged, and with it every next best sharing no
                // counter with those taken: crowds apart merged in the same round, as they would be one after the other.)
                int count = work.Count;
                var isOver = new bool[count];
                foreach (int k in over)
                    isOver[k] = true;
                var command = new string[count];
                var known = new bool[count];
                for (int o = 0; o < count; o++)
                    (command[o], known[o]) = (CommandOf(work[o]), Known(work[o]));
                var candidates = new Dictionary<string, (int Rank, double Score, List<int> Members)>(StringComparer.Ordinal);
                var crowd = new List<int>();
                var grouped = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                foreach (int k in over)
                {
                    Rect around = new Rect(boxes[k].X0 - CrowdMarginPx, boxes[k].Y0 - CrowdMarginPx, boxes[k].X1 + CrowdMarginPx, boxes[k].Y1 + CrowdMarginPx);
                    crowd.Clear();
                    for (int o = 0; o < count; o++)
                        if (work[o].Ours == work[k].Ours && (o == k || Rect.Common(around, boxes[o]) > 0))
                            crowd.Add(o);
                    for (int rank = 0; rank < 3; rank++)
                    {
                        grouped.Clear();
                        foreach (int o in crowd)
                        {
                            string by = rank == 0 ? (known[o] && !work[o].Army ? work[o].CorpsId ?? "" : null)
                                : rank == 1 ? (known[o] ? command[o] : null)
                                : !known[o] ? "?" : null;
                            if (by == null)
                                continue;
                            if (!grouped.TryGetValue(by, out List<int> list))
                                grouped[by] = list = new List<int>();
                            list.Add(o);
                        }
                        foreach (List<int> members in grouped.Values)
                        {
                            if (members.Count < 2 || !members.Any(o => isOver[o]))
                                continue;
                            string name = rank + ":" + string.Join("+", members.Select(o => work[o].Key));
                            if (!candidates.ContainsKey(name))
                                candidates[name] = (rank, members.Sum(o => cover[o].Count + cover[o].Name), new List<int>(members));
                        }
                    }
                }
                if (candidates.Count == 0)
                    break;
                var taken = new HashSet<int>();
                var merges = new List<(List<int> Members, bool Blind)>();
                foreach (var candidate in candidates.OrderBy(x => x.Value.Rank).ThenByDescending(x => x.Value.Score).ThenBy(x => x.Key, StringComparer.Ordinal))
                {
                    if (candidate.Value.Members.Any(taken.Contains))
                        continue;
                    merges.Add((candidate.Value.Members, candidate.Value.Rank == 2));
                    foreach (int o in candidate.Value.Members)
                        taken.Add(o);
                }
                // (A merge takes every counter of its corps on the front and side, as Local applies it.)
                var gone = new HashSet<CorpsCounter>();
                foreach (var (members, byNearness) in merges)
                {
                    var merging = new HashSet<string>(members.SelectMany(o => ids[work[o]]), StringComparer.Ordinal);
                    bool side = work[members[0]].Ours;
                    List<CorpsCounter> parts = work.Where(c => c.Ours == side && !gone.Contains(c) && ids[c].Any(merging.Contains)).ToList();
                    if (parts.Count < 2)
                        continue;
                    foreach (CorpsCounter p in parts)
                        gone.Add(p);
                    bool unknown = byNearness || parts.Any(blind.Contains);
                    CorpsCounter merged = Combine(parts, viewer, unknown);
                    ids[merged] = parts.SelectMany(p => ids[p]).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
                    if (unknown)
                        blind.Add(merged);
                    work.Add(merged);
                }
                work.RemoveAll(gone.Contains);
            }
            if (!_estimated.TryGetValue(level, out Dictionary<string, Place> estimated))
                _estimated[level] = estimated = new Dictionary<string, Place>(StringComparer.Ordinal);
            foreach (CorpsCounter c in work)
                estimated[c.Key] = Place.Of(c, step);
            var ours = new List<string>();
            var theirs = new List<string>();
            foreach (CorpsCounter c in work)
                if (ids[c].Count > 1 || counters.Count(o => o.Ours == c.Ours && o.CorpsId == c.CorpsId) > 1 && !counters.Contains(c))
                    (c.Ours ? ours : theirs).Add((blind.Contains(c) ? "?" : "") + string.Join("+", ids[c]));
            return (ours, theirs);
        }

        // (See the class) The outlines at `ppd`'s half-step: ours, and the enemy's identified (or exact) ones.
        public List<CorpsBracket> Brackets(List<CorpsCounter> groups, double ppd)
        {
            double step = FrontCounters.PpdOf(FrontCounters.ZoomLevel(Math.Max(0.5, ppd)));
            var brackets = new List<CorpsBracket>();
            foreach (CorpsCounter c in groups)
            {
                if (!(c.Ours || c.Identified || c.Exact) || c.Units.Count == 0)
                    continue;
                // (Each division's place a circle of RadiusPx in pixels from the west and north, then their hull.)
                var points = new List<(double X, double Y)>();
                foreach (CounterUnit u in c.Units)
                    for (int k = 0; k < CirclePoints; k++)
                    {
                        double a = 2 * Math.PI * k / CirclePoints;
                        points.Add((u.At.Lon * step + BracketRadiusPx * Math.Cos(a), -u.At.Lat * step + BracketRadiusPx * 0.9 * Math.Sin(a)));
                    }
                List<(double X, double Y)> hull = Hull(points);
                double minX = hull.Min(p => p.X), minY = hull.Min(p => p.Y), maxX = hull.Max(p => p.X), maxY = hull.Max(p => p.Y);
                var b = new CorpsBracket
                {
                    Ours = c.Ours, Key = c.Key, Group = c, Ppd = step, Width = maxX - minX, Height = maxY - minY,
                    Anchor = new GeoPoint(-minY / step, minX / step),
                    Label = $"{c.Name ?? "?"} · {(c.Exact ? c.Divisions + " DIV" : (c.Ours ? "" : "EST. ") + c.Count)}",
                };
                foreach (var (x, y) in hull)
                    b.Outline.Add((x - minX, y - minY));
                var top = hull.OrderBy(p => p.Y).ThenBy(p => p.X).First();
                b.Tab = new GeoPoint(-top.Y / step, top.X / step);
                brackets.Add(b);
            }
            return brackets;
        }

        // Andrew's monotone chain: the convex hull, clockwise on the screen.
        private static List<(double X, double Y)> Hull(List<(double X, double Y)> points)
        {
            points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var lower = new List<(double, double)>();
            foreach (var p in points)
            {
                while (lower.Count >= 2 && Cross(lower[lower.Count - 2], lower[lower.Count - 1], p) <= 0)
                    lower.RemoveAt(lower.Count - 1);
                lower.Add(p);
            }
            var upper = new List<(double, double)>();
            for (int i = points.Count - 1; i >= 0; i--)
            {
                var p = points[i];
                while (upper.Count >= 2 && Cross(upper[upper.Count - 2], upper[upper.Count - 1], p) <= 0)
                    upper.RemoveAt(upper.Count - 1);
                upper.Add(p);
            }
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);
            lower.AddRange(upper);
            return lower;
        }

        // --- The zoom ladder (see the class) -------------------------------------------------------------------------------------------

        // 0 at `gone` and below, 1 at `full` and above, in MapLabelFade's steps between (NaN: whole).
        private static double Ramp(double ppd, double gone, double full) =>
            double.IsNaN(ppd) || ppd >= full ? 1 : ppd <= gone ? 0 : Math.Round((ppd - gone) / (full - gone) / MapLabelFade.Step) * MapLabelFade.Step;

        private static double Stepped(double value) => Math.Round(value / MapLabelFade.Step) * MapLabelFade.Step;

        // The army-level counters: whole far out, gone where the corps are whole.
        public static double ArmyOpacity(double ppd) => double.IsNaN(ppd) ? 0 : Stepped(1 - Ramp(ppd, ArmyFullPpd, CorpsFullPpd));

        // (How large a corps or army counter is drawn at `ppd` (see CounterSmallest), and whether with its name.)
        public static double CounterScale(double ppd) =>
            double.IsNaN(ppd) || ppd >= CorpsLastPpd ? 1 : ppd <= CorpsFullPpd ? CounterSmallest
            : CounterSmallest + (1 - CounterSmallest) * Math.Log(ppd / CorpsFullPpd, CorpsLastPpd / CorpsFullPpd);

        public static bool CounterNamed(double ppd) => ppd >= CounterNamesPpd;

        // The zoom to lay counters out for at the half-step `step`: all Layout's boxes and pushes are in full-size px, so a counter drawn at
        // scale s is spread as a whole one on a map 1 / s larger.
        public static double LayoutPpd(double step) => step / CounterScale(step);

        // The corps counters: in as the armies go, out as the divisions come (FrontCounters.CounterOpacity).
        public static double CorpsOpacity(double ppd) => double.IsNaN(ppd) ? 0 : Stepped(Ramp(ppd, ArmyFullPpd, CorpsFullPpd) * (1 - FrontCounters.CounterOpacity(ppd)));

        public static double BracketOpacity(double ppd) => double.IsNaN(ppd) ? 0 : Stepped(FrontCounters.CounterOpacity(ppd) * (1 - Ramp(ppd, BracketsFullPpd, BracketsGonePpd)));

        // --- Words: the tooltip and the card -------------------------------------------------------------------------------------------

        // The enemy formations next to a counter's divisions (by the visible `all`), named as `viewer` knows them; "nobody" on no line.
        private static string AnonymousPart(CounterUnit u) =>
            u.BlindPart == 0 ? null : "?" + u.BlindPart.ToString(CultureInfo.InvariantCulture);

        public List<string> Facing(CorpsCounter c, IReadOnlyList<CounterUnit> all, string viewer)
        {
            var near = new HashSet<int>();
            foreach (CounterUnit u in c.Units)
                if (_fronts.Map.Cell(u.Division.CellId) is LandCell cell)
                {
                    near.Add(cell.Index);
                    foreach (int x in _fronts.Next[cell.Index])
                    {
                        near.Add(x);
                        foreach (int y in _fronts.Next[x])
                            near.Add(y);
                    }
                }
            var names = new List<string>();
            int unnamed = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (CounterUnit u in all ?? new List<CounterUnit>())
            {
                if (u.Ours == c.Ours || _fronts.Map.Cell(u.CellId) is not LandCell cell || !near.Contains(cell.Index))
                    continue;
                string corps = CorpsIdOf(u.Division) ?? AnonymousPart(u);
                if (corps == null || !seen.Add(corps))
                    continue;
                if (KnownTo(viewer, corps, u.Division.SideId) && Definition(corps) is CorpsDefinition k)
                    names.Add(k.name);
                else
                    unnamed++;
            }
            names.Sort(StringComparer.Ordinal);
            if (unnamed > 0)
                // Anonymous parts carry no stable parent on a shared map.
                names.Add(_state.Command?.HumanOnly == true ? "unidentified opposition" :
                    unnamed == 1 ? "an unidentified formation" : $"{unnamed} unidentified formations");
            return names;
        }

        // The line cells a counter's divisions hold (their sectors this hour, else their own cell where it is a contact cell), in order.
        public List<int> FrontCells(CorpsCounter c)
        {
            var cells = new SortedSet<int>();
            foreach (CounterUnit u in c.Units)
            {
                if (Display != null && c.Ours && Display.Sectors.TryGetValue(u.Division.Id, out var held))
                {
                    foreach (int i in held) cells.Add(i);
                }
                else if (!DisplayOnly && _fronts.Battle?.SectorOf(u.Division) is FrontSectors.Sector sector)
                    foreach (int i in sector.Cells)
                        cells.Add(i);
                else if (_fronts.Map.Cell(u.Division.CellId) is LandCell cell && _fronts.Contact[cell.Index])
                    cells.Add(cell.Index);
            }
            return cells.ToList();
        }

        private static string Signed(int? change) => change == null ? "" : change.Value == 0 ? " (no change in 24 h)" : $" ({(change.Value > 0 ? "+" : "")}{change.Value} in 24 h)";

        private static string ShortType(string type) => type switch
        {
            "armour" => "tank",
            "mechanised" => "mechanised",
            "marines" => "marine",
            "airborne" => "airborne",
            _ => "infantry",
        };

        // (Hovering a corps counter shows a tooltip in the game's style: name, divisions, holds N cells of front, M in reserve,
        // strength/organisation/supply with their 24 h change, its divisions with their posture, what it faces.) Its head and lines; the enemy's
        // as the fog allows (a size band, how we know it, its name once identified).
        public (string Head, string Body) Tip(CorpsCounter c, IReadOnlyList<CounterUnit> all, string viewer)
        {
            CorpsTipView tip = TipView(c, all, viewer);
            var lines = new List<string> { tip.Summary };
            foreach (var (label, value, change) in tip.Meters)
                lines.Add($"{label} {value:0} %{Signed(change)}");
            foreach (var (name, posture, note) in tip.Rows)
                lines.Add(posture != null ? $"{name}: {PostureWord(posture.Value)}{note}" : name + note);
            lines.AddRange(tip.Notes);
            return ($"{tip.Head} · {tip.Tag}", string.Join("\n", lines));
        }

        // ((Meter rows and posture chips.) The tooltip as parts the map lays out in the
        // game's tooltip style (UI/Map/FrontLayer: a meter row for each figure with its 24 h change, a chip for each division's posture): its
        // head and tag, its summary line, its figures (ours, or the fog off), its rows (divisions; an army-level counter's corps), its notes.
        public CorpsTipView TipView(CorpsCounter c, IReadOnlyList<CounterUnit> all, string viewer)
        {
            _fronts.Battle?.Prepare(theatres: false);
            var tip = new CorpsTipView();
            if (!c.Exact)
            {
                tip.Head = c.Name ?? "Unidentified formation";
                tip.Tag = $"{c.Mark} · ENEMY";
                string mostly = c.Units.GroupBy(u => u.Division.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).First().Key;
                tip.Summary = (c.Size < 0.75 ? "Brigade-sized (estimate)" : $"About {c.Count} divisions (estimate)") + $" · mostly {ShortType(mostly)}";
                tip.Notes.Add(c.Spotted ? "Known by: our reconnaissance, behind the line" : "Known by: contact with our line");
                // (The formations in it we have named, never how many we haven't.)
                List<string> known = c.Corps.Where(k => KnownTo(viewer, k.id, k.side)).Select(k => k.name).ToList();
                if (known.Count > 0 && (c.Army || c.Corps.Count > 1))
                    tip.Notes.Add($"Identified in it: {string.Join(", ", known)}");
                if (c.CutOff)
                    tip.Notes.Add($"Cut off {c.CutOffHours} h");
                // ((Land unit plates) A single blind corps part (the plates' "e:?@...") is one formation: "several" only
                // for the blind army and merges.)
                bool single = c.Key != null && c.Key.StartsWith("e:?@", StringComparison.Ordinal);
                tip.Notes.Add(c.Blind && !single ? "Several formations near each other, not identified: the counter shows their size band only."
                    : c.Name != null ? "Its name came from contact or reconnaissance reports." : "Not identified yet: the counter shows a size band only.");
                return tip;
            }
            CorpsDefinition first = c.Corps.FirstOrDefault();
            tip.Head = c.Name ?? "Divisions";
            tip.Tag = c.Army || c.Merged ? $"{c.Mark} · {c.Corps.Count} formations" : first != null ? $"{c.Mark}{(first.parent != null ? " · " + first.parent : "")}" : c.Mark;
            if (!c.Ours)
                tip.Tag += " · ENEMY (FOG OFF)";
            List<CorpsPosture> postures = c.Units.Select(u => PostureOf(u.Division)).ToList();
            int reserve = postures.Count(p => p == CorpsPosture.Reserve);
            int cells;
            if (!c.Ours && Display != null)
            {
                var held = new HashSet<int>();
                foreach (var u in c.Units)
                    if (Display.OpposingCoverage.TryGetValue(u.Division.Id, out var tokens)) held.UnionWith(tokens);
                cells = held.Count;
            }
            else cells = FrontCells(c).Count;
            string standing = c.CutOff ? $"cut off {c.CutOffHours} h, no supply reaches it"
                : cells > 0 ? $"holds {cells} cell{(cells == 1 ? "" : "s")} of front{(reserve > 0 ? $", {reserve} in reserve" : "")}" : "in reserve, not on the line";
            tip.Summary = $"{c.Divisions} division{(c.Divisions == 1 ? "" : "s")} · {standing}";
            string corps = c.Army || c.Merged ? null : c.CorpsId;
            int[] changes = null;
            if (!c.Ours && Display != null && corps != null) Display.OpposingTrends.TryGetValue(corps, out changes);
            tip.Meters.Add(("Strength", c.Strength, changes?[0] ?? Change(corps, h => h.Strength)));
            tip.Meters.Add(("Organisation", c.Organisation, changes?[1] ?? Change(corps, h => h.Organisation)));
            tip.Meters.Add(("Supply", c.Supply, changes?[2] ?? Change(corps, h => h.Supply)));
            if (c.Army || c.Merged)
                foreach (CorpsDefinition k in c.Corps.Take(8))
                {
                    int n = c.Units.Count(u => CorpsIdOf(u.Division) == k.id);
                    tip.Rows.Add(($"{k.name} · {n} div", null, ""));
                }
            else
                for (int i = 0; i < c.Units.Count && i < 8; i++)
                {
                    DivisionState d = c.Units[i].Division;
                    tip.Rows.Add((d.Name, postures[i], IsAttached(d) ? " (attached)" : ""));
                }
            int more = (c.Army || c.Merged ? c.Corps.Count : c.Units.Count) - 8;
            if (more > 0)
                tip.Notes.Add($"and {more} more");
            List<string> facing = Facing(c, all, viewer);
            if (facing.Count > 0)
                tip.Notes.Add($"Facing {string.Join(", ", facing)}");
            if (c.Ours && first != null)
                tip.Notes.Add(c.Army || c.Merged ? $"Click: the {first.name} card" : "Click: the corps card");
            return tip;
        }

        // (Rework I1c) Our corps' card on a front: the header, the four figures, the lead, the 72 h trend, the divisions, its cells of
        // front, the front's last 24 h. Null when it has none of our divisions there now. `all`: the visible units (what it faces).
        public CorpsCardView Card(string corpsId, string frontId, string viewer, IReadOnlyList<CounterUnit> all)
        {
            if (!On || corpsId == null)
                return null;
            _fronts.Battle?.Prepare(theatres: false);
            var units = new List<CounterUnit>();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId == viewer && CorpsIdOf(d) == corpsId && _fronts.Map.Cell(d.CellId) is LandCell cell && (frontId == null || _fronts.FrontOf(cell) == frontId))
                    units.Add(new CounterUnit { Division = d, Ours = true, Known = CounterKnowledge.Exact, At = cell.Centre, CellId = cell.Id });
            if (units.Count == 0)
                return null;
            CorpsCounter c = Make(units, true, corpsId, frontId ?? _fronts.FrontOf(_fronts.Map.Cell(units[0].CellId)), viewer);
            CorpsDefinition k = Definition(corpsId);
            var card = new CorpsCardView
            {
                CorpsId = corpsId, FrontId = c.FrontId, Name = c.Name, Ours = true, Type = c.Type, Mark = c.Mark, At = c.At,
                Divisions = c.Divisions, Strength = c.Strength, Organisation = c.Organisation, Supply = c.Supply, CutOff = c.CutOff, CutOffHours = c.CutOffHours,
                Strength24 = Change(corpsId, h => h.Strength), Organisation24 = Change(corpsId, h => h.Organisation), Supply24 = Change(corpsId, h => h.Supply),
            };
            string front = _fronts.FrontName(c.FrontId);
            card.Line = string.Join(" · ", new[] { c.Mark, k?.parent, k?.nation?.Replace('_', ' '), front }.Where(s => !string.IsNullOrEmpty(s)));
            foreach (CounterUnit u in units.OrderBy(u => PostureOf(u.Division) == CorpsPosture.Reserve ? 1 : 0).ThenBy(u => u.Division.Name, StringComparer.Ordinal))
            {
                DivisionState d = u.Division;
                var (strength, organisation, supply) = Figures(d, _fronts.Map.Cell(d.CellId));
                CorpsPosture posture = PostureOf(d);
                card.Rows.Add(new CorpsCardRow
                {
                    DivisionId = d.Id, Name = d.Name, Type = d.Type, Brigade = d.Brigade, Attached = IsAttached(d), Posture = posture,
                    Strength = strength, Organisation = organisation, Supply = supply,
                    Detail = $"{(d.Brigade ? "X" : "XX")} · {d.Type}{(IsAttached(d) ? " · attached" : "")}",
                });
                if (posture == CorpsPosture.Reserve)
                    card.InReserve++;
            }
            card.OnLine = card.Divisions - card.InReserve;
            card.Cells.AddRange(FrontCells(c));
            card.FrontCells = card.Cells.Count;
            List<string> facing = Facing(c, all, viewer);
            card.Facing = facing.Count > 0 ? string.Join(", ", facing) : "nobody";
            card.Lead = card.CutOff ? $"Cut off {card.CutOffHours} h: no supply gets in, its organisation falls each hour. Facing {card.Facing}."
                : card.FrontCells > 0 ? $"Holds {card.FrontCells} cell{(card.FrontCells == 1 ? "" : "s")} of front{(card.InReserve > 0 ? $", {card.InReserve} in reserve" : "")} on {front}. Facing {card.Facing}."
                : $"In reserve on {front}, not on the line.";
            if (Kept.History.TryGetValue(corpsId, out CorpsHistory history))
            {
                card.StrengthTrend.AddRange(history.Strength);
                card.OrganisationTrend.AddRange(history.Organisation);
            }
            card.Recent.AddRange(FrontReadout.Recent(_state, c.FrontId, viewer, 3));
            return card;
        }

        // --- The top bar's FRONTS box (attacks, pockets; opens the Fronts panel) ------------------------------------------

        // `viewer`'s pockets (groups of its cells cut off holding its divisions once supplied), the fronts the enemy attacks its ground on, its own
        // attacks; the box's figure, the line under it, its tip, and whether it is an alert (a pocket).
        public (string Value, string Sub, string Tip, bool Alert) TopBarBox(string viewer)
        {
            if (!On)
                return ("-", "no land war", "Fronts: this campaign has no land war.", false);
            if (Display?.Summary is Multiplayer.SharedFronts.Header shown && viewer == _state.PlayerSideId)
                return (shown.Value, shown.Sub, shown.Tip, shown.Alert);
            int me = _fronts.SideIndex(viewer);
            var pockets = new HashSet<int>();
            var attacked = new HashSet<string>(StringComparer.Ordinal);
            var attacking = new HashSet<string>(StringComparer.Ordinal);
            int cut = 0;
            foreach (DivisionState d in _state.Fronts.Divisions)
            {
                if (_fronts.Map.Cell(d.CellId) is not LandCell cell)
                    continue;
                if (d.SideId == viewer)
                {
                    if (InPocket(d))
                    {
                        pockets.Add(_fronts.Comp[cell.Index]);
                        cut++;
                    }
                    if (_fronts.Map.Cell(d.Attacking) is LandCell ours && _fronts.Owner[ours.Index] != me)
                        attacking.Add(_fronts.FrontOf(ours));
                }
                else if (_fronts.Map.Cell(d.Attacking) is LandCell target && _fronts.Owner[target.Index] == me)
                    attacked.Add(_fronts.FrontOf(target));
            }
            string Names(IEnumerable<string> fronts) => string.Join(", ", fronts.Select(f => _fronts.FrontName(f)).OrderBy(n => n, StringComparer.Ordinal));
            var tip = new List<string>();
            if (pockets.Count > 0)
                tip.Add($"{cut} of our division{(cut == 1 ? "" : "s")} cut off in {pockets.Count} pocket{(pockets.Count == 1 ? "" : "s")}: no supply gets in, they surrender in about three days unless they break out.");
            if (attacked.Count > 0)
                tip.Add($"The enemy attacks our line on {Names(attacked)}.");
            if (attacking.Count > 0)
                tip.Add($"We attack on {Names(attacking)}.");
            int fighting = _fronts.ContactCount > 0 ? _fronts.ContactCells().Select(i => _fronts.KeyOf[i]).Distinct().Count() : 0;
            if (tip.Count == 0)
                tip.Add(fighting > 0 ? $"{fighting} front{(fighting == 1 ? "" : "s")} in contact, no attack this hour." : "No fighting on land.");
            tip.Add("Click: the Fronts panel.");
            string text = "Fronts: " + string.Join(" ", tip);
            if (pockets.Count > 0)
                return (pockets.Count == 1 ? "1 pocket" : $"{pockets.Count} pockets", "cut off", text, true);
            if (attacked.Count > 0)
                return (attacked.Count == 1 ? "1 attack" : $"{attacked.Count} attacks", "on our line", text, false);
            if (attacking.Count > 0)
                return (attacking.Count == 1 ? "1 attack" : $"{attacking.Count} attacks", "ours", text, false);
            return fighting > 0 ? (fighting == 1 ? "1 front" : $"{fighting} fronts", "holding", text, false) : ("quiet", "no fighting", text, false);
        }
    }
}
