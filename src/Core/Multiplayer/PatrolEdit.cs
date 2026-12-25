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
        private readonly MapClient _guest;
        private readonly CampaignLink _host;
        private readonly MapRequest _review;
        private readonly long _sync;

        public PatrolEdit(CampaignSim sim, Mover owner, CampaignLink host)
        {
            _owner = owner;
            _mission = owner.Mission;
            _kind = _mission.Kind;
            _original = _mission.Area.ToArray();
            _host = host;
            _guest = sim.RemoteSeat;
            _sync = _guest?.PresentedSync ?? host?.LastSync ?? 0;
            var frame = _guest?.Frame;
            if (sim.GuestView && frame != null)
                _review = new MapRequest { Session = frame.Session, Id = owner.Id, PhaseId = frame.PhaseId,
                    Revision = frame.Find(owner.Id)?.Revision ?? 0 };
            else _review = host?.Review(owner.Id);
        }

        internal static string Stamp(GroupMission mission) =>
            mission?.Area == null ? null : DecisionGuard.Stamp(new { mission.Kind, mission.Area });

        public bool Current(CampaignSim sim, CampaignLink host)
        {
            if (host != _host || sim.RemoteSeat != _guest || sim.State.Mover(_owner.Id) != _owner ||
                _owner.Mission?.Kind != _kind || _owner.Mission.Area?.Count != _original.Length) return false;
            var area = _owner.Mission.Area;
            for (int i = 0; i < _original.Length; i++)
                if (area[i].Lat != _original[i].Lat || area[i].Lon != _original[i].Lon) return false;
            if (!sim.GuestView)
                return _owner.Mission == _mission && (host == null || _review != null &&
                    _sync == host.LastSync && host.Current(_review, "Map") && host.MatchesUnit(_review, _owner.Id));
            var frame = _guest?.Frame;
            return _review != null && _guest?.InputReady == true && _guest.PresentedSync == _sync &&
                frame.Session == _review.Session && frame.Phase == "Map" && frame.PhaseId == _review.PhaseId &&
                _review.Revision > 0 && frame.Find(_owner.Id)?.Revision == _review.Revision;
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
