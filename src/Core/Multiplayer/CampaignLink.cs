using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Game-thread authority for a single remote seat. Ownership is local to the connection.
    internal sealed class CampaignLink
    {
        private readonly CampaignSim _sim;
        private readonly MapLayers.Publisher _layers = new MapLayers.Publisher();
        private readonly Dictionary<int, string> _tracks = new Dictionary<int, string>();
        private TaskForce _group;
        private int[] _ships;
        private RoutePoint[] _route = Array.Empty<RoutePoint>();
        private GroupMission _mission;
        private int _orders;
        private long _revision, _number;
        private int _phaseId;
        private string _phase;
        private MapRequest _last;
        private string _error;
        public string Session { get; } = Guid.NewGuid().ToString("N");
        public int Assigned => _group?.Id ?? 0;
        public int Lease { get; private set; }

        private readonly AirCommand _air;
        private readonly Func<long> _now;
        private readonly long[] _sentAt = new long[64];

        public CampaignLink(CampaignSim sim, Func<long> now = null)
        {
            _now = now ?? MapClient.Milliseconds;
            _sim = sim;
            _air = new AirCommand(sim);
        }

        public bool AssignAir(string field = null, int squadron = 0, int deck = 0)
        {
            if (!_air.Assign(field, squadron, deck, _group)) return false;
            Lease++;
            return true;
        }

        public bool Reserved(int id) => id > 0 && (id == Assigned || _air.Controls(id) || _air.Pending(id));
        public bool CanDelegate(Flight flight) => _air.CanGrant(flight);
        public bool GrantFlight(Flight flight)
        {
            if (!_air.Grant(flight)) return false;
            Lease++;
            return true;
        }

        public bool Assign(int id)
        {
            var group = _sim.State.Mover(id) as TaskForce;
            if (id != 0 && !MapOrders.Eligible(_sim, group)) return false;
            _group = id == 0 ? null : group;
            _air.Refresh(_group);
            _ships = _group?.Ships.Select(s => s.Id).ToArray();
            Lease++;
            RefreshRoute();
            return true;
        }

        private void RefreshRoute()
        {
            _route = _group?.Route.Where(p => p.IsWaypoint).ToArray() ?? Array.Empty<RoutePoint>();
            _mission = _group?.Mission;
            _orders++;
        }

        private void Refresh()
        {
            if (_air.Refresh(_group)) Lease++;
            if (_group == null) return;
            if (!MapOrders.Eligible(_sim, _group) || !_ships.SequenceEqual(_group.Ships.Select(s => s.Id)))
                Assign(0);
            else if (_mission != _group.Mission || !_route.SequenceEqual(_group.Route.Where(p => p.IsWaypoint)))
                RefreshRoute();
        }

        public MapFrame Capture(string phase, bool paused, double speed)
        {
            Refresh();
            if (_phase != phase) { _phase = phase; _phaseId++; }
            var state = _sim.State;
            var bounds = state.Definition.bounds;
            var view = new MapFrame
            {
                Session = Session, Phase = phase, PhaseId = _phaseId, Campaign = state.Definition.Id, Side = state.PlayerSideId,
                Revision = ++_revision, Ticks = state.Now.Ticks, Assigned = Assigned, Lease = Lease,
                Commander = state.Player?.Name, Renown = state.RenownOf(state.PlayerSideId),
                Will = new Dictionary<string, double>(state.WarWill.Will),
                Points = state.PointsOf(state.PlayerSideId), Paused = paused, Speed = speed,
                North = bounds.latMax, South = bounds.latMin, West = bounds.lonMin, East = bounds.lonMax
            };
            foreach (var g in state.TaskForces)
            {
                if (!state.IsPlayerSide(g.SideId) || !g.AtSea) continue;
                var unit = new MapUnit { Id = g.Id, Name = g.Name, Detail = GuestProjection.Describe(g), Lat = g.Position.Lat, Lon = g.Position.Lon, Controllable = g == _group,
                    Ships = g.Ships.Count, Convoy = g.Convoy != null, Mission = g.Mission?.Kind.ToString(),
                    Fuel = g.Ships.Count == 0 ? 0 : g.Ships.Min(h => h.Fuel),
                    Damage = g.Ships.Count == 0 ? 0 : g.Ships.Max(h => h.Damage),
                    Speed = g.SpeedKnots, Revision = g == _group ? _orders : 0 };
                foreach (var p in g.Route)
                    unit.Route.Add(new MapPoint { Lat = p.Point.Lat, Lon = p.Point.Lon, Waypoint = p.IsWaypoint });
                view.Units.Add(unit);
            }
            _air.Project(view);
            view.FogOfWar = state.Definition.fogOfWar;
            view.Emcon = state.EmconDefault;
            _layers.Capture(_sim, view);
            foreach (var b in state.Definition.bases)
                view.Bases.Add(new MapBase { Id = b.id, Name = b.name, Lat = b.lat, Lon = b.lon,
                    Owner = state.OwnerOf(b.id), Friendly = state.IsPlayerSide(state.OwnerOf(b.id)) });
            foreach (var (group, contact) in ContactMarkers.Enemies(state))
            {
                if (!_tracks.TryGetValue(group.Id, out string key))
                    _tracks[group.Id] = key = Guid.NewGuid().ToString("N");
                if (state.Definition.fogOfWar && contact == null) continue;
                var position = contact?.Position ?? group.Position;
                view.Tracks.Add(new MapTrack { Key = key, Lat = position.Lat, Lon = position.Lon,
                    Side = contact?.SideId ?? group.SideId, Nation = contact == null ? group.Nation : contact.Identified ? contact.Nation : null,
                    Count = contact?.Count ?? ContactMarkers.UnitsOf(state, group).Count,
                    Source = contact?.Source, Course = contact?.CourseDeg, Speed = contact?.SpeedKnots ?? group.SpeedKnots,
                    Stopped = contact?.Stopped == true, Convoy = contact == null ? group is TaskForce t && t.Convoy != null :
                        contact.Identified && contact.Convoy,
                    Identified = contact == null || contact.Identified,
                    Kind = contact?.Kind ?? (group is Flight ? ContactKind.Air : ContactKind.Surface),
                    Types = contact == null ? ContactMarkers.UnitsOf(state, group) : contact.Identified ? contact.Units.ToList() : new List<string>(),
                    Seen = (contact?.LastSeen ?? state.Now).Ticks, Label = contact == null ? group.Name :
                        contact.Identified && !string.IsNullOrEmpty(contact.Name) ? contact.Name : contact.Kind.ToString() });
            }
            var visible = new HashSet<string>(view.Tracks.Select(t => t.Key));
            foreach (var id in _tracks.Keys.Where(k => !visible.Contains(_tracks[k])).ToArray()) _tracks.Remove(id);
            // Bearing-only detections show the sensor's origin and uncertainty wedge.
            // Never include the target location, source entity ID or hidden unit details.
            foreach (var datum in ContactMarkers.Datums(state))
            {
                var apex = ContactMarkers.DatumApex(state, datum);
                view.Tracks.Add(new MapTrack
                {
                    Key = "bearing-" + view.Tracks.Count, Lat = apex.Lat, Lon = apex.Lon,
                    Seen = datum.LastSeen.Ticks, Kind = datum.Kind, DatumKind = datum.DatumOf,
                    Bearing = datum.DatumBearingDeg, HalfAngle = datum.DatumHalfAngleDeg, Source = datum.Source,
                    Inner = datum.DatumInnerNm, Outer = datum.DatumOuterNm, ReportBase = datum.ReportBaseId
                });
            }
            _sentAt[_revision % _sentAt.Length] = _now();
            return view;
        }

        public bool Current(MapRequest request, string phase) => request != null && request.Session == Session &&
            request.PhaseId == _phaseId && phase == _phase;

        public MapReply Handle(MapRequest request, string phase, Action pause = null, Action ready = null)
        {
            var reply = new MapReply { Number = request?.Number ?? 0, Error = "Stale order." };
            if (!Current(request, phase) || request.Number <= 0 || request.Number < _number) return reply;
            if (request.Number == _number)
            {
                if (_last.Observed == request.Observed && _last.PhaseId == request.PhaseId && _last.Action == request.Action && _last.Id == request.Id && _last.Lease == request.Lease &&
                    _last.Revision == request.Revision && _last.Index == request.Index &&
                    _last.Type == request.Type && _last.Callsign == request.Callsign && _last.Loadout == request.Loadout &&
                    _last.Squadron == request.Squadron && _last.Count == request.Count &&
                    _last.Right == request.Right && _last.Ahead == request.Ahead && _last.Lat == request.Lat && _last.Lon == request.Lon) reply.Error = _error;
                return reply;
            }
            // Refuse commands still in transit long after the map they were plotted against.
            if (request.Observed <= 0 || request.Observed > _revision || _revision - request.Observed >= _sentAt.Length ||
                _now() - _sentAt[request.Observed % _sentAt.Length] >= MapClient.StaleMilliseconds) return reply;
            Refresh();
            _number = request.Number;
            _last = new MapRequest { Observed = request.Observed, Id = request.Id, Action = request.Action, Lease = request.Lease, PhaseId = request.PhaseId,
                Revision = request.Revision, Index = request.Index, Lat = request.Lat, Lon = request.Lon, Right = request.Right, Ahead = request.Ahead,
                Type = request.Type, Callsign = request.Callsign, Loadout = request.Loadout, Squadron = request.Squadron, Count = request.Count };
            if (request.Action == "pause" && pause != null && phase != "Battle")
            {
                pause();
                reply.Error = null;
            }
            else if (request.Action == "ready" && ready != null && phase == "Ready")
            {
                ready();
                reply.Error = null;
            }
            else if (phase != "Map" || _sim.State.Decided || _sim.ClockStopped) reply.Error = "Orders on hold.";
            else if (request.Lease != Lease) reply.Error = "Assignment changed.";
            else if (request.Action?.StartsWith("air-", StringComparison.Ordinal) == true)
                reply.Error = _air.Manage(request);
            else if (_air.Controls(request.Id)) reply.Error = _air.Fly(request);
            else if (_group != null && request.Id == Assigned && request.Lease == Lease && request.Revision == _orders)
            {
                reply.Error = MapOrders.Execute(_sim, _group, request);
                if (reply.Error == null)
                {
                    if (request.Action == "lead") _ships = _group.Ships.Select(h => h.Id).ToArray();
                    RefreshRoute();
                }
            }
            _error = reply.Error;
            return reply;
        }
    }
}
