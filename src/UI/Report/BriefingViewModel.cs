using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Strategy;

namespace DynamicCampaignMod.UI.Report
{
    // An Admiralty order or operation as a briefing (0.17: paper on the left, the live map on the right): the paper
    // (Core/Sim/OrderBriefing on BriefingPaper), then Show (the map centred on its area again), Later (it waits in the
    // Admiralty panel, a reminder before it lapses), Decline and ACCEPT while offered; Close once answered. The map to the
    // right shows its area (UI/Map/AdmiraltyLayer). Its answer's buttons follow the order as it stands (0.22: they stayed as
    // they were when the window opened, "Later" after the offer had lapsed or been answered from the panel).
    // ((Rework Q3.1) On the papers' one window (Report/Paper.xaml, PaperViewModel): the kind in its tone (an operation sand, a defensive
    // order ours, an offensive one red), the navy's crest, the area of the order (an operation's phase under way, else its first) pinned
    // beside the text.)
    public sealed class BriefingViewModel : PaperViewModel
    {
        private readonly CampaignSim _sim;
        private readonly AdmiraltyOrder _order;
        private readonly AdmiraltyOperation _operation;
        private readonly Action _close;
        private readonly Action<TaskForce> _showTaskForce;
        private readonly Action<GeoPoint> _center;
        private OrderStatus _status;

        internal BriefingViewModel(CampaignSim sim, IPaperPictures pictures, AdmiraltyOrder order, AdmiraltyOperation operation, Action close,
                                   Action<TaskForce> showTaskForce, Action<GeoPoint> center) : base(pictures)
        {
            _sim = sim;
            _order = order;
            _operation = operation;
            WasOffer = Status == OrderStatus.Offered;
            _close = close;
            _showTaskForce = showTaskForce;
            _center = center;
            WritePaper(sim, order, operation);
            Answered();
        }

        private void WritePaper(CampaignSim sim, AdmiraltyOrder order, AdmiraltyOperation operation)
        {
            string side = operation?.SideId ?? order?.SideId;
            // ((Rework G10) Front support on offer is about its front, its air support phase's.)
            AdmiraltyOrder focus = operation != null
                ? sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Status == OrderStatus.Active) ?? (operation.Template == OperationTemplate.FrontSupport ? sim.Admiralty.PhasesOf(operation).LastOrDefault() : sim.Admiralty.PhasesOf(operation).FirstOrDefault())
                : order;
            Briefing briefing = null;
            try
            {
                briefing = operation != null ? OrderBriefing.Of(sim, operation) : OrderBriefing.Of(sim, order);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Admiralty briefing not written: {e}");
            }
            MakePaper(briefing, NavyIdOf(sim.State, side), sim, focus,
                      $"{(operation != null ? $"Operation {operation.Name}" : order?.Title)}: the briefing could not be laid out (the Admiralty panel has the order).");
        }

        internal AdmiraltyOrder OrderShown => _order;
        internal bool WasOffer { get; }
        internal AdmiraltyOperation OperationShown => _operation;

        private bool Shared => _sim.GuestView || Core.Multiplayer.SharedRecovery.OwnsCampaign(_sim);

        private OrderStatus Status
        {
            get
            {
                if (!_sim.GuestView) return _operation?.Status ?? _order.Status;
                // A projection replaces these objects even when the paper remains open.
                if (_operation != null)
                    return _sim.State.Operations.FirstOrDefault(o => o.Id == _operation.Id)?.Status ?? OrderStatus.Cancelled;
                return _sim.State.AdmiraltyOrders.FirstOrDefault(o => o.Id == _order.Id)?.Status ?? OrderStatus.Cancelled;
            }
        }

        private System.Windows.Input.ICommand Answer(System.Windows.Input.ICommand command) =>
            !Shared || command == null ? command : Command("Answer the displayed offer", () =>
            {
                if (Status != OrderStatus.Offered) { Refresh(); return; }
                command.Execute(null);
            });

