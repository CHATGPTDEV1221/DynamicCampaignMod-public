using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework O1, the cone) The player's datums under the fog (Core/Intel/ContactMarkers.Datums: enemy groups one of our
    // radars sees only beyond its firm band): for each, a thin small-dotted line from where the sensor was at the sweep along its bearing out
    // to its firm-band edge ("the horizon"), and from there a wedge out to its reach (the fog's edge), in the hostile contact colour, faint;
    // the group is somewhere in it. Its label at the wedge's middle, "Unknown aircraft (datum)" / "Unknown surface contact (datum)": nothing
    // else of it (no symbol, name, count). Anchored where each was taken until the next sweep moves it. Kept minimal: O3 (fading with age)
    // and O6 (the INTEL layer) restyle it. Hidden under the deployment scene, as the other overlays.
    // (Rework O2)The same layer draws the ESM cones (from the listener, no firm band: the wedge alone, its apex at the listener,
    // "Unknown emitter (ESM)") and the reveals enemy fire gave (a submarine's launch point as a ring, "Missile launch point (datum)"; a surface
    // group's bearing as a cone from the struck base, "Missile shooter's bearing (datum)"), these fading out over their 6 h (Fade).
    // (Rework O5)And the graded reports' areas (a ring round where a report puts an enemy group, "Reported surface group (C3)"),
    // fading out over their 12 h (IntelReports.AreaHours); checked each frame on their count and a fade tick, as the reveals.
    internal sealed class DatumLayer
    {
        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private int _revision = -1, _reveals = -1, _areas = -1, _shape, _count = -1;
        private long _fade = -1, _areaFade = -1;
        private readonly List<Core.State.Contact> _datums = new List<Core.State.Contact>();
        // The wedges that follow their sensor between sweeps: how many, where each is drawn from, and the real time
        // of the next look.
        private const double FollowSeconds = 0.5;
        // ((1.0.4) How far under a base's centre its "Landing reported" label sits, px: clear of the base's symbol and its name plate.)
        private const float BaseReportDropPx = 20;
        private int _followed;
        private long _nextFollow;
        private readonly List<GeoPoint> _apexes = new List<GeoPoint>();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        public DatumLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        // ((Rework O6: the MAP flyout's INTEL toggles) Which kinds are drawn: radar datums with the shooters' bearings and launch
        // points (ShowDatums), ESM cones (ShowEsm), the reports' areas (ShowAreas). Set each frame by CampaignUI from the options; a change redraws
        // (it is part of what Refresh compares: one more integer).
        public bool ShowDatums { get; set; } = true;
        public bool ShowEsm { get; set; } = true;
        public bool ShowAreas { get; set; } = true;
        private int _kinds = -1;

        private bool Shows(DatumKind kind) => kind == DatumKind.Esm ? ShowEsm : kind == DatumKind.Report ? ShowAreas : ShowDatums;

        // ((Globe map, package 4; label overlap: an order fix only) The base markers' layer (CampaignUI: BaseLayer.Panel):
        // the callouts' panel goes in right under it, so an ESM contact's callout lies under a base's name, not over it; ((package
        // 4) only the callouts: the wedges' lines stay last, over everything, as before). UnderBases off, or no base layer (a campaign whose game
        // markers could not be taken off): the callouts last with the wedges, as before.
        internal const bool UnderBases = true;
        public System.Func<UIElement> Under { get; set; }
        private double _calloutsPpd = double.NaN, _calloutsFade = 1;
        private bool _calloutsApart;

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            var elements = Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements;
            UIElement under = UnderBases ? Under?.Invoke() : null;
            int index = under != null ? elements.IndexOf(under) : -1;
            _calloutsApart = index >= 0;
            if (_calloutsApart)
                elements.Insert(index, _panel);
            else
                _root.Children.Add(_panel);
            elements.Add(_root);
            Plugin.Log.LogInfo($"Datums: callouts {(index >= 0 ? "under the base markers' layer" : UnderBases ? "last (no base markers' layer found)" : "last (UnderBases off)")}, wedges last.");
            (_calloutsPpd, _calloutsFade) = (double.NaN, 1);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
            {
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
                // ((Package 4)The callouts' panel, when it stands on its own under the bases.)
                if (_panel != null && _calloutsApart)
                    Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_panel);
            }
            _root = null;
            _revision = _reveals = _areas = _count = -1;
            _fade = _areaFade = -1;
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            Visibility shown = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                // ((Globe map, package 3) Its lines on the globe looked at again: shown or hidden with the root.)
                GlobeLines.Restyle(GlobeLines.Intel);
            }
            // (Redrawn only when a datum changed: they change at a sweep. ((Rework O2, performance) Checked each frame on three
            // integers, nothing built: the sweep's count (Detection.Revision), the reveals' number (one may come between sweeps) and, while any
            // is shown, the game time in tenths of a reveal's hours (its fade).)
            MapBase map = _panel.ParentMap;
            if (map == null)
                return;
            // ((Globe map, package 4: contact labels fading when zoomed out) The callouts on the base and group names' band
            // (Core/Data/MapLabelFade: whole from 24 px a degree, gone by 16), set only when the scale changes; the wedges stay.)
            double ppd = map.ViewTransform.Scale * 111319.49079327358;
            if (ppd != _calloutsPpd)
            {
                _calloutsPpd = ppd;
                _calloutsFade = Core.Data.MapLabelFade.Opacity(ppd);
                _panel.Opacity = (float)_calloutsFade;
            }
            // ((Package 4)Hidden with the layer too, now that it may stand apart from the root.)
            Visibility callouts = _calloutsFade > 0 && !Hidden ? Visibility.Visible : Visibility.Collapsed;
            if (_panel.Visibility != callouts)
                _panel.Visibility = callouts;
            SideIntel intel = _sim.State.IntelOf(_sim.State.PlayerSideId);
            int revision = _sim.GuestView ? _sim.GuestIntelRevision : _sim.Detection.Revision, reveals = intel.Reveals.Count, areas = intel.ReportAreas.Count;
            long tenth = reveals > 0 ? _sim.State.Now.Ticks / (long)(System.TimeSpan.TicksPerHour * Reveals.KeepHours / 10) : 0;
            long areaTenth = areas > 0 ? _sim.State.Now.Ticks / (long)(System.TimeSpan.TicksPerHour * IntelReports.AreaHours / 10) : 0;
            int kinds = (ShowDatums ? 1 : 0) | (ShowEsm ? 2 : 0) | (ShowAreas ? 4 : 0);
            bool swept = !(revision == _revision && reveals == _reveals && tenth == _fade && areas == _areas && areaTenth == _areaFade && kinds == _kinds);
            // ((The cones were not updated fast enough: for fast moving aircraft they were completely disconnected) Between two
            // sweeps a radar's or an ESM's wedge follows its sensor (ContactMarkers.DatumApex): looked at only while a wedge has a sensor at sea
            // or in the air (_followed), at most every FollowSeconds of real time, and drawn again only once an apex has moved a hundredth of
            // a degree (the shape below). With none, as before: three integers a frame, nothing built.
            if (!swept && (_followed == 0 || _clock.ElapsedMilliseconds < _nextFollow))
                return;
            _nextFollow = _clock.ElapsedMilliseconds + (long)(FollowSeconds * 1000);
            // ((Rework O6) A toggle flipped: drawn again whatever the shape.)
            if (kinds != _kinds)
                _count = -1;
            _kinds = kinds;
            _revision = revision;
            _reveals = reveals;
            _fade = tenth;
            _areas = areas;
            _areaFade = areaTenth;
            // ((Perf) Into the layer's own list, kept: nothing allocated at a sweep that moved nothing.) (Between sweeps the
            // list as the last sweep left it: only its apexes are looked at again.)
            List<Core.State.Contact> datums = swept ? ContactMarkers.Datums(_sim.State, _datums) : _datums;
            // (And only when what is drawn differs: a sweep at fast forward that moved nothing (the wedges' anchors and axes to a hundredth of
            // a degree, their kinds, radii, fades) keeps the geometry.)
            int shape = datums.Count, followed = 0;
            _apexes.Clear();
            foreach (Core.State.Contact d in datums)
            {
                GeoPoint apex = ContactMarkers.DatumApex(_sim.State, d);
                _apexes.Add(apex);
                // (Only a sensor still at sea or in the air is followed: one gone (a flight landed) leaves its wedge where it was
                // taken, and nothing to look at between sweeps.)
                if (d.DatumSensorId != 0 && (d.DatumOf == DatumKind.Radar || d.DatumOf == DatumKind.Esm) && _sim.State.Mover(d.DatumSensorId) != null)
                    followed++;
                shape = unchecked(shape * 31 + d.MoverId * 7 + (int)d.DatumOf + (int)(apex.Lat * 100) * 13 + (int)(apex.Lon * 100) * 17
                                  + (int)(d.DatumBearingDeg * 100) * 19 + (int)(d.DatumOuterNm * 10) * 23 + (int)(Fade(d) * 10) * 29);
                shape = unchecked(shape * 31 + (int)d.Kind * 7 + (int)(d.DatumInnerNm * 10) * 13 +
                    (int)(d.DatumHalfAngleDeg * 100) * 17 + (int)(d.Position.Lat * 100) * 19 + (int)(d.Position.Lon * 100));
            }
            _followed = followed;
            if (shape == _shape && datums.Count == _count)
                return;
            _shape = shape;
            _count = datums.Count;
            // ((Globe map, package 3) The old lines out of their globe group first (GlobeLines.LetGo).)
            GlobeLines.LetGo(_lines);
            _lines.Children.Clear();
            _panel.Children.Clear();
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            // ((1.0.4: no ring, the base marked) A landing report that names a
            // base draws no ring: its label alone under the base's symbol, the freshest report of a base only (ContactMarkers.BaseReportsShown).
            HashSet<Core.State.Contact> atBases = ContactMarkers.BaseReportsShown(datums);
            for (int i = 0; i < datums.Count; i++)
            {
                Core.State.Contact datum = datums[i];
                // ((Rework O6) Its kind's INTEL toggle off: not drawn.)
                if (!Shows(datum.DatumOf))
                    continue;
                if (datum.DatumOf == DatumKind.Report && datum.ReportBaseId != null)
                {
                    if (atBases != null && atBases.Contains(datum))
                    {
                        var ink = new SolidColorBrush(Color.FromArgb((byte)(230 * Fade(datum)), hostile.R, hostile.G, hostile.B));
                        var plate = new Border
                        {
                            Background = new SolidColorBrush(Color.FromArgb(160, 0x10, 0x14, 0x18)),
                            CornerRadius = new CornerRadius(2),
                            Padding = new Thickness(4, 0, 4, 1),
                            // (Centred on the base, pushed down by half its top margin: under the base's symbol and name, not behind them.)
                            Margin = new Thickness(0, BaseReportDropPx * 2, 0, 0),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            IsHitTestVisible = false,
                            Child = MapLabels.Sized(new TextBlock { Text = ContactMarkers.DatumName(datum), Foreground = ink }, 11),
                        };
                        MapPanel.SetLocation(plate, GameGeo.Location(datum.Position));
                        _panel.Children.Add(plate);
                    }
                    continue;
                }
                // ((Rework O2)An ESM cone and a shooter's bearing start at their apex (no firm band: no dotted line); a launch
                // point is a ring round it; a reveal fades out over its hours (Fade). The same colours and strokes as O1's wedge.)
                double fade = Fade(datum);
                var line = new SolidColorBrush(Color.FromArgb((byte)(150 * fade), hostile.R, hostile.G, hostile.B));
                var edge = new SolidColorBrush(Color.FromArgb((byte)(170 * fade), hostile.R, hostile.G, hostile.B));
                // (From where its sensor is now: _apexes, gathered with the shape above.)
                var (from, inner) = ContactMarkers.DatumLine(datum, _apexes[i]);
                if (!datum.IsCircle && datum.DatumInnerNm > 0)
                    Add(map, new BakedLine
                    {
                        Stroke = line, StrokeThickness = 1f, StrokeDashArray = "1,3", IsHitTestVisible = false,
                        Locations = new List<GeoPosition> { GameGeo.PositionAlong(from, from), GameGeo.PositionAlong(from, inner) },
                    });
                Add(map, new BakedLine
                {
                    Stroke = edge, StrokeThickness = 1.2f, IsHitTestVisible = false,
                    Locations = ContactMarkers.DatumOutline(datum, apex: _apexes[i]).Select(p => GameGeo.PositionAlong(from, p)).ToList(),
                });
                var label = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(160, 0x10, 0x14, 0x18)),
                    CornerRadius = new CornerRadius(2),
                    Padding = new Thickness(4, 0, 4, 1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    Child = MapLabels.Sized(new TextBlock { Text = ContactMarkers.DatumName(datum), Foreground = edge }, 11),
                };
                MapPanel.SetLocation(label, GameGeo.Location(ContactMarkers.DatumLabel(datum, _apexes[i])));
                _panel.Children.Add(label);
            }
        }

        // (Rework O2) How strongly a datum is drawn: a reveal by its age (Reveals.Visibility, at least a fifth while kept), the rest fully.
        // ((Rework O5) A report's area by its own hours, IntelReports.Visibility.)
        private double Fade(Core.State.Contact datum) =>
            datum.DatumOf == DatumKind.LaunchPoint || datum.DatumOf == DatumKind.ShooterBearing ? System.Math.Max(0.2, Reveals.Visibility(datum, _sim.State.Now))
            : datum.DatumOf == DatumKind.Report ? System.Math.Max(0.2, IntelReports.Visibility(datum, _sim.State.Now)) : 1;

        // ((Globe map, package 3) On the globe the game's own lines (GlobeLines' "intel" group: rendered again at a redraw only; the
        // lines taken off leave it as they leave the tree).)
        private void Add(MapBase map, BakedLine drawn)
        {
            MapBinding.Bind(drawn);
            drawn.GlobeGroup = GlobeLines.Intel;
            drawn.ParentMap = map;
            _lines.Children.Add(drawn);
        }
    }
}
