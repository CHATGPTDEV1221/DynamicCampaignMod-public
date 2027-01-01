using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Base
{
    // (One line of the Defences tab: a defence standing or on order (Source, State), or for sale (Points,
    // Takes, BUY or why not). Its tile is the game's picture of the unit, else the placeholder letters (FleetPictureRow).)
    public sealed class DefenceRow : FleetPictureRow
    {
        public string Sub { get; internal set; } = "";
        public string Source { get; internal set; } = "";
        public string State { get; internal set; } = "";
        public bool OnOrder { get; internal set; }
        public string Points { get; internal set; } = "";
        public string Takes { get; internal set; } = "";
        public string Refused { get; internal set; }
        public ICommand BuyCommand { get; internal set; }
        internal DefenceOffer Offer;
        public double Opacity => Refused != null ? 0.5 : 1;
        public Visibility BuyVisibility => Refused == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RefusedVisibility => Refused != null ? Visibility.Visible : Visibility.Collapsed;
    }

    // A gauge of the tab (PLACES, SAM SITES): "10 of 12", its fill 0-1, amber when full.
    public sealed class DefenceGauge : Observable
    {
        private string _text = "";
        private double _share;
        private bool _full;
        public string Key { get; internal set; } = "";
        public string Text { get => _text; private set => Set(ref _text, value); }
        public double Share { get => _share; private set => Set(ref _share, value); }
        public bool Full { get => _full; private set => Set(ref _full, value); }

        internal void Fill(int used, int most)
        {
            Text = $"{used} of {most}";
            Share = System.Math.Min(1, used / (double)System.Math.Max(1, most));
            Full = used >= most;
        }
    }

    // A group of the tab's lines: its head, its note, its rows or its one line of text.
    public sealed class DefenceGroup
    {
        public string Title { get; internal set; } = "";
        public string Note { get; internal set; } = "";
        public string Line { get; internal set; } = "";
        public List<DefenceRow> Rows { get; } = new List<DefenceRow>();
        public Visibility LineVisibility => Line.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // (The base screen's Defences tab: on the left what stands here now, on the right what can be bought for it, or (view 3) why not. Thin: every rule is
    // Core's (Sim/Invasions.Defences.cs). Rebuilt only when an integer signature of what it shows changes; a refresh with nothing new walks a place's list and the orders, plain loops.)
    public sealed class BaseDefencesPanel : ViewModel
    {
        // ((Names were cut to 37 px) Below this width of the window the two columns stand one above the other.)
        public const double StackBelow = 1300;
        private readonly CampaignSim _sim;
        private readonly BaseDefinition _base;
        private readonly IFleetPictures _pictures;
        // (Orders may be given now: not while deploying, splitting or fast-forwarding, OrdersMenu.OrdersAllowed.)
        private readonly System.Func<bool> _ordersAllowed;
        private readonly string _key;
        private readonly ViewSignature _signature = new ViewSignature();
        private DefenceFilter _filter = DefenceFilter.All;

        private enum DefenceFilter
        {
            All,
            Sam,
            Radar,
            AntiShip,
            Gun,
        }

        internal BaseDefencesPanel(CampaignSim sim, BaseDefinition b, IFleetPictures pictures, System.Func<bool> ordersAllowed)
        {
            _sim = sim;
            _base = b;
            _pictures = pictures;
            _ordersAllowed = ordersAllowed;
            _key = sim.Invasions.PlaceKey(b);
            StandingTitle = $"Standing at {b.name}";
            BuyTitle = $"Buy for {b.name}";
            foreach (var (name, filter) in new[] { ("All", DefenceFilter.All), ("SAM sites", DefenceFilter.Sam), ("Radars", DefenceFilter.Radar), ("Anti-ship", DefenceFilter.AntiShip), ("Guns", DefenceFilter.Gun) })
                Filters.Add(new SwitchChoice(name, Command("Defences filter", () => SetFilter(filter)), on: filter == DefenceFilter.All));
        }

        public string StandingTitle { get; }
        public string BuyTitle { get; }
        public List<SwitchChoice> Filters { get; } = new List<SwitchChoice>();
        public ObservableCollection<DefenceGroup> Standing { get; } = new ObservableCollection<DefenceGroup>();
        public ObservableCollection<DefenceGroup> ForSale { get; } = new ObservableCollection<DefenceGroup>();

        private string _used = "", _buyNote = "", _closed = "", _message = "";
        public string Used { get => _used; private set => Set(ref _used, value); }
        public string BuyNote { get => _buyNote; private set => Set(ref _buyNote, value); }
        public DefenceGauge PlacesGauge { get; } = new DefenceGauge { Key = "PLACES" };
        public DefenceGauge SamsGauge { get; } = new DefenceGauge { Key = "SAM SITES" };

        // The two columns side by side, the rule between them (28, then its 1 and 24 of padding); or one above the other, in a narrow window.
        private bool _stacked;
        internal bool Stacked
        {
            get => _stacked;
            set
            {
                if (_stacked == value)
                    return;
                _stacked = value;
                OnChanged(nameof(StandingSpan));
                OnChanged(nameof(BuyRow));
                OnChanged(nameof(BuyColumn));
                OnChanged(nameof(BuySpan));
                OnChanged(nameof(BuyRule));
                OnChanged(nameof(BuyPadding));
                OnChanged(nameof(BuyMargin));
            }
        }
        public int StandingSpan => _stacked ? 3 : 1;
        public int BuyRow => _stacked ? 1 : 0;
        public int BuyColumn => _stacked ? 0 : 2;
        public int BuySpan => _stacked ? 3 : 1;
        public Thickness BuyRule => _stacked ? new Thickness(0, 0, 0, 0) : new Thickness(1, 0, 0, 0);
        public Thickness BuyPadding => _stacked ? new Thickness(0, 0, 0, 0) : new Thickness(24, 0, 0, 0);
        public Thickness BuyMargin => _stacked ? new Thickness(0, 14, 0, 0) : new Thickness(0, 0, 0, 0);

        // Why nothing can be bought here (view 3), "": it can.
        public string Closed
        {
            get => _closed;
            private set
            {
                if (!Set(ref _closed, value ?? ""))
                    return;
                OnChanged(nameof(ClosedVisibility));
                OnChanged(nameof(ShopVisibility));
            }
        }
        public string ClosedSub => "You see what stands here and what is on order.";
        public Visibility ClosedVisibility => _closed.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ShopVisibility => _closed.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        // The last answer to a BUY; "" none.
        public string Message
        {
            get => _message;
            private set
            {
                if (Set(ref _message, value ?? ""))
                    OnChanged(nameof(MessageVisibility));
            }
        }
        public Visibility MessageVisibility => _message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The tab's count: "10 / 12".
        internal string TabCount { get; private set; } = "";
        internal int Builds { get; private set; }

        private void SetFilter(DefenceFilter filter)
        {
            _filter = filter;
            for (int i = 0; i < Filters.Count; i++)
                Filters[i].On = i == (int)filter;
            _signature.Reset();
            Refresh();
        }

        // Whether it was built again (BaseScreenViewModel's Refresh tells the tab's count).
        public override void Refresh() => Update();

        internal bool Update()
        {
            CampaignState state = _sim.State;
            ViewSignature signature = _signature.Begin().Add(state.PointsOf(state.PlayerSideId)).Add(state.OwnerOf(_base.id) == state.PlayerSideId).Add(state.OwnerOf(_key) == state.PlayerSideId)
                .Add(Career.CommandsBase(state, _base.id)).Add(_ordersAllowed()).Add(Map.LessonMarks.Signature(state)).Add(state.LandUnitsLost.Count).Add(_sim.GuestLossRevision).Add(state.Now.Date.Ticks).Add(LandSites.AirSightOut(state, _base));
            IReadOnlyList<BaseDefender> stored = Invasions.StoredAt(state, _key, state.OwnerOf(_base.id));
            for (int i = 0; i < stored.Count; i++)
                signature.Add(stored[i].Id);
            List<BuildOrder> orders = state.BuildOrders;
            for (int i = 0; i < orders.Count; i++)
                if (orders[i].Defence && orders[i].BaseId == _key)
                    signature.Add(orders[i].Id);
            if (!signature.Changed())
                return false;
            Build(state, stored);
            return true;
        }

        private static string Letters(DefenderKind kind) => kind == DefenderKind.Sam ? "SAM" : kind == DefenderKind.Radar ? "RDR" : kind == DefenderKind.AntiShip ? "ASM" : "GUN";

        private DefenceRow Picture(DefenceRow row, string unit)
        {
            row.Profile = _pictures.Profile(unit);
            row.Placeholder = Letters(Invasions.KindOf(unit));
            return row;
        }

        private DefenceRow StandingRow(BaseDefender d) => Picture(new DefenceRow
        {
            Name = _sim.Invasions.DefenceName(d.UnitIni),
            Sub = _sim.Invasions.StandingSub(d.UnitIni),
            Source = d.Bought ? "BOUGHT" : "START",
            State = "stands",
        }, d.UnitIni);

        private void Build(CampaignState state, IReadOnlyList<BaseDefender> stored)
        {
            Builds++;
            Invasions invasions = _sim.Invasions;
            var (placesMost, samsMost) = invasions.LimitsOf(_base);
            int used = invasions.PlacesUsed(_base), sams = invasions.SamSitesAt(_base);
            var ordered = new List<BuildOrder>();
            foreach (BuildOrder order in state.BuildOrders)
                if (order.Defence && order.BaseId == _key && order.SideId == state.OwnerOf(_base.id))
                    ordered.Add(order);
            TabCount = $"{used} / {placesMost}";
            Used = ordered.Count > 0 ? $"{used} places used · {ordered.Count} more on order" : $"{used} places used";
            PlacesGauge.Fill(used, placesMost);
            SamsGauge.Fill(sams, samsMost);

            var sites = new DefenceGroup { Title = "SAM sites", Note = "each shoots at raiders over the base" };
            var radars = new DefenceGroup { Title = "Radars", Note = $"+{Core.Intel.SensorProfile.BaseWithRadar.AirNm - Core.Intel.SensorProfile.Base.AirNm:0} nm air sight here, while one stands" };
            var batteries = new DefenceGroup { Title = "Batteries" };
            var guns = new DefenceGroup { Title = "Anti-aircraft guns" };
            for (int i = 0; i < stored.Count; i++)
                (stored[i].IsBattery ? batteries : stored[i].Kind == DefenderKind.Sam ? sites : stored[i].Kind == DefenderKind.Radar ? radars : guns).Rows.Add(StandingRow(stored[i]));
            Standing.Clear();
            foreach (DefenceGroup group in new[] { sites, radars, batteries, guns })
                if (group.Rows.Count > 0)
                    Standing.Add(group);
            int troops = invasions.GarrisonOf(_base).Troops;
            if (troops > 0)
                Standing.Add(new DefenceGroup { Title = "Troops", Line = $"{troops} ground unit{(troops == 1 ? "" : "s")}, not for sale and not counted in the places. They come back {Invasions.LandLossHours:0} h after a loss." });
            if (ordered.Count > 0)
            {
                var coming = new DefenceGroup { Title = "On order" };
                foreach (BuildOrder order in ordered)
                    coming.Rows.Add(Picture(new DefenceRow
                    {
                        Name = invasions.DefenceName(order.UnitIni), Sub = invasions.StandingSub(order.UnitIni), Source = "BOUGHT", OnOrder = true,
                        State = order.Due is System.DateTime due ? $"on order · {TimeText.At(due, state.Now)}" : "on order",
                    }, order.UnitIni));
                Standing.Add(coming);
            }

            Closed = invasions.BuyingClosed(_base);
            ForSale.Clear();
            if (_closed.Length > 0)
            {
                BuyNote = "";
                return;
            }
            bool full = used + ordered.Count >= placesMost;
            BuyNote = full ? "full: lose one to buy one" : "takes effect when it arrives";
            bool allowed = _ordersAllowed();
            var offers = new Dictionary<string, DefenceGroup>
            {
                ["sam"] = new DefenceGroup { Title = "SAM sites" }, ["radar"] = new DefenceGroup { Title = "Radars" },
                ["antiship"] = new DefenceGroup { Title = "Anti-ship" }, ["gun"] = new DefenceGroup { Title = "Guns" },
            };
            foreach (DefenceOffer offer in invasions.OffersAt(_base))
            {
                var (points, days) = Invasions.PriceOf(offer.tier);
                string refused = invasions.DefenceRefused(_base, offer);
                if (refused == null && !allowed)
                    refused = "Not now";
                // ((Tutorial lessons, the lock in the UI: purchases stay refused in lessons 1-6) "Opens when the lessons end.")
                refused ??= Lessons.OpensIn(state, Tutorial.LessonGates.Defence);
                DefenceOffer picked = offer;
                string reviewed = _sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim)
                    ? Core.Multiplayer.DecisionGuard.Expected(_sim, Purchase(picked)) : null;
                DefenceGroup group = offers[offer.tier == "radar" ? "radar" : offer.tier == "antiship" ? "antiship" : offer.tier == "aa" || offer.tier == "coastal" ? "gun" : "sam"];
                group.Rows.Add(Picture(new DefenceRow
                {
                    Name = offer.name ?? invasions.DefenceName(offer.unit), Sub = invasions.OfferSub(offer), Offer = offer, Points = $"{points}", Takes = $"{days:0.#} day{(days == 1 ? "" : "s")}",
                    Refused = refused, BuyCommand = Command("Buy a defence", () => Buy(picked, reviewed)),
                }, offer.unit));
            }
            string none = invasions.NoAntiShipNote(_base);
            if (none != null)
            {
                offers["antiship"].Note = none;
                offers["antiship"].Line = "No land missile exists for this nation. Coastal guns are the choice below.";
            }
            void Show(DefenceFilter filter, DefenceGroup group)
            {
                if ((_filter == DefenceFilter.All || _filter == filter) && (group.Rows.Count > 0 || group.Line.Length > 0))
                    ForSale.Add(group);
            }
            Show(DefenceFilter.Sam, offers["sam"]);
            Show(DefenceFilter.Radar, offers["radar"]);
            Show(DefenceFilter.AntiShip, offers["antiship"]);
            Show(DefenceFilter.Gun, offers["gun"]);
        }

        private Core.Multiplayer.Decision Purchase(DefenceOffer offer) => new Core.Multiplayer.Decision
        {
            Kind = "defence", Place = _base.id, Type = offer.unit, Text = offer.tier
        };

        private void Buy(DefenceOffer offer, string reviewed)
        {
            if (!_ordersAllowed())
                return;
            if (reviewed != null && reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim, Purchase(offer)))
            {
                _signature.Reset();
                Refresh();
                Message = Core.Multiplayer.DecisionGuard.Conflict;
                return;
            }
            // ((Tutorial lessons, the lock in the UI) Not while the lessons keep it shut: their line.)
            if (_sim.GuestView)
            {
                Message = _sim.Decide(Purchase(offer), error => Message = error ?? $"{offer.name} ordered for {_base.name}.")
                    ?? "Waiting for host.";
                return;
            }
            string refused = Lessons.Refused(_sim.State, Tutorial.LessonGates.Defence) ?? _sim.Invasions.BuyDefence(_base, offer);
            Message = refused ?? $"{offer.name} ordered for {_base.name}.";
            _signature.Reset();
            Refresh();
        }
    }
}
