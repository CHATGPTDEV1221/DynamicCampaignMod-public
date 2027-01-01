using System;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Lobby membership lasts for the campaign. The battle plugin also intercepts the game
    // clock while connected, so its transport must be idle on the strategic map.
    internal sealed class BattleParty
    {
        // The game schedules a loading screen and the mission cleanup separately.
        // A failed scheduler may still deliver either callback after a retry.
        internal sealed class Cleanup
        {
            private enum Stage { Scheduled, Started, Partial, Completed }
            private Stage _stage;
            private int _generation, _watchEntered;
            private bool _scheduled;
            internal bool Completed => _stage == Stage.Completed;
            internal bool WaitingToStart => _stage == Stage.Scheduled;
            internal bool CanRestart => WaitingToStart && !_scheduled && _generation == 1;

            internal int Schedule()
            {
                if (_generation != 0 && !CanRestart) throw new InvalidOperationException("Cleanup is already scheduled.");
                _scheduled = true;
                return ++_generation;
            }

            internal bool Current(int generation) => _scheduled && generation == _generation;
            internal bool EnterWatch(int generation)
            {
                if (!Current(generation) || _watchEntered == generation) return false;
                _watchEntered = generation;
                return true;
            }

            internal bool NeverStarted(int generation, bool hasHandle) =>
                !hasHandle && Current(generation) && WaitingToStart && _watchEntered != generation;

            internal bool Start(int generation)
            {
                if (!Current(generation) || _stage != Stage.Scheduled) return false;
                _stage = Stage.Started;
                return true;
            }

            internal void End(int generation, bool complete)
            {
                if (Current(generation) && _stage == Stage.Started)
                    _stage = complete ? Stage.Completed : Stage.Partial;
            }

            internal bool Retire(int generation)
            {
                if (!Current(generation)) return false;
                End(generation, false);
                _scheduled = false;
                return true;
            }
        }

        // Local Steam readback is not proof of host receipt. Retry the same
        // acknowledgement until a campaign frame confirms the transition.
        internal sealed class Receipt
        {
            private const int Limit = 5;
            private string _token;
            private int _attempts;
            private long _next;
            public bool Exhausted => _attempts >= Limit;

            public void Reset()
            {
                _token = null;
                _attempts = 0;
                _next = 0;
            }

            public bool Due(string token, long now)
            {
                if (string.IsNullOrEmpty(token)) return false;
                if (_token != token) { Reset(); _token = token; }
                if (Exhausted || now < _next) return false;
                _next = now + (500L << _attempts++);
                return true;
            }

            public void Observed(long now) => _next = Math.Max(_next, now + 2500);
        }

        public enum Step { Wait, Park, Listen, Join, SendMission, Manual }
        public readonly ulong Lobby;
        public readonly CampaignInvite Invite;
        public readonly bool Hosting;
        private int _phase = -1;
        private int _joined;
        private bool _parked, _started, _manual, _listenerReady, _mapReady;
        internal enum Transfer { Waiting, Ambiguous, Requested, Started, Loaded }
        internal Transfer Mission { get; private set; }
        internal bool Parking { get; private set; }
        internal bool Parked => _parked && !_manual && !Parking;
        internal void BeginPark() => Parking = true;
        internal bool ConfirmPark(bool stopped)
        {
            if (!Parking || !stopped || _manual) return false;
            Parking = false;
            return true;
        }
        private int _battlePhase, _encounter, _attempt;
        private string _progress;
        private double _since;

        public void Bind(int phase, int encounter, int attempt)
        {
            if (phase <= 0 || phase < _battlePhase) return;
            if (phase == _battlePhase && (_encounter != encounter || _attempt != attempt))
                throw new InvalidOperationException("Battle identity changed.");
            _battlePhase = phase;
            _encounter = encounter;
            _attempt = attempt;
        }

        public bool Stalled(string progress, double now)
        {
            if (_progress != progress) { _progress = progress; _since = now; }
            return progress != null && now - _since >= CampaignTiming.ProgressWarningSeconds;
        }

        public void ConfirmLoaded(string acknowledgement)
        {
            if (Hosting && _started && _phase == _battlePhase && acknowledgement == Listener(_phase))
                Mission = Transfer.Loaded;
        }

        public BattleParty(ulong lobby, CampaignInvite invite, bool hosting)
        {
            if (lobby == 0 || invite == null) throw new ArgumentException("Invalid campaign lobby.");
            Lobby = lobby;
            Invite = invite;
            Hosting = hosting;
        }

        public bool Matches(ulong lobby, ulong owner, ulong local, ulong first, ulong second, int limit) =>
            lobby == Lobby && owner == Invite.Host && local == (Hosting ? Invite.Host : Invite.Guest) && limit == 2 &&
            (first == Invite.Host && second == Invite.Guest || first == Invite.Guest && second == Invite.Host);

        public string Listener(int phase) => FormattableString.Invariant($"{Invite.Session:N}:{_encounter}:{_attempt}:{phase}");

        public bool CanLeaveMap(int phase) => !Hosting && !_manual && _phase == phase && _listenerReady;

        public bool CanLoadMap(int phase) => !Hosting && _phase == phase && _mapReady && Parked;

        internal bool Joined(MapFrame frame) =>
            !Hosting && !_manual && !Parking && _joined > 0 && _joined == _phase && _joined == _battlePhase &&
            _encounter > 0 && _attempt > 0 && frame != null && frame.Phase == "Battle" &&
            frame.PhaseId == _joined && frame.BattlePhase == _joined &&
            frame.Encounter == _encounter && frame.Attempt == _attempt;

        // A listener by itself is not a reason to unload a mission. Only the guest that
        // joined this battle can follow a later campaign frame out of it.
        public bool Returning => !_manual && _joined > 0 && _phase > _joined;

        internal bool CanRetryUnload(MapFrame frame) =>
            !Hosting && Returning && _joined == _battlePhase && _encounter > 0 && _attempt > 0 &&
            frame != null && frame.Phase != "Battle" && frame.PhaseId == _phase &&
            frame.BattlePhase == _joined && frame.Encounter == _encounter && frame.Attempt == _attempt;

        // A short encounter can end before the guest leaves the globe, even before
        // its first battle frame arrives. Only acknowledge a listener from a past phase.
        public int ReturnedPhase(string listener)
        {
            if (Hosting || !Parked || string.IsNullOrEmpty(listener)) return 0;
            int split = listener.LastIndexOf(':');
            return split >= 0 && int.TryParse(listener.Substring(split + 1), out int phase) &&
                phase > 0 && phase < _phase && (_battlePhase == 0 || _battlePhase == phase) &&
                listener == Listener(phase) ? phase : 0;
        }

        // Phase IDs are generated by CampaignLink and travel in authenticated map frames.
        // Ignore an old lobby announcement even if it arrives during a later encounter.
        public Step Advance(int phase, bool battle, bool sceneReady, string listener,
            bool established, bool sending, bool synchronized)
        {
            if (_manual) return Step.Manual;
            if (Parking) return Step.Wait;
            if (phase < _phase || phase <= 0) return Step.Wait;
            if (phase > _phase)
            {
                _phase = phase;
                _started = _listenerReady = _mapReady = false;
                Mission = Transfer.Waiting;
            }
            _mapReady = !battle && sceneReady;
            if (!battle)
            {
                if (_parked || !sceneReady) return Step.Wait;
                _joined = 0;
                _parked = true;
                return Step.Park;
            }
            // The guest keeps its globe until the host has actually loaded the mission.
            // The listener can arrive while the guest scene is still on screen.
            if (!Hosting && listener == Listener(phase)) _listenerReady = true;
            if (!sceneReady) return Step.Wait;
            if (!_started)
            {
                if (!_parked) return Disable();
                if (!Hosting && !_listenerReady) return Step.Wait;
                _started = true;
                _parked = false;
                if (!Hosting) _joined = phase;
                return Hosting ? Step.Listen : Step.Join;
            }
            if (!Hosting || !established || Mission == Transfer.Loaded) return Step.Wait;
            // The tactical plugin can initiate a transfer itself. Busy alone gives
            // no proof either way, so never issue a second send on a busy-to-idle edge.
            if (synchronized) Mission = Transfer.Started;
            if (Mission != Transfer.Waiting) return Step.Wait;
            if (sending) { Mission = Transfer.Ambiguous; return Step.Wait; }
            Mission = Transfer.Requested;
            return Step.SendMission;
        }

        public Step Disable()
        {
            _manual = true;
            return Step.Manual;
        }
    }
}
