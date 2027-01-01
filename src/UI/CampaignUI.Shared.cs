using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Multiplayer;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Battle;
using DynamicCampaignMod.UI.Contact;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Report;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI
{
    internal sealed partial class CampaignUI
    {
        private int _automaticOrder, _automaticOperation, _automaticReport, _sharedOffers;
        private Briefing _openingPaper;
        private string _contactData, _oddsData, _oddsDeployment;
        private int _guestPeace, _guestOutcome, _guestAward, _guestReport;
        private readonly ReportGate.Notice _guestNotice = new();
        private SitrepViewModel _guestOpening;

        private string PendingNotice()
        {
            if (!_guestNotice.Waiting || !_sim.GuestView || _sim.RemoteSeat == null || _guestViewer != null ||
                WindowService.IsOpen(PeaceWindow) || _sim.State.PendingEngagement != null ||
                _sim.State.PendingMerge != null || FullWindowOpen()) return null;
            var papers = _sim.RemoteSeat.Papers;
            int id = _guestNotice.Id;
            switch (_guestNotice.Type)
            {
                case ReportGate.Notice.Kind.Outcome when papers.Outcomes.First?.Id == id:
                    return "The Admiralty result could not open. Try again or continue and check the Admiralty board.";
                case ReportGate.Notice.Kind.Award when papers.Awards.First?.Id == id:
                    return "The award citation could not open. Try again or continue to the campaign.";
                case ReportGate.Notice.Kind.Opening when !_sim.RemoteSeat.ReadPrompts.Contains("opening") && _sim.Prompts?.Opening != null:
                    return "The opening report could not open. Try again or continue and check Messages.";
                case ReportGate.Notice.Kind.Operation:
                case ReportGate.Notice.Kind.Order:
                    if (_sim.Briefings.Next(_sim.State, _sim.Prompts, out var order, out var operation) &&
                        (_guestNotice.Type == ReportGate.Notice.Kind.Operation ? operation?.Id : order?.Id) == id)
                        return "The decision summary could not open. Try again or check the Admiralty board.";
                    break;
            }
            _guestNotice.Reset();
            return null;
        }

        private void ResolveNotice(bool retry)
        {
            if (PendingNotice() == null) return;
            _guestNotice.Reset();
            if (retry) return;
            int id = _guestNotice.Id;
            var seat = _sim.RemoteSeat;
            switch (_guestNotice.Type)
            {
                case ReportGate.Notice.Kind.Outcome: seat.Papers.Outcomes.Finish(id); break;
                case ReportGate.Notice.Kind.Award: seat.Papers.Awards.Finish(id); break;
                case ReportGate.Notice.Kind.Opening: seat.ReadPrompts.Add("opening"); break;
                default:
                    if (_sim.Briefings.Next(_sim.State, _sim.Prompts, out var order, out var operation))
                        _sim.Briefings.Presented(order, operation);
                    break;
            }
        }
        private Viewer.GuestBattleViewer _guestViewer;
        private string _viewerData;
        private readonly HashSet<(bool Operation, int Id)> _openOffers = new();

        // Resolve the same offer by ID on both seats. The guest's displayed
        // objects can be replaced by a snapshot while a paper is still open.
        private void SharedOfferUpdates()
        {
            var state = _sim.State;
            bool changed = false;
            if (!_sim.GuestView) _sim.Briefings.Index(state);
            void Observe(bool operation, int id, OrderStatus status, string title, bool withdrawn = false)
            {
                _sim.Briefings.Observe(operation, id, status);
                var key = (operation, id);
                if (status == OrderStatus.Offered) { _openOffers.Add(key); return; }
                if (!_openOffers.Remove(key)) return;
                changed = true;
                if (!withdrawn && status is (OrderStatus.Active or OrderStatus.Declined))
                    Game.Session.GameAlerts.Raise($"Admiralty {(status == OrderStatus.Active ? "accepted" : "declined")} · {title}");
            }
            foreach (var order in state.AdmiraltyOrders)
                if (order.OperationId == 0 && state.IsPlayerSide(order.SideId))
                    Observe(false, order.Id, order.Status, order.Title);
            foreach (var operation in state.Operations)
                if (state.IsPlayerSide(operation.SideId))
                    Observe(true, operation.Id, operation.Status, operation.Name, operation.WithdrawnWithBoard);
            if (WindowService.ModelOf(BriefingWindow) is BriefingViewModel briefing && briefing.WasOffer)
                briefing.Refresh();
            if (changed) _strategy.Admiralty.Refresh();
        }

        // Let a result take the place of the ordinary Admiralty board. Keep a
        // planner draft and other decisions intact until the player closes them.
        private void ClearForOutcome(bool requested)
        {
            bool other = _scene != null || _viewer != null || _guestViewer != null || _split != null ||
                _mergeShown != null || _strategy.GuideOpen || VictoryOpen ||
                WindowService.IsOpen(ReportWindow) || WindowService.IsOpen(AwayWindow) ||
                WindowService.IsOpen(PeaceWindow) || WindowService.IsOpen(CitationWindow);
            var action = SharedClock.ResultAccess(requested, _strategy.AdmiraltyOpen, _strategy.Admiralty.Planning, other);
            if (action == SharedClock.ResultAction.ClosePanels)
            {
                PutFullWindowsAway();
                WindowService.Close(BriefingWindow);
                WindowService.Close(SitrepWindow);
            }
            else if (action == SharedClock.ResultAction.CloseBoard)
                _strategy.SetPanel(null);
        }

        private void RevealOutcome()
        {
            if (PauseStatus() != CampaignPause.Outcome || WindowService.IsOpen(OutcomeWindow)) return;
            if (_sim.GuestView)
            {
                var paper = _sim.RemoteSeat?.Papers.Outcomes.First;
                if (paper == null)
                {
                    Game.Session.GameAlerts.Raise("Waiting for the host to read the Admiralty result.");
                    return;
                }
                ClearForOutcome(true);
                if (OutcomeBlocker() == null) GuestOutcome(paper);
                else Game.Session.GameAlerts.Raise("Finish the open decision to read the Admiralty result.");
                return;
            }
            ClearForOutcome(true);
            if (OutcomeBlocker() == null) OutcomeTick();
            else SayOutcomeHolds();
        }

        private void GuestOutcome(OrderOutcome paper) =>
            _guestNotice.Open(ReportGate.Notice.Kind.Outcome, paper.Id, () => ShowGuestOutcome(paper));

        private bool ShowGuestOutcome(OrderOutcome paper)
        {
            OutcomeViewModel view = null;
            view = new OutcomeViewModel(_sim, PaperPictures.Game, paper, () =>
            {
                if (WindowService.ModelOf(OutcomeWindow) == view) WindowService.Close(OutcomeWindow);
            }, at => Center(at.Lat, at.Lon));
            WindowService.Show(OutcomeWindow, "Admiralty", "Paper.xaml", view, BriefingLayoutNow());
            if (WindowService.ModelOf(OutcomeWindow) != view) return false;
            _guestOutcome = paper.Id;
            return true;
        }

        // A player closing a paper consumes only that copy. A scene or panel
        // putting it away clears the visible ID instead, so the copy survives.
        private void GuestPaperClosures(SharedPapers papers)
        {
            if (_guestOpening != null && !WindowService.IsOpen(SitrepWindow))
            {
                _sim.RemoteSeat.ReadPrompts.Add("opening");
                _guestOpening = null;
            }
            if (_guestOutcome != 0 && !WindowService.IsOpen(OutcomeWindow))
            {
                papers.Outcomes.Finish(_guestOutcome);
                _guestOutcome = 0;
            }
            if (_guestAward != 0 && !WindowService.IsOpen(CitationWindow))
            {
                papers.Awards.Finish(_guestAward);
                _guestAward = 0;
                MedalArt.Release(CitationViewModel.PopupOwner);
            }
            if (_guestReport != 0 && !WindowService.IsOpen(ReportWindow))
            {
                papers.MarkReportRead(_guestReport);
                _guestReport = 0;
            }
        }

        private bool ShowSharedDecision()
        {
            if (!_sim.Briefings.Next(_sim.State, _sim.Prompts, out var order, out var operation)) return false;
            if (!_sim.GuestView) OpenBriefing(order, operation);
            else _guestNotice.Open(operation == null ? ReportGate.Notice.Kind.Order : ReportGate.Notice.Kind.Operation,
                operation?.Id ?? order.Id, () =>
                {
                    OpenBriefing(order, operation);
                    return WindowService.IsOpen(BriefingWindow);
                });
            return true;
        }

        private CampaignPause PauseStatus()
        {
            var network = Game.Session.SharedCampaign.NetworkPause();
            if (network == CampaignPause.Lobby || network == CampaignPause.Connecting) return network;
            if (_sim.GuestView) return SharedClock.Guest(_sim.RemoteSeat, _sim.Prompts);
            if (_sim.Recovery.Failed || _sim.Recovery.AwaitingSave || PreparingCheckpoint) return CampaignPause.Recovery;
            if (_scene != null || _sim.State.PendingEngagement != null) return CampaignPause.Deployment;
            if (_sim.State.PendingMerge != null) return CampaignPause.Merge;
            if (_split != null) return CampaignPause.Split;
            if (SharedClock.Ending(_sim.State, VictoryOpen)) return CampaignPause.Victory;
            bool result = !_outcomeFailing && _sim.Admiralty.NextOutcome != null;
            if (PeaceHolds && (!result || WindowService.IsOpen(PeaceWindow))) return CampaignPause.Peace;
            if (AwardHolds && (!result || WindowService.IsOpen(CitationWindow))) return CampaignPause.Award;
            if (!result && (_sim.ClockStopped || CareerPaperHolds)) return CampaignPause.Hold;
            return SharedClock.Host(network, result, GameTime.IsPaused());
        }

        private MapPrompts ReadPrompts()
        {
            var p = new MapPrompts { Pause = PauseStatus() };
            if (_viewer != null && _viewedTest == null && _viewedPlan != null && !_viewer.EndTold)
            {
                p.Encounter = _viewedPlan.Engagement.Id;
                p.Viewer = Viewer.GuestBattleViewer.Capture(_viewer);
            }
            else if (_scene?.StillPending == true && !_launching && _viewer == null)
            {
                p.Encounter = _scene.Engagement.Id;
                p.Contact = _scene.Share(out p.Deployment, includeMessage: false);
                p.ContactHint = _scene.Message;
                if (_odds != null && ReferenceEquals(WindowService.ModelOf(AutoResolveWindow), _odds))
                    p.Odds = _odds.Share();
            }
            else if (_mergeShown != null && _sim.State.PendingMerge == _mergeShown)
            {
                p.MergeFrom = _mergeShown.FromId;
                p.MergeInto = _mergeShown.IntoId;
            }
            p.Opening = _openingPaper;
            // Pending reports also have their own queue until a display proof.
            // A later invitation must not inherit a dismissed, stale popup.
            p.Report = WindowService.IsOpen(ReportWindow) || _viewer != null ? _automaticReport : 0;
            p.Outcome = _outcomeShown ?? _sim.Admiralty.NextOutcome;
            p.Award = _awardShown;
            p.Order = _automaticOrder;
            p.Operation = _automaticOperation;
            p.Offers = _sharedOffers;
            return p;
        }

        internal void ReopenPeace()
        {
            if (_sim.GuestView && !WindowService.IsOpen(PeaceWindow)) _guestPeace = 0;
        }

        private string DecidePrompt(Decision d)
        {
            if (d.Kind == "drawings") return _strategy.Drawing.AcceptDrawings(_sim.State, d);
            if (_viewer != null && _viewedTest == null && _viewedPlan?.Engagement.Id == d.Id &&
                _sim.State.PendingEngagement == _viewedPlan.Engagement)
                return Viewer.GuestBattleViewer.Give(_viewer, d);
            if (PreparingCheckpoint || _launching || BattleSession.Active || _viewer != null || _scene?.StillPending != true ||
                _scene.Engagement.Id != d.Id || ReportOrEndOpen) return CampaignDecisions.Changed;
            if (WindowService.ModelOf(AutoResolveWindow) is AutoResolveViewModel odds)
                return odds.ApplySharedDecision(d, _scene.SharedKey());
            return _scene.ApplyDecision(d);
        }

        private void GuestPrompts()
        {
            var p = _sim.Prompts;
            if (p == null || _sim.RemoteSeat == null || _sim.RemoteSeat.Frozen) return;
            var read = _sim.RemoteSeat.ReadPrompts;
            var papers = _sim.RemoteSeat.Papers;
            GuestPaperClosures(papers);
            var state = _sim.State;
            if (_guestPeace != 0 && _guestPeace != state.WarWill.Offer?.Id)
            {
                WindowService.Close(PeaceWindow);
                _guestPeace = 0;
            }
            int last = _sim.RemoteSeat.LastNotice;
            if (last >= 0 && state.FeedTold > last)
            {
                int first = Math.Max(0, state.Feed.Count - (state.FeedTold - last));
                for (int i = first; i < state.Feed.Count; i++)
                {
                    var message = state.Feed[i];
                    if (message.Level != MessageLevel.Routine)
                        Game.Session.GameAlerts.Raise(message.Text);
                }
            }
            _sim.RemoteSeat.LastNotice = state.FeedTold;
            // A fresh contact can arrive without a panel tick on the intervening
            // map. Retire the old viewer and any local drafts before opening it.
            if (_guestViewer != null && (p.Viewer == null || _guestViewer.Encounter != p.Encounter ||
                !WindowService.IsOpen(ViewerWindow)))
            {
                WindowService.Close(ViewerWindow);
                _guestViewer = null;
                _viewerData = null;
                if (!_endShown) RemoveEndDim();
                UpdateForces();
            }
            if (p.Contact != null || p.Viewer != null)
            {
                // The guest can still be reading the ending when the host
                // carries on. Release its dimming before drawing a new battle.
                if (_endShown)
                {
                    if (VictoryOpen) return;
                    ShowVictory();
                }
                if (_split != null) SplitClosed(null);
                if (_mergeShown != null) MergeClosed(null);
            }
            if (p.Contact != _contactData || p.Contact != null && !SceneAttached ||
                _scene?.RefreshFromHost == true || _scene?.NeedsRebind == true)
            {
                string feedback = _scene?.RefreshFromHost == true ? _scene.Message : null;
                var screen = p.Contact == null ? null : GuestProjection.Unpack<DeploymentViewModel.Screen>(p.Contact);
                bool same = screen != null && _scene?.Engagement.Id == screen.Id && SceneAttached;
                if (same && p.Odds == null && _scene.KeepGesture(screen)) return;
                if (screen != null) screen.Message = p.ContactHint;
                bool deploying = same && _scene.DeployTab.Chosen;
                var contact = screen?.ContactFor(_sim);
                state.PendingEngagement = contact;
                if (!same)
                {
                    if (_scene != null) CloseScene();
                    if (contact != null)
                    {
                        PutFullWindowsAway();
                        _guestReport = 0;
                        WindowService.Close(ReportWindow);
                        WindowService.Close(PeaceWindow);
                        _guestPeace = 0;
                        OpenScene(contact, screen);
                    }
                }
                else
                {
                    // Keep the player's camera and tab when the other commander changes the plan.
                    var (ours, ourBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Blue);
                    var (enemy, enemyBrush) = CampaignMain.GetVisualPostureAndColour(MissionEditorViewModel.Side.Red);
                    _scene = new DeploymentViewModel(_sim, contact, screen, Strategy.FleetPictures.Game, PaperPictures.Game,
                        new DeployLook(ours, ourBrush), new DeployLook(enemy, enemyBrush), ShowGroup, ShowFormation, () => ReportOrEndOpen);
                    _scene.Fit(WindowService.HostSize().Width / UiScale.Factor);
                    if (deploying) _scene.Tabs.Choose(_scene.DeployTab);
                    if (!string.IsNullOrEmpty(feedback)) _scene.ShowLaunchFailure(feedback);
                    if (_sceneView != null) _sceneView.DataContext = _scene;
                    _sceneLayer?.Detach();
                    _sceneLayer = new DeploymentLayer(_scene);
                    _sceneLayer.Attach();
                }
                _engagementLayer.Show(contact, _sim);
                _contactData = p.Contact;
            }
            _scene?.ShowHint(p.ContactHint);
            if (_oddsData != p.Odds || p.Odds != null &&
                (_oddsDeployment != p.Deployment || !WindowService.IsOpen(AutoResolveWindow)))
            {
                bool updated = p.Odds != null && _scene != null &&
                    WindowService.ModelOf(AutoResolveWindow) is AutoResolveViewModel previous &&
                    previous.UpdateEstimate(p.Odds, p.Encounter, _scene.DisplayedKey);
                if (!updated) WindowService.Close(AutoResolveWindow);
                if (!updated && p.Odds != null && _scene != null)
                {
                    var model = new AutoResolveViewModel(_sim, Strategy.FleetPictures.Game, p.Odds, p.Encounter, _scene.DisplayedKey,
                        () => AutoResolveViewModel.Sizes(WindowService.HostSize().Width, WindowService.ContentMaxHeight(), UiScale.Factor));
                    model.DecisionRefused = (encounter, error) =>
                    {
                        if (!ReferenceEquals(WindowService.ModelOf(AutoResolveWindow), model) &&
                            _scene?.Engagement.Id == encounter && _scene.StillPending &&
                            !WindowService.IsOpen(AutoResolveWindow))
                            _scene.ShowLaunchFailure(SharedRecovery.BattleNotice(error));
                    };
                    // Back sends the decision to the host. A local X would hide
                    // the only controls that can answer the current odds.
                    WindowService.Show(AutoResolveWindow, "Battle · the odds", "AutoResolve.xaml", model,
                        new WindowLayout { Docked = true, Center = true, NoScroll = true, NoClose = true });
                }
                _oddsData = p.Odds;
                _oddsDeployment = p.Deployment;
            }
            if (_scene != null) return;
            CareerWindowsTick();
            if (p.Viewer != null)
            {
                if (p.Viewer != _viewerData)
                {
                    _guestViewer ??= new Viewer.GuestBattleViewer(_sim, Strategy.FleetPictures.Game);
                    _guestViewer.Apply(p.Encounter, p.Viewer);
                    if (!WindowService.IsOpen(ViewerWindow))
                    {
                        PutFullWindowsAway();
                        ClosePapers();
                        _guestReport = 0;
                        WindowService.Close(ReportWindow);
                        WindowService.Close(PeaceWindow);
                        _guestPeace = 0;
                        InvalidateSharedOrders();
                        UpdateForces();
                        var (width, height) = WindowService.HostSize();
                        float scale = (float)UiScale.Factor;
                        var (w, h) = Viewer.BattleViewerViewModel.Sizes(width, WindowService.ContentMaxHeight(), scale);
                        WindowService.Show(ViewerWindow, "Battle · auto-resolved", "BattleViewer.xaml", _guestViewer,
                            new WindowLayout { X = Math.Max(0, (width - (float)w * scale) / 2), Y = StepsBottom + 4,
                                Width = (float)w, Height = (float)h, NoScroll = true, NoClose = true });
                        var guestWindow = WindowService.ViewOf(ViewerWindow);
                        _guestViewer.Attach(guestWindow?.FindName("Plot") as Canvas);
                        if (guestWindow?.FindName("LogScroll") is ScrollViewer scroll)
                            _guestViewer.LogChanged += () =>
                            {
                                if (scroll.VerticalOffset >= scroll.ScrollableHeight - 8)
                                    scroll.ScrollToEnd();
                            };
                        // Cover the local map and disable the bottom bar as on
                        // the ending screen. The host alone drives playback.
                        AddEndDim();
                    }
                    _viewerData = p.Viewer;
                }
                return;
            }
            // A merge can arrive while the guest closes a split draft. Release
            // the closed window before deciding whether the merge can open.
            CheckSplit();
            if (state.PendingMerge != null)
            {
                ShowMerge();
                return;
            }
            if (_mergeShown != null)
                MergeClosed(null);
            if (WindowService.IsOpen(ReportWindow) || WindowService.IsOpen(OutcomeWindow) ||
                WindowService.IsOpen(SitrepWindow) || WindowService.IsOpen(BriefingWindow) ||
                WindowService.IsOpen(PeaceWindow) || WindowService.IsOpen(CitationWindow)) return;
            if (_split != null) return;
            bool termsWaiting = state.WarWill.Offer is PeaceOffer pending && _guestPeace != pending.Id;
            while (!termsWaiting && papers.Reports.First > 0)
            {
                var report = state.Reports.LastOrDefault(r => r.EngagementId == papers.Reports.First && state.IsPlayerSide(r.PlayerSideId));
                if (report == null)
                {
                    papers.Reports.Finish(papers.Reports.First);
                    continue;
                }
                if (FullWindowOpen() && !state.Decided || VictoryOpen || WindowService.IsOpen(AwayWindow)) return;
                if (PresentReport(report, null)) _guestReport = report.EngagementId;
                return;
            }
            if (state.Decided && !state.VictoryShown && _sim.RemoteSeat.AlreadyReadOutcome(state))
                state.VictoryShown = true;
            if (state.Decided && !state.VictoryShown || _endShown) { ShowVictory(); return; }
            if (!termsWaiting && papers.Outcomes.First is OrderOutcome outcome)
            {
                if (p.Pause == CampaignPause.Outcome) ClearForOutcome(false);
                if (!FullWindowOpen()) GuestOutcome(outcome);
                return;
            }
            if (state.WarWill.Offer is PeaceOffer offer && _guestPeace != offer.Id)
            {
                PeaceViewModel terms = null;
                terms = new PeaceViewModel(_sim, PaperPictures.Game, offer, () =>
                {
                    if (WindowService.ModelOf(PeaceWindow) == terms) WindowService.Close(PeaceWindow);
                });
                WindowService.Show(PeaceWindow, Capitalised(WarPapers.Heading(offer)), "Paper.xaml", terms, BriefingLayoutNow());
                if (WindowService.ModelOf(PeaceWindow) == terms) _guestPeace = offer.Id;
                return;
            }
            if (FullWindowOpen()) return;
            if (papers.Awards.First is Award award)
            {
                _guestNotice.Open(ReportGate.Notice.Kind.Award, award.Id, () =>
                {
                    CitationViewModel citation = null;
                    citation = new CitationViewModel(_sim, award, () =>
                    {
                        if (WindowService.ModelOf(CitationWindow) == citation) WindowService.Close(CitationWindow);
                    }, () => 0, CitationViewModel.PopupOwner, popup: true);
                    WindowService.Show(CitationWindow, award.Name, "Citation.xaml", citation, PaperLayout);
                    if (WindowService.ModelOf(CitationWindow) != citation) return false;
                    _guestAward = award.Id;
                    GameTheme.Fallbacks(WindowService.ViewOf(CitationWindow), "citation");
                    return true;
                });
                return;
            }
            if (p.Opening != null && !read.Contains("opening"))
            {
                _guestNotice.Open(ReportGate.Notice.Kind.Opening, 0, () =>
                {
                    ShowSitrep(p.Opening, SitrepViewModel.Kinds.SharedOpening);
                    _guestOpening = WindowService.ModelOf(SitrepWindow) as SitrepViewModel;
                    return _guestOpening != null;
                });
                return;
            }
            if (ShowSharedDecision()) return;
            if (p.Offers != 0 && state.Operations.Any(o => o.Id == p.Offers && o.Status == OrderStatus.Offered) &&
                !read.Contains("board/" + p.Offers))
            {
                _strategy.OpenOffers();
                if (_strategy.AdmiraltyOpen) read.Add("board/" + p.Offers);
                return;
            }
            var order = state.AdmiraltyOrders.FirstOrDefault(o => o.Id == p.Order && o.OperationId == 0 && o.Status == OrderStatus.Offered);
            var operation = state.Operations.FirstOrDefault(o => o.Id == p.Operation && o.Status == OrderStatus.Offered);
            if ((order != null || operation != null) && !read.Contains("brief/" + p.Order + "/" + p.Operation))
            {
                OpenBriefing(order, operation);
                if (WindowService.IsOpen(BriefingWindow)) read.Add("brief/" + p.Order + "/" + p.Operation);
            }
        }
    }
}
