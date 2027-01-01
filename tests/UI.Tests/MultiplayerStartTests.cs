using System.Linq;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Formation;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Saves;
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
        owner.Refresh();
        owner.ResetCommand.Execute(null);
        Sync();
        Assert.True(group.Stations.Count == 0 && copy.Stations.Count == 0, "host controls the same group");
        guest.SetStation(copy.Ships[1], new Station { Right = 2 });
        guest.Refresh();
        guest.ResetCommand.Execute(null);
        Assert.True(group.Stations.Count == 0 && copy.Stations.Count == 0, "default screen restored");
        guest.Refresh();
        guest.Ships[1].LeadCommand.Execute(null);
        Assert.True(copy.Ships[0].Id == lead && group.Ships[0].Id == lead && seat.Frame.Find(group.Id).Controllable, "same ships under new lead");
        owner.Refresh();
        owner.ResetCommand.Execute(null);
        Sync();
        Assert.True(copy.Stations.Count == 0, "host controls propagated");
    }

    public static void MultiplayerHostCanOnlyDeleteTheAlertConfigurationOnScreen()
    {
        var host = TestWorld.NewSim();
        var guest = TestWorld.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var line = host.Alerts.Add("kadena", "usaf_f-15c", "AirToAir", 2, out _);
        var owner = new AirOpsViewModel(host, new SharedPictures(), host.State.Base("kadena"), "usaf_f-15c", _ => { });
        owner.Refresh();
        var remove = owner.Alerts.Single(l => l.Id == line.Id).DeleteCommand;
        var link = new CampaignLink(host);
        var projection = new GuestProjection();
        var seat = guest.RemoteSeat = new MapClient();
        guest.GuestView = true;
        void Sync()
        {
            Assert.True(seat.Receive(link.Capture("Map", true, 0), true), "alert snapshot");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }
        Sync();
        MapRequest request = null;
        guest.SubmitOrder = r => request = r;
        var remote = new AirOpsViewModel(guest, new SharedPictures(), guest.State.Base("kadena"), "usaf_f-15c", _ => { });
        remote.Refresh();
        remote.Alerts.Single(l => l.Id == line.Id).KeepUpCommand.Execute(null);
        Assert.True(request != null && link.Handle(request, "Map").Error == null && line.Count == 3, "guest enlarged the line");
        remove.Execute(null);
        Assert.True(host.State.AlertLines.Contains(line) && owner.Message == DecisionGuard.Conflict, "host must see new terms first");
        owner.Alerts.Single(l => l.Id == line.Id).DeleteCommand.Execute(null);
        Sync();
        remote.Refresh();
        Assert.True(!host.State.AlertLines.Contains(line) && !remote.Alerts.Any(l => l.Id == line.Id), "reviewed removal on both");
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
        var ordinary = new SaveLoadViewModel(false, Real, store, fixture.Chart, () => Real.start, () => Wall,
            () => { }, null);
        Listed(ordinary.Refresh, () => ordinary.Rows.Count > 0);
        Assert.True(ordinary.Rows.Count == 1 && ordinary.Selected.Entry.Header.Name == "Other campaign",
            "ordinary loading cannot select a protected checkpoint");
        var picker = new SaveLoadViewModel(false, Real, store, fixture.Chart, () => Real.start, () => Wall,
            () => { }, null, hosting: true);
        Listed(picker.Refresh, () => picker.Rows.Count == 2);
        var checkpoint = picker.Rows.Single(row => row.Entry.Slot == "before");
        Assert.True(checkpoint.Name.Contains("Solo or legacy") && checkpoint.Name.Contains("Recover battle"),
            "unmarked checkpoint source and purpose are explicit");
        checkpoint.SelectCommand.Execute(null);
        picker.MainCommand.Execute(null);
        Assert.True(store.LoadedName == null && picker.Message.Contains("pre-battle"), "warn before rollback");
        picker.Rows.Single(row => row != checkpoint).SelectCommand.Execute(null);
        Assert.True(picker.MainText == "HOST" && string.IsNullOrEmpty(picker.Message), "changing selection cancels recovery");
        checkpoint.SelectCommand.Execute(null);
        picker.MainCommand.Execute(null);
        Assert.True(store.LoadedName == null && picker.MainText == "CONFIRM RESTORE", "new confirmation required");
        picker.MainCommand.Execute(null);
        Assert.True(store.LoadedName == "Before battle", "restore only the selected pre-battle save");
    }

    public static void MultiplayerRecoveryDoesNotBecomeSoloContinue()
    {
        var fixture = Opened(withSaves: false);
        fixture.Store.Write("Checkpoint", true, Wall, "held", edit: h => h.Note = "battle");
        System.IO.File.WriteAllText(System.IO.Path.Combine(fixture.Store.Folder, "held.recovery"), "proof");
        var page = fixture.Open(Real);
        Listed(page.Refresh, () => page.NoSavesVisibility == Visibility.Visible);
        Assert.True(page.ContinueVisibility == Visibility.Collapsed, "checkpoint alone offers no Continue");
    }

    public static void MultiplayerHostSavedExplainsNewerSavesAndKeepsTheChoiceExplicit()
    {
        var fixture = Opened(withSaves: false);
        var store = fixture.Store;
        store.Write("Newer", false, Wall, "later", edit: h => h.ModVersion = "99.0.0");
        store.Write("Earlier", false, Wall.AddDays(-2), "earlier");
        var picker = new SaveLoadViewModel(false, Real, store, fixture.Chart, () => Real.start, () => Wall,
            () => { }, null, hosting: true);
        Listed(picker.Refresh, () => picker.Rows.Count == 2);
        picker.Rows.Single(row => row.Entry.Slot == "later").SelectCommand.Execute(null);
        picker.MainCommand.Execute(null);
        Assert.True(!picker.CanLoad && picker.Message.Contains("newer") && store.LoadedName == null,
            "newer format-six save stays untouched, with an explanation");
        picker.Rows.Single(row => row.Entry.Slot == "earlier").SelectCommand.Execute(null);
        Assert.True(picker.CanLoad && string.IsNullOrEmpty(picker.Message), "compatible choice clears warning");
        picker.MainCommand.Execute(null);
        Assert.True(store.LoadedName == "Earlier", "only the selected compatible slot loads");
    }

    public static void MultiplayerHostSavedRequiresAnExplicitChoiceAndLeavesOtherSavesAlone()
    {
        var fixture = Opened(withSaves: false);
        var store = fixture.Store;
        store.Write("Other career", false, Wall, edit: h => h.Career = true);
        store.Write("Unsupported", false, Wall, format: CampaignSave.OldestReadable - 1);
        store.Write("Latest", true, Wall, "latest");
        store.Write("Earlier", false, Wall.AddDays(-2), "earlier");
        var picker = new SaveLoadViewModel(false, Real, store, fixture.Chart, () => Real.start, () => Wall,
            () => { }, null, hosting: true);
        Listed(picker.Refresh, () => picker.Rows.Count != 0);
        picker.MainCommand.Execute(null);
        Assert.True(picker.Rows.Count == 2 && picker.Selected == null && !picker.CanLoad && store.LoadedName == null,
            "no implicit latest, career or unsupported save");
        picker.Rows.Single(row => row.Entry.Slot == "earlier").SelectCommand.Execute(null);
        picker.DeleteCommand.Execute(null);
        picker.DeleteCommand.Execute(null);
        picker.SaveCommand.Execute(null);
        Assert.True(store.Deleted == 0 && store.Saved == 0 && picker.DeleteVisibility == Visibility.Collapsed,
            "hosting cannot edit saves");
        picker.MainCommand.Execute(null);
        Assert.True(store.LoadedName == "Earlier", "the chosen older save wins");
    }

    public static void MultiplayerHostPickerDoesNotReviveUnreadableOrRetiredRows()
    {
        var fixture = Opened(withSaves: false);
        var store = fixture.Store;
        try
        {
            store.HostScan = true;
            store.Write("Earlier", false, Wall.AddDays(-1), "earlier");
            var damaged = System.IO.Path.Combine(store.Folder, "other" + SaveFolder.StateSuffix);
            System.IO.File.WriteAllText(damaged, "{}");
            SaveLoadViewModel Page() => new SaveLoadViewModel(false, Real, store, fixture.Chart,
                () => Real.start, () => Wall, () => { }, null, hosting: true);
            var picker = Page();
            Listed(picker.Refresh, () => picker.Rows.Count == 1);
            var old = picker.Rows.Single();
            var fold = picker.Groups.Single();
            if (!fold.Expanded) fold.ToggleCommand.Execute(null);
            Assert.True(picker.Message.Contains("could not be read") && picker.Selected == null,
                "missing file explained, no automatic rollback");
            fold.ToggleCommand.Execute(null);
            old.SelectCommand.Execute(null);
            picker.MainCommand.Execute(null);
            Assert.True(picker.Selected == null && !picker.CanLoad && store.LoadedName == null, "no hidden selection");
            fold.ToggleCommand.Execute(null);
            System.IO.File.Delete(damaged);
            picker.Refused("Refresh");
            old.SelectCommand.Execute(null);
            Assert.True(!picker.CanLoad, "input stays unavailable while the listing is pending");
            Listed(picker.Refresh, () => picker.Rows.Count == 1 && picker.Rows.Single() != old);
            old.SelectCommand.Execute(null);
            fold.ToggleCommand.Execute(null);
            picker.MainCommand.Execute(null);
            Assert.True(picker.Selected == null && !picker.CanLoad && store.LoadedName == null, "old commands cannot revive a row");
            picker.Rows.Single().SelectCommand.Execute(null);
            picker.MainCommand.Execute(null);
            Assert.True(store.LoadedName == "Earlier", "only a fresh explicit choice can start a game");
            System.IO.File.WriteAllText(System.IO.Path.Combine(store.Folder, "earlier" + SaveFolder.StateSuffix), "{");
            var unreadable = Page();
            Listed(unreadable.Refresh, () => unreadable.Empty.Length > 0);
            Assert.True(unreadable.Message.Contains("could not be read") && !unreadable.CanLoad,
                "all unreadable is distinct from no compatible saves");
        }
        finally { System.IO.Directory.Delete(store.Folder, true); }
    }

    public static void MultiplayerMenuOffersOnlyHostNewAndHostSaved()
    {
        var fixture = Opened(withSaves: false);
        fixture.Store.Write("Selected", false);
        var start = new StartScreenViewModel(Real, _ => { }, () => { }, fixture.Store, fixture.Chart,
            fixture.Pictures, () => Wall, () => null, () => { }, () => null);
        Listed(start.Refresh, () => start.ContinueVisibility == Visibility.Visible);
        Assert.True(start.SinglePlayer.On && !start.Multiplayer.On, "single player by default");
        var picker = new SaveLoadViewModel(false, Real, fixture.Store, fixture.Chart,
            () => Real.start, () => Wall, () => { }, null, hosting: true);
        Listed(picker.Refresh, () => picker.Rows.Count == 1);
        picker.Rows.Single().SelectCommand.Execute(null);
        var page = new SavesPageViewModel(picker, start.ModVersion, () => { });
        foreach (var (width, height) in Pages)
        {
            start.Sized(width, height);
            var (view, root) = Host("StartScreen.xaml", start, width, height);
            double time = 0;
            Layout.Settle(view, root, ref time);
            var card = (FrameworkElement)root.FindName("TheatreCard");
            Button Choice(string label) => Layout.Descendants(card).OfType<Button>().Single(b => b.Content as string == label);
            void Click(Button button)
            {
                Inside(button, root, "theatre selector");
                var label = Layout.Descendants(button).OfType<TextBlock>().Single(t => t.Text == button.Content as string);
                var left = label.TranslatePoint(new Point(0, 0), button);
                var right = label.TranslatePoint(new Point(label.ActualWidth, 0), button);
                Assert.True(Layout.Shown(label) && left.X >= -0.5 && right.X <= button.ActualWidth + 0.5 &&
                    right.X > left.X, "the switch label fits its segment");
                Point p = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), root);
                view.MouseMove((int)p.X, (int)p.Y);
                view.MouseButtonDown((int)p.X, (int)p.Y, MouseButton.Left);
                view.MouseButtonUp((int)p.X, (int)p.Y, MouseButton.Left);
                Layout.Settle(view, root, ref time);
            }
            void CheckNote(string expected)
            {
                var text = Layout.Descendants(card).OfType<TextBlock>().Single(t => Layout.Shown(t) && t.Text == expected);
                Inside(text, root, "mode note");
                var whole = new TextBlock { Text = expected, FontSize = text.FontSize, FontFamily = text.FontFamily, TextWrapping = TextWrapping.Wrap };
                whole.Measure(new Size(text.ActualWidth, float.PositiveInfinity));
                Assert.True(whole.DesiredSize.Height <= text.ActualHeight + 0.5 &&
                    text.TranslatePoint(new Point(0, text.ActualHeight), card).Y <= card.ActualHeight + 0.5,
                    $"the full note fits inside the card at {width:0} x {height:0}");
            }
            CheckNote("Play as one theater commander save can be converted to multiplayer at any time");
            Click(Choice("MULTIPLAYER"));
            Assert.True(start.Multiplayer.On && !start.SinglePlayer.On && start.Theatre.Selected, "switch selects Theatre Commander");
            CheckNote("Play as one theater commander with two people, save is separate from single player theater campaigns.");
            Layout.Check(root, "multiplayer start screen");
            var actions = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
            foreach (string label in new[] { "HOST NEW", "HOST SAVED" })
                Inside(actions.Single(b => b.Content as string == label), root, label);
            Assert.True(!Layout.Descendants(root).OfType<Button>().Any(b => b.Content as string == "JOIN"),
                "the guest joins through Steam without a second campaign action");
            Assert.True(actions.All(b => b.Content as string is not ("Resume latest" or "Load" or "All saves") &&
                b.Command != start.StartCommand) && start.PresetVisibility == Visibility.Collapsed,
                "no solo or delegation actions while hosting");
            Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == start.SharedCommandNote),
                "shared command explained");
            Click(Choice("SINGLE PLAYER"));
            CheckNote("Play as one theater commander save can be converted to multiplayer at any time");
            Assert.True(start.SinglePlayer.On && !start.Multiplayer.On && start.PresetVisibility == Visibility.Visible &&
                Layout.Descendants(root).OfType<Button>().Count(b => Layout.Shown(b) &&
                    (b.Command == start.StartCommand || b.Content as string is "Load" or "All saves")) == 3,
                "solo actions return");
            var (savesView, savesRoot) = Host("SavesPage.xaml", page, width, height);
            time = 0;
            Layout.Settle(savesView, savesRoot, ref time);
            ForgetFallbackScroll();
            var buttons = Layout.Descendants(savesRoot).OfType<Button>().Where(Layout.Shown).ToList();
            Inside(buttons.Single(b => b.Content as string == "HOST"), savesRoot, "Host selected save");
            Assert.True(!buttons.Any(b => b.Content as string == "Delete" || b.Content as string == "LOAD"),
                "no destructive or solo actions on the shared picker");
            NothingLogged("multiplayer save picker");
        }
    }

    public static void MultiplayerRequiresBothModsAndOffersDirectTheatreOnly()
    {
        var fixture = Opened(withSaves: false);
        fixture.Store.Write("Career only", false, edit: h => h.Career = true);
        string missing = "Keel unavailable";
        int hosts = 0, pickers = 0, solo = 0;
        var page = new StartScreenViewModel(Real, _ => solo++, () => { }, fixture.Store, fixture.Chart,
            fixture.Pictures, () => Wall, () => { solo++; return null; }, () => solo++, () => missing, () => hosts++, () => pickers++);
        Listed(page.Refresh, () => page.ContinueVisibility == Visibility.Visible);
        var empty = new SaveLoadViewModel(false, Real, fixture.Store, fixture.Chart, () => Real.start, () => Wall,
            () => { }, null, hosting: true);
        Listed(empty.Refresh, () => empty.Empty.Length != 0);
        Assert.True(empty.Rows.Count == 0 && !empty.CanLoad, "Career alone cannot be hosted");
        page.Presets.Single(p => p.Name == "Bases").Command.Execute(null);
        page.Multiplayer.Command.Execute(null);
        page.StartCommand.Execute(null);
        page.LoadCommand.Execute(null);
        page.ContinueCommand.Execute(null);
        page.HostSavedCommand.Execute(null);
        page.HostCommand.Execute(null);
        Assert.True(page.MultiplayerVisibility == Visibility.Visible && !page.MultiplayerReady &&
            page.SharedCommandNote == missing && hosts + pickers + solo == 0, "missing plugins prevent a shared start");
        Assert.True(page.HostNewTip == missing && page.HostSavedTip == missing,
            "all disabled multiplayer actions explain the missing requirement");
        int updates = 0;
        page.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(page.MultiplayerReady)) updates++; };
        missing = null;
        page.Refresh();
        page.Refresh();
        Assert.True(updates == 1 && page.MultiplayerReady, "late initialization enables Host without retoggling");
        missing = "Keel unavailable";
        page.Refresh();
        Assert.True(updates == 2 && !page.MultiplayerReady, "a lost requirement disables both actions");
        page.SinglePlayer.Command.Execute(null);
        Assert.True(page.Presets.Single(p => p.On).Name == "Bases", "switching back preserves solo delegation");
        missing = null;
        page.Multiplayer.Command.Execute(null);
        Assert.True(hosts + pickers + solo == 0, "selecting multiplayer never starts or loads a campaign");
        page.HostCommand.Execute(null);
        var options = page.SharedOptions();
        Assert.True(hosts == 1 && options.Mode == CampaignMode.TheatreCommander && options.Preset == CommandPreset.AllDirect &&
            page.Multiplayer.On, "direct theatre command without losing the selection");
        page.HostSavedCommand.Execute(null);
        Assert.True(pickers == 1 && hosts == 1 && fixture.Store.LoadedName == null &&
            page.Multiplayer.On, "Host Saved opens the picker without continuing");
        page.Career.Command.Execute(null);
        page.StartCommand.Execute(null);
        page.HostCommand.Execute(null);
        Assert.True(solo == 1 && page.Mode == CampaignMode.Career && page.SinglePlayer.On &&
            page.MultiplayerVisibility == Visibility.Collapsed && hosts == 1, "Career can only start in single player");
    }
}
