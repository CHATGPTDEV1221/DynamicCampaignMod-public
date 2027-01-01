using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Slow-changing layers are transferred once per change. Geometry comes from the
    // matching local campaign and terrain. No AI memory or hidden order of battle.
    internal sealed class MapLayers
    {
        public sealed class Lane
        {
            public string Side, From, To;
            public bool TopUp;
            public LaneRole Role;
        }
        public sealed class Segment
        {
            public string Id;
            public double Quality, Target;
            public List<LaneCause> Causes;
        }
        public sealed class Sinking
        {
            public long Ticks;
            public double? FriendlyTonnes;
            public double Lat, Lon;
        }
        public sealed class Marker
        {
            public string Id, Name, Side, Nation, Type, Attack;
            [Newtonsoft.Json.JsonProperty("Corps", NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
            public string DisplayCorps;
            [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
            public string IdentifiedName;
            [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
            public int Namesake;
            [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
            public int BlindPart;
            [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
            public bool AttackingLine;
            public int Cell;
            public double Lat, Lon, Strength, Organisation;
            public CounterKnowledge Known;
            public bool Brigade;
            [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
            public bool UnderAttack;
            [Newtonsoft.Json.JsonProperty("Status")]
            public FormationStatus? Friendly;
            // Public plate readout only when fog is off. Never include the
            // destination, planned route or command behind the posture.
            [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
            public FormationStatus? Observed;

            internal Marker Copy() => (Marker)MemberwiseClone();
        }

        public List<Lane> Routes;
        public List<Segment> Segments;
        public List<Sinking> Crosses;
        public sealed class Land
        {
            public SortedDictionary<int, string> Owners = new SortedDictionary<int, string>();
            public List<Marker> Markers = new List<Marker>();
            public long Hour;

            // A cached decode belongs to one exact serialized picture.
            [Newtonsoft.Json.JsonIgnore] internal string Content { get; private set; }
            [Newtonsoft.Json.JsonIgnore] internal string Digest { get; private set; }

            // The verified JSON string belongs to this picture. Only the scratch
            // buffer is shared between successive serializations on this thread.
            [ThreadStatic] private static StringBuilder _buffer;

            internal void Encode()
            {
                var buffer = _buffer ?? new StringBuilder();
                _buffer = null;
                using var text = new StringWriter(buffer, System.Globalization.CultureInfo.InvariantCulture);
                MapTransport.Serializer().Serialize(text, this);
                Content = text.ToString();
                if (buffer.Capacity <= 65536) _buffer = buffer.Clear();
                Digest = Hash(Content);
            }

            internal bool Matches(MapFrame frame) =>
                Content != null && ReferenceEquals(Content, frame.Fronts) && Digest == frame.FrontHash;

            internal static Land Read(MapFrame frame)
            {
                if (frame.CachedLand?.Matches(frame) == true) return frame.CachedLand;
                if (frame.Fronts == null || Hash(frame.Fronts) != frame.FrontHash)
                    throw new InvalidDataException("Land layer mismatch.");
                var land = GuestProjection.Unpack<Land>(frame.Fronts);
                if (land == null) throw new InvalidDataException("Missing land layer.");
                land.Content = frame.Fronts;
                land.Digest = frame.FrontHash;
                return land;
            }
        }

        internal sealed class MarkerEdit
        {
            public int Index = -1;
            public Marker Value;
        }

        // Only replace known markers in their existing slots. A visibility,
        // roster, ordering or border change always travels as a whole layer.
        internal sealed class MarkerPatch
        {
            private const int Limit = 32;
            public string Parent;
            public long Hour = -1;
            public List<MarkerEdit> Edits = new();

            [Newtonsoft.Json.JsonIgnore]
            internal bool Bounded => Edits != null && Edits.Count > 0 && Edits.Count <= Limit;

            private static bool SameIdentity(Marker old, Marker next, MapFrame view) =>
                old != null && next != null && !string.IsNullOrEmpty(old.Id) && old.Id == next.Id &&
                old.Side == next.Side && old.Known == CounterKnowledge.Exact && next.Known == old.Known &&
                (next.Side == view.Side ? next.Friendly.HasValue && next.Observed == null : !view.FogOfWar && next.Attack == null && !next.UnderAttack && !next.Friendly.HasValue && next.Observed.HasValue);

            internal static MarkerPatch Create(MapFrame previous, MapFrame next)
            {
                var before = previous.CachedLand;
                var after = next.CachedLand;
                if (before?.Matches(previous) != true || after?.Matches(next) != true || previous.Side != next.Side ||
                    previous.FogOfWar != next.FogOfWar || previous.Campaign != next.Campaign ||
                    before.Markers.Count != after.Markers.Count || !before.Owners.SequenceEqual(after.Owners)) return null;

                var patch = new MarkerPatch { Parent = previous.FrontHash, Hour = after.Hour };
                for (int i = 0; i < after.Markers.Count; i++)
                {
                    var marker = after.Markers[i];
                    // The publisher replaces changed values and never edits a published marker.
                    if (ReferenceEquals(before.Markers[i], marker)) continue;
                    if (!SameIdentity(before.Markers[i], marker, next) || patch.Edits.Count >= Limit ||
                        (patch.Edits.Count + 1) * 4 > after.Markers.Count) return null;
                    patch.Edits.Add(new MarkerEdit { Index = i, Value = marker.Copy() });
                }
                // The wire quotes the full JSON string, so its raw byte count is a lower bound.
                if (!patch.Bounded || Encoding.UTF8.GetByteCount(GuestProjection.Pack(patch)) + 32 >=
                    Encoding.UTF8.GetByteCount(next.Fronts)) return null;
                return patch;
            }

            internal bool Restore(MapFrame previous, MapFrame next)
            {
                if (!Bounded || previous == null || previous.Fronts == null || Parent == null ||
                    Parent != previous.FrontHash || previous.Side != next.Side || previous.FogOfWar != next.FogOfWar ||
                    previous.Campaign != next.Campaign || Hour < 0 || Hour > DateTime.MaxValue.Ticks) return false;
                Land before;
                try { before = Land.Read(previous); }
                catch (Exception e) when (e is Newtonsoft.Json.JsonException || e is InvalidDataException) { return false; }
                if (before.Markers == null || before.Markers.Count > 32768 || before.Owners == null ||
                    Edits.Count * 4 > before.Markers.Count) return false;

                var land = new Land { Hour = Hour, Owners = before.Owners, Markers = new List<Marker>(before.Markers) };
                int last = -1;
                foreach (var edit in Edits)
                {
                    if (edit == null || edit.Index <= last || edit.Index >= land.Markers.Count ||
                        !SameIdentity(land.Markers[edit.Index], edit.Value, next) || edit.Value.Cell < 0 ||
                        !MapValidation.Coordinate(edit.Value.Lat, edit.Value.Lon) ||
                        !MapValidation.Finite(edit.Value.Strength) || !MapValidation.Finite(edit.Value.Organisation)) return false;
                    last = edit.Index;
                    land.Markers[last] = edit.Value.Copy();
                }
                land.Encode();
                if (land.Digest != next.FrontHash || Encoding.UTF8.GetByteCount(land.Content) > MapTransport.Limit) return false;
                next.Fronts = land.Content;
                next.CachedLand = land;
                return true;
            }
        }

        internal static string Hash(string content)
        {
            using var sha = SHA256.Create();
            if (content.Length < 4096)
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(content)));
            var bytes = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(content));
            try
            {
                int count = Encoding.UTF8.GetBytes(content, 0, content.Length, bytes, 0);
                return Convert.ToBase64String(sha.ComputeHash(bytes, 0, count));
            }
            finally { ArrayPool<byte>.Shared.Return(bytes, clearArray: true); }
        }

        internal sealed class Publisher
        {
            private (int Network, int Lanes, int Crosses, string Side, bool Fog) _seaKey;
            private (int Borders, long Hour, string Side, bool Fog) _key;
            private string _sea, _seaHash;
            private Land _land;
            private readonly Lanes.SinkingWindow _sinkings = new();
            private readonly FrontFog.Buffers _buffers = new();
            private byte[] _sight;
            private readonly List<Marker> _visible = new();
            private readonly List<(string Front, string Formation, int Slot, int Cell)> _blind = new();
            private readonly Dictionary<string, int> _namesakes = new();
            private FrontCorps _book;

            private int CaptionIndex(FrontCorps book, string id)
            {
                if (_book != book)
                {
                    _namesakes.Clear();
                    var counts = new Dictionary<(string Side, string Name), int>();
                    foreach (var formation in book.All)
                    {
                        var key = (formation.side, formation.name);
                        counts.TryGetValue(key, out int index);
                        _namesakes.Add(formation.id, index);
                        counts[key] = index + 1;
                    }
                    _book = book;
                }
                return _namesakes[id];
            }

            // Preserve the anonymous counters shown by the host, never an
            // association between two separated parts of a hidden formation.
            private bool Regroup()
            {
                bool changed = false;
                foreach (var group in _blind.GroupBy(m => (m.Front, m.Formation)))
                {
                    var slots = group.Select(m => m.Slot).ToList();
                    var parts = FrontCorps.ClusterIndices(slots, i => new GeoPoint(_visible[i].Lat, _visible[i].Lon));
                    for (int i = 0; i < slots.Count; ++i)
                    {
                        int slot = slots[i], token = slots[parts[i]] + 1;
                        if (_visible[slot].BlindPart == token) continue;
                        var marker = _visible[slot].Copy();
                        marker.BlindPart = token;
                        _visible[slot] = marker;
                        changed = true;
                    }
                }
                return changed;
            }

            public void Invalidate() { _sea = null; _land = null; }

            // Compare only values that may be published. Division objects are
            // mutable even during a pause, so retaining their references is unsafe.
            private bool UpdateMarkers(CampaignSim host, string side, List<(GeoPoint At, double Nm)> recce)
            {
                var fronts = host.Fronts;
                if (!fronts.On) return false;
                host.Corps.RefreshAttacks();
                int hidden = 0;
                bool regroup = _land == null;
                if (host.State.Definition.fogOfWar && (_land == null || !_key.Fog || side != _key.Side ||
                    fronts.OwnerVersion != _key.Borders))
                {
                    _sight = FrontFog.Sight(fronts, side, null, _buffers);
                }
                int count = 0;
                bool changed = false;
                foreach (var unit in FrontCounters.VisiblePositions(host.State, fronts, side, _sight, recce))
                {
                    var d = unit.Division;
                    bool exact = unit.Ours || unit.Known == CounterKnowledge.Exact;
                    var old = count < _visible.Count ? _visible[count] : null;
                    string id = exact ? d.Id : null, name = exact ? d.Name : null, nation = exact ? d.Nation : null;
                    string attack = unit.Ours ? d.Attacking : null;
                    string formation = host.Corps.CorpsIdOf(d);
                    string corps = exact ? formation : null;
                    // An unidentified screen counter is a visible part on this
                    // front only. Do not disclose its parent or campaign ID.
                    string identified = null;
                    int part = 0, namesake = 0;
                    if (!exact && formation != null)
                    {
                        if (host.Corps.KnownTo(side, formation, d.SideId))
                            identified = host.Corps.Definition(formation)?.name;
                        if (identified != null) namesake = CaptionIndex(host.Corps, formation);
                        else
                        {
                            var input = (fronts.FrontOf(unit.Cell), formation, count, unit.Cell.Index);
                            if (hidden == _blind.Count) { _blind.Add(input); regroup = true; }
                            else if (_blind[hidden] != input) { _blind[hidden] = input; regroup = true; }
                            part = old?.BlindPart ?? 0;
                            hidden++;
                        }
                    }
                    bool line = unit.Known == CounterKnowledge.Contact && fronts.Map.Cell(d.Attacking) is LandCell target &&
                        fronts.OwnerOf(target) == side;
                    // Share the warning on our plate without identifying the attacker.
                    bool incoming = unit.Ours && host.Corps.IsUnderAttack(d);
                    FormationStatus? status = exact ? host.Corps.StatusOf(d) : (FormationStatus?)null;
                    double strength = exact ? d.Strength : 0, organisation = exact ? d.Organisation : 0;
                    if (old == null || old.Cell != unit.Cell.Index || old.Lat != unit.At.Lat || old.Lon != unit.At.Lon ||
                        old.Side != d.SideId || old.Known != unit.Known || old.Type != d.Type || old.Brigade != d.Brigade ||
                        old.Id != id || old.Name != name || old.Nation != nation || old.Attack != attack || old.UnderAttack != incoming ||
                        old.DisplayCorps != corps || old.IdentifiedName != identified || old.Namesake != namesake || old.BlindPart != part || old.AttackingLine != line ||
                        old.Strength != strength || old.Organisation != organisation || !Nullable.Equals(old.Friendly ?? old.Observed, status))
                    {
                        changed = true;
                        var marker = new Marker
                        {
                            Cell = unit.Cell.Index, Lat = unit.At.Lat, Lon = unit.At.Lon,
                            Side = d.SideId, Known = unit.Known, Type = d.Type, Brigade = d.Brigade,
                            Id = id, Name = name, Nation = nation, Attack = attack, UnderAttack = incoming,
                            Strength = strength, Organisation = organisation, DisplayCorps = corps,
                            Friendly = unit.Ours ? status : null, Observed = unit.Ours ? null : status,
                            IdentifiedName = identified, Namesake = namesake, BlindPart = part, AttackingLine = line
                        };
                        if (old == null) _visible.Add(marker);
                        else _visible[count] = marker;
                    }
                    count++;
                }
                if (hidden != _blind.Count)
                {
                    _blind.RemoveRange(hidden, _blind.Count - hidden);
                    regroup = true;
                }
                if (regroup && hidden != 0) changed |= Regroup();
                if (count == _visible.Count) return changed;
                _visible.RemoveRange(count, _visible.Count - count);
                return true;
            }

            public void Capture(CampaignSim host, MapFrame view, List<(GeoPoint At, double Nm)> recce)
            {
                var state = host.State;
                var lanes = host.Lanes;
                var seaKey = (lanes.Version, lanes.Revision, lanes.SinkingsRevision, view.Side, state.Definition.fogOfWar);
                if (_sea == null || seaKey != _seaKey || _sinkings.Changed(state.Now))
                {
                    var snapshot = new MapLayers
                    {
                        Routes = lanes.Network.Lanes.Select(l => new Lane { Side = l.SideId, From = l.FromId,
                            To = l.ToId, TopUp = l.TopUp, Role = l.Role }).ToList(),
                        Segments = state.SeaLanes.Segments.Select(s => new Segment
                        {
                            Id = s.Id, Quality = s.Quality, Target = s.SideId == view.Side ? s.Target : s.Quality,
                            Causes = Lanes.FogSafe(s, view.Side).ToList()
                        }).ToList(),
                        Crosses = lanes.RecentSinkings().Select(s => new Sinking
                            { Ticks = s.When.Ticks, Lat = s.At.Lat, Lon = s.At.Lon,
                                 FriendlyTonnes = s.SideId == view.Side ? s.Tonnes : null }).ToList()
                    };
                    _sinkings.Reset(state.Now);
                    foreach (var cross in snapshot.Crosses) _sinkings.Include(new DateTime(cross.Ticks));
                    _sea = GuestProjection.Pack(snapshot);
                    _seaHash = Hash(_sea);
                    _seaKey = seaKey;
                }
                var key = (host.Fronts.OwnerVersion, state.Fronts.SteppedThrough.Ticks, view.Side, state.Definition.fogOfWar);
                bool markersChanged = UpdateMarkers(host, view.Side, recce);
                if (_land == null || key != _key || markersChanged)
                {
                    var snapshot = new Land { Hour = state.Fronts.SteppedThrough.Ticks };
                    if (host.Fronts.On)
                    {
                        foreach (var change in state.Fronts.Owners)
                        {
                            var cell = host.Fronts.Map.Cell(change.Key);
                            if (cell != null) snapshot.Owners[cell.Index] = change.Value;
                        }
                        snapshot.Markers = new List<Marker>(_visible);
                    }
                    snapshot.Encode();
                    _land = snapshot;
                    _key = key;
                }
                view.Layers = _sea;
                view.LayerHash = _seaHash;
                view.CachedLand = _land;
                view.Fronts = _land.Content;
                view.FrontHash = _land.Digest;
            }
        }

        // Unchanged slots share immutable wire markers. The displayed objects
        // are mutable, so check both lists and every projected value before reuse.
        private static bool Matches(CounterUnit unit, DivisionState d, Marker marker, int index, bool ours, string cell, string formation)
        {
            if (unit == null || d == null || unit.Division != d || unit.Ours != ours || unit.UnderAttack != marker.UnderAttack ||
                unit.BlindPart != marker.BlindPart || unit.AttackingLine != marker.AttackingLine ||
                unit.Known != marker.Known || unit.CellId != cell || unit.At.Lat != marker.Lat || unit.At.Lon != marker.Lon)
                return false;
            return d.Id == (marker.Id ?? "unknown-" + index) && d.Name == (marker.Name ?? "Enemy formation") &&
                d.CellId == cell && d.SideId == marker.Side && d.Nation == marker.Nation && d.Type == marker.Type &&
                d.Brigade == marker.Brigade && d.Strength == marker.Strength && d.Organisation == marker.Organisation &&
                d.DisplayCorps == formation && Nullable.Equals(d.Presented, marker.Friendly ?? marker.Observed) &&
                d.Attacking == marker.Attack && d.MovingTo == null && d.ArrivesAt == default && d.MarchTo == null &&
                d.MarchHoursLeft == 0 && d.MarchPath == null && !d.MarchWhole && d.LastTransfer == default &&
                !d.Territorial && d.SectorCentre == null && !d.WasSupplied && d.GuardOf == null && d.ExploitTo == null &&
                d.LastAttack == default && d.SailFrom == null && d.SailTo == null && d.SailBeach == null;
        }

        internal static Action PrepareLand(CampaignSim display, Land land, IReadOnlyList<Marker> presented)
        {
            var s = display.State;
            var fronts = display.Fronts;
            if (!fronts.On) return null;
            var cells = fronts.Map.Cells;
            var reset = s.Fronts.Owners.Keys.Select(id => fronts.Map.Cell(id))
                .Where(cell => cell != null && !land.Owners.ContainsKey(cell.Index))
                .Select(cell => (Cell: cell, Side: fronts.StartOwnerOf(cell))).ToArray();
            var changes = land.Owners.Select(change => (Cell: cells[change.Key], Side: change.Value)).ToArray();
            var through = new DateTime(land.Hour);
            var previous = display.GuestCounters;
            int count = land.Markers.Count;
            bool reuse = presented?.Count == count && previous?.Count == count && s.Fronts.Divisions.Count == count;
            var shown = new List<CounterUnit>(count);
            var cutOff = new List<(string Id, DateTime Since)>();
            var identified = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                var marker = land.Markers[i];
                bool ours = marker.Side == s.PlayerSideId;
                string formation = marker.DisplayCorps;
                if (marker.IdentifiedName != null)
                {
                    formation = display.Corps.All.Where(k => k.side == marker.Side && k.name == marker.IdentifiedName)
                        .Skip(marker.Namesake).FirstOrDefault()?.id;
                    if (formation == null) throw new InvalidDataException("Unknown displayed formation.");
                    identified.Add(s.PlayerSideId + "/" + formation);
                }
                if ((marker.Friendly ?? marker.Observed)?.CutSince is long since)
                    cutOff.Add((marker.Id, new DateTime(since)));
                if (reuse && ReferenceEquals(presented[i], marker) &&
                    Matches(previous[i], s.Fronts.Divisions[i], marker, i, ours, cells[marker.Cell].Id, formation))
                {
                    shown.Add(previous[i]);
                    continue;
                }
                if (ours && marker.Id == null) throw new InvalidDataException("Missing friendly formation.");
                var d = new DivisionState
                {
                    Id = marker.Id ?? "unknown-" + shown.Count, Name = marker.Name ?? "Enemy formation",
                    CellId = cells[marker.Cell].Id, Nation = marker.Nation, SideId = marker.Side,
                    Type = marker.Type, Brigade = marker.Brigade, Strength = marker.Strength,
                    Organisation = marker.Organisation, Attacking = marker.Attack, Presented = marker.Friendly ?? marker.Observed,
                    DisplayCorps = formation
                };
                shown.Add(new CounterUnit { Division = d, CellId = d.CellId, Known = marker.Known, Ours = ours, UnderAttack = marker.UnderAttack,
                    AttackingLine = marker.AttackingLine, BlindPart = marker.BlindPart,
                    At = new GeoPoint(marker.Lat, marker.Lon) });
            }
            return () =>
            {
                foreach (var item in reset) fronts.SetOwner(item.Cell, item.Side);
                foreach (var item in changes) fronts.SetOwner(item.Cell, item.Side);
                s.Fronts.SteppedThrough = through;
                display.Corps.DisplayOnly = true;
                s.Fronts.Corps.Attached.Clear();
                s.Fronts.Corps.Identified.Clear();
                foreach (string id in identified) s.Fronts.Corps.Identified.Add(id);
                s.Fronts.Corps.CutOffSince.Clear();
                foreach (var item in cutOff) s.Fronts.Corps.CutOffSince[item.Id] = item.Since;
                s.Fronts.Divisions.Clear();
                foreach (var item in shown) s.Fronts.Divisions.Add(item.Division);
                display.GuestCounters = shown;
                display.GuestCounterRevision++;
            };
        }
    }
}
