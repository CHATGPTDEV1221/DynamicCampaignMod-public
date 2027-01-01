using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Capture the orders behind the visible markers. The guest projection reuses
    // RoutePoint objects, so a reference alone can silently follow a new course.
    internal readonly struct ReviewedRoute
    {
        internal const string Conflict = "The route changed. Review the waypoints and drag again.";
        private readonly Mover _owner;
        private readonly MapClient _guest;
        private readonly CampaignLink _host;
        private readonly MapRequest _review;
        private readonly long _sync;

        internal ReviewedRoute(CampaignSim sim, Mover owner, CampaignLink host)
        {
            _owner = owner;
            _guest = sim.RemoteSeat;
            _host = host;
            // A panel can draw a repaired frame just before Displayed acknowledges it.
            _sync = _guest?.VerifiedSync ?? host?.LastSync ?? 0;
            var frame = _guest?.Frame;
            _review = sim.GuestView && frame != null
                ? new MapRequest { Session = frame.Session, Id = owner.Id, PhaseId = frame.PhaseId,
                    Revision = frame.Find(owner.Id)?.Revision ?? 0 }
                : host?.ReviewDrawn(owner);
        }

        internal bool Current(CampaignSim sim, Mover owner, CampaignLink host)
        {
            if (owner == null || owner != _owner || sim.State.Mover(owner.Id) != owner ||
                host != _host || sim.RemoteSeat != _guest) return false;
            if (!sim.GuestView)
                return _guest == null && (host == null || _review != null && _sync == host.LastSync &&
                    host.Current(_review, "Map") && host.MatchesUnit(_review, owner.Id));
            var frame = _guest?.Frame;
            return _review != null && _guest?.InputReady == true && !frame.Joining && _guest.PresentedSync == _sync &&
                frame.Session == _review.Session && frame.Phase == "Map" && frame.PhaseId == _review.PhaseId &&
                _review.Revision > 0 && frame.Find(owner.Id)?.Revision == _review.Revision;
        }

        internal string Plot(CampaignSim sim, Mover owner, CampaignLink host, GeoPoint to, bool append)
        {
            if (!Current(sim, owner, host))
                return "Orders changed. Review the route and plot again.";
            return sim.GuestView ? sim.Forward(append ? "append" : "course", owner.Id, to)
                                 : sim.Missions.Course(owner, to, append);
        }

        internal string Move(CampaignSim sim, Mover owner, CampaignLink host, RoutePoint waypoint, int index, GeoPoint to)
        {
            if (!Current(sim, owner, host)) return Conflict;
            // Locally the original point survives the group reaching earlier waypoints.
            return sim.GuestView ? sim.Forward("move", owner.Id, to, index) : sim.Orders.MoveWaypoint(owner, waypoint, to);
        }
    }
}
