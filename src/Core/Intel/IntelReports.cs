using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O5: graded SIGINT/HUMINT reports and enemy commander dossiers) Each side's graded intelligence
    // reports, under the fog of war, kept in State/ReportBook (saved), built ALONGSIDE the Admiralty's own abstract intelligence (Sim/
    // AdmiraltyIntel, whose agent/satellite/SOSUS/signals rolls still decide its orders: replacing them would change its balance):
    // - THE SCHEDULE: looked at once a game hour (Update: one comparison a step otherwise). Each side then rolls one report at RatePerDay / 24:
    //   BasePerDay (2.5) a day, ActivityPerDay (0.5) more for each enemy group that sailed within RecentHours or came into a port now holding
    //   BuildUpShips or more (a build-up), ActivityMostPerDay (3.5) more at most; about 2-4 a day in a quiet war, up to 6 while the enemy moves
    //   (about 2-4 reports a day per side, more during enemy activity). Seeded by the game's seed, the side and the hour
    //   (Commanders' convention), so a game replays the same. A SAR prisoner's pending intelligence (State/PendingIntel) is turned into one at the
    //   next look, an interrogation graded B-C 2-3, and marked Used.
    // - THE GRADE (NATO): the source's reliability A-F drawn by ReliabilityWeights (A 6 %, B 18 %, C 32 %, D 24 %, E 12 %, F 8 %), the
    //   information's credibility its letter's number, one either way at a quarter each; the band, the worse of the two (IntelReport.Band), sets
    //   the odds it is WRONG (WrongByBand: A1-B2 2-5 %, C3 25 %, D4 45 %, E5 55 %, F6 65 %) and its wording VAGUE (VagueShare of band
    //   3+, right or wrong). A report of A-B and 1-2 is a Notice to the player, the rest Routine lines.
    // - (Leak fixes) NO WORDING DEPENDS ON WHETHER A REPORT IS WRONG: every feature of its sentence ("about", "sailed from", a heading,
    //   vague forms, its category) is drawn as a right report's would be; only its facts (place, numbers, target, trait) are false.
    // - THE CONTENT, by KindWeights among what has a subject: (a) an ENEMY GROUP AT SEA (a recent sailing three times as likely): its count
    //   ("about" from band 2), its port if it sailed within a day, its heading, and a graded DATUM AREA round where the report puts it (a circle
    //   RadiusByBand: 25 nm for an A1 to 150 nm for an F6, 1.4x vague), never a firm contact (SideIntel.ReportAreas; DatumKind.Report), kept
    //   AreaHours (12, a contact's forget time) fading; a wrong one misplaces it (well outside the area) or tells of one like it that isn't there;
    //   (R3) a submarine always vague and wide (SubmarineAreaNm 150 nm at least, "submarine activity in the area of X");
    //   (b) PORT OR AIRFIELD ACTIVITY at an enemy base (ships sailed or gathering within a day, ships in port, aircraft on the field), wrong: the
    //   numbers off or a busy base's activity told of a quiet one; (c) the ENEMY's INTENTIONS from what the side AI REALLY does (R1:
    //   TrueObjective, its landing under way, a group covering one, a landing gathering in port; never the campaign warPlan, the player's
    //   orders), the target and a rough time, a wrong one pointing at another of our bases or at a deliberate feint's target; with no real plan
    //   only a D-F source's guess; (d) a COMMANDER's DOSSIER fact (a posting, which meets him, or a trait), a wrong one of a low grade (band 2+)
    //   naming another post or claiming a trait he doesn't have (only for low grades).
    // - DOSSIERS (SideReports.Dossiers): an enemy commander met (name and post) when his group is first held identified (the hourly look), or
    //   in a battle against his forces, a report or a capture; each trait learnt by evidence: a battle (BattleReveal: a group's commander 30 %, its
    //   sector's 15 %, the fleet's 10 % a battle), a report (above), a captured officer (CaptureReveals: three of his traits, a strong
    //   source). Unknown traits are shown "?" (UI/Strategy/IntelViewModel).
    // - THE AI SIDE's reports (about the player's side, its dossiers on the player's commanders) are made by the same rules and stored, data
    //   now: nothing of the AI reads them until package P.
    // - COST: hourly, a few loops over the groups and bases; nothing per frame. The map layer redraws on the areas' count and a fade tick.
    internal sealed partial class IntelReports
    {
        public const double BasePerDay = 2.5, ActivityPerDay = 0.5, ActivityMostPerDay = 3.5, RecentHours = 12, SailedWithinHours = 24, AreaHours = 12;
        public const int BuildUpShips = 6, CaptureReveals = 3;

        // ((Rework P2, the cast's removing: no intel report naming it is still shown (12 h)) Whether a report of `sideId`'s made in the
        // last AreaHours names the group `moverId` (IntelReport.MoverId): the game master's quiet removal (AI/Cast) asks it of the player's side,
        // here, so that nothing in the AI reads a report itself.)
        public static bool Names(CampaignState state, string sideId, int moverId)
        {
            if (state?.IntelReports == null || sideId == null || moverId == 0)
                return false;
            foreach (IntelReport report in state.IntelReports.Of(sideId).Reports)
                if (report.MoverId == moverId && (state.Now - report.At).TotalHours < AreaHours)
                    return true;
            return false;
        }

        // ((Never-cheated: BaseActivity reports could give away a quiet removal from a port) Whether a port-activity report of
        // `sideId`'s about the base `baseId` was made in the last `hours` (the game master's removal from that port treats it as a look, AI/Cast,
        // so two reports never show a port's count falling with no "sailed from").)
        public static bool OnBase(CampaignState state, string sideId, string baseId, double hours)
        {
            if (state?.IntelReports == null || sideId == null || baseId == null)
                return false;
            foreach (IntelReport report in state.IntelReports.Of(sideId).Reports)
                if (report.Kind == ReportKind.BaseActivity && report.BaseId == baseId && (state.Now - report.At).TotalHours < hours)
                    return true;
            return false;
        }

        public const double VagueShare = 0.35, VagueArea = 1.4;
        // ((R3) A submarine report's area at least this wide, whatever its grade; (leak fixes) a wrong port report naming a
        // quiet base this share of the time; a feint's target taken by a wrong intentions report within FeintHours of it; a prisoner's record
        // tried PrisonerTries hours for a subject.)
        public const double SubmarineAreaNm = 150, BusyQuietShare = 0.4, FeintHours = 48;
        public const int PrisonerTries = 24;
        // ((R4) The share of wrong intentions reports (with a real plan) that say "no signs of an enemy offensive"; a D-F guess's
        // stage a gathering in port at GatheringShare (an estimate of the AI's own share of gathering against under way, to tune with
        // P); a guessed landing's target one of the GuessNearest objectives, kept GuessKeepDays, its sailing at their landing
        // ships' map speed (LandingKnots without any).)
        public const double NoSignsShare = 0.5, GatheringShare = 0.35, GuessKeepDays = 3, LandingKnots = 15;
        public const int GuessNearest = 3;
        public static readonly double[] ReliabilityWeights = { 0.06, 0.18, 0.32, 0.24, 0.12, 0.08 };
        public static readonly double[] WrongByBand = { 0.02, 0.05, 0.25, 0.45, 0.55, 0.65 };
        public static readonly double[] RadiusByBand = { 25, 40, 60, 90, 120, 150 };
        // (Group at sea, port or airfield, intentions, dossier.)
        public static readonly double[] KindWeights = { 0.40, 0.25, 0.15, 0.20 };
        // (A group's commander, its sector's, its fleet's: the chance a battle against their forces shows one of their traits.)
        public const double GroupReveal = 0.30, SectorReveal = 0.15, FleetReveal = 0.10;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly NavGrid _nav;
        // ((P7 fix) Who holds a beach's coast now (KeyedTarget): set by CampaignSim; null keeps every beach his.)
        internal Sim.Invasions LandWar;

        public IntelReports(CampaignState state, IUnitCatalog catalog, NavGrid nav)
        {
            _state = state;
            _catalog = catalog;
            _nav = nav;
        }

        private ReportBook Book => _state.IntelReports ??= new ReportBook();

        // --- Each step --------------------------------------------------------------------------------------------------------------------

        // (CampaignSim, each step) The enemy's posts at their hour; under the fog, the reports' hour: met commanders, old areas dropped, prisoners'
        // intelligence, each side's roll. Two comparisons a step otherwise.
        public void Update()
        {
            if (_state.PlayerSideId == null || _state.Definition == null)
                return;
            if (_state.Now >= EnemyCommanders.Of(_state).NextSync)
                EnemyCommanders.Sync(_state, _catalog);
            if (!_state.Definition.fogOfWar || _state.Now < Book.NextTick)
                return;
            // (On the hour: the next look at the next full hour.)
            Book.NextTick = _state.Now.Date.AddHours(_state.Now.Hour + 1);
            foreach (SideDefinition side in _state.Definition.sides)
            {
                SideIntel intel = _state.IntelOf(side.id);
                Forget(intel, _state.Now);
                // ((1.0.1, game master takeover, package 4, row 58: the AI knows everything already) A side whose units sweep thin
                // (Knowledge.Thin) makes no graded reports: no commander met by contact, no interrogation (its prisoners' leads let go), no hourly
                // SIGINT or HUMINT roll. Its cable tap, if any, as before.)
                bool thin = Knowledge.Thin(_state, side.id);
                if (!thin)
                    MeetByContacts(side.id);
                foreach (PendingIntel pending in (_state.Sar?.PendingIntel ?? new List<PendingIntel>()).Where(p => !p.Used && p.SideId == side.id).ToList())
                {
                    if (thin)
                    {
                        pending.Used = true;
                        continue;
                    }
                    // (Used only once a report is made: one that found no subject tries again at the next hour, PrisonerTries at most.)
                    bool made = Make(side.id, pending.AboutSideId ?? EnemyOf(side.id), Rng($"prisoner/{pending.PrisonerId}/{pending.Battle}/{side.id}/{pending.Tries}"), "Interrogation", prisoner: pending) != null;
                    pending.Tries++;
                    pending.Used = made || pending.Tries >= PrisonerTries;
                }
                long hour = (long)Math.Floor((_state.Now - _state.Definition.start).TotalHours);
                string about = EnemyOf(side.id);
                if (about == null)
                    continue;
                if (_state.IsPlayerSide(side.id))
                {
                    LandingWarnings(side.id, about);
                    // ((Rework P7, package B) A warned peak's one report: IntelReports.Peaks.cs.)
                    PeakWarnings(side.id, about);
                    // ((Rework P9, F5) The battle elsewhere's one report: IntelReports.Peaks.cs.)
                    SurgeWarnings(side.id, about);
                    // ((Front AI FA7) What the enemy's fronts are preparing: IntelReports.LandPlans.cs.)
                    LandPlanWarnings(side.id, about);
                    // ((Rework P7, package C: warnings only for peaks and landings, as intelligence) P4's report on a warned
                    // ambush is gone: an ambush is never told (and its warned roll is gone too).)
                }
                // ((Rework G11, Ivy Bells) The cable tap, while live: Sim/AdmiraltyCableTap.)
                if (TapLive(side.id))
                    TapProduct(side.id, about);
                if (!thin && Roll($"{side.id}/{hour}/report") < RatePerDay(about) / 24)
                {
                    Random rng = Rng($"{side.id}/{hour}/content");
                    Make(side.id, about, rng, rng.NextDouble() < 0.5 ? "SIGINT" : "HUMINT");
                }
            }
        }

        // The report rate on a side whose enemy is `about` (see the class's comment).
        public double RatePerDay(string about) => BasePerDay + Math.Min(ActivityMostPerDay, ActivityPerDay * Activity(about));

        // The enemy's activity: its groups that sailed within RecentHours, and those that came into a port now holding BuildUpShips or more.
        public int Activity(string about)
        {
            int events = 0;
            Dictionary<string, int> inPort = null;
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != about || group.Convoy != null || group.Ships.Count == 0)
                    continue;
                if (group.AtSea)
                {
                    if (group.SailedAt != default && (_state.Now - group.SailedAt).TotalHours <= RecentHours)
                        events++;
                    continue;
                }
                inPort ??= new Dictionary<string, int>();
                inPort.TryGetValue(group.PortId, out int n);
                inPort[group.PortId] = n + group.Ships.Count;
            }
            if (inPort != null)
                foreach (TaskForce group in _state.TaskForces)
                    if (group.SideId == about && !group.AtSea && group.Convoy == null && group.InPortSince != default && (_state.Now - group.InPortSince).TotalHours <= RecentHours
                        && inPort.TryGetValue(group.PortId, out int there) && there >= BuildUpShips)
                        events++;
            return events;
        }

        private string EnemyOf(string sideId) => _state.Definition.sides.FirstOrDefault(s => s.id != sideId)?.id;

        // Its report areas older than AreaHours dropped (back to front, no closure).
        public static void Forget(SideIntel intel, DateTime now)
        {
            List<Contact> areas = intel.ReportAreas;
            for (int i = areas.Count - 1; i >= 0; i--)
                if ((now - areas[i].LastSeen).TotalHours > AreaHours)
                    areas.RemoveAt(i);
        }

        // How strongly a report's area is still shown: 1 when new, fading evenly to 0 AreaHours after the report.
        public static double Visibility(Contact area, DateTime now) => Math.Max(0, Math.Min(1, 1 - (now - area.LastSeen).TotalHours / AreaHours));

        // --- Seeded draws -------------------------------------------------------------------------------------------------------------------

        private string SeedText => SeedOf(_state);

        // (Commanders' convention: the game's seed, else the campaign's own.)
        internal static string SeedOf(CampaignState state) => state.GroupSeed != 0 ? state.GroupSeed.ToString(CultureInfo.InvariantCulture) : state.Definition?.Seed ?? "";

        private double Roll(string key) => Commanders.Roll($"intel/{SeedText}/{key}");

        private Random Rng(string key)
        {
            unchecked
            {
                int hash = (int)2166136261;
                foreach (char ch in $"intel/{SeedText}/{key}")
                    hash = (hash ^ ch) * 16777619;
                return new Random(hash);
            }
        }

        private static int Pick(Random rng, IReadOnlyList<double> weights)
        {
            double total = 0;
            foreach (double w in weights)
                total += w;
            double at = rng.NextDouble() * total;
            for (int i = 0; i < weights.Count; i++)
            {
                at -= weights[i];
                if (at < 0)
                    return i;
            }
            return weights.Count - 1;
        }

        // A grade drawn (see the class's comment): reliability 0-5, credibility 1-6.
        public static (int Reliability, int Credibility) DrawGrade(Random rng)
        {
            int r = Pick(rng, ReliabilityWeights);
            double d = rng.NextDouble();
            int c = Math.Max(1, Math.Min(6, r + 1 + (d < 0.25 ? -1 : d < 0.75 ? 0 : 1)));
            return (r, c);
        }

        // --- One report ---------------------------------------------------------------------------------------------------------------------

        // A report for `side` about `about` from `source`; a prisoner's (`prisoner`) graded B-C 2-3. Null when nothing had a subject.
        // ((Rework P7) P4's `forced` report on a warned ambush's group is gone with the ambush warning.)
        // ((Merge of P8 into P9) `forced` kept for P8's tests only (RedStormNatoTests: a true group-at-sea report on a crossing's carrier group):
        // a group-at-sea report on that group, right, its wording and area drawn as any. No game code passes it.)
        public IntelReport Make(string side, string about, Random rng, string source, PendingIntel prisoner = null, ReportKind? kind = null, (int, int)? grade = null,
                                TaskForce forced = null)
        {
            var (reliability, credibility) = grade ?? (prisoner != null ? (1 + rng.Next(2), 2 + rng.Next(2)) : DrawGrade(rng));
            var report = new IntelReport { SideId = side, AboutSideId = about, At = _state.Now, Reliability = reliability, Credibility = credibility, Source = source };
            report.Wrong = rng.NextDouble() < WrongByBand[report.Band] && forced == null;
            // ((Leak fixes) Vague wording by the band alone, wrong or right.)
            report.Vague = report.Band >= 3 && rng.NextDouble() < VagueShare;
            int first = kind.HasValue ? (int)kind.Value : Pick(rng, KindWeights);
            bool made = false;
            for (int i = 0; i < 4 && !made; i++)
            {
                switch ((ReportKind)((first + i) % 4))
                {
                    case ReportKind.GroupAtSea:
                        made = GroupAtSea(report, rng, forced);
                        break;
                    case ReportKind.BaseActivity:
                        made = BaseActivity(report, rng);
                        break;
                    case ReportKind.Intention:
                        // ((Rework P7, A3 (b)) No intentions report at all while a game master's landing is hidden from this side: the next kind
                        // instead (the rate unchanged), so none says "no signs" or points elsewhere then; the cable tap's daily report likewise.)
                        made = !HiddenLanding(side, about) && Intention(report, rng);
                        break;
                    default:
                        made = DossierFact(report, rng);
                        break;
                }
                if (kind.HasValue && !made)
                    return null;
            }
            if (!made)
                return null;
            report.Notice = reliability <= 1 && credibility <= 2;
            Keep(report);
            return report;
        }

        // ((Rework P7, package D) Internal: the warnings (packages A and B) and the tests keep their reports through it.)
        internal void Keep(IntelReport report)
        {
            ReportBook book = Book;
            SideReports reports = book.Of(report.SideId);
            report.Id = book.NextId++;
            Name(report);
            reports.Reports.Add(report);
            if (reports.Reports.Count > SideReports.ReportsKept)
                reports.Reports.RemoveRange(0, reports.Reports.Count - SideReports.ReportsKept);
            book.Revision++;
            if ((report.Kind == ReportKind.GroupAtSea || report.LandingStage > 0) && report.Area is GeoPoint centre)
                _state.IntelOf(report.SideId).ReportAreas.Add(new Contact
                {
                    MoverId = -report.Id, Kind = report.Submarine ? ContactKind.Submarine : ContactKind.Surface, SideId = report.AboutSideId,
                    LastSeen = report.At, FixTime = report.At, Source = report.Grade, Identified = false, DatumOf = DatumKind.Report,
                    DatumFrom = centre, DatumOuterNm = report.AreaNm, DatumHalfAngleDeg = 180, Position = centre,
                    // ((1.0.4) A landing report that names a base: no ring on the map, the base marked (Contact.ReportBaseId).)
                    ReportBaseId = report.LandingStage > 0 ? report.BaseId : null,
                });
            // (The player told: a notice for a high grade, else a routine line; the AI side's only stored.)
            // (One colon: "Intelligence report B2 (signals intercept): a surface group ...".)
            if (_state.IsPlayerSide(report.SideId) && report.Warning != WarningKind.None)
                TellWarning(report);
            else if (_state.IsPlayerSide(report.SideId))
            {
                int colon = report.Text.IndexOf(": ", StringComparison.Ordinal);
                string line = colon < 0 ? report.Text : $"({report.Text.Substring(0, colon).ToLowerInvariant()}): {report.Text.Substring(colon + 2)}";
                SideMessage told = _state.Tell(report.SideId, $"Intelligence report {report.Grade} {line}", MessageKind.Contact,
                    report.Notice ? MessageLevel.Notice : MessageLevel.Routine, report.Area, 0);
                // ((Rework G3) A landing imminent stops the fast-forward, whatever its grade.)
                if (report.LandingStage == 3)
                    told.Stops(FastForwardStop.BaseThreatened);
                SailedLine(report);
            }
        }

        // ((Rework P7, package D, Intel/IntelWarnings) An enemy warning told to the player: an alert line in view 2's words, flagged,
        // always stopping a fast-forward (a port's imminent landing filed as BaseThreatened, one stop a message, FastForward.Look stopping on it
        // whatever that switch says); in Career outside his command by the place it
        // names, a routine line, no alert and no stop.
        private void TellWarning(IntelReport report)
        {
            MessageKind kind = report.Warning == WarningKind.Peak ? MessageKind.Contact : MessageKind.Landing;
            if (IntelWarnings.OutsideHisCommand(_state, report))
            {
                _state.Tell(report.SideId, IntelWarnings.OutsideLine(_state, report), kind, MessageLevel.Routine, report.Area, 0).IntelReport = report.Id;
                return;
            }
            SideMessage told = _state.Tell(report.SideId, IntelWarnings.Line(report), kind, MessageLevel.Alert, report.Area, 0);
            told.IntelWarning = true;
            told.IntelReport = report.Id;
            told.Stops(report.Warning == WarningKind.Landing && report.LandingStage >= 3 && report.BaseId != null ? FastForwardStop.BaseThreatened : FastForwardStop.IntelWarning);
        }

        // ((Rework P8, package R1; the line of view 2: "An American carrier group has sailed from Norfolk for European waters.", "ONLY
        // when his side has learnt of it by the existing intelligence rules (a report of a group that sailed), never as a free announcement")
        // A TRUE group-at-sea report of the player's side about a crossing (AI/Crossings) that is a carrier group and sailed from its port within
        // SailedWithinHours (the report's own "sailed from"): the line, once a crossing. Fog off: never, even from a report made by hand
        // (NoSailedLineWithTheFogOff).
        private void SailedLine(IntelReport report)
        {
            if (!_state.Definition.fogOfWar || report.Kind != ReportKind.GroupAtSea || report.Wrong || report.MoverId == 0 || !(_state.Mover(report.MoverId) is TaskForce group)
                || !_state.AiSides.TryGetValue(group.SideId, out AI.SideAiState ai) || ai?.Crossing == null
                || !(ai.Crossing.Records.FirstOrDefault(c => c.GroupId == group.Id) is AI.CrossingRecord crossing) || crossing.Told
                || group.SailedAt == default || (_state.Now - group.SailedAt).TotalHours > SailedWithinHours || !(_state.Base(group.SailedFrom) is BaseDefinition from)
                || !(_state.Definition.ai?.crossFrom?.Contains(from.id) == true)
                || !group.Ships.Any(h => Sim.CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h)))
                return;
            crossing.Told = true;
            _state.Tell(report.SideId, SailedText(_state.Definition, from.name), MessageKind.Fleet, MessageLevel.Notice, report.Area, 0);
        }

        // ((The Texts window) The sentences are IntelTexts' now: the campaign's own, else the mod's. Without a campaign, the mod's.)
        public static string SailedText(string port) => SailedText(null, port);

        public static string SailedText(CampaignDefinition definition, string port) => IntelTexts.Say(definition, "intel.seaCarrierSailed", ("port", port));

        // ((Rework P8, package T4: intelligence may name him) The share of TRUE group-at-sea reports about a group whose commander the
        // player has met that name him (proposed); the tests' switch for the rule-off demonstration.
        public const double NamedShare = 0.5;
        internal static bool NameKnownFaces = true;
        // ((T5) The tests' switch: a dossier fact naming a group's commander holds that group as a report about it does.)
        internal static bool HoldNamedGroups = true;

        // (T4) A report just kept, before the player is told: a TRUE group-at-sea report of the player's side (not Wrong; a phantom has no group,
        // MoverId 0; P4's forced ambush warning is a true one) about a group whose commander (EnemyCommanders.OfGroup) he has met (Dossier.Met)
        // names him on NamedShare, by a roll of its own (the report's id: no draw of the report's moves, its words and area are as before): its
        // text ends ", believed to be under <rank short> <name>." (IntelBoard.NamedRank), NamedPersonId set, and his dossier learns his rank
        // (nothing else: the words name no post). The group keeps the hold any report gives (MoverId: IntelReports.Names). A wrong
        // report never names anyone; a man never met is never named. The AI side's reports name no one (its dossiers are of the player's own).
        private void Name(IntelReport report)
        {
            if (!NameKnownFaces || report.Kind != ReportKind.GroupAtSea || report.Wrong || report.MoverId == 0 || !_state.IsPlayerSide(report.SideId)
                || string.IsNullOrEmpty(report.Text) || !(EnemyCommanders.OfGroup(_state, report.MoverId) is CommanderPerson person)
                || !(Book.Of(report.SideId).Dossiers.TryGetValue(person.Id, out Dossier dossier) && dossier.Met)
                || Roll($"named/{report.SideId}/{report.Id}") >= NamedShare)
                return;
            report.NamedPersonId = person.Id;
            // ((Never-cheated) The report tells his name and rank only: his dossier learns his rank, never his post
            // or group (IntelReports.Meet would write his real post and PostMoverId from words that name neither).)
            string rank = Commanders.RankName(_state, person);
            if (dossier.Rank != rank)
            {
                dossier.Rank = rank;
                _state.IntelReports.Revision++;
            }
            // (His family name and the English short rank, as view 1 has it for a Soviet admiral: "R-Adm. Sokolov".)
            report.Text = NamedText(_state.Definition, report.Text, IntelBoard.NamedRank(_state, person), person.Last);
        }

        // "…, heading SW." + "R-Adm." + "Sokolov" → "…, heading SW, believed to be under R-Adm. Sokolov." (view 1).
        public static string NamedText(string text, string rankShort, string name) => NamedText(null, text, rankShort, name);

        public static string NamedText(CampaignDefinition definition, string text, string rankShort, string name)
        {
            // (The source words ("Signals intercept: ") stay in front, outside the campaign's sentence, as every other report's: the message
            // line, the short row and the paper cut the source at the first ": ", which a reordered sentence would otherwise move.)
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            string words = colon >= 0 ? text.Substring(0, colon) : null, body = colon >= 0 ? text.Substring(colon + 2) : text;
            if (body.EndsWith(".", StringComparison.Ordinal))
                body = body.Substring(0, body.Length - 1);
            string said = IntelTexts.Say(definition, "intel.seaNamed", ("report", body), ("commander", $"{rankShort} {name}".Trim()));
            return words == null ? said : $"{words}: {said}";
        }

        // --- Landing warnings (rework G3: 3 stages, graded, can be wrong) ----------------------------------------------------------------------------

        // The chance a stage is learnt of (gathering, sailed, imminent); how near a landing is imminent; how long a weighed stage is remembered.
        public static readonly double[] LandingChances = { 0.5, 0.7, 0.9 };
        public const double ImminentHours = 12, WeighedDays = 30;

        // (Each report's hour, for the player's side) What the enemy's landings really do, each stage of each weighed once, by a seeded roll: a
        // landing force gathering in a port for its escort (SideAiState.EscortWait), one that has sailed (InvasionTask), and one within
        // ImminentHours of its target. A stage learnt is a report graded as any other (DrawGrade), low grades wrong as often (the wrong target or
        // port: WrongPlace; never "no signs", there being a landing to warn of), its place a circle on the map. Costs a walk of the enemy's tasks.
        private void LandingWarnings(string side, string about)
        {
            if (!_state.AiSides.TryGetValue(about, out SideAiState ai))
                return;
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            foreach (string old in weighed.Where(w => (_state.Now - w.Value).TotalDays > WeighedDays).Select(w => w.Key).ToList())
                weighed.Remove(old);
            foreach (KeyValuePair<string, DateTime> wait in ai.EscortWait.OrderBy(w => w.Key, StringComparer.Ordinal).ToList())
                if (_state.Base(wait.Key) is BaseDefinition port && _state.OwnerOf(port.id) == about)
                    LandingStage(side, about, $"gather/{port.id}/{wait.Value:yyyyMMddHH}", 1, port, Math.Max(6, (wait.Value.AddHours(Commander.EscortWaitHours) - _state.Now).TotalHours));
            foreach (InvasionTask invasion in ai.Tasks.OfType<InvasionTask>().ToList())
            {
                // ((Rework P7, package A) A game master's keyed landing goes by its saved roll alone: KeyedLanding.)
                if (EnemyLandings.RecordOf(ai, invasion.EnemyLandingKey) is EnemyLanding record)
                {
                    KeyedLanding(side, about, invasion, record);
                    continue;
                }
                if (invasion.Landed || invasion.Homeward || !(_state.Base(invasion.BaseId) is BaseDefinition target) || _state.OwnerOf(target.id) != side
                    || !(_state.TaskForces.FirstOrDefault(t => t.Id == invasion.MoverId) is TaskForce landing) || !landing.AtSea
                    || invasion.Opening && (_state.Now - _state.Definition.start).TotalHours < Admiralty.OpeningWarningHours)
                    continue;
                double hours = Math.Max(GeoPoint.DistanceNm(landing.Position, _state.Position(target)) / Math.Max(1, landing.SpeedKnots * Movement.MapFactor(landing)),
                                        (invasion.NotBefore - _state.Now).TotalHours);
                if (hours > ImminentHours)
                    LandingStage(side, about, $"task/{invasion.Id}/sailed", 2, target, hours);
                else
                    LandingStage(side, about, $"task/{invasion.Id}/imminent", 3, target, hours);
            }
        }

        // ((Rework P7, package C) P4's AmbushWarnings and ForgetAmbushWarning are gone with the ambush's report; an older save's "ambush/<side>/<id>"
        // keys age out of LandingsWeighed by the WeighedDays sweep.)

        // One stage of a landing, weighed once: rolled, and if learnt, a report.
        private void LandingStage(string side, string about, string key, int stage, BaseDefinition real, double hours) =>
            LandingStage(side, about, key, stage, new Spot(real, real.name, _state.Position(real)), hours, null);

        // ((Rework P7, package A) A place a landing report names: a base (Base, its name and point) or a beach (no Base: its listed name, its point).)
        private readonly struct Spot
        {
            public readonly BaseDefinition Base;
            public readonly string Name;
            public readonly GeoPoint Point;

            public Spot(BaseDefinition b, string name, GeoPoint point)
            {
                Base = b;
                Name = name;
                Point = point;
            }
        }

        // The same for any place. `keyed`: a game master's landing (P7, package A: KeyedLanding): no LandingChances roll (its saved Warned flag
        // decided whether this stage is told at all), marked a warning (IntelReport.Warning, LandingKey), its imminent stage never wrong (it may be
        // vague: "landing imminent" always names the right place), a wrong stage-2 report naming a base or a listed beach of
        // his (WrongSpot); otherwise as today.
        private void LandingStage(string side, string about, string key, int stage, Spot real, double hours, EnemyLanding keyed)
        {
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            // ((Rework G11, Ivy Bells) With a tap live every stage is learnt, for certain and top grade, one that went unheard before it was live too.)
            // ((P7, A5) A keyed landing's tap obeys the roll: KeyedLanding only calls a stage the roll allows; the tap makes it A1.)
            bool tap = TapLive(side);
            string tapKey = $"tap/{key}";
            if (weighed.ContainsKey(tap ? tapKey : key))
                return;
            weighed[key] = _state.Now;
            if (tap)
                weighed[tapKey] = _state.Now;
            if (!tap && keyed == null && Roll($"{side}/landing/{key}") >= LandingChances[stage - 1])
                return;
            Random rng = Rng($"{side}/landing/{key}/content");
            var (reliability, credibility) = tap ? (0, 1) : DrawGrade(rng);
            var report = new IntelReport
            {
                SideId = side, AboutSideId = about, At = _state.Now, Reliability = reliability, Credibility = credibility, Source = tap ? TapSource : rng.NextDouble() < 0.5 ? "SIGINT" : "HUMINT",
                Kind = ReportKind.Intention, LandingStage = stage,
            };
            report.Wrong = !tap && rng.NextDouble() < WrongByBand[report.Band];
            report.Vague = !tap && report.Band >= 3 && rng.NextDouble() < VagueShare;
            Spot target = real;
            if (keyed != null && stage >= 3)
                report.Wrong = false;
            if (report.Wrong)
            {
                Spot? wrong = keyed != null ? WrongSpot(report, real, rng)
                    : WrongPlace(report, real.Base, stage == 1, rng) is BaseDefinition b ? new Spot(b, b.name, _state.Position(b)) : (Spot?)null;
                // ((P7 fix) A keyed landing's wrong report with no wrong place to name falls back to a right one: a warned landing is
                // always warned, as WrongRegion's for a peak.)
                if (wrong == null && keyed != null)
                    report.Wrong = false;
                else if (wrong == null)
                    return;
                else
                    target = wrong.Value;
            }
            hours = Math.Max(2, hours * (1 + (rng.NextDouble() - 0.5) * 0.3 * (1 + report.Band)));
            report.BaseId = target.Base?.id;
            report.Place = target.Base == null ? target.Name : null;
            report.Area = target.Point;
            report.AreaNm = RadiusByBand[report.Band];
            report.Notice = stage == 3 || reliability <= 1 && credibility <= 2;
            report.Text = LandingText(_state.Definition, SourceWords(report.Source), stage, target.Name, hours, report.Vague, beach: target.Base == null);
            report.WhenText = report.Vague ? "" : When(hours);
            if (keyed != null)
            {
                report.Warning = WarningKind.Landing;
                report.LandingKey = keyed.Key;
            }
            Keep(report);
        }

        // --- The game master's landings (rework P7, package A, rule 4: warned by difficulty, but always when
        // close) --------------------------------------------------------------------------------------------------------------------------------------

        // (Each report's hour, for the player's side) A keyed landing (a big one, a retry, a distraction's small landing or feint, alike: nothing
        // here reads its kind) by P6's saved roll (EnemyLanding.Warned), never LandingChances:
        // - WARNED: one "landing warning" (stage 2) at the first report hour its force exists (made ready in port, CreateAheadHours before it
        //   sails), its time from its sailing and its voyage; graded, maybe vague or wrong by the existing tables (WrongSpot);
        // - within ImminentHours of its target at sea, warned or not: "landing imminent" (stage 3), always, never wrong; a warned one first met
        //   there gets that alone;
        // - UNWARNED and further out: nothing at all (no intentions report either: HiddenLanding).
        // Keys landing/{record key}/ready and /imminent in LandingsWeighed (once, across a save). An offensive or a demonstration has no landing
        // task: never here.
        private void KeyedLanding(string side, string about, InvasionTask invasion, EnemyLanding record)
        {
            CarryOldStages(side, invasion, record);
            if (invasion.Landed || invasion.Homeward || !(_state.TaskForces.FirstOrDefault(t => t.Id == invasion.MoverId) is TaskForce group) || group.Ships.Count == 0
                || !(KeyedTarget(side, invasion, record) is Spot target))
                return;
            double hours = KeyedHours(invasion, group, target.Point);
            string stem = $"landing/{record.Key}";
            if (group.AtSea && hours <= ImminentHours)
                LandingStage(side, about, $"{stem}/imminent", 3, target, hours, record);
            else if (record.Warned)
                LandingStage(side, about, $"{stem}/ready", 2, target, hours, record);
        }

        // A keyed landing's true place for `side`'s reports: its port (his), or its beach by its listed name; null: none of his (a port he no
        // longer holds).
        private Spot? KeyedTarget(string side, InvasionTask invasion, EnemyLanding record)
        {
            GeoPoint? beach = invasion.Beach ?? (record.CellId != null ? record.BeachPoint : null);
            if (beach is GeoPoint at)
            {
                // ((P7 fix, as for a port) A beach on a coast `side` no longer holds (the land war's owner of its cell) is none of his.)
                if (record.CellId != null && LandWar?.Fronts?.On == true && LandWar.Fronts.Map?.Cell(record.CellId) != null && !LandWar.BeachOurs(record.CellId, side))
                    return null;
                return new Spot(null, BeachName(record.CellId, at), at);
            }
            if (_state.Base(invasion.BaseId ?? record.TargetId) is BaseDefinition port && _state.OwnerOf(port.id) == side)
                return new Spot(port, port.name, _state.Position(port));
            return null;
        }

        // Hours until a keyed landing is at `goal`: at sea, its way there at its map speed (or its hold-until, the later); in port, the time to
        // its sailing and then the way (its catalogue speed: it isn't moving yet).
        private double KeyedHours(InvasionTask invasion, TaskForce group, GeoPoint goal)
        {
            double nm = GeoPoint.DistanceNm(group.Position, goal);
            double wait = Math.Max(0, (invasion.NotBefore - _state.Now).TotalHours);
            if (group.AtSea && group.SpeedKnots > 0)
                return Math.Max(nm / Math.Max(1, group.SpeedKnots * Movement.MapFactor(group)), wait);
            double knots = _catalog != null ? Logistics.SpeedOf(group, _catalog) : 0;
            return wait + nm / Math.Max(1, (knots > 0 ? knots : LandingKnots) * Movement.ShipMapFactor);
        }

        // A beach's name as the campaign lists it ("Hakata Bay", "the Mecklenburg coast": enemyLandings' and enemyDistractions' beaches, by its
        // land cell, else the listed beach within BeachNameNm of its point), else "the coast near {his nearest port}".
        public const double BeachNameNm = 100;

        private string BeachName(string cellId, GeoPoint point)
        {
            EnemyBeachDefinition best = null;
            double bestNm = BeachNameNm;
            foreach (EnemyBeachDefinition beach in ListedBeaches(null))
            {
                if (cellId != null && beach.CellId == cellId)
                    return beach.name;
                double nm = GeoPoint.DistanceNm(point, new GeoPoint(beach.lat, beach.lon));
                if (nm <= bestNm)
                {
                    best = beach;
                    bestNm = nm;
                }
            }
            return best?.name ?? $"the coast near {IntelWarnings.NearestPortOfHis(_state, point)?.name ?? "our ports"}";
        }

        // The campaign's listed beaches (enemyLandings, then enemyDistractions), of `sideId`'s entries only when given; refused ones left out.
        private IEnumerable<EnemyBeachDefinition> ListedBeaches(string sideId)
        {
            CampaignDefinition d = _state.Definition;
            foreach (EnemyLandingDefinition e in d.enemyLandings ?? new List<EnemyLandingDefinition>())
                if (e.beach != null && e.Refused == null && (sideId == null || e.side == sideId))
                    yield return e.beach;
            foreach (EnemyDistractionDefinition e in d.enemyDistractions ?? new List<EnemyDistractionDefinition>())
                if (e.beach != null && e.Refused == null && (sideId == null || e.side == sideId))
                    yield return e.beach;
        }

        // ((A2, A7) Where a wrong keyed landing report puts it: a recent distraction's or feint's target (RecentFeints, as WrongPlace), else a
        // base of his a landing could go to or a beach of his coast the enemy's list names, each FarNm from the truth where it can (a beach named
        // wrongly as often as a port: the same draw). Null: none to name.)
        public const double FarNm = 300;

        private Spot? WrongSpot(IntelReport report, Spot real, Random rng)
        {
            List<BaseDefinition> feints = RecentFeints(report, real.Base?.id);
            if (feints.Count > 0 && rng.NextDouble() < 0.6)
            {
                BaseDefinition f = feints[rng.Next(feints.Count)];
                return new Spot(f, f.name, _state.Position(f));
            }
            var pool = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == report.SideId && b.id != real.Base?.id && Invasions.Landable(b))
                .Select(b => new Spot(b, b.name, _state.Position(b)))
                .Concat(ListedBeaches(report.AboutSideId).Where(b => b.name != real.Name).Select(b => new Spot(null, b.name, new GeoPoint(b.lat, b.lon))))
                .ToList();
            if (pool.Count == 0)
                return null;
            List<Spot> far = pool.Where(s => GeoPoint.DistanceNm(s.Point, real.Point) >= FarNm).ToList();
            List<Spot> from = far.Count > 0 ? far : pool;
            return from[rng.Next(from.Count)];
        }

        // ((A7) A recent deliberate feint's target of `report`'s enemy's at one of his bases: the openings' (ai.Feints) and the game master's
        // distractions (SideAiState.Distractions: a feint or a small landing on a port, its force made within FeintHours), never `realId`.)
        // ((P7 fix: an unwarned landing is nothing until 12 h out) A game master's distraction only once `report`'s side
        // has been told of it (its warning or imminent report weighed: Reported) or it is over (Outcome): a hidden one's target never named.)
        private List<BaseDefinition> RecentFeints(IntelReport report, string realId)
        {
            if (!_state.AiSides.TryGetValue(report.AboutSideId, out SideAiState ai) || ai == null)
                return new List<BaseDefinition>();
            string owner = report.SideId;
            IEnumerable<string> ids = ai.Feints.Where(f => (_state.Now - f.Value).TotalHours <= FeintHours).Select(f => f.Key)
                .Concat(ai.Distractions.Where(d => (d.Kind == EnemyLanding.Feint || d.Kind == EnemyLanding.SmallLanding) && d.TargetId != null && d.GroupId != 0
                                                   && d.CreateAt <= _state.Now && (_state.Now - d.CreateAt).TotalHours <= FeintHours
                                                   && (d.Outcome != null || Reported(owner, d.Key))).Select(d => d.TargetId));
            return ids.Distinct().Where(id => id != realId && _state.OwnerOf(id) == owner).Select(_state.Base).Where(b => b != null && Invasions.Landable(b))
                .OrderBy(b => b.id, StringComparer.Ordinal).ToList();
        }

        // ((A3) Whether a keyed landing of `about`'s is hidden from `side`: its force made and open, and neither its warning nor its imminent
        // report weighed for `side` yet (unwarned and more than ImminentHours out, or between its making and the next report hour). While one is,
        // no intentions report is drawn at all (Make), so none says "no signs" or points elsewhere.)
        internal bool HiddenLanding(string side, string about)
        {
            if (about == null || !_state.AiSides.TryGetValue(about, out SideAiState ai) || ai == null || ai.Landings.Count + ai.Distractions.Count == 0)
                return false;
            // ((P7 fix) Only a landing on a place of `side`'s (KeyedTarget): one on a port he no longer holds is never reported, so it
            // would keep every intentions report off for its whole life.)
            foreach (AiTask task in ai.Tasks)
                if (task is InvasionTask { EnemyLandingKey: string key, Landed: false, Homeward: false } invasion
                    && EnemyLandings.RecordOf(ai, key) is EnemyLanding record && _state.TaskForces.Any(t => t.Id == invasion.MoverId && t.Ships.Count > 0))
                {
                    CarryOldStages(side, invasion, record);
                    if (!Reported(side, key) && KeyedTarget(side, invasion, record) != null)
                        return true;
                }
            return false;
        }

        // ((P7 fix, a save from between P6 and P7) A keyed landing P6 already weighed through the old stages (task/{id}/sailed and
        // /imminent, its tap keys alike) counts as weighed under the new keys (/ready, /imminent): never warned twice, never hidden again.)
        private void CarryOldStages(string side, InvasionTask invasion, EnemyLanding record)
        {
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            foreach (var (old, now) in new[] { ("sailed", "ready"), ("imminent", "imminent") })
                foreach (string tap in new[] { "", "tap/" })
                    if (weighed.TryGetValue($"{tap}task/{invasion.Id}/{old}", out DateTime at) && !weighed.ContainsKey($"{tap}landing/{record.Key}/{now}"))
                        weighed[$"{tap}landing/{record.Key}/{now}"] = at;
        }

        // Whether a keyed landing's warning or imminent report was weighed for `side` (LandingsWeighed).
        internal bool Reported(string side, string recordKey)
        {
            SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
            return weighed.ContainsKey($"landing/{recordKey}/ready") || weighed.ContainsKey($"landing/{recordKey}/imminent");
        }

        // (One wording for the landing warnings and the intentions reports, a D-F guess's among them: "landing watch" proves nothing
        // of its own, as no phrase exists only in true reports. (A guess never says imminent: that stage stops the fast-forward.))
        // ((P7 fix, view 1: "preparing a landing on the coast south of Den Helder") A beach: a landing ON it, a port: AGAINST it.)
        private static string LandingText(CampaignDefinition definition, string words, int stage, string name, double hours, bool vague, bool beach = false)
        {
            string key = stage switch
            {
                1 => vague ? "landingWatchVague" : "landingWatch",
                2 => vague ? "landingWarningVague" : beach ? "landingWarningBeach" : "landingWarningPort",
                _ => vague ? "landingImminentVague" : "landingImminent",
            };
            // (The stage words are the code's, before the campaign's sentence: IntelTexts.Entry.Lead.)
            return $"{words}: {IntelTexts.Of(IntelTexts.Prefix + key).Lead}{IntelTexts.Say(definition, IntelTexts.Prefix + key, ("place", name), ("when", When(hours)))}";
        }

        // ((Rework P7, A3 (c)) An intentions report's landing (a real plan's or a D-F guess's), worded as an assault's: no stage words.
        private static string IntentionText(CampaignDefinition definition, string words, bool gathering, string name, double hours, bool vague)
        {
            string key = gathering ? vague ? "intentGatheringVague" : "intentGathering" : vague ? "intentLandingVague" : "intentLanding";
            return $"{words}: {IntelTexts.Say(definition, IntelTexts.Prefix + key, ("place", name), ("when", When(hours)))}";
        }

        // --- The cable tap (rework G11, Ivy Bells) ----------------------------------------------------------------------------------

        public const string TapSource = "Cable tap";
        public const int TapNoSignsMost = 2;

        // A tap of the side's live now: the player's side only until package P.
        private bool TapLive(string side) => _state.IsPlayerSide(side) && _state.Now < _state.CableTap.LiveUntil;

        // (Each report's hour) What the tap brings beyond the landings: word, once, of each enemy group sent after one of ours (no position), and one top-grade report a day, "no signs" at most twice.
        private void TapProduct(string side, string about)
        {
            // ((Rework P7, package C) No "sent after" line for a side the game master runs: nothing tells him an enemy
            // force was sent after his group. The old AI's chases (the tutorial's hold, before the takeover) keep it.)
            if (_state.AiSides.TryGetValue(about, out SideAiState ai) && !Rhythm.RunsFor(_state, about))
            {
                SortedDictionary<string, DateTime> weighed = Book.Of(side).LandingsWeighed;
                foreach (InterceptTask hunt in ai.Tasks.OfType<InterceptTask>().Where(t => !t.Homeward).ToList())
                {
                    string key = $"tap/hunt/{hunt.Id}";
                    if (weighed.ContainsKey(key) || !(_state.TaskForces.FirstOrDefault(t => t.Id == hunt.TargetId && t.SideId == side) is TaskForce ours))
                        continue;
                    weighed[key] = _state.Now;
                    Keep(new IntelReport
                    {
                        SideId = side, AboutSideId = about, At = _state.Now, Reliability = 0, Credibility = 1, Source = TapSource, Kind = ReportKind.Intention, Notice = true,
                        Text = $"{TapSource}: {IntelTexts.Say(_state.Definition, "intel.tapSentAfter", ("group", ours.Name))}",
                    });
                }
            }
            CableTapState tap = _state.CableTap;
            if (_state.Now < tap.NextReport)
                return;
            tap.NextReport = _state.Now.AddHours(24);
            Random rng = Rng($"{side}/tap/{(long)Math.Floor((_state.Now - _state.Definition.start).TotalDays)}");
            var kinds = new List<ReportKind> { ReportKind.GroupAtSea, ReportKind.BaseActivity, ReportKind.Dossier };
            if (tap.NoSigns < TapNoSignsMost)
                kinds.Add(ReportKind.Intention);
            foreach (ReportKind kind in kinds.OrderBy(k => rng.NextDouble()).ToList())
                if (Make(side, about, rng, TapSource, kind: kind, grade: (0, 1)) is IntelReport made)
                {
                    // ((The Texts window) By the sentence, whatever the campaign words it: no longer by a phrase of the mod's.)
                    if (made.Text == $"{SourceWords(TapSource)}: {IntelTexts.Say(_state.Definition, "intel.noSigns")}")
                        tap.NoSigns++;
                    break;
                }
        }

        private static string SourceWords(string source) => source switch
        {
            "SIGINT" => "Signals intercept",
            "HUMINT" => "Agent report",
            "Interrogation" => "Prisoner interrogation",
            _ => source,
        };

        // "SE".
        public static string Compass(double bearing)
        {
            string[] points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            return points[(int)Math.Round(((bearing % 360) + 360) % 360 / 45.0) % 8];
        }

        // "120 nm SE of Vladivostok" (to 10 nm), "off Vladivostok" within 15 nm.
        private string Place(GeoPoint at)
        {
            BaseDefinition nearest = null;
            double best = double.MaxValue;
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                double nm = GeoPoint.DistanceNm(at, _state.Position(b));
                if (nm < best)
                {
                    best = nm;
                    nearest = b;
                }
            }
            if (nearest == null)
                return "at sea";
            return best < 15 ? $"off {nearest.name}" : $"{Math.Round(best / 10) * 10:0} nm {Compass(GeoPoint.BearingDeg(_state.Position(nearest), at))} of {nearest.name}";
        }

        private GeoPoint Sea(GeoPoint p) => _nav == null ? p : _nav.AtSea(p);

        // ((1.0.1: an interrogation gave an area for a surface group that overlapped with central
        // Sweden) A group-at-sea report's centre, `nm` off `from` on `bearingDeg`, reached over the
        // water from there (NavGrid.Reckon: it stops at a coast), never snapped to the nearest water: that was Lake Vänern, which the nav
        // grid holds as water though no ship can reach it.)
        // A coast in the way: the next of eight bearings (45 degrees on), so a wrong report stays as far off as it should; none reaching it,
        // the farthest.
        private GeoPoint Along(GeoPoint from, double bearingDeg, double nm)
        {
            if (_nav == null)
                return GeoPoint.Offset(from, bearingDeg, nm);
            GeoPoint best = _nav.AtSea(from);
            double bestNm = -1;
            for (int i = 0; i < 8; i++)
            {
                GeoPoint at = _nav.Reckon(from, bearingDeg + 45 * i, nm);
                double got = GeoPoint.DistanceNm(from, at);
                if (got >= nm * 0.95)
                    return at;
                if (got > bestNm)
                    (best, bestNm) = (at, got);
            }
            return best;
        }

        private bool Submarines(TaskForce group)
        {
            foreach (Hull hull in group.Ships)
                if (_catalog == null || !_catalog.IsSubmarine(hull.UnitIni))
                    return false;
            return true;
        }

        // ((a) R3 and the leak fixes) An enemy group at sea. Its WORDING never depends on whether it is wrong: "about"
        // from band 2 (the band alone); vague (band 3+, VagueShare, drawn for right and wrong alike) "an enemy naval force"; a submarine ALWAYS vague
        // and wide (SubmarineAreaNm at least: "submarine activity in the area of X") whatever the grade; "sailed from" and a heading told from the
        // group the report drew. A wrong report draws its group by the same weights as a right one (so its kind, its sailing and whether it has a
        // heading come at the same odds), then misplaces it (half the time: well outside the area, its count off, its heading another) or tells of
        // one like it that isn't there (a phantom off another naval base of theirs, MoverId 0). No candidate at all: no report, right or wrong.
        private bool GroupAtSea(IntelReport report, Random rng, TaskForce forced = null)
        {
            report.Kind = ReportKind.GroupAtSea;
            var candidates = new List<(TaskForce Group, double Weight, bool Sailed, bool Subs, double? Heading)>();
            double total = 0;
            foreach (TaskForce group in _state.TaskForces)
            {
                if (group.SideId != report.AboutSideId || !group.AtSea || group.Convoy != null || group.Ships.Count == 0 || forced != null && group != forced)
                    continue;
                bool within = group.SailedAt != default && (_state.Now - group.SailedAt).TotalHours <= SailedWithinHours;
                bool subs = Submarines(group);
                // (A submarine only on its sailing: once out, it is heard by no agent nor intercept. ((Rework P7) P4's forced
                // report on a warned ambush's boat is gone.))
                if (subs && !within)
                    continue;
                bool sailed = within && group.SailedFrom != null && _state.Base(group.SailedFrom) != null;
                double? bearing = Sim.Admiralty.AheadOf(group, Sim.Admiralty.HeadingHours / Movement.MapFactor(group)) is GeoPoint ahead ? GeoPoint.BearingDeg(group.Position, ahead) : (double?)null;
                double weight = within ? 3 : 1;
                candidates.Add((group, weight, sailed, subs, bearing));
                total += weight;
            }
            if (candidates.Count == 0)
                return false;
            double at = rng.NextDouble() * total;
            var chosen = candidates[candidates.Count - 1];
            foreach (var c in candidates)
            {
                at -= c.Weight;
                if (at < 0)
                {
                    chosen = c;
                    break;
                }
            }
            TaskForce enemy = chosen.Group;
            bool phantom = report.Wrong && rng.NextDouble() < 0.5;
            List<BaseDefinition> navalBases = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == report.AboutSideId && b.kind == BaseKind.NavalBase).ToList();
            if (navalBases.Count == 0)
                phantom = false;
            report.Submarine = chosen.Subs;
            double radius = RadiusByBand[report.Band] * (report.Vague ? VagueArea : 1);
            if (chosen.Subs)
                radius = Math.Max(SubmarineAreaNm, radius);
            int ships = enemy.Ships.Count, told = ships;
            string from = chosen.Sailed ? _state.Base(enemy.SailedFrom).name : null;
            double? heading = chosen.Heading;
            GeoPoint where;
            if (phantom)
            {
                BaseDefinition off = navalBases[rng.Next(navalBases.Count)];
                where = Along(_state.Position(off), rng.NextDouble() * 360, 60 + rng.NextDouble() * 140);
                if (from != null)
                    from = navalBases[rng.Next(navalBases.Count)].name;
                told = Math.Max(1, ships + (rng.Next(2) == 0 ? -1 : 1) * (1 + rng.Next(3)));
                if (heading.HasValue)
                    heading = rng.NextDouble() * 360;
            }
            else if (report.Wrong)
            {
                report.MoverId = enemy.Id;
                where = Along(enemy.Position, rng.NextDouble() * 360, radius * (1.5 + 1.5 * rng.NextDouble()));
                told = Math.Max(1, ships + (rng.Next(2) == 0 ? -1 : 1) * (2 + rng.Next(2)));
                if (heading.HasValue)
                    heading = rng.NextDouble() * 360;
                // (Its port wrong too half the time: another naval base of theirs.)
                List<BaseDefinition> otherPorts = navalBases.Where(b => b.id != enemy.SailedFrom).ToList();
                if (from != null && otherPorts.Count > 0 && rng.NextDouble() < 0.5)
                    from = otherPorts[rng.Next(otherPorts.Count)].name;
            }
            else
            {
                report.MoverId = enemy.Id;
                where = Along(enemy.Position, rng.NextDouble() * 360, rng.NextDouble() * radius * 0.5);
                if (report.Band >= 2)
                    told = Math.Max(1, ships + rng.Next(-1, 2));
                if (heading.HasValue)
                    heading += (rng.NextDouble() - 0.5) * 10 * (1 + report.Band);
            }
            report.Area = where;
            report.AreaNm = radius;
            string words = SourceWords(report.Source);
            if (chosen.Subs)
            {
                // (Always vague, flagged so.)
                report.Vague = true;
                report.Text = $"{words}: {Say("seaSubmarine", ("place", NearestName(where)))}";
                return true;
            }
            if (report.Vague)
            {
                report.Text = $"{words}: {Say("seaVague", ("place", Place(where)))}";
                return true;
            }
            string count = report.Band <= 1 ? $"{told}" : $"about {told}";
            string course = heading.HasValue ? $", heading {Compass(heading.Value)}" : "";
            string plural = told == 1 ? "ship" : "ships";
            report.Text = from != null
                ? $"{words}: {Say("seaSurfaceSailed", ("count", count), ("ships", plural), ("port", from), ("heading", course))}"
                : $"{words}: {Say("seaSurface", ("count", count), ("ships", plural), ("place", Place(where)), ("heading", course))}";
            return true;
        }

        // "1 ship", "4 ships".
        private static string Of(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";

        // ((The Texts window) A report's sentence by its key's name, the campaign's own or the mod's (Intel/IntelTexts), filled in.)
        private string Say(string key, params (string Name, string Value)[] values) => IntelTexts.Say(_state.Definition, IntelTexts.Prefix + key, values);

        private string NearestName(GeoPoint at) =>
            _state.Definition.bases.OrderBy(b => GeoPoint.DistanceNm(at, _state.Position(b))).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault()?.name ?? "the open sea";

        // ((b) Leak fixes) Activity at an enemy port or airfield: a base drawn by its activity (ships sailed or arrived within a day, in
        // port, aircraft), its sentence chosen by that activity, right or wrong; a wrong one tells the numbers far off, or (BusyQuietShare) tells a
        // drawn busy base's activity under a quiet base's name. Vague (band 3+, drawn alike): "unusual activity reported at X". No busy base: none.
        private bool BaseActivity(IntelReport report, Random rng)
        {
            report.Kind = ReportKind.BaseActivity;
            var bases = new List<(BaseDefinition Base, int InPort, int Arrived, int Sailed, int Aircraft, double Weight)>();
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (_state.OwnerOf(b.id) != report.AboutSideId)
                    continue;
                int inPort = 0, arrived = 0, sailed = 0, aircraft = 0;
                foreach (TaskForce group in _state.TaskForces)
                {
                    if (group.SideId != report.AboutSideId || group.Convoy != null)
                        continue;
                    if (group.PortId == b.id)
                    {
                        inPort += group.Ships.Count;
                        if (group.InPortSince != default && (_state.Now - group.InPortSince).TotalHours <= SailedWithinHours)
                            arrived += group.Ships.Count;
                    }
                    else if (group.AtSea && group.SailedFrom == b.id && group.SailedAt != default && (_state.Now - group.SailedAt).TotalHours <= SailedWithinHours)
                        sailed += group.Ships.Count;
                }
                foreach (Squadron squadron in _state.Squadrons)
                    if (squadron.BaseId == b.id && squadron.SideId == report.AboutSideId)
                        aircraft += squadron.Airframes.Count;
                double weight = 3 * Math.Min(arrived, 1) + 3 * Math.Min(sailed, 1) + (inPort + aircraft > 0 ? 1 : 0);
                bases.Add((b, inPort, arrived, sailed, aircraft, weight));
            }
            var busy = bases.Where(x => x.Weight > 0).ToList();
            if (busy.Count == 0)
                return false;
            double total = busy.Sum(x => x.Weight), at = rng.NextDouble() * total;
            var chosen = busy[busy.Count - 1];
            foreach (var x in busy)
            {
                at -= x.Weight;
                if (at < 0)
                {
                    chosen = x;
                    break;
                }
            }
            BaseDefinition named = chosen.Base;
            var quiet = bases.Where(x => x.Weight == 0).ToList();
            if (report.Wrong && quiet.Count > 0 && rng.NextDouble() < BusyQuietShare)
                named = quiet[rng.Next(quiet.Count)].Base;
            report.BaseId = named.id;
            report.Area = _state.Position(named);
            // (Its numbers: right, off by a little from band 2; wrong, far off. Always "about".)
            int Told(int n)
            {
                if (report.Wrong && named == chosen.Base)
                    return Math.Max(1, (int)Math.Round(n * (rng.NextDouble() < 0.5 ? 0.3 : 1.6 + rng.NextDouble())));
                return report.Band >= 2 ? Math.Max(1, n + rng.Next(-1, 2)) : n;
            }
            string words = SourceWords(report.Source), name = named.name;
            if (report.Vague)
                report.Text = $"{words}: {Say("portUnusual", ("base", name))}";
            else if (chosen.Sailed > 0)
                report.Text = $"{words}: {Say("portSailed", ("ships", Of(Told(chosen.Sailed), "ship")), ("base", name))}";
            else if (chosen.Arrived > 0)
                report.Text = $"{words}: {Say("portGathering", ("base", name), ("count", $"{Told(chosen.InPort)}"))}";
            else if (chosen.InPort > 0)
                report.Text = $"{words}: {Say("portInPort", ("warships", Of(Told(chosen.InPort), "warship")), ("base", name))}";
            else
                report.Text = $"{words}: {Say("fieldAircraft", ("count", $"{Math.Max(5, (int)Math.Round(Told(chosen.Aircraft) / 5.0) * 5)}"), ("base", name))}";
            return true;
        }

        // ((c) R1: intentions from what the side AI REALLY does) What `about` (an AI side) really does next, from its own
        // tasks only: a landing under way (InvasionTask: its target, its sailing time there, its hold-until), a capital group covering one
        // (CoverLandingTask: that landing's target), else a landing gathering in a port for its escort (SideAiState.EscortWait: that port, its
        // target not chosen yet; Gathering). For the player's side (the AI's reports on him), his capture orders under way. The campaign's warPlan
        // is the PLAYER's orders, never the AI's plan: not read. Null: no real plan (only a D-F guess then: Intention).
        // ((Rework P7, A3 (a)) For `side`'s reports: a game master's keyed landing only once its warning or imminent report was weighed for it.)
        public (BaseDefinition Target, double Hours, string What, bool Gathering)? TrueObjective(string about, string side = null)
        {
            if (_state.AiSides.TryGetValue(about, out SideAiState ai))
            {
                InvasionTask Live(int moverId) => ai.Tasks.OfType<InvasionTask>().FirstOrDefault(t => t.MoverId == moverId && !t.Landed && !t.Homeward);
                foreach (AiTask task in ai.Tasks)
                {
                    InvasionTask invasion = task as InvasionTask ?? (task is CoverLandingTask cover ? Live(cover.LandingId) : null);
                    if (invasion != null && side != null && invasion.EnemyLandingKey != null && !Reported(side, invasion.EnemyLandingKey))
                        continue;
                    if (invasion == null || invasion.Landed || invasion.Homeward || !(_state.Base(invasion.BaseId) is BaseDefinition target) || _state.OwnerOf(target.id) == about
                        || !(_state.TaskForces.FirstOrDefault(t => t.Id == invasion.MoverId) is TaskForce landing))
                        continue;
                    double knots = Math.Max(1, landing.SpeedKnots * Movement.MapFactor(landing));
                    double hours = GeoPoint.DistanceNm(landing.Position, _state.Position(target)) / knots;
                    if (invasion.NotBefore > _state.Now)
                        hours = Math.Max(hours, (invasion.NotBefore - _state.Now).TotalHours);
                    return (target, hours, "a landing", false);
                }
                foreach (KeyValuePair<string, DateTime> wait in ai.EscortWait.OrderBy(w => w.Key, StringComparer.Ordinal))
                    if (_state.Base(wait.Key) is BaseDefinition port && _state.OwnerOf(port.id) == about)
                        return (port, Math.Max(6, (wait.Value.AddHours(Commander.EscortWaitHours) - _state.Now).TotalHours), "a landing", true);
            }
            if (_state.IsPlayerSide(about))
                foreach (AdmiraltyOrder order in _state.AdmiraltyOrders)
                    if (order.SideId == about && order.Status == OrderStatus.Active && order.Kind == OrderKind.CapturePort && _state.Base(order.BaseId) is BaseDefinition b
                        && _state.OwnerOf(b.id) != about)
                        return (b, 48, "an assault", false);
            return null;
        }

        // (R1: WITH NO REAL PLAN a low-graded (D-F only) guess at its likely next target) One of the
        // GuessNearest objectives of `about`'s it doesn't hold nearest its naval bases, picked by a seeded weighting (3:2:1, the nearest likeliest)
        // kept GuessKeepDays (the same guess for some days, as an analyst's would be), with its distance from their nearest naval base. Null: none.
        private (BaseDefinition Target, double FromNm)? Guess(string about)
        {
            List<GeoPoint> ports = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == about && b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            if (ports.Count == 0)
                return null;
            var nearest = Victory.Objectives(_state, about).Where(b => _state.OwnerOf(b.id) != about && _state.OwnerOf(b.id) != null && Invasions.Landable(b))
                .Select(b => (Base: b, Nm: ports.Min(p => GeoPoint.DistanceNm(p, _state.Position(b))))).OrderBy(x => x.Nm).ThenBy(x => x.Base.id, StringComparer.Ordinal)
                .Take(GuessNearest).ToList();
            if (nearest.Count == 0)
                return null;
            long period = (long)Math.Floor((_state.Now - _state.Definition.start).TotalDays / GuessKeepDays);
            double total = 0, at;
            for (int i = 0; i < nearest.Count; i++)
                total += GuessNearest - i;
            at = Roll($"{about}/guess/{period}") * total;
            for (int i = 0; i < nearest.Count; i++)
            {
                at -= GuessNearest - i;
                if (at < 0)
                    return (nearest[i].Base, nearest[i].Nm);
            }
            return (nearest[nearest.Count - 1].Base, nearest[nearest.Count - 1].Nm);
        }

        // A typical landing's speed on the map: `about`'s landing ships' catalogue speed (the mean of those afloat, by
        // campaign.json "ground" "lift"), times the ships' map factor; LandingKnots without any.
        private double LandingMapKnots(string about)
        {
            double sum = 0;
            int n = 0;
            Dictionary<string, int> lift = _state.Definition.ground?.lift;
            if (lift != null && _catalog != null)
                foreach (TaskForce group in _state.TaskForces)
                    if (group.SideId == about)
                        foreach (Hull hull in group.Ships)
                            if (lift.ContainsKey(hull.UnitIni))
                            {
                                sum += _catalog.ShipSpeedKnots(hull.UnitIni);
                                n++;
                            }
            return Math.Max(1, n > 0 ? sum / n : LandingKnots) * Movement.ShipMapFactor;
        }

        private static string When(double hours) =>
            hours < 24 ? $"within about {Math.Max(2, Math.Round(hours / 2) * 2):0} hours" : hours < 72 ? $"within {Math.Ceiling(hours / 24):0} days" : "within the week";

        // ((c) Leak fixes) The enemy's intentions:
        // - WITH A REAL PLAN (TrueObjective): its stage ("a landing" under way or "a landing force is gathering" in a port; "an assault" for the
        //   player's capture orders) and its time jittered by the band; a wrong one (R5) keeps the true stage and lies only about the
        //   target (one of our bases far from the real one, a gathering another of their ports, or a recent deliberate feint's target: the
        //   enemy's deception taking), or (R4) NoSignsShare of the time says "no signs of an enemy offensive within the coming days";
        // - WITH NO REAL PLAN: an A-C source (R4) says "no signs ..." (right), so A-C intentions reports come about as often either way; a D-F
        //   source says "no signs" as often as a wrong report with a plan would (WrongByBand x NoSignsShare), else guesses (Guess, R1): the
        //   same stages at GatheringShare (a gathering at one of their ports, else a landing against the objective nearest their naval bases),
        //   its time arising as a real one's (a gathering's wait along Commander.EscortWaitHours, 6 h at least; a landing's a random point of its
        //   sailing from their nearest naval base at their landing ships' map speed; then the same band jitter). No phrase exists only in guesses.
        private bool Intention(IntelReport report, Random rng)
        {
            report.Kind = ReportKind.Intention;
            var truth = TrueObjective(report.AboutSideId, report.SideId);
            BaseDefinition real;
            double hours;
            string what;
            bool gathering = false, guessed = false;
            string words = SourceWords(report.Source);
            bool NoSigns()
            {
                report.Text = $"{words}: {Say(report.Vague ? "noSignsVague" : "noSigns")}";
                return true;
            }
            if (truth != null)
            {
                (real, hours, what, gathering) = truth.Value;
                if (report.Wrong && rng.NextDouble() < NoSignsShare)
                    return NoSigns();
            }
            else
            {
                // (No plan: the truth is "no signs"; nothing in this report is wrong but a D-F guess's target.)
                bool aiSide = _state.AiSides.ContainsKey(report.AboutSideId) && !_state.IsPlayerSide(report.AboutSideId);
                if (report.Reliability < 3 || rng.NextDouble() < WrongByBand[report.Band] * NoSignsShare || !(Guess(report.AboutSideId) is var guess && guess.HasValue))
                {
                    report.Wrong = false;
                    return NoSigns();
                }
                guessed = true;
                List<BaseDefinition> ports = aiSide
                    ? _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == report.AboutSideId && b.kind != BaseKind.AirBase).OrderBy(b => b.id, StringComparer.Ordinal).ToList()
                    : new List<BaseDefinition>();
                gathering = ports.Count > 0 && rng.NextDouble() < GatheringShare;
                what = aiSide ? "a landing" : "an assault";
                // (Its time arising as a real one's would. A gathering's as TrueObjective's, the escort's wait somewhere along
                // Commander.EscortWaitHours, 6 h at least; a landing's somewhere along its sailing from their nearest naval base at a typical landing's
                // map speed. A gathering's port picked once a day.)
                if (gathering)
                {
                    long day = (long)Math.Floor((_state.Now - _state.Definition.start).TotalDays);
                    real = ports[Math.Min(ports.Count - 1, (int)(Roll($"{report.AboutSideId}/guessport/{day}") * ports.Count))];
                    hours = Math.Max(6, rng.NextDouble() * Commander.EscortWaitHours);
                }
                else
                {
                    real = guess.Value.Target;
                    hours = rng.NextDouble() * guess.Value.FromNm / LandingMapKnots(report.AboutSideId);
                }
            }
            BaseDefinition target = report.Wrong ? WrongPlace(report, real, gathering, rng) : real;
            if (target == null)
                return false;
            hours = Math.Max(2, hours * (1 + (rng.NextDouble() - 0.5) * 0.3 * (1 + report.Band)));
            report.BaseId = target.id;
            report.Area = _state.Position(target);
            // (Flagged a guess only once the report is made.)
            report.Guess = guessed;
            // ((Rework G3) A landing's with the warnings' circle. (Rework P7, A3 (c)) In the intentions wording, never the warnings' stage words
            // ("landing watch", "landing warning"): only the graded warning system says those, so neither the words nor an alert's level tells a
            // guess or a hidden landing from a warning.)
            if (what == "a landing")
            {
                report.LandingStage = gathering ? 1 : 2;
                report.AreaNm = RadiusByBand[report.Band];
                report.Text = IntentionText(_state.Definition, words, gathering, target.name, hours, report.Vague);
            }
            else
                // ((The Texts window) `what` is "an assault" here, always: the player's capture orders' or a guess about the player's side.)
                report.Text = report.Vague
                    ? $"{words}: {Say("intentAssaultVague", ("place", target.name))}"
                    : $"{words}: {Say("intentAssault", ("place", target.name), ("when", When(hours)))}";
            return true;
        }

        // Where a wrong report puts it: another port of theirs for a gathering; for an attack a recent feint's target, or another base of ours,
        // well away from the real one where it can. Null: none to name.
        private BaseDefinition WrongPlace(IntelReport report, BaseDefinition real, bool gathering, Random rng)
        {
            string owner = gathering ? report.AboutSideId : report.SideId;
            // ((Rework G3) Only a place a landing could go: an airfield that falls with its port would give the report away as false.)
            List<BaseDefinition> pool = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) == owner && b.id != real.id && (gathering ? b.kind != BaseKind.AirBase : Invasions.Landable(b))).ToList();
            // ((Rework P7, A7) The game master's recent feints and small landings beside the openings' feints: RecentFeints.)
            List<BaseDefinition> feints = !gathering ? RecentFeints(report, real.id) : new List<BaseDefinition>();
            if (feints.Count > 0 && rng.NextDouble() < 0.6)
                return feints[rng.Next(feints.Count)];
            if (pool.Count == 0)
                return null;
            List<BaseDefinition> far = pool.Where(b => GeoPoint.DistanceNm(_state.Position(b), _state.Position(real)) >= 300).ToList();
            return (far.Count > 0 ? far : pool)[rng.Next(far.Count > 0 ? far.Count : pool.Count)];
        }

        // ((d) Leak fixes) A fact of an enemy commander's dossier: a posting (when not met yet, posted lately half the time,
        // nothing left to learn of him, or a vague report) or a trait, chosen before and apart from whether it is wrong. A wrong one of a low grade
        // (band 2+: only for low grades) names another post of his side, or claims a trait he doesn't have (not one listed, nor one a
        // listed trait excludes); a high grade's rare miss tells the truth (Wrong cleared). Nothing is written to a dossier unless a report is made.
        private bool DossierFact(IntelReport report, Random rng)
        {
            report.Kind = ReportKind.Dossier;
            List<(CommanderPerson Person, string Post, int MoverId)> people = CommandersAbout(_state, report.SideId, report.AboutSideId);
            if (people.Count == 0)
                return false;
            SideReports book = Book.Of(report.SideId);
            CommanderBook traits = Commanders.Book(_state);
            Dossier Known(CommanderPerson p) => book.Dossiers.TryGetValue(p.Id, out Dossier d) ? d : null;
            bool Listed(Dossier d, string trait) => d != null && d.Knows(trait);
            var weighted = people.Select(p =>
            {
                Dossier d = Known(p.Person);
                bool unknown = p.Person.Traits.Any(t => !Listed(d, t));
                bool posted = (_state.Now - p.Person.Since).TotalHours <= 48;
                return (p, Weight: (d?.Met == true ? 2.0 : 1.0) * (unknown || posted ? 2 : 0.5));
            }).ToList();
            double total = weighted.Sum(w => w.Weight), at = rng.NextDouble() * total;
            var chosen = weighted[weighted.Count - 1].p;
            foreach (var (p, weight) in weighted)
            {
                at -= weight;
                if (at < 0)
                {
                    chosen = p;
                    break;
                }
            }
            CommanderPerson person = chosen.Person;
            Dossier dossier = Known(person);
            string who = Commanders.Title(_state, person), words = SourceWords(report.Source);
            report.PersonId = person.Id;
            List<string> open = person.Traits.Where(t => !Listed(dossier, t)).ToList();
            bool posting = dossier?.Met != true || (_state.Now - person.Since).TotalHours <= 48 && rng.NextDouble() < 0.5 || open.Count == 0 || report.Vague;
            if (report.Wrong && report.Band < 2)
                report.Wrong = false;
            if (posting)
            {
                string post = chosen.Post;
                if (report.Wrong)
                {
                    List<string> others = people.Where(p => p.Post != chosen.Post).Select(p => p.Post).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
                    if (others.Count > 0)
                        post = others[rng.Next(others.Count)];
                    else
                        report.Wrong = false;
                }
                report.Text = $"{words}: {Say("commanderPosted", ("commander", who), ("post", (post.StartsWith("The ", StringComparison.Ordinal) ? "" : "the ") + post))}";
                // ((Rework P8, package T5) Naming his real group (a task force's post): that group gets the same hold as a report about it.)
                if (HoldNamedGroups && !report.Wrong && _state.IsPlayerSide(report.SideId))
                    report.MoverId = chosen.MoverId;
                Meet(_state, report.SideId, person, $"report {report.Grade}", post);
                return true;
            }
            string trait = null;
            if (report.Wrong)
            {
                // (An enemy-only trait (Submariner) is never claimed of the player's own men.)
                bool ofHisOwn = !_state.IsPlayerSide(report.SideId);
                List<TraitDefinition> claims = traits.traits.Where(t => (t.kind == CommanderBook.Personality || t.kind == CommanderBook.Flaw) && !(ofHisOwn && t.enemyOnly)
                                                                      && !person.Has(t.id) && !Listed(dossier, t.id)
                                                                      && !(dossier?.Traits.Any(k => t.excludes.Contains(k.Trait) || traits.Trait(k.Trait)?.excludes.Contains(t.id) == true) ?? false)).ToList();
                if (claims.Count > 0)
                    trait = claims[rng.Next(claims.Count)].id;
                else
                    report.Wrong = false;
            }
            trait ??= open[rng.Next(open.Count)];
            report.Trait = trait;
            report.Text = $"{words}: {Say("commanderTrait", ("commander", who), ("post", chosen.Post), ("trait", (traits.Trait(trait)?.name ?? trait).ToLowerInvariant()))}";
            // ((T5) It names his real post: a task force's group gets the same hold.)
            if (HoldNamedGroups && _state.IsPlayerSide(report.SideId))
                report.MoverId = chosen.MoverId;
            Meet(_state, report.SideId, person, $"report {report.Grade}", chosen.Post);
            Learn(_state, report.SideId, person, trait, "report", report.Grade, !report.Wrong);
            return true;
        }

        // --- Dossiers ----------------------------------------------------------------------------------------------------------------------

        // The commanders `knower` may learn of on `about`'s side, at their posts: the AI sides' (State/EnemyCommand) for the player's side; the
        // player's own (his command tree's) for an AI side.
        public static List<(CommanderPerson Person, string Post, int MoverId)> CommandersAbout(CampaignState state, string knower, string about)
        {
            var people = new List<(CommanderPerson, string, int)>();
            if (state.IsPlayerSide(knower))
            {
                foreach (EnemyPost post in EnemyCommanders.Of(state).Posts)
                    if ((about == null || post.SideId == about) && EnemyCommanders.PersonOf(state, post) is CommanderPerson p)
                        people.Add((p, post.Title, post.MoverId));
            }
            else if (state.Command != null && about == state.PlayerSideId)
                foreach (CommandNode node in state.Command.Nodes)
                    if (Commanders.PersonOf(state, node) is CommanderPerson p)
                        people.Add((p, node.Commander, node.Level == CommandLevel.TaskForce ? node.MoverId : 0));
            return people;
        }

        // ((R2) The "?" a dossier shows: his real number of traits less every trait listed, true or claimed, never below 0, so a claim's
        // truth never shows in the count.)
        public static int UnknownTraits(CommanderPerson person, Dossier dossier) =>
            person == null ? 0 : dossier?.DisplayUnknown ?? Math.Max(0, person.Traits.Count() - (dossier?.Traits.Count ?? 0));

        // A person `knower` may hold a dossier on, by id: the enemy's for the player's side, the player's for an AI side.
        public static CommanderPerson PersonFor(CampaignState state, string knower, int personId) =>
            state.IsPlayerSide(knower) ? EnemyCommanders.Of(state).Staff.Person(personId) : Commanders.StaffOf(state)?.Person(personId);

        // Met: his name known from the first time; (his post and rank as this evidence tells them (`post`: a report's claim; else his
        // post now), kept in the dossier and shown from there, never read live from the person).
        public static void Meet(CampaignState state, string knower, CommanderPerson person, string how, string post = null)
        {
            if (person == null || knower == null)
                return;
            Dossier dossier = (state.IntelReports ??= new ReportBook()).Of(knower).DossierOf(person.Id);
            string seenPost = post ?? person.Post, rank = Commanders.RankName(state, person);
            if (dossier.Post != seenPost || dossier.Rank != rank)
            {
                dossier.Post = seenPost;
                dossier.Rank = rank;
                state.IntelReports.Revision++;
            }
            // ((Rework P: known faces come back, names return) His post learnt now (Dossier.PostAt); the panel told when that makes him
            // the last man met at a post another dossier also names.)
            if (dossier.Met && dossier.LearntAt < state.Now)
                foreach (Dossier other in state.IntelReports.Of(knower).Dossiers.Values)
                    if (other != dossier && other.Met && other.Post == seenPost && other.LearntAt >= dossier.LearntAt)
                    {
                        state.IntelReports.Revision++;
                        break;
                    }
            dossier.PostAt = state.Now;
            // (The group of his real post: the contacts list matches a renamed group by it. ((S2) A report's claimed
            // post names no group: it keeps the one he was met at, so a renamed group he met does not lose its commander's name; IntelBoard still
            // names him there only while his real post is at that group.))
            if (post == null)
                dossier.PostMoverId = state.IsPlayerSide(knower) && EnemyCommanders.Of(state).PostOf(person) is EnemyPost real && real.Kind == EnemyPost.TaskForceKind
                    ? real.MoverId : 0;
            if (dossier.Met)
                return;
            dossier.MetAt = state.Now;
            dossier.MetHow = how;
            state.IntelReports.Revision++;
        }

        // A trait learnt (once; a true one confirmed by a battle or a capture keeps the better source). False: a low-grade report's claim.
        public static void Learn(CampaignState state, string knower, CommanderPerson person, string trait, string source, string grade, bool isTrue)
        {
            if (person == null || trait == null)
                return;
            Dossier dossier = (state.IntelReports ??= new ReportBook()).Of(knower).DossierOf(person.Id);
            DossierTrait known = dossier.Traits.FirstOrDefault(t => t.Trait == trait);
            if (known != null)
            {
                if (isTrue && known.Source == "report" && source != "report")
                {
                    known.Source = source;
                    known.Grade = grade;
                    known.True = true;
                }
                return;
            }
            dossier.Traits.Add(new DossierTrait { Trait = trait, Source = source, Grade = grade, At = state.Now, True = isTrue });
            state.IntelReports.Revision++;
        }

        // Up to `count` of his true traits not yet known, learnt from `source`, picked by `key`'s seeded order. Returns how many.
        public static int RevealUnknown(CampaignState state, string knower, CommanderPerson person, int count, string source, string key)
        {
            if (person == null)
                return 0;
            Dossier dossier = (state.IntelReports ??= new ReportBook()).Of(knower).DossierOf(person.Id);
            List<string> open = person.Traits.Where(t => !dossier.Knows(t)).OrderBy(t => Commanders.Roll($"{key}/{t}")).ToList();
            int n = 0;
            foreach (string trait in open.Take(count))
            {
                Learn(state, knower, person, trait, source, null, true);
                n++;
            }
            return n;
        }

        // ((A captured officer is a strong source: he reveals several traits) His captors meet him and learn CaptureReveals of his traits.
        public static void Captured(CampaignState state, string captor, CommanderPerson person)
        {
            if (captor == null || person == null)
                return;
            Meet(state, captor, person, "captured");
            RevealUnknown(state, captor, person, CaptureReveals, "captured", $"intel/captured/{person.Id}/{captor}");
        }

        // (The hourly look) An enemy group with a commander, held identified by `knower`'s contacts: its commander met.
        private void MeetByContacts(string knower)
        {
            SideIntel intel = _state.IntelOf(knower);
            if (intel.Contacts.Count == 0)
                return;
            if (_state.IsPlayerSide(knower))
            {
                foreach (EnemyPost post in EnemyCommanders.Of(_state).Posts)
                    if (post.Kind == EnemyPost.TaskForceKind && intel.Contacts.TryGetValue(post.MoverId, out Contact c) && c.Identified
                        && (_state.Command?.HumanOnly != true || ContactMarkers.Holds(intel, c, _state.Now))
                        && EnemyCommanders.PersonOf(_state, post) is CommanderPerson p)
                        Meet(_state, knower, p, "contact");
            }
            else if (_state.Command != null)
                foreach (CommandNode node in _state.Command.Nodes)
                    if (node.Level == CommandLevel.TaskForce && intel.Contacts.TryGetValue(node.MoverId, out Contact c) && c.Identified
                        && Commanders.PersonOf(_state, node) is CommanderPerson p)
                        Meet(_state, knower, p, "contact");
        }

        // ((Battles against his forces, a chance per battle) A battle applied (Sim/EnemyCommanders.AfterBattle): for each side, the
        // other side's commanders whose forces fought in it met, and a trait of each learnt at their chance (a group's GroupReveal, the battle's
        // sector's SectorReveal, that sector's fleet's FleetReveal), seeded by the battle.
        public static void BattleEvidence(CampaignState state, BattlePlan plan)
        {
            if (plan?.Engagement == null || state.PlayerSideId == null)
                return;
            string player = state.PlayerSideId;
            int engagement = plan.Engagement.Id;
            string seed = SeedOf(state);
            void Evidence(string knower, CommanderPerson person, double chance)
            {
                if (person == null || knower == null)
                    return;
                Meet(state, knower, person, "battle");
                if (Commanders.Roll($"intel/{seed}/battle/{engagement}/{knower}/{person.Id}") < chance)
                    RevealUnknown(state, knower, person, 1, "battle", $"intel/{seed}/battle/{engagement}/{knower}/{person.Id}/pick");
            }
            var seen = new HashSet<int>();
            string enemy = null;
            foreach (BattleUnit unit in plan.Units)
            {
                if (unit.TaskForce == null || !seen.Add(unit.TaskForce.Id))
                    continue;
                if (unit.SideId == player)
                    continue;
                enemy ??= unit.SideId;
                // (The player's side learns of the AI group's commander.)
                Evidence(player, EnemyCommanders.OfGroup(state, unit.TaskForce.Id), GroupReveal);
            }
            enemy ??= plan.Engagement.EnemySideId;
            // (The battle's sector, and its fleet, on the AI side.)
            if (enemy != null && state.Sectors?.SectorAt(plan.Engagement.Point) is string sectorId)
            {
                EnemyCommand command = EnemyCommanders.Of(state);
                EnemyPost sector = command.Post($"{EnemyPost.SectorKind}:{enemy}:{sectorId}");
                Evidence(player, EnemyCommanders.PersonOf(state, sector), SectorReveal);
                if (sector?.FleetId != null)
                    Evidence(player, EnemyCommanders.PersonOf(state, command.Post($"{EnemyPost.FleetKind}:{sector.FleetId}")), FleetReveal);
            }
            // (The AI side learns of the player's: data now, unused until package P.)
            if (enemy != null && state.Command != null)
                foreach (BattleUnit unit in plan.Units)
                    if (unit.SideId == player && unit.TaskForce != null && seen.Add(-unit.TaskForce.Id))
                        Evidence(enemy, Commanders.PersonOf(state, state.Command.NodeOf(unit.TaskForce.Id)), GroupReveal);
        }
    }
}
