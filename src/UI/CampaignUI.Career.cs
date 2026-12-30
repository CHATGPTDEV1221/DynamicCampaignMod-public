using System;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI
{
    // (Rework M1e) The player's awards on the campaign screen.
    // - The citation pop-up (an award pops up as the game's citation card with the player's name and the deed, and pauses): the awards not
    //   yet read (Core: ServiceRecord.NextUnshown, oldest first, kept in the save until read) come one at a time, centred (Citation.xaml), as
    //   an Admiralty outcome paper does: the clock held while any is unread (OutcomeHolds: the driver pauses the game in the frame the award
    //   came, the simulation ending its frame on that step; Space and Play say why), shown once nothing else needs the screen (OutcomeBlocker:
    //   the deployment scene, a battle report, the "While you were away" report, an outcome paper or peace offer, a panel, the base screen...;
    //   the alert says what to close), put away unread by a panel, the scene, a briefing or the SITREP opening over it (ClosePapers: back after
    //   them). CONTINUE reads it; NEXT reads it and shows the next in the same window. All read, the clock runs again as after an outcome paper.
    //   A fast-forward stops on an award (FastForwardStop.Award, always): it comes up once the run's report is closed.
    // - The Career panel (CareerPanel.xaml): from the player's portrait and name in the top bar.
    internal sealed partial class CampaignUI
    {
        private const string CitationWindow = "citation";
        // ((Rework M1g-2) The papers centred and sized to their content, never past the screen: without the window's own
        // scroller the paper's row is bounded, the paper scrolls inside it and CONTINUE / TAKE COMMAND stay on screen at any interface scale.)
        private static readonly WindowLayout PaperLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true };
        // ((Rework G4: X removed) A promotion's paper: no X, he takes a post or declines.)
        private static readonly WindowLayout PromotionLayout = new WindowLayout { Docked = true, Center = true, NoScroll = true, NoClose = true };
        private Award _awardShown;
        private int _awardNoticed;
        private const int AwardFailuresBeforeRelease = 20;
        private int _awardFailures;
        private bool _awardFailing;

        // An unread award: the clock held (with OutcomeHolds). Not while its citation fails to come up (AwardTick).
        // ((1.0.1 package 7, item 4) Never with award windows off (Awards.Quiet): read as the line comes up, ShowAward.)
        private bool AwardHolds => !_awardFailing && !Awards.Quiet && _sim.State.Service?.NextUnshown != null;

        // ShowAward once a tick, on its own; failing AwardFailuresBeforeRelease ticks running, the hold is let go, logged and said.
        private void AwardTick()
        {
            if (TickPart("Award citation", ShowAward))
            {
                _awardFailures = 0;
                _awardFailing = false;
                return;
            }
            if (++_awardFailures != AwardFailuresBeforeRelease)
                return;
            _awardFailing = true;
            Plugin.Log.LogError($"An award's citation failed {AwardFailuresBeforeRelease} ticks running: the clock is no longer held for it.");
            Game.Session.GameAlerts.Raise("An award's citation could not be shown (see the log): the clock is no longer held for it. It is in the Service Record.");
        }

        private void ShowAward()
        {
            // (Closed by its X: read, as with CONTINUE.)
            if (_awardShown != null && !WindowService.IsOpen(CitationWindow))
                CloseAward();
            // ((1.0.1 package 7, item 4, award windows) Off: no citation; each unread award read as its one line comes up
            // (Awards.Give told it), so the Service Record's unread count and NEXT stay right. One already open is left to be closed.)
            if (Awards.Quiet && _awardShown == null)
            {
                while (_sim.State.Service?.NextUnshown is Award quiet)
                    Awards.Read(_sim.State, quiet);
                return;
            }
            Award next = _sim.State.Service?.NextUnshown;
            if (next == null || _awardShown != null)
                return;
            // (Outcome papers and a peace offer first: they came from the Admiralty and the enemy, the award follows.)
            string blocker = _outcomeShown != null || _sim.Admiralty.NextOutcome != null ? "Admiralty paper"
                : _peaceShown != 0 ? "peace offer"
                : WindowService.IsOpen(CareerCitationWindow) ? "citation"
                : OutcomeBlocker();
            if (next.Id > _awardNoticed)
            {
                _awardNoticed = _sim.State.Service.Awards.Max(a => a.Id);
                if (!string.IsNullOrEmpty(blocker))
                    Game.Session.GameAlerts.Raise($"Decorated: the {next.Name}. Its citation comes up when the {blocker} is closed.");
            }
            if (blocker != null)
                return;
            // (Marked shown only once its window is up: a Show that throws leaves it waiting, tried again.)
            WindowService.Show(CitationWindow, next.Name, "Citation.xaml",
                PendingCitation(next), PaperLayout);
            GameTheme.Fallbacks(WindowService.ViewOf(CitationWindow), "citation");
            if (!WindowService.IsOpen(CitationWindow)) throw new InvalidOperationException("The citation window did not open.");
            _awardShown = next;
        }

        private CitationViewModel PendingCitation(Award next)
        {
            CitationViewModel paper = null;
            paper = new CitationViewModel(_sim, next, () =>
            {
                if (_awardShown == next && WindowService.ModelOf(CitationWindow) == paper) CloseAward();
            }, () => AwardsWaiting(next), CitationViewModel.PopupOwner, popup: true);
            return paper;
        }

        // The unread awards after `shown`.
        private int AwardsWaiting(Award shown) => _sim.State.Service?.Awards.Count(a => !a.Shown && a != shown) ?? 0;

        // Read (CONTINUE, NEXT, its X): the next in the same window, else closed and the clock may run again.
        private void CloseAward()
        {
            Award read = _awardShown;
            _awardShown = null;
            if (read != null) Game.Session.SharedCampaign.HostLink?.Papers.Awards.Add(read);
            Awards.Read(_sim.State, read);
            Award next = _sim.State.Service?.NextUnshown;
            // ((1.0.1 package 7, item 4) With award windows turned off meanwhile, no next citation: ShowAward reads the rest.)
            if (Awards.Quiet)
                next = null;
            if (next != null && WindowService.IsOpen(CitationWindow))
            {
                // ((Rework M1g-2) Titled by the award, as the game's citation window is.)
                WindowService.Show(CitationWindow, next.Name, "Citation.xaml",
                    PendingCitation(next), PaperLayout);
                if (!WindowService.IsOpen(CitationWindow)) throw new InvalidOperationException("The citation window did not open.");
                _awardShown = next;
                return;
            }
            WindowService.Close(CitationWindow);
            MedalArt.Release(CitationViewModel.PopupOwner);
            if (read != null && next == null && !OutcomeHolds)
                ResumeAfterOutcome();
        }

        // Put away unread (ClosePapers): the clock stays held, it comes back.
        private void HideAward()
        {
            if (_awardShown == null && _guestAward == 0)
                return;
            _guestAward = 0;
            _awardShown = null;
            WindowService.Close(CitationWindow);
            MedalArt.Release(CitationViewModel.PopupOwner);
        }

        // --- (Rework M1b) HQ's career papers: a promotion's offer of posts, a relief of command ------------------------
        // As the citation: the clock held while one waits (OutcomeHolds), shown once nothing else needs the screen and the citations are read
        // (the medal first, then the promotion it brought), put away by a panel or the scene (ClosePapers: back after them). TAKE COMMAND answers
        // a promotion (Promotions.Choose: an offer no longer open is made again and the paper comes back), ((rework G4) DECLINE PROMOTION keeps his
        // command, Promotions.Decline; the paper has no X); CONTINUE (or its X) reads a relief.

        private const string CareerPaperWindow = "careerPaper";
        private CareerPaper _paperShown;
        private int _paperNoticed;
        private int _paperFailures;
        private bool _paperFailing;

        private bool CareerPaperHolds => !_paperFailing && Promotions.On(_sim.State) && _sim.State.CareerProgress.NextPaper != null;

        private void CareerPaperTick()
        {
            if (TickPart("Career paper", ShowCareerPaper))
            {
                _paperFailures = 0;
                _paperFailing = false;
                return;
            }
            if (++_paperFailures != AwardFailuresBeforeRelease)
                return;
            _paperFailing = true;
            Plugin.Log.LogError($"A career paper failed {AwardFailuresBeforeRelease} ticks running: the clock is no longer held for it.");
            Game.Session.GameAlerts.Raise("HQ's paper could not be shown (see the log): the clock is no longer held for it.");
        }

        private void ShowCareerPaper()
        {
            // (Closed by its X: a relief read.) ((Rework G4) A promotion's has no X: shut any other way, it comes back.)
            if (_paperShown != null && !WindowService.IsOpen(CareerPaperWindow))
            {
                if (_paperShown.Kind == CareerPaperKind.Promotion)
                    _paperShown = null;
                else
                    AnswerPaper(0);
            }
            CareerPaper next = Promotions.On(_sim.State) ? _sim.State.CareerProgress.NextPaper : null;
            if (next == null || _paperShown != null)
                return;
            string blocker = _outcomeShown != null || _sim.Admiralty.NextOutcome != null ? "Admiralty paper"
                : _peaceShown != 0 ? "peace offer"
                : _awardShown != null || _sim.State.Service?.NextUnshown != null && !_awardFailing ? "citation"
                : WindowService.IsOpen(CareerCitationWindow) ? "citation"
                : OutcomeBlocker();
            if (next.Id > _paperNoticed)
            {
                _paperNoticed = next.Id;
                if (!string.IsNullOrEmpty(blocker))
                    Game.Session.GameAlerts.Raise(next.Kind == CareerPaperKind.Promotion
                        ? $"Promoted: HQ's offer of posts comes up when the {blocker} is closed."
                        : next.Kind == CareerPaperKind.Reassigned ? $"New orders: HQ's paper comes up when the {blocker} is closed."
                        : $"Relieved of command: HQ's paper comes up when the {blocker} is closed.");
            }
            if (blocker != null)
                return;
            Promotions.Refresh(_sim.State, _sim.Catalog, next);
            string title = next.Kind == CareerPaperKind.Promotion ? "Promotion" : next.Kind == CareerPaperKind.Reassigned ? "New orders" : "Relief of command";
            bool promotion = next.Kind == CareerPaperKind.Promotion;
            WindowService.Show(CareerPaperWindow, title, "CareerPaper.xaml",
                new CareerPaperViewModel(_sim, next, AnswerPaper, promotion ? DeclinePaper : (Action)null), promotion ? PromotionLayout : PaperLayout);
            // ((Rework M1g-2) The game's theme keys, its values where the theme lacks one: Kit/GameTheme.)
            GameTheme.Fallbacks(WindowService.ViewOf(CareerPaperWindow), "career paper");
            _paperShown = next;
        }

        // Answered (TAKE COMMAND with the post picked, CONTINUE, its X): the post taken or the relief read; closed; the clock may run again.
        private void AnswerPaper(int index)
        {
            CareerPaper paper = _paperShown;
            _paperShown = null;
            WindowService.Close(CareerPaperWindow);
            if (paper == null)
                return;
            if (paper.Kind == CareerPaperKind.Promotion)
            {
                string refused = Promotions.Choose(_sim.State, _sim.Catalog, paper, index);
                if (refused != null)
                {
                    // (Still waiting, its offers made again: it comes back next tick.)
                    Game.Session.GameAlerts.Raise(refused);
                    return;
                }
                _sim.FlagshipId = Promotions.FlagshipGroupId(_sim.State);
            }
            else
                Promotions.Read(_sim.State, paper);
            if (_sim.State.CareerProgress.NextPaper == null && !OutcomeHolds)
                ResumeAfterOutcome();
        }

        // ((Rework G4) DECLINE PROMOTION: his command kept at no cost (Promotions.Decline); closed; the clock may run again.)
        private void DeclinePaper()
        {
            CareerPaper paper = _paperShown;
            _paperShown = null;
            WindowService.Close(CareerPaperWindow);
            if (paper == null)
                return;
            string refused = Promotions.Decline(_sim.State, paper);
            if (refused != null)
                Game.Session.GameAlerts.Raise(refused);
            if (_sim.State.CareerProgress.NextPaper == null && !OutcomeHolds)
                ResumeAfterOutcome();
        }

        // Put away unanswered (ClosePapers): the clock stays held, it comes back.
        private void HideCareerPaper()
        {
            if (_paperShown == null)
                return;
            _paperShown = null;
            WindowService.Close(CareerPaperWindow);
        }

        // --- The Career panel (opens from the player's portrait and name in the top bar) -------------------------------

        // ((The Service Record made larger) Its window under a new key: the place and the 1157 x 600 remembered for the
        // old, resizable one ("career") are not taken up again.)
        private const string CareerWindow = "serviceRecord", CareerCitationWindow = "careerCitation", CareerCitationOwner = "careerCitation";

        // (The Admiralty window's size and place: centred under the top bar
        // beside the strip, its view sizing itself to the host (CareerPanelViewModel.ViewWidth x ViewHeight, the strip windows' sizes), not
        // the player's to resize. (It was 1200 x 880 and resizable: sized down once, it stayed "too small".)
        private static readonly WindowLayout CareerLayout = new WindowLayout
        {
            Docked = true, Center = true, NoScroll = true, CenterLeftGap = (float)Core.Sim.TopBarView.StripWidth,
        };

        private bool _careerShown, _careerCitationShown;

        // The top bar's portrait: the panel opened, or closed when open (its pictures freed).
        private void ToggleCareer()
        {
            if (WindowService.IsOpen(CareerWindow))
            {
                CloseCareer();
                return;
            }
            // ((Rework Q3.2) Not over an open battle report.)
            if (Report.ReportGate.Refuses(true, ReportOrEndOpen))
                return;
            // ((Audit L48) Nor over a contact's screen, as the top bar's cards: said why.)
            if (_scene != null)
            {
                Game.Session.GameAlerts.Raise(SceneRefusal);
                return;
            }
            // ((Tutorial lessons, the lock in the UI) "panel.career" (a tutorial has no Career; asked as every opener).)
            if (LessonRefuses(Tutorial.LessonGates.Career))
                return;
            // ((The larger Service Record) A full window now, as INTEL and the strip panels': one full window at a time, the
            // others put away for it (and it for them: ToggleIntel, ToggleOptions, SyncStripWindow).)
            WindowService.Close(OptionsWindow);
            WindowService.Close(IntelWindow);
            if (_strategy.StripWindow != null)
                _strategy.SetPanel(null);
            CloseBase();
            string mod =(_sim.State.Definition?.commanders ?? Core.Data.CommanderBook.Builtin).PortraitsPath;
            // ((Rework M1g-2) Titled as the game's: "Service Record"; its X closes it.)
            WindowService.Show(CareerWindow, "Service Record", "CareerPanel.xaml",
                new CareerPanelViewModel(_sim, OpenCareerCitation, CloseCareer, mod, Game.Session.Saves.MyPortraits), CareerLayout);
            GameTheme.Fallbacks(WindowService.ViewOf(CareerWindow), "Career panel");
            _careerShown = true;
        }

        private void CloseCareer()
        {
            WindowService.Close(CareerWindow);
            _careerShown = false;
            MedalArt.Release(CareerPanelViewModel.Owner);
            CloseCareerCitation();
        }

        // A ribbon or an award row clicked: its citation, centred, CLOSE (it is read already, or read now: no pop-up for it later).
        private void OpenCareerCitation(Award award)
        {
            if (award == null)
                return;
            // (The one the pop-up shows: said so, the pop-up brought to the front.)
            if (award == _awardShown)
            {
                WindowService.WindowOf(CitationWindow)?.Focus();
                Game.Session.GameAlerts.Raise("That citation is open on screen.");
                return;
            }
            Awards.Read(_sim.State, award);
            WindowService.Show(CareerCitationWindow, award.Name, "Citation.xaml",
                new CitationViewModel(_sim, award, CloseCareerCitation, null, CareerCitationOwner, popup: false), PaperLayout);
            GameTheme.Fallbacks(WindowService.ViewOf(CareerCitationWindow), "citation");
            _careerCitationShown = true;
        }

        private void CloseCareerCitation()
        {
            WindowService.Close(CareerCitationWindow);
            _careerCitationShown = false;
            MedalArt.Release(CareerCitationOwner);
        }

        // (Before every window is closed at once (a battle's launch, WindowService.CloseAll; the medal pictures are freed
        // when the screen goes, ForgetAll): the citation put away unread (it comes back), the panel's windows forgotten.)
        private void ForgetCareerWindows()
        {
            HideAward();
            HideCareerPaper();
            _careerShown = false;
            _careerCitationShown = false;
        }

        // Each tick: a window closed with its X has its pictures freed.
        private void CareerWindowsTick()
        {
            if (_careerShown && !WindowService.IsOpen(CareerWindow))
                CloseCareer();
            if (_careerCitationShown && !WindowService.IsOpen(CareerCitationWindow))
                CloseCareerCitation();
        }
    }
}
