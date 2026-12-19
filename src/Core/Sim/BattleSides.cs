using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Allied battle AI, package 1) Who commands a unit in a played battle,
    // the one rule every layer goes by (Core/Sim/Battles, Game/Battle/MissionWriter and BattleSession), so that none has its own.
    //
    // Friend and foe go by campaign side, command goes by the key:
    // - a unit's campaign side (BattleUnit.SideId) never changes. Whether two units are friends or enemies, who lost what, who won
    //   and what the report says go by it, as before: an allied unit is one of ours;
    // - who commands it in a played battle goes by its key (KeyOf): the player's side id for the units he commands, the allied key
    //   (AlliedKey: his side id + "+allied", which no campaign side id is, CampaignSide gives the side back) for the units of his
    //   side under other commanders (BattleUnit.Allied), the enemy's side id for the enemy's. In the game the three are three sides:
    //   the player's (Taskforce1), the enemy's (Taskforce2) and the allied one (Taskforce3: friendly to him, hostile to the enemy,
    //   sharing its sensor picture with him), which the game's own unit AI runs (package 2: the mod's battle commander).
    //
    // Who gets the marker (Mark): Career only. In Career with a post, each unit of the player's side he
    // does not command: a ship by its task force and a flight by its carrier's task force or its squadron's base (Career.Commands),
    // a field's sortie by its squadron's base (Career.CommandsSquadron), a field, the aircraft parked on it (they are the field
    // unit's) and a base's defences by the base (Career.CommandsBase), a landing's battalions ashore by their landing group. Never in
    // Theatre Commander (he commands all he plays), never the enemy's, never a neutral (no BattleUnit). Never at the Theatre's post in
    // Career either: its commander commands everything, and what has no place in the command tree (a beach's garrison with no base, a
    // flight with no squadron, a lane's traffic) is his there, not a side of its own. Never in a Battle AI test battle
    // (BattlePlan.TestBattle, Sim/TestBattles): its groups are the tester's whatever post his campaign has; (package 2) but for the
    // groups its scenario itself names as allies (BattlePlan.TestAllies: the test of the allied commander). Then, in this order:
    // 1. a SEAL insertion's boats and their group are the player's: the job is his to play (State/Battle.Insertion);
    // 2. home pairs end on one side of the game, which drops an aircraft's home base when the base is of another side (the game's
    //    Aircraft.cs: `_homeBase._taskforce != _taskforce`), leaving it nowhere to land:
    //    (a) a field or a carrier that one of the player's own aircraft in this battle is homed on (BattleUnit.HomeTag) is the
    //        player's too, though outside his command; a carrier with her whole task force, since a formation is of one side;
    //    (b) after that, every aircraft is of its home's side when its home is in the battle: an ally's flight bound for the
    //        player's field is his in the battle. A field's parked aircraft go with the field;
    // 3. a landing's battalions ashore are of their landing ship's side;
    // 4. with no unit of his own left in the battle, none is allied: a battle needs a player, and he commands them all, as before
    //    this package.
    // The marker is set as the battle is planned (Battles.Plan) and again once its fields are placed (Battles.PlaceFields, which
    // gives the aircraft their homes), each time from nothing. It changes nothing by itself: the auto-resolve, Scoring, BattleExit
    // and the reports read SideId alone.
    //
    // Whether a mission has an allied side is decided here, once, for the writer and the battle's session alike (AlliedSide): the
    // battle AI on and a marked unit the mission writes (one the game doesn't have is left out of it). The session settles the plan
    // before its mission is written (Settle, Game/Battle/BattleSession.WriteMission): marked again from the campaign, and with no
    // allied side (the battle AI off, a game version without named sides, every marked unit left out) the markers are taken off
    // (Unmark), so that the mission, the session and everything that reads the plan in the battle agree; the writer then asks the
    // same question of the same plan and gets the same answer.
    //
    // (Allied battle AI, package 2) The allied side has a commander: the mod's battle commander (Core/BattleAI), run for the allied key
    // as it is for the enemy's side id. What that takes of this file:
    // - Settle is the one way a plan is made ready for its mission (the session's one call, the tests' too): the allies' battle orders of
    //   an earlier settling taken off (BattleOrders.Release), the plan marked from the campaign, the allied side decided, and then
    //   either the markers taken off or the allied groups given their battle orders from their campaign orders (BattleOrders.Allies:
    //   intent, way, telegraph, radars, their flights' mission type). Only there: a plan that is auto-resolved, or only looked at for
    //   its odds, never has them, so the auto-resolve reads what it always read (it takes an AI unit's Intent and Silent), and a
    //   played battle's leave takes them off again before what is left is fought on (BattleExit.Settle);
    // - a commander's own units are those of its key (KeyOf), its others (contacts, targets, threats, tracks) only units of another
    //   campaign side (CampaignSide of its key); a unit of its own campaign side under another key is a friend: never its own, never
    //   a contact (BattleAI/BattlePictures.Of, BattlePicture.Friends);
    // - the allied commander's lines in the log are told from the enemy's by their prefix (LogPrefix), so that nothing that reads the
    //   enemy commander's decisions (BattleAI/EnemyIntentions: the battle report's "enemy intentions"; AiTestReport) takes an ally's.
    //
    // ((1.0.1 package 7, item 7: Career only, when he joins) His own commanders' battle (every unit of ours in it run by
    // his commanders) that he joins with units he runs himself (CommandBattles.JoinsOwnOnly): his commanders' groups on Automatic and the
    // flights his base and carrier commanders fly are marked too (CommandBattles.CommandersRun), so that he commands only his own.
    // ((Item 9) The Options' "Disable friendly AI in battle" ticked: nothing is marked (FriendlyAiOff).)
    internal static class BattleSides
    {
        private const string AlliedSuffix = "+allied";

        // ((1.0.1 package 7, item 9: a toggle for friendly AI in battle, since it can frustrate players) The
        // Options' "Disable friendly AI in battle" (Game/Session/ModOptions.DisableFriendlyAi; Plugin sets the reader). Ticked, Mark marks
        // nothing in a battle he plays, so every allied group, flight and base in it is under his orders and their kills count for him, as
        // before the allied battle AI; it overrides the join's "your own units only" too. Never a Battle AI test battle: its allies are its
        // scenario's. The campaign map and the auto-resolve are unchanged (they never read the marker). Null (the tests): unticked.)
        public static Func<bool> FriendlyAiDisabled;

        public static bool FriendlyAiOff => FriendlyAiDisabled?.Invoke() == true;

        // (Allied battle AI, package 2) What a commander's decision lines start with in the mod's log, by its key: the enemy's
        // "Battle AI: " as ever (BattleAI/EnemyIntentions and AiTestReport read those and no others), the allied commander's its own.
        public const string EnemyLogPrefix = "Battle AI: ", AlliedLogPrefix = "Allied battle AI: ";

        public static string LogPrefix(string key) => IsAlliedKey(key) ? AlliedLogPrefix : EnemyLogPrefix;

        // (The keys made once a side and kept: KeyOf and CampaignSide are asked of every unit at every look of the
        // commander (and in the adapter's half-second watchers), and must make no string each time.)
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> AlliedKeys = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(),
                                                                                                    SidesOfKeys = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();

        // The command key of the allied side beside `playerSideId`.
        public static string AlliedKey(string playerSideId) => playerSideId == null ? AlliedSuffix : AlliedKeys.GetOrAdd(playerSideId, side => side + AlliedSuffix);

        public static bool IsAlliedKey(string key) => key != null && key.EndsWith(AlliedSuffix, StringComparison.Ordinal);

        // Who commands a unit in a played battle: the allied key for an allied unit, else its campaign side.
        public static string KeyOf(BattleUnit unit) => unit == null ? null : unit.Allied ? AlliedKey(unit.SideId) : unit.SideId;

        // The campaign side behind a key: the player's for the allied key, else the key itself.
        public static string CampaignSide(string key) => IsAlliedKey(key) ? SidesOfKeys.GetOrAdd(key, allied => allied.Substring(0, allied.Length - AlliedSuffix.Length)) : key;

        public static bool HasAllies(BattlePlan plan) => plan != null && plan.Units.Any(u => u.Allied);

        // (Allied battle AI, package 4) Whose each kill of a played battle with an allied side is, as the game credits it (BattlePlan.KilledByAllies:
        // true the allies', false the player's own taskforce's): the one test Sim/Awards and Sim/Recaps go by. Null without a list read, or without
        // an allied unit of his side in the plan: the medals, the recap, the kill log and the battle report then as before this package.
        public static IReadOnlyDictionary<string, bool> KillSides(BattlePlan plan) =>
            plan?.KilledByAllies != null && plan.Engagement != null && plan.Units.Any(u => u.Allied && u.SideId == plan.Engagement.PlayerSideId) ? plan.KilledByAllies : null;

        // Whether two units are under one command in the battle (one side of the game): what a home pair needs (rule 2).
        public static bool SameCommand(BattleUnit a, BattleUnit b) => a != null && b != null && a.SideId == b.SideId && a.Allied == b.Allied;

        // No allied side in this battle: every unit of the player's side is his to command, as before.
        public static void Unmark(BattlePlan plan)
        {
            if (plan == null)
                return;
            foreach (BattleUnit unit in plan.Units)
                unit.Allied = false;
        }

        // Whether the mission of `plan` has an allied side: the battle AI on (`battleAi`: the mission's `commanded` not null) and a marked
        // unit of the player's side that is written (`written`: MissionWriter's own test of a unit; null: every unit). The one answer for
        // the writer (which sides and taskforces it writes) and the session (Settle).
        public static bool AlliedSide(BattlePlan plan, bool battleAi, Func<BattleUnit, bool> written = null) =>
            battleAi && plan?.Engagement != null && plan.Units.Any(u => u.Allied && u.SideId == plan.Engagement.PlayerSideId && (written == null || written(u)));

        // (Allied battle AI, package 2) Why a plan with units outside the player's command has no allied side all the same.
        internal enum NoAllies
        {
            // It has one, or no unit of his side is outside his command.
            None,
            // The battle AI is off: every battle is the classic one, the allied units under his orders.
            BattleAiOff,
            // This game version has no named sides.
            GameHasNoSides,
            // Every marked unit is one the game doesn't have: left out of the mission.
            NoneWritten,
        }

        // (Allied battle AI, package 2) What settling a plan came to, for the session and its log line: whether the mission has an
        // allied side; how many units of the player's side the campaign has outside his command in this battle (Marked), how many are
        // allied in the mission (Units: 0 without an allied side), why none though some were marked (Why), and each allied group's
        // battle orders in a line ("Escort Flotilla 3: Hold, charging what its side finds; its campaign order: mission Hunt", Orders;
        // never null).
        internal readonly struct Settled
        {
            public readonly bool Allied;
            public readonly int Marked, Units;
            public readonly NoAllies Why;
            private readonly IReadOnlyList<string> _orders;

            public IReadOnlyList<string> Orders => _orders ?? Array.Empty<string>();

            public Settled(bool allied, int marked, int units, NoAllies why, IReadOnlyList<string> orders)
            {
                Allied = allied;
                Marked = marked;
                Units = units;
                Why = why;
                _orders = orders;
            }
        }

        // (The session, before the mission is written; (Allied battle AI, package 2) the one way, for the session and the tests alike)
        // The plan settled for its mission, from the campaign (`sim`: its state, its water for the allies' ways; null: no campaign, no
        // unit allied): the allies' battle orders of an earlier settling off (a plan whose mission is written a second time is settled
        // as if for the first), marked again, then, with no allied side (AlliedSide; `gameHasSides` false: this game version has no
        // named sides, asked only with a marked unit and the battle AI on), unmarked; with one, its groups given their battle orders
        // from their campaign orders and its flights their mission type (BattleOrders.Allies).
        public static Settled Settle(CampaignSim sim, BattlePlan plan, bool battleAi, Func<bool> gameHasSides, Func<BattleUnit, bool> written = null)
        {
            if (plan == null)
                return default;
            BattleOrders.Release(plan);
            Mark(sim?.State, plan);
            int marked = plan.Units.Count(u => u.Allied);
            NoAllies why = marked == 0 ? NoAllies.None
                : !battleAi ? NoAllies.BattleAiOff
                : gameHasSides != null && !gameHasSides() ? NoAllies.GameHasNoSides
                : !AlliedSide(plan, battleAi, written) ? NoAllies.NoneWritten
                : NoAllies.None;
            if (marked == 0 || why != NoAllies.None)
            {
                Unmark(plan);
                return new Settled(false, marked, 0, why, null);
            }
            Func<GeoPoint, double> seabed = sim.Battles.Seabed?.Around(plan.Engagement.Point) is Seabed water ? water.DepthM : (Func<GeoPoint, double>)null;
            List<string> orders = BattleOrders.Allies(plan, sim.State, sim.Nav, seabed);
            return new Settled(true, marked, plan.Units.Count(u => u.Allied), NoAllies.None, orders);
        }

        // The markers of a plan, from nothing (the class comment's rules).
        public static void Mark(CampaignState state, BattlePlan plan)
        {
            Unmark(plan);
            string player = plan?.Engagement?.PlayerSideId;
            if (player == null || state?.Command?.HumanOnly == true)
                return;
            // (Allied battle AI, package 2) A Battle AI test battle: never by the campaign's command tree (package 1's rule), only the
            // groups its scenario itself names as allies (BattlePlan.TestAllies: task forces and flights by id), then the rules below
            // as for any battle (a carrier's aircraft with her, none allied without a unit of the tester's own).
            bool test = plan.TestBattle;
            // ((1.0.1 package 7, item 9) The Options' "Disable friendly AI in battle" ticked: none.)
            if (test ? plan.TestAllies == null || plan.TestAllies.Count == 0
                    : FriendlyAiOff || !CommandBattles.AlliesPossible(state, player))
                return;
            List<BattleUnit> ours = plan.Units.Where(u => u.SideId == player).ToList();
            // ((Item 7) His own commanders' battle he joined with units he runs himself: their groups and flights beside him.)
            bool joined = !test && CommandBattles.JoinsOwnOnly(state, plan.Engagement, ours.Select(u => (Mover)u.TaskForce ?? u.Flight));
            foreach (BattleUnit unit in ours)
                unit.Allied = test ? ((Mover)unit.TaskForce ?? unit.Flight) is Mover mover && plan.TestAllies.Contains(mover.Id)
                    : !Commands(state, unit) || joined && CommandBattles.CommandersRun(state, (Mover)unit.TaskForce ?? unit.Flight);
            // 1. A SEAL insertion's boats, with their group.
            if (plan.Engagement.Insertion is Insertion job)
                foreach (BattleUnit unit in ours.Where(u => job.Boats.Contains(u.Tag) || u.TaskForce != null && u.TaskForce.Id == job.TaskForceId))
                    unit.Allied = false;
            // 2. Home pairs: (a) the home of one of his own aircraft is his, a carrier with her task force; (b) every aircraft is of its home's side.
            var byTag = new Dictionary<string, BattleUnit>();
            foreach (BattleUnit unit in ours.Where(u => u.Tag != null))
                byTag[unit.Tag] = unit;
            HomePairs(ours, u => u.Kind == BattleUnitKind.Aircraft, u => u.HomeTag != null && byTag.TryGetValue(u.HomeTag, out BattleUnit home) ? home : null,
                      u => u.TaskForce, u => u.Allied, (u, allied) => u.Allied = allied);
            // 3. A landing's battalions ashore with their landing ship.
            foreach (BattleUnit landed in ours.Where(u => u.Kind == BattleUnitKind.Land && u.AshoreShipId != 0))
                if (ours.FirstOrDefault(u => u.Hull != null && u.Hull.Id == landed.AshoreShipId && u.Kind != BattleUnitKind.Land) is BattleUnit ship)
                    landed.Allied = ship.Allied;
            // 4. No unit of his own: none allied.
            if (ours.All(u => u.Allied))
                Unmark(plan);
        }

        // ((1.0.1 package 7, item 7) Rule 2, the home pairs, on any units: Mark's on a plan's, CommandBattles.AlliedIn's
        // on the Deploy tab's groups, flights and the fields they are bound for, so that the two cannot differ. (a) An aircraft of his own (not
        // allied) homed on an allied home makes that home his, and with it every unit of its group (`group`: a carrier with her task force);
        // (b) then every aircraft is of its home's side. `home`: an aircraft's home among `units` (null: none in the battle).
        internal static void HomePairs<T>(List<T> units, Func<T, bool> aircraft, Func<T, T> home, Func<T, object> group, Func<T, bool> allied, Action<T, bool> setAllied)
            where T : class
        {
            foreach (T plane in units.Where(u => aircraft(u) && !allied(u)).ToList())
                if (home(plane) is T at && allied(at))
                {
                    object of = group(at);
                    foreach (T with in units.Where(u => u == at || of != null && Equals(group(u), of)).ToList())
                        setAllied(with, false);
                }
            foreach (T plane in units.Where(aircraft))
                if (home(plane) is T at)
                    setAllied(plane, allied(at));
        }

        // Whether the player commands a unit of his side, by where it comes from in the campaign.
        private static bool Commands(CampaignState state, BattleUnit unit) =>
            unit.TaskForce != null ? Career.Commands(state, unit.TaskForce)
            : unit.Flight != null ? Career.Commands(state, unit.Flight)
            : unit.Squadron != null ? Career.CommandsSquadron(state, unit.Squadron)
            : unit.AshoreShipId != 0 ? state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == unit.AshoreShipId)) is TaskForce group && Career.Commands(state, group)
            : unit.BaseId != null && Career.CommandsBase(state, unit.BaseId);
    }
}
