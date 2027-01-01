using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // (Rework O6: ORDER OF BATTLE, an enemy commander's dossier in the game's service-record look) Left,
    // (one enemy side at a time, its flag and name in the header, the next side a click away) its fleets, sectors and the task forces
    // we know of with the commanders we have met (the TreeView's chevrons; "commander unknown" for one never met; a commander we captured struck
    // through, CAPTURED, (P8) one lost with his flagship struck through, LOST; the traits known as sand bars) and its bases as last seen. Middle, the selected base: each part as last seen with its own
    // time and source, what invading it takes, our next satellite over it. Right, the selected commander's dossier as the game's service record
    // turned on the enemy: the nation and navy box, the record against us, the sources with their grades, the header row (an empty dark frame: no photo
    // held; "Commander" over his name; his post and (his superior as we believe it, his status line from our last sighting); captured
    // or not with the chance to take him; his rank with the mod's drawn shoulder board), his traits as cards with their evidence ("?" for each
    // unknown), the career as far as known. Nothing of a commander never met is shown.
    public sealed partial class IntelWindowViewModel
    {
        public ObservableCollection<OrbatRow> Orbat { get; } = new ObservableCollection<OrbatRow>();
        public ObservableCollection<BaseRow> EnemyBases { get; } = new ObservableCollection<BaseRow>();
        public ObservableCollection<BasePartRow> BaseParts { get; } = new ObservableCollection<BasePartRow>();
        public List<IntelChoice> OrbatModes { get; } = new List<IntelChoice>();
        public List<IntelChoice> OrbatSides { get; } = new List<IntelChoice>();
        private string _orbatMode = "both", _selectedOrbat, _selectedBase, _orbatSide, _baseDrawn;
        private int _selectedPerson;
        private List<IntelBoard.BaseLine> _baseLines = new List<IntelBoard.BaseLine>();
        public Visibility CommandsVisibility => IntelInk.Shown(_orbatMode != "bases");
        public Visibility BasesVisibility => IntelInk.Shown(_orbatMode != "commands");
        public Visibility SidesVisibility => IntelInk.Shown(OrbatSides.Count > 1);
        private string _enemySide, _nextSide;
        private TextureSource _enemyFlag;
        public string EnemySide { get => _enemySide; private set => Set(ref _enemySide, value); }
        public string NextSide { get => _nextSide; private set => Set(ref _nextSide, value); }
        public TextureSource EnemyFlag { get => _enemyFlag; private set => Set(ref _enemyFlag, value); }
        public ICommand NextSideCommand { get; private set; }
        public Geometry ChevronGlyph => IntelInk.Chevron;
        public Geometry SurfaceGlyph => IntelInk.Surface;
        public Brush HostileInk => IntelInk.Hostile;

        private void MakeOrbat()
        {
            foreach (var (key, name) in new[] { ("commands", "Commands"), ("bases", "Bases"), ("both", "Both") })
                OrbatModes.Add(new IntelChoice { Key = key, Name = name, On = key == _orbatMode, Command = Command($"INTEL order of battle {name}", () => OrbatMode(key)) });
            // ((One tab per enemy side) The enemy sides, the first chosen.)
            CampaignState state = _sim.State;
            foreach (SideDefinition side in state.Definition.sides.Where(s => !state.IsPlayerSide(s.id)))
            {
                string id = side.id;
                OrbatSides.Add(new IntelChoice { Key = id, Name = side.name, Tip = $"{side.name}'s commands and bases", Command = Command($"INTEL side {side.name}", () => ChooseSide(id)) });
            }
            _orbatSide = OrbatSides.FirstOrDefault()?.Key;
            if (OrbatSides.Count > 0)
                OrbatSides[0].On = true;
            NextSideCommand = Command("INTEL: next enemy side", () =>
            {
                int i = OrbatSides.FindIndex(s => s.Key == _orbatSide);
                if (OrbatSides.Count > 1)
                    ChooseSide(OrbatSides[(i + 1) % OrbatSides.Count].Key);
            });
            BaseShowCommand = Command("INTEL: show the base", () =>
            {
                if (_sim.State.Definition.Base(_selectedBase ?? "") is BaseDefinition b)
                    ShowOnMap(_sim.State.Position(b));
            });
        }

        private void ChooseSide(string id)
        {
            if (id == _orbatSide)
                return;
            _orbatSide = id;
            foreach (IntelChoice c in OrbatSides)
                c.On = c.Key == id;
            _selectedOrbat = null;
            _selectedBase = null;
            SyncOrbat();
        }

        private void OrbatMode(string key)
        {
            _orbatMode = key;
            foreach (IntelChoice c in OrbatModes)
                c.On = c.Key == key;
            OnChanged(nameof(CommandsVisibility));
            OnChanged(nameof(BasesVisibility));
        }

        private void SyncOrbat()
        {
            CampaignState state = _sim.State;
            // ((The order of battle list's arrows work) The list as its arrows have it: what lies
            // under a folded command (the deeper lines after it) left out; the commands that have anything under them, for their arrow.
            List<IntelBoard.OrbatLine> all = IntelBoard.Orbat(state, _orbatSide);
            var lines = new List<IntelBoard.OrbatLine>(all.Count);
            _orbatParents.Clear();
            int foldedAt = int.MaxValue;
            IntelBoard.OrbatLine folded = null;
            for (int i = 0; i < all.Count; i++)
            {
                if (i + 1 < all.Count && all[i + 1].Depth > all[i].Depth)
                    _orbatParents.Add(all[i].Key);
                if (all[i].Depth > foldedAt)
                {
                    // (The selected line folded away: the selection goes to the command it was folded under, not to the first met.)
                    if (all[i].Key == _selectedOrbat && folded != null)
                    {
                        _selectedOrbat = folded.Key;
                        _selectedPerson = folded.PersonId;
                    }
                    continue;
                }
                folded = _orbatFolded.Contains(all[i].Key) ? all[i] : null;
                foldedAt = folded != null ? all[i].Depth : int.MaxValue;
                lines.Add(all[i]);
            }
            SideDefinition enemy = state.Definition.Side(_orbatSide ?? "");
            EnemySide = enemy?.name ?? "The enemy";
            EnemyFlag = UnitImages.Flag(enemy?.nations.FirstOrDefault());
            int at = OrbatSides.FindIndex(s => s.Key == _orbatSide);
            NextSide = OrbatSides.Count > 1 ? $"{OrbatSides[(at + 1) % OrbatSides.Count].Name}: next tab" : "";
            RowSync.Sync(Orbat, lines, r => r.Key, l => l.Key, MakeOrbatRow, FillOrbatLine);
            _baseLines = IntelBoard.Bases(_sim, _orbatSide);
            RowSync.Sync(EnemyBases, _baseLines, r => r.Key, b => b.Key, b => MakeBaseRow(b), (r, b) => { });
            // (A selection: the commander picked from elsewhere (CONTACTS, REPORTS), else the one kept, else the first met.)
            if (_selectedPerson != 0)
                _selectedOrbat = lines.FirstOrDefault(l => l.PersonId == _selectedPerson)?.Key ?? _selectedOrbat;
            if (_selectedOrbat == null || lines.All(l => l.Key != _selectedOrbat))
                _selectedOrbat = lines.FirstOrDefault(l => l.Met)?.Key;
            IntelBoard.OrbatLine chosen = lines.FirstOrDefault(l => l.Key == _selectedOrbat);
            _selectedPerson = chosen?.PersonId ?? _selectedPerson;
            foreach (OrbatRow row in Orbat)
                row.Selected = row.Key == _selectedOrbat;
            if (_selectedBase == null || _baseLines.All(b => b.Key != _selectedBase))
                _selectedBase = _baseLines.FirstOrDefault(b => b.Seen)?.Key ?? _baseLines.FirstOrDefault()?.Key;
            foreach (BaseRow row in EnemyBases)
                row.Selected = row.Key == _selectedBase;
            FillBase(_baseLines.FirstOrDefault(b => b.Key == _selectedBase));
            // (A commander picked from elsewhere may have no line here (his group out of sight, another side's tab): his dossier all the same.)
            FillDossier(chosen?.Met == true ? chosen.PersonId : _selectedPerson);
            OrbatNone = lines.Count == 0 ? "No enemy command known." : "";
        }

        private string _orbatNone;
        public string OrbatNone { get => _orbatNone; private set => Set(ref _orbatNone, value); }

        private OrbatRow MakeOrbatRow(IntelBoard.OrbatLine line)
        {
            var row = new OrbatRow { Key = line.Key };
            row.SelectCommand = Command("INTEL: a command", () =>
            {
                _selectedOrbat = row.Key;
                _selectedPerson = row.PersonId;
                foreach (OrbatRow r in Orbat)
                    r.Selected = r.Key == row.Key;
                FillDossier(row.PersonId);
            });
            // (Its arrow: what lies under it folded away, or shown again.
            row.FoldCommand = Command("INTEL: fold a command", () =>
            {
                if (!_orbatFolded.Remove(row.Key))
                    _orbatFolded.Add(row.Key);
                SyncOrbat();
            });
            FillOrbatLine(row, line);
            return row;
        }

        // The commands folded by their arrows (by key, kept while the window lives), and those with anything under them.
        private readonly HashSet<string> _orbatFolded = new HashSet<string>(), _orbatParents = new HashSet<string>();

        // A line's row, with its arrow: none on a command with nothing under it; down while open, right once folded.
        private void FillOrbatLine(OrbatRow row, IntelBoard.OrbatLine line)
        {
            FillOrbatRow(row, line);
            bool parent = row.ChevronVisibility == Visibility.Visible && _orbatParents.Contains(line.Key);
            row.Fold(parent, parent && _orbatFolded.Contains(line.Key));
        }

        private static void FillOrbatRow(OrbatRow row, IntelBoard.OrbatLine line)
        {
            bool group = line.Kind == EnemyPost.FleetKind || line.Kind == EnemyPost.SectorKind || line.Kind == "group";
            row.PersonId = line.PersonId;
            row.At = line.At;
            row.Indent = line.Depth * 16;
            row.Name = line.Name;
            row.Line = line.Line;
            row.NameSize = line.Depth == 0 ? 15 : 13;
            row.Fade = line.Opacity;
            row.ChevronVisibility = IntelInk.Shown(group);
            row.SymbolVisibility = IntelInk.Shown(line.Kind == EnemyPost.TaskForceKind);
            row.CapturedVisibility = IntelInk.Shown(line.Captured);
            // ((Rework P8, package U) Lost with his flagship: struck through with a LOST tag, as a captured one.)
            row.LostVisibility = IntelInk.Shown(line.Lost && !line.Captured);
            row.StruckVisibility = IntelInk.Shown(line.Captured || line.Lost);
            row.BarsVisibility = IntelInk.Shown(!line.Captured && !line.Lost && line.Met);
            // ((Performance) The bars set again only when what they show changed.)
            int lit = (int)Math.Round(line.TraitsKnown * 4.0 / Math.Max(4, line.TraitsAll));
            if (row.Lit != lit || row.Bars.Count == 0)
            {
                row.Lit = lit;
                var bars = new List<Brush>();
                for (int i = 0; i < 4; i++)
                    bars.Add(i < lit ? IntelInk.Sand : IntelInk.BarOff);
                row.Bars = bars;
            }
        }

        private BaseRow MakeBaseRow(IntelBoard.BaseLine b)
        {
            var row = new BaseRow { Key = b.Key, Name = b.Name, Kind = b.Kind, Glyph = b.Airfield ? IntelInk.Airfield : IntelInk.NavalBase };
            row.SelectCommand = Command("INTEL: an enemy base", () =>
            {
                _selectedBase = row.Key;
                foreach (BaseRow r in EnemyBases)
                    r.Selected = r.Key == row.Key;
                FillBase(_baseLines.FirstOrDefault(x => x.Key == row.Key));
                // ((Tutorial lesson 8) Picked by the player, not the list's own first choice: noted.)
                Noted?.Invoke(Lessons.IntelBase + row.Key);
            });
            return row;
        }

        // --- The selected base -------------------------------------------------------------------------------------------------------------

        private string _baseName, _baseKind, _baseHolder, _baseInvade, _baseStruck, _baseNextPass;
        private bool _baseShown;
        public string BaseName { get => _baseName; private set => Set(ref _baseName, value); }
        public string BaseKind { get => _baseKind; private set => Set(ref _baseKind, value); }
        public string BaseHolder { get => _baseHolder; private set => Set(ref _baseHolder, value); }
        public string BaseInvade { get => _baseInvade; private set => Set(ref _baseInvade, value); }
        public string BaseStruck { get => _baseStruck; private set { if (Set(ref _baseStruck, value)) OnChanged(nameof(BaseStruckVisibility)); } }
        public Visibility BaseStruckVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_baseStruck));
        public string BaseNextPass { get => _baseNextPass; private set => Set(ref _baseNextPass, value); }
        public Visibility BaseVisibility => IntelInk.Shown(_baseShown);
        public ICommand BaseShowCommand { get; private set; }
        public string BaseNote => "Each part as it was when last seen, with its own time and source: a satellite pass updates ships and aircraft, ELINT the radar sites, our forces close by the troops.";

        private void FillBase(IntelBoard.BaseLine b)
        {
            if (b == null)
            {
                if (_baseShown)
                {
                    _baseShown = false;
                    OnChanged(nameof(BaseVisibility));
                }
                return;
            }
            if (!_baseShown)
            {
                _baseShown = true;
                OnChanged(nameof(BaseVisibility));
            }
            BaseName = b.Name;
            BaseKind = b.Kind;
            BaseHolder = $"{char.ToUpperInvariant(b.Kind[0])}{b.Kind.Substring(1)} · held by {b.Holder}";
            BaseInvade = b.Invade;
            BaseStruck = b.Struck;
            string pass = IntelBoard.NextOurPassOver(_sim, b.At);
            BaseNextPass = pass != null ? $"Our next satellite over it: {pass}" : "No pass of ours over it in the next day";
            // (Its parts filled again only when they changed.)
            string drawn = b.Key + "|" + string.Join("|", b.Parts.Select(p => $"{p.Text}/{p.Seen}/{p.Step}"));
            if (drawn == _baseDrawn)
                return;
            _baseDrawn = drawn;
            BaseParts.Clear();
            foreach (IntelBoard.BasePart part in b.Parts)
                BaseParts.Add(new BasePartRow
                {
                    Name = part.Name, Text = part.Text, Seen = part.Known ? part.Seen : "never", SeenInk = part.Known ? AgeBrushes.For(part.Step) : IntelInk.Faint,
                    Source = part.Known ? part.Source : $"seen by {part.Source}", TextInk = part.Known ? IntelInk.Highlight : IntelInk.Faint,
                });
        }

        // --- The dossier --------------------------------------------------------------------------------------------------------------------

        public ObservableCollection<TraitRow> DossierTraits { get; } = new ObservableCollection<TraitRow>();
        public ObservableCollection<FigureRow> DossierRecord { get; } = new ObservableCollection<FigureRow>();
        public ObservableCollection<EvidenceRow> DossierSources { get; } = new ObservableCollection<EvidenceRow>();
        public ObservableCollection<CareerRow> DossierCareer { get; } = new ObservableCollection<CareerRow>();
        private bool _dossierShown;
        private int _dossierFor = -1;
        private int _dossierRevision = -1, _dossierDetection = -1;
        private string _dName, _dRank, _dPost, _dNavy, _dNation, _dStatus, _dCaptureNote, _dTraitsNote, _dMet, _dTitle, _dUnder, _dStatusLine, _dClosed = "";
        private Brush _dStatusInk, _dStatusMark = StatusMarkAtSea;
        private Geometry _dBoardMarks;
        private TextureSource _dFlag;
        public Visibility DossierVisibility => IntelInk.Shown(_dossierShown);
        public Visibility NoDossierVisibility => IntelInk.Shown(!_dossierShown);
        public string DossierTitle { get => _dTitle; private set => Set(ref _dTitle, value); }
        public string DossierName { get => _dName; private set => Set(ref _dName, value); }
        public string DossierRank { get => _dRank; private set => Set(ref _dRank, value); }
        public string DossierPost { get => _dPost; private set => Set(ref _dPost, value); }
        public string DossierUnder { get => _dUnder; private set { if (Set(ref _dUnder, value)) OnChanged(nameof(DossierUnderVisibility)); } }
        public Visibility DossierUnderVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_dUnder));
        public string DossierStatusLine { get => _dStatusLine; private set => Set(ref _dStatusLine, value); }
        public Brush DossierStatusInk { get => _dStatusInk; private set => Set(ref _dStatusInk, value); }
        // ((Rework P8, package U) The status line's diamond: the hostile red, grey once he is lost with his ship; "closed
        // 20 Jul" beside "Record against us" then.)
        public Brush DossierStatusMark { get => _dStatusMark; private set => Set(ref _dStatusMark, value); }
        public string DossierClosed { get => _dClosed; private set { if (Set(ref _dClosed, value)) OnChanged(nameof(DossierClosedVisibility)); } }
        public Visibility DossierClosedVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_dClosed));
        private static readonly Brush StatusMarkAtSea = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x4B, 0x3E));
        public string DossierNavy { get => _dNavy; private set => Set(ref _dNavy, value); }
        public string DossierNation { get => _dNation; private set => Set(ref _dNation, value); }
        public string DossierStatus { get => _dStatus; private set => Set(ref _dStatus, value); }
        public string DossierCaptureNote { get => _dCaptureNote; private set => Set(ref _dCaptureNote, value); }
        public string DossierTraitsNote { get => _dTraitsNote; private set => Set(ref _dTraitsNote, value); }
        public string DossierMet { get => _dMet; private set => Set(ref _dMet, value); }
        public Geometry DossierBoardMarks { get => _dBoardMarks; private set => Set(ref _dBoardMarks, value); }
        public TextureSource DossierFlag { get => _dFlag; private set { if (Set(ref _dFlag, value)) OnChanged(nameof(DossierFlagVisibility)); } }
        public Visibility DossierFlagVisibility => IntelInk.Shown(_dFlag != null);
        public string NoDossierText => "Pick a commander we have met. An enemy commander is known by name once his forces are identified or fought, or a report names him.";

        // (The dossier at a narrow window (150 % on 1080p): its trait cards two a row, the frame smaller, the name wrapping.)
        public const double NarrowWidth = 1600;
        private int _traitColumns = 4;
        public int TraitColumns { get => _traitColumns; private set => Set(ref _traitColumns, value); }
        private double _silhouetteWidth = 150;
        public double SilhouetteWidth { get => _silhouetteWidth; private set { if (Set(ref _silhouetteWidth, value)) OnChanged(nameof(SilhouetteHeight)); } }
        public double SilhouetteHeight => _silhouetteWidth * 4 / 3;
        private double _dossierColumn = 186;
        public double DossierColumn { get => _dossierColumn; private set => Set(ref _dossierColumn, value); }

        // ((Rework P8, package U) The career lines' note at most this wide (a lost admiral's "sunk by <our group>, <where>"), cut with its tip.)
        private double _careerNoteWidth = 300;
        public double CareerNoteWidth { get => _careerNoteWidth; private set => Set(ref _careerNoteWidth, value); }

        private void Narrowed()
        {
            bool narrow = _viewWidth < NarrowWidth;
            TraitColumns = narrow ? 2 : 4;
            SilhouetteWidth = narrow ? 96 : 150;
            DossierColumn = narrow ? 150 : 186;
            CareerNoteWidth = narrow ? 150 : 300;
        }

        private void FillDossier(int personId)
        {
            IntelBoard.DossierView view = personId == 0 ? null : IntelBoard.DossierOf(_sim.State, personId, _sim.Catalog);
            bool shown = view != null;
            if (shown != _dossierShown)
            {
                _dossierShown = shown;
                OnChanged(nameof(DossierVisibility));
                OnChanged(nameof(NoDossierVisibility));
            }
            int revision = _sim.State.IntelReports?.Revision ?? 0, detection = _sim.IntelRevision;
            if (view == null)
                return;
            // (His status line follows our sightings; the rest only his dossier.)
            DossierUnder = view.Under;
            DossierStatusLine = view.StatusLine;
            DossierStatusInk = view.Captured ? IntelInk.Faint : view.Lost ? IntelInk.Unverified : AgeBrushes.For(view.StatusStep);
            DossierStatusMark = view.Lost ? IntelInk.Faint : StatusMarkAtSea;
            DossierClosed = view.Closed;
            _dossierDetection = detection;
            if (personId == _dossierFor && revision == _dossierRevision)
                return;
            _dossierFor = personId;
            _dossierRevision = revision;
            DossierTitle = $"{view.Rank} {view.Name} · {view.Post}";
            DossierName = view.Name;
            DossierRank = view.Rank;
            DossierPost = $"Commander, {view.Post}";
            DossierNavy = view.Navy;
            DossierNation = view.Nation ?? "";
            DossierFlag = UnitImages.Flag(view.Nation);
            DossierStatus = view.Status;
            DossierCaptureNote = view.CaptureNote;
            DossierTraitsNote = view.TraitsNote;
            DossierMet = view.Met;
            DossierBoardMarks = BoardMarks(view.Rank);
            DossierRecord.Clear();
            DossierRecord.Add(new FigureRow { Label = "Battles against us", Value = view.Battles.ToString() });
            DossierRecord.Add(new FigureRow { Label = "His ships we sank", Value = view.HisLosses.ToString() });
            DossierRecord.Add(new FigureRow { Label = "Ours lost in his battles", Value = view.OurLosses.ToString() });
            DossierSources.Clear();
            foreach (var (grade, what) in view.Sources)
                DossierSources.Add(Grades.Evidence(grade, what, ""));
            DossierTraits.Clear();
            foreach (IntelBoard.TraitCard t in view.Traits)
                DossierTraits.Add(new TraitRow
                {
                    Name = t.Name, Kind = t.Kind, Text = t.Text, NameSize = t.Known ? 18 : 30, NameInk = t.Known ? White : IntelInk.Faint, KindInk = t.Known ? IntelInk.Sand : IntelInk.Faint,
                    Back = t.Known ? KnownBack : UnknownBack, EdgeInk = t.Known ? KnownEdge : UnknownEdge, EdgeDashes = t.Known ? null : "4,3",
                    Evidence = t.Evidence.Select(e => Grades.Evidence(e.Grade, e.What, e.When)).ToList(),
                });
            DossierCareer.Clear();
            foreach (var (when, what, grade, note) in view.Career)
                DossierCareer.Add(new CareerRow { When = when, What = what, WhatInk = what == "?" ? IntelInk.Faint : IntelInk.Highlight, Note = note });
        }

        private static readonly Brush KnownBack = new SolidColorBrush(GameTheme.ButtonGrey);
        private static readonly Brush KnownEdge = new SolidColorBrush(GameTheme.LinesGrey);
        private static readonly Brush UnknownBack = new SolidColorBrush(Color.FromArgb(255, 0x26, 0x28, 0x2B));
        private static readonly Brush UnknownEdge = new SolidColorBrush(Color.FromArgb(255, 0x45, 0x48, 0x4E));

        // (The mod's drawn shoulder board, as the service record's for a navy the game has no insignia for (the game ships no Soviet rank art):
        // Core/Sim/TopBarView.BoardMarks, stars by rank: a Captain's stripes, a Rear Admiral one star, a Vice Admiral two, an Admiral three.)
        private static Geometry BoardMarks(string rank)
        {
            int stars = rank == null ? 0 : rank.Contains("Vice") ? 2 : rank.Contains("Rear") || rank.Contains("Commodore") ? 1 : rank.Contains("Admiral") ? 3 : 0;
            return UI.Command.CommanderCardViewModel.Parsed(TopBarView.BoardMarks(stars));
        }
    }
}
