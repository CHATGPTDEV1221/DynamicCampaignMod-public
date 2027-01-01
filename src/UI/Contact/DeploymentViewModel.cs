using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using SeaPower;
using SeapowerUI;
using Squadron = DynamicCampaignMod.Core.State.Squadron;

namespace DynamicCampaignMod.UI.Contact
{
    // One ship of our task force on the deployment screen: where it starts when dispersed (the leader, the task
    // force's first ship, is the group's position). Shown, dispersed, with the game's unit icon and its name
    // (DeployMarker.xaml). Known by its hull: the formation editor can make another ship the leader.
    public sealed class DeployShip : Observable
    {
        internal Hull Hull;
        internal GeoPoint Position;

        public string Name { get; internal set; }
        public MapVisualType VisualType { get; internal set; }
        public MapVisualPosture VisualPosture { get; internal set; }
        // (Game 0.9) What the game's UnitIcons style now colours a symbol by (Kit/IconPalette); UnitColorBrush is still the name's ink.
        public MapUnitPalette UnitPalette => IconPalette.Of(VisualPosture);
        public Brush UnitColorBrush { get; internal set; }
        public Visibility SelectionVisibility => Visibility.Collapsed;
    }

    // How a side's groups are drawn on the deployment map, from the game (CampaignMain.GetVisualPostureAndColour: CampaignUI asks it, the
    // tests give their own).
    internal readonly struct DeployLook
    {
        public readonly MapVisualPosture Posture;
        public readonly Brush Brush;

        public DeployLook(MapVisualPosture posture, Brush brush)
        {
            Posture = posture;
            Brush = brush;
        }
    }

    // A task force or flight on the deployment screen: a row in the window and a group on the map. Ours can be ticked in or out (the ones in
    // contact always fight), moved inside their zone and given a first waypoint; the enemy's are shown where they are. VisualType, VisualPosture
    // and UnitColorBrush feed the game's UnitIcons style. ((Rework Q3.4) As a row: the game's profile and flag, FleetPictureRow; the "?" box for
    // what isn't identified, Unknown.)
    public sealed class DeployGroup : FleetPictureRow
    {
        internal Mover Mover;
        internal string PictureUnit;
        internal GeoPoint Position, Waypoint;
        internal double ZoneNm;
        // An enemy group's believed course and speed (its contact's, or its own route without the fog of war), for the
        // arrow on the map; null when not known or stopped.
        internal double? CourseDeg;
        internal double SpeedKnots;
        internal Action Changed;
        internal readonly List<DeployShip> Ships = new List<DeployShip>();
        // (0.25, audit F14) A task force's leader as last shown (DeploymentViewModel.FollowLeader): the formation editor's Lead can
        // change it behind the scene.
        internal Hull Leader;

        // ((Rework Q3.4) The line under its name: ours "3 ships · 18 kn · fuel 72 %", the enemy's as far as we know him.)
        public string Summary { get; internal set; }
        public string Distance { get; internal set; }
        // (An enemy group's: ContactBriefing.AreaStatus.)
        public string Status { get; internal set; }
        // ((Rework Q3.4) The row's right-hand line: where it stands as the player ticks it (c1's "deployed · 32 nm", "180 nm · can join"), an enemy's
        // distance.)
        // ((No ticks, every group in reach fights) "in contact · 31 nm", "136 nm · joins".)
        // ((1.0.4 contact rings) In a ringed contact our rows' own line: "in contact" for a group in the contact, else
        // its distance ("55 nm", "130 nm"), RingLine.
        public string Line => RingLine ?? (IsEnemy ? Distance : !CanChange ? $"in contact · {Distance}" : $"{Distance} · joins");
        internal string RingLine;

        // ((1.0.4 contact rings, S4-S5) A row of the "Can join" list: its tick box (Ticked, as the contact holds it: Engagement.Ticked).
        // Ticked, it is deployed and placed as any joining group (Deploy); unticked, it is not on the map nor in the battle. TickChanged hands
        // the click to the screen (Battles.Tick), which sets it back if the tick is refused.
        public bool CanJoin { get; internal set; }
        // (A row the screen added because a tick brought it (a ticked flight's carrier, a ticked carrier's flight beyond 250 nm):
        // taken off again once nothing brings it, DeploymentViewModel.SyncJoiners.)
        internal bool Brought;
        internal Action<DeployGroup, bool> TickChanged;
        private bool _canEdit = true;
        public bool CanEdit { get => _canEdit; internal set => Set(ref _canEdit, value); }
        private bool _ticked;
        public bool Ticked
        {
            get => _ticked;
            set
            {
                if (!CanEdit || !CanJoin || !Set(ref _ticked, value))
                {
                    OnChanged(nameof(Ticked));
                    return;
                }
                TickChanged?.Invoke(this, value);
            }
        }

