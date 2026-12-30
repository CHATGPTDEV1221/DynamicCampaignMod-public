using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Report
{
    // An Admiralty order or operation ended, as a paper (0.25: a panel pops up when an Admiralty order is complete,
    // so the player has feedback for completion; a briefing-style paper for every outcome, with Show and Close, the clock
    // paused until it is closed): the heading in the outcome's tone, the paper (Core/Sim/OutcomePaper on BriefingPaper), Show on
    // map (centres the map on the place it was about, the paper left open) and CLOSE, or NEXT while more papers wait (each is read
    // in turn: CampaignUI.ShowOutcome). A paper that can't be laid out says so (its order's message is in the Messages panel).
    // ((Rework Q3.1) On the papers' one window (Report/Paper.xaml, PaperViewModel): done green, failed red, lapsed or withdrawn grey; "n more
    // waiting" beside the heading (an order ending while it is open counted at once), the navy's crest, an order's area pinned beside the
    // text; the footer one line and its (i).)
    public sealed class OutcomeViewModel : PaperViewModel
    {
        private readonly CampaignSim _sim;
        private int _more = -1;

        internal OutcomeViewModel(CampaignSim sim, IPaperPictures pictures, OrderOutcome outcome, Action close, Action<GeoPoint> center) : base(pictures)
        {
            _sim = sim;
            Outcome = outcome;
            Heading = OutcomePaper.Heading(outcome);
            // ((Rework G8) An insertion carried out in part: its heading in the strained amber.)
            Tone = outcome.Part ? "Warn" : outcome.Status == OrderStatus.Completed ? "Good" : outcome.Status == OrderStatus.Failed ? "Bad" : "Ended";
            Briefing paper = null;
            try
            {
                paper = OutcomePaper.Of(sim.State, outcome);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Admiralty outcome paper not written: {e}");
            }
            MakePaper(paper, NavyIdOf(sim.State, outcome.SideId), sim, AreaOf(sim.State, outcome),
                      $"{outcome.Title}: {outcome.Why} (The paper could not be laid out; the message is in the Messages panel, Admiralty.)");
            if (outcome.Where is GeoPoint where)
                ShowCommand = Command("Show the outcome's place", () => center(where));
            ShowTip = "Centre the map on the place it was about";
            Note = sim.GuestView ? "The host controls the clock" : "The clock waits until you close it";
            NoteTip = sim.GuestView ? "Closing this copy does not change the host's result or resume the campaign." :
                "The clock is paused until you close it. Past orders stay in the Admiralty panel, their messages in Messages.";
            MainCommand = Command("Close the outcome paper", close);
            Refresh();
        }

        internal OrderOutcome Outcome { get; }

        // The order it was about, with an area of its own (an operation's: its first phase with one); null else.
        private static AdmiraltyOrder AreaOf(CampaignState state, OrderOutcome outcome)
        {
            if (outcome.Captured != null)
                return null;
            List<AdmiraltyOrder> orders = state.AdmiraltyOrders;
            // ((Rework G7) A landing that opened with a strike: its phases' lines need the paper's width.)
            // ((Rework G10) So is Front support's.)
            if (outcome.OperationId != 0 && (outcome.Template == OperationTemplate.FrontSupport || orders.Any(o => o.OperationId == outcome.OperationId && o.Optional)))
                return null;
            return outcome.OrderId != 0 ? orders.FirstOrDefault(o => o.Id == outcome.OrderId && AdmiraltyList.HasArea(o))
                : outcome.OperationId != 0 ? orders.FirstOrDefault(o => o.OperationId == outcome.OperationId && AdmiraltyList.HasArea(o))
                : null;
        }

        // The papers waiting after this one (counted without making anything: a refresh 4 times a second).
        private int More
        {
            get
            {
                int more = 0;
                List<OrderOutcome> outcomes = _sim.State.Outcomes;
                for (int i = 0; i < outcomes.Count; i++)
                    if (outcomes[i].Id != Outcome.Id && _sim.State.IsPlayerSide(outcomes[i].SideId))
                        more++;
                return more;
            }
        }

        public override void Refresh()
        {
            int more = More;
            if (more == _more)
                return;
            Built("waiting");
            _more = more;
            Waiting = more > 0 ? $"{more} more waiting" : "";
            MainText = more > 0 ? "NEXT" : "CLOSE";
            MainTip = _sim.GuestView ? "Close your copy of this result" : more > 0 ? $"Close this paper and read the next ({more} more)" : "Close the paper; the clock runs again if it ran before";
        }
    }
}
