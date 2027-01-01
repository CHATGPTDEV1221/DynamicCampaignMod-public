using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Pair = MultiplayerJointOrdersTests.Pair;
using DynamicCampaignMod.Core.State;

// (Rework P7, package U, D2, screens S6 and S7) The enemy's beachheads as his side
// sees them (Core/Sim/EnemyBeachheads): the map marker's four states and its words, the battle for the beach, nothing where the fog hides the
// cell; the Fronts window's enemy beachhead row (Core/Sim/FrontsList: at the top, its four columns' words) and the header's figure.
internal static class EnemyBeachheadScreenTests
{
    private static (CampaignDefinition Definition, NavGrid Nav)? _eastAsia;

    private static CampaignSim NewSim()
    {
        if (_eastAsia == null)
        {
            CampaignDefinition definition = LandFrontTests.Definition("east_asia_1985");
            Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            _eastAsia = (definition, new NavGrid(heights, definition.bounds));
        }
        var (def, nav) = _eastAsia.Value;
        IUnitCatalog units = SnapshotCatalog.Load(def.start.Year);
        return new CampaignSim(StateFactory.Create(def, units, new StartOptions { NewRules = true }), nav, units);
    }

    private sealed class World
    {
        public CampaignSim Sim;
        public string Us, Them;
        public LandCell Cell;
        public Beachhead Head;
        public BaseDefinition Aim;
        public CampaignState State => Sim.State;
    }