        // The screen's own setting of the tick (no click).
        internal void ShowTicked(bool ticked) => Set(ref _ticked, ticked, nameof(Ticked));
        // ((The ship formation dispersed everything instead of one group) Its own In formation / Dispersed, on its row (a task
        // force of more than one ship: FormationVisibility); Dispersed, its ships spread round its leader, each dragged on its own.)
        public List<SwitchChoice> Disposition { get; internal set; }
        internal bool Dispersed;
        // (Where the switch goes: beside its line; under its summary in a narrow window, where beside it
        // would leave its name no room (DeploymentViewModel.Fit).)
        private bool _compact;
        internal bool Compact
        {
            get => _compact;
            set
            {
                if (_compact == value)
                    return;
                _compact = value;
                OnChanged(nameof(SwitchVisibility));
                OnChanged(nameof(SwitchBelowVisibility));
            }
        }
        public Visibility SwitchVisibility => Disposition != null && !_compact ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SwitchBelowVisibility => Disposition != null && _compact ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework Q3.4) Not identified: the dashed "?" box, no flag, no profile.)
        public bool Unknown { get; internal set; }
        public Visibility KnownVisibility => Unknown ? Visibility.Collapsed : Visibility.Visible;
        public Visibility UnknownVisibility => Unknown ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework Q3.4) An enemy row's tag: "fresh", "stale" (its area dead-reckoned from an old fix), "" for none (no fog: in sight), and all
        // that is known of it on hover.)
        public string Age { get; internal set; } = "";
        public Visibility AgeVisibility => Age.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Tip { get; internal set; }
        // ((1.0.1 package 7, item 7, "Join: your own units") In a battle where some of our groups fight beside him under
        // their own commanders (CommandBattles.AlliedIn), each of ours tagged: YOURS in orange, or "CAPT. STROUD · BESIDE YOU" in grey. None
        // otherwise, nor with the Options' "Disable friendly AI in battle" ticked.)
        // ((1.0.4) Told when they change: a tick on the Can join list can change who is beside him.)
        private bool _yours;
        private string _beside;
        public bool Yours
        {
            get => _yours;
            internal set
            {
                if (Set(ref _yours, value))
                    OnChanged(nameof(YoursVisibility));
            }
        }
        public string Beside
        {
            get => _beside;
            internal set
            {
                if (!Set(ref _beside, value))
                    return;
                OnChanged(nameof(BesideWho));
                OnChanged(nameof(BesideVisibility));
            }
        }
        // (The commander part of Beside, "CAPT. STROUD · " (trimmed first in a narrow row; "BESIDE YOU" is the tag's own).)
        public string BesideWho => Beside != null && Beside.EndsWith("BESIDE YOU", StringComparison.Ordinal) ? Beside.Substring(0, Beside.Length - "BESIDE YOU".Length) : "";
        public Visibility YoursVisibility => Yours ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BesideVisibility => string.IsNullOrEmpty(Beside) ? Visibility.Collapsed : Visibility.Visible;
        public bool IsEnemy { get; internal set; }
        // (In contact, its line says so.)
        public bool CanChange { get; internal set; } = true;
        public MapVisualType VisualType { get; internal set; }
        public MapVisualPosture VisualPosture { get; internal set; }
        // (Game 0.9) What the game's UnitIcons style now colours a symbol by (Kit/IconPalette); UnitColorBrush is still the name's ink.
        public MapUnitPalette UnitPalette => IconPalette.Of(VisualPosture);
        public Brush UnitColorBrush { get; internal set; }
        public ICommand ShowCommand { get; internal set; }
        public ICommand FormationCommand { get; internal set; }
        public Visibility FormationVisibility { get; internal set; } = Visibility.Collapsed;

        private bool _deploy;
        public bool Deploy
        {
            get => _deploy;
            set
            {
                if (!CanEdit) { OnChanged(nameof(Deploy)); return; }
                if (Set(ref _deploy, value || !CanChange))
                {
                    OnChanged(nameof(Line));
                    Changed?.Invoke();
                }
            }
        }

        private bool _selected;
        public bool Selected
        {
            get => _selected;
            internal set
            {
                if (Set(ref _selected, value))
                    OnChanged(nameof(SelectionVisibility));
            }
        }

        public Visibility SelectionVisibility => Selected ? Visibility.Visible : Visibility.Collapsed;
    }

    // Ready aircraft of one type at an airfield within reach: how many take off, with which loadout (the task
    // force mode's Prepare Airbase). Only as many as the field has weapons and fuel for in the loadout chosen, after
    // what the other rows at the same field take (Armable: Logistics.CanArm on what they leave; Battles.AddSortie arms
    // them the same way), can be sent, and the line says so, its tooltip what is short (Lacking).
    // ((Rework Q3.4) c1's row: the game's profile, the field and the type, how many as a stepper, the loadout.)
    public sealed class AirfieldRow : FleetPictureRow
    {
        internal Squadron Squadron;
        internal string UnitIni;
        internal int Ready, SharedIndex;
        internal Func<string, int> Armable;
        internal Func<string, string> Lacking;
        // ((Review BATTLES-2) Whether a loadout flies there and back from a field beyond 300 nm (Battles.SortieReaches); null: always.)
        internal Func<string, bool> Reaches;
        // (0.24) An armed, held flight's aircraft (AIR OPS READY) rather than idle ones: its loadout is fixed, its weapons and fuel are
        // drawn already (nothing is checked against the field's stock), and what isn't sent stays armed.
        internal PendingFlight Armed;
        // (The shared table row asks; an airfield row is never picked.)
        public bool Selected => false;
        public Visibility LoadoutVisibility => Armed == null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ArmedVisibility => Armed != null ? Visibility.Visible : Visibility.Collapsed;
        // A count or loadout chosen (the other rows at the field are checked again, the summary updated).
        internal Action<AirfieldRow> Changed;

        // What is short for the loadout chosen ("AIM-7M: 2 of 8, aviation fuel: 3 of 10 t"), or null.
        private string _armingTip;
        public string ArmingTip { get => _armingTip; private set => Set(ref _armingTip, value); }
        // ((Rework Q3.4) The line under its name: the squadron, how far, how many ready (or the armed flight's callsign and count).)
        public string Summary { get; internal set; }
        public List<string> Loadouts { get; internal set; }

        // "" when all ready aircraft can be armed; else how many, or that none can ("weapons and fuel here for 2").
        private string _arming = "";
        private bool _none;
        public string Arming { get => _arming; private set => Set(ref _arming, value); }
        // (None at all: the Warn brush, else Strained.)
        public bool ArmingNone { get => _none; private set => Set(ref _none, value); }
        public Visibility ArmingVisibility => _arming.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // The most it can send in its loadout now.
        private int _most;
        internal int Most => _most;

        private int _count;
        private string _loadout;
        public int SelectedCount
        {
            get => _count;
            set
            {
                if (!CanEdit) { OnChanged(nameof(SelectedCount)); return; }
                if (!Set(ref _count, value))
                    return;
                Steppers();
                Changed?.Invoke(this);
            }
        }
        public string SelectedLoadout
        {
            get => _loadout;
            set
            {
                if (!CanEdit) { OnChanged(nameof(SelectedLoadout)); return; }
                if (!Set(ref _loadout, value))
                    return;
                Recheck();
                Changed?.Invoke(this);
            }
        }

        // ((Rework Q3.4) The stepper's buttons.)
        public ICommand LessCommand { get; internal set; }
        public ICommand MoreCommand { get; internal set; }
        private bool _canEdit = true;
        public bool CanEdit
        {
            get => _canEdit;
            internal set { if (Set(ref _canEdit, value)) Steppers(); }
        }
        public bool CanLess => CanEdit && _count > 0;
        public bool CanMore => CanEdit && _count < _most;

        private void Steppers()
        {
            OnChanged(nameof(CanLess));
            OnChanged(nameof(CanMore));
        }

        // How many it can send in its loadout now, the chosen one cut down if need be, and the line saying why.
        internal void Recheck()
        {
            _most = Math.Min(Ready, Armable(_loadout));
            if (_count > _most)
                _count = _most;
            OnChanged(nameof(SelectedCount));
            Steppers();
            Arming = _most >= Ready ? "" : Reaches?.Invoke(_loadout) == false ? "can't fly there and back in this loadout"
                : _most == 0 ? "no weapons or fuel left here for this loadout" : $"weapons and fuel left here for {_most} of {Ready}";
            ArmingNone = _most == 0;
            ArmingTip = _most >= Ready ? null : Lacking(_loadout);
            OnChanged(nameof(ArmingVisibility));
        }
    }

    // The deployment scene, after the task force mode's pre-mission screen: the map with each group in its deployment zone (drag it, drag its
    // square for the first course) and the enemy where it is, and the battle window on its right.
    // ((Rework Q3.4) The CONTACT and DEPLOY steps of the battle flow: the window docked at
    // the right at full height, the map open beside it (DeploymentScene.xaml, up to MostWidth wide, half the view at most), under the step strip
    // (Kit/BattleSteps):
    // - the header: both sides' flags and names, one line (when, the weather and light; the situation in its (i)), the KPIs IN REACH and AIR;
    // - Briefing: the contact briefing on the naval message paper, the navy's crest at its head;
    // - Deploy: our groups as rows (tick, profile, flag, name, what it is, where it stands, Stations), the enemy as we know him (a row a group: a
    //   dashed "?" box until identified, the rest as the screen always told it, fresh / stale), the defences ashore, the airfields in reach
    //   (profile, a stepper, the loadout), Ships: In formation / Dispersed, how to deploy in its (i);
    // - the foot: Leave to commander, Avoid, Auto-resolve, PLAY BATTLE (sand; Leave to commander is when it shows: Enter gives it).
    // Made once for a contact: the clock stands while it waits, so nothing moves by itself: its texts change only on the player's own clicks
    // (ticks, counts, a loadout, a tab). Fog: what the old ribbon and DEPLOY tab told and the briefing beside them says, nothing more: an
    // unidentified group's words are ContactBriefing.Unidentified, no flag, no profile, no class, no field; one identified, its nation and its
    // classes, as the briefing's.
    public sealed partial class DeploymentViewModel : ViewModel
    {
        // ((Rework Q3.4) The window's most width in the content's units (c1); half the view at most, so the map keeps room: PanelWidth.)
        public const double MostWidth = 680;

        // ((Rework Q3.4) Its width on a view this wide (the content's units), as DeploymentScene.xaml's two star columns lay it out.)
        internal static double PanelWidth(double viewWidth) => Math.Min(MostWidth, viewWidth / 2);

        // ((Each group's own In formation / Dispersed) Narrower than this, a group's switch goes under its summary
        // (DeployGroup.Compact): beside its line it would leave its name no room.)
        public const double CompactWidth = 600;

        // The view's width (the content's units) the window is laid out in: CampaignUI as the scene opens, the layout tests.
        private bool _compact;

        internal void Fit(double viewWidth)
        {
            bool compact = _compact = PanelWidth(viewWidth) < CompactWidth;
            foreach (DeployGroup group in Groups)
                group.Compact = compact;
        }

        private readonly CampaignSim _sim;
        private readonly Engagement _engagement;
        private readonly Action<BattlePlan, string> _play;
        private readonly Func<string> _beforePlay;
        private readonly Action<BattlePlan> _autoResolve;
        private readonly Action<DeployGroup> _show;
        private readonly Action<TaskForce> _formation;
        private readonly IFleetPictures _pictures;
        // (Whether a click that opens a window is refused now: a report open.)
        private readonly Func<bool> _refused;

        public string Title { get; }
        // ((Rework Q3.4) The window strip's: "Battle · contact off Danjo Gunto".)
        // ((Rework G8) A SEAL insertion's as Core names it: "Battle · SEAL insertion off Novorossiysk", its team's word kept as it is.)
        public string WindowTitle => _engagement.Insertion != null ? $"Battle · {Title}" : $"Battle · {char.ToLowerInvariant(Title[0])}{Title.Substring(1)}";
        // ((Rework Q3.4) The header: both sides, the one line, the KPIs.)
        public string OurName { get; }
        public string EnemyName { get; }
        public ImageSource OurFlag { get; }
        public ImageSource EnemyFlag { get; }
        public Visibility OurFlagVisibility => OurFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EnemyFlagVisibility => EnemyFlag != null ? Visibility.Visible : Visibility.Collapsed;
        public string Context { get; }
        public List<Kpi> Kpis { get; } = new List<Kpi> { new Kpi(), new Kpi() };
        // What has met what, and for a landing what it takes (the context's (i)).
        public string Subtitle { get; }
        // Briefing (the contact briefing on its paper: Core/Sim/ContactBriefing and BriefingPaper, the battle's own briefing too) and Deploy (what
        // fights, and where).
        public TabStrip Tabs { get; } = new TabStrip(("Briefing", "The contact briefing: situation, orders, the enemy as known, our forces, weather, rules"),
                                                    ("Deploy", "Choose the forces that fight and place them"));
        public PanelTab BriefingTab => Tabs[0];
        public PanelTab DeployTab => Tabs[1];
        public FrameworkElement Paper { get; }
        private readonly Briefing _briefing;
        // ((Rework Q3.4) The sections' right-hand notes ("within 200 nm can join", "within 300 nm", "P-3C contact · 22 min ago"), their rules in (i)s:
        // Intro, EnemyHint, AirfieldsHint, Help.)
        public string JoinNote { get; }
        public string AirNote => $"within {_airJoinNm:0} nm";
        // ((1.0.4 contact rings, S5) A ringed contact (Engagement.Ringed) shows two sections: "In
        // the fight" (its heading's right text FightNote: "inside DESRON 15's ring · Medium · 80 nm", or "they opened it · at 110 nm"), our groups
        // that must fight (FightGroups) and the enemy as we know him; then "Can join" (CanJoinNote: "tick to bring · ships within 160 nm, aircraft
        // and fields within 250 nm"), his groups and flights out in the can-join area (JoinGroups, Battles.CanJoin) each with its tick box, and his
        // fields in reach as before. A contact that is not ringed: one list, as before (FightGroups is every group, JoinGroups empty).
        public bool Ringed => _engagement.Ringed;
        public Visibility RingedVisibility => Ringed ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ClassicVisibility => Ringed ? Visibility.Collapsed : Visibility.Visible;
        public string FightNote { get; } = "";
        public string FightHint { get; } = "";
        public string CanJoinNote { get; } = "";
        public string CanJoinHint => $"{_canJoinRule} {AirfieldsHint}";
        private readonly string _canJoinRule = "";
        public ObservableCollection<DeployGroup> FightGroups { get; } = new ObservableCollection<DeployGroup>();
        public ObservableCollection<DeployGroup> JoinGroups { get; } = new ObservableCollection<DeployGroup>();
        public Visibility NoJoinVisibility => Ringed && JoinGroups.Count == 0 && Airfields.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((S3, S5) "When they opened it: Avoid greyed, tip 'They opened this fight. Only the side that opens a contact decides.'")
        public bool AvoidEnabled { get; } = true;
        private string _enemyNote = "", _enemyHint, _enemyHintBase;
        public string EnemyNote { get => _enemyNote; private set { if (Set(ref _enemyNote, value ?? "")) OnChanged(nameof(EnemyNoteVisibility)); } }
        public Visibility EnemyNoteVisibility => EnemyNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility NoEnemyVisibility => Enemies.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework Q3.4) None of ours in reach (an enemy landing with nothing near): one short line.)
        public Visibility NoGroupVisibility => FightGroups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        public string Intro { get; }
        public string EnemyHint { get => _enemyHint; private set => Set(ref _enemyHint, value); }
        // (0.22, N6) The bases' defences ashore in this battle, theirs and ours (Sim/Battles.DefencesAshore), or empty.
        public string Ashore { get; }
        public Visibility AshoreVisibility => string.IsNullOrEmpty(Ashore) ? Visibility.Collapsed : Visibility.Visible;
        // How to deploy, numbered, in its (i).
        public string Help { get; }
        // The battle's weather and light, as it will be fought in.
        public string Conditions { get; }
        public ObservableCollection<DeployGroup> Groups { get; } = new ObservableCollection<DeployGroup>();
        public ObservableCollection<DeployGroup> Enemies { get; } = new ObservableCollection<DeployGroup>();
        public ObservableCollection<AirfieldRow> Airfields { get; } = new ObservableCollection<AirfieldRow>();
        public Visibility AirfieldsVisibility => Airfields.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // ((Rework Q3.4) None: one short line, why in the (i).)
        public Visibility NoAirfieldVisibility => Airfields.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // (0.22.1, a player: "I can't use the aircraft stationed there", with fighters he had put on READY) What the list is,
        // or why it is empty.
        private double _airJoinNm = 300;
        // (0.24) Aircraft armed and held (READY in AIR OPS) join too, as their own rows, in the loadout they carry.
        // ((1.0: Keflavik listed 787 nm off under a 300 nm (i)) A field whose aircraft already fly in the battle is in
        // reach at any distance (the source-field rule: Battles.SourceFields), from farther off only in a loadout that
        // gets there and back (Battles.SortieReaches); the (i) says so.)
        public string AirfieldsHint => Airfields.Count > 0
            ? $"Aircraft at your fields within {_airJoinNm:0} nm, and at any field whose aircraft are already in this battle (from farther off, only in a loadout that gets there and back), can join: choose a number (and, for idle ones, a loadout). Armed aircraft (AIR OPS READY) go as they are; the ones you don't send stay armed."
            : $"No aircraft at your fields within {_airJoinNm:0} nm, or at a field whose aircraft are already in this battle, can join: none idle or armed. Aircraft still arming or in maintenance, and transports, can't.";
        public ICommand PlayCommand { get; }
        internal bool GuestDeployment => _shared != null;
        public Visibility PlayVisibility => GuestDeployment ? Visibility.Collapsed : DeployTab.Visibility;
        internal void ShowLaunchFailure(string reason) => Message = reason;
        private void RefreshDeploymentButtons()
        {
            OnChanged(nameof(AutoResolveVisibility));
            OnChanged(nameof(PlayVisibility));
        }
        public ICommand AutoResolveCommand { get; }
        public ICommand AvoidCommand { get; }
        // ((Rework F1) Leave to commander, for a contact of our commanders' groups alone.)
        public ICommand LeaveCommand { get; }
        public Visibility LeaveVisibility { get; }
        public string LeaveTip { get; }
        // ("Leave to commander", or "Stay out" of another command's battle his units are in reach of.)
        public string LeaveText { get; } = "Leave to commander";
        // (Leave to commander is the default when shown: sand, and Enter gives it (CampaignUI polls the key while the scene is up and
        // Commanders); PLAY BATTLE sand only when it isn't there.)
        public bool Commanders { get; }
        // Avoid with its chance ("Avoid · 70 %"); gone once it has failed.
        public string AvoidText { get; }
        public string AvoidTip { get; }
        // ((Stay out) Not on another command's battle his units are only in reach of: breaking its groups
        // away is not his call, and staying out is his way to have no battle.)
        // ((Rework P5, A3: "Avoid: not possible") Nor on the game master's surprise submarine's contact.)
        // ((Rework G8) A SEAL insertion's Break off always stands: it has no roll that could fail.)
        public Visibility AvoidVisibility => _shared != null ? (_shared.Avoid ? Visibility.Visible : Visibility.Collapsed)
            : _engagement.Insertion == null && (_engagement.AvoidFailed || _stayOut || Battles.HiddenSub(_engagement)) ? Visibility.Collapsed : Visibility.Visible;
        private readonly bool _stayOut;
        // ((Rework G8: played or broken off, nothing else) Auto-resolve on the Deploy tab, never for a SEAL insertion (AutoResolveBattle still
        // refuses one, should a press reach it).)
        public Visibility AutoResolveVisibility => _engagement.Insertion != null ? Visibility.Collapsed : DeployTab.Visibility;

        // The map layer redraws on this (a group ticked in or out).
        internal event Action GroupsChanged;

        // ((The deploy is mandatory, so no play battle in the contact) The Briefing tab's DEPLOY ›: the Deploy tab.)
        public ICommand DeployCommand { get; }

        private string _message = "";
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
        // ((Rework M1a) CommandBattles.OutsideCommandLine; null: hidden.)
        private string _outsideCommand;
        public string OutsideCommand
        {
            get => _outsideCommand;
            private set
            {
                if (Set(ref _outsideCommand, value))
                    OnChanged(nameof(OutsideCommandVisibility));
            }
        }
        public Visibility OutsideCommandVisibility => string.IsNullOrEmpty(OutsideCommand) ? Visibility.Collapsed : Visibility.Visible;

        internal Engagement Engagement => _engagement;

        internal DeploymentViewModel(CampaignSim sim, Engagement engagement, IFleetPictures pictures, IPaperPictures paper, DeployLook ourLook, DeployLook enemyLook,
                                     Action<BattlePlan, string> play, Action<BattlePlan> autoResolve, Action<DeployGroup> show, Action<TaskForce> formation, Func<bool> refused = null, Func<string> beforePlay = null)
        {
            _pictures = pictures;
            _refused = refused;
            _sim = sim;
            _engagement = engagement;
            _play = play;
            _beforePlay = beforePlay;
            _autoResolve = autoResolve;
            _show = show;
            _formation = formation;
            CampaignState state = sim.State;
            Title = $"Contact {sim.Battles.Where(engagement.Point)}";
            Mover ours = engagement.Contacts.FirstOrDefault(m => m.SideId == engagement.PlayerSideId);
            Subtitle = $"{TimeText.At(engagement.At)} · {ours?.Name} has met enemy forces.";
            Conditions = $"{sim.Battles.WeatherOf(engagement).Describe()} · {Weather.Light(engagement.Point, engagement.At)}";
            Context = $"{TimeText.At(engagement.At)} · {Conditions}";
            ContactRanges ranges = engagement.Ranges;
            // ((Rework P5) The surprise submarine's contact: 50 nm for both, Battles.JoinRanges.)
            var (surfaceJoin, airJoin) = Battles.JoinRanges(engagement);
            // (Rework G8) An insertion is the boat's group alone: nothing within the join range comes in, so the generic line would be untrue.
            JoinNote = engagement.Insertion != null ? "only the boat that carries the team" : $"within {surfaceJoin:0} nm fight";
            // The two facts that matter at a glance; how to deploy in the help tooltip.
            Intro = $"{char.ToUpper(ranges.Waters[0])}{ranges.Waters.Substring(1)}: task forces within {surfaceJoin:0} nm and aircraft within {airJoin:0} nm can join.";
            EnemyHint = $"The enemy is somewhere in the red areas, {ranges.CloseMinNm:0}-{ranges.CloseMaxNm:0} nm off."
                        // (0.25, audit F58: under the fog, an enemy submarine only if we hold a contact on it.)
                        + ContactBriefing.SubmarineHint(sim, engagement);
            // A landing: who goes in against what, and the defences ashore.
            Landing landing = engagement.Landing;
            // ((Rework I5) Our battle for a beach: no base; its defenders the beach's coastal garrison and the land war's division.)
            LandCell beachCell = landing?.BeachCellId != null ? sim.Fronts?.Map?.Cell(landing.BeachCellId) : null;
            if (beachCell != null)
            {
                TaskForce assault = state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId);
                string place = Invasions.At(sim.Invasions.BeachName(beachCell));
                Invasions.BeachDefence defence = sim.Invasions.DefenceOf(beachCell);
                // ((Rework P6, C2) A game master's landing on a beach of his: the enemy landing's existing lines (as at a port, B4), the enemy group
                // unnamed, "must destroy every defender ashore" for the attacker, never "ours once".)
                if (!state.IsPlayerSide(landing.AttackerSideId))
                {
                    double off = assault != null ? GeoPoint.DistanceNm(assault.Position, landing.BeachPoint) : 0;
                    Title = $"Enemy landing at the beach {place}";
                    Subtitle = $"{TimeText.At(engagement.At)} · An enemy landing group {off:0} nm off the beach {place} goes for our defences ashore; "
                               + "to take it, the battle ashore must destroy every defender ashore.";
                    EnemyHint = $"Our defence: {defence.Battalions} battalion{(defence.Battalions == 1 ? "" : "s")} ashore ({sim.Invasions.BeachDefenders(beachCell).Count} vehicles), "
                                + "and whatever ships, aircraft, batteries and SAM sites are in reach. Sink the landing ships.";
                }
                else
                {
                    Title = $"Landing on the beach {place}";
                    Subtitle = $"{TimeText.At(engagement.At)} · {assault?.Name}: its {(assault != null ? sim.Invasions.Battalions(assault) : 0)} battalions are ashore from the start; "
                               + $"the beach is ours once every defender ashore is destroyed, then {Invasions.BeachUnloadHours:0} h unloading over it.";
                    EnemyHint = $"The beach's defenders: {defence.Battalions} battalion{(defence.Battalions == 1 ? "" : "s")} ({sim.Invasions.BeachDefenders(beachCell).Count} vehicles, "
                                + $"{beachCell.Terrain.ToString().ToLowerInvariant()}), and whatever ships, aircraft, batteries and SAM sites are in reach. "
                                + "Command the troops ashore like ships; support them with gunfire.";
                }
            }
            else if (landing != null)
            {
                BaseDefinition target = state.Base(landing.BaseId);
                TaskForce assault = state.TaskForces.FirstOrDefault(t => t.Id == landing.TaskForceId);
                List<GroundUnit> troops = assault != null ? sim.Invasions.Aboard(assault) : new List<GroundUnit>();
                bool oursGoIn = state.IsPlayerSide(landing.AttackerSideId);
                Title = oursGoIn ? $"Landing at {target.name}" : $"Enemy landing at {target.name}";
                int defences = sim.Invasions.DefendersOf(target).Count;
                if (landing.Approach)
                {
                    // (0.22: the contact with the base at 50 nm from the landing force; after the battle, the landing
                    // force still needs to approach within 20 nm to take the port.) The base's defence against a landing group on its way.
                    string defence = sim.Invasions.DescribeDefence(target);
                    double off = assault != null ? GeoPoint.DistanceNm(assault.Position, state.Position(target)) : 0;
                    // (0.22: the player needs to destroy all land units to start the base capture; the clock
                    // stops while the defender's warships are near; Landing.Beach: the battle for the defences ashore, within 20 nm.)
                    string then = $"to take it, every land unit there must be destroyed, then it must hold within {Invasions.InvadeNm:0} nm for {Invasions.InvadeHours:0} hours "
                                  + "(the clock stops while the defender's warships are that near)";
                    // ((Rework I4) Our landings: the battle ashore takes it. ((Rework P6, B4) By the attacker's group: a game master's keyed
                    // landing the same, so the defender's line says the battle ashore, never the hold.)
                    if (assault != null ? sim.Invasions.AshoreRules(assault) : oursGoIn && sim.Invasions.AshoreRules(landing.AttackerSideId))
                        // (Our approach's contact says when the battle ashore comes: InvadeHours on at the earliest. Only the
                        // player waits: an enemy keyed landing's defender reads no wait.)
                        then = $"to take it, the battle ashore within {Invasions.InvadeNm:0} nm{(landing.Beach || !oursGoIn ? "" : $", {Invasions.InvadeHours:0} hours after this battle at the earliest,")} must destroy every defender ashore";
                    string meets = landing.Beach ? "at the beach, its defences ashore still standing" : "meets its defence";
                    Subtitle = oursGoIn
                        ? $"{TimeText.At(engagement.At)} · {assault?.Name}, {off:0} nm off {target.name} with {(assault != null ? sim.Invasions.Battalions(assault) : 0)} battalions, {meets}; {then}."
                        : $"{TimeText.At(engagement.At)} · An enemy landing group {off:0} nm off {target.name} {(landing.Beach ? "goes for our defences ashore" : "makes for it")}; {then}.";
                    EnemyHint = oursGoIn
                        ? $"{target.name}'s defence: {defence} ashore, its ships in port (sortied) and its field's ready aircraft. Keep enough landing ships afloat to take it."
                        : $"Our defence: {defence} ashore, the ships that were in port (sortied, in the contact) and the field's ready aircraft (preset below). Sink the landing ships.";
                    // ((Rework I4) Our battle ashore at the port: no hold; the port falls once every defender is destroyed.)
                    if (landing.Ashore && oursGoIn)
                    {
                        Subtitle = $"{TimeText.At(engagement.At)} · {assault?.Name}, {off:0} nm off {target.name}: its {(assault != null ? sim.Invasions.Battalions(assault) : 0)} battalions are ashore "
                                   + $"from the start; {target.name} is ours once every defender ashore is destroyed.";
                        EnemyHint = $"{target.name}'s defenders ashore: {sim.Invasions.DescribeAshore(target)}; its ships in port (sortied) and its field's ready aircraft. "
                                    + "Command the troops ashore like ships; support them with gunfire.";
                    }
                }
                else
                {
                    // (The enemy's assault group and its troops aren't ours to know.)
                    Subtitle = oursGoIn
                        ? $"{TimeText.At(engagement.At)} · {assault?.Name} goes in with {troops.Count} battalion{(troops.Count == 1 ? "" : "s")} "
                          + $"(strength {troops.Sum(g => g.Strength):0}) against a defence of about {sim.Invasions.DefenceOf(target):0}."
                        : $"{TimeText.At(engagement.At)} · An enemy assault group is closing {target.name}.";
                    EnemyHint = oursGoIn
                        ? $"{target.name}'s defences ashore: {defences} land units. Win the battle and keep the assault ships afloat; then the troops land."
                        : $"Our garrison stands with {defences} land units. Sink the assault ships before the troops get ashore.";
                }
            }
            // ((Rework G8) A SEAL insertion: "SEAL insertion off Novorossiysk", by the team of the boat that carries it.)
            if (engagement.Insertion is Insertion run)
            {
                string team = SealInsertions.InsertionName(SealInsertions.TeamWord(state, run));
                Title = $"{char.ToUpperInvariant(team[0])}{team.Substring(1)} off {state.Base(run.BaseId)?.name ?? "the coast"}";
            }
            // (0.22, N6: shore batteries and SAM sites joined unannounced) What stands ashore in it.
            var (theirsAshore, oursAshore) = sim.Battles.DefencesAshore(engagement, engagement.PlayerSideId);
            Ashore = string.Join("\n", new[] { theirsAshore, oursAshore }.Where(s => s != null));
            // Numbered steps, opened with a click (0.22: hover-only, they looked like a link).
            // (No ticks: every group in reach fights; In formation / Dispersed a group's own, on its row.)
            Help = "1. Every group listed fights: those in reach, and a carrier whose aircraft are in it, wherever she is.\n"
                   + "2. Drag each group inside its deployment zone (task forces whose zones touch share them; one farther off comes in on its own flank).\n"
                   + "3. Drag its square to set its first course.\n"
                   + "4. On a group's row, In formation: the escorts keep their stations (Stations) and the whole formation stays in its zone; an escort whose "
                   + "station doesn't fit starts as near as it can and takes it once the battle starts. Dispersed: drag each of its ships on its own.\n"
                   + "5. Aircraft at your airfields within reach (Airfields within reach, above): choose how many and their loadout (armed ones keep theirs); "
                   + "they set off toward the contact. Aircraft armed on READY in AIR OPS join as they are, no new arming; those you don't send stay armed, "
                   + "and in a battle you play wait on their field, ready for you to launch.\n"
                   + "6. PLAY BATTLE, or Auto-resolve to settle it without playing.";
            // ((1.0.4 contact rings, S4-S5) A ringed contact: the two headings' right texts and (i)s; Help's first step says who fights.
            if (engagement.Ringed)
            {
                FightNote = FightNoteOf(state, engagement);
                FightHint = $"Everything within {engagement.RingNm:0} nm of the line between the two groups that made the contact fights, on both sides.";
                CanJoinNote = $"tick to bring · ships within {engagement.ShipJoinNm:0} nm, aircraft and fields within {engagement.AirJoinNm:0} nm";
                _canJoinRule = $"Your task forces within {engagement.ShipJoinNm:0} nm and your flights within {engagement.AirJoinNm:0} nm of that line come only if you tick them; "
                               + "a ticked one joins as any joining group does.";
                Help = "1. Every group In the fight fights, and a carrier whose aircraft are in it, wherever she is; one on the Can join list only if you tick it."
                       // (Step 5: the fields at the foot of Can join, the Airfields within reach heading hidden.)
                       + Help.Substring(Help.IndexOf('\n')).Replace("(Airfields within reach, above)", "(at the foot of Can join, above)");
                // ((S3, S5) They opened it: no Avoid for him (Battles.AvoidAllowed). A landing keeps its own buttons, a SEAL insertion its Break off.)
                AvoidEnabled = Battles.AvoidAllowed(engagement) || landing != null || engagement.Insertion != null;
            }
            _enemyHintBase = EnemyHint;


            // ((Rework E2) The groups' first places and courses, and the base's defence preset, as Core/Sim/ContactDefaults
            // has them: the fast-forward settles a contact with the same deployment.)
            Deployment preset = ContactDefaults.Preset(sim, engagement);
            // ((1.0.4 contact rings, S4-S5) A ringed contact: In the fight, what must fight without his ticks; then the Can join list, each row
            // ticked as the contact holds it (a ticked one deployed and placed as any joining group, an unticked one not).
            List<Mover> inFight = engagement.Ringed ? sim.Battles.InReach(engagement, engagement.PlayerSideId, ignoreTicks: true) : sim.Battles.InReach(engagement, engagement.PlayerSideId);
            var rows = inFight.Select(m => (Mover: m, Join: false, Nm: engagement.Ringed ? Battles.FromContactNm(engagement, m.Position) : 0, Ticked: true)).ToList();
            if (engagement.Ringed)
                rows.AddRange(sim.Battles.CanJoin(engagement).Select(j => (j.Mover, true, j.Nm, j.Ticked)));
            _ourLook = ourLook;
            _preset = preset;
            foreach (var (mover, joinable, ringNm, ticked) in rows)
            {
                DeployGroup group = OurRow(mover, joinable, ringNm, ticked);
                Groups.Add(group);
                (joinable ? JoinGroups : FightGroups).Add(group);
            }
            // ((1.0.4) What his ticks bring as Core has it: a ticked flight's carrier, a ticked carrier's flights aloft (SyncJoiners).)
            if (engagement.Ringed)
                SyncJoiners();
            _enemyLook = enemyLook;
            FillEnemies();
            bool fog = state.Definition.fogOfWar;
            SideIntel intel = state.IntelOf(engagement.PlayerSideId);

            // The roles the enemy in contact calls for, most specific first: submarines, surface groups, aircraft. (0.23, players: the
            // report and the screens told of enemies never seen) Under the fog of war, only those we hold a contact on: an ASW loadout
            // preselected gave away a submarine never detected.
            List<Mover> enemyInContact = engagement.Contacts.Where(m => m.SideId != engagement.PlayerSideId && (!fog || intel.Contacts.ContainsKey(m.Id) && !Core.Intel.ContactMarkers.HeldAsDatum(intel, m.Id))).ToList();
            var wanted = new List<Core.AI.AirRole>();
            if (enemyInContact.Any(m => sim.Battles.IsSubmarineGroup(m)))
                wanted.Add(Core.AI.AirRole.Asw);
            if (enemyInContact.Any(m => m is TaskForce && !sim.Battles.IsSubmarineGroup(m)))
                wanted.Add(Core.AI.AirRole.AntiShip);
            if (enemyInContact.Any(m => m is Flight))
                wanted.Add(Core.AI.AirRole.AirSuperiority);
            _airJoinNm = Battles.JoinRanges(engagement).Air;
            // (0.24) The armed, held flights at the fields in reach: a row each, the loadout fixed, the count 0 to all of them.
            foreach (var (pending, armedSquadron, armedCount) in sim.Battles.ArmedInReach(engagement, engagement.PlayerSideId))
            {
                AircraftSpec spec = sim.Catalog.Aircraft(pending.UnitIni);
                BaseDefinition field = state.Base(armedSquadron.BaseId);
                var row = new AirfieldRow
                {
                    Squadron = armedSquadron,
                    UnitIni = pending.UnitIni,
                    Armed = pending,
                    Ready = armedCount,
                    Name = $"{field.name} · {spec.DisplayName}",
                    Summary = $"{armedSquadron.Name} · {Nm(state.Position(field))} · {pending.Callsign} · {armedCount} {(pending.AlertLineId != 0 ? "on alert" : "armed")}",
                    Loadouts = new List<string> { pending.LoadoutName },
                    Changed = OnAirfieldChanged,
                    Armable = _ => armedCount,
                    Lacking = _ => null,
                };
                Stepper(row);
                Airfields.Add(row);
                row.SelectedLoadout = pending.LoadoutName;
            }
            foreach (var (squadron, unitIni, ready) in sim.Battles.AirfieldsInReach(engagement, engagement.PlayerSideId))
            {
                AircraftSpec spec = sim.Catalog.Aircraft(unitIni);
                BaseDefinition field = state.Base(squadron.BaseId);
                var row = new AirfieldRow
                {
                    Squadron = squadron,
                    UnitIni = unitIni,
                    Ready = ready,
                    Name = $"{field.name} · {spec.DisplayName}",
                    Summary = $"{squadron.Name} · {Nm(state.Position(field))} · {ready} ready",
                    Loadouts = spec.Loadouts.Select(l => l.Name).ToList(),
                    Changed = OnAirfieldChanged,
                };
                // ((Review BATTLES-2) From a field beyond 300 nm, none in a loadout that can't fly there and back.)
                row.Reaches = loadout => loadout == null || sim.Battles.SortieReaches(squadron, unitIni, spec.Loadout(loadout), engagement);
                row.Armable = loadout => loadout == null || !row.Reaches(loadout) ? 0 : Logistics.CanArm(LeftFor(row), sim.Catalog, spec.Loadout(loadout), ready);
                row.Lacking = loadout => loadout == null ? null : sim.Logistics.Needs(LeftFor(row), spec.Loadout(loadout), ready).Short;
                Stepper(row);
                Airfields.Add(row);
                // A loadout for what the enemy in contact is (ASW for submarines, anti-ship for surface groups, air-to-air for
                // aircraft) if the field can arm one; else the aircraft's first loadout (its usual one) if armed and armable;
                // else the armed loadout it can arm the most with: never a loadout without weapons (a ferry, recon or empty
                // fit, the P-3C's first) unless all are.
                bool Armed(string l) => spec.Loadout(l).Weapons.Any(w => w.Value > 0) && row.Armable(l) > 0;
                string first = row.Loadouts.FirstOrDefault();
                string loadoutChosen = row.Loadouts.FirstOrDefault(l => Armed(l) && wanted.Contains(Core.AI.AirRoles.Of(l)))
                    ?? (first != null && Armed(first) ? first : null)
                    ?? row.Loadouts.Where(Armed).OrderByDescending(l => row.Armable(l)).FirstOrDefault()
                    ?? first;
                row.SelectedLoadout = loadoutChosen;
            }
            // (0.24) Each field's rows together, its idle aircraft before its armed flights.
            foreach (AirfieldRow ordered in Airfields.GroupBy(r => r.Squadron.BaseId).SelectMany(g => g.OrderBy(r => r.Armed != null ? 1 : 0)).ToList())
            {
                Airfields.Remove(ordered);
                Airfields.Add(ordered);
            }
            // (0.22: the base's ready squadrons join) Our base held off by an enemy landing: its field's ready aircraft
            // preset to take off, in the loadout the defence calls for (Battles.DefenceSorties); the player may change it. (0.24: and
            // its armed flights, in the loadout they carry.)
            if (landing?.Approach == true && !state.IsPlayerSide(landing.AttackerSideId))
                foreach (AirfieldSortie sortie in preset.Sorties)
                    if (Airfields.FirstOrDefault(r => r.Squadron == sortie.Squadron && r.UnitIni == sortie.UnitIni && r.Armed == sortie.Armed) is AirfieldRow row)
                    {
                        row.SelectedLoadout = sortie.LoadoutName;
                        row.SelectedCount = Math.Min(sortie.Count, row.Most);
                    }

            // ((Rework Q3.4) The sides as the odds' window names them: our flag the nation most of our groups fly, his his side's first (as his name:
            // nothing the fog hides).)
            OurName = state.Definition.Side(engagement.PlayerSideId)?.name ?? engagement.PlayerSideId;
            EnemyName = state.Definition.Side(engagement.EnemySideId)?.name ?? engagement.EnemySideId;
            string ourNation = Groups.Where(g => !string.IsNullOrEmpty(g.Mover.Nation)).GroupBy(g => g.Mover.Nation).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault()
                               ?? state.Definition.Side(engagement.PlayerSideId)?.nations?.FirstOrDefault();
            string enemyNation = state.Definition.Side(engagement.EnemySideId)?.nations?.FirstOrDefault();
            OurFlag = string.IsNullOrEmpty(ourNation) ? null : pictures.Flag(ourNation);
            EnemyFlag = string.IsNullOrEmpty(enemyNation) ? null : pictures.Flag(enemyNation);

            // The briefing, from what our side knows now (a paper that can't be laid out leaves the tab empty, logged).
            _briefing = ContactBriefing.Of(sim, engagement);
            try
            {
                // ((Rework M1g-2) The naval message on the game's own paper picture.) ((Rework Q3.4) The docked papers' one template, the
                // navy's crest at its head.)
                Paper = PaperViewModel.OnPaper(_briefing, PaperViewModel.NavyIdOf(state, engagement.PlayerSideId), paper, out _);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Contact briefing not laid out: {e}");
            }

            PlayCommand = Command("Play battle", Play);
            DeployCommand = Command("Deploy", () => Tabs.Choose(DeployTab));
            Tabs.Chosen = RefreshDeploymentButtons;
            AutoResolveCommand = Command("Auto-resolve", AutoResolveBattle);
            // ((Rework F1) Our groups in it all run by their commanders (their "Call me for" brought it here): Leave to commander,
            // first, settles it now as their own battles are (CommandBattles.Settle: auto-resolved, renown and points in full).)
            bool commanders = CommandBattles.Commanders(state, engagement);
            // ((Rework M1a) In Career, which friendly groups here are outside his command. ((1.0.1 package 7, items 7 and 9) And his
            // commanders' groups when he joins their battle, or that he commands them all with friendly AI disabled in Options: the line, and
            // each of our groups tagged YOURS or BESIDE YOU.)
            RefreshBeside();
            LeaveVisibility = commanders ? Visibility.Visible : Visibility.Collapsed;
            // (The highlighted default (Enter leaves it: CampaignUI; PLAY BATTLE shown plain, PlayHighlightVisibility), and a
            // line of warning for an important battle (CommandBattles.LeaveWarning).)
            Commanders = commanders;
            // ((Rework P7, package U, D2) The battle for his port: "Tórshavn can't fall while one defender ashore
            // stands." at the foot (a warning below takes its place).)
            if (ContactBriefing.HoldPortLine(state, engagement) is string holdLine)
                Message = holdLine;
            if (commanders && CommandBattles.LeaveWarning(sim, engagement) is string warning)
                Message = warning;
            // ((Rework G) No renown in Career's words.)
            LeaveTip = $"Its commander fights it: settled at once on the units' ratings, as its battles are when it doesn't call you ({(Career.On(state) ? "points" : "renown and points")} as your own).";
            // ((The player may choose to join that battle) Another command's battle with units of his in
            // reach (CommandBattles.HisInReach): the same button is STAY OUT, its line says what each answer does.
            if (CommandBattles.JoinLine(sim, engagement) is string join)
            {
                _stayOut = true;
                LeaveText = "Stay out";
                // ((1.0.1 package 5, item 15) His own commanders' battle: theirs is his side's, won or lost as any of theirs.)
                LeaveTip = CommandBattles.PlayersBattle(state, engagement)
                    ? "Your commanders fight it without the units you run yourself: settled at once on the units' ratings, as their battles are."
                    : "Its own commanders fight it without your units: settled at once on the units' ratings. Nothing earned or lost by you.";
                Message = join;
            }
            // ((Audit M02) Once: a double click, or Enter again before the screen closes at the next tick, found it settled already.)
            // ((Leave to commander uses the Deploy tab changes too) Fought with the screen's deployment as it stands
            // (ScreenDeployment); everything ticked out is refused, as PLAY BATTLE and AUTO-RESOLVE refuse it.)
            LeaveCommand = Command("Leave to commander", () =>
            {
                if (!StillPending || DecisionBlocked)
                    return;
                Deployment chosen;
                bool nothing;
                try
                {
                    chosen = ScreenDeployment();
                    nothing = CommandBattles.NothingLeftDeployed(_sim, _engagement, chosen);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError($"Leave to commander: the deployment not read: {e}");
                    Message = "It could not be left to its commander: play it or auto-resolve it.";
                    return;
                }
                if (nothing)
                {
                    Message = _stayOut ? "Deploy at least one of its commanders' groups or flights, or join it." : "Deploy at least one task force or flight, or avoid the contact.";
                    return;
                }
                if (CommandBattles.Settle(_sim, _engagement, chosen) == null)
                    Message = "It could not be left to its commander: play it or auto-resolve it.";
            });
            int chance = (int)Math.Round(100 * sim.Battles.AvoidChance(engagement));
            AvoidText = $"Avoid · {chance} %";
            AvoidTip = $"Try to break away without a battle: {chance} % chance (speed, night, weather, enemy aircraft, an enemy closing in on us). "
                       + "If it works, our forces near the enemy withdraw out of contact range; if not, fight the battle or auto-resolve it.";
            // ((Rework G8: played or broken off, never auto-resolved) A SEAL insertion: the same button breaks it off, always (no roll); Auto-resolve refuses it
            // (AutoResolveBattle); Leave to commander is never offered (CommandBattles.Commanders).)
            if (engagement.Insertion != null)
            {
                Help = "The insertion boat starts at its current position. Play the battle or select Break off to leave the order open.";
                AvoidText = "Break off";
                AvoidTip = $"Stand off without a battle: she stays where she is and the order stays open until its deadline. To go in again, take her out beyond {Admiralty.SealStartNm:0} nm and back.";
                AvoidCommand = Command("SEAL", () =>
                {
                    if (StillPending && !DecisionBlocked)
                        _sim.Admiralty.SealBreakOff(_engagement);
                });
                UpdateSummary();
                return;
            }
            if (landing != null)
            {
                bool oursGoIn = state.IsPlayerSide(landing.AttackerSideId);
                AvoidText = oursGoIn ? (landing.Approach ? "Break off" : "Call off") : "Leave to the garrison";
                AvoidTip = oursGoIn
                    ? landing.Approach ? "Break the landing off: no battle; the group stops where it is and its invasion is over (the base is not taken); the forces part, as after an avoided contact."
                      : "Call the landing off: no battle; the task force stays where it is."
                    : landing.Approach ? "Commit nothing more: the land units ashore, the ships that were in port and the field's ready aircraft meet the landing alone (settled at once)."
                      : "Commit none of our forces: the garrison meets the landing alone (settled at once).";
                AvoidCommand = Command("Landing", () =>
                {
                    if (!StillPending || DecisionBlocked)
                        return;
                    if (oursGoIn)
                        _sim.Invasions.CallOff(_engagement);
                    else if (Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim))
                    {
                        // A defence is a full battle even though it skips the odds and viewer.
                        if (ScheduleGarrison == null)
                            Message = "Reopen deployment to save the campaign before the defence.";
                        else
                            ScheduleGarrison();
                    }
                    else
                        _sim.Invasions.LeaveToGarrison(_engagement);
                });
                UpdateSummary();
                return;
            }
            // ((1.0.4 contact rings, S3, S5) They opened it: Avoid greyed, its tip saying why.)
            if (!AvoidEnabled)
            {
                AvoidText = "Avoid";
                AvoidTip = "They opened this fight. Only the side that opens a contact decides.";
            }
            AvoidCommand = Command("Avoid", () =>
            {
                if (!AvoidEnabled || !StillPending || DecisionBlocked || _sim.Battles.Avoid(_engagement))
                    return;
                Message = "The enemy closes in: we could not break away. Fight the battle or auto-resolve it.";
                OnChanged(nameof(AvoidVisibility));
            });
            UpdateSummary();
        }

        public override void Refresh()
        {
        }

        private DeployLook _enemyLook;
        // ((1.0.4) Counted up each time rows come or go (a tick changed who of his comes, or brought one of ours with no row): the map layer
        // makes its groups and areas again (DeploymentLayer.SyncRows).
        internal int RowsVersion { get; private set; }
        private bool _enemiesMade;

        // The enemy only as an area it is somewhere in (it starts the battle where it is: Battles.EnemyStart); under the fog of war
        // only the groups we have a contact on, by what they look like until identified. ((1.0.4 contact rings, S4) Made again after a tick of
        // his, only when the groups of his that come changed (his ticks weigh in the AI's choice: Battles.FarChoiceOf).)
        private void FillEnemies()
        {
            CampaignSim sim = _sim;
            Engagement engagement = _engagement;
            CampaignState state = sim.State;
            bool fog = state.Definition.fogOfWar, stale = false;
            SideIntel intel = state.IntelOf(engagement.PlayerSideId);
            // ((Rework O3) Not one held as a datum now: dropped for the player, as on the map, ContactMarkers.HeldAsDatum.)
            Core.State.Contact HeldOn(Mover mover) =>
                intel.Contacts.TryGetValue(mover.Id, out Core.State.Contact c) && !Core.Intel.ContactMarkers.HeldAsDatum(intel, mover.Id) ? c : null;
            List<Mover> shown = sim.Battles.InReach(engagement, engagement.EnemySideId).Where(m => !fog || HeldOn(m) != null).ToList();
            if (_enemiesMade && shown.SequenceEqual(Enemies.Select(e => e.Mover)))
                return;
            _enemiesMade = true;
            Enemies.Clear();
            Core.State.Contact latest = null;
            foreach (Mover mover in shown)
            {
                Core.State.Contact contact = HeldOn(mover);
                // Where we believe it is, as the briefing says (ContactBriefing.Believed).
                var (centre, radius) = ContactBriefing.Believed(sim, engagement, mover, fog ? contact : null);
                DeployGroup group = Group(mover, _enemyLook);
                group.IsEnemy = true;
                group.Position = centre;
                group.ZoneNm = radius;
                bool identified = !fog || contact.Identified;
                // ((Rework Q3.4) As last seen: what the group took on or lost since isn't known; fog off, the group itself.)
                group.Name = !identified ? ContactBriefing.Unidentified(contact.Kind, contact.Count) : $"{mover.Nation} {(fog ? DescribeSeen(contact) : Describe(mover))}";
                group.Distance = $"about {Nm(centre)}";
                // (0.23: an old fix's area, dead-reckoned, may miss where it starts) Said so on its row.
                group.Status = ContactBriefing.AreaStatus(state.Now, fog ? contact : null, radius);
                group.Summary = $"{(identified ? ContactBriefing.Composition(sim, mover, fog ? contact : null) : "not identified")} · {group.Status}";
                group.Tip = $"{group.Name}: {group.Summary}";
                // ((Rework Q3.4) Fog: a flag and a picture only once identified, the largest class's, as the briefing's composition.)
                group.Unknown = !identified;
                if (identified)
                {
                    group.Flag = _pictures.Flag(mover.Nation);
                    Picture(group, (fog ? contact.Units : mover is TaskForce ships ? ships.Ships.Select(s => s.UnitIni) : ((Flight)mover).Airframes.Select(a => a.UnitIni))
                        .GroupBy(u => u).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault());
                    // (An older save's contact holds no units: no picture, its kind's letters.)
                    group.Placeholder = group.Placeholder ?? (mover is Flight ? "AIR" : _sim.Battles.IsSubmarineGroup(mover) ? "SUB" : "SHIP");
                }
                bool old = fog && (state.Now - contact.LastSeen).TotalHours > ContactBriefing.FreshHoursOf(contact);
                stale |= old;
                group.Age = !fog ? "" : old ? "stale" : "fresh";
                if (fog && (latest == null || contact.LastSeen > latest.LastSeen))
                    latest = contact;
                // ((Rework A) The track's speed is real knots, Detection.Track, as the mover's own: the arrow as before.)
                if (contact != null)
                {
                    group.CourseDeg = contact.SpeedKnots > 0 ? contact.CourseDeg : null;
                    group.SpeedKnots = contact.SpeedKnots;
                }
                else if (!fog && mover.Route.Count > 0 && mover.SpeedKnots > 0)
                {
                    group.CourseDeg = GeoPoint.BearingDeg(mover.Position, mover.Route[0].Point);
                    group.SpeedKnots = mover.SpeedKnots;
                }
                Enemies.Add(group);
            }
            // ((Rework Q3.4) c1's "P-3C contact · 22 min ago": the source and age of the newest fix, as the briefing gives them.)
            double hours = latest == null ? 0 : Math.Max(0, (state.Now - latest.LastSeen).TotalHours);
            EnemyNote = latest == null ? "" : $"{latest.Source ?? "our sensors"} · {(hours < 1 ? $"{hours * 60:0} min" : $"{hours:0} h")} ago";
            EnemyHint = !fog ? _enemyHintBase
                : _enemyHintBase + " Only what our sensors have seen is shown: other enemy forces may be about, unseen."
                  + (stale ? " An area from an old fix is where it is believed now: it may be elsewhere." : "");
            RowsVersion++;
            OnChanged(nameof(NoEnemyVisibility));
        }

        // ((1.0.4 contact rings, S4-S5) A row of the Can join list ticked or unticked: the contact told (Battles.Tick; refused, the row shows it
        // as the contact holds it), the row deployed or not, the enemy's rows made again (his ticks weigh in its far groups' choice), the
        // tiles and the map brought up to date.)
        private void OnTick(DeployGroup group, bool ticked)
        {
            if (StillPending)
                _sim.Battles.Tick(_engagement, group.Mover.Id, ticked);
            SyncJoiners();
            FillEnemies();
            RefreshBeside();
            OnGroupsChanged();
        }

        private DeployLook _ourLook;
        private Deployment _preset;

        // ((1.0.4 contact rings) The Can join list as Core brings it now: Battles.InReach of his side worked out once,
        // with his ticks; each row of the list ticked and deployed when it is in it (a ticked carrier's flights aloft and a ticked flight's carrier
        // come with it, Battles.InReach's deck rule), a row added for one it brings that has none (a carrier beyond the ships' distance, a flight
        // beyond 250 nm), and such an added row taken off again once nothing brings it.
        private void SyncJoiners()
        {
            if (!_engagement.Ringed)
                return;
            List<Mover> inReach = _sim.Battles.InReach(_engagement, _engagement.PlayerSideId);
            bool changed = false;
            foreach (Mover mover in inReach)
                if (!Groups.Any(g => g.Mover == mover))
                {
                    DeployGroup added = OurRow(mover, true, Battles.FromContactNm(_engagement, mover.Position), true);
                    added.Brought = true;
                    Groups.Add(added);
                    JoinGroups.Add(added);
                    changed = true;
                }
            foreach (DeployGroup row in JoinGroups.ToList())
            {
                bool brought = inReach.Contains(row.Mover);
                row.ShowTicked(brought);
                row.Deploy = brought;
                if (!brought && row.Brought)
                {
                    Groups.Remove(row);
                    JoinGroups.Remove(row);
                    changed = true;
                }
            }
            if (!changed)
                return;
            RowsVersion++;
            OnChanged(nameof(NoJoinVisibility));
        }

        // ((Rework M1a) In Career, which friendly groups here are outside his command. ((1.0.1 package 7, items 7 and 9) And his
        // commanders' groups when he joins their battle, or that he commands them all with friendly AI disabled in Options: the line, and each of
        // our groups tagged YOURS or BESIDE YOU.) ((1.0.4) Again after a tick: what joins can change it.)
        private void RefreshBeside()
        {
            OutsideCommand = CommandBattles.BesideYouLine(_sim, _engagement);
            List<Mover> beside = CommandBattles.AlliedIn(_sim, _engagement);
            foreach (DeployGroup row in Groups)
            {
                row.Yours = beside.Count > 0 && !beside.Contains(row.Mover);
                row.Beside = beside.Count == 0 || row.Yours ? null : (CommandBattles.ShortWho(_sim.State, row.Mover) is string who ? who.ToUpperInvariant() + " · " : "") + "BESIDE YOU";
            }
        }

        // One of our groups' rows: in the fight, or (`joinable`) on the Can join list, ticked or not; its distance `ringNm` in a ringed contact.
        private DeployGroup OurRow(Mover mover, bool joinable, double ringNm, bool ticked)
        {
            CampaignSim sim = _sim;
            Engagement engagement = _engagement;
            DeployLook ourLook = _ourLook;
            bool inContact = engagement.Contacts.Contains(mover);
            DeployGroup group = Group(mover, ourLook);
            if (engagement.Ringed)
            {
                group.Distance = $"{ringNm:0} nm";
                group.RingLine = inContact ? "in contact" : group.Distance;
                group.CanJoin = joinable;
                group.ShowTicked(joinable && ticked);
            }
            group.Summary = OurSummary(mover);
            group.Flag = _pictures.Flag(mover.Nation);
            Picture(group, mover is TaskForce led ? led.Ships.FirstOrDefault()?.UnitIni : ((Flight)mover).UnitIni);
            // ((Rework Q3.4) Ref where a class is named: a flight's row; a group's names its ships' number, its leader's picture no class.)
            if (mover is TaskForce)
                group.ReferenceCommand = null;
            group.CanChange = !inContact;
            // ((1.0.1) A SEAL insertion's boat: no zone to drag it in, Battles.DeployLocked.)
            group.ZoneNm = Battles.DeployLocked(engagement) ? 0 : Battles.DeployZoneNm(mover);
            group.Waypoint = sim.Battles.DefaultWaypoint(mover, engagement);
            if (_preset?.PlacementOf(mover) is Placement placed)
            {
                group.Position = placed.Position;
                group.Waypoint = placed.Waypoint ?? group.Waypoint;
            }
            // ((The player no longer ticks the units he wants in the battle) Every one deployed.) ((1.0.4) But a row of
            // the Can join list only once ticked.)
            group.Deploy = !joinable || ticked;
            group.Changed = OnGroupsChanged;
            group.TickChanged = joinable ? OnTick : null;
            // (0.22, N15) A flight's fuel ("fuel 35 % (bingo: will turn home)"), a carrier's wing and magazine
            // ("wing 18/21 · magazine 40 %"), on its row.
            if (mover is TaskForce carriers)
            {
                var wings = carriers.Ships.Select(s => (Ship: s, Wing: CarrierWings.Summary(sim.Catalog.Ship(s.UnitIni), s))).Where(w => w.Wing != null).ToList();
                if (wings.Count > 0)
                    group.Summary += " · " + (wings.Count == 1 ? wings[0].Wing : string.Join("; ", wings.Select(w => $"{w.Ship.Name} {w.Wing}")));
            }
            if (mover is TaskForce taskForce)
            {
                for (int i = 0; i < taskForce.Ships.Count; i++)
                    group.Ships.Add(new DeployShip
                    {
                        Hull = taskForce.Ships[i],
                        Name = taskForce.Ships[i].Name,
                        VisualType = sim.Catalog.IsSubmarine(taskForce.Ships[i].UnitIni) ? MapVisualType.Submarine : MapVisualType.Surface,
                        VisualPosture = ourLook.Posture,
                        UnitColorBrush = ourLook.Brush,
                    });
                SpreadShips(group);
                if (taskForce.Ships.Count > 1)
                {
                    group.FormationVisibility = Visibility.Visible;
                    group.FormationCommand = Command("Formation", () => _formation(taskForce));
                    group.Disposition = new List<SwitchChoice>
                    {
                        new SwitchChoice("In formation", Command("In formation", () => SetDispersed(group, false)), "The escorts keep their stations on the leader", on: true),
                        new SwitchChoice("Dispersed", Command("Dispersed", () => SetDispersed(group, true)), "Each of its ships placed on its own: drag it on the map"),
                    };
                }
            }
            // (A narrow window: as the others, DeploymentViewModel.Fit.)
            group.Compact = _compact;
            return group;
        }

        // ((1.0.4 contact rings, S5) The "In the fight" heading's right text: the group whose ring opened it,
        // its setting and the distance ("inside DESRON 15's ring · Medium · 80 nm"); when they opened it, or the ring was an enemy group's (an
        // enemy landing's), only the distance it opened at ("they opened it · at 110 nm"): never an enemy's name nor setting.
        internal static string FightNoteOf(CampaignState state, Engagement engagement)
        {
            Mover opener = state.Mover(engagement.RingMoverId);
            if (engagement.TheyOpened || opener != null && opener.SideId != engagement.PlayerSideId)
                return $"they opened it · at {engagement.RingNm:0} nm";
            string inside = opener != null ? $"inside {opener.Name}'s ring" : "inside our ring";
            return engagement.RingSetting is ContactRing setting ? $"{inside} · {setting} · {engagement.RingNm:0} nm" : $"{inside} · {engagement.RingNm:0} nm";
        }

        // ((Audit M02) Whether this screen's contact still waits: settled, avoided or called off, its answers do nothing more (they closed
        // the screen only at the next tick).)
        internal bool StillPending => _sim.State.PendingEngagement == _engagement;

        // A group moved on the map: kept inside its own area, ships on water. In formation the whole formation moves
        // and stays inside the area where it fits; dispersed, only its leader moves. (Never into
        // another of our groups' areas where they overlap.)
        // ((1.0.1) Not in a SEAL insertion: the boat starts where it is, Battles.DeployLocked.)
        internal void MoveGroup(DeployGroup group, GeoPoint wanted)
        {
            if (Battles.DeployLocked(_engagement))
                return;
            if (_shared != null) _drag = new Core.Multiplayer.Decision { Kind = "deploy-position", Target = group.Mover.Id, Lat = wanted.Lat, Lon = wanted.Lon };
            group.Position = group.Mover is TaskForce taskForce && !group.Dispersed
                ? _sim.Battles.PlaceFormation(taskForce, wanted, group.Position, group.Waypoint)
                : _sim.Battles.PlaceInZone(group.Mover, wanted, group.Position);
        }

        // A dispersed ship moved on the map: inside its task force's area, on water.
        internal void MoveShip(DeployGroup group, DeployShip ship, GeoPoint wanted)
        {
            if (Battles.DeployLocked(_engagement))
                return;
            if (_shared != null) _drag = new Core.Multiplayer.Decision { Kind = "deploy-ship", Target = group.Mover.Id, Index = ship.Hull.Id, Lat = wanted.Lat, Lon = wanted.Lon };
            FollowLeader(group);
            if (IsLeader(group, ship))
                MoveGroup(group, wanted);
            else
                ship.Position = _sim.Battles.PlaceInZone(group.Mover, wanted, ship.Position);
        }

        // The task force's first ship, shown as the group itself.
        internal static bool IsLeader(DeployGroup group, DeployShip ship) => ((TaskForce)group.Mover).Ships.FirstOrDefault() == ship.Hull;

        // Where each ship of a task force is shown. In formation where it starts: on its station (the formation
        // turned to the group's first course), or, if that is outside the area or on land, as near as it can.
        // Dispersed, its own place. The leader at the group; a ship no longer in the task force nowhere.
        internal Dictionary<DeployShip, GeoPoint> ShipPositions(DeployGroup group)
        {
            FollowLeader(group);
            var taskForce = (TaskForce)group.Mover;
            var positions = new Dictionary<DeployShip, GeoPoint>();
            List<(GeoPoint Position, bool OnStation)> formation = group.Dispersed ? null : _sim.Battles.FormationStarts(taskForce, group.Position, Course(group));
            foreach (DeployShip ship in group.Ships)
            {
                int index = taskForce.Ships.IndexOf(ship.Hull);
                if (index >= 0)
                    positions[ship] = index == 0 ? group.Position : formation != null ? formation[index].Position : ship.Position;
            }
            return positions;
        }

        private static double Course(DeployGroup group) => Battles.Course(group.Position, group.Waypoint);

        // Dispersed ships round the leader, at the default spacing, inside the area and at sea. (0.25, audit F14) The leader's
        // own place too, the group's: it was left at (0°N, 0°E), where it started once the formation editor's Lead made another
        // ship the leader.
        private void SpreadShips(DeployGroup group)
        {
            var taskForce = (TaskForce)group.Mover;
            List<GeoPoint> starts = _sim.Battles.DispersedStarts(taskForce, group.Position, Course(group));
            foreach (DeployShip ship in group.Ships)
            {
                int index = taskForce.Ships.IndexOf(ship.Hull);
                if (index == 0)
                    ship.Position = group.Position;
                else if (index > 0)
                    ship.Position = starts[index];
            }
            // (Spread round the leader it has now: nothing to swap for it, FollowLeader.)
            group.Leader = taskForce.Ships.FirstOrDefault();
        }

        // (0.25, audit F14) Another ship made the leader in the formation editor (Lead: Orders.SetLeader reorders the task force):
        // dispersed, the old leader keeps the place it was shown at, the group's, and the group moves to the new leader's own,
        // so that every ship stays where the player put it. In formation nothing moves (the formation forms on the group).
        private void FollowLeader(DeployGroup group)
        {
            if (!(group.Mover is TaskForce taskForce) || taskForce.Ships.Count == 0 || group.Leader == taskForce.Ships[0])
                return;
            DeployShip was = group.Ships.FirstOrDefault(s => s.Hull == group.Leader);
            DeployShip now = group.Ships.FirstOrDefault(s => s.Hull == taskForce.Ships[0]);
            group.Leader = taskForce.Ships[0];
            if (!group.Dispersed)
                return;
            if (was != null)
                was.Position = group.Position;
            if (now != null)
                group.Position = now.Position;
        }

        // Its first waypoint moved: anywhere for aircraft, on water for ships. A formation turns with its course,
        // so it is fitted into its area again.
        internal void MoveWaypoint(DeployGroup group, GeoPoint wanted)
        {
            if (_shared != null) _drag = new Core.Multiplayer.Decision { Kind = "deploy-heading", Target = group.Mover.Id, Lat = wanted.Lat, Lon = wanted.Lon };
            group.Waypoint = _sim.Battles.PlaceWaypoint(group.Mover, wanted, group.Waypoint);
            Refit(group);
        }

        // Formations fitted into their areas again (after a course or a formation changed).
        internal void Refit()
        {
            for (int i = 0; i < Groups.Count; i++)
                Refit(Groups[i]);
        }

        private void Refit(DeployGroup group)
        {
            if (group.Dispersed || !(group.Mover is TaskForce taskForce) || Battles.DeployLocked(_engagement))
                return;
            // Only when something changed (the layer refreshes 4 times a second). ((Rework Q3.4) An integer, nothing allocated.)
            if (_fitted.TryGetValue(group, out int last) && last == FitKey(group, taskForce))
                return;
            group.Position = _sim.Battles.PlaceFormation(taskForce, group.Position, group.Position, group.Waypoint);
            _fitted[group] = FitKey(group, taskForce);
        }

        private readonly Dictionary<DeployGroup, int> _fitted = new Dictionary<DeployGroup, int>();

        // What a formation's fit depends on: where it is, its course, its ships and stations.
        private int FitKey(DeployGroup group, TaskForce taskForce)
        {
            int key = Signature.Mix(Signature.Mix(0, group.Position.Lat, 1e5), group.Position.Lon, 1e5);
            key = Signature.Mix(Signature.Mix(key, group.Waypoint.Lat, 1e5), group.Waypoint.Lon, 1e5);
            for (int i = 0; i < taskForce.Ships.Count; i++)
            {
                int id = taskForce.Ships[i].Id;
                key = Signature.Mix(key, id);
                if (taskForce.Stations.TryGetValue(id, out var station))
                    key = Signature.Mix(Signature.Mix(key, station.Right, 1e3), station.Ahead, 1e3);
            }
            return key;
        }

        internal void Select(DeployGroup group)
        {
            foreach (DeployGroup g in Groups.Concat(Enemies))
                g.Selected = g == group;
        }

        private DeployGroup Group(Mover mover, DeployLook look)
        {
            bool submarines = mover is TaskForce t && t.Ships.All(s => _sim.Catalog.IsSubmarine(s.UnitIni));
            var group = new DeployGroup
            {
                Mover = mover,
                Name = mover.Name,
                Distance = Nm(mover.Position),
                Position = mover.Position,
                VisualType = mover is Flight ? MapVisualType.Air : submarines ? MapVisualType.Submarine : MapVisualType.Surface,
                VisualPosture = look.Posture,
                UnitColorBrush = look.Brush,
            };
            group.ShowCommand = Command("Show group", () =>
            {
                Select(group);
                _show(group);
            });
            return group;
        }

        // ((Rework Q3.4) A row's picture: the game's profile, else its type's letters, faded; its class's unit reference.)
        private void Picture(FleetPictureRow row, string unitIni)
        {
            if (row is DeployGroup group) group.PictureUnit = unitIni;
            if (string.IsNullOrEmpty(unitIni))
                return;
            var (abbreviation, _, _) = _pictures.TypeOf(unitIni);
            row.Profile = _pictures.Profile(unitIni);
            row.Placeholder = !string.IsNullOrEmpty(abbreviation) ? abbreviation : _sim.Catalog.IsSubmarine(unitIni) ? "SUB" : row is AirfieldRow || row is DeployGroup g && g.Mover is Flight ? "AIR" : "SHIP";
            if (_pictures.HasReference(unitIni))
                row.ReferenceCommand = Command("Unit reference", () =>
                {
                    if (_refused?.Invoke() != true)
                        _pictures.OpenReference(unitIni);
                });
        }

        // ((Rework Q3.4) An airfield row's picture and stepper.)
        private void Stepper(AirfieldRow row)
        {
            Picture(row, row.UnitIni);
            row.LessCommand = Command("Fewer aircraft", () => row.SelectedCount = Math.Max(0, row.SelectedCount - 1));
            row.MoreCommand = Command("More aircraft", () => row.SelectedCount = Math.Min(row.Most, row.SelectedCount + 1));
        }

        // What a row's field has left for it: its stock less what the other rows at the field are sending. (0.24: not the armed
        // flights', already out of the stock.)
        private BaseStock LeftFor(AirfieldRow row)
        {
            BaseStock left = _sim.State.StockOf(row.Squadron.BaseId).Copy();
            foreach (AirfieldRow other in Airfields.Where(r => r != row && r.Armed == null && r.Squadron.BaseId == row.Squadron.BaseId && r.SelectedCount > 0 && r.SelectedLoadout != null))
                Logistics.Reserve(left, _sim.Catalog, _sim.Catalog.Aircraft(other.UnitIni).Loadout(other.SelectedLoadout), other.SelectedCount);
            return left;
        }

        // A row's count or loadout chosen: the other rows at its field have that much less (their choices cut down if
        // need be), and the summary follows.
        private void OnAirfieldChanged(AirfieldRow row)
        {
            foreach (AirfieldRow other in Airfields.Where(r => r != row && r.Squadron.BaseId == row.Squadron.BaseId))
                other.Recheck();
            OnGroupsChanged();
        }

        private void OnGroupsChanged()
        {
            UpdateSummary();
            GroupsChanged?.Invoke();
        }

        // ((Rework Q3.4) The KPIs: as the player ticks, counts and chooses, never on a tick.)
        private void UpdateSummary()
        {
            int groups = Groups.Count(g => g.Deploy);
            int aircraft = Airfields.Sum(a => a.SelectedCount);
            int fields = Airfields.Where(a => a.SelectedCount > 0).Select(a => a.Squadron.BaseId).Distinct().Count();
            // ((1.0.4 contact rings, S5) A ringed contact's tile: "In the fight", its groups, how many of the Can join list are ticked.)
            if (Ringed)
            {
                int joining = JoinGroups.Count(g => g.Ticked);
                Kpis[0].Fill("In the fight", $"{FightGroups.Count} group{(FightGroups.Count == 1 ? "" : "s")}", joining > 0 ? $"{joining} joining" : "none joining");
            }
            else
                Kpis[0].Fill("In reach", $"{Groups.Count} group{(Groups.Count == 1 ? "" : "s")}", $"{groups} deployed");
            Kpis[1].Fill("Air", aircraft.ToString(), fields > 0 ? $"from {fields} field{(fields == 1 ? "" : "s")}" : "from airfields");
        }

        // Dispersing spreads the task force round its leader, where each of its ships can then be moved. (That group
        // alone: the others keep theirs.) Back in formation, it is fitted into its area again (Refit).
        internal void SetDispersed(DeployGroup group, bool dispersed)
        {
            if (!group.CanEdit || group.Dispersed == dispersed || group.Disposition == null)
                return;
            if (_shared != null)
            {
                Send(new Core.Multiplayer.Decision { Kind = "deploy-spread", Target = group.Mover.Id, On = dispersed });
                return;
            }
            group.Dispersed = dispersed;
            group.Disposition[0].On = !dispersed;
            group.Disposition[1].On = dispersed;
            if (dispersed)
                SpreadShips(group);
            else
                _fitted.Remove(group);
            GroupsChanged?.Invoke();
        }

        internal Action<Action> SchedulePlay { get; set; }
        internal Action ScheduleGarrison { get; set; }
        internal Func<bool> DecisionPending { get; set; }
        private bool DecisionBlocked => DecisionPending?.Invoke() == true;

        private void Play()
        {
            if (DecisionBlocked) return;
            // The shared scheduler writes and rotates autosaves before invoking PlayNow.
            if (SchedulePlay == null) PlayNow();
            else if (CheckDeployment()) SchedulePlay(PlayNow);
        }

        private void PlayNow()
        {
            BattlePlan plan = PlanOfDeployment();
            if (plan != null)
                _play(plan, Title);
        }

        // Settled on the units' ratings instead of fought (the auto-resolve window, then the battle report).
        // ((Audit L32) The carriers' arming flights not stood down for the odds, only once RESOLVE is pressed: Back keeps them arming.)
        private void AutoResolveBattle()
        {
            if (DecisionBlocked) return;
            // ((Rework G8) A SEAL insertion is played or broken off, never auto-resolved.)
            if (_engagement.Insertion != null)
            {
                Message = "A SEAL insertion is played, never auto-resolved: play the battle or break off.";
                return;
            }
            BattlePlan plan = PlanOfDeployment(standDown: false);
            if (plan != null)
                _autoResolve(plan);
        }

        // (0.25, audit F13) The odds window's plan no longer the deployment (a group ticked out, an airfield's count changed, a group
        // moved, another leader): the odds worked out again for the deployment as it is now, said so, instead of the old plan
        // being resolved. With nothing deployed now, the scene says so (PlanOfDeployment) and nothing is resolved.
        internal void AutoResolveAgain()
        {
            BattlePlan plan = PlanOfDeployment(standDown: false);
            if (plan == null)
                return;
            Message = "The deployment changed after the odds were worked out: these are the odds for it now.";
            _autoResolve(plan);
        }

        // (0.25, audit F13) What the battle's plan is made of here, to tell whether it changed since an auto-resolve's odds: the
        // groups ticked, where they start and head, formation or dispersed, each task force's order, stations and ships'
        // places, and each airfield row's count and loadout.
        internal string DeploymentKey()
        {
            string At(GeoPoint p) => $"{p.Lat:F5},{p.Lon:F5}";
            var key = new System.Text.StringBuilder();
            foreach (DeployGroup group in Groups.Where(g => g.Deploy))
            {
                key.Append($"|{(group.Dispersed ? "D" : "F")}{group.Mover.Id}@{At(group.Position)}>{At(group.Waypoint)}");
                if (group.Mover is TaskForce taskForce)
                    foreach (Hull ship in taskForce.Ships)
                        key.Append($";{ship.Id}" + (taskForce.Stations.TryGetValue(ship.Id, out var st) ? $":{st.Right},{st.Ahead}" : "")
                                   + (group.Dispersed && group.Ships.FirstOrDefault(s => s.Hull == ship) is DeployShip placed ? $"@{At(placed.Position)}" : ""));
            }
            foreach (AirfieldRow row in Airfields)
                key.Append($"|{row.Squadron.Id}:{row.UnitIni}:{row.Armed?.Id}={row.SelectedCount}x{row.SelectedLoadout}");
            return key.ToString();
        }

        private bool CheckDeployment()
        {
            if (Groups.Any(g => g.Deploy) || Airfields.Any(a => a.SelectedCount > 0)) return true;
            Message = "Deploy at least one task force or flight, or avoid the contact.";
            return false;
        }

        // Check the current selection again after any wait for the guest.
        private BattlePlan PlanOfDeployment(bool standDown = true)
        {
            if (!CheckDeployment()) return null;
            Deployment deployment = ScreenDeployment();
            // The battle's own briefing names what fights (the one read here named all within reach): ContactDefaults.Plan, as the
            // fast-forward's.
            // Building a tactical plan can cancel arming carrier flights. Save first.
            if (standDown && _beforePlay?.Invoke() is string refusal)
            {
                ShowLaunchFailure(refusal);
                return null;
            }
            return ContactDefaults.Plan(_sim, _engagement, deployment, standDown);
        }

        // ((Leave to commander uses the Deploy tab changes too) What the screen deploys as it stands: PLAY BATTLE's and
        // AUTO-RESOLVE's plan, and LEAVE TO COMMANDER's (STAY OUT's) settlement. A new one each call.
        private Deployment ScreenDeployment()
        {
            var deployment = new Deployment();
            foreach (DeployGroup group in Groups.Where(g => g.Deploy))
            {
                FollowLeader(group);
                if (group.Mover is TaskForce taskForce)
                    deployment.TaskForces.Add(taskForce);
                else if (group.Mover is Flight flight)
                    deployment.Flights.Add(flight);
                deployment.Placements[group.Mover.Id] = new Placement { Position = group.Position, Waypoint = group.Waypoint };
                if (group.Dispersed)
                {
                    deployment.DispersedIds.Add(group.Mover.Id);
                    foreach (DeployShip ship in group.Ships.Where(s => !IsLeader(group, s)))
                        deployment.ShipPlacements[ship.Hull.Id] = ship.Position;
                }
            }
            foreach (AirfieldRow row in Airfields.Where(r => r.SelectedCount > 0))
                deployment.Sorties.Add(new AirfieldSortie { Squadron = row.Squadron, UnitIni = row.UnitIni, LoadoutName = row.SelectedLoadout, Count = row.SelectedCount, Armed = row.Armed });
            return deployment;
        }

        // ((Rework Q3.4, c1) The line under one of our groups: "3 ships · 18 kn · fuel 72 %", "4 × F-14A · fuel 35 % (bingo: will turn home)".)
        private string OurSummary(Mover mover)
        {
            if (mover is Flight flight)
                return $"{flight.Airframes.Count} × {_sim.Catalog.Aircraft(flight.UnitIni).DisplayName} · {BattleFuel.Describe(_sim.State, _sim.Air, flight)}";
            var taskForce = (TaskForce)mover;
            bool submarines = taskForce.Ships.All(s => _sim.Catalog.IsSubmarine(s.UnitIni));
            string line = $"{taskForce.Ships.Count} {(submarines ? "boat" : "ship")}{(taskForce.Ships.Count == 1 ? "" : "s")} · {taskForce.SpeedKnots:0} kn";
            return taskForce.Convoy == null ? $"{line} · fuel {Logistics.FuelLevel(taskForce) * 100:0} %" : line;
        }

        // ((Rework Q3.4) An identified group as last seen, Describe's words from its contact's units; an older save's contact holds none: its own count
        // and kind, never the group's.)
        private string DescribeSeen(Core.State.Contact contact)
        {
            List<string> units = contact.Units;
            int count = units.Count > 0 ? units.Count : contact.Count;
            if (contact.Kind == ContactKind.Air)
                return $"flight, {(units.Count > 0 ? $"{count} × {_sim.Catalog.Aircraft(units[0]).DisplayName}" : $"{count} aircraft")}";
            bool submarines = contact.Kind == ContactKind.Submarine || units.Count > 0 && units.All(_sim.Catalog.IsSubmarine);
            return $"{(submarines ? "submarine task force" : "task force")}, {count} {(submarines ? "boat" : "ship")}{(count == 1 ? "" : "s")}";
        }

        private string Describe(Mover mover)
        {
            if (mover is TaskForce taskForce)
            {
                bool submarines = taskForce.Ships.All(s => _sim.Catalog.IsSubmarine(s.UnitIni));
                return $"{(submarines ? "submarine task force" : "task force")}, {taskForce.Ships.Count} {(submarines ? "boat" : "ship")}{(taskForce.Ships.Count == 1 ? "" : "s")}";
            }
            if (mover is Flight flight)
                return $"flight, {flight.Airframes.Count} × {_sim.Catalog.Aircraft(flight.UnitIni).DisplayName}";
            return "";
        }

        private string Nm(GeoPoint position) => $"{GeoPoint.DistanceNm(position, _engagement.Point):0} nm";
    }
}
