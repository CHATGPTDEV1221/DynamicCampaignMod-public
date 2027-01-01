using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Command;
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

    public static void AbsoluteSettingsUseTheValuesShownOnBothSeats()
    {
        foreach (bool atBase in new[] { true, false })
        foreach (bool onGuest in new[] { true, false })
        {
            var pair = new Pair();
            var tree = pair.Host.State.Command;
            var node = atBase ? tree.NodeOfBase("guam") : tree.Nodes.First(n => n.Level == CommandLevel.Sector);
            tree.PlayerSets(node, CommandRules.StanceKey, st => st.Stance = Stance.Hold);
            tree.PlayerSets(node, CommandRules.CallMeKey, st => st.CallMe = CallMe.Important);
            pair.Sync();
            var local = onGuest ? pair.Guest : pair.Host;
            var pictures = new Pictures();
            BaseScreenViewModel screen = null;
            AdmiraltyViewModel board = null;
            if (atBase)
            {
                screen = new BaseScreenViewModel(local, local.State.Base(node.BaseId), pictures, pictures,
                    t => { }, ini => { }, t => { }, (b, air) => { });
                screen.Refresh();
                screen.ShowCommandTab();
                screen.Refresh();
            }
            else board = SelectCommand(local, node.Id);
            System.Windows.Input.ICommand StanceButton() => atBase
                ? screen.CommandPanel.Stances[0].Command : board.Selected.Stance[2].Command;
            var oldStance = StanceButton();
            var oldCall = atBase ? screen.CommandPanel.Calls[2].Command : board.Selected.CallMe[2].Command;
            var release = board?.Selected.StanceLetCommand;
            tree.PlayerSets(node, CommandRules.StanceKey, st => st.Stance = Stance.Defend);
            tree.PlayerSets(node, CommandRules.CallMeKey, st => st.CallMe = CallMe.Every);
            pair.Sync();
            oldStance.Execute(null);
            oldCall.Execute(null);
            release?.Execute(null);
            Assert.True(!pair.Sent && node.Steering.Stance == Stance.Defend && node.Steering.CallMe == CallMe.Every &&
                node.Locked.Contains(CommandRules.StanceKey), "no stale stance, call setting or release");
            screen?.Refresh();
            board?.Refresh();
            StanceButton().Execute(null);
            if (onGuest) pair.Deliver();
            Assert.True(node.Steering.Stance == Stance.Attack, "a freshly displayed choice still works");
        }
    }

    public static void AnInheritedValueHasTheSameSourceEvenWhenItsValueDidNotChange()
    {
        var pair = new Pair();
        var tree = pair.Host.State.Command;
        var sector = tree.Nodes.First(n => n.Level == CommandLevel.Sector && !n.Locked.Contains(CommandRules.StanceKey));
        var fleet = tree.Superior(sector);
        pair.Sync();
        tree.PlayerSets(fleet, CommandRules.StanceKey, st => st.Stance = sector.Steering.Stance);
        pair.Sync();
        var guest = pair.Guest.State.Command;
        var shown = guest.Node(sector.Id);
        Assert.True(shown.Given.Contains(CommandRules.StanceKey) &&
            tree.SteeringOwner(sector, CommandRules.StanceKey) == guest.SteeringOwner(shown, CommandRules.StanceKey),
            "inherited stance tracks the fleet");
        tree.PlayerSets(sector, CommandRules.StanceKey, st => st.Stance = sector.Steering.Stance);
        pair.Sync();
        Assert.True(!guest.Node(sector.Id).Given.Contains(CommandRules.StanceKey), "a lock changes the owner even at equal value");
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

    public static void AnEscortCapPressCannotMoveToAnotherPost()
    {
        foreach (bool away in new[] { false, true })
        {
            var pair = new Pair();
            pair.Sync();
            var sim = away ? pair.Guest : pair.Host;
            var tree = sim.State.Command;
            var sectors = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).Take(2).ToArray();
            var unit = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce);
            var board = SelectCommand(sim, sectors[0].Id);
            var stale = board.Selected.CapUpCommand;
            int old = sectors[0].EscortCap, other = sectors[1].EscortCap;
            var box = board.OrgLayout.BoxOf(sectors[1].Id);
            board.OrgClick(box.X + 30, box.Y + 10);
            board.Refresh();
            stale.Execute(null);
            Assert.True(!pair.Sent && old == sectors[0].EscortCap && other == sectors[1].EscortCap, "no cross-sector cap");
            int sign = other == CommandRules.MostEscortCap ? -1 : 1;
            (sign > 0 ? board.Selected.CapUpCommand : board.Selected.CapDownCommand).Execute(null);
            if (away) pair.Deliver();
            Assert.True(pair.Host.State.Command.Node(sectors[1].Id).EscortCap ==
                Math.Max(0, Math.Min(CommandRules.MostEscortCap, other + sign * CommandRules.EscortCapStep)), "current sector");
            var authority = new CampaignLink(pair.Host, () => 0);
            var seat = new MapClient(() => 0);
            Assert.True(seat.Receive(authority.Capture("Map", true, 0), true), "current seat");
            var request = seat.Request("decision");
            request.Type = GuestProjection.Pack(new Decision { Kind = "escort-cap", Id = unit.Id, Count = 1 });
            Assert.True(authority.Handle(request, "Map").Error != null, "a non-sector cap is refused by the host");
        }
    }

    public static void DraggingRequiresTheDrawnParentAndTheHighlightedDestinationOnBothSeats()
    {
        foreach (bool away in new[] { false, true })
        foreach (string change in new[] { "parent", "geometry", "parent after hover", "different destination", "none" })
        {
            var pair = new Pair();
            var state = pair.Host.State;
            var tree = state.Command;
            var sectors = tree.Nodes.Where(n => n.Level == CommandLevel.Sector).Take(3).ToArray();
            var group = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && Organigram.Draggable(state, n.Id));
            Assert.True(tree.AssignToSector(state, group.MoverId, sectors[0].SectorId) == null, "first sector");
            pair.Sync();
            var panel = SelectCommand(away ? pair.Guest : pair.Host, sectors[0].Id);
            var source = panel.OrgLayout.BoxOf(sectors[0].Id);
            var target = panel.OrgLayout.BoxOf(sectors[1].Id);
            int index = source.Units.IndexOf(group.Id);
            Assert.True(index >= 0, "displayed group");
            if (change == "parent")
            {
                Assert.True(tree.AssignToSector(state, group.MoverId, sectors[2].SectorId) == null, "new assignment");
                pair.Sync();
            }
            int dragged = panel.OrgDragFrom(source.X + 20, source.LineTop(index) + 5);
            if (change == "parent")
            {
                Assert.True(dragged == 0 && !pair.Sent && group.ParentId == sectors[2].Id,
                    "an old displayed line cannot take a new assignment back");
                continue;
            }
            Assert.True(dragged == group.Id, "original drag permitted");
            panel.OrgDragOver(dragged, target.X + 30, target.Y + 8);
            if (change == "geometry") panel.OrgViewWidth(230);
            if (change == "parent after hover")
            {
                Assert.True(tree.AssignToSector(state, group.MoverId, sectors[2].SectorId) == null, "reassigned while held");
                pair.Sync();
            }
            if (change == "different destination") target = panel.OrgLayout.BoxOf(sectors[2].Id);
            panel.OrgDragOver(0, 0, 0);
            panel.OrgDrop(group.Id, target.X + 30, target.Y + 8);
            if (change != "none")
                Assert.True(!pair.Sent && group.ParentId == sectors[change == "parent after hover" ? 2 : 0].Id,
                    "an unreviewed origin or destination cannot change the assignment");
            else
            {
                if (away) pair.Deliver();
                Assert.True(group.ParentId == sectors[1].Id, "intended assignment");
            }
        }
    }

    public static void CommanderReliefCannotTransferToAnUnseenAppointment()
    {
        foreach (bool away in new[] { false, true })
        foreach (string surface in new[] { "base", "command", "roster" })
        {
            var pair = new Pair();
            var state = pair.Host.State;
            var node = surface == "base" ? state.Command.NodeOfBase("guam") :
                state.Command.Nodes.First(n => n.Level == CommandLevel.Sector && Commanders.PersonOf(state, n) != null);
            var current = Commanders.PersonOf(state, node);
            Assert.True(current != null, "an occupied post");
            pair.Sync();
            var sim = away ? pair.Guest : pair.Host;
            var pictures = new Pictures();
            Action refresh, click;
            Func<string> label;
            if (surface == "base")
            {
                var screen = new BaseScreenViewModel(sim, sim.State.Base(node.BaseId), pictures, pictures, t => { },
                    _ => { }, t => { }, (b, air) => { });
                screen.Refresh();
                screen.ShowCommandTab();
                var panel = screen.CommandPanel;
                refresh = panel.Refresh;
                click = () => panel.RelieveCommand.Execute(null);
                label = () => panel.RelieveText;
            }
            else
            {
                var panel = SelectCommand(sim, node.Id);
                refresh = panel.Refresh;
                if (surface == "roster")
                {
                    panel.CommandersTab.Command.Execute(null);
                    panel.Refresh();
                    panel.RosterRows.Single(r => r.PersonId == current.Id).SelectCommand.Execute(null);
                    click = () => panel.Person.RelieveCommand.Execute(null);
                    label = () => panel.Person.RelieveText;
                }
                else
                {
                    click = () => panel.Selected.RelieveCommand.Execute(null);
                    label = () => panel.Selected.RelieveText;
                }
            }
            refresh();
            string initial = label();
            click();
            Assert.True(initial != label(), "first confirmation");
            current.Since = current.Since.AddMinutes(3);
            pair.Sync();
            click();
            Assert.True(!pair.Sent && label() == initial && node.PersonId == current.Id, "a later term retires the first click");
            refresh();
            if (surface != "roster")
            {
                Assert.True(Commanders.Relieve(state, node) == null, "other seat releases the incumbent");
                var replacement = state.Command.Staff.ReplacementFor(node.Id).Candidates.First(id => id != current.Id);
                Assert.True(Commanders.Pick(state, node, replacement) == null, "replacement appointed");
                pair.Sync();
                click();
                click();
                Assert.True(!pair.Sent && node.PersonId == replacement && label() == initial,
                    surface + " two old presses cannot arm or dismiss the replacement");
                refresh();
            }
            click();
            Assert.True(!pair.Sent && node.PersonId != 0 && initial != label(), surface + " the new appointment requires its own confirmation");
            click();
            if (away) pair.Deliver();
            Assert.True(Commanders.PersonOf(state, node) == null, surface + " current appointment can be relieved");
        }
    }

    public static void ALateTraitRefusalReachesTheOriginalCommandCard()
    {
        var pair = new SharedMapFixture(ShipyardViewModelTests.NewSim(), ShipyardViewModelTests.NewSim());
        var s = pair.Host.State;
        var node = s.Command.Nodes.First(n => n.Level == CommandLevel.TaskForce &&
            Commanders.PersonOf(s, n) is CommanderPerson p && p.Assigned == null && Commanders.UnderPlayer(s, p));
        var old = Commanders.PersonOf(s, node);
        old.Xp = Commanders.VeteranAt;
        pair.Sync();
        var card = new CommanderCardViewModel(pair.Guest, () => pair.Guest.State.Command.Node(node.Id));
        card.Refresh();
        var options = card.Assignable.Take(2).ToArray();
        options[0].Command.Execute(null);
        Assert.True(Commanders.AssignTrait(s, old, options[1].Key) == null, "the host chose another trait");
        pair.Receive(refused: true);
        pair.Sync(presented: card.Refresh);
        Assert.True(old.Assigned == options[1].Key && pair.Seat.Pending.Feedback.Issues == 1 &&
            card.Message.Contains("Trait") && card.Message.Contains(DecisionGuard.Conflict), "review the conflicting choice at its source");
    }

    public static void DetailsCannotAssignThePreviousOfficersTraitToAReplacement()
    {
        foreach (bool onGuest in new[] { true, false })
        foreach (bool showVacancy in new[] { true, false })
        {
            var pair = new Pair();
            var state = pair.Host.State;
            var node = state.Command.Nodes.First(n => n.Level == CommandLevel.TaskForce &&
                Commanders.PersonOf(state, n) is CommanderPerson p && p.Assigned == null && Commanders.UnderPlayer(state, p));
            var old = Commanders.PersonOf(state, node);
            old.Xp = Commanders.VeteranAt;
            pair.Sync();
            var local = onGuest ? pair.Guest : pair.Host;
            var panel = new CommanderCardViewModel(local, () => local.State.Command.Node(node.Id));
            panel.Refresh();
            var original = panel.Assignable.ToDictionary(t => t.Key, t => t.Command);
            Assert.True(Commanders.Relieve(state, node) == null, "relieved");
            if (showVacancy) { pair.Sync(); panel.Refresh(); }
            var offered = state.Command.Staff.ReplacementFor(node.Id);
            int id = offered.Candidates.First(n => n != old.Id);
            Assert.True(Commanders.Pick(state, node, id) == null, "replacement chose the same post");
            var next = Commanders.PersonOf(state, node);
            next.Xp = Commanders.VeteranAt;
            pair.Sync();
            panel.Refresh();
            var current = panel.Assignable.First(t => original.ContainsKey(t.Key));
            original[current.Key].Execute(null);
            Assert.True(!pair.Sent && old.Assigned == null && next.Assigned == null, "old button cannot spend a new choice");
            current.Command.Execute(null);
            if (onGuest) pair.Deliver();
            Assert.True(next.Assigned == current.Key && old.Assigned == null, "new button acts on the replacement");
        }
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

    public static void MessagesFollowTheSelectedSequenceAcrossAppendsQuietingAndRepair()
    {
        var pair = new SharedMapFixture(TestWorld.NewSim(), TestWorld.NewSim());
        var state = pair.Host.State;
        var side = state.PlayerSideId;
        state.Feed.Clear();
        var first = state.Tell(side, "Repeat", where: new DynamicCampaignMod.Core.Geo.GeoPoint(32, 132));
        state.Tell(side, "Repeat", where: new DynamicCampaignMod.Core.Geo.GeoPoint(32, 132));
        pair.Sync();
        SideMessage shown = null;
        var panel = new MessagesViewModel(pair.Guest, m => shown = m, () => { });
        panel.Refresh();
        var older = panel.Days.SelectMany(d => d.Rows).Last();
        older.SelectCommand.Execute(null);
        panel.Refresh();
        long sequence = older.Message.SharedSequence;
        state.Tell(side, "New", level: MessageLevel.Alert);
        pair.Sync();
        panel.Refresh();
        Assert.True(older.Selected && !older.Unread && panel.Days.SelectMany(d => d.Rows).Contains(older),
            "two identical messages do not share selection");
        state.Quiet(first);
        pair.Sync();
        panel.Refresh();
        panel.PaperShowCommand.Execute(null);
        Assert.True(shown?.SharedSequence == sequence && shown.Level == MessageLevel.Routine,
            "quieting a notice keeps the same selected message");
        pair.Repair();
        panel.Refresh();
        Assert.True(panel.Days.SelectMany(d => d.Rows).Single(r => r.Selected).Message.SharedSequence == sequence,
            "a repair preserves the reader's place");
        var retiring = panel.Days.SelectMany(d => d.Rows).Single(r => r.Selected);
        shown = null;
        for (int i = 0; i < CampaignState.FeedSize; ++i) state.Tell(side, "Routine", level: MessageLevel.Routine);
        pair.Sync();
        panel.Refresh();
        Assert.True(panel.Days.SelectMany(d => d.Rows).All(r => r.Message.SharedSequence != sequence),
            "no reference survives removal from the bounded feed");
        var active = panel.Days.SelectMany(d => d.Rows).FirstOrDefault(r => r.Selected);
        retiring.SelectCommand.Execute(null);
        retiring.ShowCommand.Execute(null);
        panel.Refresh();
        Assert.True(shown == null && active == panel.Days.SelectMany(d => d.Rows).FirstOrDefault(r => r.Selected),
            "retired controls cannot select another report or change the map position");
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
