using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Generation distinguishes a replacement queue item even when an ID is reused.
    // Revision changes only for command-relevant edits, never for the countdown.
    internal struct FlightVersion : IEquatable<FlightVersion>
    {
        public int Generation, Revision;
        public bool Equals(FlightVersion other) => Generation == other.Generation && Revision == other.Revision;
    }

    internal sealed class FlightOrders
    {
        private sealed class Record
        {
            internal PendingFlight Flight;
            internal GroupMission Order;
            internal FlightVersion Version;
            internal string Terms;
        }

        private readonly Dictionary<int, Record> _seen = new();
        private int _sequence;

        internal static string Terms(CampaignState s, PendingFlight p) =>
            GuestProjection.Pack(new
            {
                p.Id, p.Callsign, p.Rebase, p.SquadronId, p.CarrierHullId, Base = s.Squadron(p.SquadronId)?.BaseId,
                p.UnitIni, p.LoadoutName, p.LaunchWhenReady, p.Order, p.OrderRelieved,
                p.ReadyAt, p.StationId, p.AlertLineId, p.FrontSupportId, p.Commanded,
                Alert = p.AlertLineId == 0 ? null : DecisionGuard.AlertTerms(s.AlertLines.FirstOrDefault(l => l.Id == p.AlertLineId)),
                Roster = p.Airframes.Select(a => a.Id)
            });

        internal Dictionary<int, FlightVersion> Capture(CampaignState s, List<PendingFlight> flights, Dictionary<int, bool> permitted)
        {
            var versions = new Dictionary<int, FlightVersion>(permitted.Count);
            foreach (var p in flights)
            {
                if (!permitted.ContainsKey(p.Id)) continue;
                string terms = Terms(s, p);
                if (!_seen.TryGetValue(p.Id, out var record) || record.Flight != p)
                {
                    _seen[p.Id] = record = new Record { Flight = p, Version = new FlightVersion { Generation = checked(++_sequence) } };
                }
                if (record.Terms != terms || record.Order != p.Order)
                {
                    record.Order = p.Order;
                    record.Terms = terms;
                    record.Version.Revision = checked(++_sequence);
                }
                versions.Add(p.Id, record.Version);
            }
            if (_seen.Count != versions.Count)
                foreach (int id in _seen.Keys.Where(k => !versions.ContainsKey(k)).ToArray()) _seen.Remove(id);
            return versions;
        }

        internal bool Matches(CampaignState state, PendingFlight p, int version) =>
            p != null && version > 0 && _seen.TryGetValue(p.Id, out var prior) && prior.Flight == p &&
            prior.Version.Revision == version && prior.Order == p.Order && prior.Terms == Terms(state, p);

        internal static bool SameRoster(PendingFlight a, PendingFlight b) =>
            a != null && b != null && a.Id == b.Id && a.SquadronId == b.SquadronId &&
            a.CarrierHullId == b.CarrierHullId && a.UnitIni == b.UnitIni && a.LoadoutName == b.LoadoutName &&
            a.Airframes.Count > 0 && a.Airframes.Select(x => x.Id).SequenceEqual(b.Airframes.Select(x => x.Id));

        internal static Flight Successor(CampaignState state, PendingFlight old)
        {
            if (old == null || old.Airframes.Count == 0) return null;
            Flight found = null;
            var ids = new HashSet<int>(old.Airframes.Select(x => x.Id));
            foreach (var f in state.Flights)
            {
                if (!state.IsPlayerSide(f.SideId) || f.UnitIni != old.UnitIni ||
                    !f.Airframes.Any(a => ids.Contains(a.Id))) continue;
                if (found != null || f.CarrierHullId != old.CarrierHullId || f.SquadronId != old.SquadronId ||
                    f.Airframes.Count != ids.Count || !ids.SetEquals(f.Airframes.Select(a => a.Id))) return null;
                found = f;
            }
            return found;
        }
    }
}