        // The order's state changed (answered, lapsed, done): its buttons as they are now.
        public override void Refresh()
        {
            if (Status == _status)
                return;
            Answered();
        }

        private void Acknowledge(string description)
        {
            SecondCommand = ThirdCommand = null;
            SecondText = ThirdText = "";
            MainText = "ACKNOWLEDGE";
            MainTip = "Close this briefing. There is no decision to make.";
            Note = description;
            NoteTip = MainTip;
            MainCommand = Command("Acknowledge shared decision", _close);
        }

        private void Answered()
        {
            Built("buttons");
            var status = Status;
            bool offered = status == OrderStatus.Offered;
            var order = _order;
            var operation = _operation;
            if (Shared && !offered)
            {
                if (operation != null) operation = _sim.State.Operations.FirstOrDefault(o => o.Id == _operation.Id);
                else order = _sim.State.AdmiraltyOrders.FirstOrDefault(o => o.Id == _order.Id);
                if (operation?.WithdrawnWithBoard == true || order == null &&
                    (operation == null || !_sim.Admiralty.PhasesOf(operation).Any()))
                {
                    string description = operation?.WithdrawnWithBoard == true
                        ? "Another operation was selected. This offer was withdrawn."
                        : "This offer is no longer on the Admiralty board.";
                    NoticeOnly(description);
                    ShowCommand = null;
                    Acknowledge(description);
                    _status = status;
                    return;
                }
                if (WasOffer) WritePaper(_sim, order, operation);
            }
            AdmiraltyRow row = AdmiraltyViewModel.Row(_sim, order, operation, _showTaskForce, _center, null, _close);
            _status = status;
            Heading = _order?.Kind == OrderKind.Rescue ? "RESCUE" : row.Kind;
            Tone = _operation != null ? "Sand" : Admiralty.CategoryOf(_order.Kind) == OrderCategory.Defensive ? "Ours" : "Bad";
            ShowCommand = row.ShowCommand;
            ShowTip = "Centre the map on the order's area";
            if (Shared && !offered)
            {
                Acknowledge(_status == OrderStatus.Active ? "Accepted · Under way" : _status.ToString());
                return;
            }
            // ((Rework G4) A Captain's order, issued under way (Admiralty.MayRefuse): Show on map
            // and ACKNOWLEDGE only.)
            if (_operation == null && _status == OrderStatus.Active && Career.PlayerNode(_sim.State) is CommandNode post && !Admiralty.MayRefuse(post))
            {
                SecondCommand = null;
                ThirdCommand = null;
                MainText = "ACKNOWLEDGE";
                MainTip = "Acknowledge the order: it is under way, yours to carry out";
                MainCommand = Command("Acknowledge an order", () =>
                {
                    _order.Seen = true;
                    _close();
                });
                return;
            }
            SecondCommand = Command("Close briefing", _close);
            // Later while offered (it waits in the panel); Close once answered.
            SecondText = offered ? "Later" : "Close";
            SecondTip = offered ? "Answer from the Admiralty panel before the offer lapses (a reminder comes 2 hours before)" : "Close the briefing";
            ThirdText = "Decline";
            // ((Rework G4) In Career a refusal's cost: an order's 2, a counter's 5, a board's 5 only once none of it is taken.)
            ThirdTip = !Career.On(_sim.State) || _order != null && Admiralty.StandsApart(_order) ? "Turn it down, at no cost"
                : _operation == null ? $"Turn it down: {Admiralty.OrderRefusedPoints} promotion points"
                : _operation.Template == OperationTemplate.CounterLanding ? $"Turn it down: {Admiralty.OperationRefusedPoints} promotion points"
                : $"Turn it down: {Admiralty.OperationRefusedPoints} promotion points if none of the operations offered is taken";
            ThirdCommand = Answer(row.DeclineCommand);
            MainText = "ACCEPT";
            MainTip = "Accept it: the order is yours to carry out";
            MainCommand = Answer(row.AcceptCommand);
        }
    }
}
