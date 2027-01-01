using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P6, package B) The battle ashore at his port with the player as the
// DEFENDER, on a hand-made keyed landing (EnemyLandings: an InvasionTask with an EnemyLandingKey and its record): package I's rules switched on per
// landing (Invasions.AshoreRules(TaskForce)), any battalions, no 4-hour hold, every exit of the battle ashore mapped to an outcome (taken; stalled
// and in again; beaten: home and gone, never regrouping), the battle's verdict at sea never turning it home, what the defender is told in the
// existing lines, the end and the auto-resolve, Career's commanders, the field cap, the fast-forward's stop at the first battle, the saves, and
// F7's "Enemy landing on the selected base". East Asia 1985 under the new rules (its land war), blue played, red taken over.
internal static class EnemyLandingAshoreTests
{
    private const string Red = "red";

    private static string Terrain => Path.Combine(TestPaths.Units, "terrain", "data");

    private sealed class World
    {
        public CampaignSim Sim;
        public CampaignState State => Sim.State;
        public SideAiState RedAi;
        public TaskForce Group;
        public BaseDefinition Port;
        public InvasionTask Task;
        public EnemyLanding Record;
        public string Player => Sim.State.PlayerSideId;

        // The task run once, as the AI runs it (its side's memory in the context).
        public bool Step()
        {
            AiContext context = Sim.AI.Context;
            context.Ai = RedAi;
            return Task.Execute(context);
        }
    }

    // Red's largest landing group (its opening tasks dropped, red taken over, its plans held), keyed on a port of blue's on a land cell
    // (`depot`: a depot's; `quiet`: one with no land unit of its own, the garrison aside), 8 nm off it at sea. `keyed` false: the same with no key
    // (today's landing, an older save's).
    private static (CampaignDefinition Definition, NavGrid Nav)? _eastAsia;

