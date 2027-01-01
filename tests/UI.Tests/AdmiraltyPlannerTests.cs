using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (Rework G5) The ADMIRALTY window's operation planner over
// the real East Asia 1985 campaign: PLAN OPERATION by post (Theatre Commander, a fleet's post in Career; hidden for a task force's and a
// sector's), the type tiles and the coming ones, each type's targets with the staff's estimate, the phase times' steppers bounded, Place on map
// (the map a stand-in: PlaceOnMap) for a barrier and a submarine hunt only, ISSUE starting a planned operation (PLANNED under way, the button
// greyed one at a time), PROPOSE answered at once in the card (refused, the draft stays; approved, under way with the answer above it), More
// time and Call off (asked in Career), Change on a staff offer (its type fixed, the staff's pick marked, ACCEPT as changed); idle ticks rebuild
// nothing and allocate nothing; the window laid out with the planner open at its real bounds; nothing logged.
internal static class AdmiraltyPlannerTests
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

        public ImageSource PlayerPortrait(CampaignState state) => null;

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
            Assert.True(mask.Length == width * height && mask.Any(k => k == StartMap.Sea), "(the chart's mask: sea)");
            return _image;
        }

        public void Alert(string message) => Alerts.Add(message);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    // A running campaign, the board quiet (no offer of its own coming): Theatre Commander, or Career at `level`'s post.
    private static CampaignSim NewSim(CommandLevel? career = null)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        if (career is CommandLevel level)
        {
            state.Mode = CampaignMode.Career;
            state.Command.Sync(state);
        }
        Run(sim, 30);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        if (career is CommandLevel at)
        {
            CommandTree tree = state.Command;
            CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => state.TaskForces.Any(t => t.Ships.Count > 0 && tree.FleetOf(tree.NodeOf(t.Id)) == f));
            CommandNode post = at == CommandLevel.Fleet ? fleet
                : at == CommandLevel.Sector ? tree.SectorsOf(fleet).OrderBy(s => s.Id).First()
                : tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 0));
            state.CareerProgress.Rank = at == CommandLevel.Fleet ? 3 : at == CommandLevel.Sector ? 2 : 0;
            Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, "(his post)");
            Promotions.Tick(state, sim.Catalog);
        }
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

    private static PlanTypeTile Tile(AdmiraltyViewModel model, OperationTemplate type) => model.Planner.Types.Single(t => t.Template == type);

    private static void Choose(AdmiraltyViewModel model, OperationTemplate type)
    {
        PlanTypeTile tile = Tile(model, type);
        Assert.True(tile.Enabled, $"({tile.Name} has targets)");
        tile.Command.Execute(null);
        Assert.True(tile.On && model.Planner.Types.Count(t => t.On) == 1, $"({tile.Name} chosen)");
    }

    // A sea point near a group of his (his command's in Career), for the area placed.
    private static GeoPoint NearOurs(CampaignSim sim, double nm = 20)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count >= 3 && Career.Commands(state, t))
            .OrderByDescending(t => t.Ships.Count).First();
        GeoPoint at = GeoPoint.Offset(group.Position, 180, nm);
        return sim.Nav.TrySnapToSea(at, out GeoPoint sea) ? sea : at;
    }

    // ---- Theatre Commander ----

    public static void MultiplayerAnOldPhaseCannotChooseTheNextDraftOrAnAlreadyFriendlyPort()
    {
        foreach (bool guest in new[] { false, true })
        {
            var pair = new SharedMapFixture(NewSim(), NewSim());
            var pictures = new Pictures();
            var board = new AdmiraltyViewModel(guest ? pair.Guest : pair.Host, pictures, t => { }, _ => { });
            int placements = 0;
            board.PlaceOnMap = pick => { placements++; return null; };
            Ticks(board, 2);
            board.PlanSwitch.Command.Execute(null);
            Choose(board, OperationTemplate.Barrier);
            var place = board.Planner.Targets.First().PlaceCommand;
            var old = board.Planner.Phases.First();
            Choose(board, OperationTemplate.AswArea);
            double hours = board.PlanningDraft.Phases[0].DurationHours;
            old.MoreCommand.Execute(null);
            old.PlaceCommand.Execute(null);
            place.Execute(null);
            Assert.True(placements == 0 && board.PlanningDraft.Phases[0].DurationHours == hours, "stale target and phase");
            board.Planner.Phases[0].PlaceCommand.Execute(null);
            Assert.True(placements == 1, "place the live target");
            Choose(board, OperationTemplate.Blockade);
            var state = pair.Host.State;
            string port = board.PlanningDraft.Target.BaseId;
            var next = state.NextPlanned;
            int count = state.Operations.Count;
            state.SetOwner(port, state.PlayerSideId);
            board.Planner.IssueCommand.Execute(null);
            if (guest) pair.Receive(refused: true);
            pair.Sync(presented: board.Refresh);
            Assert.True(state.Operations.Count == count && state.NextPlanned == next && pictures.Alerts.Count != 0,
                "a blockade cannot target a friendly port or spend the planning window");
        }
    }

    public static void MultiplayerBoardsShareTheActualNextOfferTimeWhilePaused()
    {
        var host = NewSim();
        // The opening half hour can generate offers. Exercise the actual
        // empty board independent of the opening roll.
        host.State.AdmiraltyOrders.Clear();
        host.State.Operations.Clear();
        var pair = new SharedMapFixture(host, NewSim());
        var home = new AdmiraltyViewModel(pair.Host, new Pictures(), _ => { }, _ => { });
        var away = new AdmiraltyViewModel(pair.Guest, new Pictures(), _ => { }, _ => { });
        var s = pair.Host.State;
        string last = null;
        foreach (int hours in new[] { 6, 13 })
        {
            s.NextOperation = s.Now.AddHours(hours);
            pair.Sync();
            home.Refresh();
            away.Refresh();
            Assert.True(home.Offers.Count == 0 && away.Offers.Count == 0, "both boards have no open offers");
            Assert.True(pair.Guest.State.NextOperation == s.NextOperation, "next offer date replicated");
            Assert.True(home.NoOffers != last, "host refreshes the timestamp at a fixed campaign minute");
            Assert.True(home.NoOffers == away.NoOffers && away.NoOffers.Contains(TimeText.At(s.NextOperation, s.Now)),
                "paused offer time matches on both boards");
            last = home.NoOffers;
        }
    }

    public static void MultiplayerPlacedOrdersKeepThePointAfterReselection()
    {
        foreach (var type in new[] { OperationTemplate.Barrier, OperationTemplate.AswArea })
        {
            var sim = NewSim();
            GuestProjection.UseDirectCommand(sim);
            var link = new CampaignLink(sim);
            var guest = new MapClient();
            guest.Receive(link.Capture("Map", true, 0), true);
            var display = NewSim();
            GuestProjection.UseDirectCommand(display);
            display.GuestView = true;
            display.RemoteSeat = guest;
            MapRequest request = null;
            display.SubmitOrder = r => request = r;
            var model = new AdmiraltyViewModel(display, new Pictures(), t => { }, g => { });
            PlanPlacing pick = null;
            model.PlaceOnMap = p => { pick = p; return null; };
            Ticks(model, 3);
            model.PlanSwitch.Command.Execute(null);
            Choose(model, type);
            var card = model.Planner;
            card.Phases[0].PlaceCommand.Execute(null);
            Assert.True(pick != null && pick.Place(NearOurs(display)), "place a guest area");
            var shown = model.PlanningDraft.Phases[0].Area;
            card.Targets[0].SelectCommand.Execute(null);
            Assert.True(model.PlanningDraft.Phases[0].Area.Equals(shown), "preview survived reselection");
            card.IssueCommand.Execute(null);
            Assert.True(request != null && link.Handle(request, "Map").Error == null, "guest plan issued");
            var op = sim.State.Operations.Single(o => o.Planned);
            Assert.True(GeoPoint.DistanceNm(sim.Admiralty.PhasesOf(op).First().Area, shown) < 0.01,
                "host uses the point the guest saw");
        }
    }

    public static void TheatreCommanderPlansAndIssues()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        var placings = new List<PlanPlacing>();
        model.PlaceOnMap = request =>
        {
            placings.Add(request);
            return null;
        };
        Ticks(model, 3);
        // PLAN OPERATION: shown in Theatre Commander, not on, its rule as its tip.
        Assert.True(model.PlanSwitch.Visibility == Visibility.Visible && model.PlanSwitch.Enabled && !model.PlanSwitch.On && model.PlanSwitch.Tip.Contains("one at a time"),
                    $"the PLAN button in Theatre Commander: {model.PlanSwitch.Visibility}, {model.PlanSwitch.Tip}");
        Assert.True(model.Planner.Visibility == Visibility.Collapsed && model.BriefShownVisibility == Visibility.Visible, "the planner closed at first");
        Idle(model, pictures, "the Orders tab, planner closed");

        model.PlanSwitch.Command.Execute(null);
        PlanCard card = model.Planner;
        Assert.True(model.Planning && card.Visibility == Visibility.Visible && model.BriefShownVisibility == Visibility.Collapsed && model.PlanSwitch.On, "the planner opened, the briefing put aside, the button orange");
        // The tiles: the board's four, the planner's four; a barrier and a hunt always (a point he places); a greyed one says why.
        // ((Rework G7) Land strike a live one-phase tile, out of the coming row.)
        Assert.True(card.Types.Select(t => t.Name).SequenceEqual(new[] { "Sea control", "Amphibious · port or beach", "Convoy run", "Fleet action", "Blockade a port", "Close a strait / barrier",
                        "Raid an enemy port's lanes", "Hunt submarines in an area", "Land strike", "Front support", "Ivy Bells · tap a cable", "SEAL insertion · a team ashore" }), $"the twelve tiles: {string.Join(", ", card.Types.Select(t => t.Name))}");
        Assert.True(Tile(model, OperationTemplate.Barrier).Enabled && Tile(model, OperationTemplate.AswArea).Enabled && Tile(model, OperationTemplate.Barrier).Count == "1 phase",
                    "a barrier and a submarine hunt can always be planned");
        // ((Rework G8) An insertion's or a tap's own rule: "not now".)
        Assert.True(card.Types.Where(t => !t.Enabled).All(t => t.Tip.EndsWith(".") && (t.Count.StartsWith("no ") || t.Count == "not now")), $"a greyed tile says why: {string.Join(", ", card.Types.Where(t => !t.Enabled).Select(t => $"{t.Name}={t.Count}"))}");
        Assert.True(card.Types.Count(t => t.On) == 1 && card.Types.First(t => t.Enabled).On, "the first type that can be planned chosen");
        // ((Rework G8) The SEAL insertion was the last to come: no coming row is drawn.)
        Assert.True(card.Coming.Count == 0 && card.ComingVisibility == Visibility.Collapsed, "no coming special operation left");
        Assert.True(card.IssueText == "ISSUE" && card.IssueEnabled && card.Foot.Contains("one at a time") && card.Heading == "Plan an operation", $"ISSUE: {card.IssueText}");
        Idle(model, pictures, "the planner open");

        // Each type with targets: its list (distance, ships in time, the staff's mark), a draft on the first, its chart numbered.
        foreach (PlanTypeTile tile in card.Types.Where(t => t.Enabled).ToList())
        {
            tile.Command.Execute(null);
            Assert.True(card.TargetHead.StartsWith("TARGET · ") && (card.Targets.Count > 0 || card.NoTargetsVisibility == Visibility.Visible), $"{tile.Name}: its targets ({card.Targets.Count})");
            if (card.Targets.Count == 0)
                continue;
            PlanTargetRow first = card.Targets[0];
            Assert.True(first.Selected && card.Targets.Count(r => r.Selected) == 1 && card.DraftVisibility == Visibility.Visible && card.Name.StartsWith("Operation ")
                        && card.Kind.Contains("your plan, not yet issued") && card.Phases.Count == model.PlanningDraft.Phases.Count, $"{tile.Name}: the first target's draft");
            // ((Rework G7) A land strike's reach is in aircraft and missiles.)
            // ((Rework G10) A front's in aircraft too, its chart the line and no numbered rings.)
            bool front = tile.Template == OperationTemplate.FrontSupport, strike = tile.Template == OperationTemplate.LandStrike || front;
            Assert.True(card.Targets.All(r => r.PlaceVisibility == Visibility.Visible ? r.InTimeVisibility == Visibility.Collapsed : strike ? r.InTime.Contains("aircraft") : r.InTime.EndsWith(" in time")),
                        $"{tile.Name}: ships in time on each row (a point placed: Place on map)");
            Assert.True(card.Targets.All(r => !(r.ShortVisibility == Visibility.Visible && r.WarnVisibility == Visibility.Visible) && (r.ShortVisibility != Visibility.Visible || strike || r.MarkTip.Contains("needed"))),
                        $"{tile.Name}: one mark at most, a short one says how short");
            // ((Rework G11, Ivy Bells) A cable tap pays and costs nothing but what it tells.)
            bool tap = tile.Template == OperationTemplate.CableTap;
            Assert.True((strike || tap ? card.Estimate.EndsWith(".") : card.Estimate.Contains("of your ships can be there in time"))
                        && (tap ? card.Reward == Admiralty.TapReward && card.IfFailed.Contains("costs nothing") : card.Reward.Contains("renown") && card.IfFailed.Contains("Calling it off costs the same"))
                        && card.Deadline.Contains("in all"), $"{tile.Name}: the facts ({card.Estimate} / {card.Reward})");
            Assert.True(card.ChartVisibility == Visibility.Visible ? (front ? card.Areas.Count == 0 && card.ChartTargets.Count > 0 : card.Areas.Count > 0 && card.Areas.All(a => a.Size >= 18)) : card.NoChartVisibility == Visibility.Visible, $"{tile.Name}: its chart");
            // Place on map only for a barrier's and a hunt's area: never a blockade's.
            for (int i = 0; i < card.Phases.Count; i++)
                Assert.True((card.Phases[i].PlaceVisibility == Visibility.Visible) == model.PlanningDraft.Placeable(i)
                            && !(model.PlanningDraft.Phases[i].Kind == OrderKind.Blockade && card.Phases[i].PlaceVisibility == Visibility.Visible), $"{tile.Name}: phase {i + 1}'s Place on map");
            if (card.Targets.Count > 1)
            {
                card.Targets[1].SelectCommand.Execute(null);
                Assert.True(card.Targets[1].Selected && !card.Targets[0].Selected && model.PlanningDraft.Target == card.Targets[1].Target, $"{tile.Name}: another target chosen");
            }
        }

        // The steppers: bounded half to double the standard, the same pay; greyed at a bound.
        Choose(model, Tile(model, OperationTemplate.Blockade).Enabled ? OperationTemplate.Blockade : OperationTemplate.Barrier);
        PlanDraft draft = model.PlanningDraft;
        PlanPhaseRow row = card.Phases[0];
        int pay = draft.Phases[0].RewardPoints;
        (double least, double most) = sim.Admiralty.HoursBounds(draft, 0);
        Assert.True(row.StepVisibility == Visibility.Visible && row.CanLess && row.CanMore && row.Range.EndsWith("same pay") && row.Value == AdmiraltyViewModel.Span(draft.Standard[0]),
                    $"the stepper at the standard: {row.Value}, {row.Range}");
        for (int i = 0; i < 40; i++)
            row.MoreCommand.Execute(null);
        Assert.True(!row.CanMore && row.CanLess && Math.Abs(draft.Phases[0].DurationHours - most) < 0.01 && row.Value == AdmiraltyViewModel.Span(most) && row.MoreTip.StartsWith("At its most"),
                    $"at most double: {row.Value}");
        for (int i = 0; i < 40; i++)
            row.LessCommand.Execute(null);
        Assert.True(!row.CanLess && row.CanMore && Math.Abs(draft.Phases[0].DurationHours - least) < 0.01 && draft.Phases[0].RewardPoints == pay && card.Deadline.Contains(AdmiraltyViewModel.Span(least)),
                    $"at least half (a hold's own hours), the same pay: {row.Value}, {card.Deadline}");

        // A barrier placed on the map: the window put away (the stand-in), the staff's point and the type's radius handed over, the draft placed.
        Choose(model, OperationTemplate.Barrier);
        draft = model.PlanningDraft;
        Assert.True(card.Targets.Count == 1 && card.Targets[0].PlaceVisibility == Visibility.Visible && card.Phases[0].PlaceVisibility == Visibility.Visible, "a barrier's point is placed");
        GeoPoint staff = draft.Phases[0].Area;
        card.Phases[0].PlaceCommand.Execute(null);
        Assert.True(placings.Count == 1 && placings[0].RadiusNm == draft.Phases[0].AreaNm && GeoPoint.DistanceNm(placings[0].Staff, staff) < 0.01 && placings[0].What == "the barrier"
                    && placings[0].Heading.StartsWith("PLACING · OPERATION ") && placings[0].Heading.EndsWith("PHASE 1"), $"Place on map: {placings.FirstOrDefault()?.Heading}");
        GeoPoint near = NearOurs(sim);
        int charts = pictures.Charts;
        Assert.True(placings[0].Place(near) && GeoPoint.DistanceNm(draft.Phases[0].Area, near) < 20 && pictures.Charts == charts + 1 && card.Phases[0].Title.StartsWith("Barrier"),
                    $"placed: {draft.Phases[0].Title} at {draft.Phases[0].Area.Lat:0.0},{draft.Phases[0].Area.Lon:0.0}");
        // Without the map: said.
        Func<PlanPlacing, string> map = model.PlaceOnMap;
        model.PlaceOnMap = null;
        card.Phases[0].PlaceCommand.Execute(null);
        Assert.True(pictures.Alerts.LastOrDefault() == "The map can't take an area now.", "no map: said");
        model.PlaceOnMap = map;
        Idle(model, pictures, "the barrier placed");

        // ISSUE: under way at once, planned, selected with its briefing; one at a time.
        string name = sim.Admiralty.NextName(state.PlayerSideId);
        card.IssueCommand.Execute(null);
        AdmiraltyOperation op = state.Operations.SingleOrDefault(o => o.Planned);
        Assert.True(op != null && op.Status == OrderStatus.Active && op.Name == name, $"issued: {op?.Name} {op?.Status}");
        Assert.True(!model.Planning && card.Visibility == Visibility.Collapsed && model.BriefShownVisibility == Visibility.Visible && model.SuperiorAnswer.Visibility == Visibility.Collapsed,
                    "the planner put away, no answer in Theatre Commander");
        OrderCard under = model.UnderWay.Single(c => c.Operation == op);
        Assert.True(under.Selected && under.PlannedVisibility == Visibility.Visible && model.Brief.Title == $"Operation {op.Name}", $"under way, PLANNED, its briefing: {model.Brief.Title}");
        Assert.True(model.PlanSwitch.Visibility == Visibility.Visible && !model.PlanSwitch.Enabled && model.PlanSwitch.Tip.Contains("One planned operation at a time"),
                    $"one at a time: {model.PlanSwitch.Tip}");
        Assert.True(model.Offers.Concat(model.UnderWay).Where(c => c.Operation?.Planned != true).All(c => c.PlannedVisibility == Visibility.Collapsed), "PLANNED only on his own");

        // More time once (its cost said), "+N h given" on the phase; Call off at the cost of failing.
        Assert.True(model.Brief.ChangesVisibility == Visibility.Visible && model.Brief.MoreTimeText == "More time" && model.Brief.CallOffText == "Call off" && model.Brief.MoreTimeEnabled
                    && model.Brief.MoreTimeTip.Contains("half its time again") && model.Brief.CallOffTip.Contains("costs as failing") && model.Brief.ChangeVisibility == Visibility.Collapsed,
                    $"More time and Call off: {model.Brief.MoreTimeTip} / {model.Brief.CallOffTip}");
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(op).First(p => p.Status == OrderStatus.Active);
        DateTime due = phase.Deadline;
        model.Brief.MoreTimeCommand.Execute(null);
        Assert.True(phase.MoreTimeGiven && phase.Deadline > due && !model.Brief.MoreTimeEnabled && model.Brief.MoreTimeTip.StartsWith("Given once for this phase")
                    && model.Brief.Phases[0].Extra.Contains("h given"), $"more time given: {model.Brief.Phases[0].Extra}, {model.Brief.MoreTimeTip}");
        Idle(model, pictures, "more time given");
        model.Brief.CallOffCommand.Execute(null);
        Assert.True(op.Status == OrderStatus.Failed && model.UnderWay.All(c => c.Operation != op) && !model.PlanSwitch.Enabled && model.PlanSwitch.Tip.Contains("One planned operation a day"),
                    $"called off: {op.Status}; the day's limit holds the button: {model.PlanSwitch.Tip}");
        Idle(model, pictures, "called off");
        // The day over: the button comes back by itself, with nothing else changing.
        state.NextPlanned = state.Now;
        Ticks(model, 1);
        Assert.True(model.PlanSwitch.Enabled && model.PlanSwitch.Tip.Contains("at most one a day"), $"a day later: {model.PlanSwitch.Tip}");
        Idle(model, pictures, "a day later");
        // (The barrier's own wait (72 h) still runs: its tile greyed with when it can be planned again; the wait over, the
        // tile comes back by itself.)
        model.PlanSwitch.Command.Execute(null);
        PlanTypeTile barrier = Tile(model, OperationTemplate.Barrier);
        Assert.True(model.Planning && !barrier.Enabled && barrier.Count.StartsWith("after ") && barrier.Tip.StartsWith("One barrier every 72 h: the next not before"),
                    $"the barrier waits: {barrier.Count} / {barrier.Tip}");
        Assert.True(!barrier.On, "not chosen while it waits");
        Idle(model, pictures, "a type waiting");
        state.PlanTypeNext[OperationTemplate.Barrier.ToString()] = state.Now;
        Ticks(model, 1);
        Assert.True(barrier.Enabled && barrier.Count == "1 phase", $"its wait over: {barrier.Count}");
        Idle(model, pictures, "a type's wait over");
        NothingLogged("Theatre Commander's planner");
    }

    // ---- Career ----

    // The PLAN button where the board is: a fleet's post; none for a sector's or a task force's.
    public static void ThePlanButtonFollowsThePost()
    {
        foreach (var (level, shown) in new[] { (CommandLevel.Fleet, true), (CommandLevel.Sector, false), (CommandLevel.TaskForce, false) })
        {
            CampaignSim sim = NewSim(level);
            var pictures = new Pictures();
            var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
            Ticks(model, 3);
            Assert.True((model.PlanSwitch.Visibility == Visibility.Visible) == shown, $"{level}: PLAN OPERATION {(shown ? "shown" : "hidden")} ({model.PlanSwitch.Visibility})");
            Idle(model, pictures, $"career {level}");
            NothingLogged($"career {level}");
        }
    }

    // A fleet's post proposes to headquarters: refused when nothing of his can be there (the answer in the card, the draft kept), approved
    // when it can (under way, the answer above its briefing); then Ask for more time, answered at once.
    public static void CareerProposesAndIsAnsweredInTheCard()
    {
        // Refused: his command down to one ship.
        CampaignSim far = NewSim(CommandLevel.Fleet);
        CampaignState state = far.State;
        var pictures = new Pictures();
        var model = new AdmiraltyViewModel(far, pictures, t => { }, g => { });
        Ticks(model, 3);
        TaskForce keep = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t)).OrderByDescending(t => t.Ships.Count).First();
        state.TaskForces.RemoveAll(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && Career.Commands(state, t) && t != keep);
        while (keep.Ships.Count > 1)
            keep.Ships.RemoveAt(keep.Ships.Count - 1);
        Ticks(model, 1);
        model.PlanSwitch.Command.Execute(null);
        Choose(model, OperationTemplate.Barrier);
        PlanCard card = model.Planner;
        string superior = Career.SuperiorNode(state)?.Commander ?? Career.SuperiorName(state);
        Assert.True(card.IssueText == $"PROPOSE TO {superior.ToUpperInvariant()}" && card.Kind.Contains("to propose to") && card.Reward.Contains("promotion points")
                    && card.IfFailed.Contains("promotion points"), $"PROPOSE: {card.IssueText}, {card.Reward}");
        card.IssueCommand.Execute(null);
        PlanAnswer answer = model.SuperiorAnswer;
        Assert.True(answer.Visibility == Visibility.Visible && answer.Verdict == "NOT APPROVED" && answer.Head == $"{superior.ToUpperInvariant()}'S ANSWER" && answer.Lines.Count > 0
                    && answer.Lines.All(l => l == l.ToUpperInvariant() && char.IsDigit(l[0])) && answer.Subject.StartsWith("YOUR PLAN FOR OPERATION") && answer.Priority.StartsWith("P ")
                    && answer.Name.Length > 0 && answer.Post.Length > 0, $"refused, in the card: {answer.Verdict} / {string.Join(" ", answer.Lines)}");
        Assert.True(model.Planning && card.Visibility == Visibility.Visible && !state.Operations.Any(o => o.Planned), "the draft stays, nothing started");
        Assert.True(state.Messages.Any(m => m.Text.StartsWith(Career.SuperiorName(state))), "and stays as a message");
        // (A staff above a fleet: its nation's flag in the frame.)
        Assert.True(Career.SuperiorNode(state) != null || answer.FlagVisibility == Visibility.Visible && answer.TraitVisibility == Visibility.Collapsed, "a staff's answer: its flag");
        Idle(model, pictures, "a refused proposal");
        // Another target or type: the answer put away.
        card.Targets[0].SelectCommand.Execute(null);
        Assert.True(answer.Visibility == Visibility.Collapsed, "the answer put away with a new draft");
        NothingLogged("a refused proposal");

        // Approved: a barrier by his ships.
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        state = sim.State;
        pictures = new Pictures();
        model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        model.PlaceOnMap = request =>
        {
            request.Place(NearOurs(sim));
            return null;
        };
        Ticks(model, 3);
        model.PlanSwitch.Command.Execute(null);
        Choose(model, OperationTemplate.Barrier);
        card = model.Planner;
        card.Phases[0].PlaceCommand.Execute(null);
        Assert.True(model.PlanningDraft.InReach >= model.PlanningDraft.Needed, $"(his ships in reach: {model.PlanningDraft.InReach} of {model.PlanningDraft.Needed})");
        card.IssueCommand.Execute(null);
        answer = model.SuperiorAnswer;
        AdmiraltyOperation op = state.Operations.SingleOrDefault(o => o.Planned);
        Assert.True(op != null && op.Status == OrderStatus.Active && answer.Visibility == Visibility.Visible && answer.Verdict == "APPROVED" && answer.Subject.Contains(op.Name.ToUpperInvariant()),
                    $"approved: {answer.Verdict} {answer.Subject}");
        Assert.True(!model.Planning && model.BriefShownVisibility == Visibility.Visible && model.Brief.Title == $"Operation {op.Name}" && model.UnderWay.Single(c => c.Operation == op).Selected,
                    "under way, its briefing under the answer");
        // Asked of the superior: more time, answered at once.
        Assert.True(model.Brief.MoreTimeText == "Ask for more time" && model.Brief.CallOffText == "Ask to call off" && model.Brief.CallOffTip.Contains("promotion points"),
                    $"asked in Career: {model.Brief.MoreTimeText}, {model.Brief.CallOffText}");
        model.Brief.MoreTimeCommand.Execute(null);
        Assert.True(answer.Visibility == Visibility.Visible && answer.Verdict == "APPROVED" && answer.Subject.EndsWith("MORE TIME") && sim.Admiralty.PhasesOf(op).First().MoreTimeGiven,
                    $"more time asked: {answer.Subject}");
        Idle(model, pictures, "an approved proposal");
        // Another card selected: the answer put away.
        OrderCard other = model.Offers.Concat(model.UnderWay).FirstOrDefault(c => c.Operation != op);
        if (other != null)
        {
            other.SelectCommand.Execute(null);
            Assert.True(answer.Visibility == Visibility.Collapsed, "the answer put away for another card");
        }
        NothingLogged("an approved proposal");
    }

    // ---- A staff offer changed ----

    public static void MultiplayerSubmittedPlanRemainsThePlanOnScreenUntilItIsConfirmed()
    {
        var pair = new SharedMapFixture(ShipyardViewModelTests.NewSim(), ShipyardViewModelTests.NewSim());
        var panel = new AdmiraltyViewModel(pair.Guest, new Pictures(), t => { }, g => { });
        panel.Refresh();
        panel.PlanSwitch.Command.Execute(null);
        var card = panel.Planner;
        card.Types.Single(t => t.Template == OperationTemplate.Barrier).Command.Execute(null);
        var draft = panel.PlanningDraft;
        var oldButton = card.Phases[0].MoreCommand;
        double submitted = draft.Phases[0].DurationHours;
        card.IssueCommand.Execute(null);
        oldButton.Execute(null);
        card.IssueCommand.Execute(null);
        card.CancelCommand.Execute(null);
        panel.PlanSwitch.Command.Execute(null);
        Assert.True(!card.CanCancel && panel.PlanningDraft == draft, "a submitted plan is not a cancellable draft");
        Assert.True(panel.Planning && !card.IssueEnabled && pair.Sent.Count == 1 &&
            submitted == draft.Phases[0].DurationHours, "late edits cannot change the visible terms");
        pair.Receive();
        Assert.True(panel.Planning && !card.IssueEnabled, "a receipt alone cannot close the planner");
        pair.Sync();
        var op = pair.Host.State.Operations.Single(o => o.Planned && o.Template == OperationTemplate.Barrier);
        Assert.True(!panel.Planning && pair.Host.Admiralty.PhasesOf(op).First().DurationHours == submitted, "same terms applied");
    }

    public static void MultiplayerStaffIssueWaitsForItsOwnAnswerBeforeReportingAClosedOffer()
    {
        foreach (bool changed in new[] { false, true })
        foreach (bool intervening in new[] { false, true })
        {
            var host = NewSim();
            var offer = host.Admiralty.OfferOperation(host.State.PlayerSideId, OperationTemplate.SeaControl);
            Assert.True(offer != null, "staff pick");
            var pair = new SharedMapFixture(host, NewSim());
            var pictures = new Pictures();
            var panel = new AdmiraltyViewModel(pair.Guest, pictures, t => { }, g => { });
            Ticks(panel, 3);
            var offered = panel.Offers.Single(c => c.Operation?.Id == offer.Id);
            offered.SelectCommand.Execute(null);
            panel.Brief.ChangeCommand.Execute(null);
            if (changed) panel.Planner.Phases.First(p => p.CanMore).MoreCommand.Execute(null);
            var submitted = panel.PlanningDraft;
            string name = panel.Planner.Name;
            panel.Planner.IssueCommand.Execute(null);
            if (intervening) Assert.True(host.Admiralty.Decline(offer) == null, "host answered during delivery");
            offered.SelectCommand.Execute(null);
            Assert.True(panel.Planning && panel.PlanningDraft == submitted && pictures.Alerts.Count == 1,
                "another card cannot discard an order in transit");
            pictures.Alerts.Clear();
            pair.Receive(refused: intervening);
            offered.SelectCommand.Execute(null);
            Assert.True(panel.Planning && panel.PlanningDraft == submitted && pictures.Alerts.Count == 1,
                "a receipt still waits for the authoritative view");
            pictures.Alerts.Clear();
            pair.Sync(presented: () =>
            {
                panel.Refresh();
                Assert.True(panel.PlanningDraft == submitted && panel.Planner.Name == name &&
                    pictures.Alerts.Count == 0 && !panel.Planner.CanCancel, "no false refusal during presentation");
            });
            panel.Refresh();
            Assert.True(!panel.Planning && pictures.Alerts.Count == (intervening ? 1 : 0),
                "one notice only for a genuinely competing answer");
            if (!intervening)
            {
                var accepted = host.State.Operations.Single(o => o.Template == offer.Template && o.Status == OrderStatus.Active);
                Assert.True((accepted.Id == offer.Id) == !changed, "keep the unchanged pick and replace only edited terms");
            }
        }
    }

    public static void MultiplayerSailingPlansRecomputeTheSameRouteOnBothSeats()
    {
        foreach (bool remote in new[] { false, true })
        {
            CampaignSim New() => TestWorld.NewSim(c => c.Base("yokosuka").depot = true);
            var host = New();
            var s = host.State;
            var convoy = host.Supply.Sail(s.PlayerSideId, s.Base("yokosuka"), s.Base("guam"), new BaseStock { ShipFuelT = 5000 });
            Assert.True(convoy != null, "sailing convoy");
            convoy.LeavingPortUntil = default;
            var pair = new SharedMapFixture(host, New());
            var model = new AdmiraltyViewModel(remote ? pair.Guest : host, new Pictures(), _ => { }, _ => { });
            Ticks(model, 3);
            model.PlanSwitch.Command.Execute(null);
            const OperationTemplate type = OperationTemplate.ConvoyRun;
            model.Planner.Types.Single(t => t.Template == type).Command.Execute(null);
            model.Planner.Targets.Single(t => t.Target.MoverId == convoy.Id).SelectCommand.Execute(null);
            var draft = model.PlanningDraft;
            Assert.True(Movement.Advance(convoy, 2.0 / 60) > 0, "two minutes at sea");
            s.Now = s.Now.AddMinutes(2);
            var current = host.Admiralty.Draft(type, host.Admiralty.PlanTargets(type).Single(t => t.MoverId == convoy.Id));
            Assert.True(Math.Abs(current.Phases[1].DurationHours - draft.Phases[1].DurationHours) > 0.01, "deadline moved");
            model.Planner.IssueCommand.Execute(null);
            if (remote) pair.Deliver();
            var actual = host.Admiralty.PhasesOf(s.Operations.Single(o => o.Planned && o.Template == type)).ToList();
            Assert.True(actual[0].Area.Equals(current.Phases[0].Area) &&
                actual[1].DurationHours == current.Phases[1].DurationHours, "current geometry and deadline on either seat");
        }
    }

    public static void MultiplayerStaffPlannerTracksTheCurrentOfferUntilTheOtherSeatAnswers()
    {
        foreach (bool accept in new[] { false, true })
        foreach (bool refreshBeforeClick in new[] { false, true })
        {
            var host = NewSim();
            var guest = NewSim();
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            var offer = host.Admiralty.OfferOperation(host.State.PlayerSideId, OperationTemplate.SeaControl);
            Assert.True(offer != null, "staff offer");
            var link = new CampaignLink(host, () => 0);
            var stream = new MapUpdates();
            var projection = new GuestProjection();
            guest.GuestView = true;
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            int sent = 0;
            guest.SubmitOrder = _ => sent++;
            void Sync()
            {
                Assert.True(seat.Apply(stream.Publish(link.Capture("Map", true, 0))), "map");
                projection.Apply(guest, seat.Frame);
                seat.Displayed(seat.Frame);
            }
            Sync();
            var pictures = new Pictures();
            var model = new AdmiraltyViewModel(guest, pictures, t => { }, g => { });
            Ticks(model, 3);
            var selected = model.Offers.Single(c => c.Operation?.Id == offer.Id);
            var original = selected.Operation;
            selected.SelectCommand.Execute(null);
            model.Brief.ChangeCommand.Execute(null);
            var draft = model.PlanningDraft;
            Assert.True(model.Planning && draft != null, "guest changing a real offer");
            link.Refresh(stream, seat.RequestRefresh().SyncId);
            Sync();
            model.Refresh();
            Assert.True(model.Planning && model.PlanningDraft == draft &&
                guest.State.Operations.Single(o => o.Id == offer.Id) != original,
                "replacing the projected objects preserves a current draft");
            Idle(model, pictures, "shared staff draft after repair");
            var issue = model.Planner.IssueCommand;
            Assert.True((accept ? host.Admiralty.Accept(offer) : host.Admiralty.Decline(offer)) == null, "host answer");
            Sync();
            if (refreshBeforeClick) model.Refresh();
            issue.Execute(null);
            Assert.True(!model.Planning && sent == 0 && guest.State.Operations.Single(o => o.Id == offer.Id).Status == offer.Status,
                "a closed plan cannot be submitted before or after panel refresh");
        }
    }

    public static void AStaffOfferIsChangedAndAccepted()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        AdmiraltyOperation offer = sim.Admiralty.OfferOperation(state.PlayerSideId);
        Assert.True(offer != null && offer.Status == OrderStatus.Offered, "(an operation offered)");
        var pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        Ticks(model, 3);
        model.Offers.Single(c => c.Operation == offer).SelectCommand.Execute(null);
        bool changeable = sim.Admiralty.ChangeRefused(offer) == null;
        Assert.True((model.Brief.ChangeVisibility == Visibility.Visible) == changeable && model.Brief.ChangesVisibility == Visibility.Collapsed && model.Brief.ChangeTip.StartsWith("Open the offer"),
                    $"Change on the offer: {model.Brief.ChangeVisibility}");
        Assert.True(changeable, $"(the staff's {offer.Template} can be changed)");
        model.Brief.ChangeCommand.Execute(null);
        PlanCard card = model.Planner;
        Assert.True(model.Planning && card.Heading == "Change the staff's offer" && card.ChangeNote.Contains(offer.Name) && card.FixedVisibility == Visibility.Visible
                    && card.TypesVisibility == Visibility.Collapsed && !model.PlanSwitch.On && card.IssueText == "ACCEPT", $"the change open: {card.Heading}, {card.IssueText}");
        Assert.True(card.Targets.Count > 0 && card.Targets[0].Note.Contains("the staff's pick") && card.Targets[0].Selected, "the staff's pick first, chosen");
        Idle(model, pictures, "a change open");
        // Other times: the staff's beside the changed one.
        PlanPhaseRow timed = card.Phases.FirstOrDefault(p => p.StepVisibility == Visibility.Visible && p.CanMore);
        if (timed != null)
        {
            timed.MoreCommand.Execute(null);
            Assert.True(timed.Range.StartsWith("the staff's: ") && timed.ValueBrush == timed.ValueBorder, $"a changed time, the staff's beside it: {timed.Range}");
        }
        else if (card.Targets.Count > 1)
            card.Targets[1].SelectCommand.Execute(null);
        card.IssueCommand.Execute(null);
        AdmiraltyOperation changed = state.Operations.LastOrDefault(o => o.SideId == state.PlayerSideId && o != offer && o.Template == offer.Template);
        Assert.True(offer.Status != OrderStatus.Offered && changed != null && changed.Status == OrderStatus.Active && !model.Planning
                    && model.UnderWay.Any(c => c.Operation == changed && c.Selected), $"accepted as changed: the offer {offer.Status}, Operation {changed?.Name} {changed?.Status} ({string.Join(" | ", pictures.Alerts)})");
        NothingLogged("a staff offer changed");
    }

    // ((Rework G7) In Career the strike comes from his superior and pays promotion points only.)
    public static void ACareerStrikePaysPromotionPoints()
    {
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        CampaignState state = sim.State;
        BaseDefinition target = state.Definition.bases.First(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) is string owner && owner != state.PlayerSideId);
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(state.PlayerSideId, target, "War plan objective: Okinawa", "Okinawa is the war plan's next objective.");
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Reward == $"+{Admiralty.OrderPoints} promotion points" && card.Chips.Single() == "War plan objective: Okinawa", card.Reward);
        card.SelectCommand.Execute(null);
        Assert.True(model.Brief.Kind == $"STRIKE · from {Career.SuperiorName(state)}", model.Brief.Kind);
        string Value(string label) => model.Brief.Facts.Single(f => f.Label == label).Value;
        Assert.True(Value("REWARD") == $"+{Admiralty.OrderPoints} promotion points" && Value("IF FAILED") == $"−{Admiralty.OrderPoints} promotion points" && Value("IF DECLINED") == $"−{Admiralty.OrderRefusedPoints} promotion points",
                    $"{Value("REWARD")} / {Value("IF FAILED")} / {Value("IF DECLINED")}");
        Assert.True(model.Brief.HowNote.StartsWith("Only strikes by your own command count."), model.Brief.HowNote);
        Assert.True(model.Brief.ReachNote.StartsWith("Only your own command is counted."), model.Brief.ReachNote);
        NothingLogged("a Career strike");
    }

    // ---- ((Rework G) The Orders window's figures in Career: promotion points everywhere; Theatre Commander's as they were ----

    private static AdmiraltyOrder HandMade(CampaignSim sim, OrderKind kind, string title, OrderStatus status)
    {
        CampaignState state = sim.State;
        BaseDefinition sasebo = state.Definition.bases.First(b => b.name == "Sasebo");
        var order = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Kind = kind, Title = title, Briefing = $"{title}: the words.", Status = status, Offered = state.Now, OfferLapses = state.Now.AddHours(12),
            DurationHours = 72, RewardPoints = 60, RewardRenown = 14, PenaltyRenown = 6, Area = new GeoPoint(sasebo.lat, sasebo.lon), AreaNm = 40, Required = 24,
        };
        state.AdmiraltyOrders.Add(order);
        return order;
    }

    private static string FactOf(AdmiraltyViewModel model, string label) => model.Brief.Facts.Single(f => f.Label == label).Value;

    private static bool NoFact(AdmiraltyViewModel model, string label) => model.Brief.Facts.All(f => f.Label != label);

    private static bool NoRenown(AdmiraltyViewModel model) => model.Brief.Facts.All(f => f.Value.IndexOf("renown", StringComparison.OrdinalIgnoreCase) < 0);

    private const string OffersRuleRest = " Of the operations offered together you take one: the others are withdrawn. A counter to an enemy landing stands apart. "
                                          + "Operations run in phases, one after the other: a phase failed fails the operation. "
                                          + "Other orders come from what the Admiralty learns of the enemy, rough and sometimes wrong.";
    private const string OffersRuleHead = "Each offer stays open until its time runs out (a reminder comes 2 hours before). ";

    public static void CareerOrdersAndOperationsReadInPromotionPoints()
    {
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        CampaignState state = sim.State;
        AdmiraltyOrder order = HandMade(sim, OrderKind.Barrier, "Hold the Tsushima Strait", OrderStatus.Offered);
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(state.PlayerSideId, OperationTemplate.SeaControl);
        Assert.True(operation != null && Admiralty.MayRefuse(Career.PlayerNode(state)), "(a board of operations, at a post that may refuse)");
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        Assert.True(model.OffersRule == OffersRuleHead + "Accept: promotion points if carried out, as many lost if not. Turning one down costs promotion points." + OffersRuleRest, model.OffersRule);
        OrderCard orderCard = model.Offers.Single(c => c.Order == order), operationCard = model.Offers.Single(c => c.Operation == operation);
        Assert.True(orderCard.Reward == "+10 promotion points" && operationCard.Reward == "+25 promotion points", $"{orderCard.Reward} / {operationCard.Reward}");

        orderCard.SelectCommand.Execute(null);
        Assert.True(FactOf(model, "REWARD") == "+10 promotion points" && FactOf(model, "IF FAILED") == "−10 promotion points" && FactOf(model, "IF DECLINED") == "−2 promotion points" && NoRenown(model),
                    string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}")));
        operationCard.SelectCommand.Execute(null);
        Assert.True(FactOf(model, "REWARD") == "+25 promotion points" && FactOf(model, "IF FAILED") == "−25 promotion points"
                    && FactOf(model, "IF DECLINED") == "−5 promotion points if none of the operations offered is taken" && NoRenown(model), string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}")));
        // A counter to a landing stands apart.
        operation.Template = OperationTemplate.CounterLanding;
        orderCard.SelectCommand.Execute(null);
        operationCard.SelectCommand.Execute(null);
        Assert.True(FactOf(model, "IF DECLINED") == "−5 promotion points", FactOf(model, "IF DECLINED"));
        operation.Template = OperationTemplate.SeaControl;

        Assert.True(AdmiraltyViewModel.Row(sim, order, null, null, null, null).Reward == "+10 promotion points; failing costs 10", AdmiraltyViewModel.Row(sim, order, null, null, null, null).Reward);
        Assert.True(AdmiraltyViewModel.Row(sim, null, operation, null, null, null).Reward == "+25 promotion points; failing costs 25", AdmiraltyViewModel.Row(sim, null, operation, null, null, null).Reward);

        // Under way and past: REWARD and IF FAILED still, no IF DECLINED.
        orderCard.SelectCommand.Execute(null);
        model.Brief.AcceptCommand.Execute(null);
        Ticks(model, 2);
        Assert.True(order.Status == OrderStatus.Active && FactOf(model, "REWARD") == "+10 promotion points" && FactOf(model, "IF FAILED") == "−10 promotion points" && NoFact(model, "IF DECLINED") && NoRenown(model),
                    string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}")));
        order.Status = OrderStatus.Failed;
        Ticks(model, 2);
        model.Past.Single(c => c.Order == order).SelectCommand.Execute(null);
        Assert.True(FactOf(model, "DEADLINE") == "Failed" && FactOf(model, "REWARD") == "+10 promotion points" && FactOf(model, "IF FAILED") == "−10 promotion points" && NoFact(model, "IF DECLINED"),
                    string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}")));
        NothingLogged("Career's orders");
    }

    // The landing whose strike phase failed: an operation pays the same 25 ("left to earn" is Theatre Commander's).
    public static void ACareerOperationThatLostItsStrikePhasePaysTheSame()
    {
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(sim.State.PlayerSideId, OperationTemplate.SeaControl);
        Assert.True(sim.Admiralty.Accept(operation) == null, "(accepted)");
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).First();
        phase.Optional = true;
        phase.Status = OrderStatus.Failed;
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        model.UnderWay.Single(c => c.Operation == operation).SelectCommand.Execute(null);
        Assert.True(sim.Admiralty.StrikePhaseLost(operation) != null && FactOf(model, "REWARD") == "+25 promotion points" && FactOf(model, "IF FAILED") == "−25 promotion points" && NoRenown(model),
                    string.Join("; ", model.Brief.Facts.Select(f => $"{f.Label}={f.Value}")));
    }

    // A post that cannot refuse (his offers still open as he is sent down to a task force), or none: no IF DECLINED at all, a land strike's neither, its DEFENCES kept.
    public static void NoIfDeclinedAtAPostThatCannotRefuse()
    {
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        CampaignState state = sim.State;
        AdmiraltyOrder order = HandMade(sim, OrderKind.Barrier, "Hold the Tsushima Strait", OrderStatus.Offered);
        BaseDefinition target = state.Definition.bases.First(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) is string owner && owner != state.PlayerSideId);
        AdmiraltyOrder strike = sim.Admiralty.OfferStrike(state.PlayerSideId, target, "War plan objective: Okinawa", "Okinawa is the war plan's next objective.");
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        void Check(string when, bool refuses)
        {
            model.Offers.Single(c => c.Order == order).SelectCommand.Execute(null);
            Assert.True(FactOf(model, "REWARD") == "+10 promotion points" && NoFact(model, "IF DECLINED") != refuses && NoRenown(model), $"{when}: {string.Join("; ", model.Brief.Facts.Select(f => f.Label))}");
            model.Offers.Single(c => c.Order == strike).SelectCommand.Execute(null);
            Assert.True(model.Offers.Single(c => c.Order == strike).Reward == "+10 promotion points", $"{when}: the card");
            Assert.True(model.Brief.Facts.Select(f => f.Label).SequenceEqual(refuses ? new[] { "DEADLINE", "REWARD", "IF FAILED", "OFFER OPEN UNTIL", "IF DECLINED", "DEFENCES" } : new[] { "DEADLINE", "REWARD", "IF FAILED", "OFFER OPEN UNTIL", "DEFENCES" }) && NoRenown(model),
                        $"{when}: {string.Join(", ", model.Brief.Facts.Select(f => f.Label))}");
        }
        Check("a fleet's post", refuses: true);
        CommandTree tree = state.Command;
        state.CareerProgress.Rank = 0;
        Assert.True(Career.SetPlayerNode(state, tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 0)), tell: false) == null, "(sent down)");
        Assert.True(!Admiralty.MayRefuse(Career.PlayerNode(state)), "(a post that cannot refuse)");
        Check("a task force's post", refuses: false);
        tree.PlayerNodeId = 0;
        Assert.True(Career.PlayerNode(state) == null, "(no post)");
        Check("no post", refuses: false);
        NothingLogged("no refusal");
    }

    public static void TheatreCommandersOrdersKeepTheirRenown()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        AdmiraltyOrder order = HandMade(sim, OrderKind.Barrier, "Hold the Tsushima Strait", OrderStatus.Offered);
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(state.PlayerSideId, OperationTemplate.SeaControl);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        int renown = phases.Sum(p => p.RewardRenown) + operation.BonusRenown, points = phases.Sum(p => p.RewardPoints) + operation.BonusPoints;
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        Assert.True(model.OffersRule == OffersRuleHead + "Accept: points and renown if done in time, renown lost if not. Decline at no cost." + OffersRuleRest, model.OffersRule);
        OrderCard orderCard = model.Offers.Single(c => c.Order == order), operationCard = model.Offers.Single(c => c.Operation == operation);
        Assert.True(orderCard.Reward == "+14 renown · +60 pts" && operationCard.Reward == $"+{renown} renown · +{points} pts", $"{orderCard.Reward} / {operationCard.Reward}");
        orderCard.SelectCommand.Execute(null);
        Assert.True(FactOf(model, "REWARD") == "+14 renown · +60 points" && FactOf(model, "IF FAILED") == "−6 renown" && FactOf(model, "IF DECLINED") == "no cost", FactOf(model, "REWARD"));
        operationCard.SelectCommand.Execute(null);
        Assert.True(FactOf(model, "REWARD") == $"+{renown} renown · +{points} points" && FactOf(model, "IF FAILED") == $"−{operation.PenaltyRenown} renown" && FactOf(model, "IF DECLINED") == "no cost", FactOf(model, "REWARD"));
        Assert.True(AdmiraltyViewModel.Row(sim, order, null, null, null, null).Reward == "+60 points, +14 renown; failing costs 6 renown", "the order's row");
        Assert.True(AdmiraltyViewModel.Row(sim, null, operation, null, null, null).Reward == $"+{points} points, +{renown} renown in all; failing costs {operation.PenaltyRenown} renown", "the operation's row");
        NothingLogged("Theatre Commander's orders");
    }

    // ---- The window laid out with the planner open (and the answer card), at its real bounds ----

    public static void ThePlannerLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
        foreach (string at in new[] { "plan", "career", "change" })
        {
            CommandLevel? mode = at == "career" ? CommandLevel.Fleet : null;
            CampaignSim sim = NewSim(mode);
            var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
            Ticks(model, 2);
            if (at == "change")
            {
                // (A staff offer changed: the type fixed, the targets the column's width.)
                AdmiraltyOperation offer = sim.Admiralty.OfferOperation(sim.State.PlayerSideId);
                Ticks(model, 1);
                model.Offers.Single(c => c.Operation == offer).SelectCommand.Execute(null);
                model.Brief.ChangeCommand.Execute(null);
                Assert.True(model.Planning && model.Planner.FixedVisibility == Visibility.Visible, "(the change open)");
            }
            else
                model.PlanSwitch.Command.Execute(null);
            OperationTemplate type = model.PlanningDraft?.Template ?? Admiralty.PlanTypes[0];
            if (mode != null)
            {
                // (The answer card over the draft: a proposal refused for want of ships.)
                CampaignState state = sim.State;
                state.TaskForces.RemoveAll(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && Career.Commands(state, t));
                model.Planner.IssueCommand.Execute(null);
                Assert.True(model.SuperiorAnswer.Visibility == Visibility.Visible && model.Planning, "(the answer card over the draft)");
            }
            foreach (var (width, height) in Layout.WindowSizes)
            {
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                Layout.Settle(view, root, ref time);
                string where = $"the planner ({at}) at {width} x {height}";
                Layout.Check(root, where);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "BodyScroll", "OrdersSideScroll" }), $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                Button issue = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.Planner.IssueCommand);
                Button plan = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.PlanSwitch.Command);
                Point corner = issue.TranslatePoint(new Point(0, 0), root);
                Assert.True(Layout.Shown(issue) && Layout.Shown(plan) && corner.X + issue.ActualWidth <= width + 1 && corner.Y + issue.ActualHeight <= height + 1,
                            $"{where}: ISSUE under the column's scroll, in the window ({corner.X:0},{corner.Y:0}), PLAN OPERATION shown");
                Assert.True(Layout.Descendants(root).OfType<Button>().Count(b => Layout.Shown(b) && model.Planner.Types.Any(t => t.Command == b.Command)) == (at == "change" ? 0 : Admiralty.PlanTypes.Length),
                            $"{where}: every tile (none on a change: the type fixed)");
            }
            NothingLogged($"the planner laid out ({at}, {type})");
        }
    }
}
