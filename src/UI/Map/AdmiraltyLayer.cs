using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // The Admiralty's orders on the campaign map (0.17): each order offered or under way that is about an area (the rough
    // area an intelligence report gives, a barrier, a blockaded port, a route to clear, a base to defend; an operation's
    // current phase, or its first while offered) as a circle in its category's colour (defensive blue, offensive red,
    // an operation amber) with its title above it, and an arrow along the enemy's believed course when the report gives one
    // (an hour's run and more, ArrowNm). A defence (0.18) is drawn round what it defends (a convoy to cover: with it,
    // as it sails; a base) and its reported threat apart, in red, with the enemy's course from it. The order in the
    // briefing window (Highlight) is drawn stronger and filled. Hidden while the deployment scene is up.
    // ((Rework G7) A strike under way says where it stands under its title; a land site, only while its order runs, has its type's symbol on the map's
    // enemy red and its name beside its ring. What is drawn: AdmiraltyMarks. With the order areas off (AreasOn) the rings and titles go, the sites' symbols and names stay.)
    internal sealed class AdmiraltyLayer
    {
        private const double ArrowNm = 60;
        private static readonly Color Threat = Color.FromArgb(255, 0xE0, 0x40, 0x40);
        // (The site's mark: the disc 23 across, the map's enemy red (a base's own), the glyph's 24 square drawn at 16, white; the name beside the ring.)
        private static readonly Brush SiteDisc = new SolidColorBrush(Color.FromArgb(255, 0xD2, 0x1A, 0x18)), SiteEdge = new SolidColorBrush(Color.FromArgb(255, 0x0E, 0x12, 0x16)),
            SiteGlyph = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0xFF, 0xFF)), SiteName = new SolidColorBrush(Color.FromArgb(255, 0xE2, 0xE6, 0xEA)), SiteType = new SolidColorBrush(Color.FromArgb(255, 0xB8, 0xBE, 0xC4)),
            SiteHalo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30)), ProgressInk = new SolidColorBrush(Color.FromArgb(255, 0xD7, 0xD7, 0xD7));
        // ((Rework G11, CSAR) The lifebuoy: the side's blue, smaller than a site's disc so that the 20 nm ring shows round it.)
        private static readonly Brush BuoyDisc = new SolidColorBrush(Color.FromArgb(255, 0x27, 0x7D, 0xCD));
        private const float BuoySize = 16;
        private const string BuoyPath = "M12,4 A8,8 0 1 1 11.99,4 M12,9 A3,3 0 1 1 11.99,9 M6.3,6.3 L9.9,9.9 M17.7,6.3 L14.1,9.9 M6.3,17.7 L9.9,14.1 M17.7,17.7 L14.1,14.1";
        private static Geometry _buoyGlyph;
        // ((Rework G11, Ivy Bells) A wave of cable with the tap on it.)
        private const string CablePath = "M3,13 C6,5 10,20 13,12 S19,9 21,11 M11,12.5 A1.5,1.5 0 1 1 10.99,12.5";
        private static Geometry _cableGlyph;
        // ((Rework G8) The SEAL insertion's spot: the dagger (LandSites.SealDaggerGlyph) in the tap's disc.)
        private static Geometry _daggerGlyph;
        // ((View 6) The team's watch: the map's intelligence blue at a ring's alpha, dashed, its fill about 5 %.)
        private static readonly Color Watch = Color.FromArgb(255, 0x8C, 0xD8, 0xFF);
        private const byte WatchFill = 13;
        private const string WatchDashes = "6,4";
        private const int WatchPoints = 72;
        private const float SiteSize = 23, SiteGlyphSize = 16, GlyphBox = 24, SiteStroke = 2.4f, SiteNameSize = 11.5f, SiteTypeSize = 9.5f, SiteGap = 5, SiteHaloPx = 3;
        private const int SiteSpacing = 40;
        // (A type's geometry parsed once.)
        private static readonly Dictionary<LandTargetKind, Geometry> Glyphs = new Dictionary<LandTargetKind, Geometry>();

        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel, _sites;
        private string _signature;
        private int _highlight;

        public AdmiraltyLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }
        // (The Options' Order areas: the rings and titles; a running site's symbol and name stay.)
        public bool AreasOn { get; set; } = true;

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _sites = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            _root.Children.Add(_sites);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _signature = null;
        }

        // The order (or operation) in the briefing window, drawn stronger; none: 0.
        public void Highlight(AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            int highlight = operation?.Id ?? order?.Id ?? 0;
            if (highlight == _highlight)
                return;
            _highlight = highlight;
            _signature = null;
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            Visibility shown = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                // ((Rework G8) The watch's dashed ring on the globe looked at again, shown or hidden with the layer, as DatumLayer's lines.)
                GlobeLines.Restyle(GlobeLines.Intel);
            }
            AdmiraltyMarks marks = AdmiraltyMarks.Of(_sim.Admiralty, _highlight, AreasOn);
            // A convoy to cover: its circle goes with it.
            GeoPoint CentreOf(AdmiraltyOrder order) =>
                order.Kind == OrderKind.CoverConvoy && _sim.State.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce convoy ? convoy.Position : order.Area;
            string signature = $"{_highlight}|{AreasOn}|" + string.Join(",", marks.Areas.Select(s =>
            {
                GeoPoint c = CentreOf(s.Order);
                return $"{s.Order.Id}:{s.Order.Status}:{c.Lat:0.00}:{c.Lon:0.00}:{s.Order.ThreatNm:0}:{s.Order.AreaNm:0}:{s.Order.AreaEastNm:0}:{s.Progress}";
            })) + "|" + string.Join(",", marks.Sites.Select(o => o.Id)) + "|" + string.Join(",", marks.Rescues.Select(o => o.Id)) + "|" + string.Join(",", marks.Cables.Select(o => o.Id))
                // ((Rework G8) A SEAL insertion's spot and target (its line rides on its area's progress above); the team's watch by its order and its end.)
                + "|" + string.Join(",", marks.Seals.Select(o => $"{o.Id}:{o.Status}")) + "|" + (marks.Watch != null ? $"{marks.Watch.OrderId}:{marks.Watch.Until.Ticks}:{marks.Watch.At.Lat:R}:{marks.Watch.At.Lon:R}:{marks.Watch.Title}" : "");
            MapBase map = _panel.ParentMap;
            if (signature == _signature || map == null)
                return;
            _signature = signature;
            // ((Rework G8) The watch's dashed ring is a globe line: out of its group before the canvas is cleared, GlobeLines.LetGo.)
            GlobeLines.LetGo(_lines);
            _lines.Children.Clear();
            _panel.Children.Clear();
            _sites.Children.Clear();
            foreach (AreaMark mark in marks.Areas)
            {
                AdmiraltyOrder order = mark.Order;
                Color colour = mark.Colour;
                GeoPoint centre = CentreOf(order);
                Circle(map, centre, order.AreaNm, colour, mark.Strong, mark.Title, mark.Strong ? 14 : 12, mark.Progress, order.AreaEastNm);
                // A defence's reported threat, apart (hostile red), with the enemy's believed course from it.
                bool threat = order.ThreatNm > 0;
                if (threat)
                    Circle(map, order.ThreatArea, order.ThreatNm, Threat, false, "Reported threat", 11, null);
                GeoPoint from = threat ? order.ThreatArea : centre;
                double radius = threat ? order.ThreatNm : order.AreaNm;
                if (order.CourseDeg is double reported)
                {
                    // (A defence's threat points at what it defends, where it is now: a convoy sails on, 0.21.1.)
                    double course = threat && (order.Kind == OrderKind.DefendBase || order.Kind == OrderKind.CoverConvoy)
                        ? GeoPoint.BearingDeg(order.ThreatArea, centre) : reported;
                    Color arrowColour = threat ? Threat : colour;
                    GeoPoint tip = GeoPoint.Offset(from, course, radius + ArrowNm);
                    var arrow = new MapPolyline
                    {
                        Stroke = new SolidColorBrush(Color.FromArgb(220, arrowColour.R, arrowColour.G, arrowColour.B)),
                        StrokeThickness = 2f,
                        IsHitTestVisible = false,
                        // ((Globe map, package 3) An array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
                        Locations = new[]
                        {
                            GameGeo.PositionAlong(from, from),
                            GameGeo.PositionAlong(from, tip),
                            GameGeo.PositionAlong(from, GeoPoint.Offset(tip, course + 150, ArrowNm * 0.3)),
                            GameGeo.PositionAlong(from, tip),
                            GameGeo.PositionAlong(from, GeoPoint.Offset(tip, course - 150, ArrowNm * 0.3)),
                        },
                    };
                    MapBinding.Bind(arrow);
                    arrow.ParentMap = map;
                    _lines.Children.Add(arrow);
                }
            }
            foreach (AdmiraltyOrder site in marks.Sites)
                Site(site);
            foreach (AdmiraltyOrder rescue in marks.Rescues)
                Lifebuoy(rescue);
            foreach (AdmiraltyOrder cable in marks.Cables)
                CableSymbol(cable);
            foreach (AdmiraltyOrder seal in marks.Seals)
            {
                if (seal.SiteName != null)
                    SiteSymbol(seal.StrikeTarget, seal.SealSiteAt, seal.SealSiteAt, SiteSize / 2 + 1, seal.SiteName, seal.SiteType);
                Dagger(seal.SealRing);
            }
            if (marks.Watch != null)
                WatchCircle(map, marks.Watch);
        }

        // ((Rework G8) The SEAL insertion's spot: the tap's disc, white dagger on the map's enemy red, at the ring off the beach.)
        private void Dagger(GeoPoint at)
        {
            _daggerGlyph ??= Geometry.Parse(LandSites.SealDaggerGlyph);
            var disc = new Grid { Width = BuoySize + 2, Height = BuoySize + 2, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(new Ellipse { Fill = SiteDisc, Stroke = SiteEdge, StrokeThickness = 1 });
            var box = new Grid { Width = GlyphBox, Height = GlyphBox };
            box.Children.Add(new Path { Data = _daggerGlyph, Stroke = SiteGlyph, StrokeThickness = SiteStroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            disc.Children.Add(new Viewbox { Width = BuoySize - 2, Height = BuoySize - 2, Child = box });
            MapPanel.SetLocation(disc, GameGeo.Location(at));
            _sites.Children.Add(disc);
        }

        // ((Rework G8) The team's watch: 100 nm round the spot, dashed in the intelligence blue (a globe line, as the satellite passes' edges), a faint
        // fill, the plate on its north point; the dagger stays at the spot. Made once as the watch starts (the signature), never redrawn on a pan or a zoom.)
        private void WatchCircle(MapBase map, WatchMark watch)
        {
            var fill = new MapEllipse
            {
                Fill = new SolidColorBrush(Color.FromArgb(WatchFill, Watch.R, Watch.G, Watch.B)),
                IsHitTestVisible = false,
                Center = GameGeo.Position(watch.At),
                SemiMajorAxis = (float)(watch.Nm / 60),
                SemiMinorAxis = GlobeMap.EastAxis(watch.Nm, watch.At.Lat),
            };
            MapBinding.Bind(fill);
            fill.ParentMap = map;
            _panel.Children.Add(fill);
            var points = new List<GeoPosition>(WatchPoints + 1);
            for (int i = 0; i <= WatchPoints; i++)
                points.Add(GameGeo.PositionAlong(watch.At, GeoPoint.Offset(watch.At, 360.0 * i / WatchPoints, watch.Nm)));
            var ring = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(225, Watch.R, Watch.G, Watch.B)), StrokeThickness = 2f, StrokeDashArray = WatchDashes, IsHitTestVisible = false, Locations = points };
            MapBinding.Bind(ring);
            ring.GlobeGroup = GlobeLines.Intel;
            ring.ParentMap = map;
            _lines.Children.Add(ring);
            Plate(watch.At, watch.Nm, Watch, watch.Title, FontWeight.SemiBold, 12, watch.Line);
            Dagger(watch.At);
        }

        // ((Rework G11, Ivy Bells) A cable tap's symbol, white on the map's enemy red, on the cable.)
        private void CableSymbol(AdmiraltyOrder order)
        {
            _cableGlyph ??= Geometry.Parse(CablePath);
            var disc = new Grid { Width = BuoySize + 2, Height = BuoySize + 2, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(new Ellipse { Fill = SiteDisc, Stroke = SiteEdge, StrokeThickness = 1 });
            var box = new Grid { Width = GlyphBox, Height = GlyphBox };
            box.Children.Add(new Path { Data = _cableGlyph, Stroke = SiteGlyph, StrokeThickness = 2.4f, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            disc.Children.Add(new Viewbox { Width = BuoySize - 2, Height = BuoySize - 2, Child = box });
            MapPanel.SetLocation(disc, GameGeo.Location(order.Area));
            _sites.Children.Add(disc);
        }

        // ((Rework G11, CSAR) A rescue's lifebuoy, white on the side's own blue, where the crews are.)
        private void Lifebuoy(AdmiraltyOrder order)
        {
            _buoyGlyph ??= Geometry.Parse(BuoyPath);
            var disc = new Grid { Width = BuoySize, Height = BuoySize, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(new Ellipse { Fill = BuoyDisc, Stroke = SiteEdge, StrokeThickness = 1 });
            var box = new Grid { Width = GlyphBox, Height = GlyphBox };
            box.Children.Add(new Path { Data = _buoyGlyph, Stroke = SiteGlyph, StrokeThickness = 2.2f, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            disc.Children.Add(new Viewbox { Width = BuoySize - 3, Height = BuoySize - 3, Child = box });
            MapPanel.SetLocation(disc, GameGeo.Location(order.Area));
            _sites.Children.Add(disc);
        }

        // A circle of `nm` round `centre` (semi-axes radii of arc on the globe, GlobeMap.EastAxis), its title above it (and a strike's progress line under its title).
        // ((Rework G10: a front is no point) `eastNm`, when given: its radius east and west, the ring round the stretch being fought.)
        private void Circle(MapBase map, GeoPoint centre, double nm, Color colour, bool strong, string title, float fontSize, string progress, double eastNm = 0)
        {
            var circle = new MapEllipse
            {
                Stroke = new SolidColorBrush(Color.FromArgb(strong ? (byte)255 : (byte)225, colour.R, colour.G, colour.B)),
                Fill = new SolidColorBrush(Color.FromArgb(strong ? (byte)50 : (byte)22, colour.R, colour.G, colour.B)),
                StrokeThickness = strong ? 3f : 2f,
                IsHitTestVisible = false,
                Center = GameGeo.Position(centre),
                SemiMajorAxis = (float)(nm / 60),
                SemiMinorAxis = GlobeMap.EastAxis((eastNm > 0 ? eastNm : nm), centre.Lat),
            };
            MapBinding.Bind(circle);
            circle.ParentMap = map;
            _panel.Children.Add(circle);
            Plate(centre, nm, colour, title, strong ? FontWeight.Bold : FontWeight.SemiBold, fontSize, progress);
        }

        // A ring's title plate, its foot on the ring's north point: the title in the ring's colour, the line under it (null: none) in the light grey.
        private void Plate(GeoPoint centre, double nm, Color colour, string title, FontWeight weight, float fontSize, string progress)
        {
            var words = new StackPanel { IsHitTestVisible = false };
            words.Children.Add(MapLabels.Sized(new TextBlock
            {
                Text = title,
                FontWeight = weight,
                Foreground = new SolidColorBrush(colour),
                HorizontalAlignment = HorizontalAlignment.Center,
            }, fontSize));
            if (progress != null)
                words.Children.Add(MapLabels.Sized(new TextBlock { Text = progress, Foreground = ProgressInk, HorizontalAlignment = HorizontalAlignment.Center }, 12));
            // (On a dark plate: a pale colour over the sea and the fog was hard to read, 0.21.)
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(190, 0x10, 0x14, 0x18)),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(5, 1, 5, 2),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                Child = words,
            };
            MapPanel.SetLocation(label, GameGeo.Location(GeoPoint.Offset(centre, 0, nm)));
            _panel.Children.Add(label);
        }

        // ((Rework G7) A land site's symbol, white on the map's enemy red, at its place; its name and type beside its ring, in a base's lettering.)
        private void Site(AdmiraltyOrder order) =>
            SiteSymbol(order.StrikeTarget, order.Area, GeoPoint.Offset(order.Area, 90, order.AreaEastNm > 0 ? order.AreaEastNm : order.AreaNm), SiteGap, order.SiteName, order.SiteType);

        // A land site's disc at `at`, its name and type at `nameAt` shifted `shift` px east. ((Rework G8) Also a SEAL insertion's target, beside its own disc: it has no ring.)
        private void SiteSymbol(LandTargetKind kind, GeoPoint at, GeoPoint nameAt, float shift, string name, string type)
        {
            if (!Glyphs.TryGetValue(kind, out Geometry glyph))
                Glyphs[kind] = glyph = Geometry.Parse(LandSites.Glyph(kind));
            var disc = new Grid { Width = SiteSize, Height = SiteSize, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(new Ellipse { Fill = SiteDisc, Stroke = SiteEdge, StrokeThickness = 1 });
            var box = new Grid { Width = GlyphBox, Height = GlyphBox };
            box.Children.Add(new Path { Data = glyph, Stroke = SiteGlyph, StrokeThickness = SiteStroke, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            disc.Children.Add(new Viewbox { Width = SiteGlyphSize, Height = SiteGlyphSize, Child = box });
            MapPanel.SetLocation(disc, GameGeo.Location(at));
            _sites.Children.Add(disc);
            var label = new StackPanel { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, RenderTransform = new TranslateTransform { X = shift } };
            label.Children.Add(Line(name, SiteNameSize, SiteName));
            label.Children.Add(Line(type, SiteTypeSize, SiteType));
            MapPanel.SetLocation(label, GameGeo.Location(nameAt));
            _sites.Children.Add(label);
        }

        private static TextBlock Line(string text, float size, Brush ink) => MapLabels.Sized(new TextBlock
        {
            Text = text.ToUpperInvariant(), FontWeight = FontWeight.Medium, CharacterSpacing = SiteSpacing, Foreground = ink, Stroke = SiteHalo, StrokeThickness = SiteHaloPx,
        }, size);
    }
}
