using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Units;
using DynamicCampaignMod.UI;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicCampaignMod.Game.Session
{
    // A running campaign: our simulation, shown on the game's own campaign map screen (build scene 5,
    // CampaignMain + CampaignViewModel). Of the game's campaign engine only the map, the bases (cities,
    // ports, airports) and group display are used; its spawning, movement, missions, objectives, patrols
    // and traffic are not.
    internal static class CampaignSession
    {
        private const int CampaignSceneIndex = 5;

        public static bool Active { get; private set; }
        public static CampaignSim Sim { get; private set; }
        public static MapMirror Mirror { get; private set; }
        public static CampaignUI UI { get; private set; }
        // Folder of the generated game files (campaign engine data, battle missions).
        public static string Folder { get; private set; }

        private const int BattleSceneIndex = 2;

        private static CampaignDefinition _definition;
        private static string _campaignIni;
        private static bool _leavingForBattle;
        // The scene that was active before the campaign scene took over (the menus' scene).
        private static Scene _sceneBeforeCampaign;
        // The game's own campaign save path before ours was set (put back when the campaign closes: 0.22).
        private static string _gameCampaignPath;
        private static bool _gameCampaignPathKept;

        // The sea routes of the campaign's map (the heightmap read into a grid: half a second), kept for loading saves.
        private static NavGrid _nav;
        private static CampaignDefinition _navOf;
        private static string _geometry;
        // (0.23) The game's detailed seabed round each battle (Core/Geo/Seabed), its windows kept with the grid.
        private static SeabedFiles _seabed;

        // ((Rework M1d) The heightmap the Career setup screen draws its starts' map from: the campaign's grid, kept for its start.)
        internal static Heightmap HeightsFor(CampaignDefinition definition) => NavFor(definition).Heights;

        // ((M1d) Whether that grid is read already (else the setup screen says "Drawing the map..." first).)
        internal static bool HeightsReady(CampaignDefinition definition) =>
            _nav != null && ReferenceEquals(_navOf, definition) && _geometry == MapCompatibility.Navigation(definition);

        private static NavGrid NavFor(CampaignDefinition definition)
        {
            // ((Rework F3) The sector bake checked against this heightmap too: Core/Sim/SectorMap.HeightmapFile.)
            Core.Sim.SectorMap.HeightmapFile = GameFiles.HeightmapPath();
            if (!HeightsReady(definition))
            {
                NavGrid nav = new NavGrid(Heightmap.Load(definition.bounds, GameFiles.HeightmapPath()).Carve(definition.straits), definition.bounds);
                var seabed = new SeabedFiles(GameFiles.TerrainFolder(), p => nav.DepthM(p));
                _geometry = MapCompatibility.Navigation(definition);
                _navOf = definition;
                _seabed = seabed;
                _nav = nav;
            }
            return _nav;
        }

        // Real time for the simulation's frame budget (CampaignSim.FrameBudgetSeconds, 0.22).
        private static readonly Stopwatch Wall = Stopwatch.StartNew();
        private static double WallSeconds() => Wall.Elapsed.TotalSeconds;

        // A new campaign just made (Start), not a save loaded nor back from a battle: the UI opens it paused, with the opening
        // SITREP (CampaignUI, once; 0.21.1).
        public static bool Fresh;
        public static bool GuestDisplay { get; private set; }

        internal static Scene CampaignScene => SceneManager.GetSceneByBuildIndex(CampaignSceneIndex);
        internal static bool InCampaignScene => SceneManager.GetSceneByBuildIndex(CampaignSceneIndex).isLoaded;
        // Only abandon a blank screen installed by this guest. A native menu,
        // replacement campaign or pending tactical load must keep ownership.
        private static WeakReference<BlankMenuView> _guestBlank;
        private static void InstallBlank(bool guest)
        {
            var blank = new BlankMenuView();
            _guestBlank = guest ? new WeakReference<BlankMenuView>(blank) : null;
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = blank;
        }

        internal static bool GuestBlank => _guestBlank != null && _guestBlank.TryGetTarget(out var blank) &&
            Singleton<MenuSystemViewModel>.InstanceExists() &&
            ReferenceEquals(Singleton<MenuSystemViewModel>.Instance.CurrentWindow, blank);

        internal static void RestoreGuestMenu()
        {
            if (!GuestBlank || Sim != null || Active || Loading || Interrupted || InCampaignScene ||
                SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded) return;
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new MainMenuView();
            if (Singleton<InputHandler>.InstanceExists()) Singleton<InputHandler>.Instance.menuOpen = true;
            _guestBlank = null;
        }

        internal static bool MainMenu => Singleton<MenuSystemViewModel>.InstanceExists() &&
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MainMenuView;

        internal static void Display(CampaignDefinition definition, MapClient guest, GuestProjection projection,
            Action<MapRequest> submit, Func<bool> stillOwned, Action<string> done)
        {
            if (_underLoadScreen || Interrupted || Sim != null) { done("Wait for the campaign menu."); return; }
            UnderLoadScreen(() =>
            {
                try
                {
                    if (!stillOwned() || Active || Sim != null || InCampaignScene || Interrupted)
                        return "Return to the main menu and accept a new invitation.";
                    var view = guest.Frame;
                    if (view == null || guest.Frozen || view.Campaign != definition.Id) return "Connection interrupted.";
                    UnitCatalog.Forget();
                    var nav = NavFor(definition);
                    var catalog = new UnitCatalog(definition.start.Year, definition.airWings, definition.values,
                        definition.loadouts, definition.loadoutDates);
                    var state = MapBriefing.GuestState(definition, catalog, view);
                    var display = new CampaignSim(state, nav, catalog)
                    {
                        GuestView = true, RemoteSeat = guest, SubmitOrder = submit
                    };
                    GuestProjection.UseDirectCommand(display);
                    projection.Apply(display, view);
                    _definition = definition;
                    Folder = Path.Combine(GameFiles.CampaignFolder(definition.Id), "guest");
                    Directory.CreateDirectory(Folder);
                    _campaignIni = TriassicCampaignFiles.Write(definition, nav, Folder, view.Side);
                    Fresh = false;
                    GuestDisplay = true;
                    Sim = display;
                    return null;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Guest map setup failed: " + e.GetType().Name);
                    return "The guest map could not start. Check the local campaign files.";
                }
            }, LoadActions(), done, closesMenu: true, LoadAttempt.Purpose.Join);
        }

        // A new campaign with the start screen's choices. (Made under the game's load screen (UnderLoadScreen): `done` is told
        // null once it is made, else why it can't start, as a sentence (the setup screen shows it).)
        public static void Start(CampaignDefinition definition, StartOptions options, Action<string> done, bool shared = false) =>
            UnderLoadScreen(() =>
            {
                try
                {
                    Make(definition, options, shared);
                    return null;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Starting the campaign: {e}");
                    return $"The campaign can't start: {e.Message}";
                }
            }, LoadActions(), done, closesMenu: false, LoadAttempt.Purpose.New);

        // The start screen's START and CONTINUE: the game's load screen up first and the campaign made in its first step (until
        // then in the click: the menu stood frozen with its button pressed for up to 1.5 s, the load screen after). `make` gives null once
        // the campaign is made, else why not; refused, the steps after it do nothing and the menu's page, only replaced once the campaign
        // is made, comes back as the load screen ends. `done` is told either way, in that first step. `closesMenu`: the game's menu marked
        // closed as the page goes (as a save loaded always did; a new start never did). (The page stays clickable until that first step,
        // a few frames into the load screen: a second START, CONTINUE or Load meanwhile is ignored, until the load screen has ended.)
        private static void UnderLoadScreen(Func<string> make, List<LoadAction> then, Action<string> done, bool closesMenu, LoadAttempt.Purpose purpose)
        {
            if (Interrupted) { done?.Invoke("Return to the menu before loading another campaign."); return; }
            if (_underLoadScreen)
            {
                Plugin.Log.LogInfo("A campaign is already being made under the load screen: the click is ignored.");
                return;
            }
            var original = Sim;
            string Refusal()
            {
                if (purpose == LoadAttempt.Purpose.Join) return null;
                if (original != Sim) return "The campaign changed. Please select it again.";
                return SharedRecovery.MenuRefusal(Sim, GuestDisplay, UI?.PreparingCheckpoint == true);
            }
            if (Refusal() is string blocked) { done?.Invoke(blocked); return; }
            bool made = false, told = false;
            void Tell(string issue)
            {
                if (told) return;
                told = true;
                done?.Invoke(issue);
            }
            var actions = new List<LoadAction> { new LoadAction(30000, "LoadCampaignData", Making(() => Refusal() ?? make(), ok => made = ok, Tell, closesMenu)) };
            foreach (LoadAction action in then)
                actions.Add(new LoadAction(action.priority, action.description, OnlyIf(() => made, action), action.numberOfSubSteps));
            const string failure = "The campaign loader did not start. Please try again.";
            try { StartLoad(actions, () => Tell(failure), purpose); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Campaign screen unavailable: " + e.GetType().Name);
                Tell(failure);
            }
        }

        private static LoadAttempt _load;
        private static float _scheduled;
        private static bool _loadStepFailed;
        internal static bool Interrupted { get; private set; }
        private static LoadAttempt.Purpose _interruptedLoad;
        internal static string LoadGuidance => LoadAttempt.Guidance(_interruptedLoad);
        internal static void InterruptedTransition(LoadAttempt.Purpose purpose)
        {
            _interruptedLoad = purpose;
            Interrupted = true;
        }

        // One owner for the loading screen and its separate queued actions.
        // Nothing destructive happens until the first owned action actually runs.
        private static void StartLoad(List<LoadAction> actions, Action refused, LoadAttempt.Purpose purpose)
        {
            bool savedReturn = purpose == LoadAttempt.Purpose.SavedReturn;
            if (_underLoadScreen || Interrupted) throw new InvalidOperationException("A campaign is already loading.");
            var scenes = Singleton<BackgroundSceneController>.Instance;
            var screen = Singleton<LoadScreen>.Instance;
            if (scenes == null || screen == null) throw new InvalidOperationException("The load screen is unavailable.");
            var attempt = new LoadAttempt(ok =>
            {
                bool started = _load.Started;
                bool declined = _load.Refused;
                _load = null;
                _underLoadScreen = false;
                if (savedReturn && started) Battle.BattleSession.RetireDebrief();
                if (!started) refused?.Invoke();
                else if (!ok && !declined) InterruptedTransition(purpose);
                else if (ok && !_loadStepFailed && Sim?.Recovery.Restoring != null)
                {
                    Saves.ReleaseCheckpoint(Sim.Recovery.Restoring);
                    Sim.Recovery.Restoring = null;
                }
            });
            var guarded = new List<LoadAction>(actions.Count);
            foreach (var action in actions)
            {
                bool first = guarded.Count == 0;
                guarded.Add(new LoadAction(action.priority, action.description,
                    OnlyIf(() => attempt.Current && !_loadStepFailed && (!first || attempt.Begin()), action, attempt), action.numberOfSubSteps));
            }
            _load = attempt;
            if (savedReturn) attempt.Expect(Sim);
            _scheduled = Time.realtimeSinceStartup;
            _loadStepFailed = false;
            _underLoadScreen = true;
            try
            {
                scenes.loadActions = guarded;
                var handle = scenes.StartCoroutine(attempt.Watch(screen.ExecuteLoadScreen(guarded)));
                attempt.Scheduled(handle != null);
            }
            catch
            {
                attempt.Finish(false);
                if (attempt.Started) throw;
            }
        }

        internal static void CheckLoadStart()
        {
            // This watchdog can retire a queued screen, never a slow scene load.
            if (_load != null && !_load.Started && Time.realtimeSinceStartup - _scheduled > 30)
                _load.Finish(false);
        }

        internal static void LeaveInterruptedLoad()
        {
            if (!Interrupted) return;
            if (SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded) return;
            _leavingForBattle = false;
            if (InCampaignScene) EndCampaign();
            else
            {
                CloseLeftBehind();
                Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new MainMenuView();
            }
            Interrupted = false;
            _interruptedLoad = LoadAttempt.Purpose.Load;
        }

        private static bool _underLoadScreen;

        internal static bool Loading => _underLoadScreen;
        internal static bool GuestMissionReady => Singleton<SceneCreator>.InstanceExists() && Singleton<SceneCreator>.Instance.IsLoadingDone;

        // Retire a failed schedule before offering a restart. Unity can retain either
        // iterator when StartCoroutine throws, so both check the same generation.
        internal sealed class GuestExit
        {
            private readonly Scene _scene = SceneManager.GetSceneByBuildIndex(BattleSceneIndex);
            private readonly MissionManager _mission = Singleton<MissionManager>.Instance;
            private readonly BattleParty.Cleanup _cleanup = new BattleParty.Cleanup();
            private int _scheduled;
            private float _scheduledAt;
            internal void CheckStart()
            {
                if (_cleanup.WaitingToStart && Time.realtimeSinceStartup - _scheduledAt >= 30) CancelScheduled();
            }
            private bool _retried;
            private AsyncOperation _retry;

            internal bool Failed { get; private set; }
            internal bool Retrying => _retry != null && !_retry.isDone;
            private bool SameScene => !Active && Sim == null && _scene.isLoaded &&
                _scene.handle == SceneManager.GetSceneByBuildIndex(BattleSceneIndex).handle &&
                Singleton<MissionManager>.InstanceExists() && ReferenceEquals(Singleton<MissionManager>.Instance, _mission);
            private bool SameMission => SameScene && _mission.MissionEnded;

            internal void Begin()
            {
                if (!SameScene || _mission.MissionEnded) { Failed = true; return; }
                try
                {
                    _mission.BeginAcceptedExit();
                    if (!SameMission) { Failed = true; return; }
                    InstallBlank(guest: true);
                    if (SameMission) Schedule();
                    else Failed = true;
                }
                catch (Exception) { Failed = true; }
            }
            internal bool CanRetry => Failed && !_underLoadScreen && SameMission &&
                (_cleanup.CanRestart && GuestMissionReady ||
                 _cleanup.Completed && !_retried);

            private IEnumerator Unload(int generation)
            {
                if (!SameMission || !_cleanup.Start(generation)) yield break;
                bool complete = false;
                try
                {
                    var work = MissionManager.DoUnload();
                    try
                    {
                        while (_cleanup.Current(generation) && work.MoveNext()) yield return work.Current;
                    }
                    finally { (work as IDisposable)?.Dispose(); }
                    complete = true;
                }
                finally
                {
                    _cleanup.End(generation, complete);
                }
            }

            internal void Schedule()
            {
                int generation = _scheduled = _cleanup.Schedule();
                _scheduledAt = Time.realtimeSinceStartup;
                Failed = false;
                _underLoadScreen = true;
                try
                {
                    var scenes = Singleton<BackgroundSceneController>.Instance;
                    var actions = new List<LoadAction> { new LoadAction(20000, "UnloadMission", Unload(generation)) };
                    scenes.loadActions = actions;
                    var handle = scenes.StartCoroutine(Watch(Singleton<LoadScreen>.Instance.ExecuteLoadScreen(actions), generation));
                    // Unity can also return null after synchronous completion. Only
                    // retire a still-pending generation whose iterator never ran.
                    if (_cleanup.NeverStarted(generation, handle != null)) Finish(generation);
                }
                catch (Exception) { Finish(generation); }
            }

            private IEnumerator Watch(IEnumerator run, int generation)
            {
                if (!_cleanup.EnterWatch(generation)) yield break;
                try
                {
                    while (_cleanup.Current(generation) && run.MoveNext()) yield return run.Current;
                }
                finally { Finish(generation); }
            }

            private void Finish(int generation)
            {
                if (!_cleanup.Retire(generation)) return;
                _underLoadScreen = false;
                Failed = !_cleanup.Completed || _scene.isLoaded;
            }

            internal void CancelScheduled()
            {
                if (!Failed && _cleanup.WaitingToStart) Finish(_scheduled);
            }

            internal void Retry()
            {
                if (!CanRetry) return;
                if (_cleanup.CanRestart)
                {
                    Schedule();
                    return;
                }
                // After native cleanup, only retry removal of this exact scene.
                _retried = true;
                try { _retry = SceneManager.UnloadSceneAsync(_scene); }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning("Guest scene removal failed: " + e.GetType().Name);
                }
            }
        }

        // The host has already settled this encounter. Never interrupt a loading mission.
        internal static GuestExit ReserveGuestExit(GuestMission owner, BattleParty party, MapFrame frame)
        {
            if (_underLoadScreen || Sim != null || Active || !SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded ||
                !GuestMissionReady ||
                !Singleton<MissionManager>.InstanceExists() || Singleton<MissionManager>.Instance.MissionEnded ||
                !Singleton<BackgroundSceneController>.InstanceExists() || !Singleton<LoadScreen>.InstanceExists() ||
                !Singleton<MenuSystemViewModel>.InstanceExists()) return null;

            var scene = SceneManager.GetSceneByBuildIndex(BattleSceneIndex);
            return owner?.BeginExit(party, frame, scene.handle, Singleton<MissionManager>.Instance) == true
                ? new GuestExit() : null;
        }

        private static IEnumerator Making(Func<string> make, Action<bool> made, Action<string> done, bool closesMenu)
        {
            string refused;
            try
            {
                refused = make();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Campaign load step LoadCampaignData failed: {e}");
                refused = $"The campaign can't be made: {e.Message}";
            }
            if (refused != null) _load?.Refuse();
            else _load?.Expect(_load.Prepared ?? Sim);
            made(refused == null);
            if (refused == null)
            {
                InstallBlank(GuestDisplay);
                if (closesMenu)
                    Singleton<InputHandler>.Instance.menuOpen = false;
            }
            try
            {
                done?.Invoke(refused);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Campaign load step LoadCampaignData, telling the menu: {e}");
            }
            yield return null;
        }

        private static IEnumerator OnlyIf(Func<bool> go, LoadAction action, LoadAttempt attempt = null)
        {
            if (!go())
                yield break;
            IEnumerator steps = action.GetEnumerator();
            while ((attempt == null || attempt.Current) && steps.MoveNext())
                yield return steps.Current;
        }

        // The campaign made from the start screen's choices (Start, under the load screen). Throws, saying why, when it can't start.
        private static void Make(CampaignDefinition definition, StartOptions options, bool shared)
        {
            var timer = Stopwatch.StartNew();
            if (shared && SharedCampaign.HostRequirements(definition) is string reason)
                throw new InvalidOperationException(reason);
            UnitCatalog.Forget();
            NavGrid nav = NavFor(definition);
            var catalog = new UnitCatalog(definition.start.Year, definition.airWings, definition.values, definition.loadouts, definition.loadoutDates);
            // (Rework B1: a new draw each game) A new game's own seed for the AI's group templates (saved with it).
            // (A copy: the start screen's choices are kept for another start, which draws its own.)
            options = new StartOptions
            {
                PlayerSideId = options.PlayerSideId, Difficulty = options.Difficulty,
                GroupSeed = options.GroupSeed != 0 ? options.GroupSeed : new System.Random().Next(1, int.MaxValue),
                // (Rework D1: new games use war will only) A new campaign is always on the new rules (war will);
                // the classic (conquest) only an older save's, as it was saved.
                NewRules = true,
                // ((Rework M1d) The start and setup screens' choices: the mode (until M1d this copy dropped it: every start was Theatre
                // Commander), the player's commander, Theatre Commander's preset, the Career start.)
                Mode = options.Mode, Commander = options.Commander, Preset = options.Preset,
                CareerStartId = options.CareerStartId, CareerNation = options.CareerNation, CareerPick = options.CareerPick,
            };
            CampaignState state = StateFactory.Create(definition, catalog, options);
            RefuseUnknownUnits(definition, state);
            var sim = new CampaignSim(state, nav, catalog) { WallClock = WallSeconds };
            sim.Battles.Seabed = _seabed;
            // ((Rework M1d) The Career start taken (its task force or air base, the post, one "You take command"), or Theatre Commander's
            // preset applied, before the campaign is the session's: refused, it doesn't start and the setup screen says why.)
            if (Core.Sim.GameStart.Apply(sim, options) is string refused)
                throw new InvalidOperationException(refused);
            // Ships campaign.json names that the game has no hull of (USS Midway on purpose; else a typo, most likely).
            // ((Rework A4) Not the real hulls our lists give, hull_names.json: Sim/HullNames.) (One line for them all,
            // their count and the first few; each at the debug level.)
            // (Nor the planned ones: campaign.json's "standIns", and an ally's ship on another navy's class (her flag not the class's
            // Default's: Hold the Gap's 48), which the game has no hull of by design. What is left is worth a look.)
            List<string> renamedShips = sim.State.TaskForces.SelectMany(t => t.Ships).Where(s => s.Renamed
                         && !(definition.hullNames?.For(s.UnitIni, null) is List<string> ours && ours.Any(n => HullNames.Same(n, s.Name)))
                         && !HullNames.StandIn(definition, s)
                         && !(s.Nation != null && catalog.Ship(s.UnitIni).Flags.Where(f => f.Variant == "Default").Select(f => f.Nation).FirstOrDefault() is string home && home != s.Nation))
                .Select(s => $"{s.Name} ({s.UnitIni})").ToList();
            if (HullNames.RenamedSummary(renamedShips) is string renamedLine)
                Plugin.Log.LogWarning(renamedLine);
            foreach (string renamed in renamedShips)
                Plugin.Log.LogDebug($"campaign.json names {renamed}: the game has no hull of that name; it sails as its class's default hull under that name.");
            sim.Open();
            Prepare(definition, sim);
            // Install the shared role before menu callbacks can release art
            // or throw. A failed setup must not publish a half-made simulation.
            if (shared) SharedCampaign.HostScreen(sim);
            Battle.BattleSession.Reset();
            Sim = sim;
            Fresh = true;
            ClearBattles();
            Saves.Reset();
            Plugin.Log.LogInfo($"Starting '{definition.name}' ({definition.Id}) as {Sim.State.PlayerSideId} ({Sim.State.Mode}{(Sim.State.CareerStartId != null ? $" from {Sim.State.CareerStartId} as {Sim.State.CareerNation}" : "")}, {Sim.State.Difficulty}, {(Sim.State.NewRules ? "new rules" : "classic rules")}): nav grid {nav.Cols}x{nav.Rows}, game files in {Folder} ({timer.ElapsedMilliseconds} ms).");
            // ((Custom weapons, CS-rules R1, R2) What reading the classes' magazines, launchers and prices cost the start.)
            Plugin.Log.LogInfo(catalog.StoresLine());
            // (Dozens of lines: only with the verbose log, 0.22.)
            if (ModOptions.Current.VerboseLog)
                LogStores(catalog);
            // ((Rework H1) The land fronts' cells and divisions, and the time cutting the cells took.)
            if (Sim.Fronts.Summary() is string fronts && fronts.Length > 0)
                Plugin.Log.LogInfo($"'{definition.name}' {fronts}.");
            LogLand(definition, Sim);
            foreach (string warning in Sim.Fronts.Warnings)
                Plugin.Log.LogWarning($"Land front: {warning}");
        }

        // ((Rework H1b) The whole map's land cells: their count by side, load time and memory, or why they couldn't be read.)
        private static void LogLand(CampaignDefinition definition, CampaignSim sim)
        {
            if (sim.Land != null)
                Plugin.Log.LogInfo($"'{definition.name}' {sim.Land.Summary()}.");
            foreach (string warning in sim.LandWarnings)
                Plugin.Log.LogWarning($"Land map: {warning}");
            // ((Rework P6, A1) What loading left out of the game master's lists.)
            foreach (string note in definition.LoadNotes)
                Plugin.Log.LogWarning($"campaign.json: {note}");
        }

        // The units a campaign or a save needs that the game doesn't have (0.22, after a game update renaming one, or a modded
        // unit gone): refused with their list, rather than ships of 16 kn with nothing aboard and no symbol, written into
        // battles as types the game can't load.
        private static void RefuseUnknownUnits(CampaignDefinition definition, CampaignState state)
        {
            IEnumerable<string> units = state.TaskForces.SelectMany(t => t.Ships).Select(s => s.UnitIni)
                .Concat(state.DepotEscorts.Values.SelectMany(e => e).Select(s => s.UnitIni))
                .Concat(state.Squadrons.SelectMany(s => s.Airframes).Select(a => a.UnitIni))
                .Concat(state.Flights.Select(f => f.UnitIni))
                .Concat(state.BuildOrders.Where(o => !o.Ground).Select(o => o.UnitIni))
                .Concat(definition.catalogue.Where(c => !c.ground).Select(c => c.unit));
            // ((Rework I4) The battle ashore's vehicles (Core/Data/PortAssaultTables), against this game's units: any it lacks logged, not refused;
            // the tests check them on the game's files.)
            foreach (string problem in PortAssaultTables.Problems(u => UnitCatalog.Unknown(new[] { u }).Count == 0 ? new[] { u } : null))
                Plugin.Log.LogError($"The battle ashore's tables: {problem}.");
            List<string> unknown = UnitCatalog.Unknown(units);
            if (unknown.Count == 0)
                return;
            Plugin.Log.LogError($"'{definition.name}' needs units this game doesn't have: {string.Join(", ", unknown)}.");
            throw new InvalidOperationException($"this game has no {string.Join(", ", unknown.Take(6))}{(unknown.Count > 6 ? $" and {unknown.Count - 6} more" : "")} "
                                                + "(a game update or a mod missing?). See the log.");
        }

        // A saved campaign (Saves), from the menus (the start screen's Continue) or from a running campaign (its map taken
        // down first, as for a battle, then the saved state brought up on a fresh one). Its opening moves are not made again.
        // The loaded campaign is made before anything is taken down: if that throws, the caller says why and the campaign
        // running (or the start screen) stays as it was.
        public static void Load(CampaignDefinition definition, CampaignState state, SaveEntry restoring = null)
        {
            if (GuestDisplay || Loading || Interrupted)
                throw new InvalidOperationException("Wait for the campaign map before loading another save.");
            if (UI?.PreparingCheckpoint == true) throw new InvalidOperationException("A battle is about to start.");
            if (Sim?.Recovery.ReplacementRefusal(restoring) is string blocked) throw new InvalidOperationException(blocked);
            bool running = Active;
            bool shared = running && (SharedRecovery.OwnsCampaign(Sim) || Battle.BattleSession.NeedsRecovery(Sim));
            CampaignSim loaded = MakeLoaded(definition, state);
            if (shared)
            {
                SharedRecovery.RestoreHost(loaded);
                loaded.Recovery.Restoring = restoring;
            }
            var original = Sim;
            var actions = new List<LoadAction>();
            IEnumerator Leave()
            {
                if (Sim != original || !Active || GuestDisplay || Sim?.Recovery.ReplacementRefusal(restoring) != null ||
                    UI?.PreparingCheckpoint == true)
                {
                    _load?.Refuse();
                    _load?.Finish(false);
                    GameAlerts.Raise("Campaign changed. Review it before loading.");
                    yield break;
                }
                if (shared) SharedCampaign.LeaveForReload();
                Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new BlankMenuView();
                Singleton<InputHandler>.Instance.menuOpen = false;
                var unload = LeaveForBattle(battle: false);
                bool left = false;
                try
                {
                    while (unload.MoveNext()) yield return unload.Current;
                    left = true;
                }
                finally
                {
                    if (!left) { Interrupted = true; _load?.Finish(false); }
                }
                if (SceneManager.GetSceneByBuildIndex(CampaignSceneIndex).isLoaded || Active)
                {
                    Interrupted = true;
                    _load?.Finish(false);
                }
            }
            if (running) actions.Add(new LoadAction(20000, "Leaving the campaign map", Leave()));
            actions.Add(Loaded(definition, () => loaded));
            actions.AddRange(LoadActions());
            bool refused = false;
            StartLoad(actions, () =>
            {
                refused = true;
                if (Sim == original && Active) GameAlerts.Raise("The map could not reload. Retry or exit without saving.");
            }, shared ? LoadAttempt.Purpose.HostSaved : LoadAttempt.Purpose.Load);
            if (refused) throw new InvalidOperationException("The load screen did not start. Please try again.");
        }

        // (The start screen's CONTINUE and its All saves page's Load: a save loaded under the game's load screen (UnderLoadScreen). `make` reads the save to
        // load and makes its simulation (MakeLoaded), giving null once it is made, else why not; `done` is told as Start's.)
        public static void Continue(CampaignDefinition definition, Func<string> make, Action<string> done, bool shared = false)
        {
            var actions = new List<LoadAction> { Loaded(definition, () => _load.Prepared) };
            actions.AddRange(LoadActions());
            UnderLoadScreen(make, actions, done, closesMenu: true, shared ? LoadAttempt.Purpose.HostSaved : LoadAttempt.Purpose.Load);
        }

        // A save's state made into the campaign's simulation, not yet the session's (Load; Continue's own: kept for its next step). Throws,
        // saying why, when it can't be (units this game doesn't have).
        public static CampaignSim MakeLoaded(CampaignDefinition definition, CampaignState state, bool forContinue = false)
        {
            RefuseUnknownUnits(definition, state);
            var loaded = new CampaignSim(state, NavFor(definition), new UnitCatalog(definition.start.Year, definition.airWings, definition.values, definition.loadouts, definition.loadoutDates)) { WallClock = WallSeconds };
            loaded.Battles.Seabed = _seabed;
            if (forContinue)
                (_load ?? throw new InvalidOperationException("Missing campaign load.")).Stage(loaded);
            return loaded;
        }

        // The loaded simulation made the session's, in the load screen's step after the map is down (when one was up).
        private static LoadAction Loaded(CampaignDefinition definition, Func<CampaignSim> made)
        {
            // (Named by one of the game's own loading keys, as the steps after it are.)
            return new LoadAction(15000, "LoadCampaignData", Step("LoadSavedCampaign", () =>
            {
                CampaignSim loaded = made();
                _load?.Expect(loaded);
                Battle.BattleSession.Reset();
                UnitCatalog.Forget();
                CampaignState state = loaded.State;
                Sim = loaded;
                if (loaded.State.Command?.HumanOnly == true) SharedCampaign.HostScreen(loaded);
                Fresh = false;
                Prepare(definition, loaded);
                ClearBattles();
                Saves.Reset();
                Plugin.Log.LogInfo($"Loaded '{definition.name}' as {state.PlayerSideId}, {state.Now:yyyy-MM-dd HH:mm}Z.");
                // ((Custom weapons) The classes read so far for the save: their magazines, launchers and prices.)
                if (loaded.Catalog is UnitCatalog units)
                    Plugin.Log.LogInfo(units.StoresLine());
                // ((Rework H1) Its land fronts, if it has any: a new campaign's only.)
                if (loaded.Fronts.Summary() is string fronts && fronts.Length > 0)
                    Plugin.Log.LogInfo($"'{definition.name}' {fronts}.");
                foreach (string warning in loaded.Fronts.Warnings)
                    Plugin.Log.LogWarning($"Land front: {warning}");
                LogLand(definition, loaded);
            }));
        }

        // The campaign's game files (its map's cities and groups for the game's campaign screen) for the side played.
        private static void Prepare(CampaignDefinition definition, CampaignSim campaign)
        {
            var folder = GameFiles.CampaignFolder(definition.Id);
            var ini = TriassicCampaignFiles.Write(definition, NavFor(definition), folder, campaign.State.PlayerSideId);
            _definition = definition;
            Folder = folder;
            _campaignIni = ini;
        }

        // The battles' mission files of earlier sessions (0.22: kept for ever). Each battle writes its own again.
        private static void ClearBattles()
        {
            try
            {
                string battles = Path.Combine(Folder, "battles");
                if (Directory.Exists(battles))
                    Directory.Delete(battles, recursive: true);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Old battle files not cleared: {e.Message}");
            }
        }

        public static CampaignDefinition Definition => _definition;

        // (0.25, Battle AI overhaul, package G) A Battle AI test battle (Game/Battle/AiTestBattles) is fought on a copy of the campaign
        // (Core/Sim/TestBattles.Copy): while it runs Sim is the copy, so that everything the battle reads or writes is the copy's; the
        // campaign's own simulation is kept here untouched and put back as the test ends, however it ends (EndTest: the debrief's exit,
        // the battle dropped, a new campaign or a save loaded).
        private static CampaignSim _keptForTest;
        public static bool Testing => _keptForTest != null;

        public static void RunTestOn(CampaignSim copy)
        {
            if (_keptForTest == null)
                _keptForTest = Sim;
            Sim = copy;
        }

        public static void EndTest()
        {
            if (_keptForTest == null)
                return;
            Sim = _keptForTest;
            _keptForTest = null;
        }

        // ((Rework G6: the player decides whether to go on or end the game) END THE CAMPAIGN on the end of the
        // war: the game's own Exit (the pause menu's, CampaignMain.ExitCampaign: it saves nothing and deletes nothing, so the saves are kept and
        // Teardown runs as the scene goes), then its main menu in place of the campaign list it leaves up.
        public static void EndCampaign()
        {
            CampaignMain.ExitCampaign();
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new MainMenuView();
        }

        // What each ship type carries and each aircraft loadout takes, as read from the unit files, to check the
        // logistics figures against the game.
        private static void LogStores(UnitCatalog catalog)
        {
            foreach (string type in Sim.State.TaskForces.SelectMany(t => t.Ships).Select(s => s.UnitIni).Distinct().OrderBy(t => t))
            {
                ShipSpec spec = catalog.Ship(type);
                string fuel = spec.Nuclear ? "nuclear" : $"{spec.FuelT:0} t for {spec.EnduranceNm:0} nm";
                Plugin.Log.LogInfo($"Stores {type} (loadout {spec.DefaultLoadout}{(spec.Loadouts.Count > 1 ? " of " + string.Join("/", spec.Loadouts.Select(l => l.Year > 0 ? $"{l.Name} {l.Year}" : l.Name)) : "")}, {fuel}, {spec.Hulls.Count} named hulls): " +
                                   string.Join(", ", spec.Ammo.Select(a => $"{a.Value} {a.Key}")));
            }
            foreach (string type in Sim.State.Squadrons.SelectMany(s => s.Airframes).Select(a => a.UnitIni).Distinct().OrderBy(t => t))
                foreach (LoadoutSpec loadout in catalog.Aircraft(type).Loadouts)
                    Plugin.Log.LogInfo($"Loadout {type} {loadout.Name} ({loadout.FuelKg:0} kg fuel): " + string.Join(", ", loadout.Weapons.Select(w => $"{w.Value} {w.Key}")));
        }

        // Back from a battle: the same campaign state on a freshly loaded campaign map (after `actions` that
        // unload the battle). (0.25) `where` the battle was: the autosave after it, once the map is up (Saves.AfterBattle);
        // null: none (its result wasn't read).
        public static void AddResumeActions(List<LoadAction> actions, GeoPoint battleArea, string where) =>
            actions.AddRange(LoadActions(battleArea, afterBattle: where));

        // The shared result has already been read back from disk. Keep this
        // handoff separate from settlement and never queue another autosave.
        internal static void ResumeSavedBattle(GeoPoint center, BattleReturn debrief, Action beforeUnload, Action refused)
        {
            var owner = Sim;
            var scene = SceneManager.GetSceneByBuildIndex(BattleSceneIndex);
            var mission = Singleton<MissionManager>.Instance;
            IEnumerator Unload()
            {
                if (!debrief.Mission(Sim, scene.handle, mission) || owner != Sim || !scene.isLoaded || scene.handle != SceneManager.GetSceneByBuildIndex(BattleSceneIndex).handle ||
                    !Singleton<MissionManager>.InstanceExists() || !ReferenceEquals(mission, Singleton<MissionManager>.Instance))
                {
                    _loadStepFailed = true;
                    yield break;
                }
                beforeUnload();
                bool complete = false;
                try
                {
                    if (!mission.MissionEnded) mission.BeginAcceptedExit();
                    Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new BlankMenuView();
                    var work = MissionManager.DoUnload();
                    try { while (work.MoveNext()) yield return work.Current; }
                    finally { (work as IDisposable)?.Dispose(); }
                    // DoUnload can return while Unity is still removing the scene.
                    float until = Time.realtimeSinceStartup + 30;
                    while (scene.isLoaded && Time.realtimeSinceStartup < until) yield return null;
                    complete = !scene.isLoaded && !SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded && owner == Sim;
                }
                finally
                {
                    if (!complete) _loadStepFailed = true;
                }
            }
            var actions = new List<LoadAction> { new LoadAction(20000, "UnloadMission", Unload()) };
            AddResumeActions(actions, center, null);
            StartLoad(actions, refused, LoadAttempt.Purpose.SavedReturn);
        }

        // Load step before a battle: take the campaign map down (its scene, its singletons and our UI go with it),
        // keeping the campaign state, and leave the game as the menus leave it for a mission: the scene that was
        // active before the campaign active again, the shared ResourceLoader back in it. (The mission loader
        // creates or finds SceneCreator and TerrainManager in the active scene when it starts; left in the
        // campaign scene they were destroyed with it and the load waited for them forever.)
        public static IEnumerator LeaveForBattle(bool battle = true)
        {
            // (Not for a battle: a save loaded over the running campaign, which closes.)
            _leavingForBattle = battle;
            try
            {
                UI?.Detach();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Taking the campaign's UI down: {e}");
            }
            UI = null;
            Scene campaign = SceneManager.GetSceneByBuildIndex(CampaignSceneIndex);
            if (_sceneBeforeCampaign.IsValid() && _sceneBeforeCampaign.isLoaded)
            {
                if (Singleton<ResourceLoader>.InstanceExists() && Singleton<ResourceLoader>.Instance.gameObject.scene == campaign
                    && Singleton<ResourceLoader>.Instance.transform.parent == null)
                    SceneManager.MoveGameObjectToScene(Singleton<ResourceLoader>.Instance.gameObject, _sceneBeforeCampaign);
                SceneManager.SetActiveScene(_sceneBeforeCampaign);
            }
            AsyncOperation unload = SceneManager.UnloadSceneAsync(CampaignSceneIndex);
            while (unload != null && !unload.isDone)
                yield return null;
            Plugin.Log.LogInfo($"Campaign map unloaded; active scene {SceneManager.GetActiveScene().name} ({SceneManager.GetActiveScene().buildIndex}).");
        }

        // Where the map opens: the campaign's view at the start, the battle area when back from a battle. The campaign is
        // running (its driver attached, Active) before its UI is: a part of the UI that fails to come up is logged and the
        // rest comes up without it (0.22: anything failing in one step left a map with no driver and no clock, frozen, and
        // the game's own campaign pause menu, whose Save and Load throw).
        private static List<LoadAction> LoadActions(GeoPoint? center = null, string afterBattle = null)
        {
            return new List<LoadAction>
            {
                new LoadAction(9999, "LoadCampaignAssets", LoadCampaignScene()),
                new LoadAction(7500, "LoadCampaignData", Step("LoadCampaignData", () =>
                {
                    // ((1.0.1) Back from a battle, before the map is built: what other mods left broken, named in the log and the
                    // Messages (BrokenObjectsWatch; never throws).)
                    if (center != null)
                        BrokenObjectsWatch.AfterBattle(Sim?.State);
                    Singleton<CampaignMain>.Instance.Initialise();
                })),
                new LoadAction(5000, "InitialiseCampaign", Step("InitialiseCampaign", () =>
                {
                    CampaignViewModel.Initialise();
                    // (A map model somehow left over from the last map (no longer shown now): freed, then this map's kept to be
                    // freed with it.)
                    ReleaseMapModel();
                    _campaignModel = Singleton<CampaignViewModel>.Instance;
                    _mapModel = _campaignModel.Map;
                    Singleton<CampaignEnvironment>.Instance.Initialise();
                })),
                new LoadAction(2500, "LoadCampaignScenario", Step("LoadCampaignScenario", () =>
                    Singleton<CampaignMain>.Instance.LoadScenario())),
                new LoadAction(0, "FinalisingInitalisation", Step("FinalisingInitalisation", () =>
                {
                    var failed = new List<string>();
                    void Part(string what, Action action)
                    {
                        try
                        {
                            action();
                        }
                        catch (Exception e)
                        {
                            failed.Add(what);
                            Plugin.Log.LogError($"Campaign start, {what}: {e}");
                        }
                    }
                    Part("the map", () =>
                    {
                        TerrainLoader.invalidateDEMChunkCache();
                        CampaignViewModel.LinkMapContents();
                        MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
                        map.Center = GameGeo.Position(center ?? new GeoPoint(_definition.view.lat, _definition.view.lon));
                        map.Zoom = center == null ? 4f : 6f;
                        // ((Globe map, step 1: a total conversion, no more old map; it opens
                        // where the flat map opened) The globe opens at this centre and zoom, the game's own limits clamping it; only a campaign
                        // with no "view" of its own gets its theatre framed as the globe is made (UI/Map/GlobeMap, Core/Geo/GlobeFraming); back
                        // from a battle, the battle area as ever.)
                        DynamicCampaignMod.UI.Map.GlobeMap.FrameTheatre = DynamicCampaignMod.Core.Geo.GlobeFraming.FramesTheatre(backFromBattle: center != null, viewAuthored: _definition.ViewAuthored);
                    });
                    // The campaign runs first: driver, game updates, clock.
                    Part("the driver", CampaignDriver.Attach);
                    Part("the game's updates", () => Singleton<CampaignMain>.Instance.AllowUpdating());
                    Part("the clock", () =>
                    {
                        GameTime.OnStart(isDynamicCampaign: true);
                        GameClock.StartPaused();
                    });
                    bool driverReady = failed.Count == 0;
                    Active = true;
                    Part("the time controls", () =>
                    {
                        // The campaign's clock, at the campaign's time, in the time controls (CampaignClockPatch).
                        GameClock.Show(Sim.State.Now);
                        Singleton<CampaignViewModel>.Instance.TimeCompression.SetEnvionmentInstance();
                    });
                    bool controlsReady = false;
                    Part("the campaign's screens", () =>
                    {
                        UI = new CampaignUI(Sim, Mirror);
                        UI.Attach(failed);
                        controlsReady = true;
                        // ((Rework M1g) The developer tools' probe (a Debug build): the game's views loaded on the campaign map.)
                        DynamicCampaignMod.UI.Kit.UiProbe.Log("campaign map", null);
                    });
                    // Optional panels may be absent. Only an installed map
                    // with a live driver and attached controls is usable.
                    _load?.Presented(Sim, Active && SceneManager.GetSceneByBuildIndex(CampaignSceneIndex).isLoaded,
                        driverReady, controlsReady && !failed.Contains("the time controls"));
                    // Keep the marker even for a partial, usable restoration.
                    if (failed.Count != 0) _loadStepFailed = true;
                    // (0.25) Back from a battle, its result applied: saved now (not by the next day's autosave), once the
                    // screens are up (the map's drawings, saved with it, are back on the map: DrawingTools.Snapshot). The state is whole
                    // even when a part of the map failed to come up, so it is saved then too.
                    if (afterBattle != null)
                        Part("the autosave after the battle", () => Saves.AfterBattle(afterBattle, Sim.State.Now));
                    Plugin.Log.LogInfo(failed.Count == 0 ? "Campaign started." : $"Campaign started without: {string.Join(", ", failed)}.");
                    // ((1.0.5: on a game that was not the Steam version, the player read "Missing: the drawing tools")
                    // When what failed, now or earlier this session, is game code the mod calls and this game lacks (GameMismatch, read from
                    // the mod's own log), the panel says that instead: this version of the game is not supported, and what to do. Also with
                    // every part up (the groups' symbols and the globe fail later, as they are first made), once a session then.
                    bool mismatch = GameMismatch.Seen;
                    if (failed.Count > 0 || GameMismatch.Untold)
                    {
                        string title = mismatch ? GameMismatch.Title : "Part of the campaign map didn't come up.";
                        string text = mismatch ? GameMismatch.Text(GameMismatch.Version, failed, CampaignDriver.ReportTo)
                            : $"Missing: {string.Join(", ", failed)}. The campaign runs, but not all of it may show or work. Please post the log in {CampaignDriver.ReportTo}.";
                        bool shown = false;
                        try
                        {
                            if (UI != null)
                            {
                                UI.ShowError(title, text);
                                shown = true;
                            }
                        }
                        catch (Exception e)
                        {
                            Plugin.Log.LogError($"Campaign start, the error panel: {e}");
                        }
                        // (Our screens themselves not up: the game's own message box, 0.22; the player saw nothing before.)
                        if (!shown)
                            shown = Game.GameFacts.ShowMessage(CampaignView.Instance, title, text);
                        if (mismatch && shown)
                            GameMismatch.Told = true;
                    }
                })),
            };
        }

        private static IEnumerator LoadCampaignScene()
        {
            // (The game's Unity errors into our log for the whole session, the map's too, until the campaign closes: Teardown.)
            UnityErrors.RelayCampaign(true);
            // (The map's mirror of the campaign now: a loaded save sets the campaign up in the step before.)
            Mirror = new MapMirror(Sim);
            // Back from a battle: let the battle scene go first (its singletons are being destroyed with it).
            while (SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded)
                yield return null;
            // (0.25.1) What the battle left: unused assets unloaded first (the game unloads them too around its scene changes,
            // its log's "Unloading n unused Assets"), so only what's still held is counted. One more pass under the load screen.
            // (Both only while F7's "Memory census" row is on: off by default in every build.)
            if (MemoryCensus.On)
            {
                yield return Resources.UnloadUnusedAssets();
                MemoryCensus.Take();
            }
            if (!_gameCampaignPathKept)
            {
                _gameCampaignPath = SaveLoadManager.GetGlobalCampaignSaveFilePath();
                _gameCampaignPathKept = true;
            }
            SaveLoadManager.SetGlobalCampaignSaveFilePath(_campaignIni);
            SceneManager.sceneLoaded += OnCampaignSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            AsyncOperation load = SceneManager.LoadSceneAsync(CampaignSceneIndex, LoadSceneMode.Additive);
            // The next step needs the scene's "Campaign Camera", so wait for it (the game's own loader doesn't).
            while (load != null && !load.isDone)
                yield return null;
            if (load == null || !SceneManager.GetSceneByBuildIndex(CampaignSceneIndex).isLoaded)
            {
                SceneManager.sceneLoaded -= OnCampaignSceneLoaded;
                SceneManager.sceneUnloaded -= OnSceneUnloaded;
                _loadStepFailed = true;
                if (_load == null) InterruptedTransition(LoadAttempt.Purpose.Load);
            }
        }

        // As CampaignMain.SceneManager_campaignLoaded (private): make the campaign scene active and move the
        // campaign singletons that already exist into it, so they are unloaded with it.
        private static void OnCampaignSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.buildIndex != CampaignSceneIndex)
                return;
            SceneManager.sceneLoaded -= OnCampaignSceneLoaded;
            _sceneBeforeCampaign = SceneManager.GetActiveScene();
            SceneManager.SetActiveScene(scene);
            if (Singleton<ResourceLoader>.InstanceExists())
                SceneManager.MoveGameObjectToScene(Singleton<ResourceLoader>.Instance.gameObject, scene);
            if (Singleton<CampaignViewModel>.InstanceExists())
                SceneManager.MoveGameObjectToScene(Singleton<CampaignViewModel>.Instance.gameObject, scene);
            if (Singleton<CampaignMain>.InstanceExists())
                SceneManager.MoveGameObjectToScene(Singleton<CampaignMain>.Instance.gameObject, scene);
            if (Singleton<CampaignEnvironment>.InstanceExists())
                SceneManager.MoveGameObjectToScene(Singleton<CampaignEnvironment>.Instance.gameObject, scene);
        }

        private static void OnSceneUnloaded(Scene scene)
        {
            if (scene.buildIndex != CampaignSceneIndex)
                return;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            Active = false;
            // (0.22.1) Forgotten, not closed: their host went with the scene (no close command on a view that's gone).
            WindowService.ForgetAll();
            // The map's drawings last the campaign, battles included.
            if (!_leavingForBattle)
                DynamicCampaignMod.UI.Map.DrawingTools.Forget();
            DynamicCampaignMod.UI.Map.OrdersMenu.Forget();
            // ((Rework E2) A fast-forward runs on no map.)
            FastForwarding.Forget();
            Plugin.Log.LogInfo(_leavingForBattle ? "Campaign map closed for a battle." : "Campaign closed.");
            if (!_leavingForBattle)
                Teardown();
            UI = null;
            _leavingForBattle = false;
            // (For a battle or for good: the map's view went with the scene, so its model and terrain tiles go now.)
            ReleaseMapModel();
        }

        // (The game's map model (CampaignMapViewModel, made anew by each map load) frees its terrain tiles (its SeapowerTileMap:
        // the world's low-res heightmap and the terrain files kept, ~350 MB of textures) only in its Noesis Destroyed handler, which never
        // came: Noesis keeps that handler in a static table, the handler holds the model, so the model was never released and every map
        // load kept the last one's tiles. The view model of the screen (CampaignViewModel) was held too, by the game's options
        // (OnResolutionChange, never let go). Once the scene is gone (nothing draws them any more): the tiles freed, the model released
        // (its Destroyed handler then runs and leaves the table; its own second dispose of the tiles does nothing), the screen's model
        // let go of by the options. Never the map still shown (its screen's model alive and still holding it).)
        private static CampaignViewModel _campaignModel;
        private static CampaignMapViewModel _mapModel;

        private static void ReleaseMapModel()
        {
            CampaignMapViewModel model = _mapModel;
            CampaignViewModel owner = _campaignModel;
            if (model == null)
                return;
            // (Unity's null: the screen's model destroyed with its scene.)
            if (owner != null && ReferenceEquals(owner.Map, model))
                return;
            _mapModel = null;
            _campaignModel = null;
            void Part(string what, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"The last campaign map's {what} not freed: {e.Message}");
                }
            }
            // (Our double-click command, which holds our old screen.)
            Part("double-click command", () => HarmonyLib.AccessTools.Property(typeof(CampaignMapViewModel), nameof(CampaignMapViewModel.InitialiseMissionCommand))?.SetValue(model, null));
            Part("terrain tiles", () => (HarmonyLib.AccessTools.Field(typeof(CampaignMapViewModel), "tileloader")?.GetValue(model) as IDisposable)?.Dispose());
            Part("model", () =>
            {
                if (!model.IsDisposed)
                    model.Dispose();
            });
            // (Only a screen's model destroyed with its scene: a live one, holding the next map, is left as it is.)
            if ((object)owner != null && owner == null)
            {
                Part("screen model", () =>
                {
                    // (Game 0.9: CampaignViewModel.OnDestroy lets go of the options' resolution event itself now; the mod's own removal of it is gone.)
                    HarmonyLib.AccessTools.Field(typeof(CampaignViewModel), "_map")?.SetValue(owner, null);
                });
            }
            Plugin.Log.LogInfo("Campaign map: the last map's model and terrain tiles freed.");
        }

        // A campaign kept for a battle that won't bring it back (left to the main menu another way than its debrief's exit, or
        // another mission loaded over it): its map is gone, nothing will load it again.
        public static bool LeftBehind => Sim != null && !Active && !SceneManager.GetSceneByBuildIndex(CampaignSceneIndex).isLoaded;

        // Such a campaign closed as one closed to the menus (0.22: SessionKeeper dropped the battle but the campaign state,
        // the map's statics and the game's campaign path stayed ours). Nothing while the campaign map is up.
        public static void CloseLeftBehind()
        {
            if (!LeftBehind)
                return;
            DynamicCampaignMod.UI.Map.DrawingTools.Forget();
            DynamicCampaignMod.UI.Map.OrdersMenu.Forget();
            _leavingForBattle = false;
            Teardown();
            Plugin.Log.LogInfo("Campaign closed (left behind by its battle).");
        }

        // The campaign closed (to the menus, or a save loaded in its place, which sets a new one up after): what it kept
        // goes (0.22: the UI, the map tiles' statics with their textures, the whole campaign state, the game's campaign path
        // left on our files were all kept after leaving by the game's own Exit).
        private static void Teardown()
        {
            if (Sim?.GuestView == true) Sim.RemoteSeat?.LeavingMap(Sim.State);
            try
            {
                UI?.Detach();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Campaign closed, its UI not taken down cleanly: {e.Message}");
            }
            UnitCatalog.Forget();
            Battle.BattleSession.Reset();
            MemoryCensus.Reset();
            UnityErrors.RelayCampaign(false);
            Sim = null;
            GuestDisplay = false;
            Mirror = null;
            if (_gameCampaignPathKept)
            {
                try
                {
                    SaveLoadManager.SetGlobalCampaignSaveFilePath(_gameCampaignPath);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"The game's campaign path not put back: {e.Message}");
                }
                _gameCampaignPathKept = false;
            }
        }

        // A load step that logs instead of throwing: an exception inside a load-screen coroutine leaves the
        // game stuck on the loading screen.
        private static IEnumerator Step(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                _loadStepFailed = true;
                Plugin.Log.LogError($"Campaign load step {name} failed: {e}");
            }
            yield return null;
        }
    }
}
