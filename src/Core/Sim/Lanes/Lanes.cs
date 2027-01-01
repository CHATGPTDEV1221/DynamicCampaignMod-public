using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N1) The supply lanes' quality, both sides', by the same rules:
    // - the network (LaneNetwork) drawn at load and again whenever the lanes a campaign has change (a base or depot taken, Invasions.Captured;
    //   the player's choice of depot for a base, at once since F17: LaneFlow.SourceChanged; the AI's, at the next hour). A record
    //   is the water it lies on: one whose segment keeps its id
    //   and its middle within CarryNm stays; any other new segment takes the quality and the cover of the old record of its side whose
    //   middle is nearest within CarryNm (an id can come back over other water: a lane that lost its trunk lays its own segments from 1
    //   again), else it starts at its target (new water: what is known there now); records of segments gone are dropped;
    // - every game hour each segment's quality, 0-100 %, drifts towards its target by DriftPerHour (4 points; presence works
    //   slowly, both ways: a full day on station to tell; leaving doesn't reset it, it drifts back at the same pace);
    // - target = 100 - threats + protection, clamped 0-100, threats as the lane's own side's units know them (SideView.Sensed:
    //   its contacts while the sensor sweep runs, the enemy's too since P1, no cheating; every enemy group with the campaign's fog off),
    //   each within CorridorNm (50 nm) of the segment's line:
    //   - a known enemy submarine SubmarineThreat (30), a known enemy surface group SurfaceThreat (40) (not one known to be a convoy; a
    //     contact fresh as RouteDanger counts it, RouteDanger.KnownHours on the map's time);
    //   - the enemy's airfields: AirfieldThreat (20) in all, however many, when one it holds is within AirfieldReachNm
    //     (200 nm) of the segment: a fixed reach, no look at what is based there (a base's place and holder are known to both sides, so
    //     no fog to keep: what aircraft are there isn't looked at). Aircraft in the air don't count (they only lower quality
    //     through their fields);
    //   - each merchant of the side sunk there in the last SinkingDays (7) SinkingThreat (5) (RecordSinking: a battle's, LaneTraffic), and
    //     (rework N3) each abstract attack there as much times its success, 0-1 (LaneAttrition), told in tonnes;
    // - protection: each of its own warship groups at sea in the corridor GroupProtection (10): a surface group with a carrier,
    //   battleship, cruiser, destroyer, frigate, corvette or fast attack craft in it (Warship: not a convoy, a landing force or
    //   replenishment ships alone, nor submarines); a Cover lane order on the segment cancels up to CoverCancels (50) of its threat (the
    //   model's hook, Cover; (rework N4) a group or patrol aircraft of its side on a Cover lane order on station there, OnStation:
    //   Missions.CoverLane, the AI's CoverLaneTask); (rework N3) the escort level its lanes pay for (LaneAttrition) then cuts the threat
    //   left by LaneAttrition.Cut (Light 30 %, Strong 60 %); on a trunk, the best level of the lanes through it;
    // - states: secure at SecureAt (70) or more, interdicted below InterdictedBelow (30), contested between.
    // The causes and targets aren't saved (LaneSegmentState): weighed again at load, as each hour. Cheap: the threats looked up in the
    // network's sample index (LaneNetwork.Near), the airfields against each segment's middle first.
    internal sealed class Lanes
    {
        public const double CorridorNm = 50, DriftPerHour = 4, SecureAt = 70, InterdictedBelow = 30, SinkingDays = 7, CarryNm = 50;
        public const double SubmarineThreat = 30, SurfaceThreat = 40, AirfieldThreat = 20, AirfieldReachNm = 200, SinkingThreat = 5, GroupProtection = 10, CoverCancels = 50;

        private static readonly HashSet<string> WarshipKinds = new HashSet<string>
            { "Carriers", "Battleships", "Cruisers", "Destroyers", "Frigates and corvettes", "Fast attack craft" };

        // (The band changed with the zoom level) The corridor round a segment's line, as one closed outline on the
        // map: CorridorNm to the left of it going out, a half circle round the end, CorridorNm to the right coming back, a half circle round the
        // start. Longitudes stay continuous with the line's (the date line). What the map's hover shades: LaneLayer.Band.
        internal static List<GeoPoint> CorridorOutline(IReadOnlyList<GeoPoint> points)
        {
            const double capStep = 30;
            var outline = new List<GeoPoint>(points.Count * 2 + 12);
            int last = points.Count - 1;
            double Heading(int i) => GeoPoint.BearingDeg(points[Math.Max(0, i - 1)], points[Math.Min(last, i + 1)]);
            void Add(GeoPoint from, double bearing)
            {
                GeoPoint p = GeoPoint.Offset(from, bearing, CorridorNm);
                outline.Add(new GeoPoint(p.Lat, from.Lon + GeoPoint.Lon180(p.Lon - from.Lon)));
            }
            for (int i = 0; i <= last; i++)
                Add(points[i], Heading(i) - 90);
            for (double turn = capStep; turn < 180; turn += capStep)
                Add(points[last], Heading(last) - 90 + turn);
            for (int i = last; i >= 0; i--)
                Add(points[i], Heading(i) + 90);
            for (double turn = capStep; turn < 180; turn += capStep)
                Add(points[0], Heading(0) + 90 + turn);
            return outline;
        }

        private readonly CampaignState _state;
        private readonly NavGrid _nav;
        private readonly IUnitCatalog _catalog;
        private readonly Func<Mover, ContactKind> _kindOf;

        public LaneNetwork Network { get; private set; }

        // Drawn again (a capture, a depot chosen): the map makes its lines again.
        public int Version { get; private set; }

        // Anything the map shows changed (a quality, a cause, a sinking, a cover, the network): the map looks again. SinkingsRevision:
        // the sinkings alone (the map's crosses).
        public int Revision { get; private set; }
        public int SinkingsRevision { get; private set; }

        // (Rework N3) Called each time the network is drawn again, once its records are kept (set by LaneAttrition: its escort levels moved
        // to the new lanes' keys).
        public Action Rebuilt;

        public Lanes(CampaignState state, NavGrid nav, IUnitCatalog catalog, Func<Mover, ContactKind> kindOf)
        {
            _state = state;
            _nav = nav;
            _catalog = catalog;
            _kindOf = kindOf;
            _state.SeaLanes = _state.SeaLanes ?? new LaneState();
            Rebuild();
            // (A loaded save's causes and targets, not saved, weighed now: its qualities are as saved. (Rework N2) A new
            // campaign's, or an older save's, before the first step: weighed too, and every segment at its target, as the first Update
            // sets them, so the map and the flow don't read 100 % with no causes until then; UpdatedThrough stays unset for that Update.
            // The threats known stay the saved hour's: the map's tooltip alone reads this weighing.)
            Weigh(keepThreats: _state.SeaLanes.ThreatsWeighed);
            if (_state.SeaLanes.UpdatedThrough == default)
                foreach (LaneSegmentState record in _state.SeaLanes.Segments)
                    record.Quality = record.Target;
        }

        public static LaneCondition ConditionOf(double quality) =>
            quality >= SecureAt ? LaneCondition.Secure : quality < InterdictedBelow ? LaneCondition.Interdicted : LaneCondition.Contested;

        public LaneSegmentState StateOf(LaneSegment segment) => StateOf(segment?.Id);

        // Keep the ordered save list authoritative. Slots see live changes and
        // replacement records, even when a replacement has the same ID and count.
        private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);
        private void IndexSegments()
        {
            _slots.Clear();
            var records = _state.SeaLanes.Segments;
            for (int i = 0; i < records.Count; i++) _slots.Add(records[i].Id, i);
        }

        public LaneSegmentState StateOf(string segmentId)
        {
            if (segmentId == null) return null;
            var records = _state.SeaLanes.Segments;
            if (_slots.Count != records.Count) IndexSegments();
            if (_slots.TryGetValue(segmentId, out int slot) && records[slot].Id == segmentId)
                return records[slot];
            // Handle reordered or externally replaced records without trusting a
            // count-only cache. Missing records have no state to synthesize.
            for (int i = 0; i < records.Count; i++)
                if (records[i].Id == segmentId)
                {
                    IndexSegments();
                    return records[i];
                }
            return null;
        }

        // A lane's quality: its weakest segment's (what arrives is held back by it, N2), and that segment.
        public (double Quality, LaneSegment Weakest) QualityOf(SupplyLane lane)
        {
            LaneSegment weakest = null;
            double quality = 100;
            foreach (var segment in lane.Segments)
            {
                double candidate = StateOf(segment)?.Quality ?? 100;
                int comparison = candidate.CompareTo(quality);
                if (weakest == null || comparison < 0 || comparison == 0 && string.CompareOrdinal(segment.Id, weakest.Id) < 0)
                {
                    weakest = segment;
                    quality = candidate;
                }
            }
            return (quality, weakest);
        }

        // --- The network ------------------------------------------------------------------------------------

        // ((Audit H03) A capture (Invasions.Captured) marks the network to be looked at again (MarkDirty). Inside a step (Deferring, set by
        // CampaignSim.Advance) it is drawn again once, as the step ends, and outside one (a battle applied, the tests) at once; either way
        // only if the lanes the campaign wants changed (Settle: its signature): not once for each cell of a front that falls in an hour, nor
        // for a field whose lanes stay the same. What it draws is the same as before at the step's end: the network from the holders then.
        // (So for the rest of a step (a minute) after a capture, what runs later in it (the AI, the Admiralty, the land fronts'
        // supply) still sees the old lanes: a port just taken has no lane of its captor's until the step ends, and a newly hostile field's
        // threat waits for the next hourly weighing. The owner checks (LaneFlow.Work, LaneSupply, OfferLaneRaid) keep that safe. The
        // signature is the lanes' ends alone, as for SetFleetBase and the hourly check: a change that moves no lane's end (only Unreached,
        // read by nothing outside the network) waits for the next rebuild; every capture of a lane's end moves one. A capture that does
        // change the lanes still pays one whole Build (routes, Lay, Rounded, LaneTracks): left for later.)
        private bool _dirty;

        internal bool Deferring { get; set; }

        public void MarkDirty() => _dirty = true;

        // Refresh the native lane renderer without running supply decisions on a guest.
        internal Action PrepareDisplay(List<Multiplayer.MapLayers.Lane> routes, List<Multiplayer.MapLayers.Segment> status,
            List<Multiplayer.MapLayers.Sinking> crosses)
        {
            if (routes.Count > _state.Definition.bases.Count * 2)
                throw new System.IO.InvalidDataException("Too many routes.");
            var network = Network;
            if (network.Lanes.Count != routes.Count || network.Lanes.Where((l, i) => l.FromId != routes[i].From ||
                l.ToId != routes[i].To || l.SideId != routes[i].Side || l.TopUp != routes[i].TopUp).Any())
                network = LaneNetwork.Build(_state, _nav, routes);
            if (network.Lanes.Count != routes.Count || status.Count != network.Segments.Count)
                throw new System.IO.InvalidDataException("Lane network mismatch.");

            var roles = new LaneRole[routes.Count];
            for (int i = 0; i < roles.Length; i++)
            {
                var lane = network.Lanes[i];
                var route = routes[i];
                if (lane.FromId != route.From || lane.ToId != route.To || lane.SideId != route.Side || lane.TopUp != route.TopUp)
                    throw new System.IO.InvalidDataException("Unexpected lane order.");
                roles[i] = route.Role;
            }
            var segments = new List<LaneSegmentState>(status.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in status)
            {
                var segment = network.Segment(entry.Id);
                if (segment == null || !seen.Add(entry.Id)) throw new System.IO.InvalidDataException("Invalid lane segment.");
                var record = new LaneSegmentState { Id = segment.Id, Mid = segment.Mid, SideId = segment.SideId,
                    Quality = entry.Quality, Target = entry.Target };
                record.Causes.AddRange(entry.Causes);
                segments.Add(record);
            }
            var sinkings = crosses.Select(c => new LaneSinking
                { At = new GeoPoint(c.Lat, c.Lon), When = new DateTime(c.Ticks),
                    SideId = c.FriendlyTonnes.HasValue ? _state.PlayerSideId : null, Tonnes = c.FriendlyTonnes ?? 0 }).ToList();

            // Keep the live lists and unchanged network objects used by the map.
            return () =>
            {
                if (Network != network) { Network = network; Version++; }
                for (int i = 0; i < roles.Length; i++) network.Lanes[i].Role = roles[i];
                var lanes = _state.SeaLanes;
                lanes.Segments.Clear();
                lanes.Segments.AddRange(segments);
                IndexSegments();
                lanes.Sinkings.Clear();
                lanes.Sinkings.AddRange(sinkings);
                Revision++;
                SinkingsRevision++;
            };
        }

        // The network drawn again if a capture marked it and the lanes it wants changed; true when it was.
        public bool Settle()
        {
            if (!_dirty)
                return false;
            _dirty = false;
            if (LaneNetwork.SignatureOf(_state) == Network.Signature)
                return false;
            Rebuild();
            return true;
        }

        // The network drawn again from the bases' holders, and the segments' records kept, carried over or begun (see the class).
        public void Rebuild()
        {
            _dirty = false;
            LaneNetwork network = LaneNetwork.Build(_state, _nav);
            Network = network;
            Version++;
            Revision++;
            LaneState lanes = _state.SeaLanes;
            var old = lanes.Segments.ToDictionary(s => s.Id);
            var kept = new List<LaneSegmentState>();
            var fresh = new List<LaneSegmentState>();
            var covered = new SortedSet<string>();
            // ((Rework N4) Old records carried to a segment of another id: the orders on them follow their water, below.)
            var moved = new Dictionary<string, string>();
            // ((Audit L47) The records kept as they are, known first: the orders on one stay on it, never moved to a new segment nearby that
            // took its quality.)
            var keptIds = new HashSet<string>();
            foreach (LaneSegment segment in network.Segments)
                if (old.TryGetValue(segment.Id, out LaneSegmentState stays) && stays.SideId == segment.SideId && GeoPoint.DistanceNm(stays.Mid, segment.Mid) <= CarryNm)
                    keptIds.Add(segment.Id);
            bool changed = false;
            foreach (LaneSegment segment in network.Segments)
            {
                // (The same id over the same water: the same record. An id over other water is a new segment.)
                if (old.TryGetValue(segment.Id, out LaneSegmentState same) && same.SideId == segment.SideId && GeoPoint.DistanceNm(same.Mid, segment.Mid) <= CarryNm)
                {
                    if (lanes.Covered.Contains(same.Id))
                        covered.Add(segment.Id);
                    same.Mid = segment.Mid;
                    kept.Add(same);
                    continue;
                }
                changed = true;
                // (Over the same water as a record of the old network: its quality and cover go on.)
                LaneSegmentState was = lanes.Segments.Where(s => s.SideId == segment.SideId && GeoPoint.DistanceNm(s.Mid, segment.Mid) <= CarryNm)
                    .OrderBy(s => GeoPoint.DistanceNm(s.Mid, segment.Mid)).ThenBy(s => s.Id, StringComparer.Ordinal).FirstOrDefault();
                var record = new LaneSegmentState { Id = segment.Id, SideId = segment.SideId, Mid = segment.Mid, Quality = was?.Quality ?? 100, Target = was?.Target ?? 100 };
                if (was != null && lanes.Covered.Contains(was.Id))
                    covered.Add(segment.Id);
                if (was != null && was.Id != segment.Id && !keptIds.Contains(was.Id) && !moved.ContainsKey(was.Id))
                    moved[was.Id] = segment.Id;
                if (was == null)
                    fresh.Add(record);
                kept.Add(record);
            }
            changed |= kept.Count != lanes.Segments.Count;
            lanes.Segments.Clear();
            lanes.Segments.AddRange(kept);
            IndexSegments();
            lanes.Covered.Clear();
            lanes.Covered.UnionWith(covered);
            // ((Rework N4) The Cover lane orders (the groups' and flights' missions, the AI's cover tasks, the Admiralty's Cover lane orders,
            // the AI's segments let go) on a segment whose water now lies on another follow it. One whose water is gone
            // ends at its next look: its id gone from the network, or now on other water (its old record further than CarryNm from the new
            // segment of that id): it is given an id no segment has (GoneId).)
            foreach (LaneSegmentState record in old.Values)
                if (!moved.ContainsKey(record.Id) && network.Segment(record.Id) is LaneSegment now && GeoPoint.DistanceNm(record.Mid, now.Mid) > CarryNm)
                    moved[record.Id] = GoneId(record.Id);
            if (moved.Count > 0)
            {
                string Moved(string id) => id != null && moved.TryGetValue(id, out string to) ? to : id;
                foreach (SideAiState ai in _state.AiSides.Values)
                    foreach (var released in ai.CoverReleased.Where(r => moved.ContainsKey(r.Key)).ToList())
                    {
                        ai.CoverReleased.Remove(released.Key);
                        if (network.Segment(Moved(released.Key)) != null)
                            ai.CoverReleased[Moved(released.Key)] = released.Value;
                    }
                foreach (Mover mover in _state.TaskForces.Cast<Mover>().Concat(_state.Flights).Where(m => m.Mission?.SegmentId != null))
                    mover.Mission.SegmentId = Moved(mover.Mission.SegmentId);
                foreach (ReliefStation station in _state.ReliefStations.Where(s => s.Mission?.SegmentId != null))
                    station.Mission.SegmentId = Moved(station.Mission.SegmentId);
                foreach (CoverLaneTask task in _state.AiSides.Values.SelectMany(a => a.Tasks).OfType<CoverLaneTask>())
                    task.SegmentId = Moved(task.SegmentId);
                foreach (AdmiraltyOrder order in _state.AdmiraltyOrders.Where(o => o.SegmentId != null))
                    order.SegmentId = Moved(order.SegmentId);
                // ((Audit M14) The attacks of an attack hour still waiting (LaneAttrition.RunDue) follow their water too; one whose
                // water is gone looks again for its nearest segment when it is made.)
                foreach (LaneAttackDue due in lanes.AttacksDue)
                    due.SegmentId = Moved(due.SegmentId);
            }
            // ((Rework N3) What hangs on the lanes' keys follows them before the network is weighed: the escort levels, LaneAttrition.Tidy.)
            Rebuilt?.Invoke();
            // (Weighed at once when the network changed in play, so the new segments have their causes.)
            if (changed && lanes.UpdatedThrough != default)
            {
                Weigh();
                foreach (LaneSegmentState record in fresh)
                    record.Quality = record.Target;
            }
        }

        // (Rework N4) The id an order on a segment whose water is gone takes: no segment has it, so the order ends (Rebuild).
        public static string GoneId(string id) => "gone:" + id;

        // --- Each hour ------------------------------------------------------------------------------------

        private static DateTime Hour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

        // Once a game hour (CampaignSim's step): the network again if its lanes changed, the causes weighed, the qualities drifted for the
        // hours gone by. The first time (a new campaign, or an older save), every segment at its target: the war's lanes as they stand.
        public void Update()
        {
            // ((Audit H03) Captures a failed step left marked: the network drawn again for them if their lanes changed.)
            Settle();
            LaneState lanes = _state.SeaLanes;
            DateTime hour = Hour(_state.Now);
            if (lanes.UpdatedThrough == default)
            {
                lanes.UpdatedThrough = hour;
                Weigh();
                foreach (LaneSegmentState record in lanes.Segments)
                    record.Quality = record.Target;
                Revision++;
                return;
            }
            if (hour <= lanes.UpdatedThrough)
                return;
            double hours = (hour - lanes.UpdatedThrough).TotalHours;
            lanes.UpdatedThrough = hour;
            if (LaneNetwork.SignatureOf(_state) != Network.Signature)
                Rebuild();
            if (lanes.Sinkings.RemoveAll(s => (_state.Now - s.When).TotalDays > SinkingDays) > 0)
                SinkingsRevision++;
            Weigh();
            foreach (LaneSegmentState record in lanes.Segments)
            {
                double step = DriftPerHour * hours, gap = record.Target - record.Quality;
                record.Quality = Math.Abs(gap) <= step ? record.Target : record.Quality + Math.Sign(gap) * step;
            }
            Revision++;
        }

        // A surface group of warships (see the class): what protects a lane by its presence.
        internal bool Warship(TaskForce group) =>
            group.Convoy == null && group.Ships.Any(s => !Replenishment.Carrier(_state.Definition, s.UnitIni)
                                                         && WarshipKinds.Contains(UnitCategories.OfShip(_catalog.Ship(s.UnitIni)?.TypeAbbr)));

        // Every segment's causes and target, from what its side knows now.
        private void Weigh(bool keepThreats = false)
        {
            var causes = _state.SeaLanes.Segments.ToDictionary(s => s.Id, s => s.Causes);
            foreach (List<LaneCause> list in causes.Values)
                list.Clear();
            void Add(LaneSegment segment, LaneCauseKind kind, string text, double points)
            {
                if (causes.TryGetValue(segment.Id, out List<LaneCause> list))
                    list.Add(new LaneCause { Kind = kind, Text = text, Points = points });
            }
            // ((Rework P1: the causes shown on the enemy's lanes stay what its units detected, so the lanes layer does not print the enemy's
            // knowledge) Every side's causes from its units' picture, its contacts, while the sweep runs (Intel/Knowledge.SensorsSweep), not
            // from the truth its plan reads: the lanes layer and panel show the enemy's lanes too. The enemy's lane watch decides on its own
            // view's enemies as well (Commander.LaneWatch), which are the truth.)
            Dictionary<string, string> fieldCauses = FieldCauses();
            foreach (SideDefinition side in _state.Definition.sides)
            {
                if (!Network.SegmentsOf(side.id).Any())
                    continue;
                SideView view = SideView.Sensed(_state, side.id, _kindOf);
                foreach (KnownEnemy enemy in view.Enemies)
                {
                    double hours = (_state.Now - enemy.Seen).TotalHours * Contact.MapFactor(enemy.Kind);
                    if (enemy.Kind == ContactKind.Air || hours > RouteDanger.KnownHours)
                        continue;
                    if (enemy.Kind == ContactKind.Surface && enemy.Identified && _state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId)?.Convoy != null)
                        continue;
                    bool sub = enemy.Kind == ContactKind.Submarine;
                    string text = sub ? "Submarine contact" : $"Surface group contact, {Math.Max(1, enemy.Count)} ship{(enemy.Count == 1 ? "" : "s")}";
                    foreach (LaneSegment segment in Network.Near(side.id, enemy.Position, CorridorNm + LaneNetwork.SampleNm / 2))
                        Add(segment, sub ? LaneCauseKind.Submarine : LaneCauseKind.SurfaceGroup, text, sub ? -SubmarineThreat : -SurfaceThreat);
                }
                // The enemy's airfields within AirfieldReachNm: one cause, AirfieldThreat in all, naming the nearest. ((Audit L01)
                // Worked out only when the network or a base's holder changed: FieldCauses.)
                foreach (LaneSegment segment in Network.SegmentsOf(side.id))
                    if (fieldCauses.TryGetValue(segment.Id, out string near))
                        Add(segment, LaneCauseKind.Airfield, near, -AirfieldThreat);
                foreach (var group in _state.SeaLanes.Sinkings.Where(s => s.SideId == side.id && (_state.Now - s.When).TotalDays <= SinkingDays)
                             .Select(s => (Sinking: s, Segment: Network.Nearest(side.id, s.At, CorridorNm + LaneNetwork.SampleNm / 2)))
                             .Where(x => x.Segment != null).GroupBy(x => x.Segment))
                {
                    // ((Rework N3) In tonnes: "About 6,000 t of shipping sunk in 7 days"; sinkings with no tonnes (an older save's, a
                    // test's) by their merchants.)
                    double tonnes = group.Sum(x => x.Sinking.Tonnes), weight = group.Sum(x => x.Sinking.Weight);
                    int merchants = group.Sum(x => x.Sinking.Merchants);
                    Add(group.Key, LaneCauseKind.Sinking, tonnes > 0 ? $"About {AboutTonnes(tonnes)} of shipping sunk in {SinkingDays:0} days"
                        : $"{merchants} merchant{(merchants == 1 ? "" : "s")} sunk in {SinkingDays:0} days", -SinkingThreat * weight);
                }
                foreach (TaskForce group in _state.TaskForces.Where(t => t.SideId == side.id && t.AtSea && t.Ships.Count > 0 && _kindOf(t) == ContactKind.Surface && Warship(t))
                             .OrderBy(t => t.Id))
                    foreach (LaneSegment segment in Network.Near(side.id, group.Position, CorridorNm + LaneNetwork.SampleNm / 2))
                        Add(segment, LaneCauseKind.Escort, $"{group.Name} in the corridor", GroupProtection);
            }
            // ((Rework N4) The Cover lane orders on station: their segments, and the group or flight named.)
            var onStation = new Dictionary<string, string>();
            foreach (Mover mover in _state.TaskForces.Cast<Mover>().Concat(_state.Flights).Where(m => m.Mission?.SegmentId != null).OrderBy(m => m.Id))
                if (!onStation.ContainsKey(mover.Mission.SegmentId) && OnStation(mover))
                    onStation[mover.Mission.SegmentId] = mover.Name;
            foreach (LaneSegmentState record in _state.SeaLanes.Segments)
            {
                double threat = -record.Causes.Where(c => c.Points < 0).Sum(c => c.Points);
                bool ordered = onStation.TryGetValue(record.Id, out string by);
                if ((ordered || _state.SeaLanes.Covered.Contains(record.Id)) && threat > 0)
                {
                    double cancelled = Math.Min(CoverCancels, threat);
                    record.Causes.Add(new LaneCause { Kind = LaneCauseKind.Cover, Text = ordered ? $"Cover lane order: {by}" : "Cover lane order", Points = cancelled });
                    threat -= cancelled;
                }
                // ((Rework N3) The escorts its lanes pay for cut what threat is left: LaneAttrition.Cut of it, the best level of the lanes through it.)
                EscortLevel level = LaneAttrition.LevelOf(_state, Network.Segment(record.Id));
                if (level != EscortLevel.None && threat > 0)
                    record.Causes.Add(new LaneCause { Kind = LaneCauseKind.EscortLevel, Text = $"{level} escorts on the lane: threat cut {LaneAttrition.Cut(level) * 100:0} %",
                                                      Points = LaneAttrition.Cut(level) * threat });
                record.Target = Math.Max(0, Math.Min(100, 100 + record.Causes.Sum(c => c.Points)));
                if (!keepThreats)
                {
                    record.SubmarineKnown = record.Causes.Any(c => c.Kind == LaneCauseKind.Submarine);
                    record.SurfaceKnown = record.Causes.Any(c => c.Kind == LaneCauseKind.SurfaceGroup);
                }
            }
            _state.SeaLanes.ThreatsWeighed = true;
        }

        // ((Audit L01) The airfield cause of every segment that has one (by segment id: its text), kept while the network (Version) and the
        // bases' holders (OwnersStamp) are as they were: a base's place and holder are all it reads.)
        private readonly Dictionary<string, string> _fieldCauses = new Dictionary<string, string>();
        private readonly OwnersStamp _fieldOwners = new OwnersStamp();
        private int _fieldVersion = -1, _fieldRevision = -1;

        private Dictionary<string, string> FieldCauses()
        {
            int revision = _fieldOwners.Of(_state);
            if (_fieldVersion == Version && _fieldRevision == revision)
                return _fieldCauses;
            _fieldVersion = Version;
            _fieldRevision = revision;
            _fieldCauses.Clear();
            foreach (SideDefinition side in _state.Definition.sides)
            {
                List<(BaseDefinition Field, GeoPoint At)> fields = _state.Definition.bases
                    .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) is string holder && holder != side.id)
                    .Select(b => (b, _state.Position(b))).ToList();
                foreach (LaneSegment segment in Network.SegmentsOf(side.id))
                {
                    var within = fields.Select(f => (f.Field, Nm: segment.DistanceNm(f.At, AirfieldReachNm))).Where(f => f.Nm <= AirfieldReachNm)
                        .OrderBy(f => f.Nm).ThenBy(f => f.Field.id, StringComparer.Ordinal).ToList();
                    if (within.Count > 0)
                        _fieldCauses[segment.Id] = $"Within {AirfieldReachNm:0} nm of {within[0].Field.name}"
                                                   + (within.Count > 1 ? $" and {within.Count - 1} other enemy airfield{(within.Count == 2 ? "" : "s")}" : "");
                }
            }
            return _fieldCauses;
        }

        // --- Sinkings and cover -----------------------------------------------------------------------------

        // Shipping of a side sunk on its lanes (N3: merchants in a battle, LaneTraffic; an abstract attack's success, LaneAttrition): it counts
        // against the side's segment nearest it for SinkingDays, from the next hour's weighing, and the map shows a cross there. ((Rework N3)
        // `tonnes`: what it cost the pool, for the tooltip; `attack`: an abstract attack's success, 0-1 after the escorts' cut, no merchants.)
        public void RecordSinking(string sideId, GeoPoint at, DateTime when, int merchants = 1, double tonnes = 0, double attack = 0)
        {
            if (merchants <= 0 && !(attack > 0))
                return;
            _state.SeaLanes.Sinkings.Add(new LaneSinking { SideId = sideId, At = at, When = when, Merchants = Math.Max(0, merchants), Attack = Math.Max(0, attack), Tonnes = tonnes });
            SinkingsRevision++;
            Revision++;
        }

        public void RecordSinking(LaneSegment segment, DateTime when, int merchants = 1) => RecordSinking(segment.SideId, segment.Mid, when, merchants);

        // "6,000 t": to the nearest hundred (below a hundred, the nearest tonne).
        public static string AboutTonnes(double tonnes) =>
            (tonnes >= 100 ? Math.Round(tonnes / 100) * 100 : Math.Round(tonnes)).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " t";

        // A marker is still visible exactly seven days after the sinking.
        // The sea publisher and the renderer each cache their own picture.
        internal sealed class SinkingWindow
        {
            private long _last, _through = long.MaxValue;
            public bool Changed(DateTime now)
            {
                bool changed = now.Ticks < _last || now.Ticks > _through;
                _last = now.Ticks;
                return changed;
            }

            public void Reset(DateTime now)
            {
                _last = now.Ticks;
                _through = long.MaxValue;
            }

            public void Include(DateTime when) =>
                _through = Math.Min(_through, when.Ticks + (long)SinkingDays * TimeSpan.TicksPerDay);
        }

        // The merchants sunk within SinkingDays (the map's crosses).
        public IEnumerable<LaneSinking> RecentSinkings() => _state.SeaLanes.Sinkings.Where(s => (_state.Now - s.When).TotalDays <= SinkingDays);

        // A Cover lane order on a segment, or off it, with no group (the model's hook, kept for the tests; (rework N4) the orders are the
        // groups' and flights' missions, OnStation). Counted from the next weighing.
        public void Cover(string segmentId, bool on)
        {
            if (on && Network.Segment(segmentId) != null)
                _state.SeaLanes.Covered.Add(segmentId);
            else if (!on)
                _state.SeaLanes.Covered.Remove(segmentId);
            Revision++;
        }

        public bool IsCovered(string segmentId) => _state.SeaLanes.Covered.Contains(segmentId);

        // (Rework N4, section 8a: "a Cover lane order (TFs, patrol aircraft) makes them count fully") A group or flight of the segment's side
        // whose order covers it (GroupMission.SegmentId: Missions.CoverLane) and that is on station now: a warship group (Warship) at sea, or
        // a patrol aircraft (PatrolAircraft) on its search there, in the segment's corridor (CorridorNm). Its effect is felt through the
        // drift (DriftPerHour: about a day to tell); it ends when the group leaves, the order with it (a course, another mission,
        // port: Missions).
        public bool OnStation(Mover mover)
        {
            GroupMission m = mover?.Mission;
            if (m?.SegmentId == null || !(Network.Segment(m.SegmentId) is LaneSegment segment) || segment.SideId != mover.SideId)
                return false;
            bool fit = mover is TaskForce group ? m.Kind == MissionKind.CoverLane && group.AtSea && group.Ships.Count > 0 && Warship(group)
                : mover is Flight flight && m.Kind == MissionKind.Search && !flight.Returning && PatrolAircraft(_catalog, flight.UnitIni);
            return fit && segment.DistanceNm(mover.Position, CorridorNm) <= CorridorNm;
        }

        // The group or flight on a Cover lane order on station on a segment (the first by id), or null.
        public Mover CoveredBy(string segmentId) =>
            _state.TaskForces.Cast<Mover>().Concat(_state.Flights).Where(m => m.Mission?.SegmentId == segmentId).OrderBy(m => m.Id).FirstOrDefault(OnStation);

        // A patrol aircraft (the MPA or ASW role: a P-3, an S-3, an Il-38; not a helicopter), which may cover a lane (Missions.CoverLane).
        public static bool PatrolAircraft(IUnitCatalog catalog, string unitIni) =>
            catalog.Aircraft(unitIni) is AircraftSpec spec && !spec.Helicopter
            && spec.Roles.Any(r => r.Equals("MPA", StringComparison.OrdinalIgnoreCase) || r.Equals("ASW", StringComparison.OrdinalIgnoreCase));

        // (The fog) A segment's causes as `viewer` may see them: all of its own side's; of the enemy's, only those it knows as well: the
        // airfields near it (its own: their places are known to both sides) and the enemy's merchants it sank. Not what the enemy knows of
        // its groups (its contacts), nor the enemy's own groups and orders there (where they are). The percentage and the state are shown
        // for both sides.
        public static IEnumerable<LaneCause> FogSafe(LaneSegmentState record, string viewer) =>
            record.SideId == viewer ? record.Causes : record.Causes.Where(c => c.Kind == LaneCauseKind.Airfield || c.Kind == LaneCauseKind.Sinking);
    }

    internal enum LaneCondition
    {
        Interdicted,
        Contested,
        Secure,
    }
}
