using System.Linq;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Formation;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Start;
using Noesis;

internal static partial class StartSavesViewModelTests
{
    private sealed class SharedPictures : IFleetPictures
    {
        public (string Abbreviation, string Type, string Class) TypeOf(string unit) => ("", "", unit);
        public ImageSource Profile(string unit) => null;
        public ImageSource Flag(string nation) => null;
        public bool HasReference(string unit) => false;
        public void OpenReference(string unit) { }
    }

    public static void MultiplayerPortCardQueuesOneRenameForTheHost()
    {
        var sim = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var group = sim.State.TaskForces.First(g => MapOrders.Docked(sim, g));
        var link = new CampaignLink(sim);
        var seat = new MapClient();
        seat.Receive(link.Capture("Map", true, 0), true);
        sim.GuestView = true;
        sim.RemoteSeat = seat;
        int sends = 0;
        MapRequest request = null;
        sim.SubmitOrder = r => { sends++; request = r; };
        var row = new DynamicCampaignMod.UI.Base.TaskForceGroup(sim, group, () => { }, () => { });
        var original = group.Name;
        row.Name = "New";
        row.Name = "New group";
        row.NameFromState();
        Assert.True(sends == 0 && group.Name == original && row.Name == "New group", "local edit remains a draft");
        sim.FlushRenames(long.MaxValue);
        Assert.True(sends == 1 && GuestProjection.Unpack<Decision>(request.Type).Text == "New group", "one command");
        row.NameFromState();
        Assert.True(row.Name == "New group", "refresh waits for the host reply");
        request.Completed("Rejected");
        Assert.True(row.Name == original, "rejected rename restored");
    }

