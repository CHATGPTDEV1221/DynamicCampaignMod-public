using System.Collections.Generic;
using System.Windows.Input;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q1.0, the Q rules' header) A strip panel's header, the same in every full window and in the Fleet's docked panel
    // (Kit/StripHeader.xaml): the strip's own glyph at 40 px, the title (24 light white), ONE line of context (12, IconGrey), up to five KPI
    // boxes on the right (Kpi) and the panel's tabs under it (the Options window's look, Kit/StripStyles.xaml's TabRow). A panel's view model
    // owns one (IStripPanel.Header) and sets its context and KPIs as its Refresh rebuilds (only what changed is told: Set).
    public sealed class PanelHeader : Observable
    {
        // The most KPI boxes a header holds (the rules: "up to five").
        public const int MostKpis = 5;

        private string _title, _context;

        public PanelHeader(string title, Geometry icon, string context = "", TabStrip tabs = null)
        {
            _title = title;
            Icon = icon;
            _context = context ?? "";
            Tabs = tabs;
            for (int i = 0; i < MostKpis; i++)
                Kpis.Add(new Kpi { Shown = () => OnChanged(nameof(KpisVisibility)) });
        }

        public string Title { get => _title; set => Set(ref _title, value ?? ""); }
        // The strip's line glyph for the panel (StripGlyphs), drawn 40 x 40.
        public Geometry Icon { get; }
        // One line, cut with an ellipsis (its tooltip the whole line).
        public string Context { get => _context; set => Set(ref _context, value ?? ""); }
        // The panel's tabs, or null (no tab row: a 1 px rule under the header instead of the orange one).
        public TabStrip Tabs { get; }
        public Visibility TabsVisibility => Tabs != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RuleVisibility => Tabs == null ? Visibility.Visible : Visibility.Collapsed;
        // Five boxes made once, each hidden until it has a key (Kpi.Fill): the header never rebuilds its row.
        public List<Kpi> Kpis { get; } = new List<Kpi>(MostKpis);
        public Kpi this[int index] => Kpis[index];
        // (Their dark panel only while one of them shows.)
        public Visibility KpisVisibility => Kpis.Exists(k => k.Key.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
    }

    // One KPI box of a header: the key (10, caps), the value (17 bold white), a sub line (10.5); Warn tints it red with a 2 px red underline.
    public sealed class Kpi : Observable
    {
        private string _key = "", _value = "", _sub = "", _tip;
        private bool _warn, _caution;
        // (The key as last given, before its caps.)
        private string _rawKey = "";

        // (Its header told when it shows or hides.)
        internal System.Action Shown;

        public string Key
        {
            get => _key;
            private set
            {
                if (!Set(ref _key, value))
                    return;
                OnChanged(nameof(Visibility));
                Shown?.Invoke();
            }
        }
        public string Value { get => _value; private set => Set(ref _value, value); }
        public string Sub { get => _sub; private set => Set(ref _sub, value); }
        public string Tip { get => _tip; private set => Set(ref _tip, value); }
        public bool Warn { get => _warn; private set => Set(ref _warn, value); }
        // (Amber, below Warn's red: a field over its limit.)
        public bool Caution { get => _caution; private set => Set(ref _caution, value); }
        public Visibility Visibility => _key.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Fills the box (a key of "" hides it). Cheap when nothing changed.
        public void Fill(string key, string value, string sub = "", bool warn = false, string tip = null, bool caution = false)
        {
            // (Put in caps only when it changes: no string made per call.)
            key = key ?? "";
            if (!string.Equals(key, _rawKey, System.StringComparison.Ordinal))
            {
                _rawKey = key;
                Key = key.ToUpperInvariant();
            }
            Value = value ?? "";
            Sub = sub ?? "";
            Warn = warn;
            Caution = caution;
            Tip = tip;
        }

        public void Clear() => Fill("", "");
    }

    // One choice of a segmented switch (Kit/StripStyles.xaml's Segment, 2-4 choices, 22 high, the chosen one orange).
    public sealed class SwitchChoice : Observable
    {
        private bool _on;

        public SwitchChoice(string name, ICommand command, string tip = null, bool on = false)
        {
            _name = name;
            Command = command;
            _tip = tip;
            _on = on;
        }

        private string _tip, _name;
        // ((Rework Q1.8) Set again where a choice asks to be clicked twice: a preset over the player's own settings, "Click again".)
        public string Name { get => _name; internal set => Set(ref _name, value); }
        // ((Rework Q1.3) Set again where what a choice does changes: a lane's escort level, what a raise costs today.)
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        private ICommand _command;
        public ICommand Command { get => _command; internal set => Set(ref _command, value); }
        public bool On { get => _on; set => Set(ref _on, value); }
        // ((1.0.3, B13) Picked but not yet set: StripStyles' PreviewSegment draws it in the orange outline on
        // its tint, the choice in force still lit: a lane's escort level until its Set.)
        private bool _preview;
        public bool Preview { get => _preview; set => Set(ref _preview, value); }
    }

    // A strip panel's view model shown in a strip window or the Fleet's docked panel: its header.
    public interface IStripPanel
    {
        PanelHeader Header { get; }
    }

    // ((Rework Q1.0) The left strip's line glyphs (StrategyBar.xaml's buttons), for the panels' headers at 40 px; parsed once.)
    public static class StripGlyphs
    {
        public const string BellData = "M 11,2 C 7,2 5,5 5,9 L 5,14 L 3,17 L 19,17 L 17,14 L 17,9 C 17,5 15,2 11,2 Z M 9,19 C 9,20.5 10,21 11,21 C 12,21 13,20.5 13,19",
            OrdersData = "M 2,5 L 20,5 L 20,17 L 2,17 Z M 2,5 L 11,12 L 20,5 M 11,14 A 2,2 0 1 1 11,18 A 2,2 0 1 1 11,14",
            CupData = "M 6,3 L 16,3 L 16,8 C 16,12 13,14 11,14 C 9,14 6,12 6,8 Z M 6,5 L 3,5 C 3,9 5,10 6,10 M 16,5 L 19,5 C 19,9 17,10 16,10 M 11,14 L 11,18 M 7,20 L 15,20 L 14,18 L 8,18 Z",
            FrontData = "M 1,15 C 5,8 9,16 13,9 C 15,6 18,8 21,5 M 4,12 L 6,9 M 9,13 L 10,10 M 14,9 L 13,6 M 18,7 L 17,4",
            ShipData = "M 1,14 L 21,14 L 18,19 L 4,19 Z M 5,14 L 5,11 L 14,11 L 14,14 M 8,11 L 8,7 L 11,7 L 11,11 M 9.5,7 L 9.5,3",
            CrateData = "M 3,7 L 11,3 L 19,7 L 19,16 L 11,20 L 3,16 Z M 3,7 L 11,11 L 19,7 M 11,11 L 11,20",
            FactoryData = "M 2,20 L 2,11 L 7,14 L 7,11 L 12,14 L 12,11 L 16,14 L 16,3 L 19,3 L 19,20 Z M 5,17 L 7,17 M 10,17 L 12,17",
            ChartData = "M 2,20 L 20,20 M 4,19 L 4,12 L 7,12 L 7,19 M 10,19 L 10,6 L 13,6 L 13,19 M 16,19 L 16,9 L 19,9 L 19,19";

        private static Geometry _bell, _orders, _cup, _front, _ship, _crate, _factory, _chart;
        public static Geometry Bell => _bell ?? (_bell = Geometry.Parse(BellData));
        public static Geometry Orders => _orders ?? (_orders = Geometry.Parse(OrdersData));
        public static Geometry Cup => _cup ?? (_cup = Geometry.Parse(CupData));
        public static Geometry Front => _front ?? (_front = Geometry.Parse(FrontData));
        public static Geometry Ship => _ship ?? (_ship = Geometry.Parse(ShipData));
        public static Geometry Crate => _crate ?? (_crate = Geometry.Parse(CrateData));
        public static Geometry Factory => _factory ?? (_factory = Geometry.Parse(FactoryData));
        public static Geometry Chart => _chart ?? (_chart = Geometry.Parse(ChartData));
    }

    // ((Rework Q1.3) The map's base glyphs (Map/BaseLayer: the game's anchor and plane), for the panels' base rows; parsed once.)
    public static class BaseGlyphs
    {
        public const string AnchorData = "M 10 8 A 1 1 0 0 0 10 2 M 10 2 A 1 1 0 0 0 10 8 M 6 10 L 9 10 L 9 16 C 7 16 6 16 5 14 L 7 14 L 3 10 L 3 14 C 4 17 6 18 10 18 C 14 18 16 17 17 14 L 17 10 L 13 14 L 15 14 C 14 16 13 16 11 16 L 11 10 L 14 10 L 14 8 L 6 8 L 6 10",
            PlaneData = "M 9.5 2 L 11 4 L 11 7 L 16 12 L 16 14 L 11 14 L 11 15 L 13 17 L 13 18 L 10 18 L 10 16 L 9 16 L 9 18 L 6 18 L 6 17 L 8 15 L 8 14 L 3 14 L 3 12 L 8 7 L 8 4 L 9.5 2";

        private static Geometry _anchor, _plane;
        public static Geometry Anchor => _anchor ?? (_anchor = Geometry.Parse(AnchorData));
        public static Geometry Plane => _plane ?? (_plane = Geometry.Parse(PlaneData));
    }
}
