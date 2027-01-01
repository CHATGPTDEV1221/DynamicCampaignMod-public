using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Units;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using GameUnit = SeapowerUI.ViewModels.Unit;
using Contact = DynamicCampaignMod.Core.State.Contact;
using GeoPoint = DynamicCampaignMod.Core.Geo.GeoPoint;
using RouteLine = DynamicCampaignMod.Core.Geo.RouteLine;

namespace DynamicCampaignMod.Game.Mirror
{
    // Shows the campaign state on the game's campaign map: one game group per task force at sea (not convoys, but for an enemy
    // one not identified: 0.25) and per flight, the enemy's as far as the player knows him (Core/Intel/ContactMarkers),
    // positioned by us every frame. The game never moves them itself (speed 0, no destination),
    // and its waypoints only feed its route line. This is the single place that writes to game groups.
    internal sealed class MapMirror
    {
        private readonly CampaignSim _sim;
        private readonly Dictionary<Mover, GroupOfUnits> _groups = new Dictionary<Mover, GroupOfUnits>();
        private readonly Dictionary<GroupOfUnits, Mover> _movers = new Dictionary<GroupOfUnits, Mover>();
        private readonly Dictionary<Mover, RouteShown> _routeShown = new Dictionary<Mover, RouteShown>();
        // Ships or aircraft in a group when its map symbol was made; made again when it changes (losses).
        // (And how faded each is shown, in 5 % steps: a lost contact.)
        private readonly Dictionary<Mover, int> _fade = new Dictionary<Mover, int>();
        private readonly Dictionary<Mover, int> _unitCount = new Dictionary<Mover, int>();
        private readonly Dictionary<Mover, Contact> _symbols = new();
        // Groups none of whose units the game knows (not on the map), with their size then: not tried again, nor logged
        // again, until it changes (0.22: tried and logged every frame).
        private readonly Dictionary<Mover, int> _unknown = new Dictionary<Mover, int>();

        public MapMirror(CampaignSim sim) => _sim = sim;

        // ((0.25.1 TEST G5) Groups put on the map so far: their names faded as the zoom has them once drawn, UI/Map/LabelFade.)
        public int GroupsAdded { get; private set; }

        // No group symbols on the map (the deployment scene draws its own); they come back when cleared.
        public bool Hidden { get; set; }

        public Mover MoverOf(object mapItem) => mapItem is GroupOfUnits g && _movers.TryGetValue(g, out Mover m) ? m : null;

        public GroupOfUnits GroupOf(Mover mover) => mover != null && _groups.TryGetValue(mover, out GroupOfUnits g) ? g : null;

        // ((Rework Q4.5) The groups drawn, for the map's labels (UI/Map/MapLabelLayer: enumerated without allocating), and how a lost contact is
        // faded (Fade: 5 % steps, 20 whole), for its name in the labels' own colour.)
        public Dictionary<Mover, GroupOfUnits> Groups => _groups;

        public int FadeStep(Mover mover) => _fade.TryGetValue(mover, out int step) ? step : 20;

