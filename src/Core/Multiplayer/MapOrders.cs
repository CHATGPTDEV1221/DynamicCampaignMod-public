using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal static class MapOrders
    {
        internal const string SettingChanged = "This setting changed. Review the current value and choose again.";

        // The unit projection can already contain a newer order than the
        // highlighted switch. Compare only the setting the player reviewed.
        internal static string SetShownSpeed(CampaignSim sim, TaskForce group, SpeedStep? shown, SpeedStep step)
        {
            if ((sim.GuestView || SharedRecovery.OwnsCampaign(sim)) &&
                (group.Telegraph != shown || !sim.State.TaskForces.Contains(group))) return SettingChanged;
            return sim.GuestView ? sim.Forward("speed", group.Id, count: (int)step)
                : sim.Orders.SetSpeedStep(group, step);
        }

        public static bool Eligible(CampaignSim sim, TaskForce group) =>
            sim.State.Mode == CampaignMode.TheatreCommander && group != null && group.AtSea &&
            group.Ships.Count != 0 && CommandTree.DirectlyCommanded(sim.State, group) &&
            Career.MayOrder(sim.State, group) && ReferenceEquals(sim.State.Mover(group.Id), group);

        public static bool Docked(CampaignSim sim, TaskForce group) =>
            sim.State.Mode == CampaignMode.TheatreCommander && group != null && !group.AtSea &&
            sim.State.TaskForces.Contains(group) && group.Ships.Count > 0 && CommandTree.DirectlyCommanded(sim.State, group) &&
            sim.State.IsPlayerSide(sim.State.OwnerOf(group.PortId)) && Career.MayOrder(sim.State, group);

        // A friendly convoy has escort stations, but its route belongs to
        // logistics. A formation revision grants no other order authority.
        internal static bool ConvoyFormation(CampaignSim sim, TaskForce group) =>
            group?.Convoy != null && group.AtSea && group.Ships.Count > 0 && sim.State.IsPlayerSide(group.SideId) &&
            sim.State.Mode == CampaignMode.TheatreCommander && sim.State.Mover(group.Id) == group && Career.MayOrder(sim.State, group);

        internal static bool FormationOnly(MapUnit unit, string action) =>
            unit is { Convoy: true, Airborne: false, Port: null, Revision: > 0 } &&
            action is "station" or "lead" or "reset-formation";

        public static string Execute(CampaignSim sim, TaskForce group, MapRequest request)
        {
            if (request.Action is "sortie" or "cancel-sortie")
            {
                if (!Docked(sim, group) || sim.ClockStopped || request.Id != group.Id)
                    return "Select a friendly group in port.";
                if (request.Action == "cancel-sortie")
                {
                    if (!group.SailWhenCalm) return "No sortie is pending.";
                    sim.Orders.CancelSailWhenCalm(group);
                    return null;
                }
                if (group.SailWhenCalm) return "Already waiting to sail.";
                string result = sim.Orders.SortieWhenCalm(group);
                // A weather delay issues the order and returns a notice. Only
                // a refusal that left the order unset belongs in the error field.
                if (result != null && !group.SailWhenCalm) return result;
                sim.State.Command?.Sortied(sim.State, group.Id);
                return null;
            }
            // Port orders can set the next sortie's speed and formation.
            // Navigation and mission orders still require a group at sea.
            bool inPort = request.Action is "station" or "lead" or "reset-formation" or "speed";
            bool convoy = request.Action is "station" or "lead" or "reset-formation" && ConvoyFormation(sim, group);
            if (!(Eligible(sim, group) || inPort && Docked(sim, group) || convoy) || sim.ClockStopped || request.Id != group.Id)
                return "Group unavailable.";
            var action = request.Action;
            var lesson = action == "move" || action == "append" ? LessonGateKeys.Waypoint : LessonGateKeys.Course;
            string error = Lessons.Refused(sim.State, lesson);
            if (error != null) return error;
            switch (action)
            {
                case "reset-formation":
                    sim.Orders.ResetFormation(group);
                    return null;
                case "station":
                case "lead":
                    var hull = group.Ships.Find(h => h.Id == request.Index);
                    if (hull == null || hull == group.Ships[0]) return "Select an escort in your own group.";
                    if (action == "lead") sim.Orders.SetLeader(group, hull);
                    else
                    {
                        if (!(System.Math.Abs(request.Right) <= Formations.MaxNm &&
                              System.Math.Abs(request.Ahead) <= Formations.MaxNm)) return "Invalid station.";
                        sim.Orders.SetStation(group, hull, new Station { Right = request.Right, Ahead = request.Ahead });
                    }
                    return null;
                case "speed":
                    if (!System.Enum.IsDefined(typeof(SpeedStep), request.Count)) return "Invalid speed.";
                    return sim.Orders.SetSpeedStep(group, (SpeedStep)request.Count);
                case "rules":
                    if (!System.Enum.IsDefined(typeof(Rules), request.Count)) return "Invalid engagement rule.";
                    group.Rules = (Rules)request.Count;
                    return null;
                case "emcon":
                    if (!System.Enum.IsDefined(typeof(EmconSetting), request.Count) ||
                        !group.Ships.Exists(h => !sim.Catalog.IsSubmarine(h.UnitIni))) return "Invalid emissions setting.";
                    if (request.Count == (int)EmconSetting.Default && request.ReviewedDefault != sim.State.EmconDefault)
                        return SettingChanged;
                    group.Emcon = (EmconSetting)request.Count;
                    return null;
                case "ring":
                    if (!System.Enum.IsDefined(typeof(ContactRing), request.Count)) return "Invalid contact ring.";
                    sim.Battles.SetRing(group, (ContactRing)request.Count);
                    return null;
            }
            if (action is "escort" or "follow" or "rendezvous" or "replenish" or "coverlanding")
            {
                var other = sim.State.Mover(request.Index) as TaskForce;
                if (other == null || !other.AtSea || other == group || !sim.State.IsPlayerSide(other.SideId))
                    return "Choose another friendly group at sea.";
                error = action switch
                {
                    "escort" => sim.Missions.Escort(group, other),
                    "coverlanding" => sim.Missions.CoverLanding(group, other),
                    "rendezvous" => sim.Missions.Rendezvous(group, other),
                    "replenish" => sim.Missions.Replenish(group, other),
                    _ => sim.Missions.Follow(group, other)
                };
                if (error != null) return error;
            }
            else if (action is "guard" or "coverlane")
            {
                if (string.IsNullOrEmpty(request.Type)) return "Select a base or supply lane.";
                error = action == "guard" ? sim.Missions.GuardBase(group, sim.State.Base(request.Type))
                    : sim.Missions.CoverLane(group, request.Type);
                if (error != null) return error;
            }
            else if (action == "returnport")
            {
                var port = sim.Missions.PortsOf(group).Find(b => b.id == request.Type);
                if (port == null) return "Choose a friendly port.";
                error = sim.Missions.ReturnToPort(group, port);
                if (error != null) return error;
            }
            else if (action == "cancel")
            {
                if (group.Mission == null) return "No mission to end.";
                sim.Missions.End(group);
            }
            else
            {
                var bounds = sim.State.Definition.bounds;
                var at = new GeoPoint(request.Lat, bounds.Continuous(request.Lon));
                if (!bounds.Contains(at.Lat, at.Lon)) return "Outside the theatre.";
                switch (action)
                {
                    case "course":
                    case "append":
                        error = sim.Missions.Course(group, at, action == "append");
                        break;
                    case "move":
                        error = sim.Orders.MoveWaypoint(group, request.Index, at);
                        if (error == null)
                        {
                            sim.Missions.Cancel(group);
                            sim.Weather.WarnRoute(group);
                        }
                        break;
                    case "hunt":
                    case "patrol":
                        if (request.Count != 0 && !System.Linq.Enumerable.Contains(Missions.Sizes, (double)request.Count))
                            return "Choose a standard patrol size.";
                        var size = request.Count == 0 ? Missions.AreaNm : request.Count;
                        error = action == "hunt" ? sim.Missions.Hunt(group, at, size) : sim.Missions.Patrol(group, at, size);
                        break;
                    default: return "Unknown order.";
                }
                if (error != null) return error;
            }
            sim.State.Command?.Detach(sim.State, group.Id);
            return null;
        }
    }
}
