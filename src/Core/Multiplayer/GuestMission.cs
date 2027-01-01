using System;
using System.Collections;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // LeaveForBattle yields once per frame while Unity releases the campaign.
    // Step the owned iterator explicitly. A failed native removal must not
    // leave the guest repeatedly detaching the same map for the same listener.
    internal sealed class GuestMapExit
    {
        internal enum Result { Waiting, Left, Failed }
        private IEnumerator _unload;
        private readonly Func<bool> _released;
        internal GuestMapExit(IEnumerator unload, Func<bool> released)
        {
            _unload = unload;
            _released = released;
        }

        internal Result Tick()
        {
            if (_unload == null) return Result.Failed;
            try
            {
                if (_unload.MoveNext()) return Result.Waiting;
                _unload = null;
                return _released() ? Result.Left : Result.Failed;
            }
            catch (Exception)
            {
                _unload = null;
                return Result.Failed;
            }
        }
    }

    // One accepted invitation, one tactical join, one newly loaded scene.
    // Neither a lobby listener nor the globally active mission is ownership.
    internal sealed class GuestMission
    {
        private readonly BattleParty _party;
        private readonly string _session;
        private readonly int _phase, _encounter, _attempt;
        private int? _scene;
        private object _mission;
        private bool _transfer, _exiting;
        private string _transferState;
        internal bool Changed { get; private set; }
        internal bool Released { get; private set; }
        internal bool AwaitingScene => !_scene.HasValue && !Changed;

        internal GuestMission(BattleParty party, MapFrame frame, string transferState = "Idle")
        {
            if (party == null || !party.Joined(frame) || string.IsNullOrEmpty(frame.Session))
                throw new InvalidOperationException("The deployment changed during tactical connection.");
            _transferState = transferState;
            _party = party;
            _session = frame.Session;
            _phase = frame.BattlePhase;
            _encounter = frame.Encounter;
            _attempt = frame.Attempt;
        }

        internal bool Current(BattleParty party, MapFrame frame) => !Changed && party == _party &&
            frame != null && frame.Session == _session && frame.BattlePhase == _phase &&
            frame.Encounter == _encounter && frame.Attempt == _attempt;

        internal void ObserveTransfer(bool receiving, string state)
        {
            if (Released || Changed) return;
            if (receiving || !string.IsNullOrEmpty(state) && state != "Idle" && state != _transferState)
                _transfer = true;
            _transferState = state;
        }

        internal bool Verified => _transfer && !Changed;

        internal void Opened(int handle)
        {
            if (_scene.HasValue || Released) Changed = true;
            else _scene = handle;
        }

        internal void Closed(int handle)
        {
            if (_scene == handle) Released = true;
        }

        internal bool Observe(int handle, object mission)
        {
            if (Changed || Released || !_scene.HasValue || mission == null) return false;
            if (_scene != handle || _mission != null && !ReferenceEquals(_mission, mission))
            {
                Changed = true;
                return false;
            }
            _mission = mission;
            return _transfer;
        }

        internal bool Loaded(BattleParty party, MapFrame frame, int handle, object mission) =>
            Current(party, frame) && party.Joined(frame) && Observe(handle, mission);

        internal bool BeginExit(BattleParty party, MapFrame frame, int handle, object mission)
        {
            if (_exiting || !Current(party, frame) || !party.CanRetryUnload(frame) || !Observe(handle, mission)) return false;
            _exiting = true;
            return true;
        }

        internal bool CanReturn(BattleParty party, MapFrame frame, bool idle)
        {
            if (!Current(party, frame) || frame.Phase == "Battle" || frame.PhaseId <= _phase) return false;
            // After Join an idle-looking tick is not a cancellation. An old
            // loader can still be receiving the mission behind a busy frame.
            return idle && Released;
        }
    }
}
