using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // Keep only the JSON quoting of long, immutable strings. A position is a
    // lookup hint, never proof of equality. Periodic full pictures replace
    // the guest's string objects even when their contents have not changed.
    internal sealed class FrameStrings
    {
        private readonly List<(string Text, string Quoted)> _values = new();
        private int _cursor, _remaining;

        public void Clear() => _values.Clear();

        public void Write(TextWriter destination, MapFrame frame)
        {
            _cursor = 0;
            _remaining = MapTransport.PayloadLimit;
            using (var writer = new Writer(destination, this))
                MapTransport.Serializer().Serialize(writer, frame);
            if (_cursor < _values.Count) _values.RemoveRange(_cursor, _values.Count - _cursor);
        }

        private string Quote(string text)
        {
            if (text == null || text.Length < 256 || text.Length > 131072 ||
                _cursor >= 512 || text.Length > _remaining) return null;

            // First sighting records just a reference. Only pay for an escaped
            // copy when the same value survives a frame. Bound retained UTF-16
            // units, including both the original and the escaped copy.
            var prior = _cursor < _values.Count ? _values[_cursor] : default;
            string quoted = text == prior.Text ? prior.Quoted ?? MapJson.Pack(text) : null;
            int size = text.Length + (quoted?.Length ?? 0);
            if (size > _remaining) return null;
            _remaining -= size;
            if (_cursor == _values.Count) _values.Add((text, quoted));
            else _values[_cursor] = (text, quoted);
            _cursor++;
            return quoted;
        }

        private sealed class Writer : JsonTextWriter
        {
            private readonly FrameStrings _cache;
            public Writer(TextWriter output, FrameStrings cache) : base(output) => _cache = cache;

            public override void WriteValue(string value)
            {
                string quoted = _cache.Quote(value);
                if (quoted == null) base.WriteValue(value);
                else WriteRawValue(quoted);
            }
        }
    }
}
