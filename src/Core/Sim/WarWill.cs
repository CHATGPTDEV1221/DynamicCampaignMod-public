using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework D1) War will: under the new rules (CampaignState.NewRules) each
    // side has a meter from 0 to 400 (Max), starting at its campaign's value ((feedback F9) by side in campaign.json, 224 to 400, the tutorial 60;
    // an older save's 0 to 100, from 100; (1.0.1) since 0 to 1000, every start x2.5 (560 to 1000, the tutorial 150), a save
    // begun on 400 kept on 400: Scale, PressureAt, TalksAt)
    // (State/WarWillState). This is the one writer of it, and what moves it, each from
    // the one place its event is settled:
    // - a base changing hands (Invasions.Capture, every base of the place taken: PlaceTaken): its holder loses its weight (campaign.json
    //   "weight": key 15, major 6, minor 2); the side whose own base it is (HomeSide: its campaign.json side, or the other one for a base
    //   "captured" in the war's first days) gets 7/3/1 back when it retakes it; the captor gains nothing else. Bases already in the
    //   enemy's hands at the start cost nothing (nothing was lost in the campaign);
    // - ships and aircraft lost, played and auto-resolved battles and air strikes on bases alike, both sides: through the recap's count
    //   (Recaps.Count, Losses), one change a side an event; outside battles (aircraft run dry or with no deck, ships and squadrons
    //   trapped where a base fell) where the campaign's log takes them (CampaignLogs.AircraftLost, ShipLost, SquadronLost), for both
    //   sides. A carrier 10 (CarrierAir.IsCarrier: a Kiev too), a capital ship 5 (Commander.CapitalTonnes and more), any other warship 1
    //   (a convoy's escort and an auxiliary too), a nuclear submarine 2, any other 1; aircraft one point a 10, the remainder carried;
    //   a merchant nothing by itself: its convoy is lost (3, once) when half or more of its merchants are sunk ((rework N3) a named convoy's:
    //   a lane's traffic in a battle costs nothing here, its lanes pay instead);
    // - the player's Admiralty operations accomplished +5 or failed -5, and his war-plan objectives taken +5 or not -5 (Admiralty; plain
    //   orders, offers lapsed and operations called off nothing); an AI landing beaten off, given up at the beach, short of its
    //   battalions or sunk -5 to its side (AI/InvasionTask; one that takes its base counts through the base; (no points deducted
    //   if the AI retargets its invasion) one called back to retake a port lost, or whose base another landing took, costs nothing);
    // - an airliner shot down, -8 to the side that fired (Battles.AirlinersDown);
    // - (rework SAR) a played battle's search and rescue, both sides: +0.2 a crew of its own saved, +0.3 an enemy crew
    //   captured, -0.2 a crew of its own left in the rafts where the enemy holds the area, +1 a commander captured (Sim/Rescues: Rescue);
    // - war weariness, both sides, 2 a day by the clock each step (Update), half as much again for a side 15 or more
    //   behind the other, written as one change a side a day;
    // - hooks for the later packages, with no content yet: a front's milestone (H), a special forces team captured (J), an event card
    //   (K); (rework N3) a supply lane interdicted, -1 a day each (LaneInterdicted).
    // Each change is told to the player when it is WarWillDefinition.messageAt (3) or more; smaller ones are gathered until they reach it
    // (weariness never: it is steady). Under the fog the values are exact, the causes only what our side knows (WarWillChange.Known,
    // SeenAs): "Enemy war will -5, cause unknown (enemy reports), now 73.". Clamped to 0..Scale (1000; a save begun on 400 its 400, an older save's 100). (Rework D2) Each change checks the thresholds at once
    // (WarEnding.Thresholds: pressure at 100 (an older save's 50: PressureAt), collapse at 0); the talks are WarEnding's; once the war is decided (CampaignState.Decided)
    // nothing here moves the meters. Under the classic rules nothing here acts: every entry returns at once (On).
    internal static class WarWill
    {
        // Where a failure here goes (Plugin: the game's log): the war will never stops the result it comes with. Unset (the tests), it
        // is thrown.
        public static Action<string> Failed;

        // ((Feedback F9) The old scale, an older save's: every meter from 100, pressure at 50. A campaign made since has its sides'
        // starts in the state (WarWillState.Starts, from campaign.json "starts": 224 to 400; the tutorial's 60) and pressure at the rules' 100.)
        public const double OldStart = 100, OldPressureAt = 50;
        private static readonly WarWillDefinition Defaults = new WarWillDefinition();

        public static bool On(CampaignState state) => state != null && state.NewRules;

        public static WarWillDefinition Rules(CampaignState state) => state.Definition?.warWill ?? Defaults;

        // An older save on the old scale: its meters started (Will) before the starts were kept (Starts).
        public static bool OldScale(CampaignState state) => state.WarWill.Starts.Count == 0 && state.WarWill.Will.Count > 0;

        // A side's meter at the start: as kept when the campaign was made; an older save's 100; else the campaign's.
        public static double StartOf(CampaignState state, string sideId) =>
            sideId != null && state.WarWill.Starts.TryGetValue(sideId, out double start) ? start : OldScale(state) ? OldStart : Rules(state).StartOf(sideId);

        // ((One maximum for every meter, 200; now 400) Every meter's top on the new scale, whatever it started at: victories,
        // bases retaken and operations can raise it to this.)
        // ((1.0.1: the max war will raised to 1000, the starts scaled x2.5 too) 1000; PreviousMost, the 1.0 top, a save begun
        // on it keeps.)
        public const double Max = WarWillDefinition.Most, PreviousMost = 400;

        // Where pressure comes: the rules' (100, back to 100/25, whatever the top), an older save's 50.
        public static double PressureAt(CampaignState state) => OldScale(state) ? OldPressureAt : Rules(state).pressureAt;

        // Where the talks open: the rules' (25), on every scale, as in 1.0.
        public static double TalksAt(CampaignState state) => Rules(state).talksAt;

        // A meter's top, and the scale the meters, their marks and the chart are drawn on: 1000 (Max) since 1.0.1, as kept when the campaign was
        // made (WarWillState.Top); a save begun before keeps its own: 400 with its starts kept, the old scale's 100 without.
        public static double Scale(CampaignState state) =>
            OldScale(state) ? OldStart : state.WarWill.Top > 0 ? state.WarWill.Top : state.WarWill.Starts.Count > 0 ? PreviousMost : Max;

        // A side's war will now (the start value for a side not yet in the state).
        public static double Of(CampaignState state, string sideId) =>
            sideId != null && state.WarWill.Will.TryGetValue(sideId, out double will) ? will : StartOf(state, sideId);

        // The side whose own base it is: its campaign.json side, or (a base "captured" in the war's first days, held by its captor at the
        // start) the other side.
        public static string HomeSide(CampaignState state, BaseDefinition b) =>
            b.captured ? state.Definition.sides.FirstOrDefault(s => s.id != b.side)?.id ?? b.side : b.side;

        // A new campaign under the new rules: each side at the start value, weariness counted from now (StateFactory.Create).
        public static void Start(CampaignState state)
        {
            if (!On(state))
                return;
            foreach (SideDefinition side in state.Definition.sides)
            {
                double start = Rules(state).StartOf(side.id);
                state.WarWill.Starts[side.id] = start;
                state.WarWill.Will[side.id] = start;
            }
            // ((1.0.1) The top it is made on, kept: a later change of the top leaves this campaign's as it began.)
            state.WarWill.Top = Max;
            state.WarWill.WearyThrough = state.Now;
            state.WarWill.WearyDay = state.Now.Date;
        }

        // ---- The changes ----

        // A side's meter kept between 0 and the top (Scale: 400, an older save's 100).
        private static double Clamp(CampaignState state, string sideId, double will) => Math.Max(0, Math.Min(Scale(state), will));

        // A change to a side's war will (`amount`: negative, lost), clamped; recorded with why (as the side knows it, `cause`), whether the
        // other side knows of it and as what; told unless `tell` is false (the caller tells several together). Null when nothing was
        // made (the classic rules, a side unknown, nothing to change; nothing left to change, the meter at 0 or 100
        // already: not recorded, so the list never shows a change of 0).
        private static WarWillChange Change(CampaignState state, string sideId, double amount, WarWillCause kind, string cause, bool known,
                                            string seenAs = null, string baseId = null, bool tell = true)
        {
            // ((Rework D2) Frozen once the war is decided: the campaign may go on, the meters stay as they ended.)
            if (!On(state) || state.Decided || sideId == null || state.Definition.Side(sideId) == null || amount == 0 || double.IsNaN(amount))
                return null;
            double before = Of(state, sideId), after = Clamp(state, sideId, before + amount);
            if (after == before)
                return null;
            state.WarWill.Will[sideId] = after;
            var change = new WarWillChange
            {
                When = state.Now, SideId = sideId, Amount = after - before, After = after, Kind = kind, Cause = cause, Known = known,
                SeenAs = seenAs, BaseId = baseId,
            };
            state.WarWill.Add(change);
            // ((Rework D2) A threshold reached by it, at once: pressure (PressureAt), collapse at 0, WarEnding. (Feedback)
            // Not for one told with others (`tell` false: a base and its airfields): the caller checks them once all are made, so the
            // pressure message quotes the meter after the whole event, not between its changes.)
            if (tell)
            {
                Tell(state, sideId, change.Amount, Why(state, change));
                WarEnding.Thresholds(state);
            }
            return change;
        }

        // What the player's message says of a change: ours as it is, the enemy's as our reports have it (null: unknown to us).
        private static string Why(CampaignState state, WarWillChange change) =>
            state.IsPlayerSide(change.SideId) || change.Known ? change.CauseFor(state.PlayerSideId) : null;

        // The player told of a side's change (`why` null: its cause unknown to us), when it is messageAt or more; a smaller one gathered with
        // the side's others not told yet, told together once they reach it ("smaller changes since 12 May 14:00").
        private static void Tell(CampaignState state, string sideId, double amount, string why)
        {
            double at = Rules(state).messageAt;
            if (amount == 0)
                return;
            if (Math.Abs(amount) >= at)
            {
                Say(state, sideId, amount, why, MessageLevel.Notice);
                return;
            }
            WarWillState will = state.WarWill;
            if (!will.Untold.TryGetValue(sideId, out double untold) || untold == 0)
                will.UntoldSince[sideId] = state.Now;
            untold += amount;
            if (Math.Abs(untold) >= at)
            {
                DateTime since = will.UntoldSince.TryGetValue(sideId, out DateTime s) ? s : state.Now;
                Say(state, sideId, untold, $"smaller changes since {TimeText.At(since, state.Now)}", MessageLevel.Routine);
                untold = 0;
            }
            will.Untold[sideId] = untold;
        }

        // "Our war will -15 (Yokosuka lost), now 85." (`why` null: the change list's own words) "Enemy war will -5, cause
        // unknown (enemy reports), now 73."
        private static void Say(CampaignState state, string sideId, double amount, string why, MessageLevel level) =>
            state.Tell(state.PlayerSideId, $"{Whose(state, sideId)} war will {Signed(amount)}{(why == null ? $", {WarWillChange.UnknownCause}" : $" ({why})")}, now {Shown(Of(state, sideId))}.",
                       MessageKind.Other, level);

        private static string Whose(CampaignState state, string sideId) =>
            state.IsPlayerSide(sideId) ? "Our" : state.Definition.sides.Count == 2 ? "Enemy" : $"{state.Definition.Side(sideId)?.name ?? sideId}'s";

        public static string Signed(double amount) => amount.ToString("+0.#;-0.#;0", System.Globalization.CultureInfo.InvariantCulture);

        // A meter as the messages give it (whole points; D3 shows it).
        public static string Shown(double will) => Math.Round(will, MidpointRounding.AwayFromZero).ToString("0", System.Globalization.CultureInfo.InvariantCulture);

        // Several changes of one side told as one (a base and its airfields), each recorded on its own.
        private static void TellTogether(CampaignState state, List<WarWillChange> changes)
        {
            foreach (var side in changes.Where(c => c != null).GroupBy(c => c.SideId))
            {
                List<WarWillChange> of = side.ToList();
                List<string> known = of.Select(c => Why(state, c)).Where(w => w != null).ToList();
                Tell(state, side.Key, of.Sum(c => c.Amount), known.Count == 0 ? null : Story.Join(known));
            }
        }

        // ---- Bases ----

        // Bases taken by `captor` (Invasions.Capture: a port and the airfields it supplies), each with its holder before: each holder loses
        // its weight; the captor gets its retaken value back for each that is its own (HomeSide). Told a side at once.
        public static void PlaceTaken(CampaignState state, IEnumerable<(BaseDefinition Base, string Holder)> taken, string captor) =>
            Guard("a base taken", () =>
            {
                if (!On(state))
                    return;
                WarWillDefinition rules = Rules(state);
                var before = state.Definition.sides.ToDictionary(s => s.id, s => Of(state, s.id));
                var changes = new List<WarWillChange>();
                foreach (var (b, holder) in taken)
                {
                    if (b == null || holder == null || holder == captor)
                        continue;
                    changes.Add(Change(state, holder, -rules.Lost(b.Weight), WarWillCause.BaseLost, $"{b.name} lost", known: true, baseId: b.id, tell: false));
                    if (HomeSide(state, b) == captor)
                        changes.Add(Change(state, captor, rules.Retaken(b.Weight), WarWillCause.BaseRetaken, $"{b.name} retaken", known: true, baseId: b.id, tell: false));
                }
                TellTogether(state, changes);
                // ((Feedback) The thresholds once the whole event is in: the pressure message quotes the meter after it.)
                WarEnding.Thresholds(state, before);
            });

        // ---- Losses ----

        // ((Rebalance trial) What a side's losses cost it by the difficulty:
        // the player's side 0.75 on Easy, 1 on Normal, 1.25 on Hard; the enemy's 1.25, 1, 0.75. So Hard is a longer and costlier war, not one
        // with more to sink.
        public static double LossFactor(CampaignState state, string sideId)
        {
            double own = state.Difficulty == Difficulty.Easy ? 0.75 : state.Difficulty == Difficulty.Hard ? 1.25 : 1;
            return state.IsPlayerSide(sideId) ? own : 2 - own;
        }

        // ((Rebalance trial) In Career, the losses of a battle his own command fights count OwnCommandLosses times, both sides': what he does
        // weighs more in the war than his share of its battles.)
        public const double OwnCommandLosses = 2;

        private static double OwnCommandFactor(CampaignState state, BattlePlan plan) =>
            Career.On(state) && plan.Units.Any(u => u.TaskForce != null && state.IsPlayerSide(u.SideId) && Career.Commands(state, u.TaskForce)) ? OwnCommandLosses : 1;

        private enum ShipLoss { None, Carrier, Capital, Warship, NuclearSubmarine, Submarine }

        // What a ship lost costs her side (a merchant: nothing by herself).
        private static ShipLoss Classify(IUnitCatalog catalog, string unitIni, Hull hull)
        {
            ShipSpec spec = catalog.Ship(unitIni);
            if (spec?.Merchant == true || spec == null && unitIni != null && unitIni.StartsWith("civ_ms_"))
                return ShipLoss.None;
            if (catalog.IsSubmarine(unitIni))
                return spec?.Nuclear == true ? ShipLoss.NuclearSubmarine : ShipLoss.Submarine;
            if (spec != null && (spec.HasRole("Carrier") || CarrierAir.IsCarrier(catalog, spec, hull)))
                return ShipLoss.Carrier;
            return spec != null && spec.DisplacementT >= AI.Commander.CapitalTonnes ? ShipLoss.Capital : ShipLoss.Warship;
        }

        private static double PointsOf(WarWillDefinition rules, ShipLoss loss) => loss switch
        {
            ShipLoss.Carrier => rules.carrier,
            ShipLoss.Capital => rules.capitalShip,
            ShipLoss.Warship => rules.warship,
            ShipLoss.NuclearSubmarine => rules.nuclearSubmarine,
            ShipLoss.Submarine => rules.submarine,
            _ => 0,
        };

        // `count` more aircraft of a side lost: the points they bring with the side's remainder (one an aircraftPerPoint), the rest kept.
        private static int AircraftPoints(CampaignState state, string sideId, int count)
        {
            if (count <= 0)
                return 0;
            int per = Math.Max(1, Rules(state).aircraftPerPoint);
            int total = (state.WarWill.AircraftUncounted.TryGetValue(sideId, out int had) ? had : 0) + count;
            state.WarWill.AircraftUncounted[sideId] = total % per;
            return total / per;
        }

        // A convoy lost: its points once (none if counted before).
        private static double ConvoyPoints(CampaignState state, TaskForce convoy) =>
            convoy?.Convoy != null && state.WarWill.ConvoysLost.Add(convoy.Id) ? Rules(state).convoy : 0;

        // One side's losses of an event, as words: "carrier Kitty Hawk, 2 warships sunk; 14 aircraft lost; convoy Pearl 3 lost".
        private sealed class Tally
        {
            public readonly List<string> Named = new List<string>();
            public readonly Dictionary<string, int> Counted = new Dictionary<string, int>();
            public int Aircraft;
            public readonly List<string> Convoys = new List<string>();

            public void Count(string what) => Counted[what] = (Counted.TryGetValue(what, out int n) ? n : 0) + 1;

            public string Text()
            {
                var parts = new List<string>();
                List<string> ships = Named.Concat(Counted.Select(c => c.Value == 1 ? $"1 {c.Key}" : $"{c.Value} {Plural(c.Key)}")).ToList();
                if (ships.Count > 0)
                    parts.Add($"{string.Join(", ", ships)} sunk");
                if (Aircraft > 0)
                    parts.Add($"{Aircraft} aircraft lost");
                parts.AddRange(Convoys.Select(c => $"{c} lost"));
                return string.Join("; ", parts);
            }

            private static string Plural(string what) => what.EndsWith("ship") ? what + "s" : what.EndsWith("submarine") ? what + "s" : what;
        }

        private static string Kind(ShipLoss loss) => loss switch
        {
            ShipLoss.Carrier => "carrier",
            ShipLoss.Capital => "capital ship",
            ShipLoss.NuclearSubmarine => "nuclear submarine",
            ShipLoss.Submarine => "submarine",
            _ => "warship",
        };

        // A battle's, a landing's or an air strike's losses, both sides (Recaps.Count, as it counts them): one change a side, its ships,
        // aircraft (`wingLost`: carriers' aircraft lost aboard or aloft, not units of the plan; `parkedLost`: a field's parked ones) and
        // the convoys it cost; `sight`: what our side saw of the enemy's (null: all of it), so that the enemy's change reads as our report
        // has it ("2 unidentified ships sunk"). Ours are known to the enemy, which fought them; the enemy's to us, our report listed them.
        public static void Losses(CampaignState state, IUnitCatalog catalog, BattlePlan plan, ICollection<string> destroyed,
                                  IReadOnlyList<(string SideId, string CarrierTag, string UnitIni)> wingLost,
                                  IReadOnlyList<(string SideId, string UnitIni, string Field)> parkedLost,
                                  Func<BattleUnit, Scoring.Sight> sight, string happened, string place) =>
            Guard("a battle's losses", () =>
            {
                if (!On(state) || plan == null || destroyed == null)
                    return;
                WarWillDefinition rules = Rules(state);
                string where = $"{(string.IsNullOrEmpty(happened) ? "Battle" : happened)}, {place ?? CampaignLogs.Place(state, plan.Engagement.Point)}";
                var hullsSunk = new HashSet<int>(plan.Units.Where(u => u.Hull != null && destroyed.Contains(u.Tag)).Select(u => u.Hull.Id));
                foreach (SideDefinition side in state.Definition.sides)
                {
                    bool ours = state.IsPlayerSide(side.id);
                    var told = new Tally();
                    var seen = new Tally();
                    double points = 0;
                    List<BattleUnit> lost = plan.Units.Where(u => u.SideId == side.id && u.Kind != BattleUnitKind.Field && destroyed.Contains(u.Tag)).ToList();
                    foreach (BattleUnit ship in lost.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                    {
                        ShipLoss loss = Classify(catalog, ship.UnitIni, ship.Hull);
                        if (loss == ShipLoss.None)
                            continue;
                        points += PointsOf(rules, loss);
                        string name = string.IsNullOrEmpty(ship.Hull?.Name) ? catalog.DisplayName(ship.UnitIni) : Hull.ShortName(ship.Hull.Name);
                        if (loss == ShipLoss.Carrier || loss == ShipLoss.Capital)
                            told.Named.Add($"{Kind(loss)} {name}");
                        else
                            told.Count(Kind(loss));
                        // (As our report names the enemy's: by its class once identified, else "unidentified ship".)
                        if (sight != null && sight(ship) != Scoring.Sight.Identified)
                            seen.Count(ship.Kind == BattleUnitKind.Submarine ? "unidentified submarine" : "unidentified ship");
                        else if (loss == ShipLoss.Carrier || loss == ShipLoss.Capital)
                            seen.Named.Add($"{Kind(loss)} ({catalog.DisplayName(ship.UnitIni)})");
                        else
                            seen.Count(Kind(loss));
                    }
                    int aircraft = lost.Count(u => u.Kind == BattleUnitKind.Aircraft)
                                   + (wingLost?.Count(l => l.SideId == side.id) ?? 0) + (parkedLost?.Count(l => l.SideId == side.id) ?? 0);
                    told.Aircraft = seen.Aircraft = aircraft;
                    points += AircraftPoints(state, side.id, aircraft);
                    // Its convoys that lost half their merchants or more: each once (a convoy sunk whole is no longer in the state).
                    // ((Rework N3) Named convoys only: a lane's traffic put into the battle, Convoy.LaneKey, costs the lanes and the pool, not this.)
                    foreach (var group in lost.Where(u => u.Hull != null && u.TaskForce?.Convoy != null && u.TaskForce.Convoy.LaneKey == null
                                                          && Classify(catalog, u.UnitIni, u.Hull) == ShipLoss.None)
                                 .GroupBy(u => u.TaskForce))
                    {
                        TaskForce convoy = group.Key;
                        Convoy c = convoy.Convoy;
                        if (c.Ships <= 0)
                            continue;
                        int afloat = state.TaskForces.Contains(convoy) ? c.Merchants(convoy).Count(h => !hullsSunk.Contains(h.Id)) : 0;
                        if (afloat > c.Ships * (1 - rules.convoyLostShare) + 1e-9)
                            continue;
                        double convoyPoints = ConvoyPoints(state, convoy);
                        if (convoyPoints == 0)
                            continue;
                        points += convoyPoints;
                        told.Convoys.Add($"convoy {convoy.Name}");
                        seen.Convoys.Add("a convoy");
                    }
                    if (points == 0)
                        continue;
                    // (No fog, or ours: the enemy fought them; our side's own view of the enemy's is its report's, sight.)
                    points *= LossFactor(state, side.id) * OwnCommandFactor(state, plan);
                    WarWillChange change = Change(state, side.id, -points, WarWillCause.Losses, $"{where}: {told.Text()}", known: true, seenAs: ours ? null : $"{where}: {seen.Text()}");
                    // ((Rework Q3.2) Kept with its battle's id: the report's WAR WILL.)
                    if (change != null)
                        change.Engagement = plan.Engagement.Id;
                }
            });

        // ((Rework Q3.2) What a kept report's battle or strike did to each side's war will (its Losses changes, by its engagement): ours and
        // theirs, and what each was for as the player knows it ("a destroyer, 4 aircraft"; "" for none); null where it can't be told honestly:
        // the classic rules, a report not kept (a test's), one saved before its changes kept their battle (no profile data: LostUnits null),
        // or one older than the change list kept (its oldest dropped). No change for a side: 0 (its losses moved nothing).
        public static (double Ours, double Theirs, string OurCause, string TheirCause)? OfReport(CampaignState state, BattleReport report)
        {
            if (!On(state) || report?.Player?.LostUnits == null || !state.Reports.Contains(report.SharedIndex ?? report))
                return null;
            List<WarWillChange> changes = state.WarWill.Changes;
            if (state.WarWill.Dropped > 0 && (changes.Count == 0 || changes[0].When > report.At))
                return null;
            double ours = 0, theirs = 0;
            string ourCause = "", theirCause = "";
            // (Why after its place: "Battle, 40 nm from Sasebo: a destroyer".)
            string Why(WarWillChange c)
            {
                string cause = c.CauseFor(state.PlayerSideId) ?? "";
                int colon = cause.IndexOf(": ", StringComparison.Ordinal);
                return colon >= 0 ? cause.Substring(colon + 2) : cause;
            }
            foreach (WarWillChange change in changes)
                if (change.Engagement == report.EngagementId && change.Engagement != 0 && change.Kind == WarWillCause.Losses)
                {
                    if (change.SideId == report.PlayerSideId)
                    {
                        ours += change.Amount;
                        ourCause = Why(change);
                    }
                    else if (change.SideId == report.Enemy?.SideId)
                    {
                        theirs += change.Amount;
                        theirCause = Why(change);
                    }
                }
            return (ours, theirs, ourCause, theirCause);
        }

        // Aircraft of a side lost outside a battle (CampaignLogs.AircraftLost, SquadronLost): `happened` how ("Ran out of fuel"); `known`:
        // whether the other side knows of it (a squadron lost with the base it took; not a flight that ran dry far away).
        public static void AircraftLost(CampaignState state, string sideId, int count, string happened, bool known) =>
            Guard("aircraft lost", () =>
            {
                if (!On(state) || sideId == null || count <= 0)
                    return;
                int points = AircraftPoints(state, sideId, count);
                if (points > 0)
                    Change(state, sideId, -points * LossFactor(state, sideId), WarWillCause.Losses, $"{happened}: {count} aircraft lost", known);
            });

        // A ship of a side lost outside a battle (CampaignLogs.ShipLost: a group trapped in a port that fell, with no way out; the captor
        // saw it). Not a convoy's (its merchants or escort) caught in port when its base fell (SupplyFleet.OnCaptured): the base's weight is
        // that loss (a depot's idle convoys, twenty at Yokosuka, would cost 80 more); a convoy counts as it is sunk at sea, in a battle.
        public static void ShipLost(CampaignState state, IUnitCatalog catalog, TaskForce group, Hull hull, string happened) =>
            Guard("a ship lost", () =>
            {
                if (!On(state) || group == null || hull == null || group.Convoy != null)
                    return;
                ShipLoss loss = Classify(catalog, hull.UnitIni, hull);
                if (loss == ShipLoss.None)
                    return;
                string name = string.IsNullOrEmpty(hull.Name) ? catalog.DisplayName(hull.UnitIni) : Hull.ShortName(hull.Name);
                Change(state, group.SideId, -PointsOf(Rules(state), loss) * LossFactor(state, group.SideId), WarWillCause.Losses, $"{happened}: {Kind(loss)} {name} lost", known: true);
            });

        // ---- Operations, landings, airliners ----

        // An operation of the player's ended done or failed (Admiralty: an Admiralty operation, a war-plan objective), `what` saying so:
        // +5 or -5. His staff's plans are not the enemy's to know.
        // ((Rebalance trial: a smaller war will penalty for an operation that fails in the AI's hands, since the AI's fail often)
        // `handed`: in a commander's hands when it ended (AdmiraltyOperation.HandedTo): failed, it
        // costs operationHandedFailed (1), not 5; done, the same +5.)
        public static void Operation(CampaignState state, string sideId, string what, bool done, bool handed = false) =>
            Guard("an operation", () =>
            {
                if (On(state))
                    Change(state, sideId, done ? Rules(state).operation : -(handed ? Rules(state).operationHandedFailed : Rules(state).operation),
                           WarWillCause.Operation, what, known: false);
            });

        // An AI landing beaten off, given up at the beach or sunk (AI/InvasionTask, AI/Commander.Plan): -5 to its side, once a landing
        // (InvasionTask.WarWillCounted, also set at no cost for one retargeted or whose base fell to another: no points deducted if
        // the AI retargets its invasion); `how`: "beaten off", "called off", "destroyed"; `known`: the player saw it.
        public static void LandingFailed(CampaignState state, string sideId, AI.InvasionTask task, string how, bool known = true) =>
            Guard("a landing", () =>
            {
                if (!On(state) || task == null || task.WarWillCounted || task.Landed)
                    return;
                task.WarWillCounted = true;
                string target = state.Base(task.BaseId)?.name ?? "a base";
                Change(state, sideId, -Rules(state).aiLanding, WarWillCause.Landing, $"Landing on {target} {how}", known);
            });

        // ((P6 D3) A game master's feint that turned home at no cost (its InvasionTask counted then), then beaten or
        // sunk on its way home (AI/EnemyLandings.FeintCaught, once): -5 as LandingFailed, its line the same.)
        public static void FeintCaught(CampaignState state, string sideId, string target, string how) =>
            Guard("a landing", () =>
            {
                if (On(state))
                    Change(state, sideId, -Rules(state).aiLanding, WarWillCause.Landing, $"Landing on {target ?? "a base"} {how}", known: true);
            });

        // An airliner shot down by `sideId` (Battles.AirlinersDown): -8 to it, the world knows.
        public static void AirlinerDown(CampaignState state, string sideId, string what) =>
            Guard("an airliner", () =>
            {
                if (On(state))
                    Change(state, sideId, -Rules(state).airliner, WarWillCause.Airliner, what, known: true);
            });

        // ((1.0.1 package 5, item 14) A neutral merchant or fishing boat sunk by `sideId` (Battles.NeutralShipsSunk): `share` of an airliner's
        // loss to it, the world knows (the airliner's kind: civilians killed).)
        public static void NeutralSunk(CampaignState state, string sideId, double share, string what) =>
            Guard("a neutral vessel", () =>
            {
                if (On(state))
                    Change(state, sideId, -Rules(state).airliner * share, WarWillCause.Airliner, what, known: true);
            });

        // ---- Hooks for the later packages (no content yet) ----

        // (Package H) A front's milestone (a city fallen, a line held): `amount` as the front's rules give it.
        public static void FrontMilestone(CampaignState state, string sideId, double amount, string what) =>
            Guard("a front's milestone", () => Change(state, sideId, amount, WarWillCause.Front, what, known: true));

        // (Package J) A special forces team of `sideId` captured.
        public static void TeamCaptured(CampaignState state, string sideId, double amount, string what) =>
            Guard("a team captured", () => Change(state, sideId, amount, WarWillCause.SpecialForces, what, known: true));

        // (Package K) An event card's change, as on the card.
        public static void EventCard(CampaignState state, string sideId, double amount, string what, bool known = true) =>
            Guard("an event card", () => Change(state, sideId, amount, WarWillCause.EventCard, what, known));

        // (Package N) A supply lane of `sideId` interdicted: (rework N3) -1 a day for each lane under 30 %, no cap, charged a day at
        // a time (Sim/Lanes/LaneAttrition.CloseDay); a weakest segment several lanes share counted once.
        public static void LaneInterdicted(CampaignState state, string sideId, double amount, string what, bool known) =>
            Guard("a lane interdicted", () => Change(state, sideId, amount, WarWillCause.Lane, what, known));

        // ((Rework F4, traits.json "media_personality": "a battle won by its group with a capital ship in it: +1 war will at home") A commander's
        // good press, as an operation's news (its cause Operation: no new cause for the panels to name).
        // ((Rework G7) `known`: a ministry struck is told to the striker too, Sim/LandSites.)
        public static void Press(CampaignState state, string sideId, double amount, string what, bool known = false) =>
            Guard("a commander's press", () => Change(state, sideId, amount, WarWillCause.Operation, what, known));

        // ((Rework SAR) A played battle's search and rescue for `sideId`, one change a side a battle (Sim/Rescues: +0.2 a crew of
        // its own saved, +0.3 an enemy crew captured, -0.2 a crew of its own left in the rafts where the enemy holds the area), and a commander
        // captured (+1 to his captors). Known to both: it happened in a battle both fought.
        public static void Rescue(CampaignState state, string sideId, double amount, string what) =>
            Guard("a battle's search and rescue", () => Change(state, sideId, amount, WarWillCause.Rescue, what, known: true));

        // ---- War weariness ----

        // Each step (CampaignSim): weariness up to now, a day at a time; each campaign day ended written as one change a side.
        public static void Update(CampaignState state) =>
            Guard("war weariness", () =>
            {
                if (!On(state) || state.Decided)
                    return;
                WarWillState will = state.WarWill;
                var before = state.Definition.sides.ToDictionary(s => s.id, s => Of(state, s.id));
                // ((F6) An older save's hours from its change list, before this step's weariness writes more to it.)
                RecordHours(state, backfillOnly: true);
                if (will.WearyThrough == default)
                {
                    will.WearyThrough = state.Now;
                    will.WearyDay = state.Now.Date;
                    return;
                }
                if (will.WearyDay == default || will.WearyDay > will.WearyThrough)
                    will.WearyDay = will.WearyThrough.Date;
                while (will.WearyThrough < state.Now)
                {
                    DateTime dayEnd = will.WearyDay.AddDays(1);
                    DateTime to = state.Now < dayEnd ? state.Now : dayEnd;
                    foreach (var taken in Weary(state, (to - will.WearyThrough).TotalHours))
                        will.WearyToday[taken.Key] = (will.WearyToday.TryGetValue(taken.Key, out double had) ? had : 0) + taken.Value;
                    will.WearyThrough = to;
                    if (to < dayEnd)
                        break;
                    CloseDay(state, dayEnd);
                    will.WearyDay = dayEnd;
                }
                RecordHours(state);
                WarEnding.Thresholds(state, before);
            });

        // ((Feedback F6: the war will chart moves hourly) The chart's hours up to now (WarWillState.Hourly): each side's meter
        // at each whole hour since the campaign's start, taken by the first step past it. An older save's, none yet, filled first from its
        // change list: each hour at the last change's value by its end (its weariness then a step a day, as it was written); `backfillOnly`:
        // that alone (the step's start).
        private static void RecordHours(CampaignState state, bool backfillOnly = false)
        {
            DateTime start = state.Definition.start;
            int hours = Math.Max(0, (int)Math.Floor((state.Now - start).TotalHours));
            foreach (SideDefinition side in state.Definition.sides)
            {
                if (!state.WarWill.Hourly.TryGetValue(side.id, out List<double> list))
                    state.WarWill.Hourly[side.id] = list = FromChanges(state, side.id, hours);
                while (!backfillOnly && list.Count < hours)
                    list.Add(Of(state, side.id));
            }
        }

        // A side's meter at the end of each of the first `hours` hours, from the change list (the start value before the first change; the
        // first kept change's value before it once older ones were dropped).
        internal static List<double> FromChanges(CampaignState state, string sideId, int hours)
        {
            DateTime start = state.Definition.start;
            List<WarWillChange> changes = state.WarWill.Changes.Where(c => c.SideId == sideId).ToList();
            double last = state.WarWill.Dropped > 0 && changes.Count > 0 ? changes[0].After - changes[0].Amount : StartOf(state, sideId);
            var values = new List<double>(hours);
            int next = 0;
            for (int h = 0; h < hours; h++)
            {
                DateTime end = start.AddHours(h + 1);
                while (next < changes.Count && changes[next].When <= end)
                    last = changes[next++].After;
                values.Add(last);
            }
            return values;
        }

        // The rate a side wearies at now, points a day: wearinessPerDay, behindFactor times as much for a side behind (Behind).
        public static double WearinessRate(CampaignState state, string sideId)
        {
            WarWillDefinition rules = Rules(state);
            return rules.wearinessPerDay * (Behind(state, sideId) ? rules.behindFactor : 1);
        }

        // (A side is behind when another side leads it by behindBy or more beyond the lead that side had at
        // the start (StartOf): the gap a campaign opens with costs nothing, so East Asia's blue, 68 below red at the start, wearies at the
        // plain rate until red leads by 68 + behindBy. Only the gap of the side that starts lower is left out: a side that starts ahead is
        // behind, as before, once the other leads it by behindBy (losing part of a head start is not being behind).)
        public static bool Behind(CampaignState state, string sideId)
        {
            WarWillDefinition rules = Rules(state);
            double mine = Of(state, sideId);
            return state.Definition.sides.Any(s => s.id != sideId && Of(state, s.id) - mine - StartGap(state, sideId, s.id) >= rules.behindBy - 1e-9);
        }

        // How far `sideId` starts below `other` (0 when it starts level or ahead).
        public static double StartGap(CampaignState state, string sideId, string other) => Math.Max(0, StartOf(state, other) - StartOf(state, sideId));

        // `hours` of weariness, both sides at the rates they have at its start (a step's: a minute; the test menu's: an hour); what each
        // lost, clamped at 0.
        private static Dictionary<string, double> Weary(CampaignState state, double hours)
        {
            var taken = new Dictionary<string, double>();
            if (!(hours > 0))
                return taken;
            Dictionary<string, double> rates = state.Definition.sides.ToDictionary(s => s.id, s => WearinessRate(state, s.id));
            foreach (var rate in rates)
            {
                double before = Of(state, rate.Key), after = Clamp(state, rate.Key, before - rate.Value * hours / 24);
                state.WarWill.Will[rate.Key] = after;
                taken[rate.Key] = after - before;
            }
            return taken;
        }

        // A campaign day's weariness written, a change a side (not told: it is steady).
        private static void CloseDay(CampaignState state, DateTime dayEnd)
        {
            WarWillState will = state.WarWill;
            foreach (var day in will.WearyToday.Where(d => d.Value != 0).OrderBy(d => d.Key).ToList())
                will.Add(new WarWillChange
                {
                    When = dayEnd, SideId = day.Key, Amount = day.Value, After = Of(state, day.Key), Kind = WarWillCause.Weariness,
                    Cause = $"War weariness, {TimeText.Day(dayEnd.AddDays(-1))}", Known = true,
                });
            will.WearyToday.Clear();
        }

        // ---- The test menu (F7, UI/Cheats: dev panel rows to test things quickly) ----

        // A side's war will moved by `amount`, told as any change.
        public static void TestShift(CampaignState state, string sideId, double amount) =>
            Change(state, sideId, amount, WarWillCause.Test, "test menu", known: true);

        // A side's war will set to `value`.
        public static void TestSet(CampaignState state, string sideId, double value) =>
            Change(state, sideId, Clamp(state, sideId, value) - Of(state, sideId), WarWillCause.Test, "test menu", known: true);

        // `days` of weariness at once, an hour at a time (the behind rate followed as it comes), a change a side.
        public static void TestWeariness(CampaignState state, double days)
        {
            if (!On(state) || state.Decided)
                return;
            var before = state.Definition.sides.ToDictionary(s => s.id, s => Of(state, s.id));
            var taken = new Dictionary<string, double>();
            for (double hour = 0; hour < days * 24 - 1e-9; hour++)
                foreach (var side in Weary(state, Math.Min(1, days * 24 - hour)))
                    taken[side.Key] = (taken.TryGetValue(side.Key, out double had) ? had : 0) + side.Value;
            foreach (var side in taken.Where(t => t.Value != 0).OrderBy(t => t.Key))
                state.WarWill.Add(new WarWillChange
                {
                    When = state.Now, SideId = side.Key, Amount = side.Value, After = Of(state, side.Key), Kind = WarWillCause.Test,
                    Cause = $"{days:0.#} days of war weariness (test menu)", Known = true,
                });
            WarEnding.Thresholds(state, before);
        }

        // "War will: ours 74, the enemy's 51." (The test menu's line.)
        public static string Summary(CampaignState state)
        {
            if (!On(state))
                return "Classic rules: this campaign has no war will.";
            string theirs = string.Join(", ", state.Definition.sides.Where(s => !state.IsPlayerSide(s.id)).Select(s => Shown(Of(state, s.id))));
            string war = state.Decided ? $" The war is over: {WarEnding.Name(WarEnding.TierOf(state, state.PlayerSideId))}."
                : WarEnding.TermsAvailable(state) ? " Talks: we may offer terms." : state.WarWill.Offer != null ? " An offer waits for our answer." : "";
            return $"War will: ours {Shown(Of(state, state.PlayerSideId))}, the enemy's {theirs}.{war}";
        }

        // A failure here logged (Failed), never in the way of what it comes with; thrown when nothing takes it (the tests).
        private static void Guard(string what, Action change)
        {
            try
            {
                change();
            }
            catch (Exception e) when (Failed != null)
            {
                Failed($"The war will could not take {what}: {e}");
            }
        }
    }
}
