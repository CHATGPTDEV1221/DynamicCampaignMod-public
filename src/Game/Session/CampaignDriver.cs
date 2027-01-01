using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Session
{
    // Runs a campaign each frame while the campaign scene is loaded: advances the simulation to the game's
    // campaign clock, mirrors it onto the map, passes messages to the map's alerts, refreshes the UI.
    internal sealed class CampaignDriver : UnityEngine.MonoBehaviour
    {
        private const float UiRefreshSeconds = 0.25f;
        // Frames in a row the simulation may fail before the game is paused and the player told (0.22: it went on failing
        // every frame, silently, and the campaign looked as if nothing moved).
        private const int FailuresBeforePause = 3;
        // A part failing the same way again is logged once, then counted, the count logged at most this often.
        private const float RepeatLogSeconds = 60;

        private float _nextUiRefresh;
        private readonly Dictionary<string, (string Error, int Repeats, float LoggedAt)> _errors = new Dictionary<string, (string, int, float)>();
        private int _simulationFailures;
        // (0.25, the outcome paper) The game stood paused under the paper's hold at the end of the last frame: running now, the player
        // pressed Play.
        private bool _heldPaused;
        // ((Rework E3) The game stood paused with the war decided at the end of the last frame: running now, Play was pressed under it.)
        private bool _heldDecided;

        // The developer's tools (the F7 test menu, the Battle AI tests, the map's timing overlay): only in a Debug build
        // (BuildInfo.DevTools). (1.0: the public build without the dev tools, F7 included) The Release build
        // has none of them, whatever files are on the player's PC: the devtools file is no longer looked for.
        private static bool? _devTools;

        public static bool DevTools
        {
            get
            {
                if (_devTools == null)
                {
                    _devTools = BuildInfo.DevTools;
                    if (BuildInfo.DevTools)
                        Plugin.Log.LogInfo("Developer tools on (Debug build): F7 opens the test menu.");
                }
                return _devTools.Value;
            }
        }

        // ((The battle AI switch left the Options and stays in the developer file) The classic
        // scripted battle, for a comparison: a line "classic battle ai" in the devtools file (<persistentDataPath>/DynamicCampaignMod/devtools,
        // any case). Read once, as DevTools is; only in a Debug build (1.0: the Release build has no developer tools).
        private static bool? _classicBattles;

        public static bool ClassicBattles
        {
            get
            {
                if (_classicBattles == null && !BuildInfo.DevTools)
                    _classicBattles = false;
                if (_classicBattles == null)
                {
                    try
                    {
                        string path = System.IO.Path.Combine(UnityEngine.Application.persistentDataPath, "DynamicCampaignMod", "devtools");
                        _classicBattles = System.IO.File.Exists(path)
                                          && System.IO.File.ReadAllLines(path).Any(l => string.Equals(l.Trim(), ClassicBattlesLine, StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning($"Reading the devtools file: {e.Message}.");
                        _classicBattles = false;
                    }
                    if (_classicBattles == true)
                        Plugin.Log.LogInfo("Classic battle AI forced (the devtools file): every battle is the classic scripted one.");
                }
                return _classicBattles.Value;
            }
        }

        public const string ClassicBattlesLine = "classic battle ai";

        public static void Attach()
        {
            var host = new UnityEngine.GameObject("Dynamic Campaign Driver");
            // In the campaign scene, so it goes away with the campaign.
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(host, Singleton<CampaignMain>.Instance.gameObject.scene);
            host.AddComponent<CampaignDriver>();
            Patches.PauseMenuPatch.Reset();
        }

        private bool _blocked, _recovering, _discardResult;
        private string _recoveryIssue = "";

        private void OnGUI()
        {
            if (CampaignSession.Loading || CampaignSession.Interrupted) return;
            if (CampaignSession.Active && CampaignSession.UI?.PreparingCheckpoint == true)
            {
                UnityEngine.GUI.depth = -1100;
                UnityEngine.GUI.Box(new UnityEngine.Rect((UnityEngine.Screen.width - 440) / 2f, 60, 440, 52),
                    CampaignSession.UI.WaitingForDeployment ? "Waiting for the guest to confirm the deployment..." :
                    "Saving and verifying the pre-battle campaign...");
                return;
            }
            if (CampaignSession.Active && CampaignSession.Sim?.Recovery.SaveFailed == true)
            {
                UnityEngine.GUI.depth = -1100;
                UnityEngine.GUILayout.BeginArea(new UnityEngine.Rect((UnityEngine.Screen.width - 520) / 2f,
                    (UnityEngine.Screen.height - 200) / 2f, 520, 200), UnityEngine.GUI.skin.box);
                UnityEngine.GUILayout.Label(SharedRecovery.SaveWarning);
                bool retry = UnityEngine.GUILayout.Button("Retry Save");
                bool discard = false;
                if (_discardResult)
                {
                    UnityEngine.GUILayout.Label(SharedRecovery.ExitWarning);
                    discard = UnityEngine.GUILayout.Button("Confirm discard and exit");
                    if (UnityEngine.GUILayout.Button("Cancel")) _discardResult = false;
                }
                else if (UnityEngine.GUILayout.Button("Discard Result")) _discardResult = true;
                UnityEngine.GUILayout.EndArea();
                if (retry)
                {
                    _discardResult = false;
                    Saves.AfterBattle("shared encounter", CampaignSession.Sim.State.Now);
                    if (!CampaignSession.Sim.Recovery.SaveFailed) CampaignSession.UI?.BlockUnsavedResult(false);
                }
                else if (discard) CampaignSession.EndCampaign();
                return;
            }
            if (CampaignSession.Active && !_blocked && CampaignSession.UI?.PendingPaper is string summary)
            {
                UnityEngine.GUI.depth = -1100;
                UnityEngine.GUILayout.BeginArea(new UnityEngine.Rect((UnityEngine.Screen.width - 480) / 2f,
                    (UnityEngine.Screen.height - 180) / 2f, 480, 180), UnityEngine.GUI.skin.box);
                UnityEngine.GUILayout.Label(summary);
                bool retry = UnityEngine.GUILayout.Button("Try opening again");
                bool next = UnityEngine.GUILayout.Button("Continue");
                UnityEngine.GUILayout.EndArea();
                if (retry || next) CampaignSession.UI.ResolvePaper(retry);
                return;
            }
            if (_recovering && !CampaignSession.Loading) _recovering = false;
            if (!_blocked || _recovering || !CampaignSession.Active ||
                !Battle.BattleSession.NeedsRecovery(CampaignSession.Sim)) return;
            UnityEngine.GUI.depth = -1100;
            UnityEngine.GUILayout.BeginArea(new UnityEngine.Rect((UnityEngine.Screen.width - 520) / 2f,
                (UnityEngine.Screen.height - 220) / 2f, 520, 220), UnityEngine.GUI.skin.box);
            UnityEngine.GUILayout.Label(SharedRecovery.Blocked);
            UnityEngine.GUILayout.Label("After loading, invite the guest again in Ctrl+F6.");
            if (_recoveryIssue.Length != 0) UnityEngine.GUILayout.Label(_recoveryIssue);
            var checkpoint = CampaignSession.Sim.Recovery.Checkpoint;
            bool restore = checkpoint != null && UnityEngine.GUILayout.Button("Reload verified pre-battle save");
            bool exit = UnityEngine.GUILayout.Button("Exit without saving");
            UnityEngine.GUILayout.EndArea();
            if (restore)
            {
                _recoveryIssue = Saves.Load(checkpoint, CampaignSession.Definition) ?? "";
                _recovering = _recoveryIssue.Length == 0;
            }
            else if (exit) CampaignSession.EndCampaign();
        }

        private void Update()
        {
            if (!CampaignSession.Active || Battle.BattleSession.Active || CampaignSession.Loading || CampaignSession.Interrupted)
            {
                // ((Globe map, package 5) No campaign, or a battle beginning before the campaign's screen is taken down: a globe
                // still on the screen is never left frozen (in a battle the prefixes match no camera of ours anyway).)
                UI.Map.GlobeIdle.Asleep = false;
                return;
            }
            // ((Globe map, package 5) The globe's render skipped or not this frame: decided first, before any wake of the frame, and
            // here, not in CampaignUI.Frame, which a fast-forward calls only now and then (UI/Map/GlobeIdle).
            if (CampaignSession.Sim?.Recovery.SaveFailed == true)
            {
                CampaignSession.UI?.BlockUnsavedResult(true);
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                return;
            }
            if (Battle.BattleSession.NeedsRecovery(CampaignSession.Sim))
            {
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                CampaignSession.Sim.Held = true;
                if (!_blocked)
                {
                    _blocked = true;
                    CampaignSession.UI?.BlockFailedSettlement();
                }
                return;
            }
            UI.Map.GlobeIdle.Frame();

            Watchdog.CampaignTime = CampaignSession.Sim.State.Now;
            if (CampaignSession.GuestDisplay)
            {
                // Never run even a zero-length simulation step or a local autosave.
                if (FastForwarding.Active) FastForwarding.Stop();
                if (!GameTime.IsPaused()) GameClock.StartPaused();
                var seat = CampaignSession.Sim.RemoteSeat;
                var frame = seat?.Frame;
                bool shown = Guard("Guest clock", () => GameClock.Show(CampaignSession.Sim.State.Now));
                shown &= Guard("Guest map", () => CampaignSession.Mirror.Sync());
                shown &= Guard("Guest routes", () => CampaignSession.Mirror.SyncRoutes());
                shown &= Guard("Guest interface", () => CampaignSession.UI?.Frame());
                bool? refreshed = null;
                if (UnityEngine.Time.unscaledTime >= _nextUiRefresh)
                {
                    _nextUiRefresh = CampaignTiming.NextDeadline(UnityEngine.Time.unscaledTime,
                        _nextUiRefresh, CampaignTiming.GuestPanelSeconds);
                    refreshed = CampaignSession.UI != null && Guard("Guest panels", () => CampaignSession.UI.Tick()) &&
                        CampaignSession.UI?.GuestPromptsReady == true;
                }
                bool panelsReady = seat?.PanelsReady(frame, refreshed) == true;
                SharedCampaign.GuestDisplayComplete(frame, shown && panelsReady && CampaignSession.UI != null,
                    !shown || refreshed.HasValue);
                return;
            }
            // ((1.0.1 escape) The clock the Escape menu paused runs again once it has closed.)
            Guard("Pause menu", Patches.PauseMenuPatch.ResumeIfClosed);
            // ((Rework E2) A fast-forward running: its own frame (the map blurred behind its banner, no control but STOP).)
            if (SharedCampaign.BlockFastForward && FastForwarding.Active)
                FastForwarding.Stop();
            if (FastForwarding.Active)
            {
                FastForwardFrame();
                return;
            }
            // A contact waiting for the player keeps the game paused (the campaign clock stops anyway); so do two groups met to
            // merge, until the player is done sorting their ships (0.20: UI/Merge).
            // (Or held while the player splits a group, 0.21.)
            // (0.25) And the war just decided, until its end panel has come up (CampaignUI.ShowVictory, VictoryShown): with
            // "pause on alerts" off, or a victory from a battle applied between steps, frames went on stepping and could raise a
            // contact, whose screen opens before the end panel (CampaignUI.Tick).
            // (The clock running again: no reason for a pause any more (the top bar's PAUSED line, CampaignSim.PausedFor).)
            // (Or what it waited on gone: a contact answered, a merge sorted, a panel closed, a paper read leave the clock paused, but no
            // longer for that: PauseReason.Stands. One reference and at most one small test a frame.)
            if (CampaignSession.Sim.PausedFor is Core.Sim.CampaignSim.PauseReason standing && (!GameTime.IsPaused() || standing.Stands != null && !standing.Stands()))
                CampaignSession.Sim.PausedFor = null;
            bool decided = CampaignSession.Sim.State.Decided && !CampaignSession.Sim.State.VictoryShown;
            // (0.25, the Admiralty outcome paper: "the clock pauses until it is closed") And while an order's outcome paper is unread,
            // shown or waiting for a panel to close (CampaignUI.ShowOutcome): Space and Play don't run the clock under it. A pause for
            // the paper alone is noted (CampaignUI.OutcomePausedClock): the clock runs again once all are read. (Read from the campaign
            // screen, CampaignUI.OutcomeHolds: one whose screens failed to come up, or whose paper can't be shown, never freezes on it.)
            // Space or Play under it say why the clock won't run (CampaignUI.SayOutcomeHolds).
            bool paper = CampaignSession.UI?.OutcomeHolds == true;
            bool contact = CampaignSession.Sim.ClockStopped || decided || paper;
            bool space = UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Space) && UI.CampaignUI.MapShortcutAllowed;
            // ((Rework E3) Space or Play with the war decided and its panel waiting behind the "While you were away" report: said why.)
            if (decided && !CampaignSession.Sim.ClockStopped && (space || _heldDecided && !GameTime.IsPaused()))
                Guard("War decided", () => CampaignSession.UI?.SayWarDecidedBehindAway());
            _heldDecided = decided && GameTime.IsPaused();
            if (contact && !GameTime.IsPaused())
            {
                // (Play pressed under the paper's hold, the frame before paused for it: told.)
                if (paper && _heldPaused && !CampaignSession.Sim.ClockStopped && !decided)
                    Guard("Outcome hold", () => CampaignSession.UI?.SayOutcomeHolds());
                Guard("Pause", PauseFor, paper && !CampaignSession.Sim.ClockStopped && !decided);
                // (Why, on the PAUSED line: what waits for him.)
                Core.Sim.CampaignSim waits = CampaignSession.Sim;
                if (waits.State.PendingEngagement != null)
                    Paused("A contact waits for your answer.", waits.State.PendingEngagement.Point, stands: () => waits.State.PendingEngagement != null);
                else if (waits.State.PendingMerge != null)
                    Paused("Two groups have met: their ships wait to be sorted.", stands: () => waits.State.PendingMerge != null);
                else if (waits.ClockStopped)
                    Paused("The clock is held until the open panel is closed.", stands: () => waits.ClockStopped);
                else if (decided)
                    Paused("The war is decided.", stands: () => waits.State.Decided && !waits.State.VictoryShown);
                else
                    Paused("An order's outcome waits to be read.", stands: () => CampaignSession.UI?.OutcomeHolds == true);
            }
            else if (!contact && space)
                Guard("Pause", () => Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null));
            else if (paper && space && !CampaignSession.Sim.ClockStopped && !decided)
                Guard("Outcome hold", () => CampaignSession.UI?.SayOutcomeHolds());
            // (0.22.1) A clock just resumed runs at the player's speed, not x1 (GameClock.Track).
            Guard("Resume speed", GameClock.Track);
            // F7: the developer's test menu (F10 is the game's debug panel, F8 the Coordinated Strike tool's). (0.22.1:
            // F7 removed) Players don't get it: only in a Debug build (DevTools; 1.0: the devtools file no longer turns it on).
            if (DevTools && UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F7) && !Singleton<InputHandler>.Instance.typingActive)
                Guard("Test menu", () => CampaignSession.UI?.ToggleCheats());

            // Advance by the game's scaled frame time (what its campaign clock adds each frame), in steps of a minute at most
            // (CampaignSim.Run, 0.22). Don't read CampaignEnvironment.DateTime here: its getter clamps fractional seconds to
            // 59, so reading it every frame freezes the game's clock at hh:mm:59 whenever a frame is shorter than a second
            // of game time.
            DateTime was = CampaignSession.Sim.State.Now;
            // (No time steps while the end panel waits to come up, nor under an outcome paper: the pause above takes the next frame.)
            // ((F16) Each part's time in the drag's log line: UI/Map/MapPerf.)
            long perf = UI.Map.MapPerf.Start();
            // (No closure over decided and paper: a new one every frame before, paused too.)
            bool stepped = Guard("Simulation", RunSimulation, SharedCampaign.GuardClock() || decided || paper ? 0.0 : GameTime.deltaTime);
            // ((Rework M1a) A commanders' settlement that failed (Core/Sim/CommandBattles.LastError): logged whole, once.)
            if (Core.Sim.CommandBattles.LastError is string failed)
            {
                Core.Sim.CommandBattles.LastError = null;
                Plugin.Log.LogError($"A contact left to its commanders failed: {failed}");
            }
            UI.Map.MapPerf.Add("simulation", perf);
            SimulationFailed(stepped, CampaignSession.Sim.State.Now > was);
            // (0.25, the outcome paper) An order ended in this frame's steps (the frame ends on that step: CampaignSim.Run): paused now,
            // not a frame later at the speed the player runs (at x3000 the clock ran on for minutes).
            if (!paper && CampaignSession.UI?.OutcomeHolds == true && !GameTime.IsPaused())
            {
                // ((Rework M1g-3b) In the Options' Last stops: the outcome its paper tells.)
                Guard("Last stops", () => Paused(Core.Sim.LastStops.RecordOutcome(CampaignSession.Sim.State)?.Text ?? "An order's outcome waits to be read.",
                                                 stands: () => CampaignSession.UI?.OutcomeHolds == true));
                Guard("Pause", () => PauseFor(!CampaignSession.Sim.ClockStopped && !(CampaignSession.Sim.State.Decided && !CampaignSession.Sim.State.VictoryShown)));
            }
            // ((Rework D2, the plan's stop "a war-will threshold is crossed: always") Pressure, the talks opening or a peace offer in this
            // frame's steps (the frame ends on it, CampaignSim.Run): paused whatever "Pause on alerts" says.)
            if (CampaignSession.Sim.State.WarWill.PauseNow)
            {
                CampaignSession.Sim.State.WarWill.PauseNow = false;
                if (!GameTime.IsPaused())
                {
                    // ((Rework M1g-3b) In the Options' Last stops, with the alert told (its messages not yet shown: ShowMessages, below).)
                    Guard("Last stops", () => Paused(Core.Sim.LastStops.RecordWarWill(CampaignSession.Sim.State)?.Text ?? "A war-will threshold is crossed."));
                    Guard("Pause", () => PauseFor(CampaignSession.UI?.OutcomeHolds == true));
                }
            }
            _heldPaused = CampaignSession.UI?.OutcomeHolds == true && GameTime.IsPaused();
            // The time controls show our clock, every frame (GameClock.Show, 0.22: the game's ran on by itself and was set back to
            // ours four times a second; when the simulation fell behind at high compression, the clock jumped back each time).
            Guard("Clock", () => GameClock.Show(CampaignSession.Sim.State.Now));
            // (0.25) Each in its own guard: a group whose symbol failed stopped the route lines and the UI's frame too
            // (and MapMirror now goes on past a failing group).
            perf = UI.Map.MapPerf.Start();
            Guard("Map", () => CampaignSession.Mirror.Sync());
            UI.Map.MapPerf.Add("map groups", perf);
            perf = UI.Map.MapPerf.Start();
            Guard("Map routes", () => CampaignSession.Mirror.SyncRoutes());
            UI.Map.MapPerf.Add("route lines", perf);
            perf = UI.Map.MapPerf.Start();
            Guard("UI frame", () => CampaignSession.UI?.Frame());
            UI.Map.MapPerf.Add("UI frame", perf);
            Guard("Messages", () => ShowMessages());
            // A new campaign day: the day's autosave (Saves), once the frame's messages are shown (not raised again on loading).
            // (Not while the simulation fails: Saves.Failing.)
            Guard("Autosave", () => Saves.Daily(CampaignSession.Sim.State.Now));

            if (UnityEngine.Time.unscaledTime >= _nextUiRefresh)
            {
                _nextUiRefresh = UnityEngine.Time.unscaledTime + UiRefreshSeconds;
                perf = UI.Map.MapPerf.Start();
                Guard("UI", () => CampaignSession.UI?.Tick());
                UI.Map.MapPerf.Add("tick UI refresh", perf);
            }
        }

        // ((Rework E2) A frame of a fast-forward: Space or Esc stop it (Esc also opens the game's menu, as ever); else the game's
        // clock kept paused (a key that ran it is undone) and the simulation run for FastForwarding.SliceSeconds of real time; the clock
        // shown; the news logged and kept in the Messages panel, no toast nor pause (the run's record has them: FastForwarding, E3's
        // report); the run's first daily autosave only (FastForwarding.Autosave); the map and the campaign screen redrawn every FastForwarding.RedrawSeconds (the
        // map redrawn about four times a second), and once more as it stops. No developer's F7 meanwhile.)
        private float _nextFastRedraw;

        // ((Globe map, package 5) Back from alt-tab: a camera texture the device lost is drawn again at once, not at the next tick.)
        private void OnApplicationFocus(bool focus)
        {
            if (focus)
                UI.Map.GlobeIdle.Wake(UI.Map.GlobeIdle.Focus);
        }

        private void FastForwardFrame()
        {
            CampaignState state = CampaignSession.Sim.State;
            // ((The PAUSED line) A fast-forward has its own banner and report: no reason from before it stays up.)
            CampaignSession.Sim.PausedFor = null;
            // (The game's keys are off meanwhile, FastForwarding.LockKeys: no text box's keyboard to ask about here.)
            if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Space) || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape))
                Guard("Fast-forward stop", FastForwarding.Stop);
            else
            {
                if (!GameTime.IsPaused())
                    Guard("Pause", () => PauseFor(false));
                Guard("Fast-forward keys", FastForwarding.LockKeys);
                DateTime was = state.Now;
                long perf = UI.Map.MapPerf.Start();
                bool stepped = Guard("Fast-forward", FastForwarding.Frame);
                UI.Map.MapPerf.Add("simulation", perf);
                SimulationFailed(stepped, state.Now > was);
            }
            // (The state read inside, not captured: no closure each frame.)
            Guard("Clock", () => GameClock.Show(CampaignSession.Sim.State.Now));
            Guard("Messages", () => ShowMessages(quiet: true));
            Guard("Autosave", () => FastForwarding.Autosave(CampaignSession.Sim.State.Now));
            if (FastForwarding.Active && UnityEngine.Time.unscaledTime < _nextFastRedraw)
                return;
            _nextFastRedraw = UnityEngine.Time.unscaledTime + FastForwarding.RedrawSeconds;
            Guard("Map", () => CampaignSession.Mirror.Sync());
            Guard("Map routes", () => CampaignSession.Mirror.SyncRoutes());
            Guard("UI frame", () => CampaignSession.UI?.Frame());
            Guard("UI", () => CampaignSession.UI?.Tick());
        }

        private static void RunSimulation(double seconds) => CampaignSession.Sim.Run(seconds);

        // ((The player is shown why the time stops) Why the campaign paused the clock,
        // kept for the top bar's PAUSED line until the clock runs again (CampaignSim.PausedFor; cleared in Update).
        private static void Paused(string text, Core.Geo.GeoPoint? where = null, Core.State.SideMessage message = null, Func<bool> stands = null)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            Core.Sim.CampaignSim sim = CampaignSession.Sim;
            // (A contact's alert: its reason stands while that contact waits.)
            if (stands == null && message?.Kind == Core.State.MessageKind.Contact && message.Level == Core.State.MessageLevel.Alert && !message.IntelWarning)
                stands = () => sim.State.PendingEngagement != null;
            sim.PausedFor = new Core.Sim.CampaignSim.PauseReason { Text = Core.Sim.LastStops.OneLine(text), Where = where, Message = message, Stands = stands };
        }

        // The game paused; `paper`: for an unread outcome paper alone (CampaignUI.OutcomePausedClock: to run again once all are read).
        private static void PauseFor(bool paper)
        {
            Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
            if (paper)
                CampaignSession.UI?.OutcomePausedClock();
        }

        // The simulation failing frame after frame: after FailuresBeforePause in a row the game is paused, what is wrong with
        // the state is logged (StateInvariants) and the player is told, with the last autosave to go back to (a step that moves
        // the clock on ends the run of failures; a frame paused neither ends it nor counts). (0.22:
        // once carried on, the broken state was autosaved over the good ones.) Paused again at every FailuresBeforePause-th failure
        // after; no autosave while it fails (Saves.Failing), and the newest autosave from before its first failure kept for good
        // (Saves.KeepLastGood).
        private void SimulationFailed(bool stepped, bool moved)
        {
            if (stepped)
            {
                if (moved)
                {
                    _simulationFailures = 0;
                    Saves.Failing = false;
                }
                return;
            }
            if (_simulationFailures == 0)
                Guard("Last good autosave", Saves.KeepLastGood);
            Saves.Failing = true;
            if (++_simulationFailures % FailuresBeforePause != 0)
                return;
            Guard("Simulation stopped", () =>
            {
                List<string> problems = StateInvariants.Check(CampaignSession.Sim.State);
                Plugin.Log.LogError($"The campaign's simulation failed {FailuresBeforePause} frames in a row (in {Core.Sim.CampaignSim.Step ?? "its start"}); "
                                    + (problems.Count == 0 ? "the state looks whole." : $"what is wrong with the state: {string.Join("; ", problems)}"));
                if (!GameTime.IsPaused())
                    Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
                CampaignSession.UI?.ShowError("The campaign hit an error and has been paused.",
                    $"Its simulation failed ({Core.Sim.CampaignSim.Step ?? "a step"}) several frames running. Please post the log in {ReportTo}:\n{LogPath}\n\n"
                    + "You can go back to the last autosave, or carry on (unpause) and see whether it goes on.");
            });
        }

        // Where a player reports a problem (0.22: the bugs and feedback discussion on the
        // Steam Workshop page).
        internal const string ReportTo = "the Bugs and feedback discussion on the mod's Steam Workshop page";

        // BepInEx's log, the file a player can send.
        private static string LogPath => System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");

        // The player's new messages: all are in the Messages panel (CampaignState.Feed); notices and alerts also come up as
        // the game's alert (its toast, kept in its event log); a contact pauses the game, other alerts and notices as the
        // player's options say (ModOptions.Pauses, 0.21).
        // ((Rework E2) `quiet`, while a fast-forward runs: logged only, no toast nor pause.)
        private static void ShowMessages(bool quiet = false)
        {
            CampaignState state = CampaignSession.Sim.State;
            // (Nothing made on the many frames with no message.)
            if (state.Messages.Count == 0)
                return;
            bool pause = false;
            var shown = new List<SideMessage>();
            foreach (SideMessage message in state.Messages)
            {
                if (!state.IsPlayerSide(message.SideId) || message.Level == MessageLevel.Routine)
                    continue;
                // (0.22: docs/SMOKE-TEST.md) In the log too, one line each: a strike on a base, aircraft
                // replaced, a replenishment at sea and the like can be checked there.
                Plugin.Log.LogInfo($"Message ({message.Kind}, {message.Level}): {message.Text}");
                if (quiet)
                    continue;
                // (The game's event log kept to its newest: GameAlerts.)
                GameAlerts.Raise(message.Text);
                pause |= ModOptions.Current.Pauses(message);
                shown.Add(message);
            }
            state.Messages.Clear();
            if (pause && !GameTime.IsPaused())
            {
                // ((Rework M1g-3b) In the Options' Last stops: the toast it paused for, its kind the table's row.)
                SideMessage paused = Core.Sim.LastStops.PausedFor(shown, ModOptions.Current.Pauses);
                // ((Rework P7, package D) A warning under its own kind, with its own sentence: LastStops.RecordPaused.)
                Core.Sim.LastStops.RecordPaused(state, paused);
                // (And on the PAUSED line until the clock runs: the toast is gone in seconds.)
                // ((Rework P7, package D) A warning's own line: "An enemy warning paused the clock: see Intelligence.")
                Paused(Core.Intel.IntelWarnings.Paused(paused) ?? "An alert paused the clock: see Messages.", paused?.Where, paused);
                Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
            }
        }

        // Runs a part, keeping the rest running if it fails; true when it didn't. An error is logged in full once; the same
        // error again is counted, the count logged at most every RepeatLogSeconds (0.22: the same stack trace once a second,
        // thousands an hour).
        private bool Guard(string part, Action action)
        {
            Watchdog.Enter(part);
            try
            {
                action();
                return true;
            }
            catch (Exception e)
            {
                Failed(part, e);
                return false;
            }
            finally
            {
                Watchdog.Leave();
            }
        }

        // (With its argument passed, not captured: no closure made each frame.)
        private bool Guard<T>(string part, Action<T> action, T argument)
        {
            Watchdog.Enter(part);
            try
            {
                action(argument);
                return true;
            }
            catch (Exception e)
            {
                Failed(part, e);
                return false;
            }
            finally
            {
                Watchdog.Leave();
            }
        }

        private void Failed(string part, Exception e)
        {
            float now = UnityEngine.Time.unscaledTime;
            string error = e.ToString();
            if (!_errors.TryGetValue(part, out var last) || last.Error != error)
            {
                if (last.Repeats > 0)
                    Plugin.Log.LogError($"{part}: the error before came {last.Repeats} more time{(last.Repeats == 1 ? "" : "s")}.");
                _errors[part] = (error, 0, now);
                Plugin.Log.LogError($"{part}: {e}");
            }
            else if (now - last.LoggedAt >= RepeatLogSeconds)
            {
                _errors[part] = (error, 0, now);
                Plugin.Log.LogError($"{part}: the same error {last.Repeats + 1} more time{(last.Repeats == 0 ? "" : "s")} since it was logged.");
            }
            else
            {
                _errors[part] = (error, last.Repeats + 1, last.LoggedAt);
            }
        }
    }
}
