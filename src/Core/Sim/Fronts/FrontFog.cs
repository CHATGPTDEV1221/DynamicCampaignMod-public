using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Land fog follows the front.) What a side sees of the land war's ground, cell by cell, the one rule
    // for both the map's fog shade over land (UI/Map/FogLayer) and the enemy's division counters (FrontCounters.Visible), so the two agree:
    // - its own cells: clear (Own);
    // - the enemy's within BandCells of its own ground (by land, through his cells: the contact, and a cell behind it): clear (Band);
    // - the enemy's whose centre one of its aircraft or ships at sea sees (Detection.RecceOf, the surface range): clear (Recce);
    // - the rest of the enemy's: fogged (None).
    // Land of no cell (neutral land, an islet): (no seeing inside Switzerland or Mongolia) fogged, clear
    // only under our recce's circles (FogLayer; Shares). The fog of war off: nothing fogged (the callers don't ask). Pure, tested in FrontMapTests.
    internal static class FrontFog
    {
        public const byte None = 0, Own = 1, Band = 2, Recce = 3;
        // (A band about 1-2 cells deep behind the line, the contact.)
        public const int BandCells = 2;

        // The cells by their centre's latitude (built once per land map): a recce circle looks only at its band of latitude.
        private sealed class ByLatitude
        {
            public int[] Order;
            public double[] Lat;
        }

        private static readonly ConditionalWeakTable<LandMap, ByLatitude> Index = new ConditionalWeakTable<LandMap, ByLatitude>();

        // ((Audit M06) A caller's own working space, kept from one call to the next (the fog layer's FogCover, twice a second): the
        // sight array (handed back, refilled by the next call with the same buffers) and the band's search. Never shared between callers.)
        internal sealed class Buffers
        {
            public byte[] Sight;
            public readonly Dictionary<int, int> Depth = new Dictionary<int, int>();
            public readonly Queue<int> Queue = new Queue<int>();
        }

        // Each cell's sight for `viewer` (see the class), by cell index. `recce`: where its aircraft and ships at sea are and how far each sees
        // the surface (nm). `buffers` (none: all made afresh): the array returned is then buffers.Sight, refilled by the next call with them.
        public static byte[] Sight(LandFronts fronts, string viewer, IReadOnlyList<(GeoPoint At, double Nm)> recce, Buffers buffers = null)
        {
            LandMap map = fronts.Map;
            int n = map.Cells.Count, me = fronts.SideIndex(viewer);
            byte[] sight;
            if (buffers == null)
                sight = new byte[n];
            else
            {
                if (buffers.Sight == null || buffers.Sight.Length != n)
                    buffers.Sight = new byte[n];
                else
                    Array.Clear(buffers.Sight, 0, n);
                sight = buffers.Sight;
            }
            if (me == LandFronts.None)
                return sight;
            // Own, and the band: breadth first from our cells in contact, through the others' cells, BandCells deep.
            Dictionary<int, int> depth = buffers?.Depth ?? new Dictionary<int, int>();
            Queue<int> queue = buffers?.Queue ?? new Queue<int>();
            depth.Clear();
            queue.Clear();
            for (int i = 0; i < n; i++)
                if (fronts.Owner[i] == me)
                    sight[i] = Own;
            foreach (int i in fronts.ContactCells())
                if (fronts.Owner[i] == me)
                {
                    depth[i] = 0;
                    queue.Enqueue(i);
                }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                if (depth[i] >= BandCells)
                    continue;
                foreach (int x in fronts.Next[i])
                    if (fronts.Owner[x] != me && !depth.ContainsKey(x))
                    {
                        depth[x] = depth[i] + 1;
                        sight[x] = Band;
                        queue.Enqueue(x);
                    }
            }
            // The recce: each circle's band of latitude, then the distance.
            if (recce != null && recce.Count > 0)
            {
                ByLatitude index = Index.GetValue(map, Build);
                foreach (var (at, nm) in recce)
                {
                    if (!(nm > 0))
                        continue;
                    double reach = nm / 60.0;
                    int from = Lower(index.Lat, at.Lat - reach);
                    for (int k = from; k < index.Order.Length && index.Lat[k] <= at.Lat + reach; k++)
                    {
                        int i = index.Order[k];
                        if (sight[i] == None && GeoPoint.DistanceNm(at, map.Cells[i].Centre) <= nm)
                            sight[i] = Recce;
                    }
                }
            }
            return sight;
        }

        // Apply the same latitude band and range test at one cell centre. When
        // transmitting counters only, moving sensors need not repaint the whole map.
        internal static bool Spotted(GeoPoint centre, IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            if (recce == null) return false;
            for (int i = 0; i < recce.Count; ++i)
            {
                var (at, nm) = recce[i];
                if (!(nm > 0) || centre.Lat < at.Lat - nm / 60 || centre.Lat > at.Lat + nm / 60) continue;
                if (GeoPoint.DistanceNm(at, centre) <= nm) return true;
            }
            return false;
        }

        // Clear (1) or fogged (0), by cell: what the map's fog shade takes for the land (FogLayer).
        public static bool Clear(byte sight) => sight != None;

        // (Measured, in Core) A fog grid's land (`width` x `height` pixels of `cellDeg` from `south`, `west`, row 0 the
        // south edge), sampled `samples` x `samples` on the land map's raster: each pixel's most common cell (index, -1 none) and its share in
        // cells, and its share of land in no cell (neutral land, an islet: `isWater` false), which the fog clears only where our recce sees
        // (no seeing inside Switzerland or Mongolia), never by the bases' radars.
        public static (int[] CellOf, float[] CellShare, float[] FreeLand) Shares(LandMap map, double south, double west, int width, int height, double cellDeg, int samples,
                                                                              Func<double, double, bool> isWater)
        {
            int n = width * height;
            var cellOf = new int[n];
            var share = new float[n];
            var free = new float[n];
            var counts = new int[samples * samples];
            var ids = new int[samples * samples];
            float each = 1f / (samples * samples);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x, found = 0, inCells = 0, landFree = 0;
                    for (int sy = 0; sy < samples; sy++)
                        for (int sx = 0; sx < samples; sx++)
                        {
                            double lat = south + (y + (sy + 0.5) / samples) * cellDeg, lon = west + (x + (sx + 0.5) / samples) * cellDeg;
                            if (map.CellAt(lat, lon) is not LandCell cell)
                            {
                                if (!isWater(lat, lon))
                                    landFree++;
                                continue;
                            }
                            inCells++;
                            int k = 0;
                            while (k < found && ids[k] != cell.Index)
                                k++;
                            if (k == found)
                            {
                                ids[found] = cell.Index;
                                counts[found++] = 0;
                            }
                            counts[k]++;
                        }
                    int best = -1, most = 0;
                    for (int k = 0; k < found; k++)
                        if (counts[k] > most || counts[k] == most && ids[k] < best)
                            (best, most) = (ids[k], counts[k]);
                    cellOf[i] = best;
                    share[i] = inCells * each;
                    free[i] = landFree * each;
                }
            return (cellOf, share, free);
        }

        private static ByLatitude Build(LandMap map)
        {
            int n = map.Cells.Count;
            var order = new int[n];
            for (int i = 0; i < n; i++)
                order[i] = i;
            Array.Sort(order, (a, b) => map.Cells[a].Centre.Lat.CompareTo(map.Cells[b].Centre.Lat) is int c && c != 0 ? c : a.CompareTo(b));
            var lat = new double[n];
            for (int k = 0; k < n; k++)
                lat[k] = map.Cells[order[k]].Centre.Lat;
            return new ByLatitude { Order = order, Lat = lat };
        }

        // The first index whose latitude is at least `lat`.
        private static int Lower(double[] lats, double lat)
        {
            int lo = 0, hi = lats.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (lats[mid] < lat)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
    }
}
