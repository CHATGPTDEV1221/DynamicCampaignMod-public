using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q1.8) What the ADMIRALTY window shows that is worked out from the state alone (pure,
    // tested), so its view model (UI/Strategy/AdmiraltyViewModel) only binds it: an order's kind tag, how far along it is as a bar (only where
    // the order counts something), whether an order held by hours can still be done in time, a tight deadline, the hours left; a commander's
    // short record, days in post and rank index (for the game's insignia); the chart framed round an order's area.
    internal static class AdmiraltyList
    {
        // An order's kind as its card's tag ("ESCORT", "BLOCKADE"); an operation's "OPERATION".
        public static string KindTag(OrderKind kind) => kind switch
        {
            OrderKind.Intercept => "INTERCEPT",
            OrderKind.CoverConvoy => "ESCORT",
            OrderKind.HuntSubmarine => "SUB HUNT",
            OrderKind.Interdict => "INTERDICT",
            OrderKind.Blockade => "BLOCKADE",
            OrderKind.CapturePort => "LANDING",
            OrderKind.DefendBase => "DEFENCE",
            OrderKind.Shadow => "SHADOW",
            OrderKind.Barrier => "BARRIER",
            OrderKind.ClearRoute => "ASW SWEEP",
            OrderKind.FleetAction => "FLEET ACTION",
            OrderKind.CoverLane => "LANE COVER",
            OrderKind.PrepareBeach => "BEACH",
            OrderKind.LandBeach => "LANDING",
            OrderKind.LandStrike => "STRIKE",
            OrderKind.AirSupport => "AIR SUPPORT",
            OrderKind.Rescue => "RESCUE",
            OrderKind.CableTap => "CABLE TAP",
            OrderKind.SealInsertion => "INSERTION",
            _ => "ORDER",
        };

        public const string OperationTag = "OPERATION";

        // ((Rework G1) A fleet action has one phase.)
        public static string PhaseCount(int count) => count == 1 ? "1 phase" : $"{count} phases";

        // An order counted in hours held (a blockade, a barrier, a route cleared, a base held, a lane covered; an older save's shadow).
        public static bool CountsHours(AdmiraltyOrder o) =>
            o.Kind == OrderKind.Blockade || o.Kind == OrderKind.Barrier || o.Kind == OrderKind.ClearRoute || o.Kind == OrderKind.Shadow || o.Kind == OrderKind.CoverLane || o.Kind == OrderKind.Rescue || o.Kind == OrderKind.CableTap
            || o.Kind == OrderKind.PrepareBeach || o.Kind == OrderKind.DefendBase && !o.SpecificTarget;

        // How far along an order is as a share (0..1) for its bar; -1 where it counts nothing a bar could show (a convoy to see in, a landing to
        // stop, a port not yet taken).
        public static double Fraction(AdmiraltyOrder o)
        {
            if (o == null)
                return -1;
            if (o.Kind == OrderKind.CapturePort || o.Kind == OrderKind.LandBeach)
                return o.Progress >= 1 ? 1 : -1;
            // ((Rework G7: a depot or port has nothing to add up, and there is no bar) An airfield's bar is its runway's hours.)
            if (o.Kind == OrderKind.CoverConvoy || o.Kind == OrderKind.DefendBase && o.SpecificTarget || o.Required <= 0
                || o.Kind == OrderKind.LandStrike && o.StrikeTarget != LandTargetKind.Airfield)
                return -1;
            return Math.Max(0, Math.Min(1, o.Progress / o.Required));
        }

        // Hours left to its deadline (never below 0).
        public static double HoursLeft(AdmiraltyOrder o, DateTime now) => Math.Max(0, (o.Deadline - now).TotalHours);

        // An order under way counted in hours that can't be done in time any more: more hours still to hold than are left.
        public static bool Behind(AdmiraltyOrder o, DateTime now) =>
            o != null && o.Status == OrderStatus.Active && CountsHours(o) && o.Required - o.Progress > HoursLeft(o, now) + 1e-6;

        // A deadline to watch: under TightHours left, or behind.
        public const double TightHours = 12;

        public static bool Tight(AdmiraltyOrder o, DateTime now) => o != null && o.Status == OrderStatus.Active && (HoursLeft(o, now) < TightHours || Behind(o, now));

        // "52 h" / "3 days" left, as the cards say it (whole hours under two days).
        public static string Left(double hours) =>
            hours >= 48 ? $"{Math.Floor(hours / 24).ToString("0", CultureInfo.InvariantCulture)} days" : $"{Math.Floor(Math.Max(0, hours)).ToString("0", CultureInfo.InvariantCulture)} h";

        // An offer's time to run once accepted: "2 days", "18 h".
        public static string Takes(double hours) =>
            hours >= 48 ? $"{(hours / 24).ToString("0", CultureInfo.InvariantCulture)} days" : $"{hours.ToString("0", CultureInfo.InvariantCulture)} h";

        // A commander's record in a row: "6 battles · 12,400 t sunk", "1 battle", "no battles yet".
        public static string ShortRecord(CommanderPerson p)
        {
            if (p == null)
                return "";
            string battles = p.Battles == 0 ? "no battles yet" : $"{p.Battles} battle{(p.Battles == 1 ? "" : "s")}";
            return p.TonnageSunk >= 1 ? $"{battles} · {p.TonnageSunk.ToString("#,0", CultureInfo.InvariantCulture)} t sunk" : battles;
        }

        // Whole days at their post since they took it (0 the first day); -1 when not at a post.
        public static int DaysInPost(CommanderPerson p, DateTime now) =>
            p == null || p.Status != CommanderStatus.Active ? -1 : Math.Max(0, (int)Math.Floor((now - p.Since).TotalDays));

        // A commander's rank as an index into the ranks' ladder (PlayerCommander.RankKey's: 0 Captain, 1 the one-star, 2 Rear Admiral, 3 Vice
        // Admiral), for the game's insignia (CareerRecord.InsigniaPath) or the drawn board's stars.
        public static int RankIndex(string rankKey) => rankKey switch
        {
            CommanderBook.Flag1 => 1,
            CommanderBook.RearAdmiral => 2,
            CommanderBook.ViceAdmiral => 3,
            _ => 0,
        };

        // ((Rework Q1.8) The chart of an order's area (view 2: "the selected offer's area on a chart"): its area, and the threat reported with
        // it, framed at ChartWidth x ChartHeight with room round them, at least LeastSpanDeg high, the longitudes shortened by the middle
        // latitude's cosine (coasts keep their shape), moved inside the campaign's bounds where it can be.
        public const int ChartWidth = 720, ChartHeight = 320;
        public const double LeastSpanDeg = 4, RoomFactor = 2.4;
        // The chart's mask kind for a pixel past the campaign's bounds (StartMap's Sea, Land, Coast below it).
        public const byte Beyond = 3;

        public static StartMap.Frame ChartFrame(GeoPoint area, double areaNm, GeoPoint threat, double threatNm, GeoBounds bounds, int width = ChartWidth, int height = ChartHeight)
        {
            double reach = Math.Max(60, areaNm);
            if (threatNm > 0)
                reach = Math.Max(reach, GeoPoint.DistanceNm(area, threat) + threatNm);
            double latSpan = Math.Max(LeastSpanDeg, 2 * reach * RoomFactor / 60);
            double cos = Math.Max(0.2, Math.Cos(area.Lat * Math.PI / 180));
            double lonSpan = latSpan * width / height / cos;
            var frame = new StartMap.Frame { LatMin = area.Lat - latSpan / 2, LatMax = area.Lat + latSpan / 2, LonMin = area.Lon - lonSpan / 2, LonMax = area.Lon + lonSpan / 2 };
            if (bounds != null)
            {
                (frame.LatMin, frame.LatMax) = Inside(frame.LatMin, frame.LatMax, bounds.latMin, bounds.latMax);
                (frame.LonMin, frame.LonMax) = Inside(frame.LonMin, frame.LonMax, bounds.lonMin, bounds.lonMax);
            }
            return frame;
        }

        // ((Rework G7, the planner: framed round what it shows with room) A chart framed round points (a land strike's targets and who can reach them), at least
        // LeastPlanSpanDeg high, the longitudes shortened by the middle latitude's cosine.)
        public const double LeastPlanSpanDeg = 5;

        public static StartMap.Frame ChartFrameRound(IReadOnlyCollection<GeoPoint> points, GeoBounds bounds, int width = ChartWidth, int height = ChartHeight)
        {
            double latMin = 90, latMax = -90, lonMin = 180, lonMax = -180;
            foreach (GeoPoint p in points)
            {
                latMin = Math.Min(latMin, p.Lat);
                latMax = Math.Max(latMax, p.Lat);
                lonMin = Math.Min(lonMin, p.Lon);
                lonMax = Math.Max(lonMax, p.Lon);
            }
            double cos = Math.Max(0.2, Math.Cos((latMin + latMax) / 2 * Math.PI / 180));
            double spanX = (lonMax - lonMin) * cos, spanY = latMax - latMin, pad = Math.Max(spanX, spanY) * 0.14 + 0.7;
            spanX += 2 * pad;
            spanY = Math.Max(spanY + 2 * pad, LeastPlanSpanDeg);
            double perDeg = Math.Min(width / spanX, height / spanY), latSpan = height / perDeg, lonSpan = width / perDeg / cos, latMid = (latMin + latMax) / 2, lonMid = (lonMin + lonMax) / 2;
            var frame = new StartMap.Frame { LatMin = latMid - latSpan / 2, LatMax = latMid + latSpan / 2, LonMin = lonMid - lonSpan / 2, LonMax = lonMid + lonSpan / 2 };
            if (bounds != null)
            {
                (frame.LatMin, frame.LatMax) = Inside(frame.LatMin, frame.LatMax, bounds.latMin, bounds.latMax);
                (frame.LonMin, frame.LonMax) = Inside(frame.LonMin, frame.LonMax, bounds.lonMin, bounds.lonMax);
            }
            return frame;
        }

        // ((Rework G7, the amphibious chart) Where the line from a point on the chart towards one off it leaves the chart: the striker's line comes in from the edge.)
        public static (double X, double Y) ChartEdge(double fromX, double fromY, double toX, double toY, int width = ChartWidth, int height = ChartHeight)
        {
            double share = 1;
            if (toX < 0)
                share = Math.Min(share, fromX / (fromX - toX));
            else if (toX > width)
                share = Math.Min(share, (width - fromX) / (toX - fromX));
            if (toY < 0)
                share = Math.Min(share, fromY / (fromY - toY));
            else if (toY > height)
                share = Math.Min(share, (height - fromY) / (toY - fromY));
            return (fromX + (toX - fromX) * share, fromY + (toY - fromY) * share);
        }

        // A span moved inside [low, high] when it is no wider (left as it is when wider: the part outside painted as beyond).
        private static (double, double) Inside(double from, double to, double low, double high)
        {
            if (to - from >= high - low)
                return (from, to);
            if (from < low)
                return (low, low + to - from);
            if (to > high)
                return (high - (to - from), high);
            return (from, to);
        }

        private static bool[] _land;
        private static byte[] _mask;

        // The chart's pixels (StartMap.Mask's Sea, Land, Coast), those past the campaign's bounds Beyond; in a buffer kept and painted again
        // for the next chart (the picture is made from it at once).
        public static byte[] ChartMask(StartMap.Frame frame, Func<double, double, int> elevation, GeoBounds bounds, int width = ChartWidth, int height = ChartHeight)
        {
            // (Into buffers kept for the chart's size: nothing made per selection.)
            if (_land == null || _land.Length != width * height)
            {
                _land = new bool[width * height];
                _mask = new byte[width * height];
            }
            byte[] mask = StartMap.Mask(frame, elevation, width, height, _land, _mask);
            if (bounds != null)
                MarkBeyond(mask, frame, bounds, width, height);
            return mask;
        }

        // ((Rework Q4.3) Those past the campaign's bounds Beyond.)
        public static void MarkBeyond(byte[] mask, StartMap.Frame frame, GeoBounds bounds, int width, int height)
        {
            for (int y = 0; y < height; y++)
            {
                double lat = frame.LatMax - (y + 0.5) / height * (frame.LatMax - frame.LatMin);
                for (int x = 0; x < width; x++)
                {
                    double lon = frame.LonMin + (x + 0.5) / width * (frame.LonMax - frame.LonMin);
                    if (lat < bounds.latMin || lat > bounds.latMax || lon < bounds.lonMin || lon > bounds.lonMax)
                        mask[y * width + x] = Beyond;
                }
            }
        }

        // An order with an area of its own (not the default point at 0, 0).
        public static bool HasArea(AdmiraltyOrder o) => o != null && (o.Area.Lat != 0 || o.Area.Lon != 0);

        // A string's hash for a view's signature, without making anything (string.GetHashCode is per process, which is all a signature needs).
        public static int Hash(string text) => text == null ? 0 : text.GetHashCode();

        // Kept for the view's pins: the chart's place of a point (pixels from its top left).
        public static (double X, double Y) Place(StartMap.Frame frame, double lat, double lon, int width = ChartWidth, int height = ChartHeight) =>
            StartMap.Place(frame, lat, lon, width, height);

        // Pixels a nautical mile at the chart's scale (its height over its latitudes).
        public static double PerNm(StartMap.Frame frame, int height = ChartHeight) => height / ((frame.LatMax - frame.LatMin) * 60);

        // ((Rework G10) The front line on a front target's chart, as path data: the hex edge between each two neighbouring cells held by different
        // sides, each once, those inside the chart. Null with none. Asked as a briefing's chart is drawn.
        public static string FrontLineOnChart(LandFronts war, StartMap.Frame frame, int width = ChartWidth, int height = ChartHeight)
        {
            var path = new StringBuilder();
            double half = 1 / (2 * Math.Sqrt(3));
            foreach (int i in war.ContactCells())
            {
                LandCell cell = war.Map.Cells[i];
                foreach (LandCell next in cell.Neighbours)
                {
                    if (next.Index <= i || war.Owner[next.Index] == war.Owner[i] || war.Owner[i] == LandFronts.None || war.Owner[next.Index] == LandFronts.None)
                        continue;
                    double midLat = (cell.Centre.Lat + next.Centre.Lat) / 2, midLon = (cell.Centre.Lon + next.Centre.Lon) / 2, cos = Math.Max(0.2, Math.Cos(midLat * Math.PI / 180));
                    double east = (next.Centre.Lon - cell.Centre.Lon) * cos, north = next.Centre.Lat - cell.Centre.Lat;
                    (double ax, double ay) = Place(frame, midLat + east * half, midLon - north * half / cos, width, height);
                    (double bx, double by) = Place(frame, midLat - east * half, midLon + north * half / cos, width, height);
                    if (Math.Max(ax, bx) < 0 || Math.Min(ax, bx) > width || Math.Max(ay, by) < 0 || Math.Min(ay, by) > height)
                        continue;
                    path.Append(string.Format(CultureInfo.InvariantCulture, "M{0:0.#},{1:0.#} L{2:0.#},{3:0.#} ", ax, ay, bx, by));
                }
            }
            return path.Length == 0 ? null : path.ToString().TrimEnd();
        }
    }
}
