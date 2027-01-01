using System.Linq;
using DynamicCampaignMod.Game.Battle;
using HarmonyLib;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // In a campaign battle the mission pause menu has no Save as nor Load (0.22): loading another mission from there left
    // the campaign's battle "running" (BattleSession.Plan) over a mission that wasn't it, whose debrief was then taken for
    // the campaign battle's; a battle saved apart from its campaign can't come back into it. (BattleSession also drops the
    // battle when the game loads another mission whatever the way.) The buttons are known by their text key.
    [HarmonyPatch(typeof(PauseMenuViewModel), nameof(PauseMenuViewModel.InitialiseMissionPause))]
    internal static class BattlePauseMenuPatch
    {
        private static readonly string[] Hidden = { "SaveAs", "Load" };

        private static void Postfix(PauseMenuViewModel __instance)
        {
            try
            {
                if ((!BattleSession.Active && !BattleSession.OwnDebrief()) || __instance.PauseMenuButtons == null)
                    return;
                var buttons = __instance.PauseMenuButtons.Where(b => !Hidden.Contains(Traverse.Create(b).Field<string>("contentKey").Value)).ToList();
                if (buttons.Count != __instance.PauseMenuButtons.Count)
                    __instance.PauseMenuButtons = buttons;
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"Battle pause menu: Save as and Load left in ({e.Message}).");
            }
        }
    }
}
