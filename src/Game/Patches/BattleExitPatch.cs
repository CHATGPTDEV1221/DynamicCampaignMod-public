using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // Leaving a campaign battle from its debrief returns to the campaign map with the result, instead of
    // the game's menus. "Restart mission" is left to the game.
    // (0.22) The game's own guards come first (game 0.8.3: an exit from a debrief that isn't the one showing, or after the
    // mission was unloaded, is ignored), and the debrief must be of our battle's mission. The exit is marked in progress
    // only once the load back to the campaign map has started; anything failing on the way lets the game's own exit run
    // (to the menus; the autosave before the battle is there): before, a failure left the debrief marked as leaving, and its
    // exit did nothing ever after.
    [HarmonyPatch(typeof(MissionDebriefViewModel), "ButtonExit_Click")]
    internal static class BattleExitPatch
    {
        private static bool Prefix(MissionDebriefViewModel __instance)
        {
            try
            {
                if (BattleSession.WaitingForResultSave) return false;
                if (!BattleSession.Active)
                    return true;
                Traverse debrief = Traverse.Create(__instance);
                if (debrief.Field<bool>("_exitInProgress").Value || debrief.Field<bool>("_restartMission").Value)
                    return true;
                if (!(Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MissionDebriefView view) || !ReferenceEquals(view.DataContext, __instance)
                    || !Singleton<GameMain>.InstanceExists() || !Singleton<MissionManager>.InstanceExists())
                    return true;
                if (!BattleSession.IsOurMission)
                {
                    Plugin.Log.LogWarning("Debrief exit: not the campaign battle's mission; the campaign battle is dropped.");
                    BattleSession.Abandon();
                    return true;
                }
                if (BattleSession.OnDebriefExit())
                    return true;
                if (BattleSession.WaitingForResultSave)
                {
                    _confirmDiscard = false;
                    __instance.ConfirmExitVisible = false;
                    return false;
                }
                Leaving(debrief);
                return false;
            }
            catch (Exception e)
            {
                if (BattleSession.WaitingForResultSave) return false;
                Plugin.Log.LogError($"Debrief exit: {e}; the game's own exit instead.");
                BattleSession.Reset();
                return true;
            }
        }

        private static void Leaving(Traverse debrief)
        {
            debrief.Field<bool>("_exitInProgress").Value = true;
            MarkEnded();
            debrief.Property<bool>("ConfirmExitVisible").Value = false;
        }

        private static bool _confirmDiscard;

        // The map driver does not exist during the tactical debrief. A failed
        // write stays here and retries only publication of the settled state.
        internal static void DrawPendingResult()
        {
            if (!BattleSession.WaitingForResultSave || !Singleton<MenuSystemViewModel>.InstanceExists() ||
                Singleton<MenuSystemViewModel>.Instance.CurrentWindow is not MissionDebriefView view ||
                view.DataContext is not MissionDebriefViewModel debrief) return;
            UnityEngine.GUI.depth = -1100;
            UnityEngine.GUILayout.BeginArea(new UnityEngine.Rect((UnityEngine.Screen.width - 500) / 2f,
                (UnityEngine.Screen.height - 200) / 2f, 500, 200), UnityEngine.GUI.skin.box);
            UnityEngine.GUILayout.Label("The battle result could not be saved. Check disk space and retry.");
            bool retry = UnityEngine.GUILayout.Button("Retry Save");
            bool discard = false;
            if (_confirmDiscard)
            {
                UnityEngine.GUILayout.Label("Discarding loses this result. Host Saved can restore the pre-battle campaign.");
                discard = UnityEngine.GUILayout.Button("Confirm discard and exit");
                if (UnityEngine.GUILayout.Button("Cancel")) _confirmDiscard = false;
            }
            else if (UnityEngine.GUILayout.Button("Discard Result")) _confirmDiscard = true;
            UnityEngine.GUILayout.EndArea();
            if (!retry && !discard) return;
            _confirmDiscard = false;
            try
            {
                if (retry)
                {
                    if (BattleSession.RetryResultSave()) Leaving(Traverse.Create(debrief));
                }
                else
                {
                    BattleSession.Reset();
                    debrief.ExitCommand?.Execute(null);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Debrief return failed ({e.GetType().Name}). Check Host Saved before playing again.");
            }
        }

        // (Game 0.9) The game's own exit from the debrief now marks the mission as ended first (MissionManager.BeginAcceptedExit:
        // MissionEnded, the timed end of mission called off), which is what keeps Escape from opening the pause menu and a trigger's
        // "end mission" from opening a second debrief while the mission unloads. Ours takes that exit's place, so it says the same.
        // A method of its own inside its try, as every call the mod compiles against a game member that may go.
        private static void MarkEnded()
        {
            try
            {
                AcceptExit();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Debrief exit: the mission not marked as ended ({e.Message}).");
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void AcceptExit() => Singleton<MissionManager>.Instance.BeginAcceptedExit();
    }
}
