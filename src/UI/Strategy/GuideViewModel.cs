using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A step of a Flow, or a Legend's chip: a word on a coloured plate.
    public sealed class GuideChip
    {
        public string Text { get; internal set; }
        public Brush Brush { get; internal set; }
        public Visibility ArrowVisibility { get; internal set; } = Visibility.Collapsed;
    }

    // A line of a guide section: a paragraph, a bullet, a legend (a chip and what it means), a flow (chips joined by
    // arrows), a pictogram (an icon as the game draws it, its name and what it does), a numbered step, an example (a boxed
    // case), or a table row (cells; a head row in the accent colour). Each kind shows its own part of the template.
    public sealed class GuideBlock
    {
        internal enum Kinds { Para, Bullet, Legend, Flow, Icon, Step, Example, Row, Head, Action, Sub }
        internal Kinds Kind;
        public string Text { get; internal set; }
        public string Label { get; internal set; }
        // An action (0.22): a button (Label) that does it, and what it does (Text), as Read SITREP 001 again.
        public System.Windows.Input.ICommand Command { get; internal set; }
        public Visibility ActionVisibility => Kind == Kinds.Action ? Visibility.Visible : Visibility.Collapsed;
        // (The new Guide) A heading inside an Encyclopedia entry made of several sections.
        public Visibility SubVisibility => Kind == Kinds.Sub ? Visibility.Visible : Visibility.Collapsed;
        public List<GuideChip> Chips { get; internal set; } = new List<GuideChip>();
        public GuideChip Chip => Chips.FirstOrDefault();
        // A pictogram: its shape, drawn filled on a plate (the map's base symbols) or as a line (the strip's icons).
        public Geometry Glyph { get; internal set; }
        public Brush GlyphFill { get; internal set; }
        public Brush GlyphStroke { get; internal set; }
        public Brush GlyphPlate { get; internal set; }
        public List<string> Cells { get; internal set; } = new List<string>();
        public Visibility ParaVisibility => Kind == Kinds.Para ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BulletVisibility => Kind == Kinds.Bullet ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LegendVisibility => Kind == Kinds.Legend ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FlowVisibility => Kind == Kinds.Flow ? Visibility.Visible : Visibility.Collapsed;
        public Visibility IconVisibility => Kind == Kinds.Icon ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StepVisibility => Kind == Kinds.Step ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ExampleVisibility => Kind == Kinds.Example ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RowVisibility => Kind == Kinds.Row || Kind == Kinds.Head ? Visibility.Visible : Visibility.Collapsed;
        public FontWeight RowWeight => Kind == Kinds.Head ? FontWeight.Bold : FontWeight.Normal;
        public Brush RowBrush => Kind == Kinds.Head ? Accent : Plain;
        public string Cell0 => Cells.ElementAtOrDefault(0) ?? "";
        public string Cell1 => Cells.ElementAtOrDefault(1) ?? "";
        public string Cell2 => Cells.ElementAtOrDefault(2) ?? "";
        public string Cell3 => Cells.ElementAtOrDefault(3) ?? "";

        private static readonly Brush Accent = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));
        private static readonly Brush Plain = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8));
    }

    // A part of an Encyclopedia entry: its title and its lines.
    public sealed class GuideSection
    {
        public string Title { get; internal set; }
        public List<GuideBlock> Blocks { get; internal set; }
    }

    // A row of the left column: a numbered topic, or the Encyclopedia with its magnifier.
    public sealed class GuideTopic
    {
        public PanelTab Tab { get; internal set; }
        public string Number { get; internal set; } = "";
        public Visibility NumberVisibility => Number.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SearchVisibility => Number.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // The Guide panel. (The new Guide, rewritten from scratch: short pages with pictures and examples, the in-depth part a
    // searchable encyclopedia, one text for everyone, the full text after package P.) Nine topics in a left column, each one page (GuidePages.cs),
    // then the Encyclopedia (GuideEncyclopedia.cs): this file's text, every figure and every limit, by entry. Nothing is made until it is first shown.
    public sealed partial class GuideViewModel : ViewModel
    {
        private const int TopicCount = 9;

        private static readonly Brush Green = Solid(0x4C, 0xD9, 0x64), Amber = Solid(0xF0, 0xA0, 0x30), Red = Solid(0xE0, 0x50, 0x48),
            Blue = Solid(0x4A, 0x90, 0xE2), Sky = Solid(0x8C, 0xD8, 0xFF), Grey = Solid(0x94, 0x9A, 0xA1), Orange = Solid(0xE0, 0x70, 0x50),
            White = Solid(0xE8, 0xE8, 0xE8);

        private static Brush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        // The game's shapes (the strip's icons, the map's base symbols: StrategyBar.xaml, UI/Map/BaseLayer) and a few marks.
        private const string Bell = "M 11,2 C 7,2 5,5 5,9 L 5,14 L 3,17 L 19,17 L 17,14 L 17,9 C 17,5 15,2 11,2 Z M 9,19 C 9,20.5 10,21 11,21 C 12,21 13,20.5 13,19",
            Chart = "M 2,20 L 20,20 M 4,19 L 4,12 L 7,12 L 7,19 M 10,19 L 10,6 L 13,6 L 13,19 M 16,19 L 16,9 L 19,9 L 19,19",
            Ship = "M 1,14 L 21,14 L 18,19 L 4,19 Z M 5,14 L 5,11 L 14,11 L 14,14 M 8,11 L 8,7 L 11,7 L 11,11 M 9.5,7 L 9.5,3",
            Crate = "M 3,7 L 11,3 L 19,7 L 19,16 L 11,20 L 3,16 Z M 3,7 L 11,11 L 19,7 M 11,11 L 11,20",
            Factory = "M 2,20 L 2,11 L 7,14 L 7,11 L 12,14 L 12,11 L 16,14 L 16,3 L 19,3 L 19,20 Z M 5,17 L 7,17 M 10,17 L 12,17",
            Envelope = "M 2,5 L 20,5 L 20,17 L 2,17 Z M 2,5 L 11,12 L 20,5 M 11,14 A 2,2 0 1 1 11,18 A 2,2 0 1 1 11,14",
            Eye = "M 1,11 C 5,4 17,4 21,11 C 17,18 5,18 1,11 Z M 11,8 A 3,3 0 1 1 11,14 A 3,3 0 1 1 11,8",
            Cup = "M 6,3 L 16,3 L 16,8 C 16,12 13,14 11,14 C 9,14 6,12 6,8 Z M 6,5 L 3,5 C 3,9 5,10 6,10 M 16,5 L 19,5 C 19,9 17,10 16,10 M 11,14 L 11,18 M 7,20 L 15,20 L 14,18 L 8,18 Z",
            Sliders = "M 3,6 L 19,6 M 3,11 L 19,11 M 3,16 L 19,16 M 7,4 L 7,8 M 14,9 L 14,13 M 9,14 L 9,18",
            Book = "M 11,6 C 8,4 5,4 2,5 L 2,18 C 5,17 8,17 11,19 C 14,17 17,17 20,18 L 20,5 C 17,4 14,4 11,6 Z M 11,6 L 11,19",
            Ruler = "M 2,16 L 16,2 L 20,6 L 6,20 Z M 5,13 L 7,15 M 8,10 L 10,12 M 11,7 L 13,9",
            Pen = "M 3,19 L 4,15 L 15,4 L 18,7 L 7,18 Z",
            Anchor = "M 10 8 A 1 1 0 0 0 10 2 M 10 2 A 1 1 0 0 0 10 8 M 6 10 L 9 10 L 9 16 C 7 16 6 16 5 14 L 7 14 L 3 10 L 3 14 C 4 17 6 18 10 18 C 14 18 16 17 17 14 L 17 10 L 13 14 L 15 14 C 14 16 13 16 11 16 L 11 10 L 14 10 L 14 8 L 6 8 L 6 10",
            Plane = "M 9.5 2 L 11 4 L 11 7 L 16 12 L 16 14 L 11 14 L 11 15 L 13 17 L 13 18 L 10 18 L 10 16 L 9 16 L 9 18 L 6 18 L 6 17 L 8 15 L 8 14 L 3 14 L 3 12 L 8 7 L 8 4 L 9.5 2",
            Crane = "M 2 9 L 2 1.5 L 8.5 1.5 M 2 4 L 4.5 1.5 M 7 1.5 L 7 5 M 5.5 5 L 8.5 5",
            Depot = "M 1.5 1.5 L 8.5 1.5 L 8.5 8.5 L 1.5 8.5 Z M 1.5 1.5 L 8.5 8.5 M 8.5 1.5 L 1.5 8.5",
            Circle = "M 11,2 A 9,9 0 1 1 11,20 A 9,9 0 1 1 11,2",
            Arrow = "M 2,11 L 19,11 M 13,5 L 19,11 L 13,17",
            Diamond = "M 11,2 L 20,11 L 11,20 L 2,11 Z",
            Dot = "M 11,7 A 4,4 0 1 1 11,15 A 4,4 0 1 1 11,7";

        public TabStrip Tabs { get; }
        public List<GuideTopic> Topics { get; }
        public GuideTopic Library { get; }
        public GuideEncyclopedia Encyclopedia { get; }
        // (0.22: "Pause when the Guide opens") Said at the left column's foot; as the clock is:
        // the player may run it again while reading (Space). Set by CampaignUI.GuideClock while the Guide is open.
        private bool _clockRunning;
        internal bool ClockRunning
        {
            get => _clockRunning;
            set
            {
                if (_clockRunning == value)
                    return;
                _clockRunning = value;
                OnChanged(nameof(ClockNote));
            }
        }
        private readonly bool _guest;
        public string ClockNote => _guest ? "The host controls time. Opening the Guide does not pause the campaign."
            : _clockRunning ? "The clock is running (Space pauses it)."
            : "The clock is paused while you read; it runs again when you close the Guide, if it was running.";

        private bool _opened;
        private int _shown;
        private readonly GuidePage[] _pages = new GuidePage[TopicCount];
        private readonly System.Windows.Input.ICommand _readSitrep;

        // The page shown; made when first asked for, once the Guide has been opened.
        public GuidePage Page
        {
            get
            {
                if (!_opened)
                    return GuidePage.Empty;
                return _pages[_shown] ?? (_pages[_shown] = MakePage(_shown));
            }
        }

        internal bool LibraryShown => Library.Tab.Chosen;
        public Visibility PageVisibility => LibraryShown ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LibraryVisibility => LibraryShown ? Visibility.Visible : Visibility.Collapsed;

        // `readSitrep`: the opening SITREP read again (CampaignUI.ReadSitrep), from the First hour. `campaign` and `playerSideId`
        // (0.25): the campaign's own words (its "texts") and the player's side, for what is true of one war only; without them
        // the generic text.
        internal GuideViewModel(System.Action readSitrep = null, CampaignDefinition campaign = null, string playerSideId = null, System.Func<Core.State.CampaignState> state = null, bool guest = false)
        {
            _guest = guest;
            _campaign = campaign ?? new CampaignDefinition();
            _stateOf = state;
            _player = playerSideId ?? (_campaign.sides.Count > 0 ? _campaign.PlayerSide(null).id : null);
            _readSitrep = Command("Read SITREP 001", () => readSitrep?.Invoke());
            Tabs = new TabStrip(TopicNames.Concat(new[] { ("Encyclopedia", "every rule and figure") }).ToArray());
            Topics = Tabs.Items.Take(TopicCount).Select((tab, i) => new GuideTopic { Tab = tab, Number = $"{i + 1}" }).ToList();
            Library = new GuideTopic { Tab = Tabs.Items[TopicCount] };
            Encyclopedia = new GuideEncyclopedia(Entries, () => Tabs.Chosen?.Invoke());
            Tabs.Chosen += Show;
        }

        public override void Refresh() { }

        // The panel opened: what it shows is made now, not with the campaign screen.
        internal void Opened()
        {
            if (_opened)
                return;
            _opened = true;
            Show();
        }

        private void Show()
        {
            if (LibraryShown)
            {
                if (_opened)
                    Encyclopedia.Load();
            }
            else
            {
                _shown = Tabs.Items.FindIndex(tab => tab.Chosen);
                OnChanged(nameof(Page));
            }
            OnChanged(nameof(PageVisibility));
            OnChanged(nameof(LibraryVisibility));
        }

        // A card's link, a See also: the Encyclopedia on that entry.
        private void OpenEntry(string title)
        {
            Encyclopedia.Open(title);
            Tabs.Choose(Library.Tab);
        }

        // --- Building blocks ---------------------------------------------------------------------------------

        // (0.25) A line may be none (null: a campaign text left out) or several (a list: the ranks' flows).
        private static GuideSection S(string title, params object[] blocks) => new GuideSection { Title = title, Blocks = Flat(blocks) };
        private static GuideSection W(string title, params object[] blocks) => S(title, blocks);

        // (Anything else is a mistake in the Guide's code, said at once.)
        private static List<GuideBlock> Flat(object[] blocks) =>
            blocks.SelectMany(b => b == null ? new GuideBlock[0] : b is GuideBlock one ? new[] { one }
                    : b is IEnumerable<GuideBlock> many ? many : throw new System.ArgumentException($"A guide line must be a GuideBlock, a list of them or none, not {b.GetType().Name}."))
                .Where(b => b != null).ToList();

        private readonly CampaignDefinition _campaign;
        private readonly string _player;
        // ((1.0.1, the war will's scale) The campaign loaded, when there is one: its war will's top, starts, pressure and
        // talks as the save has them (a campaign begun on 400 its own), else the campaign's.)
        private readonly System.Func<Core.State.CampaignState> _stateOf;
        private Core.State.CampaignState _state => _stateOf?.Invoke();

        private bool SaveRules => _state != null && Core.Sim.WarWill.On(_state);
        private double WillTop => SaveRules ? Core.Sim.WarWill.Scale(_state) : WarWillDefinition.Most;
        private double WillPressure => SaveRules ? Core.Sim.WarWill.PressureAt(_state) : _campaign.warWill.pressureAt;
        private double WillTalks => SaveRules ? Core.Sim.WarWill.TalksAt(_state) : _campaign.warWill.talksAt;
        private double WillStart(string side) => SaveRules ? Core.Sim.WarWill.StartOf(_state, side) : _campaign.warWill.StartOf(side);

        // --- The campaign's own words (0.25: campaign.json "texts") -------------------------------------------

        // A text of the campaign's by key, else the generic `fallback`; "{name}" in it is `values`' pair of that name.
        private string Tx(string key, string fallback, params (string Name, string Value)[] values) => _campaign.Text(key, fallback, values);

        // The campaign's text with a prefix and a suffix, or nothing where it has none.
        private string Opt(string key, string prefix = "", string suffix = "") => _campaign.Text(key, "") is string t && t.Length > 0 ? prefix + t + suffix : "";

        // A paragraph, or none where the campaign has no text for it.
        private GuideBlock PT(string key) => _campaign.Text(key, "") is string t && t.Length > 0 ? P(t) : null;

        // An example, or none where the campaign has none.
        private GuideBlock Ex(string key) => _campaign.Text(key, "") is string t && t.Length > 0 ? E("Example", t) : null;

        // The depots the player's side starts with, as the Depots legend names them.
        private string DepotsText()
        {
            List<string> depots = _campaign.bases.Where(b => b.depot && b.side == _player).Select(b => b.name).ToList();
            return (depots.Count > 0 ? "Yours: " + string.Join(", ", depots) + ". " : "") + "They make fuel and weapons every day for the sea lanes.";
        }

        // The spy ship of the battles (campaign.json "spyShips"), by the nation it sails for; none where the campaign has none.
        // (None either where it sails for the player's own side: SpyShips never spawns that.)
        private GuideBlock SpyShipLine() => _campaign.spyShips == null || _campaign.spyShips.side == _player ? null
            : B($"A {Core.Sim.Story.Adjective(_campaign.spyShips.nation)} spy ship (an AGI) may shadow a battle near a shipping lane, 10 to 25 nm off, slow, its radars on. "
                + "It doesn't keep the battle going. Sinking it pays a merchant's worth.");

        // The player's ranks (campaign.json "ranks"), lowest first.
        private List<RankDefinition> Ranks() =>
            _player != null && _campaign.ranks != null && _campaign.ranks.TryGetValue(_player, out List<RankDefinition> ranks) ? ranks : new List<RankDefinition>();

        private static string Renown(int renown) => renown.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

        // "1,200, 3,000, 5,500, 8,000 and 11,000": what each rank after the first needs.
        private string RenownSteps() => Core.Sim.Story.Join(Ranks().Skip(1).Select(r => Renown(r.renown)));

        // The ranks as flows of three: the first grey, the last two amber and green, the rest blue.
        private List<GuideBlock> RankFlows()
        {
            List<RankDefinition> ranks = Ranks();
            var rows = new List<GuideBlock>();
            for (int i = 0; i < ranks.Count; i += 3)
                rows.Add(F(ranks.Skip(i).Take(3).Select((r, k) =>
                {
                    int n = i + k;
                    return (r.name, n == 0 ? Grey : n == ranks.Count - 1 ? Green : n == ranks.Count - 2 ? Amber : Blue);
                }).ToArray()));
            return rows;
        }

        private static GuideBlock P(string text) => new GuideBlock { Kind = GuideBlock.Kinds.Para, Text = text };
        private static GuideBlock B(string text) => new GuideBlock { Kind = GuideBlock.Kinds.Bullet, Text = text };
        private static GuideBlock N(int n, string text) => new GuideBlock { Kind = GuideBlock.Kinds.Step, Label = $"{n}", Text = text };
        private static GuideBlock E(string title, string text) => new GuideBlock { Kind = GuideBlock.Kinds.Example, Label = title, Text = text };
        private static GuideBlock T(params string[] cells) => new GuideBlock { Kind = GuideBlock.Kinds.Row, Cells = cells.ToList() };
        private static GuideBlock TH(params string[] cells) => new GuideBlock { Kind = GuideBlock.Kinds.Head, Cells = cells.ToList() };
        private static GuideBlock A(string button, System.Windows.Input.ICommand command, string text) =>
            new GuideBlock { Kind = GuideBlock.Kinds.Action, Label = button, Command = command, Text = text };
        private static GuideBlock L(string chip, Brush brush, string meaning) =>
            new GuideBlock { Kind = GuideBlock.Kinds.Legend, Text = meaning, Chips = { new GuideChip { Text = chip, Brush = brush } } };

        private static GuideBlock F(params (string Text, Brush Brush)[] steps) => new GuideBlock
        {
            Kind = GuideBlock.Kinds.Flow,
            Chips = steps.Select((s, i) => new GuideChip { Text = s.Text, Brush = s.Brush, ArrowVisibility = i > 0 ? Visibility.Visible : Visibility.Collapsed }).ToList(),
        };

        // An icon drawn as a line (the strip's), in `colour`.
        private static GuideBlock I(string glyph, Brush colour, string label, string text) => new GuideBlock
        {
            Kind = GuideBlock.Kinds.Icon, Glyph = Geometry.Parse(glyph), GlyphStroke = colour, Label = label, Text = text,
        };

        // A base symbol as the map draws it: filled, on its side's plate.
        private static GuideBlock Sym(string glyph, Brush plate, string label, string text) => new GuideBlock
        {
            Kind = GuideBlock.Kinds.Icon, Glyph = Geometry.Parse(glyph), GlyphFill = White, GlyphPlate = plate, Label = label, Text = text,
        };

        // --- Basics ------------------------------------------------------------------------------------------
        // (Rewritten from the rules sheets: one rule said once, in the entry it belongs to; the figures in tables.)

        // (`readSitrep`: the clock's Read SITREP 001.)
        private List<GuideSection> Basics(System.Windows.Input.ICommand readSitrep) => new List<GuideSection>
        {
            S("This war",
                P(Tx("guideWar", "The war has begun. You command your side's fleets and the aircraft at its bases.")),
                PT("guideWarTask"),
                E("What makes it different", "Every meeting with the enemy is a real Sea Power battle, with the ships, aircraft, fuel and missiles "
                  + "the campaign gives them. What you lose there is lost for good."),
                B("Between battles everything moves by the campaign's own figures: the map, the land war, supply and the enemy's plans.")),
            S("The clock",
                F(("Give orders", Blue), ("Time runs", Grey), ("Contact", Amber)),
                F(("Contact screen", Amber), ("Battle", Red), ("Report", Green)),
                P("The map runs at the game's time compression, x1 to x3000, top right. Space pauses and runs it. Every time is GMT, written Z (13:00Z)."),
                B("A new campaign opens paused with its situation report, SITREP 001. So does a campaign loaded, or back from a battle."),
                B("It always stops for a contact, two groups met to merge, a peace offer and a paper to read. It also stops when an order of yours ends, for an award (unless award windows are off), "
                  + "a career paper, a war-will threshold and the war decided."),
                B("Other news stops it as you choose in Options, Clock and alerts. After a pause it runs again at the speed it last ran, or the one set there."),
                B("The PAUSED line under the top bar says why it stopped; click it to see where."),
                B("The Guide pauses it while open, and lets it run again when closed if it ran before."),
                B("Bases pay their income at 00:00Z and depots make their stocks once a day. Each sea lane delivers every 5 to 7 hours."),
                A("Read SITREP 001", readSitrep, "The opening situation report again, as it was sent (also in Messages).")),
            S("The left strip",
                P("Four groups, COMMAND, WAR, FORCES and MAP, then Options, Encyclopedia and Guide at its foot."),
                I(Bell, White, "Messages", "Everything that happened, by category. The badge counts what you haven't read."),
                I(Envelope, White, "Admiralty", "Orders, Command and Commanders: your orders, the chain of command and its people. The badge counts the offers waiting."),
                I(Eye, White, "Intelligence", "CONTACTS, REPORTS, SATELLITES and ORDER OF BATTLE."),
                I(Cup, White, "Victory", "Objectives, Losses, Kills, Honours and Battles, with both sides' war will."),
                I(Arrow, White, "Fronts", "The land war: its fronts, corps and divisions."),
                I(Ship, White, "Fleet", "Ships and Aircraft: every one of yours, with fuel and ammunition. In Career, Your command first: what takes your orders; Fly home brings a detachment back to its squadron."),
                I(Crate, White, "Logistics", "Sea lanes, Bases, Depots, Airlifts and Fleet needs."),
                I(Factory, White, "Shipyard", "Ships, Aircraft and Amphibious to order. A small orange square: you have the points for a ship and nothing on order."),
                I(Chart, White, "Economy", "Points, income and payments."),
                I(Ruler, White, "Map tools", "DRAW, LAYERS and INTEL: the drawing tools and what the map shows."),
                I(Sliders, White, "Options", "Clock and alerts, Display, Battles, Saves and log."),
                I(Book, White, "Encyclopedia", "The game's own encyclopedia of units."),
                I(Book, White, "Guide", "This guide.")),
            S("The top bar",
                P("Its cards open the same windows as the left strip."),
                L("Your portrait", Sky, "The Service Record: your record, posts and medals."),
                L("Shipyard tier", Grey, "As Theatre Commander, beside your portrait: the tier your renown has reached and what the next one needs (Ranks and renown)."),
                L("War will", Grey, "The rope: both sides' war will; a click opens Victory."),
                L("AT SEA", Grey, "Fleet."),
                L("SUPPLY", Grey, "Logistics."),
                L("FRONTS", Grey, "Fronts."),
                L("COMMAND", Grey, "SECTOR in Career. Red with raids inbound or bases threatened by the land war; a click shows the most urgent on the map, else opens Messages."),
                L("YARD", Grey, "The Shipyard, with your points."),
                L("The bell", Grey, "Messages."),
                L("FAST-FORWARD", Sky, "Let the days pass (Fast-forward)."),
                L("FLASH", Amber, $"Under the bar: the most urgent alert of the last {Num(Core.Sim.TopBarView.FlashHours)} hours; a click shows it."),
                L("PAUSED", Grey, "Under the bar: why the clock stopped; a click shows it."),
                L("LESSON", Amber, "In the tutorial: why a click waits for a later lesson (The tutorial)."),
                L("OFFER TERMS", Green, "Your peace offer, while the talks allow one.")),
            S("The bottom bar",
                P("It shows what you selected, a group, a flight or a base, with its figures and its buttons."),
                L("MISSION", Sky, "The MISSION panel: missions and rules for a group at sea or a flight."),
                L("RTB", Sky, "A flight: back to its home field, or the nearest it can reach; a carrier's, back aboard her."),
                L("DETAILS", Grey, "The task force panel or the flight panel."),
                L("PORT", Grey, "The base screen: Fleet, Air, Base, Stocks, Defences, Refits (at a fleet base) and Command. An airfield has no Fleet tab."),
                L("AIR OPS", Grey, "Arm and launch aircraft at an airfield, or from a carrier at sea."),
                L("WEATHER", Grey, "The weather panel."),
                L("FORMATIONS", Grey, "The Formation Manager: every group of yours at sea and flight in the air; in Career your command first (ringed), then the allied ones.")),
            S("On the map",
                Sym(Anchor, Blue, "Naval base, port", "Ships berth, refuel, rearm and repair here. A smaller symbol is a minor port."),
                Sym(Plane, Blue, "Airfield", "Squadrons are based here. Beside its port it shares the port's symbol: double-click the plane for its AIR OPS."),
                Sym(Crane, Blue, "Shipyard (badge)", "Where the ships you order join your side: each of your fleets' bases (Join at in the Shipyard panel). Aircraft join at the airfield by it."),
                Sym(Depot, Blue, "Depot (badge)", "Makes fuel and weapons for the sea lanes. A base can carry both badges."),
                I(Dot, Blue, "Named convoy", "A convoy the Admiralty ordered (enemy convoys you know of in red)."),
                I(Diamond, Red, "Enemy contact", "Where an enemy group is, or was last seen; it fades as it ages."),
                P("The map is the game's globe. Blue is yours, red the enemy's. Outside the theatre the world is darkened. Fog covers the sea none of your sensors watch: half clear where only an air radar reaches."),
                P("Zoomed out, the names of bases and groups fade (Options, Display sets their size), and the land war's plates merge into corps, armies and fronts: see Land unit plates."),
                P("Map tools, LAYERS: Fog of war, Sectors, Fleet areas, Command flags, Land tint, Rail, Order areas, Other commands, Convoys, Day and night, and Weather, which opens the weather panel. "
                  + "INTEL: Datums & cones, ESM, Report areas, Satellite passes, Reckoning arrows, Horizon ring, Land plans."),
                B("All are on at first but Sectors, Fleet areas, Day and night, Weather and Satellite passes. Point at a switch for what it shows; your choice is kept for every campaign.")),
            S("Keys and mouse",
                L("Drag, wheel", Grey, "Drag the map to turn the globe; the mouse wheel zooms."),
                L("Space", Grey, "Pause or run the clock; not while a contact, a paper or the war's end holds it (it says why). It stops a fast-forward too."),
                L("Esc", Grey, "Closes a menu or a tool, stops a fast-forward; else the game's menu, with Save and Load."),
                L("Right-click", Sky, "With a group or flight selected: the sea sets a course, another group of yours opens its orders menu, your own unit its own menu."),
                L("Shift + right-click", Sky, "Adds a waypoint after the last."),
                L("Click again", Grey, "On the selected symbol where others share its spot: selects the next one there, the base too."),
                L("Double-click", Grey, "A group of yours: its DETAILS. A base: its base screen. The plane by a port: that airfield's AIR OPS."),
                L("Enter", Grey, "On a contact screen of your commanders' groups: Leave to commander."),
                I(Ruler, White, "Drawing tools", "Map tools, DRAW: Ruler (Shift chains), Range ring, Marker, Area, Text, Eraser, Clear all. Saved with the campaign.")),
            S("Weather",
                P("WEATHER in the bottom bar, or Weather in Map tools, LAYERS, opens the weather panel: its layers, what to show on the map, storm tracking and a timeline 72 hours on. It is read once a game hour and works alike for both sides."),
                TH("On the map", "What it does", "", ""),
                T("A typhoon, or sea state 8+", "Carriers' decks close: no launch, no landing"),
                T("A typhoon", "Airfields close; flights bound there divert"),
                T("Sea state 7+", "Patrol craft stay in port"),
                T("Patrol craft (under 1,200 t)", "25 kn at sea state 5, 15 at 6, 8 at 7+"),
                T("Escorts, small amphibs, auxiliaries", "22 kn at sea state 7, 15 at 8+"),
                T("Carriers, ships of 20,000 t or more, landing and replenishment ships of 10,000 t or more", "18 kn at sea state 8+"),
                T("Fog", "Aircraft searching for ships see 60 %"),
                T("Heavy rain, thunderstorms", "Radar at 85 %"),
                T("Sea state 6+ at the target", "Sonar 70 %; a surfaced submarine 60 % on radar"),
                TH("In auto-resolve", "", "", ""),
                T("Fog", "Air search and the eye at 2/3"),
                T("Sea state 5 or 6", "Sonar and craft under 1,000 t at 2/3"),
                T("Sea state 7+", "Half, and helicopters stay on deck"),
                T("Sea state 8+", "No deck launches anything"),
                B("A group sails at its slowest ship's cap. Submerged submarines have none.")),
            S("Words used here",
                L("Task force", Blue, "Ships of yours that sail together (also called a group). Enemy ones are groups or contacts."),
                L("Flight", Blue, "Aircraft of yours in the air, launched together."),
                L("Squadron", Blue, "Aircraft of a type based at an airfield, ready to be launched as flights."),
                L("Depot", Green, "A base that makes fuel and weapons for the sea lanes (the crossed-box badge)."),
                L("Fleet base", Green, "The home port of one of your fleets (Admiralty, Command): the one place a ship is refitted."),
                L("Fit", Blue, "A ship's weapons: a named fit of her class, or one of your own made in the weapons editor."),
                L("Points", Amber, "What your side spends: ships, aircraft, refits, base defences, tonnage, escorts, airlifts."),
                L("Renown", Amber, "As Theatre Commander, what opens the Shipyard's tiers."),
                L("Promotion points", Amber, "In Career, what raises your rank."),
                L("Value", Amber, "What a unit is worth in the score: its price.")),
            W("Glossary",
                TH("Term", "Meaning", "Term", "Meaning"),
                T("AAW", "Anti-air warfare", "Bingo", "Just enough fuel left to get home"),
                T("ASuW", "Anti-surface warfare", "CAP", "Combat air patrol: fighters orbiting a point"),
                T("ASW", "Anti-submarine warfare", "Sortie", "Send a task force out of port"),
                T("RTB", "Return to base", "Battalion", "A landing unit in landing ships; 5 make a division"),
                T("Z", "GMT: every time in the campaign", "SITREP", "Situation report"),
                T("DTG", "Date-time group: 041300ZJUN85", "OPORDER", "Operation order"),
                T("CVBG", "Carrier battle group", "CTG", "Commander of a task group"),
                T("AOE, AO, AE", "Fuel and weapons, fuel, weapons ships", "LHA, LPD, LST", "Landing ships"),
                T("Datum", "Where something was seen, not what", "ESM", "Listening for radars"),
                T("EMCON", "Your radars on or off", "AGI", "A spy ship")),
            S("Options and saves",
                L("Clock and alerts", Grey, "For each event, whether the clock pauses and a fast-forward stops (LAST: when it last did), and the speed the clock runs at after a pause. Last stops lists the latest."),
                L("Display", Grey, "The interface scale, the size of the portraits and the map labels, and Show award windows (each medal as its citation, the clock waiting). What the map shows is in Map tools, LAYERS."),
                L("Battles", Grey, "End a battle when it's decided (2 minutes on), Disable friendly AI in battle (you command every allied unit in the battles you play), and EMCON default: your groups' radars on the campaign map, Full or Off."),
                L("Saves and log", Grey, "The autosave and how often, and what goes into the log for a bug report."),
                B("Esc opens the game's menu: Save and Load are there. Everything is saved, at any minute."),
                B("An autosave comes every 24 hours of campaign time, or 3, 6 or 12, and before and after every battle. Within 5 real minutes of another save it waits out the 5 minutes. The newest three are kept.")),
            S("Limitations",
                B("You give land units no orders outside beach and port battles."),
                B("The enemy plays by simpler rules than yours in places: see The enemy."),
                B("Only battles are played in the game's engine. Strikes on bases, lane attacks and the land war are worked out on the map."),
                B("Airfields stand only in a played battle, never in auto-resolve."),
                B("Stand-off missiles in flight on the map can't be intercepted: only the base's SAM sites fire at them as they arrive."),
                B("In Career, allies in your battle take requests, never orders, and only their surface groups take them. None can be handed over to you during a battle."),
                B("Aircraft land and refuel only with their own side in a battle: yours not on an ally's deck or field, theirs not on yours. One of yours short of fuel with no field of your own in reach flies for home and may be lost."),
                B("Only the allies' missiles, torpedoes and depth charges are held clear of your units, not their guns, SAMs, bombs or rockets: see Allied forces in battle.")),
            S("The tutorial",
                P("The campaign Black Sea 1985 Tutorial: First Command teaches the game in 14 short lessons, about an hour, with NATO's squadron in the Black Sea. Each lesson opens only what it needs."),
                L("The lesson card", Amber, "Bottom right: LESSON n OF 14, the lesson, and YOUR TASK, ticked as you do it. Drag it by its header; Hide folds it to one line, Show opens it again."),
                L("LESSON", Amber, "A click on something no lesson has opened yet is refused: the orange line under the top bar names the lesson that opens it and repeats your task."),
                B("What a lesson opens stays open. Always open: Options, the Guide, the Encyclopedia and Messages, looking at any unit or base, saving and loading, the pause menu, the whole contact flow and the papers."),
                // ((Tutorial) WEATHER and the map tools open from lesson 1; the Formation Manager shut until Free play.)
                B("Open from lesson 1: WEATHER, and the map tools with LAYERS, INTEL and DRAW."),
                B("Locked until Free play: FAST-FORWARD, Fleet, Economy, the Formation Manager and anything no lesson opens, an order from inside an open window too (the EMCON default in Options)."),
                B("While the lessons run the enemy only defends: it attacks nothing, its aircraft stay on the ground and its fronts stand still. The Admiralty offers nothing but what a lesson raises."),
                B("A unit a lesson needs lost: that part is skipped, and the card says so. There is no skipping a lesson."),
                // ((1.0.1 package 5, item 13: ammunition always available in the tutorial) Sim/TutorialStocks.)
                B("Your bases never run short of ammunition or fuel in the tutorial: whatever you arm, rearm or refit, the stock is there."),
                L("Free play", Green, "The last page's button ends the lessons: the enemy wakes, on Easy, its fronts attack and its aircraft fly again; offers and FAST-FORWARD open, and nothing is locked.")),
        };

        // --- Command -----------------------------------------------------------------------------------------

        private List<GuideSection> CommandSections() => new List<GuideSection>
        {
            S("Theatre Commander and Career",
                P("You choose how to fight the war on the start screen: THEATRE COMMANDER or CAREER where the campaign offers it, and a Difficulty (see Difficulty)."),
                L("Theatre Commander", Blue, $"Every force on your side is yours to order. Your title is {RankName(4)} from the start; renown opens the Shipyard's tiers."),
                L("Career", Amber, "You hold one post, and your rank decides it. Forces outside it are read only: their commanders run them."),
                CareerPosts(),
                P($"In Career, promotion points raise your rank at {PromotionSteps()}, each after a few days served in the rank: {Core.Sim.Promotions.DaysInRank(1)} days as {RankName(0)}, "
                  + $"then {Core.Sim.Promotions.DaysInRank(2)} to {Core.Sim.Promotions.DaysInRank(Core.Sim.Awards.PromotionPoints.Length - 1)} (the top bar says when). Awards, Admiralty orders and rescues earn them."),
                B("Two numbers count in Career: points, your side's to spend, and promotion points, your own for rank. A battle's report shows both: POINTS and PROMOTION."),
                B("Only the theatre post buys ships, aircraft, tonnage and airlift flights. Every other post asks its superior: see Career requests."),
                B($"Convoys need a sector post, Assign to sector a fleet post. A {RankName(0)} can't split his task force. MISSION, RTB and Land at… show only for units in your command.")),
            S("Your commander",
                P("NEXT: YOUR COMMANDER on the start screen opens his setup: Commander name, a portrait, his Navy and Rank, his Branch and his Character, one strength and one flaw."),
                B($"Branch: Surface Warfare, Naval Aviator, Submariner or ASW Specialist. Your units of that kind fight one crew step better; in auto-resolve that is {Num(100 * Core.Sim.PlayerCrew.StepShare)} % more on their hits."),
                B("Use my pictures for the other commanders, under Your pictures: each commander of your side gets one of your own pictures at random (never yours) and keeps it. A picture taken out of My portraits gives the navy's portrait back."),
                B("As Theatre Commander, START CAMPAIGN begins the war."),
                B("In Career, Next: Orders picks your post, with its command and Budget. Next: Force opens the Task Force Builder: BUILDER buys ships within the Budget, WEAPONS sets their rounds. TAKE COMMAND begins the war.")),
            S("Commanders",
                P("Every task force, base, sector, fleet and theatre has a commander, with a portrait, a record and traits. Traits bear on his decisions (and a Media personality's win lifts war will)."),
                B("Experience: +1 a battle won, +1 for every 24 hours a task force spends on Guard a base, Cover a lane or Escort, +1 per 10,000 t of the enemy sunk, -1 a capital ship lost. Seasoned at 5, Veteran at 12; you may give a Veteran under you one trait."),
                P("Admiralty, Command draws the chain: the theatre on top, a column for each fleet with its sectors under it, and on each card its task forces as lines. A card's control reads YOU, DIRECT, DELEGATED, YOUR STANCE, VACANT or OUTSIDE."),
                B("Click a card or a task force's line for its commander and steering: CONTROL, STANCE, PRIORITIES and CALL ME FOR. PRESETS sets them all: All direct control, Release bases, Release sectors or Release everything; as Theatre Commander the start screen's "
                  + "'At the start, commanders run' (Nothing, Bases, Sectors, Everything) sets the first."),
                B("Drag a task force's line onto another sector's card to put it under that sector (Assign to sector in MISSION does the same)."),
                // ((1.0.5 package C) Their successes told, the Situation tab: AlliedSuccesses, AdmiraltySituation. Rewritten in place: the section is at its 16 blocks.)
                B("Commanders run what you release to them, and call you for what you ask. A group you give a direct order is yours again. "
                  + "What they achieve comes to you as quiet lines in Messages, at most one a fleet in 3 hours, with what it cost; Admiralty, Situation shows what each fleet and sector is doing and why."),
                // ((1.0.1 package 5, item 20: count what joins, never below even) AI/CommanderOdds, CommandRules.Odds. ((Allied
                // ships don't just hang in port) Our side's joins too; a break-off takes other work: Commander.Cover.)
                B("They fight only at even odds or better (Defend asks 1.2), counting what would join both sides there: the enemy's groups within the join range, his known airfields' aircraft in reach and his coast defences near; your other groups and coast defences near. "
                  + "Groups near each other so take on together what neither would alone. They take no chase or task below that. No trait lowers it."),
                B("A task force that finds itself below even breaks off: to port only for fuel, weapons or repairs, else at once to cover one of your groups or ports at even odds. "
                  + "It goes back to its own task once the odds there are even, but not within a day of breaking off there unless help makes them even."),
                // ((1.0.5 package A: mostly at sea; converge on it; straight at it, on intelligence; kept safe, breaks off early; forward,
                // where safe; withdraws your way, keeps striking; each group for itself)
                // RegionCommand.Stations, AlliedConverge, AlliedCapital, WeaponExchange.GroupBreaks.)
                B("What you release they keep at sea: every group fit to sail holds a task or a patrol station (a port's approaches, a lane, the side toward the enemy, the middle of its sector). "
                  + "A group is in port only to refuel, rearm or repair. In Career the other commands do the same."),
                B("They act on intelligence you may not have. A group sailing at an enemy your side holds no contact on says it is acting on an intelligence report of a contact, with a rough place and no name; "
                  + "the enemy comes onto your map when that group's own sensors find it."),
                B("Against an enemy too strong for one group, up to 3 groups converge across sector and fleet borders and go in together; an early one holds off outside contact range. "
                  + "Too weak even together, one shadows it for up to 12 hours while bases and carriers in reach strike. In a battle you play, converging groups come ticked; untick one and it stays out."),
                B("Carrier and helicopter cruiser groups keep 150 nm from enemy surface groups, out of heavy air danger and 50 nm from submarine contacts you hold. "
                  + "They fall back behind a group of yours or toward their bases, make for port if the enemy keeps closing, and keep striking an enemy that keeps coming. "
                  + "Battleship groups fight as before; helicopter cruisers hunt submarines. 'Don't commit the carrier' off lifts it."),
                B("In a battle that is auto-resolved, each of their groups breaks off on its own losses (40 % of its warships' value) and makes for port while the others fight on. "
                  + "Groups you run yourself break off only with the whole side, as before; Fight to the end holds them all."),
                // ((1.0.5 package B: met in strength; everything turns on it, with only groups in time and a strong group added too; hunts
                // and covers earlier; lost bases retaken) BaseCommand.MeetRaidOnBase, AlliedLandingDefence,
                // AlliedLanes, AdmiraltyHeld. The section is at its 16 blocks: TheGuideStaysShort.)
                B("At their bases and lanes: a raid is met at first sight by as many fighters as it has aircraft, from every field and carrier in reach; "
                  + "a landing is struck first on every stance, and the groups that can arrive in time go in together, a battleship or cruiser group with them; "
                  + "a lane raider is hunted and a lane below 70 % covered; a lost base is retaken first. A base running dry tells you."),
                B("A vacant post offers three candidates (Appoint); the first takes over if you don't pick within the hour."),
                B("Admiralty, Commanders lists them all. The map's Sectors and Command flags layers show the chain; in Career your post is ringed in orange.")),
            S("Orders from above",
                F(("Offered", Amber), ("Briefing", Grey), ("ACCEPT or Decline", Blue), ("Done or failed", Green)),
                P("The Admiralty sends lone orders from its intelligence (intercept, defend a base, cover a convoy, interdict, hunt a submarine, cover or raid a lane, strike a land target, air support over a front) and operations in phases. Each has a briefing and a deadline."),
                B("A rescue, a cable tap and a SEAL insertion have rules of their own: see Rescues and the cable tap, and SEAL insertion."),
                B("An offer stays 12 hours, with a reminder 2 hours before it lapses. A target declined or lapsed isn't offered again for that kind of order for 24 hours."),
                B("The first comes 6 hours into the war, then one every 12 hours at most, 2 open at once, only where your ships can be in time; urgent ones (a landing, a convoy threatened) don't wait."),
                // ((1.0: wait 48 h after a raid ends) Admiralty.LaneRaidWaitHours.)
                B($"Raid the lanes into a port: one open at a time, and the next not before {Num(Core.Sim.Admiralty.LaneRaidWaitHours)} hours after the last ends, however it ended, declined or lapsed too."),
                B("As Theatre Commander: done pays points and renown, failed costs renown, declining costs nothing. Its object gone through no fault of yours, it is withdrawn: nothing paid or lost."),
                B("An area to hold (a barrier, a blockade, a base to defend) counts only the hours 3 warships of yours are in it, at sea. Landing ships, merchants, replenishment ships and submarines don't count; a route to clear counts only ASW ships."),
                // (A lane to cover: the mission, not the circle.)
                B("A lane to cover counts only the hours a warship group or patrol aircraft of yours is on the mission Cover a lane (MISSION, Escort and cover) on the stretch the order names; being in its circle is not enough. That stretch comes first in the list, marked ORDERED, and the lane's tooltip on the map names the order."),
                B("When an order ends, its outcome paper comes up: what happened, what it paid, Show on map. The clock waits until every paper is read; NEXT shows the next."),
                L("Defensive", Sky, "A light blue circle: a base or a convoy to protect (its circle sails with it)."),
                L("Offensive", Orange, "A red circle: interdict, a barrier, a blockade, a port to take, a fleet to fight."),
                L("Operation", Amber, "An orange circle: the phase under way; the next phase draws its own."),
                L("Reported threat", Red, "Where the enemy is believed to be, its arrow the way it heads.")),
            S("Operations",
                P("An operation is one to three phases, each an order with its own area: sea control (a barrier, raid shipping, a blockade), an amphibious operation (a blockade, then the capture), a beach landing, a convoy run or a fleet action. All done, it pays a bonus."),
                B("Up to 3 are offered at once, of different kinds: take one and the others are withdrawn. As Theatre Commander at most 2 run at once."),
                B("The first board comes 24 hours in, the next 48 hours after one is taken, 24 after a board declined. It offers only what your ships can reach in time."),
                B("A strike phase opening a landing is optional: failing it loses only its own pay. A phase failed fails the operation."),
                B($"An operation done is +{Num(_campaign.warWill.operation)} war will to your side, failed -{Num(_campaign.warWill.operation)}; called off or lapsed, nothing. Lone orders move no war will.")),
            WarPlanSection(),
            S("Planning an operation",
                P("PLAN OPERATION in Admiralty, Orders, as Theatre Commander or in a fleet or theatre post. Place on map puts its area down."),
                B("Its tiles, in order: Sea control, Amphibious (port or beach), Convoy run, Fleet action; then Blockade a port, Close a strait / barrier, Raid an enemy port's lanes, Hunt submarines in an area, "
                  + "Land strike, Front support (see Supporting a front), Ivy Bells (tap a cable) and SEAL insertion. A greyed tile says why."),
                B($"One planned operation at a time, and one a day; then its type waits: a barrier or submarine hunt {PlanWait(Core.State.OperationTemplate.Barrier)} days, a blockade, lane raid or land strike "
                  + $"{PlanWait(Core.State.OperationTemplate.Blockade)}, the first four {PlanWait(Core.State.OperationTemplate.SeaControl)}; front support doesn't wait. "
                  + "The cable tap and the SEAL insertion keep their own limits. It runs beside the Admiralty's."),
                B("Each phase's time can be set from half to double the standard, at the same pay. A one-phase type pays its phase and a bonus."),
                B("As Theatre Commander the staff's estimate is advice. In Career your superior approves it when enough of his ships can be there in time."),
                B("Under way: more time (half the phase again, once), call off (a failure), or HAND TO COMMANDER. Before you accept a staff offer, Change sets its target and times.")),
            S("Handing to a commander",
                P("HAND TO COMMANDER gives an operation under way to a fleet commander, or, from a fleet post, to one of its sectors. He must be on automatic and not running another."),
                B("It pays as if you had done it. TAKE BACK is free and at once, the deadline unchanged. A landing already unloading carries on."),
                // ((1.0.5 package C: a priority for the fleet commander, who answers at once) AdmiraltyHanded, RegionCommand.)
                B("It comes first in his whole fleet: his groups leave patrols, lane cover and hunts for it, but never a base's defence against a landing or a raid, a battle, or a trip to refuel, rearm or repair."),
                B("He answers within half an hour: which group takes it and when it will be there; \"No group can go yet\" with the reason; or a plain no when nothing of his can be there before the deadline, and it stays yours. "
                  + "Then a line when the group sails, at each phase done and at the end. With nobody on its phase for 6 hours you are told once."),
                B("As Theatre Commander, a port handed over is the only way your side's commanders make a landing.")),
            S("Other commands' operations",
                P($"Each fleet on automatic runs operations of its own, one at a time and {Core.Sim.Admiralty.HeldCooldownHours:0} hours apart, in its own sectors: sea control or a fleet action (in Career, a port to take too). "
                  + $"None while its stance is Defend; at most {Core.Sim.Admiralty.MaxHeldOperations} on the side."),
                B("They pay you nothing. The map's Other commands layer draws each phase as a dashed green ring; hover it for its commander, phase and deadline."),
                B($"The Admiralty's Situation tab, at every post, lists each fleet and sector on automatic: what it is doing and why, its operation, and what it sank and lost in the last {Core.Sim.AlliedSuccesses.SuccessKeepDays:0} days. Click a line for its commander's card."),
                B($"In Career, a phase in your sector that your post can do comes to you as your order; below a sector post, only one near your groups (within {Num(Core.Sim.Admiralty.SectorNearNm)} nm). Refuse it and the fleet does it itself."),
                B("A group sent to follow yours is joined to it by a dashed green line."),
                B("In Career, their groups that come into your battle fight beside you under their own commanders, each as its own orders call for: see Allied forces in battle.")),
            S("Career orders",
                TH("Your post", "Orders", "", ""),
                T("A task force or an air base", "One at a time, under way at once: no refusing"),
                T("A task group, a sector", "Two at once, accept or decline; a sector also the counter to a landing on its bases"),
                T("A fleet or the theatre", $"The same, and the board: 1 operation at once as {RankName(3)}, 2 as {RankName(4)}, 3 as {RankName(5)}"),
                TH("Result", "Promotion points", "", ""),
                T("An order done, failed", "+10, -10"),
                T("An operation done, failed", "+25, -25"),
                T("An order declined or lapsed", "-2"),
                T("A board or a counter declined", "-5"),
                B("An order comes only when a group of yours can get there in time (a task force's: fuelled, not under repair); every offer stops a fast-forward. Your side's points are paid as for a Theatre Commander."),
                B("Only your own groups, flights and battles count. A convoy covered or a base held is done only if a group of yours was within 30 nm of it; else it is withdrawn, at no cost."),
                // ((1.0.1) Where orders come: Admiralty.InHisArea.)
                B($"Where: a task force, task group or air base gets orders in its own sector within {Num(Core.Sim.Admiralty.SectorNearNm)} nm of its groups (an air base: of its field), "
                  + $"or elsewhere in its fleet's area within {Num(Core.Sim.Admiralty.NearNm)} nm of them; a sector inside it, a fleet inside its area. A rescue comes wherever you can be in time."),
                B("A relief or a new post withdraws all your orders at no cost; a promotion keeps them. A Career start's first order is written for the start: +10 promotion points as usual, and 30 points to your side.")),
            S("Career requests",
                P("Below the theatre post the Shipyard becomes a request window: REQUEST instead of ORDER, Requests instead of Requisitions. One request at a time; it is paid from your side's points and can't be cancelled."),
                B($"A task force or task group asks for ships, an air base for aircraft, a sector or fleet for both. No carriers or battleships; no amphibious or replenishment ships for a {RankName(0)}: they are listed, greyed with the post that gets them. Classes above your promotion points are greyed with what they need."),
                B($"The answer comes at once: approved (8 hours), delayed (16 hours, the enemy near the port), a cheaper class offered, or refused. A ship delivered joins your post; a {RankName(0)}'s, his task force."),
                L("Ask for air cover", Sky, "In the task force panel: 12 hours of free cover over the group, if the bases can fly it."),
                L("Ask for a group", Sky, "Any post with a superior but an air base: one task force follows yours for 24 hours, then none for 48. About 1 in 4 is refused, then none for 12."),
                B("Now and then, for an order below fleet level, a ship is lent to you free. She leaves when the order ends.")),
            S("Promotion and relief",
                P($"Each step of promotion points ({PromotionSteps()}) brings a paper offering 1 to 3 posts, the one holding your flagship first. Your old task force stays your flagship group."),
                B($"Not before you have served {Core.Sim.Promotions.DaysInRank(1)} days as {RankName(0)}, then {Core.Sim.Promotions.DaysInRank(2)} to "
                  + $"{Core.Sim.Promotions.DaysInRank(Core.Sim.Awards.PromotionPoints.Length - 1)} in each rank after; the top bar and the Service Record say when."),
                B("Decline and you keep your rank and post; the offer comes again a full step later. Accept, and the next waits a full step from now."),
                B($"Relief: your flagship sunk while you command a task force or a task group. You lose a rank (a {RankName(0)} stays one), your points fall 30 below that rank's step, and you get another post at that level, a task force no bigger than yours."),
                B("From a sector up, a lost flagship is replaced: no relief. An air base lost moves you to another post at no cost. A relief never ends the game."),
                B("Your flagship is the largest ship of your group unless you choose: Make flagship on a ship card in DETAILS, at sea or in port. Your choice stays through promotions until she leaves that group or is sunk. The formation's leader stays as it is.")),
            S("Ranks and renown",
                RankFlows(),
                P($"As Theatre Commander, renown from battles and Admiralty orders opens the Shipyard's tiers, numbered on the top bar: the first from the start, the others at {RenownSteps()} renown. A tier once reached is kept. Your title is {RankName(4)} from the start, {RankName(5)} at the last tier."),
                B("Each tier opens bigger ships, and newer fits with them."),
                B("A battle's renown comes from what you destroy: your losses never take it away. That holds for a defence left to the garrison or auto-resolved too."),
                B("In Career, rank goes by promotion points: see Theatre Commander and Career.")),
            S("Medals and service record",
                P("Click your portrait in the top bar for the Service Record: ribbons, service record, posts held, latest citation, promotions and reliefs. Citations come up as papers when earned, the clock waiting; with Show award windows off (Options, Display), a line on the map says it and the clock runs on."),
                B("One personal decoration a battle, the highest earned, scaled by your post: from the highest (40 promotion points) down to a combat ribbon (2)."),
                B("Only kills by your own units count. In a battle played beside allies the game gives each ship lost to the side that did it most damage and each aircraft to the side whose hit brought it down: theirs never count for you. "
                  + "Kills it gives no one (an aircraft that fell unhit, a unit lost after you left), and those of an auto-resolved battle with others in it, are shared by the rounds fired."),
                B("Your task forces earn unit awards with your medals."),
                B("Rescues earn 1 promotion point for every 5 survivors your command picks up, 2 at most a battle. Survivors of neutral ships earn nothing."),
                // ((1.0.1 package 5, item 14: promotion points too) Battles.NeutralShipsSunk.)
                B($"A neutral merchant your command sinks costs {Num(Core.Sim.Battles.MerchantPromotionPoints)} promotion points, a fishing boat {Num(Core.Sim.Battles.FishingPromotionPoints)}."),
                B("As Theatre Commander, awards are given to a commander you made at the start, but change nothing.")),
            S("Rescues and the cable tap",
                P("Two special orders, in both modes."),
                L("Rescue", Sky, "After a battle at sea you lost, with 2 or more crews adrift: any ship or submarine of yours in a 20 nm ring for 2 hours, within 12 hours of the battle. Declining or failing costs nothing."),
                B("A rescue pays half the aircraft's price per aircrew, 25 per ship's crew, 100 at most, and +0.2 war will a crew; in Career +10 promotion points. One at a time, 3 days apart."),
                L("Cable tap", Sky, "A submarine, not a missile boat, in a 30 nm ring over the enemy's cable for 24 hours, within 5 days. Then for 7 days: every landing warning comes at top grade and for certain, and a top-grade report a day."),
                B("A cable tap pays no points or renown (in Career +10 promotion points). One cable a campaign, 3 taps a war 10 days apart, from 36 hours in. Losing the boat ends it; being detected doesn't.")),
            S("SEAL insertion",
                P("A submarine puts a special forces team ashore off an enemy base: a SEAL team, a Spetsnaz team on the Soviet side. The Admiralty offers it off a base near a war-plan objective or a landing of yours, or by a land front being fought; "
                  + "PLAN OPERATION has it as a tile too."),
                F(("Offered", Amber), ("Move a submarine in", Blue), ("Battle, played", Red), ("Team ashore", Green)),
                B($"Send a submarine group alone with Move, no missile boat and no surface ship with it, one under your own orders, not a commander's. Within {Num(Core.Sim.Admiralty.SealStartNm)} nm of the spot the battle begins."),
                B($"It is always played, never auto-resolved: the contact screen offers PLAY BATTLE and Break off. In the battle hold her in the ring for {Num(Core.Sim.SealInsertions.HoldMinutes)} minutes while the team goes, then make for the way out."),
                L("Carried out", Green, $"The team went and she got out: +{Core.Sim.Admiralty.SealPoints * Core.Sim.Admiralty.RewardMultiplier} points, +{Core.Sim.Admiralty.SealRenown * Core.Sim.Admiralty.RewardMultiplier} renown; in Career +10 promotion points."),
                L("In part", Amber, "The team went, but she was lost getting out: no pay. The team's target and its watch still stand."),
                L("Failed", Red, $"No team went: the enemy found her first, or she was lost first, or time ran out. -{Core.Sim.Admiralty.SealPenaltyRenown} renown; in Career -10 promotion points."),
                L("Not gone", Grey, $"Break off, or out of the battle before the team went: nothing lost, the order open to its deadline. Take her beyond {Num(Core.Sim.Admiralty.SealStartNm)} nm and back to go in again."),
                B("The team knocks out the one target the staff names there (TARGET in the briefing): an early-warning radar, a coastal missile site, a dry dock, a submarine radio, a fuel farm or an ammunition store. What a hit does: see Land strikes."),
                B($"For {Num(Core.Sim.Admiralty.SealReconDays)} days it watches every port, airfield and division within {Num(Core.Sim.Admiralty.SealReconNm)} nm, kept as last seen; ships at sea it can't see. A circle on the map shows the watch."),
                B($"It must be done within {Num(Core.Sim.Admiralty.SealDays)} days. One insertion open at a time, none for {Num(Core.Sim.Admiralty.SealGapDays)} days after the last ends.")),
            S("Points",
                P("Your side's bases pay their income every day at 00:00Z (Economy). Battles and Admiralty orders add more."),
                L("Ships and aircraft", Grey, Tx("guideCarrierPrices", "Their price in the Shipyard: the game's own point values.")),
                L("Lane escorts", Grey, "2 points a day a lane for Light, 5 for Strong."),
                L("Tonnage", Grey, "60 points for 5 % more of your merchant need (Logistics, Depots)."),
                L("An airlift flight", Grey, "80 points for four transports (Logistics, Airlifts)."),
                L("Base defences", Grey, $"{Core.Sim.Invasions.PriceOf("aa").Points} to {Core.Sim.Invasions.PriceOf("hawk").Points} points each, on a base's Defences tab (Land units)."),
                L("Refits", Grey, "The worth of a ship's new weapons less that of her old ones (Ship refits)."),
                L("In Career", Grey, "Requests are paid from the same points.")),
            S("New ships and aircraft",
                I(Factory, White, "Shipyard", "Pick a class or a type, how many, and where it joins (JOIN AT). A ship: her named fit on the FIT row, then Standard weapons, or CUSTOMISE WEAPONS for the weapons editor."),
                B($"A ship's price: EMPTY is the hull alone, STANDARD with her usual weapons. With custom weapons she costs her hull plus each round at her class's price; rounds of a weapon beyond her standard count cost "
                  + $"{Num(Core.Sim.Fits.PreServicePremium)} times as much before it enters service, {Num(Core.Sim.Fits.ScarcePremium)} times while it is scarce. She is delivered with them."),
                B("In the weapons editor (here, in Refits and in the Career builder) the (i) before a weapon's name opens the game's Encyclopedia page on it."),
                B("Ships take 1 to 6 days in half days: a Knox 1.5, a Spruance 2, a Ticonderoga 3.5, a Nimitz 6. Carriers take longest; a landing force 2 days. Aircraft take half a day to 3 days, ordered 1, 2, 4, 6, 8 or 12 at a time."),
                B($"Ships join at a port of yours, aircraft at an airfield, never within {Num(Core.Sim.Shipyards.YardThreatNm)} nm of an enemy base or a known enemy group. One that becomes unsafe is sent to the nearest safe one, told."),
                B($"Paid when ordered. Within {Num(Core.Sim.Shipyards.CancelHours)} hours an order is cancelled in Requisitions with every point back."),
                B("A class may have only the hulls in service in the campaign's year, afloat and on order together: a sunk ship frees its place. Aircraft have no limit."),
                B("A fit newer than the class needs a higher tier, one per year ahead; a special one (Anti Ship, Land Attack) one higher. Where the game gives no round prices, "
                  + $"one above the class costs {Num(100 * Core.Sim.Shipyards.UpgradeShare)} % more. A landing ship's price includes its battalions, {Core.Sim.Shipyards.GroundCost} points each."),
                // ((1.0.3, B6: the wing set at purchase, empty carriers 50 % off) Shipyards.SellsWing, WingPriceOf.)
                B($"A carrier with fixed-wing aircraft is sold empty at {Num(100 * Core.Sim.Shipyards.CarrierDiscount)} % off. Her AIR WING table sets how many of each of her types to buy with her, "
                  + "each at its Shipyard price (a type the Shipyard doesn't sell at its value), paid with her in one order. She is commissioned with exactly that wing and all her helicopters; "
                  + "fly the rest aboard from your fields."),
                // ((The Guide's 420-character rule for a block: the exceptions a line of their own.)
                B("An assault ship that carries battalions is sold whole, with her aircraft and troops. "
                  + $"In Career a carrier your superior grants comes as before: {Num(100 * Core.Sim.Shipyards.GrantedCarrierDiscount)} % off, with her helicopters and "
                  + $"{Num(100 * Core.Sim.CarrierWings.NewShare)} % of each fixed-wing type."),
                // ((1.0.1: helicopters are always back aboard every ship) CarrierWings.HelicoptersBack.)
                B("A carrier's helicopters are never lost for good: like a destroyer's they are all back aboard after every battle. Only her fixed-wing losses stay until replaced.")),
            S("Scoring",
                P("A unit's value is its price. A battle pays you a twentieth of the value you destroy in points, +2 for a victory, and a fifth in renown, +5. Your losses never take renown away."),
                B("Victory: more value of fighting units destroyed than lost. Merchants and landing ships decide only a tie. Damage counts in neither."),
                B("A merchant counts half its value, and half again for each other convoy the same side hit in the last 24 hours. Lane traffic counts nothing."),
                B("An airliner shot down costs 50 renown.")),
        };

        // --- Ships -------------------------------------------------------------------------------------------

        private List<GuideSection> ShipSections() => new List<GuideSection>
        {
            S("Moving a group",
                N(1, "Select a task force at sea: click it on the map, or in the Formation Manager."),
                N(2, "Right-click the sea: it sails there by a sea route, at its slowest ship's speed."),
                N(3, "Shift + right-click adds a waypoint after the last. Drag a waypoint to move it. A group on a mission ends it and sails there."),
                N(4, "Right-click one of your ports, or the sea within 15 nm of it, to bring it home: it berths in 2 hours, then refuels and rearms from the port's stocks."),
                B("Only a course's last point means a port. A waypoint added after it makes the group sail past."),
                B("A group in port sails out with Sortie on its base screen."),
                Ex("guideExampleMove")),
            S("Right-click orders",
                P("Right-click another group of yours with a task force selected:"),
                L("Sail here", Grey, "A course to that point."),
                L("Merge with", Sky, "Sail to it; once together the clock stops and you sort their ships."),
                L("Follow", Sky, "Keep station 5 nm astern of it."),
                L("Rendezvous with", Sky, "Meet it where it will be, then hold."),
                L("Escort", Sky, "A convoy: sail 2 nm ahead of it to its port."),
                L("Replenish", Sky, "Your group with a loaded replenishment ship sails alongside it and fills its ships; Replenish from is the other way round."),
                P("With a flight selected: Fly here and Cover. Right-click your own selected unit for its own menu: Air ops at the top for a carrier group, its orders by kind, then Open MISSION panel and Details…. Every unit of yours has it: one with no order to take (a convoy, a flight going home) shows its name and Details…. In Career, orders only for units in your command; any other of yours has Details…."),
                B("Merged away, a group's followers, meetings and covering flights go on with the group it joined.")),
            S("The MISSION panel",
                P("MISSION, in the bottom bar or the task force panel, opens a panel at the bottom of the screen. It follows the selection; drag it by its title. A greyed choice says why when you point at it."),
                P("Six kinds: Move, Patrol and search, Escort and cover, Strike, Logistics and Group. Pick a mission, set it, then Order."),
                L("Move", Sky, "Follow a group, Rendezvous with a group, Merge with a group, Return to port, End mission."),
                L("Patrol and search", Sky, "Patrol an area: sail round a box 40 to 300 nm across, or a shape you draw, and fight what comes in. Hunt in an area: patrol it and go after enemy groups seen near it."),
                L("Escort and cover", Sky, "Escort a convoy, Cover a landing, Cover a lane, Guard a base."),
                L("Strike", Sky, "Strike base or Strike rail with ships' land-attack missiles, or a Land-attack salvo."),
                L("Logistics", Sky, "Replenish a group, from a group with a loaded replenishment ship."),
                L("Group", Sky, "Split task force…, Assign to sector, and a carrier's Air ops."),
                P("A flight's: Combat air patrol, Search an area, Cover a group, Cover a lane (patrol aircraft), Strike a base, Strike a rail target, Refuel from a tanker, Return to base, End mission, "
                  + "and Stop relief while it is relieved. A tanker's: Refuel a flight, Tanker station."),
                B("Draw area…: click 3 to 12 corners, double-click or Enter to close, Esc to cancel. The unit goes round its edge again and again. Drag a corner to change it."),
                B("Below the missions, three rows: Engagement (the rules of engagement), Contact ring (Far, Medium or Close, with the distances in force where the group is: see A contact) and EMCON. Then the commander's steering: under direct control it is folded to one line, and Show opens it.")),
            S("Rules of engagement",
                L("Engage all", Green, "Fight any enemy met, convoys included."),
                L("Avoid contact", Red, "It opens no fight with its own ring. When every group of yours in a contact is under it, they try to break away at once, with Avoid's chance, also when the enemy opened it. Failing, the battle must be fought or auto-resolved."),
                B("In auto-resolve, a group under Avoid contact only defends in the first band, then leaves."),
                E("When to avoid", "A damaged group sailing home, or a lone transport: set Avoid contact so a chance meeting doesn't become a battle.")),
            S("Merging and splitting",
                F(("Merge with", Sky), ("They meet", Grey), ("Clock stops", Amber), ("Sort", Blue), ("CONFIRM", Green)),
                P("The sorting panel shows both groups side by side. Move ships with the arrows: nothing changes until CONFIRM. Reset puts them back; a group left with none merges into the other."),
                F(("MISSION", Sky), ("Split task force…", Sky), ("Pick ships", Blue), ("Name it", Grey), ("Confirm", Green)),
                P("A split group forms where the old one is, stopped, under the same rules. Give it a course next."),
                B($"In Career a {RankName(0)} can't split his task force."),
                B($"Decommission, on the base screen's Fleet tab with ships ticked: they leave service for good and {Core.Sim.Shipyards.DecommissionShare * 100:0} % of what they are worth as they are comes back in points, damaged or not: the empty price plus the weapons aboard, never more than the class's Shipyard price. Press it twice. Not a ship lent to you, in refit, with aircraft up or arming, your flagship, or the last ship of a {RankName(0)}'s command."),
                B("A carrier's aircraft aboard go ashore when she is decommissioned: to the port's own airfield, else the nearest airfield of yours within their reach, as squadrons there; the first press says where. Only with no such field are they lost."),
                Ex("guideExampleSplit")),
            S("Replenishment ships",
                F(("Load in port", Green), ("Right-click a group", Sky), ("Alongside", Blue), ("Refuelled, rearmed", Green)),
                P(Tx("guideReplen", "Replenishment ships carry fuel, weapons or both (the Shipyard says which). In a friendly port they load from its stock, never taking it below half of what it should hold.")),
                B("They load 1,000 t of each an hour in port. At sea they come alongside within 5 nm, give the group what it lacks at a port's rates, then hold for orders."),
                B("A submarine group replenishing is on the surface, seen as a ship."),
                B("Their load shows in the task force panel. A ship that can't load says why once a visit." + Opt("guideReplenStart", " ")),
                B("The enemy has none.")),
            S("Ship refits",
                F(("Refits tab", Sky), ("FIT, weapons", Blue), ("REFIT", Amber), ("Hours in port", Blue), ("New weapons", Green)),
                P("At a fleet base, the home port of one of your fleets, the base screen's Refits tab lists the ships in port that can be refitted. Pick one: the FIT row offers her class's named fits, "
                  + "a locked one saying what opens it, and the weapons editor changes her rounds one by one. The card at the foot gives the points and the time; REFIT orders it. Only your side refits."),
                B("Not for replenishment ships, unarmed ships, convoy ships or ships lent for an order, nor a class whose fits carry the same weapons."),
                B("Points: the worth of what she will carry less the worth of what she has. Above zero you pay at the order; below zero you are paid when the work is done."),
                B($"Time: an hour for every {Core.Sim.Logistics.HeavyRoundsPerHour} rounds put on or taken off, at least an hour; half her build time, at least half a day, when the new fit has other launchers. "
                  + "A class whose rounds the game doesn't price changes only between named fits, in half her build time; if the game prices none of her fits, "
                  + $"for {Num(100 * Core.Sim.Shipyards.UpgradeShare)} % of her price."),
                B("The rounds to put on must be in the port's stock when you order: they are taken out then and held for her. Short of them, the card says what the port holds. Guns and decoys need none."),
                B($"To start she must be undamaged and berthed {Num(Core.Sim.Logistics.BerthHours)} hours, the dry dock not struck. In Career a task group's, sector's or fleet's post refits the ships it commands at its own fleet's base, the theatre post at any; a task force's tab reads only."),
                B("Until it is done she keeps her old weapons and fights with them, but can't sail: her group waits or leaves her. A landing at the base brings her out to fight."),
                B("The work stands still at sea and while the dry dock is struck. If she puts in at another port, the refit is lost and its points gone, the held rounds left in that port; if the base falls, all is lost with it."),
                B($"CANCEL within {Num(Core.Sim.Shipyards.CancelHours)} hours gives every point back; later ABANDON loses them. Either way she keeps her old weapons and can sail. A refit that would have paid you pays nothing then."),
                B("Done: rounds beyond her new load go back to the port and the held rounds go aboard; anything else missing loads at the port's usual rate.")),
            S("Movement and fuel",
                P("Groups sail a sea route at their slowest ship's speed and no faster than the sea lets them. On the map ships cover 3 times their speed, but speeds show in real knots and fuel goes by the mile, so ranges don't change."),
                B("Conventional ships burn fuel; warnings at 50, 25 and 10 %. A ship out of fuel slows its whole group to 5 kn. Nuclear ships need none."),
                B($"Speed (DETAILS, Overview): Half, Standard or Full, the slowest ship's knots at that step of the game's telegraph; Standard unless you change it, in port for the next sortie. Full burns {Core.Sim.Logistics.FullBurn:0.#} times the fuel a mile. There is no Flank on the campaign map; in battle the telegraph is the game's own. Only groups on Direct control: a group under its commander sails at Standard."),
                B("Damage slows a ship: at most to half speed, until repaired."),
                B("In port: 2 hours to berth, then refuel (8 hours from empty) and rearm 6 missiles or torpedoes and 1,000 gun rounds an hour a ship."),
                B("Repairs in port: 20 % of full damage a day at a naval base, 7 % at a port, none while its dry dock is struck."),
                B("Ships lost are gone for good. Merchants lost shrink your tonnage.")),
        };

        // --- Air ---------------------------------------------------------------------------------------------

        private List<GuideSection> AirSections() => new List<GuideSection>
        {
            S("Aircraft",
                N(1, "Select an airfield, or its port, and open AIR OPS."),
                N(2, "Pick the type, how many and their loadout; then READY (arm and hold) or LAUNCH (take off once armed)."),
                N(3, "In the air, a flight takes a course (right-click) or a mission (MISSION)."),
                B("Still on the ground, arming or armed, a flight takes its mission from Mission on its row in AIR OPS: it takes off on it as soon as it is armed, at once if it is armed already. If the mission can no longer be flown by then, it stays armed on the ground and you are told why."),
                B("Arming takes the loadout's own time, 30 minutes if the game gives none. After landing, aircraft are in maintenance for its cool-down. Both take twice as long with the runway out."),
                B("Weapons and jet fuel come from the field's stocks. Weapons not fired go into the stocks of the field they land at."),
                B("Nothing takes off from a field whose runway is out or a typhoon closes: armed flights wait. Flights still land there."),
                B("One squadron of each type at a field: aircraft that arrive join it."),
                B("AIR OPS also holds ALERT (Alert lines), REBASE (Moving aircraft) and FRONT SUPPORT (Supporting a front)."),
                B("Each field has a limit on aircraft, two thirds of what the game's airbase holds unless the campaign sets it. AIR OPS' Based counts all that belong there, amber past the limit."),
                B("Nothing is refused for it: past the limit, the extra aircraft sit out a battle you play, safe; auto-resolve doesn't change. Forced to divert, your aircraft take the nearest field with room.")),
            S("The flight panel",
                P("DETAILS with a flight of yours selected: MISSION, RTB, Land at…, Show, Follow, the weapons left, and its fuel with the bingo mark."),
                B("Land at… lists every field of yours and every carrier of yours at sea it can reach direct with its reserve kept. A carrier is greyed unless she carries the type and has room; a field closed by weather too."),
                B("A course ending within 5 nm of a field of yours lands there; a right-click within 20 nm of one means that field."),
                B("A flight with no orders holds where it is; a carrier's holds 6 nm off her quarter and follows her."),
                B("Bingo: it turns home when its fuel covers only the way home and a reserve of 8 % of a full tank.")),
            S("Moving aircraft",
                P("Aircraft move freely between your fields and decks. A flight landing at a field that isn't its own is based there, bringing up to two sorties' weapons and fuel from its old field."),
                L("REBASE", Sky, "In AIR OPS: ready aircraft fly unarmed to another field of yours, or to a carrier at sea, with stops for fuel on the way."),
                B($"A rebase leg is at most {Num(100 * Core.Sim.Rebases.LegShare)} % of the type's longest range, by the fewest stops. A stop is a field of yours, open, with jet fuel for the flight; it takes {Num(Core.Sim.Rebases.StopHours)} hour."),
                B("A rebasing flight is never met, joins no battle and sees nothing until it lands. Trouble ahead, it plans again; with no way on, it lands at the nearest field."),
                B("To a carrier: one leg, a type her class carries, up to her open places. A field's flight brought aboard comes unarmed, its weapons back in its field's stocks."),
                B("A carrier's fixed-wing aircraft sent to a field, by a course or a rebase, leave her wing for good and join the field's squadron.")),
            S("Alert lines",
                P("ALERT in AIR OPS keeps the number you pick of a type armed in a loadout at all times; the field arms more from its stocks as they launch. Short of aircraft or stocks the line stays part filled, told once."),
                B("Their aircraft join battles from the contact screen like any armed aircraft. Delete stands the line down and returns its weapons."),
                B($"Auto intercept, on a line with an air-to-air loadout, sends the number set on the line ({new Core.State.AlertLine().SendPerRaid} at first) at a raid your sensors see, if they can reach it and get back. "
                  + "The raid must be flying at the line's own field or a base of yours within 150 nm of it, or be within 150 nm of a group of yours at sea and closing on it."),
                B("A line doesn't answer a raid on a field more than 150 nm from its own. Each raid is sent fighters once; they search 30 minutes where it was last seen, then go home."),
                B("A line at a field whose runway is out launches nothing. In Career, a field leaving your command stands its lines down.")),
            S("Relieved patrols",
                P("Keep relieved, in a flight's MISSION panel (unticked until you tick it), keeps a combat air patrol, cover or search manned. Its own field or carrier arms an exact copy in time to arrive as the flight turns home at bingo. Each relief's take-off line names its station: \"Keep relieved: CAP over Wake Island\"."),
                B("If no exact copy can be armed you are told once, and it keeps trying. A relief that arrives late still takes over."),
                B("Stop relief in the MISSION panel, or Stop in AIR OPS (on the station's row or the relief's arming row): the flight on station finishes and goes home."),
                B("It ends with another order or Return to base for the flight on station or the relief on its way, the field lost, the covered group in port or gone, the carrier ordered into port, or the station out of a relief's reach.")),
            S("Carrier air wings",
                F(("Battle", Red), ("Aircraft lost", Amber), ("Fly replacements aboard", Blue), ("Wing whole", Green)),
                P("A carrier keeps her aircraft and her losses. Her wing is shown as aboard, launchable, cooling down, arming, airborne and open places."),
                // ((1.0.3, B6) As 1.0.1's helicopters and B6's wing bought with her have it.)
                B("Fill open places by flying aircraft of her types aboard from your fields: a course onto her, Land at, or REBASE. Her helicopters lost come back aboard after the battle. "
                  + "A type the Shipyard doesn't sell can't be bought for a field: only with a new carrier, in her AIR WING table."),
                B("Her aircraft arm from her magazine. It refills in a friendly port with aviation stores, up to an eighth an hour, or from a replenishment ship."),
                B("Map AIR OPS at sea: fleet carriers, a Kiev for her Yak-38s, the Tarawa for her Harriers. Never a helicopter cruiser. Helicopters stay aboard and fight in battles only."),
                B("Any fixed-wing type flies from her deck in any loadout her magazine arms: cover, search, fly here, CAP for types with an air-to-air loadout, and Strike a base."),
                B("Her deck launches only so many an hour" + Opt("guideDeckRates", " (", ")") + ". A Yak-38 taking off vertically has two thirds of its range. In port she launches nothing."),
                B("Ordered into port she calls her flights home and waits outside until all are aboard. Sunk, she loses every flight aloft. A flight of hers in a battle brings her in, from any distance."),
                B("Her wing and magazine rate her in auto-resolve and for the enemy. Fleet, the base screen and the Deploy tab show them (Wing 18/21 · magazine 40 %)."),
                Ex("guideExampleCarrier")),
            S("Striking a base",
                F(("Strike loadout", Blue), ("MISSION: Strike a base", Sky), ("Over the base", Amber), ("Report", Green)),
                P("Arm a strike loadout (a Strike or LandAttack one) with weapons for targets ashore, launch, and pick an enemy airfield or port within reach there and home, with the 8 % reserve. A carrier's flights too: home is the carrier."),
                // ((1.0.1 package 7: SAMs real) BaseStrikes.Defence.)
                B("No battle over the target: each SAM site in reach fires as its system does, at the aircraft on their way in while they are inside its reach (and, low flyers, under its radar's horizon). Fighters met on the way make an ordinary contact."),
                B("As many missiles in the air at once as its radars guide (two at a raider), again each missile flight, from the rounds on its launchers and those it reloads meanwhile; its chance a missile the game's, cut by the height they come in at (strike aircraft low, big bombers high) and by their jammers and chaff."),
                B("Stand-off missiles are launched at 90 % of their range and fly on as a diamond on the map. A launch point inside a SAM site's reach brings the aircraft under its fire first; then the sites fire at the missiles the same way, by the game's figures for each SAM against each missile: a sea-skimmer under a high SAM's floor is not engaged."),
                B("The enemy reckons a strike's losses before he flies it: by the SAM sites he has seen there: a base too costly is struck from farther off, with more aircraft, or left alone."),
                TH("What gets through", "Does", "", ""),
                T("Any hit at all", "Runway out by weight, 48 h at 1,000"),
                T("Runway out", "Nothing takes off; arming twice as long"),
                T("Aircraft parked", "12 % a day at 1,000 weight, 25 % at 4,000"),
                T("Ships in port", "Up to 15 % a day hit, 30 % damage each"),
                T("A weight of 200 or more", "Up to 10 % of its stocks; a depot's lanes carry 25 % less for 2 days"),
                T("Each 1,000 of weight", "One SAM site, radar, battery or gun destroyed, for good"),
                B("Weight is the warheads that land. A base's strikes add up over 24 hours, and repeats earn half the renown. A runway out shows as a red chip in AIR OPS and on the base screen."),
                Ex("guideExampleStrike")),
            S("Raids on your bases",
                P("Enemy strikes on your fields and ports make no contact by themselves. When your sensors see one coming, Raid inbound says what, where to and when; untick Raids inbound in Options and it no longer pauses."),
                B("Meet it on the way with fighters: over the base only your SAM sites fire, each as its system does; Raid inbound says how many of the raiders they may down. A raid passes aircraft with no air-to-air missile aboard."),
                B("A stand-off raid is told when and how far out it launches. Its missiles show as aircraft do, only once seen, never with their target; Missiles inbound says how far off they are."),
                B("The enemy strikes your bases on about one day in three, once that day (twice where it peaks), a base at most once a day, and keeps off where it lost aircraft lately. Its raids at your ships fly on about one day in three too, and its standing fighter patrols are up about a third of each day."),
                B($"One exception: a peak at the port where most of your warships lie, after {Num(Core.AI.Rhythm.DoorstepHours / 24)} days with nothing of yours at sea, strikes that port twice in the day, "
                  + $"{Num(Core.AI.Commander.StrikeEveryHours)} hours apart.")),
            S("Tankers",
                F(("Load at its field", Green), ("Right-click a flight", Sky), ("Alongside", Blue), ("Tanks full", Green)),
                P(Tx("guideTanker", "A tanker aircraft waits at one of your fields, loaded with fuel for your other aircraft.") + " On the ground it loads 60 t an hour from its field's jet fuel, never below half of what the field should hold."),
                B("Refuel a flight, or Refuel from a tanker: the two meet and within 5 nm the tanker fills its tanks. Tanker station: it orbits, and any flight of yours below 90 % fuel within 20 nm tops up."),
                B("At bingo, a flight flies to a tanker it can reach, tanks and takes up its mission again."),
                B("It goes home once its load is given, or at its own bingo. Not for transports or another tanker. The enemy has none.")),
            S("Flights home",
                P("A flight going home makes no contact and joins no battle. One whose field is taken diverts to the nearest field of yours."),
                B("Aircraft are never lost to fuel on the campaign map: at 0 fuel a flight turns home and lands. Only in a played battle can one run dry and be lost."),
                B("In a played battle, at bingo, a flight turns for home: one whose field or carrier is in the battle lands there. One short of fuel for its own field diverts to a field of its side in the battle, and you are told. The others fly off the battle's map and are not lost."),
                B("Your land-based aircraft may land on a carrier of yours in a battle if she carries their type and has room; as many as she has room for join her wing after it."),
                B("In a played battle, Return to base (the aircraft's menu, or T) sends a flight with no deck of its side there home off the map, not lost. A new waypoint calls it off."),
                B("In a battle you play, each flight of yours is told once of its joker fuel, about 5 min to bingo, by a toast that never pauses."),
                B("After a battle a flight short of fuel for its field flies to the nearest field of yours, based there once it lands: a notice, and a line under AFTER THE BATTLE.")),
        };
    }
}
