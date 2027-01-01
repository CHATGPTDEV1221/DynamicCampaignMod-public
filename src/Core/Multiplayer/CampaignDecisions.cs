using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Multiplayer
{
    internal static class CampaignDecisions
    {
        internal const int MaxPayload = 32768;
        internal const int MaxDrawings = 256;
        public const string HostLaunchOnly = "Only the host can start a tactical battle.";
        internal const string Changed = "That choice is no longer available. Check the current campaign.";
        internal static string Apply(CampaignSim sim, MapRequest request, string phase, CampaignLink link, out bool refresh, out bool conflict)
        {
            refresh = conflict = false;
            string payload = request.Type;
            var s = sim.State;
            if (sim.GuestView || s.Mode != CampaignMode.TheatreCommander || !s.Command.HumanOnly ||
                Lessons.Running(s) || (phase != "Map" && phase != "Hold") || string.IsNullOrEmpty(payload) || payload.Length > MaxPayload)
                return Changed;
            Decision d;
            try { d = GuestProjection.Unpack<Decision>(payload); }
            catch (Exception) { return Changed; }
            if (d?.Kind == null || d.Kind.Length > 60 || d.Items?.Length > 500 || !d.ValidPoint ||
                d.Key?.Length > 512 || d.Type?.Length > 256 || d.Place?.Length > 256 ||
                d.Fit?.Pools.Values.Any(pool => pool == null || pool.Values.Any(n => n < 0 || n > 100000)) == true ||
                d.Callsign?.Length > 64 || d.Count < -1000 || d.Count > 1000 || d.Text?.Length > 512 || d.Wing?.Any(p => p.Value < 0 || p.Value > 500) == true)
                return Changed;
            if (d.Kind == "play") return HostLaunchOnly;
            if ((d.Kind is "mission" or "ground-mission") && (d.Key is "merge" or "cover") &&
                !link.CurrentTarget(d.Target, request.ReceiverRevision))
            {
                conflict = true;
                return MissionIntent.Changed;
            }
            if (d.Kind == "ground-mission" && !link.CurrentFlight(d.Id, request.FlightRevision))
            {
                conflict = true;
                return "The flight or launch order changed. Review the queue.";
            }
            var expected = DecisionGuard.Expected(sim, d);
            bool portTransaction = d.Kind is "refit" or "cancel-refit" or "decommission";
            bool redraw = d.Kind == "mission" && d.Key == "redraw";
            bool mustReview = d.Kind is "fly-home" or "stop-relief" || d.Kind == "mission" && d.Key == "stoprelief";
            if (redraw && !link.MatchesUnit(request, d.Id) ||
                (portTransaction || redraw || mustReview || expected != null) && (expected == null || d.Expected != expected))
            {
                conflict = true;
                refresh = portTransaction || redraw || mustReview || d.Kind is "alert-line" or "alert" or "rebase" or "support" or "plan";
                return DecisionGuard.Conflict;
            }
            var side = s.PlayerSideId;
            if (s.PendingEngagement != null)
            {
                if (phase != "Hold" || d.Id != s.PendingEngagement.Id || sim.DecidePrompt == null ||
                    d.Kind == "drawings") return Changed;
                return sim.DecidePrompt(d);
            }
            if (s.PendingMerge != null)
                return phase == "Hold" && d.Kind == "merge" && link.CurrentMerge(d.Expected) ? Merge(sim, d) : Changed;
            if (s.Decided && (!s.VictoryShown || d.Kind == "terms-answer")) return Changed;
            if (d.Kind == "terms-answer")
            {
                if (s.WarWill.Offer?.Id != d.Id) return Changed;
                if (d.On) return WarEnding.Accept(s);
                WarEnding.FightOn(s);
                return null;
            }
            if (phase != "Map" || sim.ClockStopped) return Changed;
            var field = d.Place == null ? null : s.Base(d.Place);
            if (d.Place != null && (field == null || !s.IsPlayerSide(s.OwnerOf(field.id)))) return Changed;
            switch (d.Kind)
            {
                case "drawings" when sim.DecidePrompt != null && ValidDrawings(d.Drawings):
                    return sim.DecidePrompt(d);
                case "mission": return link.MatchesUnit(request, d.Id) ? SharedMissions.Apply(sim, d) : Changed;
                case "ground-mission": return SharedMissions.Apply(sim, d);
                case "order":
                    var order = s.AdmiraltyOrders.FirstOrDefault(o => o.Id == d.Id && o.SideId == side && o.OperationId == 0);
                    if (order?.Status == OrderStatus.Offered) return Decision.Answer(sim, order, null, d.On);
                    refresh = true;
                    return "This order has already closed. Refreshing the Admiralty board.";
                case "plan" when d.Id != 0:
                case "operation":
                    var op = s.Operations.FirstOrDefault(o => o.Id == d.Id && o.SideId == side);
                    if (op?.Status == OrderStatus.Offered)
                        return d.Kind == "plan" ? Plan(sim, d, op, link.Planning) : Decision.Answer(sim, null, op, d.On);
                    refresh = true;
                    return "This operation has already closed. Refreshing the Admiralty board.";
                case "plan":
                    var planError = Plan(sim, d, null, link.Planning);
                    if (d.Count == (int)OperationTemplate.SealInsertion && planError is (DecisionGuard.Conflict or Changed))
                        conflict = refresh = true;
                    return planError;
                case "terms": return s.WarWill.Offer == null ? WarEnding.AskTerms(s) : Changed;
                case "tonnage": return sim.Flow.BuyTonnage(side);
                case "transport" when field != null: return sim.Airlift.BuyAt(side, field);
                case "airlift" when field != null: return sim.Airlift.Request(side, field, out _);
                case "supply-source" when field != null:
                    var depot = d.Text == null ? null : s.Base(d.Text);
                    if (d.Text != null && (depot == null || !sim.Supply.DepotsOf(side).Contains(depot))) return Changed;
                    return sim.Supply.SetSource(field, depot);
                case "supply-priority" when field != null && Enum.IsDefined(typeof(SupplyPriority), d.Count):
                    BaseOrders.PlayerSetsPriority(s, sim.Flow, field.id, (SupplyPriority)d.Count);
                    return null;
                case "supply-limit" when field != null && Math.Abs(d.Count) == 1:
                    var now = sim.Flow.LimitsOf(field.id);
                    return BaseOrders.PlayerSetsLimits(s, sim.Flow, field.id,
                        d.On ? LogisticsReadout.Step(now.Weapons, d.Count) : now.Weapons,
                        d.On ? now.Fuel : LogisticsReadout.Step(now.Fuel, d.Count));
                case "escort-level" when d.Key != null && Enum.IsDefined(typeof(EscortLevel), d.Count):
                    var lane = sim.Lanes.Network.Lane(d.Key);
                    if (lane?.SideId != side) return Changed;
                    var refused = sim.Attrition.SetEscortLevel(d.Key, (EscortLevel)d.Count);
                    if (refused == null) s.Command.PlayerSetsEscort(d.Key);
                    return refused;
                case "defence" when field != null:
                    var offer = sim.Invasions.OffersAt(field).FirstOrDefault(o => o.unit == d.Type && o.tier == d.Text);
                    return offer == null ? Changed : sim.Invasions.BuyDefence(field, offer);
                case "yard" when d.Index >= 0:
                    var catalogue = sim.Shipyards.CatalogueOf(side);
                    var entry = catalogue.ElementAtOrDefault(d.Index);
                    if (entry == null || entry.unit != d.Type)
                    {
                        var matching = catalogue.Where(item => item.unit == d.Type).Take(2).ToArray();
                        if (matching.Length != 1) return Changed;
                        entry = matching[0];
                    }
                    if (entry == null || entry.unit != d.Type || d.Count < 0 || d.Count > 100 || d.Id < 0 ||
                        d.Id > 0 && s.Squadron(d.Id)?.SideId != side) return Changed;
                    var yards = sim.Shipyards;
                    if (field == null || yards.JoinsAt(entry, d.Place)?.id != d.Place ||
                        d.Key != null && !yards.ChoiceFleets(entry).Any(f => f.Fleet.id == d.Key && f.At.id == d.Place) ||
                        d.Id > 0 && !yards.SquadronsFor(entry, d.Place).Any(sq => sq.Id == d.Id) ||
                        d.Text != null && !yards.LoadoutsOf(entry).Any(l => l.Name == d.Text) ||
                        d.Price != yards.OrderCostOf(entry, d.Text, d.Count, d.Fit) + yards.WingCostOf(entry, d.Wing))
                        return Changed;
                    return sim.Shipyards.Order(entry, d.Text, d.Count, d.Place, d.Id, d.Key, d.Fit, d.Wing);
                case "cancel-build":
                    var build = s.BuildOrders.FirstOrDefault(o => o.Id == d.Id && o.SideId == side);
                    return build == null ? Changed : sim.Shipyards.Cancel(build);
                case "refit" when field != null:
                case "cancel-refit" when field != null:
                    var group = s.TaskForces.FirstOrDefault(g => g.Id == d.Id && g.SideId == side && g.PortId == field.id);
                    var ship = group?.Ships.FirstOrDefault(h => h.Id == d.Target);
                    if (ship == null) return Changed;
                    return d.Kind == "refit" ? sim.Refits.Order(field, group, ship, d.Text, d.Fit) : sim.Refits.Cancel(field, group, ship);
                case "form" when field != null:
                case "transfer" when field != null:
                case "decommission" when field != null:
                    return Port(sim, field, d);
                case "split":
                    var split = s.TaskForces.FirstOrDefault(t => t.Id == d.Id && MapOrders.Eligible(sim, t));
                    if (split == null || d.Items == null || d.Items.Length == 0 || d.Items.Length >= split.Ships.Count ||
                        d.Items.Distinct().Count() != d.Items.Length) return Changed;
                    var indices = d.Items.Select(id => split.Ships.FindIndex(h => h.Id == id)).ToList();
                    if (indices.Contains(-1)) return Changed;
                    var (_, error) = sim.Orders.SplitAtSea(split, indices, d.Text);
                    return error;
                default: return More(sim, d, field);
            }
        }

        internal static bool ValidDrawings(List<MapDrawing> drawings)
        {
            if (drawings == null || drawings.Count > MaxDrawings) return false;
            bool Point(int i) => i >= 0 && i < drawings.Count && drawings[i]?.Kind is "Marker" or "PolygonMarker" or "RelativeMarker";
            foreach (var item in drawings)
            {
                if (item == null || !(Math.Abs(item.Lat) <= 90 && Math.Abs(item.Lon) <= 540 &&
                    Math.Abs(item.OffLat) <= 180 && Math.Abs(item.OffLon) <= 540 &&
                    item.FontSize >= 0 && item.FontSize <= 512 && item.GeoFontSizeMeters >= 0 &&
                    item.GeoFontSizeMeters <= 10000000) || item.Text?.Length > 1024) return false;
                switch (item.Kind)
                {
                    case "Marker": case "PolygonMarker": break;
                    case "RelativeMarker":
                        if (!Point(item.RelTo)) return false;
                        break;
                    case "Text":
                        if (item.RelTo != -1 && !Point(item.RelTo)) return false;
                        break;
                    case "Ring": case "Ruler":
                        if (!Point(item.A) || !Point(item.B)) return false;
                        break;
                    case "Polygon":
                        if (item.Points.Count < 3 || !item.Points.All(Point)) return false;
                        break;
                    default: return false;
                }
            }
            // Each relative point has exactly one parent. Resolve every chain
            // once, independent of drawing order. Only this walk can be active.
            var state = new byte[drawings.Count];
            for (int i = 0; i < drawings.Count; i++)
            {
                int j = i;
                while (drawings[j].Kind == "RelativeMarker" && state[j] != 2)
                {
                    if (state[j] == 1) return false;
                    state[j] = 1;
                    j = drawings[j].RelTo;
                }
                for (j = i; state[j] == 1; j = drawings[j].RelTo) state[j] = 2;
            }
            return true;
        }

        private static string Port(CampaignSim sim, BaseDefinition port, Decision d)
        {
            if (d.Items == null || d.Items.Length == 0 || d.Items.Distinct().Count() != d.Items.Length) return Changed;
            var ships = sim.State.TaskForces.Where(t => t.PortId == port.id && MapOrders.Docked(sim, t))
                .SelectMany(t => t.Ships.Select(h => (Group: t, Ship: h))).ToDictionary(p => p.Ship.Id);
            if (d.Items.Any(id => !ships.ContainsKey(id))) return Changed;
            var pairs = d.Items.Select(id => ships[id]).ToList();
            if (d.Kind == "decommission") return sim.Shipyards.Decommission(pairs);
            var places = pairs.Select(p => (p.Group, p.Group.Ships.IndexOf(p.Ship))).ToList();
            if (d.Kind == "form") return sim.Orders.FormTaskForce(places, null) != null ? null : Changed;
            var to = sim.State.TaskForces.FirstOrDefault(t => t.Id == d.Target && t.PortId == port.id && MapOrders.Docked(sim, t));
            return to == null ? Changed : sim.Orders.MoveShips(places, to);
        }

        private static string Merge(CampaignSim sim, Decision d)
        {
            var s = sim.State;
            var merge = s.PendingMerge;
            if (merge.FromId != d.Id || merge.IntoId != d.Target) return Changed;
            var left = s.Mover(d.Id) as TaskForce;
            var right = s.Mover(d.Target) as TaskForce;
            if (left?.SideId != s.PlayerSideId || right?.SideId != s.PlayerSideId) return Changed;
            if (d.On)
            {
                var ships = left.Ships.Concat(right.Ships).ToDictionary(h => h.Id);
                if (d.Items == null || d.Items.Length != ships.Count || d.Items.Distinct().Count() != ships.Count ||
                    d.Items.Any(id => !ships.ContainsKey(id)) || d.Index < 0 || d.Index > ships.Count) return Changed;
                var error = sim.Orders.Sort(left, right, d.Items.Take(d.Index).Select(id => ships[id]).ToList(),
                    d.Items.Skip(d.Index).Select(id => ships[id]).ToList());
                if (error != null) return error;
            }
            sim.Orders.EndMerge();
            return null;
        }

        private static string More(CampaignSim sim, Decision d, BaseDefinition field)
        {
            var s = sim.State;
            var node = s.Command.Node(d.Id);
            var op = s.Operations.FirstOrDefault(o => o.SideId == s.PlayerSideId && o.Id == d.Id);
            switch (d.Kind)
            {
                case "emcon-default" when Enum.IsDefined(typeof(EmconMode), d.Count):
                    s.EmconDefault = (EmconMode)d.Count;
                    return null;
                case "more-time" when op?.Status == OrderStatus.Active:
                    var extra = sim.Admiralty.MoreTime(op);
                    return extra.Done ? null : extra.Text;
                case "call-off" when op?.Status == OrderStatus.Active:
                    var result = sim.Admiralty.CallOff(op);
                    return result.Done ? null : result.Text;
                case "appoint" when node != null: return Commanders.Pick(s, node, d.Target);
                case "relieve" when node != null && node.PersonId == d.Target: return Commanders.Relieve(s, node);
                case "trait":
                    var person = s.Command.Staff.Person(d.Id);
                    return person == null || string.IsNullOrEmpty(d.Text) ? Changed : Commanders.AssignTrait(s, person, d.Text);
                case "fleet-base" when node?.Level == CommandLevel.Fleet:
                    return sim.SetFleetBase(node.FleetId, d.Place);
                case "sector" when s.TaskForces.Any(t => t.Id == d.Id && s.IsPlayerSide(t.SideId)) && s.Command.SectorsBuilt:
                    return Career.AssignRefused(s, d.Id, d.Text) ?? s.Command.AssignToSector(s, d.Id, d.Text);
                case "let-steer" when node != null && CommandRules.SteeringKeys.Contains(d.Text):
                    s.Command.LetCommanderSteer(node, d.Text);
                    return null;
                case "rename" when DecisionGuard.RenameGroup(s, d.Id) is TaskForce named
                    && !string.IsNullOrWhiteSpace(d.Text) && !d.Text.Any(char.IsControl):
                    return sim.Orders.Rename(named, d.Text);
                case "stance" when node != null && Enum.IsDefined(typeof(Stance), d.Count):
                    s.Command.PlayerSets(node, CommandRules.StanceKey, st => st.Stance = (Stance)d.Count);
                    return null;
                case "call-me" when node != null && Enum.IsDefined(typeof(CallMe), d.Count):
                    s.Command.PlayerSets(node, CommandRules.CallMeKey, st => st.CallMe = (CallMe)d.Count);
                    return null;
                case "escort-cap" when node?.Level == CommandLevel.Sector && Math.Abs(d.Count) == 1:
                    node.EscortCap = Math.Min(CommandRules.MostEscortCap, Math.Max(0, node.EscortCap + d.Count * CommandRules.EscortCapStep));
                    return null;
                case "priority" when node != null && Math.Abs(d.Count) == 1:
                    var list = node.Steering.Priorities?.Count > 0 ? node.Steering.Priorities.ToList() :
                        node.BaseId != null ? AI.Commander.BasePriorities() : AI.Commander.DefaultPriorities(AI.Commander.GroupKind.Other, false);
                    int to = d.Index + d.Count;
                    if (d.Index < 0 || d.Index >= list.Count || to < 0 || to >= list.Count) return Changed;
                    (list[d.Index], list[to]) = (list[to], list[d.Index]);
                    s.Command.PlayerSets(node, CommandRules.PrioritiesKey, st => st.Priorities = list);
                    return null;
                case "reserve" when field != null && Math.Abs(d.Count) == 1:
                    return BaseOrders.SetReserve(s, field.id, BaseOrders.ReserveOf(s, field.id) + d.Count * BaseOrders.ReserveStep) ? null : Changed;
                case "alert" when field != null && d.Count > 0 && d.Count <= 100 &&
                    s.Squadrons.Any(q => q.SideId == s.PlayerSideId && q.BaseId == field.id && q.Airframes.Any(a => a.UnitIni == d.Type)):
                    sim.Alerts.Add(field.id, d.Type, d.Text, d.Count, out var denied);
                    return denied;
                case "alert-line":
                    var line = s.AlertLines.FirstOrDefault(l => l.Id == d.Id && s.IsPlayerSide(s.OwnerOf(l.BaseId)));
                    if (line == null) return Changed;
                    switch (d.Text)
                    {
                        case "less": sim.Alerts.SetCount(line, line.Count - 1); break;
                        case "more": sim.Alerts.SetCount(line, line.Count + 1); break;
                        case "send-less": AirCommand.StepRaid(line, -1); break;
                        case "send-more": AirCommand.StepRaid(line, 1); break;
                        case "on": line.AutoIntercept = true; break;
                        case "off": line.AutoIntercept = false; break;
                        case "remove": sim.Alerts.Remove(line); break;
                        default: return Changed;
                    }
                    return null;
                case "fly-home" when s.Squadron(d.Id) is Squadron sq && s.IsPlayerSide(sq.SideId):
                    return sim.Rebases.FlyHome(sq);
                case "stop-relief":
                    var station = s.ReliefStations.FirstOrDefault(r => r.Id == d.Id);
                    if (station == null || !FriendlyAir(sim, station.SquadronId, station.CarrierHullId)) return Changed;
                    sim.Reliefs.Stop(station);
                    return null;
                case "recall-support":
                    var support = sim.Supports.ById(d.Id);
                    if (support == null || !FriendlyAir(sim, support.SquadronId, support.CarrierHullId)) return Changed;
                    sim.Supports.Recall(support);
                    return null;
                case "support":
                case "rebase":
                    return Flight(sim, d);
                default: return Changed;
            }
        }

        private static bool FriendlyAir(CampaignSim sim, int squadron, int deck) =>
            deck != 0 ? sim.State.TaskForces.Any(g => sim.State.IsPlayerSide(g.SideId) && g.Ships.Any(h => h.Id == deck)) :
            sim.State.Squadron(squadron)?.SideId == sim.State.PlayerSideId;

        internal static string Flight(CampaignSim sim, Decision d)
        {
            if ((d.Id > 0) == (d.Target > 0) || d.Id < 0 || d.Target < 0 ||
                !FriendlyAir(sim, d.Id, d.Target) || d.Count < 1 || d.Count > 100 ||
                string.IsNullOrEmpty(d.Type) || string.IsNullOrEmpty(d.Key) || d.Key.Length > 80 ||
                d.Kind is not ("rebase" or "support") ||
                sim.Catalog.Aircraft(d.Type)?.LoadoutsIn(sim.State.Now.Year)?.Any(l => l.Name == d.Text) != true)
                return Changed;
            var group = sim.State.TaskForces.FirstOrDefault(g => MapOrders.Eligible(sim, g) && g.Ships.Any(h => h.Id == d.Target));
            var deck = group?.Ships.FirstOrDefault(h => h.Id == d.Target);
            var squadron = d.Id > 0 ? sim.State.Squadron(d.Id) : null;
            if (d.Target != 0 && (deck == null || !sim.Deck.Wing(deck).Any(w => w.Flies && w.Type == d.Type)) ||
                d.Target == 0 && (squadron == null || squadron.AirliftOf != null ||
                !sim.State.IsPlayerSide(sim.State.OwnerOf(squadron.BaseId)) ||
                !squadron.Airframes.Any(a => a.UnitIni == d.Type))) return Changed;
            string name = d.Callsign;
            if (AirCommand.CheckDispatch(sim, squadron, deck, d.Type, d.Count, name) is string refused)
                return refused;
            if (d.Kind == "support")
                return deck != null ? sim.Supports.Assign(deck, group, d.Type, d.Text, d.Count, name, d.Key)
                    : sim.Supports.Assign(squadron, d.Type, d.Text, d.Count, name, d.Key);
            string error;
            if (deck != null) sim.Rebases.Send(deck, d.Type, d.Count, name, d.Key, out error);
            else sim.Rebases.Send(squadron, d.Type, d.Count, name, d.Key, out error);
            return error;
        }

        private static string Plan(CampaignSim sim, Decision d, AdmiraltyOperation offer, SharedPlanning planning)
        {
            if (planning == null) return Changed;
            string error = ReviewPlan(sim, d, offer, planning, out var draft, out bool unchanged);
            if (error != null) return error;
            var admiralty = sim.Admiralty;
            if (unchanged) return Decision.Answer(sim, null, offer, true);
            var placed = offer == null ? admiralty.Issue(draft) : admiralty.ChangeOffer(offer, draft);
            if (!placed.Done) return placed.Text ?? Changed;
            return offer != null && placed.Operation != null ? Decision.Answer(sim, null, placed.Operation, true) : null;
        }

        // Rebuild on the host at issue time. Only user-editable durations
        // survive. In particular, a sailing convoy's remaining ETA is live.
        internal static string ReviewPlan(CampaignSim sim, Decision d, AdmiraltyOperation offer, SharedPlanning planning,
            out PlanDraft reviewed, out bool unchanged)
        {
            reviewed = null;
            unchanged = false;
            if (!Admiralty.PlanTypes.Contains((OperationTemplate)d.Count) || d.Hours == null || d.Areas == null ||
                d.Hours.Length != d.Areas.Length || d.Hours.Length > 32) return Changed;
            var admiralty = sim.Admiralty;
            var type = (OperationTemplate)d.Count;
            if (d.Id != 0 && (offer == null || offer.Template != type || admiralty.ChangeRefused(offer) != null)) return Changed;
            PlanDraft draft;
            bool staffPick = offer != null && d.Index == 1;
            if (staffPick)
            {
                if (type == OperationTemplate.FleetAction && planning != null && !planning.Matches("staff/" + offer.Id, d.Key)) return Changed;
                draft = admiralty.ChangeDraft(offer);
            }
            else
            {
                // Incoming fleet plans always carry the session's opaque
                // handle. A local host review uses its own candidate key.
                var target = admiralty.PlanTargets(type).FirstOrDefault(t => type == OperationTemplate.FleetAction && planning != null
                    ? planning.Matches(t.Key, d.Key) : t.Key == d.Key);
                if (target == null || type == OperationTemplate.SealInsertion && planning != null && !planning.ShownCoast(target))
                    return Changed;
                draft = admiralty.Draft(type, target, d.On);
            }
            if (draft == null || draft.Phases.Count != d.Hours.Length) return Changed;
            if (type == OperationTemplate.SealInsertion &&
                (offer != null || draft.Phases.Count != 1 || d.Expected != SharedPlanning.InsertionTerms(draft)))
                return DecisionGuard.Conflict;
            if (d.EditedAreas != null && (d.EditedAreas.Length > draft.Phases.Count ||
                d.EditedAreas.Distinct().Count() != d.EditedAreas.Length ||
                d.EditedAreas.Any(i => !draft.Placeable(i)))) return Changed;
            bool sailing = type == OperationTemplate.ConvoyRun && draft.Target?.MoverId > 0;
            if (sailing && !sim.State.TaskForces.Any(t => t.Id == draft.Target.MoverId && t.AtSea &&
                t.SideId == sim.State.PlayerSideId && t.Convoy?.Phase == ConvoyPhase.Outbound &&
                t.Convoy.ToBaseId == draft.Target.BaseId)) return Changed;
            if (type == OperationTemplate.ConvoyRun &&
                (d.Expected == null || d.Expected != DecisionGuard.RunLeg(sim.State, draft.Target))) return DecisionGuard.Conflict;
            unchanged = staffPick && !DecisionGuard.ChangedSource(sim.State, offer);
            for (int i = 0; i < draft.Phases.Count; i++)
            {
                if (!(d.Hours[i] >= 0 && d.Hours[i] <= 100000)) return Changed;
                // The escort deadline is calculated from the convoy's ETA.
                // Keep rejecting edits to any other non-editable duration.
                if (!(sailing && draft.Phases[i].Kind == OrderKind.CoverConvoy) &&
                    Math.Abs(d.Hours[i] - draft.Phases[i].DurationHours) >= 0.01)
                {
                    if (!draft.Timeable(i)) return Changed;
                    admiralty.SetHours(draft, i, d.Hours[i]);
                    unchanged = false;
                }
                var at = d.Areas[i];
                if (!(at.Lat >= -90 && at.Lat <= 90 && at.Lon >= -540 && at.Lon <= 540)) return Changed;
                // Placeable areas are confirmed by the preview, even when its
                // default was calculated from a friendly group that has moved.
                // Fleet Action and other derived positions follow the live target.
                if (draft.Placeable(i) && !at.Equals(draft.Phases[i].Area))
                {
                    if (!admiralty.SetArea(draft, i, at) || Geo.GeoPoint.DistanceNm(at, draft.Phases[i].Area) > 0.01)
                        return "The position is no longer valid. Place the area again and confirm the new position.";
                    unchanged = false;
                }
            }
            reviewed = draft;
            return null;
        }
    }
}
