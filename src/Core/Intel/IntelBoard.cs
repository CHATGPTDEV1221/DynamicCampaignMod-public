using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Intel
{
    // (Rework O6: the INTEL window is one game window with four tabs) What the INTELLIGENCE window
    // shows, pure and strictly FOG-SAFE: built only from what the player's side knows (its contacts and datums as last seen, its graded reports
    // as written, the satellites' timetable, the enemy commanders it has met with their dossiers, the enemy bases as last seen). Never a live
    // enemy position, never an unmet commander's name, never a report's truth (IntelReport.Wrong, Guess, MoverId) nor a dossier claim's truth
    // (DossierTrait.True). The view (UI/Intel/IntelWindowViewModel) syncs these lines into its rows in place (RowSync), and builds them again
    // only on the revision counters (Detection.Revision, ReportBook.Revision, SatelliteWatch.Revision) or a contact's next age change (Stamp).
    internal static class IntelBoard
    {
        // --- Shared ------------------------------------------------------------------------------------------------------------------------

        // (Ids such as "C-12", "D-3", "E-1", "S-1", "R-9") Numbers handed out per key in order of first sight, a key gone from the
        // board losing its number: one seen again later gets a new one (so a datum's number never tells that it is the group of an earlier one).
        internal sealed class Numbers
        {
            private readonly Dictionary<string, int> _given = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _next = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
            private readonly List<string> _gone = new List<string>();

            // Starts a sync: every key not asked for again before Done loses its number.
            public void Begin() => _seen.Clear();

            public int Of(string prefix, string key)
            {
                string full = prefix + "/" + key;
                _seen.Add(full);
                if (_given.TryGetValue(full, out int n))
                    return n;
                _next.TryGetValue(prefix, out int last);
                _given[full] = ++last;
                _next[prefix] = last;
                return last;
            }

            public void Done()
            {
                _gone.Clear();
                foreach (string key in _given.Keys)
                    if (!_seen.Contains(key))
                        _gone.Add(key);
                foreach (string key in _gone)
                    _given.Remove(key);
            }
        }

        // A NATO grade's colour band: 0 green for A-B with 1-2, 1 sand for C1-3 (and A3, B3), 2 grey-red for the rest.
        public static int GradeBand(int reliability, int credibility) =>
            reliability <= 1 && credibility <= 2 ? 0 : reliability <= 2 && credibility <= 3 ? 1 : 2;

        public static int GradeBand(string grade) =>
            grade == null || grade.Length < 2 ? 2 : GradeBand(grade[0] - 'A', grade[1] - '0');

        // ('Unverified' for D-F or credibility 4-6.) A low grade, shown dashed, grey and italic with its stamp.
        public static bool Unverified(int reliability, int credibility) => reliability >= 3 || credibility >= 4;

        public static bool Unverified(string grade) => grade == null || grade.Length < 2 || Unverified(grade[0] - 'A', grade[1] - '0');

        public static readonly string[] ReliabilityWords = { "Completely reliable", "Usually reliable", "Fairly reliable", "Not usually reliable", "Unreliable", "Cannot be judged" };
        public static readonly string[] CredibilityWords = { "Confirmed", "Probably true", "Possibly true", "Doubtful", "Improbable", "Cannot be judged" };

        // "148°".
        public static string Degrees(double bearing) => ((int)Math.Round((bearing % 360 + 360) % 360) % 360).ToString("000", CultureInfo.InvariantCulture) + "°";

        // "radar, USS Leahy" -> ("radar", "USS Leahy").
        public static (string Head, string Tail) SplitSource(string source)
        {
            if (string.IsNullOrEmpty(source))
                return ("unknown", "");
            int comma = source.IndexOf(", ", StringComparison.Ordinal);
            return comma < 0 ? (source, "") : (source.Substring(0, comma), source.Substring(comma + 2));
        }

        // Our groups at sea (the player's side: known to it), for "nearest of ours" and the passes over us.
        public static List<TaskForce> OurGroups(CampaignState state) =>
            state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.AtSea && t.Ships.Count > 0).ToList();

        // --- CONTACTS ----------------------------------------------------------------------------------------------------------------------

        internal sealed class ContactLine
        {
            // Kept by (never shown: the map's own group id).
            public string Key;
            public int MoverId;
            public string Label;
            public ContactKind Kind;
            public bool Convoy, Identified, InSight, Unconfirmed, TrackKnown;
            public string Name, What, Units, Nation, Seen, SeenLong, SourceHead, SourceTail, Track, Nearest, NearestGroup, Where, Commander, CommanderNote;
            public AgeStep Step;
            public double Opacity, NearestNm, Hours;
            public DateTime LastSeen;
            public GeoPoint At;
            public GeoPoint? ReckonTo;
            // The units identified (their unit files, for their pictures and the unit reference); empty while unidentified.
            public readonly List<string> Inis = new List<string>();
            // The commander's person, met by us (0: not known).
            public int CommanderId;
            // (Units counted beyond the ones identified: "N more · not identified".)
            public int Unidentified;
        }

        // Every contact the player's map shows (ContactMarkers.Enemies: a group held as a datum or a lapsed air contact left out), each as last
        // seen: its name once identified, what it looks like, its units as counted, its age step and badge, what saw it, its track, the nearest
        // group of ours to where it was seen, where its track would have it now (the map's arrow), its commander if met. Firm first, by age.
        public static List<ContactLine> Contacts(CampaignSim sim, Numbers numbers = null)
        {
            CampaignState state = sim.State;
            DateTime now = state.Now;
            bool fog = state.Definition.fogOfWar;
            List<TaskForce> ours = OurGroups(state);
            var lines = new List<ContactLine>();
            foreach (var (group, contact) in ContactMarkers.Enemies(state))
            {
                // ((MF2) Kept by its group and its track's serial: a track lost and picked up again is a new row with a new number.)
                var line = new ContactLine { Key = contact == null ? group.Id.ToString(CultureInfo.InvariantCulture) : $"{group.Id}/{contact.Track}", MoverId = group.Id };
                if (contact == null)
                {
                    // (The fog off: the group as it is, all of it known.)
                    line.Kind = group is Flight ? ContactKind.Air : sim.Detection.KindOf(group);
                    line.Identified = true;
                    line.InSight = true;
                    line.Name = group.Name;
                    line.Nation = group.Nation;
                    line.At = group.Position;
                    line.LastSeen = now;
                    line.Convoy = ContactMarkers.IsConvoy(state, group);
                    line.Inis.AddRange(ContactMarkers.UnitsOf(state, group));
                    line.Step = AgeStep.Fresh;
                    line.Seen = line.SeenLong = "in sight";
                    line.Opacity = 1;
                    line.SourceHead = "fog of war off";
                    line.SourceTail = "";
                    line.TrackKnown = false;
                    line.Track = "as it is";
                    line.Units = line.Inis.Count.ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    line.Kind = contact.Kind;
                    line.Identified = contact.Identified;
                    line.Name = ContactMarkers.NameOf(state, group);
                    line.Nation = contact.Identified ? contact.Nation : null;
                    line.At = contact.Position;
                    line.LastSeen = contact.LastSeen;
                    line.Convoy = ContactMarkers.IsConvoy(state, group);
                    if (contact.Identified)
                        line.Inis.AddRange(contact.Units);
                    line.Hours = ContactAge.Hours(contact, now);
                    line.InSight = ContactAge.InSight(contact, now);
                    line.Step = ContactAge.StepOf(contact, now);
                    line.Opacity = ContactAge.Opacity(line.Step);
                    line.Unconfirmed = !line.InSight && ContactAge.Unconfirmed(contact, now);
                    line.Seen = line.InSight ? "in sight" : ContactAge.Badge(contact, now);
                    line.SeenLong = line.InSight ? "in sight" : $"{ContactAge.Badge(contact, now)} ago, {TimeText.At(contact.LastSeen, now)}";
                    (line.SourceHead, line.SourceTail) = SplitSource(contact.Source);
                    int count = Math.Max(contact.Count, contact.Identified ? contact.Units.Count : 0);
                    line.Units = count <= 0 ? "?" : contact.Identified ? count.ToString(CultureInfo.InvariantCulture) : $"~{count}";
                    line.Unidentified = contact.Identified ? Math.Max(0, contact.Count - contact.Units.Count) : 0;
                    if (contact.Stopped)
                    {
                        line.TrackKnown = true;
                        line.Track = "stopped";
                    }
                    else if (contact.CourseDeg is double course && contact.SpeedKnots > 0)
                    {
                        line.TrackKnown = true;
                        line.Track = $"{Degrees(course)} · {contact.SpeedKnots:0} kn";
                    }
                    else
                        line.Track = "unknown · no track";
                    if (ContactAge.Reckoned(contact, now, sim.Nav, out GeoPoint to))
                        line.ReckonTo = to;
                }
                line.What = What(sim, line, contact);
                line.Where = sim.Battles.Where(line.At);
                // The nearest group of ours to where it was seen.
                double best = double.MaxValue;
                foreach (TaskForce t in ours)
                {
                    double d = GeoPoint.DistanceNm(t.Position, line.At);
                    if (d < best)
                    {
                        best = d;
                        line.NearestGroup = t.Name;
                    }
                }
                line.NearestNm = best;
                line.Nearest = line.NearestGroup == null ? "none at sea" : $"{best:0} nm";
                // Its commander, only once met: otherwise "not known", the same whether the group has a named one or not.
                // ((Rework P, T7: one story in the panel) Met AT THIS POST, as the order of battle's line for the same
                // group has it (Orbat's Commander: his dossier's post is the group's name as we hold it, TaskForceLine's title): a known face
                // back with a new group is named here only once the order of battle names him there.)
                EnemyPost post = EnemyCommanders.Of(state).PostOfGroup(group.Id);
                CommanderPerson person = EnemyCommanders.PersonOf(state, post);
                Dossier dossier = person != null && state.IntelReports != null && state.IntelReports.Of(state.PlayerSideId).Dossiers.TryGetValue(person.Id, out Dossier d0) ? d0 : null;
                string title = !state.Definition.fogOfWar ? post?.Title : contact?.Name ?? "task force";
                // ((The player's side) Or met at this very group under another name (renamed while it kept its id, or identified
                // under another: Dossier.PostMoverId); a known face back with a NEW group still waits for the order of battle.)
                bool atThisGroup = dossier != null && dossier.PostMoverId != 0 && dossier.PostMoverId == group.Id && post?.MoverId == group.Id;
                if (person != null && dossier != null && dossier.Met && (contact == null || contact.Identified) && (dossier.Post == title || atThisGroup))
                {
                    line.CommanderId = person.Id;
                    line.Commander = $"{ShortRank(dossier.Rank)} {person.Name}".Trim();
                    int unknown = IntelReports.UnknownTraits(person, dossier);
                    var known = dossier.Traits.Select(t => TraitName(state, t.Trait).ToLowerInvariant()).ToList();
                    line.CommanderNote = (known.Count > 0 ? string.Join(", ", known) : "no trait known") + (unknown > 0 ? $", {unknown} unknown" : "");
                }
                else
                {
                    line.Commander = "not known";
                    line.CommanderNote = "";
                }
                if (numbers != null)
                    line.Label = $"C-{numbers.Of("C", line.Key)}";
                lines.Add(line);
            }
            return lines.OrderBy(l => l.InSight ? 0 : 1).ThenBy(l => l.Hours).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
        }

        // What a contact looks like as known: identified, its leading unit's class and its count; else its kind and a rough count.
        private static string What(CampaignSim sim, ContactLine line, Contact contact)
        {
            int n = line.Inis.Count;
            string lead = n > 0 ? sim.Catalog?.DisplayName(line.Inis[0]) ?? line.Inis[0] : null;
            if (line.Kind == ContactKind.Air)
                return line.Identified && lead != null ? $"{lead} · {n} aircraft" : $"aircraft · {line.Units} · unidentified";
            if (line.Kind == ContactKind.Submarine)
                return line.Identified && lead != null ? $"{lead} · identified" : "submarine · unidentified";
            if (line.Convoy)
                return $"convoy · {line.Units} ships";
            if (!line.Identified || lead == null)
                return $"surface · {line.Units} ships · unidentified";
            return n == 1 ? $"{lead} · alone" : $"{lead} and {n - 1} more · identified";
        }

        internal sealed class DatumLine
        {
            public string Key, Label, Name, SensorHead, SensorTail, Bearing, Band, Seen;
            public DatumKind Kind;
            public bool Cone;
            public AgeStep Step;
            public double Opacity, Hours;
            public GeoPoint At, From;
        }

        // The datums as the map draws them (ContactMarkers.Datums), but the reports' areas (the REPORTS tab's): no exact position, no identity,
        // the sensor and its bearing, the band it lies in (a radar's horizon to its reach; ESM and a shooter's bearing: no range).
        public static List<DatumLine> Datums(CampaignState state, Numbers numbers = null, List<Contact> scratch = null)
        {
            DateTime now = state.Now;
            var lines = new List<DatumLine>();
            foreach (Contact d in ContactMarkers.Datums(state, scratch ?? new List<Contact>()))
            {
                if (d.DatumOf == DatumKind.Report)
                    continue;
                var apex = ContactMarkers.DatumApex(state, d);
                var line = new DatumLine { Kind = d.DatumOf, From = apex,
                    At = d.IsCircle ? apex : apex.Equals(d.DatumFrom) ? d.Position : ContactMarkers.DatumLabel(d, apex),
                    Cone = d.DatumOf == DatumKind.Radar };
                // (Kept by what made it and the slot it holds in the side's picture: never shown.)
                // ((MF2-3) By its track's serial too (a datum dropped and set again is a new one), a reveal by its launch time as well
                // (two salvos of one shooter, two numbers).)
                bool reveal = d.DatumOf == DatumKind.LaunchPoint || d.DatumOf == DatumKind.ShooterBearing;
                line.Key = $"{(int)d.DatumOf}/{d.MoverId}/{d.Track}" + (reveal ? $"/{d.FixTime.Ticks}" : "");
                string prefix = d.DatumOf == DatumKind.Radar ? "D" : d.DatumOf == DatumKind.Esm ? "E" : "S";
                line.Label = numbers != null ? $"{prefix}-{numbers.Of(prefix, line.Key)}" : prefix;
                line.Name = d.DatumOf switch
                {
                    DatumKind.Esm => "ESM · unknown emitter",
                    DatumKind.LaunchPoint => "Missile launch point",
                    DatumKind.ShooterBearing => "Shooter's bearing",
                    _ => d.Kind == ContactKind.Air ? "Air datum" : "Surface datum",
                };
                (line.SensorHead, line.SensorTail) = SplitSource(d.Source);
                line.Bearing = d.IsCircle ? "all round" : $"{Degrees(d.DatumBearingDeg)} ±{d.DatumHalfAngleDeg:0}°";
                line.Band = d.IsCircle ? $"within {d.DatumOuterNm:0} nm" : d.DatumInnerNm > 0 ? $"{d.DatumInnerNm:0}-{d.DatumOuterNm:0} nm" : $"no range · out to {d.DatumOuterNm:0} nm";
                line.Hours = Math.Max(0, (now - d.LastSeen).TotalHours);
                line.Step = d.DatumOf == DatumKind.Radar || d.DatumOf == DatumKind.Esm ? (line.Hours < ContactAge.InSightHours ? AgeStep.Fresh : ContactAge.StepOf(d.Kind, line.Hours))
                    : line.Hours < Reveals.KeepHours / 3 ? AgeStep.Fresh : line.Hours < Reveals.KeepHours * 2 / 3 ? AgeStep.Stale : AgeStep.Old;
                line.Opacity = ContactAge.Opacity(line.Step);
                line.Seen = line.Hours < ContactAge.InSightHours ? "now" : ContactAge.Badge(ContactAge.Bucket(line.Hours));
                lines.Add(line);
            }
            return lines.OrderBy(l => l.Kind == DatumKind.Radar ? 0 : l.Kind == DatumKind.Esm ? 1 : 2).ThenBy(l => l.Hours).ToList();
        }

        // When the CONTACTS tab's ages next change (the soonest contact's next badge edge; MaxValue: none): the tab is built again then.
        public static DateTime NextAgeChange(CampaignState state)
        {
            DateTime next = DateTime.MaxValue, now = state.Now;
            if (!state.Definition.fogOfWar)
                return next;
            SideIntel intel = state.IntelOf(state.PlayerSideId);
            foreach (Contact c in intel.Contacts.Values)
            {
                DateTime at = ContactAge.NextChange(c, now);
                if (at < next)
                    next = at;
            }
            foreach (Contact d in intel.Datums.Values)
            {
                DateTime at = ContactAge.NextChange(d, now);
                if (at < next)
                    next = at;
            }
            return next;
        }

        // --- REPORTS -----------------------------------------------------------------------------------------------------------------------

        internal sealed class ReportLine
        {
            public string Key, Grade, When, Day, KindName, SourceName, Text, AreaLabel, AreaName;
            // Band: the grade's colour band (GradeBand); Level: the NATO band, the worse of the letter and the number (IntelReport.Band: A1-B2
            // 0-1, C3 2, D4-F6 3-5), what the "grade at least" floor filters on.
            public int Reliability, Credibility, Band, Level, PersonId, Id;
            public bool Unverified, Prisoner, HasArea;
            public ReportKind Kind;
            public DateTime At;
            public GeoPoint? Area;
            public double AreaNm;
            public string BaseId;
            // ((Front AI FA7) A land offensive's: what it told of, the place, its arrow's strength now (0: gone).)
            public LandPlanKind LandPlan;
            public string Place, PlotKey;
            public double ArrowOpacity;
            // ((Rework P7, package U) A warning's (IntelReport.Warning): a peak's sea area, a landing's port or beach. Its
            // card carries the red WARNING tag, the Show panel's "Warnings" tick governs it.)
            public WarningKind Warning;
        }

        // ((Rework P7, package U) A warning's kind tag: "Enemy activity" for a peak, "Landing" for a landing; any other report's its kind.)
        public static string KindName(ReportKind kind, WarningKind warning) =>
            warning == WarningKind.Peak ? "Enemy activity" : warning == WarningKind.Landing ? "Landing" : KindName(kind);

        // (View 1) A sea area's name as the card's area column and the footer read it: without its own "the" ("Norwegian Sea").
        public static string SeaArea(string place) =>
            place == null ? "a sea area" : place.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? place.Substring(4) : place;

        // (View 1) The REPORTS paper's footer for a peak's warning, and the note under it.
        public const string PeakNote = "A warning names a sea area; it draws no circle and points at no group.";

        public static string PeakFooter(ReportLine line) => $"On the map: the {SeaArea(line.Place)}, graded {line.Grade}";

        // ((REPORTS get unread markers and 'Mark all read') The player's reports not yet seen: those after SideReports.ReadThrough (an
        // older save's or a new campaign's -1 taken as "all read so far" the first time it is asked).
        public static int ReadThrough(CampaignState state)
        {
            if (state.IntelReports == null || state.PlayerSideId == null)
                return 0;
            SideReports ours = state.IntelReports.Of(state.PlayerSideId);
            if (ours.ReadThrough < 0)
                ours.ReadThrough = LastId(ours);
            return ours.ReadThrough;
        }

        public static int Unread(CampaignState state)
        {
            int through = ReadThrough(state), n = 0;
            if (state.IntelReports == null || state.PlayerSideId == null)
                return 0;
            List<IntelReport> reports = state.IntelReports.Of(state.PlayerSideId).Reports;
            for (int i = reports.Count - 1; i >= 0 && reports[i].Id > through; i--)
                n++;
            return n;
        }

        // Every report so far seen (the REPORTS tab shown, or Mark all read).
        public static void MarkRead(CampaignState state)
        {
            if (state.IntelReports == null || state.PlayerSideId == null)
                return;
            SideReports ours = state.IntelReports.Of(state.PlayerSideId);
            ours.ReadThrough = LastId(ours);
        }

        private static int LastId(SideReports side) => side.Reports.Count > 0 ? side.Reports[side.Reports.Count - 1].Id : 0;

        public static string KindName(ReportKind kind) => kind switch
        {
            ReportKind.BaseActivity => "Port activity",
            ReportKind.Intention => "Intentions",
            ReportKind.Dossier => "Commander fact",
            ReportKind.LandOffensive => "Land offensive",
            _ => "Group at sea",
        };

        // The player's reports, newest first, as written: the grade, the kind, the source, the text, the area (with its number, "R-9") and the
        // commander a dossier fact is about. NOTHING of what the report was really about (Wrong, Guess, MoverId) is read.
        public static List<ReportLine> Reports(CampaignState state, Numbers numbers = null)
        {
            var lines = new List<ReportLine>();
            if (state.IntelReports == null || state.PlayerSideId == null)
                return lines;
            List<IntelReport> reports = state.IntelReports.Of(state.PlayerSideId).Reports;
            for (int i = reports.Count - 1; i >= 0; i--)
            {
                IntelReport r = reports[i];
                var line = new ReportLine
                {
                    Key = r.Id.ToString(CultureInfo.InvariantCulture), Id = r.Id, Grade = r.Grade, Reliability = r.Reliability, Credibility = r.Credibility,
                    Band = GradeBand(r.Reliability, r.Credibility), Level = r.Band, Unverified = Unverified(r.Reliability, r.Credibility), Kind = r.Kind, KindName = KindName(r.Kind, r.Warning),
                    Warning = r.Warning,
                    At = r.At, When = TimeText.Clock(r.At), Day = r.At.ToString("d MMMM", CultureInfo.InvariantCulture).ToUpperInvariant(), Text = r.Text,
                    Prisoner = r.Source == "Interrogation", SourceName = SourceName(r.Source), Area = r.Area, AreaNm = r.AreaNm,
                    PersonId = r.Kind == ReportKind.Dossier ? r.PersonId : 0, BaseId = r.BaseId,
                };
                line.HasArea = r.Area.HasValue;
                if (r.Kind == ReportKind.LandOffensive)
                {
                    // ((Front AI FA7) Its arrow's state, never the plan's: Intel/LandPlans.)
                    line.LandPlan = r.LandPlan;
                    line.Place = r.Place;
                    line.PlotKey = r.PlotKey;
                    line.AreaLabel = LandPlans.RowLabel(state, r);
                    line.ArrowOpacity = LandPlans.RowOpacity(state, r);
                }
                else if (r.Warning == WarningKind.Peak)
                {
                    // ((Rework P7, package U) A peak's warning names a sea area: its area column the area, no circle.)
                    line.Place = r.Place;
                    line.AreaLabel = SeaArea(r.Place);
                }
                else if (r.Area.HasValue)
                {
                    if (r.Warning == WarningKind.Landing)
                        line.Place = r.Place;
                    if (r.AreaNm > 0)
                    {
                        line.AreaName = numbers != null ? $"R-{numbers.Of("R", line.Key)}" : "R";
                        line.AreaLabel = $"area {line.AreaName} · {r.AreaNm:0} nm";
                    }
                    else
                        line.AreaLabel = r.BaseId != null && state.Definition.Base(r.BaseId) is BaseDefinition b ? $"base · {b.name}" : "place";
                }
                lines.Add(line);
            }
            return lines;
        }

        public static string SourceName(string source) => source switch
        {
            "SIGINT" => "SIGINT · signals intercept",
            "HUMINT" => "HUMINT · agent report",
            "Interrogation" => "PRISONERS · search and rescue",
            null => "unknown source",
            _ => source,
        };

        // (The selected report as the naval message on the game's paper.) A report laid out as the campaign's message traffic
        // (NavalMessage): FM the player side's headquarters' intelligence officer, TO all task group commanders, the evaluation paragraph from
        // its grade, the report itself, the area plotted. Its text only: never whether it is right.
        internal sealed class Message
        {
            public string Department, Banner, Precedence, PrecedenceLine, Routing, From, To, Info, Subject, Classification, Number, Sender, Stamp, Footer;
            public readonly List<string> Paragraphs = new List<string>();
        }

        // ((Rework P7, package U) The paper's paragraph 2 names the source once: "SIGINT · SIGNALS
        // INTERCEPT: ENEMY FORCES ARE MASSING ...". A report's text that opens with its source's own words ("Signals intercept: ...") loses them
        // there; any other text is kept whole.
        public static string WithoutSourceWords(string sourceName, string text)
        {
            text ??= "";
            int colon = text.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0 || string.IsNullOrEmpty(sourceName))
                return text;
            string words = text.Substring(0, colon).Trim();
            return sourceName.EndsWith(words, StringComparison.OrdinalIgnoreCase) ? text.Substring(colon + 2) : text;
        }

        public static Message MessageOf(CampaignState state, ReportLine report)
        {
            SideDefinition side = state.Definition.Side(state.PlayerSideId);
            string hq = !string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : $"COMMANDER, {(side?.name ?? "FLEET").ToUpperInvariant()}";
            string classification = report.Band == 0 ? NavalMessage.Secret : report.Band == 1 ? NavalMessage.Secret : NavalMessage.Confidential;
            string precedence = report.Band == 0 ? NavalMessage.Immediate : NavalMessage.Priority;
            string dtg = NavalMessage.Dtg(report.At).Replace(" ", "");
            var m = new Message
            {
                Department = "INTSUM",
                Banner = NavalMessage.Banner(classification, 4),
                Precedence = precedence,
                PrecedenceLine = NavalMessage.PrecedenceLine(precedence, dtg),
                Routing = $"INTSUM {report.At.DayOfYear:000}-{report.Key}",
                From = $"{hq} N2",
                To = "ALL TASK GROUP COMMANDERS",
                Info = !string.IsNullOrWhiteSpace(side?.command) ? side.command.ToUpperInvariant() : "ADMIRALTY",
                // ((Rework P7, package U) A peak's warning: "WARNING - ENEMY ACTIVITY, NORWEGIAN SEA".)
                Subject = report.Warning == WarningKind.Peak ? $"WARNING - ENEMY ACTIVITY, {SeaArea(report.Place).ToUpperInvariant()}" : report.Kind switch
                {
                    ReportKind.BaseActivity => "ENEMY PORT AND AIRFIELD ACTIVITY",
                    ReportKind.Intention => "ENEMY INTENTIONS",
                    ReportKind.Dossier => "ENEMY COMMANDER",
                    ReportKind.LandOffensive => LandPlans.Subject(report.LandPlan, report.Place, report.Unverified),
                    _ => "ENEMY GROUP AT SEA",
                },
                Classification = classification,
                Number = $"#{report.At:HHmm}",
                Sender = $"{hq} N2",
                Stamp = $"{report.Grade} · {ReliabilityWords[Math.Max(0, Math.Min(5, report.Reliability))].ToUpperInvariant()}",
            };
            m.Paragraphs.Add(NavalMessage.Paragraph(1, classification,
                $"Evaluation: {report.Grade}. Source {ReliabilityWords[Math.Max(0, Math.Min(5, report.Reliability))].ToLowerInvariant()}. Information {CredibilityWords[Math.Max(0, Math.Min(5, report.Credibility - 1))].ToLowerInvariant()}."));
            m.Paragraphs.Add(NavalMessage.Paragraph(2, classification, $"{report.SourceName}: {WithoutSourceWords(report.SourceName, report.Text)}"));
            if (report.Kind == ReportKind.LandOffensive)
            {
                m.Paragraphs.Add(NavalMessage.Paragraph(3, NavalMessage.Confidential, LandPlans.Plotted(report.LandPlan, report.Place, report.Unverified)));
                m.Footer = LandPlans.OnTheMapNote(report.LandPlan, report.At, report.Unverified);
                return m;
            }
            if (report.Warning == WarningKind.Peak)
            {
                m.Paragraphs.Add(NavalMessage.Paragraph(3, NavalMessage.Confidential, "The report names a sea area only. No group and no position is plotted."));
                m.Footer = PeakNote;
                return m;
            }
            if (report.HasArea && report.AreaNm > 0)
                m.Paragraphs.Add(NavalMessage.Paragraph(3, NavalMessage.Confidential, $"Area plotted as {report.AreaName}, radius {report.AreaNm:0} nm. No firm contact."));
            else if (report.HasArea)
                m.Paragraphs.Add(NavalMessage.Paragraph(3, NavalMessage.Confidential, $"Place: {report.AreaLabel}."));
            m.Footer = report.HasArea && report.AreaNm > 0
                ? $"On the map: area {report.AreaName}, graded {report.Grade}, a {report.AreaNm:0} nm circle in its grade's colour for {IntelReports.AreaHours:0} h"
                : report.Kind == ReportKind.Dossier ? "Filed in the commander's dossier (ORDER OF BATTLE)" : "Nothing plotted on the map";
            return m;
        }

        // --- SATELLITES --------------------------------------------------------------------------------------------------------------------

        internal sealed class PassLine
        {
            public string Key, Time, Until, Day, Name, KindName, Swath, Overflies, Sees, Over, OverNote, In;
            public bool Ours, Warn, Next;
            public SatelliteKind Kind;
            public DateTime At;
            public double Hours;
            public GeoPoint Label;
            public SatellitePass Pass;
            // Our groups under an enemy pass that would see them (where they are now).
            public readonly List<TaskForce> Under = new List<TaskForce>();
        }

        public static string KindName(SatelliteKind kind) => kind == SatelliteKind.Camera ? "CAMERA" : kind == SatelliteKind.Radar ? "RADAR" : "ELINT";

        // The coming passes within `hours` (the timetable: SatelliteWatch's kept list, ours and the enemy's), in time order: what each overflies
        // (the bases under its swath), what it sees, and for an enemy pass our groups under it now that it would see (an ELINT hears only those
        // radiating). ((Rework P8, package U: the EMCON advice goes) The game master always knows where his groups are, so
        // nothing here promises that EMCON Off hides a group from the enemy on the map; EMCON stays a control, it matters inside a battle.)
        public static List<PassLine> Passes(CampaignSim sim, double hours = 24)
        {
            SatelliteWatch watch = sim.Satellites;
            var passes = new List<SatellitePass>();
            if (watch != null)
                for (int i = 0; i < watch.Count; i++)
                    passes.Add(watch[i]);
            passes.Sort((a, b) => a.Time.CompareTo(b.Time));
            return Passes(sim, passes, hours);
        }

        // The same from given passes (in time order: the tests' own).
        public static List<PassLine> Passes(CampaignSim sim, IReadOnlyList<SatellitePass> passes, double hours = 24)
        {
            CampaignState state = sim.State;
            var lines = new List<PassLine>();
            if (!state.Definition.fogOfWar)
                return lines;
            DateTime now = state.Now, until = now.AddHours(hours);
            List<TaskForce> ours = OurGroups(state);
            bool firstOurs = true;
            foreach (SatellitePass p in passes)
            {
                if (p.End < now || p.Time > until)
                    continue;
                var line = new PassLine
                {
                    Pass = p, Key = $"{p.Satellite.Id}/{p.Time.Ticks}", Ours = p.Player, Kind = p.Satellite.Kind, KindName = KindName(p.Satellite.Kind),
                    Name = p.Name, At = p.Time, Time = TimeText.Clock(p.Time), Until = p.End.ToString("HH:mm", CultureInfo.InvariantCulture),
                    Day = p.Time.Date > now.Date ? p.Time.ToString("d MMM", CultureInfo.InvariantCulture) : "", Swath = $"{p.Satellite.SwathNm:0} nm",
                    Hours = (p.Time - now).TotalHours, Label = p.Label,
                };
                line.In = line.Hours < 1 ? $"in {Math.Max(1, (int)Math.Round(line.Hours * 60))} min" : $"in {TimeText.Span(line.Hours)}";
                var places = new List<string>();
                foreach (BaseDefinition b in state.Definition.bases)
                    if (places.Count < 3 && b.kind != BaseKind.AirBase && p.Covers(state.Position(b)))
                        places.Add(b.name);
                line.Overflies = places.Count > 0 ? string.Join(" · ", places) : "open sea";
                line.Sees = p.Satellite.Kind switch
                {
                    SatelliteKind.Camera => "sees ships at sea under its swath, the ports and airfields it overflies; blind under heavy cloud",
                    SatelliteKind.Radar => "sees ships at sea through cloud, and ships in port",
                    _ => "hears radiating groups and radar sites",
                };
                if (!p.Player)
                {
                    // ((1.0.1) A submarine group surfaced beside its tender (Detection.Surfaced) is seen by a camera or radar
                    // satellite, as SatelliteWatch.Sees has it; never heard by an ELINT one.)
                    foreach (TaskForce t in ours)
                        if (p.Covers(t.Position) && (p.Satellite.Kind != SatelliteKind.Elint || Emcon.Radiates(state, t))
                            && (!AllSubmarines(sim, t) || p.Satellite.Kind != SatelliteKind.Elint && Detection.Surfaced(t, state.TaskForces)))
                            line.Under.Add(t);
                    line.Warn = line.Under.Count > 0;
                    line.Over = line.Warn ? string.Join(" · ", line.Under.Take(3).Select(t => t.Name)) + (line.Under.Count > 3 ? $" and {line.Under.Count - 3} more" : "") : "";
                    line.OverNote = !line.Warn ? "no group of ours under it" : p.Satellite.Kind == SatelliteKind.Elint ? "radiating groups are heard" : "EMCON does not hide from radar";
                }
                else
                {
                    line.Next = firstOurs;
                    firstOurs = false;
                    line.Over = "";
                    line.OverNote = line.Next ? $"our next pass · {line.In}" : "";
                }
                lines.Add(line);
            }
            return lines;
        }

        private static bool AllSubmarines(CampaignSim sim, TaskForce t) => sim.Catalog != null && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni));

        // --- ORDER OF BATTLE ---------------------------------------------------------------------------------------------------------------

        internal sealed class OrbatLine
        {
            public string Key, Name, Line, SideId, Kind;
            public int Depth, PersonId, TraitsKnown, TraitsAll;
            // ((Rework P8, package U) Lost: lost with his flagship, struck through with a LOST tag as a captured one is.)
            public bool Met, Captured, Lost, HasContact, Rest;
            public AgeStep Step;
            public double Opacity = 1;
            public GeoPoint? At;
        }

        // The enemy's commands as known, built from OUR knowledge only: each enemy side's fleets and their sectors (the campaign's public order
        // of battle), each with the commander we met there (the one now if met, else the last we met at that post, as his dossier learnt it;
        // "commander unknown" else); under each sector the task forces we hold identified there (where we last saw them), their commander only
        // if met; then every other commander we have met, under "Other commanders met" with the post as his dossier learnt it (never whether
        // his group still exists: a dossier outlives what we know of his group). A commander we captured is struck through, CAPTURED; ((Rework P8,
        // package U) one lost with his flagship struck through, LOST). The bars:
        // the traits known of all he has (the "?" count is his real one).
        // ((One tab per enemy side) `sideId`: that enemy side's lines only (null: every side's).)
        public static List<OrbatLine> Orbat(CampaignState state, string sideId)
        {
            List<OrbatLine> all = Orbat(state);
            var lines = new List<OrbatLine>();
            foreach (OrbatLine l in all)
                if (l.SideId == sideId && l.Key != "rest")
                    lines.Add(l);
            int first = lines.FindIndex(l => l.Rest);
            if (first >= 0)
                lines.Insert(first, new OrbatLine { Key = $"rest:{sideId}", Name = "Other commanders met", Line = "where we last knew them", Kind = "group", Depth = 0, SideId = sideId });
            return lines;
        }

        public static List<OrbatLine> Orbat(CampaignState state)
        {
            var lines = new List<OrbatLine>();
            if (state.PlayerSideId == null)
                return lines;
            EnemyCommand command = EnemyCommanders.Of(state);
            SideReports ours = state.IntelReports?.Of(state.PlayerSideId);
            bool fog = state.Definition.fogOfWar;
            var shown = new HashSet<int>();
            Dossier DossierOf(CommanderPerson p) => p != null && ours != null && ours.Dossiers.TryGetValue(p.Id, out Dossier d) && d.Met ? d : null;
            void Fill(OrbatLine line, CommanderPerson who, Dossier d)
            {
                line.Met = true;
                line.PersonId = who.Id;
                line.Captured = who.Status == CommanderStatus.Captured;
                line.Lost = who.Status == CommanderStatus.Lost;
                line.Line = $"{ShortRank(d.Rank)} {who.Name}".Trim();
                line.TraitsKnown = d.Traits.Count;
                line.TraitsAll = d.Traits.Count + IntelReports.UnknownTraits(who, d);
                shown.Add(who.Id);
            }
            void Commander(OrbatLine line, CommanderPerson person, string title)
            {
                // ((MF1: never correct a wrong report) The man at the post now only if we know him AT THIS POST (his dossier's post is
                // this one); else the last man we met here, as his dossier has it: one "met" at a wrong claimed post stays there, and his real post
                // reads "commander unknown" until something tells us better.)
                Dossier d = DossierOf(person);
                CommanderPerson who = person;
                if (d != null && (d.Post != title || shown.Contains(person.Id)))
                    d = null;
                if (d == null && ours != null && title != null)
                {
                    // ((Rework P: no dead man at a returned name; names return, so a new "Minsk Group" must not show the man who went
                    // down with the first) Never one lost with his flagship or captured: he is listed with the others met, where we last knew him.)
                    Dossier last = null;
                    foreach (Dossier x in ours.Dossiers.Values)
                        if (x.Met && x.Post == title && !shown.Contains(x.PersonId) && (last == null || x.LearntAt > last.LearntAt) && !Gone(command, x.PersonId))
                            last = x;
                    if (last != null && command.Staff.Person(last.PersonId) is CommanderPerson p)
                    {
                        d = last;
                        who = p;
                    }
                }
                if (d == null || who == null)
                {
                    line.Line = "commander unknown";
                    return;
                }
                Fill(line, who, d);
            }
            // (The task forces we hold identified, by the sector where we last saw them; with the fog off every one.)
            var seen = new List<(EnemyPost Post, Contact Contact)>();
            foreach (EnemyPost post in command.Posts)
            {
                if (post.Kind != EnemyPost.TaskForceKind)
                    continue;
                Contact contact = fog ? ContactMarkers.PlayerContact(state, post.MoverId) : null;
                if (!fog || contact != null && contact.Identified && !ContactMarkers.Lapsed(state, contact))
                    seen.Add((post, contact));
            }
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (side.id == state.PlayerSideId)
                    continue;
                foreach (EnemyPost fleet in command.Posts.Where(p => p.SideId == side.id && p.Kind == EnemyPost.FleetKind))
                {
                    var fl = new OrbatLine { Key = fleet.Key, Name = fleet.Title, SideId = side.id, Kind = fleet.Kind, Depth = 0 };
                    Commander(fl, EnemyCommanders.PersonOf(state, fleet), fleet.Title);
                    lines.Add(fl);
                    foreach (EnemyPost sector in command.Posts.Where(p => p.SideId == side.id && p.Kind == EnemyPost.SectorKind && p.FleetId == fleet.FleetId))
                    {
                        var sl = new OrbatLine { Key = sector.Key, Name = sector.Title, SideId = side.id, Kind = sector.Kind, Depth = 1 };
                        Commander(sl, EnemyCommanders.PersonOf(state, sector), sector.Title);
                        lines.Add(sl);
                        foreach (var k in seen.Where(k => k.Post.SideId == side.id && SectorOf(state, k.Contact, k.Post) == sector.SectorId).ToList())
                        {
                            lines.Add(TaskForceLine(state, k.Post, k.Contact, 2, Commander));
                            seen.Remove(k);
                        }
                    }
                }
            }
            // (Held identified but outside every enemy sector: with the others; then every commander met not listed yet.)
            var rest = new List<OrbatLine>();
            foreach (var k in seen)
            {
                OrbatLine tf = TaskForceLine(state, k.Post, k.Contact, 1, Commander);
                tf.Rest = true;
                rest.Add(tf);
            }
            if (ours != null)
                // ((T7) The last learnt first: Dossier.LearntAt, a known face met again counts as new.)
                foreach (Dossier d in ours.Dossiers.Values.Where(x => x.Met).OrderByDescending(x => x.LearntAt))
                    if (!shown.Contains(d.PersonId) && command.Staff.Person(d.PersonId) is CommanderPerson p)
                    {
                        var line = new OrbatLine { Key = $"met:{p.Id}", Name = d.Post ?? "post unknown", Kind = "met", Depth = 1, Rest = true, SideId = SideOfPerson(state, p) };
                        Fill(line, p, d);
                        rest.Add(line);
                    }
            if (rest.Count > 0)
            {
                lines.Add(new OrbatLine { Key = "rest", Name = "Other commanders met", Line = "where we last knew them", Kind = "group", Depth = 0 });
                lines.AddRange(rest);
            }
            return lines;
        }

        // ((Rework P) A commander lost with his flagship or captured: never shown at a post again (the order of battle's "last man met
        // at this post", a dossier's superior).
        private static bool Gone(EnemyCommand command, int personId) =>
            command.Staff.Person(personId) is CommanderPerson p && (p.Status == CommanderStatus.Lost || p.Status == CommanderStatus.Captured);

        // The enemy side a commander serves (his navy's nations against the sides' nations; else the side of his post, which never changes
        // sides; else the first enemy side).
        public static string SideOfPerson(CampaignState state, CommanderPerson person)
        {
            NavyDefinition navy = Commanders.Book(state).Navy(person.Navy);
            foreach (SideDefinition side in state.Definition.sides)
                if (!state.IsPlayerSide(side.id) && navy != null && side.nations.Any(n => navy.nations.Contains(n)))
                    return side.id;
            return EnemyCommanders.Of(state).PostOf(person)?.SideId ?? state.Definition.sides.FirstOrDefault(s => !state.IsPlayerSide(s.id))?.id;
        }

        private static OrbatLine TaskForceLine(CampaignState state, EnemyPost post, Contact contact, int depth, Action<OrbatLine, CommanderPerson, string> commander)
        {
            // (Its name as known: our identified contact's, never read live off the group; its commander only if met.)
            string name = !state.Definition.fogOfWar ? post.Title : contact?.Name ?? "task force";
            var line = new OrbatLine { Key = post.Key, Name = name, SideId = post.SideId, Kind = post.Kind, Depth = depth, HasContact = true };
            commander(line, EnemyCommanders.PersonOf(state, post), name);
            if (contact != null)
            {
                line.Step = ContactAge.StepOf(contact, state.Now);
                line.Opacity = ContactAge.Opacity(line.Step);
                line.At = contact.Position;
                int count = Math.Max(contact.Count, contact.Units.Count);
                if (count > 0)
                    line.Line += $" · {count} ship{(count == 1 ? "" : "s")}";
            }
            return line;
        }

        // The enemy sector a task force was last seen in (our contact's position on the sector map), else null.
        private static string SectorOf(CampaignState state, Contact contact, EnemyPost post)
        {
            if (contact == null || state.Sectors == null)
                return null;
            return state.Sectors.SectorAt(contact.Position);
        }

        // "R-Adm." from "Rear Admiral"; a rank as the dossier learnt it.
        public static string ShortRank(string rank)
        {
            if (string.IsNullOrEmpty(rank))
                return "";
            return rank switch
            {
                "Admiral" => "Adm.",
                "Vice Admiral" => "V-Adm.",
                "Rear Admiral" => "R-Adm.",
                "Commodore" => "Cdre.",
                "Captain" => "Capt.",
                _ => rank,
            };
        }

        // ((Rework P8, package T4) The rank of a named report's man as the warning has it for a Soviet admiral ("R-Adm.
        // Sokolov"): the English short form of his rank's place in the ladder (CommanderBook's rank keys, the posts' equivalents), whatever his
        // navy calls it; an unknown key, his navy's own short form.)
        public static string NamedRank(CampaignState state, CommanderPerson person) => (person?.RankKey ?? CommanderBook.Captain) switch
        {
            CommanderBook.Captain => "Capt.",
            CommanderBook.Flag1 => "R-Adm.",
            CommanderBook.RearAdmiral => "R-Adm.",
            CommanderBook.ViceAdmiral => "V-Adm.",
            "admiral" => "Adm.",
            _ => person == null ? "" : Commanders.RankName(state, person, shortForm: true),
        };

        public static string TraitName(CampaignState state, string trait) => Commanders.Book(state).Trait(trait)?.name ?? trait ?? "?";

        internal sealed class BasePart
        {
            public string Name, Text, Seen, Source;
            public bool Known;
            public AgeStep Step;
        }

        internal sealed class BaseLine
        {
            public string Key, Name, Kind, Holder, Invade;
            public bool Airfield, Seen;
            public GeoPoint At;
            public readonly List<BasePart> Parts = new List<BasePart>();
            public string Struck;
        }

        // The enemy's bases as last seen (Invasions.Known: each part with its own time: land units, the satellites' radar sites, ships in port,
        // aircraft), what taking it from the sea needs, a runway or depot struck by us. Counts only: the parts never tell which ships.
        // (`holder`: one enemy side's bases only, a tab per side; null: every enemy base.)
        public static List<BaseLine> Bases(CampaignSim sim, string holder = null)
        {
            CampaignState state = sim.State;
            string side = state.PlayerSideId;
            DateTime now = state.Now;
            var lines = new List<BaseLine>();
            foreach (BaseDefinition b in state.Definition.bases.Where(b => state.OwnerOf(b.id) != null && state.OwnerOf(b.id) != side && (holder == null || state.OwnerOf(b.id) == holder))
                         .OrderBy(b => b.kind).ThenBy(b => b.name, StringComparer.Ordinal))
            {
                var line = new BaseLine
                {
                    Key = b.id, Name = b.name, At = state.Position(b), Airfield = b.kind == BaseKind.AirBase,
                    Kind = (b.kind == BaseKind.NavalBase ? "naval base" : b.kind == BaseKind.AirBase ? "airfield" : "port") + (state.IsDepot(b) ? " · depot" : ""),
                    Holder = state.Definition.Side(state.OwnerOf(b.id))?.name ?? "the enemy",
                    Invade = sim.Invasions.Invadable(b, side) ? sim.Invasions.RequiredText(side, b) : "falls with its port",
                };
                BaseSighting seen = sim.Invasions.Known(side, b);
                line.Seen = seen != null;
                AgeStep Step(DateTime at) => (now - at).TotalHours < 12 ? AgeStep.Fresh : (now - at).TotalHours < 48 ? AgeStep.Stale : AgeStep.Old;
                BasePart Part(string name, DateTime? at, string text, string source)
                {
                    var part = new BasePart { Name = name, Known = at.HasValue, Source = source };
                    if (at is DateTime when)
                    {
                        part.Text = text;
                        part.Seen = $"{TimeText.Span((now - when).TotalHours)} ago · {TimeText.At(when, now)}";
                        part.Step = Step(when);
                    }
                    else
                    {
                        part.Text = "not seen";
                        part.Seen = "";
                        part.Step = AgeStep.Old;
                    }
                    return part;
                }
                if (seen == null)
                {
                    line.Parts.Add(Part("Ships in port", null, null, $"a flight of ours within {Invasions.ReconNm:0} nm, or a satellite"));
                    line.Parts.Add(Part("Aircraft", null, null, $"a flight of ours within {Invasions.ReconNm:0} nm, or a camera satellite"));
                    line.Parts.Add(Part("Land units", null, null, $"any group or flight of ours within {Invasions.LookNm:0} nm"));
                    line.Parts.Add(Part("Radar sites", null, null, "an ELINT satellite, or our forces close by"));
                }
                else
                {
                    bool shipsNewer = seen.ShipsNewer;
                    // ((Rework G8) A look the SEAL team ashore made says so: BaseSighting.ForcesBy, LandBy.)
                    line.Parts.Add(Part("Ships in port", shipsNewer ? seen.ShipsAt : seen.ForcesAt, seen.DescribeShips(), shipsNewer ? "radar satellite" : seen.ForcesBy ?? "our aircraft"));
                    line.Parts.Add(Part("Aircraft", seen.ForcesAt, seen.Aircraft == 0 ? "no aircraft" : $"{seen.Aircraft} aircraft", seen.ForcesBy ?? "our aircraft or a camera satellite"));
                    line.Parts.Add(Part("Land units", seen.LandSeen ? seen.At : (DateTime?)null, seen.LandSeen ? seen.DescribeLand() : null, seen.LandBy ?? "our forces close by"));
                    bool sites = seen.SitesNewer;
                    line.Parts.Add(Part("Radar sites", sites ? seen.SitesAt : seen.LandSeen ? seen.At : (DateTime?)null, seen.DescribeSites(), sites ? "ELINT satellite" : seen.LandBy ?? "our forces close by"));
                }
                line.Struck = sim.GuestView
                    ? sim.GuestStrikeReports != null && sim.GuestStrikeReports.TryGetValue(b.id, out var text) ? text : ""
                    : StrikeReport(state, b);
                lines.Add(line);
            }
            return lines;
        }

        // The guest may read the same public status, never the enemy's damage ledger.
        internal static string StrikeReport(CampaignState state, BaseDefinition b)
        {
            DateTime now = state.Now;
            var struck = new List<string>();
            if (BaseStrikes.RunwayOutUntil(state, b) is DateTime until)
                struck.Add($"runway out until {TimeText.At(until, now)}");
            if (DepotStrikes.DepotOfPlace(state, b) is BaseDefinition depot && DepotStrikes.RepairedAt(state, depot.id) is DateTime whole)
                struck.Add($"depot output −{DepotStrikes.CutOf(state, depot.id) * 100:0} % until {TimeText.At(whole, now)}");
            return struck.Count > 0 ? "Struck by us: " + string.Join(" · ", struck) : "";
        }

        // The next pass of our satellite over a place (camera or radar) within the timetable, as "KH-11 02:30Z" (null: none in it).
        public static string NextOurPassOver(CampaignSim sim, GeoPoint at)
        {
            SatelliteWatch watch = sim.Satellites;
            if (watch == null || !sim.State.Definition.fogOfWar)
                return null;
            for (int i = 0; i < watch.Count; i++)
            {
                SatellitePass p = watch[i];
                if (p.Player && p.Time >= sim.State.Now && p.Covers(at))
                    return p.LabelAt(sim.State.Now);
            }
            return null;
        }

        internal sealed class TraitCard
        {
            public string Name, Kind, Text;
            public bool Known;
            public readonly List<(string Grade, string What, string When)> Evidence = new List<(string, string, string)>();
        }

        internal sealed class DossierView
        {
            public int PersonId;
            public string Name, Rank, Post, Navy, NavyId, Nation, Met, Status, CaptureNote, TraitsNote, Under, StatusLine;
            public AgeStep StatusStep = AgeStep.Old;
            public bool Captured;
            // ((Rework P8, package U) Lost with his flagship: the record closed, "closed 20 Jul" beside its heading (Closed;
            // empty for any other).
            public bool Lost;
            public string Closed = "";
            public int Battles, HisLosses, OurLosses, Unknown;
            public readonly List<TraitCard> Traits = new List<TraitCard>();
            public readonly List<(string Grade, string What)> Sources = new List<(string, string)>();
            public readonly List<(string When, string What, string Grade, string Note)> Career = new List<(string, string, string, string)>();
        }

        // ((Rework P8, package U) How an enemy commander was lost, from his career's last post as Sim/EnemyCommanders.Lose ended it: the ship
        // ("lost with Kirov"; else "his flagship"), the day (the post's end; else when we last learnt of him), our groups in the battle and its
        // place (null in an older save's).
        internal readonly struct LostPost
        {
            public readonly string Ship, By, Where;
            public readonly DateTime When;

            public LostPost(string ship, DateTime when, string by, string where)
            {
                Ship = ship;
                When = when;
                By = by;
                Where = where;
            }
        }

        internal static LostPost LostPostOf(CommanderPerson person, Dossier d)
        {
            const string with = "lost with ";
            CommanderPost post = person.Career.LastOrDefault(p => p.Ended != null && p.Ended.StartsWith(with, StringComparison.Ordinal)) ?? person.Career.LastOrDefault();
            string ship = post?.Ended != null && post.Ended.StartsWith(with, StringComparison.Ordinal) && post.Ended.Length > with.Length ? post.Ended.Substring(with.Length) : "his flagship";
            DateTime when = post != null && !post.Open ? post.To : d.LearntAt;
            return new LostPost(ship, when, post?.SunkBy, post?.SunkWhere);
        }

        // (An enemy commander's dossier in the game's service-record look.) What we know of a commander we have met: his name, rank
        // and post as the dossier learnt them, his navy, captured or not (and the chance to take him, Rescues.CommanderChance), each trait known
        // with its evidence (a report's grade and date; a battle; a captured officer), "?" for each still unknown, his record against us as
        // counted from the battles we fought him in, the career as far as known. Null for one never met: no name is ever shown for him.
        public static DossierView DossierOf(CampaignState state, int personId, IUnitCatalog catalog = null)
        {
            if (state.IntelReports == null || state.PlayerSideId == null || !state.IntelReports.Of(state.PlayerSideId).Dossiers.TryGetValue(personId, out Dossier d) || !d.Met)
                return null;
            CommanderPerson person = IntelReports.PersonFor(state, state.PlayerSideId, personId);
            if (person == null)
                return null;
            CommanderBook book = Commanders.Book(state);
            NavyDefinition navy = book.Navy(person.Navy);
            var view = new DossierView
            {
                PersonId = personId, Name = person.Name, Rank = d.Rank ?? "rank unknown", Post = d.Post ?? "post unknown", Navy = navy?.name ?? "navy unknown", NavyId = person.Navy,
                Met = $"met {TimeText.At(d.MetAt)} ({MetHow(d.MetHow)})", Captured = person.Status == CommanderStatus.Captured,
                Battles = d.Battles, HisLosses = d.HisLosses, OurLosses = d.OurLosses,
            };
            view.Nation = navy?.nations?.FirstOrDefault();
            // ((Rework P8, package U: an admiral lost with his ship, a closed record) Lost with his flagship (and not
            // taken from her survivors since: captured wins): LOST, the reason in one line, the record closed on the day of the loss.
            view.Lost = !view.Captured && person.Status == CommanderStatus.Lost;
            LostPost lost = view.Lost ? LostPostOf(person, d) : default;
            view.Status = view.Captured ? "CAPTURED" : view.Lost ? "LOST" : "NOT CAPTURED";
            view.CaptureNote = view.Captured ? "a prisoner of war: taken when his flagship was lost"
                : view.Lost ? "his flagship was sunk and he was not among the survivors we picked up"
                : $"when his flagship is lost and we pick up her survivors: a {Rescues.CommanderChance * 100:0} % chance to take him";
            if (view.Lost)
                view.Closed = $"closed {TimeText.Day(lost.When)}";
            foreach (DossierTrait t in d.Traits)
            {
                TraitDefinition def = book.Trait(t.Trait);
                // ((Rework P8, package T7) Its one line of what it makes him do against us (traits.json's enemyText: "Bold:
                // opens with combined attacks and air raids."), never the text written for our own commanders; from the trait as learnt, true or a
                // claim alike, so nothing he has not shown is told.)
                var card = new TraitCard { Name = def?.name ?? t.Trait, Kind = TraitKind(def), Text = def?.enemyText ?? def?.text ?? "", Known = true };
                // (Its evidence: a report's claim keeps its grade, so a low one reads unverified; its truth is never shown.)
                card.Evidence.Add((t.Grade ?? (t.Source == "report" ? "?" : "A1"), EvidenceText(t.Source), TimeText.Day(t.At)));
                view.Traits.Add(card);
                view.Sources.Add((t.Grade ?? "A1", $"{EvidenceText(t.Source)} · {TimeText.Day(t.At)}"));
            }
            view.Unknown = IntelReports.UnknownTraits(person, d);
            // ((Rework P8, package U) Lost: nothing more will be learnt, the first unknown card says so instead of how to learn more.)
            string hint = view.Lost ? "The record is closed: nothing more will be learnt." : "Fight his forces, read reports, or capture one of his officers.";
            for (int i = 0; i < view.Unknown; i++)
                view.Traits.Add(new TraitCard { Name = "?", Kind = "not yet known", Text = i == 0 ? hint : "", Known = false });
            // ((Rework P8, package U (b): some shape his choices, none his strength) What his traits do; lost: closed.)
            view.TraitsNote = $"{d.Traits.Count} of {d.Traits.Count + view.Unknown} known · learnt from evidence; "
                              + (view.Lost ? "the record is closed" : "some shape his choices, none his strength");
            // ((Rework P8, package U) The loss as the last line of his career, newest first: "Lost with Kirov", "sunk by Task Force 21, 40 nm from
            // Sasebo" (none in an older save's: the loss alone).)
            if (view.Lost)
                view.Career.Add((TimeText.Day(lost.When), $"Lost with {lost.Ship}", "", lost.By != null ? $"sunk by {lost.By}{(lost.Where != null ? $", {lost.Where}" : "")}" : ""));
            // ((Rework P, T7: known faces are met again at new posts) His post as last learnt, from when we learnt it
            // (Dossier.LearntAt), not from the first meeting.)
            view.Career.Add((TimeText.Day(d.LearntAt) + "-", view.Post, "", MetHow(d.MetHow)));
            view.Career.Add(("before", "?", "", "not known"));
            // ((The dossier shows his superior and a status line, fog-safe from what we last saw) His group as we hold it identified
            // (our contact named as his post was learnt, never the live post), its age step; his superior: a sector's fleet over a sector's
            // commander, the sector we last saw his group in over a task force's, each with the commander we believe holds it (the last we met
            // there) or "commander unknown"; the fleet's commander has none.)
            EnemyCommand command = EnemyCommanders.Of(state);
            Contact group = null;
            // ((Rework P: no dead man at a returned name) One lost or captured is never "at sea" with a new group of his old name.)
            bool gone = Gone(command, personId);
            // ((Rework P: one relieved ashore or gone to the reserve while his group sails on under its name) Nor "at sea" with it once
            // we have met another man at that post since (a later Dossier.LearntAt): fog-safe, from what we learnt only.)
            foreach (Dossier x in state.IntelReports.Of(state.PlayerSideId).Dossiers.Values)
                if (!gone && x != d && x.Met && x.Post == d.Post && x.LearntAt > d.LearntAt)
                    gone = true;
            foreach (Contact c in state.IntelOf(state.PlayerSideId).Contacts.Values)
                if (!gone && c.Identified && c.Name != null && c.Name == d.Post && ContactMarkers.Holds(state.IntelOf(state.PlayerSideId), c, state.Now))
                    group = c;
            if (view.Captured)
                view.StatusLine = "A prisoner of war";
            else if (view.Lost)
                // ((Rework P8, package U) In place of the whereabouts line: "Lost with Kirov, 20 Jul 1985".)
                view.StatusLine = $"Lost with {lost.Ship}, {TimeText.Day(lost.When)} {lost.When.Year}";
            else if (group != null)
            {
                AgeStep step = ContactAge.StepOf(group, state.Now);
                // (The flagship rule (Commanders.Flagship: the biggest by displacement) on the classes we identified in his group:
                // nothing more than our contact saw.)
                string flag = null;
                double most = -1;
                foreach (string ini in group.Units)
                {
                    double t = catalog?.Ship(ini)?.DisplacementT ?? 0;
                    if (flag == null || t > most)
                    {
                        flag = ini;
                        most = t;
                    }
                }
                string lead = flag != null ? catalog?.DisplayName(flag) ?? flag : null;
                view.StatusLine = $"At sea{(lead != null ? $", flag in {lead}" : "")} · {(ContactAge.InSight(group, state.Now) ? "in sight" : $"{(step == AgeStep.Fresh ? "fresh" : step == AgeStep.Stale ? "stale" : "old")}, {ContactAge.Badge(group, state.Now)} ago")}";
                view.StatusStep = ContactAge.InSight(group, state.Now) ? AgeStep.Fresh : step;
            }
            else
                // ((T7) The last we learnt of him (Dossier.LearntAt: a meeting again counts), not the first meeting.)
                view.StatusLine = $"Whereabouts unknown · last heard of {TimeText.At(d.LearntAt)}";
            EnemyPost superior = null;
            EnemyPost held = command.Posts.FirstOrDefault(p => p.Title == d.Post && p.Kind != EnemyPost.TaskForceKind);
            if (held?.Kind == EnemyPost.SectorKind)
                superior = command.Posts.FirstOrDefault(p => p.Kind == EnemyPost.FleetKind && p.SideId == held.SideId && p.FleetId == held.FleetId);
            else if (held == null && group != null && state.Sectors?.SectorAt(group.Position) is string sector)
                superior = command.Posts.FirstOrDefault(p => p.Kind == EnemyPost.SectorKind && p.SectorId == sector && p.SideId == group.SideId);
            if (superior != null)
            {
                Dossier boss = null;
                foreach (Dossier x in state.IntelReports.Of(state.PlayerSideId).Dossiers.Values)
                    if (x.Met && x.PersonId != personId && x.Post == superior.Title && (boss == null || x.LearntAt > boss.LearntAt) && !Gone(command, x.PersonId))
                        boss = x;
                CommanderPerson bossMan = boss != null ? command.Staff.Person(boss.PersonId) : null;
                view.Under = bossMan != null ? $"under {ShortRank(boss.Rank)} {bossMan.Name}, {superior.Title}".Replace("  ", " ") : $"under {superior.Title} (commander unknown)";
            }
            else
                view.Under = "";
            return view;
        }

        private static string MetHow(string how) => how switch
        {
            "battle" => "fought us",
            "contact" => "his group identified",
            "captured" => "captured",
            null => "met",
            _ when how.StartsWith("report", StringComparison.Ordinal) => how,
            _ => how,
        };

        private static string EvidenceText(string source) => source switch
        {
            "battle" => "fought us: seen in battle",
            "captured" => "a captured officer",
            "report" => "intelligence report",
            null => "evidence",
            _ => source,
        };

        // (From the trait's definition only, never from the man: a false claim reads as a true one would.)
        private static string TraitKind(TraitDefinition def) =>
            string.IsNullOrEmpty(def?.kind) ? "Trait" : char.ToUpperInvariant(def.kind[0]) + def.kind.Substring(1);

        // --- The header ---------------------------------------------------------------------------------------------------------------------

        internal sealed class Summary
        {
            public string Contacts, ContactsNote, Reports, ReportsNote, OurPass, OurPassNote, EnemyPass, EnemyPassNote, Dossiers, DossiersNote;
            public string ContactsTab, ReportsTab, SatellitesTab, OrbatTab;
            public bool EnemyWarn;
        }

        public static Summary SummaryOf(CampaignState state, List<ContactLine> contacts, List<DatumLine> datums, List<ReportLine> reports, List<PassLine> passes)
        {
            var s = new Summary();
            int fresh = contacts.Count(c => c.Step == AgeStep.Fresh), stale = contacts.Count(c => c.Step == AgeStep.Stale), old = contacts.Count(c => c.Step == AgeStep.Old);
            s.Contacts = contacts.Count.ToString(CultureInfo.InvariantCulture);
            s.ContactsNote = $"+ {datums.Count} datum{(datums.Count == 1 ? "" : "s")} · {fresh} fresh · {stale} stale · {old} old";
            s.ContactsTab = $"{contacts.Count} · {datums.Count} datum{(datums.Count == 1 ? "" : "s")}";
            int today = reports.Count(r => r.At.Date == state.Now.Date);
            s.Reports = today.ToString(CultureInfo.InvariantCulture);
            s.ReportsNote = reports.Count > 0 ? $"latest {reports[0].Grade}, {TimeText.At(reports[0].At, state.Now)}" : "none yet";
            s.ReportsTab = $"{today} today";
            PassLine ours = passes.FirstOrDefault(p => p.Ours), theirs = passes.FirstOrDefault(p => !p.Ours && p.Warn) ?? passes.FirstOrDefault(p => !p.Ours);
            s.OurPass = ours?.Time ?? "none";
            s.OurPassNote = ours != null ? $"{ours.Name} · {ours.In}" : "none in the next 24 h";
            s.EnemyPass = theirs?.Time ?? "none";
            s.EnemyWarn = theirs?.Warn == true;
            s.EnemyPassNote = theirs == null ? "none in the next 24 h" : theirs.Warn ? $"{theirs.Name} over {theirs.Over}" : $"{theirs.Name} · none of ours under it";
            PassLine first = passes.FirstOrDefault();
            s.SatellitesTab = first != null ? $"next {first.Time}" : "no passes";
            int named = 0, known = 0, all = 0;
            if (state.IntelReports != null && state.PlayerSideId != null)
                foreach (Dossier d in state.IntelReports.Of(state.PlayerSideId).Dossiers.Values)
                {
                    if (!d.Met || IntelReports.PersonFor(state, state.PlayerSideId, d.PersonId) is not CommanderPerson p)
                        continue;
                    named++;
                    known += d.Traits.Count;
                    all += d.Traits.Count + IntelReports.UnknownTraits(p, d);
                }
            s.Dossiers = $"{named} named";
            s.DossiersNote = $"{known} of {all} traits known";
            s.OrbatTab = $"{named} commander{(named == 1 ? "" : "s")}";
            return s;
        }
    }
}
