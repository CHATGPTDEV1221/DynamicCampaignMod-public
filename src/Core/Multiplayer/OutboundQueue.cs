using System;
using System.Collections.Generic;
using System.Threading;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The writer owns the in-flight packet. Only the unsent tail can be
    // superseded, and only by a complete verified picture from its own phase.
    internal sealed class OutboundQueue
    {
        internal const int MaxCount = 64, MaxBytes = 16 * MapTransport.Limit;
        internal const int ReservedSlots = 8;
        private const int ReservedBytes = 2 * MapTransport.Limit;
        internal const long FailureMs = 15000;
        private sealed class Item
        {
            internal long Since;
            internal string Session;
            internal int Phase;
            internal long Revision;
            internal MapMessage Message;
            internal byte[] Payload;
            internal int Bytes => Payload?.Length ?? MapTransport.Limit;
        }

        private readonly LinkedList<Item> _items = new();
        private long? _sending;
        private int _bytes;
        private bool _closed;
        internal int Count { get { lock (_items) return _items.Count; } }
        internal int Bytes { get { lock (_items) return _bytes; } }
        // The game thread is the sole producer. Leave room for a maximum
        // sized envelope plus control traffic before accepting more work.
        internal bool HasRoom
        {
            get
            {
                lock (_items) return !_closed && _items.Count < MaxCount - ReservedSlots &&
                    _bytes <= MaxBytes - ReservedBytes - MapTransport.Limit;
            }
        }
        private long AgeUnsafe(long now) => now - (_sending ?? _items.First?.Value.Since ?? now);
        internal long Age(long now) { lock (_items) return AgeUnsafe(now); }

        internal bool Add(MapMessage message, long now)
        {
            lock (_items)
            {
                if (_closed || AgeUnsafe(now) >= FailureMs) return false;
                var frame = message.Frame;
                var tail = _items.Last?.Value;
                bool ordinary = frame != null && message.SyncId == 0 && message.Baseline != null;
                bool replace = ordinary && tail?.Session != null && tail.Session == frame.Session &&
                    tail.Phase == frame.PhaseId && tail.Revision < frame.Revision &&
                    (_items.Count >= 4 || AgeUnsafe(now) >= 600);
                if (replace)
                {
                    var full = message.Baseline;
                    message = new MapMessage { Frame = full, Layers = full.Layers, Fronts = full.Fronts, Digest = message.Digest };
                }
                var next = new Item { Since = replace ? tail.Since : now };
                if (ordinary)
                {
                    next.Session = frame.Session;
                    next.Phase = frame.PhaseId;
                    next.Revision = frame.Revision;
                }
                // Avoid serializing on the game thread in the normal empty-queue
                // case. Charge the full maximum for that one deferred packet.
                if (_items.Count == 0) next.Message = message;
                else next.Payload = MapTransport.Encode(message);
                int bytes = _bytes + next.Bytes - (replace ? tail.Bytes : 0);
                int count = _items.Count + (replace ? 0 : 1);
                bool background = ordinary && message.Previous != 0;
                if (count > MaxCount || bytes > MaxBytes ||
                    background && (count > MaxCount - ReservedSlots || bytes > MaxBytes - ReservedBytes)) return false;
                if (replace) _items.RemoveLast();
                _items.AddLast(next);
                _bytes = bytes;
                Monitor.Pulse(_items);
                return true;
            }
        }

        internal byte[] Take(int waitMs)
        {
            Item item;
            lock (_items)
            {
                if (!_closed && _items.Count == 0) Monitor.Wait(_items, waitMs);
                if (_closed || _items.Count == 0) return null;
                item = _items.First.Value;
                _items.RemoveFirst();
                _bytes -= item.Bytes;
                _sending = item.Since;
            }
            return item.Payload ?? MapTransport.Encode(item.Message);
        }

        internal void Written() { lock (_items) _sending = null; }
        internal void Close()
        {
            lock (_items)
            {
                _closed = true;
                _items.Clear();
                _bytes = 0;
                Monitor.PulseAll(_items);
            }
        }
    }
}
