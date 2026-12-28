using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRelease25Tests
{
    private const string Type = "usaf_f-15c";

    private sealed class Pair
    {
        public readonly CampaignSim Sim = TestWorld.NewSim(), Guest = TestWorld.NewSim();
        public readonly CampaignLink Host;
        public readonly MapClient Seat;
        public readonly MapUpdates Stream = new MapUpdates();
        private readonly GuestProjection _projection = new GuestProjection();
        public readonly List<MapRequest> Requests = new List<MapRequest>();
        public long Now;

        public Pair()
        {
            GuestProjection.UseDirectCommand(Sim);
            GuestProjection.UseDirectCommand(Guest);
            Guest.GuestView = true;
            Host = new CampaignLink(Sim, () => Now);
            Guest.RemoteSeat = Seat = new MapClient(() => Now);
            Guest.SubmitOrder = request =>
            {
                Assert.True(Seat.Pending.Track(request, Now), "track once");
                Requests.Add(GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(request)));
            };
        }

        public void Sync()
        {
            var packet = Stream.Publish(Host.Capture("Map", true, 0), Now);
            Assert.True(Seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(packet))), "delivery");
            _projection.Apply(Guest, Seat.Frame);
            Seat.Displayed(Seat.Frame);
        }

        public Squadron AddFlight()
        {
            var s = Sim.State;
            s.StockOf("misawa").JetFuelT = 5000;
            var sq = new Squadron { Id = s.NextId(), BaseId = "misawa", SideId = s.PlayerSideId, Name = "Rebase" };
            for (int i = 0; i < 6; i++)
                sq.Airframes.Add(new Airframe { Id = s.NextId(), UnitIni = Type, Status = AirframeStatus.Ready });
            s.Squadrons.Add(sq);
            return sq;
        }
    }

    private static Decision Flight(int id, string name) => new Decision
    {
        Kind = "rebase", Id = id, Type = Type, Count = 4, Key = "atsugi", Text = "AirToAir", Callsign = name
    };

    public static void OneDispatchPerSourceUntilShownThenCancelOnlyThatRebase()
    {
        var w = new Pair();
        var a = w.AddFlight();
        var b = w.AddFlight();
        w.Sync();
        Assert.True(w.Guest.Decide(Flight(a.Id, "First")) == null &&
            w.Guest.Decide(Flight(a.Id, "First")) != null &&
            w.Guest.Forward("air-prepare", type: Type, squadron: a.Id, load: "AirToAir", count: 1) != null &&
            w.Guest.Decide(Flight(b.Id, "Second")) == null && w.Requests.Count == 2, "only the competing source waits");
        var reply = w.Host.Handle(w.Requests[0], "Map");
        Assert.True(reply.Error == null && w.Host.Handle(w.Requests[0], "Map").Error == null &&
            w.Sim.State.PendingFlights.Count(p => p.Rebase != null) == 1, "one rebase despite replay");
        w.Seat.Pending.Receive(reply);
        w.Seat.Pending.Tick(w.Seat.Frame, w.Now, 0, _ => { });
        Assert.True(w.Guest.Decide(Flight(a.Id, "Third")) != null, "receipt alone cannot unlock");
        w.Sync();
        w.Seat.Pending.Tick(w.Seat.Frame, w.Now, 0, _ => { });
        var item = w.Sim.State.PendingFlights.Single(p => p.Rebase != null);
        Assert.True(item.Airframes.Count == 4 && !w.Seat.Pending.Blocked(AirCommand.SourceKey(a.Id, 0, Type)), "exact flight shown");
        var launch = w.Seat.Request("air-release", index: item.Id);
        Assert.True(launch == null || w.Host.Handle(launch, "Map").Error != null, "cannot launch a rebase by hand");
        var cancel = w.Seat.Request("air-cancel", index: item.Id);
        string destination = item.Rebase.ToId;
        item.Rebase.ToId = "different";
        Assert.True(cancel != null && w.Host.Handle(cancel, "Map").Conflict &&
            w.Sim.State.PendingFlights.Contains(item), "changed destination");
        item.Rebase.ToId = destination;
        w.Sync();
        var current = w.Seat.Request("air-cancel", index: item.Id);
        Assert.True(current != null && w.Host.Handle(current, "Map").Error == null &&
            !w.Sim.State.PendingFlights.Contains(item) && a.Airframes.All(x => x.Status == AirframeStatus.Ready), "stopped");
        w.Sync();
        Assert.True(w.Guest.State.PendingFlights.All(p => p.Id != item.Id), "cancelled on both");
    }

    public static void RebaseCannotTakeAPartialFlightOrReuseACallsign()
    {
        foreach (bool nameTaken in new[] { false, true })
        {
            var w = new Pair();
            var sq = w.AddFlight();
            var other = w.AddFlight();
            w.Sync();
            Assert.True(w.Guest.Decide(Flight(sq.Id, "First")) == null, "request sent");
            var sim = w.Sim;
            w.Now = 100;
            var pending = sim.Air.Prepare(nameTaken ? other : sq, Type, sim.Rebases.LoadoutOf(Type).Name,
                4, nameTaken ? "First" : "Second", false, out _, unarmed: true);
            Assert.True(pending != null, "competing preparation");
            double fuel = sim.State.StockOf("misawa").JetFuelT;
            w.Now = 150;
            var reply = w.Host.Handle(w.Requests.Single(), "Map");
            Assert.True(reply.Error != null && sim.State.StockOf("misawa").JetFuelT == fuel &&
                sim.State.PendingFlights.Count(p => p.SquadronId == sq.Id || p.SquadronId == other.Id) == 1,
                "refusal preserves fuel and queue");
        }
    }

    public static void AlertChangesProtectDeletionAndAbsoluteSettingsButLeaveOtherLinesFree()
    {
        foreach (string action in new[] { "remove", "off", "on" })
        {
            var w = new Pair();
            var line = w.Sim.Alerts.Add("kadena", Type, "AirToAir", 2, out _);
            var other = w.Sim.Alerts.Add("kadena", Type, "AirToAir", 1, out _);
            w.Sync();
            string Ask(int id, string op) => w.Guest.Decide(new Decision { Kind = "alert-line", Text = op, Id = id });
            Assert.True(Ask(line.Id, action) == null && Ask(other.Id, "remove") == null, "independent requests");
            w.Now = 100;
            w.Sim.Alerts.SetCount(line, 4);
            line.AutoIntercept = action != "on";
            int held = w.Sim.Alerts.Held(line);
            w.Sync();
            w.Now = 150;
            var refused = w.Host.Handle(w.Requests[0], "Map");
            Assert.True(refused.Conflict && refused.Refresh && w.Sim.State.AlertLines.Contains(line) &&
                line.AutoIntercept == (action != "on") && held == 4 && w.Sim.Alerts.Held(line) == held,
                "stale answer did not alter armed aircraft");
            Assert.True(w.Host.Handle(w.Requests[1], "Map").Error == null &&
                !w.Sim.State.AlertLines.Contains(other), "unrelated removal");
            w.Sync();
            Assert.True(w.Guest.State.AlertLines.Single(l => l.Id == line.Id).Count == 4, "same count on both seats");
        }
    }

    public static void SameFrameWithdrawalOnlyRevokesAndSlowSavingDoesNotLaunchTwice()
    {
        var w = new Pair();
        var prompt = new MapPrompts { Encounter = 41, Deployment = "initial", Contact = "displayed" };
        w.Sim.ReadPrompts = () => prompt;
        void Refresh() => w.Host.Refresh(w.Stream, w.Seat.RequestRefresh().SyncId);
        void Present()
        {
            Assert.True(w.Seat.Apply(w.Stream.Publish(w.Host.Capture("Hold", true, 0), w.Now)), "hold");
            w.Seat.Displayed(w.Seat.Frame);
            var ack = w.Seat.DisplayAcknowledgement(prompt.ReadyKey(w.Seat.Frame, w.Seat.PresentedSync));
            Assert.True(ack != null && w.Host.Handle(ack, "Hold").Error == null, "fresh consent");
        }
        Refresh();
        Present();
        string first = prompt.ReadyKey(w.Seat.Frame, w.Seat.PresentedSync);
        w.Now = 40;
        var hidden = w.Seat.DisplayAcknowledgement();
        Assert.True(hidden != null && w.Host.Handle(hidden, "Hold").Error == null &&
            !w.Host.DeploymentPresented(first) && w.Seat.DisplayAcknowledgement(first) == null, "immediate revocation");
        w.Now = 200;
        Present();
        var start = new CampaignLink.BattleStart(w.Host);
        int saves = 0;
        string Checkpoint() { saves++; w.Now += 5100; return null; }
        Assert.True(!start.Ready(w.Host, Checkpoint, out var issue) && issue == null, "await a new presentation");
        Refresh();
        Present();
        Assert.True(start.Ready(w.Host, Checkpoint, out issue) && issue == null && saves == 1, "only one checkpoint");
        var changed = new CampaignLink.BattleStart(w.Host);
        Assert.True(!changed.Ready(w.Host, Checkpoint, out _), "slow second attempt");
        prompt.Deployment = "moved";
        Present();
        Assert.True(!changed.Ready(w.Host, Checkpoint, out issue) && issue != null && saves == 2, "different deployment");
        var timed = new CampaignLink.BattleStart(w.Host);
        Assert.True(!timed.Ready(w.Host, Checkpoint, out _), "wait");
        w.Now += 13000;
        Assert.True(!timed.Ready(w.Host, Checkpoint, out issue) && issue != null && saves == 3, "bounded waiting");
    }

    public static void WeatherDelayedSortieAndCancellationAreAcknowledgedOnBothMaps()
    {
        var catalog = new WeatherEffectsTests.SmallCraftCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog), TestWorld.Nav, catalog);
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(display);
        var group = sim.State.TaskForces.First(t => MapOrders.Docked(sim, t) && t.Name == "DESRON 15");
        group.Ships.Add(new Hull { Id = sim.State.NextShipId(), Name = "Patrol boat", UnitIni = "jmsdf_ptg_test", Fuel = 1 });
        sim.Weather.Sample = (at, time) => new WeatherSample { Point = at, Utc = time, SeaState = 7, WindKnots = 45 };
        var link = new CampaignLink(sim, () => 0);
        var client = new MapClient(() => 0);
        var projection = new GuestProjection();
        void Present()
        {
            Assert.True(client.Receive(link.Capture("Map", true, 0), true), "port update");
            projection.Apply(display, client.Frame);
        }
        Present();
        foreach (string action in new[] { "sortie", "cancel-sortie" })
        {
            var order = client.Request(action, unitId: group.Id);
            var receipt = link.Handle(order, "Map");
            Assert.True(receipt.Error == null && link.Handle(order, "Map").Error == null, "success including replay");
            Present();
            var ship = display.State.TaskForces.Single(t => t.Id == group.Id);
            Assert.True(!group.AtSea && !ship.AtSea && group.SailWhenCalm == (action == "sortie") &&
                group.SailWhenCalm == ship.SailWhenCalm, "matching port controls");
        }
        Assert.True(link.Handle(client.Request("cancel-sortie", unitId: group.Id), "Map").Error != null,
            "a different cancel needs an active sortie");
    }

    public static void SectorAssignmentUsesTheActualParentIncludingInPort()
    {
        var host = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var guest = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host, () => 0);
        var client = guest.RemoteSeat = new MapClient(() => 0);
        guest.GuestView = true;
        var state = host.State;
        var tree = state.Command;
        var group = state.TaskForces.First(t => state.IsPlayerSide(t.SideId) && !t.AtSea && tree.NodeOf(t.Id) != null);
        var target = tree.Nodes.First(n => n.Level == CommandLevel.Sector);
        var projection = new GuestProjection();
        void Receive()
        {
            Assert.True(client.Receive(link.Capture("Map", true, 0), true), "delivered");
            projection.Apply(guest, client.Frame);
            client.Displayed(client.Frame);
        }
        MapRequest sent = null;
        guest.SubmitOrder = r => sent = r;
        string Assign(string sector) => guest.Decide(new Decision { Kind = "sector", Id = group.Id, Text = sector });
        tree.AssignToSector(state, group.Id, null);
        Receive();
        Assert.True(Assign(target.SectorId) == null && link.Handle(sent, "Map").Error == null, "guest assigned docked group");
        Receive();
        Assert.True(guest.State.Command.NodeOf(group.Id).ParentId == target.Id, "sector on guest");
        Assert.True(Assign(null) == null, "guest detached");
        var other = tree.Nodes.First(n => n.Level == CommandLevel.Sector && n.Id != target.Id);
        Assert.True(tree.AssignToSector(state, group.Id, other.SectorId) == null, "competing host edit");
        Assert.True(link.Handle(sent, "Map").Conflict && tree.NodeOf(group.Id).ParentId == other.Id, "host edit kept");
        Receive();
        Assert.True(guest.State.Command.NodeOf(group.Id).ParentId == other.Id, "converged");
    }

    public static void ANewCommanderCannotBeRelievedByAnOutstandingOrder()
    {
        var host = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        var guest = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host, () => 0);
        var client = guest.RemoteSeat = new MapClient(() => 0);
        guest.GuestView = true;
        var projection = new GuestProjection();
        void Sync()
        {
            Assert.True(client.Receive(link.Capture("Map", true, 0), true), "shared command tree");
            projection.Apply(guest, client.Frame);
            client.Displayed(client.Frame);
        }
        var state = host.State;
        var post = state.Command.Nodes.First(n => n.Level == CommandLevel.TaskForce && n.PersonId > 0);
        Sync();
        MapRequest pending = null;
        guest.SubmitOrder = r => pending = r;
        Assert.True(guest.Decide(new Decision { Kind = "relieve", Id = post.Id, Target = post.PersonId }) == null,
            "guest reviewed current officer");
        Assert.True(Commanders.Relieve(state, post) == null, "host changed command");
        var vacancy = state.Command.Staff.ReplacementFor(post.Id);
        int replacement = vacancy.Candidates.First();
        Assert.True(Commanders.Pick(state, post, replacement) == null, "host appointed another officer");
        Assert.True(link.Handle(pending, "Map").Conflict && post.PersonId == replacement, "outdated order stopped");
        Sync();
        Assert.True(guest.State.Command.Node(post.Id).PersonId == replacement, "same officer on both screens");
    }

    public static void RelieveConfirmationBelongsToOneOfficerAtOnePost()
    {
        var confirm = new TwoClick();
        var now = new DateTime(1985, 1, 1);
        Assert.True(!confirm.Click(now, 1, 12) && !confirm.Click(now, 1, 13) &&
            !confirm.Click(now, 2, 13) && confirm.Click(now, 2, 13), "changed command or officer requires another press");
    }

    public static void ANewerSharedSlotIsNeitherReplacedNorRotated()
    {
        string root = Path.Combine(Path.GetTempPath(), "dcm-slots-" + Guid.NewGuid().ToString("N"));
        var slots = new CampaignSlots(root, true);
        Directory.CreateDirectory(slots.Folder);
        try
        {
            var sim = TestWorld.NewSim();
            var entries = Enumerable.Range(0, 4).Select(i => new SaveEntry
            {
                Shared = true, Folder = slots.Folder, Slot = "auto-" + i, Header = new CampaignSave.Header
                { Name = "Auto", ModVersion = i == 3 ? "1.0.7" : "1.0.5", Autosave = true }
            }).ToList();
            const string version = "1.0.5";
            var last = entries.Last();
            Assert.True(!CampaignSlots.Pruned(entries, null, 3, current: version).Contains(last), "reserved in rotation");
            last.Header.Autosave = false;
            last.Header.Name = "Exit";
            string file = Path.Combine(slots.Folder, last.Slot + SaveFolder.StateSuffix);
            string json = CampaignSave.Write(sim.State, last.Header);
            File.WriteAllText(file, json);
            string chosen = SaveSlots.Named("Exit", CampaignSlots.Existing(entries, version));
            Assert.True(chosen != last.Slot && !slots.CanReplace(last.Slot, version) &&
                File.ReadAllText(file) == json, "exit save does not overwrite the newer file");
            last.Header.ModVersion = version;
            Assert.True(!slots.CanReplace(last.Slot, version), "embedded writer still protected");
            last.Shared = false;
            Assert.True(SaveSlots.Named("Exit", CampaignSlots.Existing(entries, version)) == last.Slot, "solo naming unchanged");
        }
        finally { Directory.Delete(root, true); }
    }
}
