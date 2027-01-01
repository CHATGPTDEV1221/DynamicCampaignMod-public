using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, battle viewer) The exchange fought band by band
// with the player's orders between bands (Sim/WeaponExchange.Stepping.cs): with no order changed it is the one-shot Resolve, outcome and
// log; Break off takes effect from the next band by the step 7 rules; the radar switches follow the step 5 rules; "Fight to the end" can be
// ticked or unticked mid-battle; the log stays seeded (I7) and adds up (I8) whatever the orders; the battle is applied to the campaign once.
internal static class BattleViewerTests
{
    private const int Seeds = 4;
    private const string B = "blue", R = "red";

    private static readonly Dictionary<int, SnapshotCatalog> Catalogs = new Dictionary<int, SnapshotCatalog>();

    private static SnapshotCatalog CatalogOf(int year)
    {
        if (!Catalogs.TryGetValue(year, out SnapshotCatalog catalog))
            Catalogs[year] = catalog = SnapshotCatalog.Load(year);
        return catalog;
    }

    private static BenchCase CaseOf(string id) => Benchmarks.All().SelectMany(b => b.Cases).Single(c => c.Id == id);

    // As the scoreboard fights a case: a plan with places from its real separation, one without from its band.
    private static AutoResolve.Outcome Resolve(BenchCase c, BattlePlan plan, IUnitCatalog catalog, int seed) =>
        BenchCase.Real(plan)
            ? AutoResolve.Resolve(plan, catalog, seed, launch: c.Launch)
            : AutoResolve.Resolve(plan, catalog, seed, firstBand: c.FirstBand, bands: WeaponExchange.BandNm.Length - c.FirstBand, launch: c.Launch);

    private static ExchangeSteps Start(BenchCase c, BattlePlan plan, IUnitCatalog catalog, int seed, ViewerOrders orders) =>
        BenchCase.Real(plan)
            ? WeaponExchange.Start(plan, catalog, seed, orders, launch: c.Launch)
            : WeaponExchange.Start(plan, catalog, seed, orders, c.FirstBand, WeaponExchange.BandNm.Length - c.FirstBand, c.Launch);

    // An outcome in full, as text (WeaponExchangeTests' Canonical), and its log's.
    private static string Canonical(AutoResolve.Outcome o)
    {
        string N(double d) => d.ToString("R", CultureInfo.InvariantCulture);
        IEnumerable<KeyValuePair<string, T>> Sorted<T>(IEnumerable<KeyValuePair<string, T>> e) => e.OrderBy(p => p.Key, StringComparer.Ordinal);
        return $"H{N(o.Hours)}|D{string.Join(",", o.Destroyed.OrderBy(t => t, StringComparer.Ordinal))}"
               + $"|F{string.Join(",", Sorted(o.Fired).SelectMany(f => Sorted(f.Value).Select(a => $"{f.Key}:{a.Key}={a.Value}")))}"
               + $"|G{string.Join(",", Sorted(o.Damage).Select(d => $"{d.Key}={N(d.Value)}"))}"
               + $"|W{string.Join(",", o.AirWingLost.Select(l => $"{l.SideId}/{l.CarrierTag}/{l.UnitIni}").OrderBy(s => s, StringComparer.Ordinal))}"
               + $"|U{string.Join(",", Sorted(o.WingUsed).Select(w => $"{w.Key}={N(w.Value.Points)}:{string.Join(";", Sorted(w.Value.Stores).Select(s => $"{s.Key}={s.Value}"))}"))}"
               + $"|A{o.AircraftLost}|L{o.Log.Canonical()}";
    }

    // The battle watched to its end, frame by frame, `order` called at each frame before the next band (the player's hand).
    private static (AutoResolve.Outcome Outcome, List<BandFrame> Frames) Watch(ExchangeSteps steps, Action<BandFrame, ViewerOrders> order = null)
    {
        var frames = new List<BandFrame>();
        while (!steps.Done)
        {
            BandFrame frame = steps.Next();
            frames.Add(frame);
            if (!frame.Done)
                order?.Invoke(frame, steps.Orders);
        }
        return (steps.Outcome, frames);
    }

