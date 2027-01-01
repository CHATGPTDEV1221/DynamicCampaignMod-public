using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using HarmonyLib;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapLocation = MapControl.Location;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // Drawn over the map for the selected unit, as on the tactical map:
    // - a filled red square with its arrival time at each waypoint the player placed (automatic turn points
    //   of a sea route get none; the game's route line shows them), above the route line; drag one to move it
    //   (Draggable);
    // - for a flight, its bingo range: how far it can fly and still reach the field it will land on (its home
    //   base, or the field the player routed it to) with the reserve left. That area is an ellipse with the
    //   flight and the field as foci (a circle around the field while the flight is over it). Drawn as the
    //   in-battle map draws a selected unit's range (DataTemplate for RangeOnMapViewModel: a MapEllipse in
    //   UnitOnMapRangeColor, blue, UnitOnMapRangeThickness);
    // - for a task force (0.20: a 20 nm circle around the port to help the player), the circle it must
    //   hold in to take a port (Invasions.InvadeNm): round the port it is invading, bold in the mission areas' amber, with
    //   what is left to do beside it; and while it carries battalions, round every enemy port it could invade, green where
    //   it carries enough for that one (Invasions.Required), faint grey where not (ShowInvasion).
    internal sealed class WaypointLayer
    {
        private static readonly SolidColorBrush Red = new SolidColorBrush(Color.FromArgb(255, 225, 40, 40));
        private static readonly SolidColorBrush Outline = new SolidColorBrush(Color.FromArgb(255, 20, 20, 20));
        private static readonly SolidColorBrush LabelText = new SolidColorBrush(Color.FromArgb(255, 245, 245, 245));
        private static readonly SolidColorBrush LabelBack = new SolidColorBrush(Color.FromArgb(170, 20, 20, 20));
        private static readonly SolidColorBrush InvadeTarget = new SolidColorBrush(Color.FromArgb(230, 240, 160, 48));
        private static readonly SolidColorBrush InvadeEnough = new SolidColorBrush(Color.FromArgb(170, 120, 205, 120));
        private static readonly SolidColorBrush InvadeShort = new SolidColorBrush(Color.FromArgb(80, 175, 175, 175));

        private readonly CampaignSim _sim;
        private readonly Func<bool> _ordersAllowed;
        private MapPanel _layer;
        private MapEllipse _ring, _reach;
        private BakedLine _area, _reachShape;
        private GeoPoint? _areaShown;
        private double _areaShownNm;
        private MissionKind _areaShownKind;
        private bool _areaShownEditable;
        // (0.24) A drawn area: the corners shown (copied), the handles to drag them by, and the drag: the handle's number (-1: none),
        // whose area, the corners as dragged, where pressed, whether the mouse has moved far enough.
        private List<GeoPoint> _cornersShown;
        private readonly List<Rectangle> _handles = new List<Rectangle>();
        private int _handleDragging = -1;
        private Mover _handleOwner;
        private List<GeoPoint> _handleCorners;
        private Core.Multiplayer.PatrolEdit _edit;
        private bool _handleMoved;
        private int _areaPanel, _routePanel;
        private Point _handlePressed;
        private bool _wasPicking;
        // (Rework F0) The panel's draft area and the line to where a chosen mission goes, and what they show (redrawn only when it changes).
        private BakedLine _draftArea, _draftLine, _queuedLine;
        private readonly List<GeoPoint> _queuedPoints = new();
        private int _queueVersion = -1, _queueUnit;
        private GroupMission _draftShown;
        private GeoPoint? _lineFrom, _lineTo;
        private Flight _ringFlight;
        private GeoPoint? _ringField;
        private readonly List<(Rectangle Square, Border Label, TextBlock Text)> _markers = new List<(Rectangle, Border, TextBlock)>();
        // The invasion circles by base, made as first needed (a base's never moves), whether any is up, and the label by the
        // one invaded.
        private readonly Dictionary<string, MapEllipse> _invadeRings = new Dictionary<string, MapEllipse>();
        private bool _invadeShown;
        private Border _invadeLabel;
        private TextBlock _invadeText;
        // How far the mouse moves (screen pixels) before a press on a waypoint becomes a drag.
        private const double DragPixels = 4;
        // (0.25, audit F15) The drawn area's corner handles' z-order, above everything else of the layer (0): the waypoints' squares.
        private const int HandleZ = 1;
        // A waypoint this near a shown corner is on it (the round plots each corner as a waypoint: Missions.PatrolRound, Fly).
        private const double OnCornerNm = 0.1;

        // The group whose waypoints are shown and its waypoints (as the squares show them), and the drag: the square's
        // number (-1: none), the square, the waypoint itself, whether the flight was returning, where it was pressed,
        // whether the mouse has moved far enough.
        private Mover _mover;
        private readonly List<RoutePoint> _shown = new List<RoutePoint>();
        private Core.Multiplayer.ReviewedRoute _routeShown;
        private int _dragging = -1;
        private Rectangle _draggedSquare;
        private RoutePoint _draggedPoint;
        private bool _wasReturning, _moved;
        private Point _pressedAt;

        // `ordersAllowed`: whether the player may give orders now (not on the deployment screen).
        public WaypointLayer(CampaignSim sim, Func<bool> ordersAllowed)
        {
            _sim = sim;
            _ordersAllowed = ordersAllowed;
        }

        public void Attach()
        {
            // As the game's map templates do: each map element binds to the map it ends up in (MapBinding).
            // Hit-tested for the waypoint squares only (a panel without a background lets clicks through elsewhere).
            _layer = new MapPanel();
            MapBinding.Bind(_layer);
            // The in-battle colours, read by the game from Settings_UI_Tactical.ini (A,R,G,B; default blue).
            Color rangeColor = GameMapColors.UnitOnMapRange;
            float thickness = GameMapColors.UnitOnMapRangeThickness;
            _ring = new MapEllipse
            {
                Stroke = new SolidColorBrush(rangeColor.A > 0 ? rangeColor : Color.FromArgb(255, 50, 50, 192)),
                StrokeThickness = thickness > 0 ? thickness : 1,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            MapBinding.Bind(_ring);
            _layer.Children.Add(_ring);
            // A patrol's or hunt's area (Missions): the box it sails round, and a hunt's reach, faint.
            _area = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(150, 240, 160, 48)), StrokeThickness = 1.5f, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_area);
            _layer.Children.Add(_area);
            _reach = new MapEllipse { Stroke = new SolidColorBrush(Color.FromArgb(70, 240, 160, 48)), StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_reach);
            _layer.Children.Add(_reach);
            // (0.24) A drawn hunt's reach: the same faint line, round the area's edge.
            _reachShape = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(70, 240, 160, 48)), StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_reachShape);
            _layer.Children.Add(_reachShape);
            // (Rework F0: the preview on the campaign map itself) A mission chosen in the MISSION panel and not yet ordered: its
            // area placed (MissionPick.Draft) dashed in the areas' amber, and a dashed line from the group to where it would go (ShowDraft).
            _draftArea = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(220, 240, 160, 48)), StrokeThickness = 1.5f, StrokeDashArray = "5,3", IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_draftArea);
            _layer.Children.Add(_draftArea);
            _draftLine = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(200, 240, 160, 48)), StrokeThickness = 1.5f, StrokeDashArray = "3,3", IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_draftLine);
            _layer.Children.Add(_draftLine);
            if (_sim.GuestView)
            {
                _queuedLine = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(220, 72, 213, 240)),
                    StrokeThickness = 2, StrokeDashArray = "5,4", IsHitTestVisible = false, Visibility = Visibility.Collapsed,
                    GlobeGroup = GlobeLines.Waypoint, GlobeLayerOffset = 2 };
                MapBinding.Bind(_queuedLine);
                _layer.Children.Add(_queuedLine);
            }
            // ((Rework F1: drawn dashed on the map while the group is selected or its panel open) The selected group's commander's
            // "don't go past" area (Steering.Limit): dashed, in a muted red, apart from the areas' amber (ShowLimit).)
            _limit = new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(200, 225, 95, 85)), StrokeThickness = 1.5f, StrokeDashArray = "8,4", IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            MapBinding.Bind(_limit);
            _layer.Children.Add(_limit);
            // ((Globe map, package 3) On the globe the game's own lines, over its route lines (GlobeLines' "waypoint" group, layer
            // Interaction): handed over again when they change, on a drag's frames too (the player's own hand: nothing on a pan).)
            // (Two bytes over the typhoon stretches (ShowTyphoons: the group's own byte and one over), as on the
            // flat map, where the stretches lie under them.)
            foreach (BakedLine line in new[] { _area, _reachShape, _draftArea, _draftLine, _limit })
            {
                line.GlobeGroup = GlobeLines.Waypoint;
                line.GlobeLayerOffset = 2;
            }
            // In front of the map's units and route lines, so the squares cover the line.
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_layer);
        }

        public void Detach()
        {
            if (_layer != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_layer);
            _layer = null;
            _ring = null;
            _ringFlight = null;
            _ringField = null;
            EndDrag();
            EndHandleDrag();
            _handles.Clear();
            _handleOwner = null;
            _cornersShown = null;
            _reachShape = null;
            _draftArea = _draftLine = _queuedLine = null;
            _queueVersion = -1;
            _draftShown = null;
            _limit = null;
            _limitShown = null;
            _lineFrom = _lineTo = null;
            _markers.Clear();
            _typhoonLines.Clear();
            _shown.Clear();
            _routeShown = default;
            _mover = null;
            _areaShown = null;
            _invadeRings.Clear();
            _invadeShown = false;
            _invadeLabel = null;
            _invadeText = null;
        }

        // The campaign map control (once the layer is on it).
        public MapBase Map => _layer?.ParentMap;

        public void Show(Mover mover, DateTime now)
        {
            if (_layer == null)
                return;
            if (_ring.ParentMap == null && _layer.ParentMap != null)
                _ring.ParentMap = _layer.ParentMap;

            ShowWaypoints(mover, now);
            // The area being placed from the MISSION panel follows the mouse (MissionPick), else the group's own.
            ShowArea(MissionPick.Active ? MissionPick.Preview : mover?.Mission, MissionPick.Active ? null : mover);
            ShowInvasion(mover as TaskForce);
            _ringFlight = mover as Flight;
            // (0.24: a carrier flight's ring is to her place now.)
            _ringField = _ringFlight != null && _sim.State.Flights.Contains(_ringFlight) ? _sim.Air.DestinationOf(_ringFlight)?.Point : null;
            Follow();
        }

        // Every frame: keep the range ring on the moving flight, as the in-battle ring follows its unit, and a mission area
        // being placed on the mouse, as the game's tools draw (Show runs four times a second).
        public void Follow()
        {
            if (_ring == null)
                return;
            // (The frame a pick ends, the shown group's own area again.)
            bool picking = MissionPick.Active;
            if (picking || _wasPicking)
                ShowArea(picking ? MissionPick.Preview : _mover?.Mission, picking ? null : _mover);
            _wasPicking = picking;
            ShowDraft(picking);
            ShowLimit();
            Flight flight = _ringFlight;
            // Ellipse with foci at the flight and the field: the sum of the distances to them is the fuel left
            // above the reserve (2a), their distance apart is 2c.
            double a = flight == null ? 0 : (flight.FuelNm - AirOperations.ReserveNm(flight)) / 2;
            double c = flight == null || _ringField == null ? 0 : GeoPoint.DistanceNm(flight.Position, _ringField.Value) / 2;
            if (flight == null || _ringField == null || a <= c)
            {
                _ring.Visibility = Visibility.Collapsed;
                return;
            }
            double b = Math.Sqrt(a * a - c * c);
            GeoPoint from = flight.Position, to = _ringField.Value;
            double lat = (from.Lat + to.Lat) / 2;
            _ring.Center = GameGeo.Position(new GeoPoint(lat, (from.Lon + to.Lon) / 2));
            // MapEllipse, major axis along Heading: on the globe both semi-axes are radii of arc in degrees (GlobeMap.EastAxis).
            _ring.SemiMajorAxis = (float)(a / 60);
            _ring.SemiMinorAxis = GlobeMap.EastAxis(b, lat);
            _ring.Heading = (float)(c > 0.01 ? Bearing(from, to) : 0);
            _ring.Visibility = Visibility.Visible;
        }

        // The selected group's patrol or hunt area: the box round its point, as large as chosen, and for a hunt its reach
        // (Missions.AreaOf, ReachOf). None for the missions on another group (escort, cover; 0.20: follow, rendezvous, merge).
        // (0.24: custom patrol routes) A drawn area is shown as its polygon (a hunt's reach round its edge), the same
        // way; with its own group selected (`owner`) its corners carry handles to drag it by (Handles).
        private void ShowArea(GroupMission mission, Mover owner = null)
        {
            bool area = mission != null && (mission.Kind == MissionKind.Patrol || mission.Kind == MissionKind.Hunt || mission.Kind == MissionKind.Cap
                                            || mission.Kind == MissionKind.Search || mission.Kind == MissionKind.TankerStation);
            // (The group shown changed mid-drag, or the area gone: the drag is off.)
            if (_handleDragging >= 0 && (owner == null || owner != _handleOwner))
                EndHandleDrag();
            if (_handleDragging >= 0 && (!area || !_edit.Current(_sim, Game.Session.SharedCampaign.HostLink)))
            {
                EndHandleDrag();
                _areaShown = null;
                Game.Session.GameAlerts.Raise(Core.Multiplayer.PatrolEdit.Conflict);
            }
            // (A corner being dragged: its handle and the outline follow the mouse, not the mission.)
            if (_handleDragging >= 0)
                return;
            if (_area.ParentMap == null && _layer.ParentMap != null)
            {
                _area.ParentMap = _layer.ParentMap;
                _reach.ParentMap = _layer.ParentMap;
                _reachShape.ParentMap = _layer.ParentMap;
            }
            _area.Visibility = area ? Visibility.Visible : Visibility.Collapsed;
            // (0.22 R5) A tanker station's ring: the flights within Tankers.ServeNm of its point tank there.
            bool station = area && mission.Kind == MissionKind.TankerStation;
            bool drawn = area && mission.Area != null && mission.Area.Count >= 2;
            // ((Rework M1a) In Career, only one of the player's command: Sim/Career.Commands.)
            // ((Tutorial lessons, the lock in the UI) And opened by the lessons, the unit and moving waypoints: MayDrag's test, said nothing here.)
            bool editable = drawn && owner != null && DrawnAreas.Is(mission) && owner.Mission == mission && Career.MayOrder(_sim.State, owner)
                            && Lessons.Allows(_sim.State, Tutorial.LessonGates.Waypoint)
                            && OrdersMenu.CanTakeMission(_sim, owner);
            bool hunt = area && mission.Kind == MissionKind.Hunt;
            _reach.Visibility = area && !drawn && (hunt || station) ? Visibility.Visible : Visibility.Collapsed;
            _reachShape.Visibility = drawn && hunt && mission.Area.Count >= DrawnAreas.MinCorners ? Visibility.Visible : Visibility.Collapsed;
            if (!area)
            {
                _areaShown = null;
                _cornersShown = null;
                ShowHandles(null, owner);
                return;
            }
            if (_areaShown is GeoPoint shown && GeoPoint.DistanceNm(shown, mission.Point) < 0.01 && _areaShownNm == Missions.AreaOf(mission)
                && _areaShownKind == mission.Kind && _areaShownEditable == editable
                && (!editable || _edit?.Current(_sim, owner, Game.Session.SharedCampaign.HostLink) == true)
                && (drawn ? _cornersShown != null && SameCorners(_cornersShown, mission.Area) : _cornersShown == null))
                return;
            _areaShown = mission.Point;
            _areaShownNm = Missions.AreaOf(mission);
            _areaShownKind = mission.Kind;
            _areaShownEditable = editable;
            _cornersShown = drawn ? mission.Area.ToList() : null;
            if (drawn)
            {
                // The area's own corners, round and back to the first.
                OutlineOf(mission.Area);
                if (_reachShape.Visibility == Visibility.Visible)
                {
                    List<GeoPoint> reach = DrawnAreas.ReachOutline(mission.Area);
                    reach.Add(reach[0]);
                    _reachShape.Locations = reach.Select(c => GameGeo.PositionAlong(reach[0], c)).ToList();
                }
                ShowHandles(editable ? mission.Area : null, owner);
                return;
            }
            ShowHandles(null, owner);
            // As the corners are plotted (Missions.PatrolRound), counted on from the first (the date line).
            List<GeoPoint> corners = new[] { 0.0, 90, 180, 270, 0 }.Select(b => GeoPoint.Offset(mission.Point, b, Missions.AreaOf(mission) * Math.Sqrt(2))).ToList();
            _area.Locations = corners.Select(c => GameGeo.PositionAlong(corners[0], c)).ToList();
            _reach.Center = GameGeo.Position(mission.Point);
            _reach.SemiMajorAxis = (float)((station ? Tankers.ServeNm : Missions.ReachOf(mission)) / 60);
            _reach.SemiMinorAxis = GlobeMap.EastAxis((station ? Tankers.ServeNm : Missions.ReachOf(mission)), mission.Point.Lat);
        }

        // (Rework F0) The MISSION panel's mission chosen and not yet ordered, for the group shown: its placed area dashed (a box, a drawn
        // area, or a combat air patrol's or tanker station's orbit), and a dashed line from the group to the area's centre or to the choice's
        // place (MissionPick.Aim: the convoy, the base...). Nothing while an area is being placed (the pick's own outline follows the mouse).
        private void ShowQueuedOrders()
        {
            if (_queuedLine == null) return;
            if (_queuedLine.ParentMap == null && _layer.ParentMap != null) _queuedLine.ParentMap = _layer.ParentMap;
            var queue = _sim.RemoteSeat?.Routes;
            if (queue == null || _mover == null || queue.Count == 0)
            {
                _queueVersion = -1;
                _queuedLine.Visibility = Visibility.Collapsed;
                return;
            }
            if (_queueVersion == queue.Version && _queueUnit == _mover.Id) return;
            _queueVersion = queue.Version;
            _queueUnit = _mover.Id;
            queue.Preview(_mover, _queuedPoints);
            _queuedLine.Visibility = _queuedPoints.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_queuedPoints.Count > 1)
                _queuedLine.Locations = _queuedPoints.Select(p => GameGeo.PositionAlong(_queuedPoints[0], p)).ToList();
        }

        private void ShowDraft(bool picking)
        {
            ShowQueuedOrders();
            if (_draftArea == null || _layer == null)
                return;
            if (_draftArea.ParentMap == null && _layer.ParentMap != null)
            {
                _draftArea.ParentMap = _layer.ParentMap;
                _draftLine.ParentMap = _layer.ParentMap;
            }
            // ((1.0.4) Or a flight still on the ground the MISSION panel shows (its stand-in, Missions.Ground: nothing on the map to select), drawn
            // from its field or carrier.)
            Mover mover = MissionPick.DraftMover is Flight { OnGround: not null } draftGround ? draftGround
                : MissionPick.AimMover is Flight { OnGround: not null } aimGround ? aimGround : _mover;
            GroupMission draft = !picking && mover != null && ReferenceEquals(MissionPick.DraftMover, mover) ? MissionPick.Draft : null;
            GeoPoint? aim = draft != null ? draft.Point : !picking && mover != null && ReferenceEquals(MissionPick.AimMover, mover) ? MissionPick.Aim : null;
            if (draft == null)
            {
                _draftArea.Visibility = Visibility.Collapsed;
                _draftShown = null;
            }
            else if (!ReferenceEquals(draft, _draftShown))
            {
                _draftShown = draft;
                List<GeoPoint> outline = !DrawnAreas.Is(draft) && (draft.Kind == MissionKind.Cap || draft.Kind == MissionKind.TankerStation)
                    ? Enumerable.Range(0, 32).Select(i => GeoPoint.Offset(draft.Point, i * 360.0 / 32, Missions.CapOrbitNm)).ToList()
                    : MissionPreview.AreaOf(draft);
                outline.Add(outline[0]);
                _draftArea.Locations = outline.Select(c => GameGeo.PositionAlong(outline[0], c)).ToList();
                _draftArea.Visibility = Visibility.Visible;
            }
            if (aim == null)
            {
                _draftLine.Visibility = Visibility.Collapsed;
                _lineFrom = _lineTo = null;
                return;
            }
            // (Redrawn as the group moves, a mile at a time.)
            if (_lineTo is GeoPoint to && _lineFrom is GeoPoint from && GeoPoint.DistanceNm(to, aim.Value) < 0.1 && GeoPoint.DistanceNm(from, mover.Position) < 1
                && _draftLine.Visibility == Visibility.Visible)
                return;
            _lineFrom = mover.Position;
            _lineTo = aim;
            _draftLine.Locations = new[] { mover.Position, aim.Value }.Select(c => GameGeo.PositionAlong(mover.Position, c)).ToList();
            _draftLine.Visibility = Visibility.Visible;
        }

        // ((Rework F1) The commander's "don't go past" area of the group shown (selected: its MISSION panel follows the selection),
        // ours, dashed: CommandRules.LimitOf; drawn again only when it changes.)
        private BakedLine _limit;
        private List<GeoPoint> _limitShown;

        private void ShowLimit()
        {
            if (_limit == null || _layer == null)
                return;
            if (_limit.ParentMap == null && _layer.ParentMap != null)
                _limit.ParentMap = _layer.ParentMap;
            // (Not over a contact's deployment scene: a contact waiting, its screen is up.)
            List<GeoPoint> limit = _sim.State.PendingEngagement != null ? null : CommandRules.LimitOf(_sim.State, _mover);
            if (limit == null)
            {
                _limit.Visibility = Visibility.Collapsed;
                _limitShown = null;
                return;
            }
            if (ReferenceEquals(limit, _limitShown) && _limit.Visibility == Visibility.Visible)
                return;
            _limitShown = limit;
            List<GeoPoint> outline = limit.ToList();
            outline.Add(outline[0]);
            _limit.Locations = outline.Select(c => GameGeo.PositionAlong(outline[0], c)).ToList();
            _limit.Visibility = Visibility.Visible;
        }

        private static bool SameCorners(List<GeoPoint> a, List<GeoPoint> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Lat != b[i].Lat || a[i].Lon != b[i].Lon)
                    return false;
            return true;
        }

        // The area's outline: its corners, closed (counted on from the first: the date line).
        private void OutlineOf(List<GeoPoint> corners)
        {
            var closed = corners.ToList();
            closed.Add(corners[0]);
            _area.Locations = closed.Select(c => GameGeo.PositionAlong(closed[0], c)).ToList();
        }

        // --- Dragging the corners of a drawn area (0.24) ---------------------------------------------------------------

        // The handles at `corners` (none: all hidden). One handle per corner, made as first needed (an area has 12 at most).
        private void ShowHandles(List<GeoPoint> corners, Mover owner)
        {
            int count = corners?.Count ?? 0;
            while (_handles.Count < count)
                _handles.Add(CreateHandle(_handles.Count));
            for (int i = 0; i < _handles.Count; i++)
            {
                _handles[i].Visibility = i < count ? Visibility.Visible : Visibility.Collapsed;
                if (i < count)
                    MapPanel.SetLocation(_handles[i], GameGeo.Location(corners[i]));
            }
            _handleOwner = count > 0 ? owner : null;
            _edit = count > 0 ? new Core.Multiplayer.PatrolEdit(_sim, owner, Game.Session.SharedCampaign.HostLink) : null;
        }

        private Rectangle CreateHandle(int index)
        {
            var handle = new Rectangle
            {
                Width = 9,
                Height = 9,
                Fill = InvadeTarget,
                Stroke = Outline,
                StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Drag to change the area",
                Visibility = Visibility.Collapsed,
            };
            _layer.Children.Add(handle);
            // (0.25, audit F15) Above the waypoints' squares: a drawn area's round passes through its corners, each a waypoint whose
            // square sat on the corner's handle, and a square made after the handle (a longer course of another group selected
            // later) covered it. Dragging "the corner" then moved the waypoint, which ends the mission (Missions.Cancel), instead
            // of the area (Missions.Redraw), as the corner's tip promises.
            Panel.SetZIndex(handle, HandleZ);
            HandleDraggable(handle, index);
            return handle;
        }

        private GeoPoint? MouseGeo(MouseEventArgs args)
        {
            MapBase map = _layer?.ParentMap;
            if (map == null)
                return null;
            Point at = args.GetPosition(map);
            // ((Globe map, step 1: a total conversion, no more old map) Beside the globe the game gives the view's
            // centre: no point there, the drop refused (the release handlers abort on null). Always a point on the flat map.)
            if (!map.TryViewToGeoPosition(at, out _))
                return null;
            GeoPosition p = map.ViewToGeoPosition(at);
            return GameGeo.FromGame(p._latitude, p._longitude);
        }

        // ((Rework M1a) A drag only for one of the player's command: Sim/Career.Commands.) ((Tutorial lessons, the lock in the UI) And one the
        // lessons opened, with moving waypoints ("map.waypoint", lesson 4): else their line once, as the game's alert, on the press.)
        private bool MayDrag(Mover owner)
        {
            if (!Career.Commands(_sim.State, owner))
                return false;
            string locked = Lessons.RefusedMover(_sim.State, owner) ?? Lessons.Refused(_sim.State, Tutorial.LessonGates.Waypoint);
            if (locked == null)
                return true;
            Game.Session.GameAlerts.Raise(locked);
            return false;
        }

        // As a waypoint's square: dragged with the left button once the mouse has moved DragPixels, the handle and the outline follow
        // the mouse; on release the area is changed and the round plotted again (Missions.Redraw; refused, the area stays as it was).
        private void HandleDraggable(Rectangle handle, int index)
        {
            handle.MouseLeftButtonDown += (sender, args) =>
            {
                if (DrawingTools.InUse)
                    return;
                args.Handled = true;
                if (Game.Session.SharedCampaign.PanelHit) return;
                Mover owner = _handleOwner;
                if (owner == null || !_ordersAllowed() || !MayDrag(owner))
                    return;
                if (_edit?.Current(_sim, owner, Game.Session.SharedCampaign.HostLink) != true)
                {
                    Game.Session.GameAlerts.Raise(Core.Multiplayer.PatrolEdit.Conflict);
                    ShowArea(owner.Mission, owner);
                    return;
                }
                if (!DrawnAreas.Is(owner.Mission) || index >= _cornersShown.Count || !handle.CaptureMouse())
                    return;
                _areaPanel = Game.Session.SharedCampaign.PanelGeneration;
                _handleDragging = index;
                _handleCorners = _cornersShown.ToList();
                _handlePressed = args.GetPosition(null);
                _handleMoved = false;
            };
            handle.MouseMove += (sender, args) =>
            {
                if (_handleDragging != index)
                    return;
                args.Handled = true;
                Point now = args.GetPosition(null);
                if (!_handleMoved && Math.Abs(now.X - _handlePressed.X) + Math.Abs(now.Y - _handlePressed.Y) < DragPixels)
                    return;
                _handleMoved = true;
                if (!(MouseGeo(args) is GeoPoint at))
                    return;
                _handleCorners[index] = at;
                MapPanel.SetLocation(handle, GameGeo.Location(at));
                OutlineOf(_handleCorners);
            };
            handle.MouseLeftButtonUp += (sender, args) =>
            {
                bool dragged = _handleDragging == index && _handleMoved &&
                    _areaPanel == Game.Session.SharedCampaign.PanelGeneration && !Game.Session.SharedCampaign.PanelHit;
                Mover owner = _handleOwner;
                var edit = _edit;
                List<GeoPoint> corners = _handleCorners;
                GeoPoint? at = MouseGeo(args);
                EndHandleDrag();
                args.Handled = true;
                try
                {
                    if (dragged && at != null && owner != null && corners != null && _ordersAllowed() && _sim.State.PendingEngagement == null
                        && !Game.Session.SharedCampaign.Reserved(owner.Id))
                    {
                        corners[index] = at.Value;
                        string refused = edit.Apply(_sim, Game.Session.SharedCampaign.HostLink, corners);
                        if (refused != null)
                            Game.Session.GameAlerts.Raise(refused);
                        // ((Rework F1, the detach rule) Its area redrawn by the player: a task force under a commander is his now.)
                        else if (!_sim.GuestView && owner is TaskForce redrawn)
                            _sim.State.Command?.Detach(_sim.State, redrawn.Id);
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Changing the area of {owner?.Name}: {e}");
                }
                // Shown again as it is now (changed, or as it was).
                _areaShown = null;
                ShowArea(owner?.Mission, owner);
            };
            handle.LostMouseCapture += (sender, args) =>
            {
                if (_handleDragging != index)
                    return;
                Mover owner = _handleOwner;
                EndHandleDrag();
                _areaShown = null;
                ShowArea(owner?.Mission, owner);
            };
        }

        // No corner dragged any more; the handle lets the mouse go.
        private void EndHandleDrag()
        {
            int index = _handleDragging;
            _handleDragging = -1;
            _edit = null;
            _handleCorners = null;
            _handleMoved = false;
            if (index >= 0 && index < _handles.Count && _handles[index].IsMouseCaptured)
                _handles[index].ReleaseMouseCapture();
        }

        // The invasion circles for the selected task force (none selected, a convoy, or nothing to show: all hidden, and
        // the bases not even looked at again until there is). Four times a second, with Show: the label's hours run down.
        private void ShowInvasion(TaskForce taskForce)
        {
            GroupMission mission = taskForce?.Mission;
            string target = mission?.Kind == MissionKind.Invade ? mission.BaseId : null;
            int battalions = taskForce != null && taskForce.Convoy == null ? _sim.Invasions.Battalions(taskForce) : 0;
            if (target == null && battalions == 0)
            {
                if (_invadeShown)
                {
                    foreach (MapEllipse ring in _invadeRings.Values)
                        ring.Visibility = Visibility.Collapsed;
                    _invadeLabel.Visibility = Visibility.Collapsed;
                    _invadeShown = false;
                }
                return;
            }
            _invadeShown = true;
            foreach (BaseDefinition b in _sim.State.Definition.bases)
            {
                bool invading = b.id == target;
                _invadeRings.TryGetValue(b.id, out MapEllipse ring);
                if (!invading && (battalions == 0 || !_sim.Invasions.Invadable(b, taskForce.SideId)))
                {
                    if (ring != null)
                        ring.Visibility = Visibility.Collapsed;
                    continue;
                }
                ring ??= InvadeRing(b);
                Brush stroke = invading ? InvadeTarget : battalions >= _sim.Invasions.Required(taskForce.SideId, b) ? InvadeEnough : InvadeShort;
                if (ring.Stroke != stroke)
                {
                    ring.Stroke = stroke;
                    ring.StrokeThickness = invading ? 2 : 1.5f;
                }
                ring.Visibility = Visibility.Visible;
            }

            // By the port invaded, on its circle's north edge: "Invade Sasebo · ours 13:00Z (2 h 30 min)", "· within reach", "· 140 nm out".
            BaseDefinition port = target != null ? _sim.State.Base(target) : null;
            if (_invadeLabel == null)
            {
                _invadeText = MapLabels.Sized(new TextBlock { Foreground = LabelText }, 12);
                _invadeLabel = new Border
                {
                    Child = _invadeText,
                    Background = LabelBack,
                    Padding = new Thickness(3, 0, 3, 1),
                    Margin = new Thickness(0, 0, 0, 3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false,
                };
                _layer.Children.Add(_invadeLabel);
            }
            _invadeLabel.Visibility = port != null ? Visibility.Visible : Visibility.Collapsed;
            if (port == null)
                return;
            GeoPoint at = _sim.State.Position(port);
            double nm = GeoPoint.DistanceNm(taskForce.Position, at);
            // (Held back while its defences ashore stand, stopped while enemy warships are near.)
            Invasions.HoldState hold = _sim.Invasions.StateOf(taskForce, port, mission.HoldSince);
            _invadeText.Text = $"Invade {port.name} · " + (mission.HoldSince is DateTime since
                ? (hold == Invasions.HoldState.Paused ? $"{TimeText.Span(Invasions.HoursToGo(since, _sim.State.Now))} to go (stopped: enemy warships near)" : $"ours {TimeText.Countdown(_sim.State.Now, Invasions.HoursToGo(since, _sim.State.Now))}")
                : hold == Invasions.HoldState.Beach ? "its defences ashore first"
                // ((Rework I4) The player's battle ashore decides it.)
                // (Waiting out the 4 h since its approach's contact: "ashore 14:00Z (2 h 30 min)", as the old hold counted.)
                : hold == Invasions.HoldState.Ashore
                    ? _sim.Invasions.GoesAshoreAt(taskForce, port) is DateTime ashoreAt ? $"ashore {TimeText.Countdown(_sim.State.Now, (ashoreAt - _sim.State.Now).TotalHours)}" : "the battle ashore"
                : nm <= Invasions.InvadeNm ? "within reach" : $"{nm - Invasions.InvadeNm:N0} nm out");
            MapPanel.SetLocation(_invadeLabel, GameGeo.Location(GeoPoint.Offset(at, 0, Invasions.InvadeNm)));
        }

        // A base's invasion circle, InvadeNm round it (as the hunt's reach is drawn), under the waypoints.
        private MapEllipse InvadeRing(BaseDefinition b)
        {
            GeoPoint at = _sim.State.Position(b);
            var ring = new MapEllipse
            {
                Center = GameGeo.Position(at),
                SemiMajorAxis = (float)(Invasions.InvadeNm / 60),
                SemiMinorAxis = GlobeMap.EastAxis(Invasions.InvadeNm, at.Lat),
                IsHitTestVisible = false,
            };
            MapBinding.Bind(ring);
            if (ring.ParentMap == null && _layer.ParentMap != null)
                ring.ParentMap = _layer.ParentMap;
            _layer.Children.Insert(0, ring);
            _invadeRings[b.id] = ring;
            return ring;
        }

        private static double Bearing(GeoPoint from, GeoPoint to)
        {
            double lat1 = from.Lat * Math.PI / 180, lat2 = to.Lat * Math.PI / 180, dLon = (to.Lon - from.Lon) * Math.PI / 180;
            double y = Math.Sin(dLon) * Math.Cos(lat2);
            double x = Math.Cos(lat1) * Math.Sin(lat2) - Math.Sin(lat1) * Math.Cos(lat2) * Math.Cos(dLon);
            return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        }

        private void ShowWaypoints(Mover mover, DateTime now)
        {
            // While a waypoint is dragged its square follows the mouse, not the route.
            if (_dragging >= 0 && mover == _mover)
                return;
            // Another group (or none) shown mid-drag: the drag is off, and the square lets the mouse go.
            EndDrag();
            _routeShown = default;
            _mover = mover;
            var waypoints = new List<(RoutePoint Point, double Hours)>();
            if (mover != null)
            {
                double[] hours = Movement.HoursToRoutePoints(mover, now);
                for (int i = 0; i < mover.Route.Count; i++)
                    if (mover.Route[i].IsWaypoint)
                        waypoints.Add((mover.Route[i], hours[i]));
            }
            _shown.Clear();
            _shown.AddRange(waypoints.Select(w => w.Point));
            ShowTyphoons(mover);

            while (_markers.Count < waypoints.Count)
                _markers.Add(CreateMarker());
            // (0.25, audit F15) The corners whose handles this group's drawn area shows (as last shown: ShowArea comes next): a waypoint
            // on one takes no click, its handle does (and stands above it: HandleZ), dragging the area as the corner's tip says.
            List<GeoPoint> handled = mover != null && _handleOwner == mover && _handleDragging < 0 ? _cornersShown : null;
            for (int i = 0; i < _markers.Count; i++)
            {
                Visibility visibility = i < waypoints.Count ? Visibility.Visible : Visibility.Collapsed;
                _markers[i].Square.Visibility = visibility;
                _markers[i].Label.Visibility = visibility;
                if (i >= waypoints.Count)
                    continue;
                GeoPoint at = waypoints[i].Point.Point;
                _markers[i].Square.IsHitTestVisible = handled == null || !handled.Any(c => GeoPoint.DistanceNm(c, at) < OnCornerNm);
                MapLocation location = GameGeo.Location(waypoints[i].Point.Point);
                MapPanel.SetLocation(_markers[i].Square, location);
                MapPanel.SetLocation(_markers[i].Label, location);
                DateTime eta = now.AddHours(waypoints[i].Hours);
                _markers[i].Text.Text = Core.Sim.TimeText.At(eta, now);
            }
            if (waypoints.Count > 0)
                _routeShown = new Core.Multiplayer.ReviewedRoute(_sim, mover, Game.Session.SharedCampaign.HostLink);
        }

        // (Rework C3: that route segment drawn red) The stretches of the player's group's course inside a typhoon
        // within the forecast (WeatherEffects.RouteOf: the model's true future at the group's ETA there), drawn over the game's route line in
        // the waypoints' red, bold, over a dark line a little wider so it stands out on the weather overlay's reds and on the sea alike (as
        // C2's zones are hatched beside a dark stripe). Pooled (made as first needed, hidden when left over); none for a flight or an enemy.
        private readonly List<(BakedLine Under, BakedLine Line)> _typhoonLines = new List<(BakedLine, BakedLine)>();
        private static readonly SolidColorBrush TyphoonUnder = new SolidColorBrush(Color.FromArgb(200, 20, 20, 20));

        private void ShowTyphoons(Mover mover)
        {
            List<RouteWeather.Stretch> stretches = mover is TaskForce group && _sim.State.IsPlayerSide(group.SideId)
                ? _sim.Weather.RouteOf(group).Typhoons.Where(t => t.Points.Count >= 2).ToList()
                : new List<RouteWeather.Stretch>();
            while (_typhoonLines.Count < stretches.Count)
            {
                // ((Globe map, package 3) On the globe the game's own lines, the dark one a byte under the red (GlobeLines' "waypoint" group).)
                var under = MapBinding.Bind(new BakedLine { Stroke = TyphoonUnder, StrokeThickness = 6, IsHitTestVisible = false, GlobeGroup = GlobeLines.Waypoint });
                var line = MapBinding.Bind(new BakedLine { Stroke = Red, StrokeThickness = 3.5f, IsHitTestVisible = false, GlobeGroup = GlobeLines.Waypoint, GlobeLayerOffset = 1 });
                // (Under the waypoints' squares: inserted first, so the squares made later, and those made before, stay on top.)
                _layer.Children.Insert(0, line);
                _layer.Children.Insert(0, under);
                _typhoonLines.Add((under, line));
            }
            for (int i = 0; i < _typhoonLines.Count; i++)
            {
                bool shown = i < stretches.Count;
                _typhoonLines[i].Under.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                _typhoonLines[i].Line.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                if (!shown)
                    continue;
                List<GeoPoint> points = stretches[i].Points;
                var along = points.Select(p => GameGeo.PositionAlong(points[0], p)).ToList();
                _typhoonLines[i].Under.Locations = along;
                _typhoonLines[i].Line.Locations = along;
            }
        }

        private (Rectangle, Border, TextBlock) CreateMarker()
        {
            var square = new Rectangle
            {
                Width = 10,
                Height = 10,
                Fill = Red,
                Stroke = Outline,
                StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Drag to move this waypoint",
            };
            var text = MapLabels.Sized(new TextBlock { Foreground = LabelText }, 12);
            var label = new Border
            {
                Child = text,
                Background = LabelBack,
                Padding = new Thickness(3, 0, 3, 1),
                Margin = new Thickness(9, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
            };
            _layer.Children.Add(square);
            _layer.Children.Add(label);
            Draggable(square, label, _markers.Count);
            return (square, label, text);
        }

        // A waypoint's square dragged with the left button: once the mouse has moved DragPixels it follows the mouse,
        // and on release the course is plotted again through that waypoint (the route point itself, found again at the
        // drop: the group may have moved on meanwhile) where it was dropped (Orders.MoveWaypoint; refused where there
        // is no water or no route, or the waypoint was reached, the course then as it was). Nothing is moved if orders
        // can't be given at the drop (a contact came up), or a flight turned for home meanwhile.
        private void Draggable(Rectangle square, Border label, int index)
        {
            GeoPoint? Mouse(MouseEventArgs args)
            {
                MapBase map = _layer?.ParentMap;
                if (map == null)
                    return null;
                Point at = args.GetPosition(map);
                // ((Globe map, step 1) Beside the globe: no point, the drop refused, as MouseGeo.)
                if (!map.TryViewToGeoPosition(at, out _))
                    return null;
                GeoPosition p = map.ViewToGeoPosition(at);
                return GameGeo.FromGame(p._latitude, p._longitude);
            }
            square.MouseLeftButtonDown += (sender, args) =>
            {
                // A map tool in use (a drawing tool, a mission area being placed): the click is the tool's (it goes on).
                if (DrawingTools.InUse)
                    return;
                args.Handled = true;
                // ((Rework M1a) A waypoint dragged: in Career only one of the player's command's.)
                if (Game.Session.SharedCampaign.PanelHit) return;
                if (_mover == null || index >= _shown.Count || !_ordersAllowed() || !MayDrag(_mover))
                    return;
                if (!_routeShown.Current(_sim, _mover, Game.Session.SharedCampaign.HostLink))
                {
                    Game.Session.GameAlerts.Raise(Core.Multiplayer.ReviewedRoute.Conflict);
                    ShowWaypoints(_mover, _sim.State.Now);
                    return;
                }
                if (!square.CaptureMouse()) return;
                _routePanel = Game.Session.SharedCampaign.PanelGeneration;
                _dragging = index;
                _draggedSquare = square;
                _draggedPoint = _shown[index];
                _wasReturning = _mover is Flight f && f.Returning;
                _pressedAt = args.GetPosition(null);
                _moved = false;
            };
            square.MouseMove += (sender, args) =>
            {
                if (_dragging != index)
                    return;
                args.Handled = true;
                Point now = args.GetPosition(null);
                if (!_moved && Math.Abs(now.X - _pressedAt.X) + Math.Abs(now.Y - _pressedAt.Y) < DragPixels)
                    return;
                _moved = true;
                if (!(Mouse(args) is GeoPoint at))
                    return;
                MapPanel.SetLocation(square, GameGeo.Location(at));
                MapPanel.SetLocation(label, GameGeo.Location(at));
            };
            square.MouseLeftButtonUp += (sender, args) =>
            {
                bool dragged = _dragging == index && _moved &&
                    _routePanel == Game.Session.SharedCampaign.PanelGeneration && !Game.Session.SharedCampaign.PanelHit;
                Mover mover = _mover;
                RoutePoint point = _draggedPoint;
                bool wasReturning = _wasReturning;
                GeoPoint? at = Mouse(args);
                // Always let the mouse go, whatever happened meanwhile.
                EndDrag();
                if (square.IsMouseCaptured)
                    square.ReleaseMouseCapture();
                args.Handled = true;
                if (!dragged || at == null || mover == null || point == null)
                {
                    ShowWaypoints(mover, _sim.State.Now);
                    return;
                }
                try
                {
                    // (No orders now, a contact waiting: nothing moved, and nothing cancelled either: 0.22, the mission was cancelled
                    // with the waypoint left where it was.)
                    if (!_ordersAllowed() || _sim.State.PendingEngagement != null || Game.Session.SharedCampaign.Reserved(mover.Id))
                    {
                        ShowWaypoints(mover, _sim.State.Now);
                        return;
                    }
                    string refused = !_sim.GuestView && mover is Flight flight && flight.Returning && !wasReturning ? $"{mover.Name} has turned for home."
                        : _routeShown.Move(_sim, mover, Game.Session.SharedCampaign.HostLink, point, index, at.Value);
                    if (refused != null)
                        Game.Session.GameAlerts.Raise(refused);
                    else if (!_sim.GuestView)
                    {
                        // A course of the player's own: any mission (patrol, hunt, escort) ends.
                        _sim.Missions.Cancel(mover);
                        // ((Rework F1, the detach rule) And a task force under a commander is the player's now.)
                        // ((Rework F2) And a flight one of his commanders flew.)
                        if (mover is TaskForce or Flight)
                            _sim.State.Command?.Detach(_sim.State, mover.Id);
                        // ((Rework C3) Moved into a typhoon within the forecast: warned, as a new course is, Missions.Course.)
                        _sim.Weather.WarnRoute(mover);
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Moving a waypoint of {mover.Name}: {e}");
                }
                ShowWaypoints(mover, _sim.State.Now);
            };
            square.LostMouseCapture += (sender, args) =>
            {
                if (_dragging != index)
                    return;
                EndDrag();
                ShowWaypoints(_mover, _sim.State.Now);
            };
        }

        // No drag any more; the dragged square lets the mouse go.
        private void EndDrag()
        {
            Rectangle square = _draggedSquare;
            _dragging = -1;
            _draggedSquare = null;
            _draggedPoint = null;
            _moved = false;
            if (square != null && square.IsMouseCaptured)
                square.ReleaseMouseCapture();
        }
    }
}