        public void Sync()
        {
            CampaignMain main = Singleton<CampaignMain>.Instance;
            CampaignState state = _sim.State;
            // Ours at sea and in the air, and the enemy as far as we know him (Core/Intel/ContactMarkers: under the fog of war his
            // contacts; 0.25: a group gone from the sea unbeknown to us stays as last seen until forgotten, its symbol as
            // it was). Convoys aren't shown as groups: the map draws them as dots (UI/Map/ConvoyLayer); an enemy convoy
            // not identified is a plain surface contact among the groups.
            var atSea = new HashSet<Mover>(state.Movers);
            bool Changed(Mover mover) => _sim.GuestView && mover.Id < 0 &&
                (!_symbols.TryGetValue(mover, out var drawn) || !ContactMarkers.SameSymbol(drawn, ContactOf(mover)));
            int? reselect = null;
            HashSet<Mover> live = Hidden ? new HashSet<Mover>() : ContactMarkers.OnTheMap(state, Drawn);

            // (A group gone from the sea keeps the symbol it had: its ships lost or moved since aren't the player's to know.)
            foreach (Mover gone in _groups.Keys.Where(m => !live.Contains(m) || Changed(m) || atSea.Contains(m) && _unitCount[m] != UnitCount(m)).ToList())
            {
                GroupOfUnits group = _groups[gone];
                if (Singleton<CampaignViewModel>.Instance.SelectedGroup == group)
                {
                    if (_sim.GuestView && gone.Id < 0 && live.Contains(gone)) reselect = gone.Id;
                    Singleton<CampaignViewModel>.Instance.SelectedGroup = null;
                }
                _symbols.Remove(gone);
                main.GroupsToRemove.Add(group);
                _groups.Remove(gone);
                _movers.Remove(group);
                _routeShown.Remove(gone);
                _unitCount.Remove(gone);
                _fade.Remove(gone);
                _aged.Remove(gone);
            }

            foreach (Mover off in _unknown.Keys.Where(m => !live.Contains(m)).ToList())
            {
                _unknown.Remove(off);
                _symbols.Remove(off);
            }
            // (Failures forgotten with their groups: off the map, or their symbol taken down.)
            _failing.Keep(m => live.Contains(m) || _groups.ContainsKey(m));
            foreach (Mover mover in live)
            {
                // (0.25) One group at a time: a group whose symbol couldn't be made (a modded unit with no variants file)
                // or moved stopped every group after it, the route lines and the UI's frame, every frame (CampaignDriver's "Map").
                // One whose symbol fails to be made is put with the unknown (not tried again until its size changes).
                try
                {
                    if (!_groups.TryGetValue(mover, out GroupOfUnits group))
                    {
                        if (_unknown.TryGetValue(mover, out int units) && units == UnitCount(mover) && !Changed(mover))
                            continue;
                        try
                        {
                            if (_sim.GuestView && mover.Id < 0 && ContactOf(mover) is Contact current)
                            {
                                _symbols[mover] = current;
                                if (Fog) ContactMarkers.StandIn(current, mover);
                            }
                            group = Create(mover);
                        }
                        catch (System.Exception e)
                        {
                            Plugin.Log.LogError($"{mover.Name}: its map symbol could not be made; not shown on the map. {e}");
                            group = null;
                        }
                        if (group == null)
                        {
                            _unknown[mover] = UnitCount(mover);
                            continue;
                        }
                        _unknown.Remove(mover);
                        _groups[mover] = group;
                        _movers[group] = mover;
                        _unitCount[mover] = UnitCount(mover);
                        main.GroupsToAdd.Add(group);
                        if (reselect == mover.Id) Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
                        GroupsAdded++;
                    }
                    Place(mover, group);
                    if (AgeChanged(mover))
                    {
                        Fade(mover, group);
                        string name = Label(mover);
                        if (group.Name != name)
                            group.Name = name;
                    }
                    _failing.Worked(mover, SymbolPart);
                }
                catch (System.Exception e)
                {
                    Failing(mover, SymbolPart, e);
                }
            }
            DropSlides(live);
            UI.Map.MapPerf.GroupsDrawn = _groups.Count;
        }

        // (0.25) Groups whose symbol or route line failed, each part logged once until that part works again (not every
        // frame; before, one set for both: the symbol working cleared a route line still failing, logged every frame).
        private const string SymbolPart = "its map symbol", RoutePart = "its route line";
        private readonly FailureLog<Mover> _failing = new FailureLog<Mover>();

        private void Failing(Mover mover, string part, System.Exception e)
        {
            if (_failing.Failed(mover, part))
                Plugin.Log.LogError($"{mover.Name}: {part} failed (logged once; the other groups go on). {e}");
        }

