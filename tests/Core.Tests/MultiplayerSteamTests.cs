using System;
using System.Collections.Concurrent;
using System.Threading;
using DynamicCampaignMod.Core.Multiplayer;

internal static class MultiplayerSteamTests
{
    // Stand in for Steam's reliable delivery only. Exercise the production handshake, framing,
    // serialization, host order checks and guest projection without signing in to Steam.
    private sealed class Channel : ICampaignChannel
    {
        internal Channel Other;
        internal readonly ulong User;
        internal readonly ConcurrentQueue<(ulong From, int Channel, byte[] Data)> Inbox = new();
        internal int Closed, Sent, Busy;
        internal volatile bool Blocked, Waiting;

        internal Channel(ulong user) { User = user; }

        public bool TrySend(ulong recipient, int channel, byte[] packet)
        {
            if (Blocked) { Waiting = true; return false; }
            if (Busy > 0) { Busy--; return false; }
            Assert.True(recipient == Other.User && packet.Length <= 65536 && Closed == 0, "wrong endpoint or packet");
            Other.Inbox.Enqueue((User, channel, packet));
            Sent++;
            return true;
        }

        public bool Receive(int channel, out ulong sender, out byte[] packet)
        {
            if (Inbox.TryDequeue(out var next))
            {
                Assert.True(next.Channel == channel, "wrong channel");
                sender = next.From;
                packet = next.Data;
                return true;
            }
            sender = 0;
            packet = null;
            return false;
        }

        public void Close(ulong recipient, int channel) { Closed = channel; }
    }

    private static (Channel Host, Channel Guest) Pair()
    {
        var host = new Channel(11);
        var guest = new Channel(22) { Other = host };
        host.Other = guest;
        return (host, guest);
    }

    private static void Wait(Func<bool> done) =>
        Assert.True(SpinWait.SpinUntil(done, TimeSpan.FromSeconds(10)), "campaign link timed out");

    private static MapMessage Read(MapConnection link)
    {
        MapMessage packet = null;
        Wait(() => link.TryRead(out packet) || link.Error != null);
        Assert.True(packet != null, link.Error ?? "missing packet");
        return packet;
    }

    public static void InvitationsIdentifyTheInviterGuestAndCampaignOnly()
    {
        var invite = CampaignInvite.Create(11, 22, "pacific_1985");
        string code = invite.Encode();
        var parsed = CampaignInvite.Parse(code, 22, 11);
        Assert.True(parsed != null && parsed.Session == invite.Session && parsed.Channel == invite.Channel &&
            parsed.Campaign == "pacific_1985" && CampaignInvite.Parse(code, 22, null) != null, "callback or launch");
        Assert.True(CampaignInvite.Parse(code, 33, 11) == null && CampaignInvite.Parse(code, 22, 33) == null,
            "forwarded or forged invite");
        foreach (string invalid in new[] { "+connect_lobby 123", "", code + "/bad", code + " +exec",
            code + ":extra", code.Replace(invite.Session.ToString("N"), "bad"), new string('x', 300) })
            Assert.True(CampaignInvite.Parse(invalid, 22, null) == null, "foreign or malformed launch argument");
    }

    public static void AcceptedSteamLobbyConnectsOnceAsSoonAsBothSeatsAreVerified()
    {
        foreach (bool delayed in new[] { false, true })
        {
            var (a, b) = Pair();
            var invite = CampaignInvite.Create(11, 22, "campaign");
            var join = new CampaignJoin(123, CampaignInvite.Parse(invite.Encode(), 22, 11), 0);
            Assert.True(!join.Party.Hosting && join.Party.Matches(123, 11, 22, 11, 22, 2), "the guest's joined lobby");
            using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
            long now = 0;
            if (delayed)
            {
                Assert.True(!join.TryStart(now, LobbyRecovery.Membership.Unavailable, false) && !join.Due(now + 1),
                    "wait for an incomplete roster without polling every frame");
                now += LobbyRecovery.PollMs;
                Assert.True(!join.TryStart(now, LobbyRecovery.Membership.Verified, true), "wait for the tactical plugin");
                now += LobbyRecovery.PollMs;
            }
            Assert.True(join.TryStart(now, LobbyRecovery.Membership.Verified, false), "no second confirmation");
            using var guest = MapConnection.ViaPeer(new CampaignPeer(b, join.Party.Invite, false), false, "v1", () => "map");
            Wait(() => host.Connected && guest.Connected);
            Assert.True(!join.TryStart(now + 2000, LobbyRecovery.Membership.Verified, false), "no repeated connection");
        }
    }

