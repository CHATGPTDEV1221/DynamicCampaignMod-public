using System;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    internal static class Movement
    {
        // (Rework A: ships move 6x faster on the campaign map, the displayed speed doesn't change; 3x since F5) Every task force of both
        // sides (surface groups, submarines, convoys) covers ShipMapFactor times its speed on the map; flights and stand-off
        // missiles fly at their real speed. Applied only where time turns into distance on the map (Advance, HoursToRoutePoints, and
        // the few raw-knot sums that predict where a group will be: MapKnots, MapFactor): SpeedKnots and SpeedOf stay real knots, as
        // every panel shows them and the battles fight at them (Battles' avoid chance and deploy zone). Fuel goes by the mile
        // (Logistics.Burn), so ranges don't change, only time does (time on station is a sixth: accepted). An older save sails
        // on at 6x at once: nothing saved is scaled. (The factor itself: State.MapScale, which the state's contacts reckon with too.)
        // ((F5) 3x now, 6x before; an older save sails on at 3x at once, likewise.)
        public const double ShipMapFactor = MapScale.ShipFactor;

        // Its factor on the map: ShipMapFactor for a task force, 1 for a flight or a salvo; (rework A) 1 for a carrier's group
        // while one of its own flights coming home to it is slower than 1.5x her map speed (TaskForce.AtRealSpeed, CarrierAir.PaceRecovery:
        // a helicopter at 120 kn can't catch a carrier sailing 6 x 25 kn), until they are aboard.
        public static double MapFactor(Mover mover) => mover is TaskForce taskForce && !taskForce.AtRealSpeed ? ShipMapFactor : 1;

        // The speed it covers the map at, in nm of map per campaign hour: SpeedOf times MapFactor. Never shown (the panels show
        // SpeedOf, real knots).
        public static double MapKnots(Mover mover) => SpeedOf(mover) * MapFactor(mover);

        // The speed it sails at: its own, or slower to keep station on a group under way (an escort's, a follower's pace:
        // GroupMission.PaceKnots, Missions; 0.22). The pace goes with the mission, and holds only on the course the mission
        // plotted (ending where it aimed): another, a withdrawal from a contact, is sailed at its own speed (Missions clears
        // the pace then too; it withdrew at its pace, down to 1 kn).
        // (Within this of where it aimed: the course is snapped to sea there.)
        private const double PacedCourseNm = 5;

        // (Rework C3: ship speed caps by sea state, a group moves at its slowest member's cap) And no faster than the weather lets it
        // where it is (TaskForce.WeatherKnots, Sim/WeatherEffects.UpdateCaps: real knots, the map's factor on top in MapKnots), so every ETA
        // (HoursToRoutePoints) and every speed shown reflect the sea at its place now; the panels say so (SpeedText).
        public static double SpeedOf(Mover mover) => Math.Min(OwnSpeedOf(mover), WeatherCapOf(mover));

        private static double OwnSpeedOf(Mover mover) =>
            mover.Mission is GroupMission m && m.PaceKnots > 0 && m.AimedAt is GeoPoint aimed && mover.Route.Count > 0
            && GeoPoint.DistanceNm(mover.Route[mover.Route.Count - 1].Point, aimed) <= PacedCourseNm
                ? Math.Min(mover.SpeedKnots, m.PaceKnots) : mover.SpeedKnots;

        private static double WeatherCapOf(Mover mover) => mover is TaskForce t && t.AtSea && t.WeatherKnots > 0 ? t.WeatherKnots : double.PositiveInfinity;

        // (Rework C3) Whether the weather holds it below its own speed now.
        public static bool HeldByWeather(Mover mover) => WeatherCapOf(mover) < OwnSpeedOf(mover);

        // (Rework C3: the cap is shown when it applies, so the player understands) Its speed as the panels show
        // it: "18 kn (heavy seas)" while the weather caps it, else "24 kn".
        public static string SpeedText(Mover mover) =>
            HeldByWeather(mover) ? $"{SpeedOf(mover):0} kn (heavy seas)" : $"{SpeedOf(mover):0} kn";

        // Move along the route at the mover's speed for `hours`, dropping points as they are reached (rework A: at its map speed,
        // MapKnots). Returns the distance covered, in nm.
        public static double Advance(Mover mover, double hours)
        {
            // (Sim/Rebases) A rebasing flight on a stop-over waits there; (so does an airlift on its way by stops: Flight.Hops).
            if (mover is Flight { Rebase: { AtStopId: not null } } or Flight { Hops: { AtStopId: not null } })
                return 0;
            double budget = MapKnots(mover) * hours, moved = 0;
            while (budget > 0 && mover.Route.Count > 0)
            {
                GeoPoint next = mover.Route[0].Point;
                double leg = GeoPoint.DistanceNm(mover.Position, next);
                if (leg <= budget)
                {
                    bool stop = mover.Route[0].Stop;
                    mover.Position = next;
                    mover.Route.RemoveAt(0);
                    budget -= leg;
                    moved += leg;
                    if (stop)
                        break;
                }
                else
                {
                    // Steps are short (a frame of campaign time), so straight lat/lon interpolation is fine.
                    double f = budget / leg;
                    mover.Position = new GeoPoint(
                        mover.Position.Lat + (next.Lat - mover.Position.Lat) * f,
                        mover.Position.Lon + (next.Lon - mover.Position.Lon) * f);
                    moved += budget;
                    budget = 0;
                }
            }
            return moved;
        }

        // (0.22 R4) A group held at its port's egress while it sails the way out (Orders.Sortie,
        // TaskForce.LeavingPortUntil): "Leaving port, under way at 13:05Z" (the task force panel's status and the Fleet panel's
        // row); null when it isn't.
        public static string LeavingText(TaskForce taskForce, DateTime now) =>
            taskForce.AtSea && taskForce.LeavingPort(now) ? $"Leaving port, under way at {TimeText.At(taskForce.LeavingPortUntil, now)}" : null;

        // Time to reach each route point from the current position, in hours (a group leaving port: from when it is under way); at its
        // map speed (rework A: every ETA the panels and the map show, a sixth of the real-speed one for a task force). (Rework C3) At its
        // speed now, the weather's cap where it is included (SpeedOf): the sea ahead isn't forecast into it (the order panel's route weather,
        // WeatherEffects.RouteOf, says what lies ahead).
        public static double[] HoursToRoutePoints(Mover mover) => HoursToRoutePoints(mover, default);

        public static double[] HoursToRoutePoints(Mover mover, DateTime now)
        {
            var hours = new double[mover.Route.Count];
            double speed = MapKnots(mover);
            if (speed <= 0)
                return hours;
            GeoPoint previous = mover.Position;
            double total = now != default && mover is TaskForce t && t.LeavingPort(now) ? (t.LeavingPortUntil - now).TotalHours : 0;
            // The reached stop has already been removed from the route.
            // Its remaining dwell is separate from the future stop flags.
            if (now != default && mover is Flight flight && (flight.Rebase ?? flight.Hops) is RebaseOrder stop &&
                stop.AtStopId != null && stop.OffAt > now) total += (stop.OffAt - now).TotalHours;
            for (int i = 0; i < mover.Route.Count; i++)
            {
                total += GeoPoint.DistanceNm(previous, mover.Route[i].Point) / speed;
                hours[i] = total;
                previous = mover.Route[i].Point;
                // (Sim/Rebases: its hour on a stop-over.)
                if (mover.Route[i].Stop)
                    total += Rebases.StopHours;
            }
            return hours;
        }
    }
}
