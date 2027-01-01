using System;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // Leaving a campaign battle from its debrief returns to the campaign map with the result, instead of
    // the game's menus. "Restart mission" is left to the game in solo campaigns.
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
                if (BattleSession.WaitingForResultSave || BattleSession.ReturnBlocked || Session.CampaignSession.Interrupted ||
                    Session.CampaignSession.Loading && Core.Multiplayer.SharedRecovery.OwnsCampaign(Session.CampaignSession.Sim))
                    return !BattleSession.OwnDebrief(__instance);
                if (!BattleSession.Active)
                    return true;
                Traverse debrief = Traverse.Create(__instance);
                if (debrief.Field<bool>("_exitInProgress").Value) return true;
                if (debrief.Field<bool>("_restartMission").Value)
                {
                    if (!BattleSession.SharedBattle || !BattleSession.IsOurMission) return true;
                    debrief.Field<bool>("_restartMission").Value = false;
                    __instance.ConfirmExitVisible = false;
                    Session.GameAlerts.Raise("Shared battles cannot restart from the debrief. Exit to save the result.");
                    return false;
                }
                if (!(Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MissionDebriefView view) || !ReferenceEquals(view.DataContext, __instance)
                    || !Singleton<GameMain>.InstanceExists() || !Singleton<MissionManager>.InstanceExists())
                    return true;
                if (!BattleSession.IsOurMission)
                {
                    Plugin.Log.LogWarning("Debrief exit: not the campaign battle's mission; the campaign battle is dropped.");
                    BattleSession.Abandon();
                    return true;
                }
                bool shared = BattleSession.SharedBattle;
                if (BattleSession.OnDebriefExit(view))
                    return true;
                if (BattleSession.WaitingForResultSave)
                {
                    _confirmDiscard = false;
                    __instance.ConfirmExitVisible = false;
                    return false;
                }
                if (!shared || BattleSession.OwnDebrief(__instance)) Leaving(debrief);
                return false;
            }
            catch (Exception e)
            {
                if (BattleSession.WaitingForResultSave || BattleSession.ReturnBlocked ||
                    Session.CampaignSession.Interrupted || Session.CampaignSession.Loading) return false;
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
            if (!BattleSession.WaitingForResultSave) return;
            var view = Singleton<MenuSystemViewModel>.InstanceExists()
                ? Singleton<MenuSystemViewModel>.Instance.CurrentWindow as MissionDebriefView : null;
            var debrief = view?.DataContext as MissionDebriefViewModel;
            bool original = debrief != null && BattleSession.OwnDebrief(debrief);
            UnityEngine.GUI.depth = -1100;
            UnityEngine.GUILayout.BeginArea(new UnityEngine.Rect((UnityEngine.Screen.width - 500) / 2f,
                (UnityEngine.Screen.height - 200) / 2f, 500, 200), UnityEngine.GUI.skin.box);
            UnityEngine.GUILayout.Label(Core.Multiplayer.SharedRecovery.SaveWarning);
            if (!original) UnityEngine.GUILayout.Label("The original mission closed. A saved result can be reopened in Host Saved.");
            bool retry = BattleSession.CanRetrySave && UnityEngine.GUILayout.Button("Retry Save");
            bool discard = false;
            if (_confirmDiscard)
            {
                UnityEngine.GUILayout.Label(Core.Multiplayer.SharedRecovery.ExitWarning);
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
                    if (BattleSession.RetryResultSave() && original && BattleSession.OwnDebrief(debrief))
                        Leaving(Traverse.Create(debrief));
                }
                else
                {
                    bool leave = original && BattleSession.OwnDebrief(debrief);
                    BattleSession.Reset();
                    if (leave) debrief.ExitCommand?.Execute(null);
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
