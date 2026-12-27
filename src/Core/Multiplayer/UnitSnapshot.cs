using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // An order revision alone cannot detect damage, rearming or a paused refit.
    // Compare the exact ordered values used by Describe. Fuel travels separately.
    internal sealed class UnitSnapshot
    {
        private readonly List<long> _values = new();
        private readonly List<string> _text = new();
        private string _json;
        private int _id;
        private bool _complete;

        private void Add(long value) => _values.Add(value);
        private void Add(double value) => Add(BitConverter.DoubleToInt64Bits(value));
        private void Add(bool value) => Add(value ? 1L : 0L);
        private void Add(string value) => _text.Add(value);

        private void Add(Dictionary<string, int> items)
        {
            Add(items?.Count ?? -1);
            if (items != null)
                foreach (var item in items) { Add(item.Key); Add(item.Value); }
        }

        private void Add(ShipFit fit)
        {
            Add(fit?.Pools.Count ?? -1);
            if (fit != null)
                foreach (var pool in fit.Pools) { Add(pool.Key); Add(pool.Value); }
        }

        private void Capture(TaskForce group)
        {
            Add(group.Nation); Add(group.DestinationPortId); Add(group.SailWhenCalm);
            Add(group.AtRealSpeed); Add(group.WeatherKnots); Add(group.WeatherSeaState);
            Add(group.LeavingPortUntil.Ticks); Add(group.AtSea ? 0 : group.InPortSince.Ticks);
            Add(group.LeavingPortAt.HasValue);
            if (group.LeavingPortAt is Geo.GeoPoint exit) { Add(exit.Lat); Add(exit.Lon); }
            Add((int)group.Telegraph); Add(group.Ring.HasValue); Add((int)group.Ring.GetValueOrDefault());
            Add((int)group.Rules); Add((int)group.Emcon); Add(group.Stations.Count);
            foreach (var p in group.Stations) { Add(p.Key); Add(p.Value.Right); Add(p.Value.Ahead); }
            Add(group.Ships.Count);
            foreach (var h in group.Ships)
            {
                Add(h.Id); Add(h.LoanedFor); Add(h.UnitIni); Add(h.Variant); Add(h.Name);
                Add(h.Renamed); Add(h.Nation); Add(h.Loadout); Add(h.Ammo); Add(h.Damage); Add(h.HomeId);
                Add(h.Wing != null);
                if (h.Wing != null) { Add(h.Wing.Aircraft); Add(h.Wing.Points); Add(h.Wing.Stores); }
                Add(h.Launches.Count);
                foreach (var launch in h.Launches) { Add(launch.At.ToBinary()); Add(launch.Count); }
                Add(h.Recovering.Count);
                foreach (var r in h.Recovering) { Add(r.Type); Add(r.Count); Add(r.Until.ToBinary()); }
                Add(h.Cargo != null);
                if (h.Cargo != null)
                {
                    Add(h.Cargo.BaseId); Add(h.Cargo.Ammo); Add(h.Cargo.ShipFuelT); Add(h.Cargo.JetFuelT);
                }
                Add(h.CargoWaitTold); Add(h.Battles); Add(h.RefitGeneration); Add(h.RefitTo);
                Add(h.RefitPort); Add(h.RefitHoursLeft); Add(h.RefitOrdered.ToBinary()); Add(h.RefitPaid);
                Add(h.RefitDockTold); Add(h.Fit); Add(h.RefitFit); Add(h.RefitHeld);
                Add(h.RefitHoursTotal); Add(h.CastAdded);
            }
        }

        internal string Describe(Mover mover, UnitSnapshot previous)
        {
            _values.Clear();
            _text.Clear();
            // Mission redaction, convoys and aircraft always use the live projection.
            _id = mover.Id;
            if (previous?._id != _id) previous = null;
            _complete = mover is TaskForce { Mission: null, Convoy: null };
            if (_complete)
            {
                Capture((TaskForce)mover);
                if (previous?._complete == true && _values.SequenceEqual(previous._values) &&
                    _text.SequenceEqual(previous._text))
                    return _json = previous._json;
            }
            return _json = GuestProjection.Describe(mover, previous?._json);
        }
    }
}
