using System;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerReliabilityTests
{
    public static void StreamingDigestPreservesTheFullFrameIncludingUnicode()
    {
        var frame = new CampaignLink(TestWorld.NewSim()).Capture("Map", true, 0);
        frame.Commander = "Admiral — 艦隊";
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = System.Text.Encoding.UTF8.GetBytes(GuestProjection.Pack(frame));
        Assert.True(MapUpdates.Digest(frame) == Convert.ToBase64String(sha.ComputeHash(bytes)), "same serialized picture");
    }

    public static void RetriedPurchaseDoesNotBuyTwice()
    {
        var sim = GameMasterWorlds.Start("east_asia_1985", newRules: true);
        GuestProjection.UseDirectCommand(sim);
        sim.State.Points[sim.State.PlayerSideId] = 1000;
        var link = new CampaignLink(sim);
        var seat = new MapClient();
        seat.Receive(link.Capture("Map", true, 0), true);
        string side = sim.State.PlayerSideId;
        var buy = seat.Request("decision");
        buy.Type = GuestProjection.Pack(new Decision { Kind = "tonnage" });
        var before = sim.State.PointsOf(side);
        var answer = link.Handle(buy, "Map");
        var paid = sim.State.PointsOf(side);
        Assert.True(answer.Error == null && paid < before, "purchase accepted");
        link.Handle(seat.Request("pause"), "Map");
        link.Capture("Hold", true, 0);
        Assert.True(link.Handle(buy, "Hold").Error == null && sim.State.PointsOf(side) == paid, "receipt survives phase change");
        buy.Type = GuestProjection.Pack(new Decision { Kind = "transport" });
        Assert.True(link.Handle(buy, "Hold").Error != null, "edited duplicate rejected");
        buy.Type = GuestProjection.Pack(new Decision { Kind = "tonnage" });
        Assert.True(link.Handle(buy, "Map").Error == null && sim.State.PointsOf(side) == paid, "delayed duplicate not charged");
    }

    public static void BusyIsNotProofOfDeliveryAndOldSignalsCannotFinishTheNextAttempt()
    {
        var host = new BattleParty(123, CampaignInvite.Create(11, 22, "campaign"), true);
        BattleParty.Step Tick(int phase, bool battle, bool busy = false, bool transfer = false) =>
            host.Advance(phase, battle, true, null, true, busy, transfer);
        Tick(1, false);
        host.Bind(2, 77, 1);
        Tick(2, true);
        Assert.True(Tick(2, true, true) == BattleParty.Step.Wait && Tick(2, true) == BattleParty.Step.Wait &&
            host.Mission == BattleParty.Transfer.Ambiguous, "busy to idle cannot justify a resend");
        Assert.True(!host.Stalled("transfer", 0) && host.Stalled("transfer", 50), "wait can offer recovery");
        Tick(2, true, transfer: true);
        Assert.True(host.Mission == BattleParty.Transfer.Started && !host.Stalled("loading", 51), "progress resets wait");
        string old = host.Listener(2);
        host.ConfirmLoaded(old);
        Assert.True(host.Mission == BattleParty.Transfer.Loaded, "loaded once");
        Tick(3, false);
        host.Bind(4, 77, 2);
        Tick(4, true);
        host.ConfirmLoaded(old);
        Assert.True(Tick(4, true) == BattleParty.Step.SendMission && Tick(4, true) == BattleParty.Step.Wait,
            "stale receipt ignored, one new send");
    }

    public static void CheckpointReadbackPrecedesPublicationAndRotation()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "old.json"), "good");
            foreach (bool corrupt in new[] { true, false })
            {
                try
                {
                    SaveFolder.PublishCheckpoint(folder, "new", "state", "meta",
                        (p, data) => File.WriteAllText(p, corrupt ? "bad" : data),
                        (state, meta) => throw new IOException("unreadable state"));
                    Assert.True(false, "invalid generation must fail");
                }
                catch (IOException) { }
                Assert.True(Directory.GetFiles(folder).Length == 1 && File.ReadAllText(Path.Combine(folder, "old.json")) == "good",
                    "previous generation retained");
            }
            SaveFolder.PublishCheckpoint(folder, "new", "state", "meta", File.WriteAllText, (state, meta) =>
                Assert.True(!File.Exists(Path.Combine(folder, "new.json")), "readback before publication"));
            Assert.True(Directory.GetFiles(folder).Length == 3, "both generations present");
        }
        finally { Directory.Delete(folder, true); }
    }

    public static void CorruptLatestSaveRequiresConfirmationBeforeRollback()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var sim = TestWorld.NewSim();
            var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, SavedAt = DateTime.Now,
                CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId, Name = "Earlier" };
            File.WriteAllText(Path.Combine(folder, "old.json"), CampaignSave.Write(sim.State, header));
            File.WriteAllText(Path.Combine(folder, "old.meta.json"), "{");
            var entries = SaveFolder.List(folder, File.WriteAllText, _ => { });
            Assert.True(entries.Count == 1 && !SaveFolder.HasNewerUnreadable(folder, entries), "metadata recovered from state");
            File.WriteAllText(Path.Combine(folder, "new.json"), "{");
            entries = SaveFolder.List(folder, File.WriteAllText, _ => { });
            Assert.True(entries.Single().Slot == "old" && SaveFolder.HasNewerUnreadable(folder, entries),
                "do not silently fall back when the newest save is unreadable");
        }
        finally { Directory.Delete(folder, true); }
    }

    public static void ConcurrentBaseEditsAndDelayedReceiptsAreIndependent()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var s = sim.State;
        var bases = s.Definition.bases.Where(b => s.OwnerOf(b.id) == s.PlayerSideId).Take(2).ToArray();
        long now = 0;
        var link = new CampaignLink(sim, () => now);
        var guest = new MapClient(() => now);
        guest.Receive(link.Capture("Map", true, 0), true);
        MapRequest Set(int i)
        {
            var d = new Decision { Kind = "supply-priority", Place = bases[i].id, Count = (int)SupplyPriority.High };
            d.Expected = DecisionGuard.Expected(s, d);
            var request = guest.Request("decision");
            request.Type = GuestProjection.Pack(d);
            return request;
        }
        var first = Set(0);
        var other = Set(1);
        var changed = s.PriorityOf(bases[0].id) == SupplyPriority.Low ? SupplyPriority.High : SupplyPriority.Low;
        BaseOrders.PlayerSetsPriority(s, sim.Flow, bases[0].id, changed);
        now += 100;
        link.Capture("Map", true, 0);
        Assert.True(link.Handle(first, "Map").Error == DecisionGuard.Conflict && s.PriorityOf(bases[0].id) == changed, "no stale overwrite");
        Assert.True(link.Handle(other, "Map").Error == null && s.PriorityOf(bases[1].id) == SupplyPriority.High, "independent edit");
        Assert.True(link.Handle(first, "Map").Error == DecisionGuard.Conflict, "older exact receipt retained");
        first.Type = other.Type;
        Assert.True(link.Handle(first, "Map").Error != null, "number reuse with changed payload refused");
    }

    public static void UncertainPurchaseWaitsForTheHostPicture()
    {
        var pending = new PendingCommands();
        var frame = new MapFrame { Session = "active", Revision = 1 };
        int finished = 0;
        var buy = new MapRequest { Session = frame.Session, Number = 1, Exclusive = "yard", Completed = e => finished++ };
        Assert.True(pending.Track(buy, 0) && pending.Blocked("yard"), "purchase reserved");
        pending.Receive(new MapReply { Session = "old", Number = 1, Revision = 1 });
        Assert.True(pending.Tick(frame, 8001, 0, _ => { }) && pending.Blocked("yard") && finished == 0, "resync before retry");
        pending.BindRecovery(2);
        frame.Revision++;
        pending.Tick(frame, 8100, 1, _ => { });
        Assert.True(pending.Blocked("yard"), "earlier sync cannot release a later purchase");
        pending.Tick(frame, 8101, 2, error => Assert.True(error != null, "uncertain outcome"));
        Assert.True(!pending.Blocked("yard") && finished == 1, "released after fresh picture");
        buy.Number++;
        pending.Track(buy, 8200);
        pending.Receive(new MapReply { Session = frame.Session, Number = buy.Number, Revision = 3 });
        pending.Tick(frame, 8300, 2, _ => { });
        Assert.True(finished == 1, "receipt alone is not the applied picture");
        frame.Revision++;
        pending.Tick(frame, 8400, 2, e => Assert.True(e == null, "applied"));
        Assert.True(finished == 2, "one completion per request");
    }

    public static void ALateReceiptAfterResyncRequiresItsOwnDisplayedRevision()
    {
        var pending = new PendingCommands();
        var frame = new MapFrame { Session = "active", Revision = 18 };
        int finishes = 0;
        var order = new MapRequest { Session = frame.Session, Number = 1, Exclusive = "contact/12",
            Completed = error => { Assert.True(error == null, "already applied"); finishes++; } };
        Assert.True(pending.Track(order, 0) && pending.Tick(frame, 8000, 1, _ => { }), "timed out");
        pending.BindRecovery(2);
        pending.Receive(new MapReply { Session = frame.Session, Number = 1, Revision = 20, SavePending = true });
        frame.Revision = 19;
        pending.Tick(frame, 8100, 2, _ => { });
        Assert.True(finishes == 0 && pending.Blocked(order.Exclusive), "this repair predates the newly confirmed result");
        frame.Revision = 20;
        pending.Tick(frame, 8200, 2, error => Assert.True(error == SharedRecovery.SavePending, "retry saving only"));
        pending.Tick(frame, 8300, 2, _ => { });
        Assert.True(finishes == 1 && !pending.Blocked(order.Exclusive) &&
            pending.Feedback.Lines.Single().Contains(SharedRecovery.SavePending), "already applied, never submit another resolution");
    }

    public static void FleetPlansUseOnlyVisibleSessionChoices()
    {
        foreach (bool fog in new[] { true, false })
        {
            var (sim, fleet) = AdmiraltyTests.Threatened(fog: fog);
            GuestProjection.UseDirectCommand(sim);
            while (fleet.Ships.Count < Admiralty.MinSortieShips)
                fleet.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = fleet.Ships[0].UnitIni, Fuel = 1 });
            if (fog)
                sim.State.IntelOf(sim.State.PlayerSideId).Contacts[fleet.Id] = new Contact
                {
                    MoverId = fleet.Id, Position = fleet.Position, LastSeen = sim.State.Now, Kind = ContactKind.Surface,
                    Count = fleet.Ships.Count, Identified = false
                };
            var host = new CampaignLink(sim);
            var guest = new MapClient();
            guest.Receive(host.Capture("Map", true, 0), true);
            var display = TestWorld.NewSim(c => c.fogOfWar = fog);
            GuestProjection.UseDirectCommand(display);
            display.GuestView = true;
            new GuestProjection().Apply(display, guest.Frame);
            var target = display.Admiralty.PlanTargets(OperationTemplate.FleetAction).First();
            var draft = display.Admiralty.Draft(OperationTemplate.FleetAction, target);
            Assert.True(target.MoverId == 0 && !target.Key.Contains("fleet:") && draft.Phases.All(p => p.TargetId == 0 &&
                p.TargetHulls.Count == 0), "no enemy identifiers");
            var choice = Plan(draft);
            var unrelated = new CampaignLink(sim);
            var other = new MapClient();
            other.Receive(unrelated.Capture("Map", true, 0), true);
            Assert.True(Submit(unrelated, other, choice) != null, "different session");
            fleet.Position = DynamicCampaignMod.Core.Geo.GeoPoint.Offset(fleet.Position, 90, 0.05);
            if (fog) sim.State.IntelOf(sim.State.PlayerSideId).Contacts[fleet.Id].Position = fleet.Position;
            choice.EditedAreas = new[] { 0 };
            Assert.True(Submit(host, guest, choice) != null, "no manual fleet coordinates");
            choice.EditedAreas = null;
            Assert.True(Submit(host, guest, choice) == null, "legal guest target accepted");
        }
    }

    private static Decision Plan(PlanDraft draft) => new Decision
    {
        Kind = "plan", Count = (int)draft.Template, Key = draft.Target.Key,
        Hours = draft.Phases.Select(p => p.DurationHours).ToArray(), Areas = draft.Phases.Select(p => p.Area).ToArray()
    };

    private static string Submit(CampaignLink host, MapClient seat, Decision d)
    {
        var request = seat.Request("decision");
        request.Type = GuestProjection.Pack(d);
        return host.Handle(request, "Map").Error;
    }

    public static void UnchangedStaffPickRetainsTheOriginalOperation()
    {
        var (sim, _) = AdmiraltyTests.Threatened();
        GuestProjection.UseDirectCommand(sim);
        var offer = sim.Admiralty.OfferOperation(sim.State.PlayerSideId, OperationTemplate.SeaControl);
        var phases = offer.Phases.ToArray();
        var host = new CampaignLink(sim);
        var guest = new MapClient();
        guest.Receive(host.Capture("Map", true, 0), true);
        var display = TestWorld.NewSim(c => c.fogOfWar = sim.State.Definition.fogOfWar);
        GuestProjection.UseDirectCommand(display);
        display.GuestView = true;
        new GuestProjection().Apply(display, guest.Frame);
        var choice = Plan(display.Admiralty.ChangeDraft(display.State.Operations.Single(o => o.Id == offer.Id)));
        choice.Index = 1;
        choice.Id = offer.Id;
        Assert.True(Submit(host, guest, choice) == null && offer.Status == OrderStatus.Active &&
            phases.SequenceEqual(offer.Phases), "same operation and phases accepted");
    }
}
