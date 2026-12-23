using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Lives with the seat so a tactical transition can replace the map without
    // throwing away drafts. No automatic replay after an uncertain result.
    internal sealed class GuestRenames
    {
        internal sealed class Draft
        {
            public int Id;
            public string Original, Text, Sent;
            public long Due;
            public bool Review;
            public Action<string> Done;
        }

        private readonly Dictionary<int, Draft> _pending = new();

        internal bool Editing(int id) => _pending.ContainsKey(id);
        internal Draft Review => _pending.Count == 0 ? null : _pending.Values.FirstOrDefault(d => d.Review);

        internal void Queue(TaskForce group, string text, Action<string> done)
        {
            if (!_pending.TryGetValue(group.Id, out var draft))
                _pending[group.Id] = draft = new Draft { Id = group.Id, Original = group.Name };
            draft.Text = text ?? "";
            draft.Due = MapClient.Milliseconds() + 450;
            draft.Done = done;
        }

        internal void Resolve(Draft draft, string displayedName, bool useDraft)
        {
            if (!draft.Review || !_pending.TryGetValue(draft.Id, out var current) || draft != current) return;
            if (useDraft)
            {
                draft.Original = displayedName;
                draft.Due = 0;
                draft.Review = false;
            }
            else
            {
                _pending.Remove(draft.Id);
                draft.Done?.Invoke("Kept the host's name.");
            }
        }

        internal void Flush(CampaignSim sim, long now)
        {
            var seat = sim.RemoteSeat;
            if (_pending.Count == 0 || !sim.GuestView || seat == null || !seat.InputReady ||
                seat.Frame.Phase != "Map" || sim.State.PendingEngagement != null || sim.State.PendingMerge != null) return;
            foreach (var draft in _pending.Values.ToArray())
            {
                if (draft.Review || draft.Sent != null || now < draft.Due) continue;
                var group = DecisionGuard.RenameGroup(sim.State, draft.Id);
                if (group == null)
                {
                    _pending.Remove(draft.Id);
                    draft.Done?.Invoke("This group is no longer available.");
                    continue;
                }
                if (group.Name != draft.Original)
                {
                    draft.Review = true;
                    continue;
                }
                string sent = draft.Sent = draft.Text;
                void Complete(string error, bool stale = false)
                {
                    if (!_pending.TryGetValue(draft.Id, out var active) || active != draft || draft.Sent != sent) return;
                    draft.Sent = null;
                    if (stale || error == PendingCommands.Unconfirmed || error == DecisionGuard.Conflict ||
                        error != null && draft.Text != sent)
                    {
                        draft.Review = true;
                        return;
                    }
                    if (error == null && draft.Text != sent)
                    {
                        draft.Original = sent.Trim();
                        return;
                    }
                    _pending.Remove(draft.Id);
                    draft.Done?.Invoke(error);
                }
                string denied = sim.Decide(new Decision { Kind = "rename", Id = draft.Id, Text = sent,
                    Expected = DecisionGuard.Stamp(draft.Original) }, error => Complete(error), () => Complete(null, stale: true));
                if (denied != null && draft.Sent != null)
                {
                    draft.Sent = null;
                    draft.Due = now + 450;
                }
            }
        }

        internal void Detach()
        {
            foreach (var draft in _pending.Values) draft.Done = null;
        }

        internal void Clear() => _pending.Clear();
    }
}
