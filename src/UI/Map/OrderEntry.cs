using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Map
{
    // ((Tutorial lessons, the lock in the UI) Moved out of OrdersMenu.cs unchanged, so the lessons' pass over an orders list
    // (UI/Lessons/LessonGates.Grey) is tested outside the game with the list's own type.)

    // What an entry of an orders list is: an order (or a group of choices), a section label, a line, or a tick that is a setting.
    internal enum OrderEntryKind
    {
        Item,
        Label,
        Separator,
        Toggle,
    }

    // (0.25: the mission context menu as its own draggable panel, like the air ops one) One entry of an
    // orders list, made once by OrdersMenu (Entries: a unit's missions; the right-click menus' entries) and shown either as a
    // context menu's item (ShowMenu: the right-click menus on the map, which stay menus) or as a row of the MISSION panel
    // (UI/Mission/MissionPanelViewModel). An Item with an Order is clicked (Give); one with none is a group of choices (Children: a
    // submenu, or the panel's buttons beside or under its title), greyed with its reason as its tip when it has none to offer.
    internal sealed class OrderEntry
    {
        public OrderEntryKind Kind = OrderEntryKind.Item;
        // The same from one refresh to the next while it means the same choice (the panel keeps its row, and the button under the
        // mouse, by it): "patrol", "patrol:40", "escort:17", "rules:AvoidContact".
        public string Key;
        // As the menu says it ("Patrol an area (under way)", "80 nm across...").
        public string Header;
        // (The panel) a choice's short label, a button in a row beside the others ("80 nm", "Draw area…"); null: the header.
        public string Short;
        public string Tip;
        public bool Enabled = true;
        // Null: not a choice that can be "the one under way"; true: the mission or rule under way (ticked, the panel's lit).
        public bool? Checked;
        // Whose order it is (it may be another unit's: a tanker sent to the flight), checked it can still take one when clicked.
        public Mover By;
        // The order, giving the refusal to show as the game's alert (null: given).
        public Func<string> Order;
        // A Toggle's: what it sets, ticked or not (Checked: as it is).
        public Action<bool> Turn;
        // ((The right-click menu's "Details…") A menu entry that only shows something: clicked, the menu closes
        // and it is shown. Not an order: it never goes through OrdersMenu.Give (which refuses a unit that can take no mission now, and the
        // menu also opens for a flight going home), takes no unit from its commander, and the lessons never grey it (UI/Lessons/LessonGates:
        // looking at a unit is never locked).
        public Action Look;
        // A group's choices as a row of short buttons (the sizes), not a list one under another (convoys, bases, tankers).
        public bool Inline;
        public readonly List<OrderEntry> Children = new List<OrderEntry>();

        // A Label that names the unit at the top of its right-click menu (OwnEntries): larger and in the game's orange.
        public bool Title;

        public bool IsGroup => Kind == OrderEntryKind.Item && Order == null && Look == null;
        public string Label => Short ?? Header;

        // --- (Rework F0: a more polished, friendlier mission panel) What the redesigned MISSION panel reads
        // (UI/Mission/MissionPanelViewModel): the context menus ignore all of it. ---
        // The kind of mission a unit's entry is listed under (the panel's list on the left); a choice's is its parent's.
        public MissionClass Class;
        // Its one line under the chips ("Sail round a box you place on the map, again and again, until given other orders.").
        public string Description;
        // Acts on the click, as before (Split, Air ops, End mission, Stop relief, RTB): no Order button, no preview.
        public bool Instant;
        // A setting shown with these entries' choices (by Key): the Keep relieved tick with a flight's patrol, cover and search; the
        // land-attack salvo with Strike base. Listed with no kind of its own.
        public string[] Under;
        // A choice that places an area on the map (a size, Draw area…, Orbit a point…): MissionPick, the placed area then a draft
        // the panel's Order gives (MissionPick.Draft).
        public bool Pick;
        // An area mission's kind (Patrol, Hunt, Cap, Search, TankerStation): its choices are Picks, its draft of this kind.
        public MissionKind? AreaKind;
        // A choice's place (the convoy, the group, the base, the lane's stretch, the flight): the preview's "where" and the dashed
        // line drawn to it on the map while it is chosen and not yet ordered.
        public GeoPoint? Target;
        // A direct map item may identify its partner without a submenu key.
        // Refuel is always issued by the tanker, even from the receiving flight's menu.
        public int ReceiverId;
        internal Core.Multiplayer.MissionIntent InstantReview;
        internal string HarbourTerms;
        internal string FlightDestination;
        // Assign to sector keeps the parent shown when the choices were listed.
        internal int? SectorParent;
        // A rule of engagement (the panel's segmented control under the missions).
        public bool Rule;
        internal Rules ShownRules;
        internal EmconSetting ShownEmcon;
        internal EmconMode ShownDefault;

        internal bool SettingCurrent(Core.Sim.CampaignSim sim)
        {
            if (!Rule || !sim.GuestView && !Core.Multiplayer.SharedRecovery.OwnsCampaign(sim)) return true;
            if (By is not TaskForce group || !sim.State.TaskForces.Contains(group)) return false;
            if (Ring) return RingState != null && sim.Battles.RingOf(group).Setting == RingState.Setting;
            if (Emcon) return ShownEmcon == group.Emcon && ShownDefault == sim.State.EmconDefault;
            return ShownRules == group.Rules;
        }
        // ((Rework O2) An EMCON setting: a Rule too (kept out of the missions and of the detach rule alike), shown in its own segmented control
        // under the rules of engagement, not among them.)
        public bool Emcon;
        // ((1.0.4 contact rings, S5) A contact ring setting: a Rule too (kept out of the missions, the detach rule and the right-click menu's
        // rules), shown in its own segmented control, CONTACT RING, between the rules of engagement and EMCON.)
        public bool Ring;
        // Its group's ring now, as the entry was made from it (Battles.RingOf, once a list): the panel's two lines read it, not again.
        public Core.Sim.Battles.RingNow RingState;
        // ((Rework G7) A strike's choice: the strike order under way it counts for (the row's "your order", the PREVIEW's verdict); a land site's
        // row, its order (its Key names no base, "strike:site:12"); a group's, how many it would fire.)
        public AdmiraltyOrder StrikeOrder, Site;
        public int Salvo;
        internal string StrikeTerms;

        // Its name without "(under way)" nor the dots ("Patrol an area"): the Order button's. ((1.0.4) Nor "(ordered)": a flight still on the
        // ground given it there, OrdersMenu.Lit.)
        public string Name => (Header ?? "").Replace(" (under way)", "").Replace(" (ordered)", "").TrimEnd('.', '…', ' ');
    }

    // (Rework F0: six kinds (Move, Patrol and search, Escort and cover, Strike, Logistics, Group) on the left) The kind
    // a mission is listed under in the MISSION panel. Every order the panel gives is one the mod had before (the context menus, the bottom
    // bar's RTB): grouped, not new.
    internal enum MissionClass
    {
        Move,
        PatrolSearch,
        EscortCover,
        Strike,
        Logistics,
        Group,
    }
}
