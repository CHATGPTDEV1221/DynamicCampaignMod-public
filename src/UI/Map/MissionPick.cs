using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using MapControl;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Map
{
    // Placing a patrol, hunt, search or combat air patrol area on the map (the MISSION panel's sizes and Draw area…, OrdersMenu.Entries), as the
    // game's map tools are used: an interaction state pushed onto the campaign map's state manager, so the map's clicks
    // are its own while it lasts. The area follows the mouse (WaypointLayer draws Preview, every frame); a left click
    // places it and the mission is given at the next frame (Frame): the game's broker hands the first hit's mouse-down on
    // to what lies under it, which checks DrawingTools.InUse, so the state must still be there (a base marker would select
    // its base). A right click calls it off, also at the next frame, as the game's ring tool; so does Esc (Game/Patches/
    // PauseMenuPatch: the campaign's Esc would open the pause menu). Its task force is selected on the map when it
    // begins (from the task force panel it may not be: Select); it ends by itself when that task force can't take the
    // mission any more or another group is selected (Frame), and with anything that ends the map tools
    // (DrawingTools.EndTool: another tool, a screen opening). The bottom bar says what the click will do (Hint).
    // (0.24, custom patrol routes) "Draw area...": each left click adds a corner (3 to 12; the polygon so far and the mouse
    // as the next corner are drawn: Preview); a double-click or Enter closes it and gives the mission (Frame), a right-click or Esc
    // calls it off. The corners of a given area are dragged by WaypointLayer.
    // (Rework F0: choosing a chip no longer fires the order immediately) What is placed is no longer given at once: it becomes the
    // Draft, drawn dashed on the map and previewed in the MISSION panel, whose Order button gives it (Give) and Cancel drops it.
    internal static class MissionPick
    {
        // The pick under way, while its state is the map's current one.
        private static PickState Current =>
            Singleton<CampaignViewModel>.InstanceExists() && Singleton<CampaignViewModel>.Instance.StateManager?.CurrentState.Value is PickState state
                ? state : null;

        public static bool Active => Current != null;

        // The area to draw where the mouse is (null: none yet, or no pick). (0.24) Drawing an area: the corners clicked so far and the
        // mouse as the next, closed up.
        public static GroupMission Preview
        {
            get
            {
                PickState state = Current;
                if (state != null && state.Draw)
                {
                    var corners = state.Corners.ToList();
                    if (!state.Closed && state.At != null)
                        corners.Add(state.At.Value);
                    return corners.Count < 2 ? null : new GroupMission { Kind = state.Kind, Point = DrawnAreas.Centre(corners), AreaNm = DrawnAreas.HalfSideNm(corners), Area = corners };
                }
                GeoPoint? at = state?.Placed ?? state?.At;
                return at == null ? null : new GroupMission { Kind = state.Kind, Point = at.Value, AreaNm = state.AreaNm };
            }
        }

        // The task force or flight being given the mission, and the bottom bar's line for it.
        public static Mover Mover => Current?.Mover;

        // ((Rework Q4.1) What Hint says as an integer, for the bottom bar's idle tick: Hint makes a string each time.)
        public static int HintVersion => Current == null ? 0 : Current.Corners.Count * 31 + (int)Current.Kind * 7 + (Current.Limit ? 3 : 0) + (Current.Draw ? 5 : 0) + 1;

        public static string Hint => Current == null ? null
            : Current.Limit
                ? $"Click the corners of the area its commander must not go past ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}; {Current.Corners.Count} so far) · double-click or Enter to close it · right-click or Esc to cancel"
            : Current.Draw
                ? $"Click the corners of the {NameOf(Current.Kind)} area ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}; {Current.Corners.Count} so far) · double-click or Enter to close it · right-click or Esc to cancel"
                : $"Click the map for the {NameOf(Current.Kind)} area · right-click or Esc to cancel";

        private static string NameOf(MissionKind kind) =>
            kind switch { MissionKind.Hunt => "hunt", MissionKind.Cap => "combat air patrol", MissionKind.Search => "search", MissionKind.TankerStation => "tanker station", _ => "patrol" };

        // Selects a task force or flight on the map (CampaignUI).
        internal static Action<Mover> Select = _ => { };

        // `relieved`: a combat air patrol or search kept manned (0.24, the MISSION panel's "Keep relieved", Sim/Reliefs). `draw` (0.24,
        // "Draw area..."): the player clicks the corners of the area (3 to 12) instead of its centre; a double-click or Enter closes it.
        public static string Begin(CampaignSim sim, Mover mover, MissionKind kind, double areaNm = Missions.AreaNm, bool relieved = false, bool draw = false)
        {
            if (!OrdersMenu.CanTakeMission(sim, mover))
                return $"{mover.Name} can't be given a mission now.";
            InteractionStateManager manager = Singleton<CampaignViewModel>.InstanceExists() ? Singleton<CampaignViewModel>.Instance.StateManager : null;
            if (manager == null)
                return "The map can't take a mission area now.";
            // Selected, so the bottom bar shows the hint and the pick lasts until another group is picked. ((1.0.4) Not a flight still on the
            // ground (its stand-in, Missions.Ground: nothing on the map to select); its pick lasts until placed, called off or it can't take it.)
            if (!(mover is Flight { OnGround: not null }))
                Select(mover);
            DrawingTools.Leave(manager);
            manager.PushState(new PickState(sim, mover, kind, areaNm, manager) { Relieved = relieved, Draw = draw });
            return null;
        }

        // ((Rework F1) The commander's "don't go past" area, drawn corner by corner as a Draw area… is: closed, handed to LimitDrawn (the MISSION
        // panel sets it on the commander's steering), never a mission draft. A group in port may be given one (no mission is given).)
        public static Action<Mover, List<GeoPoint>> LimitDrawn;

        // ((Audit L58) The map's screen gone (OrdersMenu.Forget): its hooks let go of, set again by the next screen.)
        internal static void ForgetScreen()
        {
            Select = _ => { };
            LimitDrawn = null;
        }

        public static string BeginLimit(CampaignSim sim, TaskForce group)
        {
            // ((Rework M1a) In Career, only one of the player's command: Sim/Career.Commands.)
            // ((Tutorial lessons) And one the lessons opened: Career.MayOrder.)
            if (group == null || !Career.MayOrder(sim.State, group) || !sim.State.TaskForces.Contains(group))
                return "Only one of our task forces has a commander to limit.";
            InteractionStateManager manager = Singleton<CampaignViewModel>.InstanceExists() ? Singleton<CampaignViewModel>.Instance.StateManager : null;
            if (manager == null)
                return "The map can't take an area now.";
            Select(group);
            DrawingTools.Leave(manager);
            manager.PushState(new PickState(sim, group, MissionKind.Patrol, Missions.AreaNm, manager) { Draw = true, Limit = true });
            return null;
        }

        // Called off (right-click, Esc, a stale pick): back to the map's own state.
        public static void Cancel()
        {
            PickState state = Current;
            state?.Manager.PopState<PickState>(normal: false);
        }

        // Every frame: a placed area becomes the mission; a pick whose task force can't take it any more, or with another
        // group selected, ends.
        public static void Frame(object selectedMover)
        {
            PickState state = Current;
            if (state == null)
                return;
            if (state.CalledOff)
            {
                Cancel();
                return;
            }
            // Enter closes the area being drawn (3 corners at least).
            if (state.Draw && state.Corners.Count >= DrawnAreas.MinCorners && CampaignUI.MapShortcutAllowed && (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return) || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter)))
                state.Closed = true;
            if (state.Placed is GeoPoint || state.Closed)
            {
                // A drawn area: its corners, and its centre for the point.
                List<GeoPoint> drawn = state.Closed ? state.Corners.ToList() : null;
                GeoPoint at = state.Placed ?? DrawnAreas.Centre(state.Corners);
                Cancel();
                // ((Rework F1) A commander's limit: to the panel, not a draft.)
                if (state.Limit)
                {
                    if (drawn != null)
                        LimitDrawn?.Invoke(state.Mover, drawn);
                    return;
                }
                // ((Rework F0: choosing a chip no longer fires the order immediately) Placed, it is a draft: drawn dashed on the map
                // (WaypointLayer), previewed in the MISSION panel, given by its Order button (Give), dropped by its Cancel.)
                Draft = new GroupMission { Kind = state.Kind, Point = at, AreaNm = state.AreaNm, Area = drawn };
                DraftMover = state.Mover;
                _intent = state.Intent;
                return;
            }
            // ((Rework F1) A limit is drawn for a group in port too: only another group selected ends it.)
            if (!state.Limit && !OrdersMenu.CanTakeMission(state.Sim, state.Mover)
                || !ReferenceEquals(selectedMover, state.Mover) && !(state.Mover is Flight { OnGround: not null }))
                Cancel();
        }

        // (Rework F0) The area placed for a mission not yet ordered (null: none), and whose it is. Dropped by the panel (DropDraft) when it
        // shows another unit, closes, cancels or orders it; a new pick replaces it once placed.
        public static GroupMission Draft { get; private set; }
        public static Mover DraftMover { get; private set; }
        private static Core.Multiplayer.MissionIntent _intent;
        private static readonly Core.Multiplayer.MissionSubmission _submission = new();
        internal static bool Waiting => _submission.Waiting(Draft);

        internal static void Rebind(Flight before, Flight current)
        {
            if (DraftMover == before) DraftMover = current;
            if (Current is PickState pick && pick.Mover == before) pick.Mover = current;
        }

        public static void DropDraft()
        {
            Draft = null;
            DraftMover = null;
            _intent = null;
            _submission.Sent = null;
        }

        // (Rework F0) A dashed line on the map from a unit to the place of a choice made in the MISSION panel and not yet ordered (the convoy
        // to escort, the base to strike): WaypointLayer draws it while the unit is selected. Set and cleared by the panel.
        public static Mover AimMover;
        public static GeoPoint? Aim;

        // (Rework F0) The draft given as its mission, as a placed area was at once before (relieved: the panel's Keep relieved as it is
        // now): null when given, else why not (shown as the game's alert by the panel). Shared drafts remain until the host confirms the order.
        public static string Give(CampaignSim sim)
        {
            GroupMission draft = Draft;
            Mover mover = DraftMover;
            if (draft == null || mover == null)
                return "Place the area on the map first.";
            if (Waiting) return "Waiting for the host to confirm this mission.";
            if (_intent != null && !_intent.Current(sim, mover, Game.Session.SharedCampaign.HostLink))
            {
                if (sim.GuestView && sim.RemoteSeat?.InputReady != true) return "Wait for a current map before reviewing the draft.";
                _intent = new Core.Multiplayer.MissionIntent(sim, mover, Game.Session.SharedCampaign.HostLink);
                return "Orders changed. Review this draft and the current mission. Press Order again to replace it, or Cancel.";
            }
            if (!OrdersMenu.CanTakeMission(sim, mover))
                return $"{mover.Name} can't be given a mission now.";
            // ((Tutorial lessons, the lock in the UI) An area mission the lessons have not opened ("order:search", the panel's entry key): their
            // line. Its chip was greyed (Tutorial.LessonGates.Grey); this is for a draft placed before a lesson changed.)
            string kind = draft.Kind == MissionKind.TankerStation ? "station" : draft.Kind.ToString().ToLowerInvariant();
            if (Tutorial.LessonGates.Refused(sim.State, Tutorial.LessonGates.Order(kind), $"The {NameOf(draft.Kind)} order") is string locked)
                return locked;
            if (sim.GuestView)
            {
                _submission.Sent = draft;
                string error = sim.Decide(new Core.Multiplayer.Decision
                {
                    Kind = mover is Flight { OnGround: not null } ? "ground-mission" : "mission",
                    Id = mover.Id, Key = kind, Count = draft.Area == null ? (int)draft.AreaNm : 0,
                    Lat = draft.Point.Lat, Lon = draft.Point.Lon, On = OrdersMenu.KeepRelieved, Areas = draft.Area?.ToArray()
                }, result =>
                {
                    if (!_submission.Finish(draft, Draft)) return;
                    if (result == null) DropDraft();
                    else Game.Session.GameAlerts.Raise("The mission was not confirmed. Review the draft and current orders.");
                });
                if (error != null) _submission.Finish(draft, Draft);
                return error;
            }
            Missions missions = sim.Missions;
            bool relieved = OrdersMenu.KeepRelieved;
            string refused = mover is Flight flight ? (draft.Kind == MissionKind.Search ? missions.Search(flight, draft.Point, draft.AreaNm, relieved, draft.Area)
                    : draft.Kind == MissionKind.TankerStation ? missions.TankerStation(flight, draft.Point) : missions.Cap(flight, draft.Point, relieved, draft.Area))
                : draft.Kind == MissionKind.Hunt ? missions.Hunt((TaskForce)mover, draft.Point, draft.AreaNm, draft.Area) : missions.Patrol((TaskForce)mover, draft.Point, draft.AreaNm, draft.Area);
            // ((Rework F1, the detach rule) A task force given this mission is the player's now.)
            // ((Rework F2) And a flight one of his commanders flew.)
            if (refused == null || !Core.Multiplayer.SharedRecovery.OwnsCampaign(sim)) DropDraft();
            if (refused == null && mover is TaskForce or Flight)
                sim.State.Command?.Detach(sim.State, mover.Id);
            return refused;
        }

        private sealed class PickState : InteractionState
        {
            public readonly CampaignSim Sim;
            public readonly InteractionStateManager Manager;
            public Mover Mover;
            public readonly Core.Multiplayer.MissionIntent Intent;
            public readonly MissionKind Kind;
            // The box's half side chosen (Missions.Sizes).
            public readonly double AreaNm;
            // Kept manned once given (Missions.Cap, Search).
            public bool Relieved;
            // Drawing an area (0.24): the corners clicked so far, and whether it is closed (given at the next frame).
            public bool Draw, Closed;
            // ((Rework F1) A commander's "don't go past" area, not a mission: MissionPick.BeginLimit.)
            public bool Limit;
            public readonly List<GeoPoint> Corners = new List<GeoPoint>();
            // Where the mouse is, and where the area was placed (given at the next frame).
            public GeoPoint? At, Placed;
            // Right-clicked: ended at the next frame too (the mouse-down still goes on to what lies under it).
            public bool CalledOff;

            public PickState(CampaignSim sim, Mover mover, MissionKind kind, double areaNm, InteractionStateManager manager)
            {
                AreaNm = kind == MissionKind.Cap || kind == MissionKind.TankerStation ? Missions.CapOrbitNm / Math.Sqrt(2) : areaNm;
                Sim = sim;
                Mover = mover;
                if (sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim))
                    Intent = new Core.Multiplayer.MissionIntent(sim, mover, Game.Session.SharedCampaign.HostLink);
                Kind = kind;
                Manager = manager;
                CursorName = "drawcircle";
            }

            public override HitTestResultBehavior MouseAction(object v, RoutedEventArgs args, GeoPosition mousePosition, MapBase map, ref bool handled)
            {
                if (Game.Session.SharedCampaign.PanelHit)
                {
                    handled = true;
                    return HitTestResultBehavior.Stop;
                }
                // The wheel zooms the map as ever.
                if (args is MouseWheelEventArgs)
                    return base.MouseAction(v, args, mousePosition, map, ref handled);
                if (Placed != null || Closed || CalledOff)
                {
                    handled = true;
                    return HitTestResultBehavior.Stop;
                }
                At = GameGeo.FromGame(mousePosition._latitude, mousePosition._longitude);
                if (args is MouseButtonEventArgs button)
                {
                    if (button.RightButton == MouseButtonState.Pressed)
                        CalledOff = true;
                    else if (button.LeftButton == MouseButtonState.Pressed)
                    {
                        if (!Draw)
                            Placed = At;
                        // A double-click closes the area (its first click was the last corner); a click on the corner just placed adds none.
                        else if (button.ClickCount >= 2)
                            Closed = Corners.Count >= DrawnAreas.MinCorners;
                        else if (Corners.Count < DrawnAreas.MaxCorners && (Corners.Count == 0 || GeoPoint.DistanceNm(Corners[Corners.Count - 1], At.Value) > 0.5))
                            Corners.Add(At.Value);
                    }
                    handled = true;
                }
                return HitTestResultBehavior.Stop;
            }
        }
    }
}
