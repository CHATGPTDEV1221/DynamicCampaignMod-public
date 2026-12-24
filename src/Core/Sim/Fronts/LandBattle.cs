using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // What a side's army on a front is doing (LandBattle.Plan): pushing (the front's attacker), holding and counter-attacking where its odds
    // are best (the other side), or holding only (its supply under DefensiveBelow).
    internal enum FrontPosture
    {
        Push,
        Counter,
        Hold,
    }

    // (Rework H2; H1b-2: the land
    // war covers the whole map, like HoI4; the hourly battle steps only the cells near a front) The land war's fighting, stepped once a
    // game hour (LandFronts.Update): HoI4-lite and hourly, every 1 h there can be some change; not as complex or
    // historically accurate as HoI4. No Unity, seeded by the campaign's seed and the hour.
    //
    // THE ACTIVE SET (H1b-2). Each hour the cells next to an enemy cell (LandFronts.Contact, kept as cells change hands) are grouped by their
    // front (their region, else their country: LandFronts.FrontKey); each front with contact gets a theatre: its region's cells if it is one
    // (as H2's fronts: Korea, the Central Front), and the cells within TheatreHops of its contact (by land, whoever holds them), each cell
    // claimed by one theatre only, the regions first. A theatre with no division in it is left alone. Only the theatres' divisions are
    // planned for, only their cells searched; the divisions elsewhere (the rear) only recover, march when sent (Redeploy) and come in as
    // reinforcements. So the 40,000 quiet cells deep in China or Australia cost nothing: no cell is visited unless it is in a theatre, a
    // division stands on it, or a cell changes hands (the supply groups, LandFronts.Relabel).
    //
    // MOBILE FRONTS (Rework I0: the front is more dynamic and doesn't resemble a WW1 front, the campaign
    // doesn't last that long anymore; the H land war rebalanced on purpose, no overextension rule):
    //   - TEMPO: a clearly superior side (3:1, supplied) overruns a Korea-sized front in about 4-5 days (Pace; the fronts' relative tempos
    //     kept, the Central Front a little longer for its depth). ((1.0.1 package 5: all at half speed) About twice that now.)
    //   - BREAKTHROUGHS (Exploit, ExploitOn): a cell taken in a fight whose attackers include a supplied armoured or mechanised division
    //     with ExploitOrgShare of its organisation left is exploited: that division follows into it and drives on, a cell at a time at its
    //     pace (no jump), up to ExploitCells deep along the axis of attack (from its cell to the one taken, within
    //     ExploitCone), through the enemy's cells with no division, no screen and no garrison, never into mountains nor off the broken cell's
    //     front and theatre, taking them while supplied (a screen, whatever its organisation, stops it); and (the mopping
    //     up) one walking into an empty enemy cell pursues the same way.
    //   - ENCIRCLEMENTS (Recover): a division whose group of cells is cut off (LandFronts.CutOff: no land source, no port of its side's
    //     serving it) after it was supplied (DivisionState.WasSupplied: pockets cut by the war; an island army with no
    //     port of its own, a beachhead not yet linked to a port, never) loses its organisation over CutOffHours and surrenders at none
    //     ("surrendered, cut off"): pockets form as the line is cut (LandFronts.Relabel) and collapse in about three days, fighting their way
    //     out meanwhile (Front AI FA6, LandBattle.Breakouts.cs).
    //   - FIGHTING WITHDRAWALS (Retreat, WithdrawTo): a broken defender falls back up to WithdrawCells through its side's cells of its front,
    //     behind the line (no enemy cell about it, supplied, not under attack, the farthest), into a cell short of FrontageDivisions of its
    //     own, to form a new line there; destroyed only with no cell of its own to go to.
    //   - MASS (Plan, Deploy): each side's line is held thinly (the sectors) and its reserve, armour and mechanised first (Sectors), is its
    //     mass: where it pushes or counter-attacks, sent to its point of attack (its Schwerpunkt: the enemy cell with the best odds on its own
    //     front, PointOf), FrontageDivisions to each of its cells about it; else a cell behind its most threatened line cell (H2's). So points
    //     of attack punch through and quiet stretches stay quiet. Pushing, its divisions holding no sector go to the enemy's empty cells by its
    //     ground no division of its stands by (Plan, 2b).
    //   - THE OPENING OFFENSIVE: the side opening a front (LandFrontState.Opener: a region's attacker
    //     at the start, LandFronts.Start; the side landing, taking a port or spreading the fighting there, FrontOutcomes) attacks there
    //     OpeningAttack the stronger for OpeningDays (Openings, AttackOn); the other side's divisions there stand at OpeningOrganisation of
    //     their organisation as it opens (Surprise).
    //
    // TEMPO (6 cells in Korea are not the same as 6 cells in Europe). Each front's depth is measured on its own ground once, when it
    // is first fought over (MeasureKey): a region with an attacker as H2's fronts (the farthest of the defender's start cells in it from the
    // attacker's, pockets aside, through the defender's own, each cell crossed counted as its TerrainDefence: GroundDepth; in plain cells,
    // Depth); any other front (a region without a line, a country) by half the width of its largest piece of land. Its "tempo" (days: the
    // region's, the country's, 30 by default) is the time a well-supplied, clearly superior side takes to overrun that depth. So a cell is
    // worth CellHours = Pace x tempo x 24 / GroundDepth hours of fighting there, and everything that sets the pace is a share of it: the
    // organisation a fight wears off an hour is OrgUnit / CellHours; a division walks a cell in CellHours x MoveShare x its real distance
    // over CellKm (neighbours are 22-29 km apart, two hexes apart about 50: LandFronts.NextKm); organisation comes back in CellHours x
    // RecoverShare; strength over the tempo. Pace is H2's, tuned so that 3 to 1 overruns Korea in about 27 days of its 30; the Central
    // Front took about 66 of its 45 from the Rhine start, blue's Baden pocket beyond the depth measured: to tune
    // in game (LandCombatTests.AFrontFallsInAboutItsTempo). (With the sectors, Pace unchanged,
    // Korea 25 days, the Central Front 34: its line no longer holds out in bunches, a thin sector going at once when its holder breaks.)
    // (Rework I0: a clearly superior side (3:1, supplied) overruns a Korea-sized front in about 4-5 days) Pace 1.5 ->
    // 0.2 with the breakthroughs, pursuits, pockets and withdrawals below: Korea at 3:1 in 3.7-4.1 days, the Central Front 5.9-7.5 over four
    // seeds (a cell 7.3 h and 13.1 h); and the replacements nearer the fighting (ReplaceShare 1 -> 0.3: an army worn in a few days of
    // fighting no longer took a month to fill up, the Central Front's attacker ran dry short of the Rhine at 1; at 0.12 the beaten side
    // refilled in three days and held on).
    // (1.0.1 package 5: all at half speed, a general rule) Pace 0.2 -> 0.4: every front at half that speed, a cell
    // twice the hours, Korea at 3:1 in about twice those days (LandCombatTests.AFrontFallsInAboutItsTempo). (The same package: 24 h
    // plus a slower recovery.) Organisation comes back in CellHours x RecoverShare 2 (half), and not at all within AttackRestHours of a
    // division's last attack (DivisionState.LastAttack).
    // Moves, fights and recovery in a theatre go by its front's pace.
    //
    // A FIGHT (Fight, each attacked cell, each hour), H2's:
    //   attack  = sum over the attackers engaged (the best, up to FrontageDivisions: a brigade a third) of
    //             attack x size x strength% x SupplyFactor x armour's terrain penalty
    //   defence = sum over the defenders engaged (the best, up to FrontageDivisions: those in the cell, or its screeners at ScreenShare) of
    //             defence x size x strength% x SupplyFactor x TerrainDefence (hills 1.3, mountains 1.6, urban x1.5 more),
    //             plus its garrison's (H1b-2: GarrisonOf x TerrainDefence x SupplyFactor, while it has organisation)
    //   ratio r = attack / defence;  odds = sqrt(r), r kept within 1/MaxRatio..MaxRatio;  noise 0.8-1.2 each, seeded
    //   each defender loses organisation  OrgUnit / CellHours x odds   (a screener ScreenShare of it; the garrison as a defender),
    //   each attacker loses organisation  OrgUnit / CellHours / odds,
    //   and strength StrengthPerOrg per point of organisation lost (the attacker AttackerLosses times that). A defender at no organisation
    //   retreats (RetreatStrengthLoss; Rework I0: up to WithdrawCells, a fighting withdrawal) to a cell of its own behind the line; with no
    //   cell of its own about it, it is destroyed (cut off). An attacker under BreakOffShare of its organisation breaks off. An attacked
    //   cell with no defender left in it nor screening it and no garrison is taken and the freshest attacker follows into it (Rework I0: or an armoured or mechanised one exploits, Exploit); then the loser's
    //   empty, unscreened, ungarrisoned cells around it with a majority
    //   of the taker's cells about them fall too (Smooth: no holes in the line).
    //
    // GARRISONS (H1b-2: divisions where the war starts, plus light garrisons over the rest of each country). Not counters: each
    //   cell of a country away from the regions where the war starts ("startFront") has a garrison of the country's "garrison" defence
    //   while its start owner holds it, at GarrisonOrg organisation: a cell with one is defended (attacked, not walked into, never handed
    //   over by Smooth), its garrison worn as a defender until it has none; taken, it is gone; back in its home side's hands and out of
    //   contact, it comes back over GarrisonRecoverHours.
    //
    // SUPPLY (LandFronts: a side's group of joined cells, its country's land supply from its sources plus its best port, at most 1).
    //   SupplyFactor = SupplyFloor + (1 - SupplyFloor) x supply multiplies attack and defence; recovery and replacements go by supply; out
    //   of supply in a theatre, organisation and strength drain slowly (OrgDrainShare, StrengthDrainShare of the tempo) and no replacement
    //   comes.
    //
    // THE AI, both sides (by doctrine and supply), H2's on each theatre (Plan, Deploy): the front's attacker (its region's "attacker", else
    //   the side on the other's country there) pushes, the other holds and counter-attacks at its level's odds (Front AI FA3: Bars, Level;
    //   rushing, it pushes too) and retakes its own
    //   empty ground; either holds only under DefensiveBelow supply, back to the attack from ResumeAbove (FrontSideState.Holding); a
    //   quarter in reserve; (no gaps: divisions hold sectors) the rest hold the line in sectors (Sectors,
    //   FrontSectors: each its frontage of line cells, infantry 3, armour 2; wider and more thinly screened when too few), every cell of a
    //   sector screened by its holder (ScreenOf: ScreenShare x the sector's share) once it stands in or next to it, so nothing is walked into;
    //   a second division where a sector is threatened, three massed by the main targets; the reserve a cell behind the main effort.
    //   (H1b-2) And every RedeployHours (Redeploy) each side sends its rear divisions joined by its own land to a theatre where
    //   the enemy outnumbers it (a landing behind the lines: the defender's AI sends divisions to a new front), nearest first; they
    //   march a cell at a time through their own ground (March) until they are in it. (Rework I1b: the fronts are
    //   filled with divisions like HoI4, dynamic, not a WW1 line: a thin line and mass) Also
    //   where its line there is not held even thinly, outnumbered or not: a stretch with no holder, or a sector wider than ThinLineWidth
    //   times its holder's frontage (ThinLine, by piece of its own land: a pocket's shortfall made up only by what can reach it; those
    //   marching there counted); and what no rear division joined to it by land can make up, its countries' territorial reserves raise on
    //   the spot, supplied (Territorials: campaign.json's "territorials", second-line infantry at 60 %, a country one a TerritorialHours on
    //   a front at most, on the cells that are short). (A thin line and mass; I1b) The reserve
    //   (ReserveShare) stays out of the count on purpose: it is the mass behind the thin line. No other rule of the fighting changed.
    //
    // REINFORCEMENTS (Reinforce): a region's pools while its front is open (H2's), a country's pools while an enemy division stands on its
    //   ground (H1b-2): a division every "everyDays" x 24 hours at full supply (none out of supply), into its theatre's main supplied group
    //   (or the landing's beachhead, LandFrontState.Entries), nearest the line but at least two cells from the enemy. ((1.0.1 package 5: the
    //   game spawns divisions and moves them around as in HoI4) Every region's schedule now runs whatever its front's
    //   state: spawned at home, then by land or by sea to where it is needed (LandBattle.Travel.cs).)
    //
    // EVENTS (LandFronts.CellTaken, DivisionDestroyed, DivisionArrived) are queued during a step and raised once it is over (H3
    // may change holders and bases in them).
    internal sealed partial class LandBattle
    {
        // Tempo: a front's depth at least MinDepth cells.
        public const int MinDepth = 3;
        // (See the class) H2's Pace, the one constant the tempo test tunes, the same for every front ((Rework I0) 1.5 -> 0.2: 4-5 days).
        // ((1.0.1 package 5, after the 30-day opening runs: all at half speed, a general rule rather than
        // many per-campaign patches) 0.2 -> 0.4: every front of every campaign at half speed, no campaign's tempo touched.)
        public const double Pace = 0.4;
        // The fight (see the class). OrgUnit: a mid-1980s division's organisation at full, about (the templates' 55-80).
        // ((Rebalance trial: the land war a bit more equal, less of a landslide and more
        // back and forth) MaxRatio 4 -> 2.5 (the odds' cap 2 -> 1.58: the stronger side wears the weaker 2.5 times as fast as itself at
        // most, not 4), AttackerLosses 1.2 -> 1.4 (an advance costs more), ReplaceShare 0.6 -> 0.4 below (worn divisions refill half as
        // fast again).)
        // ((1.0.4, after each real campaign's land war was run alone over 90 days under seven sets: midway on all three)
        // Midway between 1.0.3's and the trial's: MaxRatio 3.25 (the odds' cap 1.8), AttackerLosses 1.3, ReplaceShare 0.5 below (a full
        // refill takes half the front's tempo: 15 days in Korea; ReplaceShare is the share of the tempo a refill TAKES, so 0.6 was the
        // slower one, 18 days, and the trial's 0.4 the faster, 12). Measured, red's share of the front's ground at day 0 and day 90,
        // three seeds: Hold the Gap's Central Front 66 % to 100 % (red's by about day 75 in each; 65 % under the trial's numbers, red's
        // by day 60 under 1.0.3's), Red Tide's Korea 56 % to 51 % (42 %; 98 %), Red Storm Rising's Central Front 32 % to 53 % (22 %; 75 %).)
        public const double MaxRatio = 3.25, OrgUnit = 65, StrengthPerOrg = 0.3, AttackerLosses = 1.3;
        public const double ScreenShare = 0.5, FrontageDivisions = 3, RetreatStrengthLoss = 3, DestroyedBelow = 5;
        // Terrain (hills and mountains favour the defender, urban strongly so), and armour's attack there.
        public const double HillsDefence = 1.3, MountainsDefence = 1.6, UrbanDefence = 1.5;
        public const double HillsArmourCut = 0.2, MountainsArmourCut = 0.4, UrbanArmourCut = 0.3;
        // Supply: attack and defence at SupplyFloor of their worth out of supply.
        public const double SupplyFloor = 0.4, ConvoyBoost = 0.25, ConvoyBoostHours = 72;
        // The AI (either side goes over to the defence when its supply falls below about 50 %, and keeps about a quarter in reserve).
        public const double DefensiveBelow = 0.5, ReserveShare = 0.25;
        public const double ResumeAbove = 0.6, ReserveKeepHours = 12;
        // (MinAttackStrength: (Front AI FA3) now the rear's bar only (Redeploy); an attack's bars go by the side's level, Bars.)
        public const double BreakOffShare = 0.25, AdvanceOrgShare = 0.3, MinAttackStrength = 30;
        // (Front AI FA3: HoI4's exact bars) A side's level on a front (FrontAggression) from its
        // strength there against the enemy's (StrengthRatio): careful under CarefulBelow, rush over RushAbove (RushAboveWeak against an enemy
        // whose organisation is under WeakOrgShare of full: HoI4's "easy target"), balanced between; each kept until the ratio is LevelBand
        // past its threshold the other way. Careful and balanced, a side opens new attacks only while ReadyShare of its divisions there
        // standing still are fresh by its bars (its attacks under way go on): offensives in waves; rushing, always.
        public const double CarefulBelow = 0.6, RushAbove = 1.5, RushAboveWeak = 1.2, LevelBand = 0.1, WeakOrgShare = 0.5, ReadyShare = 0.5;
        // ((Rework I0) ReplaceShare 1 -> 0.3: see the class, TEMPO.)
        // ((1.0.1 package 5, with Pace 0.2 -> 0.4: all at half speed, a general rule) ReplaceShare 0.3 -> 0.6: the replacements go
        // over the tempo, not the pace, so with Pace alone doubled the fighting wore half as fast while the replacements came as fast as
        // before, and Korea at 3:1 was not overrun in 90 days (was 5.5-6.3); with both, Korea 10-12 days, the Central Front 10-13: half.)
        // ((1.0.1 package 5: 24 h plus a slower recovery) RecoverShare 1 -> 2: organisation comes back at half the rate
        // (by the front's pace: with Pace 0.4 a quarter of 1.0's an hour); and a division that attacked gets none back until AttackRestHours
        // after its last attack (DivisionState.LastAttack: attacking units do not recover unless they have stopped attacking for a
        // while). A defender not fighting recovers as before, at the slower rate.
        public const double RecoverShare = 2, ReplaceShare = 0.5, OrgDrainShare = 0.25, StrengthDrainShare = 1;
        public const double AttackRestHours = 24;
        public const double FootMoveShare = 0.25, MechanisedMoveShare = 0.15, HillsMove = 1.3, MountainsMove = 1.6, ContestedMove = 2;
        // (H1b-2) A theatre: the cells within TheatreHops of its contact. The garrisons (see the class). The rear: sent every RedeployHours,
        // its marches searched over MarchSearch cells at most, its organisation back in RearRecoverHours.
        public const int TheatreHops = 6, MarchSearch = 30000;
        public const double GarrisonOrg = 40, GarrisonRecoverHours = 168, RedeployHours = 6, RearRecoverHours = 48;
        // (Rework I1b) A territorial division's strength as it is raised (%), and the hours between two of a country's on one front.
        public const double TerritorialStrength = 60, TerritorialHours = 12;
        // (Rework I1b: dynamic, not a WW1 line) A sector counts as held while it is at most this many times its holder's
        // frontage wide (FrontSectors.FrontageCells): the thin line the rear and the territorials fill up to, no more.
        public const int ThinLineWidth = 2;
        // A front without a region's start line: its depth measured on its cells within MeasureHops of its contact, kept
        // within MinGround..MaxGround (a cell 36-90 h at a tempo of 30 at H2's pace; Korea's 55; (Rework I0) at Pace 0.2, 4.8-12 h,
        // Korea's 7.3; (1.0.1 package 5) at Pace 0.4, 9.6-24 h).
        public const int MeasureHops = 40;
        // The reserve's choice by bands of strength (Sectors): fewer swaps, stable sectors.
        public const double ReserveBand = 10;
        public const double MinGround = 12, MaxGround = 30;
        // (Rework I0: breakthroughs, encirclements, fighting withdrawals) A breakthrough's depth in cells (the one taken
        // and those beyond it), the cosine off its axis it may turn by, the organisation share its exploiter needs; a pocket's hours from
        // full organisation to its surrender; a broken defender's withdrawal, in cells at most.
        public const int ExploitCells = 3, WithdrawCells = 3;
        // ((Fix, E5) A pocket's hours to its surrender 120, from 72.)
        public const double ExploitCone = 0.5, ExploitOrgShare = 0.3, CutOffHours = 120;

        // (Rework I0: opening offensive) The side opening a front (LandFrontState.Opener) attacks OpeningAttack the
        // stronger there for OpeningDays from its opening; the other side's divisions there stand at OpeningOrganisation of their
        // organisation as it opens (Surprise).
        public const double OpeningAttack = 0.3, OpeningDays = 7, OpeningOrganisation = 0.7;

        // A front's theatre for the hour.
        internal sealed class Theatre
        {
            public int Index;
            public LandFronts.FrontKey Key;
            public readonly List<int> Cells = new List<int>();
            public readonly List<DivisionState> Divisions = new List<DivisionState>();
            public string Attacker;
            public double CellHours;
            // ((Rework I0) Its cells' hash for the sectors' cache (PlanSectors), worked out once.)
            internal (ulong, ulong) CellsHash;
        }

        private readonly LandFronts _f;
        private readonly CampaignState _state;
        private readonly LandMap _map;
        private readonly int _n;
        private readonly string[] _sides;
        private readonly Dictionary<(string, string), DivisionTemplateDefinition> _templates = new Dictionary<(string, string), DivisionTemplateDefinition>();

        // Worked out each step (Prepare): the divisions standing in each cell, the theatres.
        private readonly List<DivisionState>[] _at;
        private readonly List<int> _occupied = new List<int>();
        private readonly int[] _theatreOf, _theatreStamp, _local;
        private int _stepStamp;
        public readonly List<Theatre> Theatres = new List<Theatre>();

        // ("A front being fought" was any two cells touching, so the whole USSR passed; here since G10 for the commanders' rail strikes too) The fronts being fought now: both sides' divisions in
        // their theatre, as the last hour of the land war had them ("fought over", LandFrontTests.TheFrontsAreWhereTheSidesTouch).
        internal HashSet<string> FoughtFronts()
        {
            var fought = new HashSet<string>(StringComparer.Ordinal);
            // (Before the war's first hour.)
            if (Theatres.Count == 0)
                Prepare();
            foreach (Theatre theatre in Theatres)
                if (theatre.Divisions.Count > 0 && theatre.Divisions.Any(d => d.SideId != theatre.Divisions[0].SideId))
                    fought.Add(theatre.Key.Id);
            return fought;
        }

        private readonly HashSet<DivisionState> _engaged = new HashSet<DivisionState>();
        private readonly HashSet<int> _attacked = new HashSet<int>();
        private readonly HashSet<DivisionState> _retreated = new HashSet<DivisionState>();
        private readonly List<int> _vacated = new List<int>();
        private DateTime _hour;
        // ((1.0.1, rankPace) The hour's ease on the enemy's divisions while he is a junior Career officer (AI/AlliedWar.RankEase): their side
        // (null: none) and what multiplies their attack and defence. Set at the hour's head, one comparison a division after.)
        private string _easedSide;
        private double _eased = 1;
        private Random _rng;

        // (Step's head; the tests) The enemy's side and its factor this hour.
        internal void ReadRankEase()
        {
            double ease = AI.AlliedWar.RankEase(_state);
            _easedSide = ease > 0 ? _state.Definition.sides.FirstOrDefault(s => !_state.IsPlayerSide(s.id))?.id : null;
            _eased = 1 - ease;
        }
        // Breadth-first scratch (stamped: never cleared over the whole map).
        private readonly int[] _seen, _parent, _queue, _depth;
        private int _stamp;
        private readonly double[] _defence;
        private readonly int[] _defenceStamp, _sendMark;
        private int _planStamp, _sendStamp;
        // The garrisons' organisation left (GarrisonOrg at full), and those below it.
        private readonly double[] _garrison;
        private readonly SortedSet<int> _worn = new SortedSet<int>();
        private readonly Dictionary<(string, string), FrontPosture> _posture = new Dictionary<(string, string), FrontPosture>();
        private readonly Dictionary<(string, string), int> _reserves = new Dictionary<(string, string), int>();
        // The hour's sectors (FrontSectors), worked out from the state alone at the start of each step (Sectors: so
        // a loaded save goes on exactly as the kept one), by front and side; by holder; by cell (the sectors that include it); each front and
        // side's reserve and spare divisions; and how well each side's line is covered (SectorCover: the tests, the log).
        private sealed class SectorPlan
        {
            public List<FrontSectors.Sector> Sectors = new List<FrontSectors.Sector>();
            public readonly HashSet<DivisionState> Reserve = new HashSet<DivisionState>();
            public List<DivisionState> Spare = new List<DivisionState>();
        }

        private readonly Dictionary<(string Front, string Side), SectorPlan> _plans = new Dictionary<(string, string), SectorPlan>();
        private readonly Dictionary<DivisionState, FrontSectors.Sector> _sectorOf = new Dictionary<DivisionState, FrontSectors.Sector>();
        private readonly List<FrontSectors.Sector>[] _sectorsAt;
        public readonly Dictionary<(string Front, string Side), (int Line, int Holders, int Frontage, int Uncovered, int CutOff)> SectorCover =
            new Dictionary<(string, string), (int, int, int, int, int)>();

        // (The tests and the log, not saved) The cells taken since the land war opened: in a fight, walked into empty, around those; and the
        // last step's active cells (its theatres' cells) and theatres planned.
        public int TakenInFights, TakenWalkingIn, TakenAround, ActiveCells, ActiveTheatres;
        // (Rework I0; the tests and the log, not saved) The cells taken beyond a broken one by breakthroughs (Exploit), the breakthroughs, the
        // divisions surrendered in pockets, the withdrawals and the cells they went back; the pursuits (Arrivals).
        public int TakenExploiting, Breakthroughs, Surrendered, Withdrawals, WithdrawnCells, Pursuits;

        public LandBattle(LandFronts fronts, CampaignState state)
        {
            _f = fronts;
            _state = state;
            _map = fronts.Map;
            _n = _map.Cells.Count;
            _sides = fronts.Sides;
            _at = new List<DivisionState>[_n];
            _theatreOf = new int[_n];
            _theatreStamp = new int[_n];
            _local = new int[_n];
            _seen = new int[_n];
            _parent = new int[_n];
            _queue = new int[_n];
            _depth = new int[_n];
            _defence = new double[_n];
            _defenceStamp = new int[_n];
            _sendMark = new int[_n];
            _garrison = new double[_n];
            _sectorsAt = new List<FrontSectors.Sector>[_n];
            for (int i = 0; i < _n; i++)
                _garrison[i] = GarrisonOrg;
            foreach (var g in state.Fronts.Garrisons)
                if (_map.Cell(g.Key) is LandCell cell)
                {
                    _garrison[cell.Index] = Math.Max(0, Math.Min(GarrisonOrg, g.Value));
                    if (_garrison[cell.Index] < GarrisonOrg)
                        _worn.Add(cell.Index);
                }
            // (A load's theatres for the readouts, but the stretch names, which are saved, left to the next step's look, as in the game kept.)
            _loading = state.Fronts.SteppedThrough != default;
            Prepare();
            if (_loading)
                _builtVersion = -1;
            _loading = false;
        }

        private bool _loading;

        // --- Garrisons --------------------------------------------------------------------------------------

        // The garrison's organisation left in a cell (0: none: taken, worn out, a start front's ground, a country without).
        internal double GarrisonLeft(int i) => _f.GarrisonDefence[i] > 0 && _f.Owner[i] == _f.StartOwner[i] ? _garrison[i] : 0;

        public double GarrisonLeft(LandCell cell) => cell == null ? 0 : GarrisonLeft(cell.Index);

        internal void SetGarrison(int i, double organisation)
        {
            _garrison[i] = Math.Max(0, Math.Min(GarrisonOrg, organisation));
            string id = _map.Cells[i].Id;
            if (_garrison[i] >= GarrisonOrg)
            {
                _worn.Remove(i);
                _state.Fronts.Garrisons.Remove(id);
            }
            else
            {
                _worn.Add(i);
                _state.Fronts.Garrisons[id] = _garrison[i];
            }
        }

        private double GarrisonDefence(int i) =>
            GarrisonLeft(i) > 0 ? _f.GarrisonDefence[i] * TerrainDefence(_map.Cells[i]) * (SupplyFloor + (1 - SupplyFloor) * _f.SupplyAt(i, _f.Owner[i])) : 0;

        // --- The step --------------------------------------------------------------------------------------

        // One hour of fighting, ending at `hour`.
        public void Step(DateTime hour)
        {
            _hour = hour;
            _rng = new Random(LaneFlow.Seed(LaneFlow.GameSeedOf(_state) + "/land/" + hour.ToString("yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture)));
            _engaged.Clear();
            _attacked.Clear();
            _retreated.Clear();
            _state.Fronts.Boosts.RemoveAll(b => b.Until <= hour);
            _f.Effects.Refill(hour);
            ReadRankEase();
            _f.ForgetPortValues();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            void Lap(int phase)
            {
                PhaseMs[phase] = clock.Elapsed.TotalMilliseconds;
                PhaseTotalMs[phase] += PhaseMs[phase];
                clock.Restart();
            }
            // (Statistics worktree only: the timing diagnosis of the rebalance trial.)
            var part = System.Diagnostics.Stopwatch.StartNew();
            void Part(int which)
            {
                PartTotalMs[which] += part.Elapsed.TotalMilliseconds;
                part.Restart();
            }
            Prepare();
            Openings();
            // ((Rework P8, package H) The fronts the enemy's hold keeps closed: LandBattle.Hold.cs.)
            HeldFronts();
            PlanBreakouts();
            Sectors();
            Lap(0);
            Arrivals();
            // ((Rework I0) A bound whose move was called off (its next cell taken back): over.)
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.ExploitTo != null && d.MovingTo == null)
                    d.ExploitTo = null;
            foreach (Theatre t in Theatres)
                if (t.Divisions.Count > 0)
                    foreach (string side in _sides)
                        Plan(t, side);
            // ((Front AI FA6) The pockets' own orders, after the plans: LandBattle.Breakouts.cs.)
            OrderBreakouts();
            Lap(1);
            part.Restart();
            // ((Front AI FA1) Between the fronts first: what's marching there counts, so the rear and the territorials make up only the rest.)
            if (hour.Hour % TransferHours == 0)
                Transfers();
            Part(0);
            if (hour.Hour % (int)RedeployHours == 0)
                Redeploy();
            Part(1);
            // ((Front AI FA5) The capitals and big ports held from what the fronts leave: LandBattle.Guards.cs.)
            if (hour.Hour % TransferHours == 0)
                UpdateGuards();
            CallGuards();
            Part(2);
            March();
            Part(3);
            // ((1.0.1 package 5) Those come to their port to sail: aboard. LandBattle.Travel.cs.)
            Embarking();
            Part(4);
            Lap(2);
            part.Restart();
            Fight();
            Part(5);
            Recover();
            Part(6);
            Reinforce();
            Part(7);
            Lap(3);
            // ((H1b-2) And the contact cells of the theatres fought in: a cell left with none of its side's about it once its screener broke.)
            foreach (Theatre t in Theatres.Where(x => x.Divisions.Count > 0))
                foreach (int i in t.Cells)
                    if (_f.Contact[i])
                        _vacated.Add(i);
            Smooth(_vacated.Distinct().OrderBy(i => i).ToList(), holes: true);
            _vacated.Clear();
            Lap(4);
        }

        // (Timings) The last step's phases (ms): preparing (the supply groups, the theatres), the plans, the rear
        // (Redeploy, March), the fighting with recovery and reinforcements, the holes.
        public readonly double[] PhaseMs = new double[5];

        // (Statistics worktree only) The phases' totals over the process, and phase 2's and 3's parts: transfers, redeploy, guards, march,
        // embarking, fight, recover, reinforce.
        public static readonly double[] PhaseTotalMs = new double[5], PartTotalMs = new double[8];

        // The divisions in each cell and the theatres, as they are now (also for the readouts between steps).
        // (`theatres` false: the divisions only, the hour's theatres kept: what FrontOutcomes reads after the step.)
        public void Prepare(bool theatres = true)
        {
            _f.Relabel();
            foreach (int i in _occupied)
                _at[i].Clear();
            _occupied.Clear();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (CellOf(d) is LandCell cell)
                    AddAt(cell.Index, d);
            if (theatres)
                BuildTheatres();
        }

        private void AddAt(int i, DivisionState d)
        {
            if (_at[i] == null)
                _at[i] = new List<DivisionState>();
            if (_at[i].Count == 0)
                _occupied.Add(i);
            _at[i].Add(d);
        }

        private static readonly List<DivisionState> NoDivisions = new List<DivisionState>();

        private List<DivisionState> At(int i) => _at[i] ?? NoDivisions;

        // (See the class) The contact cells by front; each front's theatre: its region's cells, then the cells within TheatreHops of its
        // contact, each claimed once.
        private void BuildTheatres()
        {
            // ((Rework I0: optimise first) No cell changed hands since the last build (LandFronts.OwnerVersion): the same
            // contact, so the same theatres and their cells; only their divisions looked at again.)
            if (_builtVersion == _f.OwnerVersion && _builtFor == _f && Theatres.Count > 0)
            {
                ActiveCells = 0;
                foreach (Theatre t in Theatres)
                {
                    t.Divisions.Clear();
                    foreach (int i in t.Cells)
                        if (_at[i] != null)
                            AddStanding(t, _at[i]);
                    // (Nobody standing there: as a load's fresh build has it, not as the last hour left it.)
                    t.Attacker = null;
                    t.CellHours = 0;
                    if (t.Divisions.Count > 0)
                    {
                        t.Attacker = t.Key.Region?.attacker ?? Invader(t.Key);
                        t.CellHours = CellHoursOf(t.Key);
                        ActiveCells += t.Cells.Count;
                    }
                }
                ActiveTheatres = Theatres.Count(t => t.Divisions.Count > 0);
                return;
            }
            _builtVersion = _f.OwnerVersion;
            _builtFor = _f;
            _stepStamp++;
            Theatres.Clear();
            var byKey = new SortedDictionary<int, List<int>>();
            foreach (int i in _f.ContactCells())
            {
                if (!byKey.TryGetValue(_f.KeyOf[i], out List<int> list))
                    byKey[_f.KeyOf[i]] = list = new List<int>();
                list.Add(i);
            }
            ActiveCells = 0;
            if (!_loading)
                _f.NameStretches(byKey);
            foreach (var entry in byKey)
            {
                var t = new Theatre { Index = Theatres.Count, Key = _f.Keys[entry.Key] };
                void Claim(int i)
                {
                    _theatreOf[i] = t.Index;
                    _theatreStamp[i] = _stepStamp;
                    _local[i] = t.Cells.Count;
                    t.Cells.Add(i);
                }
                if (t.Key.Region != null)
                    foreach (int i in t.Key.Cells)
                        if (_theatreStamp[i] != _stepStamp)
                            Claim(i);
                // (The ring: breadth first from its contact cells, through cells no other theatre has.)
                _stamp++;
                int head = 0, tail = 0;
                foreach (int i in entry.Value)
                {
                    if (_theatreStamp[i] == _stepStamp && _theatreOf[i] != t.Index)
                        continue;
                    if (_theatreStamp[i] != _stepStamp)
                        Claim(i);
                    _seen[i] = _stamp;
                    _depth[i] = 0;
                    _queue[tail++] = i;
                }
                while (head < tail)
                {
                    int i = _queue[head++];
                    if (_depth[i] >= TheatreHops)
                        continue;
                    foreach (int x in _f.Next[i])
                        if (_seen[x] != _stamp && (_theatreStamp[x] != _stepStamp || _theatreOf[x] == t.Index))
                        {
                            _seen[x] = _stamp;
                            _depth[x] = _depth[i] + 1;
                            if (_theatreStamp[x] != _stepStamp)
                                Claim(x);
                            _queue[tail++] = x;
                        }
                }
                foreach (int i in t.Cells)
                    if (_at[i] != null)
                        AddStanding(t, _at[i]);
                if (t.Divisions.Count > 0)
                {
                    t.Attacker = t.Key.Region?.attacker ?? Invader(t.Key);
                    // ((A new start: a save loaded at 21:00 measured the Netherlands front, which the game kept only measures at
                    // its next hour's step, from the line as it stands then) A load's theatres, built for the readouts from the line the last step
                    // left, measure no front's pace not measured yet (FrontState.Paces is saved); the next step builds afresh and measures it.)
                    t.CellHours = _loading && double.IsNaN(t.Key.CellHours) && !_state.Fronts.Paces.ContainsKey(t.Key.Id) ? 0 : CellHoursOf(t.Key);
                    ActiveCells += t.Cells.Count;
                }
                Theatres.Add(t);
            }
            ActiveTheatres = Theatres.Count(t => t.Divisions.Count > 0);
        }

        // The side holding cells of the other's country in a front (it is the invader there), if one only.
        private string Invader(LandFronts.FrontKey key)
        {
            string invader = null;
            for (int s = 0; s < _sides.Length; s++)
                if (key.Abroad[s] > 0)
                {
                    if (invader != null)
                        return null;
                    invader = _sides[s];
                }
            return invader;
        }

        // The theatre a cell is in this hour, or null.
        internal Theatre TheatreAt(int i) => _theatreStamp[i] == _stepStamp ? Theatres[_theatreOf[i]] : null;

        private Theatre TheatreOf(DivisionState d) => CellOf(d) is LandCell c ? TheatreAt(c.Index) : null;

        // ((Audit L27) The least strength a formation put down in `cell` needs to last `hours` out of supply there (Recover's drain at its front's
        // pace: its theatre's front as the last step had it, as Recover reads it, else the cell's own) and still
        // stand above DestroyedBelow.)
        internal double Outlasts(LandCell cell, double hours)
        {
            Theatre t = cell != null && _stepStamp > 0 ? TheatreAt(cell.Index) : null;
            double tempo = cell == null ? 0 : (t?.Key ?? _f.Keys[_f.KeyOf[cell.Index]]).Tempo;
            return DestroyedBelow + (tempo > 0 ? hours * 100 / (tempo * 24 * StrengthDrainShare) : 0);
        }

        private bool InTheatre(int i, Theatre t) => _theatreStamp[i] == _stepStamp && _theatreOf[i] == t.Index;

        // --- Tempo ------------------------------------------------------------------------------------------

        // A front's hours a cell, measured the first time (see the class).
        internal double CellHoursOf(LandFronts.FrontKey key)
        {
            if (double.IsNaN(key.CellHours))
            {
                // (Kept in the save: MeasureKey may read the line as it stands now, and a load must not measure again where it has moved.)
                if (!_state.Fronts.Paces.TryGetValue(key.Id, out FrontPace pace))
                {
                    (int cells, double ground, bool band) = MeasureKey(key);
                    _state.Fronts.Paces[key.Id] = pace = new FrontPace
                    {
                        Depth = Math.Max(MinDepth, cells),
                        GroundDepth = band ? Math.Max(MinGround, Math.Min(MaxGround, ground)) : Math.Max(MinDepth, ground),
                    };
                }
                key.Depth = pace.Depth;
                key.GroundDepth = pace.GroundDepth;
                key.CellHours = Pace * key.Tempo * 24 / key.GroundDepth;
            }
            return key.CellHours;
        }

        // A front's depth in cells and by the ground (see the class).
        private (int Cells, double Ground, bool Band) MeasureKey(LandFronts.FrontKey key)
        {
            var inKey = new HashSet<int>(key.Cells);
            string attacker = key.Region?.attacker;
            int a = _f.SideIndex(attacker);
            int defender = a == LandFronts.None ? LandFronts.None : Enumerable.Range(0, _sides.Length).FirstOrDefault(s => s != a);
            if (a != LandFronts.None && defender != a)
            {
                var from = key.Cells.Where(i => _f.StartOwner[i] == a && !_f.InPocket[i]).ToList();
                bool Pass(int i) => inKey.Contains(i) && _f.StartOwner[i] == defender;
                int[] distance = Distances(from, Pass);
                double[] ground = Ground(from, Pass);
                var reached = key.Cells.Where(i => _f.StartOwner[i] == defender && distance[i] > 0).ToList();
                if (reached.Count > 0)
                    return (reached.Max(i => distance[i]), reached.Max(i => ground[i]), false);
            }
            // ((A landing on Sakhalin, Kamchatka or near Vladivostok ran several times Korea's pace, by half the
            // width of all of the USSR) The ground fought over: the front's cells within MeasureHops of its contact by land (its first
            // cell's, with none); half its width by the ground (the farthest cell from its first, then from that), kept within
            // MinGround..MaxGround so that a cell is worth 4.8-12 h at a tempo of 30 (Korea, measured from its start line above, 19.2 h since
            // the new starts: CellHoursOf).
            List<int> fought = key.Cells.Where(i => _f.Contact[i]).ToList();
            if (fought.Count == 0 && key.Cells.Count > 0)
                fought.Add(key.Cells[0]);
            if (fought.Count == 0)
                return (MinDepth, MinDepth, true);
            var within = new HashSet<int>(fought);
            var ring = new List<int>(fought);
            for (int hop = 0; hop < MeasureHops && ring.Count > 0; hop++)
            {
                var next = new List<int>();
                foreach (int i in ring)
                    foreach (int x in _f.Next[i])
                        if (inKey.Contains(x) && within.Add(x))
                            next.Add(x);
                ring = next;
            }
            var cells = within.OrderBy(i => i).ToList();
            int[] once = Distances(new List<int> { cells[0] }, within.Contains);
            int far = cells.OrderByDescending(i => once[i]).ThenBy(i => i).First();
            int[] twice = Distances(new List<int> { far }, within.Contains);
            double[] weighed = Ground(new List<int> { far }, within.Contains);
            return ((cells.Max(i => twice[i]) + 1) / 2, cells.Where(i => !double.IsInfinity(weighed[i])).Max(i => weighed[i]) / 2, true);
        }

        // Cells' distances (in steps) from `from`, through the cells `pass` lets in; -1 where not reached (a dictionary-free array: the
        // measure runs once a front).
        private int[] Distances(List<int> from, Func<int, bool> pass)
        {
            int[] distance = new int[_n];
            for (int i = 0; i < _n; i++)
                distance[i] = -1;
            var queue = new Queue<int>();
            foreach (int i in from)
            {
                distance[i] = 0;
                queue.Enqueue(i);
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                foreach (int x in _f.Next[i])
                    if (distance[x] < 0 && pass(x))
                    {
                        distance[x] = distance[i] + 1;
                        queue.Enqueue(x);
                    }
            }
            return distance;
        }

        // The cheapest ground from `from` to each cell through the cells `pass` lets in, each cell entered costing its TerrainDefence;
        // infinity where not reached (Dijkstra).
        private double[] Ground(List<int> from, Func<int, bool> pass)
        {
            double[] cost = new double[_n];
            for (int i = 0; i < _n; i++)
                cost[i] = double.PositiveInfinity;
            var open = new SortedSet<(double Cost, int Index)>();
            foreach (int i in from)
            {
                cost[i] = 0;
                open.Add((0, i));
            }
            while (open.Count > 0)
            {
                var (c, i) = open.Min;
                open.Remove(open.Min);
                if (c > cost[i])
                    continue;
                foreach (int x in _f.Next[i])
                {
                    double through = c + TerrainDefence(_map.Cells[x]);
                    if (pass(x) && through < cost[x])
                    {
                        open.Remove((cost[x], x));
                        cost[x] = through;
                        open.Add((through, x));
                    }
                }
            }
            return cost;
        }

        // A front's depth and pace, for the tests and the reports (measured if it wasn't).
        public (int Depth, double GroundDepth, double CellHours, double Tempo) PaceOf(string frontId)
        {
            LandFronts.FrontKey key = _f.Key(frontId);
            if (key == null)
                return default;
            CellHoursOf(key);
            return (key.Depth, key.GroundDepth, key.CellHours, key.Tempo);
        }

        // --- Supply ----------------------------------------------------------------------------------------

        private double SupplyOf(DivisionState d) => CellOf(d) is LandCell c ? _f.SupplyAt(c.Index, _f.SideIndex(d.SideId)) : 0;

        // A front's supply for a side, pockets aside: its group holding the most of its cells in the front's theatre (or in the front, with
        // no theatre); for the posture, the panels (H4) and the reports.
        public double SupplyOf(string frontId, string sideId)
        {
            int side = _f.SideIndex(sideId);
            LandFronts.FrontKey key = _f.Key(frontId);
            if (key == null || side == LandFronts.None)
                return 0;
            Theatre t = Theatres.FirstOrDefault(x => x.Key == key);
            return SupplyOf(t != null ? t.Cells : key.Cells, side);
        }

        // ((Rework I0: optimise first) Counted in a kept array by group, no dictionary: the most cells, then the one with the
        // lowest cell, not the lowest group number: those are numbered anew after a load, and a save must go on as the game kept would.)
        internal double SupplyOf(List<int> cells, int side)
        {
            _f.Relabel();
            if (_groupCount.Length < _f.Groups.Count)
            {
                _groupCount = new int[_f.Groups.Count * 2];
                _groupLowest = new int[_f.Groups.Count * 2];
            }
            _groupsCounted.Clear();
            foreach (int i in cells)
                if (_f.Owner[i] == side)
                {
                    int g = _f.Comp[i];
                    if (_groupCount[g]++ == 0)
                    {
                        _groupsCounted.Add(g);
                        _groupLowest[g] = i;
                    }
                    else if (i < _groupLowest[g])
                        _groupLowest[g] = i;
                }
            if (_groupsCounted.Count == 0)
                return 0;
            int main = -1;
            foreach (int g in _groupsCounted)
            {
                if (main < 0 || _groupCount[g] > _groupCount[main] || _groupCount[g] == _groupCount[main] && _groupLowest[g] < _groupLowest[main])
                    main = g;
            }
            foreach (int g in _groupsCounted)
                _groupCount[g] = 0;
            return RailAware(cells, side, main);
        }

        // ((Rework I3: else the panel could show full supply next to 47 cells out of supply) A group's supply on a front with
        // the rail: the mean of its cells' there (LandFronts.SupplyAt, the rail's cap on each); the group's own (GroupSupply) without a rail.)
        private double RailAware(List<int> cells, int side, int main)
        {
            double group = _f.GroupSupply(main);
            // ((Performance first) Every node that may feed these cells worth the group's supply or more: none capped, no sweep.)
            if (_f.Rail == null || !_f.Rail.On || !(group > 0) || group <= _f.Rail.LeastAnchor(main, side, cells))
                return group;
            // ((Performance first) Each cell's rail cap as kept (LandRail.Supply), the group's supply known: no lookup again per cell.)
            LandRail rail = _f.Rail;
            double sum = 0;
            int n = 0;
            foreach (int i in cells)
                if (_f.Owner[i] == side && _f.Comp[i] == main)
                {
                    sum += rail.Supply(i, side, group);
                    n++;
                }
            return n == 0 ? group : sum / n;
        }

        private int[] _groupCount = new int[0], _groupLowest = new int[0];
        private readonly List<int> _groupsCounted = new List<int>();

        // --- Divisions -------------------------------------------------------------------------------------

        // ((Rework I0: optimise first) The nm between two cells' centres: GeoPoint.DistanceNm's sum to the bit, each cell's
        // latitude in radians and its cosine worked out once (the sectors' and the rear's thousands of distances an hour).
        private double Nm(int a, int b)
        {
            if (_latRad == null)
            {
                _latRad = new double[_n];
                _cosLat = new double[_n];
                for (int i = 0; i < _n; i++)
                {
                    _latRad[i] = _map.Cells[i].Centre.Lat * Math.PI / 180;
                    _cosLat[i] = Math.Cos(_latRad[i]);
                }
            }
            double dLat = _latRad[b] - _latRad[a], dLon = (_map.Cells[b].Centre.Lon - _map.Cells[a].Centre.Lon) * Math.PI / 180;
            double sLat = Math.Sin(dLat / 2), sLon = Math.Sin(dLon / 2);
            double h = sLat * sLat + _cosLat[a] * _cosLat[b] * sLon * sLon;
            return 2 * GeoPoint.EarthRadiusNm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
        }

        // (No more than Nm(a, b): the great circle is no shorter than the latitudes' difference, less a rounding margin.)
        private double AtLeastNm(int a, int b)
        {
            if (_latRad == null)
                Nm(a, a);
            return GeoPoint.EarthRadiusNm * Math.Abs(_latRad[b] - _latRad[a]) * (1 - 1e-9) - 1e-6;
        }

        private double[] _latRad, _cosLat;
        private int _builtVersion = -1;
        private LandFronts _builtFor;
        private int[] _need = new int[0];
        private double[] _threat = new double[0];
        private bool[] _isLine = new bool[0];

        // ((Rework I0: optimise first) A division's cell (null off the map), its last lookup kept on it while its CellId is
        // the same string.)
        private LandCell CellOf(DivisionState d)
        {
            if (d.CellId == null)
                return null;
            if (ReferenceEquals(d.CellIdLooked, d.CellId))
                return d.CellIndexLooked >= 0 ? _map.Cells[d.CellIndexLooked] : null;
            LandCell cell = _map.Cell(d.CellId);
            d.CellIdLooked = d.CellId;
            d.CellIndexLooked = cell?.Index ?? -1;
            return cell;
        }

        // ((Rework I0: optimise first) By nation and type, no key string built on each call.)
        private DivisionTemplateDefinition Template(DivisionState d)
        {
            if (ReferenceEquals(d.TemplateNation, d.Nation) && ReferenceEquals(d.TemplateType, d.Type) && d.Template is DivisionTemplateDefinition kept)
                return kept;
            if (!_templates.TryGetValue((d.Nation, d.Type), out DivisionTemplateDefinition t))
                _templates[(d.Nation, d.Type)] = t = _state.Definition.DivisionTemplate(d.Nation, d.Type) ?? new DivisionTemplateDefinition { attack = 5, defence = 5 };
            (d.TemplateNation, d.TemplateType, d.Template) = (d.Nation, d.Type, t);
            return t;
        }

        internal static double Size(DivisionState d) => d.Brigade ? DivisionTemplateDefinition.BrigadeShare : 1;

        public double FullOrganisation(DivisionState d) => Template(d).organisation;

        // ((Rework G10) Times what weakens its side on its cell this hour (FrontEffects: a blockaded coast, stage B's air support).)
        private double SupplyFactor(DivisionState d)
        {
            double factor = SupplyFloor + (1 - SupplyFloor) * SupplyOf(d);
            if (_easedSide != null && d.SideId == _easedSide)
                factor *= _eased;
            return _f.Effects.Any && CellOf(d) is LandCell cell ? factor * _f.Effects.FactorOn(_f.SideIndex(d.SideId), cell.Index) : factor;
        }

        // (The tests) A division's factor, attack on a cell, defence of a cell and weight in the strength ratio, as the hour's fight reads them.
        internal double SupplyFactorOf(DivisionState d) => SupplyFactor(d);

        internal double AttackOf(DivisionState d, LandCell target) => AttackOn(d, target);

        internal double DefenceOf(DivisionState d, LandCell cell) => DefenceAt(d, cell);

        internal double PowerOf(DivisionState d) => Power(d);

        public static double TerrainDefence(LandCell cell) =>
            (cell.Terrain == FrontTerrain.Mountains ? MountainsDefence : cell.Terrain == FrontTerrain.Hills ? HillsDefence : 1) * (cell.Urban ? UrbanDefence : 1);

        // A division's attack on a cell from its own (see the class); (Rework I0) OpeningAttack the stronger on a front its side
        // opened, its first OpeningDays (Openings).
        private double AttackOn(DivisionState d, LandCell target)
        {
            DivisionTemplateDefinition t = Template(d);
            double cut = (target.Terrain == FrontTerrain.Mountains ? MountainsArmourCut : target.Terrain == FrontTerrain.Hills ? HillsArmourCut : 0)
                         + (target.Urban ? UrbanArmourCut : 0);
            double opening = _openings.TryGetValue(_f.KeyOf[target.Index], out string opener) && opener == d.SideId ? 1 + OpeningAttack : 1;
            return t.attack * Size(d) * d.Strength / 100 * SupplyFactor(d) * (1 - Math.Min(0.9, cut * t.armour)) * opening;
        }

        // (Rework I0: opening offensive) The hour's fronts in their opening week (not won, opened OpeningDays ago at most,
        // an opener known: a region's attacker from the campaign's start, LandFronts.Start), by front key: their opener.
        private readonly Dictionary<int, string> _openings = new Dictionary<int, string>();

        private void Openings()
        {
            _openings.Clear();
            foreach (LandFrontState front in _state.Fronts.Fronts)
                if (front.WonBy == null && front.Opener != null && (_hour - front.OpenedAt).TotalDays < OpeningDays && _f.Key(front.Id) is LandFronts.FrontKey key)
                    _openings[key.Index] = front.Opener;
        }

        // (Rework I0: the defender's divisions on that front start at 70 % organisation when it opens) A front opened by
        // `opener`: the other sides' divisions on its cells at OpeningOrganisation of their full organisation at most.
        internal void Surprise(string frontId, string opener)
        {
            if (_f.Key(frontId) is not LandFronts.FrontKey key)
                return;
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.SideId != opener && CellOf(d) is LandCell cell && _f.KeyOf[cell.Index] == key.Index)
                    d.Organisation = Math.Min(d.Organisation, OpeningOrganisation * FullOrganisation(d));
        }

        // A division's defence of a cell: its own, or (a screener, Screeners) another at its screening share (ScreenOf).
        private double DefenceAt(DivisionState d, LandCell cell) =>
            Template(d).defence * Size(d) * d.Strength / 100 * SupplyFactor(d) * TerrainDefence(cell) * ScreenOf(d, cell);

        // The share of its defence a division puts into a cell of its side's: all of it in its own; ScreenShare in a neighbouring
        // one (H2's zone of control); ScreenShare x its sector's share (FrontSectors.Sector.Share: thinner as the sector widens) in any cell of
        // its sector while it stands in the sector or next to it; none elsewhere.
        internal double ScreenOf(DivisionState d, LandCell cell)
        {
            if (d.CellId == cell.Id)
                return 1;
            if (CellOf(d) is not LandCell at)
                return 0;
            double share = at.Neighbours.Contains(cell) ? ScreenShare : 0;
            if (_sectorOf.TryGetValue(d, out FrontSectors.Sector sector) && Array.IndexOf(sector.Cells, cell.Index) >= 0 && InPlace(sector, at))
                share = Math.Max(share, ScreenShare * sector.Share);
            return share;
        }

        // A sector's holder stands in its run or next to it, on its side's ground (marching from afar, it doesn't screen it yet).
        private bool InPlace(FrontSectors.Sector sector, LandCell at)
        {
            if (_f.SideOf(_f.Owner[at.Index]) != sector.Holder.SideId || !At(at.Index).Contains(sector.Holder))
                return false;
            if (sector.NearAsked != at.Index)
            {
                sector.NearAsked = at.Index;
                sector.Near = false;
                foreach (int c in sector.Run)
                    if (c == at.Index || Array.IndexOf(_f.Next[c], at.Index) >= 0)
                    {
                        sector.Near = true;
                        break;
                    }
            }
            return sector.Near;
        }

        // The sectors' holders screening cell `i` for its holder now (in place, with organisation left).
        private IEnumerable<DivisionState> SectorScreeners(int i, string holderId)
        {
            List<FrontSectors.Sector> sectors = _sectorsAt[i];
            if (sectors == null)
                yield break;
            foreach (FrontSectors.Sector s in sectors)
                if (s.Holder.SideId == holderId && s.Holder.Organisation > 0 && _sectorOf.TryGetValue(s.Holder, out FrontSectors.Sector now) && now == s
                    && CellOf(s.Holder) is LandCell at && InPlace(s, at))
                    yield return s.Holder;
        }

        // ((Zone of control, H2) A division standing still with organisation left also screens its side's empty cells next to it;
        // and its sector's, all of it, while it stands in or next to it. A cell so screened can't be walked into: it is attacked like any
        // other, its screeners defending it at their share (ScreenOf). The holder's screeners of a cell: none if a division of the holder
        // stands in it.)
        private List<DivisionState> Screeners(LandCell cell)
        {
            var screeners = new List<DivisionState>();
            byte holder = _f.Owner[cell.Index];
            string holderId = _f.SideOf(holder);
            if (HasDivisionsOf(cell.Index, holderId))
                return screeners;
            foreach (int x in _f.Next[cell.Index])
                if (_f.Owner[x] == holder)
                    foreach (DivisionState d in At(x))
                        if (d.SideId == holderId && d.Organisation > 0)
                            screeners.Add(d);
            foreach (DivisionState d in SectorScreeners(cell.Index, holderId))
                if (!screeners.Contains(d))
                    screeners.Add(d);
            return screeners;
        }

        private bool Screened(int i)
        {
            byte holder = _f.Owner[i];
            string holderId = _f.SideOf(holder);
            foreach (int x in _f.Next[i])
                if (_f.Owner[x] == holder && _at[x] != null)
                    foreach (DivisionState d in _at[x])
                        if (d.SideId == holderId && d.Organisation > 0)
                            return true;
            return SectorScreeners(i, holderId).Any();
        }

        // Held by an enemy of `side` with a division in it, screening it, or a garrison: attacked, not walked into.
        internal bool Defended(int i, string side)
        {
            string holder = _f.SideOf(_f.Owner[i]);
            return holder != side && (HasDivisionsOf(i, holder) || Screened(i) || GarrisonLeft(i) > 0);
        }

        // (1.0.1 package 5: a land unit with nothing facing it on a front advances,
        // no brakes) An enemy cell of `side`'s UNOPPOSED: no garrison left in it, no enemy division in it, and none with organisation left
        // within FrontFog.BandCells of it (by land, through cells not `side`'s: the depth the player sees). A far-off sector holder's screen
        // (FrontSectors' wide sectors) no longer keeps it, nor a counter-attacking side's ban on the enemy's own ground (MayWalkIn): a
        // division next to it that may walk in today does (Plan's step 2, Arrivals). (Breadth first two hops by hand, nothing allocated: asked
        // only of cells next to a side's divisions that something else defends; the two hops are BandCells 2.)
        internal bool Unopposed(int i, string side)
        {
            byte me = (byte)_f.SideIndex(side);
            if (_f.Owner[i] == me || GarrisonLeft(i) > 0 || HasEnemy(i, side))
                return false;
            foreach (int x in _f.Next[i])
            {
                if (_f.Owner[x] == me)
                    continue;
                if (HasLiveEnemy(x, side))
                    return false;
                foreach (int y in _f.Next[x])
                    if (y != i && _f.Owner[y] != me && HasLiveEnemy(y, side))
                        return false;
            }
            return true;
        }

        // An enemy division of `side`'s with organisation left in cell `i`.
        private bool HasLiveEnemy(int i, string side)
        {
            if (_at[i] == null)
                return false;
            foreach (DivisionState d in _at[i])
                if (d.SideId != side && d.Organisation > 0)
                    return true;
            return false;
        }

        // (1.0.1 package 5) Attacked rather than walked into: Defended, and not Unopposed.
        internal bool Opposed(int i, string side) => Defended(i, side) && !Unopposed(i, side);

        // The best of `divisions` (already in order) up to the frontage.
        private static List<DivisionState> Frontage(IEnumerable<DivisionState> divisions)
        {
            var engaged = new List<DivisionState>();
            double width = 0;
            foreach (DivisionState d in divisions)
            {
                if (width + Size(d) > FrontageDivisions + 1e-9)
                    continue;
                engaged.Add(d);
                width += Size(d);
            }
            return engaged;
        }

        // Who defends a cell: the holder's divisions in it, else its screeners; the best first (its garrison aside: GarrisonDefence).
        private List<DivisionState> DefendersOf(LandCell cell)
        {
            string holder = _f.SideOf(_f.Owner[cell.Index]);
            List<DivisionState> standing = At(cell.Index).Where(d => d.SideId == holder).ToList();
            return (standing.Count > 0 ? standing : Screeners(cell)).OrderByDescending(d => DefenceAt(d, cell)).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
        }

        private double Odds(List<DivisionState> attackers, LandCell target)
        {
            double defence = DefencePower(target);
            double attack = 0;
            foreach (DivisionState d in attackers)
                attack += AttackOn(d, target);
            return defence <= 0 ? double.PositiveInfinity : attack / defence;
        }

        // A cell's defence (its engaged defenders' and its garrison's), worked out once a plan.
        private double DefencePower(LandCell cell)
        {
            int i = cell.Index;
            if (_defenceStamp[i] == _planStamp)
                return _defence[i];
            double defence = GarrisonDefence(i);
            // ((Rework I0: optimise first) Frontage(DefendersOf(cell)) summed with no list built nor sorted by LINQ: its
            // defenders (standing there, else screening it), the best first (then by id: one order), up to the frontage, in that order.)
            string holder = _f.SideOf(_f.Owner[i]);
            _defenders.Clear();
            foreach (DivisionState d in At(i))
                if (d.SideId == holder)
                    _defenders.Add(d);
            if (_defenders.Count == 0)
                _defenders.AddRange(Screeners(cell));
            int n = _defenders.Count;
            if (_defenderKey.Length < n)
                _defenderKey = new double[n * 2];
            for (int k = 0; k < n; k++)
                _defenderKey[k] = DefenceAt(_defenders[k], cell);
            for (int k = 1; k < n; k++)
            {
                DivisionState d = _defenders[k];
                double key = _defenderKey[k];
                int j = k - 1;
                while (j >= 0 && (_defenderKey[j] < key || _defenderKey[j] == key && string.CompareOrdinal(_defenders[j].Id, d.Id) > 0))
                {
                    _defenders[j + 1] = _defenders[j];
                    _defenderKey[j + 1] = _defenderKey[j];
                    j--;
                }
                _defenders[j + 1] = d;
                _defenderKey[j + 1] = key;
            }
            double width = 0;
            for (int k = 0; k < n; k++)
            {
                double size = Size(_defenders[k]);
                if (width + size > FrontageDivisions + 1e-9)
                    continue;
                width += size;
                defence += _defenderKey[k];
            }
            _defenceStamp[i] = _planStamp;
            return _defence[i] = defence;
        }

        private readonly List<DivisionState> _defenders = new List<DivisionState>();
        private double[] _defenderKey = new double[16];

        private bool HasDivisionsOf(int i, string side)
        {
            if (_at[i] == null)
                return false;
            foreach (DivisionState d in _at[i])
                if (d.SideId == side)
                    return true;
            return false;
        }

        private bool HasEnemy(int i, string side)
        {
            if (_at[i] == null)
                return false;
            foreach (DivisionState d in _at[i])
                if (d.SideId != side)
                    return true;
            return false;
        }

        private bool Adjacent(DivisionState d, LandCell cell) => CellOf(d) is LandCell at && at.Neighbours.Contains(cell);

        private void Place(DivisionState d, LandCell cell)
        {
            if (CellOf(d) is LandCell from)
            {
                _at[from.Index]?.Remove(d);
                _vacated.Add(from.Index);
            }
            d.CellId = cell.Id;
            AddAt(cell.Index, d);
        }

        // The km between two neighbouring cells' centres.
        private double KmBetween(LandCell from, LandCell to)
        {
            int[] next = _f.Next[from.Index];
            for (int k = 0; k < next.Length; k++)
                if (next[k] == to.Index)
                    return _f.NextKm[from.Index][k];
            return GeoPoint.DistanceNm(from.Centre, to.Centre) * 1.852;
        }

        // The hours a division takes into a neighbouring cell at a front's pace: its share of a cell's hours by type, slower in hills and
        // mountains, by the real distance between the two cells' centres (H1b-2: neighbours 22-29 km apart, two hexes apart about 50).
        public double MoveHours(DivisionState d, LandCell to, double cellHours)
        {
            double km = CellOf(d) is LandCell from ? KmBetween(from, to) : FrontMap.CellKm;
            return cellHours * (d.Type == "mechanised" || d.Type == "armour" ? MechanisedMoveShare : FootMoveShare)
                   * (to.Terrain == FrontTerrain.Mountains ? MountainsMove : to.Terrain == FrontTerrain.Hills ? HillsMove : 1) * km / FrontMap.CellKm;
        }

        // The hours a cell is worth where a division is (its theatre's front; in the rear, its own cell's front).
        private double CellHoursAt(DivisionState d)
        {
            if (CellOf(d) is not LandCell c)
                return CellHoursOf(_f.Keys[0]);
            return TheatreAt(c.Index)?.CellHours is double h && h > 0 ? h : CellHoursOf(_f.Keys[_f.KeyOf[c.Index]]);
        }

        private void StartMove(DivisionState d, LandCell to, double cellHours)
        {
            if (to == null || to.Id == d.CellId)
                return;
            // ((Zone of control) An empty enemy cell next to one of its holder's divisions is crossed ContestedMove times slower.)
            byte holder = _f.Owner[to.Index];
            string holderId = _f.SideOf(holder);
            bool contested = holderId != d.SideId && _f.Next[to.Index].Any(x => _f.Owner[x] == holder && HasDivisionsOf(x, holderId));
            d.MovingTo = to.Id;
            d.ArrivesAt = _hour.AddHours(MoveHours(d, to, cellHours) * (contested ? ContestedMove : 1));
            d.Attacking = null;
        }

        private void Destroy(DivisionState d, string why)
        {
            if (CellOf(d) is LandCell cell)
            {
                _at[cell.Index]?.Remove(d);
                _vacated.Add(cell.Index);
            }
            _state.Fronts.Divisions.Remove(d);
            _engaged.Remove(d);
            _f.Destroyed(d, why);
        }

        // --- Moves arriving --------------------------------------------------------------------------------

        // Divisions whose move is done: into their own cell, or an enemy one left undefended (taken), else they stay (blocked). ((Rework I0)
        // An exploiter then drives on (ExploitOn); a cell it takes so counted as exploited.)
        private void Arrivals()
        {
            foreach (DivisionState d in _state.Fronts.Divisions.Where(d => d.MovingTo != null && d.ArrivesAt <= _hour).ToList())
            {
                LandCell to = _map.Cell(d.MovingTo);
                d.MovingTo = null;
                if (to != null && Adjacent(d, to))
                {
                    if (_f.SideOf(_f.Owner[to.Index]) == d.SideId)
                        Place(d, to);
                    // ((1.0.1 package 5, "no brakes") An unopposed cell taken too, whatever screens it from afar: Unopposed.)
                    else if (!Defended(to.Index, d.SideId) || Unopposed(to.Index, d.SideId))
                    {
                        // ((Rework I0: the mopping up of a beaten side's empty ground) An
                        // armoured or mechanised division walking into an empty enemy cell, supplied and with ExploitOrgShare of its organisation, pursues: a
                        // bound on through it as a breakthrough's (Exploit).)
                        int end = d.ExploitTo == null && Mobile(d) && SupplyOf(d) > 0 && d.Organisation >= ExploitOrgShare * FullOrganisation(d)
                                  && CellOf(d) is LandCell from ? BoundOf(d, from, to) : -1;
                        if (d.ExploitTo != null)
                            TakenExploiting++;
                        else
                            TakenWalkingIn++;
                        Capture(to, d.SideId, d, CellHoursAt(d));
                        if (end >= 0)
                        {
                            Pursuits++;
                            d.ExploitTo = _map.Cells[end].Id;
                        }
                    }
                }
                if (d.ExploitTo != null)
                    ExploitOn(d);
            }
        }

        // --- The AI ----------------------------------------------------------------------------------------

        public FrontPosture PostureOf(string frontId, string side) => _posture.TryGetValue((frontId, side), out FrontPosture posture) ? posture : FrontPosture.Hold;

        // (Front AI FA3) A side's level on a front at its last plan (saved with the front: FrontSideState.Aggression).
        public FrontAggression AggressionOf(string frontId, string side) => _f.Standing(frontId).SideOf(side).Aggression;

        // (Front AI FA3: HoI4's bars) What a division of a side at each level needs to open an attack: its organisation (share
        // of full), its strength (%), the odds on the cell.
        internal static (double Org, double Strength, double Odds) Bars(FrontAggression level) => level switch
        {
            FrontAggression.Careful => (0.85, 60, 1.5),
            FrontAggression.Rush => (0.45, 30, 0.7),
            _ => (0.7, 50, 1.0),
        };

        // (Front AI FA3) A side's level from its strength ratio there and the enemy's organisation (share of full), the one it had kept within
        // LevelBand of its threshold (see the constants); ((FA3) the "easy target" too: a side rushing a worn enemy keeps
        // RushAboveWeak until the enemy is past WeakOrgShare + LevelBand: no hourly flip-flop as the enemy's organisation swings about half).
        internal static FrontAggression Level(FrontAggression now, double ratio, double enemyOrg)
        {
            bool rushing = now == FrontAggression.Rush;
            double rush = enemyOrg < WeakOrgShare + (rushing ? LevelBand : 0) ? RushAboveWeak : RushAbove;
            if (ratio > rush || rushing && ratio >= rush - LevelBand)
                return FrontAggression.Rush;
            if (ratio < CarefulBelow || now == FrontAggression.Careful && ratio < CarefulBelow + LevelBand)
                return FrontAggression.Careful;
            return FrontAggression.Balanced;
        }

        // (Front AI FA3) A division's weight in the strength ratio: its attack and defence's mean x size x strength x SupplyFactor.
        private double Power(DivisionState d)
        {
            DivisionTemplateDefinition t = Template(d);
            return (t.attack + t.defence) / 2 * Size(d) * d.Strength / 100 * SupplyFactor(d);
        }

        // (Front AI FA3) A side's strength on a theatre against all others' there (Power; infinite with no enemy at all), and the enemy
        // divisions' organisation as a share of full, by size (1 with none). ((FA3) The enemy's garrisons on the line count
        // too: those of its contact cells there, at half their defence (no attack) x their supply's factor: a line held by garrisons alone is
        // no empty border to rush.)
        private (double Ratio, double EnemyOrg) StrengthRatio(Theatre t, string side)
        {
            double own = 0, enemy = 0, org = 0, full = 0;
            foreach (DivisionState d in t.Divisions)
                if (d.SideId == side)
                    own += Power(d);
                else
                {
                    enemy += Power(d);
                    org += d.Organisation * Size(d);
                    full += FullOrganisation(d) * Size(d);
                }
            byte me = (byte)_f.SideIndex(side);
            foreach (int i in t.Cells)
                if (_f.Owner[i] != me && _f.Contact[i] && GarrisonLeft(i) > 0)
                    enemy += _f.GarrisonDefence[i] / 2 * (SupplyFloor + (1 - SupplyFloor) * _f.SupplyAt(i, _f.Owner[i]));
            return (enemy <= 0 ? double.PositiveInfinity : own / enemy, full > 0 ? org / full : 1);
        }

        // The divisions a side held back in reserve on a front at its last plan (Deploy; for the tests and H4).
        public int ReserveOf(string frontId, string side) => _reserves.TryGetValue((frontId, side), out int count) ? count : 0;

        // A side's orders for the hour on a theatre (see the class): its posture, its attacks, its advances into undefended enemy cells, then
        // where its others go.
        private void Plan(Theatre t, string side)
        {
            _planStamp++;
            string frontId = t.Key.Id;
            var mine = new List<DivisionState>();
            foreach (DivisionState d in t.Divisions)
                if (d.SideId == side && !_outbound.Contains(d))
                    mine.Add(d);
            // ((Rework P8, package H) A front the enemy's hold keeps closed stands still: both sides hold, every attack under way called off,
            // nothing walked into (LandBattle.Hold.cs).)
            if (Held(t))
            {
                foreach (DivisionState d in mine)
                    d.Attacking = null;
                _posture[(frontId, side)] = FrontPosture.Hold;
                _points.Remove((frontId, side));
                _secondPoints.Remove((frontId, side));
                return;
            }
            FrontSideState standing = _f.Standing(frontId).SideOf(side);
            double supply = SupplyOf(t.Cells, _f.SideIndex(side));
            if (standing.Holding ? supply >= ResumeAbove : supply < DefensiveBelow)
                standing.Holding = !standing.Holding;
            if (mine.Count == 0)
            {
                _posture[(frontId, side)] = FrontPosture.Hold;
                _points.Remove((frontId, side));
                _secondPoints.Remove((frontId, side));
                DropObjective(standing);
                DropPincer(standing);
                return;
            }
            // ((Front AI FA3: full offensive) Its level from the strength ratio; the front's other side rushing pushes too,
            // into the enemy's ground as well.)
            (double ratio, double enemyOrg) = StrengthRatio(t, side);
            standing.Aggression = Level(standing.Aggression, ratio, enemyOrg);
            var bars = Bars(standing.Aggression);
            FrontPosture posture = standing.Holding ? FrontPosture.Hold
                : side == t.Attacker || standing.Aggression == FrontAggression.Rush ? FrontPosture.Push : FrontPosture.Counter;
            _posture[(frontId, side)] = posture;
            byte me = (byte)_f.SideIndex(side);
            // ((Front AI FA2) Its objective, looked at every TransferHours: LandBattle.Objectives.cs. (Gone at once, between
            // those too, when its posture no longer allows it: holding, or counter-attacking and it isn't the side's own lost ground.)
            if (standing.Objective != null && (posture == FrontPosture.Hold || posture == FrontPosture.Counter && _map.Cell(standing.Objective) is LandCell held && _f.StartOwner[held.Index] != me))
                DropObjective(standing);
            // ((Front AI FA4) Its pincer likewise, LandBattle.Pincers.cs: it comes first, the objective waiting with its clock stopped.)
            if (standing.Pincer != null && !PincerAllowed(posture, standing, me))
                DropPincer(standing);
            // ((Front AI FA6) A pocket of its to relieve comes before both: the objective dropped, the pincer waiting with its clock stopped.)
            var (relief, reliefWay) = posture == FrontPosture.Hold ? (null, null) : ReliefFor(t, side, me);
            if (relief != null && standing.Objective != null)
                DropObjective(standing);
            if (relief != null)
            {
                if (standing.Pincer != null && _hour.Hour % TransferHours == 0)
                    standing.PincerSince = standing.PincerSince.AddHours(TransferHours);
            }
            else if (_hour.Hour % TransferHours == 0)
            {
                bool hadPincer = standing.Pincer != null;
                UpdatePincer(t, side, posture, standing, mine);
                if (hadPincer && standing.Objective != null)
                    standing.ObjectiveSince = standing.ObjectiveSince.AddHours(TransferHours);
                if (standing.Pincer == null)
                    PickObjective(t, side, posture, standing, mine);
            }

            // (1) Attacks: those under way go on while they can; then the enemy cells next to it, the best odds first.
            var busy = new HashSet<DivisionState>();
            foreach (DivisionState d in mine)
            {
                if (d.Attacking == null)
                    continue;
                LandCell target = _map.Cell(d.Attacking);
                // ((1.0.1 package 5) An attack on a cell gone unopposed called off: it is walked into below.)
                if (posture != FrontPosture.Hold && target != null && Opposed(target.Index, side) && d.MovingTo == null
                    && Adjacent(d, target) && d.Organisation >= BreakOffShare * FullOrganisation(d) && SupplyOf(d) > 0)
                    busy.Add(d);
                else
                    d.Attacking = null;
            }
            bool Fresh(DivisionState d) => d.MovingTo == null && d.MarchTo == null && d.Organisation >= bars.Org * FullOrganisation(d) && d.Strength >= bars.Strength && SupplyOf(d) > 0;
            // ((Front AI FA3: not when rushing) Careful or balanced, new attacks only while ReadyShare of its divisions standing
            // still there are fresh: a front rests after a push.)
            bool ready = standing.Aggression == FrontAggression.Rush;
            if (!ready)
            {
                double still = 0, rested = 0;
                foreach (DivisionState d in mine)
                    if (d.MovingTo == null)
                    {
                        still += Size(d);
                        if (Fresh(d))
                            rested += Size(d);
                    }
                ready = still > 0 && rested >= ReadyShare * still - 1e-9;
            }
            var mainTargets = new List<LandCell>();
            LandCell point = null, secondPoint = null;
            var movingTo = new HashSet<string>();
            foreach (DivisionState d in mine)
                if (d.MovingTo != null)
                    movingTo.Add(d.MovingTo);
            if (posture != FrontPosture.Hold)
            {
                double needed = bars.Odds;
                var defended = new SortedSet<int>();
                var open = new SortedSet<int>();
                foreach (DivisionState d in mine)
                {
                    if (CellOf(d) is not LandCell at)
                        continue;
                    foreach (int next in _f.Next[at.Index])
                    {
                        if (_f.Owner[next] == me)
                            continue;
                        // ((1.0.1 package 5: no brakes) Screened from afar with nothing of the enemy's within two cells
                        // (Unopposed): walked into, not attacked.)
                        if (Opposed(next, side))
                        {
                            if (busy.Contains(d) || ready && Fresh(d))
                                defended.Add(next);
                        }
                        else
                            open.Add(next);
                    }
                }
                List<DivisionState> Group(LandCell target)
                {
                    var going = new List<DivisionState>();
                    var fresh = new List<DivisionState>();
                    foreach (int next in _f.Next[target.Index])
                        if (_f.Owner[next] == me && _at[next] != null)
                            foreach (DivisionState d in _at[next])
                                if (d.SideId == side)
                                {
                                    if (busy.Contains(d))
                                    {
                                        if (d.Attacking == target.Id)
                                            going.Add(d);
                                    }
                                    else if (Fresh(d))
                                        fresh.Add(d);
                                }
                    fresh.Sort((a, b) => AttackOn(b, target).CompareTo(AttackOn(a, target)) is int c && c != 0 ? c : string.CompareOrdinal(a.Id, b.Id));
                    going.AddRange(fresh);
                    return Frontage(going);
                }
                var scored = new List<(LandCell Target, double Odds)>();
                foreach (int i in defended)
                    scored.Add((_map.Cells[i], Odds(Group(_map.Cells[i]), _map.Cells[i])));
                scored.Sort((a, b) => b.Odds.CompareTo(a.Odds) is int c && c != 0 ? c : a.Target.Index.CompareTo(b.Target.Index));
                // ((Rework I5: a beachhead joins the land war; away from a front it pushes for the nearest enemy port) A
                // beachhead of its on this theatre still on its line over the beach (BeachAim): the targets it has the odds on nearest that port
                // first, so its attacks and its point of attack go that way; the rest as before.)
                int aim = BeachAim(t, side);
                var (armA, armB) = aim >= 0 || relief != null ? (null, null) : PincerHeads(standing, me);
                double NearerArm(LandCell c) => Math.Min(GeoPoint.DistanceNm(c.Centre, armA.Centre), GeoPoint.DistanceNm(c.Centre, armB.Centre));
                if (aim >= 0)
                {
                    GeoPoint goal = _map.Cells[aim].Centre;
                    scored = scored.OrderBy(x => x.Odds >= needed ? 0 : 1).ThenBy(x => GeoPoint.DistanceNm(x.Target.Centre, goal)).ThenByDescending(x => x.Odds)
                        .ThenBy(x => x.Target.Index).ToList();
                }
                // ((Front AI FA6) A pocket to relieve: of the targets it has the odds on, those nearest the far end of its way out.)
                else if (relief != null)
                {
                    GeoPoint goal = relief.Centre;
                    scored = scored.OrderBy(x => x.Odds >= needed ? 0 : 1).ThenBy(x => x.Odds >= needed ? GeoPoint.DistanceNm(x.Target.Centre, goal) : 0).ThenByDescending(x => x.Odds)
                        .ThenBy(x => x.Target.Index).ToList();
                }
                // ((Front AI FA4) With a pincer, the same for its two arms: of the targets it has the odds on, those nearest either end of what's left of its corridor.)
                else if (armA != null)
                    scored = scored.OrderBy(x => x.Odds >= needed ? 0 : 1).ThenBy(x => x.Odds >= needed ? NearerArm(x.Target) : 0).ThenByDescending(x => x.Odds)
                        .ThenBy(x => x.Target.Index).ToList();
                // ((Front AI FA2) With no beachhead to serve, the same for its objective: of the targets it has the odds on, those nearest it first,
                // so the attacks and the point of attack (the reserve) go that way, round what it can't crack.)
                else if (_map.Cell(standing.Objective) is LandCell objective && _f.Owner[objective.Index] != me)
                {
                    GeoPoint goal = objective.Centre;
                    scored = scored.OrderBy(x => x.Odds >= needed ? 0 : 1).ThenBy(x => x.Odds >= needed ? GeoPoint.DistanceNm(x.Target.Centre, goal) : 0).ThenByDescending(x => x.Odds)
                        .ThenBy(x => x.Target.Index).ToList();
                }
                _targets[(frontId, side)] = scored;
                foreach (var (target, _) in scored)
                {
                    List<DivisionState> group = Group(target);
                    if (group.Count == 0)
                        continue;
                    double odds = Odds(group, target);
                    bool going = group.Any(d => d.Attacking == target.Id);
                    // ((Front AI FA3) Resting (not `ready`), no new target: only an attack under way goes on, its fresh
                    // divisions next to it still joining it (Group: "attacks under way go on").)
                    if (!ready && !going)
                        continue;
                    if (odds >= needed || going && odds >= needed * 0.8)
                        foreach (DivisionState d in group)
                        {
                            d.Attacking = target.Id;
                            busy.Add(d);
                        }
                    else
                        foreach (DivisionState d in group)
                            if (d.Attacking == target.Id)
                            {
                                d.Attacking = null;
                                busy.Remove(d);
                            }
                }
                var attacked = new HashSet<string>();
                foreach (DivisionState d in mine)
                    if (d.Attacking != null)
                        attacked.Add(d.Attacking);
                int many = Math.Max(1, mine.Count / 8);
                mainTargets = scored.Select(x => x.Target).OrderByDescending(x => attacked.Contains(x.Id) ? 1 : 0)
                    .ThenBy(x => DefencePower(x)).ThenBy(x => x.Index).Take(many).ToList();
                // ((Rework I0) Its point of attack: the best odds (scored's first); counter-attacking, only one it attacks now;
                // on the theatre's own front first: its ring's cells of other fronts (France beyond the Central
                // Front) only with none there, the mass not drawn off its front.)
                point = scored.Where(x => posture == FrontPosture.Push || attacked.Contains(x.Target.Id)).Select(x => x.Target)
                    .OrderBy(x => _f.KeyOf[x.Index] == t.Key.Index ? 0 : 1).FirstOrDefault();
                // ((Front AI FA6) Relieving a pocket: the target nearest the far end of its way out within PincerArmNm of it, else that end itself.)
                if (relief != null && aim < 0)
                    point = scored.Select(x => x.Target).FirstOrDefault(x => GeoPoint.DistanceNm(x.Centre, relief.Centre) <= PincerArmNm) ?? relief;
                // ((Front AI FA4: two arms) With a pincer, a point of attack at each end of what's left of its corridor, the reserve split between the
                // two (Deploy): for each arm the first target by the same rule within PincerArmNm of its end, else that end itself (an empty corridor cell
                // is walked into by what gathers next to it); with one cell left, all of it there.)
                if (armA != null)
                {
                    LandCell Arm(LandCell own, LandCell other) => scored.Where(x => posture == FrontPosture.Push || attacked.Contains(x.Target.Id)).Select(x => x.Target)
                        .Where(x => GeoPoint.DistanceNm(x.Centre, own.Centre) <= Math.Min(PincerArmNm, GeoPoint.DistanceNm(x.Centre, other.Centre)))
                        .OrderBy(x => _f.KeyOf[x.Index] == t.Key.Index ? 0 : 1).FirstOrDefault() ?? own;
                    point = Arm(armA, armB);
                    LandCell pointB = Arm(armB, armA);
                    secondPoint = pointB != point ? pointB : null;
                }

                // (2) Advances: an undefended enemy cell next to it walked into by a division its own cell can spare (the holder retakes its
                // own ground only).
                foreach (int i in open)
                {
                    LandCell empty = _map.Cells[i];
                    // ((Front AI FA6) Counter-attacking, the enemy's own ground only along a pocket's way out; (1.0.1 package 5: a
                    // land unit with nothing facing it on a front advances, no brakes) or unopposed.)
                    if (!MayWalkIn(posture, _f.StartOwner[i] == me, reliefWay?.Contains(i) == true) && !Unopposed(i, side) || movingTo.Contains(empty.Id))
                        continue;
                    DivisionState spare = null;
                    double fastest = double.MaxValue;
                    foreach (int x in _f.Next[i])
                        if (_f.Owner[x] == me && _at[x] != null)
                            foreach (DivisionState d in _at[x])
                                if (d.SideId == side && !busy.Contains(d) && d.MovingTo == null && d.MarchTo == null && SupplyOf(d) > 0
                                    && d.Organisation >= AdvanceOrgShare * FullOrganisation(d) && CanSpare(x, d, side))
                                {
                                    double hours = MoveHours(d, empty, t.CellHours);
                                    if (hours < fastest - 1e-9 || Math.Abs(hours - fastest) <= 1e-9 && string.CompareOrdinal(d.Id, spare.Id) < 0)
                                    {
                                        fastest = hours;
                                        spare = d;
                                    }
                                }
                    if (spare != null)
                    {
                        StartMove(spare, empty, t.CellHours);
                        movingTo.Add(empty.Id);
                    }
                }

                // (2b) ((Rework I0: a beaten side's empty ground left untaken, Korea's
                // last 20 cells for weeks, no division of the pusher's next to them) Pushing, its enemy's empty cells next to its ground
                // there (not defended, none of its divisions on its way in nor next to them): one of its divisions holding no sector (its
                // reserve, its spare ones), free, supplied and with AdvanceOrgShare of its organisation, sent a step toward its cell next to
                // each, the nearest (Send), at most a quarter of its divisions an hour, the cells by index.)
                if (posture == FrontPosture.Push)
                {
                    var loose = mine.Where(d => !busy.Contains(d) && d.MovingTo == null && !_sectorOf.ContainsKey(d) && SupplyOf(d) > 0
                                                && d.Organisation >= AdvanceOrgShare * FullOrganisation(d) && CellOf(d) is LandCell c && InTheatre(c.Index, t)).ToList();
                    int budget = Math.Max(1, mine.Count / 4);
                    foreach (int i in t.Cells)
                    {
                        if (budget <= 0 || loose.Count == 0)
                            break;
                        if (_f.Owner[i] == me)
                            continue;
                        // ((Optimise first.) Its cell of ours next to it looked for first, the cheapest test.)
                        int via = -1;
                        foreach (int x in _f.Next[i])
                            if (_f.Owner[x] == me && InTheatre(x, t) && (via < 0 || x < via))
                                via = x;
                        // ((1.0.1 package 5) An unopposed cell counted empty: the reserve comes up to it too.)
                        if (via < 0 || open.Contains(i) || movingTo.Contains(_map.Cells[i].Id) || Opposed(i, side))
                            continue;
                        if (Send(t, via, side, loose))
                            budget--;
                    }
                }
            }
            if (point != null)
                _points[(frontId, side)] = point.Id;
            else
                _points.Remove((frontId, side));
            if (secondPoint != null)
                _secondPoints[(frontId, side)] = secondPoint.Id;
            else
                _secondPoints.Remove((frontId, side));
            Deploy(t, side, mine, posture, mainTargets, point, busy, movingTo, secondPoint);
        }

        // (Rework I5) The cell of the enemy port a side's beachhead on a theatre pushes for (Beachhead.Aim, FrontOutcomes), while the
        // beachhead is kept (on its line over the beach, linked to nothing else) and the port still the enemy's; -1 with none. (Few
        // beachheads, none most of the war: a look at each, once a plan.)
        private int BeachAim(Theatre t, string side)
        {
            if (_state.Fronts.Beachheads.Count == 0)
                return -1;
            int me = _f.SideIndex(side);
            foreach (Beachhead head in _state.Fronts.Beachheads)
                if (head.SideId == side && head.Aim != null && _map.Cell(head.CellId) is LandCell at && InTheatre(at.Index, t)
                    && _f.PortCellOf(head.Aim) is int port && port >= 0 && _f.Owner[port] != me)
                    return port;
            return -1;
        }

        // (Rework I0) Each front and side's point of attack at its last plan (Plan; not saved: worked out from the state each hour).
        private readonly Dictionary<(string, string), string> _points = new Dictionary<(string, string), string>();

        // (Rework I0; the tests, the log) A side's point of attack on a front at its last plan (its cell id), null with none.
        public string PointOf(string frontId, string side) => _points.TryGetValue((frontId, side), out string id) ? id : null;

        // A division its cell can do without: another of its side stays there, or no enemy division is next to it.
        private bool CanSpare(int cell, DivisionState d, string side)
        {
            foreach (DivisionState o in At(cell))
                if (o != d && o.SideId == side && o.MovingTo == null && o.MarchTo == null)
                    return true;
            byte me = (byte)_f.SideIndex(side);
            foreach (int n in _f.Next[cell])
                if (_f.Owner[n] != me && HasEnemy(n, side))
                    return false;
            return true;
        }

        // Each side's sectors on each theatre fought over this hour, from the state alone (a loaded save plans the
        // same): its line (its cells next to an enemy cell there); its reserve, ReserveShare of its divisions there: (Rework I0) its armoured
        // and mechanised first (its mass), then those not attacking off the line (as they stand, in order), then the extra ones of a line
        // cell holding two or more (the weakest first), then the weakest of the rest; the others hold the line in sectors (FrontSectors.Assign:
        // each its frontage, wider when too few), the spare ones massed by Deploy. Every line cell in a sector is screened by its holder
        // (ScreenOf); a stretch with no holder (too few divisions for all of them) is left to H2's rules (the cells next to a division, the garrisons) and counted in SectorCover.
        private void Sectors()
        {
            var planned = new HashSet<(string, string)>();
            foreach (Theatre t in Theatres)
            {
                if (t.Divisions.Count == 0)
                    continue;
                foreach (string side in _sides)
                {
                    var key = (t.Key.Id, side);
                    planned.Add(key);
                    SetSectors(key, PlanSectors(t, side));
                }
            }
            foreach (var key in _plans.Keys.Where(k => !planned.Contains(k)).ToList())
            {
                SetSectors(key, null);
                SectorCover.Remove(key);
            }
        }

        // ((Rework I0: optimise first) Each front and side's last sectors with everything they were planned from (the
        // theatre's cells and their holders, its line and its cells' supply groups and garrisons, each of its divisions as PlanSectors reads
        // it): planned again only when one of those changed, else the same plan and cover, to the bit.)
        private readonly Dictionary<(string, string), ((ulong, ulong) Inputs, SectorPlan Plan, (int, int, int, int, int) Cover)> _sectorCache =
            new Dictionary<(string, string), ((ulong, ulong), SectorPlan, (int, int, int, int, int))>();

        // (PlanSectors' inputs folded into two independent 64-bit hashes as they are read: no list built each hour.)
        private struct Inputs
        {
            private ulong _a, _b;

            public static Inputs Start() => new Inputs { _a = 14695981039346656037, _b = 0x9E3779B97F4A7C15 };

            public void Add(long value)
            {
                unchecked
                {
                    _a = (_a ^ (ulong)value) * 1099511628211;
                    _b = (_b + (ulong)value) * 0xBF58476D1CE4E5B9;
                    _b ^= _b >> 31;
                }
            }

            public void Add(string value)
            {
                if (value == null)
                {
                    Add(-7);
                    return;
                }
                Add(value.Length);
                foreach (char c in value)
                    Add(c);
            }

            public (ulong, ulong) Value => (_a, _b);
        }

        // (PlanSectors' inputs by number: each division seen a serial of its own, each type string a number.)
        private int Serial(DivisionState d)
        {
            if (!_serials.TryGetValue(d, out int n))
                _serials[d] = n = _serials.Count;
            return n;
        }

        private int Intern(string text)
        {
            if (text == null)
                return -1;
            if (!_interned.TryGetValue(text, out int n))
                _interned[text] = n = _interned.Count;
            return n;
        }

        private readonly Dictionary<DivisionState, int> _serials = new Dictionary<DivisionState, int>();
        private readonly Dictionary<string, int> _interned = new Dictionary<string, int>(StringComparer.Ordinal);

        private SectorPlan PlanSectors(Theatre t, string side)
        {
            byte me = (byte)_f.SideIndex(side);
            var mine = new List<DivisionState>();
            foreach (DivisionState d in t.Divisions)
                if (d.SideId == side && !_outbound.Contains(d))
                    mine.Add(d);
            var line = new List<int>();
            foreach (int i in t.Cells)
                if (_f.Owner[i] == me)
                    foreach (int x in _f.Next[i])
                        if (_f.Owner[x] != me)
                        {
                            line.Add(i);
                            break;
                        }
            Inputs inputs = Inputs.Start();
            // (The theatre's cells, which ones (their holders matter only along the line, below): hashed once a step for both sides.)
            if (t.CellsHash == default)
            {
                Inputs cells = Inputs.Start();
                cells.Add(t.Cells.Count);
                foreach (int i in t.Cells)
                    cells.Add(i);
                t.CellsHash = cells.Value;
            }
            inputs.Add((long)t.CellsHash.Item1);
            inputs.Add((long)t.CellsHash.Item2);
            inputs.Add(line.Count);
            foreach (int i in line)
                inputs.Add(((long)i << 40) | ((long)(uint)_f.Comp[i] << 1) | (GarrisonLeft(i) > 0 ? 1L : 0L));
            // (A division's strength read only by bands of ReserveBand, and the weakest first among those sharing a line cell: those.)
            inputs.Add(mine.Count);
            foreach (DivisionState d in mine)
            {
                // ((Optimise first.) Each by number, not by its strings: the division (its serial here), its cells (their
                // indices; -1 off the map, -2 none) and its type (interned).)
                LandCell at = _map.Cell(d.MovingTo ?? d.CellId);
                inputs.Add(Serial(d));
                inputs.Add(CellOf(d)?.Index ?? (d.CellId == null ? -2 : -1));
                inputs.Add(d.MovingTo == null ? -2 : _map.Cell(d.MovingTo)?.Index ?? -1);
                inputs.Add(d.SectorCentre == null ? -2 : _map.Cell(d.SectorCentre)?.Index ?? -1);
                inputs.Add(Intern(d.Type));
                inputs.Add((long)Math.Floor(d.Strength / ReserveBand) * 8 + (d.Attacking == null ? 4 : 0) + (d.Brigade ? 2 : 0));
                inputs.Add(at == null ? -1 : _f.Comp[at.Index]);
            }
            foreach (int i in line)
            {
                int own = 0;
                foreach (DivisionState d in At(i))
                    if (d.SideId == side)
                        own++;
                if (own >= 2)
                    foreach (DivisionState d in At(i).Where(d => d.SideId == side).OrderBy(d => d.Strength).ThenBy(d => d.Id, StringComparer.Ordinal))
                        inputs.Add(Serial(d));
            }
            var cacheKey = (t.Key.Id, side);
            if (_sectorCache.TryGetValue(cacheKey, out var cached) && cached.Inputs == inputs.Value)
            {
                SectorCover[cacheKey] = cached.Cover;
                return cached.Plan;
            }
            SectorPlan fresh = PlanSectors(t, side, me, mine, line);
            _sectorCache[cacheKey] = (inputs.Value, fresh, SectorCover[cacheKey]);
            return fresh;
        }

        private readonly Dictionary<(string, string), ((ulong, ulong) Line, List<List<int>> Stretches, List<(ulong, ulong)> Hashes)> _stretchCache =
            new Dictionary<(string, string), ((ulong, ulong), List<List<int>>, List<(ulong, ulong)>)>();
        private readonly Dictionary<((ulong, ulong), int), (int, double)> _nearestCache = new Dictionary<((ulong, ulong), int), (int, double)>();

        private SectorPlan PlanSectors(Theatre t, string side, byte me, List<DivisionState> mine, List<int> line)
        {
            var plan = new SectorPlan();
            var onLine = new HashSet<int>(line);
            if (mine.Count == 0)
            {
                SectorCover[(t.Key.Id, side)] = (line.Count, 0, 0, 0, line.Count);
                return plan;
            }
            int reserveCount = (int)Math.Round(ReserveShare * mine.Count);
            bool OffLine(string id) => _map.Cell(id) is LandCell c && InTheatre(c.Index, t) && !onLine.Contains(c.Index);
            // (The reserve chosen afresh each hour, as H2's: the worn rotate out and the fresh in (keeping last hour's
            // reserve stopped the pushing side's attacks: the Central Front at 3:1 held 120 days). The cuts stay put all the same: they are
            // made between neighbours' last centres (FrontSectors), so a holder swapped moves only its neighbours'.)
            var free = mine.Where(d => d.Attacking == null).ToList();
            // ((Rework I0: a thin line and mass; it masses its armoured and mechanised reserve where it attacks) The armoured and
            // mechanised first, attacking or not (the mass is where it attacks: Deploy leaves those attacking where they are), the strongest
            // by bands of ReserveBand (the freshest the mass; a worn one back on the line), then by id; one division left for the line at
            // least.)
            foreach (DivisionState d in mine.Where(d => Mobile(d) && (d.MovingTo == null || _map.Cell(d.MovingTo) is LandCell to && InTheatre(to.Index, t)))
                         .OrderByDescending(d => Math.Floor(d.Strength / ReserveBand)).ThenBy(d => d.Id, StringComparer.Ordinal))
                if (plan.Reserve.Count < Math.Min(reserveCount, mine.Count - 1))
                    plan.Reserve.Add(d);
            foreach (DivisionState d in free.Where(d => OffLine(d.CellId) && (d.MovingTo == null || OffLine(d.MovingTo))))
                if (plan.Reserve.Count < reserveCount)
                    plan.Reserve.Add(d);
            // Only cells with multiple eligible holders can contribute reserves.
            // Preserve cell order and leave one holder, including any busy one.
            if (plan.Reserve.Count < reserveCount)
            {
                foreach (int i in line.OrderBy(i => i))
                {
                    if (plan.Reserve.Count >= reserveCount) break;
                    var occupants = At(i);
                    if (occupants.Count < 2) continue;
                    var here = occupants.Where(d => d.SideId == side && !plan.Reserve.Contains(d) &&
                        !InTransit(d) && !_outbound.Contains(d)).ToList();
                    if (here.Count < 2) continue;
                    foreach (var d in here.Where(d => d.Attacking == null && d.MovingTo == null)
                        .OrderBy(d => d.Strength).ThenBy(d => d.Id, StringComparer.Ordinal).Take(here.Count - 1))
                    {
                        if (plan.Reserve.Count >= reserveCount) break;
                        plan.Reserve.Add(d);
                    }
                }
            }
            // (The weakest by bands of ReserveBand points of strength: a division rotates out once it is a band more worn, not on every hour's
            // small change; the cuts stay put meanwhile.)
            int limit = Math.Min(reserveCount, mine.Count - 1);
            if (plan.Reserve.Count < limit)
                foreach (DivisionState d in free.Where(d => d.MovingTo == null && !plan.Reserve.Contains(d))
                             .OrderBy(d => Math.Floor(d.Strength / ReserveBand)).ThenBy(d => d.Id, StringComparer.Ordinal))
                {
                    if (plan.Reserve.Count >= limit) break;
                    plan.Reserve.Add(d);
                }
            // (Each holder with its last sector's centre: the cuts kept while the stretch and its holders are.)
            var holders = new List<(DivisionState, int, int, int)>();
            foreach (DivisionState d in mine)
                if (!plan.Reserve.Contains(d) && _map.Cell(d.MovingTo ?? d.CellId) is LandCell at)
                    holders.Add((d, at.Index, FrontSectors.FrontageCells(d.Type, d.Brigade), _map.Cell(d.SectorCentre)?.Index ?? -1));
            // ((Rework I0: optimise first) The line's stretches kept while the line is the same; each holder's cell's nearest
            // place on each, by stretch, kept while the stretch is.)
            Inputs lineHash = Inputs.Start();
            lineHash.Add(line.Count);
            foreach (int i in line)
                lineHash.Add(i);
            var stretchKey = (t.Key.Id, side);
            List<List<int>> stretches;
            List<(ulong, ulong)> stretchHashes;
            if (_stretchCache.TryGetValue(stretchKey, out var kept) && kept.Line == lineHash.Value)
                (stretches, stretchHashes) = (kept.Stretches, kept.Hashes);
            else
            {
                stretches = FrontSectors.Stretches(line, i => _f.Next[i]);
                stretchHashes = new List<(ulong, ulong)>();
                foreach (List<int> s in stretches)
                {
                    Inputs h = Inputs.Start();
                    h.Add(s.Count);
                    foreach (int c in s)
                        h.Add(c);
                    stretchHashes.Add(h.Value);
                }
                _stretchCache[stretchKey] = (lineHash.Value, stretches, stretchHashes);
            }
            if (_nearestCache.Count > 200000)
                _nearestCache.Clear();
            (int, double) NearestOf(int cell, int k)
            {
                var key = (stretchHashes[k], cell);
                if (!_nearestCache.TryGetValue(key, out var found))
                    _nearestCache[key] = found = FrontSectors.Nearest(cell, stretches[k], Nm, AtLeastNm);
                return found;
            }
            (plan.Sectors, plan.Spare) = FrontSectors.Assign(stretches, holders, (a, b) => Nm(a, b),
                                                             (a, b) => _f.Comp[a] == _f.Comp[b], AtLeastNm, NearestOf);
            // (Uncovered: line cells in no sector and with no garrison (a garrison defends its cell: never walked into) though a holder could
            // walk to them; cut off: those of a pocket none can.)
            var covered = new HashSet<int>(plan.Sectors.SelectMany(s => s.Cells).Concat(line.Where(c => GarrisonLeft(c) > 0)));
            var reachable = new HashSet<int>(holders.Select(h => _f.Comp[h.Item2]));
            SectorCover[(t.Key.Id, side)] = (line.Count, plan.Sectors.Count, plan.Sectors.Sum(s => s.Frontage),
                                              line.Count(c => !covered.Contains(c) && reachable.Contains(_f.Comp[c])),
                                              line.Count(c => !covered.Contains(c) && !reachable.Contains(_f.Comp[c])));
            var centreOf = plan.Sectors.ToDictionary(s => s.Holder, s => _map.Cells[s.Centre].Id);
            foreach (DivisionState d in mine)
                d.SectorCentre = centreOf.TryGetValue(d, out string id) ? id : null;
            return plan;
        }

        // A front and side's sectors replaced (null: none), the lookups by holder and by cell with them.
        private void SetSectors((string, string) key, SectorPlan plan)
        {
            if (_plans.TryGetValue(key, out SectorPlan old))
                foreach (FrontSectors.Sector s in old.Sectors)
                {
                    if (_sectorOf.TryGetValue(s.Holder, out FrontSectors.Sector now) && now == s)
                        _sectorOf.Remove(s.Holder);
                    foreach (int c in s.Cells)
                        _sectorsAt[c]?.Remove(s);
                }
            if (plan == null)
            {
                _plans.Remove(key);
                return;
            }
            _plans[key] = plan;
            foreach (FrontSectors.Sector s in plan.Sectors)
            {
                _sectorOf[s.Holder] = s;
                foreach (int c in s.Cells)
                    (_sectorsAt[c] ??= new List<FrontSectors.Sector>()).Add(s);
            }
        }

        // A division's sector this hour (null: in reserve, spare, or on no line), for the map's counters (FrontCounters: one per
        // sector at its centre) and the tests.
        internal FrontSectors.Sector SectorOf(DivisionState d) => d != null && _sectorOf.TryGetValue(d, out FrontSectors.Sector s) ? s : null;

        // (Its sector, only while it stands in place to screen it: the map draws it at the centre only then.)
        internal FrontSectors.Sector SectorInPlace(DivisionState d) =>
            SectorOf(d) is FrontSectors.Sector s && CellOf(d) is LandCell at && InPlace(s, at) ? s : null;

        // Where a side's divisions on a theatre go (H2's, see the class; by sectors): its reserve and sectors as planned at the
        // hour's start (Sectors); each holder a step toward its sector's centre unless attacking or standing near it; the spare ones to its
        // threatened cells (a second division, not when pushing) and its main targets (massed when pushing), and to the line cells of a
        // stretch no sector holds (the unscreened first, from the reserve if need be); the rest and the reserve a cell behind its main effort or
        // its most threatened line cell (kept ReserveKeepHours unless lost). Each a step at a time through its own cells there.
        // (Rework I0: the mass) At a point of attack (`point`), the reserve's free divisions (armour and mechanised first:
        // Sectors) first to its side's cells about it, FrontageDivisions a cell, the nearest first; the rest a cell behind it, as before.
        // Those of the reserve attacking stay where they are.
        private void Deploy(Theatre t, string side, List<DivisionState> mine, FrontPosture posture, List<LandCell> mainTargets, LandCell point, HashSet<DivisionState> busy, HashSet<string> movingTo, LandCell secondPoint = null)
        {
            byte me = (byte)_f.SideIndex(side);
            int m = t.Cells.Count;
            // ((Rework I0: optimise first) The theatre's scratch arrays kept from plan to plan, cleared to its size.)
            if (_need.Length < m)
            {
                _need = new int[m];
                _threat = new double[m];
                _isLine = new bool[m];
            }
            int[] need = _need;
            double[] threat = _threat;
            bool[] isLine = _isLine;
            Array.Clear(need, 0, m);
            Array.Clear(threat, 0, m);
            Array.Clear(isLine, 0, m);
            var line = new List<int>();
            int L(int i) => _local[i];
            _plans.TryGetValue((t.Key.Id, side), out SectorPlan plan);
            plan ??= new SectorPlan();
            // ((Optimise first.) A cell in one of its sectors: the by-cell lookup (SetSectors), its side's (a cell is in one
            // theatre only, so one of this plan's).)
            bool InSector(int c)
            {
                if (_sectorsAt[c] != null)
                    foreach (FrontSectors.Sector s in _sectorsAt[c])
                        if (s.Holder.SideId == side)
                            return true;
                return false;
            }
            foreach (int i in t.Cells)
            {
                if (_f.Owner[i] != me)
                    continue;
                LandCell cell = _map.Cells[i];
                double enemy = 0;
                bool front = false;
                foreach (int x in _f.Next[i])
                    if (_f.Owner[x] != me)
                    {
                        front = true;
                        if (_at[x] != null)
                            foreach (DivisionState d in _at[x])
                                if (d.SideId != side)
                                    enemy += AttackOn(d, cell);
                    }
                if (!front)
                    continue;
                isLine[L(i)] = true;
                line.Add(i);
                // (A line cell of no sector wants a division, as H2's every line cell did; a sector's are its holder's.)
                need[L(i)] = InSector(i) ? 0 : 1;
                // ((Rework I0: optimise first) Its defence as the plan's odds have it (DefencePower: the same sum, once).)
                threat[L(i)] = enemy - DefencePower(cell);
            }
            // (A sector's most threatened cell, the enemy stronger than its screen there: a second division, when not pushing.)
            if (posture != FrontPosture.Push)
                foreach (FrontSectors.Sector s in plan.Sectors)
                {
                    int worst = -1;
                    foreach (int c in s.Cells)
                        if (threat[L(c)] > 0 && (worst < 0 || threat[L(c)] > threat[L(worst)] || threat[L(c)] == threat[L(worst)] && c < worst))
                            worst = c;
                    if (worst >= 0)
                        need[L(worst)] = Math.Max(need[L(worst)], worst == s.Centre ? 2 : 1);
                }
            if (posture == FrontPosture.Push)
                foreach (LandCell target in mainTargets)
                    foreach (int x in _f.Next[target.Index])
                        if (_f.Owner[x] == me && InTheatre(x, t))
                            need[L(x)] = (int)FrontageDivisions;

            var reserve = mine.Where(d => plan.Reserve.Contains(d)).ToList();
            var inReserve = new HashSet<DivisionState>(reserve);
            bool Free(DivisionState d) => !busy.Contains(d) && d.MovingTo == null && CellOf(d) is LandCell c && InTheatre(c.Index, t);
            int OwnStanding(int i)
            {
                int count = 0;
                foreach (DivisionState d in At(i))
                    if (d.SideId == side && !inReserve.Contains(d))
                        count++;
                return count;
            }

            // The holders: each a step at a time toward its sector's centre once out of its sector (left where it is while attacking, moving or
            // in its sector: no shuffling as the sectors shift a cell; the map draws its counter at the centre all the same).
            // (When pushing, one massed by a main target stays there too: the main effort, H2's massing, is not walked off to a sector.)
            var mainEffort = new HashSet<int>();
            if (posture == FrontPosture.Push)
                foreach (LandCell target in mainTargets)
                    foreach (int x in _f.Next[target.Index])
                        mainEffort.Add(x);
            var holding = new HashSet<DivisionState>();
            foreach (FrontSectors.Sector s in plan.Sectors)
            {
                DivisionState d = s.Holder;
                if (!mine.Contains(d) || inReserve.Contains(d))
                    continue;
                holding.Add(d);
                if (busy.Contains(d) || d.MovingTo != null || CellOf(d) is not LandCell at || !InTheatre(at.Index, t))
                    continue;
                // (In place as ScreenOf has it: in its run or next to it: it screens it all from there.)
                if (InPlace(s, at) || mainEffort.Contains(at.Index))
                    continue;
                Toward(s.Centre, me, t);
                int step = NextToward(at.Index);
                if (step >= 0 && step != at.Index)
                    StartMove(d, _map.Cells[step], t.CellHours);
            }

            var available = new List<DivisionState>();
            var placed = new SortedDictionary<int, List<DivisionState>>();
            foreach (DivisionState d in mine)
            {
                if (inReserve.Contains(d) || _map.Cell(d.MovingTo ?? d.CellId) is not LandCell cell || !InTheatre(cell.Index, t))
                    continue;
                if (!placed.TryGetValue(cell.Index, out List<DivisionState> list))
                    placed[cell.Index] = list = new List<DivisionState>();
                list.Add(d);
            }
            foreach (var entry in placed)
            {
                int keep = need[L(entry.Key)];
                // No ordering is needed when all units stay or only one is available.
                need[L(entry.Key)] = Math.Max(0, keep - entry.Value.Count);
                if (keep >= entry.Value.Count) continue;
                if (entry.Value.Count == 1)
                {
                    var only = entry.Value[0];
                    if (Free(only) && !holding.Contains(only)) available.Add(only);
                    continue;
                }
                // (The holders count where they stand, never sent off: they are the line.)
                var ordered = entry.Value.OrderByDescending(d => holding.Contains(d) ? 1 : 0).ThenByDescending(d => busy.Contains(d) ? 1 : 0)
                    .ThenByDescending(d => d.MovingTo != null ? 1 : 0).ThenByDescending(d => d.Strength).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
                foreach (DivisionState d in ordered.Skip(keep))
                    if (Free(d) && !holding.Contains(d))
                        available.Add(d);
            }
            bool Covered(int c)
            {
                if (InSector(c))
                    return true;
                foreach (int x in _f.Next[c])
                    if (_f.Owner[x] == me && _at[x] != null)
                        foreach (DivisionState o in _at[x])
                            if (o.SideId == side && !inReserve.Contains(o) && o.Organisation > 0)
                                return true;
                return false;
            }
            var gaps = line.Where(c => need[L(c)] > 0 && OwnStanding(c) == 0 && !movingTo.Contains(_map.Cells[c].Id))
                .Select(c => (Cell: c, Open: !Covered(c)))
                .OrderByDescending(g => g.Open ? 1 : 0).ThenByDescending(g => threat[L(g.Cell)]).ThenBy(g => g.Cell).ToList();
            // ((Rework I0) The reserve's free ones only are sent anywhere: one attacking stays at it.)
            var mass = reserve.Where(Free).ToList();
            int gone = 0;
            foreach (var (gap, unscreened) in gaps)
            {
                if (Send(t, gap, side, available))
                    need[L(gap)]--;
                else if (unscreened && Send(t, gap, side, mass))
                {
                    need[L(gap)]--;
                    gone++;
                }
            }
            _reserves[(t.Key.Id, side)] = reserve.Count - gone;
            if (available.Count != 0)
                foreach (int c in t.Cells.Where(c => need[L(c)] > 0).OrderByDescending(c => threat[L(c)]).ThenBy(c => c))
                    while (need[L(c)] > 0 && available.Count > 0 && Send(t, c, side, available))
                        need[L(c)]--;
            if (point != null)
            {
                var massing = new HashSet<DivisionState>(mass);
                var there = new Dictionary<int, int>();
                var refused = new HashSet<int>();
                // One of `from` sent next to a point of attack: to the first cell there short of FrontageDivisions.
                string SendOneTo(LandCell at, List<DivisionState> from)
                {
                    foreach (int a in _f.Next[at.Index].Where(x => _f.Owner[x] == me && InTheatre(x, t)).OrderBy(x => x).ToList())
                    {
                        if (refused.Contains(a))
                            continue;
                        string id = _map.Cells[a].Id;
                        if (!there.TryGetValue(a, out int count))
                            count = mine.Count(d => !massing.Contains(d) && (d.MovingTo == id || d.MovingTo == null && d.CellId == id));
                        there[a] = count;
                        if (count >= FrontageDivisions)
                            continue;
                        if (!Send(t, a, side, from))
                        {
                            refused.Add(a);
                            continue;
                        }
                        there[a] = count + 1;
                        return id;
                    }
                    return null;
                }
                if (secondPoint == null)
                {
                    while (mass.Count > 0 && SendOneTo(point, mass) != null)
                    {
                    }
                    _gathered.Remove((t.Key.Id, side));
                }
                else
                {
                    // ((Front AI FA4: half toward each; else a lone division always went to the first arm, then divisions shuttled
                    // between the arms as the hourly sums changed) Each division of the reserve joins an arm once, for the pincer's life (saved), the arm
                    // with fewer of those in the reserve now, the nearer on a tie.
                    double To(DivisionState d, LandCell arm) => _map.Cell(d.MovingTo ?? d.CellId) is LandCell c ? GeoPoint.DistanceNm(c.Centre, arm.Centre) : double.MaxValue;
                    Dictionary<string, int> arms = _f.Standing(t.Key.Id).SideOf(side).PincerArms;
                    int InArm(int arm) => reserve.Count(d => arms.TryGetValue(d.Id, out int has) && has == arm);
                    foreach (DivisionState d in reserve.OrderBy(d => d.Id, StringComparer.Ordinal))
                        if (!arms.ContainsKey(d.Id))
                        {
                            int a = InArm(0), b = InArm(1);
                            arms[d.Id] = a < b || a == b && To(d, point) <= To(d, secondPoint) ? 0 : 1;
                        }
                    var toFirst = mass.Where(d => arms[d.Id] == 0).ToList();
                    var toSecond = mass.Where(d => arms[d.Id] != 0).ToList();
                    var gathered = new List<(int Arm, string Cell, string Division)>();
                    void Gather(int arm, LandCell at, List<DivisionState> from)
                    {
                        while (from.Count > 0)
                        {
                            var before = new List<DivisionState>(from);
                            if (SendOneTo(at, from) is not string cell)
                                return;
                            gathered.Add((arm, cell, before.First(d => !from.Contains(d)).Id));
                        }
                    }
                    Gather(0, point, toFirst);
                    Gather(1, secondPoint, toSecond);
                    mass = toFirst.Concat(toSecond).ToList();
                    _gathered[(t.Key.Id, side)] = gathered;
                }
            }
            available.AddRange(mass);
            if (available.Count == 0)
                return;
            FrontSideState standing = _f.Standing(t.Key.Id).SideOf(side);
            LandCell behind = _map.Cell(standing.ReserveCell);
            if (behind == null || _f.Owner[behind.Index] != me || !InTheatre(behind.Index, t) || (_hour - standing.ReserveSince).TotalHours >= ReserveKeepHours)
            {
                int front = point != null
                    ? _f.Next[point.Index].Where(x => _f.Owner[x] == me && InTheatre(x, t)).DefaultIfEmpty(-1).Min()
                    : line.OrderByDescending(c => threat[L(c)]).ThenBy(c => c).DefaultIfEmpty(-1).First();
                int chosen = front < 0 ? -1 : _f.Next[front].Where(x => _f.Owner[x] == me && InTheatre(x, t) && !isLine[L(x)]).DefaultIfEmpty(front).Min();
                if (chosen >= 0 && (behind == null || chosen != behind.Index))
                {
                    behind = _map.Cells[chosen];
                    standing.ReserveCell = behind.Id;
                    standing.ReserveSince = _hour;
                }
                else if (chosen >= 0)
                    standing.ReserveSince = _hour;
            }
            if (behind == null || !InTheatre(behind.Index, t))
                return;
            Toward(behind.Index, me, t);
            foreach (DivisionState d in available)
            {
                if (CellOf(d) is not LandCell at)
                    continue;
                int step = NextToward(at.Index);
                if (d.MovingTo != null || busy.Contains(d) || at == behind || !isLine[L(at.Index)] && at.Neighbours.Contains(behind) || step < 0)
                    continue;
                StartMove(d, _map.Cells[step], t.CellHours);
            }
        }

        // The nearest free division to a cell (standing), through its side's cells in the theatre, sent a step toward it (or kept there).
        private bool Send(Theatre t, int to, string side, List<DivisionState> available)
        {
            if (available.Count == 0)
                return false;
            _sendStamp++;
            foreach (DivisionState d in available)
                if (d.MovingTo == null && CellOf(d) is LandCell at)
                    _sendMark[at.Index] = _sendStamp;
            Toward(to, (byte)_f.SideIndex(side), t, stopAt: c => _sendMark[c] == _sendStamp);
            DivisionState best = null;
            int bestDistance = int.MaxValue;
            foreach (DivisionState d in available)
            {
                LandCell at = CellOf(d);
                if (at == null || d.MovingTo != null || _seen[at.Index] != _stamp)
                    continue;
                int distance = Hops(at.Index);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = d;
                }
            }
            if (best == null)
                return false;
            available.Remove(best);
            LandCell from = CellOf(best);
            if (from.Index != to)
                StartMove(best, _map.Cells[NextToward(from.Index)], t.CellHours);
            return true;
        }

        private int Hops(int at)
        {
            int hops = 0;
            for (int i = at; NextToward(i) >= 0 && NextToward(i) != i && hops < _n; i = NextToward(i))
                hops++;
            return hops;
        }

        // The next cell toward the last Toward's target from a cell it reached; -1 where not reached.
        private int NextToward(int i) => _seen[i] == _stamp ? _parent[i] : -1;

        // From each of a side's cells reached from `to` through its own cells (in `t`, or anywhere with none, MarchSearch cells at most),
        // the next cell toward `to` (NextToward). Stops widening once a cell `stopAt` accepts has been reached (the rest of that ring
        // finished).
        private void Toward(int to, byte side, Theatre t, Func<int, bool> stopAt = null)
        {
            _stamp++;
            int head = 0, tail = 0, stopDepthEnd = -1;
            _queue[tail++] = to;
            _seen[to] = _stamp;
            _parent[to] = to;
            while (head < tail)
            {
                if (stopDepthEnd >= 0 && head >= stopDepthEnd || tail >= MarchSearch)
                    break;
                int i = _queue[head++];
                if (stopAt != null && stopDepthEnd < 0 && stopAt(i))
                    stopDepthEnd = tail;
                foreach (int x in _f.Next[i])
                    if (_seen[x] != _stamp && _f.Owner[x] == side && (t == null || InTheatre(x, t)))
                    {
                        _seen[x] = _stamp;
                        _parent[x] = i;
                        _queue[tail++] = x;
                    }
            }
        }

        // --- The rear (H1b-2) -------------------------------------------------------------------------------

        // (The defender's AI sends divisions to a new front, a landing, from its reserves or pools.) Every RedeployHours, each side
        // sends its rear divisions (in no theatre, standing, with strength enough) to the theatres where the enemy's divisions outnumber its
        // own (those marching there counted), joined to it by its own land, nearest first, each to its own cell there nearest it.
        // ((Rework I1b: the fronts are filled with divisions like HoI4; dynamic, not a
        // WW1 line) And to those where its line is not held even thinly (ThinLine: a stretch with no holder, a sector wider than ThinLineWidth
        // times its holder's frontage; those marching there counted), outnumbered or not, until both are made up: (I1b) by
        // its pieces of land, each rear division only against the shortfall of its own piece (a pocket none can reach never drains the rear
        // sent to the main line); what the rear can't make up in a piece, its countries' territorial reserves raise on the spot (Territorials).)
        private void Redeploy()
        {
            // ((Front AI FA1: most valuable at risk) Each side's fronts the most important first: its rear goes there first.)
            foreach (string side in _sides)
            {
                List<FrontNeed> needs = RankedNeeds(side);
                foreach (Theatre t in ByValue(side, needs))
                {
                    // ((Rework P8, package H) Nothing sent to a front the enemy's hold keeps closed, no territorial raised there.)
                    if (Held(t))
                        continue;
                    // ((Fix: both AIs send troops, an empty or new front a priority; FirstNeedsOn,
                    // LandBattle.Transfers.cs) Its needs there that come first (empty, or new) and lack their thin line: the rear on their piece
                    // of land goes to them first, each to their line cell nearest it, not to the line's cell nearest it elsewhere.)
                    List<FrontNeed> first = FirstNeedsOn ? needs.Where(n => n.Theatre == t && n.First && n.Have < n.Minimum - 1e-9).ToList() : new List<FrontNeed>();
                    byte me = (byte)_f.SideIndex(side);
                    double enemy = 0, own = 0;
                    foreach (var division in t.Divisions)
                    {
                        if (division.SideId == side) own += Size(division);
                        else enemy += Size(division);
                    }
                    // Keep the march subtotal separate to preserve floating-point order.
                    own += _state.Fronts.Divisions.Where(d => d.SideId == side && d.MarchTo != null &&
                        _map.Cell(d.MarchTo) is LandCell c && InTheatre(c.Index, t)).Sum(Size);
                    // (Its line there: its cells in contact; the rear ones joined to them by its own land, the nearest first.)
                    var ownCells = t.Cells.Where(i => _f.Owner[i] == me && _f.Contact[i]).ToList();
                    if (ownCells.Count == 0)
                        continue;
                    double need = enemy > own + 0.5 ? enemy - own : 0;
                    ThinLineShort shortfall = ThinLine(t, side, ownCells);
                    LineShort[(t.Key.Id, side)] = shortfall.Missing.Values.Sum();
                    if (need <= 0 && shortfall.Missing.Values.All(m => m <= 0) && first.Count == 0)
                        continue;
                    var groups = new HashSet<int>(t.Cells.Where(i => _f.Owner[i] == me).Select(i => _f.Comp[i]));
                    // ((I1b: by design) A rear division moving, marching elsewhere or under MinAttackStrength is not one
                    // "able to come": the territorials may be raised while it recovers.)
                    var rear =_state.Fronts.Divisions.Where(d => d.SideId == side && d.MovingTo == null && d.MarchTo == null && d.Strength >= MinAttackStrength
                                                                  && CellOf(d) is LandCell c && TheatreAt(c.Index) == null && groups.Contains(_f.Comp[c.Index]))
                        .Select(d => (Division: d, Cell: CellOf(d))).ToList();
                    // ((Front AI FA5: fronts first) The guards last, the least valuable post first, and only for a line short of its thin width.)
                    rear = rear.OrderBy(x => x.Division.GuardOf != null ? 1 : 0).ThenBy(x => x.Division.GuardOf != null ? PostWorth(x.Division) : 0)
                        .ThenBy(x => ownCells.Min(i => Nm(i, x.Cell.Index))).ThenBy(x => x.Division.Id, StringComparer.Ordinal).ToList();
                    foreach (var (d, cell) in rear)
                    {
                        int piece = _f.Comp[cell.Index];
                        if (first.Count > 0 && first.FirstOrDefault(n => n.Piece == piece && n.Have < n.Minimum - 1e-9) is FrontNeed urgent)
                        {
                            int aim = urgent.Line.OrderBy(i => Nm(i, cell.Index)).ThenBy(i => i).First();
                            d.GuardOf = null;
                            SendTo(d, _map.Cells[aim], whole: true);
                            urgent.Have += Size(d);
                            urgent.Coming += Size(d);
                            need -= Size(d);
                            if (shortfall.Missing.ContainsKey(piece))
                                shortfall.Missing[piece] -= ThinLineWidth * FrontSectors.FrontageCells(d.Type, d.Brigade);
                            continue;
                        }
                        bool isShort = shortfall.Missing.TryGetValue(piece, out int missing) && missing > 0;
                        if (need <= 0 && !isShort || d.GuardOf != null && !isShort)
                            continue;
                        int to = ownCells.Where(i => _f.Comp[i] == piece)
                            .OrderBy(i => Nm(i, cell.Index)).ThenBy(i => i).DefaultIfEmpty(-1).First();
                        if (to < 0)
                            continue;
                        d.GuardOf = null;
                        SendTo(d, _map.Cells[to]);
                        need -= Size(d);
                        if (shortfall.Missing.ContainsKey(piece))
                            shortfall.Missing[piece] -= ThinLineWidth * FrontSectors.FrontageCells(d.Type, d.Brigade);
                    }
                    if (shortfall.Missing.Values.Any(m => m > 0))
                        Territorials(t, side, shortfall);
                }
            }
        }

        // (Rework I1b; the tests and the log, not saved) Each front and side's shortfall at its last redeployment (ThinLine, all its pieces,
        // before its rear was sent).
        public readonly Dictionary<(string Front, string Side), int> LineShort = new Dictionary<(string, string), int>();

        // (Rework I1b) A side's shortfall on a theatre by piece of its own land (LandFronts.Comp): the line cells each piece lacks to be held
        // thinly; and its line cells' rank for a territorial (Territorials): 0 in no sector, 1 in a sector wider than a thin one, 2 screened
        // under a whole share, 3 held; its cover (its sectors' shares); and (I1b) in a sector too wide, its distance (nm)
        // from the sector's holder: the farthest, the sector's open end, first.
        private sealed class ThinLineShort
        {
            public readonly Dictionary<int, int> Missing = new Dictionary<int, int>();
            // (Each piece's lowest cell counted: the order the pieces are served in, as their numbers change with a load.)
            public readonly Dictionary<int, int> Lowest = new Dictionary<int, int>();
            public readonly Dictionary<int, int> Rank = new Dictionary<int, int>();
            public readonly Dictionary<int, double> Cover = new Dictionary<int, double>();
            public readonly Dictionary<int, double> Far = new Dictionary<int, double>();
        }

        // (Rework I1b: no line cell is ever unheld, but a side may hold its line thinly) The line cells a side's line on a
        // theatre (`line`) lacks to be held thinly, by this hour's sectors (Sectors), piece by piece of its own land: its cells in no sector,
        // and each sector's cells beyond ThinLineWidth times its holder's frontage (FrontSectors.FrontageCells); less ThinLineWidth times the
        // frontage of its divisions marching into the piece from outside the theatre; 0 at least. ((I1b) By piece: a pocket
        // across the enemy's ground is never in a sector (FrontSectors.Assign), its shortfall its own, made up only by what can reach it.)
        // (A thin line and mass.) The side's reserve there (ReserveShare, SectorPlan.Reserve) stays out of the count on
        // purpose: it is the mass behind the thin line, never spent on widening it. ((I1b) So a rear division that has
        // marched in and is taken into the reserve no longer counts, and a territorial may follow it: by design, the reserve is the
        // mass.)
        private ThinLineShort ThinLine(Theatre t, string side, List<int> line)
        {
            var result = new ThinLineShort();
            List<FrontSectors.Sector> sectors = _plans.TryGetValue((t.Key.Id, side), out SectorPlan plan) ? plan.Sectors : new List<FrontSectors.Sector>();
            void Add(int cell, int cells)
            {
                int piece = _f.Comp[cell];
                result.Missing[piece] = (result.Missing.TryGetValue(piece, out int m) ? m : 0) + cells;
                result.Lowest[piece] = result.Lowest.TryGetValue(piece, out int low) ? Math.Min(low, cell) : cell;
            }
            foreach (int c in line)
            {
                double share = 0;
                if (_sectorsAt[c] != null)
                    foreach (FrontSectors.Sector s in _sectorsAt[c])
                        if (s.Holder.SideId == side)
                            share += s.Share;
                result.Cover[c] = share;
                result.Rank[c] = share >= 1 ? 3 : 2;
                Add(c, 0);
            }
            var held = new HashSet<int>();
            foreach (FrontSectors.Sector s in sectors)
            {
                held.UnionWith(s.Cells);
                int over = s.Cells.Length - ThinLineWidth * s.Frontage;
                if (over <= 0)
                    continue;
                Add(s.Centre, over);
                LandCell holder = CellOf(s.Holder);
                foreach (int c in s.Cells)
                    if (result.Rank.ContainsKey(c))
                    {
                        result.Rank[c] = Math.Min(result.Rank[c], 1);
                        if (holder != null)
                            result.Far[c] = Math.Max(result.Far.TryGetValue(c, out double far) ? far : 0, GeoPoint.DistanceNm(holder.Centre, _map.Cells[c].Centre));
                    }
            }
            foreach (int c in line)
                if (!held.Contains(c))
                {
                    Add(c, 1);
                    result.Rank[c] = 0;
                }
            foreach (DivisionState d in _state.Fronts.Divisions)
                // ((Fix, MarchToStretchOn) One marching on to its stretch inside the theatre (MarchWhole) is in no sector yet: counted too.)
                if (d.SideId == side && d.MarchTo != null && _map.Cell(d.MarchTo) is LandCell to && InTheatre(to.Index, t)
                    && (d.MarchWhole || !(CellOf(d) is LandCell at && InTheatre(at.Index, t))) && result.Missing.ContainsKey(_f.Comp[to.Index]))
                    Add(to.Index, -ThinLineWidth * FrontSectors.FrontageCells(d.Type, d.Brigade));
            foreach (int piece in result.Missing.Keys.ToList())
                result.Missing[piece] = Math.Max(0, result.Missing[piece]);
            return result;
        }

        // (Rework I1b: when no rear division can come, a territorial reserve per country raises second-line divisions on the
        // spot) Each piece of a side's land on a theatre still short once its rear is sent (ThinLine; only there):
        // one territorial division a ThinLineWidth x FrontSectors.InfantryCells missing (rounded up), each from a country of the side's own
        // (landNations) holding cells in that piece there with "territorials" left (the most cells first, then by name; a pocket no rear can
        // reach gets one only from a country holding a cell in it), at most one a country a TerritorialHours on each front; (as
        // reinforcements) none in a piece out of supply; of its nation's infantry (else its first type: CampaignDefinition
        // .TerritorialType) at TerritorialStrength, its template's organisation; on the piece's line cell that is short (ThinLineShort.Rank:
        // in no sector, then in a sector too wide, then under a whole share; then the least covered, in a sector too wide the farthest from
        // its holder (its open end), ungarrisoned first, by index), if the
        // country's, else the country's cell in the piece nearest it; named by its districts (TerritorialName). It comes in as a reinforcement
        // does (LandFronts.Arrived: the readout, the logs; the fog as any division's).
        private void Territorials(Theatre t, string side, ThinLineShort shortfall)
        {
            LandWarDefinition war = _state.Definition.landWar;
            if (war?.countries == null || war.countries.Count == 0)
                return;
            byte me = (byte)_f.SideIndex(side);
            var cells = new SortedDictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (int i in t.Cells)
            {
                string country = _map.Cells[i].Country;
                if (_f.Owner[i] != me || country == null || war.Country(country)?.territorials is not int most || most <= 0 || _state.Definition.LandSideOf(country) != side)
                    continue;
                if (!cells.TryGetValue(country, out List<int> list))
                    cells[country] = list = new List<int>();
                list.Add(i);
            }
            if (cells.Count == 0)
                return;
            int thin = ThinLineWidth * FrontSectors.InfantryCells;
            var raisedHere = new HashSet<string>(StringComparer.Ordinal);
            foreach (var piece in shortfall.Missing.Where(x => x.Value > 0).OrderBy(x => shortfall.Lowest[x.Key]).ToList())
            {
                if (_f.GroupSupply(piece.Key) <= 0)
                    continue;
                int wanted = (piece.Value + thin - 1) / thin;
                foreach (var entry in cells.Select(x => (Country: x.Key, Cells: x.Value.Where(i => _f.Comp[i] == piece.Key).ToList())).Where(x => x.Cells.Count > 0)
                             .OrderByDescending(x => x.Cells.Count).ThenBy(x => x.Country, StringComparer.Ordinal))
                {
                    if (wanted <= 0)
                        break;
                    string country = entry.Country, key = country + "/" + t.Key.Id;
                    LandCountryDefinition definition = war.Country(country);
                    _state.Fronts.Territorials.TryGetValue(country, out int raised);
                    if (raised >= definition.territorials || raisedHere.Contains(country)
                        || _state.Fronts.TerritorialsRaised.TryGetValue(key, out DateTime last) && (_hour - last).TotalHours < TerritorialHours)
                        continue;
                    string nation = war.NationOf(country), type = _state.Definition.TerritorialType(nation);
                    if (type == null)
                        continue;
                    int gap = shortfall.Rank.Keys.Where(c => _f.Comp[c] == piece.Key).OrderBy(c => shortfall.Rank[c]).ThenBy(c => shortfall.Cover[c])
                        .ThenByDescending(c => shortfall.Rank[c] == 1 && shortfall.Far.TryGetValue(c, out double far) ? far : 0).ThenBy(c => GarrisonLeft(c) > 0 ? 1 : 0).ThenBy(c => c).DefaultIfEmpty(-1).First();
                    if (gap < 0)
                        continue;
                    int at = _map.Cells[gap].Country == country ? gap
                        : entry.Cells.OrderBy(i => Nm(i, gap)).ThenBy(i => i).First();
                    raised++;
                    raisedHere.Add(country);
                    _state.Fronts.Territorials[country] = raised;
                    _state.Fronts.TerritorialsRaised[key] = _hour;
                    var d = new DivisionState
                    {
                        Id = _state.Fronts.NewDivisionId(), SideId = side, Nation = nation, Type = type, Name = TerritorialName(country, definition, raised),
                        CellId = _map.Cells[at].Id, Strength = TerritorialStrength, Territorial = true,
                    };
                    d.Organisation = FullOrganisation(d);
                    _state.Fronts.Divisions.Add(d);
                    AddAt(at, d);
                    t.Divisions.Add(d);
                    _f.Arrived(d);
                    shortfall.Rank[gap] = 3;
                    shortfall.Cover[gap] += 1;
                    wanted--;
                }
            }
        }

        // (Rework I1b: named by the country's district) A country's `n`th territorial's name: "<district> <ordinal> Territorial
        // Division", its "territorialNames" taken in turn (Hokkaido 1st, Tohoku 1st, Kanto 1st, Hokkaido 2nd ...), else "<country> <n>th
        // Territorial Division"; the ordinal moved on past any name a division has now (unique among all).
        private string TerritorialName(string country, LandCountryDefinition definition, int n)
        {
            List<string> districts = definition.territorialNames ?? new List<string>();
            string prefix = districts.Count > 0 ? districts[(n - 1) % districts.Count] : country;
            int ordinal = districts.Count > 0 ? (n - 1) / districts.Count + 1 : n;
            string Name(int k) => $"{prefix} {Ordinal(k)} Territorial Division";
            while (_state.Fronts.Divisions.Any(d => d.Name == Name(ordinal)))
                ordinal++;
            return Name(ordinal);
        }

        // The marching divisions: each standing one a cell on toward its goal through its own ground (at its goal's front's pace), until it
        // stands in a theatre (Deploy then has it) or can't go on.
        private void March()
        {
            foreach (DivisionState d in _state.Fronts.Divisions.Where(d => d.MarchTo != null && d.MovingTo == null).ToList())
            {
                LandCell at = CellOf(d), to = _map.Cell(d.MarchTo);
                // ((Front AI FA1) Over once in the theatre it was sent to: it may set out from one front and cross another's ground.)
                // ((Package 5, S2) One marching to its port to sail (SailTo): over only at the port's cell (Embarking).)
                // ((Fix, MarchToStretchOn) One sent to an empty or new stretch (MarchWhole): over only at its cell.)
                if (at == null || to == null || _f.SideOf(_f.Owner[to.Index]) != d.SideId || at == to
                    || d.SailTo == null && !d.MarchWhole && TheatreAt(at.Index) is Theatre here && here == TheatreAt(to.Index))
                {
                    EndMarch(d);
                    continue;
                }
                // ((No search of the map every hour.) Its way, searched once and kept while it holds: searched again
                // only if its next cell is no longer next to it or no longer its side's. ((Front AI FA1) Saved with the
                // division: a loaded save walks the same way as the kept one.)
                LandCell ahead = d.MarchPath != null && d.MarchPath.Count > 0 ? _map.Cell(d.MarchPath[0]) : null;
                if (ahead == null || !_f.Next[at.Index].Contains(ahead.Index) || _f.SideOf(_f.Owner[ahead.Index]) != d.SideId)
                {
                    Toward(to.Index, _f.Owner[to.Index], null, stopAt: c => c == at.Index);
                    d.MarchPath = new List<string>();
                    for (int i = NextToward(at.Index); i >= 0 && i != at.Index && d.MarchPath.Count < _n; i = i == to.Index ? -1 : NextToward(i))
                        d.MarchPath.Add(_map.Cells[i].Id);
                }
                if (d.MarchPath.Count == 0)
                {
                    EndMarch(d);
                    continue;
                }
                // ((Front AI FA1: days is far too long to reinforce) MarchHours at most, however far: as many cells this hour as that
                // takes (a save from before: its march starts its hours now), its own ground only (a cell lost ahead: searched again next hour).)
                if (d.MarchHoursLeft <= 0)
                    d.MarchHoursLeft = MarchHours;
                int cells = (int)Math.Ceiling((double)d.MarchPath.Count / d.MarchHoursLeft), step = -1;
                while (cells-- > 0 && d.MarchPath.Count > 0 && _map.Cell(d.MarchPath[0]) is LandCell next && _f.SideOf(_f.Owner[next.Index]) == d.SideId)
                {
                    step = next.Index;
                    d.MarchPath.RemoveAt(0);
                }
                if (step >= 0)
                    Place(d, _map.Cells[step]);
                d.MarchHoursLeft = Math.Max(1, d.MarchHoursLeft - 1);
                // (Over as it enters the theatre it was sent to: from then it's that front's to plan with, and counted there, not as on its way.)
                // ((Package 5) Not one marching to its port to sail (SailTo): its march is over only at the port's cell, above.)
                if (d.MarchPath.Count == 0 || d.SailTo == null && !d.MarchWhole && step >= 0 && TheatreAt(step) is Theatre reached && reached == TheatreAt(to.Index))
                    EndMarch(d);
            }
        }

        // --- The fighting ----------------------------------------------------------------------------------

        private double Noise() => 0.8 + 0.4 * _rng.NextDouble();

        private void Fight()
        {
            var on = new SortedDictionary<int, List<DivisionState>>();
            foreach (DivisionState d in _state.Fronts.Divisions)
                if (d.Attacking != null && _map.Cell(d.Attacking) is LandCell c)
                {
                    if (!on.TryGetValue(c.Index, out List<DivisionState> list))
                        on[c.Index] = list = new List<DivisionState>();
                    list.Add(d);
                }
            foreach (int i in on.Keys)
                _attacked.Add(i);
            foreach (var entry in on)
            {
                LandCell target = _map.Cells[entry.Key];
                string holder = _f.SideOf(_f.Owner[target.Index]);
                List<DivisionState> attackers = Frontage(entry.Value.Where(d => d.Attacking == target.Id && d.SideId != holder && d.MovingTo == null && Adjacent(d, target)
                                                                                && _state.Fronts.Divisions.Contains(d))
                    .OrderByDescending(d => AttackOn(d, target)).ThenBy(d => d.Id, StringComparer.Ordinal));
                if (attackers.Count == 0)
                    continue;
                string side = attackers[0].SideId;
                double cellHours = TheatreAt(target.Index)?.CellHours is double h && h > 0 ? h : CellHoursAt(attackers[0]);
                double unit = OrgUnit / cellHours;
                List<DivisionState> defenders = Frontage(DefendersOf(target));
                double garrison = GarrisonDefence(target.Index);
                if (defenders.Count > 0 || garrison > 0)
                {
                    double attack = attackers.Sum(d => AttackOn(d, target)), defence = defenders.Sum(d => DefenceAt(d, target)) + garrison;
                    double ratio = defence > 0 ? attack / defence : MaxRatio;
                    // (Both sides wear each other down, the odds shifting it by their square root: at even odds the attacker loses the more.)
                    double odds = Math.Sqrt(Math.Max(1 / MaxRatio, Math.Min(ratio, MaxRatio)));
                    foreach (DivisionState d in defenders)
                        Wear(d, unit * odds * ScreenOf(d, target) * Noise(), 1);
                    if (garrison > 0)
                        SetGarrison(target.Index, _garrison[target.Index] - unit * odds * Noise());
                    foreach (DivisionState d in attackers)
                    {
                        Wear(d, unit / odds * Noise(), AttackerLosses);
                        // ((1.0.1 package 5: attacking units do not recover unless they have stopped attacking for a while) Recover.)
                        d.LastAttack = _hour;
                    }
                    foreach (DivisionState d in defenders.Where(d => d.Organisation <= 0 && d.CellId == target.Id && !_retreated.Contains(d)))
                        Retreat(d);
                    foreach (DivisionState d in attackers.Where(d => d.Organisation < BreakOffShare * FullOrganisation(d)))
                        d.Attacking = null;
                }
                // (Nobody left in it nor screening it, no garrison: taken, the freshest attacker following up into it at its pace.)
                if (!HasDivisionsOf(target.Index, holder) && !Screened(target.Index) && GarrisonLeft(target.Index) <= 0)
                {
                    TakenInFights++;
                    List<DivisionState> left = attackers.Where(d => _state.Fronts.Divisions.Contains(d) && d.SideId == side && Adjacent(d, target))
                        .OrderByDescending(d => d.Organisation).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
                    // ((Rework I0) A breakthrough: the freshest armoured or mechanised attacker with organisation left exploits it.)
                    DivisionState exploiter = left.FirstOrDefault(d => Mobile(d) && d.Organisation >= ExploitOrgShare * FullOrganisation(d));
                    if (exploiter == null || !Exploit(exploiter, target, cellHours))
                        Capture(target, side, left.FirstOrDefault(), cellHours, followUp: true);
                }
            }
        }

        private void Wear(DivisionState d, double organisation, double strengthFactor)
        {
            double lost = Math.Min(d.Organisation, organisation);
            d.Organisation = Math.Max(0, d.Organisation - organisation);
            d.Strength -= Math.Max(lost, organisation * 0.5) * StrengthPerOrg * strengthFactor;
            _engaged.Add(d);
        }

        // (Rework I0) An armoured or mechanised division (or brigade): the exploiters and the mass.
        internal static bool Mobile(DivisionState d) => d.Type == "armour" || d.Type == "mechanised";

        // (Rework I0: armour and mechanised exploit 2-3 cells) A cell `target` broken in a fight exploited by `d`, next to
        // it, supplied (no outrunning into isolation): its bound, the cells beyond it along the axis of attack (from d's
        // cell to it), each the enemy's neighbour of the last within ExploitCone of the axis (the nearest to it, then by index) it may drive
        // into (CanExploit), up to ExploitCells with the target. The target taken and `d` following into it at its pace, its bound's end kept
        // (DivisionState.ExploitTo): it drives on a cell at a time as it arrives (ExploitOn), each walk-in a move of its own pace (no
        // jump). False (nothing done) if no cell lies beyond it: the follow-up as H2's.
        private bool Exploit(DivisionState d, LandCell target, double cellHours)
        {
            if (CellOf(d) is not LandCell from || SupplyOf(d) <= 0)
                return false;
            int end = BoundOf(d, from, target);
            if (end < 0)
                return false;
            Breakthroughs++;
            Capture(target, d.SideId, d, cellHours, followUp: true);
            d.ExploitTo = _map.Cells[end].Id;
            return true;
        }

        // (Exploit) The end of a bound from `from` through `target` (see Exploit), -1 with no cell beyond the target.
        private int BoundOf(DivisionState d, LandCell from, LandCell target)
        {
            (double ax, double ay) = Axis(from, target);
            var path = new List<int> { target.Index };
            int at = target.Index;
            while (path.Count < ExploitCells)
            {
                int next = -1;
                double best = ExploitCone;
                foreach (int x in _f.Next[at])
                {
                    if (path.Contains(x) || !CanExploit(x, d.SideId, target.Index))
                        continue;
                    (double dx, double dy) = Axis(_map.Cells[at], _map.Cells[x]);
                    double cos = dx * ax + dy * ay;
                    if (cos > best + 1e-9 || next >= 0 && Math.Abs(cos - best) <= 1e-9 && x < next)
                    {
                        best = cos;
                        next = x;
                    }
                }
                if (next < 0)
                    break;
                path.Add(next);
                at = next;
            }
            return path.Count < 2 ? -1 : at;
        }

        // (Rework I0: stop before mountain cells, stay within its theatre and front) A cell an exploiter of `side` may drive
        // into from the breakthrough at `broken`: the enemy's, with no division of his, no screen nor garrison (Defended), not mountains, in the
        // broken cell's front and theatre.
        private bool CanExploit(int x, string side, int broken) =>
            _f.Owner[x] != LandFronts.None && _f.SideOf(_f.Owner[x]) != side && !Defended(x, side) && !HasEnemy(x, side)
            && _map.Cells[x].Terrain != FrontTerrain.Mountains && _f.KeyOf[x] == _f.KeyOf[broken] && TheatreAt(x) == TheatreAt(broken);

        // (Rework I0) An exploiter arrived in a cell of its bound: on into the neighbour nearest its bound's end that it may drive into
        // (CanExploit, the end's front), nearer than where it stands, at its pace; its bound over at the end, short of supply or of
        // ExploitOrgShare of its organisation, or with no such cell.
        private void ExploitOn(DivisionState d)
        {
            LandCell at = CellOf(d), end = _map.Cell(d.ExploitTo);
            if (at == null || end == null || at == end || d.MovingTo != null || SupplyOf(d) <= 0 || d.Organisation < ExploitOrgShare * FullOrganisation(d))
            {
                d.ExploitTo = null;
                return;
            }
            int next = -1;
            double best = GeoPoint.DistanceNm(at.Centre, end.Centre) - 1e-9;
            foreach (int x in _f.Next[at.Index])
            {
                if (!CanExploit(x, d.SideId, end.Index))
                    continue;
                double nm = GeoPoint.DistanceNm(_map.Cells[x].Centre, end.Centre);
                if (nm < best - 1e-9 || next >= 0 && Math.Abs(nm - best) <= 1e-9 && x < next)
                {
                    best = nm;
                    next = x;
                }
            }
            if (next < 0)
            {
                d.ExploitTo = null;
                return;
            }
            StartMove(d, _map.Cells[next], CellHoursAt(d));
        }

        // The unit vector from one cell's centre to another's (east and north, degrees of longitude shrunk by the latitude; across the
        // date line the short way).
        private static (double X, double Y) Axis(LandCell from, LandCell to)
        {
            double dLon = to.Centre.Lon - from.Centre.Lon;
            dLon = dLon > 180 ? dLon - 360 : dLon < -180 ? dLon + 360 : dLon;
            double x = dLon * Math.Cos(from.Centre.Lat * Math.PI / 180), y = to.Centre.Lat - from.Centre.Lat;
            double length = Math.Sqrt(x * x + y * y);
            return length > 0 ? (x / length, y / length) : (0, 0);
        }

        // A broken division falls back (Rework I0: a fighting withdrawal, WithdrawTo: up to WithdrawCells behind the line); with no cell of its
        // side's about it, cut off: destroyed.
        private void Retreat(DivisionState d)
        {
            LandCell from = CellOf(d);
            byte me = (byte)_f.SideIndex(d.SideId);
            int hops = 0, to = from == null ? -1 : WithdrawTo(from.Index, me, out hops);
            if (to < 0)
            {
                Destroy(d, "cut off, it surrendered");
                return;
            }
            Withdrawals++;
            WithdrawnCells += hops;
            Place(d, _map.Cells[to]);
            _retreated.Add(d);
            d.MovingTo = null;
            d.Attacking = null;
            d.ExploitTo = null;
            d.Organisation = 0;
            d.Strength -= RetreatStrengthLoss;
            if (d.Strength < DestroyedBelow)
                Destroy(d, "destroyed in the retreat");
        }

        // (Rework I0: a beaten defender falls back several cells toward its own supply or main line to form a new line) Where
        // a broken division in `from` withdraws to: of its side's cells within WithdrawCells of it through its side's own (breadth first), not
        // attacked now first, then supplied, then behind the line (no enemy cell about it), then the farthest, the fewest enemy neighbours,
        // by index; `hops` its distance. -1 with no cell of its side's about it (BestOwnNeighbour: cut off). (Within
        // its front (its cells searched through only), and into a cell short of FrontageDivisions of its side (Frontage's limit, as the
        // fights and the massing keep); with none such, a cell back to BestOwnNeighbour, as H2's.)
        private int WithdrawTo(int from, byte me, out int hops)
        {
            hops = 0;
            int near = BestOwnNeighbour(from, me);
            if (near < 0)
                return -1;
            string side = _f.SideOf(me);
            double Standing(int x)
            {
                double size = 0;
                foreach (DivisionState o in At(x))
                    if (o.SideId == side)
                        size += Size(o);
                return size;
            }
            _stamp++;
            int head = 0, tail = 0;
            _queue[tail++] = from;
            _seen[from] = _stamp;
            _depth[from] = 0;
            while (head < tail)
            {
                int i = _queue[head++];
                if (_depth[i] >= WithdrawCells)
                    continue;
                foreach (int x in _f.Next[i])
                    if (_seen[x] != _stamp && _f.Owner[x] == me && _f.KeyOf[x] == _f.KeyOf[from])
                    {
                        _seen[x] = _stamp;
                        _depth[x] = _depth[i] + 1;
                        _queue[tail++] = x;
                    }
            }
            int EnemyNext(int x) => _f.Next[x].Count(y => _f.Owner[y] != me);
            int best = -1;
            (int, int, int, int, int) bestKey = default;
            for (int k = 1; k < tail; k++)
            {
                int x = _queue[k];
                if (Standing(x) + 1 > FrontageDivisions + 1e-9)
                    continue;
                int enemy = EnemyNext(x);
                var key = (_attacked.Contains(x) ? 1 : 0, _f.SupplyAt(x, me) > 0 ? 0 : 1, enemy > 0 ? 1 : 0, -_depth[x], enemy);
                if (best < 0 || key.CompareTo(bestKey) < 0 || key.CompareTo(bestKey) == 0 && x < best)
                {
                    best = x;
                    bestKey = key;
                }
            }
            if (best < 0)
            {
                hops = 1;
                return near;
            }
            hops = _depth[best];
            return best;
        }

        private int BestOwnNeighbour(int from, byte me) =>
            _f.Next[from].Where(x => _f.Owner[x] == me)
                .OrderByDescending(x => _attacked.Contains(x) ? 0 : 1)
                .ThenByDescending(x => _f.SupplyAt(x, me))
                .ThenBy(x => _f.Next[x].Count(y => _f.Owner[y] != me))
                .ThenBy(x => x).DefaultIfEmpty(-1).First();

        // A cell taken by `side`, `mover` in it (walked in) or on its way into it (`followUp`, after a fight); its holder's moves into it
        // called off; then the empty cells about it that the taker now mostly surrounds (no holes).
        private void Capture(LandCell cell, string side, DivisionState mover, double cellHours, bool followUp = false)
        {
            TakeOver(cell, side);
            if (mover != null && followUp)
                StartMove(mover, cell, cellHours);
            else if (mover != null)
            {
                Place(mover, cell);
                mover.MovingTo = null;
                mover.Attacking = null;
            }
            Smooth(_f.Next[cell.Index]);
        }

        // (Undefended rear cells next to the line fall too, so the line doesn't leave holes.) From `cells` outward: a cell with no
        // division of its holder in it, no garrison and unscreened, more than half of whose neighbours another side holds, falls to that side,
        // and its neighbours are looked at in turn. Run around every cell taken; and at the end of each hour on the cells divisions left,
        // `holes` only: a cell emptied with none of its holder's cells about it at all falls.
        private void Smooth(IEnumerable<int> cells, bool holes = false)
        {
            var queue = new Queue<int>(cells);
            while (queue.Count > 0)
            {
                int x = queue.Dequeue();
                byte holder = _f.Owner[x];
                string holderId = _f.SideOf(holder);
                int[] next = _f.Next[x];
                if (HasDivisionsOf(x, holderId) || next.Length < 2 || holes && next.Any(y => _f.Owner[y] == holder) || GarrisonLeft(x) > 0 || Screened(x))
                    continue;
                int taker = -1;
                for (int s = 0; s < _sides.Length && taker < 0; s++)
                    if (s != holder && next.Count(y => _f.Owner[y] == s) * 2 > next.Length)
                        taker = s;
                if (taker < 0)
                    continue;
                TakenAround++;
                TakeOver(_map.Cells[x], _sides[taker]);
                foreach (int y in next)
                    queue.Enqueue(y);
            }
        }

        private void TakeOver(LandCell cell, string side)
        {
            foreach (DivisionState d in _state.Fronts.Divisions)
            {
                if (d.MovingTo == cell.Id && d.SideId != side)
                    d.MovingTo = null;
                if (d.Attacking == cell.Id)
                    d.Attacking = null;
            }
            _f.Taken(cell, side);
        }

        // --- Recovery, garrisons and reinforcements --------------------------------------------------------

        // Out of combat organisation comes back, and strength by replacements (half in combat), by supply; out of supply in a theatre both
        // drain (the rear neither drains nor needs a front's pace: back at full in RearRecoverHours if supplied at all).
        // ((Rework I0: a pocket cut by the war) A division in a pocket (LandFronts.CutOff) that stood in a supplied group
        // before (DivisionState.WasSupplied: so never an island army without a port of its own, nor a landing's beachhead until it is linked
        // to a source or a port and cut off again) loses its organisation over CutOffHours, anywhere, and surrenders at none.)
        private void Recover()
        {
            foreach (DivisionState d in _state.Fronts.Divisions.ToList())
            {
                LandCell cell = _map.Cell(d.CellId);
                if (cell == null)
                    continue;
                Theatre t = TheatreAt(cell.Index);
                double supply = SupplyOf(d), full = FullOrganisation(d);
                bool cut = _f.CutOff(cell.Index, _f.SideIndex(d.SideId));
                if (!cut)
                    d.WasSupplied = true;
                else if (supply <= 0 && d.WasSupplied)
                {
                    d.Organisation = Math.Max(0, d.Organisation - full / CutOffHours);
                    if (d.Organisation <= 0)
                    {
                        Surrendered++;
                        Destroy(d, "surrendered, cut off");
                        continue;
                    }
                }
                double tempo = (t?.Key ?? _f.Keys[_f.KeyOf[cell.Index]]).Tempo;
                double replace = tempo * 24 * ReplaceShare * LandSites.ReplacementsFactor(_state, (t?.Key ?? _f.Keys[_f.KeyOf[cell.Index]]).Id, d.SideId); // ((Rework G7) A training facility struck.)
                // ((1.0.1 package 5: attacking units do not recover unless they have stopped attacking for a while) Within
                // AttackRestHours of its last attack no organisation comes back, on a front or off it; strength still by replacements.)
                bool justAttacked = (_hour - d.LastAttack).TotalHours < AttackRestHours;
                if (t == null || t.CellHours <= 0)
                {
                    if (supply > 0)
                    {
                        if (!justAttacked)
                            d.Organisation = Math.Min(full, d.Organisation + full * supply / RearRecoverHours);
                        d.Strength = Math.Min(100, d.Strength + 100 * supply / replace);
                    }
                    continue;
                }
                bool engaged = _engaged.Contains(d);
                if (supply <= 0)
                {
                    // ((Front AI FA6: 72 h) A pocket's organisation falls by CutOffHours alone, above: on a front as off one.)
                    if (!(cut && d.WasSupplied))
                        d.Organisation = Math.Max(0, d.Organisation - full / (tempo * 24 * OrgDrainShare));
                    d.Strength -= 100 / (tempo * 24 * StrengthDrainShare);
                }
                else
                {
                    if (!engaged && !justAttacked)
                        d.Organisation = Math.Min(full, d.Organisation + full * supply / (t.CellHours * RecoverShare));
                    d.Strength = Math.Min(100, d.Strength + 100 * supply / replace * (engaged ? 0.5 : 1));
                }
                if (d.Strength < DestroyedBelow)
                    Destroy(d, supply <= 0 ? "out of supply, it melted away" : "worn out");
            }
            // (The garrisons worn: back over GarrisonRecoverHours in their home side's hands and out of contact.)
            foreach (int i in _worn.ToList())
                if (_f.Owner[i] == _f.StartOwner[i] && !_f.Contact[i] && !_attacked.Contains(i))
                    SetGarrison(i, _garrison[i] + GarrisonOrg / GarrisonRecoverHours);
        }

        // ((Fix: no pool; divisions made at a standard rate and
        // sent) The divisions whose convoys came in, ashore (LandBattle.Travel.cs); then every side's standard production and the waves
        // (LandBattle.Production.cs). The regions' and countries' pools are no schedules any more; an older save's records of them are ignored.
        private void Reinforce()
        {
            Disembark();
            Produce();
        }

        // A division of `entry` (a wave's; `credit` null) brought in at cell `at` of theatre `t` (null: none there).
        private DivisionState Bring(FrontReinforcementDefinition entry, FrontReinforcementState record, TroopCredit credit, int at, Theatre t)
        {
            DivisionState d = Make(entry, record, credit);
            d.CellId = _map.Cells[at].Id;
            Ashore(d, at, t);
            return d;
        }

        // ((1.0.1 package 5) A division of `entry` made, not yet anywhere (Bring places it; a spawn at a port embarks it: LandBattle.Travel.cs).)
        private DivisionState Make(FrontReinforcementDefinition entry, FrontReinforcementState record, TroopCredit credit)
        {
            string type = credit?.Type ?? entry.types[record.Arrived % entry.types.Count];
            record.Arrived++;
            var d = new DivisionState
            {
                Id = _state.Fronts.NewDivisionId(), SideId = entry.side, Nation = entry.nation, Type = type, Brigade = entry.brigade,
                Name = credit?.Unit ?? UnitName(entry, record.Arrived, type),
                Strength = credit == null ? 100 : Math.Max(0, Math.Min(100, 100 * credit.Share)),
            };
            d.Organisation = FullOrganisation(d);
            return d;
        }

        // A division put on the map at cell `at` (its CellId that cell's), of theatre `t` (null: none).
        private void Ashore(DivisionState d, int at, Theatre t)
        {
            _state.Fronts.Divisions.Add(d);
            AddAt(at, d);
            t?.Divisions.Add(d);
            _f.Arrived(d);
        }

        // ((Rework P8, package R2) A reinforcement's name: "<entry> 3rd Armour Division" (a brigade's "... Brigade"), its `nth` of the entry.)
        internal static string UnitName(FrontReinforcementDefinition entry, int nth, string type) =>
            $"{entry.name} {Ordinal(nth)} {char.ToUpperInvariant(type[0])}{type.Substring(1)} {(entry.brigade ? "Brigade" : "Division")}";

        // Where a side's new divisions on a theatre may come in, and its supply there: its cells of the main supplied group in it (the one
        // holding the most of its cells there: never a cut-off pocket), or (H3) its landing's beachhead's group while it holds it; null if
        // none is supplied.
        internal List<int> ArrivalEntries(Theatre t, string side, out double supply)
        {
            supply = 0;
            int me = _f.SideIndex(side);
            var counts = new Dictionary<int, (int Cells, int Lowest)>();
            foreach (int i in t.Cells)
                if (_f.Owner[i] == me && _f.SupplyAt(i, me) > 0)
                    counts[_f.Comp[i]] = counts.TryGetValue(_f.Comp[i], out var has) ? (has.Cells + 1, Math.Min(has.Lowest, i)) : (1, i);
            if (counts.Count == 0)
                return null;
            // (On a tie the one with the lowest cell: the pieces are numbered anew after a load.)
            int main = counts.OrderByDescending(x => x.Value.Cells).ThenBy(x => x.Value.Lowest).First().Key;
            if (_state.Fronts.Front(t.Key.Id)?.Entries.TryGetValue(side, out string entryId) == true && _map.Cell(entryId) is LandCell entry
                && _f.Owner[entry.Index] == me && InTheatre(entry.Index, t) && counts.ContainsKey(_f.Comp[entry.Index]))
                main = _f.Comp[entry.Index];
            // ((Rework I3) The rail's cap on its cells there, as the front's supply: RailAware.)
            supply = RailAware(t.Cells, me, main);
            return t.Cells.Where(i => _f.Owner[i] == me && _f.Comp[i] == main).ToList();
        }

        // Of those, the one nearest the line at least two cells from the enemy (else the farthest from him), by land in the theatre.
        private int ArrivalCell(Theatre t, string side, List<int> entries)
        {
            byte me = (byte)_f.SideIndex(side);
            _stamp++;
            int head = 0, tail = 0;
            foreach (int i in t.Cells)
                if (_f.Owner[i] != me)
                {
                    _seen[i] = _stamp;
                    _depth[i] = 0;
                    _queue[tail++] = i;
                }
            while (head < tail)
            {
                int i = _queue[head++];
                foreach (int x in _f.Next[i])
                    if (_seen[x] != _stamp && InTheatre(x, t))
                    {
                        _seen[x] = _stamp;
                        _depth[x] = _depth[i] + 1;
                        _queue[tail++] = x;
                    }
            }
            int Distance(int c) => _seen[c] == _stamp ? _depth[c] : int.MaxValue;
            return entries.Where(c => Distance(c) >= 2).OrderBy(Distance).ThenBy(c => c).DefaultIfEmpty(-1).First() is int near && near >= 0
                ? near : entries.OrderByDescending(Distance).ThenBy(c => c).First();
        }

        private static string Ordinal(int n)
        {
            string suffix = n % 100 >= 11 && n % 100 <= 13 ? "th" : n % 10 == 1 ? "st" : n % 10 == 2 ? "nd" : n % 10 == 3 ? "rd" : "th";
            return n + suffix;
        }

        // --- Readouts (H3, H4, the tests) --------------------------------------------------------------------
        // Read between steps after Prepare (FrontOutcomes, LandFronts.HandOver).

        // Attacked in the last hour's fighting (until the next step).
        public bool Attacked(LandCell cell) => cell != null && _attacked.Contains(cell.Index);

        // ((Rework I1c) Fell back in the last hour's fighting (a fighting withdrawal, Retreat): the corps card's "withdrawing".)
        public bool Withdrew(DivisionState d) => d != null && _retreated.Contains(d);

        // An enemy division (of a side other than its holder's) stands next to it.
        public bool EnemyNext(LandCell cell)
        {
            string holder = _f.SideOf(_f.Owner[cell.Index]);
            foreach (int x in _f.Next[cell.Index])
                if (_at[x] != null)
                    foreach (DivisionState d in _at[x])
                        if (d.SideId != holder)
                            return true;
            return false;
        }

        // (When the enemy is adjacent to a base's cell and has the odds.) The odds the enemy divisions next to a cell would have on it
        // now (attack / defence, its garrison counted, frontage taken on both sides); 0 with none next to it, infinite if nothing defends it.
        public double ThreatOdds(LandCell cell)
        {
            string holder = _f.SideOf(_f.Owner[cell.Index]);
            var near = new List<DivisionState>();
            foreach (int x in _f.Next[cell.Index])
                if (_at[x] != null)
                    foreach (DivisionState d in _at[x])
                        if (d.SideId != holder && d.SideId == _f.SideOf(_f.Owner[x]) && d.Organisation > 0)
                            near.Add(d);
            if (near.Count == 0)
                return 0;
            double attack = Frontage(near.OrderByDescending(d => AttackOn(d, cell)).ThenBy(d => d.Id, StringComparer.Ordinal)).Sum(d => AttackOn(d, cell));
            double defence = Frontage(DefendersOf(cell)).Sum(d => DefenceAt(d, cell)) + GarrisonDefence(cell.Index);
            return defence <= 0 ? double.PositiveInfinity : attack / defence;
        }

        // (Rework H3: not jumping across enemy lines) Where a division of `side` put out of `from` (handed over) goes:
        // the best of its side's cells next to it (as a retreat), else its side's nearest cell by land, a supplied one first; null if none is
        // reached by land (destroyed). Needs Prepare first.
        public LandCell Refuge(string side, LandCell from)
        {
            byte me = (byte)_f.SideIndex(side);
            int next = BestOwnNeighbour(from.Index, me);
            if (next >= 0)
                return _map.Cells[next];
            _f.Relabel();
            // (By land: breadth first through any cells, the first of its own in a supplied group, else the first of its own.)
            _stamp++;
            int head = 0, tail = 0, unsupplied = -1;
            _queue[tail++] = from.Index;
            _seen[from.Index] = _stamp;
            while (head < tail)
            {
                int i = _queue[head++];
                if (i != from.Index && _f.Owner[i] == me)
                {
                    if (_f.GroupSupply(_f.Comp[i]) > 0)
                        return _map.Cells[i];
                    if (unsupplied < 0)
                        unsupplied = i;
                }
                foreach (int x in _f.Next[i])
                    if (_seen[x] != _stamp)
                    {
                        _seen[x] = _stamp;
                        _queue[tail++] = x;
                    }
            }
            // ((H1b-2) None by land, on the whole map: a beachhead thrown into the sea, never carried across it.)
            return unsupplied >= 0 ? _map.Cells[unsupplied] : null;
        }
    }
}
