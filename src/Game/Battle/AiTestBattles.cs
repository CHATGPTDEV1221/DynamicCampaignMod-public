using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    // (0.25, Battle AI overhaul, package G: a test menu launching canned battles, and a summary of the Battle AI log afterwards)
    // A Battle AI test battle, from the Options panel's developer tool (ModOptions.AiTestBattles; UI/Cheats/AiTests): the scenario built on a
    // copy of the campaign (Core/Sim/TestBattles.Build), the copy made CampaignSession's Sim for the battle (RunTestOn: whatever the battle
    // reads or writes is the copy's), its mission written and played as any battle's (BattleSession.WriteMission, Launch). Every line the
    // mod logs meanwhile is fed to the report's tally (Core/BattleAI/AiTestLog). At the debrief's exit the result is not read nor applied
    // (BattleSession.OnDebriefExit: Finish): the campaign's own simulation is put back, untouched, the report written to a file and shown
    // on the campaign map (TakeReport), and the map loaded again as after any battle, without an autosave after it. A test dropped any
    // other way (another mission loaded, the main menu, a save loaded: BattleSession.Reset) puts the campaign back all the same (Drop).
    internal static class AiTestBattles
    {
        private static TestBattle _battle;
        private static AiTestLog _log;
        private static readonly object LogLock = new object();
        private static DateTime _startedAt;
        private static AiTestReport _pending;

        public static bool Running => _battle != null;

        // Where the campaign map was centred as the test was launched: it opens there again after it (BattleSession.OnDebriefExit).
        public static GeoPoint? ReturnTo { get; private set; }

        // The battle under way is the test's.
        public static bool Owns(BattlePlan plan) => _battle != null && plan != null && ReferenceEquals(_battle.Plan, plan);

        // The report of the test last over, once (the campaign map shows it: CampaignUI), for the campaign it was fought in only: a test
        // dropped with its campaign closed is not shown in another; its file is written all the same.
        public static AiTestReport TakeReport(string campaignId)
        {
            AiTestReport report = _pending;
            _pending = null;
            return report != null && report.CampaignId == campaignId ? report : null;
        }

        // Why a test can't be started now (null: it can).
        public static string Blocked()
        {
            if (!CampaignSession.Active || CampaignSession.Sim == null)
                return "No campaign is running.";
            if (CampaignSession.Sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(CampaignSession.Sim))
                return "Battle AI tests require a single-player campaign.";
            if (BattleSession.Active || Running || CampaignSession.Testing)
                return "A battle is already under way.";
            if (CampaignSession.Sim.State.PendingEngagement != null)
                return "A contact is waiting: fight it or settle it first.";
            if (!ModOptions.Current.BattleAi)
                return "The new Battle AI is off (Options, Battles and saves): tick it first; these tests are for it.";
            return Unavailable();
        }

        // (0.25.0, the battle AI's first test: a session of tests ran the classic AI unseen) Why the battle AI can't run with this game
        // version (its members missing, GameFacts.BattleAiMissing): every test would be a classic battle. Null: it can.
        public static string Unavailable()
        {
            List<string> missing = GameFacts.BattleAiMissing;
            return missing.Count == 0 ? null
                : $"The Battle AI can't run with this game version: the game has no {string.Join(", ", missing)}. Every battle would be the classic AI's, so no test starts (the log's \"Game members\" table has the details).";
        }

        // The test battle of `scenario` built on a copy of the running campaign, or why not (logged in full when it threw).
        public static (TestBattle Battle, string Why) Prepare(TestScenario scenario, bool night)
        {
            string blocked = Blocked();
            if (blocked != null)
                return (null, blocked);
            try
            {
                TestBattle battle = TestBattles.Build(CampaignSession.Sim, scenario, night);
                if (battle.Refused != null)
                {
                    Plugin.Log.LogInfo($"Battle AI test: {battle.Refused}");
                    return (null, battle.Refused);
                }
                return (battle, null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Battle AI test {scenario.Id}: the test battle could not be built: {e}");
                return (null, $"The test battle could not be built ({e.Message}); the log has more.");
            }
        }

        // Launched (null), or why not: then the campaign is as it was (its own simulation back, nothing launched).
        public static string Launch(TestBattle battle, GeoPoint? returnTo)
        {
            string blocked = Blocked();
            if (blocked != null)
                return blocked;
            ReturnTo = returnTo;
            CampaignSim live = CampaignSession.Sim;
            foreach (string note in battle.Notes)
                Plugin.Log.LogInfo($"Battle AI test: {note}.");
            // (The campaign as it stands saved first, as before any battle: the way back should the game drop this one at its menu.)
            try
            {
                Saves.BeforeTest(live.State.Now);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle AI test: no autosave before it: {e.Message}");
            }
            CampaignSession.RunTestOn(battle.Sim);
            _battle = battle;
            string mission;
            // ((0.25.0, the battle AI's first test) The log taken from the mission's writing on: whether the battle is the classic one, and
            // why, is logged there, for the report's alerts.)
            StartLog();
            try
            {
                mission = BattleSession.WriteMission(battle.Plan, battle.Title);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Battle AI test: the mission was not written: {e}");
                StopLog();
                End();
                BattleSession.Reset();
                return $"The test battle's mission could not be written ({e.Message}); the log has more.";
            }
            try
            {
                BattleSession.Launch(battle.Plan, mission);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Battle AI test: the battle could not be launched: {e}");
                StopLog();
                // (The campaign's own simulation back first, then the battle dropped: nothing left "under way" to freeze the map.)
                End();
                BattleSession.Reset();
                return $"The test battle could not be launched ({e.Message}); the log has more.";
            }
            if (!BattleSession.Active)
            {
                StopLog();
                End();
                return "The test battle did not start (see the log).";
            }
            _startedAt = DateTime.Now;
            Plugin.Log.LogInfo($"Battle AI test: {battle.Title} launched on a copy of the campaign; nothing of it will be brought back.");
            return null;
        }

        // At the debrief's exit (BattleSession.OnDebriefExit, before anything is read into the campaign): the campaign's own simulation
        // back, the report written and kept for the map. `ended`: how it ended, as the battle read it (its length, what was destroyed).
        public static void Finish(IEnumerable<string> ended)
        {
            if (!Running)
                return;
            Plugin.Log.LogInfo("Battle AI test over: its result is not brought into the campaign; the campaign's own state is put back.");
            Report(ended);
        }

        // The test's battle dropped some other way (BattleSession.Reset): the campaign's own simulation back, and the report of what there was.
        public static void Drop(string why)
        {
            if (!Running)
                return;
            Plugin.Log.LogWarning($"Battle AI test dropped ({why}); the campaign's own state is put back.");
            Report(new[] { $"Dropped before its debrief's exit ({why})." });
        }

        private static void Report(IEnumerable<string> ended)
        {
            TestBattle battle = _battle;
            AiTestLog log;
            try
            {
                StopLog();
                // (Taken out under the lock: a line logged on another thread meanwhile goes nowhere.)
                lock (LogLock)
                {
                    log = _log ?? new AiTestLog();
                    _log = null;
                }
                var header = new List<string>();
                header.AddRange(battle.Notes);
                header.Add($"Played {(_startedAt == default ? "?" : $"{_startedAt:yyyy-MM-dd HH:mm}")} (real time), mod {Plugin.Version}.");
                header.AddRange(ended ?? Enumerable.Empty<string>());
                AiTestReport report = AiTestReport.Of(battle.Title, header, log);
                report.CampaignId = battle.Sim?.State.Definition.Id;
                Write(report, log, battle.Scenario.Id);
                _pending = report;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Battle AI test: the report failed: {e}");
            }
            finally
            {
                End();
            }
        }

        // The whole log of the test to <persistentDataPath>/DynamicCampaignMod/ai-test-reports/<scenario>-<time>.txt (the report says where,
        // or why not).
        private static void Write(AiTestReport report, AiTestLog log, string scenario)
        {
            try
            {
                string folder = Path.Combine(Application.persistentDataPath, "DynamicCampaignMod", "ai-test-reports");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, $"{scenario}-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                report.FilePath = path;
                // ((No user name in the logs with the file path) The file is shared like the log: its text cleaned
                // the same way (its log lines already are, ModLog), paths under the profile read %USERPROFILE%.)
                File.WriteAllText(path, LogPrivacy.Clean(report.FileText(log)), new System.Text.UTF8Encoding(false));
                Plugin.Log.LogInfo($"Battle AI test report written to {path}.");
            }
            catch (Exception e)
            {
                report.FileProblem = e.Message;
                Plugin.Log.LogWarning($"Battle AI test report not written: {e.Message}");
            }
        }

        // The campaign's own simulation back; the test forgotten (its copy with it).
        private static void End()
        {
            CampaignSession.EndTest();
            _battle = null;
        }

        // --- The log's lines, as the mod logs them (its own log source only) -----------------------------------------------------------

        private static void StartLog()
        {
            lock (LogLock)
                _log = new AiTestLog();
            Plugin.Log.LogEvent -= OnLog;
            Plugin.Log.LogEvent += OnLog;
        }

        private static void StopLog() => Plugin.Log.LogEvent -= OnLog;

        private static void OnLog(object sender, LogEventArgs e)
        {
            try
            {
                AiLogLevel level = (e.Level & (LogLevel.Error | LogLevel.Fatal)) != 0 ? AiLogLevel.Error
                    : (e.Level & LogLevel.Warning) != 0 ? AiLogLevel.Warning : AiLogLevel.Info;
                lock (LogLock)
                    _log?.Add(level, e.Data?.ToString());
            }
            catch
            {
                // (Never in the way of the log itself.)
            }
        }
    }
}
