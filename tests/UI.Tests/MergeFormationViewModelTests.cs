using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Formation;
using DynamicCampaignMod.UI.Merge;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// ((Rework Q4.2, the rule for every Q item) The sorting panel (a merge and a split) and the escort stations, their real view models
// over the real East Asia 1985 campaign, fog on: every button through its command, closed and reopened; inputs changed one at a time with the clock
// held and the texts asserted exactly; idle ticks rebuild and allocate nothing; nothing logged, Noesis's own log too. Each view parsed and laid out by
// the game's Noesis at its sizes (its full size, 150 %, and a small screen), with the longest names and more ships than fit; the plot drawn on its
// real canvas, its labels read back, an escort dragged with the mouse. The bindings are read by ToolsViewModelTests.EveryBindingOfTheToolsExists.)
internal static class MergeFormationViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public string Opened;
        public bool Reference = true;
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("DDG", "Guided Missile Destroyer", "Class " + unitIni);

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return _image;
        }

        public ImageSource Flag(string nation) => _image;
        public bool HasReference(string unitIni) => Reference;
        public void OpenReference(string unitIni) => Opened = unitIni;
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Assert.True(sim.State.Definition.fogOfWar, "the fog on");
        return sim;
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Same(string actual, string expected, string what) => Assert.True(actual == expected, $"{what}: \"{actual}\", not \"{expected}\"");

    private static (double Width, double Height) Room() => (2000, 2000);

    // A group of ours sailed, with fuel and weapons (a nuclear or unarmed ship reads otherwise), its speed known.
    private static TaskForce Sailing(CampaignSim sim, TaskForce not = null, int least = 3)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => t != not && t.SideId == state.PlayerSideId && t.Convoy == null && !t.AtSea && t.Ships.Count >= least
                                                      && t.Ships.All(s => !sim.Catalog.Ship(s.UnitIni).Nuclear && !sim.Catalog.Ship(s.UnitIni).Unarmed));
        Assert.True(sim.Orders.Sortie(group, force: true) == null, $"{group.Name} sails");
        group.LeavingPortUntil = default;
        group.Mission = null;
        group.Route.Clear();
        foreach (Hull ship in group.Ships)
        {
            ship.Fuel = 0.72;
            ship.Damage = 0;
            Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
            ship.Fuel = 0.72;
        }
        return group;
    }

    private sealed class Met
    {
        public CampaignSim Sim;
        public TaskForce From, Into;
        public Pictures Pictures = new Pictures();
        public PendingMerge Merge;
        public MergeViewModel Model;
        public TaskForce Closed;
        public int Closes;

        public MergeViewModel Open()
        {
            Sim.State.PendingMerge = Merge = new PendingMerge { FromId = From.Id, IntoId = Into.Id };
            Model = new MergeViewModel(Sim, Merge, Pictures, t =>
            {
                Closed = t;
                Closes++;
            }, Room);
            Model.Refresh();
            return Model;
        }
    }

    private static Met TwoMet()
    {
        CampaignSim sim = NewSim();
        TaskForce from = Sailing(sim), into = Sailing(sim, from);
        into.Position = GeoPoint.Offset(from.Position, 90, 0.8);
        return new Met { Sim = sim, From = from, Into = into };
    }

    public static void MultiplayerGuestGuideDoesNotClaimLocalClockControl()
    {
        var guest = new GuideViewModel(guest: true);
        var solo = new GuideViewModel();
        foreach (bool running in new[] { true, false })
        {
            guest.ClockRunning = solo.ClockRunning = running;
            Assert.True(guest.ClockNote.Contains("host") && !guest.ClockNote.Contains("Space") &&
                guest.ClockNote.Contains("does not pause"), "guest cannot stop the clock from the guide");
            Assert.True(solo.ClockNote.Contains(running ? "Space" : "paused"), "ordinary campaign instructions");
        }
    }

    public static void MultiplayerMergeSelectionSurvivesTheSourceDisappearingBeforeItsReceipt()
    {
        var met = TwoMet();
        var state = met.Sim.State;
        var panel = met.Open();
        // Orders.Regrouped redirects both IDs on the live meeting before
        // clearing it. The open panel must own the original pair by value.
        var meeting = (state.PendingMerge.FromId, state.PendingMerge.IntoId);
        Assert.True(MergeViewModel.Remaining(state, meeting, met.From) == null, "still pending");
        panel.AllRightCommand.Execute(null);
        panel.ConfirmCommand.Execute(null);
        Assert.True(state.PendingMerge == null && state.Mover(met.From.Id) == null &&
            MergeViewModel.Remaining(state, meeting, met.From) == met.Into &&
            MergeViewModel.Remaining(state, meeting, met.Into) == met.Into &&
            MergeViewModel.Remaining(state, meeting, null) == null,
            "the displayed picture can restore the survivor without stealing an unrelated selection");
    }

    public static void MultiplayerGuestCancelReleasesTheMergeAfterTheWindowCloses()
    {
        var met = TwoMet();
        var host = met.Sim;
        var guest = NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        host.State.PendingMerge = new PendingMerge { FromId = met.From.Id, IntoId = met.Into.Id };
        host.ReadPrompts = () => host.State.PendingMerge == null ? new MapPrompts() :
            new MapPrompts { MergeFrom = met.From.Id, MergeInto = met.Into.Id };
        var link = new CampaignLink(host, () => 0);
        var updates = new MapUpdates();
        var projection = new GuestProjection();
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        guest.GuestView = true;
        var requests = new List<MapRequest>();
        guest.SubmitOrder = requests.Add;

        void Sync()
        {
            var frame = link.Capture(host.ClockStopped ? "Hold" : "Map", true, 0);
            Assert.True(seat.Apply(updates.Publish(frame)), "verified host picture");
            projection.Apply(guest, seat.Frame);
            seat.Displayed(seat.Frame);
        }

        Sync();
        var group = (TaskForce)guest.State.Mover(met.From.Id);
        var merge = guest.State.PendingMerge;
        Assert.True(merge?.FromId == group.Id && merge.IntoId == met.Into.Id, "host offered the merge");
        bool closed = false;
        var oldPanel = new MergeViewModel(guest, merge, new Pictures(), _ => closed = true, Room);
        oldPanel.AllRightCommand.Execute(null);
        host.Orders.EndMerge();
        Assert.True(host.Missions.Join(met.From, met.Into) == null, "the same two groups meet again");
        Sync();
        Assert.True(guest.State.PendingMerge != null && guest.State.PendingMerge != merge, "new meeting replaces the old draft");
        oldPanel.ConfirmCommand.Execute(null);
        oldPanel.CancelCommand.Execute(null);
        Assert.True(!closed && requests.Count == 0, "old controls cannot sort or close the new meeting");
        merge = guest.State.PendingMerge;
        var panel = new MergeViewModel(guest, merge, new Pictures(), _ => closed = true, Room);
        panel.Refresh();
        var original = group.Ships[0];
        panel.LeftShips[0].MoveCommand.Execute(null);
        Assert.True(panel.CanConfirm, "the draft moves the first ship");
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Sync();
        panel.Refresh();
        Assert.True(group.Ships[0] != original && group.Ships[0].Id == original.Id && panel.CanConfirm,
            "a repaired map preserves the draft through replacement hull objects");
        panel.RightShips.Single(r => r.Tag == "moves").MoveCommand.Execute(null);
        Assert.True(!panel.CanConfirm && requests.Count == 0, "moving it back cancels the local draft without a command");
        seat.Backlogged = true;
        panel.CancelCommand.Execute(null);
        Assert.True(!closed && requests.Count == 0, "a refused cancellation leaves the choice open");
        seat.Backlogged = false;
        panel.CancelCommand.Execute(null);
        Assert.True(closed && requests.Count == 1, "guest closed the window before confirmation");
        Assert.True(seat.Pending.Track(requests.Single(), 0), "cancellation awaiting confirmation");
        var reopened = new MergeViewModel(guest, merge, new Pictures(), _ => closed = true, Room);
        closed = false;
        reopened.Refresh();
        reopened.CancelCommand.Execute(null);
        reopened.AllRightCommand.Execute(null);
        reopened.ConfirmCommand.Execute(null);
        Assert.True(!closed && requests.Count == 1, "a reopened meeting cannot also cancel or sort before the first result");
        link.Refresh(updates, seat.RequestRefresh().SyncId);
        Sync();
        Assert.True(guest.State.PendingMerge == merge, "a refresh cannot cancel a still-open merge");

        Assert.True(link.Handle(requests.Single(), "Hold").Error == null, "host accepted cancellation");
        Sync();
        Assert.True(!host.ClockStopped && !guest.ClockStopped && guest.State.PendingMerge == null, "both seats released");
        guest.QueueRename(group, "New group", null);
        guest.FlushRenames(long.MaxValue);
        seat.Chart.Displayed("[]", "[]");
        seat.Chart.Update(guest, new List<MapDrawing> { new MapDrawing { Kind = "Marker", Lat = 34, Lon = 128 } }, "[]", false);
        Assert.True(requests.Skip(1).Select(r => GuestProjection.Unpack<Decision>(r.Type).Kind)
            .SequenceEqual(new[] { "rename", "drawings" }), "rename and chart edits can be sent again");
    }

    private static string Ships(List<MergeShip> rows) => string.Join(",", rows.Select(r => r.Name));
    private static string Ships(IEnumerable<Hull> ships) => string.Join(",", ships.Select(s => s.Name));

    // Eight idle ticks: nothing rebuilt, no picture looked up, no byte made.
    private static void Idle(DynamicCampaignMod.UI.Kit.ViewModel model, Func<int> builds, Pictures pictures, string when)
    {
        model.Refresh();
        model.Refresh();
        int built = builds(), looked = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(builds() == built, $"{when}: idle ticks rebuilt {builds() - built} times");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == looked, $"{when}: idle ticks looked up {pictures.Lookups - looked} pictures");
    }

    // The panel as it opens, every button, the texts exact, a cancel and a reopen.
    public static void TheMergePanelOverALiveCampaign()
    {
        Met met = TwoMet();
        TaskForce from = met.From, into = met.Into;
        MergeViewModel model = met.Open();
        Hull lead = from.Ships[0], second = from.Ships[1], theirs = into.Ships[1];
        string kn = $"{Movement.SpeedOf(from):0} kn", kn2 = $"{Movement.SpeedOf(into):0} kn";

        Same(model.Intro, "0.8 nm apart. Move ships between the two groups; CONFIRM to apply.", "what happens");
        Same(model.IntroTip, "A group left without ships merges into the other. The clock stands still until you confirm or cancel.", "the rule in the (i)");
        Same(model.LeftName, from.Name, "the left group");
        Same(model.RightName, into.Name, "the right group");
        Same(model.LeftSummary, $"{from.Ships.Count} ships · {kn} · sailed to join", "the left's line");
        Same(model.RightSummary, $"{into.Ships.Count} ships · {kn2} · no mission", "the right's line");
        Same(Ships(model.LeftShips), Ships(from.Ships), "the left's rows");
        Same(Ships(model.RightShips), Ships(into.Ships), "the right's rows");
        Same(model.AllRightText, $"All to {into.Name}", "All to");
        Same(model.AllRightTip, $"Every ship of {from.Name} to {into.Name}, which keeps its name, course and mission (then Confirm)", "its tooltip");
        Assert.True(model.AllRightVisibility == Visibility.Visible, "All to shown");
        Assert.True(model.NameVisibility == Visibility.Collapsed && model.RightNameVisibility == Visibility.Visible, "no name to give");
        Assert.True(!model.CanConfirm, "CONFIRM off: nothing moved");
        Same(model.ConfirmTip, "Nothing moved yet: Cancel to sail on as you are", "why");
        Assert.True(model.MessageVisibility == Visibility.Collapsed, "no refusal");
        Assert.True(model.ViewWidth == 900 && model.ViewHeight == 594, $"the full size ({model.ViewWidth} x {model.ViewHeight})");

        // A ship's row: every field of the old cards, on its one line or in its tooltip.
        MergeShip row = model.LeftShips[0];
        Same(row.Line, "DDG · leader · fuel 72 % · ammo 100 %", "the leader's line");
        Same(row.Tip, $"{lead.Name}\nClass {lead.UnitIni} · Guided Missile Destroyer · leader\nFuel 72 % · ammunition 100 %", "the leader's tooltip");
        Same(row.Arrow, "→", "the left's arrow");
        Same(row.MoveTip, $"To {into.Name}", "where it goes");
        Same(row.Tag, "", "not moved");
        Assert.True(row.TagVisibility == Visibility.Collapsed && row.ProfileVisibility == Visibility.Visible && row.PlaceholderVisibility == Visibility.Collapsed, "its picture");
        Same(row.Placeholder, "DDG", "its letters");
        Same(model.LeftShips[1].Line, "DDG · fuel 72 % · ammo 100 %", "an escort's line");
        Same(model.RightShips[0].Arrow, "←", "the right's arrow");
        Same(model.RightShips[0].MoveTip, $"To {from.Name}", "back");

        row.ReferenceCommand.Execute(null);
        Same(met.Pictures.Opened, lead.UnitIni, "Ref opens its class");

        // An arrow, each way, and the draft only.
        model.LeftShips[1].MoveCommand.Execute(null);
        Assert.True(from.Ships.Contains(second) && !into.Ships.Contains(second), "nothing changes before CONFIRM");
        Same(model.RightShips.Last().Name, second.Name, "it moved to the right");
        Same(model.RightShips.Last().Tag, "moves", "tagged");
        Assert.True(model.RightShips.Last().TagVisibility == Visibility.Visible, "the tag shown");
        Same(model.RightShips.Last().Arrow, "←", "its arrow turned");
        Same(model.LeftSummary, $"{from.Ships.Count - 1} ships (now {from.Ships.Count}) · {kn} · sailed to join", "the left's count");
        Same(model.RightSummary, $"{into.Ships.Count + 1} ships (now {into.Ships.Count}) · {kn2} · no mission", "the right's count");
        Assert.True(model.CanConfirm, "CONFIRM on");
        Same(model.ConfirmTip, "1 ship changes group", "what it will do");
        model.RightShips.First(s => s.Name == theirs.Name).MoveCommand.Execute(null);
        Same(model.ConfirmTip, "2 ships change group", "two");
        Same(model.LeftShips.Last().Name, theirs.Name, "the other way");
        Same(model.LeftShips[0].Line, "DDG · leader · fuel 72 % · ammo 100 %", "the leader stays");
        Idle(model, () => model.Builds, met.Pictures, "a draft");

        model.ResetCommand.Execute(null);
        Same(Ships(model.LeftShips), Ships(from.Ships), "Reset, left");
        Same(Ships(model.RightShips), Ships(into.Ships), "Reset, right");
        Assert.True(!model.CanConfirm, "Reset: CONFIRM off");

        // All to the group joined.
        model.AllRightCommand.Execute(null);
        Assert.True(model.LeftShips.Count == 0 && model.RightShips.Count == from.Ships.Count + into.Ships.Count, "every ship right");
        Same(model.LeftSummary, "No ships left: merged into the other on Confirm", "the emptied side");
        Same(model.ConfirmTip, $"{from.Name} merges into {into.Name}", "the merge");

        // Cancel: nothing changed, the clock runs, closed with no group to select.
        int before = from.Ships.Count;
        model.CancelCommand.Execute(null);
        Assert.True(from.Ships.Count == before && met.Sim.State.TaskForces.Contains(from), "Cancel changes nothing");
        Assert.True(met.Sim.State.PendingMerge == null && met.Closes == 1 && met.Closed == null, "Cancel ends the merge and closes");

        // Reopened: as new.
        model = met.Open();
        Assert.True(!model.CanConfirm && model.LeftShips.Count == from.Ships.Count, "reopened as new");

        // CONFIRM: all at once, told in the log, the group kept to select.
        string fromName = from.Name, intoName = into.Name;
        int total = from.Ships.Count + into.Ships.Count;
        model.AllRightCommand.Execute(null);
        model.ConfirmCommand.Execute(null);
        Assert.True(!met.Sim.State.TaskForces.Contains(from) && into.Ships.Count == total, "merged");
        Assert.True(met.Sim.State.PendingMerge == null && met.Closes == 2 && met.Closed == into, "closed on the group joined");
        Assert.True(met.Sim.State.Messages.Any(m => m.Text == $"{fromName} and {intoName} sorted at sea: {fromName} merges into {intoName}."), "the log's line");
        NothingLogged("the merge panel");
    }

    // A swap confirmed; CONFIRM refused by the order, the draft back and the reason on the panel; the groups changed beneath it; a group gone.
    public static void ASwapARefusalAndAChangeBeneathTheDraft()
    {
        Met met = TwoMet();
        TaskForce from = met.From, into = met.Into;
        MergeViewModel model = met.Open();
        Hull mine = from.Ships[1], yours = into.Ships[1];
        model.LeftShips[1].MoveCommand.Execute(null);
        model.RightShips[1].MoveCommand.Execute(null);
        model.ConfirmCommand.Execute(null);
        Assert.True(into.Ships.Contains(mine) && from.Ships.Contains(yours), "swapped at once");
        Assert.True(met.Closed == into, "closed");

        // Too far apart by now: the order's own refusal.
        model = met.Open();
        into.Position = GeoPoint.Offset(from.Position, 90, 500);
        model.LeftShips[1].MoveCommand.Execute(null);
        string refused = met.Sim.Orders.MergeRefused(met.Merge);
        Assert.True(refused != null, "the order refuses");
        model.ConfirmCommand.Execute(null);
        Same(model.Message, refused, "the refusal on the panel");
        Assert.True(model.MessageVisibility == Visibility.Visible, "shown");
        Assert.True(!model.CanConfirm && Ships(model.LeftShips) == Ships(from.Ships), "the draft back");
        Assert.True(met.Closes == 1, "the panel stays open");
        model.ResetCommand.Execute(null);
        Assert.True(model.MessageVisibility == Visibility.Collapsed, "Reset clears it");

        // A ship gone beneath the draft.
        into.Position = GeoPoint.Offset(from.Position, 90, 0.8);
        model.Refresh();
        model.LeftShips[0].MoveCommand.Execute(null);
        from.Ships.RemoveAt(from.Ships.Count - 1);
        model.Refresh();
        Same(model.Message, "The groups changed meanwhile: the sorting starts again.", "told");
        Same(Ships(model.LeftShips), Ships(from.Ships), "the draft made again");
        Assert.True(!model.CanConfirm, "nothing moved any more");
        // A group gone: CampaignUI closes; a tick doesn't trip.
        met.Sim.State.TaskForces.Remove(into);
        model.Refresh();
        NothingLogged("the refusals");
    }

    // Each input changed alone: the panel made again and that text, only that; under what is shown, nothing.
    public static void EachInputMovesTheMergePanelAlone()
    {
        Met met = TwoMet();
        TaskForce from = met.From, into = met.Into;
        CampaignState state = met.Sim.State;
        MergeViewModel model = met.Open();
        Hull ship = from.Ships[0];
        void Changed(string what)
        {
            int built = model.Builds;
            model.Refresh();
            Assert.True(model.Builds == built + 1, $"{what}: shown again once ({model.Builds - built})");
            Idle(model, () => model.Builds, met.Pictures, what);
        }

        ship.Fuel = 0.71;
        Changed("fuel");
        Same(model.LeftShips[0].Line, "DDG · leader · fuel 71 % · ammo 100 %", "fuel");
        ship.Fuel = 0.7104;
        int builds = model.Builds;
        model.Refresh();
        Assert.True(model.Builds == builds, "fuel under what is shown: nothing");

        ship.Damage = 0.12;
        Changed("damage");
        Same(model.LeftShips[0].Line, "DDG · leader · damaged 12 % · fuel 71 % · ammo 100 %", "damage");
        Same(model.LeftShips[0].Tip, $"{ship.Name}\nClass {ship.UnitIni} · Guided Missile Destroyer · leader\nFuel 71 % · ammunition 100 % · damaged 12 %", "damage in the tooltip");

        foreach (string magazine in ship.Ammo.Keys.ToList())
            ship.Ammo[magazine] = 0;
        Changed("ammunition");
        Same(model.LeftShips[0].Line, "DDG · leader · damaged 12 % · fuel 71 % · ammo 0 %", "ammunition");

        from.Name = "Renamed Left";
        Changed("a name");
        Same(model.LeftName, "Renamed Left", "a name");
        Same(model.Title, $"Renamed Left meets {into.Name}", "the title follows");

        ship.Name = "Renamed Ship";
        Changed("a ship's name");
        Same(model.LeftShips[0].Name, "Renamed Ship", "a ship's name");

        into.Position = GeoPoint.Offset(from.Position, 90, 1.2);
        Changed("the distance");
        Same(model.Intro, "1.2 nm apart. Move ships between the two groups; CONFIRM to apply.", "the distance");

        from.SpeedKnots = 11;
        Changed("the speed");
        Same(model.LeftSummary, $"{from.Ships.Count} ships · 11 kn · sailed to join", "the speed");

        from.WeatherKnots = 6;
        Changed("the weather's cap");
        Same(model.LeftSummary, $"{from.Ships.Count} ships · 6 kn (heavy seas) · sailed to join", "the weather's cap");
        from.WeatherKnots = 0;
        Changed("the weather gone");

        from.Mission = new GroupMission { Kind = MissionKind.Follow, TargetId = into.Id, Point = into.Position };
        Changed("the mission");
        Same(model.LeftSummary, $"{from.Ships.Count} ships · 11 kn · following {into.Name}", "the mission");

        into.Name = "Renamed Right";
        Changed("the group followed renamed");
        Same(model.LeftSummary, $"{from.Ships.Count} ships · 11 kn · following Renamed Right", "its name in the mission");
        Same(model.RightName, "Renamed Right", "and on the right");

        // The clock: only with a mission that counts down; a minute shown again costs nothing else.
        state.Now = state.Now.AddMinutes(1);
        Changed("a minute");
        state.Now = state.Now.AddSeconds(10);
        builds = model.Builds;
        model.Refresh();
        Assert.True(model.Builds == builds, "ten seconds: nothing");
        NothingLogged("the inputs");
    }

    // The fog: our groups only. A group of ours closing with an enemy says so and never names it.
    public static void AnEnemyTargetIsNeverNamed()
    {
        Met met = TwoMet();
        CampaignState state = met.Sim.State;
        TaskForce enemy = state.TaskForces.First(t => t.SideId != state.PlayerSideId && t.Convoy == null);
        Assert.True(met.Sim.Orders.Sortie(enemy, force: true) == null && state.Mover(enemy.Id) == enemy, "the enemy at sea, a target that could be named");
        met.From.Mission = new GroupMission { Kind = MissionKind.Hunt, TargetId = enemy.Id, Point = met.From.Position, AreaNm = 50 };
        MergeViewModel model = met.Open();
        Assert.True(model.LeftSummary.Contains("closing with an enemy group") && !model.LeftSummary.Contains(enemy.Name), $"unnamed: {model.LeftSummary}");
        Assert.True(!model.LeftShips.Concat(model.RightShips).Any(r => enemy.Ships.Any(s => s.Name == r.Name)), "no enemy ship");
        NothingLogged("the fog");
    }

    public static void MultiplayerSplitCannotConfirmAnOlderRosterBetweenPanelRefreshes()
    {
        var host = NewSim();
        var group = Sailing(host);
        int chosen = group.Ships[1].Id;
        var guest = NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        guest.GuestView = true;
        var sent = new List<MapRequest>();
        guest.SubmitOrder = request =>
        {
            Assert.True(seat.Pending.Track(request, 0), "one split at a time");
            sent.Add(request);
        };
        void Sync()
        {
            var frame = link.Capture("Map", true, 0);
            Assert.True(seat.Receive(frame, true), "receive group change");
            projection.Apply(guest, frame);
            seat.Displayed(frame);
            seat.Pending.Tick(frame, 0, seat.PresentedSync, _ => { });
        }

        Sync();
        int closed = 0;
        TaskForce selected = null;
        MergeViewModel Draft(CampaignSim sim)
        {
            var model = new MergeViewModel(sim, (TaskForce)sim.State.Mover(group.Id), new Pictures(), t => { selected = t; closed++; }, Room);
            model.LeftShips[1].MoveCommand.Execute(null);
            Assert.True(model.CanConfirm, "one hull selected for splitting");
            return model;
        }
        var home = Draft(host);
        var away = Draft(guest);
        Assert.True(host.Orders.SplitAtSea(group, new[] { 0 }, "Detached").Refused == null, "the roster changes");
        Sync();
        // A click can reach the old row after delivery but before the next panel refresh.
        home.ConfirmCommand.Execute(null);
        away.ConfirmCommand.Execute(null);
        Assert.True(sent.Count == 0 && closed == 0 && group.Ships.First().Id == chosen &&
            new[] { home, away }.All(p => !p.CanConfirm && p.RightShips.Count == 0 && p.LeftShips.Count == group.Ships.Count),
            "neither side can confirm a draft made against the old roster");
        bool frameClose = true;
        away.EnableClose = enabled => frameClose = enabled;
        away.LeftShips[0].MoveCommand.Execute(null);
        away.NewName = "Patrol";
        seat.Backlogged = true;
        away.ConfirmCommand.Execute(null);
        Assert.True(sent.Count == 0 && closed == 0 && away.CanConfirm && away.RightShips.Count == 1 &&
            away.NewName == "Patrol" && !string.IsNullOrEmpty(away.Message), "a local refusal leaves the reviewed draft open");
        seat.Backlogged = false;
        away.ConfirmCommand.Execute(null);
        away.ConfirmCommand.Execute(null);
        away.RightShips.Single().MoveCommand.Execute(null);
        away.NewName = "Too late";
        away.ResetCommand.Execute(null);
        Assert.True(away.RightShips.Count == 1 && away.NewName == "Patrol", "submission keeps the reviewed draft");
        away.CancelCommand.Execute(null);
        Assert.True(!frameClose && !away.CanEdit && !away.CanConfirm && away.IntroTip.Contains("does not pause") &&
            away.CancelTip.Contains("host"), "no false pause or clickable controls while waiting for a split");
        var order = GuestProjection.Unpack<Decision>(sent.Single().Type);
        Assert.True(order.Kind == "split" && order.Id == group.Id && order.Items.SequenceEqual(new[] { chosen }) &&
            order.Text == "Patrol" && closed == 0, "a retry submits only the reviewed hull and waits for the host");
        var reply = link.Handle(sent.Single(), "Map");
        seat.Pending.Receive(reply);
        Assert.True(!frameClose && !away.CanEdit, "a receipt cannot re-enable the old draft");
        Assert.True(reply.Error == null && group.Ships.All(h => h.Id != chosen) && closed == 0,
            "the receipt alone cannot close the draft before the map changes");
        Sync();
        var split = guest.State.TaskForces.Single(t => t.Ships.Any(h => h.Id == chosen));
        Assert.True(frameClose && closed == 1 && selected == split && split.Name == "Patrol" && split.Ships.Count == 1 && split.Id ==
            host.State.TaskForces.Single(t => t.Ships.Any(h => h.Id == chosen)).Id, "both maps agree and the draft closes once");
    }

    // A split: the group on the left, the new one to name on the right; every order; a reopen.
    public static void ASplitAtSea()
    {
        CampaignSim sim = NewSim();
        TaskForce group = Sailing(sim);
        var pictures = new Pictures { Reference = false };
        TaskForce closed = null;
        int closes = 0;
        MergeViewModel Open() => new MergeViewModel(sim, group, pictures, t =>
        {
            closed = t;
            closes++;
        }, Room);
        MergeViewModel model = Open();
        model.Refresh();
        string name = group.Name;
        Same(model.Intro, "Move the new task force's ships to the right, name it if you wish; CONFIRM to apply.", "what happens");
        Same(model.IntroTip, $"It forms where {name} is, stopped and without orders. The clock stands still until you confirm or cancel.", "the rule");
        Same(model.RightName, "The new task force", "its name");
        Same(model.Title, $"Split {name}", "the title");
        Same(model.RightSummary, "No ships yet", "empty");
        Same(model.LeftSummary, $"{group.Ships.Count} ships · {Movement.SpeedOf(group):0} kn · no mission", "the group");
        Assert.True(model.AllRightVisibility == Visibility.Collapsed && model.NameVisibility == Visibility.Visible && model.RightNameVisibility == Visibility.Collapsed, "a split's parts");
        Assert.True(!model.CanConfirm, "CONFIRM off");
        Same(model.ConfirmTip, "Move at least one ship to the right", "why");
        Assert.True(model.LeftShips[0].ReferenceVisibility == Visibility.Collapsed, "no reference for it: no Ref");

        Hull moved = group.Ships[1];
        model.LeftShips[1].MoveCommand.Execute(null);
        Same(model.RightSummary, "1 ship · stopped, no orders", "one ship");
        Same(model.ConfirmTip, "The new task force forms with 1 ship", "what it will do");
        Same(model.RightShips[0].Tag, "moves", "tagged");
        Same(model.RightShips[0].Line, "DDG · leader · fuel 72 % · ammo 100 %", "it would lead");
        Assert.True(model.CanConfirm, "CONFIRM on");
        model.NewName = "  Hunters  ";
        Same(model.RightName, "Hunters", "named");
        Same(model.ConfirmTip, "Hunters forms with 1 ship", "named, CONFIRM");
        Same(model.LeftShips[0].MoveTip, "To Hunters", "named, the arrows");
        Idle(model, () => model.Builds, pictures, "a split");

        // All moved: one must stay.
        while (model.LeftShips.Count > 0)
            model.LeftShips[0].MoveCommand.Execute(null);
        Assert.True(!model.CanConfirm, "none left: off");
        Same(model.ConfirmTip, $"Keep at least one ship in {name}", "why");
        model.RightShips[0].MoveCommand.Execute(null);

        // Cancel, reopen.
        int count = group.Ships.Count;
        model.CancelCommand.Execute(null);
        Assert.True(closes == 1 && closed == null && group.Ships.Count == count, "cancelled");
        model = Open();
        model.LeftShips[1].MoveCommand.Execute(null);
        model.NewName = "Hunters";
        model.ConfirmCommand.Execute(null);
        Assert.True(closes == 2 && closed != null && closed.Name == "Hunters" && closed.Ships.Single() == moved && !group.Ships.Contains(moved), "split");
        NothingLogged("a split");
    }

    private static FormationViewModel Stations(CampaignSim sim, TaskForce group, Pictures pictures) => new FormationViewModel(sim, group, pictures, Room);

    // The escort stations' rows and buttons, the texts exact; each input alone; idle; close and reopen.
    public static void TheEscortStationsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        TaskForce group = Sailing(sim, null, 4);
        var pictures = new Pictures();
        FormationViewModel model = Stations(sim, group, pictures);
        int redraws = 0;
        model.Redraw += () => redraws++;
        model.Refresh();
        Same(model.Title, $"Escort stations · {group.Name}", "the title");
        Assert.True(model.ViewWidth == 840 && model.ViewHeight == 594, "the full size");
        Assert.True(model.Ships.Count == group.Ships.Count, "a row a ship");
        Same(model.Ships[0].Name, group.Ships[0].Name, "the leader's row");
        Same(model.Ships[0].Station, "leader", "the leader");
        Assert.True(model.Ships[0].LeadVisibility == Visibility.Collapsed && model.Ships[1].LeadVisibility == Visibility.Visible, "Lead on the escorts");
        Assert.True(model.Ships[0].ProfileVisibility == Visibility.Visible, "its profile");
        Same(model.Ships[1].Station, "2.0 nm ahead", "the first escort, default");
        Same(string.Join(" ", model.Scales.Select(s => s.Name)), "3 nm 6 nm 12 nm 30 nm", "the scales");
        Same(string.Join(" ", model.Scales.Where(s => s.On).Select(s => s.Name)), "3 nm", "the scale that fits");
        Assert.True(redraws == 0, "nothing drawn on a tick");
        Idle(model, () => model.Builds, pictures, "open");

        // A scale.
        model.Scales[2].Command.Execute(null);
        Assert.True(model.Scale == 12 && redraws == 1, "12 nm chosen, drawn again");
        Same(string.Join(" ", model.Scales.Where(s => s.On).Select(s => s.Name)), "12 nm", "lit");

        // A station set; a station moved elsewhere (the deployment's Default screen): alone, the rows and the plot.
        Hull escort = group.Ships[1];
        model.SetStation(escort, new Station { Right = 3, Ahead = 0 });
        Same(model.Ships[1].Station, "3.0 nm, 090° relative", "a station");
        Assert.True(redraws == 2, "the plot");
        group.Stations[escort.Id] = new Station { Right = 0, Ahead = -4 };
        int built = model.Builds;
        model.Refresh();
        Same(model.Ships[1].Station, "4.0 nm, 180° relative", "moved elsewhere");
        Assert.True(model.Builds == built + 1 && redraws == 3, "made again once");
        Idle(model, () => model.Builds, pictures, "a station");

        // Rename alone: the title, and the rows; the plot's labels are the ships'.
        group.Name = "Renamed";
        model.Refresh();
        Same(model.Title, "Escort stations · Renamed", "the title follows");
        Assert.True(redraws == 3, "no plot");
        escort.Name = "USS Renamed";
        model.Refresh();
        Same(model.Ships[1].Name, "USS Renamed", "a ship renamed");
        Assert.True(redraws == 4, "its label");

        // Lead: the others keep their places.
        Hull oldLead = group.Ships[0];
        model.Ships[1].LeadCommand.Execute(null);
        Assert.True(group.Ships[0] == escort, "the new leader");
        Same(model.Ships[0].Name, "USS Renamed", "its row first");
        Same(model.Ships[0].Station, "leader", "reads leader");
        Assert.True(model.Ships[0].LeadVisibility == Visibility.Collapsed, "no Lead on it");
        Same(model.Ships.First(r => r.Name == oldLead.Name).Station, "4.0 nm ahead", "the old leader's now ahead of it");
        Assert.True(redraws == 5, "drawn once for it");

        // A ship gone (sunk, merged): the plot too.
        group.Ships.RemoveAt(group.Ships.Count - 1);
        model.Refresh();
        Assert.True(model.Ships.Count == group.Ships.Count && redraws == 6, "a ship gone");

        // Default screen.
        model.ResetCommand.Execute(null);
        Assert.True(group.Stations.Count == 0, "Default screen");
        Same(model.Ships[1].Station, "2.0 nm ahead", "back on the screen");
        Idle(model, () => model.Builds, pictures, "Default screen");

        // Reopened: the scale fits what is there.
        group.Stations[group.Ships[1].Id] = new Station { Right = 0, Ahead = 25 };
        model = Stations(sim, group, pictures);
        model.Refresh();
        Assert.True(model.Scale == 30, $"the scale that fits 25 nm ({model.Scale})");
        Same(model.Ships[1].Station, "25.0 nm ahead", "far");
        group.Stations.Clear();
        model = Stations(sim, group, pictures);
        Assert.True(model.Scale == 3, "and the default screen");
        NothingLogged("the escort stations");
    }

    public static void AStationReadsAheadOrItsBearing()
    {
        Same(FormationViewModel.Describe(new Station()), "on the leader", "on it");
        Same(FormationViewModel.Describe(new Station { Ahead = 2 }), "2.0 nm ahead", "ahead");
        Same(FormationViewModel.Describe(new Station { Right = -0.001, Ahead = 2 }), "2.0 nm ahead", "a hair to port is 360 rounded");
        Same(FormationViewModel.Describe(new Station { Right = 2, Ahead = 2 }), "2.8 nm, 045° relative", "a bearing");
        Same(FormationViewModel.Describe(new Station { Right = -2, Ahead = -2 }), "2.8 nm, 225° relative", "the other side");
        Same(FormationPlot.LabelOf("USS Iowa"), "Iowa", "a prefix");
        Same(FormationPlot.LabelOf("HMAS Melbourne"), "Melbourne", "a longer one");
        Same(FormationPlot.LabelOf("Kirov"), "Kirov", "none");
        Same(FormationPlot.LabelOf("Admiral Kuznetsov"), "Admiral Kuznetsov", "a word");
        Same(FormationPlot.LabelOf("Otvazhnyy 2"), "Otvazhnyy 2", "a name in two words");
    }

    // (Labels step aside: no two overlap, none over a symbol or a ring's range, none off the plot: the stations the old plot lost.)
    public static void LabelsStepAsideAndStayOnThePlot()
    {
        var box = new Func<double, double, double, double, FormationPlot.LabelBox>((l, t, w, h) => new FormationPlot.LabelBox(l, t, w, h));
        var points = new List<Point> { new Point(200, 200), new Point(200, 170), new Point(208, 165), new Point(392, 200), new Point(385, 20), new Point(10, 390), new Point(200, 196) };
        var widths = points.Select(p => 90.0).ToList();
        var taken = new List<FormationPlot.LabelBox> { box(230, 185, 44, 15) };
        FormationPlot.LabelBox[] places = FormationPlot.LabelPlaces(points, widths, taken, 400);
        for (int i = 0; i < places.Length; i++)
        {
            FormationPlot.LabelBox a = places[i];
            Assert.True(a.Left >= 0 && a.Top >= 0 && a.Left + a.Width <= 400 && a.Top + a.Height <= 400, $"label {i} on the plot ({a.Left:0},{a.Top:0})");
            Assert.True(!a.Overlaps(taken[0]), $"label {i} clear of a ring's range");
            for (int j = 0; j < places.Length; j++)
            {
                Assert.True(i == j || !a.Overlaps(places[j]), $"labels {i} and {j} overlap");
                Assert.True(!a.Overlaps(box(points[j].X - 8, points[j].Y - 8, 16, 12)), $"label {i} over symbol {j}");
            }
        }
        // The first choice stays right of the symbol when it is free.
        FormationPlot.LabelBox alone = FormationPlot.LabelPlaces(new List<Point> { new Point(100, 300) }, new List<double> { 50 }, new List<FormationPlot.LabelBox>(), 400)[0];
        Assert.True(alone.Left == 112 && alone.Top > 280 && alone.Top < 300, $"to the right ({alone.Left},{alone.Top})");
        // On the right edge it takes the left.
        FormationPlot.LabelBox edge = FormationPlot.LabelPlaces(new List<Point> { new Point(390, 100) }, new List<double> { 50 }, new List<FormationPlot.LabelBox>(), 400)[0];
        Assert.True(edge.Left + edge.Width <= 378, $"to the left ({edge.Left})");
    }

    private static (View View, FrameworkElement Root) Host(string file, object model, double width, double height)
    {
        var root = (FrameworkElement)GUI.ParseXaml(ToolsViewModelTests.Xaml(file));
        Assert.True(root != null, $"{file} parsed");
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)Math.Ceiling(width), (int)Math.Ceiling(height));
        return (view, root);
    }

    // The sizes: the full size; 150 % on a 1080p screen (host less the frame, in the view's units); a small screen at 150 %.
    private static readonly (double Width, double Height)[] Rooms = { (2000, 2000), (1920 / 1.5 - 48, 1080 / 1.5 - 58 - 56), (1280 / 1.5 - 48, 720 / 1.5 - 58 - 56) };

    // The whole view at each size: the longest names, more ships than fit, a refusal; nothing cut; each column its own one scroll that scrolls;
    // the buttons' heights; CONFIRM last, whole.
    public static void TheMergePanelFitsItsSizes()
    {
        foreach ((double width, double height) in Rooms)
        {
            Met met = TwoMet();
            TaskForce from = met.From, into = met.Into;
            from.Name = into.Name = "South Sea Fleet Landing Squadron Number Eleven of the Long Names";
            into.Ships.AddRange(met.Sim.State.TaskForces.Where(t => t != from && t != into && t.SideId == from.SideId).SelectMany(t => t.Ships).Take(14).ToList());
            foreach (Hull ship in into.Ships)
                ship.Name = "USS The Very Longest Name a Ship Ever Had";
            into.Ships[1].Damage = 0.5;
            met.Sim.State.PendingMerge = met.Merge = new PendingMerge { FromId = from.Id, IntoId = into.Id };
            var model = new MergeViewModel(met.Sim, met.Merge, met.Pictures, _ => { }, () => (width, height));
            (View view, FrameworkElement root) = Host("Merge.xaml", model, width, height);
            double time = 0;
            string at = $"{width:0} x {height:0}";
            model.Refresh();
            model.LeftShips[1].MoveCommand.Execute(null);
            into.Position = GeoPoint.Offset(from.Position, 90, 500);
            model.ConfirmCommand.Execute(null);
            Assert.True(model.MessageVisibility == Visibility.Visible, $"{at}: the refusal");
            Layout.Settle(view, root, ref time);
            Layout.Check(root, at);
            Assert.True(Math.Abs(root.ActualWidth - Math.Min(900, width)) < 1 && Math.Abs(root.ActualHeight - Math.Min(594, height)) < 1, $"{at}: the view {root.ActualWidth} x {root.ActualHeight}");

            List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().ToList();
            Assert.True(scrolls.Count == 2, $"{at}: one scroll a column ({scrolls.Count})");
            Assert.True(!scrolls.Any(s => Layout.Descendants(s).OfType<ScrollViewer>().Any()), $"{at}: never one inside another");
            Assert.True(scrolls.Any(s => s.ScrollableHeight > 0), $"{at}: a long side scrolls");

            List<Button> buttons = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
            Button confirm = buttons.Single(b => (b.Content as string) == "CONFIRM");
            Assert.True(Math.Abs(confirm.ActualHeight - 24) < 0.5, $"{at}: CONFIRM 24 high");
            Point corner = confirm.TranslatePoint(new Point(0, 0), root);
            Assert.True(corner.X + confirm.ActualWidth <= root.ActualWidth + 0.5 && corner.Y + confirm.ActualHeight <= root.ActualHeight + 0.5, $"{at}: CONFIRM inside");
            foreach (Button button in buttons.Where(b => (b.Content as string)?.Length == 1 || (b.Content as string) == "Ref"))
                Assert.True(Math.Abs(button.ActualHeight - 22) < 0.5, $"{at}: a row's button 22 high ({button.Content}: {button.ActualHeight})");
            Assert.True(buttons.Count(b => (b.Content as string) == "Ref") >= 2, $"{at}: Ref");
            List<Image> images = Layout.Descendants(root).OfType<Image>().Where(Layout.Shown).ToList();
            Assert.True(images.Count > 2 && images.All(i => i.ActualHeight <= 38.5), $"{at}: the profiles");
            NothingLogged(at);

            // A split in the same view.
            var split = new MergeViewModel(met.Sim, from, met.Pictures, _ => { }, () => (width, height));
            root.DataContext = split;
            split.Refresh();
            split.LeftShips[1].MoveCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Layout.Check(root, $"{at}, a split");
            TextBox box = Layout.Descendants(root).OfType<TextBox>().Single(Layout.Shown);
            Assert.True(Math.Abs(box.ActualHeight - 28) < 0.5, $"{at}: the name box 28 high (24 clipped the name)");
            NothingLogged($"{at}, a split");
        }
    }

    // The escort stations at each size, on the real plot: the shared brushes on it, the labels clear, the rows beside it in one scroll; an escort
    // dragged with the mouse sets its station; a redraw mid-drag ends the drag.
    public static void TheEscortStationsFitAndTheirPlotWorks()
    {
        foreach ((double width, double height) in Rooms)
        {
            CampaignSim sim = NewSim();
            TaskForce group = Sailing(sim, null, 4);
            group.Ships.AddRange(sim.State.TaskForces.Where(t => t != group && t.SideId == group.SideId).SelectMany(t => t.Ships).Take(10).ToList());
            int n = 0;
            foreach (Hull ship in group.Ships)
                ship.Name = n++ == 2 ? "USS The Very Longest Name a Ship Ever Had" : $"USS Name{n}";
            var pictures = new Pictures();
            var model = new FormationViewModel(sim, group, pictures, () => (width, height));
            (View view, FrameworkElement root) = Host("Formation.xaml", model, width, height);
            double time = 0;
            string at = $"{width:0} x {height:0}";
            model.Refresh();
            var plot = (Canvas)root.FindName("Plot");
            Assert.True(plot != null, $"{at}: the plot");
            new FormationPlot(plot, model);
            Layout.Settle(view, root, ref time);
            Layout.Check(root, at);
            Assert.True(Layout.Descendants(root).OfType<ScrollViewer>().Count() == 1, $"{at}: one scroll");
            Assert.True(Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).All(b => Math.Abs(b.ActualHeight - ((b.Content as string) == "Lead" ? 22 : (b.Content as string) == "Default screen" ? 24 : 22)) < 0.5), $"{at}: the buttons' heights");
            Assert.True(Layout.Descendants(root).OfType<Image>().Any(Layout.Shown), $"{at}: the profiles");

            List<TextBlock> texts = Layout.Descendants(plot).OfType<TextBlock>().ToList();
            List<TextBlock> names = texts.Where(t => t.FontSize == 12).ToList();
            Assert.True(names.Count == group.Ships.Count, $"{at}: a name a ship");
            Same(names[0].Text, "Name1", "the prefix off");
            foreach (TextBlock label in texts)
                Assert.True(label.Foreground != null, $"{at}: {label.Text}: a brush");
            Assert.True(Layout.Descendants(plot).OfType<Noesis.Path>().All(p => p.Fill != null), $"{at}: the symbols' brushes");
            Assert.True(Layout.Descendants(plot).OfType<Ellipse>().Count() == 3 && Layout.Descendants(plot).OfType<Ellipse>().All(e => e.Stroke != null), $"{at}: three rings");
            foreach (TextBlock label in names)
            {
                float left = Canvas.GetLeft(label), top = Canvas.GetTop(label);
                Assert.True(left >= 0 && top >= 0 && left + label.ActualWidth <= 400 && top + label.ActualHeight <= 400, $"{at}: {label.Text} on the plot");
                foreach (TextBlock other in texts.Where(o => o != label))
                {
                    var a = new FormationPlot.LabelBox(left, top, label.ActualWidth, label.ActualHeight);
                    var b = new FormationPlot.LabelBox(Canvas.GetLeft(other), Canvas.GetTop(other), other.ActualWidth, other.ActualHeight);
                    Assert.True(!a.Overlaps(b), $"{at}: {label.Text} over {other.Text}");
                }
            }

            // Scale and Default screen on the live plot; a mid-size scale: the rings' texts as they were.
            model.Scales[1].Command.Execute(null);
            Layout.Settle(view, root, ref time);
            Same(string.Join(" ", Layout.Descendants(plot).OfType<TextBlock>().Where(t => t.FontSize == 11 && t.Text != "course").Select(t => t.Text)), "2 nm 4 nm 6 nm", $"{at}: the rings' ranges");
            NothingLogged(at);
        }
    }

    public static void AnEscortIsDraggedWithTheMouse()
    {
        CampaignSim sim = NewSim();
        TaskForce group = Sailing(sim, null, 4);
        var pictures = new Pictures();
        var model = new FormationViewModel(sim, group, pictures, Room);
        (View view, FrameworkElement root) = Host("Formation.xaml", model, 840, 594);
        double time = 0;
        model.Refresh();
        var plot = (Canvas)root.FindName("Plot");
        new FormationPlot(plot, model);
        Layout.Settle(view, root, ref time);

        // Where the first escort is: 2 nm ahead at 3 nm a radius of 182, on the screen.
        double pixels = 182.0 / model.Scale;
        Point origin = plot.TranslatePoint(new Point(0, 0), root);
        int X(double x) => (int)Math.Round(origin.X + x);
        int Y(double y) => (int)Math.Round(origin.Y + y);
        double centre = 200, y0 = centre - 2 * pixels, toX = centre + pixels, toY = centre;
        view.MouseMove(X(centre), Y(y0));
        view.MouseButtonDown(X(centre), Y(y0), MouseButton.Left);
        view.Update(time += 0.1);
        view.MouseMove(X(toX), Y(toY));
        view.Update(time += 0.1);
        Noesis.Path symbol = Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1);
        Assert.True(Math.Abs(Canvas.GetLeft(symbol) + 8 - toX) < 2, $"its symbol follows ({Canvas.GetLeft(symbol)})");
        view.MouseButtonUp(X(toX), Y(toY), MouseButton.Left);
        view.Update(time += 0.1);
        Station station = Formations.StationOf(group, 1);
        Assert.True(Math.Abs(station.Right - 1) < 0.11 && Math.Abs(station.Ahead) < 0.11, $"the station set ({station.Right}, {station.Ahead})");
        Same(model.Ships[1].Station, FormationViewModel.Describe(station), "its row");
        // Beyond the scale: as far as it goes.
        double farPixels = 182.0 / model.Scale;
        Point at = new Point(Canvas.GetLeft(Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1)) + 8, Canvas.GetTop(Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1)) + 8);
        view.MouseMove(X(at.X), Y(at.Y));
        view.MouseButtonDown(X(at.X), Y(at.Y), MouseButton.Left);
        view.MouseMove(X(399), Y(centre));
        view.MouseButtonUp(X(399), Y(centre), MouseButton.Left);
        view.Update(time += 0.1);
        station = Formations.StationOf(group, 1);
        Assert.True(Math.Abs(Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead) - model.Scale) < 0.11, $"held at the scale ({station.Right}, {station.Ahead}, {farPixels})");
        sim.Orders.SetStation(group, group.Ships[1], new Station { Right = 12, Ahead = 0 });
        model.Scale = 3;
        model.Refresh();
        Layout.Settle(view, root, ref time);
        view.MouseMove(X(382), Y(centre));
        view.MouseButtonDown(X(382), Y(centre), MouseButton.Left);
        view.MouseButtonUp(X(382), Y(centre), MouseButton.Left);
        view.Update(time += 0.1);
        station = Formations.StationOf(group, 1);
        Assert.True(station.Right == 12 && station.Ahead == 0, "clicking an off-scale escort leaves its real range alone");
        NothingLogged("the drag");
    }

    public static void MultiplayerFormationButtonsRespectChangesBeforeTheRowsRefresh()
    {
        foreach (bool onGuest in new[] { false, true })
        {
            var host = NewSim();
            var group = Sailing(host, null, 4);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var link = new CampaignLink(host, () => 0);
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            var projection = new GuestProjection();
            var updates = new MapUpdates();
            var sent = new List<MapRequest>();
            guest.SubmitOrder = r => sent.Add(GuestProjection.Unpack<MapRequest>(GuestProjection.Pack(r)));
            void Sync()
            {
                Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "map");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
            }
            Sync();
            var remote = (TaskForce)guest.State.Mover(group.Id);
            var local = onGuest ? remote : group;
            var model = new FormationViewModel(onGuest ? guest : host, local, new Pictures(), Room, () => onGuest ? null : link);
            void Confirm(string action)
            {
                if (onGuest)
                {
                    var request = sent.Single();
                    Assert.True(request.Action == action && link.Handle(request, "Map").Error == null, "reviewed " + action);
                    sent.Clear();
                }
                Sync();
                Assert.True(FormationEdit.Stamp(remote) == FormationEdit.Stamp(group), "both commanders see the same formation");
                model.Refresh();
            }

            model.Refresh();
            var reset = model.ResetCommand;
            host.Orders.SetStation(group, group.Ships[1], new Station { Right = -1, Ahead = -2 });
            Sync();
            string edited = FormationEdit.Stamp(group);
            reset.Execute(null);
            Assert.True(sent.Count == 0 && FormationEdit.Stamp(local) == edited && FormationEdit.Stamp(group) == edited,
                "a stale reset leaves the new station in place");
            model.Refresh();
            model.ResetCommand.Execute(null);
            Confirm("reset-formation");
            Assert.True(group.Stations.Count == 0, "a reviewed reset restores default stations");

            var lead = model.Ships[2].LeadCommand;
            int chosen = group.Ships[2].Id;
            host.Orders.SetLeader(group, group.Ships[1]);
            Sync();
            edited = FormationEdit.Stamp(group);
            lead.Execute(null);
            Assert.True(sent.Count == 0 && FormationEdit.Stamp(local) == edited && FormationEdit.Stamp(group) == edited,
                "the retained Lead button cannot supersede another commander");
            model.Refresh();
            model.Ships[group.Ships.FindIndex(s => s.Id == chosen)].LeadCommand.Execute(null);
            Confirm("lead");
            Assert.True(group.Ships[0].Id == chosen, "the reviewed escort takes the lead");
        }
    }

    public static void MultiplayerFormationPlotDropsUnconfirmedPositionsOnCaptureLossOrRefusal()
    {
        foreach (bool loseCapture in new[] { false, true })
        {
            var host = NewSim();
            var group = Sailing(host, null, 4);
            GuestProjection.UseDirectCommand(host);
            var link = new CampaignLink(host, () => 0);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            var projection = new GuestProjection();
            var updates = new MapUpdates();
            MapRequest sent = null;
            guest.SubmitOrder = q => { sent = q; Assert.True(seat.Pending.Track(q, 0), "track the pending station"); };
            void Sync()
            {
                Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "host picture");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
            }
            Sync();
            var sim = guest;
            var local = (TaskForce)sim.State.Mover(group.Id);
            var model = new FormationViewModel(sim, local, new Pictures(), Room);
            var (view, root) = Host("Formation.xaml", model, 840, 594);
            model.Refresh();
            var plot = (Canvas)root.FindName("Plot");
            new FormationPlot(plot, model);
            double time = 0;
            Layout.Settle(view, root, ref time);
            Point center = plot.TranslatePoint(new Point(200, 200), root);
            int x = (int)Math.Round(center.X), y = (int)Math.Round(center.Y);
            double scale = 182 / model.Scale;
            int start = (int)Math.Round(center.Y - 2 * scale);
            view.MouseMove(x, start);
            view.MouseButtonDown(x, start, MouseButton.Left);
            view.MouseMove(x + 1, start + 1);
            view.MouseButtonUp(x + 1, start + 1, MouseButton.Left);
            view.Update(time += 0.1);
            Assert.True(sent == null, "minor pointer drift sends no station command");
            view.MouseMove(x, start);
            view.MouseButtonDown(x, start, MouseButton.Left);
            view.MouseMove((int)Math.Round(center.X + scale), y);
            view.Update(time += 0.1);

            var escort = Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1);
            Assert.True(Math.Abs(Canvas.GetLeft(escort) + 8 - (200 + scale)) < 2, "the escort is being dragged");

            if (loseCapture) plot.ReleaseMouseCapture();
            view.MouseButtonUp((int)Math.Round(center.X + scale), y, MouseButton.Left);
            if (!loseCapture)
            {
                Assert.True(sent?.Action == "station", "submitted station");
                group.Rules = group.Rules == Rules.EngageAll ? Rules.AvoidContact : Rules.EngageAll;
                var reply = link.Handle(sent, "Map");
                Assert.True(reply.Error != null, "a concurrent order rejects the station");
                seat.Pending.Receive(reply);
                Sync();
                seat.Pending.Tick(seat.Frame, 0, seat.PresentedSync, _ => { });
            }
            else Assert.True(sent == null, "a lost drag cannot submit an order");
            model.Refresh();
            Layout.Settle(view, root, ref time);
            escort = Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1);
            var station = Formations.StationOf(local, 1);
            Assert.True(Math.Abs(Canvas.GetLeft(escort) + 8 - (200 + station.Right * scale)) < 2 &&
                Math.Abs(Canvas.GetTop(escort) + 8 - (200 - station.Ahead * scale)) < 2,
                "plot agrees with the confirmed station");
        }
    }

    public static void MultiplayerPanelCannotMoveTheEscortBelowItsCloseButton()
    {
        var host = NewSim();
        var group = Sailing(host, null, 4);
        var pair = new SharedMapFixture(host, NewSim());
        var local = (TaskForce)pair.Guest.State.Mover(group.Id);
        var model = new FormationViewModel(pair.Guest, local, new Pictures(), Room);
        var (view, root) = Host("Formation.xaml", model, 840, 594);
        model.Refresh();
        var plot = (Canvas)root.FindName("Plot");
        bool covered = false;
        int generation = 0;
        new FormationPlot(plot, model, () => (covered, generation));
        double time = 0;
        Layout.Settle(view, root, ref time);
        Point center = plot.TranslatePoint(new Point(200, 200), root);
        int x = (int)Math.Round(center.X), y = (int)Math.Round(center.Y);
        int start = (int)Math.Round(center.Y - 364 / model.Scale);
        foreach (string action in new[] { "covered", "release", "open", "ordinary" })
        {
            covered = action == "covered";
            view.MouseMove(x, start);
            view.MouseButtonDown(x, start, MouseButton.Left);
            view.MouseMove(x + 50, y);
            view.Update(time += 0.1);
            covered = action == "release";
            if (action == "open") generation++;
            view.MouseButtonUp(x + 50, y, MouseButton.Left);
            Layout.Settle(view, root, ref time);
            Assert.True(pair.Sent.Count == (action == "ordinary" ? 1 : 0), "a drag crossing the overlay cannot submit: " + action);
        }
    }

    public static void MultiplayerStationDragsRespectChangesBeforeThePlotRedraws()
    {
        foreach (bool onGuest in new[] { false, true })
        {
            var host = NewSim();
            var group = Sailing(host, null, 4);
            GuestProjection.UseDirectCommand(host);
            var link = new CampaignLink(host, () => 0);
            var guest = NewSim();
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            var projection = new GuestProjection();
            var updates = new MapUpdates();
            int sent = 0;
            guest.SubmitOrder = _ => sent++;
            void Sync()
            {
                Assert.True(seat.Apply(updates.Publish(link.Capture("Map", true, 0))), "host picture");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
            }
            Sync();
            var sim = onGuest ? guest : host;
            var local = (TaskForce)sim.State.Mover(group.Id);
            var model = new FormationViewModel(sim, local, new Pictures(), Room, () => onGuest ? null : link);
            var (view, root) = Host("Formation.xaml", model, 840, 594);
            model.Refresh();
            var plot = (Canvas)root.FindName("Plot");
            new FormationPlot(plot, model);
            double time = 0;
            Layout.Settle(view, root, ref time);
            Point center = plot.TranslatePoint(new Point(200, 200), root);
            int x = (int)Math.Round(center.X), y = (int)Math.Round(center.Y);
            double scale = 182 / model.Scale;
            int start = (int)Math.Round(center.Y - 2 * scale);
            view.MouseMove(x, start);
            view.MouseButtonDown(x, start, MouseButton.Left);
            view.MouseMove((int)Math.Round(center.X + scale), y);
            view.Update(time += 0.1);

            var escort = Layout.Descendants(plot).OfType<Noesis.Path>().ElementAt(1);
            Assert.True(Math.Abs(Canvas.GetLeft(escort) + 8 - (200 + scale)) < 2, "the escort is being dragged");

            // The other commander changes this escort between panel ticks.
            host.Orders.SetStation(group, group.Ships[1], new Station { Right = -1, Ahead = -2 });
            Sync();
            view.MouseButtonUp((int)Math.Round(center.X + scale), y, MouseButton.Left);
            view.Update(time += 0.1);
            var actual = Formations.StationOf(local, 1);
            Assert.True(sent == 0 && actual.Right == -1 && actual.Ahead == -2,
                "the older drag cannot overwrite the confirmed station on either seat");
        }
    }

    // What the older checks read in the source.
    public static void ThePlotHasNoColourOfItsOwn()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false).Cast<System.Reflection.AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string plot = System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "src", "UI", "Formation", "FormationPlot.cs"));
        Assert.True(!plot.Contains("Color.FromArgb"), "the shared brushes on the plot");
        foreach (string file in new[] { "FormationViewModel.cs", "FormationPlot.cs" })
            Assert.True(!System.IO.File.ReadAllText(System.IO.Path.Combine(repo, "src", "UI", "Formation", file)).Contains("FontSize = 10"), $"{file}: no 10 px");
    }
}
