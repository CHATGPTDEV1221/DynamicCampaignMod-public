using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // A corner drag edits the whole polygon. Keep the original separate from
    // the outline that follows the mouse, even as new guest pictures arrive.
    internal sealed class PatrolEdit
    {
        internal const string Conflict = "The patrol changed. Review the area and drag again.";
        private readonly Mover _owner;
        private readonly GroupMission _mission;
        private readonly MissionKind _kind;
        private readonly GeoPoint[] _original;
        private readonly ReviewedRoute _route;

        public PatrolEdit(CampaignSim sim, Mover owner, CampaignLink host)
        {
            _owner = owner;
            _mission = owner.Mission;
            _kind = _mission.Kind;
            _original = _mission.Area.ToArray();
            _route = new ReviewedRoute(sim, owner, host);
        }

        internal static string Stamp(GroupMission mission) =>
            mission?.Area == null ? null : DecisionGuard.Stamp(new { mission.Kind, mission.Area });

        public bool Current(CampaignSim sim, CampaignLink host) => Current(sim, _owner, host);

        internal bool Current(CampaignSim sim, Mover owner, CampaignLink host)
        {
            if (!_route.Current(sim, owner, host) ||
                _owner.Mission?.Kind != _kind || _owner.Mission.Area?.Count != _original.Length) return false;
            var area = _owner.Mission.Area;
            for (int i = 0; i < _original.Length; i++)
                if (area[i].Lat != _original[i].Lat || area[i].Lon != _original[i].Lon) return false;
            return sim.GuestView || _owner.Mission == _mission;
        }

        public string Apply(CampaignSim sim, CampaignLink host, List<GeoPoint> corners)
        {
            if (!Current(sim, host)) return Conflict;
            if (!sim.GuestView) return sim.Missions.Redraw(_owner, corners);
            return sim.Decide(new Decision { Kind = "mission", Id = _owner.Id, Key = "redraw",
                Expected = DecisionGuard.Stamp(new { Kind = _kind, Area = _original }), Areas = corners.ToArray() });
        }
    }
}
