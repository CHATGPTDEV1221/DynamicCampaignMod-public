namespace DynamicCampaignMod.Core.Multiplayer
{
    // A missing Steam sample is not evidence of a new peer. Only the original
    // lobby, owner and two members can clear this gate, within a fixed deadline.
    internal sealed class LobbyRecovery
    {
        internal enum Membership { Verified, Unavailable, Replaced }
        internal enum Result { Active, Suspend, Wait, Repair, Disconnect }
        internal const long GraceMs = 5000;
        internal const long PollMs = 250;
        private long _deadline, _next;
        internal bool Suspended => _deadline != 0;

        internal bool Due(long now, bool commands) => now >= _next || (commands && !Suspended) ||
            (Suspended && now >= _deadline);

        internal Result Observe(Membership membership, long now)
        {
            _next = now + PollMs;
            if (membership == Membership.Replaced || (Suspended && now >= _deadline))
                return Result.Disconnect;
            if (membership == Membership.Verified)
            {
                if (!Suspended) return Result.Active;
                _deadline = 0;
                return Result.Repair;
            }
            if (Suspended) return Result.Wait;
            _deadline = now + GraceMs;
            return Result.Suspend;
        }

        internal void Reset() => _deadline = _next = 0;
    }
}
