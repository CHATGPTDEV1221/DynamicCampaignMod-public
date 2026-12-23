using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.8, the rule for every Q item) The real ADMIRALTY window's view model over the real East Asia 1985 campaign (the
// game's unit data, its 1985 snapshot), in Theatre Commander and in Career (his post a sector: the rest outside his command). Live data: offers
// of several kinds (an operation, a barrier with its threat, a convoy to cover with no area of its own), orders under way (one behind time) and
// recent ones (done, failed), the command tree with its fleets, sectors, task forces and bases, a vacancy with its three candidates, a reserve
// and a lost commander. Opened, refreshed tick after tick; every tab, switch, sort and filter, every button through its command (accept,
// decline, show; the presets, the view switch, Fit, the organigram's click, drag and drop, fold; control, stance, priorities, Call me for, the
// escort cap, let the commander set it, assign to sector, relieve twice; appoint, the trait to assign, show his command); inputs changed with
// the clock held (an offer arriving, accepted, lapsing; a phase advancing; a stance, a priority, a control changed; a commander appointed,
// relieved, lost) and the texts follow, each asserted as expected; the countdowns on a new clock minute only; idle ticks rebuild nothing and
// allocate nothing; closed while the campaign runs on, reopened; no exception and nothing logged (Noesis's own log too). The window parsed and
// laid out by the game's Noesis on every tab (and the list view) at its real bounds (1100 x 560, 1824 x 900); every binding of its XAML a
// public member of its model, each element read against its own data context.
internal static class AdmiraltyViewModelTests
{
    private sealed class Pictures : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups, Charts;
        public readonly List<string> Alerts = new List<string>();

        public ImageSource Portrait(string file)
        {
            Lookups++;
            return file == null ? null : _image;
        }

        public ImageSource PlayerPortrait(CampaignState state) => PlayerHasOne ? _image : null;
        public bool PlayerHasOne;

        public ImageSource Insignia(string path)
        {
            Lookups++;
            return path == null ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null ? null : _image;
        }

        public ImageSource Chart(byte[] mask, int width, int height)
        {
            Charts++;
            Assert.True(mask.Length == width * height && mask.Any(k => k == StartMap.Land || k == StartMap.Coast) && mask.Any(k => k == StartMap.Sea), "(the chart's mask: sea and land)");
            return _image;
        }

