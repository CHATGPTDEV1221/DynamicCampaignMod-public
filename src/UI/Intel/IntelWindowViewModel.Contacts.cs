using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // (Rework O6: CONTACTS) The board of what we know of the enemy at sea: the firm contacts (the builder's class
    // row: symbol, the game's profile picture, name, units, age step, source, track, the nearest group of ours, Show), the datums as cones below
    // them without exact data; the filters (kinds), the sorts (age, distance, kind) and a search. Right: the selected contact as the builder's
    // unit details (its picture large, faded with the contact, its age pill), what identified it, its track, where its track would have it now,
    // its commander if met, the ships identified (their pictures, the game's unit reference), the theatre's chart round it; Show on the map,
    // the commander's dossier, the unit reference.
    public sealed partial class IntelWindowViewModel
    {
        public ObservableCollection<ContactRow> Contacts { get; } = new ObservableCollection<ContactRow>();
        public ObservableCollection<DatumRow> Datums { get; } = new ObservableCollection<DatumRow>();
        public List<IntelChoice> ContactFilters { get; } = new List<IntelChoice>();
        public List<IntelChoice> ContactSorts { get; } = new List<IntelChoice>();
        private string _filter = "all", _sort = "age", _find = "";

        public string Find
        {
            get => _find;
            set
            {
                if (Set(ref _find, value ?? ""))
                    SyncContacts();
            }
        }

        private string _contactsNone, _datumsNone;
        public string ContactsNone { get => _contactsNone; private set { if (Set(ref _contactsNone, value)) OnChanged(nameof(ContactsNoneVisibility)); } }
        public Visibility ContactsNoneVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_contactsNone));
        public string DatumsNone { get => _datumsNone; private set { if (Set(ref _datumsNone, value)) OnChanged(nameof(DatumsNoneVisibility)); } }
        public Visibility DatumsNoneVisibility => IntelInk.Shown(!string.IsNullOrEmpty(_datumsNone));
        private bool _firmShown = true, _datumsShown = true;
        public Visibility FirmVisibility => IntelInk.Shown(_firmShown);
        public Visibility DatumsPanelVisibility => IntelInk.Shown(_datumsShown);

        public string AgeKey => $"position known when last seen · fading with age: fresh < 30 min, stale to 2 h, old to 12 h (aircraft: 5 / 20 / 60 min) · unseen 2 h: unconfirmed";
        public string DatumKey => "no exact position, no identity: a bearing from the sensor and the band it lies in (radar: its horizon to its reach; ESM: bearing only)";

        private void MakeContacts()
        {
            foreach (var (key, name) in new[] { ("all", "All"), ("surface", "Surface"), ("sub", "Submarine"), ("air", "Air"), ("convoy", "Convoy"), ("datums", "Datums") })
                ContactFilters.Add(new IntelChoice { Key = key, Name = name, On = key == _filter, Command = Command($"INTEL filter {name}", () => Filter(key)) });
            foreach (var (key, name) in new[] { ("age", "Age"), ("distance", "Distance"), ("kind", "Kind") })
                ContactSorts.Add(new IntelChoice { Key = key, Name = name, On = key == _sort, Command = Command($"INTEL sort {name}", () => SortBy(key)) });
            ShowContactCommand = Command("INTEL: show the contact", () =>
            {
                if (Line(_selectedContact) is IntelBoard.ContactLine line)
                    ShowOnMap(line.At);
            });
            ContactDossierCommand = Command("INTEL: the contact's commander", () =>
            {
                if (Line(_selectedContact) is IntelBoard.ContactLine line && line.CommanderId != 0)
                    OpenDossier(line.CommanderId);
            });
            ContactReferenceCommand = Command("INTEL: unit reference", () =>
            {
                if (Line(_selectedContact) is IntelBoard.ContactLine line && line.Inis.Count > 0 && !UnitReference.Open(line.Inis[0]))
                    Game.Session.GameAlerts.Raise("The unit reference isn't available for it.");
            });
        }

        private void Filter(string key)
        {
            _filter = key;
            foreach (IntelChoice c in ContactFilters)
                c.On = c.Key == key;
            SyncContacts();
        }

        private void SortBy(string key)
        {
            _sort = key;
            foreach (IntelChoice c in ContactSorts)
                c.On = c.Key == key;
            SyncContacts();
        }

        private IntelBoard.ContactLine Line(string key) => key == null ? null : _contactLines.FirstOrDefault(c => c.Key == key);

        private bool Matches(IntelBoard.ContactLine c)
        {
            bool kind = _filter switch
            {
                "surface" => c.Kind == ContactKind.Surface && !c.Convoy,
                "sub" => c.Kind == ContactKind.Submarine,
                "air" => c.Kind == ContactKind.Air,
                "convoy" => c.Convoy,
                _ => true,
            };
            return kind && (_find.Length == 0 || (c.Name ?? "").IndexOf(_find, StringComparison.OrdinalIgnoreCase) >= 0 || (c.What ?? "").IndexOf(_find, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void SyncContacts()
        {
            // (The filter chips' counts.)
            foreach (IntelChoice c in ContactFilters)
                c.Count = c.Key switch
                {
                    "all" => (_contactLines.Count + _datumLines.Count).ToString(),
                    "surface" => _contactLines.Count(l => l.Kind == ContactKind.Surface && !l.Convoy).ToString(),
                    "sub" => _contactLines.Count(l => l.Kind == ContactKind.Submarine).ToString(),
                    "air" => _contactLines.Count(l => l.Kind == ContactKind.Air).ToString(),
                    "convoy" => _contactLines.Count(l => l.Convoy).ToString(),
                    _ => _datumLines.Count.ToString(),
                };
            _firmShown = _filter != "datums";
            _datumsShown = _filter == "all" || _filter == "datums";
            OnChanged(nameof(FirmVisibility));
            OnChanged(nameof(DatumsPanelVisibility));
            IEnumerable<IntelBoard.ContactLine> shown = _contactLines.Where(Matches);
            shown = _sort == "distance" ? shown.OrderBy(c => c.NearestNm) : _sort == "kind" ? shown.OrderBy(c => c.Kind).ThenBy(c => c.Hours) : shown;
            List<IntelBoard.ContactLine> list = _firmShown ? shown.ToList() : new List<IntelBoard.ContactLine>();
            RowSync.Sync(Contacts, list, r => r.Key, c => c.Key, MakeContact, FillContact);
            RowSync.Sync(Datums, _datumsShown ? _datumLines : new List<IntelBoard.DatumLine>(), r => r.Key, d => d.Key, MakeDatum, FillDatum);
            ContactsNone = !_sim.State.Definition.fogOfWar && _contactLines.Count == 0 ? "No enemy group at sea." : list.Count == 0
                ? (_contactLines.Count == 0 ? "No contact: none of our sensors holds an enemy group." : "No contact matches.") : "";
            DatumsNone = _datumLines.Count == 0 ? "No datum." : "";
            // (A selection gone from the board: the first contact picked instead.)
            if (_selectedContact == null || Line(_selectedContact) == null)
                _selectedContact = list.FirstOrDefault()?.Key;
            foreach (ContactRow row in Contacts)
                row.Selected = row.Key == _selectedContact;
            FillSelected();
        }

        private ContactRow MakeContact(IntelBoard.ContactLine line)
        {
            var row = new ContactRow { Key = line.Key };
            row.SelectCommand = Command("INTEL: select a contact", () => SelectContact(row.Key));
            row.ShowCommand = Command("INTEL: show a contact", () => ShowOnMap(row.At));
            FillContact(row, line);
            return row;
        }

        private static void FillContact(ContactRow row, IntelBoard.ContactLine line)
        {
            row.At = line.At;
            row.Label = line.Label;
            row.Name = line.Name;
            row.What = line.What;
            row.Units = line.Units;
            row.Seen = line.Seen;
            row.SeenBrush = line.InSight ? IntelInk.Highlight : AgeBrushes.For(line.Step);
            row.InSight = line.InSight;
            row.Unconfirmed = line.Unconfirmed;
            row.SourceHead = line.SourceHead;
            row.SourceTail = line.SourceTail;
            row.Track = line.Track;
            row.TrackBrush = line.TrackKnown ? IntelInk.Highlight : IntelInk.Faint;
            row.Nearest = line.Nearest;
            row.NearestGroup = line.NearestGroup ?? "";
            row.Symbol = IntelInk.Symbol(line.Kind, line.Convoy);
            row.Fade = line.Opacity;
            // (Never a picture before it is identified.)
            row.Profile = line.Identified && line.Inis.Count > 0 ? UnitImages.Profile(line.Inis[0]) : null;
        }

        private DatumRow MakeDatum(IntelBoard.DatumLine line)
        {
            var row = new DatumRow { Key = line.Key };
            row.ShowCommand = Command("INTEL: show a datum", () => ShowOnMap(row.At));
            FillDatum(row, line);
            return row;
        }

        private static void FillDatum(DatumRow row, IntelBoard.DatumLine line)
        {
            row.At = line.At;
            row.Label = line.Label;
            row.Name = line.Name;
            row.SensorHead = line.SensorHead;
            row.SensorTail = line.SensorTail;
            row.Bearing = line.Bearing;
            row.Band = line.Band;
            row.Seen = line.Seen;
            row.SeenBrush = AgeBrushes.For(line.Step);
            row.Glyph = line.Cone ? IntelInk.Cone : IntelInk.EsmCone;
            row.Fade = line.Opacity;
        }

        // --- The selected contact --------------------------------------------------------------------------------------------------------

        private string _selectedContact, _shipsFor;

        private void SelectContact(string key)
        {
            _selectedContact = key;
            if (!_chartWanted)
            {
                _chartWanted = true;
                OnChanged(nameof(MiniVisibility));
                OnChanged(nameof(MiniHintVisibility));
            }
            foreach (ContactRow row in Contacts)
                row.Selected = row.Key == key;
            FillSelected();
        }

        public ICommand ShowContactCommand { get; private set; }
        public ICommand ContactDossierCommand { get; private set; }
        public ICommand ContactReferenceCommand { get; private set; }
        public ObservableCollection<ShipRow> SelShips { get; } = new ObservableCollection<ShipRow>();
        public ObservableCollection<ChartMark> MiniMarks { get; } = new ObservableCollection<ChartMark>();
        public ObservableCollection<ChartLine> MiniLines { get; } = new ObservableCollection<ChartLine>();

        private bool _selShown, _canDossier, _canReference;
        private string _selName, _selLabel, _selWhat, _selAge, _selSeenBy, _selTrack, _selWhereNow, _selCommander, _selCommanderNote, _selProfileNote;
        private TextureSource _selProfile, _selFlag;
        private Brush _selAgeBrush;
        private double _selFade = 1;
        private Geometry _selSymbol;
        private ImageBrush _miniBrush;

        public Visibility SelVisibility => IntelInk.Shown(_selShown);
        public Visibility NoSelVisibility => IntelInk.Shown(!_selShown);
        public string SelName { get => _selName; private set => Set(ref _selName, value); }
        public string SelLabel { get => _selLabel; private set => Set(ref _selLabel, value); }
        public string SelWhat { get => _selWhat; private set => Set(ref _selWhat, value); }
        public string SelAge { get => _selAge; private set => Set(ref _selAge, value); }
        public Brush SelAgeBrush { get => _selAgeBrush; private set => Set(ref _selAgeBrush, value); }
        public string SelSeenBy { get => _selSeenBy; private set => Set(ref _selSeenBy, value); }
        public string SelTrack { get => _selTrack; private set => Set(ref _selTrack, value); }
        public string SelWhereNow { get => _selWhereNow; private set => Set(ref _selWhereNow, value); }
        public string SelCommander { get => _selCommander; private set => Set(ref _selCommander, value); }
        public string SelCommanderNote { get => _selCommanderNote; private set => Set(ref _selCommanderNote, value); }
        public string SelProfileNote { get => _selProfileNote; private set => Set(ref _selProfileNote, value); }
        public double SelFade { get => _selFade; private set => Set(ref _selFade, value); }
        public Geometry SelSymbol { get => _selSymbol; private set => Set(ref _selSymbol, value); }
        public TextureSource SelProfile { get => _selProfile; private set { if (Set(ref _selProfile, value)) OnChanged(nameof(SelProfileVisibility)); } }
        public Visibility SelProfileVisibility => IntelInk.Shown(_selProfile != null);
        public TextureSource SelFlag { get => _selFlag; private set { if (Set(ref _selFlag, value)) OnChanged(nameof(SelFlagVisibility)); } }
        public Visibility SelFlagVisibility => IntelInk.Shown(_selFlag != null);
        public bool CanDossier { get => _canDossier; private set => Set(ref _canDossier, value); }
        public bool CanReference { get => _canReference; private set => Set(ref _canReference, value); }
        public ImageBrush MiniBrush { get => _miniBrush; private set => Set(ref _miniBrush, value); }
        public Visibility ShipsNoneVisibility => IntelInk.Shown(SelShips.Count == 0);

        // The little chart's box (the panel's own units) and its share of the theatre's chart.
        public const double MiniWidth = 514, MiniHeight = 200;

        private void FillSelected()
        {
            IntelBoard.ContactLine line = Line(_selectedContact);
            bool shown = line != null;
            if (shown != _selShown)
            {
                _selShown = shown;
                OnChanged(nameof(SelVisibility));
                OnChanged(nameof(NoSelVisibility));
            }
            if (line == null)
                return;
            SelName = line.Name;
            SelLabel = $"selected · contact {line.Label}";
            SelWhat = line.What;
            SelAge = line.InSight ? "in sight" : $"{StepName(line.Step)} · {(int)Math.Round(line.Opacity * 100)} %";
            SelAgeBrush = line.InSight ? IntelInk.Highlight : AgeBrushes.For(line.Step);
            SelSeenBy = string.IsNullOrEmpty(line.SourceTail) ? line.SourceHead : $"{line.SourceHead}, {line.SourceTail}" + (line.Identified ? " · identified" : " · not identified");
            SelTrack = line.Track;
            SelWhereNow = line.ReckonTo is GeoPoint to
                ? $"about {GeoPoint.DistanceNm(line.At, to):0} nm {IntelReports.Compass(GeoPoint.BearingDeg(line.At, to))} of the last fix if it held its course (the arrow on the map)"
                : line.InSight ? "where it is: in sight" : "no track: anywhere within its reach since";
            SelCommander = line.Commander;
            SelCommanderNote = string.IsNullOrEmpty(line.CommanderNote) ? "" : $"· {line.CommanderNote}";
            SelFade = line.Opacity;
            SelSymbol = IntelInk.Symbol(line.Kind, line.Convoy);
            SelProfile = line.Identified && line.Inis.Count > 0 ? UnitImages.Profile(line.Inis[0]) : null;
            SelProfileNote = SelProfile != null ? "profile as identified · the picture fades with the contact" : "not identified: no picture";
            SelFlag = UnitImages.Flag(line.Nation);
            CanDossier = line.CommanderId != 0;
            CanReference = line.Inis.Count > 0 && UnitReference.Available(line.Inis[0]);
            // (The ships, only when the selection or what is identified changed.)
            string ships = line.Key + "|" + string.Join(",", line.Inis) + "|" + line.Unidentified + "|" + _chartWanted;
            if (ships != _shipsFor)
            {
                _shipsFor = ships;
                SelShips.Clear();
                foreach (string ini in line.Inis.Take(8))
                {
                    string unit = ini;
                    bool reference = UnitReference.Available(unit);
                    SelShips.Add(new ShipRow
                    {
                        Profile = UnitImages.Profile(unit), Name = _sim.Catalog?.DisplayName(unit) ?? unit, Line = line.Kind == ContactKind.Air ? "aircraft" : "ship",
                        ReferenceVisibility = IntelInk.Shown(reference),
                        ReferenceCommand = Command("INTEL: unit reference", () => UnitReference.Open(unit)),
                    });
                }
                // (Those counted but not identified: one line, a "?" for its picture.)
                if (line.Unidentified > 0)
                    SelShips.Add(new ShipRow
                    {
                        Name = $"{line.Unidentified} more", Line = "not identified", ReferenceVisibility = Visibility.Collapsed,
                    });
                OnChanged(nameof(ShipsNoneVisibility));
            }
            // A new board can lose a datum or move a friendly ship without
            // moving the selected contact. Refresh all layers of its inset.
            if (_chartWanted || MiniMarks.Count != 0 || MiniLines.Count != 0) FillMini(line);
        }

        private bool _chartWanted;
        public Visibility MiniVisibility => IntelInk.Shown(_chartWanted);
        public Visibility MiniHintVisibility => IntelInk.Shown(!_chartWanted);

        // The theatre's chart cropped round the contact (the map at half size), with its marker (faded by age), its reckoning
        // arrow and the nearest group of ours.
        private void FillMini(IntelBoard.ContactLine line)
        {
            MiniMarks.Clear();
            MiniLines.Clear();
            // ((Performance) The theatre's chart painted only once the player picks a contact, not on the window's first open.)
            if (!_chartWanted)
            {
                MiniBrush = null;
                return;
            }
            TextureSource chart = IntelChart.Of(_sim);
            if (chart == null)
            {
                MiniBrush = null;
                return;
            }
            Core.Data.GeoBounds bounds = _sim.State.Definition.bounds;
            var (cx, cy) = IntelChart.Place(bounds, line.At);
            double w = IntelChart.Width * 0.3, h = w * MiniHeight / MiniWidth;
            double x0 = Math.Max(0, Math.Min(IntelChart.Width - w, cx - w / 2)), y0 = Math.Max(0, Math.Min(IntelChart.Height - h, cy - h / 2));
            double k = MiniWidth / w;
            if (_miniBrush == null || _miniBrush.ImageSource != chart)
                MiniBrush = new ImageBrush(chart) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect((float)x0, (float)y0, (float)w, (float)h) };
            else
                _miniBrush.Viewbox = new Rect((float)x0, (float)y0, (float)w, (float)h);
            MiniMarks.Add(new ChartMark { Left = (cx - x0) * k - 8, Top = (cy - y0) * k - 8, Shape = IntelInk.Symbol(line.Kind, line.Convoy), Ink = IntelInk.Hostile, Text = line.Seen == "in sight" ? line.Name : $"{line.Name} · {line.Seen}", Fade = Math.Max(0.35, line.Opacity) });
            if (line.ReckonTo is GeoPoint to)
            {
                var (tx, ty) = IntelChart.Place(bounds, to);
                MiniLines.Add(new ChartLine
                {
                    Data = Geometry.Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, "M {0:0.#},{1:0.#} L {2:0.#},{3:0.#}", (cx - x0) * k, (cy - y0) * k, (tx - x0) * k, (ty - y0) * k)),
                    Ink = IntelInk.Hostile, Thickness = 1.6, Dashes = "4,3", Fade = 0.8,
                });
            }
            // (The datums' axes crossing the box, dash-dot, their label at the far end: from the sensor along
            // the bearing (no exact place: the axis only).)
            foreach (IntelBoard.DatumLine d in _datumLines)
            {
                var (fx, fy) = IntelChart.Place(bounds, d.From);
                var (ax, ay) = IntelChart.Place(bounds, d.At);
                bool inside(double x, double y) => x >= x0 && x <= x0 + w && y >= y0 && y <= y0 + h;
                if (!inside(fx, fy) && !inside(ax, ay))
                    continue;
                MiniLines.Add(new ChartLine
                {
                    Data = Geometry.Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, "M {0:0.#},{1:0.#} L {2:0.#},{3:0.#}", (fx - x0) * k, (fy - y0) * k, (ax - x0) * k, (ay - y0) * k)),
                    Ink = IntelInk.Hostile, Thickness = 1.2, Dashes = "8,3,2,3", Fade = 0.6,
                });
                MiniMarks.Add(new ChartMark { Left = (ax - x0) * k + 4, Top = (ay - y0) * k - 8, Text = $"{d.Label} · {d.Name} · {d.Seen}", Ink = IntelInk.HostileName, Fade = 0.9 });
            }
            // (The nearest group of ours: our own, known; drawn when it falls in the box.)
            TaskForce nearest = IntelBoard.OurGroups(_sim.State).OrderBy(t => GeoPoint.DistanceNm(t.Position, line.At)).FirstOrDefault();
            if (nearest != null)
            {
                var (ox, oy) = IntelChart.Place(bounds, nearest.Position);
                if (ox >= x0 && ox <= x0 + w && oy >= y0 && oy <= y0 + h)
                    MiniMarks.Add(new ChartMark { Left = (ox - x0) * k - 6, Top = (oy - y0) * k - 6, Shape = Ring, Ink = IntelInk.Friendly, Text = $"{nearest.Name} · {GeoPoint.DistanceNm(nearest.Position, line.At):0} nm" });
            }
        }

        private static readonly Geometry Ring = Geometry.Parse("M 6,1 A 5,5 0 1 1 5.99,1 Z");

        private static string StepName(AgeStep step) => step == AgeStep.Fresh ? "fresh" : step == AgeStep.Stale ? "stale" : "old";

        // From CONTACTS or REPORTS: the ORDER OF BATTLE tab with this commander's dossier.
        private void OpenDossier(int personId)
        {
            _selectedPerson = personId;
            _selectedOrbat = null;
            ChooseTab(3);
            SyncOrbat();
        }
    }
}
