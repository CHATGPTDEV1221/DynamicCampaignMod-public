using System;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.UI.Report
{
    // (Rework D2) A peace offer as a paper, docked on the left as an Admiralty briefing (CampaignUI.ShowPeace): the heading, the paper
    // (Core/Sim/WarPapers.Offer on BriefingPaper), Fight on (WarEnding.FightOn) and the offer's own answer (WarEnding.Accept: our terms
    // offered, the enemy's accepted, an armistice accepted; weighed against the situation now, and refused, said in the messages, if it
    // has changed). Either answer closes it.
    // ((Rework Q3.1) On the papers' one window (Report/Paper.xaml, PaperViewModel): our terms green, the enemy's red, an armistice amber; the
    // navy's crest; the footer one line and its (i).)
    public sealed class PeaceViewModel : PaperViewModel
    {
        internal PeaceViewModel(CampaignSim sim, IPaperPictures pictures, PeaceOffer offer, Action close) : base(pictures)
        {
            Built("buttons");
            Offer = offer;
            Heading = WarPapers.Heading(offer);
            Tone = offer.Kind == PeaceKind.OurTerms ? "Good" : offer.Kind == PeaceKind.TheirTerms ? "Bad" : "Warn";
            Briefing paper = null;
            try
            {
                paper = WarPapers.Offer(sim.State, offer);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Peace offer paper not written: {e}");
            }
            MakePaper(paper, NavyIdOf(sim.State, sim.State.PlayerSideId), sim, null, $"{WarPapers.Subject(offer)}. (The paper could not be laid out.)");
            Note = "The clock waits for your answer";
            NoteTip = sim.GuestView ? "Closing leaves the offer open. Reopen it in Ctrl+F6." :
                "The clock is held until you answer. Closing this paper is fighting on.";
            bool pending = false;
            bool Retired()
            {
                var current = sim.State.WarWill.Offer;
                if (current?.Id == offer.Id) return false;
                if (current == null) close();
                return true;
            }

            void Answer(bool accept)
            {
                if (pending) return;
                if (Retired()) return;
                pending = true;
                Note = "Waiting for the host to confirm your answer.";
                void Finish(string error)
                {
                    pending = false;
                    if (Retired()) return;
                    Note = error ?? "The offer is still open. Review it before answering again.";
                }
                var refusal = sim.Decide(new Core.Multiplayer.Decision { Kind = "terms-answer", Id = offer.Id, On = accept }, Finish);
                if (refusal != null) Finish(refusal);
            }
            SecondText = "Fight on";
            SecondTip = "Turn it down: the war goes on";
            SecondCommand = Command("Peace offer: fight on", () =>
            {
                if (sim.GuestView) { Answer(false); return; }
                if (Retired() || sim.State.WarWill.Offer != offer) return;
                WarEnding.FightOn(sim.State);
                close();
            });
            MainText = WarPapers.AcceptText(offer);
            MainTip = offer.Kind == PeaceKind.OurTerms ? "Offer the enemy our terms: the war ends in a marginal victory"
                : offer.Kind == PeaceKind.TheirTerms ? "Accept the enemy's terms: the war ends in a marginal defeat" : "Accept the armistice: the war ends in a draw";
            MainCommand = Command($"Peace offer: {MainText}", () =>
            {
                if (sim.GuestView) { Answer(true); return; }
                if (Retired() || sim.State.WarWill.Offer != offer) return;
                string refused = WarEnding.Accept(sim.State);
                if (refused != null)
                    Plugin.Log.LogInfo($"Peace offer refused: {refused}");
                close();
            });
        }

        internal PeaceOffer Offer { get; }

        // (Nothing on it changes while it is open.)
        public override void Refresh() { }
    }
}
