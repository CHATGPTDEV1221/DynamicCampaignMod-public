using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Also remember older receipts after newer orders. Eviction never permits replay:
    // CampaignLink retains the highest request number for the life of this session.
    internal sealed class CommandReceipts
    {
        private readonly Dictionary<long, (string Request, MapReply Reply)> _recent = new();
        private readonly Queue<long> _order = new();

        public MapReply Lookup(MapRequest request) =>
            _recent.TryGetValue(request.Number, out var r) && r.Request == GuestProjection.Pack(request) ? r.Reply : null;

        public void Remember(MapRequest request, MapReply reply)
        {
            if (_order.Count >= 64) _recent.Remove(_order.Dequeue());
            _order.Enqueue(request.Number);
            _recent.Add(request.Number, (GuestProjection.Pack(request), reply));
        }
    }

    // Accepted commands become visible only when the matching authoritative frame
    // arrives. A lost reply triggers resync, never an automatic second purchase.
    internal sealed class PendingCommands
    {
        internal const string Unconfirmed = "Confirmation lost. Check the refreshed campaign before retrying.";
        private sealed class Item
        {
            public MapRequest Request;
            public MapReply Reply;
            public long Sent;
            public long Recovery;
        }
        private readonly Dictionary<long, Item> _items = new();
        private readonly HashSet<string> _exclusive = new();
        private readonly List<long> _finished = new();
        internal readonly OrderFeedback Feedback = new();

        internal bool Tracked(long number) => _items.ContainsKey(number);
        internal bool EditingDeployment
        {
            get
            {
                foreach (var item in _items.Values)
                    if (item.Request.ChangesDeployment) return true;
                return false;
            }
        }
        public bool Blocked(string key) => key != null && _exclusive.Contains(key);
        // Bound a burst even when the local writer can send faster than the
        // other computer can poll. Leave both queues space for control packets.
        internal bool AtCapacity => _items.Count >= OutboundQueue.MaxCount - 2 * OutboundQueue.ReservedSlots;
        public bool Track(MapRequest request, long now)
        {
            if (AtCapacity || _items.ContainsKey(request.Number) || Blocked(request.Exclusive)) return false;
            if (request.Exclusive != null) _exclusive.Add(request.Exclusive);
            _items.Add(request.Number, new Item { Request = request, Sent = now });
            Feedback.Sent(request);
            return true;
        }
        public bool Receive(MapReply reply)
        {
            if (!_items.TryGetValue(reply.Number, out var item) || item.Request.Session != reply.Session ||
                item.Reply != null) return false;
            item.Reply = reply;
            if (reply.Refresh && item.Recovery == 0) { item.Recovery = -1; return true; }
            return false;
        }

        public void BindRecovery(long sync)
        {
            foreach (var item in _items.Values)
                if (item.Recovery != 0) item.Recovery = sync;
        }

        // Only called for the picture actually displayed, never merely decoded.
        public bool Tick(MapFrame frame, long now, long appliedSync, Action<string> report)
        {
            if (_items.Count == 0 || frame == null) return false;
            bool resync = false;
            _finished.Clear();
            foreach (var pair in _items)
            {
                var item = pair.Value;
                if (frame.Session != item.Request.Session ||
                    item.Recovery == 0 && item.Reply != null && frame.Revision >= item.Reply.Revision ||
                    item.Recovery > 0 && appliedSync >= item.Recovery &&
                        (item.Reply == null || frame.Revision >= item.Reply.Revision)) _finished.Add(pair.Key);
                else if (item.Recovery == 0 && now - item.Sent >= 8000)
                {
                    item.Recovery = -1;
                    resync = true;
                }
            }
            foreach (long id in _finished)
            {
                if (!_items.TryGetValue(id, out var item)) continue;
                _items.Remove(id);
                if (item.Request.Exclusive != null) _exclusive.Remove(item.Request.Exclusive);
                string error = frame.Session != item.Request.Session || item.Reply == null
                    ? Unconfirmed : item.Reply.Error;
                item.Request.Result = item.Reply;
                Feedback.Complete(item.Request, error == Unconfirmed ? null : item.Reply);
                try { report?.Invoke(error ?? (item.Reply?.SavePending == true ? SharedRecovery.SavePending : null)); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { MissedNotice(item); }
                Notify(item, error, frame.Session == item.Request.Session && item.Reply?.Stale == true);
            }
            return resync;
        }
        private void MissedNotice(Item item) =>
            Feedback.Refused($"#{item.Request.Number} · Could not update the order panel. Check the current map before retrying.");

        private void Notify(Item item, string error, bool stale)
        {
            // The outcome is already recorded and the lock released. A
            // window closing during its callback cannot undo other receipts.
            try
            {
                if (stale && item.Request.Stale != null) item.Request.Stale();
                else item.Request.Completed?.Invoke(error);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { MissedNotice(item); }
        }

        public void Clear()
        {
            var items = new List<Item>(_items.Values);
            _items.Clear();
            _exclusive.Clear();
            foreach (var item in items)
            {
                Feedback.Complete(item.Request, null);
                Notify(item, Unconfirmed, false);
            }
        }
    }
}