    public static void FailedSteamJoinRequiresRetryAndCannotOutliveItsInvitation()
    {
        var replaced = new CampaignJoin(123, CampaignInvite.Create(11, 22, "campaign"), 10);
        Assert.True(!replaced.TryStart(10, LobbyRecovery.Membership.Replaced, false), "changed lobby refused");
        var join = new CampaignJoin(456, CampaignInvite.Create(11, 22, "campaign"), 10);
        Assert.True(join.TryStart(1010, LobbyRecovery.Membership.Verified, false), "verified attempt");
        Assert.True(!join.TryStart(2010, LobbyRecovery.Membership.Verified, false), "failure never loops");
        join.Retry();
        Assert.True(!join.TryStart(2010, LobbyRecovery.Membership.Unavailable, false), "retry verifies again");
        Assert.True(join.TryStart(3010, LobbyRecovery.Membership.Verified, false), "explicit retry");
        join.Retry();
        Assert.True(join.Expired(300010) && !join.TryStart(300010, LobbyRecovery.Membership.Verified, false), "expired");
    }

    public static void OnlyTheInvitedPeerCanStartAndLargeFramesSurviveBackpressure()
    {
        var (a, b) = Pair();
        var invite = CampaignInvite.Create(11, 22, "campaign");
        var wrong = new byte[17];
        invite.Session.ToByteArray().CopyTo(wrong, 0);
        wrong[16] = 9;
        a.Inbox.Enqueue((33, invite.Channel, wrong));
        a.Inbox.Enqueue((22, invite.Channel, new byte[17]));
        a.Busy = 2;
        using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
        using var guest = MapConnection.ViaPeer(new CampaignPeer(b, invite, false), false, "v1", () => "map");
        Wait(() => host.Connected && guest.Connected);
        var payload = new string('x', 720000);
        host.Send(new MapMessage { Frame = new MapFrame { Commander = payload } });
        Assert.True(Read(guest).Frame.Commander == payload && a.Sent > 11 && a.Busy == 0, "fragmented map");
        host.Dispose();
        guest.Dispose();
        Assert.True(a.Closed == invite.Channel && b.Closed == invite.Channel, "close campaign channel");
        var fresh = CampaignInvite.Create(11, 22, "campaign");
        Assert.True(fresh.Session != invite.Session, "new invitation");
        a.Closed = b.Closed = 0;
        using var again = MapConnection.ViaPeer(new CampaignPeer(a, fresh, true), true, "v1", () => "map");
        using var joined = MapConnection.ViaPeer(new CampaignPeer(b, fresh, false), false, "v1", () => "map");
        Wait(() => again.Connected && joined.Connected);
    }

    public static void SteamRejectsDifferentBuildsAndTerrain()
    {
        foreach (bool differentBuild in new[] { true, false })
        {
            var (a, b) = Pair();
            var invite = CampaignInvite.Create(11, 22, "campaign");
            using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
            using var guest = MapConnection.ViaPeer(new CampaignPeer(b, invite, false), false,
                differentBuild ? "v2" : "v1", () => differentBuild ? "map" : "other");
            Wait(() => host.Error != null && guest.Error != null);
            Assert.True(!host.Connected && !guest.Connected &&
                guest.Error.Contains(differentBuild ? "builds" : "terrain"), "incompatible guest connected");
        }
    }

    public static void BlockedPeerDrainsToTheCurrentMapWithoutLosingDecisions()
    {
        var (a, b) = Pair();
        var invite = CampaignInvite.Create(11, 22, "campaign");
        using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
        using var guest = MapConnection.ViaPeer(new CampaignPeer(b, invite, false), false, "v1", () => "map");
        Wait(() => host.Connected && guest.Connected);
        var link = new CampaignLink(TestWorld.NewSim());
        var updates = new MapUpdates();
        var view = new MapClient(() => 0);
        host.Send(updates.Publish(link.Capture("Map", true, 0)));
        Assert.True(view.Apply(Read(guest)), "initial map");
        a.Blocked = true;
        host.Send(updates.Publish(link.Capture("Map", true, 0)));
        Wait(() => a.Waiting);
        for (int i = 0; i < 50; ++i)
        {
            if (i == 20) host.Send(new MapMessage { Reply = new MapReply { Number = 44, Session = link.Session } });
            host.Send(updates.Publish(link.Capture(i >= 25 && i < 30 ? "Hold" : "Map", true, 0)));
        }
        Assert.True(host.Connected && host.Congested, "a blocked writer throttles normal updates");
        a.Blocked = false;
        int replies = 0;
        bool held = false;
        while (view.Frame.Revision < updates.Latest.Revision)
        {
            var packet = Read(guest);
            if (packet.Reply != null) { replies++; continue; }
            Assert.True(view.Apply(packet), "valid ordered parent");
            if (view.Frame.Phase == "Hold") held = true;
        }
        Assert.True(replies == 1 && held && MapUpdates.Digest(view.Frame) == MapUpdates.Digest(updates.Latest),
            "ordered reply, phase transition and exact convergence");
    }

