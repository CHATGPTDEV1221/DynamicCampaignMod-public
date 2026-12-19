using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // The enemy AI: a Commander for every side the player doesn't command. It plans every PlanEveryHours of
    // campaign time from what its side knows (SideView), and runs its tasks every simulation step. Its memory
    // (tasks, next planning time) is in CampaignState.AiSides.
    // ((Rework P1: no fog of war for the enemy AI) The enemy's plan reads the truth (Intel/Knowledge.Truth): its tasks aim where the
    // player's groups really are (Locate), a group in port lost to them. The player's commanders, which run here too (UpdateCommand), keep
    // the campaign's fog: their tasks aim where their side last saw the enemy, a contact older than LocateHours lost. The enemy's units'
    // picture stays what they detect.) ((1.0.5, A1: straight at it, on intelligence) Except his AI commanders (his
    // nodes on Automatic): they plan on the truth, and their tasks aim where the enemy is, its submarines apart (Locate, Commander.ViewFor).)
    // (Rework A) Ships sail 6x on the map (Movement.ShipMapFactor): it plans every 15 min (an hour before), and a ship's or a
    // submarine's contact is lost a sixth as old as an aircraft's (Locate: LocateHours over Contact.MapFactor, 1 h). ((F5: the 6x timings
    // relaxed) At 3x it plans every 30 min, and a ship's contact is lost at 2 h.)
    internal sealed class CampaignAI
    {
        public const double PlanEveryHours = 0.5, LocateHours = 6;

        private readonly CampaignState _state;
        private readonly Detection _detection;
        private readonly Commander _commander;
        // (Its doctrine read by the tests: Commander.RoleOf, KindOf.)
        public Commander Commander => _commander;
        // ((1.0.5) His side's AI commanders' instance, for the tests' counters.)
        internal Commander PlayerCommander => _playerCommand;
        private readonly AiContext _context;

        // ((Rework P6, B9) For EnemyLandings.MakeForce, from F7's row as from the plan: the catalogue, the invasions, the orders' sea.)
        internal AiContext Context => _context;

        public CampaignAI(CampaignState state, Orders orders, AirOperations air, Logistics logistics, Detection detection, Invasions invasions, IUnitCatalog catalog, Missions missions = null)
        {
            _state = state;
            _detection = detection;
            _commander = new Commander(state, catalog, orders, invasions);
            // ((Rework F1) The player's commanders: the same code, its own instance (its round's scratch apart from the enemy's).)
            _playerCommand = new Commander(state, catalog, orders, invasions) { ManyLooks = true, ForPlayer = true };
            // ((1.0.5, A1) Its AI commanders' truth view, made from the round's fog view at the first that asks: Commander.ViewFor.)
            _playerCommand.TruthOf = fog => SideView.AlliedTruth(_state, fog.SideId, m => _detection.KindOf(m), fog);
            _context = new AiContext
            {
                State = state,
                Orders = orders,
                Air = air,
                Logistics = logistics,
                Invasions = invasions,
                Missions = missions,
                Catalog = catalog,
                Locate = (side, id) => Locate(side, id, LocateHours),
                LocateWithin = Locate,
                Reckon = Reckon,
                Enemies = side => View(side).Enemies,
            };
            _nav = orders?.Nav;
            _cast = new Cast(state, catalog, detection, _context);
            _rhythm = new Rhythm(state, catalog, _cast, _context);
            _context.Rhythm = _rhythm;
            // (The enemy commander's groups held to their navy's home waters: the cast's own.)
            _commander.Waters = _cast.Home;
        }

        // ((Rework P3) The game master's rhythm: how much is sent against the player, where and when, run before the cast.)
        private readonly Rhythm _rhythm;
        public Rhythm Rhythm => _rhythm;

        // ((Rework P5) The game master's surprise submarine, its decision run at each plan (set by CampaignSim, which owns it).)
        internal HiddenSubs HiddenSubs { get; set; }

        // ((Rework P9, A) The war around the player in Career, run at UpdateCommand (set by CampaignSim, which owns the shipyards).)
        internal AlliedWar AlliedWar { get; set; }

        // ((Rework P8, package R2) The game master's troop convoys, run at each plan after the cast (set by CampaignSim, which owns the supply).)
        internal TroopConvoys TroopConvoys { get; set; }

        private readonly NavGrid _nav;
        private readonly Commander _playerCommand;
        // ((Rework P2) The game master's cast: what comes and goes, run for each enemy side before its commander's plan (Update).)
        private readonly Cast _cast;
        public Cast Cast => _cast;

        // (Rework N4) The supply lanes and their escorts, once drawn (CampaignSim makes them after the AI).
        // ((Rework P2) And a base's lanes' strain read for the game master's starved test: CampaignState.LanesRed, Cast.Starved.)
        public void UseLanes(Lanes lanes, LaneAttrition attrition, LaneFlow flow = null)
        {
            _context.Lanes = lanes;
            _context.Attrition = attrition;
            _context.Flow = flow;
            _state.LanesRed = flow == null ? (System.Func<string, bool>)null : id => _state.Base(id) is BaseDefinition b && flow.StrainOfBase(b) > LaneFlow.StrainRed;
        }

        // (Rework A: a spotter flies to where the ship contact should be now) Where the side reckons an enemy group is now: its
        // contact seen within `hours` (game time, as given: not a sixth for a ship, unlike Locate), its last fix run on along the track's
        // course at its map speed (the track's real knots times Contact.MapFactor, as ContactBriefing.Believed), no further than the coast
        // (NavGrid.Reckon) and never ashore; where it was seen with no course or stopped. Without the fog, where it is.
        // ((Rework P1) And for the enemy's commanders, Knowledge.Truth: its spotters fly to where the group is.)
        // ((1.0.5, A1) And for a task of his side's AI commanders (Running: its commander's node), as Locate: where the group is.)
        public GeoPoint? Reckon(string sideId, int moverId, double hours)
        {
            if (Knowledge.Truth(_state, sideId, RunningNode(sideId)) && !UnfoundBoat(sideId, moverId))
                return Locate(sideId, moverId, hours);
            if (!_state.IntelOf(sideId).Contacts.TryGetValue(moverId, out Contact c))
                return null;
            double age = System.Math.Max(0, (_state.Now - c.LastSeen).TotalHours);
            if (age > hours)
                return null;
            if (c.Stopped || c.CourseDeg is not double course)
                return c.Position;
            double run = c.SpeedKnots * Contact.MapFactor(c.Kind) * age;
            GeoPoint at = _nav?.Reckon(c.Position, course, run) ?? GeoPoint.Offset(c.Position, course, run);
            return _nav?.AtSea(at) ?? at;
        }

        public void Update()
        {
            // ((Audit M13) A new count of ways home searched (AiTask.HomeGoesPerStep) at each attempt at a step: one that failed and
            // is run again for the same minute starts afresh.)
            _context.NewStep();
            foreach (SideDefinition side in _state.Definition.sides.Where(s => !_state.IsPlayerSide(s.id)))
            {
                SideAiState ai = Memory(side.id);
                _context.Ai = ai;
                if (_state.Now >= ai.NextPlan)
                {
                    // ((Rework P2) The game master's cast first, on this plan clock only (its own saved
                    // CastThrough: a step run again adds nothing twice): what it brings is in the view built next, and this plan tasks it.)
                    // ((Rework P3) The rhythm before it: its numbers by region for the commander's gate, its arrivals decided for the cast to
                    // place now, the aircraft back after its difficulty's Back hours.)
                    _rhythm.Run(side.id, ai);
                    _cast.Run(side.id, ai, Rhythm.Of(_state).BackHours);
                    // ((Rework P8, package R2) Its troop convoys, while the cast runs the side (AI/TroopConvoys).)
                    TroopConvoys?.Run(side.id);
                    // ((Rework P6, A2) The game master's big landings: the next decided, timed to its peak, its force made whole in port when
                    // due, before the commander plans (EnemyLandings.Plan).)
                    EnemyLandings.Plan(_state, this, ai);
                    _commander.Plan(View(side.id), ai, _context);
                    // ((Rework P5, B1) The surprise submarine decided on this plan, P4's moves of it first (AI/HiddenSubsPlan).)
                    HiddenSubs?.Run(side.id, ai);
                    ai.NextPlan = _state.Now.AddHours(PlanEveryHours);
                }
                // Between plans, enemy aircraft are met as they come (at each look, Commander.ReactEveryMinutes apart).
                else if (_state.Now >= ai.NextReact && _state.Flights.Any(f => f.SideId != side.id))
                    _commander.React(View(side.id), ai);
                bool idleAtSea = false;
                foreach (AiTask task in ai.Tasks.ToList())
                {
                    // ((0.26, 10d F) A group that retreated after a battle holds where it was put for SideAiState.RetreatRespiteHours, not
                    // back to its station, patrol or box at once (it met its winner again there), unless it needs port.)
                    // ((Audit M04) Its need of port looked at every AiTask.PortCheckMinutes, as at sea (AiTask.HeldNeedsPort); the group
                    // at sea by CampaignState.Mover, no lambda: one over `task` cost every task an allocation every step.)
                    if (task is StationTask or PatrolTask or LaneTask && ai.Retreated.TryGetValue(task.MoverId, out System.DateTime retreated)
                        && (_state.Now - retreated).TotalHours < SideAiState.RetreatRespiteHours
                        && _state.Mover(task.MoverId) is TaskForce held && !task.HeldNeedsPort(_context, held))
                        continue;
                    if (task.Execute(_context))
                        continue;
                    ai.Tasks.Remove(task);
                    // ((P6 D3) Its group gone with it (sunk: the cast's quiet removal drops a group's tasks first): a turned feint so sunk on its
                    // way home is charged once, EnemyLandings.FeintCaught.)
                    if (ai.Distractions.Count > 0 && _state.Mover(task.MoverId) == null)
                        EnemyLandings.FeintCaught(_state, ai, task.MoverId, "destroyed");
                    if (task.Failed && task is PatrolTask)
                        ai.GaveUp.Add(task.MoverId);
                    if (task.Failed && task is LaneTask lane)
                        ai.GaveUpLane[$"{lane.MoverId}:{lane.Lane}"] = _state.Now;
                    if (task.Failed && task is ReturnTask)
                        ai.HomeFailed[task.MoverId] = _state.Now;
                    // (0.22 R4b, the losing experiment: refused at its field, the same mission was asked of the same squadron every
                    // round) A mission its field refused isn't asked of that squadron again for a while (Commander.Launch).
                    if (task.Failed && task is AirMissionTask { Launched: false } refused)
                        ai.AirRefused[Commander.RefusedKey(refused.SquadronId, refused.Mission)] = _state.Now;
                    // ((Rework B2) A capital group released from covering a landing at sea too.)
                    // ((Rework N4) And a cover group released from its lane.)
                    idleAtSea |= task is InterceptTask or LaneTask or EscortTask or CoverLandingTask or CoverLaneTask && _state.Mover(task.MoverId) is TaskForce;
                }
                // A group whose chase or lane patrol just ended at sea: on station, or home, at once, not at the next plan.
                // (Not a way home that failed: that is seen to at the next plan, not tried again every step.)
                if (idleAtSea)
                    _commander.Home(View(side.id), ai, _context);
            }
            UpdateCommand();
        }

        // (Rework F1: the player's commanders run the same Commander code as the enemy, limited to their area) The player's task
        // forces on Automatic, run by their commanders (Commander.Command: only their own work, none of the side-wide jobs) every PlanEveryHours,
        // their tasks every step. Their memory is the command tree's (CommandTree.Memory), never an AI side's. A task over: its group's commander
        // sees to it at the next step (its mission back, port), not the next half hour's ((audit L05) that group alone, Commander.CommandAgain).
        public void UpdateCommand()
        {
            string side = _state.PlayerSideId;
            CommandTree tree = _state.Command;
            if (side == null || tree == null)
                return;
            // ((Audit M05) Only when something it reads has changed, CommandTree.SyncIfChanged.)
            tree.SyncIfChanged(_state);
            if (tree.HumanOnly)
            {
                _ended.Clear();
                return;
            }
            // ((Rework P9, A) The war around the player, on its own plan clock (a constant-time check between plans), before the return below: an
            // all-Manual tree runs it too.)
            AlliedWar?.Run();
            SideAiState ai = tree.Memory ??= new SideAiState { SideId = side };
            // ((Rework F2) And its bases' commanders: CommandTree.Sync keeps WasAutomatic for those too.)
            // ((Rework F3-2) And its fleets' and regions' commanders: their lanes' escorts with no task force under them.)
            if (ai.Tasks.Count == 0 && !AnyCommanderRuns(tree))
            {
                _ended.Clear();
                return;
            }
            _context.Ai = ai;
            if (_state.Now >= ai.NextPlan)
            {
                // ((Rework P9, D3) A group carried on into his post whose work has ended with nobody but him above it: his again, before the round
                // (the tree syncs at the next step: its commander's task dropped, CommandTree.Sync's TakeBack).)
                Sim.Career.CarriedOnDone(_state);
                _playerCommand.Command(View(side), ai, _context, tree);
                ai.NextPlan = _state.Now.AddHours(PlanEveryHours);
            }
            else
            {
                // ((Rework F2) Between rounds, enemy aircraft are met as they come, as the side AI meets them: Commander.CommandReact.)
                if (_state.Now >= ai.NextReact && _state.Flights.Any(f => f.SideId != side))
                    _playerCommand.CommandReact(View(side), ai, tree, _context);
                // ((Audit L05) The groups whose task ended at the last step, each by its own commander alone: Commander.CommandAgain.)
                if (_ended.Count > 0)
                    _playerCommand.CommandAgain(View(side), ai, _context, tree, _ended);
            }
            _ended.Clear();
            // ((F2a) Nothing not yet up takes off for a commander whose base or carrier the player has taken back.)
            _playerCommand.DropUncommanded(_context, tree);
            foreach (AiTask task in ai.Tasks.ToList())
            {
                // ((1.0.5, A1) Its commander's node for Locate and Reckon (RunningNode), this task's Execute only.)
                _context.Running = task;
                bool goesOn;
                try
                {
                    goesOn = task.Execute(_context);
                }
                finally
                {
                    _context.Running = null;
                }
                if (goesOn)
                    continue;
                ai.Tasks.Remove(task);
                if (task.Failed && task is ReturnTask)
                    ai.HomeFailed[task.MoverId] = _state.Now;
                // ((Audit H05) A sortie its port refused (the weather, no way out): not tried again for Commander.SortieRetryHours
                // (AI/PlayerCommand.cs); one that went out clears that.)
                if (task is CommandSortieTask && tree.NodeOf(task.MoverId) is CommandNode sortied)
                    sortied.SortieFailedAt = task.Failed ? _state.Now : default;
                // ((Rework F2) A mission its field or deck refused: not asked of it again for a while, as the side AI's (Commander.Launch).)
                if (task.Failed && task is AirMissionTask { Launched: false } refused)
                {
                    ai.AirRefused[Commander.RefusedKey(refused.CarrierHullId != 0 ? -refused.CarrierHullId : refused.SquadronId, refused.Mission)] = _state.Now;
                    // ((F2a) An interception refused at its field or deck: the raid unmet again, for the alert lines
                    // (AlertLines.Look) and the commanders' next look, unless another of theirs flies at it.)
                    if (refused.Mission == AirMission.Intercept
                        && !ai.Tasks.Any(t => t is AirMissionTask { Mission: AirMission.Intercept } other && other.TargetId == refused.TargetId))
                        _state.AlertRaidsMet.Remove(refused.TargetId);
                }
                // (An air mission over is no reason for its commanders' next round at once.)
                // ((Audit H05, M11, L05) Nor is a task that failed (a sortie refused, no way home): its group is seen to at the next round, with
                // its own retry (SortieFailedAt, HomeFailed), never at every step. Any other over: its group alone seen to at the next step by
                // its own commander (Commander.CommandAgain), not a whole round: the round keeps its time. (One given at
                // this very step and over at its first Execute (a move with an empty route, say) neither: given again, it would end again, every
                // step; its group waits for the next round. A sortie apart: out of port at its first step as it should be, its group at sea
                // now, given its mission back at the next step (CommandSortieTask). A chase apart too: given, it put the mission away; over
                // at once, its group takes it back at the next step, and GaveUpChase keeps that chase from being given again.)
                bool endedAtOnce = task.Since == _state.Now && task is not CommandSortieTask && task is not CommandChaseTask;
                if (task is AirMissionTask || task.Failed || task.MoverId == 0 || endedAtOnce || _ended.Contains(task.MoverId))
                    continue;
                _ended.Add(task.MoverId);
            }
        }

        // (M05) A task force or base on Automatic at the last look, or a fleet or region on Automatic: in a plain loop, every step.
        private static bool AnyCommanderRuns(CommandTree tree)
        {
            foreach (CommandNode n in tree.Nodes)
                if (n.Level is CommandLevel.TaskForce or CommandLevel.Base && n.WasAutomatic)
                    return true;
            foreach (CommandNode n in tree.Nodes)
                if (n.Level is CommandLevel.Fleet or CommandLevel.Sector && tree.Automatic(n))
                    return true;
            return false;
        }

        // ((Audit L05) The player's groups whose commander's task ended at this step, in the order they ended: seen to at the next step
        // (UpdateCommand). Not saved: after a load, the next round sees to them.)
        private readonly System.Collections.Generic.List<int> _ended = new System.Collections.Generic.List<int>();

        // ((Rework F2b) A base's or carrier task force's Replan (the base screen's Command tab): its commander's standing missions
        // dropped (Commander.Replan) and planned again in a round now. How many were dropped.)
        public int Replan(CommandNode node)
        {
            if (_state.Command?.HumanOnly == true) return 0;
            CommandTree tree = _state.Command;
            if (tree == null || node == null)
                return 0;
            _context.Ai = tree.Memory ??= new SideAiState { SideId = _state.PlayerSideId };
            int redone = _playerCommand.Replan(_context, tree, node);
            // ((F2b) A round of that commander's alone: the task forces' and the other bases' rounds keep their time.)
            tree.Sync(_state);
            _playerCommand.CommandAir(View(_state.PlayerSideId), _context.Ai, _context, tree, only: node);
            return redone;
        }

        // ((1.0.3, A1; message line e.g. "Under your direct control. Andersen AFB: 3 of its
        // commander's flights recalled.") A base just put under the player's direct control on its Command tab: its commander's flights
        // recalled now (Commander.DropUncommanded, as the next step would, its one line told), so the tab can say how many. 0: none.
        public int RecallNow(CommandNode node)
        {
            CommandTree tree = _state.Command;
            if (tree?.Memory == null || node == null)
                return 0;
            return _playerCommand.DropUncommanded(_context, tree).TryGetValue(node, out int recalled) ? recalled : 0;
        }

        // (Rework F1) The player's commanders' round now (the tests; the next step otherwise).
        public void CommandNow()
        {
            if (_state.Command?.Memory != null)
                _state.Command.Memory.NextPlan = System.DateTime.MinValue;
            UpdateCommand();
        }

        // ((Rework G6) Whether the player's commanders could fly fighters over `group` now: Admiralty.AskAirCover.)
        public bool CanCover(TaskForce group)
        {
            CommandTree tree = _state.Command;
            if (tree == null || tree.HumanOnly || group == null)
                return false;
            return _playerCommand.CanCover(View(group.SideId), tree.Memory ??= new SideAiState { SideId = group.SideId }, _context, tree, group);
        }

        // ((Rework G9-6) The group his superior would send to `his` now, and sending it: Commander's HelperCommand.)
        public TaskForce FindHelper(TaskForce his)
        {
            CommandTree tree = _state.Command;
            if (tree == null || tree.HumanOnly || his == null)
                return null;
            return _playerCommand.FindHelper(View(his.SideId), tree.Memory ??= new SideAiState { SideId = his.SideId }, _context, tree, his);
        }

        public bool SendHelper(TaskForce helper, TaskForce his, string key, string what) =>
            _state.Command is CommandTree tree && !tree.HumanOnly && _playerCommand.SendHelper(_context, tree, helper, his, key, what);

        // (A Captain's delivered ship sent by her sector to join his task force: Commander's HelperCommand.)
        public bool SendToJoin(TaskForce group, GroupMission work, string key, string what) =>
            _state.Command is CommandTree tree && !tree.HumanOnly && _playerCommand.SendToJoin(_context, tree, group, work, key, what);

        // Fighters over the field an airlift of the side flies to by a dangerous way (Airlift); false if none can reach it.
        public bool CoverAirlift(string sideId, GeoPoint over) => _commander.CoverField(View(sideId), Memory(sideId), over);

        // ((Rework P1) The truth for every side the player doesn't command, the campaign's fog for his side: Intel/Knowledge.Truth, by
        // SideView.For. ((1.0.5, A1) His AI commanders get theirs from it per commander: Commander.ViewFor.))
        public SideView View(string sideId) => SideView.For(_state, sideId, _detection.KindOf);

        // Where the side believes an enemy group is: its contact's position (fog of war; null once lost or older than
        // `hours`), else where it is.
        // (0.24: public, the player's alert lines fly their interceptions with it too: Sim/AlertLines.)
        // ((Rework A) `hours` are an aircraft's: a ship's or a submarine's contact a sixth of them, Contact.MapFactor.)
        // ((Rework P1) Where it is for the enemy's commanders (Knowledge.Truth): its chases and strikes never lose their target for want of a
        // contact; the player's side, his Automatic commanders and alert lines included, as before.)
        // ((Rework P1) Under the fog only while it is at sea (or a flight): a group of ours gone into port is lost to them as it
        // was before P1, when its contact aged out, so a raid, its escorts and its spotter launched at it turn home "target lost" and a chase
        // ends, never flying at the port. With the fog off, as before: where it is, in port too.)
        // ((1.0.5, A1: straight at it, on intelligence) For a task of his side's AI commanders (AiContext.Running, its
        // commander's node by Knowledge.Truth): where the group is, so a chase is not dropped on a contact two hours old and a strike or spotter
        // flies to where its target is; an enemy submarine group still only where his side holds it (UnfoundBoat: boats must be found).)
        public GeoPoint? Locate(string sideId, int moverId, double hours)
        {
            if (Knowledge.Fogged(_state, sideId, RunningNode(sideId)) || UnfoundBoat(sideId, moverId))
                return _state.IntelOf(sideId).Contacts.TryGetValue(moverId, out Contact c) && (_state.Now - c.LastSeen).TotalHours <= hours / Contact.MapFactor(c.Kind)
                    ? c.Position : (GeoPoint?)null;
            if (Knowledge.SensorsSweep(_state))
                return _state.Mover(moverId)?.Position;
            return (_state.Mover(moverId) ?? _state.TaskForces.FirstOrDefault(t => t.Id == moverId))?.Position;
        }

        // ((1.0.5, A1) The commander's node of the player's side's task running now (AiContext.Running): an air mission's base or carrier task
        // force (CommandTree.NodeOfTask), else its group's. Null for any other side or with no task running: Locate and Reckon by side id.)
        private CommandNode RunningNode(string sideId)
        {
            if (!(_context.Running is AiTask task) || !(_state.Command is CommandTree tree) || !_state.IsPlayerSide(sideId))
                return null;
            return task is AirMissionTask air ? tree.NodeOfTask(_state, air) : tree.NodeOf(task.MoverId);
        }

        // ((1.0.5, A1: an enemy submarine is known to an allied commander only once the player's side has detected it) An enemy
        // submarine group, asked of for a task of his side's while the sweep runs: Locate's fog for it, his side's contact.
        private bool UnfoundBoat(string sideId, int moverId) =>
            _context.Running != null && Knowledge.SensorsSweep(_state) && _state.IsPlayerSide(sideId)
            && _state.Mover(moverId) is Mover m && m.SideId != sideId && _detection.KindOf(m) == ContactKind.Submarine;

        public SideAiState Memory(string sideId)
        {
            if (!_state.AiSides.TryGetValue(sideId, out SideAiState ai))
                _state.AiSides[sideId] = ai = new SideAiState { SideId = sideId };
            return ai;
        }
    }
}
