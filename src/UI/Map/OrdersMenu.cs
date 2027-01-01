using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;
using Emcon = DynamicCampaignMod.Core.Intel.Emcon;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Map
{
    // (OrderEntry, OrderEntryKind and MissionClass: Map/OrderEntry.cs.)

    // The orders lists of our units (OrderEntry). A unit's missions (Entries), shown since 0.25 in the MISSION panel (the mission
    // context menu became its own draggable panel like the air ops one, UI/Mission/MissionPanel.xaml: the MISSION
    // button of the bottom bar and of the task force panel opens it). A task force's: Patrol an area and Hunt in an area (a size, then a
    // click on the map places it, MissionPick; 0.24: or "Draw area…", the corners clicked, as a flight's Combat air patrol and Search
    // too); Escort, with our convoys at sea nearest first; (rework N5b) with land-attack missiles aboard, the salvo size and Strike base; End mission; Split; Air ops (a carrier's); then its rules of engagement, the
    // current one checked (Missions, Rules). A flight's (0.19.1): Combat air patrol (a click places it), Cover a group (our groups and
    // convoys at sea, nearest first), Search an area (sizes, a click), Strike a base (0.22: enemy bases within its reach, nearest
    // first), End mission. Refusals come up as the game's alerts. Courses stay on the right mouse button, as on the tactical map
    // (Game/Patches/RightClickOrdersPatch); a right-click on another group of ours opens the orders on that group as a context menu
    // at the mouse instead (0.20: OpenOnRelease, OpenOn), one on an enemy port the naval assault on it (0.20: Invade).
    internal static class OrdersMenu
    {
        public const int EscortChoices = 8;

        // Whether the player may give orders now (CampaignUI: not while the deployment scene is up).
        internal static Func<bool> OrdersAllowed = () => true;
        // A group to split asked for (CampaignUI: the sorting panel).
        internal static Action<TaskForce> SplitRequested;
        // A carrier group's AIR OPS asked for (CampaignUI.ShowDeckOps; 0.24).
        internal static Action<TaskForce> AirOpsRequested;
        // (0.25: the MISSION panel) The task force panel's MISSION: the panel for that group, or closed if it shows it already
        // (CampaignUI.ToggleMission).
        internal static Action<Mover> MissionPanelRequested;
        // (The right-click menu: OwnEntries) The panel opened for the unit, on an order if one is named, whether it is up (CampaignUI).
        internal static Func<Mover, MissionClass?, string, bool> MissionPanelOpened;
        // (The right-click menu's "Details…": the unit's DETAILS panel, a task force's or a flight's (CampaignUI).
        internal static Action<Mover> DetailsRequested;

        // (0.24: auto air patrol)The MISSION panel's "Keep relieved" tick: a combat air patrol, cover or search given while it is
        // ticked is kept manned (Sim/Reliefs). Kept for the session. ((1.0.3, A3: unticked by default)
        // Off at the start of each session: no relief flies unless he ticks it.)
        internal static bool KeepRelieved = false;

        // The menu open, if any (closed when the deployment scene opens: Close).
        private static ContextMenu _open;

        // Open, or closed this frame or the last (the Esc that closed it may reach the pause action after: PauseMenuPatch).
        public static bool IsOpen => (_open != null && _open.IsOpen) || UnityEngine.Time.frameCount - _closedFrame <= 1;
        private static int _closedFrame = -10;

        // (A right-click menu still waiting for the button to come up is called off too.)
        public static void Close()
        {
            _onRelease = null;
            if (_open != null)
                _open.IsOpen = false;
            _open = null;
            if (_anchor != null)
                _anchor.ContextMenu = null;
        }

        // What the menu hangs on while open. Noesis shows a context menu only as an element's own: one made in code and opened
        // alone never appeared (0.18: the MISSION button did nothing, nothing logged). As the tactical map's ContextMenuCanvas
        // (MainGameView), a canvas over the whole view with no background, so never hit: a right-click on the map never opens
        // it by itself; ours is opened from code only.
        private static Canvas _anchor;

        // The campaign closed: its view goes, and the anchor with it. (And the old screen's hooks: they held its CampaignUI through
        // the battle; the next screen sets them again.)
        public static void Forget()
        {
            Close();
            _anchor = null;
            OrdersAllowed = () => true;
            SplitRequested = null;
            AirOpsRequested = null;
            MissionPanelRequested = null;
            MissionPanelOpened = null;
            DetailsRequested = null;
            MissionPick.ForgetScreen();
        }

        private static Canvas AnchorIn(FrameworkElement host)
        {
            if (!(host is ContentControl view) || !(view.Content is Panel root))
                return null;
            _anchor ??= new Canvas();
            if (_anchor.Parent != root)
            {
                (_anchor.Parent as Panel)?.Children.Remove(_anchor);
                root.Children.Add(_anchor);
                if (root is Grid grid)
                {
                    Grid.SetRowSpan(_anchor, Math.Max(1, grid.RowDefinitions.Count));
                    Grid.SetColumnSpan(_anchor, Math.Max(1, grid.ColumnDefinitions.Count));
                }
            }
            return _anchor;
        }

        // --- A unit's missions (the MISSION panel) ---------------------------------------------------------------------

        private static OrderEntry E(Mover by, string key, string header, Func<string> order, string tip = null, bool? isChecked = null, bool enabled = true) =>
            new OrderEntry { By = by, Key = key, Header = header, Order = order, Tip = tip, Checked = isChecked, Enabled = enabled };

        // (Rework F0) An entry put under its kind in the MISSION panel, with its line of description (`instant`: acts on the click).
        private static OrderEntry In(this OrderEntry entry, MissionClass kind, string description, bool instant = false)
        {
            entry.Class = kind;
            entry.Description = description;
            entry.Instant = instant;
            return entry;
        }

        // The missions `mover` can be given now, as the MISSION panel lists them (none: it takes no mission, the panel says why). A flight
        // going home at bingo takes none, but may still be refuelled (R5): the tankers only.
        // (Rework F0) Each mission under its kind (OrderEntry.Class) with its line of description; the settings shown with the missions they
        // apply to (Under); the rules of engagement marked (Rule); no section label nor line any more (the panel lays them out itself).
        public static List<OrderEntry> Entries(CampaignSim sim, Mover mover)
        {
            var entries = new List<OrderEntry>();
            // ((Tutorial lessons: nothing is hidden) A unit of his the lessons have not opened: its
            // orders listed as for an open one, every one grey with the lesson that opens it (LessonGates.GreyAll), never an empty menu.)
            if (Tutorial.LessonGates.Locked(sim.State, mover))
            {
                if (TakesMissions(sim, mover))
                {
                    if (mover is Flight locked)
                        FlightEntries(sim, locked, entries);
                    else
                        TaskForceEntries(sim, (TaskForce)mover, entries);
                }
                Tutorial.LessonGates.GreyAll(sim.State, mover, entries);
                return entries;
            }
            if (mover is Flight flight)
            {
                // ((Rework G10) One on front support, out or coming home: its own list.)
                if (sim.Supports.Of(flight) != null && OrdersAllowed() && Career.MayOrder(sim.State, flight) && sim.State.Flights.Contains(flight))
                    FrontEntries(sim, flight, entries);
                else if (CanTakeMission(sim, flight))
                    FlightEntries(sim, flight, entries);
                else if (CanBeRefuelled(sim, flight))
                    entries.Add(RefuelFromEntry(sim, flight));
            }
            else if (mover is TaskForce taskForce && CanTakeMission(sim, taskForce))
                TaskForceEntries(sim, taskForce, entries);
            // ((Tutorial lessons, the lock in the UI: locked entries of an order menu are listed grey with that line) Each entry the
            // lessons have not opened greyed with "Opens in lesson n, <title>." (UI/Lessons/LessonGates; nothing while none run).)
            Tutorial.LessonGates.Grey(sim.State, entries);
            return entries;
        }

        // ((Rework G10) A flight of a squadron on a front: Front support lit under Strike with its front as "your order", the two strike chips greyed
        // with the reason. Given only in AIR OPS: nothing to order here, the panel's one button is Recall.)
        private static void FrontEntries(CampaignSim sim, Flight flight, List<OrderEntry> entries)
        {
            FrontSupport support = sim.Supports.Of(flight);
            entries.Add(E(flight, "strike", "Strike a base", null, FrontSupports.Busy, enabled: false).In(MissionClass.Strike, null));
            entries.Add(E(flight, "strikerail", "Strike a rail target", null, FrontSupports.Busy, enabled: false).In(MissionClass.Strike, null));
            OrderEntry chip = E(flight, "frontsupport", "Front support (under way)", null)
                .In(MissionClass.Strike, "Flies to the front each day, bombs, comes home and re-arms. It was assigned once in AIR OPS: there is nothing to order here but Recall.");
            chip.Short = "Front support";
            GeoPoint at = flight.Mission?.Point ?? support.Point;
            OrderEntry front = E(flight, $"frontsupport:{support.FrontId}", $"{sim.Supports.Name(support.FrontId)} · {GeoPoint.DistanceNm(flight.Position, at):N0} nm", () => null, null, isChecked: true);
            // (No Target: the panel would draw its "this would send it there" line from a flight that can't be ordered there.)
            front.StrikeOrder = sim.Supports.OrderOf(support);
            chip.Children.Add(front);
            entries.Add(chip);
        }

        private static void TaskForceEntries(CampaignSim sim, TaskForce taskForce, List<OrderEntry> entries)
        {
            // The mission under way checked (its choice; its title says so), as the rules are. Patrol and Hunt each offer the box sizes (0.18.2),
            // the one under way checked; the tips on the sizes (in the menu a tip on the item covered its submenu).
            MissionKind? mission = taskForce.Mission?.Kind;
            // (0.24: custom patrol routes) And "Draw area…": click its corners on the map.
            // (Rework F0) A size or Draw area… places the area on the map (MissionPick): a draft, drawn dashed, the panel's Order gives it.
            OrderEntry Area(string key, string header, MissionKind kind, Func<double, string> tip, string drawTip, string description)
            {
                OrderEntry parent = E(taskForce, key, mission == kind ? header + " (under way)" : header, null).In(MissionClass.PatrolSearch, description);
                parent.Inline = true;
                parent.AreaKind = kind;
                bool drawnNow = mission == kind && DrawnAreas.Is(taskForce.Mission);
                foreach (double size in Missions.Sizes)
                {
                    double areaNm = size;
                    bool current = mission == kind && !drawnNow && Math.Abs(Missions.AreaOf(taskForce.Mission) - size) < 0.01;
                    OrderEntry choice = E(taskForce, $"{key}:{size:0}", $"{size * 2:0} nm across{(size == Missions.AreaNm ? " (usual)" : "")}...",
                        () => MissionPick.Begin(sim, taskForce, kind, areaNm), tip(size) + (size == Missions.AreaNm ? " The usual size." : ""), current);
                    choice.Short = $"{size * 2:0} nm";
                    choice.Pick = true;
                    parent.Children.Add(choice);
                }
                OrderEntry draw = E(taskForce, key + ":draw", "Draw area…", () => MissionPick.Begin(sim, taskForce, kind, draw: true), drawTip, drawnNow);
                draw.Pick = true;
                parent.Children.Add(draw);
                return parent;
            }
            entries.Add(Area("patrol", "Patrol an area", MissionKind.Patrol,
                size => $"Then click the map: it sails round a box {size * 2:0} nm across centred there, again and again, until given other orders.",
                $"Then click its corners on the map ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}), double-click or press Enter to close it: it sails round its edge, corner to corner, again and again. "
                + "Drag a corner later to change it.",
                "Sails round an area you place on the map, again and again, until given other orders: pick a size and click the map, or draw it."));
            entries.Add(Area("hunt", "Hunt in an area", MissionKind.Hunt,
                size => $"Then click the map: it patrols a box {size * 2:0} nm across there and closes with any enemy group seen lately within "
                        + $"{Missions.ReachOf(new GroupMission { AreaNm = size }):0} nm (under Avoid contact it only patrols).",
                $"Then click its corners on the map ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}), double-click or press Enter to close it: it patrols its edge and closes with any enemy group seen "
                + "lately inside it or beyond its edge by twice the half side of a square of its size (under Avoid contact it only patrols).",
                "Patrols an area and closes with any enemy group seen lately in it or near it (as its rules of engagement allow)."));

            var convoys = sim.State.TaskForces
                .Where(t => t.Convoy != null && t.SideId == taskForce.SideId && t.AtSea)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, taskForce.Position)).Take(EscortChoices).ToList();
            // Our convoys at sea, nearest first, the one escorted checked (none: greyed, saying why).
            OrderEntry escort = E(taskForce, "escort", mission == MissionKind.Escort ? "Escort a convoy (under way)" : "Escort a convoy", null,
                convoys.Count == 0 ? "None of our convoys is at sea." : null, enabled: convoys.Count > 0)
                .In(MissionClass.EscortCover, "Sails with one of our convoys to its port, just ahead of it.");
            foreach (TaskForce convoy in convoys)
            {
                string to = sim.State.Base(convoy.Convoy.ToBaseId).name;
                double nm = GeoPoint.DistanceNm(convoy.Position, taskForce.Position);
                OrderEntry choice = E(taskForce, $"escort:{convoy.Id}", $"{convoy.Name} to {to} · {nm:N0} nm", () => sim.Missions.Escort(taskForce, convoy),
                    $"Sail with it to {to}, just ahead of it ({convoy.Ships.Count} ships, {nm:N0} nm from {taskForce.Name}).",
                    mission == MissionKind.Escort && taskForce.Mission.TargetId == convoy.Id);
                choice.Target = convoy.Position;
                escort.Children.Add(choice);
            }
            entries.Add(escort);
            // ((Rework N4) Cover a lane: our lane segments nearest first.)
            entries.Add(CoverLaneEntry(sim, taskForce, mission == MissionKind.CoverLane, sim.Lanes.Warship(taskForce) ? null
                : "Only a group of warships covers a lane (not submarines, landing ships nor replenishment ships alone)."));
            // ((Rework N5b) A group with land-attack missiles: the salvo size, then the enemy bases in their reach.)
            SeaStrikeEntries(sim, taskForce, entries);
            // ((Rework F0, Move and Logistics) The right-click menu's orders on another group of ours (OpenOn below) offered here
            // too, the group picked from a list: Follow, Rendezvous, Merge with; Replenish for a group with replenishment ships.)
            PartnerEntries(sim, taskForce, entries);
            // ((1.0.3, C4) Set up a supply harbour, in Logistics.)
            if (HarbourEntry(sim, taskForce) is OrderEntry harbour)
                entries.Add(harbour);
            // ((Rework F1) Return to port, Cover a landing, Guard a base.)
            CommandOrderEntries(sim, taskForce, entries);
            if (taskForce.Mission != null)
                entries.Add(E(taskForce, "end", "End mission", () => { sim.Missions.End(taskForce); return null; },
                    "Stop where it is and wait for orders (right-click the map for a new course).")
                    .In(MissionClass.Move, "Stops where it is and waits for orders.", instant: true));
            // (0.21: splitting a task force at sea: the sorting panel, CampaignUI.ShowSplit.)
            // ((Rework M1a) In Career, not a Captain's own task force: the new group would leave his command, Sim/Career.MaySplit.)
            // ((Rework M1b) Or a task force of his task group of three: Career.SplitRefused says why.)
            string splitRefused = Career.SplitRefused(sim.State, taskForce);
            bool maySplit = splitRefused == null;
            entries.Add(E(taskForce, "split", "Split task force…", () => { SplitRequested?.Invoke(taskForce); return null; },
                taskForce.Ships.Count < 2 ? "A single ship: nothing to split."
                : sim.State.PendingMerge != null ? "Two groups met to merge wait for you first."
                : !maySplit ? splitRefused
                : "Form a new task force here from some of its ships: pick them, name it, confirm.",
                enabled: taskForce.Ships.Count >= 2 && sim.State.PendingMerge == null && maySplit)
                .In(MissionClass.Group, "Forms a new task force here from some of its ships.", instant: true));
            // ((Rework F3-2b: the player can move TFs between sectors) Assign to sector, in Group.)
            if (AssignEntry(sim, taskForce) is OrderEntry assign)
                entries.Add(assign);
            // (0.24: carrier flights on the map) The carrier's AIR OPS; (0.25) every fixed-wing type of her wing, base strikes too.
            if (sim.Deck.Carriers(taskForce).Count > 0)
                entries.Add(E(taskForce, "airops", "Air ops", () => { AirOpsRequested?.Invoke(taskForce); return null; },
                    "Arm and launch the carrier's fixed-wing aircraft (her helicopters stay aboard for battles): they fly combat air patrol (types with an air-to-air "
                    + "loadout), cover, search and strike a base (with a strike loadout) on the map and land aboard her only.")
                    .In(MissionClass.Group, "Opens the carrier's AIR OPS: arm and launch her aircraft.", instant: true));

            // ((Rework F0) The rules of engagement: the panel's segmented control under the missions.)
            OrderEntry Rule(Rules rules, string tip)
            {
                OrderEntry rule = E(taskForce, $"rules:{rules}", Describe(rules), () => SetRules(sim, taskForce, rules), tip, taskForce.Rules == rules);
                rule.Rule = true;
                rule.ShownRules = taskForce.Rules;
                return rule;
            }
            // ((1.0.4: the choice of whom to engage on the mission panel is obsolete since convoys are no longer what they
            // were; two kept) Two rules: Warships only and Convoys only are gone (State.Rules).)
            entries.Add(Rule(Rules.EngageAll, "Fight any enemy it meets."));
            entries.Add(Rule(Rules.AvoidContact,
                "Tries to break away by itself (the same chance as Avoid) when every group of yours in the contact is under this rule; otherwise, or if it fails, the contact screen comes up."));

            // ((1.0.4 contact rings, S5) Its contact ring: Far, Medium, Close, each with its distance for the waters it
            // is in now, the one in force lit (its own, else its navy's); a click sets it (Battles.SetRing). Under the rules, as the rules are shown
            // and greyed (the lessons' pass, the locked unit's).
            var ring = sim.Battles.RingOf(taskForce);
            foreach (ContactRing setting in ContactRingTexts.Settings)
            {
                ContactRing chosen = setting;
                OrderEntry entry = E(taskForce, $"ring:{setting}", ContactRingTexts.Choice(ring, setting), () => SetRing(sim, taskForce, chosen), null, ring.Setting == setting);
                entry.Rule = entry.Ring = true;
                entry.RingState = ring;
                entries.Add(entry);
            }

            // ((Rework O2: a side default in Options' standing orders and a per-group setting) Its EMCON: the side's default,
            // Off or Full, a segmented control as the rules' (Emcon: under them). Not for a group of submarines: they radiate nothing on the map.)
            if (taskForce.Ships.Count > 0 && taskForce.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)))
                return;
            EmconMode side = sim.State.EmconDefault;
            OrderEntry Setting(EmconSetting setting, string tip)
            {
                OrderEntry entry = E(taskForce, $"emcon:{setting}", Emcon.Name(setting, side), () => SetEmcon(sim, taskForce, setting), tip, taskForce.Emcon == setting);
                entry.Rule = entry.Emcon = true;
                entry.ShownEmcon = taskForce.Emcon;
                entry.ShownDefault = side;
                return entry;
            }
            entries.Add(Setting(EmconSetting.Default, $"As your standing order in Options (Battles): {Emcon.Name(side).ToLowerInvariant()}."));
            entries.Add(Setting(EmconSetting.Off,
                "Radars silent on the campaign map: it sees by eyes, ESM and sonar only (a carrier keeps her air group's picture), and no enemy ESM hears it. Battles, played or auto-resolved, choose their own emissions."));
            // (P8 X, wording only: no enemy ESM listens on the campaign map, so Full no longer says one hears it.)
            entries.Add(Setting(EmconSetting.Full,
                "Radars on on the campaign map: it sees as far as its radars reach. Battles, played or auto-resolved, choose their own emissions."));
        }

        // (Rework O2) A group's EMCON set from its MISSION panel, told as a rule is. ((Rework O6) Also the INTELLIGENCE window's EMCON hint before an
        // enemy ELINT pass: the same order.)
        internal static string SetEmcon(CampaignSim sim, TaskForce taskForce, EmconSetting setting)
        {
            if (taskForce.Emcon == setting)
                return null;
            taskForce.Emcon = setting;
            sim.State.Tell(taskForce.SideId, $"{taskForce.Name}: EMCON {Emcon.Name(setting, sim.State.EmconDefault)}.", MessageKind.Fleet, MessageLevel.Routine, taskForce.Position, taskForce.Id);
            return null;
        }

        // (Rework F0, Move: "Follow/Rendezvous/Merge"; Logistics: replenishment) The orders the right-click menu gives on
        // another group of ours at sea (OpenOn: Missions.Follow, Rendezvous, Join, Replenish, the same tips), here with that group picked
        // from a list, nearest first, the one under way checked. Merge and Replenish not for a convoy (its ships stay with it; it carries
        // its own); Replenish only for a group with replenishment ships, greyed while they carry nothing.
        private static void PartnerEntries(CampaignSim sim, TaskForce taskForce, List<OrderEntry> entries)
        {
            GroupMission mission = taskForce.Mission;
            List<TaskForce> groups = sim.State.TaskForces
                .Where(t => t != taskForce && t.SideId == taskForce.SideId && t.AtSea && t.Ships.Count > 0)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, taskForce.Position)).Take(EscortChoices).ToList();
            List<TaskForce> warships = groups.Where(t => t.Convoy == null).ToList();
            OrderEntry Partner(string key, string header, MissionKind kind, List<TaskForce> with, string none, MissionClass @class, string description,
                Func<TaskForce, Func<string>> order, Func<TaskForce, double, string> tip, string refused = null)
            {
                bool under = mission?.Kind == kind;
                refused ??= with.Count == 0 ? none : null;
                OrderEntry parent = E(taskForce, key, under ? header + " (under way)" : header, null, refused, enabled: refused == null).In(@class, description);
                if (refused != null)
                    return parent;
                foreach (TaskForce other in with)
                {
                    double nm = GeoPoint.DistanceNm(other.Position, taskForce.Position);
                    OrderEntry choice = E(taskForce, $"{key}:{other.Id}", $"{other.Name}{(other.Convoy != null ? " (convoy)" : "")} · {nm:N0} nm", order(other), tip(other, nm),
                        under && mission.TargetId == other.Id ? true : (bool?)null);
                    choice.Target = other.Position;
                    parent.Children.Add(choice);
                }
                return parent;
            }
            entries.Add(Partner("follow", "Follow a group", MissionKind.Follow, groups, "None of our other groups is at sea.", MissionClass.Move,
                $"Keeps {Missions.FollowNm:0} nm astern of another group of ours wherever it sails.",
                other => () => sim.Missions.Follow(taskForce, other),
                (other, nm) => $"Keep {Missions.FollowNm:0} nm astern of it wherever it sails, until given other orders or it is in port ({nm:N0} nm off now)."));
            entries.Add(Partner("rendezvous", "Rendezvous with a group", MissionKind.Rendezvous, groups, "None of our other groups is at sea.", MissionClass.Move,
                "Sails to meet another group of ours where it will be, then holds there.",
                other => () => sim.Missions.Rendezvous(taskForce, other),
                (other, nm) => $"Sail to meet it (aimed where it will be, {nm:N0} nm off now), then hold there."));
            bool sorting = sim.State.PendingMerge != null;
            // ((Rework M1a) In Career, only with another group of the player's command: no ship of his passes to another commander's group.)
            entries.Add(Partner("merge", "Merge with a group", MissionKind.Join, warships.Where(o => Career.MayExchange(sim.State, taskForce, o)).ToList(),
                "None of your other warship groups is at sea.", MissionClass.Move,
                "Sails to another group of ours; when they meet the clock stops and you sort out their ships.",
                other => () => sim.Missions.Join(taskForce, other),
                (other, nm) => nm <= Missions.MeetNm
                    ? $"They are together: the clock stops while you sort out their ships, all into {other.Name} (it keeps its name and orders) or some each way."
                    : $"Sail to it ({nm:N0} nm); when they meet (within {Missions.MeetNm:0} nm) the clock stops and you sort out their ships: all into {other.Name} "
                      + "(it keeps its name and orders), or some each way.",
                sorting ? "Two groups are sorting out their ships: finish that first (CONFIRM or Cancel in its panel)." : null));
            List<Hull> tenders = Replenishment.ShipsOf(sim.State.Definition, taskForce);
            if (tenders.Count == 0)
                return;
            string load = string.Join("; ", tenders.Select(s => $"{s.Name}: {Replenishment.Describe(s.Cargo, Replenishment.Capacity(sim.State.Definition, s.UnitIni))}"));
            bool loaded = Replenishment.Loaded(sim.State.Definition, taskForce);
            entries.Add(Partner("replenish", "Replenish a group", MissionKind.Replenish, warships, "None of our other warship groups is at sea.", MissionClass.Logistics,
                "Sails alongside another group of ours and gives its ships the fuel and weapons they lack from its replenishment ships' loads.",
                other => () => sim.Missions.Replenish(taskForce, other),
                (other, nm) =>
                {
                    double hours = sim.Logistics.HoursToSupply(other);
                    return $"Sail alongside it ({nm:N0} nm off) and give its ships the fuel and weapons they lack from the loads ({load}): "
                           + (hours <= 0 ? "it is full now. " : $"about {Math.Ceiling(hours):0} h once alongside. ") + "Then hold there.";
                },
                loaded ? null : $"Its replenishment ships carry nothing: they load in a port of ours ({load})."));
        }

        // ((1.0.3, C4: a temporary supply port, part of the order system, variant A:
        // the group's own right-click menu under Logistics, picking the nearest coast cell that qualifies, greyed with its reason when not
        // possible) "Set up a supply harbour (8 h, 200 points)" for a group with landing ships or any replenishment ship (Invasions.HarbourShips;
        // none: not listed, as Replenish a group is listed only with replenishment ships), the coast it takes named in the tooltip (Invasions.
        // HarbourSite), greyed with Invasions.HarbourRefused's words (a 48 h timer: "Next supply harbour in 31 h"); under
        // way: checked, its progress in the tooltip. Player only: the menu is the player's (Sim/Missions.SupplyHarbour refuses any other side).
        // Nothing worked out but when the menu or panel is built, HarbourSite once.
        private static OrderEntry HarbourEntry(CampaignSim sim, TaskForce taskForce)
        {
            Invasions invasions = sim.Invasions;
            if (invasions?.Fronts?.On != true || taskForce.Convoy != null || !invasions.HarbourShips(taskForce))
                return null;
            string header = $"Set up a supply harbour ({Invasions.HarbourUnloadHours:0} h, {Invasions.HarbourPoints} points)";
            string description = $"Sets up a supply harbour off the nearest coast of ours whose troops are cut off: its {invasions.HarbourShipsWord(taskForce)} unload there "
                                 + $"{Invasions.HarbourUnloadHours:0} h, then our troops there are supplied over the shore from the nearest friendly port, as a beachhead is. "
                                 + $"{Invasions.HarbourPoints} points, paid at the order and refunded if it is broken off; one every {Invasions.HarbourWaitHours:0} h.";
            if (taskForce.Mission?.Kind == MissionKind.SupplyHarbour && invasions.HarbourOf(taskForce) is Core.State.Beachhead head)
            {
                OrderEntry under = E(taskForce, "harbour", header + " (under way)", () => sim.Missions.SupplyHarbour(taskForce),
                    $"{char.ToUpperInvariant(sim.Missions.Describe(taskForce)[0])}{sim.Missions.Describe(taskForce).Substring(1)}. Another order breaks it off, its {Invasions.HarbourPoints} points refunded.",
                    isChecked: true).In(MissionClass.Logistics, description);
                under.Target = taskForce.Mission.Point;
                return under;
            }
            var (cell, beach, siteRefused) = invasions.HarbourSite(taskForce);
            string refused = invasions.HarbourRefused(taskForce, siteRefused);
            // (Its order kept when greyed, as Split's: an entry with none is a submenu.)
            OrderEntry entry = E(taskForce, "harbour", header, () => sim.Missions.SupplyHarbour(taskForce), refused, enabled: refused == null)
                .In(MissionClass.Logistics, description);
            if (refused != null)
                return entry;
            Core.Data.BaseDefinition port = invasions.HarbourPort(cell, taskForce.SideId);
            entry.Tip = $"Off the coast {Invasions.At(invasions.BeachName(cell))}: its {invasions.HarbourShipsWord(taskForce)} unload there {Invasions.HarbourUnloadHours:0} h, then a supply harbour feeds our troops "
                        + (port != null ? $"ashore over the shore from {port.name}, as a beachhead's line, " : "ashore over the shore from the nearest friendly port with a sea lane (none now), as a beachhead's line, ")
                        + $"until the land is lost or a port links up. {Invasions.HarbourPoints} points.";
            entry.Target = beach;
            if (sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim))
                entry.HarbourTerms = Core.Multiplayer.DecisionGuard.HarbourTerms(cell.Id, beach);
            return entry;
        }

        // (Rework F3-2b: the player can move TFs between sectors; "sector", one name) A task force's Assign to sector: the
        // theatre (his own), then the sectors nearest first (by their middle), its own ticked; no order, so no detach (DetachesOn): who commands it
        // changes, not what it does. Null without sectors.
        private static OrderEntry AssignEntry(CampaignSim sim, TaskForce taskForce)
        {
            CommandTree tree = sim.State.Command;
            SectorMap map = sim.State.Sectors;
            if (tree == null || !tree.SectorsBuilt || map == null || tree.NodeOf(taskForce.Id) is not CommandNode node)
                return null;
            // ((Rework M1a: the fleet commander assigns task forces) In Career, only a fleet's or the theatre's post assigns, and only
            // inside it (Sim/Career.AssignRefused): the choices outside it not offered.)
            if (Career.On(sim.State) && tree.HasPost && (tree.PlayerNode?.Level is not (CommandLevel.Theatre or CommandLevel.Fleet) || !Career.Commands(sim.State, taskForce)))
                return null;
            CommandNode now = tree.Superior(node);
            OrderEntry assign = E(taskForce, "assign", "Assign to sector", null,
                    "Put it under another sector's commander, or under the theatre (yours). No order is given: its mission and course stay.")
                .In(MissionClass.Group, "Puts it under another sector's commander (or yours): who commands it changes, not what it does.");
            OrderEntry Choice(string sectorId, string header, string tip, bool current)
            {
                OrderEntry choice = E(taskForce, $"assign:{sectorId ?? "theatre"}", header, () => Career.AssignRefused(sim.State, taskForce.Id, sectorId) ?? tree.AssignToSector(sim.State, taskForce.Id, sectorId), tip,
                    current ? true : (bool?)null);
                choice.SectorParent = node.ParentId;
                return choice;
            }
            if (Career.AssignRefused(sim.State, taskForce.Id, null) == null)
                assign.Children.Add(Choice(null, "The theatre (yours)", "Under your own command, given to no sector.", now?.Level == CommandLevel.Theatre));
            GeoPoint Middle(CommandNode s) => map.Index(s.SectorId) is int i && i >= 0 && i < map.Labels.Length ? map.Labels[i] : taskForce.Position;
            foreach (CommandNode sector in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && Career.AssignRefused(sim.State, taskForce.Id, n.SectorId) == null).OrderBy(s => GeoPoint.DistanceNm(Middle(s), taskForce.Position)).ThenBy(s => s.Id))
            {
                string fleet = tree.FleetOf(sector)?.Commander;
                assign.Children.Add(Choice(sector.SectorId, fleet == null ? sector.Commander : $"{sector.Commander} · {fleet}",
                    $"Under {sector.Commander}'s commander{(fleet == null ? "" : $" ({fleet})")}: when released, it gives the group work inside its sector.", now == sector));
            }
            return assign;
        }

        // (Rework F1: three missions with no order behind them added) A task force's Return to port (Move:
        // the port that can resupply it first, then our ports nearest first), Cover a landing (Escort and cover: our landing groups at sea,
        // nearest first) and Guard a base (Escort and cover: our bases near the sea, nearest first), the one under way checked; none to pick:
        // greyed with the reason.
        private static void CommandOrderEntries(CampaignSim sim, TaskForce taskForce, List<OrderEntry> entries)
        {
            GroupMission mission = taskForce.Mission;
            List<BaseDefinition> ports = sim.Missions.PortsOf(taskForce).Take(EscortChoices).ToList();
            BaseDefinition resupply = sim.Missions.ResupplyPort(taskForce);
            OrderEntry home = E(taskForce, "returnport", mission?.Kind == MissionKind.ReturnToPort ? "Return to port (under way)" : "Return to port", null,
                    ports.Count == 0 ? "We hold no port." : null, enabled: ports.Count > 0)
                .In(MissionClass.Move, "Sails into one of our ports: the nearest that can make good what it lacks, or the one you pick.");
            foreach (BaseDefinition port in new[] { resupply }.Concat(ports.Where(p => p != resupply)).Where(p => p != null))
            {
                double nm = GeoPoint.DistanceNm(sim.State.Position(port), taskForce.Position);
                bool best = port == resupply;
                OrderEntry choice = E(taskForce, $"returnport:{port.id}", $"{port.name}{(best ? " (can resupply it)" : "")} · {nm:N0} nm",
                    () => sim.Missions.ReturnToPort(taskForce, port),
                    best ? $"The nearest of our ports that can make good what it lacks ({nm:N0} nm). It enters port and waits there."
                         : $"Sail into {port.name} ({nm:N0} nm) and wait there.",
                    mission?.Kind == MissionKind.ReturnToPort && mission.BaseId == port.id ? true : (bool?)null);
                choice.Target = sim.State.Position(port);
                home.Children.Add(choice);
            }
            entries.Add(home);

            List<TaskForce> landings = sim.State.TaskForces.Where(t => t != taskForce && t.SideId == taskForce.SideId && sim.Missions.LandingGroup(t))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, taskForce.Position)).Take(EscortChoices).ToList();
            OrderEntry cover = E(taskForce, "coverlanding", mission?.Kind == MissionKind.CoverLanding ? "Cover a landing (under way)" : "Cover a landing", null,
                    landings.Count == 0 ? "None of our landing groups is at sea (troops aboard, or a landing ordered)." : null, enabled: landings.Count > 0)
                .In(MissionClass.EscortCover, "Screens one of our landing groups just ahead of it, to its beach.");
            foreach (TaskForce landing in landings)
            {
                double nm = GeoPoint.DistanceNm(landing.Position, taskForce.Position);
                string where = landing.Mission?.Kind == MissionKind.Invade ? $" to {sim.State.Base(landing.Mission.BaseId)?.name}" : "";
                OrderEntry choice = E(taskForce, $"coverlanding:{landing.Id}", $"{landing.Name}{where} · {nm:N0} nm", () => sim.Missions.CoverLanding(taskForce, landing),
                    $"Sail just ahead of {landing.Name}{where} ({nm:N0} nm off now) until its landing is over.",
                    mission?.Kind == MissionKind.CoverLanding && mission.TargetId == landing.Id ? true : (bool?)null);
                choice.Target = landing.Position;
                cover.Children.Add(choice);
            }
            entries.Add(cover);

            List<BaseDefinition> guarded = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == taskForce.SideId && sim.Missions.GuardPoint(b) != null)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), taskForce.Position)).ThenBy(b => b.id, StringComparer.Ordinal).Take(EscortChoices).ToList();
            OrderEntry guard = E(taskForce, "guard", mission?.Kind == MissionKind.GuardBase ? "Guard a base (under way)" : "Guard a base", null,
                    guarded.Count == 0 ? "None of our bases is near the sea." : null, enabled: guarded.Count > 0)
                .In(MissionClass.EscortCover, $"Holds within {Missions.GuardNm:0} nm of one of our bases and closes with what comes, as its rules of engagement allow.");
            foreach (BaseDefinition b in guarded)
            {
                double nm = GeoPoint.DistanceNm(sim.State.Position(b), taskForce.Position);
                OrderEntry choice = E(taskForce, $"guard:{b.id}", $"{b.name} · {nm:N0} nm", () => sim.Missions.GuardBase(taskForce, b),
                    $"Sail to {b.name} ({nm:N0} nm) and hold off it, closing with any enemy at sea seen within {Missions.GuardNm:0} nm of it (under Avoid contact it only holds).",
                    mission?.Kind == MissionKind.GuardBase && mission.BaseId == b.id ? true : (bool?)null);
                choice.Target = sim.Missions.GuardPoint(b);
                guard.Children.Add(choice);
            }
            entries.Add(guard);
        }

        // (Rework N4: a Cover lane order (TFs, patrol aircraft) makes them count fully) Our lane
        // segments, the nearest first ("the Yokosuka–Chinhae lane · 42 % · 180 nm"), the one covered checked: the group sails there and back
        // and forth along it (a patrol aircraft searches round its middle), and while on station the segment counts it (Missions.CoverLane,
        // Lanes.OnStation). `refused`: why it can't (greyed).
        // (The stretch an Admiralty order under way names first, from however far down the list,
        // its row "ORDERED · The X lane · 42 % · 180 nm" (Admiralty.CoverLaneChoices, Missions.CoverLaneRow).)
        private static OrderEntry CoverLaneEntry(CampaignSim sim, Mover mover, bool under, string refused)
        {
            List<LaneSegment> segments = sim.Admiralty.CoverLaneChoices(mover.SideId, mover.Position, EscortChoices);
            refused ??= segments.Count == 0 ? "We have no supply lane." : null;
            OrderEntry cover = E(mover, "coverlane", under ? "Cover a lane" + Lit(mover) : "Cover a lane", null, refused, enabled: refused == null)
                .In(MissionClass.EscortCover, mover is Flight ? "Searches round the middle of a stretch of one of our supply lanes: while there, it counts against the threat to it."
                    : "Sails back and forth along a stretch of one of our supply lanes: while there, it counts against the threat to it.");
            if (refused != null)
                return cover;
            foreach (LaneSegment segment in segments)
            {
                double quality = sim.Lanes.StateOf(segment)?.Quality ?? 100, nm = segment.DistanceNm(mover.Position);
                string name = Missions.LaneName(segment);
                AdmiraltyOrder ordered = sim.Admiralty.CoverOrderOn(mover.SideId, segment.Id);
                string header = Missions.CoverLaneRow(segment, quality, nm, ordered != null);
                // ("Covered", not "a Cover lane order": the Admiralty's order is another thing.)
                string tip = (mover is Flight
                    ? $"Search round the middle of this stretch of {name}: while it is there the stretch counts it as covered (what an Admiralty order to cover this stretch asks for; "
                      + $"it cancels up to {Lanes.CoverCancels:0} points of threat, felt over about a day). Until bingo fuel (relieved, if Keep relieved is ticked)."
                    : $"Sail to this stretch of {name} and back and forth along it: while it is within {Lanes.CorridorNm:0} nm, the stretch counts it as covered (what an Admiralty "
                      + $"order to cover this stretch asks for; it cancels up to {Lanes.CoverCancels:0} points of threat, felt over about a day, and fading as slowly once it leaves). "
                      + "A new course or mission ends it.")
                    + (ordered != null ? $" The Admiralty's order \"{ordered.Title}\" names this stretch." : "");
                OrderEntry choice = E(mover, $"coverlane:{segment.Id}", header,
                    () => mover is Flight flight ? sim.Missions.CoverLane(flight, segment.Id, KeepRelieved) : sim.Missions.CoverLane((TaskForce)mover, segment.Id),
                    tip, under && mover.Mission?.SegmentId == segment.Id);
                choice.Target = segment.Mid;
                cover.Children.Add(choice);
            }
            return cover;
        }

        // ((1.0.4) The mission a chip stands for, lit: "(under way)" for a flight in the air, "(ordered)" for one still on
        // the ground given it there (Flight.OnGround).)
        private static string Lit(Mover mover) => mover is Flight { OnGround: not null } ? " (ordered)" : " (under way)";

        // A flight's missions (0.19.1: air patrol missions; 0.24: kept relieved when ticked, Sim/Reliefs): over a
        // point it orbits (combat air patrol), over one of our groups at sea (following it), or round an area (searching it).
        // ((1.0.4) Also a flight still on the ground (its stand-in, Missions.Ground): the same missions counted from its field or carrier, no
        // Refuel from a tanker, and under Move only "Clear the order" while it has one.)
        private static void FlightEntries(CampaignSim sim, Flight flight, List<OrderEntry> entries)
        {
            MissionKind? mission = flight.Mission?.Kind;
            // ((Rework N4) A search covering a lane is "Cover a lane" under way, not "Search an area".)
            bool laneCover = mission == MissionKind.Search && flight.Mission.SegmentId != null, searching = mission == MissionKind.Search && !laneCover;
            // (0.22 R5) A tanker's list is its own (TankerEntries); another flight's has Refuel from a tanker too.
            if (Tankers.IsTanker(sim.State.Definition, flight.UnitIni))
            {
                TankerEntries(sim, flight, entries);
                return;
            }
            // (0.24: auto air patrol)Ticked (the default), the combat air patrol, cover and search below are kept relieved; "Stop
            // relief" lets a relieved flight finish. (0.25) A tick, not an order: it changes the setting and nothing else (in
            // the menu it stayed open).
            entries.Add(new OrderEntry
            {
                Kind = OrderEntryKind.Toggle, Key = "keep", Header = "Keep relieved", By = flight, Checked = KeepRelieved, Turn = on => KeepRelieved = on,
                Tip = $"Ticked, a combat air patrol, cover or search you give is kept manned: {(flight.CarrierHullId != 0 ? "its carrier" : $"{flight.Name}'s field")} arms {flight.Airframes.Count} {sim.Catalog.DisplayName(flight.UnitIni)} "
                      + $"({flight.LoadoutName}) in time to arrive as it turns home, and they take over. If it can't, you are told and it tries again. A patrol beyond a relief's reach "
                      + "(out and back on a full tank) is refused while this is ticked. Stop it from AIR OPS or here.",
                // ((Rework F0) In the panel, a setting shown with the missions it applies to.)
                Under = new[] { "cap", "cover", "search", "coverlane" },
            });
            // ((Rework F0) Under the kind of the patrol it stops: a cover's or a lane's under Escort and cover, else Patrol and search.)
            if (sim.Reliefs.StationOf(flight) is ReliefStation station)
                entries.Add(E(flight, "stoprelief", "Stop relief", () => { sim.Reliefs.Stop(station); return null; },
                    $"{sim.Reliefs.Describe(station)}. {flight.Name} finishes its patrol and goes home; a relief arming is stood down, one already flying out keeps the patrol without a further relief.")
                    .In(mission == MissionKind.Cover || laneCover ? MissionClass.EscortCover : MissionClass.PatrolSearch,
                        "Lets this flight finish its patrol and go home without a further relief.", instant: true));
            bool drawnNow = DrawnAreas.Is(flight.Mission);
            // (0.24: carrier flights on the map) A carrier's flight: (0.25) a type with an air-to-air loadout flies a combat air
            // patrol, the E-2C, an A-6E or an S-3A doesn't (Missions.DeckRefused); none lands anywhere but aboard her. (0.25: base
            // strikes from carriers allowed) Strike a base as a field's flight, its reach there and back to her.
            bool deck = flight.CarrierHullId != 0;
            if (!deck || CarrierAir.MayCap(sim.Catalog, flight.UnitIni))
            {
                OrderEntry cap = E(flight, "cap", mission == MissionKind.Cap ? "Combat air patrol" + Lit(flight) : "Combat air patrol", null)
                    .In(MissionClass.PatrolSearch, $"Orbits {Missions.CapOrbitNm:0} nm round a point you place, or round an area you draw, until bingo fuel or its weapons are spent.");
                cap.Inline = true;
                cap.AreaKind = MissionKind.Cap;
                OrderEntry point = E(flight, "cap:point", "Orbit a point...", () => MissionPick.Begin(sim, flight, MissionKind.Cap, relieved: KeepRelieved),
                    $"Then click the map: it orbits {Missions.CapOrbitNm:0} nm round that point until bingo fuel or its weapons are spent, then comes home "
                    + "(relieved, if Keep relieved is ticked).", mission == MissionKind.Cap && !drawnNow);
                point.Pick = true;
                cap.Children.Add(point);
                OrderEntry capDraw = E(flight, "cap:draw", "Draw area…", () => MissionPick.Begin(sim, flight, MissionKind.Cap, relieved: KeepRelieved, draw: true),
                    $"Then click its corners on the map ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}), double-click or press Enter to close it: it flies round its edge until bingo fuel or its weapons "
                    + "are spent (relieved, if Keep relieved is ticked: the relief flies the same area). Drag a corner later to change it.", mission == MissionKind.Cap && drawnNow);
                capDraw.Pick = true;
                cap.Children.Add(capDraw);
                entries.Add(cap);
            }
            var groups = sim.State.TaskForces.Where(t => t.SideId == flight.SideId && t.AtSea && t.Ships.Count > 0)
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, flight.Position)).Take(EscortChoices).ToList();
            OrderEntry cover = E(flight, "cover", mission == MissionKind.Cover ? "Cover a group" + Lit(flight) : "Cover a group", null,
                groups.Count == 0 ? "None of our groups is at sea." : null, enabled: groups.Count > 0)
                .In(MissionClass.EscortCover, "Orbits over one of our groups at sea, following it, until bingo fuel or its weapons are spent.");
            foreach (TaskForce group in groups)
            {
                double nm = GeoPoint.DistanceNm(group.Position, flight.Position);
                OrderEntry choice = E(flight, $"cover:{group.Id}", $"{group.Name} · {nm:N0} nm", () => sim.Missions.Cover(flight, group, KeepRelieved),
                    $"Orbit over it, following it, until bingo fuel or its weapons are spent ({nm:N0} nm from {flight.Name}).",
                    mission == MissionKind.Cover && flight.Mission.TargetId == group.Id);
                choice.Target = group.Position;
                cover.Children.Add(choice);
            }
            entries.Add(cover);
            OrderEntry search = E(flight, "search", searching ? "Search an area" + Lit(flight) : "Search an area", null)
                .In(MissionClass.PatrolSearch, "Flies round an area you place on the map, its sensors searching it, until bingo fuel.");
            search.Inline = true;
            search.AreaKind = MissionKind.Search;
            foreach (double size in Missions.Sizes)
            {
                double areaNm = size;
                bool current = searching && !drawnNow && Math.Abs(Missions.AreaOf(flight.Mission) - size) < 0.01;
                OrderEntry choice = E(flight, $"search:{size:0}", $"{size * 2:0} nm across{(size == Missions.AreaNm ? " (usual)" : "")}...",
                    () => MissionPick.Begin(sim, flight, MissionKind.Search, areaNm, KeepRelieved),
                    $"Then click the map: it flies round a box {size * 2:0} nm across there, its sensors searching it (patrol and ASW aircraft see "
                    + "farthest), until bingo fuel, then comes home." + (size == Missions.AreaNm ? " The usual size." : ""), current);
                choice.Short = $"{size * 2:0} nm";
                choice.Pick = true;
                search.Children.Add(choice);
            }
            OrderEntry searchDraw = E(flight, "search:draw", "Draw area…", () => MissionPick.Begin(sim, flight, MissionKind.Search, relieved: KeepRelieved, draw: true),
                $"Then click its corners on the map ({DrawnAreas.MinCorners} to {DrawnAreas.MaxCorners}), double-click or press Enter to close it: it flies round its edge, its sensors searching it, "
                + "until bingo fuel, then comes home. Drag a corner later to change it.", searching && drawnNow);
            searchDraw.Pick = true;
            search.Children.Add(searchDraw);
            entries.Add(search);
            // ((Rework N4) Patrol aircraft cover a lane too: a search round the segment's middle, kept relieved when ticked.)
            if (Lanes.PatrolAircraft(sim.Catalog, flight.UnitIni))
                entries.Add(CoverLaneEntry(sim, flight, laneCover, null));
            // (0.22: airfield strike, a MISSION menu item "Strike base" for flights) The enemy's bases within its reach,
            // nearest first; greyed with the reason when it can't (a strike loadout needed, out of reach: BaseStrikes.Refused). (0.25)
            // A carrier's flight's too.
            entries.Add(StrikeEntry(sim, flight, mission));
            // ((Rework I3) The enemy's rail junctions and depots within its reach: only with a land war's rail.)
            if (RailEntry(sim, flight, mission) is OrderEntry rail)
                entries.Add(rail);
            if (flight.OnGround == null)
                entries.Add(RefuelFromEntry(sim, flight));
            FlightMoveEntries(sim, flight, entries);
        }

        // (Rework F0) A flight's Move: End mission (hold where it is), and the bottom bar's RTB (Orders.ReturnToBase, its tip), both on the click.
        // ((1.0.4) One still on the ground: only "Clear the order", while it has one.)
        private static void FlightMoveEntries(CampaignSim sim, Flight flight, List<OrderEntry> entries)
        {
            if (flight.OnGround != null)
            {
                if (flight.OnGround.Order != null)
                    entries.Add(E(flight, "clearorder", AirOpsList.ClearOrderLabel, () => { sim.Missions.ClearOrder(flight); return null; }, AirOpsList.ClearOrderTip)
                        .In(MissionClass.Move, AirOpsList.ClearOrderTip, instant: true));
                return;
            }
            if (flight.Mission != null)
                entries.Add(E(flight, "end", "End mission", () => { sim.Missions.End(flight); return null; }, "Hold where it is (right-click the map for a new course).")
                    .In(MissionClass.Move, "Holds where it is and waits for orders.", instant: true));
            entries.Add(E(flight, "rtb", "Return to base", () => { sim.Orders.ReturnToBase(flight); return null; },
                    flight.CarrierHullId != 0 ? "RTB: return to the carrier and land aboard; weapons not fired go back into her magazine"
                        : "RTB: return to base (its home airfield, or the nearest it can reach); weapons not fired go back into the stocks")
                .In(MissionClass.Move, "Goes home now, as the bottom bar's RTB.", instant: true));
        }

        // (0.22 R5) Our tankers in the air that can take the order, nearest first: the one picked flies to this flight (which turns to
        // meet it, unless on a mission) and fills its tanks (Missions.Refuel). Each choice the tanker's order (By).
        private static OrderEntry RefuelFromEntry(CampaignSim sim, Flight flight)
        {
            List<Flight> tankers = sim.State.Flights.Where(f => f.SideId == flight.SideId && Tankers.IsTanker(sim.State.Definition, f.UnitIni) && CanTakeMission(sim, f))
                .OrderBy(f => GeoPoint.DistanceNm(f.Position, flight.Position)).Take(EscortChoices).ToList();
            OrderEntry refuel = E(flight, "refuelfrom", "Refuel from a tanker", null,
                tankers.Count == 0 ? "None of our tankers is in the air to take the order (launch one from AIR OPS)." : null, enabled: tankers.Count > 0)
                .In(MissionClass.Logistics, "Sends one of our tankers in the air to this flight to fill its tanks.");
            foreach (Flight tanker in tankers)
            {
                var (tip, enabled) = RefuelTip(sim, tanker, flight);
                bool under = tanker.Mission?.Kind == MissionKind.Refuel && tanker.Mission.TargetId == flight.Id;
                double nm = GeoPoint.DistanceNm(tanker.Position, flight.Position);
                OrderEntry choice = E(tanker, $"refuelfrom:{tanker.Id}", $"{tanker.Name} · {nm:N0} nm · {Tankers.Describe(tanker.TankerFuelT, Tankers.Capacity(sim.State.Definition, tanker.UnitIni))}",
                    () => sim.Missions.Refuel(tanker, flight), tip, under ? true : (bool?)null, enabled);
                choice.ReceiverId = flight.Id;
                choice.Target = tanker.Position;
                refuel.Children.Add(choice);
            }
            return refuel;
        }

        // (Rework N5b: the player launches them from MISSION → Strike base and picks the salvo size) The salvo size chosen
        // for each group (by its id; none: BaseStrikes.DefaultSalvo). Kept for the session, as Keep relieved.
        private static readonly Dictionary<int, int> SalvoSizes = new Dictionary<int, int>();

        // A group with land-attack missiles aboard (BaseStrikes.LandAttack): "Land-attack salvo" (N5b: numbers only, 1,
        // 2, 4 ... up to the load, BaseStrikes.SalvoSizes; the one chosen lit: 2 before any choice, held to the load as it falls) and "Strike
        // base" (the enemy's bases in their reach, nearest first: "fire N", the chosen number, or all those in reach if fewer). None for a
        // group without them.
        private static void SeaStrikeEntries(CampaignSim sim, TaskForce group, List<OrderEntry> entries)
        {
            int load = sim.Strikes.LandAttackLoad(group).Values.Sum();
            if (load <= 0)
                return;
            string reviewed = sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim)
                ? Core.Multiplayer.DecisionGuard.StrikeTerms(sim, group) : null;
            int chosen = BaseStrikes.ChosenSalvo(SalvoSizes.TryGetValue(group.Id, out int picked) ? picked : (int?)null, load);
            OrderEntry size = E(group, "salvo", $"Land-attack salvo ({load} aboard)", null,
                "How many land-attack missiles Strike base fires. Fewer are fired if fewer reach the base.");
            size.Inline = true;
            // ((Rework F0) In the panel, a setting shown with Strike base's bases.)
            size.Under = new[] { "seastrike", "seastrikerail" };
            foreach (int n in BaseStrikes.SalvoSizes(load).Concat(new[] { chosen }).Distinct().OrderBy(n => n))
            {
                int count = n;
                OrderEntry choice = E(group, $"salvo:{n}", $"{n}", () => { SalvoSizes[group.Id] = count; return null; },
                    $"Fire {n} missile{(n == 1 ? "" : "s")} at the base picked below.", chosen == n);
                size.Children.Add(choice);
            }
            entries.Add(size);
            // ((Rework G7) In the list, first: a land site while its order runs (nothing else stands for it), then the base an order of his names, from
            // however far down the list its reach puts it; the nearest after them, EscortChoices in all.)
            List<(BaseDefinition Base, int InReach, double Nm)> inReachAll = sim.State.Definition.bases
                .Where(b => sim.State.OwnerOf(b.id) != null && sim.State.OwnerOf(b.id) != group.SideId && sim.State.Definition.ColocatedPort(b) == null)
                .Select(b => (Base: b, InReach: sim.Strikes.LoadInReach(group, b).Values.Sum(), Nm: GeoPoint.DistanceNm(sim.State.Position(b), sim.Strikes.FiringPoint(group))))
                .Where(x => x.InReach > 0).OrderBy(x => x.Nm).ToList();
            List<AdmiraltyOrder> sites = group.AtSea ? sim.Admiralty.RunningSites(group.SideId).Where(o => sim.Strikes.LoadInReach(group, o.Area).Values.Sum() > 0).ToList() : new List<AdmiraltyOrder>();
            var reach = Admiralty.OrderedFirst(inReachAll.Where(x => sim.Admiralty.StrikeOrderOn(group.SideId, x.Base) != null), inReachAll, Math.Max(0, EscortChoices - sites.Count));
            OrderEntry strike = E(group, "seastrike", "Strike base", null,
                reach.Count + sites.Count == 0 ? $"No enemy base within {sim.Strikes.LandAttackReachNm(group):N0} nm, the reach of its land-attack missiles." : null, enabled: reach.Count + sites.Count > 0)
                .In(MissionClass.Strike, "Fires a salvo of land-attack missiles at an enemy base in their reach; the group keeps its course and mission.");
            foreach (AdmiraltyOrder site in sites)
            {
                int inReach = sim.Strikes.LoadInReach(group, site.Area).Values.Sum(), fire = Math.Min(chosen, inReach), orderId = site.Id;
                double nm = GeoPoint.DistanceNm(site.Area, sim.Strikes.FiringPoint(group));
                OrderEntry choice = E(group, $"seastrike:site:{orderId}", $"{site.SiteName} · {nm:N0} nm · fire {fire}", () => sim.Missions.StrikeSite(group, orderId, fire),
                    $"Fire {fire} land-attack missile{(fire == 1 ? "" : "s")} from its magazines ({inReach} reach {site.SiteName}): they fly to it on the map, and its SAM sites "
                    + $"fire at them on their way in, each as its system does (radar channels, rounds, reach and the missiles' height). {site.SiteEffect} {group.Name} keeps its course and mission.");
                choice.Target = site.Area;
                choice.Site = choice.StrikeOrder = site;
                choice.Salvo = fire;
                choice.StrikeTerms = reviewed;
                strike.Children.Add(choice);
            }
            foreach (var (b, inReach, nm) in reach)
            {
                int fire = Math.Min(chosen, inReach);
                string kind = b.kind == BaseKind.AirBase ? "airfield" : sim.State.Definition.ColocatedAirfield(b) != null ? "port and airfield" : "port";
                OrderEntry choice = E(group, $"seastrike:{b.id}", $"{b.name} ({kind}) · {nm:N0} nm · fire {fire}", () => sim.Missions.StrikeBase(group, b, fire),
                    $"Fire {fire} land-attack missile{(fire == 1 ? "" : "s")} from its magazines ({inReach} reach {b.name}): they fly to it on the map, and its SAM sites "
                    + $"fire at them on their way in, each as its system does (radar channels, rounds, reach and the missiles' height). What gets through puts its runway out of action, destroys aircraft on the ground, hits ships in port and "
                    + $"destroys stock (up to {DepotStrikes.StockShareMost:P0} a day), and cuts a depot's output, by the weight of its warheads. {group.Name} keeps its course and mission.");
                choice.Target = sim.State.Position(b);
                choice.StrikeOrder = sim.Admiralty.StrikeOrderOn(group.SideId, b);
                choice.Salvo = fire;
                choice.StrikeTerms = reviewed;
                strike.Children.Add(choice);
            }
            entries.Add(strike);
            // ((Rework I3: ship and submarine land-attack missiles can strike rail junctions and depots too) Strike rail: the
            // enemy's rail targets in their reach, as Strike base's, the same salvo size; only with a land war's rail.)
            LandRail rail = sim.Fronts?.On == true ? sim.Fronts.Rail : null;
            if (rail == null || !rail.On)
                return;
            // ((Closed after a hit) Not a node closed after a cut: refused (BaseStrikes.RailFireRefused); its tooltip on the map says until when.)
            var railInReach = Enumerable.Range(0, rail.Nodes.Count).Where(n => rail.IsTarget(n) && !rail.Closed(n) && sim.Strikes.RailHolder(rail.Nodes[n].id) is string holder && holder != group.SideId)
                .Select(n => (Node: rail.Nodes[n], At: new GeoPoint(rail.Nodes[n].lat, rail.Nodes[n].lon)))
                .Select(x => (x.Node, x.At, InReach: sim.Strikes.LoadInReach(group, x.At).Values.Sum(), Nm: GeoPoint.DistanceNm(x.At, sim.Strikes.FiringPoint(group))))
                .Where(x => x.InReach > 0).OrderBy(x => x.Nm).ToList();
            // ((Rework G10) The junction an order names first, however far down its reach puts it.)
            var railReach = Admiralty.OrderedFirst(railInReach.Where(x => sim.Admiralty.RailOrderOn(group.SideId, x.Node.id) != null), railInReach, EscortChoices);
            string railWhy = !group.AtSea ? $"{group.Name} is in port: land-attack missiles are fired at sea."
                : railReach.Count == 0 ? $"No enemy rail junction or depot within {sim.Strikes.LandAttackReachNm(group):N0} nm, the reach of its land-attack missiles." : null;
            OrderEntry railStrike = E(group, "seastrikerail", "Strike rail", null, railWhy, enabled: railWhy == null)
                .In(MissionClass.Strike, "Fires a salvo of land-attack missiles at an enemy rail junction or depot in their reach; the group keeps its course and mission.");
            foreach (var (node, at, inReach, nm) in railReach)
            {
                int fire = Math.Min(chosen, inReach);
                OrderEntry choice = E(group, $"seastrikerail:{node.id}", $"{node.name} ({node.kind}) · {nm:N0} nm · fire {fire}", () => sim.Missions.StrikeRail(group, node.id, fire),
                    $"Fire {fire} land-attack missile{(fire == 1 ? "" : "s")} from its magazines ({inReach} reach it): they fly to it on the map. A weight of {DepotStrikes.MinWeight:0} or "
                    + $"more cuts the line there for {LandRail.CutMinHours:0}-{LandRail.CutMaxHours:0} h, the enemy's ground beyond it out of supply; no target then until "
                    + $"{LandRail.ClosedAfterRepairHours:0} h after its repair. {group.Name} keeps its course and mission.");
                choice.Target = at;
                choice.StrikeOrder = sim.Admiralty.RailOrderOn(group.SideId, node.id);
                choice.Salvo = fire;
                choice.StrikeTerms = reviewed;
                railStrike.Children.Add(choice);
            }
            entries.Add(railStrike);
        }

        // (Rework I3: junctions and depots are strike targets for both sides' air) A flight's Strike a rail target: the
        // enemy-held rail junctions and depots within its reach, nearest first (as Strike a base); null with no rail.
        private static OrderEntry RailEntry(CampaignSim sim, Flight flight, MissionKind? mission)
        {
            LandRail rail = sim.Fronts?.On == true ? sim.Fronts.Rail : null;
            if (rail == null || !rail.On)
                return null;
            bool loaded = BaseStrikes.StrikeLoadout(flight.LoadoutName);
            var targets = Enumerable.Range(0, rail.Nodes.Count).Where(n => rail.IsTarget(n) && sim.Strikes.RailHolder(rail.Nodes[n].id) is string holder && holder != flight.SideId)
                .Select(n => rail.Nodes[n]).OrderBy(node => GeoPoint.DistanceNm(new GeoPoint(node.lat, node.lon), flight.Position)).ToList();
            // ((Rework G10) The junction an order names first, however far down its reach puts it.)
            List<RailNodeDefinition> reachable = loaded ? targets.Where(node => sim.Strikes.RailRefused(flight, node.id) == null).ToList() : new List<RailNodeDefinition>();
            List<RailNodeDefinition> reach = Admiralty.OrderedFirst(reachable.Where(node => sim.Admiralty.RailOrderOn(flight.SideId, node.id) != null), reachable, EscortChoices);
            string why = !loaded ? $"{flight.Name} flies {flight.LoadoutName}: arm it with a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack) to strike the rail."
                : reach.Count == 0 ? (targets.Count > 0 ? sim.Strikes.RailRefused(flight, targets[0].id) : "No enemy rail target left.") : null;
            OrderEntry strike = E(flight, "strikerail", mission == MissionKind.StrikeRail ? "Strike a rail target" + Lit(flight) : "Strike a rail target", null, why, enabled: reach.Count > 0)
                .In(MissionClass.Strike, "Strikes an enemy rail junction or depot within its reach, then comes home: cuts the line there for a day or two.");
            foreach (RailNodeDefinition node in reach)
            {
                var at = new GeoPoint(node.lat, node.lon);
                double nm = GeoPoint.DistanceNm(at, flight.Position);
                OrderEntry choice = E(flight, $"strikerail:{node.id}", $"{node.name} ({node.kind}) · {nm:N0} nm", () => sim.Missions.StrikeRail(flight, node.id),
                    $"Fly there and strike the rail (stand-off missiles from their release), then home. A strike of {DepotStrikes.MinWeight:0} or more (the weight of its warheads) "
                    + $"cuts the line there for {LandRail.CutMinHours:0}-{LandRail.CutMaxHours:0} h: the enemy's ground beyond it out of supply; no target then until "
                    + $"{LandRail.ClosedAfterRepairHours:0} h after its repair. No SAM site defends it; "
                    + "enemy fighters met on the way make a contact.",
                    mission == MissionKind.StrikeRail && flight.Mission.RailNodeId == node.id);
                choice.Target = at;
                choice.StrikeOrder = sim.Admiralty.RailOrderOn(flight.SideId, node.id);
                strike.Children.Add(choice);
            }
            return strike;
        }

        // A flight's Strike a base: the enemy's bases within its reach (0.25: a carrier's flight's there and back to her place now).
        private static OrderEntry StrikeEntry(CampaignSim sim, Flight flight, MissionKind? mission)
        {
            bool loaded = BaseStrikes.StrikeLoadout(flight.LoadoutName);
            var bases = sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) != null && sim.State.OwnerOf(b.id) != flight.SideId
                                                              && sim.State.Definition.ColocatedPort(b) == null)
                .OrderBy(b => GeoPoint.DistanceNm(sim.State.Position(b), flight.Position)).ToList();
            // ((Rework G7) As SeaStrikeEntries: a land site while its order runs, the base an order of his names (the list's White Beach for Kadena AB),
            // then the nearest, EscortChoices in all.)
            List<AdmiraltyOrder> sites = loaded ? sim.Admiralty.RunningSites(flight.SideId).Where(o => sim.Strikes.SiteRefused(flight, o.Id) == null).ToList() : new List<AdmiraltyOrder>();
            List<BaseDefinition> ordered = loaded ? bases.Where(b => sim.Admiralty.StrikeOrderOn(flight.SideId, b) != null && sim.Strikes.Refused(flight, b) == null).ToList() : new List<BaseDefinition>();
            List<BaseDefinition> closest = loaded ? bases.Where(b => sim.Strikes.Refused(flight, b) == null).Take(EscortChoices).ToList() : new List<BaseDefinition>();
            List<BaseDefinition> reach = Admiralty.OrderedFirst(ordered, closest, Math.Max(0, EscortChoices - sites.Count));
            string why = !loaded ? $"{flight.Name} flies {flight.LoadoutName}: arm it with a strike loadout (Strike, StrikeHeavy, StrikePrecision, LandAttack) to strike a base."
                : reach.Count + sites.Count == 0 ? (bases.Count > 0 ? sim.Strikes.Refused(flight, bases[0]) : "No enemy base left.") : null;
            OrderEntry strike = E(flight, "strike", mission == MissionKind.StrikeBase || mission == MissionKind.StrikeSite ? "Strike a base" + Lit(flight) : "Strike a base", null, why, enabled: reach.Count + sites.Count > 0)
                .In(MissionClass.Strike, "Strikes an enemy base within its reach, then comes home: settled without a battle unless enemy fighters meet it.");
            // (0.23) Stand-off missiles are launched from their release, and fly on to the base on the map.
            var (release, nearest) = sim.Strikes.ReleaseOf(flight);
            string how = release > BaseStrikes.OverNm
                ? $"Fly to {release:N0} nm out (no nearer than {nearest:N0} nm) and launch its missiles at it, then home: they fly on to it on the map. Its SAM sites fire at "
                  + "the missiles on their way in, and at your aircraft first if they launch inside a site's reach, each as its system does (radar channels, rounds, reach, height)."
                : "Fly over it and bomb it, then home: its SAM sites fire at the aircraft on their way in, each as its system does (radar channels, rounds and reload, its reach, and the height they come in at: low for strike aircraft, high for big bombers).";
            foreach (AdmiraltyOrder site in sites)
            {
                int orderId = site.Id;
                double nm = GeoPoint.DistanceNm(site.Area, flight.Position);
                OrderEntry choice = E(flight, $"strike:site:{orderId}", $"{site.SiteName} · {nm:N0} nm", () => sim.Missions.StrikeSite(flight, orderId),
                    $"{how} {site.SiteEffect} Settled without a battle; enemy fighters met on the way make a contact, enemy ships do not.",
                    mission == MissionKind.StrikeSite && flight.Mission.SiteOrderId == orderId);
                choice.Target = site.Area;
                choice.Site = choice.StrikeOrder = site;
                strike.Children.Add(choice);
            }
            foreach (BaseDefinition b in reach)
            {
                double nm = GeoPoint.DistanceNm(sim.State.Position(b), flight.Position);
                string kind = b.kind == BaseKind.AirBase ? "airfield" : sim.State.Definition.ColocatedAirfield(b) != null ? "port and airfield" : "port";
                OrderEntry choice = E(flight, $"strike:{b.id}", $"{b.name} ({kind}) · {nm:N0} nm", () => sim.Missions.StrikeBase(flight, b),
                    $"{how} What gets through puts its runway out of action for up to {BaseStrikes.RunwayMaxHours:0} h, destroys aircraft on the "
                    + "ground and hits ships in port, by the weight of its warheads. Settled without a battle; enemy fighters met on the way make a contact, enemy ships do not.",
                    mission == MissionKind.StrikeBase && flight.Mission.BaseId == b.id);
                choice.Target = sim.State.Position(b);
                choice.StrikeOrder = sim.Admiralty.StrikeOrderOn(flight.SideId, b);
                strike.Children.Add(choice);
            }
            return strike;
        }

        // (0.22 R5: the KC-10 works as the supply ships do, but only to refuel aircraft) A tanker's missions:
        // Refuel a flight (our flights in the air, nearest first: Missions.Refuel), Tanker station (a click places it:
        // Missions.TankerStation), End mission. Greyed with the reason when it has nothing to give.
        private static void TankerEntries(CampaignSim sim, Flight tanker, List<OrderEntry> entries)
        {
            MissionKind? mission = tanker.Mission?.Kind;
            string empty = Tankers.TankerRefused(sim.State, tanker);
            List<Flight> flights = sim.State.Flights.Where(f => Tankers.ReceiverRefused(sim.State, tanker, f) == null)
                .OrderBy(f => GeoPoint.DistanceNm(f.Position, tanker.Position)).Take(EscortChoices).ToList();
            OrderEntry refuel = E(tanker, "refuel", mission == MissionKind.Refuel ? "Refuel a flight (under way)" : "Refuel a flight", null,
                empty ?? (flights.Count == 0 ? "None of our other flights is in the air." : null), enabled: empty == null && flights.Count > 0)
                .In(MissionClass.Logistics, "Flies to one of our flights and fills its tanks from its load.");
            foreach (Flight receiver in flights)
            {
                var (tip, enabled) = RefuelTip(sim, tanker, receiver);
                double nm = GeoPoint.DistanceNm(receiver.Position, tanker.Position);
                OrderEntry choice = E(tanker, $"refuel:{receiver.Id}", $"{receiver.Name} · {nm:N0} nm · fuel {100 * receiver.FuelNm / Math.Max(1, receiver.MaxFuelNm):0} %",
                    () => sim.Missions.Refuel(tanker, receiver), tip, mission == MissionKind.Refuel && tanker.Mission.TargetId == receiver.Id, enabled);
                choice.ReceiverId = receiver.Id;
                choice.Target = receiver.Position;
                refuel.Children.Add(choice);
            }
            // ((1.0.4) Still on the ground: its station only.)
            if (tanker.OnGround == null)
                entries.Add(refuel);
            // ((Rework F0) A choice that places it on the map, as the patrols' sizes: then the panel's Order.)
            string stationTip = empty ?? $"Then click the map: it orbits {Missions.CapOrbitNm:0} nm round that point, and any of your flights below {Tankers.TopUpShare:P0} of its fuel "
                                         + $"that comes within {Tankers.ServeNm:0} nm of it (the ring drawn round it) tanks there (on its way out or home), the lowest first. Home once its load is given, or at "
                                         + "its own bingo fuel.";
            OrderEntry station = E(tanker, "station", mission == MissionKind.TankerStation ? "Tanker station" + Lit(tanker) : "Tanker station", null, empty, enabled: empty == null)
                .In(MissionClass.Logistics, $"Orbits a point you place on the map; our flights low on fuel that come within {Tankers.ServeNm:0} nm tank there.");
            station.Inline = true;
            station.AreaKind = MissionKind.TankerStation;
            if (empty == null)
            {
                OrderEntry place = E(tanker, "station:point", "Place on map…", () => MissionPick.Begin(sim, tanker, MissionKind.TankerStation), stationTip, mission == MissionKind.TankerStation);
                place.Pick = true;
                station.Children.Add(place);
            }
            entries.Add(station);
            FlightMoveEntries(sim, tanker, entries);
        }

        // An entry clicked (the panel's button, the menu's item): the order is given if its unit can still take one, a refusal coming up
        // as the game's alert. (A group, a label or a line gives nothing.)
        internal static Core.Multiplayer.MissionIntent Review(CampaignSim sim, OrderEntry entry)
        {
            if (entry?.By == null || !sim.GuestView && !Core.Multiplayer.SharedRecovery.OwnsCampaign(sim)) return null;
            if (entry.Key == OwnPanelKey || entry.Key is "airops" or "split" || entry.Look != null || entry.Rule)
                return null;
            int target = entry.ReceiverId;
            var key = (entry.Key ?? "").Split(':');
            if (key.Length == 2 && key[0] is "cover" or "merge" or "follow" or "escort" or "rendezvous" or "replenish" or "coverlanding")
                int.TryParse(key[1], out target);
            return new Core.Multiplayer.MissionIntent(sim, entry.By, Game.Session.SharedCampaign.HostLink, target,
                entry.StrikeTerms, entry.SectorParent, entry.HarbourTerms);
        }

        public static void Give(CampaignSim sim, OrderEntry entry)
        {
            if (entry?.Order == null)
                return;
            if (entry.FlightDestination != null && entry.By is Flight routed && entry.Target is GeoPoint destination &&
                entry.FlightDestination != sim.Orders.FlightDestination(routed, destination, false))
            {
                Game.Session.GameAlerts.Raise(Core.Multiplayer.AirCommand.DestinationChanged);
                return;
            }
            if (!entry.SettingCurrent(sim))
            {
                Game.Session.GameAlerts.Raise(Core.Multiplayer.MapOrders.SettingChanged);
                return;
            }
            if (sim.GuestView)
            {
                var key = (entry.Key ?? "").Split(':');
                string message;
                if (entry.By == null || !CanTakeMission(sim, entry.By)) message = "This unit cannot take orders right now.";
                else if (entry.Key is "airops" or "split" || entry.Key == OwnPanelKey || key[0] == "salvo" ||
                    entry.Pick && key[0] is "patrol" or "hunt" or "cap" or "search" or "station")
                    message = entry.Order();
                else if (key[0] == "assign" && key.Length >= 2)
                    message = sim.Decide(new Core.Multiplayer.Decision { Kind = "sector", Id = entry.By.Id,
                        Text = key[1] == "theatre" ? null : entry.Key.Substring(7),
                        Expected = Core.Multiplayer.DecisionGuard.Stamp(entry.SectorParent) });
                else if (key[0] is "strike" or "strikerail" or "seastrike" or "seastrikerail" or "harbour" or
                    "invade" or "landbeach" or "stoprelief" or "clearorder" or "merge" or "cover" ||
                    key[0] == "coverlane" && entry.By is Flight)
                {
                    bool site = key.Length == 3 && key[1] == "site";
                    int.TryParse(key[key.Length - 1], out int id);
                    message = sim.Decide(new Core.Multiplayer.Decision
                    {
                        Kind = entry.By is Flight { OnGround: not null } ? "ground-mission" : "mission",
                        Id = entry.By.Id, Key = key[0] + (site ? "-site" : ""), Target = id,
                        Text = key.Length > 1 ? entry.Key.Substring(key[0].Length + 1) : null,
                        Count = entry.Salvo, Expected = entry.StrikeTerms ?? entry.HarbourTerms,
                        Lat = entry.Target?.Lat ?? 0, Lon = entry.Target?.Lon ?? 0, On = KeepRelieved
                    });
                }
                else if (entry.ReceiverId != 0 && key[0] is "refuel" or "refuelfrom")
                    message = sim.Forward("refuel", entry.By.Id, index: entry.ReceiverId);
                else if (entry.Key == "end" || entry.Key == "rtb")
                    message = sim.Forward(entry.Key == "end" ? "cancel" : "rtb", entry.By.Id);
                else if (key.Length == 2 && key[0] == "rules" && Enum.TryParse(key[1], out Rules rules))
                    message = sim.Forward("rules", entry.By.Id, count: (int)rules);
                else if (key.Length == 2 && key[0] == "emcon" && Enum.TryParse(key[1], out EmconSetting emcon))
                    message = sim.Forward("emcon", entry.By.Id, count: (int)emcon);
                else if (key.Length == 2 && key[0] == "ring" && Enum.TryParse(key[1], out ContactRing ring))
                    message = sim.Forward("ring", entry.By.Id, count: (int)ring);
                else if (key.Length >= 2 && key[0] is "returnport" or "guard" or "coverlane")
                    message = sim.Forward(key[0], entry.By.Id, type: entry.Key.Substring(key[0].Length + 1));
                else if (key.Length == 2 && (key[0] is "follow" or "escort" or "rendezvous" or "replenish" or "coverlanding") &&
                    int.TryParse(key[1], out int target))
                    message = sim.Forward(key[0], entry.By.Id, index: target);
                else if ((entry.Key == "course" || entry.Key == "fly") && entry.Target is GeoPoint at)
                    message = sim.Forward("course", entry.By.Id, at);
                else message = "This action is reserved for the host.";
                if (message != null) Game.Session.GameAlerts.Raise(message);
                return;
            }
            try
            {
                // Sunk, merged or in port since it was listed, or a contact came up: nothing to order.
                // ((Tutorial lessons, the lock in the UI) An order the lessons have not opened: their line, not given.)
                string refused = CanTakeMission(sim, entry.By) ? Tutorial.LessonGates.OrderRefused(sim.State, entry) ?? entry.Order() : $"{entry.By?.Name ?? "It"} can't be given orders now.";
                if (refused != null)
                    Game.Session.GameAlerts.Raise(refused);
                else if (DetachesOn(entry))
                    sim.State.Command?.Detach(sim.State, entry.By.Id);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Order for {entry.By?.Name}: {e}");
            }
        }

        // (A Look clicked (the right-click menu's Details…): shown, whatever the unit can be ordered now; nothing
        // while a fast-forward runs (no menu opens then, and one open when it starts gives nothing).
        private static void Look(OrderEntry entry)
        {
            if (entry?.Look == null || Game.Session.FastForwarding.Active)
                return;
            try
            {
                entry.Look();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Details for {entry.By?.Name}: {e}");
            }
        }

        // (Rework F1, the detach rule: a direct order to a unit under a commander takes the unit away from that commander) An order
        // given to one of our task forces: a mission, End mission, a course, a merge... takes it from its commander (CommandTree.Detach). Not a
        // rule of engagement (a standing rule its commander keeps to: not settled, the conservative reading), nor a size or Draw area… (the area
        // is a draft until the panel's Order: MissionPick.Give detaches then), nor Split (its new group inherits its command) or Air ops (a
        // panel opened).
        // ((Rework F2) A flight one of his commanders flies too: any order to it is his.)
        private static bool DetachesOn(OrderEntry entry) =>
            entry.By is TaskForce or Flight && entry.Kind == OrderEntryKind.Item && !entry.Rule && !entry.Pick && entry.Key != "split" && entry.Key != "airops"
            // ((Rework F3-2b) Assign to sector: a change of commander, not an order.)
            && entry.Key?.StartsWith("assign") != true
            // (The right-click menu's way to the panel: no order.)
            && entry.Key != OwnPanelKey
            // (Nor its Details…: a look at the unit (it never comes through Give; kept out here all the same).
            && entry.Key != OwnDetailsKey && entry.Look == null
            // (A land-attack salvo's size: a setting for Strike base, not an order.)
            && entry.Key?.StartsWith("salvo:") != true;

        // --- The right-click menu on another group of ours (0.20) ------------------------------------------------------

        // Asked for by a right-click on another group of ours at sea (Game/Patches/RightClickOrdersPatch), opened once the
        // right button is up (Frame), as a context menu opens: opened on the press, the release could land on its first item
        // (the menu's corner is at the pointer) and pick it. Called off if the mouse was dragged meanwhile, or by Close.
        private static Action _onRelease;
        private static UnityEngine.Vector3 _pressedAt;
        private static int _releasedFrame = -1;
        // A drag farther than this (pixels) between press and release is not a click: no menu.
        private const float ClickSlopPixels = 6;

        public static void OpenOnRelease(CampaignSim sim, Mover mover, TaskForce other, GeoPoint at) =>
            OnRelease(() => OpenOn(sim, mover, other, at, SeapowerUI.CampaignView.Instance));

        // (On an enemy port: the naval assault, OpenOn below.)
        public static void OpenOnRelease(CampaignSim sim, TaskForce taskForce, BaseDefinition port, GeoPoint at) =>
            OnRelease(() => OpenOn(sim, taskForce, port, at, SeapowerUI.CampaignView.Instance));

        private static void OnRelease(Action open)
        {
            Close();
            _onRelease = open;
            _pressedAt = UnityEngine.Input.mousePosition;
            _releasedFrame = -1;
        }

        // Every frame (CampaignUI): the menu asked for is opened the frame after the right button came up (its release is
        // then the map's, not the menu's).
        public static void Frame()
        {
            if (_onRelease == null)
                return;
            if (UnityEngine.Input.GetMouseButton(1))
            {
                _releasedFrame = -1;
                return;
            }
            if (_releasedFrame < 0)
            {
                _releasedFrame = UnityEngine.Time.frameCount;
                if ((UnityEngine.Input.mousePosition - _pressedAt).magnitude > ClickSlopPixels)
                    _onRelease = null;
                return;
            }
            if (UnityEngine.Time.frameCount <= _releasedFrame)
                return;
            Action open = _onRelease;
            _onRelease = null;
            try
            {
                open();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Orders menu: {e}");
            }
        }

        // Whether a right-click on `other` with `mover` selected gives this menu (else the plain course, as ever): one of our
        // task forces able to take a mission (not a convoy, at sea) on another group of ours at sea (a convoy too); one of our
        // flights on mission duty on one of our groups at sea (Cover).
        // (0.22 R5) And a tanker of ours on another flight of ours in the air, or a flight on one of our tankers (Refuel: OpenOn below).
        public static bool HasMenuOn(CampaignSim sim, Mover mover, Mover other) =>
            other is TaskForce group && group != mover && CanTakeMission(sim, mover) && group.SideId == mover.SideId && group.AtSea
            && group.Ships.Count > 0 && sim.State.TaskForces.Contains(group)
            || other is Flight theirs && mover is Flight ours && theirs != ours && theirs.SideId == ours.SideId && Career.MayOrder(sim.State, ours)
               && sim.State.Flights.Contains(theirs) && sim.State.Flights.Contains(ours)
               // (The tanker must be able to take the order: the receiver may be going home at bingo, R5.)
               && (Tankers.IsTanker(sim.State.Definition, ours.UnitIni) && !Tankers.IsTanker(sim.State.Definition, theirs.UnitIni) && CanTakeMission(sim, ours)
                   || Tankers.IsTanker(sim.State.Definition, theirs.UnitIni) && !Tankers.IsTanker(sim.State.Definition, ours.UnitIni) && CanTakeMission(sim, theirs));

        // (0.22 R5) Whether a flight not taking missions itself (going home at bingo) can still be refuelled: one of our tankers in
        // the air can take the order (the MISSION panel then offers only Refuel from a tanker).
        public static bool CanBeRefuelled(CampaignSim sim, Flight flight) =>
            flight != null && OrdersAllowed() && Career.MayOrder(sim.State, flight) && sim.State.Flights.Contains(flight) && flight.Airlift == null
            && !Tankers.IsTanker(sim.State.Definition, flight.UnitIni) && !Airlift.IsTransport(sim.State.Definition, flight.UnitIni)
            && sim.State.Flights.Any(f => f.SideId == flight.SideId && Tankers.IsTanker(sim.State.Definition, f.UnitIni) && CanTakeMission(sim, f));

        public static void OpenOnRelease(CampaignSim sim, Flight flight, Flight other, GeoPoint at) =>
            OnRelease(() => OpenOn(sim, flight, other, at, SeapowerUI.CampaignView.Instance));

        // (0.22 R5: the KC-10 works as the supply ships do, whose Replenish is on this menu) A tanker of ours
        // on another flight of ours: Fly here, Refuel <flight> (Missions.Refuel: it flies to it and fills its tanks from its load). A
        // flight on one of our tankers: Fly here, Refuel from <tanker> (the tanker is sent to it). Greyed with the reason when it
        // can't (no load, tanks full, a transport); the order under way ticked.
        private static void OpenOn(CampaignSim sim, Flight flight, Flight other, GeoPoint at, FrameworkElement host)
        {
            if (host == null || !HasMenuOn(sim, flight, other))
                return;
            var entries = new List<OrderEntry>();
            // (A flight going home at bingo takes no course from here: only the refuelling.)
            // ((Tutorial lessons 7 to 10) A flight's course its own key, "fly": LessonGates.Fly, opened by no lesson.)
            if (CanTakeMission(sim, flight))
            {
                var fly = E(flight, "fly", "Fly here", () => sim.Missions.Course(flight, at, append: false), "A new course to this point (as a right-click on the open map).");
                fly.Target = at;
                if (sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim))
                    fly.FlightDestination = sim.Orders.FlightDestination(flight, at, false);
                entries.Add(fly);
            }
            bool mine = Tankers.IsTanker(sim.State.Definition, flight.UnitIni);
            Flight tanker = mine ? flight : other, receiver = mine ? other : flight;
            var (tip, enabled) = RefuelTip(sim, tanker, receiver);
            bool under = tanker.Mission?.Kind == MissionKind.Refuel && tanker.Mission.TargetId == receiver.Id;
            string header = mine ? $"Refuel {other.Name}" : $"Refuel from {other.Name}";
            // (The order is the tanker's: checked on it when clicked.)
            var refuel = E(tanker, "refuel", header + (under ? " (under way)" : ""), () => sim.Missions.Refuel(tanker, receiver), tip, under ? true : (bool?)null, enabled);
            refuel.ReceiverId = receiver.Id;
            entries.Add(refuel);
            ShowMenu(sim, host, $"Orders menu for {flight.Name} on {other.Name}.", entries);
        }

        // What a Refuel of `receiver` by `tanker` does, or why it can't (then greyed).
        private static (string Tip, bool Enabled) RefuelTip(CampaignSim sim, Flight tanker, Flight receiver)
        {
            // (The tanker going home, landed or an airlift: as Missions.Refuel refuses it.)
            string refused = Tankers.TankerRefused(sim.State, tanker) ?? sim.Missions.FlightRefused(tanker) ?? Tankers.ReceiverRefused(sim.State, tanker, receiver)
                             ?? (Tankers.NeedT(sim.Catalog, receiver) < Tankers.MinT ? $"{receiver.Name}'s tanks are full." : null);
            if (refused != null)
                return (refused, false);
            double nm = GeoPoint.DistanceNm(tanker.Position, receiver.Position);
            string load = Tankers.Describe(tanker.TankerFuelT, Tankers.Capacity(sim.State.Definition, tanker.UnitIni));
            double need = Tankers.NeedT(sim.Catalog, receiver);
            return ($"{tanker.Name} flies to {receiver.Name} ({nm:N0} nm off; {(receiver.Mission != null ? $"{receiver.Name} keeps to its mission and is caught on its course" : $"{receiver.Name} turns to meet it")}) and, within {Tankers.MeetNm:0} nm, fills its tanks "
                    + $"({receiver.Name} at {100 * receiver.FuelNm / Math.Max(1, receiver.MaxFuelNm):0} %, {need:N1} t short) from its load ({load}). "
                    + $"Then it holds there; home once its load is given, or at its own bingo fuel (it never gives its own reserve).", true);
        }

        // The menu at the pointer (0.20: with a task force selected, a right-click on another allied task
        // force at sea opens a context menu to choose merge, follow, ...). A task force's on another of ours: Sail
        // here (the course a right-click gives elsewhere), Merge with it (Missions.Join: it sails to it; met, the clock stops
        // and the player sorts their ships out, UI/Merge), Follow it, Rendezvous with it. On a convoy of ours: Sail here,
        // Escort, Follow, Rendezvous (no merge: a convoy's ships stay with it). (0.22) A group with replenishment ships: Replenish
        // it too (not a convoy); on a group carrying loaded replenishment ships, Replenish from it (it is sent to this
        // one). A flight's on one of our groups: Fly here,
        // Cover. The order under way on that group ticked. Refusals come up as the game's alerts, as the MISSION panel's.
        private static void OpenOn(CampaignSim sim, Mover mover, TaskForce other, GeoPoint at, FrameworkElement host)
        {
            // Gone, in port, sunk or merged since the click, or a contact came up: no menu.
            if (host == null || !HasMenuOn(sim, mover, other))
                return;
            var entries = new List<OrderEntry>();
            GroupMission mission = mover.Mission;
            OrderEntry Item(string key, string header, MissionKind? kind, Func<string> order, string tip, bool enabled = true)
            {
                bool current = kind != null && mission?.Kind == kind && mission.TargetId == other.Id;
                var item = E(mover, key, current ? header + " (under way)" : header, order, tip, current ? true : (bool?)null, enabled);
                // Unlike a panel choice, the host's map item has a plain verb
                // for a key. Preserve the partner separately on both seats.
                if (kind != null) item.ReceiverId = other.Id;
                if (key == "fly" && mover is Flight ordered && (sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(sim)))
                {
                    item.Target = at;
                    item.FlightDestination = sim.Orders.FlightDestination(ordered, at, false);
                }
                if (sim.GuestView)
                {
                    if (key is "follow" or "escort" or "cover" or "rendezvous" or "replenish" or "merge") item.Key = key + ":" + other.Id;
                    else if (key == "course" || key == "fly") item.Target = at;
                    else item.Enabled = false;
                }
                return item;
            }
            double nm = GeoPoint.DistanceNm(mover.Position, other.Position);
            string what = $"Orders menu for {mover.Name} on {other.Name}.";

            if (mover is Flight flight)
            {
                entries.Add(Item("fly", "Fly here", null, () => sim.Missions.Course(flight, at, append: false), "A new course to this point (as a right-click on the open map)."));
                entries.Add(Item("cover", $"Cover {other.Name}", MissionKind.Cover, () => sim.Missions.Cover(flight, other, KeepRelieved),
                    $"Orbit over it, following it, until bingo fuel or its weapons are spent ({nm:N0} nm from {flight.Name})."));
                ShowMenu(sim, host, what, entries);
                return;
            }
            var taskForce = (TaskForce)mover;
            entries.Add(Item("course", "Sail here", null, () => sim.Missions.Course(taskForce, at, append: false), "A new course to this point (as a right-click on the open map)."));
            if (other.Convoy != null)
            {
                string to = sim.State.Base(other.Convoy.ToBaseId).name;
                entries.Add(Item("escort", $"Escort {other.Name}", MissionKind.Escort, () => sim.Missions.Escort(taskForce, other),
                    $"Sail with it to {to}, just ahead of it ({other.Ships.Count} ships, {nm:N0} nm from {taskForce.Name})."));
            }
            else
            {
                // One merge at a time: the one met waits for the player (its panel open).
                bool sorting = sim.State.PendingMerge != null;
                string merge = sorting ? "Two groups are sorting out their ships: finish that first (CONFIRM or Cancel in its panel)."
                    : nm <= Missions.MeetNm ? $"They are together: the clock stops while you sort out their ships, all into {other.Name} (it keeps its name and orders) or some each way."
                    : $"Sail to it ({nm:N0} nm); when they meet (within {Missions.MeetNm:0} nm) the clock stops and you sort out their ships: all into {other.Name} "
                      + "(it keeps its name and orders), or some each way.";
                // ((Rework M1a) In Career, not with a group outside the player's command, Sim/Career.MayExchange.)
                bool exchange = Career.MayExchange(sim.State, taskForce, other);
                entries.Add(Item("merge", $"Merge with {other.Name}", MissionKind.Join, () => sim.Missions.Join(taskForce, other),
                    exchange ? merge : Career.OutsideText(sim.State, other), enabled: !sorting && exchange));
            }
            entries.Add(Item("follow", $"Follow {other.Name}", MissionKind.Follow, () => sim.Missions.Follow(taskForce, other),
                $"Keep {Missions.FollowNm:0} nm astern of it wherever it sails, until given other orders or it is in port."));
            entries.Add(Item("rendezvous", $"Rendezvous with {other.Name}", MissionKind.Rendezvous, () => sim.Missions.Rendezvous(taskForce, other),
                $"Sail to meet it (aimed where it will be, {nm:N0} nm off now), then hold there."));
            // (0.22: replenishment ships give to fleets at sea, like merge/follow) A group with replenishment ships: its
            // loads to the other's ships (not a convoy's: it carries its own); greyed with the reason when it can't. (0.22 R4:
            // replenishing from any replenishment ship at sea: a submarine group's too, both ways.)
            List<Hull> tenders = Replenishment.ShipsOf(sim.State.Definition, taskForce);
            if (tenders.Count > 0 && other.Convoy == null)
            {
                string load = string.Join("; ", tenders.Select(s => $"{s.Name}: {Replenishment.Describe(s.Cargo, Replenishment.Capacity(sim.State.Definition, s.UnitIni))}"));
                bool loaded = Replenishment.Loaded(sim.State.Definition, taskForce);
                double hours = sim.Logistics.HoursToSupply(other);
                string tip = !loaded ? $"Its replenishment ships carry nothing: they load in a port of ours ({load})."
                    : $"Sail alongside it ({nm:N0} nm off) and give its ships the fuel and weapons they lack from the loads ({load}): "
                      + (hours <= 0 ? "it is full now. " : $"about {Math.Ceiling(hours):0} h once alongside. ") + "Then hold there.";
                entries.Add(Item("replenish", $"Replenish {other.Name}", MissionKind.Replenish, () => sim.Missions.Replenish(taskForce, other), tip, enabled: loaded));
            }
            // (0.22: replenishment worked only from the tanker's side) The other way round:
            // the group right-clicked carries replenishment ships with a load, so it is sent alongside the selected one (its
            // order, Missions.Replenish; ticked while it is on its way to this group).
            List<Hull> theirs = other.Convoy == null ? Replenishment.ShipsOf(sim.State.Definition, other) : new List<Hull>();
            // ((Rework M1a) An order to the other group: only one of the player's command.)
            if (theirs.Count > 0 && Replenishment.Loaded(sim.State.Definition, other) && Career.MayOrder(sim.State, other))
            {
                string load = string.Join("; ", theirs.Select(s => $"{s.Name}: {Replenishment.Describe(s.Cargo, Replenishment.Capacity(sim.State.Definition, s.UnitIni))}"));
                double hours = sim.Logistics.HoursToSupply(taskForce);
                bool under = other.Mission?.Kind == MissionKind.Replenish && other.Mission.TargetId == taskForce.Id;
                string tip = $"Send {other.Name} alongside {taskForce.Name} ({nm:N0} nm off) to give its ships the fuel and weapons they lack from the loads ({load}): "
                             + (hours <= 0 ? $"{taskForce.Name} is full now. " : $"about {Math.Ceiling(hours):0} h once alongside. ") + $"Then {other.Name} holds there.";
                var replenish = E(other, sim.GuestView ? $"replenish:{taskForce.Id}" : "replenishfrom", $"Replenish from {other.Name}{(under ? " (under way)" : "")}",
                    () => sim.Missions.Replenish(other, taskForce), tip, under ? true : (bool?)null);
                replenish.ReceiverId = taskForce.Id;
                entries.Add(replenish);
            }
            // ((Rework F3-2b: right-click on a TF on the map) The group right-clicked put under a sector: its own Assign to sector.)
            if (other.Convoy == null && AssignEntry(sim, other) is OrderEntry assign)
            {
                assign.Header = $"Assign {other.Name} to sector";
                entries.Add(assign);
            }
            ShowMenu(sim, host, what, entries);
        }

        // --- The right-click menu on a unit's own symbol (layout A) ------------------------------
        // The MISSION panel's own orders (Entries) at the pointer, under its six kinds, a kind with nothing for this unit left out; then its rules of
        // engagement and the way to the panel. EMCON stays in the panel. Asked for by Game/Patches/RightClickOrdersPatch, once the button is up. A choice
        // given here acts on the click, as on the other menus, except one that places an area on the map (Pick): the panel opens first, on that order, for its Order button.
        private const string OwnPanelKey = Tutorial.LessonGates.MissionPanelEntry;
        // (The menu's "Details…" (a Look, not an order) and the carrier group's "Air ops" (TaskForceEntries).
        internal const string OwnDetailsKey = "details", AirOpsKey = "airops";

        // Whether the unit gets its own menu. ((The menu opens for every unit of ours) Any of ours: one with no order
        // to take today (a convoy, a group in port, an airlift or unarmed flight, a flight going home with no tanker in reach; in Career one outside
        // his command) gets it with its name and Details… (CanLook); else, as before, one with an order to take (Entries: never the enemy's).
        public static bool HasOwnMenu(CampaignSim sim, Mover mover) => mover != null && (CanLook(sim, mover) || Entries(sim, mover).Count > 0);

        // (Whether the menu's Details… is shown: a task force or a flight of the player's side, ordered or not (the DETAILS
        // panel shows any of ours, as the bottom bar's DETAILS does; looking is never locked).
        public static bool CanLook(CampaignSim sim, Mover mover) => mover switch
        {
            // (A unit still in the campaign, as Takes asks; a stale selection gets no menu.)
            TaskForce taskForce => sim.State.IsPlayerSide(taskForce.SideId) && sim.State.TaskForces.Contains(taskForce),
            Flight flight => sim.State.IsPlayerSide(flight.SideId) && sim.State.Flights.Contains(flight),
            _ => false,
        };

        public static void OpenOwnOnRelease(CampaignSim sim, Mover mover) =>
            OnRelease(() => OpenOwn(sim, mover, SeapowerUI.CampaignView.Instance));

        private static void OpenOwn(CampaignSim sim, Mover mover, FrameworkElement host)
        {
            if (host == null || !HasOwnMenu(sim, mover))
                return;
            ShowMenu(sim, host, $"Orders menu for {mover.Name}.", OwnEntries(sim, mover));
        }

        // (Air ops, a carrier group's, out of the Group submenu: in
        // a block of its own at the top, right under the unit's name, a line under it (the MISSION panel keeps it under Group). And at the
        // foot "Details…" directly under "Open MISSION panel", for a task force or a flight, also when the panel's entry is not shown (a flight
        // going home that can only be refuelled): it opens the unit's DETAILS panel and is not an order (OrderEntry.Look).
        private static List<OrderEntry> OwnEntries(CampaignSim sim, Mover mover)
        {
            List<OrderEntry> all = Entries(sim, mover);
            var menu = new List<OrderEntry> { new OrderEntry { Kind = OrderEntryKind.Label, Header = mover.Name, Title = true } };
            OrderEntry airOps = all.FirstOrDefault(e => e.Kind == OrderEntryKind.Item && e.Key == AirOpsKey);
            if (airOps != null)
            {
                menu.Add(airOps);
                menu.Add(new OrderEntry { Kind = OrderEntryKind.Separator });
            }
            foreach (MissionClass kind in Enum.GetValues(typeof(MissionClass)))
            {
                List<OrderEntry> orders = all.Where(e => e.Kind == OrderEntryKind.Item && !e.Rule && e.Under == null && e.Class == kind && e.Key != AirOpsKey).ToList();
                if (orders.Count == 0)
                    continue;
                foreach (OrderEntry order in orders)
                    PanelFirstOnPicks(order, mover);
                var row = new OrderEntry { By = mover, Key = $"kind:{kind}", Header = UI.Mission.MissionPanelViewModel.TitleOf(kind) };
                row.Children.AddRange(orders);
                // (The settings that go with these orders: Keep relieved, the land-attack salvo.)
                List<OrderEntry> settings = all.Where(e => e.Under != null && orders.Any(o => e.Under.Contains(o.Key))).ToList();
                if (settings.Count > 0)
                {
                    row.Children.Add(new OrderEntry { Kind = OrderEntryKind.Separator });
                    row.Children.AddRange(settings);
                }
                menu.Add(row);
            }
            // ((1.0.4) Not the contact ring: the MISSION panel's alone.)
            List<OrderEntry> rules = all.Where(e => e.Rule && !e.Emcon && !e.Ring).ToList();
            if (rules.Count > 0)
            {
                menu.Add(new OrderEntry { Kind = OrderEntryKind.Separator });
                string now = rules.FirstOrDefault(r => r.Checked == true)?.Header;
                var row = new OrderEntry { By = mover, Key = "rules", Header = now == null ? "Rules of engagement" : $"Rules of engagement: {now}" };
                row.Children.AddRange(rules);
                menu.Add(row);
            }
            bool locked = Tutorial.LessonGates.Locked(sim.State, mover);
            bool panelShown = CanTakeMission(sim, mover) || locked && TakesMissions(sim, mover);
            // ((The menu opens for every unit of ours) Also for one with no order at all: its name, a line, Details….)
            bool details = CanLook(sim, mover);
            if (panelShown || details)
                menu.Add(new OrderEntry { Kind = OrderEntryKind.Separator });
            if (panelShown)
            {
                var panel = new List<OrderEntry>
                {
                    new OrderEntry { By = mover, Key = OwnPanelKey, Header = "Open MISSION panel", Order = () => { MissionPanelOpened?.Invoke(mover, null, null); return null; } },
                };
                // ((Tutorial lessons) Made after Entries' grey pass, so greyed here: with the MISSION button's lesson ("bar.mission"), or
                // the locked unit's own.)
                Tutorial.LessonGates.GreyMenu(sim.State, mover, panel);
                menu.AddRange(panel);
            }
            // (Details…: added after the lessons' grey pass and outside it, a Look and no Order: never greyed,
            // never through Give, never a detach.
            if (details)
                menu.Add(new OrderEntry { By = mover, Key = OwnDetailsKey, Header = "Details…", Look = () => DetailsRequested?.Invoke(mover) });
            return menu;
        }

        // A size, Draw area… or Orbit a point…: the panel up first (opened after, it would call the pick off), on the order they belong to.
        private static void PanelFirstOnPicks(OrderEntry order, Mover mover)
        {
            foreach (OrderEntry choice in order.Children.Where(c => c.Pick && c.Order != null))
            {
                Func<string> pick = choice.Order;
                choice.Order = () => MissionPanelOpened?.Invoke(mover, order.Class, order.Key) == true ? pick() : "The MISSION panel can't open now.";
            }
        }

        // --- The right-click menu on an enemy port (0.20) -------------------------------------------------------------

        // Whether a right-click on `port` with `mover` selected gives this menu: one of our task forces able to take a
        // mission (not a convoy, at sea) on an enemy port or naval base (Invasions.Invadable: or an island airfield with no port), whatever it
        // carries (short of battalions, the menu says so).
        public static bool HasMenuOn(CampaignSim sim, Mover mover, BaseDefinition port) =>
            port != null && mover is TaskForce && CanTakeMission(sim, mover) && sim.Invasions.Invadable(port, mover.SideId);

        // The naval assault (0.20: the player selects a fleet and right-clicks the port to invade from the sea; a
        // context menu pops up, greyed out when the player lacks the requirements): Sail here (the course a
        // right-click gives elsewhere); Invade it, the battalions aboard (Invasions.Required: any, rework G3b), greyed with the
        // reason as its tip when it has none (Invasions.AssaultRefused). Given, the group sails there; within InvadeNm of it its battalions
        // fight ashore, and the port is ours once its defenders are destroyed (Missions.Invade, Invasions.Ashore.cs). Under way on that
        // port: ticked, and picked again it changes nothing (a new order would start it over).
        private static void OpenOn(CampaignSim sim, TaskForce taskForce, BaseDefinition port, GeoPoint at, FrameworkElement host)
        {
            // Sunk, merged or in port since the click, a contact came up, or the port taken meanwhile: no menu.
            if (host == null || !HasMenuOn(sim, taskForce, port))
                return;
            var entries = new List<OrderEntry>
            {
                E(taskForce, "course", "Sail here", () => sim.Missions.Course(taskForce, at, append: false), "A new course to this point (as a right-click on the open map)."),
            };
            int have = sim.Invasions.Battalions(taskForce);
            string refused = sim.Invasions.AssaultRefused(taskForce, port);
            bool current = taskForce.Mission?.Kind == MissionKind.Invade && taskForce.Mission.BaseId == port.id;
            double nm = GeoPoint.DistanceNm(taskForce.Position, sim.State.Position(port));
            // (0.22: "its defences aren't counted" was wrong since bases fight: the approach battle, then the
            // battle ashore. (Rework G3b) Any battalions; the old hold is gone, an older save's on the classic rules too.)
            string tip = refused != null ? $"{refused} Landing ships carry the battalions (as many as they lift)."
                : current ? $"{taskForce.Name} is {sim.Missions.Describe(taskForce)}; it must stay within {Invasions.InvadeNm:0} nm of it."
                : $"Sail for it ({nm:N0} nm). {Invasions.ApproachNm:0} nm out its defences give battle (its land units, ships in port and ready aircraft). "
                  + $"Within {Invasions.InvadeNm:0} nm, {Invasions.InvadeHours:0} hours after that battle at the earliest, its battalions fight ashore against {port.name}'s defenders: it is ours once every one of them is destroyed. "
                  + "The more battalions land, the better their odds.";
            // ((Tutorial lessons 7 to 10) Keyed by its port, so lesson 10 opens Invade Varna alone: "order:invade:varna".)
            entries.Add(E(taskForce, $"invade:{port.id}", $"Invade {port.name} ({have} battalion{(have == 1 ? "" : "s")}){(current ? " (under way)" : "")}",
                current ? () => null : (Func<string>)(() => sim.Missions.Invade(taskForce, port)), tip, current ? true : (bool?)null, refused == null));
            entries[0].Target = at;
            ShowMenu(sim, host, $"Orders menu for {taskForce.Name} on {port.name}.", entries);
        }

        // --- The right-click menu on a beach (Rework I5) ----------------------------------------------------------------------------

        // ((Rework I5: the player picks a beach by right-clicking an enemy coastal cell with a landing group selected) Whether
        // a right-click at `at` with `mover` selected gives the beach menu: one of our task forces able to take a mission, with landing ships
        // (Invasions.LiftOf), on land of the land war (a cell under the point). Any such cell: the menu says why one can't be landed on.
        public static bool HasBeachMenuOn(CampaignSim sim, Mover mover, GeoPoint at) =>
            mover is TaskForce taskForce && sim.Fronts?.On == true && CanTakeMission(sim, mover) && sim.Invasions.LiftOf(taskForce) > 0
            && sim.Fronts.Map.CellAt(at.Lat, at.Lon) != null;

        public static void OpenBeachOnRelease(CampaignSim sim, TaskForce taskForce, GeoPoint at) =>
            OnRelease(() => OpenBeachOn(sim, taskForce, at, SeapowerUI.CampaignView.Instance));

        // ("Land on this beach": terrain, defenders as the fog allows, unloading 8 h) Sail here (the course a right-click gives
        // elsewhere); Land on this beach (Missions.LandBeach), its tip the preview (Invasions.BeachPreview: the terrain, the coastal garrison, the
        // division there where the land fog shows that cell, FrontFog; the 8 h), greyed with the reason when it can't (Invasions.BeachRefused);
        // at one of our beachheads, "Reinforce the beachhead". Under way on that cell: ticked.
        private static void OpenBeachOn(CampaignSim sim, TaskForce taskForce, GeoPoint at, FrameworkElement host)
        {
            if (host == null || !HasBeachMenuOn(sim, taskForce, at))
                return;
            LandCell cell = sim.Fronts.Map.CellAt(at.Lat, at.Lon);
            string place = sim.Invasions.BeachName(cell);
            var entries = new List<OrderEntry>
            {
                E(taskForce, "course", "Sail here", () => sim.Missions.Course(taskForce, at, append: false), "A new course to this point (as a right-click on the open map)."),
            };
            string refused = sim.Invasions.BeachRefused(taskForce, cell, at);
            bool current = taskForce.Mission?.Kind == MissionKind.LandBeach && taskForce.Mission.CellId == cell.Id;
            bool ours = sim.Fronts.OwnerOf(cell) == taskForce.SideId;
            // (The fog: our own cells and those the land fog clears for us, else the division there unseen; no fog of war, all seen.)
            bool seen = !sim.State.Definition.fogOfWar || FrontFog.Clear(FrontFog.Sight(sim.Fronts, taskForce.SideId, sim.Detection.RecceOf(taskForce.SideId))[cell.Index]);
            string tip = refused ?? (current ? $"{taskForce.Name} is {sim.Missions.Describe(taskForce)}." : sim.Invasions.BeachPreview(taskForce, cell, seen));
            // ((1.0.3, C4, "2. Troops too") Our supply harbour: troops landed through it (refused, with its reason, until it is set up).)
            bool harbour = ours && sim.Invasions.BeachheadAt(cell, taskForce.SideId)?.Harbour == true;
            string header = (harbour ? $"Land troops at the supply harbour {Invasions.At(place)}" : ours ? $"Reinforce the beachhead {Invasions.At(place)}" : "Land on this beach")
                            + (current ? " (under way)" : "");
            entries.Add(E(taskForce, "landbeach", header, current ? () => null : (Func<string>)(() => sim.Missions.LandBeach(taskForce, cell, at)), tip,
                current ? true : (bool?)null, refused == null));
            entries[0].Target = at;
            entries[1].Target = at;
            ShowMenu(sim, host, $"Orders menu for {taskForce.Name} on the beach {Invasions.At(place)}.", entries);
        }

        // --- Showing entries as a context menu ------------------------------------------------------------------------

        // The right-click menus: `entries` as a context menu at the pointer, in the game's looks (any menu open closes first). Every
        // kind of entry is shown (a group as a submenu, a label as the menu's section label, a toggle as a tick that keeps the menu open).
        private static void ShowMenu(CampaignSim sim, FrameworkElement host, string what, List<OrderEntry> entries)
        {
            // ((Rework E2: no control except STOP) None while a fast-forward runs.)
            if (Game.Session.FastForwarding.Active)
                return;
            // ((Tutorial lessons, the lock in the UI) The right-click menus' entries greyed as the MISSION panel's: Entries.)
            Tutorial.LessonGates.Grey(sim.State, entries);
            ContextMenu menu = NewMenu(host, what, out Style itemStyle, out Style separatorStyle);
            foreach (OrderEntry entry in entries)
                menu.Items.Add(MenuItemOf(sim, entry, menu, itemStyle, separatorStyle));
            Show(menu);
        }

        private static object MenuItemOf(CampaignSim sim, OrderEntry entry, ContextMenu menu, Style itemStyle, Style separatorStyle)
        {
            if (entry.Kind == OrderEntryKind.Separator)
                return separatorStyle != null ? new Separator { Style = separatorStyle } : new Separator();
            if (entry.Kind == OrderEntryKind.Label)
            {
                // A section label: an item in the game's look that can't be pointed at or focused (greyed, it would look like an
                // option out of reach; a bare TextBlock would be wrapped in an unstyled item that highlights and clicks).
                var label = new MenuItem
                {
                    Header = new TextBlock
                    {
                        Text = entry.Header,
                        FontSize = entry.Title ? 12 : 10,
                        FontWeight = entry.Title ? FontWeight.Medium : FontWeight.Normal,
                        Foreground = new SolidColorBrush(entry.Title ? Color.FromArgb(255, 0xF0, 0xA0, 0x34) : Color.FromArgb(255, 0x9A, 0xA0, 0xA6)),
                    },
                    IsHitTestVisible = false,
                    Focusable = false,
                };
                if (itemStyle != null)
                    label.Style = itemStyle;
                return label;
            }
            var item = new MenuItem { Header = entry.Header, IsEnabled = entry.Enabled };
            if (itemStyle != null)
                item.Style = itemStyle;
            // (A tip on a submenu's item would cover the submenu: only a greyed one's, saying why.)
            if (entry.Tip != null && (entry.Children.Count == 0 || !entry.Enabled))
            {
                item.ToolTip = entry.Tip;
                ToolTipService.SetShowDuration(item, CampaignUI.TooltipShowMs);
                // A greyed item still explains itself.
                ToolTipService.SetShowOnDisabled(item, true);
            }
            if (entry.Checked != null)
            {
                item.IsCheckable = entry.Kind == OrderEntryKind.Toggle || entry.Order != null;
                item.IsChecked = entry.Checked.Value;
            }
            if (entry.Kind == OrderEntryKind.Toggle)
            {
                // (0.25) A tick, not an order: clicked, the menu stays open; the item ticks and unticks itself (IsCheckable).
                item.StaysOpenOnClick = true;
                item.Checked += (sender, args) => entry.Turn?.Invoke(true);
                item.Unchecked += (sender, args) => entry.Turn?.Invoke(false);
                return item;
            }
            foreach (OrderEntry child in entry.Children)
                item.Items.Add(MenuItemOf(sim, child, menu, itemStyle, separatorStyle));
            var review = entry.Order == null ? null : Review(sim, entry);
            if (entry.Order != null)
                item.Click += (sender, args) =>
                {
                    args.Handled = true;
                    menu.IsOpen = false;
                    if (review != null && !review.Current(sim, entry.By, Game.Session.SharedCampaign.HostLink))
                    {
                        Game.Session.GameAlerts.Raise(Core.Multiplayer.MissionIntent.Changed);
                        return;
                    }
                    Give(sim, entry);
                };
            // (A Look (Details…): the menu closes and it is shown; no order, so not through Give.
            else if (entry.Look != null)
                item.Click += (sender, args) =>
                {
                    args.Handled = true;
                    menu.IsOpen = false;
                    Look(entry);
                };
            return item;
        }

        // A new menu at the pointer, hung on the anchor, in the game's looks, found from the map view (a menu opened in code
        // has no parent to find them through); any menu open closes first.
        private static ContextMenu NewMenu(FrameworkElement host, string what, out Style itemStyle, out Style separatorStyle)
        {
            Close();
            Plugin.Log.LogInfo(what);
            Canvas anchor = AnchorIn(host);
            if (anchor == null)
                Plugin.Log.LogWarning("Orders menu: the campaign view has no panel to hang it on.");
            var menu = new ContextMenu { Placement = PlacementMode.MousePoint, PlacementTarget = (UIElement)anchor ?? host };
            _open = menu;
            if (anchor != null)
                anchor.ContextMenu = menu;
            menu.Closed += (sender, args) =>
            {
                _closedFrame = UnityEngine.Time.frameCount;
                if (_open == menu)
                    _open = null;
                if (anchor != null && anchor.ContextMenu == menu)
                    anchor.ContextMenu = null;
            };
            if (host.TryFindResource(typeof(ContextMenu)) is Style menuStyle)
                menu.Style = menuStyle;
            itemStyle = host.TryFindResource(typeof(MenuItem)) as Style;
            // (The game's separator style is keyed by a ResourceKey, which Noesis's lookup refuses: only string and Type keys.
            // Without it, the default separator.)
            separatorStyle = null;
            try
            {
                separatorStyle = host.TryFindResource(MenuItem.SeparatorStyleKey) as Style;
            }
            catch (ArgumentException)
            {
            }
            return menu;
        }

        private static void Show(ContextMenu menu)
        {
            menu.IsOpen = true;
            // Whether it is really up, a frame on (IsOpen stays true whether or not anything shows): for the logs.
            UniRx.ObservableExtensions.Subscribe(UniRx.Observable.NextFrame(), _ =>
                Plugin.Log.LogInfo($"Orders menu: open {menu.IsOpen}, in a tree {VisualTreeHelper.GetParent(menu) != null}, {menu.ActualWidth:0}x{menu.ActualHeight:0} px."));
        }

        // Missions go to our warship task forces at sea (convoys sail for their port; ships in port sortie first) and our
        // flights in the air (not on their way home, nor airlifts), and not while the deployment scene is up.
        public static bool CanTakeMission(CampaignSim sim, Mover mover) =>
            // ((Rework M1a: orders only inside the command) The one check: Sim/Career.Commands (in Theatre Commander, one of ours).)
            // ((Tutorial lessons, the lock in the UI) And opened by the lessons: Career.MayOrder.)
            // ((1.0.4) A flight still on the ground: Takes' Missions.GroundRefused holds the same checks, read off the pending flight (asked each frame
            // while a map pick runs for it: nothing made).)
            OrdersAllowed() && mover != null && !Game.Session.SharedCampaign.Reserved(mover.Id) &&
            (mover is Flight { OnGround: not null } || Career.MayOrder(sim.State, mover)) && Takes(sim, mover);

        // ((Tutorial lessons) The same for a unit of his the lessons have not opened: one that would take a mission once they do (its
        // MISSION button and its orders shown, grey or refused). Without lessons, no other unit than CanTakeMission's.)
        public static bool TakesMissions(CampaignSim sim, Mover mover) =>
            OrdersAllowed() && mover != null && Career.Commands(sim.State, mover) && Takes(sim, mover);

        private static bool Takes(CampaignSim sim, Mover mover) => mover switch
        {
            TaskForce taskForce => taskForce.AtSea && taskForce.Convoy == null && sim.State.TaskForces.Contains(taskForce),
            // ((1.0.4) Or the stand-in of one still on the ground that may be given an order there: Missions.Ground.)
            Flight flight => !flight.Returning && flight.Airlift == null && !flight.Unarmed && sim.State.LiveFlight(flight)
                             && (flight.OnGround == null || sim.Missions.GroundRefused(flight.OnGround) == null),
            _ => false,
        };

        private static string SetRules(CampaignSim sim, TaskForce taskForce, Rules rules)
        {
            if (taskForce.Rules == rules)
                return null;
            taskForce.Rules = rules;
            sim.State.Tell(taskForce.SideId, $"{taskForce.Name}: {Describe(rules).ToLowerInvariant()}.", MessageKind.Fleet, MessageLevel.Routine, taskForce.Position, taskForce.Id);
            return null;
        }

        // ((1.0.4 contact rings, S1, S5) A group's contact ring set from its MISSION panel.
        private static string SetRing(CampaignSim sim, TaskForce taskForce, ContactRing ring)
        {
            sim.Battles.SetRing(taskForce, ring);
            return null;
        }

        // "Patrol", "Hunt", "Escort Convoy 3", "CAP", "Cover DESRON 15", "Search", "Follow CTG 70.1", "Rendezvous with CTG 70.1",
        // "Merge with CTG 70.1", "Invade Sasebo" (short, for the bottom bar and the Forces list). ((Rework Q1.2) Core/Sim/MissionNames: the
        // Fleet panel names its groups' missions too.)
        public static string MissionName(CampaignSim sim, Mover mover) => MissionNames.Of(sim, mover);

        public static string Describe(Rules rules) => rules switch
        {
            Rules.AvoidContact => "Avoid contact",
            _ => "Engage all",
        };
    }
}