    public static void MultiplayerFormationCommandsReachBothViews()
    {
        var host = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var group = host.State.TaskForces.First(t => t.Name == "DESRON 15");
        if (!group.AtSea) host.Orders.Sortie(group);
        var link = new CampaignLink(host);
        var updates = new MapUpdates();
        var seat = new MapClient();
        var projection = new GuestProjection();
        void Sync()
        {
            Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "verified picture");
            projection.Apply(display, seat.Frame);
        }
        Sync();
        var copy = (TaskForce)display.State.Mover(group.Id);
        var guest = new FormationViewModel(display, copy, new SharedPictures(), () => (900, 650));
        var owner = new FormationViewModel(host, group, new SharedPictures(), () => (900, 650));
        display.GuestView = true;
        display.RemoteSeat = seat;
        display.SubmitOrder = command =>
        {
            Assert.True(link.Handle(command, "Map").Error == null, command.Action);
            Sync();
        };
        guest.Refresh();
        owner.Refresh();
        int lead = group.Ships[1].Id;
        guest.SetStation(copy.Ships[1], new Station { Right = 3 });
        Assert.True(group.Stations[lead].Right == 3 && copy.Stations[lead].Right == 3, "guest formation reaches host");
        owner.ResetCommand.Execute(null);
        Sync();
        Assert.True(group.Stations.Count == 0 && copy.Stations.Count == 0, "host controls the same group");
        guest.SetStation(copy.Ships[1], new Station { Right = 2 });
        guest.ResetCommand.Execute(null);
        Assert.True(group.Stations.Count == 0 && copy.Stations.Count == 0, "default screen restored");
        guest.Refresh();
        guest.Ships[1].LeadCommand.Execute(null);
        Assert.True(copy.Ships[0].Id == lead && group.Ships[0].Id == lead && seat.Frame.Find(group.Id).Controllable, "same ships under new lead");
        owner.ResetCommand.Execute(null);
        Sync();
        Assert.True(copy.Stations.Count == 0, "host controls propagated");
    }

    public static void MultiplayerAirOpsButtonsUseTheHostQueue()
    {
        var host = TestWorld.NewSim();
        var display = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(display);
        var link = new CampaignLink(host);
        var seat = new MapClient();
        var updates = new MapUpdates();
        var projection = new GuestProjection();
        var sq = host.State.Squadrons.First(s => s.Name == "18th TFW");
        void Sync()
        {
            Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "frame");
            projection.Apply(display, seat.Frame);
        }
        Sync();
        display.GuestView = true;
        display.RemoteSeat = seat;
        MapRequest pending = null;
        display.SubmitOrder = request => pending = request;
        var guest = new AirOpsViewModel(display, new SharedPictures(), display.State.Base(sq.BaseId), "usaf_f-15c", _ => { });
        var owner = new AirOpsViewModel(host, new SharedPictures(), host.State.Base(sq.BaseId), "usaf_f-15c", _ => { });
        void Confirm(string action)
        {
            Assert.True(pending?.Action == action, action + " command");
            string refused = link.Handle(pending, "Map").Error;
            Assert.True(refused == null, refused ?? action);
            pending = null;
            Sync();
            guest.Refresh();
            owner.Refresh();
        }
        owner.Refresh();
        guest.Refresh();
        guest.Loadouts.First(c => c.Name == "AirToAir").Command.Execute(null);
        guest.SelectedCallsign = guest.Callsigns.Last();
        string chosen = guest.SelectedCallsign;
        guest.ReadyCommand.Execute(null);
        Assert.True(!host.State.PendingFlights.Any(f => f.Callsign == chosen) && !display.State.PendingFlights.Any(),
            "buttons wait for authority");
        Confirm("air-prepare");
        var item = host.State.PendingFlights.Single(f => f.Callsign == chosen);
        string key = "p" + item.Id;
        Assert.True(owner.FlightLine.Any(f => f.Key == key) && display.State.PendingFlights.Single().Callsign == chosen,
            "both panels show one reservation");
        guest.FlightLine.Single(f => f.Key == key).CancelCommand.Execute(null);
        Confirm("air-cancel");
        Assert.True(!owner.FlightLine.Any(f => f.Key == key) && !guest.FlightLine.Any(f => f.Key == key), "both panels clear");
        guest.LaunchCommand.Execute(null);
        Confirm("air-launch");
        Assert.True(display.State.PendingFlights.Single().LaunchWhenReady, "launch through the real guest panel");
        var launch = host.State.PendingFlights.Single();
        string rowKey = "p" + launch.Id;
        void CompareArming()
        {
            var local = owner.FlightLine.Single(f => f.Key == rowKey);
            var remote = guest.FlightLine.Single(f => f.Key == rowKey);
            Assert.True(local.Tag == AirOpsList.Arming && local.Tag == remote.Tag && local.Info == remote.Info &&
                local.Aircraft == remote.Aircraft && guest.FlightNote == owner.FlightNote, "same launch status and arming countdown");
        }
        CompareArming();
        host.State.Now = launch.ReadyAt.AddSeconds(-1);
        host.Air.UpdateGround();
        Sync();
        owner.Refresh();
        guest.Refresh();
        CompareArming();
        host.State.Now = launch.ReadyAt;
        host.Air.UpdateGround();
        Sync();
        owner.Refresh();
        guest.Refresh();
        Assert.True(!owner.FlightLine.Any(f => f.Key == rowKey) && !guest.FlightLine.Any(f => f.Key == rowKey) &&
            host.State.Flights.Single().Id == display.State.Flights.Single().Id && guest.FlightNote == owner.FlightNote,
            "both panels remove the same reservation at takeoff");
    }

    public static void MultiplayerRecoverySelectsTheExactSlotAndRequiresConfirmation()
    {
        var fixture = Opened(withSaves: false);
        var store = fixture.Store;
        store.Write("Before battle", true, Wall.AddHours(-1), "before", edit: h => h.Note = "battle");
        System.IO.File.WriteAllText(System.IO.Path.Combine(store.Folder, "before.recovery"), "proof");
        store.Write("Other campaign", false, Wall);
        string selected = null;
        var page = new StartScreenViewModel(Real, _ => { }, () => { }, store, fixture.Chart,
            fixture.Pictures, () => Wall, () => null, () => { }, () => null,
            resume: () => selected = "latest", recover: entry => selected = entry.Slot);
        Listed(page.Refresh, () => page.RecoverBattleVisibility == Visibility.Visible);
        page.MultiplayerCommand.Execute(null);
        page.RecoverBattleCommand.Execute(null);
        Assert.True(selected == null && page.LobbyStatus.Contains("pre-battle"), "warn before rollback");
        page.CancelMultiplayer.Execute(null);
        page.MultiplayerCommand.Execute(null);
        Assert.True(page.ResumeLabel == "Resume latest" && selected == null, "cancel releases the choice");
        page.RecoverBattleCommand.Execute(null);
        page.ResumeHostCommand.Execute(null);
        Assert.True(selected == "before", "restore the protected save instead of a newer unrelated campaign");
    }

    public static void MultiplayerRequiresBothModsAndOffersDirectTheatreOnly()
    {
        var fixture = Opened(withSaves: false);
        fixture.Store.Write("Career only", false, edit: h => h.Career = true);
        string missing = "Keel unavailable";
        int hosts = 0, joins = 0, resumes = 0, solo = 0;
        var page = new StartScreenViewModel(Real, _ => solo++, () => { }, fixture.Store, fixture.Chart,
            fixture.Pictures, () => Wall, () => null, () => { }, () => missing, () => hosts++, () => joins++, () => resumes++);
        Listed(page.Refresh, () => page.ContinueVisibility == Visibility.Visible);
        Assert.True(page.SharedSaveVisibility == Visibility.Collapsed, "Career alone cannot be resumed in multiplayer");
        page.MultiplayerCommand.Execute(null);
        page.StartCommand.Execute(null);
        page.ResumeHostCommand.Execute(null);
        page.JoinCommand.Execute(null);
        page.HostCommand.Execute(null);
        Assert.True(page.LobbyVisibility == Visibility.Visible && !page.MultiplayerReady &&
            page.LobbyStatus == missing && hosts + joins + resumes + solo == 0, "missing plugins prevent a shared start");
        page.CancelMultiplayer.Execute(null);
        missing = null;
        page.MultiplayerCommand.Execute(null);
        page.JoinCommand.Execute(null);
        Assert.True(joins == 1 && hosts == 0, "joining never starts a campaign");
        page.MultiplayerCommand.Execute(null);
        page.HostCommand.Execute(null);
        var options = page.SharedOptions();
        Assert.True(hosts == 1 && options.Mode == CampaignMode.TheatreCommander && options.Preset == CommandPreset.AllDirect &&
            page.LobbyVisibility == Visibility.Collapsed, "direct theatre command");
        fixture.Store.Write("Theatre Commander", false, edit: h => h.Career = false);
        page.ReloadSaves();
        Listed(page.Refresh, () => page.SharedSaveVisibility == Visibility.Visible);
        page.MultiplayerCommand.Execute(null);
        page.ResumeHostCommand.Execute(null);
        Assert.True(resumes == 1 && hosts == 1, "resume has a distinct action");
        int earlier = 0;
        page.ConfirmSharedResume("Save damaged", () => earlier++);
        Assert.True(earlier == 0 && page.LobbyStatus == "Save damaged", "rollback requires confirmation");
        page.CancelMultiplayer.Execute(null);
        page.MultiplayerCommand.Execute(null);
        Assert.True(page.ResumeLabel == "Resume latest" && earlier == 0, "cancel drops the earlier save selection");
        page.ConfirmSharedResume("Save damaged", () => earlier++);
        page.ResumeHostCommand.Execute(null);
        Assert.True(earlier == 1 && resumes == 1, "resume only the confirmed generation");
        page.Career.Command.Execute(null);
        page.StartCommand.Execute(null);
        Assert.True(solo == 1 && page.Mode == CampaignMode.Career, "solo career remains available");
    }
}