    // As PortAssaultTests.NewSim, the catalogue answering as the game's does for a weapon the snapshot lacks (a Soviet vehicle's gun: the
    // auto-resolve reads it), GameLikeCatalog.
    private static CampaignSim NewSim()
    {
        if (_eastAsia == null)
        {
            CampaignDefinition definition = LandFrontTests.Definition("east_asia_1985");
            Heightmap heights = Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits);
            _eastAsia = (definition, new NavGrid(heights, definition.bounds));
        }
        var (def, nav) = _eastAsia.Value;
        IUnitCatalog units = new GameLikeCatalog(new PortAssaultTests.AshoreCatalog(SnapshotCatalog.Load(def.start.Year)));
        return new CampaignSim(StateFactory.Create(def, units, new StartOptions { NewRules = true }), nav, units);
    }

    // Every land unit of the port's capture place down (its stored defenders gone, its troops lost for LandLossHours): its garrison (the
    // battle ashore's) aside, nothing stands there.
    private static void Quiet(World w)
    {
        foreach (BaseDefinition x in w.Sim.Invasions.CapturePlace(w.Port))
        {
            w.State.Defenders.Remove((w.State.Definition.ColocatedPort(x) ?? x).id);
            foreach (string unit in w.Sim.Invasions.TroopsAt(x))
                w.State.LandUnitsLost.Add(new LandUnitLoss { BaseId = x.id, UnitIni = unit, Until = w.State.Now.AddHours(Invasions.LandLossHours) });
        }
        Assert.True(w.Sim.Invasions.LandUnitsLeft(w.Port) == 0, $"(nothing standing at {w.Port.name}: {w.Sim.Invasions.LandUnitsLeft(w.Port)})");
    }

    // A battle ashore with the field cap at `most` for it (Invasions.EnemyAshoreFieldMost: the others aboard), built and applied with
    // `destroyed(plan)`: the fielded battalions destroyed leave no ground exchange to settle it, so it stalls with the others aboard.
    private static BattlePlan WithFieldCap(World w, int most, Engagement e, Func<BattlePlan, IEnumerable<string>> destroyed)
    {
        int was = Invasions.EnemyAshoreFieldMost;
        try
        {
            Invasions.EnemyAshoreFieldMost = most;
            BattlePlan plan = PlanOf(w, e);
            w.Sim.Battles.Apply(plan, new HashSet<string>(destroyed(plan)), 1);
            return plan;
        }
        finally
        {
            Invasions.EnemyAshoreFieldMost = was;
        }
    }

    private static IEnumerable<string> Landed(BattlePlan plan) => plan.Units.Where(u => u.AshoreShipId != 0).Select(u => u.Tag);

    private static string OneDefender(BattlePlan plan) => plan.Units.First(u => u.Kind == BattleUnitKind.Land && u.Objective && !u.Part && u.DefenderId == 0).Tag;

    private static World EnemyOffAPort(bool keyed = true, bool depot = false, bool quiet = false, double nm = 8)
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string player = state.PlayerSideId;
        sim.Battles.Seabed = new SeabedFiles(Terrain, p => sim.Nav.DepthM(p));
        SideAiState red = sim.AI.Memory(Red);
        red.TakenOver = true;
        red.TakeoverAt = state.Now;
        red.NextPlan = DateTime.MaxValue;
        red.Tasks.RemoveAll(t => t is InvasionTask || t is CoverLandingTask);
        TaskForce group = state.TaskForces.Where(t => t.SideId == Red && t.Convoy == null).OrderByDescending(sim.Invasions.Battalions).ThenBy(t => t.Id).First();
        Assert.True(sim.Invasions.Battalions(group) >= Invasions.AiBattalions, $"{group.Name}: {sim.Invasions.Battalions(group)} battalions");
        var cells = new HashSet<string>(sim.Fronts.Map.Cells.SelectMany(c => c.BaseIds));
        BaseDefinition port = state.Definition.bases
            .Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == player && sim.Invasions.Invadable(b, Red) && state.IsDepot(b) == depot && cells.Contains(b.id)
                        && Enumerable.Range(0, 36).Any(k => sim.Nav.IsOpenWater(GeoPoint.Offset(state.Position(b), k * 10, nm), NavGrid.OpenWaterDepthM)))
            .OrderBy(b => b.id).First();
        GeoPoint at = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(state.Position(port), k * 10, nm)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        if (!group.AtSea)
            sim.Orders.Sortie(group, force: true);
        group.PortId = null;
        group.Position = at;
        group.Route.Clear();
        group.DestinationPortId = null;
        group.LeavingPortUntil = default;
        // (Nothing of his at sea near it: the defence is the port's.)
        foreach (TaskForce his in state.TaskForces.Where(t => t.SideId == player && t.AtSea && GeoPoint.DistanceNm(t.Position, at) < 150).ToList())
            GameMasterWorlds.Home(sim, his);
        EnemyLanding record = keyed ? EnemyLandings.Decide(state, red, port, warned: false) : null;
        var task = new InvasionTask { Id = state.NextId(), MoverId = group.Id, Since = state.Now, BaseId = port.id, NotBefore = state.Now, EnemyLandingKey = record?.Key };
        if (record != null)
            record.GroupId = group.Id;
        red.Tasks.Add(task);
        var world = new World { Sim = sim, RedAi = red, Group = group, Port = port, Task = task, Record = record };
        if (quiet)
            Quiet(world);
        return world;
    }

    // The approach's contact first (taken as fought: let go), then the next contact: the battle ashore's for a keyed landing, at once (only the
    // player waits).
    private static Engagement NextContact(World w)
    {
        w.Sim.Invasions.Approaches();
        Engagement first = w.State.PendingEngagement;
        if (first?.Landing?.Approach == true && !first.Landing.Beach && !first.Landing.Ashore)
        {
            w.State.PendingEngagement = null;
            w.Sim.Invasions.Approaches();
        }
        return w.State.PendingEngagement;
    }

    private static BattlePlan PlanOf(World w, Engagement e) => w.Sim.Battles.Plan(e, new Deployment());

    // (B1, rule 5) Within InvadeNm the keyed landing makes the battle ashore against his port: its battalions ashore as its nation's vehicles
    // (red's), against every defender of the port (blue's, each the battle's objective), the player the defender; no TakePort objective for
    // him (it is the attacker's alone, B5); no hold.
    public static void AnEnemyLandingFightsTheBattleAshoreAtHisPort()
    {
        World w = EnemyOffAPort();
        Assert.True(w.Sim.Invasions.AshoreRules(w.Group) && !w.Sim.Invasions.AshoreRules(Red), "the gate by the landing, not by the side");
        Engagement e = NextContact(w);
        Assert.True(e?.Landing?.Ashore == true && e.Landing.AttackerSideId == Red && e.EnemyAttacks && e.PlayerSideId == w.Player && e.EnemySideId == Red && e.Landing.BaseId == w.Port.id,
                    $"the battle ashore with the player defending ({e?.Landing?.Ashore}, {e?.Landing?.AttackerSideId})");
        BattlePlan plan = PlanOf(w, e);
        List<BattleUnit> landed = plan.Units.Where(u => u.AshoreShipId != 0).ToList(), defenders = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).ToList();
        int fielded = w.Sim.Invasions.LandingForce(w.Group).Sum(f => f.Units.Count);
        Assert.True(landed.Count == fielded && fielded > 0 && landed.All(u => u.SideId == Red && u.Ashore), $"the landing's {fielded} vehicles ashore, red's ({landed.Count})");
        Assert.True(defenders.Count == w.Sim.Invasions.AssaultDefenders(w.Port).Count && defenders.All(u => u.SideId == w.Player && u.Ashore), $"his port's defenders ({defenders.Count})");
        Assert.True(plan.Objectives.All(o => o.Key != "TakePort"), "no Take objective for the defender");
        Assert.True(w.Task.HoldSince == null && w.State.Messages.All(m => !m.Text.Contains("falls at")), "no hold");
        Console.WriteLine($"    {w.Group.Name} at {w.Port.name}: {landed.Count} vehicles ashore against {defenders.Count} defenders");
    }

    // (The player's landings wait 4 h between the approach's battle and the battle ashore (PortAssaultTests); only
    // the player waits, the enemy does not. A game master's keyed landing, on the same path as the player's
    // (Invasions.AshoreRules by the landing group), keeps no wait: its approach's battle fought, the player (the defender) reads no time
    // for it and its contact's briefing none, no wait is kept, and the battle ashore comes at the next step with him defending, the clock
    // not moved; no message says a wait is up. A wait kept for it in a save from the build that made the enemy wait too is ignored. A
    // landing with no key (today's rules: the approach, the beach, the 4-hour hold) has no such wait either.
    public static void AKeyedLandingGoesAshoreAtOnceAfterItsApproach()
    {
        World w = EnemyOffAPort();
        Assert.True(!w.Sim.Invasions.WaitsAshore(w.Group) && w.Sim.Invasions.AshoreRules(w.Group), "a keyed landing fights ashore, with no wait");
        w.Sim.Invasions.Approaches();
        Engagement approach = w.State.PendingEngagement;
        Assert.True(approach?.Landing?.Approach == true && !approach.Landing.Ashore && approach.EnemyAttacks, "its approach's contact, the player defending");
        List<string> briefing = ContactBriefing.Of(w.Sim, approach).Sections.SelectMany(s => s.Lines).ToList();
        Assert.True(briefing.Any(l => l.Contains("must destroy every defender ashore")) && briefing.All(l => !l.Contains("hours after this battle")), string.Join(" | ", briefing));
        DateTime met = w.State.Now;
        w.Sim.Battles.Apply(PlanOf(w, approach), new HashSet<string>(), 1);
        string told = w.State.Reports.Last().Landing;
        Assert.True(told != null && told.StartsWith($"The enemy landing group still makes for {w.Port.name}") && !told.Contains("go ashore at") && !told.Contains("after this battle"), told);
        Assert.True(w.State.AshoreWaits.Count == 0 && w.Sim.Invasions.GoesAshoreAt(w.Group, w.Port) == null, "no wait kept");
        Assert.True(w.Sim.Invasions.InReach(w.Group, w.Port), "(still within 20 nm)");
        w.Sim.Invasions.Approaches();
        Engagement ashore = w.State.PendingEngagement;
        Assert.True(ashore?.Landing?.Ashore == true && ashore.EnemyAttacks && ashore.PlayerSideId == w.Player && w.State.Now == met, "at once: the battle ashore, the player defending");
        Assert.True(w.State.Messages.All(m => m.SideId != w.Player || !m.Text.Contains("go ashore at") && !m.Text.Contains("since its approach are up")), "no wait told");

        // (A save from the build that made the enemy wait too: its wait ignored, never told.)
        World kept = EnemyOffAPort();
        kept.Sim.Invasions.Approaches();
        Assert.True(kept.State.PendingEngagement?.Landing?.Approach == true, "its approach's contact");
        kept.State.PendingEngagement = null;
        kept.State.AshoreWaits[$"{kept.Group.Id}>{kept.Port.id}"] = new AshoreWait { At = kept.State.Now.AddHours(Invasions.InvadeHours) };
        Assert.True(kept.Sim.Invasions.GoesAshoreAt(kept.Group, kept.Port) == null, "(no wait shown for it)");
        kept.Sim.Invasions.Approaches();
        Assert.True(kept.State.PendingEngagement?.Landing?.Ashore == true, "a kept wait ignored: the battle ashore at once");
        Assert.True(kept.State.Messages.All(m => !m.Text.Contains("since its approach are up") && !m.Text.Contains("since the approach are up")), "never told");

        World old = EnemyOffAPort(keyed: false);
        old.Sim.Invasions.Approaches();
        Assert.True(old.State.PendingEngagement?.Landing?.Approach == true && old.State.AshoreWaits.Count == 0, "no key: no wait kept");
        old.Sim.Battles.Apply(PlanOf(old, old.State.PendingEngagement), new HashSet<string>(), 1);
        Assert.True(old.State.Reports.Last().Landing?.Contains("go ashore at") != true, old.State.Reports.Last().Landing);
        old.Sim.Invasions.Approaches();
        Assert.True(old.State.PendingEngagement?.Landing?.Beach == true && old.State.PendingEngagement.Landing.Ashore != true, "its beach contact at the next step, as before");
    }

    // (Rule 5: "the port falls only when every defender is destroyed") One defender left: not taken; every one destroyed: red's, and its task
    // ends taken, home with nothing counted against it.
    public static void HisPortFallsOnlyWhenEveryDefenderIsDestroyed()
    {
        // (One battalion on the field, destroyed with every defender but one troop: no fight ashore left to settle, the others aboard.)
        World w = EnemyOffAPort();
        string keep = null;
        WithFieldCap(w, 1, NextContact(w), p =>
        {
            keep = OneDefender(p);
            return p.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective && u.Tag != keep).Select(u => u.Tag).Concat(Landed(p));
        });
        Assert.True(w.State.OwnerOf(w.Port.id) == w.Player && w.Sim.Invasions.Battalions(w.Group) > 0, "one defender standing: still his, the landing still afloat with battalions");

        w = EnemyOffAPort();
        BattlePlan plan = PlanOf(w, NextContact(w));
        w.Sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective).Select(u => u.Tag)), 1);
        Assert.True(w.State.OwnerOf(w.Port.id) == Red, "every defender destroyed: taken");
        Assert.True(!w.Step() && w.Record.Outcome == EnemyLanding.Taken && w.Task.WarWillCounted && !w.RedAi.Rhythm.BeatenAt.ContainsKey(w.Group.Id)
                    && w.RedAi.TaskOf(w.Group.Id) is ReturnTask, $"taken, home, not beaten ({w.Record.Outcome})");
    }

    // (B3) Stalled with battalions left: not taken, not turned home; it goes in again after BeachContactHours; a battle that destroyed no
    // defender counted fruitless, one that did starts the count again.
    public static void AStalledEnemyLandingGoesInAgain()
    {
        // (Stalled for certain: one battalion on the field, destroyed, a defender with it; the others aboard.)
        World w = EnemyOffAPort();
        WithFieldCap(w, 1, NextContact(w), p => Landed(p).Append(OneDefender(p)));
        Assert.True(w.State.OwnerOf(w.Port.id) == w.Player && !w.Task.Homeward && w.Task.TurnedBackInBattle == null && w.Task.FruitlessBeaches == 0, "stalled, a defender down");
        Assert.True(w.Step() && w.RedAi.TaskOf(w.Group.Id) == w.Task && w.Record.Outcome == null, "it holds on");
        w.State.Now = w.State.Now.AddHours(Invasions.BeachContactHours + 0.1);
        w.State.PendingEngagement = null;
        w.Sim.Invasions.Approaches();
        Engagement again = w.State.PendingEngagement;
        Assert.True(again?.Landing?.Ashore == true, "in again");
        WithFieldCap(w, 1, again, Landed);
        Assert.True(w.Task.FruitlessBeaches == 1 && !w.Task.Homeward, $"no defender destroyed: fruitless ({w.Task.FruitlessBeaches})");
    }

    // (B3, B8) Thrown back (every vehicle of the landing destroyed ashore): beaten at its next step: -5 war will once, its record beaten, marked
    // beaten (RhythmState.BeatenAt) and sent home by a ReturnTask; it never regroups in a port near by; home, the cast may take it (no landing
    // task holds it), and his contact on it keeps it.
    public static void ABeatenEnemyLandingGoesHomeAndLeaves()
    {
        World w = EnemyOffAPort();
        BattlePlan plan = PlanOf(w, NextContact(w));
        w.Sim.Battles.Apply(plan, new HashSet<string>(plan.Units.Where(u => u.AshoreShipId != 0).Select(u => u.Tag)), 1);
        Assert.True(w.State.Reports.Last().Landing?.Contains("thrown back") == true && w.Task.TurnedBackInBattle != null, w.State.Reports.Last().Landing);
        int told = w.State.Messages.Count;
        Assert.True(!w.Step(), "the landing task over");
        Assert.True(w.RedAi.TaskOf(w.Group.Id) is ReturnTask && w.RedAi.Rhythm.BeatenAt.ContainsKey(w.Group.Id) && w.Task.WarWillCounted && w.Record.Outcome == EnemyLanding.Beaten,
                    $"home, beaten ({w.Record.Outcome}: {w.Record.Why})");
        Assert.True(w.State.Messages.Skip(told).All(m => !m.Text.Contains("regroups")), "never regroups");
        BaseDefinition home = w.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && w.State.OwnerOf(b.id) == Red);
        w.Group.Route.Clear();
        w.Group.PortId = home.id;
        w.Group.Position = w.State.Position(home);
        w.Group.InPortSince = w.State.Now;
        Assert.True(Rhythm.Resting(w.State, w.RedAi, w.Group), "home and beaten: it leaves without the Back wait");
        string refused = w.Sim.AI.Cast.RemoveRefusal(w.Group);
        Assert.True(refused == null || !refused.Contains("landing"), $"no landing task keeps it ({refused})");
    }

    // (B3) Its approach's sea battle lost (Rhythm.AfterBattleOrders, as Battles.Retreat calls it): beaten, home, marked.
    public static void ALostApproachBattleBeatsAKeyedLanding()
    {
        World w = EnemyOffAPort(nm: 40);
        Rhythm.AfterBattleOrders(w.State, Red, enemyLost: true, draw: false, new List<TaskForce>(), new List<TaskForce> { w.Group });
        Assert.True(!w.Step() && w.Record.Outcome == EnemyLanding.Beaten && w.RedAi.TaskOf(w.Group.Id) is ReturnTask && w.RedAi.Rhythm.BeatenAt.ContainsKey(w.Group.Id),
                    $"beaten at sea ({w.Record.Outcome})");
    }

    // (B3) Its battle ashore lost at sea by value but not ashore: never turned home nor moved by it (the fight ashore decides it).
    public static void TheBattlesVerdictAtSeaNeverTurnsAKeyedLandingHomeAshore()
    {
        World w = EnemyOffAPort();
        // (Two escorts with it, as a landing force sails.)
        string escort = w.State.TaskForces.Where(t => t.SideId == Red).SelectMany(t => t.Ships).Select(s => s.UnitIni)
            .First(u => Commander.RoleOf(w.State, w.Sim.Catalog, u) == Commander.ShipRole.Escort);
        for (int i = 0; i < 2; i++)
            w.Group.Ships.Add(new Hull { Id = w.State.NextShipId(), UnitIni = escort, Name = $"Escort {i}", Fuel = 1 });
        GeoPoint before = w.Group.Position;
        // (Its escorts sunk, its one battalion on the field destroyed, a defender down: it lost at sea by every measure; its other battalions
        // aboard.)
        BattlePlan plan = WithFieldCap(w, 1, NextContact(w), p => p.Units.Where(u => u.SideId == Red && u.Kind == BattleUnitKind.Ship && u.Hull != null && w.Sim.Invasions.LiftOf(u.Hull) == 0)
                                                                        .Select(u => u.Tag).Concat(Landed(p)).Append(OneDefender(p)));
        Assert.True(plan.Units.Count(u => u.SideId == Red && u.Kind == BattleUnitKind.Ship && u.Hull?.UnitIni == escort) == 2, "(its escorts in it)");
        Assert.True(w.State.Reports.Last().Player.Victory, "he won the battle");
        Assert.True(!w.Task.Homeward && w.Task.TurnedBackInBattle == null && !w.RedAi.Rhythm.BeatenAt.ContainsKey(w.Group.Id) && GeoPoint.DistanceNm(w.Group.Position, before) < 0.5,
                    $"not turned home, not moved ({GeoPoint.DistanceNm(w.Group.Position, before):0.0} nm)");
        Assert.True(w.Step() && w.RedAi.TaskOf(w.Group.Id) == w.Task, "it holds on for the next battle ashore");
    }

    // (B3) No battalion left aboard (its landing ships sunk): beaten.
    public static void AKeyedLandingWithNoBattalionsLeftIsBeaten()
    {
        World w = EnemyOffAPort(nm: 40);
        w.Group.Ships.RemoveAll(s => w.Sim.Invasions.LiftOf(s) > 0);
        Assert.True(!w.Step() && w.Record.Outcome == EnemyLanding.Beaten && w.Record.Why == "its battalions gone" && w.Task.WarWillCounted, $"beaten ({w.Record.Why})");
    }

    // (B3) Sunk whole: beaten.
    public static void AKeyedLandingSunkWholeIsBeaten()
    {
        World w = EnemyOffAPort(nm: 40);
        w.State.TaskForces.Remove(w.Group);
        Assert.True(!w.Step() && w.Record.Outcome == EnemyLanding.Beaten && w.Task.WarWillCounted, $"beaten ({w.Record.Outcome})");
    }

    // (B3, package I's limits) Off the port FruitlessBeachesMost battles ashore that destroyed nothing, or BeachMostHours there: beaten, the holder
    // told in the existing line.
    public static void AKeyedLandingGivesUpAfterThreeFruitlessBattlesOrADay()
    {
        foreach (bool day in new[] { false, true })
        {
            World w = EnemyOffAPort();
            Assert.True(w.Step() && w.Task.BeachSince != null, "off the port, holding");
            if (day)
                w.Task.BeachSince = w.State.Now.AddHours(-Invasions.BeachMostHours);
            else
                w.Task.FruitlessBeaches = Invasions.FruitlessBeachesMost;
            Assert.True(!w.Step() && w.Record.Outcome == EnemyLanding.Beaten && w.RedAi.TaskOf(w.Group.Id) is ReturnTask, $"{(day ? "a day" : "three fruitless")}: beaten");
            Assert.True(w.State.Messages.Any(m => m.SideId == w.Player && m.Text.Contains("turns away: our defences ashore held")), "the holder told");
        }
    }

    // (B1) A keyed landing short of the AI's six (one ship: 2 battalions) still goes in; the same group unkeyed is no landing (refused, no
    // battle ashore).
    public static void AShortEnemyLandingStillGoesIn()
    {
        World w = EnemyOffAPort();
        Hull keep = w.Group.Ships.First(s => w.Sim.Invasions.LiftOf(s) > 0);
        w.Group.Ships.RemoveAll(s => s != keep && w.Sim.Invasions.LiftOf(s) > 0);
        Assert.True(w.Sim.Invasions.Battalions(w.Group) < Invasions.AiBattalions && w.Sim.Invasions.Required(w.Group, w.Port) == 1
                    && w.Sim.Invasions.AssaultRefused(w.Group, w.Port, together: true) == null, "short, still open");
        Assert.True(NextContact(w)?.Landing?.Ashore == true, "it goes in");
    }

    public static void AnUnkeyedGroupWithOneBattalionIsNoLanding()
    {
        World w = EnemyOffAPort(keyed: false);
        Hull keep = w.Group.Ships.First(s => w.Sim.Invasions.LiftOf(s) > 0);
        w.Group.Ships.RemoveAll(s => s != keep && w.Sim.Invasions.LiftOf(s) > 0);
        Assert.True(!w.Sim.Invasions.AshoreRules(w.Group) && w.Sim.Invasions.AssaultRefused(w.Group, w.Port, together: true) != null, "refused: the AI's six");
        Engagement e = NextContact(w);
        Assert.True(e?.Landing?.Ashore != true, "no battle ashore");
    }

    // (B4) What he is told: the existing enemy line at the beach ("goes for our defences ashore ... can't fall while they stand"), never the
    // attacker's "is ours once"; after a stalled battle the report's line, the enemy group unnamed.
    public static void TheDefenderIsToldInTheExistingLines()
    {
        World w = EnemyOffAPort();
        int told = w.State.Messages.Count;
        Engagement e = NextContact(w);
        List<SideMessage> lines = w.State.Messages.Skip(told).Where(m => m.SideId == w.Player).ToList();
        Assert.True(lines.Any(m => m.Text.Contains("goes for our defences ashore") && m.Text.Contains("can't fall while they stand")), string.Join(" | ", lines.Select(m => m.Text)));
        Assert.True(lines.All(m => !m.Text.Contains("is ours once") && !m.Text.Contains(w.Group.Name)), "never the attacker's line, never its name");
        told = w.State.Messages.Count;
        WithFieldCap(w, 1, e, p => Landed(p).Append(OneDefender(p)));
        SideMessage after = w.State.Messages.Skip(told).FirstOrDefault(m => m.SideId == w.Player && m.Text.StartsWith($"The landing at {w.Port.name}"));
        Assert.True(after != null && after.Text.Contains("the enemy landing group") && !after.Text.Contains(w.Group.Name), after?.Text ?? "no line");
        Assert.True(w.State.Reports.Last().Landing == after.Text, "the report's line");
    }

    // (B4) The defender's briefing for the approach: "must destroy every defender ashore", never the hold; today's landing keeps the hold.
    public static void TheDefendersBriefingHasNoHold()
    {
        foreach (bool keyed in new[] { true, false })
        {
            World w = EnemyOffAPort(keyed: keyed, nm: 40);
            w.Sim.Invasions.Approaches();
            Engagement approach = w.State.PendingEngagement;
            Assert.True(approach?.Landing?.Approach == true, "the approach's contact");
            string text = ContactBriefing.Of(w.Sim, approach).Text();
            if (keyed)
                Assert.True(text.Contains("must destroy every defender ashore") && !text.Contains("hold within"), text);
            else
                Assert.True(text.Contains("hold within"), "today's: the hold");
        }
    }

    // ((Rework P7, package U, D2) The battle for his port: the game's main objective "Hold <port>: destroy the enemy's
    // troops ashore" on the landing's troops ashore, "<PORT> HELD" once they are destroyed, failed with "<PORT> LOST" once every defender ashore
    // is; written as the game's missions write theirs (the objective, its trigger, a second trigger with Action_ObjectivesFailed and its message,
    // each disabling the other).
    public static void TheDefenderHoldsHisPort()
    {
        World w = EnemyOffAPort();
        BattlePlan plan = PlanOf(w, NextContact(w));
        BattleObjective hold = plan.Objectives.SingleOrDefault(o => o.Key == "HoldPort");
        List<string> landed = Landed(plan).ToList(), defenders = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.Objective && u.SideId == w.Player).Select(u => u.Tag).ToList();
        string port = w.Port.name, upper = w.Port.name.ToUpperInvariant();
        Assert.True(hold != null && hold.Text == $"Hold {port}: destroy the enemy's troops ashore" && hold.Score == 100, $"the objective: {hold?.Text}");
        Assert.True(hold.UnitTags.Count == landed.Count && landed.All(hold.UnitTags.Contains) && hold.FailTags.Count == defenders.Count && defenders.All(hold.FailTags.Contains),
                    $"on the enemy's troops ashore ({hold.UnitTags.Count} of {landed.Count}), failed on his defenders ({hold.FailTags.Count} of {defenders.Count})");
        Assert.True(hold.Message == $"{upper} HELD|The enemy's troops ashore are destroyed: {port} stays ours as the battle ends.|Continue"
                    && hold.FailMessage == $"{upper} LOST|Every defender ashore is destroyed: {port} falls to the enemy as the battle ends.|Continue", $"{hold.Message} / {hold.FailMessage}");
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcm-tests", "hold-port");
        string ini = System.IO.File.ReadAllText(DynamicCampaignMod.Game.Battle.MissionWriter.Write(plan, "Hold", folder, new MissionWriterTests.Stores()));
        Assert.True(ini.Contains($"Objective_HoldPort=Hold {port}: destroy the enemy's troops ashore") && ini.Contains("HoldPort=100,0,,Main")
                    && ini.Contains($"Taskforce1ObjectiveHoldPortMessage={upper} HELD|") && ini.Contains($"Taskforce1ObjectiveHoldPortLostMessage={upper} LOST|"),
                    "the objective and both messages written");
        Assert.True(ini.Contains("Action_ObjectivesCompleted=HoldPort") && ini.Contains("Action_ObjectivesFailed=HoldPort") && ini.Contains("Action_Taskforce1_Message=Taskforce1ObjectiveHoldPortLostMessage"),
                    "its two triggers");
        int triggers = int.Parse(System.Text.RegularExpressions.Regex.Match(ini, @"NumberOfTriggers=(\d+)").Groups[1].Value);
        Assert.True(System.Text.RegularExpressions.Regex.Matches(ini, @"^\[Trigger\d+\]", System.Text.RegularExpressions.RegexOptions.Multiline).Count == triggers,
                    $"every trigger counted ({triggers})");
        Assert.True(plan.Objectives.All(o => o.Key != "TakePort"), "no Take objective for the defender");
        // (The last three defenders are given to an attacking player alone: nothing revealed here, either way.)
        Assert.True(plan.Objectives.All(o => o.RevealLast == 0) && !ini.Contains("Action_UnitRevealToTaskforce"), "no reveal in the defender's battle");
    }

    // ((Rework P7, package U, D2) The defender's briefing for the battle ashore: his garrison against the enemy's battalions ashore,
    // "<PORT> HOLDS WHILE ONE DEFENDER ASHORE STANDS", what the enemy has there, the MISSION "Hold <port>: ...", the plain assessment; the
    // deploy panel's foot line.)
    public static void TheDefendersBriefingSaysHold()
    {
        World w = EnemyOffAPort();
        Engagement e = NextContact(w);
        Assert.True(e?.Landing?.Ashore == true, "the battle ashore");
        string text = ContactBriefing.Of(w.Sim, e).Text(), port = w.Port.name;
        Assert.True(text.Contains("An enemy landing group is ") && text.Contains("ashore on the beach, against our ") && text.Contains("Command our troops like ships; they fight by themselves when not ordered.")
                    && text.Contains($"{port} holds while one defender ashore stands; auto-resolved, the fight ashore follows the battle at sea."), text);
        Assert.True(text.Contains($"Hold {port}: destroy the enemy's troops ashore or sink the assault ships.") && text.Contains($"Assessment: the enemy's aim is plainly to seize {port} and its harbour.")
                    && text.Contains("The enemy: "), text);
        Assert.True(!text.Contains("Defeat the enemy landing at") && !text.Contains("goes for our defences ashore"), "not the old lines");
        // (The paper has no "what the landing would take from us" line, Story.Stakes.)
        Assert.True(Story.Stakes(w.State, w.Port, w.State.PlayerSideId, new Voice("t", 1)) != null, "(a stake there to leave out)");
        Assert.True(!text.Contains($"If {port} falls, the enemy gains") && !text.Contains("Its loss would give the enemy") && !text.Contains($"Lose {port} and the enemy has"), text);
        Assert.True(ContactBriefing.HoldPortLine(w.State, e) == $"{port} can't fall while one defender ashore stands.", ContactBriefing.HoldPortLine(w.State, e));
    }

    // ((Rework P7, package U, D2) Today's landings (the openings', an older save's: unkeyed) keep their hold: no Hold objective, no new lines.)
    public static void TheOpeningsKeepTheHoldLine()
    {
        World w = EnemyOffAPort(keyed: false, nm: 40);
        w.Sim.Invasions.Approaches();
        Engagement approach = w.State.PendingEngagement;
        Assert.True(approach?.Landing?.Approach == true && approach.Landing.Ashore != true, "today's approach");
        string text = ContactBriefing.Of(w.Sim, approach).Text();
        Assert.True(text.Contains("hold within") && !text.Contains("holds while one defender ashore stands") && ContactBriefing.HoldPortLine(w.State, approach) == null, text);
        Assert.True(PlanOf(w, approach).Objectives.All(o => o.Key != "HoldPort"), "no Hold objective");
    }

    // (B0, B5) A defended battle ashore ends and is applied: his side's prompt isn't held by the enemy's troops ashore (only his own objective
    // units would hold it, and he has none), only by its ships near; auto-resolved, the ground exchange follows the naval one, seeded.
    public static void ADefendedBattleAshoreEndsAndApplies()
    {
        World w = EnemyOffAPort();
        BattlePlan plan = PlanOf(w, NextContact(w));
        GeoPoint port = w.State.Position(w.Port);
        var alive = plan.Units.ToDictionary(u => u.Tag, u => u.Kind == BattleUnitKind.Land ? u.Position : u.SideId == Red ? GeoPoint.Offset(port, 0, 300) : u.Position);
        Assert.True(BattleExit.EnemyGone(plan, alive, new HashSet<string>()), "its ships far off: over, its troops ashore don't hold it");
        alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        Assert.True(!BattleExit.EnemyGone(plan, alive, new HashSet<string>()), "its ships near: not over");
        string Settle()
        {
            World again = EnemyOffAPort();
            BattlePlan battle = PlanOf(again, NextContact(again));
            AutoResolve.Outcome naval = AutoResolve.Resolve(battle, again.Sim.Catalog, 5);
            again.Sim.Battles.Apply(battle, naval.Destroyed, naval.Hours, naval.Fired, autoResolved: true, damage: naval.Damage, airWingLost: naval.AirWingLost,
                                    wingUsed: naval.WingUsed, log: naval.Log);
            Assert.True(again.State.PendingEngagement == null && again.State.Reports.Last().Landing != null, "applied, the report says how it stands");
            return $"{again.State.OwnerOf(again.Port.id)} {battle.Engagement.Landing.GroundText} {again.Sim.Invasions.Battalions(again.Group)} {again.State.Reports.Last().Landing}";
        }
        string one = Settle(), two = Settle();
        Assert.True(one == two, $"the same: {one} / {two}");
        Console.WriteLine($"    auto-resolved: {one}");
    }

    // (Rule 11, as built) Career: a landing on a port of his side outside his command, no group of his in reach: not his battle, settled by
    // his side's commanders, the battle ashore applied.
    public static void AnAlliedPortsLandingIsSettledByHisCommanders()
    {
        World w = EnemyOffAPort();
        CampaignState state = w.State;
        Engagement e = NextContact(w);
        state.PendingEngagement = null;
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        TaskForce far = state.TaskForces.Where(t => t.SideId == w.Player && t.Convoy == null && state.Command.NodeOf(t.Id) != null)
            .OrderByDescending(t => GeoPoint.DistanceNm(t.Position, state.Position(w.Port))).First();
        Assert.True(Career.SetPlayerNode(state, state.Command.NodeOf(far.Id)) == null, "his post: a group far off");
        Assert.True(!Career.CommandsBase(state, w.Port.id), $"({w.Port.name} outside his command)");
        Assert.True(!CommandBattles.PlayersBattle(state, e) && !CommandBattles.JoinAsked(w.Sim, e), "not his, not asked");
        int reports = state.Reports.Count;
        // ((Package B) Every part required: settled, reported, the fight ashore applied.)
        string how = CommandBattles.Settle(w.Sim, e);
        Assert.True(how != null, "settled by his commanders");
        Assert.True(state.Reports.Count > reports, "reported");
        Assert.True(e.Landing.GroundText != null || state.Reports.Last().Landing != null, $"the battle ashore applied ({e.Landing.GroundText} / {state.Reports.Last().Landing})");
    }

    // ((Package B) A contact its commanders settle in the step (Career, a port outside his command, nothing of his in reach: the
    // real step, CampaignSim's "Contacts") never reached him, so it is not the first battle the fast-forward stops at (EnemyLandings.Unmet).
    public static void ABattleHisCommandersSettledIsNotTheFirstHeMeets()
    {
        World w = EnemyOffAPort(nm: 30);
        CampaignState state = w.State;
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        TaskForce far = state.TaskForces.Where(t => t.SideId == w.Player && t.Convoy == null && state.Command.NodeOf(t.Id) != null)
            .OrderByDescending(t => GeoPoint.DistanceNm(t.Position, state.Position(w.Port))).First();
        Assert.True(Career.SetPlayerNode(state, state.Command.NodeOf(far.Id)) == null && !Career.CommandsBase(state, w.Port.id), "(his post far off)");
        int settled = 0;
        w.Sim.CommanderSettled += (_, _) => settled++;
        for (int i = 0; i < 12 && settled == 0; i++)
        {
            TestWorld.Pass(w.Sim);
            w.Sim.Advance(state.Now.AddMinutes(10));
        }
        Assert.True(settled > 0, "a contact of the landing settled by his commanders");
        Assert.True(w.Record.FirstContactId == 0, $"not his first battle ({w.Record.FirstContactId})");
    }

    // (B2, old saves) Today's landing (no key) off a quiet port of his keeps the 4-hour clock (an older save's at sea, the openings); a keyed one
    // there has none; an older save's hold under way finishes as it began.
    public static void MultiplayerAnEnemyLandingSharesThePublicTimerWithoutTheAttackingGroup()
    {
        var old = EnemyOffAPort(keyed: false, quiet: true);
        Assert.True(old.Step() && old.Task.HoldSince.HasValue, "legacy landing is holding");
        var pair = new MultiplayerJointOrdersTests.Pair(old.Sim, NewSim());
        var key = Invasions.ApproachKey(old.Group.Id, old.Port.id);
        foreach (bool paused in new[] { false, true, false })
        {
            if (paused) old.State.HoldsPaused.Add(key);
            else old.State.HoldsPaused.Remove(key);
            pair.Sync();
            var observed = pair.Guest.Invasions.MapCountdowns().Single(h => h.Base == old.Port.id);
            Assert.True(observed.Since == old.Task.HoldSince && observed.Paused == paused && observed.Group == 0 &&
                !pair.Guest.State.HoldsPaused.Contains(key), "only the port and public countdown are visible");
        }
        old.Task.HoldSince = null;
        pair.Sync();
        Assert.True(!pair.Guest.Invasions.MapCountdowns().Any(h => h.Base == old.Port.id), "no obsolete landing");
    }

    public static void AnOlderSavesLandingAtSeaKeepsItsHold()
    {
        World old = EnemyOffAPort(keyed: false, quiet: true);
        Assert.True(old.Step() && old.Task.HoldSince != null && old.Sim.Invasions.StateOf(old.Group, old.Port, old.Task.HoldSince) is Invasions.HoldState.Running or Invasions.HoldState.Paused,
                    $"today's: its clock runs ({old.Sim.Invasions.StateOf(old.Group, old.Port, old.Task.HoldSince)})");
        World keyed = EnemyOffAPort(keyed: true, quiet: true);
        Assert.True(keyed.Step() && keyed.Task.HoldSince == null && keyed.Sim.Invasions.StateOf(keyed.Group, keyed.Port, null) == Invasions.HoldState.Ashore, "keyed: no clock, the battle ashore");
    }

    public static void AnOlderSavesEnemyHoldFinishesAsItBegan()
    {
        World old = EnemyOffAPort(keyed: false, quiet: true);
        old.Task.HoldSince = old.State.Now.AddHours(-Invasions.InvadeHours - 0.1);
        old.State.HoldsSeen[Invasions.ApproachKey(old.Group.Id, old.Port.id)] = old.State.Now;
        old.Step();
        Assert.True(old.State.OwnerOf(old.Port.id) == Red, "its hold ran out: taken, as before");
    }

    // (B6: all battalions fight on the field) A depot's 10 and more (16 aboard: a retry's 15 and more) all on the field; with the
    // cap lowered to 6, 6 battalions' vehicles there and the rest kept aboard at their strength. The battle's land units counted and said.
    public static void AllTheBattalionsFightOnTheField()
    {
        foreach (int battalions in new[] { 10, 16 })
        {
            World w = EnemyOffAPort(depot: true);
            Hull lift = w.Group.Ships.First(s => w.Sim.Invasions.LiftOf(s) > 0);
            w.Group.Ships.RemoveAll(s => s != lift && w.Sim.Invasions.LiftOf(s) > 0);
            while (w.Sim.Invasions.Battalions(w.Group) < battalions)
                w.Group.Ships.Add(new Hull { Id = w.State.NextShipId(), UnitIni = lift.UnitIni, Name = $"Lift {w.Group.Ships.Count}", Fuel = 1 });
            Assert.True(w.Sim.Invasions.Battalions(w.Group) == battalions, $"{battalions} aboard");
            BattlePlan plan = PlanOf(w, NextContact(w));
            int fielded = plan.Units.Count(u => u.AshoreShipId != 0), battalionsOn = plan.Units.Where(u => u.AshoreShipId != 0).Select(u => (u.AshoreShipId, u.AshoreBattalion)).Distinct().Count();
            int land = plan.Units.Count(u => u.Kind == BattleUnitKind.Land);
            Assert.True(battalionsOn == battalions && plan.LandUnitsLeftOut.All(l => !l.Contains("landing force")), $"all {battalions} on the field ({battalionsOn}; left out: {string.Join(", ", plan.LandUnitsLeftOut)})");
            Console.WriteLine($"    {battalions} battalions at {w.Port.name}: {fielded} landing vehicles, {land} land units in the battle");
        }
        // (The cap at 6: 6 on the field, the rest aboard; those 6 lost, the rest still aboard whole, to go in at the next battle.)
        World capped = EnemyOffAPort(depot: true);
        int aboard = capped.Sim.Invasions.Battalions(capped.Group);
        Assert.True(aboard > 6, $"(more than 6 aboard: {aboard})");
        int on = 0;
        WithFieldCap(capped, 6, NextContact(capped), p =>
        {
            on = p.Units.Where(u => u.AshoreShipId != 0).Select(u => (u.AshoreShipId, u.AshoreBattalion)).Distinct().Count();
            return Landed(p);
        });
        Assert.True(on == 6, $"the cap at 6: 6 on the field ({on})");
        Assert.True(capped.Sim.Invasions.Battalions(capped.Group) == aboard - 6 && !capped.Task.Homeward, $"the rest aboard at their strength ({capped.Sim.Invasions.Battalions(capped.Group)} of {aboard})");
    }

    // (B7: it always stops) With every stop off, the fast-forward stops at the keyed landing's first battle for his port, in
    // the existing line; its second contact follows his stops (here none: settled).
    public static void TheFastForwardAlwaysStopsAtTheFirstBattleForHisPort()
    {
        World w = EnemyOffAPort(nm: 30);
        var none = new FastForwardStops { ImportantBattle = false, Admiralty = false };
        FastForward run = FastForward.Start(w.Sim, none, FastForwardTarget.Date, w.State.Now.AddHours(1), 0, out string refused);
        Assert.True(run != null, $"started ({refused})");
        run.Run(0, null, 600);
        // ((Package B) Its reason the battle's own (BattleImportance.Why), never "an enemy landing force" unidentified.)
        Assert.True(w.State.PendingEngagement != null, $"a contact waits ({run.Record.Stop}: {run.Record.StopText})");
        string reason = BattleImportance.Why(BattleImportance.Of(w.Sim, w.State.PendingEngagement));
        Assert.True(!run.Running && run.Record.Stop == FastForwardStop.ImportantBattle && run.Record.StopText.Contains("an important battle")
                    && (string.IsNullOrEmpty(reason) ? run.Record.StopText.EndsWith("an important battle.") : run.Record.StopText.Contains($"({reason})"))
                    && w.State.PendingEngagement?.Landing?.TaskForceId == w.Group.Id, $"stopped ({run.Record.Stop}: {run.Record.StopText})");
        Assert.True(w.Record.FirstContactId == w.State.PendingEngagement.Id, "its first contact kept");
        w.State.PendingEngagement = null;
        w.Group.Position = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(w.State.Position(w.Port), k * 10, 8)).First(p => w.Sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM));
        w.Group.Route.Clear();
        run = FastForward.Start(w.Sim, none, FastForwardTarget.Date, w.State.Now.AddHours(1), 0, out refused);
        Assert.True(run != null, $"started again ({refused})");
        run.Run(0, null, 600);
        Assert.True(run.Record.Contacts.Count > 0 && run.Record.Stop != FastForwardStop.ImportantBattle, $"the second settled by his stops ({run.Record.Stop}: {run.Record.StopText})");
    }

    // --- Package B --------------------------------------------------------------------------------------------------

    // The side's plan (CampaignAI.Update, its plan due now: Commander.Plan before the tasks run), as the game runs it.
    private static void PlanNow(World w)
    {
        w.RedAi.NextPlan = w.State.Now;
        w.Sim.AI.Update();
    }

    // Sunk whole in a step where its side's plan comes first: the plan's dead-task sweep drops its task before it runs, and settles it beaten
    // (never left open for ever).
    public static void AKeyedLandingSunkWholeBeforeAPlanIsBeaten()
    {
        World w = EnemyOffAPort(nm: 40);
        w.State.TaskForces.Remove(w.Group);
        PlanNow(w);
        Assert.True(w.RedAi.Tasks.All(t => t != w.Task) && w.Record.Outcome == EnemyLanding.Beaten && w.Record.Why == "sunk whole" && w.Task.WarWillCounted,
                    $"beaten ({w.Record.Outcome}: {w.Record.Why})");
    }

    // Off a port of his outside its navy's home waters, its side taken over (the hold of CommanderHomeWaters runs): never turned home by the
    // hold, its task and record kept.
    public static void TheHomeWatersHoldNeverTurnsAKeyedLandingHome()
    {
        World w = EnemyOffAPort(nm: 40);
        Commander commander = w.Sim.AI.Commander;
        // (A navy held to its waters: a Chinese landing, as one made in a Chinese port flies China's flag.)
        w.Group.Nation = "China";
        foreach (Hull ship in w.Group.Ships)
            ship.Nation = "China";
        string navy = commander.HeldNavy(w.RedAi, w.Group);
        Assert.True(navy != null, "(its navy held to its home waters)");
        // (Moved to open water off a port of his its navy may not go to.)
        GeoPoint? beyond = w.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && w.State.OwnerOf(b.id) == w.Player)
            .SelectMany(b => Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(w.State.Position(b), k * 10, 40)))
            .Where(p => w.Sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && !commander.MayGo(w.RedAi, w.Group, p)).Select(p => (GeoPoint?)p).FirstOrDefault();
        Assert.True(beyond != null, $"(a place beyond {navy}'s waters)");
        w.Group.Position = beyond.Value;
        w.Group.Route.Clear();
        int held = commander.HeldToHome;
        PlanNow(w);
        Assert.True(w.RedAi.TaskOf(w.Group.Id) == w.Task && w.Record.Outcome == null && !w.Task.Homeward, $"kept ({w.RedAi.TaskOf(w.Group.Id)?.GetType().Name}, {w.Record.Outcome}: {w.Record.Why})");
        Assert.True(commander.HeldToHome == held, "the hold left it be");
    }

    // A made landing whose keyed task was taken away by any other order: settled called off at the end of the plan (EnemyLandings.SettleOrphans).
    public static void AKeyedLandingWhoseTaskIsGoneIsSettled()
    {
        World w = EnemyOffAPort(nm: 40);
        w.RedAi.Tasks.Remove(w.Task);
        w.RedAi.Tasks.Add(new ReturnTask { Id = w.State.NextId(), MoverId = w.Group.Id, Since = w.State.Now });
        PlanNow(w);
        Assert.True(w.Record.Outcome == EnemyLanding.CalledOff && w.Record.Why == "its landing order taken away", $"settled ({w.Record.Outcome}: {w.Record.Why})");
    }

    // In its own battle ashore the battle AI's turn-back never marks it (Battles.TurnBack); in its approach's sea battle it does.
    public static void TheBattleAIsTurnBackNeverMarksAKeyedLandingAshore()
    {
        World w = EnemyOffAPort();
        BattlePlan ashore = PlanOf(w, NextContact(w));
        Assert.True(ashore.Engagement.Landing?.Ashore == true, "(its battle ashore)");
        int id = ashore.Units.First(u => u.TaskForce == w.Group).GroupId;
        w.Sim.Battles.TurnBack(ashore, new Dictionary<int, string> { [id] = "half its landing ships lost" });
        Assert.True(w.Task.TurnedBackInBattle == null, $"not marked ashore ({w.Task.TurnedBackInBattle})");
        World sea = EnemyOffAPort(nm: 40);
        sea.Sim.Invasions.Approaches();
        BattlePlan approach = PlanOf(sea, sea.State.PendingEngagement);
        Assert.True(approach.Engagement.Landing?.Approach == true && approach.Engagement.Landing.Ashore == false, "(its approach)");
        sea.Sim.Battles.TurnBack(approach, new Dictionary<int, string> { [approach.Units.First(u => u.TaskForce == sea.Group).GroupId] = "half its landing ships lost" });
        Assert.True(sea.Task.TurnedBackInBattle != null, "marked at sea");
    }

    // Out of reach of its port, its count of fruitless battles ashore starts again with its time off the port.
    public static void AKeyedLandingOutOfReachForgetsItsFruitlessBattles()
    {
        World w = EnemyOffAPort(nm: 40);
        w.Task.FruitlessBeaches = Invasions.FruitlessBeachesMost - 1;
        w.Task.BeachSince = w.State.Now.AddHours(-1);
        Assert.True(w.Step() && w.Task.BeachSince == null && w.Task.FruitlessBeaches == 0, $"forgotten ({w.Task.FruitlessBeaches})");
    }

    // (Easy 9 in 10, Normal 3 in 4, Hard 1 in 2) The warned roll over many seeded decisions: near its odds at each difficulty, and the
    // same again from the same seeds (a reload replays it).
    public static void TheWarnedRollKeepsItsOddsAndReplays()
    {
        World w = EnemyOffAPort();
        const int n = 2000;
        foreach (var (difficulty, odds) in new[] { (Difficulty.Easy, 0.9), (Difficulty.Normal, 0.75), (Difficulty.Hard, 0.5) })
        {
            w.State.Difficulty = difficulty;
            Assert.True(Math.Abs(Rhythm.Of(w.State).Warned - odds) < 1e-9, $"{difficulty}: the pace's {Rhythm.Of(w.State).Warned}");
            w.RedAi.Landings.Clear();
            List<bool> first = Enumerable.Range(0, n).Select(_ => EnemyLandings.Decide(w.State, w.RedAi, w.Port).Warned).ToList();
            w.RedAi.Landings.Clear();
            List<bool> again = Enumerable.Range(0, n).Select(_ => EnemyLandings.Decide(w.State, w.RedAi, w.Port).Warned).ToList();
            double rate = first.Count(x => x) / (double)n;
            Assert.True(Math.Abs(rate - odds) < 0.04, $"{difficulty}: {rate:P1} warned, {odds:P0} wanted");
            Assert.True(first.SequenceEqual(again), $"{difficulty}: replayed the same");
            Console.WriteLine($"    {difficulty}: {rate:P1} warned of {n}");
        }
    }

    // A keyed landing stopped off a coast of his never lands there by H's coast rule (FrontOutcomes.UpdateLandings): it goes for its port.
    public static void AKeyedLandingNeverLandsOnACoastByStopping()
    {
        World w = EnemyOffAPort(nm: 8);
        int battalions = w.Sim.Invasions.Battalions(w.Group);
        w.Sim.FrontOutcomes.Update();
        w.State.Now = w.State.Now.AddHours(Invasions.InvadeHours + 1);
        w.Sim.FrontOutcomes.Update();
        Assert.True(w.State.Fronts.LandingHolds.Count == 0 && w.Sim.Invasions.Battalions(w.Group) == battalions, $"no coast landing ({w.State.Fronts.LandingHolds.Count}, {w.Sim.Invasions.Battalions(w.Group)} of {battalions})");
    }

    // (Saves) The record and the key cross a save; an older save (neither written) loads with none.
    public static void AKeyedLandingCrossesASave()
    {
        World w = EnemyOffAPort();
        w.Record.FirstContactId = 77;
        var header = new CampaignSave.Header { CampaignId = w.State.Definition.Id, CampaignName = w.State.Definition.name, Name = "p6b" };
        string json = CampaignSave.Write(w.State, header);
        CampaignState loaded = CampaignSave.Read(json, w.State.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        SideAiState red = loaded.AiSides[Red];
        EnemyLanding record = red.Landings.Single();
        Assert.True(record.Key == w.Record.Key && record.TargetId == w.Port.id && record.Battalions == w.Record.Battalions && record.FirstContactId == 77 && record.GroupId == w.Group.Id,
                    "its record");
        Assert.True(red.TaskOf(w.Group.Id) is InvasionTask { EnemyLandingKey: string key } && key == w.Record.Key, "its key");
        string older = json.Replace($",\"EnemyLandingKey\":\"{w.Record.Key}\"", "");
        int at = older.IndexOf("\"Landings\":[", StringComparison.Ordinal);
        Assert.True(at > 0 && older.Contains("EnemyLandingKey") == false, "(the key gone, as in an older save)");
        int end = older.IndexOf("]", older.IndexOf("}]", at, StringComparison.Ordinal), StringComparison.Ordinal);
        older = older.Remove(at, end - at + 1).Replace(",,", ",").Replace("{,", "{").Replace(",}", "}");
        CampaignState old = CampaignSave.Read(older, w.State.Definition, out _, out refused);
        Assert.True(old != null && old.AiSides[Red].Landings.Count == 0 && old.AiSides[Red].TaskOf(w.Group.Id) is InvasionTask { EnemyLandingKey: null }, $"an older save: none ({refused})");
    }
}

