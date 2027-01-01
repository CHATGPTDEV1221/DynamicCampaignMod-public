using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // Everything that changes during a campaign. The game's map only shows it (Game/Mirror); saves will
    // serialise it. Plain objects with ids, no game or Unity types.
    internal sealed class CampaignState
    {
        public CampaignDefinition Definition;
        public DateTime Now;
        // The side the player commands (chosen on the start screen); the AI commands the others.
        public string PlayerSideId;
        public Difficulty Difficulty = Difficulty.Normal;
        // ((Rework P8, package H) The enemy's hold (EnemyHold; AI/Hold): Held from a new game's start where campaign.json's "ai" says "hold"
        // (StateFactory), Lifted by the lessons' "Free play" (Sim/Lessons.Finish) or F7's row; None in every other campaign and in an older save.)
        public EnemyHold Hold;
        // ((Tutorial lessons) The tutorial's lessons as they stand (LessonState; Sim/Lessons): made at a new game's start where
        // campaign.json has "lessons" (StateFactory), and for a tutorial save from before them that is still held (Lessons.AtLoad). Null in
        // every other campaign and in an older save: nothing locked, nothing changed anywhere.)
        public LessonState Lesson;
        // (Rework B1: a new draw each game; a given game still replays the same) The seed of this game's group-template draws
        // (AI/GroupTemplates.SeedOf: sizes, slot picks, odd ships, template choices), drawn at random when the game starts (StartOptions.GroupSeed)
        // and saved. 0 (an older save, a test's state): derived from the campaign's seed, so an older game draws as it did. The mod's other
        // seeded rolls keep the campaign's seed.
        public int GroupSeed;

        // Only shared campaigns have a durable identity. Never infer one from the seed.
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string SharedRun;

        public bool IsPlayerSide(string sideId) => sideId == PlayerSideId;

        // (Rework A4: new ships take the next unused name, skipping names already afloat or sunk on that side) Every name a
        // ship of each side and class has been given, at the start and by the yards, by "side|unit|name" (Sim/HullNames.Given): one
        // sunk is never given again. Empty in an older save: from then on (a sunk ship's name before it may come again). ((Rework P2:
        // names may return) The sides he doesn't command give a name again once no hull afloat bears it, Shipyards.NameHull; ((C5)
        // names never given there come first, so they read it too: a returned name only once the class has none left.)
        public readonly HashSet<string> HullNamesGiven = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ((Rework P7, package F: plausible names for extra hulls once the real ones are used) For the sides he
        // doesn't command, by "side|short name" (Sim/HullNames.SunkKey): the names of their ships he sank (written where enemy kills are logged:
        // CampaignLogs.Result, ShipLost), never given again on any class; and the names of their ships only taken off the map (Cast.RemoveQuietly,
        // HiddenSubs.Gone), which may return (Shipyards.NameHull), leaving this set when one comes back afloat. Both empty in an older save (no
        // backfill): a name given there and gone is in neither, so it never returns.)
        public readonly HashSet<string> HullNamesSunk =new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> HullNamesRemoved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Daily income multiplier: the AI's AiIncomeShare times the player's rate (0.19.1: +30%, then +100%:
        // double; 0.22: the AI's income 1.5x, its cap on the player's fleet gone: Shipyards). ((Rework P2: the
        // difficulty no longer touches its income) No longer by the difficulty, which is the game master's rhythm now: its
        // points pay for lane escorts and tonnage only, AI/CommanderLanes.)
        public const double AiIncomeShare = 1.5;

        public double IncomeFactor(string sideId) => IsPlayerSide(sideId) ? 1 : AiIncomeShare;

        public readonly Dictionary<string, string> BaseOwner = new Dictionary<string, string>();
        // ((Rework P) A base changing hands in the game (Invasions' capture): counted, never saved, so that what is cached by who
        // holds which base (AI/HomeWaters: a navy's home waters) is made again only then, never per step.)
        [NonSerialized] private int _ownersVersion;
        public int OwnersVersion => _ownersVersion;
        public void SetOwner(string baseId, string sideId)
        {
            BaseOwner[baseId] = sideId;
            _ownersVersion++;
        }
        public readonly List<TaskForce> TaskForces = new List<TaskForce>();
        public readonly List<Squadron> Squadrons = new List<Squadron>();
        public readonly List<PendingFlight> PendingFlights = new List<PendingFlight>();
        public readonly List<Flight> Flights = new List<Flight>();
        // Landing forces (Sim/Invasions), ashore at a base or embarked in an assault ship, and each base's garrison
        // strength (by base id; its defences ashore).
        public readonly List<GroundUnit> GroundUnits = new List<GroundUnit>();
        public readonly Dictionary<string, double> Garrisons = new Dictionary<string, double>();
        public DateTime GarrisonsReinforcedThrough;

        public double GarrisonOf(string baseId) => Garrisons.TryGetValue(baseId, out double g) ? g : 0;

        // (0.22: bases fight, the contact with the base made 50 nm away from the landing force) The landing groups whose
        // approach's contact with the base they make for has been made (Sim/Invasions.Approaches), by "group>base": once an
        // approach; dropped once the group is beyond Invasions.RearmNm of it, or its landing over. Empty in an older save.
        public readonly HashSet<string> AssaultsMet = new HashSet<string>();
        // (0.22) The landings' contacts at the beach (Sim/Invasions.Approaches: holding within InvadeNm while
        // the base's land units stand), by "group>base", and when the last was made (at most one every Invasions.BeachContactHours);
        // the approaches found with nothing to fight them, and until when that is taken as known (Invasions.UndefendedMinutes);
        // when each hold was last looked at (its clock paused while defending warships are near: Invasions.Hold), and those paused
        // now; the defending groups that sortied and stay at sea off their port while the landing is about (by group id: the
        // base and the landing). Empty in an older save.
        public readonly Dictionary<string, DateTime> BeachContacts = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, DateTime> ApproachesUndefended = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, DateTime> HoldsSeen = new Dictionary<string, DateTime>();
        public readonly HashSet<string> HoldsPaused = new HashSet<string>();
        public readonly Dictionary<int, BaseDefence> Defending = new Dictionary<int, BaseDefence>();
        // ((The two battles kept separate with a 4 h timer in between, like the old system) The landings whose
        // approach's contact is settled (fought, auto-resolved or found undefended) and that fight the battle ashore, the player's side's alone
        // (Sim/Invasions.Approaches, WaitsAshore; only the player waits), by "group>base": when their battalions go ashore at the earliest, Invasions.InvadeHours after it, and whether the end
        // of that wait is told. Dropped with the approach (beyond Invasions.RearmNm, or the landing over). Empty in an older save: a landing
        // under way there goes ashore as before.
        public readonly Dictionary<string, AshoreWait> AshoreWaits = new Dictionary<string, AshoreWait>();
        // (0.22: a cooldown for destroyed land units, 48 h) A base's land units destroyed in a battle,
        // each by its base and type, until when it stays destroyed (Sim/Invasions.DefendersOf: later battles field the survivors).
        // Empty in an older save.
        public readonly List<LandUnitLoss> LandUnitsLost = new List<LandUnitLoss>();
        // ((Everything is real) Each place's stored SAM sites, radars, batteries and guns (Sim/Invasions.Defences.cs), by its main base's id
        // (Invasions.PlaceKey): seeded once at the war's start, destroyed for good, bought one by one. Troops are not here: they stay derived and back after 48 h (LandUnitsLost).
        // Seeded: false in an older save, filled once it is read (Invasions.SeedAfterLoad).
        public readonly Dictionary<string, List<BaseDefender>> Defenders = new Dictionary<string, List<BaseDefender>>();
        public bool DefendersSeeded;
        // (Their ids apart from NextId's: many a draw is seeded by an id, and a new campaign's would all shift with the units seeded before them.)
        public int LastDefenderId;
        public int NextDefenderId() => ++LastDefenderId;
        // (Up by one with every change of a store, for what shows them at no cost while idle: the map's tooltips. Not saved.)
        [NonSerialized]
        public int DefendersVersion;
        // (0.26, auto-resolve step 3: coastal batteries' missiles are used up across battles and reload in 1 day
        // from the base's stocks) The missiles a base's coastal batteries fired and haven't reloaded yet, by base, battery type and
        // missile (Sim/Invasions.SpendBatteries, ReloadBatteries). Empty in an older save: its batteries are full.
        public readonly List<BatteryReload> BatteryReloads = new List<BatteryReload>();
        // (0.22: the battalions that took the base stay ashore consolidating 3 days) The player's landing ships
        // whose battalions took a base, and until when they are ashore (Sim/Invasions.Battalions doesn't count them meanwhile).
        // Empty in an older save.
        public readonly List<Consolidation> Consolidating = new List<Consolidation>();
        // ((Rework I4, round I-18) The landing ships whose battalions came out of a battle ashore worn: each one's battalions left, at their
        // strength (Sim/Invasions.Ashore.cs: fielding their share of their vehicles), until made up again in a friendly port. Empty in an
        // older save: every lift whole.)
        public readonly List<WornLift> WornLifts = new List<WornLift>();
        // (0.22: a simple airfield strike that damages runways, a readiness penalty) Airfields whose runway a strike
        // damaged, and until when (by base id; Sim/BaseStrikes): aircraft there take BaseStrikes.RunwayFactor times as long to
        // arm and to turn round. Empty in an older save.
        public readonly Dictionary<string, DateTime> RunwayDamagedUntil = new Dictionary<string, DateTime>();
        // (0.22: split strikes beat one) Each place's strikes within BaseStrikes.WindowHours of its first
        // (by its port's id, else its own): they add up. Empty in an older save.
        public readonly Dictionary<string, BaseStrikeWindow> StrikesTaken = new Dictionary<string, BaseStrikeWindow>();
        // (0.22) The enemy strike flights the player has been warned of (Sim/BaseStrikes.WarnRaids: "Raid inbound"), by flight id.
        // Empty in an older save.
        public readonly HashSet<int> RaidsWarned = new HashSet<int>();
        // (0.23: the weapon is visible on the map travelling to the target) Stand-off strikes' missiles in flight to
        // their base (Sim/BaseStrikes.Release, resolved there: Arrive). Not movers of the map's (Movers): no contact, no battle.
        // Empty in an older save.
        public readonly List<Salvo> Salvos = new List<Salvo>();
        // (0.24: auto aircraft sortie intercept) The player's alert lines (Sim/AlertLines), the flights they sent at a raid, the
        // raids already met by one of those (a raid is sent interceptors once), and the raids' last sightings and whether each is closing
        // on a group of ours (as the AI's Commander.React keeps them); when the lines next look at the enemy's aircraft. Empty in an
        // older save.
        public readonly List<AlertLine> AlertLines = new List<AlertLine>();
        public readonly List<AlertSortie> AlertSorties = new List<AlertSortie>();
        public readonly HashSet<int> AlertRaidsMet = new HashSet<int>();
        // ((1.0.5, C2) The allied commanders' successes and their fleets' losses in their own battles over the last AlliedSuccesses.SuccessKeepDays
        // (Sim/AlliedSuccesses), and the lost bases a fleet was told it has no landing group to retake (AdmiraltyHeld.NoLandingGroup), by base id.
        // Empty in an older save.)
        public readonly List<AlliedSuccess> AlliedSuccesses = new List<AlliedSuccess>();
        public readonly List<AlliedLoss> AlliedLosses = new List<AlliedLoss>();
        public readonly HashSet<string> NoLandingGroupTold = new HashSet<string>();
        public readonly Dictionary<int, (GeoPoint At, DateTime Seen)> AlertRaidSeen = new Dictionary<int, (GeoPoint, DateTime)>();
        public readonly Dictionary<int, bool> AlertRaidClosing = new Dictionary<int, bool>();
        public DateTime NextAlertLook;
        // (0.24: auto air patrol) The player's relieved patrols (Sim/Reliefs): empty in an older save.
        public readonly List<ReliefStation> ReliefStations = new List<ReliefStation>();
        // ((Rework G10) The player's squadrons on a land front (Sim/FrontSupports): empty in an older save.)
        public readonly List<FrontSupport> FrontSupports = new List<FrontSupport>();

        // Notifications for a side's player, drained by the game layer into the map's alerts.
        public readonly List<SideMessage> Messages = new List<SideMessage>();
        // ((Rework M1g-3b) The Options' Last stops: each time the clock stopped for the player (a pause, a fast-forward's stop), oldest
        // first, the last Sim/LastStops.PerKind of each kind. Empty in an older save.)
        public readonly List<ClockStop> LastStops = new List<ClockStop>();

        // Economy: each side's points (by side id), the last day whose income has been paid, and the
        // payments so far (newest last).
        public readonly Dictionary<string, int> Points = new Dictionary<string, int>();
        public DateTime IncomePaidThrough;
        public readonly List<IncomeRecord> IncomeHistory = new List<IncomeRecord>();

        public int PointsOf(string sideId) => Points.TryGetValue(sideId, out int p) ? p : 0;

        // Renown (by side id): earned in battle (Sim/Scoring), it brings promotion. And the battle reports, newest
        // last (the player's are shown once back on the campaign map).
        public readonly Dictionary<string, int> Renown = new Dictionary<string, int>();
        public readonly List<BattleReport> Reports = new List<BattleReport>();
        // (0.22) The war in figures for the end panel, counted as each report comes
        // (Reports keeps only the last Battles.ReportsKept); an older save's counted once from the reports it kept.
        public WarRecord War = new WarRecord();
        // (0.24.1, F4) The campaign recap's running totals for the player's side: kills and losses by type, weapons used, the units
        // with the most kills (Sim/Recaps). Empty in an older save, which is not rebuilt from its reports.
        public CampaignRecap Recap = new CampaignRecap();
        // (0.25, Batch 10) The loss log, the kill log and our units' honours, unit by unit and kept by each unit's id (Sim/CampaignLogs;
        // the Victory panel's Losses, Kills and Honours tabs). Empty in an older save, which is not rebuilt from its reports.
        public CampaignLog Log = new CampaignLog();
        // (0.25) The year the ships' date-based weapons (the game's DateBased_ entries) are named for in their stocks
        // (Hull.Ammo): followed to the campaign's year as it turns (Sim/DatedWeapons), as the game names them for a battle's date.
        // 0 in an older save: the campaign's start year (they were named for it).
        public int WeaponsYear;

        public int RenownOf(string sideId) => Renown.TryGetValue(sideId, out int r) ? r : 0;

        // A side's reports not yet shown, oldest first (by time, then as made): shown one after another in the order they
        // happened. (0.22.1: they were shown newest first, so two strikes on one base read alike and CONTINUE looked dead.)
        public List<BattleReport> UnseenReports(string sideId) => Reports.Where(r => !r.Seen && r.PlayerSideId == sideId).OrderBy(r => r.At).ToList();

        // Progression and production (Sim/Shipyards): each side's rank as last announced (index into its ranks), and the ships and
        // aircraft on order. ((Rework P2) The player's only: the AI orders nothing, so the last day it ordered is no longer kept.)
        public readonly Dictionary<string, int> Ranks = new Dictionary<string, int>();
        public readonly List<BuildOrder> BuildOrders = new List<BuildOrder>();
        // ((Custom weapons, CS-rules R6) The ships with a refit in hand (the same Hull objects as in their groups), watched hourly so that one sunk or
        // removed gives her held rounds back to the port (Sim/Refits.Afloat). Empty in an older save: filled again from the groups on the next hour.)
        public readonly List<Hull> Refitting = new List<Hull>();

        // The Admiralty's orders to the player (Sim/Admiralty), newest last (an operation's phases among them), its
        // operations, when the next intelligence-driven order may come and the next operation, what it has already weighed
        // (an enemy move, by key, and when) and when it next looks at the enemy's moves (AdmiraltyIntel).
        public readonly List<AdmiraltyOrder> AdmiraltyOrders = new List<AdmiraltyOrder>();
        // The campaign map's drawings (0.19.1: UI/Map/DrawingTools writes them here on saving, and draws them again on loading).
        public readonly List<MapDrawing> Drawings = new List<MapDrawing>();
        public readonly List<AdmiraltyOperation> Operations = new List<AdmiraltyOperation>();
        public DateTime NextAdmiraltyOrder, NextOperation, NextIntelWatch;
        // ((At most 1 player-made operation a day) The earliest the player may issue another planned operation: Admiralty.PlanRefused.)
        public DateTime NextPlanned;
        // ((An individual cooldown for each mission of player-made operations, by type) The earliest each planned type (its
        // OperationTemplate's name) may be planned again: Admiralty.PlanTypeRefused. An older save has none: no waits.)
        public readonly Dictionary<string, DateTime> PlanTypeNext = new Dictionary<string, DateTime>();
        // ((1.0: wait 48 h after a raid ends) The earliest each side (by id) may be offered another raid on the
        // enemy's lanes on its own ("Raid the lanes into X"): set at its offer and pushed on as it ends, however it ends (Admiralty.LaneRaidWaits).
        // An older save has none: no wait.
        public readonly Dictionary<string, DateTime> LaneRaidNext = new Dictionary<string, DateTime>();
        // ((Rework G7) The land sites' running effects (Sim/LandSites, tidied at the watch's pace), when the staff next looks for a site to offer (an hour
        // apart: a watch is ten minutes and the search weighs reach) and whose turn it is among base strikes, sites and lane raids (Admiralty.OfferStrikesInTurn).)
        public readonly List<LandSiteEffect> LandSiteEffects = new List<LandSiteEffect>();
        public DateTime NextSiteLook;
        // ((Rework G11: not a rescue for every single battle) No rescue order for the player's side before this.)
        public DateTime NextRescue;
        // ((Rework G11) Where the side's cable tap stands: Sim/AdmiraltyCableTap, Intel/IntelReports.TapLive.)
        public CableTapState CableTap = new CableTapState();
        // ((Rework G8) Where the side's SEAL insertions stand: Sim/AdmiraltySeal. An older save has none: defaults.)
        public SealState Seal = new SealState();
        // ((Rework G8, the Black Sea tutorial's lesson) No Admiralty offer of any kind is made while this is on (Admiralty.Update, OfferRescue); only the lesson's own order
        // (Admiralty.RaiseInsertion) comes. Set and cleared by the lesson; F7 never sets it.)
        public bool OffersHeld;
        public int StrikeOfferTurn;
        public readonly Dictionary<string, DateTime> IntelWeighed = new Dictionary<string, DateTime>();
        // (0.25) The war plan's entries (campaign.json "warPlan") already offered or passed over (Sim/Admiralty.WarPlan), by their key
        // (WarPlanEntry.Key: side, target and name; 0.25: by index before, and campaign.json is read again on loading, so an
        // update inserting an entry shifted them all).
        public readonly HashSet<string> WarPlanDealtWith = new HashSet<string>();
        // An older save's, by index into "warPlan": made keys as it loads (Admiralty.KeyWarPlan), then empty.
        public readonly HashSet<int> WarPlanDone = new HashSet<int>();
        // ((Rework G4: the war plan belongs to the theatre commander) In Career below the theatre post, the war plan's entries come
        // due whose objective an order to the player has served already (Sim/Admiralty.WarPlanSupport), by WarPlanEntry.Key: one order each.
        public readonly HashSet<string> WarPlanSupported = new HashSet<string>();
        // (0.25, the Admiralty outcome paper: feedback for completion) The player's orders and operations
        // ended (done, failed, lapsed, withdrawn) whose paper he has yet to close, oldest first (Sim/AdmiraltyOutcomes): shown one after
        // another, kept in the save until read. Empty in an older save.
        public readonly List<OrderOutcome> Outcomes = new List<OrderOutcome>();
        // (Orders and operations ended long enough ago that nothing reads them any more, dropped (Sim/Admiralty.Prune): what still
        // counts them kept here. A new object in an older save: nothing dropped yet.)
        public AdmiraltyPruned AdmiraltyPruned = new AdmiraltyPruned();

        // Logistics: what each base holds (by base id), and the last whole hour ships in port were supplied.
        public readonly Dictionary<string, BaseStock> Stocks = new Dictionary<string, BaseStock>();
        public DateTime ReplenishedThrough;
        // Stocks, targets and cargoes hold rounds by supply class (0.18, Data/SupplyClass); false in an older save, whose
        // stocks were by weapon, until CampaignSim converts them (Logistics.ToClasses).
        public bool StocksByClass;
        // (0.22) Naval bases' targets hold their carriers' magazines' classes (Logistics.AddWingStores); false in an older save
        // until CampaignSim adds them.
        public bool WingStores;
        // (0.22 R4) Ports' targets hold their allies' ship types based near them (Logistics.AddAlliedPortStores); false in an older
        // save until CampaignSim adds them, once.
        public bool AlliedPortStores;

        // Fog of war: when the sensors next sweep (CampaignSim).
        public DateTime NextDetection = DateTime.MinValue;

        public BaseStock StockOf(string baseId)
        {
            if (!Stocks.TryGetValue(baseId, out BaseStock stock))
                Stocks[baseId] = stock = new BaseStock { BaseId = baseId };
            return stock;
        }

        // Supply (Sim/Supply): what each base should hold (its stock at the start, by base id), the last day
        // the depots produced, the last time convoys and airlifts were planned, and how many convoys have sailed. (Obsolete since rework
        // N2: ConvoysPlannedAt, still set at the start and kept in saves, read by nothing; no convoys are planned.)
        public readonly Dictionary<string, BaseStock> Targets = new Dictionary<string, BaseStock>();
        // (0.23.1) What halving a naval base's or port's weapons took off its target at the start (Logistics.StockShare), by base
        // id: the depots still make as much as before (Supply.SideTarget). Empty in an
        // older save, whose ports were never halved.
        public readonly Dictionary<string, BaseStock> PortStockCut = new Dictionary<string, BaseStock>();
        public DateTime ProducedThrough, ConvoysPlannedAt, AirfieldsSuppliedThrough, AirliftPlannedAt;
        public int ConvoysSailed;
        // The convoy fleets (Sim/SupplyFleet, 0.19): each depot's escort frigates in port (by depot id; a 0.19.0 save's pool, emptied at load, Supply.AtLoad; unused
        // since, kept so saves read and write as they were); when the next escort and the next convoy the depot is short of were made good there
        // (by depot id; unused since rework N2); the depot each base's supply comes from, as the player chose (by base id); the standing
        // fleets formed (an older save's, read by LaneFlow.Start to measure what is left of them, then false: rework N2 forms none).
        public readonly Dictionary<string, List<Hull>> DepotEscorts = new Dictionary<string, List<Hull>>();
        public readonly Dictionary<string, DateTime> EscortsDue = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, DateTime> ConvoysDue = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, string> SupplySources = new Dictionary<string, string>();
        // (Rework N4) The side that chose each base's source (by base id): the player's (Supply.SetSource) or the AI's (a cut lane
        // rerouted, AI/CommanderLanes). A choice counts only for that side (Supply.SourceOf); one with no side (an older save's) was the
        // player's. Empty in an older save.
        public readonly Dictionary<string, string> SupplySourceSides = new Dictionary<string, string>();
        // ((Rework F3b) The depot chain (Sim/Lanes/SupplyChain): each fleet's base as its side last knew it (by "side:fleet id"), so a
        // fleet base lost and handed to the fleet's largest port still held is told once (and again when it changes back); and the fleet base
        // a side picked itself (by "side:fleet id"; the Command tab's fleet row, F3b-2), counted while that side holds it. Sorted: a save
        // written twice is the same. Empty in an older save: its fleets' bases are worked out as it loads, nothing told.)
        public readonly SortedDictionary<string, string> FleetBasesKnown = new SortedDictionary<string, string>();
        public readonly SortedDictionary<string, string> FleetBaseChoices = new SortedDictionary<string, string>();
        // ((1.0.3) Up by one with every pick in FleetBaseChoices (SupplyChain.SetFleetBase), for the map's crane badges where new ships join
        // (UI/Map/BaseLayer: worked out again only when this or OwnersVersion moves). Not saved.)
        [NonSerialized]
        public int FleetBasesVersion;
        // ((Rework F3b) Whether two bases (by id) have a way by sea between them (the NavGrid's search, cached: set by Sim/CampaignSim;
        // null in a bare state: taken as yes). Not saved.)
        [NonSerialized] public Func<string, string, bool> SeaRoute;
        // ((Rework P2: a starved base gets nothing, its lanes' strain red) Whether a base's lanes' strain is red now (Sim/Lanes/LaneFlow,
        // by base id; set by AI/CampaignAI once the lanes are drawn; null in a bare state: never). Not saved.)
        [NonSerialized] public Func<string, bool> LanesRed;
        // Convoys the player bought at each depot (by depot id) before rework N2 (no convoys are bought since: merchant tonnage is,
        // LaneFlow.BuyTonnage): an older save's, measuring its old fleets (Supply.ConvoysWanted, LaneFlow.Start), then cleared.
        // (Obsolete since rework N2 too, kept so saves read and write as they were: EscortsDue, ConvoysDue, emptied at load.)
        public readonly Dictionary<string, int> ConvoysBought = new Dictionary<string, int>();
        public bool ConvoyFleets;

        // Airlift (Sim/Airlift): each side's pool of troops to fly (garrison strength, by side) and when it last grew;
        // bases whose airlift didn't get through, by "side:base", until when none is sent there by itself; the transport
        // flights with their load in the air (flight id to the base they fly for).
        public readonly Dictionary<string, double> AirliftTroops = new Dictionary<string, double>();
        public DateTime AirliftPooledAt;
        public readonly Dictionary<string, DateTime> AirliftSpared = new Dictionary<string, DateTime>();
        public readonly Dictionary<int, string> AirliftAirborne = new Dictionary<int, string>();
        // The depots' airlift fleets formed (0.20), when each depot short of transports makes one good, and the flights
        // bought at each (by the player; the AI's are made good, the player's never).
        public bool AirliftFleets;
        public readonly Dictionary<string, DateTime> AirliftsDue = new Dictionary<string, DateTime>();
        public readonly Dictionary<string, int> AirliftsBought = new Dictionary<string, int>();

        public BaseStock TargetOf(string baseId) => Targets.TryGetValue(baseId, out BaseStock target) ? target : new BaseStock { BaseId = baseId };

        // (Rework N1) The supply lanes: their segments' quality, the merchants sunk on them, the Cover lane orders (Sim/Lanes).
        public LaneState SeaLanes = new LaneState();

        // Each base's supply priority (by base id; Medium when unset), set by its owner: the player's here; (0.25: the AI's
        // were written here too, and a base the player retook kept the High the AI had set, his own choice for it lost) an AI side's
        // in its memory (AI.SideAiState.SupplyPriorities, Commander.Prioritise). A base reads its holder's.
        public readonly Dictionary<string, SupplyPriority> SupplyPriorities = new Dictionary<string, SupplyPriority>();

        public SupplyPriority PriorityOf(string baseId) =>
            OwnerOf(baseId) is string owner && !IsPlayerSide(owner) && AiSides.TryGetValue(owner, out AI.SideAiState ai)
                ? ai.SupplyPriorities.TryGetValue(baseId, out SupplyPriority theirs) ? theirs : SupplyPriority.Medium
                : SupplyPriorities.TryGetValue(baseId, out SupplyPriority p) ? p : SupplyPriority.Medium;

        // Contact waiting for the player's decision (deploy and fight, or avoid). The campaign clock stops
        // while there is one.
        public Engagement PendingEngagement;
        // Two of the player's groups met at sea to merge (0.20: Missions, Join), waiting for the player to sort their ships
        // out (merge all, or move some each way): the clock stands still meanwhile, as for a contact.
        public PendingMerge PendingMerge;
        // The side that has won the campaign (Sim/Victory, 0.21), and when; null while it goes on.
        public string Victor;
        public DateTime VictoryAt;
        // ((Rework D2) How the war was decided (Sim/WarEnding): by conquest (Sim/Victory; an older save's, its default), a war will's
        // collapse, terms accepted (Victor the side whose terms they were), or an armistice (a draw: Victor null, VictoryAt its date).)
        public WarEndKind EndedBy;
        // ((Rework H3) Overrun on land: what decided it, "the Central Front is won", "Japan is completely invaded" (WarEnding.HowText).)
        public string OverrunWhat;

        // The war decided, however: won or lost (Victor), or a draw by armistice. The meters are frozen from then on (Sim/WarWill); the
        // campaign may go on as a sandbox.
        public bool Decided => Victor != null || EndedBy == WarEndKind.Armistice;
        // (Rework D1: a classic-rules switch at campaign start; new by default, fixed per campaign, old saves classic) The new
        // rules: chosen on the start screen (StartOptions.NewRules) and kept for the campaign. False: the classic rules, the campaign as
        // it was (an older save; the tests' states unless they ask): conquest victory alone (Sim/Victory), no war will. Everything the
        // rework plan marks "(new rules)" hangs on it (war will now; supply lanes and the rest as their packages come).
        public bool NewRules;
        // ((Rework O2: EMCON default Full, a side default in Options' standing orders and a per-group setting) The player's
        // side's EMCON default, for its groups left at Default (TaskForce.Emcon; Intel/Emcon.Of); set in the Options' Battles tab, saved with
        // the campaign. Full in an older save (Full is the enum's first). The AI's commanders keep their own in package P.)
        public EmconMode EmconDefault;
        // ((Rework M1a: the mode is chosen on the first campaign screen and can't be changed later) Career or Theatre Commander,
        // from StartOptions.Mode, saved. An older save has none: Theatre Commander (saves from before the rework load as Theatre
        // Commander with classic rules). Career always plays the new rules. Sim/Career reads it.)
        public CampaignMode Mode;
        // ((Rework M1c) The Career start the player took (campaign.json "careerStarts" id, Sim/CareerStarts.Apply) and the
        // nationality he chose within his side (the player picks a nation within the side; his requests are that nation's until
        // Rear Admiral). Null in Theatre Commander, in a Career game given the default post, and in an older save.)
        public string CareerStartId;
        public string CareerNation;
        // ((Rework M1d) The player's own commander (name, nation and navy, background and trait, portrait, Theatre
        // Commander's Admiral), from the setup screen (StartOptions.Commander); an older save's made when it loads (Sim/PlayerCommander.Ensure).)
        public PlayerCharacter Player;
        // ((Rework M1e) His service record: awards, posts held, battles (State/ServiceRecord; Sim/Awards). Empty in an older save.)
        public ServiceRecord Service = new ServiceRecord();
        // ((Rework M1b) His career in Career mode: rank, flagship, the promotion and relief papers (State/CareerState; Sim/
        // Promotions). Empty in an older save; unread in Theatre Commander.)
        public CareerState CareerProgress = new CareerState();
        // ((Rework M1d: no duplicate "You take command" message) A Career start chosen on the setup screen and not taken yet
        // (StartOptions.CareerStartId, Sim/GameStart.Apply): Career.Sync gives no default post meanwhile. Only between the state's making and
        // the start's taking, never saved.)
        [NonSerialized] public bool CareerStartPending;
        // ((1.0.1 package 5, item 19) The tests' switch for the game master's cap (AI/RhythmCap): set, no cap, for the older test worlds built far
        // over it. False in every game (never saved): the cap holds.)
        [NonSerialized] public bool NoShipCap;
        // ((1.0.1 package 7) The tests' switch for the far-sea rule (AI/RhythmFar): set, every group of his counted whole, for the older test
        // worlds whose scenes sit far from the enemy's ports (the rule's own tests leave it off). False in every game (never saved).)
        [NonSerialized] public bool NoFarSea;
        // ((1.0.1 package 5, item 20) The tests' switch for his side's commanders' odds before "1. Count what joins, never below even": set, the
        // stance's odds as they were (0.6 / 0.8 / 1.2, traits down to 0.1) and nothing counted but the enemy itself (AI/CommanderOdds), for the
        // older test worlds of other rules. False in every game (never saved).)
        [NonSerialized] public bool OldCommandOdds;
        // ((Rework P1) A test override, F7's "Enemy knowledge" row: on, the enemy's plan is fogged by its contacts again, as before P1
        // (Intel/Knowledge.Truth). Off by default; never saved, so a reload gives the enemy its knowledge back.)
        [NonSerialized] public bool EnemyBlind;
        // ((1.0.5, A1: straight at it, on intelligence) The tests' switch for his side's AI commanders' truth: set, they
        // plan from his side's contacts again, as before 1.0.5 (Intel/Knowledge.Truth's node). False in every game (never saved, no UI).)
        [NonSerialized] public bool AlliesBlind;
        // (Rework D1) Each side's war will under the new rules, and how it got there (Sim/WarWill). Untouched under the classic rules.
        public WarWillState WarWill = new WarWillState();
        // ((Rework SAR) The battles' search and rescue: prisoners taken, their pending intelligence, enemy commanders captured
        // (State/SarState; Sim/Rescues). Empty in an older save.)
        public SarState Sar = new SarState();
        // ((Rework O5) Each side's graded intelligence reports and the dossiers of the enemy's commanders it has learnt
        // (State/ReportBook; Intel/IntelReports), and the AI sides' own named commanders (State/EnemyCommand; Sim/EnemyCommanders). Empty in an
        // older save: the enemy's commanders drawn at load, its reports starting from then.)
        public ReportBook IntelReports = new ReportBook();
        public EnemyCommand EnemyCommand = new EnemyCommand();
        // (Rework H1) The land fronts: each open or not, the cells that changed hands, its divisions (Sim/Fronts/LandFronts). None
        // in an older save (new campaigns only) nor under the classic rules.
        public FrontState Fronts = new FrontState();
        // Ships built by "side:nation" (0.20, Sim/Shipyards.DeliveryYard): turn by turn between its safe yards.
        public readonly Dictionary<string, int> YardTurns = new Dictionary<string, int>();
        // When each side last took a base (0.20: the AI waits Commander.CaptureRespiteDays before its next landing).
        public readonly Dictionary<string, DateTime> LastCaptured = new Dictionary<string, DateTime>();
        // The same by front (0.22: the AI's 12-day respite per front rather than global), by "side:north" or
        // "side:south" (AiFronts.FrontKey): the home front of each landing group that took it (AiFronts.HomeNorth: its landing
        // ships' homes, wherever the base is; Invasions.Capture), else the base's. Empty in an older save: LastCaptured stands
        // for both fronts until a capture is made (Commander.Respite).
        public readonly Dictionary<string, DateTime> LastCapturedOnFront = new Dictionary<string, DateTime>();
        // ((Rework P6, A2: not before 3 days) When each base last changed hands (Invasions.Capture), by base id: no counter-landing
        // of the game master's sails for a base the player took within EnemyLandings.CounterLandingDays. Empty in an older save (none held back).
        public readonly Dictionary<string, DateTime> CapturedAt = new Dictionary<string, DateTime>();
        // When each side sank merchants of an enemy convoy (0.22: diminished rewards for sinking hostile merchants), by
        // the side that sank them, the last day's: each convoy hit within ConvoyRewardHours of another counts half again
        // (Battles.Apply, Scoring).
        public readonly Dictionary<string, List<DateTime>> ConvoysStruck = new Dictionary<string, List<DateTime>>();
        // Pairs that fought or avoided each other: no new contact between them for a while (Battles).
        public readonly List<Disengagement> Disengaged = new List<Disengagement>();
        // (Groups that broke off or retreated in a battle, each with an enemy it fought: not closed on by it, for the contact rule,
        // until Until (Battles.BrokeAwayFrom).
        // A save before: none.)
        public readonly List<BrokeAway> BrokeAway = new List<BrokeAway>();
        // ((Rework P1) Pairs that fought within Battles.AfterBattleHours: the enemy's knowledge opens no contact between them
        // again, only a real detection (Battles.CanMeet, FoughtLately).)
        public readonly List<FoughtPair> Fought = new List<FoughtPair>();
        // Our groups withdrawing from an avoided contact, and what they take up again after (0.22, Battles.Resume).
        public readonly List<Withdrawal> Withdrawals = new List<Withdrawal>();
        // ((0.26, 10d F) The groups' retreats after a battle still to be drawn as a quick slide (RetreatSlide; Game/Mirror/MapMirror takes
        // each off once drawn). Not saved: a group loaded is drawn where it is.)
        [NonSerialized] private List<RetreatSlide> _slides;
        public List<RetreatSlide> Slides => _slides ??= new List<RetreatSlide>();
        // ((Rework C3: land airfields close only in a typhoon, no launches there, both sides) Whether a field is closed by the weather
        // now (Sim/WeatherEffects.FieldClosed, set by CampaignSim; null: never), for the launch paths that ask BaseStrikes.Grounded as they
        // ask for a runway out. Not saved.)
        [NonSerialized] public Func<string, bool> WeatherClosesField;
        // The campaign's end panel has been shown (0.22: inferred from Victor before, so a battle or a load before the next
        // tick meant it never came up).
        public bool VictoryShown;
        // How many of the player's notable messages (FeedNotable) the Messages panel has shown (0.22: the unread badge
        // counted every message again after each battle or load).
        public int FeedSeen;

        // Each side's contacts on the enemy (fog of war), by side id. Filled only while the fog is on.
        public readonly Dictionary<string, SideIntel> Intel = new Dictionary<string, SideIntel>();
        // The moment the satellites' passes have been reported up to (Intel/SatelliteWatch). Default: not begun (a new game's, an older save's).
        public DateTime SatellitesReportedThrough;
        // Each group's flag has been set from its ships (Flags.Fix, once; false in an older save: set at its load).
        public bool FlagsSet;
        // The groups told to be waiting for their aircraft outside a port (Sim/CarrierAir.WaitsForRecovery).
        public readonly HashSet<int> WaitTold = new HashSet<int>();
        // Each place the weather can close ("f:" + a field's id, "d:" + a group's id): its state, and whether its closure was told (Sim/WeatherEffects).
        public readonly Dictionary<string, ClosureWatch> ClosuresWatched = new Dictionary<string, ClosureWatch>();
        // The enemy AI's memory (tasks, next planning time), by side id; sides the player commands have none.
        public readonly Dictionary<string, AI.SideAiState> AiSides = new Dictionary<string, AI.SideAiState>();
        // (Rework F1) The player's command tree: who commands each of his task forces and bases, Manual or Automatic, and his
        // commanders' memory (CommandTree). An older save's: made at load, everything Manual (Sim/CampaignSim).
        public CommandTree Command = new CommandTree();
        // ((Rework F3) The player's side's sectors as baked (Sim/SectorMap, loaded by CampaignSim; the tests set their own): the
        // command tree's fleets and sectors and what each place belongs to. Null: none (a campaign without sectors, a bake that can't be read):
        // the tree stays Theatre > task forces and bases. Not saved: the baked file is the campaign's, like the land cells.)
        [NonSerialized] public Sim.SectorMap Sectors;

        public SideIntel IntelOf(string sideId)
        {
            if (!Intel.TryGetValue(sideId, out SideIntel intel))
                Intel[sideId] = intel = new SideIntel { SideId = sideId };
            return intel;
        }

        // The mover of `id` (the first of Movers, in their order: the groups at sea, then the flights), or null. ((Perf: the
        // campaign map must never chug) Plain loops: the map's layers ask it each frame (UI/Map/HorizonLayer), and the LINQ chain over Movers
        // allocated four iterators and a closure each time.)
        public Mover Mover(int id)
        {
            foreach (TaskForce t in TaskForces)
                if (t.AtSea && t.Id == id)
                    return t;
            foreach (Flight f in Flights)
                if (f.Id == id)
                    return f;
            return null;
        }

        // ((1.0.4) A flight that may be given a mission: one in the air, or the stand-in of one still on the ground (Flight.OnGround) while that
        // flight is still pending.)
        public bool LiveFlight(Flight flight) =>
            flight != null && (flight.OnGround != null ? PendingFlights.Contains(flight.OnGround) : Flights.Contains(flight));

        // ((Perf) Movers into `into` (cleared first), in the same order, without the LINQ chain: the fog's sweep, Intel/Detection.)
        public void MoversInto(List<Mover> into)
        {
            into.Clear();
            foreach (TaskForce t in TaskForces)
                if (t.AtSea)
                    into.Add(t);
            foreach (Flight f in Flights)
                into.Add(f);
        }

        private int _nextId = 1;
        public int NextId() => _nextId++;
        // Ships are numbered apart, so adding them doesn't shift the other ids.
        private int _nextShipId = 1;
        public int NextShipId() => _nextShipId++;

        public BaseDefinition Base(string id) => Definition.Base(id);
        // The side's nation for something at a place of `nation` (a base's): that one if the side has it (a base taken
        // from the enemy doesn't), else the side's first.
        public string NationOf(string sideId, string nation)
        {
            List<string> nations = Definition.Side(sideId)?.nations ?? new List<string>();
            return nations.Contains(nation) ? nation : nations.FirstOrDefault() ?? nation;
        }
        public string OwnerOf(string baseId) => BaseOwner.TryGetValue(baseId, out string side) ? side : null;
        // A depot at work: one held by the side campaign.json gives it (0.19: Cam Ranh is a depot for red alone; taken, it
        // is none, retaken, one again).
        public bool IsDepot(BaseDefinition b) => b != null && b.depot && OwnerOf(b.id) == b.side;
        public GeoPoint Position(BaseDefinition b) => new GeoPoint(b.lat, b.lon);
        public Squadron Squadron(int id) => Squadrons.FirstOrDefault(s => s.Id == id);

        // Everything on the map that moves.
        public IEnumerable<Mover> Movers => TaskForces.Where(t => t.AtSea).Cast<Mover>().Concat(Flights);

        // A message for a side: what it is about (its category in the feed), how much it matters (feed only, a toast
        // too, or a toast that pauses the game), where it happened and which group it is about (the feed's Show).
        // Kept in the Feed (the last FeedSize), and in Messages until the game has shown it.
        // (The message itself is returned, to mark it further: SideMessage.Raid.)
        public SideMessage Tell(string sideId, string text, MessageKind kind = MessageKind.Other, MessageLevel level = MessageLevel.Notice,
                                GeoPoint? where = null, int moverId = 0)
        {
            var message = new SideMessage { SideId = sideId, Text = text, Kind = kind, Level = level, At = Now, Where = where, MoverId = moverId };
            Messages.Add(message);
            if (!IsPlayerSide(sideId))
                return message;
            Feed.Add(message);
            FeedTold++;
            if (level != MessageLevel.Routine)
                FeedNotable++;
            if (Feed.Count > FeedSize)
                Feed.RemoveRange(0, Feed.Count - FeedSize);
            return message;
        }

        // (0.25, the Admiralty outcome paper) A notice told this step, not yet shown, made routine: the feed keeps it, but no toast,
        // pause or unread count (an operation's last phase, whose operation's paper tells it). One shown already is left as it was.
        public void Quiet(SideMessage message)
        {
            if (message == null || message.Level == MessageLevel.Routine || !Messages.Contains(message))
                return;
            message.Level = MessageLevel.Routine;
            if (!IsPlayerSide(message.SideId))
                return;
            FeedNotable--;
            FeedSeen = Math.Min(FeedSeen, FeedNotable);
        }

        public const int FeedSize = 600;
        // The player's messages, oldest first (the Messages panel): the last FeedSize, and how many there have been.
        public readonly List<SideMessage> Feed = new List<SideMessage>();
        public int FeedTold;
        // How many of them were notices or alerts (the unread badge counts those).
        public int FeedNotable;
    }

    // What a message is about: its category in the Messages panel.
    internal enum MessageKind
    {
        Contact,
        Battle,
        Landing,
        Fleet,
        Air,
        Supply,
        Production,
        Admiralty,
        Economy,
        Other,
    }

    // How much a message matters: in the Messages panel only; a toast too (the game's alert); a toast that pauses the
    // game (a contact, a landing, a base lost).
    internal enum MessageLevel
    {
        Routine,
        Notice,
        Alert,
    }

    // A place's air strikes within a window (Sim/BaseStrikes): since the first, how many, their weight in all, and the share of
    // its parked aircraft they have destroyed.
    internal sealed class BaseStrikeWindow
    {
        public DateTime Since;
        public int Strikes;
        public double Weight, Killed;
        // (0.22) The share of its ships in port the window's strikes have hit, as Killed is of its aircraft.
        public double ShipsHit;
        // (Rework N5: 10 % a base a window) The share of its place's stock the window's strikes have destroyed (Sim/Lanes/DepotStrikes).
        public double StockHit;
        // (The stored defenders a window's strikes destroy (Sim/BaseStrikes.Wreck): its strikes' own warhead weight (a field hit in a battle isn't
        // one), the one roll for the rest as a chance (-1: not drawn), and how many it has called for: one window's kills by its whole weight, so splitting a strike gains nothing.)
        public double DefenderWeight;
        public double DefenderRoll = -1;
        public int DefendersCalled;
    }

    // (0.23) A stand-off strike's missiles of one weapon in flight to a base (Sim/BaseStrikes): Mover's name (the flight that let
    // them go), side, nation, position, speed (the weapon's) and route (the base); how many, where and when they were let go, and
    // the flight (its id, type and aircraft then: the strike's report). (0.23, as the enemy's flights under the fog) Sighting: the
    // player's side's contact on the enemy's salvo, kept here, not among its Contacts (Intel/Detection; null until seen; what the
    // map shows: Intel/SalvoView). Told: the player's side told it is inbound (Sim/BaseStrikes.WarnRaids).
    internal sealed class Salvo : Mover
    {
        public string Weapon;
        public int Count;
        public string BaseId;
        public DateTime LaunchedAt;
        public GeoPoint LaunchedFrom;
        public int FlightId;
        public string UnitIni;
        public int Aircraft;
        // (0.24.1, F4) The squadron of the flight that let it go (0 in an older save's), for the recap's kills (Sim/Recaps).
        public int SquadronId;
        // (0.25, Batch 10) The carrier of the flight that let it go (0: a field's, or an older save's), whose air
        // wing its kills are credited to when it has no squadron (BaseStrikes.Arrive).
        public int CarrierHullId;
        public Contact Sighting;
        public bool Told;
        // (Rework N5b) Land-attack missiles fired by a task force or submarine group (BaseStrikes.Fire): its id (0: a flight's, or an older
        // save's) and the hulls that fired them (the strike's report; UnitIni then the first's class).
        public int GroupId;
        public readonly List<int> Hulls = new List<int>();
        // ((Rework I3, round I-21) A group's salvo at a rail node (its id; BaseId null): resolved over it as a rail strike, BaseStrikes.Rail.cs.
        // Older saves have none.)
        public string RailNodeId;
        // ((Rework G7) Fired by the player's own command as it stood then (Career.Commands): a Career strike order's test, its group or carrier
        // perhaps sunk by the time it lands.)
        public bool ByHisCommand;
        // ((Rework G7) A salvo at a land site: the order it stands on (BaseId null), resolved over it by BaseStrikes.Sites.cs. 0: a base's or a rail node's.)
        public int SiteOrderId;
    }

    // (What a stored defender is, in its standing order: batteries first (AntiShip, CoastalGun: the anti-ship fire, what a
    // coastal missile site struck silences), then SAM sites, anti-aircraft guns, radars.)
    internal enum DefenderKind
    {
        AntiShip,
        CoastalGun,
        Sam,
        AaGun,
        Radar,
    }

    // (One stored land unit of a place: its own id (a battle's BattleUnit.DefenderId), its unit, what it is, the side it stands for (the holder
    // of the place's main base), whether it was bought (the Defences tab's START or BOUGHT). A Hawk battery is one of these: its launcher's unit, its companions come with it
    // in a battle (Invasions.Companions).)
    internal sealed class BaseDefender
    {
        public int Id;
        public string SideId;
        public string UnitIni;
        public DefenderKind Kind;
        public bool Bought;

        public bool IsBattery => Kind == DefenderKind.AntiShip || Kind == DefenderKind.CoastalGun;
    }

    // A base's land unit destroyed in a battle (Sim/Invasions): its base and type, back once Until is past.
    internal sealed class LandUnitLoss
    {
        public string BaseId;
        public string UnitIni;
        public DateTime Until;
    }

    // (0.26, auto-resolve step 3) Missiles a base's coastal batteries of one type fired and haven't reloaded (Sim/Invasions): the base
    // whose defences they stand in (BattleUnit.BaseId; matched by its place, Invasions.Place), its holder then, the battery type and the
    // missile (its file's, WeaponExchange.BatteryMissiles), the rounds missing over all its batteries of that type, when they reload (a
    // day after the last firing, Invasions.BatteryReloadHours) and whether its holder was told they can't (once a shortage).
    internal sealed class BatteryReload
    {
        public string BaseId;
        public string SideId;
        public string UnitIni;
        public string Ammo;
        public int Spent;
        public DateTime Due;
        public bool Told;
    }

    // A landing ship of the player's whose battalions took a base (Sim/Invasions.Capture): ashore at it until Until.
    internal sealed class Consolidation
    {
        public int ShipId;
        public string BaseId;
        public DateTime Until;
    }

    // (Rework I4) A landing ship's battalions after a battle ashore: those left, each at its strength (0-1, in its lift's order); the lift's
    // others are gone. In a friendly port since InPortSince (default: not there) it is made up again (Sim/Invasions.Ashore.cs, RefillWorn).
    internal sealed class WornLift
    {
        public int ShipId;
        public readonly List<double> Strengths = new List<double>();
        public DateTime InPortSince;
    }

    // A group that sortied to defend its base against a landing (Sim/Invasions): it stays at sea off the port until the landing
    // (LandingId) is gone, then goes back in.
    internal sealed class BaseDefence
    {
        public string BaseId;
        public int LandingId;
    }

    // (A landing's wait between its approach's contact and the battle ashore (CampaignState.AshoreWaits): when its
    // battalions go ashore at the earliest; Over once that time has come and both sides are told.
    internal sealed class AshoreWait
    {
        public DateTime At;
        public bool Over;
    }

    // A day's income paid to a side.
    internal sealed class IncomeRecord
    {
        public DateTime Day;
        public string SideId;
        public int Amount;
    }

    internal sealed class SideMessage
    {
        [NonSerialized] internal long SharedSequence;
        public string SideId;
        public string Text;
        public MessageKind Kind;
        public MessageLevel Level;
        public DateTime At;
        public GeoPoint? Where;
        public int MoverId;
        // (0.22: a separate raid pause option) A Raid inbound alert (Sim/BaseStrikes.WarnRaids):
        // it pauses by its own box, not by the alerts' (PauseChoices). False in older saves.
        public bool Raid;
        // (0.22.1, a player: "alerts on flight ready on the airbases") A flight's news, armed at a base and waiting to launch, or
        // airborne by itself and holding over its field (Sim/AirOperations): a toast that never pauses (a small
        // pop-up). False in older saves.
        public bool FlightReady;
        // ((Rework F2b: with a link to change the reserve) A base commander's notice: its Show opens that base's screen at its
        // Command tab (UI/CampaignUI.ShowMessage). Null for any other; in older saves.
        public string BaseId;
        // ((Rework Q1.1) The battle whose report this message tells (Engagement.Id = BattleReport.EngagementId: the battle's losses line and its
        // outcome line, Battles): the MESSAGES window's "Read the battle report" opens it while it is kept. 0 for any other; in older saves.)
        public int Engagement;
        // ((Rework Q1.1) The post that sends it when a commander of ours speaks (a base's or a task force's commander: its name as
        // told), for the FM line of its naval message (Sim/MessageLog.PaperOf); null for the headquarters' own news; in older saves.)
        public string From;
        // ((Rework P7, package D: an alert line and the Intelligence screen) An enemy warning (a graded report of a peak or a landing,
        // Intel/IntelWarnings): an alert that pauses by his Alerts box (PauseChoices), never taken as a contact (LastStops.PausedFor), its own
        // kind in the Last stops and its own PAUSED line. False for every other message and in older saves.
        public bool IntelWarning;
        // ((P7, package D) The graded report this message tells (IntelReport.Id): a warning's FLASH line reads its grade and source from it, and
        // the Messages window will open it. 0 for any other; in older saves.)
        public int IntelReport;
        // (Rework E2) The fast-forward stop this news is (Sim/FastForward: our base attacked, a raid inbound, lane traffic attacked,
        // fuel low, a delivery, a base lost, our landing ashore or beaten), marked where it is told; None for any other. Read only while a
        // fast-forward runs, so not saved.
        [NonSerialized] public FastForwardStop Stop;
        // ((Rework H4) A stop that is good news for its side (our troops took a city, a front won): the "While you were away"
        // report shows it green, Sim/AwayReport.)
        [NonSerialized] public bool Gain;

        // ((Rework Q1.1) Marked as telling that battle's report where it is told: _state.Tell(...).Reports(engagement.Id).)
        public SideMessage Reports(int engagementId)
        {
            Engagement = engagementId;
            return this;
        }

        // ((Rework Q1.1) Marked as sent by that post where its commander tells it: _state.Tell(...).Sent(group.Name).)
        public SideMessage Sent(string post)
        {
            From = post;
            return this;
        }

        // Marked as that stop where it is told: _state.Tell(...).Stops(FastForwardStop.BaseAttacked).
        public SideMessage Stops(FastForwardStop stop, bool gain = false)
        {
            Stop = stop;
            Gain = gain;
            return this;
        }
    }

    // Whether a message of the player's, shown as the game's alert, pauses the game, by the boxes ticked in the Options
    // (Game/Session/ModOptions holds and saves them; the rule is here, to be tested). Contacts and merges stop the clock anyway
    // (Sim/CampaignSim.ClockStopped); routine messages never come here. A contact message pauses only as an alert, one waiting
    // for the player (0.22: a group that broke away by itself under Avoid contact, a notice, paused the game every time). A
    // Raid inbound alert pauses by Raids alone (0.22: a separate raid pause option).
    internal sealed class PauseChoices
    {
        public bool Alerts = true, Raids = true, Admiralty = true, Battles, Supply, Fleet, Air;

        public bool Pauses(SideMessage message)
        {
            // (0.22.1) A flight armed or airborne: a toast only, whatever the boxes.
            if (message.FlightReady)
                return false;
            // ((Rework P7, package D, my call told to him: "it pauses by his Alerts setting") An enemy warning by the Alerts box alone, a peak's
            // (kind Contact) too: it is no contact waiting for him.)
            if (message.IntelWarning && message.Level == MessageLevel.Alert)
                return Alerts;
            if (message.Level == MessageLevel.Alert)
                return message.Kind == MessageKind.Contact || (message.Raid ? Raids : Alerts);
            if (message.Level != MessageLevel.Notice)
                return false;
            return message.Kind switch
            {
                MessageKind.Admiralty => Admiralty,
                MessageKind.Battle => Battles,
                MessageKind.Supply => Supply,
                // (New ships and aircraft delivered are fleet news too, 0.22: the box said "new ships" and never paused for them.)
                MessageKind.Fleet or MessageKind.Production => Fleet,
                MessageKind.Air => Air,
                _ => false,
            };
        }
    }

    internal sealed class RoutePoint
    {
        public GeoPoint Point;
        // Placed by the player (shown with a marker and arrival time); otherwise an automatic turn
        // point of the sea route.
        public bool IsWaypoint;
        // (Sim/Rebases) A rebasing flight's stop-over: it halts here (Movement.Advance). False in an older save.
        public bool Stop;
    }

    internal abstract class Mover
    {
        public int Id;
        public string Name;
        public string SideId;
        // Game nation (flag), from the unit's home base.
        public string Nation;
        public GeoPoint Position;
        public double SpeedKnots;
        public readonly List<RoutePoint> Route = new List<RoutePoint>();
        // The player's standing orders for it (Sim/Missions): a task force's at sea, a flight's in the air (0.19.1).
        public GroupMission Mission;
    }

    internal sealed class TaskForce : Mover
    {
        // ((Rework G6) Air cover asked of the bases until then (Admiralty.AskAirCover; AI/BaseCommand.Support flies it even with no
        // threat known). Default: none.)
        public DateTime AirCoverUntil;
        public readonly List<Hull> Ships = new List<Hull>();
        // Base it is in, or null at sea.
        public string PortId;
        // Port it enters when its route ends there.
        public string DestinationPortId;
        // (0.25) Where the order into that port was given (the point Orders.SetCourse snapped onto the port):
        // a waypoint added after it (Orders.AddWaypoint) makes it a waypoint at sea there again. Null with no port, or in an older save
        // (the port's own position then).
        public GeoPoint? DestinationPortOrderedAt;
        public bool AtSea => PortId == null;
        // Lowest fuel level already reported (warnings at sea), and what its port was found short of (so each
        // is told once per stay).
        public double FuelWarned = 1;
        public readonly HashSet<string> ShortagesReported = new HashSet<string>();
        // Its formation: each escort's station on the leader (the first ship), by hull id (Sim/Formations).
        public readonly Dictionary<int, Station> Stations = new Dictionary<int, Station>();
        // When it came into its port (supply starts once it is berthed), and when it last sailed (default: at sea since
        // the campaign began).
        public DateTime InPortSince, SailedAt;
        // (0.22, R3) Sailing out of its port to the egress (Orders.Sortie): at the egress (LeavingPortAt), in open water, it moves on
        // only from then (CampaignSim's movement); moved from there by anything else (a battle's result, a test), it is no longer
        // leaving. Default (older saves, groups at sea from the start): not leaving port.
        public DateTime LeavingPortUntil;
        public GeoPoint? LeavingPortAt;

        public bool LeavingPort(DateTime at) => LeavingPortUntil > at && LeavingPortAt is GeoPoint egress && GeoPoint.DistanceNm(Position, egress) < 0.01;
        // The port it last sailed from (0.22, Orders.Sortie; a force at sea at the start: its campaign.json base): its front
        // for the AI (AiFronts.North(state, group): the port it sailed from, not where it is; a landing ship goes by its own
        // home, Hull.HomeId, when known). Null in an older save until it next sails: then where it is.
        public string SailedFrom;
        // A supply convoy: merchants carrying fuel and weapons from a depot to a base (null for warships).
        public Convoy Convoy;
        // When it fights (its standing orders: Mover.Mission).
        public Rules Rules;
        // ((Rework O2) Its EMCON: the side's default (CampaignState.EmconDefault), Off or Full (Intel/Emcon.Of). An AI group's is
        // stored but unused until package P (the AI side radiates). Default in an older save.)
        public EmconSetting Emcon;
        // ((1.0.4 contact rings, S1: "saved with the group; a save without it reads as the navy's setting") Its contact ring, Far, Medium or
        // Close, as the player set it in its MISSION panel (Battles.SetRing); null: its navy's (Sim/ContactRings.NavySetting), every AI group's
        // and his own until he sets one, and every group of a save from before.
        public ContactRing? Ring;
        // (Rework B1: a group keeps its template id) The AI's group template it was formed on (campaign.json "groupTemplates":
        // AI/GroupTemplates), the size drawn for it in the template's range and whether it was drawn one odd ship (about 1 in 5). Null, 0,
        // false: none yet (a player's group, a group of a campaign without templates, a group in an older save: the AI gives it the
        // template its ships match best at its next look, keeping its name; its size then drawn from its id).
        public string TemplateId;
        public int TemplateSize;
        public bool TemplateOdd;
        // (Rework A) Sailing at its real speed on the map, not MapScale.ShipFactor times it: a carrier's group while one of
        // its own flights coming home to it is slower than 1.5x her map speed (Sim.CarrierAir.PaceRecovery, set each step before anything
        // moves). Not saved: worked out again in the first step after a load.
        [NonSerialized] public bool AtRealSpeed;
        // (Rework C3) The weather's speed cap where it is (real knots: its slowest member's for the sea state there, Sim/WeatherRules;
        // 0: none) and that sea state, set each step before anything moves (Sim/WeatherEffects.UpdateCaps); Movement.SpeedOf holds it to the
        // cap. Not saved: worked out again in the first step after a load.
        [NonSerialized] public double WeatherKnots;
        [NonSerialized] public int WeatherSeaState;
        // The sea state last read where it sailed, and the hour and the place it was read (WeatherEffects.UpdateCaps: read again once the hour
        // turns or it has sailed CapSlackNm). Saved: read again at a load, it may fall in another band and the group sail on at another speed.
        // Older saves have none: read in the first step.
        public DateTime WeatherReadHour;
        public GeoPoint WeatherReadAt;
        public int WeatherReadSea;
        // (Rework C3: patrol craft don't sail from port at SS7+; an order to sail waits, with a message for the player) The player's
        // order to sail given while the sea outside its port was too rough for its patrol craft: carried out once it goes down
        // (Sim/WeatherEffects; Orders.SortieWhenCalm). False in an older save.
        public bool SailWhenCalm;
        // ((Rework P5, A3: a battle with nothing on the map) The game master's surprise submarine: a group that lives only inside its one
        // contact (AI/HiddenSubs: made at the Contacts step, gone after its battle). No Avoid for a contact holding one (Battles.HiddenSub). False
        // in an older save.)
        public bool HiddenSub;
        // ((1.0.1 rq-speed) The game's telegraph step the player set for it in DETAILS › Overview: its slowest ship's knots
        // for that step (Logistics.SpeedOf), Full burning more fuel a mile (Logistics.BurnFactor). Only while the player runs it: a
        // group passing to a commander or out of his command sails at Standard again (Logistics.KeepSpeedSteps). Standard in an older save.)
        // ((1.0.1: no flank speed on the campaign map) Half, Standard or Full; a group saved at Flank loads at Full
        // (CampaignSave.OlderSpeedSteps).)
        public SpeedStep Telegraph;
    }

    // ((1.0.1 rq-speed) A task force's telegraph step on the map: Standard first, the default (today's speed, an older save's).
    // ((1.0.1: no flank speed on the campaign map) No Flank on the map; battles keep the game's own telegraph.)
    internal enum SpeedStep
    {
        Standard,
        Half,
        Full,
    }

    // When a group of ours fights (Sim/Battles.Detect, Sim/Missions): any enemy; or none: it tries to break away from any contact by itself
    // (Avoid) and asks only if that fails.
    // ((1.0.4: the who-to-engage options of the mission panel are obsolete with no convoys in the old sense; two rules
    // kept) Warships only (1: it let enemy convoys pass) and Convoys only (3, 0.24.1: it hunted and fought enemy
    // convoys alone) are gone: with the supply lanes no enemy supply convoy sails the map, only a troop convoy did either rule still act on.
    // A save's group under one of them is read as what it did against everything else: Warships only as Engage all, Convoys only as Avoid
    // contact (CampaignSave.OlderRules). Avoid contact keeps its number.
    internal enum Rules
    {
        EngageAll = 0,
        AvoidContact = 2,
    }

    internal enum MissionKind
    {
        // Round an area, again and again.
        Patrol,
        // Round an area, closing with any enemy group found in or near it.
        Hunt,
        // With a convoy of ours, to its destination.
        Escort,
        // A flight's (0.19.1): fighters orbiting a point (combat air patrol); orbiting over one of our groups at sea,
        // following it (Cover, TargetId); round an area, searching it (patrol and ASW aircraft). Until bingo fuel or its
        // weapons spent: then home, not relieved (the player sends another flight).
        Cap,
        Cover,
        Search,
        // A task force's (0.20: the right-click menu on another of our groups at sea): keeping Missions.FollowNm
        // astern of it (Follow); sailing to meet it (Rendezvous); sailing to meet it, then sorting their ships out
        // (Join: CampaignState.PendingMerge). TargetId: the other group.
        Follow,
        Rendezvous,
        Join,
        // A task force's (0.20): taking an enemy port from the sea (BaseId): within Invasions.InvadeNm of it for
        // InvadeHours (HoldSince).
        Invade,
        // A flight's (0.22: airfield strike, both sides, air bases and ports): flying at an enemy base (BaseId) with a
        // strike loadout; over it, the strike is resolved (Sim/BaseStrikes), then home.
        StrikeBase,
        // A task force's with replenishment ships (0.22: replenishment ships give to fleets at sea like merge/follow):
        // keeping alongside another of our groups (TargetId) and giving it what its ships lack from their loads (Sim/Replenishment,
        // Logistics.ReplenishAtSea); then holding.
        Replenish,
        // A tanker flight's (0.22 R5: the KC-10 works the same way as the supply ships but only refuels aircraft):
        // flying to another flight of ours (TargetId) and, alongside, filling its tanks from its load (Sim/Tankers); then holding
        // (home once its load is given). TankerStation: orbiting a point (as Cap), filling any flight of ours that passes within
        // Tankers.ServeNm of it.
        Refuel,
        TankerStation,
        // (Rework N4) A task force's: on station on one of its side's lane segments (SegmentId), back
        // and forth along it; while it is in the segment's corridor the segment counts it as a Cover lane order (Sim/Lanes: it cancels up to
        // Lanes.CoverCancels of the threat there, felt over about a day through the quality's drift). A patrol aircraft covers a lane with a
        // Search round the segment's middle carrying the SegmentId (Missions.CoverLane). Over when the group leaves (a course, another
        // mission, port).
        CoverLane,
        // (Rework F1: three missions with no order behind them are added in F1) A task force's: ReturnToPort, into one
        // of our ports (BaseId; Point its position), the nearest that can make good what it lacks or the one picked, over once in;
        // CoverLanding, screening one of our landing groups (TargetId) StationNm ahead of it to its beach, over once its landing is over;
        // GuardBase, holding within Missions.GuardNm of one of our bases (BaseId; Point the water off it) and closing with what comes within
        // that by its rules of engagement, until given other orders or the base is lost.
        ReturnToPort,
        CoverLanding,
        GuardBase,
        // (Rework I3: junctions and depots are strike targets for both sides' air and missiles) A flight's: flying at an
        // enemy rail node (RailNodeId; Point its place) with a strike loadout; over it (or within its stand-off missiles' release), the strike
        // is resolved (Sim/BaseStrikes.Rail.cs: the node cut 24-48 h), then home.
        StrikeRail,
        // ((Rework I5: the player picks a beach by right-clicking an enemy coastal cell with a landing group selected) A
        // landing group's: sailing to the beach of a land cell (CellId; Point the beach, its coast's land) and, within Invasions.BeachNm of it,
        // the battle for it (Sim/Invasions.Beach.cs) or, at one of our beachheads, a reinforcement; then unloading over the beach for
        // Invasions.BeachUnloadHours (HoldSince: since when; Sim/Fronts/FrontOutcomes.Beachheads), over once done.
        LandBeach,
        // ((Rework G7, the eleven land sites) A flight's: flying at a land site (SiteOrderId, the order it stands on; Point its place) with a strike
        // loadout; over it (or within its stand-off missiles' release) the strike is resolved (Sim/BaseStrikes.Sites.cs), then home. Over when the order is.)
        StrikeSite,
        // ((Rework G10) A flight's, launched by itself for a squadron on a front (Flight.FrontSupportId, Sim/FrontSupports): flying to the fought line of a land front (FrontId; Point
        // the place over it) and, over it, bombing for FrontSupports.StayMinutes (HoldSince: since when), then home. Given in AIR OPS only.)
        FrontSupport,
        // ((1.0.3, C4: a temporary supply port, part of the order system) A task force's with landing or supply ships,
        // the player's only: sailing off the coast of one of our cut-off land cells (CellId; Point its beach) and, within Invasions.BeachNm of
        // it, unloading there Invasions.HarbourUnloadHours (HoldSince: since when); then the supply harbour is set up (its record in
        // FrontState.Beachheads, Harbour) and the mission is over (Sim/Invasions.Harbour.cs, FrontOutcomes.Beachheads).
        SupplyHarbour,
    }

    // Two groups of the player's met at sea to sort their ships out: the one that sailed to join (FromId) and the one it
    // joined (IntoId), which takes them all on "merge all", keeping its name and orders.
    internal sealed class PendingMerge
    {
        public int FromId;
        public int IntoId;
    }

    // A standing order for one of our task forces or flights (Sim/Missions): the area's centre (Patrol, Hunt, Cap, Search)
    // or the convoy or group (Escort, Cover: TargetId); the enemy group it is closing with (Hunt, TargetId) and where it last aimed.
    internal sealed class GroupMission
    {
        public MissionKind Kind;
        public GeoPoint Point;
        // Patrol, Hunt, Search: the box's half side (nm), as chosen in the MISSION panel (0.18.2); 0 in an older save:
        // Missions.AreaNm.
        public double AreaNm;
        // (0.24: custom patrol routes) Patrol, Hunt, Cap, Search: the corners of an area the player drew (3 to 12, in order
        // round it, longitudes continuous); the round goes corner to corner round them. Point is then its centre and AreaNm the half
        // side of a square of its size (Missions.Drawn, Redraw). Null: the square round Point (an older save).
        public List<GeoPoint> Area;
        public int TargetId;
        // Escort: the leg of the convoy's it sails with (0.19: convoys sail home after unloading; the escort ends there).
        public ConvoyPhase Leg;
        public GeoPoint? AimedAt;
        // When it last aimed (0.22: a moving aim is plotted again at most every Missions.ReplanMinutes).
        public DateTime AimedTime;
        // Escort, Follow, while the other sails on: the pace that keeps it on station (Missions.Pace; 0: its own speed;
        // Movement.SpeedOf). 0.22: it sprinted to its station, stopped and waited there, and sprinted again.
        public double PaceKnots;
        // Invade: the port to take, and since when the group is within reach of it (null: not there now).
        public string BaseId;
        public DateTime? HoldSince;
        // ((Rework I5) LandBeach: the land cell whose beach it lands on (LandCell.Id). Older saves have none.)
        public string CellId;
        // ((Rework I3) StrikeRail: the rail node struck (LandRail's id). Older saves have none.)
        public string RailNodeId;
        // ((Rework G7) StrikeSite: the order the land site stands on (AdmiraltyOrder.Id). 0: any other mission.)
        public int SiteOrderId;
        // ((Rework G10) FrontSupport: the land front it flies to (LandFronts' key). Null: any other mission.)
        public string FrontId;
        // (0.22 R5) Refuel: its player told the tanker can't catch the other (Sim/Missions.Intercept), once an order.
        public bool CantCatchTold;
        // Refuel: the other has turned to meet the tanker under this order (at the order, or once free of its own mission).
        public bool MeetingStarted;
        // (0.23) Refuel: sent to a flight short of fuel for any field after a battle (Missions.TankerAfterBattle); the other such
        // flights it refuels after it, in turn (their ids; none in an older save).
        public bool AfterBattle;
        public readonly List<int> Then = new List<int>();
        // Hunt: enemy groups gone to and not found there, not chased again until then.
        public readonly List<(int MoverId, DateTime Until)> Searched = new List<(int, DateTime)>();
        // (0.24) A flight's Cap, Cover or Search kept relieved: its station (CampaignState.ReliefStations, Sim/Reliefs); 0: none. The
        // flight on station and its relief both carry it; another order replaces the mission and so ends the station.
        public int StationId;
        // (Rework N4) CoverLane, or a patrol aircraft's Search covering a lane: the lane segment covered (LaneSegment.Id; null: none, an
        // older save's). Moved with its water when the network is drawn again (Sim/Lanes.Rebuild).
        public string SegmentId;
    }

    // A supply convoy (Sim/Supply, Sim/SupplyFleet): of its depot (FromBaseId, its home). ((Rework N2) A named convoy only: the routine
    // ones are retired for the supply lanes.) Formed in port there (InPort), it sails for a base (Outbound, ToBaseId) with its cargo,
    // unloads (what arrives is the cargo less the share of the merchants sunk on the way), sails home (Returning) and stands down there.
    // `Ships`: its merchants at full strength; `EscortId`: the frigate sailing with it (0: none); `Number`: its name ("Convoy 12");
    // `RefitDue`: (before rework N2) in port short of merchants, when the next one joined: an older save's, kept as read, unused (the
    // standing fleets are gone); `PoolT`: (rework N2) the merchant tonnage it took out of its side's pool when formed, given back as it stands
    // down, less its merchants' share sunk (Sim/SupplyFleet.Dissolve; none in an older save's convoys: LaneFlow.Start counts them).
    internal sealed class Convoy
    {
        public string FromBaseId, ToBaseId;
        public readonly BaseStock Cargo = new BaseStock();
        public int Ships;
        public int EscortId;
        public ConvoyPhase Phase;
        public int Number;
        public DateTime RefitDue;
        public double PoolT;
        // Held where it is by the player (Sim/Supply.Hold) until sent on (Resume, Reroute).
        public bool Holding;
        // (0.25) No depot of its side left: on its way to (ToBaseId), or in, a port of its side, where it waits until one is
        // theirs again (Sim/SupplyFleet.Wait); Phase Returning, FromBaseId the depot it last had.
        public bool Waiting;
        // (Rework N3) Not a convoy of the campaign: a lane's traffic put into one battle (Sim/Lanes/LaneTraffic), the key of its lane. Its
        // group is no campaign unit (never in CampaignState.TaskForces) and is gone after the battle; its merchants lost cost no war will.
        [NonSerialized] public string LaneKey;
        // ((Rework P8, package R2) A troop convoy (AI/TroopConvoys): the land war's reinforcement entry it carries a division of
        // (FrontReinforcementDefinition.name; its record in FrontState.Reinforcements), no cargo, no merchant tonnage. Null: a supply convoy, and
        // every convoy of an older save.)
        public string PoolName;
        public bool Troops => PoolName != null;

        // The convoy's merchants still afloat (its ships but the escort).
        public IEnumerable<Hull> Merchants(TaskForce convoy) => convoy.Ships.Where(s => s.Id != EscortId);

        // The share of its merchants still afloat.
        public double Surviving(TaskForce convoy) => Ships == 0 ? 0 : (double)Merchants(convoy).Count() / Ships;
    }

    // Outbound first: an older save's convoys are all on their way out.
    internal enum ConvoyPhase
    {
        Outbound,
        Returning,
        InPort,
    }

    // Where an escort keeps station on its leader: nm to starboard (negative: to port) and ahead (negative:
    // astern) of the leader's course.
    internal struct Station
    {
        public double Right, Ahead;
    }

    // One ship (a hull): its type, which named ship of its class it is, and what it has aboard.
    internal sealed class Hull
    {
        public int Id;
        // ((Rework G6: a possible extra temporary reinforcement for an order or operation) Lent by his superior for that order or
        // operation (its id): she goes back when it ends (Admiralty.LoansBack). 0: not lent.)
        public int LoanedFor;
        public string UnitIni;
        // The game's variant (hull) it sails as in battle, and its name; null variant: any of the class.
        public string Variant;
        public string Name;
        // Named in campaign.json with a name its class has no hull of (USS Midway, a Kitty Hawk-class hull): shown in battle
        // under that name (MissionWriter: NameOverride).
        public bool Renamed;
        // (Atlantic 1972) The flag it flies when not its class's: its campaign.json force's "nation" (a stand-in hull for an ally's class
        // the game lacks: HMS Ashanti on an Alvand hull, "UK"); null: its class's (Sim/Flags.OfShip).
        public string Nation;

        // A ship's short name: its name without the hull number ("Midway CV-41": "Midway").
        public static string ShortName(string name)
        {
            string[] words = (name ?? "").Split(' ');
            string last = words[words.Length - 1];
            return words.Length > 1 && last.Contains('-') && last.Any(char.IsDigit) ? string.Join(" ", words.Take(words.Length - 1)) : name;
        }
        // Fraction of its bunkers (nuclear ships stay at 1).
        public double Fuel = 1;
        // The loadout it was built with (chosen when ordered); null: its class's default (ShipSpec.DefaultLoadout).
        public string Loadout;
        // Rounds aboard by ammunition; the full load is its loadout's with its fit (Logistics.FullLoad).
        public readonly Dictionary<string, int> Ammo = new Dictionary<string, int>();
        // Battle damage kept until repaired in port: the share of what it could take (0 whole, 1 sunk; Logistics).
        public double Damage;
        // Its home (0.22): the base campaign.json starts it at, or the yard that built it; a landing ship's front is its home's
        // (AiFronts.North). Null in an older save: its group's.
        public string HomeId;
        // (0.22: lost aircraft on carriers persist; aircraft on carriers are not the same as individual planes on
        // airbases, they draw ordnance from the carrier's magazine) A carrier's air wing as it is now (Sim/CarrierWings): its
        // aircraft by type and the magazine they arm from. Null while whole: a carrier never in a battle, or in an older save,
        // has its full wing and a full magazine.
        public CarrierWing Wing;
        // (0.24: carrier flight on map) The aircraft it launched in the last hour (the deck cycle: Sim/CarrierAir.CycleOf) and
        // those landed aboard still cooling down (not launchable until then). Kept on the hull, not on its wing: a wing whole again is
        // forgotten (CarrierWings.Tidy). Empty for any ship that never launched.
        public readonly List<DeckLaunch> Launches = new List<DeckLaunch>();
        public readonly List<DeckRecovery> Recovering = new List<DeckRecovery>();
        // (0.22: replenishment ships, fuel + ammo, player only) A replenishment ship's load (Sim/Replenishment): fuel
        // (ShipFuelT) and rounds by supply class, taken from its base's stock in port and given to another of our groups at
        // sea. Null for any other ship (and for one that has loaded nothing yet).
        public BaseStock Cargo;
        // (0.22 R4) Its player told it can't load where it is in port (Sim/Logistics, Replenishment.Waiting): that port and why,
        // so it is told once a visit (again if the reason changes; cleared as it sails: Orders.Sortie).
        public string CargoWaitTold;
        // (0.25, Battle AI overhaul, package I: plus veterans) The battles it has fought (Battles.ApplyResult: each one
        // played or auto-resolved it was deployed in and came out of afloat), its crew's experience (Sim/CrewSkills: a step up at 3, another
        // at 8). 0 in an older save (the field missing: the class's default), as for a new hull: its navy's baseline.
        public int Battles;
        // ((Sim/Refits) In refit in port at a fleet base: the loadout going in (the game's own name, always a literal; null: not in refit), the hours of
        // work left (hours, not a date: a struck dock only stops the count), when it was ordered (24 h to cancel) and the points paid. The old Loadout and Ammo stand until it is done.
        // RefitDockTold: its player told the dry dock stopped the work, once a strike. RefitPort: the base it was ordered at, where the work goes on if a landing brings the ship out to fight.)
        // Saved even after the work ends. Older campaigns begin at generation zero.
        public long RefitGeneration;
        public string RefitTo;
        public string RefitPort;
        public double RefitHoursLeft;
        public DateTime RefitOrdered;
        public int RefitPaid;
        public bool RefitDockTold;
        // ((Custom weapons, CS-rules R1, R6, R9) Her fit (Data/ShipFit, Sim/Fits): what she carries when full in her pools; null: the standard one of her
        // loadout (every ship the AI, Theatre Commander's start or a request brings; null in an older save). In refit, RefitFit is the fit going in (null:
        // the standard one of RefitTo), RefitHeld the rounds taken out of the port's stock at the order and held for her, by weapon (null: none), and
        // RefitHoursTotal the work's hours as ordered (the panel's progress); RefitPaid is below zero when she was paid at the order. All null or 0 in an
        // older save.)
        public ShipFit Fit;
        public ShipFit RefitFit;
        public Dictionary<string, int> RefitHeld;
        public double RefitHoursTotal;
        // ((Rework P2: groups the cast added leave first) Brought by the game master (AI/Cast), not the campaign's start: its
        // group leaves before the others (Rhythm.Leave), and the stores it raised its base's target by go with it (Cast.RemoveQuietly). False for
        // every other ship, and in a save from before.
        public bool CastAdded;
    }

    // A carrier's air wing (Sim/CarrierWings): its aircraft aboard by type (a type not listed: as many as its full wing has),
    // and its magazine for them as the game's flight deck counts it: ammunition points, and the accountable rounds
    // (Phoenix, Harpoon, air-dropped torpedoes) by category (one not listed: full).
    internal sealed class CarrierWing
    {
        public readonly Dictionary<string, int> Aircraft = new Dictionary<string, int>();
        public double Points;
        public readonly Dictionary<string, int> Stores = new Dictionary<string, int>();
    }

    // (0.24) `Count` aircraft launched from a carrier's deck at `At` (the deck cycle counts the last hour's); and `Count` aircraft of
    // `Type` landed aboard, launchable again from `Until` (their loadout's cool-down).
    internal sealed class DeckLaunch
    {
        public DateTime At;
        public int Count;
    }

    internal sealed class DeckRecovery
    {
        public string Type;
        public int Count;
        public DateTime Until;
    }

    // What a battle took from a carrier's magazine (Sim/CarrierWings): ammunition points and accountable rounds by category.
    internal sealed class WingDraw
    {
        public double Points;
        public readonly Dictionary<string, int> Stores = new Dictionary<string, int>();

        public void Add(double points, IReadOnlyDictionary<string, int> stores)
        {
            Points += points;
            foreach (var store in stores ?? new Dictionary<string, int>())
                Stores[store.Key] = (Stores.TryGetValue(store.Key, out int n) ? n : 0) + store.Value;
        }

        public void Add(WingDraw other)
        {
            if (other != null)
                Add(other.Points, other.Stores);
        }
    }

    // A landing force (Sim/Invasions): a battalion of its side, ashore at a base (BaseId) or embarked in an assault ship
    // (ShipId, a hull's id; 0 ashore). Its strength falls with losses; below MinStrength it is gone.
    internal sealed class GroundUnit
    {
        public int Id;
        public string Name;
        public string SideId;
        public string Nation;
        public string TemplateId;
        public double Strength, MaxStrength;
        public string BaseId;
        public int ShipId;

        public bool Embarked => ShipId != 0;
    }

    // How urgently a base is resupplied (Sim/Supply): how low it may run before a convoy sails, and who goes first.
    internal enum SupplyPriority
    {
        Low,
        Medium,
        High,
    }

    // What a base holds for its ships and aircraft: rounds by supply class (Data/SupplyClass), ship fuel and aviation fuel (t).
    internal sealed class BaseStock
    {
        public string BaseId;
        public readonly Dictionary<string, int> Ammo = new Dictionary<string, int>();
        public double ShipFuelT;
        public double JetFuelT;

        public int AmmoOf(string ammo) => Ammo.TryGetValue(ammo, out int n) ? n : 0;

        // (Never below nothing, 0.22: each caller kept to what there was, and a slip left a stock negative, to drain what came
        // in next. StateInvariants checks it.)
        public void Add(string ammo, int count)
        {
            if (count != 0)
                Ammo[ammo] = Math.Max(0, AmmoOf(ammo) + count);
        }

        // Everything in `other` added (times `share`, rounded down for weapons).
        public void Add(BaseStock other, double share = 1)
        {
            foreach (var entry in other.Ammo)
                Add(entry.Key, (int)Math.Floor(entry.Value * share));
            ShipFuelT = Math.Max(0, ShipFuelT + other.ShipFuelT * share);
            JetFuelT = Math.Max(0, JetFuelT + other.JetFuelT * share);
        }

        public BaseStock Copy(string baseId = null)
        {
            var copy = new BaseStock { BaseId = baseId ?? BaseId };
            copy.Add(this);
            return copy;
        }

        public bool IsEmpty => ShipFuelT < 1 && JetFuelT < 1 && Ammo.Values.All(n => n <= 0);

        public void Clear()
        {
            Ammo.Clear();
            ShipFuelT = JetFuelT = 0;
        }
    }

    // A ship or aircraft on order (Sim/Shipyards): paid when ordered; a ship waits for a free slot at the depots
    // (Started), then takes its days. Once ready it waits for the player to choose the depot it joins at (BaseId,
    // set on delivery).
    internal sealed class BuildOrder
    {
        public int Id;
        public string SideId;
        public string UnitIni;
        public string BaseId;
        public bool Aircraft;
        // A landing force (UnitIni: its template id).
        public bool Ground;
        // A ship: the loadout it is built with (null: its class's default); the nation it is ordered for (a landing
        // ship's troops are of that nation).
        public string Loadout;
        // ((Custom weapons, CS-rules R5) A ship: the fit she is built with (null: the standard one of her loadout; null in an older save).
        public ShipFit Fit;
        // ((1.0.3, B6: the player sets the air wing at purchase, not delivery) A carrier of the
        // player's: the fixed-wing aircraft of her wing bought with her, by type (empty: none; paid in Cost), aboard when she is commissioned
        // (Shipyards.DeliverShip, CarrierWings.JoinWith). Null: any other order, and a carrier ordered in an older save (she joins with
        // CarrierWings.NewShare of her wing, as she was paid for).
        public Dictionary<string, int> Wing;
        public string Nation;
        // (0.24.3) The yard the player picked for a ship of a class with a choice (campaign.json "yardChoices"); null: its nation's.
        public string YardId;
        // ((Rework F3b-2: requisitions arrive at the fleet the player picks) The player's fleet it is ordered for (campaign.json fleet
        // id): it joins at that fleet's base (ships) or airfield (aircraft) as they stand on delivery (SupplyChain.JoinOf), YardId only where it
        // would have joined when ordered. Null: an older save's order, or a campaign without the chain (YardId's rule).
        public string FleetId;
        // (0.24.3) The squadron the player picked for aircraft ordered at a field with several of that type; 0: the first.
        public int SquadronId;
        public int Count = 1;
        public int Cost;
        public double Days;
        public DateTime Ordered;
        public DateTime? Started;
        // ((Rework G6) Asked for by a Career player and granted (Sim/AdmiraltyRequests): delivered at the nearest friendly port (a fleet
        // commander's: his fleet's main base; aircraft at his field), under his post as it is then; not cancellable.
        public bool Requested;
        // (A defence bought for a place (UnitIni: its unit; BaseId: its main base, Invasions.PlaceKey): into its store on arriving, Sim/Shipyards.Update.)
        public bool Defence;

        public DateTime? Due => Started?.AddDays(Days);
    }

    internal enum OrderKind
    {
        // An enemy group coming at one of our groups or bases: sink some of its ships.
        Intercept,
        // One of our convoys with the enemy near it or sent after it: see it in.
        CoverConvoy,
        // An enemy submarine near our waters: sink it.
        HuntSubmarine,
        // Enemy shipping: sink merchants bound for an enemy base, or of one enemy convoy (TargetId); (rework N4, OnLanes) the tonnage on the
        // enemy's supply lanes into an enemy base (BaseId).
        Interdict,
        // An enemy port: keep a task force off it for a while.
        Blockade,
        // An enemy port within reach of our landing forces: take it.
        CapturePort,
        // One of our bases: stop the enemy landing coming at it (TargetId: the assault group), or, in an operation,
        // keep a warship group at it for so many hours (TargetId 0).
        DefendBase,
        // ((Rework G1) No longer issued: kept for an older save's finished orders, shown in the Admiralty's list.)
        Shadow,
        // A patch of sea on the enemy's way: keep a warship group in it for so many hours.
        Barrier,
        // A convoy's route: keep an anti-submarine group on it, ahead of the convoy, for so many hours.
        ClearRoute,
        // An enemy fleet: sink its capital ships (TargetHulls).
        FleetAction,
        // (Rework N4, section 8a) One of our lane segments under threat (SegmentId): keep a group of ours on a Cover lane order on it (a
        // patrol aircraft's too) for so many hours.
        CoverLane,
        // (Rework G3) A beach to land on (CellId): keep a warship group off it for so many hours.
        PrepareBeach,
        // (Rework G3) A beach to land on (CellId): the beachhead established.
        LandBeach,
        // ((Rework G7: a land strike order, carried out with the existing Strike base) An enemy base (BaseId, and the airfield or port
        // beside it: Invasions.Place): struck until the effect its StrikeTarget asks for is seen (Sim/AdmiraltyStrikes).)
        LandStrike,
        // ((Rework G11) Crews left in the water by a battle lost or left under fire: any ship or submarine of ours in the ring for so many hours
        // before they are lost (Sim/AdmiraltyRescues).)
        Rescue,
        // ((Rework G11) A campaign's cable: a submarine of ours in the ring for so many hours lays a tap on it (Sim/AdmiraltyCableTap).)
        CableTap,
        // ((Rework G10) A fought land front (SiteFrontId): strike squadrons put on it in AIR OPS reach it on Required days within its time (Sim/FrontSupports). A kind of its own,
        // free of any place, so that an operation can have it as a phase.)
        AirSupport,
        // ((Rework G8) A submarine of ours puts a special-forces team ashore off an enemy base (BaseId): its battle, begun within 12 nm of the ring, is played
        // or broken off, never auto-resolved; the team ashore watches for 3 days and knocks out the one target the staff named (Sim/AdmiraltySeal).)
        SealInsertion,
    }

    // ((Rework G7) What a land strike order is about, for what finishes it and how it is told (Sim/AdmiraltyStrikes). New kinds go at
    // the end: stage B's land sites.)
    internal enum LandTargetKind
    {
        // Finished by its runway out for 24 hours or more.
        Airfield,
        // Finished by one strike of 200 or more (DepotStrikes.MinWeight): its output cut.
        Depot,
        // The same: its stocks destroyed.
        Port,
        // ((Rework G7) The eleven land sites, each finished by one strike of 200 or more and
        // each doing one thing (Sim/LandSites): the site exists only on its order. AdmiraltyOrder.IsSite.)
        CorpsHeadquarters,
        EarlyWarningRadar,
        TrainingFacility,
        Factory,
        CoastalMissileSite,
        FuelFarm,
        DryDock,
        AmmunitionStore,
        OilRefinery,
        Ministry,
        SubmarineRadio,
        // ((Rework G10) The three front targets (Admiralty's OfferFrontTarget, in a turn of their own): a rail junction (undefended, today's plain rail strike), a base's SAM
        // sites, a front's reserves. Sites like the eleven, on the same order path. AdmiraltyOrder.IsFrontTarget.)
        RailJunction,
        SamSite,
        Reserves,
        // ((Rework G10) No strike: OrderKind.AirSupport's, for its symbol on the map (LandSites.Glyph) and its place in the staff's turn of front targets.)
        AirSupport,
    }

    // ((Rework G7) One running effect of a land site struck (CampaignState.LandSiteEffects; Sim/LandSites): what it is, the side it bites (the holder struck),
    // the place (BaseId: a place's key, its port's id else its own; a depot's id for a refinery), the front and corps it is about, when it ends, and the line the Fronts
    // window shows of a headquarters or a training hit (written once, as the strike landed: it never reads the enemy's state afresh).)
    internal sealed class LandSiteEffect
    {
        public LandTargetKind Kind;
        public string SideId, BaseId, FrontId, CorpsId;
        public DateTime Until;
        public string Line;
    }

    // What an order is: defending what is ours, or taking the war to the enemy (the Admiralty panel groups them so).
    internal enum OrderCategory
    {
        Defensive,
        Offensive,
    }

    internal enum OrderStatus
    {
        // Proposed to the player, who accepts or declines it (it lapses unanswered).
        Offered,
        Active,
        Completed,
        Failed,
        Declined,
        Lapsed,
        // Accepted, but what it was about is gone (no fault of the player's): no reward, no penalty.
        Cancelled,
        // A later phase of an operation under way, not begun yet.
        Pending,
    }

    // An order from the Admiralty (Sim/Admiralty): what to do by when, what it brings, how far along it is. Offered
    // first (on its own, or as a phase of an operation: OperationId); accepted, it runs from Issued to Deadline
    // (DurationHours).
    internal sealed class AdmiraltyOrder
    {
        public int Id;
        public string SideId;
        public OrderKind Kind;
        public string Title;
        public string Briefing;
        public DateTime Offered, OfferLapses, Issued, Deadline;
        public double DurationHours;
        public int RewardPoints, RewardRenown, PenaltyRenown;
        public OrderStatus Status;
        // The player has seen its briefing; has been reminded it is about to lapse.
        public bool Seen, Reminded;
        // The group it is about (an enemy group or submarine, our convoy), and its ships when offered; a fleet action's
        // ships to sink.
        public int TargetId;
        public int TargetShips;
        public readonly List<int> TargetHulls = new List<int>();
        // Public objectives on the guest. Never infer an enemy identity or
        // count hours merely because its private target list was withheld.
        [NonSerialized] internal bool SharedTarget, SharedLandingShips;
        internal bool SpecificTarget => TargetId != 0 || SharedTarget;
        internal bool LandingShips => TargetHulls.Count > 0 || SharedLandingShips;
        // ((1.0.1 orders: a title test missed the "Operation X phase 1: ..." prefix) A fleet action's ships were known by class when
        // it was ordered (its title names them), so its line may name those afloat (Admiralty.TargetsAfloat). False: under the fog, and any
        // older save's order (named again only once his side identifies the force).
        public bool TargetsKnown;
        // The base it is about (interdict, blockade, capture, defence).
        public string BaseId;
        // Where it is (for Show on map and the briefing's map), and its radius (an area held, or how rough the
        // intelligence is): for a defence, what is defended (a convoy covered: where it is when offered; a base defended).
        public GeoPoint Area;
        public double AreaNm;
        // A defence's threat as the report gives it (0.18: drawn apart from what is defended), and its radius; 0: none.
        public GeoPoint ThreatArea;
        public double ThreatNm;
        // Ships or merchants to sink, merchants to bring in, or hours to hold; how many so far.
        public int Required;
        public double Progress;
        // An escort phase: hours a warship group of ours has been with the convoy (it must have been escorted).
        public double EscortHours;
        // A phase of an operation (its id, and which: 1 to its count); 0 for an order on its own.
        public int OperationId, Phase;
        // What the Admiralty learnt and from where (an intelligence-driven order): "SOSUS", "satellite", "agent",
        // "signals", "our sensors"; the report as given (rough, and sometimes wrong).
        public string IntelSource, IntelReport;
        // The enemy's course believed (for the briefing's map arrow), if any.
        public double? CourseDeg;
        // (0.25) An order of the war plan (campaign.json "warPlan": its entry's index + 1 when it was offered, a marker only); 0 for any
        // other. It doesn't count against the intelligence orders' room (AdmiraltyIntel). Its entry (0.25): WarPlanKey
        // (WarPlanEntry.Key), which a campaign.json update inserting an entry doesn't shift.
        public int WarPlan;
        public string WarPlanKey;
        // (Rework N4, section 8a) An interdiction of the shipping on the enemy's supply lanes into BaseId (Interdict with no TargetId): its
        // Required and Progress in tonnes sunk (Admiralty.OnLaneSinking: our groups' abstract attacks there and the lane traffic sunk in
        // battles). False: an older save's, merchants of convoys bound there, as before. And a Cover lane's segment (CoverLane: its id).
        public bool OnLanes;
        public string SegmentId;
        // ((Rework G3) A beach landing's land cell (PrepareBeach, LandBeach), and that a landing of ours won it under this operation: the land
        // war walking over the beach does neither phase.)
        public string CellId;
        public bool BeachLanded;
        // ((Rework G4: only his command's groups, flights and battles count) In Career: a group of the player's command has been in
        // its area, or fought in a battle it bore on. An order decided by its result alone (a convoy come in, a base held or taken) is done only
        // then; else it is withdrawn, at no cost (Admiralty.Complete).)
        public bool TookPart;
        // ((Rework G4b) A hold that counts any ship of his command, submarines too, this many at least (a Career start's first order:
        // Admiralty.FirstOrder); 0: HoldWarships surface warships, as every other hold.)
        public int HoldShips;
        // ((Rework G5) More time given to this phase under way (once: Admiralty.MoreTime).)
        public bool MoreTimeGiven;
        // ((Rework G7) A land strike (OrderKind.LandStrike): what it is about at BaseId. Why the staff offered it, for its card (StrikeChip:
        // "War plan objective: Okinawa") and its briefing (StrikeWhy); null when it comes from a plan. Whether a strike that counts has landed
        // since it began and the warhead weight the last one landed (its progress line), and the sentence of the one that finished it.)
        public LandTargetKind StrikeTarget;
        public string StrikeChip, StrikeWhy, StrikeResult;
        public bool StrikeLanded;
        public double StrikeWeight;
        // ((Rework G7: a strike made after the order began causes it) The warhead weight of the strikes that counted for this order in its
        // place's strike window now (BaseStrikes.Window, the one opened at StrikeCountedSince): an airfield's order goes by these alone, the window's own
        // weight holding strikes from before the order and other commands' too.)
        public double StrikeCounted;
        public DateTime StrikeCountedSince;
        // ((Rework G7: if it fails or runs out of time the landing goes on: the phase's reward is lost, nothing else) A phase its operation
        // goes on without: Admiralty.OnPhaseEnded.)
        public bool Optional;
        // ((Rework G7: a named marker on enemy land only while its order runs, then gone) A land site lives here and nowhere else (no campaign data, no
        // list): Area its point, AreaNm its ring, BaseId null. Its name and type word ("PLA 29th Army HQ", "corps headquarters"), where it stands ("beside Fuzhou"), the
        // briefing's and the report's sentences (SiteEffect, SiteDid), the side holding the ground it stands on, and whichever ids it acts on: the base it stands beside,
        // the front, the corps, the depot. SiteCorpsGone: its corps found destroyed at the watch's pace (LandSites.CorpsStands).)
        public string SiteName, SiteType, SiteBy, SiteEffect, SiteDid, SiteHolder;
        public string SiteBaseId, SiteFrontId, SiteCorpsId, SiteDepotId;
        public bool SiteCorpsGone;
        // ((Rework G10) A front target: a rail junction's node id; the second chip of its card, null with one ("SAMs seen at Chinhae" beside "Serves the Korea front"); its front found
        // won or no longer fought at the watch's pace (Admiralty.TidySites, the step's Gone reading the flag). A blockade that weakened the coast of the port it held (its RESULT and an
        // operation's phase line say so).)
        public string SiteRailId, StrikeChip2;
        public bool SiteFrontOver, CoastCut;
        // ((Rework G10) A Front support operation's phase: written with no target of its own, what it is aimed at is picked as it begins (Admiralty.PickFrontPhase); none left or out of
        // reach, the phase is dropped at no cost. A rail phase has its junction (SiteRailId) only from then.)
        public bool PickedAsItBegins;
        // ((Rework G10) Air support: the days (dates) aircraft reached its front, the most aircraft that counted at once (up to FrontEffects.AirFull), what ground fire took by type: its paper's lines.)
        // And its circle's east-west radius, the front being no point (nm; 0: a circle of AreaNm).
        public double AreaEastNm;
        public readonly List<DateTime> AirDays = new List<DateTime>();
        public int AirMost;
        public readonly Dictionary<string, int> AirLost = new Dictionary<string, int>();
        // ((Rework G11) A rescue: who is in the water, each with what saving it pays, and where, as its title and message say it ("in the East China Sea").)
        public readonly List<RescueCrew> RescueCrews = new List<RescueCrew>();
        public string RescuePlace;
        // ((Rework G11) The boat that began holding the ring of a cable tap: losing her ends the order.)
        public int TapHullId;
        // ((Rework G8) A SEAL insertion: the group named to sail it (0: any boat group of his; the tutorial's names one), the ring off the beach (also Area), the beach and the way
        // out (as the staff surveyed it), the team's word ("SEAL team"), the target's point beside the base (its words in the Site* fields, its kind in StrikeTarget: the order is no
        // LandStrike, so IsSite stays false); stood off (broken off, or a battle left before the team went: no new contact until no boat of his is within 12 nm); a mixed group told
        // once that it can't go in; carried out in part (the boat lost after the team went).
        public int SealGroupId;
        public GeoPoint SealRing, SealBeach, SealWayOut, SealSiteAt;
        public string SealTeam;
        public bool SealStoodOff, SealMixedTold, SealPart;
        // ((Rework G8) The boat that went in, as its battle named her: its paper and its message.)
        public string SealBy;

        // ((Rework G9, "a phase of the fleet above him ... reaches him as a real order") On his order: the operation it serves (HeldOperation.Operation.Id), and the lines of
        // its paper that say so. On that operation's phase: the order it became while he has it (0: none: its fleet's own ships do it).)
        public int HeldOperationId, PlayerOrderId;
        public string PartOf, PartOfDetail;
        // ((Rework G9) A held landing's phase: the group its commander sent.)
        public int LandingGroupId;

        // One of the eleven land sites (LandSites), not a base.
        public bool IsSite => Kind == OrderKind.LandStrike && StrikeTarget >= LandTargetKind.CorpsHeadquarters;

        // ((Rework G10) One of the front targets, and the one flown as the plain rail strike.)
        public bool IsFrontTarget => IsAirSupport || Kind == OrderKind.LandStrike && StrikeTarget >= LandTargetKind.RailJunction;
        public bool IsAirSupport => Kind == OrderKind.AirSupport;
        public bool IsRailSite => Kind == OrderKind.LandStrike && StrikeTarget == LandTargetKind.RailJunction;
    }

    // What the orders and operations dropped by Admiralty.Prune still count for: the player's done, failed and renown earned (the
    // Admiralty panel's header: UI/Strategy/AdmiraltyViewModel.WalkOrders), each side's operations ever offered (their code names and
    // templates in turn: Sim/AdmiraltyOperations), and when the next prune is due.
    internal sealed class AdmiraltyPruned
    {
        public DateTime Next;
        public int Done, Failed, Renown;
        public readonly Dictionary<string, int> Operations = new Dictionary<string, int>(StringComparer.Ordinal);

        public int OperationsOf(string sideId) => sideId != null && Operations.TryGetValue(sideId, out int n) ? n : 0;
    }

    // What an operation is built on (Sim/AdmiraltyOperations).
    internal enum OperationTemplate
    {
        // A barrier across the enemy's way, his shipping raided, then his port blockaded.
        SeaControl,
        // The port blockaded, then taken.
        Amphibious,
        // A convoy's route cleared of submarines, the convoy escorted in, its port defended.
        ConvoyRun,
        // The enemy's main force brought to battle, its capital ships sunk.
        FleetAction,
        // ((Rework G3) An enemy landing that has sailed: its landing ships sunk, then its target held. Never on a board: it comes when the
        // landing is learnt of, and stands apart from the board's offers and from MaxOperations.)
        CounterLanding,
        // ((Rework G5: more types) One-phase operations only the player plans (Sim/AdmiraltyPlans), never on a board: an enemy
        // port blockaded; a line or strait held, its point placed by him; the lanes into an enemy port raided; an area he places cleared of
        // submarines (anti-submarine ships holding it).
        Blockade,
        Barrier,
        LaneRaid,
        AswArea,
        // ((Rework G7) One-phase, only the player plans it: an enemy airfield, depot or port struck.)
        LandStrike,
        // ((Rework G11) One-phase, a planner tile for a cable tap: it pays and costs nothing beyond what the tap tells.)
        CableTap,
        // ((Rework G10) On a fought land front: the rail that feeds it cut, then air support over it; air support alone where no junction would starve anything. From the planner, and on the
        // board only when a front of ours is being pushed back. Each target is picked as its phase begins (AdmiraltyOrder.PickedAsItBegins).)
        FrontSupport,
        // ((Rework G8) One-phase, only the player plans it: a SEAL insertion off the base he picks, the staff's target there (Admiralty.Draft and PlanTargets know it; it joins
        // Admiralty.PlanTypes, the planner's tiles, with its own screen).)
        SealInsertion,
    }

    // An operation (0.17: operations in phases, as Victory at Sea's): a named plan of 1 to 3 phases, each an
    // order (AdmiraltyOrders with its OperationId), run one after the other once the operation is accepted. Each phase
    // done pays its reward; all done, the operation's bonus; one failed, the operation fails (its penalty; what was
    // earned is kept); one whose object is gone ends it, cancelled.
    internal sealed class AdmiraltyOperation
    {
        public int Id;
        public string SideId;
        public string Name;
        public OperationTemplate Template;
        public string Summary;
        public OrderStatus Status;
        public DateTime Offered, OfferLapses, Issued;
        public int BonusPoints, BonusRenown, PenaltyRenown;
        public bool Seen, Reminded;
        // The campaign records an unchosen board option as declined. Only
        // the live shared board needs to distinguish it from a player answer.
        [NonSerialized] internal bool WithdrawnWithBoard;
        // ((Rework G2) What the staff warned of when it offered it (Admiralty.Warning), or null.)
        public string Warning;
        // ((Rework G5) Planned by the player (Sim/AdmiraltyPlans): it stands apart from the board's slots, one at a time.)
        public bool Planned;
        // ((Rework G9-5, "G9's question round": "Hand to commander" on an operation he has accepted) The fleet or sector carrying it out (its node's id; 0: his own groups), and since
        // when. It stays one of his operations in every list and rule, paid or penalised as if he had done it: only who sails the ships changes (Sim/AdmiraltyHanded).
        // HandedShortTold: the phase last told to have nobody on it, told once. HandedStruckAt: its last strike for this operation, not any strike of that commander's.)
        public int HandedTo;
        public DateTime HandedAt, HandedStruckAt;
        public int HandedShortTold;
        // ((1.0.5, A4's fix round, item 4) Why no group of its commander's took the phase under way, when it is a capital group kept clear of a
        // danger ("CVBG Kitty Hawk is kept clear of the air base at Knevichi": AI/AlliedCapital.HandedRefusal), for Admiralty.HandedRound's
        // line; null otherwise, and in an older save.)
        // ((1.0.5, C1) Since then, why no group took it in the commanders' last round, whatever the cause (AI/RegionCommand.HandedWhy: kept clear, the odds,
        // defending a base, refitting).)
        public string HandedKeptClear;
        // ((1.0.5, C1; the rule sheet, item 3: "he answers at once") What its commander has said of it, each said once and kept over a save (Admiralty.HandedRound):
        // HandedRoundSeen, a commanders' round has worked it since it was handed down; HandedAnswer, Admiralty.HandedWillTake, HandedNamed or HandedRefuses (0: not
        // handed down; -1, Admiralty.HandedOlderSave, the default: a save from before C1, set by Admiralty.HandedFromOlderSave on loading); HandedSailedTold, the
        // last phase whose sailing is told; HandedDoneTold, the last phase told done.)
        public bool HandedRoundSeen;
        public int HandedAnswer = -1;
        public int HandedSailedTold, HandedDoneTold;
        // Its phases' orders, in order.
        public readonly List<int> Phases = new List<int>();
    }

    // ((Rework G9) An operation an AI commander of the player's side runs on its own (Sim/AdmiraltyHeld): the operation and its phases, kept out of the Admiralty's lists,
    // the fleet that holds it, the phase under way.)
    internal sealed class HeldOperation
    {
        public int HolderId;
        public AdmiraltyOperation Operation;
        public readonly List<AdmiraltyOrder> Phases = new List<AdmiraltyOrder>();
        public int Current;
        // ((Rework P9, D2: allied operations under way run to their end) Under way when its holder came into his post at a
        // promotion (Sim/Career.CarryOn): it ends only by its own phases (Sim/AdmiraltyHeld.RunHeld), and its holder's groups still count and sail
        // for it though they are his post's now. False in an older save.)
        public bool Inherited;

        public AdmiraltyOrder Phase => Current >= 0 && Current < Phases.Count ? Phases[Current] : null;
    }

    // (0.25, the Admiralty outcome paper) How one of the player's Admiralty orders on their own (a war-plan order among them) or
    // operations ended, as the paper tells it (Sim/OutcomePaper), taken as it ended (the order's object may be gone by the time the
    // paper is read): what it was (its title, kind, an operation's template and phases), how it ended and why, what it brought or
    // cost (Points, Renown: the order's own reward or penalty, an operation's bonus or penalty; an operation's phases' earnings
    // apart: PhasePoints, PhaseRenown), the rank its renown reached (Promotion, Rank: index into the side's ranks), and the place
    // to show (Where; null: none). Raised by Sim/AdmiraltyOutcomes, read and closed by the UI (UI/Report/OutcomeViewModel).
    internal sealed class OrderOutcome
    {
        public int Id;
        public string SideId;
        // The order on its own (0 for an operation) or the operation (0 for an order).
        public int OrderId, OperationId;
        public OrderStatus Status;
        public DateTime At, Issued;
        public string Title;
        public OrderKind Kind;
        public OperationTemplate Template;
        // A war-plan order (AdmiraltyOrder.WarPlan): the staff's wording; its entry's name ("Taiwan") and base.
        public bool WarPlan;
        public string WarPlanName, BaseId;
        // Why it ended, a sentence ("The barrier held for 24 hours."); an offer lapsed because what it was about was gone before it
        // was answered (not refused by silence).
        public string Why;
        // ((Rework G10) A line under Why in the RESULT: what the blockaded port's coast now suffers. Null: none.)
        public string ResultNote;
        public bool Moot;
        public int Points, Renown;
        public int PhasePoints, PhaseRenown;
        // An operation's phases as they ended ("Phase 1, barrier south of Okinawa: done").
        public readonly List<string> Phases = new List<string>();
        public string Promotion;
        public int Rank = -1;
        // ((Rework G4) In Career: the promotion points it brought or cost (Admiralty.CareerPoints: +10/-10 an order, +25/-25 an operation, -2/-5
        // refused), shown instead of renown; Career marks the paper as one of a Career game's.)
        public int CareerPoints;
        public bool Career;
        public GeoPoint? Where;
        // ((Rework SAR: a captured commander gives the player a notice paper, in the existing naval-message paper style) Not an
        // order's: an enemy commander taken with his flagship's survivors (Sim/Rescues), told on this paper's queue and look (OutcomePaper.
        // Captured): as the record names him, his flagship and group; Why then the battle's place. Null for an order's or operation's outcome.)
        public string Captured, CapturedFlagship, CapturedGroup;
        // ((Rework G11) The war will a rescue carried out brought (0: none, every other paper).)
        public double RescueWill;
        // ((Rework G8) A SEAL insertion carried out in part: the team went, the boat was lost getting out (Sim/AdmiraltySeal). No pay; the paper says so.)
        public bool Part;
    }

    // ((Rework G8) The player's side's SEAL insertions (Sim/AdmiraltySeal): when the next may be offered (7 days after one ends) and when the staff next looks;
    // the team ashore's watch (ReconUntil: 3 days from the battle; ReconAt, 100 nm round it; whose team, off which base, from which order; its end told once); and the rings off
    // the enemy's coasts the staff has surveyed (Spots, by a place's key; None: a coast with none), each worked out once, never in a step (SealInsertions.RingNear is heavy).
    internal sealed class SealState
    {
        public DateTime NextOffer, NextLook, ReconUntil;
        public GeoPoint ReconAt;
        public string ReconTeam, ReconBaseId;
        public int ReconOrderId;
        public bool ReconEndTold;
        public readonly Dictionary<string, SealSpot> Spots = new Dictionary<string, SealSpot>(StringComparer.Ordinal);
    }

    // ((Rework G8) One coast surveyed for a SEAL insertion: its ring and the beach nearest it; None: no ring off it.)
    internal sealed class SealSpot
    {
        public GeoPoint Ring, Beach;
        public bool None;
    }

    // ((Rework G11) The player's side's cable tap: taps begun this war, when the next may be offered or planned, until when one is live, when its next daily
    // report is due, and how many of its daily reports have said "no signs".)
    internal sealed class CableTapState
    {
        public int Used, NoSigns;
        public DateTime NextOffer, LiveUntil, NextReport;
    }

    // An objective written into a battle's mission (MissionWriter): shown by the game, complete when every unit
    // in UnitTags is destroyed. The campaign still judges the order itself from the battle's result.
    internal sealed class BattleObjective
    {
        public string Key;
        public string Text;
        // ((Rework I4) The game's message to the player once it is complete, "TITLE|text|button" (the mission's message format: a battle
        // ashore's "PORT TAKEN"); null: none.)
        public string Message;
        public readonly List<string> UnitTags = new List<string>();
        public int Score;
        // ((Rework P7, package U, D2) Failed once every one of these is destroyed, with its own message ("PORT LOST|...|Continue"): the
        // defender's Hold objective at his port (Battles.HoldPort); none for any other.)
        public string FailMessage;
        public readonly List<string> FailTags = new List<string>();
        // ((The last two tanks at a port nobody could see: the last three defenders are revealed) Once this many
        // or fewer of its units still stand, the player's side is given their positions, and they stay known (MissionWriter.WriteReveals: the
        // game's own trigger action); 0: never. A battle ashore's TakePort alone (Invasions.LastDefendersKnown).
        public int RevealLast;
    }

    // The start screen's difficulty: the player's starting points (StartOptions) and ((Rework P3) the game master's pace, AI/Rhythm.Table:
    // the everyday band, the peaks, the warning, Back and the lean). ((Rework P2) No longer the AI's income: CampaignState.IncomeFactor.)
    internal enum Difficulty
    {
        Easy,
        Normal,
        Hard,
    }

    // ((Rework P8, package H: the tutorial scripted, then a gentle game master, with a test switch) The enemy's hold in
    // a campaign whose campaign.json says "ai": { "hold": true } (the Black Sea tutorial): None (no hold: every other campaign, and an older
    // tutorial save, which plays on as before), Held (a new tutorial game from its start: the enemy attacks nothing, still defends, the fronts
    // it opened wait; AI/Hold), Lifted (F7's row: the game master runs for it on Easy). None first, so that an older save reads None.
    internal enum EnemyHold
    {
        None,
        Held,
        Lifted,
    }

    // ((Rework M1a, Career mode) How the player plays the campaign, chosen on the start screen
    // and fixed for the campaign (for save compatibility): Theatre Commander (the sandbox, today's game: the whole theatre from the
    // start) or Career (rank is command: the player holds one node of the command tree, Sim/Career). Theatre Commander first, so that a save or
    // a test's state from before the rework is one.)
    internal enum CampaignMode
    {
        TheatreCommander,
        Career,
    }

    // What the player chose on the start screen.
    internal sealed class StartOptions
    {
        public string PlayerSideId;
        public Difficulty Difficulty = Difficulty.Normal;
        // (Rework B1: a new draw each game) The seed of this game's group-template draws (CampaignState.GroupSeed): the game's start
        // (CampaignSession.Start) draws one at random; 0 (the tests, a state made only for its stocks): derived from the campaign's seed.
        public int GroupSeed;
        // (Rework D1) The new rules (war will) or the classic ones (conquest), CampaignState.NewRules. The start screen offers the new by
        // default; false here, so that a state made for a test or a tool is the classic campaign unless it asks.
        public bool NewRules;
        // ((Rework M1a) The campaign's mode (CampaignState.Mode). Theatre Commander here, so that a state made for a test or a tool
        // is today's game unless it asks; Career always plays the new rules (StateFactory). Until the start screen offers it (M1d) the tests and
        // the F7 test menu set it. (Rework M1d) The start screen's mode cards set it now.)
        public CampaignMode Mode;
        // ((Rework M1d) The setup screen's choices: the player's commander (State/PlayerCharacter; none: a default, Sim/PlayerCommander.Default),
        // Theatre Commander's delegation preset (F5's CommandPresets, applied at the start; null: none applied), and the Career start with its
        // nation and pick (Sim/CareerStarts), taken right after the state is made (Sim/GameStart.Apply).)
        public PlayerCharacter Commander;
        public CommandPreset? Preset;
        public string CareerStartId, CareerNation;
        public Sim.CareerStarts.Pick CareerPick;

        // The player's starting points: the side's (campaign.json) on Normal, half as much again on Easy,
        // three quarters on Hard.
        public int StartingPoints(SideDefinition side) =>
            (int)Math.Round(side.startingPoints * (Difficulty == Difficulty.Easy ? 1.5 : Difficulty == Difficulty.Hard ? 0.75 : 1));
    }

    internal enum AirframeStatus
    {
        Ready,
        Arming,
        Armed,
        Airborne,
        Maintenance,
    }

    internal sealed class Airframe
    {
        public int Id;
        public string UnitIni;
        public AirframeStatus Status;
        // End of arming or maintenance.
        public DateTime Until;
        // (0.22 R5) A tanker's load on the ground (Sim/Tankers): the jet fuel it carries for other aircraft (t), taken from its
        // field's stock; the flight takes it up (Flight.TankerFuelT) and brings back what it didn't give. And its player told it
        // can't load at its field (the field and why, so told once until that changes: Logistics.LoadTankers).
        public double TankerFuelT;
        public string TankerWaitTold;
        // ((Rework Q2.2, the squadron rule: one squadron a type at a base, any nation) The flag it flies when that isn't its squadron's (an
        // ally's aircraft merged into a squadron of the type under another flag: Sim/SquadronRule); null: its squadron's. Null in an older save.
        public string Nation;
        // ((1.0.1, the squadron rule for every side, the AI's too) Brought by the game master
        // (Cast.MakeAir), whichever squadron of its type it joined: it leaves first when the side is over its air cap (Rhythm.AirTrim) and is
        // never given back (Cast.AircraftBack: the records count only the others). False for every other aircraft; an older save's are marked
        // from their squadron's Squadron.CastAdded as it loads (SquadronRule.MergeAll).
        public bool CastAdded;
        // ((1.0.3) For the game master's own (CastAdded): when it came (Cast.MakeAir), moved on
        // at each plan it is seen aloft or arming (Rhythm.AirLeave); a Back period after that, unused, it leaves quietly as the cast's ships do.
        // Default in an older save: Rhythm.AirLeave starts its clock at its first look.
        public DateTime CastSince;
    }

    // Aircraft based at one airfield. Keeps its airframes whatever they are doing, so counts come from here. ((Rework Q2.2; 1.0.1 every side's)
    // One a type at a base, any nation, Sim/SquadronRule.)
    internal sealed class Squadron
    {
        public int Id;
        public string Name;
        public string SideId;
        public string BaseId;
        public readonly List<Airframe> Airframes = new List<Airframe>();
        // Its transports (Sim/Airlift) flew no airlift by themselves (0.17-0.19; unused since 0.20: only airlift fleets fly).
        public bool AirliftHeld;
        // The depot whose airlift fleet it is (0.20, Sim/Airlift: its transports, at the depot's airfield, flown only as
        // airlifts, not shown among the squadrons); null for any other squadron.
        public string AirliftOf;
        // (0.24.3: detachments kept, named plainly after their squadron) A detachment's parent: the squadron (Id) whose
        // aircraft landed at another field, named "<squadron> det." Landing back at the parent's field they rejoin it
        // (Sim/AirOperations.Land); 0: a squadron of its own.
        public int ParentId;
        // (0.25, the red campaign's allied air forces) The flag it flies when campaign.json gives its force one ("nation": RoC F-5Es at
        // Ching Chuan Kang), its detachments' too; null: its aircraft type's (Sim/Flags.OfAircraft).
        public string Nation;
        // (Rework C3) A carrier's wing ashore (her deck closed by the weather, Sim/WeatherEffects.Ashore): her Hull.Id.
        // Its aircraft are still her wing's (CarrierWings.AloftOf counts them, so none is "lost" or bought again at a depot), and fly back
        // aboard once she is at sea with her deck open within their reach (WeatherEffects.Rejoin); her gone, 0: an ordinary squadron.
        // 0 in an older save.
        public int DetachedFromHullId;
        // ((1.0.3, A6: fly home only) In Career, aircraft off the deck of a carrier of his group for good
        // (Flight.LeftHullId) landed at a field outside his post: her Hull.Id. Kept apart from that field's squadrons (Sim/Career.Away), his
        // only to fly home to her (Rebases.FlyHome). 0 for every other squadron, and in an older save.)
        public int LeftHullId;
        // ((1.0.1 package 6: managed the same way, and removed and spawned like ships) Brought by the game master
        // (Rhythm.AirArrival, as Hull.CastAdded for its ships): it leaves first when the side is over its air cap (Rhythm.AirTrim), the newest
        // first, and the stores it raised its field's target by go with it. False for every other squadron, and in an older save.
        // ((1.0.1, the squadron rule for every side) No longer set: the aircraft carry it (Airframe.CastAdded), so that the side's own aircraft
        // that join such a squadron stay its own. An older save's flag marks its aircraft as it loads and is cleared (SquadronRule.MergeAll).)
        public bool CastAdded;
    }

    // Aircraft arming on the ground for one flight; takes off when armed if LaunchWhenReady.
    internal sealed class PendingFlight
    {
        [NonSerialized] internal int SharedGeneration;
        public int Id;
        public string Callsign;
        public int SquadronId;
        public string UnitIni;
        public string LoadoutName;
        public readonly List<Airframe> Airframes = new List<Airframe>();
        public DateTime ReadyAt;
        public bool LaunchWhenReady;
        // Taken from the base's stocks for the loadout (given back if the arming is cancelled).
        public readonly Dictionary<string, int> Weapons = new Dictionary<string, int>();
        public double FuelT;
        // A transport flight's load (Sim/Airlift): taken from the stocks when it is prepared.
        public AirliftLoad Airlift;
        // (0.24) The alert line it keeps full (Sim/AlertLines; 0: a flight of the player's own READY). Held armed, its aircraft join
        // a battle (Battles.ArmedInReach) or an auto intercept (AlertLines.Launch) as they are.
        public int AlertLineId;
        // (0.24) The relieved patrol it is the relief of (Sim/Reliefs; 0: none). Held armed until the station launches it, it is no
        // READY flight: not offered in a battle (Battles.IsHeldArmed), no Launch nor Cancel in AIR OPS.
        public int StationId;
        // (0.24: carrier flight on map) The carrier (Hull.Id: a sequence of its own, never a mover's id) whose deck it arms on,
        // 0: a field's, with a squadron (Sim/CarrierAir). Its aircraft are drawn from the carrier's wing and its magazine.
        public int CarrierHullId;
        // ((Rework F2) Armed for one of the player's commanders (a base's or a carrier task force's: AI/BaseCommand), not by the
        // player: it takes off on its commander's mission, told as a routine line, never "holding for orders". False in an older save.)
        public bool Commanded;
        // ((Rework G10) Armed for a squadron on a front (Sim/FrontSupports): its fuel drawn, no bombs (none are stocked); it takes off by itself and flies there. 0: any other.)
        public int FrontSupportId;
        // (Sim/Rebases) Preparing to rebase: unarmed, it takes off on this order. Null for any other flight, and in an older save.
        public RebaseOrder Rebase;
        // ((1.0.4: it flies it the moment it is armed) The mission the player gave it on the ground (the MISSION panel
        // through its stand-in, Sim/Missions.StandIn), flown as it takes off (AirOperations.TakeOff, CarrierAir.TakeOff), relieved if
        // OrderRelieved; dropped, told once, if it can no longer be flown then. Null, false: none, and in an older save.)
        public GroupMission Order;
        public bool OrderRelieved;
    }

    // (0.24: auto air patrol) A relieved Cap, Cover or Search of the player's (Sim/Reliefs): "keep this patrol manned". The
    // base (the one place a relief comes from; 0.24 item 6: or a carrier, CarrierHullId) arms an exact copy (UnitIni, LoadoutName, Count) so that it
    // arrives as the flight on station (FlightId; 0: none) turns home, flies the same Mission (Kind, Point, AreaNm, TargetId) and
    // becomes the flight on station. The relief is armed held (ReliefPendingId, ReliefCallsign) and then flying (ReliefFlightId).
    // Waiting: no exact copy could be armed; ShortTold: the player was told, once a shortage.
    internal sealed class ReliefStation
    {
        public int Id;
        public string BaseId, UnitIni, LoadoutName;
        public int SquadronId, Count;
        // (0.24) The carrier it is relieved from instead of a field (BaseId then null, SquadronId 0): its hull's id.
        public int CarrierHullId;
        public GroupMission Mission;
        public int FlightId, ReliefPendingId, ReliefFlightId;
        public string ReliefCallsign;
        public bool Waiting, ShortTold;
    }

    // (0.24: auto aircraft sortie intercept) "Keep Count aircraft of a type armed in a loadout at all times" at one of the
    // player's airfields (Sim/AlertLines): the field arms more as they launch, from its stocks as any arming. With AutoIntercept (air-
    // to-air loadouts only) the line launches SendPerRaid of its armed aircraft at a raid on the field, or closing on a group of ours
    // near it. ShortTold: told the line is short of aircraft or stock, until it is full again.
    internal sealed class AlertLine
    {
        public int Id;
        public string BaseId, UnitIni, LoadoutName;
        public int Count;
        public bool AutoIntercept;
        public int SendPerRaid = 2;
        public bool ShortTold;
    }

    // A flight an alert line sent at a raid (TargetId, an enemy flight; AimedAt: where it was last aimed), flown as the AI's interception
    // (AirMissionTask, Sim/AlertLines.Fly) until it is home or gone.
    internal sealed class AlertSortie
    {
        public int LineId, FlightId, TargetId;
        public GeoPoint? AimedAt;
    }

    internal sealed class ClosureWatch
    {
        public bool Closed, Told;
        public DateTime Since;
    }

    internal sealed class Flight : Mover
    {
        public int SquadronId;
        // Recalled in the present closure of its field or deck (Sim/WeatherEffects): once, a course the player gives it afterwards is theirs.
        public bool WeatherRecalled;
        // (Rework C3) A carrier's flight diverted ashore by her closed deck (Sim/WeatherEffects.Ashore): her Hull.Id. It
        // flies as a field's flight with no squadron yet (SquadronId 0); it forms or joins her wing's detachment at the field as it lands
        // (AirOperations.Land: Squadron.DetachedFromHullId); her wing counts it aloft meanwhile (CarrierWings.AloftOf). 0: none.
        public int DetachedFromHullId;
        public string UnitIni;
        public string LoadoutName;
        public readonly List<Airframe> Airframes = new List<Airframe>();
        // How many aircraft it took off with, split with it (AirOperations.SplitOff): what "Weapons left" counts against (Sim/FlightDetails).
        // 0 in an older save: the aircraft it has left.
        public int AircraftAtTakeOff;
        // Weapons still carried by the whole flight; what is left goes into the stocks where it lands.
        public readonly Dictionary<string, int> Weapons = new Dictionary<string, int>();
        public double FuelNm, MaxFuelNm;
        public bool Returning;
        public string ReturnReason;
        public string LandingBaseId;
        // (0.24: carrier flight on map) The carrier whose deck it flew from (Hull.Id, a sequence of its own: never compared with
        // a mover's id), 0 for a field's flight. It has no squadron and no airframe of any squadron; it lands only on that deck
        // (Sim/CarrierAir), wherever the carrier is now (AirOperations.HomeOf), and is lost with it. Returning means: to that deck.
        public int CarrierHullId;
        // (0.24) When a carrier flight homing last aimed at its carrier's place (a moving aim, re-plotted every Missions.ReplanMinutes).
        // (0.25) Or, holding off her, at its place off her.
        public DateTime HomeAimedAt;
        // (0.25: hold over the carrier and follow her, offset slightly) A carrier flight launched with no orders holds off
        // her, following her as she sails (Sim/AirOperations.HoldOverCarrier), until given orders; HoldAimedAt: the place off her it was
        // last sent to (a course there is the hold's; any other is an order). Older saves: none (it holds where it is, as before).
        public bool HoldsOverCarrier;
        public GeoPoint? HoldAimedAt;
        // A transport flight's load (Sim/Airlift), until it is delivered; null for any other flight.
        public AirliftLoad Airlift;
        // (0.22 R5) A tanker flight's load (Sim/Tankers): the jet fuel (t) it still has to give our other flights, apart from its
        // own (FuelNm); 0 for any other flight.
        public double TankerFuelT;
        // (0.22 R5) A flight turned to meet a tanker sent to refuel it (Sim/Missions.Refuel): the tanker, the course
        // it had (given back once the meeting is over, or home if it was going home) and the meeting point last plotted for it.
        public int MeetingTankerId;
        public readonly List<RoutePoint> MeetingRoute = new List<RoutePoint>();
        public GeoPoint? MeetingAt;
        // (0.24.3: at bingo the flight flies to a tanker, refuels and resumes its mission) A flight of the player's at bingo flying to
        // a tanker of ours (Sim/Missions.TankerAtBingo): the tanker (0 for none), and the plain course it had (kept when it had no
        // mission; a mission stays on the flight, held). Older saves: none.
        public int BingoTankerId;
        // ((Rework G10) One sortie of a squadron on a front (CampaignState.FrontSupports): its id, kept until it lands (the assignment may have ended by then). Its bombs are not the
        // base's stock: what it brings back is not put into it (AirOperations.Land, CarrierAir.Recover). 0: any other flight.)
        public int FrontSupportId;
        public readonly List<RoutePoint> BingoRoute = new List<RoutePoint>();
        // (Sim/Rebases) Rebasing to another field, unarmed, stopping for fuel: null for any other flight, and in an older save.
        public RebaseOrder Rebase;
        // (Sim/Rebases) Took off to rebase, no weapons aboard: never met until it lands, the rebase over or not (AirOperations.Homebound).
        public bool Unarmed;
        // ((Transports base-hop like rebasing) A transport flight's way by stops (Sim/Airlift, Rebases.Hop): out
        // to the field it serves (ToId its AirliftLoad.FieldId) or home (ToId its LandingBaseId), the stops still ahead, on a stop which and when it is
        // off again. Null for a flight flying straight, any other flight, and in an older save.)
        public RebaseOrder Hops;
        // ((Decks and fields) Out of a carrier's wing for good, on its way to a field or another deck (Sim/CarrierAir.LeaveDeck):
        // her Hull.Id, until it lands. Its SquadronId is 0 meanwhile; it joins a squadron, or a wing, as it lands. 0 for any other flight, and in
        // an older save.)
        public int LeftHullId;
        // ((1.0.4: the mission is given while the flight is still on the ground) Set only on a stand-in for a flight still
        // arming or armed on the ground (Sim/Missions.StandIn): that pending flight, whose order the MISSION panel gives through it. Never
        // saved, never in CampaignState.Flights; null on every real flight.)
        [NonSerialized] public PendingFlight OnGround;
    }

    // (Sim/Rebases) A flight's rebase: the field it is bound for, the stops still ahead (the next first) and, on a stop, which and when it is off again.
    internal sealed class RebaseOrder
    {
        public string ToId;
        public readonly List<string> Stops = new List<string>();
        public string AtStopId;
        public DateTime OffAt;
        // ((Decks and fields) Or a carrier of ours: her Hull.Id (ToId null then), her name for the messages once she is gone,
        // and where the flight was last aimed at her (re-aimed as she sails). 0, null in an older save.)
        public int ToHullId;
        public string ToName;
        public GeoPoint? AimedAt;
    }

    // What a transport flight carries (Sim/Airlift): munitions for a base's stock and troops for its garrison, flown to
    // the airfield serving it. What arrives is scaled by the transports still flying (Airframes at take-off).
    internal sealed class AirliftLoad
    {
        public string ToBaseId, FieldId;
        public readonly BaseStock Cargo = new BaseStock();
        public double Troops;
        public int Airframes;
        // Sent by the player (the base screen's Airlift here), not by the planner.
        public bool Manual;
        // The munitions by where they were taken (given back there if the flight is cancelled).
        public readonly Dictionary<string, BaseStock> From = new Dictionary<string, BaseStock>();
        // Flown by a dangerous way to a critical base, fighters over its field (the enemy AI's: Airlift).
        public bool Covered;
        // ((Transports base-hop like rebasing) Beyond one leg of its field: the stops of its way out, as planned
        // at the order and again at take-off (Rebases.HopOut); none: straight there. Empty in an older save.)
        public readonly List<string> Stops = new List<string>();
    }
}
