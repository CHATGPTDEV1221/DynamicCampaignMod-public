using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.5) An APP-6 counter as the map drew it before the land unit plates (now Kit/LandPlate): the echelon mark above, the frame (ours a rectangle in the friendly
    // blue, cut off grey and dashed; the enemy's a diamond in the hostile red, dashed when only our recce sees him) with the type's symbol, the
    // count in the dark box beside it (ours exact, the enemy's a size band). Made whole each time its row is filled.)
    public sealed class CounterView
    {
        public string Mark { get; internal set; }
        public Geometry Symbol { get; internal set; }
        public string Count { get; internal set; }
        public Brush Fill { get; internal set; }
        public Visibility RectVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility RectDashVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility DiamondVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility DiamondDashVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility OurSymbolVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility EnemySymbolVisibility { get; internal set; } = Visibility.Collapsed;

        internal static CounterView Ours(CorpsCounter c) => new CounterView
        {
            Mark = c.Mark, Symbol = CorpsLook.SymbolOf(c.Type), Count = c.Count, Fill = c.CutOff ? CorpsLook.CutFill : CorpsLook.FriendlyFill,
            RectVisibility = c.CutOff ? Visibility.Collapsed : Visibility.Visible, RectDashVisibility = c.CutOff ? Visibility.Visible : Visibility.Collapsed,
            OurSymbolVisibility = Visibility.Visible,
        };

        internal static CounterView Enemy(FrontsEntry e) => new CounterView
        {
            Mark = e.EnemyMark, Symbol = CorpsLook.SymbolOf(e.EnemyType), Count = e.EnemyCount, Fill = CorpsLook.HostileFill,
            DiamondVisibility = e.EnemySpotted ? Visibility.Collapsed : Visibility.Visible, DiamondDashVisibility = e.EnemySpotted ? Visibility.Visible : Visibility.Collapsed,
            EnemySymbolVisibility = Visibility.Visible,
        };
    }

    // One of our corps in a row: its counter and its posture chip (the corps card's colours).
    public sealed class CorpsChip
    {
        public CounterView Counter { get; internal set; }
        public string Posture { get; internal set; }
        public Brush PostureBack { get; internal set; }
        public Brush PostureInk { get; internal set; }
        public string Tip { get; internal set; }
    }

    // A base of ours a front threatens: the base's glyph and name, and the rest of the line (its countdown on a clock: Fill again each minute).
    public sealed class ThreatLine : Observable
    {
        internal BaseThreat Threat;
        private string _text = "", _rest = "";
        public Geometry Icon { get; internal set; }
        public string Name { get; internal set; }
        public string Text { get => _text; private set => Set(ref _text, value); }
        public string Rest { get => _rest; private set => Set(ref _rest, value); }

        internal void Tell(CampaignState state)
        {
            string text = FrontReadout.ThreatText(state, Threat);
            Text = text;
            Rest = text.StartsWith(Name + ": ", StringComparison.Ordinal) ? text.Substring(Name.Length + 2) : text;
        }
    }

    // One line of a row's last 24 hours: the time, a dot (our blue when it went our way, else the enemy's red; none for the tally), the text.
    public sealed class EventLine
    {
        public string Time { get; internal set; }
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public Visibility OursVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility TheirsVisibility { get; internal set; } = Visibility.Collapsed;
    }

    // One of the detail's figure boxes (the corps card's look): key, value, sub; a warning one with the amber rule under it.
    public sealed class FrontFigure
    {
        public string Key { get; internal set; }
        public string Value { get; internal set; }
        public string Sub { get; internal set; }
        public string Tip { get; internal set; }
        public Visibility WarnVisibility { get; internal set; } = Visibility.Collapsed;
    }

    // ((Rework G10)A squadron on the front, in the detail: who, what and from where, what it is doing.)
    public sealed class FrontAirLine
    {
        public string Unit { get; internal set; }
        public string What { get; internal set; }
        public string Doing { get; internal set; }
    }

    // One of our corps in the detail: its counter, name, posture chip and line, its strength and organisation as bars, its supply (the corps
    // card's figures and colours); selected, Open corps card opens its card.
    public sealed class CorpsLineView : Observable
    {
        internal const float BarWidth = 46;
        internal string Key, CorpsId, FrontId;
        private bool _selected;
        public CounterView Counter { get; internal set; }
        public string Name { get; internal set; }
        public string Posture { get; internal set; }
        public Brush PostureBack { get; internal set; }
        public Brush PostureInk { get; internal set; }
        public string Line { get; internal set; }
        public string StrengthText { get; internal set; }
        public float StrengthWidth { get; internal set; }
        public Brush StrengthFill { get; internal set; }
        public string OrganisationText { get; internal set; }
        public float OrganisationWidth { get; internal set; }
        public Brush OrganisationFill { get; internal set; }
        public string SupplyText { get; internal set; }
        public Brush SupplyInk { get; internal set; }
        public string Tip { get; internal set; }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
    }

    // A rail node that feeds the selected front: a square (red when cut or the enemy's), its name and kind, its state (a struck one's repair
    // hours on a clock: told again as they change).
    public sealed class RailLineView : Observable
    {
        internal FrontsRailLine Line;
        private string _state = "";
        public string Name { get; internal set; }
        public string Kind { get; internal set; }
        public bool Bad { get; internal set; }
        public string State { get => _state; private set => Set(ref _state, value); }

        internal void Tell(LandRail rail, DateTime now)
        {
            State = Line.State == FrontsRailState.Enemy ? "held by the enemy"
                : Line.State == FrontsRailState.Struck && rail.RepairedAt(Line.Node) is DateTime until ? $"cut by a strike · repaired in {Math.Max(1, Math.Ceiling((until - now).TotalHours)):0} h"
                : "held";
        }
    }

    // ((Rework Q1.5) One row of the Fronts window (Core/Sim/FrontsList's FrontsEntry): a front fighting or a beachhead of ours. Kept in place by its
    // key while listed (RowSync), filled again only when its entry's signature changes (no flicker, no scroll jump); its threats' countdowns
    // told each minute (ThreatLine).
    public sealed class FrontRowView : Observable
    {
        internal string Key;
        internal FrontsEntry Entry;
        private int _hash;
        private bool _filled, _selected;
        private string _name, _sub, _holds, _holdsTip, _more, _enemyText, _identified, _enemyTip, _ourSupply, _feed, _feedTip, _theirSupply, _empty;
        private bool _feedWarn;
        private ImageSource _ourFlag, _theirFlag;
        private GridLength _oursShare, _theirsShare;
        private List<ThreatLine> _threats = new List<ThreatLine>();
        private List<CorpsChip> _corps = new List<CorpsChip>();
        private List<EventLine> _events = new List<EventLine>();
        private List<string> _strikeLines = new List<string>();
        private CounterView _enemy;

        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public string Name { get => _name; private set => Set(ref _name, value); }
        public string Sub { get => _sub; private set { if (Set(ref _sub, value)) OnChanged(nameof(SubVisibility)); } }
        public Visibility SubVisibility => string.IsNullOrEmpty(_sub) ? Visibility.Collapsed : Visibility.Visible;
        public ImageSource OurFlag { get => _ourFlag; private set { if (Set(ref _ourFlag, value)) OnChanged(nameof(OurFlagVisibility)); } }
        public Visibility OurFlagVisibility => _ourFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource TheirFlag { get => _theirFlag; private set { if (Set(ref _theirFlag, value)) { OnChanged(nameof(TheirFlagVisibility)); OnChanged(nameof(VsVisibility)); } } }
        public Visibility TheirFlagVisibility => _theirFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility VsVisibility => _theirFlag != null && !_enemyBeach ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework P7, package U)An enemy beachhead's row: its flag alone, THE ENEMY above OUR CORPS, his port
        // threatened in red, how to cut its supply in amber.)
        private bool _enemyBeach;
        private string _enemyThreat = "", _cutLine = "";
        public Visibility EnemyFirstVisibility => _enemyBeach ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyLastVisibility => _enemyBeach ? Visibility.Collapsed : Visibility.Visible;
        public string EnemyThreat { get => _enemyThreat; private set { if (Set(ref _enemyThreat, value)) OnChanged(nameof(EnemyThreatVisibility)); } }
        public Visibility EnemyThreatVisibility => string.IsNullOrEmpty(_enemyThreat) ? Visibility.Collapsed : Visibility.Visible;
        public string CutLine { get => _cutLine; private set { if (Set(ref _cutLine, value)) OnChanged(nameof(CutLineVisibility)); } }
        public Visibility CutLineVisibility => string.IsNullOrEmpty(_cutLine) ? Visibility.Collapsed : Visibility.Visible;
        public GridLength OursShare { get => _oursShare; private set => Set(ref _oursShare, value); }
        public GridLength TheirsShare { get => _theirsShare; private set => Set(ref _theirsShare, value); }
        public string Holds { get => _holds; private set => Set(ref _holds, value); }
        public string HoldsTip { get => _holdsTip; private set => Set(ref _holdsTip, value); }
        public List<ThreatLine> Threats { get => _threats; private set { _threats = value; OnChanged(nameof(Threats)); OnChanged(nameof(ThreatsVisibility)); } }
        public Visibility ThreatsVisibility => _threats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G7)A headquarters' or training centre's strike effect running here, a line each.)
        public List<string> StrikeLines { get => _strikeLines; private set { _strikeLines = value; OnChanged(nameof(StrikeLines)); OnChanged(nameof(StrikeLinesVisibility)); } }
        public Visibility StrikeLinesVisibility => _strikeLines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public List<CorpsChip> Corps { get => _corps; private set { _corps = value; OnChanged(nameof(Corps)); OnChanged(nameof(CorpsVisibility)); OnChanged(nameof(NoCorpsVisibility)); } }
        public Visibility CorpsVisibility => _corps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoCorpsVisibility => _corps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string More { get => _more; private set { if (Set(ref _more, value)) OnChanged(nameof(MoreVisibility)); } }
        public Visibility MoreVisibility => string.IsNullOrEmpty(_more) ? Visibility.Collapsed : Visibility.Visible;
        public CounterView Enemy { get => _enemy; private set { _enemy = value; OnChanged(nameof(Enemy)); OnChanged(nameof(EnemyVisibility)); } }
        public Visibility EnemyVisibility => _enemy != null ? Visibility.Visible : Visibility.Collapsed;
        public string EnemyText { get => _enemyText; private set => Set(ref _enemyText, value); }
        public string EnemyTip { get => _enemyTip; private set => Set(ref _enemyTip, value); }
        public string Identified { get => _identified; private set { if (Set(ref _identified, value)) OnChanged(nameof(IdentifiedVisibility)); } }
        public Visibility IdentifiedVisibility => string.IsNullOrEmpty(_identified) ? Visibility.Collapsed : Visibility.Visible;
        public string OurSupply { get => _ourSupply; private set => Set(ref _ourSupply, value); }
        public string Feed { get => _feed; internal set => Set(ref _feed, value); }
        public string FeedTip { get => _feedTip; internal set => Set(ref _feedTip, value); }
        public bool FeedWarn { get => _feedWarn; private set => Set(ref _feedWarn, value); }
        public string TheirSupply { get => _theirSupply; private set => Set(ref _theirSupply, value); }
        public List<EventLine> Events { get => _events; private set { _events = value; OnChanged(nameof(Events)); } }
        public string Empty { get => _empty; private set { if (Set(ref _empty, value)) OnChanged(nameof(EmptyVisibility)); } }
        public Visibility EmptyVisibility => string.IsNullOrEmpty(_empty) ? Visibility.Collapsed : Visibility.Visible;

        internal GeoPoint Centre => Entry?.Centre ?? default;

        // Filled from its entry, again only when the entry's signature changed. True when it was.
        internal bool Fill(FrontsEntry e, CampaignState state, IFleetPictures pictures)
        {
            Entry = e;
            if (_filled && e.Hash == _hash)
                return false;
            _filled = true;
            _hash = e.Hash;
            if (_enemyBeach != e.EnemyBeach)
            {
                _enemyBeach = e.EnemyBeach;
                OnChanged(nameof(EnemyFirstVisibility));
                OnChanged(nameof(EnemyLastVisibility));
                OnChanged(nameof(VsVisibility));
            }
            EnemyThreat = e.EnemyThreat ?? "";
            CutLine = e.CutLine ?? "";
            Name = e.Name;
            Sub = e.Sub;
            OurFlag = e.OurNation != null ? pictures.Flag(e.OurNation) : null;
            TheirFlag = e.TheirNation != null ? pictures.Flag(e.TheirNation) : null;
            double share = Math.Max(0, Math.Min(1, e.Share));
            OursShare = new GridLength((float)Math.Max(0.0001, share), GridUnitType.Star);
            TheirsShare = new GridLength((float)Math.Max(0.0001, 1 - share), GridUnitType.Star);
            Holds = e.Holds;
            HoldsTip = e.HoldsTip;
            var threats = new List<ThreatLine>(e.Threats.Count);
            foreach (BaseThreat t in e.Threats)
            {
                BaseDefinition b = state.Base(t.BaseId);
                var line = new ThreatLine { Threat = t, Name = b?.name ?? t.BaseId, Icon = b?.kind == BaseKind.AirBase ? BaseGlyphs.Plane : BaseGlyphs.Anchor };
                line.Tell(state);
                threats.Add(line);
            }
            Threats = threats;
            // ((Rework G10)Air support's line first.)
            var lines = new List<string>(e.StrikeLines.Count + 1);
            if (e.AirLine != null)
                lines.Add(e.AirLine);
            lines.AddRange(e.StrikeLines);
            StrikeLines = lines;
            var corps = new List<CorpsChip>();
            for (int i = 0; i < e.Corps.Count && i < FrontsList.MostCounters; i++)
            {
                FrontsCorpsLine c = e.Corps[i];
                var (word, back, ink) = CorpsLook.Chip(c.Posture);
                corps.Add(new CorpsChip
                {
                    Counter = CounterView.Ours(c.Counter), Posture = word, PostureBack = back, PostureInk = ink,
                    Tip = $"{c.Counter.Name ?? "Our divisions"}: {Divisions(c.Counter.Divisions)}, {FrontCorps.PostureWord(c.Posture)}",
                });
            }
            Corps = corps;
            More = e.Corps.Count > FrontsList.MostCounters ? $"+{e.Corps.Count - FrontsList.MostCounters} more" : "";
            Enemy = e.EnemySeen > 0 ? CounterView.Enemy(e) : null;
            EnemyText = e.EnemyText;
            EnemyTip = e.EnemyBeach ? "What we can judge of him ashore on his beachhead, by rough size under the fog of war"
                : e.EnemySeen > 0 ? "What we see of him: his divisions in contact with our line or under our reconnaissance, by type and rough size; the rest unknown"
                : "No division of his is in contact with our line here or seen by our reconnaissance";
            Identified = e.Identified;
            OurSupply = e.OurSupply;
            Feed = e.Feed;
            FeedTip = e.FeedTip;
            FeedWarn = e.FeedWarn;
            TheirSupply = e.TheirSupply;
            var events = new List<EventLine>();
            foreach (FrontsEvent ev in e.Events)
                events.Add(new EventLine
                {
                    Time = ev.When.ToString("HH:mm", CultureInfo.InvariantCulture), Text = ev.Text, Tip = $"{TimeText.At(ev.When)}: {ev.Text}",
                    OursVisibility = ev.Good ? Visibility.Visible : Visibility.Collapsed, TheirsVisibility = ev.Good ? Visibility.Collapsed : Visibility.Visible,
                });
            if (e.Tally != null)
                events.Add(new EventLine { Time = "24 h", Text = e.Tally, Tip = $"The last 24 hours: {e.Tally}" });
            Events = events;
            Empty = events.Count == 0 ? "no change in 24 h" : "";
            return true;
        }

        internal static string Divisions(int n) => n == 1 ? "1 division" : $"{n} divisions";
    }

    // ((Rework Q1.5) The selected row on the right: its name and Show, its line, three figure boxes, our corps on it (or ashore) with Open corps
    // card, the rail that feeds it, the bases it threatens; a beachhead's supply over the beach and its link-up line.)
    public sealed class FrontDetailView : Observable
    {
        internal FrontsEntry Entry;
        internal int Hash;
        private string _name = "", _line = "", _corpsHead = "", _railNote = "", _overBeach = "", _linkLine = "", _openTip = "", _empty = "";
        private bool _openEnabled;
        private List<FrontFigure> _figures = new List<FrontFigure>();
        private List<CorpsLineView> _corps = new List<CorpsLineView>();
        private List<RailLineView> _rail = new List<RailLineView>();
        private List<ThreatLine> _threats = new List<ThreatLine>();
        private Visibility _body = Visibility.Collapsed, _front = Visibility.Collapsed, _beach = Visibility.Collapsed, _bases = Visibility.Collapsed;

        public string Empty { get => _empty; internal set { if (Set(ref _empty, value)) OnChanged(nameof(EmptyVisibility)); } }
        public Visibility EmptyVisibility => string.IsNullOrEmpty(_empty) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility BodyVisibility { get => _body; internal set => Set(ref _body, value); }
        public Visibility FrontVisibility { get => _front; internal set => Set(ref _front, value); }
        public Visibility BeachVisibility { get => _beach; internal set => Set(ref _beach, value); }
        // (The bases it threatens with their heading: always for a front, for a beachhead only when it has some (its front's, it standing for it).)
        public Visibility BasesVisibility { get => _bases; internal set => Set(ref _bases, value); }
        public ICommand ShowCommand { get; internal set; }
        public ICommand OpenCorpsCommand { get; internal set; }
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Line { get => _line; internal set { if (Set(ref _line, value)) OnChanged(nameof(LineVisibility)); } }
        public Visibility LineVisibility => string.IsNullOrEmpty(_line) ? Visibility.Collapsed : Visibility.Visible;
        public List<FrontFigure> Figures { get => _figures; internal set { _figures = value; OnChanged(nameof(Figures)); } }
        public string CorpsHead { get => _corpsHead; internal set => Set(ref _corpsHead, value); }
        public List<CorpsLineView> Corps { get => _corps; internal set { _corps = value; OnChanged(nameof(Corps)); OnChanged(nameof(NoCorpsVisibility)); } }
        public Visibility NoCorpsVisibility => _corps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public bool OpenEnabled { get => _openEnabled; internal set => Set(ref _openEnabled, value); }
        public string OpenTip { get => _openTip; internal set => Set(ref _openTip, value); }
        public List<RailLineView> Rail { get => _rail; internal set { _rail = value; OnChanged(nameof(Rail)); OnChanged(nameof(RailVisibility)); } }
        public Visibility RailVisibility => _rail.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string RailNote { get => _railNote; internal set { if (Set(ref _railNote, value)) OnChanged(nameof(RailNoteVisibility)); } }
        public Visibility RailNoteVisibility => string.IsNullOrEmpty(_railNote) ? Visibility.Collapsed : Visibility.Visible;
        public List<ThreatLine> Threats { get => _threats; internal set { _threats = value; OnChanged(nameof(Threats)); OnChanged(nameof(ThreatsVisibility)); OnChanged(nameof(NoThreatsVisibility)); } }
        public Visibility ThreatsVisibility => _threats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoThreatsVisibility => _threats.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G7)STRIKE EFFECTS: the row's lines again, under the figures.)
        private List<string> _strikeLines = new List<string>();
        public List<string> StrikeLines { get => _strikeLines; internal set { _strikeLines = value; OnChanged(nameof(StrikeLines)); OnChanged(nameof(StrikeLinesVisibility)); } }
        public Visibility StrikeLinesVisibility => _strikeLines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework G10)AIR SUPPORT: its two figures, the squadrons on the front.)
        private List<FrontFigure> _airFigures = new List<FrontFigure>();
        private List<FrontAirLine> _airSquadrons = new List<FrontAirLine>();
        public List<FrontFigure> AirFigures { get => _airFigures; internal set { _airFigures = value; OnChanged(nameof(AirFigures)); OnChanged(nameof(AirVisibility)); } }
        public List<FrontAirLine> AirSquadrons { get => _airSquadrons; internal set { _airSquadrons = value; OnChanged(nameof(AirSquadrons)); } }
        public Visibility AirVisibility => _airFigures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string OverBeach { get => _overBeach; internal set => Set(ref _overBeach, value); }
        public string LinkLine { get => _linkLine; internal set => Set(ref _linkLine, value); }
        // ((Rework P7, package U)An enemy beachhead's detail: ASHORE (what stands on it, its landing ships off
        // it) and WHAT WE HAVE NEAR IT, in place of our corps on it.)
        private List<FrontLine> _ashore = new List<FrontLine>(), _near = new List<FrontLine>();
        private Visibility _enemy = Visibility.Collapsed, _ours = Visibility.Visible;
        public Visibility EnemyVisibility { get => _enemy; internal set => Set(ref _enemy, value); }
        public Visibility OursVisibility { get => _ours; internal set => Set(ref _ours, value); }
        public List<FrontLine> Ashore { get => _ashore; internal set { _ashore = value; OnChanged(nameof(Ashore)); } }
        public List<FrontLine> Near { get => _near; internal set { _near = value; OnChanged(nameof(Near)); OnChanged(nameof(NoNearVisibility)); } }
        public Visibility NoNearVisibility => _near.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ((Rework P7, package U, view 6) A line of an enemy beachhead's detail: what, and its state on the right.)
    public sealed class FrontLine
    {
        public string Text { get; internal set; }
        public string State { get; internal set; }
        // (In the table rows' look, StripStyles' TableRow, never selected.)
        public bool Selected => false;
    }

    // ((Rework Q1.5, the "DCM Fronts v2" page: f1 a front selected, f2 a beachhead) The Fronts window, a
    // full strip window (Strategy/Panels/FrontsWindow.xaml). The header: "The land war · day N · the most pressing first" and the KPIs the top
    // bar's FRONTS box doesn't show (it shows pockets and attacks): OUR DIVISIONS (those cut off, where), LINE, 24 H (the cells taken less those
    // lost), LOWEST SUPPLY (our worst row and where, a warning under the amber rule), RAIL (our nodes cut by a strike, the first and its repair;
    // left out without rail), BEACHHEADS (left out with none). The body: on the left a row per front fighting, the most pressing first, and per
    // beachhead of ours not yet linked (Core/Sim/FrontsList, which tells what and in which order), each with both flags, the holdings bar,
    // threatened bases, our corps as the map's counters with their posture, the enemy as one fogged counter, our supply and what feeds it, his
    // supply as a word, the last 24 hours, Show; the quiet fronts in a line at the foot with the rules in its (i). On the right the selected row.
    // The cuts (the page's red box): the Note line, the Help paragraph (in the (i)), "Fed by" written out per side (one line, the rest in its
    // tooltip), the divisions counted as prose (the counters).
    // Refresh runs four times a second, paused or not, only while shown: an integer signature of every input (the land war's hour, the line, the
    // threats, the events and tallies, the rail's cuts, the beachheads, the pockets and names, the fog; what the fog's recce shows and the lanes give,
    // looked at every RecceMinutes of campaign time; our divisions' strength and organisation; the moment a line leaves a row's last 24 hours) built with plain loops, nothing made; the whole content
    // worked out (FrontsList.Build) only when it changes, each row filled again only when its own signature changed. On a new clock minute only the
    // countdowns (the threats' lines), and the rail's repair hours when one of them changes.
    public sealed class FrontsViewModel : ViewModel, IStripPanel
    {
        // The fog's recce (our aircraft and ships moving) and the lanes' quality (a beachhead's supply) looked at again this often.
        public const int RecceMinutes = 10;

        private PanelHeader _header;
        public PanelHeader Header => _header ?? (_header = new PanelHeader("Fronts", StripGlyphs.Front, "The land war"));

        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly Action<GeoPoint> _center;
        private readonly Action<string, string> _openCorps;
        private readonly string _side;
        private readonly ViewSignature _structure = new ViewSignature(), _minute = new ViewSignature(), _railHours = new ViewSignature();
        private FrontsWindowData _data;
        private DateTime _expires = DateTime.MaxValue;
        private long _bucket = long.MinValue;
        private int _sample;
        private string _selected, _selectedCorps, _quiet = "", _none = "";
        private Visibility _foot = Visibility.Collapsed;

        // (How many times something was rebuilt: the tests' idle-tick check.)
        internal int Builds { get; private set; }

        internal FrontsViewModel(CampaignSim sim, IFleetPictures pictures, Action<GeoPoint> center, Action<string, string> openCorps)
        {
            _sim = sim;
            _pictures = pictures;
            _center = center;
            _openCorps = openCorps;
            _side = sim.State.PlayerSideId;
            Detail.ShowCommand = Command("Show the front", () =>
            {
                if (Detail.Entry != null)
                    _center?.Invoke(Detail.Entry.Centre);
            });
            Detail.OpenCorpsCommand = Command("Open the corps card", OpenCorps);
        }

        public ObservableCollection<FrontRowView> Rows { get; } = new ObservableCollection<FrontRowView>();
        public FrontDetailView Detail { get; } = new FrontDetailView();
        public string Quiet { get => _quiet; private set => Set(ref _quiet, value); }
        public Visibility FootVisibility { get => _foot; private set => Set(ref _foot, value); }
        public string None { get => _none; private set { if (Set(ref _none, value)) { OnChanged(nameof(NoneVisibility)); OnChanged(nameof(HeadsVisibility)); } } }
        public Visibility NoneVisibility => string.IsNullOrEmpty(_none) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility HeadsVisibility => string.IsNullOrEmpty(_none) ? Visibility.Visible : Visibility.Collapsed;
        // (The old Help paragraph, in the foot's (i).)
        public string Help => "The line on the map is exact for both sides. Our divisions are shown as they are; the enemy's only where they touch our line "
                              + "or where our aircraft or ships at sea see them, by type and rough size, his formations named once identified; his supply and "
                              + "posture only as we can judge them. An army is fed overland from its country's heartland, by rail where the campaign has it, "
                              + "and by the sea lanes into the ports on its coast; a beachhead over the beach from the nearest port of ours with a lane until it "
                              + "links up by land: escort those lanes (Logistics) to keep a front supplied.\n"
                              // ((Rework G10) The other lines.)
                              + $"Air support: a squadron put on a front in AIR OPS under an air support order takes up to {100 * FrontEffects.AirMost:0} % off the enemy's attack and defence there, {FrontEffects.AirFull} aircraft for all of it, fewer pro rata. "
                              + $"A blockaded coast: a blockade finished off an enemy port on a fought front holds his divisions on 150 nm of that coast at half-supply strength for {Admiralty.CoastDays:0} days. "
                              + $"Reserves hit: a strike on his reserve takes {LandSites.ReserveLoss:0} strength off it, back in about {LandSites.ReserveBackDays:0} days. An amber line in a row is one of these running there.";

        public override void Refresh() => Refresh(true);

        internal void Refresh(bool shown)
        {
            if (!shown)
            {
                // (Shut: worked out whole again when next shown.)
                _structure.Reset();
                _minute.Reset();
                _railHours.Reset();
                _bucket = long.MinValue;
                return;
            }
            CampaignState state = _sim.State;
            if (Structure(state))
            {
                Rebuild(state);
                return;
            }
            if (_minute.Begin().Add(state.Now.Ticks / TimeSpan.TicksPerMinute).Changed())
                TimeTexts(state);
        }

        // ---- The signature: plain loops, nothing made ----

        private bool Structure(CampaignState state)
        {
            LandFronts fronts = _sim.Fronts;
            FrontState land = state.Fronts;
            bool on = fronts?.On == true;
            ViewSignature s = _structure.Begin().Add(on).Add(state.Definition.fogOfWar);
            if (on)
            {
                s.Add(land.SteppedThrough.Ticks).Add(fronts.OwnerVersion).Add(land.Divisions.Count).Add(state.Now >= _expires);
                // ((Q1.5: perf) The fog's recce and the lanes looked at once every RecceMinutes; the window worked out again only when
                // what they show changed: the enemy's divisions seen (who, how known, where) and the beachheads' lines over the beach.)
                long bucket = state.Now.Ticks / (TimeSpan.TicksPerMinute * RecceMinutes);
                if (bucket != _bucket)
                {
                    _bucket = bucket;
                    _sample = Sample(state, fronts);
                }
                s.Add(_sample);
                // (Our divisions' strength and organisation, raised outside the land war's hour too (a landing's reinforcement).)
                int strength = 0, organisation = 0;
                List<DivisionState> divisions = land.Divisions;
                for (int i = 0; i < divisions.Count; i++)
                    if (divisions[i].SideId == _side)
                    {
                        strength = unchecked(strength + (int)Math.Round(divisions[i].Strength * 10));
                        organisation = unchecked(organisation + (int)Math.Round(divisions[i].Organisation * 10));
                    }
                s.Add(strength).Add(organisation);
                List<BaseThreat> threats = land.Threats;
                s.Add(threats.Count);
                for (int i = 0; i < threats.Count; i++)
                    s.Add(RuntimeHelpers.GetHashCode(threats[i])).Add(threats[i].Deadline.Ticks).Add(threats[i].CellLost);
                List<FrontEvent> events = land.Events;
                s.Add(events.Count);
                if (events.Count > 0)
                    s.Add(events[events.Count - 1].When.Ticks).Add(RuntimeHelpers.GetHashCode(events[events.Count - 1]));
                List<FrontTally> tallies = land.Tallies;
                s.Add(tallies.Count);
                if (tallies.Count > 0)
                    s.Add(tallies[tallies.Count - 1].Hour.Ticks).Add(tallies[tallies.Count - 1].Cells);
                s.Add(land.RailCuts.Count).Add(fronts.Rail?.CutVersion ?? 0);
                List<Beachhead> heads = land.Beachheads;
                s.Add(heads.Count);
                // ((1.0.3, C4) A supply harbour's flag and LandedAt (its unloading's start, then its set-up: shown from then).)
                for (int i = 0; i < heads.Count; i++)
                    s.Add(RuntimeHelpers.GetHashCode(heads[i])).Add(heads[i].Established).Add(heads[i].Divisions.Count).Add(heads[i].Aim?.GetHashCode() ?? 0)
                        .Add(heads[i].Harbour).Add(heads[i].Harbour ? heads[i].LandedAt.Ticks / TimeSpan.TicksPerMinute : 0L);
                s.Add(land.Corps.CutOffSince.Count).Add(land.Corps.Identified.Count).Add(_sim.GuestCounterRevision).Add(_sim.GuestBeachRevision);
                // ((Rework G7)The strike effects running on the fronts: the list is short, and it ends by the clock, not by a change of the state.)
                List<LandSiteEffect> effects = state.LandSiteEffects;
                int running = 0;
                for (int i = 0; i < effects.Count; i++)
                    if (effects[i].Line != null && effects[i].FrontId != null && effects[i].Until > state.Now)
                        running = unchecked(running * 31 + (effects[i].Line.GetHashCode() ^ effects[i].SideId.GetHashCode()));
                s.Add(running);
                // ((Rework G10)What weakens him there, ended by the clock too; the days an order has flown; the squadrons on a front and what each is doing. All short lists.)
                List<FrontEffect> weakened = land.Effects;
                int weakening = 0;
                for (int i = 0; i < weakened.Count; i++)
                    if (weakened[i].Until > state.Now)
                        weakening = unchecked(weakening * 31 + weakened[i].Until.GetHashCode() + weakened[i].Aircraft);
                s.Add(weakening);
                List<AdmiraltyOrder> orders = state.AdmiraltyOrders;
                for (int i = 0; i < orders.Count; i++)
                    if (orders[i].IsAirSupport && orders[i].Status == OrderStatus.Active)
                        s.Add(orders[i].Id).Add((int)orders[i].Progress).Add(orders[i].Deadline.Ticks);
                List<FrontSupport> supports = state.FrontSupports;
                for (int i = 0; i < supports.Count; i++)
                    s.Add(supports[i].Id).Add(supports[i].Count).Add(_sim.Supports.StatusWord(supports[i]).GetHashCode());
            }
            s.Add(_selected?.GetHashCode() ?? 0);
            return s.Changed();
        }

        // What the fog's recce and the lanes show now, as one integer (made once a RecceMinutes: it lists the units seen).
        private int Sample(CampaignState state, LandFronts fronts)
        {
            int h = 17;
            if (state.Definition.fogOfWar)
                foreach (CounterUnit u in _sim.GuestCounters ?? FrontCounters.Visible(state, fronts, _side, _sim.Detection.RecceOf(_side)))
                    if (!u.Ours)
                        h = unchecked(((h * 486187739 + u.Division.Id.GetHashCode()) * 31 + (int)u.Known) * 31 + (u.CellId?.GetHashCode() ?? 0));
            foreach (Beachhead head in state.Fronts.Beachheads)
            {
                if (head.SideId != _side)
                    continue;
                // (Ours: its line over the beach.)
                var (port, value) = fronts.BeachLine(head);
                h = unchecked((h * 486187739 + (port?.id.GetHashCode() ?? 0)) * 31 + (int)Math.Round(value * 1000));
            }
            // ((Rework P7, package U, view 6) The enemy's beachheads his side sees, and each one's state (its line over the beach cut).)
            foreach (EnemyBeachMark mark in _sim.GuestEnemyBeaches ?? EnemyBeachheads.Marks(_sim, _side, _sim.Detection.RecceOf(_side)))
                h = unchecked((h * 486187739 + mark.Key.GetHashCode()) * 31 + (int)mark.State);
            return h;
        }

        // ---- The whole content ----

        private void Rebuild(CampaignState state)
        {
            Builds++;
            _data = FrontsList.Build(_sim, _side, _sim.Fronts?.On == true ? _sim.Detection.RecceOf(_side) : null);
            _expires = _data.Expires;
            Header.Context = _data.Context;
            RowSync.Sync(Rows, _data.Rows, r => r.Key, e => e.Key, Make, (row, e) => row.Fill(e, state, _pictures));
            if (_selected == null || FindRow(_selected) == null)
                _selected = Rows.Count > 0 ? Rows[0].Key : null;
            foreach (FrontRowView row in Rows)
                row.Selected = row.Key == _selected;
            None = !_data.On ? _data.Context + "." : Rows.Count == 0 ? "No fighting on land now." : "";
            Quiet = !_data.On ? "" : _data.Quiet.Length > 0 ? $"Quiet: {_data.Quiet}" : "Quiet: none";
            FootVisibility = _data.On ? Visibility.Visible : Visibility.Collapsed;
            FillDetail(state);
            FillKpis(state);
            // (The selection is part of the signature: kept after it changed here.)
            Structure(state);
            _minute.Begin().Add(state.Now.Ticks / TimeSpan.TicksPerMinute).Changed();
            _railHours.Reset();
            TimeTexts(state, count: false);
        }

        private FrontRowView FindRow(string key)
        {
            foreach (FrontRowView row in Rows)
                if (row.Key == key)
                    return row;
            return null;
        }

        private FrontRowView Make(FrontsEntry e)
        {
            var row = new FrontRowView { Key = e.Key };
            row.SelectCommand = Command("Select a front", () => Select(row.Key));
            row.ShowCommand = Command($"Show {e.Name}", () => _center?.Invoke(row.Centre));
            row.Fill(e, _sim.State, _pictures);
            return row;
        }

        // ((Rework P7, package U, view 5: "Clicking it opens Fronts on its row") A row picked from outside (the map's enemy beachhead marker):
        // selected now if listed, else at the next rebuild.)
        internal void SelectRow(string key)
        {
            if (FindRow(key) != null)
                Select(key);
            else
                _selected = key;
        }

        private void Select(string key)
        {
            if (key == _selected)
                return;
            _selected = key;
            _selectedCorps = null;
            foreach (FrontRowView row in Rows)
                row.Selected = row.Key == key;
            Builds++;
            FillDetail(_sim.State);
            Structure(_sim.State);
            _railHours.Reset();
            TimeTexts(_sim.State, count: false);
        }

        // ---- The header's KPIs (none repeating the top bar's FRONTS box: pockets, attacks) ----

        private void FillKpis(CampaignState state)
        {
            PanelHeader header = Header;
            FrontsWindowData d = _data;
            if (!d.On)
            {
                for (int i = 0; i < PanelHeader.MostKpis; i++)
                    header[i].Clear();
                return;
            }
            header[0].Fill("Our divisions", d.OurDivisions.ToString(CultureInfo.InvariantCulture), d.CutOff > 0 ? $"{d.CutOff} cut off {d.CutOffNear}" : "none cut off", warn: d.CutOff > 0,
                           tip: d.CutOff > 0 ? $"Our divisions on land; {d.CutOff} of them cut off, no supply getting in: they surrender in about three days unless they break out or are relieved" : "Our divisions on land, none cut off");
            int net = d.Taken - d.Lost;
            header[1].Fill("Line, 24 h", net == 0 ? "0 cells" : $"{(net > 0 ? "+" : "−")}{Math.Abs(net)} {(Math.Abs(net) == 1 ? "cell" : "cells")}", $"{d.Taken} taken, {d.Lost} lost",
                           tip: "The cells we took less those we lost on every front in the last 24 hours");
            if (d.Lowest != null)
                header[2].Fill("Lowest supply", $"{(int)Math.Round(100 * Math.Max(0, Math.Min(1, d.Lowest.Supply)))} %", Lower(d.Lowest.Name), warn: d.Lowest.Supply < FrontsList.SupplyWarnBelow,
                               tip: $"Our lowest supply on a front or beachhead: {d.Lowest.Name}. Under {100 * FrontsList.SupplyWarnBelow:0} % an army weakens; cut off it starves");
            else
                header[2].Fill("Lowest supply", "-", "no ground of ours fighting", tip: "Our lowest supply on a front or beachhead: none fighting now");
            int at = 3;
            if (d.RailOn)
                at++;
            // ((Rework P7, package U, view 6) The enemy's beachheads, a warning; the header holds five: with the rail's and ours it takes ours'
            // place (each of ours has its row).)
            if (d.Beachheads > 0 && at + (d.EnemyBeachheads > 0 ? 1 : 0) < PanelHeader.MostKpis)
                header[at++].Fill("Beachheads", d.Beachheads.ToString(CultureInfo.InvariantCulture), d.BeachSub,
                                  tip: "Our beachheads not yet linked to our ground by land: each a row of its own, supplied over the beach");
            if (d.EnemyBeachheads > 0)
                header[at++].Fill("Enemy beachheads", d.EnemyBeachheads.ToString(CultureInfo.InvariantCulture), d.EnemyBeachSub, warn: true,
                                  tip: "The enemy's beachheads we know of, not yet linked to his ground by land: each a row at the top, supplied over the beach; cut its sea lane and it starves");
            for (int i = at; i < PanelHeader.MostKpis; i++)
                header[i].Clear();
            // (RAIL, header[3], on its clock: RailTexts.)
        }

        private static string Lower(string text) => text.StartsWith("Beachhead ", StringComparison.Ordinal) ? "b" + text.Substring(1) : text;

        // ---- The detail on the right ----

        private void FillDetail(CampaignState state)
        {
            FrontRowView row = _selected != null ? FindRow(_selected) : null;
            FrontsEntry e = row?.Entry;
            FrontDetailView d = Detail;
            if (e == null)
            {
                d.Entry = null;
                d.Hash = 0;
                d.BodyVisibility = Visibility.Collapsed;
                d.Empty = _data == null || !_data.On ? "" : "No fighting on land now.";
                d.Corps = new List<CorpsLineView>();
                d.Rail = new List<RailLineView>();
                d.Threats = new List<ThreatLine>();
                d.BasesVisibility = Visibility.Collapsed;
                return;
            }
            if (_selectedCorps == null && e.Corps.Count > 0 || _selectedCorps != null && !e.Corps.Exists(c => c.Counter.Key == _selectedCorps))
                _selectedCorps = e.Corps.Count > 0 ? e.Corps[0].Counter.Key : null;
            int hash = unchecked(e.Hash * 31 + (_selectedCorps?.GetHashCode() ?? 0));
            if (d.Entry != null && d.Entry.Key == e.Key && d.Hash == hash)
            {
                d.Entry = e;
                return;
            }
            d.Entry = e;
            d.Hash = hash;
            d.Empty = "";
            d.BodyVisibility = Visibility.Visible;
            d.FrontVisibility = e.Beach ? Visibility.Collapsed : Visibility.Visible;
            d.BeachVisibility = e.Beach ? Visibility.Visible : Visibility.Collapsed;
            d.Name = e.Name;
            d.Line = e.Line;
            var figures = new List<FrontFigure>();
            foreach (FrontsFigure f in e.Figures)
                figures.Add(new FrontFigure { Key = f.Key.ToUpperInvariant(), Value = f.Value, Sub = f.Sub, Tip = f.Tip, WarnVisibility = f.Warn ? Visibility.Visible : Visibility.Collapsed });
            d.Figures = figures;
            d.StrikeLines = e.StrikeLines;
            // (Rework G10)
            var air = new List<FrontFigure>();
            var airSquadrons = new List<FrontAirLine>();
            if (e.Air != null)
            {
                air.Add(new FrontFigure { Key = "ENEMY ATTACK AND DEFENCE", Value = e.Air.Share, Sub = e.Air.Aircraft, Tip = "What the aircraft that reached the front in the last 24 hours take off the enemy there" });
                air.Add(new FrontFigure { Key = "DAYS FLOWN", Value = e.Air.Days, Sub = e.Air.Due, Tip = "The days on which aircraft reached the front, of those the order needs" });
                foreach (var (unit, what, doing) in e.Air.Squadrons)
                    airSquadrons.Add(new FrontAirLine { Unit = unit, What = what, Doing = doing });
            }
            d.AirFigures = air;
            d.AirSquadrons = airSquadrons;
            d.CorpsHead = e.Beach ? "ASHORE" : "OUR CORPS ON IT";
            var corps = new List<CorpsLineView>();
            foreach (FrontsCorpsLine c in e.Corps)
            {
                CorpsLineView line = CorpsLine(c);
                line.Selected = line.Key == _selectedCorps;
                corps.Add(line);
            }
            d.Corps = corps;
            CorpsLineView chosen = corps.Find(c => c.Selected);
            d.OpenEnabled = chosen != null && _sim.Corps.Definition(chosen.CorpsId) != null;
            d.OpenTip = chosen == null ? "No corps of ours here" : d.OpenEnabled ? $"Open the corps card of {chosen.Name}" : "These divisions belong to no corps: no card";
            var rail = new List<RailLineView>();
            foreach (FrontsRailLine r in e.Rail)
                rail.Add(new RailLineView { Line = r, Name = r.Name, Kind = r.Kind, Bad = r.State != FrontsRailState.Held });
            d.Rail = rail;
            d.RailNote = e.RailNote ? Capital(e.Feed) : "";
            var threats = new List<ThreatLine>();
            foreach (BaseThreat t in e.Threats)
            {
                BaseDefinition b = state.Base(t.BaseId);
                var line = new ThreatLine { Threat = t, Name = b?.name ?? t.BaseId, Icon = b?.kind == BaseKind.AirBase ? BaseGlyphs.Plane : BaseGlyphs.Anchor };
                line.Tell(state);
                threats.Add(line);
            }
            d.Threats = threats;
            d.BasesVisibility = !e.Beach || threats.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            d.OverBeach = e.OverBeach ?? "";
            d.LinkLine = e.LinkLine ?? "";
            // ((Rework P7, package U, view 6) An enemy beachhead: ASHORE and WHAT WE HAVE NEAR IT in place of our corps; no bases heading.)
            d.EnemyVisibility = e.EnemyBeach ? Visibility.Visible : Visibility.Collapsed;
            d.OursVisibility = e.EnemyBeach ? Visibility.Collapsed : Visibility.Visible;
            d.Ashore = e.AshoreLines.ConvertAll(l => new FrontLine { Text = l.Text, State = l.State });
            d.Near = e.NearLines.ConvertAll(l => new FrontLine { Text = l.Text, State = l.State });
            if (e.EnemyBeach)
                d.BasesVisibility = Visibility.Collapsed;
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? "" : char.ToUpperInvariant(text[0]) + text.Substring(1);

        private CorpsLineView CorpsLine(FrontsCorpsLine c)
        {
            CorpsCounter k = c.Counter;
            var (word, back, ink) = CorpsLook.Chip(c.Posture);
            string line = k.CutOff ? $"{FrontRowView.Divisions(k.Divisions)} · cut off {k.CutOffHours} h"
                : c.Cells > 0 ? $"{FrontRowView.Divisions(k.Divisions)} · {(c.Cells == 1 ? "1 cell" : $"{c.Cells} cells")}" : $"{FrontRowView.Divisions(k.Divisions)} · in reserve";
            double strength = Math.Max(0, Math.Min(100, k.Strength)), organisation = Math.Max(0, Math.Min(100, k.Organisation)), supply = Math.Max(0, Math.Min(100, k.Supply));
            var view = new CorpsLineView
            {
                Key = k.Key, CorpsId = k.CorpsId, FrontId = k.FrontId, Counter = CounterView.Ours(k), Name = k.Name ?? "Our divisions", Posture = word, PostureBack = back, PostureInk = ink,
                Line = line,
                StrengthText = $"{strength:0}", StrengthWidth = (float)(CorpsLineView.BarWidth * strength / 100), StrengthFill = CorpsLook.Figure(strength),
                OrganisationText = $"{organisation:0}", OrganisationWidth = (float)(CorpsLineView.BarWidth * organisation / 100), OrganisationFill = CorpsLook.Figure(organisation),
                SupplyText = $"{supply:0}", SupplyInk = CorpsLook.Figure(supply),
                Tip = $"{k.Name ?? "Our divisions"}: strength {strength:0} %, organisation {organisation:0} %, supply {supply:0} %",
            };
            view.SelectCommand = Command("Select a corps", () => SelectCorps(view.Key));
            return view;
        }

        private void SelectCorps(string key)
        {
            _selectedCorps = key;
            CorpsLineView chosen = null;
            foreach (CorpsLineView c in Detail.Corps)
            {
                c.Selected = c.Key == key;
                if (c.Selected)
                    chosen = c;
            }
            Detail.Hash = unchecked((Detail.Entry?.Hash ?? 0) * 31 + (key?.GetHashCode() ?? 0));
            Detail.OpenEnabled = chosen != null && _sim.Corps.Definition(chosen.CorpsId) != null;
            Detail.OpenTip = chosen == null ? "No corps of ours here" : Detail.OpenEnabled ? $"Open the corps card of {chosen.Name}" : "These divisions belong to no corps: no card";
        }

        private void OpenCorps()
        {
            CorpsLineView chosen = Detail.Corps.Find(c => c.Selected);
            if (chosen == null || _sim.Corps.Definition(chosen.CorpsId) == null)
                return;
            _openCorps?.Invoke(chosen.CorpsId, chosen.FrontId);
        }

        // ---- The texts on a clock: each minute the threats' countdowns; the rail's repair hours when one changes ----

        private void TimeTexts(CampaignState state, bool count = true)
        {
            if (_data == null || !_data.On)
                return;
            bool told = false;
            foreach (FrontRowView row in Rows)
                foreach (ThreatLine t in row.Threats)
                {
                    t.Tell(state);
                    told = true;
                }
            foreach (ThreatLine t in Detail.Threats)
            {
                t.Tell(state);
                told = true;
            }
            LandRail rail = _sim.Fronts?.Rail;
            if (_data.RailOn && rail != null)
            {
                ViewSignature hours = _railHours.Begin();
                List<int> cuts = _data.RailCuts;
                for (int i = 0; i < cuts.Count; i++)
                    hours.Add(cuts[i]).Add(rail.RepairedAt(cuts[i]) is DateTime until ? (int)Math.Ceiling((until - state.Now).TotalHours) : -1);
                if (hours.Changed())
                {
                    told = true;
                    RailTexts(state, rail);
                }
            }
            if (told && count)
                Builds++;
        }

        private void RailTexts(CampaignState state, LandRail rail)
        {
            List<int> cuts = _data.RailCuts;
            int first = -1;
            DateTime firstUntil = default;
            foreach (int n in cuts)
                if (rail.RepairedAt(n) is DateTime until)
                {
                    first = n;
                    firstUntil = until;
                    break;
                }
            int live = 0;
            foreach (int n in cuts)
                if (rail.RepairedAt(n) != null)
                    live++;
            Header[3].Fill("Rail", live == 0 ? "no cut" : live == 1 ? "1 cut" : $"{live} cuts",
                           first < 0 ? "every node of ours open" : $"{rail.Nodes[first].name}, repaired in {Math.Max(1, Math.Ceiling((firstUntil - state.Now).TotalHours)):0} h",
                           tip: "Our rail nodes cut by an enemy strike: the ground beyond them starves until they are repaired (24-48 h)");
            foreach (RailLineView r in Detail.Rail)
                r.Tell(rail, state.Now);
            foreach (FrontRowView row in Rows)
                if (row.Entry != null && row.Entry.RailNote && FrontReadout.RailNote(_sim.Fronts, row.Entry.FrontId, _side) is string note)
                {
                    row.Feed = note;
                    if (row.Key == _selected)
                        Detail.RailNote = Capital(note);
                }
        }
    }
}
