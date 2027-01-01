using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.Sim.Benchmarking;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.BottomBar;
using DynamicCampaignMod.UI.Contact;
using DynamicCampaignMod.UI.Details;
using DynamicCampaignMod.UI.Formation;
using FormationViewModel = DynamicCampaignMod.UI.Formation.FormationViewModel;
// (Game 0.9) The game has a MapLabelLayer of its own now (SeapowerUI); ours is meant here.
using MapLabelLayer = DynamicCampaignMod.UI.Map.MapLabelLayer;
// The game has a SeaPower.AutoResolve (its prototype).
using AutoResolve = DynamicCampaignMod.Core.Sim.AutoResolve;
using DynamicCampaignMod.UI.Forces;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Merge;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.UI.TopBar;
using DynamicCampaignMod.UI.Tutorial;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI
{
    // Everything the mod adds to the campaign screen, following the in-battle UI: top bar, grand strategy bar
    // down the left (Messages, Economy, Fleet, Bases, Convoys and the rest), bottom bar for the selection (with the air ops button,
    // or PORT for the base screen), formation manager, waypoint markers and range ring, contact rings, the
    // deployment scene and the base screen. Reads the simulation and the map selection; acts only through the
    // simulation's orders.
    // ((Rework E2) Partial: the fast-forward's menu and banner, CampaignUI.FastForward.cs.)
    internal sealed partial class CampaignUI
    {
        private const string PanelWindow = "panel";
        private const string ForcesWindow = "forces";
        private const string DetailsWindow = "details";
        private const string FormationWindow = "formation";
        private const string ReportWindow = "report";
        private const string VictoryWindow = "victory";
        private const string AutoResolveWindow = "autoresolve";
        private const string BriefingWindow = "briefing";
        // (0.25) An Admiralty order's or operation's outcome paper (ShowOutcome).
        private const string OutcomeWindow = "outcome";
        // (Rework D2) A peace offer's paper (ShowPeace).
        private const string PeaceWindow = "peace";
        private const string CheatsWindow = "cheats";
        // (Atlantic 1972) The test menu's base inspector, and whether double-clicking an enemy base opens it (Cheats: "Inspect enemy bases").
        private const string InspectorWindow = "baseInspector";
        private bool _inspectEnemyBases;
        // (0.25, Battle AI overhaul, package G) The Battle AI tests (Options, a developer's tool) and a test's report after it.
        private const string AiTestsWindow = "aiTests", AiTestReportWindow = "aiTestReport";
        private const string MergeWindow = "merge";
        private const string SplitWindow = "split";
        // (0.25: the mission context menu as its own draggable panel, like AIR OPS) The MISSION panel.
        private const string MissionWindow = "mission";
        // (Rework C2: the panel acts like the Formation Manager) The weather panel.
        private const string WeatherWindow = "weather";

        // The in-battle formation manager's geometry (Settings_UI_Tactical.ini, FormationManager_Geometry):
        // 12 px from the top-left corner (here below the top bar and right of the strategy bar), 320 x 300,
        // resizable.
        private static readonly WindowLayout ForcesLayout = new WindowLayout
        {
            // ((Rework M1f-3) Under the v5 top bar, TopBarView.BarHeight; a larger interface scale pulls it lower: WindowPlacement.)
            X = (float)Core.Sim.TopBarView.StripWidth + 12, Y = (float)Core.Sim.TopBarView.BarHeight + 12, Width = 320, Height = 300,
            MinWidth = 200, MinHeight = 100, MaxWidth = 400, MaxHeight = 800,
            CanResize = true, NoScroll = true,
        };

        // (Rework C2) The weather panel on the left too, under the Formation Manager (12 px below its default place), sized to its content
        // (NaN: auto; WindowService keeps it on screen, a smaller screen pulls it up); where the player drags it is remembered.
        private static readonly WindowLayout WeatherLayout = new WindowLayout
        {
            X = (float)Core.Sim.TopBarView.StripWidth + 12, Y = (float)Core.Sim.TopBarView.BarHeight + 12 + 300 + 12, Width = float.NaN, Height = float.NaN,
        };

        private const double MetresPerDegree = 111319.49079327358;

        private readonly CampaignSim _sim;
        private readonly MapMirror _mirror;
        private readonly TopBarViewModel _topBar;
        private readonly StrategyViewModel _strategy;
        private readonly BottomBarViewModel _bottomBar;
        private readonly ForcesViewModel _forces;
        // (0.25) The MISSION panel's one model: shown in its window while open, following the selection (FollowMission).
        private readonly Mission.MissionPanelViewModel _missionPanel;
        private readonly WaypointLayer _waypoints;
        private readonly EngagementLayer _engagementLayer = new EngagementLayer();
        private readonly ConvoyLayer _convoys;
        // (0.23) Stand-off strikes' missiles in flight.
        private readonly SalvoLayer _salvos;
        // ((Rework O1) The player's datums: a wedge from the sensor each.)
        private readonly DatumLayer _datums;
        // ((Rework O4) The satellites' coming passes: their swaths and times.)
        private readonly SatelliteLayer _satellites;
        // ((Rework O3) The enemy contacts' dead-reckoning arrows.)
        private readonly ReckonLayer _reckon;
        // ((Rework O1) The selected unit's horizon ring: its firm band.)
        private readonly HorizonLayer _horizon;
        // ((1.0.4 contact rings) The selected group's contact ring: the LAYERS switch "Contact ring".)
        private readonly ContactRingLayer _contactRing;
        // ((1.0.4) The missions given to flights still on the ground, while their field or carrier is selected or its AIR OPS open.)
        private readonly OrderLineLayer _orderLines;
        private readonly AdmiraltyLayer _admiraltyLayer;
        // ((Rework G9-7) The other commands' operations, and the switch shown only where they are.)
        private readonly OtherCommandsLayer _otherCommands;
        // ((Rework G9-6) The dashed line from the group sent to follow him.)
        private readonly GroupHelpLine _groupHelpLine;
        // ((Rework P7, package U) The enemy's beachheads his side sees: Map/EnemyBeachLayer.)
        private readonly EnemyBeachLayer _enemyBeaches;
        // ((1.0.1 package 7, item 8) Our beachheads and their lines over the beach: Map/OurBeachLayer.)
        private readonly OurBeachLayer _ourBeaches;
        private readonly FogLayer _fog;
        // ((F13) The seas' and countries' names, curved, fading with the zoom (Map/NameLayer).)
        private readonly NameLayer _names;
        // ((The lat/long marks along the map limits) The theatre's degree figures along its edge (Map/EdgeFigures).)
        private readonly EdgeFigures _edgeFigures;
        // (Rework C2) The weather panel's model and its overlay on the map (shown while the panel is open).
        private readonly WeatherPanel.WeatherViewModel _weather;
        private readonly WeatherMapLayer _weatherLayer;
        private bool _weatherShown;
        // The MAP flyout's Weather switch as last shown (the bottom bar and the panel's X move it too).
        private bool _weatherSwitch = WeatherWanted;
        // A click on a stack of map symbols goes through them (Map/StackCycle).
        private readonly StackCycle _stacks;
        // (Rework N1) Both sides' supply lanes on the map, always (Map/LaneLayer).
        private readonly LaneLayer _laneLayer;
        // ((0.25.1 TEST G7) The civil airways, while the test menu's "Show airways" is on (Map/AirwayLayer).)
        private readonly AirwayLayer _airwayLayer;
        // ((Rework F3) The player's side's sector borders and names, Options' "Sector borders" (Map/SectorLayer).)
        private readonly SectorLayer _sectorLayer;
        // ((Rework F5) The commanders' chevrons by our task forces and bases, Options' "Commander markers" (Map/CommandMarkerLayer).)
        private readonly CommandMarkerLayer _commandMarkers;
        // ((Rework H4) The land war on the map: the front line, the division counters, the key cities (Map/FrontLayer).)
        private readonly FrontLayer _frontLayer;
        private readonly BaseLayer _baseLayer;
        // ((0.25.1 TEST G5) The base and group names faded when zoomed far out.)
        private readonly LabelFade _labelFade;
        // ((Rework Q4.5) The groups' names restyled over their symbols (Map/MapLabelLayer).)
        private readonly MapLabelLayer _mapLabels;
        private readonly Action _mapLabelsFrame;
        private readonly Action _namesFrame, _edgeFiguresFrame, _labelFadeFrame, _viewerFrame, _oddsFrame, _testRunFrame, _frontsFrame;
        // (The map of this frame, for _namesFrame and _labelFadeFrame.)
        private MapControl.MapBase _frameMap;
        private FrameworkElement _topBarView, _strategyView, _bottomBarView, _bottomPlate;
        // ((Rework F5) The Admiralty organigram's mouse, let go in Detach.)
        private UI.Strategy.OrganigramPan _organigramPan;
        private UIElement _gameSelectionStrip;
        private object _lastSelection;
        // The group or flight the map keeps centred on (Follow), until another is selected, a panel opens or it is gone.
        private readonly MapFollow _follow;
        private BaseDefinition _panelBase;
        private TaskForce _selectWhenOnMap;
        private DeploymentViewModel _scene;
        private DeploymentLayer _sceneLayer;
        private FrameworkElement _sceneView;

        private bool SceneAttached => _sceneView != null &&
            CampaignView.Instance?.Content is Grid root && root.Children.Contains(_sceneView);

        // Applying the campaign snapshot can precede the guest panel refresh.
        internal bool DeploymentVisible(DynamicCampaignMod.Core.Multiplayer.MapPrompts prompt) =>
            prompt?.Contact != null && prompt.Odds == null && _contactData == prompt.Contact &&
            Singleton<MenuSystemViewModel>.InstanceExists() && Singleton<MenuSystemViewModel>.Instance.CurrentWindow is BlankMenuView &&
            !SavesOpen && !WindowService.IsOpen(OptionsWindow) && !WindowService.IsOpen(IntelWindow) &&
            _split == null && _mergeShown == null && !ReportOrEndOpen && !WindowService.IsOpen(AutoResolveWindow) &&
            !WindowService.IsOpen(FormationWindow) &&
            _sim.RemoteSeat?.Pending.EditingDeployment == false &&
            _scene?.Engagement.Id == prompt.Encounter && !_scene.EditingDeployment && !_scene.NeedsRebind && _scene.DisplayedKey == prompt.Deployment &&
            SceneAttached && ReferenceEquals(_sceneView.DataContext, _scene) &&
            _sceneView.Visibility == Visibility.Visible && _sceneView.ActualWidth > 0 && _sceneView.ActualHeight > 0;
        // ((0.26, battle viewer) The auto-resolved battle being watched (UI/Viewer): its window's model, plot and sounds, the dimming over the
        // campaign, the battle applied once (ViewedBattle), the clock's hold as it was before, and the game's pause menu last seen.)
        private const string ViewerWindow = "battleViewer";
        private Viewer.BattleViewerViewModel _viewer;
        private Viewer.ViewerPlot _viewerPlot;
        private Viewer.ViewerSounds _viewerSounds;
        private FrameworkElement _viewerDim;
        private ViewedBattle _viewed;
        private BattlePlan _viewedPlan;
        private bool _sharedViewer;
        private Func<bool> _checkpointAction;
        private Action<string> _checkpointAnswer;
        internal bool WaitingForDeployment { get; private set; }
        private int _checkpointFrame;
        internal bool PreparingCheckpoint => _checkpointAction != null;
        private bool _heldBeforeViewer;
        private object _pauseMenuSeen;
        private BaseScreenViewModel _baseScreen;
        private FrameworkElement _baseScreenView;
        // The player's choice for the formation manager (bottom bar toggle, its X); it gives way to the
        // deployment scene, the base screen and the strategy panels, and comes back after them. Kept in the options (0.22:
        // closed with its X, it came back after every battle and load).
        private bool _forcesShown;

        private static bool ForcesWanted
        {
            get => Game.Session.ModOptions.Current.ShowFormationManager;
            set
            {
                if (Game.Session.ModOptions.Current.ShowFormationManager == value)
                    return;
                Game.Session.ModOptions.Current.ShowFormationManager = value;
                Game.Session.ModOptions.Current.Save();
            }
        }

        // (Rework C2: the weather panel acts like the Formation Manager: the same hiding rules, remembered open or closed) The
        // player's choice for the weather panel (the bottom bar's WEATHER, its X), kept in the options.
        private static bool WeatherWanted
        {
            get => Game.Session.ModOptions.Current.ShowWeatherPanel;
            set
            {
                if (Game.Session.ModOptions.Current.ShowWeatherPanel == value)
                    return;
                Game.Session.ModOptions.Current.ShowWeatherPanel = value;
                Game.Session.ModOptions.Current.Save();
            }
        }
        // The merge met at sea the merge panel is open for, and the group the player had selected then (one of the two).
        private PendingMerge _mergeShown;
        private TaskForce _mergeSelected;
        private (int FromId, int IntoId) _meeting;

        public CampaignUI(CampaignSim sim, MapMirror mirror)
        {
            // (Game 0.9) The unit symbols' colour table made afresh for this campaign's views (Kit/IconPalette).
            IconPalette.Reset();
            _sim = sim;
            _mirror = mirror;
            if (!sim.GuestView)
            {
                sim.ReadPrompts = ReadPrompts;
                sim.DecidePrompt = DecidePrompt;
            }
            _follow = new MapFollow(sim.State);
            // (A new campaign: opened paused, with its SITREP, at the first tick.)
            _opening = Game.Session.CampaignSession.Fresh;
            Game.Session.CampaignSession.Fresh = false;
            _strategy = new StrategyViewModel(sim, OpenBase, ShowBase, ShowTaskForce, ShowDetails, p => Center(p.Lat, p.Lon), Peek, Following, Follow, ShowMessage,
                SelectOnMap, ShowAirOps, OpenBriefing, ReadSitrep, ShowCorpsCard);
            // ((Rework M1f-3) The v5 top bar opens the strategy bar's panels from its cards and bell.)
            _topBar = new TopBarViewModel(sim, _strategy);
            _topBar.SharedPause = PauseStatus;
            _topBar.OpenResult = RevealOutcome;
            // ((Rework E2) FAST-FORWARD's menu; the banner taken down as a run ends.)
            _topBar.FastForwardRequested = ToggleFastForwardMenu;
            // ((Rework M1e) His portrait and name: the Career panel.)
            _topBar.CareerRequested = ToggleCareer;
            // ((Rework M1f-3) The FLASH line's alert shown: its message as the Messages panel shows it, else the raid's place.)
            // ((Audit L48) Neither the cards' windows nor the FLASH line's Show over a contact's screen: the map is the contact's.)
            _topBar.Refused = () => _scene != null ? SceneRefusal : null;
            _topBar.FlashRequested = (message, where) =>
            {
                if (_scene != null)
                {
                    Game.Session.GameAlerts.Raise(SceneRefusal);
                    return;
                }
                if (message != null)
                    ShowMessage(message);
                else if (where is Core.Geo.GeoPoint at)
                    Center(at.Lat, at.Lon);
            };
            Game.Session.FastForwarding.Ended += FastForwardEnded;
            // (The Guide's icon lit until the Guide is first opened, remembered in the options, 0.22.)
            _strategy.GuideHint = !Game.Session.ModOptions.Current.GuideOpened;
            // (0.25, Battle AI overhaul, package G) The Options panel's Battle AI tests.
            _strategy.Options.OpenAiTests = OpenAiTests;
            // ((Rework M1f-3) Large portraits: the top bar's card at once.)
            _strategy.Options.PortraitsChanged = _topBar.PortraitsResized;
            // ((Rework M1f-3b) The Options button opens the Options window.)
            _strategy.OptionsShown = () => WindowService.IsOpen(OptionsWindow);
            _strategy.ToggleOptions = ToggleOptions;
            // ((Rework O6) The Intelligence button opens the INTELLIGENCE window; its Show closes it (the map centred), its
            // "Map layers..." opens the drawing tools' flyout on its INTEL row.)
            _strategy.IntelShown = () => WindowService.IsOpen(IntelWindow);
            _strategy.ToggleIntel = ToggleIntel;
            _strategy.ReportOpen = () => ReportOrEndOpen;
            // ((Tutorial lessons, the lock in the UI) The map tools flyout shut until a lesson opens it: CampaignUI.Lessons.)
            _strategy.Drawing.Refused = () => Lessons.Refused(_sim.State, LessonGates.Tools);
            _strategy.Intel.Close = () => WindowService.Close(IntelWindow);
            _strategy.Intel.OpenLayers = () =>
            {
                WindowService.Close(IntelWindow);
                _strategy.Drawing.FlyoutOpen = true;
            };
            // ((Rework G5) The operation planner's Place on map: the Admiralty window put away, the area placed on the map
            // (Map/PlanPick), the window back on its Orders tab.)
            _strategy.Admiralty.PlaceOnMap = request =>
            {
                _strategy.SetPanel(null);
                string refused = PlanPick.Begin(request, _strategy.OpenOffers);
                if (refused != null)
                    _strategy.OpenOffers();
                return refused;
            };
            // (0.26, auto-resolve step 4) The Victory panel's battle history reopens a report.
            _strategy.Victory.OpenReport = OpenReport;
            // ((Rework Q1.1) And the MESSAGES window's "Read the battle report", for a battle's lines (OpenReport puts the window away first).)
            _strategy.Messages.OpenReport = OpenReport;
            // ((Rework P7, package U) And its "Read the report" for a warning: the report in INTELLIGENCE, REPORTS.)
            _strategy.Messages.OpenIntelReport = OpenIntelReport;
            _strategy.PanelOpened += open =>
            {
                if (open)
                {
                    CloseBase();
                    _follow.Stop();
                    // ((Rework O6) The INTELLIGENCE window, a full window over the panels, put away for the panel.)
                    WindowService.Close(IntelWindow);
                    // (0.25, audit F37) A paper docked on the left (the SITREP, an Admiralty briefing) closes, as it does for a
                    // contact (OpenScene): the game's windows stand above the strategy panels, and it covered the panel's left
                    // side, the Guide's tabs included. A briefing opening closes the panel the other way round (OpenBriefing).
                    ClosePapers();
                }
                // ((Rework Q1.0) The panel's full window opened (another one closed first), or closed with its panel.)
                SyncStripWindow();
                UpdateForces();
                GuideClock();
                // ((Globe map, package 5) The Guide over the globe or not, at once (the clock may run under it); Tick is the backstop.)
                GlobeIdle.Cover(_strategy.GuideOpen);
                if (_strategy.GuideOpen && !Game.Session.ModOptions.Current.GuideOpened)
                {
                    Game.Session.ModOptions.Current.GuideOpened = true;
                    Game.Session.ModOptions.Current.Save();
                }
            };
            // (0.25, audit F39) Another panel or tab: the panels' one ScrollViewer back to its top (it kept the last one's offset).
            // ((0.25.1 TEST G4) The Shipyard's catalogue scrolls in a viewer of its own, ShipyardScroll: that one too.)
            // ((Rework Q1.0) The Fleet's own scroll (FleetScroll), and the strip window's body (BodyScroll) and the Shipyard's catalogue in it.)
            _strategy.Switched += () =>
            {
                (_strategyView?.FindName("PanelScroll") as ScrollViewer)?.ScrollToTop();
                (_strategyView?.FindName("FleetScroll") as ScrollViewer)?.ScrollToTop();
                FrameworkElement window = WindowService.ViewOf(StripWindow);
                (window?.FindName("BodyScroll") as ScrollViewer)?.ScrollToTop();
                (window?.FindName("ShipyardScroll") as ScrollViewer)?.ScrollToTop();
            };
            _strategy.StripShown = () => WindowService.IsOpen(StripWindow);
            // ((Custom weapons) The weapons editor's Shift-click and Shift-wheel step by ten: the game's keyboard.)
            StoresEditor.ShiftHeld = () => UnityEngine.Input.GetKey(UnityEngine.KeyCode.LeftShift) || UnityEngine.Input.GetKey(UnityEngine.KeyCode.RightShift);
            _bottomBar = new BottomBarViewModel(sim, Strategy.FleetPictures.Game, new BarOrders(sim), IsPanelOpenFor, SetPanelOpen, () => WindowService.IsOpen(ForcesWindow), SetForcesOpen, IsDetailsOpenFor, SetDetailsOpen,
                IsDeckOpenFor, SetDeckOpen, () => WindowService.IsOpen(WeatherWindow), SetWeatherOpen, () => WindowService.IsOpen(MissionWindow), SetMissionOpen, () => Game.Session.SharedCampaign.HostLink);
            _missionPanel = new Mission.MissionPanelViewModel(sim);
            _forces = new ForcesViewModel(sim, Strategy.FleetPictures.Game, SelectOnMap);
            _waypoints = new WaypointLayer(sim, () => !Deploying && _split == null);
            // (No orders while the deployment scene is up, nor while the player splits a group: 0.21.)
            // ((Rework E2) Nor while a fast-forward runs.)
            OrdersMenu.OrdersAllowed = () => !Deploying && _split == null && !Game.Session.FastForwarding.Active;
            OrdersMenu.SplitRequested = ShowSplit;
            OrdersMenu.AirOpsRequested = group => ShowDeckOps(group);
            OrdersMenu.MissionPanelRequested = ToggleMission;
            OrdersMenu.MissionPanelOpened = (mover, kind, chip) =>
            {
                SetMissionOpen(mover, true);
                if (!WindowService.IsOpen(MissionWindow))
                    return false;
                if (kind != null)
                    _missionPanel.ShowOrder(mover, kind.Value, chip);
                return true;
            };
            // (The right-click menu's "Details…": the unit's DETAILS panel, as the bottom bar's DETAILS opens it.)
            OrdersMenu.DetailsRequested = mover => SetDetailsOpen(mover, true);
            MissionPick.Select = taskForce =>
            {
                if (_mirror.GroupOf(taskForce) is GroupOfUnits group)
                    Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
            };
            _convoys = new ConvoyLayer(sim, ShowDetails, ShowEnemy);
            _salvos = new SalvoLayer(sim, ShowSalvo, () => _mirror.PixelsPerDegree);
            _datums = new DatumLayer(sim);
            _satellites = new SatelliteLayer(sim);
            _reckon = new ReckonLayer(sim);
            _horizon = new HorizonLayer(sim, mirror);
            _contactRing = new ContactRingLayer(sim, mirror);
            _orderLines = new OrderLineLayer(sim, mirror);
            _admiraltyLayer = new AdmiraltyLayer(sim);
            _otherCommands = new OtherCommandsLayer(sim);
            _groupHelpLine = new GroupHelpLine(sim);
            _enemyBeaches = new EnemyBeachLayer(sim, OpenFrontsRow);
            _ourBeaches = new OurBeachLayer(sim, OpenFrontsRow);
            _fog = new FogLayer(sim);
            _names = new NameLayer(sim.State.Definition);
            _edgeFigures = new EdgeFigures(sim.State.Definition.bounds);
            _weather = new WeatherPanel.WeatherViewModel(sim);
            _weatherLayer = new WeatherMapLayer(sim, _weather);
            _laneLayer = new LaneLayer(sim, () => _weatherLayer.Readout);
            _strategy.Drawing.LayerToggles = IntelLayers.MakeLayers(() => WeatherWanted, SetWeatherOpen);
            _stacks = new StackCycle(mirror, () => _waypoints.Map, () => !Game.Session.SharedCampaign.PanelHit && !Deploying && _split == null && !Game.Session.FastForwarding.Active);
            _airwayLayer = new AirwayLayer(sim);
            _sectorLayer = new SectorLayer(sim);
            _commandMarkers = new CommandMarkerLayer(sim);
            // ((Rework I1c) One of our corps counters clicked: its card.)
            _frontLayer = new FrontLayer(sim) { CorpsClicked = ShowCorps, ReportClicked = OpenIntelReport };
            _strategy.Intel.PickArrow = PickLandPlan;
            // (0.22.1) A double-click on the plane of a port drawn with its airfield opens that airfield's AIR OPS.
            // (The plane of a port of ours whose airfield the enemy holds comes here too (BaseLayer): ShowAirOps
            // says so in one line.)
            _baseLayer = new BaseLayer(sim, OpenBase, b =>
            {
                if (_scene == null)
                    ShowAirOps(b);
            });
            _labelFade = new LabelFade(_baseLayer, mirror);
            // ((Globe map, package 4) The datums' callouts under the bases' names.)
            _datums.Under = () => _baseLayer.Panel;
            _mapLabels = new MapLabelLayer(sim, mirror, _commandMarkers);
            _commandMarkers.Labels = _mapLabels;
            _mapLabelsFrame = _mapLabels.Frame;
            // ((Audit L10) Frame's parts made once: a closure and delegates each frame before, paused too.)
            _namesFrame = () => _names.Frame(_frameMap);
            _edgeFiguresFrame = () => _edgeFigures.Frame(_frameMap);
            _labelFadeFrame = () => _labelFade.Frame(_frameMap);
            _viewerFrame = () => ViewerFrame(UnityEngine.Time.unscaledDeltaTime);
            _oddsFrame = OddsFrame;
            _testRunFrame = TestRunFrame;
            _frontsFrame = () => _frontLayer.Frame();
            // ((Globe map, step 1) The globe's frame and what it is handed, made once.) ((Package 5: a black map with an error
            // instead) A globe that could not be made tells the player in the campaign error window.)
            // ((1.0.5) When the game is not the one the mod was built for, the globe failing is one more part of that: the
            // window keeps saying so, not the globe's own text over it.
            _globeFailed = (title, text) =>
            {
                if (!GameMismatch.Seen)
                    ShowError(title, text);
                else if (GameMismatch.Untold)
                {
                    GameMismatch.Told = true;
                    _mismatchTold();
                }
            };
            _mismatchTold = () => ShowError(GameMismatch.Title, GameMismatch.Text(GameMismatch.Version, null, Game.Session.CampaignDriver.ReportTo));
            _globeFrame = () => GlobeMap.Apply(Singleton<CampaignViewModel>.Instance.Map?.Map, _waypoints.Map, _sim.State.Definition.bounds, _globeFailed);
        }

        private readonly Action _globeFrame;
        private readonly Action<string, string> _globeFailed;
        // ((1.0.5) Tick's notice that the game is not the one the mod was built for, made once like the frames' delegates.)
        private readonly Action _mismatchTold;

        // Each part on its own (0.22): one that fails is logged and named in `failed`, and the rest comes up without it.
        public void Attach(System.Collections.Generic.List<string> failed = null)
        {
            void Part(string what, Action action)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    failed?.Add(what);
                    Plugin.Log.LogError($"Campaign screen, {what}: {e}");
                }
            }
            // ((Globe map, step 1: a total conversion, no more old map) The globe's state as for a new screen,
            // whatever the last one left (Detach does the same): the globe made at the first measured frame (Frame, GlobeMap).)
            Part("the globe's state", GlobeMap.Detached);
            // ((Globe map, package 2, day and night: the game's own version) The sun from the campaign's clock before
            // the globe is made (its palette reads it), said once in the log.)
            Part("the globe's sun", () => GlobeSun.Start(_sim.State.Now));
            Part("the game's icons and drawing templates", () =>
            {
                GameIcons.AddTo(CampaignView.Instance);
                GameTemplates.AddDrawingTo(CampaignView.Instance);
            });
            Part("the tooltip time", LengthenTooltips);
            Part("the bars", AttachBars);
            Part("the contact rings", _engagementLayer.Attach);
            Part("the fog", _fog.Attach);
            // ((F13) Right above the fog, under everything else.)
            Part("the map names", _names.Attach);
            // (The edge's degree figures with them, under everything else of ours.)
            Part("the edge's degree figures", _edgeFigures.Attach);
            Part("the drag timings", () => { MapPerf.Install(); MapPerf.Reset(); MapPerf.Active = true; });
            // (Rework C2) Right after the fog: above it (weather is seen everywhere), under the bases and units.
            Part("the weather overlay", _weatherLayer.Attach);
            Part("the stacks of map symbols", _stacks.Attach);
            // ((Rework F3) The sector borders above the weather, under the lanes.)
            Part("the sector borders", _sectorLayer.Attach);
            // ((Rework N1) Above the weather, under the bases and units.)
            Part("the sea lanes", _laneLayer.Attach);
            Part("the airways (test menu)", _airwayLayer.Attach);
            // ((Rework H4) Above the lanes, under the bases and units.)
            Part("the land fronts", _frontLayer.Attach);
            Part("the base markers", _baseLayer.Attach);
            // ((Rework F5) Above the units.)
            Part("the commander markers", _commandMarkers.Attach);
            Part("the drawing tools", _strategy.Drawing.Attach);
            Part("the convoys", _convoys.Attach);
            Part("the missiles in flight", _salvos.Attach);
            Part("the satellite passes", _satellites.Attach);
            Part("the datums", _datums.Attach);
            Part("the dead-reckoning arrows", _reckon.Attach);
            Part("the selected unit's horizon", _horizon.Attach);
            Part("the selected group's contact ring", _contactRing.Attach);
            Part("the orders of flights on the ground", _orderLines.Attach);
            Part("the Admiralty's areas", _admiraltyLayer.Attach);
            // ((Tutorial lessons)The lesson's ring and its bases' brackets: CampaignUI.Lessons.)
            Part("the lesson marks", AttachLessons);
            Part("the other commands' operations", _otherCommands.Attach);
            Part("the line of the group following him", _groupHelpLine.Attach);
            Part("the enemy's beachheads", _enemyBeaches.Attach);
            Part("our beachheads", _ourBeaches.Attach);
            Part("the waypoints", _waypoints.Attach);
            Part("the bases' panels", BindBaseDoubleClicks);
            Part("the groups' panels", BindGroupDoubleClicks);
            // Open at the start, as the in-battle formation manager.
            Part("the Formation Manager", UpdateForces);
        }

        // Noesis closes a tooltip 5 s after it opens, too short for the long ones here (0.23.3). ToolTipService.ShowDuration
        // is not inherited (the first try set it on the screen's root and a child still read 5000), so it is set on the
        // elements that own a tooltip: as the mouse moves over one, it and its ancestors get it, well before the tooltip's
        // own delay is up. This covers the XAML views, templates and map markers in the screen; popups (the right-click
        // menu) set it themselves.
        internal const int TooltipShowMs = 20000;

        private static DependencyObject _tooltipLast;

        private static void LengthenTooltips()
        {
            CampaignView.Instance.PreviewMouseMove += (sender, args) =>
            {
                DependencyObject at = args.Source as DependencyObject;
                if (at == null || ReferenceEquals(at, _tooltipLast))
                    return;
                _tooltipLast = at;
                for (; at != null; at = VisualTreeHelper.GetParent(at))
                    if (at is FrameworkElement owner && owner.ToolTip != null && ToolTipService.GetShowDuration(owner) != TooltipShowMs)
                        ToolTipService.SetShowDuration(owner, TooltipShowMs);
            };
        }

        private void AttachBars()
        {
            if (CampaignView.Instance.Content is Grid root)
            {
                // Top bar: row 0, above the map but below windows and the time controls.
                _topBarView = XamlLoader.Load("TopBar.xaml");
                _topBarView.DataContext = _topBar;
                Grid.SetRow(_topBarView, 0);
                Grid.SetColumnSpan(_topBarView, 2);
                root.Children.Insert(1, _topBarView);
                // ((Rework M1f-3) At the mod's interface scale; too narrow for its parts, it folds (TopBarViewModel.Sized, each tick from
                // the parts' measured widths: TopBarSized).)
                UiScale.Apply("topbar", _topBarView);
                _topPlate = _topBarView.FindName("Plate") as FrameworkElement;
                // ((Rework M1g-3) The game's theme keys its look asks for, with the game's values where its resources lack one.)
                GameTheme.Fallbacks(_topBarView, "top bar");
                _topBar.Refresh();

                // Strategy bar: down the left of row 0, below the top bar.
                _strategyView = XamlLoader.Load("StrategyBar.xaml");
                _strategyView.DataContext = _strategy;
                Grid.SetRow(_strategyView, 0);
                // (Across both columns, as the top bar: the full-screen Guide reaches the right edge, 0.21.1.)
                Grid.SetColumnSpan(_strategyView, 2);
                root.Children.Insert(2, _strategyView);
                UiScale.Apply("strategy", _strategyView);
                GameTheme.Fallbacks(_strategyView, "left strip");
                // ((The layer panel draws down from the tool button, not up) The map tools' flyout placed as it
                // opens, never per frame.)
                // (Worked out BEFORE it opens (the game sets its own popup's offset before opening it), corrected
                // once at Opened should the real height differ.)
                if (_strategyView.FindName("DrawToolsFlyout") is Popup flyout)
                {
                    _strategy.Drawing.BeforeFlyoutOpens = PlaceFlyoutBeforeOpening;
                    flyout.Opened += (sender, args) => PlaceFlyout(flyout);
                }
                else
                    Plugin.Log.LogWarning("Map tools flyout: not found in the strip; it opens where the XAML puts it.");
                // (The new Guide) Typing in the Encyclopedia's search doesn't reach the game's hotkeys; they come back however it goes (GuideClock).
                _strategyView.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_guideBox = args.NewFocus);
                };
                _strategyView.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndGuideTyping();
                };
                // ((Rework Q1.0) The Admiralty organigram's click and drag: attached as its window opens, SyncStripWindow.)

                // Bottom bar: in place of the game's selection strip (row 1, column 0), which only shows flag and name.
                _gameSelectionStrip = root.Children.OfType<ContentControl>().FirstOrDefault(c => Grid.GetRow(c) == 1 && Grid.GetColumn(c) == 0);
                if (_gameSelectionStrip != null)
                    _gameSelectionStrip.Visibility = Visibility.Collapsed;
                _bottomBarView = XamlLoader.Load("BottomBar.xaml");
                GameTheme.Fallbacks(_bottomBarView, "bottom bar");
                _bottomBarView.DataContext = _bottomBar;
                // ((Rework Q4.1) An overlay 52 high over the foot of the map on its plate, at the game's scale: Kit/BottomBarOverlay.)
                _bottomPlate = new Border { Background = GameTheme.Of("Brush.Window.Header"), BorderBrush = GameTheme.Of("Brush.Border.Normal"), BorderThickness = new Thickness(0, 1, 0, 0) };
                BottomBarOverlay.Attach(root, _bottomBarView, _bottomPlate);
                PlaceUnderTopBar();
                UiScale.Changed += UiScaleChanged;
            }
            else
            {
                Plugin.Log.LogWarning($"Campaign screen layout not as expected ({CampaignView.Instance.Content?.GetType().Name}); no top, strategy or bottom bar.");
            }
        }

        // ((Rework M1f-3) The top bar's parts, measured for its folding.)
        private FrameworkElement _topPlate;

        private void TopBarSized()
        {
            if (_topBarView == null || _topPlate == null)
                return;
            _topBar.Sized(_topBarView.ActualWidth, _topPlate.ActualWidth);
        }

        // ((Rework M1f-3) The screens that sit under the top bar start where it ends: its height (TopBarView.BarHeight) at the mod's
        // interface scale, in the screen's units (a root's margin is outside its own scale).)
        private void PlaceUnderTopBar()
        {
            var under = new Thickness(0, WindowService.TopBarHeight, 0, 0);
            // ((Rework Q2.1) The BASE window is a game window now, placed by the window service.)
            foreach (FrameworkElement view in new[] { _strategyView, _sceneView })
                if (view != null)
                    view.Margin = under;
            // ((Rework Q4.1) The strip's foot above the overlaid bar.)
            if (_strategyView != null)
                _strategyView.Margin = new Thickness(0, WindowService.TopBarHeight, 0, WindowService.BottomBarCover);
            PlaceSteps();
        }

        // ((Packages 3 to 5: the layer panel draws down from the tool button, not up) As the map tools'
        // flyout opens: its top level with its button's, moved up only by what would run past the bottom bar (Core/Sim/TopBarView.FlyoutOffset,
        // as the game places its own unit inspector). All in the strip's own units: the button's top in the strip's view, the flyout's height
        // measured now it is open (its lists' items made), the view's height (from under the top bar to above the bottom bar; the mod's
        // interface scale is the view's LayoutTransform, outside these). Only at an opening; should it read 0 (not measured), the offset stays.
        // ((The offset set in Opened came after the popup was already open) Now worked out BEFORE it opens
        // (PlaceFlyoutBeforeOpening, from DrawingTools.FlyoutOpen's setter: the button and the strip measured then, the flyout's height from its
        // last opening, or TopBarView.FlyoutHeight's sums for the first), and Opened only corrects it: should the measured offset differ,
        // it is set and the flyout closed and opened once more at the next frame (_reopenFlyout), so a Noesis that does not move an open popup
        // still shows it in its place; that second Opened finds the same value and stops (_flyoutReopened guards a loop).
        private int _flyoutLogs, _flyoutWarnings;
        private double _flyoutHeight = double.NaN;
        private bool _reopenFlyout, _flyoutReopened;

        private void PlaceFlyoutBeforeOpening()
        {
            try
            {
                if (!(_strategyView?.FindName("DrawToolsButton") is FrameworkElement button))
                {
                    FlyoutWarning("the button is missing before opening");
                    return;
                }
                double height = _flyoutHeight > 0 ? _flyoutHeight
                    : TopBarView.FlyoutHeight(Math.Max(_strategy.Drawing.LayerToggles?.Count ?? 0, _strategy.Drawing.IntelToggles?.Count ?? 0));
                double top = button.TranslatePoint(new Point(0, 0), _strategyView).Y, strip = _strategyView.ActualHeight;
                if (!(strip > 0))
                {
                    FlyoutWarning("the strip has no height yet before opening");
                    return;
                }
                _strategy.Drawing.FlyoutOffset = (float)TopBarView.FlyoutOffset(top, height, strip);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Map tools flyout: not placed before opening ({e.Message}).");
            }
        }

        private void PlaceFlyout(Popup flyout)
        {
            try
            {
                if (!(_strategyView?.FindName("DrawToolsButton") is FrameworkElement button) || !(flyout.Child is FrameworkElement child))
                {
                    FlyoutWarning("the button or the flyout's content is missing at Opened");
                    return;
                }
                child.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                double top = button.TranslatePoint(new Point(0, 0), _strategyView).Y, height = child.DesiredSize.Height, strip = _strategyView.ActualHeight;
                if (!(height > 0) || !(strip > 0))
                {
                    FlyoutWarning($"measured {height:0} high in a strip {strip:0} high at Opened");
                    return;
                }
                _flyoutHeight = height;
                float offset = (float)TopBarView.FlyoutOffset(top, height, strip), before = _strategy.Drawing.FlyoutOffset;
                bool reopen = Math.Abs(offset - before) > 0.5f && !_flyoutReopened;
                _flyoutReopened = false;
                if (Math.Abs(offset - before) > 0.5f)
                    _strategy.Drawing.FlyoutOffset = offset;
                if (reopen)
                    _reopenFlyout = true;
                if (_flyoutLogs++ < 3)
                    Plugin.Log.LogInfo($"Map tools flyout: {height:0} high from its button at {top:0} in a strip {strip:0} high: offset {offset:0} "
                                       + $"({(offset == 0 ? "drops down from the button" : "moved up to stay above the bottom bar")}; UI scale x{UiScale.Factor:0.##})"
                                       + $"{(reopen ? $"; {before:0} before opening, so opened once more" : "")}.");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Map tools flyout: not placed ({e.Message}).");
            }
        }

        // (Frame: one bool read) The once-more opening asked by PlaceFlyout, out of the Popup's own event.
        private void ReopenFlyout()
        {
            _reopenFlyout = false;
            if (!_strategy.Drawing.FlyoutOpen)
                return;
            _flyoutReopened = true;
            _strategy.Drawing.FlyoutOpen = false;
            _strategy.Drawing.FlyoutOpen = true;
        }

        private void FlyoutWarning(string what)
        {
            if (_flyoutWarnings++ < 5)
                Plugin.Log.LogWarning($"Map tools flyout: not placed ({what}); its offset stays {_strategy.Drawing.FlyoutOffset:0}.");
        }

        // (UiScale.Changed: the slider moved, or the game's own UI scale) The roots are scaled already; what sits under the top bar moves, the
        // top bar keeps the game's time controls' room, the windows are placed again at their next tick.
        private void UiScaleChanged()
        {
            PlaceUnderTopBar();
            _topBar.Scaled();
            _strategy.ScaleChanged();
        }

        // Each part on its own, as Attach (one that never came up mustn't keep the others up).
        public void Detach()
        {
            foreach (Action part in new Action[]
                     {
                         // ((Globe map, step 1) The globe down first, before anything of the screen or its scene goes; made again on the next screen.)
                         GlobeMap.Detached,
                         // ((0.26, auto-resolve test menu) A watched test's panel not opened again; a test's runs dropped.)
                         () => { _reopenTests = false; _testRun?.Cancel(); _testRun = null; CloseViewer(); },
                         // ((Audit M19) The Save and INTELLIGENCE boxes' hold on the hotkeys let go too, as F7's.)
                         CloseScene, CloseBase, EndCheatsTyping, EndSavesTyping,
                         () => { EndIntelTyping(); _intelView = null; }, WindowService.CloseAll, _waypoints.Detach,
                         _convoys.Detach, _admiraltyLayer.Detach, DetachLessons, _otherCommands.Detach, _groupHelpLine.Detach, _enemyBeaches.Detach, _ourBeaches.Detach, _fog.Detach, _baseLayer.Detach, _strategy.Drawing.Detach, _engagementLayer.Detach,
                         _salvos.Detach, _satellites.Detach, _datums.Detach, _reckon.Detach, _horizon.Detach, _contactRing.Detach, _orderLines.Detach, _weatherLayer.Detach, _stacks.Detach, _laneLayer.Detach, _airwayLayer.Detach, _sectorLayer.Detach, _mapLabels.Detach, _commandMarkers.Detach, _frontLayer.Detach, _names.Detach, _edgeFigures.Detach,
                         // ((Audit H01) The last element under the mouse let go: it held the old screen's tree.)
                         () => { MapPerf.Active = false; BakedLine.Forget(); _tooltipLast = null; },
                         // (The map's scale not known again until the next screen's first frame: every move placed.)
                         () => _mirror.PixelsPerDegree = 0,
                         // ((Rework E2) The banner and the blur go with the screen.)
                         () => { Game.Session.FastForwarding.Ended -= FastForwardEnded; HideFastForward(); },
                         // ((F5a) The organigram's mouse let go of the Admiralty and of the view.)
                         () => { _organigramPan?.Detach(); _organigramPan = null; _stripShown = null; },
                         // ((Rework M1f-3) The interface scale let go of the screen's roots.)
                         () =>
                         {
                             UI.Map.MapLabels.Forget();
                             UiScale.Changed -= UiScaleChanged;
                             foreach (string key in new[] { "topbar", "strategy", "bottombar", "scene", "ffbanner" })
                                 UiScale.Forget(key);
                         },
                     })
            {
                try
                {
                    part();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Campaign screen taken down: {e.Message}");
                }
            }
            RemoveEndDim();
            if (CampaignView.Instance?.Content is Grid root)
            {
                foreach (FrameworkElement view in new[] { _topBarView, _strategyView, _bottomBarView, _bottomPlate, _stepsView })
                {
                    if (view != null)
                        root.Children.Remove(view);
                }
                if (_gameSelectionStrip != null)
                    _gameSelectionStrip.Visibility = Visibility.Visible;
            }
            EndGuideTyping();
            _topBarView = _strategyView = _bottomBarView = _bottomPlate = _stepsView = null;
            UiScale.Forget("steps");
        }

        // Opening a city's info (the game's OpenInfoCommand) opens its base screen instead of the game's City
        // Information panel. Our base markers open bases themselves (BaseLayer); this covers the game's markers when
        // they couldn't be taken off the map, and anything else of the game's that opens a city's info.
        private void BindBaseDoubleClicks()
        {
            foreach (CampaignCity city in Singleton<CampaignMain>.Instance.Cities)
            {
                BaseDefinition b = _sim.State.Definition.bases.FirstOrDefault(x => x.name == city.Name);
                city.OpenInfoCommand = new DelegateCommand(_ =>
                {
                    try
                    {
                        if (b != null)
                            OpenBase(b);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"Opening {b?.name}: {e}");
                    }
                });
            }
        }

        // A double-click on one of our task forces opens its panel (the game's handler is its unfinished battle
        // launcher, which throws).
        private void BindGroupDoubleClicks()
        {
            var command = new DelegateCommand(group =>
            {
                try
                {
                    if (_mirror.MoverOf(group) is TaskForce taskForce && _sim.State.IsPlayerSide(taskForce.SideId) && _scene == null)
                        ShowDetails(taskForce);
                    // (A flight's panel the same way: the game's one marker template (MapUnits' item) binds the double-click for aircraft too.)
                    else if (_mirror.MoverOf(group) is Flight flight && _sim.State.IsPlayerSide(flight.SideId) && _scene == null)
                        ShowFlightDetails(flight);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Opening a task force: {e}");
                }
            });
            HarmonyLib.AccessTools.Property(typeof(CampaignMapViewModel), nameof(CampaignMapViewModel.InitialiseMissionCommand))
                .SetValue(Singleton<CampaignViewModel>.Instance.Map, command);
        }

        // --- Task force panel and formation editor ---------------------------------------------------

        // (What DETAILS shows, a task force's panel or a flight's: its rules, UI/Details/DetailsDoor; the window and its swap of views here.)
        private DetailsDoor _detailsDoor;
        private DetailsDoor DetailsPanel => _detailsDoor ??= new DetailsDoor(_sim.State, () => WindowService.ModelOf(DetailsWindow), () => Report.ReportGate.Refuses(true, ReportOrEndOpen),
            ShowDetails, OpenFlightDetails, () => WindowService.Close(DetailsWindow));

        private bool IsDetailsOpenFor(Mover mover) => DetailsPanel.IsOpenFor(mover);

        private void SetDetailsOpen(Mover mover, bool open) => DetailsPanel.Set(mover, open);

        // A flight of ours in the air, in the task force panel's window (WindowService.Show swaps the view with the model's type).
        private void ShowFlightDetails(Flight flight) => DetailsPanel.OpenFlight(flight);

        private void OpenFlightDetails(Flight flight)
        {
            // (A task force's name box typed in, swapped away: the hotkeys come back.)
            EndDetailsTyping();
            WindowService.Show(DetailsWindow, flight.Name, "FlightDetails.xaml", new FlightDetailsViewModel(_sim, flight, Strategy.FleetPictures.Game, new BarOrders(_sim),
                () => WindowService.ContentMaxHeight(), FlightMission, ShowFlight, Following, Follow, () => Game.Session.SharedCampaign.HostLink));
            // (Its Land at rows hand the wheel to the panel at their ends, as the task force panel's ship cards.)
            FrameworkElement shown = WindowService.ViewOf(DetailsWindow);
            WheelHandOff.Attach(shown?.FindName("LandScroll") as ScrollViewer, shown?.FindName("PanelBody") as ScrollViewer);
        }

        // Its Show, as the task force panel's: not over the deployment scene, the map is the contact's.
        private void ShowFlight(Flight flight)
        {
            if (_scene == null)
                SelectOnMap(flight);
        }

        // Its MISSION: the panel for it, the flight selected first, as the MISSION panel follows the map's selection.
        private void FlightMission(Flight flight)
        {
            if (_mirror.GroupOf(flight) is GroupOfUnits group)
                Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
            ToggleMission(flight);
        }

        // (0.24.1) Its name box renames the group: typing in it doesn't reach the game's hotkeys, and they come back however the
        // window goes (EndDetailsTyping: when it closes, each tick, or the box loses focus).
        private UIElement _detailsBox;
        private FrameworkElement _detailsView;

        private void ShowDetails(TaskForce taskForce)
        {
            // ((Rework Q3.2) The screen stays locked until CONTINUE (the bottom bar's DETAILS, a FLASH line's message).)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // (0.25, audit F01) Ours only: the enemy's is what our contact on it tells (ShowEnemy), never its panel (its true course,
            // ships and cargo).
            if (taskForce == null || !_sim.State.IsPlayerSide(taskForce.SideId))
            {
                ShowEnemy(taskForce);
                return;
            }
            WindowService.Show(DetailsWindow, taskForce.Name, "TaskForceDetails.xaml", new TaskForceDetailsViewModel(_sim, taskForce, ShowFormation, ShowTaskForce, Following, Follow, ShowDeckOps));
            // ((Rework F6b) Its ship cards hand the wheel to the panel at their ends.)
            FrameworkElement shown = WindowService.ViewOf(DetailsWindow);
            WheelHandOff.Attach(shown?.FindName("ShipsScroll") as ScrollViewer, shown?.FindName("PanelBody") as ScrollViewer);
            // (The window service reuses an open window's view: its handlers are added once.)
            if (WindowService.ViewOf(DetailsWindow) is FrameworkElement view && view != _detailsView)
            {
                _detailsView = view;
                view.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_detailsBox = args.NewFocus);
                };
                view.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndDetailsTyping();
                };
            }
        }

        private void EndDetailsTyping()
        {
            if (_detailsBox != null && Singleton<InputHandler>.Instance.typingElement == _detailsBox)
                Typing(null);
            _detailsBox = null;
        }

        // (Rework I1c) One of our corps' card (UI/Corps/CorpsCard), docked as DETAILS: a merged counter's
        // largest corps; its cells of front ticked on the map while it is open (the tick: FrontLayer.Select).
        private const string CorpsWindow = "corps";

        private void ShowCorps(CorpsCounter counter)
        {
            CorpsDefinition corps = counter?.Corps.FirstOrDefault();
            if (corps != null)
                ShowCorpsCard(corps.id, counter.FrontId);
        }

        // ((Rework Q1.5) The Fronts window's Open corps card: the same card, for one of our corps on a front.)
        private void ShowCorpsCard(string corpsId, string frontId)
        {
            // ((Audit L49) Not over an open battle report: a counter on the map comes here too. ((Audit L50) Nor over a contact's screen: docked
            // bottom right, the card sat on its answer buttons.))
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen) || _scene != null)
                return;
            CorpsDefinition corps = _sim.Corps?.Definition(corpsId);
            if (corps == null || !_sim.State.IsPlayerSide(corps.side))
                return;
            WindowService.Show(CorpsWindow, corps.name, "CorpsCard.xaml",
                               new UI.Corps.CorpsCardViewModel(_sim, corps.id, frontId, () => _frontLayer?.Seen, at => Center(at.Lat, at.Lon)));
        }

        // ((Rework Q4.2) The room a Merge or escort stations view has: the host less the frame, in its own units.)
        private static (double Width, double Height) ToolRoom() =>
            ((WindowService.HostSize().Width - WindowService.WindowChrome) / UiScale.Factor, WindowService.ContentMaxHeight());

        // ((Rework Q4.2) A sorting panel's window: its title follows a group renamed.)
        private static void FollowTitle(string key)
        {
            if (WindowService.ModelOf(key) is MergeViewModel merge && WindowService.WindowOf(key) is Window window && !Equals(window.Header, merge.Title))
                window.Header = merge.Title;
        }

        // The formation editor (a fresh window each time: its plot is drawn in code on the view).
        private void ShowFormation(TaskForce taskForce)
        {
            if (_sim.GuestView && (taskForce == null || Game.Session.SharedCampaign.Reserved(taskForce.Id) &&
                !Core.Multiplayer.MapOrders.FormationOnly(_sim.RemoteSeat?.Frame?.Find(taskForce.Id), "station")))
            {
                Game.Session.GameAlerts.Raise("This formation is not available right now.");
                return;
            }
            // (0.25, audit F01: an enemy convoy's escort stations could be rearranged from its panel.)
            if (taskForce == null || !_sim.State.IsPlayerSide(taskForce.SideId))
                return;
            // ((Rework Q3.4) A Stations click: not over an open report.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Rework M1a) In Career, its stations are its commander's outside the player's command.)
            // ((Tutorial lessons, the lock in the UI) A locked group's too (Career.OutsideText's lesson clause), but never from the contact screen's
            // Stations: the contact flow is never locked ("contact").)
            if (OutsideCommand(Core.Sim.Career.OutsideText(_sim.State, taskForce, _scene != null ? "contact" : null)))
                return;
            WindowService.Close(FormationWindow);
            var model = new FormationViewModel(_sim, taskForce, Strategy.FleetPictures.Game, ToolRoom,
                () => Game.Session.SharedCampaign.HostLink);
            WindowService.Show(FormationWindow, model.Title, "Formation.xaml", model, WindowLayout.CenteredFixed);
            if (WindowService.ViewOf(FormationWindow)?.FindName("Plot") is Canvas plot)
                new FormationPlot(plot, model, () => (Game.Session.SharedCampaign.PanelHit, Game.Session.SharedCampaign.PanelGeneration));
            else
                Plugin.Log.LogWarning("Formation editor: no plot in the view.");
        }

        // The bottom bar's panel button: air ops (the flight deck window) for an air base, PORT (the base
        // screen) for a port or naval base.
        private bool IsPanelOpenFor(BaseDefinition b) =>
            b.kind == BaseKind.AirBase ? _panelBase == b && WindowService.IsOpen(PanelWindow) : _baseScreen?.Base == b;

        private void SetPanelOpen(BaseDefinition b, bool open)
        {
            // ((Rework Q3.2) A base clicked on the map: ignored over an open battle report.)
            if (Report.ReportGate.Refuses(open, ReportOrEndOpen))
                return;
            if (b != null && b.kind != BaseKind.AirBase)
            {
                if (open)
                    OpenBase(b);
                else
                    CloseBase();
                return;
            }
            if (!open)
            {
                WindowService.Close(PanelWindow);
                _panelBase = null;
                return;
            }
            ShowAirOps(b);
        }

        private void ShowAirOps(BaseDefinition b) => ShowAirOps(b, null);

        // ((Rework Q2.2) `unitIni`: the type to show first (the base window's row for a squadron), ignored when it isn't there.)
        private void ShowAirOps(BaseDefinition b, string unitIni)
        {
            if (_sim.GuestView && (b == null || _sim.RemoteSeat?.Frame?.Air?.Fields.ContainsKey(b.id) != true))
            {
                Game.Session.GameAlerts.Raise("This airfield has no available friendly squadrons.");
                return;
            }
            // ((Audit L49) Not over an open battle report: the plane on a base drawn with its airfield comes here too.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Rework M1a: no orders outside the command) In Career, a field outside the player's command: its AIR OPS (all orders)
            // not opened, the line why; its base screen opens read-only.)
            // ((Tutorial lessons, the lock in the UI) And a field whose AIR OPS the lessons have not opened ("airops:<id>", lesson 5: Sinop): their
            // line (Career.OutsideBaseText's lesson clause).)
            if (OutsideCommand(Core.Sim.Career.OutsideBaseText(_sim.State, b?.id, LessonGates.AirOps(b?.id))))
                return;
            // ((The bottom bar's button stays, and a click raises one line) A field the enemy
            // holds (a port of ours selected, its airfield lost to a land front): not opened, to be closed again by the next tick with no
            // word (Tick: "a base that changes hands takes its screens with it"); its line as the game's alert. Every caller comes through
            // here: the bottom bar, the map's plane, the Forces panel's row, the BASE window's squadron row.
            if (OutsideCommand(Core.Sim.AirOpsList.EnemyHeldText(_sim.State, b)))
                return;
            _panelBase = b;
            // ((Rework Q2.2) The shared AIR OPS window, fields and carriers alike: AirOps.xaml.)
            // ((1.0.1 frontSupport, item 8) The buttons stand fixed below the loadout list (AirOps.xaml):
            // no more scrolling the list to its foot after READY, LAUNCH or ALERT.)
            // ((1.0.4) A flight line row's Mission: the MISSION panel on that flight still on the ground.)
            var model = new AirOpsViewModel(_sim, UI.Strategy.FleetPictures.Game, b, unitIni, SelectOnMap) { ViewHeight = WindowService.ContentMaxHeight(), OpenMission = m => SetMissionOpen(m, true) };
            WindowService.Show(PanelWindow, $"{b.name} · AIR OPS", "AirOps.xaml", model);
        }

        // (0.24: carrier flights on the map) A carrier's air ops, in the same window as a field's: the bottom bar's AIR OPS with her
        // group selected, the task force panel's, and "Air ops" in her MISSION panel. A group with no carrier of ours opens none.
        private AirOpsViewModel AirOpsPanel => WindowService.ModelOf(PanelWindow) as AirOpsViewModel;
        private AirOpsViewModel DeckPanel => AirOpsPanel is AirOpsViewModel model && model.IsCarrier ? model : null;

        private bool IsDeckOpenFor(TaskForce group) => group != null && DeckPanel?.Group == group;

        private void SetDeckOpen(TaskForce group, bool open)
        {
            if (open)
            {
                ShowDeckOps(group);
                return;
            }
            WindowService.Close(PanelWindow);
            _panelBase = null;
        }

        private void ShowDeckOps(TaskForce group)
        {
            if (_sim.GuestView && (group == null || !Core.Multiplayer.MapOrders.Docked(_sim, group) &&
                !group.Ships.Any(h => _sim.RemoteSeat?.Frame?.Air?.Decks.Contains(h.Id) == true)))
            {
                Game.Session.GameAlerts.Raise("This flight deck is unavailable.");
                return;
            }
            // ((Rework Q3.2) The screen stays locked until CONTINUE.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            if (group == null || !_sim.State.IsPlayerSide(group.SideId) || _sim.Deck.Carriers(group).Count == 0)
                return;
            // ((Rework M1a) In Career, a carrier outside the player's command: her air ops not opened, the line why.)
            if (OutsideCommand(Core.Sim.Career.OutsideText(_sim.State, group)))
                return;
            _panelBase = null;
            var model = new AirOpsViewModel(_sim, UI.Strategy.FleetPictures.Game, group, show: SelectOnMap) { ViewHeight = WindowService.ContentMaxHeight(), OpenMission = m => SetMissionOpen(m, true) };
            model.Refresh();
            WindowService.Show(PanelWindow, model.Title, "AirOps.xaml", model);
        }

        // ((Rework M1a) A panel of orders asked for on a unit or base outside the player's command (`outside`: Sim/Career's line, null
        // when it is his): the line as the game's alert, and true (not opened).)
        private static bool OutsideCommand(string outside)
        {
            if (outside == null)
                return false;
            Game.Session.GameAlerts.Raise(outside);
            return true;
        }

        // --- The MISSION panel (0.25) ---------------------------------------------------------------------

        // (0.25: the mission context menu made its own draggable panel like the AIR OPS one) The bottom bar's MISSION
        // toggle: the panel for the selected unit, docked at the bottom beside AIR OPS and the task force panel (WindowLayout.DockedBesideCorner:
        // docked in the same corner they stacked) until dragged (WindowService remembers where), or closed. (A window
        // that fails to open or close is logged here, not thrown into the toggle's setter; the toggle then reads the window again.)
        private void SetMissionOpen(Mover mover, bool open)
        {
            // ((Audit L49) Not opened over an open battle report (the bottom bar stays live under it); closing, or following the selection
            // while open, is let through.)
            if (Report.ReportGate.Refuses(open && !WindowService.IsOpen(MissionWindow), ReportOrEndOpen))
                return;
            // ((Tutorial lessons, the lock in the UI) Opened only once a lesson opens it ("bar.mission", lesson 5); following the selection while
            // open, or closing, let through.)
            if (open && !WindowService.IsOpen(MissionWindow) && LessonRefuses(LessonGates.Mission))
                return;
            try
            {
                if (open)
                    ShowMission(mover);
                else
                    WindowService.Close(MissionWindow);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"MISSION panel: {e}");
            }
        }

        // The task force panel's MISSION (OrdersMenu.MissionPanelRequested): the panel for its group, or closed if it shows it already.
        private void ToggleMission(Mover mover) => SetMissionOpen(mover, !(WindowService.IsOpen(MissionWindow) && ReferenceEquals(_missionPanel.Mover, mover)));

        private void ShowMission(Mover mover)
        {
            if (_scene != null)
                return;
            _missionPanel.Show(mover);
            WindowService.Show(MissionWindow, _missionPanel.Title, "MissionPanel.xaml", _missionPanel, WindowLayout.DockedBesideCorner);
            // ((Rework F6) Its pick list hands the wheel to the panel at its ends.)
            FrameworkElement view = WindowService.ViewOf(MissionWindow);
            WheelHandOff.Attach(view?.FindName("ChoicesScroll") as ScrollViewer, view?.FindName("PanelBody") as ScrollViewer);
        }

        // The selection shown in the bottom bar changed (a unit, an enemy, missiles or a base: `mover` null for those two): an open
        // MISSION panel follows it (a unit of ours that takes none, an enemy or nothing: the panel says why, it stays open).
        private void FollowMission(Mover mover)
        {
            if (WindowService.IsOpen(MissionWindow) && !ReferenceEquals(_missionPanel.Mover, mover))
                SetMissionOpen(mover, true);
        }

        // --- Formation manager --------------------------------------------------------------------------

        private void SetForcesOpen(bool open)
        {
            // ((Rework Q3.2) The screen stays locked until CONTINUE; closing is let through.)
            if (Report.ReportGate.Refuses(open, ReportOrEndOpen))
                return;
            // ((Tutorial lessons, the lock in the UI) "bar.forces".)
            if (open && LessonRefuses(LessonGates.Forces))
                return;
            ForcesWanted = open;
            if (open)
            {
                _strategy.SetPanel(null);
                CloseBase();
            }
            UpdateForces();
        }

        private void UpdateForces()
        {
            // ((Tutorial) Shut while the lessons keep "bar.forces" locked (until Free play), whatever the options
            // say: it came up by itself from a choice saved in another game. The choice is kept, and the window back as it says when the lessons end
            // (LessonsEnded).)
            bool show = ForcesWanted && Lessons.Allows(_sim.State, LessonGates.Forces) && _scene == null && _guestViewer == null && _baseScreen == null && !_strategy.IsOpen;
            if (show && !WindowService.IsOpen(ForcesWindow))
            {
                WindowService.Show(ForcesWindow, "Formation Manager", "Forces.xaml", _forces, ForcesLayout);
                GameTheme.Fallbacks(WindowService.ViewOf(ForcesWindow), "Formation Manager");
            }
            else if (!show && WindowService.IsOpen(ForcesWindow))
                WindowService.Close(ForcesWindow);
            _forcesShown = show;
            // (Rework C2) The weather panel follows the same rules, wherever the Formation Manager is put up or taken down.
            UpdateWeather();
        }

        // --- Weather panel (rework C2) ----------------------------------------------------------------------

        // The bottom bar's WEATHER: as the Formation Manager's toggle (a strategy panel or the base screen gives way to it).
        private void SetWeatherOpen(bool open)
        {
            // ((Rework Q3.2) As SetForcesOpen.)
            if (Report.ReportGate.Refuses(open, ReportOrEndOpen))
                return;
            // ((Tutorial lessons, the lock in the UI) "bar.weather".)
            if (open && LessonRefuses(LessonGates.Weather))
                return;
            WeatherWanted = open;
            if (open)
            {
                _strategy.SetPanel(null);
                CloseBase();
            }
            UpdateForces();
        }

        // Shown while wanted, except under the deployment scene, the base screen and the strategy panels (they cover the left of the map,
        // as for the Formation Manager); back after them. Its overlay is on the map while the panel is (WeatherMapLayer.Shown, each tick).
        private void UpdateWeather()
        {
            bool show = WeatherWanted && _scene == null && _guestViewer == null && _baseScreen == null && !_strategy.IsOpen;
            if (show && !WindowService.IsOpen(WeatherWindow))
            {
                WindowService.Show(WeatherWindow, "Weather", "WeatherPanel.xaml", _weather, WeatherLayout);
                GameTheme.Fallbacks(WindowService.ViewOf(WeatherWindow), "Weather");
            }
            else if (!show && WindowService.IsOpen(WeatherWindow))
                WindowService.Close(WeatherWindow);
            _weatherShown = show;
            _weatherLayer.Shown = show && WindowService.IsOpen(WeatherWindow);
        }

        // From the formation manager and the Fleet panel: select the task force or flight and centre the map on it.
        private void SelectOnMap(Mover mover)
        {
            GroupOfUnits group = _mirror.GroupOf(mover);
            if (group == null)
                return;
            // (What is shown now is what the map is on: no longer following another group.)
            _follow.Stop();
            SetPanelOpen(null, false);
            Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
            // (0.25, audit F01: where it is shown, an enemy group under the fog where last seen, not where it is.)
            Core.Geo.GeoPoint at = Core.Intel.ContactMarkers.ShownAt(_sim.State, mover);
            Center(at.Lat, at.Lon);
        }

        // From the Fleet panel: a task force at sea is selected on the map, one in port opens its base screen. A convoy
        // (a dot on the map, not a group) is centred on and its panel opened. (0.25, audit F01) An enemy group: as a contact.
        private void ShowTaskForce(TaskForce taskForce)
        {
            // (Not over the deployment scene: the map is the contact's, N11.)
            if (_scene != null || taskForce == null)
                return;
            if (!_sim.State.IsPlayerSide(taskForce.SideId))
                ShowEnemy(taskForce, centre: true);
            else if (taskForce.Convoy != null)
            {
                _strategy.SetPanel(null);
                Center(taskForce.Position.Lat, taskForce.Position.Lon);
                ShowDetails(taskForce);
            }
            else if (taskForce.AtSea)
                SelectOnMap(taskForce);
            else
                OpenBase(_sim.State.Base(taskForce.PortId));
        }

        // (0.23) Missiles in flight clicked on the map (SalvoLayer): what they are in the bottom bar, as a group selected, until
        // something else is picked on the map or they arrive. Nothing else stays selected, nor followed.
        private void ShowSalvo(Salvo salvo)
        {
            if (_scene != null)
                return;
            _follow.Stop();
            Singleton<CampaignViewModel>.Instance.SelectedGroup = null;
            _lastSelection = null;
            _bottomBar.Select(salvo);
            FollowMission(null);
        }

        // (0.25, audit F01) An enemy group picked (its convoy's dot clicked, the Fleet panel's or a message's link): what our contact
        // on it tells, in the bottom bar (its contact fields: Core/Intel/ContactMarkers), as a group selected, until something else is
        // picked; with `centre`, the map centred where it is shown. Never its task force panel, nor followed (its true position);
        // nothing when we know nothing of it (under the fog, no contact).
        private void ShowEnemy(TaskForce enemy) => ShowEnemy(enemy, centre: false);

        private void ShowEnemy(Mover enemy, bool centre)
        {
            if (_scene != null || enemy == null || !Core.Intel.ContactMarkers.OnMap(_sim.State, enemy))
                return;
            _follow.Stop();
            // (A group symbol on the map, an unidentified convoy one: selected as any; a dot: in the bottom bar alone, as missiles.)
            if (_mirror.GroupOf(enemy) is GroupOfUnits group)
            {
                SetPanelOpen(null, false);
                Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
            }
            else
            {
                Singleton<CampaignViewModel>.Instance.SelectedGroup = null;
                _lastSelection = null;
                _bottomBar.Select(null, enemy);
                FollowMission(enemy);
            }
            if (centre)
            {
                Core.Geo.GeoPoint at = Core.Intel.ContactMarkers.ShownAt(_sim.State, enemy);
                Center(at.Lat, at.Lon);
            }
        }

        // ((Audit L48) What a click that would open a window over a contact's screen is told.)
        private const string SceneRefusal = "A contact's screen is open: settle the contact first.";

        // From the Messages panel: the panel closes and the map centres where it happened; the group it is about, if
        // still at sea, is selected (a convoy's panel opens).
        private void ShowMessage(SideMessage message)
        {
            // ((Audit L48) Not over a contact's screen, as Follow: the map is the contact's.)
            if (_scene != null)
                return;
            _strategy.Drawing.EndTool();
            _strategy.SetPanel(null);
            _follow.Stop();
            // ((Rework F2b: with a link to change the reserve) A base commander's notice: its base's screen, at the Command tab.)
            if (message.BaseId != null && _sim.State.Base(message.BaseId) is BaseDefinition noticed && _sim.State.IsPlayerSide(_sim.State.OwnerOf(noticed.id)))
            {
                OpenBase(noticed);
                if (_baseScreen?.Base == noticed)
                {
                    _baseScreen.ShowCommandTab();
                    return;
                }
            }
            Mover mover = message.MoverId != 0 ? _sim.State.Movers.FirstOrDefault(m => m.Id == message.MoverId) : null;
            if (mover is TaskForce taskForce && taskForce.Convoy != null && _sim.State.IsPlayerSide(taskForce.SideId))
                ShowTaskForce(taskForce);
            else if (mover != null && _mirror.GroupOf(mover) != null)
                SelectOnMap(mover);
            // (0.25, audit F01) An enemy convoy's dot: as a contact, where it is shown.
            else if (mover is TaskForce enemyConvoy && Core.Intel.ContactMarkers.IsConvoy(_sim.State, enemyConvoy) && Core.Intel.ContactMarkers.OnMap(_sim.State, enemyConvoy))
                ShowEnemy(enemyConvoy, centre: true);
            else if (message.Where is Core.Geo.GeoPoint at)
                Center(at.Lat, at.Lon);
        }

        // Follow a group of ours at sea (from the Logistics panel or the task force panel), or a flight of ours in the air (from its
        // panel): the panels close, the map centres on it every frame (Frame) and its panel opens; null stops.
        private bool Following(Mover mover) => _follow.Following(mover);

        private void Follow(Mover mover)
        {
            // (Not over the deployment scene: the map is the contact's, N11.)
            if (_scene != null)
                return;
            // (Who may be followed: Sim/MapFollow.)
            if (!_follow.Start(mover))
                return;
            _strategy.SetPanel(null);
            if ((mover as TaskForce)?.Convoy == null && _mirror.GroupOf(mover) is GroupOfUnits group)
            {
                Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
                // (A flight's selection is told to the bottom bar at the next tick, as any.)
                if (mover is TaskForce)
                    _lastSelection = group;
            }
            Center(mover.Position.Lat, mover.Position.Lon);
            if (WindowService.IsOpen(DetailsWindow))
                return;
            if (mover is TaskForce taskForce)
                ShowDetails(taskForce);
            else if (mover is Flight flight)
                ShowFlightDetails(flight);
        }

        // The map centred on a place, in the middle of the part of the map the panels on the left leave free (the base
        // screen, or a strategy panel beside the strip): the focus stays on the right while a list to pick from is open.
        // The map is equirectangular: moving the centre sideways by half the covered width keeps the latitude.
        // (The middle of the free part is at cover + (width - cover) / 2: half the cover right of the map's middle, whatever
        // the map's width, as long as some of it is free. Degrees per pixel over the map's whole width, not one pixel: the
        // map's view transform is in floats.)
        private void Center(double lat, double lon, double rightCover = 0)
        {
            // (A cover on the right moves the middle of the free part left: the same, negative.)
            double cover = LeftCover - rightCover;
            MapControl.MapBase map = _waypoints.Map;
            // ((Globe map, package 4, S2) On the globe the corners' longitudes say nothing (off the disc they are
            // its centre's; with the limb in view the span is the whole world): the place becomes the centre, where the view's scale is true, so
            // half the cover in degrees east there.)
            if (cover != 0 && map != null && map.ActualWidth > Math.Abs(cover) && map.MapProjection is MapControl.OrthographicProjection && map.ViewTransform.Scale > 0)
                lon -= cover / 2 / (map.ViewTransform.Scale * 111319.49079327358 * Math.Max(0.05, Math.Cos(lat * Math.PI / 180)));
            else if (cover != 0 && map != null && map.ActualWidth > Math.Abs(cover))
            {
                double width = map.ActualWidth;
                double lonSpan = map.ViewToLocation(new Point((float)width, 0)).Longitude - map.ViewToLocation(new Point(0, 0)).Longitude;
                // (A view across the date line reads the span the other way round.)
                if (lonSpan < 0)
                    lonSpan += 360;
                if (lonSpan > 0)
                    lon -= cover / 2 * lonSpan / width;
            }
            Singleton<CampaignViewModel>.Instance.Map.Map.Center = GameGeo.Position(new GeoPoint(lat, lon));
        }

        // How much of the map, from its left edge, an open panel covers (pixels; 0 with none open): the base screen's
        // edge, or the strategy strip and its panel, as laid out (their widths in the XAML until then).
        // The contact's battle window on the right (DeploymentScene.xaml), in the host's units. ((Rework Q3.4) Docked at the edge, c1's 680 at most,
        // half the view at most.)
        private double ScenePanelCover => UiScale.Factor * DeploymentViewModel.PanelWidth(WindowService.HostSize().Width / UiScale.Factor);
        private bool _centreScene;

        private double LeftCover =>
            // (The deployment scene covers nothing on the left: 0.22, a briefing left open over it threw its centring off.)
            // ((Rework E3) But the "While you were away" report docked on the left, beside it: CampaignUI.FastForward.)
            _scene != null ? AwayLeftCover
            : AwayLeftCover > 0 ? AwayLeftCover
            // (The briefing where the player has put it, as wide as it is now; an outcome paper the same.)
            : WindowService.WindowOf(OutcomeWindow) is Window outcome ? outcome.X + (outcome.ActualWidth > 0 ? outcome.ActualWidth : BriefingWidth)
            : WindowService.WindowOf(BriefingWindow) is Window briefing ? briefing.X + (briefing.ActualWidth > 0 ? briefing.ActualWidth : BriefingWidth)
            : WindowService.WindowOf(SitrepWindow) is Window sitrep ? sitrep.X + (sitrep.ActualWidth > 0 ? sitrep.ActualWidth : BriefingWidth)
            // ((Rework Q1.0) A panel docked beside the strip (the Fleet, the Guide); a full strip window is put away before a Show centres the map.
            // (Rework Q2.1) The BASE window is a full one too: it covers no part of the map's side.)
            : _strategy.IsDocked ? StrategyPanelEdge
            : 0;

        // The strategy strip's width (StrategyBar.xaml's first column).
        // ((Rework M1g-3) The strip in the game's toolbar style, 56 wide: Core/Sim/TopBarView.StripWidth.)
        private const double StrategyStrip = Core.Sim.TopBarView.StripWidth;

        // ((Rework M1f-3) The strategy bar is drawn at the mod's interface scale: its widths times the factor, in the map's units.)
        private double StrategyPanelEdge =>
            UiScale.Factor * ((_strategyView as Grid)?.Children.OfType<Border>().FirstOrDefault(b => Grid.GetColumn(b) == 1) is Border panel && panel.ActualWidth > 0
                ? StrategyStrip + panel.ActualWidth
                : StrategyStrip + _strategy.PanelWidth);

        // From an Admiralty order's Show: the map centred on the group (selected if it is at sea), with nothing closed.
        private void Peek(TaskForce taskForce)
        {
            _follow.Stop();
            if (taskForce.AtSea && taskForce.Convoy == null && _mirror.GroupOf(taskForce) is GroupOfUnits group)
                Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
            Center(taskForce.Position.Lat, taskForce.Position.Lon);
        }

        // --- Base screen ------------------------------------------------------------------------------

        // After the task force mode's campaign screen, over the map centred on the base. Only for our bases,
        // and not while a contact waits for the player. (Atlantic 1972) An enemy base with "Inspect enemy bases" on in the test menu:
        // the base inspector instead.
        private void OpenBase(BaseDefinition b)
        {
            // ((Rework Q3.2) Every way to a base's screen (its double click, a group in port, a message): ignored over an open battle report.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            if (_scene == null && _inspectEnemyBases && !_sim.State.IsPlayerSide(_sim.State.OwnerOf(b.id)))
            {
                WindowService.Close(InspectorWindow);
                WindowService.Show(InspectorWindow, "Base inspector", "BaseInspector.xaml", new Cheats.BaseInspectorViewModel(_sim, b, () => WindowService.Close(InspectorWindow)),
                    WindowLayout.Centered);
                return;
            }
            if (_scene != null || !_sim.State.IsPlayerSide(_sim.State.OwnerOf(b.id)))
                return;
            if (_baseScreen?.Base == b)
                return;
            // ((Tutorial lessons: looking at any unit or base is never locked) The window
            // opens in every lesson; what it can do (Sortie, a new group, moving ships, AIR OPS, Logistics, refits, defences, its commander) is
            // refused one by one by the window itself.)
            _strategy.Drawing.EndTool();
            _follow.Stop();
            RemoveBaseView();
            // ((Rework Q2.1: the BASE screen a full window like the strip windows) A full game window under the strip
            // windows' key (StripLayout: centred under the top bar beside the strip, INTEL's sizes, StripWindowViewModel): one full window at a
            // time, so a strip panel's window, INTEL and the Options are put away for it, and it for them (PanelOpened, ToggleIntel,
            // ToggleOptions: CloseBase). Its X lets it go (Tick: the window no longer its). A game window, the map under it takes no click.
            // (AIR OPS from a squadron's row: the base window put away first (the map usable), AIR OPS for that type. DETAILS
            // closed and shown again, so it comes up over the full window rather than reused under it.)
            _baseScreen = new BaseScreenViewModel(_sim, b, UI.Strategy.FleetPictures.Game, UI.Strategy.AdmiraltyPictures.Game, Sortied,
                type =>
                {
                    BaseDefinition field = _sim.State.Definition.ColocatedAirfield(b) ?? b;
                    // ((Q2.1) In Career a field outside his command: the line why, the base window kept open.)
                    if (OutsideCommand(Core.Sim.Career.OutsideBaseText(_sim.State, field.id, LessonGates.AirOps(field.id))))
                        return;
                    // (A field the enemy holds: its line here, before the base window is put away (ShowAirOps
                    // would say it only after).)
                    if (OutsideCommand(Core.Sim.AirOpsList.EnemyHeldText(_sim.State, field)))
                        return;
                    CloseBase();
                    // ((Rework Q2.2) AIR OPS with the row's type preselected.)
                    ShowAirOps(field, type);
                },
                taskForce =>
                {
                    WindowService.Close(DetailsWindow);
                    ShowDetails(taskForce);
                },
                (at, airlifts) =>
                {
                    // ((Tutorial lessons) Logistics shut: the line, the base window kept.)
                    if (LessonRefuses(LessonGates.Panel("convoys")))
                        return;
                    CloseBase();
                    _strategy.OpenLogistics(at, airlifts);
                },
                () => UI.Map.OrdersMenu.OrdersAllowed());
            _strategy.SetPanel(null);
            // (0.25, audit F37) Nor a paper docked over its left side.
            ClosePapers();
            SetPanelOpen(null, false);
            WindowService.Close(OptionsWindow);
            WindowService.Close(IntelWindow);
            // ((The larger Service Record) A full window too: put away for the base's.)
            if (WindowService.IsOpen(CareerWindow))
                CloseCareer();
            UpdateForces();
            ShowBase(b);
            _organigramPan?.Detach();
            _organigramPan = null;
            WindowService.Close(StripWindow);
            _stripShown = null;
            _baseWindow = new UI.Strategy.StripWindowViewModel("base", b.name, "BaseScreen.xaml", _baseScreen);
            _baseScreen.Refresh();
            WindowService.Show(StripWindow, b.name, "BaseScreen.xaml", _baseWindow, StripLayout);
            _baseScreenView = WindowService.ViewOf(StripWindow);
            if (_baseScreenView == null)
                return;
            GameTheme.Fallbacks(_baseScreenView, b.name);
            // ((Custom weapons) The wheel over a weapons editor row's number steps it (the Refits tab's editor).)
            StoresWheel.Attach(_baseScreenView);
            // Typing a task force's name mustn't reach the game's hotkeys (Space pauses), as the game's own text boxes do it.
            _baseScreenView.GotKeyboardFocus += (sender, args) =>
            {
                if (args.NewFocus is TextBox)
                    Typing(args.NewFocus);
            };
            _baseScreenView.LostKeyboardFocus += (sender, args) =>
            {
                if (args.OldFocus is TextBox)
                    Typing(null);
            };
        }

        // ((Rework Q2.1) The BASE window's model in the strip windows' frame, while it is up.)
        private UI.Strategy.StripWindowViewModel _baseWindow;

        private void CloseBase()
        {
            if (_baseScreen == null)
                return;
            RemoveBaseView();
            UpdateForces();
        }

        private void RemoveBaseView()
        {
            // (Its window only while it is the base's: a strip panel's window shown since under the same key is left alone.)
            if (_baseWindow != null && WindowService.ModelOf(StripWindow) == _baseWindow)
                WindowService.Close(StripWindow);
            if (_baseScreenView != null)
                Typing(null);
            _baseScreenView = null;
            _baseWindow = null;
            _baseScreen?.LeavePortScreen();
            _baseScreen = null;
        }

        // Save or Load (from the game's Escape menu: Game/Patches/PauseMenuPatch), centred over the map (also on the
        // deployment scene: a save there brings the contact back); typing in its name box doesn't reach the game's hotkeys,
        // and the hotkeys come back however the window goes (closed, its X, Esc, replaced: EndSavesTyping).
        private const string SavesWindow = "saves";
        private UIElement _savesBox;
        private FrameworkElement _savesView;

        public void ShowSaves(bool saving)
        {
            EndSavesTyping();
            // ((Rework Q4.3) Its saves read off the frame, the theatre's chart too; at most its design size, in the room there is.)
            CampaignDefinition definition = Game.Session.CampaignSession.Definition;
            var saves = new Saves.SaveLoadViewModel(saving, definition, new Saves.GameSaveStore(definition), TheatreChart.For(definition), () => _sim.State.Now, () => DateTime.Now, () => CloseSaves(), ToolRoom,
                                                    () => Core.Sim.SaveList.Playing(_sim?.State));
            WindowService.Show(SavesWindow, saving ? "Save campaign" : "Load campaign", "SaveLoad.xaml", saves, WindowLayout.CenteredFixed);
            Saves.SaveListScroll.Attach(WindowService.ViewOf(SavesWindow) as FrameworkElement, saves);
            // (The window service reuses an open window's view: its handlers are added once.)
            if (WindowService.ViewOf(SavesWindow) is FrameworkElement view && view != _savesView)
            {
                _savesView = view;
                view.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_savesBox = args.NewFocus);
                };
                view.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndSavesTyping();
                };
            }
        }

        // ((1.0.1 escape) Whether the save window is open: the pause menu's Save and Load keep the clock it paused held while it is,
        // PauseMenuPatch.ResumeIfClosed.)
        public bool SavesOpen => WindowService.IsOpen(SavesWindow);

        // Closes the save window if open (Esc: PauseMenuPatch); whether it was.
        public bool CloseSaves()
        {
            bool open = WindowService.IsOpen(SavesWindow);
            WindowService.Close(SavesWindow);
            EndSavesTyping();
            return open;
        }

        private void EndSavesTyping()
        {
            if (_savesBox != null && Singleton<InputHandler>.Instance.typingElement == _savesBox)
                Typing(null);
            _savesBox = null;
        }

        // ((Audit M02) The frame a box let the keyboard go: its own Enter isn't read again as the contact screen's Enter, Frame.)
        private static int _typingEndedFrame = -1;
        internal static bool MapShortcutAllowed => !Game.Session.SharedCampaign.PanelKeys &&
            _typingEndedFrame != UnityEngine.Time.frameCount && !Singleton<InputHandler>.Instance.typingActive;

        private static void Typing(UIElement textBox)
        {
            InputHandler input = Singleton<InputHandler>.Instance;
            if (textBox == null && input.typingActive)
                _typingEndedFrame = UnityEngine.Time.frameCount;
            input.typingActive = textBox != null;
            input.typingElement = textBox;
        }

        // A task force sent out from the base screen: back to the map, selected once it's there.
        private void Sortied(TaskForce taskForce)
        {
            _selectWhenOnMap = taskForce;
            CloseBase();
        }

        // From the Bases and Fleet panels and the base screen: centre the map on the base and select it (with a panel open
        // on the left, in the middle of the map to its right: Center).
        private void ShowBase(BaseDefinition b)
        {
            _follow.Stop();
            Center(b.lat, b.lon);
            // An airfield next to its port has no marker of its own: its port's is selected (the bottom bar shows both).
            BaseDefinition marked = _sim.State.Definition.ColocatedPort(b) ?? b;
            CampaignCity city = Singleton<CampaignMain>.Instance.Cities.FirstOrDefault(c => c.Name == marked.name);
            if (city != null)
                Singleton<CampaignViewModel>.Instance.SelectedGroup = city;
        }

        // Bases that changed hands (Invasions): their map markers take the side (colour) and flag of their holder.
        private void SyncBaseSides()
        {
            foreach (CampaignCity city in Singleton<CampaignMain>.Instance.Cities)
            {
                BaseDefinition b = _sim.State.Definition.bases.FirstOrDefault(x => x.name == city.Name);
                string owner = b != null ? _sim.State.OwnerOf(b.id) : null;
                if (owner == null)
                    continue;
                MissionEditorViewModel.Side side = _sim.State.IsPlayerSide(owner) ? MissionEditorViewModel.Side.Blue : MissionEditorViewModel.Side.Red;
                if (city.GroupSide == side)
                    continue;
                try
                {
                    city.ChangeSide(side);
                }
                catch (Exception e)
                {
                    // (Its campaign point may be missing: the colour is changed before that.)
                    Plugin.Log.LogWarning($"{city.Name} changing side: {e.Message}");
                }
                city.Nation = _sim.State.NationOf(owner, b.nation);
            }
        }

        // Every frame, for what moves with the units.
        public void Frame()
        {
            if (PreparingCheckpoint && UnityEngine.Time.frameCount >= _checkpointFrame)
            {
                bool finished = true;
                try { finished = _checkpointAction(); }
                finally
                {
                    if (finished)
                    {
                        _checkpointAction = null;
                        WaitingForDeployment = false;
                        AnswerCheckpoint("The battle could not start. Check deployment and try again.");
                    }
                }
            }
            // ((F16) The drag's timings (Map/MapPerf, in the log once a second while the map moves); the names placed
            // (Map/NameLayer: nothing while the map stands still).)
            MapControl.MapBase frameMap = _waypoints.Map;
            // ((Globe map, step 1: a total conversion, no more old map) The campaign map made the game's globe
            // here, at the first frame its view is measured, before any layer's frame; checked once a few frames later. Nothing on an ordinary
            // frame but the Busy read.) (Its delegates made once (the constructor): nothing allocated while it waits
            // for a measured view.)
            if (GlobeMap.Busy)
                TickPart("Globe map", _globeFrame);
            MapPerf.Frame(frameMap);
            // ((Audit H02) The scale the groups are placed to next frame: a group moved less than a quarter pixel is left.)
            _mirror.PixelsPerDegree = frameMap != null ? Math.Abs(frameMap.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree : 0;
            long perf = MapPerf.Start();
            _frameMap = frameMap;
            TickPart("Map names", _namesFrame);
            TickPart("Edge figures", _edgeFiguresFrame);
            if (_reopenFlyout)
                ReopenFlyout();
            MapPerf.Add("names", perf);
            // ((0.25.1 TEST G5) Only the scale read, unless the zoom changed the names' fade.)
            perf = MapPerf.Start();
            TickPart("Label fade", _labelFadeFrame);
            MapPerf.Add("label fade", perf);
            // ((Rework Q4.5) The scale and the clock read; a name stood again only when its box changes, the compares every half second.)
            perf = MapPerf.Start();
            _mapLabels.Map = frameMap;
            TickPart("Map labels", _mapLabelsFrame);
            MapPerf.Add("labels", perf);
            // ((0.26, battle viewer) The watched battle's clock, sounds and plot.)
            TickPart("Battle viewer", _viewerFrame);
            // ((0.26, auto-resolve step 10) The auto-resolve window's odds, a few runs a frame.)
            TickPart("Auto-resolve odds", _oddsFrame);
            TickPart("Auto-resolve test runs", _testRunFrame);
            // A briefing just opened: its area centred in the map right of it (once the window is up).
            if (_centreBriefing is GeoPoint area && WindowService.IsOpen(BriefingWindow))
            {
                _centreBriefing = null;
                Center(area.Lat, area.Lon);
            }
            if (_centreScene && _scene != null)
            {
                _centreScene = false;
                Center(_scene.Engagement.Point.Lat, _scene.Engagement.Point.Lon, ScenePanelCover);
            }
            // A mission area placed on the map is given now (outside the click), a stale pick ends.
            if (MissionPick.Active)
                MissionPick.Frame(_mirror.MoverOf(Singleton<CampaignViewModel>.Instance.SelectedGroup));
            // ((Rework G5) A planned operation's area placed on the map, set now; nothing while none is being placed.)
            if (PlanPick.Active)
                PlanPick.Frame();
            // A right-click on another group of ours: its orders menu, once the button is up.
            OrdersMenu.Frame();
            // ((Rework F1: LEAVE TO COMMANDER "the highlighted default"; a Noesis key binding fires only with the focus in the
            // scene) Enter on a contact of our commanders' groups alone leaves it to them: polled here, once a press, not while the odds window
            // is over the scene.) ((Audit M02) Nor behind a watched battle, a battle being launched, a box being typed in (or let go this frame: the
            // Save box's own Enter), the Save window or the game's pause menu; and only while the scene's contact still waits.)
            if (_scene != null && _scene.Commanders && !WindowService.IsOpen(AutoResolveWindow)
                && (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Return) || UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.KeypadEnter))
                && _viewer == null && !_launching && _scene.StillPending && MapShortcutAllowed
                && !WindowService.IsOpen(SavesWindow) && PauseMenuNow() == null)
                _scene.LeaveCommand?.Execute(null);
            perf = MapPerf.Start();
            _waypoints.Follow();
            MapPerf.Add("waypoints", perf);
            if (_follow.Where(out Core.Geo.GeoPoint followedAt))
                Center(followedAt.Lat, followedAt.Lon);
            perf = MapPerf.Start();
            _convoys.Follow();
            MapPerf.Add("convoys", perf);
            perf = MapPerf.Start();
            _salvos.Follow();
            MapPerf.Add("missiles", perf);
            // ((Rework O1) The selected unit's horizon ring, following it.)
            // ((Rework O6) And the flyout's INTEL toggle "Horizon ring".)
            _horizon.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowHorizon;
            _horizon.Follow(Singleton<CampaignViewModel>.Instance.SelectedGroup);
            // ((1.0.4 contact rings) The selected group's contact ring, while the LAYERS switch "Contact ring" is on.)
            _contactRing.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowContactRing;
            _contactRing.Follow(Singleton<CampaignViewModel>.Instance.SelectedGroup);
            // ((1.0.4) The orders of flights on the ground: their field's or carrier's, selected or in the AIR OPS window.)
            _orderLines.Hidden = _scene != null;
            AirOpsViewModel airOps = AirOpsPanel;
            _orderLines.Follow(Singleton<CampaignViewModel>.Instance.SelectedGroup, airOps == null ? null : airOps.Group ?? (object)airOps.Field);
            // (Rework C2) The weather overlay: its box followed, a new moment's frame taken or started, the wind particles moved.
            perf = MapPerf.Start();
            _weatherLayer.Frame();
            MapPerf.Add("weather (wind streaks)", perf);
            // ((Rework N1) The lanes' hover.)
            perf = MapPerf.Start();
            _laneLayer.Frame();
            MapPerf.Add("lanes", perf);
            // ((Rework H4) The counters and cities faded and stacked for the zoom. ((Land unit plates) Its own key, apart
            // from the tick's "Land fronts": a part failing every pan frame is reported as its own.))
            perf = MapPerf.Start();
            TickPart("Land fronts (frame)", _frontsFrame);
            MapPerf.Add("fronts", perf);
            perf = MapPerf.Start();
            _strategy.Drawing.Frame();
            MapPerf.Add("drawings", perf);
        }

        // --- Merging at sea (0.20) -----------------------------------------------------------------------

        // Two of our groups met to merge (CampaignState.PendingMerge, the clock stopped): the merge panel, centred, once no
        // contact waits (the deployment scene comes first). It closes when the merge is over (Done, Merge all, a group left
        // without ships; or a group gone: the simulation ends the merge); closed with its X, the player is done sorting, as
        // with Done. Then the group the player had selected is selected again (the two are made again on the map as their
        // ships change: MapMirror), or the one merged into.
        private void ShowMerge()
        {
            PendingMerge merge = _sim.State.PendingMerge;
            if (_mergeShown != null && !WindowService.IsOpen(MergeWindow))
            {
                if (merge == _mergeShown)
                {
                    if (_sim.GuestView)
                    {
                        var error = _sim.RemoteSeat?.Pending.Blocked("merge/" + _sim.Prompts?.MergeKey) == true
                            ? null : _sim.Decide(new Core.Multiplayer.Decision { Kind = "merge", Id = merge.FromId, Target = merge.IntoId });
                        if (error != null) Game.Session.GameAlerts.Raise(error);
                    }
                    else _sim.Orders.EndMerge();
                    merge = null;
                }
                MergeClosed(null);
            }
            TaskForce from = merge != null ? _sim.State.Mover(merge.FromId) as TaskForce : null;
            TaskForce into = merge != null ? _sim.State.Mover(merge.IntoId) as TaskForce : null;
            // ((Rework Q4.4) Nor over the end of the war: after its CONTINUE.)
            if (from == null || into == null || _scene != null || _sim.State.PendingEngagement != null || _split != null || WindowService.IsOpen(VictoryWindow))
            {
                if (_mergeShown != null)
                    MergeClosed(null);
                return;
            }
            if (merge == _mergeShown)
                return;
            // Do not reopen a dismissed meeting while the host is still deciding it.
            if (_sim.GuestView && _sim.RemoteSeat?.Pending.Blocked("merge/" + _sim.Prompts?.MergeKey) == true)
                return;
            // ((Audit L51) A new merge waits behind an open battle report (one already up stays; one replaced while it waits goes, not left
            // showing the old meeting).)
            if (WindowService.IsOpen(ReportWindow))
            {
                if (_mergeShown != null)
                    MergeClosed(null);
                return;
            }
            _mergeShown = null;
            _meeting = (from.Id, into.Id);
            _mergeSelected = _mirror.MoverOf(Singleton<CampaignViewModel>.Instance.SelectedGroup) is TaskForce selected && (selected == from || selected == into)
                ? selected : null;
            // (A map tool or menu in use ends: the panel is the decision to take now.)
            _strategy.Drawing.EndTool();
            OrdersMenu.Close();
            var sorting = SortingWindow(merge);
            if (_sim.GuestView) sorting.EnableClose = enabled => WindowService.EnableClose(MergeWindow, sorting, enabled);
            WindowService.Show(MergeWindow, $"{from.Name} meets {into.Name}", "Merge.xaml", sorting, WindowLayout.CenteredFixed);
            // A missing window signifies Cancel only after this meeting was visible.
            if (WindowService.ModelOf(MergeWindow) == sorting) _mergeShown = merge;
        }

        private MergeViewModel SortingWindow(PendingMerge merge)
        {
            MergeViewModel sorting = null;
            sorting = new MergeViewModel(_sim, merge, Strategy.FleetPictures.Game, select =>
            {
                if (WindowService.ModelOf(MergeWindow) == sorting) MergeClosed(select);
            }, ToolRoom);
            return sorting;
        }

        // The merge panel closes (from it, with the group to select, or with none: the one selected before, if still at sea).
        private void MergeClosed(TaskForce select)
        {
            // The picture can close the merge before its receipt arrives.
            // Only redirect a selection that belonged to this very meeting.
            TaskForce before = _mergeSelected;
            if (select == null && _sim.GuestView && _mergeShown != null)
                select = MergeViewModel.Remaining(_sim.State, _meeting, before);
            _mergeShown = null;
            _mergeSelected = null;
            WindowService.Close(MergeWindow);
            select ??= before;
            if (select != null && _sim.State.TaskForces.Contains(select) && select.AtSea)
                _selectWhenOnMap = select;
        }

        // --- Splitting at sea (0.21) -------------------------------------------------------------------------

        // A group of ours at sea split (the MISSION panel's Split: OrdersMenu.SplitRequested): the sorting panel, centred, the
        // clock held (CampaignSim.Held) while it is open; closed with its X, it is cancelled. Not while a contact or a merge
        // waits. Typing the new group's name doesn't reach the game's hotkeys.
        private Merge.MergeViewModel _split;
        private UIElement _splitBox;
        private FrameworkElement _splitView;

        private void ShowSplit(TaskForce taskForce)
        {
            if (_scene != null || _guestViewer != null || _sim.State.PendingEngagement != null || _sim.State.PendingMerge != null || _mergeShown != null
                || taskForce == null || !_sim.State.TaskForces.Contains(taskForce) || !taskForce.AtSea || taskForce.Convoy != null)
                return;
            _strategy.Drawing.EndTool();
            OrdersMenu.Close();
            Merge.MergeViewModel opened = null;
            opened = new Merge.MergeViewModel(_sim, taskForce, Strategy.FleetPictures.Game, select =>
            {
                if (_split == opened) SplitClosed(select);
            }, ToolRoom);
            if (_sim.GuestView) opened.EnableClose = enabled => WindowService.EnableClose(SplitWindow, opened, enabled);
            WindowService.Show(SplitWindow, $"Split {taskForce.Name}", "Merge.xaml", opened, WindowLayout.CenteredFixed);
            if (WindowService.ModelOf(SplitWindow) != opened) return;
            _split = opened;
            _sim.Held = true;
            if (WindowService.ViewOf(SplitWindow) is FrameworkElement view && view != _splitView)
            {
                _splitView = view;
                view.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_splitBox = args.NewFocus);
                };
                view.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndSplitTyping();
                };
            }
        }

        // The split panel closes (from it, with the new group to select, or with none).
        private void SplitClosed(TaskForce select)
        {
            _split = null;
            _sim.Held = false;
            WindowService.Close(SplitWindow);
            EndSplitTyping();
            if (select != null && _sim.State.TaskForces.Contains(select) && select.AtSea)
                _selectWhenOnMap = select;
        }

        // Each tick: the split panel closed with its X (cancelled), or its group gone: the clock runs again.
        private void CheckSplit()
        {
            if (_split != null && _sim.GuestView && _sim.State.PendingMerge != null)
            {
                if (_split.CanEdit) Game.Session.GameAlerts.Raise("Split closed for a pending merge. Review the group before splitting.");
                SplitClosed(null);
            }
            if (_split != null && (!WindowService.IsOpen(SplitWindow) || !_sim.State.TaskForces.Contains(_split.SplitGroup) || !_split.SplitGroup.AtSea))
                SplitClosed(null);
        }

        private void EndSplitTyping()
        {
            if (_splitBox != null && Singleton<InputHandler>.Instance.typingElement == _splitBox)
                Typing(null);
            _splitBox = null;
        }

        // --- Deployment scene -------------------------------------------------------------------------

        // The deployment scene is open (a contact waits for Play Battle or Avoid).
        public bool Deploying => _scene != null;

        // The split panel is open (0.21): no orders on the map meanwhile.
        public bool Splitting => _split != null;

        // A contact waiting for the player: the contact and reach rings, and the deployment scene. It closes
        // when the contact is settled (Avoid, or back from the battle).
        private void ShowContact()
        {
            Engagement contact = _sim.State.PendingEngagement;
            _engagementLayer.Show(contact, _sim);
            // ((Audit M18) Kept under a watched battle until the viewer closes: what the scene holds back (the Formation Manager, the strip,
            // papers, merges) doesn't come up over the battle's end; it closes at the tick after.)
            if (_scene != null && _scene.Engagement != contact && _viewer == null)
                CloseScene();
            // ((0.26, battle viewer) No other contact's screen over a battle being watched.)
            if (contact != null && _scene == null && _viewer == null)
                OpenScene(contact);
        }

        // A new Admiralty offer (an order or an operation) not yet briefed: opened once no contact waits and no report or
        // other briefing is open, nor a panel on the left the player is using (a strategy panel, a base screen: the offer
        // waits until it closes).
        private void ShowBriefing()
        {
            // ((Rework G2) The Admiralty window already open: a board has been seen there, and doesn't reopen it after its X.)
            // ((Rework G3) A counter to a landing stands apart from the board, and comes first: it won't wait.)
            AdmiraltyOperation counter = _sim.State.Operations.FirstOrDefault(o => !o.Seen && o.Status == OrderStatus.Offered && o.Template == OperationTemplate.CounterLanding && _sim.State.IsPlayerSide(o.SideId));
            var board = _sim.State.Operations.Where(o => !o.Seen && o.Status == OrderStatus.Offered && o.Template != OperationTemplate.CounterLanding && _sim.State.IsPlayerSide(o.SideId)).ToList();
            if (_strategy.AdmiraltyOpen && board.Count > 1)
            {
                _sharedOffers = board[0].Id;
                board.ForEach(o => o.Seen = true);
            }
            // (Nor over the opening SITREP, the player still reading it: 0.22, the first intel order closed it. Only while the clock
            // stands, N16: left open, it held every briefing back for good; once the clock runs, the
            // briefing takes its place, OpenBriefing closing it.)
            // (0.25) Nor while an outcome paper is open or waits: the papers of orders ended come before new offers (ShowOutcome).
            if (_scene != null || WindowService.IsOpen(ReportWindow) || WindowService.IsOpen(BriefingWindow) || WindowService.IsOpen(SitrepWindow) && GameTime.IsPaused()
                || _strategy.IsOpen || _baseScreen != null || _outcomeShown != null || _sim.Admiralty.NextOutcome != null || WindowService.IsOpen(PeaceWindow)
                // ((Rework E3) Nor over the "While you were away" report: after its CLOSE.)
                || WindowService.IsOpen(AwayWindow)
                // ((Rework Q4.4) Nor over the end of the war's full screen: after its CONTINUE.)
                || WindowService.IsOpen(VictoryWindow)
                // ((Audit L51) Nor over the full windows outside the strip: INTEL, the Options, the Service Record.)
                || WindowService.IsOpen(IntelWindow) || WindowService.IsOpen(OptionsWindow) || WindowService.IsOpen(CareerWindow))
                return;
            // ((Rework G2) A board of offers is weighed side by side, in the Admiralty window: one paper at a time, its ACCEPT would
            // withdraw the others unread.)
            if (counter == null && board.Count > 1)
            {
                _strategy.OpenOffers();
                if (!_strategy.AdmiraltyOpen) return;
                board.ForEach(o => o.Seen = true);
                _sharedOffers = board[0].Id;
                return;
            }
            if (counter == null && Game.Session.SharedCampaign.Multiplayer && ShowSharedDecision()) return;
            AdmiraltyOperation operation = counter ?? board.FirstOrDefault();
            // ((Rework G4) A Captain's order comes issued under way, never offered: its paper (ACKNOWLEDGE) opens as an offer's would.
            // Career's task force and air base posts only: Theatre Commander's orders under way never pop up.)
            bool captain = Career.PlayerNode(_sim.State) is CommandNode post && !Admiralty.MayRefuse(post);
            AdmiraltyOrder order = operation == null
                ? _sim.State.AdmiraltyOrders.FirstOrDefault(o => !o.Seen && o.OperationId == 0 && _sim.State.IsPlayerSide(o.SideId)
                                                                 && (o.Status == OrderStatus.Offered || captain && o.Status == OrderStatus.Active))
                : null;
            if (operation == null && order == null)
                return;
            OpenBriefing(order, operation);
            if (!WindowService.IsOpen(BriefingWindow)) return;
            if (operation != null)
                operation.Seen = true;
            else
                order.Seen = true;
            _automaticOrder = order?.Id ?? 0;
            _automaticOperation = operation?.Id ?? 0;
        }

        // An Admiralty briefing (0.17: paper on the left, the live map on the right): the paper docked on the left, the
        // map centred on the order's area in the rest (its area drawn: AdmiraltyLayer). From the Admiralty panel too.
        private void OpenBriefing(AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            // (The paper takes the left of the map: a strategy panel there closes, and the opening SITREP, docked there too; an outcome
            // paper gives way unread, and comes back once the briefing is closed: ShowOutcome.)
            _strategy.SetPanel(null);
            WindowService.Close(SitrepWindow);
            HideOutcome();
            BriefingViewModel paper = null;
            paper = new BriefingViewModel(_sim, PaperPictures.Game, order, operation, () =>
            {
                if (WindowService.ModelOf(BriefingWindow) == paper) WindowService.Close(BriefingWindow);
            }, Peek, p => Center(p.Lat, p.Lon));
            WindowService.Show(BriefingWindow, operation != null ? $"Admiralty - Operation {operation.Name}" : "Admiralty",
                "Paper.xaml", paper, BriefingLayoutNow());
            if (Game.Session.SharedCampaign.Multiplayer && WindowService.ModelOf(BriefingWindow) == paper)
                _sim.Briefings.Presented(order, operation);
            _admiraltyLayer.Highlight(order, operation);
            AdmiraltyOrder focus = operation != null
                ? _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active) ?? _sim.Admiralty.PhasesOf(operation).FirstOrDefault()
                : order;
            if (focus != null && (focus.Area.Lat != 0 || focus.Area.Lon != 0))
                _centreBriefing = focus.Area;
        }

        // The briefing's place: on the left under the top bar, the paper's width, down to BriefingBottomGap above the bottom
        // bar (host units, as the game's windows: a 1080-pixel-high design, the height as the screen's shape and UI scale
        // leave it).
        private static WindowLayout BriefingLayoutNow() => new WindowLayout
        {
            X = BriefingX, Y = BriefingY, Width = BriefingWidth, Height = Math.Max(BriefingMinHeight, WindowService.HostSize().Height - BriefingY - BriefingBottomGap),
            MinWidth = 480, MinHeight = BriefingMinHeight, CanResize = true, NoScroll = true,
        };
        // ((Rework M1f-3) BriefingY under the v5 top bar, Core/Sim/TopBarView.BarHeight 74, and 12.)
        // ((Rework Q3.1, c5) The papers' one window (Report/Paper.xaml) 760 wide: at 150 % UI scale (1280 host units across at 1080p) it
        // still leaves the map 460 of them.)
        private const float BriefingX = 56, BriefingY = 86, BriefingWidth = 760, BriefingMinHeight = 400, BriefingBottomGap = 12;
        private GeoPoint? _centreBriefing;

        // A new campaign (0.21.1: a new campaign starts paused, and the opening SITREP serves as an initial
        // briefing): the game paused and the SITREP docked as a briefing, once, when nothing else is up.
        private bool _opening;
        private int _openingAttempts;
        private const string SitrepWindow = "sitrep";

        private void ShowOpening()
        {
            if (!_opening || _scene != null)
                return;
            // A failed opening must not pause the clock again on every retry.
            _openingAttempts++;
            _opening = Game.Session.SharedCampaign.Multiplayer && _openingAttempts < 3;
            if (_openingAttempts == 1 && !GameTime.IsPaused())
                Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
            Briefing paper = null;
            try
            {
                paper = Story.Opening(_sim.State, _sim.Catalog);
            }
            catch (Exception e)
            {
                // (Still docked, the clock paused: the paper says it couldn't be shown, the footer how to start; 0.22.)
                Plugin.Log.LogError($"Opening SITREP: {e}");
            }
            _openingPaper = paper;
            ShowSitrep(paper, SitrepViewModel.Kinds.Opening);
            if (WindowService.IsOpen(SitrepWindow)) _opening = false;
        }

        // The papers docked on the left (the SITREP, an Admiralty briefing) closed: for the deployment scene, and (0.25, audit F37) for
        // a strategy panel or a base screen opened after them, which they covered. Read again from the Messages and Admiralty panels.
        // (0.25) An outcome paper gives way too, unread: it comes back once the scene, panel or base screen is closed (ShowOutcome).
        private void ClosePapers()
        {
            _guestOpening = null; // interrupted by another scene, still unread
            WindowService.Close(SitrepWindow);
            WindowService.Close(BriefingWindow);
            HideOutcome();
            HideAward();
            HideCareerPaper();
        }

        // ((Tutorial lessons)Its foot line the campaign's own (the tutorial's says the lesson card walks him through), "Open the
        // Guide" in the lessons too (the Guide is never locked), and UNDERSTOOD noted for lesson 1's tick (Lessons.Note; its X at the lessons' tick).)
        private void ShowSitrep(Briefing paper, SitrepViewModel.Kinds kind)
        {
            SitrepViewModel model = null;
            model = new SitrepViewModel(PaperPictures.Game, paper, PaperViewModel.NavyIdOf(_sim.State, _sim.State.PlayerSideId), kind,
                () =>
                {
                    if (WindowService.ModelOf(SitrepWindow) != model) return;
                    Lessons.Note(_sim.State, Lessons.SitrepClosed);
                    WindowService.Close(SitrepWindow);
                }, OpenGuide, _sim.State.Definition);
            WindowService.Show(SitrepWindow, "SITREP 001", "Paper.xaml", model, BriefingLayoutNow());
        }

        // The opening SITREP again, as it was told (0.22: from its row in the Messages panel and from the
        // Guide); once the Messages panel no longer keeps it (its last FeedSize messages), re-issued from the situation now,
        // and said so. Not over a contact (the deployment scene hides the panels; said, never silent). The panel it was
        // opened from closes: the paper docks on the left, as a briefing.
        private void ReadSitrep()
        {
            if (_scene != null)
            {
                Game.Session.GameAlerts.Raise("The situation report can be read again once the contact is settled.");
                return;
            }
            Briefing paper = Story.OpeningAsTold(_sim.State);
            SitrepViewModel.Kinds kind = SitrepViewModel.Kinds.AsTold;
            if (paper == null)
            {
                kind = SitrepViewModel.Kinds.Reissued;
                try
                {
                    paper = Story.Opening(_sim.State, _sim.Catalog);
                    paper.Subject += " (RE-ISSUED)";
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"SITREP re-issued: {e}");
                }
            }
            // (From the Guide, the clock stays as the Guide left it while the player reads on.)
            if (_strategy.GuideOpen)
                _guidePaused = false;
            _strategy.SetPanel(null);
            // ((Rework Q2.1) No SITREP paper over the BASE window either: it is put away.)
            CloseBase();
            WindowService.Close(BriefingWindow);
            HideOutcome();
            ShowSitrep(paper, kind);
        }

        private void OpenGuide()
        {
            if (_scene == null)
                _strategy.GuideOpen = true;
        }

        // The Guide pauses the clock while it is open (0.22: paused when the Guide opens, the
        // previous state restored on close): the clock runs again when it closes if it ran when it opened, unless something stopped
        // it meanwhile (a contact, two groups met to merge, the split panel) or the player ran it again himself while reading.
        private bool _guideShown, _guidePaused;

        private void GuideClock()
        {
            bool open = _strategy.GuideOpen;
            if (_sim.GuestView)
            {
                if (_guideBox != null && !(open && _strategy.Guide.LibraryShown)) EndGuideTyping();
                return;
            }
            if (open && !_guideShown)
            {
                _guideShown = true;
                if (!GameTime.IsPaused())
                {
                    Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
                    _guidePaused = true;
                }
            }
            else if (open && _guidePaused && !GameTime.IsPaused())
            {
                _guidePaused = false;
            }
            else if (!open && _guideShown)
            {
                _guideShown = false;
                bool resume = _guidePaused && GameTime.IsPaused() && _scene == null && _sim.State.PendingEngagement == null
                              && _sim.State.PendingMerge == null && _split == null;
                _guidePaused = false;
                if (resume)
                    Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
            }
            // ((N26) The note under its tabs as the clock is, the player may run it while reading.)
            if (open)
                _strategy.Guide.ClockRunning = !GameTime.IsPaused();
            // (The Encyclopedia gone with the search box in focus: the hotkeys back, and a click on the box starts typing again.)
            if (_guideBox != null && !(open && _strategy.Guide.LibraryShown))
                EndGuideTyping();
        }

        private UIElement _guideBox;

        private void EndGuideTyping()
        {
            if (_guideBox == null)
                return;
            UIElement box = _guideBox;
            _guideBox = null;
            try
            {
                if (Singleton<InputHandler>.Instance.typingElement == box)
                    Typing(null);
                box.Keyboard?.ClearFocus();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Guide search: {e.Message}");
            }
        }

        // The campaign won or lost (Sim/Victory, 0.21): the end panel, centred, once, after the battle report that ended it.
        // (Once for the campaign, saved: CampaignState.VictoryShown, 0.22; a contact, a battle or a load before the next tick
        // meant it never came up.)
        // ((Rework Q4.4) A full screen on the game's paper (Ending/Victory.xaml, Core/Sim/WarEndPage), the map dimmed:
        // the rest of the screen stays locked as under a report (ReportOrEndOpen), a report arriving waits for its CONTINUE (FullWindowOpen),
        // a full window open is put away, one more window on top of it would be two; so would a battle being watched: it waits for that. The
        // report of the battle that ended the war comes first (ReportGate.EndWaits): held behind a full window, the page follows it once that
        // window closes and the report is read.)
        private void ShowVictory()
        {
            if (_endShown && !WindowService.IsOpen(VictoryWindow))
            {
                if (_sim.GuestView) _sim.RemoteSeat?.ReadOutcome(_sim.State);
                _endShown = false;
                RemoveEndDim();
                MedalArt.Release(Ending.VictoryViewModel.RibbonOwner);
            }
            // ((Rework E3) Nor over the "While you were away" report: after its CLOSE.)
            if (_sim.State.VictoryShown || !_sim.State.Decided || _scene != null || WindowService.IsOpen(ReportWindow) || _split != null || _mergeShown != null
                || WindowService.IsOpen(AwayWindow) || _viewer != null || Report.ReportGate.EndWaits(_sim.State))
                return;
            // (0.25, audit F51: a contact came up, and a battle could be fought, over a war already won) The game paused on it: Play
            // goes on with the campaign once the panel is read.
            // ((Rework D2) Under the new rules titled by the war's result, "Marginal victory", "Draw".)
            Ending.VictoryViewModel EndingPage()
            {
                Ending.VictoryViewModel ending = null;
                ending = new Ending.VictoryViewModel(_sim, Report.PaperPictures.Game, (award, side) => MedalArt.Load(Core.Sim.Awards.Book(_sim.State), award.ribbon, side, Ending.VictoryViewModel.RibbonOwner),
                    () => Strategy.StripWindowViewModel.Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight(), UiScale.Factor),
                    () => { if (WindowService.ModelOf(VictoryWindow) == ending) WindowService.Close(VictoryWindow); },
                    () => Strategy.AdmiraltyPictures.Game.PlayerPortrait(_sim.State),
                    () =>
                    {
                        // ((Rework G6) END THE CAMPAIGN: the main menu, the saves kept.)
                        if (WindowService.ModelOf(VictoryWindow) != ending) return;
                        WindowService.Close(VictoryWindow);
                        if (_sim.GuestView) Game.Session.SharedCampaign.LeaveGuest(_sim);
                        else Game.Session.CampaignSession.EndCampaign();
                    });
                return ending;
            }
            bool Open()
            {
                string title = _sim.State.NewRules ? Core.Sim.WarEnding.Name(Core.Sim.WarEnding.TierOf(_sim.State, _sim.State.PlayerSideId))
                    : _sim.State.Victor == _sim.State.PlayerSideId ? "Victory" : "Defeat";
                if (!_sim.GuestView && !GameTime.IsPaused())
                {
                    // ((Rework M1g-3b) In the Options' Last stops, as the end panel is titled.)
                    Core.Sim.LastStops.Record(_sim.State, Core.Sim.LastStops.War, false, $"The war is decided: {title}.", null);
                    Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
                }
                PutFullWindowsAway();
                if (_strategy.IsOpen)
                    _strategy.SetPanel(null);
                var page = EndingPage();
                WindowService.Show(VictoryWindow, title, "Victory.xaml", page, WindowLayout.CenteredFixed);
                return WindowService.ModelOf(VictoryWindow) == page;
            }
            if (!_paper.Present(null, Open, "The campaign has ended. Its outcome page could not be displayed.")) return;
            _sim.State.VictoryShown = true;
            _endShown = true;
            AddEndDim();
        }

        // ((Rework Q4.4) The end of the war's dim, as the battle viewer's: over the map, the top bar and the strip, below the window host and the time
        // controls; the bottom bar lies over it (BottomBarOverlay), so that bar and its plate are faded and dead to the mouse instead (Visibility left
        // alone: the scene's to hide). All gone as its window goes, whichever way (ShowVictory, each tick; a screen taken down).
        private const float EndBarOpacity = 0.3f;
        private Border _endDim;
        private bool _endShown;

        private void AddEndDim()
        {
            if (_endDim != null || !(CampaignView.Instance?.Content is Grid root))
                return;
            _endDim = new Border { Background = new SolidColorBrush(Color.FromArgb(178, 10, 10, 12)) };
            Grid.SetRowSpan(_endDim, Math.Max(1, root.RowDefinitions.Count));
            Grid.SetColumnSpan(_endDim, Math.Max(1, root.ColumnDefinitions.Count));
            root.Children.Insert(_strategyView != null && root.Children.Contains(_strategyView) ? root.Children.IndexOf(_strategyView) + 1 : Math.Min(2, root.Children.Count), _endDim);
            EndBar(EndBarOpacity, false);
        }

        private void EndBar(float opacity, bool live)
        {
            foreach (FrameworkElement view in new[] { _bottomBarView, _bottomPlate })
            {
                if (view == null)
                    continue;
                view.Opacity = opacity;
                view.IsHitTestVisible = live;
            }
        }

        private void RemoveEndDim()
        {
            if (_endDim != null && CampaignView.Instance?.Content is Grid root)
                root.Children.Remove(_endDim);
            if (_endDim != null)
                EndBar(1, true);
            _endDim = null;
        }

        // (Rework D2) A peace offer under the new rules (Core: WarWillState.Offer, Sim/WarEnding): its paper docked on the left as a
        // briefing (Peace.xaml), once nothing else needs the place: the deployment scene, a battle report, the end panel (and a war decided
        // whose panel has yet to come up), a briefing, an outcome paper open or waiting. Answered there (Fight on, or its ACCEPT), or
        // closed with its X: fighting on (not when the screen closes every window itself, a battle's launch: it comes up again). An offer
        // withdrawn or answered elsewhere (the test menu) closes it. The clock: held while an offer stands, as for an outcome paper
        // (OutcomeHolds: Space and Play say why), and paused as it comes whatever "Pause on alerts" says (CampaignDriver).
        private int _peaceShown;
        private const int PeaceFailuresBeforeRelease = 20;
        private int _peaceFailures;
        private bool _peaceFailing;

        // ShowPeace once a tick, on its own: failing PeaceFailuresBeforeRelease ticks running, the clock is no longer held for it (as an
        // outcome paper's, OutcomeTick).
        private void PeaceTick()
        {
            if (TickPart("Peace offer", ShowPeace))
            {
                _peaceFailures = 0;
                _peaceFailing = false;
                return;
            }
            if (++_peaceFailures != PeaceFailuresBeforeRelease)
                return;
            _peaceFailing = true;
            Plugin.Log.LogError($"The peace offer's paper failed {PeaceFailuresBeforeRelease} ticks running: the clock is no longer held for it.");
            Game.Session.GameAlerts.Raise("A peace offer's paper could not be shown (see the log): the clock is no longer held for it.");
        }

        private PeaceViewModel PeacePaper(Core.State.PeaceOffer offer)
        {
            PeaceViewModel terms = null;
            terms = new PeaceViewModel(_sim, PaperPictures.Game, offer, () =>
            {
                if (WindowService.ModelOf(PeaceWindow) != terms) return;
                _peaceShown = 0;
                WindowService.Close(PeaceWindow);
            });
            return terms;
        }

        private void ShowPeace()
        {
            Core.State.PeaceOffer offer = _sim.State.WarWill.Offer;
            if (_peaceShown != 0)
            {
                if (offer == null || offer.Id != _peaceShown)
                {
                    _peaceShown = 0;
                    WindowService.Close(PeaceWindow);
                }
                else if (!WindowService.IsOpen(PeaceWindow))
                {
                    _peaceShown = 0;
                    Core.Sim.WarEnding.FightOn(_sim.State);
                    return;
                }
                else
                    return;
            }
            if (offer == null || _scene != null || WindowService.IsOpen(ReportWindow) || WindowService.IsOpen(VictoryWindow) || _sim.State.Decided
                || WindowService.IsOpen(BriefingWindow) || _outcomeShown != null || _sim.Admiralty.NextOutcome != null || _mergeShown != null || _split != null
                // ((Rework M1e) Nor over an award's citation.)
                || _awardShown != null
                // ((Rework E3) Nor over the "While you were away" report: after its CLOSE.)
                || WindowService.IsOpen(AwayWindow))
                return;
            _strategy.SetPanel(null);
            WindowService.Close(SitrepWindow);
            var terms = PeacePaper(offer);
            WindowService.Show(PeaceWindow, Capitalised(Core.Sim.WarPapers.Heading(offer)), "Paper.xaml", terms, BriefingLayoutNow());
            // Only closing a successfully presented offer can mean Fight on.
            if (WindowService.ModelOf(PeaceWindow) != terms)
                throw new InvalidOperationException("The peace offer window did not open.");
            _peaceShown = offer.Id;
        }

        // The Admiralty outcome paper (0.25: a panel comes up when an Admiralty order is complete, the player's feedback
        // for completion; a briefing-style paper for every outcome, the clock paused until it is closed). The player's orders and
        // operations ended (Core: Admiralty.NextOutcome, oldest first, kept in the save until read) come one at a time, docked on the
        // left as a briefing (Outcome.xaml). The clock is held while any is unread (OutcomeHolds: the driver pauses the game in the
        // frame the outcome comes, the simulation ending its frame on that step, CampaignSim.Run, and keeps it paused, as for a
        // contact: Space and Play don't run it), shown or still waiting; the panels, base screen and the rest stay usable meanwhile.
        // The paper waits for the deployment scene, a battle report, the victory panel (and a war decided whose panel has yet to come
        // up), a merge or split, a strategy panel or base screen in use, a briefing or the SITREP; for any but the scene, an alert
        // says so as the outcome comes (OutcomeBlocker). It comes before new offers' briefings (ShowBriefing). A panel, the scene, a
        // briefing or the SITREP opening over it puts it away unread (HideOutcome): it comes back after them. CLOSE or the window's X
        // reads it; NEXT reads it and shows the next in the same window (its model swapped in place: no flicker, the window where the
        // player put it). With none left, the clock runs again if the hold paused it (OutcomePausedClock: it ran when the outcome came,
        // or the player pressed Play under it) and nothing else holds it (a contact, a merge, the split panel, the war decided, the
        // Guide) (ResumeAfterOutcome).
        private OrderOutcome _outcomeShown;
        private int _outcomeNoticed;
        private bool _outcomePaused;

        // An unread outcome paper of the player's, shown or waiting: the clock held (Game/Session/CampaignDriver). Not while its paper
        // can't be shown (ShowOutcome failing OutcomeFailuresBeforeRelease ticks running: OutcomeTick), lest the campaign freeze.
        // ((Rework D2) And a peace offer standing, shown or waiting (ShowPeace), until answered; not while its paper fails
        // to come up, PeaceFailuresBeforeRelease ticks running.)
        // ((Rework M1e) And an award's citation unread, shown or waiting (CampaignUI.Career: ShowAward).)
        // ((Rework M1b) And HQ's career paper, a promotion's offer or a relief, waiting (CampaignUI.Career: ShowCareerPaper).)
        public bool OutcomeHolds => !_outcomeFailing && _sim.Admiralty.NextOutcome != null || PeaceHolds || AwardHolds || CareerPaperHolds;
        private bool PeaceHolds => !_peaceFailing && _sim.State.WarWill.Offer != null && !_sim.State.Decided;

        // Space or Play pressed under the hold (the driver): why the clock won't run.
        public void SayOutcomeHolds()
        {
            // ((Rework M1b) HQ's career paper alone.)
            if (CareerPaperHolds && !AwardHolds && !PeaceHolds && _sim.Admiralty.NextOutcome == null)
            {
                string waits = _paperShown != null ? null : OutcomeBlocker();
                bool offer = _sim.State.CareerProgress.NextPaper?.Kind == Core.State.CareerPaperKind.Promotion;
                Game.Session.GameAlerts.Raise(string.IsNullOrEmpty(waits)
                    ? offer ? "HQ's offer of posts is open: choose your command to run the clock." : "HQ's paper is open: close it to run the clock."
                    : $"HQ's paper waits: close the {waits} to read it.");
                return;
            }
            // ((Rework M1e) An award's citation alone.)
            if (AwardHolds && !PeaceHolds && _sim.Admiralty.NextOutcome == null)
            {
                string waits = _awardShown != null ? null : OutcomeBlocker();
                Game.Session.GameAlerts.Raise(string.IsNullOrEmpty(waits) ? "A citation is open: close it to run the clock." : $"A citation waits: close the {waits} to read it.");
                return;
            }
            if (PeaceHolds && _sim.Admiralty.NextOutcome == null)
            {
                Game.Session.GameAlerts.Raise(_peaceShown != 0 ? "A peace offer waits for your answer: answer it to run the clock."
                    // ((Rework E3) Behind the "While you were away" report: named.)
                    : WindowService.IsOpen(AwayWindow) ? "A peace offer waits for your answer: it comes up once the While you were away report is closed."
                    : "A peace offer waits for your answer: it comes up once the window over it is closed.");
                return;
            }
            string blocker = _outcomeShown != null ? null : OutcomeBlocker();
            Game.Session.GameAlerts.Raise(string.IsNullOrEmpty(blocker)
                ? "An Admiralty paper is open: close it to run the clock."
                : $"An Admiralty paper waits: close the {blocker} to read it.");
        }

        // ShowOutcome once a tick, on its own: failing OutcomeFailuresBeforeRelease ticks running (about 5 s), the hold is let go,
        // logged and said (the paper still tried each tick; shown, the hold is back).
        private const int OutcomeFailuresBeforeRelease = 20;
        private int _outcomeFailures;
        private bool _outcomeFailing;

        private void OutcomeTick()
        {
            if (TickPart("Outcome paper", ShowOutcome))
            {
                _outcomeFailures = 0;
                _outcomeFailing = false;
                return;
            }
            if (++_outcomeFailures != OutcomeFailuresBeforeRelease)
                return;
            _outcomeFailing = true;
            Plugin.Log.LogError($"The Admiralty outcome paper failed {OutcomeFailuresBeforeRelease} ticks running: the clock is no longer held for it.");
            Game.Session.GameAlerts.Raise("An Admiralty paper could not be shown (see the log): the clock is no longer held for it. Its order is in the Admiralty panel.");
        }

        // A step of Tick on its own: an exception logged (once while it repeats) and the next step run.
        private readonly System.Collections.Generic.Dictionary<string, string> _tickErrors = new System.Collections.Generic.Dictionary<string, string>();

        private bool TickPart(string part, Action action)
        {
            try
            {
                action();
                _tickErrors.Remove(part);
                return true;
            }
            catch (Exception e)
            {
                string error = e.ToString();
                if (!_tickErrors.TryGetValue(part, out string last) || last != error)
                {
                    _tickErrors[part] = error;
                    Plugin.Log.LogError($"Campaign screen, {part}: {e}");
                }
                return false;
            }
        }

        // The driver paused the running clock for the hold (not for a contact, a merge or the war decided): run again once all are read.
        public void OutcomePausedClock() => _outcomePaused = true;

        private void ShowOutcome()
        {
            // (Closed by its X: read, as with CLOSE.)
            if (_outcomeShown != null && !WindowService.IsOpen(OutcomeWindow))
                CloseOutcome();
            // (The clock running with no paper held: a pause from an earlier one is no longer ours to undo, GuideClock's way. Still
            // paused, all read: the clock run again once the split panel or the Guide that held it back is closed.)
            if (_outcomePaused && _outcomeShown == null && !OutcomeHolds)
            {
                if (!GameTime.IsPaused())
                    _outcomePaused = false;
                else
                    ResumeAfterOutcome();
            }
            OrderOutcome next = _sim.Admiralty.NextOutcome;
            if (next == null || _outcomeShown != null)
                return;
            if (Game.Session.SharedCampaign.Multiplayer) ClearForOutcome(false);
            string blocker = OutcomeBlocker();
            // (Each new outcome once, by the newest id: one coming behind another still waiting is told too.)
            int newest = _sim.State.Outcomes.Where(o => _sim.State.IsPlayerSide(o.SideId)).Max(o => o.Id);
            if (newest > _outcomeNoticed)
            {
                _outcomeNoticed = newest;
                if (!string.IsNullOrEmpty(blocker))
                {
                    OrderOutcome latest = _sim.State.Outcomes.First(o => o.Id == newest);
                    Game.Session.GameAlerts.Raise($"{Capitalised(OutcomePaper.Heading(latest))}: {latest.Title}. Its paper comes up when the {blocker} is closed.");
                }
            }
            if (blocker != null)
                return;
            PresentOutcome(next);
        }

        // What keeps the paper from showing now: null, nothing; "" the deployment scene (no alert: the contact is the news); else what
        // to close, for the alert.
        private string OutcomeBlocker() =>
            _scene != null ? ""
            : WindowService.IsOpen(ReportWindow) ? "battle report"
            // ((Rework E3) The "While you were away" report first.)
            : WindowService.IsOpen(AwayWindow) ? "While you were away report"
            : WindowService.IsOpen(VictoryWindow) || _sim.State.Decided && !_sim.State.VictoryShown ? "victory panel"
            : _mergeShown != null ? "merge panel"
            : _split != null ? "split panel"
            : _strategy.IsOpen ? "panel"
            : _baseScreen != null ? "base screen"
            // ((Audit L51) The full windows outside the strip.)
            : WindowService.IsOpen(IntelWindow) ? "Intelligence window"
            : WindowService.IsOpen(OptionsWindow) ? "Options window"
            : WindowService.IsOpen(CareerWindow) ? "Service Record"
            : WindowService.IsOpen(BriefingWindow) ? "briefing"
            : WindowService.IsOpen(SitrepWindow) ? "SITREP"
            : WindowService.IsOpen(PeaceWindow) ? "peace offer"
            // ((Rework M1e) An award's citation open.)
            : _awardShown != null ? "citation"
            // ((Rework M1b) HQ's career paper open.)
            : _paperShown != null ? "HQ paper"
            : null;

        private static string Capitalised(string heading) => string.IsNullOrEmpty(heading) ? heading : heading.Substring(0, 1) + heading.Substring(1).ToLowerInvariant();

        // A delayed click from the previous page cannot dismiss its replacement.
        private void PresentOutcome(OrderOutcome next)
        {
            OutcomeViewModel paper = null;
            paper = new OutcomeViewModel(_sim, PaperPictures.Game, next, () =>
            {
                if (_outcomeShown == next && WindowService.ModelOf(OutcomeWindow) == paper) CloseOutcome();
            }, p => Center(p.Lat, p.Lon));
            WindowService.Show(OutcomeWindow, OutcomePaper.WindowTitle(_sim.State, next), "Paper.xaml", paper, BriefingLayoutNow());
            if (WindowService.ModelOf(OutcomeWindow) != paper)
                throw new InvalidOperationException("The Admiralty result window did not open.");
            _outcomeShown = next;
        }

        // Read only the paper on screen. Swap in the next one before releasing the clock.
        private void CloseOutcome()
        {
            OrderOutcome read = _outcomeShown;
            _outcomeShown = null;
            if (read != null)
            {
                Game.Session.SharedCampaign.HostLink?.Papers.Outcomes.Add(read);
                _sim.Admiralty.Read(read);
            }
            OrderOutcome next = _sim.Admiralty.NextOutcome;
            if (next != null && WindowService.IsOpen(OutcomeWindow))
            {
                PresentOutcome(next);
                return;
            }
            WindowService.Close(OutcomeWindow);
            // ((Rework M1e) Not while another hold remains (an award's citation, a peace offer).)
            if (read != null && next == null && !OutcomeHolds)
                ResumeAfterOutcome();
        }

        // All read: the clock runs again if the hold paused it. Not if something else stopped it meanwhile (a contact, a merge, the war
        // decided): the flag goes. Not yet while the split panel or the Guide is open (each holds or pauses the clock its own way): the
        // flag stays, and ShowOutcome tries again each tick until they close.
        private void ResumeAfterOutcome()
        {
            if (!_outcomePaused)
                return;
            if (!GameTime.IsPaused() || _scene != null || _sim.State.PendingEngagement != null || _sim.State.PendingMerge != null || _mergeShown != null
                || _sim.State.Decided && !_sim.State.VictoryShown || WindowService.IsOpen(VictoryWindow))
            {
                _outcomePaused = false;
                return;
            }
            if (_split != null || _sim.Held || _strategy.GuideOpen)
                return;
            _outcomePaused = false;
            Singleton<CampaignViewModel>.Instance.TimeCompression.PlayPause.Execute(null);
        }

        // The paper put away unread, to come back (ClosePapers, OpenBriefing, ReadSitrep): the clock stays held.
        private void HideOutcome()
        {
            _outcomeShown = null;
            _guestOutcome = 0;
            WindowService.Close(OutcomeWindow);
        }

        // A battle report for the player not yet shown: centred on the map once no contact waits. The oldest first, its CONTINUE
        // saying how many more wait (0.22.1).
        // ((Rework Q3.2) Held while a full window is open, up as it closes (Report/ReportGate): its windows tested first and the reports
        // counted without a list, an idle tick allocates nothing.)
        private void ShowReport()
        {
            // ((0.26, battle viewer) Not while a battle is watched: its own report is in its window, the others wait for it to close.)
            bool ending = _sim.State.Decided && !_sim.State.VictoryShown;
            bool blocked = ending ? _split != null || _mergeShown != null || WindowService.IsOpen(AwayWindow) || VictoryOpen : FullWindowOpen();
            BattleReport report = Report.ReportGate.Next(_sim.State, _scene != null || WindowService.IsOpen(ReportWindow) || _viewer != null || blocked);
            if (report == null) return;
            report.Seen = true;
            try { PresentReport(report, () => BattleReportViewModel.Unseen(_sim.State)); }
            finally { report.Seen = WindowService.ModelOf(ReportWindow) is BattleReportViewModel open && open.Report == report; }
            if (!report.Seen) return;
            _automaticReport = report.EngagementId;
            Game.Session.SharedCampaign.HostLink?.Papers.Reports.Add(report.EngagementId);
            UpdateSteps();
        }

        // ((Rework Q3.2) No two full windows stacked: whichever is open put away (a strip window, the base, INTEL, Options, the Service
        // Record). The papers stay: the Away report is what the player comes back to.)
        private void PutFullWindowsAway()
        {
            if (_strategy.StripWindow != null)
                _strategy.SetPanel(null);
            CloseBase();
            WindowService.Close(IntelWindow);
            WindowService.Close(OptionsWindow);
            if (WindowService.IsOpen(CareerWindow))
                CloseCareer();
        }

        // (What a report arriving by itself waits behind.)
        private bool FullWindowOpen() =>
            _strategy.StripWindow != null || _baseScreen != null || WindowService.IsOpen(IntelWindow) || WindowService.IsOpen(OptionsWindow)
            || WindowService.IsOpen(CareerWindow) || WindowService.IsOpen(AwayWindow) || _strategy.GuideOpen || WindowService.IsOpen(VictoryWindow);

        // ((Rework Q4.4) What locks the rest of the screen: a report, or the end of the war's full screen.)
        internal bool VictoryOpen => WindowService.IsOpen(VictoryWindow);
        private bool ReportOrEndOpen => WindowService.IsOpen(ReportWindow) || VictoryOpen || _viewer != null || _guestViewer != null;

        // ((Rework Q3.2) The report's window: the strip windows' size, centred beside the strip (StripLayout). (Rework Q3.4) As a step of the flow, the
        // step strip's room above and below it, as the odds'.)
        private (double Width, double Height) ReportSize() =>
            Strategy.StripWindowViewModel.Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight() - (_reportInFlow ? 2 * (float)BattleSteps.Height : 0), UiScale.Factor);

        // (0.26, auto-resolve step 4: the report can be reopened later) A battle report kept, opened again from the battle history
        // (the Victory panel's Battles tab; (rework E3) the "While you were away" report's REPORT): the same window, CLOSE, nothing waiting. Not
        // over a contact's screen, nor in place of an unseen report (ShowReport's, which comes first).
        internal void OpenReport(BattleReport report)
        {
            if (report == null)
                return;
            // A history row can survive a refresh that replaced its report object.
            if (_sim.GuestView && !_sim.State.Reports.Contains(report))
            {
                var current = _sim.State.Reports.FirstOrDefault(r => r.EngagementId == report.EngagementId &&
                    r.PlayerSideId == report.PlayerSideId && r.At == report.At);
                if (current == null)
                {
                    Game.Session.GameAlerts.Raise("This report is no longer in the shared history.");
                    return;
                }
                report = current;
            }
            // (Said why when it can't: Report did nothing, silently.)
            if (_scene != null)
            {
                Game.Session.GameAlerts.Raise("A contact's screen is open: settle the contact first, then open the report again.");
                return;
            }
            if (WindowService.IsOpen(ReportWindow) && (_guestReport != 0 || _sim.State.UnseenReports(_sim.State.PlayerSideId).Count > 0))
            {
                Game.Session.GameAlerts.Raise("A new battle report is open: close it first, then open this one again.");
                return;
            }
            WindowService.Close(ReportWindow);
            // ((Rework Q1.0: no two full windows stacked) The window it is opened from put away first.)
            PutFullWindowsAway();
            // A successful manual read also consumes this guest's pending copy.
            _reportInFlow = false;
            _automaticReport = 0;
            ShowReportWindow(report, null);
            if (!WindowService.IsOpen(ReportWindow)) return;
            report.Seen = true;
            if (_sim.GuestView) _sim.RemoteSeat?.Papers.MarkReportRead(report.EngagementId);
        }

        private readonly ReportGate.Presentation _paper = new();

        private bool PresentReport(BattleReport report, Func<int> waiting)
        {
            bool Open()
            {
                if (_sim.State.Decided)
                {
                    PutFullWindowsAway();
                    if (_strategy.GuideOpen) _strategy.SetPanel(null);
                }
                _reportInFlow = Report.ReportGate.OfTheFlow(report, _flowEngagement);
                if (_reportInFlow) _reportLine = BattleSteps.ReportLine(report, _flowEngagement, _stepLine);
                ShowReportWindow(report, waiting);
                return WindowService.ModelOf(ReportWindow) is BattleReportViewModel;
            }
            return _paper.Present(report.EngagementId, Open,
                $"The battle report from {report.At:yyyy-MM-dd HH:mm}Z could not be displayed. It remains in battle history.");
        }

        // The fallback uses the game's immediate-mode UI, independent of the
        // view loader that failed. Recheck identity before consuming a report.
        internal string PendingPaper
        {
            get
            {
                if (_scene != null || ReportOrEndOpen || _split != null || _mergeShown != null) return null;
                if (!_paper.Waiting) return PendingNotice();
                if (_paper.Report is int id)
                {
                    if (_sim.GuestView ? _sim.RemoteSeat?.Papers.Reports.First != id : ReportGate.Next(_sim.State, false)?.EngagementId != id)
                        return null;
                }
                else if (!_sim.State.Decided || _sim.State.VictoryShown) return null;
                return _paper.Summary;
            }
        }

        internal void ResolvePaper(bool retry)
        {
            if (PendingPaper == null) return;
            if (!_paper.Waiting) { ResolveNotice(retry); return; }
            var id = _paper.Report;
            _paper.Reset();
            if (retry) return;
            if (id != null)
            {
                if (_sim.GuestView) _sim.RemoteSeat?.Papers.MarkReportRead(id.Value);
                else
                {
                    ReportGate.Next(_sim.State, false).Seen = true;
                    Game.Session.SharedCampaign.HostLink?.Papers.Reports.Add(id.Value);
                }
            }
            else
            {
                _sim.State.VictoryShown = true;
                if (_sim.GuestView) _sim.RemoteSeat?.ReadOutcome(_sim.State);
            }
        }

        private void ShowReportWindow(BattleReport report, Func<int> waiting)
        {
            BattleReportViewModel model = null;
            void Show(BattleReport entry, Core.Multiplayer.SharedReport tabs, string summary)
            {
                BattleReportViewModel page = null;
                page = new BattleReportViewModel(_sim, Strategy.FleetPictures.Game, Report.PaperPictures.Game,
                    entry, waiting, () =>
                    {
                        if (WindowService.ModelOf(ReportWindow) == page) WindowService.Close(ReportWindow);
                    }, ReportSize, tabs, summary);
                model = page;
                WindowService.Show(ReportWindow, BattleReportViewModel.WindowTitle(entry), "BattleReport.xaml", model, StripLayout);
            }

            string message = null;
            if (_sim.GuestView && _sim.RemoteSeat != null && !_sim.ReportPages.ContainsKey(report))
            {
                void UpdateReport(Core.Multiplayer.ReportArchive.Detail detail, string fallback)
                {
                    // Never reopen a dismissed report or displace another window.
                    if (model == null || !ReferenceEquals(WindowService.ModelOf(ReportWindow), model)) return;
                    TickPart("Shared battle report", () => Show(detail?.Report ?? report, detail?.Tabs, fallback));
                }
                message = _sim.RemoteSeat.Reports.Open(_sim.RemoteSeat, report,
                    detail => UpdateReport(detail, detail == null ? "Summary only. Reopen to retry." : null),
                    () => UpdateReport(null, "Report interrupted. Reopen from the current history after synchronization."));
            }
            Show(report, null, message);
        }

        // As the task force mode's pre-mission screen, on the campaign map: the campaign's own symbols, the
        // formation manager, strategy bar, panels and bottom bar give way to the scene; the map centres and
        // zooms on the contact.
        private void OpenScene(Engagement contact, DeploymentViewModel.Screen shared = null)
        {
            // (A drawing tool or mission area in use ends, a right-click menu and (0.25) the MISSION panel close: the deployment scene's
            // clicks are its own, and no orders are taken while it is up.)
            _strategy.Drawing.EndTool();
            OrdersMenu.Close();
            WindowService.Close(MissionWindow);
            WindowService.Close(InspectorWindow);
            // ((Rework Q3.4) The battle flow begins: the report that comes of this contact is its last step.)
            _flowEngagement = contact.Id;
            // (The papers docked on the left give way to the scene: 0.22, they stayed over it. The SITREP stays in the
            // Messages panel; an Admiralty briefing in its panel.)
            ClosePapers();
            // (The task force panel too, and no group followed: 0.22, N11, its Follow and Show dragged the
            // map off the contact.)
            WindowService.Close(DetailsWindow);
            // ((Audit L50) And a corps card: docked bottom right, it sat on the scene's answer buttons.)
            WindowService.Close(CorpsWindow);
            _follow.Stop();
            _launching = false;
            var (ourPosture, ourBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Blue);
            var (enemyPosture, enemyBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Red);
            _scene = shared != null
                ? new DeploymentViewModel(_sim, contact, shared, Strategy.FleetPictures.Game, Report.PaperPictures.Game,
                    new DeployLook(ourPosture, ourBrush), new DeployLook(enemyPosture, enemyBrush), ShowGroup, ShowFormation, () => ReportOrEndOpen)
                : new DeploymentViewModel(_sim, contact, Strategy.FleetPictures.Game, Report.PaperPictures.Game, new DeployLook(ourPosture, ourBrush), new DeployLook(enemyPosture, enemyBrush),
                                             PlayBattle, AutoResolveBattle, ShowGroup, ShowFormation, () => Report.ReportGate.Refuses(true, ReportOrEndOpen),
                                             () => BeforePlay(contact));
            // (A narrow window: each group's In formation / Dispersed under its summary.)
            if (Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
            {
                var deployment = _scene;
                deployment.DecisionPending = () => _scene != deployment || !deployment.StillPending ||
                    PreparingCheckpoint || _launching || BattleSession.Active || _viewer != null ||
                    WindowService.ModelOf(AutoResolveWindow) is AutoResolveViewModel;
                deployment.SchedulePlay = action => ScheduleCheckpoint(action, tactical: true);
                deployment.ScheduleGarrison = () => ScheduleSharedAuto(contact, () =>
                {
                    _sim.Recovery.ApplyGarrison(_sim, contact);
                    Game.Session.Saves.AfterBattle("shared encounter", _sim.State.Now);
                    Game.Session.SharedCampaign.AwaitGuest();
                });
            }
            _scene.Fit(WindowService.HostSize().Width / UiScale.Factor);
            _stepLine = BattleSteps.LineOf(_scene.Title, contact.At);
            // (0.25, audit F13) Odds shown for a deployment the player then changes (a group ticked, an airfield's count or loadout,
            // formation or dispersed) go: they were for the old one. (A group moved or re-led is caught as Resolve is pressed.)
            _scene.GroupsChanged += () => WindowService.Close(AutoResolveWindow);
            RemoveBaseView();
            _strategy.SetPanel(null);
            SetPanelOpen(null, false);
            UpdateForces();
            Singleton<CampaignViewModel>.Instance.SelectedGroup = null;
            _mirror.Hidden = true;
            foreach (FrameworkElement view in new[] { _strategyView, _bottomBarView, _bottomPlate })
            {
                if (view != null)
                    view.Visibility = Visibility.Collapsed;
            }
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            map.Zoom = 6f;
            map.Center = GameGeo.Position(contact.Point);
            // Centred again next frame, in the part of the map left of the mission panel (once the new zoom is laid out).
            _centreScene = true;

            _sceneLayer = new DeploymentLayer(_scene);
            _sceneLayer.Attach();
            if (CampaignView.Instance.Content is Grid root)
            {
                _sceneView = XamlLoader.Load("DeploymentScene.xaml");
                _sceneView.DataContext = _scene;
                Grid.SetRow(_sceneView, 0);
                Grid.SetColumnSpan(_sceneView, 2);
                // ((Rework M1f-3) At the mod's interface scale, under the top bar.)
                UiScale.Apply("scene", _sceneView);
                GameTheme.Fallbacks(_sceneView, "contact");
                _sceneView.Margin = new Thickness(0, WindowService.TopBarHeight, 0, 0);
                // Above the map and the top bar, below the game's windows and time controls.
                root.Children.Insert(Math.Min(2, root.Children.Count), _sceneView);
            }
            UpdateSteps();
        }

        // ((Rework Q3.4) The step strip all the flow's steps share (Kit/StepStrip.xaml, BattleSteps): one view under the top
        // bar, put up the first time a flow needs it, above the scene and (ShowViewer inserts it under) the viewer's dimming, below the game's windows.
        private readonly BattleSteps _steps = new BattleSteps();
        private FrameworkElement _stepsView;
        // The lines it shows: the contact's (OpenScene), and the open report's (ShowReport), kept apart: a contact opened behind a report leaves the
        // report's on the Report step (BattleSteps.LineFor).
        private string _stepLine = "", _reportLine = "";
        // The contact last on the scene, and whether the open report is the flow's last step (Report.ReportGate.OfTheFlow).
        private int _flowEngagement;
        private bool _reportInFlow;
        private bool _stepsBesideStrip;

        // Each tick and as a step opens: the step up, told only when something changed; nothing allocated, nothing asked of the windows but whether
        // they are open, and nothing at all outside a flow but those.
        private void UpdateSteps()
        {
            if (_reportInFlow && !WindowService.IsOpen(ReportWindow))
                _reportInFlow = false;
            BattleStepKind step = BattleSteps.Of(_viewer != null && _viewedTest == null, _viewer != null && _viewer.ReportChosen, _reportInFlow,
                                                 WindowService.IsOpen(AutoResolveWindow), _scene != null, _scene != null && _scene.DeployTab.Chosen);
            if (_stepsView == null)
            {
                if (step == BattleStepKind.None || !(CampaignView.Instance?.Content is Grid root))
                    return;
                _stepsView = XamlLoader.Load("StepStrip.xaml");
                _stepsView.DataContext = _steps;
                Grid.SetRow(_stepsView, 0);
                Grid.SetColumnSpan(_stepsView, 2);
                UiScale.Apply("steps", _stepsView);
                GameTheme.Fallbacks(_stepsView, "step strip");
                root.Children.Insert(_sceneView != null && root.Children.Contains(_sceneView) ? root.Children.IndexOf(_sceneView) + 1 : Math.Min(2, root.Children.Count), _stepsView);
                PlaceSteps();
            }
            _steps.Show(step, BattleSteps.LineFor(step, _viewer != null, _reportLine, _stepLine), _sim.ClockStopped);
            // (Beside the left strip when it is up: the report of a played battle; the scene and its steps collapse it.)
            if (_stepsBesideStrip != (_strategyView != null && _strategyView.Visibility == Visibility.Visible))
                PlaceSteps();
        }

        private void PlaceSteps()
        {
            _stepsBesideStrip = _strategyView != null && _strategyView.Visibility == Visibility.Visible;
            if (_stepsView != null)
                _stepsView.Margin = new Thickness(_stepsBesideStrip ? (float)(Core.Sim.TopBarView.StripWidth * UiScale.Factor) : 0, WindowService.TopBarHeight, 0, 0);
        }

        // ((Rework Q3.4) How far down the flow's windows start, in the host's units: under the top bar and the step strip.)
        private static float StepsBottom => WindowService.TopBarHeight + (float)(BattleSteps.Height * UiScale.Factor);

        private void CloseScene()
        {
            // (The odds window goes with the contact it was for: 0.22, left open after an Avoid, its Resolve applied a battle
            // that never happened.)
            WindowService.Close(AutoResolveWindow);
            if (_scene == null)
                return;
            if (_sceneView != null && CampaignView.Instance?.Content is Grid root)
                root.Children.Remove(_sceneView);
            _sceneView = null;
            _sceneLayer?.Detach();
            _sceneLayer = null;
            _scene = null;
            _mirror.Hidden = false;
            foreach (FrameworkElement view in new[] { _strategyView, _bottomBarView, _bottomPlate })
            {
                if (view != null)
                    view.Visibility = Visibility.Visible;
            }
            UpdateForces();
            // ((Rework E3) A "While you were away" report docked on the left for the contact: back on the right.)
            RedockAway();
        }

        // ((Rework Q3.4) In the part of the map the battle window leaves.)
        private void ShowGroup(DeployGroup group) => Center(group.Position.Lat, group.Position.Lon, ScenePanelCover);

        // Once (0.22: a double click launched the battle twice). The mission is written first: if that fails, the player is
        // told on the deployment scene, with nothing closed nor saved.
        private bool _launching;
        private BattlePlan _briefedPlan;

        // Let the saving notice paint before the synchronous, verified write.
        private void AnswerCheckpoint(string error)
        {
            var answer = _checkpointAnswer;
            _checkpointAnswer = null;
            answer?.Invoke(error);
        }

        private void ScheduleCheckpoint(Action action, bool tactical = false)
        {
            if (Game.Session.CampaignSession.Loading || Game.Session.CampaignSession.Interrupted ||
                PreparingCheckpoint || _launching || _viewer != null || _scene == null || _sim.GuestView) return;
            var scene = _scene;
            string key = scene.SharedKey();
            var host = Game.Session.SharedCampaign.HostLink;
            var start = tactical && host != null ? new Core.Multiplayer.CampaignLink.BattleStart(host) : null;
            _checkpointAnswer = tactical ? null : host?.DeferBattleAnswer();
            _checkpointFrame = UnityEngine.Time.frameCount + 2;
            _checkpointAction = () =>
            {
                if (_checkpointAnswer != null && !Game.Session.SharedCampaign.CanFinishGuestDecision(host) ||
                    scene != _scene || !scene.StillPending || scene.EditingDeployment || scene.SharedKey() != key ||
                    _launching || _viewer != null || !Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
                {
                    AnswerCheckpoint("Deployment or connection changed. Check it before starting.");
                    Game.Session.GameAlerts.Raise("Deployment or connection changed. Check it before starting.");
                    return true;
                }
                if (tactical)
                {
                    if (start == null)
                    {
                        scene.ShowLaunchFailure("Connect the guest in Ctrl+F6 before starting a battle.");
                        return true;
                    }
                    var contact = scene.Engagement;
                    string Save() => BeforePlay(contact) ??
                        Game.Session.Saves.Save("Before shared battle " + contact.Id, autosave: true, beforeBattle: true, verify: true);
                    if (!start.Ready(Game.Session.SharedCampaign.HostLink, Save, out string error))
                    {
                        if (error != null) { scene.ShowLaunchFailure(error); return true; }
                        WaitingForDeployment = true;
                        return false;
                    }
                }
                action();
                return true;
            };
        }

        // Both the viewer and a landing left to the garrison can change the
        // campaign as soon as they start. Protect the same verified save first.
        private void ScheduleSharedAuto(Engagement contact, Action begin)
        {
            ScheduleCheckpoint(() =>
            {
                if (_sim.State.PendingEngagement != contact || _scene?.Engagement != contact) return;
                string error = Game.Session.Saves.Save("Before shared auto-resolve " + contact.Id,
                    autosave: true, beforeBattle: true, verify: true);
                if (error != null)
                {
                    AnswerCheckpoint(Core.Multiplayer.SharedRecovery.CheckpointRefused);
                    Game.Session.GameAlerts.Raise(error);
                    return;
                }
                try
                {
                    Game.Session.Saves.ProtectCheckpoint();
                    _sim.Recovery.StartAuto(contact);
                    begin();
                    AnswerCheckpoint(_sim.Recovery.Failed ? "The host must recover the shared campaign." :
                        _sim.Recovery.AwaitingSave ? Core.Multiplayer.SharedRecovery.SavePending : null);
                }
                catch (Exception e)
                {
                    if (_sim.Recovery.Resolving) _sim.Recovery.Settled(false);
                    if (_sim.Recovery.AwaitingSave) _sim.Recovery.WriteFailed();
                    AnswerCheckpoint("The shared battle could not finish. Check with the host before trying again.");
                    Plugin.Log.LogWarning("Shared auto-resolution failed: " + e.GetType().Name);
                    Game.Session.GameAlerts.Raise("The shared battle could not finish. Check the campaign save.");
                }
            });
        }

        private string BeforePlay(Engagement contact)
        {
            if (!Game.Session.SharedCampaign.Multiplayer) return null;
            if (_launching || BattleSession.Active || _sim.State.PendingEngagement != contact)
                return "Reopen the current deployment.";
            return Game.Session.SharedCampaign.BattleRefusal(_sim, contact.Id);
        }

        private void PlayBattle(BattlePlan plan, string title)
        {
            if (_launching || BattleSession.Active || _sim.State.PendingEngagement != plan.Engagement)
            {
                if (Game.Session.SharedCampaign.Hosting)
                {
                    string reason = _launching || BattleSession.Active ? "A battle is already starting." :
                        "This contact changed. Reopen deployment.";
                    _scene?.ShowLaunchFailure(reason);
                    Plugin.Log.LogWarning("Shared battle preflight: " + reason);
                }
                return;
            }
            // Building the deployment can stand down arming flights. Restore them
            // on every preparation refusal, even if the Steam lobby changed.
            void RefusePreparation(string reason)
            {
                _sim.Battles.PutBackStoodDown(plan);
                Game.Session.GameAlerts.Raise(reason);
            }
            if (Game.Session.SharedCampaign.BattleRefusal(_sim, plan.Engagement.Id) is string refusal)
            {
                _scene?.ShowLaunchFailure(refusal);
                Plugin.Log.LogWarning("Shared battle preflight: " + refusal);
                RefusePreparation(refusal);
                return;
            }
            try
            {
                if (!ReferenceEquals(_briefedPlan, plan))
                {
                    _sim.Admiralty.Brief(plan);
                    _briefedPlan = plan;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Preparing the battle orders failed: " + e.GetType().Name);
                RefusePreparation("The briefing could not be prepared. Check the orders and try again.");
                return;
            }
            // (0.23: airbases in battles) The air bases of both sides within 300 nm, as fields: a played battle's only (once a plan;
            // one that fails leaves the plan as it was, and the battle is fought without them).
            try
            {
                _sim.Battles.PlaceFields(plan);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle: airfields not placed: {e}");
            }
            string mission;
            try
            {
                mission = BattleSession.WriteMission(plan, title);
                BattleSession.PrepareSharedBattle(plan);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"The battle's mission not written: {e}");
                RefusePreparation($"The battle could not be prepared ({e.Message}). Auto-resolve it or try again; the log has more.");
                return;
            }
            bool sharedLaunch = BattleSession.SharedBattle;
            var checkpoint = sharedLaunch ? _sim.Recovery.Checkpoint : null;
            bool refused = false;
            void RefuseLaunch()
            {
                if (refused) return;
                refused = true;
                _launching = false;
                if (checkpoint != null && ReferenceEquals(checkpoint, _sim.Recovery.Checkpoint) &&
                    Game.Session.CampaignSession.Active && Game.Session.CampaignSession.Sim == _sim)
                    Game.Session.Saves.ReleaseCheckpoint(checkpoint);
                BattleSession.CancelSharedBattle();
                RefusePreparation("The battle did not start. Reopen deployment to try again or use auto-resolve.");
            }

            try
            {
                _launching = true;
                EndIntelTyping();
                EndCheatsTyping();
                ForgetCareerWindows();
                _peaceShown = 0;
                WindowService.CloseAll();
                if (!sharedLaunch)
                    Game.Session.Saves.BeforeBattle(_sim.Battles.Where(plan.Engagement.Point), _sim.State.Now);
                BattleSession.Launch(plan, mission, RefuseLaunch);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Starting the battle failed: " + e.GetType().Name);
                if (!Game.Session.CampaignSession.Interrupted) RefuseLaunch();
                return;
            }
            if (refused || Game.Session.CampaignSession.Interrupted) return;
            if (BattleSession.SharedBattle) Plugin.Log.LogInfo("Shared battle launch requested by host.");
            // A deck notification cannot invalidate a mission already launched.
            try { _sim.Battles.TellReady(plan); }
            catch (Exception e) { Plugin.Log.LogWarning("Ready aircraft notice failed: " + e.GetType().Name); }
        }

        // (0.26, auto-resolve step 10) The auto-resolve window whose odds are being worked out (null with none).
        private AutoResolveViewModel _odds;
        // ((Rework Q3.3) The odds' full window, the view scrolling itself. (Rework Q3.4) Centred on the whole screen, c2's x = 160 at 1080p: it only
        // opens over the scene, which collapses the left strip.)
        private static readonly WindowLayout OddsLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true };

        // (0.26, auto-resolve step 10: the runs spread over frames, closing / RESOLVE / ticking Fight to the
        // end handled while it's still working) Every frame: the window's odds about AutoResolveOdds.Work.FrameBudgetMs further (8 ms, at least
        // one run). The window closed by any way (Back, RESOLVE, the scene's groups changed, the contact gone) or another auto-resolve window
        // in its place: the work dropped. Each finished estimate's time logged, for the in-game check.
        private void OddsFrame()
        {
            if (_odds == null)
                return;
            if (!ReferenceEquals(WindowService.ModelOf(AutoResolveWindow), _odds))
            {
                _odds.Cancel();
                _odds = null;
                return;
            }
            if (!(_odds.WorkFrame() is AutoResolveOdds.Work done))
                return;
            // (A run that failed: logged once, the window showing the odds as unavailable.)
            if (done.Failed != null)
                Plugin.Log.LogError($"Auto-resolve odds could not be worked out: {done.Failed}");
            else
                Plugin.Log.LogInfo($"Auto-resolve odds{(done.FightToEnd ? " (fight to the end)" : "")}: {(done.WithOthers == null ? 1 : 2)} × {AutoResolve.EstimateRuns} runs "
                                   + $"in {done.Ms:0} ms of work, over frames.");
        }

        // Auto-resolve: the odds first (window over the scene); Resolve settles the battle on the units' ratings
        // and applies it as a fought one (the scene closes, the battle report follows). Only for the contact still waiting
        // (0.22: the window outlived an Avoid).
        private void AutoResolveBattle(BattlePlan plan)
        {
            // ((Rework Q3.4) One full window at a time: not over a report left open behind the contact.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((0.25: the same for carriers) The odds count the carriers' flights ready on deck aboard, changing nothing:
            // CarrierWings.Rating, WeaponExchange; they stand down only once Resolve is confirmed, below.)
            int seed = ContactDefaults.Seed(plan.Engagement);
            // (Unidentified enemies as the enemy's median classes, 0.22: AutoResolve.Assumed; the true plan is resolved.)
            BattlePlan assumed = AutoResolve.Assumed(plan, _sim.State, _sim.Catalog);
            // (0.23) And with the possible others in it, as median classes too.
            BattlePlan others = AutoResolve.WithOthers(plan, _sim.State, _sim.Catalog);
            // (0.25, audit F13) The deployment these odds are for: changed behind the window (it isn't modal), Resolve shows the odds
            // for the deployment as it is now instead of settling the old plan (a group ticked out, an airfield's sortie cut to 0,
            // fought all the same).
            // ((Rework Q3.3) Taken as the window opens and checked by its RESOLVE: AutoResolveViewModel, `again` below.)
            // ((0.26, auto-resolve step 7, rule 5) "Fight to the end", the window's checkbox: the odds again for it, and the battle resolved
            // with it.) ((0.26, auto-resolve step 10: the runs spread over frames, no freeze) The odds, 200 runs each
            // (AutoResolve.EstimateRuns), worked out a few runs a frame (OddsFrame) while the window shows "Working out the odds..."; once each
            // way of the checkbox (AutoResolveViewModel.FightToEnd).
            AutoResolveOdds.Work Start(bool fightToEnd) => new AutoResolveOdds.Work(assumed, others, _sim.Catalog, seed, fightToEnd);
            bool Waiting() => _sim.State.PendingEngagement == plan.Engagement && _scene?.Engagement == plan.Engagement;
            AutoResolveViewModel model = null;
            bool Showing() => _odds == model && ReferenceEquals(WindowService.ModelOf(AutoResolveWindow), model);
            // ((Rework Q3.3) The odds as a full window, centred under the step strip's room, its size
            // from the host at each refresh (AutoResolveViewModel.Sizes); the game's profiles and flags.)
            model = new AutoResolveViewModel(_sim, UI.Strategy.FleetPictures.Game, plan, Start, () => _scene?.DeploymentKey(), () =>
            {
                if (!Showing()) return;
                // ((0.26, auto-resolve step 10: RESOLVE never waits on it) The odds still being worked out are dropped.)
                model.Cancel();
                WindowService.Close(AutoResolveWindow);
                if (!Waiting())
                    return;
                // (A contact settled by its odds is saved too, not only a played one.) An autosave first, as PLAY's: loaded, the contact waits again.
                if (_sim.GuestView || PreparingCheckpoint || _viewer != null) return;
                if (!Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
                {
                    Game.Session.Saves.BeforeBattle(_sim.Battles.Where(plan.Engagement.Point), _sim.State.Now);
                    _sim.Battles.StandDownReady(plan);
                    StartViewer(plan, seed, model.FightToEnd);
                    return;
                }
                ScheduleSharedAuto(plan.Engagement, () =>
                {
                    _sim.Battles.StandDownReady(plan);
                    StartViewer(plan, seed, model.FightToEnd, shared: true);
                });
            }, () =>
            {
                // (0.25, audit F13) The deployment changed behind the window (it isn't modal): the odds for the deployment as it is now.
                if (!Showing()) return;
                WindowService.Close(AutoResolveWindow);
                if (Waiting())
                    _scene.AutoResolveAgain();
            }, () =>
            {
                if (!Showing()) return;
                model.Cancel();
                WindowService.Close(AutoResolveWindow);
            }, () => AutoResolveViewModel.Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight(), UiScale.Factor));
            _odds = model;
            WindowService.Show(AutoResolveWindow, "Battle · the odds", "AutoResolve.xaml", model, OddsLayout);
        }

        // An auto-resolved battle applied to the campaign (its losses, damage, fire, carriers' aircraft, its hours as a played battle's, its
        // report): Battles.Apply, as the Auto-resolve button always did.
        private void ApplyResolved(BattlePlan plan, AutoResolve.Outcome outcome, bool shared = false)
        {
            Plugin.Log.LogInfo($"Auto-resolved after {outcome.Hours:0.0} h: {outcome.Destroyed.Count} units destroyed.");
            try
            {
                // ((Rework E2) As the fast-forward applies its own: Core/Sim/ContactDefaults.)
                if (shared)
                    _sim.Recovery.ApplyAuto(plan.Engagement, () => ContactDefaults.Apply(_sim, plan, outcome));
                else ContactDefaults.Apply(_sim, plan, outcome);
            }
            catch (Exception e)
            {
                // (The contact is over all the same and the player told: Battles.Apply.)
                Plugin.Log.LogError($"Auto-resolved battle not fully applied: {e}");
                if (shared)
                {
                    if (_sim.Recovery.Resolving) _sim.Recovery.Settled(false);
                    Game.Session.GameClock.StartPaused();
                }
                return;
            }
            // Persist the outcome even when the report stays open.
            if (shared) Game.Session.Saves.AfterBattle("shared encounter", _sim.State.Now);
        }

        // ((0.26, battle viewer, 8b) The battle watched: a game window about 80 % of
        // the screen, centred, the campaign dimmed behind it and its clock held (CampaignSim.Held: the contact is still pending until the end,
        // and the report is read before the clock moves on); the battle fought band by band (WeaponExchange.Start, the window's "fight to the
        // end" as it begins), the player's orders between bands; at its end (played out or skipped) applied once (ViewedBattle: ApplyResolved)
        // and its report shown in the same window (EndViewer); CONTINUE, or the window's X, closes it all (CloseViewer).
        private void StartViewer(BattlePlan plan, int seed, bool fightToEnd, bool shared = false)
        {
            CloseViewer();
            var orders = new ViewerOrders { FightToEnd = fightToEnd };
            ExchangeSteps steps = WeaponExchange.Start(plan, _sim.Catalog, seed, orders);
            _viewedPlan = plan;
            // A guest leaving during playback must not cancel the shared result checkpoint.
            _sharedViewer = shared;
            if (shared)
                _viewed = new ViewedBattle(steps, outcome => ApplyResolved(plan, outcome, shared: true));
            else
                _viewed = new ViewedBattle(steps, outcome => ApplyResolved(plan, outcome));
            var viewer = new BattleViewer(steps, plan, _sim.Catalog, destroyed => Scoring.SightOf(_sim.State, plan, destroyed));
            _viewer = new Viewer.BattleViewerViewModel(viewer, EndViewer, CloseViewer, _sim.State.Definition, Strategy.FleetPictures.Game);
            ShowViewer("Battle · auto-resolved");
        }

        // ((0.26, auto-resolve test menu) The test battle watched (the test tab's WATCH, Cheats/ResolveTestsViewModel): the same window, its
        // run the prepared test's (its catalogue, bands and EMCON: PreparedTest.Watch), nothing applied anywhere (ViewedBattle with no
        // apply), its action report made from the test's own outcome (EndViewer: PreparedTest.Report), the seed in the window's title; the
        // test panel closed meanwhile and opened again on its AUTO-RESOLVE tab once the viewer closes. Null once open, else why not.)
        private PreparedTest _viewedTest;
        private bool _reopenTests;

        private string WatchTest(PreparedTest test, int seed)
        {
            if (_launching)
                return "A battle is being launched.";
            if (_scene != null)
                return "A contact's screen is open: finish it first.";
            if (_viewer != null)
                return "A battle is being watched.";
            CloseViewer();
            try
            {
                var (steps, viewer) = test.Watch(seed);
                _viewedTest = test;
                _viewedPlan = test.Plan;
                _viewed = new ViewedBattle(steps, null);
                _viewer = new Viewer.BattleViewerViewModel(viewer, EndViewer, CloseViewer, _sim.State.Definition, Strategy.FleetPictures.Game);
                WindowService.Close(AiTestsWindow);
                _reopenTests = true;
                ShowViewer($"Auto-resolve test: {test.Title} (seed {seed})");
                return null;
            }
            catch (Exception e)
            {
                // (Told, and nothing left half-open: the viewer, the dimming and the clock's hold undone, the panel back.)
                Plugin.Log.LogError($"Auto-resolve test: the viewer could not be opened: {e}");
                CloseViewer();
                _viewedTest = null;
                _viewed = null;
                return $"The test could not be watched ({e.Message}); the log has more.";
            }
        }

        // The viewer's window over the dimmed, held campaign (StartViewer, WatchTest).
        private void ShowViewer(string title)
        {
            _heldBeforeViewer = _sim.Held;
            _sim.Held = true;
            _pauseMenuSeen = PauseMenuNow();
            if (CampaignView.Instance?.Content is Grid root)
            {
                _viewerDim = new Border { Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)) };
                Grid.SetRowSpan(_viewerDim, Math.Max(1, root.RowDefinitions.Count));
                Grid.SetColumnSpan(_viewerDim, Math.Max(1, root.ColumnDefinitions.Count));
                // (Over the map, the bars and the deployment scene, below the window host and the time controls.)
                int at = _sceneView != null && root.Children.Contains(_sceneView) ? root.Children.IndexOf(_sceneView) + 1 : Math.Min(2, root.Children.Count);
                root.Children.Insert(at, _viewerDim);
            }
            var (width, height) = WindowService.HostSize();
            // ((Rework Q3.4) Under the step strip ("the shared frame"), and at any interface scale: a layout's sizes are the content's, the host's divided by
            // the scale.) ((Rework Q3.5, c3) A full window: as large as the screen leaves, 1840 x 930 at most, centred, right under the strip.)
            float scale = (float)UiScale.Factor, top = StepsBottom + 4;
            var (viewWidth, viewHeight) = Viewer.BattleViewerViewModel.Sizes(width, WindowService.ContentMaxHeight(), scale);
            var layout = new WindowLayout
            {
                X = Math.Max(0, (width - (float)viewWidth * scale) / 2), Y = top, Width = (float)viewWidth, Height = (float)viewHeight, MinWidth = Math.Min(900, width / scale),
                MinHeight = Math.Min(600, (height - top - 8) / scale), NoScroll = true,
            };
            WindowService.Show(ViewerWindow, title, "BattleViewer.xaml", _viewer, layout);
            FrameworkElement view = WindowService.ViewOf(ViewerWindow);
            if (view?.FindName("Plot") is Canvas plot)
                _viewerPlot = new Viewer.ViewerPlot(plot, _viewer);
            // ((0.26, battle viewer redesign) A card added scrolls the feed to it only if the player hadn't scrolled up
            // (the view at its end, as laid out before the new card).)
            if (view?.FindName("LogScroll") is ScrollViewer scroll)
                _viewer.LogChanged += () =>
                {
                    if (scroll.VerticalOffset >= scroll.ScrollableHeight - 8)
                        scroll.ScrollToEnd();
                };
            try
            {
                _viewerSounds = new Viewer.ViewerSounds();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle viewer: no sounds ({e.Message}).");
            }
        }

        // The game's pause menu (Esc) if it is the menu system's window now.
        private static object PauseMenuNow() =>
            Singleton<MenuSystemViewModel>.InstanceExists() && Singleton<MenuSystemViewModel>.Instance.CurrentWindow is PauseMenuView menu ? menu : null;

        // Every frame while watched: paused by itself when the game's pause menu opens (and stays paused after), the clock on,
        // the sounds, the plot.
        // (A frame's time at most MaxViewerStep: after a hitch (a save, a long frame) the battle doesn't jump a band.)
        private const float MaxViewerStep = 0.1f;

        private void ViewerFrame(float seconds)
        {
            if (_viewer == null)
                return;
            try
            {
                object menu = PauseMenuNow();
                if (menu != null && !ReferenceEquals(menu, _pauseMenuSeen) || !Game.Session.SharedCampaign.PanelKeys && UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.Escape))
                    _viewer.Pause();
                _pauseMenuSeen = menu;
                seconds = Math.Max(0, Math.Min(MaxViewerStep, seconds));
                _viewer.Viewer.Tick(seconds);
                if (_viewer.Viewer.Ended && !_viewer.EndTold)
                    _viewer.Refresh();
                _viewerSounds?.Play(_viewer.Viewer.DrainCues());
                _viewerPlot?.Draw(seconds);
            }
            catch (Exception e)
            {
                // (Once, not every frame: the viewer ends (the battle fought to its end and applied if it can be,
                // CloseViewer), the player told.)
                Plugin.Log.LogError($"Battle viewer failed, closed: {e}");
                Game.Session.GameAlerts.Raise("The battle viewer failed and was closed; the battle was settled at once if it could be (the log has more).");
                CloseViewer();
            }
        }

        // The battle over: applied (once), its report in the window's ACTION REPORT tab, marked seen (the map's report window doesn't
        // show it again); CONTINUE on it closes the viewer. ((0.26, battle viewer redesign, 10c 6: "no jump to the report") The tab is
        // offered, not chosen: the battle stays on screen with its "Battle over" bar, the report when the player asks for it.)
        private void EndViewer()
        {
            if (_viewed == null)
                return;
            AutoResolve.Outcome outcome = _viewed.End();
            if (_sharedViewer && !_sim.Recovery.MayShowResult)
            {
                // ViewedBattle already consumed the one application. A report
                // created before a later fault is not an authoritative result.
                CloseViewer();
                return;
            }
            // ((0.26, auto-resolve test menu) A test's report from its own outcome, kept nowhere; a campaign battle's the one Apply kept.)
            BattleReport report = _viewedTest != null ? TestReport(outcome) : _sim.State.Reports.LastOrDefault(r => r.EngagementId == _viewedPlan.Engagement.Id && r.AutoResolved);
            if (report != null && _viewedTest == null)
            {
                _automaticReport = report.EngagementId;
                Game.Session.SharedCampaign.HostLink?.Papers.Reports.Add(report.EngagementId);
            }
            FrameworkElement host = WindowService.ViewOf(ViewerWindow)?.FindName("ReportHost") as FrameworkElement;
            if (report != null && host is ContentControl content)
            {
                FrameworkElement view = XamlLoader.Load("BattleReport.xaml");
                // ((Rework Q3.2) The report filling the viewer's report tab (no size of its own, no scroll round it: each of its tabs scrolls); the
                // reports waiting counted once (the viewer holds the clock: none comes while it is open), none for a test.)
                bool test = _viewedTest != null;
                view.DataContext = new BattleReportViewModel(_sim, Strategy.FleetPictures.Game, Report.PaperPictures.Game, report,
                                                             () => test ? 0 : BattleReportViewModel.Unseen(_sim.State), CloseViewer);
                content.Content = view;
                report.Seen = true;
            }
            else if (host is ContentControl none)
            {
                var panel = new StackPanel { Margin = new Thickness(20) };
                panel.Children.Add(new TextBlock
                {
                    Text = _viewedTest != null ? "The test battle is over; its report could not be made (the log has why)." : "The battle ended without an available report. Check the campaign history.",
                    FontSize = 14, TextWrapping = TextWrapping.Wrap,
                });
                panel.Children.Add(new Button { Content = "CONTINUE", Width = 200, Height = 34, Margin = new Thickness(0, 14, 0, 0), Command = _viewer.ContinueCommand, Focusable = false });
                none.Content = panel;
            }
            _viewer.ReportReady(report);
        }

        // ((0.26, auto-resolve test menu) A watched test's action report (PreparedTest.Report), null when it can't be made (logged).)
        private BattleReport TestReport(AutoResolve.Outcome outcome)
        {
            try
            {
                return _viewedTest.Report(outcome);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Auto-resolve test: its report could not be made: {e}");
                return null;
            }
        }

        // Closed (CONTINUE, or the window's X): applied if it wasn't yet (skipped to its end), the window and the dimming gone, the clock's
        // hold as it was. ((0.26, auto-resolve test menu) A test's: nothing applied; the test panel back on its AUTO-RESOLVE tab.)
        private void CloseViewer()
        {
            if (_viewer == null)
                return;
            try
            {
                if (_viewed != null && !_viewed.Applied)
                {
                    _viewer.Viewer.Skip();
                    _viewed.End();
                }
            }
            catch (Exception e)
            {
                // (Not applied: the contact stays pending, its screen comes back to play it or resolve it again.)
                if (_sharedViewer && _sim.Recovery.Resolving) _sim.Recovery.Settled(false);
                Plugin.Log.LogError($"Battle viewer: the battle could not be settled: {e}");
            }
            finally
            {
                _viewer = null;
                _viewerPlot = null;
                _viewed = null;
                _viewerSounds?.Dispose();
                _viewerSounds = null;
                WindowService.Close(ViewerWindow);
                if (_viewerDim != null && CampaignView.Instance?.Content is Grid root)
                    root.Children.Remove(_viewerDim);
                _viewerDim = null;
                _sim.Held = _heldBeforeViewer;
                _viewedTest = null;
                // ((Audit M18) The contact's screen kept under the viewer goes with it, in the same frame (not lit up for a moment until the
                // next tick's ShowContact), once its contact is settled; one still waiting stays, to be played or resolved again.)
                if (_scene != null && !_scene.StillPending)
                    CloseScene();
                if (_sharedViewer && !_sim.Recovery.Failed) Game.Session.SharedCampaign.AwaitGuest();
                _sharedViewer = false;
                _viewedPlan = null;
                if (_reopenTests)
                {
                    _reopenTests = false;
                    OpenAiTests(resolveTab: true);
                }
            }
        }

        // Something went wrong (0.22: CampaignDriver, the simulation failing; CampaignSession, part of the map not coming up):
        // a panel saying what, centred, with the way back to the last autosave.
        private const string ErrorWindow = "error";

        private Grid _saveBlocked;

        internal void BlockUnsavedResult(bool block)
        {
            if (block && _saveBlocked == null && CampaignView.Instance?.Content is Grid root && root.IsEnabled)
            {
                _saveBlocked = root;
                root.IsEnabled = false;
            }
            else if (!block && _saveBlocked != null)
            {
                _saveBlocked.IsEnabled = true;
                _saveBlocked = null;
            }
        }

        internal void BlockFailedSettlement()
        {
            if (CampaignView.Instance?.Content is Grid root) root.IsEnabled = false;
            WindowService.CloseAll();
        }

        public void ShowError(string title, string text)
        {
            SaveEntry autosave = null;
            try
            {
                autosave = Game.Session.Saves.LatestAutosave(Game.Session.CampaignSession.Definition);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Autosaves not listed: {e.Message}");
            }
            string when = autosave == null ? null : $"{autosave.Header.Name} ({TimeText.Dated(autosave.Header.CampaignTime)})";
            WindowService.Show(ErrorWindow, "Campaign error", "CampaignError.xaml",
                new Ending.CampaignErrorViewModel(title, text, when, () => Game.Session.Saves.Load(autosave, Game.Session.CampaignSession.Definition),
                    () => WindowService.Close(ErrorWindow)), WindowLayout.Centered);
        }

        // (0.25, Battle AI overhaul, package G) The Battle AI tests (Options, "Developer: Battle AI test battles"): their list, centred.
        // ((0.26, auto-resolve test menu) With its second tab, AUTO-RESOLVE (Cheats/ResolveTestsViewModel), `resolveTab` shown first.)
        private void OpenAiTests() => OpenAiTests(resolveTab: false);

        private void OpenAiTests(bool resolveTab)
        {
            WindowService.Close(AiTestsWindow);
            var autoResolve = new Cheats.ResolveTestsViewModel(_sim, YearCatalog, WatchTest, RunTest);
            WindowService.Show(AiTestsWindow, "Test battles", "AiTests.xaml",
                new Cheats.AiTestsViewModel(_sim, RunAiTest, () => WindowService.Close(AiTestsWindow), autoResolve, resolveTab), WindowLayout.Centered);
        }

        // ((0.26, auto-resolve test menu: benchmarks on the game's own data for each year (new UnitCatalog(year), no
        // campaign changes), exactly like the scoreboard) The game's unit data for a year, made once each (the scoreboard's snapshot is this
        // catalogue's: tools/UnitSnapshot builds it the same way).
        private readonly System.Collections.Generic.Dictionary<int, IUnitCatalog> _yearCatalogs = new System.Collections.Generic.Dictionary<int, IUnitCatalog>();

        private IUnitCatalog YearCatalog(int year)
        {
            if (!_yearCatalogs.TryGetValue(year, out IUnitCatalog catalog))
                _yearCatalogs[year] = catalog = new Game.Units.UnitCatalog(year);
            return catalog;
        }

        // ((0.26, auto-resolve test menu: "Run 1,000 times" over frames, "Running N/1000" and Cancel) A test's 1,000 runs in their
        // statistics window (Cheats/ResolveTestStatsViewModel), stepped every frame (TestRunFrame) while it is open; another run replaces it.)
        private const string ResolveStatsWindow = "resolveTestStats";
        private Cheats.ResolveTestStatsViewModel _testRun;

        private string RunTest(PreparedTest test)
        {
            _testRun?.Cancel();
            Cheats.ResolveTestStatsViewModel model = null;
            model = new Cheats.ResolveTestStatsViewModel(new TestRunWork(test), () => WindowService.Close(ResolveStatsWindow));
            _testRun = model;
            WindowService.Close(ResolveStatsWindow);
            WindowService.Show(ResolveStatsWindow, "Auto-resolve test: 1,000 runs", "ResolveTestStats.xaml", model, WindowLayout.Centered);
            return null;
        }

        // Every frame: the runs about TestRunWork.FrameBudgetMs further; the window closed (by any way) or replaced, the work dropped. Each
        // finished work's time logged, a failure with why.
        private void TestRunFrame()
        {
            if (_testRun == null)
                return;
            if (!ReferenceEquals(WindowService.ModelOf(ResolveStatsWindow), _testRun))
            {
                _testRun.Cancel();
                _testRun = null;
                return;
            }
            if (!(_testRun.Frame() is TestRunWork done))
                return;
            if (done.Failed != null)
                Plugin.Log.LogError($"Auto-resolve test {done.Test.Entry.Id}: a run failed: {done.Failed}");
            else if (!done.Cancelled)
                Plugin.Log.LogInfo($"Auto-resolve test {done.Test.Entry.Id}: {done.Total} runs in {done.Ms:0} ms of work, over frames; {done.Stats?.Summary}");
            _testRun = null;
        }

        // A test battle built on a copy of the campaign and launched (Game/Battle/AiTestBattles), as PLAY BATTLE launches one: null once
        // under way, else why not (the list says it; nothing closed when it couldn't be built).
        private string RunAiTest(TestScenario scenario, bool night)
        {
            if (_launching)
                return "A battle is being launched.";
            if (_scene != null)
                return "A contact's screen is open: finish it first.";
            var (battle, why) = AiTestBattles.Prepare(scenario, night);
            if (why != null)
                return why;
            GeoPoint? returnTo = null;
            try
            {
                GeoPosition at = Singleton<CampaignViewModel>.Instance.Map.Map.Center;
                returnTo = GameGeo.FromGame(at._latitude, at._longitude);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Battle AI test: the map's centre not kept ({e.Message}).");
            }
            _launching = true;
            EndCheatsTyping();
            ForgetCareerWindows();
            _peaceShown = 0;
            WindowService.CloseAll();
            string failed = AiTestBattles.Launch(battle, returnTo);
            if (failed != null)
            {
                _launching = false;
                Game.Session.GameAlerts.Raise(failed);
            }
            return failed;
        }

        // A Battle AI test's report, once back on the map after it (AiTestBattles.TakeReport).
        private void ShowAiTestReport()
        {
            if (_scene != null || WindowService.IsOpen(AiTestReportWindow))
                return;
            if (!(AiTestBattles.TakeReport(_sim.State.Definition.Id) is Core.BattleAI.AiTestReport report))
                return;
            WindowService.Show(AiTestReportWindow, "Battle AI test report", "AiTestReport.xaml",
                new Cheats.AiTestReportViewModel(report, () => WindowService.Close(AiTestReportWindow)), WindowLayout.Centered);
        }

        // ((Rework M1f-3b) The Options window, centred, or closed if open. Its interface-scale slider applies the size as it is let go
        // (its mouse up), never while it is dragged: the window would rescale under the mouse.)
        // ((Rework M1g-3b) Titled "Options" again, in the game's Options look; its Back closes it. Beside its page the campaign
        // map shows through: the window's body (the game's template asks for Brush.Window.Background) made see-through in the window's own
        // resources, the view given the game's grey back for its page; the theme's keys it lacks with the game's values (GameTheme).)
        private const string OptionsWindow = "options";

        // ((Rework O6: one full game window with four tabs) The INTELLIGENCE window,
        // centred under the top bar, sized to the host by its view (IntelWindowViewModel.ViewWidth/ViewHeight: at most 1824 x 900 in
        // the content's units), or closed if open. Its model is kept (StrategyViewModel.Intel): reopened on the tab and selection it was left on.
        private const string IntelWindow = "intel";
        private static readonly WindowLayout IntelLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true };

        // ((Rework P7, package U: clicking it opens Fronts on its row) An enemy beachhead's marker clicked.)
        private void OpenFrontsRow(string key)
        {
            _strategy.FrontsOpen = true;
            _strategy.Fronts.SelectRow(key);
        }

        // ((Front AI FA7) An enemy land plan's arrow clicked: the INTELLIGENCE window, its report picked in REPORTS.)
        private void OpenIntelReport(int id)
        {
            if (!WindowService.IsOpen(IntelWindow))
                ToggleIntel();
            if (WindowService.IsOpen(IntelWindow))
                _strategy.Intel.OpenReport(id);
        }

        // ((Front AI FA7, Show on map) A report's arrow lit on the map; Land plans off, turned on, or there would be nothing to show.)
        private void PickLandPlan(string key)
        {
            Game.Session.ModOptions options = Game.Session.ModOptions.Current;
            if (!options.ShowLandPlans)
            {
                options.ShowLandPlans = true;
                options.Save();
                foreach (IntelToggle toggle in _strategy.Drawing.IntelToggles)
                    toggle.Update();
            }
            _frontLayer.PickPlan(key);
        }

        private void ToggleIntel()
        {
            if (WindowService.IsOpen(IntelWindow))
            {
                WindowService.Close(IntelWindow);
                return;
            }
            // ((Rework Q3.2) Not over an open battle report (its button's setter asks too; a hotkey, if any, comes here).)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Tutorial lessons, the lock in the UI) "panel.intel" (its button's setter asks too; a land plan's arrow comes here).)
            if (LessonRefuses(LessonGates.Intel))
                return;
            _strategy.Intel.Opened();
            // (And the other way round: the Options put away for it.)
            WindowService.Close(OptionsWindow);
            // ((Rework Q1.0) And a strip panel's window: one full window at a time. (Rework Q2.1) The BASE window too.)
            if (_strategy.StripWindow != null)
                _strategy.SetPanel(null);
            CloseBase();
            // ((The larger Service Record) And the Service Record, a full window too.)
            if (WindowService.IsOpen(CareerWindow))
                CloseCareer();
            WindowService.Show(IntelWindow, "Intelligence", "IntelWindow.xaml", _strategy.Intel, IntelLayout);
            GameTheme.Fallbacks(WindowService.ViewOf(IntelWindow), "INTELLIGENCE");
            // ((Audit M19) Its Find box keeps the keyboard from the game's hotkeys while it has it, as the Save window's name box does; the
            // hotkeys come back however the window goes (Tick: EndIntelTyping). Handlers once a view: it is made again at each open.)
            if (WindowService.ViewOf(IntelWindow) is FrameworkElement view && view != _intelView)
            {
                _intelView = view;
                view.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_intelBox = args.NewFocus);
                };
                view.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndIntelTyping();
                };
            }
        }

        private UIElement _intelBox;
        private FrameworkElement _intelView;

        // The hotkeys given back, only when the Find box is the one holding them.
        private void EndIntelTyping()
        {
            if (_intelBox != null && Singleton<InputHandler>.Instance.typingElement == _intelBox)
                Typing(null);
            _intelBox = null;
        }

        // ((Rework Q1.0: the strip panels full windows like INTEL) Messages, Admiralty, Victory, Fronts, Logistics,
        // Shipyard and Economy each a full game window, centred under the top bar beside the left strip (its band kept clear: CenterLeftGap), sized
        // to the host by its view (StripWindowViewModel: INTEL's sizes, at most 1824 x 900 in the content's units); one at a time, under one key: opening one
        // closes the one before, the Options and INTEL (and they it: ToggleOptions, ToggleIntel). Its X lets its panel go (StrategyViewModel
        // .Refresh, StripShown); a Show in it puts it away (StrategyViewModel.PutAway). The Fleet stays docked beside the strip, the Guide too.
        // ((No two full windows stacked) Every screen a strip window opens puts it away first: a base's screen (OpenBase), an order's
        // briefing (OpenBriefing), a message's target (ShowMessage), the SITREP (ReadSitrep), a battle report from Victory (OpenReport); only the
        // game's unit reference, a small window of its own, opens over the Shipyard's.)
        private const string StripWindow = "strip";
        private static readonly WindowLayout StripLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true, CenterLeftGap = (float)Core.Sim.TopBarView.StripWidth };
        private UI.Strategy.StripWindowViewModel _stripShown;

        // The strip window as the panel wants it: nothing done when it already is (opening or closing a window rebuilds no other panel).
        private void SyncStripWindow()
        {
            UI.Strategy.StripWindowViewModel wanted = _strategy.StripWindow;
            if (wanted == _stripShown && (wanted == null || WindowService.IsOpen(StripWindow)))
                return;
            // (The organigram's mouse let go with the Admiralty's view.)
            _organigramPan?.Detach();
            _organigramPan = null;
            WindowService.Close(StripWindow);
            _stripShown = null;
            if (wanted == null)
                return;
            WindowService.Close(OptionsWindow);
            WindowService.Close(IntelWindow);
            // ((The larger Service Record) A full window too: put away for a strip panel's.)
            if (WindowService.IsOpen(CareerWindow))
                CloseCareer();
            WindowService.Show(StripWindow, wanted.Title, wanted.View, wanted, StripLayout);
            _stripShown = wanted;
            FrameworkElement view = WindowService.ViewOf(StripWindow);
            if (view == null)
                return;
            GameTheme.Fallbacks(view, wanted.Title);
            // ((Custom weapons) The wheel over a weapons editor row's number steps it (the Shipyard's editor).)
            StoresWheel.Attach(view);
            // ((Rework F5) The Admiralty organigram's click and drag, and the width it fits, on its window's view.)
            if (view.FindName("OrgViewport") is Canvas orgViewport && view.FindName("OrgContent") is FrameworkElement orgContent
                && view.FindName("OrgGhost") is FrameworkElement orgGhost && view.FindName("OrgScroll") is FrameworkElement orgScroll)
                _organigramPan = new UI.Strategy.OrganigramPan(orgViewport, orgContent, orgGhost, orgScroll, _strategy.Admiralty);
            else if (wanted.Body == _strategy.Admiralty)
                Plugin.Log.LogWarning("Admiralty organigram: its viewport not found; no click or drag.");
        }

        private void ToggleOptions()
        {
            if (WindowService.IsOpen(OptionsWindow))
            {
                WindowService.Close(OptionsWindow);
                return;
            }
            // ((Rework Q3.2) Not over an open battle report.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Tutorial lessons) Never locked by the lessons: Lessons.NeverLocked.)
            // ((Rework Q1.0) A strip panel's window put away for it: one full window at a time. (Rework Q2.1) The BASE window too.)
            if (_strategy.StripWindow != null)
                _strategy.SetPanel(null);
            CloseBase();
            _strategy.Options.Close = () => WindowService.Close(OptionsWindow);
            // ((Rework O6) Opening Options puts the INTEL window away: no two full windows stacked.)
            WindowService.Close(IntelWindow);
            // ((The larger Service Record) Nor the Service Record under it.)
            if (WindowService.IsOpen(CareerWindow))
                CloseCareer();
            WindowService.Show(OptionsWindow, "Options", "StandingOrders.xaml", _strategy.Options, WindowLayout.CenteredBare);
            FrameworkElement view = WindowService.ViewOf(OptionsWindow);
            if (view != null)
            {
                GameTheme.Fallbacks(view, "Options");
                view.Resources["Brush.Window.Background"] = GameTheme.Of("Brush.Window.Background");
            }
            if (view?.FindName("ScaleSlider") is UIElement slider)
                slider.PreviewMouseLeftButtonUp += (sender, args) => _strategy.Options.ApplyPending();
            else
                Plugin.Log.LogWarning("Options: the scale slider not found; its Apply button sets the size.");
        }

        // The developer's test menu (F7, a Debug build's developer tools): opens centred, or closes if open.
        public void ToggleCheats()
        {
            if (WindowService.IsOpen(CheatsWindow))
            {
                CloseCheats();
                return;
            }
            // ((Rework M1f-3b) "Exercise control": the rows marked with the target act on the group or base picked on the map.)
            WindowService.Show(CheatsWindow, "Exercise control", "Cheats.xaml", new Cheats.CheatsViewModel(_sim, CloseCheats,
                () => _inspectEnemyBases = !_inspectEnemyBases, () =>
                {
                    // ((Rework F5) The Commanders group's "selected unit": the group or base picked on the map.)
                    object selection = Singleton<CampaignViewModel>.Instance.SelectedGroup;
                    BaseDefinition b = selection is CampaignCity city ? _sim.State.Definition.bases.FirstOrDefault(x => x.name == city.Name) : null;
                    return (_mirror.MoverOf(selection), b);
                }, () => _inspectEnemyBases), WindowLayout.Centered);
            // (Its search box keeps the keyboard from the game's hotkeys while it has it, as the Save window's name box does; ((M1f-3b)
            // and the hotkeys come back however the window goes: closed, its X, a battle launched, the screen taken down: EndCheatsTyping.)
            if (WindowService.ViewOf(CheatsWindow) is FrameworkElement view)
            {
                // ((Rework M1g-3b, view 8) In the game's theme (the keys it lacks with the game's values), the game's window titled "Exercise
                // control" with "F7 · developer tools · nothing here is part of the game" beside it in its title strip.)
                GameTheme.Fallbacks(view, "Exercise control");
                if (WindowService.WindowOf(CheatsWindow) is SeapowerUI.Window window)
                {
                    var title = new StackPanel { Orientation = Orientation.Horizontal };
                    title.Children.Add(new TextBlock { Text = "Exercise control", FontSize = 14, Foreground = GameTheme.Of("Brush.Foreground.Highlight"), VerticalAlignment = VerticalAlignment.Center });
                    title.Children.Add(new TextBlock
                    {
                        Text = ExerciseTitleLine, FontSize = 12, Foreground = GameTheme.Of("Brush.Foreground.Normal"), Margin = new Thickness(14, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    window.Header = title;
                }
                view.GotKeyboardFocus += (sender, args) =>
                {
                    if (args.NewFocus is TextBox)
                        Typing(_cheatsBox = args.NewFocus);
                };
                view.LostKeyboardFocus += (sender, args) =>
                {
                    if (args.OldFocus is TextBox)
                        EndCheatsTyping();
                };
            }
        }

        private UIElement _cheatsBox;
        private const string ExerciseTitleLine = "F7 · developer tools · nothing here is part of the game";

        private void CloseCheats()
        {
            WindowService.Close(CheatsWindow);
            EndCheatsTyping();
        }

        // The hotkeys given back, only when the search box is the one holding them.
        private void EndCheatsTyping()
        {
            if (_cheatsBox != null && Singleton<InputHandler>.Instance.typingElement == _cheatsBox)
                Typing(null);
            _cheatsBox = null;
        }

        internal void InvalidateSharedOrders(bool keepMission = false)
        {
            if (!keepMission)
            {
                Mission.MissionPanelViewModel.Forget();
                WindowService.Close(MissionWindow);
            }
            WindowService.Close(FormationWindow);
            WindowService.Close(DetailsWindow);
            if (AirOpsPanel != null) WindowService.Close(PanelWindow);
        }

        internal bool GuestPromptsReady { get; private set; }

        public void Tick()
        {
            GuestPromptsReady = false;
            if (BattleSession.Active)
                return;
            // ((Globe map, package 5) The globe's heartbeat (one frame rendered), and whether the Guide covers it (UI/Map/GlobeIdle).)
            GlobeIdle.Tick(_strategy.GuideOpen);
            // ((1.0.5; a player's log) Game code the mod calls and this game lacks, first seen on the map (a group's symbol, the
            // globe: GameMismatch, read from the mod's own log): the player is told once that this version of the game is not supported.
            if (GameMismatch.Untold)
            {
                GameMismatch.Told = true;
                TickPart("Game not supported", _mismatchTold);
            }
            // The formation manager closed with its X: the player doesn't want it.
            if (_forcesShown && !WindowService.IsOpen(ForcesWindow))
            {
                ForcesWanted = false;
                _forcesShown = false;
            }
            // (Rework C2) The weather panel closed with its X: not wanted, its overlay off the map.
            if (_weatherShown && !WindowService.IsOpen(WeatherWindow))
            {
                WeatherWanted = false;
                _weatherShown = false;
            }
            _weatherLayer.Shown = _weatherShown && _scene == null && WindowService.IsOpen(WeatherWindow);
            if (_weatherSwitch != WeatherWanted)
            {
                _weatherSwitch = WeatherWanted;
                foreach (IntelToggle toggle in _strategy.Drawing.LayerToggles)
                    toggle.Update();
            }
            // The save window closed with its X while its name box had the keyboard.
            if (_savesBox != null && !WindowService.IsOpen(SavesWindow))
                TickPart("Saves window", EndSavesTyping);
            // ((M1f-3b) The same for F7's search box.)
            if (_cheatsBox != null && !WindowService.IsOpen(CheatsWindow))
                TickPart("Exercise control", EndCheatsTyping);
            // ((Audit M19) And for INTELLIGENCE's Find box.)
            if (_intelBox != null && !WindowService.IsOpen(IntelWindow))
                TickPart("Intelligence window", EndIntelTyping);

            // (0.25, the outcome paper) Each step on its own (TickPart): one failing every tick (a contact's screen, a report) no longer
            // stops those after it, the outcome paper among them, whose unread paper holds the clock.
            // ((0.26, battle viewer) Its window closed with its X: applied (skipped to its end) and closed.)
            if (Game.Session.SharedCampaign.Multiplayer)
                TickPart("Shared Admiralty answers", SharedOfferUpdates);
            if (!_sim.GuestView && _viewer != null && !WindowService.IsOpen(ViewerWindow))
                TickPart("Battle viewer closed", CloseViewer);
            // ((Rework E2) While a fast-forward runs nothing comes up over its banner (contacts, reports, papers, briefings): what
            // stopped it comes up once it has, as it would have; its banner's clock moves on.)
            if (Game.Session.FastForwarding.Active)
                TickPart("Fast-forward banner", () => _fastBanner?.Refresh());
            else if (_sim.GuestView)
            {
                if (_guideBox != null) TickPart("Guide keyboard", GuideClock);
                GuestPromptsReady = TickPart("Shared campaign prompts", GuestPrompts);
            }
            else
            {
                TickPart("Opening", ShowOpening);
                TickPart("Guide clock", GuideClock);
                TickPart("Contact", ShowContact);
                TickPart("Merge", ShowMerge);
                TickPart("Split", CheckSplit);
                TickPart("Report", ShowReport);
                TickPart("AI test report", ShowAiTestReport);
                TickPart("Victory", ShowVictory);
                PeaceTick();
                OutcomeTick();
                // ((Rework M1e) The award citations, after the Admiralty's papers.)
                AwardTick();
                // ((Rework M1b) HQ's career papers, after the citations.)
                CareerPaperTick();
                TickPart("Career windows", CareerWindowsTick);
                TickPart("Briefing", ShowBriefing);
                // ((Tutorial lessons)The lessons' ticks, notes, card and marks: CampaignUI.Lessons.)
                TickPart("Lessons", LessonsTick);
            }
            _convoys.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowConvoys;
            _convoys.Refresh();
            _salvos.Hidden = _scene != null;
            _salvos.Refresh();
            _datums.Hidden = _scene != null;
            // ((Rework O6) The flyout's INTEL toggles: datums and cones, ESM, report areas (each its own kinds).)
            Game.Session.ModOptions intelOptions = Game.Session.ModOptions.Current;
            _datums.ShowDatums = intelOptions.ShowDatums;
            _datums.ShowEsm = intelOptions.ShowEsm;
            _datums.ShowAreas = intelOptions.ShowReportAreas;
            _datums.Refresh();
            // ((Rework O4) The satellites' passes: one number compared a tick, redrawn when the pass list changes.)
            long satellitePerf = MapPerf.Start();
            _satellites.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowSatellites;
            _satellites.Refresh();
            MapPerf.Add("tick satellite passes", satellitePerf);
            // ((Rework O3) The contacts' dead-reckoning arrows: two numbers compared a tick, redrawn at a sweep or a 5-minute edge.)
            long reckonPerf = MapPerf.Start();
            _reckon.Hidden = _scene != null || !intelOptions.ShowReckoning;
            _reckon.Refresh();
            MapPerf.Add("tick reckoning arrows", reckonPerf);
            // ((Rework N1) Always shown (no toggle), but under the deployment scene.)
            _laneLayer.Hidden = _scene != null || MapPerf.HideLanes;
            long perf = MapPerf.Start();
            _laneLayer.Refresh();
            _airwayLayer.Hidden = _scene != null;
            _airwayLayer.Refresh();
            // ((Packages 3 and 4) The fleets' wash draped on the globe (GlobeDrape), the sector and fleet names on it, the border
            // lines by the game's renderer (GlobeLines' sectors group). Only the deployment scene hides the layer.)
            _sectorLayer.Hidden = _scene != null;
            _sectorLayer.Refresh();
            MapPerf.Add("tick lanes", perf);
            // ((Rework F5) The commanders' markers, under the deployment scene hidden.)
            perf = MapPerf.Start();
            _commandMarkers.Hidden = _scene != null;
            TickPart("Commander markers", _commandMarkers.Refresh);
            MapPerf.Add("tick commander markers", perf);
            // ((Rework H4) The land fronts, under the deployment scene hidden as the lanes.)
            perf = MapPerf.Start();
            _frontLayer.Hidden = _scene != null || Game.Session.CampaignSession.GuestDisplay && _sim.GuestCounters == null;
            TickPart("Land fronts", _frontLayer.Refresh);
            // ((Rework I1c) The corps card open: its counter ringed and its cells ticked; none open, none.)
            var corpsCard = WindowService.ModelOf(CorpsWindow) as UI.Corps.CorpsCardViewModel;
            TickPart("Corps card on the map", () => _frontLayer.Select(corpsCard?.CorpsId, corpsCard?.FrontId, corpsCard?.Cells));
            MapPerf.Add("tick fronts", perf);
            // (The order in a briefing drawn stronger only while the briefing is open.)
            if (!WindowService.IsOpen(BriefingWindow))
                _admiraltyLayer.Highlight(null, null);
            _admiraltyLayer.Hidden = _scene != null;
            _admiraltyLayer.AreasOn = Game.Session.ModOptions.Current.ShowOrderAreas;
            _admiraltyLayer.Refresh();
            // ((Rework G9-7) Other commands' rings and their switch: at every post since 1.0.5 (Admiralty.SeesOtherOperations), before that from the fleet post up.)
            _otherCommands.Hidden = _scene != null;
            _otherCommands.On = Game.Session.ModOptions.Current.ShowOtherCommands;
            TickPart("Other commands' operations", _otherCommands.Refresh);
            _groupHelpLine.Hidden = _scene != null;
            TickPart("The line of the group following him", _groupHelpLine.Refresh);
            _enemyBeaches.Hidden = _scene != null;
            TickPart("The enemy's beachheads", _enemyBeaches.Refresh);
            _ourBeaches.Hidden = _scene != null;
            TickPart("Our beachheads", _ourBeaches.Refresh);
            if (_strategy.Drawing.LayerToggles.Find(t => t.Name == IntelLayers.OtherCommands) is IntelToggle otherCommandsSwitch)
                otherCommandsSwitch.Visibility = _sim.Admiralty.SeesOtherOperations ? Visibility.Visible : Visibility.Collapsed;
            // ((Globe map) The Day and night switch only with a globe: the black map of a globe that could not be made has no night.)
            if (_strategy.Drawing.LayerToggles.Find(t => t.Name == IntelLayers.DayNight) is IntelToggle dayNightSwitch)
                dayNightSwitch.Visibility = GlobeMap.Black ? Visibility.Collapsed : Visibility.Visible;
            // ((Globe map, package 2, day and night: the game's own version) The game's day and night: the sun from the
            // campaign's clock, worked out only when it moved (GlobeSun).)
            GlobeSun.Update(_sim.State.Now);
            // ((Globe map, package 2) Draped on the globe (GlobeDrape).)
            _fog.Hidden = _scene != null || !Game.Session.ModOptions.Current.ShowFog;
            perf = MapPerf.Start();
            _fog.Refresh();
            MapPerf.Add("tick fog", perf);
            perf = MapPerf.Start();
            _baseLayer.Refresh();
            SyncBaseSides();
            MapPerf.Add("tick bases", perf);
            perf = MapPerf.Start();
            // ((Rework M1f-3) The game's own UI scale may have moved: the mod's screens follow.)
            UiScale.Update();
            _topBar.Refresh();
            TopBarSized();
            MapPerf.Add("tick top bar", perf);
            perf = MapPerf.Start();
            _strategy.Refresh();
            MapPerf.Add("tick strategy bar", perf);
            // ((Rework Q2.1) The BASE window closed by its X (or another full window shown under its key): the base screen let go.)
            if (_baseScreen != null && WindowService.ModelOf(StripWindow) != _baseWindow)
                CloseBase();
            // (Its ships in one column or two by the window's width, as the window is sized now.)
            if (_baseScreen != null && _baseWindow != null)
                _baseScreen.ViewWidth = _baseWindow.ViewWidth;
            _baseScreen?.Refresh();
            // A base that changes hands takes its screens with it (0.22: they stayed open on the enemy's base, its stocks shown
            // and its forces given orders).
            if (_baseScreen != null && !_sim.State.IsPlayerSide(_sim.State.OwnerOf(_baseScreen.Base.id)))
                CloseBase();
            if (_panelBase != null && WindowService.IsOpen(PanelWindow) && !_sim.State.IsPlayerSide(_sim.State.OwnerOf(_panelBase.id)))
                SetPanelOpen(null, false);
            // A carrier sunk, merged away or with no carrier left in her group takes her air ops with her.
            if (DeckPanel is AirOpsViewModel deck && deck.Gone)
                SetPanelOpen(null, false);
            // ((Rework Q2.2) AIR OPS' title follows a carrier switch; its height the screen's room at the interface scale.)
            if (AirOpsPanel is AirOpsViewModel airOps)
            {
                if (WindowService.WindowOf(PanelWindow) is Window airOpsWindow && !Equals(airOpsWindow.Header, airOps.Title) && airOps.Title.Length > 0)
                    airOpsWindow.Header = airOps.Title;
                airOps.ViewHeight = WindowService.ContentMaxHeight();
            }
            // Formations edited while deploying move the escorts on the map. ((Audit M18) Not once the contact is settled: the screen kept
            // under the viewer's end has nothing more to place.)
            if (_scene == null || _scene.StillPending)
                _sceneLayer?.Refresh();
            WindowService.Tick();
            UpdateSteps();
            // A task force sunk or merged away, (or a flight landed or lost,) takes its panels with it.
            if (!DetailsPanel.CloseIfGone() && WindowService.ModelOf(DetailsWindow) is TaskForceDetailsViewModel details
                // (Renamed in its panel: the window's title follows.)
                && WindowService.WindowOf(DetailsWindow) is Window detailsWindow && !Equals(detailsWindow.Header, details.TaskForce.Name))
                detailsWindow.Header = details.TaskForce.Name;
            // (Closed with its box in use: the hotkeys come back.)
            if (_detailsBox != null && !WindowService.IsOpen(DetailsWindow))
                EndDetailsTyping();
            if (WindowService.ModelOf(FormationWindow) is FormationViewModel formation)
            {
                if (!_sim.State.TaskForces.Contains(formation.TaskForce))
                    WindowService.Close(FormationWindow);
                // ((Rework Q4.2) Renamed in its panel: the title follows.)
                else if (WindowService.WindowOf(FormationWindow) is Window formationWindow && !Equals(formationWindow.Header, formation.Title))
                    formationWindow.Header = formation.Title;
            }
            FollowTitle(MergeWindow);
            FollowTitle(SplitWindow);
            if (!WindowService.IsOpen(PanelWindow))
                _panelBase = null;
            // (0.25) The MISSION panel's title follows its unit (renamed, or gone: "MISSION").
            if (WindowService.WindowOf(MissionWindow) is Window missionWindow && !Equals(missionWindow.Header, _missionPanel.Title))
                missionWindow.Header = _missionPanel.Title;
            // ((Rework F0) Closed, by its X or anything else: its mission chosen and not ordered is no longer drawn on the map, and an area
            // being placed for it is called off.)
            if (!WindowService.IsOpen(MissionWindow) && (MissionPick.Draft != null || MissionPick.Aim != null || MissionPick.Active))
                Mission.MissionPanelViewModel.Forget();

            // A task force just sent out: select it once it's on the map, ready for orders. (Not one gone, merged away or back in
            // port first: 0.22, it was selected whenever it next came out, much later.)
            if (_selectWhenOnMap != null && (!_sim.State.TaskForces.Contains(_selectWhenOnMap) || !_selectWhenOnMap.AtSea))
                _selectWhenOnMap = null;
            if (_selectWhenOnMap != null)
            {
                GroupOfUnits group = _mirror.GroupOf(_selectWhenOnMap);
                if (group != null && Singleton<CampaignMain>.Instance.Groups.Contains(group))
                {
                    SetPanelOpen(null, false);
                    Singleton<CampaignViewModel>.Instance.SelectedGroup = group;
                    _selectWhenOnMap = null;
                }
            }

            object selection = Singleton<CampaignViewModel>.Instance.SelectedGroup;
            BaseDefinition selectedBase = selection is CampaignCity city ? _sim.State.Definition.bases.FirstOrDefault(b => b.name == city.Name) : null;
            Mover selectedMover = _mirror.MoverOf(selection);
            if (!ReferenceEquals(selection, _lastSelection))
            {
                _lastSelection = selection;
                // Something else picked on the map: no longer following.
                _follow.SelectionChanged(selection != null, selectedMover);
                _bottomBar.Select(selectedBase, selectedMover);
                // (0.25) An open MISSION panel shows the new selection's missions (a base: none, with the hint).
                FollowMission(selectedBase == null ? selectedMover : null);
            }
            else
            {
                _bottomBar.Refresh();
            }

            Mover shown = selectedMover != null && _sim.State.IsPlayerSide(selectedMover.SideId) ? selectedMover : null;
            _waypoints.Show(shown, _sim.State.Now);
        }
    }
}
