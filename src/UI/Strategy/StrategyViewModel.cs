using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // The grand strategy bar down the left of the campaign map (Paradox style): buttons that open one panel
    // at a time beside it, a large window: Economy (points, income, payments), Fleet (every ship of ours by task
    // force, fuel and ammunition), Logistics (the Convoys panel renamed, 0.21.1: convoys, every base of ours with its stocks,
    // forces and supply, the fleet's needs, depots, airlifts; the Bases panel gone into it), Shipyard (new ships and
    // aircraft, ProcurementViewModel; the Orders panel until 0.22, when "Orders" meant three different
    // things), Admiralty (its orders).
    public sealed class StrategyViewModel : ViewModel
    {
        private const string EconomyPanel = "economy", FleetPanel = "fleet", AdmiraltyPanel = "admiralty", ShipyardPanel = "shipyard", VictoryPanel = "victory", GuidePanel = "guide", ConvoysPanel = "convoys", MessagesPanel = "messages", FrontsPanel = "fronts";

        private readonly CampaignSim _sim;
        private readonly string _sideId;
        private readonly Action<BaseDefinition> _open, _show;
        // ((Rework Q1.0) The shown panel and its window's X, Core/State/StripPanels: set, refreshed, then opened.)
        private readonly StripPanels _panels = new StripPanels(Windowed);
        private string _panel => _panels.Panel;
        private string _signature;

        internal event Action<bool> PanelOpened;
        // (0.25, audit F39) Another panel, or another tab of one, is shown: its view goes back to its top (CampaignUI scrolls the
        // panels' one ScrollViewer, PanelScroll). Each panel only showed or hid its content, so the new one opened at the old one's
        // offset, past its top.
        internal event Action Switched;

        internal StrategyViewModel(CampaignSim sim, Action<BaseDefinition> open, Action<BaseDefinition> show, Action<TaskForce> showTaskForce, Action<TaskForce> details,
                                   Action<Core.Geo.GeoPoint> center, Action<TaskForce> peek,
                                   Func<TaskForce, bool> following, Action<TaskForce> follow, Action<SideMessage> showMessage,
                                   Action<Mover> showFlight, Action<BaseDefinition> airOps, Action<AdmiraltyOrder, AdmiraltyOperation> brief,
                                   Action readSitrep, Action<string, string> openCorps)
        {
            _sim = sim;
            _sideId = sim.State.PlayerSideId;
            _open = open;
            _show = show;
            // ((Rework Q1.0) A Show in a full strip window puts the window away, then centres the map
            // (on all of it: no panel beside the strip any more). The Fleet, docked beside the map, keeps its panel open as before.)
            Action<Core.Geo.GeoPoint> centerAway = p => { PutAway(); center(p); };
            Action<BaseDefinition> showAway = b => { PutAway(); show(b); };
            Action<TaskForce> peekAway = t => { PutAway(); peek(t); };
            Fleet = new FleetViewModel(sim, FleetPictures.Game, showTaskForce, details, showFlight, show, airOps);
            // ((Rework Q1.3) Its airlift transports' and ships' pictures the game's, as the Fleet's.)
            Convoys = new ConvoysViewModel(sim, FleetPictures.Game, open, showAway, centerAway);
            // ((Rework H4) The land fronts' panel; its Show centres the map. ((Rework Q1.3) Logistics no longer links to it: the
            // strip has its FRONTS button.))
            // ((Rework Q1.5) A full window like the others: flags the game's, its Open corps card opens the map's corps card (docked as DETAILS),
            // the window put away first as a Show does.)
            Fronts = new FrontsViewModel(sim, FleetPictures.Game, centerAway, (corps, front) => { PutAway(); openCorps(corps, front); });
            Messages = new MessagesViewModel(sim, showMessage, readSitrep);
            // Show on an order centres the map (and selects a group at sea), the window put away. ((Rework Q1.8) The briefing always beside
            // the selected order, with its area on a chart: no Briefing button; `brief` stays the new offers' own paper, CampaignUI.ShowBriefing.)
            Admiralty = new AdmiraltyViewModel(sim, AdmiraltyPictures.Game, peekAway, centerAway);
            Procurement = new ProcurementViewModel(sim, FleetPictures.Game, AdmiraltyPictures.Game);
            // ((Rework O6) The INTELLIGENCE window's model (a window of its own, CampaignUI.ToggleIntel), kept while the campaign
            // screen is up: reopened on the tab and selection it was left on.)
            Intel = new UI.Intel.IntelWindowViewModel(sim, center);
            Economy = new EconomyViewModel(sim, FleetPictures.Game);
            Victory = new VictoryPanelViewModel(sim, FleetPictures.Game, centerAway);
            Options = new OptionsViewModel();
            // ((Rework O6) The drawing tools' flyout's INTEL list. (Its LAYERS list needs the weather panel's switch: CampaignUI sets it.))
            Drawing.IntelToggles = Map.IntelLayers.Make(null);
            GuidePicture.ProfileOf = UnitImages.Profile;
            Guide = new GuideViewModel(readSitrep, sim.State.Definition, sim.State.PlayerSideId, () => sim.State, sim.GuestView);
            CloseCommand = Command("Close panel", () => SetPanel(null));
            // (0.25, audit F39; after the panels' own Chosen, which fills the tab.)
            // ((Rework Q1.0) The Admiralty's and Victory's tabs too: each window's body back to its top.)
            foreach (TabStrip tabs in new[] { Fleet.Tabs, Convoys.Tabs, Guide.Tabs, Admiralty.Tabs, Victory.Tabs })
                tabs.Chosen += () => Switched?.Invoke();
            Procurement.TabChosen += () => Switched?.Invoke();
        }

        // The Guide's icon lit until the Guide is first opened, remembered in the options (0.22: on a fresh
        // campaign, the Guide icon lit until it is first opened).
        private bool _guideHint;
        internal bool GuideHint
        {
            get => _guideHint;
            set
            {
                if (Set(ref _guideHint, value))
                    OnChanged(nameof(GuideHintVisibility));
            }
        }
        public Visibility GuideHintVisibility => _guideHint ? Visibility.Visible : Visibility.Collapsed;

        // The Admiralty's icon counts the offers waiting for an answer (0.22: Admiralty offers could wait
        // invisibly while the game sat paused), as the bell counts the news; the Shipyard's shows a dot once the points
        // buy the cheapest unlocked ship and nothing is on order ("I never build anything: points pile up silently").
        private string _offers = "";
        private bool _shopHint;
        private string _shopSignature;
        public string Offers { get => _offers; private set { if (Set(ref _offers, value)) OnChanged(nameof(OffersVisibility)); } }
        public Visibility OffersVisibility => _offers.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShopHintVisibility => _shopHint ? Visibility.Visible : Visibility.Collapsed;
        private string _intelUnread = "";
        private int _unreadRevision = -1, _unreadRead = -1;
        public string IntelUnread { get => _intelUnread; private set { if (Set(ref _intelUnread, value)) OnChanged(nameof(IntelUnreadVisibility)); } }
        public Visibility IntelUnreadVisibility => _intelUnread.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        private void RefreshBadges()
        {
            CampaignState state = _sim.State;
            int offers = state.AdmiraltyOrders.Count(o => o.SideId == _sideId && o.Status == OrderStatus.Offered && o.OperationId == 0)
                         + state.Operations.Count(o => o.SideId == _sideId && o.Status == OrderStatus.Offered);
            Offers = offers > 0 ? offers.ToString() : "";
            // ((Rework O6) The reports not yet seen in the INTELLIGENCE window's REPORTS tab: counted again only when the reports or
            // what was read changed (two integers compared a tick).)
            int revision = state.IntelReports?.Revision ?? 0, read = Core.Intel.IntelBoard.ReadThrough(state);
            if (revision != _unreadRevision || read != _unreadRead)
            {
                _unreadRevision = revision;
                _unreadRead = read;
                int unread = Core.Intel.IntelBoard.Unread(state);
                IntelUnread = unread > 0 ? unread.ToString() : "";
            }
            Shipyards yards = _sim.Shipyards;
            // (Weighed again only when the points, the rank or what is on order change.)
            string signature = $"{state.PointsOf(_sideId)}|{yards.RankOf(_sideId)}|{state.BuildOrders.Count}";
            if (signature == _shopSignature)
                return;
            _shopSignature = signature;
            int cheapest;
            // ((Rework G6) Below the theatre post the amber square keeps its meaning: points enough for what his post can ask for, nothing asked for.)
            if (Career.Asks(state))
            {
                CommandNode post = Career.PlayerNode(state);
                cheapest = _sim.Admiralty.RequestList(!Core.Sim.Admiralty.PostAsksShips(post)).Where(c => c.Open).Select(c => c.Cost).DefaultIfEmpty(int.MaxValue).Min();
            }
            else
                cheapest = yards.CatalogueOf(_sideId).Where(e => !e.aircraft && !e.ground && yards.Unlocked(e)).Select(e => yards.OrderCostOf(e)).DefaultIfEmpty(int.MaxValue).Min();
            bool hint = state.PointsOf(_sideId) >= cheapest && !yards.OrdersOf(_sideId).Any() && yards.DepotsOf(_sideId).Any();
            if (hint != _shopHint)
            {
                _shopHint = hint;
                OnChanged(nameof(ShopHintVisibility));
            }
        }

        public ICommand CloseCommand { get; }
        public FleetViewModel Fleet { get; }
        public ConvoysViewModel Convoys { get; }
        public FrontsViewModel Fronts { get; }
        public MessagesViewModel Messages { get; }
        // The map's drawing tools (their buttons are on the strip).
        public Map.DrawingTools Drawing { get; } = new Map.DrawingTools();
        public AdmiraltyViewModel Admiralty { get; }
        public ProcurementViewModel Procurement { get; }
        public UI.Intel.IntelWindowViewModel Intel { get; }
        public VictoryPanelViewModel Victory { get; }
        public OptionsViewModel Options { get; }
        public GuideViewModel Guide { get; }
        public string GuideTip => _sim.GuestView ? "How the campaign works. The host controls the clock."
            : "How the campaign works. The clock pauses when you open the Guide.";

        public bool EconomyOpen { get => _panel == EconomyPanel; set => SetPanel(value ? EconomyPanel : null); }
        public bool FleetOpen { get => _panel == FleetPanel; set => SetPanel(value ? FleetPanel : null); }
        public bool ConvoysOpen { get => _panel == ConvoysPanel; set => SetPanel(value ? ConvoysPanel : null); }
        public bool MessagesOpen { get => _panel == MessagesPanel; set => SetPanel(value ? MessagesPanel : null); }
        public bool FrontsOpen { get => _panel == FrontsPanel; set => SetPanel(value ? FrontsPanel : null); }
        public bool AdmiraltyOpen { get => _panel == AdmiraltyPanel; set => SetPanel(value ? AdmiraltyPanel : null); }
        public bool ShipyardOpen { get => _panel == ShipyardPanel; set => SetPanel(value ? ShipyardPanel : null); }
        // ((Rework O6: one game window with four tabs, opened from the left strip's COMMAND > Intelligence) The INTELLIGENCE
        // window (CampaignUI.ToggleIntel), not a panel beside the strip: the button opens or closes it and shows whether it is open, as Options.)
        internal Func<bool> IntelShown;
        internal Action ToggleIntel;
        // ((Rework Q3.2) Whether the battle report's window is open: what would open a window over it is ignored (Report/ReportGate).)
        internal Func<bool> ReportOpen;
        private bool ReportRefuses(bool opening) => DynamicCampaignMod.UI.Report.ReportGate.Refuses(opening, ReportOpen?.Invoke() ?? false);

        // ((Tutorial lessons, the lock in the UI: a locked click is refused with one line that names the lesson that opens it and
        // repeats the task) A panel or window the lessons have not opened ("panel.<name>", Tutorial.LessonGates): their line as the game's
        // alert, and true (not opened; the caller lets its button go, as for the report).
        private bool LessonRefuses(string key)
        {
            string locked = DynamicCampaignMod.Core.Sim.Lessons.Refused(_sim.State, key);
            if (locked == null)
                return false;
            Game.Session.GameAlerts.Raise(locked);
            return true;
        }
        private bool _intelShown;
        public bool IntelOpen
        {
            get => IntelShown?.Invoke() ?? false;
            set
            {
                if (ReportRefuses(value && !IntelOpen) || value && !IntelOpen && LessonRefuses(Tutorial.LessonGates.Intel))
                {
                    OnChanged(nameof(IntelOpen));
                    return;
                }
                if (value)
                {
                    Drawing.FlyoutOpen = false;
                    SetPanel(null);
                }
                if (value != IntelOpen)
                    ToggleIntel?.Invoke();
                _intelShown = IntelOpen;
                OnChanged(nameof(IntelOpen));
            }
        }
        public bool VictoryOpen { get => _panel == VictoryPanel; set => SetPanel(value ? VictoryPanel : null); }
        // ((Rework M1f-3b) The Options are a window now ("Options" again, M1g-3b: StandingOrders.xaml, CampaignUI.ToggleOptions), not a
        // panel beside the strip: the button opens or closes it and shows whether it is open.)
        internal Func<bool> OptionsShown;
        internal Action ToggleOptions;
        private bool _optionsShown;
        public bool OptionsOpen
        {
            get => OptionsShown?.Invoke() ?? false;
            set
            {
                // (Never locked by the lessons: Lessons.NeverLocked.)
                if (ReportRefuses(value && !OptionsOpen))
                {
                    OnChanged(nameof(OptionsOpen));
                    return;
                }
                if (value)
                    Drawing.FlyoutOpen = false;
                if (value != OptionsOpen)
                    ToggleOptions?.Invoke();
                _optionsShown = OptionsOpen;
                OnChanged(nameof(OptionsOpen));
            }
        }
        public bool GuideOpen { get => _panel == GuidePanel; set => SetPanel(value ? GuidePanel : null); }
        // The game's Encyclopedia, a window of its own: pressed, it opens and the button is let go (at the next tick
        // too: a binding doesn't always read back within its own set).
        public bool EncyclopediaOpen
        {
            get => false;
            set
            {
                if (!value)
                    return;
                _encyclopediaPressed = true;
                // (Never locked by the lessons: Lessons.NeverLocked.)
                if (ReportRefuses(true))
                    return;
                if (!UI.Kit.UnitReference.OpenEncyclopedia())
                    Game.Session.GameAlerts.Raise("The game's Encyclopedia can't open here.");
            }
        }
        private bool _encyclopediaPressed;

        // ((Rework Q1.0) The panel docked beside the strip: the Fleet or the Guide; the others are full windows, StripWindow.)
        public Visibility PanelVisibility => IsDocked ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FleetVisibility => _panel == FleetPanel ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G6: only a theatre commander can buy, anything lower can ask) The strip's Shipyard button at full strength at every
        // rank: below the theatre post it opens the request window, its tip says so. (StrategyBar.xaml's greyed look and rank never show now.)
        private bool _asks;
        public bool ShipyardLocked => false;
        public Visibility ShipyardLockedVisibility => Visibility.Collapsed;
        public double ShipyardOpacity => 1;
        public string ShipyardOpensAt => "";
        public string ShipyardTipLine => _asks ? "ask your superior for new ships and aircraft" : "order new ships and aircraft";

        // ((Rework M1g-3) The Victory button's line, by the rules.)
        public string VictoryTipLine => _sim.State.NewRules ? "war will: how the war is won, and how far each side is" : "how the campaign is won, and how far each side is";
        public Visibility GuideVisibility => _panel == GuidePanel ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework M1g-3) The Guide's header. ((Rework Q1.0) The Guide's only: the Fleet's header is its own (Panels/FleetPanel.xaml), the
        // other panels' their windows'.)
        public string PanelTitle => _panel == GuidePanel ? "Guide" : "";

        // Fleet is a list to pick from and show on the map (Show): a column down the left, the map to their
        // right keeps the focus (CampaignUI centres what is shown there).
        // ((Rework Q1.0) The Fleet docked at full height, the top bar to the bottom bar; the Guide as it was; the other panels
        // are full game windows like INTEL, StripWindow.)
        public const double ColumnWidth = 600, GuideLeastWidth = 1180;
        public VerticalAlignment PanelAlignment => _panel == FleetPanel ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        public Thickness PanelMargin => _panel == FleetPanel ? new Thickness(0) : new Thickness(0, 8, 0, 8);
        // The Guide covers the screen but the bars (0.21.1: the panel covers the whole screen except for the
        // bars): the host's width less the strip, its height less the top bar; the Fleet its column.
        public double PanelWidth => _panel == GuidePanel ? Math.Max(GuideLeastWidth, WindowService.HostSize().Width / UiScale.Factor - StripWidth - 8) : ColumnWidth;
        // ((Rework M1f-3) In the strategy bar's own units: it is drawn at the mod's interface scale, under the top bar (Core/Sim/TopBarView.BarHeight).)
        // ((Rework Q1.0) The Fleet stretched to the bar's height (PanelAlignment); the Shipyard a window now, sized by StripWindowViewModel.)
        public double PanelHeight => _panel == GuidePanel ? Math.Max(400, WindowService.HostSize().Height / UiScale.Factor - TopBarHeight - 16) : double.NaN;
        private const double StripWidth = Core.Sim.TopBarView.StripWidth, TopBarHeight = Core.Sim.TopBarView.BarHeight;

        internal bool IsOpen => _panel != null;
        // ((Rework Q1.0) A panel docked beside the strip (the map's free part starts at its edge: CampaignUI.LeftCover).)
        internal bool IsDocked => _panel == FleetPanel || _panel == GuidePanel;

        // ((Rework Q1.0) The panels shown as full game windows like INTEL (all but the Fleet and the Guide), one at a time
        // (CampaignUI.SyncStripWindow opens and closes it as the panel changes); each window's model made once and kept.
        internal static bool Windowed(string panel) => panel != null && panel != FleetPanel && panel != GuidePanel;
        private readonly Dictionary<string, StripWindowViewModel> _windows = new Dictionary<string, StripWindowViewModel>();
        internal StripWindowViewModel StripWindow => Windowed(_panel) ? WindowModel(_panel) : null;
        // Whether the strip window is up (CampaignUI): closed by its X once it was up, its panel is let go at the next Refresh (StripPanels.WindowLost).
        internal Func<bool> StripShown { get => _panels.WindowShown; set => _panels.WindowShown = value; }

        private StripWindowViewModel WindowModel(string panel)
        {
            if (_windows.TryGetValue(panel, out StripWindowViewModel model))
                return model;
            (string title, string view, IStripPanel body) = panel switch
            {
                EconomyPanel => ("Economy", "EconomyWindow.xaml", (IStripPanel)Economy),
                ConvoysPanel => ("Logistics", "LogisticsWindow.xaml", Convoys),
                FrontsPanel => ("Fronts", "FrontsWindow.xaml", Fronts),
                MessagesPanel => ("Messages", "MessagesWindow.xaml", Messages),
                AdmiraltyPanel => ("Admiralty", "AdmiraltyWindow.xaml", Admiralty),
                ShipyardPanel => ("Shipyard", "ShipyardWindow.xaml", Procurement),
                VictoryPanel => ("Victory", "VictoryWindow.xaml", Victory),
                _ => throw new ArgumentException($"No window for the {panel} panel."),
            };
            model = new StripWindowViewModel(panel, title, view, body);
            _windows[panel] = model;
            return model;
        }

        // ((Rework G2) A board of offers: the Admiralty window on its Orders tab, where all of them can be weighed before one is taken.)
        internal void OpenOffers()
        {
            SetPanel(AdmiraltyPanel);
            if (_panel == AdmiraltyPanel)
                Admiralty.Tabs.Choose(Admiralty.OrdersTab);
        }

        // ((Rework Q2.1) The BASE window's Open in Logistics: the Logistics window at that base (its Bases tab), or its Airlifts tab.)
        internal void OpenLogistics(BaseDefinition b, bool airlifts)
        {
            SetPanel(ConvoysPanel);
            if (_panel == ConvoysPanel)
                Convoys.ShowBase(b, airlifts);
        }

        // A full strip window put away (a Show in it); the docked Fleet stays.
        private void PutAway()
        {
            if (Windowed(_panel))
                SetPanel(null);
        }

        // ((Rework M1f-3) The interface scale moved: the panel's size in the bar's units again.)
        internal void ScaleChanged()
        {
            OnChanged(nameof(PanelWidth));
            OnChanged(nameof(PanelHeight));
        }

        internal void SetPanel(string panel)
        {
            // ((Rework Q3.2) Ignored over an open battle report: the strip's buttons and the top bar's cards and bell come here; the
            // button let go.)
            // ((Tutorial lessons, the lock in the UI) Nor a panel the lessons have not opened ("panel.<name>"): their line, the button let go. The
            // offers board never comes up by itself meanwhile: no Admiralty offers while the lessons run, Admiralty.Update.)
            if (ReportRefuses(panel != null && panel != _panel) || panel != null && panel != _panel && LessonRefuses(Tutorial.LessonGates.Panel(panel)))
            {
                foreach (string name in new[] { nameof(EconomyOpen), nameof(FleetOpen), nameof(ConvoysOpen), nameof(MessagesOpen), nameof(FrontsOpen), nameof(AdmiraltyOpen), nameof(ShipyardOpen), nameof(VictoryOpen), nameof(GuideOpen) })
                    OnChanged(name);
                return;
            }
            // ((M1g-3a) A panel opened shuts the drawing tools' flyout.)
            if (panel != null)
                Drawing.FlyoutOpen = false;
            if (_panel == panel)
                return;
            _signature = null;
            // ((Custom weapons) The Shipyard closed leaves its weapons editor, as Back does: the custom weapons kept.)
            if (_panel == ShipyardPanel)
                Procurement.Closed();
            // ((1.0.3, B13) Logistics closed: its lanes' escort picks not set are forgotten.)
            if (_panel == ConvoysPanel)
                Convoys.Closed();
            // ((Rework Q1.0) Set, told, refreshed, then opened (CampaignUI.SyncStripWindow shows the window there): the X's check in
            // Refresh counts only a window already seen up (StripPanels.WindowLost), so a window about to open never lets its panel go.)
            _panels.Switch(panel, () =>
            {
                foreach (string name in new[] { nameof(EconomyOpen), nameof(FleetOpen), nameof(ConvoysOpen), nameof(MessagesOpen), nameof(FrontsOpen), nameof(AdmiraltyOpen), nameof(ShipyardOpen), nameof(IntelOpen), nameof(VictoryOpen), nameof(OptionsOpen), nameof(GuideOpen), nameof(PanelVisibility),
                             nameof(FleetVisibility), nameof(GuideVisibility), nameof(PanelTitle), nameof(PanelWidth), nameof(PanelHeight), nameof(PanelAlignment), nameof(PanelMargin) })
                    OnChanged(name);
                if (panel == GuidePanel)
                {
                    GuideHint = false;
                    Guide.Opened();
                }
            }, Refresh, open => PanelOpened?.Invoke(open));
            if (panel != null)
                Switched?.Invoke();
        }

        // --- Economy (EconomyViewModel, 0.21.1) -------------------------------------------------------------

        public EconomyViewModel Economy { get; }

        public override void Refresh()
        {
            // The bell's badge, every tick; the Admiralty's and the Shipyard's.
            Messages.Tick(_panel == MessagesPanel);
            if (_encyclopediaPressed)
            {
                _encyclopediaPressed = false;
                OnChanged(nameof(EncyclopediaOpen));
            }
            // ((Rework M1f-3b) The Options closed by their X or Back: the button let go.)
            if (OptionsOpen != _optionsShown)
            {
                _optionsShown = OptionsOpen;
                OnChanged(nameof(OptionsOpen));
            }
            // ((Rework O6) The INTELLIGENCE window closed by its X (or a Show): the button let go.)
            if (IntelOpen != _intelShown)
            {
                _intelShown = IntelOpen;
                OnChanged(nameof(IntelOpen));
            }
            RefreshBadges();
            // ((Rework Q1.0) The strip window closed by its X: its panel let go (its button with it).)
            if (_panels.WindowLost())
                SetPanel(null);
            // ((Rework G6) The Shipyard button's line, as he crosses the theatre post.)
            bool asks = Career.Asks(_sim.State);
            if (asks != _asks)
            {
                _asks = asks;
                OnChanged(nameof(ShipyardTipLine));
            }
            // ((Rework H4) The FRONTS panel worked out only while shown, FrontsViewModel.Refresh.)
            Fronts.Refresh(_panel == FrontsPanel);
            if (_panel == FleetPanel)
                Fleet.Refresh();
            else if (_panel == AdmiraltyPanel)
                Admiralty.Refresh();
            else if (_panel == ConvoysPanel)
                Convoys.Refresh();
            else if (_panel == MessagesPanel)
                Messages.Refresh();
            else if (_panel == ShipyardPanel)
                Procurement.Refresh();
            else if (_panel == VictoryPanel)
                Victory.Refresh();
            else if (_panel == EconomyPanel)
                Economy.Refresh();
        }
    }
}
