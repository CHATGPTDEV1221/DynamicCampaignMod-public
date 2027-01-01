using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using Pair = MultiplayerJointOrdersTests.Pair;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5: the game spawns divisions and moves them around, as in HoI4) Every reinforcement schedule
// spawns at home whatever its front's state, and its divisions travel to where they are needed: by land if they can, else by sea aboard a
// troop convoy that can be sunk (Sim/Fronts/LandBattle.Travel.cs). Hold the Gap: the Soviet Second Echelon overland, the US REFORGER from
// America, NATO's divisions between fronts the sea parts.
internal static class SeaLiftTests
{
    private const string Gap = "atlantic_1972_hold_the_gap", Reforger = "US REFORGER", Echelon = "Soviet Second Echelon";

    // Hold the Gap, `player` played, the land war stepped an hour.
    private static CampaignSim Start(string player = "blue")
    {
        CampaignDefinition definition = LandFrontTests.Definition(Gap);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true, PlayerSideId = player });
        CampaignSim sim = LandOutcomeTests.Load(state, Gap).Sim;
        sim.Weather.Sample = (p, utc) => default;
        Hours(sim, 1);
        return sim;
    }

    // The Central Front all `winner`'s: the loser's divisions there gone; the land war stepped an hour.
    private static CampaignSim CentralFront(string winner, string player = "blue")
    {
        CampaignSim sim = Start(player);
        LandFronts land = sim.Fronts;
        foreach (LandCell cell in land.CellsOf("central_front").ToList())
            land.SetOwner(cell, winner);
        sim.State.Fronts.Divisions.RemoveAll(d => d.SideId != winner && land.FrontOf(land.Map.Cell(d.CellId)) == "central_front");
        Hours(sim, 1);
        return sim;
    }

    // The land war stepped `hours` game hours (the divisions at sea with each: LandFronts.Stepped, AI/TroopConvoys.RunUnrun).
    private static void Hours(CampaignSim sim, int hours)
    {
        sim.Fronts.Update();
        for (int i = 0; i < hours; i++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.Fronts.Update();
        }
    }

    // ((Fix: no pool; divisions are made at a standard rate and sent)
    // The schedules went: what was the REFORGER's or the Second Echelon's is now a standard division of their side and nation
    // (LandBattle.Production.cs), made due at the next hour; the divisions it makes known from the order of battle by their names.)
    private static (string Side, string Nation) Maker(string name) =>
        name == Echelon ? ("red", "Soviet") : ("blue", "US");

    // The side's next standard division due at the next hour, of that nation.
    private static void Due(CampaignSim sim, string name)
    {
        var (side, nation) = Maker(name);
        ProductionTests.Due(sim.State, sim.Fronts.Battle, side, nation);
    }

    // A standard division of that side and nation: not one of the campaign's order of battle, no territorial, no REFORGER wave's.
    private static bool Made(CampaignSim sim, DivisionState d, string name)
    {
        var (side, nation) = Maker(name);
        var oob = new HashSet<string>(sim.State.Definition.Regions.SelectMany(r => r.divisions).Concat(sim.State.Definition.landWar.divisions).Select(x => x.name));
        return d.SideId == side && d.Nation == nation && !d.Territorial && !oob.Contains(d.Name) && !d.Name.StartsWith(Reforger);
    }

    private static List<DivisionState> Of(CampaignSim sim, string name) =>
        sim.State.Fronts.Divisions.Concat(sim.State.Fronts.Voyages.Select(v => v.Division)).Where(d => Made(sim, d, name)).ToList();

    private static DivisionVoyage Voyage(CampaignSim sim, string name) => sim.State.Fronts.Voyages.FirstOrDefault(v => Made(sim, v.Division, name));

    private static TaskForce ConvoyOf(CampaignSim sim, DivisionVoyage v) => sim.State.TaskForces.FirstOrDefault(t => t.Id == v.GroupId);

    // Hour by hour (a day at most) until a division of `name` is at sea in its convoy (marching to its port first, as it may).
    private static DivisionVoyage AtSea(CampaignSim sim, string name)
    {
        for (int h = 0; h < 24 && !(Voyage(sim, name) is DivisionVoyage v && v.GroupId != 0); h++)
            Hours(sim, 1);
        return Voyage(sim, name);
    }

    // The convoy put into its port: the arrival as Supply finds it.
    private static void ArriveAt(CampaignSim sim, TaskForce convoy, string port)
    {
        convoy.Route.Clear();
        convoy.PortId = port;
        convoy.Position = sim.State.Position(sim.State.Base(port));
        convoy.InPortSince = sim.State.Now;
        sim.Supply.Update();
    }

    private static string FrontOf(CampaignSim sim, DivisionState d) => sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.CellId));

    private static string Theatre(CampaignSim sim, DivisionState d) => sim.Fronts.Map.Cell(d.CellId) is LandCell c ? sim.Fronts.Battle.TheatreAt(c.Index)?.Key.Id : null;

    // The Central Front's region lost by the Pact (all NATO's): the Second Echelon goes on spawning, on its nation's home ground nearest the
    // front it is for (the Pact's most important one now: the fighting on its border goes on), and marches there over the Pact's own ground:
    // in that front's theatre within a day.
    public static void AnOverlandScheduleSpawnsAtHomeAndMarchesToAnotherFront()
    {
        CampaignSim sim = CentralFront("blue");
        Due(sim, Echelon);
        Hours(sim, 1);
        DivisionState d = Of(sim, Echelon).FirstOrDefault();
        string target = sim.Fronts.Battle.BestTheatre("red")?.Key.Id;
        Console.WriteLine($"    spawned: {d} in {(d == null ? "" : FrontOf(sim, d))} (country {sim.Fronts.Map.Cell(d?.CellId)?.Country}), for {target}; marching to {d?.MarchTo}");
        Assert.True(d != null && sim.State.Fronts.Divisions.Contains(d) && sim.Fronts.OwnerOf(sim.Fronts.Map.Cell(d.CellId)) == "red" && target != null && Theatre(sim, d) != target,
                    $"spawned at home, the front lost ({d}, for {target})");
        for (int h = 0; h < 24 && Theatre(sim, d) != target && sim.State.Fronts.Divisions.Contains(d); h++)
            Hours(sim, 1);
        Console.WriteLine($"    a day on: {d} in {FrontOf(sim, d)} (theatre {Theatre(sim, d)})");
        Assert.True(Theatre(sim, d) == target, $"over land to {target} ({Theatre(sim, d)})");
    }

    // The Central Front lost by NATO: the REFORGER spawns in America and sails, a troop convoy of NATO's from a North American port for a held,
    // supplied port of NATO's most important front; arriving, the division comes ashore there at its merchants' share.
    public static void TheReforgerSailsFromAmerica()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
        Console.WriteLine($"    {v?.Division.Name}: {convoy?.Name} from {v?.FromBaseId} for {v?.ToBaseId} ({sim.State.Base(v?.ToBaseId ?? "")?.name}); "
                          + $"on land {string.Join(", ", Of(sim, Reforger).Where(d => sim.State.Fronts.Divisions.Contains(d)).Select(d => $"{d} sailing {d.SailFrom}->{d.SailTo} march {d.MarchTo}"))}; for {sim.Fronts.Battle.BestTheatre("blue")?.Key.Id}");
        Assert.True(v != null && convoy != null && convoy.SideId == "blue" && sim.State.Base(v.FromBaseId).lon < -40 && sim.State.OwnerOf(v.ToBaseId) == "blue"
                    && sim.Fronts.FrontOf(sim.Fronts.Map.Cells[sim.Fronts.PortCellOf(v.ToBaseId)]) != "central_front", $"at sea from America ({v?.FromBaseId} -> {v?.ToBaseId})");
        foreach (Hull m in convoy.Convoy.Merchants(convoy).Take(1).ToList())
            convoy.Ships.Remove(m);
        ArriveAt(sim, convoy, v.ToBaseId);
        Hours(sim, 1);
        DivisionState d = v.Division;
        Assert.True(sim.State.Fronts.Divisions.Contains(d) && sim.Fronts.OwnerOf(sim.Fronts.Map.Cell(d.CellId)) == "blue" && Math.Abs(d.Strength - 75) < 1e-6
                    && !sim.State.Fronts.Voyages.Contains(v), $"ashore at three quarters ({d})");
    }

    // ((1.0.1 package 5: escorted, acting like the old convoy system) A division at sea sails escorted as the supply convoys
    // were before the lanes: its own frigate of its nation's escort class (Hold the Gap's US: the Knox), at ConvoyKnots.
    public static void ADivisionAtSeaSailsWithItsFrigate()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
        Hull escort = convoy?.Ships.FirstOrDefault(s => s.Id == convoy.Convoy.EscortId);
        Console.WriteLine($"    {convoy?.Name}: {string.Join(", ", convoy?.Ships.Select(s => s.UnitIni) ?? new string[0])} at {convoy?.SpeedKnots} kn");
        // (Its station as made is TroopConvoyEscortTests'; at sea the convoy's formation is the helm's.)
        Assert.True(escort != null && escort.UnitIni == sim.State.Definition.convoys.escorts["US"] && convoy.Stations.ContainsKey(escort.Id)
                    && Math.Abs(convoy.SpeedKnots - Supply.ConvoyKnots) < 1e-9, $"its frigate with it ({escort?.UnitIni}, {convoy?.SpeedKnots} kn)");
    }

    // A division's convoy sunk (its group gone): the division lost, the count taken, NATO's player told.
    public static void ASunkConvoyLosesItsDivision()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        Assert.True(v != null && ConvoyOf(sim, v) != null, "(at sea)");
        string port = sim.State.Base(v.ToBaseId).name;
        sim.State.TaskForces.Remove(ConvoyOf(sim, v));
        Hours(sim, 1);
        string line = TroopConvoys.SunkLine(port, v.Division.Name);
        Assert.True(sim.State.Messages.Count(m => m.Text == line && m.SideId == "blue" && m.Kind == MessageKind.Battle) == 1, $"told to NATO: {line}");
        Assert.True(Of(sim, Reforger).Count == 0, $"lost ({Of(sim, Reforger).Count})");
    }

    // ((1.0.1 package 5: only new divisions go by sea) Two of NATO's fronts the sea parts:
    // a Pact landing in Britain (a cell handed over, a division of its own there), the Central Front's NATO divisions the nearest spare: the
    // transfers' round no longer sends one across the Channel; none of the divisions on the map at the start sails in 30 hours (new ones may).
    public static void NoTransferCrossesTheSea()
    {
        CampaignSim sim = Start();
        LandFronts land = sim.Fronts;
        LandCell beach = land.Map.Cells.Where(c => c.Country == "United Kingdom" && land.OwnerOf(c) == "blue" && c.Coast).OrderBy(c => c.Index).First();
        land.HandOver(beach, "red");
        sim.State.Fronts.Divisions.Add(new DivisionState { Id = sim.State.Fronts.NewDivisionId(), Name = "Raiders", SideId = "red", Nation = "Soviet", Type = "marines",
                                                           CellId = beach.Id, Strength = 100, Organisation = 60 });
        land.Battle.Prepare();
        var old = new HashSet<string>(sim.State.Fronts.Divisions.Where(d => d.SideId == "blue").Select(d => d.Id));
        int moved = 0;
        for (int h = 0; h < 30; h++)
        {
            Hours(sim, 1);
            moved += land.Battle.LastTransfers.Count(x => x.Side == "blue");
            DivisionState sailing = sim.State.Fronts.Voyages.Select(v => v.Division).Concat(sim.State.Fronts.Divisions.Where(d => d.SailTo != null)).FirstOrDefault(d => old.Contains(d.Id));
            Assert.True(sailing == null, $"hour {h + 1}: {sailing} sails between fronts");
        }
        Console.WriteLine($"    transfers by land in 30 h: {moved}; Britain's front {land.FrontOf(beach)}");
    }

    // ((Package 5) The port a division at sea sails for taken by the enemy: its convoy sails for another port of its side's
    // or turns home, and the division comes ashore there (or sails again from a home off the land map), never told sunk, never lost.
    public static void ADivisionAtSeaWhosePortFallsIsNotLost()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
        Assert.True(convoy != null, "(at sea)");
        string lost = v.ToBaseId;
        sim.State.SetOwner(lost, "red");
        sim.Supply.OnCaptured(sim.State.Base(lost), "red");
        bool home = convoy.Convoy.Phase == ConvoyPhase.Returning;
        Console.WriteLine($"    {sim.State.Base(lost).name} taken: {convoy.Name} {(home ? "turns home" : $"sails for {convoy.Convoy.ToBaseId}")}; the voyage for {v.ToBaseId}");
        Assert.True(sim.State.Fronts.Voyages.Contains(v) && v.ToBaseId != lost && (home ? v.ToBaseId == v.FromBaseId : v.ToBaseId == convoy.Convoy.ToBaseId), $"re-aimed ({v.ToBaseId})");
        ArriveAt(sim, convoy, home ? convoy.Convoy.FromBaseId : convoy.Convoy.ToBaseId);
        Hours(sim, 2);
        Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("is sunk") && m.Text.Contains(v.Division.Name)), "never told sunk");
        Assert.True(sim.State.Fronts.Divisions.Contains(v.Division) || sim.State.Fronts.Voyages.Contains(v), $"not lost: {v.Division} (voyage {v.FromBaseId} -> {v.ToBaseId}, {v.Share})");
    }

    // ((Package 5) A division back in a home port off the land map (one of NATO's ports with no land cell: its convoy
    // dispersed on the way back there) sails again from there VoyageRetryHours on for a port of its side's most important front; with its
    // sailings all refused it is struck off, told.
    public static void ADivisionBackInAnOffMapPortSailsAgain()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        BaseDefinition offMap = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue" && sim.Fronts.PortCellOf(b.id) < 0)
            .OrderBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        Console.WriteLine($"    a NATO port off the land map: {offMap?.name}");
        Assert.True(v != null && v.GroupId != 0 && offMap != null, $"(at sea, and a port off the map: {offMap?.id})");
        string home = offMap.id;
        v.FromBaseId = home;
        v.ToBaseId = home;
        v.Share = 1;
        sim.State.TaskForces.Remove(ConvoyOf(sim, v));
        Hours(sim, 1);
        Assert.True(sim.State.Fronts.Voyages.Contains(v) && v.Share < 0 && v.GroupId == 0 && v.FromBaseId == home && sim.Fronts.PortCellOf(v.ToBaseId) >= 0,
                    $"to sail again from {home} ({v.FromBaseId} -> {v.ToBaseId}, {v.Share})");
        Hours(sim, (int)LandBattle.VoyageRetryHours + 1);
        Assert.True(v.GroupId != 0 && sim.State.TaskForces.Any(t => t.Id == v.GroupId), $"sailed again ({v.GroupId})");

        v.ToBaseId = home;
        v.Share = 1;
        v.Tries = LandBattle.VoyageTries;
        sim.State.TaskForces.Remove(ConvoyOf(sim, v));
        Hours(sim, 1);
        Assert.True(!sim.State.Fronts.Voyages.Contains(v) && sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith($"The {v.Division.Name} is struck off")),
                    "its sailings refused: struck off, told");
    }

    // ((Package 5) A division sent by sea from Britain to the Central Front embarks only at its port's cell.
    public static void ADivisionEmbarksOnlyAtItsPort()
    {
        CampaignSim sim = Start();
        LandFronts land = sim.Fronts;
        LandBattle.Theatre central = land.Battle.Theatres.First(t => t.Key.Id == "central_front");
        LandCell uk = land.Map.Cells.Where(c => c.Country == "United Kingdom" && land.OwnerOf(c) == "blue" && !c.Coast && land.Battle.TheatreAt(c.Index) == null).OrderBy(c => c.Index).First();
        DivisionState like = sim.State.Fronts.Divisions.First(x => x.SideId == "blue" && !x.Territorial);
        var d = new DivisionState { Id = sim.State.Fronts.NewDivisionId(), Name = "Test Division", SideId = "blue", Nation = like.Nation, Type = like.Type, CellId = uk.Id, Strength = 100, Organisation = 60 };
        sim.State.Fronts.Divisions.Add(d);
        land.Battle.Prepare();
        Assert.True(land.Battle.Travel(d, central) && d.SailTo != null, $"(by sea: {d.SailFrom} -> {d.SailTo})");
        string from = d.SailFrom;
        DivisionVoyage v = null;
        for (int h = 0; h < 48 && v == null; h++)
        {
            Hours(sim, 1);
            v = sim.State.Fronts.Voyages.FirstOrDefault(x => x.Division == d);
        }
        Assert.True(v != null && v.FromBaseId == from && d.CellId == land.Map.Cells[land.PortCellOf(from)].Id, $"aboard at {from}'s cell ({d.CellId})");
    }

    // ((Package 5) A division at sea counts as coming for the front of the port it lands at (the Transfers' ranking), not for
    // none: NATO's fronts' coming one more with the REFORGER at sea than without it.)
    public static void ADivisionAtSeaCountsForItsFront()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        Assert.True(v != null, "(at sea)");
        double with = sim.Fronts.Battle.NeedsOf("blue").Sum(n => n.Coming);
        sim.State.Fronts.Voyages.Remove(v);
        double without = sim.Fronts.Battle.NeedsOf("blue").Sum(n => n.Coming);
        sim.State.Fronts.Voyages.Add(v);
        Assert.True(Math.Abs(with - without - LandBattle.Size(v.Division)) < 1e-9, $"coming {with} with it, {without} without");
    }

    // ((Package 5: the enemy troop plate reads the cargo live) Seen by the Pact (Hold the Gap is NATO's to play: the player's
    // side made red once the convoy sails), the fog on: NATO's REFORGER convoy shows no
    // plate before it is in sight; in sight, XX and 1-2 divisions; its division gone out of sight (landed or sunk), still that; in sight again
    // with nothing aboard, no plate and no troops line.
    public static void AnEnemyTroopConvoyShowsWhatItWasLastSeenWith()
    {
        CampaignSim sim = CentralFront("red");
        bool fog = sim.State.Definition.fogOfWar;
        try
        {
            sim.State.Definition.fogOfWar = true;
            Due(sim, Reforger);
            DivisionVoyage v = AtSea(sim, Reforger);
            TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
            Assert.True(convoy != null && convoy.SideId == "blue", "(NATO's troop convoy at sea)");
            sim.State.PlayerSideId = "red";
            SideIntel intel = sim.State.IntelOf("red");
            var seen = new Dictionary<int, SeaPlates.EnemyCargo>();
            intel.Contacts.Remove(convoy.Id);
            Assert.True(SeaPlates.EnemyKnown(sim.State, sim.Fronts, convoy, seen) == null, "never in sight: no plate");
            intel.Contacts[convoy.Id] = new Contact { MoverId = convoy.Id, LastSeen = sim.State.Now, Identified = true, Count = convoy.Ships.Count, Position = convoy.Position };
            SeaPlates.EnemyCargo known = SeaPlates.EnemyKnown(sim.State, sim.Fronts, convoy, seen);
            Assert.True(known?.Mark == "XX" && known.Band == "1-2" && known.Line == "Troops: about 1-2 divisions", $"in sight: {known?.Mark} {known?.Band}");
            intel.Contacts[convoy.Id].LastSeen = sim.State.Now.AddHours(-200);
            sim.State.Fronts.Voyages.Remove(v);
            known = SeaPlates.EnemyKnown(sim.State, sim.Fronts, convoy, seen);
            Assert.True(known?.Band == "1-2", $"out of sight, its division gone: as last seen ({known?.Band})");
            intel.Contacts[convoy.Id].LastSeen = sim.State.Now;
            Assert.True(SeaPlates.EnemyKnown(sim.State, sim.Fronts, convoy, seen) == null, "in sight with nothing aboard: no plate, no troops line");
        }
        finally
        {
            sim.State.Definition.fogOfWar = fog;
        }
    }

    // ((1.0.1 package 5, item 11: plates ride on the convoy) What the map shows of a troop convoy (SeaPlates,
    // drawn by UI/Map/ConvoyLayer): the REFORGER's division aboard as its plate (name, type, strength, organisation), the hover's lines (its
    // name, its division, its escort by class, its own frigate and a group escorting it, transports and speed, arrival), the group the tie goes
    // to; as the enemy would see it: XX, a band of 1-2 divisions.
    public static void MultiplayerTroopCargoIsExactForOursAndLastKnownForTheirs()
    {
        var host = CentralFront("red");
        Due(host, Reforger);
        var voyage = AtSea(host, Reforger);
        var convoy = ConvoyOf(host, voyage);
        var friendly = new Pair(host, Start());
        Assert.True(friendly.Guest.GuestTroops[convoy.Id].Single().Name == voyage.Division.Name,
            "our own formation is shown aboard its convoy");
        var other = Start("red");
        bool fog = host.State.Definition.fogOfWar, otherFog = other.State.Definition.fogOfWar;
        try
        {
            host.State.Definition.fogOfWar = other.State.Definition.fogOfWar = true;
            // This scenario always starts on blue. Move both views to the
            // observing side once the convoy sails, as in the solo sighting test.
            host.State.PlayerSideId = other.State.PlayerSideId = "red";
            var intel = host.State.IntelOf("red");
            var sighting = new Contact { MoverId = convoy.Id, LastSeen = host.State.Now, Kind = ContactKind.Surface,
                Identified = true, Count = convoy.Ships.Count, Position = convoy.Position };
            sighting.Remember(convoy);
            intel.Contacts[convoy.Id] = sighting;
            var enemy = new Pair(host, other);
            void Observed()
            {
                var row = enemy.Seat.Frame.Tracks.Single(t => t.Label == convoy.Name);
                Assert.True(row.Cargo.Troops.Band == "1-2" && row.Cargo.Merchants == null && row.Cargo.Arrival == null &&
                    !other.GuestTroops.ContainsKey(convoy.Id), "only the observed size band");
            }
            Observed();
            host.State.Fronts.Voyages.Remove(voyage);
            host.State.TaskForces.Remove(convoy);
            enemy.Sync();
            Observed();
            host.State.Now = host.State.Now.AddHours(1);
            enemy.Sync();
            Observed();
            intel.Contacts.Remove(convoy.Id);
            enemy.Sync();
            Assert.True(!enemy.Seat.Frame.Tracks.Any(t => t.Label == convoy.Name), "lost contact retires the band");
        }
        finally { host.State.Definition.fogOfWar = fog; other.State.Definition.fogOfWar = otherFog; }
    }

    public static void ATroopConvoyShowsItsDivisionsAndEscort()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
        Assert.True(convoy != null && SeaPlates.Carries(convoy), "(a troop convoy at sea)");
        List<SeaPlates.Aboard> aboard = SeaPlates.Of(sim.State, sim.Fronts, convoy);
        Assert.True(aboard.Count == 1 && aboard[0].Name == v.Division.Name && aboard[0].Type == v.Division.Type && Math.Abs(aboard[0].Strength - v.Division.Strength) < 1e-9
                    && aboard[0].Organisation > 0 && aboard[0].Organisation <= 100, $"its division as its plate ({aboard.FirstOrDefault()?.Name}, org {aboard.FirstOrDefault()?.Organisation})");
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0);
        group.Mission = new GroupMission { Kind = MissionKind.Escort, TargetId = convoy.Id };
        List<TaskForce> escorts = SeaPlates.Escorts(sim.State, convoy);
        string tip = SeaPlates.Tip(sim.State, sim.Catalog, convoy, aboard, escorts);
        Console.WriteLine("    " + tip.Replace("\n", " | "));
        string[] lines = tip.Split('\n');
        Assert.True(escorts.SequenceEqual(new[] { group }), "the group escorting it, for the tie");
        Assert.True(lines.Length == 5 && lines[0] == convoy.Name && lines[1] == $"1 division: {v.Division.Name}" && lines[2].StartsWith("Escort: ")
                    && lines[3] == $"{Supply.TroopMerchants} transports · 12 kn" && lines[4].StartsWith($"Arrives {sim.State.Base(v.ToBaseId).name} "), $"the hover's lines: {tip}");
        int guards = 1 + group.Ships.Count;
        Assert.True(lines[2].Substring("Escort: ".Length).Split(new[] { ", " }, StringSplitOptions.None).Sum(p => int.Parse(p.Split(' ')[0])) == guards, $"its frigate and the group's {group.Ships.Count} by class");
        Assert.True(SeaPlates.EnemyBand(aboard) == ("XX", "1-2") && SeaPlates.EnemyTroopsLine(aboard) == "Troops: about 1-2 divisions", "the enemy's band");
    }

    // ((1.0.1 package 5: the US Pacific reinforcements get a port too) Red Tide (played by red): a US division sails for
    // Chinhae (NATO's in Red Tide), an escorted troop convoy. ((Fix) The schedule naming Pearl Harbor went with the pools: a standard
    // US division sails from the port its home ground in the Pacific holds (Guam) or its naval base.)
    public static void TheUsPacificSailsFromPearlHarbor()
    {
        const string tide = "pacific_1985_red_tide";
        CampaignDefinition definition = LandFrontTests.Definition(tide);
        CampaignState state = StateFactory.Create(definition, SnapshotCatalog.Load(definition.start.Year), new StartOptions { NewRules = true, PlayerSideId = "red" });
        CampaignSim sim = LandOutcomeTests.Load(state, tide).Sim;
        sim.Weather.Sample = (p, utc) => default;
        Hours(sim, 1);
        Due(sim, "US Pacific");
        DivisionVoyage v = AtSea(sim, "US Pacific");
        TaskForce convoy = v == null ? null : ConvoyOf(sim, v);
        Console.WriteLine($"    {v?.Division.Name}: {convoy?.Name} from {v?.FromBaseId} for {v?.ToBaseId}; its escort {convoy?.Ships.FirstOrDefault(s => s.Id == convoy.Convoy.EscortId)?.UnitIni}");
        Assert.True(v != null && convoy != null && sim.State.Base(v.FromBaseId)?.nation == "US" && v.ToBaseId == "chinhae" && convoy.Ships.Any(s => s.Id == convoy.Convoy.EscortId),
                    $"from a US port for Chinhae, escorted ({v?.FromBaseId} -> {v?.ToBaseId})");
    }

    // A save with a division at sea: written and read the same, its voyage and group kept; the loaded game's convoy put into its port brings it
    // ashore there.
    public static void ASaveKeepsADivisionAtSea()
    {
        CampaignSim sim = CentralFront("red");
        Due(sim, Reforger);
        DivisionVoyage v = AtSea(sim, Reforger);
        Assert.True(v != null && v.GroupId != 0, "(at sea)");
        CampaignDefinition definition = sim.State.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "voyage" };
        string json = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        string rewritten = loaded == null ? "" : CampaignSave.Write(loaded, header);
        // (A convoy's formation stations may hold a negative zero, written "-0.0" and read back as 0: Supply's, not this. Alike otherwise.)
        json = json.Replace(":-0.0,", ":0.0,").Replace(":-0.0}", ":0.0}");
        Assert.True(loaded != null && rewritten == json, $"round trip ({refused})");
        DivisionVoyage kept = loaded.Fronts.Voyages.First(x => x.Division.Id == v.Division.Id);
        Assert.True(kept.Division.Id == v.Division.Id && kept.GroupId == v.GroupId && kept.ToBaseId == v.ToBaseId && kept.Share < 0, "its voyage kept");
        CampaignSim again = LandOutcomeTests.Load(loaded, Gap).Sim;
        again.Weather.Sample = (p, utc) => default;
        again.Fronts.Update();
        ArriveAt(again, ConvoyOf(again, kept), kept.ToBaseId);
        Hours(again, 1);
        Assert.True(again.State.Fronts.Divisions.Any(d => d.Id == v.Division.Id), "ashore after the load");
    }

    // ((Package 5: reload drift) A game saved and loaded mid-hour with a division due: neither the kept game nor the loaded one spawns or
    // sails it before the land war's next hour; at it, both do alike.)
    public static void AReloadMidHourSailsAsTheKeptGame()
    {
        CampaignSim kept = CentralFront("red");
        Due(kept, Reforger);
        kept.State.Now = kept.State.Now.AddMinutes(20);
        CampaignDefinition definition = kept.State.Definition;
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "reload" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(kept.State, header), definition, out _, out string refused);
        Assert.True(loaded != null, $"(loaded: {refused})");
        CampaignSim again = LandOutcomeTests.Load(loaded, Gap).Sim;
        again.Weather.Sample = (p, utc) => default;
        foreach (CampaignSim sim in new[] { kept, again })
        {
            sim.State.Now = sim.State.Now.AddMinutes(20);
            sim.Fronts.Update();
        }
        Assert.True(Of(kept, Reforger).Count == 0 && Of(again, Reforger).Count == 0, "mid-hour: nothing yet");
        DivisionVoyage a = AtSea(kept, Reforger), b = AtSea(again, Reforger);
        Assert.True(a != null && b != null && a.Division.Id == b.Division.Id && a.FromBaseId == b.FromBaseId && a.ToBaseId == b.ToBaseId && (a.GroupId != 0) == (b.GroupId != 0),
                    $"both alike ({a?.FromBaseId}->{a?.ToBaseId}, {b?.FromBaseId}->{b?.ToBaseId})");
    }
}
