using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Retain local descriptions only. A successful order must never dismiss
    // a refusal from another unit in the same receive batch.
    internal sealed class OrderFeedback
    {
        private readonly Queue<string> _issues = new();
        private readonly Dictionary<long, string> _pending = new();
        private int _older;
        internal int Outstanding => _pending.Count;
        internal int Issues => _older + _issues.Count;
        internal int IssueRevision { get; private set; }
        internal IEnumerable<string> Lines => _issues.Concat(_pending.Values.Select(v => v + " · Pending"));

        internal void Sent(MapRequest request)
        {
            int id = request.Action is "air-release" or "air-cancel" ? request.Index : request.Id;
            var label = request.Label ?? request.Action ?? "Order";
            _pending[request.Number] = $"#{request.Number} {label}" + (id > 0 ? $" · unit {id}" : "");
        }

        internal void Refused(string label)
        {
            if (_issues.Count == 24) { _older++; _issues.Dequeue(); }
            _issues.Enqueue(label);
            IssueRevision++;
        }

        internal void Complete(MapRequest request, MapReply result)
        {
            if (!_pending.TryGetValue(request.Number, out string label)) return;
            _pending.Remove(request.Number);
            if (result != null && result.Error == null)
            {
                if (result.SavePending) Refused(label + " · " + SharedRecovery.SavePending);
                return;
            }
            string state = result == null ? "Unknown outcome. Check the map before retrying." :
                result.Conflict || result.Stale ? "Changed. Review the current orders." : "Rejected. Review the unit.";
            Refused(label + " · " + state);
        }

        internal void Acknowledge() { _issues.Clear(); _older = 0; }
    }
}
