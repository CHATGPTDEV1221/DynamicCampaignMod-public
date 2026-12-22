using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // One target a plan can be made on (Admiralty.PlanTargets): an enemy port, a beach, a port of ours (a convoy run to it, or a convoy of
    // ours at sea), an enemy force the side knows of, or a point he places (a barrier, a submarine hunt). Built on a click, never kept.
    internal sealed class PlanTarget
    {
        public string Key, Name;
        public GeoPoint At;
        public string BaseId, DepotId;
        public int MoverId;
        public LandCell Cell;
        public GeoPoint Sea;
        public double Nm;
        // ((Rework G7)A land strike's target: what it is and what can reach it, in aircraft and missiles (Admiralty.PlanTargets).)
        public LandTargetKind StrikeKind;
        public StrikeReach Reach;
        // ((Rework G10)A front to support: which, and whether cutting a junction would starve anything there (the operation's rail phase).)
        public string FrontId;
        public bool RailFeeds;
    }

    // A plan being made (Admiralty.Draft): its operation and phases written but not registered, each phase's standard hours (the type's own;
    // the player sets each between PlanTimeLeast and PlanTimeMost of it: SetHours), and the staff's estimate (ships of his in reach of those
    // the first phase needs, the staff's warning: Estimate). Thrown away freely: nothing is in the state until Issue.
    internal sealed class PlanDraft
    {
        public OperationTemplate Template;
        public PlanTarget Target;
        public AdmiraltyOperation Operation;
        public List<AdmiraltyOrder> Phases = new List<AdmiraltyOrder>();
        public List<double> Standard = new List<double>();
        public int InReach, Needed;
        public string Warning;
        // ((Rework G7)What can reach its strike phase, the type's own or the amphibious plan's optional first (Estimate); null: it has none.
        // A land strike's InReach counts these, aircraft and missiles; a landing's the ships of its own first phase, the strike leading or not.)
        public StrikeReach Strike;

        // A phase whose area he places on the map: a barrier's line, a submarine hunt's area.
        public bool Placeable(int phase) => phase >= 0 && phase < Phases.Count
                                            && (Phases[phase].Kind == OrderKind.Barrier || Template == OperationTemplate.AswArea && Phases[phase].Kind == OrderKind.ClearRoute);

        // A phase whose time he sets: all but a convoy's cover (its convoy's arrival decides it) and ((Rework G10) air support, fixed like the order: its 5 days have
        // its 3 days at the front to fit inside them, so that no setting can leave it short of what they take).
        public bool Timeable(int phase) => phase >= 0 && phase < Phases.Count && Phases[phase].Kind != OrderKind.CoverConvoy && !Phases[phase].IsAirSupport;
    }

    // What a plan or a change came to: started (or done), the operation, and the words (the superior's in Career, the staff's else).
    // ((The superior's answer shows in the card and stays as a message) Reply: the superior's own words when he answered (Career;
    // null in Theatre Commander and for a rule's refusal), Approved his yes, for the planner's answer card.)
    internal sealed class PlanResult
    {
        public bool Done;
        public string Text;
        public AdmiraltyOperation Operation;
        public string Reply;
        public bool Approved;
    }

    // (Rework G5) The player's own operations, and his changes to operations: the player can create
    // operations and propose changes to them.
    // - Who: where the board is: Theatre Commander, and in Career a fleet's or the theatre's post (PlanRefused).
    // - What: the board's four types on a target he picks from that type's own list (PlanTargets: the staff's choice made his), the phases,
    //   areas and pay the type's own (the builders on a target: SeaControlOn, AmphibiousOn, BeachPlan, ConvoyRunOn, FleetActionOn); and four
    //   one-phase types only he plans: an enemy port blockaded, a line held, the lanes into an enemy port raided, an area cleared of
    //   submarines. He places the hold areas (a barrier's, a hunt's: SetArea) and sets each phase's time between half and double the type's,
    //   at the same pay (SetHours). The special operations and later orders (G7, G8, G10, G11) join PlanTypes as each is built.
    // - Issued in Theatre Commander; in Career proposed to whoever signs his orders (Career.SuperiorName), who answers at once: approved when
    //   enough of his ships can be on the first phase's ground in time, refused (with the reason) when not, in the superior's own voice (a
    //   bit of role play: Reply). The staff's estimate is advice, never a filter, in Theatre Commander.
    // - It stands apart from the board's slots (Admiralty.Update, WarPlanSupport, EndOperation's cooldown), one at a time and at most one
    //   every PlanEveryHours, whatever became of the last, and its type not again for its own wait
    //   (PlanTypeWaitHours); it pays as any operation does (EndOperation).
    // - Changes, on any operation (the staff's or his own): more time for the phase under way (half its time again, once; never a convoy's
    //   cover: MoreTime); calling it off, at the cost of failing (CallOff); and a staff offer changed before it is accepted (another target,
    //   the phase times: ChangeOffer). In Career each is asked of the superior and answered at once.
    internal sealed partial class Admiralty
    {
        public const double PlanTimeLeast = 0.5, PlanTimeMost = 2, MoreTimeShare = 0.5, PlanEveryHours = 24;
        // Targets a list shows at most, nearest first.
        public const int PlanTargetsMost = 12;
        // The one-phase types' bonus over their phase's pay (before RewardMultiplier); their failure's renown.
        public const int OnePhaseBonusPoints = 30, OnePhaseBonusRenown = 20, OnePhasePenaltyRenown = 20;
        // A submarine hunt's area and hours: anti-submarine ships hold it (ClearRoute's rule).
        public const double AswAreaNm = 60, AswAreaHours = 12, AswAreaDays = 3;

        // The types the planner offers, in its order: the board's four, then the planner's own. (The later special operations add theirs here.)
        public static readonly OperationTemplate[] PlanTypes =
        {
            OperationTemplate.SeaControl, OperationTemplate.Amphibious, OperationTemplate.ConvoyRun, OperationTemplate.FleetAction,
            OperationTemplate.Blockade, OperationTemplate.Barrier, OperationTemplate.LaneRaid, OperationTemplate.AswArea,
            // ((Rework G7) A live one-phase tile, out of the planner's coming row.)
            OperationTemplate.LandStrike,
            // ((Rework G10) The same.)
            OperationTemplate.FrontSupport,
            // ((Rework G11, Ivy Bells) A live one-phase tile, inside the same three a war.)
            OperationTemplate.CableTap,
            // ((Rework G8) A live one-phase tile, out of the planner's coming row: one at a time, a week apart (SealPlanRefused).)
            OperationTemplate.SealInsertion,
        };

        // Why the player may not plan now (null: he may): not his side; in Career below a fleet's post; one planned already under way; one issued
        // in the last PlanEveryHours (a proposal refused, or one that could not start, uses nothing: Issue).
        public string PlanRefused(string sideId)
        {
            if (!_state.IsPlayerSide(sideId))
                return "Only your side plans.";
            if (InCareer && !(CareerPost is CommandNode post && OrdersLevel(post) is CommandLevel.Fleet or CommandLevel.Theatre))
                return "Operations are planned by a fleet's or the theatre's commander.";
            if (OurOperations.FirstOrDefault(o => o.Planned && Open(o.Status)) is AdmiraltyOperation planned)
                return $"One planned operation at a time: Operation {planned.Name} is under way.";
            if (_state.Now < _state.NextPlanned)
                return $"One planned operation a day: the next not before {TimeText.At(_state.NextPlanned, _state.Now)}.";
            return null;
        }

        // ((A cooldown for each type of player-made operation, the daily limit kept) The wait a
        // planned type's issue starts before that type can be planned again: a barrier and a submarine hunt 72 h; a land strike, a lane raid and
        // a blockade 48 h; sea control, amphibious, a convoy run and a fleet action 24 h. The cable tap keeps its own rules (TapAvailable);
        // front support none, as before.
        public static double PlanTypeWaitHours(OperationTemplate template) => template switch
        {
            OperationTemplate.Barrier or OperationTemplate.AswArea => 72,
            OperationTemplate.LandStrike or OperationTemplate.LaneRaid or OperationTemplate.Blockade => 48,
            OperationTemplate.SeaControl or OperationTemplate.Amphibious or OperationTemplate.ConvoyRun or OperationTemplate.FleetAction => 24,
            _ => 0,
        };

        // When `template` may be planned again (default: now).
        public DateTime PlanTypeNext(OperationTemplate template) =>
            _state.PlanTypeNext.TryGetValue(template.ToString(), out DateTime next) ? next : default;

        // Why `template` can't be planned now for its own wait (null: it can), as PlanRefused words the day's limit.
        public string PlanTypeRefused(OperationTemplate template)
        {
            DateTime next = PlanTypeNext(template);
            return _state.Now < next ? $"One {OrderBriefing.TemplateName(template)} every {PlanTypeWaitHours(template):0} h: the next not before {TimeText.At(next, _state.Now)}." : null;
        }

        // The planner's types waiting now, one bit each by its place in PlanTypes (the planner's signature: a wait ending frees its tile).
        public int PlanTypesWaiting()
        {
            int bits = 0;
            if (_state.PlanTypeNext.Count == 0)
                return 0;
            for (int i = 0; i < PlanTypes.Length; i++)
                if (_state.PlanTypeNext.TryGetValue(PlanTypeKeys[i], out DateTime next) && _state.Now < next)
                    bits |= 1 << i;
            return bits;
        }

        private static readonly string[] PlanTypeKeys = PlanTypes.Select(t => t.ToString()).ToArray();

        // --- Targets -----------------------------------------------------------------------------------------------------

        // The targets a type can be planned on now, nearest his groups first (at most PlanTargetsMost): enemy ports within reach of our
        // naval bases (sea control, blockade), those with lanes into them (lane raid), those a landing group of his can take and the beaches
        // (amphibious); our convoys at sea and our ports a run can feed (convoy run); the enemy forces the side knows of, 3 ships or more
        // (fleet action: the fog's own picture, SideView.Enemies); a point he places (barrier, submarine hunt). None already another
        // order's target (Ordered); what the staff was lately refused is his to pick (no RecentlyRefused).
        internal List<Multiplayer.SharedPlanning.Choice> SharedFleet;

        public List<PlanTarget> PlanTargets(OperationTemplate template)
        {
            if (template == OperationTemplate.FleetAction && SharedFleet != null)
                return SharedFleet.Where(c => c.Offer == 0).Select(c => c.Target()).ToList();
            string side = _state.PlayerSideId;
            SideView view = _view(side);
            List<GeoPoint> ours = Mine(side).Select(t => t.Position).ToList();
            if (ours.Count == 0)
                ours = view.Bases.Where(b => b.kind != BaseKind.AirBase).Select(b => _state.Position(b)).ToList();
            double From(GeoPoint p) => ours.Count == 0 ? 0 : ours.Min(o => GeoPoint.DistanceNm(o, p));
            var list = new List<PlanTarget>();
            PlanTarget Port(BaseDefinition b, string key) => new PlanTarget { Key = $"{key}:{b.id}", Name = b.name, At = _state.Position(b), BaseId = b.id };
            IEnumerable<BaseDefinition> enemyPorts = _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && owner != side && !Ordered(0, b.id));
            switch (template)
            {
                case OperationTemplate.SeaControl:
                case OperationTemplate.Blockade:
                {
                    List<GeoPoint> naval = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
                    list.AddRange(enemyPorts.Where(b => naval.Count > 0 && naval.Min(p => GeoPoint.DistanceNm(p, _state.Position(b))) <= BlockadeReachNm).Select(b => Port(b, "port")));
                    break;
                }
                case OperationTemplate.LaneRaid:
                    list.AddRange(enemyPorts.Where(b => !_state.IsDepot(b) && LaneInto(side, b)).Select(b => Port(b, "lanes")));
                    break;
                case OperationTemplate.Amphibious:
                    foreach (BaseDefinition b in enemyPorts.Where(b => !WarPlanHolds(b.id) && HisLanding(side, b, CaptureHours)))
                        if (CaptureCandidate?.Invoke(view, x => x.id == b.id) != null)
                            list.Add(Port(b, "take"));
                    if (Landings != null)
                    {
                        bool Free(LandCell c) => !Ours.Any(o => o.CellId == c.Id && (Open(o.Status) || o.Status == OrderStatus.Pending));
                        // (A beach only with a landing group of his in reach: the board's own test, his command's in Career.)
                        foreach (var (cell, _, sea) in Landings.BeachOffers(view, Free))
                            if (Mine(side).Any(t => Landings.Battalions(t) > 0 && Arrives(t, sea, BeachLandingDays * 24)))
                                list.Add(new PlanTarget { Key = $"beach:{cell.Id}", Name = $"The beach {Landings.BeachPlace(cell.Id)}", At = sea, Cell = cell, Sea = sea });
                    }
                    break;
                case OperationTemplate.ConvoyRun:
                    foreach (TaskForce convoy in _supply.ConvoysOf(side).Where(c => c.AtSea && c.Convoy.Phase == ConvoyPhase.Outbound && HoursToGo(c) >= ConvoyRunHours && !Ordered(c.Id, null)))
                        if (_state.Base(convoy.Convoy.ToBaseId) is BaseDefinition to)
                            list.Add(new PlanTarget { Key = $"convoy:{convoy.Id}", Name = $"{convoy.Name.Split(':')[0]}, bound for {to.name}", At = convoy.Position, MoverId = convoy.Id, BaseId = to.id });
                    if (Lanes != null && Flow != null && Flow.TonnageOf(side) >= Supply.MerchantsPerConvoy * Flow.MerchantTonnageOf(side))
                        foreach (SupplyLane lane in Lanes.Network.LanesOf(side).Where(l => !l.TopUp && l.LengthNm / LaneFlow.MapKnots >= ConvoyRunHours))
                            // (Its depot the one the run sails from: Supply.SourceOf, as SailRun.)
                            if (_state.Base(lane.ToId) is BaseDefinition to && Supply.SourceOf(_state, to) is BaseDefinition depot && !_state.IsDepot(to) && !Ordered(0, to.id)
                                && !list.Any(t => t.BaseId == to.id && t.MoverId == 0) && !RunCargo(to, depot, _supply.Shortfall(to, always: true)).IsEmpty)
                                list.Add(new PlanTarget { Key = $"run:{to.id}", Name = $"A run from {depot.name} to {to.name}", At = _state.Position(to), BaseId = to.id, DepotId = depot.id });
                    break;
                case OperationTemplate.FleetAction:
                    foreach (Mover enemy in view.Enemies.Select(e => _state.Mover(e.MoverId)).Where(m => m != null).Distinct())
                        if (enemy is TaskForce fleet && FleetAtSea(fleet, side, MinSortieShips) && !Ordered(fleet.Id, null))
                        {
                            GeoPoint believed = Believed(fleet, side).Where;
                            list.Add(new PlanTarget { Key = $"fleet:{fleet.Id}", Name = $"The enemy force {_battles.Where(believed)}", At = believed, MoverId = fleet.Id });
                        }
                    break;
                case OperationTemplate.Barrier:
                case OperationTemplate.AswArea:
                {
                    // (A point he places: first, a little ahead of his nearest group, at sea.)
                    GeoPoint start = ours.Count > 0 ? ours[0] : _state.Position(view.Bases.FirstOrDefault() ?? _state.Definition.bases[0]);
                    GeoPoint at = _nav != null && _nav.TrySnapToSea(GeoPoint.Offset(start, 0, 60), out GeoPoint sea) ? sea : start;
                    list.Add(new PlanTarget { Key = $"point:{template}", Name = "A point you place on the map", At = at });
                    break;
                }
                // ((Rework G7)Enemy airfields, depots and ports, one row a place (StrikePoint), none another strike order's.)
                case OperationTemplate.LandStrike:
                    foreach (BaseDefinition b in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != side).Select(StrikePoint).Distinct().Where(b => !StrikeOrdered(b)))
                        list.Add(Port(b, "strike"));
                    break;
                // ((Rework G10) The fronts being fought.)
                case OperationTemplate.FrontSupport:
                    list.AddRange(FrontPlanTargets(side));
                    break;
                // ((Rework G11, Ivy Bells) The campaign's one cable, while another of the war's three can be begun.)
                case OperationTemplate.CableTap:
                    if (_state.Definition.cableTap is CableTapDefinition cable && TapAvailable)
                        list.Add(new PlanTarget { Key = "cable", Name = $"{cable.name} cable", At = new GeoPoint(cable.lat, cable.lon) });
                    break;
                // ((Rework G8) Enemy places with a ring surveyed off them that a boat of his reaches, while another insertion can be begun.)
                case OperationTemplate.SealInsertion:
                    list.AddRange(SealPlanTargets(side));
                    break;
            }
            foreach (PlanTarget t in list)
                t.Nm = t.FrontId != null && t.Reach.Any ? t.Reach.Forces.Min(f => f.Nm) : From(t.At);
            // ((Rework G7: reach counted in aircraft and missiles) Before the cut, those his command can deliver first: a base only his bombers reach
            // stays on the list, behind none of the bases nearer his ships that nothing can reach. Worked out as the planner opens or a type is clicked, never each step.)
            if (template == OperationTemplate.LandStrike)
                foreach (PlanTarget t in list)
                {
                    t.StrikeKind = TargetKindOf(_state.Base(t.BaseId));
                    t.Reach = StrikeReachOf(side, _state.Base(t.BaseId));
                }
            return list.OrderBy(t => t.Reach?.Any == false ? 1 : 0).ThenBy(t => t.Nm).ThenBy(t => t.Key, StringComparer.Ordinal).Take(PlanTargetsMost).ToList();
        }

        // --- The draft -------------------------------------------------------------------------------------------------------

        // A plan of `template` on `target`: the type's operation and phases, written, not registered; null when it can't be built there now.
        // ((Rework G7)`strikeFirst`: an amphibious plan opening with the optional strike, where StrikeFirstOn allows one.)
        public PlanDraft Draft(OperationTemplate template, PlanTarget target, bool strikeFirst = false)
        {
            if (target == null)
                return null;
            if (template == OperationTemplate.FleetAction && SharedFleet != null)
                return SharedFleet.FirstOrDefault(c => c.Handle == target.Key)?.Preview(this, _state.PlayerSideId);
            string side = _state.PlayerSideId;
            SideView view = _view(side);
            BaseDefinition port = target.BaseId != null ? _state.Base(target.BaseId) : null;
            (AdmiraltyOperation Operation, List<AdmiraltyOrder> Phases)? plan = template switch
            {
                OperationTemplate.SeaControl => SeaControlOn(view, port),
                OperationTemplate.Amphibious when target.Cell != null => BeachPlan(view, target.Cell, target.Sea),
                OperationTemplate.Amphibious => port != null && CaptureCandidate?.Invoke(view, b => b.id == port.id) is AdmiraltyOrder capture ? AmphibiousOn(port, capture) : null,
                OperationTemplate.ConvoyRun => port == null ? null
                    : target.MoverId != 0 ? (_state.TaskForces.FirstOrDefault(t => t.Id == target.MoverId) is TaskForce convoy ? ConvoyRunOn(convoy, port, null) : null)
                    : _state.Base(target.DepotId) is BaseDefinition depot ? ConvoyRunOn(null, port, depot) : null,
                OperationTemplate.FleetAction => FleetActionOn(view, _state.TaskForces.FirstOrDefault(t => t.Id == target.MoverId)),
                OperationTemplate.Blockade => port == null ? null : OnePhase($"blockade {port.name}", BlockadePhase(port)),
                OperationTemplate.Barrier => OnePhase("hold a barrier", BarrierAt(target.At)),
                OperationTemplate.LaneRaid => port != null && LaneRaidOn(port, "") is AdmiraltyOrder raid ? OnePhase($"raid the lanes into {port.name}", Lowered(raid)) : null,
                OperationTemplate.AswArea => OnePhase("clear an area of submarines", AswAt(target.At)),
                OperationTemplate.LandStrike => port == null ? null : OnePhase(Lower(StrikeTitle(TargetKindOf(port), port.name)), Lowered(LandStrikeOrder(port, null, null))),
                OperationTemplate.FrontSupport => target.FrontId == null ? null : FrontSupportOn(target.FrontId, side, target.RailFeeds, board: false),
                OperationTemplate.CableTap => _state.Definition.cableTap is CableTapDefinition cable ? PlannedTap(cable) : null,
                OperationTemplate.SealInsertion => PlannedSeal(port),
                _ => null,
            };
            if (plan == null)
                return null;
            // ((Rework G7)"Strike, then blockade, then land": the plan's first phase, its failure no failure of the operation's.)
            if (strikeFirst && template == OperationTemplate.Amphibious && StrikeFirstOn(target).Field is BaseDefinition field)
            {
                AdmiraltyOrder strike = Lowered(LandStrikeOrder(field, null, null));
                strike.Optional = true;
                plan.Value.Phases.Insert(0, strike);
                plan.Value.Operation.Summary = plan.Value.Operation.Summary.Replace("from the sea: ", $"from the sea: {field.name} struck first, ");
            }
            var draft = new PlanDraft { Template = template, Target = target, Operation = plan.Value.Operation, Phases = plan.Value.Phases };
            foreach (AdmiraltyOrder phase in draft.Phases)
            {
                phase.SideId = side;
                draft.Standard.Add(phase.DurationHours);
            }
            draft.Operation.SideId = side;
            Estimate(draft);
            return draft;
        }

        // ((Rework G7)The strike an amphibious plan on `target` may open with: its port's own airfield, else the enemy's nearest airfield to the
        // landing within LandingStrikeNm, else the port itself (Chinhae, say, with no airfield near; only a beach has nothing to fall back on); aircraft only, and only when some of his can reach it ("with no strike aircraft in reach the
        // tick is greyed with its reason, missiles or not"). `Off`: why not (null: it may).)
        public (BaseDefinition Field, string Off) StrikeFirstOn(PlanTarget target)
        {
            string side = _state.PlayerSideId;
            if (target == null)
                return (null, "No target chosen.");
            BaseDefinition port = target.BaseId != null ? _state.Base(target.BaseId) : null;
            BaseDefinition own = port != null ? _state.Definition.ColocatedAirfield(port) : null;
            if (own != null && (_state.OwnerOf(own.id) == null || _state.OwnerOf(own.id) == side))
                own = null;
            GeoPoint landing = target.Cell != null ? target.Sea : target.At;
            BaseDefinition field = own ?? _state.Definition.bases
                .Where(b => b.kind == BaseKind.AirBase && _state.OwnerOf(b.id) is string owner && owner != side)
                .Select(b => (Base: b, Nm: GeoPoint.DistanceNm(_state.Position(b), landing))).Where(x => x.Nm <= LandingStrikeNm)
                .OrderBy(x => x.Nm).ThenBy(x => x.Base.id, StringComparer.Ordinal).Select(x => x.Base).FirstOrDefault()
                ?? (port != null && _state.OwnerOf(port.id) is string holder && holder != side ? port : null);
            if (field == null)
                return (null, $"No enemy airfield lies within {LandingStrikeNm:0} nm of the landing.");
            if (StrikeOrdered(field))
                return (null, $"{field.name} is another order's already.");
            if (StrikeReachOf(side, field).Aircraft == 0)
                return (null, $"No strike aircraft of yours can reach {field.name}{(field == own ? $", {port.name}'s airfield" : "")}.");
            return (field, null);
        }

        // A one-phase operation: its phase and the one-phase types' bonus.
        private static (AdmiraltyOperation, List<AdmiraltyOrder>) OnePhase(string summary, AdmiraltyOrder phase) =>
            (new AdmiraltyOperation { Summary = $"{summary}.", BonusPoints = OnePhaseBonusPoints, BonusRenown = OnePhaseBonusRenown, PenaltyRenown = OnePhasePenaltyRenown },
             new List<AdmiraltyOrder> { phase });

        // A phase's lower-case title, as Register prefixes it with the operation's code word.
        private static AdmiraltyOrder Lowered(AdmiraltyOrder phase)
        {
            phase.Title = Lower(phase.Title);
            phase.PenaltyRenown = 0;
            return phase;
        }

        private static string Lower(string text) => string.IsNullOrEmpty(text) ? text : char.ToLowerInvariant(text[0]) + text.Substring(1);

        // A barrier held at `at` (SeaControl's first phase's rule).
        private AdmiraltyOrder BarrierAt(GeoPoint at) => new AdmiraltyOrder
        {
            Kind = OrderKind.Barrier,
            Title = $"barrier {_battles.Where(at)}",
            Briefing = $"Keep {HoldWarships} warships or more within {BarrierNm:0} nm of the barrier point for {HoldHours:0} hours in all within {BlockadeDays:0} days.",
            DurationHours = BlockadeDays * 24,
            Area = at,
            AreaNm = BarrierNm,
            Required = (int)HoldHours,
            RewardPoints = 40,
            RewardRenown = 30,
        };

        // An area cleared of submarines at `at`: anti-submarine ships holding it (ClearRoute's rule, no convoy).
        private AdmiraltyOrder AswAt(GeoPoint at) => new AdmiraltyOrder
        {
            Kind = OrderKind.ClearRoute,
            Title = $"clear the waters {_battles.Where(at)} of submarines",
            Briefing = $"Keep {HoldWarships} anti-submarine ships or more within {AswAreaNm:0} nm of the point for {AswAreaHours:0} hours in all within {AswAreaDays:0} days.",
            DurationHours = AswAreaDays * 24,
            Area = at,
            AreaNm = AswAreaNm,
            Required = (int)AswAreaHours,
            RewardPoints = 40,
            RewardRenown = 30,
        };

        // (Free per phase, bounded, the same pay) A phase's time set between PlanTimeLeast and PlanTimeMost of its standard (a
        // hold never under its own hours plus one), its briefing's "within ..." said again. Returns the hours set.
        public double SetHours(PlanDraft draft, int phase, double hours)
        {
            if (draft == null || !draft.Timeable(phase))
                return 0;
            AdmiraltyOrder order = draft.Phases[phase];
            (double least, double most) = HoursBounds(draft, phase);
            double set = Math.Max(least, Math.Min(most, hours));
            // ((Rework G7)A strike's says again: its text has a second "within a day", the runway's, which Retimed would take for it.)
            // ((Rework G10)A land site, a Front support operation's rail phase, has no base to be said by, nor that second phrase.)
            order.Briefing = order.Kind == OrderKind.LandStrike && !order.IsSite ? StrikeBriefing(order, _state.Base(order.BaseId)?.name, order.SideId, TimeText.Span(set)) : Retimed(order.Briefing, set);
            order.DurationHours = set;
            Estimate(draft);
            return set;
        }

        // ((The planner's steppers) The hours a phase's time may be set between: PlanTimeLeast to PlanTimeMost of its standard, a
        // hold never under its own hours plus one (SetHours' bounds). (0, 0) for a phase whose time isn't set.)
        public (double Least, double Most) HoursBounds(PlanDraft draft, int phase)
        {
            if (draft == null || !draft.Timeable(phase))
                return (0, 0);
            AdmiraltyOrder order = draft.Phases[phase];
            double standard = draft.Standard[phase], least = PlanTimeLeast * standard;
            if (HoldsArea(order) || order.Kind == OrderKind.CoverLane)
                least = Math.Max(least, order.Required + 1);
            return (least, Math.Max(least, PlanTimeMost * standard));
        }

        // ((The planner's draft card) The code word the next operation of `sideId` will be given: Register's, in turn.)
        public string NextName(string sideId)
        {
            string[] names = CodeNamesOf(_state.Definition.Side(sideId));
            // ((Audit L08) The ones Prune has dropped count too, as in Register.)
            int count = _state.Operations.Count(o => o.SideId == sideId) + _state.AdmiraltyPruned.OperationsOf(sideId);
            return names[count % names.Length] + (count >= names.Length ? $" {count / names.Length + 1}" : "");
        }

        // A briefing's "within 4 days" (the last such phrase) as `hours` now.
        private static string Retimed(string briefing, double hours)
        {
            if (string.IsNullOrEmpty(briefing))
                return briefing;
            // ((The longer word first: "day" alone left the "s" of "days" behind the new time.)
            var within = new System.Text.RegularExpressions.Regex(@"within (a|an|\d+(\.\d+)?) (days|day|hours|hour)");
            System.Text.RegularExpressions.Match last = within.Matches(briefing).Cast<System.Text.RegularExpressions.Match>().LastOrDefault();
            return last == null ? briefing : briefing.Substring(0, last.Index) + $"within {TimeText.Span(hours)}" + briefing.Substring(last.Index + last.Length);
        }

        // (The player places the hold areas on the map.) A barrier's or a hunt's area placed at `at` (moved to the nearest sea);
        // false when it can't be (not a placeable phase, no sea there).
        public bool SetArea(PlanDraft draft, int phase, GeoPoint at)
        {
            if (draft == null || !draft.Placeable(phase))
                return false;
            GeoPoint sea = at;
            if (_nav != null && !_nav.TrySnapToSea(at, out sea))
                return false;
            AdmiraltyOrder order = draft.Phases[phase];
            order.Area = sea;
            order.Title = order.Kind == OrderKind.Barrier ? $"barrier {_battles.Where(sea)}" : $"clear the waters {_battles.Where(sea)} of submarines";
            // (The point is the target of a barrier or a hunt; a sea control's barrier leaves its port the target.)
            if (phase == 0 && draft.Template is OperationTemplate.Barrier or OperationTemplate.AswArea)
                draft.Target.At = sea;
            Estimate(draft);
            return true;
        }

        // The staff's estimate: his ships in reach of the first phase's ground in its time of those it needs (Reach's measure, his command's
        // groups in Career), and the staff's warning. Advice: never stops a plan in Theatre Commander.
        // ((Rework G7)A land strike's in aircraft and missiles, "0 ships in time" meaning nothing for it; a landing opening with the optional
        // strike by the landing's own first phase, so that a strike can't make an impossible landing look possible.)
        public void Estimate(PlanDraft draft)
        {
            AdmiraltyOrder first = draft.Phases.FirstOrDefault(p => !p.Optional) ?? draft.Phases.FirstOrDefault();
            if (first == null)
                return;
            // ((Rework G10: a base-only assumption would be worse, in Career the superior would always refuse) By the front, in aircraft: its rail phase has no place yet to be reached.)
            if (draft.Template == OperationTemplate.FrontSupport)
            {
                draft.Strike = StrikeReachOf(draft.Phases.Last());
                draft.InReach = draft.Strike.Aircraft;
                draft.Needed = 1;
                draft.Warning = draft.Strike.Any ? null : "Nothing of ours can reach the front: no strike aircraft in range.";
                return;
            }
            AdmiraltyOrder strike = draft.Phases.FirstOrDefault(p => p.Kind == OrderKind.LandStrike);
            draft.Strike = strike != null ? StrikeReachOf(draft.Operation.SideId, _state.Base(strike.BaseId)) : null;
            if (first.Kind == OrderKind.LandStrike)
            {
                draft.InReach = draft.Strike.Aircraft + draft.Strike.Missiles;
                draft.Needed = 1;
                draft.Warning = draft.Strike.Any ? null : "Nothing of ours can reach it: no strike aircraft or land-attack missile in range.";
                return;
            }
            // ((Rework G11, Ivy Bells) A cable tap counts submarines, and one is enough.)
            if (first.Kind == OrderKind.CableTap)
            {
                draft.InReach = TapBoatsInReach(first, draft.Operation.SideId);
                draft.Needed = 1;
                draft.Warning = draft.InReach > 0 ? null : "No submarine of ours can be there in time.";
                return;
            }
            // ((Rework G8) An insertion counts groups of submarines alone, and one is enough.)
            if (first.Kind == OrderKind.SealInsertion)
            {
                string was = first.SideId;
                first.SideId = draft.Operation.SideId;
                draft.InReach = SealReach(first).Count;
                first.SideId = was;
                draft.Needed = 1;
                draft.Warning = draft.InReach > 0 ? null : "No submarine of ours can be there in time.";
                return;
            }
            bool hold = HoldsArea(first), escort = first.Kind == OrderKind.CoverConvoy, warships = hold || escort;
            double hours = Math.Max(1, first.DurationHours - (hold ? first.Required : escort ? CoverSlackHours + EscortNeededHours : 0));
            List<TaskForce> inReach = _state.TaskForces.Where(t => Counts(draft.Operation.SideId, t) && t.Convoy == null && t.Ships.Count > 0
                                                                   && (Arrives(t, first.Area, hours) || GeoPoint.DistanceNm(t.Position, first.Area) <= first.AreaNm)).ToList();
            draft.InReach = inReach.Sum(t => t.Ships.Count(s => !warships || HoldingWarship(s) && (first.Kind != OrderKind.ClearRoute || Asw(s))));
            draft.Needed = hold ? HoldWarships : 1;
            draft.Warning = Warning(_view(draft.Operation.SideId), first, inReach);
            if (draft.InReach < draft.Needed)
                draft.Warning = $"{(first.Kind == OrderKind.ClearRoute ? "Too few anti-submarine ships" : hold || escort ? "Too few warships" : "Nothing of ours")} can be there in time "
                                + $"({draft.InReach} of {draft.Needed}). {draft.Warning}".TrimEnd();
        }

        // --- Issuing ---------------------------------------------------------------------------------------------------------

        // The plan issued (Theatre Commander), or proposed to his superior and answered at once (Career): approved, it is registered as planned
        // and started (a run's convoy sails: SailRun); refused, nothing changes. Its target taken by another order meanwhile: refused.
        public PlanResult Issue(PlanDraft draft)
        {
            string side = _state.PlayerSideId;
            if (draft == null)
                return new PlanResult { Text = "No plan to issue." };
            if (PlanRefused(side) is string refused)
                return new PlanResult { Text = refused };
            if (PlanTypeRefused(draft.Template) is string waiting)
                return new PlanResult { Text = waiting };
            // ((Rework G11, Ivy Bells) A draft left open while the staff offered one, or the war's three used since.)
            if (draft.Template == OperationTemplate.CableTap && !TapAvailable)
                return new PlanResult { Text = TapNotNow };
            // ((Rework G8) The same for an insertion: one at a time, a week apart.)
            if (draft.Template == OperationTemplate.SealInsertion && SealPlanRefused() is string sealRefused)
                return new PlanResult { Text = sealRefused };
            // ((Rework G7)A strike by its place, among the strike orders only: Taken.)
            if (draft.Phases.Any(Taken))
                return new PlanResult { Text = $"{draft.Target.Name} is another order's already." };
            Estimate(draft);
            bool approved = !InCareer || draft.InReach >= draft.Needed;
            string reply = InCareer ? AnswerTo(draft, approved) : null;
            if (!approved)
            {
                _state.Tell(side, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Notice);
                return new PlanResult { Text = reply, Reply = reply };
            }
            AdmiraltyOperation operation = Register(draft.Operation, draft.Phases, side, draft.Template);
            operation.Planned = true;
            operation.Seen = true;
            operation.Warning = draft.Warning;
            string started = Start(operation);
            // (Approved but it couldn't start (a run's convoy not formed): the why, not the yes.)
            if (started != null)
                return new PlanResult { Text = started, Operation = operation };
            _state.NextPlanned = _state.Now.AddHours(PlanEveryHours);
            // (And its type's own wait, from the same moment: refused or not started, nothing is used, as the day's.)
            if (PlanTypeWaitHours(draft.Template) > 0)
                _state.PlanTypeNext[draft.Template.ToString()] = _state.Now.AddHours(PlanTypeWaitHours(draft.Template));
            AdmiraltyOrder first = PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active);
            string text = InCareer ? $"{Career.SuperiorName(_state)}: {reply}" : $"Operation {operation.Name}, planned by you, is under way. {first?.Title}, due {TimeText.At(first?.Deadline ?? _state.Now)}.";
            _state.Tell(side, text, MessageKind.Admiralty, MessageLevel.Notice);
            return new PlanResult { Done = true, Text = InCareer ? reply : text, Operation = operation, Reply = reply, Approved = reply != null };
        }

        // An operation started: (a run) its convoy sailed, Active, its first phase begun. Null when started; else why not (called off, no cost).
        private string Start(AdmiraltyOperation operation)
        {
            if (operation.Template == OperationTemplate.ConvoyRun && !SailRun(operation))
            {
                operation.Status = OrderStatus.Active;
                operation.Issued = _state.Now;
                EndOperation(operation, OrderStatus.Cancelled, "The convoy could not be formed: nothing left to carry, or no way by sea.");
                return "The convoy could not be formed: nothing left to carry, or no way by sea.";
            }
            operation.Status = OrderStatus.Active;
            operation.Issued = _state.Now;
            if (!(NextPhase(operation) is AdmiraltyOrder first))
            {
                EndOperation(operation, OrderStatus.Cancelled, "None of its phases could begin: what they were about is gone.");
                return "None of its phases could begin: what they were about is gone.";
            }
            Activate(first);
            return null;
        }

        // --- Changes ---------------------------------------------------------------------------------------------------------

        // Why `operation` can't be given more time now (null: it can): not under way; its phase under way a convoy's cover; given already.
        public string MoreTimeRefused(AdmiraltyOperation operation)
        {
            AdmiraltyOrder phase = operation == null ? null : PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active);
            if (operation == null || operation.Status != OrderStatus.Active || !_state.IsPlayerSide(operation.SideId) || phase == null)
                return "Not under way.";
            // ((Rework G9-5) Take back stands where More time did.)
            if (operation.HandedTo != 0)
                return "It is in a commander's hands: take it back first.";
            if (phase.Kind == OrderKind.CoverConvoy)
                return "A convoy's arrival decides this phase: no more time to give.";
            // ((Rework G11, Ivy Bells) It is to be done within its days, or not at all.)
            if (phase.Kind == OrderKind.CableTap)
                return "A cable tap has no more time to give.";
            return phase.MoreTimeGiven ? "More time was given to this phase already." : null;
        }

        // (More time for the phase under way) Half its time again, once; in Career asked of the superior, granted at once.
        public PlanResult MoreTime(AdmiraltyOperation operation)
        {
            if (MoreTimeRefused(operation) is string refused)
                return new PlanResult { Text = refused };
            AdmiraltyOrder phase = PhasesOf(operation).First(p => p.Status == OrderStatus.Active);
            double more = Math.Round(phase.DurationHours * MoreTimeShare);
            phase.Deadline = phase.Deadline.AddHours(more);
            phase.MoreTimeGiven = true;
            string text = InCareer ? Granted("time", operation, more) : $"Operation {operation.Name}: {more:0} more hours for phase {phase.Phase}, now due {TimeText.At(phase.Deadline)}.";
            _state.Tell(operation.SideId, InCareer ? $"{Career.SuperiorName(_state)}: {text}" : text, MessageKind.Admiralty, MessageLevel.Routine);
            return new PlanResult { Done = true, Text = text, Operation = operation, Reply = InCareer ? text : null, Approved = InCareer };
        }

        // (Calling off costs the same as failing.) An operation under way called off: it fails (Career -25; Theatre Commander its
        // renown penalty, war will -5), what its phases earned kept; in Career asked of the superior, granted at once.
        public PlanResult CallOff(AdmiraltyOperation operation)
        {
            if (operation == null || operation.Status != OrderStatus.Active || !_state.IsPlayerSide(operation.SideId))
                return new PlanResult { Text = "Not under way." };
            string text = InCareer ? (operation.Template == OperationTemplate.CableTap ? "Very well. Bring her away; the cable can wait." : Granted("calloff", operation, 0)) : null;
            foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(p => p.Status == OrderStatus.Active))
                phase.Status = OrderStatus.Cancelled;
            // ((Rework G11, Ivy Bells) A planned tap called off costs nothing: a message and a LAPSED row.)
            if (operation.Template == OperationTemplate.CableTap)
            {
                EndOperation(operation, OrderStatus.Lapsed, "Called off.", quiet: true);
                _state.Tell(operation.SideId, InCareer ? $"{Career.SuperiorName(_state)}: {text}" : $"Operation {operation.Name} called off. No penalty.", MessageKind.Admiralty, MessageLevel.Routine);
                return new PlanResult { Done = true, Text = text ?? $"Operation {operation.Name} called off.", Operation = operation, Reply = text, Approved = text != null };
            }
            EndOperation(operation, OrderStatus.Failed, InCareer ? $"Called off with {Career.SuperiorName(_state)}'s leave." : "Called off by you.");
            if (InCareer)
                _state.Tell(operation.SideId, $"{Career.SuperiorName(_state)}: {text}", MessageKind.Admiralty, MessageLevel.Routine);
            return new PlanResult { Done = true, Text = text ?? $"Operation {operation.Name} called off.", Operation = operation, Reply = text, Approved = text != null };
        }

        // Why a staff offer can't be changed (null: it can): not on offer; a counter to a landing (its landing is its target); planned.
        public string ChangeRefused(AdmiraltyOperation operation)
        {
            if (operation == null || operation.Status != OrderStatus.Offered || !_state.IsPlayerSide(operation.SideId))
                return "That offer is no longer open.";
            if (operation.Template == OperationTemplate.CounterLanding)
                return "A counter to a landing has its landing for target: it can't be changed.";
            // (A front's escort (one cover phase) has no other shape to redraw: as offered, or not at all.)
            if (operation.Template == OperationTemplate.ConvoyRun && PhasesOf(operation).Count() == 1)
                return "A front's escort sails for its front's port: it can't be changed.";
            return null;
        }

        // (The words when an offer can't be redrawn on its own target now (ChangeDraft null): the change refused, never another
        // target in its place.)
        public const string NotRedrawn = "This offer can't be redrawn now: accept or decline it as it stands.";

        // A draft to change `operation` with: its type on its own target, its phases' times as offered; the target list is PlanTargets(its type).
        // Null: it can't be redrawn (the change refused, NotRedrawn: never another target in its place).
        public PlanDraft ChangeDraft(AdmiraltyOperation operation)
        {
            if (ChangeRefused(operation) != null)
                return null;
            if (operation.Template == OperationTemplate.FleetAction && SharedFleet != null)
                return SharedFleet.FirstOrDefault(c => c.Offer == operation.Id)?.Preview(this, _state.PlayerSideId);
            List<AdmiraltyOrder> phases = PhasesOf(operation).ToList();
            AdmiraltyOrder lead = phases.FirstOrDefault(p => p.BaseId != null || p.TargetId != 0 || p.CellId != null) ?? phases.FirstOrDefault();
            if (lead == null)
                return null;
            // ((Rework G10)A front's by its front.)
            if (operation.Template == OperationTemplate.FrontSupport)
            {
                PlanDraft front = FrontOfferTarget(operation) is PlanTarget at ? Draft(operation.Template, at) : null;
                if (front != null)
                    for (int i = 0; i < front.Phases.Count && i < phases.Count; i++)
                        if (front.Timeable(i) && phases[i].DurationHours > 0)
                            SetHours(front, i, phases[i].DurationHours);
                return front;
            }
            // (Its own target is Ordered by itself, so on no list: rebuilt from the offer. A beach by its cell and sea point; a convoy
            // at sea by its group and the port it is bound for; a run by its port and that port's depot; a fleet by its group.)
            TaskForce group = lead.TargetId != 0 ? _state.TaskForces.FirstOrDefault(t => t.Id == lead.TargetId) : null;
            string baseId = lead.BaseId ?? group?.Convoy?.ToBaseId;
            var own = new PlanTarget
            {
                Key = "offer",
                // (An enemy group as the fog lets the side name it: by where it is believed to be, not its own name.)
                Name = lead.CellId != null ? $"The beach {Landings?.BeachPlace(lead.CellId)}" : baseId != null ? _state.Base(baseId)?.name ?? lead.Title
                    : group != null && group.SideId != operation.SideId ? $"The enemy force {_battles.Where(lead.Area)}" : group?.Name ?? lead.Title,
                At = lead.Area,
                BaseId = baseId,
                MoverId = lead.TargetId,
                Cell = lead.CellId != null ? Landings?.Fronts?.Map?.Cell(lead.CellId) : null,
                Sea = lead.Area,
                DepotId = operation.Template == OperationTemplate.ConvoyRun && lead.TargetId == 0 && baseId != null && _state.Base(baseId) is BaseDefinition to ? Supply.SourceOf(_state, to)?.id : null,
            };
            if (lead.CellId != null && own.Cell == null)
                return null;
            PlanDraft draft = Draft(operation.Template, own);
            // (Its phases' times as offered.)
            if (draft != null)
                for (int i = 0; i < draft.Phases.Count && i < phases.Count; i++)
                    if (draft.Timeable(i) && phases[i].DurationHours > 0)
                        SetHours(draft, i, phases[i].DurationHours);
            return draft;
        }

        // (Changing a staff offer before accepting it: another target, more time.) The offer replaced by `draft` (its type, another
        // target or other times), on the board in its place until the same hour; in Career asked of the superior, answered at once (by reach).
        public PlanResult ChangeOffer(AdmiraltyOperation operation, PlanDraft draft)
        {
            if (ChangeRefused(operation) is string refused)
                return new PlanResult { Text = refused };
            if (draft == null || draft.Template != operation.Template)
                return new PlanResult { Text = "No change to make." };
            Estimate(draft);
            bool approved = !InCareer || draft.InReach >= draft.Needed;
            string reply = InCareer ? AnswerTo(draft, approved) : null;
            if (!approved)
            {
                _state.Tell(operation.SideId, $"{Career.SuperiorName(_state)}: {reply}", MessageKind.Admiralty, MessageLevel.Notice);
                return new PlanResult { Text = reply, Reply = reply };
            }
            // (The old offer withdrawn quietly, its slot on the board kept by the new one: no cost, no cooldown, no paper.)
            DateTime lapses = operation.OfferLapses;
            operation.Status = OrderStatus.Cancelled;
            foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(p => p.Status == OrderStatus.Pending))
                phase.Status = OrderStatus.Cancelled;
            if (draft.Phases.Any(Taken))
            {
                operation.Status = OrderStatus.Offered;
                foreach (AdmiraltyOrder phase in PhasesOf(operation).Where(p => p.Status == OrderStatus.Cancelled))
                    phase.Status = OrderStatus.Pending;
                return new PlanResult { Text = $"{draft.Target.Name} is another order's already." };
            }
            AdmiraltyOperation changed = Register(draft.Operation, draft.Phases, operation.SideId, draft.Template);
            changed.OfferLapses = lapses;
            changed.Seen = true;
            changed.Warning = draft.Warning;
            string text = InCareer ? reply : $"Operation {operation.Name} changed: now Operation {changed.Name}, {changed.Summary}";
            _state.Tell(operation.SideId, InCareer ? $"{Career.SuperiorName(_state)}: {reply}" : text, MessageKind.Admiralty, MessageLevel.Routine);
            return new PlanResult { Done = true, Text = text, Operation = changed, Reply = reply, Approved = reply != null };
        }

        // --- The superior's voice (some flavour in the refusal or acceptance, a bit of role play) -----------------------------------------

        // His superior's temper, from the person holding the post above (his traits: Commanders, CareerRecord): bold, careful, sharp, or the
        // plain voice of a staff (a fleet's headquarters, the national command: no one person).
        private string Temper()
        {
            CommandNode node = Career.SuperiorNode(_state);
            CommanderPerson person = node == null ? null : Commanders.PersonOf(_state, node);
            if (person == null)
                return "staff";
            return TemperTrait(person) switch
            {
                "caustic" => "sharp",
                "aggressive" or "reckless" => "bold",
                "cautious" or "hesitant" => "careful",
                _ => "plain",
            };
        }

        // ((The planner's answer card: his portrait and character) The trait of his that sets his voice (Temper), null for the
        // plain voice: caustic first, then aggressive or reckless, then cautious or hesitant.
        public static string TemperTrait(CommanderPerson person)
        {
            if (person == null)
                return null;
            foreach (string trait in new[] { "caustic", "aggressive", "reckless", "cautious", "hesitant" })
                if (person.Personality.Contains(trait) || person.Flaws.Contains(trait))
                    return trait;
            return null;
        }

        // His answer to this draft.
        private string AnswerTo(PlanDraft draft, bool approved) => draft.Template == OperationTemplate.FrontSupport ? FrontReply(approved, draft)
            : Reply(approved, draft.Operation.Summary, draft.Target.Name, draft.Warning, draft.InReach < draft.Needed);

        // His answer to a plan or a changed offer: approved (the staff's warning passed on), or refused (out of reach, or the warning itself).
        private string Reply(bool approved, string summary, string target, string warning, bool outOfReach)
        {
            var voice = new Voice("plan", Story.Hash($"{target}:{_state.Now:yyyyMMddHH}"));
            string temper = Temper();
            string note = string.IsNullOrWhiteSpace(warning) ? "" : $" The staff notes: {warning.TrimEnd('.')}.";
            if (approved)
                return temper switch
                {
                    "bold" => voice.Pick("yes", $"Approved, and about time. {target} it is: go in hard.{note}", $"Approved. That's the spirit: {target}, and don't stop to ask twice.{note}"),
                    "careful" => voice.Pick("yes", $"Approved, with care.{note} Don't let {target} cost us more than it's worth.", $"Approved. Mind your fuel and your flanks on the way to {target}.{note}"),
                    "sharp" => voice.Pick("yes", $"Approved. I expect results at {target}, not reports.{note}", $"Fine. {target}. Don't make me regret it.{note}"),
                    "staff" => voice.Pick("yes", $"Your plan is approved: {summary}{note}", $"Approved as submitted: {summary}{note} Carry on."),
                    _ => voice.Pick("yes", $"Approved. Good hunting at {target}.{note}", $"Your plan for {target} is approved.{note} Carry on."),
                };
            string why = outOfReach ? $"nothing of yours can be at {target} in time" : "the staff's estimate is against it";
            return temper switch
            {
                "bold" => voice.Pick("no", $"Not approved, and it pains me: {why}. Bring me something you can reach.", $"No. I like the nerve, but {why}."),
                "careful" => voice.Pick("no", $"Not approved: {why}. We don't send ships where they can't arrive.", $"No. {Capital(why)}; think it through and come back to me."),
                "sharp" => voice.Pick("no", $"Not approved. {Capital(why)}. Come back when you have a plan.", $"No. Did you look at a chart? {Capital(why)}."),
                "staff" => voice.Pick("no", $"Your plan is not approved: {why}.", $"Not approved: {why}. Resubmit when the force can be there."),
                _ => voice.Pick("no", $"Not approved: {why}.", $"No: {why}. Try again when you're closer."),
            };
        }

        // His word on a change asked: more time (`more` hours) or a call-off.
        private string Granted(string what, AdmiraltyOperation operation, double more)
        {
            var voice = new Voice($"change:{what}", operation.Id);
            string temper = Temper();
            if (what == "time")
                return temper switch
                {
                    "bold" => voice.Pick("time", $"{more:0} more hours. Use them to finish it, not to wait.", $"You have {more:0} hours more. Push."),
                    "careful" => voice.Pick("time", $"Granted: {more:0} hours more. Better late and whole.", $"{more:0} more hours. Take them, and take care."),
                    "sharp" => voice.Pick("time", $"{more:0} hours. That is all you get.", $"Granted, once. {more:0} hours."),
                    "staff" => voice.Pick("time", $"Approved: {more:0} more hours for Operation {operation.Name}.", $"Operation {operation.Name}: the time is extended by {more:0} hours."),
                    _ => voice.Pick("time", $"Granted: {more:0} more hours for Operation {operation.Name}.", $"You have {more:0} hours more."),
                };
            return temper switch
            {
                "bold" => voice.Pick("off", $"Called off. I don't like it, and the record won't either.", $"Very well, call it off. We'll speak of it later."),
                "careful" => voice.Pick("off", $"Called off. Better that than throwing ships away.", $"Agreed: call it off and bring them home."),
                "sharp" => voice.Pick("off", $"Called off. It goes on your record as it is.", $"Fine. Called off. Don't make a habit of it."),
                "staff" => voice.Pick("off", $"Operation {operation.Name} is called off, as requested.", $"Your request is granted: Operation {operation.Name} is called off."),
                _ => voice.Pick("off", $"Called off, as you ask.", $"Agreed. Operation {operation.Name} is called off."),
            };
        }
    }
}
