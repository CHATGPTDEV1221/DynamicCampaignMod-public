using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal sealed class MapClient
    {
        private static bool Coordinate(double lat, double lon) =>
            lat >= -90 && lat <= 90 && lon >= -540 && lon <= 540;

        private readonly HashSet<int> _ids = new(), _hulls = new();
        private readonly HashSet<string> _keys = new();

        private bool Valid(MapFrame frame)
        {
            if (frame == null || string.IsNullOrEmpty(frame.Session) || frame.Revision <= 0 ||
                frame.Phase is not ("Map" or "Battle" or "Hold" or "Ready") || frame.PhaseId <= 0 ||
                !MapValidation.Finite(frame.Speed) || frame.Will == null ||
                frame.Ticks < 0 || frame.Ticks > System.DateTime.MaxValue.Ticks ||
                !Coordinate(frame.South, frame.West) || !Coordinate(frame.North, frame.East) ||
                frame.North <= frame.South || frame.East <= frame.West ||
                frame.Units == null || frame.Bases == null || frame.Tracks == null) return false;
            foreach (double value in frame.Will.Values) if (!MapValidation.Finite(value)) return false;
            var ids = _ids;
            var hulls = _hulls;
            ids.Clear();
            hulls.Clear();
            foreach (var unit in frame.Units)
            {
                if (unit == null || unit.Id <= 0 || !ids.Add(unit.Id) || unit.Route == null ||
                    unit.Patch != DetailPatch.Full || !MapValidation.Finite(unit.Fuel) ||
                    !MapValidation.Finite(unit.Damage) || !MapValidation.Finite(unit.Speed) ||
                    !Coordinate(unit.Lat, unit.Lon)) return false;
                if (unit.Hulls != null)
                {
                    if (unit.Airborne || unit.Hulls.Length != unit.Ships) return false;
                    foreach (var hull in unit.Hulls)
                        if (!hulls.Add(hull.Id) || !MapValidation.Finite(hull.Fuel)) return false;
                }
                foreach (var p in unit.Route)
                    if (p == null || !Coordinate(p.Lat, p.Lon)) return false;
            }
            var keys = _keys;
            keys.Clear();
            foreach (var b in frame.Bases)
                if (b?.Id == null || !keys.Add(b.Id) || !Coordinate(b.Lat, b.Lon)) return false;
            keys.Clear();
            foreach (var track in frame.Tracks)
                if (track == null || track.Key == null || !keys.Add(track.Key) || track.Types == null || track.Seen < 0 ||
                    !MapValidation.Finite(track.Speed) || !MapValidation.Finite(track.Course ?? 0) ||
                    track.Seen > System.DateTime.MaxValue.Ticks || !Coordinate(track.Lat, track.Lon)) return false;
            return frame.Air == null || (frame.Air.Station != null && frame.Air.Callsigns != null &&
                frame.Air.Fields != null && frame.Air.Decks != null && frame.Air.Pending != null);
        }

        // Only elapsed times on the same computer are comparable. No synchronized PC clocks required.
        internal const long StaleMilliseconds = 4000;
        internal static long Milliseconds() => (long)(System.Diagnostics.Stopwatch.GetTimestamp() *
            (1000.0 / System.Diagnostics.Stopwatch.Frequency));
        private readonly System.Func<long> _now;
        private long _updated, _syncStarted, _serial, _waiting, _recoveryStarted;
        private int _attempts;
        public long VerifiedSync { get; private set; }
        public long VerifiedRevision { get; private set; }
        public bool Backlogged { get; set; }
        private long _number;
        public readonly PendingCommands Pending = new PendingCommands();
        public MapClient(System.Func<long> now = null) { _now = now ?? Milliseconds; }
        public long Age => Frame == null ? 0 : _now() - _updated;
        public bool Waiting => _waiting != 0;
        public bool RecoveryTimedOut => _attempts > 3 || Waiting && _now() - _recoveryStarted >= 12000;

        public bool CheckLag()
        {
            if (Frame != null && Frame.Phase != "Battle" && Age >= StaleMilliseconds) Frozen = true;
            return Frozen && Frame != null;
        }

        public MapMessage RequestRefresh()
        {
            if (Waiting) { Pending.BindRecovery(_waiting); return null; }
            Frozen = true;
            _waiting = ++_serial;
            _syncStarted = _now();
            if (_attempts++ == 0) _recoveryStarted = _syncStarted;
            Pending.BindRecovery(_waiting);
            return new MapMessage { Resync = true, SyncId = _waiting };
        }
        public MapFrame Frame { get; private set; }
        internal readonly HashSet<string> ReadPrompts = new HashSet<string>();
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
            long sync = _waiting;
            if (sync != 0 && _now() - _syncStarted >= StaleMilliseconds)
            {
                _waiting = 0;
                return false;
            }
            if (!Receive(MapUpdates.Rebuild(message, Frame), message.Previous == 0))
            {
                _waiting = 0;
                return false;
            }
            if (sync != 0)
            {
                VerifiedSync = sync;
                VerifiedRevision = Frame.Revision;
            }
            return true;
        }

        public void Displayed(MapFrame frame)
        {
            if (frame != null && frame == Frame && !Frozen && frame.Revision >= VerifiedRevision) _attempts = 0;
        }

        public void Disconnect()
        {
            Frozen = true;
            _waiting = 0;
            Frame = null;
            _attempts = 0;
            VerifiedSync = VerifiedRevision = 0;
            Pending.Clear();
        }

        public bool Receive(MapFrame next, bool snapshot)
        {
            if (!Valid(next)) { Frozen = true; return false; }
            if (Frame != null && Frame.Session == next.Session && next.Revision <= Frame.Revision)
                return false;
            if (!snapshot && (Frozen || next.Session != Frame.Session || next.Revision != Frame.Revision + 1))
            {
                Frozen = true;
                return false;
            }
            Frame = next;
            _updated = _now();
            _waiting = 0;
            Frozen = false;
            return true;
        }

        public MapRequest Request(string action, double lat = 0, double lon = 0, int index = 0, int unitId = 0, string field = null)
        {
            if (CheckLag() || Frozen || Frame == null || Backlogged) return null;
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
                if (action.StartsWith("air-") ? Frame.Air == null : !flightRecovery && unit?.Controllable != true) return null;
            }
            return new MapRequest { Action = action, Lat = lat, Lon = lon, Index = index,
                ReceiverRevision = action == "refuel" ? Frame.Find(index)?.Revision : null,
                Launching = (action == "air-cancel" || action == "air-release") &&
                    Frame.Air.Pending.TryGetValue(index, out bool queued) ? queued : (bool?)null,
                Reserve = field != null && Frame.Air != null && Frame.Air.Fields.TryGetValue(field, out double reserve) ? reserve : (double?)null,
                Session = Frame.Session, Id = unit?.Id ?? 0, PhaseId = Frame.PhaseId,
                Number = ++_number, Observed = Frame.Revision, Revision = unit?.Revision ?? 0 };
        }
    }
}
