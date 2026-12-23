using System;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.State;

internal static class MultiplayerPromptTests
{
    public static void GuestCannotLaunchEvenTheCurrentEncounter()
    {
        var (sim, _) = MultiplayerSyncTests.AtSea();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim);
        var guest = new MapClient();
        var updates = new MapUpdates();
        var engagement = new Engagement { Id = sim.State.NextId(), PlayerSideId = sim.State.PlayerSideId };
        sim.State.PendingEngagement = engagement;
        sim.ReadPrompts = () => sim.State.PendingEngagement == null ? null :
            new MapPrompts { Encounter = sim.State.PendingEngagement.Id, Contact = "visible briefing" };
        int calls = 0;
        sim.DecidePrompt = d => { calls++; return null; };
        MapMessage Send(string phase) => MultiplayerLagTests.Transfer(updates.Publish(link.Capture(phase, true, 0)), true, out _);
        Assert.True(guest.Apply(Send("Hold")), "new contact received");
        var current = guest.Frame.Prompts;
        var next = Send("Hold");
        Assert.True(next.SamePrompts && next.Frame.Prompts == null && guest.Apply(next) &&
            current == guest.Frame.Prompts, "unchanged contact sent only once");
        MapRequest Play(int id)
        {
            var decision = guest.Request("decision");
            decision.Type = GuestProjection.Pack(new Decision { Kind = "play", Id = id });
            return MultiplayerLagTests.Transfer(new MapMessage { Request = decision }, false, out _).Request;
        }
        Assert.True(link.Handle(Play(engagement.Id + 1), "Hold").Error != null && calls == 0, "other encounter rejected");
        var start = Play(engagement.Id);
        Assert.True(link.Handle(start, "Hold").Error != null && link.Handle(start, "Hold").Error != null && calls == 0,
            "guest play and retry refused before launch");
        var late = Play(engagement.Id);
        sim.State.PendingEngagement = null;
        Assert.True(link.Handle(late, "Hold").Error != null && calls == 0, "settled encounter cannot be started");
        Assert.True(guest.Apply(Send("Hold")) && guest.Frame.Prompts == null, "prompt cleared while still on hold");
        Assert.True(guest.Apply(Send("Battle")) && guest.Request("decision") == null, "no strategic decisions in battle");
    }

    public static void GuestCampaignDecisionsAreValidatedByTheHost()
    {
        var (sim, group) = MultiplayerSyncTests.AtSea();
        GuestProjection.UseDirectCommand(sim);
        var s = sim.State;
        var guest = new MapClient();
        var host = new CampaignLink(sim);
        guest.Receive(host.Capture("Map", true, 0), true);
        string Send(Decision d)
        {
            var request = guest.Request("decision", unitId: d.Kind == "mission" ? d.Id : 0);
            d.Expected = DecisionGuard.Expected(sim.State, d);
            request.Type = GuestProjection.Pack(d);
            return host.Handle(request, "Map").Error;
        }
        string baseId = s.Squadrons.First(q => q.SideId == s.PlayerSideId).BaseId;
        string enemy = s.Squadrons.First(q => q.SideId != s.PlayerSideId).BaseId;
        Assert.True(Send(new Decision { Kind = "supply-priority", Place = baseId, Count = (int)SupplyPriority.High }) == null &&
            s.PriorityOf(baseId) == SupplyPriority.High, "change a friendly base priority");
        Assert.True(Send(new Decision { Kind = "supply-priority", Place = enemy, Count = (int)SupplyPriority.Low }) != null,
            "cannot change the other side's priority");
        Assert.True(Send(new Decision { Kind = "mission", Id = group.Id, Key = "patrol", Count = 40,
            Lat = group.Position.Lat, Lon = group.Position.Lon }) == null && group.Mission?.Kind == MissionKind.Patrol, "patrol");
        Assert.True(Send(new Decision { Kind = "mission", Id = group.Id, Key = "patrol", Count = 123 }) != null, "invalid or stale mission");
        Assert.True(Send(new Decision { Kind = "save" }) != null && Send(new Decision { Kind = "load" }) != null &&
            Send(new Decision { Kind = "pause" }) != null && host.Handle(guest.Request("pause"), "Map").Error != null,
            "no guest authority over host files or clock");
        var malformed = guest.Request("decision");
        malformed.Type = "incomplete";
        Assert.True(host.Handle(malformed, "Map").Error != null, "bad payload rejected without closing the session");
    }
}