        private bool Fog => _sim.State.Definition.fogOfWar;

        // (0.25) The group the map shows for an enemy group's id (a symbol drawn, or one its units weren't known for),
        // or null: a group gone from the sea is kept as that one.
        private Mover Drawn(int id) => _groups.Keys.FirstOrDefault(m => m.Id == id) ?? _unknown.Keys.FirstOrDefault(m => m.Id == id);

        // The player's contact on an enemy group (fog of war), or null.
        private Contact ContactOf(Mover mover) => ContactMarkers.ContactOf(_sim.State, mover);

        private bool Enemy(Mover mover) => !_sim.State.IsPlayerSide(mover.SideId);

        // Where it is shown: ours where they are; the enemy under the fog where last seen.
        private GeoPoint ShownAt(Mover mover) => ContactMarkers.ShownAt(_sim.State, mover);

        // What it is called: the enemy under the fog by its name once identified, else by what it looks like; ((Rework O3)
        // with its age badge once out of sight, "UNCONFIRMED" after 2 h: ContactMarkers.MapLabel, kept per contact, where "(seen 13:00Z)"
        // was formatted every frame).
        private string Label(Mover mover) => ContactMarkers.MapLabel(_sim.State, mover);

        // ((Rework O3, performance rule: no per-frame recomputation) An enemy contact's fade and name are worked out again only
        // when its age next crosses a bucket edge (ContactAge.NextChange: every step edge and badge change), a sweep has run (Detection.Revision),
        // or it was seen again or identified since (a battle's sightings come between sweeps): one look-up and a few compares a frame otherwise.
        // Ours and any with the fog off: every frame as before (their name only, nothing formatted).
        private struct Aged
        {
            public long Next, LastSeen;
            public int Revision;
            public bool Identified;
        }

        private readonly Dictionary<Mover, Aged> _aged = new Dictionary<Mover, Aged>();

        private bool AgeChanged(Mover mover)
        {
            if (!Fog || !Enemy(mover) || !(ContactOf(mover) is Contact c))
            {
                _aged.Remove(mover);
                return true;
            }
            System.DateTime now = _sim.State.Now;
            int revision = _sim.IntelRevision;
            if (_aged.TryGetValue(mover, out Aged aged) && now.Ticks < aged.Next && aged.Revision == revision
                && aged.LastSeen == c.LastSeen.Ticks && aged.Identified == c.Identified)
                return false;
            _aged[mover] = new Aged { Next = ContactAge.NextChange(c, now).Ticks, LastSeen = c.LastSeen.Ticks, Revision = revision, Identified = c.Identified };
            return true;
        }

        // Under the fog a lost enemy contact fades where it was last seen, ((Rework O3) by its age step: ContactMarkers.Visibility,
        // 100 / 65 / 35 %): its side colour, symbol and name, at that opacity. (The brush's own opacity, not the element's: the game's template
        // draws both the icon and the name with this one brush, and the group's view isn't ours to fade.)
        private void Fade(Mover mover, GroupOfUnits group)
        {
            // (0.25: an air contact fades over Detection.GoneAirHours, its flight still up or landed alike.)
            double visibility = ContactMarkers.Visibility(_sim.State, mover);
            int step = (int)System.Math.Round(visibility * 20);
            if (_fade.TryGetValue(mover, out int shown) && shown == step)
                return;
            _fade[mover] = step;
            var (_, brush) = CampaignMain.GetVisualPostureAndColour(group.GroupSide);
            group.UnitColorBrush = step >= 20 ? brush : new Noesis.SolidColorBrush(brush.Color) { Opacity = System.Math.Max(0.05f, step / 20f) };
        }

        // Its symbol's units: (0.25) the enemy's under the fog as its contact last saw them (ContactMarkers.UnitsOf:
        // a symbol made again from its true units when it lost ships out of sight told of the loss).
        private int UnitCount(Mover mover) =>
            Fog && Enemy(mover) && ContactOf(mover) is Contact c && c.Units.Count > 0 ? c.Units.Count
            : mover is TaskForce t ? t.Ships.Count : mover is Flight f ? f.Airframes.Count : 0;

