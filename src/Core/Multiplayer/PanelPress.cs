using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Multiplayer
{
    // The map sometimes consumes IMGUI's mouse events. A fallback click must
    // still start and end on the same visible control of the same panel.
    internal sealed class PanelPress
    {
        internal readonly struct Area
        {
            internal readonly float X, Y, Width, Height;
            internal Area(float x, float y, float width, float height) =>
                (X, Y, Width, Height) = (x, y, width, height);

            internal bool Hit(float x, float y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
            internal Area Clip(Area parent)
            {
                float left = Math.Max(X, parent.X), top = Math.Max(Y, parent.Y);
                return new Area(left, top, Math.Min(X + Width, parent.X + parent.Width) - left,
                    Math.Min(Y + Height, parent.Y + parent.Height) - top);
            }
        }

        private readonly List<(int Button, int Revision, Area Bounds)> _layout = new();
        private int _pressed, _version, _clicked, _frame;
        private float _x, _y;
        private object _context;
        private int _phase;

        internal int Count => _layout.Count;
        private int _closedAt = -1;
        internal bool Visible { get; private set; }
        internal int Generation { get; private set; }
        internal bool OwnsKeys(int frame) => Visible || frame == _closedAt;

        internal void Show(bool visible, int frame)
        {
            if (Visible == visible) return;
            Visible = visible;
            Generation++;
            if (!visible) _closedAt = frame;
            Reset();
        }

        // A release may reach the map after the same click hid the panel.
        internal bool Covers(int frame, Area area, float x, float y) =>
            OwnsKeys(frame) && area.Hit(x, y);

        internal void Reset()
        {
            _layout.Clear();
            _pressed = _clicked = 0;
            _context = null;
        }

        internal void Pointer(int frame, float x, float y, bool down, bool held, bool up)
        {
            if (down)
            {
                _pressed = _clicked = 0;
                foreach (var item in _layout)
                {
                    if (!item.Bounds.Hit(x, y)) continue;
                    _pressed = item.Button;
                    _version = item.Revision;
                    _x = x;
                    _y = y;
                }
            }
            if (_pressed == 0) return;
            if (!held && !up || Math.Abs(_x - x) > 6 || Math.Abs(_y - y) > 6) _pressed = 0;
            if (!up) return;
            foreach (var item in _layout)
                if (item.Button == _pressed && item.Revision == _version && item.Bounds.Hit(x, y))
                {
                    _clicked = _pressed;
                    _frame = frame;
                    break;
                }
            _pressed = 0;
        }

        internal void Begin(object context, int phase)
        {
            if (!ReferenceEquals(context, _context) || phase != _phase) Reset();
            _context = context;
            _phase = phase;
            _layout.Clear();
        }

        internal void Draw(int button, int version, Area area) => _layout.Add((button, version, area));

        internal void Clip(int start, Area viewport)
        {
            for (int i = start; i < _layout.Count; ++i)
            {
                var row = _layout[i];
                _layout[i] = (row.Button, row.Revision, row.Bounds.Clip(viewport));
            }
        }

        internal void End()
        {
            if (_pressed == 0) return;
            foreach (var row in _layout)
                if (row.Button == _pressed && row.Revision == _version && row.Bounds.Hit(_x, _y)) return;
            _pressed = 0;
        }

        internal bool Activate(int frame, int button, int version, Area drawn, float x, float y)
        {
            if (_clicked != button || frame != _frame || _version != version) return false;
            _clicked = 0;
            return drawn.Hit(x, y) && drawn.Hit(_x, _y);
        }
    }
}
