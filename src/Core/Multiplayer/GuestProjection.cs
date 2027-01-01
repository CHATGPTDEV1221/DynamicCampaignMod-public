using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Populate the normal campaign map from known units only. A replay never owns the clock.
    internal sealed class GuestProjection
    {
        public long AppliedRevision => _revision;
        private readonly Dictionary<string, int> _tracks = new Dictionary<string, int>();
        private int _nextContact;
        private List<MapTrack> _seen;
        private readonly Dictionary<int, string> _details = new Dictionary<int, string>();
        private readonly Dictionary<int, TaskForce> _groups = new();
        private readonly Dictionary<int, Flight> _flights = new();
        private readonly HashSet<int> _live = new();
        private readonly HashSet<int> _troopCarriers = new();
        private string _session, _layers, _fronts, _station, _admiralty, _prompts;
        private int? _groupSeed;
        private IReadOnlyList<MapLayers.Marker> _presentedMarkers;
        private long _revision;
        private Dictionary<int, FlightVersion> _flightVersions;
        private readonly MapBriefing _briefing = new MapBriefing();
        private readonly MapValidation _validation = new MapValidation();
        private readonly HashSet<string> _baseIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> _sideIds = new(StringComparer.Ordinal);
        private bool _repair;
        private long _repairedSync;

        internal sealed class Detail
        {
            public string Nation, Type, Loadout, Destination;
            public int Deck, Squadron, Support, DetachedFrom, LeftHull;
            public double Range;
            public GroupMission Mission;
            public Convoy Convoy;
            public AirliftLoad Airlift;
            public RebaseOrder Rebase, Hops;
            public bool HoldsOverCarrier, WeatherRecalled;
            public GeoPoint? MeetingAt, HoldAimedAt;
            public string ReturnReason, LandingBase;
            public bool RealSpeed, SailWhenCalm;
            public double WeatherCap;
            public int SeaState;
            public long LeavingUntil, InPortSince;
            public MapPoint Egress;
            public int TakeOffCount;
            public bool Unarmed;
            public SpeedStep Telegraph;
            public ContactRing? Ring;
            public double TankerFuel;
            public int MeetingTanker, BingoTanker;
            public Rules Rules;
            public EmconSetting Emcon;
            public Dictionary<int, State.Station> Stations;
            public List<Hull> Hulls;
            public List<Airframe> Aircraft;
            public Dictionary<string, int> Weapons;
        }

        internal sealed class Station
        {
            public List<Squadron> Squadrons { get; set; }
            public List<PendingFlight> Pending { get; set; }
            public List<FrontSupport> Supports { get; set; }
            public List<ReliefStation> Reliefs { get; set; }
            public Dictionary<string, BaseStock> Stocks { get; set; }
        }

        internal static string Pack(object item) => MapJson.Pack(item);

        internal static T Unpack<T>(string data)
        {
            using var text = new StringReader(data);
            using var json = new Newtonsoft.Json.JsonTextReader(text);
            var serializer = MapTransport.Serializer();
            serializer.Converters.Add(new PointReader());
            return serializer.Deserialize<T>(json);
        }

        // GeoPoint has readonly coordinates, including inside nullable map annotations.
        private sealed class PointReader : Newtonsoft.Json.JsonConverter
        {
            public override bool CanConvert(Type type) => type == typeof(GeoPoint) || type == typeof(GeoPoint?);
            public override object ReadJson(Newtonsoft.Json.JsonReader reader, Type type, object existing, Newtonsoft.Json.JsonSerializer serializer)
            {
                if (reader.TokenType == Newtonsoft.Json.JsonToken.Null && type == typeof(GeoPoint?)) return null;
                var point = serializer.Deserialize<MapPoint>(reader);
                return new GeoPoint(point.Lat, point.Lon);
            }
            public override void WriteJson(Newtonsoft.Json.JsonWriter writer, object value, Newtonsoft.Json.JsonSerializer serializer) =>
                throw new NotSupportedException();
        }

        // Include visible routes and station information. Private contact histories
        // and the simulation's internal enemy target IDs stay on the host.
        internal static GroupMission VisibleMission(GroupMission mission)
        {
            if (mission == null) return null;
            var visible = new GroupMission
            {
                Kind = mission.Kind, Point = mission.Point, AreaNm = mission.AreaNm, Area = mission.Area,
                BaseId = mission.BaseId, PaceKnots = mission.PaceKnots, AimedAt = mission.AimedAt,
                SegmentId = mission.SegmentId, FrontId = mission.FrontId, StationId = mission.StationId,
                CellId = mission.CellId, RailNodeId = mission.RailNodeId, SiteOrderId = mission.SiteOrderId,
                Leg = mission.Leg, HoldSince = mission.HoldSince, AimedTime = mission.AimedTime,
                TargetId = FriendlyTarget(mission)
            };
            if (mission.Kind == MissionKind.Refuel) visible.Then.AddRange(mission.Then);
            return visible;
        }

        internal static int FriendlyTarget(GroupMission mission) =>
            mission?.Kind is MissionKind.Refuel or MissionKind.CoverLanding or MissionKind.Join or
                MissionKind.Escort or MissionKind.Follow or MissionKind.Cover or
                MissionKind.Rendezvous or MissionKind.Replenish ? mission.TargetId : 0;

        // Only this wire representation separates fuel from hull composition.
        // The campaign's save serializer and the live hulls are untouched.
        private sealed class UnitContract : Newtonsoft.Json.Serialization.DefaultContractResolver
        {
            protected override Newtonsoft.Json.Serialization.JsonProperty CreateProperty(
                System.Reflection.MemberInfo member, Newtonsoft.Json.MemberSerialization serialization)
            {
                var property = base.CreateProperty(member, serialization);
                if (member.DeclaringType == typeof(Hull) && member.Name == nameof(Hull.Fuel)) property.Ignored = true;
                if (member.DeclaringType == typeof(Hull) && member.Name == nameof(Hull.RefitGeneration))
                    property.DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore;
                return property;
            }
        }

        private static readonly UnitContract Contract = new UnitContract();

        internal static string Describe(Mover mover, string previous = null)
        {
            var detail = new Detail { Nation = mover.Nation, Mission = VisibleMission(mover.Mission) };
            if (mover is TaskForce group)
            {
                detail.Destination = group.DestinationPortId;
                detail.SailWhenCalm = group.SailWhenCalm;
                detail.Convoy = group.Convoy;
                detail.RealSpeed = group.AtRealSpeed;
                detail.WeatherCap = group.WeatherKnots;
                detail.SeaState = group.WeatherSeaState;
                detail.LeavingUntil = group.LeavingPortUntil.Ticks;
                detail.InPortSince = group.AtSea ? 0 : group.InPortSince.Ticks;
                if (group.LeavingPortAt is GeoPoint exit) detail.Egress = new MapPoint { Lat = exit.Lat, Lon = exit.Lon };
                detail.Telegraph = group.Telegraph;
                detail.Ring = group.Ring;
                detail.Rules = group.Rules;
                detail.Emcon = group.Emcon;
                detail.Hulls = group.Ships;
                detail.Stations = group.Stations;
            }
            else if (mover is Flight f)
            {
                detail.Type = f.UnitIni;
                detail.Loadout = f.LoadoutName;
                detail.Squadron = f.SquadronId;
                detail.Deck = f.CarrierHullId;
                detail.Range = f.MaxFuelNm;
                detail.TankerFuel = f.TankerFuelT;
                detail.MeetingTanker = f.MeetingTankerId;
                detail.BingoTanker = f.BingoTankerId;
                detail.ReturnReason = f.ReturnReason;
                detail.LandingBase = f.LandingBaseId;
                detail.TakeOffCount = f.AircraftAtTakeOff;
                detail.Unarmed = f.Unarmed;
                detail.Airlift = f.Airlift;
                detail.Rebase = f.Rebase;
                detail.Hops = f.Hops;
                detail.Support = f.FrontSupportId;
                detail.DetachedFrom = f.DetachedFromHullId;
                detail.LeftHull = f.LeftHullId;
                detail.MeetingAt = f.MeetingAt;
                detail.HoldAimedAt = f.HoldAimedAt;
                detail.HoldsOverCarrier = f.HoldsOverCarrier;
                detail.WeatherRecalled = f.WeatherRecalled;
                detail.Aircraft = f.Airframes;
                detail.Weapons = f.Weapons;
            }
            return MapJson.Pack(detail, previous, Contract);
        }

        internal static void UseDirectCommand(CampaignSim sim)
        {
            var state = sim.State;
            if (state.Mode != CampaignMode.TheatreCommander || state.Command == null)
                throw new InvalidOperationException("Multiplayer requires Theatre Commander.");
            var tree = state.Command;
            if (tree.HumanOnly) return;
            tree.HumanOnly = true;
            foreach (var node in tree.Nodes) node.Setting = Automation.Manual;
            tree.Sync(state);
            if (tree.Memory != null && tree.Nodes.Count != 0)
            {
                sim.AI.RecallNow(tree.Nodes[0]);
                tree.Memory.Tasks.Clear();
            }
        }

        public void Apply(CampaignSim display, MapFrame frame)
        {
            var s = display.State;
            if (!s.Command.HumanOnly || frame == null || s.Definition.Id != frame.Campaign ||
                s.PlayerSideId != frame.Side || (_session != null && _session != frame.Session))
                throw new InvalidDataException("Different campaign.");
            if (s.Definition.fogOfWar != frame.FogOfWar)
                throw new InvalidDataException("Campaign fog of war differs from the host.");
            if (!frame.GroupSeed.HasValue || _groupSeed.HasValue && frame.GroupSeed != _groupSeed)
                throw new InvalidDataException("Campaign seed changed during synchronization.");
            if (_revision >= frame.Revision) return;
            if (frame.RepairSync > _repairedSync) _repair = true;
            // Parse all dependent sections before touching the displayed state.
            // Retain the decoded detail for this batch only, then update existing
            // mover objects so open panels keep their references.
            var groups = _groups;
            var flights = _flights;
            groups.Clear();
            flights.Clear();
            foreach (var g in s.TaskForces) if (g.Id < 0 || _details.ContainsKey(g.Id)) groups.Add(g.Id, g);
            foreach (var f in s.Flights) if (f.Id < 0 || _details.ContainsKey(f.Id)) flights.Add(f.Id, f);
            var details = new Dictionary<int, Detail>();
            MapAdmiralty orders = null;
            Action publishLayers = null, publishLand = null;
            List<MapLayers.Lane> routes = null;
            MapPrompts prompts = null;
            Station station = null;
            Action panels;
            try
            {
                if (!_validation.Valid(frame) || frame.Bases.Count != s.Definition.bases.Count ||
                    frame.Air == null || frame.Admiralty == null || frame.Layers == null || frame.LayerHash == null ||
                    frame.Fronts == null || frame.FrontHash == null)
                    throw new InvalidDataException("Incomplete campaign picture.");
                // Index once per picture instead of searching the entire definition
                // for every port, owner and airfield. Reuse only the storage.
                _baseIds.Clear();
                _sideIds.Clear();
                foreach (var item in s.Definition.bases) _baseIds.Add(item.id);
                foreach (var side in s.Definition.sides) _sideIds.Add(side.id);
                foreach (var b in frame.Bases)
                    if (!_baseIds.Contains(b.Id) || b.Friendly != (b.Owner == frame.Side) ||
                        !string.IsNullOrEmpty(b.Owner) && !_sideIds.Contains(b.Owner))
                        throw new InvalidDataException("Invalid base ownership.");
                foreach (var field in frame.Air.Fields)
                    if (!_baseIds.Contains(field.Key) || !(field.Value >= 0 && field.Value <= 1))
                        throw new InvalidDataException("Invalid airfield reserve.");
                _troopCarriers.Clear();
                foreach (var unit in frame.Units)
                {
                    if (unit.Port != null && !_baseIds.Contains(unit.Port))
                        throw new InvalidDataException("Invalid task force port.");
                    TaskForce group = null;
                    bool known = unit.Airborne ? flights.TryGetValue(unit.Id, out var flight) && flight.Nation != null :
                        groups.TryGetValue(unit.Id, out group) && group.Nation != null;
                    Detail decoded = null;
                    if (_repair || !known || !_details.TryGetValue(unit.Id, out var previous) || unit.Detail != previous)
                    {
                        decoded = Unpack<Detail>(unit.Detail);
                        if (decoded == null || unit.Airborne && decoded.InPortSince != 0 ||
                            decoded.LeavingUntil < 0 || decoded.LeavingUntil > DateTime.MaxValue.Ticks ||
                            (unit.Airborne ? decoded.Aircraft == null || decoded.Weapons == null :
                                decoded.Hulls == null || decoded.Stations == null))
                            throw new InvalidDataException("Invalid unit details.");
                        if (unit.Airborne && (decoded.Aircraft.Count != unit.Ships || decoded.Aircraft.Any(a => a == null) ||
                            !MapValidation.Finite(decoded.Range) || !MapValidation.Finite(decoded.TankerFuel)))
                            throw new InvalidDataException("Invalid air group.");
                        details.Add(unit.Id, decoded);
                    }
                    if (unit.Airborne) continue;
                    var cargo = decoded != null ? decoded.Convoy : group.Convoy;
                    if (unit.Port == null && cargo?.Troops == true) _troopCarriers.Add(unit.Id);
                    long arrival = decoded?.InPortSince ?? group.InPortSince.Ticks;
                    if (arrival < 0 || arrival > frame.Ticks || unit.Port == null && arrival != 0)
                        throw new InvalidDataException("Invalid arrival time.");
                    var hulls = decoded?.Hulls ?? group.Ships;
                    if (unit.Hulls == null || hulls.Count != unit.Hulls.Length || unit.Ships != hulls.Count)
                        throw new InvalidDataException("Ship roster changed.");
                    for (int i = 0; i < hulls.Count; ++i)
                        if (hulls[i] == null || hulls[i].RefitGeneration < 0 || hulls[i].Id != unit.Hulls[i].Id || !MapValidation.Finite(unit.Hulls[i].Fuel))
                            throw new InvalidDataException("Unexpected hull.");
                }
                if (_repair || _admiralty != frame.Admiralty) orders = MapAdmiralty.Decode(display, frame.Admiralty, frame.Ticks);
                if (_repair || frame.Air.Station != _station || _flightVersions == null ||
                    !frame.Air.Versions.SequenceEqual(_flightVersions))
                {
                    station = Unpack<Station>(frame.Air.Station);
                    MapValidation.Collections(station);
                    if (station.Squadrons.Any(q => q.SideId != frame.Side) ||
                        station.Squadrons.Select(q => q.Id).Distinct().Count() != station.Squadrons.Count)
                        throw new InvalidDataException("Invalid air station.");
                    var previous = s.PendingFlights.ToDictionary(p => p.Id);
                    var ids = new HashSet<int>();
                    int controlled = 0;
                    for (int i = 0; i < station.Pending.Count; i++)
                    {
                        var p = station.Pending[i];
                        if (p == null || !ids.Add(p.Id) || p.Airframes.Any(a => a == null))
                            throw new InvalidDataException("Invalid flight queue.");
                        if (!frame.Air.Versions.TryGetValue(p.Id, out var v)) continue;
                        if (frame.Air.Pending[p.Id] != p.LaunchWhenReady) throw new InvalidDataException("Mismatched flight.");
                        controlled++;
                        p.SharedGeneration = v.Generation;
                        if (!_repair && previous.TryGetValue(p.Id, out var old) && old.SharedGeneration == v.Generation &&
                            _flightVersions != null && _flightVersions.TryGetValue(p.Id, out var was) && was.Equals(v) &&
                            Pack(old) == Pack(p)) station.Pending[i] = old;
                    }
                    if (controlled != frame.Air.Versions.Count) throw new InvalidDataException("Missing pending flight.");
                }
                if (_repair || frame.LayerHash != _layers)
                {
                    if (MapLayers.Hash(frame.Layers) != frame.LayerHash) throw new InvalidDataException("Layer mismatch.");
                    var layers = Unpack<MapLayers>(frame.Layers);
                    MapValidation.Layers(display, layers);
                    routes = layers.Routes;
                    publishLayers = display.Lanes.PrepareDisplay(layers.Routes, layers.Segments, layers.Crosses);
                }
                if (_repair || frame.FrontHash != _fronts)
                {
                    var land = MapLayers.Land.Read(frame);
                    MapValidation.Land(display, land, frame.Ticks);
                    publishLand = MapLayers.PrepareLand(display, land, _repair ? null : _presentedMarkers);
                    frame.CachedLand = land;
                }
                if (_repair || _prompts != frame.Prompts)
                    prompts = frame.Prompts == null ? new MapPrompts() : Unpack<MapPrompts>(frame.Prompts);
                if (prompts?.FinalReports is int[] reports && (reports.Length > SharedPapers.Limit ||
                    reports.Any(id => id <= 0) || reports.Distinct().Count() != reports.Length))
                    throw new InvalidDataException("Invalid report queue.");
                panels = _briefing.Prepare(display, frame, _repair, _tracks, routes,
                    _troopCarriers, station?.Supports ?? s.FrontSupports);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _repair = true;
                throw new InvalidDataException("Invalid campaign picture.", ex);
            }
            if (_session == null)
            {
                // Keep representative game art out of the observed unit list.
                display.GuestSymbols = new Dictionary<ContactKind, string>();
                foreach (var hull in s.TaskForces.SelectMany(t => t.Ships))
                    display.GuestSymbols[display.Catalog.IsSubmarine(hull.UnitIni) ? ContactKind.Submarine : ContactKind.Surface] = hull.UnitIni;
                var type = s.Squadrons.SelectMany(q => q.Airframes).FirstOrDefault()?.UnitIni;
                if (type != null) display.GuestSymbols[ContactKind.Air] = type;
                s.Intel.Clear();
                s.Slides.Clear();
                s.Messages.Clear();
            }
            if (orders != null)
            {
                MapAdmiralty.Apply(s, orders, display.Admiralty);
                display.Briefings.Index(s);
                display.GuestOrdersRevision++;
            }
            // Rebuilt maps normally start with this seed. Also repair an existing
            // projection that has already sampled its own local weather.
            _groupSeed = frame.GroupSeed;
            if (s.GroupSeed != _groupSeed.Value)
            {
                s.GroupSeed = _groupSeed.Value;
                display.Weather.ResetModel();
            }
            s.Now = new DateTime(frame.Ticks);
            s.Difficulty = frame.Difficulty.Value;
            s.EmconDefault = frame.Emcon;
            s.Points[frame.Side] = frame.Points;
            s.Renown[frame.Side] = frame.Renown;
            if (s.Player != null && !string.IsNullOrEmpty(frame.Commander)) s.Player.Name = frame.Commander;
            foreach (var pair in frame.Will) s.WarWill.Will[pair.Key] = pair.Value;
            bool ownerChanged = false;
            foreach (var b in frame.Bases)
                if (s.OwnerOf(b.Id) != b.Owner)
                {
                    s.SetOwner(b.Id, b.Owner);
                    ownerChanged = true;
                }

            // Preserve mover references across updates. No local scenario group survives the first frame.
            s.TaskForces.Clear();
            s.Flights.Clear();
            var live = _live;
            var captions = FlightLabels.BeginDisplay(s);
            live.Clear();
            foreach (var u in frame.Units)
            {
                live.Add(u.Id);
                Mover mover;
                if (u.Airborne)
                    mover = flights.TryGetValue(u.Id, out var flight) ? flight : new Flight();
                else
                    mover = groups.TryGetValue(u.Id, out var group) ? group : new TaskForce();
                mover.Id = u.Id;
                mover.Name = u.Name;
                if (u.FlightLabel != null) captions[u.Id] = (u.FlightLabel, u.FlightTip);
                mover.SideId = frame.Side;
                mover.Position = new GeoPoint(u.Lat, u.Lon);
                mover.SpeedKnots = u.Speed;
                if (details.TryGetValue(u.Id, out var d))
                {
                    mover.Nation = d.Nation;
                    if (mover is TaskForce t)
                    {
                        t.Ships.Clear();
                        t.Ships.AddRange(d.Hulls);
                        t.Stations.Clear();
                        foreach (var pair in d.Stations) t.Stations[pair.Key] = pair.Value;
                        t.DestinationPortId = d.Destination;
                        t.SailWhenCalm = d.SailWhenCalm;
                        t.Emcon = d.Emcon;
                        t.Rules = d.Rules;
                        t.AtRealSpeed = d.RealSpeed;
                        t.WeatherKnots = d.WeatherCap;
                        t.WeatherSeaState = d.SeaState;
                        t.LeavingPortUntil = new DateTime(d.LeavingUntil);
                        t.InPortSince = new DateTime(d.InPortSince);
                        t.LeavingPortAt = d.Egress == null ? (GeoPoint?)null : new GeoPoint(d.Egress.Lat, d.Egress.Lon);
                        t.Telegraph = d.Telegraph;
                        t.Ring = d.Ring;
                        t.Convoy = d.Convoy;
                    }
                    else if (mover is Flight f)
                    {
                        f.UnitIni = d.Type;
                        f.LoadoutName = d.Loadout;
                        f.SquadronId = d.Squadron;
                        f.CarrierHullId = d.Deck;
                        f.MaxFuelNm = d.Range;
                        f.TankerFuelT = d.TankerFuel;
                        f.MeetingTankerId = d.MeetingTanker;
                        f.BingoTankerId = d.BingoTanker;
                        f.ReturnReason = d.ReturnReason;
                        f.LandingBaseId = d.LandingBase;
                        f.AircraftAtTakeOff = d.TakeOffCount;
                        f.Unarmed = d.Unarmed;
                        f.Airlift = d.Airlift;
                        f.Rebase = d.Rebase;
                        f.Hops = d.Hops;
                        f.FrontSupportId = d.Support;
                        f.DetachedFromHullId = d.DetachedFrom;
                        f.LeftHullId = d.LeftHull;
                        f.MeetingAt = d.MeetingAt;
                        f.HoldAimedAt = d.HoldAimedAt;
                        f.HoldsOverCarrier = d.HoldsOverCarrier;
                        f.WeatherRecalled = d.WeatherRecalled;
                        f.Airframes.Clear();
                        f.Airframes.AddRange(d.Aircraft);
                        f.Weapons.Clear();
                        foreach (var p in d.Weapons) f.Weapons[p.Key] = p.Value;
                    }
                    mover.Mission = d.Mission;
                }
                if (mover is TaskForce task)
                {
                    task.PortId = u.Port;
                    for (int i = 0; i < task.Ships.Count; ++i)
                        task.Ships[i].Fuel = u.Hulls[i].Fuel;
                    s.TaskForces.Add(task);
                }
                else if (mover is Flight air)
                {
                    air.FuelNm = air.MaxFuelNm * u.Fuel;
                    air.Returning = u.Mission == "Returning";
                    s.Flights.Add(air);
                }
                for (int i = 0; i < u.Route.Count; i++)
                {
                    var p = u.Route[i];
                    if (i == mover.Route.Count) mover.Route.Add(new RoutePoint());
                    mover.Route[i].Point = new GeoPoint(p.Lat, p.Lon);
                    mover.Route[i].IsWaypoint = p.Waypoint;
                    mover.Route[i].Stop = p.Stop;
                }
                if (mover.Route.Count > u.Route.Count) mover.Route.RemoveRange(u.Route.Count, mover.Route.Count - u.Route.Count);
            }
            if (station != null)
            {
                display.GuestStationRevision++;
                s.Squadrons.Clear();
                s.PendingFlights.Clear();
                s.Squadrons.AddRange(station.Squadrons);
                s.PendingFlights.AddRange(station.Pending);
                s.FrontSupports.Clear();
                s.FrontSupports.AddRange(station.Supports);
                s.ReliefStations.Clear();
                s.ReliefStations.AddRange(station.Reliefs);
                s.Stocks.Clear();
                foreach (var pair in station.Stocks) s.Stocks[pair.Key] = pair.Value;
            }
            if (frame.Air != null)
                foreach (var pair in frame.Air.Fields) BaseOrders.SetReserve(s, pair.Key, pair.Value);
            var visible = new HashSet<string>(frame.Tracks.Select(t => t.Key));
            foreach (var old in _tracks.Keys.Where(k => !visible.Contains(k)).ToArray()) _tracks.Remove(old);
            var intel = s.IntelOf(frame.Side);
            intel.Datums.Clear();
            if (_repair || ownerChanged || !ReferenceEquals(_seen, frame.Tracks)) display.GuestIntelRevision++;
            _seen = frame.Tracks;
            (display.GuestConvoys ??= new Dictionary<int, ConvoySighting>()).Clear();
            (display.GuestAirlifts ??= new Dictionary<int, AirliftSighting>()).Clear();
            var contacts = intel.Contacts;
            contacts.Clear();
            foreach (var track in frame.Tracks)
            {
                if (!_tracks.TryGetValue(track.Key, out int id)) _tracks[track.Key] = id = --_nextContact;
                var c = new Contact { MoverId = id, Track = id, Kind = track.Kind, Position = new GeoPoint(track.Lat, track.Lon),
                    LastSeen = new DateTime(track.Seen), Name = track.Label, SideId = track.Side,
                    Identified = track.Identified, Count = track.Count, Nation = track.Nation };
                c.Source = track.Source;
                if (track.FlightLabel != null) captions[id] = (track.FlightLabel, track.FlightTip);
                if (track.Outer > 0)
                {
                    c.DatumFrom = c.Position;
                    c.DatumBearingDeg = track.Bearing;
                    c.DatumInnerNm = track.Inner;
                    c.DatumOuterNm = track.Outer;
                    c.DatumHalfAngleDeg = track.HalfAngle;
                    c.DatumOf = track.DatumKind;
                    c.ReportBaseId = track.ReportBase;
                    // Only the public bearing and uncertainty limits are needed.
                    // DatumLabel measures this distance from the current sensor.
                    if (!c.IsCircle)
                        c.Position = GeoPoint.Offset(c.DatumFrom, c.DatumBearingDeg, (track.Inner + track.Outer) * 0.5);
                    intel.Datums[id] = c;
                    continue;
                }
                c.CourseDeg = track.Course;
                c.SpeedKnots = track.Speed;
                c.Stopped = track.Stopped;
                c.Convoy = track.Convoy;
                if (track.Cargo != null) display.GuestConvoys[id] = track.Cargo;
                if (track.Airlift != null) display.GuestAirlifts[id] = track.Airlift;
                c.Units.AddRange(track.Types);
                contacts[id] = c;
                if (!s.Definition.fogOfWar)
                {
                    Mover prior = track.Kind == ContactKind.Air
                        ? (flights.TryGetValue(id, out var plane) ? plane : null)
                        : (groups.TryGetValue(id, out var fleet) ? fleet : null);
                    var target = Intel.ContactMarkers.StandIn(c, prior);
                    if (target != null) target.SpeedKnots = track.Speed;
                    if (target is TaskForce t) s.TaskForces.Add(t);
                    if (target is Flight f) s.Flights.Add(f);
                }
            }
            publishLayers?.Invoke();
            publishLand?.Invoke();
            panels?.Invoke();
            if (publishLayers != null || station != null) display.Flow.Displayed();
            if (prompts != null)
            {
                // The guest can close the panel before the host confirms cancellation.
                // Keep the same offer alive across refreshes while the host still shows it.
                if (prompts.MergeKey == null || prompts.MergeFrom == 0 || prompts.MergeInto == 0)
                    s.PendingMerge = null;
                else if (display.Prompts?.MergeKey != prompts.MergeKey || !prompts.ShowsMerge(s.PendingMerge))
                    s.PendingMerge = new PendingMerge { FromId = prompts.MergeFrom, IntoId = prompts.MergeInto };
                display.Prompts = prompts;
            }
            display.Satellites.DisplayAt(s.Now);
            foreach (int id in _details.Keys.Where(k => !live.Contains(k)).ToArray()) _details.Remove(id);
            foreach (var u in frame.Units) _details[u.Id] = u.Detail;
            _session = frame.Session;
            _station = frame.Air.Station;
            _flightVersions = frame.Air.Versions;
            _admiralty = frame.Admiralty;
            _prompts = frame.Prompts;
            _layers = frame.LayerHash;
            if (publishLand != null) _presentedMarkers = frame.CachedLand.Markers;
            _fronts = frame.FrontHash;
            if (_repair) _repairedSync = Math.Max(_repairedSync, frame.RepairSync);
            _repair = false;
            _revision = frame.Revision;
            if (prompts != null) display.RemoteSeat?.Papers.Receive(s, prompts);
        }
    }
}
