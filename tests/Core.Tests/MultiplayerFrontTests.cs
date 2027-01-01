using System;
using System.Linq;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Core.Intel;
using Pair = MultiplayerJointOrdersTests.Pair;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;

internal static class MultiplayerFrontTests
{
    private static CampaignSim World()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(sim);
        return sim;
    }

    public static void PublishingAnOpeningMapCannotChooseTheHoursSupplyOrScheduleALaneDelivery()
    {
        var control = World();
        var host = World();
        string Snapshot(CampaignSim sim) => CampaignSave.Write(sim.State, new CampaignSave.Header
            { CampaignId = sim.State.Definition.Id, PlayerSideId = sim.State.PlayerSideId, CampaignTime = sim.State.Now });
        double value = 0.3;
        var early = World();
        early.Fronts.PortSupply = (_, _) => value;
        early.Fronts.Rail.AiTargets("red", 1);
        host.Fronts.PortSupply = control.Fronts.PortSupply = (_, _) => value;
        var link = new CampaignLink(host);
        var stream = new MapUpdates();
        string before = Snapshot(host);
        int countedAt = 0;
        for (int i = 0; i < 3; i++)
        {
            if (i == 2) link.Refresh(stream, 1);
            stream.Publish(link.Capture("Map", true, 0), i * 200);
            if (i == 0) countedAt = host.Fronts.Rail.Recounts;
            Assert.True(host.Fronts.Rail.Recounts == countedAt, "a paused preview reuses the rail count");
            Assert.True(Snapshot(host) == before, "a paused picture or repair cannot change saved state");
        }
        value = 0.85;
        control.Fronts.Rail.AiTargets("red", 1);
        host.Fronts.Rail.AiTargets("red", 1);
        var rail = host.State.Fronts;
        Assert.True(rail.RailCountedHour != 0 && rail.RailCounts["blue"].Worth.Count > 0 &&
            rail.RailCounts["blue"].Worth.SequenceEqual(control.State.Fronts.RailCounts["blue"].Worth),
            "the simulation chooses current port worth on its first read");
        var counted = rail.RailCounts["blue"].Worth.ToArray();
        Assert.True(!counted.SequenceEqual(early.State.Fronts.RailCounts["blue"].Worth),
            "the lower initial supply would give different rail figures");
        value = 0.15;
        stream.Publish(link.Capture("Map", false, 30), 1000);
        Assert.True(counted.SequenceEqual(rail.RailCounts["blue"].Worth), "an authoritative count remains valid");
        host.Fronts.ForgetGroups();
        string regrouped = Snapshot(host);
        stream.Publish(link.Capture("Map", true, 0), 1200);
        Assert.True(Snapshot(host) == regrouped, "regrouping cannot invalidate a save just by viewing the map");
        // During a rebuild the lane table and its delivery records may be out of step.
        host.State.SeaLanes.Deliveries.Clear();
        host.Fronts.Rail.Touched();
        host.Fronts.ForgetPortValues();
        host.Fronts.PortSupply = (side, port) => LandFronts.LaneSupply(host.State, host.Flow, port, side);
        stream.Publish(link.Capture("Map", true, 0), 1500);
        Assert.True(host.State.SeaLanes.Deliveries.Count == 0 && rail.RailCountedHour == 0,
            "previewing must not seed a new supply schedule or arm a rail count");
        host.Flow.FlowOf(host.State.PlayerSideId);
        Assert.True(host.State.SeaLanes.Deliveries.Count > 0, "ordinary simulation retains delivery scheduling");
    }

    public static void ANewRulesSaveFromBeforeLandWarfareCanHostAndResynchronize()
    {
        var source = World();
        var definition = source.State.Definition;
        var json = CampaignSave.Write(source.State, new CampaignSave.Header
            { CampaignId = definition.Id, CampaignTime = source.State.Now });
        var old = Newtonsoft.Json.Linq.JObject.Parse(json);
        Assert.True(((Newtonsoft.Json.Linq.JObject)old["State"]).Remove("Fronts"), "omit the optional legacy field");
        var legacy = CampaignSave.Read(old.ToString(), definition, out _, out var refused);
        Assert.True(legacy != null && legacy.NewRules && !legacy.Fronts.Started, refused ?? "supported combination");
        var host = new CampaignSim(legacy, source.Nav, source.Catalog);
        SharedRecovery.RestoreHost(host);
        var link = new CampaignLink(host, () => 0);
        var seat = new MapClient(() => 0);
        var stream = new MapUpdates();
        var projection = new GuestProjection();
        var first = link.Capture("Map", true, 0);
        var display = new CampaignSim(MapBriefing.GuestState(definition, source.Catalog, first), source.Nav, source.Catalog)
            { GuestView = true, RemoteSeat = seat };
        GuestProjection.UseDirectCommand(display);
        foreach (bool repair in new[] { false, true })
        {
            if (repair) link.Refresh(stream, seat.RequestRefresh().SyncId);
            var packet = stream.Publish(repair ? link.Capture("Map", true, 0) : first);
            Assert.True(seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "compatible full picture");
            projection.Apply(display, seat.Frame);
            Assert.True(seat.Displayed(seat.Frame) && display.State.NewRules && !display.Fronts.On &&
                !display.State.Fronts.Started && display.State.Fronts.Divisions.Count == 0,
                "preserve rules without inventing fronts on a guest");
        }
    }

    public static void DisplayedFrontEffectsUseTheHostsPublicCountAndExpiry()
    {
        var host = PortAssaultTests.NewSim();
        var pair = new Pair(host, PortAssaultTests.NewSim());
        var s = host.State;
        var enemy = host.Fronts.Sides.First(x => x != s.PlayerSideId);
        var until = s.Now.AddHours(1);
        const string front = "korea";
        host.Fronts.Effects.OverFront("flight", enemy, front, 8, until);
        host.Fronts.Effects.OnFront(FrontEffects.Coast, "chitose", enemy, front, 0.5, until);
        pair.Sync();
        Assert.True(pair.Guest.Supports.AircraftOver(s.PlayerSideId, front) == 8 &&
            pair.Guest.GuestFronts.Effects[front].Strikes.Single().Contains("blockaded") &&
            pair.Guest.State.Fronts.Effects.Count == 0, "only public readouts travel");
        s.Now = until;
        pair.Sync();
        Assert.True(pair.Guest.Supports.AircraftOver(s.PlayerSideId, front) == 0 &&
            !pair.Guest.GuestFronts.Effects.ContainsKey(front), "both effects expire at the boundary");
    }

    public static void ObservedFrontAttacksAndPlanArrowsAreIndependentOfHiddenOrders()
    {
        var host = World();
        var state = host.State;
        var front = host.Fronts;
        int me = front.SideIndex(state.PlayerSideId);
        var ours = front.ContactCells().First(i => front.Owner[i] == me && front.Map.Cells[i].Neighbours.Any(c =>
            front.Owner[c.Index] != me && front.Owner[c.Index] != LandFronts.None &&
            FrontLines.SidesOf(front.Map, i, c.Index).Length > 0));
        var other = front.Map.Cells[ours].Neighbours.First(c => front.Owner[c.Index] != me && front.Owner[c.Index] != LandFronts.None &&
            FrontLines.SidesOf(front.Map, ours, c.Index).Length > 0);
        foreach (var unit in state.Fronts.Divisions) unit.Attacking = null;
        var enemy = state.Fronts.Divisions.First(d => d.SideId == front.OwnerOf(other));
        enemy.CellId = other.Id;
        var pair = new Pair(host, World());
        long edge = FrontLines.PairKey(ours, other.Index);
        Assert.True(!pair.Guest.GuestFronts.Attacks.ContainsKey(edge), "no initial arrow");
        Assert.True(host.Corps.TopBarBox(state.PlayerSideId) == pair.Guest.Corps.TopBarBox(state.PlayerSideId),
            "same quiet front summary");
        enemy.Attacking = front.Map.Cells[ours].Id;
        var mark = new LandPlanMark { Kind = LandPlanKind.Objective, Target = other.Centre, Key = "reported",
            Confirmed = state.Now, First = state.Now, Place = "Reported area", FrontId = front.FrontOf(other),
            ReportId = 787, Reliability = 4, Credibility = 5, Source = "Report",
            Arms = { new LandPlanArm { From = other.Centre, To = front.Map.Cells[ours].Centre } } };
        state.IntelReports.Of(state.PlayerSideId).LandPlans.Add(mark);
        pair.Sync();
        var arrows = LandPlans.Display(pair.Guest, true);
        var header = host.Corps.TopBarBox(state.PlayerSideId);
        Assert.True(header.Tip.Contains("attacks our line") && header == pair.Guest.Corps.TopBarBox(state.PlayerSideId) &&
            pair.Guest.GuestCounters.Any(u => !u.Ours && u.AttackingLine),
            "incoming attack on both the line and headline, without publishing the order");
        Assert.True(pair.Guest.GuestFronts.Attacks[edge] == front.Owner[other.Index] &&
            pair.Guest.GuestCounters.Where(x => !x.Ours).All(x => x.Division.Attacking == null),
            "the visible edge updates without sharing enemy division orders");
        Assert.True(arrows.Any(a => !a.Ours && a.ReportId == 787 && a.Doubtful && a.Arms.Count == 1) &&
            LandPlans.Display(pair.Guest, false).Count == 0, "reported arrows and independent display switch");
        enemy.Attacking = null;
        state.IntelReports.Of(state.PlayerSideId).LandPlans.Clear();
        pair.Sync();
        Assert.True(!pair.Guest.GuestFronts.Attacks.ContainsKey(edge) &&
            !LandPlans.Display(pair.Guest, true).Any(a => a.ReportId == 787), "removed on the same hour");
    }

    public static void SeenCorpsAndFriendlyFrontageMatchEvenAfterAPausedChange()
    {
        var host = World();
        var state = host.State;
        string side = state.PlayerSideId;
        TickFront(host);
        var guest = World();
        var pair = new Pair(host, guest);
        state.Fronts.Corps.Identified.Clear();
        var visible = FrontCounters.Visible(state, host.Fronts, side, host.Detection.RecceOf(side));
        var opposition = visible.FirstOrDefault(u => !u.Ours && host.Corps.CorpsIdOf(u.Division) != null);
        Assert.True(opposition != null, "a visible opposing division belongs to a formation");
        string enemy = host.Corps.CorpsIdOf(opposition.Division);
        var ours = visible.FirstOrDefault(u => u.Ours && host.Corps.CorpsIdOf(u.Division) != null &&
            host.Fronts.Battle.SectorOf(u.Division) != null);
        Assert.True(ours != null, "a friendly sector was actually assigned");
        string ownCorps = host.Corps.CorpsIdOf(ours.Division);
        string front = host.Fronts.FrontOf(host.Fronts.Map.Cell(ours.CellId));
        foreach (bool named in new[] { false, true, false })
        {
            if (named) state.Fronts.Corps.Identified.Add(side + "/" + enemy);
            else state.Fronts.Corps.Identified.Clear();
            pair.Sync();
            var projected = guest.GuestCounters;
            Assert.True(guest.Corps.KnownTo(side, enemy, opposition.Division.SideId) == named &&
                projected.Count(u => !u.Ours && guest.Corps.CorpsIdOf(u.Division) == enemy) ==
                (named ? visible.Count(u => host.Corps.CorpsIdOf(u.Division) == enemy) : 0), "current visible formation names only");
            var expected = host.Corps.Card(ownCorps, front, side, visible);
            var actual = guest.Corps.Card(ownCorps, front, side, projected);
            Assert.True(expected != null && actual != null && expected.Cells.Count > 0 &&
                expected.Cells.SequenceEqual(actual.Cells) && expected.Facing == actual.Facing, "same held cells and opposition");
            Assert.True(MapLayers.Land.Read(pair.Seat.Frame).Markers.Where(m => m.Side != side).All(m =>
                m.Id == null && m.DisplayCorps == null && m.Nation == null && m.Name == null && m.Friendly == null),
                "no raw entity or corps IDs on the fogged wire");
        }
        var old = pair.Seat.Frame.Panels[5];
        ours.Division.MarchTo = host.Fronts.Map.Cells.First(c => c.Id != ours.CellId).Id;
        ours.Division.Attacking = null;
        pair.Sync();
        Assert.True(pair.Seat.Frame.Panels[5] != old && FrontReadout.Activity(host, ours.Division) ==
            FrontReadout.Activity(guest, guest.State.Fronts.Divisions.Single(x => x.Id == ours.Division.Id)),
            "live movement note before the next land tick");
    }

    private static void TickFront(CampaignSim sim)
    {
        int hours = 0;
        sim.Fronts.Stepped += () => hours++;
        sim.Fronts.Update();
        for (int i = 0; i < 90 && hours == 0; ++i)
        {
            TestWorld.Pass(sim);
            sim.State.PendingMerge = null;
            sim.Held = false;
            sim.Run(60);
        }
        TestWorld.Pass(sim);
        Assert.True(hours == 1, "one real sector assignment step");
    }

    public static void ExactOppositionShowsTheSamePlateWithoutSharingItsOrders()
    {
        var host = World();
        var guest = World();
        var state = host.State;
        state.Definition.fogOfWar = guest.State.Definition.fogOfWar = false;
        TickFront(host);
        var side = state.PlayerSideId;
        var d = state.Fronts.Divisions.First(x => x.SideId != side &&
            host.Corps.CorpsIdOf(x) != null && host.Fronts.Battle.SectorOf(x) != null);
        var key = host.Corps.CorpsIdOf(d);
        state.Fronts.Corps.History.Remove(key);
        for (int i = 0; i <= 24; i++) host.Corps.Add(key, state.Now.AddHours(i - 24), 90 - i, 75 + i, 30 + i);
        var pair = new Pair(host, guest);
        void Match()
        {
            var visible = FrontCounters.Visible(state, host.Fronts, side, null);
            var original = host.Corps.Groups(visible, side).Single(c => c.Units.Any(u => u.Division == d));
            var copy = guest.Corps.Groups(guest.GuestCounters, side).Single(c => c.Units.Any(u => u.Division.Id == d.Id));
            var expected = host.Corps.TipView(original, visible, side);
            var actual = guest.Corps.TipView(copy, guest.GuestCounters, side);
            Assert.True(expected.Summary == actual.Summary && expected.Rows.SequenceEqual(actual.Rows) &&
                expected.Meters.SequenceEqual(actual.Meters) && !guest.State.Fronts.Corps.History.ContainsKey(key),
                "show held frontage, postures and daily change without a raw history");
            var shown = copy.Units.Single(u => u.Division.Id == d.Id).Division;
            Assert.True(guest.Corps.PostureOf(shown) == host.Corps.PostureOf(d) &&
                shown.Attacking == null && shown.MovingTo == null && shown.MarchTo == null, "no enemy mission");
        }
        Match();
        state.Fronts.Corps.CutOffSince[d.Id] = state.Now.AddHours(-4);
        pair.Sync();
        Match();
        state.Fronts.Corps.CutOffSince.Remove(d.Id);
        d.Attacking = host.Fronts.Map.Cell(d.CellId).Neighbours.First().Id;
        pair.Sync();
        Match();
    }

    public static void AnonymousDetachmentsStaySeparateUntilTheirIdentityIsKnown()
    {
        var host = World();
        var guest = World();
        var state = host.State;
        var side = state.PlayerSideId;
        var land = host.Fronts;
        var cells = land.ContactCells().Select(i => land.Map.Cells[i]).Where(c =>
            land.OwnerOf(c) != side && land.OwnerOf(c) != null).ToList();
        var first = cells.First(c => cells.Any(b => land.OwnerOf(b) == land.OwnerOf(c) &&
            land.FrontOf(b) == land.FrontOf(c) && DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(b.Centre, c.Centre) > 83));
        var far = cells.First(c => land.OwnerOf(c) == land.OwnerOf(first) && land.FrontOf(c) == land.FrontOf(first) &&
            DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(first.Centre, c.Centre) > 83);
        host.Corps.Resolve();
        var enemies = state.Fronts.Divisions.Where(d => d.SideId == land.OwnerOf(first) && host.Corps.CorpsIdOf(d) != null)
            .GroupBy(d => host.Corps.CorpsIdOf(d)).First(g => g.Count() >= 2).Take(2).ToArray();
        var id = host.Corps.CorpsIdOf(enemies[0]);
        var book = host.Corps.All.Where(c => c.side == enemies[0].SideId).ToArray();
        // Put an identical caption before the reviewed one in the definition.
        if (book[0].id == id)
        {
            enemies = state.Fronts.Divisions.Where(d => d.SideId == land.OwnerOf(first) && host.Corps.CorpsIdOf(d) != null &&
                host.Corps.CorpsIdOf(d) != id).GroupBy(d => host.Corps.CorpsIdOf(d)).First(g => g.Count() >= 2).Take(2).ToArray();
            id = host.Corps.CorpsIdOf(enemies[0]);
        }
        book[0].name = guest.Corps.Definition(book[0].id).name = host.Corps.Definition(id).name;
        state.Fronts.Divisions.RemoveAll(d => d.SideId != side && !enemies.Contains(d));
        enemies[0].CellId = first.Id;
        enemies[1].CellId = far.Id;
        state.Fronts.Corps.Identified.Clear();
        var pair = new Pair(host, guest);
        MapLayers.Marker[] Other() => MapLayers.Land.Read(pair.Seat.Frame).Markers.Where(m => m.Side != side).ToArray();
        var blind = Other();
        Assert.True(blind.Length == 2 && blind.All(m => m.BlindPart > 0 && m.IdentifiedName == null &&
            m.DisplayCorps == null && m.Observed == null && m.Id == null) && blind[0].BlindPart != blind[1].BlindPart,
            "separate anonymous parts cannot be correlated by a shared formation ID");
        enemies[1].CellId = first.Id;
        pair.Sync();
        Assert.True(Other().Select(m => m.BlindPart).Distinct().Count() == 1, "one visible part after regrouping");
        state.Fronts.Corps.Identified.Add(side + "/" + id);
        pair.Sync();
        Assert.True(Other().All(m => m.Namesake > 0 && m.BlindPart == 0 && m.DisplayCorps == null) &&
            guest.GuestCounters.Where(c => !c.Ours).All(c => guest.Corps.CorpsIdOf(c.Division) == id),
            "identify the correct public formation even with a duplicate caption");
    }

    public static void HostAttackAndUnderAttackPlatesFollowRetargeting()
    {
        var sim = World();
        var state = sim.State;
        foreach (var d in state.Fronts.Divisions) d.Attacking = null;
        var ours = FrontCounters.Visible(state, sim.Fronts, state.PlayerSideId, null).Where(u => u.Ours).ToArray();
        var first = ours.First();
        var second = ours.First(u => u.CellId != first.CellId);
        var enemy = state.Fronts.Divisions.First(d => d.SideId != state.PlayerSideId);
        bool Hit(CounterUnit unit) => sim.Corps.PlateStates(new[] { unit }).UnderAttack != 0;
        var hour = state.Fronts.SteppedThrough;
        int revision = sim.Corps.RefreshAttacks();
        Assert.True(!Hit(first) && !Hit(second), "no attack");
        enemy.Attacking = first.CellId;
        Assert.True(Hit(first) && !Hit(second) && sim.Corps.RefreshAttacks() != revision, "new attack");
        revision = sim.Corps.RefreshAttacks();
        Assert.True(sim.Corps.RefreshAttacks() == revision, "stable refresh");
        enemy.Attacking = second.CellId;
        Assert.True(!Hit(first) && Hit(second) && sim.Corps.RefreshAttacks() != revision, "retarget");
        enemy.Attacking = null;
        Assert.True(!Hit(second) && state.Fronts.SteppedThrough == hour, "ended without an hour tick");
    }

    public static void AnOldLobbyKeyCannotAuthorizeAnIdenticalReplacement()
    {
        var sim = World();
        var prompt = new MapPrompts { Encounter = 44, Contact = "contact", Deployment = "first" };
        sim.ReadPrompts = () => prompt;
        var link = new CampaignLink(sim);
        string Ready() => prompt.ReadyKey(link.Capture("Hold", true, 0), 3);
        string first = Ready();
        Assert.True(first != null && Ready() == first, "ordinary ticks keep readiness");
        prompt.Deployment = "second";
        Assert.True(Ready() != first, "changed deployment");
        prompt.Deployment = "first";
        Assert.True(Ready() != first, "delayed first acknowledgement rejected");
        var replacement = new CampaignLink(sim);
        Assert.True(prompt.ReadyKey(replacement.Capture("Hold", true, 0), 3) != first, "old session rejected");
    }

    public static void GuestSeesIncomingAttacksWithoutReceivingEnemyOrders()
    {
        foreach (bool fog in new[] { true, false })
        {
            var host = World();
            var guest = World();
            host.State.Definition.fogOfWar = guest.State.Definition.fogOfWar = fog;
            var state = host.State;
            foreach (var d in state.Fronts.Divisions) d.Attacking = null;
            var friendly = state.Fronts.Divisions.First(d => d.SideId == state.PlayerSideId);
            var enemy = state.Fronts.Divisions.First(d => d.SideId != state.PlayerSideId);
            var client = new MapClient(() => 0);
            var link = new CampaignLink(host);
            var updates = new MapUpdates();
            var projection = new GuestProjection();
            void Check(int time, bool hit, bool full)
            {
                var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0), time), true, out _);
                Assert.True((packet.Previous == 0) == full && client.Apply(packet), "valid full or incremental picture");
                projection.Apply(guest, client.Frame);
                client.Displayed(client.Frame);
                var markers = MapLayers.Land.Read(client.Frame).Markers;
                Assert.True(markers.Where(m => m.Side != state.PlayerSideId).All(m => !m.UnderAttack && m.Attack == null &&
                    (!fog || m.Id == null && m.Name == null && m.Nation == null && m.Strength == 0)), "enemy orders remain private");
                var unit = guest.GuestCounters.Single(u => u.Division.Id == friendly.Id);
                Assert.True(unit.UnderAttack == hit && FrontCorps.Shown(guest.Corps.PlateStates(new[] { unit })).UnderAttack == hit,
                    "friendly plate agrees with the host");
            }
            Check(0, false, true);
            enemy.Attacking = friendly.CellId;
            Check(100, true, false);
            link.Refresh(updates, client.RequestRefresh().SyncId);
            Check(200, true, true);
            enemy.Attacking = null;
            Check(300, false, false);
        }
    }

    public static void MissingHourFreezesOrdersUntilTheRepairedPictureIsDisplayed()
    {
        var host = World();
        var guest = World();
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var client = new MapClient(() => 0);
        var projection = new GuestProjection();
        MapMessage Picture(long time, bool paused) => MultiplayerLagTests.Transfer(
            updates.Publish(link.Capture("Map", paused, paused ? 0 : 60), time), true, out _);
        int stepped = 0;
        host.Fronts.Stepped += () => stepped++;
        host.Fronts.Update();
        DateTime start = host.State.Now;
        host.Run(0);
        Assert.True(stepped == 0 && host.State.Now == start && client.Apply(Picture(0, true)), "paused");
        projection.Apply(guest, client.Frame);
        client.Displayed(client.Frame);
        for (int i = 0; i < 90 && stepped == 0; i++)
        {
            TestWorld.Pass(host);
            host.State.PendingMerge = null;
            host.Held = false;
            host.Run(60);
        }
        Assert.True(stepped == 1 && host.State.Fronts.SteppedThrough == LandFronts.Hour(start).AddHours(1),
            "one actual land step");
        var lost = Picture(100, false);
        var boundary = host.State.Now;
        host.Run(0);
        Assert.True(host.State.Now == boundary && stepped == 1, "paused after the boundary");
        Assert.True(!client.Apply(Picture(200, true)) && client.Request("decision") == null, "missing hour blocks orders");
        var refresh = client.RequestRefresh();
        Assert.True(!client.Apply(lost), "delayed delta cannot satisfy refresh");
        link.Refresh(updates, refresh.SyncId);
        Assert.True(client.Apply(Picture(300, true)) && client.Request("decision") == null, "await presentation");
        projection.Apply(guest, client.Frame);
        client.Displayed(client.Frame);
        Assert.True(client.Request("decision") != null && guest.State.Now == host.State.Now &&
            guest.State.Fronts.SteppedThrough == host.State.Fronts.SteppedThrough, "hour and input recovered");
    }
}
