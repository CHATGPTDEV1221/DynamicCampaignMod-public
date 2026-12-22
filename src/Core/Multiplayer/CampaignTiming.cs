namespace DynamicCampaignMod.Core.Multiplayer
{
    // Real time in seconds, independent of the campaign's time compression.
    internal static class CampaignTiming
    {
        public const float GuestPanelSeconds = 0.125f;
        public const float LobbySeconds = 0.25f;
        public const float ProgressWarningSeconds = 45f;
        public const int ReceivePollMilliseconds = 4;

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
