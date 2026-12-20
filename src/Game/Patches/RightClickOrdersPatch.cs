using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Session;
using DynamicCampaignMod.UI.Map;
using SeapowerUI;
using HarmonyLib;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;

namespace DynamicCampaignMod.Game.Patches
{
    // Right-click orders as on the tactical map: with a task force or flight of ours selected, right-click plots a new course
    // there, Shift+right-click adds a waypoint (a course ends any mission, Missions.Course; missions come from the MISSION button,
    // UI/Map/OrdersMenu). The game's own handler snaps orders to its waypoint network (none in our campaigns). A flight
    // right-clicked onto a base marker of ours goes to the airfield it shows (0.22.1: MarkerField).
    // A right-click on another group of ours at sea opens the orders on that group instead (0.20: merge, follow,
    // rendezvous, escort a convoy; a flight's cover), once the button is up (OrdersMenu.OpenOnRelease); Shift+right-click
    // there still adds a waypoint. So does a task force's on an enemy port or naval base: Sail here, or Invade it (0.20:
    // the player selects a fleet and right-clicks the port it is to invade). What was clicked is `v`: the game's map
    // broker (InteractionStateBroker.HandledEvent) hit-tests the map under the pointer and calls this for each element hit,
    // top-most first, with the DataContext of the nearest element up from the one hit (its FindViewModel). A group's map
    // symbol (its icon, its name and the transparent square over them: CampaignMapView's MapUnits template) gives its
    // GroupOfUnits (MapMirror.MoverOf); a convoy's dot gives the convoy itself (UI/Map/ConvoyLayer makes it the dot's
    // DataContext); a base's marker, its BaseDefinition (UI/Map/BaseLayer, likewise; a port with its airfield, the port's); the
    // open map, the map's own view model. Only the top-most element counts: returning Stop ends the hit test there; (0.25)
    // but the selected group's own symbol, which returns Continue, so the element under it counts.
    // A right-click on the selected unit's own symbol, with no other menu under it, or on a unit of ours with nothing selected (it is then selected),
    // opens that unit's own orders (OrdersMenu.OwnEntries); Shift+right-click still adds a waypoint. ((The menu opens
    // for every unit of ours) Any unit of ours, also one with no order to take (a convoy, an airlift or unarmed flight, a flight going home with no
    // tanker in reach): its name and Details… (OrdersMenu.HasOwnMenu), where its own symbol used to give it a course right beside it, and nothing
    // selected, nothing at all. In Career one outside his command, selected and right-clicked on its own symbol, gets that menu with the line why.
    [HarmonyPatch(typeof(CampaignViewModel.CampaignDefaultInteractionState),
        nameof(CampaignViewModel.CampaignDefaultInteractionState.MouseAction))]
    internal static class RightClickOrdersPatch
    {
        // MouseAction runs once per map element under the cursor for the same click; act on it once.
        private static RoutedEventArgs _lastClick;
        // The click that hit the selected unit's own symbol (looked through: what lies under it comes first).
        private static RoutedEventArgs _ownSymbol;

        // (0.22: an exception of ours never reaches the game's input handling, whose hit test it would break: logged once, the
        // game's own handling then.)
        private static bool _failedLogged;

        private static bool Prefix(CampaignViewModel.CampaignDefaultInteractionState __instance, object v, RoutedEventArgs args,
            GeoPosition mousePosition, MapControl.MapBase map, ref HitTestResultBehavior __result)
        {
            // ((Globe map, step 1: a total conversion, no more old map) A right-click beside the globe: the game's
            // point there is the globe's edge, a quarter of the world from the centre. No course there: the game's own handling, which refuses
            // it (InteractionState.IsOffDisc), as it is. Never true on the flat map; a fast-forward's own refusal below still comes first.)
            try
            {
                if (map != null && map.IsPointerOffDisc && !FastForwarding.Active && args is MouseEventArgs offDisc && offDisc.RightButton == MouseButtonState.Pressed)
                    return true;
                return Handle(__instance, v, args, mousePosition, ref __result);
            }
            catch (System.Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogError($"Right-click orders: {e}");
                _failedLogged = true;
                if (SharedCampaign.Guest) { __result = HitTestResultBehavior.Stop; return false; }
                return true;
            }
        }

