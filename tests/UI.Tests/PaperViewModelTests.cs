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
using DynamicCampaignMod.UI.Report;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q3.1, the rule for every Q item) The docked papers' real view models over the real East Asia 1985 campaign: the
// Briefing (an order with an area and a threat, an operation), the opening SITREP, an Admiralty outcome, a peace offer, all on the papers' one
// window (Report/Paper.xaml), and the "While you were away" report (Report/AwayReport.xaml) from a real fast-forward with a battle in it.
// Each opened, refreshed with the clock running, every button pressed through its command, closed and reopened; inputs changed with the clock
// held and the texts asserted exactly (an order lapsing while the outcome paper is open: "1 more waiting" and NEXT; a briefing answered: Close,
// no Decline or ACCEPT; a contact's screen opening: REPORT greyed with why); idle ticks rebuild nothing and allocate nothing; no exception and
// nothing logged (Noesis's own log too). Each window parsed and laid out by the game's Noesis at its real size (760 and 780 wide, the top bar to
// the bottom bar at 1080p, at 100 % and 150 % UI scale); every binding of both windows' XAML (with the shared PaperStyles) a public member of
// its model, each element read against its own data context.
internal static class PaperViewModelTests
{
    private sealed class Pictures : IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Papers, Emblems, Charts, Icons;

        public ImageSource Paper()
        {
            Papers++;
            return _image;
        }

        public ImageSource Emblem(string navyId)
        {
            Emblems++;
            return CareerRecord.EmblemPath(navyId) != null ? _image : null;
        }

        public ImageSource Chart(byte[] mask, int width, int height)
        {
            Charts++;
            Assert.True(width == PaperViewModel.ChartSide && height == PaperViewModel.ChartSide && mask.Length == width * height
                        && mask.Any(k => k == StartMap.Land || k == StartMap.Coast) && mask.Any(k => k == StartMap.Sea), "(the chart's mask: its size, sea and land)");
            return _image;
        }

        public object KindIcon(char kind, bool ours)
        {
            Icons++;
            return null;
        }

