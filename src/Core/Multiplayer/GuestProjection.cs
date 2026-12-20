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
        private readonly Dictionary<string, int> _tracks = new Dictionary<string, int>();
        private int _nextContact;
        private readonly Dictionary<ContactKind, string> _symbols = new Dictionary<ContactKind, string>();
        private readonly Dictionary<int, string> _details = new Dictionary<int, string>();
        private string _session, _layers, _station;
        private long _revision;

        internal sealed class Detail
        {
            public string Nation, Type, Loadout, Destination, From, To, Mission;
            public int Deck, Squadron, Target;
            public double Range, Radius, Lat, Lon;
            public string ReturnReason, LandingBase;
            public bool RealSpeed, SailWhenCalm;
            public double WeatherCap, Pace;
            public int SeaState;
            public long LeavingUntil;
            public MapPoint Egress, Aim;
            public int TakeOffCount;
            public bool Unarmed;
            public SpeedStep Telegraph;
            public ContactRing? Ring;
            public ConvoyPhase Phase;
            public string Base, Segment;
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
            public List<Squadron> Squadrons;
            public List<PendingFlight> Pending;
            public Dictionary<string, BaseStock> Stocks;
        }

        internal static string Pack(object item)
        {
            using var text = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            MapTransport.Serializer().Serialize(text, item);
            return text.ToString();
        }

        internal static T Unpack<T>(string data)
        {
            using var text = new StringReader(data);
            using var json = new Newtonsoft.Json.JsonTextReader(text);
            return MapTransport.Serializer().Deserialize<T>(json);
        }

        internal static string Describe(Mover mover)
        {
            var mission = mover.Mission;
            var detail = new Detail
            {
                Mission = mission?.Kind.ToString(), Nation = mover.Nation, Radius = mission?.AreaNm ?? 0,
                Lat = mission?.Point.Lat ?? 0, Lon = mission?.Point.Lon ?? 0,
                Base = mission?.BaseId, Pace = mission?.PaceKnots ?? 0,
                Aim = mission?.AimedAt is GeoPoint end ? new MapPoint { Lat = end.Lat, Lon = end.Lon } : null,
                Segment = mission?.SegmentId,
                Target = mission?.Kind is MissionKind.Refuel or MissionKind.CoverLanding or
                    MissionKind.Escort or MissionKind.Follow or MissionKind.Cover or
                    MissionKind.Rendezvous or MissionKind.Replenish ? mission.TargetId : 0
            };
            if (mover is TaskForce group)
            {
                detail.Destination = group.DestinationPortId;
                detail.SailWhenCalm = group.SailWhenCalm;
                detail.From = group.Convoy?.FromBaseId;
                detail.To = group.Convoy?.ToBaseId;
                detail.RealSpeed = group.AtRealSpeed;
                detail.WeatherCap = group.WeatherKnots;
                detail.SeaState = group.WeatherSeaState;
                detail.LeavingUntil = group.LeavingPortUntil.Ticks;
                if (group.LeavingPortAt is GeoPoint exit) detail.Egress = new MapPoint { Lat = exit.Lat, Lon = exit.Lon };
                detail.Telegraph = group.Telegraph;
                detail.Ring = group.Ring;
                detail.Phase = group.Convoy?.Phase ?? default;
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
                detail.Aircraft = f.Airframes;
                detail.Weapons = f.Weapons;
            }
            return Pack(detail);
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
            if (_revision >= frame.Revision) return;
            if (_session == null)
            {
                // Never transfer unit types for an unidentified track. The map symbol
                // needs a local representative of its category to draw a marker.
                foreach (var hull in s.TaskForces.SelectMany(t => t.Ships))
                    _symbols[display.Catalog.IsSubmarine(hull.UnitIni) ? ContactKind.Submarine : ContactKind.Surface] = hull.UnitIni;
                var type = s.Squadrons.SelectMany(q => q.Airframes).FirstOrDefault()?.UnitIni;
                if (type != null) _symbols[ContactKind.Air] = type;
                s.Intel.Clear();
                s.Slides.Clear();
                s.Messages.Clear();
            }
            _session = frame.Session;
            s.Now = new DateTime(frame.Ticks);
            s.EmconDefault = frame.Emcon;
            s.Points[frame.Side] = frame.Points;
            s.Renown[frame.Side] = frame.Renown;
            if (s.Player != null && !string.IsNullOrEmpty(frame.Commander)) s.Player.Name = frame.Commander;
            foreach (var pair in frame.Will) s.WarWill.Will[pair.Key] = pair.Value;
            foreach (var b in frame.Bases)
                if (s.OwnerOf(b.Id) != b.Owner) s.SetOwner(b.Id, b.Owner);

            // Preserve mover references across updates. No local scenario group survives the first frame.
            var groups = s.TaskForces.Where(t => _details.ContainsKey(t.Id)).ToDictionary(t => t.Id);
            var flights = s.Flights.Where(t => _details.ContainsKey(t.Id)).ToDictionary(t => t.Id);
            s.TaskForces.Clear();
            s.Flights.Clear();
            var live = new HashSet<int>();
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
                mover.SideId = frame.Side;
                mover.Position = new GeoPoint(u.Lat, u.Lon);
                mover.SpeedKnots = u.Speed;
                if (!_details.TryGetValue(u.Id, out var last) || last != u.Detail || mover.Nation == null)
                {
                    var d = Unpack<Detail>(u.Detail);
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
                        t.LeavingPortAt = d.Egress == null ? (GeoPoint?)null : new GeoPoint(d.Egress.Lat, d.Egress.Lon);
                        t.Telegraph = d.Telegraph;
                        t.Ring = d.Ring;
                        t.Convoy = u.Convoy ? new Convoy { FromBaseId = d.From, ToBaseId = d.To, Phase = d.Phase, Ships = u.Ships } : null;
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
                        f.Airframes.Clear();
                        f.Airframes.AddRange(d.Aircraft);
                        f.Weapons.Clear();
                        foreach (var p in d.Weapons) f.Weapons[p.Key] = p.Value;
                    }
                    mover.Mission = Enum.TryParse(u.Mission, out MissionKind kind)
                        ? new GroupMission { Kind = kind, Point = new GeoPoint(d.Lat, d.Lon), AreaNm = d.Radius,
                            TargetId = d.Target, BaseId = d.Base, SegmentId = d.Segment, PaceKnots = d.Pace,
                            AimedAt = d.Aim == null ? (GeoPoint?)null : new GeoPoint(d.Aim.Lat, d.Aim.Lon) }
                        : null;
                    _details[u.Id] = u.Detail;
                }
                if (mover is TaskForce task) { task.PortId = u.Port; s.TaskForces.Add(task); }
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
                }
                if (mover.Route.Count > u.Route.Count) mover.Route.RemoveRange(u.Route.Count, mover.Route.Count - u.Route.Count);
            }
            foreach (int id in _details.Keys.Where(k => !live.Contains(k)).ToArray()) _details.Remove(id);
            if (frame.Air?.Station != null && frame.Air.Station != _station)
            {
                s.Squadrons.Clear();
                s.PendingFlights.Clear();
                var station = Unpack<Station>(frame.Air.Station);
                s.Squadrons.AddRange(station.Squadrons);
                s.PendingFlights.AddRange(station.Pending);
                s.Stocks.Clear();
                foreach (var pair in station.Stocks) s.Stocks[pair.Key] = pair.Value;
                _station = frame.Air.Station;
            }
            if (frame.Air != null)
                foreach (var pair in frame.Air.Fields) BaseOrders.SetReserve(s, pair.Key, pair.Value);
            var visible = new HashSet<string>(frame.Tracks.Select(t => t.Key));
            foreach (var old in _tracks.Keys.Where(k => !visible.Contains(k)).ToArray()) _tracks.Remove(old);
            var intel = s.IntelOf(frame.Side);
            intel.Datums.Clear();
            display.GuestIntelRevision++;
            var contacts = intel.Contacts;
            contacts.Clear();
            foreach (var track in frame.Tracks)
            {
                if (!_tracks.TryGetValue(track.Key, out int id)) _tracks[track.Key] = id = --_nextContact;
                var c = new Contact { MoverId = id, Kind = track.Kind, Position = new GeoPoint(track.Lat, track.Lon),
                    LastSeen = new DateTime(track.Seen), Name = track.Label, SideId = track.Side,
                    Identified = track.Identified, Count = track.Count, Nation = track.Nation };
                c.Source = track.Source;
                if (track.Outer > 0)
                {
                    c.DatumFrom = c.Position;
                    c.DatumBearingDeg = track.Bearing;
                    c.DatumInnerNm = track.Inner;
                    c.DatumOuterNm = track.Outer;
                    c.DatumHalfAngleDeg = track.HalfAngle;
                    c.DatumOf = track.DatumKind;
                    c.ReportBaseId = track.ReportBase;
                    intel.Datums[id] = c;
                    continue;
                }
                c.CourseDeg = track.Course;
                c.SpeedKnots = track.Speed;
                c.Stopped = track.Stopped;
                c.Convoy = track.Convoy;
                c.Units.AddRange(track.Types);
                if (c.Units.Count == 0 && _symbols.TryGetValue(track.Kind, out string symbol))
                    c.Units.Add(symbol);
                contacts[id] = c;
                if (!s.Definition.fogOfWar)
                {
                    var target = Intel.ContactMarkers.StandIn(c);
                    if (target is TaskForce t) s.TaskForces.Add(t);
                    if (target is Flight f) s.Flights.Add(f);
                }
            }
            if (frame.LayerHash != _layers)
            {
                Unpack<MapLayers>(frame.Layers).Restore(display);
                _layers = frame.LayerHash;
            }
            s.Command.Sync(s);
            _revision = frame.Revision;
        }
    }
}
