using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.BottomBar;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Forces
{
    // A line of the formation manager: a task force or flight (its flag, its name, a summary), or one of its ships or aircraft (a small profile,
    // the name with the leader's crown, for an aircraft its type), as the in-battle formation manager shows formations and stations.
    public sealed class ForceNode : Observable
    {
        internal string Key;
        internal Mover Mover;
        // ((Rework Q4.1) What the group's summary and its members were last made from.)
        internal int SummarySignature, MembersSignature;
        internal bool Made;

        private string _name, _summary;
        private ImageSource _flag, _profile;
        private Visibility _leader = Visibility.Collapsed, _summaryVisibility = Visibility.Visible;
        public string Name { get => _name; internal set => Set(ref _name, value); }
        public string Summary { get => _summary; internal set => Set(ref _summary, value); }
        public ImageSource Flag { get => _flag; internal set => Set(ref _flag, value); }
        public ImageSource Profile
        {
            get => _profile;
            internal set
            {
                if (Set(ref _profile, value))
                    OnChanged(nameof(ProfileVisibility));
            }
        }
        public Visibility ProfileVisibility => _profile != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility LeaderVisibility { get => _leader; internal set => Set(ref _leader, value); }
        public Visibility SummaryVisibility { get => _summaryVisibility; internal set => Set(ref _summaryVisibility, value); }
        public ObservableCollection<ForceNode> Members { get; } = new ObservableCollection<ForceNode>();

        // Double-click: select the task force or flight on the map.
        public ICommand SelectCommand { get; internal set; }

        // ((1.0.1 rq-formation) In Career a section's heading row ("YOUR COMMAND · 1", "ALLIED · 4": Name), no group of its
        // own; and the orange ring the map draws round a task force of his command (CommandMarkers' Ringed).)
        internal bool Heading;
        private Visibility _ring = Visibility.Collapsed;
        public Visibility HeadingVisibility => Heading ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RowVisibility => Heading ? Visibility.Collapsed : Visibility.Visible;
        public Visibility RingVisibility { get => _ring; internal set => Set(ref _ring, value); }
    }

    // The player's deployed forces (task forces at sea, flights in the air), in the layout of the in-battle formation manager. Nodes are kept
    // and updated in place, so the tree keeps what the player expanded. ((Rework Q4.1) Refresh is called 4 times a second while it is open: the
    // list of groups, each summary and each group's members are made only when their integer signature moves (rounded as shown, the game minute
    // for an arrival time): nothing made on an idle tick.)
    public sealed class ForcesViewModel : ViewModel
    {
        private readonly CampaignSim _sim;
        private readonly IFleetPictures _pictures;
        private readonly Action<Mover> _select;
        private int _listSignature;
        // A test's counts of what an idle tick did.
        internal int ListBuilds, SummaryBuilds, MemberBuilds;

        public ObservableCollection<ForceNode> Groups { get; } = new ObservableCollection<ForceNode>();

        private Visibility _empty = Visibility.Visible;
        public Visibility EmptyVisibility { get => _empty; private set => Set(ref _empty, value); }

        internal ForcesViewModel(CampaignSim sim, IFleetPictures pictures, Action<Mover> select)
        {
            _sim = sim;
            _pictures = pictures;
            _select = select;
        }

        private bool Deployed(TaskForce taskForce) => taskForce.AtSea && taskForce.Convoy == null && _sim.State.IsPlayerSide(taskForce.SideId);

        // ((1.0.1 rq-formation) In Career with a post (when the map rings his command): his groups first under "YOUR COMMAND · n",
        // the allied AI's under "ALLIED · n", each section in the state's order (task forces, then flights), a section with none left out; each task
        // force of his ringed as on the map. In Theatre Commander every group is his: one list as before, no headings, no rings.)
        private bool Split => Career.On(_sim.State) && _sim.State.Command?.HasPost == true;
        // (A task force of ours, not a convoy: Career.Commands' own test, read straight from the tree as the map's ring does (CommandMarkers): Career.Commands
        // itself makes a closure each call, 4 times a second for each group. A flight by Career.Commands, only as the list is made.)
        private bool His(TaskForce group) => _sim.State.Command is CommandTree tree && tree.NodeOf(group.Id) is CommandNode node && tree.Inside(node);
        private bool His(Flight flight) => Career.Commands(_sim.State, flight);
        private const string OwnHead = "head:own", AlliedHead = "head:allied";
        // The rows under the headings, in the order shown: each group's node and its mover (SyncGroups).
        private readonly List<(ForceNode Node, Mover Mover)> _rows = new List<(ForceNode, Mover)>();

        public override void Refresh()
        {
            CampaignState state = _sim.State;
            bool split = Split;
            // ((1.0.1 rq-formation) Split: his post in the signature, and each task force's side of it (a dictionary lookup and a walk up the
            // tree, nothing made). A flight's side is read only when the list is made again (its carrier's or squadron's command is looked up
            // through lists): a new flight, one gone or a new post brings it up to date.)
            int list = split ? Signature.Mix(19, state.Command.PlayerNodeId) : 17, count = 0;
            foreach (TaskForce taskForce in state.TaskForces)
                if (Deployed(taskForce))
                {
                    list = Signature.Mix(list, split && !His(taskForce) ? ~taskForce.Id : taskForce.Id);
                    count++;
                }
            foreach (Flight flight in state.Flights)
                if (state.IsPlayerSide(flight.SideId))
                {
                    list = Signature.Mix(list, -flight.Id);
                    count++;
                }
            if (list != _listSignature || count != _rows.Count)
            {
                _listSignature = list;
                ListBuilds++;
                SyncGroups(split);
            }

            // The groups in the order SyncGroups put them.
            foreach (var (node, mover) in _rows)
            {
                if (mover is TaskForce taskForce)
                    Update(node, taskForce);
                else if (mover is Flight flight)
                    Update(node, flight);
            }
            EmptyVisibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncGroups(bool split)
        {
            CampaignState state = _sim.State;
            var own = new List<Mover>();
            var allied = new List<Mover>();
            foreach (TaskForce taskForce in state.TaskForces)
                if (Deployed(taskForce))
                    (split && !His(taskForce) ? allied : own).Add(taskForce);
            foreach (Flight flight in state.Flights)
                if (state.IsPlayerSide(flight.SideId))
                    (split && !His(flight) ? allied : own).Add(flight);
            var shown = new List<(string Key, Mover Mover, string Heading)>(own.Count + allied.Count + 2);
            if (split && own.Count > 0)
                shown.Add((OwnHead, null, $"YOUR COMMAND · {own.Count}"));
            foreach (Mover mover in own)
                shown.Add((KeyOf(mover), mover, null));
            if (split && allied.Count > 0)
                shown.Add((AlliedHead, null, $"ALLIED · {allied.Count}"));
            foreach (Mover mover in allied)
                shown.Add((KeyOf(mover), mover, null));
            RowSync.Sync(Groups, shown, node => node.Key, s => s.Key,
                s => s.Mover == null ? new ForceNode { Key = s.Key, Heading = true, Name = s.Heading } : Make(s.Mover), (node, s) =>
                {
                    if (node.Heading)
                    {
                        node.Name = s.Heading;
                        return;
                    }
                    // (Another object under the same id, a load: what was shown of the old one goes.)
                    if (!ReferenceEquals(node.Mover, s.Mover))
                        node.Made = false;
                    node.Mover = s.Mover;
                });
            _rows.Clear();
            foreach (ForceNode node in Groups)
                if (!node.Heading)
                {
                    _rows.Add((node, node.Mover));
                    // (His task forces ringed, as the map rings them; his flights and the allies' none.)
                    node.RingVisibility = split && node.Mover is TaskForce && own.Contains(node.Mover) ? Visibility.Visible : Visibility.Collapsed;
                }
        }

        private static string KeyOf(Mover mover) => (mover is TaskForce ? "tf" : "fl") + mover.Id;

        private ForceNode Make(Mover mover)
        {
            var node = new ForceNode { Key = KeyOf(mover), Mover = mover };
            node.SelectCommand = Command("Select", () => _select(node.Mover));
            return node;
        }

        private void Update(ForceNode node, TaskForce taskForce)
        {
            CampaignState state = _sim.State;
            int hash = Signature.Mix(Signature.Mix(Signature.Mix(0, taskForce.Name), taskForce.Nation), taskForce.Ships.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, state, taskForce.Mission), state.ReliefStations.Count), taskForce.Route);
            if (taskForce.Route.Count > 0)
            {
                hash = Signature.Mix(hash, taskForce.DestinationPortId);
                hash = Signature.Mix(Signature.Mix(hash, (int)Math.Round(Movement.SpeedOf(taskForce))), Movement.HeldByWeather(taskForce));
                // (Its arrival, shown to the minute: it moves as the group does.)
                hash = Signature.Mix(hash, Signature.Minute(state.Now));
            }
            if (!node.Made || hash != node.SummarySignature)
            {
                node.SummarySignature = hash;
                SummaryBuilds++;
                Summarise(node, taskForce);
            }
            int members = 0;
            foreach (Hull ship in taskForce.Ships)
                members = Signature.Mix(Signature.Mix(members, ship.Id), ship.Name);
            if (!node.Made || members != node.MembersSignature)
            {
                node.MembersSignature = members;
                MemberBuilds++;
                Members(node, taskForce);
            }
            node.Made = true;
        }

        private void Summarise(ForceNode node, TaskForce taskForce)
        {
            CampaignState state = _sim.State;
            node.Name = taskForce.Name;
            node.Flag = _pictures.Flag(taskForce.Nation);
            string course;
            if (taskForce.Route.Count == 0)
            {
                course = "holding";
            }
            else
            {
                double[] hours = Movement.HoursToRoutePoints(taskForce, state.Now);
                string to = taskForce.DestinationPortId != null ? state.Base(taskForce.DestinationPortId).name : "waypoint";
                course = $"{Movement.SpeedText(taskForce)} → {to} {TimeText.At(state.Now.AddHours(hours[hours.Length - 1]), state.Now)}";
            }
            string mission = taskForce.Mission != null ? MissionNames.Of(_sim, taskForce) : null;
            node.Summary = $"{taskForce.Ships.Count} ship{(taskForce.Ships.Count == 1 ? "" : "s")} · {(mission != null ? BottomBarViewModel.LowerFirst(mission) + " · " : "")}{course}";
        }

        private void Members(ForceNode node, TaskForce taskForce)
        {
            Fit(node, taskForce.Ships.Count);
            for (int i = 0; i < taskForce.Ships.Count; i++)
            {
                Hull ship = taskForce.Ships[i];
                Fill(node.Members[i], i, ship.Name, null, ship.UnitIni);
            }
        }

        private void Update(ForceNode node, Flight flight)
        {
            int hash = Signature.Mix(Signature.Mix(Signature.Mix(0, flight.Name), flight.Nation), flight.Airframes.Count);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.UnitIni), flight.Returning), flight.LandingBaseId);
            hash = Signature.Mix(Signature.Mix(hash, flight.Rebase?.ToId), flight.Rebase?.AtStopId);
            hash = Signature.Mix(Signature.Mix(Signature.Mix(hash, flight.Route), flight.CarrierHullId), _sim.State, flight.Mission);
            hash = Signature.Mix(Signature.Mix(hash, _sim.State.ReliefStations.Count), (int)Math.Round(100 * flight.FuelNm / flight.MaxFuelNm));
            if (!node.Made || hash != node.SummarySignature)
            {
                node.SummarySignature = hash;
                SummaryBuilds++;
                Summarise(node, flight);
            }
            int members = Signature.Mix(Signature.Mix(Signature.Mix(0, flight.Name), flight.UnitIni), flight.Airframes.Count);
            if (!node.Made || members != node.MembersSignature)
            {
                node.MembersSignature = members;
                MemberBuilds++;
                Members(node, flight);
            }
            node.Made = true;
        }

        private void Summarise(ForceNode node, Flight flight)
        {
            AircraftSpec spec = _sim.Catalog.Aircraft(flight.UnitIni);
            node.Name = flight.Name;
            node.Flag = _pictures.Flag(flight.Nation);
            string doing = flight.Returning ? $"RTB {_sim.Air.DestinationOf(flight)?.Name ?? "base"}"
                : flight.Rebase != null ? $"rebasing {_sim.Rebases.Line(flight)}"
                : flight.Mission != null ? BottomBarViewModel.LowerFirst(MissionNames.Of(_sim, flight))
                : flight.Route.Count > 0 ? "en route" : "on station";
            // (0.24: a carrier's flight names her, its home.)
            string from = flight.CarrierHullId != 0 && _sim.Deck.HullOf(flight.CarrierHullId, out _) is Hull carrier ? $" · from {carrier.Name}" : "";
            node.Summary = $"{flight.Airframes.Count} × {spec.DisplayName} · {doing}{from} · fuel {100 * flight.FuelNm / flight.MaxFuelNm:0} %";
        }

        private void Members(ForceNode node, Flight flight)
        {
            AircraftSpec spec = _sim.Catalog.Aircraft(flight.UnitIni);
            Fit(node, flight.Airframes.Count);
            for (int i = 0; i < flight.Airframes.Count; i++)
                Fill(node.Members[i], i, $"{flight.Name}-{i + 1}", spec.DisplayName, flight.UnitIni);
        }

        private static void Fit(ForceNode node, int count)
        {
            while (node.Members.Count > count)
                node.Members.RemoveAt(node.Members.Count - 1);
            while (node.Members.Count < count)
                node.Members.Add(new ForceNode { SelectCommand = node.SelectCommand });
        }

        // A ship or aircraft of a group; the first leads, as in a formation.
        private void Fill(ForceNode member, int index, string name, string summary, string unitIni)
        {
            member.Name = name;
            member.Summary = summary;
            member.SummaryVisibility = summary == null ? Visibility.Collapsed : Visibility.Visible;
            member.LeaderVisibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
            member.Profile = _pictures.Profile(unitIni);
        }
    }
}
