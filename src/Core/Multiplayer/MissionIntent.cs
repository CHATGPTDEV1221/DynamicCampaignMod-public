using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // A Hunt can keep its current quarry and every waypoint when a player
    // redraws the search area in place. Snapshot the order, excluding live aim.
    internal readonly struct MissionArea
    {
        private readonly MissionKind? _kind;
        private readonly GeoPoint _point;
        private readonly double _size;
        private readonly GeoPoint[] _corners;

        internal MissionArea(GroupMission mission)
        {
            _kind = mission?.Kind;
            _point = mission?.Point ?? default;
            _size = mission?.AreaNm ?? 0;
            _corners = mission?.Area?.ToArray();
        }

        internal bool Matches(GroupMission mission)
        {
            if (_kind != mission?.Kind) return false;
            if (mission == null) return true;
            if (_kind is MissionKind.Hunt or MissionKind.Patrol or MissionKind.Cap or MissionKind.Search or MissionKind.TankerStation)
                if (_point.Lat != mission.Point.Lat || _point.Lon != mission.Point.Lon || _size != mission.AreaNm) return false;
            if (_corners == null) return mission.Area == null;
            if (mission.Area?.Count != _corners.Length) return false;
            for (int i = 0; i < _corners.Length; i++)
                if (_corners[i].Lat != mission.Area[i].Lat || _corners[i].Lon != mission.Area[i].Lon) return false;
            return true;
        }
    }

    // Keep the source and target the commander actually reviewed. Position,
    // fuel and unrelated map revisions do not invalidate an order.
    internal sealed class MissionIntent
    {
        internal const string Changed = "Orders changed. Review the current mission, then select the target again.";
        private readonly CampaignLink _host;
        private readonly MapClient _seat;
        private readonly Mover _owner, _target;
        private readonly GroupMission _order;
        private readonly MissionArea _area;
        private readonly PendingFlight _pending;
        private readonly int _generation, _revision, _targetRevision, _phase;
        private readonly bool _launch;
        private readonly string _session;
        private readonly long _sync;
        private readonly MapRequest _review, _targetReview;

        public MissionIntent(CampaignSim sim, Mover owner, CampaignLink host = null, int target = 0)
        {
            _owner = owner;
            _target = target > 0 ? sim.State.Mover(target) : null;
            _pending = (owner as Flight)?.OnGround;
            _order = _pending?.Order ?? owner.Mission;
            _area = new MissionArea(_order);
            _launch = _pending?.LaunchWhenReady == true;
            _host = host;
            _seat = sim.RemoteSeat;
            if (!sim.GuestView)
            {
                _review = host?.Review(owner.Id);
                if (_target != null) _targetReview = host?.Review(target);
                return;
            }
            var frame = _seat?.Frame;
            if (frame == null) return;
            _session = frame.Session;
            _phase = frame.PhaseId;
            _sync = _seat.PresentedSync;
            if (_pending == null) _revision = frame.Find(owner.Id)?.Revision ?? 0;
            else if (frame.Air.Versions.TryGetValue(owner.Id, out var v))
            {
                _generation = v.Generation;
                _revision = v.Revision;
            }
            if (_target != null) _targetRevision = frame.Find(target)?.Revision ?? 0;
        }

        public bool Current(CampaignSim sim, Mover source, CampaignLink host = null)
        {
            if (host != _host || sim.RemoteSeat != _seat || source == null || source.Id != _owner.Id ||
                _target != null && sim.State.Mover(_target.Id) != _target) return false;
            var pending = (source as Flight)?.OnGround;
            if (!_area.Matches(pending?.Order ?? source.Mission)) return false;
            if (_pending == null ? source != _owner || sim.State.Mover(source.Id) != source :
                !FlightOrders.SameRoster(_pending, pending) || !sim.State.PendingFlights.Contains(pending)) return false;
            if (!sim.GuestView)
            {
                if (_targetReview != null && !host.MatchesUnit(_targetReview, _target.Id)) return false;
                if (pending != null) return pending == _pending && pending.Order == _order && pending.LaunchWhenReady == _launch;
                return source.Mission == _order && (host == null || _review != null && host.Current(_review, "Map") &&
                    host.MatchesUnit(_review, source.Id));
            }
            var f = _seat?.Frame;
            if (_seat?.InputReady != true || f.Phase != "Map" || f.Session != _session ||
                f.PhaseId != _phase || _seat.PresentedSync != _sync || _revision <= 0 ||
                _target != null && f.Find(_target.Id)?.Revision != _targetRevision) return false;
            if (pending == null) return f.Find(source.Id)?.Revision == _revision;
            return f.Air.Versions.TryGetValue(source.Id, out var v) &&
                v.Generation == _generation && v.Revision == _revision;
        }
    }
}
