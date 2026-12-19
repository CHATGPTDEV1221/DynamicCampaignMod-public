using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Game.Battle
{
    // Writes a battle as a Sea Power mission file (format: missions/Demo/MissionFileInformation.ini):
    // - the map centred on the contact, at the campaign's date and time (UTC, "Z"), in the weather of the place
    //   and season (Core/Sim/Weather: sea state, wind, clouds, rain, snow, fog, thunderstorms);
    // - the player's units as Taskforce1, the enemy's as Taskforce2, each at its start (GeoPosition), on its
    //   heading, ships at Ahead Standard ((0.23) the AI's at their battle orders' telegraph, BattleUnit.Telegraph), with the
    //   first waypoint chosen on the deployment screen;
    // - each unit carries its BattleUnit tag as CampaignTag, to be found again after the battle;
    // - emissions: the player's units start in EMCON (radars off). The enemy's radars are left to the game's
    //   battle AI, which decides for itself (non-player forces only): its formations sweep with one ship's
    //   radar (air every 10 min, surface every 5), and every unit goes active once it has a threat, silent
    //   again 5 minutes after the last one (AI.CheckForRaiseAlert, UnitFormation.CheckForRadarScan); (0.23) an attacking
    //   group's ships start with theirs on (BattleUnit.Radars, RadarsActive), the game's AI still free to switch them;
    // - task forces sail in formation unless the player chose dispersed: a Loose formation (the leader first)
    //   whose escorts keep the stations of the task force's formation, turning with the leader (per escort
    //   StationPosition=<starboard>,0,<ahead> in game units, 27.56 a nm, and RotatesWithLeader=True). The
    //   game puts the escorts onto their stations at the start (OverrideSpawnPositions), unless one starts
    //   away from its station (outside its zone or on land there): then each starts at its GeoPosition and the
    //   formation's escorts sail to their stations;
    // - each flight (or airfield sortie) flies as one group: a Vic formation on its leader, 0.1 nm apart;
    // - the enemy carries on with its campaign mission (Battles.MissionOf): a waypoint at the group it was sent
    //   after, its patrol point, the base it lands at, or along its course; its aircraft with the game's MissionType ((0.23) by
    //   their task: AntiAir for its fighters, AntiShip for its strikes at ships, AntiGround for those at a base, none for a search);
    //   (0.23) its groups' leaders and submarines sail their battle orders' ways on deep water (Core/Sim/BattleOrders.Plot), the
    //   whole way, then their loop round and round (Way, WriteHolds); a blockade's, a hunt's or a port's approaches' leader charges
    //   once its side has found one of our ships or submarines (WriteCharges);
    // - bases' defences ashore as land units ([TaskforceNLandUnitM], GeoPosition=lat,lon,low: on the ground), standing;
    // - a ship renamed in campaign.json (Hull.Renamed: USS Midway on a Kitty Hawk-class hull) under its name
    //   ([Language_en] <section>NameOverride and ShortNameOverride, as the game's missions rename ships; and once more under
    //   [Language_<the game's language>] when it is not English, where alone the game reads them then: Write's note);
    // - a carrier whose air wing the campaign changed (campaign.json "airWings") flies that wing (CustomAirGroup); (0.22) one
    //   short of aircraft flies those it has left, and its flight deck's magazine is as the campaign has it
    //   (FlightDeck_AmmoCapacity and its accountable categories, when not full: Core/Sim/CarrierWings); (0.23) an enemy CVS with
    //   fixed-wing aircraft (a Kiev) its wing whole too, striking with what it has (AllowPartialAirstrikes); (0.25: the
    //   same for carriers) a carrier of the player's with its armed, held flights ready on its deck (BattleUnit.ParkedReady), as a
    //   field's: aboard in its wing lines, a ready-up task each (FlightDeck_ReadyUpTask), their load on top of its magazine;
    // - (0.25: the Midway had a Japanese voice in battle) each taskforce under its ships' nation (Taskforce1_Nation),
    //   each ship under its variant's flag and voice (no Nation key; a hull-less one of a many-flagged class as one of its own flag's);
    // - each ship sails as its named hull (VariantReference) with the loadout of the campaign's year, and with
    //   what it has left aboard: per weapon system sections [<unit>_<WeaponSystemN>] as the game's mission
    //   editor writes them (magazine Ammunition<i>_Count, mount InternalAmmoCount, launcher LoadedAmmunitions);
    // - convoys run: a trigger per merchant, once its side detects an enemy ship ((0.24.3) not a submarine) within 20 nm of it (0.24.1, B2), breaks the convoy's formation and
    //   sends the merchant at flank speed along its way ((0.23) on deep water: Battles.Scatter, BattleOrders.FleeWay; from where it
    //   is then: RerouteOf); (0.24.3) switched off (Battles.ConvoysScatter): the merchants keep together with their escort, which
    //   holds the game's ASW station (StationRole=ASW);
    // - (0.20, Core/Sim/BattleOrders; the AI only, the player controls its ships) the AI's groups with no business fighting
    //   (under Avoid contact, lone ships in transit, convoys, heading home, scouts) break away:
    //   their weapons and radars stay the battle AI's (no doctrine changed), and a trigger a group, once the AI sees us or is
    //   under attack (WriteRetreats), sends its ships at flank speed ((0.23) on the deep way out they sail from the start, for
    //   their group's anchor at its end, not the game's straight leg to it), each group's anchor as the game's gameplay anchor
    //   ([GameplayAnchors], Side=Red: Taskforce2; as campaigns/pacific-strike-task-force "10 Vengeance at Luzon");
    // - (0.25, Battle AI overhaul, package A) with the battle AI on (Write's `commanded`), the charges and withdrawals of the groups its
    //   commander drives are written disabled (Disabled=True: it decides them every minute, Core/BattleAI/BattleCommander, Battle/
    //   BattleSession.Commander, which enables them again, the classic battle, should it fail); the mission is otherwise the classic one;
    // - (0.23: the game's airbase assets used in battles) each airfield of the plan
    //   (Core/Sim/BattleFields) as a land unit of its side's taskforce after its defences, as the game's missions write theirs
    //   (Senkaku Run's): its airbase and variant, its holder's flag (Nation), under its base's name, on the ground on its runway's
    //   heading; CustomAirGroup=True with (0.23: allied aircraft rearm during the battle as in the normal
    //   game) its parked aircraft by type, "<type>=Default,<n>,Trained" ((0.25, package I) its nation's crews) (BattleUnit.ParkedIds; untagged: a mission can't start a
    //   campaign aircraft on a deck), its deck AI off for the player's fields only (FlightDeckAIDisabled; 0.24.3: the game's airbase
    //   AI on for the enemy only: the AI side's launch CAP, AEW, patrols and strikes, BattleFields.DeckAiOn), its magazine from its base's stocks (BattleFields.Keys), and
    //   known to the other side (SpottedBy its taskforce: fields are known places, and an enemy raid strikes only what its side
    //   has found). Each aircraft homed on one has it as its HomeBase (BattleUnit.HomeTag; the game resolves it once every unit is
    //   loaded, SceneCreator.RebaseAircraft); (0.25, battle fixes item 3) a carrier's flight has her Vessel section so. Fields set
    //   off no trigger (a convoy's scatter, the AI's retreat);
    // - (Allied battle AI, package 1) with the battle AI on and a unit of the player's side outside his
    //   command written (BattleUnit.Allied, Core/Sim/BattleSides), a third side, Taskforce3: the allied units as an AI side's (no EMCON
    //   forced, no ready-up tasks, their fields' deck AI on, Ahead Standard), friendly to the player and sharing its sensor picture
    //   with him, hostile to the enemy. The game then needs every side named (WriteSides: [Sides], [Relations], [SensorSharing], as
    //   its SceneCreator.CreateTaskforces and SideRelations.LoadFromIni read them). Without one the file is the two-sided one, to the
    //   byte.
    internal static partial class MissionWriter
    {
        // What the writer needs to know of ship types (the game's unit catalog; none offline).
        internal interface IShipStores
        {
            // The loadout a ship sails with (its own `loadout`, else its type's of the year), or null for the default one.
            string Loadout(string unitIni, string loadout);
            // Keys to write, per weapon system section, for a ship in `loadout` with only `aboard` left. ((Custom weapons, CS-rules R10) `fit`:
            // hers (null: the standard one); with one, every pool is written from what is aboard: Core/Data/StoreLayout.FitKeys.)
            IEnumerable<(string WeaponSystem, string Key, string Value)> Depleted(string unitIni, string loadout, IReadOnlyDictionary<string, int> aboard, ShipFit fit);
            // A ship's air wing as the campaign changed it (campaign.json "airWings"; 0.22: a named ship's own, by its hull's name),
            // or (0.22: carriers' aircraft losses persist) cut down to the aircraft its wing has left: its lines in full;
            // null if the game's own is flown (Core/Sim/CarrierWings.Lines). (0.23) `whole`: its lines while whole too. (0.25) `ready`:
            // its armed flights ready on its deck (BattleUnit.ParkedReady), aboard in the battle.
            IReadOnlyDictionary<string, string> AirWing(string unitIni, Hull hull, bool whole = false, IReadOnlyCollection<ParkedReady> ready = null);
            // (0.25, package I) Any other ship's aircraft (a destroyer's helicopters) as the game would load them for `variant`, for
            // their crews (Core/Sim/CarrierWings.ShipLines); null: none, or not known (the game's own, as before).
            IReadOnlyDictionary<string, string> ShipAirGroup(string unitIni, Hull hull, string variant);
            // (0.23: partial strikes allowed) Whether it strikes with what it has: a CVS whose air group has fixed-wing
            // aircraft (CarrierWings.FliesJets; the enemy's only, WriteUnit).
            bool PartialStrikes(string unitIni, Hull hull);
            // (0.22: ordnance drawn from the carrier's magazine) Its flight deck's magazine as a mission sets it, when not
            // full (CarrierWings.DeckKeys); none when full. (0.25) `ready`: its armed flights ready on its deck, their load on top
            // (CarrierWings.ReadyLoad), written then.
            IEnumerable<(string Key, string Value)> FlightDeck(string unitIni, Hull hull, IReadOnlyCollection<ParkedReady> ready = null);
            // Whether the game has this unit (0.22: a unit it doesn't have is left out of the battle, logged).
            bool Known(string unitIni);
        }

        // Ships, submarines and aircraft the game has (not its defences ashore, nor whales: their files aren't the units'); one
        // it hasn't goes into `leftOut`.
        private static bool Writable(BattleUnit unit, IShipStores stores, List<string> leftOut)
        {
            if (stores == null || unit.Kind == BattleUnitKind.Land || stores.Known(unit.UnitIni))
                return true;
            leftOut?.Add($"{unit.GroupName} ({unit.UnitIni}, {unit.Tag})");
            return false;
        }

        // (Allied battle AI, package 1) Whether the mission writes a unit (Writable, nothing noted): the session's test
        // of a unit as it settles whether the mission has an allied side (Core/Sim/BattleSides.Settle), the same as the writer's own.
        internal static bool Writes(BattleUnit unit, IShipStores stores) => Writable(unit, stores, null);

        private const string Player = "Taskforce1";
        private const string Enemy = "Taskforce2";
        // (Allied battle AI, package 1) The allied side's name in the mission (BattleSession finds its taskforce in the game by it), what
        // the game calls it where it names a side ([Language_en] Taskforce3=..., SideDisplayNames.Read: the source of a shared contact,
        // "Shared from Allied forces"), and the neutral side's, the game's own default for a mission without [Sides] (SceneCreator:
        // NeutralTaskforce, "Neutral"), which the merchants', fishing boats', whales' and airliners' keys are written under (WriteNeutrals).
        internal const string Allied = "Taskforce3";
        internal const string AlliedName = "Allied forces";
        private const string Neutral = "Neutral";

        // A taskforce's units by kind, in the order written: ships, submarines, aircraft, land units ((0.23) its fields among them,
        // after its defences), and the section name of each kind.
        private static readonly BattleUnitKind[] Kinds = { BattleUnitKind.Ship, BattleUnitKind.Submarine, BattleUnitKind.Aircraft, BattleUnitKind.Land };

        private static List<BattleUnit> OfKind(List<BattleUnit> units, BattleUnitKind kind) =>
            kind == BattleUnitKind.Land ? units.Where(u => u.Kind == BattleUnitKind.Land).Concat(units.Where(u => u.Kind == BattleUnitKind.Field)).ToList()
                : units.Where(u => u.Kind == kind).ToList();

        // (0.25, after the carrier air test) A taskforce's nation, the one it speaks with: its first ship's flag (the first written,
        // the game's first vessel), else its first submarine's, aircraft's, then land unit's or field's (an allied base's flag only for a
        // side with nothing else in the battle); null with none.
        internal static string TaskforceNation(IEnumerable<BattleUnit> units)
        {
            List<BattleUnit> all = units.ToList();
            return Kinds.Select(kind => OfKind(all, kind).FirstOrDefault(u => !string.IsNullOrEmpty(u.Nation))?.Nation).FirstOrDefault(n => n != null);
        }

        private static string Category(BattleUnitKind kind) =>
            kind == BattleUnitKind.Ship ? "Vessel" : kind == BattleUnitKind.Submarine ? "Submarine" : kind == BattleUnitKind.Land ? "LandUnit" : "Aircraft";

        private const int AheadStandard = 3, Flank = 5;
        // Game units (Unity metres) in a nautical mile.
        private const double UnitsPerNm = 27.559496;

        // (Pure but for its files, 0.22: compiled into the Core tests too, MissionWriterTests, to read what it writes as the
        // game does. `leftOut`: the units the game doesn't have, left out of the battle.)
        // (0.25, Battle AI overhaul, package A) `commanded`: with the battle AI on (Session.ModOptions.BattleAi), the AI's groups its
        // commander drives (Core/BattleAI/BattlePictures.Commanded, by GroupId): their charges and withdrawals are the commander's
        // decisions, their triggers written disabled (a Disabled=True line each, the rest of the mission the classic one: the classic
        // battle's fallback should the commander fail, BattleSession.Commander). Null: the classic battle, every trigger as before.
        // ((1.0.5 fix, a game not in English) `language`: the game's language when it is not English ("de", "ru": the session passes
        // LanguageResourceHandler's). The mission's texts are English and written under [Language_en]; most of the game's readers fall back
        // to that section, but a unit's NameOverride and ShortNameOverride and the mission's Name and Description are read from
        // [Language_<current>] ALONE (SceneCreator: ini.readValue("Language_" + Language, ...), no fallback), so in a German or Russian
        // game Midway fought as "Kitty Hawk-Klasse" and every airfield under its model's name. The whole section is therefore written a
        // second time under the game's language (whole, not the four keys: the game's event log reads every text from that section once
        // it exists). Null or "en": the file exactly as before.)
        public static string Write(BattlePlan plan, string title, string folder, IShipStores stores = null, List<string> leftOut = null, ICollection<int> commanded = null,
            string language = null, BattleMode shared = BattleMode.Solo)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"battle_{plan.Engagement.Id}.ini");
            // A shared battle never sends friendly units to a third, AI-controlled
            // task force, even when rebuilding an earlier deployment preview.
            if (shared != BattleMode.Solo) BattleSides.Unmark(plan);
            // The contact briefing as the battle's own (the game reads a mission's MissionBriefingLeftPane, a rooted path
            // allowed, and shows it on its paper from the pause menu's Briefing, and at the start where the game shows one).
            string briefing = null;
            if (plan.Briefing != null && shared == BattleMode.Solo)
            {
                string folderOfBriefing = Path.Combine(folder, $"battle_{plan.Engagement.Id}_briefing");
                Directory.CreateDirectory(folderOfBriefing);
                briefing = Path.Combine(folderOfBriefing, "BriefingText_en.xml");
                File.WriteAllText(briefing, BriefingPaper.Body(plan.Briefing, BriefingPaper.MissionFontSize), new UTF8Encoding(false));
            }
            File.WriteAllText(path, Text(plan, title, stores, briefing, leftOut, commanded, language, shared == BattleMode.Opposed), new UTF8Encoding(false));
            return path;
        }

        private const string English = "[Language_en]";

        private static string Text(BattlePlan plan, string title, IShipStores stores, string briefingFile, List<string> leftOut, ICollection<int> commanded,
            string language = null, bool opposed = false)
        {
            // (0.25, Battle AI overhaul, package A) A group the battle AI drives: none in the classic battle.
            bool Commanded(BattleUnit unit) => commanded != null && commanded.Contains(unit.GroupId) && unit.SideId != plan.Engagement.PlayerSideId;
            var ini = new StringBuilder();
            DateTime time = plan.Engagement.At;
            string playerSide = plan.Engagement.PlayerSideId;
            // (Not a unit the game doesn't have: Writable. Left out, it never comes into the battle, and the campaign keeps it.)
            List<BattleUnit> written = plan.Units.Where(u => Writable(u, stores, leftOut)).ToList();
            var writtenTags = new HashSet<string>(written.Select(u => u.Tag));
            // (Allied battle AI, package 1) The allied side: only with the battle AI on (`commanded`; off, the allied units are the
            // player's, as before) and a unit of his side outside his command written: Core's one answer (BattleSides.AlliedSide), which
            // the session settled the plan by before this (BattleSession.WriteMission, with Writes as its test of a unit). Each unit's
            // taskforce by who commands it (Core/Sim/BattleSides): the enemy's Taskforce2, the allies' Taskforce3, the player's own
            // Taskforce1. `taskforces`: those written, in the order of their sections, the allied one last so that the first two are as
            // they were.
            bool alliedSide = BattleSides.AlliedSide(plan, commanded != null, unit => writtenTags.Contains(unit.Tag));
            string TaskforceOf(BattleUnit unit) => unit.SideId != playerSide ? Enemy : alliedSide && unit.Allied ? Allied : Player;
            string[] taskforces = alliedSide ? new[] { Player, Enemy, Allied } : new[] { Player, Enemy };
            // ((Rework G8) A SEAL insertion, with one of its boats written: MissionWriter.Insertion.)
            Insertion job = plan.Engagement.Insertion is Insertion insertion && written.Any(u => insertion.Boats.Contains(u.Tag)) ? insertion : null;

            // The briefing (the game shows it before the battle): the contact briefing (its paper, and its situation and
            // mission as the description), the Admiralty's orders it bears on, and their objectives (Admiralty.Brief).
            List<BattleObjective> objectives = plan.Objectives.Where(o => o.UnitTags.Count > 0).ToList();
            if (opposed) objectives.Clear();
            int languageStart = ini.Length;
            ini.AppendLine("[Language_en]");
            ini.AppendLine($"Name={IniText.Value(title)}");
            string summary = plan.Briefing == null ? ""
                : " " + string.Join(" ", plan.Briefing.Sections.Where(s => s.Title == "SITUATION" || s.Title == "MISSION").SelectMany(s => s.Lines)
                    .Where(l => !l.StartsWith("Admiralty order: ")).Select(OneLine));
            // The Admiralty's orders in full (the paper gives their titles only).
            string orders = string.Concat(plan.Briefings.Select(b => " " + OneLine(b)));
            if (opposed) summary = orders = "";
            // (Every free text as one value the game reads whole: IniText, 0.22; the briefing's semicolons cut it short.)
            // (The campaign's one way of writing times, 0.22: TimeText.)
            string description = $"Dynamic campaign battle, {TimeText.Dated(time)}.{summary}{orders}";
            ini.AppendLine($"Description={IniText.Value(description)}");
            if (briefingFile != null)
                ini.AppendLine($"MissionBriefingLeftPane={briefingFile}");
            foreach (BattleObjective objective in objectives)
                ini.AppendLine($"Objective_{objective.Key}={OneLine(objective.Text)}");
            // ((Rework I4) Their messages to the player, by key, "TITLE|text|button".)
            foreach (BattleObjective objective in objectives.Where(o => o.Message != null))
                ini.AppendLine($"{MessageKey(objective)}={string.Join("|", objective.Message.Split('|').Select(OneLine))}");
            // ((Rework P7, package U, D2) And a Hold objective's failure message ("PORT LOST").)
            foreach (BattleObjective objective in Failing(objectives, writtenTags).Where(o => o.FailMessage != null))
                ini.AppendLine($"{FailMessageKey(objective)}={string.Join("|", objective.FailMessage.Split('|').Select(OneLine))}");
            if (job != null)
                WriteInsertionTexts(ini, job);
            // (Ships renamed in the campaign, their names here too, once their sections are known: below.)
            int languageEnd = ini.Length;
            var renamed = new StringBuilder();
            ini.AppendLine();
            ini.AppendLine("[Environment]");
            ini.AppendLine($"Date={time.Year},{time.Month},{time.Day}");
            ini.AppendLine($"Time={time.Hour},{time.Minute}");
            ini.AppendLine("ConvertTimeToLocal=False");
            BattleWeather weather = plan.Weather;
            ini.AppendLine($"SeaState={weather?.SeaState ?? 3}");
            ini.AppendLine($"Clouds={weather?.Clouds ?? "Scattered"}");
            ini.AppendLine($"WindDirection={weather?.WindFrom ?? "NE"}");
            if (!string.IsNullOrEmpty(weather?.Special))
                ini.AppendLine($"Weather={weather.Special}");
            ini.AppendLine($"MapCenterLatitude={F(plan.Engagement.Point.Lat)}");
            ini.AppendLine($"MapCenterLongitude={F(GeoPoint.Lon180(plan.Engagement.Point.Lon))}");
            ini.AppendLine();

            var sections = new StringBuilder();
            var mission = new StringBuilder();
            mission.AppendLine("[Mission]");
            mission.AppendLine("Difficulty=1");
            mission.AppendLine($"PlayerTaskforce={Player}");
            mission.AppendLine($"EnemyTaskforce={Enemy}");
            // (0.25, after the carrier air test: the Midway had a Japanese voice in battle) Each taskforce's nation, its
            // ships' (TaskforceNation), as the game's missions write it ("Taskforce1_Nation=Soviet"; SceneCreator reads it before any unit
            // loads, Taskforce.SetNation): without it the game took the first unit it loaded, an allied field's or base's land unit as
            // likely as a ship. It voices the taskforce's own reports (EventLog: new intelligence; a trigger's message) and picks the
            // music (NATO or Warsaw Pact). The contact reports' voice is the game's Taskforce.VoiceoverNation, its first land unit's
            // before any ship's: put right in our battles by Game/Patches/TaskforceVoicePatch.
            foreach (string taskforce in taskforces)
                if (TaskforceNation(written.Where(u => TaskforceOf(u) == taskforce)) is string nation)
                    mission.AppendLine($"{taskforce}_Nation={nation}");
            // Convoys' merchants run once their side detects an enemy ship or submarine within Battles.ScatterNm of them (Battles.Scatter);
            // (0.24.1, B2) none to detect (only aircraft against them): no trigger.
            List<BattleUnit> fleeing = written.Where(u => u.FleeWay?.Count > 0 && BattleOrders.ScatterThreats(written, u).Count > 0).ToList();
            // The AI's groups that break away withdraw once it knows we are there (BattleOrders.Give): (0.23) a trigger for the ships of
            // each group on its way, and one for each ship on a way of its own (WriteRetreats).
            // ((0.25, Battle AI overhaul) A group the battle AI drives has its written disabled: WriteRetreats.)
            // (Allied battle AI, package 2) The three lists of the classic battle's triggers below (the withdrawals, the holds that take a
            // loop up, the charges) are the enemy's units' alone (`u.SideId != playerSide`), never an allied group's, though it has battle
            // orders too once its mission is settled (Core/Sim/BattleOrders.Allies): the game's retreat anchors are the enemy side's only
            // ([GameplayAnchors] Side=Red), these triggers ask what Taskforce2 has detected, and the allied side has no classic battle to
            // fall back to. An allied unit's way, telegraph and radars are written in its own section (WriteUnit, the AI branch); its
            // leader that sails a way before its loop loiters at the way's end (Way: its loop is a trigger's) until its commander has
            // its helm, from the battle's first look on. Should that commander fail, the allies fight under the game's own unit AI on
            // the way written. A convoy's scatter is no such trigger: an allied merchant keeps its own (WriteScatter, package 1).
            if (opposed) fleeing.Clear();
            List<BattleUnit> retreating = written.Where(u => !opposed && u.Retreats && u.Anchor.HasValue && u.SideId != playerSide).ToList();
            List<List<BattleUnit>> withdrawals = Withdrawals(retreating);
            // (0.23) The AI's units that sail a way before their loop take it up near the way's end (WriteHolds): a trigger each, and
            // one for each ship after a leader in its formation, by its unit's tag (a scatter disables those of the merchants it sends
            // off: their loop mustn't call them back; a group that runs has none, its way leading out).
            List<List<BattleUnit>> holding = written.Where(u => !opposed && u.SideId != playerSide && Way(u, plan.Engagement.Point).Hold != null)
                .Select(u => new[] { u }.Concat(u.Kind != BattleUnitKind.Ship ? Enumerable.Empty<BattleUnit>()
                    : written.Where(o => o != u && o.Kind == BattleUnitKind.Ship && o.SideId == u.SideId && o.GroupId == u.GroupId)).ToList())
                .ToList();
            // (0.25) A group whose leader is re-aimed (BattleOrders.ReAims) has a second trigger on the detection of our ships
            // and submarines alone (WriteRetreats): its first may fire on one of our aircraft seen, or a weapon of a boat it hasn't
            // found, with nothing on its table to turn from; the second re-aims it once its side finds that boat.
            List<BattleUnit> found = written.Where(u => u.SideId == playerSide && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).ToList();
            List<List<BattleUnit>> refinding = found.Count == 0 ? new List<List<BattleUnit>>()
                : withdrawals.Where(w => w[0].Run == null && w.Any(BattleOrders.ReAims)).ToList();
            // ((Rework P7, package U, D2) The objectives' triggers: one each, and one more for each that can fail (Failing).)
            int objectiveTriggers = objectives.Count + Failing(objectives, writtenTags).Count;
            int retreat = withdrawals.Count + refinding.Count, holdsFrom = objectiveTriggers + fleeing.Count + retreat + 1;
            List<BattleUnit> takers = holding.SelectMany(lead => lead).ToList();
            Dictionary<string, string> holdOf = Enumerable.Range(0, takers.Count).ToDictionary(i => takers[i].Tag, i => $"Trigger{holdsFrom + i}");
            // (0.23: blockade and hunt groups charge what they detect) The AI's charging groups charge once their side finds one
            // of our ships or submarines (WriteCharges): a trigger for the leader, and one for each ship after it, as the holds'.
            // ((0.25, Battle AI overhaul) A group the battle AI drives has its written disabled: WriteCharges.)
            List<BattleUnit> targets = written.Where(u => u.SideId == playerSide && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine)).ToList();
            List<List<BattleUnit>> charging = opposed || targets.Count == 0 ? new List<List<BattleUnit>>()
                : written.Where(u => u.SideId != playerSide && u.Kind == BattleUnitKind.Ship && u.Charge != null)
                    .Select(u => new[] { u }.Concat(written.Where(o => o != u && o.Kind == BattleUnitKind.Ship && o.SideId == u.SideId && o.GroupId == u.GroupId)).ToList())
                    .ToList();
            int chargers = charging.Sum(lead => lead.Count);
            // ((The last three defenders revealed) The objectives whose last units are given to the player
            // (BattleObjective.RevealLast: a battle ashore's TakePort): a trigger each, numbered after every other (WriteReveals).
            List<BattleObjective> revealing = objectives.Where(o => o.RevealLast > 0 && o.UnitTags.Any(writtenTags.Contains)).ToList();
            int revealsFrom = objectiveTriggers + fleeing.Count + retreat + takers.Count + chargers + InsertionTriggers(job, stores) + 1;
            mission.AppendLine($"NumberOfTriggers={revealsFrom - 1 + revealing.Count}");
            string raftSection = null;
            // Where each campaign unit is written, for the objectives' triggers; (0.23) worked out first, for the aircraft's home fields
            // (HomeBase), written after them.
            var sectionOf = new Dictionary<string, string>();
            // ((Allied battle AI, package 1) And the taskforce each is written in, by tag: a carrier's search pairs are of hers.)
            var taskforceOfTag = new Dictionary<string, string>();
            foreach (string taskforce in taskforces)
            {
                List<BattleUnit> units = written.Where(u => TaskforceOf(u) == taskforce).ToList();
                foreach (BattleUnitKind kind in Kinds)
                {
                    List<BattleUnit> ofKind = OfKind(units, kind);
                    for (int i = 0; i < ofKind.Count; i++)
                    {
                        sectionOf[ofKind[i].Tag] = $"{taskforce}{Category(kind)}{i + 1}";
                        taskforceOfTag[ofKind[i].Tag] = taskforce;
                    }
                }
            }

            foreach (string taskforce in taskforces)
            {
                // ((Allied battle AI, package 1) `player`: the player's own taskforce, his to order (EMCON, ready-up tasks, the unit selected,
                // the SEAL team's raft); `allied`: the allies', an AI side's in the game as the enemy's is; `ours`: either, the player's
                // campaign side, deployed as he placed it on the deployment screen (a group dispersed there has no formation).)
                bool player = taskforce == Player, allied = taskforce == Allied, ours = taskforce != Enemy;
                List<BattleUnit> units = written.Where(u => TaskforceOf(u) == taskforce).ToList();
                // (0.22 R4) A spy ship (Core/Sim/SpyShips) in its side's taskforce, after its campaign ships: not a campaign unit.
                // ((Allied battle AI, package 1) One of the player's side in his own taskforce, as before: never the allies'.)
                List<WingSearch> searches = plan.Searches.Where(s => !opposed && s.Written && taskforceOfTag.TryGetValue(s.CarrierTag, out string hers) && hers == taskforce).ToList();
                List<NeutralUnit> spies = plan.Neutrals.Where(n => n.Kind == NeutralKind.Spy && n.SideId != null && (n.SideId == playerSide ? Player : Enemy) == taskforce
                                                                 && (stores == null || stores.Known(n.UnitIni))).ToList();
                // Selected at the start: the first ship, else the first submarine or aircraft.
                BattleUnit selected = player
                    ? units.FirstOrDefault(u => u.Kind == BattleUnitKind.Ship) ?? units.FirstOrDefault(u => u.Kind == BattleUnitKind.Submarine) ?? units.FirstOrDefault()
                    : null;
                var formations = new List<string>();
                foreach (BattleUnitKind kind in Kinds)
                {
                    List<BattleUnit> ofKind = OfKind(units, kind);
                    string category = Category(kind);
                    int extra = kind == BattleUnitKind.Ship ? spies.Count : 0;
                    // (0.24.3: enemy carriers search only) Their carriers' search pairs, written after the campaign aircraft.
                    int searchers = kind == BattleUnitKind.Aircraft ? searches.Sum(s => s.Count) : 0;
                    // ((Rework G8) A SEAL insertion's raft (ours) and patrol (theirs), after the spies: no campaign units.)
                    List<InsertionCraft> patrols = kind == BattleUnitKind.Ship && taskforce == Enemy ? InsertionPatrols(job, stores) : new List<InsertionCraft>();
                    int raft = kind == BattleUnitKind.Ship && player && job != null ? 1 : 0;
                    mission.AppendLine($"NumberOf{taskforce}{(kind == BattleUnitKind.Aircraft ? "Aircraft" : category + "s")}={ofKind.Count + extra + patrols.Count + raft + searchers}");
                    for (int i = 0; i < extra; i++)
                        WriteSpy(sections, $"{taskforce}{category}{ofKind.Count + i + 1}", spies[i], plan.Engagement.Point);
                    for (int i = 0; i < patrols.Count; i++)
                        WritePatrol(sections, $"{taskforce}{category}{ofKind.Count + extra + i + 1}", patrols[i], plan.Engagement.Point);
                    if (raft > 0)
                        WriteRaft(sections, raftSection = $"{taskforce}{category}{ofKind.Count + extra + 1}", job);
                    for (int i = 0; i < ofKind.Count; i++)
                    {
                        string section = sectionOf[ofKind[i].Tag];
                        if (ofKind[i].Hull is Hull hull && hull.Renamed && !string.IsNullOrEmpty(hull.Name))
                        {
                            renamed.AppendLine($"{section}NameOverride={OneLine(hull.Name)}");
                            renamed.AppendLine($"{section}ShortNameOverride={OneLine(Hull.ShortName(hull.Name))}");
                        }
                        // (0.23) A field under its base's name ("Misawa AB"), not the airbase's.
                        if (ofKind[i].Kind == BattleUnitKind.Field && !string.IsNullOrEmpty(ofKind[i].GroupName))
                        {
                            renamed.AppendLine($"{section}NameOverride={OneLine(ofKind[i].GroupName)}");
                            renamed.AppendLine($"{section}ShortNameOverride={OneLine(ofKind[i].GroupName)}");
                        }
                        // (0.23) An aircraft homed on a field written in its taskforce: that field as its home. ((0.25, battle fixes item 3)
                        // A carrier's flight: her Vessel section, as the enemy carriers' search pairs have theirs, so that the game gives it
                        // no other deck of her group, SearchForHomeBase.)
                        string homeBase = ofKind[i].Kind == BattleUnitKind.Aircraft && ofKind[i].HomeTag != null && sectionOf.TryGetValue(ofKind[i].HomeTag, out string field)
                                          && (field.StartsWith(taskforce + "LandUnit", StringComparison.Ordinal) || field.StartsWith(taskforce + "Vessel", StringComparison.Ordinal))
                                              ? field : null;
                        WriteUnit(sections, section, ofKind[i], player, select: ofKind[i] == selected, plan.Engagement.Point, stores, homeBase, plan.Searches.Where(s => !opposed && s.Written && s.CarrierTag == ofKind[i].Tag).ToList(),
                                  allied, alliedSide, opposed);
                    }
                    // (0.24.3) The search pairs after the campaign aircraft, each pair a group in a vic, home on its carrier.
                    int numbered = ofKind.Count;
                    if (kind == BattleUnitKind.Aircraft)
                        foreach (WingSearch search in searches)
                        {
                            var members = new List<string>();
                            for (int k = 0; k < search.Count; k++)
                            {
                                string section = $"{taskforce}{category}{++numbered}";
                                members.Add(section);
                                WriteSearch(sections, section, search, k, sectionOf[search.CarrierTag], plan.Engagement.Point);
                            }
                            if (members.Count > 1)
                                formations.Add($"{string.Join(",", members)}|{ControlMode}|{FormationName(search.GroupName, allied)}|Vic|0.1|OverrideSpawnPositions");
                        }
                    // Surface ships of a task force in formation (not submarines or aircraft).
                    // (Not one of ours dispersed: each group its own, BattlePlan.DispersedIds.)
                    // ((Allied battle AI, package 1) An allied group as he deployed it too: `ours`.)
                    // ((Allied battle AI, package 2) But an allied group with battle orders (Core/Sim/BattleOrders.Allies: every ship of it has
                    // its Intent, and a ship he dispersed its station) sails in formation under its own commander, whatever he chose on the
                    // deployment screen: its leader has the group's way and the battle commander steers a formation's leader. With no
                    // allied side nothing here differs: `allied` is false.)
                    bool Dispersed(IGrouping<int, int> group) =>
                        ours && (plan.Dispersed || plan.DispersedIds.Contains(group.Key)) && !(allied && group.All(i => ofKind[i].Intent != null));
                    if (kind == BattleUnitKind.Ship)
                    {
                        foreach (IGrouping<int, int> group in Enumerable.Range(0, ofKind.Count).GroupBy(i => ofKind[i].GroupId).Where(g => g.Count() > 1 && !Dispersed(g)))
                        {
                            string members = string.Join(",", group.Select(i => $"{taskforce}{category}{i + 1}"));
                            // The game teleports escorts onto their stations; not when one must start away from it.
                            string spawn = group.Any(i => ofKind[i].OffStation) ? "" : "|OverrideSpawnPositions";
                            formations.Add($"{members}|{ControlMode}|{FormationName(ofKind[group.First()].GroupName, allied)}|Loose|1{spawn}|RotateStationsWithLeader");
                        }
                    }
                    // Each flight (or airfield sortie) flies as one group, in a vic on its leader, as the game's
                    // missions write their flights.
                    if (kind == BattleUnitKind.Aircraft)
                    {
                        foreach (List<int> group in AircraftFormations(ofKind))
                        {
                            string members = string.Join(",", group.Select(i => $"{taskforce}{category}{i + 1}"));
                            formations.Add($"{members}|{ControlMode}|{FormationName(ofKind[group[0]].GroupName, allied)}|Vic|0.1|OverrideSpawnPositions");
                        }
                    }
                }
                if (taskforce == Enemy && InsertionHelicopter(job, stores) is InsertionCraft helicopter)
                {
                    mission.AppendLine($"NumberOf{taskforce}Helicopters=1");
                    WriteHelicopter(sections, $"{taskforce}Helicopter1", helicopter, plan.Engagement.Point);
                }
                mission.AppendLine($"{taskforce}_NumberOfFormations={formations.Count}");
                for (int i = 0; i < formations.Count; i++)
                    mission.AppendLine($"{taskforce}_Formation{i + 1}={formations[i]}");
            }
            WriteNeutrals(plan, mission, sections, stores);
            // (Allied battle AI, package 1) The sides, their relations and the sensor picture shared, before the units' sections; the
            // allied side's name with the mission's other texts.
            var sides = new StringBuilder();
            if (alliedSide)
            {
                renamed.AppendLine($"{Allied}={AlliedName}");
                WriteSides(sides);
            }
            WriteObjectives(objectives, sectionOf, sections, job);
            WriteScatter(fleeing, plan, sectionOf, sections, objectiveTriggers + 1, holdOf, TaskforceOf);
            WriteRetreats(withdrawals, retreating, plan, sectionOf, sections, objectiveTriggers + fleeing.Count + 1, refinding, found, Commanded);
            WriteHolds(holding, plan.Engagement.Point, sectionOf, sections, holdsFrom);
            WriteCharges(charging, targets, plan.Engagement.Point, sectionOf, sections, holdsFrom + takers.Count, holdOf, Commanded);
            if (job != null)
                WriteInsertion(sections, job, stores, sectionOf, raftSection, plan.Engagement.Point, holdsFrom + takers.Count + chargers);
            WriteReveals(revealing, sectionOf, sections, revealsFrom);

            ini.Insert(languageEnd, renamed.ToString());
            // ((1.0.5 fix, a game not in English) The section once more under the game's own language, line for line: Write's note. A
            // language code is letters only (the game's folders: language_de, language_ru ...); anything else is not written.)
            if (!string.IsNullOrEmpty(language) && !string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) && language.All(char.IsLetter))
            {
                int end = languageEnd + renamed.Length;
                string section = ini.ToString(languageStart, end - languageStart);
                ini.Insert(end, $"[Language_{language}]" + section.Substring(English.Length));
            }
            ini.Append(mission);
            ini.AppendLine();
            ini.Append(sides);
            ini.Append(sections);
            return ini.ToString();
        }

        // (Allied battle AI, package 1) A mission with an allied side, as game 0.9's loader reads sides (SceneCreator.CreateTaskforces,
        // SideRelations.LoadFromIni and LoadSensorSharing; a mission with a [Sides] section must list every side it uses):
        // - [Sides] Side1..4: the player's (the one [Mission] PlayerTaskforce names), the enemy's ([Mission] EnemyTaskforce: the game's
        //   Globals._enemyTaskforce, picked by that name among the AI sides), the allied one (any side neither the player's nor
        //   civilian is an AI side) and the neutral one, flagged Civilian (the side the neutral keys are read under, by the game's
        //   default name: no NeutralTaskforce key needed), neutral to every side whatever is listed;
        // - [Relations], a pair a line: unlisted, the player against an AI side is Hostile and AI against AI Friendly, so the allied
        //   side must be listed Friendly to the player and Hostile to the enemy, or it would fight him beside the enemy;
        // - [SensorSharing]: off unless listed, and only between Friendly sides: each then gets the other's tracks and its units.
        private static void WriteSides(StringBuilder ini)
        {
            ini.AppendLine("[Sides]");
            ini.AppendLine($"Side1={Player}");
            ini.AppendLine($"Side2={Enemy}");
            ini.AppendLine($"Side3={Allied}");
            ini.AppendLine($"Side4={Neutral}|Civilian");
            ini.AppendLine();
            ini.AppendLine("[Relations]");
            ini.AppendLine($"{Player},{Enemy}=Hostile");
            ini.AppendLine($"{Player},{Allied}=Friendly");
            ini.AppendLine($"{Enemy},{Allied}=Hostile");
            ini.AppendLine();
            ini.AppendLine("[SensorSharing]");
            ini.AppendLine($"{Player},{Allied}=True");
            ini.AppendLine();
        }

        // Each objective as the game's missions write theirs: a trigger that completes it when all its units are
        // destroyed, and the objective (score on completion, nothing on failure, not decided at mission end, main).
        private static void WriteObjectives(List<BattleObjective> objectives, Dictionary<string, string> sectionOf, StringBuilder ini, Insertion job = null)
        {
            if (objectives.Count == 0 && job == null)
                return;
            for (int i = 0; i < objectives.Count; i++)
            {
                BattleObjective objective = objectives[i];
                ini.AppendLine($"[Trigger{i + 1}]");
                ini.AppendLine($"Name={OneLine(objective.Text)}");
                ini.AppendLine("Condition_Condition1_Type=UnitDestroyed");
                ini.AppendLine($"Condition_Condition1_Units={string.Join(",", objective.UnitTags.Where(sectionOf.ContainsKey).Select(t => sectionOf[t]))}");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
                ini.AppendLine($"Action_ObjectivesCompleted={objective.Key}");
                // ((Rework I4) Its message to the player, as the game's missions write theirs (Action_<taskforce>_Message, the text a
                // [Language_en] key: MessageKey).)
                if (objective.Message != null)
                    ini.AppendLine($"Action_{Player}_Message={MessageKey(objective)}");
                // ((Rework P7, package U, D2) Held: its failure's trigger can no longer fire.)
                int fail = Failing(objectives, sectionOf.Keys).IndexOf(objective);
                if (fail >= 0)
                    ini.AppendLine($"Action_DisableTriggers=Trigger{objectives.Count + fail + 1}");
            }
            // ((Rework P7, package U, D2, as the game's missions write a defeat: UnitDestroyed, Action_ObjectivesFailed and the message) A Hold
            // objective failed when every one of its FailTags is destroyed ("PORT LOST"), its completion's trigger disabled then.)
            List<BattleObjective> failing = Failing(objectives, sectionOf.Keys);
            for (int k = 0; k < failing.Count; k++)
            {
                BattleObjective objective = failing[k];
                ini.AppendLine($"[Trigger{objectives.Count + k + 1}]");
                ini.AppendLine($"Name={OneLine(objective.Text)} (lost)");
                ini.AppendLine("Condition_Condition1_Type=UnitDestroyed");
                ini.AppendLine($"Condition_Condition1_Units={string.Join(",", objective.FailTags.Where(sectionOf.ContainsKey).Select(t => sectionOf[t]))}");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
                ini.AppendLine($"Action_ObjectivesFailed={objective.Key}");
                if (objective.FailMessage != null)
                    ini.AppendLine($"Action_{Player}_Message={FailMessageKey(objective)}");
                ini.AppendLine($"Action_DisableTriggers=Trigger{objectives.IndexOf(objective) + 1}");
            }
            ini.AppendLine($"[{Player}_Objectives]");
            foreach (BattleObjective objective in objectives)
                ini.AppendLine($"{objective.Key}={objective.Score},0,,Main");
            // ((Rework G8) A SEAL insertion's two, as the game's missions write theirs.)
            if (job != null)
            {
                ini.AppendLine($"{SealInsertObjective}=20,-20,,Main");
                ini.AppendLine($"{SealExfilObjective}=10,-10,");
            }
        }

        // ((A port held by two tanks nobody could see: the last three defenders revealed) A trigger for each
        // objective with RevealLast, numbered from `first`: once all but RevealLast of its units are destroyed (the game's UnitDestroyed
        // condition with MinimumUnits: Condition.CheckCondition counts the listed units destroyed), those still standing are revealed to the
        // player's taskforce, identified, for good: the game's own action (Trigger.TryActionTrigger: Action_UnitRevealToTaskforce with
        // Action_UnitRevealTime -1 keeps each one on the taskforce's reveal list, SensorSystemsLink.OnUpdate, re-told every second or two;
        // as its mission "Operation Blackbuck 1" identifies Stanley's airfield, a land unit). With RevealLast or fewer from the start: 5 s
        // into the battle (a Time condition, as that mission's). Units the land check takes out for want of ground (BattleSession.CheckAshore:
        // disabled, not destroyed) count as standing, as they do for the objective itself.
        private static void WriteReveals(List<BattleObjective> revealing, Dictionary<string, string> sectionOf, StringBuilder ini, int first)
        {
            for (int i = 0; i < revealing.Count; i++)
            {
                BattleObjective objective = revealing[i];
                List<string> units = objective.UnitTags.Where(sectionOf.ContainsKey).Select(t => sectionOf[t]).ToList();
                ini.AppendLine($"[Trigger{first + i}]");
                ini.AppendLine($"Name={OneLine($"{objective.Text}: the last {objective.RevealLast} found")}");
                if (units.Count > objective.RevealLast)
                {
                    ini.AppendLine("Condition_Condition1_Type=UnitDestroyed");
                    ini.AppendLine($"Condition_Condition1_Units={string.Join(",", units)}");
                    ini.AppendLine($"Condition_Condition1_MinimumUnits={units.Count - objective.RevealLast}");
                }
                else
                {
                    ini.AppendLine("Condition_Condition1_Type=Time");
                    ini.AppendLine("Condition_Condition1_Time=5");
                }
                ini.AppendLine("ConditionsCompleted=<Condition1>");
                ini.AppendLine($"Action_UnitRevealToTaskforce={Player}|Identify");
                ini.AppendLine("Action_UnitRevealTime=-1");
                ini.AppendLine($"Action_Units={string.Join(",", units)}");
            }
        }

        // A trigger per fleeing merchant, numbered from `first`: (0.24.1, B2) when its taskforce detects an enemy ship or submarine
        // (UnitDetected, Condition.CheckCondition: the unit is on the side's map, not dormant) that is within Battles.ScatterNm of
        // the merchant (UnitsInTheArea with its area anchored on the merchant: `PositionNM=<unit key>`, SceneCreator.ReadCondition,
        // so it follows the merchant; never drawn: AreaDisplaySide=None), not any enemy unit and not an aircraft, it leaves the
        // formation and runs at flank speed along its way ((0.23) on deep water, every point of it, as the
        // game's waypoints: BattleUnit.FleeWay), (0.23) its hold's trigger disabled (`holdOf`: Trigger.ActionTrigger's
        // Action_DisableTriggers, by section). (0.23) Its way, planned from where it starts, is worked out again from where it is as
        // the trigger fires (RerouteOf), as are a ship's own way out (WriteRetreats) and a charge (WriteCharges).
        // (0.24.1, B2) The two conditions are the game's, each of the unit list, true for any one of it; so a pair for each enemy
        // group (BattleUnit.GroupId: its ships lie within a few miles of each other, so the one detected is, near enough, the one
        // within range), or'd: "(detected AND in the area) OR (...)". The first pair is not in brackets: a ConditionsCompleted
        // starting with a bracket and not ending with '>' is not read as conditions (SceneCreator). A condition latches once it is
        // true (Condition.CheckCondition), so a group seen far off and later within range, unseen, scatters it all the same.
        // (Allied battle AI, package 1) `taskforceOf`: the taskforce a unit is written in: the merchant's own detects for it, an allied
        // convoy's the allied side's (which shares the player's picture). The enemy's merchants scatter from the allies' ships as from
        // the player's (BattleOrders.ScatterThreats goes by campaign side).
        private static void WriteScatter(List<BattleUnit> fleeing, BattlePlan plan, Dictionary<string, string> sectionOf, StringBuilder ini, int first,
            Dictionary<string, string> holdOf, Func<BattleUnit, string> taskforceOf)
        {
            GeoPoint center = plan.Engagement.Point;
            for (int i = 0; i < fleeing.Count; i++)
            {
                BattleUnit merchant = fleeing[i];
                // ((0.23) Not a field: known to the other side from the start, SpottedBy, it would scatter the convoy at once; (0.24.1,
                // B2) nor an aircraft or a base's defences: BattleOrders.ScatterThreats.)
                List<IGrouping<int, BattleUnit>> enemies = BattleOrders.ScatterThreats(plan.Units.Where(u => sectionOf.ContainsKey(u.Tag)), merchant)
                    .GroupBy(u => u.GroupId).ToList();
                string side = taskforceOf(merchant);
                ini.AppendLine($"[Trigger{first + i}]");
                ini.AppendLine($"Name={OneLine(Clean(merchant.GroupName))}{Scattering}");
                var pairs = new List<string>();
                for (int k = 0; k < enemies.Count; k++)
                {
                    int seen = 2 * k + 1, near = 2 * k + 2;
                    string units = string.Join(",", enemies[k].Select(u => sectionOf[u.Tag]));
                    ini.AppendLine($"Condition_Condition{seen}_Type=UnitDetected");
                    ini.AppendLine($"Condition_Condition{seen}_Taskforce={side}");
                    ini.AppendLine($"Condition_Condition{seen}_Units={units}");
                    ini.AppendLine($"Condition_Condition{near}_Type=UnitsInTheArea");
                    ini.AppendLine($"Condition_Condition{near}_PositionNM={sectionOf[merchant.Tag]}");
                    ini.AppendLine($"Condition_Condition{near}_AreaRadiusNM={F(Battles.ScatterNm, "0.##")}");
                    ini.AppendLine($"Condition_Condition{near}_AreaDisplaySide=None");
                    ini.AppendLine($"Condition_Condition{near}_Taskforce={side}");
                    ini.AppendLine($"Condition_Condition{near}_Units={units}");
                    ini.AppendLine($"Condition_Condition{near}_MinimumUnits=1");
                    pairs.Add(k == 0 ? $"<Condition{seen}> AND <Condition{near}>" : $"(<Condition{seen}> AND <Condition{near}>)");
                }
                ini.AppendLine($"ConditionsCompleted={string.Join(" OR ", pairs)}");
                ini.AppendLine($"Action_Units={sectionOf[merchant.Tag]}");
                ini.AppendLine("Action_UnitDisbandFormation=True");
                ini.AppendLine($"Action_UnitTelegraph={Flank}");
                ini.AppendLine($"Action_UnitWaypoints={string.Join("|", merchant.FleeWay.Select(p => Point(p, "0", center)))}");
                if (holdOf.TryGetValue(merchant.Tag, out string hold))
                    ini.AppendLine($"Action_DisableTriggers={hold}");
                ini.AppendLine();
            }
        }

        // What a merchant's scatter trigger, and a group's withdrawal trigger, are called after its group's name (as Charging); a
        // ship's on its own way ends with OnItsOwnWay.
        internal const string Scattering = " scatters", Withdrawing = " withdraws", OnItsOwnWay = " on its own way";
        // (0.25) A group's withdrawal whose way out is re-aimed as it fires (BattleOrders.ReAims) ends so.
        internal const string FromWhatItFound = " from what it found";
        // (0.25) Its second trigger, on the detection of our ships and submarines alone, ends so after that.
        internal const string OnFindingAShip = ", on finding a ship";

        // (0.23: ships are kept from running aground in the first place) What a trigger of ours re-routes from where its
        // unit is as it fires, by its name (Patches/RerouteTriggerPatch, Core/Sim/BattleOrders.RerouteOf): a merchant's scatter, a
        // ship's withdrawal on its own way, a charge (its leader's, or a ship's after it), (0.25) a group's withdrawal plotted
        // with none of ours known to its side (FromWhatItFound); none for the others (a group's withdrawal keeps the way it has sailed
        // from the start, a hold its loop, an objective).
        internal static TriggerReroute RerouteOf(string name) =>
            name == null ? TriggerReroute.None
            : name.EndsWith(Scattering, StringComparison.Ordinal) ? TriggerReroute.Scatter
            : name.EndsWith(OnItsOwnWay, StringComparison.Ordinal) && name.Contains(Withdrawing + ", ship ") ? TriggerReroute.OwnWay
            : name.EndsWith(Withdrawing + FromWhatItFound, StringComparison.Ordinal) || name.EndsWith(Withdrawing + FromWhatItFound + OnFindingAShip, StringComparison.Ordinal)
                ? TriggerReroute.Withdraw
            : name.EndsWith(Charging, StringComparison.Ordinal) || name.Contains(Charging + ", ship ") ? TriggerReroute.Charge
            : TriggerReroute.None;

        // (0.23) The AI's ships that run (`retreating`: BattleOrders.Give), a trigger's worth each: of each group, those on its way
        // out (its leader, and its ships following it), then each one on a way of its own (BattleUnit.Run). Not its submarines
        // (WriteRetreats).
        private static List<List<BattleUnit>> Withdrawals(List<BattleUnit> retreating)
        {
            var withdrawals = new List<List<BattleUnit>>();
            foreach (IGrouping<int, BattleUnit> group in retreating.Where(u => u.Kind == BattleUnitKind.Ship).GroupBy(u => u.GroupId))
            {
                List<BattleUnit> along = group.Where(u => u.Run == null).ToList();
                if (along.Count > 0)
                    withdrawals.Add(along);
                withdrawals.AddRange(group.Where(u => u.Run != null).Select(u => new List<BattleUnit> { u }));
            }
            return withdrawals;
        }

        // (0.20: retreat applies to the AI only, the player controls his ships) The AI's groups that break away
        // (BattleOrders) withdraw once the AI knows we are there or is under attack (0.20.1: the AI decides to
        // retreat only when it knows it is under attack or knows the enemy is there): (0.23) a trigger for each of
        // `withdrawals`, numbered from `first`, "<group> withdraws", all on the same conditions, so that they go together, or'd (the
        // game's ConditionsCompleted takes AND, OR, NOT: SceneCreator.ReadTriggerConditions, Trigger.CheckTrigger), keys as the game's
        // loader reads them (SceneCreator.ReadCondition):
        // 1. Taskforce2 has one of our ships, submarines or aircraft on its map, not dormant (UnitDetected, Condition.CheckCondition;
        //    not our bases' defences, which stand where they always were);
        // 2. a weapon is on its way to one of Taskforce2's units (NOT NoIncomingWeapons: the taskforce's _incomingWeapons);
        // 3. one of the runners (`retreating`, every group's, its submarines too) is down to BattleOrders.UnderAttackAt of its
        //    integrity, or sunk (UnitDamageState IntegrityBelow, MinimumUnits 1).
        // (0.23: ships are kept from running aground in the first place) Then its ships go at flank speed on the deep way
        // out they have sailed from the start (BattleOrders.Plot), for their group's anchor at its end (BattleUnit.Anchor), the way
        // kept: no waypoints (one written from where they started would turn them back for its first point); a ship on a way of its
        // own (its convoy's formation broken up by the scatter: BattleUnit.Run), that way. Not the game's retreat (Action_UnitsRetreat:
        // Morale.AssignRetreatWaypoint takes each ship out of its formation, drops its route and sends it on one straight leg for its
        // side's nearest anchor, over whatever land or shoal lies between). Submarines keep to their own way at their own speed (set on
        // each of its points: a flank speed set here would last to the next). Each running group's anchor (its first runner's) as the
        // game's gameplay anchor ([GameplayAnchors]; Side=Red: Taskforce2, Morale.GetAuthoredSide), for the game's own retreats (morale
        // broken, weapons spent: both off in these battles), each ship's nearest.
        // (0.25) Then, numbered after them, one more for each of `refinding` (a group whose leader is re-aimed as its trigger
        // fires, BattleOrders.ReAims), "<group> withdraws from what it found, on finding a ship": Taskforce2 has one of our ships or
        // submarines (`found`) on its map (UnitDetected), its ships at flank speed again, no waypoints; its leader re-aimed away from
        // the nearest it holds (BattleSession.TriggerFired, TriggerReroute.Withdraw). Its first trigger may have fired on one of our
        // aircraft seen or a weapon of a boat it hadn't found, with nothing on its table to turn from.
        // (0.25, Battle AI overhaul, package A) A withdrawal of a group the battle AI drives (`commanded`) is written disabled (the game's
        // trigger key Disabled, SceneCreator: Trigger.Disabled): its commander decides when it leaves; BattleSession enables it again,
        // the classic way, should the commander fail in the battle.
        private static void WriteRetreats(List<List<BattleUnit>> withdrawals, List<BattleUnit> retreating, BattlePlan plan, Dictionary<string, string> sectionOf,
            StringBuilder ini, int first, List<List<BattleUnit>> refinding = null, List<BattleUnit> found = null, Func<BattleUnit, bool> commanded = null)
        {
            if (retreating.Count == 0)
                return;
            GeoPoint center = plan.Engagement.Point;
            // ((0.23) Nor our fields, known to the AI from the start.)
            string ours = string.Join(",", plan.Units.Where(u => u.SideId == plan.Engagement.PlayerSideId && u.Kind != BattleUnitKind.Land && u.Kind != BattleUnitKind.Field
                                                                 && sectionOf.ContainsKey(u.Tag))
                .Select(u => sectionOf[u.Tag]));
            for (int i = 0; i < withdrawals.Count; i++)
            {
                List<BattleUnit> ships = withdrawals[i];
                BattleUnit lead = ships[0];
                string what = OneLine(Clean(lead.GroupName)) + Withdrawing;
                ini.AppendLine($"[Trigger{first + i}]");
                // ((0.25) Its leader's way plotted with none of ours known to its side: re-aimed as it fires, BattleOrders.ReAims.)
                ini.AppendLine(lead.Run != null ? $"Name={what}, ship {lead.ShipIndex + 1}{OnItsOwnWay}"
                               : ships.Any(BattleOrders.ReAims) ? $"Name={what}{FromWhatItFound}" : $"Name={what}");
                if (commanded?.Invoke(lead) == true)
                    ini.AppendLine(DisabledKey);
                int n = 0;
                var conditions = new List<string>();
                if (ours.Length > 0)
                {
                    n++;
                    ini.AppendLine($"Condition_Condition{n}_Type=UnitDetected");
                    ini.AppendLine($"Condition_Condition{n}_Taskforce={Enemy}");
                    ini.AppendLine($"Condition_Condition{n}_Units={ours}");
                    conditions.Add($"<Condition{n}>");
                }
                n++;
                ini.AppendLine($"Condition_Condition{n}_Type=NoIncomingWeapons");
                ini.AppendLine($"Condition_Condition{n}_Taskforce={Enemy}");
                conditions.Add($"NOT <Condition{n}>");
                // ((0.25) A runner whose hull comes in damaged (Core/Sim/CarriedDamage) is under attack below its own share
                // of what it came in with: one condition for each threshold, or'd, so that it doesn't run from the start.)
                foreach (var byThreshold in retreating.GroupBy(BattleOrders.UnderAttackAt).OrderByDescending(g => g.Key))
                {
                    n++;
                    ini.AppendLine($"Condition_Condition{n}_Type=UnitDamageState");
                    ini.AppendLine($"Condition_Condition{n}_Units={string.Join(",", byThreshold.Select(u => sectionOf[u.Tag]))}");
                    ini.AppendLine($"Condition_Condition{n}_MinimumUnits=1");
                    ini.AppendLine($"Condition_Condition{n}_DamageConditionMode=IntegrityBelow");
                    ini.AppendLine($"Condition_Condition{n}_DamageThresholdPercent={F(byThreshold.Key, "0")}");
                    conditions.Add($"<Condition{n}>");
                }
                ini.AppendLine($"ConditionsCompleted={string.Join(" OR ", conditions)}");
                ini.AppendLine($"Action_Units={string.Join(",", ships.Select(u => sectionOf[u.Tag]))}");
                ini.AppendLine($"Action_UnitTelegraph={Flank}");
                if (lead.Run != null)
                    ini.AppendLine($"Action_UnitWaypoints={string.Join("|", lead.Run.Select(p => Point(p, "0", center)))}");
                ini.AppendLine();
            }
            string shipsFound = string.Join(",", (found ?? new List<BattleUnit>()).Where(u => sectionOf.ContainsKey(u.Tag)).Select(u => sectionOf[u.Tag]));
            List<List<BattleUnit>> again = shipsFound.Length == 0 ? new List<List<BattleUnit>>() : refinding ?? new List<List<BattleUnit>>();
            for (int k = 0; k < again.Count; k++)
            {
                ini.AppendLine($"[Trigger{first + withdrawals.Count + k}]");
                ini.AppendLine($"Name={OneLine(Clean(again[k][0].GroupName))}{Withdrawing}{FromWhatItFound}{OnFindingAShip}");
                if (commanded?.Invoke(again[k][0]) == true)
                    ini.AppendLine(DisabledKey);
                ini.AppendLine("Condition_Condition1_Type=UnitDetected");
                ini.AppendLine($"Condition_Condition1_Taskforce={Enemy}");
                ini.AppendLine($"Condition_Condition1_Units={shipsFound}");
                ini.AppendLine("ConditionsCompleted=<Condition1>");
                ini.AppendLine($"Action_Units={string.Join(",", again[k].Select(u => sectionOf[u.Tag]))}");
                ini.AppendLine($"Action_UnitTelegraph={Flank}");
                ini.AppendLine();
            }
            List<GeoPoint> anchors = retreating.GroupBy(u => u.GroupId).Select(g => g.OrderBy(u => u.ShipIndex).First().Anchor.Value).ToList();
            ini.AppendLine("[GameplayAnchors]");
            ini.AppendLine($"NumberOfAnchors={anchors.Count}");
            for (int k = 0; k < anchors.Count; k++)
                ini.AppendLine($"Anchor{k + 1}=RetreatPoint_Red_{k + 1}");
            ini.AppendLine();
            for (int k = 0; k < anchors.Count; k++)
            {
                ini.AppendLine($"[RetreatPoint_Red_{k + 1}]");
                ini.AppendLine("Type=GameplayAnchor");
                ini.AppendLine("Side=Red");
                ini.AppendLine("AltitudeM=0");
                ini.AppendLine("RetreatPoint=True");
                ini.AppendLine($"GeoPoint={F(anchors[k].Lat)},{F(GameLon(anchors[k].Lon))}");
                ini.AppendLine();
            }
        }

        // A side's aircraft formations (indices into `aircraft`): each flight or sortie of two or more as one group, its first the
        // leader. ((1.0.1 d2-loadouts: fighters fly with allied bombers to protect them) A fighter sortie escorting a strike
        // (BattleUnit.EscortOf, Battles.PlaceFighters) flies in that strike's formation, after the strike's own aircraft (the strike's
        // leader leads; the game sets each escort on its station round it as the battle starts: SceneCreator.setUpFormation,
        // OverrideSpawnPositionsWithTeleport; an aircraft formation, UnitFormationParameters(isAircraftFormation) by its leader's type),
        // a lone striker too; an escort whose strike isn't among them flies as its own sortie.)
        internal static List<List<int>> AircraftFormations(List<BattleUnit> aircraft)
        {
            var strikes = new HashSet<int>(aircraft.Where(u => u.EscortOf == null).Select(u => u.GroupId));
            bool Escorts(BattleUnit u) => u.EscortOf is int g && strikes.Contains(g);
            return Enumerable.Range(0, aircraft.Count).Where(i => !Escorts(aircraft[i])).GroupBy(i => aircraft[i].GroupId)
                .Select(g => g.Concat(Enumerable.Range(0, aircraft.Count).Where(i => Escorts(aircraft[i]) && aircraft[i].EscortOf == g.Key)).ToList())
                .Where(g => g.Count > 1).ToList();
        }

        // (0.23: battle orders; ships are kept from running aground in the
        // first place) A unit's waypoints, and those of its trigger once near its way's end (null: none). An AI unit with battle
        // orders (BattleUnit.Path; Core/Sim/BattleOrders.Plot) sails its whole way, as the game's missions write theirs (SceneCreator.
        // ReadWaypoints, game 0.8.4): points '|' apart, a point's orders after a '/' ("/SetTelegraph,N": the speed from the leg to
        // it on, GoToWaypointTask), and "Loop" last, which gives the last point every one before it, added again on arrival, round
        // and round (GoToWaypointTask.OnFinished). Since that would sail the way again, the loop is its own list only when it
        // starts on it (a Hold); otherwise its trigger's, which loops only its own (Trigger.ReadWaypoints; WriteHolds). Past its
        // last point a unit loiters there (GoToWaypointTask.OnStop clears its CommandPosition, its LoiterPosition kept: Vessel.
        // initStates, Loitering): a ship circles within its LoiterRange (1 nm unless its ini says) at the loiter telegraph
        // (VesselLoiterTelegraph, Ahead Slow for the AI), a submarine slows to its own (SubmarineLoiterTelegraph, all stop for the
        // AI); no speed of ours lasts there. Only a leader whose trigger didn't fire gets there (its own sunk on the way: Unit-
        // Formation.AssignNewLeaderFromAvailableUnits hands it the way, CopyWaypointsFrom), or one held on one point.
        // A ship's speed set where it changes (LoopTelegraph, on the loop's first point; `restart`: there anyway, for a new leader
        // loitering, or at the speed it had following); a submarine's on every point, else its AI's sprint and drift sets its own
        // (Submarine.ApplyAiTransitSpeed: up to Ahead Full with no threat within 30 nm, unless the leg it is on set one,
        // _hasExplicitSpeedOrder). A loop of one point (no racetrack fits): there, to loiter (stopped only when it starts there: no
        // waypoint, its Telegraph all stop, BattleOrders.LoopTelegraphOf). Leaving (no loop): the way alone. Any other unit (the
        // player's, a flight): its one waypoint, if any.
        internal static (string Waypoints, string Hold) Way(BattleUnit unit, GeoPoint center, bool restart = false)
        {
            string height = unit.Kind == BattleUnitKind.Aircraft ? F(unit.AltitudeFt, "0") : unit.Kind == BattleUnitKind.Submarine ? "current" : "0";
            string At(GeoPoint p) => Point(p, height, center);
            if (unit.Path == null)
                return (unit.Waypoint is GeoPoint waypoint ? At(waypoint) : null, null);
            bool submarine = unit.Kind == BattleUnitKind.Submarine;
            int speed = unit.Telegraph ?? AheadStandard, onLoop = unit.LoopTelegraph ?? speed;
            string Set(GeoPoint p, int telegraph) => $"{At(p)}/SetTelegraph,{telegraph}";
            string OnWay(GeoPoint p) => submarine ? Set(p, speed) : At(p);
            List<string> way = unit.Path.Select(OnWay).ToList();
            string Joined(List<string> points) => points.Count > 0 ? string.Join("|", points) : null;
            if (unit.Loop == null || unit.Loop.Count == 0)
                return (Joined(way), null);
            if (unit.Loop.Count == 1)
            {
                GeoPoint at = unit.Loop[0], last = unit.Path.Count > 0 ? unit.Path[unit.Path.Count - 1] : unit.Position;
                if (GeoPoint.DistanceNm(last, at) >= 0.1)
                    way.Add(OnWay(at));
                return (Joined(way), null);
            }
            List<string> loop = unit.Loop.Select((p, i) => submarine || (i == 0 && (restart || onLoop != speed)) ? Set(p, onLoop) : At(p)).ToList();
            loop.Add("Loop");
            if (unit.Path.Count == 0)
                return (Joined(loop), null);
            return (Joined(way), Joined(loop));
        }

        // (0.23) The triggers of the AI's units that sail a way before their loop (Way), numbered from `first`, keys as the game's
        // missions write theirs (the Tu patrol of 04A Bargaining Chips - Blue; SceneCreator.ReadCondition): once one is within its
        // BattleUnit.LoopNm of its way's end (UnitsInTheArea, the area not drawn; Condition.CheckCondition; nearer than OnLoopNm
        // where the leg from there to its loop wouldn't be on open water: BattleOrders.LoopWithinNm), its waypoints are its loop
        // alone (the rest of its way dropped for a leg straight to the loop: Trigger.ConstructWaypoints), round and round.
        // `holding`: each such unit, then the ships of its formation after it, in the formation's order. Its new leader when it is
        // sunk is the first ship left in that order (UnitFormation.AssignNewLeaderFromAvailableUnits, once the leader is sinking:
        // Compartments.Sink), which sails on with its way (CopyWaypointsFrom): each of those takes the loop up (its speed set
        // again, Way's `restart`) once every ship before it is gone too (UnitDestroyed: sunk, no longer sinking), loitering at the
        // way's end till then, in the area (its loiter keeps within 1 nm of the end, through it each round; LoopNm 1 nm at least).
        // Waypoints given to a ship following its leader would take it off its station (ConstructWaypoints, RemoveWaypoints),
        // hence not to the group. The first to fire disables the others after it.
        private static void WriteHolds(List<List<BattleUnit>> holding, GeoPoint center, Dictionary<string, string> sectionOf, StringBuilder ini, int first)
        {
            int n = first;
            foreach (List<BattleUnit> lead in holding)
            {
                BattleUnit unit = lead[0];
                string what = $"{OneLine(Clean(unit.GroupName))}{TakesUp}{(unit.Intent == BattleIntent.Attack ? "search" : "hold")}";
                for (int k = 0; k < lead.Count; k++, n++)
                {
                    string section = sectionOf[lead[k].Tag];
                    ini.AppendLine($"[Trigger{n}]");
                    ini.AppendLine(k == 0 ? $"Name={what}" : $"Name={what}, ship {k + 1} leading");
                    ini.AppendLine("Condition_Condition1_Type=UnitsInTheArea");
                    ini.AppendLine($"Condition_Condition1_PositionNM={Point(unit.Path[unit.Path.Count - 1], "0", center)}");
                    ini.AppendLine($"Condition_Condition1_AreaRadiusNM={F(unit.LoopNm, "0.##")}");
                    ini.AppendLine("Condition_Condition1_AreaDisplaySide=None");
                    ini.AppendLine($"Condition_Condition1_Taskforce={Enemy}");
                    ini.AppendLine($"Condition_Condition1_Units={section}");
                    ini.AppendLine("Condition_Condition1_MinimumUnits=1");
                    if (k > 0)
                    {
                        ini.AppendLine("Condition_Condition2_Type=UnitDestroyed");
                        ini.AppendLine($"Condition_Condition2_Units={string.Join(",", lead.Take(k).Select(u => sectionOf[u.Tag]))}");
                    }
                    ini.AppendLine(k == 0 ? "ConditionsCompleted=<Condition1>" : "ConditionsCompleted=<Condition1> AND <Condition2>");
                    ini.AppendLine($"Action_Units={section}");
                    ini.AppendLine($"Action_UnitWaypoints={Way(unit, center, restart: k > 0).Hold}");
                    if (k < lead.Count - 1)
                        ini.AppendLine($"Action_DisableTriggers={string.Join(",", Enumerable.Range(n + 1, lead.Count - 1 - k).Select(t => $"Trigger{t}"))}");
                    ini.AppendLine();
                }
            }
        }

        // What a charge's trigger is called after its group's name (BattleSession reads which have fired by it).
        internal const string Charging = " charges";
        // (0.25, Battle AI overhaul) What a hold's trigger is called after its group's name, before "search" or "hold" (WriteHolds): the
        // battle AI disables a group's once it takes its helm (BattleSession.Commander), so that the loop doesn't call it back.
        internal const string TakesUp = " takes up its ";
        // (0.25, Battle AI overhaul) A trigger written disabled (SceneCreator reads a trigger's Disabled into Trigger.Disabled).
        internal const string DisabledKey = "Disabled=True";

        // (0.23: blockade and hunt groups charge what they detect; surface approach boxes charge like blockades)
        // The triggers of the AI's charging groups (BattleUnit.Charge; Core/Sim/BattleOrders), numbered from `first`, as the game's
        // own missions charge a contact ("Slava SAG prosecutes Orion contact", 07A Hunt for the Cruiser): once Taskforce2 has
        // classified one of our ships or submarines (`targets`; UnitClassified: on its side's table, not dormant, its side known,
        // Condition.CheckCondition) and one of them is within BattleOrders.ChargeReachNm of where the group holds (UnitsInTheArea,
        // the area not drawn), its leader sails its charge at Ahead Full, its speed set on every point so that a ship taking the
        // lead on the way (its leader sunk: CopyWaypointsFrom) charges on at it. Each condition stays met once met (CheckCondition
        // keeps _completed): one of ours classified, and one of ours within reach at some time, not the same one nor at once.
        // `charging`: each leader, then the ships of its formation after it, each with a trigger of its own once every ship before
        // it is sunk (as WriteHolds') and only while it isn't (NOT UnitDestroyed of it: a sunk leader's trigger, its conditions all
        // on our units, would fire, send no ship and disable the rest); each disables those after it and the holds' triggers of
        // all of them (`holdOf`), so that their loop doesn't call them back.
        // (0.25, Battle AI overhaul, package A) The charges of a group the battle AI drives (`commanded`) are written disabled, as its
        // withdrawals (WriteRetreats).
        private static void WriteCharges(List<List<BattleUnit>> charging, List<BattleUnit> targets, GeoPoint center, Dictionary<string, string> sectionOf,
            StringBuilder ini, int first, Dictionary<string, string> holdOf, Func<BattleUnit, bool> commanded = null)
        {
            string ours = string.Join(",", targets.Select(u => sectionOf[u.Tag]));
            int n = first;
            foreach (List<BattleUnit> lead in charging)
            {
                BattleUnit unit = lead[0];
                string what = OneLine(Clean(unit.GroupName)) + Charging;
                string charge = string.Join("|", unit.Charge.Select(p => $"{Point(p, "0", center)}/SetTelegraph,{BattleOrders.ChargeTelegraph}"));
                List<string> holds = lead.Where(u => holdOf.ContainsKey(u.Tag)).Select(u => holdOf[u.Tag]).ToList();
                for (int k = 0; k < lead.Count; k++, n++)
                {
                    string section = sectionOf[lead[k].Tag];
                    ini.AppendLine($"[Trigger{n}]");
                    ini.AppendLine(k == 0 ? $"Name={what}" : $"Name={what}, ship {k + 1} leading");
                    if (commanded?.Invoke(unit) == true)
                        ini.AppendLine(DisabledKey);
                    ini.AppendLine("Condition_Condition1_Type=UnitClassified");
                    ini.AppendLine($"Condition_Condition1_Taskforce={Enemy}");
                    ini.AppendLine($"Condition_Condition1_Units={ours}");
                    ini.AppendLine("Condition_Condition2_Type=UnitsInTheArea");
                    ini.AppendLine($"Condition_Condition2_PositionNM={Point(BattleOrders.HoldsAt(unit), "0", center)}");
                    ini.AppendLine($"Condition_Condition2_AreaRadiusNM={F(BattleOrders.ChargeReachNm, "0.##")}");
                    ini.AppendLine("Condition_Condition2_AreaDisplaySide=None");
                    ini.AppendLine($"Condition_Condition2_Taskforce={Player}");
                    ini.AppendLine($"Condition_Condition2_Units={ours}");
                    ini.AppendLine("Condition_Condition2_MinimumUnits=1");
                    ini.AppendLine("Condition_Condition3_Type=UnitDestroyed");
                    ini.AppendLine($"Condition_Condition3_Units={section}");
                    if (k > 0)
                    {
                        ini.AppendLine("Condition_Condition4_Type=UnitDestroyed");
                        ini.AppendLine($"Condition_Condition4_Units={string.Join(",", lead.Take(k).Select(u => sectionOf[u.Tag]))}");
                    }
                    ini.AppendLine(k == 0 ? "ConditionsCompleted=<Condition1> AND <Condition2> AND NOT <Condition3>"
                        : "ConditionsCompleted=<Condition1> AND <Condition2> AND NOT <Condition3> AND <Condition4>");
                    ini.AppendLine($"Action_Units={section}");
                    ini.AppendLine($"Action_UnitTelegraph={BattleOrders.ChargeTelegraph}");
                    ini.AppendLine($"Action_UnitWaypoints={charge}");
                    List<string> disabled = Enumerable.Range(n + 1, lead.Count - 1 - k).Select(t => $"Trigger{t}").Concat(holds).ToList();
                    if (disabled.Count > 0)
                        ini.AppendLine($"Action_DisableTriggers={string.Join(",", disabled)}");
                    ini.AppendLine();
                }
            }
        }

        // A point as the game reads waypoints and trigger areas, from the map centre as the task force mode writes deployment
        // waypoints: x = degrees of longitude x 60, z = degrees of latitude x 60 (north positive), at `height`.
        private static string Point(GeoPoint p, string height, GeoPoint center) =>
            $"{F((p.Lon - center.Lon) * 60, "0.###")},{height},{F((p.Lat - center.Lat) * 60, "0.###")}";

        // (0.25, Battle AI overhaul, package I: crew skill by nation and era for both sides, plus veterans, always) A
        // unit's crew (SceneCreator reads the CrewSkill key into the unit's Crew: ObjectBase.CrewSkill, Green when missing): a ship or a
        // submarine of the campaign's by its flag's navy and its hull's battles (CrewSkills.Of); an aircraft, a unit ashore, a field and
        // its parked aircraft (FlightDeck.ParseAirgroupCrewSkill, the third part of a type's line) at its nation's baseline.
        // A carrier's (any deck's) wing lines with the ship's own crew (AirWings.WithCrew): its squadrons as good as she is.
        // ((Rework M1d) The player's background's step on a unit of his command in its domain (Sim/PlayerCrew: CrewSteps, or AswSteps,
        // the game having one skill a unit), at most Ultra.)
        internal static CrewSkill CrewOf(BattleUnit unit) =>
            PlayerCrew.With(unit.Kind == BattleUnitKind.Ship || unit.Kind == BattleUnitKind.Submarine ? CrewSkills.Of(unit.Nation, unit.Hull) : CrewSkills.Baseline(unit.Nation),
                Math.Max(unit.CrewSteps, unit.AswSteps));

        // ((Rework M1d) A ship's embarked aircraft: her crew's, with the background's step on her wing (WingSteps, WingAswSteps) in
        // place of hers.)
        internal static CrewSkill WingCrewOf(BattleUnit unit) =>
            PlayerCrew.With(CrewSkills.Of(unit.Nation, unit.Hull), Math.Max(unit.WingSteps, unit.WingAswSteps));

        // (Allied battle AI, package 1) `player`: a unit of the player's own taskforce; false for the enemy's and the allies', both AI
        // sides' units in the game, written the same way: its mission type if it has one, no EMCON forced, no ready-up task to hold for
        // a launch order, its field's deck AI on, a carrier with fixed-wing aircraft striking with what she has, Ahead Standard, never
        // the unit selected. `allied`: one of the allied taskforce (a carrier's armed flights are aboard her, for the readback's count:
        // below); `alliedSide`: the mission has one (a field's SpottedBy).
        private static void WriteUnit(StringBuilder ini, string section, BattleUnit unit, bool player, bool select, GeoPoint center, IShipStores stores, string homeBase = null,
                                      List<WingSearch> searches = null, bool allied = false, bool alliedSide = false, bool opposed = false)
        {
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={unit.UnitIni}");
            if (unit.Kind == BattleUnitKind.Aircraft)
            {
                if (!string.IsNullOrEmpty(unit.LoadoutName))
                    ini.AppendLine($"LoadoutVariant={unit.LoadoutName}");
                // (0.25, Red Tide's allies) Its nation's squadron when not the Default (Battles: AircraftSpec.SquadronOf; the game's
                // missions write SquadronReference for an aircraft): none written for the Default, as before.
                if (!string.IsNullOrEmpty(unit.Variant))
                    ini.AppendLine($"SquadronReference={unit.Variant}");
                // The enemy's campaign mission (Battles.MissionOf): what its battle AI goes after (AI.GetPossibleTargetsList: AntiAir
                // aircraft only, AntiShip ships, AntiGround land units).
                if (!player && !string.IsNullOrEmpty(unit.MissionType))
                    ini.AppendLine($"MissionType={unit.MissionType}");
                // (0.23) Its field in the battle, by its section (the class comment).
                if (homeBase != null)
                    ini.AppendLine($"HomeBase={homeBase}");
            }
            else if (unit.Kind == BattleUnitKind.Land)
            {
                // A base's defences: its nation's variant.
                ini.AppendLine($"VariantReference={unit.Variant ?? "Random"}");
                // ((Rework I4: the game's land units engage land units by themselves with their weapons free) A battle ashore's
                // land units, the landing's and the port's defenders: weapons free, as the I-1 to I-4 test missions had them; the player's
                // his to order like his ships.)
                if (unit.Ashore)
                    ini.AppendLine("WeaponStatus=Free");
            }
            else if (unit.Kind == BattleUnitKind.Field)
            {
                // (0.23) An airfield (the class comment): only its parked aircraft written after CustomAirGroup (the game's flight
                // deck clears its own and takes those listed: FlightDeck.LoadAirgroupFromIni), every type still one it takes (a land
                // unit's deck supports them all); its magazine always (none written, it would arm from its unit's own, full).
                ini.AppendLine($"VariantReference={unit.Variant ?? "Default"}");
                if (!string.IsNullOrEmpty(unit.Nation))
                    ini.AppendLine($"Nation={unit.Nation}");
                ini.AppendLine("CustomAirGroup=True");
                // (0.23: allied aircraft rearm during the battle as in the normal game) Its parked aircraft
                // (BattleFields.Parked), a line a type: the [Default] squadron every type's _squadrons.ini has, how many (within its
                // AircraftCapacity: AddVehicle adds no more), Trained crews (ParseAirgroupCrewSkill); ((0.25, package I) its nation's
                // baseline crews: CrewOf).
                // (0.25) An allied squadron's parked aircraft under its own squadron after the Default's: "Default,2,Trained|Squadron22,4,
                // Trained" (the game's pipe-separated parts, FlightDeck.LoadAirgroupFromIni; a deck taking the type has all its squadrons,
                // LoadAircraftData). Only the Default's, as before, for any other.
                foreach (var parked in unit.ParkedIds.Where(p => p.Value.Count > 0).OrderBy(p => p.Key, StringComparer.Ordinal))
                    ini.AppendLine($"{parked.Key}=" + string.Join("|", parked.Value
                        .GroupBy(id => unit.ParkedSquadrons.TryGetValue(id, out string squadron) ? squadron : "Default")
                        .OrderBy(g => g.Key == "Default" ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key},{g.Count()},{CrewSkills.Key(CrewSkills.Baseline(unit.Nation))}")));
                // (0.25: armed, held aircraft parked on the field, ready, with their loadout, for the player to launch)
                // Each armed flight parked ready (BattleUnit.ParkedReady) as the game's mission editor writes aircraft readied on a deck
                // (MissionEditorModel: FlightDeck_ReadyUpTasks, FlightDeck_ReadyUpTask<n>=<type>,<squadron>,<loadout>,<count>,<ready-up
                // seconds>): read once the air group and magazine are (SceneCreator), each a PendingLaunchTask (FlightDeck.
                // LoadPreparationTask, createLaunchTask) ready at once (0 s), its launch held for the player's order, its loadout taken
                // from the magazine (put in for it: BattleFields.AddReady). The player's fields only, and (one whose runway is out readies
                // nothing to launch: its armed flight's aircraft stay parked, armed and held, as BattleFields.SettleReady finds them.)
                List<ParkedReady> ready = player && !unit.RunwayOut ? unit.ParkedReady.Where(r => r.Airframes.Count > 0 && !string.IsNullOrEmpty(r.LoadoutName)).ToList() : new List<ParkedReady>();
                if (ready.Count > 0)
                {
                    ini.AppendLine($"FlightDeck_ReadyUpTasks={ready.Count}");
                    for (int k = 0; k < ready.Count; k++)
                        ini.AppendLine($"FlightDeck_ReadyUpTask{k + 1}={ready[k].UnitIni},{ready[k].Squadron},{ready[k].LoadoutName},{ready[k].Airframes.Count},0");
                }
                // (0.24.3: the game's airbase AI on for the enemy only) The player's fields keep the deck AI off (the player launches
                // them); the AI side's have it on (BattleFields.DeckAiOn): it launches CAP, AEW, patrols and strikes on what its side has
                // identified, from what is parked (the exit counts what they lost, BattleSession.Wings, BattleFields.SettleParked).
                if (opposed || !BattleFields.DeckAiOn(unit, player))
                    ini.AppendLine("FlightDeckAIDisabled=True");
                foreach (var (key, value) in BattleFields.Keys(unit.Magazine))
                    ini.AppendLine($"{key}={value}");
                // ((Allied battle AI, package 1) Known to the other campaign side: an allied field to the enemy as the player's is, the
                // enemy's to the allies as to the player (the game reads a list, comma-separated, each name a side's: SceneCreator.
                // SetAdditionalParameters). The player's and the allies' need none of each other: their picture is shared.)
                ini.AppendLine($"SpottedBy={(player || allied ? Enemy : alliedSide ? $"{Player},{Allied}" : Player)}");
            }
            else
            {
                // The ship's own hull; without one, a group's leader keeps its class's default name (CVBG Kitty
                // Hawk sails Kitty Hawk, not a sister ship) and escorts get any of their class's names.
                // (A ship renamed in campaign.json, with no hull of its name: the class's default, under its own name.)
                // (0.25, after the carrier air test) Its flag, and so its voice, its variant's: no Nation key (the game's override sets
                // the flag texture on the class's shared material). Without a hull, of a class whose variants fly several flags, one of
                // its own flag's (Battles.FlagVariant), not the game's Random of any.
                string variant = unit.VariantWritten;
                ini.AppendLine($"VariantReference={variant}");
                // (Atlantic 1972) A ship flying a flag of its own on a variant that isn't of it (a stand-in hull's Default) flies it by the
                // game's Nation key, which also gives it that nation's voice (Battles.OneFlagAClass: no ship of its class in the battle flies
                // another).
                if (unit.FlagOverride && !string.IsNullOrEmpty(unit.Nation))
                    ini.AppendLine($"Nation={unit.Nation}");
                // Always named, Default too (game 0.8.3: a ship without one sails its class's FallbackLoadout, or its hull
                // variant's: the Udaloy's 1988 Late fit in 1985, its magazines not those the campaign counts).
                string loadout = stores?.Loadout(unit.UnitIni, unit.Hull?.Loadout);
                ini.AppendLine($"LoadoutVariant={loadout ?? "Default"}");
                // Its air wing as the campaign changed it (0.19.1), or as it is now (0.22: the aircraft lost in battles before
                // aren't aboard): the whole wing, as the game's own campaigns write one (the game's flight deck clears the class's
                // and takes these; a type without a line has none aboard).
                // (0.23: the carrier groups seemed to launch only helicopters; partial strikes allowed) An enemy CVS
                // with fixed-wing aircraft (a Kiev's Yak-38s) strikes with what it has: its wing always written, whole too, with the
                // game's AllowPartialAirstrikes, read only beside CustomAirGroup=True (FlightDeck.LoadAirgroupFromIni; as the game's
                // Hormuz_tarawa.ini). Without it the game's strike goes only with as many aircraft as the target's air defences call
                // for (AirStrikeStates/AssigningAircraft): 16 Yak-38s were never enough against a carrier group.
                bool partial = !player && stores?.PartialStrikes(unit.UnitIni, unit.Hull) == true;
                // (0.24.3: enemy carriers search only) The wing lines less the aircraft of its search pairs (written airborne, WriteSearch),
                // its wing whole too for that.
                Dictionary<string, int> taken = CarrierSearch.TakenFrom(searches, unit.Tag);
                // (0.25: the same for carriers) The player's carrier's armed, held flights ready on her deck (Battles.ReadyDeck):
                // aboard in her wing lines, their load on top of her magazine, a ready-up task each below.
                // ((Allied battle AI, package 1) An allied carrier's too are aboard in her lines, their load in her magazine: the campaign
                // counts them so (Battles.ReadyDeck gives every carrier of the player's side hers; the readback, BattleSession.Wings, what
                // she came in with). No ready-up task for them, below: no launch order of the player's will come, her deck AI flies her
                // wing, and after the battle they are back aboard (none still waiting: Battles.SettleDecks).)
                List<ParkedReady> ready = (player || allied) && unit.Hull != null ? unit.ParkedReady.Where(r => r.Airframes.Count > 0 && !string.IsNullOrEmpty(r.LoadoutName)).ToList()
                    : new List<ParkedReady>();
                bool lines = false;
                // ((0.25, package I: carrier wings based on the carrier's skill) Its wing always written, whole too, a
                // carrier's whose class has its lines (CarrierWings.Lines: Tracked): the game's own wing would fly Green.
                // Any other ship's aircraft too, a destroyer's helicopters, as the game would load them for the variant written
                // (ShipAirGroup: none known, the game's own).)
                if ((stores?.AirWing(unit.UnitIni, unit.Hull, whole: true, ready.Count > 0 ? ready : null) ?? stores?.ShipAirGroup(unit.UnitIni, unit.Hull, variant))
                    is IReadOnlyDictionary<string, string> wing)
                {
                    if (taken.Count > 0)
                        wing = AirWings.Reduce(wing, taken.ToDictionary(t => t.Key, t => Math.Max(0, AirWings.Count(wing.TryGetValue(t.Key, out string entry) ? entry : null) - t.Value)));
                    ini.AppendLine("CustomAirGroup=True");
                    // ((0.25, package I: based on the carrier's skill) Its squadrons' crews its own: CrewOf the
                    // ship, its navy's and its hull's battles (AirWings.WithCrew).)
                    string crew = CrewSkills.Key(WingCrewOf(unit));
                    foreach (var line in wing)
                        ini.AppendLine($"{line.Key}={AirWings.WithCrew(line.Value, crew)}");
                    if (partial)
                        ini.AppendLine("AllowPartialAirstrikes=True");
                    lines = true;
                }
                // Its magazine as it is (0.22), when not full: the game's flight deck takes it in place of its own full one
                // (SceneCreator: FlightDeck_AmmoCapacity in the unit's section).
                foreach (var (key, value) in stores?.FlightDeck(unit.UnitIni, unit.Hull, lines && ready.Count > 0 ? ready : null) ?? Enumerable.Empty<(string, string)>())
                    ini.AppendLine($"{key}={value}");
                // (0.25: the same for carriers) Each flight ready on her deck as a field's (the field branch above; the game reads
                // a ship's FlightDeck_ReadyUpTasks as an airbase's, SceneCreator, once her air group and magazine are loaded): under the
                // squadron of her lines that has its aircraft (CarrierWings.ReadySquadrons; LoadPreparationTask readies no more than that
                // squadron has), ready at once, held for the player's launch, its load taken from her magazine (put in for it above).
                // Only with her lines written: the game's own wing can't be told apart (Battles.ReadiesOnDeck stood it down then).
                if (player && lines && ready.Count > 0)
                {
                    ini.AppendLine($"FlightDeck_ReadyUpTasks={ready.Count}");
                    for (int k = 0; k < ready.Count; k++)
                        ini.AppendLine($"FlightDeck_ReadyUpTask{k + 1}={ready[k].UnitIni},{ready[k].Squadron},{ready[k].LoadoutName},{ready[k].Airframes.Count},0");
                }
            }
            ini.AppendLine($"CampaignTag={unit.Tag}");
            ini.AppendLine($"CrewSkill={CrewSkills.Key(CrewOf(unit))}");
            // The player's units start in EMCON: radars off until the player switches them on. The enemy's are
            // left to the game's AI (see the class comment), (0.23) but an attacking group's ships start with theirs on. A base's
            // defences ashore, either side's, keep their radars on. ((0.23) A field has none.)
            if (unit.Kind == BattleUnitKind.Land || !player && unit.Radars)
                ini.AppendLine("RadarsActive=True");
            else if (player && unit.Kind != BattleUnitKind.Field)
                ini.AppendLine("RadarsActive=False");
            // Land units snap to the ground ("low"), (0.23) fields too.
            bool ashore = unit.Kind == BattleUnitKind.Land || unit.Kind == BattleUnitKind.Field;
            string altitude = unit.Kind == BattleUnitKind.Aircraft ? F(unit.AltitudeFt, "0") : unit.Kind == BattleUnitKind.Submarine ? "periscope"
                : ashore ? "low" : "0";
            ini.AppendLine($"GeoPosition={F(unit.Position.Lat)},{F(GameLon(unit.Position.Lon))},{altitude}");
            ini.AppendLine($"Heading={F(unit.HeadingDeg, "0")}");
            // ((0.25, battle fixes item 1) The player's submarines at Ahead Slow: BattleOrders.PlayerTelegraphOf; the battle sets their
            // speed to it as they spawn, BattleSession.StartSpeed.)
            if (!ashore)
                ini.AppendLine($"Telegraph={unit.Telegraph ?? (player ? BattleOrders.PlayerTelegraphOf(unit.Kind) : AheadStandard)}");
            if ((!opposed || player) && Way(unit, center).Waypoints is string waypoints)
                ini.AppendLine($"Waypoints={waypoints}");
            // An escort's station on its leader (the formation puts it there at the start).
            if (unit.Station.HasValue && unit.Kind == BattleUnitKind.Ship)
            {
                ini.AppendLine($"StationPosition={F(unit.Station.Value.Right * UnitsPerNm, "0.##")},0,{F(unit.Station.Value.Ahead * UnitsPerNm, "0.##")}");
                ini.AppendLine("RotatesWithLeader=True");
            }
            // (0.24.3: the convoy's escort performs ASW duties) A convoy's escort holds the game's ASW station
            // (StationRole, read for each formation member: SceneCreator.setUpFormation; as 106 of the game's own missions write it).
            // The game's formation AI, for the AI side only (UnitFormation.CheckAI; DM._subAIAppliesToPlayer), then hands it its
            // taskforce's submarine contacts within about 30 nm to investigate (UnitFormation.CheckASWAssignment: an ASW station with
            // sonar), and sprints and drifts it about its station to listen while it is 5 kn faster than its leader at flank (Vessel).
            // (Its helicopter, if it has one, the formation launched before too: CheckForUnitLaunch, whatever the role.) The player's
            // escort is the player's to command: the role only names its station.
            if (unit.Kind == BattleUnitKind.Ship && BattleOrders.IsEscort(unit))
                ini.AppendLine("StationRole=ASW");
            if (select)
                ini.AppendLine("SetSelected=True");
            ini.AppendLine();

            // What the ship has fired and not replaced since: its weapon systems' own sections. (0.26, auto-resolve step 3:
            // coastal missiles used up across battles) A coastal battery's too, from what it has aboard of its missiles
            // (BattleUnit.LandAboard; the others full): the game's SceneCreator.SetAdditionalParameters reads a land unit's weapon
            // system sections as a ship's (LoadAmmoCountFromFile, its magazine's Ammunition<i>_Count).
            IReadOnlyDictionary<string, int> aboard = unit.Hull?.Ammo ?? (unit.Kind == BattleUnitKind.Land ? unit.LandAboard : null);
            if (aboard != null && stores != null)
            {
                foreach (var system in stores.Depleted(unit.UnitIni, unit.Hull?.Loadout, aboard, unit.Hull?.Fit).GroupBy(d => d.WeaponSystem))
                {
                    ini.AppendLine($"[{section}_{system.Key}]");
                    foreach (var (_, key, value) in system)
                        ini.AppendLine($"{key}={value}");
                    ini.AppendLine();
                }
            }
        }

        // (0.24.3: enemy carriers search only) One aircraft of a carrier's search pair (CarrierSearch): airborne at the carrier
        // on its way out and back, the pair's `k`th abreast of the first, home on the carrier (`home`: its section; the game
        // resolves it once every unit is loaded), no CampaignTag: not a campaign unit, the wing's own aircraft (BattleSession.Wings).
        // Out of the game's AI's missions: it flies its way (and the game's own rules when short of fuel).
        private static void WriteSearch(StringBuilder ini, string section, WingSearch search, int k, string home, GeoPoint center)
        {
            string height = F(search.AltitudeFt, "0");
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={search.UnitIni}");
            ini.AppendLine($"LoadoutVariant={search.Loadout}");
            ini.AppendLine($"HomeBase={home}");
            ini.AppendLine($"CrewSkill={CrewSkills.Key(CrewSkills.Baseline(search.Nation))}");
            GeoPoint at = GeoPoint.Offset(search.Position, search.HeadingDeg + 135, Battles.AircraftSpacingNm * k);
            ini.AppendLine($"GeoPosition={F(at.Lat)},{F(GameLon(at.Lon))},{height}");
            ini.AppendLine($"Heading={F(search.HeadingDeg, "0")}");
            ini.AppendLine($"Telegraph={AheadStandard}");
            ini.AppendLine($"Waypoints={string.Join("|", search.Way.Select(p => Point(p, height, center)))}");
            ini.AppendLine();
        }

        // Neutral shipping (NeutralVesselN), marine life (NeutralBiologicN) and airliners (NeutralAircraftN, as the game's
        // missions have them): merchants sail along their lane, airliners fly along their airway at their flight level,
        // fishing boats and whales wander (random legs, (0.23) each on deep water: NeutralWay); boats fishing together keep together
        // (formation). (0.23) Merchants and fishing boats tagged, as the airliners are.
        private static void WriteNeutrals(BattlePlan plan, StringBuilder mission, StringBuilder sections, IShipStores stores)
        {
            // (Not a ship or airliner the game doesn't have, 0.22.)
            bool Known(NeutralUnit n) => stores == null || n.Kind == NeutralKind.MarineLife || stores.Known(n.UnitIni);
            // (Not a spy ship, 0.22 R4: in its side's taskforce, WriteSpy.)
            List<NeutralUnit> vessels = plan.Neutrals.Where(n => n.Kind != NeutralKind.MarineLife && n.Kind != NeutralKind.Airliner && n.Kind != NeutralKind.Spy && Known(n)).ToList();
            List<NeutralUnit> biologics = plan.Neutrals.Where(n => n.Kind == NeutralKind.MarineLife).ToList();
            List<NeutralUnit> aircraft = plan.Neutrals.Where(n => n.Kind == NeutralKind.Airliner && Known(n)).ToList();
            mission.AppendLine($"NumberOfNeutralVessels={vessels.Count}");
            mission.AppendLine($"NumberOfNeutralBiologics={biologics.Count}");
            mission.AppendLine($"NumberOfNeutralAircraft={aircraft.Count}");
            // ((1.0.1, Pyrrhic's log: three shrimp boats "0 m apart" at the start, all sunk within a minute) Each boat after the first a
            // station of its own on the first, FishingStationNm abeam, alternately east and west (FishingStations), the game putting it
            // there at the start (a Loose formation with OverrideSpawnPositions, the military groups' way): its station was its spawn
            // point, which was the leader's own when the boat's offset fell on shallows (SeaTraffic). The stations hold their bearing
            // (not turning with the leader): no boat ever races round another. (Each on open water: the station the traffic chose
            // (NeutralUnit.StationEastNm, SeaTraffic.Populate), none where none was open.)
            var groups = Enumerable.Range(0, vessels.Count).GroupBy(i => vessels[i].GroupId).Where(g => g.Count() > 1).ToList();
            var formations = groups.Select(g => string.Join(",", g.Select(i => $"NeutralVessel{i + 1}")) + $"|{ControlMode}|Fishing boats|Loose|1|OverrideSpawnPositions").ToList();
            var stations = new Dictionary<int, double>();
            foreach (IGrouping<int, int> group in groups)
            {
                List<int> followers = group.Skip(1).ToList();
                for (int k = 0; k < followers.Count; k++)
                    if ((vessels[followers[k]].StationEastNm ?? FishingStationEastNm(k)) is double east && east != 0)
                        stations[followers[k]] = east;
            }
            mission.AppendLine($"Neutral_NumberOfFormations={formations.Count}");
            for (int i = 0; i < formations.Count; i++)
                mission.AppendLine($"Neutral_Formation{i + 1}={formations[i]}");

            for (int i = 0; i < vessels.Count; i++)
                WriteNeutral(sections, $"NeutralVessel{i + 1}", vessels[i], plan.Engagement.Point, stations.TryGetValue(i, out double eastNm) ? eastNm : (double?)null);
            for (int i = 0; i < biologics.Count; i++)
                WriteNeutral(sections, $"NeutralBiologic{i + 1}", biologics[i], plan.Engagement.Point);
            for (int i = 0; i < aircraft.Count; i++)
                WriteNeutral(sections, $"NeutralAircraft{i + 1}", aircraft[i], plan.Engagement.Point);
        }

        // ((1.0.1) A fishing boat's station abeam of its group's first: SeaTraffic's (`k` counts the boats after the first).)
        internal const double FishingStationNm = SeaTraffic.FishingStationNm;
        internal static double FishingStationEastNm(int k) => SeaTraffic.FishingStationEastNm(k);

        private static void WriteNeutral(StringBuilder ini, string section, NeutralUnit unit, GeoPoint center, double? stationEastNm = null)
        {
            bool airliner = unit.Kind == NeutralKind.Airliner;
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={unit.UnitIni}");
            // An airliner as the game's missions have it: its airline is its squadron (no variants); a ship's variant random.
            if (airliner)
                ini.AppendLine($"SquadronReference={unit.Squadron ?? "Default"}");
            else
                ini.AppendLine("VariantReference=Random");
            ini.AppendLine("CrewSkill=Trained");
            // Merchants, fishing boats and airliners run their navigation radars (as in the game's missions).
            if (unit.Kind != NeutralKind.MarineLife)
                ini.AppendLine("RadarsActive=True");
            string height = airliner ? F(unit.AltitudeFt, "0") : "0";
            ini.AppendLine($"GeoPosition={F(unit.Position.Lat)},{F(GameLon(unit.Position.Lon))},{height}");
            ini.AppendLine($"Heading={F(unit.HeadingDeg, "0")}");
            ini.AppendLine($"Telegraph={unit.Telegraph}");
            if (unit.Waypoint.HasValue)
                ini.AppendLine($"Waypoints={Point(unit.Waypoint.Value, height, center)}");
            else if (NeutralWay(unit, center) is string way)
                ini.AppendLine($"Waypoints={way}");
            // ((1.0.1) A fishing boat after its group's first: its station on the first, east of it (+) or west, holding its bearing.)
            if (stationEastNm is double east)
                ini.AppendLine($"StationPosition={F(east * UnitsPerNm, "0.##")},0,0");
            // As the game's own airliners: it flies its leg out of the battle whatever the battle's length.
            if (airliner)
                ini.AppendLine("UnlimitedFuel=True");
            // Tagged, to tell if it was shot down (BattleSession); (0.23) a vessel, for the battle to keep it afloat and off shallows.
            if (!string.IsNullOrEmpty(unit.Tag))
                ini.AppendLine($"CampaignTag={unit.Tag}");
            ini.AppendLine();
        }

        // (0.23: a full fix of neutrals aground) A wanderer's legs (Core/Sim/SeaTraffic.Wander, each on deep water) for the game's
        // random turns, which looked at nothing under the keel; null: none.
        private static string NeutralWay(NeutralUnit unit, GeoPoint center) =>
            unit.Way?.Count > 0 ? string.Join("|", unit.Way.Select(p => Point(p, "0", center))) : null;

        // (0.22 R4) A spy ship (Core/Sim/SpyShips) as one of its side's vessels, alone (no formation): its side's flag (a variant
        // of its nation's: VariantReference Random, its class's are all its nation's), slow, wandering round the battle, its radars on
        // (an AGI listens and looks; not EMCON, even on the player's side), tagged (BattleSession tells it apart from the campaign's).
        private static void WriteSpy(StringBuilder ini, string section, NeutralUnit spy, GeoPoint center)
        {
            ini.AppendLine($"[{section}]");
            ini.AppendLine($"Type={spy.UnitIni}");
            ini.AppendLine("VariantReference=Random");
            ini.AppendLine("LoadoutVariant=Default");
            ini.AppendLine($"CampaignTag={spy.Tag}");
            ini.AppendLine("CrewSkill=Trained");
            ini.AppendLine("RadarsActive=True");
            ini.AppendLine($"GeoPosition={F(spy.Position.Lat)},{F(GameLon(spy.Position.Lon))},0");
            ini.AppendLine($"Heading={F(spy.HeadingDeg, "0")}");
            ini.AppendLine($"Telegraph={spy.Telegraph}");
            if (NeutralWay(spy, center) is string way)
                ini.AppendLine($"Waypoints={way}");
            ini.AppendLine();
        }

        // Formation names are between '|' in the formation line.
        private static string Clean(string name) => IniText.Name(name);

        // ((1.0.1 rq-formation) A formation's name in the battle: the allied AI's (the Allied taskforce's) with AlliedSuffix, so
        // that the battle map's formation label says whose it is; the player's own plain. Nothing finds a formation by its name (DCM goes by the
        // members' campaign tags and the plan's GroupName; the game's save writes the name back as it is), so the suffix changes no rule. The
        // game's Formation Manager lists the player's own taskforce only: the allies' formations are not in it, with or without the suffix.)
        internal const string AlliedSuffix = " · allied AI";
        private static string FormationName(string group, bool allied) => Clean(group) + (allied ? AlliedSuffix : "");

        // Free text for an ini value: on one line, nothing the game takes for a comment (IniText).
        private static string OneLine(string text) => IniText.Value(text);

        // (Rework I4) An objective's message key in [Language_en].
        private static string MessageKey(BattleObjective objective) => $"{Player}Objective{objective.Key}Message";

        // ((Rework P7, package U, D2) A Hold objective's failure message key, and the objectives that can fail (FailTags with a unit written).)
        private static string FailMessageKey(BattleObjective objective) => $"{Player}Objective{objective.Key}LostMessage";

        private static List<BattleObjective> Failing(List<BattleObjective> objectives, ICollection<string> written) => objectives.Where(o => o.FailTags.Any(written.Contains)).ToList();

        // A formation's control mode, written always (0.22): the game puts "Local" in after the members only when the line has
        // none of its modes after a '|' (SceneCreator.PatchControlModeIntoFormationParamStringInOldSaves), so a group named
        // "Local Defence Group" or "Synchronized..." was read as the mode and the fields after it shifted.
        private const string ControlMode = "Local";

        private static string F(double value, string format = "0.#####") => value.ToString(format, CultureInfo.InvariantCulture);

        // A longitude as the game takes it, in -180..180 (the campaign's run on past 180). Counted on from the map
        // centre before (-180.5 for 179.5 E), which the game folded onto the date line. (Game 0.9) The battle world is
        // continuous across 180 (its Lambert projection), so the patch that kept a battle in one piece there, Game/Patches/DatelinePatch, is gone.
        private static double GameLon(double lon) => GeoPoint.Lon180(lon);
    }
}
