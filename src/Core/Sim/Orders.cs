using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What a player (or later the AI) can order. Each returns null when done, or why it couldn't be.
    internal sealed class Orders
    {
        // An order within this distance of a friendly port means "enter that port".
        public const double PortSnapNm = 15;
        // Groups at sea within this of each other can trade ships (Missions.MeetNm, with room to drift while sorting).
        public const double MergeSlackNm = 8;
        // A course to where a group already is (within this) adds no leg.
        public const double ThereNm = 0.1;

        private readonly CampaignState _state;
        private readonly NavGrid _nav;

        // The sea routes (the AI puts its stations at sea by it).
        public NavGrid Nav => _nav;
        private readonly AirOperations _air;
        private readonly IUnitCatalog _catalog;

        public Orders(CampaignState state, NavGrid nav, AirOperations air, IUnitCatalog catalog)
        {
            _state = state;
            _nav = nav;
            _air = air;
            _catalog = catalog;
        }

        // A new course (append = false) or one more waypoint at the end of the current one. Ships are routed
        // round land and enter a friendly port the order ends at; aircraft fly straight and land at a
        // friendly airfield the order ends at. A course to a station at sea (enterPort false: a follow's or an escort's, 0.22)
        // ends at sea even near a port (it sailed for the port, on land, and never reached its station). (0.25, audit F22, F28, F47)
        // enterPort is for a course whose end is meant as a port of call (the player's course, its last waypoint; a group sent home):
        // a patrol's corners, a hunt's aim, a landing's approach, a withdrawal and a waypoint on the way pass false, for a port order
        // also calls a carrier's flights home (CarrierAir.PortOrdered).
        // (0.25, audit F02: the AI's fighters over a threatened base landed as they took off, and its interceptions near a field of
        // its landed instead of meeting the raid) A flight's course onto a friendly field means "land there" only when `toField`:
        // the player's Fly here, an AI ferry. Without it (the AI's missions, the alert lines' interceptions) the course ends where
        // it is aimed, kept clear of our fields (AirOperations.ClearOfFields: a course ending on one lands there, Arrive, and makes
        // no contact on its last leg, Homebound).
        // ((Decks and fields) `toDeck`: the player's own course (Missions.Course), which may end on a carrier's deck: CourseDeck.)
        public string SetCourse(Mover mover, GeoPoint target, bool append, bool enterPort = true, bool toField = true, bool toDeck = false)
        {
            GeoPoint start = append && mover.Route.Count > 0 ? mover.Route[mover.Route.Count - 1].Point : mover.Position;
            var legs = new List<RoutePoint>();

            if (mover is TaskForce taskForce)
            {
                if (!taskForce.AtSea)
                    return $"{taskForce.Name} is in port. Sortie it first.";
                string port = enterPort ? FriendlyPortNear(taskForce.SideId, target) : null;
                GeoPoint destination = target;
                if (port != null)
                    destination = _state.Position(_state.Base(port));
                else if (!_nav.TrySnapToSea(target, out destination))
                    return $"{mover.Name}: no navigable water there.";

                // Already there: nothing to sail (0.22: a leg of no length, sailed in the next step, left an AI box's group
                // plotting its course again every step). Only from where the group is: a waypoint added on to the player's
                // course keeps its leg, however short (their numbering stays as placed).
                bool fromHere = !(append && mover.Route.Count > 0);
                if (!fromHere || GeoPoint.DistanceNm(start, destination) > ThereNm)
                {
                    List<GeoPoint> path = _nav.FindPath(start, destination);
                    if (path == null)
                        return $"{mover.Name}: no sea route to that point.";
                    for (int i = 1; i < path.Count; i++)
                        legs.Add(new RoutePoint { Point = path[i], IsWaypoint = i == path.Count - 1 });
                }
                taskForce.DestinationPortId = port;
                // (0.25, audit F22: where the order into it was given, AddWaypoint.)
                taskForce.DestinationPortOrderedAt = port != null ? target : (GeoPoint?)null;
                // (0.24: carrier flights on the map) A carrier ordered into port calls her flights home (the arming ones stood
                // down) and enters it only once all are aboard (CampaignSim; Sim/CarrierAir).
                if (port != null && _state.IsPlayerSide(taskForce.SideId))
                    _air.Deck?.PortOrdered(taskForce);
            }
            else if (mover is Flight flight)
            {
                // (0.24: own deck only) A carrier's flight's course onto her own deck means land aboard (home); one onto a field is
                // refused. ((Decks and fields) But the player's own course onto a field of ours (`toDeck`) lands it there, joining
                // the field (LandingBaseId: AirOperations.Arrive); never any other course, an automatic withdrawal's.)
                if (flight.CarrierHullId != 0 && _air.HomeOf(flight) is Home deck && deck.DistanceNm(target) <= AirOperations.SnapToFieldNm)
                {
                    _air.ReturnToBase(flight, OrderedReason);
                    return null;
                }
                if (toDeck && !append && CourseDeck(flight, target) is Hull destination)
                    return LandAboard(flight, destination);
                string field = toField ? _air.FieldNear(flight.SideId, target) : null;
                if (flight.CarrierHullId != 0)
                {
                    if (field != null && !(toDeck && !append && _state.IsPlayerSide(flight.SideId)))
                        return $"{flight.Name} flies from a carrier: it lands only aboard her, not at {_state.Base(field).name}.";
                    if (!append)
                        flight.LandingBaseId = field;
                }
                GeoPoint end = field != null ? _state.Position(_state.Base(field)) : toField ? target : _air.ClearOfFields(flight.SideId, target, start);
                legs.Add(new RoutePoint { Point = end, IsWaypoint = true });
                // The player's course replaces a return to base; fuel will force one again if needed.
                flight.Returning = false;
            }

            if (!append)
                mover.Route.Clear();
            mover.Route.AddRange(legs);
            return null;
        }

        // (Decks and fields) A course of the player's onto the deck of a carrier of ours at sea (within SnapToFieldNm of her group,
        // nearer than any field of ours; for a deck's flight, another carrier than her own). Aboard her when her class
        // carries its type and she has room for the whole flight (CarrierAir.Adopt: her flight from now on, home on her as she sails), else her first deck for a refusal. The player's side only; never an airlift's.
        private Hull CourseDeck(Flight flight, GeoPoint target)
        {
            if (_air.Deck == null || !_state.IsPlayerSide(flight.SideId) || flight.Airlift != null || _state.Squadron(flight.SquadronId)?.AirliftOf != null)
                return null;
            // (In the nearest group, the first carrier that takes it (her type, room for it), else her first, for the reason.)
            Hull best = null;
            double nearest = AirOperations.SnapToFieldNm;
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != flight.SideId || !group.AtSea)
                    continue;
                double nm = GeoPoint.DistanceNm(group.Position, target);
                if (nm > nearest)
                    continue;
                Hull first = null, takes = null;
                foreach (Hull hull in _air.Deck.Carriers(group))
                    if (hull.Id != flight.CarrierHullId)
                    {
                        first ??= hull;
                        if (_air.Deck.BoardRefused(hull, flight.UnitIni, flight.Airframes.Count, flight) == null)
                        {
                            takes = hull;
                            break;
                        }
                    }
                if (first == null)
                    continue;
                best = takes ?? first;
                nearest = nm;
            }
            if (best == null || _air.FieldNear(flight.SideId, target) is string field && GeoPoint.DistanceNm(_state.Position(_state.Base(field)), target) < nearest)
                return null;
            return best;
        }

        // A course can disarm a flight and change its squadron immediately.
        // Preserve the displayed consequence, even when a deck is moving.
        internal string FlightDestination(Flight flight, GeoPoint target, bool append, bool replot = false)
        {
            if (flight.CarrierHullId != 0 && _air.HomeOf(flight) is Home home &&
                home.DistanceNm(target) <= AirOperations.SnapToFieldNm)
                return "home/" + flight.CarrierHullId;
            if (!replot && (!append || flight.Mission != null || flight.HoldsOverCarrier) && CourseDeck(flight, target) is Hull deck)
                return (_air.Deck.BoardRefused(deck, flight.UnitIni, flight.Airframes.Count, flight) == null
                    ? "deck/" : "unavailable/") + deck.Id;
            return _air.FieldNear(flight.SideId, target) is string field ? "field/" + field : "waypoint";
        }

        // Replot tests every waypoint against the home deck, even waypoints
        // before or after the one moved. It cannot transfer to another carrier.
        internal string ReplotDestination(Flight flight, int index, GeoPoint point)
        {
            int i = 0;
            var stops = new List<string>();
            foreach (var leg in flight.Route)
                if (leg.IsWaypoint)
                    stops.Add(FlightDestination(flight, i++ == index ? point : leg.Point, false, replot: true));
            return Multiplayer.DecisionGuard.Stamp(stops);
        }

        // Aboard this carrier, her by name (the panel's Land at..., a course onto a deck's first of those that take it): hers from now on (CarrierAir.Adopt). Null, or why not.
        public string LandAboard(Flight flight, Hull hull)
        {
            string refused = _air.Deck.BoardRefused(hull, flight.UnitIni, flight.Airframes.Count, flight);
            if (refused != null)
                return $"{flight.Name} can't land aboard: {refused}";
            _air.Deck.Adopt(flight, hull);
            _air.ReturnToBase(flight, OrderedReason);
            return null;
        }

        // (The flight panel's Land at...) A course onto this field of ours, at once. The field is named, so the rule for a point on the map
        // doesn't apply: a field within SnapToFieldNm of her still means that field for a deck's flight (SetCourse would land it aboard her), and its LandingBaseId lands it
        // there (AirOperations.Arrive). Any rebase it was on is over. Null, or why not.
        public string LandAtField(Flight flight, string fieldId)
        {
            BaseDefinition field = _state.Base(fieldId);
            if (field == null || field.kind != BaseKind.AirBase || _state.OwnerOf(fieldId) != flight.SideId)
                return $"{field?.name ?? "That field"} is not ours.";
            if (flight.CarrierHullId != 0)
                flight.LandingBaseId = fieldId;
            flight.Rebase = null;
            flight.Route.Clear();
            flight.Route.Add(new RoutePoint { Point = _state.Position(field), IsWaypoint = true });
            flight.Returning = false;
            return null;
        }

        // A group's course to something that has moved (an interception's target), aimed at it again: only its last leg
        // turned to the new point when that is in plain sight over water from the leg's start, and the course doesn't double
        // back there (a turn of ReaimTurnDeg at most: the target come back past the leg's start; 0.22:
        // each re-aim plotted the whole way again, round capes and islands it had already planned), else a new course. It
        // never ends in a port of ours near the target (enterPort false: a chase isn't a way home).
        public const double ReaimTurnDeg = 90;

        public string Reaim(TaskForce taskForce, GeoPoint target)
        {
            int n = taskForce.Route.Count;
            if (taskForce.AtSea && n > 0 && taskForce.DestinationPortId == null && _nav.IsNavigable(target))
            {
                GeoPoint from = n > 1 ? taskForce.Route[n - 2].Point : taskForce.Position;
                bool onward = n == 1 || Turn(n > 2 ? taskForce.Route[n - 3].Point : taskForce.Position, from, target) <= ReaimTurnDeg;
                if (onward && _nav.ClearWay(from, target))
                {
                    taskForce.Route[n - 1] = new RoutePoint { Point = target, IsWaypoint = true };
                    return null;
                }
            }
            return SetCourse(taskForce, target, append: false, enterPort: false);
        }

        // How far a course turns at `at`, coming from `from` and going on to `to` (degrees, 0 to 180).
        private static double Turn(GeoPoint from, GeoPoint at, GeoPoint to)
        {
            double turn = Math.Abs(GeoPoint.BearingDeg(at, to) - GeoPoint.BearingDeg(from, at)) % 360;
            return Math.Min(turn, 360 - turn);
        }

        // Why a flight takes no course of the player's, a right-click (Missions.Course) or a waypoint dragged (MoveWaypoint): an airlift flies its load;
        // ((Rework G10) a sortie of a squadron on a front has RTB and Recall only: FrontSupports.CourseRefused). Null: it can.
        public string CourseRefused(Mover mover)
        {
            if (!(mover is Flight flight))
                return null;
            if (flight.Airlift != null || _state.Squadron(flight.SquadronId)?.AirliftOf != null)
                return $"{flight.Name} is an airlift: it flies its load (it can only be sent home).";
            return FrontSupports.CourseRefused(flight);
        }

        // One of the waypoints the player placed (the route point itself, or its number among them, not counting the
        // turn points of a sea route) dragged to `to`: the course is plotted again through them all, that one moved.
        // Refused, the course left as it was, when it can't be (no water there, no sea route, a waypoint already
        // reached). A flight returning to base takes the new course instead (the player's order, as a right-click).
        public string MoveWaypoint(Mover mover, RoutePoint waypoint, GeoPoint to)
        {
            if (CourseRefused(mover) is string held)
                return held;
            int index = mover.Route.Where(p => p.IsWaypoint).ToList().IndexOf(waypoint);
            return index < 0 ? $"{mover.Name} has already reached that waypoint." : MoveWaypoint(mover, index, to);
        }

        public string MoveWaypoint(Mover mover, int waypoint, GeoPoint to)
        {
            if (CourseRefused(mover) is string held)
                return held;
            List<GeoPoint> points = mover.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToList();
            if (waypoint < 0 || waypoint >= points.Count)
                return $"{mover.Name}: no such waypoint.";
            points[waypoint] = to;
            return Replot(mover, points);
        }

        // (0.25, audit F22) A waypoint more at the end of a group's course (Shift + right-click, Missions.Course): a course
        // that ended in a port (its last waypoint near one, DestinationPortId) is plotted again through all its waypoints and the new one,
        // only that one a port to enter (Replot), the port's own waypoint back where the order was given (TaskForce.DestinationPortOrderedAt:
        // at sea off the port, sailed past). Appended as it was, the group sailed into the harbour and out again. Else, as a course appended
        // (SetCourse). (Her carrier's flights, called home when that port was the end of her course, stay called home.)
        public string AddWaypoint(Mover mover, GeoPoint to)
        {
            if (!(mover is TaskForce taskForce) || taskForce.DestinationPortId == null || !taskForce.Route.Any(p => p.IsWaypoint))
                return SetCourse(mover, to, append: true);
            List<GeoPoint> points = taskForce.Route.Where(p => p.IsWaypoint).Select(p => p.Point).ToList();
            if (taskForce.DestinationPortOrderedAt is GeoPoint ordered)
                points[points.Count - 1] = ordered;
            points.Add(to);
            return Replot(mover, points);
        }

        // The course plotted again through `points` (a waypoint moved, one added); refused, the course is left as it was.
        private string Replot(Mover mover, List<GeoPoint> points)
        {
            List<RoutePoint> route = mover.Route.ToList();
            string port = (mover as TaskForce)?.DestinationPortId;
            GeoPoint? ordered = (mover as TaskForce)?.DestinationPortOrderedAt;
            bool returning = mover is Flight f && f.Returning;
            for (int i = 0; i < points.Count; i++)
            {
                // (0.25, audit F22) Only the last waypoint may be a port to enter (a waypoint on the way that lies near one of ours is
                // sailed past at sea): plotted again, any of them turned the course into a port order, a carrier's flights recalled.
                string refused = SetCourse(mover, points[i], append: i > 0, enterPort: i == points.Count - 1);
                if (refused == null)
                    continue;
                mover.Route.Clear();
                mover.Route.AddRange(route);
                if (mover is TaskForce taskForce)
                {
                    taskForce.DestinationPortId = port;
                    taskForce.DestinationPortOrderedAt = ordered;
                }
                else if (mover is Flight flight)
                    flight.Returning = returning;
                return refused;
            }
            return null;
        }

        // (Rework C3) The weather's rules (set by CampaignSim; null: none, a test's Orders alone).
        public WeatherEffects Weather;

        // Out of port, to the nearest open water (the port's egress point). (Rework C3: patrol craft don't sail from port at sea state 7+)
        // Refused while the group has patrol craft and the sea outside is at sea state 7+ (WeatherEffects.SortieRefused), for both sides: the
        // AI's tasks ask again later as for any sortie refused ("AI tasks just wait"). `force`: a group escaping a port as it falls
        // (Invasions.Escape) puts to sea whatever the weather (trapped, it would be lost with the port: the rule keeps craft in harbour, it
        // doesn't sink them there).
        // (`forBattle`: a landing at its base (Invasions.Assault) brings a group out whatever of it is in refit, to fight with its old loadout; the weather still counts.)
        public string Sortie(TaskForce taskForce, bool force = false, bool forBattle = false)
        {
            if (taskForce.AtSea)
                return null;
            // (A ship of it in refit holds it in port: Sim/Refits. First, or SortieWhenCalm would leave an order to sail waiting for the weather.)
            if (!force && !forBattle && Refits.SortieRefused(taskForce) is string refit)
                return refit;
            if (!force && Weather?.SortieRefused(taskForce) is string rough)
                return rough;
            GeoPoint port = _state.Position(_state.Base(taskForce.PortId));
            if (!(Egress(_nav, port, out double outNm) is GeoPoint egress))
                return $"{taskForce.Name}: the port has no way out to sea.";
            taskForce.Position = egress;
            taskForce.SailedAt = _state.Now;
            taskForce.SailedFrom = taskForce.PortId;
            taskForce.PortId = null;
            taskForce.DestinationPortId = null;
            taskForce.Route.Clear();
            taskForce.ShortagesReported.Clear();
            // (0.22 R4) Its replenishment ships told again at the next port they can't load in.
            foreach (Hull ship in taskForce.Ships)
                ship.CargoWaitTold = null;
            // At the pace its ships have now (repairs in port make it faster).
            taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
            // (0.22, R3: the egress is up to EgressSearchNm out, Shanghai's 28 nm, sailed for nothing.) It sails
            // the way out first: at the egress, it moves on only once that time is up (TaskForce.LeavingPortUntil, CampaignSim's
            // movement; orders are taken meanwhile). A battle meanwhile finds it at the egress, in open water.
            // ((Rework A) At its map speed, 6x its own: Movement.MapFactor.)
            double mapKnots = taskForce.SpeedKnots * Movement.MapFactor(taskForce);
            taskForce.LeavingPortUntil = mapKnots > 0 ? _state.Now.AddHours(outNm / mapKnots) : _state.Now;
            taskForce.LeavingPortAt = egress;
            return null;
        }

        // (Rework C3: an order to sail waits, with a message for the player) The player's Sortie (the base screen): sailed (null), or,
        // refused for the sea outside, kept to be carried out once it goes down (TaskForce.SailWhenCalm, WeatherEffects) and said so; any
        // other refusal as Sortie's.
        public string SortieWhenCalm(TaskForce taskForce)
        {
            string refused = Sortie(taskForce);
            if (refused == null || Refits.Busy(taskForce) || Weather?.SortieRefused(taskForce) == null)
                return refused;
            taskForce.SailWhenCalm = true;
            string waits = $"{refused} Its order to sail waits: it sails as soon as the sea goes down.";
            if (_state.IsPlayerSide(taskForce.SideId))
                _state.Tell(taskForce.SideId, waits, MessageKind.Fleet, MessageLevel.Notice, taskForce.Position, taskForce.Id);
            return waits;
        }

        // (Rework C3) The player's waiting order to sail called off (the base screen's "Cancel sortie"): it stays in port.
        public string CancelSailWhenCalm(TaskForce taskForce)
        {
            if (!taskForce.SailWhenCalm)
                return null;
            taskForce.SailWhenCalm = false;
            return $"{taskForce.Name}'s order to sail is cancelled: it stays in port.";
        }

        // A port's egress point (0.22: at the start of a port battle, the ships in port must not spawn on
        // land): before, the nearest navigable cell's water point (NavGrid.TrySnapToSea), some 3 nm of the heightmap that may be
        // land or too shallow in the game's finer terrain near a harbour, and the group's ships laid out in formation round it.
        // Now the nearest open water by sea from there (NavGrid.OpenWaterNear: the cell and its eight neighbours OpenWaterDepthM
        // deep, room for the formation round it), within EgressSearchNm of sailing; else the nearest at ShallowWaterDepthM (an
        // enclosed bay); else the water point as before. Null: the port has no water near it at all. (A battle checks every
        // ship's start again, Battles.Afloat, and the game's own terrain at its start, Game/Battle/BattleSession.CheckAfloat;
        // tools/NavCheck "Ships afloat" and NavGridTests check every port of the campaign.)
        public const double EgressSearchNm = 40;

        public static GeoPoint? Egress(NavGrid nav, GeoPoint port) => Egress(nav, port, out _);

        // (`outNm`: how much further than the water point it is, by sea: what the egress before 0.22 R3 didn't ask ships to sail.)
        public static GeoPoint? Egress(NavGrid nav, GeoPoint port, out double outNm)
        {
            outNm = 0;
            if (!nav.TrySnapToSea(port, out GeoPoint sea))
                return null;
            GeoPoint? open = nav.OpenWaterNear(sea, EgressSearchNm, out double seaNm) ?? nav.OpenWaterNear(sea, EgressSearchNm, out seaNm, NavGrid.ShallowWaterDepthM);
            outNm = open == null ? 0 : seaNm;
            return open ?? sea;
        }

        // (The reason of a flight sent home by the player, or by a mission that ended; 0.24: a relieved patrol it ends, Sim/Reliefs.)
        public const string OrderedReason = "ordered";

        public void ReturnToBase(Flight flight) => _air.ReturnToBase(flight, OrderedReason);

        // (0.22 R5) Home for a reason of the mission's (a tanker's load given: Sim/Missions).
        public void ReturnToBase(Flight flight, string reason) => _air.ReturnToBase(flight, reason);

        // (0.22 R5) The field a flight goes home to: the one it is returning to, else its squadron's (or the nearest of ours). (0.24: a
        // Home, a carrier flight's her deck at her place now; null with none.)
        public Home HomeOf(Flight flight) =>
            flight.CarrierHullId == 0 && flight.Returning && flight.LandingBaseId != null ? _air.FieldHome(flight.LandingBaseId) : _air.HomeOf(flight);

        // --- Task forces in port (the base screen) ---------------------------------------------------------

        // A new task force in port from ships of task forces in that port.
        public TaskForce FormTaskForce(IReadOnlyList<(TaskForce From, int Index)> ships, string name)
        {
            if (ships.Count == 0 || CheckInOnePort(ships.Select(s => s.From)) is string refused)
                return null;
            TaskForce first = ships[0].From;
            // (0.22: only in a port of the side's; the enemy's groups stranded in a port the player took could be re-formed.)
            if (!first.AtSea && _state.OwnerOf(first.PortId) != first.SideId)
                return null;
            var taskForce = new TaskForce
            {
                Id = _state.NextId(),
                Name = string.IsNullOrWhiteSpace(name) ? NewName(first.SideId) : name.Trim(),
                SideId = first.SideId,
                Nation = first.Nation,
                PortId = first.PortId,
                InPortSince = first.InPortSince,
                Position = first.Position,
            };
            _state.TaskForces.Add(taskForce);
            // ((Rework F1) Its command as its first ship's group's.)
            _state.Command?.Inherit(_state, first.Id, taskForce.Id);
            Transfer(ships, taskForce);
            return taskForce;
        }

        // A new task force at sea from some of a group's ships (0.21: splitting a task force at sea): `indices`
        // (not all of them) leave `taskForce` where it is, under its rules, stopped with no orders (the player gives them
        // its course next), named `name` or "Task Force n". Null, with the refusal, when it can't.
        public (TaskForce TaskForce, string Refused) SplitAtSea(TaskForce taskForce, IReadOnlyList<int> indices, string name)
        {
            if (taskForce == null || !_state.TaskForces.Contains(taskForce) || !taskForce.AtSea)
                return (null, "Only a group at sea can be split here (in port, use the base screen).");
            if (taskForce.Convoy != null)
                return (null, "A convoy's ships stay with it.");
            List<int> picked = indices.Distinct().Where(i => i >= 0 && i < taskForce.Ships.Count).ToList();
            if (picked.Count == 0)
                return (null, "Pick the ships of the new task force.");
            if (picked.Count == taskForce.Ships.Count)
                return (null, $"Keep at least one ship in {taskForce.Name}.");
            var split = new TaskForce
            {
                Id = _state.NextId(),
                Name = string.IsNullOrWhiteSpace(name) ? NewName(taskForce.SideId) : name.Trim(),
                SideId = taskForce.SideId,
                Nation = taskForce.Nation,
                Position = taskForce.Position,
                SailedAt = taskForce.SailedAt,
                LeavingPortUntil = taskForce.LeavingPortUntil,
                LeavingPortAt = taskForce.LeavingPortAt,
                SailedFrom = taskForce.SailedFrom,
                FuelWarned = taskForce.FuelWarned,
                Rules = taskForce.Rules,
                // ((Rework O2) Its EMCON as its parent's.)
                Emcon = taskForce.Emcon,
                // ((1.0.4 contact rings) Its contact ring as its parent's (null: its own navy's).)
                Ring = taskForce.Ring,
            };
            _state.TaskForces.Add(split);
            // ((Rework F1) Its command as its parent's: the same place in the tree, automation and steering.)
            _state.Command?.Inherit(_state, taskForce.Id, split.Id);
            // Its ships were in its parent's disengagements (a battle just fought, a contact avoided), so is the new group
            // (0.22: the same enemy was met again at once, a new group being a new contact).
            foreach (Disengagement held in _state.Disengaged.Where(d => d.A == taskForce.Id || d.B == taskForce.Id).ToList())
                _state.Disengaged.Add(new Disengagement
                {
                    A = held.A == taskForce.Id ? split.Id : held.A,
                    B = held.B == taskForce.Id ? split.Id : held.B,
                    Until = held.Until,
                    Quiet = held.Quiet,
                    CloseNm = held.CloseNm,
                    // (0.23) After a battle: nearer the enemy than its parent was then, by more than Battles.CloseInNm, ends it.
                    ApartNm = held.ApartNm,
                    // (A firm quiet stays firm for it; an order of the player's to it is its own, Battles.Reordered.)
                    Firm = held.Firm,
                    // (Not withdrawing: the new group starts with no course.)
                });
            Transfer(picked.Select(i => (taskForce, i)).ToList(), split);
            _state.Tell(split.SideId, $"{split.Name} formed at sea from {taskForce.Name} ({split.Ships.Count} ship{(split.Ships.Count == 1 ? "" : "s")}).",
                        MessageKind.Fleet, MessageLevel.Routine, split.Position, split.Id);
            return (split, null);
        }

        // Two of our groups together (in a port, or met at sea) sorted at once (0.21, the sorting panel's Confirm): `left` gets
        // exactly `leftShips`, `right` exactly `rightShips`, in that order, between them every ship of both and no other. A
        // group left with none is gone (merged into the other), the one kept keeping its name and orders; stations of ships
        // that changed group dropped (placed by default), speeds and flags set again. Null when done, else why not (then
        // nothing changed).
        public string Sort(TaskForce left, TaskForce right, IReadOnlyList<Hull> leftShips, IReadOnlyList<Hull> rightShips)
        {
            if (left == null || right == null || left == right || !_state.TaskForces.Contains(left) || !_state.TaskForces.Contains(right))
                return "One of the groups is gone.";
            if (CheckInOnePort(new[] { left, right }) is string refused)
                return refused;
            var all = new HashSet<Hull>(left.Ships.Concat(right.Ships));
            if (leftShips.Count + rightShips.Count != all.Count || !leftShips.Concat(rightShips).All(all.Contains) || leftShips.Concat(rightShips).Distinct().Count() != all.Count)
                return "The ships given are not those of the two groups.";
            foreach (var (group, ships) in new[] { (left, leftShips), (right, rightShips) })
            {
                foreach (int id in group.Stations.Keys.Where(id => !ships.Any(s => s.Id == id)).ToList())
                    group.Stations.Remove(id);
                group.Ships.Clear();
                group.Ships.AddRange(ships);
            }
            foreach (TaskForce taskForce in new[] { left, right })
            {
                if (taskForce.Ships.Count == 0)
                {
                    _state.TaskForces.Remove(taskForce);
                    Regrouped(taskForce, taskForce == left ? right : left);
                }
                else
                {
                    taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
                    taskForce.Nation = Flags.OfTaskForce(_state, _catalog, taskForce, taskForce.Nation);
                }
            }
            return null;
        }

        // Ships of task forces in a port, or of two at sea met to merge (0.20: within Missions.MeetNm), into another task
        // force there.
        public string MoveShips(IReadOnlyList<(TaskForce From, int Index)> ships, TaskForce to)
        {
            if (ships.Count == 0)
                return null;
            if (CheckInOnePort(ships.Select(s => s.From).Append(to)) is string refused)
                return refused;
            Transfer(ships.Where(s => s.From != to).ToList(), to);
            return null;
        }

        public string Rename(TaskForce taskForce, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "A task force needs a name.";
            taskForce.Name = name.Trim();
            return null;
        }

        // ((1.0.1 rq-speed) Its telegraph step on the map (DETAILS › Overview): at sea at once, in port for its next sortie;
        // a group the player doesn't run (Logistics.PlayerSetsSpeed) keeps Standard. Null when set, else why not.
        public string SetSpeedStep(TaskForce taskForce, SpeedStep step)
        {
            if (!Logistics.PlayerSetsSpeed(_state, taskForce))
                return "Only a group under your direct control takes a speed order.";
            if (Lessons.RefusedUnit(_state, taskForce) is string locked)
                return locked;
            taskForce.Telegraph = step;
            taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
            return null;
        }

        // --- Formation (any time: it is used in the next battle) --------------------------------------------
        // (0.25, audit F01) The player's groups' only: an enemy convoy's escort stations and leader could be changed from its task
        // force panel (the AI's formations are its own: SupplyFleet, StateFactory).

        // An escort's station on the leader (within Formations.MaxNm).
        public void SetStation(TaskForce taskForce, Hull ship, Station station)
        {
            int index = taskForce.Ships.IndexOf(ship);
            if (index > 0 && _state.IsPlayerSide(taskForce.SideId))
                taskForce.Stations[ship.Id] = Formations.Clamp(station);
        }

        // Back to the default screen.
        public void ResetFormation(TaskForce taskForce)
        {
            if (_state.IsPlayerSide(taskForce.SideId))
                taskForce.Stations.Clear();
        }

        // A ship takes the lead (first in the task force); the others keep where they are in the formation,
        // their stations now counted from it.
        public void SetLeader(TaskForce taskForce, Hull ship)
        {
            int index = taskForce.Ships.IndexOf(ship);
            if (index <= 0 || !_state.IsPlayerSide(taskForce.SideId))
                return;
            var places = Enumerable.Range(0, taskForce.Ships.Count).ToDictionary(i => taskForce.Ships[i], i => Formations.StationOf(taskForce, i));
            Station lead = places[ship];
            taskForce.Ships.RemoveAt(index);
            taskForce.Ships.Insert(0, ship);
            taskForce.Stations.Clear();
            foreach (Hull other in taskForce.Ships.Skip(1))
                taskForce.Stations[other.Id] = new Station { Right = places[other].Right - lead.Right, Ahead = places[other].Ahead - lead.Ahead };
        }

        // Together: all in one port, or all at sea within MergeSlackNm of each other (0.20: met to merge; no convoy at sea);
        // one side's.
        private string CheckInOnePort(IEnumerable<TaskForce> taskForces)
        {
            List<TaskForce> all = taskForces.Distinct().ToList();
            if (all.Select(t => t.SideId).Distinct().Count() > 1)
                return "Ships can only change task force between groups of ours.";
            if (all.All(t => t.AtSea))
            {
                if (all.Any(t => t.Convoy != null))
                    return "A convoy's ships stay with it.";
                if (all.Any(a => all.Any(b => GeoPoint.DistanceNm(a.Position, b.Position) > MergeSlackNm)))
                    return "Ships can only change task force at sea between groups together (within a few miles).";
                return null;
            }
            if (all.Any(t => t.AtSea) || all.Select(t => t.PortId).Distinct().Count() > 1)
                return "Ships can only change task force in the same port, or at sea between groups together.";
            return null;
        }

        // Two groups met to merge at sea (MergeSlackNm: Missions.MeetNm, and what they drift apart while the player
        // sorts): why they can't (any more), else null.
        public string MergeRefused(PendingMerge merge)
        {
            TaskForce from = _state.Mover(merge.FromId) as TaskForce, into = _state.Mover(merge.IntoId) as TaskForce;
            if (from == null || into == null || !_state.TaskForces.Contains(from) || !_state.TaskForces.Contains(into) || from == into)
                return "One of the groups is gone.";
            return CheckInOnePort(new[] { from, into });
        }

        // The player done sorting two groups met at sea (whatever ships moved): the clock runs again.
        public void EndMerge() => _state.PendingMerge = null;

        // All of `from`'s ships into `into` at sea (merge all): `from` is gone, `into` keeps its name and orders. The
        // pending merge, if it is theirs, is done.
        public string MergeAll(TaskForce from, TaskForce into)
        {
            if (from == into)
                return "A group can't merge with itself.";
            if (CheckInOnePort(new[] { from, into }) is string refused)
                return refused;
            Transfer(Enumerable.Range(0, from.Ships.Count).Select(i => (from, i)).ToList(), into);
            if (_state.PendingMerge != null && (_state.PendingMerge.FromId == from.Id || _state.PendingMerge.IntoId == from.Id))
                _state.PendingMerge = null;
            _state.Tell(into.SideId, $"{from.Name} merged into {into.Name}.", MessageKind.Fleet, MessageLevel.Routine, into.Position, into.Id);
            return null;
        }

        // Moves the ships (in the order given; removed highest index first, so the others keep theirs), drops
        // task forces left empty and sets the speeds (the slowest ship's) and flags (Flags.OfTaskForce) again.
        private void Transfer(IReadOnlyList<(TaskForce From, int Index)> ships, TaskForce to)
        {
            List<Hull> moved = ships.Select(s => s.From.Ships[s.Index]).ToList();
            // (Their stations in the old formation go with them: the new one places them by default.)
            foreach (var (from, index) in ships)
                from.Stations.Remove(from.Ships[index].Id);
            foreach (var (from, index) in ships.OrderBy(s => s.From.Id).ThenByDescending(s => s.Index))
                from.Ships.RemoveAt(index);
            to.Ships.AddRange(moved);
            foreach (TaskForce taskForce in ships.Select(s => s.From).Append(to).Distinct().ToList())
            {
                if (taskForce.Ships.Count == 0)
                {
                    _state.TaskForces.Remove(taskForce);
                    Regrouped(taskForce, to);
                }
                else
                {
                    taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, _catalog);
                    taskForce.Nation = Flags.OfTaskForce(_state, _catalog, taskForce, taskForce.Nation);
                }
            }
        }

        // A group emptied into another (merged, not sunk): what was aimed at it follows its ships there. (0.25, audit F23) The
        // Admiralty's orders about it; (0.25, audit F21) our units' missions and relieved patrols on it (Missions.Regrouped).
        // (0.25, audit F21) Its disengagements too (a contact avoided, a battle just fought: its ships are the same, the
        // enemy it broke away from no new contact; its withdrawal is over, `into` keeps its own course), and a merge waiting to be sorted
        // that named it (the two met, both now in `into`: done).
        private void Regrouped(TaskForce gone, TaskForce into)
        {
            Admiralty.Regrouped(_state, gone.Id, into.Id);
            Missions.Regrouped(_state, gone, into);
            // ((1.0.3, C4) A supply harbour its ships were setting up: broken off, refunded, "merged into ...".)
            Invasions.Regrouped(_state, gone, into);
            foreach (Disengagement held in _state.Disengaged.Where(d => d.A == gone.Id || d.B == gone.Id || d.WithdrawingId == gone.Id))
            {
                if (held.A == gone.Id)
                    held.A = into.Id;
                if (held.B == gone.Id)
                    held.B = into.Id;
                if (held.WithdrawingId == gone.Id)
                    held.WithdrawingId = 0;
            }
            if (_state.PendingMerge is PendingMerge merge && (merge.FromId == gone.Id || merge.IntoId == gone.Id))
            {
                if (merge.FromId == gone.Id)
                    merge.FromId = into.Id;
                if (merge.IntoId == gone.Id)
                    merge.IntoId = into.Id;
                if (merge.FromId == merge.IntoId)
                    _state.PendingMerge = null;
            }
        }

        private string NewName(string sideId)
        {
            for (int n = 1; ; n++)
            {
                string name = $"Task Force {n}";
                if (!_state.TaskForces.Any(t => t.SideId == sideId && t.Name == name))
                    return name;
            }
        }

        private string FriendlyPortNear(string sideId, GeoPoint target) =>
            _state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == sideId)
                .Select(b => (b.id, Distance: GeoPoint.DistanceNm(target, _state.Position(b))))
                .Where(x => x.Distance <= PortSnapNm)
                .OrderBy(x => x.Distance)
                .Select(x => x.id)
                .FirstOrDefault();
    }
}
