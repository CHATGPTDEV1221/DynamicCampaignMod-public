using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // One instance per link and one per guest seat. Keep only read-only
    // notices here. Decisions and clock holds always use the current map.
    internal sealed class SharedPapers
    {
        internal const int Limit = MapBriefing.SharedReports;

        internal sealed class Pending<T>
        {
            private readonly Func<T, int> _id;
            private readonly Queue<T> _items = new();
            private readonly HashSet<int> _waiting = new();
            private long _since;

            internal Pending(Func<T, int> id) => _id = id;
            internal T First => Count == 0 ? default : _items.Peek();
            internal int Count => _items.Count;
            internal IEnumerable<T> Waiting => _items;

            internal void Add(T item)
            {
                int id = _id(item);
                if (id <= 0 || !_waiting.Add(id)) return;
                if (Count == Limit) Finish(_id(First));
                _items.Enqueue(item);
            }

            internal void Finish(int id)
            {
                if (!_waiting.Remove(id)) return;
                if (_id(First) == id)
                {
                    _items.Dequeue();
                    _since = 0;
                    return;
                }
                // History can be opened in a different order. Preserve the
                // first item's display proof and every other item's order.
                for (int i = Count; i > 0; --i)
                {
                    T item = _items.Dequeue();
                    if (_id(item) != id) _items.Enqueue(item);
                }
            }

            // Only a proof for a revision that carried this very item counts.
            // A newer live prompt can interrupt delivery of an older copy.
            internal T Publish(T current, long revision)
            {
                if (Count == 0) return current;
                int live = _id(current);
                if (live > 0 && live != _id(First))
                {
                    _since = 0;
                    return current;
                }
                if (_since == 0) _since = revision;
                return First;
            }

            internal void Confirm(long revision)
            {
                if (_since > 0 && revision >= _since) Finish(_id(First));
            }

            internal void Clear()
            {
                _items.Clear();
                _waiting.Clear();
                _since = 0;
            }
        }

        internal readonly Pending<OrderOutcome> Outcomes = new(p => p?.Id ?? 0);
        internal readonly Pending<Award> Awards = new(p => p?.Id ?? 0);
        internal readonly Pending<int> Reports = new(id => id);

        private static bool Available(CampaignState state, int id)
        {
            if (id <= 0) return false;
            int remaining = Limit;
            for (int i = state.Reports.Count - 1; i >= 0 && remaining > 0; i--)
            {
                var report = state.Reports[i];
                if (!state.IsPlayerSide(report.PlayerSideId)) continue;
                if (report.EngagementId == id) return true;
                remaining--;
            }
            return false;
        }

        internal void Publish(CampaignState state, MapPrompts prompts, long revision)
        {
            while (Outcomes.First != null && !state.IsPlayerSide(Outcomes.First.SideId))
                Outcomes.Finish(Outcomes.First.Id);
            while (Reports.Count > 0 && !Available(state, Reports.First)) Reports.Finish(Reports.First);
            prompts.Outcome = Outcomes.Publish(prompts.Outcome, revision);
            prompts.Award = Awards.Publish(prompts.Award, revision);
            if (Reports.Count > 0) prompts.Report = Reports.Publish(0, revision);
            // A victory can arrive before the host opens the decisive report.
            // Carry the outstanding IDs from the visible archive in order,
            // even while an earlier report is waiting for display proof.
            prompts.FinalReports = null;
            if (state.Decided && state.Reports.Count > 0)
            {
                var waiting = new HashSet<int>(Reports.Waiting);
                if (prompts.Report > 0) waiting.Add(prompts.Report);
                var final = new List<int>();
                int remaining = Limit;
                for (int i = state.Reports.Count - 1; i >= 0 && remaining > 0; --i)
                {
                    var report = state.Reports[i];
                    if (!state.IsPlayerSide(report.PlayerSideId)) continue;
                    remaining--;
                    if (report.EngagementId > 0 && (!report.Seen || waiting.Contains(report.EngagementId)))
                        final.Add(report.EngagementId);
                }
                if (final.Count > 0) { final.Reverse(); prompts.FinalReports = final.ToArray(); }
            }
        }

        internal void Confirm(long revision)
        {
            Outcomes.Confirm(revision);
            Awards.Confirm(revision);
            Reports.Confirm(revision);
        }

        private readonly HashSet<(string Kind, int Id)> _received = new();
        private readonly Queue<(string Kind, int Id)> _recent = new();

        private bool New(string kind, int id)
        {
            if (id <= 0 || !_received.Add((kind, id))) return false;
            _recent.Enqueue((kind, id));
            if (_recent.Count > Limit * 3) _received.Remove(_recent.Dequeue());
            return true;
        }

        internal void MarkReportRead(int id)
        {
            New("report", id);
            Reports.Finish(id);
        }

        internal void Receive(CampaignState state, MapPrompts prompts)
        {
            if (prompts.Outcome is OrderOutcome outcome && state.IsPlayerSide(outcome.SideId) &&
                New("result", outcome.Id)) Outcomes.Add(outcome);
            if (prompts.Award is Award award && New("award", award.Id)) Awards.Add(award);
            if (state.Decided && prompts.FinalReports != null)
                foreach (int id in prompts.FinalReports)
                    if (Available(state, id) && New("report", id)) Reports.Add(id);
            if (Available(state, prompts.Report) && New("report", prompts.Report)) Reports.Add(prompts.Report);
        }

        internal void Clear()
        {
            Outcomes.Clear();
            Awards.Clear();
            Reports.Clear();
            _received.Clear();
            _recent.Clear();
        }
    }
}