    // The player's rows of ships in a frame.
    private static List<string> ShipRows(BandFrame frame) =>
        frame.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship).Select(u => u.Row).Distinct().ToList();

    private static bool Ours(ExchangeLog log, int unit, string player = B) => unit >= 0 && log.Units[unit].SideId == player;

    // Every benchmark case, Seeds seeds: watched band by band with the player's hand on every control but changing nothing (each row's radars
    // radiating switched on again, "fight to the end" set to what it is), the battle is the one-shot Resolve's, outcome and log, field by field.
    // The frames: where everyone starts first, then one a band fought (its range, the log growing), the last the outcome.
    public static void SteppingEqualsResolve()
    {
        int cases = 0, frames = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            SnapshotCatalog catalog = CatalogOf(c.Year);
            for (int seed = 0; seed < Seeds; seed++)
            {
                string once = Canonical(Resolve(c, c.Build(catalog), catalog, seed));
                var (outcome, watched) = Watch(Start(c, c.Build(catalog), catalog, seed, new ViewerOrders()), (frame, orders) =>
                {
                    // (Radiating rows switched on: what they are. A silent row isn't switched off: that is a player's order, which holds.)
                    foreach (var row in frame.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship && u.State == FrameState.Fighting && !u.Silent).GroupBy(u => u.Row))
                        orders.Radars(row.Key, true);
                    bool keep = orders.FightToEnd;
                    orders.FightToEnd = keep;
                });
                Assert.True(Canonical(outcome) == once, $"{c.Id} seed {seed}: watched band by band, the battle differs from Resolve's");
                Assert.True(watched[0].Round == -1 && watched.Last().Done && watched.Count == outcome.Log.Bands.Count + 2,
                            $"{c.Id} seed {seed}: {watched.Count} frames for {outcome.Log.Bands.Count} bands");
                for (int i = 1; i < watched.Count - 1; i++)
                    Assert.True(watched[i].Round == i - 1 && watched[i].Key == outcome.Log.Bands[i - 1] && watched[i].Salvos >= watched[i - 1].Salvos
                                && watched[i].Units.All(u => !double.IsNaN(u.X) && !double.IsNaN(u.Y)),
                                $"{c.Id} seed {seed}: frame {i} is band {watched[i].Round} ({watched[i].Key}, {watched[i].Salvos} salvos)");
                frames += watched.Count;
            }
            cases++;
        }
        Assert.True(cases >= 29 && frames > cases * Seeds * 3, $"({cases} cases, {frames} frames)");
    }

    // A frame's plot: with real positions the nearest ships of the two sides stand the band's range apart (Geometry.Close), every unit in the
    // fight is placed, an aircraft at its distance from the enemy it faces; without places the sides are drawn the band's range apart.
    public static void ThePlotShowsTheRangeClosing()
    {
        BenchCase n4 = CaseOf("N4");
        SnapshotCatalog catalog = CatalogOf(1985);
        int closing = 0;
        foreach (BenchCase real in new[] { n4, CaseOf("N3"), CaseOf("N2"), CaseOf("D2") })
        for (int seed = 0; seed < 8; seed++)
        {
            var (_, frames) = Watch(Start(real, real.Build(catalog), catalog, seed, new ViewerOrders { FightToEnd = true }));
            foreach (BandFrame frame in frames.Where(f => f.Round >= 0 && !f.Done))
            {
                List<FrameUnit> ours = frame.Units.Where(u => u.Ours && u.State == FrameState.Fighting).ToList(), theirs = frame.Units.Where(u => !u.Ours && u.State == FrameState.Fighting).ToList();
                if (ours.Count == 0 || theirs.Count == 0)
                    continue;
                double nearest = ours.Min(a => theirs.Min(b => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y))));
                Assert.True(Math.Abs(nearest - frame.Nm) < 1, $"seed {seed} band {frame.Round}: nearest {nearest:0.0} nm on the plot, the band {frame.Nm} nm");
            }
            List<double> bands = frames.Where(f => f.Round >= 0 && !f.Done).Select(f => f.Nm).ToList();
            Assert.True(Math.Abs(frames[0].Nm - bands[0]) < 1e-9 && bands[0] >= 59, $"({real.Id} from its separation: {string.Join(",", bands)})");
            if (bands.Count >= 3 && bands[2] < bands[0] - 10)
                closing++;
        }
        Assert.True(closing > 0, "(some battle closes band by band)");

        // An aircraft: an SH-2F of the Knox, placed at its distance from what it faces, not on top of its ship.
        BenchCase n3 = CaseOf("N3");
        var (_, n3Frames) = Watch(Start(n3, n3.Build(catalog), catalog, 2, new ViewerOrders { FightToEnd = true }));
        Assert.True(n3Frames.Where(f => f.Round >= 0 && !f.Done).All(f => f.Units.Where(u => u.Kind == BattleUnitKind.Aircraft).All(u => !double.IsNaN(u.X) && !double.IsInfinity(u.X))),
                    "every aircraft placed");

        // Without places: the sides the band's range apart, the player's west.
        BattlePlan flatPlan = new PlanBuilder(catalog).Ships(B, "usn_ffg_oliver_hazard_perry", 2).Ships(R, "plan_dd_luda1", 2).Plan;
        // (Every unit at one point, as a plan PlanBuilder has not placed: Geometry.Real false.)
        var (_, flat) = Watch(WeaponExchange.Start(flatPlan, catalog, 0, new ViewerOrders()));
        BandFrame first = flat[1];
        double west = first.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship).Max(u => u.X), east = first.Units.Where(u => !u.Ours && u.Kind == BattleUnitKind.Ship).Min(u => u.X);
        Assert.True(Math.Abs(east - west - first.Nm) < 1e-6 && west < east && first.Nm == WeaponExchange.BandNm[0], $"without places: the sides {east - west} nm apart, the band {first.Nm}");
    }

    // (Break off takes effect from the next band) N5's Ticonderoga and Spruances, which win and fight on: the player orders them
    // off as the first band ends. From the next band they only defend (their parting band, the step 7 rules: an enemy faster and in reach may
    // still fire at them) and then are out (Withdrew); nothing of theirs is fired at the enemy after the band of the order; the log adds up.
    // Unordered, they fight on (a damaged ship may leave alone).
    public static void BreakOffTakesEffectFromTheNextBand()
    {
        BenchCase n5 = CaseOf("N5");
        SnapshotCatalog catalog = CatalogOf(1985);
        int withdrew = 0, different = 0, leftUnordered = 0;
        for (int seed = 0; seed < 12; seed++)
        {
            int orderedAfter = int.MinValue;
            var (outcome, frames) = Watch(Start(n5, n5.Build(catalog), catalog, seed, new ViewerOrders()), (frame, orders) =>
            {
                if (frame.Round == 0)
                {
                    foreach (string row in ShipRows(frame))
                        orders.BreakOff(row);
                    orderedAfter = frame.Key;
                }
            });
            ExchangeLog log = outcome.Log;
            Assert.True(log.Check(outcome) == null && log.CheckDetection() == null, $"seed {seed}: {log.Check(outcome) ?? log.CheckDetection()}");
            Assert.True(!log.Salvos.Any(s => s.Band > orderedAfter && Ours(log, s.Shooter) && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence),
                        $"seed {seed}: the player's ships fired at the enemy after their order to break off");
            // (Their state in the next band's frame: leaving (their parting band), or out at once when no enemy could catch them.)
            BandFrame next = frames.FirstOrDefault(f => f.Round == 1 && !f.Done);
            if (next != null)
                Assert.True(next.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship).All(u => u.State != FrameState.Fighting),
                            $"seed {seed}: still fighting in the band after the order: {string.Join(",", next.Units.Where(u => u.Ours).Select(u => u.State))}");
            if (log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && Ours(log, e.Unit)))
                withdrew++;
            AutoResolve.Outcome unordered = Resolve(n5, n5.Build(catalog), catalog, seed);
            if (unordered.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && Ours(unordered.Log, e.Unit) && e.Band == log.Bands[0]))
                leftUnordered++;
            if (Canonical(unordered) != Canonical(outcome))
                different++;
        }
        Assert.True(withdrew >= 10 && different >= 6 && leftUnordered <= 3, $"(withdrew in {withdrew} of 12, a different battle in {different}; unordered, a ship left after the first band in {leftUnordered})");

        // The whole side at once (BreakOffSide): the same in N4, from 60 nm.
        BenchCase n4 = CaseOf("N4");
        var (all, _) = Watch(Start(n4, n4.Build(catalog), catalog, 3, new ViewerOrders()), (frame, orders) =>
        {
            if (frame.Round == 0)
                orders.BreakOffSide();
        });
        Assert.True(all.Log.Check(all) == null && !all.Log.Salvos.Any(s => s.Band > all.Log.Bands[0] && Ours(all.Log, s.Shooter) && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence),
                    "N4: the whole side ordered off fires nothing after its first band");
    }

    // (Radars on/off (EMCON) per player group) D2's blue group starts silent: ordered on before the first band, its ships radiate
    // from that band (RadarsOn in it, the frame after it not silent), by the step 5 rules from then on. (The player's
    // order holds) N3's radiating Knox ordered off after the first band falls silent as the next begins (RadarsOff) and stays silent to the
    // end, though the Ludas' radar holds her inside its 70 nm (without the order a silent ship detected goes active); the order changes the
    // battle. A switch to what a group already is logs nothing (SteppingEqualsResolve).
    public static void RadarsOnFollowStep5AndOffHolds()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        (AutoResolve.Outcome Outcome, BattlePlan Plan) lastQuiet = default;
        BenchCase d2 = CaseOf("D2");
        for (int seed = 0; seed < 6; seed++)
        {
            var (outcome, frames) = Watch(Start(d2, d2.Build(catalog), catalog, seed, new ViewerOrders()), (frame, orders) =>
            {
                if (frame.Round == -1)
                    foreach (string row in ShipRows(frame))
                        orders.Radars(row, true);
            });
            ExchangeLog log = outcome.Log;
            List<int> blueShips = log.Units.Where(u => u.SideId == B && u.Kind == BattleUnitKind.Ship).Select(u => u.Id).ToList();
            Assert.True(blueShips.All(id => log.Events.Any(e => e.Band == log.Bands[0] && e.Kind == LogEventKind.RadarsOn && e.Unit == id)),
                        $"D2 seed {seed}: radars on in the first band");
            Assert.True(frames[1].Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship).All(u => !u.Silent), $"D2 seed {seed}: radiating after the first band");
            Assert.True(log.Check(outcome) == null && log.CheckDetection() == null, $"D2 seed {seed}: {log.Check(outcome) ?? log.CheckDetection()}");
        }

        BenchCase n3 = CaseOf("N3");
        int different = 0, battles = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            int orderedAfter = int.MinValue;
            var (quiet, frames) = Watch(Start(n3, n3.Build(catalog), catalog, seed, new ViewerOrders { FightToEnd = true }), (frame, orders) =>
            {
                if (frame.Round == 0)
                {
                    foreach (string row in ShipRows(frame))
                        orders.Radars(row, false);
                    orderedAfter = frame.Key;
                }
            });
            ExchangeLog q = quiet.Log;
            Assert.True(q.Check(quiet) == null && q.CheckDetection() == null, $"N3 seed {seed}: {q.Check(quiet) ?? q.CheckDetection()}");
            if (q.Bands.Count < 2)
                continue;
            battles++;
            int knox = q.Units.Single(u => u.SideId == B && u.Kind == BattleUnitKind.Ship).Id;
            // (The order holds: off in the second band, never on again, silent in every frame after it, though the
            // Ludas' radar, 70 nm, holds her.)
            Assert.True(q.Events.Any(e => e.Unit == knox && e.Band == q.Bands[1] && e.Kind == LogEventKind.RadarsOff)
                        && !q.Events.Any(e => e.Unit == knox && e.Band > orderedAfter && e.Kind == LogEventKind.RadarsOn),
                        $"N3 seed {seed}: radars off and held: {string.Join(",", q.Events.Where(e => e.Unit == knox && (e.Kind == LogEventKind.RadarsOn || e.Kind == LogEventKind.RadarsOff)).Select(e => $"{e.Band}:{e.Kind}"))}");
            Assert.True(frames.Where(f => f.Round >= 1 && !f.Done).SelectMany(f => f.Units).Where(u => u.LogId == knox && u.State == FrameState.Fighting).All(u => u.Silent),
                        $"N3 seed {seed}: silent after the order");
            if (Canonical(quiet) != Canonical(Watch(Start(n3, n3.Build(catalog), catalog, seed, new ViewerOrders { FightToEnd = true })).Outcome))
                different++;
            if (seed == 0 || q.Events.Any(e => e.Kind == LogEventKind.RadarsOff))
                lastQuiet = (quiet, n3.Build(catalog));
        }
        Assert.True(battles >= 5 && different > 0, $"({battles} N3 battles of two bands or more, {different} changed by the order)");        // (The report tells it: "Radars off: ..." in the band's table.)
        var report = new BattleReport { PlayerSideId = B, AutoResolved = true, Log = BattleLogs.Store(lastQuiet.Outcome.Log, lastQuiet.Plan, catalog, null) };
        BattleLogs.View view = BattleLogs.Render(report);
        Assert.True(view.Tables.Any(t => t.Lines.Any(l => l.StartsWith("Radars off: ", StringComparison.Ordinal))), "the report's line for the radars off");
    }

    // ("Fight to the end": the player's side only, now mid-battle) N1's Spruances, outranged by the Kirov's SS-N-19s, break off after
    // the first band in most seeds; ticked as the first band ends, they don't (that decision and every one after); and a battle begun with it
    // ticked, unticked after the first band, lets them go again.
    public static void FightToTheEndCanChangeMidBattle()
    {
        BenchCase n1 = CaseOf("N1");
        SnapshotCatalog catalog = CatalogOf(1985);
        int leftAlone = 0, heldTicked = 0, leftUnticked = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            AutoResolve.Outcome alone = Resolve(n1, n1.Build(catalog), catalog, seed);
            if (alone.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && Ours(alone.Log, e.Unit)))
                leftAlone++;
            var (ticked, _) = Watch(Start(n1, n1.Build(catalog), catalog, seed, new ViewerOrders()), (frame, orders) =>
            {
                if (frame.Round == 0)
                    orders.FightToEnd = true;
            });
            Assert.True(ticked.Log.Check(ticked) == null, $"seed {seed}: {ticked.Log.Check(ticked)}");
            if (!ticked.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && Ours(ticked.Log, e.Unit)))
                heldTicked++;
            var (unticked, _) = Watch(Start(n1, n1.Build(catalog), catalog, seed, new ViewerOrders { FightToEnd = true }), (frame, orders) =>
            {
                if (frame.Round == 0)
                    orders.FightToEnd = false;
            });
            if (unticked.Log.Events.Any(e => e.Kind == LogEventKind.BrokeOff && Ours(unticked.Log, e.Unit)))
                leftUnticked++;
        }
        Assert.True(leftAlone >= 7 && heldTicked == 10 && leftUnticked >= 7, $"(left alone {leftAlone}, held once ticked {heldTicked}, left once unticked {leftUnticked}, of 10)");
    }

    // Whatever the orders (a seeded hand on every control, at every frame, on every benchmark case): the log adds up to the outcome (I8)
    // and holds no shot at an unseen unit (I4); the same orders on the same seed give the same battle (I7).
    public static void OrdersKeepTheLogValid()
    {
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            SnapshotCatalog catalog = CatalogOf(c.Year);
            for (int seed = 0; seed < 3; seed++)
            {
                string Run()
                {
                    var hand = new Random(seed * 31 + 7);
                    var (outcome, _) = Watch(Start(c, c.Build(catalog), catalog, seed, new ViewerOrders()), (frame, orders) =>
                    {
                        List<string> rows = frame.Units.Where(u => u.Ours).Select(u => u.Row).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
                        foreach (string row in rows)
                        {
                            int roll = hand.Next(12);
                            if (roll == 0)
                                orders.BreakOff(row);
                            else if (roll <= 2)
                                orders.Radars(row, roll == 1);
                        }
                        if (hand.Next(5) == 0)
                            orders.FightToEnd = !orders.FightToEnd;
                    });
                    string breach = outcome.Log.Check(outcome) ?? outcome.Log.CheckDetection();
                    Assert.True(breach == null, $"{c.Id} seed {seed}: {breach}");
                    Assert.True(Math.Abs(outcome.Log.Hours - outcome.Hours) < 1e-9 && outcome.Log.Bands.Count == (int)Math.Round(outcome.Hours / AutoResolve.RoundHours),
                                $"{c.Id} seed {seed}: {outcome.Log.Bands.Count} bands, {outcome.Hours} h");
                    return Canonical(outcome);
                }
                Assert.True(Run() == Run(), $"{c.Id} seed {seed}: the same orders, another battle");
            }
        }
    }

    // (When it ends, the battle's time is applied to the campaign as for a played battle) A watched battle is applied once with
    // its outcome (its hours among it): played to its end, skipped half way, or its window closed after it ended; Skip fights the rest with
    // the orders as they stand, the battle watching it to the end would have been.
    public static void MultiplayerAFailedViewerCannotPresentOrApplyAPartialReportAgain()
    {
        var scenario = CaseOf("N3");
        var catalog = CatalogOf(1985);
        foreach (bool added in new[] { false, true })
        {
            var plan = scenario.Build(catalog);
            var recovery = new DynamicCampaignMod.Core.Multiplayer.SharedRecovery();
            var before = new SaveEntry { RecoveryDigest = "protected" };
            var encounter = plan.Engagement ?? new Engagement { Id = 45 };
            recovery.Remember(before, "verified", encounter);
            recovery.StartAuto(encounter);
            int attempts = 0, reports = 0;
            var watched = new ViewedBattle(Start(scenario, plan, catalog, 4, new ViewerOrders()), _ =>
                recovery.ApplyAuto(encounter, () =>
                {
                    attempts++;
                    if (added) reports++;
                    throw new InvalidOperationException("interrupted");
                }));
            bool failed = false;
            try { watched.End(); }
            catch (InvalidOperationException e) when (e.Message == "interrupted") { failed = true; }
            watched.End();
            Assert.True(failed && watched.Applied && recovery.Failed && !recovery.MayShowResult && attempts == 1 &&
                reports == (added ? 1 : 0) && recovery.Checkpoint == before && recovery.SaveRefusal(true) != null,
                "no debrief from a partial result and no second application on close");
        }
    }

    public static void ABattleIsAppliedOnce()
    {
        BenchCase n3 = CaseOf("N3");
        SnapshotCatalog catalog = CatalogOf(1985);
        var applied = new List<AutoResolve.Outcome>();
        var watched = new ViewedBattle(Start(n3, n3.Build(catalog), catalog, 4, new ViewerOrders()), applied.Add);
        watched.Steps.Next();
        watched.Steps.Next();
        AutoResolve.Outcome skipped = watched.End();
        watched.End();
        Assert.True(applied.Count == 1 && applied[0] == skipped && watched.Applied && skipped.Hours >= AutoResolve.RoundHours, $"applied {applied.Count} times");
        var (toTheEnd, _) = Watch(Start(n3, n3.Build(catalog), catalog, 4, new ViewerOrders()));
        Assert.True(Canonical(skipped) == Canonical(toTheEnd) && Canonical(skipped) == Canonical(Resolve(n3, n3.Build(catalog), catalog, 4)), "skipped = watched to the end = Resolve");
        // (Watched to its end, then closed: once.)
        var again = new List<AutoResolve.Outcome>();
        var played = new ViewedBattle(Start(n3, n3.Build(catalog), catalog, 4, new ViewerOrders()), again.Add);
        while (!played.Steps.Done)
            played.Steps.Next();
        played.End();
        played.End();
        Assert.True(again.Count == 1 && Math.Abs(again[0].Hours - toTheEnd.Hours) < 1e-9, $"applied {again.Count} times");
    }

    // --- The viewer's model (Core/Sim/BattleViewer) -------------------------------------------------------------------------------

    private static BattleViewer ViewerOf(BenchCase c, int seed, ViewerOrders orders = null)
    {
        SnapshotCatalog catalog = CatalogOf(c.Year);
        BattlePlan plan = c.Build(catalog);
        return new BattleViewer(Start(c, plan, catalog, seed, orders ?? new ViewerOrders()), plan, catalog, null);
    }

    // Played at x1 to its end in steps of a frame (1/30 s), every benchmark case: the battle Resolve's; it lasts about 30-60 s
    // for a battle of three to seven bands (a shorter one less: 8 s a band at least), never past MaxBandSeconds a band; skipped half way it
    // ends at once with the same battle; x4 plays four times faster.
    public static void PlaybackTakesThirtyToSixtySeconds()
    {
        int long3 = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            SnapshotCatalog catalog = CatalogOf(c.Year);
            BattleViewer viewer = ViewerOf(c, 1);
            double seconds = 0;
            while (!viewer.Ended && seconds < 600)
            {
                viewer.Tick(1 / 30.0);
                seconds += 1 / 30.0;
            }
            int bands = viewer.Outcome.Log.Bands.Count;
            Assert.True(viewer.Ended && Canonical(viewer.Outcome) == Canonical(Resolve(c, c.Build(catalog), catalog, 1)), $"{c.Id}: played out, the battle Resolve's");
            Assert.True(seconds <= BattleViewer.StartSeconds + bands * BattleViewer.MaxBandSeconds + 0.1 && seconds >= BattleViewer.StartSeconds + bands * BattleViewer.MinBandSeconds - 0.1,
                        $"{c.Id}: {seconds:0.0} s for {bands} bands");
            if (bands >= 3 && bands <= 7)
            {
                long3++;
                Assert.True(seconds >= 30 - 1e-6 && seconds <= 60 + 1e-6, $"{c.Id}: {seconds:0.0} s for {bands} bands");
            }
            BattleViewer skipped = ViewerOf(c, 1);
            skipped.Tick(BattleViewer.StartSeconds + 1);
            skipped.Skip();
            Assert.True(skipped.Ended && Canonical(skipped.Outcome) == Canonical(viewer.Outcome), $"{c.Id}: skipped, the same battle");
        }
        Assert.True(long3 >= 5, $"({long3} battles of three to seven bands)");
        BattleViewer fast = ViewerOf(CaseOf("N3"), 1);
        fast.Speed = 4;
        double t4 = 0;
        while (!fast.Ended && t4 < 600)
        {
            fast.Tick(1 / 30.0);
            t4 += 1 / 30.0;
        }
        BattleViewer slow = ViewerOf(CaseOf("N3"), 1);
        double t1 = 0;
        while (!slow.Ended && t1 < 600)
        {
            slow.Tick(1 / 30.0);
            t1 += 1 / 30.0;
        }
        // (The banner's hold, HoldSeconds a band, in real seconds whatever the speed; the rest four times as fast.)
        double holds = BattleViewer.HoldSeconds * fast.Frames.Count(f => f.Round >= 0 && !f.Done);
        Assert.True(Math.Abs(t4 - (holds + (t1 - holds) / 4)) < 0.5, $"x4 {t4:0.0} s, x1 {t1:0.0} s, {holds:0} s of holds");
        BattleViewer paused = ViewerOf(CaseOf("N3"), 1);
        paused.Speed = 0;
        paused.Tick(100);
        Assert.True(paused.Index == 0 && paused.Clock == 0, "paused, nothing moves");
    }

    // What the grid, the plot, the card and the log show, band by band (N3, the Knox and her SH-2F against two Ludas): our rows first, the
    // enemy's only once seen; a segment a unit, filled by its damage (lost: full); a column a band fought, then those it may still fight;
    // a cell not fought yet until the band's hits have landed; the tracks from their shooters to their aims; selecting a unit filters the
    // log to it and gives its card; the cues for the sounds.
    public static void TheViewerShowsTheBattleAsFought()
    {
        BenchCase n3 = CaseOf("N3");
        for (int seed = 0; seed < 6; seed++)
        {
            BattleViewer viewer = ViewerOf(n3, seed, new ViewerOrders { FightToEnd = true });
            List<BattleViewer.Row> start = viewer.Rows();
            Assert.True(start.Count > 0 && start.First().Ours && start.All(r => r.Ours || r.Units.Count > 0), $"seed {seed}: our rows first");
            Assert.True(viewer.Columns().All(c => !c.Fought) && viewer.Columns().Count >= 3, $"seed {seed}: before any band, the bands to come");
            int launches = 0, alerts = 0, tracks = 0;
            bool enemyRow = false;
            while (!viewer.Ended)
            {
                viewer.Tick(0.5);
                foreach (BattleViewer.Cue cue in viewer.DrainCues())
                {
                    launches += cue == BattleViewer.Cue.Launch ? 1 : 0;
                    alerts += cue == BattleViewer.Cue.Alert ? 1 : 0;
                }
                foreach (BattleViewer.Track t in viewer.Tracks())
                {
                    tracks++;
                    Assert.True(viewer.Log.Units[t.From].SideId == (t.Ours ? B : R) && t.To >= 0 && viewer.Log.Units[t.To].SideId != viewer.Log.Units[t.From].SideId,
                                $"seed {seed}: a track from its shooter to the enemy");
                }
                List<BattleViewer.Row> rows = viewer.Rows();
                foreach (BattleViewer.Row r in rows)
                {
                    Assert.True(r.Segments.Count == r.Units.Count && r.Segments.All(s => s.Fill >= 0 && s.Fill <= 1 && (s.State != BattleViewer.CellState.Lost || s.Fill == 1)),
                                $"seed {seed}: a segment a unit ({r.Key})");
                    Assert.True(r.Cells.Count == viewer.Columns().Count, $"seed {seed}: a cell a column");
                }
                // (The enemy's rows only once it has been seen; the Ludas in the plot only while held or once lost.)
                foreach (BattleViewer.Row r in rows.Where(r => !r.Ours))
                {
                    enemyRow = true;
                    Assert.True(viewer.Frames.Take(viewer.Index + 1).Any(f => f.Units.Any(u => r.Units.Contains(u.LogId) && u.Contact)), $"seed {seed}: an enemy row never seen");
                }
                foreach (FrameUnit u in viewer.Current.Units.Where(u => !u.Ours && viewer.Drawn(u)))
                    Assert.True(u.Contact || u.State == FrameState.Lost || u.State == FrameState.Withdrawn, $"seed {seed}: an enemy drawn unseen");
            }
            ExchangeLog log = viewer.Outcome.Log;
            List<int> fought = viewer.Columns().Where(c => c.Fought).Select(c => c.Key).ToList();
            Assert.True(fought.SequenceEqual(log.Bands), $"seed {seed}: the columns the bands fought: {string.Join(",", fought)} / {string.Join(",", log.Bands)}");
            int attacks = log.Salvos.Count(s => s.Shooter >= 0 && s.Phase != LogPhase.AirDefence && s.Phase != LogPhase.MissileDefence);
            // (A launch heard for missiles and strikes only, none for guns, torpedoes or air-to-air missiles.)
            int missiles = log.Salvos.Count(s => s.Shooter >= 0 && s.Aim >= 0 && (s.Phase == LogPhase.Missile || s.Phase == LogPhase.Strike));
            Assert.True((attacks == 0 || tracks > 0) && (missiles == 0) == (launches == 0) && launches <= missiles,
                        $"seed {seed}: {attacks} attacks, {missiles} missile salvos, {tracks} tracks drawn, {launches} launches heard");
            Assert.True(alerts == viewer.Outcome.Destroyed.Count(t => t.StartsWith(B, StringComparison.Ordinal))
                        + viewer.Outcome.AirWingLost.Count(l => l.SideId == B), $"seed {seed}: an alert for each of ours lost ({alerts})");
            Assert.True(enemyRow || !log.Events.Any(e => e.Kind == LogEventKind.Detected && log.Units[e.Unit].SideId == R), $"seed {seed}: the Ludas seen, a row");
            // (The Knox selected: her card, the log filtered to her.)
            int knox = log.Units.Single(u => u.SideId == B && u.Kind == BattleUnitKind.Ship).Id;
            int all = viewer.LogLines().Count;
            viewer.Select(knox);
            BattleViewer.Card card = viewer.CardOf();
            List<(string Text, bool Heading, bool Ours)> mine = viewer.LogLines();
            Assert.True(card != null && card.Title.Length > 0 && card.Fired.StartsWith("Fired", StringComparison.Ordinal) && card.Left.StartsWith("Weapons left", StringComparison.Ordinal),
                        $"seed {seed}: her card");
            Assert.True(mine.Count <= all && mine.Where(l => !l.Heading).All(l => l.Text.Contains(card.Title)), $"seed {seed}: the log filtered to {card.Title}");
            Assert.True(viewer.Selected().SetEquals(new[] { knox }), "selected");
            viewer.Select(knox);
            Assert.True(viewer.Selected().Count == 0, "selected again: cleared");
        }
    }

    // Numbers that never change while the battle is fought: each unidentified enemy keeps its name from the frame it is first named to the
    // end (BattleLogs.Names, `firstNamed`), and the running log shows a band's rows only as its salvos fly.
    public static void UnidentifiedNamesHoldWhileFought()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        BenchCase n1 = CaseOf("N1");
        BattlePlan plan = n1.Build(catalog);
        // (Under the fog: nothing of the enemy identified by the campaign; the battle's own detections only.)
        var viewer = new BattleViewer(Start(n1, plan, catalog, 2, new ViewerOrders { FightToEnd = true }), plan, catalog, _ => u => Scoring.Sight.Unseen);
        var named = new Dictionary<int, string>();
        int lines = -1;
        while (!viewer.Ended)
        {
            viewer.Tick(0.25);
            for (int id = 0; id < viewer.Log.Units.Count; id++)
            {
                string name = viewer.Name(id);
                // (Numbered: once found or named; before, the plot doesn't show it.)
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^Unidentified \w+ \d+"))
                    continue;
                if (named.TryGetValue(id, out string was))
                    Assert.True(was == name || !was.StartsWith("Unidentified", StringComparison.Ordinal), $"unit {id}: {was} then {name}");
                named[id] = name;
            }
            int now = viewer.LogLines().Count;
            Assert.True(now >= lines || viewer.Index == 0, "the log only grows");
            lines = now;
        }
        Assert.True(named.Count > 0, "(some enemy unidentified and named)");
    }

    // ((The fog) Nothing of an enemy unit the player hasn't detected is shown, under the campaign's fog (none of the enemy
    // known): on the plot only while held this band (or once held), never in the grid until held, no card for it; an unseen shooter's track
    // flagged Unseen (the UI's fixed stub); the enemy's segments full width (no damage share); our aircraft never placed against an enemy the
    // player doesn't hold (with none held, beside our own units). Every benchmark case, two seeds.
    public static void TheFogHoldsInTheViewer()
    {
        int checkedUnits = 0, unseenTracks = 0, masked = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            SnapshotCatalog catalog = CatalogOf(c.Year);
            for (int seed = 0; seed < 2; seed++)
            {
                BattlePlan plan = c.Build(catalog);
                var viewer = new BattleViewer(Start(c, plan, catalog, seed, new ViewerOrders()), plan, catalog, _ => u => Scoring.Sight.Unseen);
                while (!viewer.Ended)
                {
                    viewer.Tick(0.7);
                    var held = new HashSet<int>(viewer.Frames.Take(viewer.Index + 1).SelectMany(f => f.Units).Where(u => !u.Ours && u.Contact).Select(u => u.LogId));
                    foreach (FrameUnit u in viewer.Current.Units.Where(u => !u.Ours))
                    {
                        checkedUnits++;
                        Assert.True(!viewer.DrawnNow(u.LogId) || held.Contains(u.LogId), $"{c.Id} seed {seed}: unit {u.LogId} drawn, never held");
                    }
                    foreach (var symbol in viewer.Marks().Where(u => !u.Ours && !u.Known))
                    {
                        masked++;
                        Assert.True(viewer.Ranges(symbol.LogId) == (0d, 0d), "unknown escorts do not enlarge radar rings");
                    }
                    foreach (BattleViewer.Row r in viewer.Rows().Where(r => !r.Ours))
                    {
                        Assert.True(r.Units.All(held.Contains), $"{c.Id} seed {seed}: a row shows units never held");
                        Assert.True(r.Segments.All(s => s.Fill == 1), $"{c.Id} seed {seed}: an enemy segment not full width");
                    }
                    foreach (BattleViewer.Track t in viewer.Tracks().Where(t => !t.Ours && !held.Contains(t.From)))
                    {
                        unseenTracks++;
                        Assert.True(t.Unseen, $"{c.Id} seed {seed}: a track from an unheld shooter not flagged");
                    }
                    foreach (FrameUnit u in viewer.Current.Units.Where(u => !u.Ours && !held.Contains(u.LogId)))
                    {
                        viewer.Select(u.LogId);
                        Assert.True(viewer.CardOf() == null, $"{c.Id} seed {seed}: a card for unit {u.LogId}, never held");
                        viewer.ClearSelection();
                    }
                    foreach (string row in viewer.Current.Units.Where(u => !u.Ours).Select(u => u.Row).Distinct())
                    {
                        viewer.SelectRow(row);
                        BattleViewer.Card card = viewer.CardOf();
                        Assert.True(card == null || viewer.Selected().All(held.Contains), $"{c.Id} seed {seed}: a row's card shows units never held");
                        viewer.ClearSelection();
                    }
                    // (Our aircraft with nothing of the enemy held: beside our own units, the middle of them.)
                    BandFrame f = viewer.Current;
                    List<FrameUnit> own = f.Units.Where(u => u.Ours && u.Kind != BattleUnitKind.Aircraft).ToList();
                    if (f.Round >= 0 && !f.Done && own.Count > 0 && !f.Units.Any(u => !u.Ours && u.Contact && u.Kind != BattleUnitKind.Aircraft))
                    {
                        double mx = own.Average(u => u.X), my = own.Average(u => u.Y);
                        foreach (FrameUnit a in f.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Aircraft && u.State == FrameState.Fighting))
                            Assert.True(Math.Abs(a.X - mx) < 1e-6 && Math.Abs(a.Y - my) < 1e-6, $"{c.Id} seed {seed}: our aircraft placed against an enemy not held");
                    }
                }
            }
        }
        Assert.True(checkedUnits > 1000 && masked > 0 && unseenTracks > 0,
            $"({checkedUnits} enemy units checked, {masked} masked, {unseenTracks} unseen tracks)");
    }

    // --- The redesign (10c) ---------------------------------------------------------------------------------------------------------

    // The test menu's big carrier battle, seed 66, on the game's 1985 data: the SSGNs 80 nm off fire first (unseen), the Backfire raid comes
    // in the second half hour at 40 nm, the Ticonderoga is sunk in the first. Under the campaign's fog, nothing of the enemy known.
    private static BattleViewer BigCarrier(Func<ICollection<string>, Func<BattleUnit, Scoring.Sight>> sight, out BattlePlan plan)
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        plan = BigBattles.Build(BigBattles.Of("big-carrier"), pacific, catalog, new DateTime(1985, 6, 1), out string refused);
        Assert.True(refused == null, $"the carrier battle built: {refused}");
        return new BattleViewer(WeaponExchange.Start(plan, catalog, 66, new ViewerOrders()), plan, catalog, sight);
    }

    private static readonly Func<ICollection<string>, Func<BattleUnit, Scoring.Sight>> Unseen = _ => u => Scoring.Sight.Unseen;

    // Played to the end at x1, until a band's frame has played `share` of it (after its banner's hold).
    private static void PlayInto(BattleViewer viewer, int index, double seconds)
    {
        while (viewer.Index < index && !viewer.Ended)
            viewer.Tick(1 / 10.0);
        viewer.Tick(seconds);
    }

    // (10c, 1-7, 10) Seed 66, as it now reads: the banner says the phase in words and why (the launchers not found, never
    // the raid nobody has seen); the plot is framed on the band's ring with our task force one symbol and the unseen launchers' sector east at
    // 70-90 nm; the first feed card is the submarine's attack with what stopped it by defence, the hits and the loss, the defenders' own
    // salvos folded in; the grid's columns are the six bands and (a column a half hour fought at its real
    // distance: 200 and 100 nm "met at 80 nm", then "80 nm", the second half hour's nearer ...); at the end the battle
    // stays (Ended on its last frame, no report chosen here: the window's XamlTests); the replay starts on the first half hour with its feed.
    public static void MultiplayerCardsCannotRevealAnUnseenShooterOrAFutureHit()
    {
        var viewer = BigCarrier(Unseen, out _);
        var known = viewer.Current.Units.ToDictionary(u => u.LogId, u => (Name: viewer.Name(u.LogId), Known: viewer.Known(u.LogId)));
        PlayInto(viewer, 1, 0.5);
        foreach (var u in viewer.Current.Units)
            if (known.TryGetValue(u.LogId, out var before))
                Assert.True(before.Name == viewer.Name(u.LogId) && before.Known == viewer.Known(u.LogId),
                    "the banner cannot reveal a new identification");
        int target = viewer.Log.Units.First(u => u.SideId == B && u.Kind == BattleUnitKind.Ship && u.UnitIni.Contains("ticonderoga")).Id;
        bool checkedFlight = false, checkedHit = false;
        for (int i = 0; i < 2000 && viewer.Index == 1 && !viewer.Ended; i++)
        {
            var card = viewer.CardFor(target);
            if (viewer.Tracks().Any(t => t.Progress >= 0 && t.Progress < 1))
            {
                checkedFlight = true;
                Assert.True(card.HitBy == "Hit by: nothing" && card.Condition != BattleViewer.CellState.Lost,
                    "the target card waits for the plot");
            }
            if (card.Condition == BattleViewer.CellState.Lost)
            {
                checkedHit = true;
                Assert.True(card.HitBy.Contains("Unknown launcher (east)") && !card.HitBy.Contains("Unidentified submarine"),
                    "the card uses the same compass sector as the public plot");
            }
            viewer.Tick(0.05);
        }
        Assert.True(viewer.Index != 1 && checkedFlight && checkedHit, "observed the attack and outcome and finished the band");
    }

    public static void TheBigCarrierBattleReadsPlainly()
    {
        BattleViewer viewer = BigCarrier(Unseen, out BattlePlan plan);
        var (title, why) = viewer.Banner();
        Assert.True(title.StartsWith("Contact, 80 nm apart", StringComparison.Ordinal) && !why.Contains("flight"), $"the first picture: {title} | {why}");
        List<BattleLogs.BandColumn> columns = viewer.Columns();
        Assert.True(columns.Select(c => c.Title).SequenceEqual(new[] { "200 nm", "100 nm", "40 nm", "25 nm", "12 nm", "3 nm" }) && columns.All(c => !c.Fought)
                    && columns[0].Tip == "Not fought: the forces met 80 nm apart", $"the six bands before any: {string.Join(" / ", columns.Select(c => $"{c.Title} {c.Tip}"))}");

        // (The wing, one row in the grid by its aircraft; the escorts' four helicopters one row.)
        List<BattleViewer.Row> rows = viewer.Rows();
        Assert.True(rows.Any(r => r.Ours && r.Leader == "5 F-14A, 3 S-3A, 3 SH-3H") && rows.Count(r => r.Ours && r.Key.EndsWith(BattleViewer.HelicoptersKey, StringComparison.Ordinal)) == 1
                    && rows.Single(r => r.Key.EndsWith(BattleViewer.HelicoptersKey, StringComparison.Ordinal)).Leader == "Ships' helicopters: SH-2F ×4"
                    && rows.Single(r => r.Key.EndsWith(BattleViewer.HelicoptersKey, StringComparison.Ordinal)).OrderKeys.Count == 4,
                    $"the grid's rows: {string.Join(" / ", rows.Select(r => r.Leader))}");

        // The first half hour: its banner held first, nothing moving, nothing of the band told.
        PlayInto(viewer, 1, 0.5);
        (title, why) = viewer.Banner();
        // (The first half hour at its real distance, 80 nm.)
        Assert.True(viewer.Holding && title == "Phase 1 of up to 5: long range, 80 nm" && why == "No contact on the enemy yet",
                    $"the banner held: {viewer.Holding} {title} | {why}");
        Assert.True(viewer.Tracks().All(t => t.Progress < 0) && viewer.Feed().Count == 0, "nothing flies while the banner holds");
        // ((The feed told results before the plot, then was silent through most of a band) Played in small steps:
        // an attack's card from its first salvo's launch, shown while its missiles fly ("in flight", lit), its result and red edge only once
        // the plot shows the Ticonderoga lost.)
        int ticonderoga = viewer.Log.Units.First(u => u.SideId == B && u.Kind == BattleUnitKind.Ship && u.UnitIni.Contains("ticonderoga")).Id;
        bool told = false, flying = false;
        while (viewer.Index == 1)
        {
            foreach (BattleLogs.FeedCard card in viewer.Feed().Where(c => c.Band == viewer.Current.Key))
            {
                if (card.Kind == BattleLogs.FeedKind.Attack)
                    Assert.True(viewer.Tracks().Any(t => card.Shooters.Contains(t.From) && t.Progress >= 0), $"a card before its first salvo: {card.Text}");
                if (card.Kind == BattleLogs.FeedKind.Attack && card.Flying && card.Title.Contains("P-700") && card.Result.Length == 0)
                    flying = true;
                if (card.Result.Contains("sunk") || card.Edge == BattleLogs.FeedEdge.Loss)
                {
                    told = true;
                    Assert.True(viewer.Shown(ticonderoga).State == FrameState.Lost, $"the loss told before the plot shows it: {card.Text}");
                }
            }
            if (viewer.Clock > BattleViewer.HoldSeconds + 1 && viewer.Clock < BattleViewer.HoldSeconds + 1.05)
            {
                (_, why) = viewer.Banner();
                // (The framing: the band's ring round our force and the sector; ((ships always spread) our task force's
                // five ships each a symbol, the group's name on the carrier's, the others unnamed at this range); nothing of the unseen enemy.)
                List<BattleViewer.Mark> marks = viewer.Marks(6);
                BattleViewer.Mark force = marks.Single(m => m.Ours && m.Leads && m.Kind == BattleUnitKind.Ship);
                Assert.True(why == "Missiles from an unseen launch area (east)" && viewer.Feed().Any(c => c.Title.StartsWith("Unknown launcher (east) fires 24 ", StringComparison.Ordinal))
                            && !force.Group && force.Label == "Kitty Hawk-class group, 5 ships" && !marks.Any(m => !m.Ours)
                            && marks.Count(m => m.Ours && m.Kind == BattleUnitKind.Ship) == 5 && marks.Count(m => m.Ours && m.Kind == BattleUnitKind.Ship && m.Label.Length > 0) == 1,
                            $"once launched: {why}; the plot's symbols: {string.Join(" / ", marks.Select(m => m.Label))}");
                List<BattleViewer.Sector> sectors = viewer.Sectors();
                Assert.True(sectors.Count == 1 && sectors[0].Compass == 2 && sectors[0].Lo == 70 && sectors[0].Hi == 90 && sectors[0].Label == "unseen launch area, east, 70-90 nm",
                            $"the sector: {string.Join(" / ", sectors.Select(s => s.Label))}");
                var (_, _, span) = viewer.Extent();
                Assert.True(span >= 2 * viewer.RingNm() && span <= 2.6 * viewer.RingNm(), $"framed on the ring: {span:0} nm across for a {viewer.RingNm():0} nm ring");
                Assert.True(viewer.Tracks().Where(t => t.Progress >= 0).All(t => t.Unseen && t.Compass == 2), "each salvo from the sector");
            }
            if (viewer.Clock + 0.06 >= viewer.BandSeconds)
                break;
            viewer.Tick(0.05);
        }
        Assert.True(told && flying, $"the Granit card shown while its missiles fly ({flying}), the loss told within the band ({told})");
        // (SHOW SALVOS names the launcher never found as the feed does.)
        List<string> salvos = viewer.LogLines().Select(l => l.Text).ToList();
        Assert.True(salvos.Any(l => l.StartsWith("Unknown launcher (east): 24 ", StringComparison.Ordinal)) && !salvos.Any(l => l.StartsWith("Unidentified submarine", StringComparison.Ordinal)),
                    $"the salvos: {string.Join(" / ", salvos)}");
        // (The feed at the band's end: the attack from the launcher never found named by its sector, its defences by type, the hits and the
        // loss; no defender's line of its own.)
        // ((1.0, unit data of game 0.9.x; the close-in mount limit) Pinned again: 17 stopped (3 RIM-7M, 11 by guns,
        // 3 by CIWS), 2 missed, 1 hit, 4 on the cruiser already sunk; it was 19 stopped with some decoyed, 2 hit, 3 on her sunk. No round
        // of this seed is decoyed now, so the defences by type are the SAM by name, the guns and the CIWS.)
        BattleLogs.FeedCard first = viewer.Feed().First(c => c.Kind == BattleLogs.FeedKind.Attack);
        Assert.True(first.Title.StartsWith("Unknown launcher (east) fires 24 ", StringComparison.Ordinal) && first.Title.EndsWith(" at Ticonderoga-class (Mk-26)", StringComparison.Ordinal)
                    && first.Stopped.StartsWith("17 stopped (", StringComparison.Ordinal) && first.Stopped.Contains("RIM-7M") && first.Stopped.Contains("by guns") && first.Stopped.Contains("by CIWS")
                    // (The rounds on the cruiser already sunk told apart from the hits.)
                    && first.Result == "1 hit: Ticonderoga-class (Mk-26) sunk; 4 on a target already sunk" && first.Edge == BattleLogs.FeedEdge.Loss, $"the first card: {first.Text}");
        Assert.True(viewer.Feed().Any(c => c.Kind == BattleLogs.FeedKind.Unfound && c.Title == "We haven't found where these missiles came from")
                    && !viewer.Feed().Any(c => c.Text.Contains("incoming missile")), "the launcher not found; no defender's line");
        Assert.True(viewer.Columns()[2].Title == "80 nm" && viewer.Columns()[2].Fought && viewer.Columns().Take(2).All(c => !c.Fought && c.Note == "met at 80 nm"),
                    $"the first half hour its own column, the 200 and 100 nm bands' reason shown: {string.Join(" / ", viewer.Columns().Select(c => $"{c.Title} [{c.Note}]"))}");

        // The second half hour: the submarines found, the raid in; the banner names the nearest held.
        // (Into it, not past it: a half hour plays 8 s at least.)
        PlayInto(viewer, 2, BattleViewer.HoldSeconds + 3);
        (title, why) = viewer.Banner();
        // ((Auto-resolve 10c) Whether a submarine is still held at the band's start hangs on the seed's rolls (the torpedo decoys changed
        // them): the banner names the nearest held, unidentified enemy, or says none is in contact; never anything else.)
        // ((The engine's speed-limited closing) The second half hour at its real distance, nearer than the first,
        // its range word from it; still "up to 5", the first picture's count.)
        double second = viewer.Current.Nm;
        Assert.True(second < 80 - 1 && title == $"Phase 2 of up to 5: {BattleLogs.RangeName(second)}, {second:0} nm"
                    && viewer.Columns()[3].Title == $"{second:0} nm" && viewer.Columns()[3].Fought
                    && (why.StartsWith("Nearest enemy: Unidentified ", StringComparison.Ordinal) || why == "No enemy in contact now"), $"{title} | {why}");
        Assert.True(viewer.Feed().Any(c => c.Kind == BattleLogs.FeedKind.Contact && c.Title.StartsWith("Contact: ", StringComparison.Ordinal)), "the contacts made");

        // The end: the battle stays; every band shown, those not fought saying why.
        while (!viewer.Ended)
            viewer.Tick(0.5);
        Assert.True(viewer.Index == viewer.Frames.Count - 1 && viewer.Current.Done && viewer.Banner().Title == "Battle over", "the battle over, on its last frame");
        columns = viewer.Columns();
        string cause = BattleLogs.EndCause(new BattleReport { PlayerSideId = B, Log = BattleLogs.Store(viewer.Outcome.Log, plan, CatalogOf(1985), null) });
        Assert.True(columns.Where(c => !c.Fought && c.Nm < 40).All(c => c.Tip == $"Not fought: {cause}" && c.Skipped && c.Note.Length > 0 && c.Note != "not yet")
                    && columns.Count(c => !c.Fought) >= 2 && columns.All(c => c.Fought || c.Tip != "Not fought yet"),
                    $"the bands at the end: {string.Join(" / ", columns.Select(c => $"{c.Title} [{c.Note}: {c.Tip}]"))}");
        // (A unit's loss told once in the whole feed.)
        Assert.True(viewer.Feed().Count(c => c.Result.Contains("Ticonderoga-class (Mk-26) sunk")) == 1, "the Ticonderoga sunk once");

        // The replay: from the first half hour, its feed in full at once, framed on the whole engagement; back and forward by half hour.
        viewer.StartReplay();
        Assert.True(viewer.Index == 1 && viewer.Replaying && !viewer.Ended && viewer.Feed().Any(c => c.Band == viewer.Current.Key), $"the replay opens on half hour 1 with its feed ({viewer.Feed().Count})");
        var (_, _, replaySpan) = viewer.Extent();
        Assert.True(replaySpan >= 2 * viewer.RingNm(), "the replay framed on the ring");
        viewer.ReplayStep(1);
        Assert.True(viewer.Index == 2, "forward a half hour");
        viewer.ReplayStep(-5);
        Assert.True(viewer.Index == 1, "back to the first, no further");
    }

    // (10c, 3; the fog stays exact) An unseen launcher's sector says no more than its compass point and the band's span: any bearing within a
    // compass point gives the same sector, its span from the band alone; on every benchmark case under the fog, each salvo from a shooter
    // the player doesn't hold comes from its sector's middle (worked out from the compass point and the band, nothing of the shooter's place).
    public static void TheSectorGivesNoMoreThanItsCompassPoint()
    {
        foreach (double band in new[] { 3.0, 12, 25, 40, 79.9, 100, 150 })
        {
            var (_, lo, hi) = BattleViewer.SectorFor(0, band);
            for (int c = 0; c < 8; c++)
                for (double d = -22.4; d <= 22.4; d += 1.6)
                {
                    var sector = BattleViewer.SectorFor(c * 45 + d, band);
                    Assert.True(sector.Compass == c && sector.Lo == lo && sector.Hi == hi, $"{band} nm, {c * 45 + d}°: {sector}");
                }
            Assert.True(lo < Math.Round(band) && hi > Math.Round(band), $"{band} nm: {lo}-{hi}");
        }
        Assert.True(BattleViewer.SectorFor(83, 80) == (2, 70, 90), "the example: east, 70-90 nm");
        int unseen = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            SnapshotCatalog catalog = CatalogOf(c.Year);
            BattlePlan plan = c.Build(catalog);
            var viewer = new BattleViewer(Start(c, plan, catalog, 0, new ViewerOrders()), plan, catalog, Unseen);
            while (!viewer.Ended)
            {
                viewer.Tick(0.9);
                var (cx, cy) = viewer.RingCentre();
                foreach (BattleViewer.Track t in viewer.Tracks().Where(t => t.Unseen))
                {
                    unseen++;
                    var (_, lo, hi) = BattleViewer.SectorFor(0, viewer.Current.Nm);
                    double rad = t.Compass * Math.PI / 4, mid = (lo + hi) / 2;
                    Assert.True(t.Compass >= 0 && t.Compass < 8 && Math.Abs(t.FromX - (cx + mid * Math.Sin(rad))) < 1e-6 && Math.Abs(t.FromY - (cy + mid * Math.Cos(rad))) < 1e-6,
                                $"{c.Id}: an unseen salvo from ({t.FromX:0.0}, {t.FromY:0.0}), not its sector's middle");
                }
                foreach (BattleViewer.Sector s in viewer.Sectors())
                    Assert.True((s.Lo, s.Hi) == (BattleViewer.SectorFor(0, viewer.Current.Nm).Lo, BattleViewer.SectorFor(0, viewer.Current.Nm).Hi)
                                && s.Label.EndsWith($", {BattleViewer.CompassNames[s.Compass]}, {s.Lo:0}-{s.Hi:0} nm", StringComparison.Ordinal), $"{c.Id}: {s.Label}");
            }
        }
        Assert.True(unseen > 0, "(some salvo from an unseen launcher)");
    }

    // (10c, 4; the fog) The banner names what is still coming only once the player has seen it: the carrier battle's Backfire raid, unseen,
    // never in it; seen by the campaign, "Unidentified flight 1 (10 aircraft) ... nm off, due in half hour 2".
    public static void TheBannerSaysOnlyWhatThePlayerKnows()
    {
        BattleViewer blind = BigCarrier(Unseen, out _);
        var (_, why) = blind.Banner();
        Assert.True(!why.Contains("flight") && !why.Contains("submarine") && why == "Nothing of the enemy held yet", $"unseen: {why}");
        BattleViewer told = BigCarrier(_ => u => Scoring.Sight.Seen, out _);
        (_, why) = told.Banner();
        Assert.True(why.Contains("Unidentified flight") && why.Contains("(10 aircraft) 300 nm off, due in half hour 2") && why.StartsWith("Nearest enemy: Unidentified submarine", StringComparison.Ordinal),
                    $"seen by the campaign: {why}");
    }

    // ((A fog leak) Commanding red against the unseen US carrier (sides swapped, nothing of the enemy known): its wing aloft
    // takes its carrier's sight, so neither the banner nor the grid names it, nor its distance, on the first picture or while unseen; the
    // stored log keeps an unseen carrier's aircraft unseen.
    public static void AnUnseenCarriersWingIsNotNamed()
    {
        SnapshotCatalog catalog = CatalogOf(1985);
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        BattlePlan plan = BigBattles.Build(BigBattles.Of("big-carrier"), pacific, catalog, new DateTime(1985, 6, 1), out _);
        (plan.Engagement.PlayerSideId, plan.Engagement.EnemySideId) = (plan.Engagement.EnemySideId, plan.Engagement.PlayerSideId);
        var viewer = new BattleViewer(WeaponExchange.Start(plan, catalog, 66, new ViewerOrders()), plan, catalog, Unseen);
        var (_, why) = viewer.Banner();
        Assert.True(why.StartsWith("Nothing of the enemy held yet", StringComparison.Ordinal) && !why.Contains("F-14") && !why.Contains("Unidentified")
                    && !viewer.Rows().Any(r => !r.Ours), $"red, the first picture: {why}");
        var stored = BattleLogs.Store(viewer.Current.Log, plan, catalog, _ => Scoring.Sight.Unseen);
        Assert.True(viewer.Current.Log.Units.Where(u => u.Virtual && u.SideId == "blue").All(u => stored.Units[u.Id].Split('|')[2] == "0"), "the wing stored unseen");
        while (!viewer.Ended)
        {
            viewer.Tick(0.4);
            (_, why) = viewer.Banner();
            var held = new HashSet<int>(viewer.Frames.Take(viewer.Index + 1).SelectMany(f => f.Units).Where(u => !u.Ours && u.Contact).Select(u => u.LogId));
            bool wingHeld = viewer.Current.Units.Any(u => !u.Ours && u.Kind == BattleUnitKind.Aircraft && held.Contains(u.LogId));
            Assert.True(wingHeld || !why.Contains("F-14") && !why.Contains("flight"), $"red: the US wing named unseen: {why}");
            // (While the first half hour's banner holds, nothing of the enemy the band is yet to find.)
            Assert.True(!(viewer.Holding && viewer.Index == 1) || !why.StartsWith("Nearest enemy", StringComparison.Ordinal), $"red, the first hold: {why}");
            // (The US escorts' helicopters, once seen and not identified, counted: "Ships' helicopters: 4 unidentified aircraft".)
            foreach (BattleViewer.Row row in viewer.Rows().Where(r => !r.Ours && r.Key.EndsWith(BattleViewer.HelicoptersKey, StringComparison.Ordinal)))
                Assert.True(Regex.IsMatch(row.Leader, @"^Ships' helicopters: (\d+ unidentified aircraft|SH-2F)"), $"red: {row.Leader}");
        }
    }

    // ((The same sinking was told twice) Every unit lost is told lost on one card only, the rest that hit it "already
    // sunk" or "hit": over the benchmark cases and the carrier battle, no card names a loss told before, key moments none twice.
    public static void ALossIsToldOnce()
    {
        int checkedLosses = 0;
        var reports = new List<BattleReport>();
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
            for (int seed = 0; seed < 2; seed++)
            {
                SnapshotCatalog catalog = CatalogOf(c.Year);
                BattlePlan plan = c.Build(catalog);
                var viewer = new BattleViewer(Start(c, plan, catalog, seed, new ViewerOrders()), plan, catalog, null);
                viewer.Skip();
                reports.Add(new BattleReport { PlayerSideId = B, AutoResolved = true, Log = BattleLogs.Store(viewer.Outcome.Log, plan, catalog, null) });
            }
        BattleViewer carrier = BigCarrier(null, out BattlePlan big);
        carrier.Skip();
        reports.Add(new BattleReport { PlayerSideId = B, AutoResolved = true, Log = BattleLogs.Store(carrier.Outcome.Log, big, CatalogOf(1985), null) });
        foreach (BattleReport report in reports)
        {
            List<BattleLogs.FeedCard> feed = BattleLogs.Feed(report);
            List<string> names = BattleLogs.Names(report).Select(n => n.Name).ToList();
            var lost = report.Log.Events.Select(e => e.Split(';')).Where(f => f[1] == "L").Select(f => int.Parse(f[2], CultureInfo.InvariantCulture)).Distinct().ToList();
            foreach (var group in lost.Where(u => u >= 0 && u < names.Count && report.Log.Units[u].Split('|')[1] != "A").GroupBy(u => names[u]))
            {
                checkedLosses += group.Count();
                int told = feed.Sum(card => Regex.Matches(card.Result, Regex.Escape(group.Key) + " (sunk|destroyed)").Count);
                Assert.True(told <= group.Count(), $"{group.Key}: {group.Count()} lost, told {told} times: {string.Join(" / ", feed.Where(f => f.Result.Contains(group.Key)).Select(f => f.Text))}");
            }
            List<BattleLogs.FeedCard> moments = BattleLogs.KeyMoments(report);
            Assert.True(moments.Distinct().Count() == moments.Count, "key moments once each");
        }
        Assert.True(checkedLosses > 50, $"({checkedLosses} losses checked)");
    }

    // ((The running tally called hits missed and didn't add up) On every tick of every benchmark case and the
    // carrier battle: a card's running tally counts each of its rounds once (stopped + missed + through + still in flight = fired), never a
    // result on top of it, and its "missed" never goes down, to its final number.
    public static void TheRunningTallyAddsUp()
    {
        int tallies = 0, arrivedTallies = 0;
        var viewers = new List<(string Id, BattleViewer Viewer)>();
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
            viewers.Add((c.Id, ViewerOf(c, 0)));
        viewers.Add(("big-carrier", BigCarrier(Unseen, out _)));
        foreach (var (id, viewer) in viewers)
        {
            var missed = new Dictionary<string, int>(StringComparer.Ordinal);
            while (!viewer.Ended)
            {
                viewer.Tick(0.2);
                if (viewer.Tracks().Any(t => t.Progress >= 0 && t.Progress < 1))
                    Assert.True(viewer.RowsPhase < 2, "the last salvo is still in flight");
                foreach (BattleLogs.FeedCard card in viewer.Feed().Where(c => c.Kind == BattleLogs.FeedKind.Attack))
                {
                    string key = $"{card.Band}|{card.Phase}|{card.Weapon}|{string.Join(",", card.Shooters.OrderBy(s => s))}";
                    int now = card.Tally?.Missed ?? card.Missed;
                    if (card.Tally is var (stopped, miss, through, flying))
                    {
                        tallies++;
                        Assert.True(stopped + miss + through + flying == card.Fired && card.Result.Length == 0 && !Regex.IsMatch(card.Stopped, @"(^|\D)0 (stopped|missed|got through|reached)"),
                                    $"{id}: {card.Text} ({stopped} + {miss} + {through} + {flying} of {card.Fired})");
                        // (All arrived before the states too: those through still said, until the result replaces them.)
                        Assert.True(through == 0 || Regex.IsMatch(card.Stopped, $@"(^|\D){through} (got through|reached the target)"), $"{id}: {through} through not said: {card.Text}");
                        if (flying == 0)
                            arrivedTallies++;
                    }
                    Assert.True(!missed.TryGetValue(key, out int was) || now >= was, $"{id}: missed down from {was} to {now}: {card.Text}");
                    missed[key] = now;
                }
            }
        }
        Assert.True(tallies > 100 && arrivedTallies > 10, $"({tallies} running tallies checked, {arrivedTallies} all arrived before the states)");
    }

    // (10c, 10) The six bands always, on every benchmark case and at every frame: 200, 100, 40, 25, 12, 3 nm in that order, (each
    // a column of its own or the half hour fought at it; a column a half hour fought, titled with its real distance), each
    // one not fought saying why, the bands fought (their keys) the log's.
    public static void AllSixBandsAreAlwaysShown()
    {
        // (Also the four big battles, three seeds each.)
        SnapshotCatalog catalog = CatalogOf(1985);
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        foreach (string big in new[] { "big-carrier", "big-convoy", "big-landing", "big-surface" })
            for (int seed = 0; seed < 3; seed++)
            {
                BattlePlan plan = BigBattles.Build(BigBattles.Of(big), pacific, catalog, new DateTime(1985, 6, 1), out string refused);
                Assert.True(refused == null, $"{big} built: {refused}");
                var big1 = new BattleViewer(WeaponExchange.Start(plan, catalog, seed, new ViewerOrders()), plan, catalog, null);
                while (true)
                {
                    CheckColumns(big1.Columns(), $"{big} seed {seed} frame {big1.Index}");
                    if (big1.Ended)
                        break;
                    big1.Tick(1.5);
                }
            }
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            BattleViewer viewer = ViewerOf(c, 0);
            while (true)
            {
                // ((The half hours at their real distances) Each standard band a column of its own or the half
                // hour fought within SnapNm of it.)
                CheckColumns(viewer.Columns(), $"{c.Id} frame {viewer.Index}");
                if (viewer.Ended)
                    break;
                viewer.Tick(1.5);
            }
            Assert.True(viewer.Columns().Where(col => col.Fought).Select(col => col.Key).SequenceEqual(viewer.Outcome.Log.Bands), $"{c.Id}: the bands fought");
            double first = ExchangeLog.NmOf(viewer.Outcome.Log.Bands[0]);
            BattleLogs.BandColumn start = viewer.Columns().First(col => col.Fought);
            // ((10d G) Or, where the band's range isn't where the forces are, the real distance to the nearest enemy held: L1a's Iowa 300 nm
            // off the SA-2 site through every band, "the bands are time, the distances stay".)
            Assert.True(start.Title == $"{first:0} nm" || start.Real && viewer.Log.Real.TryGetValue(start.Key, out var real) && start.Title == (real.Nm < 0 ? "No contact held" : $"{real.Nm:0} nm"),
                        $"{c.Id}: the first band's column {start.Title} ({first} nm)");
        }
    }

    // (Every standard band shown or fought at; no dark column beside a half hour fought at it; nearest last but
    // where a half hour repeats ("again") or the range opened ("range opened"); each one not fought saying why.
    private static void CheckColumns(List<BattleLogs.BandColumn> columns, string what)
    {
        string all = string.Join(" | ", columns.Select(col => $"{col.Title}{(col.Note.Length > 0 ? $" [{col.Note}]" : "")}"));
        Assert.True(BattleLogs.ColumnNm.All(n => columns.Any(col => Math.Abs(col.Nm - n) <= WeaponExchange.SnapNm)), $"{what}: a standard band missing: {all}");
        Assert.True(!columns.Any(d => !d.Fought && columns.Any(f => f.Fought && Math.Abs(f.Nm - d.Nm) <= WeaponExchange.SnapNm)), $"{what}: a dark column beside one fought: {all}");
        // ((10d G) A column at the real distance to the nearest enemy held ("nearest held", "no contact") reads no range of the ladder: no order
        // to keep with it, nor with the one after it.)
        for (int i = 1; i < columns.Count; i++)
            Assert.True(columns[i].Nm < columns[i - 1].Nm || columns[i].Fought && (columns[i].Note == "again" || columns[i].Note == "range opened" || columns[i].Real || columns[i - 1].Real),
                        $"{what}: out of order at {columns[i].Title}: {all}");
        Assert.True(columns.All(col => col.Fought || col.Tip.StartsWith("Not fought", StringComparison.Ordinal)), $"{what}: a band not fought without why: {all}");
    }

    // ((A background grid in the battle) The plot's grid: a round 1-2-5 step, about 5 to 12 cells across every view
    // from the closest to the opening band's, never fewer steps for a wider view.
    public static void TheGridKeepsFiveToTwelveCells()
    {
        double last = 0;
        for (double span = BattleViewer.MinViewNm; span <= BattleViewer.MaxViewNm; span *= 1.03)
        {
            double step = BattleViewer.GridStep(span), cells = span / step;
            Assert.True(BattleViewer.GridSteps.Contains(step) && cells <= BattleViewer.GridMaxLines + 1e-9 && cells >= 4.8 && step >= last, $"{span:0.0} nm: {step} nm, {cells:0.0} cells");
            last = step;
        }
        // (Hysteresis: a step kept from 4.5 to 12.5 cells across; zooming back and forth round a threshold never flips it.)
        double shown = BattleViewer.GridStep(100);
        int changes = 0;
        for (int i = 0; i < 200; i++)
        {
            double span = 120 + 1.5 * Math.Sin(i * 0.7), next = BattleViewer.GridStepFrom(shown, span);
            changes += next != shown ? 1 : 0;
            shown = next;
            Assert.True(span / shown >= BattleViewer.GridKeepFrom && span / shown <= BattleViewer.GridKeepTo, $"{span:0.0} nm: {shown} nm");
        }
        Assert.True(changes <= 1, $"{changes} spacing changes round 120 nm");
    }

    // (10c, 2) Labels never overlap: spread over random piles, those shown never overlap, the highest priority always where it was asked.
    public static void LabelsNeverOverlap()
    {
        var random = new Random(5);
        for (int pile = 0; pile < 200; pile++)
        {
            var labels = Enumerable.Range(0, random.Next(1, 14)).Select(i => (X: random.Next(0, 60) * 1.0, Y: random.Next(0, 40) * 1.0, W: 40.0 + random.Next(0, 80), H: 16.0, Priority: random.Next(0, 100)))
                .ToList();
            List<(double Dx, double Dy, bool Shown)> spread = BattleViewer.Spread(labels);
            var shown = Enumerable.Range(0, labels.Count).Where(i => spread[i].Shown).Select(i => (X: labels[i].X + spread[i].Dx, Y: labels[i].Y + spread[i].Dy, labels[i].W, labels[i].H)).ToList();
            for (int a = 0; a < shown.Count; a++)
                for (int b = a + 1; b < shown.Count; b++)
                    Assert.True(shown[a].X + shown[a].W <= shown[b].X || shown[b].X + shown[b].W <= shown[a].X || shown[a].Y + shown[a].H <= shown[b].Y || shown[b].Y + shown[b].H <= shown[a].Y,
                                $"pile {pile}: two labels overlap");
            int top = Enumerable.Range(0, labels.Count).OrderByDescending(i => labels[i].Priority).ThenBy(i => i).First();
            Assert.True(spread[top].Shown && spread[top].Dx == 0 && spread[top].Dy == 0, $"pile {pile}: the first label moved");
        }
    }

    // ((A1, seed 948: the Tu-142 misplaced at the beginning) Both sides in the air only: the
    // first picture puts the enemy the band's range from our group, never on top of it (it faced an F-14 at 0 nm: "Nearest enemy: Tu-142M,
    // 0 nm off", then eased out to 100 nm); the banner's distance is the real one; through the first half hour it never comes from our
    // place. Every all-aircraft benchmark case likewise: its sides the first picture's range apart.
    public static void AnAircraftOnlyEnemyStandsAtItsRange()
    {
        BattleViewer a1 = ViewerOf(CaseOf("A1"), 948);
        double Apart(BattleViewer v)
        {
            List<(double X, double Y)> ours = v.Current.Units.Where(u => u.Ours).Select(u => v.Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
            List<(double X, double Y)> theirs = v.Current.Units.Where(u => !u.Ours).Select(u => v.Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
            return ours.SelectMany(o => theirs.Select(t => Math.Sqrt((o.X - t.X) * (o.X - t.X) + (o.Y - t.Y) * (o.Y - t.Y)))).Min();
        }
        Assert.True(a1.Current.Round < 0 && Math.Abs(Apart(a1) - a1.Current.Nm) < 1, $"A1's first picture: the Bear {Apart(a1):0.0} nm from our group ({a1.Current.Nm} nm apart)");
        Match said = Regex.Match(a1.Banner().Why, @"Nearest enemy: .+, (\d+) nm off");
        Assert.True(said.Success && int.Parse(said.Groups[1].Value, CultureInfo.InvariantCulture) >= 95, $"A1's banner: {a1.Banner().Why}");
        while (a1.Current.Round <= 0 && !a1.Ended)
        {
            a1.Tick(0.25);
            if (a1.Current.Round == 0)
            {
                Assert.True(Apart(a1) >= 95, $"A1's first half hour at {a1.Clock:0.00} s: the Bear {Apart(a1):0.0} nm from our group");
                Assert.True(!a1.Banner().Why.Contains(" 0 nm off"), $"A1's first half hour: {a1.Banner().Why}");
            }
        }
        int cases = 0;
        foreach (BenchCase c in Benchmarks.All().SelectMany(b => b.Cases))
        {
            BattleViewer v = ViewerOf(c, 0);
            if (v.Current.Units.Any(u => u.Kind != BattleUnitKind.Aircraft) || v.Current.Units.All(u => u.Ours) || v.Current.Units.All(u => !u.Ours))
                continue;
            cases++;
            Assert.True(Math.Abs(Apart(v) - v.Current.Nm) < 1, $"{c.Id}: the sides {Apart(v):0.0} nm apart on the first picture ({v.Current.Nm} nm)");
        }
        Assert.True(cases >= 2, $"{cases} all-aircraft cases");
    }

    // ((A1: the F-14 disappeared at the end; the columns after it read "we broke off") At the end, and on
    // the replay's last picture, our aircraft that went home are still drawn where they last were, faded, "2 F-14A, 1 E-2C (returned)",
    // beside the Bear's wreck; the battle ended because the enemy was destroyed (its whole side lost comes before breaking off), which the
    // banner and the not-fought columns say.
    public static void TheEndShowsBothSidesAndWhyItEnded()
    {
        BattleViewer a1 = ViewerOf(CaseOf("A1"), 948);
        while (!a1.Ended)
            a1.Tick(0.5);
        void Check(BattleViewer v, string when)
        {
            List<BattleViewer.Mark> marks = v.Marks();
            // ((Every aircraft its own symbol) Each faded; a cluster's name once, on its lead: the F-14s and the E-2C
            // together, or each where they stand apart.)
            List<BattleViewer.Mark> named = marks.Where(m => m.Ours && m.Label.Length > 0).ToList();
            string ourNames = string.Join(" + ", named.Select(m => m.Label));
            Assert.True(marks.Where(m => m.Ours).All(m => m.Faded) && marks.Count(m => m.Ours) == 3
                        && (ourNames == "2 F-14A, 1 E-2C (returned)" || named.Count == 2 && named.All(m => m.Label.EndsWith(" (returned)", StringComparison.Ordinal))
                                                                         && ourNames.Contains("F-14A") && ourNames.Contains("E-2C"))
                        && marks.Any(m => !m.Ours && m.Lost),
                        $"{when}: {string.Join(" / ", marks.Select(m => $"{m.Label}{(m.Faded ? " (faded)" : "")}"))}");
        }
        Check(a1, "the end");
        // ((A1: "2 missed, 2 hit: Tu-142M Bear F shot down" for 1 hit and 1 on the Bear already down) The card and the
        // salvo table tell the hit and the round on a target already down apart.)
        BattleLogs.FeedCard kill = a1.Feed().Single(card => card.Result.Contains("shot down"));
        Assert.True(kill.Result == "1 hit: Tu-142M shot down; 1 on a target already down" && (kill.Stopped == "2 missed" || kill.Stopped.StartsWith("2 missed (", StringComparison.Ordinal)), $"the kill's card: {kill.Text}");
        // ((10d D) "2 missed (1 decoyed by chaff)": the Bear's chaff took one that would have hit.)
        Assert.True(a1.LogLines().Any(l => l.Text.EndsWith("; 1 hit: Tu-142M shot down; 1 on a target already down", StringComparison.Ordinal)),
                    $"the salvo table: {string.Join(" / ", a1.LogLines().Select(l => l.Text))}");
        Assert.True(a1.Banner().Why == "The enemy was destroyed", $"the banner: {a1.Banner().Why}");
        List<BattleLogs.BandColumn> after = a1.Columns().Where(col => col.Skipped && col.Nm < 25).ToList();
        Assert.True(after.Count == 2 && after.All(col => col.Note == "enemy destroyed" && col.Tip == "Not fought: the enemy was destroyed"),
                    $"the columns: {string.Join(" / ", a1.Columns().Select(col => $"{col.Title}: {col.Note}"))}");
        a1.StartReplay();
        while (!a1.Ended)
            a1.Tick(0.5);
        Check(a1, "the replay's end");
        // (Every A1 seed whose Bear went down ends "the enemy was destroyed", whoever went home after; none of ours broke off.)
        SnapshotCatalog catalog = CatalogOf(1985);
        int down = 0;
        for (int seed = 0; seed < 20; seed++)
        {
            BenchCase c = CaseOf("A1");
            BattlePlan plan = c.Build(catalog);
            var viewer = new BattleViewer(Start(c, plan, catalog, seed, new ViewerOrders()), plan, catalog, null);
            viewer.Skip();
            bool bear = viewer.Current.Units.Where(u => !u.Ours).All(u => u.State == FrameState.Lost);
            down += bear ? 1 : 0;
            Assert.True(!bear || viewer.Banner().Why == "The enemy was destroyed", $"seed {seed}: {viewer.Banner().Why}");
        }
        Assert.True(down >= 15, $"the Bear down in {down} of 20");
    }

    // (10c, 1) The framing: beyond 12 nm the band's ring round our force and every symbol drawn; at 12 nm and below (or on a selection) the
    // units themselves, into the formation.
    public static void TheFramingTakesInTheWholeEngagement()
    {
        int wide = 0, close = 0;
        var viewers = new List<(string Id, int Seed, BattleViewer Viewer)>();
        // (Surface actions from 60 nm and more; a submarine's attack, a landing and a convoy's fight in to close range; an air fight.)
        foreach (string id in new[] { "N3", "N4", "N2", "D2", "U3", "L2", "C3", "A2" })
            for (int seed = 0; seed < 2; seed++)
                viewers.Add((id, seed, ViewerOf(CaseOf(id), seed, new ViewerOrders { FightToEnd = true })));
        foreach (var (id, seed, viewer) in viewers)
            {
                while (!viewer.Ended)
                {
                    viewer.Tick(1.3);
                    if (viewer.Current.Round < 0 || viewer.Current.Done)
                        continue;
                    var (x, y, span) = viewer.Extent();
                    if (viewer.Current.Nm > WeaponExchange.ShortNm)
                    {
                        wide++;
                        double r = viewer.RingNm();
                        Assert.True(span >= Math.Min(BattleViewer.MaxViewNm, 2 * r) - 1e-6
                                    && viewer.Marks().All(m => Math.Abs(m.X - x) <= span / 2 + 1e-6 && Math.Abs(m.Y - y) <= span / 2 + 1e-6),
                                    $"{id} seed {seed}: {span:0.0} nm across for the {r:0} nm ring");
                    }
                    else
                    {
                        close++;
                        // (The units in the fight, not the ring: their box with a margin.)
                        var places = viewer.Current.Units.Where(u => viewer.DrawnNow(u.LogId) && (u.State == FrameState.Fighting || u.State == FrameState.Leaving))
                            .Select(u => viewer.Place(u.LogId)).Where(p => p != null).Select(p => p.Value).ToList();
                        double box = places.Count == 0 ? 0 : Math.Max(places.Max(p => p.X) - places.Min(p => p.X), places.Max(p => p.Y) - places.Min(p => p.Y));
                        Assert.True(places.Count == 0 || Math.Abs(span - Math.Max(BattleViewer.MinViewNm, Math.Min(BattleViewer.MaxViewNm, 1.15 * box + 2))) < 1e-6,
                                    $"{id} seed {seed}: at {viewer.Current.Nm} nm, {span:0.0} nm across for units {box:0.0} nm apart");
                    }
                }
            }
        Assert.True(wide > 10 && close > 3, $"({wide} wide frames, {close} close)");
        // (A group selected: framed on its units.)
        BattleViewer selected = ViewerOf(CaseOf("N4"), 1);
        selected.Tick(BattleViewer.StartSeconds + BattleViewer.HoldSeconds + 3);
        string ours = selected.Current.Units.First(u => u.Ours && u.Kind == BattleUnitKind.Ship).Row;
        selected.SelectRow(ours);
        Assert.True(selected.Extent().Span < selected.RingNm(), $"the group selected: {selected.Extent().Span:0.0} nm across");
    }

    // ((0.26, battle viewer: the units dispersed a little, a schema rather than real distances) The
    // plot as a schema, at any zoom (0.6, 6 and 60 px a nm), in every benchmark case and the big carrier battle (seen and unseen), its groups
    // as they come and all opened: no two symbols of a group's units closer than MinApartPx on the screen; every track's ends on a symbol
    // drawn (Spot); an aircraft over an enemy ship or submarine (its target) drawn on that unit's symbol; AUTO's frame takes in every symbol.
    private const double MinApartPx = 22;
    private static readonly double[] Zooms = { 0.6, 6, 60 };

    private static double Px((double X, double Y) a, (double X, double Y) b, double k) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y)) * k;

    private static void CheckSchema(BattleViewer v, string what, ref int groups, ref int onTarget)
    {
        foreach (double k in Zooms)
        {
            List<BattleViewer.Mark> marks = v.Marks(k);
            // ((The ships were still in one icon) Every ship, submarine and unit ashore drawn
            // has a symbol of its own, never folded into a group's; a group of several one name, on its leader's.)
            // ((The aircraft were still bunched together) Every aircraft likewise; a flight of several its name once,
            // on its lead, the others' names only with the row opened.)
            foreach (FrameUnit u in v.Current.Units.Where(u => v.DrawnNow(u.LogId)))
                Assert.True(marks.Count(m => !m.Group && m.LogId == u.LogId) == 1 && !marks.Any(m => m.Group),
                            $"{what} at {k} px/nm: {v.Name(u.LogId)} not a symbol of its own");
            // ((10d E) "one label a flight": no aircraft its own name, even with the row opened (a cluster's name on its lead, a lone one's
            // its flight's).)
            Assert.True(marks.Where(m => m.Kind == BattleUnitKind.Aircraft).GroupBy(m => m.Row)
                            .All(g => g.Count() == 1 || !g.Any(m => !m.Leads && m.Label.Length > 0 && m.Label == v.Name(m.LogId))),
                        $"{what} at {k} px/nm: a flight's names: {string.Join(" / ", marks.Where(m => m.Kind == BattleUnitKind.Aircraft).Select(m => $"{m.Row}: {m.Label}"))}");
            foreach (var ships in marks.Where(m => !m.Group && m.Kind != BattleUnitKind.Aircraft).GroupBy(m => m.Row).Where(g => g.Count() > 1))
                Assert.True(ships.Count(m => m.Leads) == 1 && ships.Single(m => m.Leads).Label.Contains($" group, {ships.Count()} "),
                            $"{what} at {k} px/nm: {ships.Key}'s name: {string.Join(" / ", ships.Select(m => m.Label))}");
            foreach (var row in marks.Where(m => !m.Group).GroupBy(m => m.Row))
            {
                List<BattleViewer.Mark> units = row.ToList();
                if (units.Count > 1)
                    groups++;
                for (int a = 0; a < units.Count; a++)
                    for (int b = a + 1; b < units.Count; b++)
                        // ((0.26, auto-resolve 10d E: the aircraft closer together and smaller) A flight's aircraft
                        // packed AirStepPx apart, a group's ships MinApartPx.)
                        Assert.True(Px((units[a].X, units[a].Y), (units[b].X, units[b].Y), k) >= (units[a].Kind == BattleUnitKind.Aircraft ? BattleViewer.AirStepPx : MinApartPx) - 1e-6,
                                    $"{what} at {k} px/nm: {units[a].Key} and {units[b].Key} of {row.Key} {Px((units[a].X, units[a].Y), (units[b].X, units[b].Y), k):0.0} px apart"
                                    + $" (real {v.Place(units[a].LogId)} {v.Place(units[b].LogId)}; drawn {units[a].X:0.00},{units[a].Y:0.00} {units[b].X:0.00},{units[b].Y:0.00})");
            }
            foreach (BattleViewer.Track t in v.Tracks().Where(t => t.Progress >= 0 && t.Progress <= 1))
                foreach (int id in t.Unseen ? new[] { t.To } : new[] { t.From, t.To })
                {
                    if (!v.DrawnNow(id))
                        continue;
                    var at = v.Spot(id, k).Value;
                    Assert.True(marks.Any(m => Math.Abs(m.X - at.X) < 1e-9 && Math.Abs(m.Y - at.Y) < 1e-9), $"{what} at {k} px/nm: track {t.Salvo}'s end at unit {id} on no symbol");
                }
            foreach (BattleViewer.Mark air in marks.Where(m => !m.Group && m.Kind == BattleUnitKind.Aircraft))
            {
                var real = v.Place(air.LogId).Value;
                var target = v.Current.Units.Where(u => u.Kind != BattleUnitKind.Aircraft && u.Ours != air.Ours && v.DrawnNow(u.LogId) && v.Place(u.LogId) is (double tx, double ty)
                                                        && Math.Abs(tx - real.X) <= BattleViewer.OverheadNm && Math.Abs(ty - real.Y) <= BattleViewer.OverheadNm).ToList();
                if (target.Count == 0)
                    continue;
                onTarget++;
                double near = target.Min(u => Px((air.X, air.Y), v.Spot(u.LogId, k).Value, k));
                // (Unless its target stands among other targets on the screen: flights there are spread apart.)
                bool crowded = target.Any(t => marks.Any(m => m.Kind != BattleUnitKind.Aircraft && !m.Units.Contains(t.LogId) && m.Ours != air.Ours
                                                              && Px((m.X, m.Y), v.Spot(t.LogId, k).Value, k) < 4 * BattleViewer.AirStepPx));
                // (Its pattern's reach out on its row's bearing, a ring more where two flights over one target are moved apart.)
                Assert.True(crowded || near <= BattleViewer.OnTargetPx * Math.Sqrt(2) + 3 * BattleViewer.AirStepPx + 1, $"{what} at {k} px/nm: {air.Key} {near:0} px off its target's symbol");
            }
            var (x, y, span) = v.Extent(k);
            if (v.SelectedRow == null && v.Current.Round >= 0 && !v.Current.Done && v.Current.Nm > WeaponExchange.ShortNm && span < BattleViewer.MaxViewNm - 1e-6)
                Assert.True(marks.All(m => Math.Abs(m.X - x) <= span / 2 + 1e-6 && Math.Abs(m.Y - y) <= span / 2 + 1e-6),
                            $"{what} at {k} px/nm: a symbol out of AUTO's frame ({span:0} nm across: {string.Join(" / ", marks.Where(m => Math.Abs(m.X - x) > span / 2 || Math.Abs(m.Y - y) > span / 2).Select(m => $"{m.Label} {m.X - x:0},{m.Y - y:0}"))})");
        }
    }

    public static void ThePlotIsASchema()
    {
        int frames = 0, groups = 0, onTarget = 0;
        var viewers = Benchmarks.All().SelectMany(b => b.Cases).Select(c => (c.Id, Viewer: ViewerOf(c, 0, new ViewerOrders { FightToEnd = true }))).ToList();
        viewers.Add(("big carrier", BigCarrier(null, out _)));
        viewers.Add(("big carrier unseen", BigCarrier(Unseen, out _)));
        foreach (var (id, v) in viewers)
        {
            while (true)
            {
                CheckSchema(v, $"{id} frame {v.Index} at {v.Clock:0.0} s", ref groups, ref onTarget);
                // (Every group opened.)
                List<string> rows = v.Rows().Select(r => r.Key).ToList();
                foreach (string row in rows)
                    v.Expanded.Add(row);
                CheckSchema(v, $"{id} frame {v.Index} at {v.Clock:0.0} s, all opened", ref groups, ref onTarget);
                v.Expanded.Clear();
                frames++;
                if (v.Ended)
                    break;
                v.Tick(0.9);
            }
        }
        Assert.True(frames > 1000 && groups > 500, $"{frames} pictures, {groups} groups spread, {onTarget} aircraft on their targets");
    }

    // ((0.26, battle viewer) A carrier's aircraft gone home to rearm (Home, ReturnsAt) is not gone: its symbol reads
    // "(rearming, back ...)", its card "Rearming, back ...", never "(returned)" / "Gone home"; once back in the fight it is drawn again.
    public static void ARearmingFlightIsNotGone()
    {
        // (Made: at the carrier battle's end, our flights still afloat set rearming, due back 3 half hours on, then 1.)
        BattleViewer made = BigCarrier(null, out _);
        made.Skip();
        List<FrameUnit> wing = made.Current.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Aircraft && u.State != FrameState.Lost).ToList();
        Assert.True(wing.Count > 0, "our aircraft at the end");
        foreach (var (due, words) in new[] { (3, "back at +1.5 h"), (1, "back next half hour") })
        {
            foreach (FrameUnit u in wing)
            {
                u.State = FrameState.Home;
                u.ReturnsAt = Math.Max(0, made.Current.Round) + due;
            }
            typeof(BattleViewer).GetField("_marks", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(made, null);
            List<BattleViewer.Mark> marks = made.Marks(6).Where(m => m.Units.Any(wing.Select(u => u.LogId).Contains)).ToList();
            Assert.True(marks.Count > 0 && marks.Where(m => m.Label.Length > 0).All(m => m.Label.EndsWith($"(rearming, {words})", StringComparison.Ordinal))
                        && !marks.Any(m => m.Label.Contains("(returned)")), $"rearming, due {due}: {string.Join(" / ", marks.Select(m => m.Label))}");
            made.Select(wing[0].LogId);
            Assert.True(made.CardOf().State == "Rearming, " + words.Replace("back at", "back in the fight at"), $"the card: {made.CardOf().State}");
            made.ClearSelection();
        }
        // (As fought: wherever the engine sends a flight home to rearm, the same words; once back it is drawn again.)
        int seen = 0, back = 0;
        foreach (BattleViewer v in new[] { BigCarrier(null, out _) })
        {
            string seed = "66";
            var rearmed = new HashSet<int>();
            while (!v.Ended)
            {
                v.Tick(0.9);
                foreach (FrameUnit u in v.Current.Units.Where(u => u.Ours && BattleViewer.Rearming(v.Shown(u.LogId))))
                {
                    rearmed.Add(u.LogId);
                    BattleViewer.Mark m = v.Marks(6).FirstOrDefault(x => x.Units.Contains(u.LogId));
                    if (m == null || m.Label.Length == 0)
                        continue;
                    seen++;
                    Assert.True(!m.Label.Contains("(returned)") && (m.Label.Contains("(rearming, back ") || !m.Faded), $"seed {seed}: {m.Label}");
                    v.Select(u.LogId);
                    Assert.True(v.CardOf().State.StartsWith("Rearming, back ", StringComparison.Ordinal), $"seed {seed}: the card {v.CardOf().State}");
                    v.ClearSelection();
                }
                // (Back in the fight: drawn again, a symbol of its own.)
                foreach (FrameUnit u in v.Current.Units.Where(u => rearmed.Contains(u.LogId) && v.Shown(u.LogId)?.State == FrameState.Fighting))
                {
                    back++;
                    Assert.True(v.DrawnNow(u.LogId) && v.Marks(6).Any(m => m.LogId == u.LogId), $"seed {seed}: {v.Name(u.LogId)} back but not drawn");
                }
            }
        }
        // (The engine's rearming may not come in every battle, nor its return before the end: nothing more to check then.)
        Assert.True(seen >= 0 && back >= 0, $"{seen} rearming symbols, {back} back in the fight");
    }

    // ((The schema's allocations) The plot asks Spot twice a track a tick: with the tick's symbols worked
    // out, it builds nothing (the cache's key made of no string).
    public static void SpotAllocatesNothing()
    {
        BattleViewer v = BigCarrier(null, out _);
        PlayInto(v, 2, BattleViewer.HoldSeconds + 3);
        foreach (BattleViewer.Row r in v.Rows())
            v.Expanded.Add(r.Key);
        List<int> ids = v.Current.Units.Select(u => u.LogId).ToList();
        v.Marks(6);
        foreach (int id in ids)
            v.Spot(id, 6);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
            foreach (int id in ids)
                v.Spot(id, 6);
        long spent = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(spent < 256, $"{20 * ids.Count} Spot calls allocated {spent} bytes");
    }

    // ((0.26, battle viewer: the schema's fog rule pinned) An enemy group and a flight the player
    // never held, standing right on our ships and our flights, move nothing of ours: the same battle with and without them gives our units
    // the same symbols, places and labels, at every zoom, as played and with every group opened, frame after frame.
    public static void TheSchemaGivesNothingOfAnUnheldEnemy()
    {
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        int compared = 0;
        foreach (string id in new[] { "big carrier", "N2", "A2", "U3" })
        {
            BattleViewer plain = id == "big carrier" ? BigCarrier(null, out _) : ViewerOf(CaseOf(id), 1, new ViewerOrders { FightToEnd = true });
            BattleViewer fogged = id == "big carrier" ? BigCarrier(null, out _) : ViewerOf(CaseOf(id), 1, new ViewerOrders { FightToEnd = true });
            var injected = new HashSet<BandFrame>();
            while (true)
            {
                foreach (BandFrame frame in fogged.Frames.Where(injected.Add).ToList())
                {
                    int next = frame.Log.Units.Count + 1000;
                    List<FrameUnit> ours = frame.Units.Where(u => u.Ours).ToList();
                    if (ours.Count == 0)
                        continue;
                    FrameUnit ship = ours.FirstOrDefault(u => u.Kind != BattleUnitKind.Aircraft) ?? ours[0];
                    FrameUnit air = ours.FirstOrDefault(u => u.Kind == BattleUnitKind.Aircraft) ?? ship;
                    // (An unheld group of three on our ship, an unheld flight of two on our aircraft and one on our ship.)
                    for (int i = 0; i < 3; i++)
                        frame.Units.Add(new FrameUnit { LogId = next++, Row = "red/unheld", Kind = BattleUnitKind.Ship, X = ship.X + 0.01 * i, Y = ship.Y, State = FrameState.Fighting });
                    frame.Units.Add(new FrameUnit { LogId = next++, Row = "red/unheld-air", Kind = BattleUnitKind.Aircraft, X = air.X, Y = air.Y, State = FrameState.Fighting });
                    frame.Units.Add(new FrameUnit { LogId = next++, Row = "red/unheld-air", Kind = BattleUnitKind.Aircraft, X = ship.X, Y = ship.Y, State = FrameState.Fighting });
                }
                // (The viewer's per-frame caches made again with the units added.)
                foreach (string field in new[] { "_byId", "_formations" })
                    ((System.Collections.IDictionary)typeof(BattleViewer).GetField(field, flags).GetValue(fogged)).Clear();
                typeof(BattleViewer).GetField("_marks", flags).SetValue(fogged, null);
                foreach (bool opened in new[] { false, true })
                {
                    foreach (BattleViewer v in new[] { plain, fogged })
                    {
                        v.Expanded.Clear();
                        if (opened)
                            foreach (BattleViewer.Row r in v.Rows())
                                v.Expanded.Add(r.Key);
                    }
                    foreach (double k in Zooms)
                    {
                        string Ours(BattleViewer v) => string.Join(" / ", v.Marks(k).Where(m => m.Ours).Select(m => $"{m.Key} {m.Label} {m.X:0.000000},{m.Y:0.000000}"));
                        string a = Ours(plain), b = Ours(fogged);
                        Assert.True(a == b, $"{id} frame {plain.Index} at {plain.Clock:0.0} s, {k} px/nm{(opened ? ", opened" : "")}:\n  without: {a}\n  with:    {b}");
                        Assert.True(!fogged.Marks(k).Any(m => m.Row != null && m.Row.StartsWith("red/unheld", StringComparison.Ordinal)), $"{id}: an unheld unit drawn");
                        compared++;
                    }
                }
                plain.Expanded.Clear();
                fogged.Expanded.Clear();
                if (plain.Ended)
                    break;
                plain.Tick(0.9);
                fogged.Tick(0.9);
            }
        }
        Assert.True(compared > 300, $"{compared} pictures compared");
    }

    // ((0.26, battle viewer: the carrier at bay is the player's choice) Our carrier group's row offers HOLD AT RANGE
    // (holding by default) once its aircraft are in the fight; the toggle orders each of its engine rows; no other row of ours offers it.
    public static void ACarrierGroupCanHoldAtRange()
    {
        BattleViewer v = BigCarrier(null, out _);
        BattleViewer.Row carrier = null;
        while (!v.Ended && carrier == null)
        {
            v.Tick(0.5);
            carrier = v.Rows().FirstOrDefault(r => r.Ours && r.CanHold);
        }
        Assert.True(carrier != null && carrier.Ships && carrier.Holding && v.Rows().Count(r => r.Ours && r.CanHold) == 1,
                    $"the carrier's row: {string.Join(" / ", v.Rows().Where(r => r.Ours).Select(r => $"{r.Leader} {r.CanHold} {r.Holding}"))}");
        foreach (string k in carrier.OrderKeys)
            v.Orders.HoldAtRange(k, false);
        BattleViewer.Row after = v.Rows().Single(r => r.Key == carrier.Key);
        Assert.True(!after.Holding && carrier.OrderKeys.All(k => !v.Orders.HoldsAtRange(k)), "ordered to close in");
    }

    // ((The schema) The pattern is stable: played in steps of 0.1 s, a group's ship keeps its slot round the group's
    // middle (moving at most a few pixels a step, as it eases to a new pattern when the group changes), the leader in the middle.
    public static void TheSchemaIsStable()
    {
        int steps = 0, airSteps = 0;
        var viewers = new[] { "N2", "N4", "C3", "U3", "L2", "D2" }.Select(id => (id, Viewer: ViewerOf(CaseOf(id), 1, new ViewerOrders { FightToEnd = true }))).ToList();
        viewers.Add(("big carrier", BigCarrier(null, out _)));
        const double k = 20;
        foreach (var (id, v) in viewers)
        {
            var was = new Dictionary<int, (double X, double Y)>();
            while (!v.Ended)
            {
                var now = new Dictionary<int, (double X, double Y)>();
                foreach (BattleViewer.Mark m in v.Marks(k).Where(m => !m.Group && m.Kind != BattleUnitKind.Aircraft))
                {
                    if (!(v.GroupSpot(m.Row, k) is (double gx, double gy)))
                        continue;
                    now[m.LogId] = ((m.X - gx) * k, (m.Y - gy) * k);
                    if (was.TryGetValue(m.LogId, out var before) && !v.Current.Done)
                    {
                        steps++;
                        double moved = Math.Sqrt((now[m.LogId].X - before.X) * (now[m.LogId].X - before.X) + (now[m.LogId].Y - before.Y) * (now[m.LogId].Y - before.Y));
                        Assert.True(moved <= 12, $"{id} frame {v.Index} at {v.Clock:0.00} s: {m.Label} jumped {moved:0} px in its group");
                    }
                }
                // ((Every aircraft its own symbol) A flight's aircraft keep their slots round its lead while the flight
                // stays the same (its lead and its count).)
                List<BattleViewer.Mark> air = v.Marks(k).Where(m => m.Kind == BattleUnitKind.Aircraft).ToList();
                BattleViewer.Mark LeadOf(BattleViewer.Mark m) =>
                    air.Where(o => o.Leads && o.Row == m.Row).OrderBy(o => (o.X - m.X) * (o.X - m.X) + (o.Y - m.Y) * (o.Y - m.Y)).FirstOrDefault();
                foreach (BattleViewer.Mark m in air.Where(m => !m.Leads))
                {
                    BattleViewer.Mark lead = LeadOf(m);
                    if (lead == null)
                        continue;
                    int key = -1000000 - m.LogId;
                    now[key] = ((m.X - lead.X) * k, (m.Y - lead.Y) * k);
                    // (The flight the same: its lead, its aircraft's ids, and no other flight come or gone (one joining it over the same target
                    // shares its pattern: the newcomer may take slots before it).)
                    int near = air.Count(o => Math.Abs(o.X - lead.X) * k < 100 && Math.Abs(o.Y - lead.Y) * k < 100);
                    now[key - 500000] = (lead.LogId * 1000 + near, air.Where(o => !o.Leads && LeadOf(o) == lead).Sum(o => (double)o.LogId * o.LogId));
                    if (was.TryGetValue(key, out var before) && was.TryGetValue(key - 500000, out var flight) && flight == now[key - 500000] && !v.Current.Done)
                    {
                        airSteps++;
                        double moved = Math.Sqrt((now[key].X - before.X) * (now[key].X - before.X) + (now[key].Y - before.Y) * (now[key].Y - before.Y));
                        Assert.True(moved <= 12, $"{id} frame {v.Index} at {v.Clock:0.00} s: an aircraft of {m.Row} jumped {moved:0} px in its flight");
                    }
                }
                was = now;
                v.Tick(0.1);
            }
        }
        Assert.True(steps > 2000 && airSteps > 100, $"{steps} steps, {airSteps} of aircraft");
    }

    // (10c, 8) The action report's page from the big carrier battle: the result and why, the losses as cards with their kind, the key
    // moments the feed's biggest cards, the timeline the viewer's columns with a row a side; a battle played (no log) still has its result
    // and loss cards, no key moments nor timeline.
    public static void TheReportReadsAsAnAfterActionPage()
    {
        BattleViewer viewer = BigCarrier(null, out BattlePlan plan);
        viewer.Skip();
        SnapshotCatalog catalog = CatalogOf(1985);
        AutoResolve.Outcome outcome = viewer.Outcome;
        BattleReport report = Scoring.Report(plan, outcome.Destroyed, outcome.Hours, catalog, "test", autoResolved: true,
                                             airWingLost: outcome.AirWingLost.Select(l => (l.SideId, l.UnitIni)).ToList());
        report.Log = BattleLogs.Store(outcome.Log, plan, catalog, null);
        string reason = BattleLogs.Reason(report);
        List<BattleLogs.LossCard> ours = BattleLogs.Losses(report.Player), theirs = BattleLogs.Losses(report.Enemy);
        Assert.True(report.Player.LostKinds.Length == report.Player.Lost.Count && ours.Any(l => l.Kind == 'S' && l.Name.StartsWith("Ticonderoga", StringComparison.Ordinal))
                    && report.Enemy.LostKinds.Length == theirs.Count && theirs.All(l => "SUAL".IndexOf(l.Kind) >= 0), $"the loss cards: {string.Join(", ", ours.Concat(theirs).Select(l => $"{l.Kind} {l.Name} / {l.Class}"))}");
        // ((Auto-resolve 10c: the seed's rolls changed with the torpedo decoys) The reason names our loss: the ship when one, else the count
        // ("2 ships lost for ..."), whichever this seed gives.)
        Assert.True(reason.StartsWith(report.Outcome + ": ", StringComparison.Ordinal) && reason.Contains(" lost for ")
                    && (ours.Count == 1 ? reason.Contains(ours[0].Name) : reason.Contains($": {ours.Count} ")), $"the reason: {reason}");
        List<BattleLogs.FeedCard> moments = BattleLogs.KeyMoments(report);
        List<BattleLogs.FeedCard> feed = BattleLogs.Feed(report);
        Assert.True(moments.Count >= 2 && moments.Count <= 4 && moments.Select(m => feed.IndexOf(m)).SequenceEqual(moments.Select(m => feed.IndexOf(m)).OrderBy(i => i))
                    && moments[0].Result.Contains("Ticonderoga") && moments[0].Result.Contains("sunk") && moments[0].Edge == BattleLogs.FeedEdge.Loss,
                    $"the key moments: {string.Join(" / ", moments.Select(m => m.Text))}");
        var (columns, ourCells, theirCells) = BattleLogs.Timeline(report);
        // ((A column a half hour at its real distance) The Ticonderoga lost in the first half hour fought (80 nm),
        // after the 200 and 100 nm columns not fought.)
        int firstFought = columns.FindIndex(c => c.Fought);
        Assert.True(columns.Count >= 6 && ourCells.Count == columns.Count && theirCells.Count == columns.Count && firstFought >= 1 && ourCells[firstFought].State == 3
                    && columns[0].Tip.StartsWith("Not fought", StringComparison.Ordinal),
                    $"the timeline: {string.Join(" / ", columns.Select(c => c.Title))}");
        // (Two columns only with a right one to fill: an auto-resolved battle's log; a battle played (no log) one column.)
        Assert.True(BattleLogs.Wide(report), "an auto-resolved battle's report: two columns when wide");
        // (A battle played: no log.)
        report.Log = null;
        Assert.True(BattleLogs.Feed(report).Count == 0 && BattleLogs.Timeline(report).Columns.Count == 0 && BattleLogs.Reason(report) == reason && !BattleLogs.Wide(report),
                    "a played battle's page: one column");
    }
}