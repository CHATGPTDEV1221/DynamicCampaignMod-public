using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // (Rework H1; H1b-2: the land war covers the whole map, like HoI4) The
    // land war as the campaign keeps it (Sim/Fronts/LandFronts): who holds which cell of the baked land map (Sim/Fronts/LandMap) where it
    // differs from the start, the divisions, the garrisons worn down, the fronts' standing, the bases threatened. The cells themselves are
    // never saved: they are baked data, found by their ids ("q,r", stable per hex, not per piece of land: LandFronts puts a save right
    // against the cells as the campaign opens).
    // (New campaigns only) A new campaign's land war is made at its start (LandFronts.Start, under the new rules, with
    // a land map); an older save has none (Started false: the field's default, no format change) and never gets any: nothing of the land
    // war runs for it. (A save of H1-H3's fixed fronts reads as one without: its fields are gone.)
    internal sealed class FrontState
    {
        // (H1b-2) The land war runs (a new campaign under the new rules whose campaign has a land map).
        public bool Started;
        // (H1b-2) The cells whose holder differs from the start (by cell id, the side holding it now; sorted: a save written twice is the
        // same to the byte). Every other cell is its start owner's (its country's side, H1's start lines and pockets inside their regions,
        // the pockets round the bases taken at the start: LandFronts.StartOwnerOf).
        public readonly SortedDictionary<string, string> Owners = new SortedDictionary<string, string>();
        // (H1b-2, divisions and garrisons) The garrisons worn below full, by cell id: what organisation is left (LandBattle.GarrisonOrg
        // at full); any other garrisoned cell's is full.
        public readonly SortedDictionary<string, double> Garrisons = new SortedDictionary<string, double>();
        // Every division, in campaign.json's order (the regions' orders of battle), then as they come (reinforcements, landings).
        public readonly List<DivisionState> Divisions = new List<DivisionState>();
        // ((1.0.1 package 5: the game spawns divisions and moves them around like HoI4) The divisions at sea, off
        // the map (not in Divisions): each aboard its troop convoy (LandBattle.Embark, AI/TroopConvoys), in the order they embarked. Empty in
        // an older save.
        public readonly List<DivisionVoyage> Voyages = new List<DivisionVoyage>();
        // The number the next division made takes ("land/<n>"): never one used before, a division destroyed or not.
        public int NextDivision = 1;
        // (Rework H2) The hour the land war has been stepped through (Sim/Fronts/LandBattle, one step a game hour); default until it first
        // runs (it starts from the hour it opens in, nothing caught up).
        public DateTime SteppedThrough;
        // (Rework H2) Each pool's progress (by its campaign.json "name": a region's reinforcements or a country's pool): what has come, and the
        // share of the next division.
        public readonly SortedDictionary<string, FrontReinforcementState> Reinforcements = new SortedDictionary<string, FrontReinforcementState>();
        // ((No pool: divisions are made at a standard rate and sent) Each side's standard production (Sim/Fronts/LandBattle.Production.cs), by side id. Empty in an older save (taken when first
        // needed); an older save's Reinforcements records load and are ignored, but for a "wave" entry's.)
        public readonly SortedDictionary<string, ProductionState> Production = new SortedDictionary<string, ProductionState>(StringComparer.Ordinal);
        // (Rework I1b: the fronts filled) The territorials each country has raised (by its land-map name: campaign.json's
        // "territorials" its most, Sim/Fronts/LandBattle.Territorials), and when each country last raised one on each front ("<country>/<front
        // id>": one a LandBattle.TerritorialHours there at most). Older saves have none: the fields' defaults, none raised.
        public readonly SortedDictionary<string, int> Territorials = new SortedDictionary<string, int>();
        public readonly SortedDictionary<string, DateTime> TerritorialsRaised = new SortedDictionary<string, DateTime>();
        // Each front's depth as measured the first time it was fought over (LandBattle.CellHoursOf), by its key's id: it may be measured from
        // the line as it then stood, so a load must not measure it again. Older saves have none: measured when first needed after the load.
        public readonly SortedDictionary<string, FrontPace> Paces = new SortedDictionary<string, FrontPace>(StringComparer.Ordinal);
        // (Rework H2: named convoys arriving at a front port give a temporary boost) The boosts running at the ports.
        public readonly List<FrontSupplyBoost> Boosts = new List<FrontSupplyBoost>();
        // ((Rework G10) What weakens a side on a front or on some of its cells for a time (Sim/Fronts/FrontEffects). Older saves have none.)
        public readonly List<FrontEffect> Effects = new List<FrontEffect>();
        // (Rework I3: a hit cuts the node for about 24-48 h before it repairs itself) The rail nodes cut by a strike, by
        // node id, and when each is repaired (Sim/Fronts/LandRail: forgotten as it is). Older saves have none: the field's default, none cut.
        public readonly SortedDictionary<string, DateTime> RailCuts = new SortedDictionary<string, DateTime>(StringComparer.Ordinal);
        // ((Rail as a temporary target, closed after a hit) The rail nodes no side may strike, by node id, and
        // when each opens again: its repair and LandRail.ClosedAfterRepairHours after it, set as it is cut (Sim/Fronts/LandRail: forgotten as it
        // runs out). Older saves have none: none closed.
        public readonly SortedDictionary<string, DateTime> RailClosed = new SortedDictionary<string, DateTime>(StringComparer.Ordinal);
        // The hour (LandFronts.HourNow) the rail's pieces were last counted in, 0 if something they stood on has changed since, and each side's
        // pieces then (LandRail.Recount): they stand until the hour turns, so a load within it goes on with them as counted, the lanes having
        // moved on since or not. Older saves have none: counted at the first look.
        public int RailCountedHour;
        public readonly SortedDictionary<string, RailCount> RailCounts = new SortedDictionary<string, RailCount>(StringComparer.Ordinal);
        // (Front AI FA6) The pockets fighting their way out. Older saves have none: looked for at the next land step.
        public readonly List<Breakout> Breakouts = new List<Breakout>();
        // (Rework H3) The key cities held by the enemy of their home side (the side holding their cell at the start), counted in the war
        // will once each way (FrontOutcomes.Cities).
        public readonly SortedSet<string> CitiesLost = new SortedSet<string>(StringComparer.Ordinal);
        // (H1b-2) The fronts, by their id: a region's (campaign.json's order, made at the start) or a country's (made as the fighting first
        // reaches it). A front is wherever enemy cells touch; these are their standing (open, won, lost) and each side's orders there.
        public readonly List<LandFrontState> Fronts = new List<LandFrontState>();

        public LandFrontState Front(string id) => Fronts.FirstOrDefault(f => f.Id == id);

        public DivisionState Division(string id) => Divisions.FirstOrDefault(d => d.Id == id);

        // A new division's id (its number taken).
        public string NewDivisionId() => $"land/{NextDivision++}";

        // (Rework H3: a 24 h warning) The bases the line threatens now, each with its deadline (Sim/Fronts/
        // FrontOutcomes): what H4's map and panels list, and what the AI sails its ships out of (AI/Commander.Evacuate).
        public readonly List<BaseThreat> Threats = new List<BaseThreat>();
        // (Rework H3) The fronts' recent events, oldest first (the last MaxEvents): cells, cities and bases taken, fronts opened and closed;
        // for H4's FRONTS panel ("last 24 h") and the fast-forward's stops.
        public readonly List<FrontEvent> Events = new List<FrontEvent>();
        public const int MaxEvents = 300;
        // (Rework H3; H1b-2: "any enemy coastal cell works") A landing force holding off an enemy coast, since when, by "<group id>": it lands
        // after Invasions.InvadeHours there, as a hold off a port takes it.
        public readonly SortedDictionary<string, DateTime> LandingHolds = new SortedDictionary<string, DateTime>();
        // (Rework H3: after landing, the landing ships are empty of troops and must go to any friendly port to embark battalions
        // again) The landing ships whose battalions went ashore as a division: no lift (Invasions.Battalions) until they have lain in a
        // friendly port Invasions.ReembarkHours.
        public readonly List<EmptyLift> EmptyShips = new List<EmptyLift>();
        // ((Rework I5/I6, rounds I-3, I-6 and I-19) The player's beachheads won in a battle for a beach (Sim/Fronts/FrontOutcomes.Beachheads):
        // supplied over the beach until a land connection to a port of theirs exists (Sim/Fronts/LandFronts.GroupSupply), then forgotten.
        // Older saves have none: the field's default.
        public readonly List<Beachhead> Beachheads = new List<Beachhead>();
        // ((1.0.3, C4: a timer of 48 h to place a new floating harbour) By side, when it may order its next supply harbour
        // (Sim/Invasions.Harbour.cs: HarbourWaitHours after one is ordered; cleared when that one is broken off and refunded). Older saves have
        // none: no wait.
        public readonly SortedDictionary<string, DateTime> HarbourWait = new SortedDictionary<string, DateTime>();
        // (The ports taken from the sea lately, either side's (FrontOutcomes.OnCaptured), for the guards alone: they
        // answer one as they do a beachhead (LandBattle.Guards), for LandBattle.PortLandingHours. Not a beachhead: the port supplies its ground at
        // once, so one would be forgotten the next step (FrontOutcomes.Beachheads), and the Fronts window would count it. Older saves have none.)
        public readonly List<PortLanding> PortLandings = new List<PortLanding>();

        // (Rework H4, the FRONTS panel's "last 24 h of changes: cells and cities taken") The cells taken, by front, hour and taker, the last
        // TallyHours (the events keep the cities and bases; a cell each would crowd them out). Older saves have none: the field's default.
        public readonly List<FrontTally> Tallies = new List<FrontTally>();
        public const int TallyHours = 48;

        // (Rework I1c, rounds I-12 and I-13) The corps the map draws (Sim/Fronts/FrontCorps): the divisions attached to one, the enemy
        // formations identified, each corps' last hours, the divisions cut off since when. Older saves have none: the field's default, every
        // attachment made again and nothing identified until the next contact (the corps themselves come from campaign.json, by name).
        public readonly FrontCorpsState Corps = new FrontCorpsState();

        public void Tally(DateTime now, string frontId, string sideId)
        {
            if (frontId == null || sideId == null)
                return;
            DateTime hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, now.Kind);
            FrontTally tally = Tallies.LastOrDefault(t => t.Hour == hour && t.FrontId == frontId && t.SideId == sideId);
            if (tally == null)
                Tallies.Add(tally = new FrontTally { Hour = hour, FrontId = frontId, SideId = sideId });
            tally.Cells++;
            Tallies.RemoveAll(t => (now - t.Hour).TotalHours > TallyHours);
        }

        // The cells `sideId` took on a front since `since`.
        public int CellsTaken(string frontId, string sideId, DateTime since) =>
            Tallies.Where(t => t.FrontId == frontId && t.SideId == sideId && t.Hour.AddHours(1) > since).Sum(t => t.Cells);

        public BaseThreat Threat(string baseId) => Threats.FirstOrDefault(t => t.BaseId == baseId);

        // (H4) The front events a side may see (FrontEvent.SeenBy), oldest first.
        public List<FrontEvent> ForSide(string sideId) => Events.Where(e => e.SeenBy(sideId)).ToList();

        public void Add(FrontEvent e)
        {
            Events.Add(e);
            if (Events.Count > MaxEvents)
                Events.RemoveRange(0, Events.Count - MaxEvents);
        }
    }

    // (Rework H3) A base the line threatens: its holder warned at Since that the line is near, the ships in its port to sail by Deadline (24 h
    // on). Once its cell is taken (CellLost, by Taker) it falls at the deadline, unless its holder takes the cell back first; never before.
    internal sealed class BaseThreat
    {
        public string BaseId, FrontId, CellId, SideId;
        public DateTime Since, Deadline;
        // The line's distance when the warning was given (km, the nearest enemy-held cell's centre).
        public double DistanceKm;
        public bool CellLost;
        public string Taker;
    }

    // (Rework H4) The cells a side took on a front in one hour.
    internal sealed class FrontTally
    {
        public DateTime Hour;
        public string FrontId, SideId;
        public int Cells;
    }

    // (Rework H3) What a front event was.
    internal enum FrontEventKind
    {
        BaseThreatened,
        BaseFallen,
        CityTaken,
        CityRetaken,
        FrontOpened,
        FrontWon,
        ShipsLostInPort,
    }

    // (Rework H3) One front event: when, which front, what, the side that made it (the taker, the opener, the winner; the loser for ships
    // lost), the place's name, and its cell.
    internal sealed class FrontEvent
    {
        public DateTime When;
        public string FrontId, SideId, Name, CellId;
        public FrontEventKind Kind;
        // ((Rework H3: the fog rule explicit for H4) Who may see it: both sides (the line, the cities, a front opened or
        // won, a base fallen, the ships its captor caught there: all known to both), or SideId alone (its own base threatened).
        public FrontEventAudience Audience;

        public bool SeenBy(string sideId) => Audience == FrontEventAudience.Both || sideId == SideId;
    }

    internal enum FrontEventAudience
    {
        Both,
        OwnSide,
    }

    // (Rework H3) A landing ship whose battalions went ashore (landed at Since): back to its lift once it has lain in a friendly port since
    // InPortSince for Invasions.ReembarkHours (default while at sea or in no friendly port).
    internal sealed class EmptyLift
    {
        public int ShipId;
        public DateTime Since, InPortSince;
    }

    // (A port taken from the sea (FrontState.PortLandings): its cell, the side that landed, when.)
    internal sealed class PortLanding
    {
        public string CellId, SideId;
        public DateTime At;
    }

    // (Rework I5/I6) A beachhead (FrontState.Beachheads): its cell, side and name ("near Hamhung"), when it was won; Established once a landing
    // group has unloaded over the beach there Invasions.BeachUnloadHours (round I-2: "only landing ships unload over a beach, in 8 h"): then,
    // and only then, its over-the-beach line runs (round I-6: "no starting stock"). Aim: the enemy port its divisions push for (round I-3:
    // "away from a front it pushes for the nearest enemy port"; null: none on its land). Divisions: those its landings put ashore (ids).
    // ((Rework P6, package C, C3) HoldOnly: a game master's beachhead that only holds its ground, never aimed at a port (no Aim, never looked for
    // again: FrontOutcomes.Beachheads): a distraction's (it never marches on a depot, a yard or a major port), or a big landing's
    // with no port of his on its land (Ishikari Bay on Hokkaido). False in an older save and for every beachhead of the player's.)
    // ((1.0.3, C4: a temporary supply port like for beach landings, to give some supply for stranded troops from a supply
    // line from a friendly port, part of the order system) Harbour: a supply harbour (Sim/Invasions.Harbour.cs), not a landing:
    // the player's order for a group with landing or supply ships off a coast cell of his whose troops are cut off; kept here so it is supplied
    // over the shore exactly as an established beachhead is (LandFronts.GroupSupply, BeachLine) and ends as one does (FrontOutcomes.Beachheads:
    // the cell lost, or its ground joined to our supply). From the order on: HarbourGroupId the group setting it up, HarbourPaid the points
    // paid at the order (given back if it is broken off before it is set up; both 0 once set up). LandedAt: when ordered, when its unloading
    // began, then when it was set up. Never aimed (HoldOnly, the player's harbour the exception to the line above), no Divisions. False and 0
    // in an older save.
    internal sealed class Beachhead
    {
        public string CellId, SideId, Name;
        public DateTime LandedAt;
        public bool Established, HoldOnly;
        public string Aim;
        public readonly List<string> Divisions = new List<string>();
        public bool Harbour;
        public int HarbourGroupId, HarbourPaid;
        // ((1.0.3, C4: a timer of 48 h) The side's wait this harbour set as it was ordered (FrontState.HarbourWait): its
        // refund clears the side's wait only while it is still this one's. Null in an older save, and once set up.
        public DateTime? HarbourWaitUntil;
    }

    // (Rework H1b-2) A front's standing:a region's (its id) or a country's (its land-map name). A front is wherever enemy cells touch in it;
    // it is open while both sides hold cells of it (Sim/Fronts/FrontOutcomes), quiet once one side holds all of it.
    internal sealed class LandFrontState
    {
        // A region's id, or a country's name.
        public string Id;
        // (Rework H3) Fought over: both sides hold cells of it; since when.
        public bool Open;
        public DateTime OpenedAt;
        // (Rework I0, opening offensive) The side that opened it (a region's attacker at the start, the side landing or
        // spreading the fighting there): its divisions attack LandBattle.OpeningAttack the stronger there for OpeningDays from OpenedAt.
        public string Opener;
        // (Rework H3: a whole front won, the front closes; but a front always opens again if the territory behind is
        // enemy: never closed for good) Gone quiet (not Open) once one side holds every cell of it (FrontOutcomes.Quiet): that side, when;
        // cleared as it opens again. LostBy: the side that last paid the front's war-will blow for losing it (once a loss: paid again only
        // once it has won the front back in between).
        public string WonBy;
        public DateTime WonAt;
        public string LostBy;
        // (Rework H3: the opening side's reinforcement pool for that front then flows through the captured port, or the beachhead)
        // By side, the cell its reinforcements come in through while it holds it (LandBattle.ArrivalCell).
        public readonly SortedDictionary<string, string> Entries = new SortedDictionary<string, string>();
        // (Rework H2) Each side's standing orders on it, by side id (FrontSideState).
        public readonly SortedDictionary<string, FrontSideState> Sides = new SortedDictionary<string, FrontSideState>();
        // (H1b-2 fix: a country with several separate stretches gets them named apart) A country's front's stretches of contact
        // while it has two or more, each its name and a cell it holds to (Sim/Fronts/LandFronts.NameStretches).
        public readonly List<FrontStretch> Stretches = new List<FrontStretch>();

        public FrontSideState SideOf(string sideId)
        {
            if (!Sides.TryGetValue(sideId, out FrontSideState side))
                Sides[sideId] = side = new FrontSideState();
            return side;
        }
    }

    // A division (or a brigade): what it is (its template: its nation and type, Data/DivisionTemplateDefinition), where it stands and how it
    // is (strength, organisation). Strength and organisation from 0 to 100, as HoI4 shows them.
    internal sealed class DivisionState
    {
        // "land/<n>" (FrontState.NewDivisionId): campaign.json's order of battle 1, 2, ..., the new ones further on.
        public string Id;
        public string Name, SideId, Nation, Type;
        public bool Brigade;
        // Its cell's id (LandCell.Id).
        public string CellId;
        // % of its establishment; and its organisation (its template's at full).
        public double Strength, Organisation;
        // (Rework H2) On its way to a neighbouring cell (its id), arriving then; null when standing. It holds its own cell until it arrives.
        public string MovingTo;
        public DateTime ArrivesAt;
        // (Rework H2) The enemy cell it attacks across the edge between them; null when not attacking.
        public string Attacking;
        // (Rework H1b-2) Sent to another front by its side's AI (LandBattle.Redeploy): the cell it marches to through its own ground, a cell
        // at a time; null once there (or never sent).
        public string MarchTo;
        // (Front AI FA1, LandBattle.Transfers) The hours left of its march (0: none or a save from before), when it was last sent from one front
        // to another (not sent again for LandBattle.TransferKeepHours), and whether it is a territorial (raised for its own district, it stays
        // on its front).
        public int MarchHoursLeft;
        // (FA1) Its way still to go (cell ids; null: none yet, searched as it sets out): saved, so a loaded save walks it too.
        public List<string> MarchPath;
        // ((LandBattle.MarchToStretchOn) Sent to an empty or new stretch of a front: its march is over only at MarchTo itself,
        // not as it enters MarchTo's theatre. False otherwise, and in an older save.)
        public bool MarchWhole;
        public DateTime LastTransfer;
        public bool Territorial;
        // (K4) The centre of the sector it held at the last hour (LandBattle.Sectors; null: none): its stretch
        // and its place along it next hour, so the sectors' cuts stay put (and a loaded save cuts the same).
        public string SectorCentre;
        // (Rework I0: a pocket cut by the war) It has stood in a group of its side's cells with a land source or a port
        // of its own (LandFronts.CutOff false) at some hour: only such a division, cut off since, surrenders (LandBattle.Recover); one never
        // supplied (an island army with no port, a beachhead) only drains slowly. False in a save from before it: none surrenders until
        // supplied once.
        public bool WasSupplied;
        // (Front AI FA5) The capital or port it guards (its cell's id; Sim/Fronts/LandBattle.Guards), null: none.
        public string GuardOf;
        // (Rework I0) Exploiting a breakthrough (LandBattle.Exploit): the cell its bound ends at, driven into a cell at a time as it arrives
        // (LandBattle.Arrivals); null otherwise.
        public string ExploitTo;
        // ((1.0.1 package 5: attacking units do not recover unless they have stopped attacking for a while) The last hour
        // it was an attacker in a cell's fight (LandBattle.Fight): no organisation comes back until LandBattle.AttackRestHours after it
        // (LandBattle.Recover). Default (never attacked; a save from before it): none held back.)
        public DateTime LastAttack;
        // ((1.0.1 package 5, "divisions travel: by land if they can, else by sea") Marching to the port it embarks at (SailFrom, a base id) to sail
        // for SailTo (LandBattle.Travel): it embarks as its march ends. Null otherwise, and in an older save.
        public string SailFrom, SailTo;
        // ((LandBattle.BeachLandingOn) Sailing for its side's beachhead on this cell: SailTo is the port its line over the beach
        // runs from, and it lands over the beach. Null otherwise, and in an older save.)
        public string SailBeach;
        // ((Rework I0, optimised) Not saved: the land map's index of CellId as last looked up (LandBattle.CellOf),
        // good while CellId is that same string.)
        // Guest-only display values. Never synthesize orders or save them in the campaign.
        [NonSerialized] internal Sim.FormationStatus? Presented;
        [NonSerialized] internal string DisplayCorps;
        [NonSerialized] internal string CellIdLooked;
        [NonSerialized] internal int CellIndexLooked;
        // (Likewise its template, LandBattle.Template, while its nation and type are those same strings.)
        [NonSerialized] internal string TemplateNation, TemplateType;
        [NonSerialized] internal object Template;

        public override string ToString() => $"{Name} ({SideId} {Nation} {Type}{(Brigade ? " brigade" : "")}) at {CellId}, {Strength:0}% / org {Organisation:0}";
    }

    // (Rework I1c, rounds I-12 and I-13) What the corps counters keep (Sim/Fronts/FrontCorps), all sorted so a save written twice is the same to
    // the byte:
    // - Attached: by division id, the corps a division with none of its own in campaign.json was attached to (a territorial, a reinforcement,
    //   a landing's division), and the front it stood on then: it stays with that corps until it stands on another front (round I-13).
    // - Identified: "<viewer side>/<corps id>", the enemy formations a side has named (one of their divisions once in contact with its line or
    //   seen by its recce); never forgotten.
    // - History: by corps id, its last hours (CorpsHistory, at most FrontCorps.HistoryHours).
    // - CutOffSince: by division id, the hour a division was first found cut off in this pocket (gone once it is supplied again).
    internal sealed class FrontCorpsState
    {
        public readonly SortedDictionary<string, CorpsAttachment> Attached = new SortedDictionary<string, CorpsAttachment>(StringComparer.Ordinal);
        public readonly SortedSet<string> Identified = new SortedSet<string>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, CorpsHistory> History = new SortedDictionary<string, CorpsHistory>(StringComparer.Ordinal);
        public readonly SortedDictionary<string, DateTime> CutOffSince = new SortedDictionary<string, DateTime>(StringComparer.Ordinal);

        public bool IsIdentified(string viewer, string corpsId) => Identified.Contains(viewer + "/" + corpsId);
    }


    // (Rework I1c) A division's attachment: its corps, and the front it was made on.
    internal sealed class CorpsAttachment
    {
        public string Corps, Front;
    }

    // (Rework I1c, the 72 h trend and the tooltip's 24 h change) A corps' hourly figures, the last hour's last, whole per cent (its
    // divisions' strength, organisation as a share of full, and supply, weighed by size): Last the hour of the last; at most
    // FrontCorps.HistoryHours of them.
    internal sealed class CorpsHistory
    {
        public DateTime Last;
        public readonly List<int> Strength = new List<int>(), Organisation = new List<int>(), Supply = new List<int>();
    }

    // (A side's standard production (Sim/Fronts/LandBattle.Production.cs): the share of its next division (1 makes it), the
    // divisions made so far (its place in the side's mix), and its living divisions as first counted (the soft cap's base; 0 in an older
    // save: counted when first needed).)
    internal sealed class ProductionState
    {
        public double Progress;
        public int Made;
        public int StartCount;
    }

    // (Rework H2) A pool's progress: the divisions come, and the share of the next one (1 brings it).
    // (Since the pools went, only a "wave" entry's (REFORGER) is used: WaveFrom, the hour its wave started (its front open;
    // default until then and in an older save).)
    internal sealed class FrontReinforcementState
    {
        public int Arrived;
        public double Progress;
        public DateTime WaveFrom;
        // ((Rework P8, package R2) A "byConvoy" entry the game master runs (AI/TroopConvoys): Convoyed once the troop convoys carry it (at once in
        // a new game; in an older save once the division its timer had under way has come, Progress back at 0); Sailed, the divisions dealt with
        // (those that came before, then one per convoy sailed: sunk or arrived alike, back by one for a convoy that turned home whole); NextSail,
        // when the next may sail (default: at once); Underway, the convoys at sea; Credits, the divisions their arrivals brought, waiting for
        // the land war to bring them in (LandBattle.Arrive). All empty or default in an older save.)
        public bool Convoyed;
        public int Sailed;
        public DateTime NextSail;
        public readonly List<TroopConvoyRecord> Underway = new List<TroopConvoyRecord>();
        public readonly List<TroopCredit> Credits = new List<TroopCredit>();

        // (R2) Whether the troop convoys carry this entry now: once its timer has nothing under way (Progress 0), they do from then on, the
        // divisions already come counted as dealt with.
        public bool ConvoyMode()
        {
            if (!Convoyed && Progress <= 0)
            {
                Convoyed = true;
                Sailed = Math.Max(Sailed, Arrived);
            }
            return Convoyed;
        }
    }

    // ((Rework P8, package R2) A troop convoy at sea: its group, the unit it carries (its name as the land war will give it, and its type) and
    // the port it sails for; where it was last seen by its own side (each plan, AI/TroopConvoys.Watch: the sunk notice's place;
    // null in an older save, then its port's).)
    internal sealed class TroopConvoyRecord
    {
        public int GroupId;
        public string Unit, Type, ToBaseId;
        public Geo.GeoPoint? LastAt;
        // ((1.0.1 package 5) The game master's, every one since this package: its division comes ashore at the port it reaches (LandBattle.LandLifted),
        // then travels on as any (LandBattle.Travel.cs). False in an older save (brought in where its pool came, as before).)
        public bool Lift;
    }

    // ((Rework P8, package R2) A division a troop convoy landed: its name, type and the share of its merchants that arrived (its strength x100).)
    // ((1.0.1 package 5) BaseId: the port such a convoy (TroopConvoyRecord.Lift) put it in (LandBattle.LandLifted brings it ashore there); null for
    // the others and in an older save: brought in where its entry's pool comes, as before.)
    internal sealed class TroopCredit
    {
        public string Unit, Type;
        public double Share;
        public string BaseId;
    }

    // ((1.0.1 package 5: the game spawns divisions and moves them around like HoI4) A division at sea (FrontState.
    // Voyages): aboard the troop convoy GroupId (0: not sailed yet, AI/TroopConvoys sails it at the land war's next hour), from the port FromBaseId
    // for ToBaseId; where its convoy was last seen (the sunk notice's place). Share: what of its convoy's merchants came in (-1 while at sea; a
    // convoy that could not sail or was dispersed brings it back ashore at its own port whole): LandBattle.Disembark brings it ashore then.
    internal sealed class DivisionVoyage
    {
        public DivisionState Division;
        public int GroupId;
        public string FromBaseId, ToBaseId;
        public Geo.GeoPoint? LastAt;
        public double Share = -1;
        // ((Package 5) Not sailed before SailAfter (a convoy refused: tried again later, LandBattle.VoyageRetryHours); the
        // sailings refused so far (LandBattle.VoyageTries: then back ashore at its own port, or, that port off the land map, struck off). Default
        // and 0 in an older save.)
        public DateTime SailAfter;
        public int Tries;
        // ((LandBattle.BeachLandingOn) For its side's beachhead on this cell: its convoy sails for ToBaseId, the port the
        // beachhead's line over the beach runs from (LandFronts.BeachLine), and it comes ashore over the beach, as the beachhead's supply does;
        // the beachhead gone or no longer established by then, at the port as any. Null otherwise, and in an older save.)
        public string BeachCellId;
    }

    // (Rework H2) A side's standing orders on a front (Sim/Fronts/LandBattle.Plan, Deploy): holding (gone over to the defence
    // under half supply, back to the attack only past LandBattle.ResumeAbove: no hourly flip-flop); and where its reserve gathers, since
    // when (kept for at least LandBattle.ReserveKeepHours unless lost: no wandering); (Front AI FA3) how boldly it attacks there (kept with a
    // band, LandBattle.Level: no hourly flip-flop either).
    internal sealed class FrontSideState
    {
        public bool Holding;
        public string ReserveCell;
        public DateTime ReserveSince;
        public FrontAggression Aggression;
        // (Front AI FA2) The cell its offensive there aims at (null with none: LandBattle.PickObjective), the fewest cells it has had left to
        // it and when it got that close (no new cell for LandBattle.ObjectiveGiveUpHours: given up); those it gave up, until when they are
        // skipped.
        public string Objective;
        public int ObjectiveCells;
        public DateTime ObjectiveSince;
        public Dictionary<string, DateTime> SkippedObjectives = new Dictionary<string, DateTime>();
        // (Front AI FA4) The corridor across a bulge's neck its two arms close (its cells' ids, null with no pincer: LandBattle.UpdatePincer), the
        // fewest of them it has had left to take and when (no new one for LandBattle.PincerGiveUpHours: given up), a cell inside and one
        // outside what it would cut off (parted: closed); the bulges it gave up (a corridor's middle cell), until when they are skipped.
        public List<string> Pincer;
        public int PincerCells;
        public DateTime PincerSince;
        public string PincerInside, PincerOutside;
        // (The arm, 0 or 1, each division of the reserve belongs to for the pincer's life.)
        public Dictionary<string, int> PincerArms = new Dictionary<string, int>();
        public Dictionary<string, DateTime> SkippedPincers = new Dictionary<string, DateTime>();
    }

    // (Front AI FA3: HoI4's three levels) How boldly a side attacks on a front, from its strength
    // there against the enemy's (LandBattle.Plan): balanced (the default, and an older save's), careful (clearly weaker), rush (clearly
    // stronger).
    internal enum FrontAggression
    {
        Balanced,
        Careful,
        Rush,
    }

    // (H1b-2 fix round) A stretch of a country's front: its name ("Norway (south)", "Turkey (Istanbul)") and the cell it was last anchored
    // to (one of its contact cells, the nearest the one before: the stretch is followed as the line moves).
    internal sealed class FrontStretch
    {
        public string Name, Anchor;
    }

    // (Front AI FA6) A pocket fighting its way out (Sim/Fronts/LandBattle.Breakouts): its side, its divisions at the last look (how it is known again,
    // pockets having no number that lasts), its ways out and the first cells of those given up.
    internal sealed class Breakout
    {
        public string SideId;
        public readonly SortedSet<string> Divisions = new SortedSet<string>(StringComparer.Ordinal);
        public readonly List<BreakoutWay> Ways = new List<BreakoutWay>();
        public readonly SortedSet<string> Closed = new SortedSet<string>(StringComparer.Ordinal);
    }

    // One way out: the cells to cross from the pocket on, the supplied cell of its side's at the far end, the fewest left to take so far and since when,
    // the divisions on it.
    internal sealed class BreakoutWay
    {
        public readonly List<string> Cells = new List<string>();
        public string Home;
        public int Left;
        public DateTime Since;
        public readonly SortedSet<string> Divisions = new SortedSet<string>(StringComparer.Ordinal);
    }

    // A side's rail pieces as last counted (FrontState.RailCounts): each node's piece (-1: none), each piece's worth.
    internal sealed class RailCount
    {
        public readonly List<int> Pieces = new List<int>();
        public readonly List<double> Worth = new List<double>();
    }

    // A front's depth, in cells and by the ground, as first measured (FrontState.Paces).
    internal sealed class FrontPace
    {
        public int Depth;
        public double GroundDepth;
    }

    // (Rework H2) A named convoy that arrived at a port feeding an army: its side's supply through that port raised by Share × the boost
    // until Until.
    internal sealed class FrontSupplyBoost
    {
        public string SideId, BaseId;
        public double Share;
        public DateTime Until;
    }

    // ((Rework G10) One running effect on a side's divisions (Sim/Fronts/FrontEffects): its kind (effects of one kind don't stack), which of its kind it is (a port's id: put on
    // again it is renewed, not added), the side it weakens, the front it is on and its cells (their ids, sorted; null: the whole front), what multiplies that side's attack and
    // defence there, and when it ends.)
    internal sealed class FrontEffect
    {
        public string Kind, Key, SideId, FrontId;
        public List<string> Cells;
        public double Factor;
        public DateTime Until;
        // ((Stage B) Kind "air": how many aircraft reached the front in this arrival: FrontEffects adds the arrivals running up, FrontEffects.AirFull at most, instead of taking the lowest factor.)
        public int Aircraft;
    }

    // ((Rework G10) A squadron of the player's put on a land front in AIR OPS, flying there by itself each day (Sim/FrontSupports). A field's squadron
    // (SquadronId, BaseId its field) or a carrier's aircraft of one type (CarrierHullId). Which order it serves and which front, what flies and how many, the callsign asked for, when it is next off,
    // the sortie arming or in the air (ids, 0: none), the place over the front it last flew to, and the reason it could not launch last (null: none).)
    internal sealed class FrontSupport
    {
        public int Id, OrderId;
        public string FrontId;
        public string BaseId;
        public int SquadronId, CarrierHullId;
        public string UnitIni, LoadoutName, Callsign;
        public int Count;
        public DateTime NextLaunch;
        public int PendingId, FlightId;
        public GeoPoint Point;
        public string Trouble;
        // ((1.0.1 frontSupport, 2c) Its last sortie's aircraft (ids), and a carrier's back aboard cooling down until RestUntil: what
        // FrontSupports.Reserved counts as held already. Empty in an older save.)
        public List<int> SortieIds = new List<int>();
        public int RestCount;
        public DateTime RestUntil;
    }
}