    // An enemy beachhead on a coastal cell of ours with no base, among cells of ours (so the band behind the line shows it), landed an hour ago,
    // unloading, pushing for our nearest port; one of his divisions ashore.
    private static World Landed()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        LandFronts fronts = sim.Fronts;
        Assert.True(fronts?.On == true, "(the land war runs)");
        string us = state.PlayerSideId, them = WarEnding.EnemyOf(state, us);
        int me = fronts.SideIndex(us);
        LandCell cell = fronts.Map.Cells.Where(c => c.Coast && c.BaseIds.Length == 0 && fronts.Owner[c.Index] == me && fronts.Next[c.Index].Length >= 3 && fronts.Next[c.Index].All(x => fronts.Owner[x] == me))
            .OrderBy(c => c.Index).First();
        fronts.HandOver(cell, them);
        DivisionState division = state.Fronts.Divisions.First(d => d.SideId == them && !d.Brigade);
        division.CellId = cell.Id;
        division.MovingTo = division.Attacking = division.MarchTo = division.ExploitTo = null;
        BaseDefinition aim = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == us).OrderBy(b => GeoPoint.DistanceNm(cell.Centre, state.Position(b))).First();
        var head = new Beachhead { CellId = cell.Id, SideId = them, Name = "near Testcove", LandedAt = state.Now.AddHours(-1), Aim = aim.id };
        head.Divisions.Add(division.Id);
        state.Fronts.Beachheads.Add(head);
        return new World { Sim = sim, Us = us, Them = them, Cell = cell, Head = head, Aim = aim };
    }

    private static List<EnemyBeachMark> Marks(World w) => EnemyBeachheads.Marks(w.Sim, w.Us, new List<(GeoPoint, double)>());

    // (View 5) The four states: unloading (its time and what is left), established pushing for his port (a dashed line to it), a distraction's
    // holding its beach, starving once its line over the beach is cut; the name, the tooltip.
    public static void AnEnemyBeachheadHasAMarkerInEachState()
    {
        World w = Landed();
        List<EnemyBeachMark> marks = Marks(w);
        Assert.True(marks.Count == 1, $"one marker ({marks.Count})");
        EnemyBeachMark m = marks[0];
        DateTime until = w.Head.LandedAt.AddHours(Invasions.BeachUnloadHours);
        Assert.True(m.State == EnemyBeachState.Unloading && m.Label == "ENEMY BEACHHEAD" && m.Box == $"Unloading until {TimeText.Countdown(w.State.Now, (until - w.State.Now).TotalHours)}"
                    && m.Box.Contains("(7 h)") && m.AimAt == null && !m.Amber, $"unloading: {m.Label} / {m.Box}");
        Assert.True(m.Name == "Enemy beachhead near Testcove" && m.Key == "e:" + w.Cell.Id, m.Name);
        Assert.True(m.Tip.StartsWith("landed ") && m.Tip.Contains($"will push for {w.Aim.name}") && m.Tip.EndsWith("supplied over the beach: cut its sea lane and it starves")
                    && m.Tip.Contains("ashore"), m.Tip);
        // Its landing ships unloading there: their time.
        w.Head.Established = true;
        m = Marks(w)[0];
        Assert.True(m.State == EnemyBeachState.Established && m.Box == $"Pushes for {w.Aim.name}" && m.AimAt is GeoPoint at && GeoPoint.DistanceNm(at, w.State.Position(w.Aim)) < 0.01,
                    $"established: {m.Box}");
        w.Head.HoldOnly = true;
        m = Marks(w)[0];
        Assert.True(m.Box == "Holds the beach" && m.AimAt == null && m.Tip.Contains("holds its beach"), $"a distraction's: {m.Box}");
        w.Head.HoldOnly = false;
        w.Sim.Fronts.PortSupply = (side, b) => side == w.Them ? 0 : 1;
        m = Marks(w)[0];
        Assert.True(m.State == EnemyBeachState.Starving && m.Box == "No supply: starving" && m.Amber, $"cut: {m.Box}");
    }

    // (Bake what never moves) The map layer rebuilds only when what the marks show changes (EnemyBeachheads.Sign): an
    // unloading beachhead an hour later signs the same (its countdown alone is told again each minute); established, starving, a new "until"
    // time, another beachhead: a new signature.
    public static void TheMarkerIsRebuiltOnlyWhenItChanges()
    {
        World w = Landed();
        var s = new ViewSignature();
        bool Signed()
        {
            EnemyBeachheads.Sign(s.Begin(), Marks(w));
            return s.Changed();
        }
        Assert.True(Signed(), "the first build");
        w.State.Now = w.State.Now.AddMinutes(10);
        Assert.True(!Signed(), "10 minutes on, unloading as before: not rebuilt");
        w.State.Now = w.State.Now.AddMinutes(50);
        Assert.True(!Signed(), "an hour on: not rebuilt");
        var unloading = new TaskForce { Id = w.State.NextId(), SideId = w.Them, Mission = new GroupMission { Kind = MissionKind.LandBeach, CellId = w.Cell.Id, HoldSince = w.State.Now } };
        w.State.TaskForces.Add(unloading);
        Assert.True(Signed(), "its landing ships' unloading time moved: rebuilt");
        w.State.TaskForces.Remove(unloading);
        Signed();
        w.Head.Established = true;
        Assert.True(Signed(), "established: rebuilt");
        Assert.True(!Signed(), "and not again");
        w.Sim.Fronts.PortSupply = (side, b) => side == w.Them ? 0 : 1;
        Assert.True(Signed(), "its line over the beach cut: rebuilt");
    }

    // (View 5) The battle for a beach of his, while its contact waits: "ENEMY LANDING" / "Battle for the beach" at the beach.
    public static void TheBattleForTheBeachIsMarked()
    {
        World w = Landed();
        LandCell beach = w.Sim.Fronts.Map.Cells.First(c => c.Coast && c.BaseIds.Length == 0 && w.Sim.Fronts.OwnerOf(c) == w.Us && c.Id != w.Cell.Id);
        w.State.PendingEngagement = new Engagement
        {
            PlayerSideId = w.Us, EnemySideId = w.Them, At = w.State.Now, Point = beach.Centre,
            Landing = new Landing { AttackerSideId = w.Them, Beach = true, Ashore = true, BeachCellId = beach.Id, BeachPoint = beach.Centre },
        };
        EnemyBeachMark m = Marks(w).First(x => x.CellId == beach.Id);
        Assert.True(m.State == EnemyBeachState.Battle && m.Label == "ENEMY LANDING" && m.Box == "Battle for the beach" && GeoPoint.DistanceNm(m.At, beach.Centre) < 0.01, $"{m.Label} / {m.Box}");
        // (Not a Fronts row: no beachhead yet.)
        FrontsWindowData data = FrontsList.Build(w.Sim, w.Us, new List<(GeoPoint, double)>());
        Assert.True(data.Rows.All(r => r.Key != m.Key), "no row for the battle");
    }

    // (View 5, "only what his side has seen or been told") A beachhead deep in the enemy's ground, beyond the band behind the line and his recce:
    // under the fog nothing; the fog of war off, its marker.
    public static void NoMarkerForABeachheadTheMapHides()
    {
        World w = Landed();
        LandFronts fronts = w.Sim.Fronts;
        byte[] sight = FrontFog.Sight(fronts, w.Us, new List<(GeoPoint, double)>());
        int them = fronts.SideIndex(w.Them);
        LandCell deep = fronts.Map.Cells.Where(c => fronts.Owner[c.Index] == them && !FrontFog.Clear(sight[c.Index])).OrderBy(c => c.Index).First();
        w.State.Fronts.Beachheads.Clear();
        w.State.Fronts.Beachheads.Add(new Beachhead { CellId = deep.Id, SideId = w.Them, Name = "deep", LandedAt = w.State.Now });
        Assert.True(Marks(w).Count == 0, "under the fog: nothing");
        Assert.True(FrontsList.Build(w.Sim, w.Us, new List<(GeoPoint, double)>()).EnemyBeachheads == 0, "no row either");
        bool fog = w.State.Definition.fogOfWar;
        try
        {
            w.State.Definition.fogOfWar = false;
            Assert.True(Marks(w).Count == 1, "the fog off: its marker");
        }
        finally
        {
            w.State.Definition.fogOfWar = fog;
        }
        // (Ours are never marked so.)
        w.State.Fronts.Beachheads.Clear();
        w.Sim.Fronts.HandOver(w.Cell, w.Us);
        w.State.Fronts.Beachheads.Add(new Beachhead { CellId = w.Cell.Id, SideId = w.Us, Name = "ours", LandedAt = w.State.Now });
        Assert.True(Marks(w).Count == 0, "our own beachhead: no enemy marker");
    }

    // (View 6) The enemy beachhead's row at the top: its name, landed and unloading, the holdings, his port threatened once established, THE
    // ENEMY ashore, its supply and how to cut it; the detail's figures, SUPPLIED OVER THE BEACH, ASHORE, WHAT WE HAVE NEAR IT, the link-up line;
    // the header's figure.
    public static void MultiplayerUnloadingDoesNotRebuildTheSharedFrontEverySecond()
    {
        var w = Landed();
        w.Head.Established = false;
        var pair = new Pair(w.Sim, NewSim());
        string first = pair.Seat.Frame.Panels[5];
        var deadline = pair.Guest.GuestEnemyBeaches.Single(m => m.CellId == w.Cell.Id).Unloads;
        int plan = pair.Guest.GuestPlanRevision, attacks = pair.Guest.GuestAttackRevision;
        for (int i = 0; i < 10; i++)
        {
            w.State.Now = w.State.Now.AddSeconds(1);
            pair.Sync();
            Assert.True(first == pair.Seat.Frame.Panels[5] && pair.Guest.GuestPlanRevision == plan &&
                pair.Guest.GuestAttackRevision == attacks, "a countdown alone cannot invalidate the line or plan");
        }
        w.State.Now = w.State.Now.AddMinutes(1);
        pair.Sync();
        Assert.True(pair.Guest.GuestEnemyBeaches.Single(m => m.CellId == w.Cell.Id).Unloads == deadline &&
            pair.Guest.GuestPlanRevision == plan && pair.Guest.GuestAttackRevision == attacks, "the deadline is stable across minutes");
    }

    public static void MultiplayerEnemyBeachMarksHaveAnOpenableRowAndOneUnloadingDeadline()
    {
        var w = Landed();
        var pair = new Pair(w.Sim, NewSim());
        foreach (bool established in new[] { false, true })
        {
            w.Head.Established = established;
            pair.Sync();
            var expected = FrontsList.Build(w.Sim, w.Us, null);
            var shown = FrontsList.Build(pair.Guest, w.Us, null);
            var mark = pair.Guest.GuestEnemyBeaches.Single(x => x.CellId == w.Cell.Id);
            var left = expected.Rows.Single(r => r.Key == mark.Key);
            var right = shown.Rows.Single(r => r.Key == mark.Key);
            Assert.True(shown.EnemyBeachheads == 1 && shown.EnemyBeachSub == expected.EnemyBeachSub &&
                left.Sub == right.Sub && left.EnemyText == right.EnemyText && left.EnemyThreat == right.EnemyThreat &&
                left.Feed == right.Feed && left.Figures.Select(f => f.Value).SequenceEqual(right.Figures.Select(f => f.Value)),
                "the map opens the matching public row");
            Assert.True(pair.Guest.State.Fronts.Beachheads.All(h => h.SideId == w.Us) &&
                (established ? mark.Unloads == null : mark.Unloads == EnemyBeachheads.UnloadedAt(w.State, w.Head)),
                "same unloading time without private enemy forces");
        }
        w.State.Fronts.Beachheads.Clear();
        pair.Sync();
        Assert.True(pair.Guest.GuestEnemyBeaches.Count == 0 && FrontsList.Build(pair.Guest, w.Us, null).EnemyBeachheads == 0,
            "no stale landing after removal");
    }

    public static void TheEnemyBeachheadsAreListed()
    {
        World w = Landed();
        FrontsWindowData data = FrontsList.Build(w.Sim, w.Us, new List<(GeoPoint, double)>());
        FrontsEntry e = data.Rows[0];
        DateTime until = w.Head.LandedAt.AddHours(Invasions.BeachUnloadHours);
        int day = WarPapers.DayOfWar(w.State, w.Head.LandedAt);
        Assert.True(e.Key == "e:" + w.Cell.Id && e.EnemyBeach && e.Name == "Enemy beachhead near Testcove" && e.Sub == $"landed day {day} · unloading until {TimeText.Clock(until)}",
                    $"the row at the top: {e.Key} {e.Name} / {e.Sub}");
        Assert.True(e.Holds.StartsWith("theirs 100 % · ") && e.Holds.EndsWith($"will push for {w.Aim.name}") && e.Share == 0, e.Holds);
        Assert.True(e.EnemyThreat == $"{w.Aim.name} threatened once it is established", e.EnemyThreat);
        Assert.True(e.OurSupply == "The enemy's: no supply yet, unloading over the beach" && e.Feed.StartsWith("then from ") && e.Feed.EndsWith("by its sea lane, at three quarters of the lane's quality")
                    && e.CutLine == "Cut that lane at sea and it starves", $"{e.OurSupply} / {e.Feed} / {e.CutLine}");
        Assert.True(e.EnemyText.EndsWith("ashore"), e.EnemyText);
        Assert.True(e.Figures.Select(f => f.Key).SequenceEqual(new[] { "Landed", "Supply", "Pushes for" }) && e.Figures[0].Value == $"day {day}" && e.Figures[1].Value == "none yet"
                    && e.Figures[2].Value == w.Aim.name, string.Join(", ", e.Figures.Select(f => $"{f.Key} {f.Value}")));
        Assert.True(e.OverBeach.StartsWith("Fed from the enemy's nearest port that has a sea lane. It starts with nothing; once unloaded it draws three quarters of that lane's quality."), e.OverBeach);
        Assert.True(e.AshoreLines.Count >= 1 && e.AshoreLines[0].State == "unloading" && e.NearLines.Any(l => l.Text.StartsWith($"{w.Aim.name}'s garrison, ") && l.State == "in the port"),
                    $"{string.Join(" | ", e.AshoreLines)} / {string.Join(" | ", e.NearLines)}");
        Assert.True(e.LinkLine.StartsWith("Once it links up by land with the enemy's ground, it becomes part of the "), e.LinkLine);
        Assert.True(data.EnemyBeachheads == 1 && data.EnemyBeachSub == "unloading · near Testcove" && data.Beachheads == 0, $"the figure: {data.EnemyBeachheads} {data.EnemyBeachSub}");
    }

    // (View 6) Its row follows its state: established (supplied over the beach, his port threatened), cut (no supply, no cut line).
    public static void AnEnemyBeachheadsRowFollowsItsState()
    {
        World w = Landed();
        w.Head.Established = true;
        FrontsEntry e = FrontsList.Build(w.Sim, w.Us, new List<(GeoPoint, double)>()).Rows[0];
        Assert.True(e.Sub.EndsWith("established") && e.OurSupply.StartsWith("The enemy's: supplied over the beach from ") && e.EnemyThreat == $"{w.Aim.name} threatened"
                    && e.CutLine == "Cut that lane at sea and it starves" && e.Figures[1].Value.EndsWith("%"), $"{e.Sub} / {e.OurSupply} / {e.EnemyThreat}");
        int hash = e.Hash;
        w.Sim.Fronts.PortSupply = (side, b) => side == w.Them ? 0 : 1;
        e = FrontsList.Build(w.Sim, w.Us, new List<(GeoPoint, double)>()).Rows[0];
        Assert.True(e.Sub.EndsWith("starving") && e.OurSupply == "The enemy's: no supply, its line over the beach cut" && e.Feed == "it starves like a pocket" && e.FeedWarn
                    && string.IsNullOrEmpty(e.CutLine) && e.Figures[1].Value == "none" && e.Figures[1].Warn && e.Hash != hash, $"{e.Sub} / {e.OurSupply}");
    }
}