        // (The game's GroupLocation setter does all its work whether the value changed or not: every unit moved, its
        // route line's CampaignWaypoints raised (a polyline remade from the whole route), the spawn preview refreshed. Called for every group
        // every frame, paused too, it was our largest per-frame cost (3-4 ms at 67 groups). So a group is placed only when it moved by a real
        // amount: from where the game has it now (its own GroupLocation, so a new group, one made again after a map reload or once shown again
        // is placed, and so is one the game moved itself), a quarter pixel at the map's scale (PixelsPerDegree, the last frame's: set by the
        // campaign screen's frame; any move at all before it is known). A route changed needs nothing here: the game's GroupOfUnits raises
        // CampaignWaypoints itself on every change of its Waypoints (their CollectionChanged, hooked in its campaign constructor, the one
        // Create uses), so ShowRoute's Clear and Adds redraw the line.)
        private const double PlaceStepPixels = 0.25;

        // The campaign map's pixels to a degree of longitude, the last frame's (UI/CampaignUI.Frame); 0 while not known.
        public double PixelsPerDegree { get; set; }

        private void Place(Mover mover, GroupOfUnits group, bool always = false)
        {
            GeoPosition position = GameGeo.Position(Sliding(mover) ?? ShownAt(mover));
            if (!always && Unmoved(group.GroupLocation, position))
                return;
            group.GroupLocation = position;
            UI.Map.MapPerf.GroupsPlaced++;
            if (group is CampaignShip ship)
                ship.SetLocation(position);
            else if (group is CampaignAircraft aircraft)
                aircraft.SetLocation(position);
        }

        // Less than a quarter pixel from where it is drawn (the campaign map is equirectangular, UI/Map/BakedLine: a degree is as many
        // pixels either way); exactly there while the scale isn't known.
        private bool Unmoved(GeoPosition shown, GeoPosition position)
        {
            double dLat = position._latitude - shown._latitude, dLon = position._longitude - shown._longitude;
            if (dLat == 0 && dLon == 0)
                return true;
            double ppd = PixelsPerDegree;
            if (!(ppd > 0))
                return false;
            double step = PlaceStepPixels / ppd;
            return dLat * dLat + dLon * dLon < step * step;
        }

        // ((0.26, 10d F: shown as a fast move, not a teleport) A group that retreated after a battle (Core/
        // Sim/Battles.Retreat: it is there already, and free) is drawn sliding along its way from where it fought (CampaignState.Slides),
        // RetreatSlide.SlideSeconds of real time from the first frame it is drawn, quick at first and slowing as it gets there; then taken
        // off. Only where the map shows it where it ended (ours; the enemy's without the fog: Battles.Retreat keeps none of his under it,
        // his marker staying where he was last seen in the battle). Its route line is drawn from where it is (Mover.Position) meanwhile.)
        private readonly Dictionary<RetreatSlide, float> _slideStarted = new Dictionary<RetreatSlide, float>();

        private GeoPoint? Sliding(Mover mover)
        {
            List<RetreatSlide> slides = _sim.State.Slides;
            if (slides.Count == 0)
                return null;
            RetreatSlide slide = slides.FirstOrDefault(s => s.MoverId == mover.Id);
            if (slide == null)
                return null;
            if (slide.Path.Count < 2 || GeoPoint.DistanceNm(ShownAt(mover), slide.Path[slide.Path.Count - 1]) > 0.5)
            {
                Slid(slide);
                return null;
            }
            float now = UnityEngine.Time.unscaledTime;
            if (!_slideStarted.TryGetValue(slide, out float start))
                _slideStarted[slide] = start = now;
            double t = (now - start) / RetreatSlide.SlideSeconds;
            if (t >= 1)
            {
                Slid(slide);
                return null;
            }
            return slide.PointAt(1 - (1 - t) * (1 - t));
        }

