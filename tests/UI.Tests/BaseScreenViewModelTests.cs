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
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;
using AirMission = DynamicCampaignMod.Core.AI.AirMission;
using AirMissionTask = DynamicCampaignMod.Core.AI.AirMissionTask;
using SideAiState = DynamicCampaignMod.Core.AI.SideAiState;
using AiCommander = DynamicCampaignMod.Core.AI.Commander;

// ((Rework Q2.1, the rule for every Q item) The real BASE window's view models (BaseScreenViewModel, BaseCommandPanel) over the
// real East Asia 1985 campaign (the game's unit data, its 1985 snapshot), in Theatre Commander and in Career (a base outside his command:
// read-only). Live data: a depot naval base of ours with groups in port (a carrier short of aircraft among them), its squadrons and the airfield's
// beside it, an airlift fleet, its stocks, its commander. Opened, refreshed with the clock running; every tab, every button through its command
// (rename, Details, Sortie, form, move, AIR OPS, Airlift here, Open in Logistics, the sorts; the Control switch, stance,
// priorities up and down, Call me for, the reserve, Let the commander set it, Replan, Relieve twice and a candidate picked); inputs changed with
// the clock held (a group arriving and leaving, supply hours, a wing short, a squadron's readiness, stocks, the steering set elsewhere, the
// runway struck) and the texts follow, each asserted exactly; idle ticks rebuild nothing and allocate nothing; closed while the campaign runs on,
// reopened; no exception and nothing logged (Noesis's own log too). The window parsed and laid out by the game's Noesis on all five tabs at its
// real bounds (1100 x 560, 1824 x 900), and for an airfield (no Fleet tab), a port with no ships, and Career read-only; every binding of its XAML
// a public member of its model, each element read against its own data context.
internal static class BaseScreenViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public readonly List<string> Opened = new List<string>();
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;

        // (As the game's UnitCatalog.TypeOf: a ship's type, an aircraft's none.)
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            try
            {
                ShipSpec spec = _catalog.Ship(unitIni);
                return (spec.TypeAbbr, spec.TypeAbbr, _catalog.DisplayName(unitIni) ?? unitIni);
            }
            catch (Exception)
            {
                return ("", "", _catalog.DisplayName(unitIni) ?? unitIni);
            }
        }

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

    private sealed class Faces : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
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

        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Profile(string unitIni) => unitIni == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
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

    public static void MultiplayerAirliftFeedbackEndsWhenTheTransportLeavesItsQueue()
    {
        CampaignSim World() => TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.Base("vladivostok").depot = true;
            c.Base("knevichi").port = "vladivostok";
        });
        var sim = World();
        var state = sim.State;
        state.StockOf("chitose").Ammo["AirToAir"] = 0;
        state.StockOf("atsugi").Add("AirToAir", state.TargetOf("atsugi").AmmoOf("AirToAir") + 200);
        var pair = new SharedMapFixture(sim, World());
        var model = new BaseScreenViewModel(pair.Guest, pair.Guest.State.Base("chitose"),
            new Pictures(sim.Catalog), new Faces(), _ => { }, _ => { }, _ => { }, (_, _) => { });
        model.Refresh();
        model.AirliftCommand.Execute(null);
        model.AirliftCommand.Execute(null);
        Assert.True(pair.Sent.Count == 1, "one transport order per destination");
        pair.Receive();
        pair.Sync(presented: model.Refresh);
        Assert.True(model.AirliftMessage == "Transports loading.", "receipt belongs to the loading flight");
        var pending = state.PendingFlights.Single(p => p.Airlift?.ToBaseId == "chitose");
        state.PendingFlights.Remove(pending);
        pair.Sync(presented: model.Refresh);
        Assert.True(model.AirliftMessage.Length == 0, "no obsolete loading message");
    }

    public static void MultiplayerTheatrePanelsUseTheSameCampaignAndSubmitPurchasesToTheHost()
    {
        var host = NewSim();
        var guest = NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var link = new CampaignLink(host);
        var map = new GuestProjection();
        host.State.Points[host.State.PlayerSideId] += 350;
        var frame = link.Capture("Map", true, 0);
        guest.RemoteSeat = new MapClient();
        Assert.True(guest.RemoteSeat.Receive(frame, true), "guest map");
        map.Apply(guest, frame);
        string port = host.State.TaskForces.First(t => host.State.IsPlayerSide(t.SideId) && t.PortId != null).PortId;
        var pictures = new Pictures(host.Catalog);
        var faces = new Faces();
        ViewModel[] Panels(CampaignSim sim) => new ViewModel[]
        {
            new BaseScreenViewModel(sim, sim.State.Base(port), pictures, faces, t => { }, ini => { }, t => { }, (b, air) => { }),
            new AdmiraltyViewModel(sim, faces, t => { }, p => { }),
            new FleetViewModel(sim, pictures, t => { }, t => { }, f => { }, b => { }, b => { }),
            new ConvoysViewModel(sim, pictures, b => { }, b => { }, p => { }),
            new ProcurementViewModel(sim, pictures, faces),
            new EconomyViewModel(sim, pictures),
            new VictoryPanelViewModel(sim, pictures, p => { }),
            new FrontsViewModel(sim, pictures, p => { }, (a, b) => { })
        };
        var home = Panels(host);
        var away = Panels(guest);
        for (int i = 0; i < home.Length; i++)
        {
            home[i].Refresh();
            away[i].Refresh();
            var a = ((IStripPanel)home[i]).Header;
            var b = ((IStripPanel)away[i]).Header;
            void Compare() => Assert.True(a.Kpis.Select(k => k.Value).SequenceEqual(b.Kpis.Select(k => k.Value)),
                home[i].GetType().Name + " figures differ");
            Compare();
            if (a.Tabs == null) continue;
            for (int j = 0; j < a.Tabs.Items.Count; j++)
            {
                if (a.Tabs[j].Hidden) continue;
                Assert.True(!b.Tabs[j].Hidden, "same visible tabs");
                a.Tabs[j].Command.Execute(null);
                b.Tabs[j].Command.Execute(null);
                home[i].Refresh();
                away[i].Refresh();
                Compare();
            }
        }
        foreach (var panels in new[] { home, away })
        {
            var screen = panels.OfType<BaseScreenViewModel>().Single();
            screen.ShowCommandTab();
            screen.Refresh();
            var command = screen.CommandPanel;
            Assert.True(command.ControlRows.Count > 0 && command.ControlRows.All(row =>
                row.ControlVisibility == Visibility.Collapsed && row.ControlNote == "Shared control") &&
                command.ReplanVisibility == Visibility.Collapsed, "base controls cannot delegate or replan co-op forces");
            Assert.True(panels.OfType<AdmiraltyViewModel>().Single().PresetVisibility == Visibility.Collapsed,
                "no automation presets on either seat");
        }
        var settings = host.State.Command.Nodes.Select(n => n.Setting).ToArray();
        CommandPresets.Apply(host.State, CommandPreset.ReleaseEverything);
        Assert.True(settings.SequenceEqual(host.State.Command.Nodes.Select(n => n.Setting)), "no automation written through a stale preset");
        var yard = away.OfType<ProcurementViewModel>().Single();
        var logistics = away.OfType<ConvoysViewModel>().Single();
        MapRequest purchase = null;
        guest.SubmitOrder = request => purchase = request;
        Assert.True(yard.OrderCommand.CanExecute(null) && logistics.BuyCommand.CanExecute(null) &&
            away.OfType<BaseScreenViewModel>().Single().DecommissionCommand.CanExecute(null), "the same campaign actions are accessible");
        int points = guest.State.PointsOf(guest.State.PlayerSideId);
        logistics.BuyCommand.Execute(null);
        Assert.True(purchase?.Action == "decision" && GuestProjection.Unpack<Decision>(purchase.Type).Kind == "tonnage",
            "request the purchase without changing guest state");
        Assert.True(guest.State.PointsOf(guest.State.PlayerSideId) == points, "no guest-side purchases");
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

    private static void Ticks(BaseScreenViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(BaseScreenViewModel model, Pictures pictures, Faces faces, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups, portraits = faces.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups && faces.Lookups == portraits, $"{when}: idle ticks looked up pictures");
    }

    private static void Choose(BaseScreenViewModel model, PanelTab tab)
    {
        tab.Command.Execute(null);
        Assert.True(tab.On, $"(the {tab.Name} tab chosen)");
    }

    // The scene: our depot naval base with the most of our squadrons beside it (its airfield's too) and an airlift fleet if one is kept there; a
    // carrier group of ours brought into port there, short of three aircraft; points to pay for them.
    internal sealed class Scene
    {
        public BaseDefinition Port;
        public TaskForce Carrier;
        public Hull Deck;
        public ShipSpec DeckSpec;
    }

    private static int SquadronsAt(CampaignState state, BaseDefinition b)
    {
        string field = state.Definition.ColocatedAirfield(b)?.id;
        return state.Squadrons.Count(s => state.IsPlayerSide(s.SideId) && (s.BaseId == b.id || s.BaseId == field) && s.Airframes.Count > 0);
    }

    internal static Scene Set(CampaignSim sim)
    {
        CampaignState state = sim.State;
        string side = state.PlayerSideId;
        BaseDefinition port = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == side && state.IsDepot(b))
            .OrderByDescending(b => SquadronsAt(state, b)).ThenBy(b => b.id, StringComparer.Ordinal).First();
        TaskForce carrier = state.TaskForces.Where(t => t.SideId == side && t.Convoy == null && t.Ships.Any(s => CarrierWings.Tracked(sim.Catalog.Ship(s.UnitIni), s)))
            .OrderBy(t => t.Id).First();
        if (carrier.PortId != port.id)
        {
            carrier.PortId = port.id;
            carrier.InPortSince = state.Now.AddHours(-1);
            carrier.Position = state.Position(port);
        }
        Hull deck = carrier.Ships.First(s => CarrierWings.Tracked(sim.Catalog.Ship(s.UnitIni), s));
        ShipSpec spec = sim.Catalog.Ship(deck.UnitIni);
        string type = CarrierWings.Lines(spec, deck, whole: true).Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        CarrierWings.Lose(spec, deck, type, 3);
        state.Points[side] = 100000;
        return new Scene { Port = port, Carrier = carrier, Deck = deck, DeckSpec = spec };
    }

    // In Career, his post a sector the base is outside of.
    private static void PostOutside(CampaignState state, BaseDefinition b)
    {
        CommandTree tree = state.Command;
        foreach (CommandNode sector in tree.Fleets.SelectMany(f => tree.SectorsOf(f)).OrderBy(n => n.Id).ToList())
        {
            tree.PlayerNodeId = sector.Id;
            if (!Career.CommandsBase(state, b.id))
                return;
        }
        Assert.True(false, "(no post outside the base's command)");
    }

    private static TaskForceGroup CardOf(BaseScreenViewModel model, TaskForce t) => model.TaskForces.SingleOrDefault(g => g.TaskForce == t);

    // The IN PORT box's texts as the state has them, worked out here.
    private static (string, string) InPortOf(CampaignSim sim, BaseDefinition port)
    {
        var groups = sim.State.TaskForces.Where(t => t.PortId == port.id && t.Convoy == null && sim.State.IsPlayerSide(t.SideId)).ToList();
        int ships = groups.Sum(t => t.Ships.Count), supplying = groups.Count(t => sim.Logistics.HoursToSupply(t) > 0);
        return groups.Count == 0 ? ("none", "no ships in port") : ($"{groups.Count} group{(groups.Count == 1 ? "" : "s")}", $"{ships} ship{(ships == 1 ? "" : "s")} · {(supplying == 0 ? "all ready" : $"{supplying} supplying")}");
    }

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        Scene scene = Set(sim);
        BaseDefinition port = scene.Port;
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        var sortied = new List<TaskForce>();
        var details = new List<TaskForce>();
        var logistics = new List<(BaseDefinition, bool)>();
        var airOps = new List<string>();
        var model = new BaseScreenViewModel(sim, port, pictures, faces, sortied.Add, airOps.Add, details.Add, (b, airlifts) => logistics.Add((b, airlifts)));
        Ticks(model, 2);

        // The header: its one line, its KPIs, the tabs.
        string sideName = state.Definition.Side(state.PlayerSideId).name;
        Assert.True(model.Header.Title == port.name && model.Header.Context == $"Naval base · {sideName} · {(port.income > 0 ? $"+{port.income} points a day" : "no income")}"
                    || port.kind == BaseKind.Port && model.Header.Context.StartsWith("Port · "), $"the context line: {model.Header.Context}");
        Assert.True(model.Header.Kpis.Take(4).Select(k => k.Key).SequenceEqual(new[] { "IN PORT", "AIRCRAFT", "SUPPLY", "WEAPONS" }) && model.Header.Kpis[4].Key == "",
                    $"the KPIs: {string.Join(", ", model.Header.Kpis.Select(k => k.Key))}");
        var (inPort, inPortSub) = InPortOf(sim, port);
        Assert.True(model.Header[0].Value == inPort && model.Header[0].Sub == inPortSub, $"IN PORT: {model.Header[0].Value} / {model.Header[0].Sub}, wanted {inPort} / {inPortSub}");
        Assert.True(model.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Fleet", "Air", "Base", "Stocks", "Defences", "Refits", "Command" }) && model.FleetTab.On, "seven tabs (Refits left out of the row but at a fleet base), the Fleet first");
        Assert.True(model.FleetTab.Count == $"{model.TaskForces.Count} group{(model.TaskForces.Count == 1 ? "" : "s")}", $"the Fleet tab's count: {model.FleetTab.Count}");

        // The carrier's card: its line, its wing short: ((decks and fields) each type's open slots on a line of its own, "fly them
        // aboard from a field"; no Replace lost aircraft for the player any more).
        TaskForceGroup card = CardOf(model, scene.Carrier);
        Assert.True(card != null && card.Ships.Count == scene.Carrier.Ships.Count, "the carrier group's card with its ships");
        int lacking = sim.Wings.ReplenishCost(scene.Carrier).Aircraft;
        int Open(string text) => text.Split('\n').Skip(1).Sum(l => int.Parse(l.Substring(l.LastIndexOf(" · ", StringComparison.Ordinal) + 3).Split(' ')[0]));
        Assert.True(lacking >= 3 && card.WingText.Split('\n').Skip(1).All(l => l.EndsWith(" open: " + DetailsView.OpenHint)) && Open(card.WingText) == lacking,
                    $"the wing line: {card.WingText}");
        Assert.True(card.Line == BaseScreenList.GroupLine(scene.Carrier.Ships.Count, sim.Logistics.HoursToSupply(scene.Carrier), sim.Invasions.Battalions(scene.Carrier)),
                    $"its line: {card.Line}");
        Idle(model, pictures, faces, "the Fleet tab");

        // ---- Held clock: the other side changes, the window follows ----
        DateTime held = state.Now;
        // A group arriving, then leaving.
        TaskForce visitor = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.AtSea && t != scene.Carrier).OrderBy(t => t.Id).First();
        visitor.PortId = port.id;
        visitor.InPortSince = state.Now;
        Ticks(model, 1);
        (inPort, inPortSub) = InPortOf(sim, port);
        Assert.True(CardOf(model, visitor) != null && model.Header[0].Value == inPort && model.Header[0].Sub == inPortSub
                    && model.FleetTab.Count == $"{model.TaskForces.Count} groups", $"a group arrived: {model.Header[0].Value} / {model.Header[0].Sub} ({model.FleetTab.Count})");
        Assert.True(model.MoveTargets.Contains(visitor.Name) && !model.MoveTargets.Contains("New task force"), "a Move target; no New task force entry");
        // A group renamed elsewhere (its DETAILS): its card and the Move combo follow.
        string visitorName = visitor.Name;
        Assert.True(sim.Orders.Rename(visitor, "TF Renamed Elsewhere") == null, "(renamed)");
        Ticks(model, 1);
        Assert.True(CardOf(model, visitor).Name == "TF Renamed Elsewhere" && model.MoveTargets.Contains("TF Renamed Elsewhere") && !model.MoveTargets.Contains(visitorName),
                    $"the Move combo after a rename: {string.Join(", ", model.MoveTargets)}");
        visitor.PortId = null;
        Ticks(model, 1);
        Assert.True(CardOf(model, visitor) == null && !model.MoveTargets.Contains(visitor.Name), "and left");
        // Supply hours: a ship drained.
        Hull drained = scene.Carrier.Ships.First(s => !sim.Catalog.Ship(s.UnitIni).Nuclear && sim.Catalog.Ship(s.UnitIni).FuelT > 0);
        drained.Fuel = 0.4;
        Ticks(model, 1);
        double hours = sim.Logistics.HoursToSupply(scene.Carrier);
        BaseShipRow drainedRow = card.Ships.Single(r => r.Name == drained.Name && r.Fuel.Text == "fuel 40 %");
        Assert.True(hours > 0 && card.Line.Contains($" · supplying, about {Math.Ceiling(hours):0} h more") && drainedRow.Fuel.Short == false,
                    $"supply hours: {card.Line} ({hours:0.0} h)");
        drained.Fuel = 0.2;
        Ticks(model, 1);
        Assert.True(drainedRow.Fuel.Text == "fuel 20 %" && drainedRow.Fuel.Short, "short: amber");
        // A wing shorter.
        string type = CarrierWings.Lines(scene.DeckSpec, scene.Deck, whole: true).Keys.OrderBy(k => k, StringComparer.Ordinal).First();
        CarrierWings.Lose(scene.DeckSpec, scene.Deck, type, 1);
        Ticks(model, 1);
        Assert.True(Open(card.WingText) == lacking + 1, $"one more lost: {card.WingText}");
        // A squadron's readiness.
        Choose(model, model.AirTab);
        Squadron squadron = state.Squadrons.First(s => model.Squadrons.Any(r => r.Name == s.Name) && s.Airframes.Count > 1);
        SquadronRow row = model.Squadrons.First(r => r.Name == squadron.Name);
        squadron.Airframes[0].Status = AirframeStatus.Airborne;
        squadron.Airframes[1].Status = AirframeStatus.Maintenance;
        Ticks(model, 1);
        int ready = squadron.Airframes.Count(a => a.Status == AirframeStatus.Ready), arming = squadron.Airframes.Count(a => a.Status == AirframeStatus.Arming || a.Status == AirframeStatus.Armed),
            up = squadron.Airframes.Count(a => a.Status == AirframeStatus.Airborne), down = squadron.Airframes.Count(a => a.Status == AirframeStatus.Maintenance);
        Assert.True(row.Readiness == $"{ready} ready{(arming > 0 ? $" · {arming} arming" : "")} · {up} airborne · {down} maintenance"
                    && Math.Abs(row.AirborneWidth - SquadronRow.BarWidth * up / squadron.Airframes.Count) < 0.01, $"readiness: {row.Readiness}");
        Assert.True(row.Line == $"{squadron.Airframes.Count} aircraft · {squadron.Name}" && row.TypeName == sim.Catalog.DisplayName(squadron.Airframes[0].UnitIni), $"the row: {row.Line}");
        int total = model.Squadrons.Count == 0 ? 0 : state.Squadrons.Where(s => model.Squadrons.Any(r => r.Name == s.Name && s.Airframes.Count > 0) && s.AirliftOf == null
                                                                                 && (s.BaseId == port.id || s.BaseId == state.Definition.ColocatedAirfield(port)?.id)).Sum(s => s.Airframes.Count);
        Assert.True(model.Header[1].Value == $"{total}" && model.AirTab.Count == $"{model.Squadrons.Count} squadron{(model.Squadrons.Count == 1 ? "" : "s")}", $"AIRCRAFT: {model.Header[1].Value}");
        // (Q2.2's squadron rule) Its nations' flags, the most-flown first: one each.
        Assert.True(model.Squadrons.All(r => r.Flags.Count >= 1) && row.Flags.Count == Flags.NationsOf(state, squadron).Count && row.FlagNations.SequenceEqual(Flags.NationsOf(state, squadron)),
                    $"the row's flags: {row.Flags.Count} for {string.Join(", ", Flags.NationsOf(state, squadron))}");
        // AIR OPS from the row only, for its type; CampaignUI checks a Career field outside his command first (the line, the window
        // kept), then puts the window away and opens AIR OPS with that type (ShowAirOps(field, type), Q2.2).
        row.AirOpsCommand.Execute(null);
        Assert.True(airOps.Count == 1 && airOps[0] == squadron.Airframes[0].UnitIni, $"AIR OPS for the row's type: {string.Join(", ", airOps)}");
        string ui = File.ReadAllText(Path.Combine(typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value, "src", "UI", "CampaignUI.cs"));
        // (And a field in enemy hands: its line, the window kept too.)
        Assert.True(Regex.IsMatch(ui, @"type =>\s*\{\s*BaseDefinition field = [^;]+;\s*(//[^\n]*\s*)?if \(OutsideCommand\(Core\.Sim\.Career\.OutsideBaseText\(_sim\.State, field\.id(, LessonGates\.AirOps\(field\.id\))?\)\)\)\s*return;\s*(//[^\n]*\s*)*if \(OutsideCommand\(Core\.Sim\.AirOpsList\.EnemyHeldText\(_sim\.State, field\)\)\)\s*return;\s*CloseBase\(\);\s*(//[^\n]*\s*)?ShowAirOps\(field, type\);"),
                    "AIR OPS: outside his command or in enemy hands the window kept; else put away, the type preselected");
        Assert.True(model.Transports.Count > 0, "(an airlift fleet kept here)");
        if (model.Transports.Count > 0)
        {
            model.TransportsCommand.Execute(null);
            Assert.True(logistics.Last() == (port, true) && model.Transports[0].Line.EndsWith(" ready · they fly only as airlifts, on your order"), "the transports: Logistics · Airlifts");
        }
        Idle(model, pictures, faces, "the Air tab");
        // Stocks changing.
        Choose(model, model.StocksTab);
        BaseStock stock = state.StockOf(port.id);
        stock.ShipFuelT += 500;
        stock.Ammo["AntiShip"] = stock.AmmoOf("AntiShip") + 40;
        Ticks(model, 1);
        Assert.True(model.ShipFuel.Value == Supplies.Tonnes(stock.ShipFuelT), $"ship fuel: {model.ShipFuel.Value}");
        WeaponRow antiShip = model.Weapons.First(w => w.Name == SupplyClasses.Name(SupplyClass.AntiShip));
        int held40 = BaseScreenList.Weapons(stock, sim.Supply.CapacityOf(port), sim.Catalog).First(l => l.Class == SupplyClass.AntiShip).Has;
        Assert.True(antiShip.Rounds == $"{held40:N0}", $"anti-ship rounds: {antiShip.Rounds}, wanted {held40:N0}");
        int level = Supplies.Level(stock, sim.Supply.CapacityOf(port));
        Assert.True(model.Header[2].Value == $"{level} %" && model.Stocked == $"{level} %", $"SUPPLY {model.Header[2].Value}");
        // The sorts.
        model.RoundsSortCommand.Execute(null);
        Assert.True(model.RoundsTag == "up" && model.ClassTag == null && model.Weapons.Select(w => int.Parse(w.Rounds.Replace(",", ""))).SequenceEqual(model.Weapons.Select(w => int.Parse(w.Rounds.Replace(",", ""))).OrderByDescending(n => n)),
                    "by rounds, most first");
        model.RoundsSortCommand.Execute(null);
        Assert.True(model.RoundsTag == "down", "and the other way");
        model.CapacitySortCommand.Execute(null);
        model.ClassSortCommand.Execute(null);
        Assert.True(model.ClassTag == "up", "back by class");
        model.LogisticsCommand.Execute(null);
        Assert.True(logistics.Last() == (port, false), "Open in Logistics at the base");
        Idle(model, pictures, faces, "the Stocks tab");
        // The runway struck.
        state.RunwayDamagedUntil[port.id] = state.Now.AddHours(5);
        Ticks(model, 1);
        Assert.True(model.Runway == $"RUNWAY OUT until {TimeText.At(state.Now.AddHours(5), state.Now)}" && model.RunwayVisibility == Visibility.Visible, $"the runway chip: {model.Runway}");
        state.RunwayDamagedUntil.Remove(port.id);
        Ticks(model, 1);
        Assert.True(model.RunwayVisibility == Visibility.Collapsed, "repaired");
        // The Base tab.
        Choose(model, model.BaseTab);
        Ticks(model, 1);
        Assert.True(model.Coming.Select(c => c.Key).SequenceEqual(new[] { "LANE", "CONVOY", "AIRLIFT" }) && model.Coming[0].What == "its own output", "a depot's COMING IN");
        Assert.True(model.Role.Value.StartsWith("Depot") && model.Role.Sub.StartsWith("feeds ") && model.RoleTip != null && model.Income.Value == (port.income > 0 ? $"+{port.income} / day" : "none"),
                    $"the role: {model.Role.Value} / {model.Role.Sub}");
        Assert.True(model.AirliftVisibility == Visibility.Visible || !sim.Airlift.HasTransports(state.PlayerSideId), "(Airlift here offered)");
        if (model.AirliftVisibility == Visibility.Visible)
        {
            model.AirliftCommand.Execute(null);
            Assert.True(model.AirliftMessage.Length > 0, "Airlift here answered");
        }
        Assert.True(state.Now == held, "(the clock held)");

        // ---- The Command tab and the commander's column ----
        CommandTree tree = state.Command;
        CommandNode node = tree.NodeOfBase(port.id);
        BaseCommandPanel panel = model.CommandPanel;
        Choose(model, model.CommandTab);
        Ticks(model, 1);
        // ((1.0.3, A1) The port's row first in the Control block, its switch shown.)
        BaseControlRow portRow = panel.ControlRows[0];
        Assert.True(node != null && panel.ColumnVisibility == Visibility.Visible && panel.ControlBlockVisibility == Visibility.Visible && portRow.BaseId == port.id
                    && portRow.ControlVisibility == Visibility.Visible && panel.SteerVisibility == Visibility.Visible, "the commander and his steering");
        // A steering change made elsewhere (the Admiralty): shown.
        node.Steering.Stance = Stance.Attack;
        Ticks(model, 1);
        Assert.True(panel.Stances[0].On && !panel.Stances[1].On && !panel.Stances[2].On, "the stance set elsewhere");
        panel.Stances[2].Command.Execute(null);
        Assert.True(node.Steering.Stance == Stance.Defend && panel.Stances[2].On, "Defend");
        panel.Calls[1].Command.Execute(null);
        Assert.True(node.Steering.CallMe == CallMe.Every && panel.Calls[1].On, "Every battle");
        string first = panel.Priorities[0].Name, second = panel.Priorities[1].Name;
        panel.Priorities[1].UpCommand.Execute(null);
        Assert.True(panel.Priorities[0].Name == second && panel.Priorities[1].Name == first && !panel.Priorities[0].CanUp, "a priority up");
        panel.Priorities[0].DownCommand.Execute(null);
        Assert.True(panel.Priorities[0].Name == first, "and down again");
        double reserve = node.Reserve;
        panel.ReserveUpCommand.Execute(null);
        Assert.True(Math.Abs(node.Reserve - reserve - BaseOrders.ReserveStep) < 1e-9 && panel.Reserve == $"{node.Reserve * 100:0} %", $"the reserve up: {panel.Reserve}");
        panel.ReserveDownCommand.Execute(null);
        Assert.True(Math.Abs(node.Reserve - reserve) < 1e-9, "and down");
        // Control: direct, then delegated.
        // ((1.0.3, A1) From delegated, each answer under the block.)
        portRow.Control[1].Command.Execute(null);
        portRow.Control[0].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!tree.Automatic(node) && portRow.Control[0].On && panel.DimmedVisibility == Visibility.Visible && panel.Settings.All(s => s.Owner != "its commander")
                    && panel.ControlMessage.StartsWith("Under your direct control."), $"direct control: {panel.ControlMessage}");
        portRow.Control[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(tree.Automatic(node) && portRow.Control[1].On && panel.DimmedVisibility == Visibility.Collapsed && panel.ControlMessage.StartsWith("Delegated: "),
                    $"delegated: {panel.ControlMessage}");
        // A setting locked by the player (the Logistics window), then let go.
        node.Locked.Add(BaseOrders.Weapons);
        Ticks(model, 1);
        BaseCommandLine weapons = panel.Settings.Single(s => s.Key == BaseOrders.Weapons);
        Assert.True(weapons.Owner == "you · locked" && weapons.CommandVisibility == Visibility.Visible, $"locked: {weapons.Owner}");
        weapons.Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!node.Locked.Contains(BaseOrders.Weapons) && weapons.Owner == "its commander" && weapons.CommandVisibility == Visibility.Collapsed, "let the commander set it");
        panel.ReplanCommand.Execute(null);
        Assert.True(panel.Message.StartsWith("Its commander plans its standing missions again"), $"Replan: {panel.Message}");
        Idle(model, pictures, faces, "the Command tab");
        // Relieve, twice; a candidate picked.
        CommanderPerson was = Commanders.PersonOf(state, node);
        Assert.True(was != null, "(the base has its commander)");
        if (was != null)
        {
            Assert.True(panel.RelieveVisibility == Visibility.Visible && panel.Name == Commanders.Title(state, was) && panel.Since == $"since day {WarPapers.DayOfWar(state, was.Since)}",
                        $"his name: {panel.Name}, {panel.Since}");
            panel.RelieveCommand.Execute(null);
            Assert.True(panel.RelieveText == BaseCommandPanel.ConfirmText && Commanders.PersonOf(state, node) == was, "armed, not yet");
            panel.RelieveCommand.Execute(null);
            Ticks(model, 1);
            Assert.True(Commanders.PersonOf(state, node) == null && panel.Name == "Vacant" && panel.VacantVisibility == Visibility.Visible, "relieved: vacant");
            Assert.True(panel.Candidates.Count > 0 && panel.Countdown.Length > 0, $"(the vacancy's candidates: {panel.Candidates.Count}, {panel.VacantText})");
            if (panel.Candidates.Count > 0)
            {
                panel.Candidates[0].Command.Execute(null);
                Ticks(model, 1);
                Assert.True(Commanders.PersonOf(state, node) != null && panel.VacantVisibility == Visibility.Collapsed, "a candidate picked");
            }
        }

        // ---- The Fleet's orders ----
        Choose(model, model.FleetTab);
        Ticks(model, 1);
        card = CardOf(model, scene.Carrier);
        card.Name = "CVBG Test";
        Assert.True(scene.Carrier.Name == "CVBG Test" && model.MoveTargets.Contains("CVBG Test"), "renamed");
        card.DetailsCommand.Execute(null);
        Assert.True(details.Single() == scene.Carrier, "Details");
        // Ticking the name ticks all its ships.
        card.AllSelected = true;
        Assert.True(card.Ships.All(s => s.Selected) && model.Selection == $"{card.Ships.Count} ship{(card.Ships.Count == 1 ? "" : "s")} selected", $"all ticked: {model.Selection}");
        card.AllSelected = false;
        Assert.True(card.Ships.All(s => !s.Selected) && model.Selection == "No ship selected", "none");
        // Form a new task force from one escort, then move it back.
        int before = model.TaskForces.Count;
        BaseShipRow escort = card.Ships.Last(s => s.Ship != scene.Deck);
        escort.Selected = true;
        Assert.True(!card.AllSelected && model.Selection == "1 ship selected", "one ticked");
        model.FormCommand.Execute(null);
        Ticks(model, 1);
        TaskForce formed = state.TaskForces.Single(t => t.PortId == port.id && t.Ships.Contains(escort.Ship));
        Assert.True(formed != scene.Carrier && model.TaskForces.Count == before + 1 && model.Message == $"{formed.Name} formed with 1 ships.", $"formed: {model.Message}");
        TaskForceGroup formedCard = CardOf(model, formed);
        Assert.True(!formedCard.Ships.Single().Selected && model.Selection == "No ship selected", "the order given: its tick taken off");
        formedCard.AllSelected = true;
        Assert.True(formedCard.Ships.Single().Selected && model.Selection == "1 ship selected", "ticked by its group's name");
        model.MoveTarget = model.MoveTargets.IndexOf(scene.Carrier.Name);
        model.MoveCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(scene.Carrier.Ships.Contains(escort.Ship) && model.Message == $"1 ship moved to {scene.Carrier.Name}.", $"moved: {model.Message}");
        model.MoveCommand.Execute(null);
        Assert.True(model.Message == "Tick the ships to move first.", "nothing ticked");
        // Sortie.
        card = CardOf(model, scene.Carrier);
        card.SortieCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(sortied.Contains(scene.Carrier) && scene.Carrier.AtSea && CardOf(model, scene.Carrier) == null && !model.MoveTargets.Contains(scene.Carrier.Name), $"sortied: {model.Message}");
        Idle(model, pictures, faces, "after the orders");
        NothingLogged("the window's run");

        // ---- Closed while the campaign runs on, reopened ----
        Run(sim, 60);
        var again = new BaseScreenViewModel(sim, port, pictures, faces, sortied.Add, airOps.Add, details.Add, (b, a) => logistics.Add((b, a)));
        foreach (PanelTab tab in again.Tabs.Items)
        {
            Choose(again, tab);
            Ticks(again, 2);
        }
        Ticks(again, 2);
        Idle(again, pictures, faces, "reopened");
        // The clock running: its minute parts again, nothing logged.
        for (int i = 0; i < 6; i++)
        {
            Run(sim, 4);
            Ticks(again, 2);
        }
        NothingLogged("reopened and run");
    }

    // ((1.0.3, d23-yardicon: where ships join) The Shipyard role is where new ships join, as the map's crane: Darwin, the
    // Australian Fleet's base, not Fleet Base East (a depot only); the fleet's base picked elsewhere, the open screen follows at the next
    // refresh (its role signature holds FleetBasesVersion and OwnersVersion).
    public static void MultiplayerARequisitionAndOpenPortFollowAPausedFleetBaseChange()
    {
        var host = NewSim();
        var s = host.State;
        var fleet = s.Definition.FleetsOf("blue").Single(f => f.id == "australian_fleet");
        var other = SupplyChain.PortsOf(s, "blue", fleet).First(b => b.id != "darwin" && !s.IsDepot(b));
        var order = new BuildOrder { SideId = "blue", Id = s.NextId(), UnitIni = "usn_ff_knox_84", Nation = "US",
            FleetId = fleet.id, YardId = "darwin", Started = s.Now, Ordered = s.Now, Days = 10, Cost = 50 };
        s.BuildOrders.Add(order);
        var pair = new SharedMapFixture(host, NewSim());
        BaseScreenViewModel Port(CampaignSim sim, string id)
        {
            var screen = new BaseScreenViewModel(sim, sim.State.Base(id), new Pictures(sim.Catalog), new Faces(),
                t => { }, ini => { }, t => { }, (x, a) => { });
            Choose(screen, screen.StocksTab);
            screen.Refresh();
            return screen;
        }
        var seats = new[] { host, pair.Guest };
        var ports = seats.SelectMany(sim => new[] { Port(sim, "darwin"), Port(sim, other.id) }).ToArray();
        var yards = seats.Select(sim => new ProcurementViewModel(sim, new Pictures(sim.Catalog), new Faces())).ToArray();
        string Yard(ProcurementViewModel panel) => panel.Building.Single(row => row.OrderId == order.Id).Name;
        foreach (var panel in yards)
        {
            panel.Refresh();
            Assert.True(Yard(panel).Contains(s.Base("darwin").name), "original destination");
        }
        var before = ports.Select(p => p.ShipFuel.Sub).ToArray();
        Assert.True(SupplyChain.SetFleetBase(s, "blue", fleet, other) == null, "move the Australian fleet");
        pair.Sync();
        foreach (var panel in yards)
        {
            panel.Refresh();
            Assert.True(Yard(panel).Contains(other.name), "existing requisition follows the fleet before the next tick");
        }
        for (int i = 0; i < ports.Length; ++i)
        {
            var panel = ports[i];
            panel.Refresh();
            var fresh = Port(seats[i / 2], panel.Base.id);
            Assert.True(panel.ShipFuel.Sub == fresh.ShipFuel.Sub && panel.JetFuel.Sub == fresh.JetFuel.Sub &&
                panel.Role.Value == fresh.Role.Value, "warm and freshly opened capacities agree");
        }
        Assert.True(ports.Where((p, i) => p.ShipFuel.Sub != before[i]).Count() >= 2, "changed stock capacity on both seats");
        var target = yards[1].Building.Single(r => r.OrderId == order.Id);
        target.CancelCommand.Execute(null);
        int paid = s.PointsOf("blue");
        s.Now = order.Ordered.AddHours(Shipyards.CancelHours);
        var result = pair.Receive(refused: true);
        pair.Sync(presented: yards[1].Refresh);
        Assert.True(yards[1].Message == result.Error && yards[1].Message.Contains("no longer") &&
            s.PointsOf("blue") == paid && s.BuildOrders.Contains(order), "expired cancellation reports the actual refusal");
    }

    public static void TheShipyardRoleIsWhereShipsJoin()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Assert.True(state.PlayerSideId == "blue", "(blue's)");
        BaseScreenViewModel Open(string id)
        {
            var screen = new BaseScreenViewModel(sim, state.Definition.Base(id), new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { });
            Ticks(screen, 1);
            return screen;
        }
        BaseScreenViewModel darwin = Open("darwin"), sydney = Open("sydney");
        Assert.True(darwin.Role.Value == "Shipyard" && darwin.Role.Sub == "new ships delivered here", $"Darwin: {darwin.Role.Value} / {darwin.Role.Sub}");
        Assert.True(sydney.Role.Value == "Depot", $"Fleet Base East: {sydney.Role.Value}");
        FleetDefinition fleet = state.Definition.FleetsOf("blue").Single(f => f.id == "australian_fleet");
        BaseDefinition other = SupplyChain.PortsOf(state, "blue", fleet).First(b => b.id != "darwin" && !state.IsDepot(b));
        Assert.True(SupplyChain.SetFleetBase(state, "blue", fleet, other) == null, $"(the fleet's base at {other.name})");
        Ticks(darwin, 1);
        BaseDefinition moved = other;
        Assert.True(darwin.Role.Value != "Shipyard" && Open(moved.id).Role.Value == "Shipyard", $"followed: Darwin {darwin.Role.Value}, {moved.name} the yard");
    }

    // ((1.0.3, A1) Apra Harbor's Command tab: the port and Andersen AFB (its co-located airfield) as two rows of
    // the Control block, each its own switch on its own node. Direct control on Andersen's row sets Andersen's node Manual (Apra's left as it
    // was): its commander's flight arming stood down at once, the message line says so, and nothing of its commander's flies from Andersen
    // afterwards, his rounds run; Apra's row sets Apra's alone. A lone port's tab: one row. The commander column has no switch (no Control).
    public static void ThePortAndItsAirfieldEachHaveTheirSwitch()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 10);
        CommandTree tree = state.Command;
        BaseDefinition apra = state.Definition.Base("guam"), andersen = state.Definition.Base("andersen");
        Assert.True(state.Definition.ColocatedAirfield(apra) == andersen && state.OwnerOf("guam") == state.PlayerSideId && state.OwnerOf("andersen") == state.PlayerSideId,
                    "(Andersen AFB is Apra Harbor's airfield, both ours)");
        CommandNode apraNode = tree.NodeOfBase("guam"), fieldNode = tree.NodeOfBase("andersen");
        Assert.True(apraNode != null && fieldNode != null && apraNode != fieldNode, "(each its own node)");
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        var model = new BaseScreenViewModel(sim, apra, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 1);
        Choose(model, model.CommandTab);
        Ticks(model, 1);
        BaseCommandPanel panel = model.CommandPanel;
        Assert.True(typeof(BaseCommandPanel).GetProperty("Control") == null && typeof(BaseCommandPanel).GetProperty("ControlVisibility") == null, "no switch in the column");
        Assert.True(panel.ControlBlockVisibility == Visibility.Visible && panel.ControlRows.Count == 2 && panel.ControlRows[0].BaseId == "guam" && panel.ControlRows[1].BaseId == "andersen",
                    $"two rows, the port first: {string.Join(", ", panel.ControlRows.Select(r => r.BaseId))}");
        BaseControlRow portRow = panel.ControlRows[0], fieldRow = panel.ControlRows[1];
        int squadrons = state.Squadrons.Count(s => s.BaseId == "andersen" && s.AirliftOf == null && s.Airframes.Count > 0 && state.IsPlayerSide(s.SideId));
        int aircraft = state.Squadrons.Where(s => s.BaseId == "andersen" && s.AirliftOf == null && s.Airframes.Count > 0 && state.IsPlayerSide(s.SideId)).Sum(s => s.Airframes.Count);
        Assert.True(portRow.Name == "Apra Harbor" && portRow.Line.StartsWith("Naval base") && fieldRow.Name == "Andersen AFB"
                    && fieldRow.Line == $"Air base · {aircraft} aircraft, {squadrons} squadron{(squadrons == 1 ? "" : "s")}", $"their lines: {portRow.Line} / {fieldRow.Line}");
        Assert.True(portRow.ControlVisibility == Visibility.Visible && fieldRow.ControlVisibility == Visibility.Visible && fieldRow.Commander.Length > 0, "each its switch and commander");
        // Both delegated to begin with (through their own rows).
        foreach (BaseControlRow row in panel.ControlRows)
            if (!row.Control[1].On)
                row.Control[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(tree.Automatic(apraNode) && tree.Automatic(fieldNode) && portRow.Control[1].On && fieldRow.Control[1].On, "(both delegated)");
        // A flight of Andersen's commander arming (its aircraft's stores there).
        Squadron wing = state.Squadrons.Where(s => s.BaseId == "andersen" && s.AirliftOf == null && state.IsPlayerSide(s.SideId))
            .OrderByDescending(s => s.Airframes.Count(a => a.Status == AirframeStatus.Ready)).First();
        string ini = wing.Airframes[0].UnitIni;
        AircraftSpec spec = sim.Catalog.Aircraft(ini);
        Logistics.AddAircraftStores(state.StockOf("andersen"), sim.Catalog, spec, 6);
        SideAiState memory = tree.Memory ??= new SideAiState { SideId = state.PlayerSideId };
        memory.NextPlan = memory.NextReact = DateTime.MaxValue;
        var arming = new AirMissionTask { Mission = AirMission.Cap, SquadronId = wing.Id, UnitIni = ini, LoadoutName = spec.LoadoutsIn(state.Now.Year).First().Name, Callsign = "Test 1",
                                          Count = Math.Min(2, wing.Airframes.Count(a => a.Status == AirframeStatus.Ready)), Point = state.Position(andersen) };
        memory.Tasks.Add(arming);
        sim.Advance(state.Now.AddMinutes(1));
        Assert.True(arming.Launched && state.PendingFlights.Any(p => p.Id == arming.PendingId), "(Andersen's commander arming a flight)");
        // Direct control on Andersen's row: Andersen's node Manual, Apra's still delegated; the arming one stood down at once, said under the block.
        fieldRow.Control[0].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!tree.Automatic(fieldNode) && tree.Automatic(apraNode) && fieldRow.Control[0].On && portRow.Control[1].On, "Andersen's row sets Andersen's node alone");
        Assert.True(!memory.Tasks.Contains(arming) && !state.PendingFlights.Any(p => p.Id == arming.PendingId), "its commander's flight stood down at once");
        string line = AiCommander.RecalledLine("Andersen AFB", 1);
        Assert.True(panel.ControlMessage == "Under your direct control. " + line && state.Messages.Count(m => m.Text == line) == 1, $"the message line: {panel.ControlMessage}");
        // Nothing of its commander's flies from Andersen afterwards, his rounds run.
        memory.NextPlan = memory.NextReact = DateTime.MinValue;
        Run(sim, 120);
        Assert.True(!memory.Tasks.OfType<AirMissionTask>().Any(t => tree.NodeOfTask(state, t) == fieldNode), "no task of Andersen's commander since");
        Assert.True(!state.PendingFlights.Any(p => p.Commanded && state.Squadron(p.SquadronId)?.BaseId == "andersen"), "nothing armed for a commander at Andersen since");
        Assert.True(state.Messages.Count(m => m.Text.Contains("of its commander's flights recalled")) == 1, "the recall told once");
        // Apra's row sets Apra's node alone.
        Ticks(model, 1);
        portRow.Control[0].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(!tree.Automatic(apraNode) && !tree.Automatic(fieldNode) && portRow.Control[0].On && panel.ControlMessage == "Under your direct control.", $"Apra's row: {panel.ControlMessage}");
        fieldRow.Control[1].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(tree.Automatic(fieldNode) && !tree.Automatic(apraNode) && panel.ControlMessage.StartsWith("Delegated"), "Andersen delegated again, Apra kept");
        // (Andersen taken back elsewhere (a preset, the organigram): the line about its switch goes, the row follows.)
        tree.Set(fieldNode, Automation.Manual);
        tree.Sync(state);
        Ticks(model, 1);
        Assert.True(panel.ControlMessage == "" && fieldRow.Control[0].On, $"changed elsewhere: {panel.ControlMessage}");
        Idle(model, pictures, faces, "the Control block");
        // A port with no airfield beside it: one row.
        BaseDefinition lone = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId && state.Definition.ColocatedAirfield(b) == null)
            .OrderBy(b => b.id, StringComparer.Ordinal).First();
        var single = new BaseScreenViewModel(sim, lone, pictures, faces, t => { }, ini2 => { }, t => { }, (b, a) => { });
        Choose(single, single.CommandTab);
        Ticks(single, 1);
        Assert.True(single.CommandPanel.ControlRows.Count == 1 && single.CommandPanel.ControlRows[0].BaseId == lone.id, $"{lone.name}: one row");
        NothingLogged("the Control block");
    }

    // An airfield of ours: no Fleet tab, its KPIs AIRCRAFT / SUPPLY / WEAPONS; a port with no ships: its one line.
    public static void AnAirfieldAndAnEmptyPort()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 10);
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        BaseDefinition field = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId)
            .OrderByDescending(b => state.Squadrons.Count(s => s.BaseId == b.id)).First();
        var model = new BaseScreenViewModel(sim, field, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        Assert.True(model.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Air", "Base", "Stocks", "Defences", "Command" }) && model.AirTab.On && model.FleetTab.Visibility == Visibility.Collapsed,
                    "an airfield: no Fleet tab, the Air first");
        Assert.True(model.Header.Kpis.Take(3).Select(k => k.Key).SequenceEqual(new[] { "AIRCRAFT", "SUPPLY", "WEAPONS" }) && model.Header.Context.StartsWith("Airfield · "), "its KPIs");
        // (The tabs in the row: Refits is left out of it but at a fleet base.)
            foreach (PanelTab tab in model.Tabs.Items.Where(t => t.TabVisibility == Visibility.Visible))
            Choose(model, tab);
        Idle(model, pictures, faces, "an airfield");
        BaseDefinition empty = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId
                                                                 && !state.TaskForces.Any(t => t.PortId == b.id)).OrderBy(b => b.id, StringComparer.Ordinal).First();
        var port = new BaseScreenViewModel(sim, empty, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(port, 2);
        Assert.True(port.NoShipsVisibility == Visibility.Visible && port.TaskForces.Count == 0 && port.Header[0].Value == "none" && port.FleetTab.Count == "", "no ships in port");
        port.FormCommand.Execute(null);
        Assert.True(port.Message == "Tick the ships for the new task force first.", "nothing to form");
        Idle(port, pictures, faces, "an empty port");
        NothingLogged("an airfield and an empty port");
    }

    // In Career, a base outside his command: read-only (the line why, no Control switch, no steering, no Relieve), its groups' orders refused
    // with the line, their names plain text.
    public static void TheRealWindowRunsInCareerMode()
    {
        CampaignSim sim = NewSim(career: true);
        CampaignState state = sim.State;
        Run(sim, 30);
        Scene scene = Set(sim);
        CommandTree tree = state.Command;
        CommandNode baseNode = tree.NodeOfBase(scene.Port.id);
        PostOutside(state, scene.Port);
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        var sortied = new List<TaskForce>();
        var model = new BaseScreenViewModel(sim, scene.Port, pictures, faces, sortied.Add, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        BaseCommandPanel panel = model.CommandPanel;
        Assert.True(panel.OutsideVisibility == Visibility.Visible && panel.Outside == Career.OutsideBaseText(state, scene.Port.id)
                    && panel.RelieveVisibility == Visibility.Collapsed, $"read-only: {panel.Outside}");
        Choose(model, model.CommandTab);
        Ticks(model, 1);
        Assert.True(panel.SteerVisibility == Visibility.Collapsed && panel.NoSteer == Career.OutsideBaseText(state, scene.Port.id), $"no steering: {panel.NoSteer}");
        // ((1.0.3, A1) The port's row in the Control block: its commander and the line why in amber, no switch.)
        BaseControlRow portRow = panel.ControlRows[0];
        Assert.True(portRow.ControlVisibility == Visibility.Collapsed && portRow.Doing == Career.OutsideBaseText(state, scene.Port.id) && portRow.DoingBrush == AdmiraltyViewModel.Strained,
                    $"its row read-only: {portRow.Doing}");
        Stance stance = baseNode.Steering.Stance;
        panel.Stances[0].Command.Execute(null);
        portRow.Control[0].Command.Execute(null);
        Assert.True(baseNode.Steering.Stance == stance && tree.Automatic(baseNode), "nothing set outside his command");
        Choose(model, model.FleetTab);
        Ticks(model, 1);
        TaskForceGroup card = CardOf(model, scene.Carrier);
        Assert.True(!Career.Commands(state, scene.Carrier), "(the carrier group outside his command too)");
        if (!Career.Commands(state, scene.Carrier))
        {
            Assert.True(card.NameBoxVisibility == Visibility.Collapsed && card.NameTextVisibility == Visibility.Visible, "another commander's group: its name only shown");
            string name = scene.Carrier.Name;
            card.Name = "Not his";
            card.SortieCommand.Execute(null);
            Assert.True(scene.Carrier.Name == name && sortied.Count == 0 && model.Message == Career.OutsideText(state, scene.Carrier), $"its orders refused: {model.Message}");
        }
        Idle(model, pictures, faces, "career read-only");
        NothingLogged("the career window's run");
    }

    // (A name being typed with the clock running: "Alpha " in the box is the state's "Alpha" (Orders.Rename trims), and
    // the window's next refresh on a new minute pushed the state's name back, which took the space and put the caret at the start of the box. The box
    // is compared trimmed: a space typed before or after stays as typed; a name changed elsewhere still comes through; a blank box stays blank.
    public static void MultiplayerSync13RebindsSelectedPortShips()
    {
        CampaignSim sim = NewSim();
        Run(sim, 30);
        Scene scene = Set(sim);
        var model = new BaseScreenViewModel(sim, scene.Port, new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        var card = CardOf(model, scene.Carrier);
        var row = card.Ships.First();
        row.Tick(true);
        var ship = scene.Carrier.Ships[0];
        var copy = DynamicCampaignMod.Core.Multiplayer.GuestProjection.Unpack<Hull>(
            DynamicCampaignMod.Core.Multiplayer.GuestProjection.Pack(ship));
        copy.Damage = 0.25;
        scene.Carrier.Ships[0] = copy;
        Ticks(model, 2);
        var current = CardOf(model, scene.Carrier).Ships.First();
        Assert.True(ReferenceEquals(row, current) && current.Selected && ReferenceEquals(current.Ship, copy), "selection follows the current hull");
    }

    private static TaskForce AddDockedGroup(CampaignSim host, string port, string name)
    {
        var state = host.State;
        var group = new TaskForce { Id = state.NextId(), Name = name, PortId = port, Nation = "US",
            SideId = state.PlayerSideId, Position = state.Position(state.Base(port)), InPortSince = state.Now.AddHours(-10) };
        var hull = new Hull { Id = state.NextShipId(), Name = name, UnitIni = "usn_ff_knox_84", HomeId = port };
        Logistics.Fill(hull, host.Catalog.Ship(hull.UnitIni));
        group.Ships.Add(hull);
        state.TaskForces.Add(group);
        return group;
    }

    public static void MultiplayerStalePortNamesAndLateSortieReceiptsRespectTheVisibleCard()
    {
        foreach (bool dismiss in new[] { false, true })
        {
            const string port = "yokosuka";
            var host = NewSim();
            var guest = NewSim();
            var group = AddDockedGroup(host, port, "Source");
            GuestProjection.UseDirectCommand(host);
            GuestProjection.UseDirectCommand(guest);
            var link = new CampaignLink(host, () => 0);
            var projection = new GuestProjection();
            var seat = guest.RemoteSeat = new MapClient(() => 0);
            guest.GuestView = true;
            MapRequest sent = null;
            guest.SubmitOrder = q => { Assert.True(seat.Pending.Track(q, 0), "tracked request"); sent = q; };
            void Sync()
            {
                var frame = link.Capture("Map", true, 0);
                Assert.True(seat.Receive(frame, true), "fresh picture");
                projection.Apply(guest, frame);
                seat.Displayed(frame);
                seat.Pending.Tick(frame, 0, seat.PresentedSync, _ => { });
            }
            Sync();
            TaskForce selected = null;
            var panel = new BaseScreenViewModel(guest, guest.State.Base(port), new Pictures(guest.Catalog), new Faces(),
                t => selected = t, _ => { }, _ => { }, (_, _) => { });
            panel.Refresh();
            var card = panel.TaskForces.Single(t => t.TaskForce.Id == group.Id);
            Assert.True(host.Orders.Rename(group, "Updated") == null, "other commander renamed");
            Sync();
            card.Name = "Draft";
            guest.FlushRenames(long.MaxValue);
            Assert.True(seat.Renames.Review?.Text == "Draft" && sent == null, "first keystroke keeps the name on screen");
            seat.Renames.Resolve(seat.Renames.Review, group.Name, false);
            panel.Refresh();
            card = panel.TaskForces.Single(t => t.TaskForce.Id == group.Id);
            Assert.True(card.Name == "Updated", "kept the current name");
            card.SortieCommand.Execute(null);
            var first = sent;
            card.SortieCommand.Execute(null);
            Assert.True(first != null && first == sent, "double click did not displace the outstanding departure");
            seat.Backlogged = true;
            card.SortieCommand.Execute(null);
            seat.Backlogged = false;
            var result = link.Handle(sent, "Map");
            Assert.True(result.Error == null && group.AtSea, result.Error ?? "group sortied");
            seat.Pending.Receive(result);
            Assert.True(selected == null, "selection waits until the map is displayed");
            if (dismiss) panel.LeavePortScreen();
            Sync();
            Assert.True(dismiss ? selected == null : selected == guest.State.Mover(group.Id) && panel.Message != "Sent to host.",
                "only the still-open port focuses a confirmed departure");
        }
    }

    public static void MultiplayerARefusedDecommissionRestoresOnlyAnUneditedSelection()
    {
        foreach (bool newer in new[] { false, true })
        {
            var host = NewSim();
            const string port = "yokosuka";
            var group = AddDockedGroup(host, port, "Source");
            var spare = AddDockedGroup(host, port, "Reserve");
            var pair = new SharedMapFixture(host, NewSim());
            var screen = new BaseScreenViewModel(pair.Guest, pair.Guest.State.Base(port), new Pictures(host.Catalog),
                new Faces(), t => { }, ini => { }, t => { }, (b, air) => { });
            screen.Refresh();
            BaseShipRow Row(TaskForce g) => screen.TaskForces.Single(c => c.TaskForce.Id == g.Id).Ships.Single();
            Row(group).Selected = true;
            screen.DecommissionCommand.Execute(null);
            screen.DecommissionCommand.Execute(null);
            Assert.True(pair.Sent.Count == 1 && !Row(group).Selected, "a confirmed batch waits independently");
            if (newer) Row(spare).Selected = true;
            group.SailWhenCalm = true;
            var refusal = pair.Receive(refused: true);
            pair.Sync(presented: screen.Refresh);
            Assert.True(screen.Message == refusal.Error && Row(group).Selected != newer &&
                Row(spare).Selected == newer && group.Ships.Count == 1, "retain the valid draft and explain refusal");
            screen.DecommissionCommand.Execute(null);
            Assert.True(pair.Sent.Count == 0, "no rejected batch remains armed");
        }
    }

    public static void MultiplayerSuccessfulPortTransfersPreserveTheNextDraftOnLateConfirmation()
    {
        const string port = "yokosuka";
        var host = NewSim();
        var guest = NewSim();
        var ship = AddDockedGroup(host, port, "Source").Ships.Single();
        var first = AddDockedGroup(host, port, "First destination");
        var second = AddDockedGroup(host, port, "Second destination");
        var reserve = AddDockedGroup(host, port, "Reserve").Ships.Single();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        var sent = new List<MapRequest>();
        guest.SubmitOrder = sent.Add;
        BaseScreenViewModel Screen(CampaignSim sim) => new BaseScreenViewModel(sim, sim.State.Base(port),
            new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (b, air) => { });
        var home = Screen(host);
        var away = Screen(guest);
        void Sync()
        {
            var frame = link.Capture("Map", true, 0);
            Assert.True(seat.Receive(frame, true), "port update received");
            projection.Apply(guest, frame);
            seat.Displayed(frame);
            home.Refresh();
            away.Refresh();
        }
        BaseShipRow Row(BaseScreenViewModel panel, Hull hull) =>
            panel.TaskForces.SelectMany(c => c.Ships).Single(r => r.Ship.Id == hull.Id);
        void Select(BaseScreenViewModel panel, TaskForce target)
        {
            Row(panel, ship).Selected = true;
            panel.MoveTarget = panel.TaskForces.IndexOf(panel.TaskForces.Single(c => c.TaskForce.Id == target.Id));
        }
        Sync();
        Select(home, first);
        home.MoveCommand.Execute(null);
        Sync();
        Assert.True(first.Ships.Contains(ship) && !Row(home, ship).Selected && home.Message != DecisionGuard.Conflict &&
            Row(away, ship).TaskForce.Id == first.Id, "both seats see the host transfer without a conflict");

        Select(away, second);
        seat.Backlogged = true;
        away.MoveCommand.Execute(null);
        Assert.True(sent.Count == 0 && Row(away, ship).Selected, "a local refusal preserves the guest selection");
        seat.Backlogged = false;
        away.MoveCommand.Execute(null);
        var request = sent.Single();
        Assert.True(!Row(away, ship).Selected && seat.Pending.Track(request, 0), "only the queued batch is retired");
        Row(away, reserve).Selected = true;
        var reply = link.Handle(request, "Map");
        Assert.True(reply.Error == null && second.Ships.Contains(ship), "guest transfer applied");
        Sync();
        Assert.True(away.Message != DecisionGuard.Conflict && Row(away, ship).TaskForce.Id == second.Id &&
            Row(away, reserve).Selected, "the roster can arrive before the receipt without clearing the next draft");
        seat.Pending.Receive(reply);
        seat.Pending.Tick(seat.Frame, 0, seat.PresentedSync, error => Assert.True(error == null, "transfer confirmed"));
        Assert.True(!seat.Pending.Tracked(request.Number) && Row(away, reserve).Selected && !Row(away, ship).Selected &&
            away.Message == "Ships transferred.", "the late confirmation leaves the next draft alone");
    }

    public static void MultiplayerMoveDraftKeepsItsDestinationAndLosesStaleSelections()
    {
        var host = NewSim();
        const string port = "yokosuka";
        TaskForce Add(string name) => AddDockedGroup(host, port, name);
        var before = Add("Earlier row");
        var target = Add("Patrol");
        var other = Add("Patrol");
        var source = Add("Source");
        var reserve = Add("Reserve");
        var chosen = source.Ships.Single();
        var survivor = reserve.Ships.Single();
        var guest = NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        var link = new CampaignLink(host, () => 0);
        var projection = new GuestProjection();
        guest.GuestView = true;
        guest.RemoteSeat = new MapClient(() => 0);
        var requests = new List<MapRequest>();
        guest.SubmitOrder = requests.Add;

        BaseScreenViewModel Screen(CampaignSim sim) => new BaseScreenViewModel(sim, sim.State.Base(port),
            new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (b, air) => { });
        var panels = new[] { Screen(host), Screen(guest) };
        void Sync(bool refresh = true)
        {
            var frame = link.Capture("Map", true, 0);
            Assert.True(guest.RemoteSeat.Receive(frame, true), "receive port update");
            projection.Apply(guest, frame);
            guest.RemoteSeat.Displayed(frame);
            if (refresh)
                foreach (var panel in panels) Ticks(panel, 2);
        }
        int Row(BaseScreenViewModel panel, TaskForce group) =>
            panel.TaskForces.IndexOf(panel.TaskForces.Single(c => c.TaskForce.Id == group.Id));
        BaseShipRow SelectedShip(BaseScreenViewModel panel) =>
            panel.TaskForces.SelectMany(c => c.Ships).Single(r => r.Ship.Id == chosen.Id);
        Sync();
        foreach (var panel in panels)
        {
            SelectedShip(panel).Selected = true;
            panel.MoveTarget = Row(panel, target);
        }
        Assert.True(host.Orders.MoveShips(new[] { (before, 0) }, other) == null, "an earlier group disappears");
        Sync();
        foreach (var panel in panels)
            Assert.True(panel.MoveTarget == Row(panel, target) && SelectedShip(panel).Selected,
                "same destination even with duplicate group names and a shifted row");

        Assert.True(host.Orders.MoveShips(new[] { (other, 0) }, target) == null, "destination gains another ship");
        Sync(refresh: false);
        foreach (var panel in panels)
        {
            panel.MoveCommand.Execute(null);
            Assert.True(panel.Message == DecisionGuard.Conflict && panel.MoveTarget == Row(panel, target),
                "the same destination has a different roster before the next panel tick");
        }
        Assert.True(requests.Count == 0 && source.Ships.Contains(chosen), "the stale transfer has no effect on either seat");

        Assert.True(host.Orders.MoveShips(new[] { (target, 0), (target, 1) }, other) == null, "destination disappears");
        Sync();
        foreach (var panel in panels)
        {
            Assert.True(panel.MoveTarget < 0, "no replacement destination selected automatically");
            SelectedShip(panel).Selected = true;
            panel.MoveCommand.Execute(null);
            panel.TaskForces[Row(panel, reserve)].Ships.Single().Selected = true;
        }
        Assert.True(requests.Count == 0 && source.Ships.Contains(chosen), "neither seat moves to a fallback row");
        Assert.True(host.Orders.MoveShips(new[] { (source, 0) }, other) == null, "other commander transfers the selection");
        Sync();
        foreach (var panel in panels)
        {
            Assert.True(!panel.TaskForces.SelectMany(g => g.Ships).Any(r => r.Selected),
                "a changed source invalidates the full batch, including the untouched ship");
            panel.FormCommand.Execute(null);
        }
        Assert.True(requests.Count == 0 && other.Ships.Contains(chosen) && reserve.Ships.Contains(survivor),
            "a stale form action cannot undo the transfer or form a partial group");
    }

    public static void ANameBeingTypedKeepsItsSpaces()
    {
        CampaignSim sim = NewSim();
        Run(sim, 30);
        Scene scene = Set(sim);
        var model = new BaseScreenViewModel(sim, scene.Port, new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        TaskForceGroup card = CardOf(model, scene.Carrier);
        var told = new List<string>();
        card.PropertyChanged += (s, e) => told.Add(e.PropertyName);

        card.Name = "Alpha ";
        Assert.True(scene.Carrier.Name == "Alpha" && card.Name == "Alpha ", $"typed with a space after: the box '{card.Name}', the state '{scene.Carrier.Name}'");
        told.Clear();
        card.NameFromState();
        // (The clock runs on a minute and more: the figures' signature moves, and the window's refresh reads the names again.)
        Run(sim, 3);
        Ticks(model, 2);
        Assert.True(CardOf(model, scene.Carrier) == card && card.Name == "Alpha " && !told.Contains("Name"), $"the space stays, the box not written to: '{card.Name}' ({string.Join(", ", told)})");

        card.Name = " Alpha";
        card.NameFromState();
        Run(sim, 3);
        Ticks(model, 2);
        Assert.True(scene.Carrier.Name == "Alpha" && card.Name == " Alpha", $"a space before: the box '{card.Name}', the state '{scene.Carrier.Name}'");

        Assert.True(sim.Orders.Rename(scene.Carrier, "Bravo") == null, "(renamed elsewhere)");
        card.NameFromState();
        Assert.True(card.Name == "Bravo", $"a name changed elsewhere comes through: '{card.Name}'");

        card.Name = "";
        card.NameFromState();
        Assert.True(card.Name == "" && scene.Carrier.Name == "Bravo", $"an empty box stays as typed: '{card.Name}', the state '{scene.Carrier.Name}'");
        card.Name = "  ";
        card.NameFromState();
        Run(sim, 3);
        Ticks(model, 2);
        Assert.True(card.Name == "  " && scene.Carrier.Name == "Bravo", $"a blank box too: '{card.Name}', the state '{scene.Carrier.Name}'");
        NothingLogged("the name box");
    }

    // ((Q2.1) Open in Logistics and "Logistics · Airlifts": the real Logistics window's view model at the base on its Bases tab (an
    // airfield the list shows with its port: the port), or on its Airlifts tab; the strip's OpenLogistics opens that panel and shows it there,
    // and CampaignUI puts the BASE window away first (their source: the strip and CampaignUI need the game).
    public static void OpenInLogisticsShowsTheBase()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 10);
        var logistics = new ConvoysViewModel(sim, new Pictures(sim.Catalog), b => { }, b => { }, p => { });
        logistics.Refresh();
        BaseDefinition port = Set(sim).Port;
        logistics.ShowBase(port, false);
        Assert.True(logistics.SupplyTab.On && logistics.Bases.Single(r => r.Selected).BaseId == port.id, "at the base, on the Bases tab");
        BaseDefinition field = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && b.port != null && state.OwnerOf(b.id) == state.PlayerSideId && state.OwnerOf(b.port) == state.PlayerSideId)
            .OrderBy(b => logistics.Bases.Any(r => r.BaseId == b.id) ? 1 : 0).ThenBy(b => b.id, StringComparer.Ordinal).First();
        logistics.ShowBase(field, false);
        string wanted = logistics.Bases.Any(r => r.BaseId == field.id) ? field.id : field.port;
        Assert.True(logistics.Bases.Single(r => r.Selected).BaseId == wanted, $"an airfield: {wanted} ({field.id}, its port {field.port})");
        logistics.ShowBase(port, true);
        Assert.True(logistics.AirliftsTab.On && !logistics.SupplyTab.On, "Logistics · Airlifts: the Airlifts tab");
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string strip = File.ReadAllText(Path.Combine(repo, "src", "UI", "Strategy", "StrategyViewModel.cs")), ui = File.ReadAllText(Path.Combine(repo, "src", "UI", "CampaignUI.cs"));
        Assert.True(Regex.IsMatch(strip, @"internal void OpenLogistics\(BaseDefinition b, bool airlifts\)\s*\{\s*SetPanel\(ConvoysPanel\);\s*if \(_panel == ConvoysPanel\)\s*Convoys\.ShowBase\(b, airlifts\);"),
                    "the strip opens Logistics there");
        // ((Tutorial lessons, the lock in the UI) Logistics shut by the lessons: the line, the window kept; else put away first.)
        Assert.True(Regex.IsMatch(ui, @"\(at, airlifts\) =>\s*\{\s*(//[^\n]*\s*)*(if \(LessonRefuses\(LessonGates\.Panel\(""convoys""\)\)\)\s*return;\s*)?CloseBase\(\);\s*_strategy\.OpenLogistics\(at, airlifts\);"),
                    "the BASE window put away first");
        NothingLogged("Open in Logistics");
    }

    // ---- The window parsed and laid out ----

    private static string WindowXaml()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("BaseScreen.xaml"), Read);
    }

    // A text shown whole: as wide as it needs at its font (measured unbounded on a copy), no wider than its place. (Layout.Check passes a
    // trimmed text: its ellipsis fits.)
    private static bool Whole(TextBlock text)
    {
        var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFamily = text.FontFamily };
        probe.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
        return probe.DesiredSize.Width <= text.ActualWidth + 0.5 || text.TextWrapping == TextWrapping.Wrap && text.TextTrimming == TextTrimming.None;
    }

    // The window's bounds and, between them, the 1080p window at 150 % UI scale (1920 / 1.5 less the strip and the frame: about 1240 x 660).
    private static IEnumerable<(double, double)> Sizes => new[] { Layout.WindowSizes[0], (1240.0, 660.0), Layout.WindowSizes[1] };

    private static void LayOut(BaseScreenViewModel model, string xaml, string what)
    {
        foreach (var (width, height) in Sizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            // (As CampaignUI does each tick: the window's width to the base screen, its ships in one column or two.)
            model.ViewWidth = width;
            Assert.True(model.ShipColumns == (width >= BaseScreenViewModel.TwoColumnsFrom ? 2 : 1) && model.TaskForces.All(g => g.ShipColumns == model.ShipColumns),
                        $"{what} at {width}: {model.ShipColumns} columns of ships");
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            // (The tabs in the row: Refits is left out of it but at a fleet base.)
            foreach (PanelTab tab in model.Tabs.Items.Where(t => t.TabVisibility == Visibility.Visible))
            {
                Choose(model, tab);
                Ticks(model, 1);
                Layout.Settle(view, root, ref time);
                string where = $"{what}, {tab.Name} at {width} x {height}";
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
                Layout.Check(root, where);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                string own = tab.Name + "Scroll";
                // ((Custom weapons) The Refits tab side by side: the list's column has its own scroll too, one a column.)
                string[] expected = tab == model.RefitsTab && !model.Refits.Stacked ? new[] { "CommanderScroll", own, "RefitsListScroll" } : new[] { "CommanderScroll", own };
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(expected.OrderBy(n => n))
                            && scrolls.All(s => !Layout.Descendants(s).OfType<ScrollViewer>().Any(Layout.Shown)),
                            $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                foreach (ScrollViewer scroll in scrolls)
                {
                    Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= 0 && corner.X + scroll.ActualWidth <= width + 1 && scroll.ActualHeight > 150, $"{where}: {scroll.Name} at {corner.X:0}, {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                }
                if (tab == model.FleetTab && model.TaskForces.Count > 0)
                {
                    // (The bar pinned at the foot, whole, under the scroll.)
                    Button form = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.FormCommand);
                    Point at = form.TranslatePoint(new Point(0, 0), root);
                    // ((1.0.1 rq-sell) A line more for Decommission under the row in a narrow window.)
                    double under = model.DecommissionVisibility == Visibility.Visible && model.DecommissionRow == 1 ? 36 : 0;
                    Assert.True(Layout.Shown(form) && at.Y + form.ActualHeight <= height && at.Y > height - 80 - under, $"{where}: the bar at the foot ({at.Y:0})");
                    // ((Q2.1) Every ship's name and class, and every group's line, shown whole.)
                    var texts = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                    int checkedTexts = 0;
                    foreach (TaskForceGroup group in model.TaskForces)
                    {
                        foreach (TextBlock t in texts.Where(t => t.DataContext == group && t.Text == group.Line))
                        {
                            checkedTexts++;
                            Assert.True(Whole(t) && t.ActualHeight > 0, $"{where}: the line of {group.Name} cut ({t.ActualWidth:0} wide)");
                        }
                        foreach (BaseShipRow ship in group.Ships)
                            foreach (TextBlock t in texts.Where(t => t.DataContext == ship && (t.Text == ship.Name || t.Text == ship.Type)))
                            {
                                checkedTexts++;
                                Assert.True(Whole(t), $"{where}: \"{t.Text}\" cut to {t.ActualWidth:0}");
                            }
                    }
                    int shipCount = model.TaskForces.Sum(g => g.Ships.Count);
                    Assert.True(checkedTexts >= model.TaskForces.Count + shipCount, $"{where}: texts read ({checkedTexts})");
                }
            }
        }
    }

    // The Defences tab in the window itself: a full gauge amber, its bar inside its column, "on order" whole, names readable at every width, the columns
    // one above the other at the narrowest.
    public static void TheDefencesTabReadsWholeAtEveryWidth()
    {
        string xaml = WindowXaml();
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Scene scene = Set(sim);
        state.Points[state.PlayerSideId] = 5000;
        BaseDefinition b = scene.Port;
        var (_, mostSams) = sim.Invasions.LimitsOf(b);
        Assert.True(sim.Invasions.BuyDefence(b, sim.Invasions.OffersAt(b).First(o => o.tier == "radar")) == null, "(a radar on order)");
        string key = sim.Invasions.PlaceKey(b);
        while (sim.Invasions.SamSitesAt(b) < mostSams)
            state.Defenders[key].Add(new BaseDefender { Id = state.NextDefenderId(), SideId = state.PlayerSideId, UnitIni = "usa_sam_site_nike_hercules", Kind = DefenderKind.Sam, Bought = true });
        var model = new BaseScreenViewModel(sim, b, new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { });
        Ticks(model, 1);
        foreach (var (width, height) in Sizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            model.ViewWidth = width;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Choose(model, model.DefencesTab);
            Ticks(model, 1);
            Layout.Settle(view, root, ref time);
            string where = $"Defences at {width} x {height}";
            Layout.Check(root, where);
            Assert.True(model.Defences.Stacked == (width < BaseDefencesPanel.StackBelow), $"{where}: stacked {model.Defences.Stacked}");
            List<DependencyObject> all = Layout.Descendants(root).ToList();
            Border Named(object context, string name) => all.OfType<Border>().Single(e => e.Name == name && e.DataContext == context);
            FrameworkElement Track(object context) => all.OfType<FrameworkElement>().Single(e => e.Name == "GaugeTrack" && e.DataContext == context);
            Brush amber = (Brush)root.FindResource("Brush.Strained"), good = (Brush)root.FindResource("Brush.GoodBar");
            Assert.True(Named(model.Defences.SamsGauge, "GaugeBar").Background == amber && Named(model.Defences.PlacesGauge, "GaugeBar").Background == good, $"{where}: amber when full, the other not");
            foreach (DefenceGauge gauge in new[] { model.Defences.PlacesGauge, model.Defences.SamsGauge })
            {
                FrameworkElement track = Track(gauge);
                Point corner = track.TranslatePoint(new Point(0, 0), root);
                Assert.True(track.ActualWidth > 100 && track.ActualWidth <= 300.5 && corner.X + track.ActualWidth <= width, $"{where}: {gauge.Key}'s track {track.ActualWidth:0}");
                Assert.True(Math.Abs(Named(gauge, "GaugeBar").ActualWidth - track.ActualWidth) < 1, $"{where}: {gauge.Key}'s bar spans its track (a scale, not a width)");
            }
            List<TextBlock> texts = all.OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
            TextBlock onOrder = texts.Single(t => t.Text.StartsWith("on order · ", StringComparison.Ordinal));
            Assert.True(Whole(onOrder), $"{where}: \"{onOrder.Text}\" cut to {onOrder.ActualWidth:0}");
            TextBlock stands = texts.First(t => t.Text == "stands");
            Assert.True(Math.Abs(onOrder.TranslatePoint(new Point(0, 0), root).X - stands.TranslatePoint(new Point(0, 0), root).X) < 1, $"{where}: on order at {onOrder.TranslatePoint(new Point(0, 0), root).X:0}, stands at {stands.TranslatePoint(new Point(0, 0), root).X:0}");
            foreach (DefenceRow row in model.Defences.ForSale.SelectMany(g => g.Rows))
                foreach (TextBlock t in texts.Where(t => t.DataContext == row && t.Text == row.Name))
                    Assert.True(Whole(t), $"{where}: \"{t.Text}\" cut to {t.ActualWidth:0}");
        }
        NothingLogged("the Defences tab laid out");
    }

    // (Custom weapons) The Refits tab in the window itself: the list, a ship in port with the editor (Port holds on) and the card
    // of a change, a class without pools, the work in hand, read-only; whole at every width, the list beside the editor from StackBelow, above it when narrower; the weapon's name
    // given what the Shipyard guarantees ("RIM-66B Standard" and a year) at the narrowest, at 150 % and at 1824; REFIT and the card's figures whole, pinned under the scroll.
    public static void TheRefitsTabReadsWholeAtEveryWidth()
    {
        string xaml = WindowXaml();
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Points[state.PlayerSideId] = 500;
        state.Ranks[state.PlayerSideId] = 3;
        state.TaskForces.RemoveAll(t => t.PortId == "yokosuka");
        BaseRefitsViewModelTests.GivePools(sim);
        BaseDefinition b = state.Definition.Base("yokosuka");
        Hull Port(string unit, string name)
        {
            var ship = new Hull { Id = state.NextShipId(), UnitIni = unit, Name = name, HomeId = b.id };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            var group = new TaskForce { Id = state.NextId(), Name = $"TF {name}", SideId = state.PlayerSideId, Nation = "US", PortId = b.id, Position = state.Position(b), InPortSince = state.Now.AddHours(-10) };
            group.Ships.Add(ship);
            state.TaskForces.Add(group);
            return ship;
        }
        Port("usn_dd_spruance_abl", "USS Merrill");
        Port("usn_cg_ticonderoga", "USS Bunker Hill");
        Port("usn_ffg_oliver_hazard_perry_longhull", "USS Gary");
        Port("usn_dd_spruance", "USS Plain");
        Hull stump = Port("usn_dd_spruance_abl", "USS Stump");
        state.StockOf(b.id).Add("LandAttack", 100);
        Assert.True(sim.Refits.Order(b, state.TaskForces.First(t => t.Ships.Contains(stump)), stump, "LandAttack") == null, "(one in refit)");
        // (Few anti-ship missiles: the change is refused, its reason under REFIT, the row short.)
        state.StockOf(b.id).Clear();
        state.StockOf(b.id).Add("AntiShip", 2);
        var model = new BaseScreenViewModel(sim, b, new Pictures(sim.Catalog), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { });
        Ticks(model, 1);
        var probe = new TextBlock { Text = "RIM-66B Standard", FontSize = 12 };
        var year = new TextBlock { Text = "1967", FontSize = 11 };
        probe.Measure(new Size(1000, 100));
        year.Measure(new Size(1000, 100));
        foreach (var (width, height) in Sizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            model.ViewWidth = width;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Choose(model, model.RefitsTab);
            Ticks(model, 1);
            Assert.True(model.Refits.Stacked == (width < BaseRefitsPanel.StackBelow), $"{width}: stacked {model.Refits.Stacked}");
            foreach (string name in new[] { "USS Merrill", "USS Bunker Hill", "USS Stump" })
            {
                model.Refits.Groups.SelectMany(g => g.Rows).Single(r => r.Name == name).SelectCommand.Execute(null);
                Ticks(model, 1);
                if (name == "USS Merrill")
                {
                    model.Refits.Editor.SetRounds("Box", BaseRefitsViewModelTests.Tlam, 0);
                    model.Refits.Editor.SetRounds("Box", BaseRefitsViewModelTests.Tasm, 8);
                }
                Layout.Settle(view, root, ref time);
                string where = $"Refits, {name} at {width} x {height}";
                Layout.Check(root, where);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                string[] expected = model.Refits.Stacked ? new[] { "CommanderScroll", "RefitsScroll" } : new[] { "CommanderScroll", "RefitsListScroll", "RefitsScroll" };
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(expected.OrderBy(n => n)), $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
                ScrollViewer scroll = scrolls.Single(s => s.Name == "RefitsScroll");
                Point corner = scroll.TranslatePoint(new Point(0, 0), root);
                double right = corner.X + scroll.ActualWidth;
                Assert.True(scroll.ActualHeight > 120 && right <= width, $"{where}: the scroll {scroll.ActualWidth:0} x {scroll.ActualHeight:0}");
                List<TextBlock> texts = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                foreach (RefitShipRow row in model.Refits.Groups.SelectMany(g => g.Rows))
                    foreach (TextBlock t in texts.Where(t => t.DataContext == row && t.Text == row.State))
                        Assert.True(Whole(t) && t.TranslatePoint(new Point(0, 0), root).X + t.ActualWidth <= width, $"{where}: \"{t.Text}\" cut to {t.ActualWidth:0}");
                if (name == "USS Merrill")
                {
                    // The editor's rows inside the scroll, Port holds shown, the name's place as the Shipyard's.
                    List<FrameworkElement> numbers = Layout.Descendants(scroll).OfType<FrameworkElement>().Where(e => e.Name == "StoresRounds" && Layout.Shown(e)).ToList();
                    Assert.True(numbers.Count == 5 && numbers.All(n => n.TranslatePoint(new Point(n.ActualWidth, 0), root).X < right), $"{where}: the numbers ({numbers.Count})");
                    Assert.True(texts.Any(t => t.Text == "PORT HOLDS") && texts.Any(t => t.Text == "2 anti-ship"), $"{where}: Port holds");
                    foreach (FrameworkElement cell in Layout.Descendants(scroll).OfType<FrameworkElement>().Where(e => e.Name == "StoresNameCell" && Layout.Shown(e)))
                    {
                        double place = ((Grid)VisualTreeHelper.GetParent(cell)).ColumnDefinitions[2].ActualWidth - cell.Margin.Left;
                        Assert.True(place - year.DesiredSize.Width - 6 >= probe.DesiredSize.Width, $"{where}: the name's place {place:0} for {probe.DesiredSize.Width:0} and a year");
                    }
                    // The card pinned under the scroll: REFIT whole and greyed, the reason, the points and time whole; the status place outside the scroll.
                    FrameworkElement card = Layout.Descendants(root).OfType<FrameworkElement>().Single(e => e.Name == "RefitCard");
                    Point at = card.TranslatePoint(new Point(0, 0), root);
                    Assert.True(Layout.Shown(card) && at.Y >= corner.Y + scroll.ActualHeight - 1 && at.Y + card.ActualHeight <= height && at.X + card.ActualWidth <= width, $"{where}: the card at {at.Y:0} under {corner.Y + scroll.ActualHeight:0}");
                    Button refit = Layout.Descendants(card).OfType<Button>().Single(x => x.Command == model.Refits.RefitCommand);
                    Assert.True(Layout.Shown(refit) && !refit.IsEnabled && refit.ActualWidth == 150, $"{where}: REFIT greyed {refit.ActualWidth:0}");
                    foreach (string text in new[] { model.Refits.CardPoints, model.Refits.CardTime, model.Refits.RefitWhy, model.Refits.RefitText })
                    {
                        TextBlock t = Layout.Descendants(card).OfType<TextBlock>().First(x => Layout.Shown(x) && x.Text == text);
                        Assert.True(Whole(t), $"{where}: \"{text}\" cut to {t.ActualWidth:0}");
                    }
                    FrameworkElement status = Layout.Descendants(root).OfType<FrameworkElement>().Single(e => e.Name == "StoresStatusPlace");
                    Assert.True(Layout.Shown(status) && !Layout.Descendants(scroll).Contains(status), $"{where}: the status place outside the scroll");
                }
                if (name == "USS Stump")
                {
                    Button cancel = Layout.Descendants(root).OfType<Button>().Single(x => x.Command == model.Refits.CancelCommand);
                    Assert.True(Layout.Shown(cancel) && cancel.ActualWidth == 190, $"{where}: its button {cancel.ActualWidth:0}");
                    FrameworkElement bar = Layout.Descendants(root).OfType<Border>().First(x => x.DataContext == model.Refits && x.RenderTransform is ScaleTransform);
                    Assert.True(bar.ActualWidth > 100, $"{where}: the bar {bar.ActualWidth:0}");
                }
            }
        }
        // Read-only (view 4), at the widest.
        CampaignSim career = NewSim(career: true);
        CampaignState cs = career.State;
        cs.TaskForces.RemoveAll(t => t.PortId == "yokosuka");
        BaseRefitsViewModelTests.GivePools(career);
        var ship2 = new Hull { Id = cs.NextShipId(), UnitIni = "usn_dd_spruance_abl", Name = "USS Merrill", HomeId = "yokosuka" };
        Logistics.Fill(ship2, career.Catalog.Ship(ship2.UnitIni));
        var group2 = new TaskForce { Id = cs.NextId(), Name = "TF 70.3", SideId = cs.PlayerSideId, Nation = "US", PortId = "yokosuka", Position = cs.Position(cs.Definition.Base("yokosuka")), InPortSince = cs.Now.AddHours(-10) };
        group2.Ships.Add(ship2);
        cs.TaskForces.Add(group2);
        cs.Command.Sync(cs);
        // ((1.0.3, C2) A task force's post: a sector's orders refits now, from Commodore up.)
        cs.Command.PlayerNodeId = cs.Command.NodeOf(group2.Id).Id;
        var closed = new BaseScreenViewModel(career, cs.Definition.Base("yokosuka"), new Pictures(career.Catalog), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { });
        Ticks(closed, 1);
        var (w, h) = Layout.WindowSizes[1];
        var closedRoot = (FrameworkElement)GUI.ParseXaml(xaml);
        closedRoot.DataContext = new WindowStandIn { ViewWidth = w, ViewHeight = h, Body = closed, Header = closed.Header };
        closed.ViewWidth = w;
        View closedView = GUI.CreateView(closedRoot);
        closedView.SetSize((int)w, (int)h);
        double clock = 0;
        Choose(closed, closed.RefitsTab);
        Ticks(closed, 1);
        Layout.Settle(closedView, closedRoot, ref clock);
        Layout.Check(closedRoot, "Refits, read-only");
        Assert.True(closed.Refits.ClosedVisibility == Visibility.Visible && closed.Refits.ReadOnlyVisibility == Visibility.Visible, "(read-only)");
        Assert.True(!Layout.Descendants(closedRoot).OfType<FrameworkElement>().Any(e => e.Name == "StoresRounds" && Layout.Shown(e))
                    && Layout.Descendants(closedRoot).OfType<TextBlock>().Any(t => Layout.Shown(t) && t.Text == "HER WEAPONS"), "read-only: her weapons, no steppers");
        NothingLogged("the Refits tab laid out");
    }

    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string xaml = WindowXaml();
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        Scene scene = Set(sim);
        state.RunwayDamagedUntil[scene.Port.id] = state.Now.AddDays(2);
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        var model = new BaseScreenViewModel(sim, scene.Port, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        Assert.True(model.RunwayVisibility == Visibility.Visible, "(the runway chip shown)");
        LayOut(model, xaml, "a naval base");
        BaseDefinition field = state.Definition.bases.Where(b => b.kind == BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId)
            .OrderByDescending(b => state.Squadrons.Count(s => s.BaseId == b.id)).First();
        LayOut(new BaseScreenViewModel(sim, field, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { }), xaml, "an airfield");
        BaseDefinition empty = state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && state.OwnerOf(b.id) == state.PlayerSideId
                                                                 && !state.TaskForces.Any(t => t.PortId == b.id)).OrderBy(b => b.id, StringComparer.Ordinal).First();
        LayOut(new BaseScreenViewModel(sim, empty, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { }), xaml, "an empty port");
        // In Career, read-only.
        CampaignSim career = NewSim(career: true);
        Run(career, 30);
        Scene careerScene = Set(career);
        PostOutside(career.State, careerScene.Port);
        LayOut(new BaseScreenViewModel(career, careerScene.Port, new Pictures(career.Catalog), faces, t => { }, ini => { }, t => { }, (b, a) => { }), xaml, "career read-only");
        NothingLogged("the window laid out");
    }

    // Every {Binding a.b} of the BASE window's XAML is a public property of the model it binds to, each element read against its own data
    // context: the window's model at the root, the base screen's view model under DataContext="{Binding Body}", its commander's under
    // "{Binding CommandPanel}", each item template against its items' type, each ContentControl's template against its content's; the shared
    // SegmentItem, KpiBox and TabRow too; the shared header against the base screen's view model.
    public static void EveryBindingOfTheBaseWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Base", "BaseScreen.xaml"))).Root;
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
                    return typeof(BaseScreenViewModel);
                // (The chips' hidden copy of the tab row: the window's header.)
                if (path == "Header" && Regex.IsMatch(window, @"public PanelHeader Header\b"))
                    return typeof(PanelHeader);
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
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=") && !value.Contains("RelativeSource");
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
                if (path.Length == 0)
                {
                    // ({Binding} itself: a ContentControl's template read against its own context.)
                    if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                        Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), context, $"{where}/(itself)");
                    continue;
                }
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

        Walk(view, Window, "BaseScreen");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(BaseScreenViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "SegmentItem", "KpiBox", "TabRow", "ShipRow", "FuelGauge", "AmmoGauge", "Picture", "PictureWide", "FigureBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "BaseShipRow.Selected", "BaseShipRow.Note", "FleetGauge.Short", "TaskForceGroup.AllSelected", "TaskForceGroup.WingText","SquadronRow.ReadyWidth",
                     "TransportRow.Title", "ComingRow.Detail", "StockBox.Width", "WeaponRow.Capacity", "BaseCommandPanel.Stances", "BaseCommandPanel.ControlRows", "BaseControlRow.Control", "BaseControlRow.Glyph", "PriorityRow.CanUp",
                     "BaseCommandLine.Owner", "BaseCandidate.Command", "TraitTag.Brush", "CommanderPicture.Board", "BaseCommandPanel.Picture.Rank", "BaseScreenViewModel.FleetTab.Visibility",
                     "PanelHeader.Kpis", "Kpi.Warn", "SwitchChoice.Name" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
    }

    // ((1.0.1 rq-sell: only decommission, 35 % of the catalogue cost) The ticked ships' bar: "Decommission
    // · +N" while ships are ticked (N: 35 % of their classes' Shipyard prices), "Sure?" after a first press (nothing done yet), done on the second (the
    // ship gone, N points to the side, the group's card one ship shorter); another tick disarms it; the bar whole at every width with it shown. In
    // Career, a ship of his own task force may go, not his flagship nor the last ship of a Captain's command, nor a ship outside his command.
    public static void TheTickedShipsCanBeDecommissioned()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Run(sim, 30);
        Scene scene = Set(sim);
        var pictures = new Pictures(sim.Catalog);
        var faces = new Faces();
        var model = new BaseScreenViewModel(sim, scene.Port, pictures, faces, t => { }, ini => { }, t => { }, (b, a) => { });
        Ticks(model, 2);
        Assert.True(model.DecommissionVisibility == Visibility.Collapsed, "nothing ticked: no Decommission");
        TaskForceGroup card = CardOf(model, scene.Carrier);
        BaseShipRow escort = card.Ships.Last(s => s.Ship != scene.Deck);
        Hull ship = escort.Ship;
        CatalogueEntry entry = state.Definition.catalogue.FirstOrDefault(e => !e.aircraft && !e.ground && e.unit == ship.UnitIni && e.side == scene.Carrier.SideId);
        int price = sim.Shipyards.CostOf(entry ?? new CatalogueEntry { unit = ship.UnitIni, side = scene.Carrier.SideId });
        int back = (int)Math.Round(0.35 * price);
        Assert.True(price > 0 && sim.Shipyards.DecommissionPoints(ship, scene.Carrier.SideId) == back, $"35 % of her class's price {price}: {back}");
        escort.Selected = true;
        Assert.True(model.DecommissionVisibility == Visibility.Visible && model.DecommissionText == $"Decommission · +{back:N0}", $"ticked: {model.DecommissionText}");
        // As drawn beside the count where the row has room; in a narrower window on a line of its own under it, the count whole either way (at the
        // window's least width, 1100, the row can't hold all of them: the count was cut to nothing).
        foreach (double width in new[] { 1100.0, BaseScreenViewModel.DecommissionInlineFrom - 1, BaseScreenViewModel.DecommissionInlineFrom, 1824 })
        {
            var root = (FrameworkElement)GUI.ParseXaml(WindowXaml());
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = 660, Body = model, Header = model.Header };
            model.ViewWidth = width;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, 660);
            double time = 0;
            Layout.Settle(view, root, ref time);
            Button button = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.DecommissionCommand);
            Button form = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.FormCommand);
            TextBlock count = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == model.Selection && t.DataContext == model);
            double y = button.TranslatePoint(new Point(0, 0), root).Y, formY = form.TranslatePoint(new Point(0, 0), root).Y;
            bool inline = width >= BaseScreenViewModel.DecommissionInlineFrom;
            Assert.True(inline ? Math.Abs(y - formY) < 1 : y > formY + form.ActualHeight - 1, $"at {width}: {(inline ? "beside the count" : "under the row")} ({y:0}, {formY:0})");
            var probe = new TextBlock { Text = count.Text, FontSize = count.FontSize, FontFamily = count.FontFamily };
            probe.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
            // (Under the row, the count has the room it had before Decommission: at 1100 a few pixels short of whole, trimmed, as then.)
            Assert.True((inline ? count.ActualWidth >= probe.DesiredSize.Width - 0.5 : count.ActualWidth > 90) && Layout.Clipped(root).Count == 0,
                        $"at {width}: the count {(inline ? "whole" : "as before")} ({count.ActualWidth:0} of {probe.DesiredSize.Width:0}; {string.Join("; ", Layout.Clipped(root).Take(3))})");
        }
        // Laid out with it shown: the bar whole at every width.
        LayOut(model, WindowXaml(), "a ship ticked");
        Choose(model, model.FleetTab);
        Assert.True(escort.Selected && model.DecommissionVisibility == Visibility.Visible, "(still ticked)");
        int points = state.PointsOf(scene.Carrier.SideId), ships = scene.Carrier.Ships.Count;
        model.DecommissionCommand.Execute(null);
        Assert.True(model.DecommissionText == "Sure?" && scene.Carrier.Ships.Contains(ship) && state.PointsOf(scene.Carrier.SideId) == points
                    && model.Message == $"Decommission {ship.Name} for {back:N0} points: press again (she is gone for good).", $"first press: {model.Message}");
        // Another tick disarms it.
        card.Ships.First().Selected = true;
        Assert.True(model.DecommissionText.StartsWith("Decommission · +"), "another tick: disarmed");
        card.Ships.First().Selected = false;
        model.DecommissionCommand.Execute(null);
        model.DecommissionCommand.Execute(null);
        Ticks(model, 1);
        Assert.True(!scene.Carrier.Ships.Contains(ship) && scene.Carrier.Ships.Count == ships - 1 && state.PointsOf(scene.Carrier.SideId) == points + back
                    && model.Message == $"{ship.Name} decommissioned: {back:N0} points back." && CardOf(model, scene.Carrier).Ships.Count == ships - 1
                    && model.DecommissionVisibility == Visibility.Collapsed && state.Messages.Any(m => m.Text.Contains($"{ship.Name} decommissioned")), $"done: {model.Message}");
        model.DecommissionCommand.Execute(null);
        Assert.True(model.Message == "Tick the ships to decommission first.", "nothing ticked");
        // A carrier with aircraft up stays.
        state.Flights.Add(new Flight { Id = state.NextId(), SideId = scene.Carrier.SideId, CarrierHullId = scene.Deck.Id, Position = scene.Carrier.Position, UnitIni = "x" });
        Assert.True(sim.Shipyards.DecommissionRefused(scene.Carrier, scene.Deck) == $"{scene.Deck.Name} has aircraft in the air: land them first.", "her aircraft up");
        state.Flights.RemoveAll(f => f.CarrierHullId == scene.Deck.Id);
        NothingLogged("decommissioning");

        // In Career: his own task force (a Captain's).
        CampaignSim career = NewSim(career: true);
        Run(career, 30);
        Scene own = Set(career);
        CommandTree tree = career.State.Command;
        Assert.True(Career.SetPlayerNode(career.State, tree.NodeOf(own.Carrier.Id), tell: false) == null && Career.Commands(career.State, own.Carrier), "(his post: the carrier group)");
        career.State.CareerProgress.FlagshipHullId = own.Deck.Id;
        Assert.True(career.Shipyards.DecommissionRefused(own.Carrier, own.Deck) == $"{own.Deck.Name} is your flagship.", "not his flagship");
        Hull theirs = own.Carrier.Ships.Last(s => s != own.Deck);
        Assert.True(career.Shipyards.DecommissionRefused(own.Carrier, theirs) == null, "a ship of his own command may go");
        List<(TaskForce, Hull)> all = own.Carrier.Ships.Select(s => (own.Carrier, s)).ToList();
        career.State.CareerProgress.FlagshipHullId = 0;
        Assert.True(career.Shipyards.Decommission(all) == "The last ship of your command stays in service." && own.Carrier.Ships.Count == all.Count, "never all of a Captain's own");
        TaskForce other = career.State.TaskForces.First(t => career.State.IsPlayerSide(t.SideId) && t.Convoy == null && t != own.Carrier && !Career.Commands(career.State, t));
        other.PortId = own.Port.id;
        Assert.True(career.Shipyards.DecommissionRefused(other, other.Ships[0]) == Career.OutsideText(career.State, other), "outside his command: refused");
    }
}
