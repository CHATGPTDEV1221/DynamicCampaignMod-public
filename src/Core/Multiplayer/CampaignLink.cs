using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The host applies all remote orders to the same units it commands locally.
    internal sealed class CampaignLink
    {
        private readonly CampaignSim _sim;
        private readonly MapLayers.Publisher _layers = new MapLayers.Publisher();
        private readonly MapBriefing _briefing = new MapBriefing();
        internal readonly SharedPapers Papers = new();
        private readonly List<UnitSnapshot> _units = new();
        private UnitSnapshot _candidate = new();
        private string _unitSide;
        private bool _unitFog;
        private string _station;
        internal readonly SharedPlanning Planning = new SharedPlanning();
        // A reacquired contact or a bearing in place of a firm fix is a new
        // observation. Do not identify it by an enemy ID or by its list index.
        private readonly Dictionary<(int Id, long Serial, bool Bearing), string> _tracks = new();
        private readonly Dictionary<int, SeaPlates.EnemyCargo> _seenCargo = new();
        private readonly Dictionary<int, DateTime> _cargoAt = new();
        private readonly Dictionary<int, string> _identified = new();

        private string Track(int id, long serial, bool bearing)
        {
            var identity = (id, serial, bearing);
            if (_tracks.TryGetValue(identity, out var key)) return key;
            if (!bearing) { _seenCargo.Remove(id); _cargoAt.Remove(id); }
            return _tracks[identity] = Guid.NewGuid().ToString("N");
        }

        private AirliftSighting AirliftDetails(Flight flight)
        {
            var state = _sim.State;
            if (flight.Airlift == null || state.IsPlayerSide(flight.SideId) ||
                !LogisticsReadout.AirliftShown(state, flight) ||
                !LogisticsReadout.AirliftEnds(state, flight, out var from, out var to)) return null;
            var tip = LogisticsReadout.AirliftTip(state, _sim.Catalog, flight);
            return new AirliftSighting { From = from.id, To = to.id, Head = tip.Head, Body = tip.Body };
        }

        private ConvoySighting ConvoyDetails(TaskForce group, bool fog)
        {
            var seen = new ConvoySighting();
            var intel = _sim.State.IntelOf(_sim.State.PlayerSideId);
            if (!fog || intel.Contacts.TryGetValue(group.Id, out var sighting) &&
                intel.Sees(group.Id, _sim.State.Now) && group.Convoy != null &&
                (!_cargoAt.TryGetValue(group.Id, out var previous) || previous != sighting.LastSeen))
            {
                if (fog) _cargoAt[group.Id] = intel.Contacts[group.Id].LastSeen;
                if (SeaPlates.Carries(group)) SeaPlates.EnemyKnown(_sim.State, _sim.Fronts, group, _seenCargo);
                else _seenCargo.Remove(group.Id);
            }
            if (_seenCargo.TryGetValue(group.Id, out var old) && old.Band != null) seen.Troops = old;
            if (!fog)
            {
                seen.Merchants = group.Convoy.Merchants(group).Count();
                seen.Escorted = group.Ships.Any(s => s.Id == group.Convoy.EscortId);
                var hours = Movement.HoursToRoutePoints(group, _sim.State.Now);
                if (hours.Length > 0 && hours[hours.Length - 1] >= 0 && hours[hours.Length - 1] < (DateTime.MaxValue - _sim.State.Now).TotalHours)
                    seen.Arrival = _sim.State.Now.AddHours(hours[hours.Length - 1]).Ticks;
            }
            return seen;
        }
        // Track intent independently for each friendly unit. Movement along an existing
        // leg does not invalidate an order. A new course, roster change or formation edit does.
        private sealed class Orders
        {
            public readonly Mover Unit;
            public readonly int Revision;
            private readonly GroupMission _mission;
            private readonly MissionArea _area;
            private readonly (bool Returning, string Landing, int Deck, int Squadron, int Meeting) _flight;
            private readonly (double Lat, double Lon)[] _points;
            private readonly int[] _members;
            private readonly (SpeedStep, Rules, EmconSetting, ContactRing?, string, string, bool) _settings;
            private readonly KeyValuePair<int, Station>[] _stations;

            private static (SpeedStep, Rules, EmconSetting, ContactRing?, string, string, bool) Settings(TaskForce g) =>
                (g.Telegraph, g.Rules, g.Emcon, g.Ring, g.PortId, g.DestinationPortId, g.SailWhenCalm);

            public Orders(Mover unit, int revision)
            {
                Unit = unit;
                Revision = revision;
                _mission = unit.Mission;
                _area = new MissionArea(_mission);
                _points = unit.Route.Where(p => p.IsWaypoint).Select(p => (p.Point.Lat, p.Point.Lon)).ToArray();
                if (unit is TaskForce g)
                {
                    _settings = Settings(g);
                    _stations = g.Stations.ToArray();
                    _members = g.Ships.Select(h => h.Id).ToArray();
                }
                else
                {
                    var f = (Flight)unit;
                    _flight = (f.Returning, f.LandingBaseId, f.CarrierHullId, f.SquadronId, f.MeetingTankerId);
                    _members = f.Airframes.Select(a => a.Id).ToArray();
                }
            }

            public bool Matches(Mover unit)
            {
                if (unit != Unit || unit.Mission != _mission || !_area.Matches(unit.Mission)) return false;
                int i = 0;
                foreach (var p in unit.Route)
                    if (p.IsWaypoint && (i >= _points.Length || _points[i++] != (p.Point.Lat, p.Point.Lon))) return false;
                if (i != _points.Length) return false;
                if (unit is TaskForce g)
                    return Settings(g).Equals(_settings) && _stations.SequenceEqual(g.Stations) &&
                        _members.SequenceEqual(g.Ships.Select(h => h.Id));
                var f = (Flight)unit;
                return _flight == (f.Returning, f.LandingBaseId, f.CarrierHullId, f.SquadronId, f.MeetingTankerId) &&
                    _members.SequenceEqual(f.Airframes.Select(a => a.Id));
            }
        }

        private readonly Dictionary<int, Orders> _orders = new Dictionary<int, Orders>();
        private readonly HashSet<int> _controllable = new();
        private int _sequence;
        private long _revision, _number;
        private int _phaseId;
        private int _deploymentEncounter;
        private string _deployment;
        private long _deploymentRevision;
        private PendingMerge _merge;
        private string _mergeKey;

        // The same groups can meet again before another map is published.
        // Check the live meeting as well as the key in the last picture.
        internal bool CurrentMerge(string key) =>
            _merge != null && _sim.State.PendingMerge == _merge && key == _mergeKey;

        // This belongs to the connection, not the delta publisher. A requested
        // snapshot can be the guest's first evidence of a completed encounter.
        private int _battlePhase, _encounter, _attempt;

        internal void Returned(int phase)
        {
            if (phase == _battlePhase && _phase != "Battle")
                _battlePhase = _encounter = _attempt = 0;
        }
        private string _phase;
        private readonly CommandReceipts _receipts = new CommandReceipts();
        public string Session { get; } = Guid.NewGuid().ToString("N");

        private readonly AirCommand _air;
        private readonly Func<long> _now;
        private readonly long[] _sentAt = new long[MapClient.StaleMilliseconds / CampaignTiming.MinPublishMs + 2];

        public CampaignLink(CampaignSim sim, Func<long> now = null)
        {
            _now = now ?? MapClient.Milliseconds;
            _sim = sim;
            _air = new AirCommand(sim);
        }

        private void AddUnit(MapFrame view, Mover mover, bool controllable)
        {
            int revision = 0;
            if (controllable || mover is Flight air && _air.CanAddress(air) ||
                mover is TaskForce convoy && MapOrders.ConvoyFormation(_sim, convoy))
            {
                if (!_orders.TryGetValue(mover.Id, out var order) || !order.Matches(mover))
                    _orders[mover.Id] = order = new Orders(mover, checked(++_sequence));
                revision = order.Revision;
            }
            // Keep one value snapshot per visible slot and one scratch snapshot.
            // Reordering is safe because Describe also checks the unit identity.
            int slot = view.Units.Count;
            var prior = slot < _units.Count ? _units[slot] : null;
            string detail = _candidate.Describe(mover, prior);
            if (prior == null) _units.Add(_candidate);
            else _units[slot] = _candidate;
            _candidate = prior ?? new UnitSnapshot();
            var unit = new MapUnit
            {
                Id = mover.Id, Name = mover.Name, Detail = detail,
                Controllable = controllable, Revision = revision, Lat = mover.Position.Lat, Lon = mover.Position.Lon,
                Speed = mover.SpeedKnots, Mission = mover.Mission?.Kind.ToString()
            };
            if (mover is TaskForce g)
            {
                unit.Port = g.PortId;
                unit.Convoy = g.Convoy != null;
                unit.Ships = g.Ships.Count;
                unit.Hulls = new HullFuel[g.Ships.Count];
                for (int i = 0; i < g.Ships.Count; i++)
                {
                    var hull = g.Ships[i];
                    unit.Hulls[i] = new HullFuel { Id = hull.Id, Fuel = hull.Fuel };
                    if (i == 0 || hull.Fuel < unit.Fuel) unit.Fuel = hull.Fuel;
                    if (i == 0 || hull.Damage > unit.Damage) unit.Damage = hull.Damage;
                }
            }
            else if (mover is Flight flight)
            {
                unit.Airborne = true;
                (unit.FlightLabel, unit.FlightTip) = FlightLabels.Caption(_sim.State, flight);
                unit.Ships = flight.Airframes.Count;
                if (flight.Returning) unit.Mission = "Returning";
                unit.Fuel = flight.MaxFuelNm > 0 ? flight.FuelNm / flight.MaxFuelNm : 0;
            }
            foreach (var p in mover.Route)
                unit.Route.Add(new MapPoint { Lat = p.Point.Lat, Lon = p.Point.Lon, Waypoint = p.IsWaypoint, Stop = p.Stop });
            view.Units.Add(unit);
        }

        private string Command(MapRequest request, MapReply reply)
        {
            if (!_orders.TryGetValue(request.Id, out var order) || order.Revision != request.Revision ||
                !order.Matches(order.Unit)) return "Orders changed. Try again with the latest map.";
            string error;
            if (request.Action is "cover" or "escort" or "follow" or "rendezvous" or "replenish" or "coverlanding" &&
                !CurrentTarget(request.Index, request.ReceiverRevision)) return MissionIntent.Changed;
            if (order.Unit is Flight f)
            {
                if (_sim.State.Mover(f.Id) != f) return "Flight unavailable.";
                // A tanker rendezvous can also change the receiver's course.
                if (request.Action == "refuel" &&
                    (!_orders.TryGetValue(request.Index, out var other) || other.Revision != request.ReceiverRevision ||
                     other.Unit is not Flight receiver || _sim.State.Mover(receiver.Id) != receiver ||
                     !_air.CanAddress(receiver) || !other.Matches(receiver)))
                    return "Receiving flight changed. Select it again.";
                error = _air.Fly(f, request);
            }
            else
            {
                var group = (TaskForce)order.Unit;
                error = MapOrders.Execute(_sim, group, request);
            }
            if (error == MapOrders.SettingChanged || error == AirCommand.DestinationChanged) reply.Conflict = true;
            if (error == null && RouteQueue.Supports(request.Action))
            {
                // Publish the exact revision produced by this click. A local edit
                // before the next broadcast will then receive a different revision.
                var accepted = new Orders(order.Unit, checked(++_sequence));
                _orders[request.Id] = accepted;
                reply.OrderRevision = accepted.Revision;
            }
            else if (error == null || !order.Matches(order.Unit)) _orders.Remove(request.Id);
            return error;
        }

        internal bool Joining { get; private set; }
        internal void WaitForDisplay()
        {
            TrackMapTime(false);
            Joining = true;
        }
        private long _resumeRevision, _syncFloor, _displayed;
        private long _lastPresentedPublication;
        private readonly long[] _mapAt = new long[MapClient.StaleMilliseconds / CampaignTiming.MinPublishMs + 2];
        private long _elapsedMap, _mapStarted, _presentedAt;
        private bool _onMap;

        private long ActiveTime(long now) => _elapsedMap + (_onMap ? now - _mapStarted : 0);

        // A phase may change between publications. Sample it at the clock gate
        // as well as capture so a short hold neither spends nor refills grace.
        internal void TrackMapTime(bool map)
        {
            map &= !Joining;
            if (map == _onMap) return;
            long now = _now();
            _elapsedMap = ActiveTime(now);
            _mapStarted = now;
            _onMap = map;
        }
        private string _shownDeployment;

        // Reserve only the deployment that the host reviewed. A slow disk may
        // outlast the display receipt, so poll again after saving without
        // starting another checkpoint or holding a partially built mission.
        internal sealed class BattleStart
        {
            private readonly CampaignLink _owner;
            private readonly long _deployment;
            private readonly int _phase;
            private readonly string _key;
            private long? _until;

            internal BattleStart(CampaignLink owner)
            {
                _owner = owner;
                _deployment = owner._deploymentRevision;
                _phase = owner._phaseId;
                _key = owner._shownDeployment;
            }

            internal bool Ready(CampaignLink current, Func<string> checkpoint, out string error)
            {
                error = null;
                if (current != _owner || current._phaseId != _phase ||
                    current._deploymentRevision != _deployment || current.Joining)
                {
                    error = "Deployment or connection changed. Check the current positions.";
                    return false;
                }
                if (!_until.HasValue)
                {
                    if (!current.DeploymentPresented(_key))
                    {
                        error = "Wait for the guest to display this deployment.";
                        return false;
                    }
                    error = checkpoint();
                    if (error != null) return false;
                    _until = current._now() + 12000;
                }
                if (current._now() >= _until)
                    error = "The guest has not confirmed the deployment. Check Ctrl+F6 before retrying.";
                // The guest may have requested a new baseline while the host
                // was saving. Refresh cleared the old receipt. The game also
                // checks the new sync's exact lobby key before launch.
                return error == null && current.DeploymentPresented(current._shownDeployment);
            }
        }

        // Steam can retain the last member value while the guest game thread
        // is stalled. Also require a recent presented frame for this deployment.
        // Age is measured from publication on the host, never from receipt.
        internal bool DeploymentPresented(string key) =>
            !Joining && _phase == "Hold" && key != null && _shownDeployment == key &&
            _deploymentRevision > 0 && _displayed >= _deploymentRevision && _displayed >= _syncFloor &&
            _revision - _displayed < _sentAt.Length &&
            _now() - _sentAt[_displayed % _sentAt.Length] < MapClient.StaleMilliseconds;
        internal const long DisplayTimeout = MapClient.StaleMilliseconds + 1000;

        // A guest must empty its inbox before confirming a displayed picture.
        // Leave room to catch up during loads and when two progress reports are
        // overdue. Commands, refreshes and phase changes still force a send.
        internal int PublicationIntervalMs(long now, bool battle, bool paused)
        {
            if (battle) return 2000;
            if (Joining) return 1000;
            if (_displayed > 0 && (_phase == "Hold" || _phase == "Ready"))
            {
                // The strategic timer stops here. A full-rate stream can still
                // prevent a slow guest from draining its inbox and answering.
                long age = now - _lastPresentedPublication;
                if (age >= MapClient.StaleMilliseconds) return 1000;
                if (age >= 2000) return 500;
            }
            if (_onMap && _displayed > 0 && ActiveTime(now) - _presentedAt >= 2000) return 500;
            return paused ? 200 : 100;
        }

        // The network thread can still send heartbeats while the guest UI is hung.
        // Only an advancing, presented map renews this host-local deadline.
        internal bool DisplayStalled => !Joining && _onMap && _displayed > 0 &&
            ActiveTime(_now()) - _presentedAt >= DisplayTimeout;

        // The host thread can wake up after the deadline with valid proof
        // already at the front of the inbox. Never look past another action.
        internal int DrainDisplayProofs(string phase, Func<MapRequest> take)
        {
            int count = 0;
            while (count < 16 && DisplayStalled && take() is MapRequest request)
            {
                count++;
                if (request.Action == "displayed") Handle(request, phase);
            }
            return count;
        }

        // Do not reset session identity, receipts, phase or the active battle.
        // Resend a full baseline and require fresh display proof, even if an
        // acknowledgement from the previous map is still in transit.
        internal void ResumePair(MapUpdates publisher, long sync)
        {
            _resumeRevision = checked(_revision + 1);
            WaitForDisplay();
            Refresh(publisher, sync);
        }
        internal long LastSync { get; private set; }

        // The guest has one open page. Keep just its last query during
        // congestion, never the heavy answer or a request across a refresh.
        private ReportPacket _reportQuery;
        private long _reportDeadline;

        internal void RequestPage(ReportPacket query)
        {
            if (!CurrentPage(query)) return;
            _reportQuery = query;
            _reportDeadline = _now() + ReportArchive.TimeoutMs;
        }

        internal ReportPacket TakePage(bool available)
        {
            if (_reportQuery == null) return null;
            if (_now() >= _reportDeadline) _reportQuery = null;
            if (!available || _reportQuery == null) return null;
            var query = _reportQuery;
            _reportQuery = null;
            return ReportPage(query);
        }

        private bool CurrentPage(ReportPacket query) => query != null && query.Valid(true) &&
            query.Session == Session && query.Sync == LastSync && query.Side == _sim.State.PlayerSideId && !Joining;

        internal ReportPacket ReportPage(ReportPacket query)
        {
            if (!CurrentPage(query)) return null;
            return query.Reply(_briefing.Page(_sim.State, query));
        }

        internal void Refresh(MapUpdates publisher, long syncId)
        {
            _reportQuery = null;
            Planning.RequestCoasts(false, _now());
            LastSync = syncId;
            _shownDeployment = null;
            _syncFloor = _revision + 1;
            _layers.Invalidate();
            _briefing.InvalidateReports();
            ResetDetails();
            publisher.Reset(syncId);
        }

        private void ResetDetails()
        {
            _units.Clear();
            _candidate = new UnitSnapshot();
            _station = null;
        }

        public MapFrame Capture(string phase, bool paused, double speed, int attempt = 0)
        {
            using var preview = new LandFronts.SupplyPreview(_sim);
            var state = _sim.State;
            TrackMapTime(phase == "Map");
            if (_phase != phase)
            {
                _phase = phase;
                _phaseId++;
                if (phase == "Battle")
                {
                    _battlePhase = _phaseId;
                    _encounter = state.PendingEngagement?.Id ?? 0;
                    _attempt = attempt;
                }
            }
            var bounds = state.Definition.bounds;
            var view = new MapFrame
            {
                BattlePhase = _battlePhase, Encounter = _encounter, Attempt = _attempt,
                Session = Session, Phase = phase, PhaseId = _phaseId, Campaign = state.Definition.Id, Side = state.PlayerSideId, Joining = Joining,
                Revision = ++_revision, ResumeRevision = _resumeRevision, Ticks = state.Now.Ticks,
                GroupSeed = state.GroupSeed, Difficulty = state.Difficulty,
                Commander = state.Player?.Name, Renown = state.RenownOf(state.PlayerSideId),
                Will = new Dictionary<string, double>(state.WarWill.Will),
                Points = state.PointsOf(state.PlayerSideId), Paused = paused, Speed = speed,
                North = bounds.latMax, South = bounds.latMin, West = bounds.lonMin, East = bounds.lonMax
            };
            if (_unitSide != view.Side || _unitFog != state.Definition.fogOfWar)
            {
                ResetDetails();
                _unitSide = view.Side;
                _unitFog = state.Definition.fogOfWar;
            }
            foreach (var group in state.TaskForces)
                if (state.IsPlayerSide(group.SideId))
                    AddUnit(view, group, MapOrders.Eligible(_sim, group) || MapOrders.Docked(_sim, group));
            foreach (var flight in state.Flights)
                if (state.IsPlayerSide(flight.SideId)) AddUnit(view, flight, _air.CanFly(flight));
            if (_units.Count > view.Units.Count)
                _units.RemoveRange(view.Units.Count, _units.Count - view.Units.Count);
            _controllable.Clear();
            foreach (var unit in view.Units) if (unit.Revision > 0) _controllable.Add(unit.Id);
            foreach (int id in _orders.Keys.Where(k => !_controllable.Contains(k)).ToArray()) _orders.Remove(id);
            view.Air = _air.Project(_station);
            _station = view.Air.Station;
            view.Admiralty = MapAdmiralty.Capture(_sim, Planning.Capture(_sim),
                phase == "Map" && !Joining ? Planning.Coasts(_sim, _now()) : null);
            var prompts = phase == "Battle" ? null : _sim.ReadPrompts?.Invoke();
            var merge = prompts?.ShowsMerge(state.PendingMerge) == true ? state.PendingMerge : null;
            if (merge != _merge)
            {
                _merge = merge;
                _mergeKey = merge == null ? null : Guid.NewGuid().ToString("N");
            }
            if (prompts != null)
            {
                prompts.MergeKey = _mergeKey;
                Papers.Publish(state, prompts, view.Revision);
                view.Prompts = GuestProjection.Pack(prompts);
            }
            // Returning to an earlier layout still requires a new acknowledgement.
            // Keep the generation stable across unrelated map updates.
            // Returning from odds must present the unobscured deployment again,
            // even if the positions themselves did not change.
            var deployment = prompts?.Contact == null || prompts.Odds != null ? null : prompts.Deployment;
            if (deployment != _deployment || (prompts?.Encounter ?? 0) != _deploymentEncounter)
            {
                _deployment = deployment;
                _deploymentEncounter = prompts?.Encounter ?? 0;
                _deploymentRevision = deployment == null ? 0 : view.Revision;
            }
            view.DeploymentRevision = _deploymentRevision;
            var recce = _sim.Fronts.On ? _sim.Detection.RecceOf(view.Side) : null;
            _identified.Clear();
            view.FogOfWar = state.Definition.fogOfWar;
            view.Emcon = state.EmconDefault;
            _layers.Capture(_sim, view, recce);
            foreach (var b in state.Definition.bases)
                view.Bases.Add(new MapBase { Id = b.id, Name = b.name, Lat = b.lat, Lon = b.lon,
                    Owner = state.OwnerOf(b.id), Friendly = state.IsPlayerSide(state.OwnerOf(b.id)) });
            foreach (var (group, contact) in ContactMarkers.Enemies(state))
            {
                if (state.Definition.fogOfWar && contact == null) continue;
                string key = Track(group.Id, contact?.Track ?? 0, false);
                bool identified = contact == null || contact.Identified;
                if (identified) _identified[group.Id] = key;
                bool convoy = identified && ContactMarkers.IsConvoy(state, group);
                var position = contact?.Position ?? group.Position;
                var caption = identified && group is Flight plane && (contact == null || contact.Kind == ContactKind.Air) ?
                    FlightLabels.Caption(state, plane, contact != null && !state.IntelOf(view.Side).Sees(group.Id, state.Now)) : default;
                view.Tracks.Add(new MapTrack { Key = key, Lat = position.Lat, Lon = position.Lon,
                    Side = contact?.SideId ?? group.SideId, Nation = contact == null ? group.Nation : contact.Identified ? contact.Nation : null,
                    Count = contact?.Count ?? ContactMarkers.UnitsOf(state, group).Count,
                    FlightLabel = caption.Label, FlightTip = caption.Full,
                    Source = contact?.Source, Course = contact?.CourseDeg, Speed = contact?.SpeedKnots ?? group.SpeedKnots,
                    Stopped = contact?.Stopped == true, Convoy = convoy,
                    Cargo = convoy && group is TaskForce ship ? ConvoyDetails(ship, view.FogOfWar) : null,
                    Airlift = identified && group is Flight lift ? AirliftDetails(lift) : null,
                    Identified = identified,
                    Kind = contact?.Kind ?? (group is Flight ? ContactKind.Air : _sim.Detection.KindOf(group)),
                    Types = contact == null ? ContactMarkers.UnitsOf(state, group) : contact.Identified ? contact.Units.ToList() : new List<string>(),
                    Seen = (contact?.LastSeen ?? state.Now).Ticks, Label = contact == null ? group.Name :
                        contact.Identified && !string.IsNullOrEmpty(contact.Name) ? contact.Name : contact.Kind.ToString() });
            }
            view.Panels = _briefing.Capture(_sim, recce, _identified);
            // Bearing-only detections show the sensor's origin and uncertainty wedge.
            // Never include the target location, source entity ID or hidden unit details.
            // Reveals and intelligence report areas already travel in the
            // briefing. Sending those here too can leave a duplicate label.
            if (view.FogOfWar)
            {
                foreach (var datum in state.IntelOf(view.Side).Datums.Values)
                {
                    if (!datum.IsDatum) continue;
                    var apex = ContactMarkers.DatumApex(state, datum);
                    view.Tracks.Add(new MapTrack
                    {
                        Key = Track(datum.MoverId, datum.Track, true), Lat = apex.Lat, Lon = apex.Lon,
                        Seen = datum.LastSeen.Ticks, Kind = datum.Kind, DatumKind = datum.DatumOf,
                        Bearing = datum.DatumBearingDeg, HalfAngle = datum.DatumHalfAngleDeg, Source = datum.Source,
                        Inner = datum.DatumInnerNm, Outer = datum.DatumOuterNm, ReportBase = datum.ReportBaseId
                    });
                }
            }
            var visible = new HashSet<string>(view.Tracks.Select(t => t.Key));
            foreach (var id in _tracks.Keys.Where(k => !visible.Contains(_tracks[k])).ToArray())
            {
                _tracks.Remove(id);
                if (!id.Bearing && !_identified.ContainsKey(id.Id)) { _seenCargo.Remove(id.Id); _cargoAt.Remove(id.Id); }
            }
            long published = _now();
            int slot = (int)(_revision % _sentAt.Length);
            _sentAt[slot] = published;
            _mapAt[slot] = ActiveTime(published);
            return view;
        }

        public bool Current(MapRequest request, string phase) => request != null && request.Session == Session &&
            request.PhaseId == _phaseId && phase == _phase;

        // Resolving a guest request can require a verified checkpoint two frames
        // later. Cache duplicates, but withhold the reply until the decision has
        // actually started (or failed), tied to the next authoritative picture.
        private MapReply _handling, _checkpointReply;
        private bool _checkpointFinished;

        internal Action<string> DeferBattleAnswer()
        {
            if (_handling == null || _checkpointReply != null) return null;
            var reply = _checkpointReply = _handling;
            return error =>
            {
                if (_checkpointReply != reply || _checkpointFinished) return;
                reply.SavePending = error == SharedRecovery.SavePending;
                reply.Error = reply.SavePending ? null : error;
                reply.Revision = _revision + 1;
                _checkpointFinished = true;
            };
        }

        internal MapReply TakeBattleAnswer()
        {
            if (!_checkpointFinished) return null;
            var reply = _checkpointReply;
            _checkpointReply = null;
            _checkpointFinished = false;
            return reply;
        }

        public MapReply Handle(MapRequest request, string phase, Action pause = null, Action ready = null, bool replacing = false)
        {
            var reply = new MapReply { Session = Session, Revision = _revision + 1, Number = request?.Number ?? 0, Error = "Stale order." };
            if (request == null || request.Session != Session || request.Number <= 0) return reply;
            if (request.Number <= _number)
            {
                var old = _receipts.Lookup(request);
                return old != null && old == _checkpointReply ? null : old ?? reply;
            }
            _number = request.Number;
            if (replacing)
            {
                reply.Error = "The host is loading a campaign. Wait for the new map.";
                _receipts.Remember(request, reply);
                return reply;
            }
            if (!_sim.Recovery.Resolving && _sim.Recovery.ReplacementRefusal() is string blocked)
            {
                reply.Error = blocked;
                _receipts.Remember(request, reply);
                return reply;
            }
            if (!Current(request, phase))
            {
                reply.Stale = true;
                _receipts.Remember(request, reply);
                return reply;
            }
            // Refuse commands still in transit long after the map they were plotted against.
            if (request.Observed < _resumeRevision || request.Observed <= 0 || request.Observed > _revision || _revision - request.Observed >= _sentAt.Length ||
                _now() - _sentAt[request.Observed % _sentAt.Length] >= MapClient.StaleMilliseconds)
            {
                reply.Stale = reply.Refresh = true;
                _receipts.Remember(request, reply);
                return reply;
            }
            if (request.Action == "displayed")
            {
                if (phase == "Hold" && request.DisplayedSync == LastSync && request.Observed == _displayed &&
                    request.DisplayedDeployment == null)
                {
                    _shownDeployment = null;
                    reply.Error = null;
                    return reply;
                }
                if (phase != "Battle" && request.DisplayedSync > 0 && request.DisplayedSync == LastSync &&
                    request.Observed >= _syncFloor && request.Observed > _displayed)
                {
                    _displayed = request.Observed;
                    _lastPresentedPublication = _sentAt[_displayed % _sentAt.Length];
                    Papers.Confirm(_displayed);
                    Planning.RequestCoasts(request.PlanCoasts && phase == "Map", _now());
                    _shownDeployment = !Joining && phase == "Hold" && request.DisplayedDeployment?.Length == 44
                        ? request.DisplayedDeployment : null;
                    _presentedAt = _mapAt[request.Observed % _mapAt.Length];
                    Joining = false;
                    TrackMapTime(phase == "Map");
                    reply.Error = null;
                }
            }
            else if (Joining) reply.Error = "Wait for the guest map to finish loading.";
            else if (request.Action == "pause" && pause != null && phase != "Battle")
            {
                pause();
                reply.Error = null;
            }
            else if (request.Action == "ready" && ready != null && phase == "Ready")
            {
                ready();
                reply.Error = null;
            }
            else if (request.Action == "decision")
            {
                _handling = reply;
                try
                {
                    reply.Error = CampaignDecisions.Apply(_sim, request, phase, this, out reply.Refresh, out reply.Conflict);
                }
                finally { _handling = null; }
            }
            else if (phase != "Map" || _sim.State.Decided && !_sim.State.VictoryShown || _sim.ClockStopped) reply.Error = "Orders on hold.";
            else if (_sim.State.Mode != CampaignMode.TheatreCommander || Lessons.Running(_sim.State))
                reply.Error = "Shared command is unavailable.";
            else if (request.Action is "air-cancel" or "air-release" && !_air.Current(request.Index, request.FlightRevision, request.Action == "air-cancel"))
            {
                reply.Error = "The flight or launch order changed. Review the queue.";
                reply.Conflict = true;
            }
            else if (request.Action?.StartsWith("air-", StringComparison.Ordinal) == true)
                reply.Error = _air.Manage(request);
            else reply.Error = Command(request, reply);
            _receipts.Remember(request, reply);
            return reply == _checkpointReply ? null : reply;
        }

        internal bool CurrentTarget(int id, int? revision) =>
            revision.HasValue && (_orders.TryGetValue(id, out var order)
                ? order.Revision == revision && order.Matches(_sim.State.Mover(id))
                : revision == 0 && _sim.State.Mover(id) != null);

        internal bool CurrentFlight(int id, int revision) => _air.Current(id, revision);

        // The host can draw a new course before the next network publication.
        // Stamp just the unit drawn, so another deliberate click can follow it
        // while older requests in flight still fail their revision check.
        internal MapRequest ReviewDrawn(Mover unit)
        {
            if (_phase != "Map" || !_orders.TryGetValue(unit.Id, out var previous) ||
                previous.Unit != unit || _sim.State.Mover(unit.Id) != unit) return null;
            if (!previous.Matches(unit)) _orders[unit.Id] = new Orders(unit, checked(++_sequence));
            return Review(unit.Id);
        }

        internal MapRequest Review(int id) =>
            _orders.TryGetValue(id, out var order) ? new MapRequest
                { Session = Session, PhaseId = _phaseId, Id = id, Revision = order.Revision } : null;

        internal bool MatchesUnit(MapRequest request, int id) =>
            request.Id == id && _orders.TryGetValue(id, out var order) && request.Revision == order.Revision &&
            ReferenceEquals(_sim.State.Mover(id), order.Unit) && order.Matches(order.Unit);
    }
}
