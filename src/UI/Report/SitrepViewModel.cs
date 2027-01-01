using System;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.UI.Report
{
    // The opening SITREP (Story.Opening) as a briefing paper when a new campaign starts (0.21.1: the first
    // admiralty message as an initial briefing at the start of the campaign): the paper, and Understood. It stays in the
    // Messages panel (Admiralty) as before, and opens again from there (Read) and from the Guide (0.22: the SITREP
    // easy to reopen), as it was told (Story.OpeningAsTold), or re-issued from the situation now once the
    // Messages panel no longer keeps it. Its line says how to start the clock (its (i) where the Guide is), with a button to
    // open it (0.22: there was no onboarding hand-off). A paper that can't be made (null) or laid out says so.
    // ((Rework Q3.1) On the papers' one window (Report/Paper.xaml, PaperViewModel), the navy's crest at its head; the footer's sentences
    // one short line, the rest in its (i).)
    // ((Tutorial lessons: the SITREP is lesson 1) The opening's foot line and its (i) from
    // the campaign's own words (campaign.json "texts": sitrepNote, sitrepNoteTip; `campaign` null: the generic ones), so the tutorial says the
    // lesson card walks the player through. ((The Guide never locked by the lessons) "Open the Guide" shows in every
    // campaign, the lessons running or not.)
    public sealed class SitrepViewModel : PaperViewModel
    {
        internal enum Kinds { Opening, AsTold, Reissued, SharedOpening }

        // The opening's generic foot line and (i), where the campaign has none of its own.
        internal const string OpeningNote = "The clock is paused: Space starts it",
            OpeningTip = "Press Space, or Play in the time controls (top right), to start the clock. New to the campaign? The Guide (the book at the bottom of the left strip) starts with your first hour.";

        internal SitrepViewModel(IPaperPictures pictures, Briefing briefing, string navyId, Kinds kind, Action close, Action openGuide,
                                 Core.Data.CampaignDefinition campaign = null) : base(pictures)
        {
            Built("buttons");
            Heading = "SITUATION REPORT";
            Tone = "Ours";
            MakePaper(briefing, navyId, null, null, "The situation report could not be shown: it is in the Messages panel (Admiralty).");
            Note = kind == Kinds.Opening ? (campaign != null ? campaign.Text("sitrepNote", OpeningNote) : OpeningNote) : kind == Kinds.AsTold ? "As it was sent" : "Re-issued from the situation now";
            NoteTip = kind == Kinds.Opening
                ? (campaign != null ? campaign.Text("sitrepNoteTip", OpeningTip) : OpeningTip)
                : kind == Kinds.AsTold
                    ? "The opening situation report, as it was sent. It is kept in the Messages panel (Admiralty)."
                    : "The opening report has left the Messages panel, so this one is written from the situation now.";
            if (kind == Kinds.SharedOpening)
            {
                Note = "The host controls the campaign clock.";
                NoteTip = "Both players can issue orders. The host starts, pauses and changes the speed of the campaign.";
            }
            SecondText = "Open the Guide";
            SecondTip = "How the campaign works, starting with your first hour";
            SecondCommand = Command("Open the Guide", () =>
            {
                close();
                openGuide();
            });
            MainText = "UNDERSTOOD";
            MainTip = "Close the situation report";
            MainCommand = Command("Close the SITREP", close);
        }

        // (Nothing on it changes while it is open.)
        public override void Refresh() { }
    }
}
