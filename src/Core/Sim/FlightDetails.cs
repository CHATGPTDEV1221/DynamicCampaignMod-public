using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (The alpha's U1, B9) What the panel of one of
    // our flights in the air shows and orders (UI/Details/FlightDetailsViewModel only binds it): its status lines, its weapons against what it took off
    // with, its fuel and bingo, and Land at....
    // - Bingo is worked out as the simulation will have it (AirOperations.IsBingo, not run for a flight going home, on a rebase or flying to a tanker at
    //   bingo; passed outright by a course that ends on its field within its fuel): along its course on the fuel it has, the way home looked at from each
    //   point of it, then past the end of the course: a round flown on a station (Cap, Search, Cover, a tanker's) at its flight burn, as Missions replots
    //   those legs; holding where a course ran out at its loiter burn (only an empty route burns loiter: AirOperations.UpdateFlight). A strike goes home at the
    //   end of its course (BaseStrikes), so one not at bingo by then has no figure: "Fuel enough for the strike and home". To a carrier the way home is to
    //   where it meets her then (CarrierAir.Intercept with the hours until it leaves): she sails on.
    // - Land at: direct, on the fuel it has, its reserve kept (the bingo test itself: way + AirOperations.ReserveNm <= fuel), so the order always sticks;
    //   not Rebases.Choices, which plans a full tank's leg from a field. Fields of ours, and our carriers at sea, nearest first, those in reach on top, the
    //   others greyed with the reason. Its own carrier is RTB's. Stocks and the danger on the way are looked at on opening and every SlowMinutes: they cost
    //   a search each, the miles and times are cheap.
    // One instance per open panel: it remembers those slow facts for its flight.
    internal sealed class FlightDetails
    {
        // The way home sampled this often along a leg, the bingo found between two samples (never more than MostPieces a leg).
        private const double SampleNm = 30, StationStepHours = 0.25;
        private const int MostPieces = 40, MostStationSteps = 60, BisectRounds = 7;
        public const int BingoRoundMinutes = 5, SlowMinutes = 15;
        public const string BeyondFuel = "beyond its fuel", ClosedWay = "closed by the weather", DeckClosedWay = "deck closed by the weather", Direct = "direct";

        // The amber line of one outside his command (Career).
        public const string OutsideLine = "Outside your command: you can look, not order";

        public enum FuelState { Bingo, BingoNow, Returning, Rebasing, EnoughToLand, StrikeAndHome, ToTanker, NoHome }

        // The fuel bar and its words. Tick: the bar's share at the white tick (way home plus reserve), negative for none.
        public sealed class FuelReading
        {
            public FuelState State;
            public double Share, Tick = -1;
            public string Left, Lead = "", Rest = "", Under = "", Tip = "";
            // Hours to bingo (0: now), Bingo and BingoNow only.
            public double Hours;
        }

        public sealed class Line
        {
            public string Key, Label, Value, Tip;
        }

        public sealed class WeaponLeft
        {
            public string Key, Name, Count;
            public bool Spent;
        }

        public sealed class Reading
        {
            public string Count, Header;
            // The amber line, null in his command.
            public string Outside;
            public readonly List<Line> Lines = new List<Line>();
            public readonly List<WeaponLeft> Weapons = new List<WeaponLeft>();
            // "of what it took off with", or empty; the one line in the list's place, or null.
            public string WeaponsNote = "", WeaponsLine;
            public FuelReading Fuel;
        }

        // A row of Land at. Key: the field's id, Rebases.CarrierKey for a carrier.
        public sealed class LandChoice
        {
            public string Key, Name, Way, Arrives, There, Tip, Reason, Danger;
            // A field's: "room 12" or "full" before the stocks, and what picking it would mean when the flight won't fit (FieldLimits).
            public string RoomText = "", Over;
            public BaseDefinition Field;
            public Hull Carrier;
            public double Nm, Hours;
            public int Room;
            public bool Warned, ThereShort, RoomShort;
            public bool Reaches => Reason == null;
        }

        private readonly CampaignSim _sim;
        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly AirOperations _air;

        // What is looked at only every SlowMinutes (per flight: one instance is one panel's).
        private readonly Dictionary<string, string> _stocks = new Dictionary<string, string>();
        private readonly Dictionary<string, string> _dangers = new Dictionary<string, string>();
        private readonly Dictionary<string, bool> _fieldsClosed = new Dictionary<string, bool>();
        private readonly Dictionary<int, bool> _decksClosed = new Dictionary<int, bool>();
        private DateTime _slowUntil;
        private Flight _slowFor;
        private SideView _view;

        public FlightDetails(CampaignSim sim)
        {
            _sim = sim;
            _state = sim.State;
            _catalog = sim.Catalog;
            _air = sim.Air;
        }

        // --- What it shows --------------------------------------------------------------------------------------------------------------

        // (`inCommand` false, one outside his command in Career: whose it is first on its line, the amber line said.)
        public Reading Read(Flight flight, bool inCommand = true)
        {
            AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
            Home bound = _air.DestinationOf(flight);
            var reading = new Reading { Count = $"{flight.Airframes.Count} × {spec.DisplayName}", Fuel = Fuel(flight) };
            string doing = Doing(flight, bound);
            reading.Header = HeaderOf(flight, doing);
            if (!inCommand)
            {
                reading.Outside = OutsideLine;
                if (Career.FliesFor(_state, flight) is string whose)
                    reading.Header = $"Flies for {whose} · {reading.Header}";
            }
            string mission = flight.Mission != null ? MissionNames.Of(_sim, flight) : null;
            Add(reading, "status", "Status", doing);
            Add(reading, "mission", "Mission", mission ?? "None");
            Add(reading, "loadout", "Loadout", flight.LoadoutName);
            Add(reading, "from", "From", FromName(flight));
            Add(reading, "speed", "Speed", SpeedText(flight, spec));
            EtaLine(reading, flight, bound);
            HomeLine(reading, flight);
            WeaponsOf(reading, flight);
            return reading;
        }

        private static void Add(Reading reading, string key, string label, string value, string tip = null)
        {
            if (!string.IsNullOrEmpty(value))
                reading.Lines.Add(new Line { Key = key, Label = label, Value = value, Tip = tip });
        }

        private static bool IsStrike(MissionKind? kind) => kind == MissionKind.StrikeBase || kind == MissionKind.StrikeRail || kind == MissionKind.StrikeSite || kind == MissionKind.FrontSupport;

        // The missions that keep flying legs round a station (Missions.CarryFlight replots them at flight burn).
        private static bool IsStation(MissionKind? kind) => kind == MissionKind.Cap || kind == MissionKind.Search || kind == MissionKind.Cover || kind == MissionKind.TankerStation;

        // Round its mission's place: its legs, the round flown.
        private static bool AtStation(Flight flight, GroupMission m) =>
            GeoPoint.DistanceNm(flight.Position, m.Point) <= Missions.AreaOf(m) * 1.5 + AirOperations.LandingNm;

        private string TankerName(int id) => (_state.Mover(id) as Flight)?.Name ?? "a tanker";

        private string Doing(Flight flight, Home bound)
        {
            if (flight.Returning)
                return $"Returning to {bound?.Name ?? "base"}" + (string.IsNullOrEmpty(flight.ReturnReason) ? "" : $" ({flight.ReturnReason})");
            if (flight.Rebase != null)
                return flight.Rebase.AtStopId != null ? $"Refuelling at {_state.Base(flight.Rebase.AtStopId)?.name}, rebasing to {_sim.Rebases.ToName(flight.Rebase)}, unarmed"
                    : $"Rebasing to {_sim.Rebases.ToName(flight.Rebase)}, unarmed";
            // ((1.0.5, B5) His side's commanders' ferry of a squadron to another field (AI/AlliedAirBasing): said as a rebase is, armed as it flies.)
            if (_state.IsPlayerSide(flight.SideId) && _state.Command?.Memory?.Tasks.OfType<AI.AirMissionTask>().FirstOrDefault(t => t.MoverId == flight.Id) is { Mission: AI.AirMission.Ferry }
                && !flight.Returning && _air.RouteEndField(flight) is string ferryTo)
                return $"Rebasing to {_state.Base(ferryTo)?.name}";
            if (flight.BingoTankerId != 0)
                return $"At bingo, flying to {TankerName(flight.BingoTankerId)} to tank";
            if (flight.MeetingTankerId != 0)
                return $"Turning to meet {TankerName(flight.MeetingTankerId)}";
            if (flight.HoldsOverCarrier && flight.Mission == null)
                return $"Holding off {_air.HomeOf(flight)?.Name ?? "her carrier"}, following her, for orders";
            // ((Rework G10) Its 20 minutes over the front, as the bottom bar says.)
            if (flight.Mission?.Kind == MissionKind.FrontSupport && flight.Mission.HoldSince != null)
                return "Over the front";
            if (flight.Mission != null)
                return IsStrike(flight.Mission.Kind) ? "En route to its target"
                    : IsStation(flight.Mission.Kind) ? (AtStation(flight, flight.Mission) ? "On station" : "En route to its station") : "En route";
            if (flight.Route.Count == 0)
                return "Holding, for orders";
            return bound?.BaseId != null && _air.RouteEndField(flight) == bound.BaseId ? $"En route to {bound.Name}" : "En route";
        }

        // The header's one line: what it is on, and where (no place on a way home or a rebase, which name theirs).
        private string HeaderOf(Flight flight, string doing)
        {
            if (flight.Returning || flight.Rebase != null)
                return doing;
            if (flight.Mission != null)
                return $"{StrikeOn(MissionNames.Of(_sim, flight))} · {Place(flight.Position)}";
            return flight.Route.Count > 0 && _air.RouteEndField(flight) != null ? doing : $"{doing} · {Place(flight.Position)}";
        }

        // "Strike Sasebo" as the header says it: "Strike on Sasebo".
        private static string StrikeOn(string mission) =>
            mission != null && mission.StartsWith("Strike ", StringComparison.Ordinal) && !mission.StartsWith("Strike the ", StringComparison.Ordinal) ? "Strike on " + mission.Substring(7) : mission;

        // Its sea sector, else as the battles' messages say where (as the bottom bar's line).
        private string Place(GeoPoint at)
        {
            string sector = _state.Sectors?.SectorAt(at);
            return sector != null && _state.Definition.sectors.FirstOrDefault(s => s.id == sector)?.name is string name ? name : CampaignLogs.Place(_state, at);
        }

        private string FromName(Flight flight)
        {
            int hull = flight.CarrierHullId != 0 ? flight.CarrierHullId : flight.DetachedFromHullId != 0 ? flight.DetachedFromHullId : flight.LeftHullId;
            if (hull != 0)
                return _sim.Deck.HullOf(hull, out _)?.Name;
            string field = _state.Squadron(flight.SquadronId)?.BaseId;
            return field == null ? null : _state.Base(field)?.name;
        }

        private static string SpeedText(Flight flight, AircraftSpec spec)
        {
            // (And an airlift on a stop of its way: Flight.Hops.)
            if (flight.Rebase?.AtStopId != null || flight.Hops?.AtStopId != null)
                return "On the ground, refuelling";
            if (flight.Route.Count == 0)
                return $"{spec.LoiterKnots:0} kn, holding";
            return $"{flight.SpeedKnots:0} kn · course {GeoPoint.BearingDeg(flight.Position, flight.Route[0].Point):000}°";
        }

        private string At(double hours) => TimeText.At(_state.Now.AddHours(Math.Max(0, hours)), _state.Now);

        private static double Knots(Flight flight) => Math.Max(1, flight.SpeedKnots);

        // The ETA line: over its target, on its station, at the end of its course, landing.
        private void EtaLine(Reading reading, Flight flight, Home bound)
        {
            double knots = Knots(flight), course = AirOperations.RouteLengthNm(flight);
            GroupMission m = flight.Mission;
            if (flight.Returning)
            {
                double way = bound == null ? course : Math.Max(course, bound.IsCarrier ? bound.WayNm(flight.Position, knots) : 0);
                Add(reading, "eta", "Lands", $"about {At(way / knots)} · {way:N0} nm");
            }
            else if (flight.Rebase != null)
                Add(reading, "eta", "Arrives", RebaseWords(flight));
            else if (flight.BingoTankerId != 0)
                Add(reading, "eta", "At the tanker", $"{At(course / knots)} · {course:N0} nm");
            else if (IsStrike(m?.Kind))
            {
                double there = flight.Route.Count > 0 ? course : GeoPoint.DistanceNm(flight.Position, m.Point);
                bool overIt = flight.Route.Count == 0 || GeoPoint.DistanceNm(flight.Route[flight.Route.Count - 1].Point, m.Point) <= BaseStrikes.OverNm;
                Add(reading, "eta", overIt ? "Over target" : "At launch", $"{At(there / knots)} · {there:N0} nm");
            }
            else if (IsStation(m?.Kind))
            {
                if (!AtStation(flight, m))
                {
                    double there = GeoPoint.DistanceNm(flight.Position, m.Point);
                    Add(reading, "eta", "On station", $"{At(there / knots)} · {there:N0} nm");
                }
            }
            else if (flight.Route.Count > 0 && !flight.HoldsOverCarrier)
                Add(reading, "eta", "Arrives", $"{At(course / knots)} · {course:N0} nm");
        }

        // Home: after the strike, when it will be back; else where RTB takes it, and how far. (Going home or on a rebase, the ETA line says it.)
        private void HomeLine(Reading reading, Flight flight)
        {
            if (flight.Returning || flight.Rebase != null || !(_air.HomeOf(flight) is Home home))
                return;
            double knots = Knots(flight);
            const string tip = "Where RTB takes it";
            if (IsStrike(flight.Mission?.Kind))
            {
                GeoPoint end = flight.Route.Count > 0 ? flight.Route[flight.Route.Count - 1].Point : flight.Position;
                double out_ = AirOperations.RouteLengthNm(flight) / knots;
                Add(reading, "home", "Home", $"about {At(out_ + WayNm(home, end, knots, out_) / knots)}, after the strike", tip);
                return;
            }
            Add(reading, "home", "Home", $"{home.Name} · {WayNm(home, flight.Position, knots, 0):N0} nm", tip);
        }

        private void WeaponsOf(Reading reading, Flight flight)
        {
            if (flight.Unarmed)
            {
                reading.WeaponsLine = "Unarmed: it sees nothing and is never met until it lands.";
                return;
            }
            LoadoutSpec loadout = _catalog.Aircraft(flight.UnitIni).Loadout(flight.LoadoutName);
            // (Against what it really took off with: one of four lost reads 12 / 16. An older save has no such number: those it has left.)
            int aircraft = flight.AircraftAtTakeOff > 0 ? flight.AircraftAtTakeOff : flight.Airframes.Count;
            foreach (KeyValuePair<string, int> weapon in loadout.Weapons)
                if (weapon.Value > 0)
                {
                    int left = flight.Weapons.TryGetValue(weapon.Key, out int held) ? held : 0;
                    // (Never fewer than it has: an older save's fewer aircraft may carry more than the loadout of those left.)
                    reading.Weapons.Add(new WeaponLeft { Key = weapon.Key, Name = _catalog.AmmoName(weapon.Key), Count = $"{left:N0} / {Math.Max(weapon.Value * aircraft, left):N0}", Spent = left == 0 });
                }
            // (Rearmed from a deck in a battle, Battles.Apply: rounds of no loadout of its: what it has, not "2 / 0".)
            foreach (KeyValuePair<string, int> weapon in flight.Weapons)
                if (weapon.Value > 0 && (!loadout.Weapons.TryGetValue(weapon.Key, out int each) || each == 0))
                    reading.Weapons.Add(new WeaponLeft { Key = weapon.Key, Name = _catalog.AmmoName(weapon.Key), Count = $"{weapon.Value:N0}" });
            reading.Weapons.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            if (reading.Weapons.Count == 0)
                reading.WeaponsLine = "None in this loadout.";
            else
                reading.WeaponsNote = "of what it took off with";
        }

        // --- Fuel and bingo -------------------------------------------------------------------------------------------------------------

        public FuelReading Fuel(Flight flight)
        {
            double max = Math.Max(1, flight.MaxFuelNm), knots = Knots(flight), reserve = AirOperations.ReserveNm(flight);
            var fuel = new FuelReading { Share = Share(flight.FuelNm / max), Left = $"Fuel {100 * flight.FuelNm / max:0} % · {flight.FuelNm:N0} nm" };
            Home home = _air.DestinationOf(flight);
            if (flight.Returning)
            {
                double way = Math.Max(AirOperations.RouteLengthNm(flight), home?.IsCarrier == true ? home.WayNm(flight.Position, knots) : 0);
                fuel.State = FuelState.Returning;
                fuel.Lead = $"Lands about {At(way / knots)}";
                fuel.Under = "Going home, so no bingo figure.";
                return fuel;
            }
            if (flight.Rebase != null)
            {
                fuel.State = FuelState.Rebasing;
                fuel.Lead = RebaseWords(flight);
                fuel.Under = "A rebase stops for fuel on its own, so no bingo figure.";
                return fuel;
            }
            if (flight.BingoTankerId != 0)
            {
                fuel.State = FuelState.ToTanker;
                fuel.Lead = $"Flying to {TankerName(flight.BingoTankerId)} to tank";
                fuel.Rest = flight.Mission != null ? ", then it resumes its mission" : ", then it goes on";
                fuel.Under = "At bingo it turned to the tanker, so no bingo figure until it has tanked.";
                return fuel;
            }
            if (home == null)
            {
                fuel.State = FuelState.NoHome;
                fuel.Lead = "No field of ours left to land at";
                return fuel;
            }
            if (home.BaseId != null && home.BaseId == _air.RouteEndField(flight) && AirOperations.RouteLengthNm(flight) + reserve <= flight.FuelNm)
            {
                fuel.State = FuelState.EnoughToLand;
                fuel.Lead = $"Fuel enough to land at {home.Name}, {At(AirOperations.RouteLengthNm(flight) / knots)}";
                fuel.Under = "A course that ends on a field within its fuel needs no bingo.";
                return fuel;
            }
            double wayNow = WayNm(home, flight.Position, knots, 0);
            fuel.Tick = Share((wayNow + reserve) / max);
            fuel.Hours = HoursToBingo(flight, home, knots, reserve, out bool strikeFirst);
            fuel.Under = $"Bingo: {wayNow:N0} nm to {(home.IsCarrier ? "where she will be" : home.Name)}, plus its reserve of {reserve:N0} nm. The white tick is that fuel.";
            fuel.Tip = $"At bingo it turns home to {home.Name}" + (MayTank(flight) ? ", or to a tanker of ours in reach" : "") + ".";
            // (It goes home at the strike, so no figure.)
            if (strikeFirst)
            {
                fuel.State = FuelState.StrikeAndHome;
                fuel.Lead = "Fuel enough for the strike and home";
                return fuel;
            }
            if (fuel.Hours <= 0)
            {
                fuel.State = FuelState.BingoNow;
                fuel.Lead = "Bingo now";
                fuel.Rest = " · turning home";
                return fuel;
            }
            fuel.State = FuelState.Bingo;
            fuel.Lead = $"Bingo in about {BingoText(fuel.Hours)}";
            fuel.Rest = OnStationNow(flight) ? " · on station" : $" · then home to {home.Name}";
            return fuel;
        }

        private static double Share(double share) => Math.Max(0, Math.Min(1, share));

        private bool MayTank(Flight flight) =>
            !Tankers.IsTanker(_state.Definition, flight.UnitIni) && !Airlift.IsTransport(_state.Definition, flight.UnitIni) && !flight.Unarmed && flight.Airlift == null;

        private static bool OnStationNow(Flight flight) =>
            flight.HoldsOverCarrier && flight.Mission == null
            || flight.Mission != null && IsStation(flight.Mission.Kind) && AtStation(flight, flight.Mission)
            || flight.Mission == null && flight.Route.Count == 0;

        // "55 min", "3 h 20", "2 h": to BingoRoundMinutes, at least that.
        public static string BingoText(double hours)
        {
            int minutes = Math.Max(BingoRoundMinutes, (int)Math.Round(hours * 60 / BingoRoundMinutes) * BingoRoundMinutes);
            return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60:00}";
        }

        // The way home flown from `from`, leaving it `hours` from now: to a field, straight; to a carrier, to where it meets her then.
        private static double WayNm(Home home, GeoPoint from, double knots, double hours) =>
            GeoPoint.DistanceNm(from, home.Group == null ? home.Point : CarrierAir.Intercept(home.Group, from, knots, hours));

        // The hours until the fuel it will have only just covers the way home and its reserve; 0 when that is now. `strikeFirst`: a strike at the end of its
        // course before that: it goes home from there (BaseStrikes), with its way and reserve in hand.
        private double HoursToBingo(Flight flight, Home home, double knots, double reserve, out bool strikeFirst)
        {
            strikeFirst = false;
            double fuel = flight.FuelNm, flown = 0;
            if (fuel - WayNm(home, flight.Position, knots, 0) - reserve <= 0)
                return 0;
            GeoPoint at = flight.Position;
            foreach (RoutePoint point in flight.Route)
            {
                if (BingoOnLeg(at, point.Point, ref flown, fuel, home, knots, reserve, out double hours))
                    return hours;
                at = point.Point;
            }
            GroupMission m = flight.Mission;
            if (IsStrike(m?.Kind))
            {
                // (Its course not plotted yet: to its target.)
                if (flight.Route.Count == 0 && BingoOnLeg(at, m.Point, ref flown, fuel, home, knots, reserve, out double toTarget))
                    return toTarget;
                strikeFirst = true;
                return 0;
            }
            return HoursOnStation(flight, home, at, flown / knots, fuel - flown, knots, reserve);
        }

        // Whether bingo comes on this leg, and in how many hours from now; `flown` the leg longer if not.
        private static bool BingoOnLeg(GeoPoint at, GeoPoint to, ref double flown, double fuel, Home home, double knots, double reserve, out double hours)
        {
            hours = 0;
            double nm = GeoPoint.DistanceNm(at, to);
            if (nm < 0.01)
                return false;
            double bearing = GeoPoint.BearingDeg(at, to), before = 0;
            int pieces = Math.Max(1, Math.Min(MostPieces, (int)Math.Ceiling(nm / SampleNm)));
            for (int i = 1; i <= pieces; i++)
            {
                double along = nm * i / pieces;
                if (LegMargin(at, bearing, along, flown, fuel, home, knots, reserve) > 0)
                {
                    before = along;
                    continue;
                }
                double low = before, high = along;
                for (int round = 0; round < BisectRounds; round++)
                {
                    double mid = (low + high) / 2;
                    if (LegMargin(at, bearing, mid, flown, fuel, home, knots, reserve) > 0)
                        low = mid;
                    else
                        high = mid;
                }
                hours = (flown + high) / knots;
                return true;
            }
            flown += nm;
            return false;
        }

        private static double LegMargin(GeoPoint from, double bearing, double along, double flownBefore, double fuel, Home home, double knots, double reserve)
        {
            double flown = flownBefore + along;
            return fuel - flown - WayNm(home, GeoPoint.Offset(from, bearing, along), knots, flown / knots) - reserve;
        }

        // Past the end of its course. A round flown on a station burns as it flies (Missions.CarryFlight replots the legs; a Cover's follows its group); one held
        // off her carrier follows her; any other holds where it ended, at its loiter burn (AirOperations.UpdateFlight: only with no route).
        private double HoursOnStation(Flight flight, Home home, GeoPoint end, double startHours, double fuel, double knots, double reserve)
        {
            AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
            GroupMission m = flight.Mission;
            double burn = spec.LoiterBurnNmPerHour;
            GeoPoint station = end;
            TaskForce followed = null;
            if (m != null && IsStation(m.Kind))
            {
                burn = knots;
                station = m.Point;
                if (m.Kind == MissionKind.Cover && _state.Mover(m.TargetId) is TaskForce group && group.AtSea)
                    followed = group;
            }
            else if (m == null && flight.HoldsOverCarrier && _sim.Deck.HullOf(flight.CarrierHullId, out TaskForce deck) != null)
            {
                followed = deck;
                burn = Math.Max(burn, deck.Route.Count > 0 ? Movement.MapKnots(deck) : 0);
            }
            burn = Math.Max(1, burn);
            double most = Math.Max(0, fuel) / burn, step = Math.Max(StationStepHours, most / MostStationSteps), low = 0;
            for (double hours = step; ; hours += step)
            {
                if (StationMargin(hours, followed, station, home, startHours, fuel, burn, knots, reserve) > 0)
                {
                    low = hours;
                    if (hours > most + step)
                        return startHours + most;
                    continue;
                }
                double high = hours;
                for (int round = 0; round < BisectRounds; round++)
                {
                    double mid = (low + high) / 2;
                    if (StationMargin(mid, followed, station, home, startHours, fuel, burn, knots, reserve) > 0)
                        low = mid;
                    else
                        high = mid;
                }
                return startHours + high;
            }
        }

        private static double StationMargin(double hours, TaskForce followed, GeoPoint station, Home home, double startHours, double fuel, double burn, double knots, double reserve)
        {
            double sails = followed != null && followed.Route.Count > 0 ? Movement.MapKnots(followed) : 0;
            GeoPoint at = followed == null ? station : sails > 0 ? Missions.Along(followed, sails * (startHours + hours)).Point : followed.Position;
            return fuel - burn * hours - WayNm(home, at, knots, startHours + hours) - reserve;
        }

        // "Next stop Naha 15:10Z · Kadena AB 16:30Z", "Kadena AB 16:30Z", "Refuelling at Naha, off 15:10Z · Kadena AB 16:30Z", "USS Nimitz about 16:30Z".
        private string RebaseWords(Flight flight)
        {
            RebaseOrder order = flight.Rebase;
            string to = _sim.Rebases.ToName(order);
            double[] hours = Movement.HoursToRoutePoints(flight, _state.Now);
            string end = hours.Length == 0 ? to : order.ToHullId != 0 ? $"{to} about {At(hours[hours.Length - 1])}" : $"{to} {At(hours[hours.Length - 1])}";
            if (order.AtStopId != null)
                return $"Refuelling at {Rebases.Short(_state.Base(order.AtStopId)?.name ?? order.AtStopId)}, off {TimeText.At(order.OffAt, _state.Now)} · {end}";
            return order.Stops.Count > 0 && hours.Length > 1 ? $"Next stop {Rebases.Short(_state.Base(order.Stops[0])?.name ?? order.Stops[0])} {At(hours[0])} · {end}" : end;
        }

        // --- Land at --------------------------------------------------------------------------------------------------------------------

        // Why it can't be sent to land elsewhere (null: it can): an airlift's transports and a carrier's detachment ashore, as REBASE refuses them.
        // (Asked of the flight: a deck's flight and a rebase off a deck have no squadron, Rebases.Refused has no use for those.)
        public string LandAtRefused(Flight flight)
        {
            Squadron squadron = _state.Squadron(flight.SquadronId);
            if (flight.Airlift != null || squadron?.AirliftOf != null)
                return $"{flight.Name} is an airlift: it flies its load (it can only be sent home).";
            if (flight.DetachedFromHullId != 0 || squadron != null && squadron.DetachedFromHullId != 0)
                return $"{flight.Name} is its carrier's detachment: it flies back aboard her.";
            // ((Rework G10) A sortie of a squadron on a front has RTB and Recall only.)
            return FrontSupports.CourseRefused(flight);
        }

        // A new look at the stocks and dangers (the list just opened).
        public void ForgetSlowFacts() => _slowUntil = default;

        private void SlowFacts(Flight flight)
        {
            if (ReferenceEquals(flight, _slowFor) && _state.Now < _slowUntil)
                return;
            _slowFor = flight;
            _slowUntil = _state.Now.AddMinutes(SlowMinutes);
            _stocks.Clear();
            _dangers.Clear();
            _fieldsClosed.Clear();
            _decksClosed.Clear();
            _view = null;
        }

        // (The weather sampled once a look, not at every refresh of the list.)
        private bool FieldClosed(string id)
        {
            if (!_fieldsClosed.TryGetValue(id, out bool closed))
                _fieldsClosed[id] = closed = _sim.Weather.FieldClosed(id);
            return closed;
        }

        private bool DeckClosed(TaskForce group)
        {
            if (!_decksClosed.TryGetValue(group.Id, out bool closed))
                _decksClosed[group.Id] = closed = _sim.Weather.DeckClosed(group);
            return closed;
        }

        private string StocksOf(AircraftSpec spec, Flight flight, BaseDefinition field)
        {
            if (_stocks.TryGetValue(field.id, out string stocks))
                return stocks;
            // (Its fly-away kit counted, as REBASE's: only from a field of ours that is not this one; off a deck, none.)
            string from = _state.Squadron(flight.SquadronId)?.BaseId;
            if (from == field.id || from != null && _state.OwnerOf(from) != flight.SideId)
                from = null;
            return _stocks[field.id] = _sim.Rebases.StocksFor(spec, from, field.id, Math.Max(1, flight.Airframes.Count));
        }

        // Every field of ours and every other carrier of ours at sea: those it reaches first, then the others, each group nearest first.
        public List<LandChoice> Choices(Flight flight)
        {
            SlowFacts(flight);
            var choices = new List<LandChoice>();
            AircraftSpec spec = _catalog.Aircraft(flight.UnitIni);
            double knots = Knots(flight), reserve = AirOperations.ReserveNm(flight), most = flight.FuelNm - reserve;
            Dictionary<string, int> based = FieldLimits.Based(_state, flight.SideId, flight);
            foreach (BaseDefinition field in _state.Definition.bases)
            {
                if (field.kind != BaseKind.AirBase || _state.OwnerOf(field.id) != flight.SideId)
                    continue;
                GeoPoint at = _state.Position(field);
                var choice = new LandChoice { Key = field.id, Name = field.name, Field = field, Nm = GeoPoint.DistanceNm(flight.Position, at), There = StocksOf(spec, flight, field) };
                choice.ThereShort = choice.There != Rebases.Good;
                int limit = FieldLimits.Of(field, _catalog), there = FieldLimits.Count(based, field.id);
                choice.Room = limit - there;
                choice.RoomText = FieldLimits.RoomText(choice.Room);
                // (Its own field never warns: it already counts there.)
                choice.RoomShort = there + flight.Airframes.Count > limit && !(_state.Squadron(flight.SquadronId) is Squadron own && BattleFields.FieldOf(_state.Definition, own.BaseId) == field);
                choice.Over = choice.RoomShort ? FieldLimits.WouldBeOver(field.name, there + flight.Airframes.Count, limit) : null;
                if (FieldClosed(field.id))
                {
                    choice.Reason = ClosedWay;
                    choice.Tip = _sim.Weather.FieldClosedText(field.id);
                }
                else if (choice.Nm > most)
                {
                    choice.Reason = BeyondFuel;
                    choice.Tip = BeyondTip(flight, choice, reserve);
                }
                Finish(flight, choice, at, knots, Direct);
                choices.Add(choice);
            }
            CarriersFor(flight, spec, choices, knots, reserve, most);
            choices.Sort(ByReach);
            return choices;
        }

        private void CarriersFor(Flight flight, AircraftSpec spec, List<LandChoice> choices, double knots, double reserve, double most)
        {
            CarrierAir deck = _sim.Deck;
            string type = spec.DisplayName;
            int count = flight.Airframes.Count;
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != flight.SideId || !group.AtSea)
                    continue;
                GeoPoint meet = group.Position;
                double nm = -1;
                foreach (Hull hull in group.Ships)
                {
                    if (hull.Id == flight.CarrierHullId || !CarrierAir.IsCarrier(_catalog, _catalog.Ship(hull.UnitIni), hull))
                        continue;
                    // (Where it meets her: the same for every carrier of the group.)
                    if (nm < 0)
                    {
                        meet = CarrierAir.Intercept(group, flight.Position, knots);
                        nm = GeoPoint.DistanceNm(flight.Position, meet);
                    }
                    bool closed = DeckClosed(group);
                    bool carries = deck.Carries(hull, flight.UnitIni);
                    int room = carries ? deck.Room(hull, flight.UnitIni, flight) : 0;
                    var choice = new LandChoice { Key = Rebases.CarrierKey(hull), Name = hull.Name, Carrier = hull, Nm = nm, Room = room, There = carries && room > 0 ? $"room {room} {type}" : "—" };
                    if (!carries || room < count)
                    {
                        choice.Reason = carries ? Rebases.NoRoom : Rebases.NotHerType;
                        choice.Tip = deck.BoardRefused(hull, flight.UnitIni, count, flight);
                    }
                    else if (closed)
                    {
                        choice.Reason = DeckClosedWay;
                        choice.Tip = _sim.Weather.DeckClosedText(hull.Id);
                    }
                    else if (nm > most)
                    {
                        choice.Reason = BeyondFuel;
                        choice.Tip = BeyondTip(flight, choice, reserve);
                    }
                    Finish(flight, choice, meet, knots, Rebases.SteerForHer);
                    choices.Add(choice);
                }
            }
        }

        private static string BeyondTip(Flight flight, LandChoice choice, double reserve) =>
            $"{choice.Name}: {choice.Nm:N0} nm plus its reserve of {reserve:N0} nm is beyond its {flight.FuelNm:N0} nm of fuel.";

        // Its way, arrival and warning; greyed, the reason in the way's place.
        private void Finish(Flight flight, LandChoice choice, GeoPoint to, double knots, string way)
        {
            choice.Hours = choice.Nm / knots;
            if (!choice.Reaches)
            {
                choice.Way = choice.Reason;
                choice.Arrives = "—";
                return;
            }
            if (!_dangers.TryGetValue(choice.Key, out string danger))
            {
                _view ??= _sim.Airlift.View(flight.SideId);
                _dangers[choice.Key] = danger = _sim.Airlift.Danger(_view, new List<(GeoPoint, GeoPoint)> { (flight.Position, to) });
            }
            choice.Danger = danger;
            choice.Warned = danger != null;
            choice.Way = danger != null ? $"{way} · enemy air seen near" : way;
            choice.Tip = danger != null ? $"The way passes {danger}." : null;
            choice.Arrives = At(choice.Hours);
        }

        private static int ByReach(LandChoice a, LandChoice b)
        {
            int reach = b.Reaches.CompareTo(a.Reaches);
            return reach != 0 ? reach : a.Nm.CompareTo(b.Nm);
        }

        // The sentence under the list for the row chosen.
        public string Footer(Flight flight, LandChoice choice)
        {
            if (choice.Carrier != null)
                return $"{flight.Name} → {choice.Name}. From this moment the flight is hers: " + (flight.Unarmed ? "" : "its weapons go back where they were drawn and ") + "it flies unarmed. This can't be undone.";
            string goes = flight.Mission != null ? "Its mission ends, it goes now" : "It goes now";
            return $"{flight.Name} → {choice.Name}. {goes} and " + (_air.RebasesAt(flight, choice.Field.id) ? "joins the field." : "lands at its own field.");
        }

        // LAND AT's tooltip for a deck's flight going ashore: the rule of 7 November.
        public string LandTip(Flight flight, LandChoice choice) =>
            choice.Carrier == null && flight.CarrierHullId != 0
                ? $"Until it lands it stays {_air.HomeOf(flight)?.Name ?? "her carrier"}'s, and is lost with her if she is sunk; then it joins the field for good."
                : "It goes at once.";

        // The order, once more against the list as it is now (the one rule for what is in reach). Null when given, else why not.
        public string Land(Flight flight, string key)
        {
            if (LandAtRefused(flight) is string refused)
                return refused;
            ForgetSlowFacts();
            LandChoice choice = Choices(flight).FirstOrDefault(c => c.Key == key);
            if (choice == null)
                return "That field or carrier is no longer there.";
            if (!choice.Reaches)
                return $"{choice.Name}: {choice.Reason}.";
            return choice.Carrier != null ? _sim.Missions.LandAboard(flight, choice.Carrier) : _sim.Missions.LandAtField(flight, choice.Field.id);
        }
    }
}
