using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Drag coordinates are relative to the leader on the plot. Keep the formation
    // actually drawn, even if a new map arrives before the next panel refresh.
    internal sealed class FormationEdit
    {
        private readonly TaskForce _group;
        private readonly int _ship;
        private readonly string _formation, _port;
        private readonly Engagement _contact;
        private readonly CampaignLink _host;
        private readonly MapClient _guest;
        private readonly MapRequest _review;
        private readonly long _sync;

        internal static string Stamp(TaskForce group) => DecisionGuard.Stamp(DecisionGuard.Formation(group));

        internal FormationEdit(CampaignSim sim, TaskForce group, int ship, string drawn, CampaignLink host)
        {
            _group = group;
            _ship = ship;
            _formation = drawn;
            _port = group.PortId;
            _contact = sim.State.PendingEngagement;
            _host = host;
            _guest = sim.RemoteSeat;
            _sync = _guest?.PresentedSync ?? host?.LastSync ?? 0;
            if (sim.GuestView)
            {
                var frame = _guest?.Frame;
                if (_guest?.InputReady == true && !frame.Joining)
                    _review = new MapRequest { Session = frame.Session, PhaseId = frame.PhaseId,
                        Revision = frame.Find(group.Id)?.Revision ?? 0 };
            }
            else _review = _contact == null && group.AtSea && Stamp(group) == drawn
                ? host?.ReviewDrawn(group) : host?.Review(group.Id);
        }

        internal bool Current(CampaignSim sim, TaskForce group, int ship, CampaignLink host)
        {
            if (group != _group || _ship != ship || host != _host || _guest != sim.RemoteSeat ||
                _contact != sim.State.PendingEngagement || _port != group.PortId ||
                !sim.State.TaskForces.Contains(group) || group.Ships.FindIndex(h => h.Id == ship) <= 0 ||
                Stamp(group) != _formation) return false;
            string phase = _contact == null ? "Map" : "Hold";
            if (!sim.GuestView)
                return host == null || _review != null && host.LastSync == _sync && host.Current(_review, phase) &&
                    (group.AtSea ? host.MatchesUnit(_review, group.Id) : host.Review(group.Id)?.Revision == _review.Revision);

            var frame = _guest?.Frame;
            return _review != null && _review.Revision > 0 && _guest.InputReady && !frame.Joining &&
                _guest.PresentedSync == _sync && frame.Session == _review.Session &&
                frame.PhaseId == _review.PhaseId && frame.Phase == phase &&
                frame.Find(group.Id)?.Revision == _review.Revision;
        }
    }
}
