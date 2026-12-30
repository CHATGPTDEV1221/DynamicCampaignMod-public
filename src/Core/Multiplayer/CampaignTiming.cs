namespace DynamicCampaignMod.Core.Multiplayer
{
    // Real time in seconds, independent of the campaign's time compression.
    internal static class CampaignTiming
    {
        public const float GuestPanelSeconds = 0.125f;
        public const float LobbySeconds = 0.25f;
        public const float ProgressWarningSeconds = 45f;
        public const int ReceivePollMilliseconds = 4;
        public const int MinPublishMs = 50;

        // On a slow render loop, one verification can exhaust the usual budget
        // every tick. Borrow at most a fifth of the last tick, only for aged
        // traffic. Keep the absolute time and message limits even after loading.
        internal static int DrainBudget(int normalMs, long sincePoll, long queueAge)
        {
            long behind = System.Math.Min(sincePoll, queueAge);
            if (behind < MinPublishMs) return normalMs;
            return System.Math.Max(normalMs, (int)System.Math.Min(64, behind / 5));
        }

        internal static bool CanDrain(int processed, long elapsedMs, int budgetMs) =>
            processed == 0 || processed < 16 && elapsedMs < budgetMs;
        internal static long Advance(long now, long due, int interval) =>
            due > 0 && due + interval > now ? due + interval : now + interval;

        // Keep a fixed period for regular frames. Multiple orders before the
        // next allowed send all refer to the same next authoritative revision.
        internal sealed class Publications
        {
            private long _next, _earliest;
            private int _period;
            private bool _forced;
            public void Force() => _forced = true;
            public bool Due(long now, int interval)
            {
                if (now < _earliest || !_forced && _period == interval && now < _next) return false;
                _next = Advance(now, _forced || _period != interval ? 0 : _next, interval);
                _earliest = now + MinPublishMs;
                _period = interval;
                _forced = false;
                return true;
            }
        }

        public static float MapSeconds(bool battle, bool paused) => battle ? 2f : paused ? 0.2f : 0.1f;

        // A tick that lands between render frames should not shift every later tick.
        // Skip missed ticks after a stall. Zero is also used for a forced update.
        public static float NextDeadline(float now, float due, float interval)
        {
            float next = due + interval;
            return due > 0 && next > now ? next : now + interval;
        }
    }
}
