using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C3) The weather's rules (WeatherRules)
    // applied to the campaign each step, for both sides alike (the same rules for the AI; no new AI behaviour: AI weather routing waits
    // for the AI rework). The weather is the model's (WeatherModel.For(state).At) at the campaign's hour
    // (WeatherTimeline.HourOf: the overlay changes once a game hour, so a deck drawn red on the map is closed here that same hour).
    // - Ship speed caps (UpdateCaps, each step before anything moves): each group at sea sails at its slowest member's cap for the sea state
    //   where it is (TaskForce.WeatherKnots, read by Movement.SpeedOf: every ETA, the map's 6x on top, and the speed shown, "18 kn (heavy
    //   seas)": Movement.SpeedText).
    // - Patrol craft stay in port at sea state 7+ (SortieRefused, read by Orders.Sortie for every sortie of both sides: the AI's tasks ask
    //   again later as for any refused sortie; the player's order from the base screen waits, Orders.SortieWhenCalm, TaskForce.SailWhenCalm,
    //   and is carried out here once the sea goes down).
    // - Air operations (Update): a field closed in a typhoon, a deck in a typhoon or at sea state 8+, take no launches (AirOperations.
    //   LaunchRefused: a flight arming stays armed and takes off once it reopens) and no landings (AirOperations.Arrive). Flights aloft whose
    //   field closes are recalled and diverted at once to the nearest open field of their side they can reach (AirOperations.ReturnToBase,
    //   which bases them there once landed, as any diversion: 0.23); with none in reach, to the nearest open one at all (the fuel rules as
    //   ever: lost if it runs dry first, unless a tanker meets it), and with none open anywhere they hold over their own and land once it
    //   reopens. A carrier's flights whose deck closes are recalled to her and hold off her: she may sail out of the sea, or it may ease;
    //   once a flight's fuel is down to what it needs for the nearest open landing it can reach (another carrier of its side with room for
    //   its type, CarrierWings.LostOf, or a field), it diverts there (DivertCarrierFlight); with none in reach it waits for her deck and is
    //   lost if it runs dry first (AirOperations.UpdateFlight's fuel rule).
    // - The player told (Notice) when one of their decks or fields closes, and when it is open again once it has stayed open ReopenSettleHours
    //   (the samples change once an hour: a deck on the edge of sea state 8 would be told every hour), the flights diverted named in the
    //   same line.
    // - The route warning (WarnRoute: the player's course order, Missions.Course and a waypoint dragged) and the route's weather for the order
    //   panel and the map's red stretches (RouteOf: RouteWeather, cached).
    internal sealed class WeatherEffects
    {
        // An "open again" line waits until the place has stayed open this long.
        public const double ReopenSettleHours = 1;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;
        private readonly Orders _orders;
        private WeatherModel _model;

        // The weather at a point and hour (the model's; a test pins its own: what was read from the one before is forgotten).
        public Func<GeoPoint, DateTime, WeatherSample> Sample
        {
            get => _sample;
            set
            {
                _sample = value;
                ResetModel();
            }
        }

        private Func<GeoPoint, DateTime, WeatherSample> _sample;

        public WeatherEffects(CampaignState state, IUnitCatalog catalog, AirOperations air, Orders orders)
        {
            _state = state;
            _catalog = catalog;
            _air = air;
            _orders = orders;
            // (Not through Sample's setter: a loaded game's groups keep the sea they last read.)
            _sample = (p, utc) => (_model ??= WeatherModel.For(_state)).At(p, utc);
        }

        internal void ResetModel()
        {
            _model = null;
            _routes.Clear();
            foreach (var group in _state.TaskForces) group.WeatherReadHour = default;
        }

        // The weather at a point now (the campaign's hour).
        public WeatherSample At(GeoPoint p) => Sample(p, WeatherTimeline.HourOf(_state.Now));

        // --- Ships ---------------------------------------------------------------------------------------------------------------------

        private readonly Dictionary<string, WeatherRules.SeaKeeping> _keeping = new Dictionary<string, WeatherRules.SeaKeeping>();

        private WeatherRules.SeaKeeping KeepingOf(Hull ship)
        {
            if (!_keeping.TryGetValue(ship.UnitIni, out WeatherRules.SeaKeeping k))
                _keeping[ship.UnitIni] = k = WeatherRules.KeepingOf(_state, _catalog, ship);
            return k;
        }

        // The cap of a group at sea in a sea state: its slowest member's (PositiveInfinity: none).
        public double CapOf(TaskForce group, int seaState)
        {
            double cap = double.PositiveInfinity;
            foreach (Hull ship in group.Ships)
                cap = Math.Min(cap, WeatherRules.CapKnots(KeepingOf(ship), seaState));
            return cap;
        }

        // Each group at sea: its cap where it is now (0 in port, or none).
        public void UpdateCaps()
        {
            foreach (TaskForce group in _state.TaskForces)
            {
                if (!group.AtSea || group.Ships.Count == 0)
                {
                    group.WeatherKnots = 0;
                    group.WeatherSeaState = 0;
                    continue;
                }
                // (The sea state where it is, looked at again once the hour turns or it has sailed CapSlackNm: the samples change hourly and
                // over tens of miles, and this runs twice a step for every group.)
                DateTime hour = WeatherTimeline.HourOf(_state.Now);
                if (group.WeatherReadHour != hour || GeoPoint.DistanceNm(group.WeatherReadAt, group.Position) > CapSlackNm)
                {
                    group.WeatherReadHour = hour;
                    group.WeatherReadAt = group.Position;
                    group.WeatherReadSea = At(group.Position).SeaState;
                }
                double cap = CapOf(group, group.WeatherReadSea);
                group.WeatherKnots = double.IsInfinity(cap) ? 0 : cap;
                group.WeatherSeaState = group.WeatherReadSea;
            }
        }

        public const double CapSlackNm = 5;

        // Why a group can't sail from its port now: it has patrol craft and the sea outside (at its egress, where it would be) is at sea state
        // 7+. Null: it can.
        public string SortieRefused(TaskForce group)
        {
            if (group.AtSea || group.PortId == null || !group.Ships.Any(s => KeepingOf(s) == WeatherRules.SeaKeeping.PatrolCraft))
                return null;
            BaseDefinition port = _state.Base(group.PortId);
            if (port == null)
                return null;
            GeoPoint outside = _orders?.Nav != null && Orders.Egress(_orders.Nav, _state.Position(port)) is GeoPoint egress ? egress : _state.Position(port);
            WeatherSample s = At(outside);
            if (!WeatherRules.PatrolCraftStayInPort(s))
                return null;
            return $"{group.Name} stays in {port.name}: sea state {s.SeaState} outside, too rough for its patrol craft (they sail at sea state {WeatherZones.PatrolInPortSeaState - 1} or less).";
        }

        // --- Air operations --------------------------------------------------------------------------------------------------------------

        public bool FieldClosed(string baseId) => _state.Base(baseId) is BaseDefinition b && WeatherRules.FieldClosed(At(_state.Position(b)));

        // "Kadena AB is closed by Typhoon Kit: no launches or landings until it passes." Null: open.
        public string FieldClosedText(string baseId)
        {
            if (!(_state.Base(baseId) is BaseDefinition b))
                return null;
            WeatherSample s = At(_state.Position(b));
            return WeatherRules.FieldClosed(s) ? $"{b.name} is closed by {WeatherRules.ClosedBy(s)}: no launches or landings until it passes" : null;
        }

        // A group's decks: closed at sea in a typhoon or at sea state 8+ (in port its carriers don't fly on the map anyway).
        public bool DeckClosed(TaskForce group) => group != null && group.AtSea && WeatherRules.DeckClosed(At(group.Position));

        // "Enterprise's deck is closed (sea state 8): no launches or recoveries until the sea goes down." Null: open.
        public string DeckClosedText(int hullId)
        {
            TaskForce group = null;
            Hull hull = _air?.Deck?.HullOf(hullId, out group);
            if (hull == null || !DeckClosed(group))
                return null;
            WeatherSample s = At(group.Position);
            return $"{hull.Name}'s deck is closed by {WeatherRules.ClosedBy(s)}: no launches or recoveries until the {(s.Typhoon ? "typhoon passes" : "sea goes down")}";
        }

        // The diversions of this step by place (the player's flights), named in its closure line or in one of their own.
        private readonly Dictionary<string, List<string>> _diverted = new Dictionary<string, List<string>>();

        // Each step (before the ground launches): flights diverted and recalled, the waiting sorties, the closures told.
        public void Update()
        {
            UpdateCaps();
            _diverted.Clear();
            foreach (Flight flight in _state.Flights.ToList())
            {
                if (!_state.Flights.Contains(flight))
                    continue;
                if (flight.CarrierHullId != 0)
                    CarrierFlight(flight);
                else
                    FieldFlight(flight);
            }
            TellPlaces();
            SailWhenCalm();
            Rejoin();
        }

        private void Diverted(string key, string text)
        {
            if (!_diverted.TryGetValue(key, out List<string> list))
                _diverted[key] = list = new List<string>();
            list.Add(text);
        }

        // A field's flight bound for a closed field (going home, or on a mission from it: recalled): to the nearest open field it can reach.
        private void FieldFlight(Flight flight)
        {
            // (Sim/Rebases: a rebasing flight plans its own way round a closed field; so does an airlift on its way by stops.)
            if (flight.Rebase != null || flight.Hops != null)
                return;
            Home bound = _air.DestinationOf(flight);
            if (bound?.BaseId == null || !FieldClosed(bound.BaseId))
            {
                flight.WeatherRecalled = false;
                return;
            }
            // (One away on a mission or a course is recalled once a closure, as a carrier's: a course or a mission the player gives it
            // afterwards is theirs, until it turns for home, a closed field then diverted again.)
            // ((Sim/Rebases) An unarmed flight counts as homebound in battles alone: here, as any flight on a course.)
            if (!_air.Homebound(flight) || flight.Unarmed && !flight.Returning)
            {
                if (flight.WeatherRecalled)
                    return;
                flight.WeatherRecalled = true;
            }
            string closed = bound.BaseId;
            // (The player's take the nearest open one in reach with room first: FieldLimits.)
            double inReach = flight.FuelNm - AirOperations.ReserveNm(flight);
            string to = NearestOpenField(flight.SideId, flight.Position, inReach, FieldLimits.HasRoom(_state, _catalog, flight.SideId, flight.Airframes.Count, flight))
                        ?? NearestOpenField(flight.SideId, flight.Position, inReach)
                        ?? NearestOpenField(flight.SideId, flight.Position, double.MaxValue);
            // (None open anywhere: it holds over its own, Arrive refusing the landing, and lands once it reopens.)
            if (to == null)
                return;
            WeatherSample s = At(_state.Position(_state.Base(closed)));
            _air.ReturnToBase(flight, $"{_state.Base(closed).name} closed by {WeatherRules.ClosedBy(s)}", to, quiet: true, diverted: true);
            if (_state.IsPlayerSide(flight.SideId))
            {
                string landing = flight.LandingBaseId != null ? _state.Base(flight.LandingBaseId).name : _state.Base(to).name;
                bool reach = GeoPoint.DistanceNm(flight.Position, _state.Position(_state.Base(flight.LandingBaseId ?? to))) <= flight.FuelNm;
                Diverted("f:" + closed, $"{flight.Name} to {landing}" + (reach ? "" : " (beyond its fuel: no open field in reach)"));
            }
        }

        private string NearestOpenField(string sideId, GeoPoint from, double maxNm, Func<string, bool> usable = null) =>
            _state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) == sideId && !FieldClosed(b.id) && (usable == null || usable(b.id)))
                .Select(b => (b.id, Nm: GeoPoint.DistanceNm(from, _state.Position(b)))).Where(x => x.Nm <= maxNm).OrderBy(x => x.Nm).Select(x => x.id).FirstOrDefault();

        // A carrier's flight whose deck is closed: recalled to her (holding off her, AimAtCarrier, Arrive refusing the landing), diverted to
        // the nearest open landing once its fuel is down to what that needs.
        private void CarrierFlight(Flight flight)
        {
            Hull hull = _air.Deck?.HullOf(flight.CarrierHullId, out _);
            TaskForce group = hull == null ? null : _air.Deck.GroupOf(hull);
            if (hull == null || group.SideId != flight.SideId || !DeckClosed(group))
            {
                flight.WeatherRecalled = false;
                return;
            }
            // (Sent to a field by the player: on its way, her deck is no business of its.)
            if (_air.BoundAshore(flight))
                return;
            WeatherSample s = At(group.Position);
            string why = $"{hull.Name}'s deck closed by {WeatherRules.ClosedBy(s)}";
            // (Recalled once a closure: a course the player gives it afterwards is theirs; its fuel brings it back, the diversion below still
            // watching it.)
            if (!flight.Returning && !flight.WeatherRecalled)
            {
                flight.WeatherRecalled = true;
                _air.ReturnToBase(flight, why, quiet: true);
                if (_state.IsPlayerSide(flight.SideId))
                    Diverted("d:" + group.Id, flight.Name);
            }
            // (The way at the flight's cruise, its reserve kept, and two of the longest steps' flying on top, as its bingo is reckoned.)
            double slack = 2 * flight.SpeedKnots * CampaignSim.MaxStepSeconds / 3600, reserve = AirOperations.ReserveNm(flight);
            var (field, deck, way) = NearestOpenLanding(flight, hull);
            if (way == double.MaxValue || flight.FuelNm > way + reserve + slack)
                return;
            if (deck != null)
                CrossDeck(flight, hull, deck, why);
            else
                Ashore(flight, hull, NearestOpenField(flight.SideId, flight.Position, flight.FuelNm, FieldLimits.HasRoom(_state, _catalog, flight.SideId, flight.Airframes.Count, flight)) ?? field, why);
        }

        // The nearest open landing for a carrier's flight away from her deck, by its way there: a field of its side open, or another carrier
        // of its side at sea with her deck open and room for its type (her wing short of as many: CarrierWings.LostOf), within its fuel (its
        // reserve may go: one already short of it diverts at once rather than wait and run dry). (None: way MaxValue.)
        public (string Field, Hull Deck, double WayNm) NearestOpenLanding(Flight flight, Hull from)
        {
            double fuel = flight.FuelNm;
            string field = NearestOpenField(flight.SideId, flight.Position, fuel);
            double best = field == null ? double.MaxValue : GeoPoint.DistanceNm(flight.Position, _state.Position(_state.Base(field)));
            Hull deck = null;
            if (CarrierAir.Eligible(_catalog, flight.UnitIni))
                foreach (TaskForce group in _state.TaskForces.Where(t => t.SideId == flight.SideId && t.AtSea && !DeckClosed(t)))
                    foreach (Hull other in _air.Deck.Carriers(group))
                    {
                        if (other.Id == from.Id || CarrierWings.LostOf(_state, _catalog.Ship(other.UnitIni), other, flight.UnitIni) < flight.Airframes.Count)
                            continue;
                        double nm = GeoPoint.DistanceNm(flight.Position, CarrierAir.Intercept(group, flight.Position, flight.SpeedKnots));
                        if (nm <= fuel && nm < best)
                        {
                            best = nm;
                            deck = other;
                            field = null;
                        }
                    }
            return (field, deck, best);
        }

        // To another carrier of its side: her flight from now on (her wing takes the aircraft as they land aboard, CarrierAir.Recover, into
        // places she had lost; the first's wing is short of them now, as of any aircraft lost: no aircraft is made or doubled).
        private void CrossDeck(Flight flight, Hull from, Hull to, string why)
        {
            flight.CarrierHullId = to.Id;
            flight.Returning = false;
            _air.ReturnToBase(flight, $"{why}, diverted aboard {to.Name}", quiet: true);
            if (_state.IsPlayerSide(flight.SideId))
                _state.Tell(flight.SideId, $"{flight.Name} diverted aboard {to.Name}: {why}, and short of fuel to wait. Her wing takes its {flight.Airframes.Count} {_catalog.DisplayName(flight.UnitIni)} into the places she had lost; {from.Name}'s wing is short of them now.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
        }

        // (The aircraft stay hers) Ashore to a field of its side: a field's flight with no squadron yet, her hull kept
        // (Flight.DetachedFromHullId, counted aloft by her wing: CarrierWings.AloftOf); as it lands it forms or joins her wing's detachment
        // there (AirOperations.WingDetachment: by her hull; the field's stores target raised then), and flies back aboard once she can take it
        // (Rejoin). Nothing is formed for a flight lost on the way.
        private void Ashore(Flight flight, Hull from, string fieldId, string why)
        {
            flight.DetachedFromHullId = from.Id;
            flight.CarrierHullId = 0;
            flight.SquadronId = 0;
            flight.HoldsOverCarrier = false;
            flight.HoldAimedAt = null;
            flight.Returning = false;
            flight.WeatherRecalled = false;
            _air.ReturnToBase(flight, $"{why}, diverted ashore", fieldId, quiet: true, diverted: true);
            if (_state.IsPlayerSide(flight.SideId))
                _state.Tell(flight.SideId, $"{flight.Name} diverted ashore to {_state.Base(fieldId).name}: {why}, and short of fuel to wait. Its {flight.Airframes.Count} {_catalog.DisplayName(flight.UnitIni)} stay {from.Name}'s, waiting there as {from.Name} air wing det., and fly back aboard once she is at sea with her deck open within their reach.",
                    MessageKind.Air, MessageLevel.Notice, flight.Position, flight.Id);
        }

        // Once a step: each carrier wing's detachment ashore (Squadron.DetachedFromHullId) flies its ready aircraft back
        // aboard her, a flight of hers per type (CarrierHullId: home on her as she sails, landing aboard into her wing, CarrierAir.Recover),
        // once she is at sea, of its side, her deck open, within the type's reach of the field (its clean range less its reserve, to where it
        // meets her) and the field itself open. What the field should hold for them is taken off its stores' target; the detachment emptied,
        // with nothing of it flying or arming, is gone. Her sunk (or of another side now): an ordinary squadron (DetachedFromHullId 0).
        public void Rejoin()
        {
            foreach (Squadron squadron in _state.Squadrons.Where(q => q.DetachedFromHullId != 0).ToList())
            {
                Hull hull = _air.Deck?.HullOf(squadron.DetachedFromHullId, out _);
                TaskForce group = hull == null ? null : _air.Deck.GroupOf(hull);
                if (hull == null || group.SideId != squadron.SideId)
                {
                    squadron.DetachedFromHullId = 0;
                    continue;
                }
                // (Its field closed by the weather or its runway bombed out, BaseStrikes.Grounded: nothing takes off.)
                if (!group.AtSea || DeckClosed(group) || FieldClosed(squadron.BaseId) || BaseStrikes.RunwayOut(_state, squadron.BaseId) || _state.OwnerOf(squadron.BaseId) != squadron.SideId)
                    continue;
                GeoPoint field = _state.Position(_state.Base(squadron.BaseId));
                foreach (IGrouping<string, Airframe> type in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready).GroupBy(a => a.UnitIni).ToList())
                {
                    AircraftSpec spec = _catalog.Aircraft(type.Key);
                    LoadoutSpec loadout = spec?.Loadouts.OrderBy(l => l.Weapons.Values.Sum()).FirstOrDefault();
                    if (loadout == null)
                        continue;
                    double range = spec.RangeNm(loadout);
                    double way = GeoPoint.DistanceNm(field, CarrierAir.Intercept(group, field, spec.CruiseKnots));
                    if (way > range * (1 - AirOperations.ReserveFraction))
                        continue;
                    var flight = new Flight
                    {
                        Id = _state.NextId(), Name = squadron.Name, SideId = squadron.SideId, Nation = squadron.Nation, CarrierHullId = hull.Id,
                        UnitIni = type.Key, LoadoutName = loadout.Name, Position = field, SpeedKnots = spec.CruiseKnots, FuelNm = range, MaxFuelNm = range,
                    };
                    foreach (Airframe a in type)
                    {
                        a.Status = AirframeStatus.Airborne;
                        squadron.Airframes.Remove(a);
                        flight.Airframes.Add(a);
                    }
                    flight.AircraftAtTakeOff = flight.Airframes.Count;
                    _state.Flights.Add(flight);
                    Logistics.DropAircraftStores(_state, _catalog, spec, flight.Airframes.Count, squadron.BaseId);
                    _air.ReturnToBase(flight, $"rejoining {hull.Name}", quiet: true);
                    if (_state.IsPlayerSide(flight.SideId))
                        _state.Tell(flight.SideId, $"{squadron.Name}: {flight.Airframes.Count} {_catalog.DisplayName(type.Key)} take off from {_state.Base(squadron.BaseId).name} to rejoin {hull.Name}.",
                            MessageKind.Air, MessageLevel.Notice, field, flight.Id);
                }
                if (squadron.Airframes.Count == 0 && !_state.Flights.Any(f => f.SquadronId == squadron.Id) && !_state.PendingFlights.Any(p => p.SquadronId == squadron.Id)
                    && !_state.ReliefStations.Any(r => r.SquadronId == squadron.Id) && !_state.BuildOrders.Any(o => o.SquadronId == squadron.Id))
                    _state.Squadrons.Remove(squadron);
            }
        }

        // The player's fields (an air base of theirs with a squadron of theirs, or a flight bound for it) and decks (a group at sea with a
        // carrier) whose state changed, told.
        private void TellPlaces()
        {
            string player = _state.PlayerSideId;
            var fields = new HashSet<string>(_state.Squadrons.Where(q => q.SideId == player && q.AirliftOf == null && q.Airframes.Count > 0).Select(q => q.BaseId));
            foreach (Flight flight in _state.Flights.Where(f => f.SideId == player && f.CarrierHullId == 0))
                if (_air.DestinationOf(flight)?.BaseId is string bound)
                    fields.Add(bound);
            foreach (string id in fields.Where(id => _state.Base(id)?.kind == BaseKind.AirBase && _state.OwnerOf(id) == player))
            {
                BaseDefinition b = _state.Base(id);
                WeatherSample s = At(_state.Position(b));
                Note("f:" + id, WeatherRules.FieldClosed(s),
                    $"{b.name} closed by {WeatherRules.ClosedBy(s)}: no launches or landings until it passes",
                    $"{b.name} open again: launches and landings resume", _state.Position(b), 0);
            }
            foreach (TaskForce group in _state.TaskForces.Where(t => t.SideId == player && t.AtSea && _air.Deck != null && _air.Deck.Carriers(t).Count > 0))
            {
                WeatherSample s = At(group.Position);
                string decks = _air.Deck.Carriers(group).Count == 1 ? $"{_air.Deck.Carriers(group)[0].Name}'s deck" : $"{group.Name}'s decks";
                Note("d:" + group.Id, WeatherRules.DeckClosed(s),
                    $"{decks} closed by {WeatherRules.ClosedBy(s)}: no launches or recoveries until the {(s.Typhoon ? "typhoon passes" : "sea goes down")} (armed flights wait)",
                    $"{decks} open again (sea state {s.SeaState}): launches and recoveries resume", group.Position, group.Id);
            }
            // (Diversions of a place whose closure was told before: a line of their own.)
            foreach (var rest in _diverted.Where(d => d.Value.Count > 0))
            {
                string place = rest.Key.StartsWith("d:")
                    ? $"{_state.TaskForces.FirstOrDefault(t => "d:" + t.Id == rest.Key)?.Name ?? "Her group"}'s decks are closed"
                    : $"{_state.Base(rest.Key.Substring(2))?.name ?? "The field"} is closed";
                _state.Tell(player, $"{place}. {Flights(rest.Key, rest.Value)}", MessageKind.Air, MessageLevel.Notice);
            }
            // (Places no longer watched: forgotten, so one coming back is told afresh.)
            foreach (string gone in _state.ClosuresWatched.Keys.Where(k => k.StartsWith("f:") ? !fields.Contains(k.Substring(2)) : !_state.TaskForces.Any(t => "d:" + t.Id == k && t.AtSea)).ToList())
                _state.ClosuresWatched.Remove(gone);
        }

        // "Diverted: Eagle 1 to Misawa AB, Eagle 2 to Naha AB." (a field's), "Recalled to hold off her: Tomcat 1 and Tomcat 2." (a deck's).
        private static string Flights(string key, List<string> flights) =>
            $"{(key.StartsWith("d:") ? "Recalled to hold off her" : "Diverted")}: {Story.Join(flights)}.";

        private void Note(string key, bool closed, string closedText, string openText, GeoPoint where, int moverId)
        {
            if (!_state.ClosuresWatched.TryGetValue(key, out ClosureWatch w))
                _state.ClosuresWatched[key] = w = new ClosureWatch { Closed = closed, Since = _state.Now };
            if (closed != w.Closed)
            {
                w.Closed = closed;
                w.Since = _state.Now;
            }
            if (closed && !w.Told)
            {
                w.Told = true;
                string diverted = _diverted.TryGetValue(key, out List<string> list) && list.Count > 0 ? " " + Flights(key, list) : "";
                _diverted.Remove(key);
                _state.Tell(_state.PlayerSideId, $"{closedText}.{diverted}", MessageKind.Air, MessageLevel.Notice, where, moverId);
            }
            else if (!closed && w.Told && (_state.Now - w.Since).TotalHours >= ReopenSettleHours)
            {
                w.Told = false;
                _state.Tell(_state.PlayerSideId, $"{openText}.", MessageKind.Air, MessageLevel.Notice, where, moverId);
            }
        }

        // The player's groups whose order to sail waits for the sea to go down (TaskForce.SailWhenCalm): sailed once it has.
        private void SailWhenCalm()
        {
            foreach (TaskForce group in _state.TaskForces.Where(t => t.SailWhenCalm).ToList())
            {
                if (group.AtSea || group.PortId == null || _state.OwnerOf(group.PortId) != group.SideId)
                {
                    group.SailWhenCalm = false;
                    continue;
                }
                if (SortieRefused(group) != null)
                    continue;
                string port = _state.Base(group.PortId).name;
                if (_orders.Sortie(group) != null)
                    continue;
                group.SailWhenCalm = false;
                _state.Tell(group.SideId, $"{group.Name} sailed from {port}: the sea has gone down. It waits off the port for orders.",
                    MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
            }
        }

        // --- The route's weather ---------------------------------------------------------------------------------------------------------

        // By group: its course's key (the route, the hour, its map speed) and weather. (One per group, not a single entry,
        // so the bottom bar, the task force panel and the map asking for two groups don't work each other's out again.) Forgotten whole when
        // the weather's source changes (Sample) or it grows past RoutesKept.
        private readonly Dictionary<int, ((DateTime Hour, double Knots) Key, GeoPoint[] Points, RouteWeather Weather)> _routes = new();
        private const int RoutesKept = 32;

        // The weather on a group's course (RouteWeather), worked out once a game hour per course (the order panel and the map ask four times a
        // second). A flight's: none (its course is hours long and the rules that bind it are its deck's and field's).
        public RouteWeather RouteOf(Mover mover)
        {
            if (!(mover is TaskForce group) || !group.AtSea || group.Route.Count == 0)
                return new RouteWeather();
            var key = (WeatherTimeline.HourOf(_state.Now), Movement.MapKnots(group));
            if (_routes.TryGetValue(group.Id, out var known) && known.Key.Equals(key) &&
                RouteLine.Matches(known.Points, group.Route))
                return known.Weather;
            if (_routes.Count >= RoutesKept)
                _routes.Clear();
            RouteWeather weather = RouteWeather.Of(Sample, group.Position, group.Route, Movement.MapKnots(group), _state.Now);
            _routes[group.Id] = (key, RouteLine.Capture(group.Route), weather);
            return weather;
        }

        // (A warning message that doesn't block the order.) The player's course order for one of their groups: told when it runs into a
        // typhoon within the forecast (a Notice; the stretch drawn red by the waypoint layer).
        public void WarnRoute(Mover mover)
        {
            if (!(mover is TaskForce group) || !_state.IsPlayerSide(group.SideId))
                return;
            string warning = RouteOf(group).Warning(group.Name, _state.Now, carriers: _air?.Deck != null && _air.Deck.Carriers(group).Count > 0);
            if (warning != null)
                _state.Tell(group.SideId, warning, MessageKind.Fleet, MessageLevel.Notice, group.Position, group.Id);
        }
    }
}
