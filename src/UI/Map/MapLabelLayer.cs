using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework Q4.5) The groups' names on the map: the game's TextBlocks in its MapUnits template, restyled in place
    // (MapLabelLook) and given a transform, so a name moves with its symbol to the pixel at no cost of ours, keeps its clicks (select, right-click,
    // double-click) and shows just what the game's shows; the command flag (CommandMarkerLayer) a child of the same template's grid, before the name.
    // Nothing goes wrong worse than a name in the old look if the template ever changes.
    // (The label overlap solution removed: it moved names far from their places, Amsterdam into Italy) No label is moved apart any more:
    // each name stands over its own symbol (MapLabelPlacer's home), whatever it overlaps, and the bases', towns', sectors' and ports' flag rows'
    // labels stand where their own layers put them. What is left here:
    // - a name stood again only when its box changes: found (its real size measured), renamed, a flag put before it or taken off, the label size
    //   changed, the names faded out or back in by the zoom (MapLabelFade: a faded name takes no room, its flag alone stands over the symbol);
    // - every UpdateSeconds a few compares a group: gone, renamed, a contact fading (its tint);
    // - a new group's name found through its item's container only (ItemContainerGenerator), the same frames it appears.
    // A frame in between reads the scale and the clock: no allocation, no tree walked.
    internal sealed class MapLabelLayer
    {
        private const double MetresPerDegree = 111319.49079327358;
        public const float UpdateSeconds = 0.5f;

        internal sealed class GroupLabel
        {
            public Mover Mover;
            public GroupOfUnits Group;
            public TextBlock Text;
            public string Name, FlightTip;
            public bool Ours;
            public int Step;
            public readonly TranslateTransform Move = new TranslateTransform();
            public MapLabelPlacer.Label Label;
            public double TextW, TextH;
            public string MeasuredName;
            public double MeasuredW, MeasuredH;
            public float MeasuredAt;
            public Grid Host;
            // Our own child of the template's grid, made when wanted: the flag's host.
            public Canvas Over;
            public FrameworkElement Flag;
            public TranslateTransform FlagMove;
            public double FlagW, FlagH;
        }

        private readonly CampaignSim _sim;
        private readonly MapMirror _mirror;
        private readonly CommandMarkerLayer _flags;
        private readonly List<GroupLabel> _groups = new List<GroupLabel>();
        private readonly Dictionary<Mover, GroupLabel> _byMover = new Dictionary<Mover, GroupLabel>();
        private readonly List<GroupLabel> _pending = new List<GroupLabel>();
        private readonly Dictionary<int, GroupLabel> _byId = new Dictionary<int, GroupLabel>();
        private ItemsControl _units;
        private int _added = -1;
        // What the names were last stood for: the names shown at this zoom, the flags shown, the label size (-1: not yet).
        private bool _namesShown, _flagsShown;
        private float _factor = -1, _nextUpdate, _nextLook;

        public MapLabelLayer(CampaignSim sim, MapMirror mirror, CommandMarkerLayer flags) => (_sim, _mirror, _flags) = (sim, mirror, flags);

        // Asked by CommandMarkerLayer: the name its flag goes before, or null (no symbol: its flag stands alone).
        public GroupLabel LabelOf(int moverId) => _byId.TryGetValue(moverId, out GroupLabel label) && label.Text != null ? label : null;

        public void Detach()
        {
            _units = null;
            _groups.Clear();
            _byMover.Clear();
            _byId.Clear();
            _pending.Clear();
            (_added, _factor) = (-1, -1);
        }

        // The map, set before Frame (kept here so the frame's call makes no closure).
        public MapBase Map { get; set; }

        // Each frame: the scale, the label size and the clock read; every name stood again when what it shows changed; the compares every
        // UpdateSeconds. New names looked for at once (only while any is waiting).
        public void Frame()
        {
            MapBase map = Map;
            if (map == null)
                return;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_mirror.GroupsAdded != _added)
                NoteAdded();
            double ppd = Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree;
            bool names = MapLabelFade.Opacity(ppd) > 0, flags = CommandMarkers.Opacity(ppd) > 0;
            float factor = MapLabels.Factor;
            if (names != _namesShown || flags != _flagsShown || factor != _factor)
                StandAll(names, flags, factor);
            if (_pending.Count > 0 && (now >= _nextLook || _units != null))
                LookForNames(map, now);
            if (now < _nextUpdate)
                return;
            _nextUpdate = now + UpdateSeconds;
            Compare();
        }

        private void NoteAdded()
        {
            _added = _mirror.GroupsAdded;
            foreach (KeyValuePair<Mover, GroupOfUnits> group in _mirror.Groups)
            {
                if (_byMover.TryGetValue(group.Key, out GroupLabel known))
                {
                    if (known.Group == group.Value)
                        continue;
                    Forget(known);
                    _groups.Remove(known);
                }
                var label = new GroupLabel { Mover = group.Key, Group = group.Value, Ours = _sim.State.IsPlayerSide(group.Key.SideId) };
                _byMover[group.Key] = label;
                _byId[group.Key.Id] = label;
                _pending.Add(label);
            }
        }

        // The MapUnits list on the map: one walk of its tree, the once; then each new group's item by its container, a few elements deep.
        private void LookForNames(MapBase map, float now)
        {
            _nextLook = now + UpdateSeconds;
            FindUnits(map);
            if (_units == null)
                return;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                GroupLabel label = _pending[i];
                if (_mirror.GroupOf(label.Mover) != label.Group)
                {
                    _pending.RemoveAt(i);
                    Forget(label);
                    continue;
                }
                if (!(_units.ItemContainerGenerator.ContainerFromItem(label.Group) is DependencyObject item) || !Bind(label, item))
                    continue;
                _pending.RemoveAt(i);
                _groups.Add(label);
                // (Stood this frame, its real size known: never a frame across its own symbol.)
                if (_factor >= 0)
                    Stand(label);
            }
        }

        private void FindUnits(MapBase map)
        {
            object source = SeaPower.Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault()?.MapUnits;
            if (_units != null && ReferenceEquals(_units.ItemsSource, source))
                return;
            _units = null;
            var stack = new Stack<DependencyObject>();
            stack.Push(map);
            while (stack.Count > 0)
            {
                DependencyObject at = stack.Pop();
                if (at is ItemsControl items && ReferenceEquals(items.ItemsSource, source))
                {
                    _units = items;
                    return;
                }
                if (at is UIElement element && !element.IsHitTestVisible)
                    continue;
                int count = VisualTreeHelper.GetChildrenCount(at);
                for (int i = 0; i < count; i++)
                    if (VisualTreeHelper.GetChild(at, i) is DependencyObject child)
                        stack.Push(child);
            }
        }

        // Its text in its item (made a frame or two after the group): restyled, and the label made.
        private bool Bind(GroupLabel label, DependencyObject item)
        {
            TextBlock text = MapLabelLook.FindName(item, label.Group, label.Group.Name);
            if (text == null || !(VisualTreeHelper.GetParent(text) is Grid host))
                return false;
            (label.Text, label.Host, label.Name) = (text, host, label.Group.Name);
            label.Step = _mirror.FadeStep(label.Mover);
            MapLabelLook.Restyle(text, label.Ours, label.Step, label.Move);
            text.FontSize = (float)(MapLabelSet.GroupSize * MapLabels.Factor);
            label.Label = MapLabelSet.Group(0, 0, 0, 0);
            Tip(label);
            return true;
        }

        // ((1.0.3, C5: the full name in the tooltip) A flight shown by its squadron's name: the full name and number in its
        // label's tooltip ("Kamchatka Interceptor Regiment 1"); any other none (an enemy's under its callsign or "Unknown aircraft" gives nothing
        // away). Set when its text is found or renamed only, never a frame.
        private void Tip(GroupLabel label)
        {
            string shown = label.Group.Name, squadron = FlightLabels.Label(_sim.State, label.Mover);
            label.FlightTip = FlightLabels.Full(_sim.State, label.Mover);
            label.Text.ToolTip = squadron != null && shown != null && shown.StartsWith(squadron, StringComparison.Ordinal) ? label.FlightTip : null;
        }

        private void Forget(GroupLabel label)
        {
            if (_byMover.TryGetValue(label.Mover, out GroupLabel kept) && kept == label)
                _byMover.Remove(label.Mover);
            if (_byId.TryGetValue(label.Mover.Id, out kept) && kept == label)
                _byId.Remove(label.Mover.Id);
            _flags.LetGo(label);
        }

        // Every name for what the zoom and the label size show.
        private void StandAll(bool names, bool flags, float factor)
        {
            long start = MapPerf.Start();
            bool sized = factor != _factor;
            (_namesShown, _flagsShown, _factor) = (names, flags, factor);
            foreach (GroupLabel label in _groups)
            {
                if (sized)
                    label.Text.FontSize = (float)(MapLabelSet.GroupSize * factor);
                Stand(label);
            }
            MapPerf.Add("tick labels stood", start);
        }

        // Its name and flag over its symbol: sized for what shows (a faded name takes no room), at home. Nothing to show: back where the
        // game's template has it.
        private void Stand(GroupLabel label)
        {
            if (!_namesShown && (label.Flag == null || !_flagsShown))
            {
                (label.Move.X, label.Move.Y) = (0, -20);
                return;
            }
            Measure(label);
            MapLabelPlacer.AtHome(label.Label);
            MapLabelLook.Stand(label.Move, label.FlagMove, label.Label, label.TextW, label.TextH, label.Flag != null ? label.FlagW : 0, label.Flag != null ? label.FlagH : 0);
        }

        private void Measure(GroupLabel label)
        {
            float factor = MapLabels.Factor;
            string name = label.Group.Name;
            // (Asked of Noesis only for a new text or size.)
            if (_namesShown && (label.MeasuredAt != factor || !ReferenceEquals(label.MeasuredName, name)))
            {
                label.Text.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                var estimate = MapLabelSet.TextSize(name, MapLabelSet.GroupSize * factor);
                bool real = label.Text.DesiredSize.Width > 0;
                (label.MeasuredW, label.MeasuredH) = (real ? label.Text.DesiredSize.Width : estimate.W, real ? label.Text.DesiredSize.Height : estimate.H);
                (label.MeasuredAt, label.MeasuredName) = (real ? factor : -1, name);
            }
            (label.TextW, label.TextH) = _namesShown ? (label.MeasuredW, label.MeasuredH) : (0, 0);
            (label.Label.W, label.Label.H) = MapLabelSet.GroupBox(label.TextW, label.TextH, label.Flag != null ? label.FlagW : 0, label.Flag != null ? label.FlagH : 0);
        }

        // Our host in the template's grid: of no size, at the top of the symbol's column, on top of the transparent square that takes the clicks.
        public Canvas OverOf(GroupLabel label)
        {
            if (label.Over == null)
            {
                label.Over = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                label.Host.Children.Add(label.Over);
            }
            return label.Over;
        }

        // Called by CommandMarkerLayer: `flag` (null: none) goes before this group's name.
        public void SetFlag(GroupLabel label, FrameworkElement flag, TranslateTransform move, double w, double h)
        {
            (label.Flag, label.FlagMove, label.FlagW, label.FlagH) = (flag, move, w, h);
            if (label.Label != null && _factor >= 0)
                Stand(label);
        }

        // What changed since: a group gone or renamed, a contact faded. Nothing has: a few compares a group.
        private void Compare()
        {
            for (int i = _groups.Count - 1; i >= 0; i--)
            {
                GroupLabel label = _groups[i];
                if (_mirror.GroupOf(label.Mover) != label.Group)
                {
                    _groups.RemoveAt(i);
                    Forget(label);
                    continue;
                }
                int step = _mirror.FadeStep(label.Mover);
                if (step != label.Step)
                {
                    label.Step = step;
                    MapLabelLook.Tint(label.Text, label.Ours, step);
                }
                if (!ReferenceEquals(label.Name, label.Group.Name) && label.Name != label.Group.Name)
                {
                    label.Name = label.Group.Name;
                    Tip(label);
                    Stand(label);
                }
                else if (_sim.GuestView && label.Mover is Flight && label.FlightTip != FlightLabels.Full(_sim.State, label.Mover))
                    Tip(label);
            }
        }
    }
}
