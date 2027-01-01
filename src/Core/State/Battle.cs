using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // Opposing units came within contact range: a battle can be fought around Point.
    internal sealed class Engagement
    {
        public int Id;
        public GeoPoint Point;
        public DateTime At;
        public string PlayerSideId, EnemySideId;
        // The units whose meeting started it.
        public readonly List<Mover> Contacts = new List<Mover>();
        // Where the player believes each enemy group is (by mover id), worked out once per contact.
        public readonly Dictionary<int, EnemyEstimate> Estimates = new Dictionary<int, EnemyEstimate>();
        // The distances this contact is fought at, by how close to land it is (Battles.RangesAt).
        public ContactRanges Ranges = ContactRanges.OpenSea;
        // The player tried to avoid it and couldn't: it must be fought (or auto-resolved).
        public bool AvoidFailed;
        // How the contact is told to the player once it waits for them (Battles.TellContact).
        public string Announcement;
        // A landing: this battle is the assault on a base (Sim/Invasions); null for a meeting at sea.
        public Landing Landing;
        // The enemy made it by attacking (Battles.EnemyAttacking: one of its groups closing with, striking or landing on ours):
        // then it brings no convoys of its own into it but one in the contact itself (0.18).
        public bool EnemyAttacks;
        // (0.24, carrier flights on the map) The movers (ids) of ours brought into the contact by a carrier and her flights fighting
        // together (Battles.Link), wherever they are; also in Contacts. Empty without a carrier's flights.
        public readonly List<int> Linked = new List<int>();
        // ((Rework G8, G8b) A SEAL insertion: this battle is a boat's run in to the ring off an enemy coast (Sim/SealInsertions);
        // null in any other battle and in an older save's.)
        public Insertion Insertion;

        // ((1.0.4 contact rings, S3-S4) A contact opened at a ring
        // (Battles.Detect): who opened it, whose ring it was, that ring's setting (null: a flight's, which has none) and its distance as it
        // opened, the must-fight distance (RingNm: every group, flight and field of both sides inside fights, Battles.MustFight);
        // the two groups in the contact (HisId, TheirId, where they were: HisAt, TheirAt), the ends of the one can-join area of both sides (a
        // racetrack: within ShipJoinNm of the stretch between them for task forces, AirJoinNm for flights and fields, Battles.CanJoinAt); his
        // task forces and flights out there that he ticked to bring (Ticked, by mover id: Battles.Tick). A landing is ringed too, round its
        // landing group and the base it lands on (Battles.RingLanding). RingNm 0: a contact opened otherwise (a SEAL insertion, the surprise
        // submarine, a stand-off raid) or saved before 1.0.4, whose reach is as before.
        // (The must-fight area is a racetrack too, round the same two ends as the can-join areas (Battles.MustFight);
        // RingCentre stays where the opening ring's group was. ApartNm: how far apart the two groups truly were as it opened.)
        // ((A: one geometry) TheirShownAt: the enemy end as the contact screen shows it, fixed as the contact opens (the
        // estimate's centre under the fog, its true place without; a base end is the base). Every area (must fight, can join, the far rules, the
        // fields) and the drawn outline go by HisAt and TheirEnd, so what is drawn and the lists agree. Null in an older save's: TheirAt.)
        public bool TheyOpened;
        public double ApartNm;
        public int RingMoverId;
        public ContactRing? RingSetting;
        public double RingNm;
        public GeoPoint RingCentre;
        public int HisId, TheirId;
        public GeoPoint HisAt, TheirAt;
        public GeoPoint? TheirShownAt;
        public double ShipJoinNm, AirJoinNm;
        public readonly HashSet<int> Ticked = new HashSet<int>();
        // ((1.0.5, A3) Offered to him (the contact screen): the converge arms of his commanders it could take are ticked
        // for him (Battles.OfferConvergeArms) and join by his ticks alone; not offered (left to his commanders), they join by their order
        // (Battles.FarJoins). False in an older save.)
        public bool ArmsOffered;
        // ((1.0.5, A3) The converge arms he unticked, by mover id, their tasks as they were: ticked again on the same screen,
        // back in the converge (Battles.Tick). Not saved: after a load a tick brings the group in as any ticked group.)
        [NonSerialized] internal Dictionary<int, AI.InterceptTask> KeptOutArms;
        // (What was in Linked before his first tick (linked for its own reasons: kept through every tick
        // and untick); null until he ticks (and in an older save's). Battles.Tick keeps Linked following the ticks.)
        public HashSet<int> LinkedBeforeTicks;

        public bool Ringed => RingNm > 0;

        // The enemy end the areas go by: TheirShownAt, else (an older save's) TheirAt.
        public GeoPoint TheirEnd => TheirShownAt ?? TheirAt;
    }

    // ((1.0.4 contact rings, S1) A task force's contact ring setting (TaskForce.Ring; Sim/ContactRings): how far off it opens a fight.
    internal enum ContactRing
    {
        Far,
        Medium,
        Close,
    }

    // ((Rework G8) A SEAL insertion's battle: where the boat must hold while the team goes, where it gets out, and what is written into the
    // mission for it, none of it a campaign unit (Sim/SealInsertions.Fill).)
    internal sealed class Insertion
    {
        // The order it carries out (0: the F7 test's) and the group that sails it; the base it is off.
        public int OrderId, TaskForceId;
        public string BaseId;
        // The ring (also the battle's centre), the land nearest it (the raft's goal) and the way out, to seaward.
        public GeoPoint Ring, Beach, WayOut;
        // What the player calls the team ("SEAL team", "Spetsnaz team"), and its raft's variant and crew in the game.
        public string Team, RaftVariant, RaftLoadout;
        // The boats that can do it, by tag: any one in the ring is enough, any one detected blows it.
        public readonly List<string> Boats = new List<string>();
        // The local patrol, sailing a line across the way in, and the helicopter that comes once the boat is detected (null: none for that navy).
        public readonly List<InsertionCraft> Patrols = new List<InsertionCraft>();
        public InsertionCraft Helicopter;
        // ((Rework G8, the campaign side) What the battle came to, written by the game's watch as it happens (Game/Battle/BattleSession.Seal) and read as the battle is applied
        // (Admiralty.SealResult): the team went (the 5 minutes held, or the watch failed and sent them); the enemy found a boat before the team went.
        public bool TeamAway, Blown;
        // ((1.0.1, a player: the raft capsized, the team lost, the order still carried out) The team's raft lost before it reached the beach:
        // the insertion failed, whatever else.)
        public bool TeamLost;
        // ((1.0.1 seal) The raft watched on its way in and not at the beach yet (BattleSession.Seal): the battle left so, the team never
        // landed, failed as a raft lost. False once it is there, and when it could not be watched (the watch failed, the game gave no raft).)
        public bool RaftUnderway;

        // ((1.0.1 seal) The battle from its start again (its scene loaded, a Restart from the debrief: BattleSession.ResetSeal):
        // what the abandoned attempt came to is not this one's.)
        public void Restart() => TeamAway = Blown = TeamLost = RaftUnderway = false;
    }

    // A craft written for an insertion: a patrol sails Start to End and back, a helicopter starts at Start and flies to End.
    internal sealed class InsertionCraft
    {
        public string UnitIni, Loadout;
        public GeoPoint Start, End;
    }

    // An assault from the sea: a task force with landing forces aboard, against a base. The battle comes first (the
    // base's defences, and whatever is at sea within reach); then the landing forces still afloat fight the garrison.
    internal sealed class Landing
    {
        public string BaseId;
        public int TaskForceId;
        public string AttackerSideId;
        // (0.22, bases fight: the contact with the base 50 nm away with the landing force) The contact of a
        // landing group making for the base, within Invasions.ApproachNm of it (Invasions.Assault), not a landing of troops:
        // it takes nothing; after it, what is left sails on and must hold off the base as ever to take it. The defender's
        // groups that were in port there and sortied for it (Sortied, by id) go back in after it.
        public bool Approach;
        public readonly List<int> Sortied = new List<int>();
        // (0.22: the player destroys all land units to start the base capture, a new battle at
        // 20 nm) An approach's contact at the beach: the landing within Invasions.InvadeNm while the base's land units stand.
        public bool Beach;
        // ((Rework I4: reaching the port is a battle like any contact) The player's battle ashore at the port (also a
        // Beach, for the battle's exit and break-off rules): its battalions ashore against its garrison, the port taken once every
        // defender is destroyed (Sim/Invasions.Ashore.cs). False in an older save's contact. GroundText: what the auto-resolve's ground
        // exchange came to, for the report (Invasions.FightAshore; null: none fought).
        public bool Ashore;
        public string GroundText;
        // ((Rework I5: a beach landing is a battle, like a port assault) The player's battle for a beach (also Ashore and
        // Beach; BaseId null): the land cell (its id) and where its defenders stand (BeachPoint, the beach's land), against its coastal
        // garrison by terrain and the land war's division there (Sim/Invasions.Beach.cs). Null in any other contact and in an older save's.
        public string BeachCellId;
        public GeoPoint BeachPoint;
    }

    // What a battle came to (Sim/Scoring), shown to the player once back on the campaign map.
    internal sealed class BattleReport
    {
        [NonSerialized] internal BattleReport SharedIndex;
        public int EngagementId;
        public string Where;
        public DateTime At;
        public double Hours;
        public bool AutoResolved;
        // Fought, then left while the enemy was still engaged: what that came to (BattleExit.SettledText; before 0.23, why the
        // rest was auto-resolved: BattleExit.ReportLine).
        public string Settled;
        public string PlayerSideId;
        public readonly Dictionary<string, SideResult> Sides = new Dictionary<string, SideResult>();
        public bool Seen;
        // ((Rework M1a) In Career, a battle or strike outside the player's command, fought by other commanders: kept in the history,
        // never brought up, counted in one line of the "While you were away" report (Sim/AwayReport). False in an older save.)
        public bool OtherCommanders;

        public SideResult Player => Sides.TryGetValue(PlayerSideId, out SideResult side) ? side : null;
        public SideResult Enemy => Sides.Values.FirstOrDefault(s => s.SideId != PlayerSideId);
        // A landing's result ("Chinhae taken", "The landing at Chinhae was thrown back"), or null.
        public string Landing;
        // (0.22) An air strike on a base: what it did (Sim/BaseStrikes: "Kadena's runway out for 30 h, 4 aircraft destroyed on the
        // ground"); and weapons still in flight as the battle was left, resolved against their targets (BattleExit: "3 enemy
        // missiles in flight: 1 hit"); null when none.
        public string Strike, InFlight;
        // (0.22: a strike's report has its own header, "AIR STRIKE ON KADENA") The base struck and the side
        // that struck it; null in a battle's report (and in an older save's strike report: Where then names the base).
        public string StrikeOn, Striker;
        // ((Rework G7) A strike on a land site: so the report says (Strike its notice: what it did, Sim/LandSites); its foot line ("Viper 1 · 2 × A-6E
        // · 860 warhead weight on target · all home"); what it took off the enemy's war will (-3 a ministry, else 0).)
        public bool SiteStrike;
        public string StrikeFoot;
        public double StrikeWarWill;
        // (Rework N5b) A strike by a group's land-attack missiles, not aircraft: "MISSILE STRIKE ON KADENA". False in an older save's.
        public bool MissileStrike;
        // Airliners shot down in it ("Nippon 707, an airliner, shot down by us: -50 renown"), and (0.22 R4) a spy ship sunk ("A Soviet
        // Union / China spy ship (Okean) sunk: +6 points, +6 renown"): the non-combatants, a line each.
        public readonly List<string> Airliners = new List<string>();
        // (0.25, Battle AI package J) A played battle with the Battle AI on: what the enemy commander tried, a line each (Core/BattleAI/
        // EnemyIntentions, from its decision log: its massed salvos, strikes and SEAD, dashes, submarine attacks, waits for darkness,
        // feints, spotters lost, withdrawals); none otherwise, and in an older save's report.
        public readonly List<string> Intentions = new List<string>();
        // (0.23: diverted flights "nowhere to be found", aircraft lost with no reason given) What became of our flights, a
        // line each (Battles.ApplyLosses, AirOperations.AfterBattle): wiped out, run dry in it, diverted ("Ripper 1 diverted to
        // Misawa AB, short of fuel for NAF Atsugi: based there once it lands"), met by a tanker, lost after it; and the enemy's
        // aircraft lost to fuel after it. None in an older save's report.
        public readonly List<string> AfterBattle = new List<string>();
        // (0.23) Under the fog of war, the enemy's side lists only what we saw (Sim/Scoring.Report), and says so under
        // its column (Scoring.FogLine). False for an air strike's report, and in an older save's (which lists all).
        public bool Fog;
        // (0.26, auto-resolve step 4) An auto-resolved battle's event log, salvo by salvo (State/BattleLog; Sim/BattleLogs renders it under
        // the report's summary, collapsed); a battle left early, what was played then the rest. Null: a battle played to its end, an air
        // strike, or an older save's report ("No report for this battle").
        public BattleLog Log;
        // ((Rework SAR) The battle's search and rescue in one line (Sim/Rescues.Line): "Own aircrew rescued 2 · ship survivors
        // 14 · enemy captured 3 · left behind 1"; null when nothing was picked up nor left (an auto-resolved battle, an older save's report).)
        public string Rescue;
        // For the player: "Victory", "Defeat" or "Draw".
        public string Outcome => Player?.Victory == true ? "Victory" : Enemy?.Victory == true ? "Defeat" : "Draw";
        // An air strike on a base, not a battle.
        public bool IsStrike => Strike != null;
    }

    // (0.22: the end panel counted only the reports kept, the last 100, and air strikes
    // as battles) The war in figures, for the player (CampaignState.War): battles fought (won, lost), air strikes on bases
    // (both sides'), and the ships and aircraft lost each side in them, counted as each report is kept (Sim/Battles.Keep).
    // Counted false: an older save's, counted once from the reports it kept (CampaignSim).
    internal sealed class WarRecord
    {
        public bool Counted;
        public int Battles, Won, Lost, Strikes, OurLosses, TheirLosses;

        public void Add(BattleReport report)
        {
            if (report?.Player == null)
                return;
            if (report.IsStrike)
                Strikes++;
            else
            {
                Battles++;
                if (report.Outcome == "Victory")
                    Won++;
                else if (report.Outcome == "Defeat")
                    Lost++;
            }
            OurLosses += report.Player.Lost.Count;
            TheirLosses += report.Enemy?.Lost.Count ?? 0;
        }
    }

    // One side's part in a battle: its groups, its losses, the value it lost and destroyed (campaign points), and
    // the points and renown it earned.
    internal sealed class SideResult
    {
        public string SideId;
        public readonly List<string> Present = new List<string>();
        public readonly List<string> Lost = new List<string>();
        // The shared history can omit names until its detail page arrives.
        [NonSerialized] internal int? ListedLosses;
        internal int LossCount => ListedLosses ?? Lost.Count;
        public double ValueLost, ValueDestroyed;
        // (("Victory by warships": Scoring.Wins) The value of its fighting units lost and of the other's destroyed (not merchants
        // nor landing ships: Scoring.Combatant), and how many ships (any kind, submarines too), aircraft and units ashore it lost (Scoring.Wins'
        // guard). 0 in a report saved before.)
        public double CombatLost, CombatDestroyed;
        public int ShipsLost, AircraftLost, OthersLost;
        public bool Victory;
        public int Points, Renown;
        // ((0.26, battle viewer redesign) Each loss's kind, a letter a line of Lost in its order: S a ship, U a submarine, A an aircraft, L a
        // unit ashore (the report's loss cards, the game's symbol of the kind). Null in a report saved before: told by its words then.)
        public string LostKinds;
        // ((Rework Q3.2, the battle report's losses as the game's profile rows) Each loss's unit file, its flag and its value, a line of Lost
        // each in its order (Scoring.Report): the enemy's file, flag and value only once identified, as its name (null under the fog: its value
        // would tell what it was); a flag null where none is known. Null in a report saved before: the report's placeholder (the kind's
        // symbol), no flag, no value a row.)
        public List<string> LostUnits, LostNations;
        public List<double?> LostValues;
    }

    // Two opposing groups that just fought or avoided each other: no contact between them until `Until`, or until
    // they are far apart. `Quiet` (after an avoided contact, and for our groups near a battle that weren't in it;
    // A is ours): distance doesn't end it, only coming within CloseNm of each other or our group heading for the
    // enemy (a course towards it, other than its withdrawal: WithdrawingId, WithdrawTo) (Battles.Over). (0.23) After a battle,
    // between two task forces: ApartNm, how far apart they were as it began; either closing on the other ends it.
    // ((A group that broke off counts as leaving for the contact rule until its quiet runs out) A task force (MoverId)
    // that broke off or retreated in its battle with EnemyId: Battles.BrokeAwayFrom, until Until.
    internal sealed class BrokeAway
    {
        public int MoverId, EnemyId;
        public DateTime Until;
    }

    // ((Rework P1: the contact loop came back with the enemy's knowledge) Two opposing movers that fought each other (A ours, B
    // the enemy's), until Until: the enemy's plan's knowledge doesn't start a contact between them again (Battles.CanMeet), only a real
    // detection does, whether or not their Disengagement still holds (it ends once a group closes, Battles.Over).
    internal sealed class FoughtPair
    {
        public int A, B;
        public DateTime Until;
    }

    internal sealed class Disengagement
    {
        public int A, B;
        public DateTime Until;
        public int WithdrawingId;
        public GeoPoint WithdrawTo;
        public bool Quiet;
        public double CloseNm;
        // (0.23) 0: none (an avoided contact's, a flight's, a save before 0.23).
        public double ApartNm;
        // ((The firm quiet) Between two that fought (Battles.Disengage, Retreat): no contact between them at all until
        // Until, whatever their courses or distance, unless the player has given his group (A) an order since (Reordered: Battles.Reordered, from
        // the player's course or mission) that sends it at the other (Battles.Over). False in a save before it: as before.
        public bool Firm, Reordered;

        public bool Holds(Mover a, Mover b) => (a.Id == A && b.Id == B) || (a.Id == B && b.Id == A);
    }

    // One of our groups or flights withdrawing from an avoided contact (0.22, Battles.Withdraw): what it was doing before,
    // taken up again once the withdrawal is over (Battles.Resume): the port it was sailing for (PortId), the waypoints of its
    // course left (Course), a transport's field (AirliftFieldId), a flight's way home (Returning). It ends at WithdrawTo.
    internal sealed class Withdrawal
    {
        public int MoverId;
        public GeoPoint WithdrawTo;
        public string PortId;
        public readonly List<GeoPoint> Course = new List<GeoPoint>();
        public string AirliftFieldId;
        public bool Returning;
    }

    // ((0.26, 10d F: the retreat is instant, gamified rather than realistic, shown as a fast move
    // not an actual teleport) A group's retreat after a battle (Sim/Battles.Retreat), the way it went round land from where it fought to
    // where it was put (Path: its first point where it was, its last where it is), for the map to draw as a quick slide (Game/Mirror/
    // MapMirror, SlideSeconds). Display only: the group is there already, and free. Never saved (CampaignState.Slides): a group loaded
    // is drawn where it is.)
    internal sealed class RetreatSlide
    {
        public int MoverId;
        public DateTime At;
        public readonly List<GeoPoint> Path = new List<GeoPoint>();

        // How long the map takes to draw it (real seconds).
        public const double SlideSeconds = 1.5;

        // Where it is drawn `share` (0 to 1) of the way along, by distance.
        public GeoPoint PointAt(double share)
        {
            if (Path.Count == 0)
                return default;
            double total = 0;
            for (int i = 1; i < Path.Count; i++)
                total += GeoPoint.DistanceNm(Path[i - 1], Path[i]);
            List<GeoPoint> way = Along(Path, Math.Max(0, Math.Min(1, share)) * total);
            return way[way.Count - 1];
        }

        // The first `nm` of a path (its first point kept): the points it passes, and the point that far along its last leg.
        public static List<GeoPoint> Along(IReadOnlyList<GeoPoint> path, double nm)
        {
            var way = new List<GeoPoint>();
            if (path == null || path.Count == 0)
                return way;
            way.Add(path[0]);
            double left = nm;
            for (int i = 1; i < path.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(path[i - 1], path[i]);
                if (leg >= left)
                {
                    if (left > 1e-6)
                        way.Add(leg < 1e-9 ? path[i] : GeoPoint.Offset(path[i - 1], GeoPoint.BearingDeg(path[i - 1], path[i]), left));
                    return way;
                }
                left -= leg;
                way.Add(path[i]);
            }
            return way;
        }
    }

    // The distances of a contact: at what range it happens, how far off the enemy group in contact starts the
    // battle, and from how far task forces and aircraft can join. In open sea contact comes at 100 nm, the
    // enemy starts 40-120 nm off and task forces join from 200 nm; in coastal waters, where land hides ships
    // from radar, contact comes at 55 nm, the enemy starts 30-55 nm off and task forces join from 150 nm;
    // in between they are graded (Between). Aircraft join from 300 nm everywhere. With a submarine group in the
    // contact, closer (WithSubmarine).
    // ((1.0.4 contact rings, S4) A contact opened at a ring (Engagement.Ringed) has its own (Ringed): its contact distance the ring's, its ships'
    // can-join distance twice that within 100-200 nm, aircraft and fields 250 nm ("was 300"), all measured from the stretch between its two
    // groups (Battles.CanJoinAt). These figures stay for a contact opened otherwise (a SEAL insertion, the surprise submarine, a stand-off
    // raid, an older save's) and as the AI's planning estimate (Rhythm). A landing is ringed (Battles.RingLanding) but keeps these Ranges for
    // its battle (unchanged); who is pulled in, the briefing's air distance and the stand-off cap go by its ring (Battles.AirJoinOf).)
    internal sealed class ContactRanges
    {
        public static readonly ContactRanges OpenSea = new ContactRanges(100, 40, 120, 200, 300, "open sea");
        public static readonly ContactRanges Coastal = new ContactRanges(55, 30, 55, 150, 300, "coastal waters");

        public readonly double ContactNm, CloseMinNm, CloseMaxNm, SurfaceJoinNm, AirJoinNm;
        public readonly string Waters;

        public ContactRanges(double contactNm, double closeMinNm, double closeMaxNm, double surfaceJoinNm, double airJoinNm, string waters)
        {
            ContactNm = contactNm;
            CloseMinNm = closeMinNm;
            CloseMaxNm = closeMaxNm;
            SurfaceJoinNm = surfaceJoinNm;
            AirJoinNm = airJoinNm;
            Waters = waters;
        }

        // How far from the contact a group can still join: aircraft farther than ships.
        public double JoinNm(Mover mover) => mover is Flight ? AirJoinNm : SurfaceJoinNm;

        // A contact with a submarine group (either side's): a submarine is heard, not seen, so contact comes at
        // SubmarineContactNm and the enemy group in contact starts SubmarineCloseMinNm-SubmarineCloseMaxNm off, whatever
        // the waters; other groups still join from the waters' ranges.
        public const double SubmarineContactNm = 25, SubmarineCloseMinNm = 8, SubmarineCloseMaxNm = 25;

        public bool Submarine { get; private set; }

        // (0.22.1: with a carrier in the group the contact starts at 120 nm; the rule doesn't apply to
        // submarines) With a carrier in either group (not against a submarine group: WithSubmarine first), contact at
        // CarrierContactNm wherever the waters, and the enemy starting at most that far off; (0.23: mirror the map)
        // and no nearer than CarrierCloseMinNm, room for the aircraft (a quiet disengagement still ends at the waters' own:
        // Battles.QuietCloseNm).
        public const double CarrierContactNm = 120, CarrierCloseMinNm = 60;
        public bool Carrier { get; private set; }

        public ContactRanges WithCarrier() =>
            Carrier || Submarine ? this : new ContactRanges(Math.Max(ContactNm, CarrierContactNm), Math.Max(CloseMinNm, CarrierCloseMinNm),
                                                            Math.Max(CloseMaxNm, CarrierContactNm), SurfaceJoinNm, AirJoinNm, Waters) { Carrier = true };

        public ContactRanges WithSubmarine() =>
            Submarine ? this : new ContactRanges(Math.Min(ContactNm, SubmarineContactNm), Math.Min(CloseMinNm, SubmarineCloseMinNm),
                                                 Math.Min(CloseMaxNm, SubmarineCloseMaxNm), SurfaceJoinNm, AirJoinNm, Waters) { Submarine = true };

        // ((1.0.4 contact rings, S3: "the battle starts at the distance the contact opened at (the enemy group where it is, as today; the close
        // minimums of ContactRanges stay as they are)") These ranges for a contact opened at a ring of `ringNm`: its contact distance the ring's,
        // the enemy in contact starting at its real distance up to that (CloseMaxNm at least the ring), its close minimum kept unless the ring
        // is nearer (a submarine pair's 8 nm stays; a carrier pair's 60 nm gives way to a 50 nm ring), and the can-join distances given.
        public ContactRanges Ringed(double ringNm, double shipJoinNm, double airJoinNm) =>
            new ContactRanges(ringNm, Math.Min(CloseMinNm, ringNm), Math.Max(CloseMaxNm, ringNm), shipJoinNm, airJoinNm, Waters) { Carrier = Carrier, Submarine = Submarine };

        // A fraction `t` of the way from `a` to `b`, in whole 5 nm.
        public static ContactRanges Between(ContactRanges a, ContactRanges b, double t)
        {
            if (t <= 0)
                return a;
            if (t >= 1)
                return b;
            double Mix(double x, double y) => Math.Round((x + (y - x) * t) / 5) * 5;
            return new ContactRanges(Mix(a.ContactNm, b.ContactNm), Mix(a.CloseMinNm, b.CloseMinNm), Mix(a.CloseMaxNm, b.CloseMaxNm),
                                     Mix(a.SurfaceJoinNm, b.SurfaceJoinNm), Mix(a.AirJoinNm, b.AirJoinNm), "offshore waters");
        }
    }

    // An enemy group as the deployment screen shows it: an area it is somewhere in, not its position. (0.23) It starts the
    // battle where it is (Battles.EnemyStart), inside the area unless pushed out to the contact's close minimum.
    internal sealed class EnemyEstimate
    {
        public int MoverId;
        public GeoPoint Center;
        public double RadiusNm;
    }

    internal enum NeutralKind
    {
        Merchant,
        Fishing,
        MarineLife,
        Airliner,
        // (0.22 R4) A spy ship (Sim/SpyShips): not neutral, it sails for SideId, but no campaign unit either.
        Spy,
    }

    // A merchant, fishing boat, whale or airliner put into a battle (not a campaign unit: nothing is read back but whether an
    // airliner was shot down, or (0.22 R4) a spy ship sunk).
    internal sealed class NeutralUnit
    {
        public NeutralKind Kind;
        // (0.22 R4) A spy ship's side (its taskforce in the battle) and flag; null for the neutrals.
        public string SideId, Nation;
        public string UnitIni;
        public GeoPoint Position;
        public double HeadingDeg;
        // Along its route (merchants); none for units that wander (fishing boats, whales).
        public GeoPoint? Waypoint;
        public bool Wander;
        // (0.23, the fix of neutrals aground) A wanderer's legs on deep water, the points after its start (Sim/SeaTraffic.Wander;
        // empty: it stays where it is; null: none, a boat keeping with the one leading its group, or a merchant on its lane).
        public List<GeoPoint> Way;
        public int Telegraph;
        // Boats fishing together share a group.
        public int GroupId;
        // ((1.0.1 fishing) A boat after its group's first: its station east (+) or west of the first, nm, checked on open water
        // (SeaTraffic.Populate); 0: none open (on the first's spot); null: not chosen (the mission writer's own, FishingStationEastNm).)
        public double? StationEastNm;
        // An airliner's flight level, in feet.
        public double AltitudeFt;
        // An airliner's airline (its squadron in the unit's _squadrons.ini; null: Default).
        public string Squadron;
        // An airliner's tag in the battle (CampaignTag), to know it was shot down (Battles.AirlinersDown); (0.22 R4) a spy ship's,
        // to know it was sunk (Battles.SpiesSunk); (0.23) a merchant's and a fishing boat's (SeaTraffic.TagOf), for the battle to
        // keep them afloat and off shallows (Game/Battle/BattleSession).
        public string Tag;
    }

    // What the player sends into the battle, chosen on the deployment screen.
    internal sealed class Deployment
    {
        public readonly List<TaskForce> TaskForces = new List<TaskForce>();
        public readonly List<Flight> Flights = new List<Flight>();
        public readonly List<AirfieldSortie> Sorties = new List<AirfieldSortie>();
        // Where the player placed each group (by mover id) inside its deployment zone; a group without one
        // starts where it is, on its course.
        public readonly Dictionary<int, Placement> Placements = new Dictionary<int, Placement>();
        // Ships spread out instead of sailing in formation, each where the player placed it (by hull id; the
        // leader is the group's placement).
        public readonly Dictionary<int, GeoPoint> ShipPlacements = new Dictionary<int, GeoPoint>();
        // Every task force dispersed (the benchmarks', the tests'); ((dispersing one group, not every
        // one) the deployment screen's: each group its own, DispersedIds, by task force id.)
        public bool Dispersed { get; set; }
        public readonly HashSet<int> DispersedIds = new HashSet<int>();

        public bool IsDispersed(TaskForce taskForce) => Dispersed || DispersedIds.Contains(taskForce.Id);

        public Placement PlacementOf(Mover mover) => Placements.TryGetValue(mover.Id, out Placement p) ? p : null;
    }

    // A group's start on the deployment screen: its position, and the first waypoint it heads for.
    internal sealed class Placement
    {
        public GeoPoint Position;
        public GeoPoint? Waypoint;
    }

    // Ready aircraft of one type from a squadron at an airfield within reach, joining the battle.
    internal sealed class AirfieldSortie
    {
        public Squadron Squadron;
        public string UnitIni;
        public string LoadoutName;
        public int Count;
        // (0.22 R4) The AI's own sortie into a contact from a field within reach (Sim/Battles.EnemySorties): under the fog of war
        // not seen before the battle unless the field's aircraft were (AutoResolve.Seen).
        public bool Ai;
        // (0.24) Aircraft of an armed, held flight (AIR OPS READY) instead of idle ones: LoadoutName is the flight's own, `Count` of
        // its armed aircraft go (Battles.ArmedInReach). Their weapons and fuel were drawn when they were armed: no stock is drawn for
        // them (Plan) or again (Apply); the rest of the flight stays armed and held.
        public PendingFlight Armed;
    }

    internal enum BattleUnitKind
    {
        Ship,
        Submarine,
        Aircraft,
        // A base's defences ashore (Sim/Invasions): coastal missiles, SAMs, guns, armour.
        Land,
        // (0.23: airbases in the battle, from the game's own assets) An airfield of either side within
        // 300 nm (Sim/BattleFields): no weapons, no radar; aircraft land, rearm and take off there. Never a fighting unit
        // (BattleExit, AutoResolve leave it out); its damage puts its runway out (Battles.Apply).
        Field,
    }

    // One ship or aircraft in a battle, where it starts, and where it comes from in the campaign.
    internal sealed class BattleUnit
    {
        // Put on the unit in the battle (the mission's CampaignTag) to find it again afterwards.
        public string Tag;
        public string SideId;
        // (Allied battle AI, package 1) In Career, a unit of the player's side outside his command
        // (Sim/BattleSides.Mark): in a played battle it fights beside him under its own commander, as a side of the game allied to
        // his (Game/Battle/MissionWriter: Taskforce3), not under his orders. Its campaign side (SideId) stays the player's: the
        // auto-resolve, the score, the report and the readback count it as ours and never read this. Who commands it goes by
        // BattleSides.KeyOf. False for every unit in Theatre Commander, for the enemy's, and (BattleSides.Unmark) in a battle written
        // without an allied side. Lives on the plan only: a plan is never saved nor copied.
        public bool Allied;
        // ((1.0.5, A5: each group for itself) A ship or submarine of a task force of the player's side run by an AI
        // commander (its command node Automatic: CommandTree.Automatic, both modes; never a convoy), set as the battle is planned
        // (Battles.MarkOwnCount): in the auto-resolve its group breaks off on its own losses (WeaponExchange.GroupBreaks), the rest of its side
        // fighting on. False for the player's own groups, the enemy's, aircraft and units ashore. Lives on the plan only.
        public bool OwnCount;
        public string Nation;
        // (Atlantic 1972) A ship flying a flag none of its class's variants has (a stand-in hull: Hull.Nation): the mission gives it its
        // Nation (MissionWriter), the game setting that flag on the class's shared material; set by Battles.OneFlagAClass.
        public bool FlagOverride;
        public string UnitIni;
        public BattleUnitKind Kind;
        public GeoPoint Position;
        public double HeadingDeg;
        // First waypoint from the deployment screen (the leader of a formation; every ship when dispersed); an enemy flight's from
        // its mission (Battles.MissionOf), (0.23) an enemy group's leader's and submarines' the first of its way (Path, Loop).
        public GeoPoint? Waypoint;
        // The game's mission for the unit's battle AI (its MissionEditor MissionType: AntiShip, AntiAir, ...): what
        // it goes after first; null for none.
        public string MissionType;
        // ((Reports #9 and #22) A raid on a base: the base's place, its datum (Battles.Plan, Core/BattleAI/RaidWatch); null for any other.)
        public GeoPoint? RaidBase;
        public double AltitudeFt;
        public string LoadoutName;
        // Units of one group (task force, flight, sortie) sail or fly together.
        public string GroupName;
        public int GroupId;
        // ((1.0.1 d2-loadouts: fighters flying with allied bombers to protect them) An enemy fighter sortie escorting its
        // side's strike (Battles.PlaceFighters): the strike's GroupId, whose formation it flies in, after the strike's own aircraft
        // (MissionWriter: its leader the strike's); its own group, its squadron and everything else unchanged. Null: none.
        public int? EscortOf;

        public TaskForce TaskForce;
        public Hull Hull;
        // An escort sailing in formation: its station on the leader.
        public Station? Station;
        // An escort that starts away from its station (outside its zone or on land there): it takes its
        // station once the battle has started.
        public bool OffStation;
        // A convoy's merchant: its way on deep water once its side sees the enemy, the points after its start (Battles.Scatter,
        // BattleOrders.FleeWay; 0.23: ships are not to run aground in the first place); null: it doesn't scatter.
        // (0.23) Sailed from where it is when it scatters, for the same end (BattleOrders.RerouteOf).
        public List<GeoPoint> FleeWay;
        public int ShipIndex;

        // The variant the mission sails a ship as (MissionWriter): (Atlantic 1972) a ship flying a flag of its own (Hull.Nation) its own
        // flag's variant where Battles.FlagVariant found one; else its hull's, a renamed ship its class's Default (its name written over
        // it), a hull-less one the variant Battles picked, else the Default for a leader and the game's Random for the others.
        public string VariantWritten =>
            Hull?.Nation != null && Variant != null ? Variant
            : Hull?.Renamed == true ? "Default"
            : Hull?.Variant ?? Variant ?? (ShipIndex == 0 ? "Default" : "Random");
        public Flight Flight;
        public Squadron Squadron;
        public Airframe Airframe;
        // ((Rework M1d: the background gives player-only modifiers) The crew-skill steps the player's background gives it (Sim/
        // PlayerCrew.Mark, for a unit of his command in that background's domain; 0 for any other): CrewSteps its own crew (the battle's
        // CrewSkill, every shot of its in the auto-resolve), AswSteps its anti-submarine shots only in the auto-resolve (its whole crew in a
        // played battle: the game has one skill a unit), WingSteps and WingAswSteps the same for a ship's embarked aircraft.
        public int CrewSteps, AswSteps, WingSteps, WingAswSteps;
        // A land unit: the base it defends; (0.23) a field: the air base it is.
        public string BaseId;
        // (A land unit standing for a stored defender (CampaignState.Defenders): its id; 0: troops, or any other. A Hawk battery's parts share one.
        // Destroyed, Invasions.OnFought takes it off the store, by this id, for good.)
        public int DefenderId;
        // (One of a Hawk battery's parts other than the unit that stands for it: the battery is one in the report, the score and a fight ashore.)
        public bool Part;
        // (Stood by Battles.PlaceFields, up to 300 nm off: it holds no battle open from there, BattleExit.Threat.)
        public bool FromField;
        // ((Rework G7) A land unit of a base whose early-warning radar was struck: its air sight down in an auto-resolved battle too (Sim/LandSites).)
        public bool RadarOut;
        // (0.26, auto-resolve step 3) A coastal battery: the rounds of its file's missiles (WeaponExchange.BatteryMissiles) it fired in
        // battles before and hasn't reloaded (Invasions.BatterySpent, from CampaignState.BatteryReloads), by missile; null: full.
        public Dictionary<string, int> LandSpent;
        // (0.26, auto-resolve step 3: used up across battles, played battles too) What it has aboard of each of those missiles
        // (its file's count less LandSpent; every coastal missile battery Battles.AddDefences places has it, full or short), for the battle's
        // mission (Game/Battle/MissionWriter writes its weapon systems' sections, as a ship's, those below full); null: not a coastal
        // missile battery of a base's defences (a test's), full.
        public Dictionary<string, int> LandAboard;
        // (0.26, auto-resolve step 3) A coastal missile battery: the reach of its missiles with rounds aboard (the longest, nm: a Redut's
        // SS-N-3B 248, a Rubezh's SS-N-2C 50; none aboard, 0), what BattleExit takes it to reach ships by (Invasions.LandReachNm(BattleUnit));
        // 0: by its kind, as before, or nothing (LandDry).
        public double LandMissileNm;
        // (Step 3: an empty Redut held a played battle open out to 248 nm) Its missiles all gone: none aboard as the
        // battle began (LandAboard all 0), or all fired in it as the readback has them (BattleExit.Dry). It reaches no ship then.
        public bool LandDry;
        // ((Rework G10) A SAM site of a base whose SAM site was struck (LandSites.SamsSilent): there to be destroyed, nothing fired at aircraft; none of its reach at them counts.)
        public bool SamsSilent;
        // (0.22, R1) A land unit of a beach battle's target (its capture place, Invasions.CapturePlace): what
        // that battle is for (BattleExit.EnemyGone counts it whatever its reach; the others by their reach).
        public bool Objective;
        // ((Rework I4, round I-4: "the troops are ashore from the start of the battle") A land unit of a battle ashore at a port (Landing.Ashore):
        // Ashore, it fights land units by itself (MissionWriter: WeaponStatus=Free), the landing's and the port's defenders alike. A unit of
        // the landing: its battalion's landing ship (its id; 0: none, a defender or any other land unit), its place in the ship's lift, and
        // the battalion's strength as it came in (0-1): what its strength after the battle is worked from (Sim/PortAssault.StrengthAfter).
        public bool Ashore;
        public int AshoreShipId, AshoreBattalion;
        // ((Rework I5, round I-19: "plus the land war's division in that cell") A beach defender standing for the land war's division in the
        // beach's cell (its id; null: the coastal garrison, or any other unit): what the battle costs that division (Sim/Invasions.Beach.cs).
        public string AshoreDivisionId;
        public double AshoreStrength = 1;
        // A land unit: the variant it stands as (its nation's), or null for any; (0.23) a field's (Nation then its flag); (0.25) an
        // aircraft's squadron ("Squadron22"), null for the Default; (0.25, after the carrier air test) a ship with no hull of its own
        // (Hull.Variant null), of a class whose variants fly several flags: one under its own (Battles.FlagVariant), else null.
        public string Variant;
        // Its standing orders in the battle (Sim/BattleOrders, 0.20), the AI's units only (retreats apply to
        // the AI only, the player controls his own ships), for a group that breaks away (BattleOrders.Why: under Avoid
        // contact, a lone ship in transit, a convoy, heading home, a scout): Retreats, it runs for its Anchor at flank speed once it
        // knows we are there or is under attack; its weapons and radars stay its own to use. (0.23) Anchor: its group's, the end
        // of the way out its leader sails on deep water (a submarine's own way's); Run: the way there of a ship with no leader to
        // follow once its convoy scatters, the points after its start (null: it follows its leader, or sails its own way)
        // (Sim/BattleOrders.Give; sailed from where it is when it runs: RerouteOf). A group with no deep way out doesn't run: it holds.
        public bool Retreats;
        public GeoPoint? Anchor;
        public List<GeoPoint> Run;
        // (0.25) A leaving AI group's leader (or submarine) whose way out was plotted with no unit of ours its side knows of
        // (BattleOrders.Plot: along its campaign course, else for its nearest port): a leading ship is re-aimed away from what its side
        // then holds as its withdrawal's trigger fires (MissionWriter's "withdraws from what it found", BattleOrders.ReAims, RerouteOf).
        public bool Blind;
        // (0.23: battle orders) An AI group's orders in the battle, from its campaign
        // task (Sim/BattleOrders.Plot), on each of its ships: what it does (null: a unit of the player's, or no ship), whether it
        // charges once its side detects us, its telegraph (null: Ahead Standard), its radars on from the start (an attacking group's
        // ships; else the game's AI's to use). Its leader's way on open water, and each of its submarines' own (null: none, an escort
        // following its leader): Path, the points after its start (empty: it starts on its loop); Loop, what it then holds on,
        // round and round, a racetrack or an attacking group's search box (one point: it holds there; null: it leaves the battle).
        // Its Waypoint is the first of them. (0.23) LoopTelegraph: its telegraph on its loop (null: none; its Telegraph is that from
        // the start when it starts on it; all stop on one point). LoopNm: how near its way's end it takes its loop up
        // (BattleOrders.LoopWithinNm; OnLoopNm unless a way and a loop of two points or more). (0.23) Charge: a charging group's
        // leader's way once its side has found us (BattleOrders.ChargeOf: from where it holds to where our nearest ship or
        // submarine starts; null: none, Charges then false for the group; sailed from where it is when it charges, at where its side
        // has our nearest one: RerouteOf).
        public Sim.BattleIntent? Intent;
        public bool Charges;
        public int? Telegraph, LoopTelegraph;
        public bool Radars;
        // (0.26, auto-resolve step 5, EMCON) Whether it starts the auto-resolve with its radars off: an AI unit's by its doctrine
        // (Sim/BattleOrders.Silent, set by Plot), a test's or a benchmark's as it says; null: by the rule, the player's ships and
        // submarines silent (as the mission writes RadarsActive=False for Taskforce1), the AI's ships radiating. Submarines are always
        // quiet, units ashore always radiate (WeaponExchange's detection step). Played battles don't read it (MissionWriter: Radars).
        public bool? Silent;
        // (0.26, auto-resolve step 5: the campaign contact a raid was launched on counts as a track from the first
        // band if it is fresh) A unit of a group the other side sent a raid at and holds a contact on under Battles.FreshTrackHours old
        // (Battles.MarkTracks): detected by that side in the auto-resolve's first band fought, whatever its sensors; an older contact
        // gives only an area to search (nothing here). Played battles don't read it.
        public bool Tracked;
        // (0.26, auto-resolve step 5) An AI field sortie against ships: the group of the ship it heads for (Battles.SortieTarget), the only
        // one its side's fresh contact tracks for it; 0: none.
        public int RaidTargetId;
        public List<GeoPoint> Path, Loop, Charge;
        public double LoopNm = Sim.BattleOrders.OnLoopNm;
        // (Allied battle AI, package 2) An allied unit given battle orders as its mission was settled (Sim/BattleOrders.Allies, from
        // BattleSides.Settle: a ship's or a submarine's Intent, way, telegraph and radars as an AI group's above, an aircraft's
        // MissionType): what the deployment screen had given it that the orders took the place of, its first waypoint and, a ship
        // dispersed there, its having no station. Put back when the orders are taken off (BattleOrders.Release: the plan settled
        // again, or the battle left), so that a unit of the player's side is then exactly what the plan made it. Null: no such orders.
        public DeployedAs Deployed;
        // (0.22: the fuel sync, home at bingo) An aircraft's fuel: the share of its full load it starts
        // the battle with (a flight's as the campaign has it; a sortie off its field, full), how far that full load flies (nm),
        // the reserve it keeps, and the field it goes home to (Sim/BattleFuel; Game/Battle/BattleSession).
        public double FuelShare = 1, FullFuelNm, ReserveNm;
        public GeoPoint? HomeField;
        // (0.23, airbases in battles) The field of its side in the battle it goes home to (a Field unit's tag; HomeField is
        // then that field's place): a sortie's own, a flight's destination (Battles.PlaceFields); null when that is beyond the
        // battle. (0.25, battle fixes item 3) A carrier's flight: her ship's tag (Battles.AddFlight; its HomeField her campaign place),
        // the only deck it lands on. A field's magazine (Sim/BattleFields.Magazine): what the base's stocks give its aircraft there.
        public string HomeTag;
        public Sim.FieldMagazine Magazine;
        // (0.23: allied aircraft rearm during the battle as in the normal game, the maintenance done on leaving
        // the battle) A field's campaign aircraft parked on it, by type, their airframes' ids (Sim/BattleFields.Parked); empty: none.
        public readonly Dictionary<string, List<int>> ParkedIds = new Dictionary<string, List<int>>();
        // (0.25, Red Tide's allied air forces) The squadron of each parked airframe (by id) that flies one other than the Default (its
        // nation's, AircraftSpec.SquadronOf): written as its own line part (MissionWriter); none, the Default.
        public readonly Dictionary<int, string> ParkedSquadrons = new Dictionary<int, string>();
        // (0.25: armed, held aircraft at a field in the battle are parked on the field, ready, with their loadout,
        // for the player to launch) Of its parked airframes (ParkedIds), those of armed, held flights (AIR OPS READY, alert lines) not
        // sent off as sorties: a ready-up task each in the mission (MissionWriter: FlightDeck_ReadyUpTask, ready at once, held for
        // the player's launch); settled after the battle (Sim/BattleFields.SettleReady).
        // (0.25, the same for carriers) A player's carrier's too (a Ship unit with a Hull): her armed, held flights ready on
        // her deck (Battles.ReadyDeck), a ready-up task each in her section, under the squadron of her wing lines that has the aircraft
        // (CarrierWings.ReadySquadrons); settled after the battle (Battles.SettleDecks).
        public readonly List<ParkedReady> ParkedReady = new List<ParkedReady>();
        // (0.23) What it burns in about BattleFuel.JokerMinutes (BattleFuel.JokerNmOf): its joker is that
        // much above bingo (BattleFuel.Joker); 0, none.
        public double JokerNm;
        // (0.24.1's rule: both sides) A field whose runway is out as the battle starts (Battles.PlaceFields,
        // BaseStrikes.RunwayOut): nothing launches from it in the battle; what is parked on it stays, as targets, and landings go on.
        public bool RunwayOut;
        // (0.22 R4) One of the AI's aircraft that sortied into the contact from a field within reach by itself (AirfieldSortie.Ai).
        public bool FieldSortie;
        // (0.24) One of the aircraft of an armed, held flight that was sent (AirfieldSortie.Armed): its weapons and fuel are already
        // out of the field's stock, Apply spends them from the flight instead of taking them again.
        public PendingFlight Armed;
        // (0.22 R5) A tanker (Sim/Tankers): no combat unit, it doesn't keep the battle going (BattleExit.EnemyGone).
        public bool Tanker;
    }

    // (Allied battle AI, package 2) What an allied unit was before its battle orders (BattleUnit.Deployed).
    internal sealed class DeployedAs
    {
        public GeoPoint? Waypoint;
        public Station? Station;
        public bool OffStation;
        public string MissionType;
        public int? Telegraph;
    }

    // (0.24.3, enemy carriers: search only) A search pair from an enemy carrier's air wing, written airborne at the carrier
    // when a battle starts (Battles.AddCarrierSearches): its aircraft are the wing's, taken off the wing lines the carrier is
    // written with (MissionWriter) and not campaign units (no CampaignTag), so that the exit counts them as the deck's own
    // (BattleSession.Wings: the carrier is their home). `Way`: out towards where the carrier's side believes we are, and back to the
    // carrier.
    // (0.25) An armed, held flight's aircraft parked on its field in a played battle, ready with the flight's loadout
    // (BattleUnit.ParkedReady): the flight, its type and loadout, the game's squadron they are written under ("Default", or an allied
    // nation's, BattleUnit.ParkedSquadrons) and the airframes parked (the flight's armed ones that fit, in its order).
    // (0.25, the same for carriers) A carrier's armed flight ready on her deck likewise, under one of her wing lines'
    // squadrons (a flight shared between two squadrons is two of these). `Waiting`: how many of its aircraft still waited on her deck
    // as the battle ended, its ready-up task not launched (Game/Battle/BattleSession.Wings; null: not read, all taken as not launched).
    internal sealed class ParkedReady
    {
        public PendingFlight Pending;
        public string UnitIni, LoadoutName, Squadron = "Default";
        public readonly List<Airframe> Airframes = new List<Airframe>();
        public int? Waiting;
    }

    internal sealed class WingSearch
    {
        public string CarrierTag, SideId, Nation, UnitIni, Loadout, GroupName;
        public int Count;
        public GeoPoint Position;
        public double HeadingDeg, AltitudeFt;
        public List<GeoPoint> Way = new List<GeoPoint>();
        // (0.24.3) Where its side believed we were when it went out: the later pairs of the battle fan out
        // from the bearing to it (CarrierSearch.FanDeg).
        public GeoPoint Believed;
        // (0.24.3) False: its side held a contact on us at the battle's start, so no pair was written (Count
        // 0); kept so that a pair goes out once that contact is lost (BattleSession.CarrierAir).
        public bool Written = true;
    }

    internal sealed class BattlePlan
    {
        public Engagement Engagement;
        public bool Dispersed;
        // (Allied battle AI, package 1) A Battle AI test battle's plan (Sim/TestBattles.Build): its groups are the
        // tester's, whatever post his Career campaign has (they have no place in its command tree), so none of its units is ever marked
        // allied (Sim/BattleSides.Mark). On the plan, not the test's copy of the campaign: nothing of the campaign is changed for it.
        public bool TestBattle;
        // (Allied battle AI, package 2) A test battle's allies, named by its scenario itself (a TestGroup with Allied set: Sim/TestBattles),
        // never by the campaign's command tree: the ids of the task forces and flights of the tester's side that fight under the allied
        // commander. Sim/BattleSides.Mark marks a test battle's plan from these alone. Null or empty: none, as every other test battle.
        public HashSet<int> TestAllies;
        // (The carrier flights this plan stood down (Battles.Plan), for Battles.PutBackStoodDown if its mission can't be written.)
        public readonly List<PendingFlight> StoodDown = new List<PendingFlight>();
        // (Our task forces dispersed one by one, by id: Deployment.DispersedIds; no formation written for them, MissionWriter.)
        public readonly HashSet<int> DispersedIds = new HashSet<int>();
        public Sim.BattleWeather Weather;
        public readonly List<BattleUnit> Units = new List<BattleUnit>();
        public readonly List<NeutralUnit> Neutrals = new List<NeutralUnit>();
        // (0.24.3, enemy carriers: search only) The enemy carriers' search pairs (Battles.AddCarrierSearches).
        public readonly List<WingSearch> Searches = new List<WingSearch>();
        // (0.24.3: spotters on a raid's target, a raid that meets another group) What the mod wrote for the AI's
        // flights and groups in this battle, for the log (the next test's LogOutput.log): a spotter's orbit round its group, the units
        // holding a raid's target put into the battle, a raid sent at the group it met when its own target is not here.
        public readonly List<string> AiNotes = new List<string>();
        // The Admiralty's orders this battle bears on: their briefings for the mission's description, objectives
        // for its targets (Admiralty.Brief).
        public readonly List<string> Briefings = new List<string>();
        // The contact briefing the player read on the deployment screen (ContactBriefing): also the battle's own briefing
        // (MissionWriter); null for a battle nobody deployed (an enemy landing left to the garrison, say).
        public Sim.Briefing Briefing;
        public readonly List<BattleObjective> Objectives = new List<BattleObjective>();
        // (0.22) A base's land units left out for want of land to stand on (Battles.LandSpots): "<base>: <unit>", for the log.
        public readonly List<string> LandUnitsLeftOut = new List<string>();
        // (0.23: defences move off the runway) Land units moved off a field of the battle (Battles.PlaceFields):
        // "<group>: <unit> <nm> nm off <field>", or "... left on <field>" with no spot off it, for the log.
        public readonly List<string> LandUnitsOffFields = new List<string>();
        // (0.22: the ships in port do not spawn on land) Ships whose start was moved into open water (Battles.Afloat),
        // and those with none within reach (left where they were: the game's own terrain is checked at the battle's start),
        // "<group>: <unit> (<nm> nm)", for the log.
        public readonly List<string> ShipsMovedAfloat = new List<string>(), ShipsNotAfloat = new List<string>();
        // (0.23, "Keep battle positions") The groups moved on the campaign map to where their lead ship ended the battle
        // (Battles.Apply): "<group> <nm> nm <bearing>°", for the log.
        public readonly List<string> GroupsKept = new List<string>();
        // (0.23: a Coontz fired more Harpoons than the campaign counted aboard, the rest dropped without a word) Rounds a
        // surviving ship fired beyond its campaign stock, only the stock charged (Battles.ApplyLosses): "<hull> (<unit>): <n>
        // <ammo> fired, <m> in stock (<n - m> not charged)", for the log: a played battle's exit logs it (Game/Battle/BattleSession);
        // an auto-resolve fires only what is aboard (WeaponExchange), so a landing's (Invasions) is never read.
        public readonly List<string> FiredBeyondStock = new List<string>();
        // ((Rework SAR) A played battle's life rafts picked up in it, and those still adrift as it was left (BattleExit.Leave from
        // its readback; Sim/Rescues reads them as its result is applied). Empty for an auto-resolved battle: the rescue is in battle only.)
        public readonly List<RaftPickup> Rescues = new List<RaftPickup>();
        public readonly List<RaftAdrift> Adrift = new List<RaftAdrift>();
        // ((Rework SAR: totals come from the game's own count) The survivors each side picked up in it as the game counts them
        // (its task forces' _survivorsResqued since the battle began): the totals the points are paid on; null when not read (the pick-ups'
        // own sum then). Left under fire (BattleExit.Leave: Settled, set before the result is applied): the enemy holds the
        // area unless it was a victory (Rescues.EnemyHolds).)
        public int? GameRescuedOurs, GameRescuedTheirs;
        // ((1.0.1 package 5, item 14: no points and no promotion points either) The neutral survivors in those totals (merchants', fishing
        // boats', airliners' rafts): taken off where the rescue is paid (Rescues.TotalOf): no points, promotion or citation for them.)
        public int NeutralRescuedOurs, NeutralRescuedTheirs;
        public bool LeftUnderFire;
        // ((Allied battle AI, package 4: the allies' kills are theirs and do not count for the player's medals and service
        // record) Who the game credits each unit destroyed in a played battle with an allied side to, by tag: true the allied side (Taskforce3),
        // false the player's (Taskforce1); a unit not listed, no one known (BattleExit.Leave from its readback; Sim/Awards reads it). The game's own
        // credit: a ship's, a submarine's or a unit ashore's goes to the side that did it most damage (ObjectBase.Info._damageByTaskforce, as the
        // game's kill score and debrief count it), an aircraft's to the side whose hit brought it down. Null in every other battle (two-sided,
        // auto-resolved, an air strike): the awards are then as before this package.
        public IReadOnlyDictionary<string, bool> KilledByAllies;
        // ((Allied battle AI, package 4) And the aircraft with no campaign tag (a carrier's
        // or a field's own, launched in the battle) brought down in it: by their home deck's tag and type, how many the allies' side and how
        // many the player's taskforce did, as the game credits them (Game/Battle/BattleSession.Credit; Sim/Recaps reads it against the losses
        // counted the same way, WingLost and the fields' parked losses). Null with KilledByAllies.
        public IReadOnlyDictionary<(string HostTag, string UnitIni), (int Allies, int His)> WingKilledBy;
        // ((1.0.3, B12; AeonCypher: the ship lent to him got every kill, two by other ships' helicopters' torpedoes) What the ships' own
        // helicopters (no campaign tag, launched in a played battle) fired, by their home ship's tag (Game/Battle/BattleSession.Credit): her
        // rounds for whose kills they were (Sim/Recaps.Count, Sim/Awards.Credit), never charged to her stock. Null: none read.
        public IReadOnlyDictionary<string, Dictionary<string, int>> DeckFired;
        // ((Rework G11, CSAR) The carriers' aircraft lost, as applied (Battles.Apply): not units of the plan, and an auto-resolved battle has no rafts to read.)
        public readonly List<(string SideId, string CarrierTag, string UnitIni)> WingLost = new List<(string, string, string)>();
    }
}
