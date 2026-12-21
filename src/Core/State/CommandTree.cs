using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // (Rework F1) A level of the player's command tree: Theatre > fleets > sectors >
    // task forces and bases. F1 makes the Theatre (the player) and its task forces and bases; fleets and sectors come in F3 (
    // fleets as predefined sets of sectors), inserted between them by ParentId without a save's nodes changing.
    internal enum CommandLevel
    {
        Theatre,
        Fleet,
        Sector,
        TaskForce,
        Base,
        // ((Rework M1a: Rear Admiral (lower half) holds a new Task group level under a sector (2-3 TFs, Career only)) Between a
        // sector and its task forces: made only in Career, for the player's post at that rank (CommandTree.FormTaskGroup). Last, so that no
        // older value changes (saves write enums by name anyway).)
        TaskGroup,
    }

    // (Manual / Automatic per node, inherited) A node's own setting: Inherit (none of its own: its parent's), Manual (the
    // player's) or Automatic (its commander's). A node on Automatic runs itself and everything under it not set to Manual.
    internal enum Automation
    {
        Inherit,
        Manual,
        Automatic,
    }

    // How hard a commander fights: the odds it accepts (Attack 0.6, Hold 0.8 as the side AI's Commander.InterceptShare, Defend
    // 1.2: its strength against the enemy's), and how far it reacts (Hold 100 nm, Attack 300 nm; Defend, not settled: Hold's).
    internal enum Stance
    {
        Attack,
        Hold,
        Defend,
    }

    // What a commander goes for first, ranked: convoys and lanes, submarines, surface groups, enemy bases.
    internal enum CommandPriority
    {
        Lanes,
        Submarines,
        Surface,
        Bases,
    }

    // When a commander's battle calls the player: an important one (BattleImportance, the default), every one, or none (always
    // left to the commander, auto-resolved).
    internal enum CallMe
    {
        Important,
        Every,
        None,
    }

    // (Rework F1) How the player steers a commander (the MISSION panel's commander block): stance, ranked priorities, limits, when to call.
    internal sealed class Steering
    {
        public Stance Stance = Stance.Hold;
        // Ranked, the first the most wanted (×2, the second ×1.5, the rest ×1: CommandRules.Weight). Null: the defaults by the group's kind
        // (AI/PlayerCommand.DefaultPriorities: an ASW group submarines first, a surface group surface groups, a carrier's surface groups then bases).
        public List<CommandPriority> Priorities;
        // "Don't go past": the corners of an area drawn on the map (Sim/DrawnAreas); null: none. Nothing outside it is chased.
        public List<GeoPoint> Limit;
        // "Keep N escorts on the carrier" (default 3): a carrier group with fewer escorts than this chases nothing.
        public int CarrierEscorts = CommandRules.DefaultCarrierEscorts;
        // "Don't commit the carrier" (default on): a carrier group chases no surface group and keeps CommandRules.CarrierStandOffNm from the
        // enemy surface groups it knows of.
        public bool KeepCarrierBack = true;
        public CallMe CallMe = CallMe.Important;

        public Steering Copy() => new Steering
        {
            Stance = Stance, Priorities = Priorities?.ToList(), Limit = Limit?.ToList(), CarrierEscorts = CarrierEscorts, KeepCarrierBack = KeepCarrierBack, CallMe = CallMe,
        };
    }

    // (Rework F1) One node of the command tree: its level, its parent (0: the root), what it commands (a task force by MoverId, a base by
    // BaseId), its commander (a placeholder title in F1: the group's or base's name; F4 gives named commanders), its automation, and what
    // its commander works within: its mission when handed over (Work: a copy, the group's own Mission put away while it chases or goes to
    // port and given back after: AI/PlayerCommand) or a free hand round where it was handed over (FreeHand, HandedOverAt).
    internal sealed class CommandNode
    {
        public int Id, ParentId;
        public CommandLevel Level;
        public int MoverId;
        public string BaseId;
        public string Commander;
        public Automation Setting;
        // (The detach rule: "a direct order to a unit under a commander takes the unit away from that commander") Set by a direct
        // order; its setting before (Before) comes back with "Return to automatic".
        public bool Detached;
        public Automation Before;
        public Steering Steering = new Steering();
        public GroupMission Work;
        public bool FreeHand;
        public GeoPoint? HandedOverAt;
        // A base's: the base is the enemy's now (its node and settings kept for when it is retaken: CommandTree.Sync).
        public bool Lost;
        // A free hand given in port: that port, where it waits and goes back to between chases (null: given at sea).
        public string HomePortId;
        // Whether it was automatic at the last look (CommandTree.Sync: handed over, or taken back).
        public bool WasAutomatic;
        // Its mission done or impossible (an escort's convoy in port, a group followed gone): told once (the "needs orders" stop), until
        // the player gives it another or returns it to automatic.
        public bool NeedsOrders;
        // Its mission done or impossible under a superior who isn't the player (F3: a sector or fleet commander): it waits for that
        // commander's next orders, the player not told (no "needs orders" stop).
        public bool AwaitsSuperior;
        // In port after a trip of its own (resupply, or Return to port done under its commander): a routine line once it is refitted
        // and ready (AI/PlayerCommand), nothing before.
        public bool Refitting;
        // What it did last (its sitrep's line: "chasing Frunze Group", "back to its patrol").
        public string Doing;
        // (A task force's: when its commander's last sortie from port was refused (not tried again for Commander.SortieRetryHours,
        // AI/PlayerCommand.cs; the retry said quietly). Forgotten once out, and with new work (HandOver, Release, Commander.Give). Never, in
        // an older save.)
        public DateTime SortieFailedAt;
        // ((1.0.1 package 5: the break-off cycle; allied ships are not to just hang in port) A
        // task force's: when, where and from how strong an enemy (what would join there) it last broke off as outmatched (Commander.BreakOff).
        // Until it takes up its goal again at even odds (Commander.EvenAtGoal) it covers elsewhere at even odds (Commander.Cover), and for
        // Commander.BrokeOffHours that place weighs no less than that enemy (Commander.EnemyAt). Forgotten then, and with new work (HandOver,
        // TakeBack). Never, in an older save.
        public DateTime BrokeOffAt;
        public GeoPoint? BrokeOffPoint;
        public double BrokeOffEnemy;
        // ((Rework F2: it never needs orders but tells its superior when out of a weapon or half its fighters lost) A base's, or a
        // carrier task force's for her wing (AI/BaseCommand.Watch): a base's fighters at its last look (FighterIds, by airframe) and how many
        // of them were lost since its commander took it (FightersLost: gone from every squadron and flight, not moved to another field; before
        // F2a's fix, a peak never came down and a squadron moved away read as half lost; a carrier's are her wing's own count of
        // losses), whether the loss of half was told (until it has fewer lost than left again), and the kinds of mission it was told it is
        // out of weapons for (each once, until it can arm them again). Zero and empty in an older save.)
        public readonly List<int> FighterIds = new List<int>();
        public int FightersLost;
        public bool HalfLostTold;
        public readonly List<string> OutTold = new List<string>();
        // ((Rework F2b: the reserve for the player is the player's choice) A base's reserve kept for the player: its
        // commander never arms aircraft below this share of the base's full stock of each weapon and of fuel (Sim/BaseOrders.Usable); 25 % by
        // default, in an older save too. And (settings the player sets himself stay his) the settings he set himself, kept on
        // Automatic until he hands each back (BaseOrders.Weapons, Fuel, Priority); empty: all its commander's to set.)
        public double Reserve = Sim.BaseOrders.DefaultReserve;
        public readonly List<string> Locked = new List<string>();
        // ((Rework F3) A fleet's node: its campaign.json id (FleetId); a sector's: its id (SectorId) and its fleet's. And a sector's
        // Reinforce tick (new ships join the delivery port's sector): on (the default), a ship delivered into one of its
        // ports joins it; off, the Theatre (the player's own). Null and on in an older save, which has no such nodes.)
        public string FleetId, SectorId;
        public bool Reinforce = true;
        // ((Rework F3-2: sector stance, priorities and Call me pass down unless set below; settings the player sets
        // himself stay his) Its steering's keys (CommandRules.SteeringKeys) whose value came from above (Given: a fleet's or region's passed
        // down, CommandTree.PassSteeringDown) and those its superior commander set (SetByCommander: a fleet commander's stance for one of its
        // regions, AI/RegionCommand). The player's own are in Locked (CommandTree.PlayerSteers), kept whatever is above. Empty in an older save:
        // its values as they were, until something above sets them.)
        public readonly List<string> Given = new List<string>();
        public readonly List<string> SetByCommander = new List<string>();
        // ((Rework F3-2: a group in port without a mission is its superior's to use) A task force's work given by a region commander
        // (TaskedBy: the region's node id; 0: its work is the player's mission, or none), the job it was given for (Job: "guard:sasebo",
        // "intercept:412", "cover:seg-3", "patrol:0") and when (TaskedAt): its region takes it back for other work once the job is gone
        // ((1.0.5, A2) at once; 12 h on before). And (at most one move per TF per 12 h) when it was last put under another region
        // (ReassignedAt: by the player or a fleet commander).)
        public int TaskedBy;
        public string Job;
        public DateTime TaskedAt, ReassignedAt;
        // ((F3-2a) A region's: when its fleet commander last changed its stance (AI/RegionCommand.StanceHoldHours).)
        public DateTime StanceSetAt;
        // ((1.0.1, holdAttack) A region's: its fleet commander put it on Attack because it was quiet (no enemy known in or near it), so the first
        // contact ends it at once. False in an older save.)
        public bool QuietAttack;
        // ((Rework F3-2: lane escort levels within a daily points cap, default 10, the player's setting per region) A region's:
        // what its commander may spend a day on its lanes' escorts (AI/RegionCommand.Escorts). 10 in an older save.)
        public int EscortCap = CommandRules.DefaultEscortCap;
        // ((Rework F3-2: reported in its sitrep) A fleet's: what its commander did since its last sitrep (its moves, its regions'
        // stances, its land-attack strikes), told in its next one and cleared. And when it last fired at a base from the sea (FleetStrikeHours).)
        public readonly List<string> Report = new List<string>();
        public DateTime LastStrike;
        // ((Rework G9) A fleet's last task force moved between its sectors (at most one every 6 h until 1.0.5, A2: now as many a plan as needed; kept for the save).)
        public DateTime LastMove;
        // ((Rework G9) A fleet's next operation of its own, no sooner (Admiralty.HeldCooldownHours after its last ended); and how many it has run, for
        // the templates in turn.)
        public DateTime NextOperation;
        public int OperationsRun;
        // ((Rework F4: every node (fleet, sector, base, task force) has a named commander) Its commander (CommanderStaff's person; 0:
        // the Theatre's, the player himself, or a post vacant until its replacement is picked: Sim/Commanders). Commander above stays the post's
        // title (the group's, base's, sector's or fleet's name). A task force's flagship (commanders can be lost with their
        // flagship; the group's largest or command ship), by hull id, kept while she is in the group. And since when it has held an
        // objective (+1 per objective held 24 h: a base guarded, a lane covered, a convoy escorted, at sea; default: none now).
        // Zero in an older save: drawn at load.)
        public int PersonId;
        public int FlagshipHullId;
        public DateTime ObjectiveSince;
        // ((Rework F4, traits.json "hesitant": "chases an enemy only once it has known of it for an hour") When its commander first knew of each
        // enemy group it could take on (by mover id), for that rule; old ones forgotten. Empty in an older save.)
        public readonly Dictionary<int, DateTime> KnownSince = new Dictionary<int, DateTime>();
        // ((1.0.5, A1: the intelligence report is said once per group and enemy) The enemy groups (by mover id)
        // its commander has told an intelligence report of, while his side holds no contact on them (AI/PlayerCommand.FirstReport). Saved;
        // empty in an older save (a report may then be said once more).
        public readonly List<int> Reported = new List<int>();
        // ((1.0.5, A4: one line per group and cause) A capital group's causes its commander has told for keeping clear ("surface:<id>",
        // "sub:<id>", "air:<base id>"; AI/AlliedCapital.FirstCaution), each forgotten once the cause is gone. Saved; empty in an older save.)
        public readonly List<string> Cautions = new List<string>();
        // ((1.0.5, A4) A capital group's range at its commander's last look to each enemy surface group near its 150 nm (by
        // mover id), so that one closing is turned from before he crosses it (AI/AlliedCapital.Closing). Saved; empty in an older save.)
        public readonly Dictionary<int, double> Ranges = new Dictionary<int, double>();
        // ((1.0.5, B4) A base's: its commander raised its supply priority to High for its low stock (AI/BaseCommand.Settings), kept until its
        // stock is back to the staff's mark. Saved; false in an older save.)
        public bool RaisedForStock;
        // ((1.0.5, A1) The enemy its job hunts, worked out once for that job (AI/PlayerCommand.HuntedEnemy). Not
        // saved: made again after a load.)
        [NonSerialized] internal string HuntedJob;
        [NonSerialized] internal int HuntedId;
        // ((1.0.5, A1: an operation's job keeps its key when Admiralty.FollowHulls or Regrouped moves its phase's
        // target to another group) The phase an operation's job hunts for, its target read from it live (AI/PlayerCommand.HuntedEnemy).)
        [NonSerialized] internal AdmiraltyOrder HuntedPhase;
        // ((Rework M1a: until M2 a Captain gets standing orders from the sector commander (F3's jobs: guard, intercept, cover a lane,
        // patrol) shown in MISSION, with no penalty) The player's post's standing orders in Career, a task force's or task group's: the sector
        // node that gives them (StandingFrom; 0: none), its job's key (StandingJob, as CommandNode.Job: "guard:sasebo"), what it says
        // (StandingWhat: "guard Sasebo"), where (StandingPoint) and since when (StandingAt). The player carries them out as he sees fit, or not
        // (AI/RegionCommand.StandingOrders). Empty in an older save and in Theatre Commander.)
        public int StandingFrom;
        public string StandingJob, StandingWhat;
        public GeoPoint? StandingPoint;
        public DateTime StandingAt;
        // ((Rework P9, D: everything carries on) Come into his post at a promotion with its commander and its work: set Automatic
        // by Sim/Career.CarryOn (a topmost node coming in), cleared when he sets it himself (CommandTree.Set) or when its work ends with him its
        // superior (Career.CarriedOnDone). A fleet so marked starts no operation of its own (Sim/AdmiraltyHeld.StartHeld). False in an older save.)
        public bool CarriedOn;
    }

    // (Rework F1) The player's command tree, kept in the campaign state and saved with it (Core/State/CampaignSave writes every
    // field). An older save has none: made at load, everything Manual (by default the player controls everything); so is a new game.
    // ((Rework G9-6) A group sent to follow the player's: which, whose, until when.)
    internal sealed class GroupHelp
    {
        public int HelperId, ForId;
        public DateTime Until;
        // ((Rework P9, G: sometimes, as the story needs) Sent by his superior unasked, as he was clearly outmatched
        // (AI/AlliedWar.HelpLook, Sim/Admiralty.SendUnaskedHelp): its end starts no wait for his own asks (GroupHelpWatch). False in an older
        // save and for help he asked for.)
        public bool Unasked;
    }

    internal sealed class CommandTree
    {
        public readonly List<CommandNode> Nodes = new List<CommandNode>();
        public int NextNodeId = 1;
        // The player's commanders' memory (their tasks: AI/PlayerCommand), apart from the enemy's (CampaignState.AiSides), so nothing that
        // reads an AI side's memory reads it.
        public AI.SideAiState Memory;
        // When the commanders next report (CommandRules.SitrepHours).
        public DateTime NextSitrep;
        // ((Rework F3) Whether the fleets and sectors have been put in (SyncSectors): until then, every task force goes to the sector
        // of its port or place (a new game, an older save's, all at once); after, a new one by its port's Reinforce tick. False in an older
        // save.)
        public bool SectorsBuilt;
        // ((Rework F3-2: settings the player sets himself stay his) The lanes whose escort level the player set himself (by lane key,
        // UI/Strategy/ConvoysViewModel): never changed by a region commander until he hands them back (LetCommanderSetEscort). Empty in an
        // older save.)
        public readonly List<string> EscortsSetByPlayer = new List<string>();
        // ((Rework G9, "G9's question round") The operations AI commanders run on their own (Sim/AdmiraltyHeld). Their own list, never the Admiralty's: nothing that
        // reads the player's orders may see them. Their round's next time, the next id, whose turn it is to look for one, and the code words used.)
        public readonly List<HeldOperation> Held = new List<HeldOperation>();
        public DateTime NextHeldRound;
        public int NextHeldId = 1, HeldTurn, HeldNames;
        // ((Rework G9-6: a superior that sends a captain to help) The group his superior has sent to follow him (Sim/AdmiraltyGroupHelp): one at a time; none asked
        // for again before NoHelpBefore.)
        public GroupHelp Help;
        public DateTime NoHelpBefore;
        // (The last refusal told, so that a repeat of it within the hour isn't told again.)
        public int HelpRefusalTold;
        // ((For a Captain, the ship is added to his task force so that he doesn't get two) The groups of ships delivered for a Captain
        // sailing to join his task force (Sim/AdmiraltyRequests.Reinforcements), merged into it as they meet. An older save has none.)
        public readonly List<int> Reinforcing = new List<int>();
        // ((Rework P9, A) The war around the player in Career below the theatre post (AI/AlliedWar): the allied fleets'
        // starting size and their deliveries. Null in an older save and until P9 first runs.)
        public AI.AlliedWarState Allied;
        // ((P9) A promotion's inherited groups not yet looked at: set as he takes a post over another with the carry-on
        // (Career.SetPlayerNode), cleared at the next commanders' round (Career.CarriedOnDone), which tells him in one line which groups came to
        // him with nothing to carry on. False in an older save.)
        public bool IdleToTell;
        // ((Rework F4) The player's named commanders, at their posts and in the reserve (Sim/Commanders). Empty in an older save: drawn at load.)
        public CommanderStaff Staff = new CommanderStaff();
        // ((Rework M1a: the player holds one node of F's tree, the rest run by AI commanders) The player's post in Career: the node
        // he commands (a task force at Captain, a task group, a sector, a fleet, the Theatre: Sim/Career.LevelOf). 0: none of its own, the whole
        // tree his (Theatre Commander, an older save). Everything outside it runs Automatic whatever its setting (Effective); inside it, F's rules
        // (direct control, release to commander). Set through Sim/Career.SetPlayerNode (M1b's promotions and reliefs, M1c's starts). A post that
        // is gone (its task force sunk) leaves everything to the AI until another is given (Sim/Career.Sync).)
        public int PlayerNodeId;
        // ((Rework F4) The unit catalogue, for a task force's flagship (her displacement) and a carrier group's rank: set by the simulation
        // (CampaignSim); without it, the group's first ship is its flagship. Not saved.)
        [NonSerialized] public Data.IUnitCatalog Catalog;
        [NonSerialized] public bool HumanOnly;

        // (Looked up by id, group and base through indexes made again whenever a node is added or dropped: the AI's turn looks at the tree every
        // step. Not saved.)
        [NonSerialized] private Dictionary<int, CommandNode> _byId, _byMover;
        [NonSerialized] private Dictionary<string, CommandNode> _byBase, _byFleet, _bySector;

        internal void ReplaceSharedRoster(List<CommandNode> nodes, List<CommanderPerson> people)
        {
            Nodes.Clear();
            Nodes.AddRange(nodes);
            _byId = null;
            Staff.People.Clear();
            foreach (var person in people) Staff.Add(person);
        }

        private void Index()
        {
            if (_byId != null)
                return;
            _byId = new Dictionary<int, CommandNode>();
            _byMover = new Dictionary<int, CommandNode>();
            _byBase = new Dictionary<string, CommandNode>();
            _byFleet = new Dictionary<string, CommandNode>();
            _bySector = new Dictionary<string, CommandNode>();
            foreach (CommandNode node in Nodes)
            {
                _byId[node.Id] = node;
                if (node.Level == CommandLevel.TaskForce && node.MoverId != 0)
                    _byMover[node.MoverId] = node;
                if (node.Level == CommandLevel.Base && node.BaseId != null)
                    _byBase[node.BaseId] = node;
                if (node.Level == CommandLevel.Fleet && node.FleetId != null)
                    _byFleet[node.FleetId] = node;
                if (node.Level == CommandLevel.Sector && node.SectorId != null)
                    _bySector[node.SectorId] = node;
            }
        }

        // ((Rework F3) A fleet's node and a sector's, by their campaign.json ids; null when the tree has none.)
        public CommandNode FleetNode(string fleetId)
        {
            Index();
            return fleetId != null && _byFleet.TryGetValue(fleetId, out CommandNode node) ? node : null;
        }

        public CommandNode SectorNode(string sectorId)
        {
            Index();
            return sectorId != null && _bySector.TryGetValue(sectorId, out CommandNode node) ? node : null;
        }

        // ((Rework F3) The fleets in campaign.json's order (their node ids follow it), and a fleet's sectors.)
        public IEnumerable<CommandNode> Fleets => Nodes.Where(n => n.Level == CommandLevel.Fleet);

        public IEnumerable<CommandNode> SectorsOf(CommandNode fleet) => fleet == null ? Enumerable.Empty<CommandNode>() : Children(fleet).Where(n => n.Level == CommandLevel.Sector);

        // ((Rework F3) The sector a node is in (itself for a sector), the fleet (itself for a fleet): null above them or without sectors.)
        public CommandNode SectorOf(CommandNode node) => Up(node, CommandLevel.Sector);

        public CommandNode FleetOf(CommandNode node) => Up(node, CommandLevel.Fleet);

        private CommandNode Up(CommandNode node, CommandLevel level)
        {
            for (int guard = 0; node != null && guard < 64; guard++)
            {
                if (node.Level == level)
                    return node;
                node = Superior(node);
            }
            return null;
        }

        // ((Rework F3: the same cheap raster lookup) The sector node over a place: the baked raster's (CampaignState.Sectors), O(1).
        // Null without sectors.)
        public CommandNode SectorAt(CampaignState state, GeoPoint at) =>
            state?.Sectors?.SectorAt(at) is string id ? SectorNode(id) : null;

        // (A plain loop: Commanders.Tick looks at it every step.)
        public CommandNode Root
        {
            get
            {
                foreach (CommandNode n in Nodes)
                    if (n.Level == CommandLevel.Theatre)
                        return n;
                return null;
            }
        }

        public CommandNode NodeOf(int moverId)
        {
            Index();
            return moverId != 0 && _byMover.TryGetValue(moverId, out CommandNode node) ? node : null;
        }

        public CommandNode NodeOfBase(string baseId)
        {
            Index();
            return baseId != null && _byBase.TryGetValue(baseId, out CommandNode node) ? node : null;
        }

        public CommandNode Node(int id)
        {
            Index();
            return _byId.TryGetValue(id, out CommandNode node) ? node : null;
        }

        public IEnumerable<CommandNode> Children(CommandNode node) => Nodes.Where(n => n.ParentId == node.Id && n != node);

        // ((Rework M1a) The player's post in Career (null: none, Theatre Commander or a post gone), and whether one is held at all: Career.)
        public CommandNode PlayerNode => PlayerNodeId == 0 ? null : Node(PlayerNodeId);

        public bool HasPost => PlayerNodeId != 0;

        // ((Rework M1a: rank → scope: orders only inside the command) Whether a node is inside the player's command: his post or under
        // it. Everything is in Theatre Commander (no post); nothing when his post is gone.)
        public bool Inside(CommandNode node)
        {
            if (!HasPost)
                return true;
            for (int guard = 0; node != null && guard < 64; guard++)
            {
                if (node.Id == PlayerNodeId)
                    return true;
                node = node.ParentId == 0 ? null : Node(node.ParentId);
            }
            return false;
        }

        // ((Rework G9, "they never use your post's groups") A group AI commanders' own operations leave alone: one of the player's post below the theatre.)
        public bool HisPostsOwn(CommandNode node) => node != null && HasPost && PlayerNode?.Level != CommandLevel.Theatre && Inside(node);

        // Its setting as it works: its own, else its parent's as it works, up to the root; the root's Inherit is Manual.
        // ((Rework M1a: everything outside the player's node is run by AI commanders) In Career, a node outside the player's post is
        // Automatic whatever its own setting (kept for later: a promotion that brings it inside finds it as it was); inside it, its own setting,
        // else its parent's, up to his post, which is his (Manual: the player is its commander, never released to another), except the Theatre
        // itself, which keeps Theatre Commander's rules (its own setting).)
        public Automation Effective(CommandNode node)
        {
            if (HumanOnly) return Automation.Manual;
            if (HasPost && !(PlayerNode is CommandNode post && post.Level == CommandLevel.Theatre))
            {
                if (!Inside(node))
                    return Automation.Automatic;
                for (int guard = 0; node != null && guard < 64; guard++)
                {
                    if (node.Id == PlayerNodeId)
                        return Automation.Manual;
                    if (node.Setting != Automation.Inherit)
                        return node.Setting;
                    node = node.ParentId == 0 ? null : Node(node.ParentId);
                }
                return Automation.Manual;
            }
            for (int guard = 0; node != null && guard < 64; guard++)
            {
                if (node.Setting != Automation.Inherit)
                    return node.Setting;
                node = node.ParentId == 0 ? null : Node(node.ParentId);
            }
            return Automation.Manual;
        }

        public bool Automatic(CommandNode node) => node != null && Effective(node) == Automation.Automatic;

        public bool Automatic(int moverId) => Automatic(NodeOf(moverId));

        // Set by the player (the MISSION panel's Manual / Automatic, the Command tab): a detach is over.
        public void Set(CommandNode node, Automation setting)
        {
            if (HumanOnly) return;
            if (node == null)
                return;
            node.Setting = setting;
            node.Detached = false;
            // ((Rework P9, D) His own setting now: no longer carried on from before his post.)
            node.CarriedOn = false;
        }

        // (F3's seam) A command of its own (a fleet, a sector) under `parentId`: it commands what is put under it (Move). Its commander is an AI
        // commander's, not the player's (PlayerIsSuperior).
        public CommandNode AddCommand(CommandLevel level, int parentId, string commander) =>
            level is CommandLevel.Fleet or CommandLevel.Sector ? Add(level, parentId, commander) : null;

        // (F3's seam) A node put under another (a task force given to a sector).
        public void Move(CommandNode node, CommandNode parent)
        {
            if (node != null && parent != null && node != parent && node.Level != CommandLevel.Theatre)
                node.ParentId = parent.Id;
        }

        // Its superior: its parent's node (null: the Theatre's own).
        public CommandNode Superior(CommandNode node) => node == null || node.ParentId == 0 ? null : Node(node.ParentId);

        // (A group in port without a mission is its superior's to use as it pleases, a mission done or impossible goes to the
        // TF's superior; it goes up the tree to the first superior that runs on its own) Who handles it: the first of its
        // superiors, going up, that runs on its own (Automatic: a sector's or fleet's commander), the Theatre (the player) not counted; null
        // when every one up to the player is under his direct control (Manual): the player. In F1 every task force's is the player: the rule
        // shows from F3. ((F3-2a) Only a region (sector) gives a task force its orders (AI/RegionCommand); a fleet's
        // commander never does: a group under a region under the player's direct control, in an Automatic fleet, would wait forever. So its
        // region's commander when that runs on its own (its own setting or its fleet's), else the player.)
        // ((Rework M1a) In Career: a node under the player's post is his to handle when no Automatic sector stands between them (his post is
        // his: a task group's task forces tell him); one outside it never tells him: its sector's commander, else (no sector over it) the
        // Theatre's, who gives it nothing (it waits on its free hand).)
        public CommandNode HandlerOf(CommandNode node)
        {
            CommandNode up = Superior(node);
            for (int depth = 0; up != null && up.Level != CommandLevel.Theatre && depth < 64; depth++, up = Superior(up))
            {
                if (HasPost && up.Id == PlayerNodeId)
                    return null;
                if (up.Level == CommandLevel.Sector)
                    return Automatic(up) ? up : null;
            }
            return HasPost && !Inside(node) ? Root : null;
        }

        public bool PlayerIsSuperior(CommandNode node) => HandlerOf(node) == null;

        // (One of the player's task forces under his direct control (Manual), not a convoy: its orders' ends are told to him as
        // the "needs orders" stop (Sim/Missions.OrderOver, Logistics).)
        public static bool DirectlyCommanded(CampaignState state, TaskForce group) =>
            group != null && state.IsPlayerSide(group.SideId) && group.Convoy == null && state.Command?.Automatic(group.Id) != true;

        // (The base screen's sortie doesn't detach; a free hand handed over in port was sent straight back in)
        // One of the player's groups under a commander sortied from the base screen: a reserve made active, its free hand from where it sails,
        // not its port to go back to.
        public void Sortied(CampaignState state, int moverId)
        {
            CommandNode node = NodeOf(moverId);
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == moverId);
            if (node == null || group == null || !Automatic(node) || !node.FreeHand)
                return;
            node.HomePortId = null;
            node.HandedOverAt = group.PortId != null && state.Base(group.PortId) is Data.BaseDefinition port ? state.Position(port) : group.Position;
        }

        private CommandNode Add(CommandLevel level, int parentId, string commander, int moverId = 0, string baseId = null)
        {
            var node = new CommandNode { Id = NextNodeId++, Level = level, ParentId = parentId, Commander = commander, MoverId = moverId, BaseId = baseId };
            Nodes.Add(node);
            _byId = null;
            return node;
        }

        // The tree made to fit the side as it is now: the Theatre; a node for each of its task forces (not convoys) and bases, new ones under
        // the Theatre with no setting of their own (they inherit); task forces gone, sunk or merged away, dropped, a base lost kept (Lost) for when it is retaken (an F3 sector's children
        // move up to its parent, not dropped). A commander's title follows its group's name. Then the hand-overs: a node newly automatic
        // takes its group's mission as its work (HandOver); one newly manual drops its commander's task (the group holds its course).
        public void Sync(CampaignState state)
        {
            string side = state.PlayerSideId;
            if (side == null)
                return;
            CommandNode root = Root ?? Add(CommandLevel.Theatre, 0, "Theatre");
            // ((Rework M1a) In Career the Theatre is the player's only when it is his post.)
            root.Commander = !HasPost || PlayerNodeId == root.Id ? "Theatre (you)" : "Theatre";
            var groups = state.TaskForces.Where(t => t.SideId == side && t.Convoy == null).ToDictionary(t => t.Id);
            var bases = new HashSet<string>(state.BaseOwner.Where(o => o.Value == side).Select(o => o.Key));
            foreach (CommandNode gone in Nodes.Where(n => n.Level == CommandLevel.TaskForce && !groups.ContainsKey(n.MoverId)).ToList())
                Remove(gone);
            // ((Rework F3) The task forces new to the tree, placed in their sectors below.)
            var added = new List<CommandNode>();
            foreach (TaskForce group in groups.Values)
            {
                CommandNode node = NodeOf(group.Id);
                if (node == null)
                    added.Add(node = Add(CommandLevel.TaskForce, root.Id, group.Name, moverId: group.Id));
                node.Commander = group.Name;
            }
            // (A base's node is kept by its id when the base is lost (Lost), its settings with it for when it is retaken.)
            foreach (CommandNode held in Nodes.Where(n => n.Level == CommandLevel.Base))
                held.Lost = !bases.Contains(held.BaseId);
            foreach (string id in bases.OrderBy(b => b, StringComparer.Ordinal))
                if (NodeOfBase(id) == null)
                    Add(CommandLevel.Base, root.Id, state.Base(id)?.name ?? id, baseId: id);
            SyncSectors(state, root, groups, added);
            // ((Rework M1a) The player's post in Career: given if he has none yet (a new Career game until M1c's starts), its task groups
            // kept to their task forces; before the hand-overs below, so that what is outside it is handed to its commanders at once.)
            Sim.Career.Sync(state);
            PassSteeringDown();
            foreach (CommandNode node in Nodes.Where(n => n.Level == CommandLevel.TaskForce).ToList())
            {
                bool automatic = Automatic(node);
                if (automatic && !node.WasAutomatic && groups.TryGetValue(node.MoverId, out TaskForce group))
                    HandOver(node, group);
                else if (!automatic && node.WasAutomatic)
                    TakeBack(node);
                node.WasAutomatic = automatic;
            }
            // ((Rework F2) A base's commander runs while the base is ours and its node automatic. Taken back, it plans nothing more: the flights
            // it has up come home, the player's again once landed (aircraft back to command on landing, the other way round too).
            // ((1.0.3, A2) Recalled at once, no longer flying their missions out: AI/BaseCommand.DropUncommanded, at the next step.)
            foreach (CommandNode node in Nodes.Where(n => n.Level == CommandLevel.Base))
            {
                bool automatic = Automatic(node) && !node.Lost;
                if (automatic && !node.WasAutomatic)
                {
                    // ((F2a) Its losses counted from when its commander takes it.)
                    node.Doing = null;
                    node.FighterIds.Clear();
                    node.FightersLost = 0;
                    node.HalfLostTold = false;
                    // ((1.0.5, B4) Its commander's low-stock raise from an earlier time on Automatic forgotten.)
                    node.RaisedForStock = false;
                }
                node.WasAutomatic = automatic;
            }
            // ((Rework F4) Every node its named commander: drawn, from the reserve, replaced, sent to the reserve when its group is gone.)
            Sim.Commanders.Sync(state);
        }

        // (Sync ran every step from the AI's turn, some 25-40 KB of LINQ for a tree that changes only when a group, a
        // base or a setting does.) The step's Sync (CampaignAI.UpdateCommand): run only when what it reads has changed since the last (Stamp), and
        // at least every FullSyncMinutes of game time whatever (for anything Stamp might miss); otherwise only its parts that go by the clock
        // (Commanders.Tick: a post's choice past the hour, objectives held). Every other caller (load, the panels, a post given) runs Sync
        // itself. True when it ran. (Not saved: a loaded tree syncs at its first step.)
        public const double FullSyncMinutes = 30;
        [NonSerialized] private long _stamp;
        [NonSerialized] private bool _stamped;
        [NonSerialized] private DateTime _fullSyncDue;

        public bool SyncIfChanged(CampaignState state)
        {
            if (_stamped && state.Now < _fullSyncDue && Stamp(state) == _stamp)
            {
                Sim.Commanders.Tick(state);
                return false;
            }
            Sync(state);
            _stamp = Stamp(state);
            _stamped = true;
            _fullSyncDue = state.Now.AddMinutes(FullSyncMinutes);
            return true;
        }

        // (M05) A hash of everything Sync, Career.Sync, PassSteeringDown and Commanders.Sync read, in plain loops (no allocation): the player's
        // side and post, Career mode and a pending start; every node's place, setting, flags, commander, flagship and steering; the side's task
        // forces (convoy or not, name, ships, air wings); the bases it holds; every commander's status, post and career. Strings by identity
        // (Sync copies them, so a copy keeps it; a new one only syncs once more). Read after a sync, so the next step compares with Sync's own
        // result.
        internal long Stamp(CampaignState state)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                void Mix(long v) => h = (h ^ v) * 1099511628211L;
                long Id(object o) => o == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
                string side = state.PlayerSideId;
                Mix(Id(side));
                Mix(PlayerNodeId);
                Mix(NextNodeId);
                Mix(SectorsBuilt ? 1 : 0);
                Mix((long)state.Mode);
                Mix(state.CareerStartPending ? 1 : 0);
                Mix(Nodes.Count);
                for (int i = 0; i < Nodes.Count; i++)
                {
                    CommandNode n = Nodes[i];
                    Mix(n.Id);
                    Mix(n.ParentId);
                    Mix((long)n.Level);
                    Mix((long)n.Setting);
                    Mix((n.Detached ? 1 : 0) | (n.Lost ? 2 : 0) | (n.WasAutomatic ? 4 : 0) | (n.Reinforce ? 8 : 0));
                    Mix(n.PersonId);
                    Mix(n.FlagshipHullId);
                    Mix(Id(n.Commander));
                    for (int k = 0; k < n.Locked.Count; k++)
                        Mix(Id(n.Locked[k]));
                    Mix(n.Locked.Count);
                    for (int k = 0; k < n.Given.Count; k++)
                        Mix(Id(n.Given[k]));
                    Mix(n.Given.Count);
                    for (int k = 0; k < n.SetByCommander.Count; k++)
                        Mix(Id(n.SetByCommander[k]));
                    Mix(n.SetByCommander.Count);
                    Steering s = n.Steering;
                    if (s == null)
                        Mix(-1);
                    else
                    {
                        Mix((long)s.Stance);
                        Mix((long)s.CallMe);
                        Mix(s.Priorities?.Count ?? -1);
                        if (s.Priorities != null)
                            for (int k = 0; k < s.Priorities.Count; k++)
                                Mix((long)s.Priorities[k]);
                    }
                }
                List<TaskForce> taskForces = state.TaskForces;
                for (int i = 0; i < taskForces.Count; i++)
                {
                    TaskForce t = taskForces[i];
                    if (t.SideId != side)
                        continue;
                    Mix(t.Id);
                    Mix(t.Convoy == null ? 1 : 2);
                    Mix(Id(t.Name));
                    Mix(t.Ships.Count);
                    for (int k = 0; k < t.Ships.Count; k++)
                        Mix(t.Ships[k].Id * 2L + (t.Ships[k].Wing != null ? 1 : 0));
                }
                long held = 0;
                int count = 0;
                foreach (KeyValuePair<string, string> owner in state.BaseOwner)
                    if (owner.Value == side)
                    {
                        held += Id(owner.Key) * 2654435761L + 1;
                        count++;
                    }
                Mix(held);
                Mix(count);
                if (Staff != null)
                {
                    Mix(Staff.People.Count);
                    Mix(Staff.Replacements.Count);
                    for (int i = 0; i < Staff.People.Count; i++)
                    {
                        CommanderPerson p = Staff.People[i];
                        Mix(p.Id);
                        Mix((long)p.Status);
                        Mix(p.NodeId);
                        Mix(Id(p.Post));
                        Mix(Id(p.RankKey));
                        Mix(p.Career.Count);
                    }
                    for (int i = 0; i < Staff.Replacements.Count; i++)
                    {
                        Mix(Staff.Replacements[i].NodeId);
                        Mix(Staff.Replacements[i].Candidates.Count);
                    }
                }
                return h;
            }
        }

        // ((Rework F3: fleets as predefined sets of sectors, everything under direct control by default, a TF starts in its
        // home port's sector and new ships join the delivery port's sector (Reinforce tick), only task forces are reassignable (bases stay))
        // The fleets and sectors fitted to campaign.json and the baked sectors (nothing without them):
        // - a node for each fleet under the Theatre and each sector under its fleet, made with no setting of their own (Inherit: the Theatre's,
        //   Manual, so everything stays under the player's direct control; an older save's inserted so, its nodes' own settings kept); their
        //   titles follow campaign.json (F4 gives named commanders); one whose id campaign.json no longer has dropped, its children up;
        // - every base under the sector of its place, always (fixed: its sector never changes, lost or held);
        // - the task forces: the first time (a new game, an older save) every one to its home sector (its port's, or its place's at sea); after,
        //   only those new to the tree (a ship delivered, a group formed), to their home sector when its Reinforce tick is on, else to the
        //   Theatre. A task force already placed stays where it was put (AssignToSector moves it).)
        private void SyncSectors(CampaignState state, CommandNode root, Dictionary<int, TaskForce> groups, List<CommandNode> added)
        {
            List<Data.SectorDefinition> sectors = state.Definition?.sectors;
            // ((Rework F3b) The player's side's fleets only: the enemy's (campaign.json's fleets of its side) feed its supply chain,
            // its AI keeps one commander. A sector's fleet is the player's side's (SectorDefinition.FleetOf).)
            List<Data.FleetDefinition> fleets = state.Definition?.FleetsOf(state.PlayerSideId).ToList();
            if (state.Sectors == null || sectors == null || sectors.Count == 0 || fleets == null || fleets.Count == 0
                || sectors.Any(s => s.FleetOf(state.PlayerSideId) == null))
                return;
            foreach (CommandNode gone in Nodes.Where(n => n.Level == CommandLevel.Sector && sectors.All(s => s.id != n.SectorId)
                                                          || n.Level == CommandLevel.Fleet && fleets.All(f => f.id != n.FleetId)).ToList())
                Remove(gone);
            foreach (Data.FleetDefinition fleet in fleets)
            {
                CommandNode node = FleetNode(fleet.id);
                if (node == null)
                {
                    node = AddCommand(CommandLevel.Fleet, root.Id, fleet.name);
                    node.FleetId = fleet.id;
                    _byId = null;
                }
                node.Commander = fleet.name;
                node.ParentId = root.Id;
            }
            foreach (Data.SectorDefinition sector in sectors)
            {
                CommandNode fleet = FleetNode(sector.FleetOf(state.PlayerSideId));
                CommandNode node = SectorNode(sector.id);
                if (node == null)
                {
                    node = AddCommand(CommandLevel.Sector, fleet.Id, sector.name);
                    node.SectorId = sector.id;
                    _byId = null;
                }
                node.FleetId = fleet.FleetId;
                node.Commander = sector.name;
                node.ParentId = fleet.Id;
            }
            foreach (CommandNode node in Nodes.Where(n => n.Level == CommandLevel.Base).ToList())
                if (state.Base(node.BaseId) is Data.BaseDefinition b && SectorAt(state, state.Position(b)) is CommandNode home)
                    node.ParentId = home.Id;
            foreach (CommandNode node in (SectorsBuilt ? added : Nodes.Where(n => n.Level == CommandLevel.TaskForce).ToList()))
            {
                CommandNode home = groups.TryGetValue(node.MoverId, out TaskForce group) ? HomeSector(state, group) : null;
                node.ParentId = home != null && (!SectorsBuilt || home.Reinforce) ? home.Id : root.Id;
            }
            SectorsBuilt = true;
        }

        // ((Rework F3: a TF starts in its home port's sector (or the sector at its position when at sea)) A task force's home sector:
        // its port's in port, else its place's.)
        public CommandNode HomeSector(CampaignState state, TaskForce group)
        {
            if (group == null)
                return null;
            GeoPoint at = !group.AtSea && group.PortId != null && state.Base(group.PortId) is Data.BaseDefinition port ? state.Position(port) : group.Position;
            return SectorAt(state, at);
        }

        // ((Rework F3: only task forces are reassignable (bases stay); the fleet commander assigns task forces to its
        // sectors) One of the player's task forces put under another sector (`sectorId`; null: the Theatre, his own), by the player (the
        // Command tab, the right-click menu) or a fleet commander (F3-2). Its setting, steering and work go with it: only who commands it changes
        // (who handles its "needs orders", HandlerOf). Null when done, else why not.)
        public string AssignToSector(CampaignState state, int moverId, string sectorId)
        {
            CommandNode node = NodeOf(moverId);
            if (node == null)
                return "Only task forces can be assigned to a sector (bases stay in theirs).";
            CommandNode target = sectorId == null ? Root : SectorNode(sectorId);
            if (target == null)
                return $"No sector \"{sectorId}\".";
            if (node.ParentId == target.Id)
                return null;
            // ((Rework G9) In Career, one outside the player's post moves without a word to him: it answers to its own superior.)
            bool told = Inside(node);
            node.ParentId = target.Id;
            // ((Rework F3-2: at most one move per TF per 12 h) When, for the fleet commanders' rule; and work its old region gave it
            // let go (Release), its new superior to task it.)
            node.ReassignedAt = state.Now;
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == moverId);
            Release(state, node, group);
            if (group != null && told)
                state.Tell(group.SideId, target.Level == CommandLevel.Theatre ? $"{group.Name} is under the theatre's command now (yours)."
                        : $"{group.Name} is assigned to {target.Commander} ({FleetOf(target)?.Commander ?? "its fleet"}).", MessageKind.Fleet, MessageLevel.Routine,
                    group.Position, group.Id);
            return null;
        }

        // ((Rework M1a: a new Task group level under a sector (2-3 TFs, Career only)) A task group formed in Career from 2-3 of the
        // player's side's task forces in one sector (`moverIds`), named `name`, under that sector; their nodes move under it, their settings and
        // work with them. For the player's post at Rear Admiral (lower half) (Sim/Career.SetPlayerNode; M1b's promotions form it). Null when
        // formed (`group` the new node), else why not.
        public string FormTaskGroup(CampaignState state, IList<int> moverIds, string name, out CommandNode group)
        {
            group = null;
            if (state.Mode != CampaignMode.Career)
                return "Task groups exist only in Career.";
            List<CommandNode> members = (moverIds ?? new List<int>()).Distinct().Select(NodeOf).ToList();
            if (members.Count < Sim.Career.TaskGroupLeast || members.Count > Sim.Career.TaskGroupMost)
                return $"A task group has {Sim.Career.TaskGroupLeast} to {Sim.Career.TaskGroupMost} task forces.";
            if (members.Any(m => m == null))
                return "Only task forces of ours can form a task group.";
            CommandNode sector = SectorOf(members[0]);
            if (sector == null || members.Any(m => SectorOf(m) != sector))
                return "A task group's task forces are in one sector.";
            group = Add(CommandLevel.TaskGroup, sector.Id, name ?? $"Task group {members[0].Commander}");
            foreach (CommandNode member in members)
                member.ParentId = group.Id;
            return null;
        }

        // ((M1a) Where a group formed from `from`'s ships goes (a split at sea, a new group in port): under `from`'s
        // superior, except a task group already of Sim/Career.TaskGroupMost task forces: then under that group's sector (a task group never grows
        // past 3).)
        public int ParentForNew(CommandNode from)
        {
            CommandNode parent = Superior(from);
            if (parent?.Level == CommandLevel.TaskGroup && Children(parent).Count(n => n.Level == CommandLevel.TaskForce) >= Sim.Career.TaskGroupMost)
                return parent.ParentId;
            return from.ParentId;
        }

        // ((Rework M1a) A task group broken up (a promotion or relief moving the player off it, M1b): its task forces back under its sector.)
        public void Disband(CommandNode group)
        {
            if (group?.Level == CommandLevel.TaskGroup)
                Remove(group);
        }

        // ((Rework F2) The node whose commander flies `flight`: a base's (its squadron's field) or a carrier task force's (her group), from the
        // commanders' air task that drives it (CommandTree.Memory); null for one of the player's own, or the enemy's.)
        public CommandNode NodeOfFlight(CampaignState state, Flight flight)
        {
            if (flight == null || !(Memory?.Tasks.FirstOrDefault(t => t is AI.AirMissionTask && t.MoverId == flight.Id && flight.Id != 0) is AI.AirMissionTask task))
                return null;
            return NodeOfTask(state, task);
        }

        // ((Rework F2) The node whose commander planned an air mission: its carrier's task force's, or its squadron's base's.)
        public CommandNode NodeOfTask(CampaignState state, AI.AirMissionTask task)
        {
            if (task.CarrierHullId != 0)
                return state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == task.CarrierHullId)) is TaskForce group ? NodeOf(group.Id) : null;
            return state.Squadron(task.SquadronId) is Squadron squadron ? NodeOfBase(squadron.BaseId) : null;
        }

        // ((Rework F2) Whether one of the player's commanders flies it.)
        public bool Flies(int flightId) => !HumanOnly && flightId != 0 && Memory?.Tasks.Any(t => t is AI.AirMissionTask && t.MoverId == flightId) == true;

        // A node gone: its own children (F3) to its parent, its commander's task dropped.
        private void Remove(CommandNode node)
        {
            foreach (CommandNode child in Children(node).ToList())
                child.ParentId = node.ParentId;
            Memory?.Tasks.RemoveAll(t => node.MoverId != 0 && t.MoverId == node.MoverId);
            Nodes.Remove(node);
            _byId = null;
        }

        // (The TF commander inside the player's mission or Free hand) Its commander takes over: the group's mission, a copy, is
        // its work; with none, a free hand round where it is now.
        public static void HandOver(CommandNode node, TaskForce group)
        {
            node.NeedsOrders = false;
            node.AwaitsSuperior = false;
            node.Refitting = false;
            node.Doing = null;
            node.HomePortId = null;
            node.TaskedBy = 0;
            node.Job = null;
            // (Back on Automatic, the player's work fresh: no hold-off from a sortie refused before.)
            node.SortieFailedAt = default;
            (node.BrokeOffAt, node.BrokeOffPoint, node.BrokeOffEnemy) = (default, null, 0);
            if (group.Mission != null)
            {
                node.Work = CommandRules.Copy(group.Mission);
                node.FreeHand = false;
                node.HandedOverAt = null;
            }
            else
            {
                node.Work = null;
                node.FreeHand = true;
                node.HandedOverAt = group.Position;
                node.HomePortId = group.AtSea ? null : group.PortId;
            }
        }

        // The player takes it back: its commander's task dropped, its work forgotten. The group keeps the course it is on (a chase's last aim,
        // its way to port): the player gives it the next.
        private void TakeBack(CommandNode node)
        {
            Memory?.Tasks.RemoveAll(t => t.MoverId == node.MoverId);
            // ((1.0.5, A1) Its commander's reports forgotten with it: handed back later, it tells them anew.)
            node.Reported.Clear();
            node.Cautions.Clear();
            node.Ranges.Clear();
            node.Work = null;
            node.FreeHand = false;
            node.HandedOverAt = null;
            node.HomePortId = null;
            node.NeedsOrders = false;
            node.AwaitsSuperior = false;
            node.Refitting = false;
            node.Doing = null;
            node.TaskedBy = 0;
            node.Job = null;
            (node.BrokeOffAt, node.BrokeOffPoint, node.BrokeOffEnemy) = (default, null, 0);
        }

        // ((Rework F3-2) Work a region commander gave it (TaskedBy) let go: its mission dropped (route too), a free hand where it is (in
        // port: that port its home), waiting for its superior's next orders unless the player is its superior. Nothing for the player's own
        // missions (TaskedBy 0), nor for a group not run by its commander.)
        public void Release(CampaignState state, CommandNode node, TaskForce group)
        {
            if (node == null || node.TaskedBy == 0 || group == null || !Automatic(node))
                return;
            node.TaskedBy = 0;
            node.Job = null;
            node.Work = null;
            node.SortieFailedAt = default;
            node.FreeHand = true;
            node.HandedOverAt = group.Position;
            node.HomePortId = group.AtSea ? null : group.PortId;
            node.AwaitsSuperior = !PlayerIsSuperior(node);
            group.Mission = null;
            group.Route.Clear();
            group.DestinationPortId = null;
        }

        // --- Steering passed down (Rework F3-2) ---------------------------------------------------------------------

        // (Sector stance, priorities and Call me pass down unless set below; player-set ones are locked as in F2, Let
        // the commander set it) The player sets one of a node's steering keys himself (the MISSION panel, the base's Command tab, the
        // Admiralty's Command tab): his, kept whatever is set above, until he hands it back.
        // ((Rework F3-2b) A steering choice made by the player in the Admiralty's Command tab (a fleet's or sector's): set, his (locked), and
        // passed down at once.)
        public void PlayerSets(CommandNode node, string key, Action<Steering> change)
        {
            if (node == null)
                return;
            change(node.Steering);
            PlayerSteers(node, key);
            PassSteeringDown();
        }

        // ((Rework F3-2b: a Command tab grouped by fleet and sector) The Admiralty Command tab's lines in the tree's order, with their
        // depth (its indent, CommandRules.IndentPx a level): each fleet (campaign.json's order), its sectors under it, each sector's task forces (by
        // name) then its bases; then the Theatre's own group (task forces given to no sector, and everything in a campaign without sectors),
        // when it has any. A fleet or sector (or the Theatre's group) in `folded` shows its own line only.)
        public List<(CommandNode Node, int Depth)> Lines(CampaignState state, ICollection<int> folded)
        {
            var lines = new List<(CommandNode, int)>();
            if (Root == null)
                return lines;
            var groups = new HashSet<int>(state.TaskForces.Select(t => t.Id));
            ILookup<int, CommandNode> below = Nodes.ToLookup(n => n.ParentId);
            IEnumerable<CommandNode> Units(CommandNode above) => UnitsUnder(below, groups, above);
            foreach (CommandNode fleet in Fleets.OrderBy(f => f.Id))
            {
                lines.Add((fleet, 0));
                if (folded.Contains(fleet.Id))
                    continue;
                foreach (CommandNode sector in below[fleet.Id].Where(n => n.Level == CommandLevel.Sector).OrderBy(s => s.Id))
                {
                    lines.Add((sector, 1));
                    if (!folded.Contains(sector.Id))
                        lines.AddRange(Units(sector).Select(n => (n, 2)));
                }
            }
            List<CommandNode> own = Units(Root).ToList();
            if (own.Count > 0)
            {
                lines.Add((Root, 0));
                if (!folded.Contains(Root.Id))
                    lines.AddRange(own.Select(n => (n, 1)));
            }
            return lines;
        }

        // ((Rework F5) Lines' units, shared with the organigram (Sim/Organigram): the task forces of ours still afloat directly under `above` (by
        // name), then its bases still held. `below` the tree by parent, `groups` the task forces' ids now.)
        // ((Rework M1a) A task group's task forces listed with its sector's own (the group has no line of its own until the Career screens, M1d).)
        // ((Rework G6) So are the task forces under a Captain's task-force post: a ship he asked for or was lent, her own group.)
        public static IEnumerable<CommandNode> UnitsUnder(ILookup<int, CommandNode> below, ICollection<int> groups, CommandNode above) => below[above.Id]
            .SelectMany(n => n.Level == CommandLevel.TaskGroup && n != above ? below[n.Id].Where(c => c != n)
                : n.Level == CommandLevel.TaskForce && n != above ? new[] { n }.Concat(below[n.Id].Where(c => c != n && c.Level == CommandLevel.TaskForce)) : new[] { n })
            .Where(n => n != above && (n.Level == CommandLevel.TaskForce && groups.Contains(n.MoverId) || n.Level == CommandLevel.Base && !n.Lost))
            .OrderBy(n => n.Level == CommandLevel.Base ? 1 : 0).ThenBy(n => n.Commander, StringComparer.OrdinalIgnoreCase);

        public static void PlayerSteers(CommandNode node, string key)
        {
            if (node == null || !CommandRules.SteeringKeys.Contains(key))
                return;
            if (!node.Locked.Contains(key))
                node.Locked.Add(key);
            node.Given.Remove(key);
            node.SetByCommander.Remove(key);
        }

        // ("Let the commander set it") One handed back: what is set above it again from the next step (PassSteeringDown), else its commander's.
        public void LetCommanderSteer(CommandNode node, string key)
        {
            node?.Locked.Remove(key);
            PassSteeringDown();
        }

        // Whether a node passes `key` down: set by the player there, passed to it from above, or set by its superior commander. (A node with none
        // of these passes nothing: what is below keeps its own values; so a new game's tree, everything at its defaults, changes nothing.)
        public static bool Sets(CommandNode node, string key) => node.Locked.Contains(key) || node.Given.Contains(key) || node.SetByCommander.Contains(key);

        // Each step (Sync) and after a fleet commander's round: from each fleet down to its regions, and from each region down to its task forces
        // and bases, every key the node above sets copied into those below that the player hasn't set himself (Given); a key no longer set above
        // stays as it is below (no longer Given). The Theatre passes nothing (its steering is no commander's). Only stance, priorities and
        // Call me for; limits and carrier escorts are each group's own.
        public void PassSteeringDown()
        {
            ILookup<int, CommandNode> below = Nodes.ToLookup(n => n.ParentId);
            void Down(CommandNode above, int depth)
            {
                if (depth > 8)
                    return;
                foreach (CommandNode node in below[above.Id])
                {
                    if (node == above)
                        continue;
                    foreach (string key in CommandRules.SteeringKeys)
                    {
                        if (node.Locked.Contains(key))
                        {
                            node.Given.Remove(key);
                            continue;
                        }
                        if (!Sets(above, key))
                        {
                            node.Given.Remove(key);
                            continue;
                        }
                        CommandRules.CopyKey(above.Steering, node.Steering, key);
                        if (!node.Given.Contains(key))
                            node.Given.Add(key);
                        node.SetByCommander.Remove(key);
                    }
                    Down(node, depth + 1);
                }
            }
            // ((F3-2a) A fleet under the player's direct control sets no region's stance: what its commander set stays as
            // it is but is no longer passed down.)
            foreach (CommandNode fleet in Fleets.Where(f => !Automatic(f)))
                foreach (CommandNode region in below[fleet.Id])
                    region.SetByCommander.Remove(CommandRules.StanceKey);
            foreach (CommandNode fleet in Fleets.ToList())
                Down(fleet, 0);
        }

        // Whose a node's `key` is, for the panels: "Set by you", "From <above>" or "Its commander's".
        public string SteeringOwner(CommandNode node, string key) =>
            node.Locked.Contains(key) ? "Set by you" : node.Given.Contains(key) ? $"From {Superior(node)?.Commander ?? "above"}"
            : node.SetByCommander.Contains(key) ? $"Set by {Superior(node)?.Commander ?? "its superior"}" : "Its commander's";

        // ((Rework F3-2) A lane's escort level set by the player himself (the Convoys panel): his, never changed by a region commander
        // until handed back.)
        public void PlayerSetsEscort(string laneKey)
        {
            if (laneKey != null && !EscortsSetByPlayer.Contains(laneKey))
                EscortsSetByPlayer.Add(laneKey);
        }

        public void LetCommanderSetEscort(string laneKey) => EscortsSetByPlayer.Remove(laneKey);

        // (The detach rule) A direct order from the player to one of his task forces under a commander (the MISSION panel's missions, the
        // right-click menus, a course on the map: the UI's calls, never the commander's own orders): it is the player's now (Manual,
        // Detached; the commander's task dropped), told. False when it was his already.
        public bool Detach(CampaignState state, int moverId)
        {
            // ((Rework F2) A flight one of his commanders flies (a base's, a carrier's: AI/BaseCommand): its commander's mission dropped, the
            // flight his now; once landed its aircraft are its commander's again.)
            if (Flies(moverId) && state.Flights.FirstOrDefault(f => f.Id == moverId) is Flight flown)
            {
                Memory.Tasks.RemoveAll(t => t is AI.AirMissionTask && t.MoverId == moverId);
                state.Tell(flown.SideId, $"{flown.Name} is under your direct control now; its aircraft go back to their commander once landed.", MessageKind.Air,
                    MessageLevel.Routine, flown.Position, flown.Id);
                return true;
            }
            CommandNode node = NodeOf(moverId);
            if (node == null || !Automatic(node))
                return false;
            node.Before = node.Setting;
            node.Setting = Automation.Manual;
            node.Detached = true;
            TakeBack(node);
            node.WasAutomatic = false;
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == moverId);
            if (group != null)
                state.Tell(group.SideId, $"{group.Name} is under your direct control now (Release to commander, in its MISSION panel, gives it back).", MessageKind.Fleet,
                    MessageLevel.Routine, group.Position, group.Id);
            return true;
        }

        // "Return to automatic": its setting before the detach back, Automatic if that isn't (its parent's turned Manual since); its commander
        // takes over at the next look (Sync).
        public void ReturnToAutomatic(CommandNode node)
        {
            if (HumanOnly) return;
            if (node == null)
                return;
            node.Setting = node.Detached ? node.Before : Automation.Automatic;
            node.Detached = false;
            if (!Automatic(node))
                node.Setting = Automation.Automatic;
        }

        // (New groups from a split inherit the parent's node settings) A group formed from another's ships (split at sea, formed in
        // port): its node made now with the other's parent, setting and steering. (A merge keeps the receiving group's: the other's node goes
        // with its group, Sync.)
        public void Inherit(CampaignState state, int fromId, int newId)
        {
            CommandNode from = NodeOf(fromId);
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == newId);
            if (from == null || group == null || NodeOf(newId) != null)
                return;
            CommandNode node = Add(CommandLevel.TaskForce, ParentForNew(from), group.Name, moverId: newId);
            node.Setting = from.Setting;
            node.Steering = from.Steering.Copy();
        }
    }

    // (Rework F1) The commanders' rules and numbers, pure: the stances' odds and reach, the priorities' weights, the limits.
    internal static class CommandRules
    {
        // The odds each stance accepts: its strength at least this share of the enemy's (Hold: the side AI's InterceptShare).
        public const double AttackOdds = 0.6, HoldOdds = 0.8, DefendOdds = 1.2;
        // How far a task force reacts: Attack 300 nm, Hold 100 nm; Defend not settled: Hold's (the conservative choice).
        public const double AttackReachNm = 300, HoldReachNm = 100, DefendReachNm = 100;
        // A pursuit stops this far past its border (its mission's area, its free hand), then it returns.
        public const double PursuitNm = 100;
        // (F1) A free hand works within this of where it was handed over (sectors replace it in F3).
        public const double FreeHandNm = 300;
        // Limits: a carrier kept this far from known enemy surface groups; N escorts kept on her.
        public const double CarrierStandOffNm = 150;
        public const int DefaultCarrierEscorts = 3;
        // (F1 brief) Each automatic task force's sitrep line in the feed.
        public const double SitrepHours = 6;
        // The ranked priorities' weights: the first ×2, the second ×1.5, the rest ×1.
        public const double FirstWeight = 2, SecondWeight = 1.5;
        // ((Rework F3-2: a daily points cap, default 10, the player's setting per region) A region's escort cap to begin with, and
        // the step and the most of the player's setting.)
        public const int DefaultEscortCap = 10, EscortCapStep = 1, MostEscortCap = 50;
        // ((Rework F3-2b) The Command tab's indent a level of the tree (CommandTree.Lines' depth), in pixels.)
        public const double IndentPx = 18;
        // ((Rework F3-2) The steering a fleet's or region's commander passes down (CommandTree.PassSteeringDown), by key.)
        public const string StanceKey = "stance", PrioritiesKey = "priorities", CallMeKey = "callme";
        public static readonly string[] SteeringKeys = { StanceKey, PrioritiesKey, CallMeKey };

        public static void CopyKey(Steering from, Steering to, string key)
        {
            switch (key)
            {
                case StanceKey:
                    to.Stance = from.Stance;
                    break;
                case PrioritiesKey:
                    to.Priorities = from.Priorities?.ToList();
                    break;
                case CallMeKey:
                    to.CallMe = from.CallMe;
                    break;
            }
        }

        public static string DescribeKey(string key) => key switch
        {
            StanceKey => "Stance",
            PrioritiesKey => "Priorities",
            _ => "Call me for",
        };

        // ((1.0.1 package 5, item 20: count what joins, never below even) The odds a commander of his side takes an enemy on at:
        // never under even (EvenOdds), Defend's 1.2 kept (RawOdds: the stance's own, read only by a test world's CampaignState.OldCommandOdds).
        // AttackOdds and HoldOdds still set which stance a fleet gives a sector by strength (RegionCommand), not the odds it fights at.)
        public const double EvenOdds = 1.0;

        public static double Odds(Stance stance) => Math.Max(EvenOdds, RawOdds(stance));

        public static double RawOdds(Stance stance) => stance switch
        {
            Stance.Attack => AttackOdds,
            Stance.Defend => DefendOdds,
            _ => HoldOdds,
        };

        public static double ReachNm(Stance stance) => stance switch
        {
            Stance.Attack => AttackReachNm,
            Stance.Defend => DefendReachNm,
            _ => HoldReachNm,
        };

        // Whether a group of `own` strength takes on an enemy of `enemy` under `stance`.
        public static bool Accepts(Stance stance, double own, double enemy) => own >= enemy * Odds(stance);

        // A category's weight in `ranked` (the first ×2, the second ×1.5, else ×1; not listed: ×1).
        public static double Weight(IReadOnlyList<CommandPriority> ranked, CommandPriority category)
        {
            int at = ranked == null ? -1 : ranked.ToList().IndexOf(category);
            return at == 0 ? FirstWeight : at == 1 ? SecondWeight : 1;
        }

        // (The "don't go past" area the map draws dashed for `mover`: one of the player's task forces with a limit of 3 corners or
        // more (UI/Map/WaypointLayer.ShowLimit); null for anything else.)
        public static List<GeoPoint> LimitOf(CampaignState state, Mover mover) =>
            mover is TaskForce group && state.IsPlayerSide(group.SideId) && state.Command?.NodeOf(group.Id)?.Steering?.Limit is List<GeoPoint> limit
            && limit.Count >= Sim.DrawnAreas.MinCorners ? limit : null;

        // A mission put away (CommandNode.Work), as the player gave it: what it is, where, round what, after whom.
        public static GroupMission Copy(GroupMission m) => m == null ? null : new GroupMission
        {
            Kind = m.Kind, Point = m.Point, AreaNm = m.AreaNm, Area = m.Area?.ToList(), TargetId = m.TargetId, Leg = m.Leg, BaseId = m.BaseId, SegmentId = m.SegmentId, CellId = m.CellId,
        };

        public static string Describe(Stance stance) => stance switch
        {
            Stance.Attack => "Attack",
            Stance.Defend => "Defend",
            _ => "Hold",
        };

        public static string Describe(CommandPriority priority) => priority switch
        {
            CommandPriority.Lanes => "Convoys and lanes",
            CommandPriority.Submarines => "Submarines",
            CommandPriority.Surface => "Surface groups",
            _ => "Bases",
        };

        public static string Describe(CallMe call) => call switch
        {
            CallMe.Every => "Every battle",
            CallMe.None => "None",
            _ => "Important battles",
        };
    }
}
