using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The Admiralty's orders to the player, as Victory at Sea's (reworked in 0.17: operations in phases and
    // intel-driven orders by category). Two kinds of order come:
    // - operations (AdmiraltyOperations): a named plan of 2 to 4 phases (sea control, amphibious, convoy run, fleet
    //   action), one offered or under way at a time, the next OperationCooldownHours after one ends;
    // - orders on their own, driven by what the Admiralty learns of the enemy's moves (AdmiraltyIntel): his forces sent
    //   at our groups, bases and convoys, his landings, sorties, convoys and submarines, even unseen by our sensors, but
    //   only some of them (by chance, by what could have found them out: agents, satellites, SOSUS, signals, our own
    //   sensors), at most MaxIntelOrders at once and one every IntelEveryHours. The intelligence is rough (an area, a vague
    //   make-up) and sometimes wrong.
    // Each is offered (a briefing: Accept, Decline, or Later: it waits, reminded ReminderHours before it lapses) and lapses
    // unanswered after OfferHours. Accepted, it runs to its deadline: done, it pays points and renown; failed, it costs
    // renown (never the rank reached); its object gone (no fault of the player's), it is withdrawn. Orders are defensive
    // (intercept, defend a base, cover a convoy, locate and shadow, hunt a submarine, clear a route; (rework N4) cover a lane:
    // AdmiraltyLanes) or offensive (raid
    // shipping, barrier, blockade, capture, fleet action): CategoryOf.
    // Progress comes from battles (Battles.Fought), convoy arrivals (Supply.Arrived), captures (OnCaptured), the hours a
    // warship group holds an area (a barrier, a blockade, a base defended, a route cleared: Hold). Battles bear on the
    // orders under way when their targets fight in them (Brief).
    // ((Rework G1: the shadow mission is removed, it didn't work and players ended up destroying the enemy fleet) No Shadow order
    // any more, on its own or as a phase; an older save's still open are withdrawn as it loads: ShadowsRetired.)
    internal sealed partial class Admiralty
    {
        public const double OfferHours = 12, ReminderHours = 2, DeclinedMemoryHours = 24;
        // (0.23.3, with renown from battles cut to 20 %: the rewards for Admiralty missions doubled) the points and renown
        // an order, a phase or an operation's bonus pays, the templates' figures times this; penalties are unchanged.
        public const int RewardMultiplier = 2;
        public const double ThreatNm = 350, BlockadeNm = 50, BlockadeReachNm = 900;
        public const double InterceptDays = 3, HuntDays = 4, InterdictDays = 5, BlockadeDays = 4, DefendDays = 4;
        // (Rework A: a sixth of the 12 h before, as ships sail 6x on the map, Movement.ShipMapFactor) The slack a cover or an
        // interdiction is given past its group's time to go (HoursToGo).
        public const double CoverSlackHours = 12 / Movement.ShipMapFactor;
        // Hours to hold a blockade or a barrier.
        public const double HoldHours = 24;
        // An escort phase: a warship group within EscortNm of the convoy for EscortNeededHours before it gets in ((rework A) a
        // sixth of the 6 h before: the convoy sails the same miles 6x as fast, Movement.ShipMapFactor).
        public const double EscortNm = 30, EscortNeededHours = 6 / Movement.ShipMapFactor;
        // An area held (a barrier, a blockade, a base defended, a route cleared: Hold) only with HoldWarships warships of ours
        // in it, surface ships not landing ships (0.22: a lone Pegasus or LST farmed them under Avoid
        // contact); on a route, anti-submarine ones.
        public const int HoldWarships = 3;

        private readonly CampaignState _state;
        private readonly Supply _supply;
        private readonly Battles _battles;
        private readonly NavGrid _nav;
        private readonly IUnitCatalog _catalog;
        private readonly Func<string, SideView> _view;

        public Admiralty(CampaignState state, Battles battles, Supply supply, NavGrid nav, IUnitCatalog catalog, Func<string, SideView> view)
        {
            _state = state;
            _supply = supply;
            _battles = battles;
            _nav = nav;
            _catalog = catalog;
            _view = view;
            battles.Fought += OnBattle;
            // ((Rework G7) A field hit in a battle played counts for a strike order on it, as a strike landed.)
            battles.FieldHit += OnStrikeLanded;
            supply.Arrived += OnArrival;
        }

        // A capture order for the side, when its landing forces can reach an enemy port (Invasions), or null; of the bases the second
        // argument lets it order (0.25, audit F52).
        public Func<SideView, Func<BaseDefinition, bool>, AdmiraltyOrder> CaptureCandidate;
        // ((Rework G3) The landings: the beach a landing would go in on, and whether a beachhead stands; their land war, Landings.Fronts.)
        public Invasions Landings;

        private IEnumerable<AdmiraltyOrder> Ours => _state.AdmiraltyOrders.Where(o => _state.IsPlayerSide(o.SideId));

        private IEnumerable<AdmiraltyOperation> OurOperations => _state.Operations.Where(o => _state.IsPlayerSide(o.SideId));

        // ((Rework G3) The operations on offer together, one to take: a counter to a landing stands apart.)
        private IEnumerable<AdmiraltyOperation> Board => OurOperations.Where(o => o.Status == OrderStatus.Offered && o.Template != OperationTemplate.CounterLanding);

        private static bool Open(OrderStatus status) => status == OrderStatus.Offered || status == OrderStatus.Active;

        // Orders on their own offered or under way (the intelligence-driven ones).
        // ((Rework G11, CSAR) Not a rescue: it takes no order's room, RescuesOpen.)
        public IEnumerable<AdmiraltyOrder> Standing => Ours.Where(o => o.OperationId == 0 && !StandsApart(o) && Open(o.Status));

        // The player's operations offered or under way (at most MaxOperations under way, 0.19), oldest first; the first,
        // or null.
        public List<AdmiraltyOperation> OpenOperations => OurOperations.Where(o => Open(o.Status)).ToList();
        public AdmiraltyOperation Operation => OurOperations.FirstOrDefault(o => Open(o.Status));

        // Every order under way: orders on their own and the operation's current phase.
        public IEnumerable<AdmiraltyOrder> Active => Ours.Where(o => o.Status == OrderStatus.Active);

        public IEnumerable<AdmiraltyOrder> PhasesOf(AdmiraltyOperation operation) =>
            operation.Phases.Select(id => _state.AdmiraltyOrders.FirstOrDefault(o => o.Id == id)).Where(o => o != null);

        public AdmiraltyOperation OperationOf(AdmiraltyOrder order) =>
            order.OperationId == 0 ? null : _state.Operations.FirstOrDefault(o => o.Id == order.OperationId);

        public static OrderCategory CategoryOf(OrderKind kind) => kind switch
        {
            OrderKind.Interdict or OrderKind.Barrier or OrderKind.Blockade or OrderKind.CapturePort or OrderKind.FleetAction or OrderKind.PrepareBeach or OrderKind.LandBeach or OrderKind.LandStrike or OrderKind.AirSupport or OrderKind.CableTap or OrderKind.SealInsertion => OrderCategory.Offensive,
            _ => OrderCategory.Defensive,
        };

        // ((Rework G8; tutorial lessons 7 to 10) No offer of any kind now: the lesson's hold on the offers (CampaignState.OffersHeld)
        // or the tutorial's lessons running (only lesson 7's own order comes: RaiseInsertion). The one switch Update and OfferRescue ask.
        internal bool HoldsOffers => _state.OffersHeld || Lessons.Running(_state);

        public void Update(double hours)
        {
            if (_state.NextAdmiraltyOrder == default)
                _state.NextAdmiraltyOrder = _state.Now.AddHours(FirstIntelHours);
            if (_state.NextOperation == default)
                _state.NextOperation = _state.Now.AddHours(FirstOperationHours);
            Prune();
            // ((Rework G4) In Career his post first: a relief or a reassignment withdraws his orders before any could lapse or fail.)
            CommandNode post = InCareer ? CareerPostChanged() : null;
            FollowHulls();
            // ((Rework G9) The AI commanders' own operations: AdmiraltyHeld. Before the player's offers, which wait for a post.)
            HeldOperations();
            // ((1.0.5, C1) A commander's answer on an operation handed down to him, at the end of the commanders' round that first worked it: AdmiraltyHanded.)
            HandedAnswers();
            // ((1.0.5, C2) The allied commanders' successes waiting for their fleet's next line: AlliedSuccesses.)
            AlliedSuccesses.Step(_state);
            // ((Rework G9-6) The group sent to follow him: AdmiraltyGroupHelp.)
            GroupHelpWatch();
            Hold(hours);
            // ((Rework N4) The Cover lane orders' hours on station: AdmiraltyLanes.)
            CoverLanes(hours);
            Escort(hours);
            foreach (AdmiraltyOrder order in Ours.Where(o => Open(o.Status)).ToList())
            {
                if (order.Status == OrderStatus.Offered)
                {
                    if (_state.Now >= order.OfferLapses || Gone(order))
                    {
                        bool gone = Gone(order);
                        End(order, OrderStatus.Lapsed, why: LapsedWhy(gone), moot: gone);
                    }
                    else
                        Remind(order.Title, order.OfferLapses, ref order.Reminded);
                    continue;
                }
                // ((Rework G3) A counter's first phase counts the landing's ships sunk the same way.) ((Rework G4) In Career only those sunk in
                // his command's battles: OnBattle.)
                // ((Rework P6, D3: "the order lapses without penalty when a feint turns by itself") A counter's landing that was the game master's
                // feint and turned home on its own, not for his groups: nothing to stop, the phase lapses (its operation called off, no cost).)
                if (FeintTurned(order))
                {
                    End(order, OrderStatus.Lapsed);
                    continue;
                }
                if ((order.Kind == OrderKind.FleetAction || order.Kind == OrderKind.DefendBase && order.TargetHulls.Count > 0) && !CareerOrder(order.SideId))
                    order.Progress = Sunk(order.TargetHulls);
                // ((Rework G3) A beachhead of this operation's stands.)
                else if (order.Kind == OrderKind.LandBeach)
                    order.Progress = order.BeachLanded && Landings?.BeachHeld(order.CellId, order.SideId) == true ? 1 : 0;
                // ((Rework G7: the line, the bar and the Progress fact count the runway's hours out) Read from the state.)
                else if (order.Kind == OrderKind.LandStrike && order.StrikeTarget == LandTargetKind.Airfield)
                    order.Progress = StrikeHoursOut(order);
                if (Done(order))
                    Complete(order, DoneWhy(order));
                // ((Rework G7) A strike order's missiles still flying hold its deadline until they land: OnItsWay.)
                // ((Rework G8) And an insertion's battle waiting for the player: decided by the battle.)
                else if (_state.Now >= order.Deadline && !OnItsWay(order) && !SealWaiting(order))
                    // Undecided at the deadline through no fault of the player's: withdrawn, neither earned nor failed. ((Rework G11, CSAR) Crews not reached are lost, no one's failing: a message, no paper.)
                    End(order, StandsApart(order) ? OrderStatus.Lapsed : Undecided(order) ? OrderStatus.Cancelled : OrderStatus.Failed, why: Undecided(order) ? UndecidedWhy(order) : TimeUpWhy(order));
                else if (Gone(order))
                {
                    OrderStatus outcome = GoneOutcome(order);
                    if (outcome == OrderStatus.Completed)
                        Complete(order, GoneWhy(order, outcome));
                    else
                        End(order, outcome, why: GoneWhy(order, outcome));
                }
                else if (TurnedHome(order))
                    End(order, OrderStatus.Cancelled, why: TurnedHomeWhy(order));
            }
            // ((Rework G2) A board left unanswered lapses as one: one paper, one reminder.)
            bool boardPapered = false;
            foreach (AdmiraltyOperation operation in OurOperations.Where(o => o.Status == OrderStatus.Offered).ToList())
                // ((Rework G3) A counter's landing over while on offer (turned home, thrown back): nothing left to counter, and its
                // first phase would pay on accepting.)
                if (PhasesOf(operation).Any(Gone) || operation.Template == OperationTemplate.CounterLanding && (Done(PhasesOf(operation).First()) || FeintTurned(PhasesOf(operation).First())))
                    EndOperation(operation, OrderStatus.Lapsed, LapsedWhy(true), moot: true);
                else if (_state.Now >= operation.OfferLapses)
                {
                    bool counter = operation.Template == OperationTemplate.CounterLanding;
                    EndOperation(operation, OrderStatus.Lapsed, LapsedWhy(false), quiet: boardPapered && !counter);
                    boardPapered |= !counter;
                }
            foreach (AdmiraltyOperation counter in OurOperations.Where(o => o.Status == OrderStatus.Offered && o.Template == OperationTemplate.CounterLanding))
                Remind($"Operation {counter.Name}", counter.OfferLapses, ref counter.Reminded);
            List<AdmiraltyOperation> board = Board.ToList();
            if (board.Count > 0)
            {
                bool reminded = board[0].Reminded;
                Remind(board.Count == 1 ? $"Operation {board[0].Name}" : $"{board.Count} operations on offer", board[0].OfferLapses, ref reminded);
                board.ForEach(o => o.Reminded = reminded);
            }
            // ((Rework G8) The SEAL team ashore's watch over: told once.)
            SealReconOver();
            // ((Rework G4; before G they were hidden in Career) In Career the offers go by his post (AdmiraltyCareer): none while
            // he waits for a post.)
            if (InCareer && post == null)
                return;
            // ((Rework G8, the Black Sea tutorial's lesson) No offer at all while its hold on the offers is on (CampaignState.OffersHeld); the watch's
            // bookkeeping goes on (who took part, lent ships back, land sites' running effects).)
            // ((Tutorial lessons: no Admiralty offers are made while the lessons run, none generated, not a
            // backlog released later; lessons 7 to 10: an order under way is looked after as usual) The lessons hold the offers only, by the
            // same switch: HoldsOffers.)
            bool held = HoldsOffers;
            bool watch = _state.Now >= _state.NextIntelWatch;
            if (watch)
            {
                _state.NextIntelWatch = _state.Now.AddMinutes(WatchMinutes);
                // ((Rework G4) His groups' presence for the orders decided by their result, at the watch's pace, not each step.)
                // ((Rework G6) And the ships lent for orders now over go back.)
                if (InCareer)
                {
                    CareerTookPart();
                    LoansBack();
                }
                if (held)
                {
                    TidySites();
                    return;
                }
                Watch(_state.PlayerSideId);
                // ((Rework N4) A lane of ours under threat: Cover lane, with the intelligence orders' room: AdmiraltyLanes.)
                OfferCoverLane(_state.PlayerSideId);
                // ((Rework G7) A strike tied to the war plan or a landing, a land site, or a raid on the enemy's lanes into one of his ports, as room
                // allows, each in its turn: AdmiraltySites. The running effects of land sites tidied.)
                OfferStrikesInTurn(_state.PlayerSideId);
                TidySites();
                // ((Rework G11, Ivy Bells) The cable tap, three a war.)
                OfferCableTap(_state.PlayerSideId);
                // ((Rework G8, G8a and G8b) A SEAL insertion, one at a time, a week apart: AdmiraltySeal.)
                OfferSealInsertion(_state.PlayerSideId);
            }
            if (held)
                return;
            // ((Rework G2) A new board of offers while fewer than MaxOperations are under way and none is on offer; the next not before
            // OperationCooldownHours after an offer.)
            // ((Rework G4) In Career a fleet's or the theatre's post only, OperationsAtOnce by his rank.)
            int most = post == null ? MaxOperations : OperationsAtOnce(post, _state.CareerProgress?.Rank ?? 0);
            // ((Rework G5) A planned operation stands apart from the slots.)
            if (OurOperations.Count(o => o.Status == OrderStatus.Active && o.Template != OperationTemplate.CounterLanding && !o.Planned) < most && !Board.Any() && _state.Now >= _state.NextOperation)
                _state.NextOperation = _state.Now.AddHours(OfferBoard(_state.PlayerSideId).Count == 0 ? OperationRetryHours : OperationCooldownHours);
            // (0.25) The war plan's orders as they come due (AdmiraltyWarPlan). ((Rework G4) In Career the theatre post's; below it, orders
            // serving its objectives: WarPlanSupport.)
            if (post == null || post.Level == CommandLevel.Theatre)
                WarPlan();
            else if (watch)
                WarPlanSupport(post);
        }

        // (Audit L08) Orders and operations were only ever added: each step's scans went through every one of them, and the save grew with
        // the war (about 4 a day, 1 KB each). Once a game day (AdmiraltyPruned.Next, in the save: a loaded game prunes as the one saved), those
        // ended at least PruneAfterHours ago (past the declined memory, DeclinedMemoryHours from the offer) are dropped, unless something still
        // reads them: a war-plan order (AdmiraltyWarPlan keys the plan by them), a paper not yet closed (Outcomes), the KeptEnded newest of a
        // side's ended orders on their own and of its operations (the Admiralty panel's history shows the last 10). An operation's phases go
        // with it, and only with it. What still counts them is kept in AdmiraltyPruned: the panel's done, failed and renown earned, and each
        // side's operations offered (their code names and templates in turn).
        public const double PruneAfterHours = 2 * DeclinedMemoryHours, PruneEveryHours = 24;
        public const int KeptEnded = 10;

        private static bool Ended(OrderStatus status) => status != OrderStatus.Offered && status != OrderStatus.Active && status != OrderStatus.Pending;

        private bool LongEnded(AdmiraltyOrder order)
        {
            DateTime by = order.Offered.AddHours(DeclinedMemoryHours);
            if (order.OfferLapses > by)
                by = order.OfferLapses;
            if (order.Deadline > by)
                by = order.Deadline;
            return Ended(order.Status) && order.WarPlan == 0 && (_state.Now - by).TotalHours >= PruneAfterHours;
        }

        private void Prune()
        {
            AdmiraltyPruned pruned = _state.AdmiraltyPruned;
            if (_state.Now < pruned.Next)
                return;
            pruned.Next = _state.Now.AddHours(PruneEveryHours);
            var papers = new HashSet<int>();
            foreach (OrderOutcome outcome in _state.Outcomes)
                papers.Add(outcome.OrderId != 0 ? outcome.OrderId : -outcome.OperationId);
            // (The newest ended of each side kept, newest first by offer, then by id: as the panel's history sorts them.)
            var kept = new HashSet<object>();
            foreach (IGrouping<string, AdmiraltyOrder> side in _state.AdmiraltyOrders.Where(o => o.OperationId == 0 && Ended(o.Status)).GroupBy(o => o.SideId))
                foreach (AdmiraltyOrder order in side.OrderByDescending(o => o.Offered).ThenByDescending(o => o.Id).Take(KeptEnded))
                    kept.Add(order);
            foreach (IGrouping<string, AdmiraltyOperation> side in _state.Operations.Where(o => Ended(o.Status)).GroupBy(o => o.SideId))
                foreach (AdmiraltyOperation operation in side.OrderByDescending(o => o.Offered).ThenByDescending(o => o.Id).Take(KeptEnded))
                    kept.Add(operation);
            var byId = new Dictionary<int, AdmiraltyOrder>();
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                byId[order.Id] = order;
            var dropped = new HashSet<AdmiraltyOrder>();
            var droppedOperations = new HashSet<AdmiraltyOperation>();
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (!Ended(operation.Status) || kept.Contains(operation) || papers.Contains(-operation.Id)
                    || (_state.Now - (operation.OfferLapses > operation.Offered ? operation.OfferLapses : operation.Offered)).TotalHours < PruneAfterHours)
                    continue;
                bool phasesEnded = true;
                foreach (int id in operation.Phases)
                    if (byId.TryGetValue(id, out AdmiraltyOrder phase) && !LongEnded(phase))
                        phasesEnded = false;
                if (!phasesEnded)
                    continue;
                droppedOperations.Add(operation);
                foreach (int id in operation.Phases)
                    if (byId.TryGetValue(id, out AdmiraltyOrder phase))
                        dropped.Add(phase);
            }
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                if (order.OperationId == 0 && !kept.Contains(order) && !papers.Contains(order.Id) && LongEnded(order))
                    dropped.Add(order);
            if (dropped.Count == 0 && droppedOperations.Count == 0)
                return;
            foreach (AdmiraltyOrder order in dropped)
            {
                if (!_state.IsPlayerSide(order.SideId))
                    continue;
                // ((Review COMMAND-10) Renown counted only outside Career: a Career order pays none.)
                if (order.Status == OrderStatus.Completed && !InCareer)
                    pruned.Renown += order.RewardRenown;
                if (order.OperationId == 0 && order.Status == OrderStatus.Completed)
                    pruned.Done++;
                else if (order.OperationId == 0 && order.Status == OrderStatus.Failed)
                    pruned.Failed++;
            }
            foreach (AdmiraltyOperation operation in droppedOperations)
            {
                if (operation.SideId != null)
                    pruned.Operations[operation.SideId] = pruned.OperationsOf(operation.SideId) + 1;
                if (!_state.IsPlayerSide(operation.SideId))
                    continue;
                if (operation.Status == OrderStatus.Completed)
                {
                    pruned.Done++;
                    if (!InCareer)
                        pruned.Renown += operation.BonusRenown;
                }
                else if (operation.Status == OrderStatus.Failed)
                    pruned.Failed++;
            }
            _state.AdmiraltyOrders.RemoveAll(dropped.Contains);
            _state.Operations.RemoveAll(droppedOperations.Contains);
        }

        // An offer answered Later is left in the Admiralty panel; ReminderHours before it lapses, a reminder.
        private void Remind(string title, DateTime lapses, ref bool reminded)
        {
            if (reminded || (lapses - _state.Now).TotalHours > ReminderHours)
                return;
            reminded = true;
            _state.Tell(_state.PlayerSideId, $"{Staff(_state.PlayerSideId)} awaits an answer on {title}: the offer lapses at {TimeText.At(lapses, _state.Now)} (Admiralty panel).", MessageKind.Admiralty);
        }

        // Who speaks to the side in its messages, as its papers say it (StaffOf: "The Main Naval Staff" for a Soviet or Chinese side),
        // capitalised to open a sentence. The panel keeps its name, Admiralty.
        private string Staff(string sideId) => Capital(StaffOf(_state.Definition.Side(sideId)));

        // --- Offers and answers --------------------------------------------------------------------------

        private AdmiraltyOrder OfferOrder(AdmiraltyOrder order, string sideId)
        {
            order.Id = _state.NextId();
            order.SideId = sideId;
            order.Status = OrderStatus.Offered;
            order.Offered = _state.Now;
            order.OfferLapses = _state.Now.AddHours(OfferHours);
            order.RewardPoints *= RewardMultiplier;
            order.RewardRenown *= RewardMultiplier;
            _state.AdmiraltyOrders.Add(order);
            // ((1.0) A raid on the lanes on its own: the next not before LaneRaidWaitHours, AdmiraltyLanes.)
            LaneRaidWait(order);
            // ((Rework G4: no refusing for a Captain, the order is issued under way, its briefing has only ACKNOWLEDGE) A task force's
            // or an air base's post: under way at once, from his superior.)
            if (CareerOrder(sideId) && CareerPost is CommandNode post && !MayRefuse(post))
            {
                Activate(order);
                _state.Tell(sideId, $"Orders from {Career.SuperiorName(_state)}: {order.Title}, due {TimeText.At(order.Deadline, _state.Now)} (Admiralty panel).", MessageKind.Admiralty)
                    .Stops(FastForwardStop.Career);
                return order;
            }
            Offered(sideId, $"{Staff(sideId)} proposes: {order.Title}. Accept or decline (Admiralty panel).",
                $"Orders from {Career.SuperiorName(_state)}: {order.Title}. Accept or decline (Admiralty panel){(StandsApart(order) ? ", at no cost either way" : "; declined or left unanswered, it counts as refused")}.");
            return order;
        }

        // The player takes an order on (on its own): it runs from now to its deadline.
        public string Accept(AdmiraltyOrder order)
        {
            if (order.Status != OrderStatus.Offered || order.OperationId != 0)
                return "That offer is no longer open.";
            Activate(order);
            _state.Tell(order.SideId, $"Orders accepted: {order.Title}, due {TimeText.At(order.Deadline)}.", MessageKind.Admiralty, MessageLevel.Routine);
            return null;
        }

        // The player turns it down, at no cost ((rework G4) in Career, OrderRefusedPoints: End).
        public string Decline(AdmiraltyOrder order)
        {
            if (order.Status != OrderStatus.Offered || order.OperationId != 0)
                return "That offer is no longer open.";
            End(order, OrderStatus.Declined);
            return null;
        }

        private void Activate(AdmiraltyOrder order)
        {
            Prime(order);
            order.Status = OrderStatus.Active;
            order.Issued = _state.Now;
            // ((Rework G11, CSAR) A rescue's clock runs from the battle's end: accepting late adds no time.)
            order.Deadline = order.Kind == OrderKind.Rescue ? order.OfferLapses : _state.Now.AddHours(order.DurationHours);
            // ((Rework G6) Now and then, as an order or an operation begins, a ship lent for it.)
            if ((order.OperationId == 0 || order.Phase == 1) && !StandsApart(order))
                MaybeLend(order);
            // ((Rework G11, Ivy Bells) One of the war's three, and the next ten days off.)
            if (order.Kind == OrderKind.CableTap)
            {
                _state.CableTap.Used++;
                _state.CableTap.NextOffer = _state.Now.AddDays(CableGapDays);
            }
        }

        // `advance`: an operation's phase ended moves the operation on (OnPhaseEnded); not while a capture settles it. `why`: how it
        // came to end, a sentence for its outcome paper (AdmiraltyOutcomes; null: said by its status alone); `moot`: an offer lapsed
        // because what it was about was gone before it was answered (OrderOutcome.Moot).
        // (0.25, the Admiralty outcome paper) An order on its own of the player's ended (not declined: his own answer) gets its paper
        // (Paper), which pauses the game until read: its message stays in the feed, routine (no toast of its own, nor the Admiralty
        // box's pause). An operation's phase keeps its notice, unless the phase ends the operation (EndOperation quiets it: the
        // operation's paper tells it). Returns the notice told, if any.
        private SideMessage End(AdmiraltyOrder order, OrderStatus status, bool advance = true, string why = null, bool moot = false)
        {
            int points = _state.PointsOf(order.SideId), renown = _state.RenownOf(order.SideId);
            bool papered = order.OperationId == 0 && Papered(order.SideId, status) && !LostQuietly(order, status);
            MessageLevel level = papered ? MessageLevel.Routine : MessageLevel.Notice;
            SideMessage told = null;
            // ((Rework G4) In Career no renown, its phases' neither: promotion points for an order on its own, CareerEnded.)
            bool career = CareerOrder(order.SideId);
            int promotion = CareerEnded(order, status, moot);
            string earned = promotion != 0 ? $" {promotion:+0;-0} promotion points." : "";
            // ((Rework G8, G8a: none for 7 days after) The next insertion not before a week after this one ends, however it ends.)
            if (order.Kind == OrderKind.SealInsertion)
                _state.Seal.NextOffer = _state.Now.AddDays(SealGapDays);
            // ((1.0: wait 48 h after a raid ends; a decline holds back all raids) A raid on the lanes on its own
            // ended, however it ended (done, failed, withdrawn, declined, lapsed): no other for LaneRaidWaitHours, AdmiraltyLanes.)
            LaneRaidWait(order);
            if (status == OrderStatus.Completed)
            {
                _state.Points[order.SideId] = _state.PointsOf(order.SideId) + order.RewardPoints;
                if (!career)
                    _state.Renown[order.SideId] = _state.RenownOf(order.SideId) + order.RewardRenown;
                // ((Rework G10) A blockade finished off an enemy port on a fought front: its coast weakened, and said so.)
                order.CoastCut = order.Kind == OrderKind.Blockade && BlockadeCoast(order);
                string coast = order.CoastCut ? $" {CoastTold}" : "";
                // ((Rework G11, Ivy Bells) A cable tap pays in what it tells: the tap goes live, and the line says until when.)
                if (order.Kind == OrderKind.CableTap)
                    TapGoesLive();
                told = _state.Tell(order.SideId, order.Kind == OrderKind.CableTap ? $"{TapLiveLine()}{earned}"
                    // ((Rework G8) Who went in, whether she got out, what the target came to; in part, no pay.)
                    : order.Kind == OrderKind.SealInsertion ? SealDoneLine(order, career, earned)
                    : career ? $"Order carried out: {order.Title}.{coast}{(order.RewardPoints > 0 ? $" +{order.RewardPoints} points." : "")}{earned}"
                    : $"Admiralty order done: {order.Title}.{coast} +{order.RewardPoints} points, +{order.RewardRenown} renown.", MessageKind.Admiralty, level);
                if (order.Kind == OrderKind.Rescue)
                    RescueWillPaid(order);
            }
            order.Status = status;
            // ((Rework G7) An optional phase failed costs nothing: the operation goes on (OnPhaseEnded).)
            if (status == OrderStatus.Failed && order.Optional)
                told = _state.Tell(order.SideId, $"{order.Title}: failed. The landing goes on; only this phase's reward is lost.", MessageKind.Admiralty, level);
            else if (status == OrderStatus.Failed && order.PenaltyRenown > 0 && !career)
            {
                _state.Renown[order.SideId] = Math.Max(0, _state.RenownOf(order.SideId) - order.PenaltyRenown);
                told = _state.Tell(order.SideId, $"Admiralty order failed: {order.Title}. -{order.PenaltyRenown} renown.", MessageKind.Admiralty, level);
            }
            else if (status == OrderStatus.Failed)
                told = _state.Tell(order.SideId, $"{(career ? "Order" : "Admiralty order")} failed: {order.Title}.{earned}", MessageKind.Admiralty, level);
            else if (status == OrderStatus.Cancelled)
                told = _state.Tell(order.SideId, $"{(career ? "Order" : "Admiralty order")} withdrawn: {order.Title} ({(_postChanged ? "your command changed" : "no longer relevant")}).", MessageKind.Admiralty, level);
            // ((Rework G11, CSAR) Crews not reached: one line, no paper, nothing lost but them.)
            else if (LostQuietly(order, status))
                _state.Tell(order.SideId, order.Kind == OrderKind.CableTap ? $"The tap on the {TapName} cable was not laid. No penalty."
                    : $"The crews {order.RescuePlace} could not be reached in time and are lost. No penalty.", MessageKind.Admiralty, MessageLevel.Notice, order.Area);
            else if (status == OrderStatus.Lapsed && order.OperationId == 0)
                _state.Tell(order.SideId, !career ? $"{Staff(order.SideId)}'s offer lapsed: {order.Title}." : moot ? $"The offer lapsed: {order.Title} (what it was about is gone)."
                    : $"The offer lapsed unanswered: {order.Title}.{earned}", MessageKind.Admiralty, MessageLevel.Routine);
            else if (status == OrderStatus.Declined && promotion != 0)
                _state.Tell(order.SideId, $"Order refused: {order.Title}.{earned}", MessageKind.Admiralty, MessageLevel.Routine);
            // ((Rework D1: operations ±5, the player's Admiralty operations and Red Tide's war-plan objectives, plain orders nothing)
            // A war-plan objective of the player's taken or not, in his side's war will (Sim/WarWill; an operation's: EndOperation).
            if (order.OperationId == 0 && order.WarPlan != 0 && _state.IsPlayerSide(order.SideId) && (status == OrderStatus.Completed || status == OrderStatus.Failed))
                WarWill.Operation(_state, order.SideId, $"{order.Title}: {(status == OrderStatus.Completed ? "taken" : "not taken")}", status == OrderStatus.Completed);
            if (papered)
                Paper(order, status, why, _state.PointsOf(order.SideId) - points, _state.RenownOf(order.SideId) - renown, moot, career, promotion);
            if (order.OperationId != 0 && advance)
            {
                _phaseTold = told;
                _phaseRenown = _state.RenownOf(order.SideId) - renown;
                OnPhaseEnded(order, why);
                _phaseTold = null;
                _phaseRenown = 0;
            }
            return told;
        }

        // The notice told for the phase ending now (End), for its operation's paper to quiet if the phase ends the operation
        // (EndOperation, called from OnPhaseEnded); null at any other time.
        private SideMessage _phaseTold;
        // And the renown it cost if it failed (its penalty as taken: never below 0), for that paper's phase line.
        private int _phaseRenown;

        // At its deadline, an order whose object never came within reach, through no fault of the player's: a landing
        // that never came (the base still ours).
        private bool Undecided(AdmiraltyOrder order) =>
            order.Kind == OrderKind.DefendBase && order.TargetId != 0 && _state.OwnerOf(order.BaseId) == order.SideId;

        // A convoy to cover that turned home before arriving (its port fell: Supply.OnCaptured): nothing left to cover.
        private bool TurnedHome(AdmiraltyOrder order) =>
            order.Kind == OrderKind.CoverConvoy && _state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId)?.Convoy?.Phase == ConvoyPhase.Returning;

        // ((Rework G4: cover convoy or defend base is done only if one of his groups took part) In Career an order decided by its
        // result alone that no group of his took part in is withdrawn, nothing earned or lost.)
        private void Complete(AdmiraltyOrder order, string why)
        {
            if (CareerOrder(order.SideId) && ResultOnly(order) && !order.TookPart)
            {
                End(order, OrderStatus.Cancelled, why: $"{why} No group of your command took part in it: withdrawn, nothing earned or lost.".TrimStart());
                return;
            }
            End(order, OrderStatus.Completed, why: why);
        }

        // How an order under way ends when its object is gone: a cover whose convoy is lost fails; a landing's assault group
        // sunk with the base still ours, a force, submarine or convoy sunk (some of it by us): done; a base lost: failed; else
        // withdrawn.
        private OrderStatus GoneOutcome(AdmiraltyOrder order)
        {
            switch (order.Kind)
            {
                // ((Rework G11, Ivy Bells) Her boat lost: not laid, no penalty.)
                case OrderKind.CableTap:
                    return OrderStatus.Lapsed;
                case OrderKind.CoverConvoy:
                    return OrderStatus.Failed;
                case OrderKind.DefendBase:
                    return _state.OwnerOf(order.BaseId) == order.SideId ? OrderStatus.Completed : OrderStatus.Failed;
                case OrderKind.Intercept:
                case OrderKind.HuntSubmarine:
                case OrderKind.Interdict when order.TargetId != 0:
                    return order.Progress > 0 ? OrderStatus.Completed : OrderStatus.Cancelled;
                default:
                    return OrderStatus.Cancelled;
            }
        }

        // A target (group or base) the player just turned down or let lapse isn't offered again for a while, for the same
        // kind of order.
        private bool RecentlyRefused(OrderKind kind, int targetId, string baseId) =>
            Ours.Any(o => o.Kind == kind && (o.Status == OrderStatus.Declined || o.Status == OrderStatus.Lapsed) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours
                          && ((targetId != 0 && o.TargetId == targetId) || (baseId != null && o.BaseId == baseId)));

        // The ships of `hulls` no longer afloat (sunk: a fleet action's capital ships).
        private int Sunk(IEnumerable<int> hulls) => hulls.Count(id => !_state.TaskForces.Any(t => t.Ships.Any(s => s.Id == id)));

        // An order already offered or under way about this group or base. ((Rework G7: a strike on X stops planning a capture or
        // blockade of X) A strike order is another matter: one a place, among themselves, StrikeOrdered.)
        private bool Ordered(int targetId, string baseId) =>
            Ours.Any(o => o.Kind != OrderKind.LandStrike && (Open(o.Status) || o.Status == OrderStatus.Pending) && ((targetId != 0 && o.TargetId == targetId) || (baseId != null && o.BaseId == baseId)));

        // --- Progress ----------------------------------------------------------------------------------

        // Units destroyed in a battle count towards the order they bear on.
        // ((Rework G4) In Career only his command's battles count (HisBattle), and one he fought in that bore on an order (its target
        // group or ships in it, or in its area) is his part in it (TookPart); its capital ships or landing ships sunk count there, OnBattle.)
        private void OnBattle(BattlePlan plan, ICollection<string> destroyed)
        {
            // ((Rework G8) A SEAL insertion's battle decides its order: AdmiraltySeal.)
            if (plan.Engagement?.Insertion is Insertion job && job.OrderId != 0)
                SealResult(plan, destroyed, job);
            foreach (AdmiraltyOrder order in Active.ToList())
            {
                if (!HisBattle(order.SideId, plan))
                    continue;
                IEnumerable<BattleUnit> enemyLost = plan.Units.Where(u => u.SideId != order.SideId && destroyed.Contains(u.Tag));
                if (CareerOrder(order.SideId))
                {
                    if (plan.Units.Any(u => u.SideId != order.SideId && (order.TargetId != 0 && u.TaskForce?.Id == order.TargetId || u.Hull != null && order.TargetHulls.Contains(u.Hull.Id)))
                        || (order.Area.Lat != 0 || order.Area.Lon != 0) && GeoPoint.DistanceNm(plan.Engagement.Point, order.Area) <= Math.Max(TookPartNm, order.AreaNm))
                        order.TookPart = true;
                    if (order.TargetHulls.Count > 0)
                        order.Progress += enemyLost.Count(u => u.Hull != null && order.TargetHulls.Contains(u.Hull.Id));
                }
                switch (order.Kind)
                {
                    case OrderKind.Intercept:
                        order.Progress += enemyLost.Count(u => u.TaskForce?.Id == order.TargetId);
                        break;
                    // ((1.0.1 package 5: a surprise-sub ambush sank two boats in the hunt's circle and counted nothing) The
                    // report's own boat, or any enemy submarine sunk in a battle fought within the order's circle (another group's, a boat
                    // the intelligence never named).
                    case OrderKind.HuntSubmarine:
                        bool inCircle = order.AreaNm > 0 && (order.Area.Lat != 0 || order.Area.Lon != 0) && GeoPoint.DistanceNm(plan.Engagement.Point, order.Area) <= order.AreaNm;
                        order.Progress += enemyLost.Count(u => u.TaskForce?.Id == order.TargetId || inCircle && u.Hull != null && _catalog.IsSubmarine(u.UnitIni));
                        break;
                    // ((Rework N4) Not one on the lanes: its tonnes come from the lanes' sinkings, OnLaneAttack, OnLaneTrafficSunk.)
                    case OrderKind.Interdict when !order.OnLanes:
                        // One convoy's merchants; else any bound for the port, or met in the waters off it. ((Rework N4) A named convoy's: lane
                        // traffic in the battle, Convoy.LaneKey, counts for the interdictions on the lanes only.)
                        bool offPort = order.AreaNm > 0 && GeoPoint.DistanceNm(plan.Engagement.Point, order.Area) <= order.AreaNm;
                        order.Progress += enemyLost.Count(u => u.TaskForce?.Convoy is Convoy c && c.LaneKey == null && u.Hull?.Id != c.EscortId
                            && (order.TargetId != 0 ? u.TaskForce.Id == order.TargetId : c.ToBaseId == order.BaseId || offPort));
                        break;
                    // ((1.0.3, B8: the lane raid counted nothing while a submarine was on Hunt, only when
                    // the task force was on Normal) On the lanes too: any enemy merchant sunk in a battle fought within the order's circle, as the hunt's
                    // circle counts submarines, at a merchant's tonnage (LaneFlow.MerchantTonnageOf) times RaidBattleShare (scaled
                    // to a quarter). Not the lane traffic bound for its port: OnLaneTrafficSunk counts that wherever it was.)
                    case OrderKind.Interdict when order.OnLanes:
                        bool inLaneCircle = Flow != null && order.AreaNm > 0 && (order.Area.Lat != 0 || order.Area.Lon != 0)
                                            && GeoPoint.DistanceNm(plan.Engagement.Point, order.Area) <= order.AreaNm;
                        if (inLaneCircle)
                            foreach (BattleUnit u in enemyLost.Where(u => u.Hull != null && _catalog.Ship(u.UnitIni) is ShipSpec spec && (spec.Merchant || spec.HasRole("Merchant"))
                                                                          && !(u.TaskForce?.Convoy?.LaneKey is string key && key.EndsWith(">" + order.BaseId, StringComparison.Ordinal))))
                                order.Progress += Flow.MerchantTonnageOf(u.SideId) * RaidBattleShare;
                        break;
                    // (A fleet action counts its capital ships sunk whenever it was: Update.)
                }
            }
            // ((Rework G11, CSAR) Crews left in the water: a rescue for them, now and then.)
            OfferRescue(plan, destroyed);
        }

        // A convoy arriving: a cover done if enough of it made it (an escort phase only if it was escorted); a raid on it
        // failed.
        private void OnArrival(TaskForce convoy, double share)
        {
            // ((Package 5) Not a division at sea's convoy docking at home after turning back (Supply.Deliver's Arrived there,
            // SendVoyageOn): it never made its destination.)
            if (convoy?.Convoy?.Phase == ConvoyPhase.Returning)
                return;
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.CoverConvoy && o.TargetId == convoy.Id).ToList())
            {
                order.Progress = convoy.Convoy.Merchants(convoy).Count();
                bool escorted = order.OperationId == 0 || order.EscortHours >= EscortNeededHours;
                string name = convoy.Name.Split(':')[0];
                // (0.25, the outcome paper: the escort phase fails, and with it the operation, whose paper says so; feed only.)
                if (!escorted)
                    _state.Tell(order.SideId, $"{name} came in unescorted.", MessageKind.Admiralty, Papered(order.SideId, OrderStatus.Failed) ? MessageLevel.Routine : MessageLevel.Notice);
                bool enough = order.Progress >= order.Required;
                string why = !enough ? $"{name} came in with only {order.Progress:0} of its merchants; {order.Required} had to arrive."
                    : !escorted ? $"{name} came in with {order.Progress:0} merchants, but unescorted: no warship group of ours sailed within {EscortNm:0} nm of it for {TimeText.Span(EscortNeededHours)}."
                    : $"{name} came in with {order.Progress:0} of its merchants ({order.Required} had to arrive).";
                // ((Rework G4) Done through Complete: in Career, only with his part in it.)
                if (enough && escorted)
                    Complete(order, why);
                else
                    End(order, OrderStatus.Failed, why: why);
            }
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.Interdict && o.TargetId == convoy.Id).ToList())
                End(order, order.Progress >= order.Required ? OrderStatus.Completed : OrderStatus.Failed,
                    why: $"The enemy convoy made port, {Ships(Math.Min(order.Progress, order.Required), "merchant")} of it sunk on the way ({order.Required} asked for).");
        }

        // A warship group of ours: surface ships, not a convoy.
        private bool Warships(TaskForce t) =>
            t.Convoy == null && t.Ships.Count > 0 && !t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni));

        // Hours HoldWarships warships of ours hold an order's area at sea: off a blockaded port, on a barrier, off a base
        // defended; on a convoy's route to clear (anti-submarine ships). Our groups there count together.
        private void Hold(double hours)
        {
            if (hours <= 0)
                return;
            foreach (AdmiraltyOrder order in Active.Where(HoldsArea))
                if (HoldingThere(order) >= HoldNeeded(order))
                {
                    order.Progress += hours;
                    // ((Rework G11, Ivy Bells) The boat that began laying the tap: losing her ends the order (Gone).)
                    if (order.Kind == OrderKind.CableTap && order.TapHullId == 0)
                        order.TapHullId = TapBoatThere(order)?.Id ?? 0;
                }
        }

        // ((Rework G4b) The ships a hold needs: a start's first order its HoldShips of any kind, every other HoldWarships warships.)
        private static int HoldNeeded(AdmiraltyOrder order) => order.HoldShips > 0 ? order.HoldShips : HoldWarships;

        // An order held by being there (Hold): a blockade, a barrier, a route to clear, a base to defend (not against a landing).
        public static bool HoldsArea(AdmiraltyOrder o) =>
            o.Kind == OrderKind.Blockade || o.Kind == OrderKind.Barrier || o.Kind == OrderKind.ClearRoute || o.Kind == OrderKind.PrepareBeach || o.Kind == OrderKind.DefendBase && !o.SpecificTarget || o.Kind == OrderKind.Rescue || o.Kind == OrderKind.CableTap;

        // The warships of ours in an order's area that count for holding it now (anti-submarine ships on a route to clear).
        // ((Rework G4) In Career his command's groups only: Counts.)
        // ((Rework G4b) A start's first order (HoldShips): any ship of his there, submarines too.)
        public int HoldingThere(AdmiraltyOrder order) => order.Kind == OrderKind.CableTap
            ? _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm).Sum(t => t.Ships.Count(TapBoat))
            : order.HoldShips > 0
            ? _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm).Sum(t => t.Ships.Count)
            : _state.TaskForces.Where(t => Counts(order.SideId, t) && t.AtSea && Warships(t) && GeoPoint.DistanceNm(t.Position, order.Area) <= order.AreaNm)
                .Sum(t => t.Ships.Count(s => HoldingWarship(s) && (order.Kind != OrderKind.ClearRoute || Asw(s))));

        // A warship that holds an area: a surface ship, not a landing ship nor a merchant (Hold), nor (0.22) a replenishment ship.
        private bool HoldingWarship(Hull ship) => HoldingWarship(_state.Definition, _catalog, ship);

        // ((Rework G9) Also the AI commanders' count of what a sector still has to send: AI/RegionCommand.)
        internal static bool HoldingWarship(CampaignDefinition definition, IUnitCatalog catalog, Hull ship) =>
            !catalog.IsSubmarine(ship.UnitIni) && !catalog.Ship(ship.UnitIni).Merchant
            && !(definition.ground.lift.TryGetValue(ship.UnitIni, out int lift) && lift > 0) && !Replenishment.Carrier(definition, ship.UnitIni);

        // An anti-submarine ship (ASW role, or rated 5 or more).
        private bool Asw(Hull ship) => Asw(_catalog, ship);

        // ((Rework G9-5) Also what a sector counts for a route handed down: AI/RegionCommand.)
        internal static bool Asw(IUnitCatalog catalog, Hull ship) => catalog.Ship(ship.UnitIni) is ShipSpec spec && Intel.Detection.AswRated(spec);

        // An escort phase: hours a warship group of ours sails within EscortNm of its convoy.
        private void Escort(double hours)
        {
            if (hours <= 0)
                return;
            // ((Rework G4) In Career his command's groups only, and a lone cover's hours too: they make his part in it, TookPart.)
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.CoverConvoy && (o.OperationId != 0 || CareerOrder(o.SideId))))
            {
                if (_state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce convoy
                    && _state.TaskForces.Any(t => Counts(order.SideId, t) && t.AtSea && Warships(t) && GeoPoint.DistanceNm(t.Position, convoy.Position) <= EscortNm))
                {
                    order.EscortHours += hours;
                    if (CareerOrder(order.SideId))
                        order.TookPart = true;
                }
            }
        }

        // ((Rework G1) An older save's Shadow orders, once as it loads, nobody's fault and at no cost: one on its own or still pending is
        // withdrawn; one under way as a phase is passed over and its operation goes on to its next phase (a Shadow phase always had one;
        // were there none, the operation would be called off).)
        public void ShadowsRetired()
        {
            const string Why = "The Admiralty no longer issues shadowing orders.";
            foreach (AdmiraltyOrder order in _state.AdmiraltyOrders.Where(o => o.Kind == OrderKind.Shadow && (Open(o.Status) || o.Status == OrderStatus.Pending)).ToList())
            {
                bool underWay = order.Status == OrderStatus.Active;
                order.Status = OrderStatus.Cancelled;
                _state.Tell(order.SideId, $"Withdrawn: {order.Title}. {Why}", MessageKind.Admiralty, MessageLevel.Routine);
                if (!underWay || !(OperationOf(order) is AdmiraltyOperation operation) || operation.Status != OrderStatus.Active)
                    continue;
                if (NextPhase(operation) is AdmiraltyOrder next)
                {
                    Activate(next);
                    _state.Tell(operation.SideId, $"{next.Title}, due {TimeText.At(next.Deadline)}.", MessageKind.Admiralty);
                }
                else
                    EndOperation(operation, OrderStatus.Cancelled, Why);
            }
        }

        // (Rework N2) An older save's routine convoys dissolved as it loads (LaneFlow.Start): the orders about them, offered or under way,
        // withdrawn, nobody's fault (a cover would have failed for a convoy gone); an interdiction of one with merchants sunk already is done.
        // So are the interdictions of the shipping bound for a base (TargetId 0: an operation's "raid shipping to X", or
        // a lone order) once no enemy convoy is bound there any more: they would run to their deadline and fail. Under way, withdrawn (their
        // operation called off with them, no penalty); an operation still on offer with such a phase lapses as moot.
        public void ConvoysRetired(ICollection<int> ids)
        {
            const string Why = "The routine convoys were retired: supplies travel the sea lanes now.";
            foreach (AdmiraltyOrder order in Ours.Where(o => Open(o.Status) && o.TargetId != 0 && ids.Contains(o.TargetId)).ToList())
                End(order, order.Kind == OrderKind.Interdict && order.Status == OrderStatus.Active && order.Progress > 0 ? OrderStatus.Completed : OrderStatus.Cancelled, why: Why);
            bool Shipless(AdmiraltyOrder o) => o.Kind == OrderKind.Interdict && o.TargetId == 0 && o.BaseId != null
                                               && !_state.TaskForces.Any(t => t.Convoy != null && t.SideId != o.SideId && t.Convoy.ToBaseId == o.BaseId);
            foreach (AdmiraltyOrder order in Ours.Where(o => Open(o.Status) && Shipless(o) && OperationOf(o)?.Status != OrderStatus.Offered).ToList())
                End(order, order.Status == OrderStatus.Active && order.Progress >= order.Required ? OrderStatus.Completed : OrderStatus.Cancelled, why: Why);
            foreach (AdmiraltyOperation operation in OurOperations.Where(o => o.Status == OrderStatus.Offered && PhasesOf(o).Any(Shipless)).ToList())
                EndOperation(operation, OrderStatus.Lapsed, Why, moot: true);
        }

        // A base taken (Invasions): a capture order for it done, and an operation's capture of it taken early (the phase
        // under way done and paid, the ones not begun dropped quietly, then the capture done: the operation too); a
        // defence of it failed.
        public void OnCaptured(BaseDefinition b, string sideId)
        {
            // ((Review DATA-3) A war-plan target taken before its order came: paid as done, AdmiraltyWarPlan.)
            WarPlanTakenEarly(b, sideId);
            // (0.25, audit F65: the plan's order answered Later, or not opened, then its base taken within the offer's hours, lapsed
            // unpaid and never came again) A war-plan order still on offer whose base the player takes is done as if accepted: the
            // staff's objective is met. (An intelligence or operation's capture offer still lapses: those pay only for orders taken on.)
            foreach (AdmiraltyOrder offered in Ours.Where(o => o.WarPlan != 0 && o.OperationId == 0 && o.Status == OrderStatus.Offered
                                                              && o.Kind == OrderKind.CapturePort && o.BaseId == b.id && o.SideId == sideId).ToList())
            {
                CareerPartAt(offered, b);
                Activate(offered);
                offered.Progress = 1;
                Complete(offered, $"{b.name} was taken while the order was still on offer; the objective is met all the same.");
                // (Never under way: its paper gives no "under way since".)
                if (_state.Outcomes.LastOrDefault(o => o.OrderId == offered.Id) is OrderOutcome taken)
                    taken.Issued = default;
            }
            foreach (AdmiraltyOrder order in Active.Where(o => o.BaseId == b.id).ToList())
            {
                if (order.Kind == OrderKind.CapturePort && order.SideId == sideId)
                {
                    CareerPartAt(order, b);
                    order.Progress = 1;
                    Complete(order, $"{b.name} is taken, our troops ashore.");
                }
                else if (order.Kind == OrderKind.DefendBase && order.SideId != sideId)
                    End(order, OrderStatus.Failed, why: $"{b.name} fell to the enemy.");
            }
            foreach (AdmiraltyOperation operation in OurOperations.Where(o => o.Status == OrderStatus.Active && o.SideId == sideId).ToList())
            {
                AdmiraltyOrder capture = PhasesOf(operation).FirstOrDefault(p => p.Kind == OrderKind.CapturePort && p.BaseId == b.id && p.Status == OrderStatus.Pending);
                if (capture == null)
                    continue;
                // (0.25, the Admiralty outcome paper) The phase under way, done with the capture, keeps no toast of its own: the
                // operation's paper tells both.
                var told = new List<SideMessage>();
                foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(p => p != capture).ToList())
                {
                    if (phase.Status == OrderStatus.Pending)
                        phase.Status = OrderStatus.Cancelled;
                    // ((Rework G7: only a visible effect finishes it; base taken meanwhile: withdrawn) A strike phase is not done by a capture: nothing paid.)
                    else if (phase.Status == OrderStatus.Active && phase.Kind == OrderKind.LandStrike)
                        told.Add(End(phase, OrderStatus.Cancelled, advance: false));
                    else if (phase.Status == OrderStatus.Active)
                    {
                        phase.Progress = Math.Max(phase.Progress, phase.Required);
                        told.Add(End(phase, OrderStatus.Completed, advance: false));
                    }
                }
                CareerPartAt(capture, b);
                Activate(capture);
                capture.Progress = 1;
                Complete(capture, $"{b.name} is taken, our troops ashore.");
                if (operation.Status != OrderStatus.Active && Papered(operation.SideId, operation.Status))
                    told.ForEach(_state.Quiet);
            }
        }

        // ((Rework G3) A beach won by a landing (Invasions.BeachTaken): one operation under way counts it (one landing, one pay): the one naming
        // that cell, else (the map marks a point, and the cells there can't be told apart) the one whose point is nearest, within
        // BeachPrepareNm of the beach. Its phases follow the beach to that cell. One whose own beachhead was lost can count a new landing.)
        public void OnBeachTaken(LandCell cell, string sideId, Invasions.AshoreLanding landing)
        {
            GeoPoint beach = landing.Beach ?? cell.Centre;
            List<AdmiraltyOrder> phases = OurOperations.Where(o => o.SideId == sideId && o.Status == OrderStatus.Active)
                .Select(o => PhasesOf(o).FirstOrDefault(p => p.Kind == OrderKind.LandBeach))
                .Where(p => p != null && (!p.BeachLanded || Landings?.BeachOurs(p.CellId, sideId) != true)
                            && (p.CellId == cell.Id || GeoPoint.DistanceNm(beach, p.Area) <= BeachPrepareNm))
                .OrderBy(p => p.CellId == cell.Id ? 0 : 1).ThenBy(p => GeoPoint.DistanceNm(beach, p.Area)).ThenBy(p => p.Id).ToList();
            if (phases.Count == 0)
                return;
            foreach (AdmiraltyOrder order in PhasesOf(OperationOf(phases[0])).Where(p => p.CellId != null))
            {
                order.CellId = cell.Id;
                order.BeachLanded = true;
            }
        }

        // Done: enough sunk, brought in or held (a raid: its convoy's last merchant sunk by us, fewer than reported); a
        // landing stopped, the base still ours, once no assault on it waits to be fought (the enemy AI marks its landing
        // made as it goes in, before the battle decides it): its assault group with no troops left aboard, its assault
        // over (landed and thrown back, or turned for home: the enemy AI's InvasionTask), or its task given up and the
        // group back in port. A cover is decided on arrival (OnArrival).
        private bool Done(AdmiraltyOrder order)
        {
            // ((Rework G7) A strike order is done by the strike that brings its effect about (OnStrikeLanded): its Progress is only the bar.)
            // ((Rework G8) An insertion is ended by its battle (SealResult).)
            if (order.Kind == OrderKind.CoverConvoy || order.Kind == OrderKind.LandStrike || order.Kind == OrderKind.SealInsertion)
                return false;
            if (order.Kind == OrderKind.DefendBase && order.TargetId != 0)
            {
                if (_state.OwnerOf(order.BaseId) != order.SideId)
                    return false;
                // ((Rework G3) A counter's first phase: enough of its landing ships sunk, whatever the rest of the landing still does.)
                if (order.TargetHulls.Count > 0 && order.Progress >= order.Required)
                    return true;
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce assault))
                    return false;
                if (_state.PendingEngagement?.Landing is Landing landing && (landing.TaskForceId == assault.Id || landing.BaseId == order.BaseId))
                    return false;
                // (0.20: its battalions are its landing ships' lift.)
                bool troops = assault.Ships.Any(s => _state.Definition.ground.lift.TryGetValue(s.UnitIni, out int lift) && lift > 0);
                AI.InvasionTask invasion = _state.AiSides.Values.SelectMany(a => a.Tasks).OfType<AI.InvasionTask>().FirstOrDefault(t => t.MoverId == assault.Id && t.BaseId == order.BaseId);
                return !troops || (invasion == null ? !assault.AtSea || LandingSettled(assault) : invasion.Landed || invasion.Homeward);
            }
            if (order.Kind == OrderKind.Interdict && order.TargetId != 0 && order.Progress > 0
                && _state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce convoy && convoy.Convoy != null && !convoy.Convoy.Merchants(convoy).Any())
                return true;
            // ((Rework G3) The beach won ahead of its preparing: that phase is overtaken, as a port's are by its capture.)
            if (order.Kind == OrderKind.PrepareBeach && order.BeachLanded)
                return true;
            return order.Progress >= order.Required;
        }

        // ((1.0.1 orders, players: "save Iceland never completes") A game master's landing settled beaten, given up or called off
        // (EnemyLandings.Settle): its task dropped and its group sent home by a ReturnTask (InvasionTask.SendKeyedHome), stopped from then on,
        // not only once it is back in port.)
        private bool LandingSettled(TaskForce assault) =>
            _state.AiSides.Values.Where(a => a != null).SelectMany(a => a.Landings.Concat(a.Distractions))
                .Any(l => l.GroupId == assault.Id && (l.Outcome == AI.EnemyLanding.Beaten || l.Outcome == AI.EnemyLanding.GivenUp || l.Outcome == AI.EnemyLanding.CalledOff));

        // (0.25, audit F23: the AI regrouping its ships in port paid out a Shadow or an Intercept for partial work, and called off a fleet
        // action whose capital ships were still afloat) A group whose ships have all gone into another (merged: the AI's groups made over
        // in port, CommanderGroups; the player's sorting; Orders.Transfer, Sort) isn't gone for the orders about it: they follow the group
        // that took its ships (offered, under way or an operation's phase to come). Only a group sunk, or a convoy come in, is gone.
        internal static void Regrouped(CampaignState state, int goneId, int intoId)
        {
            foreach (AdmiraltyOrder order in state.AdmiraltyOrders.Where(o => o.TargetId == goneId && (Open(o.Status) || o.Status == OrderStatus.Pending)))
                order.TargetId = intoId;
        }

        // ((1.0.1, package 3, S4) A group of ours emptied by decommissioning (Shipyards.Decommission): no group took its ships, so an
        // order about it, offered, pending or under way, is withdrawn there and then at no cost (Cancelled, as one whose object is gone through
        // nobody's fault), told.)
        internal static void Decommissioned(CampaignState state, TaskForce gone)
        {
            foreach (AdmiraltyOrder order in state.AdmiraltyOrders.Where(o => o.TargetId == gone.Id && (Open(o.Status) || o.Status == OrderStatus.Pending)).ToList())
            {
                order.Status = OrderStatus.Cancelled;
                state.Tell(order.SideId, $"Withdrawn: {order.Title}. {gone.Name} was decommissioned: nothing earned or lost.", MessageKind.Admiralty, MessageLevel.Routine);
            }
        }

        // (0.25, audit F23) A fleet action follows its capital ships (TargetHulls) wherever they are: its group while it holds any of them,
        // else the group holding the most (split off in port, say); none afloat, its group stays as it was (done by then: Done).
        private void FollowHulls()
        {
            foreach (AdmiraltyOrder order in Ours.Where(o => o.Kind == OrderKind.FleetAction && o.TargetHulls.Count > 0 && (Open(o.Status) || o.Status == OrderStatus.Pending)))
                FollowHullsOf(order);
        }

        private void FollowHullsOf(AdmiraltyOrder order)
        {
            int Held(TaskForce t) => t.Ships.Count(s => order.TargetHulls.Contains(s.Id));
            if (_state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce group && Held(group) > 0)
                return;
            if (_state.TaskForces.Where(t => Held(t) > 0).OrderByDescending(Held).ThenBy(t => t.Id).FirstOrDefault() is TaskForce holder)
                order.TargetId = holder.Id;
        }

        // ((Rework P6, D3) A counter's first phase (a Defend order on a landing's ships) whose landing was the game master's feint and turned home
        // by itself (EnemyLandings.FeintTurnedByItself): it lapses, nothing paid or lost; one his groups turned counts as stopped (Done).)
        private bool FeintTurned(AdmiraltyOrder order) =>
            order != null && order.Kind == OrderKind.DefendBase && order.TargetHulls.Count > 0 && AI.EnemyLandings.FeintTurnedByItself(_state, order.TargetId);

        // What the order is about is gone: its target group (sunk, a convoy come in; not merged into another, Regrouped), the base to
        // starve, blockade or take no longer the enemy's, or the base to defend no longer ours.
        private bool Gone(AdmiraltyOrder order)
        {
            if (order.TargetId != 0 && _state.TaskForces.All(t => t.Id != order.TargetId))
                return true;
            // ((1.0.1 orders, players: the Minsk group's order stood though only a Krivak was left) A fleet action's target ships all sunk, the rest of
            // their group afloat: nothing left to sink. Sunk by him it is done first (Done); by others, withdrawn without penalty (GoneOutcome).)
            if (order.Kind == OrderKind.FleetAction && order.TargetHulls.Count > 0 && Sunk(order.TargetHulls) == order.TargetHulls.Count)
                return true;
            // ((Rework G11, Ivy Bells) The boat that began laying the tap, sunk.)
            if (order.Kind == OrderKind.CableTap)
                return order.TapHullId != 0 && !_state.TaskForces.Any(t => t.Ships.Any(s => s.Id == order.TapHullId));
            // ((Rework G8) The base no longer the enemy's: nothing left to go in for, withdrawn. A boat lost elsewhere ends nothing: any boat of his may go.)
            if (order.Kind == OrderKind.SealInsertion)
                return _state.OwnerOf(order.BaseId) == null || _state.OwnerOf(order.BaseId) == order.SideId;
            // ((Rework N4) A Cover lane's segment gone: the lane redrawn over other water, its base lost.)
            if (order.Kind == OrderKind.CoverLane)
                return Lanes?.Network.Segment(order.SegmentId) == null;
            // ((Rework G3) A beach that came to us with no landing of this operation's: on offer or under way, withdrawn, no pay.)
            if (order.Kind == OrderKind.PrepareBeach || order.Kind == OrderKind.LandBeach)
                return !order.BeachLanded && Landings?.BeachOurs(order.CellId, order.SideId) == true;
            // ((Rework G3) A run on offer to a port lost meanwhile.)
            if (order.Kind == OrderKind.CoverConvoy && order.TargetId == 0 && order.BaseId != null && _state.OwnerOf(order.BaseId) != order.SideId)
                return true;
            if (order.Kind == OrderKind.DefendBase)
                return _state.OwnerOf(order.BaseId) != order.SideId;
            // ((Rework G10) A Front support phase still to begin has no target to be gone: its front's, for its air support, and what it will be aimed at picked as it begins, NextPhase.)
            if (order.PickedAsItBegins && order.Status == OrderStatus.Pending)
                return order.IsAirSupport && order.SiteFrontOver;
            // ((Rework G10) A front won or gone quiet: nothing left to support, withdrawn, GoneOutcome. Looked at with the sites, TidySites.)
            if (order.Kind == OrderKind.AirSupport)
                return order.SiteFrontOver;
            // ((Rework G7) A base to strike no longer the enemy's: withdrawn, GoneOutcome; a land site's ground or base, or its corps, gone: AdmiraltySites.)
            if (order.Kind == OrderKind.LandStrike)
                return order.IsSite ? SiteGoneWhy(order) != null : _state.OwnerOf(order.BaseId) == null || _state.OwnerOf(order.BaseId) == order.SideId;
            // ((Rework N5, N4's leftover) A raid on the lanes into a port none of the enemy's lanes runs into any more (its lane redrawn, its
            // depot lost): nothing left to raid there, withdrawn (GoneOutcome: Cancelled) rather than failed at its deadline.)
            if (order.Kind == OrderKind.Interdict && order.OnLanes && order.BaseId != null && Lanes != null && _state.Base(order.BaseId) is BaseDefinition port
                && _state.OwnerOf(port.id) != order.SideId && !LaneInto(order.SideId, port))
                return true;
            return order.BaseId != null && (order.Kind == OrderKind.Interdict || order.Kind == OrderKind.Blockade || order.Kind == OrderKind.CapturePort)
                   && _state.OwnerOf(order.BaseId) == order.SideId;
        }

        // How far along an order is, for the panel: "1 of 2 ships sunk", "10 of 24 h"; (0.22:
        // it stalled silently below HoldWarships) an area to hold, until done, says when it counts and how many are there:
        // "0 of 24 h on the barrier (counts while 3 warships of ours are there: 2 now)".
        // (A lane to cover the same way: "0 of 12 h covering the Yokosuka–Sasebo lane (counts while a group or
        // patrol aircraft of yours is on Cover a lane on this stretch: none now)".)
        public string ProgressOf(AdmiraltyOrder order) => order.Kind == OrderKind.CoverLane && order.Progress < order.Required
            ? $"{Progress(order)} (counts while a group or patrol aircraft of yours is on Cover a lane on this stretch: {CoveringNow(order)} now)"
            : HoldsArea(order) && order.Progress < order.Required
            ? order.HoldShips > 0 ? $"{Progress(order)} (counts while {(order.Kind == OrderKind.CableTap ? "a submarine" : order.HoldShips == 1 ? "a ship" : $"{order.HoldShips} ships")} of yours {(order.HoldShips == 1 ? "is" : "are")} there: {HoldingThere(order)} now)"
            : $"{Progress(order)} (counts while {HoldWarships} {(order.Kind == OrderKind.ClearRoute ? "anti-submarine ships" : "warships")} of ours are there: {HoldingThere(order)} now)"
            : Progress(order);

        private string Progress(AdmiraltyOrder order) => order.Kind switch
        {
            OrderKind.Blockade => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} h off {_state.Base(order.BaseId)?.name}",
            OrderKind.Barrier => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} h on the barrier",
            OrderKind.ClearRoute => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} h on the route",
            OrderKind.DefendBase when order.LandingShips => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} landing ships sunk, {_state.Base(order.BaseId)?.name} {(_state.OwnerOf(order.BaseId) == order.SideId ? "still ours" : "lost")}",
            OrderKind.DefendBase => order.SpecificTarget ? $"{_state.Base(order.BaseId)?.name} {(_state.OwnerOf(order.BaseId) == order.SideId ? "still ours" : "lost")}"
                : $"{Math.Min(order.Progress, order.Required):0} of {order.Required} h at {_state.Base(order.BaseId)?.name}",
            OrderKind.PrepareBeach => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} h off the beach {Landings?.BeachPlace(order.CellId)}",
            OrderKind.LandBeach => order.Progress >= 1 ? "Beachhead established" : $"no beachhead yet {Landings?.BeachPlace(order.CellId)}",
            OrderKind.AirSupport => FrontSupports.DaysFlown(order),
            OrderKind.Shadow => $"{Math.Min(order.Progress, order.Required):0.#} of {order.Required} h in sight",
            OrderKind.CoverConvoy => $"{order.TargetShips} merchants, {order.Required} must arrive",
            // (0.25, audit F36: "3 of 1 of its merchants sunk", a whole convoy sunk in one battle) Counted ones capped at what was
            // asked, as the hours are.
            // ((Rework N4) On the lanes: tonnes.)
            OrderKind.Interdict when order.OnLanes => $"about {Lanes.AboutTonnes(Math.Min(order.Progress, order.Required))} of {Lanes.AboutTonnes(order.Required)} sunk on the lanes into {_state.Base(order.BaseId)?.name}",
            OrderKind.Interdict => order.SpecificTarget ? $"{Math.Min(order.Progress, order.Required):0} of {order.Required} of its merchants sunk"
                : $"{Math.Min(order.Progress, order.Required):0} of {order.Required} merchants bound for {_state.Base(order.BaseId)?.name} sunk",
            OrderKind.CoverLane => $"{Math.Min(order.Progress, order.Required):0.#} of {order.Required} h covering {LaneNameOf(order)}",
            OrderKind.CapturePort => order.Progress >= 1 ? "Taken" : $"{_state.Base(order.BaseId)?.name} still in enemy hands",
            OrderKind.FleetAction => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} capital ships sunk{TargetsAfloat(order)}",
            OrderKind.LandStrike => StrikeProgress(order),
            OrderKind.Rescue => $"{Math.Min(order.Progress, order.Required):0.#} of {order.Required} h in the ring",
            OrderKind.CableTap => $"{Math.Min(order.Progress, order.Required):0.#} of {order.Required} h on the cable",
            // ((Rework G8) The Under way row's line.)
            OrderKind.SealInsertion => order.Progress >= 1 ? "Team ashore" : "the team has not gone",
            _ => $"{Math.Min(order.Progress, order.Required):0} of {order.Required} ships sunk",
        };

        // ((1.0.1 orders, players: which ships of the Minsk group the order wanted) A fleet action's target ships still afloat, by name, when his
        // side knew the force's make-up as it was ordered (TargetsKnown: its title named their classes) or knows it now (Believed): "; to sink:
        // Minsk, Udaloy". Nothing under the fog.)
        private string TargetsAfloat(AdmiraltyOrder order)
        {
            if (order.TargetHulls.Count == 0 || !(_state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId) is TaskForce group)
                || !order.TargetsKnown && !Believed(group, order.SideId).Known)
                return "";
            List<string> afloat = _state.TaskForces.SelectMany(t => t.Ships).Where(s => order.TargetHulls.Contains(s.Id))
                .Select(s => string.IsNullOrEmpty(s.Name) ? _catalog.DisplayName(s.UnitIni) : Hull.ShortName(s.Name)).ToList();
            return afloat.Count == 0 ? "" : $"; to sink: {string.Join(", ", afloat)}";
        }

        // Hours until a group reaches the end of its route at its speed ((rework A) on the map: 6x it, Movement.MapFactor; the convoy-run
        // gate and the cover and interdiction deadlines count in these hours).
        private static double HoursToGo(TaskForce taskForce)
        {
            double nm = 0;
            GeoPoint at = taskForce.Position;
            foreach (RoutePoint point in taskForce.Route)
            {
                nm += GeoPoint.DistanceNm(at, point.Point);
                at = point.Point;
            }
            double knots = taskForce.SpeedKnots * Movement.MapFactor(taskForce);
            return knots > 0 ? nm / knots : 0;
        }

        // --- Battles -----------------------------------------------------------------------------------

        // The player's orders a contact bears on (its briefing, before the battle is planned), from the groups the player
        // knows are there (`known`: ours in reach, and the enemy's identified: the briefing tells nothing the side doesn't
        // know): an order whose target group is among them (an enemy group, or our convoy to cover), whose convoys bound
        // for its port are, or, for a blockade or capture, whose port the contact is off.
        public List<AdmiraltyOrder> BearingOn(Engagement engagement, IReadOnlyCollection<Mover> known) =>
            Active.Where(o => o.SideId == engagement.PlayerSideId && (
                    o.Kind == OrderKind.Interdict && o.TargetId == 0
                        ? known.Any(m => m.SideId != o.SideId && m is TaskForce t && t.Convoy is Convoy c && c.ToBaseId == o.BaseId)
                          // ((Rework N4) On the lanes: a contact on one of the enemy's lanes into the port, its traffic perhaps there.)
                          || o.OnLanes && OnLaneInto(o, engagement.Point)
                        : o.TargetId != 0 && known.Any(m => m.Id == o.TargetId)
                          || (o.Kind == OrderKind.Blockade || o.Kind == OrderKind.CapturePort) && GeoPoint.DistanceNm(engagement.Point, o.Area) <= BlockadeNm * 2))
                .ToList();

        // What a battle bears on: the briefing of the player's order when its targets fight in it (or, for a blockade or
        // capture, when it is off the port), and an objective for its targets in it (a fleet action's: its capital ships).
        public void Brief(BattlePlan plan)
        {
            string player = plan.Engagement.PlayerSideId;
            foreach (AdmiraltyOrder order in Active.Where(o => o.SideId == player))
            {
                List<BattleUnit> targets = order.Kind == OrderKind.Interdict && order.TargetId == 0
                    ? plan.Units.Where(u => u.TaskForce?.Convoy is Convoy c && c.ToBaseId == order.BaseId && u.Hull?.Id != c.EscortId).ToList()
                    : order.Kind == OrderKind.FleetAction
                        ? plan.Units.Where(u => u.Hull != null && order.TargetHulls.Contains(u.Hull.Id)).ToList()
                        : plan.Units.Where(u => order.TargetId != 0 && u.TaskForce?.Id == order.TargetId
                                               && !(order.Kind == OrderKind.Interdict && u.TaskForce.Convoy is Convoy escorted && u.Hull?.Id == escorted.EscortId)).ToList();
                bool bears = targets.Count > 0
                             || ((order.Kind == OrderKind.Blockade || order.Kind == OrderKind.CapturePort) && GeoPoint.DistanceNm(plan.Engagement.Point, order.Area) <= BlockadeNm * 2);
                if (!bears)
                    continue;
                plan.Briefings.Add($"Admiralty order: {order.Title}. {order.Briefing}");
                if (targets.Count == 0 || order.Kind == OrderKind.CoverConvoy || order.Kind == OrderKind.DefendBase)
                    continue;
                var battleObjective = new BattleObjective { Key = $"Admiralty{order.Id}", Text = order.Title, Score = order.RewardPoints };
                battleObjective.UnitTags.AddRange(targets.Select(u => u.Tag));
                plan.Objectives.Add(battleObjective);
            }
        }
    }
}