        private void Slid(RetreatSlide slide)
        {
            _sim.State.Slides.Remove(slide);
            _slideStarted.Remove(slide);
        }

        // (Slides of groups the map doesn't draw now, gone, unseen or with no symbol (_unknown), dropped: never while it draws none, Hidden.)
        private void DropSlides(HashSet<Mover> live)
        {
            if (Hidden || _sim.State.Slides.Count == 0)
                return;
            foreach (RetreatSlide slide in _sim.State.Slides.Where(s => !live.Any(m => m.Id == s.MoverId) || _unknown.Keys.Any(m => m.Id == s.MoverId)).ToList())
                Slid(slide);
        }

        private void ShowRoute(Mover mover, GroupOfUnits group)
        {
            // The enemy's intentions are hidden under the fog.
            if (Fog && Enemy(mover))
            {
                if (group.Waypoints.Count > 0)
                    group.Waypoints.Clear();
                return;
            }
            // Rebuild the game's waypoints only when the route changed: its points, every one (0.18: a waypoint dragged in the
            // middle of the route changes neither the count nor the last point, and the line stayed where it was).
            // The longitude turn changes when the group crosses the date line.
            int turn = RouteLine.Turn(mover.Position);
            if (_routeShown.TryGetValue(mover, out RouteShown shown) && shown.Turn == turn &&
                group.Waypoints.Count == mover.Route.Count && RouteLine.Matches(shown.Points, mover.Route)) return;
            _routeShown[mover] = new RouteShown { Points = RouteLine.Capture(mover.Route), Turn = turn };
            group.Waypoints.Clear();
            // Counted on from the group's own longitude, each point from the one before, and never wrapped: the route line
            // stays in one piece across the date line.
            var lons = RouteLine.Longitudes(mover.Position, mover.Route.Select(p => p.Point));
            for (int i = 0; i < lons.Count; i++)
                group.Waypoints.Add(GameGeo.Unwrapped(mover.Route[i].Point.Lat, lons[i]));
        }

        // What a group's route line was last drawn from (ShowRoute).
        private struct RouteShown
        {
            public int Turn;
            public GeoPoint[] Points;
        }

        // The latest decoded map may be ahead of the group on screen. Bind
        // direct clicks to the route actually mirrored, even an empty route.
        private ReviewedRoute _selectedRoute;
        internal string PlotCourse(Mover mover, GeoPoint at, bool append)
        {
            var host = Session.SharedCampaign.HostLink;
            return host == null && !_sim.GuestView ? _sim.Missions.Course(mover, at, append)
                : _selectedRoute.Plot(_sim, mover, host, at, append);
        }

        public void SyncRoutes()
        {
            var host = Session.SharedCampaign.HostLink;
            var selected = host != null || _sim.GuestView ? MoverOf(Singleton<CampaignViewModel>.Instance.SelectedGroup) : null;
            bool shown = false;
            // (0.25: one at a time, as Sync.)
            foreach (var entry in _groups)
            {
                try
                {
                    ShowRoute(entry.Key, entry.Value);
                    if (entry.Key == selected)
                    {
                        if (!_selectedRoute.Current(_sim, selected, host))
                            _selectedRoute = new ReviewedRoute(_sim, selected, host);
                        shown = true;
                    }
                    _failing.Worked(entry.Key, RoutePart);
                }
                catch (System.Exception e)
                {
                    // (Tried again next frame, not taken as shown; logged once: Failing.)
                    _routeShown.Remove(entry.Key);
                    Failing(entry.Key, RoutePart, e);
                }
            }
            if (!shown) _selectedRoute = default;
        }