        public int Lookups => Papers + Emblems + Charts + Icons;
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
        return sim;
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

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    // Idle ticks: nothing rebuilt, no picture looked up, no byte made.
    private static void Idle(DynamicCampaignMod.UI.Kit.ViewModel model, Func<int> builds, Pictures pictures, string when)
    {
        model.Refresh();
        model.Refresh();
        int built = builds(), lookups = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(builds() == built, $"{when}: idle ticks rebuilt {builds() - built} parts");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups, $"{when}: idle ticks looked up {pictures.Lookups - lookups} pictures");
    }

    private static AdmiraltyOrder Order(CampaignSim sim, OrderKind kind, string title, double hoursAgo, GeoPoint area = default, double areaNm = 0)
    {
        CampaignState state = sim.State;
        var order = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Kind = kind, Title = title, Briefing = $"{title}: the Admiralty's words.", Status = OrderStatus.Offered,
            Offered = state.Now.AddHours(-hoursAgo), OfferLapses = state.Now.AddHours(12 - hoursAgo), DurationHours = 72, RewardPoints = 60, RewardRenown = 14, PenaltyRenown = 6,
            Area = area, AreaNm = areaNm, Required = 24, Seen = true,
        };
        state.AdmiraltyOrders.Add(order);
        return order;
    }

    private static GeoPoint At(CampaignState state, string baseName)
    {
        BaseDefinition b = state.Definition.bases.First(x => x.name == baseName);
        return new GeoPoint(b.lat, b.lon);
    }

    private static string Texts(FrameworkElement paper) =>
        string.Join(" | ", Layout.Descendants(paper).OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).Take(12));

    private static List<string> AllTexts(FrameworkElement paper) => Layout.Descendants(paper).OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();

    // ---- The four papers on the one window ----

    public static void MultiplayerTheSharedEscortPaperReportsADelayedRefusalWithoutChangingTheOffer()
    {
        var host = NewSim();
        var state = host.State;
        var port = state.Base("yokosuka");
        var depot = host.Supply.SourceOf(port);
        var alternate = host.Supply.DepotsOf(state.PlayerSideId).First(b => b != depot);
        var op = new AdmiraltyOperation
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Template = OperationTemplate.ConvoyRun,
            Name = "Escort", Summary = "Escort the supply convoy.", Offered = state.Now,
            OfferLapses = state.Now.AddHours(12), Status = OrderStatus.Offered
        };
        var cover = Order(host, OrderKind.CoverConvoy, "Escort the convoy", 0, state.Position(depot), 50);
        cover.BaseId = port.id;
        cover.OperationId = op.Id;
        cover.Phase = 1;
        cover.Status = OrderStatus.Pending;
        op.Phases.Add(cover.Id);
        state.Operations.Add(op);
        var pair = new SharedMapFixture(host, NewSim());
        var remote = pair.Guest.State.Operations.Single(o => o.Id == op.Id);
        int closed = 0;
        var paper = new BriefingViewModel(pair.Guest, new Pictures(), null, remote, () => closed++, _ => { }, _ => { });
        var previous = DynamicCampaignMod.UI.Strategy.AdmiraltyViewModel.GameAlert;
        var alerts = new List<string>();
        try
        {
            DynamicCampaignMod.UI.Strategy.AdmiraltyViewModel.GameAlert = alerts.Add;
            paper.MainCommand.Execute(null);
            Assert.True(host.Supply.SetSource(port, alternate) == null, "new depot before receipt");
            pair.Receive(refused: true);
            pair.Sync(presented: paper.Refresh);
            Assert.True(op.Status == OrderStatus.Offered && closed == 0 && alerts.Single() == Decision.RouteClosed &&
                !alerts[0].Contains("Change") && pair.Sent.Count == 0, "one clear refusal without a non-existent action");
            var answer = paper.MainCommand;
            state.Operations.Remove(op);
            state.AdmiraltyOrders.Remove(cover);
            pair.Sync(presented: paper.Refresh);
            answer.Execute(null);
            Assert.True(paper.MainText == "ACKNOWLEDGE" && paper.Note.Contains("no longer") &&
                paper.ShowVisibility == Visibility.Collapsed && paper.ThirdVisibility == Visibility.Collapsed &&
                pair.Sent.Count == 0, "a retired operation cannot reuse an old phase or answer");
        }
        finally { DynamicCampaignMod.UI.Strategy.AdmiraltyViewModel.GameAlert = previous; }
    }

    public static void MultiplayerDefendBriefingsSurviveLateDeliveryAndCannotBeAnsweredTwice()
    {
        foreach (string timing in new[] { "visible", "immediate", "blocked", "deferred", "manual", "stalled", "outcome", "declined" })
        {
            var host = NewSim();
            var guest = NewSim();
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            var link = new CampaignLink(host, () => 0);
            var updates = new MapUpdates();
            var projection = new GuestProjection();
            var order = Order(host, OrderKind.DefendBase, "Defend the port", 1, At(host.State, "Sasebo"), 40);
            order.BaseId = "sasebo";
            host.ReadPrompts = () => new MapPrompts { Order = timing == "manual" ? 0 : order.Id };
            int sent = 0, closed = 0;
            guest.SubmitOrder = _ => sent++;
            void Present(bool visible = true)
            {
                var wire = updates.Publish(link.Capture("Map", true, 0));
                Assert.True(seat.Apply(GuestProjection.Unpack<MapMessage>(GuestProjection.Pack(wire))), "verified frame");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame, visible);
            }
            BriefingViewModel Open(CampaignSim sim, AdmiraltyOrder item)
            {
                var paper = new BriefingViewModel(sim, new Pictures(), item, null, () => closed++, t => { }, p => { });
                sim.Briefings.Presented(item, null);
                return paper;
            }

            BriefingViewModel shown = null;
            if (timing != "immediate")
            {
                Present(timing != "stalled");
                var offered = guest.State.AdmiraltyOrders.Single(o => o.Id == order.Id);
                if (timing != "deferred") guest.Briefings.Observe(false, offered.Id, offered.Status);
                if (timing == "visible" || timing == "declined") shown = Open(guest, offered);
            }
            var oldButton = shown?.MainCommand;
            var previousBody = shown?.Paper;
            if (timing == "manual")
                Assert.True(host.Admiralty.Accept(order) == null, "manual acceptance");
            else
            {
                var paper = Open(host, order);
                (timing == "declined" ? paper.ThirdCommand : paper.MainCommand).Execute(null);
            }
            var decided = timing == "declined" ? OrderStatus.Declined : OrderStatus.Active;
            Assert.True(order.Status == decided, "host decided");
            if (timing == "stalled") link.Refresh(updates, seat.RequestRefresh().SyncId);
            Present();
            if (shown == null)
            {
                Assert.True(guest.Briefings.Next(guest.State, guest.Prompts, out var late, out _) && late.Id == order.Id,
                    timing + " missed briefing is available");
                shown = Open(guest, late);
            }
            else
            {
                oldButton.Execute(null);
                shown.Refresh();
            }
            // The naval message body consists of inline runs, separate from the heading.
            string wording = string.Join(" ", Layout.Descendants(shown.Paper).OfType<TextBlock>()
                .SelectMany(block => block.Inlines.OfType<Noesis.Run>()).Select(run => run.Text));
            Assert.True(shown.Paper != previousBody && !wording.Contains("answer later", StringComparison.OrdinalIgnoreCase) &&
                wording.Contains(decided == OrderStatus.Active ? "under way" : "declined", StringComparison.OrdinalIgnoreCase),
                "the letter reflects the decision as well as its buttons");
            Assert.True(shown.MainText == "ACKNOWLEDGE" && shown.MainVisibility == Visibility.Visible &&
                shown.SecondVisibility == Visibility.Collapsed && shown.ThirdVisibility == Visibility.Collapsed &&
                shown.Note.Contains(decided == OrderStatus.Active ? "Accepted" : "Declined"), "read only after a decision");
            if (timing == "immediate")
                foreach (var size in Sizes(760))
                    LayOut(View("Paper.xaml"), shown, size.Width, size.Height, "shared decision", root =>
                    {
                        var button = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == shown.MainCommand);
                        Assert.True(Layout.Shown(button) && (string)button.Content == "ACKNOWLEDGE", "acknowledgement fits");
                    });
            int before = closed;
            shown.MainCommand.Execute(null);
            Assert.True(closed == before + 1 && sent == 0 && order.Status == decided &&
                !guest.Briefings.Next(guest.State, guest.Prompts, out _, out _), "local acknowledgement only");
        }
    }

    public static void MultiplayerOpeningSitrepNeverAsksTheGuestToStartTheClock()
    {
        var sim = NewSim();
        int read = 0;
        var paper = new SitrepViewModel(new Pictures(), Story.Opening(sim.State, sim.Catalog), "usn",
            SitrepViewModel.Kinds.SharedOpening, () => ++read, () => { }, sim.State.Definition);
        Assert.True(paper.Note.Contains("host") && !paper.NoteTip.Contains("Space") && !paper.Note.Contains("paused"),
            "a guest joining an already-running campaign gets valid guidance");
        paper.MainCommand.Execute(null);
        Assert.True(read == 1, "local closure");
    }

    public static void MultiplayerGuestResultIsALocalCopyEvenAfterTheHostReadsIt()
    {
        var host = NewSim();
        var guest = NewSim();
        foreach (var prior in host.State.Outcomes.ToList()) host.Admiralty.Read(prior);
        Order(host, OrderKind.Barrier, "Hold the Korea Strait", 11.9, At(host.State, "Sasebo"), 40);
        Run(host, 12);
        var result = host.Admiralty.NextOutcome;
        Assert.True(result != null, "a lapsed order produces a result");
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        seat.Papers.Receive(guest.State, new MapPrompts { Outcome = result });
        host.Admiralty.Read(result);
        int requests = 0;
        guest.SubmitOrder = _ => requests++;
        var paper = new OutcomeViewModel(guest, new Pictures(), seat.Papers.Outcomes.First,
            () => seat.Papers.Outcomes.Finish(result.Id), p => { });
        Assert.True(paper.Note.Contains("host") && !paper.MainTip.Contains("clock runs"), "guest cannot release the host clock");
        paper.MainCommand.Execute(null);
        seat.Papers.Receive(guest.State, new MapPrompts { Outcome = result });
        Assert.True(seat.Papers.Outcomes.First == null && requests == 0 && host.Admiralty.NextOutcome == null,
            "a refreshed map cannot replay a dismissed result or send a second decision");
    }

    public static void MultiplayerPeaceOfferWaitsForTheAuthoritativeAnswer()
    {
        var sim = NewSim();
        var state = sim.State;
        var host = new DynamicCampaignMod.Core.Multiplayer.CampaignLink(sim, () => 0);
        var seat = new DynamicCampaignMod.Core.Multiplayer.MapClient(() => 0);
        Assert.True(seat.Receive(host.Capture("Map", true, 0), true), "connected");
        sim.GuestView = true;
        sim.RemoteSeat = seat;
        int closed = 0, sent = 0;
        DynamicCampaignMod.Core.Multiplayer.MapRequest last = null;
        sim.SubmitOrder = q => { Assert.True(seat.Pending.Track(q, 0), "queued"); sent++; last = q; };
        state.WarWill.Offer = new PeaceOffer { Id = ++state.WarWill.OffersMade, Kind = PeaceKind.Armistice,
            At = state.Now, SideId = state.Definition.sides.First(s => s.id != state.PlayerSideId).id };
        var paper = new PeaceViewModel(sim, new Pictures(), state.WarWill.Offer, () => closed++);
        seat.Backlogged = true;
        paper.SecondCommand.Execute(null);
        Assert.True(closed == 0 && sent == 0 && paper.Note.Contains("Wait"), "local refusal keeps the question open");
        seat.Backlogged = false;
        paper.MainCommand.Execute(null);
        paper.SecondCommand.Execute(null);
        Assert.True(sent == 1 && closed == 0, "one pending decision");
        void Answer(string error)
        {
            seat.Pending.Receive(new DynamicCampaignMod.Core.Multiplayer.MapReply
                { Session = last.Session, Number = last.Number, Revision = seat.Frame.Revision, Error = error });
            seat.Pending.Tick(seat.Frame, 0, 0, _ => { });
        }
        Answer("Offer remains active");
        Assert.True(paper.Note == "Offer remains active" && closed == 0, "refused answer can be reviewed");
        paper.SecondCommand.Execute(null);
        state.WarWill.Offer = null;
        Answer(null);
        Assert.True(sent == 2 && closed == 1, "only the accepted outcome closes it");
    }

    public static void TheRealPapersRunOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        var pictures = new Pictures();
        var said = new List<string>();

        // --- The Briefing: an order with its area and a threat ---------------------------------------------------------------------------------
        AdmiraltyOrder barrier = Order(sim, OrderKind.Barrier, "Hold the Tsushima Strait", 2, At(state, "Sasebo"), 40);
        barrier.ThreatArea = new GeoPoint(barrier.Area.Lat + 0.6, barrier.Area.Lon + 0.4);
        barrier.ThreatNm = 30;
        int closed = 0;
        var briefing = new BriefingViewModel(sim, pictures, barrier, null, () => closed++, t => said.Add($"tf {t.Name}"), p => said.Add($"at {p.Lat:0.0},{p.Lon:0.0}"));
        Assert.True(briefing.Heading == "OFFENSIVE" && briefing.Tone == "Bad" && briefing.WaitingVisibility == Visibility.Collapsed, $"the heading: {briefing.Heading} {briefing.Tone}");
        Assert.True(briefing.Paper is Border && briefing.HasCrest && briefing.HasChart && pictures.Charts == 1 && pictures.Papers == 1, $"the paper, its crest and its chart ({briefing.HasCrest} {briefing.HasChart})");
        var crest = (Image)briefing.Paper.FindName(BriefingPaper.CrestName);
        var aside = (Border)briefing.Paper.FindName(BriefingPaper.AsideName);
        Assert.True(crest.Visibility == Visibility.Visible && crest.Source != null && aside.Visibility == Visibility.Visible && aside.Child != null, "the crest at its head, the chart beside");
        List<string> paperTexts = AllTexts(briefing.Paper);
        Assert.True(paperTexts.Contains("NAVAL MESSAGE") && paperTexts.Contains("NAVY DEPARTMENT") && paperTexts.Contains("AREA OF THE ORDER") && paperTexts.Contains("Sasebo"),
                    $"the paper's texts: {Texts(briefing.Paper)}");
        Assert.True(briefing.SecondText == "Later" && briefing.SecondVisibility == Visibility.Visible && briefing.ThirdText == "Decline" && briefing.ThirdVisibility == Visibility.Visible
                    && briefing.MainText == "ACCEPT" && briefing.MainVisibility == Visibility.Visible && briefing.ShowVisibility == Visibility.Visible && briefing.NoteVisibility == Visibility.Collapsed,
                    $"offered: {briefing.SecondText} / {briefing.ThirdText} / {briefing.MainText}");
        // Refreshed with the clock running: nothing changes while it stays offered.
        Run(sim, 20);
        Idle(briefing, () => briefing.Builds, pictures, "the briefing, offered");
        briefing.ShowCommand.Execute(null);
        Assert.True(said.Count == 1, $"Show on map: {string.Join(", ", said)}");
        briefing.SecondCommand.Execute(null);
        Assert.True(closed == 1 && barrier.Status == OrderStatus.Offered, "Later: closed, still offered");
        // Reopened (from the Admiralty panel), answered there with the clock held: its buttons follow.
        briefing = new BriefingViewModel(sim, pictures, barrier, null, () => closed++, t => said.Add($"tf {t.Name}"), p => said.Add($"at {p.Lat:0.0},{p.Lon:0.0}"));
        Assert.True(sim.Admiralty.Decline(barrier) == null && barrier.Status == OrderStatus.Declined, "(declined from the panel)");
        int built = briefing.Builds;
        briefing.Refresh();
        Assert.True(briefing.Builds == built + 1 && briefing.SecondText == "Close" && briefing.SecondTip == "Close the briefing" && briefing.ThirdVisibility == Visibility.Collapsed
                    && briefing.MainVisibility == Visibility.Collapsed, $"answered: {briefing.SecondText}, Decline {briefing.ThirdVisibility}, ACCEPT {briefing.MainVisibility}");
        Idle(briefing, () => briefing.Builds, pictures, "the briefing, answered");
        // Decline and ACCEPT through their commands.
        AdmiraltyOrder intercept = Order(sim, OrderKind.Intercept, "Clear the Korea Strait", 1, At(state, "Sasebo"), 30);
        var offensive = new BriefingViewModel(sim, pictures, intercept, null, () => closed++, t => { }, p => { });
        Assert.True(offensive.Heading == "DEFENSIVE" && offensive.Tone == "Ours", $"a defensive order: {offensive.Heading} {offensive.Tone}");
        offensive.ThirdCommand.Execute(null);
        offensive.Refresh();
        Assert.True(intercept.Status == OrderStatus.Declined && offensive.MainVisibility == Visibility.Collapsed && offensive.SecondText == "Close", $"Decline: {intercept.Status}");
        AdmiraltyOrder blockade = Order(sim, OrderKind.Blockade, "Blockade Wonsan", 1, At(state, "Sasebo"), 30);
        var accepting = new BriefingViewModel(sim, pictures, blockade, null, () => closed++, t => { }, p => { });
        accepting.MainCommand.Execute(null);
        accepting.Refresh();
        Assert.True(blockade.Status == OrderStatus.Active && accepting.SecondText == "Close" && accepting.ThirdVisibility == Visibility.Collapsed, $"ACCEPT: {blockade.Status}");
        // An order with no area of its own: no chart.
        AdmiraltyOrder convoy = Order(sim, OrderKind.CoverConvoy, "Cover the Sasebo convoy", 1);
        int charts = pictures.Charts;
        var noArea = new BriefingViewModel(sim, pictures, convoy, null, () => closed++, t => { }, p => { });
        Assert.True(!noArea.HasChart && pictures.Charts == charts && ((Border)noArea.Paper.FindName(BriefingPaper.AsideName)).Visibility == Visibility.Collapsed, "no area, no chart");
        // An operation: sand, its phase's area.
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(us);
        Assert.True(operation != null, "(an operation offered)");
        var op = new BriefingViewModel(sim, pictures, null, operation, () => closed++, t => { }, p => { });
        Assert.True(op.Heading == "OPERATION" && op.Tone == "Sand" && op.MainVisibility == Visibility.Visible, $"the operation: {op.Heading} {op.Tone}");
        Idle(op, () => op.Builds, pictures, "the operation's briefing");
        NothingLogged("the briefings");

        // --- The opening SITREP ----------------------------------------------------------------------------------------------------------------
        int guide = 0, sitrepClosed = 0;
        string navy = PaperViewModel.NavyIdOf(state, us);
        Assert.True(navy == "usn", $"(the US Navy's papers: {navy})");
        var sitrep = new SitrepViewModel(pictures, Story.Opening(state, sim.Catalog), navy, SitrepViewModel.Kinds.Opening, () => sitrepClosed++, () => guide++);
        Assert.True(sitrep.Heading == "SITUATION REPORT" && sitrep.Tone == "Ours" && sitrep.HasCrest && !sitrep.HasChart && sitrep.ShowVisibility == Visibility.Collapsed
                    && sitrep.ThirdVisibility == Visibility.Collapsed, "the SITREP: its heading, the crest, no chart, no Show");
        Assert.True(sitrep.Note == "The clock is paused: Space starts it" && sitrep.NoteTip.Contains("The Guide (the book at the bottom of the left strip)")
                    && sitrep.SecondText == "Open the Guide" && sitrep.MainText == "UNDERSTOOD", $"its line and buttons: {sitrep.Note} / {sitrep.SecondText} / {sitrep.MainText}");
        Run(sim, 10);
        Idle(sitrep, () => sitrep.Builds, pictures, "the SITREP");
        sitrep.SecondCommand.Execute(null);
        Assert.True(sitrepClosed == 1 && guide == 1, "Open the Guide: closed, the Guide opened");
        sitrep = new SitrepViewModel(pictures, Story.OpeningAsTold(state) ?? Story.Opening(state, sim.Catalog), navy, SitrepViewModel.Kinds.AsTold, () => sitrepClosed++, () => guide++);
        Assert.True(sitrep.Note == "As it was sent", sitrep.Note);
        sitrep.MainCommand.Execute(null);
        Assert.True(sitrepClosed == 2 && guide == 1, "UNDERSTOOD: closed");
        // A navy without the game's emblem: no crest.
        var plain = new SitrepViewModel(pictures, Story.Opening(state, sim.Catalog), "vmf", SitrepViewModel.Kinds.Reissued, () => { }, () => { });
        Assert.True(!plain.HasCrest && plain.Note == "Re-issued from the situation now", "no emblem, no crest");
        NothingLogged("the SITREPs");

        // --- An outcome, and an order lapsing while it is open --------------------------------------------------------------------------------
        foreach (OrderOutcome o in state.Outcomes.ToList())
            sim.Admiralty.Read(o);
        AdmiraltyOrder lapsing = Order(sim, OrderKind.Barrier, "Hold the Korea Strait", 11.9, At(state, "Sasebo"), 40);
        Run(sim, 12);
        Assert.True(lapsing.Status == OrderStatus.Lapsed && state.Outcomes.Count(o => o.SideId == us) == 1, $"(lapsed, its paper queued: {lapsing.Status}, {state.Outcomes.Count})");
        OrderOutcome first = state.Outcomes.Single(o => o.SideId == us);
        int outcomeClosed = 0;
        var outcome = new OutcomeViewModel(sim, pictures, first, () => outcomeClosed++, p => said.Add("outcome"));
        Assert.True(outcome.Heading == OutcomePaper.Heading(first) && outcome.Tone == "Ended" && outcome.Waiting == "" && outcome.WaitingVisibility == Visibility.Collapsed
                    && outcome.MainText == "CLOSE" && outcome.HasCrest && outcome.HasChart, $"the outcome: {outcome.Heading} {outcome.Tone} {outcome.Waiting} {outcome.MainText} chart {outcome.HasChart}");
        Assert.True(outcome.Note == "The clock waits until you close it" && outcome.NoteVisibility == Visibility.Visible && outcome.NoteTip.StartsWith("The clock is paused until you close it."),
                    $"its line: {outcome.Note}");
        Idle(outcome, () => outcome.Builds, pictures, "the outcome, alone");
        // (The clock runs on under it in this test: the driver holds it in the game.) Another offer lapses meanwhile.
        AdmiraltyOrder second = Order(sim, OrderKind.Intercept, "Clear the Tsugaru Strait", 11.95, At(state, "Sasebo"), 30);
        Run(sim, 8);
        Assert.True(second.Status == OrderStatus.Lapsed, $"(the second lapsed: {second.Status})");
        outcome.Refresh();
        Assert.True(outcome.Waiting == "1 more waiting" && outcome.WaitingVisibility == Visibility.Visible && outcome.MainText == "NEXT"
                    && outcome.MainTip == "Close this paper and read the next (1 more)", $"one more waiting: {outcome.Waiting} / {outcome.MainText} / {outcome.MainTip}");
        Idle(outcome, () => outcome.Builds, pictures, "the outcome, one waiting");
        outcome.ShowCommand.Execute(null);
        Assert.True(said.Last() == "outcome", "Show on map");
        outcome.MainCommand.Execute(null);
        Assert.True(outcomeClosed == 1, "NEXT");
        // (CampaignUI.CloseOutcome: read, the next shown in its place.)
        sim.Admiralty.Read(first);
        OrderOutcome next = sim.Admiralty.NextOutcome;
        outcome = new OutcomeViewModel(sim, pictures, next, () => outcomeClosed++, p => said.Add("outcome"));
        Assert.True(next.OrderId == second.Id && outcome.Waiting == "" && outcome.MainText == "CLOSE", $"the next: {outcome.Waiting} {outcome.MainText}");
        outcome.MainCommand.Execute(null);
        sim.Admiralty.Read(next);
        Assert.True(outcomeClosed == 2 && sim.Admiralty.NextOutcome == null, "CLOSE: none left");
        NothingLogged("the outcomes");

        // --- A peace offer: fight on, then accepted -------------------------------------------------------------------------------------------
        string enemy = state.Definition.sides.First(s => s.id != us).id;
        state.WarWill.Offer = new PeaceOffer { Id = ++state.WarWill.OffersMade, Kind = PeaceKind.Armistice, At = state.Now, SideId = enemy };
        int peaceClosed = 0;
        var peace = new PeaceViewModel(sim, pictures, state.WarWill.Offer, () => peaceClosed++);
        Assert.True(peace.Heading == "ARMISTICE" && peace.Tone == "Warn" && peace.SecondText == "Fight on" && peace.MainText == WarPapers.AcceptText(state.WarWill.Offer)
                    && peace.MainTip == "Accept the armistice: the war ends in a draw" && peace.Note == "The clock waits for your answer"
                    && peace.NoteTip == "The clock is held until you answer. Closing this paper is fighting on." && peace.HasCrest && !peace.HasChart && peace.ShowVisibility == Visibility.Collapsed,
                    $"the armistice: {peace.Heading} {peace.MainText} {peace.Note}");
        Run(sim, 10);
        Idle(peace, () => peace.Builds, pictures, "the peace offer");
        peace.SecondCommand.Execute(null);
        Assert.True(peaceClosed == 1 && state.WarWill.Offer == null && !state.Decided, "Fight on: closed, the war goes on");
        state.WarWill.Offer = new PeaceOffer { Id = ++state.WarWill.OffersMade, Kind = PeaceKind.TheirTerms, At = state.Now, SideId = enemy };
        peace = new PeaceViewModel(sim, pictures, state.WarWill.Offer, () => peaceClosed++);
        Assert.True(peace.Heading == "ENEMY TERMS" && peace.Tone == "Bad", $"the enemy's terms: {peace.Heading}");
        peace.MainCommand.Execute(null);
        Assert.True(peaceClosed == 2, "ACCEPT TERMS: closed");
        NothingLogged("the peace papers");
    }

    // ---- The away report ----

    private static FastForwardStops NoStops() => new FastForwardStops { ImportantBattle = false, Admiralty = false };

    private static BattleReport Battle(CampaignState state, string where, string[] ours, string oursKinds, string[] theirs, string theirKinds)
    {
        string us = state.PlayerSideId, enemy = state.Definition.sides.First(s => s.id != us).id;
        var battle = new BattleReport { PlayerSideId = us, Where = where, At = state.Now };
        var a = new SideResult { SideId = us, LostKinds = oursKinds };
        a.Lost.AddRange(ours);
        var b = new SideResult { SideId = enemy, LostKinds = theirKinds };
        b.Lost.AddRange(theirs);
        battle.Sides[us] = a;
        battle.Sides[enemy] = b;
        return battle;
    }

    private static (AwayReport Report, FastForwardRecord Record) Away(CampaignSim sim)
    {
        FastForward run = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, $"(started: {refused})");
        run.Run(0, null, 10000);
        FastForwardRecord record = run.Record;
        record.Battles.Add(Battle(sim.State, "40 nm from Tsushima", new[] { "Sundowner 2 (F-14A)" }, "A", new[] { "Unidentified destroyer", "Kresta II class" }, "SS"));
        record.StopWhere = At(sim.State, "Sasebo");
        return (AwayReport.Of(sim, record), record);
    }

    public static void TheRealAwayReportRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        var pictures = new Pictures();
        var (report, record) = Away(sim);
        bool contact = false;
        var opened = new List<BattleReport>();
        int shown = 0, closed = 0;
        var model = new AwayReportViewModel(state, pictures, null, report, opened.Add, () => contact, () => shown++, () => closed++);
        Assert.True(model.PaperImage != null && pictures.Papers == 1 && pictures.Icons == model.OurLosses.Count + model.TheirLosses.Count && model.TheirLosses.Count >= 2, $"the paper and the losses' symbols ({pictures.Papers}, {pictures.Icons})");
        Assert.True(model.FromLine.StartsWith($"FM {state.Definition.Side(state.PlayerSideId).command.ToUpperInvariant()} · DTG ") && model.Subject.StartsWith("SUBJ: SITUATION ")
                    && model.StopHeadline == report.StopHeadline && Regex.IsMatch(model.Serial, @"^#\d{4}$"), $"the head: {model.FromLine} / {model.Subject} / {model.Serial}");
        // The sections numbered as shown.
        string[] titles = { model.WarWillTitle, model.BattlesTitle, model.LossesTitle, model.RestTitle };
        var numbered = titles.Where(t => t.Length > 0).ToList();
        Assert.True(model.WarWillTitle == "1. WAR WILL" && model.BattlesTitle == $"2. BATTLES ({report.Battles.Count})" && report.Battles.Count >= 1 && model.LossesTitle == "3. LOSSES"
                    && numbered.Select((t, i) => t.StartsWith($"{i + 1}. ")).All(x => x) && model.QuietVisibility == Visibility.Collapsed, $"the sections: {string.Join(" | ", titles)}");
        Assert.True(model.WarWill.Count == 2 && model.WarWill[0].Ours && model.WarWill.All(w => w.FillShare.IsStar && w.FillShare.Value + w.RestShare.Value > 0.99 && w.FillShare.Value + w.RestShare.Value < 1.01 && w.MarkShare.Value + w.MarkRest.Value > 0.99)
                    && model.WarWill.All(w => !w.Delta.Contains("-")), $"the war will: {string.Join(" | ", model.WarWill.Select(w => $"{w.Side} {w.Change} {w.Delta}"))}");
        Assert.True(model.OurLosses.Count == report.OurCards.Count && model.OurLosses.Select(l => l.Line).SequenceEqual(report.OurCards.Select(c => string.IsNullOrEmpty(c.Class) ? c.Name : $"{c.Name}, {c.Class}")) && model.TheirLosses.Count == report.TheirCards.Count
                    && model.OurLine == $"OURS: {report.OurCount} · {report.OurTotal}" && model.TheirLine == $"ENEMY, AS SEEN: {report.TheirCount} · {report.TheirTotal}",
                    $"the losses: {model.OurLine} / {model.TheirLine} / {string.Join(", ", model.OurLosses.Select(l => l.Line))}");
        Assert.True(AwayReportViewModel.Minus("-2.5") == "−2.5" && AwayReportViewModel.Minus("+1") == "+1", "the minus sign");
        // REPORT, with the clock running; greyed while a contact's screen opens (the clock held), and back.
        AwayReportViewModel.BattleRow row = model.Battles.Last();
        Assert.True(row.CanOpen && row.OpenTip == "The full battle report", "REPORT open");
        Run(sim, 10);
        Idle(model, () => model.Builds, pictures, "the away report");
        contact = true;
        model.Refresh();
        Assert.True(!row.CanOpen && row.OpenTip == "A contact's screen is open: settle the contact first, then open the report", $"REPORT greyed: {row.OpenTip}");
        Idle(model, () => model.Builds, pictures, "the away report, a contact open");
        contact = false;
        model.Refresh();
        Assert.True(row.CanOpen, "REPORT open again");
        row.OpenCommand.Execute(null);
        model.ShowCommand.Execute(null);
        model.CloseCommand.Execute(null);
        Assert.True(opened.Count == 1 && opened[0] == record.Battles.Last() && shown == 1 && closed == 1, $"REPORT, Show on map, CLOSE ({opened.Count}, {shown}, {closed})");
        // Reopened: the same.
        model = new AwayReportViewModel(state, pictures, null, report, opened.Add, () => contact, () => shown++, () => closed++);
        Assert.True(model.Battles.All(b => b.CanOpen) && model.ShowVisibility == Visibility.Visible, "reopened");
        // A quiet run: the stop and one line.
        FastForward quiet = FastForward.Start(sim, NoStops(), FastForwardTarget.Date, state.Now.AddMinutes(5), 0, out _);
        quiet.Run(0, null, 10000);
        var calm = new AwayReportViewModel(state, pictures, null, AwayReport.Of(sim, quiet.Record), opened.Add, () => false, () => { }, () => { });
        if (AwayReport.Of(sim, quiet.Record).Quiet)
            Assert.True(calm.QuietVisibility == Visibility.Visible && calm.QuietLine.EndsWith("NO BATTLES, LOSSES, CAPTURES OR DELIVERIES.") && calm.BattlesVisibility == Visibility.Collapsed,
                        $"quiet: {calm.QuietLine}");
        NothingLogged("the away report");
    }

    // ---- The windows parsed and laid out ----

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string View(string name)
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read(name), Read);
    }

    // The windows' content at 1080p (the top bar's 86 to 12 above the bottom; the window's strip 26), at 100 % and 150 % UI scale.
    private static (double Width, double Height)[] Sizes(double width) => new[] { (width, 1080 - 86 - 12 - 26.0), (width, 1080 / 1.5 - 86 - 12 - 26) };

    private static void LayOut(string xaml, object model, double width, double height, string at, Action<FrameworkElement> more = null)
    {
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        string where = $"{at} at {width} x {height}";
        Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
        Layout.Check(root, where);
        List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
        Assert.True(scrolls.Count == 1 && !Layout.Descendants(scrolls[0]).OfType<ScrollViewer>().Any(Layout.Shown) && scrolls[0].ActualHeight > 300,
                    $"{where}: one scroll ({scrolls.Count}, {scrolls.FirstOrDefault()?.ActualHeight:0} high)");
        // (Every button 24 high, whole and on screen under the scroll; the main one in sand.)
        foreach (Button button in Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).Where(b => !Layout.Descendants(scrolls[0]).Contains(b)))
        {
            Point corner = button.TranslatePoint(new Point(0, 0), root);
            Assert.True(Math.Abs(button.ActualHeight - 24) < 0.5 && corner.X >= 0 && corner.X + button.ActualWidth <= width + 0.5 && corner.Y + button.ActualHeight <= height + 0.5,
                        $"{where}: the button {button.Content} {button.ActualWidth:0} x {button.ActualHeight:0} at {corner.X:0}, {corner.Y:0}");
        }
        more?.Invoke(root);
    }

    public static void TheWindowsParseAndLayOutAt1080pAnd150Percent()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        var pictures = new Pictures();
        AdmiraltyOrder barrier = Order(sim, OrderKind.Barrier, "Hold the Tsushima Strait against the Pacific Fleet's surface groups", 2, At(state, "Sasebo"), 40);
        barrier.ThreatArea = new GeoPoint(barrier.Area.Lat + 0.6, barrier.Area.Lon + 0.4);
        barrier.ThreatNm = 30;
        string paper = View("Paper.xaml"), away = View("AwayReport.xaml");
        Assert.True(!Regex.IsMatch(paper, @"<!--\s*include:") && !Regex.IsMatch(away, @"<!--\s*include:") && paper.Contains("x:Key=\"ToneHeading\"") && away.Contains("x:Key=\"PaperLoss\""), "(the shared styles put in)");
        // ((Q3.1) An outcome with another waiting: Show on map, the line, NEXT, the chart.)
        foreach (OrderOutcome o in state.Outcomes.ToList())
            sim.Admiralty.Read(o);
        Order(sim, OrderKind.Barrier, "Hold the Korea Strait", 11.9, At(state, "Sasebo"), 40);
        Order(sim, OrderKind.Intercept, "Clear the Tsugaru Strait", 11.9, At(state, "Sasebo"), 30);
        Run(sim, 12);
        OrderOutcome ended = sim.Admiralty.NextOutcome;
        Assert.True(ended != null && state.Outcomes.Count(o => state.IsPlayerSide(o.SideId)) == 2, "(two papers waiting)");
        foreach (var (width, height) in Sizes(760))
        {
            var outcome = new OutcomeViewModel(sim, pictures, ended, () => { }, p => { });
            LayOut(paper, outcome, width, height, "the outcome", root =>
            {
                Button show = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == outcome.ShowCommand);
                Button next = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == outcome.MainCommand);
                TextBlock note = Layout.Descendants(root).OfType<TextBlock>().Single(b => b.Text == outcome.Note);
                TextBlock waiting = Layout.Descendants(root).OfType<TextBlock>().Single(b => b.Text == "1 more waiting");
                var chart = (FrameworkElement)outcome.Paper.FindName(BriefingPaper.AsideName);
                Assert.True(Layout.Shown(show) && (string)next.Content == "NEXT" && Layout.Shown(note) && note.ActualWidth >= note.DesiredSize.Width - 0.5 && Layout.Shown(waiting)
                            && Layout.Shown(chart) && chart.TranslatePoint(new Point(0, 0), root).X + chart.ActualWidth <= width,
                            $"Show, the line ({note.ActualWidth:0} of {note.DesiredSize.Width:0}), NEXT, 1 more waiting, the chart");
            });
            var briefing = new BriefingViewModel(sim, pictures, barrier, null, () => { }, t => { }, p => { });
            LayOut(paper, briefing, width, height, "the briefing", root =>
            {
                // (The chart beside the text, the crest at the head, both on the paper.)
                var chart = (FrameworkElement)briefing.Paper.FindName(BriefingPaper.AsideName);
                var crest = (FrameworkElement)briefing.Paper.FindName(BriefingPaper.CrestName);
                Point at = chart.TranslatePoint(new Point(0, 0), root);
                Assert.True(Layout.Shown(chart) && chart.ActualWidth >= PaperViewModel.ChartSide && at.X + chart.ActualWidth <= width, $"the chart at {at.X:0}, {chart.ActualWidth:0} wide");
                Button accept = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == briefing.MainCommand);
                Assert.True(Layout.Shown(accept) && (string)accept.Content == "ACCEPT", "ACCEPT shown");
                // (The paper at least the scroll's height: the game's paper down to the buttons.)
                var scroll = (ScrollViewer)root.FindName("PaperScroll");
                Assert.True(briefing.Paper.ActualHeight >= scroll.ViewportHeight - 10 && Layout.Shown(crest), $"the paper {briefing.Paper.ActualHeight:0} high in {scroll.ViewportHeight:0}, the crest shown {Layout.Shown(crest)}");
            });
            var sitrep = new SitrepViewModel(pictures, Story.Opening(state, sim.Catalog), "usn", SitrepViewModel.Kinds.Opening, () => { }, () => { });
            LayOut(paper, sitrep, width, height, "the SITREP");
            state.WarWill.Offer = new PeaceOffer { Id = ++state.WarWill.OffersMade, Kind = PeaceKind.OurTerms, At = state.Now, SideId = state.PlayerSideId };
            LayOut(paper, new PeaceViewModel(sim, pictures, state.WarWill.Offer, () => { }), width, height, "the peace offer");
            state.WarWill.Offer = null;
        }
        var (report, _) = Away(sim);
        // ((Q3.1) 780 on the right; docked left beside a waiting contact at 150 % no wider than the room left of the contact screen's
        // panel (1280 - 56 - 552 - 12 = 660: CampaignUI.FastForwardEnded); the window's least width, 480, at full height.)
        var awaySizes = Sizes(780).Concat(new[] { (1280.0 - 56 - 552 - 12, 1080 / 1.5 - 86 - 12 - 26), (480.0, 1080 - 86 - 12 - 26.0) }).ToList();
        foreach (var (width, height) in awaySizes)
            LayOut(away, new AwayReportViewModel(state, pictures, null, report, b => { }, () => false, () => { }, () => { }), width, height, "the away report", root =>
            {
                Button open = Layout.Descendants(root).OfType<Button>().First(b => (string)b.Content == "REPORT");
                Assert.True(Layout.Shown(open) && Math.Abs(open.ActualHeight - 22) < 0.5, $"REPORT on the paper ({open.ActualHeight:0} high)");
                // (Each war-will row inside the paper: the bar takes what is left, its change and sign whole.)
                var scroll = (ScrollViewer)root.FindName("AwayScroll");
                double right = scroll.TranslatePoint(new Point(scroll.ViewportWidth, 0), root).X;
                var bars = Layout.Descendants(root).OfType<Grid>().Where(g => Math.Abs(g.Height - 14) < 0.1 && Grid.GetColumn(g) == 1).ToList();
                Assert.True(bars.Count == report.WarWill.Count && bars.Count > 0 && bars.All(b => b.ActualWidth > 30), $"at {width}: the bars {string.Join(", ", bars.Select(b => b.ActualWidth.ToString("0")))}");
                foreach (Grid bar in bars)
                {
                    var row = (Grid)VisualTreeHelper.GetParent(bar);
                    TextBlock delta = row.Children.OfType<TextBlock>().Single(b => Grid.GetColumn(b) == 3);
                    double end = delta.TranslatePoint(new Point(delta.ActualWidth, 0), root).X;
                    Assert.True(end <= right + 0.5 && delta.ActualWidth >= delta.DesiredSize.Width - 0.5, $"at {width}: the change {delta.Text} ends at {end:0} of {right:0}");
                }
            });
        NothingLogged("the windows laid out");
    }

    // Every {Binding a.b} of the papers' window and of the away report (with PaperStyles' templates and styles) is a public property of the
    // model it binds to, each element read against its own data context: the window's model at the root, each item template against its items'
    // type, a style's DataTrigger against its element's; and no colour of their own in the view models.
    public static void EveryBindingOfThePapersExists()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "PaperStyles.xaml"))).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var missing = new List<string>();
        var templates = new HashSet<string>();
        var seen = new HashSet<string>();

        Type Resolve(Type at, string path, string where)
        {
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at?.Name})");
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
        XElement Template(string key) => styles.Elements().FirstOrDefault(e => e.Name.LocalName == "DataTemplate" && Key(e) == key);

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources") || at == null)
                return;
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where);
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement template = key.Length > 0 ? Template(key) : e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    if (template != null)
                    {
                        templates.Add(key.Length > 0 ? key : $"{where}/{path}");
                        foreach (XElement child in template.Elements())
                            Walk(child, ItemOf(type), $"{where}/{path}[]");
                    }
                }
            }
            // A style of PaperStyles' with DataTriggers: read against this element's context.
            string style = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Style")?.Value);
            XElement shared = styles.Elements().FirstOrDefault(s => s.Name.LocalName == "Style" && Key(s) == style);
            foreach (XElement trigger in shared?.Descendants().Where(d => d.Name.LocalName == "DataTrigger") ?? Enumerable.Empty<XElement>())
                Resolve(context, PathOf(trigger.Attribute("Binding")?.Value), $"{where}/{local} {style}");
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        foreach (Type model in new[] { typeof(BriefingViewModel), typeof(SitrepViewModel), typeof(OutcomeViewModel), typeof(PeaceViewModel) })
            Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Report", "Paper.xaml"))).Root, model, $"Paper.xaml ({model.Name})");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Report", "AwayReport.xaml"))).Root, typeof(AwayReportViewModel), "AwayReport.xaml");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string bound in new[] { "BriefingViewModel.Tone", "OutcomeViewModel.Waiting", "PeaceViewModel.MainCommand", "SitrepViewModel.NoteTip", "AwayReportViewModel.Tone",
                     "WillRow.Ours", "WillRow.MarkShare", "AwayReportViewModel.DepartmentVisibility", "BattleRow.CanOpen", "BattleRow.OpenTip", "LossRow.Icon", "LossRow.Line", "AwayReportViewModel.OurLosses" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(templates.Contains("PaperLoss") && templates.Contains("PaperLine"), $"(the shared templates read: {string.Join(", ", templates)})");
        // (No colour of their own: the shared brushes pick them by Tone.)
        foreach (string file in new[] { "PaperViewModel.cs", "BriefingViewModel.cs", "SitrepViewModel.cs", "OutcomeViewModel.cs", "PeaceViewModel.cs", "AwayReportViewModel.cs" })
            Assert.True(!File.ReadAllText(Path.Combine(ui, "Report", file)).Contains("Color.FromArgb"), $"{file}: no colour of its own");
        foreach (string gone in new[] { "Briefing.xaml", "Sitrep.xaml", "Outcome.xaml", "Peace.xaml" })
            Assert.True(!File.Exists(Path.Combine(ui, "Report", gone)), $"{gone}: one template now");
    }
}
