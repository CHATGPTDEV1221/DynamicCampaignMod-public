using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework I2/I3: the railway lines simple with some nodes rather than the real data,
    // replacing an earlier bake; land supply runs on rail lines and nodes like HoI4, simplified: no range penalty, no penalty for
    // the number of divisions; 2-5 nodes a theatre, no bends) The land war's rail network (campaign.json "landWar" "rail",
    // RailDefinition) and the supply it carries.
    //
    // NODES AND TRACK. Each node stands on its land cell (the one under it, else the nearest within NodeCellKm), drawn at the hex's centre
    // (NodePlace). (Full HoI4 rail.) A link is a chain of neighbouring land cells between its nodes'
    // (HexPath: the shortest over land, worked out once, whoever holds it), and it
    // carries a side's supply while the side holds every cell of the chain (Intact): one enemy hex on it cuts it. A crossing (a tunnel, a bridge, a
    // causeway, the Seikan rail ferry in 1985: two pieces of land) carries it while both ends are the side's and not struck.
    // Each port or naval base at no node joins the nearest node on its landmass (its piece of land, whoever holds the
    // cells between) by an implicit spur (Spur), cut while the port's cell or the node is the enemy's; through it the port supplies the rail
    // as a node at the port would; no target. A node is usable by a side while the side holds its cell and no strike has cut it
    // (FrontState.RailCuts): a node taken by the enemy is cut for its old holder until retaken, and carries the taker's supply
    // (a captured railhead serves its captor, or every advance would starve past its own rail and the mobile fronts
    // would stop).
    //
    // FEEDS. A side's usable nodes joined by intact track make its rail pieces; a piece is worth min(1, its best source + its best port):
    // a source node (a capital, a "supplyFrom" place, an island country's heartland) on its own country's ground gives that country's land
    // supply as LandFronts counts it (SourceValue); a port node (kind port, or at a port or naval base) or a spurred port the best port value
    // (LandFronts.PortValue: its lane's quality, the convoys' boosts) among its base and the ports serving its cell's coast or its region across
    // the sea, as LandFronts counts a group's ports.
    //
    // CELLS (a land cell is supplied when it connects over its side's land to a rail node joined by intact rail to a port or
    // source). Each cell knows its MostCandidates nearest nodes by land (hops, through any cells; worked out once). A side's cell is fed by
    // the nearest of them its side holds in the cell's own land group (its node's ground: its anchor) and those up to SlackHops further:
    // supplied by the best of them in a rail piece worth more than 0. So a struck junction starves the ground it serves and the line beyond
    // it, the ground of an intact fed node keeping its supply. (Capturing ground never cuts your own supply.) A
    // node the side holds on the enemy's country's ground (taken) whose piece is not fed (a dead-end railhead, its track still to the
    // enemy's) is no anchor: the ground about it fed from the side's own rail behind. Its supply: min(its group's, LandFronts.GroupSupply,
    // the H rule; the rail's): with the rail intact the same as before. No distance or division penalty: the hops only say which
    // node's ground a cell is. A cell none of whose candidates its side holds in its group (deep in a salient) keeps its group's supply.
    //
    // FALLBACK (a rail network with no port or source of a side falls back to the H supply rule). A
    // side's group holding no node of a rail network that has a port or source of that side (at the start, by the campaign's bases and
    // sources), or no fed node of one now (its ports and sources all lost), keeps the H rule (Railed): nothing starves
    // for want of rail data, and a beachhead, an island without rail or ground left with no port on its rail lives on its coast's ports as
    // before. A cut starves only ground beyond it while the side's rail in that group is still fed elsewhere.
    //
    // CUTS (junctions and depots are strike targets for both sides' air and missiles, a hit cutting the node for about 24-48
    // h before it repairs itself). A target is a junction or depot, or any node of 3 or more links, never a bend. A hit cuts it for a
    // seeded CutMinHours-CutMaxHours (Cut), repaired on its own as the time runs out (Prune, each hour). The AI's choice is AiTargets.
    //
    // COST (performance first). The cells' candidates are worked out once as the land war opens. Each side's rail pieces again only
    // when a node's or a spurred port's cell changes hands, the groups change, a cut comes or goes or the hour turns (the ports' values): a
    // few dozen nodes and tracks, their ports listed once. A cell's supply is then its few candidates looked at, kept until the next change:
    // no sweep over the cells, ever.
    internal sealed class LandRail
    {
        // (The hops past a cell's anchor its feeding nodes may lie, the smallest that keeps every campaign's start
        // at no starved cell with offensives unstalled: at the start a strike on Daejeon starves 49 ROK cells, Pyongyang 115, Frankfurt 248,
        // Seoul none (Incheon, its port, a cell away, feeds its ground).)
        public const int SlackHops = 2;
        public const int MostCandidates = 8;
        public const double NodeCellKm = 15, CutMinHours = 24, CutMaxHours = 48;
        // ((Rail a temporary target, closed after a hit: a node that was cut can't be struck again for 72 h after
        // its repair, by either side, the AI too) While cut and this long after, a node is no target (Closed, FrontState.RailClosed).)
        public const double ClosedAfterRepairHours = 72;
        public const int TrackRounding = 3;
        // (It is a naval game in the end.) The AI's rail strikes (AI/Commander.StrikeRail: one a side a day): its best
        // AiMostPerDay targets looked at, each only where cutting the node starves at least AiLeastStarved of the enemy's line cells facing
        // its side (AiTargets).
        public const int AiMostPerDay = 2, AiLeastStarved = 3;
        // (Shown from a zoom step in; the opening view 22.6 px a degree, a step x2) The map's rail (UI/Map/RailLayer) whole from
        // MapFullPpd (a step in), faded in from MapGonePpd; the ports' spurs only zoomed in further (a second step), faint.
        public const double MapFullPpd = 45, MapGonePpd = 30, SpurFullPpd = 90, SpurGonePpd = 64, SpurAlpha = 0.5;

        // The rail's opacity on the map at a zoom (pixels a degree), in MapLabelFade's steps; the spurs' (faint).
        public static double MapOpacity(double ppd) => Ramp(ppd, MapGonePpd, MapFullPpd);

        public static double SpurOpacity(double ppd) => SpurAlpha * Ramp(ppd, SpurGonePpd, SpurFullPpd);

        private static double Ramp(double ppd, double gone, double full) =>
            double.IsNaN(ppd) || ppd >= full ? 1 : ppd <= gone ? 0 : Math.Round((ppd - gone) / (full - gone) / MapLabelFade.Step) * MapLabelFade.Step;

        private readonly LandFronts _f;
        private readonly CampaignState _state;
        public readonly RailDefinition Definition;
        public readonly List<RailNodeDefinition> Nodes;
        // Each node's cell (-1: on no cell), its neighbours by track (the track's index), its static network, its tracks' count (ferries
        // aside).
        internal readonly int[] NodeCell;
        internal readonly List<(int Node, int Link)>[] NodeNext;
        internal readonly int[] Network;
        internal readonly int[] Degree;
        private readonly Dictionary<string, int> _index = new Dictionary<string, int>(StringComparer.Ordinal);

        // A track between two nodes: a ferry, its name and kind (crossings: null for a plain link).
        internal sealed class Track
        {
            public int A, B;
            public bool Ferry;
            public string Name, Kind;
            // Its chain of cells, ends included; null for a crossing, or a link whose two ends share no land (EveryLinkRunsOverLand keeps the
            // campaigns free of those).
            public int[] Cells;
        }

        internal readonly List<Track> Tracks = new List<Track>();

        // (Round I-20) A port's spur: the base, its cell, the node it joins.
        internal sealed class Spur
        {
            public string BaseId;
            public int Node, Cell;
        }

        internal readonly List<Spur> Spurs = new List<Spur>();
        // Each side's ports a node may land supply from (PortsOf, listed once); a network's port or source for each side (Railed).
        private readonly (string Id, bool Across, int Need)[][][] _ports;
        private readonly bool[][] _staticFeed;
        // Each cell's candidates: _candNode/_candHops[i * MostCandidates + k], nearest first (-1 past the last).
        private readonly int[] _candNode, _candHops;
        private readonly bool[] _watched;

        // Each side's rail pieces now: the piece of each node (-1 unusable), each piece's worth; the groups holding a fed network's node.
        private readonly int[][] _pieceOf;
        private readonly List<double>[] _pieceValue;
        private readonly HashSet<int>[] _railed;
        private (int Rail, int Cuts, int Hour, int Groups) _key = (-1, -1, int.MinValue, -1);
        // Bumped as a cut comes or goes (the map redraws its dots from it).
        public int CutVersion
        {
            get => _cutVersion;
            private set
            {
                _cutVersion = value;
                _dirty = true;
                CountStale();
            }
        }

        private int _cutVersion;
        private readonly bool _on;
        // (AiTargets) A node looked at as if cut.
        private int _probe = -1;
        // How many times a side's rail pieces were worked out (the tests: a quiet hour once at most).
        public int Recounts;

        public LandRail(LandFronts fronts, CampaignState state, RailDefinition rail)
        {
            _f = fronts;
            _state = state;
            Definition = rail;
            Nodes = rail?.nodes ?? new List<RailNodeDefinition>();
            _on = Nodes.Count > 0;
            int count = Nodes.Count, sides = _f.Sides.Length;
            NodeCell = new int[count];
            NodeNext = new List<(int, int)>[count];
            Network = new int[count];
            Degree = new int[count];
            LandMap map = _f.Map;
            for (int n = 0; n < count; n++)
            {
                _index[Nodes[n].id] = n;
                NodeNext[n] = new List<(int, int)>();
                LandCell cell = map.CellAt(Nodes[n].lat, Nodes[n].lon) ?? map.NearestCell(Nodes[n].lat, Nodes[n].lon, NodeCellKm);
                NodeCell[n] = cell?.Index ?? -1;
            }
            foreach (string[] link in rail?.links ?? new List<string[]>())
                AddTrack(link[0], link[1], false, null, null);
            foreach (RailCrossingDefinition c in rail?.crossings ?? new List<RailCrossingDefinition>())
                AddTrack(c.a, c.b, !c.Fixed, c.name, c.kind);
            List<Spur>[] spursAt = AddSpurs();
            // (The static networks: nodes joined by track and ferries.)
            for (int n = 0; n < count; n++)
                Network[n] = -1;
            int networks = 0;
            var stack = new Stack<int>();
            for (int n = 0; n < count; n++)
            {
                if (Network[n] >= 0)
                    continue;
                Network[n] = networks;
                stack.Push(n);
                while (stack.Count > 0)
                    foreach (var (m, _) in NodeNext[stack.Pop()])
                        if (Network[m] < 0)
                        {
                            Network[m] = networks;
                            stack.Push(m);
                        }
                networks++;
            }
            _ports = new (string, bool, int)[sides][][];
            _staticFeed = new bool[networks][];
            for (int k = 0; k < networks; k++)
                _staticFeed[k] = new bool[sides];
            for (int s = 0; s < sides; s++)
            {
                _ports[s] = new (string, bool, int)[count][];
                for (int n = 0; n < count; n++)
                {
                    _ports[s][n] = PortsOf(n, s, spursAt[n]).ToArray();
                    // ((The fallback) A node could ever feed a side: a source of it, or a port of that side's at the start.)
                    if (SourceFor(n, s) || _ports[s][n].Any(p => _state.Definition.Base(p.Id) is BaseDefinition b && _f.SideIndex(b.side) == s))
                        _staticFeed[Network[n]][s] = true;
                }
            }
            (_candNode, _candHops) = Candidates();
            _cache = new double[sides][];
            _cacheStamp = new int[sides][];
            for (int s = 0; s < sides; s++)
            {
                _cache[s] = new double[map.Cells.Count];
                _cacheStamp[s] = new int[map.Cells.Count];
            }
            _watched = new bool[map.Cells.Count];
            foreach (int c in NodeCell.Where(c => c >= 0).Concat(Spurs.Select(s => s.Cell)).Concat(Tracks.Where(t => t.Cells != null).SelectMany(t => t.Cells)))
                _watched[c] = true;
            _pieceOf = new int[sides][];
            _pieceValue = new List<double>[sides];
            _railed = new HashSet<int>[sides];
            for (int s = 0; s < sides; s++)
            {
                _pieceOf[s] = new int[count];
                _pieceValue[s] = new List<double>();
                _railed[s] = new HashSet<int>();
            }
        }

        public bool On => _on;

        public int IndexOf(string id) => id != null && _index.TryGetValue(id, out int n) ? n : -1;

        public RailNodeDefinition Node(string id) => IndexOf(id) is int n && n >= 0 ? Nodes[n] : null;

        private void AddTrack(string a, string b, bool ferry, string name, string kind)
        {
            int na = IndexOf(a), nb = IndexOf(b);
            if (na < 0 || nb < 0)
                return;
            var track = new Track { A = na, B = nb, Ferry = ferry, Name = name, Kind = kind };
            if (kind == null && NodeCell[na] >= 0 && NodeCell[nb] >= 0)
                track.Cells = HexPath(NodeCell[na], NodeCell[nb]);
            // ((Round I-20) A rail ferry carries supply as a track: cut while either end is the enemy's or struck; no target, no junction.)
            if (!ferry)
            {
                Degree[na]++;
                Degree[nb]++;
            }
            NodeNext[na].Add((nb, Tracks.Count));
            NodeNext[nb].Add((na, Tracks.Count));
            Tracks.Add(track);
        }

        // The shortest chain of neighbouring cells between two cells (A*: km between centres); null when no land joins them. Geography only
        // (moving the front must not move a railway), built once, as the land war opens.
        private int[] HexPath(int from, int to)
        {
            IList<LandCell> cells = _f.Map.Cells;
            GeoPoint goal = cells[to].Centre;
            var best = new Dictionary<int, double> { [from] = 0 };
            var came = new Dictionary<int, int>();
            var open = new SortedSet<(double Cost, int Cell)> { (0, from) };
            while (open.Count > 0)
            {
                var head = open.Min;
                open.Remove(head);
                int at = head.Cell;
                if (at == to)
                {
                    var chain = new List<int> { to };
                    while (chain[chain.Count - 1] != from)
                        chain.Add(came[chain[chain.Count - 1]]);
                    chain.Reverse();
                    return chain.ToArray();
                }
                foreach (LandCell next in cells[at].Neighbours)
                {
                    double cost = best[at] + GeoPoint.DistanceNm(cells[at].Centre, next.Centre);
                    if (best.TryGetValue(next.Index, out double known) && known <= cost)
                        continue;
                    best[next.Index] = cost;
                    came[next.Index] = at;
                    open.Add((cost + GeoPoint.DistanceNm(next.Centre, goal), next.Index));
                }
            }
            return null;
        }

        // Where a node is drawn: its hex's centre (off every cell, its own place).
        public GeoPoint NodePlace(int n) => NodeCell[n] >= 0 ? _f.Map.Cells[NodeCell[n]].Centre : new GeoPoint(Nodes[n].lat, Nodes[n].lon);

        // (Smooth like the fronts, but not so smooth that they seem to run along the hex lines.) A track's
        // line as drawn: through its cells' centres, hex to hex, its corners rounded (Chaikin, TrackRounding passes); its ends on its nodes. A
        // crossing's is straight.
        public List<GeoPoint> TrackLine(Track track)
        {
            if (track.Cells == null)
                return new List<GeoPoint> { NodePlace(track.A), NodePlace(track.B) };
            return Rounded(track.Cells);
        }

        // (A rail line drawn with bends is smoothed as one.) The lines the map draws, ferries apart: tracks joined through their
        // bends into one line, rounded as one, so a line drawn with bends has no corner at each of them; crossings straight.
        public List<List<GeoPoint>> DrawnLines()
        {
            bool Passes(int n) => Nodes[n].bend && NodeNext[n].Count == 2 && NodeNext[n].All(x => Tracks[x.Link].Cells != null);
            var lines = new List<List<GeoPoint>>();
            var used = new bool[Tracks.Count];
            void Walk(int from, int link)
            {
                var chain = new List<int>();
                for (int at = from; ;)
                {
                    used[link] = true;
                    Track track = Tracks[link];
                    IEnumerable<int> cells = track.A == at ? track.Cells : Enumerable.Reverse(track.Cells);
                    chain.AddRange(chain.Count > 0 ? cells.Skip(1) : cells);
                    at = track.A == at ? track.B : track.A;
                    if (!Passes(at))
                        break;
                    int next = NodeNext[at].Select(x => x.Link).Where(l => !used[l]).DefaultIfEmpty(-1).First();
                    if (next < 0)
                        break;
                    link = next;
                }
                lines.Add(Rounded(chain));
            }
            for (int n = 0; n < Nodes.Count; n++)
                if (!Passes(n))
                    foreach (var (_, link) in NodeNext[n])
                        if (!used[link] && Tracks[link].Cells != null)
                            Walk(n, link);
            // (A ring of nothing but bends has no end to start from.)
            for (int link = 0; link < Tracks.Count; link++)
                if (!used[link] && Tracks[link].Cells != null)
                    Walk(Tracks[link].A, link);
            lines.AddRange(Tracks.Where(t => t.Cells == null && !t.Ferry).Select(TrackLine));
            return lines;
        }

        private List<GeoPoint> Rounded(IReadOnlyCollection<int> cells)
        {
            List<GeoPoint> centres = cells.Select(c => _f.Map.Cells[c].Centre).ToList();
            double lon0 = centres[0].Lon;
            List<double> ys = centres.Select(p => p.Lat).ToList();
            List<double> xs = centres.Select(p => lon0 + GeoPoint.Lon180(p.Lon - lon0)).ToList();
            for (int pass = 0; pass < TrackRounding; pass++)
                FrontLines.Chaikin(xs, ys, null, false);
            return xs.Select((x, i) => new GeoPoint(ys[i], x)).ToList();
        }

        // (With 2-5 nodes a theatre about 20 ports had no node within 15 km: Chinhae, Kiel, Wilhelmshaven, Den Helder.) Each
        // port or naval base on a land cell, at no node of its own, spurred to the nearest node on its piece of land. The spurs by node.
        private List<Spur>[] AddSpurs()
        {
            var at = new List<Spur>[Nodes.Count];
            var atNode = new HashSet<string>(Nodes.Where(n => n.baseId != null).Select(n => n.baseId), StringComparer.Ordinal);
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                int cell = _f.PortCellOf(b.id);
                if (b.kind == BaseKind.AirBase || cell < 0 || atNode.Contains(b.id))
                    continue;
                int best = -1;
                double bestNm = double.MaxValue;
                var place = new GeoPoint(b.lat, b.lon);
                for (int n = 0; n < Nodes.Count; n++)
                {
                    if (NodeCell[n] < 0 || _f.PieceOf[NodeCell[n]] != _f.PieceOf[cell])
                        continue;
                    double nm = GeoPoint.DistanceNm(place, new GeoPoint(Nodes[n].lat, Nodes[n].lon));
                    if (nm < bestNm)
                    {
                        bestNm = nm;
                        best = n;
                    }
                }
                if (best < 0)
                    continue;
                var spur = new Spur { BaseId = b.id, Node = best, Cell = cell };
                Spurs.Add(spur);
                (at[best] ??= new List<Spur>()).Add(spur);
            }
            return at;
        }

        // (Junctions and depots are strike targets.) A junction or a depot, or a node of 3 or more tracks; never a bend.
        public bool IsTarget(int n) => n >= 0 && n < Nodes.Count && !Nodes[n].bend && NodeCell[n] >= 0
                                       && (Nodes[n].kind == RailNodeDefinition.Junction || Nodes[n].kind == RailNodeDefinition.Depot || Degree[n] >= 3);

        // The bases a node may land supply from for a side, with whether each is across the sea and the cell the side must hold for it (-1
        // none): a port node's (kind port, or at a port or naval base) own base and those serving its cell's coast and its region's across
        // the sea (as LandFronts.Join counts a group's); and the same for each port spurred to it, from the port's cell.
        private IEnumerable<(string Id, bool Across, int Need)> PortsOf(int n, int side, List<Spur> spurs)
        {
            if (NodeCell[n] < 0)
                yield break;
            BaseDefinition own = Nodes[n].baseId == null ? null : _state.Definition.Base(Nodes[n].baseId);
            if (Nodes[n].kind == RailNodeDefinition.Port || own != null && own.kind != BaseKind.AirBase)
            {
                if (own != null && own.kind != BaseKind.AirBase)
                    yield return (own.id, false, -1);
                foreach (var p in CoastPorts(NodeCell[n], side, -1))
                    yield return p;
            }
            foreach (Spur spur in spurs ?? new List<Spur>())
            {
                yield return (spur.BaseId, false, spur.Cell);
                foreach (var p in CoastPorts(spur.Cell, side, spur.Cell))
                    yield return p;
            }
        }

        private IEnumerable<(string Id, bool Across, int Need)> CoastPorts(int i, int side, int need)
        {
            LandCell cell = _f.Map.Cells[i];
            if (!cell.Coast)
                yield break;
            foreach (LandPort port in cell.Ports)
                yield return (port.BaseId, false, need);
            if (_f.RegionOf[i] >= 0)
                foreach (string id in _f.War.regions[_f.RegionOf[i]].PortsOf(_f.Sides[side]))
                    yield return (id, true, need);
        }

        // A node is a source of a side's land supply: a "source" on its own country's ground (its cell's country that side's).
        private bool SourceFor(int n, int side) => Nodes[n].source && NodeCell[n] >= 0 && _f.CountrySide[NodeCell[n]] == side;

        // Each cell's MostCandidates nearest nodes by land (hops through any cells): breadth first from each node, a cell already holding as
        // many nearer ones not passed on.
        private (int[] Node, int[] Hops) Candidates()
        {
            int cells = _f.Map.Cells.Count, most = MostCandidates;
            var node = new int[cells * most];
            var hops = new int[cells * most];
            for (int k = 0; k < node.Length; k++)
                node[k] = -1;
            var queue = new int[cells];
            var seen = new int[cells];
            var dist = new int[cells];
            for (int n = 0; n < Nodes.Count; n++)
            {
                int from = NodeCell[n];
                if (from < 0)
                    continue;
                int stamp = n + 1, head = 0, tail = 0;
                queue[tail++] = from;
                seen[from] = stamp;
                dist[from] = 0;
                while (head < tail)
                {
                    int i = queue[head++];
                    if (!Insert(node, hops, i * most, n, dist[i]))
                        continue;
                    foreach (int x in _f.Next[i])
                        if (seen[x] != stamp)
                        {
                            seen[x] = stamp;
                            dist[x] = dist[i] + 1;
                            queue[tail++] = x;
                        }
                }
            }
            return (node, hops);
        }

        // A node at `d` hops put among a cell's candidates (nearest first); false if it holds as many nearer ones.
        private static bool Insert(int[] node, int[] hops, int at, int n, int d)
        {
            int last = at + MostCandidates - 1;
            if (node[last] >= 0 && hops[last] <= d)
                return false;
            int k = last;
            while (k > at && (node[k - 1] < 0 || hops[k - 1] > d))
            {
                node[k] = node[k - 1];
                hops[k] = hops[k - 1];
                k--;
            }
            node[k] = n;
            hops[k] = d;
            return true;
        }

        // (The tests, the readout) A cell's candidates, nearest first.
        internal IEnumerable<int> CandidatesOf(int i)
        {
            for (int k = i * MostCandidates; k < (i + 1) * MostCandidates && _candNode[k] >= 0; k++)
                yield return _candNode[k];
        }

        // --- Cuts ------------------------------------------------------------------------------------------

        // Invalidate the guest's supply and map caches from visible changes only.
        internal void SharedCutsChanged() => CutVersion++;

        // A node cut by a strike now (or looked at as if: AiTargets).
        public bool IsCut(int n) => n >= 0 && (n == _probe || _state.Fronts.RailCuts.TryGetValue(Nodes[n].id, out DateTime until) && until > _state.Now);

        // When a cut node is repaired (null: not cut).
        public DateTime? RepairedAt(int n) => n >= 0 && _state.Fronts.RailCuts.TryGetValue(Nodes[n].id, out DateTime until) && until > _state.Now ? until : (DateTime?)null;

        // (The tests) A cut taken back at once, as if never made.
        internal void Uncut(string nodeId)
        {
            if (_state.Fronts.RailCuts.Remove(nodeId))
                CutVersion++;
            _state.Fronts.RailClosed.Remove(nodeId);
        }

        // (A hit cuts the node for about 24-48 h before it repairs itself.) A strike that counted on a target: the node cut for
        // a seeded CutMinHours-CutMaxHours from now (by the game, the node and the minute), a node cut already kept cut to the later of the
        // two. When it is repaired; null if it is no target.
        public DateTime? Cut(string nodeId)
        {
            int n = IndexOf(nodeId);
            if (!IsTarget(n))
                return null;
            var rng = new Random(LaneFlow.Seed(LaneFlow.GameSeedOf(_state) + "/rail/" + nodeId + "/" + _state.Now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)));
            DateTime until = _state.Now.AddHours(Math.Round(CutMinHours + rng.NextDouble() * (CutMaxHours - CutMinHours), 1));
            if (_state.Fronts.RailCuts.TryGetValue(nodeId, out DateTime was) && was > until)
                until = was;
            _state.Fronts.RailCuts[nodeId] = until;
            // ((Closed after a hit.) No target for either side until ClosedAfterRepairHours after its repair.)
            DateTime opens = until.AddHours(ClosedAfterRepairHours);
            if (!_state.Fronts.RailClosed.TryGetValue(nodeId, out DateTime closed) || closed < opens)
                _state.Fronts.RailClosed[nodeId] = opens;
            CutVersion++;
            return until;
        }

        // ((Closed after a hit.) When a node that was cut can be struck again, while it can't (null: it can): cut, or within
        // ClosedAfterRepairHours of its repair.)
        public DateTime? ClosedUntil(int n) => n >= 0 && n < Nodes.Count && _state.Fronts.RailClosed.Count > 0
                                               && _state.Fronts.RailClosed.TryGetValue(Nodes[n].id, out DateTime opens) && opens > _state.Now ? opens : (DateTime?)null;

        public bool Closed(int n) => ClosedUntil(n) != null;

        // (Each hour) The cuts run out forgotten (repaired), and the ids that are no node now (an older save, the data changed).
        // (The closures run out forgotten alike.)
        public void Prune()
        {
            if (_state.Fronts.RailClosed.Count > 0)
                foreach (var closed in _state.Fronts.RailClosed.ToList())
                    if (closed.Value <= _state.Now || IndexOf(closed.Key) < 0)
                        _state.Fronts.RailClosed.Remove(closed.Key);
            if (_state.Fronts.RailCuts.Count == 0)
                return;
            foreach (var cut in _state.Fronts.RailCuts.ToList())
                if (cut.Value <= _state.Now || IndexOf(cut.Key) < 0)
                {
                    _state.Fronts.RailCuts.Remove(cut.Key);
                    CutVersion++;
                }
        }

        // --- The rail pieces --------------------------------------------------------------------------------

        // ((Performance first) The pieces again only when a cell the rail stands on changes hands (a node's, a spurred port's: Touched, from
        // LandFronts.SetOwner), a cut comes or goes, the hour turns (the ports' values) or the groups change (made, split or merged:
        // LandFronts.GroupsVersion, which a track's ground splitting is); a cell merely changing hands moves no other cell's group,
        // and keeps the cells' worth kept (Supply).)
        // `relabeled`: the groups brought up to date by the caller (LandFronts.SupplyAt, LandBattle's front supply), not looked at again. The
        // hour worked out again only when the clock moved (the supply's hot path asks it thousands of times an hour).
        private void Ensure(bool relabeled = false)
        {
            if (!relabeled)
                _f.Relabel();
            if (_state.Now != _hourAt)
            {
                _hourAt = _state.Now;
                _hour = _f.HourNow;
            }
            _dirty = false;
            if ((!_previewed || _f.Previewing) && RailVersion == _key.Rail && CutVersion == _key.Cuts &&
                _hour == _key.Hour && _f.GroupsVersion == _key.Groups)
                return;
            _key = (RailVersion, CutVersion, _hour, _f.GroupsVersion);
            _cacheKey++;
            // (A load within the hour the pieces were last counted in, nothing on the rail or the groups changed since (CountStale): the pieces
            // and their worth as they were counted, as in the game kept, whose pieces stand until the hour turns.)
            bool asSaved = !_counted && RailVersion == 0 && CutVersion == 0 && _f.GroupsVersion == 1 && _state.Fronts.RailCountedHour == _hour;
            _previewed = _f.Previewing;
            if (!_previewed) _counted = true;
            for (int s = 0; s < _f.Sides.Length; s++)
                Recount(s, asSaved);
            if (!_f.Previewing) _state.Fronts.RailCountedHour = _hour;
        }

        private bool _counted, _previewed;

        private (DateTime At, int Cells, int Ports, int Bases, int Network, int Lanes, int Flow) _previewKey;

        internal void BeginPreview(CampaignSim sim)
        {
            var key = (_state.Now, _f.OwnerVersion, _f.SupplyRevision, _state.OwnersVersion,
                sim.Lanes.Version, sim.Lanes.Revision, sim.Flow.Revision);
            if (_previewed && _previewKey != key) _key = (-1, -1, int.MinValue, -1);
            _previewKey = key;
        }

        internal void EndPreview()
        {
            // Another paused capture can reuse this preview. The first
            // simulation read must still count and persist its own inputs.
            if (_previewed) _dirty = true;
        }

        // What the last count stood on has changed: the game kept counts again at its next look, so a load must too.
        internal void CountStale() => _state.Fronts.RailCountedHour = 0;

        // (LandFronts, as the groups change; a load's first working out of them, version 1, changes nothing.)
        internal void GroupsChanged()
        {
            if (_f.GroupsVersion > 1)
                CountStale();
        }

        private DateTime _hourAt = DateTime.MinValue;
        private int _hour;
        // ((Performance first) Set as a node's or spurred port's cell changes hands or a cut comes or goes: the supply's hot path then looks
        // at the whole key again (Supply), else only at the clock and the groups.)
        private bool _dirty = true;

        // (LandFronts.SetOwner) Whether the rail stands on a cell (a node's, a track's, a spurred port's); bumped as one changes hands.
        internal bool Watches(int i) => _watched[i];

        internal void Touched()
        {
            RailVersion++;
            _dirty = true;
            CountStale();
        }

        public int RailVersion { get; private set; }

        private bool Usable(int n, int side) => NodeCell[n] >= 0 && _f.Owner[NodeCell[n]] == side && !IsCut(n);

        // ((Full HoI4 rail.) A track between two usable nodes of a side carries its supply while the
        // side holds every cell of its chain; a crossing (a tunnel, a bridge, a ferry: two pieces of land) while both ends are usable; a link
        // over no land, as before, while its ends are in one land group.)
        internal bool Carries(Track track, int side) => Intact(track, side);

        private bool Intact(Track track, int side)
        {
            if (track.Kind != null)
                return true;
            if (track.Cells == null)
                return _f.Comp[NodeCell[track.A]] == _f.Comp[NodeCell[track.B]];
            foreach (int cell in track.Cells)
                if (_f.Owner[cell] != side)
                    return false;
            return true;
        }

        // A side's rail pieces and their worth, and the groups on the rail: holding a node of a network fed for it at the start that is fed
        // now. ((Korea seed 11: Busan and Incheon taken, the ROK's ground left with Daejeon alone) A group of the side's
        // with no fed node left has no port or source on its rail: the fallback, the H rule, as for a network that never had one.)
        private void Recount(int side, bool asSaved = false)
        {
            Recounts++;
            int[] piece = _pieceOf[side];
            List<double> value = _pieceValue[side];
            value.Clear();
            _railed[side].Clear();
            FrontState fronts = _state.Fronts;
            if (asSaved && fronts.RailCounts.TryGetValue(_f.Sides[side], out RailCount saved) && saved.Pieces.Count == Nodes.Count)
            {
                saved.Pieces.CopyTo(piece);
                value.AddRange(saved.Worth);
            }
            else
                CountPieces(side, piece, value);
            if (_probe < 0 && !_f.Previewing)
            {
                if (!fronts.RailCounts.TryGetValue(_f.Sides[side], out RailCount kept))
                    fronts.RailCounts[_f.Sides[side]] = kept = new RailCount();
                kept.Pieces.Clear();
                kept.Pieces.AddRange(piece);
                kept.Worth.Clear();
                kept.Worth.AddRange(value);
            }
            for (int n = 0; n < Nodes.Count; n++)
                if (piece[n] >= 0 && value[piece[n]] > 0 && _staticFeed[Network[n]][side])
                    _railed[side].Add(_f.Comp[NodeCell[n]]);
        }

        private void CountPieces(int side, int[] piece, List<double> value)
        {
            for (int n = 0; n < Nodes.Count; n++)
                piece[n] = -1;
            var stack = new Stack<int>();
            for (int n = 0; n < Nodes.Count; n++)
            {
                if (piece[n] >= 0 || !Usable(n, side))
                    continue;
                int p = value.Count;
                double source = 0, port = 0;
                piece[n] = p;
                stack.Push(n);
                while (stack.Count > 0)
                {
                    int at = stack.Pop();
                    source = Math.Max(source, SourceValue(at, side));
                    port = Math.Max(port, PortValue(at, side));
                    foreach (var (m, link) in NodeNext[at])
                        if (piece[m] < 0 && Usable(m, side) && Intact(Tracks[link], side))
                        {
                            piece[m] = p;
                            stack.Push(m);
                        }
                }
                value.Add(Math.Min(1, source + port));
            }
        }

        // A source node's land supply for a side: its cell's (LandFronts.SourceValue), else its country's on the mainland, an island's own.
        private double SourceValue(int n, int side)
        {
            if (!SourceFor(n, side))
                return 0;
            int i = NodeCell[n];
            if (_f.SourceValue[i] >= 0)
                return _f.SourceValue[i];
            string country = _f.Map.Cells[i].Country;
            return _f.Mainland[i] ? _f.War.LandSupplyOf(country, _f.Sides[side]) : _f.War.Country(country)?.islandSupply ?? 0;
        }

        // A node's best port for a side now (a spurred port's only while the side holds its cell; a base on its own land only if in the
        // node's group, as LandFronts.GroupSupply).
        private double PortValue(int n, int side)
        {
            double best = 0;
            int i = NodeCell[n];
            foreach (var (id, across, need) in _ports[side][n])
                if ((need < 0 || _f.Owner[need] == side) && _f.PortReaches(id, i, across))
                    best = Math.Max(best, _f.PortValue(_f.Sides[side], id));
            return best;
        }

        // --- A cell's supply ---------------------------------------------------------------------------------

        // Whether the rail decides a cell's supply for a side (not the fallback): its group holds a node of a network fed for it.
        internal bool Railed(int i, int side)
        {
            if (!On || side == LandFronts.None || _f.Owner[i] != side)
                return false;
            Ensure();
            return _railed[side].Contains(_f.Comp[i]);
        }

        // What the rail brings a cell of a side (Railed): its fed node's piece's worth, 0 with none; 1 (no cap) when none of its candidates
        // is its side's in its group.
        internal double RailValue(int i, int side)
        {
            Ensure();
            return Feed(i, side).Value;
        }

        // A cell's nearest own node in its group and its best feeding node (-1 none) with the worth it brings, on the pieces as they stand.
        private (int Near, int Fed, double Value) Feed(int i, int side)
        {
            int g = _f.Comp[i], at = i * MostCandidates, near = -1, nearHops = 0, fed = -1;
            double best = 0;
            for (int k = at; k < at + MostCandidates && _candNode[k] >= 0; k++)
            {
                int n = _candNode[k], c = NodeCell[n];
                if (_f.Owner[c] != side || _f.Comp[c] != g)
                    continue;
                int piece = _pieceOf[side][n];
                bool feeds = piece >= 0 && _pieceValue[side][piece] > 0;
                // (A taken dead-end railhead on the enemy's country's ground: no anchor, nothing fed from it.)
                if (!feeds && _f.CountrySide[c] != side)
                    continue;
                if (near < 0)
                {
                    near = n;
                    nearHops = _candHops[k];
                }
                if (_candHops[k] > nearHops + SlackHops)
                    break;
                if (feeds && _pieceValue[side][piece] > best)
                {
                    best = _pieceValue[side][piece];
                    fed = n;
                }
            }
            return near < 0 ? (-1, -1, 1) : (near, fed, best);
        }

        // ((Performance first) The least worth of the nodes that may anchor a side's cell in group `g` (its side's there,
        // fed or on its own country's ground: Feed), kept until the rail's state changes; +inf with none. A group's supply at most this caps
        // none of its cells, so LandBattle's front supply needs no sweep over them (RailAware).)
        // `cells`: only the nodes that are candidates of these cells (CandidatesIn), a cell's feeding nodes being among its own.
        internal double LeastAnchor(int g, int side, List<int> cells)
        {
            Ensure();
            bool[] among = CandidatesIn(cells);
            double least = double.PositiveInfinity;
            for (int n = 0; n < Nodes.Count; n++)
            {
                int c = NodeCell[n];
                if (!among[n] || c < 0 || _f.Owner[c] != side || _f.Comp[c] != g)
                    continue;
                int piece = _pieceOf[side][n];
                double worth = piece >= 0 ? _pieceValue[side][piece] : 0;
                if (worth > 0 || _f.CountrySide[c] == side)
                    least = Math.Min(least, worth);
            }
            return least;
        }

        // The nodes that are candidates of any of `cells` (fixed: worked out once a list, kept by the list and its length).
        private bool[] CandidatesIn(List<int> cells)
        {
            if (_among.TryGetValue(cells, out var kept) && kept.Count == cells.Count)
                return kept.Mask;
            if (_among.Count > 64)
                _among.Clear();
            var mask = new bool[Nodes.Count];
            foreach (int i in cells)
                for (int k = i * MostCandidates; k < (i + 1) * MostCandidates && _candNode[k] >= 0; k++)
                    mask[_candNode[k]] = true;
            _among[cells] = (cells.Count, mask);
            return mask;
        }

        private readonly Dictionary<List<int>, (int Count, bool[] Mask)> _among = new Dictionary<List<int>, (int, bool[])>();

        // A cell's supply for a side over the group's (`group`, the H rule): the rail's at most where it decides. Its callers have brought the
        // groups up to date (LandFronts.SupplyAt, LandBattle.RailAware).
        internal double Supply(int i, int side, double group)
        {
            if (!(group > 0) || side == LandFronts.None || _f.Owner[i] != side)
                return group;
            // ((Performance first) The whole key looked at only when something it holds may have moved: the clock, the groups, a cut or a
            // rail cell changing hands (_dirty).)
            if (_dirty || _state.Now != _hourAt || _f.GroupsVersion != _key.Groups)
                Ensure(relabeled: true);
            // ((Performance first) A cell's rail worth kept until the rail's state changes (Ensure's key): the land war asks it many times an
            // hour. Not on the rail (the fallback): no cap.)
            int[] stamp = _cacheStamp[side];
            if (stamp[i] != _cacheKey)
            {
                stamp[i] = _cacheKey;
                _cache[side][i] = _railed[side].Contains(_f.Comp[i]) ? Feed(i, side).Value : double.PositiveInfinity;
            }
            double rail = _cache[side][i];
            return rail < group ? rail : group;
        }

        private double[][] _cache;
        private int[][] _cacheStamp;
        private int _cacheKey = 1;

        // A cell its group would supply but the rail starves (the readout, the AI).
        internal bool Starved(int i, int side) => Railed(i, side) && _f.GroupSupplyOf(i) > 0 && Feed(i, side).Value <= 0;

        // (The readout, the tests) A side's cell's nearest own node in its group, and the node feeding it (-1: none).
        internal int NearNodeOf(int i, int side)
        {
            Ensure();
            return _f.Owner[i] == side ? Feed(i, side).Near : -1;
        }

        internal int FedNodeOf(int i, int side)
        {
            Ensure();
            return _f.Owner[i] == side ? Feed(i, side).Fed : -1;
        }

        // --- The AI's choice (a pure function of the state) ----------------------------------------------------

        // (It is a naval game in the end; only where it starves a front its side is fighting on.) The enemy's
        // rail targets worth a strike for `sideId`, best first, `most` at most: each an enemy-held target node not cut, whose cut would starve
        // AiLeastStarved or more of the enemy's rail-supplied line cells facing `sideId`'s; ranked by the cells starved, then the id.
        public List<(RailNodeDefinition Node, int Starved)> AiTargets(string sideId, int most)
        {
            var chosen = new List<(RailNodeDefinition, int)>();
            int me = _f.SideIndex(sideId);
            if (!On || me == LandFronts.None || most <= 0)
                return chosen;
            Ensure();
            var found = new List<(int Node, int Starved)>();
            for (int enemy = 0; enemy < _f.Sides.Length; enemy++)
            {
                if (enemy == me)
                    continue;
                // (Its line cells facing us, supplied by the rail now.)
                var line = new List<int>();
                foreach (int i in _f.ContactCells())
                    if (_f.Owner[i] == enemy && FacesSide(i, me) && Railed(i, enemy) && _f.GroupSupplyOf(i) > 0 && Feed(i, enemy).Value > 0)
                        line.Add(i);
                if (line.Count < AiLeastStarved)
                    continue;
                for (int n = 0; n < Nodes.Count; n++)
                {
                    // ((Closed after a hit.) Not one closed: cut lately.)
                    if (!IsTarget(n) || !Usable(n, enemy) || Closed(n))
                        continue;
                    _probe = n;
                    Recount(enemy);
                    int starved = 0;
                    foreach (int i in line)
                        if (StarvedByProbe(i, enemy))
                            starved++;
                    _probe = -1;
                    if (starved >= AiLeastStarved)
                        found.Add((n, starved));
                }
                Recount(enemy);
                _cacheKey++;
            }
            foreach (var (n, starved) in found.OrderByDescending(x => x.Starved).ThenBy(x => Nodes[x.Node].id, StringComparer.Ordinal).Take(most))
                chosen.Add((Nodes[n], starved));
            return chosen;
        }

        // ((Rework G10, the staff's rail orders) As AiTargets, for the fronts being fought only and by front: the enemy's rail targets `candidate` lets through whose cut would
        // starve AiLeastStarved or more of his line cells facing `sideId` on one front of `fought`: each with the front it would starve most and how many cells, the most first. The count
        // is his true line: for ranking only, never to be quoted. Each candidate recounts the rail once, so it is asked at the staff's hourly look at most, cheap tests in `candidate` first.
        public List<(RailNodeDefinition Node, int Index, string Front, int Starved)> TargetsFeeding(string sideId, ICollection<string> fought, Func<int, bool> candidate)
        {
            var found = new List<(RailNodeDefinition Node, int Index, string Front, int Starved)>();
            int me = _f.SideIndex(sideId);
            if (!On || me == LandFronts.None || fought.Count == 0)
                return found;
            Ensure();
            var tally = new Dictionary<int, int>();
            for (int enemy = 0; enemy < _f.Sides.Length; enemy++)
            {
                if (enemy == me)
                    continue;
                var line = new List<int>();
                foreach (int i in _f.ContactCells())
                    if (_f.Owner[i] == enemy && fought.Contains(_f.Keys[_f.KeyOf[i]].Id) && FacesSide(i, me) && Railed(i, enemy) && _f.GroupSupplyOf(i) > 0 && Feed(i, enemy).Value > 0)
                        line.Add(i);
                if (line.Count < AiLeastStarved)
                    continue;
                bool probed = false;
                for (int n = 0; n < Nodes.Count; n++)
                {
                    // ((Closed after a hit.) Not one closed: the staff's rail orders and Ground pounder skip it too.)
                    if (!IsTarget(n) || !Usable(n, enemy) || Closed(n) || !candidate(n))
                        continue;
                    probed = true;
                    _probe = n;
                    Recount(enemy);
                    tally.Clear();
                    foreach (int i in line)
                        if (StarvedByProbe(i, enemy))
                            tally[_f.KeyOf[i]] = tally.TryGetValue(_f.KeyOf[i], out int so) ? so + 1 : 1;
                    _probe = -1;
                    if (tally.Count == 0)
                        continue;
                    var (key, starved) = tally.OrderByDescending(t => t.Value).ThenBy(t => t.Key).Select(t => (t.Key, t.Value)).First();
                    if (starved >= AiLeastStarved)
                        found.Add((Nodes[n], n, _f.Keys[key].Id, starved));
                }
                if (probed)
                {
                    Recount(enemy, asSaved: true);
                    _cacheKey++;
                }
            }
            return found.OrderByDescending(x => x.Starved).ThenBy(x => x.Node.id, StringComparer.Ordinal).ToList();
        }

        // ((With the new start a cut at Oslo was told to starve 12 cells of blue's Oslo fjord pocket, the real cut none) A line cell
        // starved by the probed cut (the pieces recounted with it): its group still on the rail, as Supply reads it, and nothing feeding it. A cut
        // that takes the group's last fed node leaves it no fed node at all: the fallback, the H rule, as a real cut does (Recount).
        private bool StarvedByProbe(int i, int side) => _railed[side].Contains(_f.Comp[i]) && Feed(i, side).Value <= 0;

        private bool FacesSide(int i, int side)
        {
            foreach (int x in _f.Next[i])
                if (_f.Owner[x] == side)
                    return true;
            return false;
        }

        // --- The readout -------------------------------------------------------------------------------------

        // (E.g. "rail cut at Daejeon (14 h)".) Why a side's cells among `cells` are starved by the rail, with how many are:
        // walking the track out from the nodes nearest them (their side's, in their group) through its usable nodes, the first break met: a
        // struck node ("rail cut at Daejeon (14 h)"), a node the enemy holds ("rail cut at Daejeon (held by the enemy)") or a track whose
        // ground split ("rail cut between Seoul and Daejeon (the line overrun)"); null if none is starved.
        public (string Text, int Starved)? CutNote(IEnumerable<int> cells, string sideId)
        {
            int side = _f.SideIndex(sideId);
            if (!On || side == LandFronts.None)
                return null;
            var starved = cells.Where(i => _f.Owner[i] == side && Starved(i, side)).ToList();
            if (starved.Count == 0)
                return null;
            var start = starved.Select(i => Feed(i, side).Near).Where(n => n >= 0).Distinct().OrderBy(n => n).ToList();
            // ((The breaks on the starved ground's edge, the likeliest cause first: a struck node of ours; a track over the enemy's ground to a
            // fed node of ours; a node of our own country's the enemy holds; any other; each kind in the walk's order.)
            var breaks = new List<(int Rank, int Order, string Text)>();
            var seen = new HashSet<int>(start);
            var queue = new Queue<int>(start);
            while (queue.Count > 0)
            {
                int n = queue.Dequeue();
                if (IsCut(n))
                {
                    breaks.Add((0, breaks.Count, $"rail cut at {Nodes[n].name} ({CutState(n, side)})"));
                    continue;
                }
                foreach (var (m, link) in NodeNext[n].OrderBy(x => x.Node))
                {
                    if (NodeCell[m] < 0 || seen.Contains(m))
                        continue;
                    bool ours = _f.Owner[NodeCell[m]] == side;
                    if (ours && IsCut(m))
                        breaks.Add((0, breaks.Count, $"rail cut at {Nodes[m].name} ({CutState(m, side)})"));
                    else if (!ours)
                        breaks.Add((_f.CountrySide[NodeCell[m]] == side ? 2 : 3, breaks.Count, $"rail cut at {Nodes[m].name} ({CutState(m, side)})"));
                    else if (!Intact(Tracks[link], side))
                        breaks.Add((_pieceOf[side][m] >= 0 && _pieceValue[side][_pieceOf[side][m]] > 0 ? 1 : 3, breaks.Count,
                                    $"rail cut between {Nodes[n].name} and {Nodes[m].name} (the line overrun)"));
                    else if (seen.Add(m))
                        queue.Enqueue(m);
                }
            }
            if (breaks.Count > 0)
                return (breaks.OrderBy(b => b.Rank).ThenBy(b => b.Order).First().Text, starved.Count);
            // ((No break met: the ground's own nodes have no port or source left, a lane starved, a spur's port lost.)
            return ("no rail link to a port or source", starved.Count);
        }
        // A cut node's state for a side: "14 h" to repair, "held by the enemy".
        private string CutState(int n, int side) =>
            RepairedAt(n) is DateTime until ? $"{Math.Max(1, Math.Ceiling((until - _state.Now).TotalHours)):0} h" : _f.Owner[NodeCell[n]] != side ? "held by the enemy" : "cut";

        // (The map's tooltip) A node: its name and kind, who holds it, cut and when it is repaired.
        public string Describe(int n)
        {
            RailNodeDefinition node = Nodes[n];
            string kind = node.kind == RailNodeDefinition.City && Degree[n] >= 3 ? "junction" : node.kind;
            string holder = NodeCell[n] < 0 ? "on no land cell" : _state.Definition.Side(_f.SideOf(_f.Owner[NodeCell[n]]) ?? "")?.name ?? "no side";
            string text = $"{node.name} · rail {kind}" + (IsTarget(n) ? " (strike target)" : "") + $"\nHeld by {holder}";
            if (RepairedAt(n) is DateTime until)
                text += $"\nCut by a strike: repaired in {Math.Max(1, Math.Ceiling((until - _state.Now).TotalHours)):0} h";
            // ((Closed after a hit.) Text only: the map draws no closed state.)
            if (IsTarget(n) && ClosedUntil(n) is DateTime opens)
                text += $"\nNo strike target again until {TimeText.At(opens, _state.Now)}";
            return text;
        }
    }
}
