using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework F1: the contact screen with Leave to commander and Call me for) A contact whose groups of ours are all task forces on
    // Automatic is their commanders' (Commanders): it asks the player only as their "Call me for" says (Asks: one commander's "every battle"
    // asks for every one; all "none" never; else an important one, by the fast-forward's rule, BattleImportance: a carrier or capital ship of
    // 20,000 t, a landing, the flagship, ten units of ours or more). Not asked, it is settled at once as the contact screen's "Leave to commander"
    // settles it (Settle: auto-resolved as the screen's Auto-resolve, ContactDefaults), in full: renown and points as the player's own battles
    // Asked, the contact screen comes up with "Leave to commander" its first choice (UI). A contact with any group or flight of ours
    // on Manual is the player's, as before; minor contacts follow the rules of engagement as before (Avoid contact breaks away first).
    internal static class CommandBattles
    {
        // The last error of a settlement applied in part, whole (the player's message has its short form; CampaignSim.CommanderSettled's
        // listeners and the tests read it). Not saved.
        public static string LastError;

        // Our task forces in the contact, whatever their automation (Commanders says whether they are all on Automatic).
        public static List<TaskForce> Ours(CampaignState state, Engagement engagement) =>
            engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId).OfType<TaskForce>().ToList();

        // ((Rework M1a: the player plays only his command's battles) Whether a contact is the player's to play in Career: one of his
        // command's units in it (Sim/Career.Commands), or a landing on one of his command's bases. In Theatre Commander every contact is (as
        // before). (Superseded: a mixed battle's other friendly units under the game's AI was not built until the game's
        // "flexible scenario sides, alliances, shared sensor pictures" reached its main branch; till then the player commanded every
        // friendly unit in his battles.)
        // ((Allied battle AI, package 1) Game 0.9 has those sides: in a played battle with the battle AI on,
        // the friendly units outside his command fight beside him as an allied side, not under his orders (BattleUnit.Allied,
        // Sim/BattleSides); with the battle AI off he still orders them, and an auto-resolved battle has no orders. The contact screen
        // names them, OutsideCommandLine.)
        public static bool PlayersBattle(CampaignState state, Engagement engagement)
        {
            if (engagement == null || !Career.On(state) || state.Command == null || !state.Command.HasPost)
                return true;
            return engagement.Contacts.Any(m => m.SideId == engagement.PlayerSideId && Career.Commands(state, m))
                   || engagement.Landing?.BaseId is string at && Career.CommandsBase(state, at);
        }

        // (The contact screen's line in Career naming the friendly groups in it outside the player's command. ((Allied battle AI,
        // the earlier wording said they were his to command in the battle) "Under other commanders, fighting beside you in this battle: Escort
        // Flotilla 3 (Sea of Japan)." Null in Theatre Commander, or with none.)
        public static string OutsideCommandLine(CampaignState state, Engagement engagement)
        {
            if (engagement == null || !Career.On(state) || state.Command == null || !state.Command.HasPost)
                return null;
            List<string> names = engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId && !Career.Commands(state, m))
                .Select(m => m is TaskForce group && state.Command.NodeOf(group.Id) is CommandNode node && state.Command.SectorOf(node) is CommandNode sector
                    ? $"{m.Name} ({sector.Commander})" : m.Name).Distinct().ToList();
            return names.Count == 0 ? null : $"Under other commanders, fighting beside you in this battle: {string.Join(", ", names)}.";
        }

        // ((1.0.1 package 7, items 7 and 9: "Join: your own units" and the Allied AI toggle) The deploy step's foot line
        // about who fights beside him: OutsideCommandLine's for the groups of other commands, then, when he joins his own commanders' battle
        // (JoinsOwnOnly), "Under your commanders, fighting beside you in this battle: TF 77 Midway (Capt. Stroud, on Automatic)."; with the
        // Options' "Disable friendly AI in battle" ticked and a group that would otherwise fight beside him, "You command every group in this
        // battle (friendly AI disabled in Options)." Null with none.
        public static string BesideYouLine(CampaignSim sim, Engagement engagement)
        {
            if (engagement == null)
                return null;
            CampaignState state = sim.State;
            if (BattleSides.FriendlyAiOff)
                return AlliedIn(sim, engagement, evenWithFriendlyAiOff: true).Count > 0 ? "You command every group in this battle (friendly AI disabled in Options)." : null;
            List<string> lines = new List<string>();
            if (OutsideCommandLine(state, engagement) is string outside)
                lines.Add(outside);
            List<string> yours = AlliedIn(sim, engagement).Where(m => Career.Commands(state, m))
                .Select(m => $"{m.Name} ({ShortWho(state, m) ?? "its commander"}{(m is TaskForce ? ", on Automatic" : "")})").Distinct().ToList();
            if (yours.Count > 0)
                lines.Add($"Under your commanders, fighting beside you in this battle: {string.Join(", ", yours)}.");
            return lines.Count == 0 ? null : string.Join(" ", lines);
        }

        // ((Items 7 and 9) Whether units of the player's side can be under other commanders in a battle he plays: in Career, with a post below
        // the Theatre's (BattleSides.Mark's rule).
        public static bool AlliesPossible(CampaignState state, string playerSideId) =>
            state != null && state.IsPlayerSide(playerSideId) && Career.On(state) && state.Command != null && state.Command.HasPost
            && state.Command.PlayerNode?.Level != CommandLevel.Theatre;

        // ((1.0.1 package 7, item 7: Career only, when he joins) His own commanders' battle (Commanders: every unit of ours in
        // the contact run by his commanders) that he joins with a unit he runs himself (RunsHimself) from `ours` (the battle's units of his side):
        // he then commands only those, his commanders' groups and flights fighting beside him (BattleSides.Mark). Never in Theatre Commander or at
        // the Theatre's post (he commands everything), never another command's battle (its rule is OutsideCommandLine's), never with the Options'
        // "Disable friendly AI in battle" ticked (BattleSides.Mark marks nothing then).
        public static bool JoinsOwnOnly(CampaignState state, Engagement engagement, IEnumerable<Mover> ours) =>
            engagement != null && engagement.Insertion == null && AlliesPossible(state, engagement.PlayerSideId) && PlayersBattle(state, engagement)
            && Commanders(state, engagement) && ours.Any(m => m != null && !engagement.Contacts.Contains(m) && RunsHimself(state, m));

        // ((Item 7) A unit of his command that his commanders run: a group on Automatic (no convoy), a flight a base or carrier commander flies.)
        public static bool CommandersRun(CampaignState state, Mover m) =>
            m is TaskForce t ? t.Convoy == null && Career.Commands(state, t) && state.Command.Automatic(t.Id)
            : m is Flight f && Career.Commands(state, f) && state.Command.Flies(f.Id);

        // ((Items 7 and 9) The groups and flights of ours on the deploy step (Battles.InReach) that will fight beside him under their own
        // commanders, by BattleSides.Mark's first rules: outside his command, or his commanders' when he joins their battle; none when they would
        // be all (Mark's rule 4) or with the Options' "Disable friendly AI in battle" ticked (unless `evenWithFriendlyAiOff`: who would).
        // (And Mark's home pairs (rule 2), by the one helper Mark uses
        // (BattleSides.HomePairs), as the battle will place the homes: a flight's home is in the battle when it is a field of ours in reach
        // (Battles.FieldsStood: his inside his post) or a carrier on the list; (a) a home one of his own flights is bound for is his (a carrier
        // with her group, a field outside his post too); (b) every flight of its home's side. A commander's flight bound for a field of his in
        // reach is his, so neither tagged nor named beside him; one bound for a field outside the reach stays beside him.)
        public static List<Mover> AlliedIn(CampaignSim sim, Engagement engagement, bool evenWithFriendlyAiOff = false)
        {
            CampaignState state = sim.State;
            if (engagement == null || engagement.Insertion != null || BattleSides.FriendlyAiOff && !evenWithFriendlyAiOff || !AlliesPossible(state, engagement.PlayerSideId))
                return new List<Mover>();
            // (What is in the fight (InReach): an unticked far group of his is not fighting beside him.)
            List<Mover> ours = sim.Battles.InReach(engagement, engagement.PlayerSideId);
            bool joined = JoinsOwnOnly(state, engagement, ours);
            // Our groups and flights as Mark's first rules mark them, and each flight's home in the battle (a field: a node of its own).
            var nodes = ours.Select(m => new HomeNode { Mover = m, Allied = !Career.Commands(state, m) || joined && CommandersRun(state, m), Group = m as TaskForce }).ToList();
            var fieldNodes = new Dictionary<string, HomeNode>();
            List<BaseDefinition> fields = null;
            foreach (HomeNode node in nodes.Where(n => n.Mover is Flight).ToList())
            {
                Home home = sim.Air?.DestinationOf((Flight)node.Mover);
                if (home == null)
                    continue;
                if (home.IsCarrier)
                {
                    node.Home = home.Group != null ? nodes.FirstOrDefault(n => n.Mover == home.Group) : null;
                    continue;
                }
                fields ??= sim.Battles.FieldsStood(engagement);
                if (!(BattleFields.FieldOf(state.Definition, home.BaseId) is BaseDefinition field) || !fields.Contains(field) || state.OwnerOf(field.id) != node.Mover.SideId)
                    continue;
                if (!fieldNodes.TryGetValue(field.id, out HomeNode at))
                {
                    fieldNodes[field.id] = at = new HomeNode { Allied = !Career.CommandsBase(state, field.id) };
                    nodes.Add(at);
                }
                node.Home = at;
            }
            BattleSides.HomePairs(nodes, n => n.Mover is Flight, n => n.Home, n => n.Group, n => n.Allied, (n, allied) => n.Allied = allied);
            List<Mover> list = nodes.Where(n => n.Mover != null && n.Allied).Select(n => n.Mover).ToList();
            // ((1.0.4 contact rings) "None when they would be all": not when he has groups of his own out in a ringed contact's can-join area
            // to bring (Battles.CanJoin), which never fight beside him themselves.)
            return list.Count == ours.Count && !sim.Battles.CanJoin(engagement).Any(x => !ours.Contains(x.Mover)) ? new List<Mover>() : list;
        }

        // (AlliedIn) One unit for the home pairs: a group or flight of ours (Mover), or a field one of them is bound for (no Mover); its group
        // (a task force's own), its home in the battle (a flight's), whether it fights beside him.
        private sealed class HomeNode
        {
            public Mover Mover;
            public TaskForce Group;
            public HomeNode Home;
            public bool Allied;
        }

        // ((Item 7) "Capt. Stroud": the rank and surname of the commander of a group or flight (its node's), null with none.)
        public static string ShortWho(CampaignState state, Mover m)
        {
            CommandNode node = m is TaskForce t ? state.Command?.NodeOf(t.Id) : m is Flight f ? state.Command?.NodeOfFlight(state, f) : null;
            CommanderPerson person = Sim.Commanders.PersonOf(state, node);
            if (person == null || string.IsNullOrWhiteSpace(person.Name))
                return null;
            string[] words = person.Name.Trim().Split(' ');
            return $"{Sim.Commanders.RankName(state, person, true)} {words[words.Length - 1]}";
        }

        public static bool Commanders(CampaignState state, Engagement engagement)
        {
            // ((Rework G8, G8a) Never a SEAL insertion: it is played by him or broken off, never settled by a commander.)
            if (state.Command == null || engagement == null || engagement.Insertion != null)
                return false;
            // ((Rework M1a) In Career, a contact outside the player's command is its commanders' whatever is in it (all auto-resolved).)
            if (!PlayersBattle(state, engagement))
                return true;
            List<Mover> ours = engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId).ToList();
            // ((Rework F2: Call me for, for its strikes and interceptions, as a task force has) A flight one of his base or carrier commanders flies is
            // its commander's too.)
            // ((Rework M1a) In Career, a unit outside his command is its commanders' too: only his own decide whether he plays it.)
            return ours.Count > 0 && ours.All(m => !Career.Commands(state, m) || m is TaskForce t && state.Command.Automatic(t.Id) || m is Flight f && state.Command.Flies(f.Id));
        }

        // The call its commanders make: the most asking of theirs (Every over Important over None); a commander's flight's by its base's or
        // carrier task force's node (Rework F2).
        // ((Rework M1a) In Career, only the commanders under the player's post call him.)
        public static CallMe Call(CampaignState state, Engagement engagement)
        {
            List<CallMe> calls = Ours(state, engagement).Where(t => Career.Commands(state, t)).Select(t => state.Command.NodeOf(t.Id)?.Steering?.CallMe ?? CallMe.Important)
                .Concat(engagement.Contacts.Where(m => m.SideId == engagement.PlayerSideId && Career.Commands(state, m)).OfType<Flight>()
                    .Select(f => state.Command.NodeOfFlight(state, f)?.Steering?.CallMe ?? CallMe.Important)).ToList();
            return calls.Contains(CallMe.Every) ? CallMe.Every : calls.Count > 0 && calls.All(c => c == CallMe.None) ? CallMe.None : CallMe.Important;
        }

        // Whether a commanders' contact calls the player (`important`: the fast-forward's BattleImportance found a reason).
        public static bool Asks(CallMe call, bool important) => call == CallMe.Every || call == CallMe.Important && important;

        // (With the player's flagship, the same as the fast-forward's: CampaignSim.FlagshipId.)
        // ((Rework M1a) In Career, never for a contact outside his command.)
        public static bool Asks(CampaignSim sim, Engagement engagement) =>
            PlayersBattle(sim.State, engagement) && Asks(Call(sim.State, engagement), BattleImportance.Why(BattleImportance.Of(sim, engagement, sim.FlagshipId)) != null);

        // ((A one-line warning for an important battle) The contact screen's line under its buttons when LEAVE TO COMMANDER is
        // the default and the battle is an important one (BattleImportance: its reason, none named for what our side hasn't identified); null
        // when it isn't.)
        public static string LeaveWarning(CampaignSim sim, Engagement engagement)
        {
            string why = BattleImportance.Why(BattleImportance.Of(sim, engagement, sim.FlagshipId));
            if (why == null)
                return null;
            return why.Length == 0 ? "An important battle. Leaving it to the commander settles it at once."
                : $"An important battle: {why}. Leaving it to the commander settles it at once.";
        }

        // A contact detected this step left to its commanders (they don't call the player for it): settled now, and told to whoever listens
        // (CampaignSim.CommanderSettled: the fast-forward's record, for the "While you were away" report). True when it was; false when it
        // isn't theirs, they call, or it couldn't be settled before anything was applied (it waits for the player then, as any contact).
        public static bool LeaveToCommanders(CampaignSim sim, Engagement engagement)
        {
            if (!Commanders(sim.State, engagement) || Asks(sim, engagement) || JoinAsked(sim, engagement))
                return false;
            string how = Settle(sim, engagement);
            if (how == null)
                return false;
            sim.OnCommanderSettled(engagement, how);
            return true;
        }

        // ((A ribbon with no battle; an AI contact with another AI dragged the player's ship into an auto-resolve,
        // where the player should be able to choose to join that battle) In Career, a contact of other commanders' groups with a group
        // or a flight of the player's command in reach of it (Battles.InReach: what the contact screen deploys, and what Settle fought with
        // them without a word): his units in it. Such a contact is never settled over his head: it waits for him as any contact of his (the
        // clock stops, the contact screen comes up), where Play and Auto-resolve join it with his units ((Allied battle AI) its own groups
        // beside him under their commanders, no longer under him as before), and STAY OUT (the screen's Leave to commander)
        // leaves it to its commanders, settled without his command's units (Settle). None: Theatre Commander, a contact of his own, nothing
        // of his in reach.
        // ((1.0.1 package 5, item 15: the player is asked; two fleets could be lost that way) And his own commanders' contact
        // (Commanders: every unit of ours in the contact on Automatic, flown by a base or carrier commander, or outside his command), in Theatre
        // Commander or his own command in Career, with a group or flight in reach that he runs himself (RunsHimself: not on Automatic, not flown
        // by a commander): those, asked about as above; STAY OUT leaves them out of the commanders' battle (Deployed). Convoys never count: no
        // command node, not his to fight with (they stay as Battles.InReach takes them).
        public static List<Mover> HisInReach(CampaignSim sim, Engagement engagement)
        {
            CampaignState state = sim.State;
            if (engagement == null || state.Command == null || engagement.Insertion != null)
                return new List<Mover>();
            if (PlayersBattle(state, engagement))
            {
                if (!Commanders(state, engagement))
                    return new List<Mover>();
                return Reach(sim, engagement).Where(m => RunsHimself(state, m) && !engagement.Contacts.Contains(m)).ToList();
            }
            if (!Career.On(state) || !state.Command.HasPost)
                return new List<Mover>();
            return Reach(sim, engagement).Where(m => (m is TaskForce || m is Flight) && Career.Commands(state, m)).ToList();
        }

        // ((1.0.4 contact rings, S4) What of his side is in reach of a contact for the join offer: what is in it (Battles.InReach: a ringed
        // contact's must-fight area and what he ticked) and what he could tick to bring (Battles.CanJoin: his groups and flights out in its
        // can-join area), so a battle he can join still waits for him.
        private static IEnumerable<Mover> Reach(CampaignSim sim, Engagement engagement) =>
            sim.Battles.InReach(engagement, engagement.PlayerSideId).Concat(sim.Battles.CanJoin(engagement).Select(x => x.Mover)).Distinct();

        // ((Item 15) A unit of ours he runs himself: a group of his command not on Automatic and no convoy, or a flight of his command no base or
        // carrier commander flies.)
        public static bool RunsHimself(CampaignState state, Mover m) =>
            m is TaskForce t && t.Convoy == null && Career.Commands(state, t) && !state.Command.Automatic(t.Id)
            || m is Flight f && Career.Commands(state, f) && !state.Command.Flies(f.Id);

        public static bool JoinAsked(CampaignSim sim, Engagement engagement) => HisInReach(sim, engagement).Count > 0;

        // The contact screen's line for it: "Another command's battle, with SUBRON 20 of yours in reach. PLAY BATTLE or AUTO-RESOLVE joins it
        // with your units; STAY OUT leaves it to its commanders, without your units." ((Allied battle AI,
        // "with your units", "under your command" before.) Null when it isn't one.
        public static string JoinLine(CampaignSim sim, Engagement engagement)
        {
            List<string> names = HisInReach(sim, engagement).Select(m => m.Name).Distinct().ToList();
            if (names.Count == 0)
                return null;
            string mine = names.Count <= 3 ? string.Join(", ", names) : $"{string.Join(", ", names.Take(3))} and {names.Count - 3} more";
            // ((1.0.1 package 7, item 7, "Join: your own units") In Career, with groups that will fight beside him (AlliedIn:
            // none in Theatre Commander, at the Theatre's post, or with the Options' "Disable friendly AI in battle" ticked), the line says who he
            // commands and who stays with their commanders; else as before.)
            List<Mover> beside = AlliedIn(sim, engagement);
            // ((Item 15) His own commanders' battle with units he runs himself in reach.)
            if (PlayersBattle(sim.State, engagement))
            {
                if (beside.Count == 0)
                    return $"Your commanders' battle: your {mine} {(names.Count == 1 ? "is" : "are")} within reach. PLAY BATTLE or AUTO-RESOLVE joins it with them; STAY OUT leaves it to your commanders, without them.";
                List<string> theirs = beside.Select(m => m.Name).Distinct().ToList();
                string stay = theirs.Count == 1
                    ? $"{theirs[0]} stays with {ShortWho(sim.State, beside[0]) ?? "its commander"} and fights beside you"
                    : $"{(theirs.Count <= 3 ? string.Join(", ", theirs) : $"{string.Join(", ", theirs.Take(3))} and {theirs.Count - 3} more")} stay with their commanders and fight beside you";
                return $"Your commanders' battle, and your {mine} {(names.Count == 1 ? "is" : "are")} within reach. PLAY BATTLE or AUTO-RESOLVE: you command {mine}; {stay}. STAY OUT: your commanders fight it without {mine}.";
            }
            if (beside.Count > 0)
                return $"Another command's battle, with {mine} of yours in reach. PLAY BATTLE or AUTO-RESOLVE: you command {mine}; the others stay with their commanders. STAY OUT leaves it to its commanders, without your units.";
            return $"Another command's battle, with {mine} of yours in reach. PLAY BATTLE or AUTO-RESOLVE joins it with your units; STAY OUT leaves it to its commanders, without your units.";
        }

        // What Settle fights with: `chosen` (the screen's) or the preset, either without his command's units and fields in a battle outside
        // his command (STAY OUT).
        private static Deployment Deployed(CampaignSim sim, Engagement engagement, Deployment chosen)
        {
            CampaignState state = sim.State;
            bool his = PlayersBattle(state, engagement);
            Func<Mover, bool> leaveOut = his ? null : m => Career.Commands(state, m);
            // ((Item 15) His own commanders' battle, settled (he was asked and stayed out, or nothing of his was in reach): fought without the
            // units he runs himself.)
            if (his && Commanders(state, engagement))
                leaveOut = m => RunsHimself(state, m) && !engagement.Contacts.Contains(m);
            Func<string, bool> leaveOutField = his ? null : (Func<string, bool>)(at => at != null && Career.CommandsBase(state, at));
            return ContactDefaults.Without(chosen ?? ContactDefaults.Preset(sim, engagement, leaveOut), leaveOut, leaveOutField);
        }

        // (The screen's Leave to commander (or STAY OUT) with everything ticked out that its groups as they come would
        // have fought with: refused on the screen (Deploy at least one...), never a free break-away without Avoid's roll. False when the
        // preset itself has nothing (a landing met by the garrison alone: Settle leaves it to the garrison, as before).)
        public static bool NothingLeftDeployed(CampaignSim sim, Engagement engagement, Deployment chosen)
        {
            Deployment left = Deployed(sim, engagement, chosen);
            return ContactDefaults.Empty(left) && !ContactDefaults.Empty(Deployed(sim, engagement, null));
        }

        // ((Audit L37) The war's own lines a battle's losses set off (WarEnding: a war-will threshold, an offer, the war over, the campaign won):
        // the whole war's, whoever's battle it was, and the clock pauses on them: never quieted with a battle outside the post (Settle).)
        internal static bool WarsOwn(SideMessage told) =>
            told.Stop == FastForwardStop.WarWillThreshold || told.Stop == FastForwardStop.PeaceOffer || told.Stop == FastForwardStop.WarDecided
            || told.Kind == MessageKind.Other && told.Level == MessageLevel.Alert;

        // The contact settled as the contact screen's Auto-resolve settles it (as FastForward.AutoResolveContact: the same deployment, plan,
        // seed, carriers' ready flights stood down, the battle fought to its end and applied), with nothing of ours to deploy parted. How it
        // went, or null when it couldn't be before anything was applied (an error, told: the contact then waits for the player).
        // (An error once the battle began to be applied (Apply, LeaveToGarrison, Part): the contact isn't handed to the
        // player half-applied; it is parted, told, and counts as settled.)
        // ((Leave to commander uses the Deploy tab's changes too) `chosen`: the contact screen's deployment as the player
        // left it (groups ticked, their places and courses, formation or dispersed, the fields' aircraft and loadouts), STAY OUT's units of
        // his command taken out of it all the same (ContactDefaults.Without); null: the screen's groups as they come (Preset: a step's own
        // settlement, the fast-forward's).)
        public static string Settle(CampaignSim sim, Engagement engagement, Deployment chosen = null)
        {
            if (sim.State.Command?.HumanOnly == true && engagement != null && PlayersBattle(sim.State, engagement))
            {
                LastError = "Only human players can decide this encounter.";
                return null;
            }
            // ((Rework G8, G8a) A SEAL insertion is never auto-resolved: refused, it waits for the player.)
            if (engagement?.Insertion != null)
            {
                LastError = "A SEAL insertion is played or broken off, never settled by its commanders.";
                return null;
            }
            CampaignState state = sim.State;
            Engagement was = state.PendingEngagement;
            state.PendingEngagement = engagement;
            bool applying = false;
            // ((Rework M1a: the others are auto-resolved and appear in the reports) Whether it is the player's, before its losses
            // are applied; and the reports it makes, for one outside his command to be kept in the history without coming up one by one.)
            bool his = PlayersBattle(state, engagement);
            // (By reference: the kept reports are trimmed to the newest Battles.ReportsKept, so a count would miss them once full.)
            var reportsBefore = new HashSet<BattleReport>(state.Reports);
            // (And the notices its losses make (a ship or a carrier lost, its outcome): routine lines, no toast, no stop.)
            int toldBefore = state.Messages.Count;
            try
            {
                // (One outside his command is fought by its commanders' units alone: never with a group or a flight of
                // his that happens to be in reach (HisInReach: he was asked, and stayed out).)
                Deployment deployment = Deployed(sim, engagement, chosen);
                deployment.Sorties.RemoveAll(s => s.Count <= 0);
                string how;
                // ((1.0.5, C2) What its commanders achieved in it, read from the outcome before it is applied: AlliedSuccesses.)
                AlliedSuccesses.Fight fight = null;
                sim.Battles.EnemiesDrivenOff.Clear();
                if (ContactDefaults.Empty(deployment))
                {
                    fight = AlliedSuccesses.Before(sim, engagement, null, null);
                    applying = true;
                    if (engagement.Landing != null && !state.IsPlayerSide(engagement.Landing.AttackerSideId))
                    {
                        sim.Invasions.LeaveToGarrison(engagement);
                        how = "left to the garrison";
                    }
                    else
                    {
                        sim.Battles.Part(engagement);
                        how = "they parted";
                    }
                }
                else
                {
                    BattlePlan plan = ContactDefaults.Plan(sim, engagement, deployment);
                    AutoResolve.Outcome outcome = ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(engagement));
                    fight = AlliedSuccesses.Before(sim, engagement, plan, outcome);
                    applying = true;
                    ContactDefaults.Apply(sim, plan, outcome);
                    how = "fought by its commander (auto-resolved)";
                }
                if (state.PendingEngagement == engagement)
                    sim.Battles.Part(engagement);
                state.PendingEngagement = was == engagement ? null : was;
                if (!his)
                {
                    foreach (BattleReport report in state.Reports.Where(r => !reportsBefore.Contains(r)))
                    {
                        report.Seen = true;
                        report.OtherCommanders = true;
                    }
                    foreach (SideMessage told in state.Messages.Skip(Math.Min(toldBefore, state.Messages.Count)).ToList())
                    {
                        if (WarsOwn(told))
                            continue;
                        state.Quiet(told);
                        told.Stop = FastForwardStop.None;
                    }
                }
                List<TaskForce> ours = Ours(state, engagement);
                // ((Rework F4: lines use names) Each group with its commander: "DESRON 15 (Capt. James Harlan)".)
                string names = ours.Count == 0 ? "our groups"
                    : string.Join(", ", ours.Select(t => Sim.Commanders.PersonOf(state, state.Command?.NodeOf(t.Id)) is CommanderPerson person ? $"{t.Name} ({Sim.Commanders.Title(state, person)})" : t.Name));
                // ((Rework M1a) In Career, one outside the player's command a routine line: its report is in the battle reports.)
                state.Tell(engagement.PlayerSideId, $"Contact {sim.Battles.Where(engagement.Point)} left to the commander of {names}: {how}.", MessageKind.Battle,
                    his ? MessageLevel.Notice : MessageLevel.Routine, engagement.Point, ours.FirstOrDefault()?.Id ?? 0);
                // ((1.0.5, C2) Said unless the battle is his to see (its report comes up to him): recorded then.)
                // (Below the fight's line, so the result is read after the fight.)
                // (Never worth the battle's settlement: a failure goes to the log, as the campaign's own log's.)
                try
                {
                    AlliedSuccesses.After(sim, engagement, fight, state.Reports.Where(r => !reportsBefore.Contains(r)).ToList(), his);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"allied successes: {e}");
                }
                return how;
            }
            catch (Exception e)
            {
                if (!applying)
                {
                    // ((Rework M1a) Kept whole for the log (CampaignSim.CommanderSettled's listeners, the Game side's log).)
                    LastError = e.ToString();
                    state.PendingEngagement = was;
                    state.Tell(engagement.PlayerSideId, $"A contact {sim.Battles.Where(engagement.Point)} could not be left to its commander ({e.GetBaseException().Message}): settle it yourself.",
                        MessageKind.Battle, MessageLevel.Routine, engagement.Point);
                    return null;
                }
                // (Applied in part: parted, so it isn't fought or asked again, and told.)
                try
                {
                    if (state.PendingEngagement == engagement)
                        sim.Battles.Part(engagement);
                }
                catch (Exception parting)
                {
                    LastError = parting.ToString();
                }
                state.PendingEngagement = was == engagement ? null : was;
                LastError = e.ToString();
                state.Tell(engagement.PlayerSideId, $"A contact {sim.Battles.Where(engagement.Point)} left to its commander ended in an error while it was applied ({e.GetBaseException().Message}): "
                    + "the forces parted.", MessageKind.Battle, MessageLevel.Notice, engagement.Point);
                return "parted after an error";
            }
        }
    }
}
