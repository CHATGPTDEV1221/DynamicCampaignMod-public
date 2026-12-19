using System;
using System.Collections.Generic;
using System.Linq;
using AnchorChain;
using BepInEx.Logging;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace DynamicCampaignMod
{
    // AnchorChain instantiates this once at startup and calls TriggerEntryPoint.
    // The class must be public, implement IAnchorChainMod and carry [ACPlugin].
    [ACPlugin(Guid, Name, Version)]
    public class Plugin : IAnchorChainMod
    {
        // Keep the GUID stable once published; AnchorChain uses it for load order and config files. (One for every build: a
        // Debug build, with the developer tools, is the same mod.)
        public const string Guid = "dynamiccampaignmod";
        public const string Name = "Dynamic Campaign Mod";
        // The project's <Version> (DynamicCampaignMod.csproj, written into BuildInfo at build time: 0.22, it was also typed
        // here, by hand). A constant, as the attribute above needs one. A plain number (saves compare it: Saves.Load); Label is
        // what players see.
        public const string Version = BuildInfo.Version;
        public const string Label = Version;

        // (The mod's log source behind ModLog: every line passes
        // LogPrivacy.Clean, so paths under the user's profile read "%USERPROFILE%\..." in the log players share.)
        internal static ModLog Log;

        // Why the mod can't run with this game (an essential patch or game member missing: DeferredPatcher); null when it can.
        internal static string Disabled;

        public void TriggerEntryPoint()
        {
            Log = new ModLog(BepInEx.Logging.Logger.CreateLogSource(Name));
            // (0.25, Batch 10) The campaign's stats log reports its own failures here, without stopping a battle's result.
            Core.Sim.CampaignLogs.Failed = message => Log.LogError(message);
            // ((Rework D1) So does the war will, never in the way of the result it comes with.)
            Core.Sim.WarWill.Failed = message => Log.LogError(message);
            // ((P6, package F) A land unit the catalogue doesn't know in a battle's plan: placed with no paint scheme, logged.)
            Core.Sim.Battles.Missing = message => Log.LogWarning(message);
            // ((1.0.1) An allied delivery that couldn't sail for its own fleet's waters yet (tried again each plan).)
            Core.AI.AlliedWar.Refused = message => Log.LogInfo(message);
            // ((1.0.3, B1) Logged first, to tune from: each strike on a place: its SAM sites' fire, engagements, shots, chance and kills.)
            Core.Sim.BaseStrikes.SamLog = message => Log.LogInfo(message);
            // ((1.0.1 package 7, item 9) The Options' "Disable friendly AI in battle", read as each battle is marked (Core/Sim/BattleSides).)
            Core.Sim.BattleSides.FriendlyAiDisabled = () => Game.Session.SharedCampaign.Multiplayer || Game.Session.ModOptions.Current.DisableFriendlyAi;
            // ((Item 4) The Options' "Show award windows", read as an award is given (Core/Sim/Awards) and shown (UI/CampaignUI.Career).)
            Core.Sim.Awards.WindowsOff = () => !Game.Session.ModOptions.Current.ShowAwardWindows;
            // ((Item 6) His own pictures for the other commanders (Core/Sim/CommanderView.MinePicture).)
            Core.Sim.CommanderView.MinePictures = Game.Session.Saves.MyPictureNames;
            Core.Sim.CommanderView.MineFolder = () => Game.Session.Saves.MyPortraits;
            Core.Sim.CommanderView.MinePictureMissing = Game.Session.Saves.MyPictureMissing;
            // ((Rework O2, performance) With the developer tools (a Debug build) the fog's sweep time is logged: its first, and each slowest yet.)
            if (BuildInfo.DevTools)
            {
                double slowest = -1;
                Core.Intel.Detection.Swept = (ms, walks) =>
                {
                    if (ms <= slowest)
                        return;
                    Log.LogInfo($"Detection sweep: {ms:0.00} ms, {walks} land walks{(slowest < 0 ? " (first)" : " (slowest yet)")}");
                    slowest = ms;
                };
            }

            // Don't patch here. The entry point runs before Noesis (the UI library) is initialised, and
            // patching CampaignMenuViewModel runs its static constructor, which registers a Noesis
            // DependencyProperty: that crashes the game natively at startup. Wait for the menu instead.
            var host = new GameObject("DynamicCampaignMod");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;
            host.AddComponent<DeferredPatcher>();
            host.AddComponent<Game.Session.SessionKeeper>();
            host.AddComponent<Game.Session.SharedCampaign>();
            // ((Campaign editor on the globe) Its server, once started, stopped with the game.)
            host.AddComponent<Game.Editor.EditorServerKeeper>();

            Log.LogInfo($"{Name} {Label} loaded. Patches are applied once the main menu is up.");
            // ((1.0.1 d2-timing) When, so that the main menu's line (DeferredPatcher) shows how long the wait for it was and that it wasn't the mod's.)
            LoadedAt = Time.realtimeSinceStartup;
            Log.LogInfo(StartupLog.Loaded(LoadedAt));
        }

        // ((1.0.1 d2-timing) Time.realtimeSinceStartup as the mod was loaded.)
        internal static float LoadedAt;
    }

    internal class DeferredPatcher : MonoBehaviour
    {
        // Without these the campaign can't run safely (the Campaign menu entry, the battle's debrief exit and unit tags, the
        // campaign's pause menu with our saves); the others only lose a nicety (map tiles, the clock, right-click orders, the
        // battle pause menu's Load hidden).
        private static readonly HashSet<Type> Essential = new HashSet<Type>
        {
            typeof(Game.Patches.CampaignMenuPatch), typeof(Game.Patches.BattleExitPatch), typeof(Game.Patches.BattleTagPatch), typeof(Game.Patches.PauseMenuPatch),
        };

        private void Update()
        {
            // InstanceExists doesn't create the singleton (Instance would); it turns true in the menu's Awake.
            if (!Singleton<MenuSystemViewModel>.InstanceExists())
                return;
            // ((Campaign editor on the globe) The game's mod folders are known by now: the player's own campaigns, outside the
            // mod's folder, take its commanders, awards, portraits and map names.)
            try
            {
                Game.Session.GameFiles.UseModFolderFallback();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"The mod's own folder not found: {e.Message}");
            }
            try
            {
                // ((1.0.1 d2-timing) The wait before the menu, against the mod's load.)
                float now = Time.realtimeSinceStartup;
                Plugin.Log.LogInfo(StartupLog.MenuUp(now, now - Plugin.LoadedAt));
                Patch();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Patching failed, dynamic campaigns won't be listed: {e}");
            }
            Destroy(this);
        }

        // Each patch class on its own (0.22: Harmony's PatchAll stopped at the first that failed, leaving the game half
        // patched, in no order anyone chose). An essential one failing, or a game member the mod can't do without missing
        // (Game/GameFacts), takes every patch off again but the Campaign menu's, whose entry then says why it can't start.
        private static void Patch()
        {
            // ((1.0.1 d2-timing) Each part timed, one line after (StartupLog.Patched).)
            var total = System.Diagnostics.Stopwatch.StartNew();
            var part = System.Diagnostics.Stopwatch.StartNew();
            // ((1.0.1 startupLog) What it runs with, and copies loaded twice, once every mod is in: StartupLog.)
            LogWhatItRunsWith();
            double runsWith = part.Elapsed.TotalMilliseconds;
            var harmony = new Harmony(Plugin.Guid);
            part.Restart();
            List<string> missing = Game.GameFacts.Check();
            double facts = part.Elapsed.TotalMilliseconds;
            part.Restart();
            var failed = new List<string>();
            var each = new List<(string, double)>();
            var one = new System.Diagnostics.Stopwatch();
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly)
                         .Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0)
                         .OrderBy(t => Essential.Contains(t) ? 0 : 1).ThenBy(t => t.FullName))
            {
                one.Restart();
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Patch {type.Name} not applied{(Essential.Contains(type) ? "" : " (the mod goes on without it)")}: {e.GetBaseException().Message}");
                    if (Essential.Contains(type))
                        failed.Add(type.Name);
                }
                each.Add((type.Name, one.Elapsed.TotalMilliseconds));
            }
            double patches = part.Elapsed.TotalMilliseconds;
            part.Restart();
            // ((Globe map, package 5) Patched by hand, all or nothing, never essential: Game/Patches/GlobeIdlePatch.)
            Game.Patches.GlobeIdlePatch.Apply(harmony);
            Plugin.Log.LogInfo(StartupLog.Patched(total.Elapsed.TotalMilliseconds, runsWith, facts, each.Count, patches, each, part.Elapsed.TotalMilliseconds));
            if (failed.Count == 0 && missing.Count == 0)
            {
                Plugin.Log.LogInfo("Patched: the dynamic campaigns will appear in the Campaign menu.");
                return;
            }
            Plugin.Disabled = $"this version of Sea Power ({Application.version}) has changed what the mod needs ({string.Join(", ", failed.Concat(missing))}). "
                              + "Look for an update of the mod.";
            Plugin.Log.LogError($"Dynamic campaigns disabled: {Plugin.Disabled}");
            harmony.UnpatchSelf();
            // ((Globe map, package 5) Its patches went with the rest.)
            UI.Map.GlobeIdle.Patched = false;
            try
            {
                harmony.CreateClassProcessor(typeof(Game.Patches.CampaignMenuPatch)).Patch();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Not even the Campaign menu entry could be patched: {e.GetBaseException().Message}");
            }
        }

        // ((1.0.1 startupLog, players: campaigns not listed with another Harmony or a second copy of the mod about) The Harmony, AnchorChain and
        // BepInEx assemblies it was loaded with, by version and file; a warning for each name loaded twice or more (0Harmony, this mod's own),
        // naming where from. Never in the way of patching.
        private static void LogWhatItRunsWith()
        {
            try
            {
                (string, string, string) Of(string name, System.Reflection.Assembly assembly) => (name, assembly.GetName().Version?.ToString(), Location(assembly));
                Plugin.Log.LogInfo(StartupLog.Versions(new[]
                {
                    Of("Harmony", typeof(Harmony).Assembly), Of("AnchorChain", typeof(ACPlugin).Assembly), Of("BepInEx", typeof(BepInEx.Logging.Logger).Assembly),
                }));
                System.Reflection.Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
                foreach (string name in new[] { typeof(Harmony).Assembly.GetName().Name, typeof(Plugin).Assembly.GetName().Name }.Distinct())
                    if (StartupLog.Twice(name, loaded.Where(a => a.GetName().Name == name).Select(Location).ToList()) is string twice)
                        Plugin.Log.LogWarning(twice);
                // ((1.0.5; a player's log: a copy of the game that was not the Steam version's, and nothing in the log said which
                // build it was) The game itself: its version, and its code's file by size and build id (GameMismatch.Describe), kept for the
                // line and the window that say the game is not the one the mod was built for.
                LogTheGame();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"What the mod runs with couldn't be read: {e.Message}");
            }
        }

        // "Game: Sea Power 0.9.3 (Seapower-Scripts.dll 10,911,232 bytes, build id ...)." Each part on its own: one that can't be read is left out.
        private static void LogTheGame()
        {
            string version = null, codeFile = null, buildId = null;
            long bytes = 0;
            try
            {
                version = Application.version;
            }
            catch (Exception)
            {
            }
            try
            {
                System.Reflection.Assembly game = typeof(MenuSystemViewModel).Assembly;
                codeFile = game.GetName().Name + ".dll";
                buildId = game.ManifestModule.ModuleVersionId.ToString();
                string file = Location(game);
                if (file.Length > 0 && System.IO.File.Exists(file))
                    bytes = new System.IO.FileInfo(file).Length;
            }
            catch (Exception)
            {
            }
            GameMismatch.Version = version;
            GameMismatch.Game = GameMismatch.Describe(version, codeFile, bytes, buildId);
            Plugin.Log.LogInfo($"Game: {GameMismatch.Game}.");
        }

        // Where an assembly was loaded from ("" when it has no file: loaded from bytes).
        private static string Location(System.Reflection.Assembly assembly)
        {
            try
            {
                return assembly.Location ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }
}
