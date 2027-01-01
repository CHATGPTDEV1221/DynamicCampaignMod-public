using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Base
{
    // (Rework F2b) A supply setting of the base's Command tab: its name, its value, whose it is ("its commander", "you · locked", "yours (direct
    // control)"), "Let the commander set it" while it is the player's. Kept while listed (RowSync, by Key), its figures and button in place.
    public sealed class BaseCommandLine : Observable
    {
        internal string Key;
        private string _name, _value, _owner, _commandText;
        private Brush _ownerBrush;
        private ICommand _command;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Value { get => _value; internal set => Set(ref _value, value); }
        public string Owner { get => _owner; internal set => Set(ref _owner, value); }
        public Brush OwnerBrush { get => _ownerBrush; internal set => Set(ref _ownerBrush, value); }
        public string CommandText { get => _commandText; internal set => Set(ref _commandText, value); }
        public ICommand Command
        {
            get => _command;
            internal set
            {
                if (Set(ref _command, value))
                    OnChanged(nameof(CommandVisibility));
            }
        }
        public Visibility CommandVisibility => Command != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q2.1, view b1's column) One of a vacant post's three candidates: who, grade and traits, where from in the tip; Pick.)
    public sealed class BaseCandidate
    {
        public string Title { get; internal set; }
        public string Detail { get; internal set; }
        public string Tip { get; internal set; }
        public ICommand Command { get; internal set; }
    }

    // ((1.0.3, A1) A row of the Command tab's Control block: one base (the port, or its
    // co-located airfield: CampaignDefinition.ColocatedAirfield), its glyph, name and line ("Naval base · ARG Alpha in port", "Air base · 4
    // aircraft, 3 squadrons"), its commander and what he is doing (in Career outside the player's command the line why, in amber, no switch),
    // and its own Control switch (Direct control / Delegated) on THAT base's command node: the airfield's is the one its squadrons fly for
    // (AI/BaseCommand.Sources), so the port's switch alone left Andersen's commander flying. "Taken by a direct order" under the switch.
    public sealed class BaseControlRow : Observable
    {
        internal string BaseId;
        // (An airfield's row: its line counts squadrons and aircraft, a port's its groups in port. Kept here: no look-up of the base a refresh.)
        internal bool Field;
        private string _commander = "", _doing = "", _line = "", _controlNote = "";
        private Brush _doingBrush;
        private Visibility _controlVisibility = Visibility.Collapsed;
        public Geometry Glyph { get; internal set; }
        public string Name { get; internal set; }
        public string Line { get => _line; internal set => Set(ref _line, value); }
        public string Commander { get => _commander; internal set => Set(ref _commander, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value); }
        public Brush DoingBrush { get => _doingBrush; internal set => Set(ref _doingBrush, value); }
        public List<SwitchChoice> Control { get; } = new List<SwitchChoice>();
        public Visibility ControlVisibility { get => _controlVisibility; internal set => Set(ref _controlVisibility, value); }
        public string ControlNote
        {
            get => _controlNote;
            internal set
            {
                if (Set(ref _controlNote, value ?? ""))
                    OnChanged(nameof(NoteVisibility));
            }
        }
        public Visibility NoteVisibility => _controlNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework Q2.1; F2b; F6c) The base's commander, in two parts of the BASE window:
    // - the column on the right of every tab: his portrait or no photo, "BASE COMMANDER", his name, since
    //   when, his rank insignia and rank, his traits; what he is doing now; Relieve (two clicks). A vacant post: its line, the countdown, its
    //   three candidates to pick from; a Veteran's trait to assign. In Career outside the player's command the column is read-only (the line
    //   why, no Relieve); the player's own post says so. ((1.0.3, A1) Its Control switch is gone: control is set on
    //   the Command tab only.)
    // - ((1.0.3, A1) the Command tab's Control block at its top: the base and its co-located partner (port first, then airfield), each a
    //   BaseControlRow with its own switch; one row for a base with none; the last switch's answer under it, a recall's line with it.)
    // - the Command tab (view b5): Replan; the stance as a segmented switch (Attack / Hold / Defend), the priorities in order with up and down
    //   (as the Admiralty's), Call me for, the reserve kept for the player (− n % +, its sentence in an (i)); dimmed but editable under direct
    //   control ("Used when you release it."); the supply settings as a table (setting, value, set by, Let the commander set it), their rule in
    //   an (i), Open in Logistics.
    // Cut (view b5's red box): "Commander of X", the long Control line, the Reserve's sentence and footnote, "First".
    // Refreshed with the window (4 times a second): each part made again only when an integer signature of all it shows changes (the vacancy's
    // countdown on a new minute); plain loops on an idle tick.
    public sealed class BaseCommandPanel : ViewModel
    {
        // ((Q2.1: shared brushes) A setting locked by the player in the Q rules' "strained or locked" amber (StripStyles' Brush.Strained),
        // the others in the panels' secondary grey: the Admiralty's copies of the shared ones.)
        private static Brush Locked => AdmiraltyViewModel.Strained;
        private static Brush Other => AdmiraltyViewModel.Normal;
        private static readonly string[] SettingKeys = { BaseOrders.Weapons, BaseOrders.Fuel, BaseOrders.Priority };
        public const string RelieveLabel = "Relieve", ConfirmText = "Relieve? Click again";

        private readonly CampaignSim _sim;
        private readonly BaseDefinition _base;
        private readonly IAdmiraltyPictures _pictures;
        private readonly TwoClick _relieve = new TwoClick();
        private readonly ViewSignature _column = new ViewSignature(), _steering = new ViewSignature(), _control = new ViewSignature();
        public const string DirectTip = "You run the base: its aircraft and its supply settings. A direct order of yours to its aircraft takes it too.",
            DelegatedTip = "Its commander runs the base's aircraft (patrols, interceptions, strikes, searches, support for our groups at sea) and its supply settings.";

        internal BaseCommandPanel(CampaignSim sim, BaseDefinition b, IAdmiraltyPictures pictures)
        {
            _sim = sim;
            _base = b;
            _pictures = pictures;
            // ((1.0.3, A1) The port first, then its airfield: the base and its co-located partner, or the base alone.)
            CampaignDefinition definition = sim.State.Definition;
            BaseDefinition port = b.kind != BaseKind.AirBase ? b : definition.ColocatedPort(b);
            BaseDefinition field = b.kind == BaseKind.AirBase ? b : definition.ColocatedAirfield(b);
            foreach (BaseDefinition one in new[] { port, field })
                if (one != null)
                {
                    bool isField = one.kind == BaseKind.AirBase;
                    var row = new BaseControlRow { BaseId = one.id, Field = isField, Name = one.name, Glyph = isField ? BaseGlyphs.Plane : StripGlyphs.Ship, DoingBrush = Other };
                    row.Control.Add(new SwitchChoice("Direct control", HostCommand(_sim, "Base direct control", () => SetControl(row, false)), DirectTip));
                    row.Control.Add(new SwitchChoice("Delegated", HostCommand(_sim, "Base delegated", () => SetControl(row, true)), DelegatedTip));
                    ControlRows.Add(row);
                }
            foreach (Stance s in new[] { Stance.Attack, Stance.Hold, Stance.Defend })
            {
                Stance stance = s;
                Stances.Add(new SwitchChoice(stance.ToString(), Command("Base stance", () => Direct("stance", (int)stance, node =>
                {
                    node.Steering.Stance = stance;
                    // ((Rework F3-2) His, kept whatever its region passes down.)
                    CommandTree.PlayerSteers(node, CommandRules.StanceKey);
                })), StanceTip));
            }
            foreach (var (c, name) in new[] { (CallMe.Important, "Important battles"), (CallMe.Every, "Every battle"), (CallMe.None, "None") })
            {
                CallMe call = c;
                Calls.Add(new SwitchChoice(name, Command("Base call me for", () => Direct("call-me", (int)call, node =>
                {
                    node.Steering.CallMe = call;
                    CommandTree.PlayerSteers(node, CommandRules.CallMeKey);
                })), "Which of its aircraft's battles call you to the contact screen; the others are left to it"));
            }
            ReserveDownCommand = Command("Base reserve", () => StepReserve(-1));
            ReserveUpCommand = Command("Base reserve", () => StepReserve(1));
            ReplanCommand = HostCommand(_sim, "Replan", () =>
            {
                if (_sim.State.Command?.HumanOnly == true) return;
                CommandNode node = Node;
                if (node == null)
                    return;
                int redone = _sim.AI.Replan(node);
                Changed(_sim.State.Command.Automatic(node)
                    ? $"Its commander plans its standing missions again ({redone} called off). Your own missions and alert lines are left as they are."
                    : "Under your direct control: it plans nothing until you release it.");
            });
            RelieveCommand = Command("Relieve commander", () =>
            {
                if (!Core.Multiplayer.DecisionGuard.SameAppointment(_sim.State, Node, _relieve))
                {
                    _relieve.Disarm();
                    RelieveText = RelieveLabel;
                    Changed(Core.Multiplayer.DecisionGuard.Conflict);
                    return;
                }
                if (!_relieve.Click(DateTime.UtcNow, Node?.Id ?? 0, Node?.PersonId ?? 0))
                {
                    RelieveText = ConfirmText;
                    return;
                }
                RelieveText = RelieveLabel;
                string refused = Node == null ? "Outside your command." : _sim.GuestView
                    ? _sim.Decide(new Core.Multiplayer.Decision { Kind = "relieve", Id = Node.Id, Target = Node.PersonId, Expected = _relieve.Displayed },
                        error => Changed(error ?? "Commander relieved.")) ?? "Waiting for host."
                    : Commanders.Relieve(_sim.State, Node);
                Changed(refused ?? "Relieved: to the reserve pool. Pick the new commander from the three below.");
            });
        }

        // The base's node in the command tree (shown whatever the player commands), and the one he may give orders to: in Career none outside his
        // command (Sim/Career.CommandsBase), nor his own post (an air base start: he is its commander).
        private CommandNode Shown => ShownOf(_base.id);
        // ((Tutorial lessons, the lock in the UI) Nor one whose orders the lessons have not opened ("base.orders:<id>"): Career.MayOrderBase.)
        private CommandNode Node => NodeOf(_base.id);
        // ((1.0.3, A1) The same for each row of the Control block: its own base's node, Career's rules for each.)
        private CommandNode ShownOf(string baseId) => _sim.State.Command?.NodeOfBase(baseId);
        private CommandNode NodeOf(string baseId) =>
            Career.MayOrderBase(_sim.State, baseId) && ShownOf(baseId) is CommandNode node && node.Id != _sim.State.Command.PlayerNodeId ? node : null;

        // ---- The column ----

        private Visibility _columnVisibility = Visibility.Collapsed, _personVisibility = Visibility.Collapsed,
            _outsideVisibility = Visibility.Collapsed, _relieveVisibility = Visibility.Collapsed, _vacantVisibility = Visibility.Collapsed, _assignVisibility = Visibility.Collapsed,
            _noCommanderVisibility = Visibility.Collapsed;
        private string _name = "", _since = "", _outside = "", _doing = "", _relieveText = RelieveLabel, _relieveTip, _vacantText = "", _countdown = "", _assignText = "",
            _message = "", _noCommander = "";
        public Visibility ColumnVisibility { get => _columnVisibility; private set => Set(ref _columnVisibility, value); }
        public Visibility NoCommanderVisibility { get => _noCommanderVisibility; private set => Set(ref _noCommanderVisibility, value); }
        public string NoCommander { get => _noCommander; private set => Set(ref _noCommander, value); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public string Name { get => _name; private set => Set(ref _name, value); }
        public string Since { get => _since; private set => Set(ref _since, value); }
        public Visibility PersonVisibility { get => _personVisibility; private set => Set(ref _personVisibility, value); }
        public ObservableCollection<TraitTag> Traits { get; } = new ObservableCollection<TraitTag>();
        // ((Rework M1a) In Career, a base outside the player's command: the line why (Sim/Career.OutsideBaseText), read-only.)
        public string Outside { get => _outside; private set => Set(ref _outside, value); }
        public Visibility OutsideVisibility { get => _outsideVisibility; private set => Set(ref _outsideVisibility, value); }
        public string Doing { get => _doing; private set => Set(ref _doing, value); }
        public ICommand RelieveCommand { get; }
        public string RelieveText { get => _relieveText; private set => Set(ref _relieveText, value); }
        public string RelieveTip { get => _relieveTip; private set => Set(ref _relieveTip, value); }
        public Visibility RelieveVisibility { get => _relieveVisibility; private set => Set(ref _relieveVisibility, value); }
        public string VacantText { get => _vacantText; private set => Set(ref _vacantText, value); }
        public string Countdown { get => _countdown; private set => Set(ref _countdown, value); }
        public Visibility VacantVisibility { get => _vacantVisibility; private set => Set(ref _vacantVisibility, value); }
        public ObservableCollection<BaseCandidate> Candidates { get; } = new ObservableCollection<BaseCandidate>();
        public string AssignText { get => _assignText; private set => Set(ref _assignText, value); }
        public Visibility AssignVisibility { get => _assignVisibility; private set => Set(ref _assignVisibility, value); }
        public ObservableCollection<TraitTag> Assignable { get; } = new ObservableCollection<TraitTag>();
        // The last answer (switched, replanned, relieved, refused); "" none.
        public string Message
        {
            get => _message;
            private set
            {
                if (Set(ref _message, value ?? ""))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- (1.0.3, A1) The Command tab's Control block ----

        private Visibility _controlBlockVisibility = Visibility.Collapsed;
        private string _controlMessage = "";
        // (The row the message line speaks of and its control then: cleared once that changes elsewhere, BuildControl.)
        private BaseControlRow _messageRow;
        private bool _messageAutomatic;
        public List<BaseControlRow> ControlRows { get; } = new List<BaseControlRow>();
        public Visibility ControlBlockVisibility { get => _controlBlockVisibility; private set => Set(ref _controlBlockVisibility, value); }
        public Visibility ReplanVisibility => _sim.State.Command?.HumanOnly == true ? Visibility.Collapsed : Visibility.Visible;
        public string ControlTip => _sim.State.Command?.HumanOnly == true ? "Both players command every friendly base directly." : "Who runs each base here. Direct control: " + DirectTip + " Delegated: " + DelegatedTip;
        // The last switch's answer ("Under your direct control. Andersen AFB: 3 of its commander's flights recalled."); "" none.
        public string ControlMessage
        {
            get => _controlMessage;
            private set
            {
                if (Set(ref _controlMessage, value ?? ""))
                    OnChanged(nameof(ControlMessageVisibility));
            }
        }
        public Visibility ControlMessageVisibility => _controlMessage.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ---- The Command tab ----

        private Visibility _steerVisibility = Visibility.Collapsed, _dimmedVisibility = Visibility.Collapsed, _noSteerVisibility = Visibility.Collapsed;
        private double _settingsOpacity = 1;
        private string _reserve = "", _noSteer = "";
        public Visibility SteerVisibility { get => _steerVisibility; private set => Set(ref _steerVisibility, value); }
        public Visibility NoSteerVisibility { get => _noSteerVisibility; private set => Set(ref _noSteerVisibility, value); }
        public string NoSteer { get => _noSteer; private set => Set(ref _noSteer, value); }
        public Visibility DimmedVisibility { get => _dimmedVisibility; private set => Set(ref _dimmedVisibility, value); }
        public double SettingsOpacity { get => _settingsOpacity; private set => Set(ref _settingsOpacity, value); }
        public List<SwitchChoice> Stances { get; } = new List<SwitchChoice>();
        public List<SwitchChoice> Calls { get; } = new List<SwitchChoice>();
        public ObservableCollection<PriorityRow> Priorities { get; } = new ObservableCollection<PriorityRow>();
        public ObservableCollection<BaseCommandLine> Settings { get; } = new ObservableCollection<BaseCommandLine>();
        public string Reserve { get => _reserve; private set => Set(ref _reserve, value); }
        public ICommand ReserveDownCommand { get; }
        public ICommand ReserveUpCommand { get; }
        public ICommand ReplanCommand { get; }
        // (Open in Logistics: the window's own, BaseScreenViewModel.LogisticsCommand.)
        public ICommand LogisticsCommand { get; internal set; }
        public string ReserveTip => $"What its commander never arms aircraft below: this share of the base's full stock of each weapon and of fuel, kept for your own missions. "
                                    + $"{BaseOrders.ReserveStep * 100:0} % a step; {BaseOrders.DefaultReserve * 100:0} % to begin with.";
        public string StanceTip => "Defend: combat air patrols and interceptions only. Hold: also strikes at enemy groups threatening the base or our groups at sea. "
                                   + "Attack: also any enemy group in its aircraft's reach, and enemy bases.";
        public string ReplanTip => "Its commander calls off its own standing patrols, searches and covers (those up come home) and plans them again now. Your own missions, alert lines and relieved patrols are never its.";
        public string SettingsTip => "The weapons and fuel asked and the priority are set in the Logistics window's Bases tab; one you set there stays yours (locked) when its commander runs the base. "
                                     + "Let the commander set it gives it back: he sets it again by the threat to the base.";

        // What was made last (the window's Builds counts it).
        internal string LastBuilt { get; private set; }

        // The next Refresh makes everything again (a change of ours, the tab chosen).
        private int _staffRequest;

        private Action<string> StaffReply(string action)
        {
            if (!_sim.GuestView) return null;
            int request = ++_staffRequest;
            return error =>
            {
                if (error != null && _staffRequest == request)
                    Changed(action + " · " + error);
            };
        }

        internal void Changed(string message = null)
        {
            if (message != null)
                Message = message;
            _column.Reset();
            _steering.Reset();
            _control.Reset();
        }

        public override void Refresh() => Refresh(true);

        // The column, and the Command tab while `steering` (it is shown); whether anything was made again.
        internal bool Refresh(bool steering)
        {
            CampaignState state = _sim.State;
            CommandTree tree = state.Command;
            CommandNode shown = Shown, node = Node;
            // (Relieve armed and not confirmed in time: its label back.)
            if (!_relieve.Armed(DateTime.UtcNow) && !ReferenceEquals(_relieveText, RelieveLabel))
                RelieveText = RelieveLabel;
            bool built = false;
            CommanderPerson person = shown != null ? Commanders.PersonOf(state, shown) : null;
            bool automatic = shown != null && tree.Automatic(shown);
            ViewSignature column = _column.Begin().Add(tree != null).Add(shown?.Id ?? 0).Add(node?.Id ?? 0).Add(tree?.PlayerNodeId ?? 0).Add(automatic).Add(shown?.Detached ?? false)
                .Add(BaseScreenViewModel.Text(shown?.Doing));
            if (person != null)
                column.Add(person.Id).Add(BaseScreenViewModel.Text(person.RankKey)).Add(person.Personality.Count).Add(person.Flaws.Count).Add(person.Earned.Count)
                    .Add(BaseScreenViewModel.Text(person.Assigned)).Add(person.Xp >= Commanders.VeteranAt).Add(person.Since.Ticks).Add(person.Career.Count);
            else if (shown != null)
            {
                column.Add(state.Now.Ticks / TimeSpan.TicksPerMinute);
                if (state.Command?.Staff.ReplacementFor(shown.Id) is Replacement open)
                {
                    column.Add(open.Opened.Ticks);
                    foreach (int candidate in open.Candidates) column.Add(candidate);
                }
            }
            if (column.Changed())
            {
                BuildColumn(state, shown, node, person, automatic);
                built = true;
                LastBuilt = "commander column";
            }
            if (steering && node != null)
            {
                Steering st = node.Steering;
                ViewSignature sig = _steering.Begin().Add(node.Id).Add(automatic).Add((int)st.Stance).Add((int)st.CallMe).Add(node.Reserve, 100).Add(node.Locked.Count)
                    .Add((int)state.PriorityOf(_base.id));
                foreach (string key in node.Locked)
                    sig.Add(BaseScreenViewModel.Text(key));
                foreach (string key in node.Given) sig.Add(BaseScreenViewModel.Text(key));
                foreach (string key in node.SetByCommander) sig.Add(BaseScreenViewModel.Text(key));
                if (st.Priorities != null)
                    foreach (CommandPriority p in st.Priorities)
                        sig.Add((int)p);
                if (state.SeaLanes.Limits.TryGetValue(_base.id, out SupplyLimits limits) && limits.SideId == state.OwnerOf(_base.id))
                    sig.Add(limits.Weapons, 100).Add(limits.Fuel, 100);
                if (sig.Changed())
                {
                    BuildSteering(state, node, automatic);
                    built = true;
                    LastBuilt = "steering";
                }
            }
            // ((Tutorial lessons) And the lesson: the refused line repeats its task, "Now: ...".)
            else if (steering && _steering.Begin().Add(-1).Add(shown?.Id ?? 0).Add(tree?.PlayerNodeId ?? 0).Add(Map.LessonMarks.Signature(state)).Changed())
            {
                SteerVisibility = Visibility.Collapsed;
                NoSteerVisibility = Visibility.Visible;
                NoSteer = shown == null ? "No commander here: nothing to steer."
                    : tree.PlayerNodeId == shown.Id ? "You command this base yourself: its aircraft and supply are yours."
                    : Career.OutsideBaseText(state, _base.id) ?? "Nothing to steer here.";
                built = true;
                LastBuilt = "steering";
            }
            // ((1.0.3, A1) The Control block, while the tab is shown: made again only when what a row shows changes.)
            if (steering && ControlSignature(state, tree).Changed())
            {
                BuildControl(state, tree);
                built = true;
                LastBuilt = "control";
            }
            return built;
        }

        // ((1.0.3, A1) All the Control block shows, as integers: each row's node, who may order it, his person, its state, its line's inputs.)
        private ViewSignature ControlSignature(CampaignState state, CommandTree tree)
        {
            ViewSignature sig = _control.Begin().Add(tree != null).Add(tree?.PlayerNodeId ?? 0).Add(Map.LessonMarks.Signature(state));
            if (tree == null)
                return sig;
            foreach (BaseControlRow row in ControlRows)
            {
                CommandNode shown = ShownOf(row.BaseId), node = NodeOf(row.BaseId);
                CommanderPerson person = shown != null ? Commanders.PersonOf(state, shown) : null;
                sig.Add(shown?.Id ?? 0).Add(node?.Id ?? 0).Add(Career.CommandsBase(state, row.BaseId)).Add(shown != null && tree.Automatic(shown)).Add(shown?.Detached ?? false)
                    .Add(BaseScreenViewModel.Text(shown?.Doing)).Add(person?.Id ?? 0).Add(BaseScreenViewModel.Text(person?.RankKey));
                var (count, first, aircraft) = LineInputs(state, row);
                sig.Add(count).Add(BaseScreenViewModel.Text(first)).Add(aircraft);
            }
            return sig;
        }

        // A row's line: a port's groups of ours in port (the first one's name), an airfield's squadrons of ours (the airlift fleets aside) and
        // their aircraft.
        private static (int Count, string First, int Aircraft) LineInputs(CampaignState state, BaseControlRow row)
        {
            int count = 0, aircraft = 0;
            string first = null, baseId = row.BaseId;
            if (row.Field)
            {
                foreach (Squadron s in state.Squadrons)
                    if (s.BaseId == baseId && s.AirliftOf == null && s.Airframes.Count > 0 && state.IsPlayerSide(s.SideId))
                    {
                        count++;
                        aircraft += s.Airframes.Count;
                    }
            }
            else
                foreach (TaskForce t in state.TaskForces)
                    if (t.PortId == baseId && t.Convoy == null && state.IsPlayerSide(t.SideId))
                    {
                        count++;
                        first ??= t.Name;
                    }
            return (count, first, aircraft);
        }

        private void BuildControl(CampaignState state, CommandTree tree)
        {
            ControlBlockVisibility = tree != null ? Visibility.Visible : Visibility.Collapsed;
            if (tree == null)
                return;
            foreach (BaseControlRow row in ControlRows)
            {
                BaseDefinition b = state.Base(row.BaseId);
                CommandNode shown = ShownOf(row.BaseId), node = NodeOf(row.BaseId);
                CommanderPerson person = shown != null ? Commanders.PersonOf(state, shown) : null;
                bool you = shown != null && tree.PlayerNodeId == shown.Id, automatic = shown != null && tree.Automatic(shown);
                var (count, first, aircraft) = LineInputs(state, row);
                // (The message line said of this row's switch: gone once its control changed elsewhere (a preset, the
                // organigram, a promotion).)
                if (ReferenceEquals(row, _messageRow) && automatic != _messageAutomatic)
                {
                    ControlMessage = "";
                    _messageRow = null;
                }
                // ("Air base" as the design writes it, where the window's context line says "Airfield".)
                row.Line = row.Field
                    ? "Air base · " + (count == 0 ? "no aircraft" : $"{BaseScreenList.Plural(aircraft, "aircraft", "aircraft")}, {BaseScreenList.Plural(count, "squadron", "squadrons")}")
                    : BaseScreenList.KindName(b.kind) + (count == 0 ? "" : count == 1 ? $" · {first} in port" : $" · {count} groups in port");
                row.Commander = CommanderName(state, shown, person, you);
                string outside = shown != null && !you ? Career.OutsideBaseText(state, row.BaseId) : null;
                row.Doing = outside ?? DoingText(shown, you, automatic);
                row.DoingBrush = outside != null ? Locked : Other;
                row.ControlVisibility = node != null && !tree.HumanOnly ? Visibility.Visible : Visibility.Collapsed;
                row.Control[0].On = shown != null && !automatic;
                row.Control[1].On = shown != null && automatic;
                row.ControlNote = tree.HumanOnly ? "Shared control" : node != null && shown.Detached && !automatic ? "Taken by a direct order" : "";
            }
        }

        // His name as the column and the Control block write it: "Capt. Thomas Whitcomb", the player's own "(you)", "Vacant", "No commander".
        private static string CommanderName(CampaignState state, CommandNode shown, CommanderPerson person, bool you) =>
            shown == null ? "No commander at this base." : you ? $"{PlayerCommander.Title(state)} (you)" : person != null ? Commanders.Title(state, person) : "Vacant";

        // What he is doing now, as the column and the Control block write it.
        private static string DoingText(CommandNode shown, bool you, bool automatic) =>
            shown == null ? "" : you ? "Under your own command." : automatic ? shown.Doing ?? "Running its air operations." : "Nothing of his own: under your direct control.";

        private void BuildColumn(CampaignState state, CommandNode shown, CommandNode node, CommanderPerson person, bool automatic)
        {
            CommandTree tree = state.Command;
            ColumnVisibility = tree != null ? Visibility.Visible : Visibility.Collapsed;
            bool you = shown != null && tree.PlayerNodeId == shown.Id;
            NoCommanderVisibility = shown == null && tree != null ? Visibility.Visible : Visibility.Collapsed;
            NoCommander = "No commander at this base.";
            if (you)
                Picture.ShowPlayer(state, _pictures);
            else
                Picture.Show(state, person, _pictures);
            Name = shown == null ? "" : you ? $"{PlayerCommander.Title(state)} (you)" : person != null ? Commanders.Title(state, person) : "Vacant";
            Since = person != null && !you ? $"since day {WarPapers.DayOfWar(state, person.Since)}" : you ? "your own post" : "";
            PersonVisibility = person != null && !you ? Visibility.Visible : Visibility.Collapsed;
            CommanderBook book = Commanders.Book(state);
            Traits.Clear();
            if (person != null && !you)
                foreach (string t in person.Traits)
                {
                    CommanderView.TraitLine line = CommanderView.Line(book, t);
                    Traits.Add(new TraitTag { Key = t, Name = line.Name, Tip = line.Tip, Brush = AdmiraltyViewModel.KindBrush(line.Kind) });
                }
            // ((1.0.3, A1) No Control switch here any more: the Command tab's Control block sets it, for each base.)
            string outside = shown != null && !you ? Career.OutsideBaseText(state, _base.id) : null;
            Outside = outside ?? "";
            OutsideVisibility = outside != null ? Visibility.Visible : Visibility.Collapsed;
            Doing = DoingText(shown, you, automatic);
            // Relieve, a vacant post's candidates, a Veteran's trait to assign: his card's (CommanderView.CardOf), inside the command only.
            CommanderView.Card card = node != null ? CommanderView.CardOf(state, node) : null;
            RelieveVisibility = card != null && card.CanRelieve ? Visibility.Visible : Visibility.Collapsed;
            RelieveTip = card?.RelieveTip;
            bool vacant = shown != null && !you && person == null;
            VacantVisibility = vacant ? Visibility.Visible : Visibility.Collapsed;
            VacantText = vacant ? card?.VacantText ?? "Its new commander is being appointed." : "";
            Countdown = vacant ? card?.Countdown ?? "" : "";
            Candidates.Clear();
            string review = state.Command?.HumanOnly != true ? null : vacant
                ? Core.Multiplayer.DecisionGuard.Vacancy(state, shown?.Id ?? 0)
                : Core.Multiplayer.DecisionGuard.Appointment(person);
            if (_relieve.Show(vacant ? null : review)) RelieveText = RelieveLabel;
            if (vacant && card != null)
                foreach (CommanderView.CandidateLine c in card.Candidates)
                {
                    int id = c.PersonId;
                    Candidates.Add(new BaseCandidate
                    {
                        Title = c.Title, Detail = $"{c.Grade} · {c.Traits}", Tip = c.Tip,
                        Command = Command("Pick commander", () => Changed(Core.Multiplayer.DecisionGuard.Appoint(_sim, Node, id, review, StaffReply("Appointment")) ?? "")),
                    });
                }
            AssignVisibility = card != null && card.AssignOpen ? Visibility.Visible : Visibility.Collapsed;
            AssignText = card?.AssignText ?? "";
            Assignable.Clear();
            if (card != null && card.AssignOpen)
                foreach (CommanderView.TraitLine t in card.Assignable)
                {
                    string id = t.Id;
                    Assignable.Add(new TraitTag
                    {
                        Key = id, Name = t.Name, Tip = t.Tip, Brush = AdmiraltyViewModel.KindBrush("Assigned"),
                        Command = Command("Assign trait", () =>
                        {
                            if (person == null || Node?.PersonId != person.Id) { Changed(Core.Multiplayer.DecisionGuard.Conflict); return; }
                            Changed(Core.Multiplayer.DecisionGuard.Assign(_sim, Commanders.PersonOf(_sim.State, Node), id, review, StaffReply("Trait")) ?? "");
                        }),
                    });
                }
        }

        private void BuildSteering(CampaignState state, CommandNode node, bool automatic)
        {
            SteerVisibility = Visibility.Visible;
            NoSteerVisibility = Visibility.Collapsed;
            Steering steering = node.Steering;
            Stance[] stances = { Stance.Attack, Stance.Hold, Stance.Defend };
            for (int i = 0; i < Stances.Count; i++)
                Stances[i].On = steering.Stance == stances[i];
            CallMe[] calls = { CallMe.Important, CallMe.Every, CallMe.None };
            if (state.Command.HumanOnly)
            {
                string stance = Core.Multiplayer.DecisionGuard.SteeringValue(node, CommandRules.StanceKey);
                string call = Core.Multiplayer.DecisionGuard.SteeringValue(node, CommandRules.CallMeKey);
                for (int i = 0; i < stances.Length; ++i)
                {
                    var choice = stances[i];
                    Stances[i].Command = Command("Base stance", () => Direct("stance", (int)choice,
                        n => state.Command.PlayerSets(n, CommandRules.StanceKey, st => st.Stance = choice), reviewed: stance));
                }
                for (int i = 0; i < calls.Length; ++i)
                {
                    var choice = calls[i];
                    Calls[i].Command = Command("Base call me for", () => Direct("call-me", (int)choice,
                        n => state.Command.PlayerSets(n, CommandRules.CallMeKey, st => st.CallMe = choice), reviewed: call));
                }
            }
            for (int i = 0; i < Calls.Count; i++)
                Calls[i].On = steering.CallMe == calls[i];
            // (Rework F2b) Its settings always shown and editable, dimmed under direct control.
            DimmedVisibility = automatic || state.Command.HumanOnly ? Visibility.Collapsed : Visibility.Visible;
            SettingsOpacity = automatic ? 1 : 0.55;
            Reserve = $"{node.Reserve * 100:0} %";
            List<CommandPriority> ranked = Ranked(steering);
            string reviewed = state.Command.HumanOnly ? Core.Multiplayer.DecisionGuard.PriorityOrder(node) : null;
            void Shift(int index, int step)
            {
                if (reviewed != null && reviewed != Core.Multiplayer.DecisionGuard.PriorityOrder(Node))
                {
                    Changed(Core.Multiplayer.DecisionGuard.Conflict);
                    Refresh(true);
                    return;
                }
                MovePriority(index, step);
            }
            Priorities.Clear();
            for (int i = 0; i < ranked.Count; i++)
            {
                int at = i;
                Priorities.Add(new PriorityRow
                {
                    Number = $"{i + 1}", Name = CommandRules.Describe(ranked[i]), CanUp = i > 0, CanDown = i < ranked.Count - 1,
                    UpCommand = Command("Base priority up", () => Shift(at, -1)),
                    DownCommand = Command("Base priority down", () => Shift(at, 1)),
                });
            }
            SupplyLimits limits = _sim.Flow.LimitsOf(_base.id);
            var settings = new List<BaseCommandLine>();
            foreach (string setting in SettingKeys)
            {
                bool locked = node.Locked.Contains(setting);
                string key = setting;
                settings.Add(new BaseCommandLine
                {
                    Key = setting,
                    Name = BaseOrders.Describe(setting),
                    Value = setting == BaseOrders.Weapons ? $"{limits.Weapons * 100:0} %" : setting == BaseOrders.Fuel ? $"{limits.Fuel * 100:0} %" : state.PriorityOf(_base.id).ToString(),
                    Owner = BaseScreenList.SetBy(locked, automatic),
                    OwnerBrush = locked ? Locked : Other,
                    Command = locked && !state.Command.HumanOnly ? Command("Let the commander set it", () =>
                    {
                        if (_sim.GuestView || _sim.State.Command?.HumanOnly == true) return;
                        BaseOrders.LetCommanderSet(_sim.State, _base.id, key);
                        Changed($"{BaseOrders.Describe(key)}: its commander sets it from its next round.");
                    }) : null,
                    CommandText = "Let the commander set it",
                });
            }
            // ((F2b) Its lines kept, brought up to date in place by their key (Core/Sim/RowSync): a rebuild removed the very
            // button being clicked.)
            RowSync.Sync(Settings, settings, r => r.Key, l => l.Key, l => l, (row, l) =>
            {
                row.Name = l.Name;
                row.Value = l.Value;
                row.Owner = l.Owner;
                row.OwnerBrush = l.OwnerBrush;
                row.CommandText = l.CommandText;
                if (l.Command == null || row.Command == null)
                    row.Command = l.Command;
            });
        }

        private static List<CommandPriority> Ranked(Steering steering) =>
            steering.Priorities is List<CommandPriority> own && own.Count > 0 ? own : Core.AI.Commander.BasePriorities();

        private void MovePriority(int at, int by) => Direct("priority", by, node =>
        {
            var now = new List<CommandPriority>(Ranked(node.Steering));
            int to = at + by;
            if (at < 0 || at >= now.Count || to < 0 || to >= now.Count)
                return;
            (now[at], now[to]) = (now[to], now[at]);
            node.Steering.Priorities = now;
            CommandTree.PlayerSteers(node, CommandRules.PrioritiesKey);
        }, at);

        // A change of the base's steering (in Career only inside the player's command: Node), shown at once.
        private void Direct(string kind, int count, Action<CommandNode> act, int index = 0, string reviewed = null)
        {
            var request = new Core.Multiplayer.Decision
                { Kind = kind, Id = Node?.Id ?? 0, Place = _base.id, Count = count, Index = index, Expected = reviewed };
            if (_sim.State.Command?.HumanOnly == true && kind is "stance" or "call-me" &&
                (reviewed == null || reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim.State, request)))
            {
                Changed(Core.Multiplayer.DecisionGuard.Conflict);
                Refresh(true);
                return;
            }
            if (_sim.GuestView) Changed(_sim.Decide(request, StaffReply("Base orders")) ?? "");
            else Steer(act);
        }

        private void Steer(Action<CommandNode> act)
        {
            if (Node is CommandNode node)
                act(node);
            Changed();
            Refresh(true);
        }

        private void StepReserve(int steps) => Direct("reserve", steps, node => BaseOrders.SetReserve(_sim.State, _base.id, node.Reserve + steps * BaseOrders.ReserveStep));

        // ((Rework Q2.1: "Control switch (Direct control / Delegated — the old Direct control checkbox and Release)") Direct control: the player
        // runs it (Manual); Delegated: back to its commander (ReturnToAutomatic, the old Release after a direct order too). No order given.
        // ((1.0.3, A1) A row's switch, on that row's base (the port's or its airfield's node), in Career only
        // inside his command and not his own post (NodeOf). Taken back: its commander's flights recalled at once (CampaignAI.RecallNow, the A2
        // rule a step early), the message line "Under your direct control. Andersen AFB: 3 of its commander's flights recalled.")
        private void SetControl(BaseControlRow row, bool delegated)
        {
            CommandTree tree = _sim.State.Command;
            CommandNode node = NodeOf(row.BaseId);
            if (tree?.HumanOnly == true)
            {
                ControlMessage = "Shared campaign. Both players give orders directly.";
                return;
            }
            if (tree == null || node == null || delegated == tree.Automatic(node))
            {
                Refresh(true);
                return;
            }
            if (delegated)
                tree.ReturnToAutomatic(node);
            else
                tree.Set(node, Automation.Manual);
            tree.Sync(_sim.State);
            int recalled = tree.Automatic(node) ? 0 : _sim.AI.RecallNow(node);
            ControlMessage = tree.Automatic(node) ? "Delegated: its commander runs the base's aircraft and supply settings from his next round."
                : "Under your direct control." + (recalled > 0 ? " " + Core.AI.Commander.RecalledLine(row.Name, recalled) : "");
            (_messageRow, _messageAutomatic) = (row, tree.Automatic(node));
            Changed();
            Refresh(true);
        }
    }
}
