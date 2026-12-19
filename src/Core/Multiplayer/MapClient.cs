using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal sealed class MapClient
    {
        private static bool Coordinate(double lat, double lon) =>
            lat >= -90 && lat <= 90 && lon >= -540 && lon <= 540;

        private static bool Valid(MapFrame frame)
        {
            if (frame == null || string.IsNullOrEmpty(frame.Session) || frame.Revision <= 0 ||
                frame.Ticks < 0 || frame.Ticks > System.DateTime.MaxValue.Ticks ||
                !Coordinate(frame.South, frame.West) || !Coordinate(frame.North, frame.East) ||
                frame.North <= frame.South || frame.East <= frame.West ||
                frame.Units == null || frame.Bases == null || frame.Tracks == null) return false;
            var ids = new HashSet<int>();
            foreach (var unit in frame.Units)
            {
                if (unit == null || unit.Id <= 0 || !ids.Add(unit.Id) || unit.Route == null ||
                    !Coordinate(unit.Lat, unit.Lon)) return false;
                foreach (var p in unit.Route)
                    if (p == null || !Coordinate(p.Lat, p.Lon)) return false;
            }
            foreach (var b in frame.Bases)
                if (b == null || !Coordinate(b.Lat, b.Lon)) return false;
            foreach (var track in frame.Tracks)
                if (track == null || track.Key == null || track.Types == null || track.Seen < 0 ||
                    track.Seen > System.DateTime.MaxValue.Ticks || !Coordinate(track.Lat, track.Lon)) return false;
            if (frame.Air != null && (frame.Air.Choices == null || frame.Air.Pending == null ||
                frame.Air.Choices.Exists(c => c?.Loads == null || c.Loads.Count == 0) ||
                frame.Air.Pending.Exists(p => p == null || p.ReadyAt < 0 || p.ReadyAt > System.DateTime.MaxValue.Ticks)))
                return false;
            return frame.Assigned == 0 || ids.Contains(frame.Assigned);
        }

        // Only elapsed times on the same computer are comparable. No synchronized PC clocks required.
        internal const long StaleMilliseconds = 4000;
        internal static long Milliseconds() => (long)(System.Diagnostics.Stopwatch.GetTimestamp() *
            (1000.0 / System.Diagnostics.Stopwatch.Frequency));
        private readonly System.Func<long> _now;
        private long _updated, _syncStarted, _serial, _waiting;
        private long _number;
        public MapClient(System.Func<long> now = null) { _now = now ?? Milliseconds; }
        public long Age => Frame == null ? 0 : _now() - _updated;
        public bool Waiting => _waiting != 0;
        public bool RecoveryTimedOut => Waiting && _now() - _syncStarted >= 12000;

        public bool CheckLag()
        {
            if (Frame != null && Frame.Phase != "Battle" && Age >= StaleMilliseconds) Frozen = true;
            return Frozen && Frame != null;
        }

        public MapMessage RequestRefresh()
        {
            if (Waiting) return null;
            Frozen = true;
            _waiting = ++_serial;
            _syncStarted = _now();
            return new MapMessage { Resync = true, SyncId = _waiting };
        }
        public MapFrame Frame { get; private set; }
        public bool Frozen { get; private set; } = true;

        public bool Apply(MapMessage message)
        {
            // A previously queued full frame does not prove the host has seen a refresh request.
            if (Waiting && (message.SyncId != _waiting || message.Previous != 0)) return false;
            if (Frame != null && message.Frame?.Session == Frame.Session && message.Frame.Revision <= Frame.Revision)
                return true;
            if (Frame != null && message.Frame?.Session != Frame.Session)
            {
                Frozen = true;
                return false;
            }
            return Receive(MapUpdates.Rebuild(message, Frame), message.Previous == 0);
        }

        public void Disconnect()
        {
            Frozen = true;
            _waiting = 0;
            Frame = null;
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

        public MapRequest Request(string action, double lat = 0, double lon = 0, int index = 0, int flightId = 0)
        {
            if (CheckLag() || Frozen || Frame == null) return null;
            var unit = Frame.Find(flightId == 0 ? Frame.Assigned : flightId);
            if (action != "pause" && action != "ready" && (Frame.Phase != "Map" ||
                (action.StartsWith("air-") ? Frame.Air == null : unit == null || !unit.Controllable))) return null;
            return new MapRequest { Action = action, Lat = lat, Lon = lon, Index = index,
                Session = Frame.Session, Id = unit?.Id ?? 0, Lease = Frame.Lease, PhaseId = Frame.PhaseId,
                Number = ++_number, Observed = Frame.Revision, Revision = unit?.Revision ?? 0 };
        }
    }
}
