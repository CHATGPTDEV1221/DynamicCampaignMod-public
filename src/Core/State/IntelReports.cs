using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.State
{
    // (Rework O5: graded SIGINT/HUMINT reports and enemy commander dossiers) What a graded report tells of:
    // an enemy group at sea (a graded datum area on the map, never a firm contact), activity at an enemy port or airfield (gathering, leaving),
    // the enemy's intentions (a hint of the side AI's next objective, an area and a rough time) or a fact of an enemy commander's dossier (a trait,
    // a posting). Group first: an older save has no reports anyway. ((Front AI FA7) An enemy offensive being prepared on land: a graded arrow on the front, LandPlanMark.)
    internal enum ReportKind
    {
        GroupAtSea,
        BaseActivity,
        Intention,
        Dossier,
        LandOffensive,
    }

    // ((Rework P7, package D) What a graded report warns of (IntelReport.Warning): nothing (every ordinary report, first: an older save's), an
    // enemy peak, an enemy landing.)
    internal enum WarningKind
    {
        None,
        Peak,
        Landing,
    }

    // (Front AI FA7) What a front is going for, as drawn on the map (Intel/LandPlans): an offensive at an objective (one arrow),
    // a pincer (two arrows closing on the neck), the relief of a pocket (ours only: LandBattle.ReliefFor).
    internal enum LandPlanKind
    {
        Objective,
        Pincer,
        Relief,
    }

    // (Front AI FA7) One arrow of a plan: from the line to where the report says it goes (saved with its mark as the report had it).
    internal sealed class LandPlanArm
    {
        public GeoPoint From, To;
    }

    // ((Front AI FA7) An enemy land plan as the reports have it, kept by the side that received them (SideReports.LandPlans): the arrow is drawn from THIS and never from
    // the truth, and holds nothing of the truth (no Wrong, no real cell of a wrong report): what the newest report said, its grade and source, where it put the arrows at the time; first reported and
    // last confirmed. Key: its front, kind and the cell it names. A new report naming the same thing confirms it (Confirmed, the grade and the words become the new report's); gone IntelReports.
    // LandPlanHours after the last report. An older save has none: the field's default.)
    internal sealed class LandPlanMark
    {
        public string Key, FrontId, Place, Origin, Source, Text;
        public LandPlanKind Kind;
        public GeoPoint Target;
        public readonly List<LandPlanArm> Arms = new List<LandPlanArm>();
        public DateTime First, Confirmed;
        public int ReportId, Reliability, Credibility;

        public int Band => Math.Max(Reliability, Credibility - 1);
        public string Grade => IntelReport.GradeOf(Reliability, Credibility);
    }

    // (Rework O5) One graded report, kept by the side that received it (SideReports.Reports; Intel/IntelReports writes them). Its NATO grade:
    // the source's reliability A-F (Reliability 0-5) and the information's credibility 1-6 (NATO A1-F6); Band, the worse of the two
    // (A1-B2 band 0-1, C3 band 2, D4-F6 band 3-5), sets how often it is wrong (A1-B2 almost always right, C3 about one in four wrong,
    // D4-F6 often wrong or vague). Wrong and Vague are the truth behind it (kept for the tests and for package P's AI; the player is never
    // shown them). An area report's centre and radius (AreaNm 0: a place only, its base or objective, for Show on map; null: none); the base,
    // the commander and the trait it is about; the true group it was about (MoverId: 0 for a phantom group or a report about no group).
    internal sealed class IntelReport
    {
        public int Id;
        public string SideId, AboutSideId;
        public ReportKind Kind;
        public DateTime At;
        public int Reliability, Credibility;
        public bool Wrong, Vague;
        // "SIGINT", "HUMINT" or "Interrogation" (a prisoner's: State/PendingIntel).
        public string Source;
        public string Text;
        public GeoPoint? Area;
        public double AreaNm;
        public int MoverId;
        // A group report's: about submarines (its area a submarine datum).
        public bool Submarine;
        public string BaseId;
        public int PersonId;
        public string Trait;
        // A notice to the player (a high grade, A-B and 1-2) rather than a routine line.
        public bool Notice;
        // ((R1) An intentions report with no real plan behind it: a D-F source's guess at the likely next target. A guess is NEVER a
        // true plan, whatever Wrong says (Wrong then only tells whether it named the guessed target or another): package P must read it so.)
        public bool Guess;
        // ((Rework G3) A graded warning of an enemy landing: 1 gathering, 2 sailed, 3 imminent (Intel/IntelReports.LandingWarnings); 0 none.)
        public int LandingStage;
        // ((Front AI FA7) A land offensive's: what it told of, the place, and its arrow's key (LandPlanMark.Key).)
        public LandPlanKind LandPlan;
        public string Place, PlotKey;
        // ((Rework P7, package D: only warnings for peaks and landings as intelligence) A warning of the game master's: an enemy
        // peak (Place: the sea area it names, Area: that area's label point) or an enemy landing (BaseId: the port it names; a beach: no BaseId,
        // Place the beach's name, Area its point; LandingStage 2 made ready, 3 imminent). Told as an alert that pauses by his Alerts box and always
        // stops a fast-forward (Intel/IntelWarnings, Intel/IntelReports.Keep). None for every other report and in an older save.
        public WarningKind Warning;
        // ((Rework P7, package A) A landing warning's game master landing (EnemyLanding.Key; a feint's or a small landing's alike): the Admiralty's
        // offer follows the report it names (Sim/AdmiraltyIntel.Moves). Never shown. Null for every other report and in an older save.)
        public string LandingKey;
        // ((Rework P8, package T4) A true group-at-sea report's: the group's commander it names ("…, believed to be under R-Adm. Sokolov."), a man
        // the player has met (Intel/IntelReports.Name); 0 none, and in an older save.)
        public int NamedPersonId;
        // (A warning's time as its sentence filled it in ("within about 20 hours"; "" none, a vague
        // one's), kept so that the away report's short row and the Last stops line needn't find it in a sentence a campaign may reword. Null
        // in an older save: read from the text as before.)
        public string WhenText;

        public int Band => Math.Max(Reliability, Credibility - 1);

        // "B2".
        public string Grade => GradeOf(Reliability, Credibility);

        public static string GradeOf(int reliability, int credibility) => $"{(char)('A' + Math.Max(0, Math.Min(5, reliability)))}{Math.Max(1, Math.Min(6, credibility))}";
    }

    // (Rework O5: dossiers learned over time) A trait of an enemy commander his side has learnt, and from what: a battle against his
    // forces, a captured officer ("captured"), or a graded report (Grade "C3"; a low grade's may be a trait he doesn't have: True false).
    internal sealed class DossierTrait
    {
        public string Trait;
        public string Source, Grade;
        public DateTime At;
        public bool True = true;
    }

    // (Rework O5) What a side knows of one enemy commander (by his person id in the enemy's staff: State/EnemyCommand's for the player's side,
    // the player's own CommanderStaff for an AI side): met (his name and post known when his forces are first contacted or
    // fought), when and how, and the traits learnt. Unknown traits are shown "?".
    internal sealed class Dossier
    {
        public int PersonId;
        public DateTime MetAt;
        public string MetHow;
        // (His post and rank as last learnt (met, seen, reported: a wrong report's claimed post too), shown in the Commanders tab.)
        public string Post, Rank;
        // ((Rework P: a returning known face re-met at a returned name can lose to a man first met later) When his post was
        // last learnt (every meeting, IntelReports.Meet): the order of battle's "last man met at this post" and the dossier's "at sea" go by it.
        // Default in an older save: MetAt stands for it (LearntAt).)
        public DateTime PostAt;
        public DateTime LearntAt => PostAt != default ? PostAt : MetAt;
        // ((The player's side: a group he met, renamed while it keeps its id) The group his post commanded when it was last
        // learnt from his real post (not a report's claim; 0: none, or an older save): the contacts list still names him at that group under a
        // new name (Intel/IntelBoard).)
        public int PostMoverId;
        // Only the displayed count is known on the shared map. Never add
        // invented or undisclosed traits to a commander's record.
        [NonSerialized] internal int? DisplayUnknown;
        public readonly List<DossierTrait> Traits = new List<DossierTrait>();
        // ((Rework O6: the dossier's "record against us") The battles we fought his forces in, his ships lost in them and ours
        // (Sim/EnemyCommanders.RecordAgainstUs): counted from our side's own battles only, nothing he did elsewhere. 0 in an older save.)
        public int Battles, HisLosses, OurLosses;

        public bool Met => MetAt != default;

        public bool Knows(string trait)
        {
            foreach (DossierTrait t in Traits)
                if (t.Trait == trait)
                    return true;
            return false;
        }
    }

    // (Rework O5) One side's reports and dossiers (the AI side's reports are generated and stored, data now, but not used by the AI
    // until package P). Reports newest last, the last ReportsKept.
    internal sealed class SideReports
    {
        public const int ReportsKept = 200;
        public string SideId;
        public readonly List<IntelReport> Reports = new List<IntelReport>();
        public readonly SortedDictionary<int, Dossier> Dossiers = new SortedDictionary<int, Dossier>();
        // ((Rework O6: unread markers) The last report id the player has seen in the INTELLIGENCE window's REPORTS tab (or marked read);
        // -1 in an older save and a new campaign: taken as everything so far read the first time it is asked (Intel/IntelBoard.ReadThrough).)
        public int ReadThrough = -1;
        // ((Rework G3) The stages of the enemy's landings weighed already, each once: when (forgotten after IntelReports.WeighedDays).)
        public readonly SortedDictionary<string, DateTime> LandingsWeighed = new SortedDictionary<string, DateTime>();
        // ((Front AI FA7) The enemy's land plans as reported, and those weighed today, each plan once a day (forgotten after a day or two: Intel/IntelReports.LandPlanWarnings).)
        public readonly List<LandPlanMark> LandPlans = new List<LandPlanMark>();
        public readonly SortedDictionary<string, DateTime> LandPlansWeighed = new SortedDictionary<string, DateTime>();

        public Dossier DossierOf(int personId)
        {
            if (!Dossiers.TryGetValue(personId, out Dossier d))
                Dossiers[personId] = d = new Dossier { PersonId = personId };
            return d;
        }
    }

    // (Rework O5) Every side's reports, saved with the campaign (CampaignState.IntelReports; empty in an older save, which loads as before): the
    // next report id, when the schedule next looks (hourly: Intel/IntelReports.Update), and Revision, bumped at every change (a report, a
    // dossier fact) so the Intelligence panel reads them again only then.
    internal sealed class ReportBook
    {
        public readonly SortedDictionary<string, SideReports> Sides = new SortedDictionary<string, SideReports>();
        public int NextId = 1;
        public DateTime NextTick;
        public int Revision;

        public SideReports Of(string sideId)
        {
            if (!Sides.TryGetValue(sideId, out SideReports side))
                Sides[sideId] = side = new SideReports { SideId = sideId };
            return side;
        }
    }

    // (Rework O5: enemy named commanders like the player's F4: the enemy side's fleets, sectors and big task forces get named
    // commanders, no effect on the AI until P; a capture removes and replaces one) A post of an AI side: a fleet (FleetId), a sector (SectorId)
    // or a big task force (MoverId), its title (the fleet's, sector's or group's name), its commander (the person in EnemyCommand.Staff; 0:
    // vacant since VacantSince, filled after Commanders.ReplaceHours as the player's), its flagship (a task force's).
    internal sealed class EnemyPost
    {
        public const string FleetKind = "fleet", SectorKind = "sector", TaskForceKind = "tf";
        public string Key, SideId, Kind, Title;
        public string FleetId, SectorId;
        public int MoverId;
        public int PersonId;
        public int FlagshipHullId;
        public DateTime VacantSince;
        // ((Rework P: no vacant post for the replacement delay, which is for a commander lost in battle) Vacated by a loss or a
        // capture (EnemyCommanders.Lose, Capture): only then does the post wait Commanders.ReplaceHours; a new post is filled at once. False in an
        // older save's: its vacant posts filled at the next sync.)
        public bool Vacated;
    }

    // (Rework O5) The AI sides' named commanders (Sim/EnemyCommanders), saved with the campaign (CampaignState.EnemyCommand; an older save's
    // drawn at load from its seed): every person (the player's CommanderStaff type: names, navies, traits, records), every post, when the posts
    // were last looked at (hourly).
    internal sealed class EnemyCommand
    {
        public readonly CommanderStaff Staff = new CommanderStaff();
        public readonly List<EnemyPost> Posts = new List<EnemyPost>();
        public bool Drawn;
        public DateTime NextSync;

        public EnemyPost PostOf(CommanderPerson person)
        {
            if (person == null)
                return null;
            foreach (EnemyPost post in Posts)
                if (post.PersonId == person.Id)
                    return post;
            return null;
        }

        public EnemyPost PostOfGroup(int moverId)
        {
            if (moverId == 0)
                return null;
            foreach (EnemyPost post in Posts)
                if (post.Kind == EnemyPost.TaskForceKind && post.MoverId == moverId)
                    return post;
            return null;
        }

        public EnemyPost Post(string key)
        {
            foreach (EnemyPost post in Posts)
                if (post.Key == key)
                    return post;
            return null;
        }
    }
}
