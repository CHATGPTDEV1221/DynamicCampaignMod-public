using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F0: a more polished, easier mission panel) The MISSION panel's PREVIEW of a mission chosen
    // but not yet ordered (UI/Mission/MissionPanelViewModel): where it goes (WhereText: "40 nm NE of Tsushima"), how long the way there
    // takes at the unit's map speed (TransitHours: a task force's ShipMapFactor on top of its knots, Movement.MapKnots), how long it can
    // stay there on its fuel (StationHours: a group down to AiTask.PortFuel, the level the AI sends its own home at; a flight down to the
    // way home and its reserve, as AirOperations' bingo), and the enemy the player's side knows of in the box (ThreatsIn: the side's own
    // contacts only, as last seen: the fog's rule, nothing the side hasn't seen). Pure: nothing here gives an order or changes the state.
    internal static class MissionPreview
    {
        // Round a target (a convoy, a group, a base, a lane's stretch, a tanker): what is this near it counts as a threat there.
        public const double ThreatNm = 50;
        // A place farther than this from every base is told by its latitude and longitude instead.
        public const double NamedWithinNm = 300;
        // Within this of a base: "at Sasebo".
        public const double AtNm = 5;

        private static readonly string[] Points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        // "N", "NE" ... for a bearing.
        public static string CompassPoint(double bearingDeg) => Points[(int)Math.Round(((bearingDeg % 360) + 360) % 360 / 45) % 8];

        // Where `at` is, by the nearest of `places` (a base's name and place): "at Sasebo" within AtNm, "40 nm NE of Tsushima" within
        // NamedWithinNm, else "38.5°N 131.0°E".
        public static string WhereText(GeoPoint at, IEnumerable<(string Name, GeoPoint At)> places)
        {
            (string Name, GeoPoint At)? nearest = null;
            double best = double.MaxValue;
            foreach (var place in places)
            {
                double nm = GeoPoint.DistanceNm(place.At, at);
                if (nm < best)
                {
                    best = nm;
                    nearest = place;
                }
            }
            if (nearest is (string name, GeoPoint from) && best <= NamedWithinNm)
                return best <= AtNm ? $"at {name}" : $"{best:0} nm {CompassPoint(GeoPoint.BearingDeg(from, at))} of {name}";
            double lon = GeoPoint.Lon180(at.Lon);
            return $"{Math.Abs(at.Lat):0.0}°{(at.Lat >= 0 ? "N" : "S")} {Math.Abs(lon):0.0}°{(lon >= 0 ? "E" : "W")}";
        }

        // The square box a patrol, hunt or search sails round (half side `areaNm` each side of `centre`), its corners as WaypointLayer draws
        // them and Missions plots them (N, E, S, W at the half diagonal).
        public static List<GeoPoint> BoxCorners(GeoPoint centre, double areaNm) =>
            new[] { 0.0, 90, 180, 270 }.Select(b => GeoPoint.Offset(centre, b, areaNm * Math.Sqrt(2))).ToList();

        // The area of a mission: its drawn corners, or its box.
        public static List<GeoPoint> AreaOf(GroupMission mission) =>
            DrawnAreas.Is(mission) ? DrawnAreas.Continuous(mission.Area) : BoxCorners(mission.Point, Missions.AreaOf(mission));

        public static bool Inside(IReadOnlyList<GeoPoint> area, GeoPoint at) => DrawnAreas.OutsideNm(area, at) <= 0;

        // The speed it covers the map at (nm of map an hour): its map speed (Movement.MapKnots); stopped, a group's own top speed (as
        // Logistics.SpeedOf: its slowest ship) on the map's factor, a flight's cruise.
        public static double MapKnots(IUnitCatalog catalog, Mover mover)
        {
            double knots = Movement.MapKnots(mover);
            if (knots > 0.5)
                return knots;
            return mover switch
            {
                TaskForce taskForce => Logistics.SpeedOf(taskForce, catalog) * Movement.MapFactor(taskForce),
                Flight flight => catalog.Aircraft(flight.UnitIni)?.CruiseKnots ?? 0,
                _ => 0,
            };
        }

        // Hours to sail or fly to `to` (straight, as the crow flies: the panel says "about"); null when it can't move.
        public static double? TransitHours(IUnitCatalog catalog, Mover mover, GeoPoint to)
        {
            double knots = MapKnots(catalog, mover);
            return knots <= 0.5 ? (double?)null : GeoPoint.DistanceNm(mover.Position, to) / knots;
        }

        // Hours a group can keep the sea there after `transitNm` of sailing: its lowest ship's fuel down to AiTask.PortFuel, burnt by the
        // map mile (Logistics.Burn) at its map speed. Null: all its ships nuclear (or of no endurance known), so fuel doesn't limit it.
        // 0: it arrives below that level.
        public static double? StationHours(IUnitCatalog catalog, TaskForce taskForce, double transitNm)
        {
            double knots = MapKnots(catalog, taskForce);
            double? usable = null;
            foreach (Hull ship in taskForce.Ships)
            {
                ShipSpec spec = catalog.Ship(ship.UnitIni);
                if (spec == null || spec.Nuclear || spec.EnduranceNm <= 0)
                    continue;
                // ((1.0.1 rq-speed) Fewer miles at Full: Logistics.BurnFactor.)
                double nm = (ship.Fuel - AiTask.PortFuel) * spec.EnduranceNm / Logistics.BurnFactor(taskForce);
                usable = usable == null ? nm : Math.Min(usable.Value, nm);
            }
            if (usable == null)
                return null;
            return knots <= 0.5 ? 0 : Math.Max(0, usable.Value - transitNm) / knots;
        }

        // Hours a flight can hold there after `transitNm` of flying, keeping the way home (`homeNm`, from there) and its reserve
        // (AirOperations.ReserveNm), loitering at its type's loiter burn. 0: it can't get there and back.
        public static double StationHours(AircraftSpec spec, Flight flight, double transitNm, double homeNm)
        {
            double left = flight.FuelNm - transitNm - homeNm - AirOperations.ReserveNm(flight);
            double burn = spec?.LoiterBurnNmPerHour ?? 0;
            return left <= 0 || burn <= 0 ? 0 : left / burn;
        }

        // Fog-off maps draw all enemy movers, but a host with sensors
        // disabled has no contact table. Build only the view used by the
        // order preview. Never write synthetic sightings into the campaign.
        public static SideIntel ThreatPicture(CampaignState state, IUnitCatalog catalog, string side)
        {
            if (state.Definition.fogOfWar || !state.IsPlayerSide(side)) return state.IntelOf(side);
            var picture = new SideIntel { SideId = side };
            foreach (var enemy in state.Movers)
            {
                if (state.IsPlayerSide(enemy.SideId)) continue;
                var kind = enemy is Flight ? ContactKind.Air :
                    ((TaskForce)enemy).Ships.All(h => catalog.IsSubmarine(h.UnitIni)) ? ContactKind.Submarine : ContactKind.Surface;
                picture.Contacts[enemy.Id] = new Contact
                {
                    MoverId = enemy.Id, LastSeen = state.Now, Kind = kind, Position = enemy.Position
                };
            }
            return picture;
        }

        // The side's contacts (SideIntel: only what it has seen, where it last saw it) inside `area`. ((Rework O3) As the map
        // shows them (Intel/ContactMarkers.Holds): none held as a datum now, and, `now` given, no air contact past its hour (Lapsed).)
        public static List<Contact> ThreatsIn(SideIntel intel, IReadOnlyList<GeoPoint> area, DateTime? now = null) =>
            intel == null ? new List<Contact>() : intel.Contacts.Values.Where(c => Intel.ContactMarkers.Holds(intel, c, now) && Inside(area, c.Position)).ToList();

        // The side's contacts within `radiusNm` of `at` (round a target or an orbit's point). ((Rework O3) As ThreatsIn: ContactMarkers.Holds.)
        public static List<Contact> ThreatsNear(SideIntel intel, GeoPoint at, double radiusNm = ThreatNm, DateTime? now = null) =>
            intel == null ? new List<Contact>()
                : intel.Contacts.Values.Where(c => Intel.ContactMarkers.Holds(intel, c, now) && GeoPoint.DistanceNm(c.Position, at) <= radiusNm).ToList();

        // (F0) A hunt's: the side's contacts within its reach (Missions.ReachOf round a box's centre, as the reach ring
        // drawn; a drawn area's edge plus DrawnAreas.MarginNm), the box's own among them. ((Rework O3) As ThreatsIn: ContactMarkers.Holds.)
        public static List<Contact> ThreatsInReach(SideIntel intel, GroupMission hunt, DateTime? now = null)
        {
            if (intel == null)
                return new List<Contact>();
            if (!DrawnAreas.Is(hunt))
                return ThreatsNear(intel, hunt.Point, Missions.ReachOf(hunt), now);
            List<GeoPoint> area = DrawnAreas.Continuous(hunt.Area);
            double margin = DrawnAreas.MarginNm(area);
            return intel.Contacts.Values.Where(c => Intel.ContactMarkers.Holds(intel, c, now) && DrawnAreas.OutsideNm(area, c.Position) <= margin).ToList();
        }

        // "2 surface groups, 1 submarine, 3 air contacts", or "none known".
        public static string DescribeThreats(IReadOnlyCollection<Contact> contacts)
        {
            if (contacts.Count == 0)
                return "none known";
            string Count(ContactKind kind, string one, string many)
            {
                int n = contacts.Count(c => c.Kind == kind);
                return n == 0 ? null : $"{n} {(n == 1 ? one : many)}";
            }
            return string.Join(", ", new[]
            {
                Count(ContactKind.Surface, "surface group", "surface groups"), Count(ContactKind.Submarine, "submarine", "submarines"),
                Count(ContactKind.Air, "air contact", "air contacts"),
            }.Where(s => s != null));
        }

        // "3 h", "1 d 4 h", "40 min" (rounded: a preview, not a timetable).
        public static string Hours(double hours)
        {
            // (Rounded first: 0.99 h is "1 h", not "60 min"; 23.6 h is "1 d", not "24 h".)
            double minutes = Math.Max(5, Math.Round(hours * 60 / 5) * 5);
            if (minutes < 60)
                return $"{minutes:0} min";
            int whole = (int)Math.Round(hours);
            if (whole < 24)
                return $"{Math.Max(1, whole)} h";
            return whole % 24 == 0 ? $"{whole / 24} d" : $"{whole / 24} d {whole % 24} h";
        }

        // A group's fuel (its lowest ship's, as Logistics.FuelLevel) and weapons (the mean share left of its armed ships, as
        // AiTask.NeedsPort reads it; null: none armed), 0 to 1.
        public static double FuelShare(TaskForce taskForce) => Logistics.FuelLevel(taskForce);

        public static double? WeaponsShare(IUnitCatalog catalog, TaskForce taskForce)
        {
            List<double> armed = taskForce.Ships.Select(s => (Ship: s, Spec: catalog.Ship(s.UnitIni)))
                .Where(x => x.Spec != null && !x.Spec.Unarmed).Select(x => AutoResolve.ArmedShare(catalog, x.Spec, x.Ship)).ToList();
            return armed.Count == 0 ? (double?)null : armed.Average();
        }

        // A flight's fuel (of its full tanks) and weapons (what it carries of its loadout's, for the aircraft still up; null: a loadout
        // with none).
        public static double FuelShare(Flight flight) => flight.MaxFuelNm <= 0 ? 0 : Math.Max(0, Math.Min(1, flight.FuelNm / flight.MaxFuelNm));

        public static double? WeaponsShare(IUnitCatalog catalog, Flight flight)
        {
            AircraftSpec spec = catalog.Aircraft(flight.UnitIni);
            LoadoutSpec loadout = spec?.Loadouts.FirstOrDefault(l => l.Name == flight.LoadoutName);
            int full = (loadout?.Weapons.Values.Sum() ?? 0) * flight.Airframes.Count;
            return full <= 0 ? (double?)null : Math.Min(1, (double)flight.Weapons.Values.Sum() / full);
        }
    }
}
