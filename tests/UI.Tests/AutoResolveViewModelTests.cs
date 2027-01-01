using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Contact;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q3.3, the rule for every Q item) The battle flow's odds window (Contact/AutoResolve.xaml):
// the real AutoResolveViewModel over a real contact of the live East Asia 1985 campaign under the fog of war (the game's 1985 unit snapshot):
// our group of four meeting an enemy group identified, one seen but not identified and one unseen (no contact), the plan made by the
// campaign's own Battles.Plan and the odds by CampaignUI's own Assumed / WithOthers / AutoResolveOdds.Work. The work run frame by frame to
// its end with the clock held, the texts asserted exactly (working → the figures and the verdict); Fight to the end toggled (worked out again,
// then cached both ways); Back and RESOLVE through their commands (RESOLVE with the deployment unchanged → resolve, changed → again; RESOLVE
// while working drops the work); closed and reopened; idle ticks change and allocate nothing; fog honesty (nothing of the unidentified and
// unseen groups' classes shown); nothing logged (Noesis's own log too). The window laid out by the game's Noesis at the strip windows' least
// and largest bounds (1100 x 560, 1824 x 900), at its own size at 1080p and at 150 % UI scale; every binding (with the shared styles put in)
// a public member of the type it binds to.
internal static class AutoResolveViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public readonly List<string> Opened = new List<string>();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null || StableHash.Of(unitIni) % 5 == 0 ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => StableHash.Of(unitIni) % 7 != 0;
        public void OpenReference(string unitIni) => Opened.Add(unitIni);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);
    private static readonly GeoPoint Point = new GeoPoint(24.0, 141.0);
    private const string Identified1 = "wp_rkr_kirov", Identified2 = "wp_rkr_slava", Unidentified = "wp_bpk_kresta2", Unseen = "wp_bpk_kara";

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        foreach (var ai in sim.State.AiSides.Values)
            ai.NextPlan = DateTime.MaxValue;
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

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static TaskForce Group(CampaignSim sim, string side, string name, string nation, double eastNm, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = nation, Position = GeoPoint.Offset(Point, 90, eastNm), SpeedKnots = 15 };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", Nation = nation };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    // The contact: our group of four; the enemy's identified group, one seen but not identified, one we have no contact on.
    private sealed class Meeting
    {
        public CampaignSim Sim;
        public BattlePlan Plan;
        public int Seed;
        public BattlePlan Assumed, Others;
        public AutoResolveOdds.Work Start(bool fightToEnd) => new AutoResolveOdds.Work(Assumed, Others, Sim.Catalog, Seed, fightToEnd);
    }

    private static Meeting Meet()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        state.TaskForces.RemoveAll(t => t.AtSea && GeoPoint.DistanceNm(t.Position, Point) < 400);
        TaskForce ours = Group(sim, "blue", "TG 77.4", "US", 0, "usn_cg_ticonderoga", "usn_cg_ticonderoga", "usn_dd_spruance", "usn_ddg_kidd");
        TaskForce known = Group(sim, "red", "KUG 1", "Soviet", 20, Identified1, Identified2, Identified2);
        TaskForce seen = Group(sim, "red", "KUG 2", "Soviet", 25, Unidentified, Unidentified);
        Group(sim, "red", "KUG 3", "Soviet", 30, Unseen);
        SideIntel intel = state.IntelOf("blue");
        intel.Contacts[known.Id] = new DynamicCampaignMod.Core.State.Contact { MoverId = known.Id, Kind = ContactKind.Surface, Position = known.Position, LastSeen = state.Now, Count = 3, Identified = true };
        intel.Contacts[seen.Id] = new DynamicCampaignMod.Core.State.Contact { MoverId = seen.Id, Kind = ContactKind.Surface, Position = seen.Position, LastSeen = state.Now, Count = 2, Identified = false };
        var engagement = new Engagement { Id = state.NextId(), Point = Point, At = state.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(known);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        var contact = new Meeting
        {
            Sim = sim, Plan = plan, Seed = ContactDefaults.Seed(engagement),
            Assumed = AutoResolve.Assumed(plan, state, sim.Catalog), Others = AutoResolve.WithOthers(plan, state, sim.Catalog),
        };
        Assert.True(state.Definition.fogOfWar && contact.Others != null && AutoResolve.Unseen(plan, state) >= 1
                    && plan.Units.Count(u => u.UnitIni == Unidentified) == 2 && plan.Units.Count(u => u.UnitIni == Unseen) == 1,
                    $"(the contact: fogged, {AutoResolve.Unseen(plan, state)} unseen, {plan.Units.Count(u => u.SideId == "red")} enemy units)");
        return contact;
    }

    // The work run to its end a frame at a time (a small budget: many frames), the finished work returned.
    private static AutoResolveOdds.Work Finish(AutoResolveViewModel model)
    {
        for (int frame = 0; frame < 200000; frame++)
            if (model.WorkFrame(2) is AutoResolveOdds.Work done)
                return done;
        throw new Exception("the odds never finished");
    }

    private static int Percent(AutoResolve.SideEstimate side, double value) => (int)Math.Min(100, Math.Round(value / side.Value * 100));
    private static string Figures(AutoResolve.SideEstimate side) => $"{Percent(side, side.Loss.Low)} · {Percent(side, side.Loss.Typical)} · {Percent(side, side.Loss.High)} %";

    // The figures, KPIs and verdict shown for an estimate (and the one with the unseen groups), each worked out here on its own.
    private static void Shows(AutoResolveViewModel model, AutoResolve.Estimate estimate, AutoResolve.Estimate others, string when)
    {
        AutoResolve.SideEstimate ours = estimate.Sides["blue"], theirs = estimate.Sides["red"], with = others.Sides["blue"];
        Assert.True(!model.Working && model.OursRange.Figures == Figures(ours) && model.TheirsRange.Figures == Figures(theirs) && model.OthersRange.Figures == Figures(with)
                    && model.OursRange.BarVisibility == Visibility.Visible && model.OthersRange.BarVisibility == Visibility.Visible,
                    $"{when}: the ranges {model.OursRange.Figures} / {model.TheirsRange.Figures} / {model.OthersRange.Figures} (expected {Figures(ours)} / {Figures(theirs)} / {Figures(with)})");
        Assert.True(Math.Abs(model.OursRange.Mark.Value - Math.Min(1, ours.Loss.Typical / ours.Value)) < 1e-4 && Math.Abs(model.OursRange.Before.Value - Math.Min(1, ours.Loss.Low / ours.Value)) < 1e-4,
                    $"{when}: the bar's columns {model.OursRange.Before.Value:0.###} / mark {model.OursRange.Mark.Value:0.###}");
        Assert.True(model.Kpis[0].Key == "OUR LOSSES" && model.Kpis[0].Value == AutoResolveOdds.Share(ours, ours.Loss.Typical)
                    && model.Kpis[0].Sub == $"typical · {Percent(ours, ours.Loss.Low)}-{Percent(ours, ours.Loss.High)} %"
                    && model.Kpis[1].Key == "THEIRS" && model.Kpis[1].Value == AutoResolveOdds.Share(theirs, theirs.Loss.Typical),
                    $"{when}: the KPIs {model.Kpis[0].Value} ({model.Kpis[0].Sub}) / {model.Kpis[1].Value}");
        double ourShare = ours.ExpectedLoss / ours.Value, theirShare = theirs.ExpectedLoss / theirs.Value;
        var (verdict, line, word, tone) = theirShare > 0 && theirShare > 1.5 * ourShare ? ("Odds in our favour", "their losses average over 1.5 × ours", "in our favour", "Good")
            : ourShare > 0 && ourShare > 1.5 * theirShare ? ("Odds against us", "our losses average over 1.5 × theirs", "against us", "Bad")
            : ("Even odds", "neither side's losses average 1.5 × the other's", "even", "Even");
        Assert.True(model.Verdict == verdict && model.VerdictLine == line && model.VerdictLineVisibility == Visibility.Visible && model.Tone == tone
                    && model.Kpis[2].Key == "VERDICT" && model.Kpis[2].Value == word && model.Kpis[2].Warn == (tone == "Bad"),
                    $"{when}: the verdict \"{model.Verdict}\" / \"{model.VerdictLine}\" / {model.Tone} / {model.Kpis[2].Value} (expected {verdict})");
    }

    private static void WorkingShown(AutoResolveViewModel model, string when)
    {
        Assert.True(model.Working && model.Verdict == "Working out the odds… 0 %" && model.Kpis[2].Value == "0 %" && model.Kpis[2].Sub == "working out the odds…"
                    && model.Kpis[0].Value == "…" && model.OursRange.Figures == "…" && model.TheirsRange.Figures == "…" && model.OursRange.BarVisibility == Visibility.Collapsed
                    && model.Tone == "Even" && model.VerdictLineVisibility == Visibility.Collapsed,
                    $"{when}: working ({model.Verdict}, {model.Kpis[2].Value}, {model.OursRange.Figures}, {model.Tone})");
    }

    // Idle ticks (Refresh 4 times a second, a WorkFrame with nothing to do): nothing rebuilt or looked up, no byte made.
    private static void Idle(AutoResolveViewModel model, Pictures pictures, bool frames, string when)
    {
        model.Refresh();
        if (frames)
            model.WorkFrame();
        int builds = model.Builds, lookups = pictures.Lookups;
        string verdict = model.Verdict;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
        {
            model.Refresh();
            if (frames)
                model.WorkFrame();
        }
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(model.Builds == builds && pictures.Lookups == lookups && ReferenceEquals(verdict, model.Verdict), $"{when}: idle ticks rebuilt {model.Builds - builds}, looked up {pictures.Lookups - lookups}");
    }

    public static void MultiplayerOddsUseOnlyTheDisplayedFiguresAndSendTheDecisionToTheHost()
    {
        var contact = Meet();
        var pictures = new Pictures();
        var home = Window(contact, pictures);
        while (home.Working) home.WorkFrame(100);
        var guest = TestWorld.NewSim();
        guest.GuestView = true;
        guest.RemoteSeat = new DynamicCampaignMod.Core.Multiplayer.MapClient();
        var host = new DynamicCampaignMod.Core.Multiplayer.CampaignLink(contact.Sim);
        guest.RemoteSeat.Receive(host.Capture("Hold", true, 0), true);
        DynamicCampaignMod.Core.Multiplayer.MapRequest request = null;
        guest.SubmitOrder = r => request = r;
        var away = new AutoResolveViewModel(guest, pictures, home.Share(), contact.Plan.Engagement.Id,
            "deployment", () => (1200, 700));
        Assert.True(!away.Working && home.Verdict == away.Verdict && home.OursRange.Figures == away.OursRange.Figures &&
            home.EnemySide.Rows.Select(r => r.Name).SequenceEqual(away.EnemySide.Rows.Select(r => r.Name)) &&
            home.Kpis.Select(k => k.Value).SequenceEqual(away.Kpis.Select(k => k.Value)), "same odds and known rows");
        bool original = away.FightToEnd;
        away.FightToEnd = !original;
        var change = request;
        away.ResolveCommand.Execute(null);
        away.BackCommand.Execute(null);
        Assert.True(change != null && request == change && away.FightToEnd == original &&
            DynamicCampaignMod.Core.Multiplayer.GuestProjection.Unpack<DynamicCampaignMod.Core.Multiplayer.Decision>(change.Type).Kind == "odds-fight",
            "unconfirmed odds cannot be resolved or dismissed");
        change.Completed("Policy changed");
        Assert.True(away.VerdictLine == "Policy changed" && away.FightToEnd == original, "rejection leaves the reviewed policy intact");
        away.ResolveCommand.Execute(null);
        var choice = DynamicCampaignMod.Core.Multiplayer.GuestProjection.Unpack<DynamicCampaignMod.Core.Multiplayer.Decision>(request.Type);
        Assert.True(choice.Kind == "resolve" && choice.Id == contact.Plan.Engagement.Id && choice.Key == "deployment" &&
            choice.Expected == home.OpeningKey,
            "resolve only the observed deployment");
    }

    public static void MultiplayerOddsApplyOnlyTheDeploymentAndFightChoiceReviewed()
    {
        var contact = Meet();
        int resolves = 0, backs = 0;
        var home = new AutoResolveViewModel(contact.Sim, new Pictures(), contact.Plan, contact.Start, () => "current",
            () => resolves++, () => { }, () => backs++, () => AutoResolveViewModel.Sizes(1920, 966, 1));
        string Answer(string kind, bool on, string key = "current") => home.ApplySharedDecision(
            new Decision { Kind = kind, On = on, Key = key, Expected = home.OpeningKey }, "current");
        bool initial = home.FightToEnd;
        Assert.True(Answer("odds-fight", !initial) == null && home.FightToEnd != initial, "guest sets fight policy");
        Assert.True(Answer("resolve", initial) != null && Answer("resolve", !initial, "previous") != null &&
            resolves == 0, "no resolution against an old decision or position");
        Assert.True(Answer("odds-back", false, "previous") != null && backs == 0, "old back rejected");
        Assert.True(Answer("odds-back", initial) != null && backs == 0, "a changed fight policy must be reviewed before closing");
        Assert.True(Answer("odds-back", !initial) == null && backs == 1, "back shared");
        Assert.True(Answer("resolve", !initial) == null && resolves == 1, "current result runs once");
    }

    public static void MultiplayerEstimateProgressKeepsPendingChoicesAndExplainsRefusals()
    {
        var contact = Meet();
        AutoResolveViewModel Open() => new AutoResolveViewModel(contact.Sim, new Pictures(), contact.Plan,
            contact.Start, () => "ready", () => { }, () => { }, () => { });
        var original = Open();
        var guest = TestWorld.NewSim();
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var link = new CampaignLink(contact.Sim, () => 0);
        Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "contact");
        int requests = 0;
        MapRequest request = null;
        guest.SubmitOrder = r =>
        {
            ++requests;
            Assert.True(seat.Pending.Track(r, 0), "track odds");
            request = r;
        };
        int id = contact.Plan.Engagement.Id;
        var guestOdds = new AutoResolveViewModel(guest, new Pictures(), original.Share(), id, "ready", () => (1200, 700));
        guestOdds.FightToEnd = true;
        original.WorkFrame(1);
        Assert.True(guestOdds.UpdateEstimate(original.Share(), id, "ready") && !guestOdds.CanChoose &&
            guestOdds.VerdictLine.Contains("Waiting"), "estimate never unlocks the pending choice");
        guestOdds.ResolveCommand.Execute(null);
        guestOdds.BackCommand.Execute(null);
        Assert.True(requests == 1 && !guestOdds.FightToEnd, "no speculative checkbox or dependent action");
        seat.Pending.Receive(new MapReply { Session = request.Session, Number = request.Number,
            Revision = seat.Frame.Revision, Error = "Check the latest plan." });
        seat.Pending.Tick(seat.Frame, 1, 0, _ => { });
        original.WorkFrame(2);
        Assert.True(guestOdds.UpdateEstimate(original.Share(), id, "ready") && guestOdds.CanChoose &&
            guestOdds.VerdictLine == "Check the latest plan.", "refusal remains visible across progress");
        Assert.True(!guestOdds.UpdateEstimate(Open().Share(), id, "ready") &&
            !guestOdds.UpdateEstimate(original.Share(), id, "changed"), "opening and deployment are both required");
    }

    public static void MultiplayerTheDeploymentReceivesARefusalAfterTheOddsWindowCloses()
    {
        var contact = Meet();
        var host = contact.Sim;
        var sim = NewSim();
        var pair = new SharedMapFixture(host, sim);
        int id = contact.Plan.Engagement.Id;
        var offer = new AutoResolveViewModel(host, new Pictures(), contact.Plan, contact.Start,
            () => "current", () => { }, () => { }, () => { });
        host.State.PendingEngagement = contact.Plan.Engagement;
        Action<string> finish = null;
        host.DecidePrompt = d => { finish = pair.Link.DeferBattleAnswer(); return null; };
        pair.Sync("Hold");
        var odds = new AutoResolveViewModel(sim, new Pictures(), offer.Share(), id, "current", () => (1200, 720));
        bool showing = true;
        string message = null;
        odds.DecisionRefused = (same, reason) =>
        {
            if (same == id && !showing) message = SharedRecovery.BattleNotice(reason);
        };
        odds.ResolveCommand.Execute(null);
        Assert.True(pair.Link.Handle(pair.Sent.Single(), "Hold") == null && finish != null, "await the host checkpoint");
        pair.Sync("Hold", () => showing = false);
        finish(SharedRecovery.CheckpointRefused);
        pair.Seat.Pending.Receive(pair.Link.TakeBattleAnswer());
        pair.Sync("Hold");
        Assert.True(message == SharedRecovery.CheckpointRefused && pair.Sent.Count == 1 &&
            host.State.PendingEngagement == contact.Plan.Engagement, "the still-live deployment explains the refused start");
    }

    public static void MultiplayerReopeningIdenticalOddsRetiresEarlierAnswers()
    {
        var contact = Meet();
        int resolves = 0, backs = 0;
        AutoResolveViewModel Open() => new AutoResolveViewModel(contact.Sim, new Pictures(), contact.Plan,
            contact.Start, () => "current", () => resolves++, () => { }, () => backs++);
        var first = Open();
        var guest = TestWorld.NewSim();
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var link = new CampaignLink(contact.Sim, () => 0);
        Assert.True(seat.Receive(link.Capture("Hold", true, 0), true), "shared encounter");
        MapRequest sent = null;
        guest.SubmitOrder = r =>
        {
            Assert.True(seat.Pending.Track(r, 0), "odds choice submitted");
            sent = r;
        };
        AutoResolveViewModel Display() => new AutoResolveViewModel(guest, new Pictures(), first.Share(),
            contact.Plan.Engagement.Id, "current", () => (1200, 700));
        Display().ResolveCommand.Execute(null);
        var earlier = sent;
        var answer = GuestProjection.Unpack<Decision>(earlier.Type);
        first.WorkFrame(100);
        Display().BackCommand.Execute(null);
        Assert.True(sent == earlier && answer.Expected == first.OpeningKey,
            "estimate updates preserve ownership and cannot bypass a pending choice");
        first.BackCommand.Execute(null);
        var next = Open();
        foreach (var kind in new[] { "resolve", "odds-back", "odds-fight" })
        {
            answer.Kind = kind;
            answer.On = kind == "odds-fight";
            Assert.True(next.ApplySharedDecision(answer, "current") != null, "old " + kind);
        }
        Assert.True(backs == 1 && resolves == 0 && !next.FightToEnd, "the replacement is untouched");
        answer.Kind = "resolve";
        answer.On = false;
        answer.Expected = next.OpeningKey;
        Assert.True(next.ApplySharedDecision(answer, "current") == null && resolves == 1, "current odds can resolve");
    }

    public static void TheRealOddsRunOverALiveFoggedContact()
    {
        Meeting contact = Meet();
        CampaignSim sim = contact.Sim;
        var pictures = new Pictures();
        string key = "deployed";
        int resolves = 0, agains = 0, backs = 0;
        AutoResolveViewModel model = null;
        AutoResolveViewModel Open() => model = new AutoResolveViewModel(sim, pictures, contact.Plan, contact.Start, () => key, () => resolves++, () => agains++,
                                                                         () => { backs++; model.Cancel(); }, () => AutoResolveViewModel.Sizes(1920, 966, 1));
        Open();
        string Name(string ini) => sim.Catalog.DisplayName(ini);

        // --- The header and both columns, made once -------------------------------------------------------------------------------------------
        Assert.True(model.OurName == "US / Japan / Australia" && model.EnemyName == "Soviet Union / China" && model.OurFlag != null && model.EnemyFlag != null
                    && model.Context == "Auto-resolve · 200 runs · the enemy's unidentified ones taken as typical of their kind",
                    $"the header: {model.OurName} vs {model.EnemyName} · {model.Context}");
        Assert.True(model.OurSide.Ours && !model.EnemySide.Ours && model.OurSide.Line == "4 ships"
                    && model.OurSide.Rows.Select(r => r.Name).SequenceEqual(new[] { $"2 × {Name("usn_cg_ticonderoga")}", $"1 × {Name("usn_dd_spruance")}", $"1 × {Name("usn_ddg_kidd")}" })
                    && model.OurSide.Rows.All(r => r.Sub == "ship" && r.Flag != null && !r.Unknown && r.KnownVisibility == Visibility.Visible)
                    && model.OurSide.RatingsNoteVisibility == Visibility.Collapsed,
                    $"our column: {model.OurSide.Line}: {string.Join(", ", model.OurSide.Rows.Select(r => r.Name))}");
        int unseen = AutoResolve.Unseen(contact.Plan, sim.State);
        string groups = $"{unseen} group{(unseen == 1 ? "" : "s")}";
        List<OddsUnitRow> enemy = model.EnemySide.Rows;
        Assert.True(model.EnemySide.Line == $"5 ships seen · {groups} unseen nearby"
                    && enemy.Select(r => r.Name).SequenceEqual(new[] { $"2 × {Name(Identified2)}", $"1 × {Name(Identified1)}", "2 unidentified surface ships" })
                    && enemy[2].Unknown && enemy[2].Sub == "taken as typical of their kind" && enemy[2].Flag == null && enemy[2].ReferenceCommand == null
                    && enemy[2].UnknownVisibility == Visibility.Visible && enemy[2].KnownVisibility == Visibility.Collapsed
                    && model.EnemySide.LineTipVisibility == Visibility.Visible && model.OurSide.LineTipVisibility == Visibility.Collapsed
                    && model.EnemySide.LineTip == $"Possible others: {groups} unseen, ships or aircraft from fields within reach. No contact on them: counted only in \"Ours, with the unseen groups\", as typical units of theirs."
                    && model.EnemySide.RatingsNote == "Ratings partly unknown: unidentified ones counted as typical, unseen groups left out"
                    && model.EnemySide.RatingsNoteVisibility == Visibility.Visible,
                    $"the enemy's column: {model.EnemySide.Line}: {string.Join(", ", enemy.Select(r => $"{r.Name} ({r.Sub})"))}");
        // (Fog: the unidentified and unseen groups' classes nowhere on screen; the stand-in named only as the typical one, in its tooltip.)
        string median = AutoResolve.MedianClass(sim.State, sim.Catalog, "red", BattleUnitKind.Ship);
        Assert.True(enemy.All(r => !r.Name.Contains(Name(Unidentified)) && !r.Sub.Contains(Name(Unidentified)) && !r.Name.Contains(Name(Unseen)) && !r.Sub.Contains(Name(Unseen)))
                    && enemy[2].Tip == $"Not identified: counted in the odds as the {Name(median)}, the enemy's typical surface warship",
                    $"fog: {string.Join(" | ", enemy.Select(r => r.Tip))}");
        // (The ratings of what the player can weigh: the assumed plan's, each bar against the larger side's.)
        AutoResolve.Estimate assumed = contact.Start(false).Estimate.Estimate;
        AutoResolve.SideEstimate a = assumed.Sides["blue"], b = assumed.Sides["red"];
        Assert.True(model.OurSide.Ratings.Select(r => $"{r.Name} {r.Value}").SequenceEqual(new[] { $"Anti-air {a.Aaw}", $"Anti-ship {a.Asuw}", $"Anti-submarine {a.Asw}" })
                    && model.EnemySide.Ratings.Select(r => r.Value).SequenceEqual(new[] { $"{b.Aaw}", $"{b.Asuw}", $"{b.Asw}" })
                    && Math.Abs(model.OurSide.Ratings[0].Fill.Value - a.Aaw / (double)Math.Max(a.Aaw, b.Aaw)) < 1e-4 && model.OurSide.Ratings.All(r => r.Ours)
                    && model.EnemySide.Ratings.All(r => !r.Ours),
                    $"the ratings: {string.Join(", ", model.OurSide.Ratings.Select(r => r.Value))} / {string.Join(", ", model.EnemySide.Ratings.Select(r => r.Value))}");
        // The unit reference from a row.
        OddsUnitRow referenced = model.OurSide.Rows.Concat(enemy).First(r => r.ReferenceCommand != null);
        referenced.ReferenceCommand.Execute(null);
        Assert.True(pictures.Opened.Count == 1 && referenced.ReferenceVisibility == Visibility.Visible, "the unit reference");

        // --- Working, the clock held: the progress, then the figures and the verdict ----------------------------------------------------------
        sim.Held = true;
        WorkingShown(model, "opened");
        Idle(model, pictures, false, "working, between frames");
        int builds = model.Builds;
        // (The progress text only on a whole per cent's change: the same string object while it stays.)
        int same = 0, moved = 0, texts = model.ProgressTexts;
        string before = model.Verdict, percentShown = model.Kpis[2].Value;
        for (int i = 0; i < 2000 && moved < 2; i++)
        {
            model.WorkFrame(0.01);
            Assert.True(model.Working && model.Builds == builds && model.Verdict == $"Working out the odds… {model.Kpis[2].Value}", $"a frame on: {model.Verdict} / {model.Kpis[2].Value}");
            if (model.Kpis[2].Value == percentShown)
            {
                same++;
                Assert.True(ReferenceEquals(before, model.Verdict) && model.ProgressTexts == texts + moved, $"the same per cent ({percentShown}): the text not made again ({model.ProgressTexts - texts} made, {moved} moved)");
            }
            else
                moved++;
            before = model.Verdict;
            percentShown = model.Kpis[2].Value;
        }
        Assert.True(same > 0 && moved == 2, $"the progress moved twice, frames between ({same} frames the same, {moved} moved): {model.Verdict}");
        AutoResolveOdds.Work first = Finish(model);
        Assert.True(!first.FightToEnd && first.Failed == null && model.Builds == builds + 1, $"done ({model.Builds - builds} builds)");
        Assert.True(first.Estimate.Estimate.Sides["blue"].Loss.High > 0 && first.Estimate.Estimate.Sides["red"].Loss.High > 0, "(both sides lose something: the bars say something)");
        Shows(model, first.Estimate.Estimate, first.WithOthers.Estimate, "the odds");
        // (Exactly the estimate the campaign's EstimateOf makes of the assumed plan: the window worked out what the player can weigh.)
        AutoResolve.Estimate whole = AutoResolve.EstimateOf(contact.Assumed, sim.Catalog, contact.Seed);
        Assert.True(Figures(whole.Sides["blue"]) == model.OursRange.Figures && Figures(whole.Sides["red"]) == model.TheirsRange.Figures, "the odds are EstimateOf's of the assumed plan");
        string ourFigures = model.OursRange.Figures, theirFigures = model.TheirsRange.Figures, verdict = model.Verdict;
        Idle(model, pictures, true, "the odds shown");

        // --- Fight to the end: worked out again, then cached both ways --------------------------------------------------------------------
        model.FightToEnd = true;
        WorkingShown(model, "Fight to the end ticked");
        AutoResolveOdds.Work fought = Finish(model);
        Assert.True(fought.FightToEnd, "(the work for Fight to the end)");
        AutoResolve.Estimate toTheEnd = AutoResolve.EstimateOf(contact.Assumed, sim.Catalog, contact.Seed, fightToEnd: true);
        AutoResolve.Estimate toTheEndOthers = AutoResolve.EstimateOf(contact.Others, sim.Catalog, contact.Seed, fightToEnd: true);
        Shows(model, toTheEnd, toTheEndOthers, "Fight to the end");
        Idle(model, pictures, true, "Fight to the end shown");
        builds = model.Builds;
        model.FightToEnd = false;
        Assert.True(!model.Working && model.Builds == builds + 1 && model.OursRange.Figures == ourFigures && model.TheirsRange.Figures == theirFigures && model.Verdict == verdict,
                    $"ticked back: at once, as before ({model.OursRange.Figures} / {model.Verdict})");
        model.FightToEnd = true;
        Assert.True(!model.Working, "ticked again: cached");
        Shows(model, toTheEnd, toTheEndOthers, "Fight to the end, cached");
        model.FightToEnd = false;

        // --- Back and RESOLVE through their commands --------------------------------------------------------------------------------------------
        model.BackCommand.Execute(null);
        Assert.True(backs == 1 && resolves == 0 && agains == 0, "Back");
        Open();
        WorkingShown(model, "reopened");
        // (RESOLVE never waits on the work: it is dropped.)
        model.WorkFrame(0.01);
        model.ResolveCommand.Execute(null);
        Assert.True(resolves == 1 && agains == 0 && !model.Working && model.WorkFrame() == null, $"RESOLVE while working: resolved, the work dropped ({resolves}, {agains})");
        // The deployment changed behind the window: RESOLVE works the odds out again for it, settles nothing.
        Open();
        Finish(model);
        key = "a group ticked out";
        model.ResolveCommand.Execute(null);
        Assert.True(resolves == 1 && agains == 1, $"the deployment changed: again ({resolves}, {agains})");
        Open();
        model.ResolveCommand.Execute(null);
        Assert.True(resolves == 2 && agains == 1, "reopened on the deployment as it is: resolved");
        NothingLogged("the odds window");
    }

    // ---- Aircraft, land, every kind of unknown ----

    // A catalogue that breaks on demand, for a failed run.
    private sealed class BreakingCatalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner;
        public bool Breaking;
        public BreakingCatalog(IUnitCatalog inner) => _inner = inner;
        private T Or<T>(Func<T> f) => Breaking ? throw new InvalidOperationException("broken on purpose") : f();
        public WeaponSpec Weapon(string ammo) => Or(() => _inner.Weapon(ammo));
        public AircraftSpec Aircraft(string unitIni) => Or(() => _inner.Aircraft(unitIni));
        public ShipSpec Ship(string unitIni) => Or(() => _inner.Ship(unitIni));
        public string DisplayName(string unitIni) => Or(() => _inner.DisplayName(unitIni));
        public double ShipSpeedKnots(string unitIni) => Or(() => _inner.ShipSpeedKnots(unitIni));
        public bool IsSubmarine(string unitIni) => Or(() => _inner.IsSubmarine(unitIni));
        public string AmmoName(string ammo) => Or(() => _inner.AmmoName(ammo));
        public AmmoCategory AmmoCategory(string ammo) => Or(() => _inner.AmmoCategory(ammo));
    }

    private static Flight FlightOf(CampaignSim sim, Squadron squadron, string unit, string loadout, int count, double eastNm)
    {
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Flight {sim.State.Flights.Count + 1}", SideId = squadron.SideId, Nation = squadron.SideId == "blue" ? "US" : "Soviet", SquadronId = squadron.Id,
            UnitIni = unit, LoadoutName = loadout, Position = GeoPoint.Offset(Point, 90, eastNm), FuelNm = 1500, MaxFuelNm = 2000,
        };
        for (int i = 0; i < count; i++)
            flight.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = unit, Status = AirframeStatus.Airborne });
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static Squadron SquadronOf(CampaignSim sim, string side) => sim.State.Squadrons.First(s => s.SideId == side && s.Airframes.Count > 0 && sim.State.Base(s.BaseId) != null);

    // An enemy type with loadouts of two roles (the flight's true role told apart).
    private static (string Unit, string AirToAir, string AntiShip) TwoRoles(CampaignSim sim)
    {
        foreach (CatalogueEntry entry in sim.State.Definition.catalogue.Where(e => e.side == "red" && e.aircraft))
        {
            List<LoadoutSpec> loadouts = sim.Catalog.Aircraft(entry.unit).Loadouts;
            LoadoutSpec air = loadouts.FirstOrDefault(l => AirRoles.Of(l.Name) == AirRole.AirSuperiority), ship = loadouts.FirstOrDefault(l => AirRoles.Of(l.Name) == AirRole.AntiShip);
            if (air != null && ship != null)
                return (entry.unit, air.Name, ship.Name);
        }
        throw new Exception("(no enemy type of two roles)");
    }

    // The contact with everything in it: our flight from a field; the enemy's identified flight, an unidentified flight (its true role given), an
    // unidentified submarine, his identified ships, a defence ashore, a seen field's sortie (of no contact); an unseen group.
    private static Meeting MeetAll(Func<(string Unit, string AirToAir, string AntiShip), string> role)
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 20);
        state.TaskForces.RemoveAll(t => t.AtSea && GeoPoint.DistanceNm(t.Position, Point) < 400);
        var roles = TwoRoles(sim);
        TaskForce ours = Group(sim, "blue", "TG 77.4", "US", 0, "usn_cg_ticonderoga", "usn_dd_spruance");
        TaskForce known = Group(sim, "red", "KUG 1", "Soviet", 20, Identified2);
        TaskForce sub = Group(sim, "red", "PL 1", "Soviet", 25, "wp_ss_kilo");
        Group(sim, "red", "KUG 3", "Soviet", 30, Unseen);
        Squadron blue = SquadronOf(sim, "blue"), red = SquadronOf(sim, "red");
        Flight ourFlight = FlightOf(sim, blue, blue.Airframes[0].UnitIni, sim.Catalog.Aircraft(blue.Airframes[0].UnitIni).Loadouts[0].Name, 2, 5);
        Flight seenFlight = FlightOf(sim, red, roles.Unit, roles.AirToAir, 2, 22), hidden = FlightOf(sim, red, roles.Unit, role(roles), 3, 24);
        SideIntel intel = state.IntelOf("blue");
        void Held(Mover mover, ContactKind kind, int count, bool identified) =>
            intel.Contacts[mover.Id] = new DynamicCampaignMod.Core.State.Contact { MoverId = mover.Id, Kind = kind, Position = mover.Position, LastSeen = state.Now, Count = count, Identified = identified };
        Held(known, ContactKind.Surface, 1, true);
        Held(sub, ContactKind.Submarine, 1, false);
        Held(seenFlight, ContactKind.Air, 2, true);
        Held(hidden, ContactKind.Air, 3, false);
        var engagement = new Engagement { Id = state.NextId(), Point = Point, At = state.Now, PlayerSideId = "blue", EnemySideId = "red" };
        engagement.Contacts.Add(ours);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        deployment.Flights.Add(ourFlight);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // (Its own sorties below only: this test guards the stand-ins' neutral loadouts.)
        plan.Units.RemoveAll(u => u.FieldSortie);
        plan.Units.Add(new BattleUnit { Tag = "shore", SideId = "red", Nation = "Soviet", UnitIni = Shore, Kind = BattleUnitKind.Land, Position = Point, GroupName = "defences" });
        // (A sortie of a field whose aircraft were seen lately: seen, of no group, so no contact tells its kind.)
        BaseDefinition home = state.Base(red.BaseId);
        intel.Bases[(state.Definition.ColocatedPort(home) ?? home).id] = new BaseSighting { Holder = state.OwnerOf(home.id), At = state.Now, ForcesAt = state.Now.AddHours(-2), Aircraft = 12 };
        for (int i = 0; i < 2; i++)
            plan.Units.Add(new BattleUnit { Tag = $"sortie-{i}", SideId = "red", Nation = "Soviet", UnitIni = roles.Unit, Kind = BattleUnitKind.Aircraft, LoadoutName = roles.AntiShip, Position = GeoPoint.Offset(Point, 90, 40),
                                            GroupName = "Sortie", GroupId = 991, FieldSortie = true, Squadron = red });
        return new Meeting { Sim = sim, Plan = plan, Seed = ContactDefaults.Seed(engagement), Assumed = AutoResolve.Assumed(plan, state, sim.Catalog), Others = AutoResolve.WithOthers(plan, state, sim.Catalog) };
    }

    private const string Shore = "usa_sam_site_nike_hercules";

    private static AutoResolveViewModel Window(Meeting contact, Pictures pictures) =>
        new AutoResolveViewModel(contact.Sim, pictures, contact.Plan, contact.Start, () => "", () => { }, () => { }, () => { }, () => AutoResolveViewModel.Sizes(1920, 966, 1));

    // ((Q3.3, fog leaks) Every kind of row, and nothing of the enemy beyond what the scene shows: an identified flight "n × type" with no
    // field of his (ours keeps its own), unidentified aircraft and submarines by their contact's kind, a defence ashore.
    public static void EveryKindOfRowAndNoFieldOfHis()
    {
        Meeting contact = MeetAll(r => r.AntiShip);
        CampaignSim sim = contact.Sim;
        var pictures = new Pictures();
        AutoResolveViewModel model = Window(contact, pictures);
        string Name(string ini) => sim.Catalog.DisplayName(ini);
        var roles = TwoRoles(sim);
        Squadron blue = SquadronOf(sim, "blue");
        OddsUnitRow air = model.OurSide.Rows.Single(r => r.Name == $"2 × {Name(blue.Airframes[0].UnitIni)}");
        Assert.True(air.Sub == $"aircraft · from {sim.State.Base(blue.BaseId).name}" && air.Placeholder == "AIR" && model.OurSide.Line == "2 ships · 2 aircraft", $"our flight: {air.Sub} ({model.OurSide.Line})");
        List<OddsUnitRow> enemy = model.EnemySide.Rows;
        Assert.True(enemy.Where(r => !r.Unknown).All(r => !r.Sub.Contains("from ") && !r.Name.Contains("from ")) && enemy.All(r => !(r.Tip ?? "").Contains(sim.State.Base(SquadronOf(sim, "red").BaseId).name)), $"no field of his: {string.Join(", ", enemy.Select(r => r.Sub))}");
        OddsUnitRow flight = enemy.Single(r => r.Name == $"2 × {Name(roles.Unit)}"), shore = enemy.Single(r => r.Name == $"1 × {Name(Shore)}");
        Assert.True(flight.Sub == "aircraft" && flight.Placeholder == "AIR" && shore.Sub == "defence ashore" && shore.Placeholder == "LAND", $"the rows: {flight.Sub} / {shore.Sub} {shore.Placeholder}");
        // (The sortie, of no contact: its kind neither in its row nor in the count line.)
        int unseen = AutoResolve.Unseen(contact.Plan, sim.State);
        Assert.True(enemy.Any(r => r.Unknown && r.Name == "2 unidentified" && r.Sub == "taken as typical of their kind")
                    && model.EnemySide.Line == $"2 ships seen · 5 aircraft · 1 ashore · 2 unidentified · {unseen} group{(unseen == 1 ? "" : "s")} unseen nearby", $"the count line: {model.EnemySide.Line}");
        Assert.True(enemy.Any(r => r.Unknown && r.Name == "3 unidentified aircraft" && r.Sub == "taken as typical of their kind") && enemy.Any(r => r.Unknown && r.Name == "1 unidentified submarine" && r.Sub == "taken as typical of their kind")
                    && model.Context == "Auto-resolve · 200 runs · the enemy's unidentified ones taken as typical of their kind", $"the unknown: {string.Join(", ", enemy.Select(r => r.Name))}");
        NothingLogged("every kind of row");
    }

    // ((Q3.3, a fog leak) Two flights of the same contact, one truly air-to-air, one truly anti-ship: the odds' own stand-ins differ (the
    // run keeps the true role), the figures shown do not, in either column's bars.
    public static void TheRatingsShownCannotTellATrueRole()
    {
        Meeting air = MeetAll(r => r.AirToAir), ship = MeetAll(r => r.AntiShip);
        var pictures = new Pictures();
        AutoResolveViewModel one = Window(air, pictures), other = Window(ship, pictures);
        AutoResolve.SideEstimate a = air.Start(false).Estimate.Estimate.Sides["red"], b = ship.Start(false).Estimate.Estimate.Sides["red"];
        Assert.True((a.Aaw, a.Asuw, a.Asw) != (b.Aaw, b.Asuw, b.Asw), $"(the true role moves the odds' own sums: {a.Aaw}/{a.Asuw}/{a.Asw} and {b.Aaw}/{b.Asuw}/{b.Asw})");
        string Bars(OddsSide side) => string.Join(" ", side.Ratings.Select(r => $"{r.Value}:{r.Fill.Value:0.0000}"));
        Assert.True(Bars(one.EnemySide) == Bars(other.EnemySide) && Bars(one.OurSide) == Bars(other.OurSide), $"shown: {Bars(one.EnemySide)} and {Bars(other.EnemySide)}; ours {Bars(one.OurSide)} and {Bars(other.OurSide)}");
        Assert.True(one.EnemySide.RatingsNoteVisibility == Visibility.Visible, "partly unknown");
        NothingLogged("two true roles");
    }

    public static void WithTheFogOffAllIsShown()
    {
        Meeting contact = Meet();
        CampaignDefinition definition = contact.Sim.State.Definition;
        definition.fogOfWar = false;
        try
        {
            contact.Assumed = AutoResolve.Assumed(contact.Plan, contact.Sim.State, contact.Sim.Catalog);
            contact.Others = AutoResolve.WithOthers(contact.Plan, contact.Sim.State, contact.Sim.Catalog);
            var pictures = new Pictures();
            AutoResolveViewModel model = Window(contact, pictures);
            string Name(string ini) => contact.Sim.Catalog.DisplayName(ini);
            Assert.True(model.EnemySide.Rows.All(r => !r.Unknown) && model.EnemySide.Rows.Any(r => r.Name == $"2 × {Name(Unidentified)}") && model.EnemySide.Rows.Any(r => r.Name == $"1 × {Name(Unseen)}")
                        && model.EnemySide.RatingsNoteVisibility == Visibility.Collapsed && model.OthersVisibility == Visibility.Collapsed && model.EnemySide.Line == "6 ships"
                        && model.Context == "Auto-resolve · 200 runs · each side's losses as a share of its force by value", $"fog off: {model.EnemySide.Line}: {string.Join(", ", model.EnemySide.Rows.Select(r => r.Name))}");
            AutoResolveOdds.Work done = Finish(model);
            Assert.True(done.WithOthers == null && model.OthersRange.BarVisibility == Visibility.Collapsed && model.OursRange.BarVisibility == Visibility.Visible, "no line with the unseen groups");
            AutoResolve.SideEstimate theirs = done.Estimate.Estimate.Sides["red"];
            Assert.True(model.EnemySide.Ratings.Select(r => r.Value).SequenceEqual(new[] { $"{theirs.Aaw}", $"{theirs.Asuw}", $"{theirs.Asw}" }), "fog off: his true ratings");
            LayOut(View(), model, 1600, 860, "fog off");
            NothingLogged("the fog off");
        }
        finally
        {
            definition.fogOfWar = true;
        }
    }

    // (Audit M20) The enemy's column as the player last saw each group, as DEPLOY shows it: an unidentified one by its contact's count, an
    // identified one by the classes its contact holds; never the group as it is now.
    public static void TheColumnShowsTheGroupsAsLastSeen()
    {
        Meeting contact = Meet();
        CampaignState state = contact.Sim.State;
        SideIntel intel = state.IntelOf("blue");
        TaskForce known = state.TaskForces.First(t => t.Name == "KUG 1"), seen = state.TaskForces.First(t => t.Name == "KUG 2");
        intel.Contacts[seen.Id].Count = 5;
        intel.Contacts[known.Id].Units.Add(Identified1);
        contact.Assumed = AutoResolve.Assumed(contact.Plan, state, contact.Sim.Catalog);
        contact.Others = AutoResolve.WithOthers(contact.Plan, state, contact.Sim.Catalog);
        AutoResolveViewModel model = Window(contact, new Pictures());
        string Name(string ini) => contact.Sim.Catalog.DisplayName(ini);
        int unseen = AutoResolve.Unseen(contact.Plan, state);
        Assert.True(model.EnemySide.Rows.Select(r => r.Name).SequenceEqual(new[] { $"1 × {Name(Identified1)}", "5 unidentified surface ships" })
                    && model.EnemySide.Line == $"6 ships seen · {unseen} group{(unseen == 1 ? "" : "s")} unseen nearby",
                    $"as last seen: {model.EnemySide.Line}: {string.Join(", ", model.EnemySide.Rows.Select(r => r.Name))}");
        Assert.True(contact.Assumed.Units.Count(u => u.SideId == "red") == 6, $"the odds weigh the same six ({contact.Assumed.Units.Count(u => u.SideId == "red")})");
        NothingLogged("as last seen");
    }

    public static void AFailedRunIsShownAsUnavailable()
    {
        Meeting contact = Meet();
        var catalog = new BreakingCatalog(contact.Sim.Catalog);
        AutoResolveOdds.Work Start(bool fight) => new AutoResolveOdds.Work(contact.Assumed, contact.Others, catalog, contact.Seed, fight);
        var pictures = new Pictures();
        var model = new AutoResolveViewModel(contact.Sim, pictures, contact.Plan, Start, () => "", () => { }, () => { }, () => { }, () => AutoResolveViewModel.Sizes(1920, 966, 1));
        model.WorkFrame(0.01);
        catalog.Breaking = true;
        AutoResolveOdds.Work failed = Finish(model);
        Assert.True(failed.Failed != null && !model.Working && model.Verdict == "The odds could not be worked out (the log has why)" && model.VerdictLineVisibility == Visibility.Collapsed && model.Tone == "Even"
                    && model.OursRange.Figures == "unavailable" && model.TheirsRange.Figures == "unavailable" && model.OthersRange.Figures == "unavailable" && model.OursRange.BarVisibility == Visibility.Collapsed
                    && model.Kpis[0].Value == "unavailable" && model.Kpis[2].Value == "unavailable" && !model.Kpis[2].Warn, $"failed: {model.Verdict} / {model.OursRange.Figures} / {model.Kpis[2].Value}");
        Idle(model, pictures, true, "failed");
        LayOut(View(), model, 1600, 860, "a failed run");
        // (Not kept: Fight to the end works it out again, and back again too.)
        catalog.Breaking = false;
        model.FightToEnd = true;
        WorkingShown(model, "after a failure");
        Finish(model);
        Assert.True(model.OursRange.BarVisibility == Visibility.Visible, "worked out after the failure");
        NothingLogged("a failed run");
    }

    // ---- The window parsed and laid out ----

    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string View()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("AutoResolve.xaml"), Read);
    }

    private static void LayOut(string xaml, AutoResolveViewModel model, double width, double height, string at)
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
        // (One scroll per column, never one inside another; both columns of a fair height.)
        List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
        Assert.True(scrolls.Count == 2 && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown) && s.ActualHeight > 120),
                    $"{where}: a scroll a column ({scrolls.Count}: {string.Join(", ", scrolls.Select(s => s.ActualHeight.ToString("0")))} high)");
        // (Every button whole and in the window; Back and RESOLVE 24 high, RESOLVE the sand main action; Ref 22 inside the rows.)
        foreach (Button button in Layout.Descendants(root).OfType<Button>().Where(Layout.Shown))
        {
            Point corner = button.TranslatePoint(new Point(0, 0), root);
            bool inRow = scrolls.Any(s => Layout.Descendants(s).Contains(button));
            Assert.True(Math.Abs(button.ActualHeight - (inRow ? 22 : 24)) < 0.5 && corner.X >= 0 && corner.X + button.ActualWidth <= width + 0.5 && corner.Y + button.ActualHeight <= height + 0.5,
                        $"{where}: the button {button.Content} {button.ActualWidth:0} x {button.ActualHeight:0} at {corner.X:0}, {corner.Y:0}");
        }
        Button resolve = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.ResolveCommand);
        Assert.True((string)resolve.Content == "RESOLVE" && resolve.Style == root.FindResource("MainButton"), $"{where}: RESOLVE in sand");
        // (The KPIs whole on the header's right.)
        TextBlock kpi = Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == "VERDICT");
        Assert.True(Layout.Shown(kpi) && kpi.TranslatePoint(new Point(0, 0), root).X + 140 <= width, $"{where}: the KPIs on screen");
        // (With the odds in: each range bar's typical mark where its share says, along the bar's track.)
        if (model.OursRange.BarVisibility == Visibility.Visible)
        {
            List<Border> marks = Layout.Descendants(root).OfType<Border>().Where(e => e.Name == "TypicalMark" && Layout.Shown(e) && Math.Abs(e.ActualWidth - 2) < 0.1).ToList();
            Assert.True(marks.Count == (model.OthersVisibility == Visibility.Visible ? 3 : 2), $"{where}: the typical marks ({marks.Count})");
            var track = (FrameworkElement)VisualTreeHelper.GetParent(marks[0]);
            double x = marks[0].TranslatePoint(new Point(0, 0), track).X, expected = model.OursRange.Mark.Value / (model.OursRange.Mark.Value + model.OursRange.MarkRest.Value) * (track.ActualWidth - 2);
            Assert.True(track.ActualWidth > 300 && Math.Abs(x - expected) < 1.5, $"{where}: our mark at {x:0.0} of {track.ActualWidth:0} (expected {expected:0.0})");
        }
    }

    public static void TheOddsWindowLaysOutAtItsSizes()
    {
        Meeting contact = Meet(), everything = MeetAll(r => r.AntiShip);
        var pictures = new Pictures();
        string xaml = View();
        Assert.True(!Regex.IsMatch(xaml, @"<!--\s*include:") && xaml.Contains("x:Key=\"KpiBox\""), "(the shared styles put in)");
        // (Its own sizes: 1600 x 860 at 1080p, the screen's width at 150 % (the left strip collapsed under the scene; the window service's content height, less the step
        // strip's room above and below).)
        var own = AutoResolveViewModel.Sizes(1920, (1080 - 58 - 48 - 8), 1);
        var large = AutoResolveViewModel.Sizes(1920, (1080 - 58 * 1.5 - 48 - 8) / 1.5, 1.5);
        Assert.True(own == (1600, 860) && large == (1264, 557), $"(its sizes: {own}, {large})");
        var sizes = Layout.WindowSizes.Concat(new[] { own, large }).ToList();
        foreach (var (width, height) in sizes)
        {
            var working = new AutoResolveViewModel(contact.Sim, pictures, contact.Plan, contact.Start, () => "", () => { }, () => { }, () => { }, () => (width, height));
            working.Refresh();
            LayOut(xaml, working, width, height, "working");
            Finish(working);
            LayOut(xaml, working, width, height, "the odds");
            var all = new AutoResolveViewModel(everything.Sim, pictures, everything.Plan, everything.Start, () => "", () => { }, () => { }, () => { }, () => (width, height));
            all.Refresh();
            LayOut(xaml, all, width, height, "every kind of row, working");
            Finish(all);
            LayOut(xaml, all, width, height, "every kind of row");
        }
        NothingLogged("the window laid out");
    }

    // Every {Binding a.b} of the window (with StripStyles' templates and styles put in) is a public property of the type it binds to, each element
    // read against its own data context: the model at the root, a ContentControl's template against its content's type, an item template against
    // its items', a style's DataTriggers against its element's; no colour of its own in the view model nor a hex colour in the view.
    public static void EveryBindingOfTheOddsWindowExists()
    {
        XElement root = XDocument.Parse(View()).Root;
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        Dictionary<string, XElement> Keyed(string kind) => root.Descendants().Where(e => e.Name.LocalName == kind && Key(e) != null).GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        Dictionary<string, XElement> templates = Keyed("DataTemplate"), styles = Keyed("Style");
        var missing = new List<string>();
        var seen = new HashSet<string>();
        var walked = new HashSet<string>();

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
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=") && !value.Contains("RelativeSource");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;
        string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

        void Template(string key, XElement inline, Type type, string where)
        {
            XElement template = key.Length > 0 && templates.TryGetValue(key, out XElement found) ? found : inline;
            if (template == null || type == null)
                return;
            walked.Add(key.Length > 0 ? key : where);
            foreach (XElement child in template.Elements())
                Walk(child, type, $"{where}[{type.Name}]");
        }

        void Styled(string key, Type context, string where)
        {
            for (int guard = 0; key.Length > 0 && styles.TryGetValue(key, out XElement style) && guard < 4; guard++)
            {
                foreach (XElement trigger in style.Descendants().Where(d => d.Name.LocalName == "DataTrigger"))
                    Resolve(context, PathOf(Attr(trigger, "Binding")), $"{where} {key}");
                key = StaticKey(Attr(style, "BasedOn"));
            }
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources") || at == null)
                return;
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where);
            Type content = null, items = null;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "Content")
                    content = type;
                if (attribute.Name.LocalName == "ItemsSource")
                    items = ItemOf(type);
            }
            if (items != null)
                Template(StaticKey(Attr(e, "ItemTemplate")), e.Elements().FirstOrDefault(c => c.Name.LocalName.EndsWith(".ItemTemplate"))?.Elements().FirstOrDefault(), items, $"{where}/{local}");
            if (content != null)
                Template(StaticKey(Attr(e, "ContentTemplate")), null, content, $"{where}/{local}");
            Styled(StaticKey(Attr(e, "Style")), context, $"{where}/{local}");
            foreach (XElement child in e.Elements())
                if (!child.Name.LocalName.EndsWith(".ItemTemplate"))
                    Walk(child, context, where);
        }

        Walk(root, typeof(AutoResolveViewModel), "AutoResolve.xaml");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string bound in new[] { "AutoResolveViewModel.Tone", "AutoResolveViewModel.FightToEnd", "AutoResolveViewModel.Method", "AutoResolveViewModel.OthersVisibility",
                     "Kpi.Warn", "Kpi.Value", "OddsSide.Ours", "OddsSide.RatingsNote", "OddsSide.LineTip", "OddsSide.LineTipVisibility", "OddsUnitRow.Profile", "OddsUnitRow.UnknownVisibility", "OddsUnitRow.ReferenceCommand",
                     "OddsRating.Fill", "OddsRating.Ours", "OddsRange.Mark", "OddsRange.Span", "OddsRange.Ours", "OddsRange.Figures" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(new[] { "KpiBox", "SideColumn", "UnitRow", "RatingRow", "RangeRow" }.All(walked.Contains), $"(the templates read: {string.Join(", ", walked)})");
        string ui = Path.Combine(Repo, "src", "UI", "Contact");
        Assert.True(!File.ReadAllText(Path.Combine(ui, "AutoResolveViewModel.cs")).Contains("Color.FromArgb") && !Regex.IsMatch(File.ReadAllText(Path.Combine(ui, "AutoResolve.xaml")), "\"#[0-9A-Fa-f]{6,8}\""),
                    "no colour of its own: the shared brushes");
    }
}
