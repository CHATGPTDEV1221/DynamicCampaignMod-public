using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerHistoryTests
{
    public static void AFullArchiveSurvivesSnapshotsAndPagesOnlyTheReviewedVersion()
    {
        var (host, group) = MultiplayerSyncTests.AtSea();
        var display = TestWorld.NewSim(c => c.fogOfWar = true);
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        display.GuestView = true;
        var seat = display.RemoteSeat = new MapClient(() => 0);
        var projection = new GuestProjection();
        long clock = 0;
        var link = new CampaignLink(host, () => clock);
        var updates = new MapUpdates();
        var s = host.State;
        string side = s.PlayerSideId;
        string enemy = s.Definition.sides.First(o => o.id != side).id;
        var random = new Random(445);
        for (int i = 1; i <= 100; i++)
        {
            var report = new BattleReport { EngagementId = i, PlayerSideId = side, At = s.Now, Where = "At sea", Fog = true };
            report.Sides.Add(side, new SideResult { SideId = side, Victory = true });
            report.Sides.Add(enemy, new SideResult { SideId = enemy, Present = { "Hidden ship" } });
            var data = new byte[12500];
            random.NextBytes(data);
            report.AfterBattle.Add("海 " + Convert.ToBase64String(data));
            s.Reports.Add(report);
        }
        string Save() => CampaignSave.Write(s, new CampaignSave.Header { CampaignId = s.Definition.Id,
            PlayerSideId = side, CampaignTime = s.Now });
        string original = Save();
        MapMessage Sync(long now, string phase = "Map")
        {
            var frame = link.Capture(phase, true, 0);
            var packet = MultiplayerLagTests.Transfer(updates.Publish(frame, now), true, out int bytes);
            Assert.True(bytes <= MapTransport.Limit + 4 && seat.Apply(packet) &&
                MapUpdates.Digest(seat.Frame) == MapUpdates.Digest(frame), "transfer and reconstruct");
            projection.Apply(display, seat.Frame);
            seat.Displayed(seat.Frame);
            return packet;
        }
        void Repair()
        {
            link.Refresh(updates, seat.RequestRefresh().SyncId);
            Assert.True(Sync(0).Previous == 0, "fresh baseline");
        }
        Repair();
        for (int i = 1; i < 50; i++) Assert.True(Sync(i).Previous > 0, "ordinary delta");
        Assert.True(Sync(50).Previous == 0 && Sync(5050).Previous == 0 &&
            Sync(5100, "Hold").Previous == 0 && Sync(5200).Previous == 0, "periodic and phase barriers");
        Assert.True(Save() == original && s.Reports.Count == 100 && display.State.Reports.Count == 64,
            "host archive intact, guest index bounded");
        var restored = CampaignSave.Read(original, s.Definition, out _, out string reason);
        Assert.True(restored != null && restored.Reports.Count == 100, reason ?? "host archive reloaded");
        var reopened = new DynamicCampaignMod.Core.Sim.CampaignSim(restored, TestWorld.Nav, host.Catalog);
        GuestProjection.UseDirectCommand(reopened);
        var rejoin = new CampaignLink(reopened, () => 0);
        var reconnect = new MapClient(() => 0);
        var savedPicture = rejoin.Capture("Map", true, 0);
        var resend = MultiplayerLagTests.Transfer(new MapUpdates().Publish(savedPicture, 0), true, out int size);
        Assert.True(size <= MapTransport.Limit + 4 && reconnect.Apply(resend) &&
            MapUpdates.Digest(reconnect.Frame) == MapUpdates.Digest(savedPicture), "rejoin full map after save reload");
        var freshDisplay = TestWorld.NewSim(c => c.fogOfWar = true);
        GuestProjection.UseDirectCommand(freshDisplay);
        freshDisplay.GuestView = true;
        freshDisplay.RemoteSeat = reconnect;
        new GuestProjection().Apply(freshDisplay, reconnect.Frame);
        Assert.True(freshDisplay.State.Reports.Count == 64, "rejoined display retains its bounded history");
        int shown = 0;
        ReportPacket Ask()
        {
            var report = display.State.Reports.First();
            Assert.True(report.EngagementId == 37 && report.Player.Victory && report.AfterBattle.Count == 0, "compact index");
            seat.Reports.Open(seat, report, detail =>
            {
                Assert.True(detail?.Report.AfterBattle.Single() == s.Reports[36].AfterBattle.Single() &&
                    detail.Report.Enemy.Present.Count == 0, "filtered detail");
                shown++;
            });
            var message = new MapMessage { Report = seat.Reports.Tick(seat, 1) };
            Assert.True(message.Report != null && message.Allowed(true) && !message.Allowed(false), "query direction");
            return MultiplayerLagTests.Transfer(message, false, out _).Report;
        }
        var request = Ask();
        string session = request.Session;
        request.Session = "old";
        Assert.True(link.ReportPage(request) == null, "wrong session");
        request.Session = session;
        request.Side = enemy;
        Assert.True(link.ReportPage(request) == null, "wrong side");
        request.Side = side;
        link.RequestPage(request);
        Assert.True(link.TakePage(false) == null, "congestion holds the small query");
        clock = ReportArchive.TimeoutMs;
        Assert.True(link.TakePage(true) == null, "a request expiring under pressure is never sent");
        link.RequestPage(request);
        var latest = Ask();
        link.RequestPage(latest);
        var reply = new MapMessage { Report = link.TakePage(true) };
        Assert.True(reply.Report?.Number == latest.Number && latest.Number != request.Number, "the latest open page wins");
        Assert.True(link.TakePage(true) == null, "one page, without resending from the guest");
        Assert.True(reply.Report?.Page.Length > 0 && reply.Allowed(false) && !reply.Allowed(true), "page direction");
        var delivered = MultiplayerLagTests.Transfer(reply, true, out _).Report;
        seat.Backlogged = true;
        seat.Reports.Receive(delivered, 9900);
        seat.Reports.Expire(10001);
        Assert.True(shown == 0, "a timely page is retained behind an unpresented frame");
        seat.Backlogged = false;
        seat.Reports.Tick(seat, 10002);
        Assert.True(shown == 1, "on-demand delivery after backlog");
        var old = link.ReportPage(Ask());
        link.RequestPage(request);
        Repair();
        Assert.True(link.TakePage(true) == null, "an unsent query cannot cross a repair");
        seat.Reports.Receive(old);
        seat.Reports.Tick(seat, 3);
        Assert.True(shown == 1 && link.ReportPage(request) == null, "old sync retired");
        var changed = Ask();
        var stale = link.ReportPage(changed);
        s.Reports[36].AfterBattle[0] += " correction";
        Assert.True(link.ReportPage(changed).Page == "", "reject corrected report before publication");
        Sync(5300);
        seat.Reports.Receive(stale);
        seat.Reports.Tick(seat, 4);
        Assert.True(shown == 1, "replacement blocks late page");
        s.Reports.Last().AfterBattle.Add(new string('海', 1500000));
        Sync(5400);
        var label = seat.Reports.Open(seat, display.State.Reports.Last(), _ => shown++);
        Assert.True(label.Contains("too large") && seat.Reports.Tick(seat, 5) == null, "oversized page stays on host");
        // A congested writer replaces the queued delta with a complete, verified frame.
        var queue = new OutboundQueue();
        for (int i = 0; i < 6; ++i)
        {
            var packet = updates.Publish(link.Capture("Map", true, 0), 5500 + i * 100);
            Assert.True(queue.Add(packet, i * 100), "archive fits the queue");
        }
        Assert.True(queue.Count == 4, "coalesced under pressure");
        byte[] last = null;
        while (queue.Count > 0)
        {
            last = queue.Take(0);
            queue.Written();
        }
        var full = GuestProjection.Unpack<MapMessage>(System.Text.Encoding.UTF8.GetString(last));
        Assert.True(full.Previous == 0 && seat.Apply(full) &&
            MapUpdates.Digest(seat.Frame) == MapUpdates.Digest(updates.Latest), "complete replacement");
        projection.Apply(display, seat.Frame);
        seat.Displayed(seat.Frame);
        var order = seat.Request("rules", unitId: group.Id);
        Assert.True(link.Handle(order, "Map").Error == null, "orders still work");
    }
}
