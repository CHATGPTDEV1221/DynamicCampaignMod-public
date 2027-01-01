using System;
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
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // Supply convoys on the campaign map: a small dot each in its side's colour (unit symbols with their names
    // crowded the map; convoys aren't the player's to command). Hovering shows the convoy, its route and arrival;
    // clicking opens its task force panel; right-clicking one of ours with one of our groups selected, the orders on it
    // (0.20: escort, follow, rendezvous; cover). Hidden while the deployment scene is up (it draws its own).
    // (0.25) The enemy's only as the player knows them (Core/Intel/ContactMarkers): under the fog of war a dot
    // once identified as a convoy (before, a plain surface contact among the groups, Game/Mirror/MapMirror: its dot told it was a
    // convoy), where last seen, kept as last seen when gone from the sea unbeknown to us until forgotten; its tooltip only what
    // the contact tells (no route, arrival nor cargo); clicked, it is described in the bottom bar as any contact (`describe`), not
    // opened in the task force panel (with its true course, ships and cargo, Follow on its true position, its escort stations).
    // ((1.0.1 package 5, item 11: plates ride on the convoy) A troop convoy of ours draws
    // no dot: the divisions aboard ride on it as their own land plates (Kit/LandPlate, the land war's sizes: SMALL at the theatre zoom, one plate
    // of the lead division with the count when it carries more, COMPACT the plates side by side as a front stack), with the moving chevron, a
    // thin tie to each group escorting it (its own marker, as any group), the hover (Core/Sim/Fronts/SeaPlates), a click and a
    // right-click as on the dot. The enemy's, once identified as a convoy, keeps its red dot and carries his diamond plate over it with a size
    // band and no bars, faded with the dot; a plain surface contact before that, as ever. Moved with the dots each frame; built, told and tied
    // a few times a second (Refresh); the ties moved only when an end has moved by a step.
    internal sealed class ConvoyLayer
    {
        private const float DotSize = 7;
        // (The tie: the escort group's ring colour, 1 px at 0.9.)
        private static readonly SolidColorBrush TieBrush = new SolidColorBrush(Color.FromArgb(230, 0x1D, 0x23, 0x79));
        private const double TieRoundsPerDegree = 20;

        private readonly CampaignSim _sim;
        private readonly Action<TaskForce> _open, _describe;
        private readonly Dictionary<TaskForce, Ellipse> _dots = new Dictionary<TaskForce, Ellipse>();
        // (Item 11) Our troop convoys' plates, the enemy's identified troop convoys' plates over their dots, the ties.
        private readonly Dictionary<TaskForce, SeaMark> _sea = new Dictionary<TaskForce, SeaMark>();
        private readonly Dictionary<TaskForce, EnemyMark> _enemyPlates = new Dictionary<TaskForce, EnemyMark>();
        // ((Package 5) What each enemy troop convoy was last seen carrying (SeaPlates.EnemyKnown): the plate and the troops line
        // change only while it is in sight.)
        private readonly Dictionary<int, SeaPlates.EnemyCargo> _enemySeen = new Dictionary<int, SeaPlates.EnemyCargo>();
        private readonly List<MapPolyline> _tieLines = new List<MapPolyline>();
        private readonly ViewSignature _tieSignature = new ViewSignature();
        private MapPanel _layer, _tiePanel;
        private Grid _tieRoot;
        private Canvas _ties;
        private SolidColorBrush _friendly, _hostile;
        private static readonly SolidColorBrush Outline = new SolidColorBrush(Color.FromArgb(230, 15, 15, 15));
        private static readonly SolidColorBrush Leader = new SolidColorBrush(Color.FromArgb(204, 0xF2, 0xF4, 0xF6));
        // (0.25)The dot last pressed, and whether a map tool was in use then (the press was the tool's).
        private TaskForce _pressed;
        private bool _pressedInTool;

        // (Item 11) A troop convoy of ours on the map: its plates in a row, what they show (rebuilt when that changes).
        private sealed class SeaMark
        {
            public StackPanel Root;
            public readonly List<LandPlate> Plates = new List<LandPlate>();
            public string Shape;
        }

        // (Item 11) The enemy's identified troop convoy's plate over its dot: the plate and its leader line in a column, bottom on the point.
        private sealed class EnemyMark
        {
            public StackPanel Root;
            public LandPlate Plate;
            public Rectangle Leader;
        }

        // `open`: one of ours clicked (its task force panel); `describe`: an enemy one clicked (the bottom bar, as a contact).
        public ConvoyLayer(CampaignSim sim, Action<TaskForce> open, Action<TaskForce> describe)
        {
            _sim = sim;
            _open = open;
            _describe = describe;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            _friendly = new SolidColorBrush(friendly);
            _hostile = new SolidColorBrush(hostile);
            // ((Item 11) The ties under the plates: their own canvas, as GroupHelpLine's line.)
            _tieRoot = new Grid { IsHitTestVisible = false };
            _ties = new Canvas { IsHitTestVisible = false };
            _tiePanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _tieRoot.Children.Add(_ties);
            _tieRoot.Children.Add(_tiePanel);
            _layer = MapBinding.Bind(new MapPanel());
            // Above the campaign's own map content (so the dots take the mouse), below the waypoint markers.
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_tieRoot);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_layer);
            _tieSignature.Reset();
        }

        public void Detach()
        {
            if (Singleton<CampaignViewModel>.InstanceExists())
            {
                if (_layer != null)
                    Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_layer);
                if (_tieRoot != null)
                    Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_tieRoot);
            }
            _layer = null;
            _tieRoot = null;
            _dots.Clear();
            _sea.Clear();
            _enemyPlates.Clear();
            _enemySeen.Clear();
            _tieLines.Clear();
            _placed.Clear();
        }

        // Every frame: dots follow their convoys. ((F16) Only a dot whose place changed is given it: each new place makes the map
        // lay its panel out again.)
        private readonly Dictionary<FrameworkElement, GeoPoint> _placed = new Dictionary<FrameworkElement, GeoPoint>();

        public void Follow()
        {
            if (_layer == null)
                return;
            foreach (var entry in _dots)
                Put(entry.Value, ContactMarkers.ShownAt(_sim.State, entry.Key));
            foreach (var entry in _sea)
                Put(entry.Value.Root, entry.Key.Position);
            foreach (var entry in _enemyPlates)
                Put(entry.Value.Root, ContactMarkers.ShownAt(_sim.State, entry.Key));
        }

        // A few times a second: convoys sailed and arrived (or sunk), and what the dots tell on hover.
        public void Refresh()
        {
            if (_layer == null)
                return;
            List<TaskForce> convoys = Hidden ? new List<TaskForce>() : Shown();
            // ((Item 11) Ours carrying divisions: plates, no dot.)
            List<TaskForce> troops = convoys.Where(c => _sim.State.IsPlayerSide(c.SideId) && SeaPlates.Carries(c)).ToList();
            List<TaskForce> dotted = convoys.Except(troops).ToList();
            foreach (TaskForce gone in _dots.Keys.Where(c => !dotted.Contains(c)).ToList())
            {
                _layer.Children.Remove(_dots[gone]);
                _placed.Remove(_dots[gone]);
                _dots.Remove(gone);
            }
            foreach (TaskForce convoy in dotted)
            {
                if (!_dots.TryGetValue(convoy, out Ellipse dot))
                {
                    dot = new Ellipse
                    {
                        Width = DotSize,
                        Height = DotSize,
                        Fill = _sim.State.IsPlayerSide(convoy.SideId) ? _friendly : _hostile,
                        Stroke = Outline,
                        StrokeThickness = 1,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        // What the map's clicks see under the pointer (the game's broker passes on the DataContext of what
                        // it hits): a right-click on the dot with one of our groups selected opens the orders on the convoy
                        // (0.20: Game/Patches/RightClickOrdersPatch).
                        DataContext = convoy,
                    };
                    Clickable(dot, convoy);
                    _dots[convoy] = dot;
                    _layer.Children.Add(dot);
                }
                dot.ToolTip = Describe(convoy);
                // A lost enemy convoy fades where it was last seen, until forgotten (as MapMirror's groups).
                dot.Opacity = (float)Math.Max(0.05, ContactMarkers.Visibility(_sim.State, convoy));
                // (Only a new place given, as Follow: each one lays the panel out again.)
                Put(dot, ContactMarkers.ShownAt(_sim.State, convoy));
            }
            RefreshOurs(troops);
            RefreshTheirs(dotted.Where(c => !_sim.State.IsPlayerSide(c.SideId) && EnemyCargo(c) != null).ToList());
            RefreshTies(troops);
        }

        // A convoy's mark clicked as the dot was: ours its task force panel, the enemy's the bottom bar (a map tool's click left to it).
        private void Clickable(FrameworkElement mark, TaskForce convoy)
        {
            TaskForce clicked = convoy;
            mark.MouseLeftButtonDown += (sender, args) =>
            {
                _pressed = clicked;
                _pressedInTool = DrawingTools.InUse;
            };
            mark.MouseLeftButtonUp += (sender, args) =>
            {
                // (0.25)A map tool in use (a drawing tool, a mission area being placed): the click is the tool's,
                // not the convoy's. Checked on the press too: a mission area placed by it ends its pick before the release
                // (MissionPick.Frame).
                bool tool = DrawingTools.InUse || ReferenceEquals(_pressed, clicked) && _pressedInTool;
                _pressed = null;
                if (tool)
                    return;
                try
                {
                    if (_sim.State.IsPlayerSide(clicked.SideId))
                        _open(clicked);
                    else
                        _describe(clicked);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Opening {clicked.Name}: {e}");
                }
                args.Handled = true;
            };
        }

        // (Item 11) Our troop convoys' plates: SMALL, one plate (the lead division's symbol, the count with two or more); COMPACT, one each.
        private void RefreshOurs(List<TaskForce> troops)
        {
            foreach (TaskForce gone in _sea.Keys.Where(c => !troops.Contains(c)).ToList())
            {
                _layer.Children.Remove(_sea[gone].Root);
                _placed.Remove(_sea[gone].Root);
                _sea.Remove(gone);
            }
            bool small = FrontLayer.SmallPlatesNow;
            foreach (TaskForce convoy in troops)
            {
                List<SeaPlates.Aboard> aboard = _sim.GuestView && _sim.GuestTroops != null &&
                    _sim.GuestTroops.TryGetValue(convoy.Id, out var shared) ? shared : SeaPlates.Of(_sim.State, _sim.Fronts, convoy);
                if (!_sea.TryGetValue(convoy, out SeaMark mark))
                {
                    // (Its top on the point, the plates' own lift centring them there; centred across: MapPanel places a child by its alignment.)
                    mark = new SeaMark { Root = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, DataContext = convoy } };
                    Clickable(mark.Root, convoy);
                    _sea[convoy] = mark;
                    _layer.Children.Add(mark.Root);
                }
                int plates = small || aboard.Count <= 1 ? 1 : aboard.Count;
                string shape = $"{small}|{plates}";
                if (shape != mark.Shape)
                {
                    mark.Shape = shape;
                    mark.Root.Children.Clear();
                    mark.Plates.Clear();
                    for (int i = 0; i < plates; i++)
                    {
                        var plate = new LandPlate { Tag = convoy };
                        // (Side by side, as a front stack: a gap of 2 px between the plates' frames.)
                        if (i > 0)
                            plate.Root.Margin = new Thickness(2, 0, 0, 0);
                        mark.Plates.Add(plate);
                        mark.Root.Children.Add(plate.Root);
                    }
                }
                for (int i = 0; i < mark.Plates.Count; i++)
                {
                    SeaPlates.Aboard lead = aboard.Count > i ? aboard[i] : null;
                    bool together = plates == 1;
                    mark.Plates[i].Show(new PlateLook
                    {
                        Ours = true, Small = small, Moving = true, CutOffHours = -1,
                        Mark = together ? SeaPlates.Mark(aboard) : lead?.Brigade == true ? "X" : "XX",
                        Type = lead?.Type ?? "infantry",
                        ShowCount = together && aboard.Count >= 2,
                        Count = together ? aboard.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "1",
                        Strength = together ? (aboard.Count > 0 ? aboard.Average(a => a.Strength) : -1) : lead?.Strength ?? -1,
                        Organisation = together ? (aboard.Count > 0 && aboard.All(a => a.Organisation >= 0) ? aboard.Average(a => a.Organisation) : -1) : lead?.Organisation ?? -1,
                    });
                }
                mark.Root.ToolTip = SeaPlates.Tip(_sim.State, _sim.Catalog, convoy, aboard, SeaPlates.Escorts(_sim.State, convoy));
                Put(mark.Root, convoy.Position);
            }
        }

        // (Item 11) The enemy's identified troop convoys: his diamond plate, a size band and no bars, on a short leader over the dot, as faded.
        private void RefreshTheirs(List<TaskForce> theirs)
        {
            // ((Package 5) Only those known to carry troops, as last seen: SeaPlates.EnemyKnown.)
            // RefreshTheirs receives only convoys with a known cargo band.
            foreach (TaskForce gone in _enemyPlates.Keys.Where(c => !theirs.Contains(c)).ToList())
            {
                _layer.Children.Remove(_enemyPlates[gone].Root);
                _placed.Remove(_enemyPlates[gone].Root);
                _enemyPlates.Remove(gone);
            }
            bool small = FrontLayer.SmallPlatesNow;
            foreach (TaskForce convoy in theirs)
            {
                SeaPlates.EnemyCargo known = EnemyCargo(convoy);
                if (!_enemyPlates.TryGetValue(convoy, out EnemyMark mark))
                {
                    var plate = new LandPlate { Tag = convoy };
                    plate.Root.IsHitTestVisible = false;
                    // (The plate, then the leader down to the dot's edge; the column's bottom on the point, the dot taking the mouse.)
                    var root = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
                    root.Children.Add(plate.Root);
                    var leader = new Rectangle { Width = 1, Height = 8, Fill = Leader, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, DotSize / 2) };
                    root.Children.Add(leader);
                    mark = new EnemyMark { Root = root, Plate = plate, Leader = leader };
                    _enemyPlates[convoy] = mark;
                    _layer.Children.Add(root);
                }
                mark.Plate.Show(new PlateLook { Ours = false, Small = small, CutOffHours = -1, Strength = -1, Organisation = -1, Mark = known.Mark, Count = known.Band, Type = known.Type ?? "infantry" });
                // (The plate drawn half its height over its slot (its lift): the leader longer by that and reaching up over its own slot by it
                // (a negative top margin), so it meets the plate and still ends at the dot.)
                float lift = float.IsNaN(mark.Plate.Root.Height) ? 0 : mark.Plate.Root.Height / 2;
                if (Math.Abs(mark.Leader.Height - (8 + lift)) > 0.01f)
                {
                    mark.Leader.Height = 8 + lift;
                    mark.Leader.Margin = new Thickness(0, -lift, 0, DotSize / 2);
                }
                mark.Root.Opacity = (float)Math.Max(0.05, ContactMarkers.Visibility(_sim.State, convoy));
                Put(mark.Root, ContactMarkers.ShownAt(_sim.State, convoy));
            }
        }

        // (Item 11) A thin line from each troop convoy of ours to each group escorting it, under the plates; moved only when an end has moved by
        // a step (TieRoundsPerDegree), never per frame.
        private void RefreshTies(List<TaskForce> troops)
        {
            var ends = new List<(GeoPoint From, GeoPoint To)>();
            foreach (TaskForce convoy in troops)
                foreach (TaskForce escort in SeaPlates.Escorts(_sim.State, convoy))
                    ends.Add((convoy.Position, escort.Position));
            ViewSignature signature = _tieSignature.Begin().Add(ends.Count);
            foreach (var (from, to) in ends)
                signature.Add(from.Lat, TieRoundsPerDegree).Add(from.Lon, TieRoundsPerDegree).Add(to.Lat, TieRoundsPerDegree).Add(to.Lon, TieRoundsPerDegree);
            MapBase map = _tiePanel?.ParentMap;
            if (map == null || !signature.Changed())
                return;
            while (_tieLines.Count > ends.Count)
            {
                _ties.Children.Remove(_tieLines[_tieLines.Count - 1]);
                _tieLines.RemoveAt(_tieLines.Count - 1);
            }
            while (_tieLines.Count < ends.Count)
            {
                MapPolyline line = MapBinding.Bind(new MapPolyline { Stroke = TieBrush, StrokeThickness = 1, IsHitTestVisible = false });
                line.ParentMap = map;
                _ties.Children.Add(line);
                _tieLines.Add(line);
            }
            for (int i = 0; i < ends.Count; i++)
                // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
                _tieLines[i].Locations = new[] { GameGeo.PositionAlong(ends[i].From, ends[i].From), GameGeo.PositionAlong(ends[i].From, ends[i].To) };
        }

        private void Put(FrameworkElement mark, GeoPoint at)
        {
            if (_placed.TryGetValue(mark, out GeoPoint was) && was.Lat == at.Lat && was.Lon == at.Lon)
                return;
            _placed[mark] = at;
            MapPanel.SetLocation(mark, GameGeo.Location(at));
        }

        // Ours at sea; the enemy's as far as we know them (Core/Intel/ContactMarkers: with the fog off, all at sea; under it, once
        // identified as a convoy, until forgotten).
        private SeaPlates.EnemyCargo EnemyCargo(TaskForce convoy)
        {
            if (_sim.GuestView)
                return _sim.GuestConvoys != null && _sim.GuestConvoys.TryGetValue(convoy.Id, out var seen) ? seen.Troops : null;
            return SeaPlates.Carries(convoy) ? SeaPlates.EnemyKnown(_sim.State, _sim.Fronts, convoy, _enemySeen) : null;
        }

        private List<TaskForce> Shown()
        {
            CampaignState state = _sim.State;
            return state.TaskForces.Where(t => t.Convoy != null && t.AtSea && state.IsPlayerSide(t.SideId))
                // (Only identified convoys' contacts looked at, no group made up for the others; an older save's
                // contact, which saw nothing of it, by the group itself.)
                .Concat(ContactMarkers.Enemies(state, Drawn, c => c.Identified && (c.Convoy || c.Name == null))
                    .Select(e => e.Group).OfType<TaskForce>().Where(t => ContactMarkers.IsConvoy(state, t)))
                .ToList();
        }

        // (0.25) The dot's convoy for an enemy group's id, or null: one gone from the sea keeps its dot.
        private Mover Drawn(int id) => _dots.Keys.FirstOrDefault(t => t.Id == id);

        // "Convoy 7: Yokosuka to Chinhae · 4 merchants and an escort · arrives 06-04 13:58Z"; the enemy's under the fog as its
        // contact tells: "Convoy 7\nConvoy, 5 ships · seen 13:05Z"; ((item 11) his troop convoy's: "Troops: about 1-2 divisions" too).
        private string Describe(TaskForce convoy)
        {
            CampaignState state = _sim.State;
            // ((Package 5) As last seen: SeaPlates.EnemyKnown; none seen aboard, no line.)
            string troops = !state.IsPlayerSide(convoy.SideId) && EnemyCargo(convoy) is SeaPlates.EnemyCargo cargo
                ? "\n" + cargo.Line : "";
            if (ContactMarkers.Fogged(state, convoy))
            {
                if (!(ContactMarkers.ContactOf(state, convoy) is Core.State.Contact contact))
                    return ContactMarkers.NameOf(state, convoy) + troops;
                bool now = state.IntelOf(state.PlayerSideId).Sees(convoy.Id, state.Now);
                return $"{ContactMarkers.NameOf(state, convoy)}\nConvoy, {contact.Count} ship{(contact.Count == 1 ? "" : "s")} · "
                       + (now ? "in sight" : $"seen {TimeText.At(contact.LastSeen, state.Now)}, could be within {contact.UncertaintyNm(state.Now):0} nm") + troops;
            }
            if (_sim.GuestView && !state.IsPlayerSide(convoy.SideId))
            {
                if (_sim.GuestConvoys == null || !_sim.GuestConvoys.TryGetValue(convoy.Id, out var seen) ||
                    seen.Merchants is not int count) return convoy.Name + troops;
                string eta = seen.Arrival is long at ? $"arrives {TimeText.At(new System.DateTime(at), state.Now)}" : "arriving";
                return $"{convoy.Name}\n{count} merchant{(count == 1 ? "" : "s")}{(seen.Escorted ? " and an escort" : "")} · {eta}{troops}";
            }
            int merchants = convoy.Convoy.Merchants(convoy).Count();
            bool escorted = convoy.Ships.Any(s => s.Id == convoy.Convoy.EscortId);
            double[] hours = Movement.HoursToRoutePoints(convoy);
            string arrives = hours.Length > 0 ? $"arrives {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}" : "arriving";
            return $"{convoy.Name}\n{merchants} merchant{(merchants == 1 ? "" : "s")}{(escorted ? " and an escort" : "")} · {arrives}{troops}";
        }
    }
}
