using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N3) Attrition on the supply lanes, both sides by the same rules,
    // classic rules too (the war will aside):
    // - Escorts, bought in points: each lane None (free, the default), Light (LightCost, 2 a day) or Strong (StrongCost, 5 a day),
    //   changed at any time (SetEscortLevel: a level raised pays the day's difference at once, a level lowered gives nothing back), paid for
    //   each new day at midnight from the side's points (PayEscorts); a side that can't pay has its lanes' levels dropped one step at a time,
    //   the dearest first, until it can, and is told. The level needs no ships on the map. It sets the tonnage the attacks below sink
    //   (LaneFlow.AttackShareOf: None 0.125 %, Light 0.0625 %, Strong 0.025 % of the need since 1.0.3), and cuts the lane's quality loss by Cut (Light 30 %,
    //   Strong 60 %: Lanes, the threat left on each of its segments after a Cover order, attacks' marks among it). On a trunk segment, shared by several lanes, the best level of the lanes through it counts (LevelOf): the escorts one
    //   lane pays for sail through the water it shares with the others. (Rework N4) The AI sets its own through
    //   SetEscortLevel too, at the same costs, a share of its income at most (Commander.LaneWatch).
    // - Abstract attacks: every AttackHours (6, at 00, 06, 12 and 18) each enemy submarine group and surface group of warships at
    //   sea (Lanes.Warship; not a convoy, nor aircraft: they only lower quality through their airfields) within the corridor of one of
    //   a side's segments (Lanes.CorridorNm, 50 nm), seen or not, attacks the traffic there: the nearest such segment, against
    //   a notional target of AttackMerchants (3) of the lane's merchant classes through the auto-resolve (AutoResolve.Resolve: the full
    //   engine, detection and breaking off; the target SubmarineStartNm or SurfaceStartNm off, seeded by the game, the group and the hour).
    //   (Attacks affect tonnage, with no ships in the abstract convoys, apart from real battles) The exchange gives only how well
    //   it went, a success 0-1 (the share of the target it sank); the loss is tonnage: success x ShareOf(the segment's escort level) of the
    //   side's need (amended, a quarter of it since 1.0.3: LaneFlow.AttackShareOf, None 0.125 %, Light 0.0625 %, Strong
    //   0.025 %), off the pool (LaneFlow.SinkTonnage),
    //   and on the segment for 7 days as SinkingThreat times that success (Lanes.RecordSinking; the escorts' quality Cut applied once
    //   there, by Lanes' EscortLevel cause on the segment's whole threat). No merchant is counted of it anywhere. It fires nothing out of
    //   its magazines (an abstraction of the threat it is, not a battle) and takes no harm. The lane's side is told in a routine line
    //   ("USS Sturgeon sank about 6,000 t of shipping on the Yokosuka–Chinhae lane, 40 nm from Tsushima"), and once a day in one notice of
    //   the day's attacks lane by lane (TellDay, LaneState.AttacksToday); the attacker named only if the side had it identified before,
    //   else "an unknown submarine"; the attacker becomes a datum for it (Detection.Datum), which the lane's quality then counts as a known
    //   threat. The attacker's side is told what it sank, a routine line. A unit on a lane never starts a
    //   battle against the traffic by itself: the traffic is no mover on the map; it meets warships only in the battles that happen
    //   anyway (LaneTraffic).
    // - War will: -1 a day for each of the side's lanes whose weakest segment is under Lanes.InterdictedBelow (30 %), no cap
    //   (a weakest segment shared by several such lanes once: CountInterdicted):
    //   each lane's hours under it counted every hour, charged at the day's close as hours / 24 (WarWill.LaneInterdicted), its cause the
    //   lanes by name. Both sides see every lane's quality: the enemy's change is known to us as it is.
    internal sealed class LaneAttrition
    {
        public const double AttackHours = 6, LightCut = 0.3, StrongCut = 0.6, SubmarineStartNm = 12, SurfaceStartNm = 25;
        public const int LightCost = 2, StrongCost = 5, AttackMerchants = 3;
        public const string DatumSource = "an attack on our lane traffic";

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Lanes _lanes;
        private readonly LaneFlow _flow;
        private readonly Supply _supply;
        private readonly Detection _detection;

        // How an attack is settled (the tests may set their own): AutoResolve.Resolve of the plan with the seed.
        public Func<BattlePlan, int, AutoResolve.Outcome> Resolver;

        // An attack made (the tests, the probes; (rework N4) the Admiralty's interdictions on lane traffic, Admiralty.OnLaneAttack).
        public event Action<LaneAttack> Attacked;

        // (Rework N4) Points paid for escorts, by side (a level raised, a day paid): the probes.
        public event Action<string, int> Paid;

        // What a fully successful attack sinks at an escort level, a share of the side's need: LaneFlow.AttackShareOf (the probes may try others).
        public Func<EscortLevel, double> ShareOf = LaneFlow.AttackShareOf;

        public LaneAttrition(CampaignState state, IUnitCatalog catalog, Lanes lanes, LaneFlow flow, Supply supply, Detection detection)
        {
            _state = state;
            _catalog = catalog;
            _lanes = lanes;
            _flow = flow;
            _supply = supply;
            _detection = detection;
            Resolver = (plan, seed) => AutoResolve.Resolve(plan, _catalog, seed);
            // (The levels follow their lanes whenever the network is drawn again, not only at midnight.)
            _lanes.Rebuilt = Tidy;
            Tidy();
        }

        private LaneState Data => _state.SeaLanes;

        private string GameSeed => LaneFlow.GameSeedOf(_state);

        // --- Escort levels --------------------------------------------------------------------------------------

        public static double Cut(EscortLevel level) => level == EscortLevel.Strong ? StrongCut : level == EscortLevel.Light ? LightCut : 0;

        public static int CostOf(EscortLevel level) => level == EscortLevel.Strong ? StrongCost : level == EscortLevel.Light ? LightCost : 0;

        // A lane's level: what its holder set (None unless set, or set by the side that held it before).
        public static EscortLevel LevelOf(CampaignState state, SupplyLane lane) =>
            lane != null && state.SeaLanes.Escorts.TryGetValue(lane.Key, out LaneEscort escort) && escort.SideId == lane.SideId ? escort.Level : EscortLevel.None;

        // A segment's: the best of the lanes through it (see the class).
        // ((Audit L01) A plain loop: asked for every segment each hour.)
        public static EscortLevel LevelOf(CampaignState state, LaneSegment segment)
        {
            EscortLevel best = EscortLevel.None;
            if (segment != null)
                foreach (SupplyLane lane in segment.Lanes)
                {
                    EscortLevel level = LevelOf(state, lane);
                    if (level > best)
                        best = level;
                }
            return best;
        }

        // (N6's panel) A lane's level by its key ("depot>base"); None for a lane the network hasn't.
        public EscortLevel GetEscortLevel(string laneKey) => LevelOf(_state, _lanes.Network.Lane(laneKey));

        // What a side's escorts cost a day, in points.
        public int DailyCostOf(string sideId) => _lanes.Network.LanesOf(sideId).Where(l => !Free(l)).Sum(l => CostOf(LevelOf(_state, l)));

        // The lanes whose escorts are paid for, for the panel's line (a commander's free escorts aren't the player's).
        public int PaidLanesOf(string sideId) => _lanes.Network.LanesOf(sideId).Count(l => !Free(l) && LevelOf(_state, l) != EscortLevel.None);

        // ((Rework G9: only the player has credits) In Career, a lane belonging to a sector outside the player's post
        // (the sector of the base it supplies) is its sector commander's to escort, at no cost to him or to anyone. One he set himself is his
        // to pay (an air base post's lane into its own field: he can set that, the sector isn't his).)
        // ((1.0.1, game master takeover, package 6, rows 47 and 49) A lane of a side the game master owns (AI.Rhythm.OwnsSide): its escorts are set
        // by rule and cost nothing (Commander.FreeEscorts), never paid at midnight.)
        public bool Free(SupplyLane lane)
        {
            if (lane != null && !_state.IsPlayerSide(lane.SideId) && AI.Rhythm.OwnsSide(_state, lane.SideId))
                return true;
            CommandTree tree = _state.Command;
            if (!Career.On(_state) || tree?.HasPost != true || !_state.IsPlayerSide(lane.SideId))
                return false;
            // (His own, while he still holds the base: moved to another post, it is its sector commander's again.)
            if (tree.EscortsSetByPlayer.Contains(lane.Key) && Career.CommandsBase(_state, lane.ToId))
                return false;
            return !(tree.NodeOfBase(lane.ToId) is CommandNode node && tree.SectorOf(node) is CommandNode sector && tree.Inside(sector));
        }

        // A lane's level set, for its holder: raised, the day's difference paid at once (refused without the points); lowered, nothing back.
        // Counted from the next weighing (Lanes, each hour) and the next attack. Null, or why not. ((Rework G9) `free`: a commander outside the
        // player's post setting it, Free.)
        public string SetEscortLevel(string laneKey, EscortLevel level, bool free = false)
        {
            SupplyLane lane = _lanes.Network.Lane(laneKey);
            if (lane == null)
                return "No such lane.";
            EscortLevel was = LevelOf(_state, lane);
            if (level == was)
                return null;
            int extra = free ? 0 : CostOf(level) - CostOf(was);
            if (extra > 0)
            {
                if (_state.PointsOf(lane.SideId) < extra)
                    return $"Not enough points: {extra} needed for today.";
                _state.Points[lane.SideId] = _state.PointsOf(lane.SideId) - extra;
                Paid?.Invoke(lane.SideId, extra);
            }
            if (level == EscortLevel.None)
                Data.Escorts.Remove(lane.Key);
            else
                Data.Escorts[lane.Key] = new LaneEscort { SideId = lane.SideId, Level = level };
            if (!free)
                _state.Tell(lane.SideId, level == EscortLevel.None ? $"Escorts on the {lane.Name} lane stood down."
                                         : $"{level} escorts on the {lane.Name} lane: {CostOf(level)} points a day{(extra > 0 ? $", {extra} paid for today" : "")}.",
                    MessageKind.Supply, MessageLevel.Routine);
            return null;
        }

        // A new day's escorts paid from the side's points (see the class); a level the side can't pay for dropped, the dearest first (then by
        // key), and the side told.
        private void PayEscorts(string sideId)
        {
            List<SupplyLane> lanes = _lanes.Network.LanesOf(sideId).Where(l => LevelOf(_state, l) != EscortLevel.None && !Free(l)).OrderBy(l => l.Key, StringComparer.Ordinal).ToList();
            if (lanes.Count == 0)
                return;
            int cost = lanes.Sum(l => CostOf(LevelOf(_state, l)));
            var dropped = new List<SupplyLane>();
            while (cost > 0 && cost > _state.PointsOf(sideId))
            {
                SupplyLane dearest = lanes.Where(l => LevelOf(_state, l) != EscortLevel.None).OrderByDescending(l => LevelOf(_state, l)).ThenBy(l => l.Key, StringComparer.Ordinal).First();
                EscortLevel lower = LevelOf(_state, dearest) - 1;
                if (lower == EscortLevel.None)
                    Data.Escorts.Remove(dearest.Key);
                else
                    Data.Escorts[dearest.Key].Level = lower;
                if (!dropped.Contains(dearest))
                    dropped.Add(dearest);
                cost = lanes.Sum(l => CostOf(LevelOf(_state, l)));
            }
            _state.Points[sideId] = _state.PointsOf(sideId) - cost;
            if (cost > 0)
                Paid?.Invoke(sideId, cost);
            if (dropped.Count > 0)
                _state.Tell(sideId, $"Not enough points for the lanes' escorts: {Story.Join(dropped.Select(l => $"{l.Name} down to {LevelOf(_state, l)}"))}. "
                                    + $"Escorts cost {cost} point{(cost == 1 ? "" : "s")} a day now.", MessageKind.Supply, MessageLevel.Notice);
        }

        // Levels whose lane is gone from the network (a base or depot taken, another depot chosen): moved to the side's lane into the same
        // base if it has one (a new depot), else dropped. Each time the network is drawn again (Lanes.Rebuilt), before it is weighed.
        private void Tidy()
        {
            foreach (var entry in Data.Escorts.OrderBy(e => e.Key, StringComparer.Ordinal).ToList())
            {
                SupplyLane lane = _lanes.Network.Lane(entry.Key);
                if (lane != null && lane.SideId == entry.Value.SideId)
                    continue;
                Data.Escorts.Remove(entry.Key);
                string to = entry.Key.Substring(entry.Key.IndexOf('>') + 1);
                SupplyLane now = _lanes.Network.LanesOf(entry.Value.SideId).FirstOrDefault(l => l.ToId == to);
                if (now != null && !Data.Escorts.ContainsKey(now.Key))
                    Data.Escorts[now.Key] = entry.Value;
            }
        }

        // --- Each step --------------------------------------------------------------------------------------

        private static DateTime Hour(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

        // After the lanes' hour (Lanes.Update) and the flow (CampaignSim's step): each game hour gone by, the interdicted lanes' hours counted
        // and, on the attack hours, the attacks; then each day ended closed (its war will) and the next paid for (its escorts). The first
        // time (a new campaign, an older save): the clocks set, nothing counted.
        public void Update()
        {
            DateTime hour = Hour(_state.Now);
            if (Data.AttritionThrough == default)
            {
                Data.AttritionThrough = hour;
                Data.AttritionDay = _state.Now.Date;
                return;
            }
            while (Data.AttritionThrough < hour)
            {
                Data.AttritionThrough = Data.AttritionThrough.AddHours(1);
                CountInterdicted();
                if (Data.AttritionThrough.Hour % (int)AttackHours == 0)
                    Attacks(Data.AttritionThrough);
            }
            // ((Audit M14) The waiting attacks of the day still open made first, those of a new day only once it is closed: each
            // in its own day's notice, the midnight hour's not split between two.)
            int made = RunDue(AttacksPerStep, Data.AttritionDay);
            while (_state.Now.Date > Data.AttritionDay)
            {
                CloseDay(Data.AttritionDay);
                TellDay(Data.AttritionDay);
                Data.AttritionDay = Data.AttritionDay.AddDays(1);
                foreach (SideDefinition side in _state.Definition.sides)
                    PayEscorts(side.id);
            }
            RunDue(AttacksPerStep - made, null);
        }

        // (Audit M14) An attack hour's attacks still waiting their turn (RunDue): a fast-forward's lane-attack stop waits for
        // them, so what they sink is in its record as when they were all made in one step.
        public bool AttacksWaiting => Data.AttacksDue.Count > 0;

        // --- War will ---------------------------------------------------------------------------------------

        // (Counted by the interdicted lane's weakest segment, "side:segment id": a bad segment that several
        // lanes share costs its side once, not once a lane. A lane through no shared segment has its own weakest one, so it costs as before.
        // An older save's keys of the day, "side:lane key", are still read at the day's close.)
        private static string HoursKey(SupplyLane lane, LaneSegment weakest) => lane.SideId + ":" + (weakest?.Id ?? lane.Key);

        // An hour more for each interdicted lane's weakest segment, once however many lanes it is the weakest of.
        private void CountInterdicted()
        {
            var counted = new HashSet<string>();
            foreach (SupplyLane lane in _lanes.Network.Lanes)
            {
                var (quality, weakest) = _lanes.QualityOf(lane);
                if (!(quality < Lanes.InterdictedBelow)) continue;
                string key = HoursKey(lane, weakest);
                if (counted.Add(key))
                    Data.InterdictedHours[key] = (Data.InterdictedHours.TryGetValue(key, out double h) ? h : 0) + 1;
            }
        }

        // An hours key's lanes by name: the segment's lanes, or (an older save's key) the lane's.
        private IEnumerable<string> NamesOf(string key)
        {
            string rest = key.Substring(key.IndexOf(':') + 1);
            if (_lanes.Network.Segment(rest) is LaneSegment segment)
                return segment.Lanes.Select(l => l.Name).OrderBy(n => n, StringComparer.Ordinal);
            return new[] { _lanes.Network.Lane(rest)?.Name ?? rest };
        }

        // A day ended: each side's interdicted segments' hours that day, -1 a day each (WarWill.LaneInterdicted: nothing under the classic rules).
        private void CloseDay(DateTime day)
        {
            foreach (var side in Data.InterdictedHours.GroupBy(e => e.Key.Substring(0, e.Key.IndexOf(':'))).ToList())
            {
                double laneDays = side.Sum(e => e.Value) / 24;
                List<string> names = side.OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal)
                    .SelectMany(e => NamesOf(e.Key)).Distinct().ToList();
                string what = $"Supply lanes interdicted, {TimeText.Day(day)}: {Story.Join(names.Take(3).Concat(names.Count > 3 ? new[] { $"{names.Count - 3} more" } : new string[0]))}";
                // ((Rebalance trial) A lane cut costs lanePerDay (3) a day, not 1.)
                WarWill.LaneInterdicted(_state, side.Key, -laneDays * WarWill.Rules(_state).lanePerDay, what, known: true);
            }
            Data.InterdictedHours.Clear();
        }

        // --- Attacks ----------------------------------------------------------------------------------------

        // ((Audit M14) The most attacks made in one step: an attack hour's dozen or so, each a full auto-resolve, were all settled in one step
        // (a hitch every 6 game hours); the rest wait for the next steps (a minute each), in the same order, each seeded by its group and hour
        // as before.)
        public const int AttacksPerStep = 3;

        // The attack hour `at` (see the class): each enemy group in a side's corridors, by id, against its nearest segment; queued
        // (LaneState.AttacksDue) and made AttacksPerStep a step (RunDue).
        private void Attacks(DateTime at)
        {
            // Queue only in this pass. Resolution runs afterwards, so the
            // ordered set of groups at sea is the same for every defending side.
            var atSea = _state.TaskForces.Where(t => t.AtSea && t.Ships.Count > 0 && t.Convoy == null)
                .OrderBy(t => t.Id).ToList();
            foreach (SideDefinition side in _state.Definition.sides)
            {
                if (!_lanes.Network.SegmentsOf(side.id).Any())
                    continue;
                bool first = true;
                foreach (TaskForce group in atSea)
                {
                    if (group.SideId == side.id || !Attacker(group, out _))
                        continue;
                    LaneSegment segment = _lanes.Network.Nearest(side.id, group.Position, Lanes.CorridorNm + LaneNetwork.SampleNm / 2);
                    if (segment == null)
                        continue;
                    Data.AttacksDue.Add(new LaneAttackDue { GroupId = group.Id, SegmentId = segment.Id, At = at, OwnerId = side.id, Stop = first });
                    first = false;
                }
            }
        }

        // A submarine group, or a surface group of warships (see the class): what attacks lane traffic.
        // ((1.0.1, game master takeover, package 2: on an owned side only a lane-tasked group (lane raid,
        // barrier, blockade, distraction box, chase of the player's convoy) sinks tonnage) Of a side the game master owns (AI.Rhythm.OwnsSide), only a
        // group on such a task (LaneTasked); a group passing near his lanes on other work sinks nothing. Every other side as before.
        private bool Attacker(TaskForce group, out ContactKind kind)
        {
            kind = _detection.KindOf(group);
            return (kind == ContactKind.Submarine || kind == ContactKind.Surface && _lanes.Warship(group))
                   && (!AI.Rhythm.OwnsSide(_state, group.SideId) || LaneTasked(group));
        }

        // ((Package 2, row 55) Whether a group of a side the game master owns is on lane work: a lane raid, a barrier on his lanes (a LaneTask of no
        // kind), a blockade of his port by a surface group or a boat, a distraction's box, or a chase of a convoy of his.)
        private bool LaneTasked(TaskForce group) =>
            _state.AiSides.TryGetValue(group.SideId, out AI.SideAiState ai) && ai != null
            && (ai.TaskOf(group.Id) is AI.LaneTask lane && (lane.Distraction || lane.Kind is null or AI.Commander.LaneRaid or AI.LaneTask.Blockade or AI.LaneTask.SubBlockade)
                || ai.TaskOf(group.Id) is AI.InterceptTask { Homeward: false } chase && _state.Mover(chase.TargetId) is TaskForce { Convoy: not null });

        // Up to AttacksPerStep of the queued attacks made, the first queued first: each by a group still at sea and able to (one sunk, in port
        // or merged since is let go), on its segment if the network still has it. (Only the first made of an hour's
        // attacks on a side's lanes stops a fast-forward (Stop), as when they were all made in one step: one let go hands it on to the next of
        // that side and hour.) `most` made at most, none of a day after `through` (null: any); returns those made. ((Audit M14)
        // A segment whose water a capture took since the hour (its id gone, Lanes.Rebuild) is looked for again: the lane side's nearest to
        // the group, as when the hour came.)
        private int RunDue(int most, DateTime? through)
        {
            int made = 0;
            while (made < most && Data.AttacksDue.Count > 0 && !(through is DateTime day && Data.AttacksDue[0].At.Date > day))
            {
                LaneAttackDue due = Data.AttacksDue[0];
                Data.AttacksDue.RemoveAt(0);
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == due.GroupId);
                LaneSegment segment = _lanes.Network.Segment(due.SegmentId);
                if (segment == null && group != null)
                    segment = _lanes.Network.Nearest(due.OwnerId, group.Position, Lanes.CorridorNm + LaneNetwork.SampleNm / 2);
                if (group == null || segment == null || segment.SideId == group.SideId || !group.AtSea || group.Ships.Count == 0 || group.Convoy != null
                    || !Attacker(group, out ContactKind kind))
                {
                    if (due.Stop)
                        foreach (LaneAttackDue next in Data.AttacksDue)
                            if (next.OwnerId == due.OwnerId && next.At == due.At)
                            {
                                next.Stop = true;
                                break;
                            }
                    continue;
                }
                made++;
                try
                {
                    Attack(group, segment, kind, due.At, due.Stop);
                }
                catch (Exception e) when (CampaignLogs.Failed != null)
                {
                    CampaignLogs.Failed($"{group.Name}'s attack on lane traffic not settled: {e}");
                }
            }
            return made;
        }

        // One attack (see the class).
        private void Attack(TaskForce group, LaneSegment segment, ContactKind kind, DateTime at, bool stop)
        {
            string owner = segment.SideId;
            SupplyLane lane = segment.Lanes.OrderBy(l => l.Key, StringComparer.Ordinal).First();
            string nation = _state.NationOf(owner, _state.Base(lane.FromId)?.nation);
            var (merchants, flag) = _supply.MerchantsFor(owner, nation);
            int seed = LaneFlow.Seed(GameSeed + "/attack/" + group.Id + "/" + at.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var rng = new Random(seed);
            bool sub = kind == ContactKind.Submarine;
            GeoPoint point = group.Position;
            var engagement = new Engagement { Id = 0, Point = point, At = _state.Now, PlayerSideId = owner, EnemySideId = group.SideId };
            engagement.Ranges = sub ? engagement.Ranges.WithSubmarine() : engagement.Ranges;
            engagement.Contacts.Add(group);
            var plan = new BattlePlan { Engagement = engagement, Weather = Weather.At(_state, point, _state.Now) };
            // (The merchants on the lane, toward it from the attacker; on it already, east of it.)
            GeoPoint onLane = segment.NearestPoint(point);
            double bearing = GeoPoint.DistanceNm(point, onLane) >= 1 ? GeoPoint.BearingDeg(point, onLane) : 90;
            GeoPoint traffic = GeoPoint.Offset(point, bearing, sub ? SubmarineStartNm : SurfaceStartNm);
            for (int i = 0; i < group.Ships.Count; i++)
            {
                Hull hull = group.Ships[i];
                plan.Units.Add(new BattleUnit
                {
                    Tag = $"lane-a{i + 1}", SideId = group.SideId, Nation = group.Nation, UnitIni = hull.UnitIni,
                    Kind = _catalog.IsSubmarine(hull.UnitIni) ? BattleUnitKind.Submarine : BattleUnitKind.Ship, Position = point, HeadingDeg = bearing,
                    GroupName = group.Name, GroupId = group.Id, TaskForce = group, Hull = hull, ShipIndex = i,
                });
            }
            for (int i = 0; i < AttackMerchants; i++)
            {
                string unit = merchants.Count > 0 ? merchants[rng.Next(merchants.Count)] : "civ_ms_freighter_a";
                plan.Units.Add(new BattleUnit
                {
                    Tag = $"lane-m{i + 1}", SideId = owner, Nation = flag, UnitIni = unit, Kind = BattleUnitKind.Ship,
                    Position = GeoPoint.Offset(traffic, 0, Supply.ColumnNm * i), HeadingDeg = bearing, GroupName = "Lane traffic", GroupId = -1, ShipIndex = i, Silent = false,
                });
            }
            // ((Rework M1d) The player's background on his raiders' crews, as on any battle's (Sim/PlayerCrew).)
            PlayerCrew.Mark(_state, _catalog, plan);
            AutoResolve.Outcome outcome = Resolver(plan, seed);
            double success = (double)plan.Units.Count(u => u.SideId == owner && outcome.Destroyed.Contains(u.Tag)) / AttackMerchants;
            EscortLevel level = LevelOf(_state, segment);
            double tonnes = success * ShareOf(level) * _flow.NeedOf(owner);

            // (Named as the lane's side knew it before the attack: its datum below tells it no more than where.)
            bool known = !_state.Definition.fogOfWar || _state.IntelOf(owner).Contacts.TryGetValue(group.Id, out Contact held) && held.Identified;
            string who = known ? (group.Ships.Count == 1 ? Hull.ShortName(group.Ships[0].Name) : group.Name) : sub ? "an unknown submarine" : "an unknown surface group";
            string Who() => char.ToUpperInvariant(who[0]) + who.Substring(1);
            string place = CampaignLogs.Place(_state, point);
            string where = segment.Shared ? $"the trunk of {segment.Lanes.Count} of our lanes, {place}" : $"the {lane.Name} lane, {place}";
            // (Its success raw on the segment: the escorts' quality cut is Lanes' EscortLevel cause, once.)
            if (success > 0)
            {
                _flow.SinkTonnage(owner, tonnes);
                _lanes.RecordSinking(owner, onLane, _state.Now, merchants: 0, tonnes: tonnes, attack: success);
            }
            _detection.Datum(owner, group, DatumSource);
            string saved = level != EscortLevel.None && success > 0
                ? $" Our {level.ToString().ToLowerInvariant()} escorts saved about {Lanes.AboutTonnes(success * (ShareOf(EscortLevel.None) - ShareOf(level)) * _flow.NeedOf(owner))}." : "";
            // ((A message an attack was four a day for each boat) Each attack a routine line; the day's told once, CloseDay.)
            _state.Tell(owner, success > 0 ? $"{Who()} sank about {Lanes.AboutTonnes(tonnes)} of shipping on {where}.{saved}" : $"{Who()} attacked our traffic on {where}: no shipping lost.",
                MessageKind.Supply, MessageLevel.Routine, point, known ? group.Id : 0).Stops(stop ? FastForwardStop.LaneAttacked : FastForwardStop.None);
            string day = owner + ":" + (segment.Shared ? $"the trunk of the {lane.Name} lane" : $"the {lane.Name} lane");
            if (!Data.AttacksToday.TryGetValue(day, out LaneAttackDay today))
                Data.AttacksToday[day] = today = new LaneAttackDay { SideId = owner, Where = day.Substring(owner.Length + 1) };
            today.Attacks++;
            today.Tonnes += success > 0 ? tonnes : 0;
            if (!(success > 0))
                today.Unharmed++;
            if (known && !today.Known.Contains(who))
                today.Known.Add(who);
            else if (!known)
                today.Unknown++;
            _state.Tell(group.SideId, success > 0 ? $"{group.Name} attacked enemy lane traffic {place}: about {Lanes.AboutTonnes(tonnes)} of shipping sunk."
                                                  : $"{group.Name} attacked enemy lane traffic {place}: nothing sunk.", MessageKind.Fleet, MessageLevel.Routine, point, group.Id);
            Attacked?.Invoke(new LaneAttack { Attacker = group, Segment = segment, At = at, Success = success, Tonnes = tonnes, Level = level, Plan = plan, Destroyed = outcome.Destroyed });
        }

        // The day's attacks on a side's traffic, one notice a side: "Attacks on our lane traffic, 2 Jun: the Yokosuka–
        // Chinhae lane about 6,000 t lost (Sturgeon, 2 unknown attackers); the Kure–Naha lane 2 attacks, no shipping lost." Its attackers
        // named as it knew them at each attack (fog-safe, as each line).
        private void TellDay(DateTime day)
        {
            foreach (var side in Data.AttacksToday.Values.GroupBy(d => d.SideId).ToList())
            {
                var parts = new List<string>();
                foreach (LaneAttackDay lane in side.OrderByDescending(d => d.Tonnes).ThenBy(d => d.Where, StringComparer.Ordinal))
                {
                    var by = new List<string>(lane.Known);
                    if (lane.Unknown > 0)
                        by.Add($"{lane.Unknown} unknown attacker{(lane.Unknown == 1 ? "" : "s")}");
                    parts.Add(lane.Tonnes > 0
                        ? $"{lane.Where} about {Lanes.AboutTonnes(lane.Tonnes)} lost in {lane.Attacks} attack{(lane.Attacks == 1 ? "" : "s")} ({Story.Join(by)})"
                          + (lane.Unharmed > 0 ? $", {lane.Unharmed} with no shipping lost" : "")
                        : $"{lane.Where} {lane.Attacks} attack{(lane.Attacks == 1 ? "" : "s")}, no shipping lost ({Story.Join(by)})");
                }
                _state.Tell(side.Key, $"Attacks on our lane traffic, {TimeText.Day(day)}: {string.Join("; ", parts)}.",
                    MessageKind.Supply, side.Any(d => d.Tonnes > 0) ? MessageLevel.Notice : MessageLevel.Routine);
            }
            Data.AttacksToday.Clear();
        }
    }

    // One abstract attack (LaneAttrition): who, on which segment, its success in the exchange (0-1) and the tonnes it sank, the level, the
    // exchange's plan.
    internal sealed class LaneAttack
    {
        public TaskForce Attacker;
        public LaneSegment Segment;
        public DateTime At;
        public double Success, Tonnes;
        public EscortLevel Level;
        public BattlePlan Plan;
        // ((Rework M1e) The plan's units destroyed in it (tags).)
        public ICollection<string> Destroyed;
    }
}
