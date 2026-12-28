using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G7: a land strike order, carried out with the existing Strike base) The order
    // (OrderKind.LandStrike) on an enemy airfield, depot or port, aircraft or ship and submarine missiles alike, through BaseStrikes as it is:
    // - the target is a place (Invasions.Place: Kadena AB and White Beach match however the strike was aimed); the order names one of them
    //   (AdmiraltyOrder.StrikeTarget), one strike order a place (StrikeOrdered) and the other kinds of order don't see it (Ordered);
    // - "finished by a visible effect, the moment a strike made after the order began causes it": an airfield's runway out for 24 hours or more
    //   (BaseStrikes.RunwayHours of the weight that counted for it in the 24-hour window, AdmiraltyOrder.StrikeCounted), a depot's output cut or a port's
    //   stocks destroyed, one strike of DepotStrikes.MinWeight or more, read off the strike as it lands (OnStrikeLanded, from BaseStrikes.Landed and
    //   Battles.FieldHit);
    // - only strikes landing while it is under way count; in Career only his own command's (HisStrike), though a base commander's on Automatic
    //   counts in Theatre Commander, nobody being told to fly it; a salvo still in the air holds the deadline until it lands (OnItsWay);
    // - offered only when tied to something: a war plan objective or a base within LandingStrikeNm of his landing under way (StrikeTies), only
    //   when his command can really deliver it (CanStrike: the one test of offers, Fits and the planner), and with the orders' usual room;
    // - it pays as a lane raid, LandStrikeDays, no war will; in Career the usual points. Base lost or taken meanwhile: withdrawn (Gone, GoneOutcome).
    // What it says of a base never goes beyond what the side has seen (StrikeDefences, StrikeSeen). Text the screens read is here: the paper's lines
    // by target kind, the progress line, the card's place.
    internal sealed partial class Admiralty
    {
        // (Rework G7's defaults: pay as a lane raid, 5 days, no war will; the AI's rule, Commander.LandingFieldsNm, for a landing's fields.)
        public const double LandStrikeDays = 5, LandingStrikeNm = AI.Commander.LandingFieldsNm, RunwayHoursWanted = 24;
        // (The circle round the target: the base is the area.)
        public const double LandStrikeAreaNm = 40;

        // Set by CampaignSim. Null in a test's Admiralty made alone: nothing can reach anything.
        public BaseStrikes Strikes;

        private List<BaseDefinition> StrikePlace(BaseDefinition b) => Landings?.Place(b) ?? new List<BaseDefinition> { b };

        // --- Who can do it ------------------------------------------------------------------------------------------------

        // What of the side's (his command's in Career) can reach `target` now: BaseStrikes.ReachOf.
        public StrikeReach StrikeReachOf(string sideId, BaseDefinition target) =>
            Strikes == null ? new StrikeReach() : Strikes.ReachOf(target, sideId, t => Counts(sideId, t), q => !CareerOrder(sideId) || Career.CommandsSquadron(_state, q));

        // ((Rework G7) The same at a point: a land site's.)
        public StrikeReach StrikeReachOf(string sideId, GeoPoint at) =>
            Strikes == null ? new StrikeReach() : Strikes.ReachOf(at, sideId, t => Counts(sideId, t), q => !CareerOrder(sideId) || Career.CommandsSquadron(_state, q));

        // ((Rework G10) Whether a strike there is within his reach at all, whatever his aircraft are doing now: BaseStrikes.CouldReach.)
        private bool StrikeCouldReach(string sideId, GeoPoint at) =>
            Strikes != null && Strikes.CouldReach(at, sideId, t => Counts(sideId, t), q => !CareerOrder(sideId) || Career.CommandsSquadron(_state, q));

        // What of the side's can reach what an order is about: a base's, a land site's.
        public StrikeReach StrikeReachOf(AdmiraltyOrder order) => order.IsAirSupport ? AirReachOf(order) : order.IsSite ? StrikeReachOf(order.SideId, order.Area) : StrikeReachOf(order.SideId, _state.Base(order.BaseId));

        // ((Offered yet undoable before: in Theatre Fits was always true, and Career fell through to 'any ship arrives', so a gun destroyer fitted) Whether
        // the side can really deliver a strike on `target`: the one test of the offers, Fits and the planner.
        public bool CanStrike(string sideId, BaseDefinition target) => StrikeReachOf(sideId, target).Any;

        // A strike delivered by his command, in Career (HisStrike's and OnItsWay's test): a salvo his command fired (Salvo.ByHisCommand: its group or carrier
        // may be sunk by now), else by its group, else its carrier's group, else its squadron.
        private bool HisStriker(string sideId, int groupId, int carrierHullId, int squadronId, bool byHisCommand)
        {
            if (!CareerOrder(sideId) || byHisCommand)
                return true;
            if (groupId != 0)
                return Counts(sideId, _state.TaskForces.FirstOrDefault(t => t.Id == groupId));
            if (carrierHullId != 0)
                return Counts(sideId, _state.TaskForces.FirstOrDefault(t => t.Ships.Any(s => s.Id == carrierHullId)));
            return Career.CommandsSquadron(_state, _state.Squadron(squadronId));
        }

        // A landed strike that counts for the side's orders: its own, in Career his command's; a battle played, one his command fought in.
        private bool HisStrike(string sideId, StrikeLanded strike) =>
            strike.AttackerSideId == sideId && (strike.Battle != null ? HisBattle(sideId, strike.Battle) : HisStriker(sideId, strike.GroupId, strike.CarrierHullId, strike.SquadronId, strike.ByHisCommand));

        // --- What it is about ----------------------------------------------------------------------------------------------

        public LandTargetKind TargetKindOf(BaseDefinition b) => b.kind == BaseKind.AirBase ? LandTargetKind.Airfield : _state.IsDepot(b) ? LandTargetKind.Depot : LandTargetKind.Port;

        // What a strike on this place is aimed at, as the lists have it: its depot (Shanghai), else its airfield (Kadena AB, for White
        // Beach), else the port.
        public BaseDefinition StrikePoint(BaseDefinition b)
        {
            string holder = _state.OwnerOf(b.id);
            List<BaseDefinition> place = StrikePlace(b).Where(x => _state.OwnerOf(x.id) == holder).ToList();
            return place.FirstOrDefault(_state.IsDepot) ?? place.FirstOrDefault(x => x.kind == BaseKind.AirBase) ?? b;
        }

        // A strike order offered or under way on this place (one strike order per place).
        public bool StrikeOrdered(BaseDefinition target)
        {
            if (target == null)
                return false;
            List<BaseDefinition> place = StrikePlace(target);
            return Ours.Any(o => o.Kind == OrderKind.LandStrike && (Open(o.Status) || o.Status == OrderStatus.Pending) && place.Any(x => x.id == o.BaseId));
        }

        // Another order holds what this phase is about (Issue, ChangeOffer): for a strike another strike order on its place, else as Ordered.
        // ((Rework G10) Air support by its front; a rail phase has no junction yet to be another's.)
        private bool Taken(AdmiraltyOrder phase) => phase.IsAirSupport ? AirOrdered(phase.SiteFrontId, phase) : phase.PickedAsItBegins ? false
            : phase.Kind == OrderKind.LandStrike ? StrikeOrdered(_state.Base(phase.BaseId)) : Ordered(phase.TargetId, phase.BaseId);

        // A strike order's words, its area, its pay (a lane raid's) and its time.
        private AdmiraltyOrder LandStrikeOrder(BaseDefinition target, string chip, string why)
        {
            LandTargetKind kind = TargetKindOf(target);
            var order = new AdmiraltyOrder
            {
                Kind = OrderKind.LandStrike,
                StrikeTarget = kind,
                Title = StrikeTitle(kind, target.name),
                DurationHours = LandStrikeDays * 24,
                BaseId = target.id,
                Area = _state.Position(target),
                AreaNm = LandStrikeAreaNm,
                Required = kind == LandTargetKind.Airfield ? (int)RunwayHoursWanted : (int)DepotStrikes.MinWeight,
                RewardPoints = 50,
                RewardRenown = 40,
                PenaltyRenown = 15,
                StrikeChip = chip,
                StrikeWhy = why,
            };
            order.Briefing = StrikeBriefing(order, target.name, _state.PlayerSideId, $"{LandStrikeDays:0} days");
            return order;
        }

        // --- Offers -------------------------------------------------------------------------------------------------------

        // The strike on `target` offered to the side, tied to what `chip` and `why` say.
        public AdmiraltyOrder OfferStrike(string sideId, BaseDefinition target, string chip, string why) => OfferOrder(LandStrikeOrder(target, chip, why), sideId);

        // (The staff offers one only when it is tied to something; the normal room, as OfferLaneRaid) A strike the staff ties to the war
        // plan or to a landing, the first that isn't ordered, lately refused or just struck, and that his command can deliver (Fits).
        private void OfferLandStrike(string sideId)
        {
            if (Strikes == null || _state.Now < _state.NextAdmiraltyOrder
                || Standing.Count(o => o.SideId == sideId && !Urgent(o) && o.WarPlan == 0) >= MaxIntelOrders
                || !CareerRoom(Standing.Where(o => o.SideId == sideId)))
                return;
            foreach (var (target, chip, why) in StrikeTies(sideId))
            {
                if (StrikeOrdered(target) || StrikePlace(target).Any(x => RecentlyRefused(OrderKind.LandStrike, 0, x.id)) || JustStruck(target))
                    continue;
                AdmiraltyOrder order = LandStrikeOrder(target, chip, why);
                order.SideId = sideId;
                if (!Fits(order))
                    continue;
                OfferOrder(order, sideId);
                _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                return;
            }
        }

        // ((Not asked; the builder's) A place struck within the day already shows what an order would ask for, and an order just carried out would come
        // straight back to be paid again: not offered until that strike's window has closed.)
        private bool JustStruck(BaseDefinition target) =>
            _state.StrikesTaken.TryGetValue((_state.Definition.ColocatedPort(target) ?? target).id, out BaseStrikeWindow window) && (_state.Now - window.Since).TotalHours < BaseStrikes.WindowHours;

        // What a strike can be tied to, in turn: each war plan objective of the side still the enemy's, the next and those come due (a place's depot,
        // field or port: StrikePoint), then the enemy's bases within LandingStrikeNm of each landing of his under way, airfields first, nearest first.
        private IEnumerable<(BaseDefinition Target, string Chip, string Why)> StrikeTies(string sideId)
        {
            var seen = new HashSet<string>();
            foreach (var (objective, name, which) in PlanObjectives(sideId))
            {
                BaseDefinition target = StrikePoint(objective);
                if (seen.Add(target.id))
                    yield return (target, $"War plan objective: {name}",
                                  target != objective ? $"{name} is {which}, and {target.name} covers it." : name == objective.name ? $"{name} is {which}." : $"{name} ({objective.name}) is {which}.");
            }
            foreach (var (at, where, operation) in LandingsUnderWay(sideId))
                foreach (var (target, nm) in _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != sideId)
                             .Select(StrikePoint).Distinct().Select(b => (Base: b, Nm: GeoPoint.DistanceNm(_state.Position(b), at))).Where(x => x.Nm <= LandingStrikeNm)
                             .OrderBy(x => x.Base.kind == BaseKind.AirBase ? 0 : 1).ThenBy(x => x.Nm).ThenBy(x => x.Base.id, StringComparer.Ordinal).ToList())
                    if (seen.Add(target.id))
                    {
                        string named = operation != null ? $" (Operation {operation})" : "";
                        yield return nm <= CampaignDefinition.ColocatedNm
                            ? (target, $"At your landing {where}", $"{target.name} covers your landing {where}{named}.")
                            : (target, $"{nm:0} nm from your landing {where}", $"{target.name} is {nm:0} nm from your landing {where}{named}, within the {LandingStrikeNm:0} nm the staff looks at.");
                    }
        }

        // Each war plan objective of the side still the enemy's: the next, and those come due: its name, and which it is.
        private IEnumerable<(BaseDefinition Objective, string Name, string Which)> PlanObjectives(string sideId)
        {
            bool next = true;
            foreach (WarPlanEntry entry in (_state.Definition.warPlan ?? new List<WarPlanEntry>()).Where(e => e.side == sideId))
            {
                BaseDefinition objective = _state.Base(entry.target);
                if (objective == null || _state.OwnerOf(objective.id) == sideId || _state.OwnerOf(objective.id) == null)
                    continue;
                bool isNext = next;
                next = false;
                if (!isNext && _state.Now < _state.Definition.start.AddHours(entry.hours))
                    continue;
                yield return (objective, string.IsNullOrWhiteSpace(entry.name) ? objective.name : entry.name.Trim(), isNext ? "the war plan's next objective" : "an objective of the war plan");
            }
        }

        // His landings under way (`where`: "at Tsoying", "on the beach near Pusan"): the capture and beach phases of his operations under way, his
        // capture orders, and his groups with an Invade or Land on this beach mission.
        private IEnumerable<(GeoPoint At, string Where, string Operation)> LandingsUnderWay(string sideId)
        {
            var told = new HashSet<string>();
            foreach (AdmiraltyOrder order in Ours.Where(o => o.SideId == sideId && (o.Kind == OrderKind.CapturePort || o.Kind == OrderKind.LandBeach)
                                                             && (o.Status == OrderStatus.Active || o.Status == OrderStatus.Pending && OperationOf(o)?.Status == OrderStatus.Active)))
            {
                if (order.Kind == OrderKind.CapturePort && _state.Base(order.BaseId) is BaseDefinition port)
                {
                    if (told.Add(port.id))
                        yield return (_state.Position(port), $"at {port.name}", OperationOf(order)?.Name);
                }
                else if (order.CellId != null && told.Add(order.CellId))
                    yield return (order.Area, $"on the beach {Landings?.BeachPlace(order.CellId)}", OperationOf(order)?.Name);
            }
            foreach (TaskForce group in _state.TaskForces.Where(t => t.AtSea && Counts(sideId, t) && t.Mission != null))
            {
                if (group.Mission.Kind == MissionKind.Invade && _state.Base(group.Mission.BaseId) is BaseDefinition port && told.Add(port.id))
                    yield return (_state.Position(port), $"at {port.name}", null);
                else if (group.Mission.Kind == MissionKind.LandBeach && group.Mission.CellId != null && told.Add(group.Mission.CellId))
                    yield return (group.Mission.Point, $"on the beach {Landings?.BeachPlace(group.Mission.CellId)}", null);
            }
        }

        // --- What lands -------------------------------------------------------------------------------------------------------

        // (Finished by a visible effect, the moment a strike made after the order began causes it) A strike down on a place: the strike
        // orders under way on it take it if it counts (HisStrike), the last landed noted for the progress line; the one whose effect it brings about is
        // done at once. A field hit in a battle played counts for an airfield's order only: nothing of a depot's or a port's is hit there.
        public void OnStrikeLanded(StrikeLanded strike)
        {
            // (Shot down to the last, it is still told. Nothing landed, so nothing for the line, the bar or the order.)
            if (strike.Weight <= 0)
                return;
            // ((Rework G7) A land site's own order: AdmiraltySites.)
            if (strike.Site != null)
            {
                OnSiteLanded(strike);
                return;
            }
            // ((Rework G10) A plain rail strike: the order on that junction's, AdmiraltyFrontTargets.)
            if (strike.RailNodeId != null)
            {
                OnRailLanded(strike);
                return;
            }
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.LandStrike && strike.Place.Any(x => x.id == o.BaseId)).ToList())
            {
                // (A salvo in the air holds the deadline until it lands: what is let go after the deadline, during that hold, is no part of it;
                // nor what was let go before the order began: only a strike made after the order began causes it.)
                if (!HisStrike(order.SideId, strike) || strike.Battle != null && order.StrikeTarget != LandTargetKind.Airfield || !WithinOrder(order, strike.LaunchedAt))
                    continue;
                order.StrikeLanded = true;
                order.StrikeWeight = strike.Weight;
                if (order.StrikeTarget == LandTargetKind.Airfield)
                    AddCounted(order, strike);
                order.Progress = order.StrikeTarget == LandTargetKind.Airfield ? StrikeHoursOut(order) : strike.Weight;
                if (!Finishes(order, strike))
                    continue;
                order.StrikeResult = StrikeResult(order, strike);
                Complete(order, DoneWhy(order));
            }
        }

        // Let go within the order's time: from its start to its deadline.
        private static bool WithinOrder(AdmiraltyOrder order, DateTime launched) => launched >= order.Issued && launched <= order.Deadline;

        // This strike's weight added to what has counted for the order in its place's strike window (a window opened since: from nothing, as the runway's own
        // weight begins again).
        private void AddCounted(AdmiraltyOrder order, StrikeLanded strike)
        {
            DateTime since = BaseStrikes.Window(_state, strike.Base).Since;
            if (order.StrikeCountedSince != since)
            {
                order.StrikeCountedSince = since;
                order.StrikeCounted = 0;
            }
            order.StrikeCounted += strike.Weight;
        }

        // (A strike made after the order began causes it; item 3, only his own command's) A runway: the hours asked by the weight of the strikes
        // that counted for this order alone (StrikeCounted), never the window's whole weight, with strikes from before the order and other commands' in it.
        // A depot's or a port's: one strike of MinWeight or more.
        private static bool Finishes(AdmiraltyOrder order, StrikeLanded strike) => order.StrikeTarget == LandTargetKind.Airfield
            ? BaseStrikes.RunwayHours(order.StrikeCounted) >= RunwayHoursWanted
            : DepotStrikes.Counts(strike.Weight);

        // The outcome paper's sentence: the strike report's own. A port's order finished with no stock to burn (the place empty, or its window's StockShareMost
        // reached already) says that rather than "Little damage done."; BaseStrikes.Done's 0.5 t is what it calls stock destroyed.
        private string StrikeResult(AdmiraltyOrder order, StrikeLanded strike) => order.StrikeTarget == LandTargetKind.Port && strike.StockT < 0.5
            ? $"a strike of {strike.Weight:0} came down on {BaseName(order)}, but little or no stock was left there to destroy"
            : strike.Done;

        // (A salvo in the air holds the deadline until it lands) Missiles of his (his command's in Career) in the air at the deadline and still
        // flying at the order's place; a salvo fired since holds nothing.
        private bool OnItsWay(AdmiraltyOrder order)
        {
            if (order.Kind != OrderKind.LandStrike)
                return false;
            // ((Rework G10) A rail junction's: the salvos flying at its node.)
            if (order.IsRailSite)
                return _state.Salvos.Any(s => s.SideId == order.SideId && s.RailNodeId == order.SiteRailId && WithinOrder(order, s.LaunchedAt) && HisStriker(order.SideId, s.GroupId, s.CarrierHullId, s.SquadronId, s.ByHisCommand));
            // ((Rework G7) A land site's: the salvos naming its order.)
            if (order.IsSite)
                return _state.Salvos.Any(s => s.SiteOrderId == order.Id && WithinOrder(order, s.LaunchedAt) && HisStriker(order.SideId, s.GroupId, s.CarrierHullId, s.SquadronId, s.ByHisCommand));
            if (!(_state.Base(order.BaseId) is BaseDefinition target))
                return false;
            List<BaseDefinition> place = StrikePlace(target);
            return _state.Salvos.Any(s => s.SideId == order.SideId && s.RailNodeId == null && WithinOrder(order, s.LaunchedAt) && place.Any(x => x.id == s.BaseId)
                                          && HisStriker(order.SideId, s.GroupId, s.CarrierHullId, s.SquadronId, s.ByHisCommand));
        }

        // --- The MISSION panel's list and verdict (Rework G7) -----------------------

        // The land sites whose orders of the side's are running: the strike list's rows while they run. ((Rework G10) A rail junction's is the plain Strike a rail target list's row, undefended.)
        public List<AdmiraltyOrder> RunningSites(string sideId) => Active.Where(o => o.IsSite && !o.IsRailSite && o.SideId == sideId).OrderBy(o => o.Id).ToList();

        // The strike order under way that a strike aimed at this row would count for: its own, or its place's (the list's row is White Beach, the order names Kadena AB).
        public AdmiraltyOrder StrikeOrderOn(string sideId, BaseDefinition row)
        {
            if (row == null)
                return null;
            // (Asked for each base of the list as it is made: its place worked out only with such an order running.)
            List<BaseDefinition> place = null;
            foreach (AdmiraltyOrder o in _state.AdmiraltyOrders)
                if (o.Status == OrderStatus.Active && o.Kind == OrderKind.LandStrike && !o.IsSite && o.SideId == sideId && (place ??= StrikePlace(row)).Any(x => x.id == o.BaseId))
                    return o;
            return null;
        }

        // The list as it is shown: the ordered ones first, even from beyond the nearest, then the nearest, at most `most`.
        public static List<T> OrderedFirst<T>(IEnumerable<T> ordered, IEnumerable<T> nearest, int most)
        {
            List<T> first = ordered.ToList();
            return first.Concat(nearest.Where(n => !first.Contains(n))).Take(most).ToList();
        }

        // The guest sees the order's progress and the credit for its next salvo.
        // The host keeps the actual strike windows and enemy runway state.
        internal sealed class AirfieldStatus
        {
            public double Credit;
            public string Standing;
        }

        internal Dictionary<int, AirfieldStatus> SharedAirfields;

        internal static bool ShowsAirfieldStatus(AdmiraltyOrder order) =>
            order.Kind == OrderKind.LandStrike && order.StrikeTarget == LandTargetKind.Airfield &&
            order.StrikeLanded && (order.Status == OrderStatus.Active || order.Optional && order.Status == OrderStatus.Failed);

        internal Dictionary<int, AirfieldStatus> AirfieldReadouts() =>
            Ours.Where(o => ShowsAirfieldStatus(o) && o.BaseId != null && _state.Base(o.BaseId) != null)
                .ToDictionary(o => o.Id, o => new AirfieldStatus
                {
                    Credit = o.Status == OrderStatus.Active ? CountedNow(o) : 0,
                    Standing = StrikeStanding(o)
                });

        // What counted for an airfield's order in the strike window still open: gone with the window, as AddCounted starts again. (Read, never BaseStrikes.Window: that opens a
        // window when none is open, and a look at the preview would count as a strike just made.)
        private double CountedNow(AdmiraltyOrder order) =>
            SharedAirfields != null ? (SharedAirfields.TryGetValue(order.Id, out var status) ? status.Credit : 0) :
            _state.StrikesTaken.TryGetValue(LandSites.PlaceKey(_state, _state.Base(order.BaseId)), out BaseStrikeWindow window) && (_state.Now - window.Since).TotalHours < BaseStrikes.WindowHours
            && order.StrikeCountedSince == window.Since ? order.StrikeCounted : 0;

        // The PREVIEW's verdict on an order for a strike of `weight`, all getting through: whether it would be enough, and the line under it ("Strike Kadena AB: 860 warhead weight,
        // if all get through, puts the runway out about 43 h. It needs 24 h or more."). `aircraft`: a flight's (one: "if it gets through"); `fireFor`: how many missiles would do (0: none would).
        public (string Verdict, string Line, bool Enough) StrikeVerdict(AdmiraltyOrder order, double weight, bool salvo, int aircraft, int fireFor)
        {
            if (order.IsSite)
                return (LandSites.PreviewVerdict(weight, salvo), LandSites.PreviewLine(order, weight), DepotStrikes.Counts(weight));
            string what = salvo ? "salvo" : "load", title = StrikeTitle(order.StrikeTarget, BaseName(order));
            if (order.StrikeTarget == LandTargetKind.Airfield)
            {
                double hours = BaseStrikes.RunwayHours(CountedNow(order) + weight);
                bool finishes = hours >= RunwayHoursWanted;
                // ((Rework G7) A load just short never reads as the hours it needs: 23.6 h says "about 23 h" under "would not finish it".)
                double said = finishes ? hours : Math.Min(hours, RunwayHoursWanted - 1);
                string through = !salvo && aircraft == 1 ? "if it gets through" : "if all get through";
                return ($"This {what} would {(finishes ? "finish it" : "not finish it")}",
                        $"{title}: {weight:0} warhead weight, {through}, puts the runway out about {said:0} h. It needs {RunwayHoursWanted:0} h or more{(finishes ? "" : "; another strike within a day adds to it")}.", finishes);
            }
            bool counts = DepotStrikes.Counts(weight);
            string needs = $"A {StrikeNoun(order.StrikeTarget)} needs one strike of {DepotStrikes.MinWeight:0} or more";
            return ($"This {what} would {(counts ? "finish it" : "not count")}",
                    $"{title}: {weight:0} warhead weight if all get through. {needs}{(counts || fireFor <= 0 ? "" : $": fire {fireFor}")}.", counts);
        }

        // (The operation's briefing on a phase ended without its effect: "failed: time ran out with the runway out 12 of 24 hours"; null for any other.)
        public string StrikePhaseFailed(AdmiraltyOrder phase) =>
            phase.Kind == OrderKind.LandStrike && phase.Optional && phase.Status == OrderStatus.Failed ? $"failed: time ran out with {StrikeStanding(phase)}" : null;

        // The line under an operation's phases once its optional strike phase is lost; null while it isn't.
        public string StrikePhaseLost(AdmiraltyOperation operation)
        {
            AdmiraltyOrder lost = PhasesOf(operation).FirstOrDefault(p => p.Optional && (p.Status == OrderStatus.Failed || p.Status == OrderStatus.Cancelled));
            if (lost == null)
                return null;
            string reward = InCareer ? "" : $" (+{lost.RewardRenown} renown · +{lost.RewardPoints} points)";
            return $"The strike phase {(lost.Status == OrderStatus.Failed ? "failed" : "was withdrawn")}: its reward{reward} is lost. The landing goes on, and a later phase failing still fails the operation.";
        }

        // The hours of a strike order's runway out that count for it, once a strike that counts has landed: read from the state (Update keeps the bar with it,
        // the line reads it), never more than what counted would do, so the bar isn't full on a runway other strikes put out.
        private double StrikeHoursOut(AdmiraltyOrder order) => !order.StrikeLanded ? 0
            : Math.Min(BaseStrikes.RunwayHoursLeft(_state, _state.Base(order.BaseId)), BaseStrikes.RunwayHours(order.StrikeCounted));

        // Where a strike order stands, to follow "with": "the runway out 12 of 24 hours", "no strike of 200 yet; the last landed 128".
        private string StrikeStanding(AdmiraltyOrder order)
        {
            if (SharedAirfields != null && SharedAirfields.TryGetValue(order.Id, out var status)) return status.Standing;
            string last = $"the last landed {order.StrikeWeight:0}";
            if (order.StrikeTarget != LandTargetKind.Airfield)
                return order.StrikeLanded ? $"no strike of {order.Required} yet; {last}" : $"no strike of {order.Required} yet";
            if (!order.StrikeLanded)
                return "no strike yet";
            double hours = StrikeHoursOut(order);
            return BaseStrikes.RunwayHoursLeft(_state, _state.Base(order.BaseId)) >= order.Required ? $"the runway out by other strikes; {last}"
                : hours > 0 ? $"the runway out {Math.Max(1, Math.Floor(hours)):0} of {order.Required} hours"
                : $"the runway whole again; {last}";
        }

        // The progress line: "Runway out 12 of 24 hours", "No strike of 200 yet; the last landed 128".
        private string StrikeProgress(AdmiraltyOrder order)
        {
            string standing = StrikeStanding(order);
            return Capital(standing.StartsWith("the ") ? standing.Substring(4) : standing);
        }

        // --- Words ------------------------------------------------------------------------------------------------------------

        public static string StrikeTitle(LandTargetKind kind, string name) => kind switch
        {
            LandTargetKind.Depot => $"Strike the depot at {name}",
            LandTargetKind.Port => $"Strike the port of {name}",
            _ => $"Strike {name}",
        };

        // The card's place (never "0 nm from Kadena AB", Battles.Where measuring from the nearest base): what the target is.
        public static string StrikeKindWord(LandTargetKind kind) => kind switch
        {
            LandTargetKind.Depot => "Depot",
            LandTargetKind.Port => "Port",
            _ => "Airfield",
        };

        // The first half of the card's Situation line: a strike's target kind, else where the order is.
        public string CardPlace(AdmiraltyOrder order) => order.IsAirSupport ? "Front support" : order.IsSite ? Capital(order.SiteType) : order.Kind == OrderKind.LandStrike ? StrikeKindWord(order.StrikeTarget) : Capital(_battles.Where(order.Area));

        private static string StrikeAim(LandTargetKind kind, string name) => kind switch
        {
            LandTargetKind.Depot => $"Cut the output of the depot at {name}",
            LandTargetKind.Port => $"Destroy stocks at {name}",
            _ => $"Put the runway at {name} out for {RunwayHoursWanted:0} hours or more",
        };

        // "Put the runway at Kadena AB out for 24 hours or more within 5 days."
        public static string StrikeGoal(LandTargetKind kind, string name, string within) => $"{StrikeAim(kind, name)} within {within}.";

        // The planner's, with no time: "Destroy stocks at Tsoying with one strike of 200 or more."
        public static string StrikePlanGoal(LandTargetKind kind, string name) =>
            kind == LandTargetKind.Airfield ? $"{StrikeAim(kind, name)}." : $"{StrikeAim(kind, name)} with one strike of {DepotStrikes.MinWeight:0} or more.";

        // The planner's phase row: "runway out 24 h or more", "one strike of 200 or more".
        public static string StrikeRule(LandTargetKind kind) => kind == LandTargetKind.Airfield ? $"runway out {RunwayHoursWanted:0} h or more" : $"one strike of {DepotStrikes.MinWeight:0} or more";

        private static string StrikeDoneWhen(LandTargetKind kind) => kind == LandTargetKind.Airfield
            ? "The order is done the moment a strike made after you accept it does that"
            : $"The order is done the moment one strike of {DepotStrikes.MinWeight:0} or more, made after you accept it, lands there";

        // The paper's MISSION line. ((Rework G7: a hit on an HQ had seemed to do nothing) A land site's says what a hit does.)
        public string StrikeMission(AdmiraltyOrder order, string name) => order.IsSite || order.IsAirSupport ? $"{order.Briefing} {order.SiteEffect}"
            : $"{StrikeGoal(order.StrikeTarget, name, $"{order.DurationHours / 24:0.#} days")} {StrikeDoneWhen(order.StrikeTarget)}.";

        // What the paper's SITUATION says there is an opening at: a base, or a land site by its name (never Battles.Where's "0 nm from X").
        // ((Rework G10) The reserves' by the place they are marked at: their name is no place to see an opening at.)
        public string StrikeOpeningAt(AdmiraltyOrder order) => order.StrikeTarget == LandTargetKind.Reserves && order.IsSite ? order.SiteBy.Substring("near ".Length) : order.IsSite || order.IsAirSupport ? order.SiteName : _state.Base(order.BaseId)?.name;

        // What is enough, in the side's own weapons: (for 1985 blue; Tomahawks not before 1984, and neither for a Soviet or Chinese side).
        // (`aircraftFirst`: the planner's order of the two, "one A-6E load or four Tomahawks".)
        private string StrikeEnough(LandTargetKind kind, string sideId, bool aircraftFirst = false)
        {
            bool airfield = kind == LandTargetKind.Airfield;
            // ((AIR-1) A runway out 24 h now takes 500 within a day, not 333: six AS-4s (95 each), eight Tomahawks (64),
            // two A-6E loads (336).)
            if (_state.Definition.Side(sideId)?.nations.Any(n => n == "Soviet" || n == "China") == true)
                return airfield ? "six AS-4 or SS-N-3 missiles" : "three AS-4 or SS-N-3 missiles";
            if (_state.Definition.start.Year < 1984)
                return airfield ? "two A-6E loads" : "one A-6E load";
            return airfield ? "two A-6E loads or eight Tomahawks" : aircraftFirst ? "one A-6E load or four Tomahawks" : "four Tomahawks or one A-6E load";
        }

        // The card's and an operation's text: its aim, what finishes it, what is enough.
        private string StrikeBriefing(AdmiraltyOrder order, string name, string sideId, string within)
        {
            string enough = StrikeEnough(order.StrikeTarget, sideId);
            double weight = Math.Round(BaseStrikes.WeightForRunway(RunwayHoursWanted) / 10) * 10;
            return $"{StrikeGoal(order.StrikeTarget, name, within)} {StrikeDoneWhen(order.StrikeTarget)}: "
                   + (order.StrikeTarget == LandTargetKind.Airfield ? $"about {weight:0} warhead weight within a day, {enough}." : $"{enough}.");
        }

        // The planner's STAFF ESTIMATE: "15 aircraft and 8 land-attack missiles can reach it. Two A-6E loads or eight Tomahawks are enough."
        public string StrikeEstimate(string sideId, LandTargetKind kind, StrikeReach reach)
        {
            if (reach == null || !reach.Any)
                return "Nothing of yours can reach it now.";
            string can = reach.Aircraft == 0 ? $"{reach.Missiles} land-attack missiles can reach it; no aircraft of yours can."
                : reach.Missiles == 0 ? $"{reach.Aircraft} aircraft can reach it; no missile of yours can."
                : $"{reach.Aircraft} aircraft and {reach.Missiles} land-attack missiles can reach it.";
            string enough = StrikeEnough(kind, sideId, aircraftFirst: true);
            return $"{can} {Capital(enough)} {(enough.Contains(" or ") || enough.EndsWith("missiles") ? "are" : "is")} enough.";
        }

        // The paper's EXECUTION line: "Within reach: CVBG Midway, 5 A-6E and 10 A-7E; SUBRON 7, 8 Tomahawks."
        public string StrikeWithinReach(AdmiraltyOrder order)
        {
            StrikeReach reach = StrikeReachOf(order);
            return reach.Any ? $"Within reach: {reach.Within}." : "Within reach: nothing of yours can reach it now.";
        }

        // The hint under the briefing's rows: in Career that only his command counts (and one outside it that would have reached);
        // else what can't reach. Null: nothing to add.
        public string StrikeReachNote(AdmiraltyOrder order)
        {
            // ((Rework G10) Aircraft alone, and only his own command counted in Career, which the HOW's hint says.)
            if (order.IsAirSupport)
                return CareerOrder(order.SideId) ? null : Support?.TooFar(order.SiteFrontId, order.SideId);
            GeoPoint target = order.IsSite ? order.Area : _state.Position(_state.Base(order.BaseId));
            StrikeReach reach = StrikeReachOf(order);
            if (CareerOrder(order.SideId))
            {
                TaskForce outside = Strikes == null ? null : _state.TaskForces.FirstOrDefault(t => t.SideId == order.SideId && t.Convoy == null && !Counts(order.SideId, t) && Strikes.LoadInReach(t, target).Count > 0);
                string weapon = outside == null ? null : Strikes.MissileWord(Strikes.LoadInReach(outside, target).Keys.OrderBy(k => k, StringComparer.Ordinal).First(), 2);
                // ((Rework G7) Who it answers to: its fleet, by name; a group of no fleet is only said to be outside.)
                string fleet = outside == null ? null : _state.Command?.FleetOf(_state.Command.NodeOf(outside.Id))?.Commander;
                return "Only your own command is counted." + (outside == null ? "" : $" {outside.Name} {(fleet != null ? $"answers to {fleet}" : "is outside it")}, so its {weapon} would not count.");
            }
            if (reach.Missiles > 0)
                return reach.Aircraft > 0 ? null : "No strike aircraft of yours can reach it.";
            double range = Strikes == null ? 0 : _state.TaskForces.Where(t => Counts(order.SideId, t) && t.Convoy == null).Select(t => Strikes.LandAttackReachNm(t)).DefaultIfEmpty(0).Max();
            return range > 0 ? $"No land-attack missile of yours is within {range:0} nm." : "You have no land-attack missiles.";
        }

        public const string StrikeHow = "In AIR OPS arm a strike loadout and launch, then pick Strike a base in MISSION; or fire land-attack missiles from a ship or submarine.";

        // The hint under StrikeHow.
        public static string StrikeHowNote(bool career) =>
            (career ? "Only strikes by your own command count." : "With bases on Automatic you fly it yourself; a base commander's own strike on this target counts if it happens.")
            + " On the way only enemy aircraft can stop your strike: ships no longer do.";

        private static string StrikeNoun(LandTargetKind kind) => kind switch
        {
            LandTargetKind.Depot => "depot",
            LandTargetKind.Port => "port",
            _ => "field",
        };

        // ((Rework G7) A land site beside a base: that base's, whose SAMs defend it; at a key city, none.)
        private BaseSighting StrikeSighting(AdmiraltyOrder order) =>
            _state.Base(order.IsSite ? order.SiteBaseId : order.BaseId) is BaseDefinition b && _state.IntelOf(order.SideId).Bases.TryGetValue((_state.Definition.ColocatedPort(b) ?? b).id, out BaseSighting seen) ? seen : null;

        // The DEFENCES fact, as the MISSION panel's PREVIEW says it: only what the side has seen.
        public string StrikeDefences(AdmiraltyOrder order)
        {
            BaseSighting seen = StrikeSighting(order);
            return seen == null ? "never seen" : seen.LandSeen ? $"{seen.DescribeLand()} (as last seen)" : seen.SitesAt != null ? $"{seen.DescribeSites()} (radar sites as heard)" : "never seen";
        }

        // (Never state a base's true contents under the fog) The paper's word on what is there; null without the fog.
        public string StrikeSeen(AdmiraltyOrder order)
        {
            if (!_state.Definition.fogOfWar)
                return null;
            // ((Rework G10) A rail junction has nothing standing round it to be seen; the reserves' mark is no position. A front is no place to see anything at.)
            if (order.IsRailSite || order.IsAirSupport)
                return null;
            if (order.StrikeTarget == LandTargetKind.Reserves && order.IsSite)
                return "Where they stand has not been seen.";
            BaseSighting seen = StrikeSighting(order);
            return seen?.LandSeen == true ? $"What has been seen there: {seen.DescribeLand()}."
                : order.IsSite ? $"What stands round {order.SiteName} has not been seen." : $"What is on the {StrikeNoun(order.StrikeTarget)} has not been seen.";
        }
    }
}
