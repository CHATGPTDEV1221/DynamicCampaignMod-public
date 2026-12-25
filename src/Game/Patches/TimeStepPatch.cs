using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.22.1) The time controls' + and - on the campaign map (their buttons, TimeCompressionViewModel, and the game's keys,
    // InputHandler): the speed the player picks. Pressed while paused they unpause at the step next to the one kept (GameTime.Pause
    // keeps its index): - while paused at x5 unpauses at x1, not at the resume speed, which GameClock.Track would otherwise set (the
    // player pressed "slower", the clock sped up).
    // (Rework E1: no 2x on the campaign map) On the campaign map they step through the map's own
    // list instead of the game's (Core/Sim/MapSpeeds: x1, x5, x10, x30, x100, x300, x1000, x3000), the game's step skipped.
    // Only while the map runs (CampaignSession.Active: false in battles, and in the menus once the map has closed): battles keep
    // the game's full list, and nothing carries over, the game itself setting x1 (StopTimeCompression) as the campaign scene
    // unloads. Without the game's two private members read here (GameFacts.MapSpeedSteps: renamed by an update), or once the step
    // has thrown (Failed), the game's steps.
    [HarmonyPatch(typeof(GameTime), nameof(GameTime.IncreaseTimeCompression))]
    internal static class TimeStepUpPatch
    {
        private static bool Prefix() => TimeStep.Step(up: true);
    }

    [HarmonyPatch(typeof(GameTime), nameof(GameTime.DecreaseTimeCompression))]
    internal static class TimeStepDownPatch
    {
        private static bool Prefix() => TimeStep.Step(up: false);
    }

    internal static class TimeStep
    {
        // (Rework E1) Set for the session, as SubHelmPatch's: a step that threw once is a game version's problem
        // and would throw again; the game's own steps from then on, logged once.
        private static bool _failed;

        // False: the step is taken here and the game's skipped.
        public static bool Step(bool up)
        {
            if (!CampaignSession.Active)
                return true;
            // ((Rework E2: the player has no control except STOP) Not while a fast-forward runs: the game's clock stays paused.)
            if (SharedCampaign.Guest || FastForwarding.Active)
                return false;
            GameClock.Picked();
            // ((Tutorial lessons) Lesson 2's "Change the speed with + or -": noted for its tick (nothing while no lessons run).)
            Lessons.Note(CampaignSession.Sim?.State, Lessons.SpeedPicked);
            if (_failed || !GameFacts.Has(GameFacts.MapSpeedSteps))
                return true;
            try
            {
                // From the speed it runs at or, paused, the one it would unpause at (the game's kept step), as the game steps.
                float from = GameTime.IsPaused() ? KeptSpeed() : GameTime.TimeCompression;
                // (SetTimeCompression unpauses and unmutes as the game's step does, and points the game's index at the step: every
                // map step is one of the game's.)
                float next = MapSpeeds.Next(from, up);
                if (SharedCampaign.Hosting && next > 100)
                {
                    if (up)
                    {
                        GameAlerts.Raise("The host can run a shared campaign at up to ×100.");
                        return false;
                    }
                    next = 100;
                }
                GameTime.SetTimeCompression(next);
                return false;
            }
            catch (Exception e)
            {
                Failed(e);
                return true;
            }
        }

        // (A member of another type or kind after an update reads as none: x1, the map's lowest step.)
        private static float KeptSpeed()
        {
            Traverse time = Traverse.Create(typeof(GameTime));
            int index = time.Field("_currentTimeScaleIndex").GetValue() is int i ? i : -1;
            IList<float> values = time.Field("_timeScaleValues").GetValue() as IList<float>;
            return values != null && index >= 0 && index < values.Count ? values[index] : MapSpeeds.Min;
        }

        private static void Failed(Exception e)
        {
            if (_failed)
                return;
            _failed = true;
            Plugin.Log.LogError($"Campaign map: its time steps failed; the game's own steps for the session: {e}");
        }
    }
}
