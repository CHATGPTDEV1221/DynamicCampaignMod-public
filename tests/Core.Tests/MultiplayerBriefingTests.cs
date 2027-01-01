using System.Linq;
using DynamicCampaignMod.Core.Intel;
using Pair = MultiplayerJointOrdersTests.Pair;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerBriefingTests
{
    public static void IntelligenceDoesNotRevealTruthOrLoseTheNumberOfAHeldTrack()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var s = host.State;
        var side = s.PlayerSideId;
        var other = s.Definition.sides.First(x => x.id != side).id;
        var report = new IntelReport
        {
            Id = s.NextId(), SideId = side, AboutSideId = other, Kind = ReportKind.Intention,
            Text = "Landing report", Source = "SIGINT", Reliability = 3, Credibility = 4, At = s.Now,
            Guess = true, Wrong = true, Vague = true, MoverId = 879123
        };
        s.IntelReports.Of(side).Reports.Add(report);
        var intel = s.IntelOf(side);
        intel.Contacts.Clear();
        intel.Datums.Clear();
        var pair = new Pair(host);
        IntelReport Received() => pair.Guest.State.IntelReports.Of(side).Reports.Single(x => x.Id == report.Id);
        var first = Received();
        var before = pair.Seat.Frame.Panels[3];
        report.Guess = false;
        s.IntelReports.Revision++; // hidden truth alone is not public evidence
        pair.Sync();
        var second = Received();
        Assert.True(first.Text == second.Text && first.Grade == second.Grade && before == pair.Seat.Frame.Panels[3] &&
            !first.Guess && !first.Wrong && !first.Vague && first.MoverId == 0,
            "a rumour and a real plan with the same public report are indistinguishable");


        var enemy = s.TaskForces.First(t => t.SideId == other && t.Ships.Count > 0);
        var seen = new Contact
        {
            MoverId = enemy.Id, Kind = ContactKind.Surface, Position = new GeoPoint(25,135),
            Count = enemy.Ships.Count, LastSeen = s.Now, Identified = false
        };
        seen.Remember(enemy);
        intel.Contacts[enemy.Id] = seen;
        pair.Sync();
        var key = pair.Seat.Frame.Tracks.Single().Key;
        var line = IntelBoard.Contacts(pair.Guest).Single();
        var firstTypes = pair.Seat.Frame.Tracks.Single().Types.Count;
        pair.Sync();
        var unchanged = IntelBoard.Contacts(pair.Guest).Single();
        bool held = pair.Seat.Frame.Tracks.Single().Key == key;
        intel.Contacts.Clear();
        pair.Sync();
        int lost = IntelBoard.Contacts(pair.Guest).Count;
        seen.Identified = true;
        intel.Contacts[enemy.Id] = seen;
        pair.Sync();
        var renewed = IntelBoard.Contacts(pair.Guest).Single();
        Assert.True(held && line.Key == unchanged.Key && firstTypes == 0 && lost == 0 &&
            renewed.Key != line.Key && renewed.Identified, "stable while held, retired on loss and reacquired separately");
        var replacement = new Contact { MoverId = enemy.Id, Kind = seen.Kind, Position = seen.Position,
            Count = seen.Count, LastSeen = s.Now, Identified = true };
        replacement.Remember(enemy);
        intel.Contacts[enemy.Id] = replacement;
        pair.Sync();
        Assert.True(IntelBoard.Contacts(pair.Guest).Single().Key != renewed.Key,
            "a new observation between two pictures also gets a fresh identity");
    }

    public static void ShooterRevealKeepsItsPublicNumberWhilePrivateLaunchDetailsStayLocal()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var s = host.State;
        var intel = s.IntelOf(s.PlayerSideId);
        intel.Reveals.Clear();
        var at = new GeoPoint(25, 135);
        var reveal = new Contact { MoverId = 571, LastSeen = s.Now, FixTime = s.Now.AddMinutes(-15),
            Kind = ContactKind.Surface, DatumOf = DatumKind.LaunchPoint, Position = at,
            DatumFrom = at, DatumHalfAngleDeg = 180, DatumOuterNm = 25 };
        intel.Reveals.Add(reveal);
        var pair = new Pair(host);
        Contact Copy() => pair.Guest.State.IntelOf(s.PlayerSideId).Reveals.Single();
        var track = Copy().Track;
        s.IntelReports.Of(s.PlayerSideId).Reports.Add(new IntelReport { Id = 823, At = s.Now, SideId = s.PlayerSideId, Text = "New notice" });
        pair.Sync();
        Assert.True(Copy().Track == track && Copy().FixTime == default && Copy().MoverId == 0,
            "an unrelated report preserves the reveal without shooter identity or launch time");
        intel.Reveals.Clear();
        pair.Sync();
        intel.Reveals.Add(reveal);
        pair.Sync();
        Assert.True(Copy().Track != track, "a new observation has a new number");
    }

    public static void FogOffKeepsConvoyCategoryAndSelectionAcrossUpdates()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = false);
        var enemy = host.State.TaskForces.First(t => !host.State.IsPlayerSide(t.SideId) && t.Ships.Count > 0 && t.Convoy == null);
        enemy.Name = "Test convoy";
        enemy.PortId = null;
        enemy.Position = new GeoPoint(39.5, 134.5);
        enemy.Convoy = new Convoy { Number = 1, Ships = enemy.Ships.Count, Holding = true };
        var pair = new Pair(host);
        var guest = pair.Guest.State;
        var selected = guest.TaskForces.Single(t => t.Name == enemy.Name);
        enemy.Position = GeoPoint.Offset(enemy.Position, 90, 4);
        enemy.Convoy.EscortId = enemy.Ships.First().Id;
        pair.Sync();
        var seen = pair.Guest.GuestConvoys[selected.Id];
        Assert.True(guest.Mover(selected.Id) == selected && selected.Id < 0 && ContactMarkers.OnMap(guest, selected) &&
            ContactMarkers.IsConvoy(guest, selected) && IntelBoard.Contacts(pair.Guest).Single(t => t.MoverId == selected.Id).Convoy &&
            GeoPoint.DistanceNm(selected.Position, enemy.Position) < .01 && seen.Escorted && seen.Merchants == enemy.Ships.Count - 1,
            "selection follows the observed group and the dot and tooltip agree");
        enemy.PortId = "port";
        pair.Sync();
        Assert.True(guest.Mover(selected.Id) == null && !pair.Guest.GuestConvoys.ContainsKey(selected.Id), "departed convoy retired");
    }

    public static void TheCommandCardSharesOnlyPublicWarningsAndRetiresEachOnTheNextPicture()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var s = host.State;
        var field = s.Base("kadena");
        var at = s.Position(field);
        var raid = new Flight { Id = s.NextId(), Name = "Unseen raid", SideId = "red", UnitIni = "wp_tu-22m2",
            Position = GeoPoint.Offset(at, 90, 300), SpeedKnots = 460, FuelNm = 3000, MaxFuelNm = 3000,
            Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = field.id, Point = at } };
        for (int i = 0; i < 6; i++) raid.Airframes.Add(new Airframe { Id = s.NextId() });
        s.Flights.Add(raid);
        s.RaidsWarned.Add(raid.Id);
        var warning = s.Tell("blue", "Base threatened.", where: at);
        var pair = new Pair(host);
        var g = pair.Guest;
        Assert.True(g.GuestInbound.Count == 0 && g.State.Feed.Last().Stop == FastForwardStop.None,
            "unseen raid and ordinary notice");
        warning.Stops(FastForwardStop.BaseThreatened);
        pair.Sync();
        var flash = TopBarView.Of(g.State, g.Catalog, g.GuestInbound);
        Assert.True(flash?.Text == "Base threatened" && flash.Message == g.State.Feed.Last() &&
            flash.Message.Stop == warning.Stop, "same message gains urgency without changing the feed count");
        var seen = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, SideId = "red", LastSeen = s.Now,
            Position = GeoPoint.Offset(at, 90, 200), Count = 4 };
        s.IntelOf("blue").Contacts[raid.Id] = seen;
        pair.Sync();
        var row = g.GuestInbound.Single();
        Assert.True(row.Text == TopBarView.InboundNow(s, host.Catalog).Single().Text && row.Text.Contains("4 aircraft") &&
            GeoPoint.DistanceNm(row.Where, seen.Position) < 0.01 && g.State.Flights.All(f => f.Id != raid.Id),
            "only the contact estimate is shared, not the real aircraft");
        seen.SpeedKnots = 400;
        pair.Sync();
        Assert.True(g.GuestInbound.Single().Text.EndsWith("over it in 30 min") &&
            TopBarView.Of(g.State, g.Catalog, g.GuestInbound).More == 1, "ETA follows new evidence on the same minute");
        s.IntelOf("blue").Contacts.Clear();
        pair.Sync();
        Assert.True(g.GuestInbound.Count == 0 && TopBarView.Of(g.State, g.Catalog, g.GuestInbound).Text == "Base threatened",
            "the next public alert returns when a track expires");
    }

    public static void BaseControlAndPublicStrikeReportsInvalidateIntelligenceWithoutALiveContact()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var s = host.State;
        s.IntelOf(s.PlayerSideId).Contacts.Clear();
        var pair = new Pair(host);
        var g = pair.Guest;
        var place = s.Definition.bases.First(b => s.OwnerOf(b.id) == s.PlayerSideId && b.kind == BaseKind.AirBase);
        var revision = g.GuestIntelRevision;
        string prior = pair.Seat.Frame.Panels[3];
        s.SetOwner(place.id, "red");
        pair.Sync();
        Assert.True(pair.Seat.Frame.Panels[3] == prior && g.GuestIntelRevision > revision &&
            IntelBoard.Bases(g).Any(b => b.Key == place.id), "ownership refreshes an unchanged intelligence panel");
        s.RunwayDamagedUntil[place.id] = s.Now.AddHours(4);
        pair.Sync();
        string Shown(CampaignSim sim) => IntelBoard.Bases(sim).Single(b => b.Key == place.id).Struck;
        Assert.True(Shown(g).Contains("runway out") && Shown(g) == Shown(host) &&
            !g.State.RunwayDamagedUntil.ContainsKey(place.id), "share only the public strike line");
        s.RunwayDamagedUntil[place.id] = s.Now;
        pair.Sync();
        Assert.True(Shown(g) == "", "repaired bases lose the old strike line");
    }

    public static void DossiersIdentifyAnExistingTrackAndSurviveARejoinWithoutAnotherDetection()
    {
        CampaignSim World() => TestWorld.NewSim(c => c.fogOfWar = true, commanderTraits: true);
        var host = World();
        var s = host.State;
        var intel = s.IntelOf("blue");
        intel.Contacts.Clear();
        s.IntelReports.Of("blue").Dossiers.Clear();
        var group = s.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0 && EnemyCommanders.OfGroup(s, t.Id) != null);
        group.PortId = null;
        var person = EnemyCommanders.OfGroup(s, group.Id);
        var contact = new Contact { MoverId = group.Id, Kind = ContactKind.Surface, LastSeen = s.Now,
            Position = group.Position, Identified = true, Count = group.Ships.Count };
        contact.Remember(group);
        intel.Contacts[group.Id] = contact;
        var pair = new Pair(host, World());
        int Known(Pair p) => IntelBoard.Contacts(p.Guest).Single().CommanderId;
        Assert.True(Known(pair) == 0, "the existence of a post does not identify its holder");
        IntelReports.Meet(s, "blue", person, "contact");
        pair.Sync();
        Assert.True(Known(pair) == person.Id, "new evidence identifies a previously seen post");
        s.Now = s.Now.AddHours(1);
        Assert.True(!intel.Sees(group.Id, s.Now), "the held contact is no longer a live sighting");
        var again = new Pair(host, World());
        Assert.True(Known(again) == person.Id, "a confirmed association survives reconnect");
        person.Status = CommanderStatus.Captured;
        again.Sync();
        Assert.True(Known(again) == 0, "a captured commander is no longer shown at sea");
    }

    public static void MissionThreatsFollowTheVisibleMapWithoutCreatingHostSightings()
    {
        foreach (bool fog in new[] { false, true })
        {
            var host = TestWorld.NewSim(c => c.fogOfWar = fog);
            var s = host.State;
            var own = s.TaskForces.First(t => t.SideId == s.PlayerSideId);
            var enemy = s.TaskForces.First(t => t.SideId != s.PlayerSideId && t.Ships.Count > 0);
            enemy.PortId = null;
            own.Position = new GeoPoint(18, 155);
            enemy.Position = GeoPoint.Offset(own.Position, 90, 10);
            s.IntelOf(own.SideId).Contacts.Clear();
            var pair = new Pair(host);
            string Read(CampaignSim sim) => MissionPreview.DescribeThreats(MissionPreview.ThreatsNear(
                MissionPreview.ThreatPicture(sim.State, sim.Catalog, own.SideId), own.Position, 50, sim.State.Now));
            Assert.True(Read(host) == Read(pair.Guest) && (Read(host) == "none known") == fog &&
                s.IntelOf(own.SideId).Contacts.Count == 0, "visible movers, with no hidden contacts invented");
            enemy.Position = GeoPoint.Offset(own.Position, 90, 150);
            pair.Sync();
            Assert.True(Read(host) == "none known" && Read(pair.Guest) == Read(host), "a distant ship is out of range on both displays");
        }
    }

    public static void FogOffShowsPublicBaseCountsWithoutSendingTheRoster()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = false);
        var state = host.State;
        var port = state.Definition.bases.First(b => state.OwnerOf(b.id) == "red");
        var fleet = state.TaskForces.First(g => g.SideId == "red" && g.Ships.Count > 0);
        fleet.PortId = port.id;
        var wing = new Squadron { Id = state.NextId(), BaseId = port.id, SideId = "red", Name = "Field" };
        wing.Airframes.Add(new Airframe { Id = state.NextId(), UnitIni = "wp_mig-21", Status = AirframeStatus.Ready });
        state.Squadrons.Add(wing);
        var pair = new Pair(host);
        BaseSighting Read(CampaignSim sim) => sim.Invasions.Known(sim.State.PlayerSideId, sim.State.Base(port.id));
        var expected = Read(host);
        var shown = Read(pair.Guest);
        Assert.True(expected.ShipsInPort > 0 && expected.Aircraft > 0 && shown.ShipsInPort == expected.ShipsInPort &&
            shown.Aircraft == expected.Aircraft && shown.DescribeSites() == expected.DescribeSites() &&
            shown.DescribeLand() == expected.DescribeLand(), "same survey counts");
        Assert.True(pair.Guest.State.TaskForces.All(t => t.Id != fleet.Id) &&
            pair.Guest.State.Squadrons.All(q => q.Id != wing.Id), "no private roster");
        wing.Airframes[0].Status = AirframeStatus.Airborne;
        pair.Sync();
        Assert.True(Read(pair.Guest).Aircraft == expected.Aircraft - 1, "the current total replaces the previous one");
    }

    public static void CachedPanelsCannotAuthorizeMissingOwnersOrPrivateData()
    {
        foreach (string scenario in new[] { "bearing", "launcher", "plan", "owner", "cargo" })
        {
            bool fog = scenario != "owner";
            var host = TestWorld.NewSim(c => c.fogOfWar = fog);
            var guest = TestWorld.NewSim(c => c.fogOfWar = fog);
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            var s = host.State;
            var carrier = s.TaskForces.First(t => t.SideId == s.PlayerSideId && t.Ships.Count > 0);
            if (scenario == "cargo")
            {
                carrier.PortId = null;
                carrier.Convoy = new Convoy { PoolName = "Reinforcements", Number = 1 };
            }
            if (scenario == "launcher")
                s.Salvos.Add(new Salvo { Id = s.NextId(), SideId = "red", Position = new GeoPoint(25, 132),
                    Sighting = new Contact { Position = new GeoPoint(25, 132), LastSeen = s.Now, Count = 1 } });
            var link = new CampaignLink(host);
            var projection = new GuestProjection();
            var good = link.Capture("Map", true, 0);
            projection.Apply(guest, good);
            var points = guest.State.PointsOf(s.PlayerSideId);
            if (scenario == "cargo") carrier.Convoy = null;
            var bad = link.Capture("Map", true, 0);
            bad.Points += 21;
            if (scenario == "cargo") bad.Panels[5] = good.Panels[5];
            if (scenario == "owner")
            {
                var place = bad.Bases.First(b => b.Owner == "red");
                place.Owner = bad.Side;
                place.Friendly = true;
                bad.Panels[3] = good.Panels[3];
            }
            if (scenario == "bearing")
                bad.Tracks.Add(new MapTrack { Key = "track", HalfAngle = 181, Outer = 8 });
            if (scenario is "launcher" or "plan")
            {
                int index = scenario == "launcher" ? 6 : 3;
                var panel = MapBriefing.Read<Newtonsoft.Json.Linq.JObject>(bad.Panels[index]);
                if (scenario == "launcher") panel["Salvos"][0]["Sighting"]["DatumSensorId"] = 12;
                else ((Newtonsoft.Json.Linq.JArray)panel["LandPlans"]).Add(new Newtonsoft.Json.Linq.JObject
                    { ["FrontId"] = "korea", ["Arms"] = new Newtonsoft.Json.Linq.JArray() });
                bad.Panels[index] = MapBriefing.Compress(GuestProjection.Pack(panel));
            }
            bool rejected = false;
            try { projection.Apply(guest, bad); }
            catch (System.IO.InvalidDataException) { rejected = true; }
            Assert.True(rejected && projection.AppliedRevision == 1 && guest.State.PointsOf(s.PlayerSideId) == points,
                "reject before any mutation: " + scenario);
            projection.Apply(guest, link.Capture("Map", true, 0));
            Assert.True(projection.AppliedRevision == 3, "full repair after " + scenario);
        }
    }

    public static void AnInvalidBearingCannotCarryAHiddenRosterOrChangeTheVisibleMap()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var guest = TestWorld.NewSim(c => c.fogOfWar = true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host);
        var projection = new GuestProjection();
        projection.Apply(guest, link.Capture("Map", true, 0));
        int points = guest.State.PointsOf(guest.State.PlayerSideId);
        var wrong = link.Capture("Map", true, 0);
        wrong.Points += 10;
        wrong.Tracks.Add(new MapTrack { Key = "bearing", Outer = 12, Identified = true, Types = { "unknown" } });
        bool rejected = false;
        try { projection.Apply(guest, wrong); }
        catch (System.IO.InvalidDataException) { rejected = true; }
        Assert.True(rejected && projection.AppliedRevision == 1 && guest.State.PointsOf(guest.State.PlayerSideId) == points,
            "malformed bearings fail before mutation");
        projection.Apply(guest, link.Capture("Map", true, 0));
        Assert.True(projection.AppliedRevision == 3, "the next clean map still displays");
    }

    public static void ChartChangesAndMissileMovementPreserveOnlyContinuousSelections()
    {
        var host = TestWorld.NewSim(c => c.fogOfWar = true);
        var s = host.State;
        var hidden = new Salvo { Id = s.NextId(), SideId = "red", GroupId = 19, Weapon = "ssm",
            Position = new GeoPoint(27, 135), BaseId = "kadena", Count = 6,
            Sighting = new Contact { Position = new GeoPoint(27, 130), LastSeen = s.Now, Count = 2 } };
        s.Salvos.Add(hidden);
        var pair = new Pair(host);
        var seen = pair.Guest.State.Salvos.Single();
        s.Drawings.Add(new MapDrawing { Kind = "Marker", Lat = 30, Lon = 133 });
        pair.Sync();
        Assert.True(pair.Guest.State.Salvos.Single() == seen && seen.GroupId == 0 && seen.BaseId == null &&
            seen.Position.Lon == 130 && seen.Count == 2 && seen.Weapon == null, "drawing retains the filtered selection");
        hidden.Sighting.Position = new GeoPoint(28, 131);
        pair.Sync();
        Assert.True(pair.Guest.State.Salvos.Single() == seen && seen.Position.Lon == 131, "selected missiles follow their sighting");
        s.Salvos.Clear();
        pair.Sync();
        Assert.True(!pair.Guest.State.Salvos.Contains(seen), "removed on arrival");
        s.Salvos.Add(hidden);
        pair.Sync();
        Assert.True(pair.Guest.State.Salvos.Single() != seen, "a later sighting cannot resurrect the old selection");
    }

    public static void MultiplayerPortraitUsesOnlyBuiltInArtwork()
    {
        var host = TestWorld.NewSim(c => { });
        var display = TestWorld.NewSim(c => { });
        GuestProjection.UseDirectCommand(display);
        var book = new CommanderBook();
        book.portraits.Add(new PortraitEntry { file = "standard.png" });
        book.portraits.Add(new PortraitEntry { file = "selected.png" });
        host.State.Definition.commanders = display.State.Definition.commanders = book;
        host.State.Player = new PlayerCharacter { Portrait = "mod:selected.png" };
        var link = new CampaignLink(host);
        var projection = new GuestProjection();
        void Check(string expected)
        {
            var frame = link.Capture("Map", true, 0);
            projection.Apply(display, frame);
            Assert.True(display.State.Player.Portrait == expected, "shared manifest portrait");
        }
        Check("mod:selected.png");
        host.State.Player.Portrait = "mine:private.png";
        Check("mod:standard.png");
        host.State.Player.Portrait = "mod:unknown.png";
        Check("mod:standard.png");
        host.State.Player.Portrait = null;
        Check(null);
    }

    public static void TheSameCampaignIsVisibleWithoutTheOtherSidesPrivateRecords()
    {
        var host = TestWorld.NewSim();
        var guest = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var state = host.State;
        var copy = guest.State;
        string side = state.PlayerSideId;
        string enemy = state.TaskForces.First(t => t.SideId != side).SideId;
        string port = state.Definition.bases.First(b => state.OwnerOf(b.id) == side).id;
        string hidden = state.Definition.bases.First(b => state.OwnerOf(b.id) == enemy).id;
        state.Tell(side, "Supply received", where: new GeoPoint(30, 130));
        state.Tell(enemy, "Secret sailing");
        state.Drawings.Add(new MapDrawing { Kind = "Marker", Lat = 34, Lon = 128 });
        state.Salvos.Add(new Salvo { SideId = enemy, Weapon = "Unknown", BaseId = port, Sighting =
            new Contact { Position = new GeoPoint(32, 131), LastSeen = state.Now, Count = 3 } });
        state.RunwayDamagedUntil[port] = state.Now.AddHours(2);
        state.RunwayDamagedUntil[hidden] = state.Now.AddHours(4);
        state.BuildOrders.Add(new BuildOrder { Id = 700, SideId = side, BaseId = port });
        state.BuildOrders.Add(new BuildOrder { Id = 701, SideId = enemy, BaseId = hidden });
        state.IntelReports.Of(side).Reports.Add(new IntelReport { Id = 620, SideId = side, Text = "Unconfirmed", Wrong = true, MoverId = 7744 });
        state.IntelReports.Of(enemy).Reports.Add(new IntelReport { Id = 621, SideId = enemy, Text = "Private intelligence" });
        state.WarWill.Changes.Add(new WarWillChange { SideId = enemy, Cause = "Hidden cause", Known = false });
        var report = new BattleReport { PlayerSideId = side, EngagementId = 901, Fog = true, Where = "At sea" };
        report.Sides.Add(side, new SideResult { SideId = side, Victory = true });
        report.Sides.Add(enemy, new SideResult { SideId = enemy, Present = { "Hidden unit" } });
        state.Reports.Add(report);
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = new MapClient();
        var projection = new GuestProjection();
        MapMessage Receive()
        {
            var packet = MultiplayerLagTests.Transfer(updates.Publish(link.Capture("Map", true, 0)), true, out _);
            Assert.True(seat.Apply(packet), "board digest");
            projection.Apply(guest, seat.Frame);
            return packet;
        }
        Receive();
        Assert.True(copy.Drawings.Single().Lon == 128, "shared map annotation");
        if (state.Definition.fogOfWar)
            Assert.True(copy.Salvos.Single().Weapon == null && copy.Salvos.Single().BaseId == null &&
                copy.Salvos.Single().Position.Lat == 32, "visible salvo without its target or true position");
        Assert.True(copy.Feed.Last().Text == "Supply received" && copy.Feed.Last().Where?.Lon == 130 &&
            copy.Messages.All(m => m.SideId == side), "only messages for this side, including the map location");
        Assert.True(copy.RunwayDamagedUntil[port] == state.RunwayDamagedUntil[port] && !copy.RunwayDamagedUntil.ContainsKey(hidden) &&
            copy.BuildOrders.Any(o => o.Id == 700) && copy.BuildOrders.All(o => o.SideId == side), "friendly facilities and orders");
        var intel = copy.IntelReports.Of(side).Reports.Single(r => r.Id == 620);
        Assert.True(intel.Text == "Unconfirmed" && !intel.Wrong && intel.MoverId == 0 &&
            copy.WarWill.Changes.Last().Cause != "Hidden cause", "do not disclose ground truth");
        var after = copy.Reports.Single(r => r.EngagementId == 901);
        Assert.True(after.Player.Victory && !after.Enemy.Present.Any(), "debrief without hidden roster");
        Assert.True(copy.Command.HumanOnly && copy.Command.Nodes.Count == state.Command.Nodes.Count, "command tree");
        var node = state.Command.Nodes.First();
        var cached = copy.Command.Node(node.Id);
        Assert.True(Receive().Frame.Panels.All(p => p == null), "unchanged panels omitted");
        state.RunwayDamagedUntil.Remove(port);
        state.Drawings.Clear();
        state.BuildOrders.RemoveAll(o => o.Id == 700);
        state.Tell(side, "Runway open");
        node.EscortCap += 1;
        Receive();
        Assert.True(copy.Command.Node(node.Id) != cached && copy.Command.Node(node.Id).EscortCap == node.EscortCap,
            "the same post resolves to the current roster after a command decision");
        Assert.True(copy.Feed.Last().Text == "Runway open" && copy.Drawings.Count == 0 && !copy.RunwayDamagedUntil.ContainsKey(port) &&
            copy.BuildOrders.All(o => o.Id != 700), "changes while paused");
    }
}