        private static bool Handle(CampaignViewModel.CampaignDefaultInteractionState __instance, object v, RoutedEventArgs args,
            GeoPosition mousePosition, ref HitTestResultBehavior __result)
        {
            if (!CampaignSession.Active)
                return true;
            // ((Rework E2: no control except STOP) No click on the map at all while a fast-forward runs: selection nor orders.)
            if (FastForwarding.Active || SharedCampaign.PanelHit)
            {
                __result = HitTestResultBehavior.Stop;
                return false;
            }
            var mouse = args as MouseEventArgs;
            if (mouse == null || mouse.RightButton != MouseButtonState.Pressed)
                return true;
            // No orders on the deployment scene (the campaign is stopped and its groups are hidden), nor while a group is being
            // split (0.21: its panel holds the clock).
            if (CampaignSession.UI?.Deploying == true || CampaignSession.UI?.Splitting == true)
            {
                __result = HitTestResultBehavior.Stop;
                return false;
            }

            // Mouse moves with the right button held also arrive here; only the press gives an order.
            Mover mover = CampaignSession.Mirror.MoverOf(__instance.ViewModel?.SelectedGroup);
            if (mover != null && SharedCampaign.Reserved(mover.Id) &&
                !(mover is Flight receiver && OrdersMenu.CanBeRefuelled(CampaignSession.Sim, receiver)))
            {
                GameAlerts.Raise("This unit cannot take orders right now.");
                __result = HitTestResultBehavior.Stop;
                return false;
            }
            // ((Tutorial lessons) A unit the lessons have not opened, selected and right-clicked on its own symbol: its own
            // menu with every order grey and the lesson that opens it. Anywhere else the line below refuses the click, as before.
            if (args is MouseButtonEventArgs && !ReferenceEquals(args, _lastClick) && mover != null
                && !Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)
                && UI.Tutorial.LessonGates.OwnGreyMenu(CampaignSession.Sim.State, mover, CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce)
                && OrdersMenu.HasOwnMenu(CampaignSession.Sim, mover))
            {
                _lastClick = args;
                OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover);
                __result = HitTestResultBehavior.Stop;
                return false;
            }
            // ((Rework M1a: orders only inside the command) In Career, one of ours outside the player's command takes no course: the
            // line why, once a click.)
            if (args is MouseButtonEventArgs && !ReferenceEquals(args, _lastClick) && mover != null
                && Core.Sim.Career.OutsideText(CampaignSession.Sim.State, mover) is string outside)
            {
                _lastClick = args;
                GameAlerts.Raise(outside);
                // ((The menu opens for every unit of ours) On its own symbol: its own menu as well, its name and
                // Details… (looking is never locked), no order; the line above says why. Anywhere else, the line alone as before.)
                if (!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)
                    && ReferenceEquals(CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce, mover) && OrdersMenu.HasOwnMenu(CampaignSession.Sim, mover))
                    OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover);
                __result = HitTestResultBehavior.Stop;
                return false;
            }
            if (args is MouseButtonEventArgs && !ReferenceEquals(args, _lastClick) && mover != null
                && Core.Sim.Career.MayOrder(CampaignSession.Sim.State, mover))
            {
                Mover clicked = CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce;
                // (0.25) The selected group's own symbol (its icon, name and square, each hit in turn) is looked through:
                // the hit test goes on to what lies under it, another group's symbol (a group met for a rendezvous, followed, covered
                // by a flight: drawn on top of each other) or the map, which gives the course as before. Stopped there, the click on
                // a stack gave the selected group a course to it (its mission ended) instead of the orders menu on the other.
                if (ReferenceEquals(clicked, mover))
                {
                    _ownSymbol = args;
                    __result = HitTestResultBehavior.Continue;
                    return false;
                }
                _lastClick = args;
                bool append = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                GeoPoint at = GameGeo.FromGame(mousePosition._latitude, mousePosition._longitude);
                // On another group of ours (its symbol, or a convoy's dot): the orders on it, in a menu.
                if (!append && OrdersMenu.HasMenuOn(CampaignSession.Sim, mover, clicked))
                {
                    // (0.22 R5: a tanker and another flight of ours, either way round: Refuel.)
                    if (clicked is Flight other)
                        OrdersMenu.OpenOnRelease(CampaignSession.Sim, (Flight)mover, other, at);
                    else
                        OrdersMenu.OpenOnRelease(CampaignSession.Sim, mover, (TaskForce)clicked, at);
                    __result = HitTestResultBehavior.Stop;
                    return false;
                }
                // On an enemy port (a task force of ours selected): the naval assault on it, in a menu.
                if (!append && v is BaseDefinition port && OrdersMenu.HasMenuOn(CampaignSession.Sim, mover, port))
                {
                    OrdersMenu.OpenOnRelease(CampaignSession.Sim, (TaskForce)mover, port, at);
                    __result = HitTestResultBehavior.Stop;
                    return false;
                }
                // ((Rework I5: the player picks a beach by right-clicking an enemy coastal cell with a landing group
                // selected) On land of the land war, a group with landing ships selected: Sail here, or Land on this beach, in a menu (not
                // on a base's marker: one of ours still takes the course into it).)
                if (!append && !(v is BaseDefinition) && mover is TaskForce lander && OrdersMenu.HasBeachMenuOn(CampaignSession.Sim, lander, at))
                {
                    OrdersMenu.OpenBeachOnRelease(CampaignSession.Sim, lander, at);
                    __result = HitTestResultBehavior.Stop;
                    return false;
                }
                // Its own symbol, and no other menu under it: its own orders, not a waypoint right beside it.
                if (!append && ReferenceEquals(_ownSymbol, args) && OrdersMenu.HasOwnMenu(CampaignSession.Sim, mover))
                {
                    OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover);
                    __result = HitTestResultBehavior.Stop;
                    return false;
                }
                // (0.22.1: a port and its airfield share one icon, so a flight had to be sent to the exact spot where
                // its planes take off and land) A flight right-clicked onto a base marker flies to the
                // airfield the marker shows, not to the point clicked: a port drawn with its airfield (ColocatedPort, up to 71 nm apart, beyond
                // the 20 nm snap onto a field) or a label far from its icon.
                if (mover is Flight && v is BaseDefinition marker && MarkerField(marker) is BaseDefinition field)
                    at = CampaignSession.Sim.State.Position(field);
                // ((Tutorial lessons, the lock in the UI) A course ("order:course", lesson 4), a waypoint added with Shift ("map.waypoint"): the
                // lessons' line until opened. (A unit they have not opened was refused above, by Career.OutsideText's lesson clause.) ((Lessons 7 to
                // 10) A flight's course its own key, "order:fly", opened by no lesson: LessonGates.CourseOf.)
                if (SharedCampaign.Guest)
                {
                    var error = CampaignSession.Sim.Forward(append ? "append" : "course", mover.Id, at);
                    if (error != null) GameAlerts.Raise(error);
                    __result = HitTestResultBehavior.Stop;
                    return false;
                }
                string refused = Core.Sim.Lessons.Refused(CampaignSession.Sim.State, append && !(mover is Flight) ? UI.Tutorial.LessonGates.Waypoint : UI.Tutorial.LessonGates.CourseOf(mover),
                                                          append ? "Adding a waypoint" : "A course")
                                 ?? CampaignSession.Sim.Missions.Course(mover, at, append);
                if (refused != null)
                    GameAlerts.Raise(refused);
                // ((Rework F1, the detach rule) A course on the map: the task force is the player's now.)
                // ((Rework F2) And a flight one of his commanders flew.)
                else if (mover is TaskForce or Flight)
                    CampaignSession.Sim.State.Command?.Detach(CampaignSession.Sim.State, mover.Id);
            }
            // Nothing selected: a unit of ours with orders to take is selected, its orders at the pointer. (Any
            // unit of ours: one with none, its name and Details….)
            // (Not with a base selected: that shows as a group the mirror knows no unit for. Nor with Shift: no menu, as on the others.)
            if (args is MouseButtonEventArgs && !ReferenceEquals(args, _lastClick) && __instance.ViewModel?.SelectedGroup == null
                && !Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift)
                && (CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce) is Mover own && OrdersMenu.HasOwnMenu(CampaignSession.Sim, own))
            {
                _lastClick = args;
                MissionPick.Select(own);
                OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, own);
            }
            __result = HitTestResultBehavior.Stop;
            return false;
        }

        // The airfield of ours a base marker stands for: the base itself if it is an airfield, else the airfield drawn with it;
        // null if neither, or not ours (a flight is then sent to the point clicked, as before).
        private static BaseDefinition MarkerField(BaseDefinition marker)
        {
            CampaignState state = CampaignSession.Sim.State;
            BaseDefinition field = marker.kind == BaseKind.AirBase ? marker : state.Definition.ColocatedAirfield(marker);
            return field != null && state.IsPlayerSide(state.OwnerOf(field.id)) ? field : null;
        }
    }
}
