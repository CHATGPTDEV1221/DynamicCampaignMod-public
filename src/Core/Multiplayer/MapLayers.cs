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
        public SortedDictionary<int, string> Owners = new SortedDictionary<int, string>();
        public List<Marker> Markers = new List<Marker>();
        public long Hour;

        internal static string Hash(string content)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(content)));
        }

        internal sealed class Publisher
        {
            private (int Network, int Lanes, int Crosses, int Borders, long Hour, int Detection) _key;
            private string _content, _hash;

            public void Capture(CampaignSim host, MapFrame view)
            {
                var state = host.State;
                var lanes = host.Lanes;
                var key = (lanes.Version, lanes.Revision, lanes.SinkingsRevision,
                    host.Fronts.OwnerVersion, state.Fronts.SteppedThrough.Ticks, host.Detection.Revision);
                if (_content == null || key != _key)
                {
                    var snapshot = new MapLayers
                    {
                        Hour = state.Fronts.SteppedThrough.Ticks,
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
                    if (host.Fronts.On)
                    {
                        foreach (var change in state.Fronts.Owners)
                        {
                            var cell = host.Fronts.Map.Cell(change.Key);
                            if (cell != null) snapshot.Owners[cell.Index] = change.Value;
                        }
                        var seen = FrontCounters.Visible(state, host.Fronts, view.Side, host.Detection.RecceOf(view.Side));
                        foreach (var unit in seen)
                        {
                            var d = unit.Division;
                            bool exact = unit.Ours || unit.Known == CounterKnowledge.Exact;
                            snapshot.Markers.Add(new Marker
                            {
                                Cell = host.Fronts.Map.Cell(unit.CellId).Index, Lat = unit.At.Lat, Lon = unit.At.Lon,
                                Side = d.SideId, Known = unit.Known, Type = d.Type, Brigade = d.Brigade,
                                Id = exact ? d.Id : null, Name = exact ? d.Name : null,
                                Nation = exact ? d.Nation : null, Attack = unit.Ours ? d.Attacking : null,
                                Strength = exact ? d.Strength : 0, Organisation = exact ? d.Organisation : 0
                            });
                        }
                    }
                    _content = GuestProjection.Pack(snapshot);
                    _hash = Hash(_content);
                    _key = key;
                }
                view.Layers = _content;
                view.LayerHash = _hash;
            }
        }

        internal Action Prepare(CampaignSim display)
        {
            var s = display.State;
            var lanes = display.Lanes.PrepareDisplay(Routes, Segments, Crosses);
            var fronts = display.Fronts;
            if (!fronts.On) return lanes;
            var cells = fronts.Map.Cells;
            var reset = s.Fronts.Owners.Keys.Select(id => fronts.Map.Cell(id))
                .Where(cell => cell != null && !Owners.ContainsKey(cell.Index))
                .Select(cell => (Cell: cell, Side: fronts.StartOwnerOf(cell))).ToArray();
            var changes = Owners.Select(change => (Cell: cells[change.Key], Side: change.Value)).ToArray();
            var through = new DateTime(Hour);
            var shown = new List<CounterUnit>();
            foreach (var marker in Markers)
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
                lanes();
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
