using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Mission
{
    // A row of the MISSION panel made from one OrderEntry: (rework F0) a mission's chip, one of its choices (a size, Draw area…, a convoy,
    // a base...), a setting shown with it (the Keep relieved tick, the land-attack salvo and its numbers) or a rule of engagement. Kept
    // while its entry means the same choice (Id), its texts, greying and lit state read again in place (Fill), so the button under the
    // mouse is never made anew by a refresh (the bottom bar's F12 lesson). Its kind never changes (it is part of the Id), so its
    // visibilities are set once.
    public sealed class MissionRow : Observable
    {
        internal string Id { get; }
        internal OrderEntry Entry;

        private string _title, _name, _toolTip;
        private bool _enabled, _checked, _isOn, _selected, _ordered;
        // ((Rework G7) The target of a strike order of his: STRIKE and "your order" at the row's right.)
        public bool Ordered
        {
            get => _ordered;
            private set
            {
                if (Set(ref _ordered, value))
                    OnChanged(nameof(OrderedVisibility));
            }
        }
        public Visibility OrderedVisibility => _ordered ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G10) The tag beside "your order".)
        private string _orderTag = "STRIKE";
        public string OrderTag { get => _orderTag; private set => Set(ref _orderTag, value); }
        public string Title { get => _title; private set => Set(ref _title, value); }
        // (Rework F0) A chip's name, without "(under way)": lit instead.
        public string Name { get => _name; private set => Set(ref _name, value); }
        public string ToolTip { get => _toolTip; private set => Set(ref _toolTip, value); }
        public bool Enabled { get => _enabled; private set => Set(ref _enabled, value); }
        // The mission or rule under way (lit in the game's orange, as the bottom bar's toggles are while their panel is open).
        public bool Checked { get => _checked; private set => Set(ref _checked, value); }
        // (Rework F0) The chip or choice picked in the panel and not yet ordered (outlined).
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }

        // The tick's state (Keep relieved): ticked or unticked by the player, it is set at once (OrderEntry.Turn).
        // ((The lessons' grey ticks) A greyed tick does nothing: its box is disabled too, and the state shown is told again.)
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (!_enabled)
                {
                    OnChanged(nameof(IsOn));
                    return;
                }
                if (!Set(ref _isOn, value))
                    return;
                try
                {
                    Entry?.Turn?.Invoke(value);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Mission panel, {Entry?.Header}: {e}");
                }
            }
        }

        public ICommand Command { get; internal set; }
        public ObservableCollection<MissionRow> Choices { get; } = new ObservableCollection<MissionRow>();

        public Visibility ToggleVisibility { get; }
        public Visibility GroupVisibility { get; }
        // (Rework F0: a mission that can't be given now is shown dashed and greyed with the reason) A greyed chip's dashed outline.
        public Visibility DashedVisibility => Enabled ? Visibility.Collapsed : Visibility.Visible;
        public double TitleOpacity => Enabled ? 1 : 0.45;

        internal MissionRow(string id, OrderEntry entry)
        {
            Id = id;
            ToggleVisibility = entry.Kind == OrderEntryKind.Toggle ? Visibility.Visible : Visibility.Collapsed;
            GroupVisibility = entry.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        }

        // Its entry as listed now (a kept row: its texts, greying and lit state; its own choices kept the same way).
        internal void Fill(OrderEntry entry, Func<OrderEntry, MissionRow> make)
        {
            Entry = entry;
            Title = entry.Label;
            Name = entry.Name;
            ToolTip = entry.Tip;
            Ordered = entry.StrikeOrder != null;
            OrderTag = entry.StrikeOrder?.IsAirSupport == true ? AdmiraltyList.KindTag(OrderKind.AirSupport) : "STRIKE";
            if (Set(ref _enabled, entry.Enabled, nameof(Enabled)))
            {
                OnChanged(nameof(TitleOpacity));
                OnChanged(nameof(DashedVisibility));
            }
            // (A group is lit while one of its choices is under way.)
            Checked = entry.Checked == true || entry.IsGroup && entry.Children.Any(c => c.Checked == true);
            // (Read back without turning it: the setting is as the entry says.)
            Set(ref _isOn, entry.Checked == true, nameof(IsOn));
            RowSync.Sync(Choices, entry.Children, r => r.Id, MissionPanelViewModel.IdOf, make, (row, child) => row.Fill(child, make));
        }
    }

    // (Rework F0) One of the six kinds of mission on the panel's left: its icon and name, picked (Selected), lit while a
    // mission of its kind is under way (Checked), greyed with the reason when the unit has none of its kind. Six, made once.
    public sealed class MissionKindRow : Observable
    {
        internal MissionClass Class { get; }
        public string Title { get; }
        public Geometry Icon { get; }
        public ICommand Command { get; internal set; }
        private readonly string _about;

        private bool _selected, _enabled = true, _checked;
        private string _toolTip;
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public bool Enabled { get => _enabled; private set => Set(ref _enabled, value); }
        public bool Checked { get => _checked; private set => Set(ref _checked, value); }
        public string ToolTip { get => _toolTip; private set => Set(ref _toolTip, value); }

        internal MissionKindRow(MissionClass kind, string title, string icon, string about)
        {
            Class = kind;
            Title = title;
            _about = about;
            _toolTip = about;
            try
            {
                Icon = Geometry.Parse(icon);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Mission panel, {title}'s icon: {e.Message}");
            }
        }

        internal void Fill(bool any, bool underWay, string unit)
        {
            Enabled = any;
            Checked = underWay;
            ToolTip = any ? _about : $"{unit} has no mission of this kind now. ({_about})";
        }
    }

    // (Rework F1) One button of the commander block's segmented controls (a stance, a "Call me for"): its name, lit when in force, its tip.
    // Made once; its lit state read again in place (the button under the mouse is never made anew).
    public sealed class CommandOption : Observable
    {
        private bool _checked;
        public string Title { get; }
        public string ToolTip { get; }
        public bool Checked { get => _checked; internal set => Set(ref _checked, value); }
        public ICommand Command { get; internal set; }

        internal CommandOption(string title, string tip)
        {
            Title = title;
            ToolTip = tip;
        }
    }

    // (Rework F1) One of the commander's four ranked priorities: "1. Surface groups", with up and down (the first can't go up, the last down).
    public sealed class PriorityRow : Observable
    {
        private string _title;
        private bool _upEnabled, _downEnabled;
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public bool UpEnabled { get => _upEnabled; internal set => Set(ref _upEnabled, value); }
        public bool DownEnabled { get => _downEnabled; internal set => Set(ref _downEnabled, value); }
        public string UpTip => "Up: wanted more (the first ×2, the second ×1.5, the rest ×1).";
        public string DownTip => "Down: wanted less.";
        public ICommand UpCommand { get; internal set; }
        public ICommand DownCommand { get; internal set; }
    }

    // A line of the preview ("Where", "Box 80 nm across, centred 40 nm NE of Tsushima").
    public sealed class PreviewLine
    {
        public string Label { get; set; }
        public string Value { get; set; }
    }

    // (0.25: the mission context menu as its own draggable panel, like AIR OPS) The MISSION panel, in a window of
    // its own (WindowService, docked at the bottom beside AIR OPS and the task force panel until dragged, its place remembered), opened and
    // closed by the bottom bar's MISSION toggle and the task force panel's MISSION; it follows the selection (CampaignUI.FollowMission).
    // (Rework F0: a more polished, friendlier mission panel) Laid out as
    // follows: a header (the unit's picture, name and size; "Now: <mission> · fuel N % · weapons N %"); on the left the six kinds of mission
    // (MissionClass: Move, Patrol and search, Escort and cover, Strike, Logistics, Group); on the right the kind's missions as chips, one
    // that can't be given now dashed and greyed with its reason (its tip, and a line under the chips); the chosen one's line of description,
    // its choices (the sizes and Draw area…, the convoys, groups, bases or tankers to pick) and settings (Keep relieved, the salvo); then a
    // PREVIEW (where, the way there at its map speed, its time on station by fuel, the enemy the side knows of there: Sim/MissionPreview),
    // drawn on the map too (WaypointLayer.ShowDraft: the area placed dashed, a dashed line to where it would go); then Cancel and "Order
    // <mission>". A chip no longer gives its order on the click: the Order button does, after a size and a click on the map (the area is a
    // draft until then: MissionPick.Draft) or a pick from the list. Split, Air ops, End mission, Stop relief and RTB still act on the click
    // (OrderEntry.Instant). Under the body the rules of engagement as a segmented control, and the commander's place (F1 fills it; hidden
    // now). Its entries are OrdersMenu.Entries' (no mission logic here); a refusal comes up as the game's alert.
    public sealed class MissionPanelViewModel : ViewModel
    {
        private readonly CampaignSim _sim;

        // The kinds' icons (24 x 24, stroked): an arrow, a magnifier, a shield, a crosshair, a drop, three squares.
        private static readonly (MissionClass Kind, string Title, string Icon, string About)[] KindsOf =
        {
            (MissionClass.Move, "Move", "M 2,12 L 18,12 M 12,6 L 18,12 L 12,18", "Follow, rendezvous or merge with another group of ours; return to port; end the mission; a flight's RTB."),
            (MissionClass.PatrolSearch, "Patrol and search", "M 10,3 A 7,7 0 1 1 9.99,3 M 15,15 L 21,21", "Patrol or hunt in an area, a combat air patrol, a search: placed on the map."),
            (MissionClass.EscortCover, "Escort and cover", "M 12,2 L 20,5 L 20,11 C 20,16 16,20 12,22 C 8,20 4,16 4,11 L 4,5 Z", "Escort a convoy, cover a group of ours or a landing, cover a supply lane, guard a base."),
            (MissionClass.Strike, "Strike", "M 12,4 A 8,8 0 1 1 11.99,4 M 12,1 L 12,8 M 12,16 L 12,23 M 1,12 L 8,12 M 16,12 L 23,12", "Strike an enemy base."),
            (MissionClass.Logistics, "Logistics", "M 12,3 C 12,3 5,11 5,15 A 7,7 0 0 0 19,15 C 19,11 12,3 12,3 Z", "Refuelling from a tanker, a tanker's station, replenishment at sea."),
            (MissionClass.Group, "Group", "M 3,9 L 9,9 L 9,15 L 3,15 Z M 15,9 L 21,9 L 21,15 L 15,15 Z M 9,3 L 15,3 L 15,7 L 9,7 Z", "Split the task force; assign it to a sector; a carrier's AIR OPS."),
        };

        // A kind's name, as the panel's list says it (also the right-click menu's: OrdersMenu.OwnEntries).
        internal static string TitleOf(MissionClass kind) => KindsOf.First(k => k.Kind == kind).Title;

        internal MissionPanelViewModel(CampaignSim sim)
        {
            _sim = sim;
            foreach (var (kind, title, icon, about) in KindsOf)
            {
                var row = new MissionKindRow(kind, title, icon, about);
                row.Command = Command("Mission panel kind", () => PickKind(row));
                Kinds.Add(row);
            }
            OrderCommand = Command("Mission panel order", Order);
            CancelCommand = Command("Mission panel cancel", CancelChoice);
            RecallCommand = Command("Mission panel recall", Recall);
            // ((Rework F1) The commander block's controls, made once.)
            foreach (Stance stance in new[] { Stance.Attack, Stance.Hold, Stance.Defend })
            {
                var option = new CommandOption(CommandRules.Describe(stance),
                    $"Takes on an enemy when its strength is at least {CommandRules.Odds(stance):0.0} times the enemy's; reacts within {CommandRules.ReachNm(stance):0} nm.");
                option.Command = Command("Mission panel stance", () => Steer(s => s.Stance = stance, CommandRules.StanceKey));
                Stances.Add(option);
            }
            foreach (CallMe call in new[] { CallMe.Important, CallMe.Every, CallMe.None })
            {
                var option = new CommandOption(CommandRules.Describe(call), call switch
                {
                    CallMe.Every => "Every battle of its group comes to you on the contact screen (Leave to commander is the first choice).",
                    CallMe.None => "Its battles are always left to it (auto-resolved), never brought to you.",
                    _ => "Only an important battle (a carrier or capital ship, a landing, ten of our units or more) comes to you; the others are left to it (auto-resolved).",
                });
                option.Command = Command("Mission panel call me", () => Steer(s => s.CallMe = call, CommandRules.CallMeKey));
                CallMes.Add(option);
            }
            for (int i = 0; i < 4; i++)
            {
                int at = i;
                var row = new PriorityRow();
                row.UpCommand = Command("Mission panel priority up", () => MovePriority(at, -1));
                row.DownCommand = Command("Mission panel priority down", () => MovePriority(at, +1));
                Priorities.Add(row);
            }
            EscortsUpCommand = Command("Mission panel escorts up", () => Steer(s => s.CarrierEscorts = Math.Min(MaxEscortsKept, s.CarrierEscorts + 1)));
            EscortsDownCommand = Command("Mission panel escorts down", () => Steer(s => s.CarrierEscorts = Math.Max(0, s.CarrierEscorts - 1)));
            DrawLimitCommand = Command("Mission panel draw limit", DrawLimit);
            ClearLimitCommand = Command("Mission panel clear limit", () => Steer(s => s.Limit = null));
            ReleaseCommand = Command("Mission panel release", Release);
            ToggleSteeringCommand = Command("Mission panel steering fold", () =>
            {
                _steeringOpened = !_steeringOpened;
                FoldSteering(!_directControl);
            });
            // ((Rework F4b) The commander's card: its node the group shown's.)
            Card = new UI.Command.CommanderCardViewModel(sim, () => Node, Refresh);
            MissionPick.LimitDrawn = OnLimitDrawn;
        }

        // --- (Rework F1: commanders always exist, the player chooses direct/manual control or not) The commander block. ---
        // Every task force of ours has its commander (a title until F4 names them). "Direct control" ticked: the player commands it (Manual);
        // unticked: its commander runs it (Automatic), inside its mission or on a free hand (AI/PlayerCommand). Its steering (stance, Call me
        // for, the ranked priorities, the limits) is always shown and can be set; under direct control it is dimmed, "used when you release
        // it". A direct order took it from its commander (the detach rule): "Release to commander" gives it back. Setting any of this is no
        // order: it never takes the group from its commander.
        public const int MaxEscortsKept = 8;

        public ObservableCollection<CommandOption> Stances { get; } = new ObservableCollection<CommandOption>();
        public ObservableCollection<CommandOption> CallMes { get; } = new ObservableCollection<CommandOption>();
        public ObservableCollection<PriorityRow> Priorities { get; } = new ObservableCollection<PriorityRow>();
        public ICommand EscortsUpCommand { get; }
        public ICommand EscortsDownCommand { get; }
        public ICommand DrawLimitCommand { get; }
        public ICommand ClearLimitCommand { get; }
        public ICommand ReleaseCommand { get; }

        private string _automationText, _commanderTitle, _commanderDoing, _escortsText, _limitText, _directTip;
        private bool _directControl, _keepCarrierBack, _clearLimitEnabled;
        private double _steeringOpacity = 1;
        private Visibility _automationVisibility = Visibility.Collapsed, _commanderVisibility = Visibility.Collapsed, _releaseVisibility = Visibility.Collapsed,
            _steeringNoteVisibility = Visibility.Collapsed, _carrierVisibility = Visibility.Collapsed, _doingVisibility = Visibility.Collapsed;

        // The header's line: "Direct control" or "Commander: <title>".
        public string AutomationText { get => _automationText; private set => Set(ref _automationText, value); }
        // ((F6) The header's control light, drawn: UI/Kit/Lights.)
        private Brush _automationFill, _automationStroke;
        public Brush AutomationFill { get => _automationFill; private set => Set(ref _automationFill, value); }
        public Brush AutomationStroke { get => _automationStroke; private set => Set(ref _automationStroke, value); }
        public string CommanderTitle { get => _commanderTitle; private set => Set(ref _commanderTitle, value); }
        // What its commander is doing ("intercepting Frunze Group"), while it runs the group.
        public string CommanderDoing { get => _commanderDoing; private set => Set(ref _commanderDoing, value); }
        public Visibility DoingVisibility { get => _doingVisibility; private set => Set(ref _doingVisibility, value); }
        public string DirectTip { get => _directTip; private set => Set(ref _directTip, value); }
        public Visibility ReleaseVisibility { get => _releaseVisibility; private set => Set(ref _releaseVisibility, value); }
        public Visibility SteeringNoteVisibility { get => _steeringNoteVisibility; private set => Set(ref _steeringNoteVisibility, value); }
        public double SteeringOpacity { get => _steeringOpacity; private set => Set(ref _steeringOpacity, value); }
        public Visibility CarrierVisibility { get => _carrierVisibility; private set => Set(ref _carrierVisibility, value); }
        public string EscortsText { get => _escortsText; private set => Set(ref _escortsText, value); }
        public string LimitText { get => _limitText; private set => Set(ref _limitText, value); }
        public bool ClearLimitEnabled { get => _clearLimitEnabled; private set => Set(ref _clearLimitEnabled, value); }

        // The tick: on, the player commands it (Manual); off, its commander runs it (Automatic).
        public bool DirectControl
        {
            get => _directControl;
            set
            {
                if (_sim.State.Command?.HumanOnly == true || !Set(ref _directControl, value) || !(Node is CommandNode node))
                    return;
                Guard(() =>
                {
                    CommandTree tree = _sim.State.Command;
                    if (value)
                        tree.Set(node, Automation.Manual);
                    else if (node.Detached)
                        tree.ReturnToAutomatic(node);
                    else
                        tree.Set(node, Automation.Automatic);
                    tree.Sync(_sim.State);
                });
                Rebuild();
            }
        }

        // "Don't commit the carrier".
        public bool KeepCarrierBack
        {
            get => _keepCarrierBack;
            set
            {
                if (Set(ref _keepCarrierBack, value))
                    Steer(s => s.KeepCarrierBack = value);
            }
        }

        // The node of the task force shown (null: none, an enemy's, a flight).
        // ((Rework M1a) In Career, none for the player's post itself: he is its commander, there is no other to steer or release it to.)
        private CommandNode Node => Mover is TaskForce group && Ours(group) && _sim.State.Command?.NodeOf(group.Id) is CommandNode node && node.Id != _sim.State.Command.PlayerNodeId ? node : null;

        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Mission panel, commander of {Mover?.Name}: {e}");
            }
        }

        // A steering setting changed: on the node, at once; no order, no detach.
        // ((Rework F3-2: settings the player sets himself stay his) Stance, priorities and Call me for, `key`: his now, kept whatever
        // its region or fleet passes down (CommandTree.PlayerSteers).)
        private void Steer(Action<Steering> change, string key = null)
        {
            if (!(Node is CommandNode node))
                return;
            Guard(() =>
            {
                change(node.Steering);
                if (key != null)
                    CommandTree.PlayerSteers(node, key);
            });
            Rebuild();
        }

        // A priority moved up (-1) or down (+1): the ranking as shown (its kind's defaults until changed) becomes the player's own.
        private void MovePriority(int at, int by)
        {
            if (!(Node is CommandNode node) || !(Mover is TaskForce group))
                return;
            List<CommandPriority> ranked = Core.AI.Commander.Ranked(_sim.State, _sim.Catalog, node, group).ToList();
            int to = at + by;
            if (at < 0 || at >= ranked.Count || to < 0 || to >= ranked.Count)
                return;
            (ranked[at], ranked[to]) = (ranked[to], ranked[at]);
            Steer(s => s.Priorities = ranked, CommandRules.PrioritiesKey);
        }

        // "Don't go past": an area drawn on the map, corner by corner (MissionPick.BeginLimit; OnLimitDrawn when closed).
        private void DrawLimit()
        {
            if (Mover is TaskForce group && Node != null)
            {
                string refused = MissionPick.BeginLimit(_sim, group);
                if (refused != null)
                    Game.Session.GameAlerts.Raise(refused);
            }
        }

        private void OnLimitDrawn(Mover mover, List<GeoPoint> corners)
        {
            if (!(mover is TaskForce group) || _sim.State.Command?.NodeOf(group.Id) is not CommandNode node)
                return;
            string refused = DrawnAreas.Refused(corners);
            if (refused != null)
            {
                Game.Session.GameAlerts.Raise(refused);
                return;
            }
            node.Steering.Limit = DrawnAreas.Continuous(corners);
            Rebuild();
        }

        private void Release()
        {
            if (Node is CommandNode node)
                Guard(() =>
                {
                    _sim.State.Command.ReturnToAutomatic(node);
                    _sim.State.Command.Sync(_sim.State);
                });
            Rebuild();
        }

        // The block as the node is now (Refresh).
        private void FillCommander()
        {
            CommandNode node = Node;
            CommandTree tree = _sim.State.Command;
            bool shown = node != null && !tree.HumanOnly;
            if (Set(ref _commanderVisibility, shown ? Visibility.Visible : Visibility.Collapsed, nameof(CommanderVisibility)))
                OnChanged(nameof(SteeringVisibility));
            AutomationVisibility = shown ? Visibility.Visible : Visibility.Collapsed;
            // ((Rework F6) The content's height limit, as the screen is now.)
            ContentMaxHeight = UI.Kit.WindowService.ContentMaxHeight();
            Card.Refresh();
            if (!shown)
                return;
            var group = (TaskForce)Mover;
            bool automatic = tree.Automatic(node);
            Set(ref _directControl, !automatic, nameof(DirectControl));
            // ((Rework F4b) Named: "Commander: Capt. James Harlan"; a vacant post's, the post's own. (F6) Its light drawn beside it,
            // UI/Kit/Lights, not a "●" glyph.)
            string who = Commanders.Who(_sim.State, node);
            CommanderTitle = $"Commander of {node.Commander}";
            AutomationText = automatic ? $"Commander: {who}" : "Direct control";
            (AutomationFill, AutomationStroke) = Lights.Of(automatic);
            DirectTip = automatic
                ? "Its commander runs it, inside its mission (or on a free hand round where it was released): chases what its stance and priorities say, goes to port when it needs to. Tick to command it yourself."
                : "You command it. Untick to release it to its commander. A direct order (a mission, a course on the map) always gives you direct control.";
            // (What it is doing as its commander says it, a "needs orders" with its reason: "Needs orders: waiting for orders
            // (the base it guarded is lost)".)
            string doing = node.Doing ?? (node.FreeHand ? "on a free hand" : "on its mission");
            CommanderDoing = !automatic ? null : node.NeedsOrders ? $"Needs orders: {doing}." : $"{char.ToUpperInvariant(doing[0])}{doing.Substring(1)}.";
            DoingVisibility = CommanderDoing != null ? Visibility.Visible : Visibility.Collapsed;
            ReleaseVisibility = node.Detached && !automatic ? Visibility.Visible : Visibility.Collapsed;
            SteeringNoteVisibility = automatic ? Visibility.Collapsed : Visibility.Visible;
            SteeringOpacity = automatic ? 1 : 0.55;
            FoldSteering(automatic);
            Steering steering = node.Steering;
            for (int i = 0; i < Stances.Count; i++)
                Stances[i].Checked = steering.Stance == new[] { Stance.Attack, Stance.Hold, Stance.Defend }[i];
            for (int i = 0; i < CallMes.Count; i++)
                CallMes[i].Checked = steering.CallMe == new[] { CallMe.Important, CallMe.Every, CallMe.None }[i];
            List<CommandPriority> ranked = Core.AI.Commander.Ranked(_sim.State, _sim.Catalog, node, group);
            for (int i = 0; i < Priorities.Count && i < ranked.Count; i++)
            {
                Priorities[i].Title = $"{i + 1}. {CommandRules.Describe(ranked[i])}";
                Priorities[i].UpEnabled = i > 0;
                Priorities[i].DownEnabled = i < ranked.Count - 1;
            }
            CarrierVisibility = Core.AI.Commander.HasCarrier(_sim.Catalog, group) ? Visibility.Visible : Visibility.Collapsed;
            Set(ref _keepCarrierBack, steering.KeepCarrierBack, nameof(KeepCarrierBack));
            EscortsText = $"Keep {steering.CarrierEscorts} escort{(steering.CarrierEscorts == 1 ? "" : "s")} on the carrier";
            LimitText = steering.Limit == null ? "Don't go past: no limit" : $"Don't go past: a drawn area ({steering.Limit.Count} corners)";
            ClearLimitEnabled = steering.Limit != null;
        }

        // The unit whose missions are shown (null: nothing selected).
        internal Mover Mover { get; private set; }

        // (Rework F0) The kind shown, the chip chosen in it (its key) and the choice picked from its list (its key): the panel's own, until
        // ordered, cancelled or another unit shown. The entries listed last (Refresh).
        private MissionClass? _kind;
        private string _chipKey, _choiceKey;
        // ((Rework G7) The ordered target is picked at once; once dropped (Cancel) or ordered, left alone until another mission or unit is shown.)
        private bool _choiceDropped;
        private Core.Multiplayer.MissionIntent _choiceIntent;
        private static readonly Brush VerdictGood = new SolidColorBrush(Color.FromArgb(255, 0x8F, 0xD1, 0x8F)), VerdictShort = new SolidColorBrush(Color.FromArgb(255, 0xD8, 0xA0, 0x3A));
        private string _verdict = "", _verdictLine = "";
        private Brush _verdictBrush = VerdictGood;
        private Visibility _verdictVisibility = Visibility.Collapsed;
        // The PREVIEW's "Your order": would this load or salvo finish the order, and the line under it.
        public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }
        public string VerdictLine { get => _verdictLine; private set => Set(ref _verdictLine, value); }
        public Brush VerdictBrush { get => _verdictBrush; private set => Set(ref _verdictBrush, value); }
        public Visibility VerdictVisibility { get => _verdictVisibility; private set => Set(ref _verdictVisibility, value); }
        private List<OrderEntry> _entries = new List<OrderEntry>();
        private List<(string Name, GeoPoint At)> _places;

        public ObservableCollection<MissionKindRow> Kinds { get; } = new ObservableCollection<MissionKindRow>();
        public ObservableCollection<MissionRow> Chips { get; } = new ObservableCollection<MissionRow>();
        public ObservableCollection<MissionRow> Choices { get; } = new ObservableCollection<MissionRow>();
        public ObservableCollection<MissionRow> Settings { get; } = new ObservableCollection<MissionRow>();
        public ObservableCollection<MissionRow> Rules { get; } = new ObservableCollection<MissionRow>();
        public ObservableCollection<PreviewLine> PreviewLines { get; } = new ObservableCollection<PreviewLine>();

        public ICommand OrderCommand { get; }
        public ICommand CancelCommand { get; }
        // ((Rework G10) A flight on front support: Recall in the Cancel / Order place; the block reads UNDER WAY.)
        private Visibility _recallVisibility = Visibility.Collapsed;
        private string _previewTitle = "PREVIEW";
        public ICommand RecallCommand { get; }
        public Visibility RecallVisibility { get => _recallVisibility; private set => Set(ref _recallVisibility, value); }
        public string PreviewTitle { get => _previewTitle; private set => Set(ref _previewTitle, value); }

        private ImageSource _icon;
        private string _unitName, _unitCount, _now, _hint, _refusal, _description, _step, _orderText, _orderTip, _cancelTip;
        private Visibility _headerVisibility = Visibility.Collapsed, _hintVisibility = Visibility.Collapsed, _bodyVisibility = Visibility.Collapsed,
            _refusalVisibility = Visibility.Collapsed, _descriptionVisibility = Visibility.Collapsed, _inlineVisibility = Visibility.Collapsed,
            _listVisibility = Visibility.Collapsed, _stepVisibility = Visibility.Collapsed, _previewVisibility = Visibility.Collapsed,
            _orderVisibility = Visibility.Collapsed, _rulesVisibility = Visibility.Collapsed, _iconVisibility = Visibility.Collapsed;
        private bool _orderEnabled, _cancelEnabled;

        // --- The header ---
        public ImageSource Icon { get => _icon; private set => Set(ref _icon, value); }
        public Visibility IconVisibility { get => _iconVisibility; private set => Set(ref _iconVisibility, value); }
        public string UnitName { get => _unitName; private set => Set(ref _unitName, value); }
        // "  ·  6 ships", "  ·  4 × F-14A".
        public string UnitCount { get => _unitCount; private set => Set(ref _unitCount, value); }
        // "Now: Patrol · fuel 72 % · weapons 85 %".
        public string NowText { get => _now; private set => Set(ref _now, value); }
        public Visibility HeaderVisibility { get => _headerVisibility; private set => Set(ref _headerVisibility, value); }
        // ((Rework F1) The header's "● Direct control" or "● Commander: <title>", for our task forces: FillCommander.)
        public Visibility AutomationVisibility { get => _automationVisibility; private set => Set(ref _automationVisibility, value); }
        // Why there is nothing to order (nothing selected, an enemy, a convoy, in port, going home...).
        public string Hint { get => _hint; private set => Set(ref _hint, value); }
        public Visibility HintVisibility { get => _hintVisibility; private set => Set(ref _hintVisibility, value); }
        public Visibility BodyVisibility { get => _bodyVisibility; private set => Set(ref _bodyVisibility, value); }

        // --- The right column ---
        // The greyed chips' reasons, one a line ("Escort a convoy: None of our convoys is at sea.").
        public string Refusal { get => _refusal; private set => Set(ref _refusal, value); }
        public Visibility RefusalVisibility { get => _refusalVisibility; private set => Set(ref _refusalVisibility, value); }
        public string Description { get => _description; private set => Set(ref _description, value); }
        public Visibility DescriptionVisibility { get => _descriptionVisibility; private set => Set(ref _descriptionVisibility, value); }
        // The chosen chip's choices in a row (the sizes) or one under another (convoys, groups, bases, tankers).
        public Visibility InlineVisibility { get => _inlineVisibility; private set => Set(ref _inlineVisibility, value); }
        public Visibility ListVisibility { get => _listVisibility; private set => Set(ref _listVisibility, value); }
        // What to do next ("Pick a size, then click the map", the map's click while placing, "Placed: ... then Order").
        public string Step { get => _step; private set => Set(ref _step, value); }
        public Visibility StepVisibility { get => _stepVisibility; private set => Set(ref _stepVisibility, value); }
        public Visibility PreviewVisibility { get => _previewVisibility; private set => Set(ref _previewVisibility, value); }
        public string OrderText { get => _orderText; private set => Set(ref _orderText, value); }
        public string OrderTip { get => _orderTip; private set => Set(ref _orderTip, value); }
        public bool OrderEnabled { get => _orderEnabled; private set => Set(ref _orderEnabled, value); }
        public Visibility OrderVisibility { get => _orderVisibility; private set => Set(ref _orderVisibility, value); }
        public bool CancelEnabled { get => _cancelEnabled; private set => Set(ref _cancelEnabled, value); }
        public string CancelTip { get => _cancelTip; private set => Set(ref _cancelTip, value); }

        // --- Under the body ---
        public Visibility RulesVisibility { get => _rulesVisibility; private set => Set(ref _rulesVisibility, value); }
        // ((Rework O2) Its EMCON, a segmented control as the rules' (OrderEntry.Emcon): Default (the side's) / Off / Full, the
        // one in force lit; a group of submarines has none.)
        public ObservableCollection<MissionRow> EmconRows { get; } = new ObservableCollection<MissionRow>();
        public Visibility EmconVisibility { get => _emconVisibility; private set => Set(ref _emconVisibility, value); }
        private Visibility _emconVisibility = Visibility.Collapsed;
        // ((1.0.4 contact rings, S5) Its CONTACT RING, a segmented control as the rules' between them and
        // EMCON (OrderEntry.Ring): Far, Medium, Close with their distances for the waters it is in, the one in force lit; under it the amber line
        // when something shrinks it ("Now 75 nm: night, heavy rain") and a carrier's or a submarine's grey line (Map/ContactRingTexts). Shown
        // where the rules are, for a task force; a flight has none.
        public ObservableCollection<MissionRow> RingRows { get; } = new ObservableCollection<MissionRow>();
        public Visibility RingVisibility { get => _ringVisibility; private set => Set(ref _ringVisibility, value); }
        public string RingNow { get => _ringNow; private set => Set(ref _ringNow, value); }
        public Visibility RingNowVisibility { get => _ringNowVisibility; private set => Set(ref _ringNowVisibility, value); }
        public string RingRef { get => _ringRef; private set => Set(ref _ringRef, value); }
        public Visibility RingRefVisibility { get => _ringRefVisibility; private set => Set(ref _ringRefVisibility, value); }
        private Visibility _ringVisibility = Visibility.Collapsed, _ringNowVisibility = Visibility.Collapsed, _ringRefVisibility = Visibility.Collapsed;
        private string _ringNow, _ringRef;

        // The row from the orders list's "ring:" entries (none: hidden), and its two lines from the group's ring as those entries were made
        // from it (OrderEntry.RingState: Battles.RingOf once a rebuild).
        private void FillRing(List<OrderEntry> ring)
        {
            RowSync.Sync(RingRows, ring, r => r.Id, IdOf, MakeGiven, (row, entry) => row.Fill(entry, MakeGiven));
            var now = Mover is TaskForce && ring.Count > 0 ? ring[0].RingState : null;
            RingVisibility = now != null ? Visibility.Visible : Visibility.Collapsed;
            RingNow = now != null ? ContactRingTexts.NowLine(now) : null;
            RingNowVisibility = RingNow != null ? Visibility.Visible : Visibility.Collapsed;
            RingRef = now != null ? ContactRingTexts.RefLine(now) : null;
            RingRefVisibility = RingRef != null ? Visibility.Visible : Visibility.Collapsed;
            // ((1.0.4, the shorter panel) The one line under the row, there only when it has something to say.)
            RingLinesVisibility = RingNow != null || RingRef != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // ((1.0.4, the shorter panel) The line under the contact ring's row (the amber and the grey text side by side); the row's label's tip.
        public Visibility RingLinesVisibility { get => _ringLinesVisibility; private set => Set(ref _ringLinesVisibility, value); }
        private Visibility _ringLinesVisibility = Visibility.Collapsed;
        public string RingTip => ContactRingTexts.Tip;

        // ((1.0.4: the mission panel was too tall) The steering folded under direct
        // control: its heading and note on one line, Show opening it for this panel (kept while the panel lives, whatever is selected), Hide
        // folding it again. While its commander runs the group it is open and has no button, as before.
        private bool _steeringOpened;
        private Visibility _steeringBodyVisibility = Visibility.Visible, _steeringFoldVisibility = Visibility.Collapsed;
        private string _steeringFoldText = "Show";
        public Visibility SteeringBodyVisibility { get => _steeringBodyVisibility; private set => Set(ref _steeringBodyVisibility, value); }
        public Visibility SteeringFoldVisibility { get => _steeringFoldVisibility; private set => Set(ref _steeringFoldVisibility, value); }
        public string SteeringFoldText { get => _steeringFoldText; private set => Set(ref _steeringFoldText, value); }
        public ICommand ToggleSteeringCommand { get; }

        private void FoldSteering(bool automatic)
        {
            SteeringFoldVisibility = automatic ? Visibility.Collapsed : Visibility.Visible;
            SteeringBodyVisibility = automatic || _steeringOpened ? Visibility.Visible : Visibility.Collapsed;
            SteeringFoldText = _steeringOpened ? "Hide" : "Show";
        }
        // ((Rework F1) The commander block, for our task forces, in port too: FillCommander. F4 adds the badge and traits.)
        public Visibility CommanderVisibility { get => _commanderVisibility; private set => Set(ref _commanderVisibility, value); }
        // ((Rework F4b) The commander's card: badge or portrait, rank, name, traits, grade, experience, Relieve, a vacant post's candidates.)
        public UI.Command.CommanderCardViewModel Card { get; }
        // ((Rework F6c) The header (CommanderHeader.xaml) is bound to CommanderVisibility; the steering block at the bottom to this,
        // shown alike.)
        public Visibility SteeringVisibility => CommanderVisibility;

        // ((Rework F6: the bottom of the panel must not be cut off below the screen) How tall the content may be before
        // it scrolls: the screen less the top bar and the window's frame (WindowService.ContentMaxHeight), read at each refresh (a change of
        // resolution or UI scale).)
        private double _contentMaxHeight = 900;
        public double ContentMaxHeight { get => _contentMaxHeight; private set => Set(ref _contentMaxHeight, value); }

        // ((Rework F6: the choice lists scroll inside their own fixed-height area) The units, bases or sectors
        // to pick: about seven rows before they scroll.)
        public const double ChoiceRowsShown = 7, ChoiceRowHeight = 27;
        public double ChoicesMaxHeight => ChoiceRowsShown * ChoiceRowHeight;

        // The window's title: "MISSION — CTG 70.1" for one of ours still at sea or in the air, else "MISSION" (never an enemy's name: fog).
        internal string Title => Ours(Mover) ? $"MISSION — {Mover.Name}" : "MISSION";

        // ((Rework M1a: outside the command the player may open other units' panels read-only) In Career, one of the player's command
        // (Sim/Career.Commands): one outside it shows no missions nor commander settings, only the line why (HintFor).)
        // ((Tutorial lessons, the lock in the UI) And one the lessons opened (Career.MayOrder); one not yet shows their line (HintFor: Career.OutsideText).)
        // ((1.0.4) Or the stand-in of a flight of ours still on the ground: Missions.Ground.)
        private bool Ours(Mover mover) =>
            mover != null && Career.MayOrder(_sim.State, mover) && (mover is TaskForce t ? _sim.State.TaskForces.Contains(t) : mover is Flight f && _sim.State.LiveFlight(f));

        // ((1.0.4) A flight given its order on the ground gone from the ground (it took off, or was stood down): the flight it became, found by
        // its first aircraft; null when there is none (the panel then asks for a unit).)
        private Flight TookOff(Flight standIn) =>
            standIn.Airframes.Count == 0 ? null : _sim.State.Flights.FirstOrDefault(f => f.Airframes.Contains(standIn.Airframes[0]));

        // ((1.0.4) Where a flight on the ground is: its carrier's name, else its field's.)
        private string GroundAt(Flight standIn) =>
            standIn.CarrierHullId != 0 ? _sim.Deck.HullOf(standIn.CarrierHullId, out _)?.Name ?? "her deck"
                : _sim.State.Base(_sim.State.Squadron(standIn.SquadronId)?.BaseId)?.name ?? "its field";

        // Another unit (or none) to show: its own rows (a kept row's command would act on the one before), its own kind and choice, and the
        // last one's draft and aim gone from the map.
        internal void Show(Mover mover)
        {
            if (!ReferenceEquals(mover, Mover))
            {
                Mover = mover;
                Chips.Clear();
                Choices.Clear();
                Settings.Clear();
                Rules.Clear();
                RingRows.Clear();
                EmconRows.Clear();
                _kind = null;
                _chipKey = _choiceKey = null;
                _choiceDropped = false;
                Forget();
                string ini = mover is TaskForce t ? t.Ships.FirstOrDefault()?.UnitIni : (mover as Flight)?.UnitIni;
                Icon = (ImageSource)UnitImages.Profile(ini) ?? (mover != null ? UnitImages.Flag(mover.Nation) : null);
                IconVisibility = Icon != null ? Visibility.Visible : Visibility.Collapsed;
            }
            Rebuild();
        }

        // (Rework F0) The panel closed, or another unit shown: no draft nor aim left behind on the map (CampaignUI). Nor
        // an area pick still running: its click would make a draft no panel shows, dropped at the next tick, the placement lost unsaid.
        internal static void Forget()
        {
            if (MissionPick.Active)
                MissionPick.Cancel();
            MissionPick.DropDraft();
            MissionPick.AimMover = null;
            MissionPick.Aim = null;
        }

        // A row's key: its entry's, with its shape (a row never changes kind in place).
        internal static string IdOf(OrderEntry entry) =>
            $"{(entry.IsGroup ? (entry.Inline ? "inline" : "list") : entry.Kind.ToString())}|{entry.Key ?? entry.Header}";

        private MissionRow Row(OrderEntry entry, Action<MissionRow> click, Func<OrderEntry, MissionRow> children)
        {
            var row = new MissionRow(IdOf(entry), entry);
            // (The command acts on the row's entry as listed last: the order it offers now.)
            row.Command = Command("Mission panel order", () => click(row));
            row.Fill(entry, children);
            return row;
        }

        // A setting's choice, a rule: given at once, as before. A chip and a choice: picked (PickChip, PickChoice).
        private MissionRow MakeGiven(OrderEntry entry) => Row(entry, Give, MakeGiven);
        private MissionRow MakeChip(OrderEntry entry) => Row(entry, PickChip, MakeGiven);
        private MissionRow MakeChoice(OrderEntry entry) => Row(entry, PickChoice, MakeGiven);

        private void Give(MissionRow row)
        {
            if (row.Entry.InstantReview != null &&
                !row.Entry.InstantReview.Current(_sim, row.Entry.By, Game.Session.SharedCampaign.HostLink))
            {
                Game.Session.GameAlerts.Raise(Core.Multiplayer.MissionIntent.Changed);
                Rebuild();
                return;
            }
            OrdersMenu.Give(_sim, row.Entry);
            // (The order under way lit at once, not at the next refresh.)
            Rebuild();
        }

        private void PickKind(MissionKindRow row)
        {
            if (_kind == row.Class)
                return;
            _kind = row.Class;
            _chipKey = _choiceKey = null;
            _choiceDropped = false;
            Drop();
            Rebuild();
        }

        // A chip: an Instant one acts (Split, Air ops, End mission, Stop relief, RTB); any other is chosen, its choices and preview shown.
        private void PickChip(MissionRow row)
        {
            OrderEntry entry = row.Entry;
            if (entry.Instant)
            {
                Give(row);
                return;
            }
            if (!entry.Enabled || entry.Key == _chipKey)
                return;
            _chipKey = entry.Key;
            _choiceKey = null;
            _choiceDropped = false;
            Drop();
            Rebuild();
        }

        // A choice: a size or Draw area… places the area on the map (MissionPick: a draft once placed); a convoy, group, base or tanker
        // is picked, the Order button then gives it.
        private void PickChoice(MissionRow row)
        {
            OrderEntry entry = row.Entry;
            if (entry.Pick)
            {
                Give(row);
                return;
            }
            if (!entry.Enabled)
                return;
            _choiceKey = entry.Key;
            _choiceIntent = OrdersMenu.Review(_sim, entry);
            Rebuild();
        }

        // (The right-click menu: OrdersMenu.OwnEntries) A size or Draw area… picked there: this unit's panel on that order, so the area placed is its draft.
        internal void ShowOrder(Mover mover, MissionClass kind, string chipKey)
        {
            Show(mover);
            _kind = kind;
            _chipKey = chipKey;
            _choiceKey = null;
            _choiceDropped = false;
            Drop();
            Rebuild();
        }

        // The draft and the pick under way gone (another chip or kind chosen, Cancel).
        private void Drop()
        {
            if (MissionPick.Active && ReferenceEquals(MissionPick.Mover, Mover))
                MissionPick.Cancel();
            if (ReferenceEquals(MissionPick.DraftMover, Mover))
                MissionPick.DropDraft();
        }

        private void CancelChoice()
        {
            _choiceKey = null;
            _choiceDropped = true;
            Drop();
            Rebuild();
        }

        // The Order button: the area placed (MissionPick.Give), or the choice picked (OrdersMenu.Give); a refusal as the game's alert.
        private void Order()
        {
            OrderEntry chip = _entries.FirstOrDefault(e => e.Key == _chipKey && e.Class == _kind && !e.Rule && e.Under == null && !e.Instant && e.Enabled);
            if (chip == null)
                return;
            if (chip.AreaKind != null)
            {
                string refused = DraftFor(chip) != null ? MissionPick.Give(_sim) : "Place the area on the map first: pick a size and click the map, or Draw area…";
                if (refused != null)
                    Game.Session.GameAlerts.Raise(refused);
            }
            else if (ChoicesFor(chip).FirstOrDefault(c => c.Key == _choiceKey && c.Enabled && !c.Pick) is OrderEntry choice)
            {
                if (_choiceIntent != null && !_choiceIntent.Current(_sim, choice.By, Game.Session.SharedCampaign.HostLink))
                {
                    Game.Session.GameAlerts.Raise(Core.Multiplayer.MissionIntent.Changed);
                    return;
                }
                OrdersMenu.Give(_sim, choice);
            }
            _choiceKey = null;
            _choiceDropped = true;
            Rebuild();
        }

        // The area placed for this chip, not yet ordered (null: none).
        private GroupMission DraftFor(OrderEntry chip) =>
            chip?.AreaKind != null && Mover != null && ReferenceEquals(MissionPick.DraftMover, Mover) && MissionPick.Draft?.Kind == chip.AreaKind ? MissionPick.Draft : null;

        private static bool UnderWay(OrderEntry e) => e.Checked == true || e.Children.Any(c => c.Checked == true);

        // A supply harbour has just one proposed site. Show it for review
        // before the Order button spends the points.
        private static List<OrderEntry> ChoicesFor(OrderEntry chip) =>
            chip?.Key == "harbour" && chip.HarbourTerms != null ? new List<OrderEntry> { chip } :
            chip?.Children ?? new List<OrderEntry>();

        // ((Audit M24) The window service's tick, 4 times a second: the orders list (OrdersMenu.Entries: 70-90 entries, ports sorted, lanes
        // measured) made again only when what it hangs on moved (EntriesKey: the unit, its mission, rules, EMCON, port, route and size, a merge
        // waiting, the area placed on the map) or EntriesMs of real time went by (distances, and what the clock changed); in between only the
        // header and the commander's block. A click in the panel rebuilds at once (Rebuild).)
        private const int EntriesMs = 2000;
        private readonly ViewSignature _entriesKey = new ViewSignature();
        private int _entriesAt;

        private bool RebindGuest()
        {
            if (!_sim.GuestView || Mover is not Flight { OnGround: PendingFlight old } standIn ||
                _sim.State.PendingFlights.Contains(old)) return false;
            var pending = _sim.State.PendingFlights.FirstOrDefault(p => p.Id == old.Id);
            if (old.SharedGeneration > 0 && pending?.SharedGeneration == old.SharedGeneration &&
                Core.Multiplayer.FlightOrders.SameRoster(old, pending) &&
                _sim.Missions.StandIn(pending) is Flight current)
            {
                MissionPick.Rebind(standIn, current);
                Mover = current;
                return false;
            }
            var successor = pending == null ? Core.Multiplayer.FlightOrders.Successor(_sim.State, old) : null;
            if (successor == null) Game.Session.GameAlerts.Raise("Flight changed or cancelled. Select the flight again.");
            Show(successor);
            return true;
        }

        public override void Refresh()
        {
            if (RebindGuest()) return;
            // ((1.0.4) A flight on the ground no longer there: the flight it became shown instead, else none.)
            if (Mover is Flight { OnGround: PendingFlight ground } standIn && !_sim.State.PendingFlights.Contains(ground))
            {
                Show(TookOff(standIn));
                return;
            }
            // While an area is being placed for this unit, every tick as before: the preview follows the mouse and the corners clicked (FillPreview).
            bool placing = MissionPick.Active && Mover != null && ReferenceEquals(MissionPick.Mover, Mover);
            if (!placing && !EntriesKey() && unchecked(System.Environment.TickCount - _entriesAt) < EntriesMs)
            {
                FillHeader();
                FillCommander();
                return;
            }
            Rebuild();
        }

        // Whether what the orders list hangs on moved since it was made (and the new inputs kept): integers only, nothing made on a tick.
        // (Objects by identity: a hash that happens to repeat only waits for EntriesMs.)
        private bool EntriesKey()
        {
            Mover mover = Mover;
            var taskForce = mover as TaskForce;
            int size = taskForce != null ? taskForce.Ships.Count : (mover as Flight)?.Airframes.Count ?? 0;
            return _entriesKey.Begin().Add(mover?.Id ?? 0).Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(mover?.Mission))
                .Add(taskForce != null ? (int)taskForce.Rules : -1).Add(taskForce != null ? (int)taskForce.Emcon : -1).Add((int)_sim.State.EmconDefault).Add(taskForce?.PortId?.GetHashCode() ?? 0)
                .Add(mover?.Route.Count ?? -1).Add(size).Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_sim.State.PendingMerge))
                .Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(MissionPick.Draft)).Add(MissionPick.Active).Add(MissionPick.Waiting)
                // ((Tutorial lessons) The lesson's number: the entries a lesson opens lit at once, not after EntriesMs.)
                .Add(LessonMarks.Signature(_sim.State)).Changed();
        }

        private void Rebuild()
        {
            if (RebindGuest()) return;
            // ((1.0.4) A flight on the ground: its stand-in made again from it (its aircraft, its order, a carrier's place now), at most every
            // EntriesMs; gone from the ground, the flight it became.)
            if (Mover is Flight { OnGround: PendingFlight ground } standIn && _sim.Missions.StandIn(ground) == null)
            {
                Show(TookOff(standIn));
                return;
            }
            EntriesKey();
            _entriesAt = System.Environment.TickCount;
            List<OrderEntry> entries = OrdersMenu.Entries(_sim, Mover);
            // The network can replace an order between two panel ticks. An
            // instant click must still refer to the mission shown in this row.
            foreach (var entry in entries)
                if (entry.Instant) entry.InstantReview = OrdersMenu.Review(_sim, entry);
            _entries = entries;
            string hint = entries.Count > 0 ? null : HintFor(Mover);
            Hint = hint;
            HintVisibility = hint != null ? Visibility.Visible : Visibility.Collapsed;
            BodyVisibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillHeader();
            FillCommander();

            List<OrderEntry> missions = entries.Where(e => e.Kind == OrderEntryKind.Item && !e.Rule && e.Under == null).ToList();
            string unit = Mover?.Name ?? "It";
            foreach (MissionKindRow kind in Kinds)
                kind.Fill(missions.Any(e => e.Class == kind.Class), missions.Any(e => e.Class == kind.Class && UnderWay(e)), unit);
            // The kind shown: the one picked; else that of the mission under way; else Patrol and search; else the first with any.
            if (_kind == null || !Kinds.First(k => k.Class == _kind).Enabled)
            {
                _kind = missions.FirstOrDefault(e => !e.Instant && UnderWay(e))?.Class
                        ?? (missions.Any(e => e.Class == MissionClass.PatrolSearch) ? MissionClass.PatrolSearch : missions.FirstOrDefault()?.Class);
                _chipKey = _choiceKey = null;
            }
            foreach (MissionKindRow kind in Kinds)
                kind.Selected = kind.Class == _kind;

            List<OrderEntry> chips = missions.Where(e => e.Class == _kind).ToList();
            RowSync.Sync(Chips, chips, r => r.Id, IdOf, MakeChip, (row, entry) => row.Fill(entry, MakeGiven));
            // The chip chosen: the one picked; else the one under way; else the first that can be given.
            OrderEntry chosen = chips.FirstOrDefault(e => e.Key == _chipKey && !e.Instant && e.Enabled);
            if (chosen == null)
            {
                chosen = chips.FirstOrDefault(e => !e.Instant && e.Enabled && UnderWay(e)) ?? chips.FirstOrDefault(e => !e.Instant && e.Enabled);
                _chipKey = chosen?.Key;
                _choiceKey = null;
            }
            foreach (MissionRow chip in Chips)
                chip.Selected = chosen != null && chip.Entry.Key == chosen.Key;
            List<string> refused = chips.Where(e => !e.Enabled && e.Tip != null).Select(e => $"{e.Name}: {e.Tip}").ToList();
            // ((Rework G10) One reason for the two chips greyed.)
            if (OnFront != null)
                refused = new List<string> { FrontSupports.Busy };
            Refusal = string.Join("\n", refused);
            RefusalVisibility = refused.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Description = chosen?.Description;
            DescriptionVisibility = chosen?.Description != null ? Visibility.Visible : Visibility.Collapsed;

            // Its choices, the one picked outlined (a size or Draw area… by the area placed).
            List<OrderEntry> choices = ChoicesFor(chosen);
            RowSync.Sync(Choices, choices, r => r.Id, IdOf, MakeChoice, (row, entry) => row.Fill(entry, MakeGiven));
            if (!choices.Any(c => c.Key == _choiceKey && c.Enabled && !c.Pick))
                _choiceKey = null;
            // ((Rework G7) The target of his order, first in the list, picked already: the PREVIEW says at once whether this load would finish it.)
            if (_choiceKey == null && !_choiceDropped && chosen?.Class == MissionClass.Strike && choices.FirstOrDefault(c => c.StrikeOrder != null && c.Enabled && !c.Pick) is OrderEntry target)
            {
                _choiceKey = target.Key;
                _choiceIntent = OrdersMenu.Review(_sim, target);
            }
            GroupMission draft = DraftFor(chosen);
            // (The chip shown changed by itself (it greyed, the kind fell back): its area placed is no longer this one's,
            // so not left dashed on the map with Order greyed.)
            if (draft == null && Mover != null && ReferenceEquals(MissionPick.DraftMover, Mover))
                MissionPick.DropDraft();
            foreach (MissionRow row in Choices)
                row.Selected = row.Entry.Pick ? draft != null && DraftMatches(row.Entry, draft) : row.Entry.Key == _choiceKey;
            InlineVisibility = choices.Count > 0 && chosen.Inline ? Visibility.Visible : Visibility.Collapsed;
            ListVisibility = choices.Count > 0 && !chosen.Inline ? Visibility.Visible : Visibility.Collapsed;

            // Its settings (Keep relieved with a flight's patrol, cover and search; the salvo with Strike base).
            List<OrderEntry> settings = chosen == null ? new List<OrderEntry>() : entries.Where(e => e.Under != null && e.Under.Contains(chosen.Key)).ToList();
            RowSync.Sync(Settings, settings, r => r.Id, IdOf, MakeGiven, (row, entry) => row.Fill(entry, MakeGiven));

            List<OrderEntry> rules = entries.Where(e => e.Rule && !e.Emcon && !e.Ring).ToList();
            RowSync.Sync(Rules, rules, r => r.Id, IdOf, MakeGiven, (row, entry) => row.Fill(entry, MakeGiven));
            RulesVisibility = rules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillRing(entries.Where(e => e.Ring).ToList());
            List<OrderEntry> emcon = entries.Where(e => e.Emcon).ToList();
            RowSync.Sync(EmconRows, emcon, r => r.Id, IdOf, MakeGiven, (row, entry) => row.Fill(entry, MakeGiven));
            EmconVisibility = emcon.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            OrderEntry choice = choices.FirstOrDefault(c => c.Key == _choiceKey);
            FillStep(chosen, choice, draft);
            FillPreview(chosen, choice, draft);
            FillOrder(chosen, choice, draft);
            // The dashed line on the map to where the choice picked would send it (WaypointLayer.ShowDraft).
            MissionPick.AimMover = choice?.Target != null ? Mover : null;
            MissionPick.Aim = choice?.Target;
        }

        // Whether a size or Draw area… is the area placed ("patrol:40", "patrol:draw", "cap:point").
        private static bool DraftMatches(OrderEntry pick, GroupMission draft)
        {
            string tail = pick.Key?.Substring(pick.Key.IndexOf(':') + 1) ?? "";
            if (tail == "draw")
                return DrawnAreas.Is(draft);
            if (tail == "point")
                return !DrawnAreas.Is(draft);
            return !DrawnAreas.Is(draft) && double.TryParse(tail, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double size)
                   && Math.Abs(size - draft.AreaNm) < 0.01;
        }

        private void FillHeader()
        {
            bool ours = Ours(Mover);
            HeaderVisibility = ours ? Visibility.Visible : Visibility.Collapsed;
            if (!ours)
                return;
            UnitName = Mover.Name;
            double fuel;
            double? weapons;
            if (Mover is TaskForce taskForce)
            {
                UnitCount = $"  ·  {taskForce.Ships.Count} ship{(taskForce.Ships.Count == 1 ? "" : "s")}";
                fuel = MissionPreview.FuelShare(taskForce);
                weapons = MissionPreview.WeaponsShare(_sim.Catalog, taskForce);
            }
            else
            {
                var flight = (Flight)Mover;
                UnitCount = $"  ·  {flight.Airframes.Count} × {_sim.Catalog.DisplayName(flight.UnitIni)}";
                fuel = MissionPreview.FuelShare(flight);
                weapons = MissionPreview.WeaponsShare(_sim.Catalog, flight);
            }
            // ((1.0.4) A flight on the ground: "Now: Arming at JASDF Tsuiki · ready in 31 min", in place of fuel and weapons.)
            NowText = Mover is Flight { OnGround: PendingFlight ground } standIn ? AirOpsList.GroundNow(GroundAt(standIn), ground.ReadyAt, _sim.State.Now)
                : $"Now: {NowOf(Mover)} · fuel {fuel * 100:0} %" + (weapons is double w ? $" · weapons {w * 100:0} %" : "");
            // ((Rework M1a) In Career, the standing orders of the player's post from its sector's commander (Sim/Career.StandingText).)
            OrdersFrom = Career.StandingTextFor(_sim.State, Mover);
        }

        // ((Rework M1a) "Orders from RADM Kato (Sea of Japan): guard Sasebo. Carry them out as you see fit."; null: none (hidden).)
        private string _ordersFrom;
        public string OrdersFrom
        {
            get => _ordersFrom;
            private set
            {
                if (Set(ref _ordersFrom, value))
                    OnChanged(nameof(OrdersFromVisibility));
            }
        }
        public Visibility OrdersFromVisibility => string.IsNullOrEmpty(_ordersFrom) ? Visibility.Collapsed : Visibility.Visible;

        // The mission under way, short: "Patrol", "Escort Convoy 3", "Going home (bingo fuel)", "No mission".
        private string NowOf(Mover mover) =>
            mover is Flight front && _sim.Supports.Of(front) != null ? _sim.Supports.NowLine(front)
            : mover is Flight home && home.Returning ? $"Going home ({home.ReturnReason})"
            // ((1.0.3, C4) A supply harbour's too: "setting up a supply harbour near Incheon, done 21:40Z (5 h 20 min)".)
            : mover is TaskForce taskForce && taskForce.Mission?.Kind is MissionKind.Invade or MissionKind.LandBeach or MissionKind.SupplyHarbour ? _sim.Missions.Describe(taskForce)
            : mover?.Mission != null ? OrdersMenu.MissionName(_sim, mover) ?? "No mission"
            : "No mission";

        private void FillStep(OrderEntry chosen, OrderEntry choice, GroupMission draft)
        {
            string step = null;
            if (Mover != null && MissionPick.Active && ReferenceEquals(MissionPick.Mover, Mover))
                step = MissionPick.Hint;
            else if (Mover is Flight going && going.Returning)
                // (A flight going home at bingo, offered only Refuel from a tanker.) ((Rework G10) A sortie whose squadron is on the front has nothing to order but Recall: no line.)
                step = _sim.Supports.GoingHomeStep(going);
            else if (chosen?.AreaKind != null && chosen.Children.Count > 0)
                step = draft != null ? "Placed (dashed on the map): check the preview, then Order. A size or Draw area… again places it anew."
                    : chosen.AreaKind == MissionKind.Cap || chosen.AreaKind == MissionKind.TankerStation ? "Pick how to place it, then click the map."
                    : "Pick a size, then click the map; or Draw area… and click its corners.";
            else if (chosen != null && chosen.AreaKind == null && (chosen.Children.Count > 0 || chosen.HarbourTerms != null) && choice == null)
                step = "Pick one above, then Order.";
            Step = step;
            StepVisibility = step != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // The Order button's short name, sentence case: "Order patrol", not "Order Patrol an area".
        private static string ShortName(OrderEntry chip) => chip.Key switch
        {
            "patrol" => "patrol",
            "hunt" => "hunt",
            "cap" => "CAP",
            "search" => "search",
            "escort" => "escort",
            "cover" => "cover",
            "coverlane" => "lane cover",
            "seastrike" or "strike" => "strike",
            "follow" => "follow",
            "rendezvous" => "rendezvous",
            "merge" => "merge",
            "replenish" => "replenishment",
            "refuel" or "refuelfrom" => "refuelling",
            "station" => "tanker station",
            "returnport" => "return to port",
            "coverlanding" => "landing cover",
            "guard" => "base guard",
            _ => chip.Name.ToLowerInvariant(),
        };

        // The flight shown, while it is a sortie of a squadron on a front.
        private Flight OnFront => Mover is Flight flight && _sim.Supports.Of(flight) != null ? flight : null;

        // Takes the squadron off the front: no more launches, and this flight comes home (FrontSupports.Recall).
        private void Recall()
        {
            if (Mover is Flight flight && Core.Multiplayer.SharedMissions.RecallSupport(_sim, flight) is string refused)
                Game.Session.GameAlerts.Raise(refused);
            Rebuild();
        }

        private void FillOrder(OrderEntry chosen, OrderEntry choice, GroupMission draft)
        {
            RecallVisibility = OnFront != null ? Visibility.Visible : Visibility.Collapsed;
            OrderVisibility = chosen != null && OnFront == null ? Visibility.Visible : Visibility.Collapsed;
            bool picking = Mover != null && MissionPick.Active && ReferenceEquals(MissionPick.Mover, Mover);
            bool waiting = draft != null && MissionPick.Waiting;
            CancelEnabled = !waiting && (draft != null || choice != null || picking);
            CancelTip = waiting ? "The mission has already been sent. Wait for the host to confirm it." : CancelEnabled ? "Drop the choice (and the area placed): nothing is ordered." : "Nothing chosen to drop.";
            if (chosen == null)
                return;
            OrderText = $"Order {ShortName(chosen)}";
            if (chosen.AreaKind != null)
            {
                OrderEnabled = draft != null && !waiting;
                OrderTip = waiting ? "Waiting for the host to confirm this mission." : draft != null ? $"Give {Mover?.Name} this mission over the area placed (dashed on the map)." : "Place the area on the map first: pick a size and click the map, or Draw area…";
            }
            else
            {
                OrderEnabled = choice != null && choice.Enabled;
                OrderTip = choice != null ? choice.Tip : "Pick one from the list first.";
            }
        }

        // (Rework F0) The preview of the mission chosen and not yet ordered (Sim/MissionPreview): only what the player's side knows.
        private void FillPreview(OrderEntry chosen, OrderEntry choice, GroupMission draft)
        {
            var lines = new List<PreviewLine>();
            PreviewTitle = OnFront != null ? "UNDER WAY" : "PREVIEW";
            if (OnFront is Flight sortie)
                lines.AddRange(_sim.Supports.UnderWay(sortie).Select(l => new PreviewLine { Label = l.Label, Value = l.Value }));
            else if (Ours(Mover) && chosen != null)
            {
                // While an area is being placed for it, the one under the mouse.
                GroupMission area = draft ?? (chosen.AreaKind != null && MissionPick.Active && ReferenceEquals(MissionPick.Mover, Mover) ? MissionPick.Preview : null);
                if (area != null && (area.Area == null || area.Area.Count >= DrawnAreas.MinCorners))
                    AreaPreview(lines, area);
                else if (choice?.Target is GeoPoint target)
                    TargetPreview(lines, chosen, choice, target);
                // ((1.0.4) A flight on the ground: when it takes off, after Where.)
                if (Mover is Flight { OnGround: PendingFlight ground } && lines.Count > 0)
                    lines.Insert(1, new PreviewLine { Label = AirOpsList.TakesOffLabel, Value = AirOpsList.TakesOff(ground.ReadyAt, _sim.State.Now) });
            }
            if (lines.Count != PreviewLines.Count || lines.Where((l, i) => l.Label != PreviewLines[i].Label || l.Value != PreviewLines[i].Value).Any())
            {
                PreviewLines.Clear();
                foreach (PreviewLine line in lines)
                    PreviewLines.Add(line);
            }
            PreviewVisibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FillVerdict(choice);
        }

        // ((Rework G7) "Your order": what this flight's load or this salvo, the size chosen now, would do for the order on the target picked.)
        private void FillVerdict(OrderEntry choice)
        {
            // ((Rework G10) Whether today has counted.)
            if (OnFront is Flight sortie)
            {
                var (said, under, good) = _sim.Supports.Verdict(sortie);
                Verdict = said;
                VerdictLine = under;
                VerdictBrush = good ? VerdictGood : VerdictShort;
                VerdictVisibility = said != null ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            AdmiraltyOrder order = Ours(Mover) ? choice?.StrikeOrder : null;
            if (order == null || !(choice.Target is GeoPoint at))
            {
                VerdictVisibility = Visibility.Collapsed;
                return;
            }
            var group = Mover as TaskForce;
            double weight = group != null ? _sim.Strikes.SalvoWeight(group, at, choice.Salvo) : _sim.Strikes.LoadWeight((Flight)Mover);
            int fireFor = group != null ? _sim.Strikes.SalvoFor(group, at, DepotStrikes.MinWeight) : 0;
            var (verdict, line, enough) = _sim.Admiralty.StrikeVerdict(order, weight, group != null, (Mover as Flight)?.Airframes.Count ?? 0, fireFor);
            Verdict = verdict;
            VerdictLine = line;
            VerdictBrush = enough ? VerdictGood : VerdictShort;
            VerdictVisibility = Visibility.Visible;
        }

        // The places a preview names the nearest of: the campaign's bases (they never move).
        private List<(string Name, GeoPoint At)> Places =>
            _places ??= _sim.State.Definition.bases.Select(b => (b.name, _sim.State.Position(b))).ToList();

        private void AreaPreview(List<PreviewLine> lines, GroupMission area)
        {
            bool orbit = !DrawnAreas.Is(area) && (area.Kind == MissionKind.Cap || area.Kind == MissionKind.TankerStation);
            string shape = DrawnAreas.Is(area) ? $"Drawn area ({area.Area.Count} corners)"
                : orbit ? $"Orbit {Missions.CapOrbitNm:0} nm round a point" : $"Box {Missions.AreaOf(area) * 2:0} nm across";
            lines.Add(new PreviewLine { Label = "Where", Value = $"{shape}, centred {MissionPreview.WhereText(area.Point, Places)}" });
            AddWay(lines, area.Point, station: true);
            SideIntel intel = MissionPreview.ThreatPicture(_sim.State, _sim.Catalog, Mover.SideId);
            var threats = orbit ? MissionPreview.ThreatsNear(intel, area.Point, now: _sim.State.Now) : MissionPreview.ThreatsIn(intel, MissionPreview.AreaOf(area), _sim.State.Now);
            lines.Add(new PreviewLine { Label = "Known threats", Value = MissionPreview.DescribeThreats(threats) + (orbit ? $" within {MissionPreview.ThreatNm:0} nm" : DrawnAreas.Is(area) ? " in the area" : " in the box") });
            // (A hunt closes with what it sees within its reach, beyond the box too.)
            if (area.Kind == MissionKind.Hunt)
                lines.Add(new PreviewLine
                {
                    Label = "Within reach",
                    Value = MissionPreview.DescribeThreats(MissionPreview.ThreatsInReach(intel, area, _sim.State.Now))
                            + (DrawnAreas.Is(area) ? $" (its edge and {DrawnAreas.MarginNm(DrawnAreas.Continuous(area.Area)):0} nm beyond)" : $" ({Missions.ReachOf(area):0} nm of its centre)"),
                });
        }

        private void TargetPreview(List<PreviewLine> lines, OrderEntry chosen, OrderEntry choice, GeoPoint target)
        {
            bool strike = chosen.Class == MissionClass.Strike;
            string name = choice.Label.Split('·')[0].Trim();
            // (A base is its own place: "Vladivostok (port)", not "…, at Vladivostok".)
            lines.Add(new PreviewLine { Label = "Where", Value = choice.Site != null ? LandSites.PreviewWhere(choice.Site) : strike ? name : $"{name}, {MissionPreview.WhereText(target, Places)}" });
            if (chosen.Key == "refuelfrom")
                // (The tanker flies to this flight, not the other way round.)
                lines.Add(new PreviewLine { Label = "Tanker", Value = $"{GeoPoint.DistanceNm(Mover.Position, target):N0} nm off; it flies to {Mover.Name}" });
            // (A strike from the sea is fired from where the group is: no way there.)
            else if (!(strike && Mover is TaskForce))
                AddWay(lines, target, station: chosen.Class == MissionClass.EscortCover || chosen.Key == "follow");
            SideIntel intel = MissionPreview.ThreatPicture(_sim.State, _sim.Catalog, Mover.SideId);
            lines.Add(new PreviewLine { Label = "Known threats", Value = MissionPreview.DescribeThreats(MissionPreview.ThreatsNear(intel, target, now: _sim.State.Now)) + $" within {MissionPreview.ThreatNm:0} nm" });
            // A base's land defences as the side last saw them (the Intelligence panel's), or never seen.
            // ((Rework G7: its SAM cover may come from a far base) A land site is no base, its key names none; nothing stands to have been seen there, and its cover must not read as though those SAMs stood at it.)
            // ((Rework G10) What its card says: a SAM site's order is about SAMs that were seen.)
            if (choice.Site != null)
                lines.Add(new PreviewLine { Label = "Defences", Value = _sim.Admiralty.SiteDefences(choice.Site) });
            // ((Rework G10) A rail target: none stands there.)
            else if (chosen.Key == "strikerail" || chosen.Key == "seastrikerail")
                lines.Add(new PreviewLine { Label = "Defences", Value = "none: no SAM site covers a rail junction" });
            else if (strike)
            {
                string baseId = choice.Key.Substring(choice.Key.IndexOf(':') + 1);
                lines.Add(new PreviewLine
                {
                    Label = "Defences",
                    // ((Rework O4) A sighting only a satellite made: its radar sites if an ELINT heard them, else not seen.)
                    Value = !intel.Bases.TryGetValue(baseId, out BaseSighting seen) ? "never seen"
                        : seen.LandSeen ? $"{seen.DescribeLand()} (as last seen)" : seen.SitesAt != null ? $"{seen.DescribeSites()} (radar sites as heard)" : "never seen",
                });
            }
        }

        // The way there at its map speed, and (`station`) its time there by fuel.
        private void AddWay(List<PreviewLine> lines, GeoPoint to, bool station)
        {
            double nm = GeoPoint.DistanceNm(Mover.Position, to);
            double? hours = MissionPreview.TransitHours(_sim.Catalog, Mover, to);
            lines.Add(new PreviewLine { Label = "Transit", Value = hours is double h ? $"about {MissionPreview.Hours(h)} ({nm:N0} nm)" : $"{nm:N0} nm (it can't sail now)" });
            if (!station)
                return;
            string time;
            if (Mover is TaskForce taskForce)
            {
                double? left = MissionPreview.StationHours(_sim.Catalog, taskForce, nm);
                time = left == null ? "not limited by fuel (nuclear)"
                    : left <= 0 ? $"none: it would arrive below {Core.AI.AiTask.PortFuel:P0} fuel"
                    : $"about {MissionPreview.Hours(left.Value)} before {Core.AI.AiTask.PortFuel:P0} fuel";
            }
            else
            {
                var flight = (Flight)Mover;
                GeoPoint? home = _sim.Orders.HomeOf(flight)?.Point;
                double left = MissionPreview.StationHours(_sim.Catalog.Aircraft(flight.UnitIni), flight, nm, home is GeoPoint field ? GeoPoint.DistanceNm(to, field) : 0);
                time = left <= 0 ? "none: it can't get there and home on its fuel" : $"about {MissionPreview.Hours(left)} before bingo fuel";
            }
            lines.Add(new PreviewLine { Label = "On station", Value = time });
        }

        // Why `mover` has no missions to offer now.
        private string HintFor(Mover mover)
        {
            const string select = "Select one of your task forces at sea or one of your flights in the air: its missions and rules of engagement show here.";
            if (mover == null)
                return select;
            if (!_sim.State.IsPlayerSide(mover.SideId))
                return "An enemy contact. " + select;
            // ((Rework M1a) In Career, one of ours outside the player's command: whose it is.)
            if (Career.OutsideText(_sim.State, mover) is string outside)
                return outside;
            if (!OrdersMenu.OrdersAllowed())
                return "No orders while a battle is being deployed or a group is being split.";
            if (!Ours(mover))
                return GoneText(mover) + " " + select;
            if (mover is TaskForce taskForce)
                return taskForce.Convoy != null ? $"{taskForce.Name} is a convoy: it sails for its port and takes no mission (a warship group can escort it)."
                    : !taskForce.AtSea ? $"{taskForce.Name} is in port: sortie it from its base's screen first."
                    : $"{taskForce.Name} can't be given a mission now.";
            var flight = (Flight)mover;
            return flight.Airlift != null ? $"{flight.Name} is an airlift: it takes no mission."
                : flight.Returning ? $"{flight.Name} is going home ({flight.ReturnReason}): it takes no mission now."
                : $"{flight.Name} can't be given a mission now.";
        }

        // One of ours no longer on the map: a flight whose aircraft are back on their field (a squadron's again, not
        // airborne: AirOperations lands them so; one lost is taken off its squadron) "has landed"; anything else (a group sunk, merged or
        // in port, a carrier's flight, landed aboard or lost: the deck keeps no airframes to tell) a neutral line.
        private string GoneText(Mover mover)
        {
            if (mover is Flight flight)
            {
                bool landed = flight.CarrierHullId == 0 && flight.Airframes.Count > 0
                              && _sim.State.Squadrons.Any(s => s.Airframes.Any(a => flight.Airframes.Contains(a) && a.Status != AirframeStatus.Airborne));
                return landed ? $"{flight.Name} has landed." : $"{flight.Name} is no longer in the air.";
            }
            return $"{mover.Name} is no longer at sea.";
        }
    }
}
