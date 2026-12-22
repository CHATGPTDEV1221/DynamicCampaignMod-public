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
        private sealed class Item
        {
            public MapRequest Request;
            public MapReply Reply;
            public long Sent;
            public bool Uncertain;
        }
        private readonly Dictionary<long, Item> _items = new();
        private readonly HashSet<string> _exclusive = new();
        private readonly List<long> _finished = new();

        public bool Blocked(string key) => key != null && _exclusive.Contains(key);
        public bool Track(MapRequest request, long now)
        {
            if (_items.Count >= 128 || _items.ContainsKey(request.Number) || Blocked(request.Exclusive)) return false;
            if (request.Exclusive != null) _exclusive.Add(request.Exclusive);
            _items.Add(request.Number, new Item { Request = request, Sent = now });
            return true;
        }
        public void Receive(MapReply reply)
        {
            if (_items.TryGetValue(reply.Number, out var item) && item.Request.Session == reply.Session)
                item.Reply ??= reply;
        }
        public bool Tick(MapFrame frame, long now, bool refreshed, Action<string> report)
        {
            if (_items.Count == 0 || frame == null) return false;
            bool resync = false;
            _finished.Clear();
            foreach (var pair in _items)
            {
                var item = pair.Value;
                if (frame.Session != item.Request.Session || item.Reply != null && frame.Revision >= item.Reply.Revision ||
                    item.Uncertain && refreshed) _finished.Add(pair.Key);
                else if (!item.Uncertain && now - item.Sent >= 8000)
                {
                    item.Uncertain = true;
                    resync = true;
                }
            }
            foreach (long id in _finished)
            {
                var item = _items[id];
                _items.Remove(id);
                if (item.Request.Exclusive != null) _exclusive.Remove(item.Request.Exclusive);
                string error = frame.Session != item.Request.Session || item.Reply == null
                    ? "Confirmation lost. Check the refreshed campaign before retrying." : item.Reply.Error;
                report(error);
                item.Request.Completed?.Invoke(error);
            }
            return resync;
        }
        public void Clear()
        {
            var items = new List<Item>(_items.Values);
            _items.Clear();
            _exclusive.Clear();
            foreach (var item in items) item.Request.Completed?.Invoke("Campaign disconnected. Check the campaign before retrying.");
        }
    }
}
