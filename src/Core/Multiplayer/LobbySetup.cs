using System;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Cancellation removes the authority to invite immediately. A native
    // call may still complete and the tactical plug-in may see it even later.
    internal sealed class LobbySetup
    {
        internal readonly CampaignInvite Invite;
        private readonly long _deadline;
        private long _retire;
        internal ulong Room { get; private set; }
        internal bool Cancelled { get; private set; }
        internal bool Failed { get; private set; }
        internal bool Pending => !Cancelled && !Failed;

        internal LobbySetup(CampaignInvite invite, long now)
        {
            Invite = invite;
            _deadline = now + 20000;
        }

        internal void Cancel(long now)
        {
            if (Cancelled) return;
            Cancelled = true;
            _retire = now + 30000;
        }

        internal bool Check(long now)
        {
            if (now >= _deadline) Cancel(now);
            return Pending;
        }

        internal void Created(ulong lobby, long now)
        {
            if (Failed || Room != 0 || Expired(now)) return;
            Check(now);
            Room = lobby;
            Failed = lobby == 0;
        }

        internal bool Expired(long now) => Cancelled && now >= _retire;
    }

    // A disconnect during a mission can leave the plug-in busy. Only finish
    // leaving after Steam and the original transport agree about this room.
    internal sealed class LobbyDeparture
    {
        internal enum Action { Wait, Park, Leave, Done, Manual }
        private readonly BattleParty _party;
        private readonly bool _empty;
        private long _deadline;
        private bool _park, _leave;
        internal ulong Room => _party.Lobby;
        internal bool Hosting => _party.Hosting;

        internal LobbyDeparture(BattleParty party, bool empty = false)
        {
            _party = party;
            _empty = empty;
        }

        internal void Defer() => _deadline = 0;

        internal Action Poll(long now, bool sameManager, bool idle, bool running,
            ulong room, ulong owner, ulong steamOwner, ulong local, int capacity, int count,
            ulong first, ulong second, string token)
        {
            if (_deadline == 0) _deadline = now + 30000;
            if (!sameManager || now >= _deadline) return Action.Manual;
            if (room == 0) return _leave || !_empty ? Action.Done : Action.Wait;
            if (room != Room || count > 2 || capacity > 2) return Action.Manual;
            if (!idle || _leave || local == 0 || count == 0 || owner == 0 || steamOwner == 0 || capacity != 2)
                return Action.Wait;
            var invite = _party.Invite;
            if (local != (Hosting ? invite.Host : invite.Guest) || owner != invite.Host || steamOwner != owner ||
                (_empty ? !string.IsNullOrEmpty(token) : token != invite.Encode())) return Action.Manual;
            if (count == 1)
            {
                if (first != local) return Action.Manual;
            }
            else if (_empty || !_party.Matches(room, owner, local, first, second, capacity)) return Action.Manual;
            if (running)
            {
                if (_park) return Action.Wait;
                _park = true;
                return Action.Park;
            }
            _leave = true;
            return Action.Leave;
        }
    }
}
