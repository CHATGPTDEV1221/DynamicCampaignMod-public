using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicCampaignMod.Game.Battle
{
    // A campaign battle fought in Sea Power's tactical game:
    // 1. launch: write the mission, take the campaign map down, load the mission (the game's own loader);
    // 2. during the battle a watcher in the battle scene notes every tagged unit it sees, and the game time;
    // 3. on the debrief's exit (patched): destroyed = seen but no longer alive (units that never spawned are
    //    left alone) and the rounds the survivors fired, into the campaign (left early or with the enemy in reach, the
    //    rest is auto-resolved: BattleExit); then unload the battle and load the campaign map again.
    // Airliners over the battle are watched too (not campaign units): one shot down costs its shooter renown.
    internal static partial class BattleSession
    {
        private const int BattleSceneIndex = 2;

        public static BattlePlan Plan { get; private set; }
        public static bool Active => Plan != null;
        private static readonly BattleHandoff Handoff = new BattleHandoff();
        private static int _attempt;
        // After settlement the original plan is no longer active. Retain only
        // the return destination while a failed write waits for an explicit retry.
        private static GeoPoint? _pendingReturn;
        private static BattleReturn _returnOwner;
        internal static void RetireDebrief() => _returnOwner = null;
        internal static bool CanRetrySave => _returnOwner?.Owns(CampaignSession.Sim) == true;
        internal static bool OwnDebrief(object model = null) => _returnOwner != null && OwnDebrief(_returnOwner, model);
        private static bool OwnDebrief(BattleReturn owner, object model)
        {
            var scene = SceneManager.GetSceneByBuildIndex(BattleSceneIndex);
            return scene.isLoaded && Singleton<MissionManager>.InstanceExists() &&
                Singleton<MenuSystemViewModel>.InstanceExists() &&
                Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MissionDebriefView view &&
                (model == null || ReferenceEquals(view.DataContext, model)) &&
                owner.Current(CampaignSession.Sim, scene.handle, Singleton<MissionManager>.Instance, view, view.DataContext);
        }
        internal static bool WaitingForResultSave => _pendingReturn.HasValue;
        private static BattleLaunch _launch;
        private static float _launchAt;
        private static Action _launchRefused;
        private static Action _retryReturn;
        internal static bool ReturnBlocked => _retryReturn != null;
        internal static void RetryReturn() => _retryReturn?.Invoke();

        internal static void CheckLaunch()
        {
            if (_launch != null && !_launch.Leaving && Time.realtimeSinceStartup - _launchAt >= 30)
                RefuseLaunch(_launch);
        }

        private static void RefuseLaunch(BattleLaunch ticket)
        {
            if (ticket != _launch) return;
            bool ours = ticket.Current(CampaignSession.Sim, _attempt);
            bool reversible = ticket.Retire() && ours && CampaignSession.Active && CampaignSession.InCampaignScene &&
                ticket.OnMap(CampaignSession.UI, CampaignSession.CampaignScene.handle) &&
                ReferenceEquals(Plan?.Engagement, CampaignSession.Sim.State.PendingEngagement);
            var refused = _launchRefused;
            _launch = null;
            _launchRefused = null;
            if (!ours) return;
            if (!reversible)
            {
                // Partial teardown cannot safely be rerun. Leave recovery armed.
                CampaignSession.InterruptedTransition(LoadAttempt.Purpose.Launch);
                return;
            }
            try { Reset(dropTest: false); }
            finally { refused?.Invoke(); }
        }
        public static bool NeedsRecovery(CampaignSim sim) => sim?.Recovery.Failed == true;
        public static bool NeedsVerifiedSave(CampaignSim sim) => sim?.Recovery.AwaitingSave == true;
        public static void Saved(CampaignSim sim) => sim?.Recovery.Saved();
        public static bool SharedBattle => Handoff.Active;
        internal static int SharedAttempt => _attempt;
        private static bool Opposed => Handoff.Mode == BattleMode.Opposed;

        public static void PrepareSharedBattle(BattlePlan plan)
        {
            var mode = SharedCampaign.Mode;
            if (mode == BattleMode.Solo || plan.TestBattle) return;
            if (Handoff.Active || NeedsRecovery(CampaignSession.Sim) || NeedsVerifiedSave(CampaignSession.Sim))
                throw new InvalidOperationException("Finish the previous battle first.");
            int attempt = Handoff.Begin(plan.Engagement, mode, CampaignSession.Sim.Recovery.Prepared(plan.Engagement));
            if (attempt == 0) throw new InvalidOperationException("This encounter cannot be shared.");
            try
            {
                Saves.ProtectCheckpoint();
                _attempt = attempt;
            }
            catch
            {
                Handoff.Abort(attempt);
                throw;
            }
        }

        public static void CancelSharedBattle()
        {
            Handoff.Abort(_attempt);
            _attempt = 0;
        }

        private static readonly HashSet<string> Seen = new HashSet<string>();
        // Each tagged unit's rounds when first seen in the battle (Count), to tell what it fired.
        private static readonly Dictionary<string, Dictionary<string, int>> StartCounts = new Dictionary<string, Dictionary<string, int>>();
        // The units whose start has been taken (rounds counted, damage carried in applied): once each, armed or not.
        private static readonly HashSet<string> Entered = new HashSet<string>();
        // When each was first seen (units load their weapons over a moment: counted 2 s later).
        private static readonly Dictionary<string, float> FirstSeen = new Dictionary<string, float>();
        // The battle's clock in seconds of game time (game 0.8.3: GameTime.missionElapsedTime; GameTime.time before).
        private static float MissionTime => (float)GameTime.missionElapsedTime;
        private static float _startTime = -1;

        // The battle's airliners (tagged, not campaign units): their names in the battle once seen, and those shot down,
        // by which side (null: not known). Who fired is not kept on an aircraft that dies: the game credits a kill of a
        // civilian to the shooter's task force at the hit (Taskforce._civKillScore, by the unit's score value); a rise of
        // our or the enemy's tally by the airliner's own score value, within KillWindowSeconds (game time) before it is
        // found destroyed, names the side (the latest such rise; others, a merchant sunk, are not taken for it).
        private const float KillWindowSeconds = 300;
        private static readonly Dictionary<string, string> AirlinerNames = new Dictionary<string, string>();
        private static readonly List<(string Tag, string BySideId, string Name)> Downed = new List<(string, string, string)>();
        private static readonly Dictionary<string, float> AirlinerScores = new Dictionary<string, float>();
        private static readonly List<(float At, bool Ours, bool Allied, float Score)> CivilianKills = new List<(float, bool, bool, float)>();
        private static float _ourCivilian = -1, _theirCivilian = -1, _alliedCivilian = -1;
        // ((1.0.1 package 5, item 14) The neutral merchants and fishing boats watched the same
        // way (their tags in AirlinerNames too, the names kept as seen): those found sunk, put down to a kill of their score value as an airliner
        // is (the allies' kills told apart: no promotion points lost for them), for Battles.NeutralShipsSunk; one with no such kill, to no one.)
        private static readonly HashSet<string> ShipTags = new HashSet<string>();
        private static readonly List<(string Tag, string BySideId, string Name, bool ByAllies)> ShipsSunk = new List<(string, string, string, bool)>();
        // ((Item 14) The neutral vessels seen sinking whose kill hasn't been credited yet, by tag: when first seen so.)
        private static readonly Dictionary<string, float> SinkingSince = new Dictionary<string, float>();

        // A neutral vessel seen sinking: put down to the latest civilian kill of its score value; none yet, it waits (SinkingAttribution.Waits)
        // for at most KillWindowSeconds, or until the battle is left, before it is put down to no one.
        private static void SettleSinking(BattlePlan plan, string tag, float now, bool final)
        {
            if (!SinkingSince.TryGetValue(tag, out float since))
                SinkingSince[tag] = since = now;
            float score = AirlinerScores.TryGetValue(tag, out float s) ? s : 0;
            int kill = SinkingAttribution.Match(CivilianKills, score);
            if (SinkingAttribution.Waits(since, now, kill >= 0, final, KillWindowSeconds))
                return;
            string by = null;
            bool byAllies = false;
            if (kill >= 0)
            {
                by = CivilianKills[kill].Ours ? plan.Engagement.PlayerSideId : plan.Engagement.EnemySideId;
                byAllies = CivilianKills[kill].Allied;
                CivilianKills.RemoveAt(kill);
            }
            SinkingSince.Remove(tag);
            ShipsSunk.Add((tag, by, AirlinerNames.TryGetValue(tag, out string name) ? name : null, byAllies));
            Plugin.Log.LogInfo($"Neutral vessel {tag} ({name}) sunk, by {by ?? "unknown"}{(byAllies ? " (the allies)" : "")}, {now - since:0} s after it was seen sinking.");
        }

        // (0.22 R4) The battle's spy ship (Core/Sim/SpyShips: tagged, no campaign unit): not counted among the units in play nor
        // destroyed with them; found sunk at the debrief's exit, Battles.SpiesSunk rewards it.
        private static readonly HashSet<string> SpyTags = new HashSet<string>();

        // (0.23, seen in a test: a neutral started on an island and another sailed across Goto; fixed in full) The battle's merchants,
        // fishing boats and spy ship (tagged, no campaign units), as ships of the plan's for the afloat check and the keel watch alone
        // (CheckAfloat, WatchKeels): by tag, a stand-in each (NeutralShip).
        private static readonly Dictionary<string, BattleUnit> NeutralShips = new Dictionary<string, BattleUnit>();

        // A tagged unit that is no campaign unit: an airliner, a spy ship, (0.23) a merchant or a fishing boat.
        private static bool NotCampaign(string tag) => AirlinerNames.ContainsKey(tag) || SpyTags.Contains(tag) || NeutralShips.ContainsKey(tag);

        // A neutral vessel's stand-in: a ship of no side but the spy ship's, its kind for its group's name, boats fishing together one
        // group led by the first (BesideLeader).
        private static BattleUnit NeutralShip(NeutralUnit neutral, int shipIndex) => new BattleUnit
        {
            Tag = neutral.Tag, SideId = neutral.SideId, UnitIni = neutral.UnitIni, Kind = BattleUnitKind.Ship, Position = neutral.Position,
            GroupName = neutral.Kind == NeutralKind.Spy ? "spy ship" : neutral.Kind == NeutralKind.Fishing ? "fishing boats" : "merchant",
            GroupId = -1 - neutral.GroupId, ShipIndex = shipIndex,
        };

        // The mission file of the battle under way (0.22: the battle scene loaded with another, the pause menu's Load, isn't
        // ours: OnSceneLoaded).
        private static string _missionPath;

        // The battle's mission written (Launch's first part, before anything is taken down: 0.22, a failure here left the
        // deployment scene with every window closed and an autosave made). Throws when it can't be.
        public static string WriteMission(BattlePlan plan, string title)
        {
            var leftOut = new List<string>();
            // ((0.25, Battle AI overhaul) The groups the battle AI drives, with its option on: their charges and withdrawals are its own,
            // not the mission's triggers. Null: the classic battle, written as before.)
            // ((Allied battle AI, package 2) In two steps: whether the battle AI commands this battle at all (BattleAiFor), then, once the
            // plan is settled, the groups it drives (CommandedAfterSettle: an allied group has its battle orders, and so its place among
            // them, only from the settling; taken before it, the set held no allied group, and a mission written a second time would
            // have kept the ids of its first settling).)
            bool battleAi = BattleAiFor();
            BattleMode shared = plan.TestBattle ? BattleMode.Solo : SharedCampaign.Mode;
            if (shared == BattleMode.Opposed)
            {
                if (plan.Engagement.Landing != null || plan.Engagement.Insertion != null ||
                    plan.Units.Any(u => u.TaskForce?.Convoy != null || u.Kind == BattleUnitKind.Submarine ||
                        u.Kind == BattleUnitKind.Aircraft))
                    throw new InvalidOperationException("Opposed play requires a surface engagement without convoys, aircraft or landings.");
                battleAi = false;
            }
            // ((Allied battle AI, package 1) Whether it has an allied side: BattleSession.Sides. Settled before it is written, so that the
            // mission and the plan agree on who is allied.)
            var stores = CampaignSession.Sim.Catalog as MissionWriter.IShipStores;
            SettleAllies(plan, battleAi, stores);
            _commanded = CommandedAfterSettle(plan, battleAi);
            if (shared != BattleMode.Solo && _commanded != null)
                foreach (var unit in plan.Units)
                    if (unit.SideId == plan.Engagement.PlayerSideId) _commanded.Remove(unit.GroupId);
            // ((1.0.5 fix, a game not in English) The game's language with it: the mission's texts once more under it (MissionWriter.Write).)
            string path = MissionWriter.Write(plan, title, Path.Combine(CampaignSession.Folder, "battles"), stores, leftOut, _commanded,
                Singleton<LanguageResourceHandler>.Instance.Language, shared);
            int alliedGroups = _commanded == null ? 0 : plan.Units.Where(u => _commanded.Contains(u.GroupId) && BattleSides.IsAlliedKey(CommandKey(u))).Select(u => u.GroupId).Distinct().Count();
            Plugin.Log.LogInfo(_commanded == null ? Core.BattleAI.AiTestLog.ClassicLine + " (scripted orders and triggers)" +(_classicWhy != null ? $", the Battle AI option on but unavailable (no {_classicWhy})." : ".")
                                   : $"Battle: the new battle AI commands {_commanded.Count - alliedGroups} of the computer's surface groups (their charges and withdrawals its own).");
            if (alliedGroups > 0)
                Plugin.Log.LogInfo($"Battle: the allied battle AI commands {alliedGroups} surface group(s) of ours under other commanders.");
            // ((0.25, Battle AI overhaul, package C) Its air operations with it, its game members there: BattleSession.AirOps.)
            _airOpsWritten = _commanded != null && GameFacts.Has(GameFacts.BattleAiAir);
            if (_commanded != null && !_airOpsWritten)
                Plugin.Log.LogWarning("Battle AI: the game members of its air operations are missing; the computer's carriers and airfields fly as the game's own.");
            // ((0.25, Battle AI overhaul, package D) Its submarines and its ASW with it, each with its game members: BattleSession.Submarines,
            // BattleSession.Asw. Nothing of them is in the mission: classic or not, it is written the same.)
            _subOpsWritten = _commanded != null && GameFacts.Has(GameFacts.BattleAiSubs);
            _aswOpsWritten = _commanded != null && GameFacts.Has(GameFacts.BattleAiAsw);
            if (_commanded != null && !(_subOpsWritten && _aswOpsWritten))
                Plugin.Log.LogWarning($"Battle AI: the game members of its {(!_subOpsWritten ? "submarines" : "")}{(!_subOpsWritten && !_aswOpsWritten ? " and " : "")}{(!_aswOpsWritten ? "ASW" : "")} are missing; those are the game's own.");
            if (leftOut.Count > 0)
                Plugin.Log.LogWarning($"Battle: left out, the game has no such unit: {string.Join(", ", leftOut)}.");
            if (plan.LandUnitsLeftOut.Count > 0)
                Plugin.Log.LogWarning($"Battle: land units left out, no land to stand on near their base: {string.Join(", ", plan.LandUnitsLeftOut)}.");
            // (0.23: airbases in battles) The fields written (Core/Sim/BattleFields), and the aircraft homed on each.
            List<BattleUnit> fields = plan.Units.Where(u => u.Kind == BattleUnitKind.Field).ToList();
            if (fields.Count > 0)
                Plugin.Log.LogInfo($"Battle: {fields.Count} airfields: " + string.Join(", ", fields.Select(f => $"{f.GroupName} ({f.SideId}, {f.UnitIni} {f.Variant}, heading {f.HeadingDeg:0}, "
                                                                                                       + $"{plan.Units.Count(u => u.HomeTag == f.Tag)} aircraft homed on it)")) + ".");
            if (plan.LandUnitsOffFields.Count > 0)
                Plugin.Log.LogInfo($"Battle: land units that stood on a field: {string.Join("; ", plan.LandUnitsOffFields)}.");
            // (0.22: the ships in port do not spawn on land: Core/Sim/Battles.Afloat.)
            if (plan.ShipsMovedAfloat.Count > 0)
                Plugin.Log.LogInfo($"Battle: ships' starts moved into open water: {string.Join(", ", plan.ShipsMovedAfloat)}.");
            if (plan.ShipsNotAfloat.Count > 0)
                Plugin.Log.LogWarning($"Battle: ships starting with no open water near (checked again in the battle): {string.Join(", ", plan.ShipsNotAfloat)}.");
            // (0.24.3) The AI orders the mod wrote (BattlePlan.AiNotes): spotters, raids and who joined them.
            foreach (string note in plan.AiNotes)
                Plugin.Log.LogInfo($"Battle: AI order: {note}.");
            return path;
        }

        // Once a battle is under way (0.22: a double click on PLAY BATTLE launched it twice, two loads at once).
        public static void Launch(BattlePlan plan, string path, Action refused = null)
        {
            if (Active)
            {
                Plugin.Log.LogWarning("Battle: already launched; the second launch ignored.");
                return;
            }
            Plugin.Log.LogInfo($"Battle: {plan.Units.Count} units, mission {path}.");
            // ((0.25, package G) Anything failing before the load starts drops the battle again (Reset): it stayed
            // "under way", the campaign map frozen (its UI waits while a battle is active) and PLAY BATTLE refused for good. A test the
            // caller ends itself (AiTestBattles.Launch).)
            BackgroundSceneController scenes;
            try
            {
                if (Handoff.Active)
                {
                    _launch = new BattleLaunch(CampaignSession.Sim, _attempt, CampaignSession.UI, CampaignSession.CampaignScene.handle);
                    _launchRefused = refused;
                    _launchAt = Time.realtimeSinceStartup;
                }
                Prepare(plan, path);
                scenes = Singleton<BackgroundSceneController>.Instance;
                if (!Handoff.Active)
                {
                    scenes.StartCoroutine(LeaveThenLoad(scenes));
                    return;
                }
                var ticket = _launch;
                var run = scenes.StartCoroutine(LeaveThenLoad(scenes, ticket));
                if (run == null && ticket == _launch && !ticket.Leaving) RefuseLaunch(ticket);
            }
            catch
            {
                if (_launch != null) { RefuseLaunch(_launch); return; }
                Reset(dropTest: false);
                throw;
            }
        }

        // Launch's first part: the battle under way, its watches reset, the mission's path for the game's loader.
        private static void Prepare(BattlePlan plan, string path)
        {
            Plan = plan;
            _missionPath = path;
            NightSight.Reset();
            Seen.Clear();
            StartCounts.Clear();
            Entered.Clear();
            FirstSeen.Clear();
            ResetAshore();
            ResetAfloat();
            ResetKeels();
            ResetEvasions();
            ResetConvoys();
            ResetCommander();
            // ((0.25, Battle AI package J) The enemy's intentions for the battle report, from its commanders' decision log.)
            StartIntentions(plan);
            ResetDips();
            ResetFuel();
            ResetFields();
            ResetWings();
            ResetDeckFire();
            // ((Rework SAR) The rafts' origins and pick-ups: each attempt watched from its start.)
            ResetRescues();
            FailedOnce.Clear();
            _loadDone = false;
            _sceneLoads = 0;
            _carriers = null;
            _startTime = -1;
            ResetAirliners(plan);
            // ((Allied battle AI, package 4) No kill noted yet: BattleSession.Credit.)
            ResetCredit();
            ResetEnd();
            SpyTags.Clear();
            SpyTags.UnionWith(plan.Neutrals.Where(n => n.Kind == NeutralKind.Spy && !string.IsNullOrEmpty(n.Tag)).Select(n => n.Tag));
            if (SpyTags.Count > 0)
                Plugin.Log.LogInfo($"Battle: a spy ship shadows it ({string.Join(", ", plan.Neutrals.Where(n => n.Kind == NeutralKind.Spy).Select(n => n.UnitIni))}).");
            NeutralShips.Clear();
            foreach (IGrouping<int, NeutralUnit> group in plan.Neutrals
                         .Where(n => !string.IsNullOrEmpty(n.Tag) && (n.Kind == NeutralKind.Merchant || n.Kind == NeutralKind.Fishing || n.Kind == NeutralKind.Spy))
                         .GroupBy(n => n.Kind == NeutralKind.Spy ? -1 : n.GroupId))
                foreach (var (neutral, i) in group.Select((n, i) => (n, i)))
                    NeutralShips[neutral.Tag] = NeutralShip(neutral, i);
            // (Game 0.9) The game's own way to name the mission it is about to load: it also mounts the mission's own file layers
            // (<mission>_data, <mission>_briefing) and gives back the path to load, ours unchanged (no bundle sits above our folder).
            // currentMissionFilePath can no longer be set from outside.
            _missionPath = Globals.OpenMission(path) ?? path;
            SceneManager.sceneLoaded += OnSceneLoaded;
            UnityErrors.Relay(true);
        }

        // The campaign map must be gone before the game's mission loader starts, not as one of its steps: the
        // loader binds its waits to the SceneCreator and TerrainManager of the moment, which would otherwise be
        // made in the campaign scene and destroyed with it (the load then waited forever).
        private static IEnumerator LeaveThenLoad(BackgroundSceneController scenes, BattleLaunch ticket = null)
        {
            if (ticket != null && ticket != _launch) yield break;
            Scene previous = CampaignSession.CampaignScene;
            IEnumerator Leave()
            {
                if (ticket != null && (ticket != _launch || !previous.isLoaded || previous.handle != CampaignSession.CampaignScene.handle ||
                    !ticket.Leave(CampaignSession.Sim, _attempt, CampaignSession.UI, previous.handle))) yield break;
                bool finished = false;
                try
                {
                    var leave = CampaignSession.LeaveForBattle();
                    while (leave.MoveNext()) yield return leave.Current;
                    finished = true;
                }
                finally
                {
                    if (!finished && ticket != null) RefuseLaunch(ticket);
                }
            }

            bool requested = false;
            try
            {
                yield return scenes.StartCoroutine(Singleton<LoadScreen>.Instance.ExecuteLoadScreen(new List<LoadAction>
                {
                    new LoadAction(0, "Leaving the campaign map", Leave()),
                }));
                if (ticket != null && (ticket != _launch || !ticket.Request(CampaignSession.Sim, _attempt,
                    !previous.isLoaded && !CampaignSession.InCampaignScene && !CampaignSession.Active))) yield break;
                BrokenObjectsWatch.BeforeBattle(CampaignSession.Sim?.State);
                Plugin.Log.LogInfo("Loading the battle.");
                MissionManager.DoLoad();
                requested = true;
            }
            finally
            {
                if (ticket != null && !requested) RefuseLaunch(ticket);
            }
        }

        // Also after the debrief's "restart mission", which loads the battle scene again. A battle scene of another mission
        // (the pause menu's Load, which campaign battles hide, BattlePauseMenuPatch; anything else) ends ours: nothing of it is
        // watched or brought into the campaign (0.22: its debrief exit was taken for ours).
        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.buildIndex != BattleSceneIndex || !Active)
                return;
            if (_launch != null)
            {
                _launch.Retire();
                _launch = null;
                _launchRefused = null;
            }
            if (!SamePath(Globals.currentMissionFilePath, _missionPath))
            {
                Plugin.Log.LogWarning($"Battle: the game loaded another mission ({Globals.currentMissionFilePath}); the campaign battle is over without a result.");
                Abandon();
                // (And the player told, once that mission is up: 0.22, only logged.)
                var notice = new GameObject("Dynamic Campaign Battle Notice");
                SceneManager.MoveGameObjectToScene(notice, scene);
                notice.AddComponent<AbandonedNotice>();
                return;
            }
            Seen.Clear();
            StartCounts.Clear();
            Entered.Clear();
            FirstSeen.Clear();
            ResetAshore();
            ResetAfloat();
            ResetKeels();
            ResetEvasions();
            ResetConvoys();
            // ((0.25, Battle AI overhaul) A restart: its commander starts afresh, the same groups its.)
            ResetCommander();
            // ((Package J) Its intentions too.)
            StartIntentions(Plan);
            ResetDips();
            ResetFuel();
            ResetFields();
            ResetWings();
            ResetDeckFire();
            // ((Rework SAR) The rafts' origins and pick-ups: each attempt watched from its start.)
            ResetRescues();
            FailedOnce.Clear();
            _loadDone = false;
            _carriers = null;
            _startTime = -1;
            // (0.25) The airliners too: a restart kept the abandoned attempt's airliners shot down (renown lost at the
            // exit for one flying in the restart) and its civilian-kill baselines (a kill in the restart put down to "not known").
            ResetAirliners(Plan);
            // ((Allied battle AI, package 4) And the kills noted by side: the abandoned attempt's are not this one's.)
            ResetCredit();
            ResetEnd();
            // ((Rework G8) A SEAL insertion's clock from zero.)
            ResetSeal();
            // (0.22: docs/SMOKE-TEST.md.)
            Plugin.Log.LogInfo(++_sceneLoads == 1 ? $"Battle scene loaded: {Plan.Units.Count} campaign units to watch."
                : $"Battle restarted from its debrief (load {_sceneLoads}): watched again from its start.");
            var host = new GameObject("Dynamic Campaign Battle Watcher");
            SceneManager.MoveGameObjectToScene(host, scene);
            host.AddComponent<Watcher>();
        }

        // The game's message box in the mission loaded over a campaign battle, once its load is over (the load screen waits
        // on any window open at its end, and its view, MainGameView, is the new mission's only then); given up after a while.
        private sealed class AbandonedNotice : MonoBehaviour
        {
            private const float GiveUpSeconds = 120, AfterLoadSeconds = 2;
            private float _started = -1, _loaded = -1;

            private void Update()
            {
                float now = Time.unscaledTime;
                if (_started < 0)
                    _started = now;
                if (now - _started > GiveUpSeconds)
                {
                    Destroy(gameObject);
                    return;
                }
                bool up = Singleton<GameMain>.InstanceExists() && Singleton<GameMain>.Instance._initialized
                          && Singleton<LoadScreen>.InstanceExists() && Singleton<LoadScreen>.Instance.LoadPercent >= 100f && MainGameView.Instance != null;
                if (!up)
                {
                    _loaded = -1;
                    return;
                }
                if (_loaded < 0)
                    _loaded = now;
                if (now - _loaded < AfterLoadSeconds)
                    return;
                GameFacts.ShowMessage(MainGameView.Instance, "Campaign battle ended",
                    "Another mission was loaded over the campaign's battle: the battle is over without a result. "
                    + "To take the campaign up again, choose Continue on its start screen (it loads the autosave made before the battle).");
                Destroy(gameObject);
            }
        }

        private sealed class Watcher : MonoBehaviour
        {
            private float _nextLook;

            private void Update()
            {
                // ((0.25, Battle AI package L1) Each frame, its helm: the battle's grid built and sampled, its searches landed (HelmFrame:
                // its own try).)
                // ((Package L3) And the commander's look under way, a stage a frame (CommanderFrame), each timed.)
                if (_loadDone && Plan != null && !Opposed)
                {
                    FrameTimed("the helm's frame", HelmFrame);
                    CommanderFrame();
                    // ((Package L5) Its air stations due, a few a frame (BattleSession.AirOps).)
                    FrameTimed("its air stations' frame", AirStationsFrame);
                }
                if (Time.unscaledTime < _nextLook || !Singleton<ObjectsManager>.InstanceExists())
                    return;
                _nextLook = Time.unscaledTime + (float)LookSeconds;
                TickStart();
                int before = Seen.Count;
                // (0.22) Each part on its own, in a method of its own (NoInlining: one compiled
                // against a game member an update took away fails at its call, here, inside the try), logged once: one failing no
                // longer ends the look, nor starves the parts after it (the no-enemy prompt behind the air wings). A part that has
                // failed is left out for the rest of the battle (Failed; its own catch reports there too), and
                // one whose game members are missing isn't called at all (GameFacts.Has).
                if (!HasFailed(SeenPart))
                    try { NoteSeen(); } catch (Exception e) { Failed(SeenPart, e); }
                if (!HasFailed(AirlinersPart))
                    try { WatchAirliners(Plan); } catch (Exception e) { Failed(AirlinersPart, e); }
                if (!HasFailed(EnterPart))
                    try { EnterUnits(); } catch (Exception e) { Failed(EnterPart, e); }
                Lap("units in play");
                if (_startTime < 0 && Seen.Count > 0)
                    _startTime = MissionTime;
                if (before == 0 && Seen.Count > 0)
                    Plugin.Log.LogInfo($"Battle started: {Seen.Count} of {Plan?.Units.Count} campaign units in play.");
                // The ground and the ships checked only once the game's mission load is over: its ships
                // spawned one by one, their formations placed and the terrain loaded (SceneCreator.IsLoadingDone); their give-up
                // clocks start then.
                // (0.22 R4: the member looked for here, at the call, so that LoadDone itself, compiled against
                // IsLoadingDone, is never called when the game has no such member: it would fail to compile, noisily, at its call.)
                if (!_loadDone)
                {
                    try { _loadDone = !GameFacts.Has(GameFacts.LoadDone) || LoadDone(); } catch (Exception e) { _loadDone = true; Failed("waiting for the mission's load", e); }
                    if (_loadDone)
                    {
                        Plugin.Log.LogInfo("Battle: the mission's load is over; land units and ships checked now.");
                        // ((1.0.1 package 7) The campaign's loadout years on the game's decks: ApplyLoadoutYears.)
                        try { ApplyLoadoutYears(); } catch (Exception e) { Failed("the campaign's loadout years", e); }
                    }
                }
                if (_loadDone && !_ashoreChecked && !HasFailed(AshorePart) && GameFacts.Has(GameFacts.Ashore))
                    try { CheckAshore(); } catch (Exception e) { _ashoreChecked = true; Failed(AshorePart, e); }
                if (_loadDone && !_afloatChecked && !HasFailed(AfloatPart) && GameFacts.Has(GameFacts.Afloat))
                    try { CheckAfloat(); } catch (Exception e) { _afloatChecked = true; Failed(AfloatPart, e); }
                Lap("the mission's load, ashore, afloat");
                // (0.23) The AI's ships kept off shallows, once the ships are checked afloat.
                if (_loadDone && (_afloatChecked || !GameFacts.Has(GameFacts.Afloat)) && !HasFailed(KeelPart) && GameFacts.Has(GameFacts.Keels))
                    try { WatchKeels(); } catch (Exception e) { Failed(KeelPart, e); }
                if (_loadDone && !HasFailed(CloseAboardPart))
                    try { WatchCloseAboard(); } catch (Exception e) { Failed(CloseAboardPart, e); }
                Lap("keel watch");
                // (0.23) The AI's helicopters' dipping sonars the game leaves down after a dip, raised.
                if (_loadDone && !HasFailed(DipPart) && GameFacts.Has(GameFacts.Dips))
                    try { WatchDips(); } catch (Exception e) { Failed(DipPart, e); }
                Lap("dips");
                // ((0.25, battle fixes item 1) An enemy convoy's turn together let go here whatever its formation's
                // update does: disbanded, its leader gone, or past its time.)
                if (_loadDone && !HasFailed(ConvoyExpiryPart) && GameFacts.Has(GameFacts.Convoys))
                    try { ExpireTurns(); } catch (Exception e) { Failed(ConvoyExpiryPart, e); try { ReleaseTurns(); } catch (Exception) { } }
                Lap("convoy turns");
                // (0.23) Who is aboard a deck (a carrier's too, in any battle), and the fields standing for the homes CheckBingo puts right.
                if (!HasFailed(FieldsPart) && GameFacts.Has(GameFacts.Fields))
                    try { WatchFields(Plan); } catch (Exception e) { Failed(FieldsPart, e); }
                Lap("fields");
                if (!_fuelFailed && GameFacts.Has(GameFacts.Fuel) && GameFacts.Has(GameFacts.Bingo))
                    try { CheckBingo(); } catch (Exception e) { _fuelFailed = true; Failed(BingoPart, e); }
                if (!_fuelFailed && !HasFailed(StrikePart) && GameFacts.Has(GameFacts.StrikeHome))
                    try { CheckStrikes(); } catch (Exception e) { Failed(StrikePart, e); }
                // (0.24.3: aircraft too close retreat to launch their weapons) The enemy's bombers inside
                // their missiles' minimum range of our ships sent out of it.
                if (!_fuelFailed && !HasFailed(StandOffPart) && GameFacts.Has(GameFacts.StandOff) && GameFacts.Has(GameFacts.StrikeHome))
                    try { WatchStandOff(); } catch (Exception e) { Failed(StandOffPart, e); }
                Lap("bingo, strikes, stand-off");
                if (!_wingsFailed && GameFacts.Has(GameFacts.AirWings))
                    try { WatchWings(); } catch (Exception e) { _wingsFailed = true; Failed(WingsPart, e); }
                // ((1.0.3, B12) The ships' own helicopters' rounds, for whose kills they were: BattleSession.Credit.)
                if (!HasFailed(DeckFirePart) && GameFacts.Has(GameFacts.AirWings))
                    try { WatchDeckFire(); } catch (Exception e) { Failed(DeckFirePart, e); }
                Lap("air wings");
                // (0.24.3) The enemy carriers' air: search pairs while their side holds no contact, fighters on our
                // aircraft identified within 100 nm.
                if (!Opposed && !HasFailed(CarrierSearchPart) && GameFacts.Has(GameFacts.CarrierAir))
                    try { WatchCarrierSearches(); } catch (Exception e) { Failed(CarrierSearchPart, e); }
                if (!Opposed && !HasFailed(CarrierFightersPart) && GameFacts.Has(GameFacts.CarrierAir))
                    try { WatchCarrierFighters(); } catch (Exception e) { Failed(CarrierFightersPart, e); }
                Lap("carrier air");
                // (0.25, Battle AI overhaul, package A) The battle AI's commander, with its option on: a look every minute of the battle's
                // clock, its orders given; the classic battle's triggers should it fail (BattleSession.Commander: CommanderLook, FallBack).
                // ((0.25, Battle AI package L3) A ship at the head of every computer surface group (an aircraft the game made its leader put right).)
                if (!Opposed && _loadDone && !HasFailed(LeadersPart) && GameFacts.Has(GameFacts.BattleAiLeaders))
                    try { WatchLeaders(); } catch (Exception e) { Failed(LeadersPart, e); }
                Lap("leaders");
                if (_loadDone && !Opposed)
                    CommanderLook();
                // ((Allied battle AI, package 3) The allied ships the player asked to hold back kept weapons tight (its own try:
                // BattleSession.Requests).)
                if (_loadDone)
                    WeaponsTightLook();
                Lap("commander");
                // ((Package L1) Its helm's look: its ways, courses and formations looked along on the battle's grid, the leaders it doesn't
                // command watched, its carriers on air operations steered, its trace (BattleSession.Helm: its own try).)
                if (_loadDone)
                    HelmLook();
                Lap("helm look");
                // ((0.25.0, the battle AI's first test) Its state told on screen: a classic battle with its option on, a part handed back.)
                if (_loadDone && !HasFailed(AiNoticesPart))
                    try { AiNoticesLook(); } catch (Exception e) { Failed(AiNoticesPart, e); }
                Lap("notices");
                // ((0.25, Battle AI overhaul, package C) Its strikes aimed at its own track, its searches home, the salvos timed on its strikes
                // re-timed to them: BattleSession.AirOps; before the salvos' shots, which go by those times.)
                if (_loadDone)
                    AirLook();
                Lap("air look");
                // ((0.25, Battle AI overhaul, package K) The jamming strobes on the computer side's ships and aircraft, sampled between two
                // looks: BattleSession.Ew.)
                if (_loadDone)
                    EwLook();
                Lap("ew look");
                // ((0.25, Battle AI overhaul, package D) The ASW commander's aircraft sent home after the ASW is given back: BattleSession.Asw.)
                if (_loadDone)
                    AswLook();
                Lap("asw look");
                // ((0.25, Battle AI overhaul, package B) Its salvos' shots at their times on the battle's clock: BattleSession.Salvo.)
                if (_loadDone)
                    SalvoLook();
                Lap("salvo look");
                // (0.23) How near each enemy group came and when it last fired, before the look for enemy left, which goes by it.
                if (!HasFailed(ApproachPart))
                    try { WatchApproach(); } catch (Exception e) { Failed(ApproachPart, e); }
                // (0.23: blockade and hunt groups charge what they detect) And which groups have charged.
                if (!HasFailed(ChargePart) && GameFacts.Has(GameFacts.Charges))
                    try { WatchCharges(); } catch (Exception e) { Failed(ChargePart, e); }
                // (0.23) What our side sees of the enemy: the report names it, and it becomes campaign contacts.
                if (!HasFailed(SightingsPart) && GameFacts.Has(GameFacts.Contacts))
                    try { WatchSightings(); } catch (Exception e) { Failed(SightingsPart, e); }
                if (!HasFailed(EnemyPart))
                    try { CheckEnemyGone(); } catch (Exception e) { Failed(EnemyPart, e); }
                // ((1.0.4) In Career, his command out of the fight while the allied commanders fight on: BattleSession.LeftToAllies.)
                if (!HasFailed(AlliesPart))
                    try { CheckLeftToAllies(); } catch (Exception e) { Failed(AlliesPart, e); }
                Lap("approach, charges, sightings, enemy left");
                // ((Rework G8) A SEAL insertion's hold: BattleSession.Seal.)
                if (_loadDone)
                    SealWatch();
                TickEnd();
            }
        }

        // The watcher's parts, by the name they are logged under when they fail.
        private const string SeenPart = "noting the units in play", AirlinersPart = "watching the airliners", EnterPart = "taking each unit's start",
                             AshorePart = "checking the land units ashore", AfloatPart = "checking the ships afloat",
                             BingoPart = "watching the aircraft's bingo fuel", HomeLookPart = "looking at the aircraft sent home",
                             StrikePart = "watching the enemy's strikes for home",
                             FieldsPart = "watching the airfields (homes, landings, launches)",
                             DecksPart = "keeping campaign aircraft to their own carriers' decks",
                             WingsPart = "watching the carriers' air wings",
                             CarrierSearchPart = "sending the enemy carriers' search pairs",
                             CarrierFightersPart = "ordering the enemy carriers' fighters on our aircraft",
                             ApproachPart = "watching how near the enemy's groups come and when they fire",
                             ChargePart = "watching the enemy's groups charge",
                             SightingsPart = "watching what our side sees of the enemy",
                             KeelPart = "keeping the AI's ships off shallows (the keel watch)", CloseAboardPart = "logging ships close aboard",
                             SinkingPart = "logging ships sinking with no hit",
                             EvasionPart = "steering the AI's torpedo evasion off shallows",
                             DipPart = "raising the AI's dipping sonars left down after a dip",
                             EnemyPart = "looking for enemy left";

        // The game's mission load over (SceneCreator.IsLoadingDone; without that member, at once, as before 0.22 R3: the Watcher
        // looks for it, GameFacts.Has, before it calls this).
        private static bool _loadDone;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LoadDone() => Singleton<SceneCreator>.InstanceExists() && Singleton<SceneCreator>.Instance.IsLoadingDone;

        // What failed in this battle, by part: logged once each, in full (a look every half second).
        private static readonly HashSet<string> FailedOnce = new HashSet<string>();

        private static void Failed(string what, Exception e)
        {
            // ((Allied battle AI, package 2) While the commander's look is at the allied side, a part that fails is the allied commander's
            // failure alone (BattleSession.Sides: ReleaseAllies): noted for the look's frame, which gives the allied side back, and
            // thrown on so that nothing more of its stage is done. Not marked failed: the enemy's commander keeps every lever. A part
            // that is broken for everyone fails in the enemy's look first (its sides are looked at before the allies') and is marked
            // there.)
            if (_alliedLook)
            {
                _alliedFailure ??= (what, e);
                throw new AlliedLookFailed(what, e);
            }
            if (FailedOnce.Add(what))
                Plugin.Log.LogWarning($"Battle: {what} failed; left out for this battle ({e}).");
        }

        private static bool HasFailed(string what) => FailedOnce.Contains(what);

        // How many times the battle's scene has loaded (the debrief's Restart loads it again).
        private static int _sceneLoads;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteSeen()
        {
            foreach (string tag in Tags(aliveOnly: false).Where(t => !NotCampaign(t)))
                Seen.Add(tag);
        }

        // What each unit carries when it comes into the battle (once its weapons are loaded, 2 s on), and its damage and fuel
        // from the campaign then.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void EnterUnits()
        {
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || Entered.Contains(unit._campaignTag)
                    || NotCampaign(unit._campaignTag))
                    continue;
                if (!FirstSeen.TryGetValue(unit._campaignTag, out float seen))
                    FirstSeen[unit._campaignTag] = seen = Time.unscaledTime;
                if (Time.unscaledTime - seen < 2)
                    continue;
                try
                {
                    Dictionary<string, int> count = Count(unit);
                    if (count.Count > 0)
                        StartCounts[unit._campaignTag] = count;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Rounds of {unit._campaignTag} not counted: {e.Message}");
                    StartCounts[unit._campaignTag] = new Dictionary<string, int>();
                }
                Entered.Add(unit._campaignTag);
                if (StartCounts.TryGetValue(unit._campaignTag, out Dictionary<string, int> carried))
                    try { LogBeyondStock(unit._campaignTag, carried); } catch (Exception e) { Failed("comparing the ships' rounds with the campaign's", e); }
                try { ApplyCarriedDamage(unit); } catch (Exception e) { Failed("carrying the campaign's damage in", e); }
                if (GameFacts.Has(GameFacts.Fuel))
                    try { ApplyCampaignFuel(unit); } catch (Exception e) { Failed("giving the aircraft their campaign fuel", e); }
                // ((1.0.3) Its deck's loadouts given the campaign's years as it comes in, the player's decks and late ones too.)
                DeckYears(unit);
            }
        }

        // (0.23, players: a Coontz came in with the game's 8 Harpoons, the campaign counting 2: another mod's own weapons.ini) A
        // ship that comes into the battle with more of an ammunition than its campaign stock, logged: what it fires beyond the
        // stock is never charged (Logistics.CarriedBeyondStock; Battles.ApplyLosses).
        private static void LogBeyondStock(string tag, Dictionary<string, int> carried)
        {
            var hull = Plan?.Units.FirstOrDefault(u => u.Tag == tag)?.Hull;
            if (hull == null || CampaignSession.Sim?.Catalog == null)
                return;
            List<(string Ammo, int Carried, int Stock)> beyond = Logistics.CarriedBeyondStock(CampaignSession.Sim.Catalog, hull, carried);
            if (beyond.Count > 0)
                Plugin.Log.LogWarning($"Battle: {hull.Name} ({hull.UnitIni}) came in with more than the campaign's stock, only the stock charged: "
                                      + string.Join(", ", beyond.Select(b => $"{b.Carried} {b.Ammo} ({b.Stock} in stock)")) + ".");
        }

        // --- Campaign aircraft's fuel (0.22: fuel synced, sent home at bingo) ------------------
        // A mission can't give an aircraft its fuel (the game reads RangeInKm only from its saves), so once each campaign aircraft
        // is in the battle (when its rounds are counted) it is given its flight's share of its full load (Core/Sim/BattleFuel:
        // the same share of the game's full range, RangeInKm, then UpdateFuelConsumption to work out the rest, as the game's
        // loader does); one off its field in the battle starts full, as the game spawned it. Its full range as it came in is kept
        // (EntryRange: dropping its tanks lowers the game's own, ObjectBase.DropFueltanks, and its share read high). Its base is
        // never on the battle's map ((0.23) unless within 300 nm: Airfields in battles, below), so the game would only let it fall when dry (Aircraft.OnFixedUpdate, no home base): at bingo,
        // what it has left no more than the way to its campaign field and its reserve (BattleFuel.Bingo), it turns for home (a
        // waypoint towards its field, the player told by the game's own alert, once a flight: "<flight> returning to base: bingo
        // fuel"), and fights on if it must; ((0.25, battle fixes item 2: taken out only when its origin base is not
        // on the map; aircraft coming from a carrier are never taken out; those whose base is not in the battle fly
        // far, some 300 nm) 0.22 to 0.24 took it out once clear of the fight, often within half a second) it flies its way home, seen
        // on the map, and leaves the battle only on reaching it (its waypoint home, BattleFuel.WayHomeNm on at most), or 300 nm from
        // every unit of either side, or as its fuel all but runs out, never with a weapon coming at it (BattleFuel.Leaves, both sides
        // alike): its rounds fired and fuel noted, out of its formation, out of the battle (ObjectBase.Disable: not lost; Gone). One
        // with its home on the map (a field of the battle, its own carrier: DeckHomeOf) lands there by the game's own, never taken
        // out. Until then it is in the battle as any unit, but holds no battle open (CheckEnemyGone, BattleFuel.NotGoingHome). Never
        // fails the battle (logged). (0.23) What the battle has of each comes back to the campaign in one record
        // (FlightExits), one that ran dry named so (NoteFuelOut). (0.23) One sent home by Return to base, the
        // player's or the game's own (SendHome), flies home the same way and leaves the same way (BattleFuel.Leaves); a new order or
        // waypoint calls it off (LookHome). (0.23) The player told of a flight's joker fuel about 5 min
        // before bingo, once (BattleFuel.Joker, JokerTold).
        // Those gone home, and how (at bingo, sent home: FlightLeft).
        private static readonly Dictionary<string, FlightLeft> Gone = new Dictionary<string, FlightLeft>();
        // Turned for home, not yet gone.
        private static readonly HashSet<string> GoingHome = new HashSet<string>();
        // Fuel and rounds fired of the aircraft gone home, as they left (by tag); the flights told of bingo; each aircraft's full
        // range as it came in.
        private static readonly Dictionary<string, double> GoneFuel = new Dictionary<string, double>();
        private static readonly Dictionary<string, Dictionary<string, int>> GoneFired = new Dictionary<string, Dictionary<string, int>>();
        private static readonly HashSet<string> BingoTold = new HashSet<string>();
        // (0.23) The flights told of their joker fuel, by FlightKey: once a battle.
        private static readonly HashSet<string> JokerTold = new HashSet<string>();
        // (0.23, B1a) The flights told they were sent home, once a battle (a re-tasking and an RTB of the game's,
        // over and over, told it each time; told once per flight); where each sent home was sent (its waypoint home,
        // the game's longitudes; none for a wingman going home on its leader's); those the player ordered to attack since they were
        // sent home (AttackOrdered).
        private static readonly HashSet<string> HomeTold = new HashSet<string>();
        private static readonly Dictionary<string, GeoPoint> HomeWaypointAt = new Dictionary<string, GeoPoint>();
        // (0.25, battle fixes item 2) The way home of the leader each wingman going home on its leader's way flew on, as last looked
        // at: it leaves there with its leader (WaysHome), not set on a way of its own once its leader has left.
        private static readonly Dictionary<string, GeoPoint> LeaderWayAt = new Dictionary<string, GeoPoint>();
        private static readonly HashSet<string> Attacked = new HashSet<string>();
        // (0.22) The flights told they have left the battle (some of them, then all).
        private static readonly HashSet<string> LeftTold = new HashSet<string>();
        private static readonly Dictionary<string, float> EntryRange = new Dictionary<string, float>();
        // (0.23: one record per aircraft for the campaign, FlightExits) Why each turned for home (kept once gone);
        // where each that left was as it left (in the campaign's longitudes: Positions no longer finds one taken out); those found
        // destroyed with no fuel left (NoteFuelOut), and those looked at once destroyed.
        private static readonly Dictionary<string, string> HomeReason = new Dictionary<string, string>();
        private static readonly Dictionary<string, GeoPoint> LeftAt = new Dictionary<string, GeoPoint>();
        private static readonly HashSet<string> FuelOut = new HashSet<string>(), LookedDown = new HashSet<string>();
        private static bool _fuelFailed;

        private static void ResetFuel()
        {
            Gone.Clear();
            GoingHome.Clear();
            GoneFuel.Clear();
            GoneFired.Clear();
            BingoTold.Clear();
            JokerTold.Clear();
            HomeTold.Clear();
            HomeWaypointAt.Clear();
            LeaderWayAt.Clear();
            Attacked.Clear();
            LeftTold.Clear();
            EntryRange.Clear();
            HomeReason.Clear();
            LeftAt.Clear();
            FuelOut.Clear();
            LookedDown.Clear();
            _raids = null;
            StrikeSent.Clear();
            _fuelFailed = false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyCampaignFuel(ObjectBase unit)
        {
            BattleUnit planned = Plan?.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
            if (planned == null || planned.Kind != BattleUnitKind.Aircraft || unit._obp == null || unit._obp._maxRangeInKm <= 0)
                return;
            EntryRange[unit._campaignTag] = unit._obp._maxRangeInKm;
            if (planned.FuelShare >= 0.999)
                return;
            try
            {
                unit.RangeInKm.Value = (float)BattleFuel.StartRange(planned, unit._obp._maxRangeInKm);
                (unit as Aircraft)?.UpdateFuelConsumption(0f);
                Plugin.Log.LogInfo($"{planned.GroupName} ({unit._campaignTag}) comes into the battle with {planned.FuelShare:P0} of its fuel.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Fuel of {unit._campaignTag} not set: {e.Message}");
            }
        }

        // The share of its full load an aircraft has left (RangeInKm against its full range as it came in).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double FuelShareOf(ObjectBase unit)
        {
            double full = unit._campaignTag != null && EntryRange.TryGetValue(unit._campaignTag, out float entry) ? entry : unit._obp?._maxRangeInKm ?? 0;
            return full <= 0 ? 1 : Math.Max(0, Math.Min(1, unit.RangeInKm.Value / full));
        }

        // (0.22.1) The game's fuel burn for what an aircraft carries home (BattleFuel.BurnFactor), once it has nothing left to
        // drop on a target: until then 1, the nominal bingo the campaign and the deployment screen use (BattleFuel.Of), so a
        // loaded strike jet doesn't turn home on the weight of the bombs it is about to release. 1 too for one that isn't an
        // aircraft, or when the game's parameters can't be read.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double BurnFactorOf(ObjectBase unit)
        {
            try
            {
                if (!(unit is Aircraft aircraft) || aircraft.Ap == null)
                    return 1;
                var load = unit._currentLoadoutCapabilities;
                bool toDrop = load._hasBombs || load._hasCluster || load._hasRockets || load._hasSRAGM || load._hasMRAGM || load._hasLRAGM
                              || load._hasAShM || load._hasARM || load._hasASuWTorpedoes || load._hasASWTorpedoes || load._hasASWMissiles;
                return toDrop ? 1 : BattleFuel.BurnFactor(aircraft.Ap._loadoutMass, aircraft.Ap._emptyMass);
            }
            catch (Exception)
            {
                return 1;
            }
        }

        // (0.22.1) An aircraft's cruise height in the game's height units (GeoPosition._height: Unity units of 67.2 m, the
        // game's own 0.00453571 a foot, as its aircraft loader's), at most MaxCruiseFeet; 0 when not an aircraft, not given (a
        // "????" in its file) or not known.
        private const double FeetToHeight = 0.00453571, MaxCruiseFeet = 45000;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double CruiseHeightOf(ObjectBase unit)
        {
            try
            {
                double feet = unit is Aircraft aircraft && aircraft.Ap != null ? aircraft.Ap._cruiseAltitudeFeet : 0;
                return feet > 0 ? Math.Min(feet, MaxCruiseFeet) * FeetToHeight : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // (0.25, battle fixes item 2) How little fuel is all but gone for an aircraft going home (BattleFuel.DryNm):
        // the way it flies between two looks (LookSeconds of real time) at its speed and the game's time compression, twice, and
        // MarginNm; at 600 kn and 60x when they can't be read (GameFacts.BingoDry; the reads in a method of their own, compiled only
        // with the game's members there).
        private const double LookSeconds = 0.5, UnreadKnots = 600, UnreadCompression = 60;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double DryNmOf(ObjectBase unit)
        {
            try
            {
                if (GameFacts.Has(GameFacts.BingoDry))
                    return ReadDryNm(unit);
            }
            catch (Exception)
            {
            }
            return BattleFuel.DryNm(UnreadKnots, LookSeconds, UnreadCompression);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double ReadDryNm(ObjectBase unit) => BattleFuel.DryNm(unit._velocityInKnots, LookSeconds, GameTime.TimeCompression);

        // (0.22.1) Whether an aircraft carries air-to-air missiles now (the game's own test, ObjectBase.LoadoutCapabilities.HasAAM,
        // as its AI picks a CAP loadout); true when it can't be read (the enemy carriers' fighters, WatchCarrierFighters).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool AirToAir(ObjectBase aircraft)
        {
            try
            {
                return aircraft._currentLoadoutCapabilities.HasAAM;
            }
            catch (Exception)
            {
                return true;
            }
        }

        // (0.25, battle fixes item 2) Whether a unit is of either side of the battle (the player's task force or an enemy's), not a neutral.
        // ((Allied battle AI, package 1) Ours: the player's or the allies', BattleSession.Sides.)
        private static bool InBattle(Taskforce taskforce) => taskforce != null && (Ours(taskforce) || Enemy(taskforce));

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckBingo()
        {
            if (Plan == null || _fuelFailed || _startTime < 0)
                return;
            try
            {
                ObjectsManager objects = Singleton<ObjectsManager>.Instance;
                foreach (ObjectBase unit in objects._listOfAllAircraftObjects.ToList())
                {
                    if (unit != null && unit.IsDestroyed)
                    {
                        NoteFuelOut(unit);
                        continue;
                    }
                    if (unit == null || string.IsNullOrEmpty(unit._campaignTag) || !Entered.Contains(unit._campaignTag) || Gone.ContainsKey(unit._campaignTag))
                        continue;
                    if (unit is Aircraft aircraft && !aircraft._isInFlight)
                        continue;
                    BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
                    if (planned == null || planned.Kind != BattleUnitKind.Aircraft)
                        continue;
                    var at = new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude);
                    double share = FuelShareOf(unit);
                    string reason = GoingHome.Contains(unit._campaignTag) && HomeReason.TryGetValue(unit._campaignTag, out string why) ? why : null;
                    double burn = BurnFactorOf(unit);
                    // (0.23) The player's flight not going home told of its joker fuel, about 5 min before
                    // bingo, once a flight (a toast, never a pause).
                    // ((Allied battle AI, package 1) His own flights only, here and wherever a flight's fuel, way home or diversion is told
                    // (Players, BattleSession.Sides): an ally's flight is its own commander's, the game's AI and the watch below fly it home.)
                    if (reason == null && Players(planned) && BattleFuel.Joker(planned, at, share, burn)
                        && JokerTold.Add(FlightKey(planned)))
                    {
                        TellInBattle(unit, BattleFuel.JokerText(planned.GroupName ?? unit._campaignTag));
                        Plugin.Log.LogInfo($"Joker: {unit._campaignTag} ({planned.GroupName}) with {share:P0} of its fuel.");
                    }
                    // (0.23: airbases in battles) Its home in the battle as the far-RTB rule has it (ManageHome); homed on a field
                    // there, it goes home to land there by the game's own (HomeToField), never taken out of the battle. (A failure turns
                    // the fields' part off, not the bingo watch.) ((0.25, battle fixes items 2 and 3) A ship's deck its home only when it
                    // is its own carrier's, with fields in the battle or none (OwnDecks, DecksPart); homed on her, it goes home to land
                    // aboard her the same way, never taken out either: aircraft coming from a carrier never despawn.)
                    bool fields = FieldsOn();
                    if (fields || DecksOn())
                    {
                        ObjectBase deck = null;
                        try
                        {
                            if (fields)
                                ManageHome(unit, planned, at, share, burn, gamePick: false);
                            else
                                OwnDecks(unit, planned);
                            deck = DeckHomeOf(unit, planned);
                            if (deck != null)
                                HomeToField(unit, planned, deck, reason, share, burn, at);
                        }
                        catch (Exception e)
                        {
                            Failed(fields ? FieldsPart : DecksPart, e);
                        }
                        if (deck != null)
                            continue;
                    }
                    if (reason != BattleFuel.BingoReason && BattleFuel.Bingo(planned, at, share, burn))
                    {
                        HomeReason[unit._campaignTag] = BattleFuel.BingoReason;
                        // (0.23, B1a) One sent home that comes down to bingo on the way goes as one at bingo: no new order calls it off;
                        // one going home on its leader's way turns on its own, as any at bingo.
                        if (reason != null)
                        {
                            if (!HomeWaypointAt.ContainsKey(unit._campaignTag))
                                TurnHome(unit, planned, at);
                            Plugin.Log.LogInfo($"Bingo: {unit._campaignTag} ({planned.GroupName}), going home ({reason}), comes down to bingo fuel with {share:P0}.");
                        }
                        else
                        {
                            GoingHome.Add(unit._campaignTag);
                            TurnHome(unit, planned, at);
                            if (BingoTold.Add(planned.GroupName ?? unit._campaignTag) && Players(planned))
                                TellInBattle(unit, $"{planned.GroupName} returning to base: {BattleFuel.BingoReason}");
                            Plugin.Log.LogInfo($"Bingo: {unit._campaignTag} ({planned.GroupName}) turns for home with {share:P0} of its fuel, "
                                               + $"{(planned.HomeField is GeoPoint home ? GeoPoint.DistanceNm(at, home) : 0):0} nm from its field.");
                        }
                        reason = BattleFuel.BingoReason;
                    }
                    else if (reason == null)
                        continue;
                    // (0.23, B1a) Sent home: called off by a new order or waypoint (LookedHome; none of it without the game's members,
                    // nor once it has failed). ((0.25, battle fixes item 2) Not at its way home: it leaves there, rather than be set on
                    // its way again, 300 nm farther, LookHome's TurnAgain.)
                    else if (reason != BattleFuel.BingoReason && !ReachedWayHome(unit, at) && GameFacts.Has(GameFacts.ReturnToBase) && !HasFailed(HomeLookPart)
                             && !LookedHome(unit, planned, at, reason))
                        continue;
                    // (0.25, battle fixes item 2: taken out only when its origin base is not on the map; aircraft coming
                    // from a carrier are never taken out; those whose base is not in the battle fly far, some 300 nm)
                    // Going home with no home on the map (one homed on a field of the battle or its own carrier lands there and never
                    // comes here, above; one the game gave a deck while the decks' part is off, `homeHere`, isn't taken out either), it
                    // flies its way home, seen on the map, and leaves the battle only there (ReachedWayHome), or once 300 nm from every
                    // unit of either side (`everyone`: ships, submarines, units ashore, fields and aircraft, theirs and ours, but those
                    // going home, which fly off together, and no spy ship, NotCampaign), or with its fuel all but gone (the game would
                    // destroy it dry, read as lost: what it has is the campaign's after the battle); never with a weapon coming at it
                    // (BattleFuel.Leaves). 0.22 to 0.24 took one at bingo out once clear of the fight (no enemy ship within 40 nm, no
                    // fighter within 110 nm) and one sent home 110 nm from every enemy, both often within half a second of turning: it
                    // vanished from the map. Both sides alike.
                    var everyone = new List<GeoPoint>();
                    foreach (ObjectBase other in objects._listOfAllUnits)
                    {
                        if (other == null || other == unit || other.IsDestroyed || !InBattle(other._taskforce))
                            continue;
                        string theirs = other._campaignTag;
                        if (!string.IsNullOrEmpty(theirs) && (GoingHome.Contains(theirs) || NotCampaign(theirs)))
                            continue;
                        everyone.Add(new GeoPoint(other._geoPosition._latitude, other._geoPosition._longitude));
                    }
                    bool targeted = objects._listOfAllWeapons.Any(w => w != null && !w.IsDestroyed && (w.CurrentIntendedTargetObject == unit || w.CurrentTarget == unit));
                    bool reached = ReachedWayHome(unit, at);
                    // (All but dry: at the game's burn for its load, within twice the way it flies between two looks
                    // at the time compression, DryNmOf. A home on the map counts only with the homes' parts off: with them on, one that
                    // lands there never comes here, and one whose home can't take it, its carrier's deck out, was unbased, OwnDecks.)
                    bool dry = planned.FullFuelNm > 0 && BattleFuel.RunningDry(share * planned.FullFuelNm, burn, DryNmOf(unit));
                    // (And, the fields' part failed alone, one homed on a field of the battle still standing: the game
                    // lands it there, rather than it be taken out 5 nm short of it, its way home.)
                    bool homeHere = !(fields || DecksOn()) && !Homeless(unit) || !fields && FieldHomeLeft(unit);
                    FlightLeft how = BattleFuel.Leaves(reason, homeHere, targeted, reached, at, everyone, dry);
                    if (how == FlightLeft.Stayed)
                        continue;
                    string where = reached ? (AtMapEdge(at, HomeWaypointAt.TryGetValue(unit._campaignTag, out GeoPoint wayTo) ? wayTo : (GeoPoint?)null) ? "at the edge of the battle's map, on its way home" : "at its way home") : dry ? "its fuel all but gone" : $"{BattleFuel.FarNm:0} nm from every unit";
                    // (What it fired so far and the fuel it has, before it goes: it is no longer among the units afterwards.)
                    // ((0.23) One launched again from a deck: its sorties before too, and what it carries of the loadout it flies.)
                    if (StartCounts.TryGetValue(unit._campaignTag, out var start))
                    {
                        Dictionary<string, int> now = Count(unit);
                        GoneFired[unit._campaignTag] = Sum(FiredBefore.TryGetValue(unit._campaignTag, out Dictionary<string, int> before) ? before : null,
                                                           start.Where(e => e.Value - (now.TryGetValue(e.Key, out int n) ? n : 0) > 0)
                                                                .ToDictionary(e => e.Key, e => e.Value - (now.TryGetValue(e.Key, out int n) ? n : 0)));
                        if (CarriedOf(Plan, unit._campaignTag, now) is Dictionary<string, int> carries)
                            Carried[unit._campaignTag] = carries;
                    }
                    GoneFuel[unit._campaignTag] = share;
                    LeftAt[unit._campaignTag] = GameGeo.FromGame(at.Lat, at.Lon);
                    Gone[unit._campaignTag] = how;
                    GoingHome.Remove(unit._campaignTag);
                    HomeWaypointAt.Remove(unit._campaignTag);
                    LeaderWayAt.Remove(unit._campaignTag);
                    Removed.Add(unit._campaignTag);
                    Plugin.Log.LogInfo(reason == BattleFuel.BingoReason ? $"Bingo: {unit._campaignTag} ({planned.GroupName}) leaves the battle for home ({where}) with {share:P0} of its fuel."
                                           : $"Home: {unit._campaignTag} ({planned.GroupName}) leaves the battle for home ({reason}, {how}, {where}) with {share:P0} of its fuel.");
                    // (0.22: the jets vanished from the map without a word, read as shot down or a
                    // bug.) The player told, once as some of a flight leave, once as its last does. (Counted by flight,
                    // FlightKey, not by name, which an airfield's sorties share; and "not lost" for the whole flight only when none of it
                    // was shot down: else "N of them".) (0.23, B1a) With the reason it went for (BattleFuel.LeftText).
                    if (Players(planned))
                    {
                        string flight = planned.GroupName ?? unit._campaignTag, key = FlightKey(planned);
                        var alive = new HashSet<string>(objects._listOfAllAircraftObjects.Where(o => o != null && o != unit && !o.IsDestroyed && !string.IsNullOrEmpty(o._campaignTag))
                                                                                         .Select(o => o._campaignTag));
                        List<BattleUnit> members = Plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft && FlightKey(u) == key).ToList();
                        int gone = members.Count(u => Gone.ContainsKey(u.Tag));
                        bool others = members.Any(u => !Gone.ContainsKey(u.Tag) && alive.Contains(u.Tag));
                        int lost = members.Count(u => u.Tag != unit._campaignTag && Entered.Contains(u.Tag) && !Gone.ContainsKey(u.Tag) && !alive.Contains(u.Tag));
                        if (!others && LeftTold.Add(key + "|all"))
                            TellInBattle(unit, BattleFuel.LeftText(flight, gone, lost == 0 && gone == members.Count, reason));
                        else if (others && LeftTold.Add(key))
                            TellInBattle(unit, BattleFuel.LeftText(flight, gone, false, reason));
                    }
                    // (Out of its formation first: Disable doesn't, as destroyObject does.)
                    unit.Formation?.DetachUnit(unit);
                    unit.Disable();
                }
            }
            catch (Exception e)
            {
                _fuelFailed = true;
                Failed(BingoPart, e);
            }
        }

        // (0.23: players' aircraft were lost as if shot down) A campaign aircraft found destroyed (still in the
        // lists as it falls) with no fuel left (BattleFuel.RanDry: the game destroys one with no home on its map as its fuel runs
        // out, Aircraft.OnFixedUpdate): out of fuel, ditched (FuelOut: the loss reason on the report, either side's), the player
        // told of each, as the report names it ("F/A-18A (Hornet 1): out of fuel, ditched"; the flight's name alone
        // read as the whole flight lost), raised on its own (the aircraft is going). Looked at once.
        private static void NoteFuelOut(ObjectBase unit)
        {
            string tag = unit._campaignTag;
            if (string.IsNullOrEmpty(tag) || !Entered.Contains(tag) || Gone.ContainsKey(tag) || FuelOut.Contains(tag) || !LookedDown.Add(tag))
                return;
            BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == tag);
            if (planned == null || planned.Kind != BattleUnitKind.Aircraft || !BattleFuel.RanDry(FuelShareOf(unit), unit._externalDestructionNotified))
                return;
            FuelOut.Add(tag);
            Plugin.Log.LogInfo($"Fuel: {tag} ({planned.GroupName}) ran out of fuel and was destroyed.");
            if (Players(planned))
                TellInBattle(null, $"{CampaignSession.Sim?.Catalog?.DisplayName(planned.UnitIni) ?? planned.UnitIni} ({planned.GroupName}): {BattleFuel.FuelOutText}");
        }

        // A waypoint towards its campaign field (the field when within BattleFuel.WayHomeNm, else that far on the way), its orders
        // before dropped; at its height, or (0.22.1) its cruise height when higher: low down the game burns its fuel up to twice
        // as fast (its altitude efficiency), and a jet sent home at sea level ran dry on the way. (Logged when the game won't take
        // it: at bingo it then flies as it was, and still leaves 300 nm from every unit, BattleFuel.Leaves.) (0.23, B1a) Where it was
        // sent is kept (HomeWaypointAt: (0.25, battle fixes item 2) it leaves the battle there, ReachedWayHome). False
        // when not turned: one sent home then isn't (SendHome), or is called off (LookedHome).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool TurnHome(ObjectBase unit, BattleUnit planned, GeoPoint at)
        {
            if (!(planned.HomeField is GeoPoint home))
                return false;
            try
            {
                double nm = GeoPoint.DistanceNm(at, home);
                GeoPoint to = nm <= BattleFuel.WayHomeNm ? home : GeoPoint.Offset(at, GeoPoint.BearingDeg(at, home), BattleFuel.WayHomeNm);
                to = new GeoPoint(to.Lat, GeoPoint.Lon180(to.Lon));
                unit.RemoveWaypoints();
                unit.setWaypointTask(new GeoPosition(to.Lat, to.Lon, Math.Max(unit._geoPosition._height, CruiseHeightOf(unit))), BattleFuel.HomeWaypoint);
                HomeWaypointAt[unit._campaignTag] = to;
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{unit._campaignTag} not turned for home ({e.Message}).");
                return false;
            }
        }

        // (0.25, battle fixes item 2) Whether an aircraft going home is at its way home (BattleFuel.ReachedWayHome), where it leaves the
        // battle: the waypoint it was sent to (HomeWaypointAt), or, on station on a leader going home, the leader's, kept as last seen
        // (LeaderWayAt): the leader leaves there first, and its wingman, taking the lead with its route, would otherwise be set on a way
        // of its own 300 nm farther (LookHome's TurnAgain). Its formation read only with the game's members for it (ReturnToBase), in a
        // method of its own (NoteLeaderWay: compiled only then).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool ReachedWayHome(ObjectBase unit, GeoPoint at)
        {
            string tag = unit._campaignTag;
            if (GameFacts.Has(GameFacts.ReturnToBase))
                NoteLeaderWay(unit);
            GeoPoint? mine = HomeWaypointAt.TryGetValue(tag, out GeoPoint own) ? own : (GeoPoint?)null, lead = LeaderWayAt.TryGetValue(tag, out GeoPoint leader) ? leader : (GeoPoint?)null;
            return BattleFuel.ReachedWayHome(at, mine) || BattleFuel.ReachedWayHome(at, lead) || AtMapEdge(at, mine ?? lead);
        }

        // (Game 0.9) At the edge of the battle's map on its way home (BattleFuel.EdgeProbe): the game's play area ends within EdgeNm of it
        // towards its waypoint home (PlayArea.Clamp says of a point whether it lies outside, and where on the edge it would be put). The
        // game holds it there at every frame, so it is as far home as the battle goes. Failing once, not asked again this session.
        private static bool _mapEdgeFailed;

        private static bool AtMapEdge(GeoPoint at, GeoPoint? wayHome)
        {
            if (_mapEdgeFailed || !(wayHome is GeoPoint to) || GeoPoint.DistanceNm(at, to) <= BattleFuel.ReachedNm)
                return false;
            try
            {
                return OutsideMap(BattleFuel.EdgeProbe(at, to));
            }
            catch (Exception e)
            {
                _mapEdgeFailed = true;
                Plugin.Log.LogWarning($"Battle: the edge of the game's map can't be read ({e.Message}); a flight going home beyond it leaves on its fuel, as before.");
                return false;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OutsideMap(GeoPoint point)
        {
            var probe = new GeoPosition(point.Lat, GeoPoint.Lon180(point.Lon), 0);
            return PlayArea.Clamp(ref probe);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteLeaderWay(ObjectBase unit)
        {
            if (FliesOn(unit) is ObjectBase leads && leads != unit && !string.IsNullOrEmpty(leads._campaignTag) && HomeWaypointAt.TryGetValue(leads._campaignTag, out GeoPoint led))
                LeaderWayAt[unit._campaignTag] = led;
        }

        // A campaign aircraft's flight in the battle: a flight of ours by its id; an airfield's sortie (no
        // flight) by its squadron, type and loadout, as its sortie was made (BattleFuel.FlightKey).
        private static string FlightKey(BattleUnit unit) => BattleFuel.FlightKey(unit);

        // A line in the battle's own alerts and event log, as the game tells of its aircraft.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TellInBattle(ObjectBase about, string text)
        {
            try
            {
                // (0.22.1: the game drops an alert raised by no unit; one about none is raised on its own.)
                if (about != null)
                    Globals._mainGameViewModel?.RaiseAlert(about, text);
                else
                    Globals._mainGameViewModel?.RaiseAlert(text);
                Singleton<EventLog>.Instance.InsertIntelligence(new Intelligence(Singleton<SeaPower.Environment>.Instance.DateTime, text));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Not told in the battle ({text}): {e.Message}");
            }
        }

        // The share of its fuel each campaign aircraft still in the battle has left, and those gone home (at bingo or sent); and
        // those turned for home but still in it (their flight goes home after the battle too).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, double> FuelLeft()
        {
            // (0.22: a failure goes to its call, OnDebriefExit, which keeps those gone home only.)
            var left = new Dictionary<string, double>(GoneFuel);
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && Entered.Contains(unit._campaignTag))
                    left[unit._campaignTag] = FuelShareOf(unit);
            return left;
        }

        // (0.23) What the battle has of each campaign aircraft, for the campaign (Core/Sim/FlightExit, through
        // BattleExit.Leave into Battles.Apply): why it turned for home (HomeReason), its fuel (`fuelLeft`, FuelLeft's or its
        // fallback), where it was last (where it left, LeftAt, else where it is at the end, `positions` as read, none when not, in
        // the campaign's longitudes), how it left (at bingo, or sent home, (0.25) at its way home: Gone; (0.23)
        // landed, aboard a field or ship: AboardOn, LandedOn), whether it ran dry (FuelOut) and, launched again from a deck, the
        // loadout it flies and what it carries of it (Rearmed, Carried; none read: nothing). It reads nothing of the game, so none of
        // it can fail here. An aircraft with nothing read gets no record.
        private static Dictionary<string, FlightExit> FlightExits(BattlePlan plan, IReadOnlyDictionary<string, double> fuelLeft, IReadOnlyDictionary<string, GeoPoint> positions)
        {
            var flights = new Dictionary<string, FlightExit>();
            foreach (BattleUnit unit in plan.Units.Where(u => u.Kind == BattleUnitKind.Aircraft))
            {
                string tag = unit.Tag;
                var exit = new FlightExit
                {
                    Reason = HomeReason.TryGetValue(tag, out string why) ? why : null,
                    FuelShare = fuelLeft.TryGetValue(tag, out double share) ? share : (double?)null,
                    LastPosition = LeftAt.TryGetValue(tag, out GeoPoint left) ? left
                        : positions.TryGetValue(tag, out GeoPoint at) ? GameGeo.FromGame(at.Lat, at.Lon) : (GeoPoint?)null,
                    Left = Gone.TryGetValue(tag, out FlightLeft how) ? how : AboardOn.ContainsKey(tag) ? FlightLeft.Landed : FlightLeft.Stayed,
                    FuelOut = FuelOut.Contains(tag),
                    // (0.23: airbases in battles) The field or ship it is aboard (WatchFields), landed there.
                    LandedOn = AboardOn.TryGetValue(tag, out string host) ? host : null,
                    // (0.23) Launched again from a deck: what its flight carries on for it (Battles.ApplyLosses).
                    Loadout = Rearmed.TryGetValue(tag, out string loadout) && Carried.ContainsKey(tag) ? loadout : null,
                    Carries = Rearmed.ContainsKey(tag) && Carried.TryGetValue(tag, out Dictionary<string, int> carries) ? new Dictionary<string, int>(carries) : null,
                };
                if (exit.Reason != null || exit.FuelShare != null || exit.FuelOut || exit.LandedOn != null || exit.Loadout != null)
                    flights[tag] = exit;
            }
            return flights;
        }

        // --- Return to base (0.23, B1a: every RTB counts, both sides; the flight flies to its base in
        // battle) ----------------------------------------------------------------------------------------------------------------------
        // The game sends an aircraft home only to a field or deck of its side on the battle's map (ObjectBase._homeBase). A campaign
        // aircraft has none (its field is never there; a carrier of its side may take it, SearchForHomeBase, and then the game's own
        // works), so Return to base did nothing for it (players: F-18s ordered home loitered over the battle): the unit's and the
        // formation's menus give no order without a home (ObjectBaseViewModel, UnitFormation.GetContextMenuItems), the T key's
        // ReturnToBase state drops it (AircraftStates.ReturnToBase.onEnter: Order None), and so does an RTB order of the game's
        // (Order.setOrder). Patches/ReturnToBasePatch sends it here instead: the menus and the T key are the player's ("ordered
        // home"); an RTB order the game drops, or its ReturnToBase state entered by an order or as its Winchester, the game's own
        // ("mission over: going home"). (The game's strike retreat, intercept timeout, patrol end and Winchester come only to
        // aircraft with a home, AirStrike's from a deck: so in practice one whose deck was sunk.) Both sides alike. It turns for home
        // as at bingo (its order dropped, TurnHome; a wingman on station goes on its leader's way), the player told once a flight,
        // stays in the battle as any unit and leaves it ((0.25) at its way home, 300 nm on at most: CheckBingo, BattleFuel.Leaves); a new order
        // (an attack: AttackOrdered) or waypoint calls it off unless it has come down to bingo (LookedHome). Never fails the battle
        // (logged); without the game's members (GameFacts.ReturnToBase) the game's own runs. (0.23) A field within 300 nm is on the
        // map now (Airfields in battles, below): one homed on it is the game's to send home, or goes by GoHomeToField.

        // Whether an aircraft has no home on the battle's map for the game to send it to (none, or one destroyed). ((0.25) Not inlined:
        // CheckBingo asks it too, and is compiled without the game's members it reads.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Homeless(ObjectBase unit) => unit._homeBase == null || unit._homeBase.IsDestroyed;

        // A campaign aircraft of our battle (the patches look for the menus' item only on one).
        public static bool CampaignAircraft(ObjectBase unit) =>
            Active && unit is Aircraft && !string.IsNullOrEmpty(unit._campaignTag) && !NotCampaign(unit._campaignTag);

        // The campaign aircraft a Return to base on `unit` sends: its formation's when it leads one (they keep their stations on it),
        // else it alone, out of its formation (as the game's own takes a wingman out of its: Order.setOrder, ReturnToBase.onEnter).
        private static List<ObjectBase> SentWith(ObjectBase unit)
        {
            UnitFormation formation = unit.Formation;
            if (formation != null && unit.IsFormationLeader)
                return Members(formation);
            if (formation != null && unit.IsFormationWingman)
                formation.DetachUnit(unit);
            return new List<ObjectBase> { unit };
        }

        private static List<ObjectBase> Members(UnitFormation formation) =>
            formation.Stations.Select(s => s?.UnitObject).Where(u => u != null).ToList();

        // What an aircraft flies on: its formation's leader while it keeps its station on one, else itself.
        private static ObjectBase FliesOn(ObjectBase unit) =>
            unit.FollowingFormation && unit.IsFormationWingman && unit.Formation?.LeaderStation?.UnitObject is ObjectBase leader && leader != unit ? leader : unit;

        // Whether Return to base can be ours now: our battle, its watch of the aircraft's fuel running, the game's members there.
        private static bool CanSendHome() =>
            IsOurMission && Plan != null && !_fuelFailed && GameFacts.Has(GameFacts.Fuel) && GameFacts.Has(GameFacts.Bingo) && GameFacts.Has(GameFacts.ReturnToBase);

        // A campaign aircraft Return to base can send (in flight, still in the battle, with no home on its map and a field in the
        // campaign): its plan's unit; else null.
        private static BattleUnit Sendable(ObjectBase unit)
        {
            if (!CampaignAircraft(unit) || unit.IsDestroyed || Gone.ContainsKey(unit._campaignTag) || !((Aircraft)unit)._isInFlight || !Homeless(unit))
                return null;
            BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
            return planned != null && planned.Kind == BattleUnitKind.Aircraft && planned.HomeField.HasValue ? planned : null;
        }

        // The unit's menu (Patches/ReturnToBasePatch): true when it took the order, else the game's own runs (an aircraft with a home
        // there, or not a campaign one).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool MenuReturnToBase(ObjectBase unit) =>
            CanSendHome() && Sendable(unit) != null && unit.AcceptsOrdersFromPlayer && SendHome(SentWith(unit), BattleFuel.OrderedHomeReason, "its menu");

        // The formation's menu: its campaign aircraft, its leader's to give (as the game's own); only with a leader
        // Return to base can send, which its wingmen fly on (LookedHome).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool FormationReturnToBase(UnitFormation formation)
        {
            ObjectBase leader = formation?.LeaderStation?.UnitObject;
            return CanSendHome() && Sendable(leader) != null && leader.AcceptsOrdersFromPlayer
                   && SendHome(Members(formation), BattleFuel.OrderedHomeReason, "its formation's menu");
        }

        // The game's ReturnToBase state entered by an aircraft with no home (it has dropped the order): by the T key, the player's,
        // else the game's own (BattleFuel.StateReason: the order it came in with, `orderWasReturnToBase`; its Winchester).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ReturnToBaseState(Aircraft aircraft, bool winchester, bool orderWasReturnToBase)
        {
            if (CanSendHome() && Sendable(aircraft) != null)
            {
                string reason = BattleFuel.StateReason(winchester, orderWasReturnToBase);
                SendHome(SentWith(aircraft), reason, reason == BattleFuel.OrderedHomeReason ? "the T key" : winchester ? "the game's Winchester" : "the game's RTB order");
            }
        }

        // An RTB order of the game's dropped for want of a home (ObjectBase.setOrder, its order no longer ReturnToBase); not the
        // ReturnToBase state's own (ReturnToBaseState tells that one).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ReturnToBaseDropped(ObjectBase unit)
        {
            if (CanSendHome() && Sendable(unit) != null && unit.CurrentOrder.Value?.OrderType != Order.Type.ReturnToBase
                && !(unit.StateMachine?.CurrentState is global::AircraftStates.ReturnToBase))
                SendHome(SentWith(unit), BattleFuel.MissionOverReason, "the game's RTB order");
        }

        // Sends those of `aircraft` Return to base can send (Sendable) home for `reason`; one already going home at bingo keeps
        // going as it was, and (the game's own can come again and again, a Winchester whose deck was sunk at every
        // frame) so does one sent home already and on its way (the waypoint home all the route of what it flies on has), for the
        // reason it went: not turned again, nor logged. One flying on its own turns for home (TurnHome); one the
        // game won't turn isn't sent (the menu's own command then). A wingman on station on its leader keeps its station, as the
        // game's own formation RTB orders the leader alone (UnitFormation.GetContextMenuItems): it goes home on its leader's way
        // (LookedHome), sent only with a leader going home (leaders first). Its order dropped (an attack the player gives it later
        // calls it off, AttackOrdered); the player told once a battle for each flight (HomeTold). True when one was. (0.23:
        // airbases in battles) One homed on a field of the battle (FieldHomeOf; the enemy's strikes done, a formation's wingmen) goes
        // home to land there by the game's RTB order (GoHomeToField), each on its own, once; ((0.25, battle fixes item 3) so does one
        // homed on its own carrier, DeckHomeOf, with fields in the battle or none).
        private static bool SendHome(IEnumerable<ObjectBase> aircraft, string reason, string how)
        {
            bool sent = false;
            foreach (ObjectBase unit in aircraft.OrderBy(u => FliesOn(u) == u ? 0 : 1).ToList())
            {
                if ((FieldsOn() || DecksOn()) && CampaignAircraft(unit) && !unit.IsDestroyed && !Gone.ContainsKey(unit._campaignTag) && ((Aircraft)unit)._isInFlight
                    && Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag) is BattleUnit homed && DeckHomeOf(unit, homed) is ObjectBase field)
                {
                    string homedTag = unit._campaignTag;
                    if (GoingHome.Contains(homedTag))
                    {
                        sent = true;
                        continue;
                    }
                    if (!GoHomeToField(unit, field))
                        continue;
                    sent = true;
                    SentToField.Add(homedTag);
                    GoingHome.Add(homedTag);
                    HomeReason[homedTag] = reason;
                    Attacked.Remove(homedTag);
                    Plugin.Log.LogInfo($"Home: {homedTag} ({homed.GroupName}) makes for {HomeName(field)} to land ({reason}, by {how}).");
                    if (Players(homed) && HomeTold.Add(FlightKey(homed)))
                        TellInBattle(unit, BattleFuel.ReturningText(homed.GroupName ?? homedTag, HomeName(field), reason));
                    continue;
                }
                BattleUnit planned = Sendable(unit);
                if (planned == null)
                    continue;
                string tag = unit._campaignTag;
                ObjectBase leads = FliesOn(unit);
                if (GoingHome.Contains(tag) && HomeReason.TryGetValue(tag, out string had)
                    && (had == BattleFuel.BingoReason || BattleFuel.RouteWaypoint(leads.GetAllWaypointsNames()) == BattleFuel.HomeWaypoint))
                {
                    sent = true;
                    continue;
                }
                var at = new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude);
                bool onLeader = leads != unit;
                if (onLeader ? string.IsNullOrEmpty(leads._campaignTag) || !GoingHome.Contains(leads._campaignTag) : !TurnHome(unit, planned, at))
                    continue;
                sent = true;
                GoingHome.Add(tag);
                HomeReason[tag] = reason;
                Attacked.Remove(tag);
                try
                {
                    unit.setOrder(Order.Type.None, null, displayOrderText: false);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Home: {tag}'s order not dropped ({e.Message}).");
                }
                Plugin.Log.LogInfo($"Home: {tag} ({planned.GroupName}) {(onLeader ? "goes home on its leader" : "turns for home")} ({reason}, by {how}) with "
                                   + $"{FuelShareOf(unit):P0} of its fuel, {GeoPoint.DistanceNm(at, planned.HomeField.Value):0} nm from its field.");
                if (Players(planned) && HomeTold.Add(FlightKey(planned)))
                    TellInBattle(unit, BattleFuel.ReturningText(planned.GroupName ?? tag,
                        CampaignSession.Sim?.State is CampaignState state ? BattleFuel.FieldName(state, planned) : null, reason));
            }
            return sent;
        }

        // The player's attack (Patches/ReturnToBasePatch: the game's AttackTask, from the map, the keyboard or a
        // sonobuoy line, run at the next tick; it sets no order and leaves the route as it was, so the look can't see it) on an
        // aircraft sent home: noted for its next look, which calls it off unless it is at bingo (LookedHome).
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AttackOrdered(ObjectBase unit)
        {
            if (CanSendHome() && GoingHome.Contains(unit._campaignTag))
                Attacked.Add(unit._campaignTag);
        }

        // Each look at an aircraft sent home (not at bingo: CheckBingo): its route and order now, against the way home it was given
        // (BattleFuel.LookHome, RouteWaypoint: a waypoint other than the one home on its route, ahead or after; a new order of the
        // player's is an attack, noted as it ran, Attacked, or refuelling; the game sets no Attack or ChangeCourse order, counted
        // all the same). One on station on its formation's leader: the leader's route, order and way home (where
        // the leader is, from where it was sent), the leader's own look setting it on the way again; a leader not going home takes
        // it along. One flying on its own with no way home of its own (a wingman whose leader left: it took the lead, the leader's
        // route copied, UnitFormation.AssignNewLeaderFromAvailableUnits) is set on its way. Called off, it is no longer going home
        // and its reason is dropped (its flight was told: not again this battle); its waypoint reached short of its field, it is
        // set on the way again; one the game won't turn is called off. False when called off. The game's reads
        // in a try of their own: a failure leaves the bingo watch on, and those sent home go on home, not called off.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool LookedHome(ObjectBase unit, BattleUnit planned, GeoPoint at, string reason)
        {
            string tag = unit._campaignTag;
            BattleFuel.HomeLook look;
            Order.Type order;
            bool attacked, newOrder, onLeader, leaderHome;
            string waypoint;
            try
            {
                ObjectBase leads = FliesOn(unit);
                string leadTag = leads._campaignTag;
                onLeader = leads != unit;
                leaderHome = onLeader && !string.IsNullOrEmpty(leadTag) && GoingHome.Contains(leadTag);
                GeoPoint where = onLeader ? new GeoPoint(leads._geoPosition._latitude, leads._geoPosition._longitude) : at;
                // (Its own order too: a wingman ordered to refuel alone keeps its station, Order.setOrder.)
                Order.Type own = unit.CurrentOrder.Value?.OrderType ?? Order.Type.None;
                order = onLeader && !IsNewOrder(own) ? leads.CurrentOrder.Value?.OrderType ?? Order.Type.None : own;
                attacked = Attacked.Remove(tag);
                newOrder = attacked || IsNewOrder(order);
                waypoint = BattleFuel.RouteWaypoint(leads.GetAllWaypointsNames());
                GeoPoint to = default;
                bool ownWay = !string.IsNullOrEmpty(leadTag) && HomeWaypointAt.TryGetValue(leadTag, out to);
                double fromWaypoint = ownWay ? GeoPoint.DistanceNm(where, to) : double.MaxValue;
                double fromField = planned.HomeField is GeoPoint home ? GeoPoint.DistanceNm(where, home) : double.MaxValue;
                look = BattleFuel.LookHome(reason, newOrder, waypoint, fromWaypoint, fromField, onLeader, leaderHome, ownWay);
            }
            catch (Exception e)
            {
                Failed(HomeLookPart, e);
                return true;
            }
            if (look == BattleFuel.HomeLook.TurnAgain && TurnHome(unit, planned, at))
                return true;
            if (look == BattleFuel.HomeLook.Keep)
                return true;
            GoingHome.Remove(tag);
            HomeReason.Remove(tag);
            HomeWaypointAt.Remove(tag);
            LeaderWayAt.Remove(tag);
            Plugin.Log.LogInfo($"Home: {tag} ({planned.GroupName}) no longer going home ({reason}): "
                               + (look == BattleFuel.HomeLook.TurnAgain ? "not turned for home." : onLeader && !leaderHome ? "its leader isn't."
                                  : attacked ? "an attack ordered." : newOrder ? $"a new order ({order})."
                                  : !string.IsNullOrEmpty(waypoint) ? $"a new waypoint ({waypoint})." : "its waypoints taken off."));
            return false;
        }

        private static bool IsNewOrder(Order.Type order) => order == Order.Type.Attack || order == Order.Type.ChangeCourse || order == Order.Type.Refuel;

        // --- The enemy's strikes home once done (0.23: enemy strikers that go home stop holding the exit)
        // The game's strike retreat comes only to aircraft with a home on its map (AirStrike's, from a deck), so the AI's campaign
        // strikes, homeless here, stayed over the battle after their attack and kept the player there. Each look, the AI's raids
        // (BattleFuel.Raids, read once a battle): a raid's flight whose aircraft still on it (in flight, not gone nor going home)
        // have released every strike weapon they came in with (their rounds now, Count, against those they came in with,
        // StartCounts; BattleFuel.StrikeDone) is sent home as the game's own would send it (SendHome, "mission over: going home");
        // the raid's escorts with it once none of its strikers is still on its strike (BattleFuel.EscortsGo: each gone home, turned
        // for home or shot down). Each then leaves the battle at its way home (CheckBingo, BattleFuel.Leaves), and no longer
        // holds the exit ((0.25) from the moment it turns: CheckEnemyGone, BattleFuel.NotGoingHome). Once a flight (StrikeSent; one called off later, LookedHome, stays). Never fails the battle (logged once,
        // StrikePart); without the game's members (GameFacts.StrikeHome, ReturnToBase) the game's own runs.
        private static Dictionary<string, RaidMember> _raids;
        private static readonly HashSet<string> StrikeSent = new HashSet<string>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckStrikes()
        {
            if (Plan == null || _startTime < 0 || !CanSendHome() || !(CampaignSession.Sim is CampaignSim sim))
                return;
            if (_raids == null)
            {
                _raids = BattleFuel.Raids(sim.State, Plan);
                if (_raids.Count > 0)
                    Plugin.Log.LogInfo($"Strikes: {_raids.Values.Count(r => r.Striker)} enemy strike aircraft and {_raids.Values.Count(r => !r.Striker)} escorts "
                                       + $"in {_raids.Values.Select(r => r.Raid).Distinct().Count()} raid(s), each sent home once its strike is done.");
            }
            if (_raids.Count == 0)
                return;
            var about = new Dictionary<string, ObjectBase>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && _raids.ContainsKey(unit._campaignTag))
                    about[unit._campaignTag] = unit;
            ObjectBase OnIt(string tag) =>
                about.TryGetValue(tag, out ObjectBase unit) && unit is Aircraft aircraft && aircraft._isInFlight && !Gone.ContainsKey(tag) && !GoingHome.Contains(tag) ? unit : null;
            List<BattleUnit> raiders = Plan.Units.Where(u => _raids.ContainsKey(u.Tag)).ToList();
            foreach (IGrouping<string, BattleUnit> flight in raiders.Where(u => _raids[u.Tag].Striker).GroupBy(FlightKey))
            {
                if (StrikeSent.Contains(flight.Key))
                    continue;
                List<ObjectBase> on = flight.Select(u => OnIt(u.Tag)).Where(o => o != null).ToList();
                if (on.Count == 0)
                    continue;
                var read = on.Select(o => (CameWith: Entered.Contains(o._campaignTag) && StartCounts.TryGetValue(o._campaignTag, out Dictionary<string, int> came)
                                                ? (IReadOnlyDictionary<string, int>)came : null,
                                           Aboard: (IReadOnlyDictionary<string, int>)Count(o))).ToList();
                if (!BattleFuel.StrikeDone(sim.Catalog, read))
                    continue;
                StrikeSent.Add(flight.Key);
                bool sent = SendHome(on, BattleFuel.MissionOverReason, "its strike done");
                Plugin.Log.LogInfo($"Strikes: {flight.First().GroupName} ({_raids[flight.First().Tag].Raid}) has released its strike weapons: "
                                   + (sent ? "sent home." : "not sent home (not one the mod can send, or not turned)."));
            }
            foreach (IGrouping<string, BattleUnit> raid in raiders.GroupBy(u => _raids[u.Tag].Raid))
            {
                List<BattleUnit> strikers = raid.Where(u => _raids[u.Tag].Striker).ToList();
                if (!BattleFuel.EscortsGo(strikers.Count, strikers.Count(u => !Seen.Contains(u.Tag) || OnIt(u.Tag) != null)))
                    continue;
                foreach (IGrouping<string, BattleUnit> escort in raid.Where(u => !_raids[u.Tag].Striker).GroupBy(FlightKey))
                {
                    List<ObjectBase> on = escort.Select(u => OnIt(u.Tag)).Where(o => o != null).ToList();
                    if (on.Count == 0 || !StrikeSent.Add(escort.Key))
                        continue;
                    bool sent = SendHome(on, BattleFuel.MissionOverReason, "its raid's strike done");
                    Plugin.Log.LogInfo($"Strikes: {escort.First().GroupName} escorting {raid.Key}: none of its strikers still on its strike, "
                                       + (sent ? "sent home." : "not sent home (not one the mod can send, or not turned)."));
                }
            }
        }

        // --- Airfields in battles (0.23: the game's airbase assets used in battles) ------------
        // The plan's fields (Core/Sim/BattleFields) are written as the game's airbases (MissionWriter), each aircraft homed on one with
        // it as its HomeBase. The game then does the rest as for a carrier: an aircraft with a home flies there at its bingo, its
        // Winchester or its Return to base, lands, goes into the hangar under its squadron (Default: every type's _squadrons.ini has
        // it) and can be rearmed and launched again from the field's panel, its campaign tag kept (FlightDeck.RegisterCampaignUnitOnBoard,
        // AssignCampaignUnitTagToLaunchedUnit). Here:
        // - homes (ManageHome; as the game picks one too, Patches/FieldHomePatch): the game gives every aircraft with no home the
        //   nearest deck or field of its side in its range (ObjectBase.SearchForHomeBase, as the battle loads and whenever its home is
        //   lost), which would land a flight from beyond the battle at a battle field (the rule: fly home, land in the battle only if short).
        //   So the game's pick is put right (BattleFields.Rehome): the field BattleFuel.FieldHome gives it (its own there, else the
        //   nearest it reaches once short), else none ((0.25, battle fixes item 3: land-based aircraft never land on a carrier,
        //   no emergency divert) a ship's deck only its own carrier's, for a carrier's flight, OwnDecks: with fields in the battle or
        //   none; before, the nearest ship's deck of its group in its range, NearestDeck, a land-based F/A-18 making for Nimitz). Each
        //   look, one with no field is given the one it wants, and one short of fuel diverts (told: BattleFuel.DivertingText); a field
        //   the player gave it (or one it diverted to) is kept while it can reach it (BattleFuel.Reaches);
        // - one homed on a field, or (0.25) on its own carrier, goes home by the game's own: at bingo (BattleFuel.Bingo, before the
        //   game's own, which keeps no reserve) or sent home (SendHome: the enemy's strikes done) it is given the game's RTB order to it
        //   (GoHomeToField) and lands there; never taken out of the battle. The player's Return to base and the game's own RTBs
        //   (Winchester, its late bingo) take it there by themselves;
        // - landings (WatchFields, in every battle: a carrier's too): the deck of every campaign unit (fields and ships) read every
        //   look for the campaign aircraft aboard (FlightDeck._campaignUnitsOnBoard: from its landing, as it is despawned, to its
        //   launch): where it is aboard (AboardOn, kept
        //   once its host is destroyed: lost with it, Battles.LostAboard; the game's own Tags skip what is aboard a destroyed host, so
        //   it reads as destroyed too), what it fired and brought back as it landed (its rounds as last looked at in flight, LastCount:
        //   LandedFired, LandedBack); one launched again from a field, its launch (FieldUse.Launched, net of what its landing brought
        //   back, which the field's magazine took: Returned);
        // - the readback (ReadFields): FlightExit.LandedOn (Left Landed), the rounds fired of those aboard, each field's damage (the
        //   share of its damage points in destroyed systems, LandUnit._landUnitOverallDamage: partial damage counts for nothing, the
        //   game's own rule) and what each gave (FieldUsed), into Battles.Apply; summed up on the readback line ("fields: 3 placed, 2
        //   landings, 1 damaged").
        // Never fails the battle (FieldsPart, logged once); without the game's members (GameFacts.Fields), the game's own homes.
        private static Dictionary<string, BattleUnit> _fields;
        // The fields' game units standing, by tag, as last looked at.
        private static readonly Dictionary<string, ObjectBase> FieldUnits = new Dictionary<string, ObjectBase>();
        // Where each campaign aircraft is aboard (its host's tag), from its landing to its launch.
        private static readonly Dictionary<string, string> AboardOn = new Dictionary<string, string>();
        // What each campaign aircraft with a deck to land on carries in flight, as last looked at; what one aboard fired and brought back.
        private static readonly Dictionary<string, Dictionary<string, int>> LastCount = new Dictionary<string, Dictionary<string, int>>(),
                                                                             LandedFired = new Dictionary<string, Dictionary<string, int>>(),
                                                                             LandedBack = new Dictionary<string, Dictionary<string, int>>();
        // The weapons of the loadouts each aircraft launched again from a field flew (its own, those it was rearmed with).
        private static readonly Dictionary<string, HashSet<string>> Flown = new Dictionary<string, HashSet<string>>();
        // (0.23: one relaunched in another loadout read as having fired its whole first one) Each aircraft launched again
        // from a deck: the loadout it flies (Rearmed); what it fired on its sorties before (FiredBefore: each sortie counted from its
        // launch, StartCounts); what it carries of that loadout's weapons as it left the battle, or at the debrief (Carried).
        private static readonly Dictionary<string, string> Rearmed = new Dictionary<string, string>();
        private static readonly Dictionary<string, Dictionary<string, int>> FiredBefore = new Dictionary<string, Dictionary<string, int>>(),
                                                                             Carried = new Dictionary<string, Dictionary<string, int>>();
        // What each field gave, net (FieldUse); the flights told they divert to a field (by FlightKey); the tags whose home couldn't be
        // put right, those the game wouldn't send to land at one, and those sent on to land at a field going home (logged once each);
        // (one making for a field out of its reach kept on to it) those whose order to land at their old field was dropped
        // as they were rebased (Redirected: sent on to the new one once the old one's deck lets them go, HomeToField); the landings at
        // fields counted.
        private static readonly Dictionary<string, FieldUse> FieldUsed = new Dictionary<string, FieldUse>();
        private static readonly HashSet<string> DivertTold = new HashSet<string>(), RehomeFailed = new HashSet<string>(), OrderFailed = new HashSet<string>(),
                                                SentToField = new HashSet<string>(), Redirected = new HashSet<string>(), BoardLogged = new HashSet<string>();
        private static int _fieldLandings;

        private static void ResetFields()
        {
            _fields = null;
            FieldUnits.Clear();
            AboardOn.Clear();
            LastCount.Clear();
            LandedFired.Clear();
            LandedBack.Clear();
            Flown.Clear();
            Rearmed.Clear();
            FiredBefore.Clear();
            Carried.Clear();
            FieldUsed.Clear();
            DivertTold.Clear();
            RehomeFailed.Clear();
            OrderFailed.Clear();
            SentToField.Clear();
            Redirected.Clear();
            BoardLogged.Clear();
            _fieldLandings = 0;
        }

        // The plan's fields by tag (none without a plan).
        private static Dictionary<string, BattleUnit> Fields() =>
            _fields ?? (Plan == null ? new Dictionary<string, BattleUnit>()
                : _fields = Plan.Units.Where(u => u.Kind == BattleUnitKind.Field).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First()));

        // Whether the fields are looked after in this battle: some placed, the game's members there, not failed.
        private static bool FieldsOn() => Fields().Count > 0 && GameFacts.Has(GameFacts.Fields) && !HasFailed(FieldsPart);

        private static bool IsField(ObjectBase unit) => unit != null && !string.IsNullOrEmpty(unit._campaignTag) && Fields().ContainsKey(unit._campaignTag);

        // A field's game unit standing with its flight deck working (CanAcceptAircraft's own test), not taken out of the battle for
        // want of land (CheckAshore: Removed).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Standing(ObjectBase unit) =>
            unit != null && !unit.IsDestroyed && !Removed.Contains(unit._campaignTag ?? "") && unit._obp?._flightDeck != null && !unit._obp._flightDeck.Inoperable.Value;

        // An aircraft's home when it is a field of the battle standing: what it lands at; else null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ObjectBase FieldHomeOf(ObjectBase unit) => unit != null && IsField(unit._homeBase) && Standing(unit._homeBase) ? unit._homeBase : null;

        // (0.25, battle fixes item 2) A home on a field of the battle standing (its deck working), with the fields' part off
        // (failed): the game still lands one there. Never fails (false).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool FieldHomeLeft(ObjectBase unit)
        {
            try
            {
                return GameFacts.Has(GameFacts.Fields) && unit._homeBase is ObjectBase home && IsField(home) && Standing(home);
            }
            catch (Exception)
            {
                return false;
            }
        }

        // (0.25, battle fixes item 3) Whether campaign aircraft's homes on ships' decks are put right (OwnDecks): in every battle, fields
        // or none, with the game's members it uses (the fields' own, GameFacts.Fields: its home, rebasing, a deck working, its RTB order),
        // not failed (DecksPart; with fields, ManageHome does it under FieldsPart).
        private static bool DecksOn() => Plan != null && GameFacts.Has(GameFacts.Fields) && !HasFailed(DecksPart);

        // A campaign aircraft's home on the map, which it lands at by the game's own (HomeToField): a field of the battle standing
        // (FieldHomeOf), or (0.25, battle fixes items 2 and 3) its own carrier afloat with her deck working (BattleFields.OwnDeck: no
        // other ship's deck is its home, OwnDecks); else null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ObjectBase DeckHomeOf(ObjectBase unit, BattleUnit planned)
        {
            if (FieldsOn() && FieldHomeOf(unit) is ObjectBase field)
                return field;
            ObjectBase home = unit?._homeBase;
            return DecksOn() && home != null && !IsField(home) && Standing(home) && BattleFields.OwnDeck(planned, PlannedOf(home)) ? home : null;
        }

        // A game unit's plan unit, by its campaign tag (null: none, not a campaign unit).
        private static BattleUnit PlannedOf(ObjectBase unit) =>
            string.IsNullOrEmpty(unit?._campaignTag) ? null : Plan?.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);

        // What a home is called, for the log and the player: a field by its base's name, a carrier by hers, else the game's unit name.
        private static string HomeName(ObjectBase home) =>
            Fields().TryGetValue(home._campaignTag ?? "", out BattleUnit field) ? field.GroupName
            : PlannedOf(home)?.Hull?.Name ?? home._obp?._objectIniName ?? home._campaignTag;

        // (0.25, battle fixes item 3) A carrier's flight's own carrier in the battle, afloat with her deck working (BattleFields.CarrierOf,
        // Standing); else null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ObjectBase OwnCarrierUnit(BattleUnit planned)
        {
            if (!(BattleFields.CarrierOf(Plan, planned) is BattleUnit carrier))
                return null;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit != null && unit._campaignTag == carrier.Tag)
                    return Standing(unit) ? unit : null;
            return null;
        }

        // (0.25, battle fixes item 3: a land-based F/A-18 never makes for a carrier, no emergency divert; a ship's deck a
        // home only for her own flights, which stops cross-decking too) A campaign aircraft's home on a ship's deck put right
        // (BattleFields.DeckHome), each look and as the game picks one (HomeSearched), with fields in the battle or none: its own
        // carrier's deck kept; a carrier's flight with her in the battle given her (from another deck, a field or none: rebased as the
        // mission's HomeBase is, SceneCreator.RebaseAircraft, when she takes it, CanAcceptAircraft, her distance aside; one the game was
        // taking to land at its old home has that order dropped and is sent on to her once that deck lets it go, Redirected, as
        // ManageHome's rebase); any other on a ship's deck has none (Unbase: one the game was sending to land there then goes home the
        // mod's way, SendHome, flies its way home and leaves the battle there, BattleFuel.Leaves). Before, the game's pick (the nearest
        // deck of its group in its range that takes its type) was kept: Nimitz takes F/A-18s. Logged as it changes.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void OwnDecks(ObjectBase unit, BattleUnit planned)
        {
            ObjectBase home = unit._homeBase;
            bool onShip = home != null && !home.IsDestroyed && !IsField(home);
            ObjectBase carrier = BattleFields.CarrierFlight(planned) ? OwnCarrierUnit(planned) : null;
            // (Her flight deck out, her own deck is no home either: Unbase, as ManageHome does a field's.)
            BattleUnit host = onShip ? PlannedOf(home) : null;
            // ((Decks and fields) A land aircraft of one of her types may keep a carrier of its side with room as its home:
            // BattleFields.MayBoard; Battles.Apply lands it into her wing. Logged once.)
            // (The player's land aircraft only.)
            string player = Plan?.Engagement?.PlayerSideId;
            bool boards = host?.Hull != null && planned.Flight != null && planned.Flight.CarrierHullId == 0 && planned.SideId == player
                          && CampaignSession.Sim?.Deck is CarrierAir deck && BattleFields.MayBoard(planned, host, deck.Room(host.Hull, planned.UnitIni), player);
            if (boards && BoardLogged.Add(unit._campaignTag))
                Plugin.Log.LogInfo($"Decks: {unit._campaignTag} ({planned.GroupName}, land-based {planned.UnitIni}) keeps {HomeName(home)} as its home: one of her types, with room in her wing.");
            switch (BattleFields.DeckHome(planned, host, onShip, carrier != null, deckWorks: !onShip || Standing(home), boards: boards))
            {
                case BattleFields.DeckChange.ToOwn:
                    if (carrier.CanAcceptAircraft(unit, message: false, checkDistance: false))
                    {
                        bool redirect = home != null && !home.IsDestroyed && OrderedHomeTo(unit, home);
                        if (redirect)
                        {
                            unit.setOrder(Order.Type.None, null, displayOrderText: false);
                            SentToField.Remove(unit._campaignTag);
                            Redirected.Add(unit._campaignTag);
                        }
                        unit.Rebase(carrier);
                        RehomeFailed.Remove(unit._campaignTag);
                        Plugin.Log.LogInfo($"Decks: {unit._campaignTag} ({planned.GroupName}) has its own carrier {HomeName(carrier)} as its home"
                                           + (home != null && !home.IsDestroyed ? $" (it had {HomeName(home)}{(redirect ? ", its order to land there dropped" : "")})." : "."));
                        break;
                    }
                    if (RehomeFailed.Add(unit._campaignTag))
                        Plugin.Log.LogWarning($"Decks: {unit._campaignTag} ({planned.GroupName}) not taken by its own carrier {HomeName(carrier)} (no room, or her deck out).");
                    if (onShip)
                        Unbase(unit, $"{HomeName(home)}'s deck isn't its own carrier's, which doesn't take it");
                    break;
                case BattleFields.DeckChange.Unbase:
                    Unbase(unit, BattleFields.OwnDeck(planned, host) ? $"its own carrier {HomeName(home)}'s flight deck out"
                                 : $"{HomeName(home)}'s deck: a ship's deck is a home only for her own flights");
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void FindFieldUnits()
        {
            FieldUnits.Clear();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (IsField(unit) && !unit.IsDestroyed)
                    FieldUnits[unit._campaignTag] = unit;
        }

        // The plan's fields standing, for BattleFuel.FieldHome.
        private static List<BattleUnit> StandingFields() =>
            Fields().Values.Where(f => FieldUnits.TryGetValue(f.Tag, out ObjectBase unit) && Standing(unit)).ToList();

        // The game's pick of a home (Patches/FieldHomePatch, after ObjectBase.SearchForHomeBase for one with no home before it: one
        // with a home, as one launched from a deck has, gets no pick) put right for a campaign aircraft. ((0.25, battle fixes item 3)
        // With no field in the battle too: a ship's deck only its own carrier's, OwnDecks; before, skipped without fields.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void HomeSearched(ObjectBase unit)
        {
            if (!IsOurMission || Plan == null || unit == null || unit.IsDestroyed)
                return;
            bool fields = FieldsOn();
            if (!fields && !DecksOn())
                return;
            BattleUnit planned = Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
            if (planned == null || planned.Kind != BattleUnitKind.Aircraft)
                return;
            try
            {
                if (!fields)
                {
                    OwnDecks(unit, planned);
                    return;
                }
                if (FieldUnits.Count == 0)
                    FindFieldUnits();
                ManageHome(unit, planned, new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude), FuelShareOf(unit), BurnFactorOf(unit), gamePick: true);
            }
            catch (Exception e)
            {
                Failed(fields ? FieldsPart : DecksPart, e);
            }
        }

        // Its home as the far-RTB rule has it (BattleFields.Rehome, the section's comment): rebased to the field it wants (as the game
        // rebases, ObjectBase.Rebase, when the field takes it: CanAcceptAircraft), its home dropped when it wants none (a field that no
        // longer works dropped first: the mod's Return to base, SendHome, can then send it home), told when a flight of the player's
        // diverts. Logged as it changes. (One already making for its old field kept on to it, the game's ReturnTask there
        // going on whatever field its order names, and a new RTB order made no task while that one held it) One rebased while the game
        // takes it to land at its old field (its RTB order to it) has that order dropped, as Unbase does: the old field's ReturnTask
        // gives it up at its next update (its order no longer an RTB), and the next look sends it to the new one (Redirected,
        // HomeToField). One whose field is out of its reach, with none it wants, its fuel still getting it home: no
        // home in the battle, it flies home the mod's way (Unbase). ((0.25, battle fixes item 3) A ship's deck first: only its own
        // carrier's, a carrier's flight given her, OwnDecks; one with no home after the far-RTB rule has none of a ship's either.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ManageHome(ObjectBase unit, BattleUnit planned, GeoPoint at, double share, double burn, bool gamePick)
        {
            OwnDecks(unit, planned);
            ObjectBase home = unit._homeBase;
            if (home != null && !home.IsDestroyed && IsField(home) && !Standing(home))
            {
                Unbase(unit, "its field's flight deck out");
                home = null;
            }
            bool live = home != null && !home.IsDestroyed;
            string fieldTag = live && IsField(home) ? home._campaignTag : null;
            string wanted = BattleFuel.FieldHome(planned, at, share, StandingFields(), burn);
            bool Reaches(string tag) => tag != null && Fields().TryGetValue(tag, out BattleUnit f) && BattleFuel.Reaches(planned, at, share, f.Position, burn);
            bool goesHome = planned.HomeField.HasValue && !BattleFuel.ShortOfHome(planned, at, share, burn);
            switch (BattleFields.Rehome(fieldTag, live && fieldTag == null, wanted, gamePick, Reaches(fieldTag), Reaches(wanted), goesHome))
            {
                case BattleFields.HomeChange.Rebase:
                    if (FieldUnits.TryGetValue(wanted, out ObjectBase field) && field.CanAcceptAircraft(unit, message: false, checkDistance: false))
                    {
                        bool redirect = fieldTag != null && OrderedHomeTo(unit, home);
                        if (redirect)
                        {
                            unit.setOrder(Order.Type.None, null, displayOrderText: false);
                            SentToField.Remove(unit._campaignTag);
                            Redirected.Add(unit._campaignTag);
                        }
                        unit.Rebase(field);
                        bool divert = wanted != planned.HomeTag;
                        Plugin.Log.LogInfo($"Fields: {unit._campaignTag} ({planned.GroupName}) has {Fields()[wanted].GroupName} as its home"
                                           + (divert ? $", short of fuel for its own with {share:P0}" : "")
                                           + (redirect ? $"; its order to land at {Fields()[fieldTag].GroupName} dropped: it makes for {Fields()[wanted].GroupName} once that deck lets it go." : "."));
                        if (divert && Players(planned) && DivertTold.Add(FlightKey(planned)))
                            TellInBattle(unit, BattleFuel.DivertingText(planned.GroupName ?? unit._campaignTag, Fields()[wanted].GroupName,
                                planned.HomeTag != null && Fields().TryGetValue(planned.HomeTag, out BattleUnit own) ? own.GroupName
                                : CampaignSession.Sim?.State is CampaignState state ? BattleFuel.FieldName(state, planned) : null));
                    }
                    else
                    {
                        if (RehomeFailed.Add(unit._campaignTag))
                            Plugin.Log.LogWarning($"Fields: {unit._campaignTag} ({planned.GroupName}) not taken by {Fields()[wanted].GroupName} (no room, or not standing).");
                        if (fieldTag != null && gamePick)
                            Unbase(unit, "the field it wants doesn't take it");
                    }
                    break;
                case BattleFields.HomeChange.Unbase:
                    Unbase(unit, gamePick ? "its field is beyond the battle" : $"{Fields()[fieldTag].GroupName} out of its reach, its fuel enough for its own field beyond the battle");
                    // ((0.25, battle fixes item 3) No longer the nearest ship's deck of its side in its range, as the game's pick before
                    // fields were placed (NearestDeck: a land-based F/A-18 made for Nimitz): a carrier's flight her own, else none.)
                    OwnDecks(unit, planned);
                    break;
            }
        }

        // No home on the battle's map (the game's own way to drop one: a ReturnTask's as its deck is lost, FlightDeck.KillAircraft;
        // one in the game's BingoFuel state, which takes the player's orders away and needs a home to end, is put back in
        // its Default state, under the player's orders), logged; one the game was sending to land there (its RTB order to it: its
        // Winchester, bingo or Return to base) sent home the mod's way instead (TurnHome on its way when already going home, else the
        // mod's Return to base, SendHome: "mission over: going home").
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Unbase(ObjectBase unit, string why)
        {
            ObjectBase home = unit._homeBase;
            if (home == null)
                return;
            home._childAircraft.Remove(unit);
            unit._homeBase = null;
            if (unit.StateMachine?.CurrentStateName == "BingoFuel")
            {
                unit.StateMachine.SetStateByName("Default");
                unit.IsControllable = true;
            }
            Plugin.Log.LogInfo($"Homes: {unit._campaignTag} has no home in the battle ({why}; it had {home._campaignTag ?? home._obp?._objectIniName}).");
            if (!(unit.CurrentOrder.Value is Order order) || order.OrderType != Order.Type.ReturnToBase || order.TargetUnit != home)
                return;
            unit.setOrder(Order.Type.None, null, displayOrderText: false);
            BattleUnit planned = Plan?.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
            if (planned != null && GoingHome.Contains(unit._campaignTag))
                TurnHome(unit, planned, new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude));
            else if (CanSendHome())
                SendHome(new List<ObjectBase> { unit }, BattleFuel.MissionOverReason, "its deck in the battle not its home");
        }

        // Sends a campaign aircraft home to its field in the battle: the game's RTB order to it (Order.setOrder: the field's flight deck
        // takes it in, FlightDeck.createReturnTask), the mod's own way home dropped first. False when the game won't take it (logged
        // once an aircraft: it is tried again at each look); and while another deck's task still holds it
        // (ObjectBase._flightDeckState, as an old field's ReturnTask lets it go: Order.setOrder makes no ReturnTask then, and that
        // one would take the new RTB order for its own), not logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool GoHomeToField(ObjectBase unit, ObjectBase field)
        {
            try
            {
                if (OrderedHomeTo(unit, field))
                    return true;
                if (!string.IsNullOrEmpty(unit._flightDeckState))
                    return false;
                LeaderWayAt.Remove(unit._campaignTag);
                if (HomeWaypointAt.Remove(unit._campaignTag))
                    unit.RemoveWaypoints();
                unit.setOrder(Order.Type.ReturnToBase, field, displayOrderText: false);
                if (OrderedHomeTo(unit, field))
                    return true;
                if (OrderFailed.Add(unit._campaignTag))
                    Plugin.Log.LogWarning($"Fields: {unit._campaignTag} not sent to land at {field._campaignTag} (the game kept no order).");
                return false;
            }
            catch (Exception e)
            {
                if (OrderFailed.Add(unit._campaignTag))
                    Plugin.Log.LogWarning($"Fields: {unit._campaignTag} not sent to land at {field._campaignTag} ({e.Message}).");
                return false;
            }
        }

        private static bool OrderedHomeTo(ObjectBase unit, ObjectBase field) =>
            unit.CurrentOrder.Value is Order order && order.OrderType == Order.Type.ReturnToBase && order.TargetUnit == field;

        // A campaign aircraft homed on a field of the battle, looked at in CheckBingo (each look, after the joker): at bingo it goes home
        // to land there (GoHomeToField), the player told as before ("returning to base: bingo fuel"); one going home the mod's way
        // before (turned for its field beyond, then diverted here, short of fuel) or at bingo is given the order once (SentToField);
        // one sent home that was ordered elsewhere since is no longer going home (the Return to base rule, LookedHome). One at bingo
        // goes whatever it is told after (as there), the game's own bingo still bringing it home at the last. One whose
        // order to land at its old field was dropped as it was rebased (Redirected, ManageHome) is sent on to land here once the old
        // field's deck lets it go (GoHomeToField; going home or not, its reason kept). Never taken out of the battle: it lands.
        // ((0.25, battle fixes items 2 and 3) So does a carrier's flight homed on her (DeckHomeOf): at bingo it lands aboard her, by the
        // game's RTB order; before, the mod's bingo sent it to her campaign place and took it out of the battle once clear of the fight.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HomeToField(ObjectBase unit, BattleUnit planned, ObjectBase field, string reason, double share, double burn, GeoPoint at)
        {
            string tag = unit._campaignTag;
            string name = HomeName(field);
            if (reason != BattleFuel.BingoReason && BattleFuel.Bingo(planned, at, share, burn))
            {
                HomeReason[tag] = BattleFuel.BingoReason;
                GoingHome.Add(tag);
                bool sent = GoHomeToField(unit, field);
                if (sent)
                {
                    SentToField.Add(tag);
                    Redirected.Remove(tag);
                }
                if (reason == null && BingoTold.Add(planned.GroupName ?? tag) && Players(planned))
                    TellInBattle(unit, $"{planned.GroupName} returning to base: {BattleFuel.BingoReason}");
                Plugin.Log.LogInfo($"Bingo: {tag} ({planned.GroupName}){(reason != null ? $", going home ({reason})," : "")} {(sent ? "makes for" : "not sent to")} "
                                   + $"{name} to land, with {share:P0} of its fuel.");
                return;
            }
            if (Redirected.Contains(tag))
            {
                if (!GoHomeToField(unit, field))
                    return;
                Redirected.Remove(tag);
                if (reason != null)
                    SentToField.Add(tag);
                Plugin.Log.LogInfo($"Fields: {tag} ({planned.GroupName}) makes for {name} to land{(reason != null ? $" ({reason})" : "")}, redirected.");
                return;
            }
            if (reason == null || OrderedHomeTo(unit, field))
                return;
            if (HomeWaypointAt.ContainsKey(tag) || reason == BattleFuel.BingoReason && !SentToField.Contains(tag))
            {
                if (GoHomeToField(unit, field) && SentToField.Add(tag))
                    Plugin.Log.LogInfo($"Home: {tag} ({planned.GroupName}) going home ({reason}) makes for {name} to land.");
                return;
            }
            if (reason == BattleFuel.BingoReason)
                return;
            GoingHome.Remove(tag);
            HomeReason.Remove(tag);
            Plugin.Log.LogInfo($"Home: {tag} ({planned.GroupName}) no longer going home ({reason}): a new order.");
        }

        // Each look: the fields standing (FieldUnits), the campaign aircraft aboard each deck of the battle (fields and ships, as the game
        // registers them: FlightDeck._campaignUnitsOnBoard), and what those with a deck to land on carry in flight (LastCount); each
        // found aboard anew has landed (Landed), each aboard before and in flight again was launched (Launched). A host destroyed keeps
        // those aboard it (lost with it). One on a deck waiting for its launch (in the game's lists, not in flight) is still aboard. In
        // every battle, fields or none: a flight aboard a carrier as it ends is refuelled there (Battles.Apply).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchFields(BattlePlan plan)
        {
            if (plan == null || _startTime < 0)
                return;
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            var aboard = new Dictionary<string, string>();
            var down = new HashSet<string>();
            FieldUnits.Clear();
            foreach (ObjectBase unit in objects._listOfAllUnits)
            {
                string tag = unit == null ? null : unit._campaignTag;
                if (string.IsNullOrEmpty(tag) || NotCampaign(tag))
                    continue;
                if (unit.IsDestroyed)
                {
                    down.Add(tag);
                    continue;
                }
                if (Fields().ContainsKey(tag))
                    FieldUnits[tag] = unit;
                FlightDeck deck = unit._obp?._flightDeck;
                if (deck != null)
                    foreach (FlightDeck.CampaignUnitOnBoard onBoard in deck._campaignUnitsOnBoard)
                        if (!string.IsNullOrEmpty(onBoard?.CampaignTag))
                            aboard[onBoard.CampaignTag] = tag;
            }
            var about = new Dictionary<string, ObjectBase>();
            foreach (ObjectBase aircraft in objects._listOfAllAircraftObjects)
            {
                string tag = aircraft == null || aircraft.IsDestroyed ? null : aircraft._campaignTag;
                if (string.IsNullOrEmpty(tag) || NotCampaign(tag))
                    continue;
                about[tag] = aircraft;
                if (aircraft is Aircraft plane && plane._isInFlight && aircraft._homeBase != null && Entered.Contains(tag))
                    LastCount[tag] = Count(aircraft);
            }
            foreach (var entry in aboard)
                if (!AboardOn.TryGetValue(entry.Key, out string was) || was != entry.Value)
                    Landed(plan, entry.Key, entry.Value);
            foreach (string tag in AboardOn.Keys.ToList())
                if (!aboard.ContainsKey(tag) && !down.Contains(AboardOn[tag]) && about.TryGetValue(tag, out ObjectBase again) && again is Aircraft flying && flying._isInFlight)
                    Launched(plan, tag, AboardOn[tag], again);
        }

        // A campaign aircraft found aboard `host`: what it fired and brought back (its rounds as it came in, StartCounts, against those
        // last looked at in flight), no longer flying home (its reason kept for the record).
        private static void Landed(BattlePlan plan, string tag, string host)
        {
            AboardOn[tag] = host;
            if (StartCounts.TryGetValue(tag, out Dictionary<string, int> start) && LastCount.TryGetValue(tag, out Dictionary<string, int> back))
            {
                LandedFired[tag] = start.Where(e => e.Value - (back.TryGetValue(e.Key, out int n) ? n : 0) > 0)
                    .ToDictionary(e => e.Key, e => e.Value - (back.TryGetValue(e.Key, out int n) ? n : 0));
                LandedBack[tag] = new Dictionary<string, int>(back);
            }
            GoingHome.Remove(tag);
            HomeWaypointAt.Remove(tag);
            LeaderWayAt.Remove(tag);
            Redirected.Remove(tag);
            BattleUnit planned = plan.Units.FirstOrDefault(u => u.Tag == tag);
            bool field = Fields().TryGetValue(host, out BattleUnit at);
            if (field)
                _fieldLandings++;
            Plugin.Log.LogInfo($"Landed: {tag} ({planned?.GroupName}) aboard {(field ? at.GroupName : plan.Units.FirstOrDefault(u => u.Tag == host)?.Hull?.Name ?? host)}.");
        }

        // A campaign aircraft aboard `host` in flight again: from a field, its launch drawn from it, net of what its landing brought back
        // (FieldUse); a new sortie (its landing's readings and its going home dropped; a fuel-out of it noted again). (One
        // launched again in another loadout read as having fired its whole first one, and its flight kept that one's weapons) From any
        // deck, each sortie counted on its own: what it fired before kept (FiredBefore), its rounds now its new start (StartCounts:
        // what the deck armed it with, its loadout's when not read yet) and its full range its new entry range (EntryRange: filled
        // there); the loadout it flies kept (Rearmed), so that its flight carries on what it has (FlightExit.Loadout, Carries).
        private static void Launched(BattlePlan plan, string tag, string host, ObjectBase aircraft)
        {
            AboardOn.Remove(tag);
            BattleUnit planned = plan.Units.FirstOrDefault(u => u.Tag == tag);
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim?.Catalog;
            string loadout = aircraft._obp?._loadoutVariant;
            if (planned != null && Fields().TryGetValue(host, out BattleUnit field) && catalog != null)
            {
                if (!FieldUsed.TryGetValue(host, out FieldUse use))
                    FieldUsed[host] = use = new FieldUse();
                if (!Flown.TryGetValue(tag, out HashSet<string> keys))
                    Flown[tag] = keys = new HashSet<string>(LoadoutKeys(catalog, planned.UnitIni, planned.LoadoutName));
                keys.UnionWith(LoadoutKeys(catalog, planned.UnitIni, loadout));
                use.Launched(catalog, planned.UnitIni, loadout);
                if (LandedBack.TryGetValue(tag, out Dictionary<string, int> back))
                    use.Returned(back, keys);
                Plugin.Log.LogInfo($"Fields: {tag} ({planned.GroupName}) launched again from {field.GroupName} ({loadout}).");
            }
            if (planned != null && planned.Kind == BattleUnitKind.Aircraft)
            {
                if (LandedFired.TryGetValue(tag, out Dictionary<string, int> spent))
                    FiredBefore[tag] = Sum(FiredBefore.TryGetValue(tag, out Dictionary<string, int> before) ? before : null, spent);
                Dictionary<string, int> armed = Count(aircraft);
                if (armed.Count == 0 && catalog?.Aircraft(planned.UnitIni) is Core.Data.AircraftSpec spec && spec.Loadouts.Count > 0)
                    armed = new Dictionary<string, int>(spec.Loadout(loadout ?? planned.LoadoutName).Weapons);
                StartCounts[tag] = armed;
                if (aircraft._obp != null && aircraft._obp._maxRangeInKm > 0)
                    EntryRange[tag] = aircraft._obp._maxRangeInKm;
                Rearmed[tag] = loadout ?? planned.LoadoutName;
                Carried.Remove(tag);
            }
            LandedFired.Remove(tag);
            LandedBack.Remove(tag);
            HomeReason.Remove(tag);
            GoingHome.Remove(tag);
            HomeWaypointAt.Remove(tag);
            LeaderWayAt.Remove(tag);
            SentToField.Remove(tag);
            Redirected.Remove(tag);
            LookedDown.Remove(tag);
        }

        private static IEnumerable<string> LoadoutKeys(Core.Data.IUnitCatalog catalog, string unitIni, string loadout) =>
            catalog.Aircraft(unitIni) is Core.Data.AircraftSpec spec && spec.Loadouts.Count > 0 ? spec.Loadout(loadout).Weapons.Keys : Enumerable.Empty<string>();

        // Two counts of rounds added up, by ammunition (either may be null).
        private static Dictionary<string, int> Sum(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b)
        {
            var sum = new Dictionary<string, int>();
            foreach (var entry in (a ?? new Dictionary<string, int>()).Concat(b ?? new Dictionary<string, int>()))
                sum[entry.Key] = (sum.TryGetValue(entry.Key, out int n) ? n : 0) + entry.Value;
            return sum;
        }

        // What an aircraft launched again carries of the loadout it flies (Rearmed), from its rounds `counted` (no gun's); null when
        // it wasn't launched again.
        private static Dictionary<string, int> CarriedOf(BattlePlan plan, string tag, IReadOnlyDictionary<string, int> counted)
        {
            if (!Rearmed.TryGetValue(tag, out string loadout) || !(CampaignSession.Sim?.Catalog is Core.Data.IUnitCatalog catalog)
                || !(plan?.Units.FirstOrDefault(u => u.Tag == tag) is BattleUnit planned))
                return null;
            var keys = new HashSet<string>(LoadoutKeys(catalog, planned.UnitIni, loadout));
            return (counted ?? new Dictionary<string, int>()).Where(c => keys.Contains(c.Key) && c.Value > 0).ToDictionary(c => c.Key, c => c.Value);
        }

        // Each field's damage, by tag: the share of its damage points in its destroyed systems (the game's own count,
        // LandUnit._landUnitOverallDamage); a field destroyed is among the destroyed.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, double> FieldDamages()
        {
            var damages = new Dictionary<string, double>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit is LandUnit land && !land.IsDestroyed && IsField(land) && land._totalDamagePoints > 0.1f)
                    damages[land._campaignTag] = Math.Max(0, Math.Min(1, land._landUnitOverallDamage / land._totalDamagePoints));
            return damages;
        }

        // The decks' readback at the debrief (a last look first): the rounds fired of those aboard as they landed (over what the game
        // reads of one on a deck waiting for a launch, armed anew; with their sorties before, FiredBefore); what those launched again
        // carry of the loadout they fly (Carried: in flight now, else as they landed last); the fields' damage (none read: none) and
        // what each gave; the readback line's part ("fields: 3 placed, 2 landings, 1 damaged"; with no field, "fields none" and those
        // aboard ships).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, FieldUse> ReadFields(BattlePlan plan, ICollection<string> destroyed, Dictionary<string, double> damage,
                                                               Dictionary<string, Dictionary<string, int>> fired, List<string> readback)
        {
            // (The battle's plan, Plan being dropped at the debrief's exit.)
            _fields = _fields ?? plan.Units.Where(u => u.Kind == BattleUnitKind.Field).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            if (!GameFacts.Has(GameFacts.Fields))
            {
                readback.Add("fields off");
                return null;
            }
            if (HasFailed(FieldsPart))
            {
                readback.Add("fields not read (the battle's watch failed)");
                return null;
            }
            try
            {
                WatchFields(plan);
                // ((0.23) A last look at the fields' parked aircraft, launched or landed since the last one, before what
                // each field gave is taken.)
                if (_carriers != null && _parked?.Count > 0 && GameFacts.Has(GameFacts.AirWings))
                    WatchWings(plan);
                foreach (string tag in AboardOn.Keys)
                    if (LandedFired.TryGetValue(tag, out Dictionary<string, int> spent))
                        fired[tag] = Sum(FiredBefore.TryGetValue(tag, out Dictionary<string, int> before) ? before : null, spent);
                // (Those launched again: what each carries of the loadout it flies, in flight now, else aboard as it landed last; one
                // that left the battle as it left, CheckBingo.)
                foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                    if (aircraft != null && !aircraft.IsDestroyed && aircraft is Aircraft plane && plane._isInFlight && !string.IsNullOrEmpty(aircraft._campaignTag)
                        && !Gone.ContainsKey(aircraft._campaignTag) && CarriedOf(plan, aircraft._campaignTag, Count(aircraft)) is Dictionary<string, int> carries)
                        Carried[aircraft._campaignTag] = carries;
                foreach (string tag in AboardOn.Keys)
                    if (CarriedOf(plan, tag, LandedBack.TryGetValue(tag, out Dictionary<string, int> back) ? back : null) is Dictionary<string, int> carries)
                        Carried[tag] = carries;
                if (Fields().Count == 0)
                {
                    readback.Add($"fields none{(AboardOn.Count > 0 ? $" ({AboardOn.Count} campaign aircraft aboard ships)" : "")}");
                    return null;
                }
                Dictionary<string, double> hit = FieldDamages();
                foreach (var entry in hit)
                    damage[entry.Key] = entry.Value;
                var used = FieldUsed.ToDictionary(u => u.Key, u => u.Value);
                int placed = Fields().Keys.Count(Seen.Contains);
                List<BattleUnit> damaged = Fields().Values.Where(f => destroyed.Contains(f.Tag) || hit.TryGetValue(f.Tag, out double share) && share >= BattleFields.DamageCounts).ToList();
                foreach (BattleUnit field in damaged)
                    Plugin.Log.LogInfo($"Fields: {field.GroupName} ({(field.SideId == plan.Engagement.PlayerSideId ? "ours" : "the enemy's")}) "
                                       + (destroyed.Contains(field.Tag) ? "destroyed" : $"hit, {hit[field.Tag]:P0} of its damage points") + ".");
                foreach (var entry in used.Where(u => u.Value.Weapons.Any(w => w.Value != 0) || u.Value.FuelT > 0))
                    Plugin.Log.LogInfo($"Fields: {Fields()[entry.Key].GroupName} gave {entry.Value.FuelT:0.#} t of fuel"
                                       + string.Concat(entry.Value.Weapons.Where(w => w.Value != 0).Select(w => $", {w.Value} {w.Key}")) + " on balance.");
                readback.Add($"fields: {placed} placed, {_fieldLandings} landings, {damaged.Count} damaged");
                return used;
            }
            catch (Exception e)
            {
                Failed("reading back the fields", e);
                readback.Add("fields FAILED");
                return null;
            }
        }

        // --- Carriers' air wings (0.22: carriers' aircraft losses persist, ordnance drawn from the carrier's magazine) ---
        // The carriers' aircraft aren't campaign units (the game spawns them from the flight deck the mission gave the carrier: its
        // wing as it is, Core/Sim/CarrierWings.Lines). At the debrief, each carrier still afloat: (losses were
        // missed, a destroyed aircraft is taken out of the lists before it is marked so) its aircraft lost counted, what it came in
        // with less what it has now (its flight deck's own by type, those in its launches waiting, those landed and cooling down
        // (CoolDownTask, also among the tasks still to be added), those on its deck in another task, and every aircraft whose home
        // it is), a surplus of the type on another carrier of its side (diverted there) credited, never fewer than those seen
        // destroyed (noted every look by their carrier's tag and type; not those despawned on landing); what its magazine
        // gave: what it held as the battle began, less what its flight deck holds now, what its aircraft still out carry (the deck
        // takes it back on landing) and what its launches waiting were armed with (taken at arming, given back if called off:
        // FlightDeck.createLaunchTask, abortLaunchTask). Both into the result (BattleExit.Leave). (0.25: the same for
        // carriers) The player's carrier came in with her flights ready on her deck too (BattleUnit.ParkedReady, ready-up tasks:
        // CarrierWings.CameIn) and their load on top of her magazine (CarrierWings.ReadyLoad); how many of each still wait on her deck,
        // read off her launches waiting by type and loadout, goes on them (ParkedReady.Waiting, for Battles.SettleDecks).
        private static readonly Dictionary<int, (string CarrierTag, string SideId, string Ini)> WingAircraft = new Dictionary<int, (string, string, string)>();
        private static readonly HashSet<int> WingDown = new HashSet<int>();
        private static bool _wingsFailed;

        private static void ResetWings()
        {
            WingAircraft.Clear();
            WingDown.Clear();
            _wingsFailed = false;
            _parked = null;
            FieldCame.Clear();
            ParkedCarry.Clear();
            ParkedBack.Clear();
            LandedTypes.Clear();
            AircraftLooked.Clear();
            _wingsLooked = false;
            ResetCarrierAir();
            ResetStandOff();
        }

        // (0.23: allied aircraft rearm during the battle as in the normal game, the maintenance done on leaving
        // the battle) The fields' parked aircraft (BattleUnit.ParkedIds, written into their air groups: MissionWriter), read as a
        // carrier's wing, with the fields' game members (GameFacts.Fields): what each field came in with, by type, off its deck at
        // the first look once the mission's load is over (FieldCame: the game's AddVehicle adds none beyond its AircraftCapacity); an
        // aircraft that isn't a campaign unit, first seen with a field as its home as it comes off that field's deck (in one of its
        // LaunchTasks, or new since the last look: not a ship's helicopter or another rehomed there) and of a type parked
        // there or landed back there, is one of its parked ones launched (FieldUse.Sortie: its loadout drawn from the base's stocks
        // after the battle; one landed on it again launches anew, as a new object), what it carries noted every look (ParkedCarry,
        // the object kept) and, once it lands on a field, taken off that field's draw as its magazine took it in (FieldUse.Returned):
        // DeSpawn sets its spawn time to the end of time, then destroyObject takes it out of the lists before marking it
        // destroyed, so it is found gone from the list at the next look (LookParked, and a last one at the debrief, ReadFields).
        // Landed back, its next launch of its type there is the same airframe once more (ParkedBack, FieldUse.Again: not one more to
        // maintenance). One seen destroyed is lost (WingDown). At the debrief, Wings counts them as a carrier's (Core/Sim/DeckTally),
        // a field they landed on with none of their type parked counted as having come in with none (LandedTypes): lost, by the
        // field's tag, into the result's WingLost (Battles.ApplyFields, BattleFields.SettleParked).
        // Counts, not identity: a campaign aircraft landed on a field may launch as one of its type there (the game hands its tag to
        // the next of that type and squadron launched: FlightDeck.AssignCampaignUnitTagToLaunchedUnit), counted as a guest
        // (GuestsAboard) until then. Those launched are the game's to fly home (bingo, RTB), as a carrier's are.
        private static Dictionary<string, BattleUnit> _parked;
        private static readonly Dictionary<string, Dictionary<string, int>> FieldCame = new Dictionary<string, Dictionary<string, int>>();
        private static readonly Dictionary<int, ParkedOut> ParkedCarry = new Dictionary<int, ParkedOut>();
        private static readonly Dictionary<(string Field, string Type), int> ParkedBack = new Dictionary<(string, string), int>();
        private static readonly HashSet<(string Field, string Type)> LandedTypes = new HashSet<(string, string)>();
        private static readonly HashSet<int> AircraftLooked = new HashSet<int>();
        private static bool _wingsLooked;

        // One of a field's parked aircraft out: the field it launched from, the game's object, its type and what it carries of its
        // loadout's weapons (Keys) at the last look.
        private sealed class ParkedOut
        {
            public string Field, Type;
            public ObjectBase Aircraft;
            public Dictionary<string, int> Carries;
            public HashSet<string> Keys;
        }

        // The plan's fields with aircraft parked, by tag.
        private static Dictionary<string, BattleUnit> ParkedFields() =>
            Plan == null ? new Dictionary<string, BattleUnit>()
                : Plan.Units.Where(u => u.Kind == BattleUnitKind.Field && u.ParkedIds.Values.Any(ids => ids.Count > 0)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());

        // What a deck has now of one type of its own aircraft (`type`): its flight deck's own, those in its launches waiting, those
        // landed and cooling down (CoolDownTask, also among the tasks still to be added), those on its deck in another task (not a
        // campaign aircraft landing there or relaunched from there, 0.22.1), and every one out whose home it is
        // (`out_`); campaign aircraft aboard (GuestsAboard) not taken off here.
        private static int DeckHave(FlightDeck deck, List<FlightDeckTask> tasks, List<ObjectBase> out_, string type)
        {
            var outSet = new HashSet<ObjectBase>(out_);
            return deck._vehiclesOnBoard.Where(v => v._fileName == type).Sum(v => v.Numbers)
                   + tasks.OfType<PendingLaunchTask>().Where(p => p.VehicleType?._fileName == type).Sum(p => p.LaunchCount)
                   + tasks.OfType<CoolDownTask>().Count(c => c.iniRef == type)
                   + tasks.Where(t => !(t is PendingLaunchTask) && !(t is CoolDownTask)).Select(t => t.Vehicle)
                       .Where(v => v != null && !v.IsDestroyed && !outSet.Contains(v) && string.IsNullOrEmpty(v._campaignTag)
                                   && v._obp?._objectIniName == type).Distinct().Count()
                   + out_.Count(a => a._obp?._objectIniName == type);
        }

        // Each field's parked aircraft as it came in, read once off its deck (FieldCame), by the types written for it.
        private static void NoteFieldsCame()
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            foreach (ObjectBase unit in objects._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || FieldCame.ContainsKey(unit._campaignTag)
                    || !_parked.TryGetValue(unit._campaignTag, out BattleUnit field) || unit._obp?._flightDeck == null)
                    continue;
                FlightDeck deck = unit._obp._flightDeck;
                List<FlightDeckTask> tasks = deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd).Where(t => t != null).ToList();
                List<ObjectBase> out_ = objects._listOfAllAircraftObjects.Where(a => a != null && !a.IsDestroyed && string.IsNullOrEmpty(a._campaignTag) && a._homeBase == unit).ToList();
                var came = new Dictionary<string, int>();
                foreach (var parked in field.ParkedIds.Where(p => p.Value.Count > 0))
                    came[parked.Key] = Math.Min(parked.Value.Count, Math.Max(0, DeckHave(deck, tasks, out_, parked.Key) - GuestsAboard(deck, tasks, parked.Key)));
                FieldCame[field.Tag] = came;
                Plugin.Log.LogInfo($"Fields: {field.GroupName} ({(field.SideId == Plan?.Engagement.PlayerSideId ? "ours" : "the enemy's")}) parked "
                                   + string.Join(", ", came.Select(c => $"{c.Value} {c.Key}" + (c.Value < field.ParkedIds[c.Key].Count ? $" (of {field.ParkedIds[c.Key].Count} written)" : ""))) + ".");
            }
        }

        // Whether an aircraft that isn't a campaign unit, first seen with `field` as its home, is one of the parked ones coming off its
        // deck (the class comment above): of a type parked there or landed back there, in one of its deck's launches or new since the
        // last look.
        private static bool ParkedLaunching(BattleUnit field, ObjectBase aircraft, int id)
        {
            string type = aircraft._obp?._objectIniName;
            if (type == null || !(field.ParkedIds.TryGetValue(type, out List<int> ids) && ids.Count > 0 || LandedTypes.Contains((field.Tag, type))))
                return false;
            if (_wingsLooked && !AircraftLooked.Contains(id))
                return true;
            FlightDeck deck = aircraft._homeBase?._obp?._flightDeck;
            return deck != null && deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd).OfType<LaunchTask>().Any(t => t != null && t.Vehicle == aircraft);
        }

        // One of a field's parked aircraft launched (`field`: its tag): its loadout drawn from the field (FieldUse.Sortie; one of its
        // type landed back there, the same airframe again), what it carries noted from now on.
        private static void ParkedLaunched(string field, ObjectBase aircraft)
        {
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim?.Catalog;
            string type = aircraft._obp?._objectIniName, loadout = aircraft._obp?._loadoutVariant;
            if (catalog == null || type == null)
                return;
            if (!FieldUsed.TryGetValue(field, out FieldUse use))
                FieldUsed[field] = use = new FieldUse();
            bool again = ParkedBack.TryGetValue((field, type), out int back) && back > 0;
            if (again)
                ParkedBack[(field, type)] = back - 1;
            use.Sortie(catalog, type, loadout, again);
            ParkedCarry[aircraft.GetInstanceID()] = new ParkedOut
            {
                Field = field, Type = type, Aircraft = aircraft, Carries = Count(aircraft), Keys = new HashSet<string>(LoadoutKeys(catalog, type, loadout)),
            };
            Plugin.Log.LogInfo($"Fields: a parked {type} launched{(again ? " again" : "")} from {(Fields().TryGetValue(field, out BattleUnit unit) ? unit.GroupName : field)} ({loadout}).");
        }

        // The parked aircraft out (ParkedCarry) at a look (`listed`: the ids of the aircraft listed now): one still listed, what it
        // carries; one gone from the list, landed on a field (DeSpawn: its spawn time the end of time; its home's field, else the field
        // with a cool-down of its serial) its draw netted with what it brought back (FieldUse.Returned) and noted landed back there
        // (ParkedBack, LandedTypes), else shot down or landed elsewhere, nothing to net.
        private static void LookParked(HashSet<int> listed)
        {
            foreach (int id in ParkedCarry.Keys.ToList())
            {
                ParkedOut parked = ParkedCarry[id];
                ObjectBase aircraft = parked.Aircraft;
                if (listed.Contains(id) && !ReferenceEquals(aircraft, null) && !aircraft.IsDestroyed)
                {
                    parked.Carries = Count(aircraft);
                    continue;
                }
                ParkedCarry.Remove(id);
                if (ReferenceEquals(aircraft, null) || aircraft._spawnTime < double.MaxValue)
                    continue;
                string on = IsField(aircraft._homeBase) ? aircraft._homeBase._campaignTag : FieldCooling(parked.Type, aircraft._obp?._objectSerialNumber);
                if (string.IsNullOrEmpty(on) || !Fields().TryGetValue(on, out BattleUnit field))
                    continue;
                if (!FieldUsed.TryGetValue(on, out FieldUse use))
                    FieldUsed[on] = use = new FieldUse();
                use.Returned(parked.Carries, parked.Keys);
                ParkedBack[(on, parked.Type)] = (ParkedBack.TryGetValue((on, parked.Type), out int back) ? back : 0) + 1;
                LandedTypes.Add((on, parked.Type));
                Plugin.Log.LogInfo($"Fields: a parked {parked.Type} landed on {field.GroupName}, back with "
                                   + (parked.Carries.Any(c => parked.Keys.Contains(c.Key) && c.Value > 0)
                                       ? string.Join(", ", parked.Carries.Where(c => parked.Keys.Contains(c.Key) && c.Value > 0).Select(c => $"{c.Value} {c.Key}")) : "none of its loadout") + ".");
            }
        }

        // The field whose deck has a cool-down of a `type` of serial `serial` (one just landed there), or null.
        private static string FieldCooling(string type, string serial)
        {
            if (string.IsNullOrEmpty(serial))
                return null;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                FlightDeck deck = unit == null || unit.IsDestroyed || !IsField(unit) ? null : unit._obp?._flightDeck;
                if (deck != null && deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd).OfType<CoolDownTask>().Any(c => c != null && c.iniRef == type && c.serialNumber == serial))
                    return unit._campaignTag;
            }
            return null;
        }

        // The plan's carriers with kept wings, by tag.
        private static Dictionary<string, BattleUnit> Carriers()
        {
            var carriers = new Dictionary<string, BattleUnit>();
            if (Plan == null || CampaignSession.Sim == null)
                return carriers;
            foreach (BattleUnit unit in Plan.Units.Where(u => u.Hull != null && u.Kind == BattleUnitKind.Ship))
                if (CarrierWings.Tracked(CampaignSession.Sim.Catalog.Ship(unit.UnitIni), unit.Hull))
                    carriers[unit.Tag] = unit;
            return carriers;
        }

        private static Dictionary<string, BattleUnit> _carriers;

        // (`plan`: the debrief's, Plan dropped by then.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchWings(BattlePlan plan = null)
        {
            if ((plan ?? Plan) == null || _wingsFailed)
                return;
            try
            {
                _carriers = _carriers ?? Carriers();
                // ((0.23) And the fields with aircraft parked: the class comment above.)
                _parked = _parked ?? (GameFacts.Has(GameFacts.Fields) ? ParkedFields() : new Dictionary<string, BattleUnit>());
                if (_carriers.Count == 0 && _parked.Count == 0)
                    return;
                if (_parked.Count > 0 && _loadDone)
                    NoteFieldsCame();
                var listed = new HashSet<int>();
                foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                {
                    if (aircraft == null)
                        continue;
                    int id = aircraft.GetInstanceID();
                    listed.Add(id);
                    if (!string.IsNullOrEmpty(aircraft._campaignTag))
                        continue;
                    if (!WingAircraft.ContainsKey(id))
                    {
                        string carrier = aircraft._homeBase?._campaignTag;
                        if (string.IsNullOrEmpty(carrier) || aircraft.IsDestroyed)
                            continue;
                        // ((0.23) Or one of a field's parked aircraft coming off its deck: the fields' class comment above.)
                        bool parked = false;
                        if (!_carriers.TryGetValue(carrier, out BattleUnit unit))
                        {
                            if (_parked.Count == 0 || !Fields().TryGetValue(carrier, out unit) || !ParkedLaunching(unit, aircraft, id))
                                continue;
                            parked = true;
                        }
                        WingAircraft[id] = (carrier, unit.SideId, aircraft._obp?._objectIniName);
                        if (parked)
                            ParkedLaunched(carrier, aircraft);
                    }
                    // (Not one despawned on landing, on this deck or another: DeSpawn sets its spawn time to the end of time first.)
                    if (aircraft.IsDestroyed && aircraft._spawnTime < double.MaxValue && WingDown.Add(id))
                        Plugin.Log.LogInfo($"{(Fields().ContainsKey(WingAircraft[id].CarrierTag) ? "Fields" : "Air wing")}: a {WingAircraft[id].Ini} of {WingAircraft[id].CarrierTag} lost.");
                }
                // ((0.23) The fields' parked aircraft out: what they carry, and those landed.)
                LookParked(listed);
                AircraftLooked.Clear();
                AircraftLooked.UnionWith(listed);
                _wingsLooked = true;
            }
            catch (Exception e)
            {
                _wingsFailed = true;
                Failed(WingsPart, e);
            }
        }

        // (0.22.1, found while planning carrier air on the map) Campaign aircraft of a type that landed on this deck, counted in
        // its numbers above while held (a field's tagged F/A-18s on an F/A-18 deck): they were taken for the wing's own, hiding its real
        // losses or credited to another carrier as one diverted there. The game registers one aboard as it lands
        // (FlightDeck._campaignUnitsOnBoard, by its squadron) and gives it a cool-down (counted above by its CoolDownTask); after
        // that it goes into the deck's numbers only if the deck has its squadron (AddVehicle: our missions write none, "Default",
        // while a carrier's air group names SquadronN), else it is gone, its registration kept. So: one whose squadron is aboard,
        // counted (its name matched as the game matches it); else only while a cool-down of its squadron runs. (Left, rare: a full
        // deck, AddVehicle failing for want of room, its guest then subtracted though gone.) (0.23, checked for the airfields:
        // every type's _squadrons.ini has a [Default] section, which FlightDeck.LoadAircraftData gives each type a
        // deck takes, so ours go into its numbers, `held`; the cool-down branch is for a squadron that isn't.)
        // (0.25) An allied aircraft writes its nation's squadron (MissionWriter: SquadronReference=Squadron22; a field's parked ones too):
        // every deck taking its type has all of the type's squadrons (LoadAircraftData: [Default] and Squadron1 to NumberOfSquadrons), so
        // it is `held` as the Default's are, and counted.
        private static int GuestsAboard(FlightDeck deck, List<FlightDeckTask> tasks, string type)
        {
            int guests = 0;
            foreach (IGrouping<string, FlightDeck.CampaignUnitOnBoard> squadron in deck._campaignUnitsOnBoard
                         .Where(c => c != null && string.Equals(c.IniRef, type, StringComparison.OrdinalIgnoreCase))
                         .GroupBy(c => c.SquadronRef ?? "", StringComparer.OrdinalIgnoreCase))
            {
                bool held = deck._vehiclesOnBoard.Any(v => v._fileName == type && v.Squadrons != null
                                                           && v.Squadrons.Any(s => s._name == squadron.Key));
                int coolingDown = tasks.OfType<CoolDownTask>().Count(c => c.iniRef == type && string.Equals(c.squadronRef, squadron.Key, StringComparison.OrdinalIgnoreCase));
                guests += held ? squadron.Count() : Math.Min(squadron.Count(), coolingDown);
            }
            return guests;
        }

        // The carriers' aircraft lost, and what each carrier still afloat drew from its magazine.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (List<(string SideId, string CarrierTag, string UnitIni)> Lost, Dictionary<string, WingDraw> Used) Wings()
        {
            var lost = new List<(string SideId, string CarrierTag, string UnitIni)>();
            var used = new Dictionary<string, WingDraw>();
            if (_wingsFailed || CampaignSession.Sim == null || _carriers == null)
                return (lost, used);
            // (0.22: a failure goes to its call, OnDebriefExit, which then takes nothing of the wings rather than
            // the part read before it.)
            Core.Data.IUnitCatalog catalog = CampaignSession.Sim.Catalog;
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            // (An aircraft that has just landed is despawned, DeSpawn, and back in its deck's numbers only
            // once its cool-down is over: it was counted lost.) First what each carrier came in with and has now, by type, then
            // the losses, a type's surplus on another carrier of the same side (an aircraft diverted there) credited to the one
            // short of it (Core/Sim/DeckTally.Losses). (0.23) The fields' parked aircraft the same, from what each came in with as
            // read (FieldCame), a surplus on a carrier or a field of the same side credited alike; a field destroyed is settled
            // whole in the campaign (BattleFields.SettleParked), a carrier sunk takes its wing.
            var tally = new List<DeckTally>();
            var ships = new List<ObjectBase>();
            foreach (ObjectBase ship in objects._listOfAllUnits)
            {
                if (ship == null || ship.IsDestroyed || string.IsNullOrEmpty(ship._campaignTag) || ship._obp?._flightDeck == null)
                    continue;
                bool isCarrier = _carriers.TryGetValue(ship._campaignTag, out BattleUnit carrier);
                if (!isCarrier && (_parked == null || _parked.Count == 0 || !Fields().TryGetValue(ship._campaignTag, out carrier)))
                    continue;
                FlightDeck deck = ship._obp._flightDeck;
                List<FlightDeckTask> tasks = deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd).Where(t => t != null).ToList();
                List<ObjectBase> out_ = objects._listOfAllAircraftObjects.Where(a => a != null && !a.IsDestroyed && string.IsNullOrEmpty(a._campaignTag) && a._homeBase == ship).ToList();
                // ((0.23) A field: what it came in with as read, and none of a type parked elsewhere that landed on it.)
                // ((0.25: the same for carriers) A carrier: her aircraft aboard and her flights ready on her deck, CameIn.)
                List<(string Aircraft, int Count)> cameIn = isCarrier ? CarrierWings.CameIn(catalog.Ship(carrier.UnitIni), carrier.Hull, carrier.ParkedReady).Where(g => g.Count > 0).ToList()
                    : (FieldCame.TryGetValue(carrier.Tag, out Dictionary<string, int> read) ? read.Where(r => r.Value > 0).Select(r => (r.Key, r.Value)).ToList() : new List<(string, int)>())
                    .Concat(LandedTypes.Where(l => l.Field == carrier.Tag && !(read != null && read.TryGetValue(l.Type, out int n) && n > 0)).Select(l => (l.Type, 0))).ToList();
                foreach (var (type, came) in cameIn)
                {
                    int have = DeckHave(deck, tasks, out_, type);
                    int guests = GuestsAboard(deck, tasks, type);
                    if (guests > have)
                        Plugin.Log.LogWarning($"Wings: {carrier.Tag} counts {have} {type} with {guests} campaign aircraft aboard; none of its own taken as left.");
                    tally.Add(new DeckTally
                    {
                        HostTag = carrier.Tag, SideId = carrier.SideId, Type = type, Came = came, Have = Math.Max(0, have - guests),
                        Seen = WingDown.Count(id => WingAircraft.TryGetValue(id, out var a) && a.CarrierTag == carrier.Tag && a.Ini == type),
                    });
                }
                if (isCarrier && cameIn.Count > 0)
                    ships.Add(ship);
            }
            lost.AddRange(DeckTally.Losses(tally));
            foreach (BattleUnit field in tally.Select(t => t.HostTag).Distinct().Where(t => !_carriers.ContainsKey(t)).Select(t => Fields()[t]))
                Plugin.Log.LogInfo($"Fields: {field.GroupName}'s parked aircraft: "
                                   + string.Join(", ", tally.Where(t => t.HostTag == field.Tag).Select(t => $"{t.Have} of {t.Came} {t.Type}")) + $" now, {lost.Count(l => l.CarrierTag == field.Tag)} lost.");
            // ((0.25) Her flights ready on her deck still waiting, set on them once all is read: a failure sets none.)
            var stillWaiting = new List<(ParkedReady Ready, int Count)>();
            foreach (ObjectBase ship in ships)
            {
                BattleUnit carrier = _carriers[ship._campaignTag];
                Core.Data.ShipSpec spec = catalog.Ship(carrier.UnitIni);
                FlightDeck deck = ship._obp._flightDeck;
                List<PendingLaunchTask> waiting = deck.FlightDeckTasks.Concat(deck._flightDeckTasksToAdd).OfType<PendingLaunchTask>().ToList();
                List<ObjectBase> out_ = objects._listOfAllAircraftObjects.Where(a => a != null && !a.IsDestroyed && string.IsNullOrEmpty(a._campaignTag) && a._homeBase == ship).ToList();
                // (0.25: the same for carriers) Her flights ready on her deck (BattleUnit.ParkedReady, written as ready-up tasks:
                // MissionWriter): as many of each as her launches still waiting hold of its type and loadout (a PendingLaunchTask keeps its
                // LaunchCount less those launched; one aborted gave its aircraft and load back to the deck: FlightDeck.abortLaunchTask),
                // counts, not identity, in their order. Those stay armed and held in the campaign; the others come back aboard
                // (Battles.SettleDecks).
                var pool = new Dictionary<(string Type, string Loadout), int>();
                foreach (PendingLaunchTask launch in waiting)
                    if (launch.VehicleType?._fileName is string type && launch.VehicleType._loadouts.ElementAtOrDefault(launch._loadoutIndex)?.Name is string name)
                        pool[(type, name)] = (pool.TryGetValue((type, name), out int n) ? n : 0) + Math.Max(0, launch.LaunchCount);
                foreach (ParkedReady ready in carrier.ParkedReady)
                {
                    int k = Math.Min(ready.Airframes.Count, pool.TryGetValue((ready.UnitIni, ready.LoadoutName), out int n) ? n : 0);
                    pool[(ready.UnitIni, ready.LoadoutName)] = Math.Max(0, n - k);
                    stillWaiting.Add((ready, k));
                }
                if (carrier.ParkedReady.Count > 0)
                    Plugin.Log.LogInfo($"Air wing of {carrier.Hull.Name}: of her flights ready on deck, "
                                       + string.Join(", ", carrier.ParkedReady.Select(r => $"{r.Pending?.Callsign} {stillWaiting.Last(w => w.Ready == r).Count} of {r.Airframes.Count} {r.UnitIni} ({r.Squadron}) still waiting")) + ".");
                Core.Data.DeckMagazine full = CarrierWings.Capacity(spec, carrier.Hull);
                if (full == null)
                    continue;
                var held = new WingDraw { Points = deck._currentAmmo };
                foreach (var store in deck._accountableAmmunition)
                    held.Stores[store.Key] = store.Value;
                // (Its aircraft still out bring back what they carry; its launches waiting give back what they were armed with.)
                foreach (ObjectBase aircraft in out_)
                    held.Add(CarrierWings.Cost(catalog, Count(aircraft)));
                foreach (PendingLaunchTask launch in waiting)
                {
                    Loadout loadout = launch.VehicleType?._loadouts.ElementAtOrDefault(launch._loadoutIndex);
                    if (loadout != null)
                        held.Add(loadout._ammoPoints * launch._launchCount, loadout._accountableAmmunition.ToDictionary(a => a.Key, a => a.Value * launch._launchCount));
                }
                // (The campaign aircraft aboard her as it ended (AboardOn): the game's deck took what they brought back as they landed
                // (LandedBack), which the campaign gives back itself as it lands them (Battles.ApplyLosses: AirOperations.LandAboard into her
                // magazine, BoardFromBattle to a guest's field, or kept by a flight flying home from her): out of what she holds here, else counted
                // twice.)
                foreach (var aboard in AboardOn)
                    if (aboard.Value == carrier.Tag && LandedBack.TryGetValue(aboard.Key, out Dictionary<string, int> back))
                    {
                        WingDraw brought = CarrierWings.Cost(catalog, back);
                        held.Add(-brought.Points, brought.Stores.ToDictionary(s => s.Key, s => -s.Value));
                    }
                // ((0.25) Her magazine came in with her flights' ready load on top, CarrierWings.ReadyLoad: what she gave is from both. The
                // campaign puts the load of those launched back in her magazine before it draws this, Battles.SettleDecks, and those still
                // waiting keep theirs, held here with their launches.)
                WingDraw readyLoad = CarrierWings.ReadyLoad(catalog, carrier.ParkedReady);
                var draw = new WingDraw { Points = Math.Max(0, CarrierWings.PointsOf(spec, carrier.Hull) + readyLoad.Points - held.Points) };
                foreach (string category in full.Stores.Keys)
                    draw.Stores[category] = Math.Max(0, CarrierWings.StoreOf(spec, carrier.Hull, category) + (readyLoad.Stores.TryGetValue(category, out int r) ? r : 0)
                                                        - (held.Stores.TryGetValue(category, out int n) ? n : 0));
                used[carrier.Tag] = draw;
                Plugin.Log.LogInfo($"Air wing of {carrier.Hull.Name}: {lost.Count(l => l.CarrierTag == carrier.Tag)} aircraft lost, its magazine gave {draw.Points:N0} points"
                                   + string.Concat(draw.Stores.Where(s => s.Value > 0).Select(s => $", {s.Value} {s.Key}")) + ".");
            }
            foreach (var (ready, count) in stillWaiting)
                ready.Waiting = count;
            return (lost, used);
        }

        // --- Land units ashore (0.22: each land unit spawned on land and checked to be on land
        // when the battle starts) -------------------------------------------------------------------------------------------
        // The campaign places a base's land units on solid land of its coarse heightmap (Battles.LandSpots); here, once the
        // battle's terrain is up (TerrainUtils.GetRealHeightInMetersAt: far below any sea floor until it is, NotLoaded, looked at again until
        // AshoreGiveUpSeconds; the clock starts once the mission's load is over, Watcher), each campaign land unit is checked against the game's own terrain: at or below AshoreMinMetres,
        // it is moved to the nearest point within AshoreSearchNm where the ground is higher (rings), as the game places one
        // (Utils.longLatToLocalV3, SetTeleportProtection), else taken out of the battle (ObjectBase.Disable; not a loss: Removed). A
        // unit whose ground isn't loaded yet is looked at again; after AshoreGiveUpSeconds left in place, unverified. The log says so, unit by unit, and
        // sums it up in a line. Never fails the battle (logged).
        private const float AshoreGiveUpSeconds = 60, AshoreMinMetres = 1;
        private const double AshoreSearchNm = 2;
        private static bool _ashoreChecked;
        private static float _ashoreSince = -1;
        // Campaign land units taken out of the battle (no land found): not counted as destroyed.
        private static readonly HashSet<string> Removed = new HashSet<string>();

        // Each unit's check, kept between looks (the game's terrain comes in by blocks, so one unit's ground
        // can be up while another's isn't, NotLoaded: that one is looked at again, never taken for water).
        private static readonly HashSet<string> AshoreDone = new HashSet<string>();
        private static int _ashoreMoved, _ashoreKept;
        // How the check ended, for the battle's readback line ("ok", "ok (2 moved ashore, 1 unverified)"; null: not over).
        private static string _ashoreState;

        // The game's height where its terrain isn't loaded: unityHeightToMeter(-10000), some -672,000 m
        // (TerrainUtils.GetHeightAt). A real sea floor never comes near it; -9999 m, the bound before, was within reach of the
        // trenches (Mariana, Philippine, Kuril, Izu-Bonin) once the game's depth scale is applied.
        private const float NotLoadedBelowM = -100000f;

        private static bool NotLoaded(float metres) => metres < NotLoadedBelowM;

        // "ok", or "ok (2 moved ashore, 1 unverified)": the counts that aren't nothing.
        private static string State(params (string What, int Count)[] counts)
        {
            List<string> parts = counts.Where(c => c.Count > 0).Select(c => $"{c.Count} {c.What}").ToList();
            return parts.Count == 0 ? "ok" : $"ok ({string.Join(", ", parts)})";
        }

        private static void ResetAshore()
        {
            _ashoreChecked = false;
            _ashoreSince = -1;
            Removed.Clear();
            AshoreDone.Clear();
            _ashoreMoved = _ashoreKept = 0;
            _ashoreState = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckAshore()
        {
            if (_ashoreChecked || Plan == null || !Plan.Units.Any(u => u.Kind == BattleUnitKind.Land))
                return;
            if (_ashoreSince < 0)
                _ashoreSince = Time.unscaledTime;
            try
            {
                // ((0.23: an atoll's field, Wake's, Midway's, Kwajalein's, is water on the heightmap) Not a field: the game
                // makes its ground, as for any fixed land unit (TerrainManager flattens the terrain under it to its height, at least
                // terrain.ini's MinHeightForLandUnits, 1 m, "to avoid underwater placements"), and it stands on its real runway.)
                List<LandUnit> land = Singleton<ObjectsManager>.Instance._listOfAllUnits.OfType<LandUnit>()
                    .Where(u => !u.IsDestroyed && !string.IsNullOrEmpty(u._campaignTag) && !IsField(u)).ToList();
                bool timedOut = Time.unscaledTime - _ashoreSince > AshoreGiveUpSeconds;
                if (!Globals._isTerrainEnabled || land.Count == 0)
                {
                    if (timedOut)
                    {
                        _ashoreChecked = true;
                        _ashoreState = "not checked (the terrain not up)";
                        Plugin.Log.LogWarning($"Land units: the battle's terrain wasn't up within {AshoreGiveUpSeconds:0} s; {land.Count} land units not checked.");
                    }
                    return;
                }
                foreach (LandUnit unit in land.Where(u => !AshoreDone.Contains(u._campaignTag)))
                {
                    GeoPosition at = unit._geoPosition;
                    float height = TerrainUtils.GetRealHeightInMetersAt(at);
                    // (Its ground not loaded yet: looked at again.)
                    if (NotLoaded(height))
                        continue;
                    AshoreDone.Add(unit._campaignTag);
                    if (height > AshoreMinMetres)
                    {
                        _ashoreKept++;
                        continue;
                    }
                    if (NearestAshore(at) is GeoPosition to)
                    {
                        // As the game sets a land unit on its ground (LandUnit: the terrain's height and its ground offset), then
                        // SetTeleportProtection (its physics synced, its position worked out again).
                        Vector3 position = Utils.longLatToLocalV3(to, Globals._currentCenterTile);
                        position.y = TerrainUtils.GetHeightAt(to) + unit._groundOffset;
                        unit.transform.position = position;
                        unit.SetTeleportProtection();
                        _ashoreMoved++;
                        double nm = GeoPoint.DistanceNm(new GeoPoint(at._latitude, at._longitude), new GeoPoint(to._latitude, to._longitude));
                        Plugin.Log.LogInfo($"Land units: {unit._campaignTag} ({unit._obp?._objectIniName}) moved ashore, {nm:0.0} nm.");
                    }
                    else
                    {
                        // (The game's own way to take a unit out: out of its lists and its task force, its sensors unlinked.)
                        Removed.Add(unit._campaignTag);
                        unit.Disable();
                        Plugin.Log.LogWarning($"Land units: {unit._campaignTag} ({unit._obp?._objectIniName}) removed: no land within {AshoreSearchNm:0} nm.");
                    }
                }
                int pending = land.Count(u => !AshoreDone.Contains(u._campaignTag));
                if (pending > 0 && !timedOut)
                    return;
                _ashoreChecked = true;
                foreach (LandUnit unit in land.Where(u => !AshoreDone.Contains(u._campaignTag)))
                    Plugin.Log.LogWarning($"Land units: {unit._campaignTag} ({unit._obp?._objectIniName}) left where placed, unverified: its ground wasn't loaded within {AshoreGiveUpSeconds:0} s.");
                int all = AshoreDone.Count + pending;
                _ashoreState = State(("moved ashore", _ashoreMoved), ("removed", Removed.Count), ("unverified", pending));
                Plugin.Log.LogInfo(_ashoreMoved + Removed.Count + pending == 0
                    ? $"Land units: {all} land units checked, all ashore."
                    : $"Land units: {all} land units, {_ashoreKept} ashore where placed, {_ashoreMoved} moved ashore, {Removed.Count} removed (no land), {pending} unverified.");
            }
            catch (Exception e)
            {
                _ashoreChecked = true;
                Failed(AshorePart, e);
            }
        }

        // The nearest point within AshoreSearchNm of `at` whose ground is above AshoreMinMetres (rings of 0.1 nm, 24 bearings);
        // (0.23: defences move off the runway) not on a field of the battle (BattleFields.OnField: the game raises
        // its ground too).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GeoPosition? NearestAshore(GeoPosition at)
        {
            var from = new GeoPoint(at._latitude, at._longitude);
            List<BattleUnit> fields = Fields().Values.ToList();
            for (double r = 0.1; r <= AshoreSearchNm + 1e-6; r += 0.1)
                for (int k = 0; k < 24; k++)
                {
                    GeoPoint p = GeoPoint.Offset(from, k * 15, r);
                    var candidate = new GeoPosition(p.Lat, p.Lon, 0);
                    if (!fields.Any(f => BattleFields.OnField(f, p)) && TerrainUtils.GetRealHeightInMetersAt(candidate) > AshoreMinMetres)
                        return candidate;
                }
            return null;
        }

        // --- Ships afloat (0.22: at the start of a port battle, the ships in port do not spawn on land) -----
        // The campaign starts every ship in open water of its coarse heightmap (Core: Orders.Egress, Battles.Afloat), and the game
        // places ships where the mission says, whatever is there (ObjectsManager.createShip). Here, as CheckAshore does for the land
        // units, once the battle's terrain is up each campaign ship and submarine is checked against the game's own terrain
        // (TerrainUtils.GetRealHeightInMetersAt, the sea floor): with less than AfloatMinDepthM of water under it (SubmarineMinDepthM
        // for a submarine: periscope depth and a keel), it is moved to the nearest point within AfloatSpots.SearchNm deep enough (rings
        // of 0.1 nm, 24 bearings; points not loaded yet passed over), its heading and depth kept (transform, then
        // SetTeleportProtection, as CheckAshore); none: astern of its group's leader if the leader is afloat (AfloatBesideNm
        // apart); else left where it is, logged. Leaders first. A ship whose terrain isn't loaded yet (NotLoaded) is looked at
        // again, up to AfloatGiveUpSeconds from the end of the mission's load (Watcher). AfloatMinDepthM 15: a carrier draws 11-12 m. Summed up in a line: "Ships: N checked, all afloat" or how many were moved. Never fails
        // the battle (logged). (0.23: neutrals started on islands) The neutral vessels and the spy ship too (NeutralShips).
        // (0.23.1: ships spawned on top of each other, port battles first: in a harbour every ship
        // short of water went to the same nearest deep point, the harbour's mouth) A point a ship is moved to is AfloatSpots.ApartNm
        // clear of every other ship checked, where it is or where it was moved to.
        private const float AfloatGiveUpSeconds = 60, AfloatMinDepthM = 15, SubmarineMinDepthM = 30;
        // (0.25) Where to is Core/Sim/AfloatSpots' (its distances): none clear within its SearchNm nor astern of the leader,
        // farther, to WideNm, still ApartNm clear; then TightNm clear (a packed harbour); else left where placed (the old last way out,
        // any deep point however close to another ship, put grounded neighbours on top of each other).
        private const double AfloatBesideNm = 0.4;
        private static bool _afloatChecked;
        private static float _afloatSince = -1;
        private static readonly HashSet<string> AfloatDone = new HashSet<string>();
        // Where the ships moved were put, by tag (their own position may read the old point until the game's next update).
        private static readonly Dictionary<string, GeoPosition> AfloatMovedTo = new Dictionary<string, GeoPosition>();
        private static int _afloatKept, _afloatMoved, _afloatBeside, _afloatLeft;
        private static string _afloatState;

        private static void ResetAfloat()
        {
            _afloatChecked = false;
            _afloatSince = -1;
            AfloatDone.Clear();
            AfloatMovedTo.Clear();
            _afloatKept = _afloatMoved = _afloatBeside = _afloatLeft = 0;
            _afloatState = null;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckAfloat()
        {
            if (_afloatChecked || Plan == null)
                return;
            Dictionary<string, BattleUnit> planned = Plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)
                .GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            // (0.23) The neutral vessels too.
            foreach (var neutral in NeutralShips)
                planned[neutral.Key] = neutral.Value;
            if (planned.Count == 0)
            {
                _afloatChecked = true;
                _afloatState = "none";
                return;
            }
            if (_afloatSince < 0)
                _afloatSince = Time.unscaledTime;
            try
            {
                // (Leaders first: one moved beside its leader needs it afloat.)
                List<ObjectBase> ships = Singleton<ObjectsManager>.Instance._listOfAllUnits
                    .Where(u => u != null && !u.IsDestroyed && !string.IsNullOrEmpty(u._campaignTag) && planned.ContainsKey(u._campaignTag))
                    .OrderBy(u => planned[u._campaignTag].ShipIndex).ToList();
                bool timedOut = Time.unscaledTime - _afloatSince > AfloatGiveUpSeconds;
                if (!Globals._isTerrainEnabled || ships.Count == 0)
                {
                    if (timedOut)
                    {
                        _afloatChecked = true;
                        _afloatState = "not checked (the terrain not up)";
                        Plugin.Log.LogWarning($"Ships: the battle's terrain wasn't up within {AfloatGiveUpSeconds:0} s; {ships.Count} ships not checked.");
                    }
                    return;
                }
                var besideLeader = new Dictionary<int, int>();
                foreach (ObjectBase ship in ships.Where(s => !AfloatDone.Contains(s._campaignTag)))
                {
                    GeoPosition at = ship._geoPosition;
                    float floor = TerrainUtils.GetRealHeightInMetersAt(at);
                    // (Its terrain not loaded yet: looked at again.)
                    if (NotLoaded(floor))
                        continue;
                    AfloatDone.Add(ship._campaignTag);
                    BattleUnit unit = planned[ship._campaignTag];
                    float need = unit.Kind == BattleUnitKind.Submarine ? SubmarineMinDepthM : AfloatMinDepthM;
                    if (floor < -need)
                    {
                        _afloatKept++;
                        continue;
                    }
                    string name = $"{ship._campaignTag} ({ship._obp?._objectIniName}, {unit.GroupName})";
                    // (0.25) Where to: Core/Sim/AfloatSpots, on the game's terrain, clear of the other ships where they
                    // are or were moved to this check (never on top of one); the leader's stern by the clearance it asks for.
                    GeoPosition Position(GeoPoint p) => new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), at._height);
                    double Apart(GeoPoint p)
                    {
                        GeoPosition there = Position(p);
                        double nearest = double.MaxValue;
                        foreach (ObjectBase other in ships)
                            if (other != ship)
                                nearest = Math.Min(nearest, NmBetween(AfloatMovedTo.TryGetValue(other._campaignTag, out GeoPosition moved) ? moved : other._geoPosition, there));
                        return nearest;
                    }
                    var (spot, way) = AfloatSpots.Find(new GeoPoint(at._latitude, at._longitude), unit.ShipIndex, p => Deep(Position(p), need), Apart,
                        clear => BesideLeader(ship, unit, need, ships, planned, besideLeader, q => clear(new GeoPoint(q._latitude, q._longitude))) is GeoPosition b
                            ? new GeoPoint(b._latitude, b._longitude) : (GeoPoint?)null);
                    if (spot is GeoPoint found)
                    {
                        GeoPosition to = Position(found);
                        AfloatMovedTo[ship._campaignTag] = to;
                        MoveShip(ship, to);
                        _afloatMoved++;
                        if (way == AfloatSpots.Way.Beside)
                            _afloatBeside++;
                        string movedBy = $"Ships: {name} moved {NmBetween(at, to):0.0} nm";
                        if (way == AfloatSpots.Way.Near)
                            Plugin.Log.LogInfo($"{movedBy} into deeper water (it had {-floor:0} m under it).");
                        else if (way == AfloatSpots.Way.Beside)
                            Plugin.Log.LogInfo($"{movedBy} astern of its group's leader (no water {need:0} m deep clear of the others within {AfloatSpots.SearchNm:0} nm).");
                        else if (way == AfloatSpots.Way.Far)
                            Plugin.Log.LogInfo($"{movedBy} into deeper water (none {need:0} m deep clear of the others within {AfloatSpots.SearchNm:0} nm, nor astern of its leader).");
                        else
                            Plugin.Log.LogWarning($"{movedBy} into deeper water, {AfloatSpots.TightNm:0.0} nm or more from the others (none {AfloatSpots.ApartNm:0.0} nm "
                                                  + $"clear of them within {AfloatSpots.WideNm:0} nm).");
                    }
                    else
                    {
                        _afloatLeft++;
                        Plugin.Log.LogWarning($"Ships: {name} left where placed: no water {need:0} m deep clear of the other ships within {AfloatSpots.WideNm:0} nm "
                                              + $"(it has {Math.Max(0, -floor):0} m).");
                    }
                }
                int pending = ships.Count(s => !AfloatDone.Contains(s._campaignTag));
                if (pending > 0 && !timedOut)
                    return;
                _afloatChecked = true;
                foreach (ObjectBase ship in ships.Where(s => !AfloatDone.Contains(s._campaignTag)))
                    Plugin.Log.LogWarning($"Ships: {ship._campaignTag} ({ship._obp?._objectIniName}) left where placed, unverified: its terrain wasn't loaded within {AfloatGiveUpSeconds:0} s.");
                int all = AfloatDone.Count + pending;
                _afloatState = State(("moved", _afloatMoved), ("left in shallows", _afloatLeft), ("unverified", pending));
                Plugin.Log.LogInfo(_afloatMoved + _afloatLeft + pending == 0
                    ? $"Ships: {all} checked, all afloat."
                    : $"Ships: {all} checked, {_afloatKept} afloat where placed, {_afloatMoved} moved into deeper water ({_afloatBeside} beside their leader), {_afloatLeft} left in shallows, {pending} unverified.");
            }
            catch (Exception e)
            {
                _afloatChecked = true;
                Failed(AfloatPart, e);
            }
        }

        private static double NmBetween(GeoPosition a, GeoPosition b) =>
            GeoPoint.DistanceNm(new GeoPoint(a._latitude, a._longitude), new GeoPoint(b._latitude, b._longitude));

        // Deep enough there: the game's sea floor loaded and below `need` metres.
        private static bool Deep(GeoPosition at, float need)
        {
            float floor = TerrainUtils.GetRealHeightInMetersAt(at);
            return !NotLoaded(floor) && floor < -need;
        }

        // A point astern of its group's leader (the plan's ship 0 of its group, in the battle and afloat), AfloatBesideNm on for each
        // ship put there before it (and farther while not `clear` of the other ships), deep enough; null when there is none.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GeoPosition? BesideLeader(ObjectBase ship, BattleUnit unit, float need, List<ObjectBase> ships, Dictionary<string, BattleUnit> planned,
                                                 Dictionary<int, int> besideLeader, Func<GeoPosition, bool> clear)
        {
            ObjectBase leader = ships.FirstOrDefault(s => s != ship && planned[s._campaignTag].GroupId == unit.GroupId && planned[s._campaignTag].ShipIndex == 0);
            if (leader == null)
                return null;
            // (Where the leader was moved to, if it was: its own position may still read the old point.)
            GeoPosition at = AfloatMovedTo.TryGetValue(leader._campaignTag, out GeoPosition moved) ? moved : leader._geoPosition;
            if (!Deep(at, need))
                return null;
            var from = new GeoPoint(at._latitude, at._longitude);
            double astern = TrueCourseOf(leader) + 180;
            int placed = besideLeader.TryGetValue(unit.GroupId, out int n) ? n : 0;
            for (int step = placed + 1; step <= placed + 4; step++)
                foreach (double off in new double[] { 0, 30, -30, 60, -60 })
                {
                    GeoPoint p = GeoPoint.Offset(from, astern + off, AfloatBesideNm * step);
                    var candidate = new GeoPosition(p.Lat, GeoPoint.Lon180(p.Lon), ship._geoPosition._height);
                    if (Deep(candidate, need) && clear(candidate))
                    {
                        besideLeader[unit.GroupId] = step;
                        return candidate;
                    }
                }
            return null;
        }

        // As the game teleports a unit: its position from the point, at the height (depth) it has, its heading kept; then
        // SetTeleportProtection (its physics synced, its position worked out again).
        private static void MoveShip(ObjectBase ship, GeoPosition to)
        {
            Vector3 position = Utils.longLatToLocalV3(to, Globals._currentCenterTile);
            position.y = ship.transform.position.y;
            ship.transform.position = position;
            ship.SetTeleportProtection();
        }

        // --- Damage carried over (0.17) ------------------------------------------------------------------
        // A ship that comes into the battle damaged (Hull.Damage) has every one of its systems at that much less integrity,
        // as the game's own saves restore damage (BaseSystem.CurrentIntegrity, then its damage type: SetCurrentDamageType),
        // once it is in (the same moment its rounds are counted). The game's overall damage is the integrity lost over
        // all systems (ObjectBase._overallDamage of _totalDamagePoints, its debrief's figure), so it reads back the same.
        // (A mission's own Damage key is read by the game but never applied.)
        // (0.25: hull and flooding damage carried) And its hull: every flooding compartment at the integrity and
        // with the water Core/Sim/CarriedDamage.Hull gives (capped lower than the systems, clear of the game's sinking rules), its
        // lowest integrity RepairHeadroom below, so the damage control can't build it back up in the battle (the game's own way
        // of keeping a campaign's hull damage: Compartments.SaveStateToFile with isCampaignStateSave, LoadStateFromFile), and no
        // leak (flooding rate 0). The flooding is that integrity's floor (FloodingCompartment.MinimumFlooding), so the damage
        // control has nothing to pump out either and goes to the systems. Not read back: the debrief's figure is the systems'
        // (Damages).
        private static readonly System.Reflection.MethodInfo SetDamageType = AccessTools.Method(typeof(BaseSystem), "SetCurrentDamageType");

        private const double MaxAppliedDamage = CarriedDamage.MaxSystemDamage;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyCarriedDamage(ObjectBase unit)
        {
            BattleUnit planned = Plan?.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
            // Never more than MaxAppliedDamage: past it the game may count the ship out before it fights (it still keeps
            // its full damage in the campaign: Damages).
            double carried = planned?.Hull?.Damage ?? 0, damage = CarriedDamage.Systems(carried);
            if (damage <= 0 || unit._obp?._systems == null)
                return;
            try
            {
                foreach (BaseSystem system in unit._obp._systems.Where(s => s != null && s._maxIntegrity > 0))
                {
                    system.CurrentIntegrity = (float)(system._maxIntegrity * (1 - damage));
                    SetDamageType?.Invoke(system, null);
                }
                string hull = ApplyHullDamage(unit, carried);
                Plugin.Log.LogInfo($"{planned.Hull.Name} comes into the battle {damage:P0} damaged{hull}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Damage of {planned.Hull.Name} not applied: {e.Message}");
            }
        }

        // (0.25) Its hull's share (above): what was applied, for the log ("" when nothing: whole, or no compartments).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ApplyHullDamage(ObjectBase unit, double carried)
        {
            Compartments compartments = unit is Vessel vessel ? vessel._compartments : unit is Submarine submarine ? submarine._compartments : null;
            if (compartments?._portCompartments == null || compartments._starboardCompartments == null || compartments._isSinking)
                return "";
            if (!(CarriedDamage.Hull(carried, unit is Submarine) is ValueTuple<double, double> state))
                return "";
            var (integrity, flooding) = state;
            foreach (FloodingCompartment compartment in compartments._portCompartments.Concat(compartments._starboardCompartments))
            {
                if (compartment == null)
                    continue;
                float max = compartment._maxIntegrity;
                compartment._currentIntegrity = (float)(max * integrity);
                compartment._lowestIntegrity = (float)(max * (integrity - CarriedDamage.RepairHeadroom));
                compartment._currentFlooding = (float)(compartment._maxFlooding * flooding / 100);
                compartment._biggestFlooding = Math.Max(compartment._biggestFlooding, compartment._currentFlooding);
                compartment._floodingRate = 0;
            }
            return $", its hull at {integrity:P0} integrity with {flooding / 100:P0} flooding";
        }

        // What each surviving tagged ship has taken in all (0-1), as the game's debrief counts it, as what it came in with plus what
        // it took here beyond what was applied (at most MaxAppliedDamage): never less than it came in with (the game
        // repairs some systems in a battle; a battle is no repair yard).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, double> Damages(BattlePlan plan)
        {
            var damages = new Dictionary<string, double>();
            var carried = plan.Units.Where(u => u.Hull != null).ToDictionary(u => u.Tag, u => u.Hull.Damage);
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || !carried.ContainsKey(unit._campaignTag))
                    continue;
                double now = unit._totalDamagePoints < 0.1f ? 0 : Math.Max(0, Math.Min(1, unit._overallDamage / unit._totalDamagePoints));
                double before = carried[unit._campaignTag], applied = before < 0.005 ? 0 : Math.Min(MaxAppliedDamage, before);
                damages[unit._campaignTag] = Math.Min(1, before + Math.Max(0, now - applied));
            }
            return damages;
        }

        // --- No enemy left (0.17) ---------------------------------------------------------------------
        // Once every enemy unit in the battle is sunk, shot down, landed or out of the fight (BattleExit.EnemyGone, looked
        // at from FirstCheckSeconds into it), with none of the enemy's weapons still in flight and none of its untagged
        // aircraft in flight (a carrier's air wing; not helicopters, UntaggedEnemyAircraft) within BattleExit.GoneNm of ours (EnemyStillAbout), the
        // game's own message box says so. End battle goes to the debrief as the pause menu's exit does
        // (MissionManager.ExitToMainMenu, then our debrief exit: nothing left to auto-resolve); Continue stays. Left
        // alone, it ends the battle EndAfterSeconds of game time later: time compression drops to x1 when it opens, so
        // that is two real minutes unless the player speeds time up again (paused, it waits). Under the game's menus it
        // is taken down and put back, its countdown kept. The enemy has to be back for BackSeconds of game time to take it
        // down (a patrol on the edge of the range doesn't make it flicker); after Continue the player isn't asked again
        // for AskAgainSeconds, and only once the enemy has come back and gone again. (0.23) An enemy
        // group holding off after the first half hour is gone too, by what WatchApproach has of it (one that may charge, until it
        // has: WatchCharges).
        private const float FirstCheckSeconds = 60, EndAfterSeconds = 120, BackSeconds = 20, AskAgainSeconds = 300, ReshownSeconds = 10;
        private static bool _lookFailed;
        private static readonly Type MessageBox = GameTypes.ByName("SeapowerUI.ViewModels.MessageBoxViewModel");
        private static object _endBox;
        private static float _endPromptAt = -1, _backSince = -1, _declinedAt = -1;
        private static bool _endDeclined, _cameBack, _ending, _endHidden, _promptUnavailable;
        // (0.22) The game's message box missing (its type, or a member it is set through:
        // GameFacts.Prompt): off for the session, told once. A prompt that failed to show (_promptUnavailable) is off for that
        // battle only: the next one asks again (it stayed off for the rest of the game's session, "battles no longer end").
        private static bool _promptMissing;

        private static void ResetEnd()
        {
            _endBox = null;
            _endPromptAt = _backSince = _declinedAt = -1;
            _endDeclined = _cameBack = _ending = _endHidden = _lookFailed = _promptUnavailable = false;
            ResetLeftToAllies();
            ClosestNm.Clear();
            LastFired.Clear();
            _enemyGroups = null;
            Charged.Clear();
            _chargers = null;
            // (0.23) And what our side saw (WatchSightings): a battle restarted from its debrief is watched again from its start.
            Sighted.Clear();
        }

        // --- Holding groups that stay off (0.23: only holding groups that haven't fired in 10 minutes
        // count as gone after 30 minutes) -----------------------------------------------------------------------------------------
        // Per enemy group (BattleUnit.GroupId), on the battle's clock: the closest any of its units came to ours (the least of
        // BattleExit.GroupRanges at each look) and when it last fired at us (hours into the battle: the last look with a weapon of
        // its in flight, by its launcher, WeaponBase._launchPlatform under GameFacts.HoldingOff, or for an aircraft that isn't a
        // campaign unit the deck it flew off, HomeTag). Both go into what the battle reads back (Approach): the no-enemy prompt,
        // the Exit's question and the exit (BattleExit.InTheFight).
        private static readonly Dictionary<int, double> ClosestNm = new Dictionary<int, double>(), LastFired = new Dictionary<int, double>();
        // The enemy's units' groups, by tag (from the plan, once a battle).
        private static Dictionary<string, int> _enemyGroups;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchApproach()
        {
            if (Plan == null || _startTime < 0)
                return;
            foreach (var range in BattleExit.GroupRanges(Plan, Positions()))
                if (!ClosestNm.TryGetValue(range.Key, out double least) || range.Value < least)
                    ClosestNm[range.Key] = range.Value;
            if (GameFacts.Has(GameFacts.HoldingOff))
                WatchFire();
        }

        // The enemy's weapons in flight, each to its launcher's group: shells, missiles, torpedoes, bombs, rockets and depth charges,
        // not decoys, sonobuoys or drop tanks. One fired by a unit since lost still counts for its group.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchFire()
        {
            // ((Allied battle AI, package 2) The ENEMY's units alone (EnemyUnit), on purpose: this is the fire the exit counts as the
            // enemy still fighting (BattleExit.InTheFight). An allied group's fire is none of it.)
            if (_enemyGroups == null)
                _enemyGroups = Plan.Units.Where(EnemyUnit).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().GroupId);
            double hours = BattleHours();
            bool homes = GameFacts.Has(GameFacts.Airborne);
            foreach (WeaponBase weapon in Singleton<ObjectsManager>.Instance._listOfAllWeapons)
            {
                if (weapon == null || weapon.IsDestroyed || weapon._ap == null || !Enemy(weapon._taskforce))
                    continue;
                if (!IsShot(weapon._ap._type))
                    continue;
                ObjectBase launcher = weapon._launchPlatform;
                if (launcher == null)
                    continue;
                string tag = !string.IsNullOrEmpty(launcher._campaignTag) ? launcher._campaignTag : homes ? HomeTag(launcher) : null;
                if (tag != null && _enemyGroups.TryGetValue(tag, out int group))
                    LastFired[group] = hours;
            }
        }

        // (0.23: blockade and hunt groups charge what they detect) The enemy's groups that have charged (BattleUnit.GroupId),
        // as each look finds their trigger fired (MissionWriter.WriteCharges, by its name: Trigger._completed, set as it fires and
        // kept; one fires only while its ship isn't destroyed, so a fired one sent it), by the campaign units it sent (Trigger.
        // _actionUnits: one since sunk too). Logged once a group.
        private static readonly HashSet<int> Charged = new HashSet<int>();
        // The enemy's units that may charge, by tag, to their group (from the plan, once a battle).
        private static Dictionary<string, int> _chargers;

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchCharges()
        {
            if (Plan == null || _startTime < 0 || !Singleton<MissionManager>.InstanceExists())
                return;
            // ((Allied battle AI, package 2) The ENEMY's units alone (EnemyUnit): the charge triggers are the classic battle's, written
            // for the enemy's groups and no others (an allied group that charges does so by its commander's order, never by a trigger).)
            if (_chargers == null)
                _chargers = Plan.Units.Where(u => EnemyUnit(u) && u.Charges).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().GroupId);
            if (_chargers.Count == 0)
                return;
            foreach (SeaPower.Trigger trigger in Singleton<MissionManager>.Instance._triggers)
            {
                if (trigger == null || !trigger._completed || trigger.Name == null || !trigger.Name.Contains(MissionWriter.Charging))
                    continue;
                foreach (ObjectBase unit in trigger._actionUnits)
                {
                    // (Not Unity's null: a unit sunk since keeps its tag.)
                    string tag = (object)unit == null ? null : unit._campaignTag;
                    if (tag != null && _chargers.TryGetValue(tag, out int group) && Charged.Add(group))
                        Plugin.Log.LogInfo($"Battle: {trigger.Name} ({trigger._section}): its side has found one of ours, {BattleHours() * 60:0} min in.");
                }
            }
        }

        // --- Re-routed as their trigger fires (0.23: ships are kept from running aground in the first place) -----------
        // The mission's ways for a merchant's scatter, a ship's withdrawal on its own way and a charge are planned from where the
        // battle starts (MissionWriter), and their trigger fires later, the unit elsewhere by then. Once one of ours has fired
        // (Patches/RerouteTriggerPatch, after Trigger.ActionTrigger has set the mission's waypoints; which, by its name:
        // MissionWriter.RerouteOf), each campaign unit it sent (Trigger._actionUnits) sails the way Core/Sim/BattleOrders.RerouteOf
        // gives it from where it is then, on the campaign's grid (SetWay). A charge goes for the nearest of our ships and submarines
        // the enemy's table holds a live track on (Tracked). No such way, or no target: the mission's own, logged; each re-route logged.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void TriggerFired(SeaPower.Trigger trigger)
        {
            if (!IsOurMission || Plan == null || trigger == null)
                return;
            TriggerReroute kind = MissionWriter.RerouteOf(trigger.Name);
            if (kind == TriggerReroute.None)
                return;
            // ((Package L2) A convoy's merchant scattering (its trigger: its formation disbanded, its own flee way): its
            // convoy is no longer the battle AI's to move (NoteScattered).)
            if (kind == TriggerReroute.Scatter)
                NoteScattered(trigger);
            if (!((CampaignSession.Sim as CampaignSim)?.Nav is NavGrid nav))
            {
                Plugin.Log.LogWarning($"Battle: {trigger.Name} not re-routed (no campaign grid); the mission's own way kept.");
                return;
            }
            // ((0.25) A blind group's withdrawal goes away from the nearest of ours its side then holds, as a charge goes at it.)
            Dictionary<string, GeoPoint> tracked = kind == TriggerReroute.Charge || kind == TriggerReroute.Withdraw ? Tracked() : null;
            foreach (ObjectBase unit in trigger._actionUnits)
            {
                if (unit == null || unit.IsDestroyed || (object)unit._userRoot == null || string.IsNullOrEmpty(unit._campaignTag)
                    || !(Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag) is BattleUnit planned))
                    continue;
                // ((0.25) Of a withdrawal's ships, only its leader's way is re-aimed: the others follow it.)
                if (kind == TriggerReroute.Withdraw && !BattleOrders.ReAims(planned))
                    continue;
                string what = $"{trigger.Name} ({trigger._section}), {unit._campaignTag} ({unit._obp?._objectIniName})";
                try
                {
                    GeoPoint now = GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude);
                    List<GeoPoint> way = BattleOrders.RerouteOf(nav, Plan, planned, kind, now, tracked);
                    if (way == null)
                    {
                        string why = (kind == TriggerReroute.Charge || kind == TriggerReroute.Withdraw) && BattleOrders.ChargeTarget(Plan, now, tracked) == null
                            ? "none of our ships or submarines on the enemy's table" : "no deep way from where it is";
                        Plugin.Log.LogWarning($"Battle: {what}: {why} ({now}); the mission's own way kept.");
                        continue;
                    }
                    // ((0.25, Battle AI package L1) With the battle AI on, planned on the battle's grid when that is quick, else its legs that
                    // cross shallows planned by the helm's watch at once: HelmTriggerWay. A classic battle's as before.)
                    way = HelmTriggerWay(unit, now, way);
                    SetWay(unit, way, kind == TriggerReroute.Charge ? BattleOrders.ChargeTelegraph : (int?)null);
                    // ((0.25, battle fixes item 1: the merchants turn away as a group) An AI convoy's ships turned together
                    // with their leader: TurnTogether, BattleSession.Convoys.)
                    if (kind == TriggerReroute.Withdraw && planned.TaskForce?.Convoy != null && Patches.ConvoyEscortPatch.Ours() && !HasFailed(ConvoyTurnPart))
                        try { TurnTogether(unit, way); } catch (Exception e) { Failed(ConvoyTurnPart, e); }
                    Plugin.Log.LogInfo($"Battle: {what} re-routed from where it is ({now}), {BattleHours() * 60:0} min in: {way.Count} points, "
                                       + $"{NavGrid.LengthNm(new[] { now }.Concat(way).ToList()):0} nm to {way[way.Count - 1]}.");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Battle: {what} not re-routed ({e.Message}).");
                }
            }
        }

        // Where the enemy's tables have each of our ships and submarines they hold a live track on (not dormant, as the charge's
        // UnitClassified counts them), by tag: where its side's picture has it (Vehicle.Position), where it is when that has none yet.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, GeoPoint> Tracked()
        {
            var ours = new HashSet<string>(Plan.Units.Where(u => u.SideId == Plan.Engagement.PlayerSideId && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                                               .Select(u => u.Tag));
            Taskforce[] tables = { Globals._enemyTaskforce };
            var tracked = new Dictionary<string, GeoPoint>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || !ours.Contains(unit._campaignTag) || tracked.ContainsKey(unit._campaignTag))
                    continue;
                foreach (Taskforce side in tables)
                {
                    Vehicle track = side == null ? null : unit.GetMapVehicle(side);
                    if (track == null || track.IsDormant.Value)
                        continue;
                    GeoPosition at = track.Position.Value;
                    tracked[unit._campaignTag] = at._latitude != 0 || at._longitude != 0 ? GameGeo.FromGame(at._latitude, at._longitude)
                        : GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude);
                    break;
                }
            }
            return tracked;
        }

        // Its waypoints dropped, then `way` set point by point as a trigger sets the mission's own (Trigger.ConstructWaypoints:
        // SetWaypointTask, the first with no formation wheel), each with `telegraph` when given (as "/SetTelegraph,N"). ((0.25, battle
        // fixes item 1) Only the first leg has no wheel, the others the game's as ever. The turn onto that first leg, for an AI convoy,
        // is made together instead (TurnTogether): the game's wheel, UnitFormation.PerformConsequetiveTurn, scrambles a reversal.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetWay(ObjectBase unit, List<GeoPoint> way, int? telegraph)
        {
            unit.RemoveWaypoints();
            for (int i = 0; i < way.Count; i++)
            {
                var point = new WaypointData { _geoposition = GameGeo.Position(way[i]), _allowFormationManeuver = i > 0 };
                // ((Submarines surfaced and did nothing) A boat's keeps its depth. Left at its default, the
                // height state is Number with the height 0 of GameGeo.Position, and the game's GoToWaypointTask then orders depth 0 on every move.)
                if (unit is Submarine)
                    point._heightState = WaypointData.WaypointHeightState.NoChange;
                if (telegraph is int set)
                    point._setTelegraph = set;
                unit.SetWaypointTask(point);
            }
        }

        // --- Keel watch (0.23: ships are kept from running aground in the first place) ------------------------------
        // Every KeelWatch.LookSeconds of the battle's clock, once the mission's load is over and its ships checked afloat, each campaign
        // surface ship the AI steers is looked at along its course on the game's seabed (KeelWater, Core/Sim/KeelWatch.Look): the enemy's, and
        // our convoy's merchants once their scatter's trigger has fired, while they sail its way (their last waypoint its end); never
        // one whose helm the player has taken (`_playerCommandOverride`), nor submarines (the game's own grounding avoidance turns
        // them, Submarine.UpdateGroundingAvoidance), nor a ship in VesselStates.ClearBafflesTurningBack (its own course, never let go
        // by us: entering it sets the state's, which drops a hold of ours). Water under 20 m ahead:
        // - a ship sailing by its own waypoints (its tasks all GoToWaypointTask; no course held, not on air operations,
        //   not following a formation's leader), looked at along the leg to its next one: its waypoints given again, the turn's way
        //   first (named KeelPoint, the first with no formation wheel, as SetWay), its next one moved when Look says so (ResumeKeel);
        // - any other (a carrier holding its course on air operations, VesselStates.PerformingAirOps; a ship keeping its station in a
        //   formation, MovingInFormation; one loitering or with no orders), looked at along the course it steers (CourseOf): a course
        //   of ours held, CourseCommand, which each of those states steers by before anything else (as the game turns its submarines
        //   off shallows), for each point of the turn's way in turn (HoldKeel); then let go, and it steers its own again (on air
        //   operations, its heading then).
        // A ship on a way of the watch, or holding its course, isn't looked at again till that is done; one with nowhere to turn for
        // not for KeelRestSeconds. Each turn logged ("Keel watch: <ship> turned from shallows ..."); a ship that fails is left out.
        // (0.23: a merchant sailed across Goto) The neutral vessels and the spy ship too (NeutralShips).
        private const string KeelPoint = "Keel watch";
        private const float KeelRestSeconds = 60, KeelHoldMinutes = 10;
        private const double KeelArriveNm = 0.5;
        private static float _keelNext = -1;
        private static bool _seabedTold;
        private static int _keelTurns;
        private static readonly Dictionary<string, KeelHold> KeelHolds = new Dictionary<string, KeelHold>();
        private static readonly Dictionary<string, float> KeelRest = new Dictionary<string, float>();
        // Ships told stranded (nowhere to turn for: once each), and our merchants whose scatter has gone.
        private static readonly HashSet<string> KeelStranded = new HashSet<string>(), Scattered = new HashSet<string>();

        // A course held for deep water: the points it steers for in turn, the one it is on, until when at most, and how far that one
        // was at the last look.
        private sealed class KeelHold
        {
            public SetCourse Course;
            public List<GeoPoint> Way;
            public int At;
            public float Until;
            public double LastNm = double.MaxValue;
        }

        private static void ResetKeels()
        {
            ResetCloseAboard();
            ResetSinkings();
            _keelNext = -1;
            _keelTurns = 0;
            _seabedTold = false;
            KeelHolds.Clear();
            KeelRest.Clear();
            KeelStranded.Clear();
            Scattered.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchKeels()
        {
            if (Plan == null || MissionTime < _keelNext)
                return;
            _keelNext = MissionTime + (float)KeelWatch.LookSeconds;
            if (!((CampaignSession.Sim as CampaignSim)?.Nav is NavGrid nav))
                return;
            // ((Item 15) In the same pass, every campaign ship of either side: one sinking with no hit logged, nothing
            // ordered (BattleSession.Sinkings.cs).)
            if (GameFacts.Has(GameFacts.Sinkings) && !HasFailed(SinkingPart))
                try { WatchSinkings(nav); } catch (Exception e) { Failed(SinkingPart, e); }
            string player = Plan.Engagement.PlayerSideId;
            // ((Allied battle AI, package 1) The allies' ships too: the game's AI steers them as it does the enemy's, with no look at the
            // water ahead. (Package 2) And the battle AI's helm first for them as for the enemy's (HelmTakesKeel, below): an allied group
            // is steered exactly as an enemy group is.)
            Dictionary<string, BattleUnit> watched = Plan.Units.Where(u => !Opposed && u.Kind == BattleUnitKind.Ship && (u.SideId != player || u.Allied || u.FleeWay?.Count > 0))
                .GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            // (0.23) The neutral vessels and the spy ship too (the AI's: SpyShips.Spawn).
            foreach (var neutral in NeutralShips.Where(n => n.Value.SideId != player))
                watched[neutral.Key] = neutral.Value;
            if (watched.Count == 0)
                return;
            if (watched.Values.Any(u => u.SideId == player && !u.Allied))
                NoteScattered();
            Func<GeoPoint, double> water = KeelWater(nav);
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || (object)unit._userRoot == null
                    || !watched.TryGetValue(unit._campaignTag, out BattleUnit planned))
                    continue;
                string part = $"keeping {unit._campaignTag} off shallows";
                if (!HasFailed(part))
                    try { Keel(nav, water, unit, planned, planned.SideId == player && !planned.Allied); } catch (Exception e) { Failed(part, e); }
            }
        }

        // (0.23: the keel watch looked on the campaign's heightmap, which has Kuroshima 37-60 m deep; fixed in full)
        // The water the keel watch looks at: the game's own terrain (WaterAt, as the torpedo evasion's), where it isn't loaded the game's
        // seabed round the battle (Core/Geo/Seabed, the window BattleOrders.Plot planned on), else the campaign's heightmap.
        private static Func<GeoPoint, double> KeelWater(NavGrid nav)
        {
            SeabedFiles files = (CampaignSession.Sim as CampaignSim)?.Battles.Seabed;
            Seabed seabed = files?.Around(Plan.Engagement.Point);
            if (seabed == null && files?.Failure != null && !_seabedTold)
            {
                _seabedTold = true;
                Plugin.Log.LogWarning($"The game's detailed seabed couldn't be read ({files.Failure}): the AI's ships on the campaign's heightmap alone.");
            }
            return p => WaterAt(p) ?? seabed?.DepthM(p) ?? nav.DepthM(p);
        }

        // Our merchants whose scatter has gone (MissionWriter.WriteScatter's trigger, by its name: `_completed` once fired, and kept).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void NoteScattered()
        {
            if (!Singleton<MissionManager>.InstanceExists())
                return;
            foreach (SeaPower.Trigger trigger in Singleton<MissionManager>.Instance._triggers)
            {
                if (trigger == null || !trigger._completed || trigger.Name == null || !trigger.Name.EndsWith(MissionWriter.Scattering, StringComparison.Ordinal))
                    continue;
                foreach (ObjectBase unit in trigger._actionUnits)
                    if ((object)unit != null && !string.IsNullOrEmpty(unit._campaignTag))
                        Scattered.Add(unit._campaignTag);
            }
        }

        // One ship's look (WatchKeels): `ours`, one of our merchants.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Keel(NavGrid nav, Func<GeoPoint, double> water, ObjectBase unit, BattleUnit planned, bool ours)
        {
            string tag = unit._campaignTag;
            GeoPoint at = GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude);
            if (KeelHolds.TryGetValue(tag, out KeelHold hold))
            {
                HoldKeel(unit, hold, at);
                return;
            }
            // (Nor one in its baffles-clearing turn, an ASW wingman's: that state's course is its own, read each frame with no check
            // for none, so a course of ours let go there would throw.)
            if (unit._playerCommandOverride || (KeelRest.TryGetValue(tag, out float rest) && MissionTime < rest) || unit.GetCurrentActiveWaypointName() == KeelPoint
                || unit.StateMachine?.CurrentState is global::VesselStates.ClearBafflesTurningBack)
                return;
            // (The tasks as objects: their base type, NodeCanvas' ActionTask, is in an assembly the mod doesn't reference. Which one
            // is selected doesn't matter: the game selects each waypoint as it is added, the last stays so.)
            var tasks = unit._userRoot.TaskViewModels;
            bool byWaypoints = tasks.Count > 0 && tasks.All(t => (object)t?.Task is GoToWaypointTask)
                               && !unit._performingAirOps && unit.CourseCommand.Value == null && !(unit.FollowingFormation && unit.IsFormationWingman);
            // (Ours only while it sails its scatter's way: not once the player has sent it elsewhere.)
            if (ours && !(byWaypoints && Scattered.Contains(tag) && SailsItsScatter(unit, planned)))
                return;
            KeelTurn turn;
            if (byWaypoints)
            {
                GeoPosition next = tasks[0].Task.WaypointPosition;
                turn = KeelWatch.Look(nav, water, at, 0, unit._velocityInKnots, GameGeo.FromGame(next._latitude, next._longitude));
            }
            else
                turn = KeelWatch.Look(nav, water, at, CourseOf(unit, at), unit._velocityInKnots);
            if (turn == null)
                return;
            // ((0.25, Battle AI package L1) With the battle AI on, the helm's first: a wingman of a computer leader has its formation drawn in,
            // a leader's way is planned again from where it is (BattleSession.Helm: HelmTakesKeel); the keel watch turns it only when the
            // shallows are within a mile or under it, or the helm can't.)
            // ((Allied battle AI, package 2) An ally's ship as the enemy's: `ours` is one of the player's own merchants alone.)
            if (!ours && HelmTakesKeel(unit, planned, at, turn, byWaypoints, water))
                return;
            string name = $"{planned.Hull?.Name ?? tag} ({tag}, {unit._obp?._objectIniName}, {planned.GroupName})";
            double ahead = GeoPoint.DistanceNm(at, turn.Shallow);
            if (!turn.Turned)
            {
                KeelRest[tag] = MissionTime + KeelRestSeconds;
                if (KeelStranded.Add(tag))
                    Plugin.Log.LogWarning($"Keel watch: {name} heading into shallows {ahead:0.0} nm ahead ({at}), no deep water near to turn for.");
                return;
            }
            _keelTurns++;
            KeelTurned.Add(tag);
            if (byWaypoints)
            {
                ResumeKeel(unit, turn);
                // ((0.25, battle fixes item 1) An AI convoy's leader turned off shallows by 30° or more turns its ships
                // together too, as on its withdrawal: TurnTogether, BattleSession.Convoys. ((Allied battle AI, package 2) An allied
                // convoy's too.)
                if (!ours && planned.TaskForce?.Convoy != null && turn.Way.Count > 0 && Patches.ConvoyEscortPatch.Ours() && !HasFailed(ConvoyTurnPart))
                    try { TurnTogether(unit, turn.Way); } catch (Exception e) { Failed(ConvoyTurnPart, e); }
                Plugin.Log.LogInfo($"Keel watch: {name} turned from shallows {ahead:0.0} nm ahead ({at}), {BattleHours() * 60:0} min in: back to its way on deep water, "
                                   + $"{turn.Way.Count} points{(turn.Next is GeoPoint moved ? $", its next waypoint moved off the shallows to {moved}" : "")}.");
                return;
            }
            var course = new TrueCourseHold((float)turn.Course);
            unit.CourseCommand.Value = course;
            KeelHolds[tag] = new KeelHold { Course = course, Way = turn.Way, Until = MissionTime + KeelHoldMinutes * 60 };
            string why = unit._performingAirOps ? " (on air operations)" : unit.FollowingFormation && unit.IsFormationWingman ? " (off its station)" : "";
            Plugin.Log.LogInfo($"Keel watch: {name} turned from shallows {ahead:0.0} nm ahead ({at}), {BattleHours() * 60:0} min in: course {turn.Course:000} held for deep water{why}, "
                               + $"{NavGrid.LengthNm(new[] { at }.Concat(turn.Way).ToList()):0.0} nm.");
        }

        // The course a ship steers: the one it holds (CourseCommand), else for where it is sent (CommandPosition: a waypoint, its
        // station), else its heading.
        private static double CourseOf(ObjectBase unit, GeoPoint at)
        {
            if (unit.CourseCommand.Value is ICourseCommand held)
                return TrueCourse(held.GetDemandedCourse(unit), unit._geoPosition);   // (Game 0.9: a course order is a yaw of the game's grid. BattleSession.Headings.)
            if (unit.CommandPosition is GeoPosition sent)
            {
                GeoPoint to = GameGeo.FromGame(sent._latitude, sent._longitude);
                if (GeoPoint.DistanceNm(at, to) >= 0.1)
                    return GeoPoint.BearingDeg(at, to);
            }
            return TrueCourseOf(unit);
        }

        // Its last waypoint the end of its scatter (FleeWay; re-routed from where it was as it went, for the same end): the player
        // hasn't sent it elsewhere.
        private static bool SailsItsScatter(ObjectBase unit, BattleUnit planned)
        {
            VisualActionTask last = unit.GetLastWaypoint();
            if ((object)last == null || !(planned.FleeWay?.Count > 0))
                return false;
            GeoPosition end = last.WaypointPosition;
            return GeoPoint.DistanceNm(GameGeo.FromGame(end._latitude, end._longitude), planned.FleeWay[planned.FleeWay.Count - 1]) < 1;
        }

        // Its waypoints given again (ExportWaypoints: each whole, with its speed and, the last, a loop's list), the turn's way first
        // (KeelPoint, the first with no formation wheel), its next one moved when the turn says so.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ResumeKeel(ObjectBase unit, KeelTurn turn)
        {
            List<WaypointData> kept = unit.ExportWaypoints();
            if (turn.Next is GeoPoint moved && kept.Count > 0)
            {
                GeoPosition to = GameGeo.Position(moved);
                to._height = kept[0]._geoposition._height;
                kept[0]._geoposition = to;
            }
            unit.RemoveWaypoints();
            for (int i = 0; i < turn.Way.Count; i++)
                unit.SetWaypointTask(new WaypointData { _geoposition = GameGeo.Position(turn.Way[i]), _allowFormationManeuver = i > 0, wpName = KeelPoint });
            unit.ImportWaypoints(kept);
        }

        // A course held for deep water (KeelHold): on for the next point once within KeelArriveNm of one, or past it (within twice
        // that, and farther than at the last look); let go after the last, at KeelHoldMinutes, or once the game has set a course of its
        // own (a state's, the AI's).
        private static void HoldKeel(ObjectBase unit, KeelHold hold, GeoPoint at)
        {
            if (!ReferenceEquals(unit.CourseCommand.Value, hold.Course))
            {
                KeelHolds.Remove(unit._campaignTag);
                return;
            }
            while (hold.At < hold.Way.Count)
            {
                double nm = GeoPoint.DistanceNm(at, hold.Way[hold.At]);
                if (nm >= KeelArriveNm && !(nm < 2 * KeelArriveNm && nm > hold.LastNm))
                {
                    hold.LastNm = nm;
                    break;
                }
                hold.At++;
                hold.LastNm = double.MaxValue;
            }
            if (hold.At >= hold.Way.Count || MissionTime > hold.Until)
            {
                unit.CourseCommand.Value = null;
                KeelHolds.Remove(unit._campaignTag);
                return;
            }
            hold.Course.Course.Value = (float)GeoPoint.BearingDeg(at, hold.Way[hold.At]);
        }

        // --- Torpedo evasion off shallows (0.23: ships are kept from running aground in the first place;
        // submarines too) -----------------------------------------------------------------------------------------------------------
        // The game's AI evades a torpedo with no look at the bottom (VesselStates and SubmarineStates.TorpedoEvasion: each physics step
        // the rudder over by the degrees it is off the course that puts the torpedo off, 25 at most; a submarine's own grounding
        // avoidance isn't called in that state). After the state's step (Patches/EvasionHelmPatch), in our battles: every
        // EvasionHelm.LookSeconds of the battle's clock a unit, the course it turns for is looked along on the game's own terrain
        // (WaterAt) (Core/Sim/EvasionHelm.Steer); turned, till the next look its rudder is set each step for the course steered, as the
        // state sets its own (EvasionHelm.Rudder), and its telegraph at Ahead Slow when no course is clear (given back as the state set
        // it once the evasion is over, EvasionOver). Logged once an evasion ("Evasion: <ship> ... steered clear of shallows"; one not
        // steered for EvasionQuietSeconds is a new one), counted for the readback ("evasions off shallows: N").
        private const float EvasionQuietSeconds = 60;
        private static readonly Dictionary<ObjectBase, EvasionLook> Evasions = new Dictionary<ObjectBase, EvasionLook>();
        private static int _evasionTurns;

        // A unit's last look: when the next is due, what it steers (null: the game's turn), the state's telegraph under our Ahead Slow,
        // when it was last steered.
        private sealed class EvasionLook
        {
            public float Next, Steered = float.MinValue;
            public EvasionSteer Steer;
            public int Telegraph;
        }

        private static void ResetEvasions()
        {
            Evasions.Clear();
            _evasionTurns = 0;
        }

        // A unit in the game's evasion state, after its step: `rudder` the state's.
        public static void Evading(ObjectBase unit, float rudder, bool submarine)
        {
            if (Plan == null || HasFailed(EvasionPart))
                return;
            try { Evade(unit, rudder, submarine); } catch (Exception e) { Failed(EvasionPart, e); }
        }

        // Its evasion over (the state's last step): its telegraph given back if we had it at Ahead Slow; forgotten.
        public static void EvasionOver(ObjectBase unit)
        {
            if (!Evasions.TryGetValue(unit, out EvasionLook look))
                return;
            Evasions.Remove(unit);
            if (look.Steer?.Telegraph != null && !HasFailed(EvasionPart))
                try { unit.setTelegraph(look.Telegraph); } catch (Exception e) { Failed(EvasionPart, e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Evade(ObjectBase unit, float rudder, bool submarine)
        {
            float now = MissionTime;
            double heading = TrueCourseOf(unit);
            if (!Evasions.TryGetValue(unit, out EvasionLook look) || now >= look.Next)
            {
                if (look == null)
                    Evasions[unit] = look = new EvasionLook();
                look.Next = now + (float)EvasionHelm.LookSeconds;
                var at = new GeoPoint(unit._geoPosition._latitude, unit._geoPosition._longitude);
                look.Steer = IsOurMission ? EvasionHelm.Steer(WaterAt, at, heading, rudder, submarine) : null;
                if (look.Steer is EvasionSteer turned)
                {
                    if (now - look.Steered > EvasionQuietSeconds)
                    {
                        _evasionTurns++;
                        BattleUnit planned = string.IsNullOrEmpty(unit._campaignTag) ? null : Plan.Units.FirstOrDefault(u => u.Tag == unit._campaignTag);
                        string name = $"{planned?.Hull?.Name ?? unit._campaignTag} ({unit._campaignTag}, {unit._obp?._objectIniName}, {planned?.GroupName ?? "not a campaign unit"})";
                        Plugin.Log.LogInfo($"Evasion: {name} evading a torpedo, its turn for {turned.Turn:000} meets shallows {GeoPoint.DistanceNm(at, turned.Shallow):0.0} nm ahead ({at}), "
                                           + $"{BattleHours() * 60:0} min in: steered clear of shallows, "
                                           + (turned.Telegraph == null ? $"course {turned.Course:000}." : $"no course clear: {turned.Course:000}, the farthest from them, at Ahead Slow."));
                    }
                    look.Steered = now;
                }
            }
            if (!(look.Steer is EvasionSteer steer))
                return;
            unit.setRudderAngle((float)EvasionHelm.Rudder(heading, steer.Course));
            if (steer.Telegraph is int slow)
            {
                // (The state sets its own each step, before this.)
                look.Telegraph = unit.getTelegraph();
                unit.setTelegraph(slow);
            }
        }

        // Metres of water at `p` on the game's own terrain (its sea floor, TerrainUtils.GetRealHeightInMetersAt; below 0 on land);
        // null where it isn't loaded (NotLoaded).
        private static double? WaterAt(GeoPoint p)
        {
            float floor = TerrainUtils.GetRealHeightInMetersAt(GameGeo.Position(p));
            return NotLoaded(floor) ? (double?)null : -floor;
        }

        // --- Dipping sonars left down (0.23: enemy Ka-27s hovering at 0.1 kts on "Maritime Patrol: Performing Creeping
        // Line Search") ---------------------------------------------------------------------------------------------------------------
        // A game bug (Core/Sim/DipWatch): AI.OnUpdate ends a dip by its timer but raises the sonar only off alert, and our battles keep the
        // AI on alert; the helicopter is then held to 0.1 kts (HelicopterFlightControlSystem) for good. Every DipWatch.LookSeconds of the
        // battle's clock, each helicopter of the AI's (not the player's), in flight and run here (HasControl), whose dip is over with its
        // dipping sonar down gets the game's own RetractTowedSonars. Logged once a helicopter ("Dip watch: ..."), counted for the
        // readback ("dips raised: N").
        private static float _dipNext = -1;
        private static int _dipsRaised;
        private static readonly HashSet<ObjectBase> DipsTold = new HashSet<ObjectBase>();

        private static void ResetDips()
        {
            _dipNext = -1;
            _dipsRaised = 0;
            DipsTold.Clear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchDips()
        {
            if (Plan == null || MissionTime < _dipNext)
                return;
            _dipNext = MissionTime + (float)DipWatch.LookSeconds;
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if (!(unit is Helicopter helo) || helo.IsDestroyed || !helo._isInFlight || !helo.HasControl || helo._taskforce == null || helo.IsPlayerObject
                    || helo._ai == null || helo._obp?._towedSonarSystems == null)
                    continue;
                // (The game's own test in RetractTowedSonars: so each raise turns a sonar off, and one already off isn't counted again.)
                IEnumerable<HeloSonar> sonars = helo._obp._towedSonarSystems.Where(s => s != null).Select(s => new HeloSonar
                {
                    Dipping = s._isDippingSonar, SetOn = s._wasSetOn, On = s.IsOn.Value, Inoperable = s.Inoperable.Value,
                    ClipOn = s._parentTowedSystem != null && s._parentTowedSystem._isClipOnArray,
                });
                if (!DipWatch.LeftDown(helo._ai._turnOffTowedSonarsTime, sonars))
                    continue;
                helo.RetractTowedSonars();
                _dipsRaised++;
                if (DipsTold.Add(helo))
                    Plugin.Log.LogInfo($"Dip watch: {helo._obp._objectIniName} (unit {helo.UniqueID}{(string.IsNullOrEmpty(helo._campaignTag) ? "" : ", " + helo._campaignTag)}) "
                                       + $"hovering with its dipping sonar down after its dip, {BattleHours() * 60:0} min in (the game raises it only off alert): raised.");
            }
        }

        // What the watch has of the enemy's groups (Readback.ClosestNm, LastFiredHours, Charged): none when it failed (no group holds
        // off then, and every aircraft's start is capped, as before 0.23), no fire without its game member (GameFacts.HoldingOff), and
        // no charges without theirs (GameFacts.Charges: each group that may charge then as if it had).
        private static (Dictionary<int, double> Closest, Dictionary<int, double> Fired, HashSet<int> Charged) Approach() =>
            (HasFailed(ApproachPart) ? null : ClosestNm, HasFailed(ApproachPart) || !GameFacts.Has(GameFacts.HoldingOff) ? null : LastFired,
             HasFailed(ChargePart) || !GameFacts.Has(GameFacts.Charges) ? null : Charged);

        // The enemy's groups holding off, for the log: ", holding off (out of the fight): East Sea", or nothing.
        private static string HoldingOffLog(BattlePlan plan, BattleExit.Readback readback)
        {
            List<string> names = BattleExit.HoldingOff(plan, readback);
            return names.Count == 0 ? "" : $", holding off (out of the fight): {string.Join(", ", names)}";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CheckEnemyGone()
        {
            if (Plan == null || _ending || _promptUnavailable || _promptMissing || _startTime < 0 || MissionTime - _startTime < FirstCheckSeconds)
                return;
            if (MessageBox == null || !GameFacts.Has(GameFacts.Prompt))
            {
                _promptMissing = true;
                Plugin.Log.LogWarning("No-enemy prompt unavailable (the game's message box not found): battles end from the pause menu only.");
                return;
            }
            bool gone;
            BattleExit.Readback read;
            try
            {
                var alive = new HashSet<string>(Tags(aliveOnly: true));
                // ((0.25, battle fixes item 2; the 0.23 rule kept: enemy strikers that go home stop holding the
                // exit) Not the aircraft going home, either side's: they stay on the map until they reach their way home, BattleFuel.Leaves.)
                Dictionary<string, GeoPoint> positions = BattleFuel.NotGoingHome(Positions(), GoingHome);
                // (0.23: with the battle's hours, and how near each enemy group came and when it last fired.)
                var (closest, fired, charged) = Approach();
                read = new BattleExit.Readback
                {
                    Hours = BattleHours(), Alive = positions, Destroyed = new HashSet<string>(Seen.Where(t => !alive.Contains(t) && !Removed.Contains(t))),
                    ClosestNm = closest, LastFiredHours = fired, Charged = charged, SentAtUs = SentAtUs(), SentHome = SentHome(), TurnedBack = TurnedBack(),
                    OurWing = OurWingAloft(), OurWeaponsAway = OurWeaponsInFlight(),
                };
                // (The batteries' rounds fired, for Dry.)
                if (BatteriesFired() is Dictionary<string, Dictionary<string, int>> batteries)
                    read.Fired = batteries;
                gone = BattleExit.EnemyGone(Plan, read) && !EnemyStillAbout(positions, read.OurWing);
            }
            catch (Exception e)
            {
                // (Once a battle: it would repeat every half second.)
                if (!_lookFailed)
                    Plugin.Log.LogWarning($"Enemy left in the battle not looked at: {e}");
                _lookFailed = true;
                return;
            }
            float now = MissionTime;
            // Under the game's menus (the pause menu, a debrief) the box is taken down, whatever the enemy does, and put
            // back after.
            bool menu = Singleton<InputHandler>.InstanceExists() && Singleton<InputHandler>.Instance.menuOpen;
            if (menu && _endBox != null)
            {
                CloseEndPrompt();
                _endHidden = true;
            }
            if (!gone)
            {
                // Back for good (BackSeconds): the prompt goes, and a Continue no longer holds. Until then its countdown
                // goes on showing, and it doesn't run out while the enemy is about.
                if (_backSince < 0)
                    _backSince = now;
                if (now - _backSince >= BackSeconds)
                {
                    if (_endPromptAt >= 0)
                        Plugin.Log.LogInfo("No enemy left in the battle: the enemy is back, the question withdrawn.");
                    CloseEndPrompt();
                    _endPromptAt = -1;
                    _endHidden = false;
                    _cameBack = _endDeclined;
                }
                else if (_endBox != null)
                {
                    SetEndMessage(Math.Max(EndAfterSeconds - (now - _endPromptAt), 1));
                }
                return;
            }
            _backSince = -1;
            // After Continue: not until the enemy has been back and gone again, and not within AskAgainSeconds.
            if (_endDeclined)
            {
                if (!_cameBack || now - _declinedAt < AskAgainSeconds)
                    return;
                _endDeclined = _cameBack = false;
            }
            if (_endPromptAt < 0)
            {
                if (!menu)
                    OpenEndPrompt(read);
                return;
            }
            if (menu)
                return;
            float left = EndAfterSeconds - (now - _endPromptAt);
            // Put back after a menu, with a few seconds on screen at least before it runs out.
            if (_endHidden)
            {
                _endHidden = false;
                if (left < ReshownSeconds)
                {
                    _endPromptAt = now - EndAfterSeconds + ReshownSeconds;
                    left = ReshownSeconds;
                }
                ShowEndPrompt();
            }
            // (The player may want to end it only by choice: Session.ModOptions.AutoEndBattle, 0.21.)
            if (left <= 0 && Session.ModOptions.Current.AutoEndBattle)
            {
                Plugin.Log.LogInfo("No enemy left in the battle: ended by itself.");
                CloseEndPrompt();
                EndBattle();
                return;
            }
            if (_endBox != null)
                SetEndMessage(left);
        }

        // Enemy weapons still in flight (anywhere: a salvo fired by a ship since sunk), or enemy aircraft that aren't
        // campaign units (a carrier's air wing in flight; not helicopters) within GoneNm of one of ours (BattleExit.AircraftAbout).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool EnemyStillAbout(Dictionary<string, GeoPoint> positions, IReadOnlyList<GeoPoint> ourWing)
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            if (objects._listOfAllWeapons.Any(w => w != null && !w.IsDestroyed && Enemy(w._taskforce)))
                return true;
            return BattleExit.AircraftAbout(Plan, positions, UntaggedEnemyAircraft().Select(a => a.Position).ToList(), ourWing);
        }

        private static bool Enemy(Taskforce taskforce) => taskforce != null && taskforce == Globals._enemyTaskforce;

        // Whether the game's weapon is something fired at someone: shells, missiles, torpedoes, bombs, rockets and depth charges, not decoys, sonobuoys or drop tanks.
        private static bool IsShot(Ammunition.Type type) =>
            type != Ammunition.Type.Noisemaker && type != Ammunition.Type.Chaff && type != Ammunition.Type.Sonobuoy && type != Ammunition.Type.Fueltank
            && type != Ammunition.Type.MOSS && type != Ammunition.Type.Paratrooper && type != Ammunition.Type.None && type != Ammunition.Type.Unknown;

        // (Our weapons in flight too) What the no-enemy question waits for, as it waits for the enemy's.
        // ((Allied battle AI, package 1) The allies' too, and their wing aloft below: Ours, BattleSession.Sides.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool OurWeaponsInFlight() =>
            Singleton<ObjectsManager>.Instance._listOfAllWeapons.Any(w => w != null && !w.IsDestroyed && w._ap != null && Ours(w._taskforce) && IsShot(w._ap._type));

        // (Our carrier's own wing too; aircraft going home were not picked) Where our aircraft that aren't campaign units are:
        // in flight, not helicopters (BattleExit.AircraftCounts, as the enemy's), none going home or leaving (GoingOut), nor a wingman following a leader who is.
        // Read at the prompt's look only, never kept: an aircraft that has landed holds nothing.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<GeoPoint> OurWingAloft()
        {
            var found = new List<GeoPoint>();
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
                if (aircraft != null && !aircraft.IsDestroyed && string.IsNullOrEmpty(aircraft._campaignTag) && Ours(aircraft._taskforce)
                    && BattleExit.AircraftCounts(InFlight(aircraft), aircraft is Helicopter) && !GoingOut(aircraft) && !LeaderGoingOut(aircraft))
                    found.Add(PointOf(aircraft));
            return found;
        }

        private static bool LeaderGoingOut(ObjectBase aircraft)
        {
            ObjectBase leader = aircraft.Formation?.LeaderStation?.UnitObject;
            return leader != null && leader != aircraft && leader.IsAirUnit && GoingOut(leader);
        }

        // Where the enemy's aircraft that aren't campaign units are (a carrier's air wing): the no-enemy prompt waits for them,
        // and (0.22) leaving with one within BattleExit.ReachNm of ours is leaving with the enemy in reach. (0.22.1:
        // helicopters don't count as a unit for the check, only aircraft, ships and subs) Not helicopters: a sunk
        // Udaloy's Ka-27 over the sub that sank it held the exit, and the rest was auto-resolved against its group 150 nm off
        // (TheChairman). No campaign aircraft is a helicopter, so this leaves out every one; what one has already fired still
        // counts (InFlight). (0.23: since 0.22.1 a Kiev flies its Yak-38s, and those parked or arming on its deck
        // counted too; only those flying count, the reach kept at 110 nm) Only those in flight (BattleExit.AircraftCounts). (0.23,
        // B2b: they fight as themselves when the battle is left) Each with its type, its carrier (its home base's
        // campaign tag: HomeTag, GameFacts.Airborne; none read, it fights with no wing to keep its losses) and, with `loads`,
        // what it carries (Load).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<BattleExit.Airborne> UntaggedEnemyAircraft(bool loads = false)
        {
            var found = new List<BattleExit.Airborne>();
            bool homes = GameFacts.Has(GameFacts.Airborne);
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if (aircraft == null || aircraft.IsDestroyed || !string.IsNullOrEmpty(aircraft._campaignTag) || !Enemy(aircraft._taskforce)
                    || !BattleExit.AircraftCounts(InFlight(aircraft), aircraft is Helicopter))
                    continue;
                found.Add(new BattleExit.Airborne
                {
                    Position = new GeoPoint(aircraft._geoPosition._latitude, aircraft._geoPosition._longitude),
                    UnitIni = aircraft._obp?._objectIniName,
                    CarrierTag = homes ? HomeTag(aircraft) : null,
                    Weapons = loads ? Load(aircraft) : null,
                });
            }
            return found;
        }

        // (0.23: the carrier groups seemed to launch only helicopters; logged at the exit by type, carrier and airborne
        // or on deck) Every aircraft of the enemy's that isn't a campaign unit, helicopters and those on a deck too (the game makes
        // one at its elevator, HandlePendingLaunchTask, where it waits for a free launch point, LaunchTask): its carrier's
        // name (CarrierName; none read without GameFacts.Airborne), its type and whether it is in flight (InFlight: every one
        // without GameFacts.Flying). Logged by BattleExit.AircraftByCarrier.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<(string Carrier, string UnitIni, bool Airborne)> EnemyAircraftByCarrier(BattlePlan plan)
        {
            var found = new List<(string, string, bool)>();
            bool homes = GameFacts.Has(GameFacts.Airborne);
            foreach (ObjectBase aircraft in Singleton<ObjectsManager>.Instance._listOfAllAircraftObjects)
            {
                if (aircraft == null || aircraft.IsDestroyed || !string.IsNullOrEmpty(aircraft._campaignTag) || !Enemy(aircraft._taskforce))
                    continue;
                found.Add((homes ? CarrierName(plan, aircraft) : "carrier not read", aircraft._obp?._objectIniName, InFlight(aircraft)));
            }
            return found;
        }

        // An aircraft's home base by name: the campaign unit's (its hull's short name, else its type), else the game's unit type.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string CarrierName(BattlePlan plan, ObjectBase aircraft)
        {
            ObjectBase home = aircraft._homeBase;
            if (home == null)
                return "no home base";
            BattleUnit unit = string.IsNullOrEmpty(home._campaignTag) ? null : plan.Units.FirstOrDefault(u => u.Tag == home._campaignTag);
            // ((0.23) A field by its base's name.)
            return !string.IsNullOrEmpty(unit?.Hull?.Name) ? Hull.ShortName(unit.Hull.Name) : unit?.Kind == BattleUnitKind.Field ? unit.GroupName
                : unit?.UnitIni ?? home._obp?._objectIniName ?? "?";
        }

        // An aircraft's home base's campaign tag (ObjectBase._homeBase: a carrier's aircraft, its carrier), or null.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string HomeTag(ObjectBase aircraft)
        {
            string tag = aircraft._homeBase?._campaignTag;
            // ((0.23) Not a field: one of a carrier sunk, gone to a field, fights with no wing.)
            return string.IsNullOrEmpty(tag) || Fields().ContainsKey(tag) ? null : tag;
        }

        // What an aircraft carries now, by ammunition (Count, as its carrier's magazine counts it back: Wings); null when it can't
        // be read (it then flies as its carrier's wing would be armed, BattleExit.Airborne).
        private static Dictionary<string, int> Load(ObjectBase aircraft)
        {
            try
            {
                return Count(aircraft).Where(w => w.Value > 0).ToDictionary(w => w.Key, w => w.Value);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Whether an aircraft is in flight (Aircraft._isInFlight: false parked or arming on a deck, or landed). With that member
        // gone in a game update (GameFacts.Flying), every one counts, as before 0.23.
        private static bool InFlight(ObjectBase aircraft) => !GameFacts.Has(GameFacts.Flying) || Flying(aircraft);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Flying(ObjectBase aircraft) => !(aircraft is Aircraft plane) || plane._isInFlight;

        // --- Leaving the battle (0.22.1: disengagement without auto-resolve) -------------------------------------
        // Players couldn't tell when leaving was free: a sub that ran 100 nm from the Kiev's group was auto-resolved, and sunk,
        // as it left. The rule is BattleExit.Verdict, the exit's own (free with no enemy within 40 nm once the first 30 minutes
        // are over, within 110 nm before since 0.23, or at once with the enemy gone). The debrief's Exit asks with it, worked out
        // as the player leaves (LeaveConfirmation, Patches/BattleDebriefConfirmPatch). (0.22.1 told each change in the battle's
        // alerts and event log as well; that was too much: the player is told when he
        // wants to leave.) An enemy is named, with its range, only if the player's side holds it identified; anything else only
        // as "within 40 nm" (110 nm in the first half hour); our unit held there always (0.23, Core/Sim/ExitQuestion).

        // What the battle reads back for leaving now, from where everything is (the units taken out of the battle, Removed, neither
        // lost nor in it: as the exit reads them; 0.23, B2c: the `hidden` ones too; how near each enemy group came and when
        // it last fired, Approach).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static BattleExit.Readback ReadNow(ICollection<string> hidden, Dictionary<string, BattleExit.Sighting> sightings)
        {
            var alive = new HashSet<string>(Tags(aliveOnly: true).Where(t => !NotCampaign(t)));
            var destroyed = new HashSet<string>(Seen.Where(t => !alive.Contains(t) && !Removed.Contains(t)));
            var (closest, fired, charged) = Approach();
            var read = new BattleExit.Readback
            {
                Hours = BattleHours(), Alive = Positions(), Destroyed = destroyed, EnemyAircraft = UntaggedEnemyAircraft(), OutOfBattle = BattleFuel.OutOfBattle(Removed, GoingHome),
                GoingHome = new HashSet<string>(GoingHome),
                Hidden = hidden, ClosestNm = closest, LastFiredHours = fired, Charged = charged, SentAtUs = SentAtUs(), SentHome = SentHome(), TurnedBack = TurnedBack(),
                // (Who the enemy tracks and what our side knows of its ships' reach, from the same contacts read.)
                TrackedByEnemy = BattleExit.TrackedByEnemy(Plan, CampaignSession.Sim?.Catalog, sightings),
                KnownReach = BattleExit.KnownReach(Plan, CampaignSession.Sim?.Catalog, sightings),
            };
            // (The batteries' rounds fired, for Dry.)
            if (BatteriesFired() is Dictionary<string, Dictionary<string, int>> batteries)
                read.Fired = batteries;
            return read;
        }

        private static string StateOf(BattleExit.LeaveVerdict verdict) => verdict.Free ? "free" : verdict.InReach ? "held" : "early";

        // What the debrief's Exit asks (Patches/BattleDebriefConfirmPatch), from the verdict now, in lines that fit its box
        // (Core/Sim/ExitQuestion: our unit held there always named, 0.23); null when it can't be worked out (the game's own
        // question then). `canGoBack`: the debrief's Back is there (not when the game ended the mission itself). An enemy unit's
        // contact is the game's own, as its UnitClassified trigger reads it (none when its members are missing: GameFacts.Contacts).
        // (0.23, B2c) Both from the one contacts read (Sightings), which also hides the submarines nobody holds.
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string LeaveConfirmation(bool canGoBack)
        {
            if (!Active || Plan == null || _startTime < 0)
                return null;
            // (Package G) A Battle AI test: nothing of it reaches the campaign, whatever is left in it.
            if (AiTestBattles.Owns(Plan))
                return "Leave the Battle AI test? Nothing of it is brought into the campaign; its report opens on the campaign map.";
            Dictionary<string, BattleExit.Sighting> sightings = SightingsNow();
            HashSet<string> hidden = BattleExit.Hidden(Plan, CampaignSession.Sim?.Catalog, sightings);
            BattleExit.Readback read = ReadNow(hidden, sightings);
            BattleExit.LeaveVerdict verdict = BattleExit.Verdict(Plan, read);
            // (0.23, B2a: and what would fight on, for the in-game check against the result; B2c: and what is hidden; and the
            // groups holding off.)
            Plugin.Log.LogInfo($"Leaving the battle, asked: {StateOf(verdict)}{(verdict.Nm is double nm ? $", nearest enemy {nm:0} nm" : "")}"
                               + (verdict.Free ? "" : $", {verdict.OursFighting} of ours in {verdict.Groups.Count} group(s) would fight on"
                                                      + $"{(verdict.AircraftFighting > 0 ? $", with {verdict.AircraftFighting} enemy aircraft not campaign units" : "")}")
                               + $", hidden: {(hidden == null ? "not read" : $"{hidden.Count}")}" + HoldingOffLog(Plan, read)
                               + (verdict.SlippingAway.Count > 0 ? $", {verdict.SlippingAway.Count} of ours slipping away undetected." : "."));
            // ((1.0.1 package 5, item 16: a warning) The enemy's weapons in flight at ours, as the leave will play them out.)
            List<(string Ammo, string TargetTag)> flying = null;
            if (GameFacts.Has(GameFacts.InFlight))
                try { flying = InFlight(); } catch (Exception e) { Plugin.Log.LogWarning($"Leaving the battle, asked: weapons in flight not read: {e.Message}"); }
            if (Opposed && !verdict.Free)
                return "This opposed battle is still contested. Return to the fight or exit to the menu and reload the pre-battle checkpoint. No automatic result will be applied.";
            return ExitQuestion.Text(Plan, verdict, CampaignSession.Sim?.Catalog, tag => ContactOf(sightings, tag), canGoBack, flying);
        }

        // The player's side's contact on an enemy unit, from the contacts read: identified (true), held unidentified (false), none
        // or not read (null).
        private static bool? ContactOf(Dictionary<string, BattleExit.Sighting> sightings, string tag) =>
            sightings != null && tag != null && sightings.TryGetValue(tag, out BattleExit.Sighting seen) && seen.Held ? seen.Identified : (bool?)null;

        // (0.23, B2a) The enemy units the player's side holds a contact on, stale or not, by tag: leaving tells only
        // their distances (BattleExit.Readback.Contacts); none read, none.
        private static HashSet<string> Contacts(BattlePlan plan, Dictionary<string, BattleExit.Sighting> sightings) =>
            sightings == null ? null
                : new HashSet<string>(plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && ContactOf(sightings, u.Tag) != null).Select(u => u.Tag));

        // The contacts read as the Exit asks: null when its game members are missing (GameFacts.Contacts) or it fails (logged).
        private static Dictionary<string, BattleExit.Sighting> SightingsNow()
        {
            if (!GameFacts.Has(GameFacts.Contacts))
                return null;
            try
            {
                return Sightings(Plan);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The battle's contacts not read: {e.Message}");
                return null;
            }
        }

        // --- What each side's plotting table holds (0.23, B2c) ----------------------------------------------------
        // One read of the battle's contacts, both sides': for each campaign unit in it, whether the other side's plotting table
        // holds a track on it (ours on the enemy's, Globals._enemyTaskforce (game 0.9: its _secondEnemyTaskforce, never set, is gone); the enemy's on the player's,
        // GetMapVehicle), gone stale or not (Vehicle.IsDormant: the game's own "Track stale", which its AI no longer goes for nor its
        // UnitDetected condition counts), identified, and whether a weapon in flight goes for it (its intended target, else the one
        // its seeker holds, as InFlight reads it). Leaving reads it (BattleExit.Hidden: a
        // submarine the other side holds no contact on, with no weapon aimed at it, sits out, both sides; the Exit's contact on an
        // enemy; Readback.Contacts), and (0.23) the sightings watcher (WatchSightings) at each look. A unit not found, or
        // destroyed, has none.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, BattleExit.Sighting> Sightings(BattlePlan plan)
        {
            ObjectsManager objects = Singleton<ObjectsManager>.Instance;
            var targeted = new HashSet<string>();
            foreach (WeaponBase weapon in objects._listOfAllWeapons)
            {
                // (One that can't be read goes for nothing, as in InFlight; a unit whose tracks can't be read has no sighting, so is
                // never hidden.)
                try
                {
                    if (weapon == null || weapon.IsDestroyed)
                        continue;
                    ObjectBase target = weapon.CurrentIntendedTargetObject ?? weapon.CurrentTarget;
                    if (target != null && !target.IsDestroyed && !string.IsNullOrEmpty(target._campaignTag))
                        targeted.Add(target._campaignTag);
                }
                catch (Exception)
                {
                }
            }
            var units = new Dictionary<string, ObjectBase>();
            foreach (ObjectBase unit in objects._listOfAllUnits.Concat(objects._listOfAllAircraftObjects))
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && !units.ContainsKey(unit._campaignTag))
                    units[unit._campaignTag] = unit;
            // ((Allied battle AI, package 1) Our side's contact on an enemy unit: on the player's table or the allies' (OurTables: shared,
            // but an ally's own track reaches his a moment later). An allied unit of ours is read on the enemy's table, as the player's.)
            Taskforce[] enemyTables = { Globals._enemyTaskforce }, playerTable = OurTables();
            var read = new Dictionary<string, BattleExit.Sighting>();
            foreach (BattleUnit unit in plan.Units)
            {
                if (read.ContainsKey(unit.Tag) || !units.TryGetValue(unit.Tag, out ObjectBase found))
                    continue;
                var seen = new BattleExit.Sighting { Targeted = targeted.Contains(unit.Tag) };
                bool live = false;
                try
                {
                    foreach (Taskforce side in unit.SideId == plan.Engagement.PlayerSideId ? enemyTables : playerTable)
                    {
                        Vehicle track = side == null ? null : found.GetMapVehicle(side);
                        if (track == null)
                            continue;
                        seen.Held = true;
                        seen.Identified |= track.Identified.Value;
                        live |= !track.IsDormant.Value;
                    }
                }
                catch (Exception)
                {
                    continue;
                }
                seen.Stale = seen.Held && !live;
                read[unit.Tag] = seen;
            }
            return read;
        }

        // --- What our side sees of the enemy (0.23: what our units see in a played battle becomes campaign
        // contacts) ------------------------------------------------------------------------------------------------------------
        // At each look, from the contacts read (Sightings, under GameFacts.Contacts): each enemy campaign unit the player's table
        // holds a live track on, identified once identified (BattleExit.NoteSightings). Into the readback at the exit (Readback.Sighted,
        // with the exit's own read; none when this part failed): the report names what was seen, and Battles.Apply makes it campaign
        // contacts where the groups are after the battle (Intel/Detection.BattleSightings). Cleared with the battle (ResetEnd).
        private static readonly Dictionary<string, bool> Sighted = new Dictionary<string, bool>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WatchSightings()
        {
            if (Plan == null || _startTime < 0)
                return;
            BattleExit.NoteSightings(Plan, Sightings(Plan), Sighted);
        }

        // What our side saw of the enemy, for the readback: the watch with the exit's read (`last`) on top; none when the watch failed
        // or its game members are missing. The summary line's part: "sighted ok (5 enemy units, 2 identified)", "sighted off",
        // "sighted FAILED".
        private static Dictionary<string, bool> SightedNow(BattlePlan plan, Dictionary<string, BattleExit.Sighting> last, List<string> readback)
        {
            if (!GameFacts.Has(GameFacts.Contacts))
            {
                readback.Add("sighted off");
                return null;
            }
            if (HasFailed(SightingsPart))
            {
                readback.Add("sighted FAILED");
                return null;
            }
            var sighted = new Dictionary<string, bool>(Sighted);
            BattleExit.NoteSightings(plan, last, sighted);
            readback.Add($"sighted ok ({sighted.Count} enemy unit{(sighted.Count == 1 ? "" : "s")}, {sighted.Count(s => s.Value)} identified)");
            return sighted;
        }

        // Weapons still in flight as the battle is left (0.22: leaving voided every enemy missile in the air):
        // each missile, torpedo, ASROC, bomb or rocket of either side, by its ammunition (its file's name, as the campaign's
        // stores) and the campaign tag of what it is going for (its intended target, else the one its seeker holds); one going
        // for something that isn't a campaign unit (an air wing's aircraft, a neutral) or for nothing is left out. BattleExit
        // resolves them against their targets.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<(string Ammo, string TargetTag)> InFlight()
        {
            var flying = new List<(string Ammo, string TargetTag)>();
            foreach (WeaponBase weapon in Singleton<ObjectsManager>.Instance._listOfAllWeapons)
            {
                try
                {
                    if (weapon == null || weapon.IsDestroyed || weapon._ap == null)
                        continue;
                    Ammunition.Type type = weapon._ap._type;
                    if (type != Ammunition.Type.Missile && type != Ammunition.Type.Torpedo && type != Ammunition.Type.ASROC
                        && type != Ammunition.Type.Bomb && type != Ammunition.Type.AerialRocket)
                        continue;
                    ObjectBase target = weapon.CurrentIntendedTargetObject ?? weapon.CurrentTarget;
                    if (target == null || target.IsDestroyed || string.IsNullOrEmpty(target._campaignTag) || string.IsNullOrEmpty(weapon._ap._ammunitionFileName))
                        continue;
                    flying.Add((weapon._ap._ammunitionFileName, target._campaignTag));
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"A weapon in flight not read: {e.Message}");
                }
            }
            return flying;
        }

        // (0.23: the log names the enemy's groups holding off, out of the fight, from `read`.)
        private static void OpenEndPrompt(BattleExit.Readback read)
        {
            _endPromptAt = MissionTime;
            // Time compression back to x1, so the countdown is the player's two minutes.
            if (GameTime.TimeCompression > 1)
                GameTime.StopTimeCompression();
            Plugin.Log.LogInfo($"No enemy left in the battle: asked to end it{HoldingOffLog(Plan, read)}.");
            ShowEndPrompt();
        }

        private static void ShowEndPrompt()
        {
            try
            {
                object box = Activator.CreateInstance(MessageBox);
                Traverse t = Traverse.Create(box);
                t.Property("MessageBoxType").SetValue(MessageBoxType.Info);
                t.Property("Header").SetValue("No enemy forces remain");
                t.Property("AcknowledgeCommandLabel").SetValue("End battle");
                t.Property("CancelCommandLabel").SetValue("Continue");
                t.Property("AcknowledgeCommand").SetValue(new DelegateCommand(_ =>
                {
                    Plugin.Log.LogInfo("No enemy left in the battle: ended by the player.");
                    CloseEndPrompt();
                    EndBattle();
                }));
                t.Property("CancelCommand").SetValue(new DelegateCommand(_ =>
                {
                    Plugin.Log.LogInfo("No enemy left in the battle: the player fights on.");
                    _endDeclined = true;
                    _cameBack = false;
                    _declinedAt = MissionTime;
                    _endPromptAt = -1;
                    CloseEndPrompt();
                }));
                _endBox = box;
                SetEndMessage(EndAfterSeconds - (MissionTime - _endPromptAt));
                WindowHostCommands.OpenWindowCommand.Execute(box, MainGameView.Instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"No-enemy prompt not shown ({e.Message}): this battle ends from the pause menu only.");
                _endBox = null;
                _endPromptAt = -1;
                _promptUnavailable = true;
            }
        }

        private static void SetEndMessage(float secondsLeft)
        {
            int s = Mathf.Max(0, Mathf.CeilToInt(secondsLeft));
            Traverse.Create(_endBox).Property("Message").SetValue(
                "Every enemy unit in the battle has been sunk, shot down, has landed or is out of the fight, and none of its weapons is in the air.\n\n"
                + (Session.ModOptions.Current.AutoEndBattle ? $"The battle ends by itself in {s / 60}:{s % 60:00} unless you choose Continue."
                    : "End the battle when you are ready, or Continue."));
        }

        private static void CloseEndPrompt()
        {
            object box = _endBox;
            _endBox = null;
            if (box == null)
                return;
            try
            {
                WindowHostCommands.CloseWindowCommand.Execute(box, MainGameView.Instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"No-enemy prompt not closed: {e.Message}");
            }
        }

        // To the debrief, as the pause menu's exit (our debrief exit then brings the result into the campaign). If the
        // debrief doesn't come up (the game not in a battle's session), the battle goes on and the player is asked again.
        private static void EndBattle()
        {
            _ending = true;
            try
            {
                Singleton<MissionManager>.Instance.ExitToMainMenu();
                if (!(Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MissionDebriefView))
                    throw new InvalidOperationException("the debrief did not open");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Ending the battle failed: {e.Message}");
                _ending = false;
                _endPromptAt = -1;
            }
        }

        // Kills of civilians credited to us or the enemy since the last look (the time of each kept a while), and the
        // airliners found destroyed, each put down to the earliest kill still unexplained (none: not known). An airliner
        // gone from the battle without being destroyed (flown out) is not counted.
        [MethodImpl(MethodImplOptions.NoInlining)]
        // ((1.0.1 package 5, item 14) `final`: the battle being left, a vessel still waiting for its kill settled now.)
        private static void WatchAirliners(BattlePlan plan, bool final = false)
        {
            if (AirlinerNames.Count == 0 || plan == null)
                return;
            try
            {
                float now = MissionTime;
                // ((Allied battle AI, package 1) Ours: the player's taskforce's and the allies' (one side in the campaign: its renown).)
                // ((Item 14) The allies' kills apart from the player's own taskforce's: one side, but not his own doing.)
                float ours = CivilianKillScore(Globals._playerTaskforce), allies = AlliedSide() is Taskforce allied ? CivilianKillScore(allied) : 0;
                float theirs = CivilianKillScore(Globals._enemyTaskforce);
                if (_ourCivilian >= 0 && ours > _ourCivilian)
                    CivilianKills.Add((now, true, false, ours - _ourCivilian));
                if (_alliedCivilian >= 0 && allies > _alliedCivilian)
                    CivilianKills.Add((now, true, true, allies - _alliedCivilian));
                if (_theirCivilian >= 0 && theirs > _theirCivilian)
                    CivilianKills.Add((now, false, false, theirs - _theirCivilian));
                _ourCivilian = ours;
                _alliedCivilian = allies;
                _theirCivilian = theirs;
                CivilianKills.RemoveAll(k => now - k.At > KillWindowSeconds);
                var looked = new HashSet<string>();
                foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                {
                    string tag = unit == null ? null : unit._campaignTag;
                    if (string.IsNullOrEmpty(tag) || !AirlinerNames.ContainsKey(tag) || Downed.Any(d => d.Tag == tag) || ShipsSunk.Any(d => d.Tag == tag))
                        continue;
                    bool ship = ShipTags.Contains(tag);
                    if (!unit.IsDestroyed && !(ship && unit.Compartments != null && unit.Compartments._isSinking))
                    {
                        AirlinerNames[tag] = unit.getName() ?? "";
                        AirlinerScores[tag] = unit._obp?._unitScoreValue ?? 0;
                        continue;
                    }
                    // ((Item 14) A neutral vessel's sinker looked for until its kill is credited (SinkingAttribution).)
                    if (ship)
                    {
                        looked.Add(tag);
                        SettleSinking(plan, tag, now, final);
                        continue;
                    }
                    string by = null;
                    bool byAllies = false;
                    float score = AirlinerScores.TryGetValue(tag, out float s) ? s : 0;
                    int kill = CivilianKills.FindLastIndex(k => score > 0 && Math.Abs(k.Score - score) < 0.01f);
                    if (kill >= 0)
                    {
                        by = CivilianKills[kill].Ours ? plan.Engagement.PlayerSideId : plan.Engagement.EnemySideId;
                        byAllies = CivilianKills[kill].Allied;
                        CivilianKills.RemoveAt(kill);
                    }
                    Downed.Add((tag, by, AirlinerNames[tag]));
                    Plugin.Log.LogInfo($"Airliner {tag} ({AirlinerNames[tag]}) destroyed, by {by ?? "unknown"}.");
                }
                // (Those waiting whose hull has gone from the units' list: looked for all the same.)
                foreach (string tag in SinkingSince.Keys.Where(t => !looked.Contains(t)).ToList())
                    SettleSinking(plan, tag, now, final);
            }
            catch (Exception e)
            {
                Failed(AirlinersPart, e);
                AirlinerNames.Clear();
            }
        }

        // (0.25) The airliner watch as a battle starts, at the launch and again at a restart from the debrief or the pause
        // menu: the plan's airliners, none seen or shot down yet, no civilian kills and no baselines (the new mission's task forces
        // start at 0). The keys come from the plan again, so a watch a failure turned off (WatchAirliners) watches the restart.
        private static void ResetAirliners(BattlePlan plan)
        {
            AirlinerNames.Clear();
            Downed.Clear();
            CivilianKills.Clear();
            AirlinerScores.Clear();
            ShipTags.Clear();
            ShipsSunk.Clear();
            SinkingSince.Clear();
            _ourCivilian = _theirCivilian = _alliedCivilian = -1;
            if (plan == null)
                return;
            foreach (NeutralUnit airliner in plan.Neutrals.Where(n => n.Kind == NeutralKind.Airliner && !string.IsNullOrEmpty(n.Tag)))
                AirlinerNames[airliner.Tag] = null;
            // ((Item 14) And the neutral merchants and fishing boats.)
            foreach (NeutralUnit vessel in plan.Neutrals.Where(n => (n.Kind == NeutralKind.Merchant || n.Kind == NeutralKind.Fishing) && !string.IsNullOrEmpty(n.Tag)))
            {
                AirlinerNames[vessel.Tag] = null;
                ShipTags.Add(vessel.Tag);
            }
        }

        private static float CivilianKillScore(Taskforce taskforce) =>
            taskforce == null ? 0 : taskforce._civKillScore + taskforce._neutralMilitaryKillScore;

        // (0.22 R4) The battle's spy ships found destroyed (a unit of its tag in the battle, destroyed; one never spawned isn't).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> SpiesSunk() =>
            Singleton<ObjectsManager>.Instance._listOfAllUnits.Where(u => u != null && u.IsDestroyed && !string.IsNullOrEmpty(u._campaignTag) && SpyTags.Contains(u._campaignTag))
                .Select(u => u._campaignTag).Distinct().ToList();

        // Tags of the units in the battle; also aircraft that landed on a ship (kept on its flight deck).
        private static IEnumerable<string> Tags(bool aliveOnly)
        {
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || (aliveOnly && unit.IsDestroyed))
                    continue;
                if (!string.IsNullOrEmpty(unit._campaignTag))
                    yield return unit._campaignTag;
                FlightDeck deck = unit._obp?._flightDeck;
                if (deck != null && !unit.IsDestroyed)
                    foreach (FlightDeck.CampaignUnitOnBoard onBoard in deck._campaignUnitsOnBoard)
                        if (!string.IsNullOrEmpty(onBoard.CampaignTag))
                            yield return onBoard.CampaignTag;
            }
        }

        // Where each surviving tagged unit is now. (Aircraft landed on a flight deck are counted where their ship is.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, GeoPoint> Positions()
        {
            var positions = new Dictionary<string, GeoPoint>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag))
                    continue;
                try
                {
                    GeoPosition at = unit._geoPosition;
                    positions[unit._campaignTag] = new GeoPoint(at._latitude, at._longitude);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Position of {unit._campaignTag} not read: {e.Message}");
                }
            }
            return positions;
        }

        // Rounds each surviving tagged unit fired, by ammunition: its count when first seen in the battle less
        // its count now, both counted the same way (Count). The game's own tallies are not used: its tally at
        // spawn counts launcher rounds differently from its tally later, which read as rounds fired in a battle
        // where nothing was.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, Dictionary<string, int>> Fired()
        {
            var fired = new Dictionary<string, Dictionary<string, int>>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || !StartCounts.TryGetValue(unit._campaignTag, out var start))
                    continue;
                try
                {
                    Dictionary<string, int> now = Count(unit);
                    var rounds = new Dictionary<string, int>();
                    foreach (var entry in start)
                    {
                        int spent = entry.Value - (now.TryGetValue(entry.Key, out int left) ? left : 0);
                        if (spent > 0)
                            rounds[entry.Key] = spent;
                    }
                    // ((0.23) One launched again from a deck: its sorties before too, each counted from its launch.)
                    if (FiredBefore.TryGetValue(unit._campaignTag, out Dictionary<string, int> before))
                        rounds = Sum(before, rounds);
                    fired[unit._campaignTag] = rounds;
                    if (rounds.Count > 0)
                        Plugin.Log.LogInfo($"Fired by {unit._campaignTag} ({unit._obp?._objectIniName}): {string.Join(", ", rounds.Select(r => $"{r.Value} {r.Key}"))}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Rounds fired by {unit._campaignTag} not read: {e.Message}");
                }
            }
            return fired;
        }

        // BatteriesFired's coastal batteries not yet dry, by tag (null: none), and the plan they were found in.
        private static BattlePlan _batteryPlan;
        private static HashSet<string> _batteryTags;

        // (The half-second looks (CheckEnemyGone) and the Exit's question (ReadNow) read no rounds fired, so BattleExit's Dry never
        // found an empty coastal battery dry there: it held the exit and the no-enemy prompt out to its full reach, then the exit found the leave
        // free.) What the coastal batteries not yet dry fired (BattleUnit.LandAboard, LandDry), counted as Fired() counts it but for those few
        // only; null with none. Their tags found once a battle (_batteryTags, for the plan they were found in), not each look.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Dictionary<string, Dictionary<string, int>> BatteriesFired()
        {
            BattlePlan plan = Plan;
            if (plan == null)
                return null;
            if (!ReferenceEquals(_batteryPlan, plan))
            {
                _batteryPlan = plan;
                _batteryTags = null;
                foreach (BattleUnit planned in plan.Units)
                    if (planned.Kind == BattleUnitKind.Land && planned.LandAboard != null && !planned.LandDry && planned.Tag != null)
                    {
                        if (_batteryTags == null)
                            _batteryTags = new HashSet<string>();
                        _batteryTags.Add(planned.Tag);
                    }
            }
            HashSet<string> batteries = _batteryTags;
            if (batteries == null)
                return null;
            var fired = new Dictionary<string, Dictionary<string, int>>();
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || !batteries.Contains(unit._campaignTag)
                    || !StartCounts.TryGetValue(unit._campaignTag, out var start))
                    continue;
                try
                {
                    Dictionary<string, int> now = Count(unit);
                    var rounds = new Dictionary<string, int>();
                    foreach (var entry in start)
                    {
                        int spent = entry.Value - (now.TryGetValue(entry.Key, out int left) ? left : 0);
                        if (spent > 0)
                            rounds[entry.Key] = spent;
                    }
                    fired[unit._campaignTag] = rounds;
                }
                catch (Exception)
                {
                    // (Not read: the battery keeps its reach, as before.)
                }
            }
            return fired;
        }

        // Rounds aboard a unit by ammunition, as the game recounts them (ObjectBase.UpdateAmmoCount) but
        // without writing its tally: rounds on each weapon (mount or launcher, chaff aside) and in each magazine.
        // (0.23: an Udaloy's 30 mm read 16000 for the campaign's 8000) A mount's own rounds once: the game's
        // tally adds them to the loaded ones they were copied into (WeaponLoad.AddWeapon).
        private static Dictionary<string, int> Count(ObjectBase unit)
        {
            var count = new Dictionary<string, int>();
            void Add(string ammo, int n) => count[ammo] = (count.TryGetValue(ammo, out int had) ? had : 0) + n;
            if (unit._obp?._systems == null)
                return count;
            foreach (BaseSystem system in unit._obp._systems)
            {
                if (system is WeaponSystem weapon)
                {
                    Ammunition onWeapon = weapon.getOnWeaponAmmunition();
                    Core.Data.WeaponLoad.AddWeapon(count, onWeapon != null && !(weapon is WeaponSystemChaff) ? onWeapon._ap._ammunitionFileName : null,
                                                   weapon._vwp._internalAmmoCount, weapon._loadedAmmunitionCount);
                }
                else if (system is WeaponMagazineSystem magazine && !magazine._isCampaignMagazine)
                {
                    foreach (Ammunition ammunition in magazine._ammunitionList)
                        Add(ammunition._ap._ammunitionFileName, ammunition._ap._magazineAmmoCount);
                }
            }
            return count;
        }

        private static bool SamePath(string a, string b)
        {
            try
            {
                return !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
                       && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Whether the battle the game runs now is ours (its mission file the one written for it).
        public static bool IsOurMission => Active && SamePath(Globals.currentMissionFilePath, _missionPath);

        // The campaign battle over without a result, whatever became of it (0.22: Plan was cleared only by our debrief exit;
        // left any other way, the campaign map stayed frozen and the next ordinary mission's debrief was taken for ours).
        // The contact it was for, if the campaign is still there, is over (those who were in it don't meet again at once).
        public static void Abandon()
        {
            BattlePlan plan = Plan;
            Reset();
            if (plan == null)
                return;
            try
            {
                if (CampaignSession.Sim != null && CampaignSession.Sim.State.PendingEngagement == plan.Engagement)
                    CampaignSession.Sim.Battles.Abandon(plan);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Battle abandoned: {e}");
            }
        }

        // No battle under way: nothing watched, nothing waiting for a debrief (a new campaign, a save loaded, the menus).
        public static void Reset() => Reset(dropTest: true);

        // (Package G) `dropTest`: a Battle AI test dropped with it, the campaign's own simulation back first (AiTestBattles); not when the
        // test's own launch failed (AiTestBattles.Launch ends it itself, with no report).
        private static void Reset(bool dropTest)
        {
            _pendingReturn = null;
            _returnOwner = null;
            _retryReturn = null;
            _launch?.Retire();
            _launch = null;
            _launchRefused = null;
            CancelSharedBattle();
            if (dropTest)
            {
                try
                {
                    AiTestBattles.Drop(Plan == null ? "no battle under way" : "the battle was dropped");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Battle AI test: dropping it: {e}");
                    CampaignSession.EndTest();
                }
            }
            if (Plan != null)
                Plugin.Log.LogInfo("Battle: the campaign battle under way is dropped.");
            CloseEndPrompt();
            CloseAlliesPrompt();
            Plan = null;
            // ((Allied battle AI, package 1) The allied side's taskforce let go with the battle: BattleSession.Sides.)
            _alliedWritten = false;
            _alliedSide = _alliedFor = null;
            _batteryPlan = null;
            _batteryTags = null;
            _missionPath = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityErrors.Relay(false);
            Seen.Clear();
            SpyTags.Clear();
            NeutralShips.Clear();
            StartCounts.Clear();
            Entered.Clear();
            FirstSeen.Clear();
            ResetAshore();
            ResetAfloat();
            ResetKeels();
            ResetEvasions();
            ResetConvoys();
            ResetCommander();
            // ((Package J) The intentions' capture stopped: a battle dropped leaves none.)
            StopIntentions();
            _commanded = null;
            _airOpsWritten = _airOps = false;
            _subOpsWritten = _subOps = _aswOpsWritten = _aswOps = false;
            ResetDips();
            ResetFuel();
            ResetFields();
            ResetWings();
            ResetDeckFire();
            // ((Rework SAR) The rafts' origins and pick-ups: each attempt watched from its start.)
            ResetRescues();
            FailedOnce.Clear();
            _loadDone = false;
            _carriers = null;
            ResetEnd();
        }

        // One of the battle's readbacks on its own: `read` (a method of its own, NoInlining,
        // so that a game member gone fails it here, inside the try), `fallback` when its feature is off (GameFacts.Has) or it
        // fails (logged once, in full); how it went goes into `told` for the summary line ("fuel ok", "wings off", "in flight
        // FAILED").
        private static T Read<T>(string what, string feature, Func<T> read, T fallback, List<string> told)
        {
            if (feature != null && !GameFacts.Has(feature))
            {
                told.Add($"{what} off");
                return fallback;
            }
            try
            {
                T value = read();
                told.Add($"{what} ok");
                return value;
            }
            catch (Exception e)
            {
                Failed($"reading back the {what}", e);
                told.Add($"{what} FAILED");
                return fallback;
            }
        }

        // A readback not tried (its watch in the battle failed): its fallback, and why in the summary line.
        private static T Skip<T>(string what, string why, List<string> told, T fallback)
        {
            told.Add($"{what} not read ({why})");
            return fallback;
        }

        private static (List<(string SideId, string CarrierTag, string UnitIni)> Lost, Dictionary<string, WingDraw> Used) Wingless() =>
            (new List<(string, string, string)>(), new Dictionary<string, WingDraw>());

        // From the debrief's exit (not its restart). Returns false when it took over the exit (the load back to the campaign
        // map started); true to let the game's own exit run (to the menus: then the battle is dropped, the pre-battle autosave
        // still there).
        public static bool OnDebriefExit(MissionDebriefView screen)
        {
            if (!Active)
                return true;
            CloseEndPrompt();
            CloseAlliesPrompt();
            var debrief = SharedBattle ? new BattleReturn(CampaignSession.Sim,
                SceneManager.GetSceneByBuildIndex(BattleSceneIndex).handle,
                Singleton<MissionManager>.Instance, screen, screen.DataContext) : null;
            BattlePlan plan = Plan;
            Plan = null;
            _batteryPlan = null;
            _batteryTags = null;
            _missionPath = null;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            UnityErrors.Relay(false);
            // (0.25, Battle AI overhaul, package G) A Battle AI test battle: nothing of it read into the campaign. How it ended for the report
            // (its length, what was destroyed), the campaign's own simulation back (AiTestBattles.Finish), then the map as after any battle,
            // with no autosave after it (the campaign is as it was).
            if (AiTestBattles.Owns(plan))
            {
                var ended = new List<string>();
                Read("battle time", null, () => { ended.Add($"Fought {BattleHours():0.0} h of game time."); return true; }, false, new List<string>());
                Read("destroyed", null, () => { ended.AddRange(TestLosses(plan)); return true; }, false, new List<string>());
                GeoPoint back = AiTestBattles.ReturnTo ?? plan.Engagement.Point;
                AiTestBattles.Finish(ended);
                // (As after a campaign battle: nothing of it kept through the map phase.)
                Reset(dropTest: false);
                try
                {
                    BackToMap(plan, applied: false, test: true, center: back);
                    return false;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Back to the campaign map after the Battle AI test failed; to the menus instead: {e}");
                    Reset();
                    return true;
                }
            }
            // (0.25) The result read and applied: only then the autosave after the battle (BackToMap).
            bool applied = true;
            bool multiplayer = SharedBattle;
            try
            {
                // (0.22) The core result first: what was destroyed (the units' tags, as since
                // 0.16), the rounds fired and the damage taken. Then each optional readback in a method of its own (NoInlining: one
                // compiled against a game member an update took away fails at its call, inside Read's try), its feature off when its
                // members are missing (GameFacts.Has), with a safe default when it fails: a missing flight-deck field no longer
                // throws the whole battle away ("nothing was lost"), the ships sunk with it. All of it goes into the campaign at once
                // (BattleExit.Leave); the log sums the readbacks up in one line.
                var readback = new List<string>();
                // ((Item 14) The last look: a neutral vessel still waiting for its kill settled now.)
                Read("airliners", null, () => { WatchAirliners(plan, final: true); return true; }, false, readback);
                var alive = new HashSet<string>(Tags(aliveOnly: true).Where(t => !NotCampaign(t)));
                foreach (string tag in alive)
                    Seen.Add(tag);
                // (Not a land unit taken out of the battle for want of land: CheckAshore.)
                var destroyed = new HashSet<string>(Seen.Where(t => !alive.Contains(t) && !Removed.Contains(t)));
                double hours = Read("battle time", null, BattleHours, 0.0, readback);
                Plugin.Log.LogInfo($"Battle over after {hours:0.0} h: {destroyed.Count} campaign units destroyed, {Seen.Count - destroyed.Count} survived, {plan.Units.Count - Seen.Count} never in play.");
                // (Fallbacks: no rounds read, none spent; no damage read, each ship as it came in; no positions read, each survivor where
                // it started; before, none read had every survivor out of reach, and the rest auto-resolved.)
                Dictionary<string, Dictionary<string, int>> fired = Read("rounds fired", null, Fired, new Dictionary<string, Dictionary<string, int>>(), readback);
                // (0.22: the aircraft gone home at bingo fired theirs before they left; 0.23, B1a: and those sent home.)
                foreach (var gone in GoneFired)
                    fired[gone.Key] = gone.Value;
                Plugin.Log.LogInfo($"Rounds fired read from {fired.Count} units: {fired.Values.Sum(f => f.Values.Sum())} in all.");
                Dictionary<string, double> damage = Read("damage", null, () => Damages(plan), new Dictionary<string, double>(), readback);
                // (0.23: airbases in battles) The fields: a last look at who is aboard (FlightExits' LandedOn), their damage (into
                // `damage`), the rounds fired of those aboard (into `fired`) and what each gave (ReadFields; none read, none).
                Dictionary<string, FieldUse> fieldUsed = ReadFields(plan, destroyed, damage, fired, readback);
                // (0.23) Only positions read give an aircraft's last position (FlightExits): its start, none read, would
                // count the way from there to where it began as flown home.
                Dictionary<string, GeoPoint> positionsRead = Read<Dictionary<string, GeoPoint>>("positions", null, Positions, null, readback);
                Dictionary<string, GeoPoint> positions = positionsRead ?? StartPositions(plan, alive);
                // (0.22) The carriers' wings: their aircraft lost and what their magazines gave (none: as they came in); the campaign
                // aircraft's fuel left (none read: those gone home, the others as the campaign works it out).
                var (wingLost, wingUsed) = _wingsFailed ? Skip("wings", "the battle's watch failed", readback, Wingless())
                    : Read("wings", GameFacts.AirWings, Wings, Wingless(), readback);
                Dictionary<string, double> fuelLeft = _fuelFailed ? Skip("fuel", "the battle's watch failed", readback, new Dictionary<string, double>(GoneFuel))
                    : Read("fuel", GameFacts.Fuel, FuelLeft, new Dictionary<string, double>(GoneFuel), readback);
                if (wingLost.Count > 0 || Gone.Count + GoingHome.Count + FuelOut.Count > 0)
                    Plugin.Log.LogInfo($"Leaving the battle: {wingLost.Count} carriers' aircraft lost, {Gone.Count(g => g.Value == FlightLeft.Clear)} campaign aircraft gone home at bingo fuel, "
                                       + $"{Gone.Count(g => g.Value != FlightLeft.Clear)} sent home and gone, {GoingHome.Count} turned for home still in it, {FuelOut.Count} out of fuel.");
                // (0.23) One record per campaign aircraft: why it was going home, its fuel, where it was last, how it
                // left, ran dry (FlightExits).
                Dictionary<string, FlightExit> flights = FlightExits(plan, fuelLeft, positionsRead ?? new Dictionary<string, GeoPoint>());
                // Left while the enemy is still at us (early, or in reach): the units in reach of each other fight on, from where
                // they are (BattleExit). (0.22) The weapons still in flight are resolved against their targets first (none read: they
                // vanish, as before 0.22), and the enemy's untagged aircraft count for the reach (0.23, B2b: and fight as
                // themselves, read with their type, carrier and load). (0.23) Only the distances of enemy units the player holds a
                // contact on are told (none read: none told). (0.23, B2c) From the same contacts read, the submarines the
                // other side holds no live track on and no weapon goes for are hidden: they slip away (none read, none).
                List<(string Ammo, string TargetTag)> inFlight = Read("in flight", GameFacts.InFlight, InFlight, new List<(string, string)>(), readback);
                List<BattleExit.Airborne> enemyAircraft = Read("enemy aircraft", null, () => UntaggedEnemyAircraft(loads: true), new List<BattleExit.Airborne>(), readback);
                Dictionary<string, BattleExit.Sighting> sightings = Read("contacts", GameFacts.Contacts, () => Sightings(plan), null, readback);
                HashSet<string> contacts = Contacts(plan, sightings);
                HashSet<string> hidden = BattleExit.Hidden(plan, CampaignSession.Sim?.Catalog, sightings);
                readback.Add($"hidden: {(hidden == null ? "not read" : $"{hidden.Count}")}");
                // (0.23) What our side saw of the enemy in it: the report names it, then it is campaign intel.
                Dictionary<string, bool> sighted = SightedNow(plan, sightings, readback);
                if (hidden?.Count > 0)
                    Plugin.Log.LogInfo("Leaving the battle: hidden (a submarine the other side holds no live track on, no weapon going for it): "
                                       + string.Join(", ", plan.Units.Where(u => hidden.Contains(u.Tag)).GroupBy(u => u.Tag).Select(g => g.First())
                                                         .Select(u => $"{u.UnitIni} ({(u.SideId == plan.Engagement.PlayerSideId ? "ours" : "the enemy's")})")) + ".");
                if (inFlight.Count > 0 || enemyAircraft.Count > 0)
                    Plugin.Log.LogInfo($"Leaving the battle: {inFlight.Count} weapons in flight at campaign units, {enemyAircraft.Count} enemy aircraft in flight not campaign units about"
                                       + (enemyAircraft.Count == 0 ? "." : $" ({enemyAircraft.Count(a => a.CarrierTag != null && plan.Units.Any(u => u.Tag == a.CarrierTag))} of a carrier in the battle, "
                                                                          + $"{enemyAircraft.Count(a => a.Weapons != null)} with their load read: "
                                                                          + string.Join(", ", enemyAircraft.GroupBy(a => a.UnitIni ?? "?").Select(g => $"{g.Count()} {g.Key}")) + ")."));
                // (0.23: by type, carrier and airborne or on deck) Every one of them, by carrier: a Kiev's CAP that never met
                // us, or its Yak-38s waiting on its deck for a launch point.
                string byCarrier = Read("enemy aircraft by carrier", null, () => BattleExit.AircraftByCarrier(EnemyAircraftByCarrier(plan)), null, readback);
                if (byCarrier != null)
                    Plugin.Log.LogInfo($"Leaving the battle: the enemy's aircraft not campaign units, by home base: {byCarrier}.");
                // (And how the battle's own checks went: land units ashore, ships afloat, bingo.)
                readback.Add("ashore " + (!GameFacts.Has(GameFacts.Ashore) ? "off" : HasFailed(AshorePart) ? "FAILED" : !plan.Units.Any(u => u.Kind == BattleUnitKind.Land) ? "none"
                    : _ashoreState ?? "not done (left before its check)"));
                readback.Add("afloat " + (!GameFacts.Has(GameFacts.Afloat) ? "off" : HasFailed(AfloatPart) ? "FAILED" : _afloatState ?? "not done (left before its check)"));
                readback.Add(!GameFacts.Has(GameFacts.Bingo) || !GameFacts.Has(GameFacts.Fuel) ? "bingo off" : _fuelFailed ? "bingo FAILED" : "bingo ok");
                // (0.23) How near each enemy group came and when it last fired, as the battle watched them (none: none holds off).
                var (closest, lastFired, charged) = Approach();
                readback.Add(HasFailed(ApproachPart) ? "approach FAILED" : lastFired == null ? "approach ok, fire off" : "approach ok");
                // (0.23) And which groups charged.
                readback.Add(!GameFacts.Has(GameFacts.Charges) ? "charges off" : HasFailed(ChargePart) ? "charges FAILED" : $"charged: {charged.Count}");
                // (0.23) And how often the keel watch turned a ship from shallows.
                readback.Add(!GameFacts.Has(GameFacts.Keels) ? "keel watch off" : HasFailed(KeelPart) ? "keel watch FAILED" : $"keel watch turns: {_keelTurns}");
                // (0.23) And how many torpedo evasions were steered clear of shallows.
                readback.Add(!GameFacts.Has(GameFacts.Evasion) ? "evasion helm off" : HasFailed(EvasionPart) ? "evasion helm FAILED" : $"evasions off shallows: {_evasionTurns}");
                // (0.23) And how many dipping sonars the game left down were raised.
                readback.Add(!GameFacts.Has(GameFacts.Dips) ? "dip watch off" : HasFailed(DipPart) ? "dip watch FAILED" : $"dips raised: {_dipsRaised}");
                // ((Rework SAR) Each side's survivors picked up as the game counts them, the pick-ups watched and the
                // rafts still adrift (BattleSession.Rescue; none read, none credited). A watch that failed in the battle still gives what it read
                // before.)
                var (rescues, adrift, rescuedOurs, rescuedTheirs) = Read("rescues", GameFacts.Rescue, ReadRescues,
                    (new List<RaftPickup>(), new List<RaftAdrift>(), (int?)null, (int?)null), readback);
                if (HasFailed(RescuePart))
                    readback.Add("rescue watch FAILED");
                // ((Allied battle AI, package 4) With an allied side, whose kills the game says they were, for his awards (BattleSession.Credit;
                // none read: shared by the rounds fired, as before). Not asked in any other battle.)
                Dictionary<string, bool> killedByAllies = _alliedWritten ? Read("kills by side", GameFacts.AlliedKills, () => KilledByAllies(destroyed), null, readback) : null;
                // (And the aircraft off decks and fields brought down, by host and type;
                // only with the list above.)
                Dictionary<(string HostTag, string UnitIni), (int Allies, int His)> wingKilledBy = killedByAllies != null
                    ? Read("aircraft off decks by side", GameFacts.AlliedKills, WingKilledBy, null, readback) : null;
                Plugin.Log.LogInfo($"Battle readback: {string.Join(" / ", readback)}.");
                // (0.23: battle positions kept) The groups go on from where their lead ship ended it: from the positions read
                // only (none read, they stay where the campaign has them), in the campaign's longitudes.
                Dictionary<string, GeoPoint> ended = positionsRead?.ToDictionary(p => p.Key, p => GameGeo.FromGame(p.Value.Lat, p.Value.Lon));
                var exit = new BattleExit.Readback
                {
                    Hours = hours, Alive = positions, Destroyed = destroyed, Fired = fired, Damage = damage, InFlight = inFlight, EnemyAircraft = enemyAircraft,
                    OutOfBattle = BattleFuel.OutOfBattle(Removed, GoingHome), GoingHome = new HashSet<string>(GoingHome), WingLost = wingLost, WingUsed = wingUsed, Flights = flights, Contacts = contacts, Hidden = hidden, Ended = ended,
                    FieldUsed = fieldUsed, ClosestNm = closest, LastFiredHours = lastFired, Charged = charged, SentAtUs = SentAtUs(), SentHome = SentHome(), TurnedBack = TurnedBack(),
                    Sighted = sighted, Rescues = rescues, Adrift = adrift, GameRescuedOurs = rescuedOurs, GameRescuedTheirs = rescuedTheirs, NeutralRescuedOurs = NeutralPickedOurs, NeutralRescuedTheirs = NeutralPickedTheirs,
                    KilledByAllies = killedByAllies, WingKilledBy = wingKilledBy,
                    // ((1.0.3, B12) The ships' own helicopters' rounds, by their ship: for the kill credit only.)
                    DeckFired = DeckFired(),
                    // (As the Exit asked with them.)
                    TrackedByEnemy = BattleExit.TrackedByEnemy(plan, CampaignSession.Sim?.Catalog, sightings),
                    KnownReach = BattleExit.KnownReach(plan, CampaignSession.Sim?.Catalog, sightings),
                };
                string holdingOff = HoldingOffLog(plan, exit);
                if (holdingOff.Length > 0)
                    Plugin.Log.LogInfo($"Leaving the battle{holdingOff}.");
                BattleExit.Result result = null;
                if (Opposed && !BattleExit.Verdict(plan, exit).Free)
                {
                    Plugin.Log.LogWarning("Contested opposed encounter left at the pre-battle checkpoint.");
                    Reset(dropTest: false);
                    return true;
                }
                if (_attempt == 0)
                    result = BattleExit.Leave(CampaignSession.Sim, plan, exit);
                else if (!Handoff.Complete(_attempt, plan.Engagement,
                    () => result = BattleExit.Leave(CampaignSession.Sim, plan, exit)))
                    throw new InvalidOperationException("This shared battle is no longer pending.");
                Plugin.Log.LogInfo($"Battle result applied to the campaign: {result.Destroyed.Count} destroyed in all.");
                // ((0.25, Battle AI package J) What the enemy commander tried, into the battle's report (its own try).)
                NoteIntentions(plan);
                if (plan.GroupsKept.Count > 0)
                    Plugin.Log.LogInfo($"Battle: groups on the campaign map moved to where their lead ship ended it: {string.Join(", ", plan.GroupsKept)}.");
                // (0.23, players: rounds fired beyond the campaign's stock were dropped without a word.)
                if (plan.FiredBeyondStock.Count > 0)
                    Plugin.Log.LogWarning($"Battle: rounds fired beyond the campaign's stock, only the stock charged: {string.Join("; ", plan.FiredBeyondStock)}.");
                if (result.Settled != null)
                    Plugin.Log.LogInfo($"Battle left: {result.Settled}; {BattleExit.LossesText(result)}; {result.Hours:0.0} h in all.");
                // Airliners shot down: renown lost by whoever did it, and the player told.
                if (Downed.Count > 0)
                    CampaignSession.Sim.Battles.AirlinersDown(plan, Downed);
                // ((Item 14) Neutral merchants and fishing boats sunk: renown, war will and, in Career, promotion points from whoever sank them.)
                if (ShipsSunk.Count > 0)
                    CampaignSession.Sim.Battles.NeutralShipsSunk(plan, ShipsSunk);
                // (0.22 R4) A spy ship sunk: a merchant's worth to the side that sank it.
                if (SpyTags.Count > 0)
                {
                    List<string> sunk = Read("spy ship", null, SpiesSunk, new List<string>(), readback);
                    if (sunk.Count > 0)
                        CampaignSession.Sim.Battles.SpiesSunk(plan, sunk);
                }
                // Include all late debrief effects before publishing the result.
                if (multiplayer) CampaignSession.Sim.Recovery.Settled(true);
            }
            catch (Exception e)
            {
                // (Battles.Apply parts those who fought even when it fails half way; before it, Abandon does: 0.22.)
                Plugin.Log.LogError($"Reading the battle result failed: {e}");
                if (multiplayer)
                {
                    CampaignSession.Sim?.Recovery.Settled(false);
                    Reset(dropTest: false);
                    return true;
                }
                applied = false;
                try
                {
                    if (CampaignSession.Sim?.State.PendingEngagement == plan.Engagement)
                        CampaignSession.Sim.Battles.Abandon(plan);
                }
                catch (Exception again)
                {
                    Plugin.Log.LogError($"The battle's contact not closed: {again}");
                    if (CampaignSession.Sim != null)
                        CampaignSession.Sim.State.PendingEngagement = null;
                }
            }

            // ((Package J) The intentions' capture stopped whatever came of the result (NoteIntentions stopped it when it was read).)
            if (multiplayer)
            {
                _returnOwner = debrief;
                _pendingReturn = plan.Engagement.Point;
                if (!Saves.CommitTacticalResult()) return false;
                _pendingReturn = null;
            }
            StopIntentions();
            // (The result read: what the battle watched let go of now, as a dropped battle's (the next battle's Prepare did it
            // before, so its objects, held in these statics, stayed in memory through the whole map phase). Never in the
            // way back to the map.)
            try
            {
                Reset(dropTest: false);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle exit: the battle's watches not all let go ({e.Message}).");
            }
            // As the debrief's own exit, but back to our campaign map instead of the menus. (0.22: failing here, the game's own
            // exit runs, to the menus; the debrief stuck before, its exit flag set and the battle gone.) (In
            // a method of its own, so that a game member it needs gone fails it here, inside the try, not this whole exit.)
            try
            {
                BackToMap(plan, applied, committed: debrief);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Could not reopen the campaign map. Load the latest save from the menu. {e}");
                Reset();
                return true;
            }
        }

        internal static bool RetryResultSave()
        {
            var owner = _returnOwner;
            if (_pendingReturn is not GeoPoint center || !CanRetrySave || !Saves.CommitTacticalResult()) return false;
            _pendingReturn = null;
            StopIntentions();
            Reset(dropTest: false);
            ReturnAfterSave(center, owner);
            return true;
        }

        private static void ReturnAfterSave(GeoPoint center, BattleReturn owner)
        {
            _returnOwner = owner;
            bool started = false;
            void TryReturn()
            {
                if (started || CampaignSession.Loading || CampaignSession.Interrupted) return;
                _retryReturn = null;
                if (_returnOwner != owner) return;
                if (!OwnDebrief(owner, null))
                {
                    _returnOwner = null;
                    GameAlerts.Raise("The result is saved. Reopen the campaign from Host Saved.");
                    return;
                }
                try
                {
                    CampaignSession.ResumeSavedBattle(center, owner, () => started = true, () => _retryReturn = TryReturn);
                }
                catch (Exception)
                {
                    if (started) CampaignSession.InterruptedTransition(LoadAttempt.Purpose.SavedReturn);
                    else _retryReturn = TryReturn;
                }
            }
            _retryReturn = TryReturn;
            TryReturn();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BackToMap(BattlePlan plan, bool applied, bool test = false, GeoPoint? center = null, BattleReturn committed = null)
        {

            // (0.25: the autosave after the battle, named where it was as the one before it, CampaignUI.
            // None when the result couldn't be read: the autosave before the battle stays the newest, the way back to it.)
            string where = null;
            if (applied && committed == null)
            {
                try
                {
                    where = CampaignSession.Sim.Battles.Where(plan.Engagement.Point);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"The battle's place for the autosave after it: {e.Message}");
                    where = "";
                }
            }
            else if (!test && committed == null)
                Plugin.Log.LogWarning("No autosave after this battle: its result wasn't read (the autosave before it stays the newest).");
            if (committed != null) ReturnAfterSave(center ?? plan.Engagement.Point, committed);
            else ResumeCampaign(center ?? plan.Engagement.Point, where);
        }

        private static void ResumeCampaign(GeoPoint center, string where)
        {
            var scenes = Singleton<BackgroundSceneController>.Instance;
            scenes.loadActions = new List<LoadAction> { new LoadAction(20000, "UnloadMission", MissionManager.DoUnload()) };
            CampaignSession.AddResumeActions(scenes.loadActions, center, where);
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new BlankMenuView();
            scenes.StartCoroutine(Singleton<LoadScreen>.Instance.ExecuteLoadScreen(scenes.loadActions));
        }

        // (Package G) A Battle AI test's losses for its report: the plan's units seen in it and no longer alive, by side (never read into
        // the campaign).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<string> TestLosses(BattlePlan plan)
        {
            var alive = new HashSet<string>(Tags(aliveOnly: true).Where(t => !NotCampaign(t)));
            var lost = plan.Units.Where(u => Seen.Contains(u.Tag) && !alive.Contains(u.Tag) && !Removed.Contains(u.Tag)).GroupBy(u => u.Tag).Select(g => g.First()).ToList();
            string Side(bool player) =>
                string.Join(", ", lost.Where(u => (u.SideId == plan.Engagement.PlayerSideId) == player).Select(u => u.Hull?.Name ?? u.UnitIni));
            int ours = lost.Count(u => u.SideId == plan.Engagement.PlayerSideId);
            return new List<string>
            {
                $"Destroyed: {ours} of yours{(ours > 0 ? $" ({Side(true)})" : "")}; {lost.Count - ours} of the computer's{(lost.Count > ours ? $" ({Side(false)})" : "")}.",
            };
        }

        // The battle's length so far, in hours (24 at most; 0 before it began).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static double BattleHours() => _startTime < 0 ? 0 : Math.Min(24, Math.Max(0, (MissionTime - _startTime) / 3600));

        // Where each surviving campaign unit started the battle (the plan's): the positions' fallback.
        private static Dictionary<string, GeoPoint> StartPositions(BattlePlan plan, HashSet<string> alive) =>
            plan.Units.Where(u => alive.Contains(u.Tag)).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First().Position);
    }
}
