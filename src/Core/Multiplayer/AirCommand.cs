using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // A seat can have one air assignment alongside its naval group. Issuing a new grant
    // returns existing sorties to the host. No transient seat metadata enters a save.
    internal sealed class AirCommand
    {
        private readonly CampaignSim _sim;
        private CampaignState State => _sim.State;
        private string _field;
        private int _squadron;
        private Hull _deck;
        private readonly HashSet<PendingFlight> _pending = new HashSet<PendingFlight>();
        private readonly Dictionary<int, FlightOrder> _flights = new Dictionary<int, FlightOrder>();

        private sealed class FlightOrder
        {
            public Flight Flight;
            public int Revision;
            public RoutePoint[] Route;
            public GroupMission Mission;
            public void Update()
            {
                Revision++;
                Route = Flight.Route.Where(p => p.IsWaypoint).ToArray();
                Mission = Flight.Mission;
            }
        }

        public AirCommand(CampaignSim sim) => _sim = sim;

        public static bool FieldAllowed(CampaignState state, string field) =>
            state.Mode == CampaignMode.TheatreCommander && !Lessons.Running(state) && field != null &&
            state.Definition.Base(field) != null && Career.MayOrderBase(state, field) &&
            state.Command?.Automatic(state.Command.NodeOfBase(field)) != true;

        private bool AtField(Squadron s, string field) => s != null && field != null && s.BaseId == field &&
            s.AirliftOf == null && Career.CommandsSquadron(State, s);

        public bool Assign(string field, int squadron, int deck, TaskForce group)
        {
            Hull carrier = null;
            if (deck != 0)
            {
                if (field != null || squadron != 0 || Lessons.Running(State) || !MapOrders.Eligible(_sim, group)) return false;
                carrier = _sim.Deck.Carriers(group).FirstOrDefault(h => h.Id == deck);
                if (carrier == null) return false;
            }
            else if (field != null)
            {
                if (!FieldAllowed(State, field) || !State.Squadrons.Any(s => AtField(s, field) &&
                    (squadron == 0 || s.Id == squadron))) return false;
            }
            else if (squadron != 0) return false;
            _field = field;
            _squadron = squadron;
            _deck = carrier;
            _pending.Clear();
            _flights.Clear();
            return true;
        }

        public bool Controls(int id) => _flights.ContainsKey(id);
        public bool Pending(int id) => _pending.Any(p => p.Id == id && State.PendingFlights.Contains(p));

        public bool CanGrant(Flight f) => f != null && State.Flights.Contains(f) &&
            FromStation(f.SquadronId, f.CarrierHullId) && f.Airframes.Count > 0 &&
            !f.Returning && !f.Unarmed && f.Airlift == null && f.Rebase == null && f.FrontSupportId == 0 &&
            State.Command?.Flies(f.Id) != true && Career.MayOrder(State, f);

        public bool Grant(Flight f)
        {
            if (!CanGrant(f) || Controls(f.Id)) return false;
            var entry = new FlightOrder { Flight = f };
            entry.Update();
            _flights.Add(f.Id, entry);
            return true;
        }

        private bool FromStation(int squadron, int deck) => _deck != null ? _deck.Id == deck :
            _field != null && deck == 0 && (_squadron == 0 || _squadron == squadron) &&
            AtField(State.Squadron(squadron), _field);

        // Return true when the assignment itself has been revoked.
        public bool Refresh(TaskForce group)
        {
            if (_field == null && _deck == null) return false;
            if (_deck != null ? !MapOrders.Eligible(_sim, group) || !group.Ships.Contains(_deck)
                : !FieldAllowed(State, _field) || (_squadron != 0 && !AtField(State.Squadron(_squadron), _field)))
            {
                Assign(null, 0, 0, null);
                return true;
            }
            foreach (var p in _pending.ToArray())
            {
                if (State.PendingFlights.Contains(p))
                {
                    if (!FromStation(p.SquadronId, p.CarrierHullId) || p.Commanded || p.StationId != 0 ||
                        p.AlertLineId != 0 || p.FrontSupportId != 0 || p.Rebase != null || p.Airlift != null) _pending.Remove(p);
                    continue;
                }
                _pending.Remove(p);
                // Launch allocates a fresh mover ID. Only follow the original airframes on this sortie.
                var flight = State.Flights.FirstOrDefault(f => FromStation(f.SquadronId, f.CarrierHullId) &&
                    f.Airframes.Count > 0 && f.Airframes.Count == p.Airframes.Count && f.Airframes.All(p.Airframes.Contains));
                if (flight != null) Grant(flight);
            }
            foreach (var order in _flights.Values.ToArray())
            {
                var f = order.Flight;
                if (!CanGrant(f))
                    _flights.Remove(f.Id);
                else if (order.Route == null || order.Mission != f.Mission ||
                    !order.Route.SequenceEqual(f.Route.Where(p => p.IsWaypoint))) order.Update();
            }
            return false;
        }

        private IEnumerable<AirChoice> Choices()
        {
            if (_deck != null)
            {
                var spec = _sim.Catalog.Ship(_deck.UnitIni);
                foreach (var row in _sim.Deck.Wing(_deck).Where(w => w.Flies))
                {
                    var loads = CarrierAir.Loadouts(_sim.Catalog, row.Type, spec, State.Now.Year);
                    if (loads.Count > 0) yield return new AirChoice { Type = row.Type, Label = _sim.Catalog.DisplayName(row.Type),
                        Ready = Math.Min(_sim.Deck.CycleLeft(_deck), _sim.Supports.Free(_deck, row.Type)),
                        Loads = loads.Select(l => l.Name).ToList() };
                }
            }
            else if (_field != null)
                foreach (var s in State.Squadrons.Where(s => AtField(s, _field) && (_squadron == 0 || s.Id == _squadron)))
                    foreach (string type in s.Airframes.Select(a => a.UnitIni).Distinct())
                    {
                        var loads = _sim.Catalog.Aircraft(type)?.LoadoutsIn(State.Now.Year);
                        if (loads == null || loads.Count == 0) continue;
                        yield return new AirChoice { Type = type, Label = s.Name + " · " + _sim.Catalog.DisplayName(type),
                            Squadron = s.Id, Ready = _sim.Supports.Free(s, type), Loads = loads.Select(l => l.Name).ToList() };
                    }
        }

        public void Project(MapFrame view)
        {
            if (_deck != null || _field != null)
            {
                view.Air = new MapAir { Field = _field, Squadron = _squadron, Deck = _deck?.Id ?? 0,
                    Name = _deck?.Name ?? State.Base(_field).name, Choices = Choices().ToList(),
                    Reserve = _field != null ? BaseOrders.ReserveOf(State, _field) : 0 };
                view.Air.Callsigns = Callsigns.Available(State, State.PlayerSideId, 8);
                view.Air.Station = GuestProjection.Pack(new GuestProjection.Station
                {
                    Squadrons = State.Squadrons.Where(s => _field != null && AtField(s, _field) &&
                        (_squadron == 0 || s.Id == _squadron)).ToList(),
                    Pending = _pending.OrderBy(p => p.Id).ToList(),
                    Stock = _field != null && State.Stocks.TryGetValue(_field, out var stock) ? stock : null
                });
                foreach (var pending in _pending.OrderBy(p => p.Id))
                    view.Air.Pending.Add(new AirQueueItem { Id = pending.Id, ReadyAt = pending.ReadyAt.Ticks,
                        Name = pending.Callsign, Launching = pending.LaunchWhenReady });
            }
            foreach (var f in State.Flights)
            {
                if (!State.IsPlayerSide(f.SideId)) continue;
                bool owned = _flights.TryGetValue(f.Id, out var order);
                var u = new MapUnit { Detail = GuestProjection.Describe(f), Airborne = true, Controllable = owned, Id = f.Id, Name = f.Name,
                    Lat = f.Position.Lat, Lon = f.Position.Lon, Ships = f.Airframes.Count, Speed = f.SpeedKnots,
                    Mission = f.Returning ? "Returning" : f.Mission?.Kind.ToString(), Revision = order?.Revision ?? 0,
                    Fuel = f.MaxFuelNm > 0 ? f.FuelNm / f.MaxFuelNm : 0 };
                if (owned)
                    foreach (var p in f.Route)
                        u.Route.Add(new MapPoint { Lat = p.Point.Lat, Lon = p.Point.Lon, Waypoint = p.IsWaypoint });
                view.Units.Add(u);
            }
        }

        public string Manage(MapRequest request)
        {
            const string unavailable = "Air assignment unavailable.";
            if (_field == null && _deck == null) return unavailable;
            if (request.Action == "air-reserve")
                return _field != null && _squadron == 0 && request.Count >= 0 && request.Count <= 100 &&
                    BaseOrders.SetReserve(State, _field, request.Count / 100.0) ? null : unavailable;

            if (request.Action == "air-cancel" || request.Action == "air-release")
            {
                var p = _pending.FirstOrDefault(x => x.Id == request.Index);
                if (p == null || !State.PendingFlights.Contains(p)) return unavailable;
                if (request.Action == "air-release")
                    return p.LaunchWhenReady ? "Launch already requested." : _sim.Air.Launch(p);
                _pending.Remove(p);
                _sim.Air.Cancel(p);
                return null;
            }
            if (request.Action != "air-prepare" && request.Action != "air-launch") return unavailable;
            var choice = Choices().FirstOrDefault(c => c.Squadron == request.Squadron && c.Type == request.Type);
            if (choice == null || !choice.Loads.Contains(request.Loadout)) return "Loadout unavailable.";
            if (request.Count < 1 || request.Count > choice.Ready) return "Check the number of ready aircraft.";
            bool launch = request.Action == "air-launch";
            string error = _deck == null
                ? BaseStrikes.RunwayOutText(State, _field) ?? _sim.Weather.FieldClosedText(_field)
                : _sim.Deck.LaunchRefused(_deck) ?? _sim.Weather.DeckClosedText(_deck.Id);
            if (launch && error != null) return error;
            var available = Callsigns.Available(State, State.PlayerSideId, 8);
            var name = request.Callsign ?? available.FirstOrDefault();
            if (name != null && !available.Contains(name)) return "Select an available callsign.";
            if (name == null) return "No free callsign.";
            var pending = _deck == null
                ? _sim.Air.Prepare(State.Squadron(choice.Squadron), choice.Type, request.Loadout, request.Count, name, false, out error)
                : _sim.Deck.Prepare(_deck, choice.Type, request.Loadout, request.Count, name, false, out error);
            if (pending == null) return error ?? unavailable;
            if (launch && (error = _sim.Air.Launch(pending)) != null)
            {
                _sim.Air.Cancel(pending);
                return error;
            }
            _pending.Add(pending);
            return null;
        }

        public string Fly(MapRequest request)
        {
            if (!_flights.TryGetValue(request.Id, out var order) || request.Revision != order.Revision)
                return "Flight orders have changed.";
            Flight f = order.Flight;
            var at = new GeoPoint(request.Lat, State.Definition.bounds.Continuous(request.Lon));
            if (!(request.Action is "rtb" or "cancel" or "cover") && !State.Definition.bounds.Contains(at.Lat, at.Lon)) return "Outside the theatre.";
            string error;
            switch (request.Action)
            {
                case "course":
                case "append": error = _sim.Missions.Course(f, at, request.Action == "append"); break;
                case "move":
                    error = _sim.Orders.MoveWaypoint(f, request.Index, at);
                    if (error == null) { _sim.Missions.Cancel(f); _sim.Weather.WarnRoute(f); }
                    break;
                case "cover":
                    var friendly = State.Mover(request.Index) as TaskForce;
                    if (friendly == null || !friendly.AtSea || !State.IsPlayerSide(friendly.SideId)) return "Select a friendly group.";
                    error = _sim.Missions.Cover(f, friendly);
                    break;
                case "cap": error = _sim.Missions.Cap(f, at); break;
                case "search":
                    if (request.Count != 0 && !Missions.Sizes.Contains((double)request.Count)) return "Choose a standard search size.";
                    error = _sim.Missions.Search(f, at, request.Count == 0 ? Missions.AreaNm : request.Count);
                    break;
                case "cancel": _sim.Missions.End(f); error = null; break;
                case "rtb": _sim.Orders.ReturnToBase(f); error = null; break;
                default: return "Unsupported flight order.";
            }
            if (error == null)
            {
                State.Command?.Detach(State, f.Id);
                order.Update();
            }
            return error;
        }
    }
}