        private GroupOfUnits Create(Mover mover)
        {
            MissionEditorViewModel.Side side = _sim.State.IsPlayerSide(mover.SideId)
                ? MissionEditorViewModel.Side.Blue
                : MissionEditorViewModel.Side.Red;
            CampaignViewModel viewModel = Singleton<CampaignViewModel>.Instance;
            GroupOfUnits group;
            if (mover is TaskForce)
                group = new CampaignShip(viewModel) { Speed = 0f, OnMission = true };
            else if (mover is Flight)
                group = new CampaignAircraft(viewModel) { Speed = 0f, OnMission = true };
            else
                return null;
            // (0.25) The enemy's under the fog as its contact last saw it (UnitCount).
            IEnumerable<string> units = ContactMarkers.UnitsOf(_sim.State, mover);
            if (_sim.GuestView && ContactOf(mover) is Contact contact && contact.Units.Count == 0 &&
                _sim.GuestSymbols != null && _sim.GuestSymbols.TryGetValue(contact.Kind, out var placeholder))
                units = new[] { placeholder };

            group.Name = Label(mover);
            group.GroupSide = side;
            // The flag. CampaignAircraft hides GroupOfUnits.Nation with its own property, so set both.
            string nation = mover.Nation ?? _sim.State.Definition.Side(mover.SideId).nations.FirstOrDefault();
            group.Nation = nation;
            if (group is CampaignAircraft air)
                air.Nation = nation;
            var gameUnits = new ObservableCollection<GameUnit>(units.Select(ini => NewUnit(group, ini)).Where(u => u != null));
            if (gameUnits.Count == 0)
            {
                Plugin.Log.LogWarning($"{mover.Name}: none of its units are known to the game; not shown on the map.");
                return null;
            }
            group.Units = gameUnits;
            group.GroupCategory = gameUnits[0].Category;
            group.VisualType = mover is Flight
                ? (gameUnits[0].Category == UnitCategory.Helicopters ? MapVisualType.Helicopter : MapVisualType.Air)
                : (gameUnits.All(u => u.Category == UnitCategory.Submarines) ? MapVisualType.Submarine : MapVisualType.Surface);
            group.GroupFormationType = mover is Flight ? MissionEditorViewModel.FormationType.Vic : MissionEditorViewModel.FormationType.Circle;
            var (posture, brush) = CampaignMain.GetVisualPostureAndColour(side);
            group.VisualPosture = posture;
            group.UnitColorBrush = brush;
            Place(mover, group, always: true);
            group.SetupFormation();
            return group;
        }

        // A game unit for the map symbol and the bottom bar, as the game's own campaign spawns them.
        private static GameUnit NewUnit(GroupOfUnits group, string unitIni)
        {
            SimpleObjectParameters parameters = UnitCatalog.Find(unitIni).Parameters;
            if (parameters == null)
                return null;
            // (0.25) The game leaves a unit's variants null with neither a <unit>_variants.ini nor a _squadrons.ini (a
            // unit from another mod), and empty with a file of no entries: named by its file then, in the group's nation.
            VariantInfo? first = parameters._variants?.Values.Cast<VariantInfo?>().FirstOrDefault();
            var unit = new GameUnit(group, unitIni)
            {
                UnitType = new UnitType(parameters) { IniName = unitIni },
                VariantAndName = first is VariantInfo variant
                    ? new UnitVariant(variant) { VariantId = 0 }
                    : new UnitVariant { VariantId = 0, UnitName = unitIni, ShortName = unitIni, DefaultName = unitIni, NationId = group.Nation },
                ParentUnitGroup = group,
            };
            unit.Category = parameters._objectType switch
            {
                ObjectBase.ObjectType.Submarine => UnitCategory.Submarines,
                ObjectBase.ObjectType.Aircraft => UnitCategory.Aircrafts,
                ObjectBase.ObjectType.Helicopter => UnitCategory.Helicopters,
                _ => UnitCategory.Vessels,
            };
            return unit;
        }
    }
}
