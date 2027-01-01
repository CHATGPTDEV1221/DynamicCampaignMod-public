using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // Operations (0.17: operations in phases, as Victory at Sea's; four of them): a named plan of
    // phases, offered FirstOperationHours into the campaign and then OperationCooldownHours after the last one was offered or
    // ended (OperationRetryHours when none fits), up to MaxOperations under way (0.19), the templates taken in turn
    // (TemplateOrder: the counter-offensive first), up to BoardSize that fit the situation offered together, one to take (OfferBoard):
    // - sea control: a barrier across the enemy's way to one of his ports (BarrierShare of the way from our nearest naval
    //   base, held HoldHours), his shipping raided (merchants bound there or met off it; only when some is bound there,
    //   at the offer and as the phase begins: NextPhase), then the port blockaded;
    // - amphibious: a port our landing forces can take blockaded, then taken; (rework G3) no port fits, a beach prepared, then a beachhead
    //   established (BeachLanding);
    // - convoy run: one of our convoys with ConvoyRunHours or more to go: its route ahead cleared by an ASW group, the
    //   convoy covered in, then its port defended (a warship group held there); (rework G3) a front short of supply first: one phase, a
    //   convoy escorted from a depot to the port feeding it (FrontEscort);
    // - fleet action: the capital ships of the enemy's strongest surface group sunk (one phase);
    // - (rework G3) counter-landing: never on a board: an enemy landing learnt of, its landing ships sunk, then its target held (OfferCounter).
    // ("Strike base" is left out until base combat is reworked.) Accepted, the first phase starts; each phase
    // done starts the next (Prime fits it to the situation then); the last done pays the operation's bonus. A phase
    // failed fails the operation (its penalty); a phase whose object is gone ends it, cancelled. ((Rework G7) An optional
    // phase, the strike an amphibious plan may open with (AdmiraltyPlans.Draft), does neither: the next phase begins.)
    internal sealed partial class Admiralty
    {
        public const double FirstOperationHours = 24, OperationCooldownHours = 48, OperationRetryHours = 12;
        // ((Rework G2) MaxOperations under way at a time; a board of BoardSize offers, one to choose, comes while fewer are under way and
        // none is on offer. RouteFactor: a route's length over the straight line, for a reach by miles. LowFuel, LowStock: the staff warns.)
        public const int MaxOperations = 2, BoardSize = 3;
        public const double RouteFactor = 1.25, LowFuel = 0.3, LowStock = 0.4, AtHandHours = 12;
        // ((Rework G3) A beach's preparing and landing; a front this short of supply (LandFronts.SupplyAt) gets the escort first; a
        // counter's landing ships to sink and the hours to hold the base after.)
        public const double BeachPrepareNm = 20, BeachPrepareHours = 12, BeachLandingDays = 10, FrontShort = 0.75, CounterHoldHours = 12;
        public const int CounterLandingShips = 2;
        // (Even with a port to take, a beach this often, where one fits. Settable for tests that need the port, 0 there.)
        public const double DefaultBeachChance = 0.25;
        public double BeachChance = DefaultBeachChance;
        // The templates in turn (0.19: the counter-offensive first): amphibious (a lost base of ours first: Invasions
        // .CaptureOffer), a convoy run, sea control, a fleet action.
        private static readonly OperationTemplate[] TemplateOrder = { OperationTemplate.Amphibious, OperationTemplate.ConvoyRun, OperationTemplate.SeaControl, OperationTemplate.FleetAction };
        public const double BarrierShare = 0.45, BarrierNm = 40, InterdictOffPortNm = 300, ClearRouteNm = 60;
        // (Rework A: 48 h before; a sixth, as convoys sail 6x on the map, Movement.ShipMapFactor: the same distance to go.)
        public const double ConvoyRunHours = 48 / Movement.ShipMapFactor;
        // An enemy group's believed position under the fog: a contact of ours up to EstimateContactHours old, else off by up to
        // EstimateNm; the area shown round it. ((Rework A) 6 h of game time kept, not a sixth.)
        public const double EstimateContactHours = 6, EstimateNm = 100, OperationAreaNm = 150;

        private static readonly string[] BlueNames = { "GRANITE", "TRIDENT", "IRON HAMMER", "BLUE HERON", "SEA LANCE", "STEEL NET", "KESTREL", "ANVIL", "NORTHERN WEDGE", "HALYARD" };
        private static readonly string[] RedNames = { "OKEAN", "SHKVAL", "METEL", "VOLNA", "UTYOS", "BURYA", "ZARYA", "GROM", "TAIFUN", "YAKOR" };

        // The code words of a side's operations (0.25: red is played in its own campaign; it was by the side's place in
        // campaign.json, the first side Western): the Soviet and Chinese names for a side with either nation, the Western for any other.
        public static string[] CodeNamesOf(SideDefinition side) =>
            side != null && side.nations.Any(n => n == "Soviet" || n == "China") ? RedNames : BlueNames;

        // ((Rework G2, plan section 6: "2-3 offers, the player chooses one") The staff's offers: up to BoardSize operations of different
        // templates, each about a different object (Ordered keeps two off one base), taken in turn. Fewer when fewer fit.)
        public List<AdmiraltyOperation> OfferBoard(string sideId)
        {
            SideView view = _view(sideId);
            var board = new List<AdmiraltyOperation>();
            List<OperationTemplate> turn = InTurn(sideId);
            // ((1.0.5, B6: in Theatre Commander it is offered to the player as an operation) Theatre
            // Commander: a lost base of his side (Invasions.WasOurs) that the amphibious operation's own rules let the staff offer: "Retake <base>",
            // first on the board, the amphibious operation's turn taken by it; the others in turn as ever. In Career his board is his superior's:
            // unchanged.)
            if (RetakeFirst && !InCareer && Offer(view, sideId, OperationTemplate.Amphibious, retake: true) is AdmiraltyOperation retake)
            {
                board.Add(retake);
                turn.Remove(OperationTemplate.Amphibious);
            }
            foreach (OperationTemplate template in turn)
                if (board.Count < BoardSize && Offer(view, sideId, template) is AdmiraltyOperation operation)
                    board.Add(operation);
            if (board.Count == 1)
                Propose(board[0]);
            else if (board.Count > 1)
                Offered(sideId, $"{Staff(sideId)} proposes {board.Count} operations: {string.Join(", ", board.Select(o => o.Name))}. Choose one (Admiralty panel).",
                    $"{Career.SuperiorName(_state)} proposes {board.Count} operations: {string.Join(", ", board.Select(o => o.Name))}. Choose one (Admiralty panel); refusing them all, or leaving them unanswered, counts as one refusal.");
            return board;
        }

        // The operation that fits the situation, offered; null when none does. `only`: that template alone (tests).
        public AdmiraltyOperation OfferOperation(string sideId, OperationTemplate? only = null)
        {
            SideView view = _view(sideId);
            foreach (OperationTemplate template in InTurn(sideId))
                if ((only == null || template == only) && Offer(view, sideId, template) is AdmiraltyOperation operation)
                {
                    Propose(operation);
                    return operation;
                }
            return null;
        }

        private void Propose(AdmiraltyOperation operation) =>
            Offered(operation.SideId, $"{Staff(operation.SideId)} proposes Operation {operation.Name}: {operation.Summary} Accept or decline (Admiralty panel).",
                $"{Career.SuperiorName(_state)} proposes Operation {operation.Name}: {operation.Summary} Accept or decline (Admiralty panel); declined or left unanswered, it counts as refused.");

        // The templates in turn, from the one after the side's last.
        private List<OperationTemplate> InTurn(string sideId)
        {
            // ((Audit L08) Those dropped long after they ended counted too: Admiralty.Prune.)
            int first = (_state.Operations.Count(o => o.SideId == sideId) + _state.AdmiraltyPruned.OperationsOf(sideId)) % TemplateOrder.Length;
            List<OperationTemplate> turn = Enumerable.Range(0, TemplateOrder.Length).Select(i => TemplateOrder[(first + i) % TemplateOrder.Length]).ToList();
            // ((Rework G10: the operation also comes on the board when one of his fronts is being pushed back) Ahead of the rest when one is (FrontSupportOffer), and no part of their rotation:
            // on every other board it is nothing and the four keep their turns.)
            turn.Insert(0, OperationTemplate.FrontSupport);
            return turn;
        }

        // A template's operation put on offer, if it fits the situation and our forces can get there in time (Reach); else null.
        // ((1.0.5, B6) `retake`: the amphibious operation on a lost base of the side's alone (OfferBoard).)
        private AdmiraltyOperation Offer(SideView view, string sideId, OperationTemplate template, bool retake = false)
        {
            (AdmiraltyOperation Operation, List<AdmiraltyOrder> Phases)? plan = template switch
            {
                OperationTemplate.SeaControl => SeaControl(view),
                OperationTemplate.Amphibious => Amphibious(view, retake),
                OperationTemplate.ConvoyRun => ConvoyRun(view),
                // ((Rework G10) Only when a front of ours is being pushed back; null is no fleet action in its place.)
                OperationTemplate.FrontSupport => FrontSupportOffer(view),
                OperationTemplate.FleetAction => FleetAction(view),
                _ => null,
            };
            // ((Rework G7) By the first phase that can't be gone without, should an optional strike lead: a strike can't vouch for a landing.)
            // ((Rework G10) Front support is by aircraft, weighed as it was drawn, never by the ships that could reach a front.)
            if (plan == null || template != OperationTemplate.FrontSupport && !Reach(view, plan.Value.Operation, plan.Value.Phases.FirstOrDefault(p => !p.Optional) ?? plan.Value.Phases[0]))
                return null;
            // (In Career the staff's board offers a fleet's post only what lies in its fleet's area (InHisArea), front support too.)
            if (!InHisArea(sideId, (plan.Value.Phases.FirstOrDefault(p => !p.Optional) ?? plan.Value.Phases[0]).Area))
                return null;
            return Register(plan.Value.Operation, plan.Value.Phases, sideId, template);
        }

        // An operation and its phases written down, on offer: its code word, its times, its rewards.
        private AdmiraltyOperation Register(AdmiraltyOperation operation, List<AdmiraltyOrder> phases, string sideId, OperationTemplate template)
        {
            operation.Id = _state.NextId();
            operation.SideId = sideId;
            operation.Template = template;
            string[] names = CodeNamesOf(_state.Definition.Side(sideId));
            int count = _state.Operations.Count(o => o.SideId == sideId) + _state.AdmiraltyPruned.OperationsOf(sideId);
            // The code words in turn, numbered once all have been used: GRANITE, ..., HALYARD, GRANITE 2.
            operation.Name = names[count % names.Length] + (count >= names.Length ? $" {count / names.Length + 1}" : "");
            operation.Status = OrderStatus.Offered;
            operation.Offered = _state.Now;
            operation.OfferLapses = _state.Now.AddHours(OfferHours);
            operation.BonusPoints *= RewardMultiplier;
            operation.BonusRenown *= RewardMultiplier;
            for (int p = 0; p < phases.Count; p++)
            {
                AdmiraltyOrder phase = phases[p];
                phase.Id = _state.NextId();
                phase.SideId = sideId;
                phase.OperationId = operation.Id;
                phase.Phase = p + 1;
                phase.Status = OrderStatus.Pending;
                phase.RewardPoints *= RewardMultiplier;
                phase.RewardRenown *= RewardMultiplier;
                phase.Offered = _state.Now;
                phase.Title = $"{operation.Name} phase {p + 1}: {phase.Title}";
                _state.AdmiraltyOrders.Add(phase);
                operation.Phases.Add(phase.Id);
            }
            _state.Operations.Add(operation);
            return operation;
        }

        // ((Rework G2, plan section 6: an operation the force can't reach in time is never offered; no named groups, the player
        // picks his own units, and a thin force is offered with a warning) Whether enough of the side's ships can be on the first phase's
        // ground in time: straight-line miles stretched by RouteFactor at the group's map speed, within the same sea, so no route is searched.
        // Holding an area takes HoldWarships, its hours inside the deadline; anything else, one group. Sets the operation's Warning.)
        private bool Reach(SideView view, AdmiraltyOperation operation, AdmiraltyOrder first)
        {
            bool hold = first.Kind == OrderKind.Barrier || first.Kind == OrderKind.Blockade || first.Kind == OrderKind.ClearRoute || first.Kind == OrderKind.PrepareBeach;
            // ((Rework G3) An escort from the first phase wants a warship.)
            bool escort = first.Kind == OrderKind.CoverConvoy, warships = hold || escort;
            // (And has to be with the convoy before it arrives: its time at sea less the hours with it, no slack.)
            double hours = first.DurationHours - (hold ? first.Required : escort ? CoverSlackHours + EscortNeededHours : 0);
            // ((Rework G4) In Career his command's groups: Counts.)
            List<TaskForce> inReach = _state.TaskForces
                .Where(t => Counts(view.SideId, t) && t.Convoy == null && t.Ships.Count > 0 && Arrives(t, first.Area, hours)).ToList();
            int ships = inReach.Sum(t => t.Ships.Count(s => !warships || HoldingWarship(s) && (first.Kind != OrderKind.ClearRoute || Asw(s))));
            if (ships < (hold ? HoldWarships : 1))
                return false;
            operation.Warning = Warning(view, first, inReach);
            return true;
        }

        private bool Arrives(TaskForce group, GeoPoint to, double hours) =>
            group.SpeedKnots > 0 && _nav?.SameSea(group.Position, to) != false
            && GeoPoint.DistanceNm(group.Position, to) * RouteFactor <= hours * group.SpeedKnots * Movement.MapFactor(group);

        // What the staff warns of, for the card and the briefing: the known enemy at the first phase's ground stronger than what we have at
        // hand (the groups AtHandHours away: over the whole phase nearly the whole fleet is in reach, and the warning would never come), most
        // of those short of fuel, the nearest port of ours to it short of stock. Null when none of these.
        private string Warning(SideView view, AdmiraltyOrder first, List<TaskForce> inReach)
        {
            var warnings = new List<string>();
            List<TaskForce> atHand = inReach.Where(t => Arrives(t, first.Area, AtHandHours)).ToList();
            double known = view.Enemies.Where(e => GeoPoint.DistanceNm(e.Position, first.Area) <= OperationAreaNm)
                .Sum(e => _state.Mover(e.MoverId) is TaskForce enemy && enemy.Convoy == null ? Strength(enemy) : 0);
            if (known > atHand.Sum(Strength))
                warnings.Add("The force at hand looks thin against the enemy known there.");
            if (atHand.Count(t => Logistics.FuelLevel(t) < LowFuel) * 2 > atHand.Count)
                warnings.Add("Most of the groups at hand are low on fuel.");
            if (view.Bases.Where(b => b.kind != BaseKind.AirBase).OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), first.Area)).FirstOrDefault() is BaseDefinition port
                && Logistics.Level(_state.StockOf(port.id), _state.TargetOf(port.id)) < LowStock)
                warnings.Add($"{port.name}, the nearest port, is short of stock.");
            return warnings.Count == 0 ? null : string.Join(" ", warnings);
        }

        public string Accept(AdmiraltyOperation operation)
        {
            if (operation.Status != OrderStatus.Offered)
                return "That offer is no longer open.";
            // ((Rework G3) The same test as the offers' in Update, for the map paused after a battle, no step since: what it was about
            // is gone (the landing sunk whole, its base lost) or over, the offer is moot, nothing paid or lost.)
            bool counter = operation.Template == OperationTemplate.CounterLanding;
            if (PhasesOf(operation).Any(Gone) || counter && (Done(PhasesOf(operation).First()) || FeintTurned(PhasesOf(operation).First())))
            {
                EndOperation(operation, OrderStatus.Lapsed, LapsedWhy(true), moot: true);
                return "What that offer was about is gone.";
            }
            // (A counter pays only for what is done under it: ships sunk before don't count.)
            if (counter)
                PhasesOf(operation).First().TargetHulls.RemoveAll(id => !_state.TaskForces.Any(t => t.Ships.Any(s => s.Id == id)));
            // ((Rework N4) A convoy run's named convoy sails now: SailRun; it can't, the operation is called off, nobody's fault.)
            if (operation.Template == OperationTemplate.ConvoyRun && !SailRun(operation))
            {
                operation.Status = OrderStatus.Active;
                operation.Issued = _state.Now;
                EndOperation(operation, OrderStatus.Cancelled, "The convoy could not be formed: nothing left to carry, or no way by sea.");
                return null;
            }
            operation.Status = OrderStatus.Active;
            operation.Issued = _state.Now;
            AdmiraltyOrder first = NextPhase(operation);
            if (first == null)
            {
                EndOperation(operation, OrderStatus.Cancelled, "None of its phases could begin: what they were about is gone.");
                return null;
            }
            Activate(first);
            _state.Tell(operation.SideId, $"Operation {operation.Name} under way. {first.Title}, due {TimeText.At(first.Deadline)}.", MessageKind.Admiralty, MessageLevel.Routine);
            // ((Rework G3) A counter to a landing stands apart from the board: nothing withdrawn, no cooldown.)
            if (operation.Template == OperationTemplate.CounterLanding)
                return null;
            // ((Rework G2) One chosen, the board's other offers are withdrawn, as declined, and the next board comes after the cooldown.)
            foreach (AdmiraltyOperation other in Board.Where(o => o.SideId == operation.SideId).ToList())
            {
                if (_state.Command?.HumanOnly == true) other.WithdrawnWithBoard = true;
                EndOperation(other, OrderStatus.Declined);
            }
            _state.NextOperation = _state.Now.AddHours(OperationCooldownHours);
            return null;
        }

        // The operation's next phase to begin; one moot as it would begin (a raid on shipping to a port none is bound for
        // any more) is dropped, said, at no cost.
        private AdmiraltyOrder NextPhase(AdmiraltyOperation operation)
        {
            foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(o => o.Status == OrderStatus.Pending).ToList())
            {
                // ((Rework G10) A Front support phase: its target picked now; none left or out of reach, dropped, said, at no cost.)
                if (phase.PickedAsItBegins)
                {
                    if (!(PickFrontPhase(phase) is string off))
                        return phase;
                    phase.Status = OrderStatus.Cancelled;
                    _state.Tell(operation.SideId, $"{phase.Title}: dropped, {off}.", MessageKind.Admiralty, MessageLevel.Routine);
                    continue;
                }
                // ((Rework N4) On the lanes: moot when the enemy has no lane into the port any more.)
                bool moot = phase.Kind == OrderKind.Interdict && phase.TargetId == 0 && phase.BaseId != null
                            && (phase.OnLanes ? !(_state.Base(phase.BaseId) is BaseDefinition port && LaneInto(phase.SideId, port))
                                : !_state.TaskForces.Any(t => t.SideId != phase.SideId && t.Convoy?.ToBaseId == phase.BaseId && t.Convoy.Merchants(t).Any()));
                if (!moot)
                    return phase;
                phase.Status = OrderStatus.Cancelled;
                _state.Tell(operation.SideId, $"{phase.Title}: dropped, no enemy shipping is bound for {_state.Base(phase.BaseId)?.name} now.", MessageKind.Admiralty, MessageLevel.Routine);
            }
            return null;
        }

        // ((Rework G4: a whole board as one) In Career a refusal: the counter to a landing at once, a board's offer once none of its
        // offers is left open.)
        public string Decline(AdmiraltyOperation operation)
        {
            if (operation.Status != OrderStatus.Offered)
                return "That offer is no longer open.";
            EndOperation(operation, OrderStatus.Declined);
            if (CareerOrder(operation.SideId) && (operation.Template == OperationTemplate.CounterLanding || !Board.Any(o => o.SideId == operation.SideId)))
            {
                CareerPoints(-OperationRefusedPoints, operation.Template == OperationTemplate.CounterLanding ? $"Operation {operation.Name} refused" : "The operations offered refused");
                _state.Tell(operation.SideId, $"{(operation.Template == OperationTemplate.CounterLanding ? $"Operation {operation.Name}" : "The operations offered")} refused. -{OperationRefusedPoints} promotion points.",
                    MessageKind.Admiralty, MessageLevel.Routine);
            }
            return null;
        }

        // A phase ended: the next begins, or the operation ends (done, failed or withdrawn). `why`: how the phase ended (End).
        private void OnPhaseEnded(AdmiraltyOrder phase, string why = null)
        {
            AdmiraltyOperation operation = OperationOf(phase);
            if (operation == null || operation.Status != OrderStatus.Active)
                return;
            // ((Rework G7: if it fails or runs out of time the landing goes on, the phase's reward is lost, nothing else) An optional phase
            // failed or withdrawn: the next begins, no failure, no penalty, no war will, no points lost.)
            if (phase.Optional && phase.Status != OrderStatus.Completed && NextPhase(operation) is AdmiraltyOrder after)
            {
                Activate(after);
                _state.Tell(operation.SideId, $"{after.Title}, due {TimeText.At(after.Deadline)}.", MessageKind.Admiralty);
                return;
            }
            // ((Rework G10: none left or out of reach drops that phase, never failing the operation) A Front support phase whose target went (its junction overrun) is dropped like one
            // that had none: the next begins. Not when his post changed, which takes the whole operation.)
            if (operation.Template == OperationTemplate.FrontSupport && phase.Status == OrderStatus.Cancelled && !_postChanged && NextPhase(operation) is AdmiraltyOrder instead)
            {
                Activate(instead);
                _state.Tell(operation.SideId, $"{instead.Title}, due {TimeText.At(instead.Deadline)}.", MessageKind.Admiralty);
                return;
            }
            if (phase.Status == OrderStatus.Completed)
            {
                AdmiraltyOrder next = NextPhase(operation);
                if (next == null)
                {
                    string done = operation.Phases.Count == 1 ? $"Done: {PhaseName(phase)}." : $"{PhasesDone(operation)}; the last was {PhaseName(phase)}.";
                    // ((Rework G10) Front support's phases say it all, each in its line of the paper.)
                    if (operation.Template == OperationTemplate.FrontSupport && PhasesOf(operation).All(p => p.Status == OrderStatus.Completed))
                    {
                        EndOperation(operation, OrderStatus.Completed, "");
                        return;
                    }
                    EndOperation(operation, OrderStatus.Completed, $"{done} {why ?? ""}".TrimEnd());
                    return;
                }
                // (0.25, the Admiralty outcome paper) A phase done with another to come stays a notice (the next phase's own, with its
                // time): the paper comes when the whole operation ends.
                Activate(next);
                _state.Tell(operation.SideId, $"{next.Title}, due {TimeText.At(next.Deadline)}.", MessageKind.Admiralty);
                return;
            }
            // ((Rework G11, Ivy Bells) A planned tap not laid: the phase's message and a LAPSED row, no paper.)
            if (operation.Template == OperationTemplate.CableTap && phase.Status == OrderStatus.Lapsed)
            {
                EndOperation(operation, OrderStatus.Lapsed, why, quiet: true);
                return;
            }
            EndOperation(operation, phase.Status == OrderStatus.Failed && !phase.Optional ? OrderStatus.Failed : OrderStatus.Cancelled,
                         $"Phase {phase.Phase}, {PhaseName(phase)}, {(phase.Status == OrderStatus.Failed ? "failed" : "was withdrawn")}. {why ?? "Its object is gone."}");
        }

        // `why`: how it came to end, for its outcome paper (null: by its status alone); `moot`: an offer lapsed because what it was about
        // was gone before it was answered.
        // `quiet`: (rework G2) no message and no paper: a board's other offers lapsing with the first.
        private void EndOperation(AdmiraltyOperation operation, OrderStatus status, string why = null, bool moot = false, bool quiet = false)
        {
            operation.Status = status;
            // ((Rework G8, G8a: none for 7 days after) A planned insertion ended any way, called off or withdrawn too (its
            // phase then never reaches End): the next not before a week after.)
            if (operation.Template == OperationTemplate.SealInsertion)
                _state.Seal.NextOffer = _state.Now.AddDays(SealGapDays);
            foreach (AdmiraltyOrder pending in PhasesOf(operation).Where(o => o.Status == OrderStatus.Pending))
                pending.Status = status == OrderStatus.Declined || status == OrderStatus.Lapsed ? status : OrderStatus.Cancelled;
            string sideId = operation.SideId;
            int points = _state.PointsOf(sideId), renown = _state.RenownOf(sideId);
            // (0.25, the Admiralty outcome paper) Ended (not declined), the player's operation gets its paper: its message stays in the
            // feed, routine, and the notice of the phase that ended it with it (_phaseTold, End).
            bool papered = !quiet && Papered(sideId, status);
            MessageLevel level = papered ? MessageLevel.Routine : MessageLevel.Notice;
            if (papered)
                _state.Quiet(_phaseTold);
            _phaseTold = null;
            // ((Rework D1) The player's operation done or failed, in his side's war will: +5 or -5; called off or lapsed, nothing.)
            // ((Rework G11, Ivy Bells) A planned cable tap leaves war will alone: what it brings is what the cable tells.)
            // ((Rework G8) Nor a planned insertion carried out in part: no pay, SealPartOf.)
            bool sealPart = status == OrderStatus.Completed && SealPartOf(operation);
            if (_state.IsPlayerSide(sideId) && (status == OrderStatus.Completed || status == OrderStatus.Failed) && operation.Template != OperationTemplate.CableTap && !sealPart)
                WarWill.Operation(_state, sideId, $"Operation {operation.Name} {(status == OrderStatus.Completed ? "accomplished" : "failed")}", status == OrderStatus.Completed,
                                 handed: operation.HandedTo != 0);
            // ((Rework G4) In Career promotion points, no renown.)
            bool career = CareerOrder(sideId);
            int promotion = CareerEnded(operation, status, moot, quiet);
            string earned = promotion != 0 ? $" {promotion:+0;-0} promotion points." : "";
            switch (status)
            {
                case OrderStatus.Completed:
                    _state.Points[sideId] = _state.PointsOf(sideId) + operation.BonusPoints;
                    if (!career)
                        _state.Renown[sideId] = _state.RenownOf(sideId) + operation.BonusRenown;
                    _state.Tell(sideId, sealPart ? $"Operation {operation.Name} carried out in part: the boat was lost. No pay."
                        : operation.Template == OperationTemplate.CableTap ? $"Operation {operation.Name} accomplished.{earned}"
                        : career ? $"Operation {operation.Name} accomplished. +{operation.BonusPoints} points.{earned}"
                        : $"Operation {operation.Name} accomplished. +{operation.BonusPoints} points, +{operation.BonusRenown} renown.", MessageKind.Admiralty, level);
                    break;
                case OrderStatus.Failed:
                    if (!career)
                        _state.Renown[sideId] = Math.Max(0, _state.RenownOf(sideId) - operation.PenaltyRenown);
                    _state.Tell(sideId, career ? $"Operation {operation.Name} has failed.{earned}" : $"Operation {operation.Name} has failed. -{operation.PenaltyRenown} renown.", MessageKind.Admiralty, level);
                    break;
                case OrderStatus.Cancelled:
                    _state.Tell(sideId, _postChanged ? $"Operation {operation.Name} withdrawn: your command changed." : $"Operation {operation.Name} called off: its object is gone.", MessageKind.Admiralty, level);
                    break;
                case OrderStatus.Lapsed when !quiet:
                    _state.Tell(sideId, !career ? $"{Staff(sideId)}'s offer lapsed: Operation {operation.Name}." : moot ? $"The offer lapsed: Operation {operation.Name} (what it was about is gone)."
                        : $"The offer lapsed unanswered: Operation {operation.Name}.{earned}", MessageKind.Admiralty, MessageLevel.Routine);
                    break;
            }
            if (papered)
                Paper(operation, status, why, _state.PointsOf(sideId) - points, _state.RenownOf(sideId) - renown, moot, career, promotion, sealPart);
            // ((Rework G5) Nor a planned one: it stands apart from the board.)
            if (operation.Template != OperationTemplate.CounterLanding && !operation.Planned)
                _state.NextOperation = _state.Now.AddHours(status == OrderStatus.Declined || status == OrderStatus.Lapsed ? OperationCooldownHours / 2 : OperationCooldownHours);
        }

        // A phase fitted to the situation as it starts: a cover's time from where its convoy is now; a route to clear
        // ahead of it; a fleet action's area where the enemy is believed now. ((Rework G10) A Front support phase is fitted a step before, in NextPhase (PickFrontPhase): whether it can
        // begin at all depends on what is left to aim it at.)
        private void Prime(AdmiraltyOrder order)
        {
            TaskForce target = order.TargetId != 0 ? _state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) : null;
            if (target == null)
                return;
            switch (order.Kind)
            {
                case OrderKind.CoverConvoy when order.OperationId != 0:
                    order.DurationHours = HoursToGo(target) + CoverSlackHours;
                    order.Area = target.Position;
                    break;
                case OrderKind.ClearRoute:
                    order.Area = AheadOf(target, 0.4);
                    break;
                case OrderKind.FleetAction:
                    order.Area = Believed(target, order.SideId).Where;
                    break;
            }
        }

        // Where the Admiralty believes an enemy group is, and whether it knows its make-up: without the fog of war, where
        // it is; under it, a fresh contact of ours on it (its make-up if identified), else a rough fix (national means),
        // off by up to EstimateNm (inside OperationAreaNm), the same all day.
        private (GeoPoint Where, bool Known) Believed(TaskForce enemy, string sideId)
        {
            if (!_state.Definition.fogOfWar)
                return (enemy.Position, true);
            if (_state.IntelOf(sideId).Contacts.TryGetValue(enemy.Id, out Contact c) && (_state.Now - c.LastSeen).TotalHours <= EstimateContactHours)
                return (c.Position, c.Identified);
            var rng = new Random(Seed($"estimate:{enemy.Id}:{_state.Now:yyyyMMdd}"));
            // (0.24.2) Never ashore: the nearest sea (NavGrid.AtSea).
            GeoPoint rough = GeoPoint.Offset(enemy.Position, rng.NextDouble() * 360, rng.NextDouble() * EstimateNm);
            return (_nav?.AtSea(rough) ?? rough, false);
        }

        // A point `share` of the way along a group's route from where it is.
        private static GeoPoint AheadOf(TaskForce taskForce, double share)
        {
            var points = new List<GeoPoint> { taskForce.Position };
            points.AddRange(taskForce.Route.Select(r => r.Point));
            double total = 0;
            for (int i = 1; i < points.Count; i++)
                total += GeoPoint.DistanceNm(points[i - 1], points[i]);
            double left = total * share;
            for (int i = 1; i < points.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(points[i - 1], points[i]);
                if (leg >= left)
                    return GeoPoint.Offset(points[i - 1], GeoPoint.BearingDeg(points[i - 1], points[i]), left);
                left -= leg;
            }
            return points[points.Count - 1];
        }

        // --- Templates -----------------------------------------------------------------------------------

        private BaseDefinition NearestNaval(SideView view, GeoPoint p) =>
            view.Bases.Where(b => b.kind == BaseKind.NavalBase).OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), p)).FirstOrDefault();

        // An enemy port (not an airfield) within BlockadeReachNm of our naval bases, not the object of an order already,
        // nor turned down lately; the nearest of the three nearest, in turn by day.
        private BaseDefinition EnemyPort(SideView view)
        {
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            return _state.Definition.bases
                .Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) != null && _state.OwnerOf(b.id) != view.SideId
                            && !RecentlyRefused(OrderKind.Blockade, 0, b.id) && !Ordered(0, b.id))
                .Select(b => (Base: b, Nm: ours.Count == 0 ? double.MaxValue : ours.Min(p => GeoPoint.DistanceNm(p, _state.Position(b)))))
                .Where(x => x.Nm <= BlockadeReachNm)
                .OrderBy(x => x.Nm)
                .Take(3)
                .OrderBy(x => (x.Base.id.Length * 31 + _state.Now.DayOfYear) % 7)
                .Select(x => x.Base)
                .FirstOrDefault();
        }

        private AdmiraltyOrder BlockadePhase(BaseDefinition port) => new AdmiraltyOrder
        {
            Kind = OrderKind.Blockade,
            Title = $"blockade {port.name}",
            Briefing = $"Keep {HoldWarships} warships or more within {BlockadeNm:0} nm of {port.name} for {HoldHours:0} hours in all within {BlockadeDays:0} days.",
            DurationHours = BlockadeDays * 24,
            BaseId = port.id,
            Area = _state.Position(port),
            AreaNm = BlockadeNm,
            Required = (int)HoldHours,
            RewardPoints = 50,
            RewardRenown = 40,
        };

        // An enemy surface group at sea (a group in port can't be found and brought to battle), of `minShips` or more.
        private bool FleetAtSea(TaskForce t, string sideId, int minShips) =>
            t.SideId != sideId && t.AtSea && t.Convoy == null && t.Ships.Count >= minShips && !t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));

        private (AdmiraltyOperation, List<AdmiraltyOrder>)? SeaControl(SideView view) => SeaControlOn(view, EnemyPort(view));

        // ((Rework G5) On a port given: the staff's (EnemyPort) or the player's plan (AdmiraltyPlans).)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? SeaControlOn(SideView view, BaseDefinition port)
        {
            BaseDefinition home = port != null ? NearestNaval(view, _state.Position(port)) : null;
            if (port == null || home == null)
                return null;
            GeoPoint from = _state.Position(home), to = _state.Position(port);
            GeoPoint line = GeoPoint.Offset(from, GeoPoint.BearingDeg(from, to), GeoPoint.DistanceNm(from, to) * BarrierShare);
            if (!_nav.TrySnapToSea(line, out GeoPoint barrier))
                return null;
            var phases = new List<AdmiraltyOrder>
            {
                new AdmiraltyOrder
                {
                    Kind = OrderKind.Barrier,
                    Title = $"barrier {_battles.Where(barrier)}",
                    Briefing = $"Keep {HoldWarships} warships or more within {BarrierNm:0} nm of the barrier point for {HoldHours:0} hours in all within {BlockadeDays:0} days: "
                               + $"close the way between {home.name} and {port.name}.",
                    DurationHours = BlockadeDays * 24,
                    Area = barrier,
                    AreaNm = BarrierNm,
                    Required = (int)HoldHours,
                    RewardPoints = 40,
                    RewardRenown = 30,
                },
            };
            // His shipping raided only when some is bound there (else that phase is left out). ((Rework N4) His shipping is his supply lanes
            // now (both sides see them): the phase when he has a lane into the port, in tonnes sunk on the lanes into it, AdmiraltyLanes.)
            if (LaneInto(view.SideId, port))
            {
                int tonnes = LaneTonnesRequired(_state.OwnerOf(port.id));
                phases.Add(new AdmiraltyOrder
                {
                    Kind = OrderKind.Interdict,
                    Title = $"raid shipping to {port.name}",
                    Briefing = $"Sink about {Lanes.AboutTonnes(tonnes)} of the shipping on the enemy's supply lanes into {port.name} within {InterdictDays + 1:0} days: "
                               + "submarines or surface groups on those lanes attack their traffic, and the traffic met in battle there counts too.",
                    DurationHours = (InterdictDays + 1) * 24,
                    BaseId = port.id,
                    Area = to,
                    AreaNm = InterdictOffPortNm,
                    Required = tonnes,
                    OnLanes = true,
                    RewardPoints = 50,
                    RewardRenown = 35,
                });
            }
            bool shipping = phases.Any(p => p.Kind == OrderKind.Interdict);
            phases.Add(BlockadePhase(port));
            return (new AdmiraltyOperation
            {
                Summary = $"take control of the sea between {home.name} and {port.name}: a barrier, {(shipping ? "enemy shipping raided, " : "")}then {port.name} blockaded.",
                BonusPoints = 80,
                BonusRenown = 60,
                PenaltyRenown = 40,
            }, phases);
        }

        // ((1.0.5, B6) `retake`: only a lost base of the side's (Invasions.WasOurs), no beach in its place, named "retake <base>" (RetakeWords).)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? Amphibious(SideView view, bool retake = false)
        {
            // Not a base ordered already or just refused, (0.25) nor one the war plan holds (AdmiraltyWarPlan). (0.25, audit F52: the one
            // best base was taken and the operation dropped when it was one of those, so in Red Tide's first weeks, the plan holding
            // Tsoying, White Beach and Chinhae, none came at all) The best base that is none of them.
            // ((Rework G4) In Career the best base a landing group of his command can take (HisLanding, within a capture's 10 days).)
            AdmiraltyOrder capture = CaptureCandidate?.Invoke(view, b => (!retake || Invasions.WasOurs(b, view.SideId)) && !Ordered(0, b.id) && !RecentlyRefused(OrderKind.CapturePort, 0, b.id) && !WarPlanHolds(b.id)
                                                                         && HisLanding(view.SideId, b, CaptureHours));
            BaseDefinition port = capture != null ? _state.Base(capture.BaseId) : null;
            if (retake)
                return port == null ? null : RetakeWords(port, AmphibiousOn(port, capture));
            // ((Rework G3) No port fits: a beach, where there is a land war. A port fits: a beach all the same BeachChance
            // of the time, rolled once per side and hour (a stable seed), the port when no beach fits; never instead of retaking a base of
            // ours (retakes first, the 0.19 counter-offensive).)
            if (port == null)
                return BeachLanding(view);
            if (!Invasions.WasOurs(port, view.SideId) && BeachChance > 0
                && new Random(Seed("beach:" + view.SideId + ":" + _state.Now.ToString("yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture))).NextDouble() < BeachChance
                && BeachLanding(view) is { } beach)
                return beach;
            // ((1.0.5, B6) A lost base of ours offered at the amphibious turn (or alone, OfferOperation) in Theatre Commander: the
            // retake's words too, so that the card's kind (RetakeName), its landing phase and its summary agree. Career's board unchanged.)
            return !InCareer && Invasions.WasOurs(port, view.SideId) ? RetakeWords(port, AmphibiousOn(port, capture)) : AmphibiousOn(port, capture);
        }

        // ((Rework G5) A port's landing on its capture order (Invasions.CaptureOffer): the staff's or the player's plan.)
        private (AdmiraltyOperation, List<AdmiraltyOrder>) AmphibiousOn(BaseDefinition port, AdmiraltyOrder capture)
        {
            var phases = new List<AdmiraltyOrder> { BlockadePhase(port) };
            capture.Title = $"take {port.name}";
            capture.RewardPoints = 120;
            capture.RewardRenown = 80;
            capture.PenaltyRenown = 0;
            phases.Add(capture);
            return (new AdmiraltyOperation
            {
                Summary = $"take {port.name} from the sea: the port blockaded, then a landing.",
                BonusPoints = 120,
                BonusRenown = 90,
                PenaltyRenown = 50,
            }, phases);
        }

        // ((1.0.5, B6) The board's retake: the amphibious operation's own words with "retake" for "take", and, when the day it changed hands is
        // known (CampaignState.CapturedAt: a base taken at the campaign's start has none), "<base> fell to the enemy on <day>.")
        // ((1.0.5, B6) An amphibious operation of his on a lost base of his side's: "Retake <base>", for the board card's kind (in place of
        // "Amphibious") in Theatre Commander; null for any other, and in Career, where his board is his superior's, unchanged.)
        public string RetakeName(AdmiraltyOperation operation) =>
            !InCareer && operation?.Template == OperationTemplate.Amphibious && PhasesOf(operation).FirstOrDefault(p => p.Kind == OrderKind.CapturePort) is AdmiraltyOrder capture
            && _state.Base(capture.BaseId) is BaseDefinition b && Invasions.WasOurs(b, operation.SideId) ? $"Retake {b.name}" : null;

        private (AdmiraltyOperation, List<AdmiraltyOrder>) RetakeWords(BaseDefinition port, (AdmiraltyOperation Operation, List<AdmiraltyOrder> Phases) plan)
        {
            plan.Phases.Last().Title = $"retake {port.name}";
            plan.Operation.Summary = $"retake {port.name} from the sea: the port blockaded, then a landing."
                                     + (_state.CapturedAt.TryGetValue(port.id, out DateTime fell) ? $" {port.name} fell to the enemy on {TimeText.Day(fell)}." : "");
            return plan;
        }

        // ((Rework G3: the Amphibious operation's variant "bombard, then land": no port to take, the staff's beach, Invasions.BeachOffer)
        // A warship group off the beach, then the beachhead established; the same pay as a port's.)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? BeachLanding(SideView view)
        {
            if (Landings == null)
                return null;
            bool Free(LandCell c) => !Ours.Any(o => o.CellId == c.Id && (Open(o.Status) || o.Status == OrderStatus.Pending
                                                   || (o.Status == OrderStatus.Declined || o.Status == OrderStatus.Lapsed) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours));
            // (The first beach a group with battalions aboard can get to, and the warships. Any battalions: no minimum, a
            // thin landing makes a weak division on the front.)
            foreach (var (cell, _, sea) in Landings.BeachOffers(view, Free))
                // ((Rework G4) In Career a group of his command's: Counts.)
                if (_state.TaskForces.Any(t => Counts(view.SideId, t) && t.Convoy == null && Landings.Battalions(t) > 0 && Arrives(t, sea, BeachLandingDays * 24))
                    && BeachPlan(view, cell, sea) is { } plan && Reach(view, plan.Item1, plan.Item2[0]))
                    return plan;
            return null;
        }

        private (AdmiraltyOperation, List<AdmiraltyOrder>)? BeachPlan(SideView view, LandCell cell, GeoPoint sea)
        {
            string place = Landings.BeachPlace(cell.Id);
            var phases = new List<AdmiraltyOrder>
            {
                new AdmiraltyOrder
                {
                    Kind = OrderKind.PrepareBeach,
                    Title = $"prepare the beach {place}",
                    Briefing = $"Keep {HoldWarships} warships or more within {BeachPrepareNm:0} nm of the beach {place} for {BeachPrepareHours:0} hours in all within {BlockadeDays:0} days, "
                               + "so the landing finds its approaches clear.",
                    DurationHours = BlockadeDays * 24,
                    CellId = cell.Id,
                    Area = sea,
                    AreaNm = BeachPrepareNm,
                    Required = (int)BeachPrepareHours,
                    RewardPoints = 50,
                    RewardRenown = 40,
                },
                new AdmiraltyOrder
                {
                    Kind = OrderKind.LandBeach,
                    Title = $"land on the beach {place}",
                    Briefing = $"Establish a beachhead {place} ({Landings.BeachOutlook(cell)}; any divisions there are unknown until seen) within {BeachLandingDays:0} days: "
                               + $"a group with battalions aboard (select it and right-click the coast: Land on this beach; the more it lands, the stronger the division ashore), the battle for the beach, "
                               + $"then {Invasions.BeachUnloadHours:0} h unloading over it. Any beach within {BeachPrepareNm:0} nm of the marked point will do.",
                    DurationHours = BeachLandingDays * 24,
                    CellId = cell.Id,
                    Area = sea,
                    AreaNm = Invasions.BeachNm,
                    Required = 1,
                    RewardPoints = 120,
                    RewardRenown = 80,
                },
            };
            return (new AdmiraltyOperation
            {
                Summary = $"open a new front from the sea: the beach {place} prepared, then a landing.",
                BonusPoints = 120,
                BonusRenown = 90,
                PenaltyRenown = 50,
            }, phases);
        }

        // ((Rework G3: with no routine convoys any more, an escort mission of an allied convoy from A to B; the Convoy
        // run's variant) The hungriest port feeding one of our fronts (LandFronts.FrontPorts, under FrontShort): one phase, a convoy from its
        // depot to the port, escorted. It forms when the operation is accepted (SailRun), and its arrival is the front's boost (ConvoyArrived).)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? FrontEscort(SideView view)
        {
            string side = view.SideId;
            if (Landings?.Fronts?.On != true || Lanes == null || Flow == null || Flow.TonnageOf(side) < Supply.MerchantsPerConvoy * Flow.MerchantTonnageOf(side))
                return null;
            foreach (var (port, front, supply) in Landings.Fronts.FrontPorts(side).Where(p => p.Supply < FrontShort))
            {
                if (_state.IsDepot(port) || Ordered(0, port.id) || RecentlyRefused(OrderKind.CoverConvoy, 0, port.id) || !(Supply.SourceOf(_state, port) is BaseDefinition depot)
                    || RunCargo(port, depot, _supply.Shortfall(port, always: true)).IsEmpty)
                    continue;
                List<GeoPoint> way = _nav.FindPath(_state.Position(depot), _state.Position(port));
                // (As any run: a short hop leaves no time to join the convoy, and failing it costs renown.)
                if (way == null || way.Count < 2 || NavGrid.LengthNm(way) / LaneFlow.MapKnots < ConvoyRunHours)
                    continue;
                int merchants = Supply.MerchantsPerConvoy, required = (int)Math.Ceiling(merchants * 2 / 3.0);
                var escort = new AdmiraltyOrder
                {
                    Kind = OrderKind.CoverConvoy,
                    Title = $"escort the run's convoy to {port.name}",
                    Briefing = $"See the run's convoy from {depot.name} into {port.name} with at least {required} of its {merchants} merchants, a warship group of ours within "
                               + $"{EscortNm:0} nm of it for {TimeText.Span(EscortNeededHours)} on the way. Its arrival raises the {front} front's supply by up to "
                               + $"{100 * LandBattle.ConvoyBoost:0} % for {LandBattle.ConvoyBoostHours:0} h.",
                    DurationHours = NavGrid.LengthNm(way) / LaneFlow.MapKnots + CoverSlackHours,
                    BaseId = port.id,
                    TargetShips = merchants,
                    Area = _state.Position(depot),
                    AreaNm = EscortNm,
                    Required = required,
                    RewardPoints = 60,
                    RewardRenown = 45,
                };
                var operation = new AdmiraltyOperation
                {
                    Summary = $"escort a convoy from {depot.name} to {port.name}, which feeds the {front} front (supply {100 * supply:0} %): the convoy sails when you accept.",
                    BonusPoints = 60,
                    BonusRenown = 45,
                    PenaltyRenown = 30,
                };
                // (Out of reach: the next port, or the ordinary run.)
                if (Reach(view, operation, escort))
                    return (operation, new List<AdmiraltyOrder> { escort });
            }
            return null;
        }

        // ((Rework G3: a two-phase counter operation) An enemy landing that has sailed, learnt of (Watch; its opening landings keep their
        // lone order, as the war's first hours are written round it): the Defend order made the first phase, some of its landing ships sunk or
        // the landing stopped, then the base held. It stands apart from the board (Board).)
        private void OfferCounter(AdmiraltyOrder defend, TaskForce landing, string sideId)
        {
            BaseDefinition target = _state.Base(defend.BaseId);
            List<int> ships = landing.Ships.Where(s => _state.Definition.ground.lift.TryGetValue(s.UnitIni, out int lift) && lift > 0).Select(s => s.Id).ToList();
            defend.Title = $"stop the landing at {target.name}";
            // (Always the same number, which tells nothing of its size: fewer aboard, the last one sunk stops the landing all the same, Done.)
            defend.Required = CounterLandingShips;
            defend.TargetHulls.AddRange(ships);
            defend.Briefing = $"{defend.IntelReport} An assault on {target.name} is expected. Within {DefendDays:0} days sink {defend.Required} of its landing ships, or stop it. "
                              + $"If {target.name} falls, the operation fails.";
            defend.PenaltyRenown = 0;
            var hold = new AdmiraltyOrder
            {
                Kind = OrderKind.DefendBase,
                Title = $"hold {target.name}",
                Briefing = $"Keep {HoldWarships} warships or more at sea within {BlockadeNm:0} nm of {target.name} for {CounterHoldHours:0} hours in all within 2 days.",
                DurationHours = 48,
                BaseId = target.id,
                Area = _state.Position(target),
                AreaNm = BlockadeNm,
                Required = (int)CounterHoldHours,
                RewardPoints = 30,
                RewardRenown = 25,
            };
            var operation = new AdmiraltyOperation
            {
                Summary = $"break up the enemy landing bound for {target.name} at sea, then hold {target.name}.",
                BonusPoints = 40,
                BonusRenown = 30,
                PenaltyRenown = 30,
            };
            List<TaskForce> ours = _state.TaskForces.Where(t => Counts(sideId, t) && t.Convoy == null && t.Ships.Count > 0 && Arrives(t, defend.Area, defend.DurationHours)).ToList();
            string warning = Warning(_view(sideId), defend, ours);
            var phases = new List<AdmiraltyOrder> { defend, hold };
            // (Submarines and aircraft can do the first phase; the second wants surface warships.)
            // ((1.0.1 orders: "save Iceland" asked a patrol aircraft's command for 3 warships off Iceland) In Career, a hold his post can't
            // man is not offered: the landing to stop alone. As Theatre Commander, said in the warning as before.)
            if (ours.Sum(t => t.Ships.Count(HoldingWarship)) < HoldWarships)
            {
                if (CareerOrder(sideId))
                {
                    phases.Remove(hold);
                    operation.Summary = $"break up the enemy landing bound for {target.name} at sea.";
                }
                else
                    warning = $"{warning} We have too few warships in reach to hold {target.name} afterwards.".TrimStart();
            }
            operation.Warning = warning;
            Propose(Register(operation, phases, sideId, OperationTemplate.CounterLanding));
        }

        private (AdmiraltyOperation, List<AdmiraltyOrder>)? ConvoyRun(SideView view)
        {
            TaskForce convoy = _supply.ConvoysOf(view.SideId)
                .Where(c => c.AtSea && c.Convoy.Phase == ConvoyPhase.Outbound && HoursToGo(c) >= ConvoyRunHours && !Ordered(c.Id, null) && !RecentlyRefused(OrderKind.CoverConvoy, c.Id, null))
                .OrderByDescending(c => c.Convoy.Merchants(c).Count()).FirstOrDefault();
            // ((Rework G3) None at sea, a front short of supply first.)
            if (convoy == null && FrontEscort(view) is { } escort)
                return escort;
            BaseDefinition to = convoy != null ? _state.Base(convoy.Convoy.ToBaseId) : null;
            // ((Rework N4) None at sea (the routine convoys are retired): a named convoy planned for a base of ours behind a weak lane or
            // short of stock, sailing when the operation is accepted (AdmiraltyLanes: RunPlan, SailRun); its phases name "the run's convoy"
            // until then, and are aimed at it as it sails.)
            BaseDefinition planned = null;
            if (convoy == null && RunPlan(view.SideId) is { } plan)
            {
                to = plan.To;
                planned = plan.Depot;
            }
            if (to == null)
                return null;
            return ConvoyRunOn(convoy, to, planned);
        }

        // ((Rework G5) A run on its convoy at sea, or to a base of ours from its depot (`planned`, the convoy sailing when it starts: SailRun):
        // the staff's or the player's plan.)
        private (AdmiraltyOperation, List<AdmiraltyOrder>) ConvoyRunOn(TaskForce convoy, BaseDefinition to, BaseDefinition planned)
        {
            int merchants = convoy != null ? convoy.Convoy.Merchants(convoy).Count() : Supply.MerchantsPerConvoy;
            string name = convoy != null ? convoy.Name.Split(':')[0] : "the run's convoy";
            List<GeoPoint> way = convoy == null ? _nav.FindPath(_state.Position(planned), _state.Position(to)) : null;
            GeoPoint routeAhead = convoy != null ? AheadOf(convoy, 0.4) : way != null && way.Count >= 2 ? Along(way, 0.4) : _state.Position(to);
            var phases = new List<AdmiraltyOrder>
            {
                new AdmiraltyOrder
                {
                    Kind = OrderKind.ClearRoute,
                    Title = $"clear the route of {name}",
                    Briefing = $"Keep {HoldWarships} anti-submarine ships or more within {ClearRouteNm:0} nm of the route ahead of {name} for 6 hours within a day.",
                    DurationHours = 24,
                    TargetId = convoy?.Id ?? 0,
                    BaseId = convoy == null ? to.id : null,
                    Area = routeAhead,
                    AreaNm = ClearRouteNm,
                    Required = 6,
                    RewardPoints = 30,
                    RewardRenown = 20,
                },
                new AdmiraltyOrder
                {
                    Kind = OrderKind.CoverConvoy,
                    Title = $"escort {name} to {to.name}",
                    Briefing = $"See {name} into {to.name} with at least {(int)Math.Ceiling(merchants * 2 / 3.0)} of its {merchants} merchants, "
                               + $"a warship group of ours within {EscortNm:0} nm of it for {TimeText.Span(EscortNeededHours)} on the way.",
                    DurationHours = (convoy != null ? HoursToGo(convoy) : (way != null ? NavGrid.LengthNm(way) : 0) / LaneFlow.MapKnots) + CoverSlackHours,
                    TargetId = convoy?.Id ?? 0,
                    BaseId = convoy == null ? to.id : null,
                    TargetShips = merchants,
                    Area = convoy?.Position ?? _state.Position(planned),
                    AreaNm = EscortNm,
                    Required = (int)Math.Ceiling(merchants * 2 / 3.0),
                    RewardPoints = 40,
                    RewardRenown = 30,
                },
                new AdmiraltyOrder
                {
                    Kind = OrderKind.DefendBase,
                    Title = $"defend {to.name}",
                    Briefing = $"Keep {HoldWarships} warships or more at sea within {BlockadeNm:0} nm of {to.name} for {HoldHours:0} hours in all within 2 days.",
                    DurationHours = 48,
                    BaseId = to.id,
                    Area = _state.Position(to),
                    AreaNm = BlockadeNm,
                    Required = (int)HoldHours,
                    RewardPoints = 30,
                    RewardRenown = 25,
                },
            };
            return (new AdmiraltyOperation
            {
                Summary = convoy != null ? $"bring {name} through to {to.name}: its route cleared of submarines, the convoy escorted in, then {to.name} defended."
                    : $"run a convoy from {planned.name} to {to.name}, its lane weak or the base short of stock: the convoy sails when you accept, its route cleared of "
                      + $"submarines, the convoy escorted in, then {to.name} defended.",
                BonusPoints = 70,
                BonusRenown = 50,
                PenaltyRenown = 35,
            }, phases);
        }

        private (AdmiraltyOperation, List<AdmiraltyOrder>)? FleetAction(SideView view) =>
            FleetActionOn(view, _state.TaskForces.Where(t => FleetAtSea(t, view.SideId, MinSortieShips) && !Ordered(t.Id, null) && !RecentlyRefused(OrderKind.FleetAction, t.Id, null))
                .OrderByDescending(Strength).FirstOrDefault());

        // A fleet action's title when its force's make-up isn't known (its line names no ships then: TargetsKnown, Admiralty.TargetsAfloat).
        private const string UnknownCapitalsTitle = "sink the enemy's capital ships";

        // ((Rework G5) On an enemy force given: the staff's or the player's plan.)
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? FleetActionOn(SideView view, TaskForce fleet)
        {
            if (fleet == null)
                return null;
            var (believed, known) = Believed(fleet, view.SideId);
            List<Hull> capital = fleet.Ships.OrderByDescending(s => Scoring.ShipValue(_catalog.Ship(s.UnitIni))).Take(2).ToList();
            // Named only if the Admiralty knows the force's make-up (without the fog, or our contact on it identified).
            string ships = known ? Classes(capital) : "its capital ships";
            var action = new AdmiraltyOrder
            {
                Kind = OrderKind.FleetAction,
                Title = known ? $"sink {ships}" : UnknownCapitalsTitle,
                Briefing = $"Bring the enemy's main force to battle and sink {ships}{(known ? "" : $" (its {capital.Count} largest)")} within 5 days.",
                DurationHours = 5 * 24,
                TargetId = fleet.Id,
                Area = believed,
                AreaNm = OperationAreaNm,
                Required = capital.Count,
                RewardPoints = 100,
                RewardRenown = 80,
                TargetsKnown = known,
            };
            action.TargetHulls.AddRange(capital.Select(s => s.Id));
            return (new AdmiraltyOperation
            {
                Summary = "bring the enemy's main force to battle and sink its capital ships.",
                BonusPoints = 120,
                BonusRenown = 100,
                PenaltyRenown = 50,
            }, new List<AdmiraltyOrder> { action });
        }

        // Ships by class: "the Kirov and the Slava", or "two Sovremennys" when they are of one class.
        private string Classes(List<Hull> ships)
        {
            List<string> names = ships.Select(s => _catalog.DisplayName(s.UnitIni)).ToList();
            if (names.Count == 2 && names[0] == names[1])
                return $"two {names[0]}s";
            return string.Join(" and ", names.Select(n => $"the {n}"));
        }

        // A group's fighting strength (its ships' ratings), to find the enemy's strongest. (0.26, own ratings) The mod's own, as the
        // AI's Commander sums them (UnitRatings.Hull: its air group aboard in the sum).
        private double Strength(TaskForce t) => t.Ships.Sum(s => UnitRatings.Sum(UnitRatings.Hull(_catalog, s)));
    }
}