    public static void SlowSceneLoadsKeepOneConnectionAndPreserveRecoveryAndReplies()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var link = new CampaignLink(sim);
        var view = new MapClient();
        var updates = new MapUpdates();
        var (a, b) = Pair();
        var invite = CampaignInvite.Create(11, 22, "campaign");
        using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
        using var guest = MapConnection.ViaPeer(new CampaignPeer(b, invite, false), false, "v1", () => "map");
        Wait(() => host.Connected && guest.Connected);
        void Send(MapMessage m)
        {
            int before = Volatile.Read(ref a.Sent);
            host.Send(m);
            // Wait for the length and record to have left the host, not for the guest UI.
            Wait(() => Volatile.Read(ref a.Sent) >= before + 2 || host.Error != null);
            Assert.True(host.Error == null, "scene load must not fill the host queue");
        }
        for (int battle = 1; battle <= 2; ++battle)
        {
            Send(updates.Publish(link.Capture("Battle", true, 0)));
            Assert.True(view.Apply(Read(guest)) && view.Frame.Phase == "Battle", "same guest enters battle");
            guest.Send(view.RequestRefresh());
            var refresh = Read(host);
            updates.Reset(refresh.SyncId);
            Send(updates.Publish(link.Capture("Hold", true, 0)));
            Send(new MapMessage { Reply = new MapReply { Number = battle } });
            // On the second return leave 15 messages queued before the phase snapshot.
            // Keeping all 15 plus another 50 updates would exhaust the 64-message inbox.
            if (battle == 2)
                for (int i = 0; i < 13; i++) Send(updates.Publish(link.Capture("Hold", true, 0)));
            // More than the incoming queue capacity while the Unity thread is blocked.
            long last = 0;
            for (int n = 0; n < 85; ++n)
            {
                var frame = link.Capture("Ready", true, 0);
                last = frame.Revision;
                Send(updates.Publish(frame));
            }
            Assert.True(view.Apply(Read(guest)) && !view.Frozen && view.Frame.Phase == "Hold", "resync preserved");
            Assert.True(Read(guest).Reply?.Number == battle, "reply preserved");
            while (view.Frame.Revision < last)
                Assert.True(view.Apply(Read(guest)), "every remaining delta has its base");
            Assert.True(view.Frame.Phase == "Ready" && view.Frame.Find(group.Id) != null, "latest map returned");
            view.Displayed(view.Frame);
            guest.Send(new MapMessage { Request = view.Request("ready") });
            bool ready = false;
            Assert.True(link.Handle(Read(host).Request, "Ready", ready: () => ready = true).Error == null && ready, "ready accepted");
            Send(updates.Publish(link.Capture("Map", true, 0)));
            Assert.True(view.Apply(Read(guest)) && view.Request("course", unitId: group.Id) != null &&
                a.Closed == 0 && b.Closed == 0, "order controls resume on the original channel");
        }
    }

    public static void SamePeerKeepsSharedCommandAcrossBattleAndAcknowledgesReturn()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        var link = new CampaignLink(sim);
        var view = new MapClient();
        var updates = new MapUpdates();
        var (a, b) = Pair();
        var invite = CampaignInvite.Create(11, 22, "campaign");
        using var host = MapConnection.ViaPeer(new CampaignPeer(a, invite, true), true, "v1", () => "map");
        using var guest = MapConnection.ViaPeer(new CampaignPeer(b, invite, false), false, "v1", () => "map");
        Wait(() => host.Connected && guest.Connected);
        void Show(string phase)
        {
            host.Send(updates.Publish(link.Capture(phase, true, 0)));
            Assert.True(view.Apply(Read(guest)) && view.Frame.Phase == phase && view.Frame.Find(group.Id)?.Controllable == true, phase);
        }
        Show("Map");
        var stale = view.Request("pause");
        Show("Battle");
        Assert.True(view.Request("course", unitId: group.Id) == null, "orders during battle");
        Show("Ready");
        guest.Send(new MapMessage { Request = stale });
        Assert.True(link.Handle(Read(host).Request, "Ready", pause: () => throw new Exception()).Error != null,
            "pre-battle order accepted");
        guest.Send(new MapMessage { Request = view.Request("ready") });
        bool ready = false;
        host.Send(new MapMessage { Reply = link.Handle(Read(host).Request, "Ready", ready: () => ready = true) });
        Assert.True(Read(guest).Reply.Error == null && ready, "guest readiness");
        Show("Map");
        Assert.True(view.Request("course", unitId: group.Id) != null && a.Closed == 0 && b.Closed == 0, "resume same connection");
    }
}
