using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Viewer
{
    public sealed partial class GuestBattleViewer : IBattlePlot
    {
        private sealed class Radar
        {
            public int Unit;
            public double Search, Defence;
        }

        private sealed class Plot
        {
            public int Band;
            public bool Done;
            public double X, Y, Span, CentreX, CentreY, Ring, Distance;
            public List<BattleViewer.Mark> Marks = new();
            public List<BattleViewer.Sector> Sectors;
            public List<BattleViewer.Track> Tracks = new();
            public List<Radar> Ranges = new();
        }

        // Remap only what the host can draw. No enemy row tags, off-screen
        // targets, unseen shooters or future salvo results cross the link.
        private static Plot CapturePlot(BattleViewerViewModel model)
        {
            var view = model.Viewer;
            var extent = view.PublicExtent();
            var centre = view.RingCentre();
            var plot = new Plot
            {
                Band = view.Index, Done = view.Current.Done, Distance = view.Current.Nm,
                CentreX = centre.X, CentreY = centre.Y, Ring = view.RingNm(), Sectors = view.Sectors(),
                X = extent.X, Y = extent.Y, Span = extent.Span
            };
            var visible = new Dictionary<int, int>();
            // Spread the default formation at the scale of the whole engagement.
            // Host panning, zooming and expanding a row cannot move this layout.
            foreach (var mark in view.PublicMarks(600 / Math.Max(1, extent.Span)))
            {
                int source = mark.LogId, unit = model.PublicUnit(source);
                visible[source] = unit;
                mark.LogId = unit;
                mark.Key = "u" + unit.ToString(CultureInfo.InvariantCulture);
                mark.Row = RowKey(model.PublicRow(mark.Row));
                mark.Units.Clear();
                mark.Units.Add(unit);
                if (mark.Known && mark.Kind != BattleUnitKind.Aircraft)
                {
                    var (radar, sam) = view.Ranges(source);
                    if (radar > 0 || sam > 0)
                        plot.Ranges.Add(new Radar { Unit = unit, Search = radar, Defence = sam });
                }
                if (!mark.Known) mark.Sam = mark.Helicopter = false;
                plot.Marks.Add(mark);
            }
            foreach (var track in view.Tracks())
            {
                if (track.Progress < 0 || track.Progress > 2.5 || !visible.TryGetValue(track.To, out int target)) continue;
                int from = -1;
                if (track.Unseen ? track.Compass < 0 : !visible.TryGetValue(track.From, out from)) continue;
                // FromX/Y are the coarse sector centre for an unseen launch.
                plot.Tracks.Add(new BattleViewer.Track
                {
                    Salvo = plot.Tracks.Count, To = target, From = from, Phase = track.Phase,
                    Unseen = track.Unseen, Compass = track.Compass, Ours = track.Ours,
                    FromX = track.Unseen ? track.FromX : 0, FromY = track.Unseen ? track.FromY : 0,
                    Progress = track.Progress, Stopped = track.Progress >= 1 && track.Stopped > 0 ? 1 : 0,
                    Hits = track.Progress >= 1 && track.Hits > 0 ? 1 : 0
                });
            }
            return plot;
        }

        private static string RowKey(int id) => id.ToString(CultureInfo.InvariantCulture);
        private readonly Dictionary<int, BattleViewer.Mark> _spots = new();
        private readonly Dictionary<int, Radar> _ranges = new();
        private readonly HashSet<int> _units = new();
        private readonly List<(BattleViewer.Mark Mark, Row Group, string Name)> _followers = new();
        private bool _autoZoom = true;
        private ViewerPlot _plot;
        internal bool AutoZoom
        {
            set => Set(ref _autoZoom, value, nameof(AutoOn));
        }
        public bool AutoOn => _autoZoom;

        internal void Attach(Canvas canvas, Func<FrameworkElement> icon = null)
        {
            if (canvas == null) return;
            _plot = new ViewerPlot(canvas, this, icon);
            Refresh();
        }

        private void IndexPlot()
        {
            _spots.Clear();
            _ranges.Clear();
            foreach (var mark in _picture.Plot.Marks) _spots[mark.LogId] = mark;
            foreach (var range in _picture.Plot.Ranges) _ranges[range.Unit] = range;
            _followers.Clear();
            foreach (var group in _picture.Rows)
                foreach (var row in group.Members)
                    if (_spots.TryGetValue(row.Unit, out var mark) && mark.Kind != BattleUnitKind.Aircraft &&
                        string.IsNullOrEmpty(mark.Label) && row.Card != null)
                        _followers.Add((mark, group, row.Card.Title));
        }

        private Plot Board => _picture.Plot;
        int IBattlePlot.Index => Board.Band;
        bool IBattlePlot.Done => Board.Done;
        double IBattlePlot.BandNm => Board.Distance;
        string IBattlePlot.SelectedRow => _selected > 0 ? RowKey(_selected) : null;
        (double X, double Y) IBattlePlot.RingCentre() => (Board.CentreX, Board.CentreY);
        double IBattlePlot.RingNm() => Board.Ring;
        List<BattleViewer.Sector> IBattlePlot.Sectors() => Board.Sectors;
        List<BattleViewer.Track> IBattlePlot.Tracks() => Board.Tracks;
        List<BattleViewer.Mark> IBattlePlot.Marks(double scale)
        {
            foreach (var (mark, group, name) in _followers)
                mark.Label = _selected == group.Key || _expanded.Contains(group.Key) ||
                    _selected < 0 && group.Members.Any(m => m.Key == _selected) ? name : "";
            return Board.Marks;
        }
        (double Radar, double Sam) IBattlePlot.Ranges(int id) =>
            _ranges.TryGetValue(id, out var value) ? (value.Search, value.Defence) : (0, 0);
        (double X, double Y)? IBattlePlot.Spot(int id, double scale) =>
            _spots.TryGetValue(id, out var mark) ? (mark.X, mark.Y) : null;

        (double X, double Y, double Span) IBattlePlot.Extent(double scale)
        {
            if (_selected != 0)
            {
                string row = _selected > 0 ? RowKey(_selected) :
                    _spots.TryGetValue(-_selected, out var one) ? one.Row : null;
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                foreach (var mark in Board.Marks)
                {
                    if (mark.Row != row) continue;
                    x0 = Math.Min(x0, mark.X);
                    x1 = Math.Max(x1, mark.X);
                    y0 = Math.Min(y0, mark.Y);
                    y1 = Math.Max(y1, mark.Y);
                }
                if (x0 <= x1)
                    return ((x0 + x1) / 2, (y0 + y1) / 2,
                        Math.Max(BattleViewer.MinViewNm, Math.Min(BattleViewer.MaxViewNm, 1.15 * Math.Max(x1 - x0, y1 - y0) + 2)));
            }
            return (Board.X, Board.Y, Board.Span);
        }

        HashSet<int> IBattlePlot.Selected() => _units;
        void IBattlePlot.ClearSelection() => Select(0);
        void IBattlePlot.Select(int id)
        {
            var parent = _picture.Rows.FirstOrDefault(r => r.Unit == id || r.Members.Any(m => m.Unit == id));
            if (parent != null) Select(parent.Members.Count == 0 ? parent.Key : -id);
        }

        void IBattlePlot.SelectRow(string row)
        {
            if (int.TryParse(row, NumberStyles.None, CultureInfo.InvariantCulture, out int key)) Select(key);
        }

        public override void Refresh() => _plot?.Draw(1);
    }
}