        public void Alert(string message) => Alerts.Add(message);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(bool career = false)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        if (career)
            sim.State.Mode = CampaignMode.Career;
        return sim;
    }

    public static void MultiplayerOppositeAnswersShowTheSameOrdersOnBothPanels()
    {
        foreach (bool guestFirst in new[] { true, false })
        foreach (bool guestAccepts in new[] { true, false })
        {
            var host = NewSim();
            var guest = NewSim();
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            var offer = Order(host, OrderKind.Barrier, "Guard the strait", OrderStatus.Offered, 1, At(host.State, "Sasebo"), 40);
            var link = new CampaignLink(host);
            var seat = guest.RemoteSeat = new MapClient();
            guest.GuestView = true;
            var projection = new GuestProjection();
            var publisher = new MapUpdates();
            void Receive()
            {
                Assert.True(seat.Apply(publisher.Publish(link.Capture("Map", true, 0))), "authoritative picture");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
            }
            Receive();
            var home = new AdmiraltyViewModel(host, new Pictures(), t => { }, g => { });
            var away = new AdmiraltyViewModel(guest, new Pictures(), t => { }, g => { });
            home.Refresh();
            away.Refresh();
            MapRequest pending = null;
            guest.SubmitOrder = request =>
            {
                Assert.True(seat.Pending.Track(request, 0), "one pending answer");
                pending = request;
            };
            (guestAccepts ? away.Brief.AcceptCommand : away.Brief.DeclineCommand).Execute(null);
            Assert.True(pending != null && away.Offers.Count == 1, "submission does not remove the offer");
            var opposite = guestAccepts ? home.Brief.DeclineCommand : home.Brief.AcceptCommand;
            if (!guestFirst) opposite.Execute(null);
            var reply = link.Handle(pending, "Map");
            if (guestFirst) opposite.Execute(null);
            Assert.True((reply.Error == null) == guestFirst, "only the first valid answer wins");
            bool refresh = seat.Pending.Receive(reply);
            Assert.True(refresh == !guestFirst, "only a late guest answer requires a new board");
            if (refresh) link.Refresh(publisher, seat.RequestRefresh().SyncId);
            Receive();
            seat.Pending.Tick(seat.Frame, 100, seat.PresentedSync, _ => { });
            Assert.True(!seat.Pending.Blocked(Decision.OfferKey("order", offer.Id)), "receipt reconciled");
            home.Refresh();
            away.Refresh();
            bool accepted = guestAccepts == guestFirst;
            Assert.True(offer.Status == (accepted ? OrderStatus.Active : OrderStatus.Declined) &&
                guest.State.AdmiraltyOrders.Single(o => o.Id == offer.Id).Status == offer.Status &&
                home.Offers.Count == 0 && away.Offers.Count == 0 &&
                home.UnderWay.Count == (accepted ? 1 : 0) && away.UnderWay.Count == home.UnderWay.Count &&
                home.Past.Count == away.Past.Count, "same offer, active orders and history on both seats");
        }
    }

    public static void MultiplayerGuestCanReadAndAnswerTheHostsOffer()
    {
        var host = NewSim();
        var area = At(host.State, "Sasebo");
        var offer = Order(host, OrderKind.Barrier, "Guard the strait", OrderStatus.Offered, 1, area, 40);
        var sim = NewSim();
        sim.GuestView = true;
        GuestProjection.UseDirectCommand(sim);
        GuestProjection.UseDirectCommand(host);
        var link = new CampaignLink(host);
        var map = new GuestProjection();
        sim.RemoteSeat = new MapClient();
        MapRequest request = null;
        sim.SubmitOrder = q => request = q;
        sim.RemoteSeat.Receive(link.Capture("Map", true, 0), true);
        map.Apply(sim, sim.RemoteSeat.Frame);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        model.Refresh();
        Assert.True(model.Offers.Single().Title == offer.Title && model.Brief.AnswerVisibility == Visibility.Visible &&
            model.PlanSwitch.Visibility == Visibility.Visible && model.Tabs.Items.All(tab => !tab.Hidden), "guest can read all tabs");
        model.Brief.AcceptCommand.Execute(null);
        Assert.True(sim.State.AdmiraltyOrders.Single().Status == OrderStatus.Offered && request != null, "guest waits for confirmation");
        Assert.True(link.Handle(request, "Map").Error == null && offer.Status == OrderStatus.Active, "host accepted the guest decision");
        map.Apply(sim, link.Capture("Map", true, 0));
        model.Refresh();
        var mark = DynamicCampaignMod.UI.Map.AdmiraltyMarks.Of(sim.Admiralty, 0, true).Areas.Single();
        Assert.True(model.Offers.Count == 0 && model.UnderWay.Single().Order == mark.Order &&
            mark.Order.Area.Lat == area.Lat && mark.Order.AreaNm == 40, "active order matches map");
    }

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    private static void Ticks(AdmiraltyViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(AdmiraltyViewModel model, Pictures pictures, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups, charts = pictures.Charts;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups && pictures.Charts == charts, $"{when}: idle ticks looked up {pictures.Lookups - lookups} pictures");
    }

    private static void Choose(AdmiraltyViewModel model, int tab)
    {
        model.Tabs.Items[tab].Command.Execute(null);
        Assert.True(model.Tabs.Items[tab].On, $"(tab {tab} chosen)");
    }

    // An order of ours made by hand (the Admiralty's own are made from what it learns: these are its fields as it fills them).
    private static AdmiraltyOrder Order(CampaignSim sim, OrderKind kind, string title, OrderStatus status, double hoursAgo, GeoPoint area = default, double areaNm = 0)
    {
        CampaignState state = sim.State;
        var order = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Kind = kind, Title = title, Briefing = $"{title}: the Admiralty's words.", Status = status,
            Offered = state.Now.AddHours(-hoursAgo), OfferLapses = state.Now.AddHours(12 - hoursAgo), DurationHours = 72, RewardPoints = 60, RewardRenown = 14, PenaltyRenown = 6,
            Area = area, AreaNm = areaNm, Required = 24,
        };
        state.AdmiraltyOrders.Add(order);
        return order;
    }

    private static GeoPoint At(CampaignState state, string baseName)
    {
        BaseDefinition b = state.Definition.bases.First(x => x.name == baseName);
        return new GeoPoint(b.lat, b.lon);
    }

    private static int CountOf(CampaignState state, CommandLevel level, bool automatic)
    {
        CommandTree tree = state.Command;
        return tree.Nodes.Count(n => n.Level == level && tree.Automatic(n) == automatic
                                     && (level == CommandLevel.TaskForce ? state.TaskForces.Any(t => t.Id == n.MoverId) : !n.Lost));
    }

    private static OrgBox BoxOf(AdmiraltyViewModel model, int nodeId) => model.OrgBoxes.Single(b => b.NodeId == nodeId);

    // A click on a box's header, as the mouse's (OrganigramPan: the organigram's own units).
    private static void ClickBox(AdmiraltyViewModel model, int nodeId)
    {
        OrgBox box = BoxOf(model, nodeId);
        model.OrgClick(box.Place.Left + 30, box.Place.Top + 10);
    }

    // ---- Theatre Commander ----

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        // ((Rework G8) No SEAL insertion on offer: the counts below are the offers this test makes.)
        state.Seal.NextOffer = state.Now.AddDays(60);
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        // Offers of several kinds, orders under way and ended.
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(us);
        Assert.True(operation != null && operation.Status == OrderStatus.Offered, "(an operation offered)");
        operation.Offered = state.Now.AddHours(-1);
        AdmiraltyOrder barrier = Order(sim, OrderKind.Barrier, "Hold the Tsushima Strait", OrderStatus.Offered, 3, At(state, "Sasebo"), 40);
        barrier.ThreatArea = new GeoPoint(barrier.Area.Lat + 0.6, barrier.Area.Lon + 0.4);
        barrier.ThreatNm = 30;
        barrier.IntelSource = "SOSUS";
        AdmiraltyOrder convoy = Order(sim, OrderKind.CoverConvoy, "Cover the Sasebo convoy", OrderStatus.Offered, 2);
        convoy.DurationHours = 36;
        AdmiraltyOrder blockade = Order(sim, OrderKind.Blockade, "Blockade Wonsan", OrderStatus.Active, 20, At(state, "Sasebo"), 30);
        blockade.Issued = state.Now.AddHours(-10);
        blockade.Deadline = state.Now.AddHours(10);
        blockade.Progress = 6;
        blockade.BaseId = state.Definition.bases.First(b => b.side != us).id;
        AdmiraltyOrder done = Order(sim, OrderKind.Intercept, "Clear the Korea Strait", OrderStatus.Completed, 50);
        AdmiraltyOrder failed = Order(sim, OrderKind.Shadow, "Shadow the Kirov group", OrderStatus.Failed, 40);
        var pictures = new Pictures();
        var shown = new List<string>();
        var model = new AdmiraltyViewModel(sim, pictures, t => shown.Add($"tf {t.Name}"), p => shown.Add($"at {p.Lat:0.0},{p.Lon:0.0}"));
        Ticks(model, 3);

        // --- The header and the tabs ---------------------------------------------------------------------------------------------------------
        PanelHeader header = model.Header;
        string command = state.Definition.Side(us).command;
        Assert.True(header.Title == "Admiralty" && header.Context == $"Orders from {command} · 3 offers waiting, 1 under way", $"the header: {header.Context}");
        Assert.True(header[0].Key == "OFFERS" && header[0].Value == "3" && header[0].Sub == "oldest 3 h ago", $"OFFERS: {header[0].Value} {header[0].Sub}");
        Assert.True(header[1].Key == "UNDER WAY" && header[1].Value == "1" && header[1].Sub == "1 behind time" && header[1].Warn, $"UNDER WAY: {header[1].Value} {header[1].Sub}");
        Assert.True(header[2].Key == "DONE" && header[2].Value == "1 of 2" && header[2].Sub == "this war", $"DONE: {header[2].Value}");
        Assert.True(header[3].Key == "RENOWN" && header[3].Value == "+14" && header[3].Sub == "earned from orders" && header[4].Key == "", $"RENOWN: {header[3].Value}");
        Assert.True(model.OrdersTab.Count == "3 offers" && model.CommandTab.Count == $"0 of {CountOf(state, CommandLevel.TaskForce, false) + CountOf(state, CommandLevel.Base, false)} delegated"
                    && model.CommandersTab.Count == "", $"the tabs' counts: {model.OrdersTab.Count} / {model.CommandTab.Count} / {model.CommandersTab.Count}");

        // --- The offers, the orders under way, the recent ones -------------------------------------------------------------------------------
        Assert.True(model.Offers.Count == 3 && model.Offers[0].Operation == operation && model.Offers[0].Tag == "OPERATION" && model.Offers[0].Title == $"Operation {operation.Name}"
                    // ((1.0.5, B6) A landing on a lost base of ours reads "Retake <base>" for its kind.)
                    && model.Offers[0].Situation == $"{AdmiraltyList.PhaseCount(operation.Phases.Count)} · {sim.Admiralty.RetakeName(operation) ?? OrderBriefing.TemplateName(operation.Template)}{(operation.Warning != null ? " · staff warning" : "")}",
                    $"the operation first: {model.Offers[0].Title}: {model.Offers[0].Situation}");
        OrderCard barrierCard = model.Offers.Single(c => c.Order == barrier), convoyCard = model.Offers.Single(c => c.Order == convoy);
        Assert.True(barrierCard.Tag == "BARRIER" && barrierCard.Offered == $"offered {TimeText.At(barrier.Offered, state.Now)}" && barrierCard.Reward == "+14 renown · +60 pts"
                    && barrierCard.Chips.SequenceEqual(new[] { "Source: SOSUS", "Threat within 30 nm" })
                    && barrierCard.Situation == $"{AdmiraltyViewModel.Capital(sim.Battles.Where(barrier.Area))} · up to 3 days", $"the barrier's card: {barrierCard.Situation} {string.Join("|", barrierCard.Chips)}");
        Assert.True(convoyCard.Tag == "ESCORT" && convoyCard.Situation == "Up to 36 h" && convoyCard.Chips.Count == 0 && convoyCard.ChipsVisibility == Visibility.Collapsed, $"the convoy's card: {convoyCard.Situation}");
        Assert.True(model.UnderWay.Count == 1 && model.UnderWay[0].Order == blockade && model.UnderWay[0].Tag == "BLOCKADE"
                    && model.UnderWay[0].Deadline == "behind time · due in 10 h" && model.UnderWay[0].DeadlineBrush == AdmiraltyViewModel.WarnText
                    && model.UnderWay[0].Phase == sim.Admiralty.ProgressOf(blockade) && model.UnderWay[0].BarVisibility == Visibility.Visible
                    && Math.Abs(model.UnderWay[0].DoneWidth.Value - 0.25) < 0.001, $"under way: {model.UnderWay[0].Deadline} · {model.UnderWay[0].Phase}");
        // Its progress moving on with the clock held: the phase line and the bar follow.
        string before = model.UnderWay[0].Phase;
        blockade.Progress = 12;
        Ticks(model, 1);
        Assert.True(model.UnderWay[0].Phase == sim.Admiralty.ProgressOf(blockade) && model.UnderWay[0].Phase != before && Math.Abs(model.UnderWay[0].DoneWidth.Value - 0.5) < 0.001,
                    $"progress: {model.UnderWay[0].Phase}");
        blockade.Progress = 6;
        Ticks(model, 1);
        Assert.True(model.Past.Select(p => p.Tag).SequenceEqual(new[] { "FAILED", "DONE" }) && model.Past[1].When == TimeText.Day(done.Offered) && model.Past[0].Title == failed.Title,
                    $"recent: {string.Join(", ", model.Past.Select(p => p.Tag))}");

        // --- The selected offer: the first; its briefing and chart --------------------------------------------------------------------------
        Assert.True(model.Offers[0].Selected && model.Offers.Count(c => c.Selected) == 1 && model.Brief.Title == $"Operation {operation.Name}"
                    && model.Brief.PhasesVisibility == Visibility.Visible && model.Brief.Phases.Count == operation.Phases.Count && model.Brief.AnswerVisibility == Visibility.Visible,
                    $"the operation's briefing: {model.Brief.Title}");
        Assert.True(model.Brief.ChartVisibility == Visibility.Visible && pictures.Charts == 1 && model.Brief.Pins.Count > 0, $"its area on the chart ({pictures.Charts} charts, {model.Brief.Pins.Count} pins)");
        Idle(model, pictures, "the Orders tab");
        barrierCard.SelectCommand.Execute(null);
        Assert.True(barrierCard.Selected && !model.Offers[0].Selected && model.Brief.Title == barrier.Title && model.Brief.Kind == $"BARRIER · from {command} · source: SOSUS"
                    && model.Brief.Text == barrier.Briefing, $"the barrier selected: {model.Brief.Kind}");
        Assert.True(model.Brief.Facts.Select(f => $"{f.Label}={f.Value}").SequenceEqual(new[]
                    {
                        "DEADLINE=up to 3 days once accepted", "REWARD=+14 renown · +60 points", "IF FAILED=−6 renown",
                        $"OFFER OPEN UNTIL={TimeText.At(barrier.OfferLapses, state.Now)}", "IF DECLINED=no cost",
                    }), $"its facts: {string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}"))}");
        Assert.True(pictures.Charts == 2 && model.Brief.AreaVisibility == Visibility.Visible && model.Brief.ThreatVisibility == Visibility.Visible
                    && model.Brief.ThreatSize > model.Brief.AreaSize * 0.5 && model.Brief.PhasesVisibility == Visibility.Collapsed, "its chart: the area and the threat");
        convoyCard.SelectCommand.Execute(null);
        Assert.True(model.Brief.Title == convoy.Title && model.Brief.ChartVisibility == Visibility.Collapsed && model.Brief.NoChartVisibility == Visibility.Visible
                    && model.Brief.NoChart == "No area of its own: it goes with the convoy." && pictures.Charts == 2, "the convoy: no area of its own, no chart made");
        model.Brief.ShowCommand.Execute(null);
        Assert.True(model.Brief.ShowVisibility == Visibility.Collapsed && shown.Count == 0, "nothing to show for it");
        barrierCard.SelectCommand.Execute(null);
        model.Brief.ShowCommand.Execute(null);
        Assert.True(shown.Last() == $"at {barrier.Area.Lat:0.0},{barrier.Area.Lon:0.0}", $"Show: the map on its area ({shown.LastOrDefault()})");
        Idle(model, pictures, "the barrier selected");

        // --- Accepted, declined, lapsed, arrived (the clock held) -----------------------------------------------------------------------------
        model.Brief.AcceptCommand.Execute(null);
        Assert.True(barrier.Status == OrderStatus.Active && model.Offers.Count == 2 && model.UnderWay.Count == 2, "the barrier accepted: under way");
        OrderCard accepted = model.UnderWay.Single(c => c.Order == barrier);
        Assert.True(accepted.Selected && model.Brief.Title == barrier.Title && model.Brief.AnswerVisibility == Visibility.Collapsed
                    && accepted.Deadline == $"deadline {TimeText.At(barrier.Deadline, state.Now)}" && accepted.DeadlineBrush == AdmiraltyViewModel.HeadInk
                    && accepted.Phase == sim.Admiralty.ProgressOf(barrier)
                    && model.Brief.Facts[0].Value == $"{TimeText.At(barrier.Deadline, state.Now)} · {AdmiraltyList.Left(AdmiraltyList.HoursLeft(barrier, state.Now))}",
                    $"under way, still selected: {accepted.Deadline} / {model.Brief.Facts[0].Value}");
        Assert.True(header.Context == $"Orders from {command} · 2 offers waiting, 2 under way" && header[1].Value == "2" && header[0].Value == "2" && header[0].Sub == "oldest 2 h ago"
                    && model.OrdersTab.Count == "2 offers", $"the header follows: {header.Context}");
        convoyCard.SelectCommand.Execute(null);
        model.Brief.DeclineCommand.Execute(null);
        Assert.True(convoy.Status == OrderStatus.Declined && model.Offers.Count == 1 && model.Past[0].Order == convoy && model.Past[0].Tag == "DECLINED"
                    && model.Offers[0].Selected && model.Brief.Title == $"Operation {operation.Name}", "the convoy declined: recent; the next offer selected");
        AdmiraltyOrder lapsing = Order(sim, OrderKind.HuntSubmarine, "Hunt the Kilo off Okinawa", OrderStatus.Offered, 0, At(state, "Sasebo"), 60);
        Ticks(model, 1);
        Assert.True(model.Offers.Count == 2 && model.Offers[1].Order == lapsing && model.Offers[1].Tag == "SUB HUNT" && header[0].Value == "2" && header[0].Sub == "oldest 1 h ago"
                    && model.OrdersTab.Count == "2 offers", $"an offer arriving: {header[0].Sub}");
        lapsing.Status = OrderStatus.Lapsed;
        Ticks(model, 1);
        Assert.True(model.Offers.Count == 1 && model.Past[0].Order == lapsing && model.Past[0].Tag == "LAPSED" && header[0].Value == "1", "it lapses: recent");
        Idle(model, pictures, "after the answers");

        // --- The operation accepted, a phase advancing --------------------------------------------------------------------------------------
        model.Offers[0].SelectCommand.Execute(null);
        model.Brief.AcceptCommand.Execute(null);
        Assert.True(operation.Status == OrderStatus.Active && model.Offers.Count == 0 && model.NoOffersVisibility == Visibility.Visible
                    && model.NoOffers.StartsWith("No offers now. The next operation not before "), $"the operation accepted: {model.NoOffers}");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        OrderCard opRow = model.UnderWay.Single(c => c.Operation == operation);
        Assert.True(opRow.Phase == $"Phase 1 of {phases.Count} · {sim.Admiralty.ProgressOf(phases[0])}" && opRow.Tag == AdmiraltyList.KindTag(phases[0].Kind), $"its first phase: {opRow.Phase}");
        phases[0].Status = OrderStatus.Completed;
        phases[1].Status = OrderStatus.Active;
        phases[1].Issued = state.Now;
        phases[1].Deadline = state.Now.AddHours(5);
        // (Nearly done: tight, not behind.)
        phases[1].Progress = Math.Max(0, phases[1].Required - 1);
        Ticks(model, 1);
        opRow = model.UnderWay.Single(c => c.Operation == operation);
        Assert.True(opRow.Phase == $"Phase 2 of {phases.Count} · {sim.Admiralty.ProgressOf(phases[1])}" && opRow.Tag == AdmiraltyList.KindTag(phases[1].Kind)
                    && opRow.Deadline == "deadline in 5 h" && opRow.DeadlineBrush == AdmiraltyViewModel.Strained, $"the next phase: {opRow.Phase} · {opRow.Deadline}");
        Assert.True(model.Brief.Phases[0].Brush == AdmiraltyViewModel.Good && model.Brief.Phases[1].Value.EndsWith($"due {TimeText.At(phases[1].Deadline, state.Now)}"),
                    $"the briefing's phases follow: {model.Brief.Phases[1].Value}");
        Assert.True(header[3].Value == $"+{14 + phases[0].RewardRenown}", $"its phase's renown: {header[3].Value}");
        Idle(model, pictures, "the operation under way");

        // --- Command (view 3) -------------------------------------------------------------------------------------------------------------
        Choose(model, 1);
        Ticks(model, 2);
        CommandTree tree = state.Command;
        Assert.True(header.Context == "Who commands what · drag a task force onto a sector to assign it", $"the Command tab's context: {header.Context}");
        void CommandHeader(string when)
        {
            int dg = CountOf(state, CommandLevel.TaskForce, false), db = CountOf(state, CommandLevel.Base, false), ag = CountOf(state, CommandLevel.TaskForce, true), ab = CountOf(state, CommandLevel.Base, true);
            Assert.True(header[0].Key == "DIRECT" && header[0].Value == $"{dg} TFs" && header[0].Sub == $"{db} bases" && header[1].Key == "DELEGATED" && header[1].Value == $"{ag} TFs"
                        && header[1].Sub == $"{ab} {(ab == 1 ? "base" : "bases")}" && model.CommandTab.Count == $"{ag + ab} of {dg + db + ag + ab} delegated",
                        $"{when}: DIRECT {header[0].Value} {header[0].Sub}, DELEGATED {header[1].Value} {header[1].Sub}, {model.CommandTab.Count}");
        }
        CommandHeader("all direct");
        Assert.True(header[2].Key == "POSTS" && header[2].Value == "all filled" && !header[2].Warn && header[3].Key == "", $"POSTS: {header[2].Value}");
        Organigram.Layout layout = Organigram.Build(state, tree, 1300);
        Assert.True(model.OrgBoxes.Count == layout.Boxes.Count && model.OrgLinks.Count == layout.Links.Count && model.OrgWidth == Math.Max(100, layout.Width), "the organigram's boxes and links");
        CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First();
        CommandNode sector = tree.SectorsOf(fleet).OrderBy(s => s.Id).First(s => layout.BoxOf(s.Id).Units.Count > 0);
        CommandNode other = tree.SectorsOf(fleet).OrderBy(s => s.Id).First(s => s != sector);
        CommanderPerson sectorChief = Commanders.PersonOf(state, sector);
        Assert.True(BoxOf(model, sector.Id).Title == Commanders.Title(state, sectorChief) && BoxOf(model, sector.Id).Post == sector.Commander
                    && BoxOf(model, sector.Id).StateWord == "DIRECT" && BoxOf(model, sector.Id).StateBrush == AdmiraltyViewModel.DotYou && BoxOf(model, sector.Id).SectorVisibility == Visibility.Visible
                    && BoxOf(model, sector.Id).Picture.PortraitVisibility == Visibility.Visible && BoxOf(model, sector.Id).Lines.All(l => !string.IsNullOrEmpty(l.Doing) && l.Mark != AdmiraltyViewModel.Chosen)
                    && BoxOf(model, tree.Root.Id).Title == PlayerCommander.Title(state) && BoxOf(model, tree.Root.Id).StateWord == "YOU" && BoxOf(model, tree.Root.Id).TheatreVisibility == Visibility.Visible
                    && BoxOf(model, fleet.Id).FleetVisibility == Visibility.Visible && BoxOf(model, fleet.Id).Band.Length > 0 && BoxOf(model, fleet.Id).Summary.Contains("sectors"),
                    $"a sector's card: {BoxOf(model, sector.Id).Title} · {BoxOf(model, sector.Id).StateWord}{BoxOf(model, sector.Id).StateTail}");
        Assert.True(model.Selected.Visibility == Visibility.Collapsed && model.NoSelectionVisibility == Visibility.Visible, "nothing selected yet");
        Idle(model, pictures, "the organigram");
        ClickBox(model, sector.Id);
        CommandDetail d = model.Selected;
        Assert.True(d.Visibility == Visibility.Visible && d.Label == "SECTOR COMMANDER" && d.Name == Commanders.Title(state, sectorChief)
                    && d.PostLine == $"{sector.Commander} · since {TimeText.At(sectorChief.Since)}" && d.Picture.Rank == Commanders.RankName(state, sectorChief)
                    && d.Picture.InsigniaVisibility == (sectorChief.Navy == "usn" || sectorChief.Navy == "ran" || sectorChief.Navy == "jmsdf" ? Visibility.Visible : Visibility.Collapsed)
                    && d.Picture.NoPhotoVisibility == Visibility.Collapsed && d.Picture.PortraitVisibility == Visibility.Visible && BoxOf(model, sector.Id).Border == AdmiraltyViewModel.Chosen,
                    $"the sector selected: {d.Name} · {d.PostLine} · {d.Picture.Rank}");
        // (What it holds under it: its task forces with their profiles, then its bases; whom it reports to.)
        Organigram.Box held = layout.BoxOf(sector.Id);
        Assert.True(d.UnderVisibility == Visibility.Visible && d.Under.Count == held.Units.Count + held.Bases && d.Under.Take(held.Units.Count).All(r => r.ProfileVisibility == Visibility.Visible)
                    && d.Under.Skip(held.Units.Count).All(r => r.BaseVisibility == Visibility.Visible) && d.UnderCount.StartsWith($"{held.Units.Count} task force") && d.ReportsTo.StartsWith("Reports to"),
                    $"under it: {d.UnderCount} · {d.ReportsTo}");

        // (A post the player holds: his own picture, NO PHOTO only when he has none, no rank in place of a person's.)
        var own = new CommanderPicture();
        pictures.PlayerHasOne = true;
        own.ShowPlayer(state, pictures);
        Assert.True(own.Portrait != null && own.PortraitVisibility == Visibility.Visible && own.NoPhotoVisibility == Visibility.Collapsed && own.Rank == "", "the player's post shows his picture");
        var none = new CommanderPicture();
        pictures.PlayerHasOne = false;
        none.ShowPlayer(state, pictures);
        Assert.True(none.Portrait == null && none.NoPhotoVisibility == Visibility.Visible, "no picture chosen: no photo");
        Assert.True(d.SteerVisibility == Visibility.Visible && d.SteerOpacity < 1 && d.Control[0].On && !d.Control[1].On && d.CapVisibility == Visibility.Visible
                    && d.Cap == $"{sector.EscortCap} points a day" && d.Stance.Single(s => s.On).Name == CommandRules.Describe(sector.Steering.Stance), "its steering, dimmed under direct control");
        Idle(model, pictures, "a sector selected");
        // Delegated: the sector's commander runs it (its task forces too, theirs inherited); the header follows.
        d.Control[1].Command.Execute(null);
        NothingLogged("delegated");
        Assert.True(tree.Automatic(sector) && d.Control[1].On && d.SteerOpacity == 1 && BoxOf(model, sector.Id).StateWord == "DELEGATED"
                    && BoxOf(model, sector.Id).StateTail == $" · {CommandRules.Describe(sector.Steering.Stance)}", $"delegated: {BoxOf(model, sector.Id).StateWord}{BoxOf(model, sector.Id).StateTail} (automatic {tree.Automatic(sector)}, on {d.Control[1].On}, opacity {d.SteerOpacity})");
        CommandHeader("the sector delegated");
        // What its commander does now, the clock held: the right column follows (the boxes don't show it).
        sector.Doing = "Hunting the Kilo off Tsushima";
        Ticks(model, 1);
        Assert.True(d.Doing == "Hunting the Kilo off Tsushima", $"doing now: {d.Doing}");
        // The player promoted (his renown): his "(you)" box at once.
        string you = BoxOf(model, tree.Root.Id).Title;
        state.Renown[us] = Shipyards.RanksOf(state, us).Last().renown;
        Ticks(model, 1);
        Assert.True(BoxOf(model, tree.Root.Id).Title == PlayerCommander.Title(state) && BoxOf(model, tree.Root.Id).Title != you, $"promoted: {you} -> {BoxOf(model, tree.Root.Id).Title}");
        // Its stance set by the player: amber, "set by you", handed back.
        Stance was = sector.Steering.Stance;
        SwitchChoice attack = d.Stance.Single(s => s.Name == CommandRules.Describe(Stance.Attack));
        attack.Command.Execute(null);
        Assert.True(sector.Steering.Stance == Stance.Attack && attack.On && d.StanceOwner == "set by you" && d.StanceLetVisibility == Visibility.Visible
                    && BoxOf(model, sector.Id).StateWord == "YOUR STANCE" && BoxOf(model, sector.Id).StateBrush == AdmiraltyViewModel.DotChanged && BoxOf(model, sector.Id).StateTail == $" · {CommandRules.Describe(Stance.Attack)}", $"the stance set: {d.StanceOwner} · {BoxOf(model, sector.Id).StateWord}");
        d.StanceLetCommand.Execute(null);
        Assert.True(!sector.Locked.Contains(CommandRules.StanceKey) && d.StanceLetVisibility == Visibility.Collapsed && BoxOf(model, sector.Id).StateWord == "DELEGATED",
                    $"handed back ({d.StanceOwner}, was {was})");
        // Priorities: the first down one place.
        string first = d.Priorities[0].Name, second = d.Priorities[1].Name;
        d.Priorities[0].DownCommand.Execute(null);
        Assert.True(d.Priorities[0].Name == second && d.Priorities[1].Name == first && CommandRules.Describe(sector.Steering.Priorities[1]) == first && d.PrioritiesOwner == "set by you"
                    && !d.Priorities[0].CanUp && d.Priorities[0].CanDown && !d.Priorities.Last().CanDown, $"a priority down: {string.Join(", ", d.Priorities.Select(p => p.Name))}");
        d.Priorities[1].UpCommand.Execute(null);
        Assert.True(d.Priorities[0].Name == first && d.PrioritiesLetVisibility == Visibility.Visible, "and up again");
        d.PrioritiesLetCommand.Execute(null);
        Assert.True(!sector.Locked.Contains(CommandRules.PrioritiesKey) && d.PrioritiesLetVisibility == Visibility.Collapsed && d.PrioritiesOwner != "set by you", $"the priorities handed back: {d.PrioritiesOwner}");
        d.CallMe.Single(c => c.Name == CommandRules.Describe(CallMe.Every)).Command.Execute(null);
        Assert.True(sector.Steering.CallMe == CallMe.Every && d.CallMe.Single(c => c.On).Name == CommandRules.Describe(CallMe.Every) && d.CallMeOwner == "set by you"
                    && d.CallMeLetVisibility == Visibility.Visible, "Call me for: every battle");
        d.CallMeLetCommand.Execute(null);
        Assert.True(!sector.Locked.Contains(CommandRules.CallMeKey) && d.CallMeLetVisibility == Visibility.Collapsed && d.CallMeOwner != "set by you", $"Call me for handed back: {d.CallMeOwner}");
        int cap = sector.EscortCap;
        d.CapUpCommand.Execute(null);
        Assert.True(sector.EscortCap == cap + CommandRules.EscortCapStep && d.Cap == $"{cap + CommandRules.EscortCapStep} points a day", $"the escort cap: {d.Cap}");
        d.CapDownCommand.Execute(null);
        Assert.True(sector.EscortCap == cap, "and down");
        Idle(model, pictures, "after the steering");
        // Show: the map on the sector's middle.
        d.ShowCommand.Execute(null);
        Assert.True(shown.Last().StartsWith("at "), $"Show: {shown.Last()}");
        // A fleet: its steering, its base.
        ClickBox(model, fleet.Id);
        Assert.True(d.Label == "FLEET COMMANDER" && d.ShowVisibility == Visibility.Collapsed && d.CapVisibility == Visibility.Collapsed
                    && d.FleetBaseVisibility == (SupplyChain.On(state, us) ? Visibility.Visible : Visibility.Collapsed), "a fleet selected: no Show, no escort cap");
        if (d.FleetBase.Count > 1)
        {
            SwitchChoice port = d.FleetBase.First(p => !p.On);
            port.Command.Execute(null);
            Assert.True(d.FleetBase.Single(p => p.On).Name == port.Name && d.FleetBaseOwner.StartsWith("set by you") && d.FleetBaseLetVisibility == Visibility.Visible, $"its base picked: {d.FleetBaseOwner}");
            Assert.True(BoxOf(model, fleet.Id).Band == port.Name, $"its card names the base picked: {BoxOf(model, fleet.Id).Band}");
            d.FleetBaseLetCommand.Execute(null);
            Assert.True(d.FleetBaseLetVisibility == Visibility.Collapsed, "handed back");
        }
        // A task force's line: its control and Assign to sector; dragged onto another sector.
        int groupId = layout.BoxOf(sector.Id).Units.First(id => tree.Node(id).Level == CommandLevel.TaskForce);
        CommandNode group = tree.Node(groupId);
        Organigram.Box sectorBox = model.OrgLayout.BoxOf(sector.Id);
        model.OrgClick(sectorBox.X + 30, sectorBox.LineTop(sectorBox.Units.IndexOf(groupId)) + 5);
        Assert.True(d.Label == "TASK FORCE COMMANDER" && d.SteerVisibility == Visibility.Collapsed && d.ReadStanceVisibility == Visibility.Visible
                    && d.ReadStance == $"{CommandRules.Describe(group.Steering.Stance)} · set in its MISSION panel" && d.AssignButtonVisibility == Visibility.Visible
                    && d.RelieveVisibility == Visibility.Visible && BoxOf(model, sector.Id).Lines.Single(l => l.NodeId == groupId).Fill != null, $"a task force selected: {d.ReadStance}");
        Assert.True(BoxOf(model, sector.Id).Lines.Single(l => l.NodeId == groupId).Tip.Contains("Drag it onto") && BoxOf(model, sector.Id).Tip.Contains("Drop a task force"), "its line and its card say it can be dragged");
        // ((Q1.8) The theatre's locked tips never stay on the next node's switch.)
        ClickBox(model, tree.Root.Id);
        Assert.True(d.Control[0].Tip == AdmiraltyViewModel.OwnTip && d.Control[1].Tip == AdmiraltyViewModel.OwnTip, $"the theatre: {d.Control[0].Tip}");
        model.OrgClick(sectorBox.X + 30, sectorBox.LineTop(sectorBox.Units.IndexOf(groupId)) + 5);
        Assert.True(d.Label == "TASK FORCE COMMANDER" && d.Control[0].Tip == AdmiraltyViewModel.DirectTip && d.Control[1].Tip == AdmiraltyViewModel.DelegatedTip, $"a task force again: {d.Control[0].Tip}");
        d.AssignCommand.Execute(null);
        Assert.True(d.AssignVisibility == Visibility.Visible && d.AssignOptions.Count == 1 + tree.Fleets.Sum(f => tree.SectorsOf(f).Count()) && d.AssignOptions.Single(o => o.On).Name == sector.Commander,
                    $"its sector choices ({d.AssignOptions.Count})");
        d.AssignOptions.Single(o => o.Name == other.Commander).Command.Execute(null);
        Assert.True(tree.Superior(group) == other && d.AssignVisibility == Visibility.Collapsed && model.OrgBoxes.Single(b => b.NodeId == other.Id).Lines.Any(l => l.NodeId == groupId),
                    "assigned to the other sector");
        Organigram.Box otherBox = model.OrgLayout.BoxOf(other.Id), backBox = model.OrgLayout.BoxOf(sector.Id);
        double gx = otherBox.X + 30, gy = otherBox.LineTop(otherBox.Units.IndexOf(groupId)) + 5;
        Assert.True(model.OrgDragFrom(gx, gy) == groupId && model.GhostText == $"{group.Commander}: drop it on a sector", $"dragged: {model.GhostText}");
        model.OrgDragOver(groupId, backBox.X + 30, backBox.Y + 10);
        // (The card under the mouse orange and named in the ghost; the others that could take it dashed, not its own;
        // its line dimmed.)
        CommandNode third = tree.Fleets.SelectMany(f => tree.SectorsOf(f)).First(s => s != sector && s != other);
        Assert.True(BoxOf(model, sector.Id).DropVisibility == Visibility.Visible && BoxOf(model, sector.Id).CanVisibility == Visibility.Collapsed
                    && BoxOf(model, other.Id).CanVisibility == Visibility.Collapsed && BoxOf(model, third.Id).CanVisibility == Visibility.Visible
                    && BoxOf(model, other.Id).Lines.Single(l => l.NodeId == groupId).Opacity < 1 && model.GhostText.StartsWith($"{group.Commander} joins ") && model.GhostText.EndsWith(sector.Commander),
                    $"the card it would go to lit: {model.GhostText}");
        model.OrgDragOver(groupId, otherBox.X + otherBox.Width + 3, otherBox.Y + 10);
        Assert.True(BoxOf(model, sector.Id).DropVisibility == Visibility.Collapsed && BoxOf(model, sector.Id).CanVisibility == Visibility.Visible && model.GhostText == $"{group.Commander}: drop it on a sector",
                    "moved off: dashed again");
        model.OrgDrop(groupId, backBox.X + 30, backBox.Y + 10);
        Assert.True(tree.Superior(group) == sector && BoxOf(model, sector.Id).Lines.Any(l => l.NodeId == groupId)
                    && model.OrgBoxes.All(b => b.CanVisibility == Visibility.Collapsed && b.DropVisibility == Visibility.Collapsed && b.Lines.All(l => l.Opacity == 1)), "dropped back onto its sector, the marks gone");
        // (A view too narrow for the narrowest columns: drawn smaller to fit; wide again: 100 %.)
        model.OrgViewWidth(250);
        Ticks(model, 1);
        Assert.True(model.OrgScale < 1 && Math.Abs(model.OrgWidth * model.OrgScale - 250) < 1 && Math.Abs(model.OrgShownHeight - model.OrgHeight * model.OrgScale) < 0.5, $"too narrow: drawn at {model.OrgScale:0.00}");
        model.OrgViewWidth(1300);
        Ticks(model, 1);
        Assert.True(model.OrgScale == 1 && model.OrgWidth == 1300, "wide enough: 100 %");
        Idle(model, pictures, "after the organigram's mouse");

        // The presets: Release everything (the tree's own settings made node by node: a second click), then All direct.
        model.Presets[3].Command.Execute(null);
        if (CommandPresets.Current(tree) != CommandPreset.ReleaseEverything)
        {
            Assert.True(model.Presets[3].Name == AdmiraltyViewModel.PresetConfirmText, $"armed: {model.Presets[3].Name}");
            model.Presets[3].Command.Execute(null);
        }
        Assert.True(CommandPresets.Current(tree) == CommandPreset.ReleaseEverything && model.Presets[3].On && model.Presets[3].Name == CommandPresets.Name(CommandPreset.ReleaseEverything),
                    "Release everything");
        CommandHeader("everything released");
        model.Presets[0].Command.Execute(null);
        if (CommandPresets.Current(tree) != CommandPreset.AllDirect)
            model.Presets[0].Command.Execute(null);
        Assert.True(CommandPresets.Current(tree) == CommandPreset.AllDirect && model.Presets[0].On, "All direct");
        CommandHeader("all direct again");

        // The list view: the tree's lines, a row selected, a fleet folded.
        model.Views[1].Command.Execute(null);
        Assert.True(model.ListVisibility == Visibility.Visible && model.OrganigramVisibility == Visibility.Collapsed && model.Views[1].On, "the list view");
        Assert.True(!header.Context.Contains("drag"), $"nothing drags in the list: {header.Context}");
        List<(CommandNode Node, int Depth)> lines = tree.Lines(state, new HashSet<int>());
        Assert.True(model.CommandRows.Select(r => r.NodeId).SequenceEqual(lines.Select(l => l.Node.Id)), $"its rows: {model.CommandRows.Count} of {lines.Count}");
        CommandRow row = model.CommandRows.First(r => r.NodeId == groupId);
        Assert.True(row.Name == group.Commander && row.Commander == Commanders.Title(state, Commanders.PersonOf(state, group)) && row.Control == "Direct control"
                    && row.Indent.Left == (float)(lines.First(l => l.Node.Id == groupId).Depth * CommandRules.IndentPx), $"a task force's row: {row.Commander} · {row.Control}");
        // (Still selected from the drop: a click closes it, a second opens it again.)
        Assert.True(row.Selected, "the task force dropped stays selected in the list");
        row.SelectCommand.Execute(null);
        Assert.True(!row.Selected && d.Visibility == Visibility.Collapsed && model.NoSelectionVisibility == Visibility.Visible, "clicked again: closed");
        row.SelectCommand.Execute(null);
        Assert.True(row.Selected && d.Visibility == Visibility.Visible && d.Name == row.Commander, "a row selected: its commander on the right");
        model.CommandRows.First(r => r.NodeId == fleet.Id).ExpandCommand.Execute(null);
        Assert.True(model.CommandRows.Count == tree.Lines(state, new HashSet<int> { fleet.Id }).Count, "a fleet folded");
        model.CommandRows.First(r => r.NodeId == fleet.Id).ExpandCommand.Execute(null);
        Idle(model, pictures, "the list view");
        model.Views[0].Command.Execute(null);
        Assert.True(model.OrganigramVisibility == Visibility.Visible && model.OrgBoxes.Count == layout.Boxes.Count, "back to the organigram");

        // Relieved (two clicks): the post vacant, its card red with Appoint; its countdown on a new clock minute.
        ClickBox(model, sector.Id);
        d.RelieveCommand.Execute(null);
        Assert.True(d.RelieveText == CommandDetail.ConfirmText && Commanders.PersonOf(state, sector) == sectorChief, "Relieve armed");
        d.RelieveCommand.Execute(null);
        Assert.True(Commanders.PersonOf(state, sector) == null && sectorChief.Status == CommanderStatus.Reserve, "relieved: to the reserve");
        Assert.True(BoxOf(model, sector.Id).StateWord == "VACANT" && BoxOf(model, sector.Id).StateBrush == AdmiraltyViewModel.DotVacant && BoxOf(model, sector.Id).Title == "No commander · new CO in 60 min"
                    && BoxOf(model, sector.Id).AppointVisibility == Visibility.Visible && BoxOf(model, sector.Id).BasesVisibility == Visibility.Collapsed && BoxOf(model, sector.Id).Picture.NoPhotoVisibility == Visibility.Visible
                    && d.Name == "Vacant" && d.VacantVisibility == Visibility.Visible && d.RelieveVisibility == Visibility.Collapsed, $"the vacancy: {BoxOf(model, sector.Id).Title}");
        Assert.True(header[2].Value == "1 vacant" && header[2].Sub == "new CO in 60 min" && header[2].Warn && model.CommandersTab.Count == "1 post to fill", $"POSTS: {header[2].Sub}");
        Idle(model, pictures, "a vacancy");
        Run(sim, 12);
        Ticks(model, 1);
        Assert.True(header[2].Sub == "new CO in 48 min" && BoxOf(model, sector.Id).Title == "No commander · new CO in 48 min", $"its countdown: {BoxOf(model, sector.Id).Title}");
        BoxOf(model, sector.Id).AppointCommand.Execute(null);
        Assert.True(model.CommandersTab.On, "Appoint: the Commanders tab");

        // --- Commanders (view 4) ----------------------------------------------------------------------------------------------------------
        Ticks(model, 1);
        CommanderStaff staff = tree.Staff;
        Assert.True(header.Context == $"Our commanders · {staff.People.Count(p => p.Status == CommanderStatus.Active)} at their posts, {staff.Reserve.Count()} in reserve, 0 lost"
                    && header[0].Key == "AT POSTS" && header[1].Key == "RESERVE" && header[1].Value == "1" && header[2].Key == "LOST" && header[2].Value == "0" && header[2].Sub == "none",
                    $"the Commanders tab's header: {header.Context}");
        Assert.True(model.Vacancies.Count == 1 && model.Vacancies[0].Title == $"Post to fill: {sector.Commander}" && model.Vacancies[0].Candidates.Count == 3
                    && model.Vacancies[0].Countdown == "the first takes over in 48 min", $"the post to fill: {model.Vacancies[0].Countdown}");
        CandidateCard pick = model.Vacancies[0].Candidates[1];
        Assert.True(pick.Title == Commanders.Title(state, staff.Person(pick.PersonId)) && pick.Record == AdmiraltyList.ShortRecord(staff.Person(pick.PersonId)), $"a candidate: {pick.Title} · {pick.Record}");
        Idle(model, pictures, "the Commanders tab");
        Run(sim, 1);
        Ticks(model, 1);
        Assert.True(model.Vacancies[0].Countdown == $"the first takes over in {AdmiraltyViewModel.TakeoverMinutes(state, staff.ReplacementFor(sector.Id))} min", "on a new minute");
        pick.AppointCommand.Execute(null);
        Assert.True(Commanders.PersonOf(state, sector)?.Id == pick.PersonId && model.Vacancies.Count == 0 && model.VacantVisibility == Visibility.Collapsed && model.CommandersTab.Count == "",
                    "appointed: the post filled");
        // The roster: every commander; sorted by each head both ways; filtered.
        List<CommanderView.RosterLine> roster = CommanderView.Roster(state);
        Assert.True(model.RosterRows.Select(r => r.PersonId).SequenceEqual(roster.Select(l => l.PersonId)) && model.RosterRows[0].Selected && model.Person.Visibility == Visibility.Visible,
                    $"the roster by post, the first selected ({model.RosterRows.Count})");
        foreach ((System.Windows.Input.ICommand sort, CommanderView.RosterSort by, Func<string> tag) in new (System.Windows.Input.ICommand, CommanderView.RosterSort, Func<string>)[]
                 {
                     (model.NameSortCommand, CommanderView.RosterSort.Name, () => model.NameTag), (model.RankSortCommand, CommanderView.RosterSort.Rank, () => model.RankTag),
                     (model.RecordSortCommand, CommanderView.RosterSort.Grade, () => model.RecordTag), (model.NavySortCommand, CommanderView.RosterSort.Navy, () => model.NavyTag), (model.StatusSortCommand, CommanderView.RosterSort.Status, () => model.StatusTag),
                     (model.PostSortCommand, CommanderView.RosterSort.Post, () => model.PostTag),
                 })
            foreach (bool descending in new[] { false, true })
            {
                sort.Execute(null);
                var expected = CommanderView.Query(CommanderView.Roster(state), new CommanderView.RosterFilter { Sort = by, Descending = descending });
                Assert.True(model.RosterRows.Select(r => r.PersonId).SequenceEqual(expected.Select(l => l.PersonId)) && tag() == (descending ? "down" : "up"), $"sorted by {by}{(descending ? ", down" : "")}");
            }
        model.PostSortCommand.Execute(null);
        RosterRow reserveRow = model.RosterRows.Single(r => r.PersonId == sectorChief.Id);
        Assert.True(reserveRow.Status == "reserve" && reserveRow.Post == sector.Commander && reserveRow.NavyName == Commanders.NavyOf(state, sectorChief).name && reserveRow.FlagVisibility == Visibility.Visible && reserveRow.Record == $"{Commanders.Grade(sectorChief.Xp)} · {AdmiraltyList.ShortRecord(sectorChief)}", $"the reserve's row: {reserveRow.Post}");
        model.RosterFilters[2].Command.Execute(null);
        Assert.True(model.RosterRows.Count == staff.Reserve.Count() && model.RosterFilters[2].On && !model.RosterFilters[0].On, "Reserve only");
        model.RosterFilters[3].Command.Execute(null);
        Assert.True(model.RosterRows.Count == 0 && model.RosterEmptyVisibility == Visibility.Visible, "Lost: none yet");
        // A commander lost with his flagship (the clock held): LOST, the vacancy.
        CommandNode lostPost = tree.Node(groupId);
        CommanderPerson lostOne = Commanders.PersonOf(state, lostPost);
        Commanders.Lose(state, lostPost, "USS Reeves");
        Ticks(model, 1);
        Assert.True(model.RosterRows.Count == 1 && model.RosterRows[0].PersonId == lostOne.Id && model.RosterRows[0].Status == "lost" && model.RosterRows[0].Post == lostPost.Commander && model.RosterRows[0].Opacity < 1
                    && header[2].Value == "1" && header[2].Sub == $"{Commanders.Title(state, lostOne)}, {TimeText.Day(state.Now)}" && model.Vacancies.Count == 1, $"lost: {header[2].Sub}");
        // (The navy and grade switches.)
        Assert.True(model.RosterNavies[0].Name == "All" && model.RosterNavies[0].On && model.RosterNavies.Skip(1).Select(n => n.Name).OrderBy(n => n)
                        .SequenceEqual(staff.People.Select(x => x.Navy).Distinct().Select(n => n.ToUpperInvariant()).OrderBy(n => n))
                    && model.RosterGrades.Select(g => g.Name).SequenceEqual(new[] { "All" }.Concat(CommanderView.Grades)), $"the navy and grade switches: {string.Join(", ", model.RosterNavies.Select(n => n.Name))}");
        model.RosterFilters[0].Command.Execute(null);
        SwitchChoice jmsdf = model.RosterNavies.Single(n => n.Name == "JMSDF");
        jmsdf.Command.Execute(null);
        Assert.True(jmsdf.On && !model.RosterNavies[0].On && model.RosterRows.Count == CommanderView.Roster(state).Count(l => l.Navy == "jmsdf") && model.RosterRows.Count > 0
                    && model.RosterRows.All(r => r.NavyName == Commanders.Book(state).Navy("jmsdf").name), $"the JMSDF only ({model.RosterRows.Count})");
        model.RosterNavies[0].Command.Execute(null);
        model.RosterGrades[1].Command.Execute(null);
        Assert.True(model.RosterGrades[1].On && model.RosterRows.Count == CommanderView.Roster(state).Count(l => l.Grade == "Green"), $"Green only ({model.RosterRows.Count})");
        model.RosterGrades[0].Command.Execute(null);
        Assert.True(model.RosterRows.Count == CommanderView.Roster(state).Count, "every grade again");
        model.RosterFilters[1].Command.Execute(null);
        Assert.True(model.RosterRows.All(r => staff.Person(r.PersonId).Status == CommanderStatus.Active), "At posts only");
        model.RosterFilters[0].Command.Execute(null);
        Commanders.TestFillReserve(state, 2);
        Ticks(model, 1);
        Assert.True(header[1].Value == $"{staff.Reserve.Count()}" && model.RosterRows.Count == CommanderView.Roster(state).Count, $"the reserve filled: {header[1].Value}");
        // The record of one at his post: figures, traits, career; the trait to assign once a Veteran; Show his command; Relieve twice.
        CommanderPerson chief = Commanders.PersonOf(state, fleet);
        model.RosterRows.Single(r => r.PersonId == chief.Id).SelectCommand.Execute(null);
        PersonPanel p = model.Person;
        Assert.True(p.Name == Commanders.Title(state, chief) && p.RankLine == $"{Commanders.RankName(state, chief)}, {Commanders.NavyOf(state, chief).name} · {fleet.Commander}"
                    && p.Figures.Select(f => f.Key).SequenceEqual(new[] { "BATTLES", "SUNK", "DAYS IN POST" }) && p.Figures[0].Value == $"{chief.Battles}"
                    && p.Figures[2].Value == $"{AdmiraltyList.DaysInPost(chief, state.Now)}" && p.Traits.Count == chief.Traits.Count() && p.Career.Count == CommanderView.Career(state, chief).Count
                    && p.ShowVisibility == Visibility.Collapsed && p.RelieveVisibility == Visibility.Visible, $"a fleet's commander's record: {p.RankLine}");
        CommanderPerson captain = Commanders.PersonOf(state, tree.Node(layout.BoxOf(sector.Id).Units.First(id => tree.Node(id).Level == CommandLevel.TaskForce && id != groupId)));
        model.RosterRows.Single(r => r.PersonId == captain.Id).SelectCommand.Execute(null);
        p.ShowCommand.Execute(null);
        Assert.True(p.ShowVisibility == Visibility.Visible && shown.Last().StartsWith("tf "), $"Show his command: {shown.Last()}");
        captain.Xp = Commanders.VeteranAt;
        Ticks(model, 1);
        if (CommanderView.CardOfPerson(state, captain).AssignOpen)
        {
            Assert.True(p.AssignVisibility == Visibility.Visible && p.Assignable.Count > 0, "a Veteran: a trait to assign");
            string trait = p.Assignable[0].Key;
            p.Assignable[0].Command.Execute(null);
            Assert.True(captain.Assigned == trait && p.AssignVisibility == Visibility.Collapsed && p.Traits.Any(t => t.Key == trait), "assigned, once");
        }
        CommandNode captainPost = Commanders.NodeOf(state, captain);
        p.RelieveCommand.Execute(null);
        Assert.True(p.RelieveText == CommandDetail.ConfirmText && captain.Status == CommanderStatus.Active, "Relieve armed");
        p.RelieveCommand.Execute(null);
        Assert.True(captain.Status == CommanderStatus.Reserve && model.Vacancies.Any(v => v.NodeId == captainPost.Id) && model.RosterRows.Single(r => r.PersonId == captain.Id).Status == "reserve"
                    && p.Message.StartsWith("Relieved"), "relieved: a post to fill");
        Idle(model, pictures, "the record");

        // --- Closed while the campaign runs on, reopened ----------------------------------------------------------------------------------
        Run(sim, 90);
        Ticks(model, 2);
        Assert.True(model.Vacancies.Count == 0 && Commanders.PersonOf(state, captainPost) != null, "the hour gone: the first took over");
        Choose(model, 0);
        Ticks(model, 2);
        Idle(model, pictures, "reopened on Orders");
        Choose(model, 1);
        Idle(model, pictures, "reopened on Command");
        NothingLogged("the window's run");
    }

    // ---- Career: his post a sector, the rest outside his command ----

    public static void TheRealWindowRunsInCareerMode()
    {
        CampaignSim sim = NewSim(career: true);
        CampaignState state = sim.State;
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        CommandTree tree = state.Command;
        CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First();
        CommandNode post = tree.SectorsOf(fleet).OrderBy(s => s.Id).First();
        CommandNode outside = tree.SectorsOf(fleet).OrderBy(s => s.Id).Last();
        tree.PlayerNodeId = post.Id;
        var pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        Ticks(model, 2);
        // ((Rework G4) A sector's post: his orders from his fleet's commander, none yet.)
        Assert.True(model.Header.Context == $"Orders from {Career.SuperiorName(state)} · 0 offers waiting, 0 under way" && model.NoOffers == "No offers now: your superior's orders come as the situation calls for them."
                    && model.Brief.Visibility == Visibility.Collapsed, $"no offers yet in a career: {model.Header.Context} / {model.NoOffers}");
        Idle(model, pictures, "career Orders");
        Choose(model, 1);
        Ticks(model, 1);
        Assert.True(BoxOf(model, post.Id).Title == PlayerCommander.Title(state) && BoxOf(model, post.Id).StateWord == "YOU" && BoxOf(model, post.Id).StateBrush == AdmiraltyViewModel.DotYou, "his post: you");
        Assert.True(BoxOf(model, post.Id).BasesVisibility == (model.OrgLayout.BoxOf(post.Id).Bases > 0 ? Visibility.Visible : Visibility.Collapsed) && BoxOf(model, post.Id).AppointVisibility == Visibility.Collapsed, "his own sector's card: its bases counted, no Appoint");
        ClickBox(model, post.Id);
        CommandDetail d = model.Selected;
        Assert.True(d.Name == $"{PlayerCommander.Title(state)} (you)" && d.ControlNote == "Your command" && d.SteerVisibility == Visibility.Visible, $"his post selected: {d.ControlNote}");
        d.Control[1].Command.Execute(null);
        Assert.True(!tree.Automatic(post) || tree.PlayerNodeId == post.Id, "his post never released");
        ClickBox(model, outside.Id);
        Assert.True(d.ControlNote == "Outside your command" && d.SteerVisibility == Visibility.Collapsed && d.Control[1].On, $"outside his command: {d.ControlNote}");
        Stance before = outside.Steering.Stance;
        d.Control[0].Command.Execute(null);
        Assert.True(tree.Automatic(outside) && outside.Steering.Stance == before, "outside: not his to switch");
        // A task force inside his post: his to release; its Assign to sector as Career allows.
        CommandNode group = tree.Nodes.FirstOrDefault(n => n.Level == CommandLevel.TaskForce && n.ParentId == post.Id && state.TaskForces.Any(t => t.Id == n.MoverId));
        if (group != null)
        {
            Organigram.Box box = model.OrgLayout.BoxOf(post.Id);
            Assert.True(model.OrgDragFrom(box.X + 30, box.LineTop(box.Units.IndexOf(group.Id)) + 5) == 0, "a sector's post assigns nothing: its lines don't drag");
            Assert.True(!BoxOf(model, post.Id).Lines.Single(l => l.NodeId == group.Id).Tip.Contains("Drag it onto") && !BoxOf(model, post.Id).Tip.Contains("Drop a task force") && !model.Header.Context.Contains("drag"),
                        $"and no text invites it: {model.Header.Context}");
            model.OrgClick(box.X + 30, box.LineTop(box.Units.IndexOf(group.Id)) + 5);
            Assert.True(d.Label == "TASK FORCE COMMANDER" && d.ControlNote == "", "a task force of his");
            d.Control[1].Command.Execute(null);
            Assert.True(tree.Automatic(group) && d.Control[1].On, "released to its commander");
            d.Control[0].Command.Execute(null);
            Assert.True(!tree.Automatic(group), "and taken back");
            // (The organigram) At his fleet's post: Assign to sector offers its own sectors, no other fleet's, not the theatre above him.
            tree.PlayerNodeId = fleet.Id;
            Ticks(model, 1);
            d.AssignCommand.Execute(null);
            Assert.True(d.AssignOptions.Count == tree.SectorsOf(fleet).Count(), $"his fleet's sectors to choose from ({d.AssignOptions.Count})");
            d.AssignCommand.Execute(null);
            tree.PlayerNodeId = post.Id;
            Ticks(model, 1);
        }
        Choose(model, 2);
        Ticks(model, 1);
        Assert.True(model.RosterRows.Count == CommanderView.Roster(state).Count, "the roster");
        Idle(model, pictures, "career Commanders");
        NothingLogged("the career window's run");
    }

    // (The organigram) A task force's line says where it is sent: its mission turned on another base reads anew, with nothing else changed.
    public static void ATaskForcesLineFollowsItsMissionsTarget()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        Choose(model, 1);
        Ticks(model, 1);
        CommandTree tree = state.Command;
        model.Presets[0].Command.Execute(null);
        if (CommandPresets.Current(tree) != CommandPreset.AllDirect)
            model.Presets[0].Command.Execute(null);
        Ticks(model, 1);
        OrgLine line = model.OrgBoxes.SelectMany(b => b.Lines).First();
        TaskForce group = state.TaskForces.First(t => t.Id == tree.Node(line.NodeId).MoverId);
        BaseDefinition first = state.Definition.bases[0], second = state.Definition.bases[1];
        group.PortId = null;
        group.Mission = new GroupMission { Kind = MissionKind.GuardBase, BaseId = first.id };
        Ticks(model, 1);
        Assert.True(line.Doing == $"guard {first.name}", $"its mission on the line: {line.Doing}");
        group.Mission.BaseId = second.id;
        Ticks(model, 1);
        Assert.True(line.Doing == $"guard {second.name}", $"sent to another base: {line.Doing}");
    }

    // ---- The window parsed and laid out ----

    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        Assert.True(sim.Admiralty.OfferOperation(state.PlayerSideId) != null, "(an operation offered)");
        AdmiraltyOrder barrier = Order(sim, OrderKind.Barrier, "Hold the Tsushima Strait against the Pacific Fleet's surface groups", OrderStatus.Offered, 3, At(state, "Sasebo"), 40);
        barrier.ThreatArea = new GeoPoint(barrier.Area.Lat + 0.6, barrier.Area.Lon + 0.4);
        barrier.ThreatNm = 30;
        barrier.IntelSource = "SOSUS";
        Order(sim, OrderKind.Blockade, "Blockade Wonsan", OrderStatus.Active, 20, At(state, "Sasebo"), 30).Deadline = state.Now.AddHours(10);
        Order(sim, OrderKind.Intercept, "Clear the Korea Strait", OrderStatus.Completed, 50);
        CommandTree tree = state.Command;
        CommandNode sector = tree.SectorsOf(tree.Fleets.OrderBy(f => f.Id).First()).OrderBy(s => s.Id).First();
        CommandNode vacant = tree.SectorsOf(tree.Fleets.OrderBy(f => f.Id).First()).OrderBy(s => s.Id).Skip(1).First();
        Commanders.Relieve(state, vacant);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            foreach (string at in new[] { "orders", "command", "narrow", "list", "commanders" })
            {
                switch (at)
                {
                    case "orders":
                        Choose(model, 0);
                        Ticks(model, 1);
                        model.Offers.Single(c => c.Order == barrier).SelectCommand.Execute(null);
                        break;
                    case "command":
                        Choose(model, 1);
                        model.Views[0].Command.Execute(null);
                        Ticks(model, 1);
                        ClickBox(model, sector.Id);
                        break;
                    case "narrow":
                        // (The organigram) Its narrowest columns, what a campaign of five fleets gets.
                        int fleets = state.Command.Fleets.Count();
                        model.OrgViewWidth(fleets * Organigram.MinColumn + (fleets - 1) * Organigram.ColumnGap + 2 * Organigram.Margin);
                        break;
                    case "list":
                        model.OrgViewWidth(1300);
                        model.Views[1].Command.Execute(null);
                        break;
                    default:
                        model.Views[0].Command.Execute(null);
                        Choose(model, 2);
                        Ticks(model, 1);
                        break;
                }
                Ticks(model, 1);
                Layout.Settle(view, root, ref time);
                string where = $"{at} at {width} x {height}";
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
                Layout.Check(root, where);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                string[] names = at switch
                {
                    "orders" => new[] { "BodyScroll", "OrdersSideScroll" },
                    "command" or "narrow" => new[] { "OrgScroll", "CommandSideScroll" },
                    "list" => new[] { "CommandListScroll", "CommandSideScroll" },
                    _ => new[] { "CommandersScroll", "CommandersSideScroll" },
                };
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(names.OrderBy(n => n)) && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)),
                            $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                foreach (ScrollViewer scroll in scrolls)
                {
                    Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualHeight > 150, $"{where}: {scroll.Name} at {corner.X:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                }
                if (at == "command")
                {
                    // (The organigram's scroll the body's whole height and most of its width, its canvas the view's width: the chart's
                    // columns fitted to it, drawn at 100 % when they fit.)
                    var scroll = (FrameworkElement)root.FindName("OrgScroll");
                    var viewport = (FrameworkElement)root.FindName("OrgViewport");
                    Point top = scroll.TranslatePoint(new Point(0, 0), root);
                    Assert.True(scroll.ActualHeight > height - top.Y - 120 && scroll.ActualWidth > width * 0.55 && Layout.Descendants(scroll).Contains(viewport)
                                && Math.Abs(viewport.ActualWidth - scroll.ActualWidth) < 14 && (width < 1800 || scroll.ActualWidth > width - 24 - 16 - 520 - 4),
                                $"{where}: the organigram {scroll.ActualWidth:0} x {scroll.ActualHeight:0} from {top.Y:0}, its canvas {viewport.ActualWidth:0} wide");
                }
                if (at == "orders")
                {
                    Button accept = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.Brief.AcceptCommand);
                    // (The chart's picture in its Viewbox: the Viewbox the column's width, its height the chart's shape.)
                    Viewbox chart = Layout.Descendants(root).OfType<Viewbox>().First(v => Layout.Descendants(v).OfType<Image>().Any(i => i.Source == model.Brief.Chart));
                    Assert.True(Layout.Shown(accept) && Layout.Shown(chart) && chart.ActualWidth > 300 && Math.Abs(chart.ActualHeight / chart.ActualWidth - 320.0 / 720) < 0.02,
                                $"{where}: ACCEPT ({Layout.Shown(accept)}) and the chart ({Layout.Shown(chart)}, {chart.ActualWidth:0} x {chart.ActualHeight:0})");
                }
            }
        }
        NothingLogged("the window laid out");
    }

    // Every {Binding a.b} of the Admiralty window's XAML is a public property of the model it binds to, each element read against its own data
    // context: the window's model at the root, the Admiralty's view model under DataContext="{Binding Body}", each item template against its
    // items' type, each ContentControl's template against its content's (the commander's picture: Portrait, PortraitSmall, Insignia); the shared
    // SegmentItem, KpiBox and TabRow too; the shared header against the Admiralty's view model.
    public static void EveryBindingOfTheAdmiraltyWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        // ((1.0.5, C3) With its parts put in: the Situation tab's.)
        string Part(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Where(f => !f.EndsWith("StripStyles.xaml") && !f.EndsWith("StripHeader.xaml")).Select(File.ReadAllText).FirstOrDefault();
        XElement view = XDocument.Parse(XamlInclude.Expand(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "AdmiraltyWindow.xaml")), Part)).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        var seen = new HashSet<string>();
        Type Window = typeof(UiTestRunner);

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(AdmiraltyViewModel);
                if (!Regex.IsMatch(window, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StripWindowViewModel)");
                return null;
            }
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at.Name})");
                    return null;
                }
            }
            seen.Add($"{at.Name}.{path}");
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

        void Template(XElement template, Type type, string where)
        {
            if (template == null || type == null)
                return;
            checkedTemplates.Add(Key(template) ?? where);
            foreach (XElement child in template.Elements())
                Walk(child, type, where);
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources"))
                return;
            if (local == "DataTemplate")
            {
                Template(e, at, where);
                return;
            }
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where) ?? at;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                // ((1.0.5, C3) "{Binding}" itself: a template of its own context's type, the card head's.)
                if (path.Length == 0 && attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), context, $"{where}/(itself)");
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, Window, "AdmiraltyWindow");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(AdmiraltyViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "SegmentItem", "KpiBox", "TabRow", "Portrait", "PortraitSmall", "Insignia" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "OrderCard.Chips", "OrderCard.DoneWidth", "OrderBrief.Facts", "ChartPin.Left", "OrgBox.StateWord", "OrgLine.Profile", "UnderRow.StateBrush", "CommandRow.Picture",
                     "CommanderPicture.Board", "CommandDetail.Priorities", "PriorityRow.CanUp", "CandidateCard.AppointCommand", "VacancyBand.Countdown", "RosterRow.Opacity",
                     "PersonPanel.Figures", "FigureBox.Sub", "CareerRow.Dates", "TraitTag.Text", "SwitchChoice.Name", "AdmiraltyViewModel.CommandRule", "CommandDetail.Picture.Rank",
                     "SituationRow.OpTip", "SituationRow.DoingSpan", "SituationRow.TreeBelowVisibility", "SituationCard.LastCount", "SituationSuccess.When", "SituationCard.Head" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(checkedTemplates.Count >= 20, $"(the item templates read: {checkedTemplates.Count})");
    }
}