// (Rework P6, B9) F7's "Enemy landing on the selected base" (Sim/ExerciseControl.GameMaster.EnemyLandingOn) on East Asia 1985 as the mod ships it, red
// taken over: a keyed big landing decided and made whole in a port of red's that passes the cast's test, sailing now; refused with the reason.
internal static class EnemyLandingExerciseTests
{
    private const string Red = "red", Blue = "blue";

    public static void TheF7RowLandsOnTheSelectedBase()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        BaseDefinition sasebo = state.Base("sasebo");
        int groups = state.TaskForces.Count;
        string said = ExerciseControl.EnemyLandingOn(state, sim.AI, sasebo, warned: true, force: false);
        TaskForce force = state.TaskForces.Last();
        EnemyLanding landing = red.Landings.Single();
        BaseDefinition port = state.Base(landing.PortId);
        // ((Rework P7, package G: rewritten to the new rule, the force sails 4 hours after it is made) Said in the log's words.)
        Assert.True(state.TaskForces.Count == groups + 1 && said == $"warned · 6 battalions, {landing.Escorts} escorts made at {port.name}, sails {TimeText.At(landing.SailAt, state.Now)}", said);
        Assert.True(force.SideId == Red && !force.AtSea && force.PortId == port.id && force.Ships.All(s => s.CastAdded), $"made whole in port at {port.name}");
        Assert.True(sim.Invasions.Battalions(force) == EnemyLandings.BigBattalions(state, sasebo) && landing.Battalions == 6, $"twice his garrison: {sim.Invasions.Battalions(force)}");
        int escorts = force.Ships.Count(s => sim.Invasions.LiftOf(s) == 0);
        Assert.True(escorts == landing.Escorts && escorts >= Commander.EscortLeast && escorts <= Commander.EscortMost, $"escorts by the defence: {escorts}");
        Assert.True(red.TaskOf(force.Id) is InvasionTask { EnemyLandingKey: string key, BaseId: "sasebo" } && key == landing.Key && landing.Warned, "keyed, warned kept");
        Assert.True(state.TaskForces.Where(t => t.SideId == Blue && t.AtSea).All(t => GeoPoint.DistanceNm(t.Position, state.Position(port)) >= Cast.ArriveClearNm), "300 nm from his groups");
        Assert.True(sim.Invasions.AshoreRules(force), "package I's rules for it");
    }

    public static void TheF7RowSaysWhyWhenRefused()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        SideAiState red = sim.AI.Memory(Red);
        Assert.True(ExerciseControl.EnemyLandingOn(state, sim.AI, state.Base("vladivostok"), true, false).StartsWith("Select a port"), "an enemy base: refused");
        Assert.True(ExerciseControl.EnemyLandingOn(state, sim.AI, null, true, false).StartsWith("Select a port"), "nothing selected");
        red.TakenOver = false;
        Assert.True(ExerciseControl.EnemyLandingOn(state, sim.AI, state.Base("sasebo"), true, false).Contains("not taken over"), "before the takeover");
        red.TakenOver = true;
        // His group off the nearest port of red's (its ports in order, PortsTried): that port refused, another taken or none; the untested row
        // takes the nearest, what the test said told.
        BaseDefinition sasebo = state.Base("sasebo");
        ExerciseControl.EnemyLandingOn(state, sim.AI, sasebo, false, true);
        BaseDefinition nearest = state.Base(red.Landings.Last().PortsTried[0]);
        TaskForce desron = GameMasterWorlds.AtSea(sim, "DESRON 15", GameMasterWorlds.OpenWater(sim, state.Position(nearest), 120));
        int kept = red.Landings.Count;
        string said = ExerciseControl.EnemyLandingOn(state, sim.AI, sasebo, false, false);
        // (Made at the next port of the list that passes: Shanghai refused, the force made elsewhere.)
        Assert.True(red.Landings.Count == kept + 1 && red.Landings.Last().PortId != nearest.id && red.Landings.Last().PortsTried[0] == nearest.id && !said.Contains($"made at {nearest.name}"),
                    $"not from {nearest.name}: {said}");
        said = ExerciseControl.EnemyLandingOn(state, sim.AI, sasebo, false, true);
        Assert.True(red.Landings.Last().PortId == nearest.id && said.Contains("placed past the test") && said.Contains(nearest.name), $"forced: {said}");
        GameMasterWorlds.Home(sim, desron);
        // No port of red's in reach of Sasebo (every port and naval base of red's but its airfields handed to blue: none in East Asia is out of
        // reach of all of red's ports as it starts): refused, nothing kept.
        foreach (BaseDefinition b in state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == Red).ToList())
            state.BaseOwner[b.id] = Blue;
        Assert.True(EnemyLandings.Ports(state, sim.Orders.Nav, Red, sasebo, 18).Count == 0, "(no port of red's left)");
        kept = red.Landings.Count;
        said = ExerciseControl.EnemyLandingOn(state, sim.AI, sasebo, false, false);
        Assert.True(said.StartsWith("No enemy landing on Sasebo") && said.Contains("days' sailing") && red.Landings.Count == kept, said);
    }

    // ((Rework P7, package G: the force is made in its port and sails 4 hours later) F7's landing, warned: its force made in
    // port, sailing 4 h on (the record's, the task's hold), and the landing warning at the next report hour while it is still in port; unwarned:
    // no warning at its making nor when it sails (far out), so a test can try both.
    public static void F7ForcesAnEnemyLandingWarnedOrNot()
    {
        foreach (bool warned in new[] { true, false })
        {
            CampaignSim sim = GameMasterWorlds.EastAsia();
            CampaignState state = sim.State;
            state.IntelReports ??= new ReportBook();
            SideAiState red = sim.AI.Memory(Red);
            DateTime made = state.Now;
            string said = ExerciseControl.EnemyLandingOn(state, sim.AI, state.Base("sasebo"), warned, force: true);
            EnemyLanding landing = red.Landings.Single();
            TaskForce force = state.TaskForces.First(t => t.Id == landing.GroupId);
            Assert.True(landing.CreateAt == made && landing.SailAt == made.AddHours(EnemyLandings.CreateAheadHours) && red.TaskOf(force.Id) is InvasionTask { NotBefore: DateTime hold }
                        && hold == landing.SailAt && !force.AtSea && said.StartsWith(warned ? "warned · " : "unwarned · "), $"made now, sails 4 h on: {said}");
            state.IntelReports.NextTick = default;
            sim.GradedReports.Update();
            List<IntelReport> told = state.IntelReports.Of(Blue).Reports.Where(r => r.Warning == WarningKind.Landing).ToList();
            if (warned)
                Assert.True(told.Count == 1 && told[0].LandingKey == landing.Key && told[0].LandingStage == 2 && told[0].At < landing.SailAt && told[0].Text.Contains("landing warning"),
                            $"warned: at its making ready ({string.Join(" | ", told.Select(r => r.Text))})");
            else
            {
                state.Now = landing.SailAt;
                state.IntelReports.NextTick = default;
                sim.GradedReports.Update();
                told = state.IntelReports.Of(Blue).Reports.Where(r => r.Warning == WarningKind.Landing).ToList();
                Assert.True(told.Count == 0, $"unwarned: nothing before 12 h out ({string.Join(" | ", told.Select(r => r.Text))})");
            }
        }
    }

    // ((Rework P7, package G) The readout's warnings: each open landing with its port, sailing time and roll, what was told of it or is held back,
    // the warnings of the last 24 h, the peak's warning; with the fog off none; reading makes nothing.
    public static void TheReadoutListsLandingsAndWarnings()
    {
        CampaignSim sim = GameMasterWorlds.EastAsia();
        CampaignState state = sim.State;
        state.IntelReports ??= new ReportBook();
        SideAiState red = sim.AI.Memory(Red);
        ExerciseControl.EnemyLandingOn(state, sim.AI, state.Base("sasebo"), warned: true, force: true);
        EnemyLanding warned = red.Landings.Single();
        string text = ExerciseControl.GameMasterReadout(state, sim.AI);
        Assert.True(text.Contains($"Landing {warned.Key} (Big) on Sasebo: made at {state.Base(warned.PortId).name}, sails {TimeText.At(warned.SailAt, state.Now)}, warned; its warning due")
                    && text.Contains("Warnings in the last 24 h: 0."), $"before the report hour:\n{text}");
        int sides = state.IntelReports.Sides.Count;
        state.IntelReports.NextTick = default;
        sim.GradedReports.Update();
        IntelReport report = state.IntelReports.Of(Blue).Reports.Single(r => r.Warning == WarningKind.Landing);
        text = ExerciseControl.GameMasterReadout(state, sim.AI);
        Assert.True(text.Contains($"warned; its warning made {TimeText.At(report.At, state.Now)}, {report.Grade}") && text.Contains("Warnings in the last 24 h: 1 (0 peak, 1 landing;")
                    && text.Contains(report.Text), $"its warning:\n{text}");
        warned.Outcome = EnemyLanding.CalledOff;
        ExerciseControl.EnemyLandingOn(state, sim.AI, state.Base("sasebo"), warned: false, force: true);
        EnemyLanding unwarned = red.Landings.Last();
        red.Rhythm.Peak = new Peak { Due = state.Now.AddDays(1), PlannedAt = state.Now, Region = Rhythm.RegionKey(state, state.Position(state.Base("sasebo"))), Factor = 2, Warned = false, Why = "test" };
        sides = state.IntelReports.Sides.Count;
        text = ExerciseControl.GameMasterReadout(state, sim.AI);
        Assert.True(text.Contains($"Landing {unwarned.Key} (Big) on Sasebo") && text.Contains("unwarned; held back: nothing until it is within 12 h of its target")
                    && !text.Contains($"Landing {warned.Key} ") && text.Contains("The peak's warning: held back (unwarned)."), $"held back:\n{text}");
        Assert.True(state.IntelReports.Sides.Count == sides, "reading makes nothing");
        state.Definition.fogOfWar = false;
        text = ExerciseControl.GameMasterReadout(state, sim.AI);
        Assert.True(text.Contains("Fog off: no reports") && !text.Contains("Warnings in the last 24 h"), $"fog off:\n{text}");
    }

    // ((Package B: "twice your garrison" never quietly exceeded) Every navy of every campaign's game master sides with lift (the
    // classes a landing may draw at home: EnemyLandings.LiftClass, one class for the force) lifts 4, 6 and 10 battalions exactly; and F7's landing
    // on a depot of his carries 10.
    public static void EveryNavyLiftsTwiceTheGarrisonExactly()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" })
        {
            CampaignSim sim = GameMasterWorlds.Start(id);
            CampaignState state = sim.State;
            var lift = state.Definition.ground.lift;
            foreach (SideDefinition side in state.Definition.sides)
            {
                List<string> classes = state.Definition.catalogue.Where(e => e.side == side.id && !e.aircraft && !e.ground && lift.ContainsKey(e.unit) && sim.Catalog.Ship(e.unit) != null)
                    .Select(e => e.unit).Distinct().ToList();
                foreach (List<string> navy in classes.GroupBy(u => sim.AI.Cast.Home.NationOfClass(side.id, u)).Select(g => g.ToList()).Append(classes).Where(c => c.Count > 0))
                    foreach (int battalions in new[] { 4, 6, 10 })
                    {
                        string pick = EnemyLandings.LiftClass(navy, battalions, u => lift[u]);
                        int carried = EnemyLandings.ShipsFor(battalions, lift[pick]) * lift[pick];
                        Assert.True(carried == battalions, $"{id} {side.id} [{string.Join(", ", navy)}]: {battalions} wanted, {carried} carried by {pick}");
                    }
            }
        }
        // (His own depots, Pearl Harbor and Sydney, are beyond 9 days' sailing of red's ports: Sasebo made one of his for the test.)
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", "blue", d => d.Base("sasebo").depot = true);
        SideAiState memory = east.AI.Memory(Red);
        memory.TakenOver = true;
        memory.TakeoverAt = east.State.Now;
        memory.TakeoverStrength = east.AI.Cast.SideStrength(Red);
        foreach (TaskForce t in east.State.TaskForces.Where(t => t.SideId == Blue && t.AtSea).ToList())
            GameMasterWorlds.Home(east, t);
        BaseDefinition depot = east.State.Base("sasebo");
        Assert.True(east.State.IsDepot(depot) && EnemyLandings.BigBattalions(east.State, depot) == 10, "(Sasebo a depot of his: 10)");
        string said = ExerciseControl.EnemyLandingOn(east.State, east.AI, depot, false, true);
        Assert.True(east.AI.Memory(Red).Landings.Count == 1, $"made: {said}");
        EnemyLanding landing = east.AI.Memory(Red).Landings.Single();
        Assert.True(landing.Battalions == 10 && east.Invasions.Battalions(east.State.TaskForces.First(t => t.Id == landing.GroupId)) == 10, $"a depot: 10 ({said})");
    }
}
