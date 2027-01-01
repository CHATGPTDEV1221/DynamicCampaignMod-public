using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Formation
{
    // A ship of the formation list: the game's profile, its station (bearing and range from the leader), Lead.
    public sealed class StationRow : FleetPictureRow
    {
        public string Station { get; internal set; }
        public Visibility LeadVisibility { get; internal set; }
        public ICommand LeadCommand { get; internal set; }
    }

    // The formation editor, after the task force mode's: the leader in the middle, its course up, range rings;
    // each escort a symbol on its station, dragged to a new one (FormationPlot draws and drags). Stations are the
    // task force's and are used in every battle it fights in formation. Scale, Default screen, and each
    // ship's Lead (it becomes the leader, the others keeping their places).
    // ((Rework Q4.2) Refresh runs 4 times a second: integer signatures of the ships and their stations, nothing allocated, the rows and the plot
    // made again only when they move. The panel's size is its design size, less what the host lacks.)
    public sealed class FormationViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly Func<CampaignLink> _hostLink;
        private readonly IFleetPictures _pictures;
        private readonly Func<(double Width, double Height)> _room;
        // What the rows and the title were last made from, and the plot.
        private int _signature, _ships, _stations;
        private bool _made;
        // A test's count of the rows made again.
        internal int Builds;

        internal FormationViewModel(CampaignSim sim, TaskForce taskForce, IFleetPictures pictures,
            Func<(double Width, double Height)> room, Func<CampaignLink> hostLink = null)
        {
            _sim = sim;
            _hostLink = hostLink;
            _pictures = pictures;
            _room = room;
            TaskForce = taskForce;
            Fit();
            ResetCommand = ResetFor(DrawnFormation());
            _scale = ScaleOptions.FirstOrDefault(s => s >= Farthest() * 1.1) is double fit && fit > 0 ? fit : ScaleOptions.Last();
            foreach (double scale in ScaleOptions)
            {
                double choice = scale;
                Scales.Add(new SwitchChoice($"{choice:0} nm", Command("Scale", () => Scale = choice), "Range of the outer ring, nm", choice == _scale));
            }
            _ships = ShipIds();
            _stations = StationsOf();
            _title = TitleOf();
        }

        internal TaskForce TaskForce { get; }
        private static void ShowRefusal(string error)
        {
            if (error != null) Game.Session.GameAlerts.Raise(error);
        }

        internal event Action Redraw;

        // The window's design size, 840 x 620, less the window's strip (26).
        internal const double MostWidth = 840, MostHeight = 594;

        private double _viewWidth, _viewHeight;
        public double ViewWidth { get => _viewWidth; private set => Set(ref _viewWidth, value); }
        public double ViewHeight { get => _viewHeight; private set => Set(ref _viewHeight, value); }

        private void Fit()
        {
            var (width, height) = _room();
            ViewWidth = Math.Min(MostWidth, width);
            ViewHeight = Math.Min(MostHeight, height);
        }

        // The window's title (CampaignUI follows it: a group renamed in its panel).
        private string _title;
        public string Title => _title;
        private string TitleOf() => $"Escort stations · {TaskForce.Name}";

        public ICommand ResetCommand { get; private set; }

        private ICommand ResetFor(string shown) => Command("Default screen", () =>
        {
            if (!FormationCurrent(shown)) return;
            if (_sim.GuestView) { ShowRefusal(_sim.Forward("reset-formation", TaskForce.Id)); return; }
            _sim.Orders.ResetFormation(TaskForce);
            Changed();
        });

        private bool FormationCurrent(string shown)
        {
            if (shown == null || _sim.State.TaskForces.Contains(TaskForce) && FormationEdit.Stamp(TaskForce) == shown)
                return true;
            Changed();
            ShowRefusal("Formation changed. Review the current leader and escort stations.");
            return false;
        }
        // ((Rework Q4.2) 3, 6 and 12, and 30, the farthest a station can be (Formations.MaxNm); three rings a scale, each a round range.)
        public List<double> ScaleOptions { get; } = new List<double> { 3, 6, 12, Formations.MaxNm };
        public List<SwitchChoice> Scales { get; } = new List<SwitchChoice>();

        private double _scale;
        public double Scale
        {
            get => _scale;
            set
            {
                if (!Set(ref _scale, value))
                    return;
                for (int i = 0; i < Scales.Count; i++)
                    Scales[i].On = ScaleOptions[i] == value;
                Redraw?.Invoke();
            }
        }

        public ObservableCollection<StationRow> Ships { get; } = new ObservableCollection<StationRow>();

        internal string DrawnFormation() => _sim.GuestView || SharedRecovery.OwnsCampaign(_sim)
            ? FormationEdit.Stamp(TaskForce) : null;

        internal FormationEdit BeginDrag(Hull ship, string drawn) => drawn == null ? null :
            new FormationEdit(_sim, TaskForce, ship.Id, drawn, _hostLink?.Invoke());

        internal void SetStation(Hull ship, Station station, FormationEdit drag = null)
        {
            if (drag != null && !drag.Current(_sim, TaskForce, ship.Id, _hostLink?.Invoke()))
            {
                Changed();
                ShowRefusal("Formation changed. Check the current positions and drag again.");
                return;
            }
            if (_sim.GuestView)
            {
                string error = _sim.Forward("station", TaskForce.Id, index: ship.Id, station: station);
                // The dragged symbol is a preview. The confirmed station
                // remains visible until an accepted change reaches this seat.
                Changed();
                if (error != null) ShowRefusal(error);
                return;
            }
            _sim.Orders.SetStation(TaskForce, ship, station);
            Changed();
        }

        internal void Changed()
        {
            _made = false;
            if (!Update())
                Redraw?.Invoke();
        }

        public override void Refresh()
        {
            Fit();
            Update();
        }

        // The list as the group is now; (0.25, audit F44) the plot drawn again too when its ships have changed (ships merged in, one
        // sunk by a strike, a new leader), or ((Rework Q4.2) a station moved from elsewhere. True when it was.
        private bool Update()
        {
            int ships = ShipIds(), stations = StationsOf();
            bool redraw = ships != _ships || stations != _stations;
            _ships = ships;
            _stations = stations;
            if (redraw)
                Redraw?.Invoke();
            int signature = Signature.Mix(Signature.Mix(ships, stations), TaskForce.Name);
            if (signature == _signature && _made)
                return redraw;
            _signature = signature;
            _made = true;
            Builds++;
            _title = TitleOf();
            OnChanged(nameof(Title));
            BuildRows();
            return redraw;
        }

        private void BuildRows()
        {
            // Both actions affect every station. Bind them to the formation on
            // the screen, even if the next map arrives before the next redraw.
            string shown = DrawnFormation();
            if (shown != null)
            {
                ResetCommand = ResetFor(shown);
                OnChanged(nameof(ResetCommand));
            }
            Ships.Clear();
            for (int i = 0; i < TaskForce.Ships.Count; i++)
            {
                Hull ship = TaskForce.Ships[i];
                string abbreviation = _pictures.TypeOf(ship.UnitIni).Abbreviation;
                Ships.Add(new StationRow
                {
                    Name = ship.Name,
                    Profile = _pictures.Profile(ship.UnitIni),
                    Placeholder = string.IsNullOrEmpty(abbreviation) ? "?" : abbreviation,
                    Station = i == 0 ? "leader" : Describe(Formations.StationOf(TaskForce, i)),
                    LeadVisibility = i == 0 ? Visibility.Collapsed : Visibility.Visible,
                    LeadCommand = Command("Lead", () =>
                    {
                        if (!FormationCurrent(shown)) return;
                        if (_sim.GuestView) { ShowRefusal(_sim.Forward("lead", TaskForce.Id, index: ship.Id)); return; }
                        _sim.Orders.SetLeader(TaskForce, ship);
                        Changed();
                    }),
                });
            }
        }

        // "2.0 nm ahead", "3.5 nm, 040° relative"
        internal static string Describe(Station station)
        {
            double range = Math.Sqrt(station.Right * station.Right + station.Ahead * station.Ahead);
            double bearing = Math.Round((Math.Atan2(station.Right, station.Ahead) * 180 / Math.PI + 360) % 360) % 360;
            return range < 0.05 ? "on the leader" : bearing == 0 ? $"{range:0.0} nm ahead" : $"{range:0.0} nm, {bearing:000}° relative";
        }

        // The ships, in order, with their names (the plot's labels).
        private int ShipIds()
        {
            int hash = 17;
            foreach (Hull ship in TaskForce.Ships)
                hash = Signature.Mix(Signature.Mix(hash, ship.Id), ship.Name);
            return hash;
        }

        private int StationsOf()
        {
            int hash = 19;
            for (int i = 1; i < TaskForce.Ships.Count; i++)
            {
                Station station = Formations.StationOf(TaskForce, i);
                hash = Signature.Mix(Signature.Mix(hash, station.Right, 100), station.Ahead, 100);
            }
            return hash;
        }

        private double Farthest() => Enumerable.Range(1, Math.Max(0, TaskForce.Ships.Count - 1))
            .Select(i => Formations.StationOf(TaskForce, i)).Select(s => Math.Sqrt(s.Right * s.Right + s.Ahead * s.Ahead)).DefaultIfEmpty(0).Max();
    }
}
