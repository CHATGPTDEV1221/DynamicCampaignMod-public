using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Both players use the same friendly aircraft, launch queues and stores.
    internal sealed class AirCommand
    {
        private readonly CampaignSim _sim;
        private readonly FlightOrders _orders = new();

        internal bool Current(int id, int revision, bool cancel = false)
        {
            var flight = State.PendingFlights.FirstOrDefault(p => p.Id == id);
            return flight != null && (cancel || flight.Rebase == null) && (!cancel || flight.AlertLineId == 0) && Pending(flight) && _orders.Matches(State, flight, revision);
        }
        private CampaignState State => _sim.State;
        public AirCommand(CampaignSim sim) => _sim = sim;

        private bool FieldAllowed(string field) =>
            field != null && State.Definition.Base(field) != null && State.IsPlayerSide(State.OwnerOf(field)) &&
            Career.MayOrderBase(State, field) && State.Command?.Automatic(State.Command.NodeOfBase(field)) != true;

        private bool Available(Squadron s) => s != null && State.IsPlayerSide(s.SideId) &&
            s.AirliftOf == null && FieldAllowed(s.BaseId) && Career.CommandsSquadron(State, s);

        private IEnumerable<Hull> Decks() => State.TaskForces.Where(g => MapOrders.Eligible(_sim, g))
            .SelectMany(g => _sim.Deck.Carriers(g));

        private bool Addressable(PendingFlight p) => !p.Commanded && p.StationId == 0 &&
            p.FrontSupportId == 0 && p.Airlift == null && (p.AlertLineId == 0 ||
                p.CarrierHullId == 0 && p.Rebase == null && State.AlertLines.Any(l => l.Id == p.AlertLineId &&
                    l.BaseId == State.Squadron(p.SquadronId)?.BaseId && l.UnitIni == p.UnitIni && l.LoadoutName == p.LoadoutName));

        private bool Pending(PendingFlight p) => Addressable(p) &&
            (p.CarrierHullId != 0 ? Decks().Any(h => h.Id == p.CarrierHullId) : Available(State.Squadron(p.SquadronId)));

        public bool CanAddress(Flight f) => f != null && State.IsPlayerSide(f.SideId) && f.Airframes.Count > 0 &&
            State.Command?.Flies(f.Id) != true && Career.MayOrder(State, f);

        public bool CanFly(Flight f) => CanAddress(f) && !f.Returning && !f.Unarmed && f.Airlift == null &&
            f.Rebase == null && f.FrontSupportId == 0;

        public MapAir Project(string previousStation = null)
        {
            // Show the whole friendly queue, including automatic patrols and transfers.
            // The dictionaries above the station payload still govern which orders are legal.
            var squadrons = State.Squadrons.Where(s => State.IsPlayerSide(s.SideId)).ToList();
            var available = squadrons.Where(Available).ToList();
            var fields = available.Select(s => s.BaseId).Distinct();
            var friendly = new HashSet<int>(squadrons.Select(s => s.Id));
            var hulls = new HashSet<int>(State.TaskForces.Where(t => State.IsPlayerSide(t.SideId)).SelectMany(t => t.Ships).Select(h => h.Id));
            bool Visible(int squadron, int deck) => deck != 0 ? hulls.Contains(deck) : friendly.Contains(squadron);
            var pending = State.PendingFlights.Where(p => Visible(p.SquadronId, p.CarrierHullId)).OrderBy(p => p.Id).ToList();
            var decks = Decks().Select(h => h.Id).ToList();
            var orders = new Dictionary<int, bool>();
            if (pending.Count != 0)
            {
                // Local to this snapshot. Commands still re-evaluate the live flight.
                var permitted = new HashSet<int>(available.Select(s => s.Id));
                var carriers = new HashSet<int>(decks);
                foreach (var p in pending)
                    if (Addressable(p) && (p.CarrierHullId != 0 ? carriers.Contains(p.CarrierHullId) : permitted.Contains(p.SquadronId)))
                        orders.Add(p.Id, p.LaunchWhenReady);
            }
            return new MapAir
            {
                Fields = fields.ToDictionary(id => id, id => BaseOrders.ReserveOf(State, id)),
                Decks = decks,
                Pending = orders,
                Versions = _orders.Capture(State, pending, orders),
                Callsigns = Callsigns.Available(State, State.PlayerSideId, 8),
                Station = MapJson.Pack(new
                {
                    Squadrons = squadrons,
                    Pending = pending.Select(p => new
                    {
                        p.Id, p.Callsign, p.SquadronId, p.UnitIni, p.LoadoutName, p.Airframes, p.ReadyAt, p.LaunchWhenReady,
                        p.Weapons, p.FuelT, p.Airlift, p.AlertLineId, p.StationId, p.CarrierHullId, p.Commanded,
                        p.FrontSupportId, p.Rebase, Order = GuestProjection.VisibleMission(p.Order), p.OrderRelieved
                    }),
                    Supports = State.FrontSupports.Where(p => Visible(p.SquadronId, p.CarrierHullId)),
                    Reliefs = State.ReliefStations.Where(p => Visible(p.SquadronId, p.CarrierHullId)).Select(p => new
                    {
                        p.Id, p.BaseId, p.UnitIni, p.LoadoutName, p.SquadronId, p.Count, p.CarrierHullId,
                        Mission = GuestProjection.VisibleMission(p.Mission), p.FlightId, p.ReliefPendingId,
                        p.ReliefFlightId, p.ReliefCallsign, p.Waiting, p.ShortTold
                    }),
                    Stocks = State.Stocks.Where(p => State.IsPlayerSide(State.OwnerOf(p.Key))).ToDictionary(p => p.Key, p => p.Value)
                }, previousStation)
            };
        }

        // A stored preference may exceed the aircraft still on alert. Raising
        // an already capped value must not lower that preference.
        internal static int RaidSize(AlertLine line) => Math.Min(line.Count, line.SendPerRaid);
        internal static void StepRaid(AlertLine line, int step)
        {
            int size = RaidSize(line);
            if (step > 0 && size >= line.Count) return;
            line.SendPerRaid = Math.Max(1, size + step);
        }

        internal static string SourceKey(int squadron, int deck, string type) => $"dispatch/{squadron}/{deck}/{type}";

        // Recheck on the authority, including local host clicks from an older panel.
        // The ordinary land-based preparation helper can otherwise take fewer aircraft.
        internal static string CheckDispatch(CampaignSim sim, Squadron squadron, Hull deck, string type, int count, string name)
        {
            if (string.IsNullOrEmpty(type) || count < 1 || (deck == null) == (squadron == null))
                return "Select a flight and a source.";
            int free = deck == null ? sim.Supports.Free(squadron, type) : sim.Supports.Free(deck, type);
            if (free < count) return "Fewer aircraft are available. Review the flight size.";
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ||
                sim.State.PendingFlights.Any(p => p.Callsign == name) || sim.State.Flights.Any(f => f.Name == name))
                return "Select an available callsign.";
            return null;
        }

        public string Manage(MapRequest request)
        {
            const string unavailable = "Air unit unavailable.";
            if (request.Action == "air-reserve")
                return FieldAllowed(request.Type) && request.Reserve == BaseOrders.ReserveOf(State, request.Type) &&
                    State.Squadrons.Any(s => s.BaseId == request.Type && Available(s)) &&
                    request.Count >= 0 && request.Count <= 100 &&
                    BaseOrders.SetReserve(State, request.Type, request.Count / 100.0) ? null : unavailable;

            if (request.Action == "air-cancel" || request.Action == "air-release")
            {
                var p = State.PendingFlights.FirstOrDefault(x => x.Id == request.Index);
                if (p == null || !Pending(p) || p.Rebase != null && request.Action != "air-cancel" ||
                    !_orders.Matches(State, p, request.FlightRevision)) return unavailable;
                if (p.LaunchWhenReady != request.Launching) return "Launch orders changed. Check the queue.";
                if (request.Action == "air-release")
                {
                    if (p.LaunchWhenReady) return "Launch already requested.";
                    string refusal = _sim.Air.Launch(p);
                    if (refusal == null) p.AlertLineId = 0;
                    return refusal;
                }
                if (p.AlertLineId != 0) return unavailable;
                _sim.Air.Cancel(p);
                return null;
            }
            if (request.Action != "air-prepare" && request.Action != "air-launch") return unavailable;
            if (request.Count < 1 || string.IsNullOrEmpty(request.Type) || string.IsNullOrEmpty(request.Loadout) ||
                (request.Deck > 0) == (request.Squadron > 0) || request.Deck < 0 || request.Squadron < 0) return unavailable;
            Hull deck = null;
            Squadron squadron = null;
            int ready;
            bool launch = request.Action == "air-launch";
            string error;
            if (request.Deck > 0)
            {
                deck = Decks().FirstOrDefault(h => h.Id == request.Deck);
                if (deck == null || !_sim.Deck.Wing(deck).Any(w => w.Flies && w.Type == request.Type) ||
                    !CarrierAir.Loadouts(_sim.Catalog, request.Type, _sim.Catalog.Ship(deck.UnitIni), State.Now.Year)
                        .Any(l => l.Name == request.Loadout)) return unavailable;
                ready = Math.Min(_sim.Deck.CycleLeft(deck), _sim.Supports.Free(deck, request.Type));
                error = _sim.Deck.LaunchRefused(deck) ?? _sim.Weather.DeckClosedText(deck.Id);
            }
            else
            {
                squadron = State.Squadron(request.Squadron);
                if (!Available(squadron) || !squadron.Airframes.Any(a => a.UnitIni == request.Type) ||
                    _sim.Catalog.Aircraft(request.Type)?.LoadoutsIn(State.Now.Year)?.Any(l => l.Name == request.Loadout) != true)
                    return unavailable;
                ready = _sim.Supports.Free(squadron, request.Type);
                error = BaseStrikes.RunwayOutText(State, squadron.BaseId) ?? _sim.Weather.FieldClosedText(squadron.BaseId);
            }
            if (request.Count > ready) return "Check the number of ready aircraft.";
            if (launch && error != null) return error;
            var available = Callsigns.Available(State, State.PlayerSideId, 8);
            var name = request.Callsign ?? available.FirstOrDefault();
            if (name != null && !available.Contains(name)) return "Select an available callsign.";
            if (name == null) return "No free callsign.";
            var pending = deck == null
                ? _sim.Air.Prepare(squadron, request.Type, request.Loadout, request.Count, name, false, out error)
                : _sim.Deck.Prepare(deck, request.Type, request.Loadout, request.Count, name, false, out error);
            if (pending == null) return error ?? unavailable;
            if (launch && (error = _sim.Air.Launch(pending)) != null)
            {
                _sim.Air.Cancel(pending);
                return error;
            }
            return null;
        }

        public string Fly(Flight f, MapRequest request)
        {
            if (!CanAddress(f)) return "Flight unavailable.";
            if (request.Action == "land")
                return new FlightDetails(_sim).Land(f, request.Type);
            if (request.Action == "rtb" && !f.Returning)
            {
                _sim.Orders.ReturnToBase(f);
                return null;
            }
            if (!CanFly(f)) return "Flight unavailable.";
            var at = new GeoPoint(request.Lat, State.Definition.bounds.Continuous(request.Lon));
            if (!(request.Action is "cancel" or "cover" or "coverlane" or "refuel") &&
                !State.Definition.bounds.Contains(at.Lat, at.Lon)) return "Outside the theatre.";
            string error;
            switch (request.Action)
            {
                case "course":
                case "append": error = _sim.Missions.Course(f, at, request.Action == "append"); break;
                case "move":
                    error = _sim.Orders.MoveWaypoint(f, request.Index, at);
                    if (error == null) { _sim.Missions.Cancel(f); _sim.Weather.WarnRoute(f); }
                    break;
                case "refuel":
                    error = _sim.Missions.Refuel(f, State.Mover(request.Index) as Flight);
                    break;
                case "tanker-station": error = _sim.Missions.TankerStation(f, at); break;
                case "coverlane":
                    if (string.IsNullOrEmpty(request.Type)) return "Select a supply lane.";
                    error = _sim.Missions.CoverLane(f, request.Type);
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
                default: return "Unsupported flight order.";
            }
            if (error == null)
            {
                State.Command?.Detach(State, f.Id);
            }
            return error;
        }
    }
}
