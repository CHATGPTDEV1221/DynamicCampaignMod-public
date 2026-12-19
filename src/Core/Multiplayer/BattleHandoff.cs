using System;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal enum BattleMode { Solo, Cooperative, Opposed }

    // One host attempt owns the debrief. A failed application may already have changed the world.
    internal sealed class BattleHandoff
    {
        private Engagement _engagement;
        public int Attempt { get; private set; }
        public BattleMode Mode { get; private set; }
        public bool Active => _engagement != null;

        public int Begin(Engagement engagement, BattleMode mode, bool checkpointReady)
        {
            if (Active || !checkpointReady || Attempt == int.MaxValue ||
                (mode != BattleMode.Cooperative && mode != BattleMode.Opposed) ||
                string.IsNullOrEmpty(engagement?.PlayerSideId) || string.IsNullOrEmpty(engagement.EnemySideId) ||
                engagement.PlayerSideId == engagement.EnemySideId)
                return 0;
            _engagement = engagement;
            Mode = mode;
            return ++Attempt;
        }

        public bool CanCommand(bool guest, string side) => Active &&
            side == (guest && Mode == BattleMode.Opposed ? _engagement.EnemySideId : _engagement.PlayerSideId);

        public bool Abort(int attempt)
        {
            if (!Active || attempt != Attempt) return false;
            _engagement = null;
            Mode = BattleMode.Solo;
            return true;
        }

        public bool Complete(int attempt, Engagement engagement, Action apply)
        {
            if (apply == null || !ReferenceEquals(_engagement, engagement) || !Abort(attempt)) return false;
            apply();
            return true;
        }
    }
}
