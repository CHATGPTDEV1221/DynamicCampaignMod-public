using System.Collections.Generic;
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
    // (Rework O3: the dead-reckoning hint is an arrow only) Under the fog, for each enemy contact the player's map shows out of
    // sight with a known, moving track: a thin dashed arrow from its last-seen marker along its last tracked course to where that track would
    // have it now (Core/Intel/ContactAge.Reckoned: ContactBriefing.Believed's run at the track's map speed, capped at its kind's reach, a ship's
    // stopped at the coast). No arrow without a course, stopped, in sight, held as a datum (only the cone shows: ContactMarkers.HeldAsDatum),
    // or once no longer shown (an air contact after its hour); nothing with the fog off. In the hostile contact colour at the contact's age
    // step's opacity (as its symbol, ContactMarkers.Visibility), the datum line's thin stroke, a small solid head. The marker stays where last
    // seen: the arrow is the only hint of where it may be. Hidden under the deployment scene.
    // (The performance rule: no per-frame recomputation) Refresh, each UI tick, compares three numbers and returns: the sweep's
    // count (Detection.Revision, which a battle's sightings bump too), the fog's switch, and the game time of the next redraw
    // (the next RedrawMinutes edge of game time, as the arrows grow with it, or sooner: an air contact's lapse, a tracked contact's in-sight
    // edge); and redraws at most every MinRedrawSeconds of real time on the clock alone (at fast forward the game minutes fly). A redraw reuses
    // the arrows' lines and hands to the globe again only an arrow whose ends or step changed (each slot keeps what it drew); the ids that have something to
    // show them by are gathered once a sweep (HasMarker), not looked for per contact.
    internal sealed class ReckonLayer
    {
        private const double RedrawMinutes = 5, MinRedrawSeconds = 0.5;
        // The head's wings: this share of the arrow, between these lengths (nm), at this angle off the shaft.
        private const double HeadShare = 0.15, HeadMinNm = 2, HeadMaxNm = 12, HeadAngleDeg = 25;
        // An arrow's end moved less than this (nm) and its step the same: not baked again.
        private const double MovedNm = 0.05;

        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private int _revision = -1, _idsRevision = -1;
        private long _next;
        private bool _fog, _hidden;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        // One arrow's lines, kept, and what they last drew (its contact's id, its ends, its step).
        private sealed class Slot
        {
            public BakedLine Shaft, Head;
            public int Id = -1;
            public GeoPoint From, To;
            public AgeStep Step;
            public bool Visible;
        }

        private readonly List<Slot> _slots = new List<Slot>();
        // (The groups at sea or in the air and in port, by id, gathered once a sweep; the movers' kept list for it.)
        private readonly HashSet<int> _groupIds = new HashSet<int>();
        private readonly List<Mover> _movers = new List<Mover>();
        private int _shown;
        private SolidColorBrush[] _brushes;

        public ReckonLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        // (MapPerf: the arrows drawn at the last redraw, the redraws so far and the arrows baked so far.)
        public int Shown => _shown;
        public int Redraws { get; private set; }
        public int Baked { get; private set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _lines = null;
            _slots.Clear();
            _shown = 0;
            _brushes = null;
            _revision = _idsRevision = -1;
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            if (Hidden != _hidden)
            {
                _hidden = Hidden;
                _root.Visibility = Hidden ? Visibility.Collapsed : Visibility.Visible;
                // ((Globe map, package 3) Its lines on the globe looked at again: shown or hidden with the root.)
                GlobeLines.Restyle(GlobeLines.Intel);
                // (Nothing followed while hidden: redrawn at once when shown again.)
                _revision = -1;
            }
            if (Hidden)
                return;
            MapBase map = _panel.ParentMap;
            if (map == null)
                return;
            CampaignState state = _sim.State;
            bool fog = state.Definition.fogOfWar;
            int revision = _sim.GuestView ? _sim.GuestIntelRevision : _sim.Detection.Revision;
            if (revision == _revision && fog == _fog && state.Now.Ticks < _next)
                return;
            // (A new sweep, a battle's sightings or the fog switched: at once; the clock's edge alone: not more often than MinRedrawSeconds.)
            if (revision == _revision && fog == _fog && _clock.Elapsed.TotalSeconds < MinRedrawSeconds)
                return;
            _clock.Restart();
            _revision = revision;
            _fog = fog;
            long every = (long)(System.TimeSpan.TicksPerMinute * RedrawMinutes);
            _next = (state.Now.Ticks / every + 1) * every;
            Redraw(map, state, fog);
        }

        private void Redraw(MapBase map, CampaignState state, bool fog)
        {
            Redraws++;
            int n = 0;
            if (fog)
            {
                if (_idsRevision != _revision)
                {
                    // (Once a sweep: which ids have a group to show them by, at sea, in the air or in port.)
                    _idsRevision = _revision;
                    _groupIds.Clear();
                    state.MoversInto(_movers);
                    foreach (Mover m in _movers)
                        _groupIds.Add(m.Id);
                    foreach (TaskForce t in state.TaskForces)
                        _groupIds.Add(t.Id);
                    _movers.Clear();
                }
                SideIntel intel = state.IntelOf(state.PlayerSideId);
                foreach (Core.State.Contact contact in intel.Contacts.Values)
                {
                    if (!HasMarker(state, contact))
                        continue;
                    // (The next redraw no later than an air contact's lapse, nor a tracked contact's in-sight edge, where an
                    // arrow goes or comes.)
                    if (contact.Kind == ContactKind.Air)
                        Sooner(contact.LastSeen.AddHours(Detection.GoneAirHours).Ticks + 1, state);
                    if (contact.CourseDeg != null && ContactAge.InSight(contact, state.Now))
                        Sooner(contact.LastSeen.AddHours(ContactAge.InSightHours).Ticks + 1, state);
                    if (!ContactAge.Reckoned(contact, state.Now, _sim.Nav, out GeoPoint to))
                        continue;
                    Draw(map, n++, contact, to, ContactAge.StepOf(contact, state.Now));
                }
            }
            for (int i = n; i < _slots.Count; i++)
                if (_slots[i].Visible)
                {
                    _slots[i].Visible = false;
                    _slots[i].Id = -1;
                    _slots[i].Shaft.Visibility = _slots[i].Head.Visibility = Visibility.Collapsed;
                }
            _shown = n;
        }

        private void Sooner(long ticks, CampaignState state)
        {
            if (ticks > state.Now.Ticks && ticks < _next)
                _next = ticks;
        }

        // The i-th slot's arrow for `contact` to `to`: baked again only when its contact, its ends or its step changed.
        private void Draw(MapBase map, int i, Core.State.Contact contact, GeoPoint to, AgeStep step)
        {
            Slot slot = SlotAt(map, i);
            GeoPoint from = contact.Position;
            if (!slot.Visible)
            {
                slot.Visible = true;
                slot.Shaft.Visibility = slot.Head.Visibility = Visibility.Visible;
            }
            if (slot.Id == contact.MoverId && slot.Step == step && GeoPoint.DistanceNm(slot.From, from) < MovedNm && GeoPoint.DistanceNm(slot.To, to) < MovedNm)
                return;
            if (slot.Step != step || slot.Id < 0)
            {
                SolidColorBrush brush = Brush(step);
                slot.Shaft.Stroke = brush;
                slot.Head.Stroke = brush;
            }
            slot.Id = contact.MoverId;
            slot.Step = step;
            slot.From = from;
            slot.To = to;
            Baked++;
            double length = GeoPoint.DistanceNm(from, to), back = GeoPoint.BearingDeg(to, from);
            double wing = System.Math.Max(HeadMinNm, System.Math.Min(HeadMaxNm, length * HeadShare));
            slot.Shaft.Locations = new[] { GameGeo.PositionAlong(from, from), GameGeo.PositionAlong(from, to) };
            slot.Head.Locations = new[]
            {
                GameGeo.PositionAlong(from, GeoPoint.Offset(to, back - HeadAngleDeg, wing)), GameGeo.PositionAlong(from, to),
                GameGeo.PositionAlong(from, GeoPoint.Offset(to, back + HeadAngleDeg, wing)),
            };
        }

        // Shown on the player's map as a contact now (ContactMarkers.Enemies' rules, without making its list): not lapsed (an air contact's
        // hour), not held as a datum, and with something to show it by (what it saw of the group, else the group at sea, in the air or in
        // port: the ids gathered once a sweep).
        private bool HasMarker(CampaignState state, Core.State.Contact contact) =>
            !ContactMarkers.Lapsed(state, contact) && !ContactMarkers.HeldAsDatum(state, contact.MoverId)
            && (contact.Name != null && contact.SideId != null || _groupIds.Contains(contact.MoverId));

        // The i-th slot, its lines made the first time (the datum line's stroke: 1 px, a fine dash for the shaft).
        private Slot SlotAt(MapBase map, int i)
        {
            if (i < _slots.Count)
                return _slots[i];
            var slot = new Slot
            {
                Shaft = MapBinding.Bind(new BakedLine { StrokeThickness = 1f, StrokeDashArray = "4,3", IsHitTestVisible = false, Visibility = Visibility.Collapsed }),
                Head = MapBinding.Bind(new BakedLine { StrokeThickness = 1.2f, IsHitTestVisible = false, Visibility = Visibility.Collapsed }),
            };
            // ((Globe map, package 3) On the globe the game's own lines (GlobeLines' "intel" group).)
            slot.Shaft.GlobeGroup = slot.Head.GlobeGroup = GlobeLines.Intel;
            slot.Shaft.ParentMap = map;
            slot.Head.ParentMap = map;
            _lines.Children.Add(slot.Shaft);
            _lines.Children.Add(slot.Head);
            _slots.Add(slot);
            return slot;
        }

        // The hostile contact colour (as the datums') at the step's opacity (ContactAge.Opacity) of the datum line's alpha.
        private SolidColorBrush Brush(AgeStep step)
        {
            if (_brushes == null)
            {
                Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
                _brushes = new SolidColorBrush[3];
                foreach (AgeStep s in new[] { AgeStep.Fresh, AgeStep.Stale, AgeStep.Old })
                    _brushes[(int)s] = new SolidColorBrush(Color.FromArgb((byte)(200 * ContactAge.Opacity(s)), hostile.R, hostile.G, hostile.B));
            }
            return _brushes[(int)step];
        }
    }
}
