using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;

// A real host, serializer, projection and displayed-revision barrier. Keep
// receipt delivery independent from both the map and the player's panel tick.
internal sealed class SharedMapFixture
{
    internal readonly CampaignSim Host, Guest;
    internal readonly MapClient Seat;
    internal readonly CampaignLink Link;
    internal readonly List<MapRequest> Sent = new();
    internal long Now { get; private set; }
    private readonly GuestProjection _projection = new();
    private readonly MapUpdates _updates = new();

    internal SharedMapFixture(CampaignSim host, CampaignSim guest)
    {
        Host = host;
        Guest = guest;
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        Link = new CampaignLink(host, () => Now);
        guest.GuestView = true;
        Seat = guest.RemoteSeat = new MapClient(() => Now);
        guest.SubmitOrder = request =>
        {
            Assert.True(Seat.Pending.Track(request, Now), "unique guest order");
            Sent.Add(Copy(request));
        };
        Sync();
    }

    private static T Copy<T>(T packet) => GuestProjection.Unpack<T>(GuestProjection.Pack(packet));

    internal void Sync(string phase = "Map", Action presented = null)
    {
        Now += 100;
        Assert.True(Seat.Apply(Copy(_updates.Publish(Link.Capture(phase, true, 0), Now))), "verify shared map");
        _projection.Apply(Guest, Seat.Frame);
        presented?.Invoke();
        Assert.True(Seat.Displayed(Seat.Frame), "display shared map");
        Seat.Pending.Tick(Seat.Frame, Now, Seat.PresentedSync, _ => { });
    }

    internal MapReply Receive(string phase = "Map", bool refused = false)
    {
        Assert.True(Sent.Count > 0, "submitted an order");
        var reply = Copy(Link.Handle(Sent[0], phase));
        Sent.RemoveAt(0);
        Assert.True((reply.Error != null) == refused, reply.Error ?? "order should be refused");
        if (Seat.Pending.Receive(reply)) Link.Refresh(_updates, Seat.RequestRefresh().SyncId);
        return reply;
    }

    internal void Repair()
    {
        Link.Refresh(_updates, Seat.RequestRefresh().SyncId);
        Sync();
    }

    internal void Deliver()
    {
        Receive();
        Sync();
    }
}
