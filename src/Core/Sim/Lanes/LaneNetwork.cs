using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N1) The supply lane network, for both sides, drawn from the sea routes:
    // - a lane from each base's depot (Supply.SourceOf: the player's choice, campaign.json "supplyFrom", else the nearest depot) to each
    //   base convoys sail for (Supply.Destinations: ports, naval bases, airfields without a port), and (Atlantic 1972) one from
    //   a depot to each depot it tops up across the ocean (campaign.json "topsUp": Norfolk to Faslane and Naples; F18: Halifax no longer a depot),
    //   while its side holds both; keyed "depot>base" as Commander.Lanes and ConvoyLoss.LaneOf, routed by the NavGrid's search
    //   (NavGrid.FindPath, its routes kept: the AI's lanes are the same routes);
    // - each lane cut into segments of about SegmentNm (100 nm), and where two lanes of a side run within ShareNm (25 nm) of
    //   each other they share the segment: one object, its quality shared, several lanes through it (a trunk: La Pérouse, Tsushima, the
    //   GIUK gap, the approaches to a depot), so cutting it starves every base behind it.
    // The merge, cheap and the same for the same campaign: the lanes are laid longest first (then by key), each sampled every SampleNm;
    // a sample within ShareNm of a segment already laid (a spatial index of their samples, SampleCellDeg cells) runs on that segment;
    // a touch shorter than MinShareNm is no sharing (a crossing), a stretch of its own shorter than MinOwnNm next to a shared one is
    // taken into it (no stubs at a junction); the rest of the lane is cut into equal pieces of about SegmentNm, joined to the trunk's
    // nearest point where it leaves or meets one. A new segment's id is its side, its lane and its number ("blue/norfolk>reykjavik#2"),
    // so the same network gives the same ids: a save finds its segments' records again (LaneState); a network drawn anew after a capture
    // finds the record over the same water by its middle (Lanes.Rebuild).
    // ((Rework F3b: depots redefined as a chain) Under the chain (SupplyChain) a base's source is its fleet base, the fleet
    // base's its fleet's depot: the lanes are TRUNKS (depot to fleet base) and FEEDERS (fleet base to port or airfield), drawn and merged as
    // any lane (a feeder starting where its trunk ends shares its approaches); keyed "from>to" as before, so a feeder's key names its fleet base.)
    // (F11: lanes drawn natural and curvy and never over land; the Halifax lanes crossed Nova Scotia and Newfoundland) The
    // route's corners are rounded over water once, when the network is drawn (Rounded: the lane's Route, and so its segments' lines, the
    // map's and the corridors' alike); its samples lie on its legs as the map draws them (Samples: straight in latitude and longitude, no
    // longer along the great circle); a lane shares, and joins, only a segment in plain sight over water (NavGrid.OverWater). The ids are
    // made as before, so a save's records find their segments again by id, or by their middle within Lanes.CarryNm (Lanes.Rebuild).
    internal sealed class LaneNetwork
    {
        public const double SegmentNm = 100, ShareNm = 25, SampleNm = 5, MinShareNm = 15, MinOwnNm = 20;
        private const double SampleCellDeg = 0.5;

        public readonly List<SupplyLane> Lanes = new List<SupplyLane>();
        // By id.
        public readonly List<LaneSegment> Segments = new List<LaneSegment>();
        // Destinations with no lane: no depot of their side left, or no way by sea (the tests list them).
        public readonly List<UnreachedLane> Unreached = new List<UnreachedLane>();
        // Which lanes the network was drawn for ("blue:norfolk>reykjavik", sorted): drawn again when they change (Lanes.Update).
        public string Signature;

        private readonly Dictionary<string, SampleIndex> _index = new Dictionary<string, SampleIndex>();

        public IEnumerable<LaneSegment> SegmentsOf(string sideId) => Segments.Where(s => s.SideId == sideId);

        public IEnumerable<SupplyLane> LanesOf(string sideId) => Lanes.Where(l => l.SideId == sideId);

        // ((Audit L01) By key and by id, looked up in a dictionary made once the network is drawn (again if a list was changed after: the
        // tests'), not a scan: the hourly weighing asks for every segment's. The first of a key or id, as the scan was.)
        public SupplyLane Lane(string key)
        {
            if (key == null)
                return null;
            if (_laneByKey == null || _laneCount != Lanes.Count)
            {
                _laneByKey = new Dictionary<string, SupplyLane>(Lanes.Count);
                foreach (SupplyLane lane in Lanes)
                    if (lane.Key != null && !_laneByKey.ContainsKey(lane.Key))
                        _laneByKey[lane.Key] = lane;
                _laneCount = Lanes.Count;
            }
            return _laneByKey.TryGetValue(key, out SupplyLane found) ? found : null;
        }

        public LaneSegment Segment(string id)
        {
            if (id == null)
                return null;
            if (_segmentById == null || _segmentCount != Segments.Count)
            {
                _segmentById = new Dictionary<string, LaneSegment>(Segments.Count);
                foreach (LaneSegment segment in Segments)
                    if (segment.Id != null && !_segmentById.ContainsKey(segment.Id))
                        _segmentById[segment.Id] = segment;
                _segmentCount = Segments.Count;
            }
            return _segmentById.TryGetValue(id, out LaneSegment found) ? found : null;
        }

        private Dictionary<string, SupplyLane> _laneByKey;
        private Dictionary<string, LaneSegment> _segmentById;
        private int _laneCount = -1, _segmentCount = -1;

        // The side's segments with a point within `nm` of `p` (their samples are SampleNm apart: within half of it of their line).
        public IEnumerable<LaneSegment> Near(string sideId, GeoPoint p, double nm) =>
            _index.TryGetValue(sideId, out SampleIndex index) ? index.Within(p, nm).Select(x => x.Segment).Distinct() : Enumerable.Empty<LaneSegment>();

        // The side's segment nearest `p` within `nm`, or null.
        public LaneSegment Nearest(string sideId, GeoPoint p, double nm) =>
            _index.TryGetValue(sideId, out SampleIndex index) ? index.Nearest(p, nm)?.Segment : null;

        // The lanes a campaign has now, each "side:from>to", sorted (the signature and the build's list).
        public static List<(string SideId, BaseDefinition From, BaseDefinition To, bool TopUp)> Wanted(CampaignState state, List<UnreachedLane> unreached = null)
        {
            var wanted = new List<(string, BaseDefinition, BaseDefinition, bool)>();
            foreach (SideDefinition side in state.Definition.sides)
            {
                foreach (BaseDefinition to in Supply.Destinations(state, side.id))
                {
                    BaseDefinition depot = Supply.SourceOf(state, to);
                    if (depot == null)
                        unreached?.Add(new UnreachedLane { SideId = side.id, FromId = null, ToId = to.id, Why = "no depot of its side" });
                    else
                        wanted.Add((side.id, depot, to, false));
                }
                foreach (BaseDefinition depot in state.Definition.bases.Where(b => state.IsDepot(b) && state.OwnerOf(b.id) == side.id))
                    foreach (string id in depot.topsUp ?? new List<string>())
                        if (state.Base(id) is BaseDefinition other && state.IsDepot(other) && state.OwnerOf(other.id) == side.id)
                            wanted.Add((side.id, depot, other, true));
            }
            return wanted.OrderBy(w => w.Item1, StringComparer.Ordinal).ThenBy(w => w.Item2.id + ">" + w.Item3.id, StringComparer.Ordinal).ToList();
        }

        public static string SignatureOf(CampaignState state) =>
            string.Join(",", Wanted(state).Select(w => $"{w.SideId}:{w.From.id}>{w.To.id}"));

        public static LaneNetwork Build(CampaignState state, NavGrid nav) => Build(state, nav, null);

        internal static LaneNetwork Build(CampaignState state, NavGrid nav, List<Multiplayer.MapLayers.Lane> routes)
        {
            var network = new LaneNetwork();
            var wanted = routes == null ? Wanted(state, network.Unreached) : routes.Select(l =>
                (SideId: l.Side, From: state.Base(l.From), To: state.Base(l.To), TopUp: l.TopUp)).ToList();
            network.Signature = string.Join(",", wanted.Select(w => $"{w.SideId}:{w.From.id}>{w.To.id}"));
            network._clear = nav.OverWater;
            foreach (var (sideId, from, to, topUp) in wanted)
            {
                List<GeoPoint> route = nav.FindPath(state.Position(from), state.Position(to));
                if (route == null || route.Count < 2)
                {
                    network.Unreached.Add(new UnreachedLane { SideId = sideId, FromId = from.id, ToId = to.id, Why = "no way by sea" });
                    continue;
                }
                // ((F11) Its line the route with its corners rounded over water (Rounded); its length the route's, so the flow's
                // round trips are as before.)
                network.Lanes.Add(new SupplyLane
                {
                    Key = from.id + ">" + to.id, SideId = sideId, FromId = from.id, ToId = to.id, TopUp = topUp, Role = SupplyChain.RoleOf(state, from, to, topUp),
                    Name = $"{from.name}–{to.name}", Route = Rounded(route, nav.OverWater), LengthNm = NavGrid.LengthNm(route),
                });
            }
            // (Longest first, so the long lanes lay the trunks and the spurs join them; then by key: the same order every time.)
            foreach (SupplyLane lane in network.Lanes.OrderByDescending(l => Math.Round(l.LengthNm, 3)).ThenBy(l => l.SideId, StringComparer.Ordinal).ThenBy(l => l.Key, StringComparer.Ordinal))
                network.Lay(lane);
            network.Segments.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            network.Lanes.Sort((a, b) => string.CompareOrdinal(a.SideId + ":" + a.Key, b.SideId + ":" + b.Key));
            // ((0.25.1 TEST G3) Each lane's own track for the map, side by side with the others through the water they share.)
            LaneTracks.Make(network, nav.OverWater, nav.IsWater);
            return network;
        }

        // A lane laid on the network: its samples on the segments already laid, the rest new segments of its own (see the class).
        private void Lay(SupplyLane lane)
        {
            if (!_index.TryGetValue(lane.SideId, out SampleIndex index))
                _index[lane.SideId] = index = new SampleIndex();
            List<GeoPoint> samples = Samples(lane.Route, SampleNm);
            var along = new double[samples.Count];
            for (int i = 1; i < samples.Count; i++)
                along[i] = along[i - 1] + GeoPoint.DistanceNm(samples[i - 1], samples[i]);
            // ((F11) Only a segment in plain sight over water: a lane on the far side of a narrow cape or island, Nova Scotia's,
            // Cape Breton's, doesn't share the one on this side.)
            var near = new (LaneSegment Segment, int Point)?[samples.Count];
            for (int i = 0; i < samples.Count; i++)
                near[i] = index.Nearest(samples[i], ShareNm, InSight(samples[i]));
            LaneSegment[] on = near.Select(n => n?.Segment).ToArray();

            // A touch too short to share is no sharing (a crossing), then a stretch of its own too short to stand next to a shared one is
            // taken into it.
            foreach (var (start, end) in Runs(on).Where(r => on[r.Start] != null && along[r.End] - along[r.Start] < MinShareNm).ToList())
                for (int i = start; i <= end; i++)
                    on[i] = null;
            foreach (var (start, end) in Runs(on).ToList())
            {
                if (on[start] != null || along[end] - along[start] >= MinOwnNm)
                    continue;
                LaneSegment next = start > 0 ? on[start - 1] : end + 1 < on.Length ? on[end + 1] : null;
                if (next == null)
                    continue;
                for (int i = start; i <= end; i++)
                    on[i] = next;
            }

            int number = 0;
            var laid = new List<LaneSegment>();
            void Through(LaneSegment segment)
            {
                if (!lane.Segments.Contains(segment))
                    lane.Segments.Add(segment);
                if (!segment.Lanes.Contains(lane))
                    segment.Lanes.Add(lane);
            }
            // ((0.25.1 TEST G3) Each sample's segment kept, for the lane's own track on the map: LaneTracks.)
            var at = new LaneSegment[samples.Count];
            foreach (var (start, end) in Runs(on))
            {
                if (on[start] != null)
                {
                    Through(on[start]);
                    for (int i = start; i <= end; i++)
                        at[i] = on[start];
                    continue;
                }
                // Its own stretch, in equal pieces of about SegmentNm; joined to the trunk it leaves and the one it meets.
                double length = along[end] - along[start];
                int pieces = Math.Max(1, (int)Math.Round(length / SegmentNm));
                int first = start;
                for (int k = 1; k <= pieces; k++)
                {
                    int last = end;
                    if (k < pieces)
                    {
                        double cut = along[start] + length * k / pieces;
                        last = first;
                        while (last < end && along[last + 1] <= cut)
                            last++;
                        if (last == first)
                            last = Math.Min(end, first + 1);
                    }
                    var segment = new LaneSegment { Id = $"{lane.SideId}/{lane.Key}#{++number}", SideId = lane.SideId };
                    // ((F11) Joined to the trunk by a leg over water only: Join.)
                    if (first == start && start > 0 && on[start - 1] is LaneSegment fromTrunk)
                    {
                        List<GeoPoint> join = Join(fromTrunk, samples, start, -1, on);
                        join.Reverse();
                        segment.Points.AddRange(join);
                    }
                    for (int i = first; i <= last; i++)
                        segment.Points.Add(samples[i]);
                    if (last == end && end + 1 < samples.Count && on[end + 1] is LaneSegment toTrunk)
                        segment.Points.AddRange(Join(toTrunk, samples, end, +1, on));
                    if (segment.Points.Count < 2)
                        segment.Points.Add(segment.Points[0]);
                    segment.Finish();
                    for (int i = first; i <= last; i++)
                        at[i] ??= segment;
                    laid.Add(segment);
                    Segments.Add(segment);
                    Through(segment);
                    first = last;
                    if (first >= end)
                        break;
                }
            }
            // (Indexed once the lane is laid: it doesn't share with itself.)
            foreach (LaneSegment segment in laid)
                index.Add(segment);
            lane.Samples = samples;
            lane.SampleOn = at;
            lane.OwnSegments = laid;
        }

        // The runs of the same value (a segment, or none) along a lane's samples.
        private static IEnumerable<(int Start, int End)> Runs(LaneSegment[] on)
        {
            int start = 0;
            for (int i = 1; i <= on.Length; i++)
            {
                if (i < on.Length && on[i] == on[start])
                    continue;
                yield return (start, i - 1);
                start = i;
            }
        }

        // (F11) Over water between two points (NavGrid.OverWater), for the merge and the joins; set by Build.
        private Func<GeoPoint, GeoPoint, bool> _clear;

        private Func<GeoPoint, bool> InSight(GeoPoint from) => _clear == null ? null : (Func<GeoPoint, bool>)(q => _clear(from, q));

        // (F11) How far a join looks: for the trunk's sample from a lane's sample, and along the lane's samples on the trunk's run.
        public const double JoinNm = 2 * ShareNm;

        // Joins a lane's own stretch could not make over water (LaneTests.LanesStayAtSea counts them: a short gap on the map, no land).
        public int JoinGaps;

        // (F11) The points that join a lane's own stretch, from its sample `at`, to the trunk it leaves or meets (`step` -1: the
        // trunk before it; +1: after it), in order from `at`: the trunk's sample nearest `at` within JoinNm, over water from it; else the
        // lane's next samples on the trunk's run (`on`), one by one within JoinNm along it, each tried the same way, the lane's own legs up to
        // the one that joins; none: the lane's own legs only, a gap counted (JoinGaps). Before, the nearest sample whatever lay between (up to
        // ShareNm, 25 nm: the Halifax lanes' joins across Nova Scotia and Cape Breton).
        private List<GeoPoint> Join(LaneSegment trunk, List<GeoPoint> samples, int at, int step, LaneSegment[] on)
        {
            var points = new List<GeoPoint>();
            double along = 0;
            for (int i = at; i >= 0 && i < samples.Count && along <= JoinNm; i += step)
            {
                if (i != at)
                {
                    if (on[i] != trunk)
                        break;
                    along += GeoPoint.DistanceNm(samples[i - step], samples[i]);
                    points.Add(samples[i]);
                }
                if (trunk.NearestPoint(samples[i], InSight(samples[i]), JoinNm) is GeoPoint q)
                {
                    points.Add(q);
                    return points;
                }
            }
            JoinGaps++;
            return points;
        }

        // A route's points every `step` nm at most (each leg in equal parts), its ends and corners kept. ((F11) Along each leg as
        // the map draws it and the routes' checks walk it, straight in latitude and longitude; before, along the great circle, which bowed
        // a long leg's samples off its checked line by up to tens of miles at these latitudes: over Ireland, Kintyre, Spain by Gibraltar.)
        public static List<GeoPoint> Samples(IReadOnlyList<GeoPoint> route, double step)
        {
            var points = new List<GeoPoint>();
            if (route.Count == 0)
                return points;
            points.Add(route[0]);
            for (int i = 1; i < route.Count; i++)
            {
                GeoPoint a = route[i - 1], b = route[i];
                double leg = GeoPoint.DistanceNm(a, b);
                int parts = Math.Max(1, (int)Math.Ceiling(leg / step));
                for (int k = 1; k <= parts; k++)
                    points.Add(k == parts ? b : Along(a, b, (double)k / parts));
            }
            return points;
        }

        // The point a share `t` of the way from `a` to `b`, straight on the map.
        private static GeoPoint Along(GeoPoint a, GeoPoint b, double t) => new GeoPoint(a.Lat + (b.Lat - a.Lat) * t, a.Lon + (b.Lon - a.Lon) * t);

        // (F11: lanes natural and curvy, never over land) The rounding of a route's corners: RoundPasses passes of Chaikin's
        // corner cutting, each corner cut a quarter of the way along each of its two legs (at most RoundCutNm a side), the cut kept only
        // when its chord is over water (`clear`); else a half, then a quarter of that cut is tried, and a corner none fits is kept as it is
        // for the passes after (less rounding near land). The legs it cuts into are the route's own (pulled tight over water, NavGrid), so
        // the line stays over water wherever the route was. Its ends are kept. The route itself is already as simple as it gets (the
        // pulling keeps a point only where the way turns), so no thinning comes first.
        public const int RoundPasses = 5;
        public const double RoundCutNm = 40;

        public static List<GeoPoint> Rounded(List<GeoPoint> route, Func<GeoPoint, GeoPoint, bool> clear)
        {
            var points = new List<GeoPoint>(route);
            var fixedAt = new List<bool>(route.Select(_ => false));
            for (int pass = 0; pass < RoundPasses && points.Count >= 3; pass++)
            {
                var next = new List<GeoPoint>(points.Count * 2) { points[0] };
                var nextFixed = new List<bool>(points.Count * 2) { true };
                for (int i = 1; i < points.Count - 1; i++)
                {
                    GeoPoint before = points[i - 1], corner = points[i], after = points[i + 1];
                    double inNm = GeoPoint.DistanceNm(before, corner), outNm = GeoPoint.DistanceNm(corner, after);
                    bool cut = false;
                    if (!fixedAt[i] && inNm > 0.05 && outNm > 0.05)
                    {
                        double tIn = Math.Min(0.25, RoundCutNm / inNm), tOut = Math.Min(0.25, RoundCutNm / outNm);
                        foreach (double scale in new[] { 1, 0.5, 0.25 })
                        {
                            GeoPoint p = Along(corner, before, tIn * scale), q = Along(corner, after, tOut * scale);
                            if (!clear(p, q))
                                continue;
                            next.Add(p);
                            next.Add(q);
                            nextFixed.Add(false);
                            nextFixed.Add(false);
                            cut = true;
                            break;
                        }
                    }
                    if (!cut)
                    {
                        next.Add(corner);
                        nextFixed.Add(true);
                    }
                }
                next.Add(points[points.Count - 1]);
                nextFixed.Add(true);
                points = next;
                fixedAt = nextFixed;
            }
            return points;
        }

        // The segments' samples by cell of SampleCellDeg, for the merge and the corridors (what is within some nm of a point).
        private sealed class SampleIndex
        {
            private readonly Dictionary<long, List<(LaneSegment Segment, int Point)>> _cells = new Dictionary<long, List<(LaneSegment, int)>>();
            private const int Columns = (int)(360 / SampleCellDeg);

            private static int Row(double lat) => (int)Math.Floor((lat + 90) / SampleCellDeg);

            private static int Column(double lon) => ((int)Math.Floor((GeoPoint.Lon180(lon) + 180) / SampleCellDeg) % Columns + Columns) % Columns;

            public void Add(LaneSegment segment)
            {
                for (int i = 0; i < segment.Points.Count; i++)
                {
                    long key = (long)Row(segment.Points[i].Lat) * Columns + Column(segment.Points[i].Lon);
                    if (!_cells.TryGetValue(key, out var list))
                        _cells[key] = list = new List<(LaneSegment, int)>();
                    list.Add((segment, i));
                }
            }

            // Every sample within `nm` of `p`, in the order they were added.
            public IEnumerable<(LaneSegment Segment, int Point)> Within(GeoPoint p, double nm)
            {
                int rows = (int)Math.Ceiling(nm / (60 * SampleCellDeg));
                double cos = Math.Max(0.02, Math.Cos(p.Lat * Math.PI / 180));
                int columns = Math.Min(Columns / 2, (int)Math.Ceiling(nm / (60 * SampleCellDeg * cos)));
                int row = Row(p.Lat), column = Column(p.Lon);
                for (int r = row - rows; r <= row + rows; r++)
                {
                    for (int c = column - columns; c <= column + columns; c++)
                    {
                        long key = (long)r * Columns + ((c % Columns) + Columns) % Columns;
                        if (!_cells.TryGetValue(key, out var list))
                            continue;
                        foreach (var x in list)
                            if (GeoPoint.DistanceNm(p, x.Segment.Points[x.Point]) <= nm)
                                yield return x;
                    }
                }
            }

            // The nearest sample within `nm` (the first laid among equals), or null. ((F11) `ok`: the nearest that it takes, the
            // nearest asked first.)
            public (LaneSegment Segment, int Point)? Nearest(GeoPoint p, double nm, Func<GeoPoint, bool> ok = null)
            {
                if (ok == null)
                {
                    (LaneSegment, int)? best = null;
                    double bestNm = double.MaxValue;
                    foreach (var x in Within(p, nm))
                    {
                        double d = GeoPoint.DistanceNm(p, x.Segment.Points[x.Point]);
                        if (d < bestNm)
                            (best, bestNm) = (x, d);
                    }
                    return best;
                }
                var all = Within(p, nm).Select((x, order) => (X: x, Order: order, Nm: GeoPoint.DistanceNm(p, x.Segment.Points[x.Point]))).ToList();
                if (all.Count == 0)
                    return null;
                foreach (var c in all.OrderBy(c => c.Nm).ThenBy(c => c.Order))
                    if (ok(c.X.Segment.Points[c.X.Point]))
                        return c.X;
                return null;
            }
        }
    }

    // A supply lane: from a depot to a base it supplies (or, TopUp, to a depot it tops up), its sea route and the segments it runs
    // through, in order from the depot.
    internal sealed class SupplyLane
    {
        public string Key, SideId, FromId, ToId, Name;
        public bool TopUp;
        // ((Rework F3b) Its place in the depot chain (SupplyChain.RoleOf): a trunk (a depot to a fleet base, drawn thick), a feeder
        // (a fleet base to a port or airfield of its fleet, drawn thin), a top-up, or plain (outside the chain). FromId is then a fleet base for
        // a feeder, not always a depot.)
        public LaneRole Role;

        public bool Trunk => Role == LaneRole.Trunk;

        public bool Feeder => Role == LaneRole.Feeder;
        public List<GeoPoint> Route;
        public double LengthNm;
        public readonly List<LaneSegment> Segments = new List<LaneSegment>();
        // ((0.25.1 TEST G3) Set when it is laid: its route's samples (every LaneNetwork.SampleNm), the segment each runs on, the segments
        // of its own; and its track on the map, LaneTracks.)
        public List<GeoPoint> Samples;
        public LaneSegment[] SampleOn;
        public List<LaneSegment> OwnSegments;
        public LaneTrack Track;
    }

    // A stretch of about LaneNetwork.SegmentNm of one side's lanes, shared by every lane that runs through it (Lanes: two or more, a trunk).
    // Points: its line, a sample every LaneNetwork.SampleNm.
    internal sealed class LaneSegment
    {
        public string Id, SideId;
        public readonly List<GeoPoint> Points = new List<GeoPoint>();
        public readonly List<SupplyLane> Lanes = new List<SupplyLane>();
        public double LengthNm;
        public GeoPoint Mid;

        public bool Shared => Lanes.Count > 1;

        // ((0.25.1 TEST G3) Its lanes from right to left along its points, each on its own track on the map: LaneTracks.)
        public List<SupplyLane> TrackOrder;

        // Its length and its middle (halfway along it), once its points are in.
        public void Finish()
        {
            LengthNm = NavGrid.LengthNm(Points);
            double half = LengthNm / 2, gone = 0;
            Mid = Points[0];
            for (int i = 1; i < Points.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(Points[i - 1], Points[i]);
                if (gone + leg >= half)
                {
                    Mid = leg < 0.01 ? Points[i] : GeoPoint.Offset(Points[i - 1], GeoPoint.BearingDeg(Points[i - 1], Points[i]), half - gone);
                    break;
                }
                gone += leg;
            }
        }

        // How far `p` is from its line (its nearest sample: within half a sample's spacing of the line). Far off (beyond `farNm` of
        // its whole length), the distance to its middle less half its length, without looking at its points.
        public double DistanceNm(GeoPoint p, double farNm = double.MaxValue)
        {
            double mid = GeoPoint.DistanceNm(p, Mid);
            if (mid - LengthNm / 2 > farNm)
                return mid - LengthNm / 2;
            double best = double.MaxValue;
            foreach (GeoPoint q in Points)
                best = Math.Min(best, GeoPoint.DistanceNm(p, q));
            return best;
        }

        // (F11) Its sample nearest `p` within `maxNm` that `ok` takes (the nearest asked first; any with no `ok`), or null.
        public GeoPoint? NearestPoint(GeoPoint p, Func<GeoPoint, bool> ok, double maxNm)
        {
            foreach (var (q, nm) in Points.Select(q => (q, GeoPoint.DistanceNm(p, q))).Where(x => x.Item2 <= maxNm).OrderBy(x => x.Item2))
                if (ok == null || ok(q))
                    return q;
            return null;
        }

        // Its sample nearest `p`.
        public GeoPoint NearestPoint(GeoPoint p)
        {
            GeoPoint best = Points[0];
            double bestNm = double.MaxValue;
            foreach (GeoPoint q in Points)
            {
                double d = GeoPoint.DistanceNm(p, q);
                if (d < bestNm)
                    (best, bestNm) = (q, d);
            }
            return best;
        }
    }

    // (Audit L01, L06) The bases' holders as last looked at, compared base by base (no key string built): Revision moves each time one of
    // them changed since the last look, so a cache keyed on it (and the network's Version) is worked out again only then. Each user keeps
    // its own; a base added (an older save's, StateFactory.AddMissingBases) counts as a change.
    internal sealed class OwnersStamp
    {
        private string[] _owners;

        public int Revision { get; private set; }

        public int Of(CampaignState state)
        {
            List<BaseDefinition> bases = state.Definition.bases;
            bool changed = _owners == null || _owners.Length != bases.Count;
            if (changed)
                _owners = new string[bases.Count];
            for (int i = 0; i < bases.Count; i++)
            {
                string owner = state.OwnerOf(bases[i].id);
                if (!string.Equals(owner, _owners[i], StringComparison.Ordinal))
                {
                    _owners[i] = owner;
                    changed = true;
                }
            }
            if (changed)
                Revision++;
            return Revision;
        }
    }

    // A destination without a lane, and why.
    internal sealed class UnreachedLane
    {
        public string SideId, FromId, ToId, Why;

        public override string ToString() => $"{SideId}: {FromId ?? "-"}>{ToId} ({Why})";
    }
}
