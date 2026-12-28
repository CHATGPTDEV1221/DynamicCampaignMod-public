using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

internal static class MultiplayerConflictTests
{
    private sealed class Pictures : IAdmiraltyPictures, IFleetPictures, IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public object KindIcon(char kind, bool ours) => null;
    }

    private sealed class Pair
    {
        internal readonly CampaignSim Host = ShipyardViewModelTests.NewSim();
        internal readonly CampaignSim Guest = ShipyardViewModelTests.NewSim();
        private readonly CampaignLink _link;
        private readonly MapClient _seat = new MapClient(() => 0);
        private readonly GuestProjection _projection = new GuestProjection();
        private readonly List<MapRequest> _sent = new List<MapRequest>();
        internal bool Sent => _sent.Count != 0;

        internal Pair()
        {
            GuestProjection.UseDirectCommand(Host);
            GuestProjection.UseDirectCommand(Guest);
            _link = new CampaignLink(Host, () => 0);
            Guest.GuestView = true;
            Guest.RemoteSeat = _seat;
            Guest.SubmitOrder = _sent.Add;
        }

        internal void Sync(string phase = "Map")
        {
            Assert.True(_seat.Receive(_link.Capture(phase, true, 0), true), "received the paused campaign");
            _projection.Apply(Guest, _seat.Frame);
            _seat.Displayed(_seat.Frame);
        }

        internal void Deliver()
        {
            var answer = _link.Handle(_sent.Single(), _seat.Frame.Phase);
            Assert.True(answer.Error == null, "guest action accepted");
            _sent.Clear();
        }
    }

    private static AdmiraltyViewModel SelectCommand(CampaignSim sim, int nodeId)
    {
        var board = new AdmiraltyViewModel(sim, new Pictures(), t => { }, p => { });
        board.Refresh();
        board.CommandTab.Command.Execute(null);
        board.Refresh();
        var box = board.OrgBoxes.Single(b => b.NodeId == nodeId);
        board.OrgClick(box.Place.Left + 30, box.Place.Top + 10);
        board.Refresh();
        return board;
    }

    private static (Action Refresh, IList<PriorityRow> Rows) Open(CampaignSim sim, CommandNode node)
    {
        if (node.Level == CommandLevel.Base)
        {
            var pictures = new Pictures();
            var screen = new BaseScreenViewModel(sim, sim.State.Base(node.BaseId), pictures, pictures,
                t => { }, ini => { }, t => { }, (b, air) => { });
            screen.Refresh();
            screen.ShowCommandTab();
            screen.Refresh();
            return (screen.Refresh, screen.CommandPanel.Priorities);
        }
        var board = SelectCommand(sim, node.Id);
        return (board.Refresh, board.Selected.Priorities);
    }

    // Hold the old row command as a click queued before the other seat's edit was displayed.
    public static void RefreshedPriorityRowsCannotMoveADifferentItemOnEitherSeat()
    {
        foreach (bool atBase in new[] { true, false })
        foreach (bool guestFirst in new[] { true, false })
        {
            var pair = new Pair();
            var tree = pair.Host.State.Command;
            var node = atBase ? tree.NodeOfBase("guam") : tree.Nodes.First(n => n.Level == CommandLevel.Sector);
            pair.Sync();
            var home = Open(pair.Host, node);
            var away = Open(pair.Guest, pair.Guest.State.Command.Node(node.Id));
            var original = home.Rows.Select(r => r.Name).ToArray();
            Assert.True(original.Length >= 2 && original.SequenceEqual(away.Rows.Select(r => r.Name)), "shared priority list");
            var first = guestFirst ? away : home;
            var other = guestFirst ? home : away;
            var stale = other.Rows[0].DownCommand;
            void Check(string[] expected)
            {
                pair.Sync();
                home.Refresh();
                away.Refresh();
                Assert.True(expected.SequenceEqual(home.Rows.Select(r => r.Name)) &&
                    expected.SequenceEqual(away.Rows.Select(r => r.Name)), "same ranked items on both panels");
            }
            first.Rows[0].DownCommand.Execute(null);
            if (guestFirst) pair.Deliver();
            var reordered = original.ToArray();
            (reordered[0], reordered[1]) = (reordered[1], reordered[0]);
            Check(reordered);
            stale.Execute(null);
            Assert.True(!pair.Sent, "a stale guest row cannot submit against the new positions");
            Check(reordered);
            other.Rows[0].DownCommand.Execute(null);
            if (!guestFirst) pair.Deliver();
            Check(original);
        }
    }

    public static void FleetBaseButtonsFollowAChangeOfPortWhilePaused()
    {
        foreach (bool guestFirst in new[] { false, true })
        {
            var pair = new Pair();
            var state = pair.Host.State;
            const string fleet = "7th_fleet_north";
            int id = state.Command.FleetNode(fleet).Id;
            Assert.True(pair.Host.SetFleetBase(fleet, "kure") == null, "first fleet base");
            pair.Sync();
            var host = SelectCommand(pair.Host, id);
            var guest = SelectCommand(pair.Guest, id);
            var first = guestFirst ? guest : host;
            var other = guestFirst ? host : guest;
            var stalePick = other.Selected.FleetBase.Single(p => p.Name == state.Base("yokosuka").name).Command;
            var staleReset = other.Selected.FleetBaseLetCommand;
            void Check(string port)
            {
                pair.Sync();
                foreach (var panel in new[] { host, guest })
                {
                    panel.Refresh();
                    string name = state.Base(port).name;
                    Assert.True(panel.Selected.FleetBase.Single(b => b.On).Name == name &&
                        panel.OrgBoxes.Single(b => b.NodeId == id).Band == name, "selection and chart show the same fleet base");
                }
            }
            first.Selected.FleetBase.Single(p => p.Name == state.Base("sasebo").name).Command.Execute(null);
            if (guestFirst) pair.Deliver();
            Check("sasebo");
            int version = state.FleetBasesVersion;
            stalePick.Execute(null);
            staleReset.Execute(null);
            Assert.True(!pair.Sent && state.FleetBasesVersion == version, "neither stale button changed the port");
            other.Selected.FleetBaseLetCommand.Execute(null);
            if (!guestFirst) pair.Deliver();
            Check("yokosuka");
        }
    }

    public static void AnAdmiraltyAnswerCannotFollowSelectionToTheNextOffer()
    {
        foreach (bool onGuest in new[] { false, true })
        {
            var pair = new Pair();
            var state = pair.Host.State;
            AdmiraltyOrder Offer(string title)
            {
                var order = new AdmiraltyOrder
                {
                    Id = state.NextId(), SideId = state.PlayerSideId, Kind = OrderKind.Barrier,
                    Title = title, Briefing = title, Offered = state.Now, Status = OrderStatus.Offered,
                    OfferLapses = state.Now.AddHours(12), DurationHours = 24,
                    Area = state.Position(state.Base("sasebo")), AreaNm = 40, Required = 12
                };
                state.AdmiraltyOrders.Add(order);
                return order;
            }
            var first = Offer("First patrol");
            var second = Offer("Second patrol");
            pair.Sync();
            var panel = new AdmiraltyViewModel(onGuest ? pair.Guest : pair.Host, new Pictures(), t => { }, p => { });
            panel.Refresh();
            Assert.True(panel.Brief.Title == first.Title, "first patrol shown");
            var accept = panel.Brief.AcceptCommand;
            var decline = panel.Brief.DeclineCommand;
            if (onGuest)
                Assert.True(pair.Host.Admiralty.Decline(first) == null, "host turned down first patrol");
            else
            {
                Assert.True(pair.Guest.Decide(new Decision { Kind = "order", Id = first.Id, On = false }) == null,
                    "guest turned down first patrol");
                pair.Deliver();
            }
            pair.Sync();
            panel.Refresh();
            Assert.True(panel.Brief.Title == second.Title, "selection advanced to the second patrol");
            accept.Execute(null);
            decline.Execute(null);
            Assert.True(!pair.Sent && second.Status == OrderStatus.Offered, "the old buttons cannot answer another offer");
            panel.Brief.AcceptCommand.Execute(null);
            if (onGuest) pair.Deliver();
            pair.Sync();
            Assert.True(first.Status == OrderStatus.Declined && second.Status == OrderStatus.Active &&
                pair.Guest.State.AdmiraltyOrders.Single(o => o.Id == second.Id).Status == OrderStatus.Active,
                "only an answer to the displayed offer takes effect");
        }
    }

    public static void TheHostSeesAGuestExtensionBeforeCallingOffAPausedOperation()
    {
        var host = ShipyardViewModelTests.NewSim();
        var guest = ShipyardViewModelTests.NewSim();
        GuestProjection.UseDirectCommand(host);
        GuestProjection.UseDirectCommand(guest);
        guest.GuestView = true;
        var state = host.State;
        var op = new AdmiraltyOperation
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Name = "Patrol", Template = OperationTemplate.SeaControl,
            Status = OrderStatus.Active, Issued = state.Now, Offered = state.Now
        };
        var phase = new AdmiraltyOrder
        {
            Id = state.NextId(), OperationId = op.Id, SideId = state.PlayerSideId, Phase = 1,
            Kind = OrderKind.Barrier, Title = "Patrol the strait", Status = OrderStatus.Active,
            Issued = state.Now, DurationHours = 24, Deadline = state.Now.AddHours(24),
            Area = state.Position(state.Base("sasebo")), AreaNm = 40, Required = 12
        };
        op.Phases.Add(phase.Id);
        state.Operations.Add(op);
        state.AdmiraltyOrders.Add(phase);
        var link = new CampaignLink(host, () => 0);
        var seat = guest.RemoteSeat = new MapClient(() => 0);
        Assert.True(seat.Receive(link.Capture("Map", true, 0), true), "guest saw original deadline");
        new GuestProjection().Apply(guest, seat.Frame);
        seat.Displayed(seat.Frame);
        MapRequest request = null;
        guest.SubmitOrder = r => request = r;
        var panel = new AdmiraltyViewModel(host, new Pictures(), t => { }, p => { });
        panel.Refresh();
        var oldCancel = panel.Brief.CallOffCommand;
        Assert.True(panel.Brief.MoreTimeEnabled && oldCancel != null, "phase can be extended or called off");
        Assert.True(guest.Decide(new Decision { Kind = "more-time", Id = op.Id }) == null &&
            link.Handle(request, "Map").Error == null && phase.MoreTimeGiven, "guest extended the phase");
        panel.Refresh();
        Assert.True(!panel.Brief.MoreTimeEnabled && panel.Brief.Phases[0].Extra.Contains("h given"),
            "host sees the new deadline without advancing the clock");
        oldCancel.Execute(null);
        Assert.True(op.Status == OrderStatus.Active, "old call-off rejected");
        panel.Brief.CallOffCommand.Execute(null);
        Assert.True(op.Status == OrderStatus.Failed, "reviewed cancellation accepted");
    }

    public static void TheRosterCannotApplyATraitToTheNextVeteran()
    {
        var sim = ShipyardViewModelTests.NewSim();
        GuestProjection.UseDirectCommand(sim);
        var state = sim.State;
        var officers = state.Command.Nodes.Where(n => n.Level == CommandLevel.TaskForce)
            .Select(n => Commanders.PersonOf(state, n)).Where(p => p != null && p.Assigned == null &&
                Commanders.UnderPlayer(state, p)).Take(2).ToArray();
        Assert.True(officers.Length == 2, "two active officers");
        foreach (var person in officers) person.Xp = Commanders.VeteranAt;
        var panel = new AdmiraltyViewModel(sim, new Pictures(), t => { }, p => { });
        panel.Refresh();
        panel.CommandersTab.Command.Execute(null);
        panel.Refresh();
        void Select(int id) => panel.RosterRows.Single(r => r.PersonId == id).SelectCommand.Execute(null);
        Select(officers[0].Id);
        var stale = panel.Person.Assignable.First(r => r.Key == "concealment_expert").Command;
        Select(officers[1].Id);
        var current = panel.Person.Assignable.First(r => r.Key == "concealment_expert").Command;
        stale.Execute(null);
        Assert.True(officers.All(p => p.Assigned == null), "the old control cannot spend another officer's choice");
        current.Execute(null);
        Assert.True(officers[0].Assigned == null && officers[1].Assigned == "concealment_expert", "current selection accepted");
    }

    public static void AnOldPeacePaperCannotAcceptOrDeclineReplacementTerms()
    {
        foreach (bool accept in new[] { false, true })
        {
            var host = ShipyardViewModelTests.NewSim();
            GuestProjection.UseDirectCommand(host);
            var state = host.State;
            WarEnding.TestTalks(state, 40, 25);
            Assert.True(WarEnding.AskTerms(state) == null, "first offer");
            var first = state.WarWill.Offer;
            var paper = new PeaceViewModel(host, new Pictures(), first, () => { });
            WarEnding.FightOn(state);
            Assert.True(WarEnding.AskTerms(state) == null && state.WarWill.Offer.Id != first.Id, "replacement offer");
            var current = state.WarWill.Offer;
            (accept ? paper.MainCommand : paper.SecondCommand).Execute(null);
            Assert.True(!state.Decided && state.WarWill.Offer == current, "an old paper cannot answer today's offer");
            var next = new PeaceViewModel(host, new Pictures(), current, () => { });
            (accept ? next.MainCommand : next.SecondCommand).Execute(null);
            Assert.True(state.Decided == accept && state.WarWill.Offer == null, "current answer works");
        }
    }
}
