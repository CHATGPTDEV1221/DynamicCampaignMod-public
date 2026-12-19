using System;
using DynamicCampaignMod.Core.Sim;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Session
{
    // (Rework E2) The player's fast-forward on the campaign map (Core/Sim/FastForward): begun from the top bar's FAST-FORWARD menu
    // (UI/TopBar/FastForwardMenu), run by the driver each frame (CampaignDriver: Frame), stopped by STOP, Space or Esc, or by its stops. While
    // it runs the game's clock stays paused and our simulation runs on by itself, as fast as it can: SliceSeconds of real time a frame (the
    // frame's drawing and the map's redraw, RedrawSeconds, take the rest; the map redrawn about four times a second), the map
    // blurred behind its banner and nothing taking the player's orders (CampaignUI.ShowFastForward; the patches' FastForwarding.Active
    // guards; the game's keys off, LockKeys). Once it stops the game stays paused, as on a contact: what stopped it comes up as it would have
    // (the contact's screen, the offer's briefing), and its record waits for the "While you were away" report (Last, E3).
    internal static class FastForwarding
    {
        // Real time a frame for the simulation's steps (a frame of about 20 a second, the banner's STOP answered at once).
        public const double SliceSeconds = 0.05;
        // The map and the campaign screen redrawn this often (real seconds) while it runs.
        public const float RedrawSeconds = 0.25f;

        public static FastForward Run { get; private set; }
        public static bool Active => Run?.Running == true;
        // The last one ended (for E3's report), and the campaign screen told (it takes the banner down).
        public static FastForwardRecord Last { get; private set; }
        public static event Action<FastForwardRecord> Ended;

        // Begun now, or why not (said by the menu).
        public static string Start(FastForwardTarget target, DateTime? until, int operationId)
        {
            if (SharedCampaign.BlockFastForward) return "Fast-forward is unavailable while the campaign is shared.";
            if (Active)
                return "A fast-forward is running already.";
            CampaignSim sim = CampaignSession.Sim;
            if (sim == null || !CampaignSession.Active)
                return "No campaign is running.";
            FastForward run = FastForward.Start(sim, ModOptions.Current.FastForwardStops(), target, until, operationId, out string refused);
            if (run == null)
                return refused;
            // (Its own clock: the game's stays paused, so that nothing else runs it on; it stays so once stopped.)
            if (!GameTime.IsPaused())
                Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
            Run = run;
            _autosaved = false;
            LockKeys();
            Plugin.Log.LogInfo($"Fast-forward begun at {sim.State.Now:yyyy-MM-dd HH:mm}Z: {Describe(run.Record)}.");
            return null;
        }

        // STOP pressed (the banner, Space, Esc).
        public static void Stop()
        {
            if (!Active)
                return;
            _stoppedFrame = UnityEngine.Time.frameCount;
            Run.StopByPlayer();
            Finish();
        }

        // (Stopped by the player this frame or the last: the Esc that stopped it opens no pause menu (PauseMenuPatch).)
        private static int _stoppedFrame = -10;
        public static bool StoppedRecently => UnityEngine.Time.frameCount - _stoppedFrame <= 1;

        // (Called off at once (the campaign screen couldn't lay its banner: it must not run with the map under the
        // player's hands).
        public static void Abandon(string why)
        {
            if (!Active)
                return;
            Plugin.Log.LogError($"Fast-forward called off: {why}");
            Run.Abandon($"The fast-forward was called off: {why}.");
            Finish();
        }

        // A frame's steps (the driver), and its end told once it stops.
        public static void Frame()
        {
            if (Run == null)
                return;
            try
            {
                if (Run.Running)
                    Run.Run(SliceSeconds, CampaignSession.Sim.WallClock);
            }
            finally
            {
                if (!Run.Running)
                    Finish();
            }
        }

        // (The run's first new day is autosaved as ever; the days after it in the same run aren't (Saves.Daily's skip): a
        // long run would push every older autosave out of the rotation.)
        public static void Autosave(DateTime now)
        {
            if (Saves.Daily(now, skip: _autosaved))
                _autosaved = true;
        }

        private static bool _autosaved;

        // ((The game's shortcuts as far as practical) The game's own keys off while it runs: the game reads none while it
        // takes a text box to have the keyboard (InputHandler.typingActive; a click outside its UI clears it, so it is set again each frame by
        // the driver). Space and Esc are read by the driver and PauseMenuPatch themselves.
        public static void LockKeys()
        {
            if (Singleton<InputHandler>.InstanceExists())
                Singleton<InputHandler>.Instance.typingActive = true;
            _keysLocked = true;
        }

        private static bool _keysLocked;

        private static void UnlockKeys()
        {
            if (_keysLocked && Singleton<InputHandler>.InstanceExists())
                Singleton<InputHandler>.Instance.typingActive = false;
            _keysLocked = false;
        }

        private static void Finish()
        {
            FastForward run = Run;
            Run = null;
            UnlockKeys();
            if (run == null)
                return;
            Last = run.Record;
            FastForwardRecord r = run.Record;
            Plugin.Log.LogInfo($"Fast-forward stopped at {r.Ended:yyyy-MM-dd HH:mm}Z after {(r.Ended - r.Started).TotalHours:0.#} h ({r.Stop}): {r.StopText} "
                               + $"{r.Battles.Count} battle report(s), {r.Contacts.Count} contact(s) settled, {r.BaseChanges.Count} base(s) changed hands.");
            if (r.Error != null)
                Plugin.Log.LogError($"Fast-forward: {r.Error}");
            Ended?.Invoke(r);
        }

        // The campaign map closed (a battle, the menus): none runs on. (Last is kept: the report of a run that stopped on a battle the
        // player then played is still to read.)
        public static void Forget()
        {
            // (Ended first, as any end: its reports marked seen, its record kept.)
            if (Active)
            {
                Run.Abandon("The campaign map closed.");
                Last = Run.Record;
            }
            Run = null;
            UnlockKeys();
        }

        // "until something needs you", "until 4 Jun 13:00Z", "until GRANITE is ready".
        public static string Describe(FastForwardRecord record) => record.Target switch
        {
            FastForwardTarget.Date => $"until {TimeText.At(record.Until ?? record.Started)}",
            FastForwardTarget.Operation => $"until {record.OperationName ?? "the operation"} is ready",
            _ => "until something needs you",
        };
    }
}
