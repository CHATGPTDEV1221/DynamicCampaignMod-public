using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicCampaignMod.Game.Session
{
    // Lives as long as the game (on the mod's own object, Plugin): a campaign battle still "under way" with the game back at
    // its main menu and no battle scene loaded (a mission that failed to load, a battle left by a way other than its
    // debrief's exit) is dropped (0.22: BattleSession.Plan stayed set, the campaign map froze when the campaign was taken up
    // again, and the next ordinary mission's debrief was taken for the campaign's), and the campaign it was for closed as
    // the menus close one (CampaignSession.CloseLeftBehind).
    internal sealed class SessionKeeper : MonoBehaviour
    {
        private const int BattleSceneIndex = 2;
        private const float LookEverySeconds = 1;
        // Seen so at two looks in a row: a passing moment doesn't count.
        private const int Looks = 2;

        private float _nextLook;
        private int _seen;

        private void OnGUI()
        {
            if (Battle.BattleSession.WaitingForResultSave) Patches.BattleExitPatch.DrawPendingResult();
        }

        private void Update()
        {
            if (Time.unscaledTime < _nextLook)
                return;
            _nextLook = Time.unscaledTime + LookEverySeconds;
            try
            {
                bool stranded = (Battle.BattleSession.Active || CampaignSession.LeftBehind) && Singleton<MenuSystemViewModel>.InstanceExists()
                                && Singleton<MenuSystemViewModel>.Instance.CurrentWindow is MainMenuView
                                && !SceneManager.GetSceneByBuildIndex(BattleSceneIndex).isLoaded;
                _seen = stranded ? _seen + 1 : 0;
                if (_seen < Looks)
                    return;
                _seen = 0;
                if (Battle.BattleSession.Active)
                {
                    Plugin.Log.LogWarning("Back at the main menu with a campaign battle under way: the battle is dropped (Continue loads the autosave before it).");
                    Battle.BattleSession.Abandon();
                }
                // The campaign it was for closed too, as one closed to the menus (0.22: its state, the map's statics and the
                // game's campaign path were kept). Also one left behind by a battle already dropped (another mission loaded).
                CampaignSession.CloseLeftBehind();
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Session keeper: {e.Message}");
            }
        }
    }
}
