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
        private readonly FrameStrings _strings = new();
        public MapFrame Latest { get; private set; }
        private long _syncId;
        public void Reset(long syncId = 0)
        {
            _strings.Clear();
            Latest = null;
            _syncId = syncId;
        }

        private static bool Same(MapUnit old, MapUnit next)
        {
            if (old.Port != next.Port || old.Detail != next.Detail || old.Id != next.Id || old.Revision != next.Revision || old.Name != next.Name ||
                old.FlightLabel != next.FlightLabel || old.FlightTip != next.FlightTip ||
                old.Mission != next.Mission || old.Lat != next.Lat || old.Lon != next.Lon ||
                old.Speed != next.Speed || old.Controllable != next.Controllable || old.Ships != next.Ships ||
                old.Airborne != next.Airborne || old.Convoy != next.Convoy || old.Fuel != next.Fuel ||
                old.Damage != next.Damage || old.Route.Count != next.Route.Count) return false;
            for (int i = 0; i < old.Route.Count; i++)
            {
                var a = old.Route[i];
                var b = next.Route[i];
                if (a.Lat != b.Lat || a.Lon != b.Lon || a.Waypoint != b.Waypoint || a.Stop != b.Stop) return false;
            }
            return true;
        }

        // Count the UTF-8 bytes already flowing into the digest. Normal publications
        // need no second serialization of the complete campaign.
        private sealed class Counter : Stream
        {
            internal long Bytes;
            public override void Write(byte[] buffer, int offset, int count) => Bytes += count;
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => Bytes;
            public override long Position { get => Bytes; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        internal static string Digest(MapFrame frame) => Digest(frame, out _);

        private static string Digest(MapFrame frame, out long bytes, FrameStrings strings = null)
        {
            using var sha = SHA256.Create();
            var counter = new Counter();
            using (var sink = new CryptoStream(counter, sha, CryptoStreamMode.Write))
            using (var writer = new StreamWriter(sink, new UTF8Encoding(false), 4096))
            {
                if (strings == null) MapTransport.Serializer().Serialize(writer, frame);
                else strings.Write(writer, frame);
            }
            bytes = counter.Bytes;
            return Convert.ToBase64String(sha.Hash);
        }

        private static bool Fits(MapMessage message)
        {
            var counter = new Counter();
            using (var writer = new StreamWriter(counter, new UTF8Encoding(false), 4096))
                MapTransport.Serializer().Serialize(writer, message);
            return counter.Bytes <= MapTransport.PayloadLimit;
        }

        // The queue may turn any ordinary delta into its complete parent picture.
        // Preflight that picture even when only a few bytes have changed.
        public MapMessage Publish(MapFrame next, long? nowMilliseconds = null, Func<MapMessage, bool> enqueue = null)
        {
            for (int i = 1; i < next.Units.Count; ++i)
                if (next.Units[i - 1].Id > next.Units[i].Id)
                {
                    next.Units.Sort((a, b) => a.Id.CompareTo(b.Id));
                    break;
                }
            var previous = Latest;
            long now = nowMilliseconds ?? MapClient.Milliseconds();
            long frames = next.Revision - _snapshotRevision;
            bool full = previous == null || next.Session != previous.Session || next.PhaseId != previous.PhaseId ||
                next.Revision != previous.Revision + 1 || (next.Phase == "Battle" ? frames >= 25 :
                    now - _snapshotTime >= SnapshotMilliseconds || frames >= MaxFramesBetweenSnapshots);
            if (previous == null || previous.Session != next.Session || previous.Side != next.Side || previous.FogOfWar != next.FogOfWar)
                _strings.Clear();
            var baseline = new MapMessage { Frame = next, Baseline = next, Layers = next.Layers,
                Fronts = next.Fronts, SyncId = _syncId, Digest = Digest(next, out long bytes, _strings) };
            // Each escaped UTF-16 unit needs at most six bytes. Reserve 1 KiB for
            // fixed fields and 64 bytes per unit for patch flags and retained IDs.
            // Near the limit, measure the actual envelope including all metadata.
            bool near = bytes + 6L * ((long)(next.Layers?.Length ?? 0) + (next.Fronts?.Length ?? 0)) +
                1024 + 64L * next.Units.Count >= MapTransport.PayloadLimit;
            if (near && !Fits(baseline))
            {
                if (next.Panels?.Length != 7) throw new InvalidDataException(MapTransport.TooLarge);
                var slim = MapBriefing.WithoutInlinePage(next.Panels[4]);
                if (slim == next.Panels[4]) throw new InvalidDataException(MapTransport.TooLarge);
                next.Panels = (string[])next.Panels.Clone();
                next.Panels[4] = slim;
                baseline.Digest = Digest(next);
                if (!Fits(baseline)) throw new InvalidDataException(MapTransport.TooLarge);
            }
            var message = full ? baseline : Delta(previous, next, baseline.Digest);
            if (!full && (near || message.MarkerChanges != null) && !Fits(message)) message = baseline;
            if (enqueue != null && !enqueue(message)) return null;
            if (message.Previous == 0)
            {
                _snapshotTime = now;
                _snapshotRevision = next.Revision;
            }
            Latest = next;
            _syncId = 0;
            return message;
        }

        private static MapMessage Delta(MapFrame previous, MapFrame next, string digest)
        {
            var message = new MapMessage { Baseline = next, Digest = digest };
            if (previous.LayerHash != next.LayerHash) message.Layers = next.Layers;
            if (previous.FrontHash != next.FrontHash)
            {
                message.MarkerChanges = MapLayers.MarkerPatch.Create(previous, next);
                if (message.MarkerChanges == null) message.Fronts = next.Fronts;
            }
            message.Previous = previous.Revision;
            var patch = message.Frame = next.CopyHeader();
            if (next.Panels != null && next.Panels.Length == previous.Panels?.Length)
                patch.Panels = next.Panels.Select((p, i) => p == previous.Panels[i] ? null : p).ToArray();
            int cursor = 0;
            var unchanged = new List<int>();
            patch.Units = new List<MapUnit>();
            foreach (var unit in next.Units)
            {
                while (cursor < previous.Units.Count && previous.Units[cursor].Id < unit.Id) cursor++;
                var prior = cursor == previous.Units.Count ? null : previous.Units[cursor];
                if (prior == null || prior.Id != unit.Id || prior.Airborne != unit.Airborne ||
                    prior.Detail != unit.Detail || !unit.SameHulls(prior, false))
                {
                    patch.Units.Add(unit);
                    continue;
                }
                bool sameFuel = unit.SameHulls(prior, true);
                if (sameFuel && Same(prior, unit)) { unchanged.Add(unit.Id); continue; }
                var changed = unit.Copy();
                changed.Patch = sameFuel ? DetailPatch.Reuse : DetailPatch.Fuel;
                changed.Detail = null;
                if (sameFuel) changed.Hulls = null;
                patch.Units.Add(changed);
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
                next.Air.Pending.SequenceEqual(previous.Air.Pending) && next.Air.Versions.SequenceEqual(previous.Air.Versions) &&
                next.Air.Callsigns.SequenceEqual(previous.Air.Callsigns))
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
                    a.Stopped == b.Stopped && a.Convoy == b.Convoy && ConvoySighting.Same(a.Cargo, b.Cargo) &&
                    AirliftSighting.Same(a.Airlift, b.Airlift) &&
                    a.DatumKind == b.DatumKind && a.Bearing == b.Bearing &&
                    a.Inner == b.Inner && a.Outer == b.Outer && a.HalfAngle == b.HalfAngle &&
                    a.FlightLabel == b.FlightLabel && a.FlightTip == b.FlightTip &&
                    a.Nation == b.Nation && a.Types.SequenceEqual(b.Types) && a.Label == b.Label && a.Seen == b.Seen && a.Lat == b.Lat && a.Lon == b.Lon).All(x => x);
            if (message.SameTracks) patch.Tracks = new List<MapTrack>();
            return message;
        }

        public static MapFrame Rebuild(MapMessage message, MapFrame previous, FrameStrings strings = null)
        {
            var frame = message.Frame?.CopyHeader();
            if (frame?.Units == null || message.Digest == null) return null;
            frame.CachedLand = null;
            if (message.Previous == 0)
            {
                int prior = 0;
                foreach (var u in frame.Units)
                {
                    if (u == null || u.Id <= prior || u.Patch != DetailPatch.Full) return null;
                    prior = u.Id;
                }
            }
            if (message.Previous != 0)
            {
                if (previous == null || previous.Revision != message.Previous || previous.Session != frame.Session ||
                    message.Retained == null || message.Retained.Length > previous.Units.Count || frame.Units == null) return null;
                if (frame.PhaseId != previous.PhaseId || frame.Revision != previous.Revision + 1) return null;
                // Both streams are already ordered by the publisher. Merge without
                // mutating either the received packet or the verified parent.
                var units = new List<MapUnit>(frame.Units.Count + message.Retained.Length);
                int i = 0, j = 0, cursor = 0, last = 0;
                while (i < message.Retained.Length || j < frame.Units.Count)
                {
                    var change = j < frame.Units.Count ? frame.Units[j] : null;
                    if (change == null && j < frame.Units.Count) return null;
                    bool retained = change == null || i < message.Retained.Length && message.Retained[i] < change.Id;
                    int id = retained ? message.Retained[i++] : frame.Units[j++].Id;
                    if (id <= last) return null;
                    last = id;
                    while (cursor < previous.Units.Count && previous.Units[cursor].Id < id) cursor++;
                    var old = cursor < previous.Units.Count ? previous.Units[cursor] : null;
                    if (retained || change.Patch != DetailPatch.Full)
                    {
                        if (old == null || old.Id != id) return null;
                        if (retained) { units.Add(old); continue; }
                        if (change.Detail != null || old.Airborne != change.Airborne || old.Ships != change.Ships) return null;
                        var copy = change.Copy();
                        if (copy.Patch == DetailPatch.Reuse && copy.Hulls == null) copy.Hulls = old.Hulls;
                        else if (copy.Patch != DetailPatch.Fuel || copy.Airborne || copy.Hulls == null ||
                            !copy.SameHulls(old, false)) return null;
                        copy.Detail = old.Detail;
                        copy.Patch = DetailPatch.Full;
                        units.Add(copy);
                    }
                    else units.Add(change);
                }
                frame.Units = units;
                if (frame.Panels != null && frame.Panels.Length == previous.Panels?.Length)
                    frame.Panels = frame.Panels.Select((p, i) => p ?? previous.Panels[i]).ToArray();
                if (message.SameAir) frame.Air = previous.Air;
                if (message.SameAdmiralty) frame.Admiralty = previous.Admiralty;
                if (message.SamePrompts) frame.Prompts = previous.Prompts;
                if (message.SameBases) frame.Bases = previous.Bases;
                if (message.SameTracks) frame.Tracks = previous.Tracks;
            }
            // Reuse is valid only against the verified parent of this delta.
            bool Section(string payload, string hash, string previousHash, string prior, out string result)
            {
                result = payload;
                if (payload != null) return hash == MapLayers.Hash(payload);
                if (hash == null) return true;
                if (message.Previous == 0 || previousHash != hash || prior == null) return false;
                result = prior;
                return true;
            }
            if (!Section(message.Layers, frame.LayerHash, previous?.LayerHash, previous?.Layers, out frame.Layers)) return null;
            if (message.MarkerChanges != null)
            {
                if (message.Previous == 0 || message.SyncId != 0 || message.Fronts != null ||
                    !message.MarkerChanges.Restore(previous, frame)) return null;
            }
            else
            {
                if (!Section(message.Fronts, frame.FrontHash, previous?.FrontHash, previous?.Fronts, out frame.Fronts)) return null;
                if (message.Fronts == null && message.Previous != 0) frame.CachedLand = previous.CachedLand;
            }
            if (message.SyncId != 0 || previous == null || previous.Session != frame.Session ||
                previous.Side != frame.Side || previous.FogOfWar != frame.FogOfWar)
                strings?.Clear();
            return Digest(frame, out _, strings) == message.Digest ? frame : null;
        }
    }
}
