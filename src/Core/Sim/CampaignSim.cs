using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // One campaign's simulation: state, rules and orders, advanced to the campaign clock. Each step: income,
    // supply in port, depots and convoys, ground air operations, the enemy AI's orders, our standing orders (Missions),
    // movement (burning fuel) and flights (0.23: and stand-off missiles in flight), the fog of war (when on), then contact.
    internal sealed class CampaignSim
    {
        // Close enough to the port to be in it.
        private const double InPortNm = 3;
        // Sensor sweeps, in campaign time (only while the fog of war is on). ((Rework A) 2 min, 5 before: ships sail 6x on the map,
        // Movement.ShipMapFactor, 6 nm between two sweeps at 30 kn where they sailed 2.5.) (4 min at 3x: the same
        // 6 nm between two sweeps.)
        public const double DetectEveryMinutes = 4;

        public readonly CampaignState State;
        public Multiplayer.MapClient RemoteSeat { get; set; }
        public Action<Multiplayer.MapRequest> SubmitOrder { get; set; }
        internal readonly Multiplayer.SharedRecovery Recovery = new();
        public bool GuestView { get; set; }
        private Multiplayer.SharedBriefings _briefings;
        internal Multiplayer.SharedBriefings Briefings => RemoteSeat?.Briefings ?? (_briefings ??= new Multiplayer.SharedBriefings());
        internal Func<Multiplayer.MapPrompts> ReadPrompts;
        internal Func<Multiplayer.Decision, string> DecidePrompt;
        internal Multiplayer.MapPrompts Prompts = new Multiplayer.MapPrompts();
        internal readonly Dictionary<BattleReport, string> ReportPages = new Dictionary<BattleReport, string>();
        internal void QueueRename(TaskForce group, string text, Action<string> done, string displayed = null)
        {
            if (RemoteSeat == null) { done?.Invoke("No shared campaign connection."); return; }
            RemoteSeat.Renames.Queue(group, text, done, displayed);
        }

        internal bool EditingName(int id) => RemoteSeat?.Renames.Editing(id) == true;

        internal void FlushRenames(long? nowMilliseconds = null) =>
            RemoteSeat?.Renames.Flush(this, nowMilliseconds ?? Multiplayer.MapClient.Milliseconds());

        internal string Decide(Multiplayer.Decision choice, Action<string> completed = null, Action stale = null)
        {
            if (!GuestView || SubmitOrder == null) return "No shared campaign connection.";
            var request = RemoteSeat?.Request("decision", unitId: choice.Kind == "mission" ? choice.Id : 0);
            if (request == null) return "Wait for a current campaign update.";
            if (choice.Kind == "merge")
            {
                if (Prompts?.MergeKey == null || !Prompts.ShowsMerge(State.PendingMerge) ||
                    choice.Id != Prompts.MergeFrom || choice.Target != Prompts.MergeInto)
                    return Multiplayer.CampaignDecisions.Changed;
                choice.Expected ??= Prompts.MergeKey;
            }
            if (choice.Kind == "ground-mission")
            {
                if (RemoteSeat.Frame.Air?.Versions == null || !RemoteSeat.Frame.Air.Versions.TryGetValue(choice.Id, out var flight)) return "Flight unavailable.";
                request.FlightRevision = flight.Revision;
            }
            if ((choice.Kind is "mission" or "ground-mission") && (choice.Key is "merge" or "cover"))
                request.ReceiverRevision = RemoteSeat.Frame.Find(choice.Target)?.Revision;
            choice.Expected ??= Multiplayer.DecisionGuard.Expected(this, choice);
            request.Label = choice.Kind + (choice.Id > 0 ? $" #{choice.Id}" : "");
            request.Type = Multiplayer.GuestProjection.Pack(choice);
            if (request.Type.Length > Multiplayer.CampaignDecisions.MaxPayload)
                return $"Order too large ({request.Type.Length}/{Multiplayer.CampaignDecisions.MaxPayload}). Reduce the selection.";
            request.Completed = completed;
            request.Stale = stale;
            request.ChangesDeployment = choice.Kind?.StartsWith("deploy-", StringComparison.Ordinal) == true ||
                choice.Kind is "odds" or "odds-fight" or "odds-back" or "resolve" or "avoid" or "leave";
            if (choice.Kind?.StartsWith("deploy-", StringComparison.Ordinal) == true)
                request.Exclusive = Multiplayer.Decision.DeploymentKey(choice.Id, choice.Target, choice.Kind == "deploy-air" ? choice.Index : -1);
            else if (request.ChangesDeployment)
                request.Exclusive = "contact/" + choice.Id;
            else if (choice.Id > 0 && choice.Kind is "plan" or "more-time" or "call-off")
                request.Exclusive = Multiplayer.Decision.OfferKey("operation", choice.Id);
            else if (choice.Kind == "merge")
                request.Exclusive = "merge/" + choice.Expected;
            else if (choice.Kind == "plan")
                request.Exclusive = "plan/" + choice.Count + "/" + choice.Key;
            else if (choice.Kind is "order" or "operation" or "terms-answer")
                request.Exclusive = Multiplayer.Decision.OfferKey(choice.Kind, choice.Id);
            else if (choice.Kind is "refit" or "cancel-refit")
                request.Exclusive = Multiplayer.DecisionGuard.RefitKey(choice.Target);
            else if (choice.Kind is "support" or "rebase")
                request.Exclusive = Multiplayer.AirCommand.SourceKey(choice.Id, choice.Target, choice.Type);
            else if (choice.Kind is "recall-support" or "stop-relief")
                request.Exclusive = choice.Kind + "/" + choice.Id;
            else if (choice.Kind == "mission" && choice.Key == "stoprelief" &&
                State.ReliefStations.FirstOrDefault(r => r.FlightId == choice.Id || r.ReliefFlightId == choice.Id) is ReliefStation station)
                request.Exclusive = "stop-relief/" + station.Id;
            else if (choice.Kind == "alert-line")
                request.Exclusive = choice.Text is "remove" or "on" or "off" ? "alert-line/" + choice.Id : null;
            else if (choice.Kind is "alert" or "yard" or "defence" or "tonnage" or "transport" or "transfer" or
                "form" or "decommission" or "split" or "cancel-build" or "airlift")
                request.Exclusive = choice.ResourceKey();
            if (RemoteSeat.Pending.Blocked(request.Exclusive)) return "Waiting for the previous request to be confirmed.";
            SubmitOrder(request);
            return request.LocalError;
        }
        internal List<TopBarView.Inbound> GuestInbound;
        internal int GuestAlertRevision, GuestStationRevision, GuestLossRevision;
        internal Dictionary<string, string> GuestStrikeReports;
        internal List<CounterUnit> GuestCounters;
        internal Dictionary<ContactKind, string> GuestSymbols;
        internal Multiplayer.SharedFronts GuestFronts;
        internal Dictionary<int, Multiplayer.ConvoySighting> GuestConvoys;
        internal Dictionary<int, Multiplayer.AirliftSighting> GuestAirlifts;
        internal Dictionary<int, List<SeaPlates.Aboard>> GuestTroops;
        internal int IntelRevision => GuestView ? GuestIntelRevision : Detection.Revision;
        internal List<EnemyBeachMark> GuestEnemyBeaches;
        internal List<OurBeachMark> GuestBeaches;
        internal int GuestDrawingRevision, GuestBeachRevision, GuestFrontRevision, GuestPlanRevision, GuestAttackRevision;
        internal int GuestCounterRevision, GuestIntelRevision, GuestOrdersRevision, GuestFeedRevision;
        public string Forward(string action, int id = 0, GeoPoint at = default, int index = 0,
            string type = null, string load = null, int count = 0, int squadron = 0, int deck = 0, string callsign = null,
            Station station = default, Action<string> completed = null)
        {
            if (!GuestView || RemoteSeat == null || SubmitOrder == null) return "The host is disconnected.";
            if (State.PendingEngagement != null && action is "station" or "lead" or "reset-formation")
                return Decide(new Multiplayer.Decision { Kind = "deploy-" + action, Id = State.PendingEngagement.Id,
                    Target = id, Index = index, Lat = station.Right, Lon = station.Ahead });
            if (action is "course" or "append" or "move" && State.Mover(id) is Flight airborne &&
                !RemoteSeat.LandingShown(this, airborne, at, action == "append", action == "move" ? index : null))
                return Multiplayer.AirCommand.DestinationChanged;
            if (Multiplayer.RouteQueue.Supports(action))
            {
                string destination = action is "course" or "append" && State.Mover(id) is Flight flight
                    ? Orders.FlightDestination(flight, at, action == "append") : null;
                return RemoteSeat.Routes.Plot(RemoteSeat, SubmitOrder, action, id, at, index, count, station, destination);
            }
            var air = RemoteSeat.Frame?.Air;
            if (action == "air-launch" || action == "air-prepare")
            {
                if (air == null || (deck > 0 ? !air.Decks.Contains(deck) : squadron <= 0))
                    return "This air unit is unavailable.";
            }
            var request = RemoteSeat.Request(action, at.Lat, at.Lon, index, id, action == "air-reserve" ? type : null);
            if (request == null) return "This unit cannot take that order right now.";
            if (action == "move" && State.Mover(id) is Flight moved)
                request.FlightDestination = Orders.ReplotDestination(moved, index, at);
            if (action is "air-launch" or "air-prepare")
            {
                request.OriginField = deck == 0 ? State.Squadron(squadron)?.BaseId : null;
                request.Exclusive = Multiplayer.AirCommand.SourceKey(squadron, deck, type);
            }
            else if (action is "air-cancel" or "air-release")
                request.Exclusive = "pending-flight/" + index;
            else if (action is "sortie" or "cancel-sortie")
                request.Exclusive = "sortie/" + id;
            if (RemoteSeat.Pending.Blocked(request.Exclusive))
                return action is "sortie" or "cancel-sortie" ? "Waiting for the previous sortie order." : "Waiting for the previous flight request.";
            request.Completed = completed;
            request.Right = station.Right;
            request.Ahead = station.Ahead;
            request.Callsign = callsign;
            request.Type = type;
            request.Loadout = load;
            request.Count = count;
            request.Squadron = squadron;
            request.Deck = deck;
            SubmitOrder(request);
            return request.LocalError;
        }
        public readonly NavGrid Nav;
        public readonly IUnitCatalog Catalog;
        public readonly AirOperations Air;
        public readonly Orders Orders;
        public readonly Battles Battles;
        public readonly Detection Detection;
        // (Rework O4) The satellites' passes, the player's reveals and the enemy's warnings (Intel/SatelliteWatch), under the fog.
        public readonly SatelliteWatch Satellites;
        // (Rework O5) Each side's graded intelligence reports and dossiers, hourly under the fog, and the enemy's commanders' posts (Intel/
        // IntelReports, Sim/EnemyCommanders).
        public readonly IntelReports GradedReports;
        public readonly CampaignAI AI;
        public readonly Economy Economy;
        public readonly Logistics Logistics;
        public readonly Supply Supply;
        public readonly Airlift Airlift;
        public readonly Rebases Rebases;
        public readonly Shipyards Shipyards;
        // (Ships in port refitted to another loadout (Refits).)
        public readonly Refits Refits;
        public readonly Admiralty Admiralty;
        // ((Rework G10) The squadrons on the land fronts.)
        public readonly FrontSupports Supports;
        public readonly Invasions Invasions;
        public readonly Missions Missions;
        public readonly BaseStrikes Strikes;
        // (0.24) The player's alert lines and their auto intercept (AlertLines).
        public readonly AlertLines Alerts;
        // (0.24) The player's relieved patrols (Reliefs).
        public readonly Reliefs Reliefs;
        // (0.22) Carriers' air wings: replenished at a depot, the AI's too (CarrierWings).
        public readonly CarrierWings Wings;
        // (0.24) Carriers' fighters and E-2Cs on the map, the player's (CarrierAir); (0.25) every fixed-wing type of their wings.
        public readonly CarrierAir Deck;
        // (Rework C3) The weather on the map (WeatherEffects: WeatherRules applied each step).
        public readonly WeatherEffects Weather;
        // (Rework N1) The supply lanes: their network and their segments' quality, both sides' (Lanes).
        public readonly Lanes Lanes;
        // (Rework N2) What flows over them: asks, the merchant pool, deliveries, strain (LaneFlow).
        public readonly LaneFlow Flow;
        // (Rework N3) The attrition on them: escort levels, the abstract attacks every 6 h, the war will of lanes cut (LaneAttrition); and
        // their traffic in the battles (LaneTraffic).
        public readonly LaneAttrition Attrition;
        public readonly LaneTraffic Traffic;
        // (Rework H1; H1b-2) The land war on the land map: who holds each cell, the fronts, the divisions, the hourly fighting (LandFronts;
        // none in an older save or a campaign without a land map).
        public readonly LandFronts Fronts;
        // (Rework H1b: the land war over the whole map) The campaign's baked land cells (LandMap, from its folder; null for a
        // campaign without them), and what was wrong loading them (a stale bake, a damaged file: logged by the game).
        public readonly LandMap Land;
        public readonly List<string> LandWarnings = new List<string>();

        public CampaignSim(CampaignState state, NavGrid nav, IUnitCatalog catalog)
        {
            State = state;
            Nav = nav;
            Catalog = catalog;
            // (0.25, audit F31) The ships' date-based weapons named for the campaign's year (an older save's past a new year: moved).
            DatedWeapons.Follow(state, catalog);
            // A save from before 0.18: its stocks by weapon, now by supply class.
            Logistics.ToClasses(state, catalog);
            // (0.22) An older save's naval bases: their carriers' magazines' classes in what they should hold.
            Logistics.AddWingStores(state, catalog);
            // (0.22 R4) An older save's ports: their allies' ship types based near them in what they should hold.
            Logistics.AddAlliedPortStores(state, catalog);
            // (0.24) A save from before the E-2C's cruise was read as knots: its flights in the air, flown at 147,000 kn since take-off
            // (Flight.SpeedKnots is the type's cruise, kept in the save), back to the type's cruise.
            foreach (Flight flight in state.Flights.Where(f => f.UnitIni != null))
            {
                double cruise = catalog.Aircraft(flight.UnitIni).CruiseKnots;
                if (flight.SpeedKnots > cruise)
                    flight.SpeedKnots = cruise;
            }
            // ((1.0.1: no flank speed on the campaign map) A group saved at Flank loads at Full (CampaignSave.OlderSpeedSteps), its
            // saved knots still Flank's until a new order: set again from its step now, once, for every group off Standard.)
            foreach (TaskForce group in state.TaskForces.Where(t => t.Telegraph != SpeedStep.Standard && t.Ships.Count > 0))
                group.SpeedKnots = Logistics.SpeedOf(group, catalog);
            Logistics = new Logistics(state, catalog);
            Air = new AirOperations(state, catalog, Logistics);
            Deck = new CarrierAir(state, catalog, Air);
            Air.Deck = Deck;
            Orders = new Orders(state, nav, Air, catalog);
            Economy = new Economy(state);
            Battles = new Battles(state, catalog, nav, Air, Logistics, Orders);
            Supply = new Supply(state, catalog, Orders);
            // ((Rework P1) Every side's view with the fog its commander plans under, Intel/Knowledge.Truth: SideView.For.)
            Airlift = new Airlift(state, catalog, Air, Supply, side => SideView.For(state, side, Detection.KindOf));
            Shipyards = new Shipyards(state, catalog);
            // ((1.0.1, package 3) A flight on a mission about a decommissioned group goes home.)
            Shipyards.FlightHome = (flight, why) => Air.ReturnToBase(flight, why);
            Refits = new Refits(state, catalog, Shipyards);
            Wings = new CarrierWings(state, catalog, Shipyards);
            Detection = new Detection(state, catalog);
            // (Rework C3) The weather's rules, for both sides: air operations, speed caps, patrol craft in port, detection, route warnings.
            Weather = new WeatherEffects(state, catalog, Air, Orders);
            Air.Weather = Weather;
            // (The player's rebase order: Sim/Rebases.)
            Rebases = new Rebases(state, catalog, Air, Airlift, Weather);
            Air.Rebases = Rebases;
            // (The airlifts' hops: a rebase's ways.)
            Airlift.Rebases = Rebases;
            Orders.Weather = Weather;
            Detection.Weather = Weather;
            // ((Rework O2) The land between a ship's or a base's sensor and its target: NavGrid.Land, made here as the campaign
            // loads (not in the first sweep, on the map's clock), once a map.)
            Detection.Nav = nav;
            _ = nav?.Land;
            // ((Rework O3) The raids' spotters and the battles' sightings through this same sweep: Battles.Detection.)
            Battles.Detection = Detection;
            state.WeatherClosesField = Weather.FieldClosed;
            Admiralty = new Admiralty(state, Battles, Supply, nav, catalog, side => SideView.For(state, side, Detection.KindOf));
            // ((Rework G1) An older save's Shadow orders still open: withdrawn, their operations moved on.)
            Admiralty.ShadowsRetired();
            Invasions = new Invasions(state, catalog, Orders, Battles);
            Shipyards.DefenceArrived = Invasions.DefenceArrived;
            Missions = new Missions(state, Orders, side => SideView.For(state, side, Detection.KindOf), Invasions);
            Battles.Invasions = Invasions;
            Satellites = new SatelliteWatch(state, Detection, Invasions);
            GradedReports = new IntelReports(state, catalog, nav) { LandWar = Invasions };
            // (0.22) Air strikes on bases, flown as a flight's mission.
            Strikes = new BaseStrikes(state, catalog, Air, Invasions, Battles);
            Missions.Strikes = Strikes;
            // ((Rework G7) What lands on a base, for the Admiralty's land strike orders; who can reach one.)
            Admiralty.Strikes = Strikes;
            Strikes.Landed += Admiralty.OnStrikeLanded;
            Missions.Catalog = catalog;
            // ((Rework C3) A carrier's wing kept aboard by the weather makes no contact by itself: Battles.AirHurts.)
            Battles.WeatherFx = Weather;
            // (0.22 R5) A flight out of a battle short of fuel for any field: a tanker of ours may save it.
            Air.TankerAfterBattle = Missions.TankerAfterBattle;
            Missions.Air = Air;
            Air.TankerAtBingo = Missions.TankerAtBingo;
            // ((1.0.4) A mission given to a flight still on the ground, checked and flown as it takes off: Missions.Ground.)
            Air.OrderRefused = Missions.OrderStillRefused;
            Air.FlyOrder = Missions.FlyOrder;
            // ((Rework F3b) A fleet base taken: its fleet's largest port still held its base at once, told, before the lanes are drawn.)
            // ((Audit L11) First: the per-step check that backed it up is gone, so nothing before it may skip it.)
            Invasions.Captured += (b, sideId) => SupplyChain.Check(State);
            Invasions.Captured += Admiralty.OnCaptured;
            Invasions.Captured += Supply.OnCaptured;
            // ((Rework N1) The lanes drawn again for the new holder: a base's, or a depot's and every lane it fed. Lanes is made last, below.)
            // ((Audit H03) Drawn again only if its lanes changed (Lanes.Settle), and inside a step once as the step ends (Advance). The flow over
            // them worked out afresh for the new holder all the same, as the drawing did.)
            Invasions.Captured += (b, sideId) =>
            {
                Lanes.MarkDirty();
                if (!Lanes.Deferring)
                    Lanes.Settle();
                Flow?.Invalidate();
            };
            // (0.25, audit F51: checked once a step, before the player's landings in Missions, the AI's and a battle's captures, so the
            // contact screen could come up, and a battle be fought, after the war was won) The campaign decided on the capture that
            // decides it, wherever it is made (a landing, the AI, a battle applied); no contact is raised in that step (StepTo).
            Invasions.Captured += (b, sideId) => Victory.Check(State);
            Admiralty.CaptureCandidate = Invasions.CaptureOffer;
            Admiralty.Landings = Invasions;
            // ((Rework G6) Asking for ships: Admiralty.Ask.)
            Admiralty.Yards = Shipyards;
            Shipyards.RequestPort = Admiralty.RequestPort;
            Shipyards.RequestDelivered = Admiralty.RequestDelivered;
            Invasions.BeachTaken += Admiralty.OnBeachTaken;
            AI = new CampaignAI(state, Orders, Air, Logistics, Detection, Invasions, catalog, Missions);
            // ((Rework P4, A6) His strikes on the game master's bases, for its return strike: Rhythm.OnStrikeLanded.)
            Strikes.Landed += AI.Rhythm.OnStrikeLanded;
            Admiralty.CanCover = AI.CanCover;
            Admiralty.FindHelper = AI.FindHelper;
            Admiralty.SendHelper = AI.SendHelper;
            // (A Captain's delivered ship joins his task force: Admiralty.Reinforcements.)
            Admiralty.MergeGroups = Orders.MergeAll;
            Admiralty.SendToJoin = AI.SendToJoin;
            Airlift.Cover = AI.CoverAirlift;
            Alerts = new AlertLines(state, catalog, Air, Logistics, Battles, Orders, AI.Locate, AI.View);
            Reliefs = new Reliefs(state, catalog, Air, Missions);
            Missions.Reliefs = Reliefs;
            // ((Rework G10) The squadrons on the land fronts: their fronts wired in below, with the land war.)
            Supports = new FrontSupports(state, catalog, Air, Missions) { Staff = Admiralty };
            Missions.Support = Supports;
            Air.Support = Supports;
            Battles.Support = Supports;
            Admiralty.Support = Supports;
            Missions.Weather = Weather;
            // (A yard with a known enemy warship near, not aircraft nor a convoy: Shipyards.DeliveryYard; rework A, a port on the front
            // line, Shipyards.FrontLine. ((Rework P2) The player's side's only: the AI's yards and their clearance are gone.)
            Shipyards.KnownEnemyWithin = (sideId, at, nm) => ViewNow(sideId).Enemies.Any(e => e.Kind != ContactKind.Air && GeoPoint.DistanceNm(e.Position, at) <= nm
                && !(e.Identified && State.TaskForces.FirstOrDefault(t => t.Id == e.MoverId)?.Convoy != null));
            Shipyards.Threatened = (sideId, at) => Shipyards.KnownEnemyWithin(sideId, at, Shipyards.YardThreatNm);
            // Convoys whose home is no depot of their side any more (SupplyFleet). ((Rework N2) No standing fleets formed any more: an older
            // save's routine convoys are dissolved by LaneFlow, below.)
            Supply.AtLoad();
            // Each task force's flag from its ships (0.21; an older save's took its home base's).
            Flags.Fix(state, catalog);
            // Bases campaign.json has gained since an older save was written (0.22: held by no one, the campaign could
            // never be won).
            StateFactory.AddMissingBases(state, catalog);
            // ((Tutorial lessons: a save from before the lessons starts the lessons at lesson 1) A held tutorial save
            // with no lesson state begins them now: Lessons.AtLoad.)
            Lessons.AtLoad(state);
            // (An older save's places: their automatic sets stored as they stand today, once.)
            if (!state.DefendersSeeded)
                Invasions.SeedAfterLoad();
            // (0.25, audit F50) An older save's war plan, kept by index into campaign.json's list: by entry key from now on.
            Admiralty.KeyWarPlan(state);
            // (0.22) The war's figures: an older save's counted once from the reports it kept (a new
            // campaign's from none).
            // (0.24.1, F4) The recap: an older save's starts empty (a save saying "Recap": null too).
            state.Recap = state.Recap ?? new CampaignRecap();
            // (0.25, Batch 10) The log unit by unit too: an older save's starts empty, and the panel says its earlier battles are not in it.
            state.Log = state.Log ?? new CampaignLog();
            // ((Rework Q2.2, the squadron rule: old saves merge on load; 1.0.1 every side's) Each side's squadrons one a type at each base: an older
            // save's several of a type made one as it loads (the largest's name kept, everything naming the others re-pointed, their records
            // in the log merged), a new campaign's as it starts; without a word, as the other fixes here.)
            SquadronRule.MergeAll(state, catalog);
            // ((Rework F1) The command tree: an older save's (a save saying "Command": null too) made now, everything Manual: by default the
            // player controls everything.)
            state.Command = state.Command ?? new CommandTree();
            // ((Rework F3) The player's side's sectors, as baked (tools/SectorBake): the tree's fleets and sectors are made from them
            // (an older save's inserted now, everything still under the player's direct control). A bake older than campaign.json's sectors is
            // still used, with a warning; a damaged file, none: the tree stays without them.)
            try
            {
                state.Sectors = state.Definition.sectors.Count > 0 ? SectorMap.For(state.Definition) : null;
                if (state.Sectors != null && state.Sectors.CampaignHash != SectorMap.InputsHash(state.Definition))
                    LandWarnings.Add($"the sectors of '{state.Definition.name}' were baked from an older campaign.json or sea regions file (its regions, bounds or straits): "
                                     + $"{LandMap.BakeAgain}.");
                // ((F3-1) And from another heightmap than the game's (a game update): the sea and land under the borders moved.)
                else if (state.Sectors != null && SectorMap.HeightmapHashOf(SectorMap.HeightmapFile) is string heights && heights != state.Sectors.HeightmapHash)
                    LandWarnings.Add($"the sectors of '{state.Definition.name}' were baked from another heightmap than the game's (a game update?): "
                                     + $"{LandMap.BakeAgain}.");
                if (state.Sectors != null && state.Definition.sectors.Any(s => state.Sectors.Index(s.id) < 0))
                {
                    LandWarnings.Add($"the sectors of '{state.Definition.name}' were baked without some of campaign.json's: {LandMap.BakeAgain}.");
                    state.Sectors = null;
                }
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException || e is UnauthorizedAccessException)
            {
                LandWarnings.Add($"the sectors of '{state.Definition.name}' could not be read: {e.Message}");
                state.Sectors = null;
            }
            // ((Rework F4) Its named commanders: the catalogue for their flagships and ranks (an older save's drawn now, in Sync, from its seed),
            // and what each battle does for them (Commanders.AfterBattle: their record, deeds, experience, flagships lost).)
            state.Command.Catalog = catalog;
            state.Command.Sync(state);
            // ((Rework M1d: an older save with no player character gets a default) The player's own commander: an older save's (or a test's)
            // made now, saved with it from then on.)
            PlayerCommander.Ensure(state);
            // ((Rework O5) The enemy's named commanders: an older save's (or a new game's) drawn now from the game's seed, and the
            // reports' and dossiers' book an older save lacks.)
            state.IntelReports ??= new ReportBook();
            state.EnemyCommand ??= new EnemyCommand();
            // (Only when never drawn: a loaded game runs on at its own hour, the same as the game it was saved from.)
            if (!state.EnemyCommand.Drawn)
                EnemyCommanders.Sync(state, catalog);
            // (Never failing a battle's application: an error here is logged.)
            Battles.Fought += (plan, destroyed) =>
            {
                try
                {
                    Commanders.AfterBattle(state, catalog, plan, destroyed, nav == null ? null : (Func<GeoPoint, double>)nav.CoastDistanceNm);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The commanders' record of a battle not kept: {e}");
                }
                // ((Rework O5) The enemy's commanders: those lost with their flagships, and the battle's evidence for both sides'
                // dossiers; before the rescue's captures (Rescues.AfterBattle, below).)
                try
                {
                    EnemyCommanders.AfterBattle(state, catalog, plan, destroyed);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The enemy commanders' record of a battle not kept: {e}");
                }
            };
            // ((Rework M1e) The player's awards: his command looked at before a battle's losses are applied, judged after it (a
            // strike's only counted); never failing the battle.)
            Awards.Open(state);
            Battles.Applying += (plan, fired) =>
            {
                try
                {
                    _awardsBefore = Awards.Before(state, plan, fired);
                }
                catch (Exception e)
                {
                    _awardsBefore = null;
                    CampaignLogs.Failed?.Invoke($"The player's awards could not look at a battle: {e}");
                }
            };
            Battles.Fought += (plan, destroyed) =>
            {
                try
                {
                    Awards.AfterBattle(state, catalog, plan, destroyed, _awardsBefore?.Plan == plan ? _awardsBefore : null);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The player's awards for a battle not given: {e}");
                }
                finally
                {
                    _awardsBefore = null;
                }
            };
            // ((Rework SAR) A played battle's search and rescue: the player's flagships' commanders looked at before its losses
            // (Commanders.AfterBattle loses them with their ships), then each side's war will, the prisoners, a commander captured and the report's
            // line after them (the award points and citation are Awards.AfterBattle's); never failing the battle.)
            Battles.Applying += (plan, fired) =>
            {
                try
                {
                    _rescuesBefore = Rescues.Before(state, plan);
                }
                catch (Exception e)
                {
                    _rescuesBefore = null;
                    CampaignLogs.Failed?.Invoke($"The battle's search and rescue could not look at it: {e}");
                }
            };
            Battles.Fought += (plan, destroyed) =>
            {
                try
                {
                    Rescues.AfterBattle(state, catalog, plan, _rescuesBefore?.Plan == plan ? _rescuesBefore : null);
                }
                catch (Exception e)
                {
                    CampaignLogs.Failed?.Invoke($"The battle's search and rescue not credited: {e}");
                }
                finally
                {
                    _rescuesBefore = null;
                }
            };
            if (!state.War.Counted)
            {
                foreach (BattleReport report in state.Reports)
                    state.War.Add(report);
                state.War.Counted = true;
            }
            // ((Rework N4) Supply sources chosen that count for no one now dropped (an older save's choice for a base the AI holds).)
            Supply.TidySources(state);
            // ((Rework F3b: old saves switch to the chain on load) The fleets' bases as they stand, recorded without a word (an
            // older save's lanes are drawn as the chain at once, below: trunks and feeders, its stocks kept).)
            // (A fallback depot only one with a way by sea to the fleet base: the NavGrid's search, once a pair.)
            var routes = new Dictionary<string, bool>();
            state.SeaRoute = (a, b) =>
            {
                string key = string.CompareOrdinal(a, b) < 0 ? a + ">" + b : b + ">" + a;
                if (!routes.TryGetValue(key, out bool found) && state.Base(a) is BaseDefinition x && state.Base(b) is BaseDefinition y)
                    routes[key] = found = nav.FindPath(state.Position(x), state.Position(y)) is List<GeoPoint> route && route.Count >= 2;
                return found;
            };
            SupplyChain.Check(state, quiet: true);
            // ((Rework N1) The lane network, once the bases are all there (an older save's new ones: AddMissingBases, above).)
            Lanes = new Lanes(state, nav, catalog, Detection.KindOf);
            // ((Rework N2) The flow over them: a new campaign's pools, an older save's routine convoys dissolved, LaneFlow.Start.)
            Flow = new LaneFlow(state, catalog, Supply, Lanes, Admiralty.ConvoysRetired);
            // (A named convoy's merchants out of the pool, 2 % of the need each: LaneFlow.MerchantTonnageOf.)
            Supply.MerchantTonnage = side => Flow.MerchantTonnageOf(side);
            // (The player's choice of a base's depot: its lane drawn again at once (the map's too), its first delivery from
            // the new depot 48 h on.)
            Supply.SourceChanged = b => Flow.SourceChanged(b);
            // ((Rework N5) A strike that counted: the flow worked out afresh, for the panels during a pause too.)
            Strikes.Struck = Flow.Invalidate;
            Airlift.ChangedStores = Flow.Invalidate;
            // ((Rework N3) What wears the lanes down, and their traffic drawn into the battles near them, its losses taken once applied.)
            Attrition = new LaneAttrition(state, catalog, Lanes, Flow, Supply, Detection);
            Traffic = new LaneTraffic(state, catalog, nav, Supply, Lanes, Flow);
            Battles.Traffic = Traffic.For;
            Battles.Fought += Traffic.AfterBattle;
            // ((Rework M1e) The enemy's lane shipping his command sinks, and the bases his side takes: his awards.)
            Attrition.Attacked += attack => Guarded("lane raid", () => Awards.LaneAttack(state, attack));
            Invasions.TakenFromTheSea += (taken, side, landing) => Guarded("base taken", () => Awards.Captured(state, taken, side, landing));
            // ((Rework N4) The Cover lane orders (Missions), the AI's lane watch and its attacks on the enemy's trunks (AI/CommanderLanes), and
            // the Admiralty's Cover lane and interdictions of lane traffic (tonnes sunk on the enemy's lanes into a port).)
            Missions.Lanes = Lanes;
            AI.UseLanes(Lanes, Attrition, Flow);
            Admiralty.Lanes = Lanes;
            Admiralty.Flow = Flow;
            Attrition.Attacked += Admiralty.OnLaneAttack;
            Traffic.Sank += Admiralty.OnLaneTrafficSunk;
            // ((Rework H1b) The whole map's land cells, as baked: a campaign whose bake is older than its campaign.json still loads them,
            // with a warning (baked again by the Campaign Editor's save, or tools/LandBake, it is put right); a damaged file, none.)
            try
            {
                Land = LandMap.For(state.Definition);
                if (Land != null && Land.CampaignHash != LandMap.CampaignInputsHash(state.Definition))
                    LandWarnings.Add($"the land cells of '{state.Definition.name}' were baked from an older campaign.json (its land, bases, cities or straits): "
                                     + $"{LandMap.BakeAgain}.");
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException || e is UnauthorizedAccessException)
            {
                LandWarnings.Add($"the land cells of '{state.Definition.name}' could not be read: {e.Message}");
            }
            // ((Rework P6, A1) The game master's listed beaches checked against them.)
            EnemyLandings.CheckBeaches(state.Definition, Land, LandWarnings);
            // ((Rework H1b-2) The land war on those cells: none for an older save or without them.)
            Fronts = new LandFronts(state, Land);
            // ((Rework I3) Its rail struck from the air.)
            Strikes.Fronts = Fronts;
            Supports.Fronts = Fronts;
            // ((Front AI FA7) The enemy's land plans told of in the graded reports.)
            GradedReports.Fronts = Fronts;
            // ((Rework H2) Their supply through their ports from the lanes into them, and the named convoys arriving there.)
            Fronts.PortSupply = (sideId, port) => LandFronts.LaneSupply(state, Flow, port, sideId);
            // ((Rework I6) A beachhead's line over the beach from its side's nearest port with a lane into it.)
            Fronts.HasLane = (sideId, port) => state.IsDepot(port) || Flow?.RowOf(port) != null;
            Supply.Arrived += Fronts.ConvoyArrived;
            // ((Rework P8, package R2) The game master's troop convoys: sailed on its plan, a sunk one told to the player.)
            // ((1.0.1, game master takeover, package 2, row 34) With the rhythm: an escort group made with each, on a side the game master owns.)
            AI.TroopConvoys = new TroopConvoys(state, Supply, AI.Cast) { Rhythm = AI.Rhythm };
            Fronts.TroopsSunk = AI.TroopConvoys.Sunk;
            // ((Package 5, M1) And a division at sea's convoy whose port is lost, likewise.)
            Supply.VoyagePortFor = (side, fallen) => Fronts.On ? Fronts.Battle.VoyagePort(side, fallen) : null;
            // ((1.0.1 package 5) The divisions at sea, and the convoys of the sides the game master doesn't run, at each land-war hour stepped (a reload as the kept game).)
            Fronts.Stepped += AI.TroopConvoys.RunUnrun;
            Fronts.SeaMoves = true;
            // ((Rework I5) The beach landings on the land war's cells.)
            Invasions.Fronts = Fronts;
            // ((Rework H3) What they change: bases with the line, cities' war will, fronts opened by captures and landings, a front won, the
            // war ended on land.)
            FrontOutcomes = new FrontOutcomes(state, Fronts, Invasions);
            // ((Rework I1c) The corps the map draws them as: attachments, pockets, their last hours and the enemy's names, once a
            // land-war hour, our reconnaissance's look at his rear naming what it sees (here, never by the map).)
            Corps = new FrontCorps(state, Fronts) { Recce = side => Detection.RecceOf(side) };
            // ((Rework G7) A headquarters' divisions, for the Admiralty's land sites.)
            Admiralty.Corps = Corps;
            // ((Rework P5, A4/A6) The game master's surprise submarine: made and met at the Contacts step, gone after its battle (subscribed last,
            // so the map after the battle never shows it) or, the net, at the top of the next step.)
            HiddenSubs = new HiddenSubs(state, catalog, Battles, AI);
            // ((Rework P5, B1) Decided at the side's plan; his lanes read for its submarine waters.)
            AI.HiddenSubs = HiddenSubs;
            HiddenSubs.Lanes = Lanes;
            // ((Rework P9, A-C) The war around the player in Career: the allied fleets' deliveries.)
            AI.AlliedWar = new AlliedWar(state, catalog, Shipyards);
            // ((Rework P9, G) Help when he is clearly outmatched: his side's own view, sent by his superior through the asked help's path.)
            AI.AlliedWar.View = AI.View;
            // ((1.0.4) Its theatre commander charters his side's merchant tonnage: AlliedWar.CharterTonnage.)
            AI.AlliedWar.Flow = Flow;
            // ((1.0.4) A save from before 1.0.4: its side's supply put right once, told in one line (Sim/SupplyRepair).)
            SupplyRepair.Run(state, catalog, Flow, AI.Cast);
            AI.AlliedWar.SendHelp = Admiralty.SendUnaskedHelp;
            // ((1.0.1) A delivery made in another fleet's port sails for its own fleet's.)
            // ((1.0.1) Its sortie refused (the sea outside for its patrol craft, a refit, no way out): said so, no mission given
            // in port, and AlliedWar tries again next plan (SendHome), never stranding it.)
            AI.AlliedWar.SailHome = (group, port) =>
            {
                if (!group.AtSea && Orders.Sortie(group) is string refused)
                    return refused;
                return Missions.ReturnToPort(group, port);
            };
            Battles.Fought += (plan, destroyed) => HiddenSubs.AfterBattle(plan);
            // ((1.0.1 portfield) A save from before: an airfield held apart from the port it shares handed to the port's holder, once, logged
            // (the game logs LandWarnings as it loads). Last, everything that answers a capture wired.)
            LandWarnings.AddRange(FrontOutcomes.MendSplitPlaces());
        }

        // (Rework P5) The game master's surprise submarine (AI/HiddenSubs).
        public readonly HiddenSubs HiddenSubs;

        // (Rework H3) What the land fronts change (FrontOutcomes).
        public readonly FrontOutcomes FrontOutcomes;

        // (Rework I1c) The land war's corps (FrontCorps).
        public readonly FrontCorps Corps;

        // A side's view of the enemy, built once a step for the yards' deliveries (Shipyards.Threatened).
        private readonly Dictionary<string, (DateTime At, SideView View)> _views = new Dictionary<string, (DateTime, SideView)>();

        private SideView ViewNow(string sideId)
        {
            if (!_views.TryGetValue(sideId, out var cached) || cached.At != State.Now)
                _views[sideId] = cached = (State.Now, AI.View(sideId));
            return cached.View;
        }

        // A new campaign's opening moves. ((Rework N2) None any more: the supply convoys at sea at the start, Supply.StartAtSea, are retired;
        // the lanes run from the first step, LaneFlow. Kept for the game's start, Game/Session/CampaignSession.)
        public void Open()
        {
        }

        // The part of Advance running (for the game's watchdog, which reports a step that hangs); null between steps.
        public static volatile string Step;

        // The clock held while the player sorts a group's ships at sea (0.21: the split panel, UI/Merge); not saved.
        public bool Held;

        // ((Rework F1) The player's flagship's group (its battles are important), by mover id; 0 while there is
        // none (it comes with Career mode). One value for the commanders' battles (CommandBattles) and the fast-forward (FastForward.FlagshipId).)
        public int FlagshipId;

        // ((Rework F1) A contact left to the player's commanders and settled in a step (CommandBattles.LeaveToCommanders):
        // the contact and how it went, for whoever keeps a record (the fast-forward's "While you were away" report).)
        public event Action<Engagement, string> CommanderSettled;

        // ((Rework M1e) The player's command as a battle began to be applied (Awards.Before), for its awards once applied. Not saved.)
        private Awards.Snapshot _awardsBefore;
        // ((Rework SAR) The player's flagships' commanders as a battle began to be applied (Rescues.Before). Not saved.)
        private Rescues.Snapshot _rescuesBefore;

        // ((Rework M1e) An award rule run from an event: an error logged, never failing what raised it.)
        private static void Guarded(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                CampaignLogs.Failed?.Invoke($"The player's awards ({what}) not given: {e}");
            }
        }

        internal void OnCommanderSettled(Engagement engagement, string how)
        {
            // ((Rework P6, package B) Never the first battle of a keyed enemy landing the fast-forward stops at: it never reached him.)
            DynamicCampaignMod.Core.AI.EnemyLandings.Unmet(State, engagement);
            CommanderSettled?.Invoke(engagement, how);
        }

        // The clock standing still: a contact or a merge waiting for the player, or held (the game is kept paused meanwhile:
        // Game/Session/CampaignDriver).
        public bool ClockStopped => State.PendingEngagement != null || State.PendingMerge != null || Held;

        // ((No warning or reason had been shown to the player when the time stopped) Why the campaign itself paused the
        // clock, for the top bar's PAUSED line (UI/TopBar): set where it pauses it (Game/Session/CampaignDriver: a message's toast, the
        // war's will, an order's outcome paper, a contact or a merge waiting, the war decided), null again once the clock runs; null too
        // when the player paused it himself. Not saved.
        public PauseReason PausedFor;

        internal sealed class PauseReason
        {
            // One line: the message the player was told, or what waits for him.
            public string Text;
            // Where it happened, and its message (the line's click shows it as the FLASH line's does); null: nothing to show.
            public Geo.GeoPoint? Where;
            public SideMessage Message;
            // What it waits on, for a reason that is a thing waiting (a contact, two groups met, a held panel, an outcome's paper, the war
            // decided): gone once that no longer stands, though the clock may still be paused. Null: until the clock runs.
            public System.Func<bool> Stands;
        }

        // The longest single step of the game's frame time (0.22: sub-steps of at most ~60 game seconds): at x3000 a
        // frame that hitched (the daily autosave) was 1,000 s of campaign time in one step, and two jets closing at 500 kn
        // passed through each other's contact range between two looks; a flight just above bingo ran dry on the long step.
        public const double MaxStepSeconds = 60;
        // At most this many steps a frame: a longer hitch is not caught up (the campaign clock is ours; the game's follows it).
        public const int MaxStepsPerFrame = 30;
        // (Audit M01) The shortest step: a frame's time is kept until this much game time has built up (_carryTicks), so x1 runs
        // a step a second, not a frame (a group at 30 kn moves 0.025 nm in it on the map, a jet at 600 kn 0.17 nm: under a pixel; the clock's seconds
        // tick as ever). From about x60 at 60 frames a second every frame steps again.
        public const double MinStepSeconds = 1;
        // The game time kept for the next step (MinStepSeconds), in seconds.
        public double PendingSeconds => _carryTicks / TimeSpan.TicksPerSecond;
        // The real time a frame's steps may take (0.22): at a low frame rate, high compression, MaxStepsPerFrame steps took
        // longer than the frame, the next frame was longer still and asked for as many: the game crawled. Past it, the
        // frame's other steps are dropped as beyond MaxStepsPerFrame (one step always runs).
        public const double FrameBudgetSeconds = 0.008;
        // The wall clock, in seconds, for FrameBudgetSeconds (the game sets a Stopwatch's: Game/Session/CampaignSession);
        // null, no budget (the tests, which must step the same however fast the machine is).
        public Func<double> WallClock;
        // The part of a tick (100 ns) not yet added to the clock (Run): DateTime.AddSeconds rounds to whole milliseconds,
        // which ran the clock 10 % slow at 300 frames a second, x1 (0.22). (M01) And a frame's time under MinStepSeconds, kept.
        private double _carryTicks;

        // A frame of the game's scaled time (`seconds`, its campaign clock's delta): advanced in steps of MaxStepSeconds at
        // most, MaxStepsPerFrame of them at most and for FrameBudgetSeconds of real time at most, stopping where the clock
        // stops (a contact made in a step waits there). Returns the steps run.
        // ((Rework D2/D3) A war-will pause (WarWillState.PauseNow) ends the frame on the step that sets it; one set before
        // the run (between frames: the test menu, a battle applied) is kept for the driver, which reads and clears it after the run, but
        // doesn't stop this run's stepping: a test's or headless run that never clears it doesn't crawl a step a call.)
        public int Run(double seconds)
        {
            if (Recovery.Failed) return 0;
            bool carried = State.WarWill.PauseNow;
            State.WarWill.PauseNow = false;
            try
            {
                return RunSteps(seconds);
            }
            finally
            {
                if (carried)
                    State.WarWill.PauseNow = true;
            }
        }

        private int RunSteps(double seconds)
        {
            if (!(seconds > 0))
            {
                // (Paused: nothing to step; a merge whose groups are gone is still called off, so the panel goes.)
                Advance(State.Now);
                return 0;
            }
            double ticks = seconds * TimeSpan.TicksPerSecond + _carryTicks;
            // (Audit M01: at x1 every frame ran a whole step, some 35 systems, for a 16 ms move.) Under MinStepSeconds of game
            // time the frame is kept for the next (nothing lost: the carry); a merge that can't be is still called off, as paused.
            if (ticks < MinStepSeconds * TimeSpan.TicksPerSecond)
            {
                _carryTicks = ClockStopped ? 0 : ticks;
                Advance(State.Now);
                return 0;
            }
            long whole = (long)Math.Floor(ticks);
            _carryTicks = ticks - whole;
            // (What a frame can't take is dropped, not caught up in longer steps.)
            whole = Math.Min(whole, (long)(MaxStepsPerFrame * MaxStepSeconds * TimeSpan.TicksPerSecond));
            int steps = (int)Math.Ceiling(whole / (MaxStepSeconds * TimeSpan.TicksPerSecond));
            long each = steps == 0 ? 0 : whole / steps, last = whole - each * (steps - 1);
            int run = 0;
            double started = WallClock?.Invoke() ?? 0;
            for (int i = 0; i < steps && !ClockStopped; i++)
            {
                int outcomes = State.Outcomes.Count, awards = State.Service.Awards.Count, papers = State.CareerProgress.NextPaperId;
                Advance(State.Now.AddTicks(i == steps - 1 ? last : each));
                run++;
                // (0.25, the Admiralty outcome paper) The step that ended one of the player's orders ends the frame, as the war decided
                // does below: the game pauses on it in the same frame (Game/Session/CampaignDriver), the clock where the order ended.
                // ((Rework M1e: an award pauses) So does an award to the player: its citation comes up, the game paused.)
                // ((Rework M1b) And a promotion's offer or a relief's paper.)
                if (State.Outcomes.Count > outcomes || State.Service.Awards.Count > awards || State.CareerProgress.NextPaperId > papers)
                {
                    _carryTicks = 0;
                    break;
                }
                // (0.25, audit F51) The step that decided the campaign ends the frame, so the end panel comes up (CampaignUI.ShowVictory,
                // which pauses the game) before a later step of the frame raises a contact.
                // ((Rework D2) So does a war-will threshold or a peace offer: the game pauses on it, Game/Session/CampaignDriver.)
                if (State.WarWill.PauseNow)
                {
                    _carryTicks = 0;
                    break;
                }
                if (State.Decided && !State.VictoryShown && State.VictoryAt == State.Now)
                {
                    _carryTicks = 0;
                    break;
                }
                // (Out of real time: the rest of the frame dropped, as beyond MaxStepsPerFrame.)
                if (WallClock != null && WallClock() - started >= FrameBudgetSeconds)
                    break;
            }
            if (run < steps && ClockStopped)
                _carryTicks = 0;
            return run;
        }

        // ((Rework F3b-2) The player's pick of a fleet's base (null: back to the campaign's): its lanes drawn again at once (trunk and
        // feeders from the new hub, the map with them), the change recorded quietly (the player made it). Null when done, or why not.
        public string SetFleetBase(string fleetId, string baseId)
        {
            string refused = SupplyChain.SetFleetBase(State, State.PlayerSideId, State.Definition.Fleet(fleetId), baseId == null ? null : State.Base(baseId));
            if (refused != null)
                return refused;
            SupplyChain.Check(State, quiet: true);
            if (LaneNetwork.SignatureOf(State) != Lanes.Network.Signature)
                Lanes.Rebuild();
            Flow.Invalidate();
            return null;
        }

        // Up to `now`, unless a contact, or two groups met to merge (0.20), are waiting for the player, or the clock is held
        // (Held): then it stands still. A step of no time does nothing but call off a merge that can't be (0.22: the whole
        // simulation ran every frame while the game was paused).
        public void Advance(DateTime now)
        {
            if (State.PendingMerge != null && Orders.MergeRefused(State.PendingMerge) is string dropped)
            {
                // (Told: a battle in between, or a group gone.)
                Mover met = State.Mover(State.PendingMerge.FromId) ?? State.Mover(State.PendingMerge.IntoId);
                if (met != null)
                    State.Tell(met.SideId, $"The merge is called off: {dropped}", MessageKind.Fleet, MessageLevel.Notice, met.Position, met.Id);
                State.PendingMerge = null;
            }
            if (ClockStopped || now <= State.Now)
                return;
            // (0.22: a step that failed advanced the clock all the same, so time ran on over a world
            // half brought up to date.) A step that fails before its groups and flights move puts the clock back where it began,
            // and the error goes on: the parts before (income, logistics, supply, airlift, garrisons, yards, ground air ops) keep
            // their own "done through" clocks, so the step run again for the same minute doesn't do them twice, and the AI's,
            // missions' and withdrawals' orders are given again as they were (the Admiralty's held hours may count that minute
            // twice: accepted). (R1) One that fails once they have begun to move keeps its time: moving and
            // burning fuel again would do them twice (a group not yet moved that step loses its minute instead).
            // ((Rework P2/P3) The game master's too: the cast's SideAiState.CastThrough and the rhythm's RhythmState.Through, each
            // set as its round begins; a step failing inside Cast.Run after CastThrough is set skips the rest of that round's placements when
            // the same minute is run again (no doubles, by design). Not a whole plan later: the side's NextPlan is moved only once
            // its plan has run (CampaignAI.Update), so the rhythm, the cast and the plan run as a new round at the next step's minute.)
            DateTime before = State.Now;
            _moving = false;
            // ((Audit H03) The step's captures draw the lanes again once, as it ends (Lanes.Deferring).)
            Lanes.Deferring = true;
            try
            {
                StepTo(now);
            }
            catch
            {
                if (!_moving)
                    State.Now = before;
                throw;
            }
            finally
            {
                Lanes.Deferring = false;
            }
            Lanes.Settle();
        }

        private bool _moving;

        private void StepTo(DateTime now)
        {
            double hours = (now - State.Now).TotalHours;
            State.Now = now;

            // ((Rework P5, A6) The net, before the AI and the sweep: a surprise submarine no pending contact holds is gone.)
            Step = "Surprise submarine";
            HiddenSubs.Net();

            // (0.25, audit F31) A new year: the ships' date-based weapons named for it, as a battle from now on names them.
            Step = "Dated weapons";
            DatedWeapons.Follow(State, Catalog);
            Step = "Economy";
            Economy.Update();
            Step = "Logistics";
            Logistics.Update();
            // ((1.0.1 rq-speed) Before the AI and the commanders plan: a group the player no longer runs back at Standard.)
            Logistics.KeepSpeedSteps();
            Step = "Supply";
            Supply.Update();
            // ((Rework N1) The lanes' quality, once a game hour.)
            Step = "Lanes";
            // ((Rework F3b) A fleet base lost however (a landing, the land war): its fleet's new base told before the lanes are drawn
            // again for it. (Audit L11) Not checked here every step any more: a holder changes only in Invasions.Capture (landings,
            // the land war's FrontOutcomes, the AI), whose Captured runs SupplyChain.Check, as do the load and SetFleetBase.)
            Lanes.Update();
            // ((Rework N2) Then what flows over them: the pools regrown, each lane's delivery when due.)
            Step = "Lane flow";
            Flow.Update();
            // ((Rework N3) The attacks on their traffic every 6 h, the interdicted lanes' hours, the escorts paid each day.)
            Step = "Lane attrition";
            Attrition.Update();
            Step = "Airlift";
            Airlift.Update();
            Step = "Invasions";
            Invasions.Update();
            // ((Rework H2) The land fronts' fighting, once a game hour, the lanes' quality of this hour feeding it.)
            Step = "Land fronts";
            Fronts.Update();
            // ((Rework H3) The landings in the landing zones, the bases whose warning is over falling.)
            FrontOutcomes.Update();
            // ((Rework D1) War weariness by the clock, both sides, new rules: WarWill.)
            Step = "War will";
            WarWill.Update(State);
            // ((Rework D2) Then the talks: an offer withdrawn or made, WarEnding. The war decided in it ends the frame as a victory does.)
            WarEnding.Update(State);
            // (A base taken this step may end the campaign: 0.21.)
            Step = "Victory";
            Victory.Check(State);
            Step = "Shipyards";
            Shipyards.Update();
            // ((Rework P2: the AI no longer builds ships or aircraft) The AI's carriers no longer buy back their aircraft at a depot
            // (CarrierWings.UpdateAi went): the game master refills them in a supplied port (Cast.RefillWings, through CarrierWings.RefillsAt;
            // CarrierWings.CanRefillWing is the AI's test for sending one home).)
            // ((Rework C3) Before the ground launches: decks and fields closed or open, flights recalled and diverted, the speed caps, patrol
            // craft waiting for the sea to go down.)
            Step = "Weather";
            Weather.Update();
            Step = "Air";
            Deck.Update();
            Air.UpdateGround();
            // (A Captain's delivered ships merged into his task force as they meet, before the sectors give work.)
            Step = "Reinforcements";
            Admiralty.Reinforcements();
            Step = "AI";
            AI.Update();
            Step = "Admiralty";
            Admiralty.Update(hours);
            // ((Rework M1e) The player's post in his service record, his service ribbon, the Meritorious Service Medal.)
            Step = "Career awards";
            Guarded("time", () => Awards.Tick(State));
            // ((Rework M1b) His flagship kept, a relief or a promotion's offer; the flagship's group for the battles' importance
            // and the fast-forward.)
            Step = "Career promotions";
            try
            {
                Promotions.Tick(State, Catalog);
            }
            catch (Exception e)
            {
                CampaignLogs.Failed?.Invoke($"The player's promotion and relief not looked at: {e}");
            }
            if (Career.On(State))
                FlagshipId = Promotions.FlagshipGroupId(State);
            Step = "Withdrawals";
            Battles.Resume();
            Step = "Missions";
            Missions.Update();
            Step = "Movement";
            // ((Rework C3) The caps again for the groups that sailed in this step's orders.)
            Weather.UpdateCaps();
            _moving = true;

            // (Two groups met to merge this step hold where they are: the player sorts them out.)
            foreach (TaskForce taskForce in State.TaskForces.Where(t => t.AtSea && t.Id != State.PendingMerge?.FromId && t.Id != State.PendingMerge?.IntoId).ToList())
            {
                // (0.22, R3: one leaving port sails the way out to its egress first, Orders.Sortie: it moves on only from then.)
                double sailing = !taskForce.LeavingPort(State.Now.AddHours(-hours)) ? hours : Math.Max(0, Math.Min(hours, (State.Now - taskForce.LeavingPortUntil).TotalHours));
                Logistics.Burn(taskForce, Movement.Advance(taskForce, sailing));
                if (taskForce.Route.Count == 0 && taskForce.DestinationPortId != null
                    && GeoPoint.DistanceNm(taskForce.Position, State.Position(State.Base(taskForce.DestinationPortId))) <= InPortNm)
                {
                    // (0.22: a port the enemy took while the group sailed for it isn't entered; it sails on for one of its own.)
                    if (State.OwnerOf(taskForce.DestinationPortId) != taskForce.SideId)
                    {
                        Invasions.Reroute(taskForce, State.Base(taskForce.DestinationPortId));
                        continue;
                    }
                    // (0.24, carrier flights on the map) A carrier with flights aloft enters port only once all are aboard: she waits.
                    if (Deck.WaitsForRecovery(taskForce))
                        continue;
                    taskForce.PortId = taskForce.DestinationPortId;
                    taskForce.InPortSince = State.Now;
                    taskForce.DestinationPortId = null;
                    State.Tell(taskForce.SideId, $"{taskForce.Name} entered {State.Base(taskForce.PortId).name}.", MessageKind.Fleet, MessageLevel.Routine, State.Position(State.Base(taskForce.PortId)), taskForce.Id);
                }
            }

            foreach (Flight flight in State.Flights.ToList())
            {
                bool hadRoute = flight.Route.Count > 0;
                double moved = Movement.Advance(flight, hours);
                Air.UpdateFlight(flight, moved, hours, arrived: hadRoute && flight.Route.Count == 0);
            }
            // (0.23) Stand-off strikes' missiles on at their speed, and over their base, resolved (BaseStrikes.FlySalvos).
            Step = "Salvos";
            Strikes.FlySalvos(hours);

            // ((Rework P1) For every side still, the enemy's too: its plan reads the truth, but its units' picture (raids' spotters, our
            // submarines met, the battle's datums) is what this sweep finds. Intel/Knowledge.SensorsSweep.)
            if (Knowledge.SensorsSweep(State) && State.Now >= State.NextDetection)
            {
                Step = "Detection";
                Detection.Update();
                // (0.22) The enemy's bases our forces are near, looked at again (the Intelligence panel); (0.22 R4)
                // the AI's too, by the same rules: what its ways home are weighed by (AI/RouteDanger).
                // ((1.0.1, game master takeover, package 4, row 58) Not a side whose units sweep thin (Knowledge.Thin): its plan knows his bases as they
                // are (Invasions.Known), its battle's field picture reads them so (BattleAI.FieldStrikes.BaseOf).)
                foreach (SideDefinition side in State.Definition.sides)
                    if (!Knowledge.Thin(State, side.id))
                        Invasions.LookAtBases(side.id);
                State.NextDetection = State.Now.AddMinutes(DetectEveryMinutes);
            }
            // ((Rework O4) The satellites: a new day's passes worked out, each pass over reported (the player's reveal, the enemy's
            // warning); otherwise two comparisons a step. Under the fog only.)
            Step = "Satellites";
            Satellites.Update();
            // ((Rework O5) The enemy's commanders' posts and, under the fog, each side's graded reports: once a game hour, two
            // comparisons a step otherwise.)
            Step = "Intel reports";
            GradedReports.Update();
            // (0.22) An enemy strike on one of our bases, seen: the player alerted (BaseStrikes.WarnRaids).
            Step = "Raids";
            Strikes.WarnRaids();
            // (0.24) The player's alert lines topped up, and sent at a raid they see.
            Step = "Alerts";
            Alerts.Update();
            // (0.24) Relieved patrols: the relief armed and launched in time, taking over as a flight turns home.
            Step = "Reliefs";
            Reliefs.Update();
            // ((Rework G10) The squadrons on the land fronts: today's sortie armed, the ones whose order or base is gone taken off.)
            Step = "Front support";
            Supports.Update();

            // (A landing ordered during this step waits already.)
            Step = "Contacts";
            // (0.25, audit F51) The campaign decided in this step (a capture in Invasions, Missions or the AI's turn: Victory.Check on
            // Invasions.Captured) raises no contact in it: the end panel first, then the war goes on if the player wishes.
            bool decided = State.Decided && !State.VictoryShown && State.VictoryAt == State.Now;
            // (0.22: contact with the base made 50 nm away from the landing force) A landing group come within
            // Invasions.ApproachNm of the base it makes for meets its defence, before any other contact.
            if (State.PendingEngagement == null && !decided)
            {
                Invasions.Approaches();
                // ((Rework M1a: the player plays only his command's battles) In Career, a landing's contact outside his command is
                // its commanders': settled now, as any other such contact (CommandBattles).)
                // (Not one with a group or a flight of his in reach: it waits for his word, join or stay out (CommandBattles.JoinAsked).)
                if (State.PendingEngagement is Engagement approach && !CommandBattles.PlayersBattle(State, approach) && !CommandBattles.JoinAsked(this, approach)
                    && CommandBattles.Settle(this, approach) is string how)
                    OnCommanderSettled(approach, how);
            }
            // (Audit L40) Read again: an approach's capture (TakeUnopposed, its commanders' Settle) may have decided it.
            decided = State.Decided && !State.VictoryShown && State.VictoryAt == State.Now;
            // ((Rework G8, G8a: a boat of the order within 12 nm of the spot starts the battle) A SEAL insertion's run in, opened by the campaign itself as a landing's
            // approach is, before the ordinary meetings: never through Avoid nor a commander's settlement (Admiralty.SealContact); an important battle.
            if (State.PendingEngagement == null && !decided && Admiralty.SealContact() is Engagement seal)
            {
                Battles.TellContact(seal, important: true);
                State.PendingEngagement = seal;
            }
            if (State.PendingEngagement == null && !decided)
            {
                // ((Rework P5, A4) The game master's surprise submarine, decided on its plan: its contact opened directly. ((Only the
                // boat fights) After Detect: a real contact this step comes first, with its Avoid, and the boat waits for the next
                // free step; placed before it, Open would chain that real group into the boat's contact and refuse Avoid against it.)
                Engagement contact = Battles.Detect() ?? HiddenSubs.Place();
                // Groups under Avoid contact try to break away by themselves (told as a notice if they do); the player is
                // asked only if they can't. A contact that waits for the player is told as an alert.
                if (contact != null && Battles.AvoidsByItself(contact) && Battles.Avoid(contact, byItself: true))
                    contact = null;
                // ((Rework F1) A contact of our commanders' groups alone that they don't call the player for: left to them, settled
                // now as "Leave to commander" settles it, CommandBattles.)
                if (contact != null && CommandBattles.LeaveToCommanders(this, contact))
                    contact = null;
                // ((Rework M1g-3b) Marked an important battle by the fast-forward's own test, for the Options' Last stops.)
                if (contact != null)
                    Battles.TellContact(contact, BattleImportance.Why(BattleImportance.Of(this, contact, FlagshipId)) != null);
                // ((1.0.5, A3) His commanders' converge arms in reach ticked for him, his to untick.)
                Battles.OfferConvergeArms(contact);
                State.PendingEngagement = contact;
            }
            // (R2) The enemy's defences ashore its screens will list, seen (the Intelligence panel agrees).
            if (State.PendingEngagement != null)
                Invasions.NoteDefences(State.PendingEngagement);
            Step = null;
        }
    }
}
