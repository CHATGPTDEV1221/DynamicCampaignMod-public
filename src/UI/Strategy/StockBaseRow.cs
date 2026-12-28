using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A share bar of the Bases list (fuel, weapons): "48 %" over its 56-wide bar in the stock's colour (green from 70 %, amber, red under
    // 40 %: Supplies.LevelBrush), its text amber under FleetList.ShortPercent; "—" without a bar when the base holds none of it.
    public sealed class ShareBar : Observable
    {
        public const double BarWidth = 56;

        private string _text = "";
        private double _width;
        private Brush _brush;
        private bool _short;
        private int _percent = int.MinValue;
        public string Text { get => _text; private set => Set(ref _text, value); }
        public double Width { get => _width; private set => Set(ref _width, value); }
        public Brush Brush { get => _brush; private set => Set(ref _brush, value); }
        public bool Short { get => _short; private set => Set(ref _short, value); }
        public Visibility BarVisibility => _percent >= 0 ? Visibility.Visible : Visibility.Collapsed;
        internal int Percent => _percent;

        // A whole percent (-1: holds none); its text made only when it changes.
        internal void Fill(int percent)
        {
            if (percent == _percent)
                return;
            bool bar = _percent >= 0;
            _percent = percent;
            Text = percent < 0 ? "—" : $"{percent} %";
            Width = percent < 0 ? 0 : BarWidth * percent / 100.0;
            Brush = Supplies.LevelBrush(System.Math.Max(0, percent));
            Short = LogisticsList.IsShort(percent);
            if (bar != percent >= 0)
                OnChanged(nameof(BarVisibility));
        }
    }

    // One of the five pips of a base's stocked level: lit or not.
    public sealed class Pip : Observable
    {
        private bool _on;
        public bool On { get => _on; internal set => Set(ref _on, value); }
    }

    // ((Rework Q1.3) A row of the Bases list) A base of ours: its kind's glyph (the map's anchor or plane),
    // its name and kind, its stocked level as five pips (against what it may hold, Supply.CapacityOf), its fuel and weapons as share bars, its
    // supply priority (a base a lane supplies itself). Clicked, it is the selected base (its detail on the right: only it shows the sliders,
    // the priority and the source). Kept in place while listed, its texts set again only when they change.
    public sealed class StockBaseRow : Observable
    {
        internal string BaseId;
        // (Its place in SupplyOrder.Fixed, its stocked level and its priority, for the sort.)
        internal int Order, Stocked;
        internal SupplyPriority? PriorityValue;
        public string Name { get; internal set; }
        public string Kind { get; internal set; }
        public Geometry Icon { get; internal set; }
        public List<Pip> Pips { get; } = new List<Pip> { new Pip(), new Pip(), new Pip(), new Pip(), new Pip() };
        private string _stockedTip, _priority;
        private bool _selected;
        public string StockedTip { get => _stockedTip; internal set => Set(ref _stockedTip, value); }
        public ShareBar Fuel { get; } = new ShareBar();
        public ShareBar Weapons { get; } = new ShareBar();
        public string Priority { get => _priority; internal set => Set(ref _priority, value); }
        // ((1.0.1 package 7, item 2) NEXT: when its next delivery comes ("4 h", "hourly", "makes its own"; LogisticsReadout.NextCell).)
        private string _next = "";
        public string Next { get => _next; internal set => Set(ref _next, value ?? ""); }
        public ICommand SelectCommand { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }

        internal void FillPips(int percent)
        {
            int lit = LogisticsList.Pips(percent);
            for (int i = 0; i < Pips.Count; i++)
                Pips[i].On = i < lit;
        }
    }

    // A figure box of the selected base (Fuel, Weapons, Forces in port, Supply): the key in caps, the value 17 bold, a sub line; Warn amber.
    public sealed class FigureBox : Observable
    {
        private string _value = "", _sub = "", _tip;
        private bool _warn;
        public string Key { get; internal set; }
        public string Value { get => _value; internal set => Set(ref _value, value ?? ""); }
        public string Sub { get => _sub; internal set => Set(ref _sub, value ?? ""); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public bool Warn { get => _warn; internal set => Set(ref _warn, value); }
    }

    // A line of the selected base's stocks: a weapon class (base stocks are kept by class, Data/SupplyClass), how many rounds; amber when under
    // FleetList.ShortPercent of what the base should hold of it.
    public sealed class StockLine
    {
        public string Name { get; internal set; }
        public string Count { get; internal set; }
        public bool Short { get; internal set; }
    }

    // A choice in a list of the Logistics panel (a depot for a base's lane): its name, a note, the order.
    public sealed class ConvoyChoice
    {
        public string Name { get; internal set; }
        public string Note { get; internal set; }
        public ICommand Command { get; internal set; }
    }

    // ((Rework Q1.3, view 10) The selected base on the Bases tab's right, one object kept while the panel lives (its texts set again only when
    // they change): its glyph, name and line (kind, a depot, its income, the lane that feeds it), Open and Show; four figure boxes (Fuel,
    // Weapons, Forces in port, Supply a day); its stocks; what it asks for: the two step sliders (weapons, fuel: 0-100 % of its own full stock,
    // LaneFlow.SetLimits), its priority as a segmented switch, its depot and Change (the depots to choose from below while open); the lock line
    // (what the player set himself, BaseOrders.LockNote); its lane's strain and what limits it; how it is supplied otherwise.)
    public sealed class BaseDetail : Observable
    {
        private const double LimitBarWidth = 140;

        internal string BaseId;
        private string _name = "", _line = "", _supply = "", _strain, _limit, _source, _lockNote;
        private Geometry _icon;
        private Brush _strainBrush;
        private bool _shown, _limited, _hasPriority, _canChangeSource;
        private List<StockLine> _stocks = new List<StockLine>();
        private List<ConvoyChoice> _sources = new List<ConvoyChoice>();
        private double _weaponsShare = 1, _fuelShare = 1;

        public string Name { get => _name; internal set => Set(ref _name, value ?? ""); }
        public string Line { get => _line; internal set => Set(ref _line, value ?? ""); }
        public Geometry Icon { get => _icon; internal set => Set(ref _icon, value); }
        public ICommand OpenCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public FigureBox FuelBox { get; } = new FigureBox { Key = "FUEL" };
        public FigureBox WeaponsBox { get; } = new FigureBox { Key = "WEAPONS" };
        public FigureBox ForcesBox { get; } = new FigureBox { Key = "FORCES IN PORT" };
        public FigureBox SupplyBox { get; } = new FigureBox { Key = "SUPPLY A DAY" };
        public List<StockLine> Stocks { get => _stocks; internal set => Set(ref _stocks, value); }
        // (Its stocks' figures as the list shows them: the list made again only when they change.)
        internal long StocksSignature = long.MinValue;

        // How it is supplied, when not by a lane of its own (a depot, an airfield drawing from its port), or the first delivery after a change.
        public string Supply
        {
            get => _supply;
            internal set
            {
                if (Set(ref _supply, value ?? ""))
                    OnChanged(nameof(SupplyVisibility));
            }
        }
        public Visibility SupplyVisibility => _supply.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // (Rework N6) Its lane's strain (green < 80 %, amber to 100 %, red past it) and what limits it.
        public string Strain
        {
            get => _strain;
            internal set
            {
                if (Set(ref _strain, value))
                    OnChanged(nameof(StrainVisibility));
            }
        }
        public Visibility StrainVisibility => string.IsNullOrEmpty(_strain) ? Visibility.Collapsed : Visibility.Visible;
        public Brush StrainBrush { get => _strainBrush; internal set => Set(ref _strainBrush, value); }
        public string Limit
        {
            get => _limit;
            internal set
            {
                if (Set(ref _limit, value))
                    OnChanged(nameof(LimitVisibility));
            }
        }
        public Visibility LimitVisibility => string.IsNullOrEmpty(_limit) ? Visibility.Collapsed : Visibility.Visible;

        // (Rework N6) Its two sliders, weapons and fuel, 0-100 % of its own full stock in LimitStep steps (its holder's: ours): what
        // its lane asks for. Shown for a base a lane supplies (not a depot, nor an airfield that draws from its port: its port's count).
        internal double WeaponsShare
        {
            get => _weaponsShare;
            set
            {
                if (Set(ref _weaponsShare, value))
                {
                    OnChanged(nameof(WeaponsText));
                    OnChanged(nameof(WeaponsWidth));
                }
            }
        }
        internal double FuelShare
        {
            get => _fuelShare;
            set
            {
                if (Set(ref _fuelShare, value))
                {
                    OnChanged(nameof(FuelText));
                    OnChanged(nameof(FuelWidth));
                }
            }
        }
        internal bool Limited
        {
            get => _limited;
            set
            {
                if (Set(ref _limited, value))
                    OnChanged(nameof(LimitsVisibility));
            }
        }
        public Visibility LimitsVisibility => _limited ? Visibility.Visible : Visibility.Collapsed;
        public string WeaponsText => $"{WeaponsShare * 100:0} %";
        public string FuelText => $"{FuelShare * 100:0} %";
        public double WeaponsWidth => LimitBarWidth * WeaponsShare;
        public double FuelWidth => LimitBarWidth * FuelShare;
        public double LimitWidth => LimitBarWidth;
        public ICommand WeaponsDownCommand { get; internal set; }
        public ICommand WeaponsUpCommand { get; internal set; }
        public ICommand FuelDownCommand { get; internal set; }
        public ICommand FuelUpCommand { get; internal set; }
        // The tooltips, from the rules' constants (Core/Sim/Lanes/LogisticsReadout).
        public string LimitsTip => LogisticsReadout.LimitsTip;
        public string StepDownTip => LogisticsReadout.StepDownTip;
        public string StepUpTip => LogisticsReadout.StepUpTip;
        public string StrainTip => LogisticsReadout.BaseStrainTip;
        public string PriorityTip => LogisticsReadout.PriorityTip;
        public string StocksTip =>
            "Ships refuel and rearm in a friendly port from its stocks; aircraft arm from their airfield's. Naval bases and ports hold weapons and fuel; depots "
            + $"make both and supply the bases over the sea lanes. Each base asks a day a third of what it lacks against its limits, and the merchant fleet "
            + $"carries it by the tonne. Amber: under {FleetList.ShortPercent} % of what the base should hold of it.";

        // Low, Medium, High (Kit/StripStyles.xaml's SegmentItem), for a base a lane supplies itself.
        private List<SwitchChoice> _priorities = new List<SwitchChoice>();
        public List<SwitchChoice> Priorities { get => _priorities; internal set => Set(ref _priorities, value); }
        internal bool HasPriority
        {
            get => _hasPriority;
            set
            {
                if (Set(ref _hasPriority, value))
                    OnChanged(nameof(PriorityVisibility));
            }
        }
        public Visibility PriorityVisibility => _hasPriority ? Visibility.Visible : Visibility.Collapsed;

        // The depot its lane comes from, Change, and the depots to choose from while open.
        public string Source
        {
            get => _source;
            internal set
            {
                if (Set(ref _source, value))
                    OnChanged(nameof(SourceVisibility));
            }
        }
        public Visibility SourceVisibility => string.IsNullOrEmpty(_source) ? Visibility.Collapsed : Visibility.Visible;
        // (The supply row) Change only where the base can really draw from another depot
        // (ConvoysViewModel.CanChooseSource); elsewhere its source said, no button.
        public bool CanChangeSource
        {
            get => _canChangeSource;
            internal set
            {
                if (Set(ref _canChangeSource, value))
                    OnChanged(nameof(SourceChangeVisibility));
            }
        }
        public Visibility SourceChangeVisibility => _canChangeSource ? Visibility.Visible : Visibility.Collapsed;
        public ICommand SourceCommand { get; internal set; }
        public List<ConvoyChoice> Sources
        {
            get => _sources;
            internal set
            {
                if (Set(ref _sources, value))
                    OnChanged(nameof(SourcesVisibility));
            }
        }
        public Visibility SourcesVisibility => _sources.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // ((Rework F2b: shown with a lock) Its settings the player set himself (Core/Sim/BaseOrders.LockNote), or none.
        public string LockNote
        {
            get => _lockNote;
            internal set
            {
                if (Set(ref _lockNote, value))
                    OnChanged(nameof(LockNoteVisibility));
            }
        }
        public Visibility LockNoteVisibility => string.IsNullOrEmpty(_lockNote) ? Visibility.Collapsed : Visibility.Visible;

        internal bool Shown
        {
            get => _shown;
            set
            {
                if (Set(ref _shown, value))
                {
                    OnChanged(nameof(Visibility));
                    OnChanged(nameof(NoneVisibility));
                }
            }
        }
        public Visibility Visibility => _shown ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoneVisibility => _shown ? Visibility.Collapsed : Visibility.Visible;
        // (What its texts were last made from; the clock's minute for its first delivery's hours.)
        internal long Signature = long.MinValue;

        // ((1.0.1 package 7, item 2) The Deliveries block, for a base its own lane supplies: the
        // lane's rhythm, Next, Last three (a bar each: green what arrived, hatched amber what was held back), Held back, Sunk.)
        public const double DeliveryBarMost = 130;
        private LogisticsReadout.DeliveriesReadout _deliveries;
        internal LogisticsReadout.DeliveriesReadout Deliveries
        {
            get => _deliveries;
            set
            {
                _deliveries = value;
                double most = 0;
                var bars = new List<DeliveryBar>();
                if (value != null)
                {
                    foreach (LogisticsReadout.PastDelivery past in value.Last)
                        most = Math.Max(most, past.LoadedT);
                    foreach (LogisticsReadout.PastDelivery past in value.Last)
                    {
                        double width = most > 0 ? DeliveryBarMost * past.LoadedT / most : 0, arrived = past.LoadedT > 0 ? Math.Min(1, past.ArrivedT / past.LoadedT) : 0;
                        bars.Add(new DeliveryBar { Text = past.Text, Tip = past.Tip, ArrivedWidth = Math.Round(width * arrived, 1), HeldWidth = Math.Round(width * (1 - arrived), 1) });
                    }
                }
                DeliveryBars = bars;
                foreach (string name in new[] { nameof(DeliveriesVisibility), nameof(DeliveriesRhythm), nameof(DeliveriesNext), nameof(DeliveriesNone), nameof(DeliveriesNoneVisibility),
                                                nameof(DeliveryBars), nameof(LastVisibility), nameof(HeldShare), nameof(HeldText), nameof(HeldCauses), nameof(HeldTail),
                                                nameof(HeldVisibility), nameof(Sunk), nameof(SunkVisibility) })
                    OnChanged(name);
            }
        }
        public Visibility DeliveriesVisibility => _deliveries != null ? Visibility.Visible : Visibility.Collapsed;
        public string DeliveriesRhythm => _deliveries?.Rhythm ?? "";
        public string DeliveriesNext => _deliveries?.Next ?? "";
        public string DeliveriesNone => _deliveries?.NoneYet ?? "";
        public Visibility DeliveriesNoneVisibility => string.IsNullOrEmpty(_deliveries?.NoneYet) ? Visibility.Collapsed : Visibility.Visible;
        public List<DeliveryBar> DeliveryBars { get; private set; } = new List<DeliveryBar>();
        public Visibility LastVisibility => DeliveryBars.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string HeldShare => _deliveries?.HeldShare ?? "";
        public string HeldText => _deliveries?.HeldText ?? "";
        public string HeldCauses => _deliveries?.HeldCauses ?? "";
        public string HeldTail => _deliveries?.HeldTail ?? "";
        public Visibility HeldVisibility => string.IsNullOrEmpty(_deliveries?.HeldShare) ? Visibility.Collapsed : Visibility.Visible;
        public string Sunk => _deliveries?.Sunk ?? "";
        public Visibility SunkVisibility => string.IsNullOrEmpty(_deliveries?.Sunk) ? Visibility.Collapsed : Visibility.Visible;
        public string DeliveriesTip => "Each delivery's cargo is loaded at its depot as the lane's quality lets it through: what the lane's raids and threats hold back never sails and stays at the depot. "
                                       + "Next is what the lane would bring if it sailed now, so it can still change.";
    }

    // ((Item 2) One of the last three deliveries: "06:50Z · 210 of 260 t", its bar (as wide as its load against the largest of the three), the
    // arrived part green, the held-back part hatched amber; its quality then on hover.)
    public sealed class DeliveryBar
    {
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public double ArrivedWidth { get; internal set; }
        public double HeldWidth { get; internal set; }
    }
}
