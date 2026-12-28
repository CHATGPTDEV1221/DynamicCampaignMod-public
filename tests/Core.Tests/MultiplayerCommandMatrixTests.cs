using System.Collections.Generic;
using System.Text;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Exercise the common authority checks independently of the per-action
// scenarios. No payload should reach the simulation or a UI callback when
// the guest is looking at another session, phase or an expired picture.
internal static class MultiplayerCommandMatrixTests
{
    private static readonly Dictionary<string, string> Actions = new()
    {
        ["group"] = "sortie cancel-sortie move append reset-formation station lead speed rules emcon ring " +
            "escort follow rendezvous replenish coverlanding guard coverlane returnport cancel course " +
            "hunt patrol",
        ["air"] = "air-reserve air-cancel air-release air-prepare air-launch land rtb cancel cover coverlane " +
            "refuel course append move tanker-station cap search",
        ["decision"] = "refit cancel-refit decommission drawings terms-answer order plan operation terms tonnage " +
            "transport airlift supply-source supply-priority supply-limit escort-level defence yard " +
            "cancel-build form transfer split emcon-default more-time call-off appoint relieve trait " +
            "fleet-base sector let-steer let-base rename stance call-me escort-cap priority reserve " +
            "alert fly-home stop-relief recall-support rebase support",
        ["alerts"] = "less more send-less send-more on off remove",
        ["merge"] = "merge accept",
        ["mission"] = "redraw cap search station cover coverlane strike strike-site strikerail stoprelief merge " +
            "harbour invade landbeach seastrike seastrike-site seastrikerail patrol hunt",
        ["ground"] = "cap search station cover coverlane strike strike-site strikerail clearorder",
        ["deploy"] = "deploy-air deploy-group deploy-join deploy-lead deploy-station deploy-reset-formation " +
            "deploy-spread deploy-position deploy-heading deploy-ship odds avoid leave play",
        ["prompt"] = "odds-fight odds-back resolve viewer-fight viewer-withdraw viewer-radar viewer-hold " +
            "viewer-break",
        ["control"] = "displayed pause ready",
    };

    public static void InvalidViewsCannotAuthorizeAnOrderOrTriggerAPrompt()
    {
        long now = 1, number = 0;
        int callbacks = 0;
        var (sim, group) = MultiplayerSyncTests.AtSea();
        GuestProjection.UseDirectCommand(sim);
        var link = new CampaignLink(sim, () => now);
        var frame = link.Capture("Map", true, 0);
        var joining = new CampaignLink(sim, () => 1);
        joining.WaitForDisplay();
        var first = joining.Capture("Map", true, 0);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignTime = sim.State.Now };
        string before = CampaignSave.Write(sim.State, header);
        sim.DecidePrompt = _ => { callbacks++; return null; };

        foreach (var family in Actions)
        foreach (string name in family.Value.Split(' '))
        {
            bool direct = family.Key is "air" or "group" or "control";
            var intent = new Decision { Kind = name, Id = group.Id, Target = group.Id, Count = 1, Place = "kadena" };
            switch (family.Key)
            {
                case "mission": intent.Kind = "mission"; intent.Key = name; break;
                case "ground": intent.Kind = "ground-mission"; intent.Key = name; break;
                case "alerts": intent.Kind = "alert-line"; intent.Text = name; break;
                case "merge": intent.Kind = "merge"; intent.On = name == "accept"; break;
            }
            foreach (string fault in new[] { "session", "phase", "time", "joining" })
            {
                var view = fault == "joining" ? first : frame;
                var request = new MapRequest
                {
                    Action = direct ? name : "decision", Type = direct ? null : GuestProjection.Pack(intent),
                    Session = fault == "session" ? "previous" : view.Session, Number = ++number,
                    Observed = view.Revision, PhaseId = view.PhaseId, Id = group.Id, Revision = view.Find(group.Id).Revision,
                    Count = 1, Index = group.Ships[group.Ships.Count - 1].Id, Lat = group.Position.Lat, Lon = group.Position.Lon
                };
                string which = $"{family.Key}/{name} during {fault}";
                var packet = GuestProjection.Unpack<MapMessage>(Encoding.UTF8.GetString(
                    MapTransport.Encode(new MapMessage { Request = request })));
                Assert.True(packet.Allowed(true) && !packet.Allowed(false), which + " direction");
                now = fault == "time" ? 4101 : 1;
                var reply = (fault == "joining" ? joining : link).Handle(packet.Request,
                    fault == "phase" ? "Hold" : "Map", () => callbacks++, () => callbacks++);
                Assert.True(reply.Error != null && callbacks == 0, which);
                if (fault is "phase" or "time") Assert.True(reply.Stale, which + " stale");
                if (fault == "time") Assert.True(reply.Refresh, which + " resync");
            }
        }
        Assert.True(CampaignSave.Write(sim.State, header) == before, "no rejected request may change the campaign");
    }
}
