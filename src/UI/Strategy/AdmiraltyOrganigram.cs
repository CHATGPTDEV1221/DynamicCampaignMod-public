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
    // ((Rework Q1.8) One card of the organigram: a theatre's,
    // fleet's or sector's node where Core/Sim/Organigram puts it (Place, Width, Height), its look by level (the theatre's card, a fleet's band
    // and body, a sector's header): its commander's portrait (and a fleet's rank insignia, its navy's flag and base), its name and commander,
    // its control in words in its colour (YOU, DIRECT, DELEGATED, YOUR STANCE, VACANT, OUTSIDE; the card's left edge the same colour), its
    // bases as a count, what it holds; a vacant post's Appoint; while a task force is dragged, outlined when it could take it (Can) and when
    // under the mouse (Drop). Its task forces' lines under its header. Kept by node (RowSync).)
    public sealed class OrgBox : Observable
    {
        internal int NodeId;
        private Thickness _place;
        private double _width, _height;
        private string _title = "", _post = "", _summary = "", _stateWord = "", _stateTail = "", _bases = "", _band = "", _label = "", _tip;
        private Brush _fill, _border, _stateBrush;
        private ImageSource _flag;
        private Visibility _theatreVisibility = Visibility.Collapsed, _fleetVisibility = Visibility.Collapsed, _sectorVisibility = Visibility.Collapsed,
            _basesVisibility = Visibility.Collapsed, _appointVisibility = Visibility.Collapsed, _canVisibility = Visibility.Collapsed, _dropVisibility = Visibility.Collapsed;
        public Thickness Place { get => _place; internal set => Set(ref _place, value); }
        public double Width { get => _width; internal set => Set(ref _width, value); }
        public double Height { get => _height; internal set => Set(ref _height, value); }
        public Visibility TheatreVisibility { get => _theatreVisibility; internal set => Set(ref _theatreVisibility, value); }
        public Visibility FleetVisibility { get => _fleetVisibility; internal set => Set(ref _fleetVisibility, value); }
        public Visibility SectorVisibility { get => _sectorVisibility; internal set => Set(ref _sectorVisibility, value); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        // The commander's name (or "No commander"); the post's name (the fleet's or sector's).
        public string Title { get => _title; internal set => Set(ref _title, value); }
        public string Post { get => _post; internal set => Set(ref _post, value); }
        // The theatre's "THEATRE COMMANDER"; a fleet's band right (its base); its navy's flag.
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Band { get => _band; internal set => Set(ref _band, value); }
        public ImageSource Flag { get => _flag; internal set => Set(ref _flag, value); }
        // What it holds ("5 sectors · 9 task forces · 11 bases").
        public string Summary { get => _summary; internal set => Set(ref _summary, value); }
        public string StateWord { get => _stateWord; internal set => Set(ref _stateWord, value); }
        public string StateTail { get => _stateTail; internal set => Set(ref _stateTail, value); }
        public Brush StateBrush { get => _stateBrush; internal set => Set(ref _stateBrush, value); }
        public string Bases { get => _bases; internal set => Set(ref _bases, value); }
        public Visibility BasesVisibility { get => _basesVisibility; internal set => Set(ref _basesVisibility, value); }
        public Visibility AppointVisibility { get => _appointVisibility; internal set => Set(ref _appointVisibility, value); }
        public ICommand AppointCommand { get; internal set; }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public Brush Fill { get => _fill; internal set => Set(ref _fill, value); }
        public Brush Border { get => _border; internal set => Set(ref _border, value); }
        public Visibility CanVisibility { get => _canVisibility; internal set => Set(ref _canVisibility, value); }
        public Visibility DropVisibility { get => _dropVisibility; internal set => Set(ref _dropVisibility, value); }
        // (Where its lines start: under its header, Core's Box.Header.)
        private Thickness _linesMargin;
        public Thickness LinesMargin { get => _linesMargin; internal set => Set(ref _linesMargin, value); }
        public ObservableCollection<OrgLine> Lines { get; } = new ObservableCollection<OrgLine>();
    }

    // (One task force's line in a card: the game's profile of its lead ship, its name, what it does in a few words (in port,
    // its mission) or YOU in orange when the player holds it directly inside a delegated card (an orange mark on its left); dimmed while
    // dragged. Kept by node.)
    public sealed class OrgLine : Observable
    {
        internal int NodeId, MoverId, ParentId;
        private string _name, _doing, _tip;
        private Brush _fill, _doingBrush, _mark;
        private ImageSource _profile;
        private double _opacity = 1;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value); }
        public Brush DoingBrush { get => _doingBrush; internal set => Set(ref _doingBrush, value); }
        public Brush Mark { get => _mark; internal set => Set(ref _mark, value); }
        public ImageSource Profile { get => _profile; internal set => Set(ref _profile, value); }
        public string Tip { get => _tip; internal set => Set(ref _tip, value); }
        public Brush Fill { get => _fill; internal set => Set(ref _fill, value); }
        public double Opacity { get => _opacity; internal set => Set(ref _opacity, value); }
    }

    // ((The right column's "Under his command") One of what the selected card holds: a task force (its profile, name, ships
    // and what it does), a base (its name and kind) or, for a fleet, a sector (its name and commander); its control in words; a click selects it.)
    public sealed class UnderRow : Observable
    {
        internal int NodeId;
        public ImageSource Profile { get; internal set; }
        public Visibility ProfileVisibility { get; internal set; } = Visibility.Collapsed;
        public Visibility BaseVisibility { get; internal set; } = Visibility.Collapsed;
        public string Name { get; internal set; } = "";
        public string Line { get; internal set; } = "";
        public string StateWord { get; internal set; } = "";
        public Brush StateBrush { get; internal set; }
        public ICommand SelectCommand { get; internal set; }
    }

    // ((Rework F5) A link between boxes: an axis-aligned bar.)
    public sealed class OrgLink : Observable
    {
        private Thickness _place;
        private double _width, _height;
        public Thickness Place { get => _place; internal set => Set(ref _place, value); }
        public double Width { get => _width; internal set => Set(ref _width, value); }
        public double Height { get => _height; internal set => Set(ref _height, value); }
    }

    // ((Rework Q1.8, view 3: "the List view stays as the other switch position, with the same row look as the Commanders roster") A line of the
    // list view: a fleet, sector, task force or base of ours in the tree's order (a fleet's or sector's folded by its arrow, indented by level);
    // its status dot, name, commander's picture and title, control, stance and what it does; a click selects it (its commander and steering in
    // the right column, as a box clicked in the organigram). Kept by node (RowSync).)
    public sealed class CommandRow : Observable
    {
        internal int NodeId;
        private string _name, _commander, _control, _stance, _doing;
        private Thickness _indent;
        private double _nameSize = 12;
        private Geometry _expandGlyph;
        private Brush _dot;
        private bool _selected;
        private Visibility _expandVisibility = Visibility.Collapsed, _pictureVisibility = Visibility.Visible;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Commander { get => _commander; internal set => Set(ref _commander, value); }
        public string Control { get => _control; internal set => Set(ref _control, value); }
        public string Stance { get => _stance; internal set => Set(ref _stance, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value); }
        public Thickness Indent { get => _indent; internal set => Set(ref _indent, value); }
        public double NameSize { get => _nameSize; internal set => Set(ref _nameSize, value); }
        public Geometry ExpandGlyph { get => _expandGlyph; internal set => Set(ref _expandGlyph, value); }
        public Visibility ExpandVisibility { get => _expandVisibility; internal set => Set(ref _expandVisibility, value); }
        public ICommand ExpandCommand { get; internal set; }
        public Brush Dot { get => _dot; internal set => Set(ref _dot, value); }
        public bool Selected { get => _selected; internal set => Set(ref _selected, value); }
        public ICommand SelectCommand { get; internal set; }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public Visibility PictureVisibility { get => _pictureVisibility; internal set => Set(ref _pictureVisibility, value); }
    }

    // ((Rework Q1.8, views 3 and 4: "a commander his portrait and his rank insignia") A commander's picture: the mod's portrait
    // when it has one, else an empty dark frame, NO PHOTO; the game's rank insignia for a navy it has them for, else the
    // mod's drawn shoulder board (TopBarView.BoardMarks); his rank in words. Set again only when the person or his rank changes.
    public sealed class CommanderPicture : Observable
    {
        private ImageSource _portrait, _insignia;
        private Geometry _board;
        private string _rank = "";
        private Visibility _portraitVisibility = Visibility.Collapsed, _noPhotoVisibility = Visibility.Visible, _insigniaVisibility = Visibility.Collapsed, _sideBoardVisibility = Visibility.Collapsed, _threeStarsVisibility = Visibility.Collapsed, _boardVisibility = Visibility.Collapsed;
        public ImageSource Portrait { get => _portrait; private set => Set(ref _portrait, value); }
        public Visibility PortraitVisibility { get => _portraitVisibility; private set => Set(ref _portraitVisibility, value); }
        public Visibility NoPhotoVisibility { get => _noPhotoVisibility; private set => Set(ref _noPhotoVisibility, value); }
        public ImageSource Insignia { get => _insignia; private set => Set(ref _insignia, value); }
        public Visibility InsigniaVisibility { get => _insigniaVisibility; private set => Set(ref _insigniaVisibility, value); }
        // The game draws most navies' ranks as a tall board (128 x 256): upright in a row's 22 px it is a sliver, so it is laid on its side.
        public Visibility SideBoardVisibility { get => _sideBoardVisibility; private set => Set(ref _sideBoardVisibility, value); }
        // CareerRecord.InsigniaIsSquashed: the same picture at its true 3:1.
        public Visibility ThreeStarsVisibility { get => _threeStarsVisibility; private set => Set(ref _threeStarsVisibility, value); }
        public Geometry Board { get => _board; private set => Set(ref _board, value); }
        public Visibility BoardVisibility { get => _boardVisibility; private set => Set(ref _boardVisibility, value); }
        public string Rank { get => _rank; private set => Set(ref _rank, value ?? ""); }
        private int _person = -1;
        private string _rankKey;

        // (A post the player holds shows his own picture: he has no CommanderPerson, and NO PHOTO beside "(you)" would be false.)
        private const int ThePlayer = -2;

        internal void ShowPlayer(CampaignState state, IAdmiraltyPictures pictures)
        {
            if (_person == ThePlayer)
                return;
            _person = ThePlayer;
            _rankKey = null;
            Face(pictures?.PlayerPortrait(state));
            NoRank();
        }

        private void Face(ImageSource portrait)
        {
            Portrait = portrait;
            PortraitVisibility = portrait != null ? Visibility.Visible : Visibility.Collapsed;
            NoPhotoVisibility = portrait != null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void NoRank()
        {
            Insignia = null;
            InsigniaVisibility = Visibility.Collapsed;
            SideBoardVisibility = Visibility.Collapsed;
            ThreeStarsVisibility = Visibility.Collapsed;
            BoardVisibility = Visibility.Collapsed;
            Rank = "";
        }

        // `person` null: no photo, no rank.
        internal void Show(CampaignState state, CommanderPerson person, IAdmiraltyPictures pictures)
        {
            if (person?.Id == _person && person?.RankKey == _rankKey && person != null)
                return;
            _person = person?.Id ?? 0;
            _rankKey = person?.RankKey;
            Face(person == null ? null : pictures?.Portrait(CommanderView.PortraitOf(state, person)));
            if (person == null)
            {
                NoRank();
                return;
            }
            int index = AdmiraltyList.RankIndex(person.RankKey);
            ImageSource insignia = pictures?.Insignia(CareerRecord.InsigniaPath(person.Navy, index));
            Insignia = insignia;
            bool upright = insignia != null && insignia.Height > insignia.Width;
            bool threeStars = insignia != null && CareerRecord.InsigniaIsSquashed(person.Navy, index);
            InsigniaVisibility = insignia != null && !upright && !threeStars ? Visibility.Visible : Visibility.Collapsed;
            SideBoardVisibility = upright ? Visibility.Visible : Visibility.Collapsed;
            ThreeStarsVisibility = threeStars ? Visibility.Visible : Visibility.Collapsed;
            Board = insignia != null ? null : AdmiraltyViewModel.Parsed(TopBarView.BoardMarks(index));
            BoardVisibility = insignia != null ? Visibility.Collapsed : Visibility.Visible;
            Rank = Commanders.RankName(state, person);
        }
    }

    // ((Rework Q1.8) A trait as a tag (its name in its kind's colour, what it does in its tip) or with its text (the record).)
    public sealed class TraitTag : Observable
    {
        internal string Key;
        public string Name { get; internal set; }
        public string Text { get; internal set; }
        public string Tip { get; internal set; }
        public Brush Brush { get; internal set; }
        public ICommand Command { get; internal set; }
    }

    // ((Rework Q1.8, view 3: "Priorities in order (with up and down)") One of a fleet's or sector's priorities: its place, its name, up and down.)
    public sealed class PriorityRow : Observable
    {
        public string Number { get; internal set; }
        public string Name { get; internal set; }
        public ICommand UpCommand { get; internal set; }
        public ICommand DownCommand { get; internal set; }
        public bool CanUp { get; internal set; }
        public bool CanDown { get; internal set; }
    }

    // ((Rework Q1.8, view 3) The selected box's or row's right column: its commander (picture, "Sector commander", name, post · since, rank,
    // traits), then the steering that were the list's lines (Control, Stance, Priorities in order, Call me for, a sector's Escort cap, a fleet's
    // Fleet base; whose each is and "Let the commander set it"), what it is doing; Show, Assign to sector (its choices), Relieve (two clicks).
    public sealed class CommandDetail : Observable
    {
        private Visibility _visibility = Visibility.Collapsed, _personVisibility = Visibility.Collapsed, _controlVisibility = Visibility.Collapsed, _steerVisibility = Visibility.Collapsed,
            _stanceLetVisibility = Visibility.Collapsed, _prioritiesLetVisibility = Visibility.Collapsed, _callMeLetVisibility = Visibility.Collapsed, _capVisibility = Visibility.Collapsed,
            _fleetBaseVisibility = Visibility.Collapsed, _fleetBaseLetVisibility = Visibility.Collapsed, _showVisibility = Visibility.Collapsed, _assignButtonVisibility = Visibility.Collapsed,
            _assignVisibility = Visibility.Collapsed, _relieveVisibility = Visibility.Collapsed, _vacantVisibility = Visibility.Collapsed, _readStanceVisibility = Visibility.Collapsed;
        private string _label = "", _name = "", _postLine = "", _controlNote = "", _stanceOwner = "", _prioritiesOwner = "", _callMeOwner = "", _cap = "", _fleetBaseOwner = "", _doing = "",
            _relieveText = RelieveLabel, _relieveTip, _readStance = "";
        private double _steerOpacity = 1;
        public const string RelieveLabel = "Relieve", ConfirmText = "Relieve? Click again";
        public Visibility Visibility { get => _visibility; internal set => Set(ref _visibility, value); }
        public CommanderPicture Picture { get; } = new CommanderPicture();
        public string Label { get => _label; internal set => Set(ref _label, value); }
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string PostLine { get => _postLine; internal set => Set(ref _postLine, value); }
        public Visibility PersonVisibility { get => _personVisibility; internal set => Set(ref _personVisibility, value); }
        public Visibility VacantVisibility { get => _vacantVisibility; internal set => Set(ref _vacantVisibility, value); }
        public ObservableCollection<TraitTag> Traits { get; } = new ObservableCollection<TraitTag>();
        // (What it holds: its task forces and bases (a fleet: its sectors), each selectable.)
        public ObservableCollection<UnderRow> Under { get; } = new ObservableCollection<UnderRow>();
        private Visibility _underVisibility = Visibility.Collapsed;
        private string _underCount = "", _reportsTo = "";
        public Visibility UnderVisibility { get => _underVisibility; internal set => Set(ref _underVisibility, value); }
        public string UnderCount { get => _underCount; internal set => Set(ref _underCount, value); }
        public string ReportsTo { get => _reportsTo; internal set => Set(ref _reportsTo, value); }
        public ObservableCollection<SwitchChoice> Control { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility ControlVisibility { get => _controlVisibility; internal set => Set(ref _controlVisibility, value); }
        public string ControlNote { get => _controlNote; internal set => Set(ref _controlNote, value); }
        public Visibility SteerVisibility { get => _steerVisibility; internal set => Set(ref _steerVisibility, value); }
        public double SteerOpacity { get => _steerOpacity; internal set => Set(ref _steerOpacity, value); }
        public ObservableCollection<SwitchChoice> Stance { get; } = new ObservableCollection<SwitchChoice>();
        public string StanceOwner { get => _stanceOwner; internal set => Set(ref _stanceOwner, value); }
        public Visibility StanceLetVisibility { get => _stanceLetVisibility; internal set => Set(ref _stanceLetVisibility, value); }
        private ICommand _StanceLet;
        public ICommand StanceLetCommand { get => _StanceLet; internal set => Set(ref _StanceLet, value); }
        // (A task force's or base's stance, set in its MISSION panel or base screen: read here.)
        public string ReadStance { get => _readStance; internal set => Set(ref _readStance, value); }
        public Visibility ReadStanceVisibility { get => _readStanceVisibility; internal set => Set(ref _readStanceVisibility, value); }
        public ObservableCollection<PriorityRow> Priorities { get; } = new ObservableCollection<PriorityRow>();
        public string PrioritiesOwner { get => _prioritiesOwner; internal set => Set(ref _prioritiesOwner, value); }
        public Visibility PrioritiesLetVisibility { get => _prioritiesLetVisibility; internal set => Set(ref _prioritiesLetVisibility, value); }
        private ICommand _PrioritiesLet;
        public ICommand PrioritiesLetCommand { get => _PrioritiesLet; internal set => Set(ref _PrioritiesLet, value); }
        public ObservableCollection<SwitchChoice> CallMe { get; } = new ObservableCollection<SwitchChoice>();
        public string CallMeOwner { get => _callMeOwner; internal set => Set(ref _callMeOwner, value); }
        public Visibility CallMeLetVisibility { get => _callMeLetVisibility; internal set => Set(ref _callMeLetVisibility, value); }
        private ICommand _CallMeLet;
        public ICommand CallMeLetCommand { get => _CallMeLet; internal set => Set(ref _CallMeLet, value); }
        public string Cap { get => _cap; internal set => Set(ref _cap, value); }
        public Visibility CapVisibility { get => _capVisibility; internal set => Set(ref _capVisibility, value); }
        private ICommand _capDownCommand, _capUpCommand;
        public ICommand CapDownCommand { get => _capDownCommand; internal set => Set(ref _capDownCommand, value); }
        public ICommand CapUpCommand { get => _capUpCommand; internal set => Set(ref _capUpCommand, value); }
        public ObservableCollection<SwitchChoice> FleetBase { get; } = new ObservableCollection<SwitchChoice>();
        public string FleetBaseOwner { get => _fleetBaseOwner; internal set => Set(ref _fleetBaseOwner, value); }
        public Visibility FleetBaseVisibility { get => _fleetBaseVisibility; internal set => Set(ref _fleetBaseVisibility, value); }
        public Visibility FleetBaseLetVisibility { get => _fleetBaseLetVisibility; internal set => Set(ref _fleetBaseLetVisibility, value); }
        private ICommand _fleetBaseLetCommand;
        public ICommand FleetBaseLetCommand { get => _fleetBaseLetCommand; internal set => Set(ref _fleetBaseLetCommand, value); }
        public string Doing { get => _doing; internal set => Set(ref _doing, value); }
        public ICommand ShowCommand { get; internal set; }
        public Visibility ShowVisibility { get => _showVisibility; internal set => Set(ref _showVisibility, value); }
        public ICommand AssignCommand { get; internal set; }
        public Visibility AssignButtonVisibility { get => _assignButtonVisibility; internal set => Set(ref _assignButtonVisibility, value); }
        public ObservableCollection<SwitchChoice> AssignOptions { get; } = new ObservableCollection<SwitchChoice>();
        public Visibility AssignVisibility { get => _assignVisibility; internal set => Set(ref _assignVisibility, value); }
        public ICommand RelieveCommand { get; internal set; }
        public string RelieveText { get => _relieveText; internal set => Set(ref _relieveText, value); }
        public string RelieveTip { get => _relieveTip; internal set => Set(ref _relieveTip, value); }
        public Visibility RelieveVisibility { get => _relieveVisibility; internal set => Set(ref _relieveVisibility, value); }
        internal readonly TwoClick Confirm = new TwoClick();
    }

    // --- (Rework Q1.8; Rework F5; reworked to be clearer and easier
    // to use) The Command tab: the presets as one segmented switch, the Organigram / List switch, the
    // (i) with the rules; the organigram at 100 % (no zoom, no pan: a tall one scrolls), the theatre's card on top, a column per fleet, its
    // sectors under it, each card its commander's portrait and its control in words, its task forces as lines with their lead ship's profile; a
    // vacant post's card with Appoint in place (the red band under the chart cut); the right column the selected card's commander, what it
    // holds and its steering. What goes where is Core/Sim/Organigram's and the presets Core/State/CommandPresets' (pure, tested); this binds
    // them, and answers the mouse (UI/Strategy/OrganigramPan: a click selects, a task force's line dragged onto another sector assigns it, every
    // card that could take it outlined). The geometry rebuilt only on a change of the tree (its nodes, task forces) or of the view's width, the
    // cards' texts on a change of what they show, the right column on a change of the selected node; plain loops into integers each tick
    // (WalkCommand). Cut: Fit and the wheel's zoom, folding in the chart (the list keeps it), the status dots' legend. ---
    public sealed partial class AdmiraltyViewModel
    {
        internal static readonly Brush DotYou = Chosen, DotDelegated = GoodBar, DotChanged = Strained, DotVacant = WarnText;
        internal static readonly Brush StateOutside = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));
        private static readonly Brush NoFill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        private static readonly Brush BoxFill = new SolidColorBrush(Color.FromArgb(255, 0x24, 0x26, 0x29));
        private static readonly Brush SelectedFill = new SolidColorBrush(Color.FromArgb(255, 0x2A, 0x26, 0x20));
        private static readonly Brush BoxEdge = new SolidColorBrush(Color.FromArgb(255, 0x3F, 0x41, 0x47));
        private static readonly Brush SelectedLine = new SolidColorBrush(Color.FromArgb(0x40, 0xF0, 0xA0, 0x30));
        private static readonly Brush DoingText = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1));
        internal static readonly Geometry FoldedGlyph = Geometry.Parse("M 0,0 L 6,4 L 0,8 Z"), OpenGlyph = Geometry.Parse("M 0,0 L 8,0 L 4,6 Z");
        private static readonly Dictionary<string, Geometry> Geometries = new Dictionary<string, Geometry>();

        // (A path parsed once; a bad one: nothing drawn, logged once.)
        internal static Geometry Parsed(string data)
        {
            if (string.IsNullOrEmpty(data))
                return null;
            if (!Geometries.TryGetValue(data, out Geometry geometry))
            {
                try
                {
                    geometry = Geometry.Parse(data);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Admiralty: a path that doesn't parse ({e.Message}): {data}");
                    geometry = null;
                }
                Geometries[data] = geometry;
            }
            return geometry;
        }

        private bool SharedControl => _sim.State.Command?.HumanOnly == true;
        public Visibility PresetVisibility => SharedControl ? Visibility.Collapsed : Visibility.Visible;
        public string CommandRule => SharedControl
            ? "Both players command friendly forces directly. Select a card to review its commander or drag a task force to another sector."
            : "Click a card or a task force's line for its commander and steering on the right; at a fleet's or the theatre's post, drag a task force's line onto another sector's card "
                                     + "to assign it there (every card that can take it is outlined; right-click cancels). A fleet's or sector's commander, released, runs everything under it you don't keep: its sectors' "
                                     + "commanders give their task forces work inside their sector, its fleet's commander moves task forces between its sectors. Their stance, "
                                     + "priorities and Call me for pass down to what is under them, except what you set yourself there. A direct order (a mission, a course) "
                                     + "gives you direct control again. A group's own stance and limits are set in its MISSION panel; a base's in its screen's Command tab.";

        private readonly HashSet<int> _folded = new HashSet<int>();
        private bool _assigning;
        private bool _listView;
        private Organigram.Layout _layout;
        private int _selectedId, _dropOn, _dragged;
        public const string PresetConfirmText = "Click again";
        // (The Control switch's tips: switchable, or why not.)
        public const string DirectTip = "Command it yourself (no order is given)", DelegatedTip = "Release it to its commander (no order is given)",
            OutsideTip = "Outside your command: run by its commanders.", OwnTip = "Your own command.";
        private readonly TwoClick _presetConfirm = new TwoClick();
        private CommandPreset? _presetArmed;

        public ObservableCollection<OrgBox> OrgBoxes { get; } = new ObservableCollection<OrgBox>();
        public ObservableCollection<OrgLink> OrgLinks { get; } = new ObservableCollection<OrgLink>();
        public ObservableCollection<SwitchChoice> Presets { get; } = new ObservableCollection<SwitchChoice>();
        public ObservableCollection<SwitchChoice> Views { get; } = new ObservableCollection<SwitchChoice>();
        public ObservableCollection<CommandRow> CommandRows { get; } = new ObservableCollection<CommandRow>();
        public CommandDetail Selected { get; } = new CommandDetail();
        private double _orgWidth = 100, _orgHeight = 100, _orgViewWidth = 1300;
        private string _ghostText;
        private Visibility _noSelectionVisibility = Visibility.Visible;
        public double OrgWidth { get => _orgWidth; private set => Set(ref _orgWidth, value); }
        public double OrgHeight { get => _orgHeight; private set => Set(ref _orgHeight, value); }
        private double _orgScale = 1, _orgShownHeight = 100;
        public double OrgScale { get => _orgScale; private set => Set(ref _orgScale, value); }
        public double OrgShownHeight { get => _orgShownHeight; private set => Set(ref _orgShownHeight, value); }
        public string GhostText { get => _ghostText; private set => Set(ref _ghostText, value); }
        public Visibility OrganigramVisibility => _listView ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ListVisibility => _listView ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoSelectionVisibility { get => _noSelectionVisibility; private set => Set(ref _noSelectionVisibility, value); }
        public ICommand OpenCommandersCommand { get; private set; }

        private void MakeOrganigram()
        {
            OpenCommandersCommand = Command("Open the Commanders tab", () => Tabs.Choose(CommandersTab));
            foreach (CommandPreset p in CommandPresets.All)
            {
                CommandPreset preset = p;
                Presets.Add(new SwitchChoice(CommandPresets.Name(preset), HostCommand(_sim, "Command tab preset", () => ApplyPreset(preset)), CommandPresets.Tip(preset)));
            }
            Views.Add(new SwitchChoice("Organigram", Command("Command tab view", () => ChooseView(false)), "The command as a chart: theatre, fleets, sectors and what each commands", true));
            Views.Add(new SwitchChoice("List", Command("Command tab view", () => ChooseView(true)), "The command as a list, grouped by fleet and sector"));
            CommandDetail d = Selected;
            d.Control.Add(new SwitchChoice("Direct control", HostCommand(_sim, "Command tab direct control", () => SetControl(false)), DirectTip));
            d.Control.Add(new SwitchChoice("Delegated", HostCommand(_sim, "Command tab release", () => SetControl(true)), DelegatedTip));
            foreach (Stance s in new[] { Stance.Defend, Stance.Hold, Stance.Attack })
            {
                Stance stance = s;
                d.Stance.Add(new SwitchChoice(CommandRules.Describe(stance), Command("Command tab steering", () => Direct("stance", (int)stance, n => _sim.State.Command.PlayerSets(n, CommandRules.StanceKey, st => st.Stance = stance))),
                    $"Takes on an enemy at {CommandRules.Odds(stance):0.0} times its strength or better. A sector: Defend guards its bases only, Hold one patrol, Attack two hunts and strikes on enemy bases (decided by its fleet)."));
            }
            foreach (CallMe c in new[] { CallMe.Important, CallMe.Every, CallMe.None })
            {
                CallMe call = c;
                d.CallMe.Add(new SwitchChoice(CommandRules.Describe(call), Command("Command tab steering", () => Direct("call-me", (int)call, n => _sim.State.Command.PlayerSets(n, CommandRules.CallMeKey, st => st.CallMe = call))),
                    "Which battles of the groups under it come to you on the contact screen; the others are left to their commanders (auto-resolved)."));
            }
            d.StanceLetCommand = Command("Command tab let the commander set it", () => LetSteer(CommandRules.StanceKey));
            d.PrioritiesLetCommand = Command("Command tab let the commander set it", () => LetSteer(CommandRules.PrioritiesKey));
            d.CallMeLetCommand = Command("Command tab let the commander set it", () => LetSteer(CommandRules.CallMeKey));
            d.CapDownCommand = Command("Command tab escort cap", () => Direct("escort-cap", -1, n => n.EscortCap = Math.Max(0, n.EscortCap - CommandRules.EscortCapStep)));
            d.CapUpCommand = Command("Command tab escort cap", () => Direct("escort-cap", 1, n => n.EscortCap = Math.Min(CommandRules.MostEscortCap, n.EscortCap + CommandRules.EscortCapStep)));
            d.FleetBaseLetCommand = Command("Command tab fleet base back", () => SetFleetBase(null));
            d.ShowCommand = Command("Command tab show", () => ShowNode(_selectedId));
            d.AssignCommand = Command("Command tab assign to sector", () =>
            {
                _assigning = !_assigning;
                _detailSignature.Reset();
                Refresh();
            });
            d.RelieveCommand = Command("Command tab relieve", RelieveSelected);
        }

        private void ResetCommand()
        {
            _geometrySignature.Reset();
            _boxesSignature.Reset();
            _detailSignature.Reset();
            _commandHeaderSignature.Reset();
            _listSignature.Reset();
        }

        // ---- The walk: the tree into integers (plain loops) ----

        private int _treeHash, _contentHash, _doingHash, _linesHash, _units, _delegated, _directGroups, _directBases, _delegatedGroups, _delegatedBases, _vacant, _takeoverMinutes = -1;
        private readonly ViewSignature _geometrySignature = new ViewSignature(), _boxesSignature = new ViewSignature(), _detailSignature = new ViewSignature(),
            _commandHeaderSignature = new ViewSignature(), _listSignature = new ViewSignature();

        private void WalkCommand(CampaignState state)
        {
            CommandTree tree = state.Command;
            int geometry = 17, content = 17, doing = 17, lines = 17, units = 0, delegated = 0, directGroups = 0, directBases = 0, delegatedGroups = 0, delegatedBases = 0;
            if (tree != null)
            {
                List<CommandNode> nodes = tree.Nodes;
                List<TaskForce> groups = state.TaskForces;
                for (int i = 0; i < nodes.Count; i++)
                {
                    CommandNode n = nodes[i];
                    bool exists = n.Level != CommandLevel.TaskForce;
                    TaskForce found = null;
                    if (!exists)
                        for (int j = 0; j < groups.Count && found == null; j++)
                            if (groups[j].Id == n.MoverId)
                                found = groups[j];
                    exists |= found != null;
                    // (A task force's line says where it is and its mission, and shows its lead ship: in what it is doing.)
                    if (found != null)
                        lines = unchecked(((lines * 31 + AdmiraltyList.Hash(found.PortId)) * 31 + MissionHash(found.Mission))
                                          * 31 + found.Ships.Count + (found.Ships.Count > 0 ? AdmiraltyList.Hash(found.Ships[0].UnitIni) : 0));
                    // (Odd multipliers only: an even one shifts the first nodes' changes out of the 32 bits.)
                    geometry = unchecked((((geometry * 31 + n.Id) * 31 + n.ParentId) * 7 + (int)n.Level) * 5 + (n.Lost ? 2 : 0) + (exists ? 1 : 0));
                    bool automatic = n.Level != CommandLevel.Theatre && tree.Automatic(n);
                    content = unchecked(((((content * 31 + n.Id) * 31 + n.PersonId) * 5 + (automatic ? 2 : 0) + (n.Detached ? 1 : 0)) * 7 + (int)n.Steering.Stance) * 5 + (int)n.Steering.CallMe);
                    content = unchecked((content * 31 + n.EscortCap) * 31 + (n.NeedsOrders ? 1 : 0));
                    // (What its commander reports it is doing: the list and the right column show it, the cards their own short line.)
                    doing = unchecked(doing * 31 + AdmiraltyList.Hash(n.Doing) + (n.FreeHand ? 1 : 0));
                    content = unchecked(content * 31 + AdmiraltyList.Hash(n.Commander));
                    content = unchecked(((content * 7 + n.Locked.Count) * 7 + n.Given.Count) * 7 + n.SetByCommander.Count);
                    for (int k = 0; k < n.Locked.Count; k++)
                        content = unchecked(content * 31 + AdmiraltyList.Hash(n.Locked[k]));
                    for (int k = 0; k < n.Given.Count; k++)
                        content = unchecked(content * 31 + AdmiraltyList.Hash(n.Given[k]));
                    for (int k = 0; k < n.SetByCommander.Count; k++)
                        content = unchecked(content * 31 + AdmiraltyList.Hash(n.SetByCommander[k]));
                    List<CommandPriority> priorities = n.Steering.Priorities;
                    if (priorities != null)
                        for (int k = 0; k < priorities.Count; k++)
                            content = unchecked(content * 5 + (int)priorities[k] + 1);
                    if (!exists || n.Level == CommandLevel.Base && n.Lost || n.Level != CommandLevel.TaskForce && n.Level != CommandLevel.Base)
                        continue;
                    units++;
                    if (automatic)
                    {
                        delegated++;
                        if (n.Level == CommandLevel.TaskForce)
                            delegatedGroups++;
                        else
                            delegatedBases++;
                    }
                    else if (n.Level == CommandLevel.TaskForce)
                        directGroups++;
                    else
                        directBases++;
                }
                geometry = unchecked((geometry * 31 + tree.PlayerNodeId) * 3 + (tree.SectorsBuilt ? 1 : 0));
                foreach (int id in _folded)
                    geometry = unchecked(geometry + id * 7919);
                geometry = unchecked(geometry * 31 + _folded.Count);
                // (The fleets' bases: a base changing hands, a pick of the player's.)
                List<BaseDefinition> bases = state.Definition.bases;
                for (int i = 0; i < bases.Count; i++)
                {
                    string holder = state.OwnerOf(bases[i].id);
                    content = unchecked(content * 3 + (holder == state.PlayerSideId ? 1 : holder == null ? 0 : 2));
                }
                // (The player's fleet-base picks by their count: a SortedDictionary's enumerator allocates, even empty; a pick is only ever made
                // here, SetFleetBase, which rebuilds the column itself.)
                content = unchecked(content * 31 + state.FleetBaseChoices.Count);
                if (SharedControl) content = unchecked(content * 31 + state.FleetBasesVersion);
                // ((Q1.8) The player's own rank, in his "(you)" box, row and column: a promotion shown at once.)
                content = unchecked(content * 31 + PlayerCommander.RankIndex(state));
            }
            _treeHash = geometry;
            _contentHash = content;
            _linesHash = lines;
            _doingHash = unchecked(doing * 31 + lines);
            _units = units;
            _delegated = delegated;
            _directGroups = directGroups;
            _directBases = directBases;
            _delegatedGroups = delegatedGroups;
            _delegatedBases = delegatedBases;
        }

        // (A strike or a return sent elsewhere reads anew) What MissionNames words a task force's mission from: its kind
        // and whichever target it names.
        private static int MissionHash(GroupMission m) => m == null ? -1 : unchecked(
            ((((((int)m.Kind * 7919 + m.TargetId) * 31 + AdmiraltyList.Hash(m.BaseId)) * 31 + m.SiteOrderId) * 31 + AdmiraltyList.Hash(m.RailNodeId)) * 31 + AdmiraltyList.Hash(m.CellId)) * 31 + AdmiraltyList.Hash(m.FrontId));

        private void RefreshCommand(CampaignState state)
        {
            CommandTree tree = state.Command;
            if (tree == null)
                return;
            if (!_listView && _geometrySignature.Begin().Add(_treeHash).Add((int)Math.Round(_orgViewWidth)).Changed())
                BuildGeometry(state);
            // (What the lines say: the task forces' missions and ports, _linesHash; a commander's own report is not on a card.)
            if (!_listView && _boxesSignature.Begin().Add(_treeHash).Add(_contentHash).Add(_linesHash).Add(_staffHash).Add(_selectedId).Add(_takeoverMinutes).Changed())
                BuildBoxes(state);
            if (_listView && _listSignature.Begin().Add(_treeHash).Add(_contentHash).Add(_doingHash).Add(_staffHash).Add(_selectedId).Changed())
                BuildList(state);
            if (_detailSignature.Begin().Add(_treeHash).Add(_contentHash).Add(_doingHash).Add(_staffHash).Add(_selectedId).Add(_assigning).Add(_takeoverMinutes).Changed())
                BuildDetail(state);
            if (_commandHeaderSignature.Begin().Add(_directGroups).Add(_directBases).Add(_delegatedGroups).Add(_delegatedBases).Add(_vacant).Add(_takeoverMinutes).Add(_contentHash).Add(_treeHash).Changed())
                BuildCommandHeader(state);
            // (A preset's confirmation not given in time: its label back.)
            if (_presetArmed != null && !_presetConfirm.Armed(DateTime.UtcNow))
            {
                _presetArmed = null;
                RefreshPresets(state);
            }
            // (Relieve armed and not confirmed in time: its label back.)
            if (!Selected.Confirm.Armed(DateTime.UtcNow) && Selected.RelieveText != CommandDetail.RelieveLabel)
                Selected.RelieveText = CommandDetail.RelieveLabel;
        }

        private void BuildCommandHeader(CampaignState state)
        {
            Built("command header");
            Header.Context = !_listView && state.Command?.SectorsBuilt == true && Career.PostAssigns(state) ? "Who commands what · drag a task force onto a sector to assign it" : "Who commands what · click a card for its commander and steering";
            Header[0].Fill("Direct", $"{_directGroups} TFs", $"{_directBases} {(_directBases == 1 ? "base" : "bases")}", tip: "Task forces and bases under your direct control");
            Header[1].Fill("Delegated", $"{_delegatedGroups} TFs", $"{_delegatedBases} {(_delegatedBases == 1 ? "base" : "bases")}", tip: "Task forces and bases run by their commanders");
            // ((A line such as "every post has its comman..." was cut by the tile) Its line short enough for the tile; the long
            // form in its tip.)
            Header[2].Fill("Posts", _vacant == 0 ? "all filled" : $"{_vacant} vacant", _vacant == 0 ? "none vacant" : _takeoverMinutes >= 0 ? $"new CO in {_takeoverMinutes} min" : "being appointed",
                _vacant > 0, _vacant == 0 ? "Every post has its commander"
                    : "Posts waiting for their new commander: pick among three in the Commanders tab, else the first takes over");
            Header[3].Clear();
            Header[4].Clear();
            RefreshPresets(state);
        }

        // The presets (the one the tree is at lit; an armed one says "Click again").
        private void RefreshPresets(CampaignState state)
        {
            CommandPreset? now = CommandPresets.Current(state.Command);
            for (int i = 0; i < Presets.Count; i++)
            {
                CommandPreset p = CommandPresets.All[i];
                Presets[i].On = now == p;
                Presets[i].Name = _presetArmed == p ? PresetConfirmText : CommandPresets.Name(p);
                Presets[i].Tip = _presetArmed == p ? $"{CommandPresets.Name(p)}: this replaces the settings you made node by node. Click again to apply it." : CommandPresets.Tip(p);
            }
        }

        private void ApplyPreset(CommandPreset preset)
        {
            if (SharedControl) return;
            // ((F5a) Over settings made node by node (no preset matches), a second click on the same preset: TwoClick.)
            if (CommandPresets.Current(_sim.State.Command) == null)
            {
                if (_presetArmed != preset)
                    _presetConfirm.Disarm();
                _presetArmed = preset;
                if (!_presetConfirm.Click(DateTime.UtcNow))
                {
                    RefreshPresets(_sim.State);
                    return;
                }
            }
            _presetArmed = null;
            _presetConfirm.Disarm();
            string note = CommandPresets.Apply(_sim.State, preset);
            _sim.State.Command.Sync(_sim.State);
            if (!string.IsNullOrEmpty(note))
                _pictures?.Alert(note);
            ResetCommand();
            Refresh();
        }

        private void ChooseView(bool list)
        {
            _listView = list;
            Views[0].On = !list;
            Views[1].On = list;
            OnChanged(nameof(OrganigramVisibility));
            OnChanged(nameof(ListVisibility));
            ResetCommand();
            Refresh();
        }

        // ---- The organigram ----

        // (The view's width (OrganigramPan, on a change): the columns fitted to it.)
        internal void OrgViewWidth(double width)
        {
            if (width < 200 || Math.Abs(width - _orgViewWidth) < 1)
                return;
            _orgViewWidth = width;
            Refresh();
        }

        private void BuildGeometry(CampaignState state)
        {
            Built("organigram");
            _layout = Organigram.Build(state, state.Command, _orgViewWidth);
            OrgWidth = Math.Max(100, _layout.Width);
            OrgHeight = Math.Max(100, _layout.Height);
            RowSync.Sync(OrgLinks, _layout.Links.ToList(), _ => 0, _ => 0, l => new OrgLink(), null);
            for (int i = 0; i < OrgLinks.Count; i++)
            {
                Organigram.Link l = _layout.Links[i];
                OrgLinks[i].Place = new Thickness((float)l.X, (float)l.Y, 0, 0);
                OrgLinks[i].Width = l.Width;
                OrgLinks[i].Height = l.Height;
            }
            RowSync.Sync(OrgBoxes, _layout.Boxes, b => b.NodeId, b => b.NodeId, b => new OrgBox { NodeId = b.NodeId, AppointCommand = OpenCommandersCommand }, null);
            for (int i = 0; i < OrgBoxes.Count; i++)
            {
                Organigram.Box b = _layout.Boxes[i];
                OrgBox box = OrgBoxes[i];
                box.Place = new Thickness((float)b.X, (float)b.Y, 0, 0);
                box.Width = b.Width;
                box.Height = b.Height;
                box.TheatreVisibility = b.Level == CommandLevel.Theatre ? Visibility.Visible : Visibility.Collapsed;
                box.FleetVisibility = b.Level == CommandLevel.Fleet ? Visibility.Visible : Visibility.Collapsed;
                box.SectorVisibility = b.Level == CommandLevel.Sector ? Visibility.Visible : Visibility.Collapsed;
                box.LinesMargin = new Thickness(9, (float)b.Header, 8, 0);
            }
            // (Wider than the view only when even the narrowest columns don't fit (a large interface scale): drawn smaller to fit
            // its width, never wider than 100 %, never panned.)
            OrgScale = Math.Min(1, _orgViewWidth / Math.Max(1, _layout.Width));
            OrgShownHeight = Math.Max(100, _layout.Height) * OrgScale;
            _boxesSignature.Reset();
        }

        // (The list view's folding: its arrows only.)
        private void Fold(int nodeId)
        {
            if (!_folded.Remove(nodeId))
                _folded.Add(nodeId);
            Refresh();
        }

        private void BuildBoxes(CampaignState state)
        {
            Built("boxes");
            CommandTree tree = state.Command;
            if (_selectedId != 0 && tree.Node(_selectedId) == null)
                _selectedId = 0;
            (int fleets, int sectors, int groups, int bases) total = (0, 0, 0, 0);
            foreach (Organigram.Box b in _layout.Boxes)
            {
                total.groups += b.Units.Count;
                total.bases += b.Bases;
                if (b.Level == CommandLevel.Fleet)
                    total.fleets++;
                else if (b.Level == CommandLevel.Sector)
                    total.sectors++;
            }
            for (int i = 0; i < OrgBoxes.Count && i < _layout.Boxes.Count; i++)
            {
                OrgBox box = OrgBoxes[i];
                Organigram.Box b = _layout.Boxes[i];
                FillBox(state, box, b, total);
                RowSync.Sync(box.Lines, b.Units, l => l.NodeId, id => id, id => new OrgLine { NodeId = id }, null);
                foreach (OrgLine line in box.Lines)
                    FillLine(state, line);
            }
            MarkDrag();
        }

        private static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

        private void FillBox(CampaignState state, OrgBox box, Organigram.Box b, (int Fleets, int Sectors, int Groups, int Bases) total)
        {
            CommandTree tree = state.Command;
            CommandNode node = tree.Node(b.NodeId);
            if (node == null)
                return;
            bool theatre = node.Level == CommandLevel.Theatre, you = theatre ? !tree.HasPost || tree.PlayerNodeId == node.Id : tree.PlayerNodeId == node.Id;
            CommanderPerson person = you || theatre ? null : Commanders.PersonOf(state, node);
            if (you)
                box.Picture.ShowPlayer(state, _pictures);
            else
                box.Picture.Show(state, person, _pictures);
            box.Fill = b.NodeId == _selectedId ? SelectedFill : BoxFill;
            box.Border = b.NodeId == _selectedId ? Chosen : BoxEdge;
            (string word, string tail, Brush brush) = StateOf(state, node);
            box.StateWord = word;
            box.StateTail = tail;
            box.StateBrush = brush;
            box.Bases = $"{b.Bases}";
            box.BasesVisibility = b.Bases > 0 && node.Level == CommandLevel.Sector && (person != null || you) ? Visibility.Visible : Visibility.Collapsed;
            box.AppointVisibility = node.Level != CommandLevel.Theatre && !you && person == null ? Visibility.Visible : Visibility.Collapsed;
            box.Post = theatre ? "Theatre commander" : node.Commander;
            if (theatre)
            {
                box.Label = "THEATRE COMMANDER";
                box.Title = you ? PlayerCommander.Title(state) : node.Commander;
                box.Summary = string.Join(" · ", new[]
                {
                    total.Fleets > 0 ? Count(total.Fleets, "fleet", "fleets") : null, total.Sectors > 0 ? Count(total.Sectors, "sector", "sectors") : null,
                    Count(total.Groups, "task force", "task forces"), Count(total.Bases, "base", "bases"),
                }.Where(p => p != null));
                box.Tip = you ? $"The theatre: you. {(tree.SectorsBuilt ? "Its own lines: task forces given to no sector." : "Its lines: your task forces.")}"
                                + (Organigram.TakesDrops(state, node) ? " Drop a task force's line here to take it under the theatre (given to no sector)." : "")
                    : "The theatre: run by its commanders above your command.";
                return;
            }
            box.Title = you ? PlayerCommander.Title(state) : person != null ? Commanders.Title(state, person) : VacantLine(state, node);
            (int groups, int bases, int sectors) = CountsUnder(state, node);
            box.Summary = string.Join(" · ", new[]
            {
                sectors > 0 ? Count(sectors, "sector", "sectors") : null, Count(groups, "task force", "task forces"), Count(bases, "base", "bases"),
            }.Where(p => p != null));
            if (node.Level == CommandLevel.Fleet)
            {
                FleetDefinition fleet = state.Definition.Fleet(node.FleetId);
                // Its base now: the player's pick, or the port it moved to when its own was lost (the depot chain's).
                box.Band = FleetBaseOf(state, fleet)?.name ?? "";
                box.Flag = _pictures?.Flag(Commanders.Book(state).Navy(fleet?.navy)?.nations?.FirstOrDefault());
            }
            box.Tip = node.Level == CommandLevel.Fleet
                ? $"{node.Commander}: its commander, released, moves task forces between its sectors and decides their land-attack strikes. Click for its commander and steering."
                : $"{node.Commander}{(b.Bases > 0 ? $" · {Count(b.Bases, "base", "bases")}" : "")}: its commander, released, gives its task forces work inside the sector. "
                  + (Organigram.TakesDrops(state, node) ? "Drop a task force's line here to assign it. " : "") + "Click for its commander and steering.";
        }

        private void FillLine(CampaignState state, OrgLine line)
        {
            CommandTree tree = state.Command;
            CommandNode node = tree.Node(line.NodeId);
            if (node == null)
                return;
            bool automatic = tree.Automatic(node);
            CommandNode above = tree.Superior(node);
            bool held = !automatic && above != null && above.Level != CommandLevel.Theatre && tree.Automatic(above);
            TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId);
            // Task groups are folded into the sector card. The immediate
            // parent is the relationship the host will validate.
            line.ParentId = node.ParentId;
            line.MoverId = node.MoverId;
            line.Name = node.Commander;
            line.Profile = group != null && group.Ships.Count > 0 ? _pictures?.Profile(group.Ships[0].UnitIni) : null;
            line.Fill = line.NodeId == _selectedId ? SelectedLine : NoFill;
            line.Mark = held ? Chosen : NoFill;
            bool needs = automatic && node.NeedsOrders;
            line.Doing = held ? "YOU" : needs ? "needs orders" : ShortDoing(state, group);
            line.DoingBrush = held || needs ? Chosen : DoingText;
            line.Tip = $"Task force {node.Commander} · {Commanders.Who(state, node)}\n"
                       + (automatic ? "Run by its commander" : node.Detached ? "Under your direct control (taken by a direct order)" : "Under your direct control")
                       + $" · {CommandRules.Describe(node.Steering.Stance)}" + (needs ? " · needs orders" : "")
                       + (Organigram.Draggable(state, line.NodeId) ? "\nDrag it onto another sector's card to assign it there." : "") + "\nClick for its commander and controls.";
        }

        // A task force in a few words: "in port Sasebo", its mission ("patrol", "escort Convoy 3"), else "at sea".
        private string ShortDoing(CampaignState state, TaskForce group)
        {
            if (group == null)
                return "";
            if (group.PortId != null)
                return $"in port {state.Base(group.PortId)?.name}";
            string mission = MissionNames.Of(_sim, group);
            return string.IsNullOrEmpty(mission) ? "at sea" : char.ToLowerInvariant(mission[0]) + mission.Substring(1);
        }

        // ((Control in words, the card's edge in the same colour, no legend) A card's control: YOU (the player's own post or
        // theatre), VACANT, DIRECT (under his direct control), YOUR STANCE (released, its stance set by him) or DELEGATED (with its stance), in
        // the status dots' colours; OUTSIDE in grey for one outside his command (Career).
        internal static (string Word, string Tail, Brush Brush) StateOf(CampaignState state, CommandNode node)
        {
            CommandTree tree = state.Command;
            if (node.Level == CommandLevel.Theatre)
                return !tree.HasPost || tree.PlayerNodeId == node.Id ? ("YOU", "", DotYou) : ("OUTSIDE", " · above your command", StateOutside);
            if (tree.PlayerNodeId == node.Id)
                return ("YOU", " · your post", DotYou);
            if (Commanders.PersonOf(state, node) == null)
                return ("VACANT", "", DotVacant);
            string stance = $" · {CommandRules.Describe(node.Steering.Stance)}";
            if (!Career.CommandsNode(state, node))
                return ("OUTSIDE", stance, StateOutside);
            if (!tree.Automatic(node))
                return ("DIRECT", node.Detached ? " · by a direct order" : " · yours", DotYou);
            return node.Locked.Contains(CommandRules.StanceKey) ? ("YOUR STANCE", stance, DotChanged) : ("DELEGATED", stance, DotDelegated);
        }

        // Its status dot (the list's rows): vacant red; you or under your direct control orange; delegated with a stance you set amber; delegated green.
        private static Brush DotOf(CampaignState state, CommandNode node)
        {
            CommandTree tree = state.Command;
            if (node.Level == CommandLevel.Theatre)
                return !tree.HasPost || tree.PlayerNodeId == node.Id ? DotYou : DotDelegated;
            if (tree.PlayerNodeId == node.Id)
                return DotYou;
            if (Commanders.PersonOf(state, node) == null)
                return DotVacant;
            if (!tree.Automatic(node))
                return DotYou;
            return node.Locked.Contains(CommandRules.StanceKey) ? DotChanged : DotDelegated;
        }

        // The task forces, bases and sectors under a node (all below it).
        private static (int Groups, int Bases, int Sectors) CountsUnder(CampaignState state, CommandNode top)
        {
            CommandTree tree = state.Command;
            int groups = 0, bases = 0, sectors = 0;
            foreach (CommandNode n in tree.Nodes)
            {
                if (n == top || !Below(tree, n, top))
                    continue;
                if (n.Level == CommandLevel.Sector)
                    sectors++;
                else if (n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId))
                    groups++;
                else if (n.Level == CommandLevel.Base && !n.Lost)
                    bases++;
            }
            return (groups, bases, sectors);
        }

        private static bool Below(CommandTree tree, CommandNode node, CommandNode top)
        {
            for (int guard = 0; node != null && guard < 64; guard++)
            {
                if (node.ParentId == top.Id)
                    return true;
                node = node.ParentId == 0 ? null : tree.Node(node.ParentId);
            }
            return false;
        }

        // A vacant post's commander line: "No commander · new CO in 48 min".
        private string VacantLine(CampaignState state, CommandNode node)
        {
            Replacement open = Commanders.StaffOf(state)?.ReplacementFor(node.Id);
            if (open == null)
                return "No commander · being appointed";
            return $"No commander · new CO in {TakeoverMinutes(state, open)} min";
        }

        internal static int TakeoverMinutes(CampaignState state, Replacement open) =>
            (int)Math.Ceiling(Math.Max(0, Commanders.ReplaceHours * 60 - (state.Now - open.Opened).TotalMinutes));

        // ---- The list view ----

        private void BuildList(CampaignState state)
        {
            Built("list");
            CommandTree tree = state.Command;
            if (_selectedId != 0 && tree.Node(_selectedId) == null)
                _selectedId = 0;
            List<(CommandNode Node, int Depth)> lines = tree.Lines(state, _folded);
            RowSync.Sync(CommandRows, lines, r => r.NodeId, l => l.Node.Id, l =>
            {
                var row = new CommandRow { NodeId = l.Node.Id };
                row.ExpandCommand = Command("Command tab fold", () => Fold(row.NodeId));
                row.SelectCommand = Command("Command tab select", () => SelectNode(row.NodeId));
                return row;
            }, null);
            for (int i = 0; i < CommandRows.Count; i++)
                FillRow(state, CommandRows[i], lines[i].Node, lines[i].Depth);
        }

        private void FillRow(CampaignState state, CommandRow row, CommandNode node, int depth)
        {
            CommandTree tree = state.Command;
            bool header = node.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.Theatre, automatic = node.Level != CommandLevel.Theatre && tree.Automatic(node);
            row.Indent = new Thickness((float)(depth * CommandRules.IndentPx), 0, 0, 0);
            row.NameSize = header ? 13 : 12;
            row.ExpandVisibility = header ? Visibility.Visible : Visibility.Collapsed;
            row.ExpandGlyph = _folded.Contains(node.Id) ? FoldedGlyph : OpenGlyph;
            row.Selected = node.Id == _selectedId;
            row.Dot = DotOf(state, node);
            if (node.Level == CommandLevel.Theatre)
            {
                row.Name = Career.CommandsNode(state, node) ? "Under the theatre (yours)" : "Under the theatre";
                row.Commander = "";
                row.Control = "";
                row.Stance = "";
                row.Doing = "Task forces given to no sector, and bases outside the sectors";
                row.PictureVisibility = Visibility.Collapsed;
                row.Picture.Show(state, null, _pictures);
                return;
            }
            CommanderPerson person = Commanders.PersonOf(state, node);
            row.Name = node.Commander;
            row.Commander = tree.PlayerNodeId == node.Id ? $"{PlayerCommander.Title(state)} (you)" : person != null ? Commanders.Title(state, person) : "Vacant";
            row.PictureVisibility = Visibility.Visible;
            if (tree.PlayerNodeId == node.Id)
                row.Picture.ShowPlayer(state, _pictures);
            else
                row.Picture.Show(state, person, _pictures);
            row.Control = !Career.CommandsNode(state, node) ? "Outside your command" : tree.PlayerNodeId == node.Id ? "Your command" : automatic ? "Delegated" : "Direct control";
            row.Stance = CommandRules.Describe(node.Steering.Stance);
            row.Doing = DoingOf(node, automatic);
        }

        private static string DoingOf(CommandNode node, bool automatic)
        {
            bool header = node.Level is CommandLevel.Fleet or CommandLevel.Sector;
            return !automatic ? node.Detached ? "Taken by a direct order" : "Under your direct control"
                : header ? node.Doing ?? (node.Level == CommandLevel.Fleet ? "Running its sectors" : "Running its task forces")
                : node.Level != CommandLevel.TaskForce ? node.Doing ?? "Running its air operations"
                : node.NeedsOrders ? "Needs orders" : node.Doing ?? (node.FreeHand ? "On a free hand" : "On its mission");
        }

        // ---- The selected node: the right column ----

        private void SelectNode(int nodeId)
        {
            _selectedId = nodeId == _selectedId ? 0 : nodeId;
            _assigning = false;
            Selected.Confirm.Disarm();
            Selected.RelieveText = CommandDetail.RelieveLabel;
            Refresh();
        }

        private void BuildDetail(CampaignState state)
        {
            Built("command detail");
            CommandTree tree = state.Command;
            CommandDetail d = Selected;
            CommandNode node = _selectedId == 0 ? null : tree.Node(_selectedId);
            if (node == null)
            {
                _selectedId = 0;
                d.Visibility = Visibility.Collapsed;
                NoSelectionVisibility = Visibility.Visible;
                return;
            }
            d.Visibility = Visibility.Visible;
            NoSelectionVisibility = Visibility.Collapsed;
            bool theatre = node.Level == CommandLevel.Theatre, you = theatre && (!tree.HasPost || tree.PlayerNodeId == node.Id) || tree.PlayerNodeId == node.Id;
            bool automatic = !theatre && tree.Automatic(node), inside = Career.CommandsNode(state, node), header = node.Level is CommandLevel.Fleet or CommandLevel.Sector;
            CommanderPerson person = you || theatre ? null : Commanders.PersonOf(state, node);
            if (SharedControl && d.Confirm.Show(Core.Multiplayer.DecisionGuard.Appointment(person)))
                d.RelieveText = CommandDetail.RelieveLabel;
            FillCommanderHead(state, d, node);
            FillUnder(state, node);
            FillDetailRest(state, d, node, theatre, you, automatic, inside, header, person);
        }

        // ((1.0.5, C3) The card's head: his picture, post, name, rank, traits, whom he reports to; the Command tab's card and the Situation tab's alike.)
        private void FillCommanderHead(CampaignState state, CommandDetail d, CommandNode node)
        {
            CommandTree tree = state.Command;
            bool theatre = node.Level == CommandLevel.Theatre, you = theatre && (!tree.HasPost || tree.PlayerNodeId == node.Id) || tree.PlayerNodeId == node.Id;
            CommanderPerson person = you || theatre ? null : Commanders.PersonOf(state, node);
            d.Label = node.Level switch
            {
                CommandLevel.Theatre => "THEATRE",
                CommandLevel.Fleet => "FLEET COMMANDER",
                CommandLevel.Sector => "SECTOR COMMANDER",
                CommandLevel.TaskForce => "TASK FORCE COMMANDER",
                _ => "BASE COMMANDER",
            };
            if (you)
                d.Picture.ShowPlayer(state, _pictures);
            else
                d.Picture.Show(state, person, _pictures);
            d.Name = you ? $"{PlayerCommander.Title(state)} (you)" : theatre ? node.Commander : person != null ? Commanders.Title(state, person) : "Vacant";
            d.PostLine = theatre ? "The theatre" : person != null ? $"{node.Commander} · since {TimeText.At(person.Since)}" : node.Commander;
            d.PersonVisibility = person != null ? Visibility.Visible : Visibility.Collapsed;
            d.VacantVisibility = person == null && !you && !theatre ? Visibility.Visible : Visibility.Collapsed;
            CommanderBook book = Commanders.Book(state);
            d.Traits.Clear();
            if (person != null)
                foreach (string t in person.Traits)
                {
                    CommanderView.TraitLine line = CommanderView.Line(book, t);
                    d.Traits.Add(new TraitTag { Key = t, Name = line.Name, Tip = line.Tip, Brush = KindBrush(line.Kind) });
                }
            CommandNode above = theatre ? null : tree.Superior(node);
            CommanderPerson boss = above == null || above.Level == CommandLevel.Theatre || above.Id == tree.PlayerNodeId ? null : Commanders.PersonOf(state, above);
            d.ReportsTo = above == null ? "" : above.Id == tree.PlayerNodeId || above.Level == CommandLevel.Theatre && !tree.HasPost ? "Reports to you"
                : boss != null ? $"Reports to {Commanders.Title(state, boss)}" : above.Level == CommandLevel.Theatre ? "Reports to the theatre" : $"Reports to {above.Commander}";
        }

        // The rest of the Command tab's card: control, steering, what it is doing, its buttons.
        private void FillDetailRest(CampaignState state, CommandDetail d, CommandNode node, bool theatre, bool you, bool automatic, bool inside, bool header, CommanderPerson person)
        {
            CommandTree tree = state.Command;
            // Control: a task force's, base's, fleet's or sector's, inside the player's command and not his post.
            bool switchable = !theatre && inside && !you;
            if (tree.HumanOnly) switchable = false;
            d.ControlVisibility = theatre || tree.HumanOnly ? Visibility.Collapsed : Visibility.Visible;
            d.Control[0].On = !automatic;
            d.Control[1].On = automatic;
            d.ControlNote = tree.HumanOnly ? "Shared campaign. Human control only." : !inside ? "Outside your command" : you ? "Your command" : node.Detached ? "Taken by a direct order" : "";
            // ((Q1.8) Each time from the constants: a node outside or his own post never leaves its tip on the next one.)
            string locked = tree.HumanOnly ? d.ControlNote : !inside ? OutsideTip : OwnTip;
            d.Control[0].Tip = switchable ? DirectTip : locked;
            d.Control[1].Tip = switchable ? DelegatedTip : locked;
            _controlSwitchable = switchable;
            // The steering: a fleet's and sector's (dimmed but editable under direct control).
            bool steer = header && inside;
            d.SteerVisibility = steer ? Visibility.Visible : Visibility.Collapsed;
            d.SteerOpacity = automatic ? 1 : 0.55;
            d.ReadStanceVisibility = !steer && !theatre ? Visibility.Visible : Visibility.Collapsed;
            d.ReadStance = node.Level == CommandLevel.TaskForce && SharedControl ? "Shared direct control" : node.Level == CommandLevel.TaskForce ? $"{CommandRules.Describe(node.Steering.Stance)} · set in its MISSION panel"
                : node.Level == CommandLevel.Base ? $"{CommandRules.Describe(node.Steering.Stance)} · set in its base screen's Command tab" : CommandRules.Describe(node.Steering.Stance);
            if (steer)
                FillSteering(state, node);
            d.Doing = theatre ? "Task forces given to no sector, and bases outside the sectors" : DoingOf(node, automatic);
            d.ShowVisibility = node.Level == CommandLevel.Fleet || theatre ? Visibility.Collapsed : Visibility.Visible;
            bool assignable = node.Level == CommandLevel.TaskForce && tree.SectorsBuilt && Career.AssignRefused(state, node.MoverId, tree.SectorOf(node)?.SectorId) == null;
            d.AssignButtonVisibility = assignable ? Visibility.Visible : Visibility.Collapsed;
            d.AssignVisibility = assignable && _assigning ? Visibility.Visible : Visibility.Collapsed;
            d.AssignOptions.Clear();
            if (assignable && _assigning)
                foreach (SwitchChoice option in AssignOptionsOf(node))
                    d.AssignOptions.Add(option);
            CommanderView.Card card = person != null ? CommanderView.CardOf(state, node) : null;
            d.RelieveVisibility = card?.CanRelieve == true ? Visibility.Visible : Visibility.Collapsed;
            d.RelieveTip = card?.RelieveTip;
        }

        // (("Under his command") A theatre's or sector's task forces then bases, a fleet's sectors; each its control in words
        // and a click to select it. None for a task force or base.
        private void FillUnder(CampaignState state, CommandNode node)
        {
            CommandTree tree = state.Command;
            CommandDetail d = Selected;
            d.Under.Clear();
            var rows = new List<CommandNode>();
            if (node.Level == CommandLevel.Fleet)
                rows.AddRange(tree.SectorsOf(node).OrderBy(s => s.Id));
            else if (node.Level is CommandLevel.Theatre or CommandLevel.Sector)
                rows.AddRange(CommandTree.UnitsUnder(tree.Nodes.ToLookup(n => n.ParentId), new HashSet<int>(state.TaskForces.Select(t => t.Id)), node));
            int groups = 0, bases = 0;
            foreach (CommandNode n in rows)
            {
                (string word, _, Brush brush) = StateOf(state, n);
                var row = new UnderRow { NodeId = n.Id, Name = n.Commander, StateWord = word, StateBrush = brush };
                int id = n.Id;
                row.SelectCommand = Command("Command tab select", () => SelectNode(id));
                if (n.Level == CommandLevel.TaskForce)
                {
                    groups++;
                    TaskForce group = state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId);
                    row.Profile = group != null && group.Ships.Count > 0 ? _pictures?.Profile(group.Ships[0].UnitIni) : null;
                    row.ProfileVisibility = Visibility.Visible;
                    int ships = group?.Ships.Count ?? 0;
                    row.Line = $"{Count(ships, "ship", "ships")} · {ShortDoing(state, group)}";
                }
                else if (n.Level == CommandLevel.Base)
                {
                    bases++;
                    row.BaseVisibility = Visibility.Visible;
                    row.Line = n.Doing ?? "base";
                }
                else
                {
                    CommanderPerson person = Commanders.PersonOf(state, n);
                    row.Line = n.Id == tree.PlayerNodeId ? $"{PlayerCommander.Title(state)} (you)" : person != null ? Commanders.Title(state, person) : VacantLine(state, n);
                }
                d.Under.Add(row);
            }
            d.UnderVisibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            d.UnderCount = node.Level == CommandLevel.Fleet ? Count(rows.Count, "sector", "sectors") : $"{Count(groups, "task force", "task forces")} · {Count(bases, "base", "bases")}";
        }

        private bool _controlSwitchable;

        private void FillSteering(CampaignState state, CommandNode node)
        {
            CommandTree tree = state.Command;
            CommandDetail d = Selected;
            Steering steering = node.Steering;
            Stance[] stances = { Stance.Defend, Stance.Hold, Stance.Attack };
            for (int i = 0; i < d.Stance.Count; i++)
                d.Stance[i].On = steering.Stance == stances[i];
            d.StanceOwner = Owner(tree.SteeringOwner(node, CommandRules.StanceKey));
            d.StanceLetVisibility = node.Locked.Contains(CommandRules.StanceKey) ? Visibility.Visible : Visibility.Collapsed;
            CallMe[] calls = { CallMe.Important, CallMe.Every, CallMe.None };
            if (SharedControl)
            {
                int sector = node.Id;
                ICommand Cap(int step) => Command("Command tab escort cap", () =>
                {
                    if (sector != _selectedId || _sim.State.Command.Node(sector)?.Level != CommandLevel.Sector)
                    {
                        _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                        return;
                    }
                    Direct("escort-cap", step, n => n.EscortCap = Math.Min(CommandRules.MostEscortCap,
                        Math.Max(0, n.EscortCap + step * CommandRules.EscortCapStep)));
                });
                d.CapDownCommand = Cap(-1);
                d.CapUpCommand = Cap(1);
                string stance = Core.Multiplayer.DecisionGuard.SteeringValue(node, CommandRules.StanceKey);
                string call = Core.Multiplayer.DecisionGuard.SteeringValue(node, CommandRules.CallMeKey);
                string priorities = Core.Multiplayer.DecisionGuard.PriorityOrder(node);
                for (int i = 0; i < stances.Length; ++i)
                {
                    var choice = stances[i];
                    d.Stance[i].Command = Command("Command tab stance", () => Direct("stance", (int)choice,
                        n => tree.PlayerSets(n, CommandRules.StanceKey, st => st.Stance = choice), reviewed: stance));
                }
                for (int i = 0; i < calls.Length; ++i)
                {
                    var choice = calls[i];
                    d.CallMe[i].Command = Command("Command tab call me", () => Direct("call-me", (int)choice,
                        n => tree.PlayerSets(n, CommandRules.CallMeKey, st => st.CallMe = choice), reviewed: call));
                }
                d.StanceLetCommand = Command("Release stance", () => LetSteer(CommandRules.StanceKey, stance));
                d.PrioritiesLetCommand = Command("Release priorities", () => LetSteer(CommandRules.PrioritiesKey, priorities));
                d.CallMeLetCommand = Command("Release call setting", () => LetSteer(CommandRules.CallMeKey, call));
            }
            for (int i = 0; i < d.CallMe.Count; i++)
                d.CallMe[i].On = steering.CallMe == calls[i];
            d.CallMeOwner = Owner(tree.SteeringOwner(node, CommandRules.CallMeKey));
            d.CallMeLetVisibility = node.Locked.Contains(CommandRules.CallMeKey) ? Visibility.Visible : Visibility.Collapsed;
            List<CommandPriority> ranked = Ranked(steering);
            string reviewed = state.Command.HumanOnly ? Core.Multiplayer.DecisionGuard.PriorityOrder(node) : null;
            void Shift(int index, int step)
            {
                if (reviewed != null && reviewed != Core.Multiplayer.DecisionGuard.PriorityOrder(_sim.State.Command?.Node(_selectedId)))
                {
                    _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                    Refresh();
                    return;
                }
                MovePriority(index, step);
            }
            d.Priorities.Clear();
            for (int i = 0; i < ranked.Count; i++)
            {
                int at = i;
                d.Priorities.Add(new PriorityRow
                {
                    Number = $"{i + 1}", Name = CommandRules.Describe(ranked[i]), CanUp = i > 0, CanDown = i < ranked.Count - 1,
                    UpCommand = Command("Command tab priority up", () => Shift(at, -1)),
                    DownCommand = Command("Command tab priority down", () => Shift(at, 1)),
                });
            }
            d.PrioritiesOwner = Owner(tree.SteeringOwner(node, CommandRules.PrioritiesKey));
            d.PrioritiesLetVisibility = node.Locked.Contains(CommandRules.PrioritiesKey) ? Visibility.Visible : Visibility.Collapsed;
            d.CapVisibility = node.Level == CommandLevel.Sector ? Visibility.Visible : Visibility.Collapsed;
            d.Cap = $"{node.EscortCap} points a day";
            FillFleetBase(state, node);
        }

        // "set by you" / "from 7th Fleet" / "its commander's", as the line under a switch says it.
        private static string Owner(string owner) => string.IsNullOrEmpty(owner) ? "" : char.ToLowerInvariant(owner[0]) + owner.Substring(1);

        private static List<CommandPriority> Ranked(Steering steering) =>
            steering.Priorities is List<CommandPriority> own && own.Count > 0 ? own : Core.AI.Commander.DefaultPriorities(Core.AI.Commander.GroupKind.Other, false);

        private void MovePriority(int at, int by) => Direct("priority", by, n => _sim.State.Command.PlayerSets(n, CommandRules.PrioritiesKey, st =>
        {
            List<CommandPriority> now = Ranked(st).ToList();
            int to = at + by;
            if (at < 0 || at >= now.Count || to < 0 || to >= now.Count)
                return;
            (now[at], now[to]) = (now[to], now[at]);
            st.Priorities = now;
        }), at);

        // A fleet's base (the depot chain on): its ports held in its sectors, the base now lit; "Let the campaign set it" drops the pick.
        private void FillFleetBase(CampaignState state, CommandNode node)
        {
            CommandDetail d = Selected;
            d.FleetBase.Clear();
            string side = state.PlayerSideId;
            FleetDefinition fleet = node.Level == CommandLevel.Fleet ? state.Definition.Fleet(node.FleetId) : null;
            if (fleet == null || !SupplyChain.On(state, side))
            {
                d.FleetBaseVisibility = Visibility.Collapsed;
                d.FleetBaseLetVisibility = Visibility.Collapsed;
                return;
            }
            BaseDefinition now = SupplyChain.HubOf(state, side, fleet);
            bool picked = state.FleetBaseChoices.ContainsKey(SupplyChain.Key(side, fleet));
            BaseDefinition depot = SupplyChain.DepotOf(state, side, fleet);
            d.FleetBaseVisibility = Visibility.Visible;
            d.FleetBaseLetVisibility = picked ? Visibility.Visible : Visibility.Collapsed;
            d.FleetBaseOwner = now == null ? "none left: its bases draw from the nearest depot"
                : (picked ? "set by you" : now.id == fleet.@base ? "the campaign's" : "handed over (its base lost)")
                  + (depot != null && depot.id != now.id ? $" · supplied from {depot.name}" : state.IsDepot(now) ? " · a depot itself" : "");
            var request = new Core.Multiplayer.Decision { Kind = "fleet-base", Id = node.Id };
            string reviewed = SharedControl ? Core.Multiplayer.DecisionGuard.Expected(state, request) : null;
            void ChooseBase(string id)
            {
                if (SharedControl && (request.Id != _selectedId || reviewed == null ||
                    reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim.State, request)))
                {
                    _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                    Refresh();
                    return;
                }
                SetFleetBase(id);
            }
            if (SharedControl) d.FleetBaseLetCommand = Command("Command tab fleet base back", () => ChooseBase(null));
            foreach (BaseDefinition b in SupplyChain.PortsOf(state, side, fleet))
            {
                string id = b.id;
                d.FleetBase.Add(new SwitchChoice(b.name, Command("Command tab fleet base", () => ChooseBase(id)),
                    $"Base the {fleet.name} at {b.name}: its ports and airfields draw their supplies from there (a fleet base holds twice a port's stock), and new ships and "
                    + $"aircraft for it join there. If {b.name} is lost, the fleet moves to its largest port still held for the time being; your pick is kept and the fleet "
                    + $"returns to {b.name} when it is retaken.", b.id == now?.id));
            }
        }

        private void SetFleetBase(string baseId)
        {
            CommandNode node = _sim.State.Command?.Node(_selectedId);
            if (node?.Level != CommandLevel.Fleet)
                return;
            string fleetId = node.FleetId;
            string refused = _sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision { Kind = "fleet-base", Id = node.Id, Place = baseId }, StaffNotice("Fleet base"))
                : Career.CommandsNode(_sim.State, _sim.State.Command?.FleetNode(fleetId)) ? _sim.SetFleetBase(fleetId, baseId) : "That fleet is outside your command.";
            if (refused != null)
                _pictures?.Alert(refused);
            _detailSignature.Reset();
            _boxesSignature.Reset();
            Refresh();
        }

        // A change to the selected node's steering (in Career only inside the player's post), passed down at once.
        private void Direct(string kind, int count, Action<CommandNode> act, int index = 0, string reviewed = null)
        {
            var request = new Core.Multiplayer.Decision { Kind = kind, Id = _selectedId, Count = count, Index = index, Expected = reviewed };
            if (SharedControl && kind is "stance" or "call-me" &&
                (reviewed == null || reviewed != Core.Multiplayer.DecisionGuard.Expected(_sim.State, request)))
            {
                _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                Refresh();
                return;
            }
            if (_sim.GuestView)
            {
                var error = _sim.Decide(request, StaffNotice("Command settings"));
                if (error != null) _pictures?.Alert(error);
            }
            else Steer(act);
        }

        private void Steer(Action<CommandNode> act)
        {
            if (_sim.State.Command?.Node(_selectedId) is CommandNode now && Career.CommandsNode(_sim.State, now))
                act(now);
            Refresh();
        }

        private void LetSteer(string key, string reviewed = null)
        {
            if (SharedControl && (reviewed == null ||
                reviewed != Core.Multiplayer.DecisionGuard.SteeringValue(_sim.State.Command.Node(_selectedId), key)))
            {
                _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                Refresh();
                return;
            }
            if (_sim.GuestView)
            {
                var error = _sim.Decide(new Core.Multiplayer.Decision { Kind = "let-steer", Id = _selectedId, Text = key, Expected = reviewed }, StaffNotice("Release setting"));
                if (error != null) _pictures?.Alert(error);
                return;
            }
            if (_sim.State.Command?.Node(_selectedId) is CommandNode now)
                _sim.State.Command.LetCommanderSteer(now, key);
            Refresh();
        }

        // Direct control or delegated (no order is given): a task force's, base's, fleet's or sector's, inside the player's command, never his post.
        private void SetControl(bool delegated)
        {
            CommandTree tree = _sim.State.Command;
            CommandNode now = tree?.Node(_selectedId);
            if (tree?.HumanOnly == true) return;
            if (now == null || now.Level == CommandLevel.Theatre || !_controlSwitchable || !Career.CommandsNode(_sim.State, now) || now.Id == tree.PlayerNodeId)
                return;
            bool automatic = tree.Automatic(now);
            if (delegated == automatic)
                return;
            if (automatic)
                tree.Set(now, Automation.Manual);
            else if (now.Detached)
                tree.ReturnToAutomatic(now);
            else
                tree.Set(now, Automation.Automatic);
            tree.Sync(_sim.State);
            Refresh();
        }

        private void ShowNode(int nodeId)
        {
            CampaignState state = _sim.State;
            CommandNode now = state.Command?.Node(nodeId);
            if (now?.Level == CommandLevel.TaskForce && state.TaskForces.FirstOrDefault(t => t.Id == now.MoverId) is TaskForce group)
                _showTaskForce?.Invoke(group);
            else if (now?.BaseId != null && state.Base(now.BaseId) is BaseDefinition b)
                _center?.Invoke(state.Position(b));
            else if (now?.Level == CommandLevel.Sector && state.Sectors is SectorMap map && map.Index(now.SectorId) is int i && i >= 0 && i < map.Labels.Length)
                _center?.Invoke(map.Labels[i]);
        }

        private void RelieveSelected()
        {
            CommandDetail d = Selected;
            var holder = _sim.State.Command?.Node(_selectedId);
            if (!Core.Multiplayer.DecisionGuard.SameAppointment(_sim.State, holder, d.Confirm))
            {
                d.Confirm.Disarm();
                d.RelieveText = CommandDetail.RelieveLabel;
                _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                // Do not let the next already-queued click arm the replacement.
                // Its own presentation tick will publish the new appointment.
                _detailSignature.Reset();
                return;
            }
            if (!d.Confirm.Click(DateTime.UtcNow, _selectedId, holder?.PersonId ?? 0))
            {
                d.RelieveText = CommandDetail.ConfirmText;
                return;
            }
            d.RelieveText = CommandDetail.RelieveLabel;
            string refused = _sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision
                { Kind = "relieve", Id = _selectedId, Target = holder?.PersonId ?? 0, Expected = d.Confirm.Displayed }, StaffNotice("Relief"))
                : Commanders.Relieve(_sim.State, holder);
            if (refused != null)
                _pictures?.Alert(refused);
            Refresh();
        }

        // A task force's choices: the Theatre (his own), then every sector by its fleet, its own lit. No order: who commands it changes.
        private List<SwitchChoice> AssignOptionsOf(CommandNode node)
        {
            CommandTree tree = _sim.State.Command;
            int moverId = node.MoverId;
            CommandNode now = tree.Superior(node);
            int reviewedParent = node.ParentId;
            var options = new List<SwitchChoice>();
            SwitchChoice Option(string text, bool chosen, string sectorId) => new SwitchChoice(text, Command("Command tab assign", () =>
            {
                string refused = _sim.State.Command.NodeOf(moverId)?.ParentId != reviewedParent
                    ? Core.Multiplayer.DecisionGuard.Conflict
                    : _sim.GuestView ? _sim.Decide(new Core.Multiplayer.Decision { Kind = "sector", Id = moverId, Text = sectorId }, StaffNotice("Sector assignment"))
                    : Career.AssignRefused(_sim.State, moverId, sectorId) ?? _sim.State.Command.AssignToSector(_sim.State, moverId, sectorId);
                if (refused != null)
                    _pictures?.Alert(refused);
                _assigning = false;
                Refresh();
            }), sectorId == null ? "Under the theatre: yours, given to no sector." : $"Its sector's commander gives it work when released, inside {text}.", chosen);
            // (In Career only what his post may assign to, as the map's menu.)
            if (Career.AssignRefused(_sim.State, moverId, null) == null)
                options.Add(Option("The theatre (yours)", now?.Level == CommandLevel.Theatre, null));
            foreach (CommandNode fleet in tree.Fleets.OrderBy(f => f.Id))
                foreach (CommandNode sector in tree.SectorsOf(fleet).OrderBy(s => s.Id))
                    if (Career.AssignRefused(_sim.State, moverId, sector.SectorId) == null)
                        options.Add(Option(sector.Commander, now == sector, sector.SectorId));
            return options;
        }


        // ---- The mouse (UI/Strategy/OrganigramPan), in the organigram's own units ----

        internal Organigram.Layout OrgLayout => _layout;

        // A click on a card or line: it is selected (its commander and steering on the right; a second click on it closes them).
        internal void OrgClick(double x, double y)
        {
            if (_layout == null)
                return;
            int id = _layout.LineAt(x, y);
            if (id == 0)
                id = _layout.BoxAt(x, y)?.NodeId ?? 0;
            if (id == 0)
                return;
            SelectNode(id);
        }

        private (int Node, int Mover, int Parent, long Sync) _reviewedDrag;
        private Organigram.Layout _reviewedLayout;
        private int? _reviewedTarget;

        internal int OrgDragFrom(double x, double y)
        {
            _reviewedDrag = default;
            _reviewedLayout = null;
            _reviewedTarget = null;
            int id = _layout?.LineAt(x, y) ?? 0;
            if (id == 0 || !Organigram.Draggable(_sim.State, id))
                return 0;
            var node = _sim.State.Command.Node(id);
            if (SharedControl)
            {
                // A projection may already contain the next assignment even
                // though the chart still shows its previous parent.
                var source = _layout.BoxAt(x, y);
                var line = OrgBoxes.FirstOrDefault(b => b.NodeId == source.NodeId)?.Lines.FirstOrDefault(l => l.NodeId == id);
                if (line == null || line.ParentId != node.ParentId || line.MoverId != node.MoverId)
                {
                    _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                    return 0;
                }
                _reviewedLayout = _layout;
            }
            _reviewedDrag = (id, node.MoverId, node.ParentId, _sim.RemoteSeat?.PresentedSync ?? 0);
            GhostText = $"{node.Commander}: drop it on a sector";
            return id;
        }

        // (While a task force is dragged: every card that could take it outlined, the one under the mouse in orange and
        // named in the ghost ("joins Capt Lee Grant, Taiwan Strait"), its own line dimmed. Only those, in place: no whole refresh while the mouse
        // moves (F5a).
        internal void OrgDragOver(int nodeId, double x, double y)
        {
            int on = nodeId == 0 ? 0 : Organigram.DropTarget(_sim.State, _layout, nodeId, x, y)?.NodeId ?? 0;
            // Mouse-up first clears the ghost. Keep its last visible target
            // until OrgDrop compares it to the card under the pointer.
            if (nodeId != 0 && SharedControl) _reviewedTarget = _layout?.BoxAt(x, y)?.NodeId ?? 0;
            if (on == _dropOn && nodeId == _dragged)
                return;
            _dropOn = on;
            _dragged = nodeId;
            if (nodeId != 0)
            {
                CampaignState state = _sim.State;
                CommandNode moving = state.Command.Node(nodeId), target = on == 0 ? null : state.Command.Node(on);
                CommanderPerson person = target == null || target.Level == CommandLevel.Theatre ? null : Commanders.PersonOf(state, target);
                GhostText = target == null ? $"{moving?.Commander}: drop it on a sector"
                    : target.Level == CommandLevel.Theatre ? $"{moving?.Commander}: under the theatre, given to no sector"
                    : $"{moving?.Commander} joins {(person != null ? Commanders.Title(state, person) + ", " : "")}{target.Commander}";
            }
            MarkDrag();
        }

        // The drag's marks on every card and line (none when nothing is dragged).
        private void MarkDrag()
        {
            CampaignState state = _sim.State;
            for (int i = 0; i < OrgBoxes.Count && _layout != null && i < _layout.Boxes.Count; i++)
            {
                OrgBox box = OrgBoxes[i];
                box.CanVisibility = _dragged != 0 && box.NodeId != _dropOn && Organigram.CanTake(state, _layout.Boxes[i], _dragged) ? Visibility.Visible : Visibility.Collapsed;
                box.DropVisibility = _dragged != 0 && box.NodeId == _dropOn ? Visibility.Visible : Visibility.Collapsed;
                foreach (OrgLine line in box.Lines)
                    line.Opacity = line.NodeId == _dragged ? 0.35 : 1;
            }
        }

        internal void OrgDrop(int nodeId, double x, double y)
        {
            _dropOn = 0;
            _dragged = 0;
            var reviewed = _reviewedDrag;
            _reviewedDrag = default;
            var current = _sim.State.Command.Node(nodeId);
            var destination = _layout?.BoxAt(x, y);
            if (SharedControl && (_reviewedLayout != _layout || current == null ||
                _reviewedTarget != (destination?.NodeId ?? 0) ||
                reviewed != (nodeId, current.MoverId, current.ParentId, _sim.RemoteSeat?.PresentedSync ?? 0)))
            {
                MarkDrag();
                _pictures?.Alert(Core.Multiplayer.DecisionGuard.Conflict);
                return;
            }
            if (_sim.GuestView)
            {
                var box = Organigram.DropTarget(_sim.State, _layout, nodeId, x, y);
                if (destination?.Level == CommandLevel.Fleet && destination.NodeId != current.ParentId)
                    _pictures?.Alert(Organigram.FleetDropAdvice);
                var tree = _sim.State.Command;
                if (box != null && tree.Node(nodeId) is CommandNode group)
                {
                    var error = _sim.Decide(new Core.Multiplayer.Decision { Kind = "sector", Id = group.MoverId,
                        Text = box.Level == CommandLevel.Theatre ? null : tree.Node(box.NodeId)?.SectorId,
                        Expected = Core.Multiplayer.DecisionGuard.Stamp(reviewed.Parent) },
                        failure => { if (failure != null) _pictures?.Alert(failure); });
                    if (error != null) _pictures?.Alert(error);
                }
                MarkDrag();
                return;
            }
            string refused = Organigram.Drop(_sim.State, _layout, nodeId, x, y, out bool assigned);
            if (refused != null)
                _pictures?.Alert(refused);
            if (assigned)
                _selectedId = nodeId;
            MarkDrag();
            Refresh();
        }
    }
}
