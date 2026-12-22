using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // A retained ID means the previous version of the unit is still present.
    // Absence from both lists removes a unit. Never send a campaign save to resync.
    internal sealed class MapUpdates
    {
        internal const int MaxFramesBetweenSnapshots = 50;
        private const int SnapshotMilliseconds = 5000;
        private long _snapshotTime, _snapshotRevision;
        public MapFrame Latest { get; private set; }
        private long _syncId;
        public void Reset(long syncId = 0)
        {
            Latest = null;
            _syncId = syncId;
        }

        private static bool Same(MapUnit old, MapUnit next)
        {
            if (old.Port != next.Port || old.Detail != next.Detail || old.Id != next.Id || old.Revision != next.Revision || old.Name != next.Name ||
                old.Mission != next.Mission || old.Lat != next.Lat || old.Lon != next.Lon ||
                old.Speed != next.Speed || old.Controllable != next.Controllable || old.Ships != next.Ships ||
                old.Airborne != next.Airborne || old.Convoy != next.Convoy || old.Fuel != next.Fuel ||
                old.Damage != next.Damage || old.Route.Count != next.Route.Count) return false;
            for (int i = 0; i < old.Route.Count; i++)
            {
                var a = old.Route[i];
                var b = next.Route[i];
                if (a.Lat != b.Lat || a.Lon != b.Lon || a.Waypoint != b.Waypoint) return false;
            }
            return true;
        }

        internal static string Digest(MapFrame frame)
        {
            using var sha = SHA256.Create();
            // Feed the same BOM-free UTF-8 JSON directly to the digest. Avoid a
            // second full-frame UTF-16 string and byte array on both machines.
            using (var sink = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 4096))
                MapTransport.Serializer().Serialize(writer, frame);
            return Convert.ToBase64String(sha.Hash);
        }

        public MapMessage Publish(MapFrame next, long? nowMilliseconds = null)
        {
            next.Units.Sort((a, b) => a.Id.CompareTo(b.Id));
            var previous = Latest;
            Latest = next;
            var message = new MapMessage { Frame = next, Digest = Digest(next), SyncId = _syncId };
            _syncId = 0;
            long now = nowMilliseconds ?? MapClient.Milliseconds();
            long frames = next.Revision - _snapshotRevision;
            // Keep the existing sparse battle snapshots. On the globe limit both
            // real time and the number of deltas a stalled guest might have to buffer.
            bool full = previous == null || next.Session != previous.Session || next.PhaseId != previous.PhaseId ||
                (next.Phase == "Battle" ? frames >= 25 :
                    now - _snapshotTime >= SnapshotMilliseconds || frames >= MaxFramesBetweenSnapshots);
            if (full || previous.LayerHash != next.LayerHash) message.Layers = next.Layers;
            if (full)
            {
                _snapshotTime = now;
                _snapshotRevision = next.Revision;
                return message;
            }
            message.Previous = previous.Revision;
            var patch = message.Frame = next.CopyHeader();
            if (next.Panels != null && next.Panels.Length == previous.Panels?.Length)
                patch.Panels = next.Panels.Select((p, i) => p == previous.Panels[i] ? null : p).ToArray();
            var old = previous.Units.ToDictionary(u => u.Id);
            var unchanged = new List<int>();
            patch.Units = new List<MapUnit>();
            foreach (var unit in next.Units)
            {
                if (old.TryGetValue(unit.Id, out MapUnit prior) && Same(prior, unit)) unchanged.Add(unit.Id);
                else patch.Units.Add(unit);
            }
            message.Retained = unchanged.ToArray();
            if (next.Prompts == previous.Prompts)
            {
                message.SamePrompts = true;
                patch.Prompts = null;
            }
            if (next.Admiralty == previous.Admiralty)
            {
                message.SameAdmiralty = true;
                patch.Admiralty = null;
            }
            if (next.Air != null && previous.Air != null && next.Air.Station == previous.Air.Station &&
                next.Air.Fields.SequenceEqual(previous.Air.Fields) && next.Air.Decks.SequenceEqual(previous.Air.Decks) &&
                next.Air.Pending.SequenceEqual(previous.Air.Pending) && next.Air.Callsigns.SequenceEqual(previous.Air.Callsigns))
            {
                message.SameAir = true;
                patch.Air = null;
            }
            message.SameBases = next.Bases.Count == previous.Bases.Count && next.Bases.Zip(previous.Bases,
                (a, b) => a.Id == b.Id && a.Owner == b.Owner && a.Name == b.Name && a.Friendly == b.Friendly && a.Lat == b.Lat && a.Lon == b.Lon).All(x => x);
            if (message.SameBases) patch.Bases = new List<MapBase>();
            message.SameTracks = next.Tracks.Count == previous.Tracks.Count && next.Tracks.Zip(previous.Tracks,
                (a, b) => a.Key == b.Key && a.Kind == b.Kind && a.Count == b.Count && a.Identified == b.Identified && a.Side == b.Side &&
                    a.Source == b.Source && a.ReportBase == b.ReportBase && a.Course == b.Course && a.Speed == b.Speed &&
                    a.Stopped == b.Stopped && a.Convoy == b.Convoy && a.DatumKind == b.DatumKind && a.Bearing == b.Bearing &&
                    a.Inner == b.Inner && a.Outer == b.Outer && a.HalfAngle == b.HalfAngle &&
                    a.Nation == b.Nation && a.Types.SequenceEqual(b.Types) && a.Label == b.Label && a.Seen == b.Seen && a.Lat == b.Lat && a.Lon == b.Lon).All(x => x);
            if (message.SameTracks) patch.Tracks = new List<MapTrack>();
            return message;
        }

        public static MapFrame Rebuild(MapMessage message, MapFrame previous)
        {
            var frame = message.Frame?.CopyHeader();
            if (frame == null || message.Digest == null) return null;
            if (message.Previous != 0)
            {
                if (previous == null || previous.Revision != message.Previous || previous.Session != frame.Session ||
                    message.Retained == null || message.Retained.Length > previous.Units.Count || frame.Units == null) return null;
                var retained = new HashSet<int>(message.Retained);
                var units = previous.Units.Where(u => retained.Contains(u.Id)).ToList();
                if (units.Count != message.Retained.Length || frame.Units.Any(u => u == null)) return null;
                units.AddRange(frame.Units);
                units.Sort((a, b) => a.Id.CompareTo(b.Id));
                frame.Units = units;
                if (frame.Panels != null && frame.Panels.Length == previous.Panels?.Length)
                    frame.Panels = frame.Panels.Select((p, i) => p ?? previous.Panels[i]).ToArray();
                if (message.SameAir) frame.Air = previous.Air;
                if (message.SameAdmiralty) frame.Admiralty = previous.Admiralty;
                if (message.SamePrompts) frame.Prompts = previous.Prompts;
                if (message.SameBases) frame.Bases = previous.Bases;
                if (message.SameTracks) frame.Tracks = previous.Tracks;
            }
            if (message.Layers != null)
            {
                if (frame.LayerHash != MapLayers.Hash(message.Layers)) return null;
                frame.Layers = message.Layers;
            }
            else if (frame.LayerHash != null)
            {
                if (message.Previous == 0 || previous.LayerHash != frame.LayerHash || previous.Layers == null) return null;
                frame.Layers = previous.Layers;
            }
            return Digest(frame) == message.Digest ? frame : null;
        }
    }
}
