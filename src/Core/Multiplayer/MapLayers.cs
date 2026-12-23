using System;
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
            public double Lat, Lon;
        }
        public sealed class Marker
        {
            public string Id, Name, Side, Nation, Type, Attack;
            public int Cell;
            public double Lat, Lon, Strength, Organisation;
            public CounterKnowledge Known;
            public bool Brigade;
        }

        public List<Lane> Routes;
        public List<Segment> Segments;
        public List<Sinking> Crosses;
        public sealed class Land
        {
            public SortedDictionary<int, string> Owners = new SortedDictionary<int, string>();
            public List<Marker> Markers = new List<Marker>();
            public long Hour;
        }

        internal static string Hash(string content)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(content)));
        }

        internal sealed class Publisher
        {
            private (int Network, int Lanes, int Crosses, string Side, bool Fog) _seaKey;
            private (int Borders, long Hour, string Side, bool Fog) _key;
            private string _content, _hash, _sea, _seaHash;
            private readonly Lanes.SinkingWindow _sinkings = new();
            private readonly FrontFog.Buffers _buffers = new();
            private byte[] _sight;
            private readonly List<Marker> _visible = new();

            public void Invalidate() => _sea = _content = null;

            // Compare only values that may be published. Division objects are
            // mutable even during a pause, so retaining their references is unsafe.
            private bool UpdateMarkers(CampaignSim host, string side, List<(GeoPoint At, double Nm)> recce)
            {
                var fronts = host.Fronts;
                if (!fronts.On) return false;
                if (host.State.Definition.fogOfWar && (_content == null || !_key.Fog || side != _key.Side ||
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
                    double strength = exact ? d.Strength : 0, organisation = exact ? d.Organisation : 0;
                    if (old == null || old.Cell != unit.Cell.Index || old.Lat != unit.At.Lat || old.Lon != unit.At.Lon ||
                        old.Side != d.SideId || old.Known != unit.Known || old.Type != d.Type || old.Brigade != d.Brigade ||
                        old.Id != id || old.Name != name || old.Nation != nation || old.Attack != attack ||
                        old.Strength != strength || old.Organisation != organisation)
                    {
                        changed = true;
                        var marker = new Marker
                        {
                            Cell = unit.Cell.Index, Lat = unit.At.Lat, Lon = unit.At.Lon,
                            Side = d.SideId, Known = unit.Known, Type = d.Type, Brigade = d.Brigade,
                            Id = id, Name = name, Nation = nation, Attack = attack,
                            Strength = strength, Organisation = organisation
                        };
                        if (old == null) _visible.Add(marker);
                        else _visible[count] = marker;
                    }
                    count++;
                }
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
                            { Ticks = s.When.Ticks, Lat = s.At.Lat, Lon = s.At.Lon }).ToList()
                    };
                    _sinkings.Reset(state.Now);
                    foreach (var cross in snapshot.Crosses) _sinkings.Include(new DateTime(cross.Ticks));
                    _sea = GuestProjection.Pack(snapshot);
                    _seaHash = Hash(_sea);
                    _seaKey = seaKey;
                }
                var key = (host.Fronts.OwnerVersion, state.Fronts.SteppedThrough.Ticks, view.Side, state.Definition.fogOfWar);
                bool markersChanged = UpdateMarkers(host, view.Side, recce);
                if (_content == null || key != _key || markersChanged)
                {
                    var snapshot = new Land { Hour = state.Fronts.SteppedThrough.Ticks };
                    if (host.Fronts.On)
                    {
                        foreach (var change in state.Fronts.Owners)
                        {
                            var cell = host.Fronts.Map.Cell(change.Key);
                            if (cell != null) snapshot.Owners[cell.Index] = change.Value;
                        }
                        snapshot.Markers = _visible;
                    }
                    _content = GuestProjection.Pack(snapshot);
                    _hash = Hash(_content);
                    _key = key;
                }
                view.Layers = _sea;
                view.LayerHash = _seaHash;
                view.Fronts = _content;
                view.FrontHash = _hash;
            }
        }

        internal static Action PrepareLand(CampaignSim display, Land land)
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
            var shown = new List<CounterUnit>();
            foreach (var marker in land.Markers)
            {
                bool ours = marker.Side == s.PlayerSideId;
                if (ours && marker.Id == null) throw new InvalidDataException("Missing friendly formation.");
                var d = new DivisionState
                {
                    Id = marker.Id ?? "unknown-" + shown.Count, Name = marker.Name ?? "Enemy formation",
                    CellId = cells[marker.Cell].Id, Nation = marker.Nation, SideId = marker.Side,
                    Type = marker.Type, Brigade = marker.Brigade, Strength = marker.Strength,
                    Organisation = marker.Organisation, Attacking = marker.Attack
                };
                shown.Add(new CounterUnit { Division = d, CellId = d.CellId, Known = marker.Known, Ours = ours,
                    At = new GeoPoint(marker.Lat, marker.Lon) });
            }
            return () =>
            {
                foreach (var item in reset) fronts.SetOwner(item.Cell, item.Side);
                foreach (var item in changes) fronts.SetOwner(item.Cell, item.Side);
                s.Fronts.SteppedThrough = through;
                s.Fronts.Divisions.Clear();
                foreach (var item in shown) s.Fronts.Divisions.Add(item.Division);
                display.GuestCounters = shown;
                display.GuestCounterRevision++;
            };
        }
    }
}
