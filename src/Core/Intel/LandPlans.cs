using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Front AI FA7, arrow style B) What the map's "Land plans" draws, for a viewing side, apart from the drawing (UI/Map/LandPlanLayer):
    // - OURS: every front of the viewer's as it is now: the relief of a pocket (LandBattle.ReliefFor's), else its pincer (two arrows closing on the neck), else its objective, as
    //   the front itself fights them. Always accurate, whatever the fog, in the player's colour; read live from the state.
    // - THE ENEMY'S: ONLY what SideReports.LandPlans (LandPlanMark, written by Intel/IntelReports.LandPlans) holds: the report's arrows, grade, words and age. NOTHING OF THE REAL PLAN IS READ
    //   HERE: an enemy plan with no report draws nothing, a changed one moves nothing. Gone LandPlanHours after its last report, fading evenly in whole hours; a low grade (band 3+: D4-F6, as
    //   the reports' UNVERIFIED) doubtful.
    // Costs a walk of the cells of each of our fronts with a plan, when a report or plan changes or the hour turns (the layer asks only then).
    internal sealed class LandPlanArrow
    {
        internal sealed class Arm
        {
            public GeoPoint From, To;
            // (Its line on the map, the side it bends to; Shaft: its points, worked out once, what the mouse is measured against.)
            public double Bend;
            public List<GeoPoint> Shaft;
        }

        public bool Ours, Doubtful, Unconfirmed;
        public LandPlanKind Kind;
        public readonly List<Arm> Arms = new List<Arm>();
        public GeoPoint Target, LabelAt;
        // (Its grade and age, or our word, centred under LabelAt, clear of the arms (a pincer's; an arrow going east or west); else beside it. Key: the enemy's, its LandPlanMark's.)
        public bool ChipBelow;
        public string Key;
        // (Ours: "OBJECTIVE", "PINCERS", "RELIEF". The enemy's: the grade's text and its colour band (IntelBoard.GradeBand), the report behind it, its age in whole hours and step.)
        public string Label, Grade;
        public int GradeBand, ReportId, AgeHours;
        public AgeStep Step;
        public double Opacity = 1;
        // The tooltip: its title, age, key-value lines, the report's words (the enemy's), a foot note.
        public string Title, AgeText, Words, Foot;
        public readonly List<(string Key, string Value)> Facts = new List<(string, string)>();
    }

    internal static class LandPlans
    {
        // (The curve of a shaft: its bulge as a share of its length; the points it is cut into; a plan's arrow is as far from a mouse as its nearest point.)
        public const double BendShare = 0.11;
        public const int ShaftPoints = 14;
        // (Key cities this far off still name a cell (km), as FrontOutcomes.PlaceName's.)
        public const double NearCityKm = 300;
        // (The head and the tick, in design pixels, at any zoom: a chevron's wing, a doubtful one's; the second chevron's place behind the tip and its share of the first; its angle off the shaft (radians); the tick's
        // half; no longer than this share of the arrow.)
        public const double WingPx = 19, DoubtfulWingPx = 14, SecondBackPx = 11, SecondShare = 0.72, WingRadians = 0.5, TickPx = 8, HeadMostShare = 0.4;

        // --- The arrows ------------------------------------------------------------------------------------------------------------------

        // The arrows for `viewer`; none with the toggle off (`shown`). See the class comment.
        public static List<LandPlanArrow> Arrows(CampaignState state, LandFronts fronts, string viewer, bool shown = true)
        {
            var arrows = new List<LandPlanArrow>();
            if (!shown || viewer == null)
                return arrows;
            if (fronts?.On == true)
                Own(state, fronts, viewer, arrows);
            Reported(state, viewer, arrows);
            return arrows;
        }

        internal static List<LandPlanArrow> Display(CampaignSim sim, bool shown)
        {
            if (sim.GuestFronts == null) return Arrows(sim.State, sim.Fronts, sim.State.PlayerSideId, shown);
            var arrows = new List<LandPlanArrow>();
            if (!shown) return arrows;
            foreach (var plan in sim.GuestFronts.Plans)
            {
                var arrow = Ours(plan.Kind, plan.Arms, plan.Target, plan.Label, plan.Title);
                if (plan.Front != null) arrow.Facts.Add(("Front", plan.Front));
                arrows.Add(arrow);
            }
            Reported(sim.State, sim.State.PlayerSideId, arrows);
            return arrows;
        }

        internal static void Own(CampaignState state, LandFronts fronts, string side, List<LandPlanArrow> arrows)
        {
            byte me = (byte)fronts.SideIndex(side);
            var relieving = new HashSet<string>(StringComparer.Ordinal);
            if (fronts.Battle != null)
                foreach (LandBattle.Theatre t in fronts.Battle.Theatres)
                {
                    // (As the plans (LandBattle.Plan): a holding front relieves nobody; read only, a country's front not made here.)
                    FrontSideState standing = state.Fronts.Front(t.Key.Id)?.Sides.TryGetValue(side, out FrontSideState s) == true ? s : null;
                    if (standing?.Holding != true && fronts.Battle.ReliefDrawn(t, side) is var relief && relief.HasValue)
                    {
                        relieving.Add(t.Key.Id);
                        arrows.Add(OwnRelief(state, fronts, t.Key, relief.Value.Home, relief.Value.Door));
                    }
                }
            foreach (LandFrontState front in state.Fronts.Fronts)
            {
                if (relieving.Contains(front.Id) || !front.Sides.TryGetValue(side, out FrontSideState standing) || fronts.Key(front.Id) is not LandFronts.FrontKey key)
                    continue;
                if (standing.Pincer != null)
                {
                    if (PincerArms(fronts, standing.Pincer, me, out LandCell neck) is List<LandPlanArm> arms)
                    {
                        string place = PlaceOf(state, fronts, neck);
                        LandPlanArrow arrow = Ours(LandPlanKind.Pincer, arms, neck.Centre, "PINCERS", $"Our pincers: {place}");
                        arrow.Facts.Add(("Front", $"{key.Name}, two arms closing on {place}"));
                        arrows.Add(arrow);
                    }
                }
                else if (fronts.Map.Cell(standing.Objective) is LandCell target && fronts.Owner[target.Index] != me)
                    if (ObjectiveArms(fronts, LineCells(fronts, key, me, notCut: true), target) is List<LandPlanArm> arms)
                    {
                        string place = PlaceOf(state, fronts, target);
                        LandPlanArrow arrow = Ours(LandPlanKind.Objective, arms, target.Centre, "OBJECTIVE", $"Our offensive: {place}");
                        arrow.Facts.Add(("Front", $"{key.Name}, from the line near {PlaceAt(state, fronts, arms[0].From)} to {place}"));
                        arrows.Add(arrow);
                    }
            }
        }

        private static LandPlanArrow OwnRelief(CampaignState state, LandFronts fronts, LandFronts.FrontKey key, LandCell home, LandCell door)
        {
            var arms = new List<LandPlanArm> { new LandPlanArm { From = home.Centre, To = door.Centre } };
            LandPlanArrow arrow = Ours(LandPlanKind.Relief, arms, door.Centre, "RELIEF", $"Our relief: {PlaceOf(state, fronts, door)} pocket");
            arrow.Facts.Add(("Front", $"{key.Name}, pushing to the pocket's way out, {GeoPoint.DistanceNm(home.Centre, door.Centre) * 1.852:0} km through the enemy's line"));
            return arrow;
        }

        private static LandPlanArrow Ours(LandPlanKind kind, List<LandPlanArm> arms, GeoPoint target, string label, string title)
        {
            var arrow = new LandPlanArrow { Ours = true, Kind = kind, Target = target, Label = label, Title = title, Foot = "Our own front's plan. Always shown, always as ordered." };
            AddArms(arrow, arms);
            return arrow;
        }

        private static void AddArms(LandPlanArrow arrow, List<LandPlanArm> arms)
        {
            for (int i = 0; i < arms.Count; i++)
            {
                // (A pincer's two arms bend away from each other, a lone arrow as a staff's would.)
                double bend = i == 0 ? BendShare : -BendShare;
                arrow.Arms.Add(new LandPlanArrow.Arm { From = arms[i].From, To = arms[i].To, Bend = bend, Shaft = Shaft(arms[i].From, arms[i].To, bend) });
            }
            List<GeoPoint> first = arrow.Arms[0].Shaft;
            // (A pincer's at its neck; going east or west, under it, north or south, beside it: clear of the arms either way.)
            arrow.LabelAt = arrow.Kind == LandPlanKind.Pincer ? arms[0].To : first[first.Count * 3 / 5];
            arrow.ChipBelow = Math.Abs(GeoPoint.Lon180(arms[0].To.Lon - arms[0].From.Lon)) > Math.Abs(arms[0].To.Lat - arms[0].From.Lat);
        }

        // Only the marks: the class comment's rule.
        private static void Reported(CampaignState state, string viewer, List<LandPlanArrow> arrows)
        {
            if (state.IntelReports == null || !state.IntelReports.Sides.TryGetValue(viewer, out SideReports book))
                return;
            foreach (LandPlanMark mark in book.LandPlans)
            {
                double age = (state.Now - mark.Confirmed).TotalHours;
                if (age >= IntelReports.LandPlanHours || age < 0)
                    continue;
                int hours = (int)Math.Floor(age);
                bool doubtful = mark.Band >= 3;
                var arrow = new LandPlanArrow
                {
                    Key = mark.Key, Kind = mark.Kind, Target = mark.Target, Grade = mark.Grade, GradeBand = IntelBoard.GradeBand(mark.Reliability, mark.Credibility), ReportId = mark.ReportId, AgeHours = hours,
                    Step = StepOf(hours), Opacity = Math.Max(0, 1 - hours / IntelReports.LandPlanHours), Doubtful = doubtful, Unconfirmed = doubtful,
                    Title = (mark.Kind == LandPlanKind.Pincer ? $"Enemy pincers at {mark.Place}" : $"Enemy offensive toward {mark.Place}") + (doubtful ? "?" : ""),
                    AgeText = $"{hours} h", Words = mark.Text,
                };
                AddArms(arrow, mark.Arms);
                arrow.Facts.Add(("Believed", mark.Kind == LandPlanKind.Pincer ? $"Two arms closing on {mark.Place}, the neck of a salient of ours" : $"A drive for {mark.Place}, from the line near {mark.Origin}"));
                arrow.Facts.Add(("Source", SourceWords(mark.Source)));
                arrow.Facts.Add(("Grade", $"{mark.Grade}: {IntelBoard.ReliabilityWords[Math.Max(0, Math.Min(5, mark.Reliability))].ToLowerInvariant()}, {IntelBoard.CredibilityWords[Math.Max(0, Math.Min(5, mark.Credibility - 1))].ToLowerInvariant()}"));
                arrow.Facts.Add(("Last confirmed", mark.Confirmed > mark.First ? $"{TimeText.At(mark.Confirmed)} · first reported {TimeText.At(mark.First)}" : $"never · first reported {TimeText.At(mark.First)}"));
                string by = TimeText.At(mark.Confirmed.AddHours(IntelReports.LandPlanHours));
                arrow.Foot = doubtful ? $"A report this low is often wrong, or a deception. Fades out by {by} unless confirmed. Click: the report."
                    : $"Fades out by {by} unless a new report confirms it. Click: the report.";
                arrows.Add(arrow);
            }
        }

        private static string SourceWords(string source) => source == "SIGINT" ? "Signals intercept" : source == "HUMINT" ? "Agent report" : source;

        // (The age colours: fresh for 12 hours, stale to 36, old to the end.)
        public static AgeStep StepOf(int hours) => hours < 12 ? AgeStep.Fresh : hours < 36 ? AgeStep.Stale : AgeStep.Old;

        // --- The reports' words about an arrow (IntelBoard) --------------------------------------------------------------------------------------

        public static LandPlanMark MarkOf(CampaignState state, IntelReport report) =>
            report.PlotKey == null ? null : state.IntelReports.Of(report.SideId).LandPlans.Find(m => m.Key == report.PlotKey && (state.Now - m.Confirmed).TotalHours < IntelReports.LandPlanHours);

        // A land offensive's row: "arrow · 3 h", "2 arrows · 26 h", "arrow gone".
        public static string RowLabel(CampaignState state, IntelReport report)
        {
            string arrows = report.LandPlan == LandPlanKind.Pincer ? "2 arrows" : "arrow";
            return MarkOf(state, report) is LandPlanMark mark ? $"{arrows} · {(int)Math.Floor((state.Now - mark.Confirmed).TotalHours)} h" : $"{arrows} gone";
        }

        public static double RowOpacity(CampaignState state, IntelReport report) =>
            MarkOf(state, report) is LandPlanMark mark ? Math.Max(0, 1 - Math.Floor((state.Now - mark.Confirmed).TotalHours) / IntelReports.LandPlanHours) : 0;

        // ("KPA pincer attack, Jinbu salient".)
        public static string Subject(LandPlanKind kind, string place, bool doubtful) =>
            (kind == LandPlanKind.Pincer ? $"Enemy pincer attack, {place}" : doubtful ? $"Possible enemy offensive, {place} area" : $"Enemy offensive preparations, {place} axis").ToUpperInvariant();

        // The message's plot paragraph.
        public static string Plotted(LandPlanKind kind, string place, bool doubtful) =>
            kind == LandPlanKind.Pincer ? $"Plotted on the front map as two arrows, closing on {place}. Fades out in {IntelReports.LandPlanHours:0} hours unless confirmed."
                : doubtful ? $"Plotted on the front map as a dashed arrow to {place}. Fades out in {IntelReports.LandPlanHours:0} hours unless confirmed."
                : $"Plotted on the front map as an arrow, from the line to {place}. Fades out in {IntelReports.LandPlanHours:0} hours unless confirmed.";

        // "On the map: ...": the panel under the message.
        public static string OnTheMap(LandPlanKind kind, string place, string grade, bool doubtful) =>
            kind == LandPlanKind.Pincer ? $"On the map: 2 arrows on the neck at {place}, graded {grade}"
                : doubtful ? $"On the map: dashed arrow to {place}, graded {grade}" : $"On the map: arrow to {place}, graded {grade}";

        public static string OnTheMapNote(LandPlanKind kind, DateTime at, bool doubtful)
        {
            string by = TimeText.At(at.AddHours(IntelReports.LandPlanHours));
            return kind == LandPlanKind.Pincer ? $"two arms closing, in the hostile colour, faded with age, gone by {by} unless a new report confirms it"
                : doubtful ? $"dashed fine, as a doubtful report; often wrong, or a deception; fading out by {by} unless a new report confirms it"
                : $"from the line to the objective, in the hostile colour, fading out by {by} unless a new report confirms it";
        }

        // --- Where the arrows go --------------------------------------------------------------------------------------------------------------

        // (Cost: a look at a front's cells.) Its side's cells on the line there. `notCut` (the map's own arrows): those not cut off as last worked out, if any is. Only what the land war's last hour left is
        // read (no LandFronts.CutOff: that starts the hour's supply sums, which reach the lanes' saved records: a view must write nothing; right after a load, before the first land hour, nothing is known cut off).
        public static List<int> LineCells(LandFronts fronts, LandFronts.FrontKey key, byte me, bool notCut = false)
        {
            var open = new List<int>();
            var cut = new List<int>();
            bool KnownCut(int i) => fronts.Comp != null && fronts.Comp[i] >= 0 && fronts.Comp[i] < fronts.Groups.Count && fronts.Groups[fronts.Comp[i]].CutOff;
            foreach (int i in key.Cells)
                if (fronts.Owner[i] == me && fronts.Contact[i])
                    (notCut && KnownCut(i) ? cut : open).Add(i);
            return open.Count > 0 ? open : cut;
        }

        // The cell of a line nearest `to`, -1 with none within `reachNm`.
        public static int NearestLine(LandFronts fronts, List<int> line, GeoPoint to, double reachNm)
        {
            int best = -1;
            double nearest = reachNm;
            foreach (int i in line)
            {
                double nm = GeoPoint.DistanceNm(fronts.Map.Cells[i].Centre, to);
                if (nm < nearest || best < 0 && nm <= nearest)
                    (best, nearest) = (i, nm);
            }
            return best;
        }

        // An offensive at `target`: from the line's nearest cell, within `reachNm`; null with no line.
        public static List<LandPlanArm> ObjectiveArms(LandFronts fronts, List<int> line, LandCell target, double reachNm = double.MaxValue)
        {
            int from = NearestLine(fronts, line, target.Centre, reachNm);
            return from < 0 ? null : new List<LandPlanArm> { new LandPlanArm { From = fronts.Map.Cells[from].Centre, To = target.Centre } };
        }

        // A pincer on its corridor (arm to arm): each arm from the ground it stands on now at its end of what's left to take, to the middle of that (the neck). Null: nothing left, or no second start.
        public static List<LandPlanArm> PincerArms(LandFronts fronts, IList<string> corridor, byte me, out LandCell neck)
        {
            neck = null;
            var cells = new List<LandCell>(corridor.Count);
            foreach (string id in corridor)
                if (fronts.Map.Cell(id) is LandCell cell)
                    cells.Add(cell);
            int first = cells.FindIndex(c => fronts.Owner[c.Index] != me), last = cells.FindLastIndex(c => fronts.Owner[c.Index] != me);
            if (first < 0)
                return null;
            LandCell Flank(LandCell end, LandCell away)
            {
                LandCell best = null;
                double farthest = -1;
                foreach (int n in fronts.Next[end.Index])
                    if (fronts.Owner[n] == me && GeoPoint.DistanceNm(fronts.Map.Cells[n].Centre, away.Centre) > farthest + 1e-9)
                    {
                        best = fronts.Map.Cells[n];
                        farthest = GeoPoint.DistanceNm(best.Centre, away.Centre);
                    }
                return best;
            }
            LandCell a = first > 0 ? cells[first - 1] : Flank(cells[0], cells[last]);
            if (a == null)
                return null;
            LandCell b = last < cells.Count - 1 ? cells[last + 1] : Flank(cells[last], a);
            if (b == null || b == a)
                return null;
            neck = cells[(first + last) / 2];
            return new List<LandPlanArm> { new LandPlanArm { From = a.Centre, To = neck.Centre }, new LandPlanArm { From = b.Centre, To = neck.Centre } };
        }

        // The angle between two arms where they meet (degrees): 180 head-on.
        public static double AngleBetween(List<LandPlanArm> arms) =>
            Math.Abs(GeoPoint.Lon180(GeoPoint.BearingDeg(arms[0].To, arms[0].From) - GeoPoint.BearingDeg(arms[1].To, arms[1].From)));

        // (A wrong report's neck) The fewest of the enemy's cells across from next to line cell `from` to next to line cell `to` of `me`'s, LandBattle.PincerMaxCorridor at most, their ids; null: none so short.
        public static List<string> AcrossNeck(LandFronts fronts, LandFronts.FrontKey key, byte me, int from, int to, bool ownGroundOnly = false)
        {
            bool May(int c) => fronts.Owner[c] != me && fronts.Owner[c] != LandFronts.None && fronts.KeyOf[c] == key.Index && (!ownGroundOnly || fronts.StartOwner[c] == me);
            var parent = new Dictionary<int, int>();
            var open = new Queue<(int Cell, int Cells)>();
            foreach (int n in fronts.Next[from])
                if (May(n) && !parent.ContainsKey(n))
                {
                    parent[n] = -1;
                    open.Enqueue((n, 1));
                }
            while (open.Count > 0)
            {
                var (cell, cells) = open.Dequeue();
                if (Array.IndexOf(fronts.Next[to], cell) >= 0)
                {
                    var path = new List<string>(cells);
                    for (int at = cell; at >= 0; at = parent[at])
                        path.Add(fronts.Map.Cells[at].Id);
                    path.Reverse();
                    return path;
                }
                if (cells < LandBattle.PincerMaxCorridor)
                    foreach (int n in fronts.Next[cell])
                        if (May(n) && !parent.ContainsKey(n))
                        {
                            parent[n] = cell;
                            open.Enqueue((n, cells + 1));
                        }
            }
            return null;
        }

        // --- Names -------------------------------------------------------------------------------------------------------------------------

        // A cell's name for an arrow: its key city, else its base, else the nearest key city within NearCityKm, else its front's.
        public static string PlaceOf(CampaignState state, LandFronts fronts, LandCell cell)
        {
            if (cell.Cities.Length > 0)
                return cell.Cities[0];
            if (cell.BaseIds.Length > 0 && state.Base(cell.BaseIds[0]) is BaseDefinition b)
                return b.name;
            string near = null;
            double nearest = NearCityKm / 1.852;
            foreach (KeyCityDefinition city in state.Definition.AllKeyCities())
            {
                double nm = GeoPoint.DistanceNm(new GeoPoint(city.lat, city.lon), cell.Centre);
                if (nm <= nearest)
                    (near, nearest) = (city.name, nm);
            }
            return near ?? fronts.FrontName(fronts.FrontOf(cell));
        }

        public static string PlaceAt(CampaignState state, LandFronts fronts, GeoPoint at) =>
            (fronts.Map.CellAt(at.Lat, at.Lon) ?? fronts.Map.NearestCell(at.Lat, at.Lon, 10)) is LandCell cell ? PlaceOf(state, fronts, cell) : "the line";

        // --- The drawing's sums, for the layer and its tests -----------------------------------------------------------------------------------

        // A shaft's points: along the straight way, off it (to the right of the way for a positive bend) by a parabola at most `bend` x its length.
        public static List<GeoPoint> Shaft(GeoPoint from, GeoPoint to, double bend, int points = ShaftPoints)
        {
            double length = GeoPoint.DistanceNm(from, to), bearing = GeoPoint.BearingDeg(from, to);
            var line = new List<GeoPoint>(points + 1);
            for (int i = 0; i <= points; i++)
            {
                double t = (double)i / points;
                line.Add(i == points ? to : GeoPoint.Offset(GeoPoint.Offset(from, bearing, length * t), bearing + 90, 4 * bend * t * (1 - t) * length));
            }
            return line;
        }

        // (Style B's head and tick) In design pixels at `ppd` (the map's pixels a degree, the same both ways on its equirectangular projection), so the shape is the same at every zoom and latitude; smaller only on an
        // arrow too short to carry them. First: the chevron at the tip; Second and Tick: a firm arrow's, null for a doubtful one's.
        internal sealed class HeadShape
        {
            public List<GeoPoint> First, Second, Tick;
        }

        private static GeoPoint OffPx(GeoPoint at, double radians, double px, double ppd) => new GeoPoint(at.Lat + Math.Sin(radians) * px / ppd, at.Lon + Math.Cos(radians) * px / ppd);

        private static double MapAngle(GeoPoint from, GeoPoint to) => Math.Atan2(to.Lat - from.Lat, GeoPoint.Lon180(to.Lon - from.Lon));

        public static HeadShape Head(List<GeoPoint> shaft, bool doubtful, double ppd)
        {
            GeoPoint start = shaft[0], tip = shaft[shaft.Count - 1], before = shaft[Math.Max(0, shaft.Count - 3)];
            double lengthPx = 0;
            for (int i = 1; i < shaft.Count; i++)
                lengthPx += Math.Sqrt(Math.Pow(GeoPoint.Lon180(shaft[i].Lon - shaft[i - 1].Lon), 2) + Math.Pow(shaft[i].Lat - shaft[i - 1].Lat, 2)) * ppd;
            double wing = doubtful ? DoubtfulWingPx : WingPx, scale = Math.Min(1, lengthPx * HeadMostShare / WingPx), back = MapAngle(before, tip) + Math.PI;
            List<GeoPoint> Chevron(GeoPoint at, double px) => new List<GeoPoint> { OffPx(at, back - WingRadians, px, ppd), at, OffPx(at, back + WingRadians, px, ppd) };
            var head = new HeadShape { First = Chevron(tip, wing * scale) };
            if (doubtful)
                return head;
            head.Second = Chevron(OffPx(tip, back, SecondBackPx * scale, ppd), wing * SecondShare * scale);
            double across = MapAngle(start, shaft[Math.Min(shaft.Count - 1, 2)]) + Math.PI / 2;
            head.Tick = new List<GeoPoint> { OffPx(start, across, TickPx * scale, ppd), OffPx(start, across + Math.PI, TickPx * scale, ppd) };
            return head;
        }

        // The arrow under a place (`p`) within `nearNm`, the nearest; null with none. (Only a mouse's moves ask: a few sums a shaft.)
        public static LandPlanArrow Under(IReadOnlyList<LandPlanArrow> arrows, GeoPoint p, double nearNm)
        {
            LandPlanArrow best = null;
            double nearest = nearNm;
            foreach (LandPlanArrow arrow in arrows)
                foreach (LandPlanArrow.Arm arm in arrow.Arms)
                    for (int i = 1; i < arm.Shaft.Count; i++)
                    {
                        double nm = OffSegmentNm(p, arm.Shaft[i - 1], arm.Shaft[i]);
                        if (nm <= nearest)
                            (best, nearest) = (arrow, nm);
                    }
            return best;
        }

        private static double OffSegmentNm(GeoPoint p, GeoPoint a, GeoPoint b)
        {
            double scale = Math.Cos(p.Lat * Math.PI / 180);
            double ax = GeoPoint.Lon180(a.Lon - p.Lon) * scale * 60, ay = (a.Lat - p.Lat) * 60, bx = GeoPoint.Lon180(b.Lon - p.Lon) * scale * 60, by = (b.Lat - p.Lat) * 60;
            double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
            double t = len <= 1e-12 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / len));
            double x = ax + t * dx, y = ay + t * dy;
            return Math.Sqrt(x * x + y * y);
        }
    }
}
