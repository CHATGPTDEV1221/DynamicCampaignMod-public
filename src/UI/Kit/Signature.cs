using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q4.1) What a view model's idle tick compares: an integer over all its inputs, rounded as they are shown, with odd multipliers;
    // nothing allocated. The bottom bar is on screen all the time and the Formation Manager's groups are many: their texts are made only when
    // their signature moves.)
    internal static class Signature
    {
        public static int Mix(int hash, int value) => unchecked((hash * 397 ^ value) * 31 + 7);

        public static int Mix(int hash, bool value) => Mix(hash, value ? 1 : 0);

        // (A string's hash allocates nothing; randomized per process, which a signature within one doesn't mind.)
        public static int Mix(int hash, string value) => Mix(hash, value == null ? 0 : value.GetHashCode());

        // `value` to `scale` steps of one: Mix(h, fuel, 1000) moves with a tenth of a percent.
        public static int Mix(int hash, double value, double scale) => Mix(hash, (int)Math.Round(value * scale));

        // To a hundredth of a degree.
        public static int Mix(int hash, GeoPoint point) => Mix(Mix(hash, point.Lat, 100), point.Lon, 100);

        // Whatever a mission's name and description are made of, the clock aside.
        public static int Mix(int hash, GroupMission mission)
        {
            if (mission == null)
                return Mix(hash, -1);
            hash = Mix(Mix(hash, (int)mission.Kind), mission.TargetId);
            hash = Mix(Mix(Mix(hash, mission.BaseId), mission.SegmentId), mission.CellId);
            hash = Mix(Mix(Mix(hash, mission.RailNodeId), mission.StationId), mission.SiteOrderId);
            hash = Mix(Mix(hash, mission.Point), mission.AreaNm, 1);
            return Mix(hash, mission.Area?.Count ?? 0);
        }

        // ((Q4.1) With the name of the group it escorts or covers: "Escort X" reads a name the mission doesn't hold.)
        public static int Mix(int hash, CampaignState state, GroupMission mission) =>
            mission == null || mission.TargetId == 0 ? Mix(hash, mission) : Mix(Mix(hash, mission), state.Mover(mission.TargetId)?.Name);

        // ((Q4.1) Every point of a course, in a plain loop over the list itself: a waypoint moved while paused changes an arrival time
        // with the count and both ends the same.)
        public static int Mix(int hash, List<RoutePoint> route)
        {
            hash = Mix(hash, route.Count);
            for (int i = 0; i < route.Count; i++)
                hash = Mix(Mix(hash, route[i].Point), route[i].Stop);
            return hash;
        }

        // The game minute: time parts are shown to the minute.
        public static int Minute(DateTime now) => (int)(now.Ticks / TimeSpan.TicksPerMinute);
    }
}
