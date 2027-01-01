using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerRouteTests
{
    private sealed class Pair
    {
        public readonly CampaignSim Host, Guest;
        public readonly TaskForce Group, Other;
        public readonly CampaignLink Link;
        public readonly MapClient Seat;
        public readonly Queue<MapRequest> Sent = new();
        public readonly List<string> Errors = new();
        public long Now;
        private readonly MapUpdates _stream = new();
        private readonly GuestProjection _projection = new();

        public Pair(bool patrol = false)
        {
            (Host, Group) = MultiplayerSyncTests.AtSea();
            Group.LeavingPortUntil = default;
            Other = GameMasterWorlds.AtSea(Host, "CVBG Kitty Hawk", GeoPoint.Offset(Group.Position, 0, 40));
            Guest = TestWorld.NewSim(c => c.fogOfWar = true);
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            if (patrol)
                Assert.True(Host.Missions.Patrol(Group, Group.Position, area: DrawnAreaTests.Ring(Group.Position, 60)) == null, "patrol");
            Link = new CampaignLink(Host, () => Now);
            Seat = new MapClient(() => Now);
            Guest.GuestView = true;
            Guest.RemoteSeat = Seat;
            Guest.SubmitOrder = q =>
            {
                Assert.True(Seat.Pending.Track(q, Now), "track once");
                Sent.Enqueue(MultiplayerLagTests.Transfer(new MapMessage { Request = q }, false, out _).Request);
            };
            Sync();
        }

        public Mover Copy => Guest.State.Mover(Group.Id);

        public void Sync(string phase = "Map", bool present = true)
        {
            var packet = _stream.Publish(Link.Capture(phase, true, 0), Now);
            Assert.True(Seat.Apply(MultiplayerLagTests.Transfer(packet, true, out _)), "ordered picture");
            if (present) Present();
        }

        public void Present()
        {
            _projection.Apply(Guest, Seat.Frame);
            Seat.Displayed(Seat.Frame);
            Flush();
        }

        public void Flush()
        {
            void Report(string message) { if (message != null) Errors.Add(message); }
            if (Seat.Pending.Tick(Seat.Frame, Now, Seat.PresentedSync, Report))
                Link.Refresh(_stream, Seat.RequestRefresh().SyncId);
            else Seat.Routes.Flush(Seat, Guest.SubmitOrder, Report);
        }

        public void Receive(MapReply reply)
        {
            var delivered = MultiplayerLagTests.Transfer(new MapMessage { Reply = reply }, true, out _).Reply;
            if (Seat.Pending.Receive(delivered)) Link.Refresh(_stream, Seat.RequestRefresh().SyncId);
        }

        public void Repair()
        {
            Link.Refresh(_stream, Seat.RequestRefresh().SyncId);
            Sync();
        }
    }

    private static List<GeoPoint> Moved(Mover owner, int corner, int miles)
    {
        var copy = owner.Mission.Area.ToList();
        copy[corner] = GeoPoint.Offset(copy[corner], 90, miles);
        return copy;
    }

    public static void PatrolEditsDoNotUndoAnotherCornerOrAReplacementMission()
    {
        var p = new Pair(true);
        foreach (int corner in new[] { 0, 1 })
        {
            var drag = new PatrolEdit(p.Guest, p.Copy, null);
            var draft = Moved(p.Copy, corner, 8);
            var changed = Moved(p.Group, 0, 12);
            Assert.True(p.Host.Missions.Redraw(p.Group, changed) == null, "host edited while guest dragging");
            p.Sync();
            Assert.True(drag.Apply(p.Guest, null, draft) != null && p.Sent.Count == 0 &&
                p.Copy.Mission.Area.SequenceEqual(changed), "stale guest drag cancelled");
        }
        var local = new PatrolEdit(p.Host, p.Group, p.Link);
        var remote = new PatrolEdit(p.Guest, p.Copy, null);
        var next = Moved(p.Copy, 1, 7);
        Assert.True(remote.Apply(p.Guest, null, next) == null, "posted redraw");
        var request = p.Sent.Dequeue();
        var reply = p.Link.Handle(request, "Map");
        Assert.True(reply.Error == null, reply.Error);
        Assert.True(local.Apply(p.Host, p.Link, Moved(p.Group, 2, 5)) != null, "host drag cancelled");
        p.Receive(reply);
        p.Sync();
        Assert.True(p.Copy.Mission.Area.SequenceEqual(next) && p.Group.Mission.Area.SequenceEqual(next), "converged");
        var replaced = new PatrolEdit(p.Guest, p.Copy, null);
        Assert.True(p.Host.Missions.Hunt(p.Group, p.Group.Position, area: next) == null, "mission changed");
        p.Sync();
        Assert.True(!replaced.Current(p.Guest, null), "identical outline with a new mission");
    }

    public static void PatrolChecksSurviveMovementAndDetectInFlightChangesAndRecovery()
    {
        var p = new Pair(true);
        var drag = new PatrolEdit(p.Guest, p.Copy, null);
        var local = new PatrolEdit(p.Host, p.Group, p.Link);
        p.Group.Position = GeoPoint.Offset(p.Group.Position, 0, 1);
        p.Other.Rules = p.Other.Rules == Rules.AvoidContact ? default : Rules.AvoidContact;
        p.Sync();
        Assert.True(local.Current(p.Host, p.Link) && drag.Current(p.Guest, null), "movement and unrelated orders");
        Assert.True(drag.Apply(p.Guest, null, Moved(p.Copy, 1, 6)) == null, "guest submitted");
        var sent = p.Sent.Dequeue();
        var changed = Moved(p.Group, 2, 7);
        Assert.True(p.Host.Missions.Redraw(p.Group, changed) == null, "host first");
        var rejected = p.Link.Handle(sent, "Map");
        Assert.True(rejected.Conflict && rejected.Error != null && p.Group.Mission.Area.SequenceEqual(changed),
            "the host checks the original polygon at execution");
        p.Receive(rejected);
        p.Sync();
        var again = new PatrolEdit(p.Guest, p.Copy, null);
        p.Repair();
        Assert.True(!again.Current(p.Guest, null), "a repair invalidates the original drag");
    }

    public static void RapidWaypointsAreOrderedAcrossRoundTrips()
    {
        foreach (int rtt in new[] { 0, 50, 150, 300 })
        foreach (int gap in new[] { 100, 225, 500 })
        {
            var p = new Pair();
            var clicks = new[] { 45, 90, 135 }.Select(b => GeoPoint.Offset(p.Group.Position, b, 45)).ToArray();
            int posted = 0, delivered = 0;
            long due = long.MaxValue;
            while (delivered < clicks.Length)
            {
                long input = posted == clicks.Length ? long.MaxValue : posted * gap;
                p.Now = Math.Min(input, due);
                Assert.True(p.Now != long.MaxValue, "no stalled chain");
                if (due <= input)
                {
                    var reply = p.Link.Handle(p.Sent.Dequeue(), "Map");
                    Assert.True(reply.Error == null, reply.Error);
                    p.Receive(reply);
                    p.Sync();
                    delivered++;
                }
                else
                {
                    string error = p.Guest.Forward(posted == 0 ? "course" : "append", p.Group.Id, clicks[posted++]);
                    Assert.True(error == null, error);
                    if (due != long.MaxValue) continue;
                }
                Assert.True(p.Sent.Count <= 1, "only one outstanding command on a route");
                due = p.Sent.Count == 0 ? long.MaxValue : p.Now + rtt;
            }
            var route = p.Group.Route.Where(x => x.IsWaypoint).Select(x => x.Point).ToArray();
            Assert.True(route.Length == clicks.Length && route.SequenceEqual(p.Copy.Route.Where(x => x.IsWaypoint).Select(x => x.Point)) &&
                route.Zip(clicks, (a, b) => GeoPoint.DistanceNm(a, b)).All(d => d < 1) &&
                p.Seat.Routes.Count == 0 && p.Errors.Count == 0, $"same ordered waypoints at {rtt} ms, gap {gap} ms");
        }
    }

    private static Pair Queued()
    {
        var p = new Pair();
        Assert.True(p.Guest.Forward("course", p.Group.Id, GeoPoint.Offset(p.Group.Position, 45, 40)) == null &&
            p.Guest.Forward("append", p.Group.Id, GeoPoint.Offset(p.Group.Position, 90, 50)) == null &&
            p.Sent.Count == 1 && p.Seat.Routes.Count == 2, "one pending, one queued");
        return p;
    }

    public static void ABacklogCannotQueueAnOrderAndAPatrolAppendPreviewsTheReplacement()
    {
        var p = new Pair(patrol: true);
        var point = GeoPoint.Offset(p.Copy.Position, 45, 20);
        Assert.True(p.Guest.Forward("append", p.Group.Id, point) == null, "plot");
        var path = new List<GeoPoint>();
        p.Seat.Routes.Preview(p.Copy, path);
        Assert.True(path.Count == 2 && GeoPoint.DistanceNm(path[0], p.Copy.Position) < 0.01, "a patrol is replaced, not extended");
        p.Seat.Backlogged = true;
        Assert.True(p.Guest.Forward("speed", p.Group.Id, count: (int)SpeedStep.Full) != null &&
            p.Seat.Routes.Unsent == 0, "input under a backlog cannot become an unseen dependent order");
        p.Seat.Backlogged = false;
        p.Receive(p.Link.Handle(p.Sent.Dequeue(), "Map"));
        p.Sync();
        Assert.True(p.Sent.Count == 0 && p.Group.Mission == null, "only the accepted course took effect");
    }

    public static void AQueuedDefaultKeepsTheEmissionPolicyReviewedOnClick()
    {
        foreach (bool queued in new[] { false, true })
        {
            var p = new Pair();
            p.Host.State.EmconDefault = EmconMode.Off;
            p.Group.Emcon = EmconSetting.Full;
            p.Sync();
            if (queued) Assert.True(p.Guest.Forward("speed", p.Group.Id, count: (int)SpeedStep.Half) == null, "predecessor");
            Assert.True(p.Guest.Forward("emcon", p.Group.Id, count: (int)EmconSetting.Default) == null, "default selected");
            p.Host.State.EmconDefault = EmconMode.Full;
            var reply = p.Link.Handle(p.Sent.Dequeue(), "Map");
            Assert.True(queued ? reply.Error == null : reply.Conflict && reply.Error == MapOrders.SettingChanged, "order meaning changed");
            p.Receive(reply);
            p.Sync();
            Assert.True(p.Group.Emcon == EmconSetting.Full && p.Sent.Count == 0 && p.Errors.Contains(MapOrders.SettingChanged),
                "no submission against a different default");
            Assert.True(p.Guest.Forward("emcon", p.Group.Id, count: (int)EmconSetting.Off) == null, "explicit choice");
            p.Host.State.EmconDefault = EmconMode.Off;
            Assert.True(p.Link.Handle(p.Sent.Dequeue(), "Map").Error == null && p.Group.Emcon == EmconSetting.Off,
                "explicit emissions remain independent");
        }
    }

    public static void AcknowledgementAndPresentationAreBothRequired()
    {
        var p = Queued();
        var reply = p.Link.Handle(p.Sent.Dequeue(), "Map");
        p.Sync();
        Assert.True(p.Sent.Count == 0, "no receipt yet");
        p.Receive(reply);
        p.Flush();
        Assert.True(p.Sent.Count == 1, "late receipt releases one append");
        p = Queued();
        p.Receive(p.Link.Handle(p.Sent.Dequeue(), "Map"));
        p.Sync(present: false);
        p.Flush();
        Assert.True(p.Sent.Count == 0, "decoded does not mean displayed");
        p.Present();
        Assert.True(p.Sent.Count == 1, "display releases the append");
    }

    public static void ConflictsAndUnknownOutcomesNeverReplayAWaypoint()
    {
        foreach (var condition in new[] { "rejected", "replaced", "lost", "repair", "phase", "disconnect", "removed" })
        {
            var p = Queued();
            void Change() => Assert.True(p.Host.Missions.Course(p.Group, GeoPoint.Offset(p.Group.Position, 0, 35), false) == null, "host course");
            if (condition == "rejected") Change();
            var reply = p.Link.Handle(p.Sent.Dequeue(), "Map");
            if (condition == "replaced") Change();
            if (condition == "removed") p.Host.State.TaskForces.Remove(p.Group);
            if (condition == "repair") p.Repair();
            if (condition == "disconnect") p.Seat.Disconnect();
            else
            {
                if (condition != "lost") p.Receive(reply);
                p.Sync(condition == "phase" ? "Hold" : "Map");
                if (condition == "lost")
                {
                    p.Now = 8100;
                    p.Flush();
                    p.Sync();
                    p.Receive(reply);
                    p.Flush();
                }
            }
            Assert.True(p.Sent.Count == 0 && p.Seat.Routes.Count == 0, "queue cleared on " + condition);
        }
    }

    public static void OtherGroupsStayResponsiveAndTheQueueIsBounded()
    {
        var p = Queued();
        GeoPoint at = GeoPoint.Offset(p.Group.Position, 90, 45);
        for (int i = 2; i < RouteQueue.Limit; i++)
            Assert.True(p.Guest.Forward("append", p.Group.Id, at) == null, "within bound");
        Assert.True(p.Guest.Forward("append", p.Group.Id, at) != null &&
            p.Guest.Forward("course", p.Other.Id, at) == null && p.Sent.Count == 2, "independent command");
    }
}
