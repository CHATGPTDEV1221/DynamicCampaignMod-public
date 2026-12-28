using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal static class SharedMissions
    {
        // Recall ends the whole assignment. RTB affects only the current sortie.
        internal static string RecallSupport(CampaignSim sim, Flight flight)
        {
            var support = sim.Supports.Of(flight);
            if (support == null || !sim.State.Flights.Contains(flight) || !sim.State.IsPlayerSide(flight.SideId))
                return CampaignDecisions.Changed;
            if (sim.GuestView) return sim.Decide(new Decision { Kind = "recall-support", Id = support.Id });
            sim.Supports.Recall(support);
            return null;
        }

        internal static string Apply(CampaignSim sim, Decision d)
        {
            const string invalid = CampaignDecisions.Changed;
            var s = sim.State;
            Mover mover = s.Mover(d.Id);
            if (d.Kind == "ground-mission")
            {
                var pending = s.PendingFlights.FirstOrDefault(p => p.Id == d.Id);
                if (pending == null || sim.Missions.GroundRefused(pending) != null) return invalid;
                mover = sim.Missions.StandIn(pending);
            }
            if (mover == null || !s.IsPlayerSide(mover.SideId) || d.Key == null || d.Key.Length > 256) return invalid;
            var bounds = s.Definition.bounds;
            var at = new GeoPoint(d.Lat, bounds.Continuous(d.Lon));
            var corners = d.Areas?.ToList();
            bool InBounds(GeoPoint p) => p.Lat >= -90 && p.Lat <= 90 && p.Lon >= -540 && p.Lon <= 540 &&
                bounds.Contains(p.Lat, bounds.Continuous(p.Lon));
            if (corners != null && (corners.Count < 3 || corners.Count > 256 || corners.Any(p => !InBounds(p)))) return invalid;
            if (d.Key is "patrol" or "hunt" or "search" or "cap" or "station" or "landbeach" && !InBounds(at))
                return invalid;
            var other = s.TaskForces.FirstOrDefault(t => t.Id == d.Target && t.SideId == s.PlayerSideId && t.AtSea && t != mover);
            var missions = sim.Missions;
            if (d.Key == "redraw" && corners != null && (mover is TaskForce g && MapOrders.Eligible(sim, g) ||
                mover is Flight air && new AirCommand(sim).CanFly(air))) return missions.Redraw(mover, corners);
            bool size = corners != null || Missions.Sizes.Contains((double)d.Count);
            if (mover is Flight f)
            {
                if (f.OnGround == null && !new AirCommand(sim).CanFly(f)) return invalid;
                switch (d.Key)
                {
                    case "cap": return missions.Cap(f, at, d.On, corners);
                    case "search" when size: return missions.Search(f, at, d.Count, d.On, corners);
                    case "station": return missions.TankerStation(f, at);
                    case "cover" when other != null: return missions.Cover(f, other, d.On);
                    case "coverlane" when d.Text != null: return missions.CoverLane(f, d.Text, d.On);
                    case "strike" when s.Base(d.Text) is Data.BaseDefinition target: return missions.StrikeBase(f, target);
                    case "strike-site" when d.Target > 0: return missions.StrikeSite(f, d.Target);
                    case "strikerail" when d.Text != null: return missions.StrikeRail(f, d.Text);
                    case "clearorder" when f.OnGround != null: missions.ClearOrder(f); return null;
                    case "stoprelief" when f.OnGround == null:
                        var station = s.ReliefStations.FirstOrDefault(r => r.FlightId == f.Id || r.ReliefFlightId == f.Id);
                        if (station == null) return invalid;
                        sim.Reliefs.Stop(station);
                        return null;
                    default: return invalid;
                }
            }
            if (!(mover is TaskForce group) || !MapOrders.Eligible(sim, group)) return invalid;
            switch (d.Key)
            {
                case "merge" when other != null && other.Convoy == null && Career.MayExchange(s, group, other):
                    return missions.Join(group, other);
                case "harbour": return missions.SupplyHarbour(group);
                // The map's checked landing entry is a no-op. Replacing the order
                // would restart an unloading clock already running on this coast.
                case "invade" when s.Base(d.Text) is Data.BaseDefinition target:
                    if (group.Mission?.Kind == MissionKind.Invade && group.Mission.BaseId == target.id) return null;
                    return missions.Invade(group, target);
                case "landbeach" when sim.Fronts.On:
                    var cell = sim.Fronts.Map.CellAt(at.Lat, at.Lon);
                    if (cell != null && group.Mission?.Kind == MissionKind.LandBeach && group.Mission.CellId == cell.Id) return null;
                    return cell == null ? invalid : missions.LandBeach(group, cell, at);
                case "seastrike" when d.Count > 0 && s.Base(d.Text) is Data.BaseDefinition b:
                    return missions.StrikeBase(group, b, d.Count);
                case "seastrike-site" when d.Count > 0 && d.Target > 0: return missions.StrikeSite(group, d.Target, d.Count);
                case "seastrikerail" when d.Count > 0 && d.Text != null: return missions.StrikeRail(group, d.Text, d.Count);
                case "patrol" when size: return missions.Patrol(group, at, d.Count, corners);
                case "hunt" when size: return missions.Hunt(group, at, d.Count, corners);
                default: return invalid;
            }
        }
    }
}
