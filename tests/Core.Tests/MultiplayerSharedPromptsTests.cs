using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerSharedPromptsTests
{
    private sealed class Pair
    {
        internal readonly CampaignSim Host, Guest;
        internal readonly MapClient Seat = new MapClient(() => 0);
        internal readonly CampaignLink Link;
        private readonly GuestProjection _projection = new GuestProjection();
        private MapRequest _request;

        internal Pair(CampaignSim host, CampaignSim guest)
        {
            Host = host;
            Guest = guest;
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            Link = new CampaignLink(host, () => 0);
            guest.GuestView = true;
            guest.RemoteSeat = Seat;
            guest.SubmitOrder = request => _request = GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(request));
        }

        internal void Sync(string phase = "Map")
        {
            Assert.True(Seat.Receive(Link.Capture(phase, true, 0), true), "received the shared board");
            _projection.Apply(Guest, Seat.Frame);
            Seat.Displayed(Seat.Frame);
        }

        internal MapRequest Draft(Decision choice)
        {
            _request = null;
            Assert.True(Guest.Decide(choice) == null && _request != null, "submitted " + choice.Kind);
            return _request;
        }

        internal MapReply Deliver(MapRequest request) => Link.Handle(request, Seat.Frame.Phase);
    }

    public static void SteeringConflictsAreLocalToTheChangedChoice()
    {
        foreach (bool publish in new[] { false, true })
        {
            var pair = new Pair(TestWorld.NewSim(), TestWorld.NewSim());
            var tree = pair.Host.State.Command;
            var node = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce);
            var other = tree.Nodes.First(n => n.Level == node.Level && n.Id != node.Id);
            tree.PlayerSets(node, CommandRules.StanceKey, st => st.Stance = Stance.Hold);
            tree.PlayerSets(node, CommandRules.CallMeKey, st => st.CallMe = CallMe.Important);
            tree.PlayerSets(node, CommandRules.PrioritiesKey, st =>
                st.Priorities = new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Lanes, CommandPriority.Bases });
            pair.Sync();
            var stance = pair.Draft(new Decision { Kind = "stance", Id = node.Id, Count = (int)Stance.Attack });
            var priorities = pair.Draft(new Decision { Kind = "priority", Id = node.Id, Index = 0, Count = 1 });
            var release = pair.Draft(new Decision { Kind = "let-steer", Id = node.Id, Text = CommandRules.StanceKey });
            var calls = pair.Draft(new Decision { Kind = "call-me", Id = node.Id, Count = (int)CallMe.Every });
            var independent = pair.Draft(new Decision { Kind = "stance", Id = other.Id, Count = (int)Stance.Attack });
            tree.PlayerSets(node, CommandRules.StanceKey, st => st.Stance = Stance.Defend);
            tree.PlayerSets(node, CommandRules.PrioritiesKey, st => st.Priorities.Reverse());
            if (publish) pair.Sync();
            Assert.True(pair.Deliver(stance).Conflict && pair.Deliver(priorities).Conflict &&
                pair.Deliver(release).Conflict, "stale choices refused even before publishing");
            Assert.True(pair.Deliver(calls).Error == null && pair.Deliver(independent).Error == null, "independent choices accepted");
            pair.Sync();
            foreach (var sim in new[] { pair.Host, pair.Guest })
            {
                var current = sim.State.Command.Node(node.Id);
                Assert.True(current.Steering.Stance == Stance.Defend && current.Locked.Contains(CommandRules.StanceKey) &&
                    current.Steering.Priorities.SequenceEqual(new[] { CommandPriority.Bases, CommandPriority.Lanes, CommandPriority.Surface }) &&
                    current.Steering.CallMe == CallMe.Every && sim.State.Command.Node(other.Id).Steering.Stance == Stance.Attack,
                    "both seats keep the first settings and the independent edits");
            }
        }
    }

    public static void ReleasingSteeringRejectsEditsEvenWhenTheValuesStayTheSame()
    {
        var pair = new Pair(TestWorld.NewSim(), TestWorld.NewSim());
        var tree = pair.Host.State.Command;
        var node = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce);
        var keys = new[] { CommandRules.StanceKey, CommandRules.CallMeKey, CommandRules.PrioritiesKey };
        var ranked = new[] { CommandPriority.Surface, CommandPriority.Lanes, CommandPriority.Bases };
        tree.PlayerSets(node, CommandRules.StanceKey, s => s.Stance = Stance.Hold);
        tree.PlayerSets(node, CommandRules.CallMeKey, s => s.CallMe = CallMe.Important);
        tree.PlayerSets(node, CommandRules.PrioritiesKey, s => s.Priorities = ranked.ToList());
        pair.Sync();
        var stance = pair.Draft(new Decision { Kind = "stance", Id = node.Id, Count = (int)Stance.Attack });
        var calls = pair.Draft(new Decision { Kind = "call-me", Id = node.Id, Count = (int)CallMe.Every });
        var priority = pair.Draft(new Decision { Kind = "priority", Id = node.Id, Index = 0, Count = 1 });
        foreach (string key in keys) tree.LetCommanderSteer(node, key);
        foreach (var request in new[] { stance, calls, priority })
            Assert.True(pair.Deliver(request).Conflict, "a delayed edit cannot take the setting back");
        pair.Sync();
        foreach (var sim in new[] { pair.Host, pair.Guest })
        {
            var current = sim.State.Command.Node(node.Id);
            Assert.True(!keys.Any(key => current.Locked.Contains(key)) && current.Steering.Stance == Stance.Hold &&
                current.Steering.CallMe == CallMe.Important && current.Steering.Priorities.SequenceEqual(ranked),
                "both seats see the original values with the locks released");
        }
        var reviewed = pair.Draft(new Decision { Kind = "stance", Id = node.Id, Count = (int)Stance.Attack });
        Assert.True(pair.Deliver(reviewed).Error == null && node.Locked.Contains(CommandRules.StanceKey) &&
            node.Steering.Stance == Stance.Attack, "a new choice can lock the setting again");
    }

    public static void FleetBaseChoicesAndResetsUseTheReviewedFleet()
    {
        CampaignSim Start() => GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var pair = new Pair(Start(), Start());
        var state = pair.Host.State;
        const string north = "7th_fleet_north", south = "7th_fleet_south";
        MapRequest Pick(string fleet, string port) => pair.Draft(new Decision
            { Kind = "fleet-base", Id = state.Command.FleetNode(fleet).Id, Place = port });
        Assert.True(pair.Host.SetFleetBase(north, "kure") == null, "initial choice");
        pair.Sync();
        var change = Pick(north, "yokosuka");
        var reset = Pick(north, null);
        var independent = Pick(south, "guam");
        Assert.True(pair.Host.SetFleetBase(north, "sasebo") == null, "competing fleet base");
        int version = state.FleetBasesVersion;
        Assert.True(pair.Deliver(change).Conflict && state.FleetBasesVersion == version,
            "a delayed change must leave the current port and lanes alone");
        pair.Sync();
        Assert.True(pair.Deliver(reset).Conflict && state.FleetBasesVersion == version, "a delayed reset cannot undo the pick");
        Assert.True(pair.Deliver(independent).Error == null, "a different fleet can still move");
        pair.Sync();
        string Key(string fleet) => SupplyChain.Key(state.PlayerSideId, state.Definition.Fleet(fleet));
        foreach (var sim in new[] { pair.Host, pair.Guest })
            Assert.True(sim.State.FleetBaseChoices[Key(north)] == "sasebo" && sim.State.FleetBaseChoices[Key(south)] == "guam",
                "both seats see both choices");
        Assert.True(pair.Deliver(Pick(north, null)).Error == null, "reset after reviewing the new port");
        pair.Sync();
        foreach (var sim in new[] { pair.Host, pair.Guest })
            Assert.True(!sim.State.FleetBaseChoices.ContainsKey(Key(north)) &&
                SupplyChain.HubOf(sim.State, sim.State.PlayerSideId, sim.State.Definition.Fleet(north)).id == "yokosuka",
                "both seats are back to the campaign base");
    }

    public static void AnAppointmentAndTraitBelongToTheReviewedPost()
    {
        var host = TestWorld.NewSim(commanderTraits: true);
        var pair = new Pair(host, TestWorld.NewSim(commanderTraits: true));
        var state = host.State;
        var post = state.Command.NodeOf(state.TaskForces.First(t => t.Name == "DESRON 15").Id);
        var officer = Commanders.PersonOf(state, post);
        officer.Xp = Commanders.VeteranAt;
        pair.Sync();
        var trait = pair.Draft(new Decision { Kind = "trait", Id = officer.Id, Text = "concealment_expert" });
        Assert.True(Commanders.Relieve(state, post) == null, "host changed the post");
        Assert.True(pair.Deliver(trait).Conflict && officer.Assigned == null, "the old officer cannot receive the trait");
        pair.Sync();
        var candidates = pair.Guest.State.Command.Staff.ReplacementFor(post.Id).Candidates.ToArray();
        var choose = pair.Draft(new Decision { Kind = "appoint", Id = post.Id, Target = candidates[1] });
        Assert.True(Commanders.Pick(state, post, candidates[0]) == null, "host filled the opening");
        pair.Sync();
        Assert.True(pair.Deliver(choose).Conflict && post.PersonId == candidates[0], "the second choice cannot replace the appointee");
        pair.Sync();
        Assert.True(pair.Guest.State.Command.Node(post.Id).PersonId == candidates[0] &&
            pair.Guest.State.Command.Staff.ReplacementFor(post.Id) == null, "both seats see the post filled");
    }

    private static Pair Board()
    {
        var (host, _) = AdmiraltyTests.Threatened();
        return new Pair(host, TestWorld.NewSim(c => c.fogOfWar = host.State.Definition.fogOfWar));
    }

    public static void AStaffPlanAndDirectDeclineCanSettleOnlyOneOffer()
    {
        foreach (bool plannerFirst in new[] { false, true })
        {
            var pair = Board();
            var state = pair.Host.State;
            var offer = pair.Host.Admiralty.OfferOperation(state.PlayerSideId, OperationTemplate.SeaControl);
            var phases = offer.Phases.ToArray();
            pair.Sync();
            var draft = pair.Guest.Admiralty.ChangeDraft(pair.Guest.State.Operations.Single(o => o.Id == offer.Id));
            var plan = pair.Draft(new Decision
            {
                Kind = "plan", Id = offer.Id, Index = 1, Count = (int)draft.Template, Key = draft.Target.Key,
                Hours = draft.Phases.Select(p => p.DurationHours).ToArray(), Areas = draft.Phases.Select(p => p.Area).ToArray()
            });
            string Decline() => Decision.Answer(pair.Host, null, offer, false);
            if (!plannerFirst) Assert.True(Decline() == null, "declined first");
            var reply = pair.Deliver(plan);
            if (plannerFirst) Assert.True(Decline() != null, "the active plan cannot be declined");
            Assert.True((reply.Error == null) == plannerFirst && reply.Refresh != plannerFirst, "late planner requires a new board");
            Assert.True(pair.Deliver(plan).Error == reply.Error, "duplicate returns the same decision");
            pair.Sync();
            var shown = pair.Guest.State.Operations.Single(o => o.Id == offer.Id);
            Assert.True(offer.Status == (plannerFirst ? OrderStatus.Active : OrderStatus.Declined) && shown.Status == offer.Status &&
                offer.Phases.SequenceEqual(phases) && shown.Phases.SequenceEqual(phases), "one operation with the original phases");
        }
    }

    public static void ExtendingAnOperationRequiresFreshConfirmationBeforeCallingOff()
    {
        var pair = Board();
        var state = pair.Host.State;
        var offer = pair.Host.Admiralty.OfferOperation(state.PlayerSideId, OperationTemplate.SeaControl);
        Assert.True(pair.Host.Admiralty.Accept(offer) == null, "active operation");
        var phase = pair.Host.Admiralty.PhasesOf(offer).First(p => p.Status == OrderStatus.Active);
        state.Renown[state.PlayerSideId] = 200;
        pair.Sync();
        var cancel = pair.Draft(new Decision { Kind = "call-off", Id = offer.Id });
        var extra = pair.Draft(new Decision { Kind = "more-time", Id = offer.Id });
        Assert.True(pair.Host.Admiralty.MoreTime(offer).Done, "host extended the phase");
        var deadline = phase.Deadline;
        Assert.True(pair.Deliver(cancel).Conflict && pair.Deliver(extra).Conflict &&
            offer.Status == OrderStatus.Active && phase.Deadline == deadline && state.RenownOf(state.PlayerSideId) == 200,
            "old deadline cannot be cancelled or extended again");
        pair.Sync();
        var shown = pair.Guest.State.AdmiraltyOrders.Single(p => p.Id == phase.Id);
        Assert.True(shown.MoreTimeGiven && shown.Deadline == deadline, "extension is visible");
        var reviewed = pair.Draft(new Decision { Kind = "call-off", Id = offer.Id });
        Assert.True(pair.Deliver(reviewed).Error == null && pair.Deliver(reviewed).Error == null &&
            state.RenownOf(state.PlayerSideId) == 200 - offer.PenaltyRenown, "one cancellation penalty");
        pair.Sync();
        Assert.True(pair.Guest.State.Operations.Single(o => o.Id == offer.Id).Status == OrderStatus.Failed,
            "closed on the guest board");
    }

    public static void PeaceAnswersAreFinalAndBoundToOneOffer()
    {
        CampaignSim Start()
        {
            var catalog = new FixedCatalog();
            return new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = true }),
                TestWorld.Nav, catalog);
        }

        var loading = new Pair(Start(), Start());
        var leaving = loading.Host.State;
        WarEnding.TestTalks(leaving, 40, 25);
        Assert.True(WarEnding.AskTerms(leaving) == null, "terms pending at load");
        loading.Sync("Hold");
        var held = leaving.WarWill.Offer;
        var answer = loading.Draft(new Decision { Kind = "terms-answer", Id = held.Id, On = true });
        var refusal = loading.Link.Handle(answer, "Hold", replacing: true);
        Assert.True(refusal.Error != null && loading.Deliver(answer).Error == refusal.Error &&
            leaving.WarWill.Offer == held && !leaving.Decided, "a late decision cannot mutate the outgoing simulation");

        var delayed = new Pair(Start(), Start());
        var campaign = delayed.Host.State;
        WarEnding.TestTalks(campaign, 40, 25);
        delayed.Sync("Map");
        var offerTerms = delayed.Draft(new Decision { Kind = "terms" });
        Assert.True(WarEnding.AskTerms(campaign) == null, "host opens a different offer");
        WarEnding.FightOn(campaign);
        delayed.Sync("Map");
        Assert.True(delayed.Deliver(offerTerms).Conflict && campaign.WarWill.Offer == null,
            "an earlier offer request cannot reopen a declined paper");
        var freshTerms = delayed.Draft(new Decision { Kind = "terms" });
        Assert.True(delayed.Deliver(freshTerms).Error == null && campaign.WarWill.Offer != null, "fresh terms after review");
        WarEnding.FightOn(campaign);
        Assert.True(delayed.Deliver(freshTerms).Error == null && campaign.WarWill.Offer == null,
            "a repeated receipt cannot open another offer");

        foreach (bool acceptInitially in new[] { true, false })
        {
            var pair = new Pair(Start(), Start());
            var state = pair.Host.State;
            WarEnding.TestTalks(state, 40, 25);
            Assert.True(WarEnding.AskTerms(state) == null, "terms are available");
            pair.Sync("Hold");
            int offer = pair.Guest.State.WarWill.Offer.Id;
            var original = pair.Draft(new Decision { Kind = "terms-answer", Id = offer, On = acceptInitially });
            if (acceptInitially)
            {
                WarEnding.FightOn(state);
                Assert.True(WarEnding.AskTerms(state) == null && state.WarWill.Offer.Id != offer, "new offer opened");
                int replacement = state.WarWill.Offer.Id;
                Assert.True(pair.Deliver(original).Error != null && state.WarWill.Offer.Id == replacement && !state.Decided,
                    "the first offer's acceptance cannot end the war on new terms");
                pair.Sync("Hold");
                var fresh = pair.Draft(new Decision { Kind = "terms-answer", Id = replacement, On = true });
                Assert.True(pair.Deliver(fresh).Error == null && state.Decided, "the new offer can be accepted");
            }
            else
            {
                Assert.True(pair.Deliver(original).Error == null && WarEnding.Accept(state) != null && !state.Decided,
                    "the guest declined before the host accepted");
                Assert.True(WarEnding.AskTerms(state) == null && state.WarWill.Offer.Id != offer, "another offer");
                int next = state.WarWill.Offer.Id;
                Assert.True(pair.Deliver(original).Error == null && state.WarWill.Offer.Id == next, "a duplicate cannot decline again");
            }
            pair.Sync("Hold");
            var displayed = pair.Guest.State;
            Assert.True(displayed.Decided == state.Decided && displayed.Victor == state.Victor &&
                displayed.WarWill.Offer?.Id == state.WarWill.Offer?.Id, "matching outcome or current offer");
        }
    }

    public static void AClosedMergeCannotBeReopenedByDelayedSorting()
    {
        foreach (bool guestFirst in new[] { false, true })
        {
            var (host, left) = MultiplayerSyncTests.AtSea();
            var right = GameMasterWorlds.AtSea(host, "Escort Flotilla 2", left.Position);
            var pair = new Pair(host, TestWorld.NewSim(c => c.fogOfWar = true));
            host.State.PendingMerge = new PendingMerge { FromId = left.Id, IntoId = right.Id };
            host.ReadPrompts = () => host.State.PendingMerge == null ? new MapPrompts() :
                new MapPrompts { MergeFrom = left.Id, MergeInto = right.Id };
            pair.Sync("Hold");
            var before = left.Ships.Select(s => s.Id).ToArray();
            var other = right.Ships.Select(s => s.Id).ToArray();
            var guestOrder = other.Concat(before).ToArray();
            var sort = pair.Draft(new Decision
            {
                Kind = "merge", Id = left.Id, Target = right.Id, On = true, Index = other.Length, Items = guestOrder
            });
            var late = pair.Draft(new Decision
            {
                Kind = "merge", Id = left.Id, Target = right.Id, On = true, Index = before.Length, Items = before.Concat(other).ToArray()
            });
            if (!guestFirst) host.Orders.EndMerge();
            Assert.True((pair.Deliver(sort).Error == null) == guestFirst && pair.Deliver(late).Error != null &&
                host.State.PendingMerge == null, "the first answer ended the merge");
            pair.Sync();
            foreach (var sim in new[] { host, pair.Guest })
            {
                int[] Ships(int id) => sim.State.TaskForces.Single(t => t.Id == id).Ships.Select(h => h.Id).ToArray();
                Assert.True(sim.State.PendingMerge == null && Ships(left.Id).SequenceEqual(guestFirst ? other : before) &&
                    Ships(right.Id).SequenceEqual(guestFirst ? before : other), "both seats keep the accepted sort or cancellation");
            }
        }
    }

    public static void ASecondMeetingOfTheSameGroupsNeedsItsOwnMergeDecision()
    {
        foreach (bool publish in new[] { false, true })
        {
            var (host, left) = MultiplayerSyncTests.AtSea();
            var right = GameMasterWorlds.AtSea(host, "Escort Flotilla 2", left.Position);
            var pair = new Pair(host, TestWorld.NewSim(c => c.fogOfWar = true));
            host.ReadPrompts = () => new MapPrompts { MergeFrom = left.Id, MergeInto = right.Id };
            Assert.True(host.Missions.Join(left, right) == null && host.State.PendingMerge != null, "first meeting");
            pair.Sync("Hold");
            var first = pair.Guest.State.PendingMerge;
            int phase = pair.Seat.Frame.PhaseId;
            var before = left.Ships.Select(h => h.Id).ToArray();
            var other = right.Ships.Select(h => h.Id).ToArray();
            Decision Sort() => new Decision
            {
                Kind = "merge", Id = left.Id, Target = right.Id, On = true,
                Items = other.Concat(before).ToArray(), Index = other.Length
            };
            Assert.True(pair.Guest.Decide(new Decision { Kind = "merge", Id = right.Id, Target = left.Id }) != null,
                "the guest cannot use this meeting to answer another pair");
            var missing = pair.Seat.Request("decision");
            missing.Type = GuestProjection.Pack(Sort());
            Assert.True(pair.Deliver(missing).Error != null && host.State.PendingMerge != null,
                "the group IDs alone cannot authorize a sort");
            var sort = pair.Draft(Sort());
            var cancel = pair.Draft(new Decision { Kind = "merge", Id = left.Id, Target = right.Id });

            // The host opens another sorting window before a map frame goes out.
            host.Orders.EndMerge();
            Assert.True(host.Missions.Join(left, right) == null, "second meeting");
            var second = host.State.PendingMerge;
            if (publish) pair.Sync("Hold");
            Assert.True(second != null && pair.Deliver(sort).Error != null && pair.Deliver(cancel).Error != null &&
                host.State.PendingMerge == second && before.SequenceEqual(left.Ships.Select(h => h.Id)) &&
                other.SequenceEqual(right.Ships.Select(h => h.Id)), "old sorting and cancellation leave the new meeting untouched");
            if (!publish) pair.Sync("Hold");
            Assert.True(pair.Seat.Frame.PhaseId == phase && pair.Guest.State.PendingMerge != null &&
                pair.Guest.State.PendingMerge != first, "new prompt in the same hold");
            Assert.True(pair.Deliver(pair.Draft(Sort())).Error == null && host.State.PendingMerge == null &&
                other.SequenceEqual(left.Ships.Select(h => h.Id)) && before.SequenceEqual(right.Ships.Select(h => h.Id)),
                "a fresh decision sorts the same groups");
        }
    }

    public static void NewChartEditsSurviveARejectedOrDelayedAcknowledgement()
    {
        foreach (bool conflict in new[] { true, false })
        {
            var pair = new Pair(TestWorld.NewSim(), TestWorld.NewSim());
            var seat = pair.Seat;
            pair.Sync();
            var pending = new List<MapRequest>();
            pair.Guest.SubmitOrder = request =>
            {
                Assert.True(seat.Pending.Track(request, 0), "one in-flight drawing");
                pending.Add(request);
            };
            var chart = seat.Chart;
            chart.Displayed("[]", "[]");
            var draft = new List<MapDrawing> { new MapDrawing { Kind = "Marker", Lat = 34, Lon = 128 } };
            chart.Update(pair.Guest, draft, "[]", false);
            var request = pending.Single();
            draft.Add(new MapDrawing { Kind = "Marker", Lat = 35, Lon = 129 });
            chart.Update(pair.Guest, draft, "[]", false);
            Assert.True(chart.InFlight && pending.Count == 1, "the newer draft waits");
            var first = GuestProjection.Unpack<Decision>(request.Type);
            Assert.True(first.Drawings.Count == 1, "the submitted snapshot is immutable");
            // The drawing layer lives in the game. Drive the real receipt and projection with its two possible outcomes.
            pair.Host.State.Drawings.Add(conflict ? new MapDrawing { Kind = "Marker", Lat = 36, Lon = 130 } : first.Drawings.Single());
            var reply = new MapReply { Session = request.Session, Number = request.Number, Revision = seat.Frame.Revision + 1,
                Error = conflict ? "Chart changed" : null };
            seat.Pending.Receive(reply);
            seat.Pending.Tick(seat.Frame, 10, seat.PresentedSync, _ => { });
            Assert.True(chart.InFlight, "the receipt waits for the matching picture");
            pair.Sync();
            seat.Pending.Tick(seat.Frame, 20, seat.PresentedSync, _ => { });
            var latest = GuestProjection.Pack(pair.Guest.State.Drawings);
            chart.Update(pair.Guest, draft, latest, true);
            if (conflict)
            {
                Assert.True(chart.Review && !chart.InFlight && pending.Count == 1, "the competing chart requires review");
                chart.Resolve(true);
                chart.Update(pair.Guest, draft, latest, false);
            }
            var sent = GuestProjection.Unpack<Decision>(pending.Last().Type);
            Assert.True(pending.Count == 2 && sent.Drawings.Count == 2 && sent.Key == MapLayers.Hash(latest),
                "both edits preserved against the exact reviewed chart");
            seat.Pending.Receive(reply);
            seat.Pending.Tick(seat.Frame, 30, seat.PresentedSync, _ => { });
            Assert.True(chart.InFlight, "a delayed duplicate cannot acknowledge the next draft");
        }
    }
}
