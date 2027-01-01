using System.Collections.Generic;
using System.Windows.Input;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Map;
using HarmonyLib;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // Esc on our campaign map, as on the tactical map (the campaign binds Esc to its pause action through the input
    // system, whatever the map does with the key):
    // - a right-click orders menu open (or just closed by this Esc): it closes, no pause menu (the MISSION panel, a window since 0.25, stays);
    // - the save window open: it closes, no pause menu;
    // - the game's text tool (placing or editing a text): its own Esc handling puts the text back; no pause menu;
    // - another map tool in use (placing a mission area, MissionPick, or a drawing tool): it ends, no pause menu;
    // - otherwise the pause menu as ever, except that its Save and Load (which the game leaves unwritten) open our save
    //   window (UI/Saves), and its Save & Exit saves the campaign before leaving it (0.17); Exit leaves without
    //   saving (0.18.2: a way out without a save; 0.18.1 had Exit save too).
    [HarmonyPatch(typeof(CampaignMain), "PauseMenu_performed")]
    internal static class PauseMenuPatch
    {
        private static bool Prefix()
        {
            if (!CampaignSession.Active)
                return true;
            if (SharedCampaign.DismissPanel()) return false;
            if (CampaignSession.Loading || CampaignSession.Interrupted || Battle.BattleSession.NeedsRecovery(CampaignSession.Sim) ||
                Battle.BattleSession.NeedsVerifiedSave(CampaignSession.Sim)) return false;
            try
            {
                // ((Rework E2) Esc while a fast-forward runs stops it, no pause menu (nor for the Esc that the driver took as STOP
                // in this frame or the last).)
                if (FastForwarding.Active)
                {
                    FastForwarding.Stop();
                    return false;
                }
                if (FastForwarding.StoppedRecently)
                    return false;
                if (OrdersMenu.IsOpen)
                {
                    OrdersMenu.Close();
                    return false;
                }
                if (CampaignSession.UI?.CloseSaves() == true)
                    return false;
                if (!DrawingTools.InUse)
                    return true;
                object state = Singleton<CampaignViewModel>.Instance.StateManager.CurrentState.Value;
                if (!(state is TextInteractionState) && !(state is EditTextInteractionState))
                    DrawingTools.Leave(Singleton<CampaignViewModel>.Instance.StateManager);
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError($"Esc on the campaign map: {e}");
            }
            return false;
        }

        // The pause menu just opened: its buttons again, with ours for Save and Load, and our Save & Exit.
        private static void Postfix()
        {
            if (!CampaignSession.Active)
                return;
            try
            {
                if (!(Singleton<MenuSystemViewModel>.Instance.CurrentWindow is PauseMenuView view) || !(view.DataContext is PauseMenuViewModel pmvm))
                    return;
                // ((1.0.1 escape: the Escape menu didn't pause the campaign map) The game's own handler leaves the clock running: paused
                // here if it ran, and run again as the menu closes (ResumeIfClosed), only if the menu paused it. (In its own try: a
                // failure here never costs the menu its buttons.)
                try
                {
                    if (!GameTime.IsPaused())
                    {
                        Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
                        _pausedClock = true;
                    }
                }
                catch (System.Exception e)
                {
                    Plugin.Log.LogError($"Campaign pause menu: the clock not paused: {e}");
                }
                if (CampaignSession.GuestDisplay)
                {
                    pmvm.Initialise(new List<PauseMenuButton>
                    {
                        new PauseMenuButton("PauseMenu", "Resume", new DelegateCommand(_ => CloseMenu())),
                        new PauseMenuButton("PauseMenu", "Options", new DelegateCommand(_ => Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new OptionsMenuView())),
                        new PauseMenuButton("PauseMenu", "Exit", new DelegateCommand(_ => CampaignSession.EndCampaign())),
                    });
                    return;
                }
                pmvm.Initialise(new List<PauseMenuButton>
                {
                    new PauseMenuButton("PauseMenu", "Resume", new DelegateCommand(_ => CloseMenu())),
                    new PauseMenuButton("PauseMenu", "Save", new DelegateCommand(_ => { CloseMenu(); CampaignSession.UI?.ShowSaves(true); })),
                    new PauseMenuButton("PauseMenu", "Load", new DelegateCommand(_ => { CloseMenu(); CampaignSession.UI?.ShowSaves(false); })),
                    new PauseMenuButton("PauseMenu", "Options", new DelegateCommand(_ => Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new OptionsMenuView())),
                    PauseMenuViewModel.CreateSendDebugButton(),
                    new PauseMenuButton("PauseMenu", "Exit", new DelegateCommand(_ => pmvm.ConfirmExitVisible = true)),
                });
                // Save & Exit: saved as "Saved on leaving", then the game's own exit (ExitCampaign, which Exit does without saving).
                ICommand leave = pmvm.AcceptExit;
                pmvm.CustomExit = new DelegateCommand(_ =>
                {
                    string failed = Saves.SaveOnExit();
                    if (failed == null)
                    {
                        leave?.Execute(null);
                        return;
                    }
                    // Not left unsaved: back on the map, told why.
                    Plugin.Log.LogWarning($"Save & Exit: {failed}");
                    pmvm.ConfirmExitVisible = false;
                    CloseMenu();
                    GameAlerts.Raise(failed);
                });
                // CustomExit raises no change of its own, and the view has read it already.
                var notify = Traverse.Create(pmvm).Method("NotifyPropertyChanged", new[] { typeof(string) });
                notify.GetValue("CustomExit");
                notify.GetValue("CustomExitVisible");
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogError($"Campaign pause menu: {e}");
            }
        }

        private static void CloseMenu()
        {
            Singleton<MenuSystemViewModel>.Instance.CurrentWindow = new BlankMenuView();
            Singleton<InputHandler>.Instance.menuOpen = false;
        }

        // ((1.0.1 escape) The clock paused by the menu as it opened (Postfix).)
        private static bool _pausedClock;

        // A new campaign scene (CampaignDriver.Attach): nothing paused by a menu of the last one.
        internal static void Reset() => _pausedClock = false;

        // Each frame of the campaign map (CampaignDriver.Update): the menu it paused for closed (Resume, Esc again; its Options window, and
        // our save window its Save and Load open, count as the menu still), the clock runs again, unless the player has run it himself meanwhile.
        internal static void ResumeIfClosed()
        {
            if (!_pausedClock || !Singleton<MenuSystemViewModel>.InstanceExists())
                return;
            object window = Singleton<MenuSystemViewModel>.Instance.CurrentWindow;
            if (window is PauseMenuView || window is OptionsMenuView || CampaignSession.UI?.SavesOpen == true)
                return;
            _pausedClock = false;
            if (GameTime.IsPaused())
                Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
        }
    }
}
