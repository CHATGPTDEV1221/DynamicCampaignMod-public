using System;
using System.Collections.Generic;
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
    // (Rework O6: the INTEL window is one game window with four tabs (CONTACTS / REPORTS / SATELLITES / ORDER OF BATTLE),
    // opened from the left strip's COMMAND > Intelligence, a row's Show centring the map; the full window as drawn)
    // The INTELLIGENCE window's model, bound by IntelWindow.xaml: the header (the eye, the title, the sides, the five figures), the tabs, and per
    // tab its partial file (Contacts, Reports, Satellites, Orbat). Everything shown comes from Core/Intel/IntelBoard, fog-safe.
    // PERFORMANCE (hard rule: no per-frame work): Refresh, called by the window host a few times a second while the window is open,
    // compares the revision counters (Detection.Revision, ReportBook.Revision, SatelliteWatch.Revision), the contacts' next age change and the
    // game time to ten minutes, and returns; only what changed is built again (IntelBoard's lines: the contacts and datums on the sweep's counter,
    // the reports on theirs, the passes on the watch's or the ten minutes), and only the visible tab's rows are synced, in place (Core/Sim/RowSync:
    // a row kept per key, its figures set, nothing made anew under the mouse). Closed, it costs nothing.
    public sealed partial class IntelWindowViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly Action<GeoPoint> _center;
        // (The tracks' numbers (C, D, E, S), handed out afresh each time the window opens (and per track serial: a track
        // lost and picked up again a new number); the report areas' (R) apart, kept.)
        private IntelBoard.Numbers _numbers = new IntelBoard.Numbers();
        private readonly IntelBoard.Numbers _reportNumbers = new IntelBoard.Numbers();

        // (CampaignUI sets them: the window closed; the drawing tools' flyout opened on its INTEL row.)
        internal Action Close;
        internal Action OpenLayers;
        // ((Tutorial lesson 8) What the player did here, for the lesson's ticks (CampaignUI.Lessons: Core/Sim/Lessons.Note): the SATELLITES
        // tab chosen ("intel.satellites"), a base picked on ORDER OF BATTLE ("intel.base:<id>"). Null: nothing noted.
        internal Action<string> Noted;

        internal IntelWindowViewModel(CampaignSim sim, Action<GeoPoint> center)
        {
            _sim = sim;
            _center = center;
            string[] names = { "CONTACTS", "REPORTS", "SATELLITES", "ORDER OF BATTLE" };
            string[] tips =
            {
                "What we know of the enemy at sea: firm contacts by age, the datums as cones",
                "Graded SIGINT and HUMINT reports, newest first, the selected one as its naval message",
                "The coming passes of our satellites and the enemy's, and what the last ones saw",
                "The enemy's fleets, sectors and task forces with the commanders we have met, his bases as last seen, the dossiers",
            };
            for (int i = 0; i < names.Length; i++)
            {
                int tab = i;
                Tabs.Add(new IntelChoice { Name = names[i], Tip = tips[i], On = i == 0, Command = Command($"INTEL tab {names[i]}", () => ChooseTab(tab)) });
            }
            MapLayersCommand = Command("INTEL: map layers", () => OpenLayers?.Invoke());
            MakeContacts();
            MakeReports();
            MakeSatellites();
            MakeOrbat();
        }

        // --- The header and the tabs -----------------------------------------------------------------------------------------------------

        public List<IntelChoice> Tabs { get; } = new List<IntelChoice>();
        private int _tab;
        public Visibility ContactsVisibility => IntelInk.Shown(_tab == 0);
        public Visibility ReportsVisibility => IntelInk.Shown(_tab == 1);
        public Visibility SatellitesVisibility => IntelInk.Shown(_tab == 2);
        public Visibility OrbatVisibility => IntelInk.Shown(_tab == 3);
        public ICommand MapLayersCommand { get; }
        public Geometry Eye => IntelInk.Eye;

        internal void ChooseTab(int tab)
        {
            if (tab == _tab)
                return;
            _tab = tab;
            for (int i = 0; i < Tabs.Count; i++)
                Tabs[i].On = i == tab;
            foreach (string name in new[] { nameof(ContactsVisibility), nameof(ReportsVisibility), nameof(SatellitesVisibility), nameof(OrbatVisibility) })
                OnChanged(name);
            if (tab == 1)
                SeeReports();
            if (tab == 2)
                Noted?.Invoke(Lessons.IntelSatellites);
            // (The tab just shown is synced at once, whatever the counters say.)
            _dirty = true;
            Refresh();
        }

        private string _subtitle, _pictureAt;
        public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
        public string PictureAt { get => _pictureAt; private set => Set(ref _pictureAt, value); }

        // The five figures (the header): contacts, reports today (and unread), our next pass, the enemy's pass (red when over us), dossiers.
        private string _kContacts, _kContactsNote, _kReports, _kReportsNote, _kOurPass, _kOurPassNote, _kEnemyPass, _kEnemyPassNote, _kDossiers, _kDossiersNote;
        private bool _enemyWarn;
        public string ContactsFigure { get => _kContacts; private set => Set(ref _kContacts, value); }
        public string ContactsNote { get => _kContactsNote; private set => Set(ref _kContactsNote, value); }
        public string ReportsFigure { get => _kReports; private set => Set(ref _kReports, value); }
        public string ReportsNote { get => _kReportsNote; private set => Set(ref _kReportsNote, value); }
        public string OurPassFigure { get => _kOurPass; private set => Set(ref _kOurPass, value); }
        public string OurPassNote { get => _kOurPassNote; private set => Set(ref _kOurPassNote, value); }
        public string EnemyPassFigure { get => _kEnemyPass; private set => Set(ref _kEnemyPass, value); }
        public string EnemyPassNote { get => _kEnemyPassNote; private set => Set(ref _kEnemyPassNote, value); }
        public string DossiersFigure { get => _kDossiers; private set => Set(ref _kDossiers, value); }
        public string DossiersNote { get => _kDossiersNote; private set => Set(ref _kDossiersNote, value); }
        public bool EnemyWarn
        {
            get => _enemyWarn;
            private set
            {
                if (Set(ref _enemyWarn, value))
                {
                    OnChanged(nameof(EnemyWarnBack));
                    OnChanged(nameof(EnemyWarnLine));
                    OnChanged(nameof(EnemyWarnInk));
                }
            }
        }
        private static readonly Brush WarnBack = new SolidColorBrush(Color.FromArgb(0x33, 0xC0, 0x4A, 0x3C));
        private static readonly Brush WarnInk = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xB0, 0xA6));
        internal static readonly Brush White = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        public Brush EnemyWarnBack => _enemyWarn ? WarnBack : IntelInk.None;
        public Brush EnemyWarnLine => _enemyWarn ? IntelInk.WarnEdge : IntelInk.None;
        public Brush EnemyWarnInk => _enemyWarn ? WarnInk : White;

        // ((The Options window's way) The view sized to the host, at most 1824 x 900 in the content's units (UI scale 75-150 %):
        // smaller screens and larger scales shrink the columns (star widths, cut text) and scroll each list, never the window; (the
        // least size never past the host: at 900p and 150 % the host is the limit.)
        public const double MostWidth = 1824, MostHeight = 900, LeastWidth = 1100, LeastHeight = 560;
        private double _viewWidth = MostWidth, _viewHeight = MostHeight;
        public double ViewWidth
        {
            get => _viewWidth;
            private set
            {
                if (Set(ref _viewWidth, value))
                    Narrowed();
            }
        }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        // --- Refresh -------------------------------------------------------------------------------------------------------------------------

        private int _detection = -1, _reports = -1, _satellites = -1;
        private long _tenMinutes = -1, _arrowHour = -1;
        private DateTime _nextAge = DateTime.MinValue;
        private bool _dirty = true;
        // (The lines last built: the header's figures read them; the tabs sync from them.)
        private List<IntelBoard.ContactLine> _contactLines = new List<IntelBoard.ContactLine>();
        private List<IntelBoard.DatumLine> _datumLines = new List<IntelBoard.DatumLine>();
        private readonly ViewSignature _sensors = new();
        private List<IntelBoard.ReportLine> _reportLines = new List<IntelBoard.ReportLine>();
        private List<IntelBoard.PassLine> _passLines = new List<IntelBoard.PassLine>();
        private readonly List<Core.State.Contact> _datumScratch = new List<Core.State.Contact>();

        public override void Refresh()
        {
            double hostWidth = Math.Max(600, (WindowService.HostSize().Width - 24) / UiScale.Factor), hostHeight = Math.Max(320, WindowService.ContentMaxHeight());
            ViewWidth = Math.Round(Math.Min(hostWidth, Math.Max(LeastWidth, Math.Min(MostWidth, hostWidth))));
            ViewHeight = Math.Round(Math.Min(hostHeight, Math.Max(LeastHeight, Math.Min(MostHeight, hostHeight))));
            CampaignState state = _sim.State;
            int detection = _sim.IntelRevision, reports = state.IntelReports?.Revision ?? 0, satellites = _sim.Satellites?.Revision ?? 0;
            long tenMinutes = state.Now.Ticks / (TimeSpan.TicksPerMinute * 10);
            _sensors.Begin();
            if (_tab == 0 && !_sim.GuestView && state.Definition.fogOfWar)
                foreach (var datum in state.IntelOf(state.PlayerSideId).Datums.Values)
                    if (datum.DatumSensorId != 0)
                    {
                        var at = ContactMarkers.DatumApex(state, datum);
                        _sensors.Add(datum.DatumSensorId).Add(at.Lat.GetHashCode()).Add(at.Lon.GetHashCode());
                    }
            bool contacts = _sensors.Changed() || detection != _detection || state.Now >= _nextAge;
            // ((Front AI FA7) A land offensive's arrow ages with the hour: the reports read again then, the REPORTS tab shown, and nothing else.)
            long hour = state.Now.Ticks / TimeSpan.TicksPerHour;
            bool reportsChanged = reports != _reports || _tab == 1 && hour != _arrowHour;
            bool passes = satellites != _satellites || tenMinutes != _tenMinutes;
            if (!contacts && !reportsChanged && !passes && !_dirty)
                return;
            _arrowHour = hour;
            bool dirty = _dirty;
            _dirty = false;
            if (contacts || dirty)
            {
                _detection = detection;
                _nextAge = IntelBoard.NextAgeChange(state);
                _numbers.Begin();
                _contactLines = IntelBoard.Contacts(_sim, _numbers);
                _datumLines = IntelBoard.Datums(state, _numbers, _datumScratch);
                _numbers.Done();
            }
            // (The reports read again only on their own counter, their areas numbered apart.)
            if (reportsChanged || dirty)
            {
                _reports = reports;
                _reportNumbers.Begin();
                _reportLines = IntelBoard.Reports(state, _reportNumbers);
                _reportNumbers.Done();
                // (New reports while the REPORTS tab is shown are seen as they come; their markers stay until the tab is left.)
                if (_tab == 1)
                    IntelBoard.MarkRead(state);
            }
            bool watch = satellites != _satellites;
            if (passes || dirty)
            {
                _satellites = satellites;
                _tenMinutes = tenMinutes;
                _passLines = IntelBoard.Passes(_sim);
            }
            Header(state);
            // (Only the visible tab's rows synced; the others when chosen: ChooseTab.)
            switch (_tab)
            {
                case 0:
                    if (contacts || dirty)
                        SyncContacts();
                    break;
                case 1:
                    if (reportsChanged || dirty)
                        SyncReports();
                    break;
                case 2:
                    if (passes || dirty)
                        SyncSatellites(watch || dirty);
                    // ((1.0.1, package 3) The globe painted off the frame: taken once it is done (a flag read until then).)
                    else if (Globe == null && IntelGlobe.Waiting)
                        Globe = IntelGlobe.Of(_sim);
                    break;
                default:
                    // (The order of battle on the sweep's and the reports' counters only.)
                    if (contacts || reportsChanged || dirty)
                        SyncOrbat();
                    break;
            }
        }

        private void Header(CampaignState state)
        {
            IntelBoard.Summary s = IntelBoard.SummaryOf(state, _contactLines, _datumLines, _reportLines, _passLines);
            int unread = IntelBoard.Unread(state);
            ContactsFigure = s.Contacts;
            ContactsNote = s.ContactsNote;
            ReportsFigure = s.Reports;
            ReportsNote = unread > 0 ? $"{unread} unread · {s.ReportsNote}" : s.ReportsNote;
            OurPassFigure = s.OurPass;
            OurPassNote = s.OurPassNote;
            EnemyPassFigure = s.EnemyPass;
            EnemyPassNote = s.EnemyPassNote;
            DossiersFigure = s.Dossiers;
            DossiersNote = s.DossiersNote;
            EnemyWarn = s.EnemyWarn;
            Tabs[0].Count = s.ContactsTab;
            Tabs[1].Count = unread > 0 ? $"{unread} new" : s.ReportsTab;
            Tabs[2].Count = s.SatellitesTab;
            Tabs[3].Count = s.OrbatTab;
            PictureAt = $"picture as of {TimeText.Clock(state.Now)}";
            string ours = Sides(state, true), theirs = Sides(state, false);
            Subtitle = state.Definition.fogOfWar
                ? $"What we know of the enemy, how sure we are, and how old it is · {ours} against {theirs} · fog of war on"
                : $"The fog of war is off: every enemy group is known, as it is · {ours} against {theirs}";
        }

        private string _sidesOurs, _sidesTheirs;

        private string Sides(CampaignState state, bool ours)
        {
            if ((ours ? _sidesOurs : _sidesTheirs) is string known)
                return known;
            var names = state.Definition.sides.Where(s => state.IsPlayerSide(s.id) == ours).SelectMany(s => s.nations.Count > 0 ? s.nations : new List<string> { s.name }).Distinct().ToList();
            string text = names.Count == 0 ? "?" : names.Count <= 3 ? string.Join(" · ", names) : $"{string.Join(" · ", names.Take(3))} and {names.Count - 3} more";
            if (ours)
                _sidesOurs = text;
            else
                _sidesTheirs = text;
            return text;
        }

        // A Show: the map centred there, the window put away (it covers the map; reopened, it is as it was left).
        private void ShowOnMap(GeoPoint at)
        {
            _center(at);
            Close?.Invoke();
        }

        // The window opened again: its rows synced at once, its tracks numbered afresh; the REPORTS tab, if shown, seen.
        internal void Opened()
        {
            _dirty = true;
            _numbers = new IntelBoard.Numbers();
            _detection = -1;
            if (_tab == 1)
                SeeReports();
        }
    }
}
