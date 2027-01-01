using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal sealed class MapClient
    {
        private readonly MapValidation _validation = new MapValidation();
        private readonly FrameStrings _strings = new();
        // Only elapsed times on the same computer are comparable. No synchronized PC clocks required.
        internal const long StaleMilliseconds = 4000;
        internal static long Milliseconds() => (long)(System.Diagnostics.Stopwatch.GetTimestamp() *
            (1000.0 / System.Diagnostics.Stopwatch.Frequency));
        private readonly System.Func<long> _now;
        private long _updated, _syncStarted, _serial, _waiting, _recoveryStarted;
        private int _attempts, _projectionFailures;
        public long VerifiedSync { get; private set; }
        public long VerifiedRevision { get; private set; }
        public long PresentedSync { get; private set; }
        internal long PresentedRevision { get; private set; }
        private MapFrame _presented;

        // Never approve a carrier transfer using a picture that has not yet
        // reached the screen. Only a click between projection and display
        // needs an earlier landing decision. Reuse the same boarding rules.
        internal bool LandingShown(Sim.CampaignSim sim, State.Flight flight, Geo.GeoPoint point, bool append, int? moved)
        {
            if (_presented == null || Frame == null) return false;
            if (_presented == Frame) return true;
            var unit = _presented.Find(flight.Id);
            if (unit == null || unit.Revision != Frame.Find(flight.Id)?.Revision) return false;
            return AirCommand.SameLanding(sim, _presented, flight, point, append, moved);
        }
        internal readonly RouteQueue Routes = new();
        internal readonly ReportArchive Reports = new();
        public bool RepairPending => VerifiedSync > PresentedSync;
        private bool _displayFailed, _triedDisplayRepair;
        private int _failedPresentations;
        private long _firstFailure;
        internal bool DisplayStuck => _failedPresentations >= 3 && Frame?.Phase != "Battle" &&
            _now() - _firstFailure >= StaleMilliseconds;
        internal bool TryDisplayRepair()
        {
            if (_triedDisplayRepair || !DisplayStuck || Frozen || Waiting || Backlogged) return false;
            _triedDisplayRepair = true;
            return true;
        }

        private void ClearDisplayFailures()
        {
            _displayFailed = _triedDisplayRepair = false;
            _failedPresentations = 0;
        }
        private (string Session, long Sync, int Phase) _shownPanels;
        // A new phase can arrive between two UI ticks. Only a picture in
        // this phase may enable input. Ordinary newer positions can still
        // use the same visible controls while the map catches up.
        private bool PhasePending => VerifiedSync > 0 && (_presented == null || _presented.Session != Frame.Session ||
            _presented.PhaseId != Frame.PhaseId || _presented.Phase != Frame.Phase);
        public bool InputReady => Frame != null && !Frozen && !Backlogged && !RepairPending &&
            !PhasePending && !_displayFailed && _projectionFailures == 0;
        public bool Backlogged { get; set; }
        internal bool Synchronized => InputReady && !Frame.Joining && Frame.Phase != "Battle" &&
            PresentedSync > 0 && PresentedSync == VerifiedSync && PresentedRevision == Frame.Revision;
        // A newer packet can arrive between display and OnGUI on every tick.
        // Ready belongs to the displayed return phase, not to a moving frame.
        private long _readyUntil;
        internal bool CanResume => InputReady && !Frame.Joining && Frame.Phase == "Ready" &&
            PresentedSync > 0 && PresentedSync == VerifiedSync && Now < _readyUntil;

        internal MapRequest ResumeRequest()
        {
            if (!CanResume || Pending.Blocked("ready")) return null;
            var request = Request("ready");
            if (request == null) return null;
            request.Observed = PresentedRevision;
            request.Exclusive = "ready";
            return request;
        }

        internal string DisplayStatus => Frame == null || Waiting || Frozen ? "Waiting for a fresh map" :
            DisplayStuck ? "The map or a panel could not be displayed. Retry map synchronization or reconnect." :
            Backlogged ? "Catching up on queued map updates" :
            RepairPending || PhasePending || _displayFailed || _projectionFailures > 0 ? "Waiting for the map and panels to display" :
            Frame.Joining ? "Waiting for the host to confirm the guest map" : null;
        private long _number, _nextDisplay, _lastProgress, _planUntil;

        // Piggyback on real display proofs. No extra command, and an
        // interrupted or closed planner stops requesting options on its own.
        internal void PlanningCoasts()
        {
            long now = _now();
            if (now >= _planUntil) _nextDisplay = 0;
            _planUntil = now + 2500;
        }

        internal void EndPlanning() => _planUntil = 0;
        private string _lastDeployment;

        // A failed display can withdraw the last deployment, but cannot
        // claim to have shown the new picture or release a join hold.
        internal MapRequest WithdrawDeployment()
        {
            if (_lastDeployment == null || Frame?.Phase != "Hold" || Frame.Joining || Frozen || RepairPending)
                return null;
            _lastDeployment = null;
            return new MapRequest { Session = Frame.Session, PhaseId = Frame.PhaseId, Observed = _lastProgress,
                Action = "displayed", Number = ++_number, DisplayedSync = PresentedSync };
        }

        internal MapRequest DisplayAcknowledgement(string visibleDeployment = null)
        {
            // A withdrawal only revokes the previous proof. Backlog must
            // never grant readiness or advance the displayed revision.
            if (Backlogged) return WithdrawDeployment();
            if (!InputReady || Frame.Revision != PresentedRevision || PresentedSync <= 0 || Frame.Phase == "Battle")
                return null;
            if (Frame.Phase != "Hold" || Frame.Joining || Frame.DeploymentRevision <= 0)
                visibleDeployment = null;
            bool changed = visibleDeployment != _lastDeployment;
            // Held screens also need progress feedback. A null deployment
            // proves display only and never authorizes a launch or resume.
            if (!changed && _now() < _nextDisplay) return null;
            // A panel can close between map packets. A withdrawal may reuse
            // the last revision, but it can never grant or extend permission.
            if (!Frame.Joining && PresentedRevision <= _lastProgress && !(changed && visibleDeployment == null))
                return null;
            _lastProgress = PresentedRevision;
            _lastDeployment = visibleDeployment;
            _nextDisplay = _now() + 1000;
            return new MapRequest { Session = Frame.Session, PhaseId = Frame.PhaseId, Observed = Frame.Revision,
                Action = "displayed", Number = ++_number, DisplayedSync = PresentedSync,
                DisplayedDeployment = visibleDeployment, PlanCoasts = Frame.Phase == "Map" && _now() < _planUntil };
        }
        public readonly PendingCommands Pending = new PendingCommands();
        internal readonly GuestRenames Renames = new GuestRenames();
        internal readonly SharedDrawings Chart = new SharedDrawings();
        private string _lastWarning;
        private int _warnedOrder;

        // The clock already shows pauses and synchronization. Alert once when
        // something needs attention, with the details retained in Ctrl+F6.
        internal string TakeWarning(bool checkingLobby, bool delayed)
        {
            string warning = checkingLobby ? "Verifying the Steam lobby. Campaign orders are paused." :
                delayed ? "Campaign connection delayed. Check Ctrl+F6." :
                DisplayStuck ? "Map display stalled. Open Ctrl+F6 to retry or reconnect." :
                Pending.Feedback.Issues > 0 ? "Review order notices in Ctrl+F6." :
                Chart.Problem != null ? "Review your chart draft in Ctrl+F6." :
                Renames.Review != null ? "Review the pending rename in Ctrl+F6." : null;
            int order = !checkingLobby && !delayed && Pending.Feedback.Issues > 0 ? Pending.Feedback.IssueRevision : 0;
            if (warning == _lastWarning && order == _warnedOrder) return null;
            _warnedOrder = order;
            _lastWarning = warning;
            return warning;
        }
        public MapClient(System.Func<long> now = null) { _now = now ?? Milliseconds; }
        internal long Now => _now();
        public long Age => Frame == null ? 0 : _now() - _updated;
        public bool Waiting => _waiting != 0;
        internal bool RetryDue => Waiting && _attempts < 3 && _now() - _syncStarted >= StaleMilliseconds &&
            _now() - _recoveryStarted < 12000;
        public bool RecoveryTimedOut => _projectionFailures > 3 || _attempts > 3 ||
            Waiting && _now() - _recoveryStarted >= 12000;

        public bool CheckLag()
        {
            if (Frame != null && Frame.Phase != "Battle" && Age >= StaleMilliseconds) Frozen = true;
            return Frozen && Frame != null;
        }

        public MapMessage RequestRefresh(bool rejoin = false)
        {
            Reports.Cancel(interrupted: true);
            if (rejoin)
            {
                // Supersede any ordinary refresh sent before membership was lost.
                _waiting = 0;
                _attempts = 0;
                _nextDisplay = 0;
            }
            if (Waiting && !RetryDue) { Pending.BindRecovery(_waiting); return null; }
            Routes.Clear();
            Frozen = true;
            _waiting = ++_serial;
            _syncStarted = _now();
            if (_attempts++ == 0) _recoveryStarted = _syncStarted;
            Pending.BindRecovery(_waiting);
            bool stalled = Frame?.Phase == "Map" && (Age >= StaleMilliseconds || _projectionFailures != 0 || DisplayStuck);
            return new MapMessage { Resync = true, Rejoin = rejoin || stalled, SyncId = _waiting };
        }
        public MapFrame Frame { get; private set; }
        internal readonly SharedPapers Papers = new();
        internal readonly SharedBriefings Briefings = new SharedBriefings();
        internal readonly HashSet<string> ReadPrompts = new HashSet<string>();

        // A tactical return rebuilds the guest simulation, but retains this seat.
        // Reading the outcome is local to the player and the current session.
        private string OutcomeKey(State.CampaignState state) =>
            $"outcome/{Frame?.Session}/{state.VictoryAt.Ticks}/{state.EndedBy}/{state.Victor}";

        internal void ReadOutcome(State.CampaignState state)
        {
            if (state.Decided) ReadPrompts.Add(OutcomeKey(state));
        }

        internal bool AlreadyReadOutcome(State.CampaignState state) =>
            state.Decided && ReadPrompts.Contains(OutcomeKey(state));
        public bool Frozen { get; private set; } = true;

        public bool Apply(MapMessage message)
        {
            if (message == null || message.Frame == null) return false;
            // A previously queued full frame does not prove the host has seen a refresh request.
            if (Waiting && (message.SyncId != _waiting || message.Previous != 0)) return false;
            if (Frame != null && message.Frame?.Session == Frame.Session && message.Frame.Revision <= Frame.Revision)
                return true;
            if (Frame != null && message.Frame?.Session != Frame.Session)
            {
                Frozen = true;
                return false;
            }
            // If only the host saw the break, ask for a new verified refresh
            // before accepting any more data from this publication sequence.
            if (!Waiting && message.Frame.ResumeRevision > (Frame?.ResumeRevision ?? 0))
            {
                Frozen = true;
                Routes.Clear();
                return false;
            }
            long sync = _waiting;
            if (sync != 0 && _now() - _syncStarted >= StaleMilliseconds)
            {
                _waiting = 0;
                return false;
            }
            if (!Receive(MapUpdates.Rebuild(message, Frame, _strings), message.Previous == 0))
            {
                _waiting = 0;
                return false;
            }
            if (sync != 0)
            {
                _nextDisplay = 0;
                VerifiedSync = sync;
                VerifiedRevision = Frame.Revision;
                Frame.RepairSync = sync;
                // A verified response completes the network request even if Unity
                // is still loading. Pending commands wait for Displayed separately.
                _attempts = 0;
                _recoveryStarted = 0;
            }
            return true;
        }

        public void ProjectionFailed()
        {
            Frozen = true;
            _projectionFailures++;
        }

        // Maps can arrive faster than panel refreshes. Reuse a successful tick only
        // within the same phase and sync. A failed tick blocks display until a retry.
        internal bool PanelsReady(MapFrame frame, bool? refreshed)
        {
            if (frame == null || frame != Frame || Frozen) return false;
            var current = (frame.Session, VerifiedSync, frame.PhaseId);
            if (refreshed.HasValue) _shownPanels = refreshed.Value ? current : default;
            return _shownPanels == current;
        }

        public bool Displayed(MapFrame frame, bool succeeded = true, bool attempted = true)
        {
            if (frame == null || frame != Frame || Frozen || frame.Revision < VerifiedRevision) return false;
            if (RepairPending && frame.RepairSync != VerifiedSync) return false;
            // Keep decoding live frames so the next successful display can
            // recover without issuing a refresh for each failed UI update.
            _displayFailed = !succeeded;
            if (!succeeded)
            {
                if (attempted && _failedPresentations++ == 0) _firstFailure = _now();
                return false;
            }
            ClearDisplayFailures();
            _presented = frame;
            PresentedRevision = frame.Revision;
            PresentedSync = VerifiedSync;
            _readyUntil = frame.Phase == "Ready" && !frame.Joining ? _updated + StaleMilliseconds : 0;
            _projectionFailures = 0;
            return true;
        }

        // A tactical scene can replace the guest simulation while retaining
        // this seat. Reading a message is local, independent of the host.
        internal int LastNotice = -1;
        private int _seen;

        internal void LeavingMap(State.CampaignState state)
        {
            if (Frame != null && state.PlayerSideId == Frame.Side) _seen = state.FeedSeen;
        }

        internal int ReadCount(int current, int notable) => System.Math.Min(System.Math.Max(_seen, current), notable);

        private void ForgetPrompts()
        {
            LastNotice = -1;
            EndPlanning();
            _seen = 0;
            _lastWarning = null;
            Papers.Clear();
            Briefings.Clear();
            ReadPrompts.Clear();
        }

        public void Disconnect()
        {
            _strings.Clear();
            Frozen = true;
            _waiting = 0;
            Frame = null;
            _nextDisplay = _lastProgress = _readyUntil = 0;
            _lastDeployment = null;
            ClearDisplayFailures();
            _shownPanels = default;
            _attempts = _projectionFailures = 0;
            VerifiedSync = VerifiedRevision = PresentedSync = 0;
            Backlogged = false;
            _presented = null;
            PresentedRevision = 0;
            ForgetPrompts();
            Reports.Cancel();
            Routes.Clear(disconnect: true);
            Pending.Clear();
            Renames.Clear();
            Chart.Clear();
        }

        public bool Receive(MapFrame next, bool snapshot)
        {
            if (!_validation.Valid(next) || next.ResumeRevision < 0 || next.ResumeRevision > next.Revision ||
                Frame != null && next.Session == Frame.Session &&
                    (next.ResumeRevision < Frame.ResumeRevision || next.GroupSeed != Frame.GroupSeed))
            { Frozen = true; return false; }
            if (Frame != null && Frame.Session == next.Session && next.Revision <= Frame.Revision)
                return false;
            if (!snapshot && (Frozen || next.Session != Frame.Session || next.Revision != Frame.Revision + 1))
            {
                Frozen = true;
                return false;
            }
            if (Frame == null || Frame.Session != next.Session || Frame.PhaseId != next.PhaseId || next.Phase != "Map") Routes.Clear();
            else Routes.CheckUnits(next);
            if (Frame == null || Frame.Session != next.Session || Frame.PhaseId != next.PhaseId ||
                next.Joining || next.Phase != "Ready") _readyUntil = 0;
            if (Frame != null && Frame.Session != next.Session) ForgetPrompts();
            Frame = next;
            if (RepairPending) Frame.RepairSync = VerifiedSync;
            _updated = _now();
            _waiting = 0;
            Frozen = false;
            return true;
        }

        public MapRequest Request(string action, double lat = 0, double lon = 0, int index = 0, int unitId = 0, string field = null)
        {
            if (CheckLag() || !InputReady || Frame.Joining) return null;
            var unit = Frame.Find(unitId);
            if (action == "decision")
            {
                if (Frame.Phase != "Hold" && Frame.Phase != "Map") return null;
            }
            else if (action != "pause" && action != "ready")
            {
                if (Frame.Phase != "Map") return null;
                if ((action == "air-release" || action == "air-cancel") && Frame.Air?.Pending.ContainsKey(index) != true)
                    return null;
                bool flightRecovery = (action == "land" || action == "rtb") && unit?.Airborne == true && unit.Revision > 0;
                if (action.StartsWith("air-") ? Frame.Air == null : !flightRecovery && unit?.Controllable != true && !MapOrders.FormationOnly(unit, action)) return null;
            }
            return new MapRequest { Action = action, Lat = lat, Lon = lon, Index = index,
                ReceiverRevision = action is "refuel" or "cover" or "escort" or "follow" or "rendezvous" or "replenish" or "coverlanding"
                    ? Frame.Find(index)?.Revision : null,
                FlightRevision = (action == "air-cancel" || action == "air-release") &&
                    Frame.Air.Versions.TryGetValue(index, out var flight) ? flight.Revision : 0,
                Launching = (action == "air-cancel" || action == "air-release") &&
                    Frame.Air.Pending.TryGetValue(index, out bool queued) ? queued : (bool?)null,
                Reserve = field != null && Frame.Air != null && Frame.Air.Fields.TryGetValue(field, out double reserve) ? reserve : (double?)null,
                Session = Frame.Session, Id = unit?.Id ?? 0, PhaseId = Frame.PhaseId,
                Number = ++_number, Observed = Frame.Revision, Revision = unit?.Revision ?? 0 };
        }
    }
}
