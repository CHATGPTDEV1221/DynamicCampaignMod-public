using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.26, auto-resolve step 4) The battle report, salvo
    // by salvo: an auto-resolved battle's event log (Sim/ExchangeLog) kept with its report (Store, at Battles.Apply: State/BattleLog, compact)
    // and told when the report is shown (Render): a summary on top (each side's losses, the damage, (0.26, step 7) who withdrew, a convoy
    // scattered, a submarine that missed its chance) and below it, collapsed by default (UI/Report/BattleReport.xaml), a table a band:
    // shooter, weapon, fired, stopped (by what), hits, effect. A battle left early tells what was lost while the player fought (the debrief's losses) and then the weapons still
    // in flight and the remainder auto-resolved, each part under its own heading. The same report is reached from the battle history (the
    // Victory panel's Battles tab), and from the battle record by its engagement (CampaignState.Reports) for the "While you were away" report
    // (rework E3: Sim/AwayReport, OneLine). A short line in the message feed (FeedLine, Battles.Apply).
    // Fog of war, only what was seen: an enemy unit is named only as the report's own columns name it (Scoring.SightOf, the
    // campaign's contacts and identifications, AutoResolve.Known and Seen; a unit destroyed counts as seen, a defence ashore as known), else
    // by its kind, "Unidentified ship", "Unidentified submarine", "Unidentified aircraft" (Scoring's words): never its class nor its group.
    // A carrier's aircraft are named once their carrier is identified. Step 5's detections in the battle (LogEventKind.Detected, kept as
    // events) raise what the report knows of a unit: SightOf takes the higher of the two.
    internal static partial class BattleLogs
    {
        // The letters of a row's phase, a round's fate and an event's kind in a stored log (State/BattleLog: letters, so that an enum
        // reordered by a later step reads an older save the same).
        private static readonly Dictionary<LogPhase, char> PhaseCodes = new Dictionary<LogPhase, char>
        {
            [LogPhase.Air] = 'A', [LogPhase.Strike] = 'S', [LogPhase.Missile] = 'M', [LogPhase.Gun] = 'G', [LogPhase.Torpedo] = 'T', [LogPhase.Asw] = 'W',
            [LogPhase.AirDefence] = 'D', [LogPhase.MissileDefence] = 'X', [LogPhase.InFlight] = 'F',
        };
        private static readonly Dictionary<RoundFate, char> FateCodes = new Dictionary<RoundFate, char>
        {
            [RoundFate.Hit] = 'H', [RoundFate.Missed] = 'M', [RoundFate.ShotDown] = 'S', [RoundFate.Ciws] = 'C', [RoundFate.Guns] = 'G',
            [RoundFate.Decoyed] = 'D', [RoundFate.Overkill] = 'O',
        };
        private static readonly Dictionary<LogEventKind, char> EventCodes = new Dictionary<LogEventKind, char>
        {
            [LogEventKind.Lost] = 'L', [LogEventKind.Damaged] = 'D', [LogEventKind.Left] = 'H', [LogEventKind.Detected] = 'S', [LogEventKind.BrokeOff] = 'B',
            // ((0.26, auto-resolve step 5) A contact lost: kept, not told; radars on: a line of its band's table, "Radars on: ...".)
            [LogEventKind.ContactLost] = 'C', [LogEventKind.RadarsOn] = 'R',
            // ((0.26, auto-resolve step 7) Withdrew ('B'), a convoy scattered, a submarine that missed its chance: lines of the summary and
            // of their band's table.)
            [LogEventKind.Scattered] = 'P', [LogEventKind.MissedChance] = 'M',
            // ((0.26, battle viewer) The player's radars-off order: a line of its band's table, "Radars off: ...", as radars on.)
            [LogEventKind.RadarsOff] = 'Q',
            // ((0.26, auto-resolve 10c)A carrier's aircraft back from rearming on her deck.)
            [LogEventKind.Returned] = 'A',
            // ((0.26, auto-resolve 10d D) A ship's SAM radars knocked out by an anti-radiation hit: the EW panel.)
            [LogEventKind.Silenced] = 'X',
        };
        // A band's table follows the exchange's order: air combat, the defences at the raiders, the strikes, the missiles and the defences
        // at them, guns, torpedoes, anti-submarine weapons.
        private const string PhaseOrder = "FADSMXGTW";

        public const string NoReport = "No report for this battle.";
        public const string UnidentifiedShip = "Unidentified ship", UnidentifiedSubmarine = "Unidentified submarine", UnidentifiedFlight = "Unidentified flight";

        // --- Keeping it ----------------------------------------------------------------------------------------------------------

        // The log as the report keeps it: each unit with its side, kind, what the player saw of it (`sight`, Scoring.SightOf: null without
        // the fog, all known) and its true name; the salvos merged by band, phase, shooter and weapon (rounds summed, their fates counted);
        // the events. `partial`: a battle left early (BattleExit), `playedHours` long, its units lost in the part played (`playedLost`, by
        // tag, and the carriers' aircraft lost then, `playedWingLost`). `log` null: the part played alone.
        public static BattleLog Store(ExchangeLog log, BattlePlan plan, IUnitCatalog catalog, Func<BattleUnit, Scoring.Sight> sight,
                                      bool partial = false, double playedHours = 0, ICollection<string> playedLost = null,
                                      IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> playedWingLost = null)
        {
            string player = plan.Engagement.PlayerSideId;
            var byTag = plan.Units.GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            var stored = new BattleLog { Partial = partial, PlayedHours = partial ? playedHours : 0, Files = new List<string>() };
            var weapons = new Dictionary<string, int>();
            int Weapon(string key)
            {
                if (key == null)
                    return -1;
                if (!weapons.TryGetValue(key, out int index))
                {
                    weapons[key] = index = stored.Weapons.Count;
                    stored.Weapons.Add(WeaponName(catalog, key));
                }
                return index;
            }
            BattleUnit Of(string tag) => tag != null && byTag.TryGetValue(tag, out BattleUnit u) ? u : null;
            var info = new List<(bool Enemy, char Kind, int Seen, string Flight)>();
            int Unit(string sideId, BattleUnitKind kind, BattleUnit battle, string unitIni, string carrierTag)
            {
                bool ours = sideId == player;
                BattleUnit carrier = Of(carrierTag);
                // ((0.26, battle viewer redesign: a fog leak) A carrier's aircraft aloft are seen as their carrier is:
                // an unseen carrier's wing unseen (it was "seen", and the viewer's banner named it with its distance); of no carrier known, seen.)
                int seen = ours || sight == null ? 2
                    : battle != null ? (int)sight(battle)
                    : carrier != null ? (int)sight(carrier) : 1;
                string name = battle != null ? NameOf(battle, catalog, ours) : $"{Display(catalog, unitIni)}{(carrier != null ? $" ({NameOf(carrier, catalog, ours)})" : "")}";
                char k = kind == BattleUnitKind.Aircraft ? 'A' : kind == BattleUnitKind.Submarine ? 'U' : kind == BattleUnitKind.Land ? 'L' : 'S';
                // (Unidentified aircraft grouped by flight) An aircraft's flight: its battle group's, or a carrier's
                // wing aloft as one, or those in flight of no carrier as one.
                string flight = kind != BattleUnitKind.Aircraft ? "" : battle != null ? $"g{battle.GroupId}:{battle.GroupName}" : $"c{carrierTag}";
                stored.Units.Add($"{sideId}|{k}|{seen}|{flight.Replace('|', '/')}|{(name ?? "").Replace('|', '/')}");
                // ((Rework Q3.2) Its file and flag (a carrier's aircraft aloft fly hers), for the report's damaged rows.)
                stored.Files.Add($"{(battle?.UnitIni ?? unitIni ?? "").Replace('|', '/')}|{(battle?.Nation ?? carrier?.Nation ?? "").Replace('|', '/')}");
                info.Add((!ours, k, seen, flight.Replace('|', '/')));
                return stored.Units.Count - 1;
            }
            var ids = new Dictionary<int, int>();
            int Id(int logUnit) => logUnit < 0 ? -1 : ids[logUnit];
            foreach (LogUnit unit in log?.Units ?? new List<LogUnit>())
            {
                BattleUnit battle = Of(unit.Tag);
                // (A submarine the plan holds as a ship is one by the catalogue: the exchange's kind.)
                ids[unit.Id] = Unit(unit.SideId, unit.Kind, battle, unit.UnitIni, unit.CarrierTag);
            }
            if (partial)
            {
                foreach (BattleUnit battle in plan.Units.Where(u => playedLost?.Contains(u.Tag) == true && BattleExit.Fights(u)).GroupBy(u => u.Tag).Select(g => g.First()))
                {
                    int index = log?.UnitOf(battle.Tag) is LogUnit known ? ids[known.Id]
                        : Unit(battle.SideId, battle.Kind == BattleUnitKind.Ship && catalog.IsSubmarine(battle.UnitIni) ? BattleUnitKind.Submarine : battle.Kind, battle, battle.UnitIni, null);
                    stored.PlayedLost.Add(index);
                }
                foreach (var (sideId, carrierTag, unitIni) in playedWingLost ?? new List<(string, string, string)>())
                    stored.PlayedLost.Add(Unit(sideId, BattleUnitKind.Aircraft, null, unitIni, carrierTag));
            }
            if (log == null)
                return stored;
            // ((0.26, battle viewer: the same numbers everywhere, by first detection, stable for the whole battle) The
            // unidentified enemies' numbers, kept with the log: by kind (ships, submarines; aircraft by flight), in the order each first came
            // into the log (ExchangeLog.Mentions: its detection, or its first shot or hit if it was never detected first), the part played's
            // losses first; one identified as it came in (the campaign's sight, or a first detection of share 2) gets none; one identified
            // later keeps its number, unused by the others. The same log stored at any point of the battle numbers its units the same.
            var numbers = new int[stored.Units.Count];
            var lastOfKind = new Dictionary<char, int>();
            var flights = new Dictionary<string, int>(StringComparer.Ordinal);
            void Number(int s, bool identified)
            {
                if (s < 0 || s >= numbers.Length || numbers[s] > 0)
                    return;
                var (enemy, kind, seen, flight) = info[s];
                if (!enemy || kind == 'L' || seen >= 2 || identified)
                    return;
                if (kind == 'A')
                {
                    if (!flights.TryGetValue(flight, out int f))
                        flights[flight] = f = flights.Count + 1;
                    numbers[s] = f;
                    return;
                }
                numbers[s] = lastOfKind[kind] = (lastOfKind.TryGetValue(kind, out int last) ? last : 0) + 1;
            }
            foreach (int s in stored.PlayedLost)
                Number(s, false);
            foreach (var (unit, identified) in log.Mentions)
                if (ids.TryGetValue(unit, out int s))
                    Number(s, identified);
            // (Every enemy aircraft of a numbered flight carries its flight's number.)
            for (int s = 0; s < numbers.Length; s++)
                if (numbers[s] == 0 && info[s].Enemy && info[s].Kind == 'A' && info[s].Seen < 2 && flights.TryGetValue(info[s].Flight, out int f))
                    numbers[s] = f;
            stored.Numbers = numbers.ToList();

            // The salvos merged (in the order first fired), their fates counted (in the order first met).
            var rows = new List<(string Key, int Band, char Phase, int Shooter, int Weapon, string Side, List<(string Key, char Fate, int Target, int By, int Weapon, int Count)> Results, int Rounds, List<int> Aims)>();
            foreach (LogSalvo salvo in log.Salvos)
            {
                int shooter = Id(salvo.Shooter);
                // (In flight, no shooter: the side that fired it, the other side to the one it was at.)
                // (From the salvo itself, WeaponExchange.InFlight's: one stopped or missed has no target to tell it by.)
                string side = salvo.Shooter >= 0 ? "" : salvo.Side ?? "";
                string key = $"{salvo.Band};{PhaseCodes[salvo.Phase]};{shooter};{salvo.Weapon};{side}";
                int row = rows.FindIndex(r => r.Key == key);
                if (row < 0)
                {
                    rows.Add((key, salvo.Band, PhaseCodes[salvo.Phase], shooter, Weapon(salvo.Weapon), side, new List<(string, char, int, int, int, int)>(), 0, new List<int>()));
                    row = rows.Count - 1;
                }
                var merged = rows[row];
                merged.Rounds += salvo.Rounds;
                // ((0.26, battle viewer redesign) What it was fired at, each once: the feed's "fires 24 SS-N-19 at the Kitty Hawk".)
                if (salvo.Aim >= 0 && ids.ContainsKey(salvo.Aim) && !merged.Aims.Contains(Id(salvo.Aim)))
                    merged.Aims.Add(Id(salvo.Aim));
                foreach (LogRound round in salvo.Results)
                {
                    char fate = FateCodes[round.Fate];
                    int target = Id(round.Target), by = Id(round.By), byWeapon = Weapon(round.ByWeapon);
                    string resultKey = $"{fate}:{target}:{by}:{byWeapon}";
                    int same = merged.Results.FindIndex(r => r.Key == resultKey);
                    if (same < 0)
                        merged.Results.Add((resultKey, fate, target, by, byWeapon, round.Count));
                    else
                        merged.Results[same] = (resultKey, fate, target, by, byWeapon, merged.Results[same].Count + round.Count);
                }
                rows[row] = merged;
            }
            foreach (var row in rows)
                stored.Rows.Add($"{row.Band};{row.Phase};{row.Shooter};{row.Weapon};{row.Rounds};{row.Side};"
                                + string.Join(",", row.Results.Select(r => $"{r.Fate}:{r.Target}:{r.By}:{r.Weapon}:{r.Count}"))
                                + $";{string.Join(",", row.Aims)}");
            foreach (LogEvent e in log.Events)
                stored.Events.Add($"{e.Band};{EventCodes[e.Kind]};{Id(e.Unit)};{(e.Kind == LogEventKind.Detected ? e.Share : Math.Round(e.Share * 100)).ToString("0", CultureInfo.InvariantCulture)}");
            stored.Bands.AddRange(log.Bands);
            stored.Hours = log.Hours;
            stored.StartNm = log.StartNm;
            stored.OpeningSkipped = log.OpeningSkipped;
            // ((0.26, auto-resolve 10d G) The bands shown at their real distance, in the order fought. (To a thousandth: the report rounds
            // them to whole nm as the viewer does, 180.46 "180" in both, not "181" from a tenth's 180.5.))
            foreach (var real in log.Real.Where(r => log.Bands.Contains(r.Key)).OrderBy(r => r.Key))
                stored.Real.Add($"{real.Key};{(real.Value.Nm < 0 ? -1 : Math.Round(real.Value.Nm, 3)).ToString("0.###", CultureInfo.InvariantCulture)};{(real.Value.Nm < 0 ? -1 : Id(real.Value.Unit))};{real.Value.Group}");
            foreach (var range in log.Ranges.Where(r => log.Bands.Contains(r.Key)).OrderBy(r => r.Key))
                stored.Ranges.Add($"{range.Key};{Math.Round(range.Value, 3).ToString("0.###", CultureInfo.InvariantCulture)}");
            // ((0.26, auto-resolve 10d D) The EW: each side's jamming band by band, its carriers' EW aircraft by their names; each unit's decoys.)
            stored.Ew = true;
            string Nm(double nm) => Math.Round(nm, 1).ToString("0.#", CultureInfo.InvariantCulture);
            foreach (LogJam jam in log.Jams.Where(j => log.Bands.Contains(j.Band)))
                stored.Jams.Add($"{jam.Band};{jam.SideId};{string.Join(",", jam.Units.Select(Id))};{string.Join("|", jam.Wing.Select(w => $"{Display(catalog, w.Ini)}*{w.Count}"))};"
                                + $"{Nm(jam.StandOffNm)};{string.Join(",", jam.Radars.Select(r => $"{Id(r.Radar)}:{Nm(r.NormalNm)}:{Nm(r.JammedNm)}"))}");
            foreach (LogUnit unit in log.Units.Where(u => u.DecoysUsed > 0))
                stored.Decoys.Add($"{Id(unit.Id)};{unit.DecoysUsed}");
            return stored;
        }

        // A unit by name: ours, a ship by her hull's name, the enemy's by class; aircraft by type and flight (as the report names them).
        private static string NameOf(BattleUnit unit, IUnitCatalog catalog, bool ours)
        {
            string type = Display(catalog, unit.UnitIni);
            if (unit.Kind == BattleUnitKind.Aircraft)
                return string.IsNullOrEmpty(unit.GroupName) ? type : $"{type} ({unit.GroupName})";
            return ours && !string.IsNullOrEmpty(unit.Hull?.Name) ? unit.Hull.Name : type;
        }

        private static string Display(IUnitCatalog catalog, string unitIni)
        {
            if (string.IsNullOrEmpty(unitIni))
                return "aircraft";
            try
            {
                return catalog.DisplayName(unitIni) ?? unitIni;
            }
            catch (Exception)
            {
                return unitIni;
            }
        }

        // A weapon's name: the game's; a CIWS, ECM and chaff, and the weapons the exchange makes for units ashore (WeaponExchange.LandWeapon)
        // in words.
        // ((0.26, battle viewer) Internal: the viewer's card names a unit's weapons as the report does.)
        internal static string WeaponName(IUnitCatalog catalog, string key)
        {
            if (key == ExchangeLog.CiwsKey)
                return "CIWS";
            if (key == ExchangeLog.EcmKey)
                return "ECM";
            if (key == ExchangeLog.ChaffKey)
                return "chaff";
            // ((0.26, auto-resolve 10d D) What made a missile at an aircraft miss: its jammer, its flares.)
            if (key == ExchangeLog.JamKey)
                return "jammer";
            if (key == ExchangeLog.FlaresKey)
                return "flares";
            // ((0.26, auto-resolve 10c) A ship's torpedo decoys.)
            if (key == ExchangeLog.NoisemakerKey)
                return "noisemakers";
            if (key == ExchangeLog.TowedDecoyKey)
                return "Nixie (towed decoy)";
            if (key.StartsWith("ground-sam-"))
                return "SAM (site)";
            if (key == "ground-ssm")
                return "coastal missile";
            if (key == "ground-gun")
                return "shore guns";
            try
            {
                string name = catalog.AmmoName(key);
                return string.IsNullOrEmpty(name) ? key : name;
            }
            catch (Exception)
            {
                return key;
            }
        }

        // --- Telling it ----------------------------------------------------------------------------------------------------------

        // One row of a band's table, as shown.
        internal sealed class Row
        {
            public string Shooter, Weapon, Fired, Stopped, Hits, Effect;
            // The player's side fired it.
            public bool Ours;
        }

        // A band's table (or the part played, its lines only), under its part's heading when a new part begins (a battle left early).
        internal sealed class Table
        {
            public string Part, Title;
            public readonly List<string> Lines = new List<string>();
            public readonly List<Row> Rows = new List<Row>();
        }

        internal sealed class View
        {
            // The summary on top (each side's losses, damage, who broke off), a line each.
            public readonly List<string> Summary = new List<string>();
            public readonly List<Table> Tables = new List<Table>();
            // No log to tell: NoReport (an older save's auto-resolved battle), or null (a battle played to its end, an air strike: nothing
            // to show).
            public string Missing;
        }

        private sealed class Parsed
        {
            public string Player;
            public readonly List<(string Side, char Kind, int Sight, string Flight, string Name)> Units = new List<(string, char, int, string, string)>();
            public readonly List<(int Band, char Kind, int Unit, int Percent)> Events = new List<(int, char, int, int)>();
            // ("Unidentified ship 1", "Unidentified ship 2") Each unidentified enemy ship's or submarine's number in
            // the report, by kind; each unidentified flight's, by its key; always, a lone one too (Numbered).
            public readonly Dictionary<int, int> Numbers = new Dictionary<int, int>();
            public readonly Dictionary<string, int> FlightNumbers = new Dictionary<string, int>();
        }

        // Whether the report names a unit only by its kind: an enemy unit, not ashore, not identified.
        private static bool Unidentified(Parsed p, int unit) =>
            unit >= 0 && unit < p.Units.Count && p.Units[unit].Side != p.Player && p.Units[unit].Kind != 'L' && p.Units[unit].Sight < 2;

        // (Unidentified aircraft are grouped by flight: "Unidentified flight 1 (12 aircraft)", one row per flight,
        // never one per aircraft) An unidentified aircraft's flight, by its side and its flight's key (State/BattleLog); null for any
        // other unit, which the report names one by one.
        private static string FlightOf(Parsed p, int unit) =>
            Unidentified(p, unit) && p.Units[unit].Kind == 'A' ? $"{p.Units[unit].Side}|{p.Units[unit].Flight}" : null;

        // What the report tells a unit as: its flight for an unidentified aircraft, else itself.
        private static string Key(Parsed p, int unit) => FlightOf(p, unit) is string flight ? "F" + flight : "U" + unit;

        // Several unidentified enemies of a kind told apart: numbered 1, 2... in their order in the log, the same
        // number in every band of the report; only those the report names (`named`: shooters, targets, defenders, units lost, damaged,
        // gone home or broke off, the part played's losses), so that the numbers count nothing the player didn't meet. Aircraft by their
        // flights, likewise. (Numbered even when alone, ships too) Always numbered, a lone one too.
        // ((0.26, battle viewer: the same numbers everywhere, by first detection, stable for the whole battle in the viewer,
        // the action report and the history) A log stored since: its own numbers (BattleLog.Numbers, by first detection: Store), which never
        // change, a unit identified later keeping its number unused by the others. An older save's: as before, below (Numbered).
        private static void Numbering(Parsed p, BattleLog log, List<ParsedRow> rows)
        {
            if (log.Numbers == null)
            {
                Numbered(p, rows.SelectMany(r => new[] { r.Shooter }.Concat(r.Results.SelectMany(x => new[] { x.Target, x.By })))
                    .Concat(p.Events.Where(e => e.Kind != 'S' && e.Kind != 'C').Select(e => e.Unit)).Concat(log.PlayedLost));
                return;
            }
            for (int u = 0; u < p.Units.Count && u < log.Numbers.Count; u++)
            {
                int n = log.Numbers[u];
                if (n <= 0)
                    continue;
                if (p.Units[u].Kind == 'A')
                    p.FlightNumbers[$"{p.Units[u].Side}|{p.Units[u].Flight}"] = n;
                else
                    p.Numbers[u] = n;
            }
        }

        private static void Numbered(Parsed p, IEnumerable<int> named)
        {
            List<int> unknown = named.Where(u => Unidentified(p, u)).Distinct().OrderBy(u => u).ToList();
            foreach (var kind in unknown.Where(u => p.Units[u].Kind != 'A').GroupBy(u => p.Units[u].Kind))
            {
                List<int> units = kind.ToList();
                for (int i = 0; i < units.Count; i++)
                    p.Numbers[units[i]] = i + 1;
            }
            List<string> flights = unknown.Select(u => FlightOf(p, u)).Where(f => f != null).Distinct().ToList();
            for (int i = 0; i < flights.Count; i++)
                p.FlightNumbers[flights[i]] = i + 1;
        }

        private static Parsed Parse(BattleLog log, string player)
        {
            var parsed = new Parsed { Player = player };
            foreach (string line in log.Units)
            {
                string[] f = line.Split(new[] { '|' }, 5);
                parsed.Units.Add((f[0], f.Length > 1 && f[1].Length > 0 ? f[1][0] : 'S', f.Length > 2 && int.TryParse(f[2], out int s) ? s : 0,
                                  f.Length > 4 ? f[3] : "", f.Length > 4 ? f[4] : f.Length > 3 ? f[3] : ""));
            }
            foreach (string line in log.Events)
            {
                string[] f = line.Split(';');
                if (f.Length < 4 || f[1].Length == 0)
                    continue;
                parsed.Events.Add((Int(f[0]), f[1][0], Int(f[2]), Int(f[3])));
            }
            // (Step 5) What the battle itself found raises what the report knows of a unit.
            foreach (var e in parsed.Events.Where(e => e.Kind == 'S' && e.Unit >= 0 && e.Unit < parsed.Units.Count))
            {
                var u = parsed.Units[e.Unit];
                parsed.Units[e.Unit] = (u.Side, u.Kind, Math.Max(u.Sight, Math.Min(2, e.Percent)), u.Flight, u.Name);
            }
            return parsed;
        }

        private static int Int(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;

        // A unit as the player may know it: ours and the defences ashore by name, the enemy's identified by name, any other by its kind.
        private static string Name(Parsed p, int unit)
        {
            if (unit < 0 || unit >= p.Units.Count)
                return "?";
            var u = p.Units[unit];
            if (u.Side == p.Player || u.Kind == 'L' || u.Sight >= 2)
                return u.Name;
            // (An unidentified aircraft: its flight, numbered as ships are, with how many aircraft of it were in the battle.)
            if (FlightOf(p, unit) is string flight)
            {
                int size = Enumerable.Range(0, p.Units.Count).Count(i => FlightOf(p, i) == flight);
                return $"{UnidentifiedFlight}{(p.FlightNumbers.TryGetValue(flight, out int f) ? $" {f}" : "")} ({size} aircraft)";
            }
            string label = u.Kind == 'U' ? UnidentifiedSubmarine : UnidentifiedShip;
            return p.Numbers.TryGetValue(unit, out int n) ? $"{label} {n}" : label;
        }

        // Units listed: ours and each named one by name ("2 × F-14A (Kitty Hawk)" for the same twice), an unidentified flight's aircraft
        // by their number of it ("3 of Unidentified flight 1 (12 aircraft)"; ((0.26, battle viewer redesign) the whole
        // flight by its name alone, not "12 of ... (12 aircraft)").
        private static string Listed(Parsed p, IEnumerable<int> units) =>
            string.Join(", ", units.Where(u => u >= 0 && u < p.Units.Count).GroupBy(u => Key(p, u)).Select(g =>
            {
                int n = g.Count();
                string name = Name(p, g.First());
                if (g.Key.StartsWith("F"))
                    return g.Distinct().Count() >= Enumerable.Range(0, p.Units.Count).Count(i => FlightOf(p, i) == g.Key.Substring(1)) ? name : $"{n} of {name}";
                return n > 1 ? $"{n} × {name}" : name;
            }).GroupBy(s => s).Select(s => s.Count() > 1 ? $"{s.Count()} × {s.Key}" : s.Key));

        // (0.26, battle viewer) Each unit of the report's log (the exchange's log units, in their order) as the report names it, and whether
        // the player knows it (ours, ashore, or identified): the viewer's plot, grid and card, numbered as the report numbers them.
        public static List<(string Name, bool Known)> Names(BattleReport report)
        {
            var names = new List<(string, bool)>();
            BattleLog log = report?.Log;
            if (log == null)
                return names;
            Parsed p = Parse(log, report.PlayerSideId);
            var rows = log.Rows.Select(ParseRow).Where(r => r != null).ToList();
            Numbering(p, log, rows);
            for (int i = 0; i < p.Units.Count; i++)
                names.Add((Name(p, i), !Unidentified(p, i)));
            return names;
        }

        // The report's log as shown: summary and tables. Nothing to show for a battle played to its end or an air strike; NoReport for an
        // auto-resolved one with no log (an older save's).
        public static View Render(BattleReport report)
        {
            var view = new View();
            BattleLog log = report.Log;
            if (log == null)
            {
                view.Missing = !report.IsStrike && (report.AutoResolved || report.Settled != null) ? NoReport : null;
                return view;
            }
            Parsed p = Parse(log, report.PlayerSideId);
            var rows = log.Rows.Select(ParseRow).Where(r => r != null).ToList();
            Numbering(p, log, rows);
            // (One row per unidentified flight, never one per aircraft) Rows of the same band, phase, weapon and side whose shooters
            // the report tells as one (an unidentified flight's aircraft) are one row, their rounds and fates summed.
            var merged = new List<ParsedRow>();
            foreach (ParsedRow row in rows)
            {
                string key = row.Shooter >= 0 ? Key(p, row.Shooter) : "-";
                ParsedRow same = merged.FirstOrDefault(m => m.Band == row.Band && m.Phase == row.Phase && m.Weapon == row.Weapon && m.Side == row.Side
                                                            && (m.Shooter >= 0 ? Key(p, m.Shooter) : "-") == key);
                if (same == null)
                {
                    merged.Add(row);
                    continue;
                }
                same.Rounds += row.Rounds;
                same.Results.AddRange(row.Results);
            }
            rows = merged;

            // The summary.
            // ((0.26, auto-resolve step 6) A band by its range, ExchangeLog.NmOf its key: a report saved by the 4-band engine reads too.)
            var bands = log.Bands.Where(b => !double.IsNaN(ExchangeLog.NmOf(b))).ToList();
            // ((0.26, auto-resolve 10d G: the honest range label) A band whose range wasn't where the forces were by its real distance to the
            // nearest enemy held (BattleLog.Real; none held: "no contact held"), never "in to 3 nm" while they stayed 140 nm apart.)
            // (Each band at the range it was fought, RangeOf: a pursuit band at 35 nm, not its key's 12; the range opened, "out to".)
            Dictionary<int, (double Nm, int Unit, int Group)> real = RealOf(log);
            Func<int, double> range = RangeOf(log);
            string At(int band) => !real.TryGetValue(band, out var r) ? $"{range(band):0} nm apart" : r.Nm < 0 ? "no contact held" : $"{r.Nm:0} nm apart";
            string fought = bands.Count == 0 ? null
                : !bands.Any(real.ContainsKey) ? bands.Count == 1 ? $"fought at {range(bands[0]):0} nm ({log.Hours:0.0} h)"
                    : $"fought from {range(bands.First()):0} nm {(range(bands.Last()) > range(bands.First()) + 0.5 ? "out" : "in")} to {range(bands.Last()):0} nm, {bands.Count} bands ({log.Hours:0.0} h)"
                : bands.Count == 1 ? $"fought one band, {At(bands[0])} ({log.Hours:0.0} h)"
                : $"fought {bands.Count} bands ({log.Hours:0.0} h), {At(bands.First())} at the first and {At(bands.Last())} at the last";
            bool inFlight = log.Bands.Contains(ExchangeLog.InFlightBand);
            if (log.Partial)
                view.Summary.Add($"Played for {log.PlayedHours:0.0} h, then left" + (fought != null ? $": the fighting still going on was auto-resolved, {fought}." : inFlight ? ": the weapons still in flight were settled." : "."));
            else if (fought != null)
                view.Summary.Add($"Auto-resolved: {fought}.");
            var lost = p.Events.Where(e => e.Kind == 'L').Select(e => e.Unit).Concat(log.PlayedLost).Where(u => u >= 0 && u < p.Units.Count).ToList();
            string Losses(bool ours)
            {
                var mine = lost.Where(u => (p.Units[u].Side == p.Player) == ours).ToList();
                int ships = mine.Count(u => p.Units[u].Kind == 'S' || p.Units[u].Kind == 'U'), aircraft = mine.Count(u => p.Units[u].Kind == 'A'), land = mine.Count(u => p.Units[u].Kind == 'L');
                var parts = new List<string>();
                if (ships > 0)
                    parts.Add($"{ships} ship{(ships == 1 ? "" : "s")}");
                if (aircraft > 0)
                    parts.Add($"{aircraft} aircraft");
                if (land > 0)
                    parts.Add($"{land} unit{(land == 1 ? "" : "s")} ashore");
                return parts.Count == 0 ? "none" : string.Join(", ", parts);
            }
            view.Summary.Add($"Lost: ours {Losses(true)}; the enemy {Losses(false)}.");
            // (Damage: each ship afloat as its last line has it; ours by name and share, the enemy's counted.)
            var damaged = p.Events.Where(e => e.Kind == 'D' && e.Unit >= 0 && e.Unit < p.Units.Count && !lost.Contains(e.Unit))
                .GroupBy(e => e.Unit).Select(g => (Unit: g.Key, Percent: g.Last().Percent)).ToList();
            List<string> ourDamage = damaged.Where(d => p.Units[d.Unit].Side == p.Player).Select(d => $"{Name(p, d.Unit)} {d.Percent} %").ToList();
            int theirDamage = damaged.Count(d => p.Units[d.Unit].Side != p.Player);
            if (ourDamage.Count + theirDamage > 0)
                view.Summary.Add("Damaged: " + string.Join("; ", new[]
                {
                    ourDamage.Count > 0 ? $"ours {string.Join(", ", ourDamage)}" : null,
                    theirDamage > 0 ? $"the enemy {theirDamage} ship{(theirDamage == 1 ? "" : "s")}" : null,
                }.Where(s => s != null)) + ".");
            // ((0.26, auto-resolve step 7, rule 6: the report says "withdrew") Who broke off, our side first; a convoy that scattered; a
            // submarine that missed its chance (rule 3c).
            void Who(char kind, string label)
            {
                var units = p.Events.Where(e => e.Kind == kind && e.Unit >= 0 && e.Unit < p.Units.Count).Select(e => e.Unit).Distinct()
                    .OrderBy(u => p.Units[u].Side == p.Player ? 0 : 1).ToList();
                if (units.Count > 0)
                    view.Summary.Add($"{label}: {Listed(p, units)}.");
            }
            Who('B', "Withdrew");
            Who('P', "Scattered");
            Who('M', "Missed its chance");

            // The part played.
            string part = null;
            if (log.Partial)
            {
                var played = new Table { Part = "WHILE WE FOUGHT", Title = $"Played, {log.PlayedHours:0.0} h: the losses as the battle read them" };
                List<int> ours = log.PlayedLost.Where(u => u >= 0 && u < p.Units.Count && p.Units[u].Side == p.Player).ToList();
                List<int> theirs = log.PlayedLost.Where(u => u >= 0 && u < p.Units.Count && p.Units[u].Side != p.Player).ToList();
                played.Lines.Add($"We lost: {(ours.Count == 0 ? "nothing" : Listed(p, ours))}.");
                played.Lines.Add($"The enemy lost: {(theirs.Count == 0 ? "nothing" : Listed(p, theirs))}.");
                view.Tables.Add(played);
                part = "AFTER WE LEFT: AUTO-RESOLVED";
            }
            // A table a band, in the order fought (the weapons in flight first).
            foreach (int band in log.Bands)
            {
                var table = new Table { Part = part, Title = BandTitle(band, real, range, p) };
                part = null;
                foreach (ParsedRow row in rows.Where(r => r.Band == band).OrderBy(r => Math.Max(0, PhaseOrder.IndexOf(r.Phase))))
                    table.Rows.Add(Tell(p, log, row, band));
                List<int> home = p.Events.Where(e => e.Band == band && e.Kind == 'H').Select(e => e.Unit).ToList();
                if (home.Count > 0)
                    table.Lines.Add($"Gone home: {Listed(p, home)}.");
                // ((0.26, auto-resolve 10c)A carrier's aircraft back in the fight, armed again on her deck.)
                List<int> back = p.Events.Where(e => e.Band == band && e.Kind == 'A').Select(e => e.Unit).ToList();
                if (back.Count > 0)
                    table.Lines.Add($"Back from rearming: {Listed(p, back)}.");
                // ((0.26, auto-resolve step 7) Withdrew, scattered, missed its chance: in the band it happened after.)
                foreach (var (kind, label) in new[] { ('B', "Withdrew"), ('P', "Scattered"), ('M', "Missed its chance") })
                {
                    List<int> those = p.Events.Where(e => e.Band == band && e.Kind == kind).Select(e => e.Unit).ToList();
                    if (those.Count > 0)
                        table.Lines.Add($"{label}: {Listed(p, those)}.");
                }
                // ((0.26, auto-resolve step 5) Silent units that switched their radars on in the band, ours and the enemy's.)
                List<int> radars = p.Events.Where(e => e.Band == band && e.Kind == 'R').Select(e => e.Unit).Distinct().ToList();
                if (radars.Count > 0)
                    table.Lines.Add($"Radars on: {Listed(p, radars)}.");
                List<int> quiet = p.Events.Where(e => e.Band == band && e.Kind == 'Q').Select(e => e.Unit).Distinct().ToList();
                if (quiet.Count > 0)
                    table.Lines.Add($"Radars off: {Listed(p, quiet)}.");
                if (table.Rows.Count == 0 && table.Lines.Count == 0)
                    table.Lines.Add("Nothing fired.");
                view.Tables.Add(table);
            }
            return view;
        }

        // "100 nm, long range"; the weapons in flight as the battle was left.
        // ((0.26, auto-resolve 10d G) A band whose range wasn't where the forces were (`real`, RealOf): "143 nm to the nearest enemy held,
        // stand-off range", or "No contact held".)
        // ((10d D) That enemy named (`p`, HeldName): "128 nm from Prj.1143 «Krechet» group, stand-off range".)
        private static string BandTitle(int band, Dictionary<int, (double Nm, int Unit, int Group)> real = null, Func<int, double> range = null, Parsed p = null)
        {
            if (band == ExchangeLog.InFlightBand)
                return "Weapons in flight as we left";
            if (real != null && real.TryGetValue(band, out var held))
                return held.Nm < 0 ? "No contact held"
                    : p != null && HeldName(p, held) is string name ? $"{held.Nm:0} nm from {name}, {RangeName(held.Nm)}"
                    : $"{held.Nm:0} nm to the nearest enemy held, {RangeName(held.Nm)}";
            // ((0.26, auto-resolve step 6) By its range (ExchangeLog.NmOf, a saved 4-band report's too), named as RangeName says.)
            // ((10d G) The range it was fought at, where its key can't say it: RangeOf.)
            double nm = range?.Invoke(band) ?? ExchangeLog.NmOf(band);
            return double.IsNaN(nm) ? "?" : $"{nm:0} nm, {RangeName(nm)}";
        }

        // (0.26, auto-resolve step 6) A band's range in words: beyond 100 nm the opening stand-off band, from 50 nm long range, from 20
        // medium, from 6 short, else close (100 long, 60 long, 40 and 25 medium, 12 short, 3 close).
        public static string RangeName(double nm) =>
            nm > WeaponExchange.BandNm[0] + 1e-9 ? "stand-off range" : nm >= 50 ? "long range" : nm >= 20 ? "medium range" : nm >= 6 ? "short range" : "close range";


        private sealed class ParsedRow
        {
            public int Band, Shooter, Weapon, Rounds;
            public char Phase;
            public string Side;
            public readonly List<(char Fate, int Target, int By, int Weapon, int Count)> Results = new List<(char, int, int, int, int)>();
            // ((0.26, battle viewer redesign) What its salvos were fired at; none in a row saved before.)
            public readonly List<int> Aims = new List<int>();
        }

        private static ParsedRow ParseRow(string line)
        {
            string[] f = line.Split(';');
            if (f.Length < 7 || f[1].Length == 0)
                return null;
            var row = new ParsedRow { Band = Int(f[0]), Phase = f[1][0], Shooter = Int(f[2]), Weapon = Int(f[3]), Rounds = Int(f[4]), Side = f[5] };
            foreach (string result in f[6].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] r = result.Split(':');
                if (r.Length < 5 || r[0].Length == 0)
                    continue;
                row.Results.Add((r[0][0], Int(r[1]), Int(r[2]), Int(r[3]), Int(r[4])));
            }
            if (f.Length > 7)
                row.Aims.AddRange(f[7].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(Int).Where(a => a >= 0));
            return row;
        }

        private static Row Tell(Parsed p, BattleLog log, ParsedRow row, int band)
        {
            string Weapon(int w) => w >= 0 && w < log.Weapons.Count ? log.Weapons[w] : "?";
            bool defence = row.Phase == 'D' || row.Phase == 'X';
            bool ours = row.Shooter >= 0 ? p.Units[row.Shooter].Side == p.Player : row.Side == p.Player;
            string weapon = Weapon(row.Weapon);
            var told = new Row
            {
                Ours = ours,
                Shooter = row.Shooter >= 0 ? Name(p, row.Shooter) : ours ? "Ours, in flight" : "The enemy's, in flight",
                Weapon = weapon,
                Fired = weapon == "CIWS" && row.Rounds == 0 ? "-" : row.Rounds.ToString(CultureInfo.InvariantCulture),
            };
            int Count(char fate) => row.Results.Where(r => r.Fate == fate).Sum(r => r.Count);
            // ((0.26, battle viewer) An attack's hits are the rounds that hit; those on a target already
            // gone (Overkill) are told on their own in its effect, "1 on a target already down", as the feed's card words it. A missile
            // defence's "hits" are the incoming missiles it stopped, as before.)
            int hits = row.Phase == 'X' ? Count('H') + Count('O') : Count('H');
            told.Hits = hits.ToString(CultureInfo.InvariantCulture);
            // Stopped: by what and whose; then those that missed.
            var stopped = new List<string>();
            if (!defence)
                foreach (var g in row.Results.Where(r => "SCGD".IndexOf(r.Fate) >= 0).GroupBy(r => (r.Fate, By: Key(p, r.By), r.Weapon)))
                {
                    int n = g.Sum(r => r.Count);
                    string by = Name(p, g.First().By);
                    // ((0.26, auto-resolve 10c) A torpedo decoyed names the ship's decoy: "2 decoyed by Nixie (towed decoy) (Perry)".)
                    string decoy = Weapon(g.Key.Weapon);
                    bool torpedoDecoy = decoy == WeaponName(null, ExchangeLog.NoisemakerKey) || decoy == WeaponName(null, ExchangeLog.TowedDecoyKey);
                    // ((0.26, auto-resolve 10d D) A missile decoyed by what: "1 jammed (Kara)" (her ECM), "3 decoyed by chaff (Kara)".)
                    stopped.Add(g.Key.Fate == 'D' ? torpedoDecoy ? $"{n} decoyed by {decoy} ({by})" : $"{n} {DecoyedBy(decoy)} ({by})" : $"{n} {Weapon(g.Key.Weapon)} ({by})");
                }
            int missed = Count('M');
            // ((10d D) Those at an aircraft that would have hit but for its countermeasures, a defence's SAMs too: "3 missed (1 jammed, 1
            // decoyed by flares)"; a defence row says only those.)
            var countered = row.Results.Where(r => r.Fate == 'M' && r.Weapon >= 0).GroupBy(r => DecoyedBy(Weapon(r.Weapon))).Select(g => $"{g.Sum(r => r.Count)} {g.Key}").ToList();
            if (!defence && missed > 0)
                stopped.Add(countered.Count == 0 ? $"{missed} missed" : $"{missed} missed ({string.Join(", ", countered)})");
            else if (defence && countered.Count > 0)
                stopped.Add(string.Join(", ", countered));
            told.Stopped = stopped.Count == 0 ? "-" : string.Join(", ", stopped);
            // Effect: a missile defence's missiles stopped; else what each hit did to its target in this band.
            if (row.Phase == 'X')
            {
                told.Effect = hits == 0 ? "-" : $"{hits} incoming missile{(hits == 1 ? "" : "s")} stopped";
                return told;
            }
            var effects = new List<string>();
            foreach (var g in row.Results.Where(r => r.Fate == 'H' && r.Target >= 0 && r.Target < p.Units.Count).GroupBy(r => Key(p, r.Target)))
            {
                int n = g.Sum(r => r.Count);
                int first = g.First().Target;
                var target = p.Units[first];
                // (An unidentified flight hit: how many of its aircraft went down in the band.)
                if (g.Key.StartsWith("F"))
                {
                    int down = g.Select(r => r.Target).Distinct().Count(u => p.Events.Any(e => e.Band == band && e.Kind == 'L' && e.Unit == u));
                    string flightState = down > 0 ? $"{down} shot down" : "hit";
                    effects.Add($"{Name(p, first)}: {flightState}{(n > down && down > 0 ? $" ({n} hits)" : "")}");
                    continue;
                }
                bool lostHere = p.Events.Any(e => e.Band == band && e.Kind == 'L' && e.Unit == first);
                int? percent = p.Events.Where(e => e.Band == band && e.Kind == 'D' && e.Unit == first).Select(e => (int?)e.Percent).LastOrDefault();
                string state = lostHere ? target.Kind == 'A' ? "shot down" : target.Kind == 'L' ? "destroyed" : "sunk"
                    : percent != null ? target.Side == p.Player ? $"damaged {percent} %" : "damaged"
                    : "hit";
                effects.Add($"{Name(p, first)} {state}{(n > 1 ? $" ({n} hits)" : "")}");
            }
            string overkill = Overkill(p, row);
            if (overkill.Length > 0)
                effects.Add(overkill);
            told.Effect = effects.Count == 0 ? "-" : string.Join("; ", effects);
            return told;
        }

        // ((0.26, battle viewer) The rounds of a row that arrived on a target already gone (Overkill):
        // "1 on a target already down" (sunk, destroyed, by the target's kind; "targets already gone" for several taking different words); ""
        // when none.
        private static string Overkill(Parsed p, ParsedRow row)
        {
            int n = row.Results.Where(r => r.Fate == 'O').Sum(r => r.Count);
            if (n == 0)
                return "";
            List<int> targets = row.Results.Where(r => r.Fate == 'O' && r.Target >= 0 && r.Target < p.Units.Count).Select(r => r.Target).Distinct().ToList();
            // (By the word each kind takes, so a ship and a submarine are "sunk" alike.)
            List<string> words = targets.Select(t => p.Units[t].Kind switch { 'A' => "down", 'L' => "destroyed", _ => "sunk" }).Distinct().ToList();
            string gone = words.Count == 1 ? words[0] : "gone";
            return $"{n} on {(targets.Count > 1 ? "targets" : "a target")} already {gone}";
        }

        // --- Elsewhere -----------------------------------------------------------------------------------------------------------

        // The report's one line, for the "While you were away" report (package E), its full report a click away (the battle record,
        // CampaignState.Reports, by EngagementId): "Victory 40 nm from Sasebo (auto-resolved): we lost 1, the enemy 4." Its losses as the
        // report lists them (under the fog, only what we saw).
        public static string OneLine(BattleReport report)
        {
            if (report?.Player == null)
                return null;
            int ours = report.Player.LossCount, theirs = report.Enemy?.LossCount ?? 0;
            string what = report.IsStrike ? $"{(report.MissileStrike ? "Missile" : "Air")} strike on {report.StrikeOn ?? report.Where}" : $"{report.Outcome} {report.Where}";
            string how = report.AutoResolved ? " (auto-resolved)" : report.Settled != null ? " (left early, the rest auto-resolved)" : "";
            return $"{what}{how}: we lost {(ours == 0 ? "nothing" : ours.ToString(CultureInfo.InvariantCulture))}, the enemy {(theirs == 0 ? "nothing" : theirs.ToString(CultureInfo.InvariantCulture))}.";
        }

        // How an auto-resolved battle's exchange went, at the end of its line in the message feed (Battles.Apply), or null when nothing
        // was fired: "Salvos: we fired 12, 4 hit; the enemy fired 16 at us, 11 stopped, 5 hit." Rounds of attack
        // (air-to-air missiles, strikes, missiles, torpedoes, anti-submarine weapons, weapons in flight; not guns nor the defences): ours
        // and how many hit; the enemy's, how many our defences stopped and how many hit.
        public static string FeedLine(BattleLog log, string player)
        {
            if (log == null)
                return null;
            int ourFired = 0, ourHits = 0, theirFired = 0, theirStopped = 0, theirHits = 0;
            Parsed p = Parse(log, player);
            foreach (ParsedRow row in log.Rows.Select(ParseRow).Where(r => r != null && "ASMTWF".IndexOf(r.Phase) >= 0))
            {
                bool ours = row.Shooter >= 0 ? row.Shooter < p.Units.Count && p.Units[row.Shooter].Side == player : row.Side == player;
                // (A round on a target already gone is no hit.)
                int hits = row.Results.Where(r => r.Fate == 'H').Sum(r => r.Count);
                int fired = Math.Max(row.Rounds, row.Results.Sum(r => r.Count));
                if (ours)
                {
                    ourFired += fired;
                    ourHits += hits;
                }
                else
                {
                    theirFired += fired;
                    theirHits += hits;
                    theirStopped += row.Results.Where(r => "SCGD".IndexOf(r.Fate) >= 0).Sum(r => r.Count);
                }
            }
            if (ourFired + theirFired == 0)
                return null;
            var parts = new List<string>();
            if (ourFired > 0)
                parts.Add($"we fired {ourFired}, {ourHits} hit");
            if (theirFired > 0)
                parts.Add($"the enemy fired {theirFired} at us, {theirStopped} stopped, {theirHits} hit");
            return $"Salvos: {string.Join("; ", parts)}. The battle report has every salvo (Victory panel, Battles).";
        }
    }
}
